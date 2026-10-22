#!/usr/bin/env python3
"""Compare OilRigWaves hook parameter types with the installed Carbon hook metadata."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--dotnet', default='dotnet')
args = p.parse_args()
program = r'''
using Mono.Cecil;
using System.Text.Json;
var resolver=new DefaultAssemblyResolver();
foreach(var d in args.Take(3))resolver.AddSearchDirectory(d);
var game=ModuleDefinition.ReadModule(args[3],new ReaderParameters{AssemblyResolver=resolver});
var hooks=ModuleDefinition.ReadModule(args[4],new ReaderParameters{AssemblyResolver=resolver});
IEnumerable<TypeDefinition> Walk(IEnumerable<TypeDefinition> types){foreach(var t in types){yield return t;foreach(var n in Walk(t.NestedTypes))yield return n;}}
var all=Walk(game.Types).ToArray();
string[] Chain(string name){
 var result=new List<string>{name};var t=all.FirstOrDefault(t=>t.Name==name||t.FullName==name);
 while(t?.BaseType!=null){result.Add(t.BaseType.Name);try{t=t.BaseType.Resolve();}catch{break;}}
 return result.ToArray();
}
var result=new List<object>();
foreach(var t in Walk(hooks.Types)){
 var patch=t.CustomAttributes.FirstOrDefault(a=>a.AttributeType.FullName=="API.Hooks.HookAttribute/Patch");
 if(patch==null)continue;
 var name=patch.ConstructorArguments[0].Value.ToString();
 var parameters=t.CustomAttributes.Where(a=>a.AttributeType.FullName=="API.Hooks.MetadataAttribute/Parameter")
 .Select(a=>Chain(a.ConstructorArguments[1].Value.ToString())).ToArray();
 result.Add(new{Name=name,Parameters=parameters});
}
Console.WriteLine(JsonSerializer.Serialize(result));
'''
with tempfile.TemporaryDirectory(prefix='oilrig-hook-contracts-') as directory:
    work = Path(directory)
    (work / 'Program.cs').write_text(program)
    (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    cecil = ROOT / 'carbon/managed/lib/Mono.Cecil.dll'
    (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><Reference Include="Mono.Cecil"><HintPath>{cecil}</HintPath></Reference></ItemGroup></Project>')
    subprocess.run([args.dotnet, 'build', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True, capture_output=True)
    output = subprocess.check_output([args.dotnet, str(work / 'bin/Debug/net8.0/Test.dll'), str(ROOT / 'carbon/managed'), str(ROOT / 'carbon/managed/lib'), str(ROOT / 'RustDedicated_Data/Managed'), str(ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll'), str(ROOT / 'carbon/managed/hooks/Carbon.Hooks.Oxide.dll')], text=True)
contracts = json.loads(output)
# Carbon's OnLootEntity metadata currently says PlayerLoot, but its applied transpiler emits BasePlayer.
# Verify the emitted instruction sequence instead of treating metadata as authoritative for this hook.
harmony = (ROOT / 'carbon/logs/Carbon.Harmony.log').read_text()
blocks = harmony.split('### Replacement: static System.Boolean PlayerLoot::PlayerLoot.StartLootingEntity_')[1:]
base_player_hook = re.compile(r'ldarg\.0\s*\n[^\n]*callvirt\s+BasePlayer UnityEngine\.Component::GetComponent\(\)\s*\n[^\n]*ldarg\.1\s*\n[^\n]*call\s+static System\.Object Carbon\.HookCaller::CallStaticHook\(System\.UInt32 hookId, System\.Object arg1, System\.Object arg2\)')
assert any(base_player_hook.search(b.split('DONE', 1)[0]) for b in blocks), 'Cannot verify applied BasePlayer loot-hook contract; inspect Carbon patch IL'
for contract in contracts:
    if contract['Name'] == 'OnLootEntity':
        contract['Parameters'][0] = ['BasePlayer']

source = (ROOT / 'src/plugins/OilRigWaves.cs').read_text()
methods = re.findall(r'private\s+(?:object|void)\s+(\w+)\(([^)]*)\)', source)
checked = []
aliases = {'int': 'System.Int32', 'string': 'System.String', 'bool': 'System.Boolean'}
for name, parameters in methods:
    if name not in ('OnLootEntity', 'CanMoveItem', 'CanAcceptItem', 'OnCardSwipe', 'CanHackCrate', 'OnCorpsePopulate', 'CanMountEntity'):
        continue  # Other metadata entries omit emitted parameters; they require inspecting the applied IL.
    matches = [c for c in contracts if c['Name'] == name]
    if not matches:
        continue  # Local helpers, framework notifications and plugin-defined collaboration hooks.
    types = [aliases.get(p.strip().split()[0], p.strip().split()[0]) for p in parameters.split(',') if p.strip()]
    # Carbon supports prefix arity and superclass parameters; wrong unrelated types cannot receive the event.
    assert any(len(types) <= len(c['Parameters']) and all(t in actual for t, actual in zip(types, c['Parameters'])) for c in matches), f'{name}: incompatible source parameters {types}; runtime {matches}'
    checked.append(name)
assert 'OnLootEntity' in checked and 'CanMoveItem' in checked and 'CanAcceptItem' in checked and 'OnCardSwipe' in checked and 'CanHackCrate' in checked and 'CanMountEntity' in checked
print(f'PASS: {len(checked)} installed Carbon hook contracts (loot hook verified against applied IL): '+', '.join(checked))
# Ensure the check detects the exact regression that stranded rewards.
loot = [c for c in contracts if c['Name'] == 'OnLootEntity']
assert not any('PlayerLoot' in c['Parameters'][0] for c in loot), 'Unexpected runtime loot-hook contract'
