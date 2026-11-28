#!/usr/bin/env python3
"""Production helicopter journal/queue with real temporary files and counted game doubles."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',Path(__file__).with_name('test-zao-pills-rewards.py'));helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper);member=helper.member
CODE=r'''
using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Globalization;using Newtonsoft.Json;
static class Interface{public static class Oxide{public static string DataDirectory;}}
struct NetworkableId{public ulong Value;public NetworkableId(ulong id){Value=id;}}
class Registry{public Dictionary<ulong,BaseEntity> all=new();public BaseEntity Find(NetworkableId id)=>all.TryGetValue(id.Value,out var e)?e:null;}
class BaseNetworkable{public static Registry serverEntities=new();}class Net{public NetworkableId ID;}
class BaseEntity:BaseNetworkable{public Net net;public ulong OwnerID;public bool IsDestroyed;}
class StorageContainer:BaseEntity{}class LootContainer:StorageContainer{public int Ordinary=5,Filled,Opened;}
class BasePlayer:BaseEntity{public ulong userID;}
static class Time{public static int frameCount;public static float realtimeSinceStartup=100;}
class Plugin{public bool Throws;public int Calls;public object Call(string name,params object[] args){Calls++;if(Throws)throw new Exception("optional module failed");return null;}}
class Test{
 const string Name="HeliChallenge";static long Now=>1000;
 string StatePath=>Path.Combine(Interface.Oxide.DataDirectory,Name+".json");StoredState state;RecordJournal lootJournal;
 bool stateStorageFailed,rewardsStopped,ready,heliRewardScheduled;int heliRewardFrame=-1,heliRewardProcessed,heliRewardBudgetDenials;double heliRewardMaxSliceMs,heliRewardWorkMs,heliRewardLastEndMs,heliRewardMaxWaitMs;readonly System.Diagnostics.Stopwatch heliRewardClock=new System.Diagnostics.Stopwatch();object settlingCrash;
 Dictionary<string,object> nativeLootBatch=new();Queue<HeliRewardWork>heliRewards=new();HashSet<ulong>heliRewardsQueued=new();
 class Settings{public int LifetimeSeconds=3600;}Settings settings=new();class Crash{public float Expires;}List<Crash>crashes=new();int kept,retires;void Retire(Flight f){retires++;f.Retiring=true;}void KeepNearOwner(Flight f){kept++;}
 Plugin OilRigCards=new(),ZaoPills=new();int fills,snapshots;Dictionary<int,int>fillsPerFrame=new();
 class Scheduler{public Queue<Action>jobs=new();public void Once(float n,Action a){jobs.Enqueue(a);}public void Step(bool next=true){if(next)Time.frameCount++;jobs.Dequeue()();}public void Drain(){int n=10000;while(jobs.Count>0&&n-->0)Step();if(n<=0)throw new Exception("unbounded callbacks");}}
 Scheduler timer=new();void Puts(string s){}void PrintError(string s){}void PrintWarning(string s){}
 void FillCustomLoot(LootContainer c,string tier){fills++;c.Filled++;fillsPerFrame[Time.frameCount]=fillsPerFrame.TryGetValue(Time.frameCount,out var n)?n+1:1;}
 void ExtinguishChallengeCrate(BaseEntity e){if(e is LootContainer c)c.Opened++;}
 MEMBERS
 static int checks;static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 static Test Boot(){var p=new Test();p.state=File.Exists(p.StatePath)?JsonConvert.DeserializeObject<StoredState>(File.ReadAllText(p.StatePath)):NewHeliState("world");p.ValidateHeliState();p.OpenLootJournal();p.ready=true;return p;}
 static LootContainer Crate(Test p,ulong id,bool pending=true){var c=new LootContainer{net=new Net{ID=new NetworkableId(id)},OwnerID=10};BaseNetworkable.serverEntities.all[id]=c;p.state.LootEntities[id]=new LootClaim{FlightId=id%2==0?"a":"b",Tier="elite",Owner=10,Looters=new List<ulong>{10},Pending=pending};return c;}

 static void GrowPolicyJournal(RecordJournal journal,string key,object record){var body=Newtonsoft.Json.Linq.JObject.FromObject(record);body["fixture_padding"]=new string('x',60000);while(journal.Bytes<4L*1024*1024)journal.Append(key,body);}
 static void Main(string[]args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(args[0]);string path=Path.Combine(args[0],"HeliChallenge.json");
 File.WriteAllText(path,"{\"WipeId\":\"world\",\"Cooldowns\":{},\"Flights\":[],\"LootEntities\":{\"1\":{\"FlightId\":\"legacy\",\"Tier\":\"easy\",\"Owner\":10,\"Looters\":[10]}}}");var p=Boot();var fresh=NewHeliState("next");Check(fresh.CooldownReduced20260929&&fresh.CooldownReduced20261005,"fresh wipe cannot rerun historical cooldown reductions after first reload");Check(!p.state.LootEntities[1].Pending&&p.lootJournal.Sequence==0,"legacy claims migrate as already open");
 for(ulong id=10000;id<110000;id++)p.state.LootEntities[id]=new LootClaim{FlightId="history",Tier="easy",Owner=10,Looters=new List<ulong>{10}};p.CheckpointHeliState(true);int snapshots=p.snapshots;var baseline=File.ReadAllBytes(path);
 for(ulong id=1;id<=10000;id++)p.state.Cooldowns[id]=new Dictionary<string,long>{{"easy",999}};p.state.Cooldowns[20000]=new Dictionary<string,long>{{"elite",2000}};
 p.PruneExpiredCooldowns();p.state.Flights.Add(new Flight{Id="flight",Tier="elite",Owner=10,HeliId=99});Check(p.SaveState(20000)&&p.state.Cooldowns.Count==1,"cold prune and current-owner delta keep the active deadline");
 Check(p.lootJournal.Bytes<4096&&p.snapshots==snapshots&&File.ReadAllBytes(path).SequenceEqual(baseline),"metadata does not serialize 100000 reward claims");
 p.settlingCrash=new object();var boxes=new List<LootContainer>();for(ulong id=100;id<116;id++){var c=Crate(p,id);boxes.Add(c);Check(p.SaveHeliClaim(id,p.state.LootEntities[id]),"defer native claim inside death scope");}
 Check(p.lootJournal.Sequence==1,"native generation performs no per-box writes");p.settlingCrash=null;p.CommitHeliLootBatch();Check(p.lootJournal.Sequence==2&&p.lootJournal.Bytes<12000,"sixteen crates commit one current-batch delta");
 foreach(var c in boxes){p.QueueHeliReward(c,p.ClaimFor(c));p.QueueHeliReward(c,p.ClaimFor(c));}Check(p.heliRewards.Count==16,"duplicate queue requests ignored across two flights");
 var owner=new BasePlayer{userID=10};var outsider=new BasePlayer{userID=20};Check(p.CanLootEntity(owner,boxes[0]) is bool pending&&!pending,"queued crate unavailable before durable completion");
 p.timer.Step();Check(p.fills==1&&p.CanLootEntity(owner,boxes[0])==null&&p.CanLootEntity(outsider,boxes[0]) is bool denied&&!denied,"one exact crate opens for snapshot owner after fill and durable seal");
 p.timer.Step(false);Check(p.fills==1,"same frame cannot process next crate");p.timer.Drain();Check(p.fills==16&&boxes.All(c=>c.Ordinary==5&&c.Filled==1),"ordinary contents retained, two flights share one-item slices");foreach(var pair in p.fillsPerFrame)Check(pair.Value<=1,"shared one-crate frame budget");
 var recovered=Boot();Check(recovered.state.LootEntities[100].Pending==false&&recovered.state.LootEntities.Count==100017&&recovered.state.Flights.Count==1,"snapshot plus metadata and reward deltas recover exactly");recovered.QueueHeliReward(boxes[0],recovered.ClaimFor(boxes[0]));Check(recovered.heliRewards.Count==0,"completed native fill cannot reroll after reload");
 var interrupted=Crate(recovered,200);recovered.SaveHeliClaim(200,recovered.ClaimFor(interrupted));var cold=Boot();Check(cold.state.LootEntities[200].Pending,"unfinished claim recovered closed");int before=cold.fills;Check(cold.SealInterruptedHeliRewards()&&cold.fills==before&&cold.CanLootEntity(owner,interrupted)==null&&interrupted.Filled==0,"cold restart closes append window and keeps existing ordinary loot without replay");
 var changed=Crate(cold,300);cold.SaveHeliClaim(300,cold.ClaimFor(changed));cold.QueueHeliReward(changed,cold.ClaimFor(changed));changed.OwnerID=20;cold.timer.Drain();Check(changed.Filled==0&&cold.ClaimFor(changed).Pending,"changed ownership invalidates queued producer proof");changed.OwnerID=10;cold.QueueHeliReward(changed,cold.ClaimFor(changed));cold.timer.Drain();Check(changed.Filled==1,"restored exact identity can finish original pending work once");changed.OwnerID=20;Check(cold.CanLootEntity(owner,changed) is bool oldOwner&&!oldOwner&&cold.CanLootEntity(outsider,changed) is bool newOwner&&!newOwner,"ownership mismatch never grants either identity a bypass");changed.OwnerID=10;
 var optional=Crate(cold,201);cold.SaveHeliClaim(201,cold.ClaimFor(optional));cold.OilRigCards.Throws=true;cold.ZaoPills.Throws=true;cold.QueueHeliReward(optional,cold.ClaimFor(optional));cold.timer.Drain();Check(cold.CanLootEntity(owner,optional)==null&&optional.Ordinary==5&&optional.Filled==1,"optional exceptions preserve native result and seal once");
 var failed=Crate(cold,202);cold.SaveHeliClaim(202,cold.ClaimFor(failed));string journal=Path.Combine(args[0],"HeliChallenge/loot.journal");File.Delete(journal);Directory.CreateDirectory(journal);var saved=File.ReadAllBytes(path);cold.QueueHeliReward(failed,cold.ClaimFor(failed));cold.timer.Drain();
 Check(cold.stateStorageFailed&&cold.CanLootEntity(owner,failed) is bool refused&&!refused&&failed.Opened==0,"actual seal I/O failure keeps access closed and never marks native fire ready");cold.CheckpointHeliState(true);Check(File.ReadAllBytes(path).SequenceEqual(saved),"failed append cannot replace durable snapshot with uncertain memory");
{
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"periodic-policy");Directory.CreateDirectory(Interface.Oxide.DataDirectory);var policy=Boot();var one=Crate(policy,9999,false);policy.SaveHeliClaim(9999,policy.ClaimFor(one));string snapshotPath=policy.StatePath,journalPath=Path.Combine(Interface.Oxide.DataDirectory,"HeliChallenge/loot.journal");var original=File.ReadAllBytes(snapshotPath);long small=policy.lootJournal.Bytes;for(int n=0;n<2000;n++)policy.OnServerSave();Check(policy.lootJournal.Bytes==small&&File.ReadAllBytes(snapshotPath).SequenceEqual(original),"2000 production helicopter server saves retain small durable journal without historical snapshot");GrowPolicyJournal(policy.lootJournal,"9999",policy.ClaimFor(one));policy.OnServerSave();Check(policy.lootJournal.Bytes==0&&!policy.stateStorageFailed&&Boot().state.LootEntities.ContainsKey(9999),"helicopter threshold checkpoint and cold ownership replay succeed");GrowPolicyJournal(policy.lootJournal,"9999",policy.ClaimFor(one));var full=File.ReadAllBytes(journalPath);original=File.ReadAllBytes(snapshotPath);Directory.CreateDirectory(snapshotPath+".new");policy.OnServerSave();Check(policy.stateStorageFailed&&File.ReadAllBytes(journalPath).SequenceEqual(full)&&File.ReadAllBytes(snapshotPath).SequenceEqual(original),"actual helicopter threshold snapshot failure preserves original snapshot and journal");Directory.Delete(snapshotPath+".new");Check(Boot().state.LootEntities.ContainsKey(9999),"helicopter threshold failure is recoverable after actual storage repair");
 }

 {
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"cooldown-deltas");Directory.CreateDirectory(Interface.Oxide.DataDirectory);var current=Boot();for(ulong ownerId=1;ownerId<=100000;ownerId++)current.state.Cooldowns[ownerId]=new Dictionary<string,long>{{"easy",2000}};current.CheckpointHeliState(true);var history=File.ReadAllBytes(current.StatePath);int oldSnapshots=current.snapshots;current.state.Cooldowns[42]["elite"]=3000;Check(current.SaveState(42)&&current.lootJournal.Bytes<2048&&current.snapshots==oldSnapshots&&File.ReadAllBytes(current.StatePath).SequenceEqual(history),"one current helicopter owner delta excludes 100000 retained cooldown owners and all historical claims");var replay=Boot();Check(replay.state.Cooldowns.Count==100000&&replay.state.Cooldowns[42]["elite"]==3000&&replay.state.Cooldowns[43]["easy"]==2000,"actual flight-core and owner-delta replay conserve all unrelated cooldowns");
 replay.state.Cooldowns[42].Remove("elite");Check(replay.SaveState(42),"failed summon rollback durably removes only its tier");var second=Boot();Check(second.state.Cooldowns[42].Count==1&&second.state.Cooldowns[43]["easy"]==2000,"rollback replay preserves unrelated tiers and owners");
 for(ulong ownerId=200001;ownerId<=200065;ownerId++){second.state.Cooldowns[ownerId]=new Dictionary<string,long>{{"easy",999}};second.IndexHeliCooldown(ownerId);}long expirySequence=second.lootJournal.Sequence;second.PruneCooldownSlice();Check(second.state.Cooldowns.Count>=100033&&second.state.Cooldowns.Count<100065&&second.lootJournal.Sequence==expirySequence+1,"one expiry slice retires at most32 owners in one real append");for(int pass=0;second.state.Cooldowns.Count>100000&&pass<65;pass++)second.PruneCooldownSlice();Check(second.state.Cooldowns.Count==100000&&Boot().state.Cooldowns.Count==100000,"bounded expiry tombstones cold-recover without pruning future cooldowns");
 second.state.Cooldowns[300001]=new Dictionary<string,long>{{"hard",999}};second.IndexHeliCooldown(300001);second.CheckpointHeliState(true);string expiryPath=Path.Combine(Interface.Oxide.DataDirectory,"HeliChallenge/loot.journal");using(var held=new FileStream(expiryPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){second.PruneCooldownSlice();Check(second.stateStorageFailed&&!second.ready,"real cooldown expiry append refusal closes the old instance");}Check(Boot().state.Cooldowns.Count==100000,"cold cleanup safely discards already expired records after failed expiry append");
 }

 {
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"flight-sweep");Directory.CreateDirectory(Interface.Oxide.DataDirectory);var fleet=Boot();for(int i=0;i<64;i++)fleet.state.Flights.Add(new Flight{Id="f-"+i,Owner=10,Tier="easy",Started=Now});fleet.SaveState();fleet.CheckFlights();Check(fleet.kept==0&&fleet.timer.jobs.Count==1,"periodic flight entry defers the entire bounded fleet");fleet.timer.Step();Check(fleet.kept==1,"one shared frame redirects at most one helicopter");fleet.timer.Step(false);Check(fleet.kept==1,"duplicate same-frame continuation does not redirect again");fleet.timer.Drain();Check(fleet.kept==64&&fleet.flightSweep==null,"all64 active helicopters eventually checked");fleet.CheckFlights();RewardFrameBudget.TryTake(Time.frameCount+1);fleet.timer.Step();Check(fleet.kept==64,"reward work from another plugin delays flight AI");fleet.timer.Drain();Check(fleet.kept==128,"competition preserves every flight check");fleet.CheckFlights();fleet.rewardsStopped=true;fleet.timer.Drain();Check(fleet.kept==128&&fleet.flightSweep==null,"unload invalidates queued native redirection");
 }
 {
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"contended-rewards");
 Directory.CreateDirectory(Interface.Oxide.DataDirectory);
 var contended=Boot();
 var crates=Enumerable.Range(1,128).Select(id=>Crate(contended,(ulong)id)).ToArray();
 contended.settlingCrash=new object();
 foreach(var crate in crates)contended.SaveHeliClaim(crate.net.ID.Value,contended.ClaimFor(crate));
 contended.settlingCrash=null;contended.CommitHeliLootBatch();
 foreach(var crate in crates)contended.QueueHeliReward(crate,contended.ClaimFor(crate));
 int frames=0,ordinaryGrants=0;
 while(contended.timer.jobs.Count>0&&frames<256){
   bool ordinary=RewardFrameBudget.TryTake(Time.frameCount+1);int fillsBeforeFrame=contended.fills;
   contended.timer.Step();frames++;
   if(ordinary)ordinaryGrants++;
   Check(contended.fills-fillsBeforeFrame+(ordinary?1:0)==1,"one shared operation per contended frame");
 }
 Check(frames==256&&ordinaryGrants==128&&contended.heliRewardBudgetDenials==128&&contended.heliRewards.Count==0,"both groups progress under continuous ordinary demand");
 var reopened=Boot();
 Check(crates.All(c=>c.Filled==1&&c.Opened==1&&!reopened.ClaimFor(c).Pending&&reopened.CanLootEntity(outsider,c) is bool denied&&!denied),"eight maximum-tier queues finish once and remain private after journal replay");
 }
 Console.WriteLine("PASS: "+checks+" production helicopter migration/metadata/native-batch/queue/failure checks with real temporary files");}
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/HeliChallenge.cs').read_text()
    names=('private sealed class Flight','private sealed class LootClaim','private sealed class StoredState', 'private sealed class HeliCore', 'private static StoredState NewHeliState(','private sealed class HeliRewardWork','private void ValidateHeliState(', 'private bool ValidHeliClaim(', 'private void OpenLootJournal(', 'private void WriteHeliSnapshot(', 'private void PruneExpiredCooldowns(', 'private bool SaveState(', 'private bool SaveHeliClaim(', 'private void CommitHeliLootBatch(', 'private bool CheckpointHeliState(', 'private void OnServerSave(', 'private bool SealInterruptedHeliRewards(', 'private LootClaim ClaimFor(', 'private object CanLootEntity(', 'private void QueueHeliReward(', 'private void ContinueHeliRewards(')
    pieces='\n'.join(member(source,name) for name in names)+source.split('// BEGIN HELI COOLDOWN INDEX')[1].split('// END HELI COOLDOWN INDEX')[0]+source.split('// BEGIN HELI FLIGHT SWEEP')[1].split('// END HELI FLIGHT SWEEP')[0]+(ROOT/'src/shared/RecordJournal.cs').read_text();pieces+=(ROOT/'src/shared/RewardFrameBudget.cs').read_text();pieces=pieces.replace('state.Sequence = sequence;','snapshots++;state.Sequence = sequence;')
    with tempfile.TemporaryDirectory(prefix='heli-reward-persistence-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',pieces));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll';(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)


if __name__=='__main__':main()
