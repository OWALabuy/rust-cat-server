#!/usr/bin/env python3
"""Execute production rig claim retirement beside large live/history sets; no game IO."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('members', ROOT / 'tools/test-zao-pills-rewards.py')
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
CODE = r'''
using System;using System.IO;using System.Linq;using System.Collections.Generic;using Newtonsoft.Json;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public static float Distance(Vector3 a,Vector3 b)=>MathF.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));}
class Transform{public Vector3 position;}
class Net{public Id ID=new();}class Id{public ulong Value;}
class BaseEntity{public Net net=new();public bool IsDestroyed;public string PrefabName="npc";public ulong OwnerID=7;public Transform transform=new();}
class HackableLockedCrate:BaseEntity{}
static class SaveRestore{public static string WipeId="map";public static DateTime SaveCreatedTime=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);}
static class World{public static int Seed=1,Size=4000;}
class CountingList<T>:List<T>{public static int Visits;public new IEnumerator<T> GetEnumerator(){foreach(var x in (List<T>)this){Visits++;yield return x;}}}
class Test{
 bool RuntimeCurrent=>ReferenceEquals(instance,this);
 static Test instance;State data;bool unloading;static double Now;int Finds,Warnings;Action<ulong> OnFind;
 Dictionary<ulong,OwnedEntity> owned=new();Dictionary<ulong,BaseEntity> world=new();
 BaseEntity Find(ulong id){Finds++;OnFind?.Invoke(id);return world.TryGetValue(id,out var e)?e:null;}
 void PrintWarning(string message){Warnings++;}
 void SceneRecordAdded(Run r){}
 MEMBERS
 // Exact previous production Tick tail, retained only to measure the replaced lookup workload.
 void PreviousSweep(){foreach(var pair in owned.ToArray())if(Find(pair.Key)==null)owned.Remove(pair.Key);}
 static int checks;static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static Test Fresh(){SaveRestore.WipeId="map";SaveRestore.SaveCreatedTime=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);World.Seed=1;World.Size=4000;Now=100;var p=new Test{data=new State{MapId="map",Epoch="epoch"}};instance=p;return p;}
 Run AddRun(string id="a"){var r=new Run{Id=id,MapId="map",Token=7,Members=new(){1,2},Progress=new Progress{Phase=Phase.Finished}};data.Runs.Add(r);return r;}
 BaseEntity Add(Run r,ulong id,bool live=true,string kind="npc"){var record=new EntityRecord{Id=id,Kind=kind,Prefab="npc",Position=new Point()};r.Entities.Add(record);RememberOwned(r,record);var e=new BaseEntity();e.net.ID.Value=id;if(live)world[id]=e;return e;}
 static void Main(){
 foreach(int count in new[]{176,704,10000}){
 var old=Fresh();var oldRun=old.AddRun();for(ulong i=1;i<=(ulong)count;i++)old.Add(oldRun,i);old.PreviousSweep();Check(old.Finds==count,"previous Tick looks up every live claim");
 var p=Fresh();var r=p.AddRun();for(ulong i=1;i<=(ulong)count;i++)p.Add(r,i);string state=JsonConvert.SerializeObject(p.data);int max=0;long visits=0;var seen=new HashSet<ulong>();p.OnFind=id=>seen.Add(id);int rounds=0;while(seen.Count<count&&rounds++<count){p.Finds=0;p.PruneOwned();max=Math.Max(max,p.Finds);visits+=p.Finds;Check(p.Finds<=128&&p.ownedSweepLastVisits==p.Finds,"bounded actual native lookups per tick");}Check(seen.Count==count&&p.owned.Count==count&&p.ownedSweep.Count==count,"all live claims fairly rotate without retirement");Check(JsonConvert.SerializeObject(p.data)==state,"runtime sweep does not change persisted rights or membership");Console.WriteLine($"MEASURE claims={count} oldLookupsPerTick={old.Finds} newMaximum={max} rounds={rounds} actualLookups={visits} maxSliceMs={p.ownedSweepMaxMs}");
 }
 {var p=Fresh();var r=p.AddRun();for(ulong i=1;i<=1000;i++)p.Add(r,i,false);int rounds=0;while(p.owned.Count>0&&rounds++<1000)p.PruneOwned();Check(p.owned.Count==0&&p.ownedSweep.Count==0&&p.ownedSweepRetired==1000,"missing claims retire both runtime indexes without starvation");Check(r.Entities.Count==1000,"missing native entities retain all durable audit and corpse protection records");p.Finds=0;p.PruneOwned();Check(p.Finds==0&&p.ownedSweepLastVisits==0,"idle cleanup performs no native lookup");}
 {var p=Fresh();var r=p.AddRun();for(ulong i=1;i<=300;i++)p.Add(r,i,false);p.OnFind=id=>{if(id==1)throw new Exception("bad native lookup");};p.PruneOwned();Check(p.owned.ContainsKey(1)&&p.Warnings==1&&!p.ownedSweeping,"lookup exception preserves exact claim and releases running guard");for(int i=0;i<20;i++)p.PruneOwned();Check(p.owned.Count==1&&p.owned.ContainsKey(1)&&p.Warnings==1,"bad rotating head cannot starve later retirement and warning is throttled");Now+=31;p.PruneOwned();Check(p.Warnings==2,"persistent failure is periodically diagnosable");}
 {var p=Fresh();var r=p.AddRun();var e=p.Add(r,1,false);p.OnFind=id=>{p.PruneOwned();};p.PruneOwned();Check(p.Finds==1&&p.owned.Count==0,"native reentry cannot reset or multiply the sweep budget");}
 foreach(string field in new[]{"world","birth","seed","size","state","epoch","instance","unload"}){
 var p=Fresh();var r=p.AddRun();p.Add(r,1,false);p.Add(r,2,false);p.OnFind=id=>{switch(field){case "world":SaveRestore.WipeId="new";break;case "birth":SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(1);break;case "seed":World.Seed++;break;case "size":World.Size++;break;case "state":p.data=new State{MapId="map",Epoch="epoch"};break;case "epoch":p.data.Epoch="new";break;case "instance":instance=Fresh();break;case "unload":p.unloading=true;break;}};p.PruneOwned();Check(p.Finds==1&&p.owned.Count==2&&p.ownedSweepRetired==0,"native boundary "+field+" change preserves all old claims and stops work");}
 {var p=Fresh();var r=p.AddRun();p.Add(r,1,false);p.Add(r,2,false);p.data.MapId="old";p.PruneOwned();Check(p.Finds==0&&p.owned.Count==2,"wrong map cannot start an old-index sweep");}
 foreach(bool sameRun in new[]{true,false}){
 var p=Fresh();var r=p.AddRun();p.Add(r,1,false);var newer=sameRun?r:p.AddRun("replacement");EntityRecord replacement=null;p.OnFind=id=>{p.OnFind=null;replacement=new EntityRecord{Id=1,Kind="corpse",Prefab="npc",Position=new Point()};newer.Entities.Add(replacement);p.RememberOwned(newer,replacement);};p.PruneOwned();Check(p.owned.Count==1&&ReferenceEquals(p.OwnedRecord(newer,1),replacement)&&p.ownedSweep.Count==1,"replacement callback with same UID cannot be retired by previous lookup: sameRun="+sameRun);p.OnFind=null;p.PruneOwned();Check(p.owned.Count==0&&p.ownedSweep.Count==0,"replacement missing claim remains reachable in later sweep");}
 {var p=Fresh();var r=p.AddRun();var e=p.Add(r,1);p.Finds=0;var original=p.owned[1];for(int i=0;i<1000;i++)p.RememberOwned(r,original.Record);Check(ReferenceEquals(p.owned[1],original)&&p.ownedSweep.Count==1,"duplicate registration does not allocate or queue another node");e.net.ID.Value=2;p.world.Remove(1);p.world[2]=e;var replacement=new EntityRecord{Id=2,Kind="npc",Prefab="npc",Position=new Point()};r.Entities.Add(replacement);p.RememberOwned(r,replacement);p.PruneOwned();Check(!p.owned.ContainsKey(1)&&p.owned.ContainsKey(2)&&p.Claim(e)==r,"same native object with reused network ID keeps replacement ownership");p.ForgetOwned(p.AddRun("foreign"),2);Check(p.ownedSweep.Count==1,"late foreign run cannot retire replacement ownership");}
 {var p=Fresh();var r=p.AddRun();p.Add(r,1,false);p.owned[1].Record.Id=2;p.PruneOwned();Check(p.owned.Count==0&&p.ownedSweep.Count==0,"sweep uses immutable indexed ID when mutable record is changed");}
 {var p=Fresh();var r=p.AddRun();for(ulong i=1;i<=100000;i++)r.Entities.Add(new EntityRecord{Id=i,Kind="corpse",Prefab="missing"});for(ulong i=100001;i<=100010;i++)p.Add(r,i);CountingList<EntityRecord>.Visits=0;p.PruneOwned();Check(CountingList<EntityRecord>.Visits==0&&p.Finds==10,"ordinary pruning never walks 100000 durable historical records");p.RestoreOwnedRecords();Check(p.owned.Count==10&&p.ownedSweep.Count==10,"cold or hot reconstruction replaces ring with exact surviving native claims");p.RestoreOwnedRecords();Check(p.ownedSweep.Count==10,"repeated recovery does not duplicate ring nodes");p.ClearOwnedClaims();Check(p.owned.Count==0&&p.ownedSweep.Count==0,"unload clears every owned reference and sweep node");}
 {var p=Fresh();var r=p.AddRun();for(ulong i=1;i<=10;i++)p.Add(r,i);p.OnFind=id=>System.Threading.Thread.Sleep(4);p.PruneOwned();Check(p.Finds==1&&p.ownedSweepMaxMs>=3,"slow indivisible native lookup stops after first item and actual overrun is measured");}
 Console.WriteLine($"PASS: {checks} production ownership-sweep lifecycle/fairness/budget/world/reentry checks; native APIs are doubles.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/OilRigWaves.cs').read_text()
    pieces = [source.split('// BEGIN PURE EVENT RULES')[1].split('\n', 1)[1].split('// END PURE EVENT RULES')[0]]
    pieces += [helper.member(source, 'private sealed class ' + n) for n in ('Point', 'Layout', 'EntityRecord', 'Run', 'State', 'OwnedEntity')]
    for name in ('PruneOwned', 'Matching', 'Claim', 'OwnedRecord', 'IndexSceneRecord', 'RememberOwned', 'ForgetOwned', 'RestoreOwnedRecords', 'ClearOwnedClaims'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(helper.member(source, source[match.start():source.index('(', match.start()) + 1].strip()))
    pieces.append(source.split('// BEGIN RIG OWNERSHIP SWEEP FIELDS')[1].split('\n', 1)[1].split('// END RIG OWNERSHIP SWEEP FIELDS')[0])
    assert 'PruneOwned();' in helper.member(source, 'private void Tick(')
    assert 'ClearOwnedClaims();' in helper.member(source, 'private void CompleteUnload(')
    assert 'owned.ToArray()' not in helper.member(source, 'private void Tick(')
    program = CODE.replace(' MEMBERS', '\n'.join(pieces)).replace('public List<EntityRecord> Entities = new List<EntityRecord>();', 'public CountingList<EntityRecord> Entities = new CountingList<EntityRecord>();')
    with tempfile.TemporaryDirectory(prefix='rig-ownership-sweep-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(program)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = escape(str(ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'))
        (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
