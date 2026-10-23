#!/usr/bin/env python3
"""Production train journal/current claims with real files and native-order doubles."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('members', ROOT / 'tools/test-zao-pills-rewards.py')
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)

CODE = r'''
using System;using System.IO;using System.Linq;using System.Globalization;using System.Collections.Generic;using Newtonsoft.Json;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public Vector3 normalized=>throw new Exception("Unity computed vector properties must not be serialized");}
static class Interface{public static class Oxide{public static string DataDirectory;}}
static class SaveRestore{public static string WipeId="wipe-a";public static DateTime SaveCreatedTime=new(2026,10,22,0,0,0,DateTimeKind.Utc);}static class World{public static uint Seed=123,Size=4500;}
struct NetworkableId{public ulong Value;public NetworkableId(ulong value){Value=value;}}
class BaseNetworkable{public Net net=new();public static Registry serverEntities=new();}class Net{public NetworkableId ID;}
class Registry{public Dictionary<ulong,BaseEntity> Values=new();public int Finds;public BaseEntity Find(NetworkableId id){Finds++;return Values.GetValueOrDefault(id.Value);}}
class BaseEntity:BaseNetworkable{public string PrefabName="npc";public ulong OwnerID=7;public bool IsDestroyed;}class BaseCombatEntity:BaseEntity{}class StorageContainer:BaseCombatEntity{public Inventory inventory=new();}class LootContainer:StorageContainer{}class Inventory{public List<int> itemList=new();public void Clear(){itemList.Clear();}}class AutoTurret:StorageContainer{}class HitInfo{}
static class Time{public static int frameCount;}
class Timer{public Queue<Action> Jobs=new();public void Once(float seconds,Action a)=>Jobs.Enqueue(a);public int Calls;public void Every(float seconds,Action action){Calls++;}}
class Test{
 const string DataFile="ArmoredTrainEvent/state";static Test instance;Ledger ledger;RecordJournal trainJournal;bool healthy,patched,trainStorageFailed,cleaning,spawning,ThrowStop,unloading;int Stops,Errors,Indexed,Finishes,Cleanups,Settlements,Installs;double Now=>100;double lastTick;Timer timer=new();Queue<Action> ticks=new();
 class CombatStub{public bool IsLoaded=true;public object Call(string method)=>null;}CombatStub MobileEventCombat;
 Dictionary<ulong,Claim> dirtyClaims=new();HashSet<string> dirtyEvents=new();Dictionary<ulong,BaseEntity> live=new();Dictionary<BaseEntity,Claim> pending=new();
 Session Current=>ledger?.Current;string TrainPath=>Path.Combine(Interface.Oxide.DataDirectory,DataFile+".json");
 void PrintError(string message){Errors++;}void Puts(string message){}void StopTrain(){Stops++;if(ThrowStop)throw new Exception("native stop failure");}void IndexContainers(BaseEntity e){Indexed++;}void ForgetContainers(BaseEntity e){}void NextTick(Action action){ticks.Enqueue(action);}
 bool InstallPatches(){Installs++;return true;}void Finish(string reason){Finishes++;Current.Phase=Phase.Closed;}void CleanupOwned(string id){Cleanups++;}void Schedule(){ledger.NextSpawn=1000;ledger.NextTier="normal";}void RefreshScheduledTier(){}void Tick(){}DeckWork deckWork;int deckFrame=-1;List<ulong>DeckUpdates=new();Action DeckCallback;void UpdateOneDeckGuard(DeckWork work,ulong id){DeckUpdates.Add(id);DeckCallback?.Invoke();}void TrySettlement(){Settlements++;}bool DefenderAttack(BaseEntity e,Claim c,HitInfo hit)=>true;
 MEMBERS
 static int checks;static void Check(bool yes,string why){if(!yes)throw new Exception(why);checks++;}
 static Test Boot(){var p=new Test();instance=p;p.ledger=File.Exists(p.TrainPath)?JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(p.TrainPath)):new Ledger();p.OpenTrainJournal();p.healthy=true;return p;}
 static Test Fresh(string root,string name){Interface.Oxide.DataDirectory=Path.Combine(root,name);Directory.CreateDirectory(Interface.Oxide.DataDirectory);BaseNetworkable.serverEntities=new();var p=Boot();p.ledger.Save=p.SaveIdentity();p.ledger.Current=new Session{Id="scene",Tier="normal",Phase=Phase.Combat,Members=new(){123,456}};p.RememberTrainEvent("scene");p.CheckpointTrain(true);return p;}
 Claim C(ulong id,Kind kind=Kind.Npc)=>new Claim{Id=id,Token=7,EventId="scene",Prefab="npc",Kind=kind,Local=new Vector3(-1.45f,1.8f,3.25f),Members=new(){123,456}};
 BaseCombatEntity E(ulong id){var e=new BaseCombatEntity();e.net.ID=new NetworkableId(id);BaseNetworkable.serverEntities.Values[id]=e;return e;}
 public static void Main(string[]args){string root=args[0];var p=Fresh(root,"large");for(ulong id=1000;id<101000;id++){p.ledger.Entities[id]=p.C(id,Kind.Corpse);p.ledger.EventIds.Add("history-"+id);}p.CheckpointTrain(true);var baseline=File.ReadAllBytes(p.TrainPath);var entity=p.E(1);var claim=p.C(1);p.Attach(entity,claim);claim.Parent=99;claim.Filled=true;p.MarkTrainClaim(claim);p.Save();p.ledger.Current.Enemies.Add(1);p.OnEntityDeath(entity,new HitInfo());p.RememberTrainEvent("second-event");p.ledger.Current.X=400;p.ledger.Current.PatrolSeconds=17;p.Save();
 Check(p.trainJournal.Bytes<16384&&File.ReadAllBytes(p.TrainPath).SequenceEqual(baseline),"native registration, attachment, death and periodic position append current deltas beside 100000 claims and historical event IDs");var cold=Boot();var restored=cold.ledger.Entities[1];
 Check(cold.ledger.Entities.Count==100001&&cold.ledger.EventIds.Count==100002&&cold.ledger.EventIds.Contains("second-event")&&restored.Dead&&restored.Filled&&restored.Parent==99&&restored.Local.x==claim.Local.x&&restored.Local.y==claim.Local.y&&cold.Current.Defeated.Contains(1)&&cold.Current.X==400&&cold.Current.PatrolSeconds==17,"cold replay preserves xyz, fixed membership, parent, combat progress, positions and separate event history");
 var idleSnapshot=File.ReadAllBytes(p.TrainPath);long idleSequence=p.trainJournal.Sequence;long idleBytes=p.trainJournal.Bytes;for(int idle=0;idle<2000;idle++)p.OnServerSave();Check(p.trainJournal.Sequence==idleSequence&&p.trainJournal.Bytes==idleBytes&&File.ReadAllBytes(p.TrainPath).SequenceEqual(idleSnapshot),"2000 unchanged periodic saves append zero frames/bytes beside large history");p.Current.PatrolSeconds=19;p.OnServerSave();Check(p.trainJournal.Sequence==idleSequence+1&&Boot().Current.PatrolSeconds==19,"periodic save durably captures changed bounded current metadata before optional compaction");p.Current.PatrolSeconds=17;p.Save();
 Check(!File.ReadAllText(p.TrainPath).Contains("normalized"),"finite vector converter never serializes Unity computed properties");long sequence=cold.trainJournal.Sequence;cold.CheckpointTrain();cold.CheckpointTrain();Check(cold.trainJournal.Sequence==sequence&&cold.trainJournal.Bytes==0,"idle checkpoints produce no additional snapshot frame");
 p=Fresh(root,"native-empty");var box=new StorageContainer();box.net.ID=new NetworkableId(11);claim=p.C(11,Kind.Crate);p.Attach(box,claim);p.Current.Phase=Phase.Looting;p.OnEntityKill(box);cold=Boot();Check(cold.Current.EmptyCrates.Contains(11)&&cold.ledger.Entities[11].Dead,"actual empty reward destruction preserves coupled depletion proof");
 p=Fresh(root,"native-populate");var loot=new LootContainer();loot.net.ID=new NetworkableId(12);claim=p.C(0,Kind.Crate);p.pending[loot]=claim;Check(LootPrefix(loot)&&!LootPrefix(loot),"actual native fill prefix records attempted first population and rejects replay");p.Attach(loot,claim);Check(Boot().ledger.Entities[12].LootAttempted,"pre-spawn population intent is captured by actual native registration");
 p=Fresh(root,"delayed-body");entity=p.E(2);claim=p.C(2,Kind.Corpse);p.Attach(entity,claim);p.OnEntityKill(entity);var newer=p.C(2,Kind.Bag);newer.Token=9;var next=p.E(2);next.OwnerID=9;p.Attach(next,newer);while(p.timer.Jobs.Count>0){Time.frameCount++;p.timer.Jobs.Dequeue()();}Check(ReferenceEquals(p.ledger.Entities[2],newer)&&ReferenceEquals(p.live[2],next)&&Boot().ledger.Entities[2].Token==9,"late corpse removal cannot delete replacement record or live entity reference");
 instance=p;p.OnEntityKill(next);while(p.timer.Jobs.Count>0){Time.frameCount++;p.timer.Jobs.Dequeue()();}Check(!Boot().ledger.Entities.ContainsKey(2),"exact native body destruction persists tombstone");
 p=Fresh(root,"append-failure");baseline=File.ReadAllBytes(p.TrainPath);string journal=Path.ChangeExtension(p.TrainPath,".journal");bool failed=false;using(var held=new FileStream(journal,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){try{p.Attach(p.E(3),p.C(3));}catch{failed=true;}}
 Check(failed&&p.trainStorageFailed&&!p.healthy&&p.Stops==1&&!p.Save()&&!p.CheckpointTrain(true)&&File.ReadAllBytes(p.TrainPath).SequenceEqual(baseline)&&!Boot().ledger.Entities.ContainsKey(3),"actual append lock stops train and latches storage instead of overwriting uncertain registration on next periodic save");
 p=Fresh(root,"stop-failure");p.ThrowStop=true;p.ledger.Current.PatrolSeconds=1;using(var held=new FileStream(Path.ChangeExtension(p.TrainPath,".journal"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))Check(!p.Save()&&p.trainStorageFailed&&p.Errors==2,"native stop exception cannot escape storage closure or hide original write failure");
 p=Fresh(root,"snapshot-failure");p.Attach(p.E(4),p.C(4));baseline=File.ReadAllBytes(p.TrainPath);journal=Path.ChangeExtension(p.TrainPath,".journal");var delta=File.ReadAllBytes(journal);string directory=Interface.Oxide.DataDirectory;Interface.Oxide.DataDirectory=p.TrainPath;bool saved=p.CheckpointTrain(true);Interface.Oxide.DataDirectory=directory;Check(!saved&&p.trainStorageFailed&&File.ReadAllBytes(p.TrainPath).SequenceEqual(baseline)&&File.ReadAllBytes(journal).SequenceEqual(delta)&&Boot().ledger.Entities.ContainsKey(4),"actual snapshot path failure preserves committed entity delta");
 p=Fresh(root,"legacy-vector");string legacy="{\"Save\":\"legacy-map\",\"Entities\":{\"5\":{\"Id\":5,\"Token\":7,\"EventId\":\"scene\",\"Prefab\":\"npc\",\"Kind\":0,\"Local\":{\"x\":-1.45,\"y\":1.8,\"z\":3.25}}}}";File.WriteAllText(p.TrainPath,legacy);cold=Boot();Check(cold.ledger.Epoch.Length==32&&cold.ledger.Entities[5].Local.z==3.25f&&cold.ledger.Entities[5].Token==7,"legacy installed-Carbon xyz object shape migrates without geometry or token loss");
 p=Fresh(root,"bad-local");claim=p.C(6);claim.Local.x=float.NaN;p.trainJournal.Append("6",claim);baseline=File.ReadAllBytes(p.TrainPath);journal=Path.ChangeExtension(p.TrainPath,".journal");delta=File.ReadAllBytes(journal);failed=false;try{Boot();}catch{failed=true;}Check(failed&&File.ReadAllBytes(p.TrainPath).SequenceEqual(baseline)&&File.ReadAllBytes(journal).SequenceEqual(delta),"invalid but checksummed vector cannot checkpoint or truncate recovery evidence");
 p=Fresh(root,"missing-fields");p.trainJournal.Append("state",new object());baseline=File.ReadAllBytes(p.TrainPath);failed=false;try{Boot();}catch{failed=true;}Check(failed&&File.ReadAllBytes(p.TrainPath).SequenceEqual(baseline),"incomplete state delta cannot reset confirmed encounter and scheduler");
 p=Fresh(root,"bad-event");p.trainJournal.Append("e:other",false);baseline=File.ReadAllBytes(p.TrainPath);failed=false;try{Boot();}catch{failed=true;}Check(failed&&File.ReadAllBytes(p.TrainPath).SequenceEqual(baseline),"unsupported event-history mutation fails closed");
 p=Fresh(root,"missing");p.Attach(p.E(7),p.C(7));File.Delete(p.TrainPath);failed=false;try{Boot();}catch{failed=true;}Check(failed&&!File.Exists(p.TrainPath),"missing identity snapshot cannot adopt surviving train journal");
 p=Fresh(root,"wipe");p.Attach(p.E(8),p.C(8));sequence=p.trainJournal.Sequence;p.ledger=new Ledger{Save="new-map",Epoch=p.ledger.Epoch,Sequence=sequence};p.dirtyClaims.Clear();p.dirtyEvents.Clear();p.CheckpointTrain(true);cold=Boot();Check(cold.ledger.Save=="new-map"&&cold.ledger.Entities.Count==0&&cold.ledger.EventIds.Count==0&&cold.ledger.Sequence==sequence,"new-world snapshot cannot replay old claims or event-maintenance IDs");
 p=Fresh(root,"init-invalid");claim=p.C(9);claim.Token=0;p.ledger.Entities[9]=claim;p.CheckpointTrain(true);baseline=File.ReadAllBytes(p.TrainPath);BaseNetworkable.serverEntities.Finds=0;var init=new Test();init.OnServerInitialized();Check(!init.healthy&&init.trainStorageFailed&&init.ledger==null&&init.Indexed==0&&init.Installs==0&&BaseNetworkable.serverEntities.Finds==0&&File.ReadAllBytes(p.TrainPath).SequenceEqual(baseline),"actual startup never resolves or patches unvalidated ownership");
 p=Fresh(root,"init-valid");p.Attach(p.E(10),p.C(10));init=new Test();init.OnServerInitialized();Check(init.healthy&&init.patched&&init.Indexed==1&&init.Finishes==1&&init.Cleanups==1&&init.timer.Calls==2&&Boot().Current.Phase==Phase.Closed,"actual startup replays first then invokes existing interrupted-run cancellation without spawning rewards");
 p=Fresh(root,"mass-bodies");for(ulong id=1000;id<1256;id++){var body=p.E(id);p.Attach(body,p.C(id,Kind.Corpse));p.OnEntityKill(body);}Check(p.timer.Jobs.Count==1&&p.bodyRetirements.Count==256,"mass natural corpse destruction coalesces one bounded worker");long beforeMass=p.trainJournal.Sequence;int bodyFrames=0;while(p.timer.Jobs.Count>0){int beforeCount=p.ledger.Entities.Count;Time.frameCount++;p.timer.Jobs.Dequeue()();Check(beforeCount-p.ledger.Entities.Count<=128,"one retirement frame changes at most 128 exact bodies");bodyFrames++;}Check(bodyFrames>=2&&p.trainJournal.Sequence-beforeMass==bodyFrames&&Boot().ledger.Entities.Count==0,"natural bodies use one real durable append per bounded frame and cold replay all tombstones");
 p=Fresh(root,"body-disk-failure");entity=p.E(2);p.Attach(entity,p.C(2,Kind.Corpse));p.OnEntityKill(entity);using(var held=new FileStream(Path.ChangeExtension(p.TrainPath,".journal"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){Time.frameCount++;p.timer.Jobs.Dequeue()();}Check(!p.healthy&&p.trainStorageFailed&&Boot().ledger.Entities.ContainsKey(2),"natural body retirement actual append failure preserves durable ownership for cold reconciliation");
 p=Fresh(root,"body-world");entity=p.E(2);p.Attach(entity,p.C(2,Kind.Corpse));p.OnEntityKill(entity);SaveRestore.WipeId="another-wipe";Time.frameCount++;p.timer.Jobs.Dequeue()();Check(p.ledger.Entities.ContainsKey(2),"old-world natural retirement cannot remove a reused network identity");SaveRestore.WipeId="wipe-a";
 p=Fresh(root,"deck-budget");p.patched=true;for(ulong id=1;id<=28;id++)p.Current.Enemies.Add(id);p.DeckTick();Check(p.DeckUpdates.Count<=4,"deck admission performs at most four guard updates before yielding");int deckFrames=0;while(p.timer.Jobs.Count>0){int count=p.DeckUpdates.Count;Time.frameCount++;p.timer.Jobs.Dequeue()();Check(p.DeckUpdates.Count-count<=4,"one shared deck frame performs at most four guards/1ms");deckFrames++;}Check(p.DeckUpdates.Count==28&&deckFrames>=6,"all maximum-tier guard identities get one fair deck update");
 p=Fresh(root,"deck-reentry");p.patched=true;p.Current.Enemies.AddRange(new ulong[]{1,2,3,4});var original=p.Current;p.DeckCallback=()=>p.ledger.Current=new Session{Id="replacement",Phase=Phase.Combat};p.DeckTick();while(p.timer.Jobs.Count>0){Time.frameCount++;p.timer.Jobs.Dequeue()();}Check(p.DeckUpdates.Count==1&&p.Current.Id=="replacement","native deck reentry replacing the session prevents every later guard update");
 p=Fresh(root,"deck-world");p.patched=true;p.Current.Enemies.Add(1);p.DeckTick();p.Current.Enemies.Add(2);SaveRestore.WipeId="new-wipe";while(p.timer.Jobs.Count>0){Time.frameCount++;p.timer.Jobs.Dequeue()();}Check(p.DeckUpdates.Count<=1,"world-change callback cannot update a later deck guard");SaveRestore.WipeId="wipe-a";
 Console.WriteLine("PASS: "+checks+" production train current-claim/event-history/vector/real-file/startup/failure checks; native callbacks are doubles");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/ArmoredTrainEvent.cs').read_text()
    assert 'if (!Save()) throw new Exception("Cannot persist train attachment and loot state")' in helper.member(source, 'private BaseEntity Spawn(')
    pieces = [source.split('// BEGIN TRAIN PURE RULES')[1].split('\n', 1)[1].split('// END TRAIN PURE RULES')[0]]
    pieces += [helper.member(source, 'private sealed class ' + name) for name in ('Claim', 'Ledger', 'TrainState', 'TrainLocalJson')]
    pieces.append('private enum Kind' + source.split('private enum Kind', 1)[1].split('\n', 1)[0])
    for name in ('SaveIdentity', 'OnServerInitialized', 'Save', 'FailTrainStorage', 'MarkTrainClaim', 'RemoveTrainClaim', 'RememberTrainEvent', 'TrainMetadata', 'FiniteTrain', 'ValidateTrainState', 'ValidateTrainClaim', 'ValidateTrainLedger', 'OpenTrainJournal', 'WriteTrainSnapshot', 'OnServerSave', 'CheckpointTrain', 'Attach', 'Find', 'OnEntityDeath', 'OnEntityKill', 'LootPrefix'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(helper.member(source, source[match.start():source.index('(', match.start()) + 1].strip()))
    pieces.append(source.split('// BEGIN TRAIN EVENT VIEWS')[1].split('\n', 1)[1].split('// END TRAIN EVENT VIEWS')[0])
    pieces.append(helper.member(source, 'private sealed class DeckWork'))
    for name in ('DeckTick','CurrentDeckWork','ContinueDeckWork'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(helper.member(source, source[match.start():source.index('(',match.start())+1].strip()))
    pieces.append(source.split('// BEGIN TRAIN BODY RETIREMENT WORK')[1].split('// END TRAIN BODY RETIREMENT WORK')[0])
    pieces.append((ROOT / 'src/shared/RecordJournal.cs').read_text())
    pieces.append((ROOT / 'src/shared/RewardFrameBudget.cs').read_text())
    with tempfile.TemporaryDirectory(prefix='train-journal-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(CODE.replace(' MEMBERS', '\n'.join(pieces)))
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414;0169</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet', '--', str(work / 'data')], check=True)


if __name__ == '__main__':
    main()
