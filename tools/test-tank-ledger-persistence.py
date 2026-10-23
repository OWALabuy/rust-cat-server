#!/usr/bin/env python3
"""Production tank current-record journal and cold startup against real temporary files.

Native entity, player and patch APIs are deterministic doubles. File serialization,
Append/Flush/checkpoint/replay and the cold initialization handler are production code.
"""
import argparse, importlib.util, subprocess, tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.IO;using System.Linq;using System.Collections;using System.Collections.Generic;using Newtonsoft.Json;using Newtonsoft.Json.Linq;
static class Interface{public static class Oxide{public static string DataDirectory;}}
struct Vector3{public float x,y,z;public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}}
enum RigidbodyConstraints{None}class WheelCollider{}
struct NetworkableId{public ulong Value;public NetworkableId(ulong id){Value=id;}}
class Net{public NetworkableId ID;}
class Registry:IEnumerable<BaseNetworkable>{public int Scans;public List<BaseNetworkable> All=new();public IEnumerator<BaseNetworkable>GetEnumerator(){Scans++;return All.GetEnumerator();}IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();}
class BaseNetworkable{public static Registry serverEntities=new();}
class BaseEntity:BaseNetworkable{public List<BaseEntity>children=new();public ulong OwnerID;public bool IsDestroyed;public Net net=new(){ID=new NetworkableId(8)};public void Kill(){IsDestroyed=true;}}
class BradleyAPC:BaseEntity{}class CargoPlane:BaseEntity{}class LootableCorpse:BaseEntity{}class DroppedItemContainer:BaseEntity{}class DroppedItem:BaseEntity{}class HelicopterDebris:BaseEntity{}class LootContainer:BaseEntity{}
class BasePlayer:BaseEntity{public bool IsNpc;public static BasePlayer FindByID(ulong owner)=>null;public void ChatMessage(string message){}}
static class LayerMask{public static int GetMask(params string[] names)=>0;}
static class Time{public static int frameCount;}static class World{public static uint Seed=17,Size=4250;}
static class SaveRestore{public static string WipeId="world-a";public static DateTime SaveCreatedTime=new DateTime(2026,10,23,0,0,0,DateTimeKind.Utc);}
class Timers{public Queue<Action>jobs=new();public void Once(float delay,Action action){jobs.Enqueue(action);}public void Every(float seconds,Action action){}public void Drain(){int limit=10000;while(jobs.Count>0&&limit-->0){Time.frameCount++;jobs.Dequeue()();}if(limit<=0)throw new Exception("unbounded cleanup");}}
class Test{
 private string Name=>"TankChallenge";private string DataPath=>Path.Combine(Interface.Oxide.DataDirectory,Name+".json");private string JournalPath=>Path.Combine(Interface.Oxide.DataDirectory,Name+".journal");
 private long[]runtimeSlot;private long runtimeTicket;
 private static Test instance;private bool healthy=true,initialized,cleaning;private void PrintWarning(string s){}
 private bool healthyReserved;private Ledger data=new();private RecordJournal ledgerJournal;
 private int groundMask,obstacleMask,navigationObstacleMask;private Timers timer=new();private Settings settings=new();
 private class Settings{public int Cooldown=3600;}
 private Dictionary<BaseEntity,Record> entities=new();private Dictionary<ulong,HashSet<string>>pendingRefundsByOwner=new();private Dictionary<string,ulong>refundOwners=new(),reviewRefundOwners=new();private Dictionary<ulong,int>reviewRefundCounts=new();private HashSet<ulong>reservedItems=new();private Dictionary<ulong,ulong>reservationOwners=new();private LinkedList<BaseEntity>expirySweep=new();private Dictionary<BaseEntity,LinkedListNode<BaseEntity>>expiryNodes=new();
 private void Tick(){}private Record Find(BaseEntity entity)=>entity!=null&&entities.TryGetValue(entity,out var record)?record:null;
 private void PrintError(string text){}private void Puts(string text){}private void RestorePatches(){}private void CloseTankSettlement(Battle battle){}private void CloseScientistDeployment(Battle battle){}private void CleanupTestRewards(Battle battle){}private void CheckpointRefund(string key){}private void Deliver(string key){}
 private static bool OriginalRestored(ulong owner,ulong uid,int amount)=>false;
 private static int checks;private static void Check(bool value,string why){checks++;if(!value)throw new Exception(why);}
 MEMBERS
 private static Test Fresh(string root,string name){Interface.Oxide.DataDirectory=Path.Combine(root,name);Directory.CreateDirectory(Interface.Oxide.DataDirectory);var p=new Test();instance=p;p.BindRuntime();p.data.Wipe=SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("O");p.Save(force:true);return p;}
 private static Test Replay(){var p=new Test();p.data=JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(p.DataPath));p.OpenLedgerJournal();return p;}
 public static void Main(string[]args){var p=Fresh(args[0],"large");
 for(ulong id=1000;id<101000;id++){p.data.Refunds["history-"+id]=new Refund{Owner=id,Tier="easy",Delivered=true};p.data.Cooldowns[id]=new(){{"easy",12345.6789}};p.data.Signals[id]=12345.6789;}p.Save(force:true);var snapshot=File.ReadAllBytes(p.DataPath);long bytes=snapshot.Length;
 var ticket=new Preparation{Owner=1,ItemUid=55,Amount=3,Tier="hard"};p.data.Preparations[1]=ticket;Check(p.Save(preparation:1)&&p.reservedItems.Contains(55),"preparation current-UID index follows durable save");
 p.data.Signals[99]=444;p.data.Refunds["signal-99"]=new Refund{Owner=1,Tier="hard",OriginalItem=55,OriginalAmount=3};p.data.Preparations.Remove(1);Check(p.Save(refund:"signal-99",signal:99,preparation:1)&&!p.reservedItems.Contains(55)&&p.pendingRefundsByOwner[1].SetEquals(new[]{"signal-99"}),"atomic charged signal replaces preparation and indexes only pending owner");
 p.data.Battles.Add(new Battle{Id="battle",Owner=1,Tier="hard",Token=0x7A12000000000001UL});p.data.Refunds.Remove("signal-99");Check(p.Save(refund:"signal-99")&&!p.pendingRefundsByOwner.ContainsKey(1),"preexisting refund entitlement transfers to battle with exact tombstone");
 p.data.Cooldowns[1]=new(){{"hard",123456789012.12345}};Check(p.Save(owner:1),"current actor cooldown durable");p.data.Battles[0].ConsumptionCommitted=true;Check(p.Save(),"native consumption committed flag remains separately durable");
 Check(File.ReadAllBytes(p.DataPath).SequenceEqual(snapshot)&&new FileInfo(p.JournalPath).Length<10000,"five original save boundaries beside100000 refund/signal/cooldown histories append under10KiB and never rewrite snapshot");long seq=p.ledgerJournal.Sequence;for(int tick=0;tick<2000;tick++)p.OnServerSave();Check(p.ledgerJournal.Sequence==seq&&File.ReadAllBytes(p.DataPath).SequenceEqual(snapshot),"2000 server saves do not merge small ledger log");
 var cold=Replay();Check(cold.data.Refunds.Count==100000&&cold.data.Signals.Count==100001&&cold.data.Battles.Single().ConsumptionCommitted&&cold.data.Cooldowns[1]["hard"]==123456789012.12345&&!cold.data.Preparations.ContainsKey(1),"cold replay retains all histories, exact cooldown and separate consumption commit");
 instance=cold;cold.BindRuntime();cold.data.Refunds["battle-battle"]=new Refund{Owner=1,Tier="hard",ConsumptionCommitted=true};cold.data.Battles.Clear();cold.data.Cooldowns[1].Remove("hard");cold.Save(refund:"battle-battle",owner:1);Check(Replay().data.Refunds["battle-battle"].ConsumptionCommitted,"battle teardown persists entitlement and cooldown removal together");
 cold.data.Refunds["battle-battle"].Delivered=true;cold.Save(refund:"battle-battle");Check(!cold.pendingRefundsByOwner.ContainsKey(1)&&Replay().data.Refunds["battle-battle"].Delivered,"delivery terminal record retires only pending index and retains history");
 p=Fresh(args[0],"append-failure");snapshot=File.ReadAllBytes(p.DataPath);p.data.Preparations[1]=new Preparation{Owner=1,ItemUid=4,Amount=2,Tier="easy"};using(var locked=new FileStream(p.JournalPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Check(!p.Save(preparation:1)&&!p.healthy,"actual append lock closes before accepting reservation");Check(!p.Save(force:true)&&File.ReadAllBytes(p.DataPath).SequenceEqual(snapshot)&&Replay().data.Preparations.Count==0,"uncertain append cannot checkpoint RAM or manufacture cold entitlement");
 p=Fresh(args[0],"checkpoint-failure");p.data.Refunds["refund"]=new Refund{Owner=9,Tier="easy"};p.Save(refund:"refund");string dir=Interface.Oxide.DataDirectory,file=p.DataPath,jfile=p.JournalPath;snapshot=File.ReadAllBytes(file);var journal=File.ReadAllBytes(jfile);Interface.Oxide.DataDirectory=file;Check(!p.Save(force:true)&&!p.healthy,"actual checkpoint parent-path failure closes service");Interface.Oxide.DataDirectory=dir;Check(File.ReadAllBytes(file).SequenceEqual(snapshot)&&File.ReadAllBytes(jfile).SequenceEqual(journal)&&Replay().data.Refunds.ContainsKey("refund"),"failed full snapshot preserves old snapshot and durable current refund");
 p=Fresh(args[0],"startup");for(int i=0;i<16;i++){var token=0x7A12000000000000UL+(ulong)i;p.data.Battles.Add(new Battle{Id="old-"+i,Owner=(ulong)i+1,Tier="easy",Token=token,Phase="tank"});BaseNetworkable.serverEntities.All.Add(new BaseEntity{OwnerID=token});}var orphan=new BaseEntity{OwnerID=0x7A1200000000FFFFUL};BaseNetworkable.serverEntities.All.Add(orphan);BaseNetworkable.serverEntities.All.Add(new BaseEntity{OwnerID=42});p.Save(force:true);BaseNetworkable.serverEntities.Scans=0;var start=new Test();instance=start;start.BindRuntime();start.OnServerInitialized();start.timer.Drain();Check(start.healthy&&BaseNetworkable.serverEntities.Scans==1&&start.data.Battles.Count==0&&start.data.Refunds.Count==16&&orphan.IsDestroyed,"production cold startup uses one native world scan for16 battles plus orphan cleanup and recovers exact refunds");Check(Replay().data.Refunds.Count==16,"cold startup refund state durable through actual scoped End saves and final checkpoint");
 Console.WriteLine($"PASS: {checks} production tank real-file journal/current-scope/failure/cold-start checks; historical snapshot {bytes} bytes; native game APIs are doubles");
 }
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/TankChallenge.cs').read_text()
 names=('private void BindRuntime(', 'private sealed class Tier','private sealed class Battle','private sealed class Refund','private sealed class Preparation','private sealed class Ledger','private sealed class Record','public static class Rules','private void WriteLedgerSnapshot(','private void OpenLedgerJournal(','private void ApplyLedgerRecord(','private void IndexRefund(','private void IndexPreparation(','private void RebuildLedgerIndexes(','private bool Save(','private void OnServerSave(','private void OnServerInitialized(','private void TrackEntity(','private void ForgetEntity(','private sealed class BattleCleanup','private bool CleanupContext(', 'private void QueueBattleCleanup(', 'private void ScheduleCleanup(', 'private void PumpCleanup(', 'private void End(','private static string PlayerEndReason(')
 pieces='\n'.join(helper.member(source,name)for name in names);a=source.index('        private static readonly Dictionary<string, Tier> Tiers');b=source.index('\n        private sealed class Settings',a);pieces+=source[a:b]+(ROOT/'src/shared/RecordJournal.cs').read_text()+(ROOT/'src/shared/RewardFrameBudget.cs').read_text()
 pieces+='\n'.join(line for line in source.splitlines()if any(k in line for k in ('private bool RuntimeGenerationCurrent()', 'private bool RuntimeContext(', 'private bool TankWorldCurrent()','private readonly Queue<BattleCleanup>','private readonly Dictionary<Battle,BattleCleanup>','private bool cleanupScheduled','private int cleanupFrame','private long cleanupBirth','private uint cleanupSeed','private string cleanupWipe')))
 with tempfile.TemporaryDirectory(prefix='tank-ledger-real-')as folder:
  work=Path(folder);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',pieces));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll';(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)
if __name__=='__main__':main()
