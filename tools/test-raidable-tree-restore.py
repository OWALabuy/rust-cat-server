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
    hive_start = source.index('private void HandleHiveAt(')
    hive_end = source.index('{', hive_start) + 1
    depth = 1
    while depth:
        depth += (source[hive_end] == '{') - (source[hive_end] == '}')
        hive_end += 1
    production += '\n' + source[hive_start:hive_end]
    code = r'''
using System;using System.Collections.Generic;
struct Vector3{public int Value;public static Vector3 zero=>default(Vector3);}struct Quaternion{}
class Transform{public Vector3 position;public Quaternion rotation;}
class BaseEntity{public bool Dead;public Transform transform=new Transform();public string PrefabName="tree";public virtual void Spawn(){}public void SendNetworkUpdateImmediate(){Updates++;}public void SendNetworkUpdate(){Updates++;}public int Updates;public void DelayedSafeKill(){Dead=true;}}
class Ref{public string guid;public bool isValid=>!string.IsNullOrEmpty(guid);}
class NaturalBeehive:BaseEntity{public object inventory=new object();}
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
static List<NaturalBeehive> hives=new List<NaturalBeehive>();static int Clears;static void ClearInventory(object x){Clears++;}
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
 var host=new Test();var one=new NaturalBeehive();var two=new NaturalBeehive();var unrelated=new NaturalBeehive();var dead=new NaturalBeehive{Dead=true};var tree=new TreeEntity{treeAdditionRefs=new List<BaseEntity>{one,two}};
 hives=new List<NaturalBeehive>{dead,one,unrelated,two};Clears=0;host.HandleHiveAt(tree,true);
 Check(one.Dead&&two.Dead&&Clears==2,"all linked live hives cleared and removed exactly once");Check(hives.Count==1&&ReferenceEquals(hives[0],unrelated)&&!unrelated.Dead,"unrelated hive retained while dead references pruned");
 one=new NaturalBeehive();two=new NaturalBeehive();tree=new TreeEntity{treeAdditionRefs=new List<BaseEntity>{one,two}};tree.transform.position=new Vector3{Value=12};hives=new List<NaturalBeehive>{one,two};Clears=0;host.HandleHiveAt(tree,false);
 Check(!one.Dead&&!two.Dead&&Clears==0&&one.transform.position.Value==12&&two.transform.position.Value==12,"multiple surviving linked hives move back without inventory loss");Check(hives.Count==0&&one.Updates==1&&two.Updates==1,"restored hive bookkeeping ends without duplicate update");
 hives.Add(unrelated);host.HandleHiveAt(new TreeEntity(),true);Check(hives.Count==1&&!unrelated.Dead,"missing tree addition list cannot clear unrelated hives");
 host.HandleHiveAt(new TreeEntity{treeAdditionRefs=new List<BaseEntity>()},true);Check(hives.Count==1&&!unrelated.Dead,"empty tree addition list cannot claim a nearby hive");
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
