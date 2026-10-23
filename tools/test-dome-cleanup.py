#!/usr/bin/env python3
"""Exercise production Dome shared cleanup with actual journal files/native doubles.

No Unity actions, live activity, item generation or RCON commands are executed.
"""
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
static class Interface{public static class Oxide{public static string DataDirectory;}}
static class Time{public static int frameCount;}
static class UnityEngine{public static class Random{public static float value=>.5f;}}
static class NativeWorld{public static string Identity="fixture-wipe";}
struct NetworkableId{public ulong Value;public NetworkableId(ulong value){Value=value;}}
class Registry{public Dictionary<ulong,BaseEntity> All=new();public BaseEntity Find(NetworkableId id)=>All.GetValueOrDefault(id.Value);}
class BaseNetworkable{public static Registry serverEntities=new();public Net net=new();}class Net{public ID ID=new();}class ID{public ulong Value;}
class Transform{public int position;}
class BaseEntity:BaseNetworkable{public Transform transform=new();
 public static Dictionary<int,int>Kills=new();public static int Edges;public bool IsDestroyed,RefuseKill;public ulong OwnerID;public string PrefabName="crate";public BaseEntity Parent;public List<BaseEntity> children=new();public Action<BaseNetworkable> Killed;public Action KillCallback,DetachCallback;
 public BaseEntity GetParentEntity(){Edges++;return Parent;}
 public void SetParent(BaseEntity parent,bool keep){Parent?.children.Remove(this);Parent=parent;parent?.children.Add(this);DetachCallback?.Invoke();}
 public void Kill(){if(RefuseKill)return;IsDestroyed=true;Kills[Time.frameCount]=Kills.GetValueOrDefault(Time.frameCount)+1;Killed?.Invoke(this);KillCallback?.Invoke();foreach(var child in children.ToArray())if(!child.IsDestroyed)child.Kill();Parent?.children.Remove(this);}
}
class BaseCombatEntity:BaseEntity{}class LootableCorpse:BaseEntity{}class DroppedItemContainer:BaseEntity{}class DroppedItem:BaseEntity{}class HelicopterDebris:BaseEntity{}class HeldEntity:BaseEntity{}
class LootContainer:BaseCombatEntity{public Inventory inventory=new();}class Inventory{public List<int> itemList=new();}
class HackableLockedCrate:LootContainer{}
class PatrolHelicopter:BaseEntity{public int maxCratesToSpawn=4;}
class BasePlayer:BaseCombatEntity{public static List<BasePlayer>activePlayerList=new();public bool IsNpc;public ulong userID=123;public static BasePlayer FindByID(ulong id)=>new(){userID=id};}
class Plugin{public Action Callback;public int Releases;public object Call(string name,params object[] args){Releases++;Callback?.Invoke();return null;}}
class FakeTimer{public Queue<Action>Tasks=new();public void Once(float delay,Action action)=>Tasks.Enqueue(action);public void Frame(){Time.frameCount++;int count=Tasks.Count;for(int i=0;i<count;i++)Tasks.Dequeue()();}}
class DomeEvent{
 const string DataName="DomeEvent/state";static DomeEvent instance;Ledger ledger;RecordJournal domeJournal;bool storageHealthy,cleaning,patchesReady=true,unloading;int Errors,Indexes,Notices,Zones,Hides;string Error;double Now=>100;
 Dictionary<ulong,Claim>dirtyClaims=new();Dictionary<ulong,BaseEntity>live=new();Dictionary<BaseEntity,Claim>pending=new(),sourceHistory=new();Dictionary<BaseEntity,double>sourceRemovalAfter=new();
 bool bindingMap;string DomePath=>Path.Combine(Interface.Oxide.DataDirectory,DataName+".json");Session Current=>ledger?.Current;
 class DomeContext{public Session Run;public string World,Epoch;}
 bool DomeWorldMatches()=>ReferenceEquals(instance,this)&&ledger!=null&&ledger.SaveIdentity==NativeWorld.Identity;
 DomeContext CaptureDomeContext()=>new(){Run=Current,World=ledger.SaveIdentity,Epoch=ledger.Epoch};
 bool DomeContextMatches(DomeContext context,bool ending=false)=>context!=null&&DomeWorldMatches()&&ReferenceEquals(Current,context.Run)&&ledger.Epoch==context.Epoch&&ledger.SaveIdentity==context.World&&(ending||!unloading&&Current!=null&&!Rules.Terminal(Current.Phase));
 void RequireDomeContext(DomeContext c,bool ending=false){if(!DomeContextMatches(c,ending))throw new InvalidOperationException("fixture native context changed");}
 string domeIdentity=>ledger?.SaveIdentity;class Settings{public string CratePrefab="crate";public class LayoutData{public object InsideBox;}public LayoutData Layout=new();}Settings settings=new();bool Within(int p)=>false;int Pos(object p)=>0;int Spawns;bool MakeZone()=>true;void RefreshMarkers(){}void PrintToChat(string s){}BaseEntity Spawn(string prefab,int position,Kind kind,bool card){Spawns++;throw new Exception("unexpected test spawn");}
 FakeTimer timer=new();Plugin OilRigCards=new();Action ZoneCallback,HideCallback;void QueueDome(Action a){}void IndexContainers(BaseEntity e){Indexes++;}void ForgetContainers(BaseEntity e){}void PrintError(string message){Errors++;Error=message;}void Puts(string text){}void Say(string text){Notices++;}string PlayerEndMessage(string text)=>text;void StopScientistDeployment(){}void HideUi(BasePlayer p){Hides++;HideCallback?.Invoke();}void RemoveZone(){Zones++;ZoneCallback?.Invoke();}
 static string CurrentSaveIdentity()=>NativeWorld.Identity;
 static bool IsBox(Kind kind)=>kind==Kind.InsideBox||kind==Kind.TopBox||kind==Kind.HeliBox;
 MEMBERS
 static int checks;
 static void Check(bool yes,string why){if(!yes)throw new Exception(why);checks++;}
 static DomeEvent Boot(){var p=new DomeEvent();p.Init();return p;}
 static DomeEvent Fresh(string root,string name){NativeWorld.Identity="fixture-wipe";BaseNetworkable.serverEntities=new();Interface.Oxide.DataDirectory=Path.Combine(root,name);Directory.CreateDirectory(Interface.Oxide.DataDirectory);var p=Boot();p.ledger.SaveIdentity=NativeWorld.Identity;p.ledger.Current=new Session{Id="scene",Phase=Phase.Looting,LootUntil=999,Members=new(){123,456}};p.CheckpointDome(true);return p;}
 Claim C(ulong id,Kind kind=Kind.Npc,string ev="scene")=>new(){Id=id,Token=7,EventId=ev,Prefab="crate",Kind=kind,Members=new(){123,456}};
 BaseEntity Add(ulong id,Kind kind=Kind.Npc,string ev="scene",BaseEntity entity=null){entity??=kind==Kind.InsideBox||kind==Kind.TopBox?new LootContainer():new BaseEntity();entity.net.ID.Value=id;entity.OwnerID=7;BaseNetworkable.serverEntities.All[id]=entity;entity.Killed=OnEntityKill;var c=C(id,kind,ev);Attach(entity,c);return entity;}
 void Frame()=>timer.Frame();
 void Drain(){int frames=0;while(timer.Tasks.Count>0){if(++frames>200000)throw new Exception("fixture queue did not drain");timer.Frame();}}
 static void FaultOnNext(DomeEvent p,string journal){using(var held=new FileStream(journal,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))p.Frame();}
 public static void Main(string[]args){string root=args[0];
 var p=Fresh(root,"large");for(ulong id=10000;id<110000;id++){p.TrackDomeClaim(p.C(id,Kind.Corpse,"history"));p.TrackDomeClaim(p.C(id+200000,Kind.Debris,"scene"));}p.CheckpointDome(true);var baseline=File.ReadAllBytes(p.DomePath);
 for(ulong id=1;id<=96;id++)p.Add(id,id%4==0?Kind.InsideBox:Kind.Npc);p.Save();BaseEntity.Kills.Clear();long seq=p.domeJournal.Sequence;int start=Time.frameCount;p.Finish(true,"done");
 Check(p.Current.Phase==Phase.Ended&&p.Current.CleanupPending&&p.cleaning&&p.timer.Tasks.Count==1&&BaseEntity.Kills.Count==0,"Finish durably closes the event and schedules one callback without native cleanup");
 Check(!Rules.MayOpenNext(true,99999,0,p.Current),"terminal pending cleanup cannot open another event");p.Finish(false,"duplicate");p.ResumeDomeCleanup();Check(p.timer.Tasks.Count==1&&p.Notices==1,"duplicate Finish/resume keeps one plan and one notice");
 while(p.timer.Tasks.Count>0){var before=p.cleanupSteps;Time.frameCount++;bool blocked=RewardFrameBudget.TryTake(Time.frameCount);int n=p.timer.Tasks.Count;for(int i=0;i<n;i++)p.timer.Tasks.Dequeue()();Check(blocked&&p.cleanupSteps==before,"another plugin's shared frame slot blocks this callback");p.Frame();}
 Check(!p.Current.CleanupPending&&!p.cleaning&&p.domeCleanup==null&&BaseEntity.Kills.Values.Sum()==96&&BaseEntity.Kills.Values.Max()==1,"96 unparented native items finish with at most one Kill per shared frame");
 Check(p.ledger.Entities.Values.Count(c=>c.Kind==Kind.Corpse||c.Kind==Kind.Debris)==200000&&p.DomeCleanupCount("scene")==0&&p.ledger.Entities.Values.All(c=>c.Kind==Kind.Corpse||c.Kind==Kind.Debris),"200000 retained loot records stay intact while all 96 completed cleanup receipts retire");
 Check(File.ReadAllBytes(p.DomePath).SequenceEqual(baseline)&&p.domeJournal.Sequence>seq&&p.Zones==1&&p.Hides==2,"normal cleanup uses incremental real journal writes, preserves cold snapshot, erases zone once and hides both members");
 var cold=Boot();Check(!cold.Current.CleanupPending&&cold.Current.Phase==Phase.Ended&&cold.ledger.Entities.Count==200000,"cold replay preserves completed cleanup and all retained protection");
 Console.WriteLine("MEASURE frames="+(Time.frameCount-start)+" steps="+p.cleanupSteps+" kills="+BaseEntity.Kills.Values.Sum()+" maxKillsPerFrame="+BaseEntity.Kills.Values.Max()+" journalBytes="+p.domeJournal.Bytes+" maxSliceMs="+p.maximumCleanupMs);
 p=Fresh(root,"cold-resume");var a=p.Add(1);var b=p.Add(2,Kind.InsideBox);p.Finish(false,"cancel");for(int i=0;i<4;i++)p.Frame();Check(p.Current.CleanupPending&&a.IsDestroyed&&!b.IsDestroyed,"partially finished plan retains durable pending intent");var old=p;var late=p.timer.Tasks.Peek();cold=Boot();cold.RestoreClaims();cold.CheckpointDome(true);foreach(var e in BaseNetworkable.serverEntities.All.Values)e.Killed=cold.OnEntityKill;cold.ResumeDomeCleanup();late();Check(!b.IsDestroyed&&old.cleanupSteps==4,"replaced plugin host makes the old scheduled callback inert");cold.Drain();Check(b.IsDestroyed&&!cold.Current.CleanupPending&&!Boot().Current.CleanupPending,"cold restore resumes the exact remaining native object and commits completion");
 p=Fresh(root,"history-child");a=p.Add(1);var corpse=p.Add(2,Kind.Corpse,"past");var debris=p.Add(3,Kind.Debris,"past");var leaf=new BaseEntity();leaf.net.ID.Value=4;leaf.SetParent(a,true);corpse.SetParent(leaf,true);debris.SetParent(a,true);p.Finish(false,"cancel");p.Drain();Check(a.IsDestroyed&&leaf.IsDestroyed&&!corpse.IsDestroyed&&!debris.IsDestroyed&&corpse.Parent==null&&debris.Parent==null,"native recursive parent Kill preserves exact historical corpse and debris by detaching them first");Check(p.ledger.Entities[2].Members.SequenceEqual(new ulong[]{123,456})&&p.ledger.Entities[3].EventId=="past"&&!p.Current.CleanupPending,"retained loot keeps membership and original event after parent deletion");
 p=Fresh(root,"registered-child");a=p.Add(1);b=p.Add(2);b.SetParent(a,true);corpse=p.Add(3,Kind.Corpse,"past");corpse.SetParent(b,true);BaseEntity.Kills.Clear();p.Finish(false,"cancel");p.Drain();Check(a.IsDestroyed&&b.IsDestroyed&&!corpse.IsDestroyed&&corpse.Parent==null&&BaseEntity.Kills.Values.Sum()==2&&BaseEntity.Kills.Values.Max()==1,"registered child is deleted in a separate shared frame before parent, preserving its old corpse child");
 p=Fresh(root,"registered-cycle");a=p.Add(1);b=p.Add(2);a.SetParent(b,true);b.SetParent(a,true);p.Finish(false,"cancel");p.Drain();Check(!a.IsDestroyed&&!b.IsDestroyed&&p.domeCleanup.Failed&&p.cleanupSteps<400,"registered parent cycle pauses within a bounded number of descending steps");
 p=Fresh(root,"raw-tree-limit");a=p.Add(1);var tail=a;for(int i=0;i<129;i++){var child=new BaseEntity();child.SetParent(tail,true);tail=child;}p.Finish(false,"cancel");p.Drain();Check(!a.IsDestroyed&&p.domeCleanup.Failed&&p.domeCleanup.Tree.Count==128&&p.Current.CleanupPending,"deep native tree discovery freezes no more than 128 objects before pausing");
 p=Fresh(root,"late-child-registration");a=p.Add(1);b=new BaseEntity{OwnerID=7};b.net.ID.Value=2;b.SetParent(a,true);p.Finish(false,"cancel");while(p.domeCleanup.TreeIndex<p.domeCleanup.Tree.Count||p.domeCleanup.Tree.Count==0)p.Frame();BaseNetworkable.serverEntities.All[2]=b;b.Killed=p.OnEntityKill;p.Attach(b,p.C(2));BaseEntity.Kills.Clear();p.Drain();Check(a.IsDestroyed&&b.IsDestroyed&&BaseEntity.Kills.Values.Sum()==2&&BaseEntity.Kills.Values.Max()==1,"late registration of the same child is reclassified before parent Kill and receives its own frame");
 p=Fresh(root,"late-foreign-registration");a=p.Add(1);b=new BaseEntity{OwnerID=7};b.net.ID.Value=2;b.SetParent(a,true);p.Finish(false,"cancel");while(p.domeCleanup.TreeIndex<p.domeCleanup.Tree.Count||p.domeCleanup.Tree.Count==0)p.Frame();BaseNetworkable.serverEntities.All[2]=b;b.Killed=p.OnEntityKill;p.Attach(b,p.C(2,Kind.Npc,"different-event"));p.Drain();Check(!a.IsDestroyed&&!b.IsDestroyed&&p.domeCleanup.Failed,"same native child newly registered to another event pauses before parent recursion");
 foreach(string change in new[]{"token","prefab","id"}){p=Fresh(root,"raw-child-identity-"+change);a=p.Add(1);b=new BaseEntity{OwnerID=7};b.net.ID.Value=2;b.SetParent(a,true);p.Finish(false,"cancel");while(p.domeCleanup.TreeIndex<p.domeCleanup.Tree.Count||p.domeCleanup.Tree.Count==0)p.Frame();if(change=="token")b.OwnerID=99;if(change=="prefab")b.PrefabName="replacement";if(change=="id")b.net.ID.Value=999;p.Drain();Check(!a.IsDestroyed&&!b.IsDestroyed&&p.domeCleanup.Failed,"raw child "+change+" identity change cannot be accepted by recapturing it as a fresh subtree");}
 foreach(var unknown in new BaseEntity[]{new BaseEntity{OwnerID=76561198000000000},new LootableCorpse(),new DroppedItemContainer(),new DroppedItem(),new BaseCombatEntity(),new HelicopterDebris()}){p=Fresh(root,"foreign-raw-"+checks);a=p.Add(1);var bridge=new BaseEntity();bridge.SetParent(a,true);unknown.SetParent(bridge,true);p.Finish(false,"cancel");p.Drain();Check(!a.IsDestroyed&&!bridge.IsDestroyed&&!unknown.IsDestroyed&&p.domeCleanup.Failed,"nested unregistered "+unknown.GetType().Name+"/foreign-owned child is preserved before recursive parent cleanup");}
 p=Fresh(root,"native-held-attachment");a=p.Add(1);var heldWeapon=new HeldEntity();heldWeapon.SetParent(a,true);p.Finish(false,"cancel");p.Drain();Check(a.IsDestroyed&&heldWeapon.IsDestroyed&&!p.Current.CleanupPending,"bounded unowned native held attachment remains part of the original NPC cleanup unit");
 p=Fresh(root,"late-after-completion");a=p.Add(1);p.Finish(false,"cancel");p.Drain();Check(!p.Current.CleanupPending&&p.domeCleanup==null,"first cleanup has durably completed before late native source");b=p.Add(2,Kind.Fire);Check(p.DomeCleanupCount("scene")==1&&!p.Current.CleanupPending&&p.ResumeTerminalDomeCleanup(),"ordinary Tick/Open gate detects a late current-event source in O(1) and durably reopens cleanup");Check(Boot().Current.CleanupPending,"late native source resumes only after pending intent reaches the real journal");instance=p;p.Drain();Check(b.IsDestroyed&&!p.Current.CleanupPending&&p.DomeCleanupCount("scene")==0,"late source after the last old cleanup slot is removed without leaving the terminal index stranded");
 p=Fresh(root,"open-ui-late-source");a=p.Add(1);p.Finish(false,"cancel");p.Drain();var original=p.Current;bool once=false;p.HideCallback=()=>{if(!once){once=true;p.Add(2,Kind.Fire);}};p.Open();Check(ReferenceEquals(p.Current,original)&&p.Current.CleanupPending&&p.Spawns==0&&p.DomeCleanupCount("scene")==1,"actual Open rechecks terminal cleanup after native UI callbacks before replacing Current or scanning old history");p.HideCallback=null;p.Drain();Check(!p.Current.CleanupPending&&p.DomeCleanupCount("scene")==0,"late source from Open UI callback finishes through the same durable cleanup plan");
 p=Fresh(root,"real-player");a=p.Add(1);var player=new BasePlayer{IsNpc=false};player.SetParent(a,true);p.Finish(false,"cancel");p.Drain();Check(!a.IsDestroyed&&!player.IsDestroyed&&p.Current.CleanupPending&&p.domeCleanup.Failed&&p.cleanupStatus.Contains("player"),"a real player in the subtree pauses cleanup without deleting either object");
 p=Fresh(root,"oversize");a=p.Add(1);for(int i=0;i<129;i++)new BaseEntity().SetParent(a,true);p.Finish(false,"cancel");p.Drain();Check(!a.IsDestroyed&&p.domeCleanup.Failed&&p.cleanupSteps<=4&&p.Current.CleanupPending,"oversized native child list is rejected before materializing or killing the tree");
 p=Fresh(root,"late-player");a=p.Add(1);var ordinary=new BaseEntity();ordinary.SetParent(a,true);p.Finish(false,"cancel");while(p.domeCleanup.TreeIndex<p.domeCleanup.Tree.Count||p.domeCleanup.Tree.Count==0)p.Frame();ordinary.SetParent(null,true);player=new BasePlayer();player.SetParent(a,true);p.Drain();Check(!a.IsDestroyed&&!player.IsDestroyed&&p.domeCleanup.Failed,"same-count child replacement after preparation cannot hide a late real player");
 p=Fresh(root,"late-retained");a=p.Add(1);ordinary=new BaseEntity();ordinary.SetParent(a,true);p.Finish(false,"cancel");while(p.domeCleanup.TreeIndex<p.domeCleanup.Tree.Count||p.domeCleanup.Tree.Count==0)p.Frame();ordinary.SetParent(null,true);corpse=p.Add(2,Kind.Corpse,"past");corpse.SetParent(a,true);p.Drain();Check(a.IsDestroyed&&!corpse.IsDestroyed&&corpse.Parent==null&&!p.Current.CleanupPending,"same-count late retained corpse is discovered and preserved on a bounded restart");
 p=Fresh(root,"same-id");a=p.Add(1,Kind.InsideBox);p.OilRigCards.Callback=()=>p.ledger.Current=new Session{Id="scene",Phase=Phase.Waiting};p.Finish(false,"cancel");p.Drain();Check(!a.IsDestroyed&&p.Zones==0&&p.Current.Phase==Phase.Waiting,"cross-plugin Release callback cannot clean or erase a same-ID replacement scene");
 p=Fresh(root,"wrong-world");a=p.Add(1);p.Finish(false,"cancel");var committed=File.ReadAllBytes(Path.ChangeExtension(p.DomePath,".journal"));NativeWorld.Identity="new-world";p.Drain();Check(!a.IsDestroyed&&p.Zones==0&&File.ReadAllBytes(Path.ChangeExtension(p.DomePath,".journal")).SequenceEqual(committed),"wrong-world continuation cannot delete entities, remove zones or append new state");
 p=Fresh(root,"kill-reentry");a=p.Add(1);b=p.Add(2);a.KillCallback=()=>p.ledger.Current=new Session{Id="scene",Phase=Phase.Waiting};p.Finish(false,"cancel");p.Drain();Check(a.IsDestroyed&&!b.IsDestroyed&&p.Current.Phase==Phase.Waiting&&p.Zones==0,"native Kill reentry stops before the next item or replacement zone");
 p=Fresh(root,"token-replaced");a=p.Add(1);p.Finish(false,"cancel");p.Frame();a.OwnerID=99;p.Drain();Check(!a.IsDestroyed&&p.domeCleanup.Failed,"same reference with replaced owner token is never deleted");
 p=Fresh(root,"claim-replaced");a=p.Add(1);p.Finish(false,"cancel");p.Frame();var replaced=p.C(1);replaced.Token=99;p.TrackDomeClaim(replaced);p.Drain();Check(!a.IsDestroyed&&p.domeCleanup.Failed&&p.ledger.Entities[1].Token==99,"late receipt replacement is retained and stops the old plan");
 p=Fresh(root,"external-kill");a=p.Add(1,Kind.Marker);p.Finish(false,"cancel");p.Frame();a.Kill();p.Drain();Check(!p.Current.CleanupPending&&a.IsDestroyed,"natural native removal during preparation does not strand the pending plan");
 p=Fresh(root,"finish-lock");a=p.Add(1);string journal=Path.ChangeExtension(p.DomePath,".journal");using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))p.Finish(false,"cancel");Check(!p.storageHealthy&&!a.IsDestroyed&&p.timer.Tasks.Count==0&&Boot().Current.Phase==Phase.Looting,"initial durable intent failure never starts deleting live rewards");
 p=Fresh(root,"item-lock");a=p.Add(1);b=p.Add(2);p.Finish(false,"cancel");p.Frame();p.Frame();p.Frame();journal=Path.ChangeExtension(p.DomePath,".journal");FaultOnNext(p,journal);Check(a.IsDestroyed&&!b.IsDestroyed&&!p.storageHealthy&&p.Current.CleanupPending&&p.domeCleanup.Failed,"real journal write failure after a native Kill stops before the next item and retains pending intent");
 cold=Boot();cold.RestoreClaims();cold.CheckpointDome(true);foreach(var e in BaseNetworkable.serverEntities.All.Values)e.Killed=cold.OnEntityKill;cold.ResumeDomeCleanup();cold.Drain();Check(!cold.Current.CleanupPending&&b.IsDestroyed&&!Boot().Current.CleanupPending,"cold recovery after failed item append reconciles absent entity and completes remaining cleanup");
 p=Fresh(root,"completion-lock");p.Finish(false,"cancel");p.Frame();p.Frame();p.Frame();journal=Path.ChangeExtension(p.DomePath,".journal");FaultOnNext(p,journal);Check(p.Current.CleanupPending&&p.domeCleanup.Failed&&!p.storageHealthy&&Boot().Current.CleanupPending,"completion append failure preserves durable pending rather than reopening the event");
 p=Fresh(root,"queue-limit");for(ulong id=1;id<=2049;id++)p.TrackDomeClaim(p.C(id));p.Save();p.Finish(false,"cancel");p.Drain();Check(p.Current.CleanupPending&&p.domeCleanup.Failed&&p.cleanupSteps==1,"over 2048 live obligations pause at the bounded index count without deleting or building a full work list");
 p=Fresh(root,"maintenance");a=p.Add(1);b=p.Add(2);p.Finish(false,"cancel");p.unloading=true;p.DrainDomeCleanup();var steps=p.cleanupSteps;p.Drain();Check(a.IsDestroyed&&b.IsDestroyed&&!p.Current.CleanupPending&&p.cleanupSteps==steps,"maintenance drains synchronously once and stale scheduled callback cannot repeat it");
 p=Fresh(root,"killed-but-live");a=p.Add(1);p.Current.Phase=Phase.Cancelled;p.Current.CleanupPending=true;p.ledger.Entities[1].Killed=true;p.MarkClaim(p.ledger.Entities[1]);p.Save();cold=Boot();cold.RestoreClaims();cold.CheckpointDome(true);a.Killed=cold.OnEntityKill;cold.ResumeDomeCleanup();cold.Drain();Check(a.IsDestroyed&&!cold.Current.CleanupPending,"cold pending cleanup reindexes a live exact object whose prior Kill did not complete");
 p=Fresh(root,"old-terminal-live");a=p.Add(1);p.Current.Phase=Phase.Ended;p.Current.CleanupPending=false;p.ledger.Entities[1].Killed=true;p.MarkClaim(p.ledger.Entities[1]);p.Save();cold=Boot();cold.RestoreClaims();cold.CheckpointDome(true);a.Killed=cold.OnEntityKill;cold.ResumeDomeCleanup();Check(cold.Current.CleanupPending&&Boot().Current.CleanupPending,"strong-bound old terminal state with an exact surviving native object gets a durable cleanup intent");instance=cold;cold.Drain();Check(a.IsDestroyed&&!cold.Current.CleanupPending,"prior-version interrupted terminal cleanup cannot leak a surviving owned entity");
 Console.WriteLine("PASS: "+checks+" production Dome cleanup/shared-slot/native-parent/real-file/cold-recovery checks; native operations are doubles");}
}
'''

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/DomeEvent.cs').read_text()
    pieces = [source.split('// BEGIN DOME PURE RULES')[1].split('\n', 1)[1].split('// END DOME PURE RULES')[0]]
    pieces += [helper.member(source, 'private sealed class ' + n) for n in ('Claim', 'Ledger', 'SessionState')]
    pieces.append('private enum Kind' + source.split('private enum Kind', 1)[1].split('\n', 1)[0])
    for name in ('Init', 'DomeMetadata', 'Save', 'MarkClaim', 'RemoveClaim', 'FiniteTime', 'ValidateSessionState', 'ValidateClaim', 'ValidateDomeLedger', 'OpenDomeJournal', 'WriteDomeSnapshot', 'CheckpointDome', 'Attach', 'Find', 'Entity', 'OnEntityKill', 'RestoreOneDomeClaim','RestoreClaims', 'Open'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(helper.member(source, source[match.start():source.index('(', match.start()) + 1].strip()))
    for start,end in (('// BEGIN DOME EVENT INDEXES','// END DOME EVENT INDEXES'),('// BEGIN DOME CLEANUP WORK','// END DOME CLEANUP WORK')):
        pieces.append(source.split(start)[1].split('\n', 1)[1].split(end)[0])
    pieces.append(source.split('// BEGIN DOME SOURCE DEADLINES')[1].split('// END DOME SOURCE DEADLINES')[0])
    pieces += [(ROOT / 'src/shared/RecordJournal.cs').read_text(), (ROOT / 'src/shared/RewardFrameBudget.cs').read_text()]
    with tempfile.TemporaryDirectory(prefix='dome-cleanup-') as folder:
        w=Path(folder)
        (w/'Program.cs').write_text(CODE.replace(' MEMBERS','\n'.join(pieces)))
        (w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (w/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet','--',str(w/'data')],check=True)

if __name__ == '__main__': main()
