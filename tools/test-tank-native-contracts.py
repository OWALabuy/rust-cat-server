#!/usr/bin/env python3
"""Verify installed native tank parent and original-item bag transfer contracts by IL."""
import argparse,importlib.util,subprocess,tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('parent',ROOT/'tools/test-dome-cleanup-native.py');parent=importlib.util.module_from_spec(spec);spec.loader.exec_module(parent)
EXTRA=r'''
 var drop=Method(game,"LootableCorpse","DropItems");
 Check(drop.Parameters.Count==0&&drop.Body.Instructions.Count(i=>Calls(i,"ItemContainer","Drop"))==1,"corpse DropItems makes one synchronous native container-drop call");
 var multi=Type(game,"ItemContainer").Methods.Single(m=>m.Name=="Drop"&&m.IsStatic&&m.Parameters.Count==4&&m.Parameters[3].ParameterType.FullName=="ItemContainer[]");
 int take=At(multi,"DroppedItemContainer","TakeFrom"),spawn=At(multi,"BaseNetworkable","Spawn");
 Check(At(multi,"GameManager","CreateEntity")>=0&&take>At(multi,"GameManager","CreateEntity")&&spawn>take,"native bag takes original contents before Spawn/claim registration; the transfer fixture must preserve this order");
 Check(take>0&&multi.Body.Instructions[take-1].OpCode.Code==Code.Ldc_R4&&(float)multi.Body.Instructions[take-1].Operand==0f,"corpse multi-container Drop passes zero destruction percent rather than consuming rolled loot");
 var takeFrom=Method(game,"DroppedItemContainer","TakeFrom");var fraction=Method(game,"DroppedItemContainer","TakeFractionOfItems");
 Check(At(takeFrom,"DroppedItemContainer","TakeFractionOfItems")>=0&&At(fraction,"ItemContainer","RemoveFractionOfContainer")>=0&&At(fraction,"Item","MoveToContainer")>=0,"native bag transfer detaches actual item references then moves them through the existing item API");
 Check(!fraction.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.DeclaringType.FullName=="ItemManager"&&m.Name.StartsWith("Create")),"native transfer does not reroll items through ItemManager factories");
 Check(fraction.Body.Instructions.Count(i=>Calls(i,"Item","MoveToContainer"))==2&&At(fraction,"Item","DropAndTossUpwards")>=0,"native move failure tries original source containers before world fallback; scoped rollback must admit the frozen original item only");
 var factory=Type(game,"ItemManager").Methods.Single(m=>m.Name=="CreateByName"&&m.Parameters.Count==3);
 Check(At(factory,"ItemManager","CreateByItemID")>=0&&At(Method(game,"ItemManager","Create"),"Item","Initialize")>=0&&At(Method(game,"Item","OnItemCreated"),"ItemMod","OnItemCreated")>=0,"refund factory enters native item initialization callbacks and needs a durable no-second-factory intent");
 Console.WriteLine("PASS: "+checks+" installed tank parent/drop/factory contracts; no native game method executed");
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();code=parent.CODE.replace('Console.WriteLine("NATIVE_MVID "+game.Mvid);',EXTRA+'Console.WriteLine("NATIVE_MVID "+game.Mvid);')
 with tempfile.TemporaryDirectory(prefix='tank-native-contracts-')as folder:
  w=Path(folder);(w/'Program.cs').write_text(code);(w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=ROOT/'RustDedicated_Data/Managed/Mono.Cecil.dll';(w/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="Mono.Cecil"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet','--',str(ROOT/'RustDedicated_Data/Managed/Assembly-CSharp.dll')],check=True)
if __name__=='__main__':main()
