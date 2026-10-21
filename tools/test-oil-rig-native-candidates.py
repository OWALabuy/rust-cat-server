#!/usr/bin/env python3
"""Production oil-rig entity candidate lifecycle and live geometry with a large unrelated scene."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.Linq;using System.Collections.Generic;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));}
class Transform{public Vector3 position;}
class Scene:List<BaseNetworkable>{public static long Visits;public new IEnumerator<BaseNetworkable> GetEnumerator(){foreach(var entity in (List<BaseNetworkable>)this){Visits++;yield return entity;}}}
class BaseNetworkable{public static Scene serverEntities=new();}
class BaseEntity:BaseNetworkable{public bool IsDestroyed;public ulong OwnerID;public Transform transform=new();}
class StorageContainer:BaseEntity{}class HackableLockedCrate:StorageContainer{}class HumanNPC:BaseEntity{}class BaseVehicle:BaseEntity{}class Door:BaseEntity{}class CardReader:BaseEntity{}
class FaultyDoor:Door{public bool Fail;public override int GetHashCode(){if(Fail)throw new Exception("index failure");return base.GetHashCode();}}
class Test{
 void PrintError(string message){}
 MEMBERS
 static int checks;static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static void Main(){var p=new Test();for(int i=0;i<100000;i++)BaseNetworkable.serverEntities.Add(new BaseEntity());var main=new HackableLockedCrate();var npc=new HumanNPC();var vehicle=new BaseVehicle();var reader=new CardReader();var door=new Door();door.transform.position=new(1,2,3);BaseNetworkable.serverEntities.AddRange(new BaseNetworkable[]{main,npc,vehicle,reader,door});p.RebuildNativeCandidates();Check(p.nativeCandidatesReady&&p.nativeCrates.Count==1&&p.nativeNpcs.Count==1&&p.nativeVehicles.Count==1&&p.nativeReaders.Count==1&&p.nativeDoors.Count==1,"bootstrap indexes exact types beside 100000 unrelated entities");Scene.Visits=0;for(int i=0;i<10000;i++){if(p.NearEntity<Door>(new(1,2,3),.1f)!=door||p.NearEntity<CardReader>(new(),.1f)!=reader)throw new Exception("local exact lookup failed");}Check(Scene.Visits==0,"20000 doorway/reader lookups do not enumerate global entities");
 var playerDoor=new Door{OwnerID=123};playerDoor.transform.position=door.transform.position;p.ChangeNativeCandidate(playerDoor,true);Check(p.NearEntity<Door>(new(1,2,3),.1f)==null,"player-owned additional door still causes the original ambiguity rejection");playerDoor.IsDestroyed=true;p.ChangeNativeCandidate(playerDoor,false);Check(p.NearEntity<Door>(new(1,2,3),.1f)==door,"destroy removes only the exact replacement identity");p.ChangeNativeCandidate(door,true);p.ChangeNativeCandidate(door,true);Check(p.nativeDoors.Count==1,"repeated spawn notifications cannot duplicate candidates");
 vehicle.transform.position=new(100,0,0);Check(p.nativeVehicles.Any(x=>Vector3.Distance(x.transform.position,new())>99),"moving vehicles use live transforms rather than cached authorization positions");door.transform.position=new(9,0,0);Check(p.NearEntity<Door>(new(1,2,3),.1f)==null&&p.NearEntity<Door>(new(9,0,0),.1f)==door,"moved doors retain exact fresh geometry checks");door.IsDestroyed=true;Check(p.NearEntity<Door>(new(9,0,0),.1f)==null,"destroyed candidate is rejected even before its removal hook");p.ChangeNativeCandidate(door,false);var replacement=new Door();replacement.transform.position=new(9,0,0);p.ChangeNativeCandidate(replacement,true);Check(p.NearEntity<Door>(new(9,0,0),.1f)==replacement,"replacement scene object is indexed independently of destroyed predecessor");
 p.ChangeNativeCandidate(main,false);p.ChangeNativeCandidate(npc,false);p.ChangeNativeCandidate(vehicle,false);p.ChangeNativeCandidate(reader,false);Check(p.nativeCrates.Count==0&&p.nativeNpcs.Count==0&&p.nativeVehicles.Count==0&&p.nativeReaders.Count==0,"all tracked candidate families retire by exact object");
 var broken=new FaultyDoor{Fail=true};Check(!p.ChangeNativeCandidate(broken,true)&&!p.nativeCandidatesReady&&p.nativeDoors.Contains(replacement),"index update fault stops new activity without discarding existing reference/protection evidence");BaseNetworkable.serverEntities.Add(broken);p.RebuildNativeCandidates();Check(!p.nativeCandidatesReady,"bootstrap cannot overwrite an inner index failure with ready=true");broken.Fail=false;p.RebuildNativeCandidates();Check(p.nativeCandidatesReady,"healthy rebuild restores readiness");
 bool rejected=false;try{p.NativeCandidates<StorageContainer>();}catch(InvalidOperationException){rejected=true;}Check(rejected,"new unindexed lookup type cannot silently fall back to a world scan");p.ClearNativeCandidates();Check(!p.nativeCandidatesReady&&p.nativeCrates.Count==0&&p.nativeDoors.Count==0&&p.nativeNpcs.Count==0&&p.nativeVehicles.Count==0&&p.nativeReaders.Count==0,"unload clears every family and readiness");Console.WriteLine("PASS: "+checks+" production oil-rig native candidate/geometry/ambiguity/failure/lifecycle checks");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/OilRigWaves.cs').read_text();pieces=[source.split('// BEGIN RIG NATIVE CANDIDATES')[1].split('// END RIG NATIVE CANDIDATES')[0]]
    for name in ('ChangeNativeCandidate','ClearNativeCandidates','RebuildNativeCandidates','NativeCandidates','NearEntity'):
        match=re.search(r'^        private [^\n]+\b'+name+r'(?:<T>)?\(',source,re.M);pieces.append(helper.member(source,source[match.start():source.index('(',match.start())+1].strip()))
    assert 'ChangeNativeCandidate(entity, true);' in source.split('private void OnEntitySpawned(',1)[1].split('private void OnCorpsePopulate',1)[0]
    assert 'ChangeNativeCandidate(entity, false);' in source.split('private void OnEntityKill(',1)[1].split('// END REWARD REMOVAL',1)[0]
    assert source.count('BaseNetworkable.serverEntities')==2,'only cold bootstrap and exact network-ID Find may touch the entity realm'
    assert 'nativeCandidatesReady' in source.split('private bool Dependencies()',1)[1].split('private void CacheCardSkins',1)[0]
    assert 'nativeCandidatesReady' not in source.split('private bool ProtectionDependencies()',1)[1].split('private bool Dependencies()',1)[0]
    program=CODE.replace(' MEMBERS','\n'.join(pieces))
    with tempfile.TemporaryDirectory(prefix='rig-native-index-tests-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(program);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
