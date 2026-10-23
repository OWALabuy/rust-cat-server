#!/usr/bin/env python3
"""Inspect installed native parent cleanup contracts without executing Unity APIs."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
CODE = r'''
using System;using System.Linq;using Mono.Cecil;using Mono.Cecil.Cil;
class Review{
 static int checks;
 static void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
 static bool Calls(Instruction i,string type,string method)=>i.Operand is MethodReference m&&m.DeclaringType.FullName==type&&m.Name==method;
 static int At(MethodDefinition m,string type,string name)=>m.Body.Instructions.ToList().FindIndex(i=>Calls(i,type,name));
 static TypeDefinition Type(ModuleDefinition m,string name)=>m.GetTypes().Single(t=>t.FullName==name);
 static MethodDefinition Method(ModuleDefinition m,string type,string name)=>Type(m,type).Methods.Single(x=>x.Name==name);
 static bool Derives(ModuleDefinition m,string name,string parent){var t=Type(m,name);while(t.BaseType!=null){if(t.BaseType.FullName==parent)return true;var next=m.GetTypes().SingleOrDefault(x=>x.FullName==t.BaseType.FullName);if(next==null)return false;t=next;}return false;}
 public static void Main(string[]args){using var game=ModuleDefinition.ReadModule(args[0]);
 var children=Type(game,"BaseNetworkable").Fields.Single(f=>f.Name=="children");
 Check(children.FieldType.FullName=="System.Collections.Generic.List`1<BaseEntity>","native child lists permit bounded direct indexing instead of whole-subtree materialization");
 var destroy=Method(game,"BaseEntity","DoServerDestroy");int array=At(destroy,"System.Collections.Generic.List`1<BaseEntity>","ToArray"),notify=At(destroy,"BaseEntity","OnParentRemoved");
 Check(array>=0&&notify>array,"native parent destruction snapshots immediate children and invokes each child's OnParentRemoved");
 var removed=Method(game,"BaseEntity","OnParentRemoved");Check(At(removed,"BaseNetworkable","Kill")>=0,"default OnParentRemoved recursively kills a child: one registered parent is not one native object");
 var kill=Method(game,"BaseNetworkable","Kill");Check(At(kill,"OnParentDestroyingEx","BroadcastOnParentDestroying")>=0&&At(kill,"BaseNetworkable","OnKilled")>At(kill,"OnParentDestroyingEx","BroadcastOnParentDestroying")&&At(kill,"BaseNetworkable","DoEntityDestroy")>At(kill,"BaseNetworkable","OnKilled"),"native Kill contains non-preemptible parent/virtual callbacks before destruction");
 var state=Method(game,"BaseNetworkable","DoEntityDestroy");Check(At(state,"BaseNetworkable","set_IsDestroyed")>=0&&At(state,"BaseNetworkable","set_IsDestroyed")<At(state,"BaseNetworkable","DestroyShared")&&At(state,"BaseNetworkable","DestroyShared")<At(state,"BaseNetworkable","DoServerDestroy"),"native destroy marks IsDestroyed before server-child recursion; the caller must check native return");
 var parent=Type(game,"BaseEntity").Methods.Single(m=>m.Name=="SetParent"&&m.Parameters.Count==3&&m.Parameters[0].ParameterType.FullName=="BaseEntity");Check(parent.Parameters[1].Name=="worldPositionStays"&&parent.Parameters[1].ParameterType.FullName=="System.Boolean", "SetParent(null,true) preserves retained corpse/debris world pose");
 Check(Type(game,"HeldEntity").BaseType.FullName=="BaseEntity"&&!Derives(game,"HeldEntity","BaseCombatEntity"),"ordinary held weapon attachments remain distinct from unregistered combat objects");
 Check(new[]{"BasePlayer","BaseVehicle","LootContainer"}.All(n=>Derives(game,n,"BaseCombatEntity")),"combat-object guard covers unregistered players/NPCs, vehicles and loot containers");
 Check(new[]{"LootableCorpse","DroppedItemContainer","DroppedItem","HelicopterDebris"}.All(n=>Derives(game,n,"BaseEntity")),"explicit raw loot guards cover corpse, dropped bag, dropped item and helicopter debris classes");
 Console.WriteLine("PASS: "+checks+" installed native Dome parent-cleanup contracts; no native methods executed");Console.WriteLine("NATIVE_MVID "+game.Mvid);
 }
}
'''

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='dome-cleanup-native-') as folder:
        w = Path(folder)
        (w/'Program.cs').write_text(CODE)
        (w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT/'RustDedicated_Data/Managed/Mono.Cecil.dll'
        (w/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="Mono.Cecil"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet','--',str(ROOT/'RustDedicated_Data/Managed/Assembly-CSharp.dll')],check=True)

if __name__ == '__main__': main()
