#!/usr/bin/env python3
"""Exercise production rig save hooks and passive progress with real temporary files."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('rig_persistence', ROOT/'tools/test-oil-rig-wave-persistence.py')
base = importlib.util.module_from_spec(spec)
spec.loader.exec_module(base)

DOUBLES = r'''
class CountingList<T>:List<T>,System.Collections.Generic.IEnumerable<T>{public static int Visits;public new IEnumerator<T> GetEnumerator(){foreach(var row in (List<T>)this){Visits++;yield return row;}}System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();IEnumerator<T> IEnumerable<T>.GetEnumerator()=>GetEnumerator();}
class Transform{public Vector3 position;}
class Net{public Id ID=new();}class Id{public ulong Value;}
class BaseEntity{public Net net=new();public bool IsDestroyed;public string PrefabName="npc";public ulong OwnerID=7;public Transform transform=new();public BaseEntity Parent;public Action KillHook;public BaseEntity GetParentEntity()=>Parent;public void Kill(){KillHook?.Invoke();IsDestroyed=true;}public enum FlagsUpdateMode{SendNetworkUpdate}}
class BaseCombatEntity:BaseEntity{}
class BasePlayer:BaseCombatEntity{public ulong userID;public bool IsNpc,IsConnected=true,Dead;public bool IsDead()=>Dead;public static BasePlayer FindByID(ulong id)=>null;}
class BaseVehicle:BaseCombatEntity{}
class HackableLockedCrate:BaseEntity{public const int Flag_Hacking=1,Flag_FullyHacked=2;public bool isLootable,shouldDecay;public void HackProgress(){}public void CancelInvoke(Action a){}public void RefreshDecay(){}public Flags StartSetFlags(FlagsUpdateMode mode)=>new();public class Flags:IDisposable{public void Set(int flag,bool value){}public void Dispose(){}}}
class CardPlugin{public bool IsLoaded=true;public object Call(string name,params object[] args)=>true;}
static class CuiHelper{public static void DestroyUi(BasePlayer p,string name){}}
class BaseNavigator{public enum NavigationSpeed{Fast}public void SetDestination(Vector3 p,NavigationSpeed speed){}}
class Brain{public BaseNavigator Navigator=new();}
class HumanNPC:BasePlayer{public BaseEntity Mounted;public Brain Brain=new();public BaseEntity GetMounted()=>Mounted;}
class DamageTypes{public void ScaleAll(int value){}}
class HitInfo{public BasePlayer InitiatorPlayer;public BaseEntity Initiator;public DamageTypes damageTypes=new();public int HitMaterial;public bool DoHitEffects;}
'''

TESTS = r'''
 Dictionary<ulong,BaseEntity> world=new();Dictionary<ulong,OwnedEntity> owned=new();
 CardPlugin OilRigCards=new();bool unloading;const string UiName="rig";Dictionary<string,Run> sites=new();HashSet<ulong> displayed=new();Action EraseHook,ProtectionHook;
 bool DispatchRunWorldValid(Run r)=>true;bool CardsOk(object result)=>result is bool ok&&ok;
 void EraseZone(Run r){EraseHook?.Invoke();}void Tell(Run r,string message){}void StopDispatch(Run r){}void TryRefund(Run r,BasePlayer p){}void QueueRefunds(ulong id){}void ResumeOrdinaryRefresh(Run r,HackableLockedCrate c){}
 void RestoreOwnedRecords(){}bool ProtectionDependencies(){ProtectionHook?.Invoke();return false;}bool CreateZone(Run r)=>true;void UnlockCrate(HackableLockedCrate c){}
 void ForgetOwned(Run r,ulong id){owned.Remove(id);}
 class OwnedEntity{public Run Run;public EntityRecord Record;}
 void RememberOwned(Run r,EntityRecord record){owned[record.Id]=new OwnedEntity{Run=r,Record=record};}
 BaseEntity Find(ulong id)=>world.TryGetValue(id,out var e)?e:null;
 bool PositionIn(Run r,Vector3 position)=>true;
 bool MemberIn(Run r,BasePlayer p)=>p!=null&&r.Members.Contains(p.userID);
 bool CombatEnabled(Run r)=>r.Progress.CombatOpen;
 bool CanBurnCorpse(Run r,BaseEntity e,HitInfo h)=>false;Run Source(HitInfo h)=>null;
 void Notice(BasePlayer p,string text){}static double Now=1000;
 static string root;
 static Test Fresh(string name){Interface.Oxide.DataDirectory=Path.Combine(root,name);return Boot();}
 static Run Add(Test p,string name){var r=Make(name);r.Token=7;r.Entities.Clear();r.Progress=new Progress{Phase=Phase.Fighting,TimedSurvival=true,Consumed=true,Started=900,Waves=2,PerWave=2};p.data.Runs.Add(r);p.Save(r);return r;}
 static void Roster(Run r,params ulong[] ids){r.Progress.Expected=new HashSet<ulong>(ids);r.Progress.Deliveries=new(){new Delivery{Number=1,Expected=new HashSet<ulong>(ids)}};}
 HumanNPC Npc(Run r,ulong id){var npc=new HumanNPC{IsNpc=true};npc.net.ID.Value=id;npc.transform.position=new Vector3(1,2,3);world[id]=npc;Record(r,npc,"npc");return npc;}
 static void Main(string[] args){root=args[0];try{
 var p=Fresh("large");for(int n=0;n<100000;n++){var row=Make("old-"+n);p.data.Runs.Add(row);}p.ValidateState();p.Save(null,true);
 var a=Add(p,"a");var b=Add(p,"b");Roster(a,1,2);Roster(b,3);var npc=p.Npc(a,1);var dead=p.Npc(a,2);dead.Dead=true;a.Progress.Landed.Add(2);a.Progress.Deliveries[0].Landed.Add(2);p.Save(a);p.Npc(b,3);p.Save(b);
 string snapshot=p.statePath,journal=Path.ChangeExtension(snapshot,".journal");var before=File.ReadAllBytes(snapshot);int writes=snapshots;long sequence=p.runJournal.Sequence;
 CountingList<Run>.Visits=0;p.ObservePassengers(a);p.ObservePassengers(b);Check(p.deferredRuns.Count==2&&a.Progress.Landed.Contains(1)&&a.Progress.Killed.Contains(2)&&a.NpcHomes.ContainsKey(1),"actual passenger observations mark only the two changed runs");
 Check(p.TickProgress(a,1000,false)==null&&a.Progress.EmptySince==1000&&p.deferredRuns.Count==2,"actual presence tick merges absence into the existing deferred run");
 p.OnServerSave();Check(p.deferredRuns.Count==0&&p.runJournal.Sequence==sequence+2&&p.runJournal.Bytes<16384&&CountingList<Run>.Visits==0,"actual server-save flushes only two runs without traversing 100000 histories");
 Check(snapshots==writes&&File.ReadAllBytes(snapshot).SequenceEqual(before),"small durable journal does not rewrite the large historical snapshot");
 long bytes=p.runJournal.Bytes;var watch=System.Diagnostics.Stopwatch.StartNew();for(int n=0;n<2000;n++)p.OnServerSave();watch.Stop();Check(p.runJournal.Bytes==bytes&&snapshots==writes&&CountingList<Run>.Visits==0,"2000 idle server saves perform zero append, full snapshot or history visits");
 Console.WriteLine($"MEASURE historical=100000 changedRuns=2 appendedRows=2 journalBytes={bytes} snapshotBytes={before.Length} idleSaves=2000 idleMs={watch.Elapsed.TotalMilliseconds}");
 var cold=Boot();a=cold.data.Runs.Single(r=>r.Id=="a");Check(a.Progress.Landed.SetEquals(new ulong[]{1,2})&&a.Progress.Deliveries[0].Landed.SetEquals(new ulong[]{1,2})&&a.Progress.Killed.Contains(2)&&a.NpcHomes[1].Vector.z==3&&a.Progress.EmptySince==1000,"real cold replay preserves arrival, per-delivery arrival, death, home and absence together");
 p=Fresh("damage");a=Add(p,"damage");Roster(a,1);npc=p.Npc(a,1);p.Save(a);writes=snapshots;sequence=p.runJournal.Sequence;var ordinary=new BasePlayer{userID=999};p.DamageRule(npc,new HitInfo{InitiatorPlayer=ordinary},false);Check(p.deferredRuns.Contains(a)&&a.Progress.Landed.Contains(1),"actual damage hook tracks passive landing even when attacker is rejected");p.OnServerSave();Check(p.runJournal.Sequence==sequence+1&&snapshots==writes,"damage-observed landing persists at original save boundary without full history");cold=Boot();Check(cold.data.Runs.Last().Progress.Landed.Contains(1),"damage-observed landing survives real replay");
 p=Fresh("death");a=Add(p,"death");Roster(a,1);npc=p.Npc(a,1);a.Progress.Killed.Add(1);p.Save(a);p.OnEntityDeath(npc,new HitInfo());Check(p.deferredRuns.Contains(a),"actual death hook keeps landing dirty when death statistic was already recorded");p.OnServerSave();Check(Boot().data.Runs.Last().Progress.Landed.Contains(1),"death-hook passive landing is not lost at save boundary");
 p=Fresh("record");a=Add(p,"record");npc=p.Npc(a,9);Check(p.deferredRuns.Contains(a),"actual native Record marks metadata before later caller fields change");a.PlaneId=9;a.Progress.Expected.Add(9);p.OnServerSave();cold=Boot();Check(cold.data.Runs.Last().Entities.Single().Id==9&&cold.data.Runs.Last().PlaneId==9&&cold.data.Runs.Last().Progress.Expected.Contains(9),"exact run reference captures final entity and roster fields at original boundary");
 p=Fresh("same-record");a=Add(p,"same-record");p.DeferRunSave(a);a.Reason="immediate";sequence=p.runJournal.Sequence;Check(p.Save(a)&&p.deferredRuns.Count==0,"immediate durable business save retires exact deferred reference");p.OnServerSave();Check(p.runJournal.Sequence==sequence+1,"server save cannot duplicate an already appended deferred record");
 p=Fresh("replace");a=Add(p,"same");p.DeferRunSave(a);b=Make("same");b.Reason="replacement";p.data.Runs[0]=b;p.OnServerSave();Check(p.deferredRuns.Count==0&&p.runJournal.Sequence==1,"stale reference cannot persist a replacement run with the same ID");
 p=Fresh("append-failure");a=Add(p,"failure");p.DeferRunSave(a);a.Reason="unacknowledged";journal=Path.ChangeExtension(p.statePath,".journal");before=File.ReadAllBytes(journal);using(var locked=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){p.OnServerSave();Check(p.ioFailed&&p.deferredRuns.Contains(a),"real append failure preserves deferred marker and closes service");}Check(File.ReadAllBytes(journal).SequenceEqual(before),"failed append cannot alter confirmed journal");cold=Boot();Check(cold.data.Runs.Last().Reason!="unacknowledged","cold replay never invents an unacknowledged progress write");
 p=Fresh("overflow");for(int n=0;n<257;n++){a=Add(p,"dirty-"+n);p.DeferRunSave(a);}Check(p.deferredRuns.Count==256&&p.deferredOverflow,"257th deferred run selects bounded snapshot fallback without unbounded tracking");writes=snapshots;p.OnServerSave();Check(snapshots==writes+1&&p.deferredRuns.Count==0&&!p.deferredOverflow&&p.runJournal.Bytes==0,"successful overflow snapshot and journal truncation clear markers once");cold=Boot();Check(cold.data.Runs.Count==257,"overflow fallback retains every current record");
 p=Fresh("overflow-failure");for(int n=0;n<257;n++){a=Add(p,"dirty-"+n);p.DeferRunSave(a);}journal=Path.ChangeExtension(p.statePath,".journal");before=File.ReadAllBytes(journal);Directory.CreateDirectory(p.statePath+".tmp");p.OnServerSave();Check(p.ioFailed&&p.deferredOverflow&&p.deferredRuns.Count==256&&File.ReadAllBytes(journal).SequenceEqual(before),"real fallback snapshot failure retains bounded markers and authoritative journal");
 p=Fresh("threshold");a=Add(p,"threshold");a.Reason=new string('x',100000);while(p.runJournal.Bytes<Test.RunCheckpointBytes)p.Save(a);journal=Path.ChangeExtension(p.statePath,".journal");before=File.ReadAllBytes(journal);snapshot=p.statePath;var original=File.ReadAllBytes(snapshot);Directory.CreateDirectory(snapshot+".tmp");p.OnServerSave();Check(p.ioFailed&&File.ReadAllBytes(journal).SequenceEqual(before)&&File.ReadAllBytes(snapshot).SequenceEqual(original),"real threshold snapshot failure never truncates durable increments");Directory.Delete(snapshot+".tmp");cold=Boot();Check(cold.data.Runs.Last().Reason.Length==100000&&cold.runJournal.Bytes==0,"cold recovery replays threshold journal and seals it after storage repair");
 p=Fresh("forced");a=Add(p,"forced");p.DeferRunSave(a);a.Reason="must-snapshot";writes=snapshots;Check(p.Save(null,true)&&snapshots==writes+1&&p.deferredRuns.Count==0,"existing forced recovery/unload boundary snapshots RAM-only progress and clears markers after success");Check(Boot().data.Runs.Last().Reason=="must-snapshot","forced state remains recoverable without an extra append");
 p=Fresh("exact-threshold");a=Add(p,"exact");a.Reason=new string('x',900000);for(int n=0;n<4;n++)p.Save(a);a.Reason="";bytes=p.runJournal.Bytes;p.Save(a);long overhead=p.runJournal.Bytes-bytes;int padding=(int)(RunCheckpointBytes-p.runJournal.Bytes-overhead);Check(padding>0&&padding<1000000,"exact threshold fixture remains inside individual record bound");a.Reason=new string('x',padding);p.Save(a);Check(p.runJournal.Bytes==RunCheckpointBytes,"real journal bytes reach exact compaction threshold");writes=snapshots;p.OnServerSave();Check(!p.ioFailed&&snapshots==writes+1&&p.runJournal.Bytes==0,"production server hook compacts at equality, preserving snapshot-before-truncation");cold=Boot();Check(cold.data.Runs.Last().Reason.Length==padding,"exact-threshold snapshot cold recovery retains final record");
 p=Fresh("truncate-failure");for(int n=0;n<257;n++){a=Add(p,"dirty-"+n);p.DeferRunSave(a);}journal=Path.ChangeExtension(p.statePath,".journal");before=File.ReadAllBytes(journal);using(var locked=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){p.OnServerSave();Check(p.ioFailed&&p.deferredOverflow&&p.deferredRuns.Count==256,"snapshot success followed by actual journal truncate failure retains all markers");}Check(File.ReadAllBytes(journal).SequenceEqual(before),"failed truncation leaves complete original journal untouched");cold=Boot();Check(cold.data.Runs.Count==257,"cold snapshot sequence prevents retained old frames from regressing confirmed state");
 p=Fresh("no-op-observe");a=Add(p,"unchanged");Roster(a,1);p.Npc(a,1);p.Save(a);p.ObservePassengers(a);p.OnServerSave();bytes=p.runJournal.Bytes;for(int n=0;n<100;n++)p.ObservePassengers(a);Check(p.deferredRuns.Count==0,"repeated unchanged passenger observations do not mark the run dirty");p.OnServerSave();Check(p.runJournal.Bytes==bytes,"unchanged observations produce no extra disk append");
 p=Fresh("multi-run-threshold");for(int n=0;n<12;n++){a=Add(p,"large-"+n);a.Reason=new string('x',450000);p.DeferRunSave(a);}writes=snapshots;p.OnServerSave();Check(!p.ioFailed&&p.runJournal.Bytes==0&&p.deferredRuns.Count==0&&snapshots==writes+1,"crossing threshold during deferred flush snapshots remaining RAM rows before journal capacity is exhausted");cold=Boot();Check(cold.data.Runs.Count==12&&cold.data.Runs.All(r=>r.Reason.Length==450000),"mid-flush checkpoint retains changed rows that have not yet received individual appends");
 p=Fresh("main-restore-throw");a=Add(p,"restore");var main=new HackableLockedCrate{PrefabName="native-main"};main.net.ID.Value=9;main.transform.position=new Vector3(1,2,3);p.world[9]=main;p.Record(a,main,"main");npc=p.Npc(a,10);p.Save(a);npc.KillHook=()=>throw new Exception("native cleanup interrupted");bool failed=false;try{p.Cancel(a,true,"cancel");}catch{failed=true;}Check(failed&&a.NativeReleased&&!a.NativeRegistered&&!a.Closing&&p.deferredRuns.Contains(a),"actual Cancel/RestoreMain cleanup exception retains changed native restoration flags and final Closing=false");p.OnServerSave();cold=Boot();Check(cold.data.Runs.Last().NativeReleased&&!cold.data.Runs.Last().NativeRegistered&&!cold.data.Runs.Last().Closing,"restoration flags and false Closing survive real save hook and cold replay after native exception");
 p=Fresh("cleanup-reentrant-save");a=Add(p,"cleanup");npc=p.Npc(a,1);p.Save(a);npc.KillHook=()=>{p.OnServerSave();throw new Exception("native callback saved then failed");};try{p.Cleanup(a,false);}catch{}Check(!a.Closing&&p.deferredRuns.Contains(a),"native server-save callback cannot clear the later Closing=false marker");p.OnServerSave();Check(!Boot().data.Runs.Last().Closing,"finally-reset Closing is durably recovered after reentrant save and exception");
 p=Fresh("radiation-zone-throw");a=Add(p,"radiation");a.Progress.Phase=Phase.Finished;a.Progress.TimedSurvival=true;a.RadiationCleanupPending=true;p.Save(a);p.EraseHook=()=>throw new Exception("zone unavailable");p.CleanupRetainedEnemies(a,"done");Check(a.RadiationCleaned&&!a.RadiationCleanupPending&&p.deferredRuns.Contains(a),"actual radiation cleanup retains changed completion flags if native zone removal interrupts tail save");p.OnServerSave();cold=Boot();Check(cold.data.Runs.Last().RadiationCleaned&&!cold.data.Runs.Last().RadiationCleanupPending,"radiation completion survives original save boundary despite tail exception");
 p=Fresh("recover-reentry");a=Add(p,"recover");a.Progress.Phase=Phase.Finished;a.RewardsApplied=true;p.Save(a);bool savedDuringRecovery=false;p.ProtectionHook=()=>{writes=snapshots;p.OnServerSave();savedDuringRecovery=snapshots==writes+1;throw new Exception("recovery callback failed");};failed=false;try{p.Recover();}catch{failed=true;}Check(failed&&savedDuringRecovery&&!p.recoveringRunState&&p.deferredOverflow,"actual recovery keeps server-save force even after earlier reconciliation checkpoint and preserves fallback on exception");p.ProtectionHook=null;p.OnServerSave();Check(!p.deferredOverflow,"later successful original server boundary retires failed-recovery fallback");
 Console.WriteLine("PASS: "+checks+" production rig save-boundary/passive-progress/real-file/failure/limit checks; native APIs are doubles");
 }finally{if(Directory.Exists(root))Directory.Delete(root,true);}}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT/'src/plugins/OilRigWaves.cs').read_text()
    member = base.helper.member
    pieces = [source.split('// BEGIN PURE EVENT RULES')[1].split('\n', 1)[1].split('// END PURE EVENT RULES')[0]]
    pieces += [member(source, 'private sealed class '+n) for n in ('Point', 'Layout', 'EntityRecord', 'Run', 'State')]
    for name in ('SetRunView', 'IndexRunViews', 'RebuildRunViews', 'PlayerRefunds', 'LatestMemberRun', 'ValidateState', 'ReplayRun', 'WriteStateSnapshot', 'OpenRunJournal', 'Init', 'Save', 'OnServerSave', 'ObservePassengers', 'OnEntityDeath', 'OwnedRecord', 'Matching', 'Claim', 'Record', 'Enemy', 'DamageRule', 'Block', 'RestoreMain', 'Cancel', 'Finish', 'Cleanup', 'CleanupRetainedEnemies', 'Recover', 'ReconcileNativeReservations'):
        import re
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+'+name+r'\(', source, re.M)
        pieces.append(member(source, source[match.start():source.index('(', match.start())+1].strip()))
    pieces.append(source.split('// BEGIN RIG SAVE BOUNDARY')[1].split('// END RIG SAVE BOUNDARY')[0])
    pieces.append(source.split('// BEGIN RIG LIVE VIEWS')[1].split('// END RIG LIVE VIEWS')[0])
    pieces.append('private bool IsActive(Run r) => r.Progress.IsUnfinished || r.Progress.Phase == Phase.Settling || r.Progress.Phase == Phase.AwaitingLoot || r.Progress.Phase == Phase.Looting;')
    pieces.append((ROOT/'src/shared/RecordJournal.cs').read_text())
    prefix = base.CODE.split(' static void Main(string[] args)')[0]
    program = prefix.replace('class Test{', DOUBLES+'\nclass Test{').replace(' MEMBERS', '\n'.join(pieces))+TESTS
    program = program.replace('data.Sequence = sequence;', 'snapshots++;data.Sequence = sequence;')
    program = program.replace('public List<Run> Runs = new List<Run>();', 'public CountingList<Run> Runs = new CountingList<Run>();')
    program = program.replace('public string Computed=>', 'public static float Distance(Vector3 a,Vector3 b)=>MathF.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));public string Computed=>')
    with tempfile.TemporaryDirectory(prefix='rig-save-boundary-') as folder:
        work = Path(folder)
        (work/'Program.cs').write_text(program)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'))
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work/'Test.csproj'), '--verbosity', 'quiet', '--', str(work/'data')], check=True)


if __name__ == '__main__':
    main()
