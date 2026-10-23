#!/usr/bin/env python3
"""Check the installed native membership/state APIs used by TC revision fences.
Reads DLL metadata/IL only; does not load Unity or patch a running server.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
CODE=r'''
using System;using System.Linq;using Mono.Cecil;using Mono.Cecil.Cil;
class Test {
 static int checks;static void Check(bool yes,string why){checks++;if(!yes)throw new Exception(why);}
 static void Main(string[] args){using var module=ModuleDefinition.ReadModule(args[0]);
 var building=module.GetTypes().Single(t=>t.FullName=="BuildingManager/Building");
 foreach(string name in new[]{"AddDecayEntity","RemoveDecayEntity"}){
   var method=building.Methods.Single(m=>m.Name==name&&m.Parameters.Count==1&&m.Parameters[0].ParameterType.FullName=="DecayEntity");
   Check(method.HasBody,"membership hook target has managed body");
   Check(method.Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="decayEntities"),"membership method changes native decay collection");
   string operation=name=="AddDecayEntity"?"Add":"Remove";
   Check(method.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.Name==operation),"native membership operation exists");
 }
 var block=module.GetTypes().Single(t=>t.FullName=="BuildingBlock");
 foreach(string name in new[]{"SetGrade","SetCustomColour","ChangeGradeAndSkin"}){
   var method=block.Methods.Single(m=>m.Name==name);Check(method.HasBody&&!method.IsStatic,"native block state hook has body");
 }
 var combat=module.GetTypes().Single(t=>t.FullName=="BaseCombatEntity");
 var health=combat.Properties.Single(p=>p.Name=="health").SetMethod;
 Check(health!=null&&health.HasBody&&health.Parameters.Single().ParameterType.FullName=="System.Single","health setter hook matches native API");
 var field=building.Fields.Single(f=>f.Name=="decayEntities");Check(field.FieldType.Name.StartsWith("ListHashSet"),"native mutable membership requires revision beyond count");
 Console.WriteLine($"PASS: {checks} installed DLL membership/state IL contracts; no live patch or Unity objects");
 }
}
'''
def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--dotnet',default='dotnet');args=p.parse_args()
    cecil=ROOT/'RustDedicated_Data/Managed/Mono.Cecil.dll';game=ROOT/'RustDedicated_Data/Managed/Assembly-CSharp.dll'
    with tempfile.TemporaryDirectory(prefix='tc-native-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="Mono.Cecil"><HintPath>{cecil}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(game)],check=True)
if __name__=='__main__':main()
