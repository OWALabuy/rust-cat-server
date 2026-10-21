#!/usr/bin/env python3
"""Run production membership repair on entity substitutes; no server/world mutations."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--dotnet', default='dotnet')
parser.add_argument('--compile', action='store_true', help='Also compile against installed Rust/Carbon DLLs.')
args = parser.parse_args()
if args.compile:
    spec = importlib.util.spec_from_file_location('event_compile', ROOT / 'tools/compile-monument-events.py')
    compiler = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(compiler)
    if 'OilRigSpawnRestore' not in compiler.PLUGINS:
        compiler.PLUGINS += ('OilRigSpawnRestore',)
    sys.argv = ['compile', '--dotnet', args.dotnet, 'OilRigSpawnRestore']
    compiler.main()
source = (ROOT / 'src/plugins/OilRigSpawnRestore.cs').read_text()
repair = source.split('// BEGIN MEMBERSHIP REPAIR', 1)[1].split('\n', 1)[1].split('// END MEMBERSHIP REPAIR', 1)[0]
assert 'typeof(SpawnGroup).GetMethod("Spawn", Fields, null, new[] { typeof(int) }' in source
assert 'typeof(SaveRestore).GetMethod("Load"' in source and 'Postfix(bool __result)' in source
assert 'instance.Reconcile()' in source
assert 'inventory' not in repair and 'IsBeingHacked' not in repair and '.Kill(' not in repair
program = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
struct Vector3 {public float x,y,z;public static Vector3 operator -(Vector3 a,Vector3 b)=>new Vector3{x=a.x-b.x,y=a.y-b.y,z=a.z-b.z};}
class Transform {public Vector3 position;public Transform parent;public bool IsChildOf(Transform t)=>parent==t||parent!=null&&parent.IsChildOf(t);}
class MonumentInfo {public string name;public Transform transform=new Transform();}
class GameObject {
 public HackableLockedCrate crate;
 public T AddComponent<T>() where T:SpawnPointInstance,new(){var link=new T();crate.link=link;link.crate=crate;return link;}
}
class HackableLockedCrate {
 public bool IsDestroyed;public string PrefabName;public ulong OwnerID;public bool enableSaving=true;
 public Transform transform=new Transform();public GameObject gameObject;public SpawnPointInstance link;
 public int Items=12;public bool Hacking,Hacked,Looted;public long Deadline=456;
 public HackableLockedCrate(){gameObject=new GameObject{crate=this};}
 public T GetComponent<T>() where T:class=>link as T;
 public HackableLockedCrate SavedClone()=>new HackableLockedCrate{PrefabName=PrefabName,OwnerID=OwnerID,enableSaving=enableSaving,
 transform=new Transform{position=transform.position},Items=Items,Hacking=Hacking,Hacked=Hacked,Looted=Looted,Deadline=Deadline};
 public void Kill(){IsDestroyed=true;link?.OnDestroy();}
}
class SpawnPointInstance {
 public HackableLockedCrate Entity,crate;public SpawnGroup parentSpawnPointUser;public BaseSpawnPoint parentSpawnPoint;
 public bool notified,blockSpawnHandlerRespawns;
 public void OnDestroy(){if(notified){parentSpawnPointUser.ObjectRetired(this);parentSpawnPoint.RetireEvents++;parentSpawnPoint.SetSpawningActive(true);}}
}
class BaseSpawnPoint {
 public Transform transform=new Transform();public bool spawningActive=true,FailOnce,FailAlways;public int SpawnEvents,RetireEvents;
 public void SetSpawningActive(bool value){if(FailOnce||FailAlways){FailOnce=false;throw new Exception("availability write failed");}spawningActive=value;}
}
class GenericSpawnPoint:BaseSpawnPoint{}
class Resource {public string resourcePath;}
class Entry {public Resource prefab;}
class SpawnGroup {
 public string name="HackedCrateSpawn";public MonumentInfo Monument;public Transform transform=new Transform();
 public int maxPopulation=1;public List<Entry> prefabs=new List<Entry>();public BaseSpawnPoint[] spawnPoints;
 public List<SpawnPointInstance> SpawnInstances=new List<SpawnPointInstance>();public int currentPopulation=>SpawnInstances.Count;
 public void ObjectSpawned(SpawnPointInstance link)=>SpawnInstances.Add(link);
 public void ObjectRetired(SpawnPointInstance link)=>SpawnInstances.Remove(link);
}
class CountingCrates:System.Collections.Generic.IEnumerable<HackableLockedCrate>{
 List<HackableLockedCrate> values=new();public int Enumerations;public void Add(HackableLockedCrate c){values.Add(c);}public void Clear(){values.Clear();Enumerations=0;}
 public IEnumerator<HackableLockedCrate> GetEnumerator(){Enumerations++;return values.GetEnumerator();}System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
}
static class BaseNetworkable {public static CountingCrates serverEntities=new CountingCrates();}
static class Rust {public static class Application {public static bool isLoadingSave;}}
namespace UnityEngine {static class Object {public static void DestroyImmediate(SpawnPointInstance link){link.OnDestroy();link.crate.link=null;}}}
class Program {
 const string Native="assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_oilrig.prefab";
 const string Offshore="assets/bundled/prefabs/autospawn/monument/offshore/";
 const BindingFlags Fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
 static FieldInfo EntityField=typeof(SpawnPointInstance).GetField("Entity",Fields),UserField=typeof(SpawnPointInstance).GetField("parentSpawnPointUser",Fields),
 PointField=typeof(SpawnPointInstance).GetField("parentSpawnPoint",Fields),NotifiedField=typeof(SpawnPointInstance).GetField("notified",Fields),
 PointsField=typeof(SpawnGroup).GetField("spawnPoints",Fields),ActiveField=typeof(BaseSpawnPoint).GetField("spawningActive",Fields);
 static MethodInfo SetActive=typeof(BaseSpawnPoint).GetMethod("SetSpawningActive",Fields);
 List<MonumentInfo> Monuments=new List<MonumentInfo>();int restored,blocked;
 Dictionary<SpawnGroup,string> warnings=new Dictionary<SpawnGroup,string>();
 void Puts(string s){}void PrintWarning(string s){}
REPAIR
 static int checks;
 static void Check(bool ok,string name){checks++;if(!ok)throw new Exception(name);}
 static (Program p,SpawnGroup group,GenericSpawnPoint point,HackableLockedCrate crate) Setup(bool crate=true){
 BaseNetworkable.serverEntities.Clear();Rust.Application.isLoadingSave=false;
 var p=new Program();var m=new MonumentInfo{name=Offshore+"oilrig_2.prefab"};p.Monuments.Add(m);
 var g=new SpawnGroup{Monument=m};g.transform.parent=m.transform;
 var point=new GenericSpawnPoint();point.transform.parent=g.transform;g.spawnPoints=new[]{point};g.prefabs.Add(new Entry{prefab=new Resource{resourcePath=Native}});
 var c=new HackableLockedCrate{PrefabName=Native};if(crate)BaseNetworkable.serverEntities.Add(c);
 return(p,g,point,c);
 }
 static void Main(){
 var s=Setup();Check(s.p.BeforeSpawn(s.group),"unique saved native crate repaired");
 Check(s.group.currentPopulation==1&&Complete(s.crate.link,s.crate,s.group,s.point),"bidirectional registration and native respawn blocking");
 Check(s.crate.Items==12&&!s.crate.Hacking&&!s.crate.Hacked&&!s.crate.Looted&&s.crate.Deadline==456,"loot/hack/deadline untouched");
 Check(!s.point.spawningActive&&s.point.SpawnEvents==0,"availability restored without replaying spawn events");
 int worldScans=BaseNetworkable.serverEntities.Enumerations;
 for(int i=0;i<5;i++)Check(s.p.BeforeSpawn(s.group)&&s.group.currentPopulation==1&&s.p.restored==1,"repeat/reload idempotent");
 Check(BaseNetworkable.serverEntities.Enumerations==worldScans,"repeated native checks do not enumerate global entities");
 s.crate.Kill();Check(s.group.currentPopulation==0&&s.point.spawningActive&&s.point.RetireEvents==1,"native death retires once");
 Check(s.p.BeforeSpawn(s.group),"ordinary respawn allowed after removal");
 s=Setup();s.p.BeforeSpawn(s.group);var saved=s.crate.SavedClone();
 var restarted=Setup(false);BaseNetworkable.serverEntities.Add(saved);
 Check(restarted.p.BeforeSpawn(restarted.group)&&restarted.group.currentPopulation==1,"saved entity without link repaired on restart");
 Check(saved.Items==12&&saved.Deadline==456&&saved.link!=null,"save/restart preserves contents and settled timer");
 foreach(var state in new[]{(true,false,false),(false,true,false),(false,true,true)}){
 s=Setup();s.crate.Hacking=state.Item1;s.crate.Hacked=state.Item2;s.crate.Looted=state.Item3;
 Check(s.p.BeforeSpawn(s.group)&&s.crate.Hacking==state.Item1&&s.crate.Hacked==state.Item2&&s.crate.Looted==state.Item3&&s.crate.Items==12&&s.crate.Deadline==456,"cracking/hacked/looted state preserved separately");
 }
 s=Setup(false);Check(s.p.BeforeSpawn(s.group)&&s.group.currentPopulation==0,"fresh wipe/no box leaves native spawn enabled");
 s=Setup();BaseNetworkable.serverEntities.Add(new HackableLockedCrate{PrefabName=Native});
 Check(!s.p.BeforeSpawn(s.group)&&s.group.currentPopulation==0&&BaseNetworkable.serverEntities.All(c=>c.link==null&&!c.IsDestroyed&&c.Items==12),"duplicates block refill without deletion or selection");
 s=Setup();s.p.BeforeSpawn(s.group);var original=s.crate.link;var legacy=new HackableLockedCrate{PrefabName=Native};BaseNetworkable.serverEntities.Add(legacy);s.p.OnEntitySpawned(legacy);
 Check(!s.p.BeforeSpawn(s.group)&&s.group.currentPopulation==1&&s.crate.link==original&&legacy.link==null&&!legacy.IsDestroyed,"existing linked main and legacy duplicate retained on conflict");
 legacy.Kill();s.p.OnEntityKill(legacy);Check(s.p.BeforeSpawn(s.group)&&s.group.currentPopulation==1&&s.crate.Items==12,"explicit legacy cleanup clears conflict without changing main");
 s=Setup();s.crate.OwnerID=42;Check(!s.p.BeforeSpawn(s.group)&&s.crate.link==null,"owned crate fails closed");
 s=Setup();s.crate.enableSaving=false;Check(!s.p.BeforeSpawn(s.group)&&s.crate.link==null,"unsaved crate fails closed");
 s=Setup();s.crate.transform.parent=new Transform();Check(!s.p.BeforeSpawn(s.group)&&s.crate.link==null,"parented foreign crate fails closed");
 s=Setup();s.crate.link=new SpawnPointInstance();Check(!s.p.BeforeSpawn(s.group)&&s.group.currentPopulation==0,"partial link not silently rewritten");
 s=Setup();s.group.SpawnInstances.Add(new SpawnPointInstance());Check(!s.p.BeforeSpawn(s.group)&&s.crate.link==null,"foreign/stale group registration retained");
 s=Setup();s.group.maxPopulation=2;Check(!s.p.BeforeSpawn(s.group)&&s.crate.link==null,"changed capacity fails closed");
 s=Setup();s.group.prefabs[0].prefab.resourcePath="different";Check(!s.p.BeforeSpawn(s.group),"changed prefab fails closed");
 s=Setup();s.group.spawnPoints=new[]{s.point,new GenericSpawnPoint()};Check(!s.p.BeforeSpawn(s.group),"multiple spawn points fail closed");
 s=Setup();s.group.Monument.name="other";Check(s.p.BeforeSpawn(s.group)&&s.crate.link==null,"unrelated monument untouched");
 s=Setup();s.p.Monuments.Clear();Check(s.p.BeforeSpawn(s.group)&&s.crate.link==null,"prefab copy outside actual map untouched");
 s=Setup();s.group.name="another group";Check(s.p.BeforeSpawn(s.group)&&s.crate.link==null,"unrelated spawn group untouched");
 s=Setup();Rust.Application.isLoadingSave=true;Check(!s.p.BeforeSpawn(s.group)&&s.crate.link==null,"no repair/refill during partial save loading");
 s=Setup();s.crate.transform.position=new Vector3{x=3.01f};Check(s.p.BeforeSpawn(s.group)&&s.crate.link==null,"outside supported spawn room not adopted");
 s=Setup();s.crate.transform.position=new Vector3{y=1.26f};Check(s.p.BeforeSpawn(s.group)&&s.crate.link==null,"other floor not adopted");
 s=Setup();s.crate.PrefabName="event reward";Check(s.p.BeforeSpawn(s.group)&&s.crate.link==null,"activity/other crate untouched");
 s=Setup();s.point.FailOnce=true;Check(!s.p.BeforeSpawn(s.group)&&s.crate.link==null&&s.group.currentPopulation==0&&s.point.spawningActive&&s.point.RetireEvents==0,"partial repair failure rolled back without retiring real crate");
 Check(s.p.BeforeSpawn(s.group)&&s.group.currentPopulation==1,"retry after transient registration failure");
 s=Setup();s.point.FailAlways=true;Check(!s.p.BeforeSpawn(s.group)&&s.crate.link==null&&s.group.currentPopulation==0&&s.point.RetireEvents==0,"component removed even when availability rollback also fails");
 s=Setup();s.group.Monument.name=Offshore+"oilrig_1.prefab";Check(s.p.BeforeSpawn(s.group)&&s.group.currentPopulation==1,"large rig handled independently");
 Console.WriteLine("PASS: "+checks+" production spawn membership assertions; entity substitutes, no live restart.");
 }
}
'''.replace('REPAIR', repair)
with tempfile.TemporaryDirectory(prefix='oilrig-spawn-tests-') as directory:
    work = Path(directory)
    (work / 'Program.cs').write_text(program)
    (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    project = work / 'Test.csproj'
    project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable><NoWarn>0649</NoWarn></PropertyGroup></Project>')
    subprocess.run([args.dotnet, 'run', '--project', str(project), '--verbosity', 'quiet'], check=True)
