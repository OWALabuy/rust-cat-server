#!/usr/bin/env python3
"""Exercise production combat ownership persistence with real temporary files; never load Rust."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',Path(__file__).with_name('test-zao-pills-rewards.py'))
helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.IO;using System.Linq;using System.Collections.Generic;using Newtonsoft.Json;
static class ConsoleSystem{public class Arg{public object Connection;public void ReplyWith(string value){}}}
static class Interface{public static class Oxide{public static string DataDirectory;}}
class Test{
 const string Name="MobileEventCombat"; Ledger ledger;RecordJournal combatJournal;bool combatStorageFailed,healthy=true,cleaning,initialized;int snapshots,resolutions,protection;
 class BaseEntity{public void Kill(){}}BaseEntity Resolve(Record r){resolutions++;return null;}
 static double Now=>1000;
 static class Time{public static int frameCount;}Dictionary<BaseEntity,Record> history=new();
 class Timer{public void Once(float interval,Action callback){}public int Calls;public void Every(float interval,Action action){Calls++;}}Timer timer=new Timer();void Tick(){}void RestoreProtection(){protection++;}
 void PrintError(string value){}
 MEMBERS
 static int checks;static void Check(bool yes,string why){checks++;if(!yes)throw new Exception(why);}
 static Record R(ulong id,string kind="box")=>new Record{Id=id,Token=ulong.MaxValue-123,EventId="event",Kind=kind,Prefab="owned-"+kind,Members=new List<ulong>{10},Expires=2200};
 static Test Boot(){var p=new Test();p.ledger=File.Exists(p.CombatPath)?JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(p.CombatPath)):new Ledger();p.OpenCombatJournal();return p;}
 static Test Fresh(string root,string name){Interface.Oxide.DataDirectory=Path.Combine(root,name);Directory.CreateDirectory(Interface.Oxide.DataDirectory);return Boot();}
 static byte[] Read(string path)=>File.ReadAllBytes(path);
 static void Main(string[]args){string root=args[0];Directory.CreateDirectory(root);
 var p=Fresh(root,"large");for(ulong i=1;i<=100000;i++)p.ledger.Entities[i]=R(i);Check(p.Save(force:true),"baseline checkpoint");var snapshot=Read(p.CombatPath);int snapshots=p.snapshots;
 var boss=R(999999,"heli");boss.EventId="2026-10-22T00:00:00Z";p.ledger.Entities[boss.Id]=boss;Check(p.Save(boss),"current native identity commits before use");boss.Downed=true;boss.DownedAt=1000.125;p.Save(boss);boss.Dead=true;p.Save(boss);
 var rewards=new List<Record>();for(ulong i=1000001;i<=1000004;i++){var reward=R(i);reward.SourceId=boss.Id;reward.Filled=true;p.ledger.Entities[i]=reward;rewards.Add(reward);}Check(p.SaveCombatRecords(rewards),"current native rewards commit in one frame");
 p.ledger.Entities.Remove(5);Check(p.Save(removed:5),"current deletion commits tombstone");
 Check(p.combatJournal.Bytes<8192&&p.snapshots==snapshots&&Read(p.CombatPath).SequenceEqual(snapshot),"identity, downed, death, four rewards and removal stay below 8 KiB beside 100000 records without snapshot rewrite");
 long bytes=p.combatJournal.Bytes;Check(p.Save(R(2000000,"fire"))&&p.SaveCombatRecords(new[]{R(2000001,"marker")})&&p.combatJournal.Bytes==bytes,"transient fire/projectile markers never enter durable ledger");
 var cold=Boot();Check(cold.ledger.Entities.Count==100004&&!cold.ledger.Entities.ContainsKey(5)&&cold.ledger.Entities[boss.Id].Dead&&cold.ledger.Entities[boss.Id].DownedAt==1000.125&&cold.ledger.Entities[boss.Id].Token==boss.Token&&cold.ledger.Entities[boss.Id].EventId==boss.EventId,"cold replay preserves exact ownership, death stages, text, numeric identity and deletion");
 Check(rewards.All(r=>cold.ledger.Entities[r.Id].Filled&&cold.ledger.Entities[r.Id].SourceId==boss.Id&&cold.ledger.Entities[r.Id].Members.SequenceEqual(new ulong[]{10})),"reward identity and access basis replay together");
 int unchanged=cold.snapshots;Check(cold.Save()&&cold.snapshots==unchanged,"idle checkpoint skips full ledger");
 cold.ledger.Entities[4000000]=R(4000000,"fire");cold.Save(force:true);Check(!Boot().ledger.Entities.ContainsKey(4000000),"snapshot filters transient runtime entries");
 p=Fresh(root,"append-failure");var r=R(1,"tank");p.ledger.Entities[1]=r;p.Save(r);snapshot=Read(p.CombatPath);string journal=Path.ChangeExtension(p.CombatPath,".journal");var previous=Read(journal);
 using(var locked=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){r.Dead=true;Check(!p.Save(r)&&p.combatStorageFailed&&!p.healthy,"actual append failure closes combat storage and readiness");}
 Check(!p.Save(force:true)&&!p.Save(removed:1)&&Read(p.CombatPath).SequenceEqual(snapshot)&&Read(journal).SequenceEqual(previous),"uncertain RAM cannot replace snapshot, append more mutations or erase journal");Check(!Boot().ledger.Entities[1].Dead,"failed death intent is not invented on reload");
 p=Fresh(root,"checkpoint-failure");r=R(1);p.ledger.Entities[1]=r;p.Save(r);snapshot=Read(p.CombatPath);journal=Path.ChangeExtension(p.CombatPath,".journal");previous=Read(journal);
 using(var locked=new FileStream(p.CombatPath+".new",FileMode.Create,FileAccess.ReadWrite,FileShare.None))Check(!p.Save()&&p.combatStorageFailed,"actual checkpoint failure closes storage");
 Check(Read(p.CombatPath).SequenceEqual(snapshot)&&Read(journal).SequenceEqual(previous)&&Boot().ledger.Entities[1].Id==1,"snapshot failure keeps committed delta recoverable");
 p=Fresh(root,"invalid-replay");r=R(1);r.Members=null;p.combatJournal.Append("1",r);snapshot=Read(p.CombatPath);journal=Path.ChangeExtension(p.CombatPath,".journal");previous=Read(journal);bool failed=false;try{Boot();}catch{failed=true;}Check(failed&&Read(p.CombatPath).SequenceEqual(snapshot)&&Read(journal).SequenceEqual(previous),"valid-checksum invalid semantics stop before snapshot overwrite or journal truncation");
 p=Fresh(root,"corruption");r=R(1);p.ledger.Entities[1]=r;p.Save(r);journal=Path.ChangeExtension(p.CombatPath,".journal");var damaged=Read(journal);damaged[9]^=1;File.WriteAllBytes(journal,damaged);snapshot=Read(p.CombatPath);failed=false;try{Boot();}catch{failed=true;}Check(failed&&Read(journal).SequenceEqual(damaged)&&Read(p.CombatPath).SequenceEqual(snapshot),"complete corrupted frame preserves evidence");
 p=Fresh(root,"missing");r=R(1);p.ledger.Entities[1]=r;p.Save(r);journal=Path.ChangeExtension(p.CombatPath,".journal");File.Delete(p.CombatPath);failed=false;try{Boot();}catch{failed=true;}Check(failed&&!File.Exists(p.CombatPath)&&new FileInfo(journal).Length>0,"missing snapshot cannot rebind existing journal");
 p=Fresh(root,"noncurrent");r=R(1);p.ledger.Entities[1]=R(1);Check(!p.Save(r)&&p.combatStorageFailed,"stale same-ID record cannot commit over replacement");
 p=Fresh(root,"legacy");var legacy=new{Entities=new Dictionary<ulong,Record>{{1,R(1,"tank")}}};File.WriteAllText(p.CombatPath,JsonConvert.SerializeObject(legacy));p=Boot();Check(p.ledger.Entities.Count==1&&Guid.TryParseExact(p.ledger.Epoch,"N",out _)&&p.ledger.Sequence==0,"legacy ownership snapshot gains identity without losing native token");
 p=Fresh(root,"batch-cap");for(ulong id=1;id<=4097;id++)p.ledger.Entities[id]=R(id);snapshot=Read(p.CombatPath);Check(!p.SaveCombatRecords(p.ledger.Entities.Values)&&p.combatStorageFailed&&p.combatJournal.Bytes==0&&Read(p.CombatPath).SequenceEqual(snapshot),"oversize native metadata batch fails closed before append or snapshot rewrite");
 p=Fresh(root,"invalid-identity");r=R(1);r.Token=0;p.ledger.Entities[1]=r;Check(!p.Save(r)&&p.combatStorageFailed,"zero native ownership proof cannot be committed");
 p=Fresh(root,"init-invalid");r=R(1);r.Token=0;File.WriteAllText(p.CombatPath,JsonConvert.SerializeObject(new{Entities=new Dictionary<ulong,Record>{{1,r}}}));snapshot=Read(p.CombatPath);p.OnServerInitialized();Check(p.combatStorageFailed&&!p.healthy&&!p.initialized&&p.ledger==null&&p.resolutions==0&&p.protection==0&&p.timer.Calls==0&&Read(p.CombatPath).SequenceEqual(snapshot),"production initialization never resolves or protects unvalidated ownership from a corrupt snapshot");
 p=Fresh(root,"init-valid");r=R(1);p.ledger.Entities[1]=r;p.Save(r);p.OnServerInitialized();Check(p.healthy&&p.initialized&&p.ledger.Entities.Count==0&&p.resolutions==1&&p.timer.Calls==1&&Boot().ledger.Entities.Count==0,"production cold maintenance replays committed ownership before cleanup and atomically commits empty state without replaying rewards");
 Console.WriteLine("PASS: "+checks+" production combat ownership/death/reward/tombstone/failure checks with real files");
 }
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
    source=(ROOT/'src/plugins/MobileEventCombat.cs').read_text()
    names=('private sealed class Record','private sealed class Ledger','private static bool Reward(','private static bool Boss(','private static bool Transient(','private string CombatPath','private void ValidateCombatRecord(','private void ValidateCombatLedger(','private void OpenCombatJournal(','private void WriteCombatSnapshot(','private bool Save(','private bool SaveCombatRecords(','private void OnServerInitialized(')
    expiry=source.split('// BEGIN COMBAT EXPIRY WORK')[1].split('// END COMBAT EXPIRY WORK')[0].replace('[ConsoleCommand("mobilecombat.perf")]', '')+(ROOT/'src/shared/RewardFrameBudget.cs').read_text()
    members=expiry+source.split('// BEGIN COMBAT EVENT INDEXES')[1].split('// END COMBAT EVENT INDEXES')[0]+'\n'.join(helper.member(source,name) for name in names)+(ROOT/'src/shared/RecordJournal.cs').read_text()
    members=members.replace('ledger.Sequence = sequence;','snapshots++; ledger.Sequence = sequence;')
    with tempfile.TemporaryDirectory(prefix='combat-persistence-tests-')as folder:
        work=Path(folder);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',members));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll';(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)
if __name__=='__main__':main()
