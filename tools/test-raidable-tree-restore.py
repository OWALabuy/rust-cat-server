#!/usr/bin/env python3
"""Exercise RaidableBases' production tree restoration with entity stand-ins."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/third-party/raidable-bases/RaidableBases.cs').read_text()
    start = source.index('public class RespawnInfo')
    end = source.index('{', start) + 1
    depth = 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    production = source[start:end]
    code = r'''
using System;using System.Collections.Generic;
struct Vector3{public int Value;}struct Quaternion{}
class Transform{public Vector3 position;public Quaternion rotation;}
class BaseEntity{public bool Dead;public Transform transform=new Transform();public string PrefabName="tree";public virtual void Spawn(){}}
class Ref{public string guid;public bool isValid=>!string.IsNullOrEmpty(guid);}
class VineSwingingTree:BaseEntity{public Ref StumpPrefab=new Ref();}
class TreeEntity:BaseEntity{
 public class TreeAdditionSpawnData{}
 public TreeAdditionSpawnData[] treeAdditions;public List<BaseEntity> treeAdditionRefs;public float treeAdditionSpawnChance;
 public TreeAdditionSpawnData[] AtSpawn;public float ChanceAtSpawn;
 public override void Spawn(){AtSpawn=treeAdditions;ChanceAtSpawn=treeAdditionSpawnChance;}
}
static class Extensions{public static bool IsKilled(this BaseEntity e)=>e==null||e.Dead;public static bool Is(this BaseEntity e,out BaseEntity value){value=e;return e!=null;}}
class Factory{public BaseEntity Next;public int Calls;public BaseEntity CreateEntity(string p,Vector3 v,Quaternion q){Calls++;return Next;}}
static class GameManager{public static Factory server=new Factory();}
class Test{
static int checks;static void Check(bool ok,string message){if(!ok)throw new Exception(message);checks++;}
PRODUCTION
static void Main(){
 var additions=new[]{new TreeEntity.TreeAdditionSpawnData(),new TreeEntity.TreeAdditionSpawnData()};
 var original=new TreeEntity{treeAdditions=additions,treeAdditionSpawnChance=.25f,treeAdditionRefs=new List<BaseEntity>{new BaseEntity()}};
 var saved=new RespawnInfo(original);original.Dead=true;var restored=new TreeEntity();GameManager.server.Next=restored;saved.Respawn();
 Check(ReferenceEquals(restored.AtSpawn,additions)&&restored.ChanceAtSpawn==1,"existing tree additions restored during spawn");
 Check(ReferenceEquals(restored.treeAdditions,additions)&&restored.treeAdditionSpawnChance==.25f,"original prefab array and chance restored after spawn");
 original=new TreeEntity{treeAdditions=additions,treeAdditionSpawnChance=.7f,treeAdditionRefs=new List<BaseEntity>{new BaseEntity{Dead=true}}};saved=new RespawnInfo(original);original.Dead=true;restored=new TreeEntity();GameManager.server.Next=restored;saved.Respawn();
 Check(restored.AtSpawn==null&&restored.ChanceAtSpawn==0,"dead additions do not respawn or duplicate");
 Check(ReferenceEquals(restored.treeAdditions,additions)&&restored.treeAdditionSpawnChance==.7f,"no-addition tree still retains its original definition");
 original=new TreeEntity{treeAdditionSpawnChance=.5f};saved=new RespawnInfo(original);original.Dead=true;restored=new TreeEntity();GameManager.server.Next=restored;saved.Respawn();
 Check(restored.AtSpawn==null&&restored.ChanceAtSpawn==0,"missing addition list is safe");
 GameManager.server.Next=null;saved.Respawn();Check(true,"failed native entity creation leaves no null dereference");
 var live=new BaseEntity();live.transform.position=new Vector3{Value=7};saved=new RespawnInfo(live);live.transform.position=new Vector3{Value=99};int calls=GameManager.server.Calls;saved.Respawn();
 Check(live.transform.position.Value==7&&calls==GameManager.server.Calls,"surviving entity moves back without creating a duplicate");
 var vine=new VineSwingingTree();vine.StumpPrefab.guid="stump";saved=new RespawnInfo(vine);Check(!vine.StumpPrefab.isValid,"vine stump disabled during displacement");saved.Respawn();Check(vine.StumpPrefab.guid=="stump","surviving vine stump definition restored");
 Console.WriteLine("PASS: "+checks+" production tree/vine restoration checks; stand-ins do not prove Unity spawn behavior.");
}}
'''.replace('PRODUCTION', production)
    with tempfile.TemporaryDirectory(prefix='raidable-tree-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(code)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = work / 'Test.csproj'
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(project), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
