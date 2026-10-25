#!/usr/bin/env python3
"""Inspect installed dungeon IL contracts offline without executing Unity APIs."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
CODE = r'''
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mono.Cecil;
using Mono.Cecil.Cil;

class Inspect {
 static readonly JsonSerializerOptions JsonOptions=new JsonSerializerOptions {NumberHandling=JsonNumberHandling.AllowNamedFloatingPointLiterals};
 static TypeDefinition Type(ModuleDefinition m,string n) => m.GetTypes().Single(t=>t.FullName==n);
 static MethodDefinition Method(ModuleDefinition m,string t,string n) => Type(m,t).Methods.Single(x=>x.Name==n);
 static bool Calls(MethodDefinition m,string type,string name) => m.HasBody && m.Body.Instructions.Any(i=>i.Operand is MethodReference r&&r.DeclaringType.FullName==type&&r.Name==name);
 static object Constant(Instruction i) {
  if(i==null)return null;
  switch(i.OpCode.Code){
   case Code.Ldc_I4_M1:return -1;case Code.Ldc_I4_0:return 0;case Code.Ldc_I4_1:return 1;
   case Code.Ldc_I4_2:return 2;case Code.Ldc_I4_3:return 3;case Code.Ldc_I4_4:return 4;
   case Code.Ldc_I4_5:return 5;case Code.Ldc_I4_6:return 6;case Code.Ldc_I4_7:return 7;
   case Code.Ldc_I4_8:return 8;case Code.Ldc_I4_S:case Code.Ldc_I4:case Code.Ldc_R4:
   case Code.Ldc_R8:case Code.Ldc_I8:return i.Operand;default:return null;
  }
 }
 static object Operand(Instruction i) {
  if(i.Operand is Instruction target)return target.Offset;
  if(i.Operand is Instruction[] targets)return targets.Select(t=>t.Offset).ToArray();
  if(i.Operand is MemberReference member)return member.FullName;
  if(i.Operand is ParameterDefinition p)return "parameter:"+p.Index;
  if(i.Operand is VariableDefinition v)return "local:"+v.Index;
  return i.Operand;
 }
 static object Summary(MethodDefinition m) {
  var instructions=m.HasBody?m.Body.Instructions.ToArray():Array.Empty<Instruction>();
  string normalized=JsonSerializer.Serialize(instructions.Select(i=>new {op=i.OpCode.Name,arg=Operand(i)}),JsonOptions);
  return new {signature=m.FullName,is_public=m.IsPublic,
   il_sha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant(),
   instruction_count=instructions.Length,
   calls=instructions.Where(i=>i.Operand is MethodReference).Select(i=>((MethodReference)i.Operand).FullName).Distinct().ToArray(),
   fields=instructions.Where(i=>i.Operand is FieldReference).Select(i=>((FieldReference)i.Operand).FullName).Distinct().ToArray(),
   constants=instructions.Select(Constant).Where(v=>v!=null).Distinct().ToArray()};
 }
 static object Scan(string path) {
  using var game=ModuleDefinition.ReadModule(path);
  var contracts=new Dictionary<string,bool>();
  contracts["cells_are_plain_components"]=Type(game,"ProceduralDungeonCell").BaseType.FullName=="BaseMonoBehaviour";
  contracts["cells_use_CreatePrefab"]=Calls(Method(game,"ProceduralDynamicDungeon","CellInstantiate"),"GameManager","CreatePrefab");
  contracts["cells_do_not_use_CreateEntity"]=!Calls(Method(game,"ProceduralDynamicDungeon","CellInstantiate"),"GameManager","CreateEntity");
  contracts["server_init_assigns_random_seed"]=Calls(Method(game,"ProceduralDynamicDungeon","ServerInit"),"UnityEngine.Random","Range");
  contracts["grid_has_connectivity_culling"]=Calls(Method(game,"ProceduralDynamicDungeon","GenerateGrid"),"ProceduralDynamicDungeon","HasPathToEntrance");
  contracts["grid_instantiates_selected_cell"]=Calls(Method(game,"ProceduralDynamicDungeon","GenerateGrid"),"ProceduralDynamicDungeon","CellInstantiate");
  contracts["seed_saved_as_baseseed"]=Method(game,"ProceduralDynamicDungeon","Save").Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="baseseed");
  contracts["post_load_regenerates"]=Calls(Method(game,"ProceduralDynamicDungeon","PostServerLoad"),"ProceduralDynamicDungeon","DoGeneration");
  contracts["root_destroy_calls_KillPlayers"]=Calls(Method(game,"ProceduralDynamicDungeon","DoServerDestroy"),"ProceduralDynamicDungeon","KillPlayers");
  contracts["root_destroy_retires_cells"]=Calls(Method(game,"ProceduralDynamicDungeon","DestroyShared"),"ProceduralDynamicDungeon","RetireAllCells");
  contracts["native_nav_routine_started"]=Calls(Method(game,"ProceduralDynamicDungeon","DoGeneration"),"ProceduralDynamicDungeon","UpdateNavMesh");
  contracts["spawn_scheduled_separately_from_nav"]=Calls(Method(game,"ProceduralDynamicDungeon","DoGeneration"),"FacepunchBehaviour","Invoke");
  contracts["has_current_network_allocator"]=Type(game,"ProceduralDynamicDungeon").Methods.Any(m=>m.Name=="TryFindFreeNetworkGroup");
  contracts["portal_spawn_links_root"]=Calls(Method(game,"HalloweenDungeon","SpawnSubEntities"),"GameManager","CreateEntity");
  contracts["generation_has_no_direct_halloween_switch_read"]=!new[]{"ProceduralDynamicDungeon","HalloweenDungeon"}.SelectMany(t=>Type(game,t).Methods).Where(m=>m.HasBody).SelectMany(m=>m.Body.Instructions).Any(i=>i.Operand is FieldReference f&&f.DeclaringType.FullName=="ConVar.Halloween");
  var wanted=new Dictionary<string,string[]>{
   ["ProceduralDynamicDungeon"]=new[]{"ServerInit","DoGeneration","GenerateGrid","SetEntrance","GetEntranceIndex","GetGridState","CanSeeEntrance","CellInstantiate","TryFindFreeNetworkGroup","CreateAIZ","InitSpawnGroups","Save","Load","PostServerLoad","DoServerDestroy","DestroyShared","RetireAllCells","GetEntitiesInside","KillPlayers"},
   ["HalloweenDungeon"]=new[]{"ServerInit","SpawnSubEntities","UsePortal","Update","AnyPlayersInside","ClearAllEntitiesInDungeon","Save","Load","DoServerDestroy"},
   ["BasePortal"]=new[]{"UsePortal","RPC_UsePortal","LinkPortal"},
   ["MonumentNavMesh"]=new[]{"OnEnable","GetBounds","UpdateNavMeshAndWait","get_IsBuilding"},
   ["SpawnGroup"]=new[]{"Awake","Spawn","GetSpawnPoint","WantsTimedSpawn","Clear"}
  };
  var types=new List<object>();
  foreach(var pair in wanted){var t=Type(game,pair.Key);types.Add(new {
   name=t.FullName,base_type=t.BaseType.FullName,
   fields=t.Fields.Select(f=>new{name=f.Name,type=f.FieldType.FullName,is_public=f.IsPublic,is_static=f.IsStatic}).ToArray(),
   methods=t.Methods.Where(m=>pair.Value.Contains(m.Name)).Select(Summary).ToArray()});}
  var defaults=new Dictionary<string,object>();
  foreach(string n in new[]{"ConVar.Halloween","HalloweenDungeon","ProceduralDynamicDungeon"}){
   foreach(var m in Type(game,n).Methods.Where(m=>m.IsConstructor&&m.HasBody)){
    foreach(var i in m.Body.Instructions.Where(i=>i.OpCode.Code==Code.Stfld||i.OpCode.Code==Code.Stsfld)){
     if(i.Operand is FieldReference f&&f.DeclaringType.FullName==n){var v=Constant(i.Previous);if(v!=null)defaults[n+"."+f.Name]=v;}
    }
   }
  }
  var expected=contracts.Where(x=>x.Key!="has_current_network_allocator").All(x=>x.Value);
  using var stream=File.OpenRead(path);
  return new {sha256=Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(),mvid=game.Mvid,
   expected_contracts_present=expected,contracts,constructor_defaults=defaults,types};
 }
 public static void Main(string[] a){Console.WriteLine(JsonSerializer.Serialize(a.Select(Scan).ToArray(),JsonOptions));}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    parser.add_argument('--assembly', type=Path, default=ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll')
    parser.add_argument('--baseline-assembly', type=Path)
    args = parser.parse_args()
    assemblies = [args.assembly.resolve()]
    if args.baseline_assembly:
        assemblies.append(args.baseline_assembly.resolve())
    for assembly in assemblies:
        if not assembly.is_file():
            parser.error(f'Assembly missing: {assembly}')
    cecil = ROOT / 'RustDedicated_Data/Managed/Mono.Cecil.dll'
    with tempfile.TemporaryDirectory(prefix='dungeon-native-inspection-') as folder:
        work = Path(folder)
        (work / 'Program.cs').write_text(CODE)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Inspect.csproj').write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup>'
            f'<Reference Include="Mono.Cecil"><HintPath>{escape(str(cecil))}</HintPath>'
            '</Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'build', str(work / 'Inspect.csproj'), '--verbosity', 'quiet'],
                       check=True, capture_output=True, text=True, timeout=120)
        output = subprocess.check_output([args.dotnet, str(work / 'bin/Debug/net8.0/Inspect.dll'),
                                          *map(str, assemblies)], text=True, timeout=60)
    reports = json.loads(output)
    print(json.dumps(dict(scope='IL metadata only; no native game methods executed', reports=reports),
                     ensure_ascii=False, indent=2))
    if not reports[0]['expected_contracts_present'] or not reports[0]['contracts']['has_current_network_allocator']:
        raise SystemExit('Current assembly differs from reviewed contracts; review before implementing')


if __name__ == '__main__':
    main()
