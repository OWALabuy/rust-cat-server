#!/usr/bin/env python3
"""Production Dome Open with large retained history, real journals and failure paths.

Native spawn/zone/Unity operations are doubles. Startup and checkpoint costs are
reported separately; this is not a live activity or a Unity frame-time test.
"""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT=Path(__file__).resolve().parents[1]
def module(name):
    spec=importlib.util.spec_from_file_location(name,ROOT/'tools'/f'{name}.py')
    value=importlib.util.module_from_spec(spec);spec.loader.exec_module(value);return value
cleanup=module('test-dome-cleanup')
GUARD=r'''
class GuardedDictionary<K,V>:Dictionary<K,V>{
 public static bool ForbidHistory;public static int Enumerations,ValueReads;
 public new ValueCollection Values{get{ValueReads++;if(ForbidHistory)throw new Exception("whole history Values forbidden");return base.Values;}}
 public new Enumerator GetEnumerator(){Enumerations++;if(ForbidHistory)throw new Exception("whole history enumeration forbidden");return base.GetEnumerator();}
}
'''
TESTS=r'''
 Ledger ReadDurable(){var disk=JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(DomePath));var journal=new RecordJournal(Path.ChangeExtension(DomePath,".journal"),disk.Epoch,disk.Sequence,(key,value)=>{if(key=="state"){var state=value.ToObject<SessionState>();disk.Current=state.Current;disk.NextOpen=state.NextOpen;disk.ScheduleVersion=state.ScheduleVersion;disk.SaveIdentity=state.SaveIdentity;}else if(value.Type==Newtonsoft.Json.Linq.JTokenType.Null)disk.Entities.Remove(ulong.Parse(key,CultureInfo.InvariantCulture));else disk.Entities[ulong.Parse(key,CultureInfo.InvariantCulture)]=value.ToObject<Claim>();});return disk;}
 static void NoHistory(bool value){GuardedDictionary<ulong,Claim>.ForbidHistory=value;GuardedDictionary<ulong,Claim>.Enumerations=GuardedDictionary<ulong,Claim>.ValueReads=0;}
 static void Reset(DomeEvent p){p.EntityReads=p.SaveCalls=p.CheckpointCalls=p.SnapshotWrites=p.ZonesCreated=p.Spawns=0;NoHistory(true);}
 static DomeEvent Idle(string root,string name){NoHistory(false);var p=Fresh(root,name);p.Current.Phase=Phase.Ended;p.Current.CleanupPending=false;p.Save();p.CheckpointDome(true);return p;}
 public static void Main(string[]args){string root=args[0];var p=Idle(root,"large");for(ulong id=1;id<=100000;id++){var c=p.C(id,id%2==0?Kind.Corpse:Kind.Debris,"old-scene");p.TrackDomeClaim(c);var e=new BaseEntity{OwnerID=c.Token,PrefabName=c.Prefab};e.net.ID.Value=id;e.Killed=p.OnEntityKill;p.live[id]=e;BaseNetworkable.serverEntities.All[id]=e;}p.CheckpointDome(true);var original=File.ReadAllBytes(p.DomePath);long before=p.domeJournal.Bytes;Reset(p);
 var watch=System.Diagnostics.Stopwatch.StartNew();p.Open();watch.Stop();
 Check(p.storageHealthy&&p.Current.Phase==Phase.Waiting&&p.Spawns==1&&p.ZonesCreated==1,"production Open creates its waiting session, native zone and crate");
 Check(p.EntityReads==0&&GuardedDictionary<ulong,Claim>.ValueReads==0&&GuardedDictionary<ulong,Claim>.Enumerations==0,"opening beside 100000 retained claims performs zero historical enumeration and zero Entity lookups");
 Check(p.SnapshotWrites==0&&p.CheckpointCalls==0&&p.SaveCalls==3&&File.ReadAllBytes(p.DomePath).SequenceEqual(original),"opening commits three bounded production journal frames without rewriting the full snapshot");
 Check(p.ledger.Entities.Count==100001&&p.domeJournal.Bytes-before<8192&&p.ReadDurable().Current.InsideBox==p.Current.InsideBox,"native registration and inside-box identity reach the real journal without discarding historical ownership");
 Console.WriteLine("MEASURE history=100000 openingMs="+watch.Elapsed.TotalMilliseconds+" entityReads="+p.EntityReads+" historyEnumerations="+GuardedDictionary<ulong,Claim>.Enumerations+" checkpointCalls="+p.CheckpointCalls+" snapshotWrites="+p.SnapshotWrites+" journalDelta="+(p.domeJournal.Bytes-before));
 p.MakeZoneCallback=p.BeforeSpawn=null;int openingReads=0;long openingFrames=0;for(int run=0;run<25;run++){p.Finish(false,"cancel");p.Drain();Check(p.DomeCleanupCount(p.Current.Id)==0&&p.ledger.Entities.Count==100000,"normal cleanup retires its dead box receipt without visiting retained loot");Reset(p);long seq=p.domeJournal.Sequence;p.Open();openingReads+=p.EntityReads;openingFrames+=p.domeJournal.Sequence-seq;Check(p.Current.Phase==Phase.Waiting&&p.Spawns==1&&p.EntityReads==0&&p.SnapshotWrites==0&&p.CheckpointCalls==0&&GuardedDictionary<ulong,Claim>.Enumerations==0&&GuardedDictionary<ulong,Claim>.ValueReads==0,"repeated opening uses the same bounded operation count as the first");}
 Check(openingReads==0&&openingFrames==75&&File.ReadAllBytes(p.DomePath).SequenceEqual(original),"25 repeated openings write 75 incremental frames and leave the 100000-claim cold snapshot unchanged");
 NoHistory(false);var coldWatch=System.Diagnostics.Stopwatch.StartNew();var cold=Boot();coldWatch.Stop();double replayMs=coldWatch.Elapsed.TotalMilliseconds;Check(cold.storageHealthy&&cold.ledger.Entities.Count==100001&&cold.Current.Id==p.Current.Id&&cold.Current.InsideBox==p.Current.InsideBox,"real cold replay restores the latest waiting session and all historical ownership");
 coldWatch.Restart();cold.domeRecovering=true;var recoveryContext=cold.CaptureDomeContext();int recoveryFrames=0,maxReads=0;while(cold.domeRecovering){int reads=BaseNetworkable.serverEntities.Reads;if(recoveryFrames==0)cold.ContinueDomeRecovery(recoveryContext);else cold.Frame();maxReads=Math.Max(maxReads,BaseNetworkable.serverEntities.Reads-reads);if(++recoveryFrames>100000)throw new Exception("recovery did not finish");}coldWatch.Stop();Check(maxReads<=128&&recoveryFrames>1&&cold.Startups==1,"cold restoration uses at most 128 native identity checks/1ms per shared frame and completes once");Check(cold.live.Count==100001&&cold.ledger.Entities[1].Members.SequenceEqual(new ulong[]{123,456}),"cold native restoration preserves live historical loot and fixed membership");Console.WriteLine("LIMIT coldReplayAndCheckpointMs="+replayMs+" coldRestoreMs="+coldWatch.Elapsed.TotalMilliseconds+" nativeLookups="+BaseNetworkable.serverEntities.Reads+" maxReadsPerFrame="+maxReads+" frames="+recoveryFrames+"; native lookups use production recovery queue");
 p=Idle(root,"durable-native-boundary");bool durableZone=false,durableSpawn=false;p.MakeZoneCallback=()=>{var disk=p.ReadDurable();durableZone=disk.Current.Id==p.Current.Id&&disk.Current.Phase==Phase.Waiting;};p.BeforeSpawn=()=>{var disk=p.ReadDurable();durableSpawn=disk.Current.Id==p.Current.Id&&disk.Current.Phase==Phase.Waiting&&p.ZonesCreated==1;};p.Open();Check(durableZone&&durableSpawn&&p.ReadDurable().Current.InsideBox==p.Current.InsideBox,"actual state journal is durable before native zone creation and crate generation; callback reads measured separately from the large-history opening");
 p=Idle(root,"dead-active-box");var box=(LootContainer)p.Add(1,Kind.InsideBox);p.Current.Phase=Phase.Looting;p.Current.InsideBox=1;p.ledger.Entities[1].Ready=true;p.MarkClaim(p.ledger.Entities[1]);p.Save();box.Kill();Check(p.Current.Phase==Phase.Looting&&p.ledger.Entities[1].Killed&&p.ledger.Entities[1].Empty&&p.DomeCleanupCount("scene")==1&&!p.ResumeTerminalDomeCleanup(),"empty dead box receipt is retained during active looting and indexed for eventual terminal retirement");Check(p.ReadDurable().Entities[1].Empty&&p.ReadDurable().Current.Phase==Phase.Looting,"active empty-box proof is durably preserved until settlement no longer needs it");p.Finish(true,"done");p.Drain();Check(!p.Current.CleanupPending&&!p.ledger.Entities.ContainsKey(1)&&!p.ReadDurable().Entities.ContainsKey(1),"terminal cleanup durably retires the already-dead box without a new native Kill");
 p=Idle(root,"intent-lock");var prior=p.Current.Id;original=File.ReadAllBytes(p.DomePath);string journal=Path.ChangeExtension(p.DomePath,".journal");Reset(p);using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))p.Open();Check(!p.storageHealthy&&p.Spawns==0&&p.ZonesCreated==0&&p.CheckpointCalls==0&&p.SnapshotWrites==0&&File.ReadAllBytes(p.DomePath).SequenceEqual(original),"real initial journal lock closes opening before native zone or crate operations");NoHistory(false);cold=Boot();Check(cold.storageHealthy&&cold.Current.Id==prior&&cold.Current.Phase==Phase.Ended,"cold replay after rejected opening retains the previous terminal session");
 p=Idle(root,"zone-rejected");p.ZoneOk=false;Reset(p);p.Open();Check(p.Spawns==0&&p.ZonesCreated==1&&p.Current.Phase==Phase.Cancelled&&p.Current.CleanupPending&&p.ReadDurable().Current.CleanupPending,"failed native zone creation keeps a durable cancelled cleanup intent and creates no crate");p.Drain();Check(!p.Current.CleanupPending&&!p.cleaning,"zone failure cleanup completes without a history sweep or snapshot");
 p=Idle(root,"checkpoint-failure");p.Open();string originalPath=p.DomePath;original=File.ReadAllBytes(originalPath);var delta=File.ReadAllBytes(Path.ChangeExtension(originalPath,".journal"));string directory=Interface.Oxide.DataDirectory;Interface.Oxide.DataDirectory=originalPath;Check(!p.CheckpointDome(true)&&!p.storageHealthy,"later snapshot path failure is still detected independently of opening's incremental commit");Interface.Oxide.DataDirectory=directory;Check(File.ReadAllBytes(originalPath).SequenceEqual(original)&&File.ReadAllBytes(Path.ChangeExtension(originalPath,".journal")).SequenceEqual(delta),"failed later checkpoint preserves the exact old snapshot and newly opened session journal");NoHistory(false);cold=Boot();Check(cold.Current.InsideBox!=0&&cold.Current.Phase==Phase.Waiting,"cold replay after failed checkpoint retains the fully registered newly opened crate");
 p=Idle(root,"retirement-lock");box=(LootContainer)p.Add(1,Kind.InsideBox);p.Current.Phase=Phase.Looting;p.ledger.Entities[1].Ready=true;p.MarkClaim(p.ledger.Entities[1]);p.Save();box.Kill();p.Finish(true,"done");journal=Path.ChangeExtension(p.DomePath,".journal");using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))p.Frame();Check(!p.storageHealthy&&p.Current.CleanupPending&&p.domeCleanup.Failed,"real dead-box retirement append failure pauses the terminal cleanup");NoHistory(false);cold=Boot();Check(cold.Current.CleanupPending&&cold.ledger.Entities.ContainsKey(1),"failed retirement does not erase the last durable box receipt from cold replay");cold.RestoreClaims();cold.CheckpointDome(true);cold.ResumeDomeCleanup();cold.Drain();Check(!cold.Current.CleanupPending&&!cold.ledger.Entities.ContainsKey(1),"cold restoration reconciles the exact absent box before committing cleanup complete");
 p=Idle(root,"recovery-stale");p.domeRecovering=true;var oldRecovery=p.CaptureDomeContext();p.ledger.Current=new Session{Id="replacement",Phase=Phase.Waiting};p.ContinueDomeRecovery(oldRecovery);Check(p.Startups==0&&p.timer.Tasks.Count==0,"old recovery callback cannot start a replacement session");
 p=Idle(root,"native-queue");p.Current.Phase=Phase.Looting;int nativeWork=0;for(int i=0;i<32;i++)p.QueueDomeNative(p.CaptureDomeContext(),()=>nativeWork++);while(p.timer.Tasks.Count>0){int beforeWork=nativeWork;p.Frame();p.ContinueDomeNative();Check(nativeWork-beforeWork<=1,"native reward follow-up takes at most one shared frame item");}Check(nativeWork==32,"all deferred reward readiness/cooling work completes");var oldContext=p.CaptureDomeContext();p.QueueDomeNative(oldContext,()=>nativeWork++);p.ledger.Current=new Session{Id="new",Phase=Phase.Waiting};p.Drain();Check(nativeWork==32,"old reward callback cannot act in a replacement session");
 p=Idle(root,"source-deadlines");for(int i=0;i<100000;i++)p.sourceHistory[new BaseEntity()]=p.C((ulong)(1000+i),Kind.Projectile);var deadSources=new List<BaseEntity>();for(int i=0;i<512;i++){var e=new BaseEntity();deadSources.Add(e);p.sourceHistory[e]=p.C((ulong)(200000+i),Kind.Fire);p.RememberSourceRemoval(e);}p.SimNow=161;int pruneFrames=0;while(p.sourceDeadlines.Count>0){int priorSources=p.sourceHistory.Count;p.PruneSourceHistory();Check(priorSources-p.sourceHistory.Count<=128,"one source-history prune examines at most 128 due entries/1ms");pruneFrames++;}Check(p.sourceHistory.Count==100000&&pruneFrames>=4,"100000 live sources are absent from expiration work and all dead-source references retire");
 p=Idle(root,"recovery-disk");p.TrackDomeClaim(p.C(777,Kind.Corpse));p.CheckpointDome(true);cold=Boot();cold.domeRecovering=true;var faultContext=cold.CaptureDomeContext();journal=Path.ChangeExtension(cold.DomePath,".journal");using(var held=new FileStream(journal,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){Time.frameCount++;cold.ContinueDomeRecovery(faultContext);}Check(!cold.storageHealthy&&!cold.domeRecovering&&cold.Startups==0&&Boot().ledger.Entities.ContainsKey(777),"cold restoration real tombstone append failure retains durable claim and never starts activity");cold=Boot();cold.domeRecovering=true;Time.frameCount++;cold.ContinueDomeRecovery(cold.CaptureDomeContext());cold.Drain();Check(cold.Startups==1&&!Boot().ledger.Entities.ContainsKey(777),"next cold restoration reconciles the exact absent entity after failed append");
 p=Idle(root,"quarantine-budget");for(ulong id=1;id<=64;id++){var c=p.C(id,Kind.Debris);c.Quarantined=true;p.TrackDomeClaim(c);var debris=new HelicopterDebris{OwnerID=c.Token,PrefabName=c.Prefab};debris.net.ID.Value=id;BaseNetworkable.serverEntities.All[id]=debris;}p.CheckpointDome(true);HelicopterDebris.Cooled.Clear();cold=Boot();cold.domeRecovering=true;Time.frameCount++;cold.ContinueDomeRecovery(cold.CaptureDomeContext());cold.Drain();Check(HelicopterDebris.Cooled.Values.Sum()==64&&HelicopterDebris.Cooled.Values.Max()==1&&cold.Startups==1&&Boot().ledger.Entities.Values.All(c=>!c.Quarantined),"cold quarantine restores at most one native debris/crate object per shared frame and durably replays all readiness flags");
 Console.WriteLine("PASS: "+checks+" production Dome opening/history-index/real-file/failure/cold-recovery checks; native APIs are doubles");}
}
'''

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');a=parser.parse_args()
    source=(ROOT/'src/plugins/DomeEvent.cs').read_text()
    code=cleanup.CODE[:cleanup.CODE.index(' public static void Main(')]
    code=code.replace('class HelicopterDebris:BaseEntity{}', 'class HelicopterDebris:BaseEntity{public static Dictionary<int,int> Cooled=new();public void OnCooledDown(){Cooled[Time.frameCount]=Cooled.GetValueOrDefault(Time.frameCount)+1;}}class LockedByEntCrate:LootContainer{public void SetLockingEnt(object e){}}')
    code=code.replace('class DomeEvent{', 'class DomeEvent{void SetCrate(HackableLockedCrate h,bool a,bool b){}')
    code=code.replace('double Now=>100;', 'double SimNow=100;double Now=>SimNow;')
    code=code.replace('class DomeEvent{',GUARD+'\nclass DomeEvent{bool domeStarting;int domeRecoveryFrame=-1,Startups;void CompleteDomeStartup(){Startups++;}int EntityReads,SaveCalls,CheckpointCalls,SnapshotWrites,ZonesCreated;Action MakeZoneCallback,BeforeSpawn;bool ZoneOk=true;')
    code=code.replace('public BaseEntity Find(NetworkableId id)=>All.GetValueOrDefault(id.Value);','public int Reads;public BaseEntity Find(NetworkableId id){Reads++;return All.GetValueOrDefault(id.Value);}')
    code=code.replace('bool MakeZone()=>true;','bool MakeZone(){ZonesCreated++;MakeZoneCallback?.Invoke();return ZoneOk;}')
    code=code.replace('Spawns++;throw new Exception("unexpected test spawn");','Spawns++;BeforeSpawn?.Invoke();return Add((ulong)(1000000+Spawns+ledger.Sequence),kind,Current.Id,new HackableLockedCrate());')
    pieces=[source.split('// BEGIN DOME PURE RULES')[1].split('\n',1)[1].split('// END DOME PURE RULES')[0]]
    for n in ('Claim','Ledger','SessionState'):
        member=cleanup.helper.member(source,'private sealed class '+n)
        if n=='Ledger':member=member.replace('Dictionary<ulong, Claim> Entities = new Dictionary<ulong, Claim>()','GuardedDictionary<ulong, Claim> Entities = new GuardedDictionary<ulong, Claim>()')
        pieces.append(member)
    pieces.append('private enum Kind'+source.split('private enum Kind',1)[1].split('\n',1)[0])
    for name in ('Init','DomeMetadata','Save','MarkClaim','RemoveClaim','FiniteTime','ValidateSessionState','ValidateClaim','ValidateDomeLedger','OpenDomeJournal','WriteDomeSnapshot','CheckpointDome','Attach','Find','Entity','OnEntityKill','RestoreOneDomeClaim','RestoreClaims','RestoreOneDomeQuarantine','ContinueDomeRecovery','Open'):
        match=re.search(r'^        private (?:static )?[\w<>?,.]+\s+'+name+r'\(',source,re.M)
        member=cleanup.helper.member(source,source[match.start():source.index('(',match.start())+1].strip())
        counter={'Save':'SaveCalls','WriteDomeSnapshot':'SnapshotWrites','CheckpointDome':'CheckpointCalls'}.get(name)
        if counter:
            brace=member.index('{');member=member[:brace+1]+f' {counter}++;'+member[brace+1:]
        if name=='Entity':member=member.replace('=>','{ EntityReads++; return',1).rstrip().removesuffix(';')+'; }'
        pieces.append(member)
    for start,end in (('// BEGIN DOME EVENT INDEXES','// END DOME EVENT INDEXES'),('// BEGIN DOME CLEANUP WORK','// END DOME CLEANUP WORK')):
        pieces.append(source.split(start)[1].split('\n',1)[1].split(end)[0])
    pieces.append(source.split('// BEGIN DOME NATIVE REWARD WORK')[1].split('// END DOME NATIVE REWARD WORK')[0])
    pieces.append(source.split('// BEGIN DOME SOURCE DEADLINES')[1].split('// END DOME SOURCE DEADLINES')[0])
    pieces += [(ROOT/'src/shared/RecordJournal.cs').read_text(),(ROOT/'src/shared/RewardFrameBudget.cs').read_text()]
    code=(code+TESTS).replace(' MEMBERS','\n'.join(pieces))
    with tempfile.TemporaryDirectory(prefix='dome-open-')as folder:
        w=Path(folder);(w/'Program.cs').write_text(code);(w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (w/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([a.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet','--',str(w/'data')],check=True)

if __name__=='__main__':main()
