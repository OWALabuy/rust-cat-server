#!/usr/bin/env python3
"""Run production cleanup scheduling, native callback doubles and real combat journal IO."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('combat', Path(__file__).with_name('test-mobile-event-combat.py'))
combat = importlib.util.module_from_spec(spec)
spec.loader.exec_module(combat)

EXTRA = r'''
 const string Name="MobileEventCombat",TankPrefab="tank",HeliPrefab="heli",PatchId="test";
 class PatchLayer{public bool Removed;public void UnpatchAll(string id){Removed=true;}}PatchLayer harmony=new();
 RecordJournal combatJournal;static int fixture;int nativeKills;
 static Program Fresh(string root){var p=new Program();Interface.Oxide.DataDirectory=System.IO.Path.Combine(root,"case-"+(fixture++));System.IO.Directory.CreateDirectory(Interface.Oxide.DataDirectory);p.ledger.SaveIdentity=MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId);p.OpenCombatJournal();return p;}
 Record Own(BaseEntity entity,string kind="tank",string id="e",double expires=0){var r=NewRecord(entity,id,kind);r.Expires=expires;world[entity.net.ID.Value]=entity;Attach(entity,r);entity.KillAction=()=>{nativeKills++;OnEntityKill(entity);};return r;}
 static Ledger Replay(Program p){var reader=new Program();reader.ledger=JsonConvert.DeserializeObject<Ledger>(System.IO.File.ReadAllText(p.CombatPath));reader.OpenCombatJournal();return reader.ledger;}
 void Drain(){int guard=10000;while(timer.Jobs.Count>0||nextWork.Count>0){if(--guard<=0)throw new Exception("unbounded callbacks");if(nextWork.Count>0){var jobs=nextWork.ToArray();nextWork.Clear();foreach(var job in jobs)job();}else timer.Step();}}
 static void Main(string[] args){string root=args[0];
  var p=Fresh(root);var boss=new BradleyAPC();var r=p.Own(boss);p.Get("e").Bosses.Add(r.Id);var fire=new FireBall();p.Own(fire,"fire");
  Check(p.CleanupApiVersion()==1&&p.QueueEventCleanup("e",true)&&p.QueueEventCleanup("e",true)&&p.EventCleanupStatus("e")==1,"versioned cleanup admission and duplicate requests coalesce");
  Check(!p.Get("e").Combat&&p.Get("e").Closing&&p.nativeKills==0&&!p.Fighter(p.Get("e"),new BasePlayer{userID=1}),"admission immediately revokes combat before native cleanup starts");
  Check(!p.UpdateEvent("e",new Vector3(),true,new ulong[]{1})&&!p.RegisterNpc("e",new ScientistNPC())&&!p.RegisterEvent("e",new Plugin(),"T1",new Vector3()),"closing IDs reject reactivation, NPC registration and reuse");
  Check(!p.LiveEmitter(r)&&p.Damage(new BasePlayer{userID=1},new HitInfo{Initiator=fire}) is false,"existing fire becomes harmless immediately");
  var ai=new PatrolHelicopterAI{helicopterBase=new PatrolHelicopter()};var heliRecord=p.Own(ai.helicopterBase,"heli");
  bool rocketAllowed=RocketPrefix(ai,out var rocketState),fireAllowed=FirePrefix(fire,out var fireState);Check(!rocketAllowed&&!fireAllowed,"native rocket and fire spread prefixes reject closing sources");RocketFinalizer(rocketState);FireFinalizer(fireState);
  int oldKills=p.nativeKills;int generation=p.cleanupGeneration;Time.frameCount++;p.EventCleanupSlice(generation);p.EventCleanupSlice(generation);
  Check(p.nativeKills-oldKills==1,"duplicate callbacks in one frame cannot take a second shared slot");p.Drain();
  Check(p.EventCleanupStatus("e")==0&&p.nativeKills==3&&p.ledger.Entities.Count==0&&Replay(p).Entities.Count==0,"one-slot native removals durably replay to an empty event");

  p=Fresh(root);var box=new LootContainer();r=p.Own(box,"box",expires:2200);var debris=new HelicopterDebris();p.Own(debris,"debris",expires:999);p.QueueEventCleanup("e",false);p.Drain();
  Check(!box.IsDestroyed&&debris.IsDestroyed&&p.EventCleanupStatus("e")==0&&Replay(p).Entities[r.Id].Members.SequenceEqual(new ulong[]{1}),"ordinary end keeps unexpired exact reward and fixed members");
  p.QueueEventCleanup("e",true);p.Drain();Check(box.IsDestroyed&&p.EventCleanupStatus("e")==0&&Replay(p).Entities.Count==0,"later maintenance removes previously preserved rewards");

  p=Fresh(root);for(int i=0;i<100;i++)p.Own(new LootContainer(),"box",expires:2200);p.events["other"]=new Event{Id="other",Owner=new Plugin(),Combat=true};var second=new BradleyAPC();p.Own(second,id:"other");p.QueueEventCleanup("e",false);p.QueueEventCleanup("other",true);p.timer.Step();p.timer.Step();
  Check(second.IsDestroyed&&p.EventCleanupStatus("e")==1,"retained rewards rotate fairly instead of starving a second event");p.QueueEventCleanup("e",true);p.Drain();Check(p.ledger.Entities.Count==0,"maintenance upgrade revisits reward prefixes skipped before the upgrade");

  foreach(string defect in new[]{"record-token","record-id","record-prefab","record-kind","record-event","entity-token","entity-prefab","registry-same-proof","registry-other-proof","missing-live"}){
   p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);ulong original=r.Id;p.QueueEventCleanup("e",true);
   if(defect=="record-token")r.Token++;else if(defect=="record-id")r.Id++;else if(defect=="record-prefab")r.Prefab="changed";else if(defect=="record-kind")r.Kind="heli";else if(defect=="record-event")r.EventId="other";else if(defect=="entity-token")boss.OwnerID++;else if(defect=="entity-prefab")boss.PrefabName="changed";else if(defect=="missing-live")p.world.Remove(original);else p.world[original]=new BaseEntity{OwnerID=defect=="registry-same-proof"?r.Token:r.Token+1,PrefabName=r.Prefab};
   p.Drain();Check(p.EventCleanupStatus("e")==-1&&!boss.IsDestroyed&&p.ledger.Entities.ContainsKey(original)&&Replay(p).Entities.ContainsKey(original),"frozen proof retains ownership on "+defect);
  }
  p=Fresh(root);var refusing=new RefusingEntity();r=p.Own(refusing);p.QueueEventCleanup("e",true);p.Drain();Check(p.EventCleanupStatus("e")==-1&&p.ledger.Entities.ContainsKey(r.Id)&&Replay(p).Entities.ContainsKey(r.Id),"native Kill returning without destruction cannot retire proof or report completion");

  p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);var later=new BradleyAPC();Record late=null;boss.KillAction=()=>{p.nativeKills++;p.OnEntityKill(boss);late=p.Own(later);};p.QueueEventCleanup("e",true);p.Drain();
  Check(later.IsDestroyed&&p.nativeKills==2&&p.EventCleanupStatus("e")==0&&!Replay(p).Entities.ContainsKey(late.Id),"native kill reentry enrolls new records in the same bounded plan");
  p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);var replacement=new BradleyAPC();replacement.net.ID.Value=r.Id;Record replaced=null;
  boss.KillAction=()=>{p.nativeKills++;p.OnEntityKill(boss);replaced=p.Own(replacement);};p.QueueEventCleanup("e",true);p.Drain();
  Check(replacement.IsDestroyed&&p.nativeKills==2&&p.ledger.Entities.Count==0&&Replay(p).Entities.Count==0,"same net ID replacement is processed through its new exact record rather than an old tombstone");

  p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);var oldEvent=p.Get("e");var newNpc=new ScientistNPC();boss.KillAction=()=>{p.nativeKills++;p.OnEntityKill(boss);p.EndEvent("e",true);p.RegisterEvent("e",new Plugin(),"T1",new Vector3());p.RegisterNpc("e",newNpc);};p.QueueEventCleanup("e",true);p.Drain();
  Check(p.Get("e")!=null&&!ReferenceEquals(p.Get("e"),oldEvent)&&p.npcs.ContainsKey(newNpc)&&p.EventCleanupStatus("e")==0,"reentrant synchronous takeover and same ID registration survive the old async callback");
  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);var oldNpc=new ScientistNPC();p.RegisterNpc("e",oldNpc);newNpc=new ScientistNPC();boss.KillAction=()=>{p.OnEntityKill(boss);p.EndEvent("e",true);p.RegisterEvent("e",new Plugin(),"T1",new Vector3());p.RegisterNpc("e",newNpc);};p.EndEvent("e",true);
  Check(p.npcs.ContainsKey(newNpc)&&!p.npcs.ContainsKey(oldNpc)&&p.Get("e")!=null,"outer synchronous EndEvent cannot forget the replacement event's new NPC sources");
  var lateBoss=new BradleyAPC();p.Own(lateBoss);p.EndEvent("e",true);Check(lateBoss.IsDestroyed&&Replay(p).Entities.Count==0,"a second synchronous EndEvent absorbs late ownership registration");
  p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);p.EndEvent("e",true);p.RegisterEvent("e",new Plugin(),"T2",new Vector3());var settledOld=r;var replacementEvent=p.Get("e");replacementEvent.Combat=true;replacementEvent.Members.Add(1);DeathFinalizer(new DeathState{Current=settledOld},new Exception("late native death"));p.FinalizeDeath(settledOld);deathScope=settledOld;p.OnEntitySpawned(new LootContainer{net=null});deathScope=null;
  Check(ReferenceEquals(p.Get("e"),replacementEvent)&&!replacementEvent.Failed&&!p.combatStorageFailed&&!p.LiveEmitter(settledOld)&&p.Damage(new BasePlayer{userID=1},new HitInfo{Initiator=boss}) is false,"old native death/failure/spawn scopes cannot settle, fight or fail a replacement same ID event");

  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);for(int i=0;i<32;i++)p.Own(new FireBall(),"fire");var failingOwner=p.Get("e").Owner;failingOwner.Action=(name,callbackArgs)=>{if(name=="OnMobileCombatFailure")p.QueueEventCleanup("e",false);};p.Fail("e","native failure");Check(p.nativeKills==0&&p.Get("e").Closing&&p.cleanupPlans.Count==1,"normal failure reuses the owner's shared cleanup request without synchronous EndEvent takeover");p.Drain();Check(p.nativeKills==33&&p.EventCleanupStatus("e")==0,"failed encounter still drains every exact entity through bounded native cleanup");
  p=Fresh(root);var firstFlame=new FireBall();p.Own(firstFlame,"fire");new BaseEntity().SetParent(firstFlame);var secondFlame=new FireBall();var secondProof=p.Own(secondFlame,"fire");p.ClearFire("e");p.timer.Step();firstFlame.Kill();p.Drain();Check(secondFlame.IsDestroyed&&!p.ledger.Entities.ContainsKey(secondProof.Id)&&p.healthy,"external removal of an in-progress fire root cannot transfer its stale capture to the next bucket record");
  p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);for(int child=0;child<129;child++)new BaseEntity().SetParent(boss);BaseEntity.TreeSnapshots=0;p.QueueEventCleanup("e",true);p.Drain();Check(!boss.IsDestroyed&&p.EventCleanupStatus("e")==-1&&BaseEntity.TreeSnapshots==0&&Replay(p).Entities.ContainsKey(r.Id),"oversized native subtree fails closed through direct child indexing without whole-subtree snapshots");
  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);var passengers=new List<BasePlayer>();BaseEntity parent=boss;for(int i=0;i<20;i++){var child=new BaseEntity();child.SetParent(parent);parent=child;}var passenger=new BasePlayer{userID=10,Mounted=true};passenger.SetParent(parent);passengers.Add(passenger);BaseEntity.TreeSnapshots=0;p.QueueEventCleanup("e",true);p.Drain();Check(BaseEntity.TreeSnapshots==0,"normal deep rider cleanup prepares one child at a time without GetComponentsInChildren");
  Check(boss.IsDestroyed&&!passenger.IsDestroyed&&passenger.Parent==null&&passenger.transform.position.x==0&&passenger.Dismounts==1,"per-kill detachment dismounts before teleport and protects real players beneath twenty unregistered parents");
  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);passenger=new BasePlayer{userID=11,Mounted=true,RefuseDismount=true};passenger.SetParent(boss);p.QueueEventCleanup("e",true);p.Drain();Check(!boss.IsDestroyed&&p.EventCleanupStatus("e")==-1&&p.ledger.Entities.Count==1,"failed forced dismount preserves parent and ownership instead of recursively killing a rider");
  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);box=new LootContainer();r=p.Own(box,"box",expires:2200);box.SetParent(boss);boss.KillAction=()=>{p.nativeKills++;if(box.Parent==boss)box.Kill();p.OnEntityKill(boss);};p.QueueEventCleanup("e",false);p.Drain();Check(boss.IsDestroyed&&!box.IsDestroyed&&box.Parent==null&&Replay(p).Entities.ContainsKey(r.Id),"ordinary cleanup detaches an exact retained reward before native parent recursion");
  p=Fresh(root);box=new LootContainer();p.Own(box,"box",expires:2200);passenger=new BasePlayer{userID=12,Mounted=true};passenger.SetParent(box);p.events.Clear();Check(p.DrainCombatMaintenance()&&box.IsDestroyed&&!passenger.IsDestroyed&&passenger.Parent==null,"orphan reward maintenance uses the same native rider protection without an active event");
  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);passenger=new BasePlayer{userID=10};passenger.SetParent(boss);passenger.ParentAction=()=>SaveRestore.WipeId="changed";p.QueueEventCleanup("e",true);p.Drain();
  Check(!boss.IsDestroyed&&p.ledger.Entities.Count==1&&p.EventCleanupStatus("e")==-1,"player teleport reentry changing the world prevents the old native kill");SaveRestore.WipeId="save-a";

  p=Fresh(root);var npclist=new List<ScientistNPC>();for(int i=0;i<24;i++){var npc=new ScientistNPC();p.RegisterNpc("e",npc);npclist.Add(npc);for(int j=0;j<8;j++){var flame=new FireBall();var record=p.Own(flame,"fire");record.SourceId=npc.net.ID.Value;}}p.QueueEventCleanup("e",true);foreach(var npc in npclist){p.OnEntityDeath(npc,null);p.OnEntityKill(npc);}
  Check(p.nativeKills==0&&p.ledger.Entities.Count==192,"Convoy NPC destruction hooks do not synchronously ClearFire during queued cleanup");p.Drain();Check(p.nativeKills==192&&p.EventCleanupStatus("e")==0,"all queued same-source fire still retires one shared native unit at a time");
  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);p.QueueEventCleanup("e",true);for(int i=0;i<32;i++){var lateFire=new FireBall{creatorEntity=boss};p.world[lateFire.net.ID.Value]=lateFire;lateFire.KillAction=()=>{p.nativeKills++;p.OnEntityKill(lateFire);};p.OnEntitySpawned(lateFire);}Check(p.nativeKills==0&&p.nextWork.Count==0&&p.cleanupPlans["e"].Records.Count==33,"closing native fire joins the shared plan without a same-frame NextTick kill bypass");p.Drain();Check(p.nativeKills==33&&p.cleanupSteps==33&&p.EventCleanupStatus("e")==0,"late closing fire still drains exactly once per shared cleanup unit");
  p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);r.Dead=true;p.Save(r);var rejectedFire=new FireBall{creatorEntity=boss};p.world[rejectedFire.net.ID.Value]=rejectedFire;p.OnEntitySpawned(rejectedFire);var oldFire=p.Find(rejectedFire);var newFire=new FireBall();newFire.net.ID.Value=oldFire.Id;var newFireRecord=p.Own(newFire,"fire");p.Drain();Check(!newFire.IsDestroyed&&ReferenceEquals(p.ledger.Entities[newFireRecord.Id],newFireRecord)&&p.healthy,"old rejected-emitter callback cannot kill a same-ID replacement registered before the next tick");

  p=Fresh(root);for(int i=0;i<3;i++)p.Own(new BradleyAPC());p.Save(force:true);string journal=System.IO.Path.ChangeExtension(p.CombatPath,".journal");var evidence=System.IO.File.ReadAllBytes(p.CombatPath);p.QueueEventCleanup("e",true);
  using(var held=new System.IO.FileStream(journal,System.IO.FileMode.Open,System.IO.FileAccess.ReadWrite,System.IO.FileShare.None))p.Drain();
  Check(p.nativeKills==3&&p.EventCleanupStatus("e")==-1&&p.combatStorageFailed&&System.IO.File.ReadAllBytes(p.CombatPath).SequenceEqual(evidence)&&Replay(p).Entities.Count==3,"real journal failure continues physical stop while retaining confirmed ownership evidence");

  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);p.QueueEventCleanup("e",true);SaveRestore.WipeId="save-b";p.Drain();Check(!boss.IsDestroyed&&p.EventCleanupStatus("e")==-1&&p.ledger.Entities.Count==1,"same seed new save stops every queued physical action");SaveRestore.WipeId="save-a";
  p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);p.Save(force:true);var beforeMapSnapshot=System.IO.File.ReadAllBytes(p.CombatPath);string mapJournal=System.IO.Path.ChangeExtension(p.CombatPath,".journal");var beforeMapJournal=System.IO.File.ReadAllBytes(mapJournal);boss.KillAction=()=>{p.OnEntityKill(boss);SaveRestore.WipeId="save-b";};p.QueueEventCleanup("e",true);p.Drain();Check(p.combatStorageFailed&&p.EventCleanupStatus("e")==-1&&System.IO.File.ReadAllBytes(p.CombatPath).SequenceEqual(beforeMapSnapshot)&&System.IO.File.ReadAllBytes(mapJournal).SequenceEqual(beforeMapJournal)&&Replay(p).Entities.ContainsKey(r.Id),"native Kill changing the map after its destruction hook cannot flush buffered old-world tombstones");SaveRestore.WipeId="save-a";
  p=Fresh(root);boss=new BradleyAPC();p.Own(boss);p.QueueEventCleanup("e",true);p.StopEventCleanups();p.Drain();Check(!boss.IsDestroyed&&p.ledger.Entities.Count==1,"unload generation cancels all queued callbacks without touching the entity");
  foreach(string defect in new[]{"proof","native"}){p=Fresh(root);boss=new BradleyAPC();r=p.Own(boss);var good=new BradleyAPC();p.Own(good, id:"orphan");if(defect=="proof")boss.OwnerID++;else boss.KillAction=()=>throw new Exception("native stop failed");p.QueueEventCleanup("e",true);var patch=p.harmony;p.Unload();int kills=p.nativeKills;p.Drain();Check(patch.Removed&&instance==null&&good.IsDestroyed&&p.nativeKills==kills&&(defect!="proof"||Replay(p).Entities.ContainsKey(r.Id)),"actual unload always removes patches, cancels callbacks and cleans other ownership despite "+defect+" failure");}
  p=Fresh(root);for(int i=0;i<8193;i++)p.TrackCombatRecord(new Record{Id=(ulong)(100000+i),Token=1,EventId="e",Kind="fire",Prefab="fire"});Check(!p.QueueEventCleanup("e",true)&&p.EventCleanupStatus("e")==-1&&p.cleanupOrder.Count==0&&p.ledger.Entities.Count==8193,"oversized event preparation fails closed without materializing an unbounded plan");
  p=Fresh(root);for(int i=0;i<1025;i++)p.RegisterNpc("e",new ScientistNPC());Check(!p.QueueEventCleanup("e",true)&&p.EventCleanupStatus("e")==-1&&p.npcs.Count==1025,"oversized NPC metadata retains ownership and refuses unbounded preparation");
  p=Fresh(root);for(int i=0;i<65;i++){string id="plan-"+i;p.events[id]=new Event{Id=id,Owner=new Plugin()};bool admitted=p.QueueEventCleanup(id,true);Check(admitted==(i<64),"bounded admission for plan "+i);}Check(p.cleanupPlans.Count==64&&p.cleanupOrder.Count==64&&p.EventCleanupStatus("plan-64")==-1,"at most sixty-four plans retain queues and excess event stays closed");p.Drain();

  foreach(string kind in new[]{"tank","heli"})foreach(string when in new[]{"create-queue","create-swap","spawn-queue","spawn-swap","spawn-before-swap","spawn-unload","health-queue","health-swap","final-queue","final-swap"}){
   p=Fresh(root);var original=p.Get("e");BaseEntity created=null;
   Action interrupt=()=>{if(when.EndsWith("queue"))p.QueueEventCleanup("e",true);else if(when.EndsWith("unload"))p.Unload();else{p.EndEvent("e",true);p.RegisterEvent("e",new Plugin(),"T2",new Vector3());}};
   GameManager.server.Factory=(prefab,pos,rotation)=>{created=kind=="tank"?new BradleyAPC():new PatrolHelicopter();created.PrefabName=prefab;if(created is PatrolHelicopter h)h.Component=new PatrolHelicopterAI{helicopterBase=h};
    created.SpawnAction=()=>{p.world[created.net.ID.Value]=created;if(when=="spawn-before-swap")interrupt();p.OnEntitySpawned(created);if(when.StartsWith("spawn")&&when!="spawn-before-swap")interrupt();};
    created.KillAction=()=>{p.nativeKills++;p.OnEntityKill(created);};if(when.StartsWith("health"))created.HealthAction=interrupt;
    if(when.StartsWith("final")){if(kind=="tank")created.ParentAction=interrupt;else created.NetworkAction=interrupt;}if(when.StartsWith("create"))interrupt();return created;};
   var spawned=kind=="tank"?p.SpawnTank("e",new Vector3(),new Quaternion(),new BaseEntity()):p.SpawnHeli("e",new Vector3());p.Drain();
   Check(spawned==null&&created.IsDestroyed&&p.nativeKills==1&&(!when.EndsWith("swap")||p.Get("e")!=null&&!ReferenceEquals(p.Get("e"),original)&&!p.Get("e").Failed&&p.Get("e").Bosses.Count==0),"production "+kind+" rejects late "+when+" without poisoning a replacement same ID event");
  }

  p=Fresh(root);for(ulong i=100000;i<200000;i++)p.TrackCombatRecord(new Record{Id=i,Token=1,EventId="history",Kind="box",Prefab="box",Expires=5000});for(int i=0;i<100;i++)p.Own(new BradleyAPC());p.Save(force:true);long initial=p.combatJournal.Sequence;var snapshot=System.IO.File.ReadAllBytes(p.CombatPath);p.QueueEventCleanup("e",true);int frames=0,prior=0;bool one=true;while(p.timer.Jobs.Count>0){p.timer.Step();one&=p.nativeKills-prior<=1;prior=p.nativeKills;frames++;}
  Check(one&&p.nativeKills==100&&p.ledger.Entities.Count==100000&&p.combatJournal.Sequence==initial+100&&p.combatJournal.Bytes<16384&&System.IO.File.ReadAllBytes(p.CombatPath).SequenceEqual(snapshot),"100 cleanup kills share per-frame slots and incremental tombstones beside 100000 unrelated records");
  Console.WriteLine("Cleanup runtime=net8.0/Linux; historical=100000; nativeKills=100; frames="+frames+"; journalBytes="+p.combatJournal.Bytes+"; maximumPrepareMs="+p.cleanupPrepareMs+"; maximumSliceMs="+p.cleanupSliceMs+" (native doubles and actual temporary fsyncs; not a hard frame limit)");
  Console.WriteLine("PASS: "+checks+" production cleanup scheduler/native callback/real journal checks");
 }
 class RefusingEntity:BaseEntity{public override void Kill(){}}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/MobileEventCombat.cs').read_text()
    code = combat.STUBS[:combat.STUBS.index(' public static void Main(){')]
    code = code.replace(' void NextTick(Action a)=>a();', ' Queue<Action> nextWork=new();void NextTick(Action a)=>nextWork.Enqueue(a);')
    code = code.replace('class JsonIgnoreAttribute:Attribute{}', 'using Newtonsoft.Json;using System.IO;\nstatic class Interface{public static class Oxide{public static string DataDirectory;}}\nstatic class SaveRestore{public static DateTime SaveCreatedTime=new DateTime(2026,10,22,0,0,0,DateTimeKind.Utc);public static string WipeId="save-a";}\nstatic class World{public static int Seed=100,Size=4250;}')
    for pattern in (r'^ bool BeginCombatRemovals.*$', r'^ bool Save\(Record.*$', r'^ bool failBatch; bool SaveCombatRecords.*$', r'^ void Attach\(.*$', r'^ Record NewRecord\(.*$', r'^ void Fail\(.*$'):
        code = re.sub(pattern, '', code, flags=re.M)
    code += EXTRA
    names = ['Event', 'NpcSource', 'Record', 'Ledger', 'Rules', 'Escort', 'NewRecord', 'Attach', 'CompleteEvent', 'Fail', 'EndEvent', 'DrainCombatMaintenance', 'ClearFire', 'LiveEmitter', 'Damage', 'OnEntitySpawned', 'Transient', 'Reward', 'Boss', 'FinalizeDeath', 'DeathState', 'DeathPrefix', 'DeathFinalizer', 'UpdateEvent', 'CanComplete', 'HasPendingBossDeath', 'CheckCrashTimeout', 'Container', 'OwnsIndexedContainer', 'ForgetContainers', 'IndexContainers', 'ContainerEntity', 'Source', 'RegisterNpc', 'ForgetNpc', 'OnEntityKill', 'OnEntityDeath', 'RegisterEvent', 'GetOwnedEventIds', 'RocketPrefix', 'RocketFinalizer', 'FirePrefix', 'FireFinalizer', 'CombatPath', 'ValidateCombatRecord', 'ValidateCombatLedger', 'OpenCombatJournal', 'WriteCombatSnapshot', 'Save', 'SaveCombatRecords', 'SpawnTank', 'SpawnHeli', 'SpawnEventCurrent', 'RejectUnspawnedEntity', 'CleanupRejectedSpawn', 'InitializeEscortPosition', 'TickEscort', 'AdvanceEscort', 'RestoreEscort', 'Unload']
    for start, end in [('// BEGIN COMBAT EVENT INDEXES','// END COMBAT EVENT INDEXES'), ('// BEGIN COMBAT EXPIRY WORK','// END COMBAT EXPIRY WORK'), ('// BEGIN COMBAT REMOVAL BATCH','// END COMBAT REMOVAL BATCH'), ('// BEGIN COMBAT CLEANUP WORK','// END COMBAT CLEANUP WORK')]:
        code += source.split(start)[1].split(end)[0].replace('[ConsoleCommand("mobilecombat.perf")]', '')
    code += '\n'.join(combat.member(source, name) for name in names if name != 'CombatPath') + '\n' + re.search(r'^        private string CombatPath.*$', source, re.M).group(0)
    code += combat.member(source, 'CurrentRecordEvent')
    code = code.replace('BaseNetworkable.serverEntities.Find(new NetworkableId(captured.Id)) as BaseEntity', 'world.GetValueOrDefault(captured.Id)')
    code += (ROOT / 'src/shared/RecordJournal.cs').read_text() + (ROOT / 'src/shared/MapIdentity.cs').read_text() + (ROOT / 'src/shared/RewardFrameBudget.cs').read_text() + '\n}'
    with tempfile.TemporaryDirectory(prefix='mobile-cleanup-tests-') as folder:
        work = Path(folder)
        (work / 'Program.cs').write_text(code)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet', '--', str(work / 'data')], check=True)


if __name__ == '__main__':
    main()
