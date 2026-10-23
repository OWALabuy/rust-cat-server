#!/usr/bin/env python3
"""Installed Rust parent/rider/CH47/reset contracts; never executes game natives."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('native',ROOT/'tools/test-dome-cleanup-native.py');native=importlib.util.module_from_spec(spec);spec.loader.exec_module(native)
EXTRA=r'''
 var disable=Method(game,"BaseAIBrain","SetEnabled");Check(disable.Body.Instructions.Any(i=>i.OpCode.Code==Code.Stfld&&i.Operand is FieldReference f&&f.Name=="disabled"),"brain SetEnabled(false) sets the native disabled gate");
 var think=Method(game,"BaseAIBrain","Think");int disabled=think.Body.Instructions.ToList().FindIndex(i=>i.Operand is FieldReference f&&f.Name=="disabled");int stateThink=think.Body.Instructions.ToList().FindIndex(i=>i.Operand is MethodReference m&&m.Name=="StateThink");Check(disabled>=0&&stateThink>disabled,"native disabled check precedes cached-target StateThink/attack work");
 var burst=Method(game,"NPCPlayer","CancelBurst");Check(burst.IsPublic&&burst.Body.Instructions.Any(i=>i.OpCode.Code==Code.Stfld&&i.Operand is FieldReference f&&f.Name=="triggerEndTime"),"public CancelBurst(0) truncates pending weapon trigger time");
 var stopNav=Method(game,"BaseNavigator","Stop");Check(stopNav.IsPublic&&At(stopNav,"BaseNavigator","SetCurrentNavigationType")>=0,"public navigator Stop clears active navigation after cancelling movement tick");

 var ensure=Method(game,"BasePlayer","EnsureDismounted");int dismount=At(ensure,"BaseMountable","DismountPlayer");Check(dismount>=0&&ensure.Body.Instructions[dismount-1].OpCode.Code==Code.Ldc_I4_0,"EnsureDismounted uses lite=false, so cleanup selects direct single-seat lite=true instead");
 var seat=Type(game,"BaseMountable").Methods.Single(m=>m.Name=="DismountPlayer"&&m.Parameters.Count==2);Check(seat.Parameters[1].Name=="lite","lite dismount flag is named by installed native signature; no all-passenger override requested");
 var spawnSeat=Method(game,"BaseVehicle","SpawnMountPoint");Check(At(spawnSeat,"GameManager","CreateEntity")>=0&&At(spawnSeat,"BaseEntity","SetParent")>=0&&At(spawnSeat,"BaseNetworkable","Spawn")>=0,"native aircraft mountpoints are parented spawned entities, so they need separate cleanup discovery");
 var isSeat=Method(game,"BaseVehicle","IsVehicleMountPoint");Check(At(isSeat,"BaseVehicle","get_allMountPoints")>=0,"exact native seat membership can be verified on the frozen original vehicle");
 var ch=Type(game,"CH47HelicopterAIController");Check(ch.BaseType.FullName=="CH47Helicopter"&&ch.Methods.Single(m=>m.Name=="SpawnPassenger").ReturnType.FullName=="System.Void","supported CH47 controller and void exact passenger creation remain installed");
 var mass=Method(game,"CH47HelicopterAIController","DismountAllPlayers");Check(At(mass,"BaseCombatEntity","Hurt")>=0,"CH47 mass dismount can hurt all mounted NPCs: cleanup must remove registered children first");
 var spawn=Method(game,"CH47HelicopterAIController","SpawnInternal");Check(At(spawn,"BaseMountable","AttemptMount")>At(spawn,"BaseNetworkable","Spawn"),"HumanNPC mount follows Spawn; ownership exists before possible native mount callback");
 var resets=Type(game,"PuzzleReset").Fields.Single(f=>f.Name=="AllResets");Check(resets.FieldType.FullName.EndsWith("<PuzzleReset>"),"AllResets supports Count and explicitly capped current candidate snapshot");
 var groups=Method(game,"PuzzleReset","GetSpawnGroups");Check(groups.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.DeclaringType.FullName=="Vis"&&m.Name=="Components"),"one reset spatial query is an indivisible Vis.Components unit; outer candidate join is sliced");
 var parentRemoved=Method(game,"BasePlayer","OnParentRemoved");Check(At(parentRemoved,"BaseEntity","OnParentRemoved")>=0&&At(parentRemoved,"BaseEntity","SetParent")>=0,"player/NPC parent removal differs: explicit real-player detachment precedes parent Kill");
'''
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');a=p.parse_args();code=native.CODE.replace(' Console.WriteLine("PASS: "+checks+" installed native Dome parent-cleanup contracts;',EXTRA+' Console.WriteLine("PASS: "+checks+" installed native oil scene parent/CH47/rider/reset contracts;')
 with tempfile.TemporaryDirectory(prefix='oil-scene-native-') as folder:
  w=Path(folder);(w/'Program.cs').write_text(code);(w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=ROOT/'RustDedicated_Data/Managed/Mono.Cecil.dll';(w/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="Mono.Cecil"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([a.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet','--',str(ROOT/'RustDedicated_Data/Managed/Assembly-CSharp.dll')],check=True)
if __name__=='__main__':main()
