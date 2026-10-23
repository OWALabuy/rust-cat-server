#!/usr/bin/env python3
"""Execute the production OilRigWaves state transitions outside Unity, without loading the server."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/OilRigWaves.cs').read_text()
    rules = source.split('// BEGIN PURE EVENT RULES', 1)[1].split('\n', 1)[1].split('// END PURE EVENT RULES', 1)[0]
    boarding = source.split('// BEGIN PASSENGER BOARDING', 1)[1].split('\n', 1)[1].split('// END PASSENGER BOARDING', 1)[0]
    native_selection = source.split('// BEGIN NATIVE CRATE SELECTION', 1)[1].split('\n', 1)[1].split('// END NATIVE CRATE SELECTION', 1)[0]
    actual_open = source.split('// BEGIN ACTUAL LOOT OPEN', 1)[1].split('\n', 1)[1].split('// END ACTUAL LOOT OPEN', 1)[0]
    loot_rule = '        private object LootRule(' + source.split('        private object LootRule(',1)[1].split('// BEGIN ACTUAL LOOT OPEN',1)[0]
    cleanup = source.split('// BEGIN RETAINED ENEMY CLEANUP', 1)[1].split('\n', 1)[1].split('// END RETAINED ENEMY CLEANUP', 1)[0]
    activation = source.split('// BEGIN ACTIVATION HANDLER', 1)[1].split('\n', 1)[1].split('// END ACTIVATION HANDLER', 1)[0]
    removal = source.split('// BEGIN REWARD REMOVAL', 1)[1].split('\n', 1)[1].split('// END REWARD REMOVAL', 1)[0]
    finish = '        private void Finish(' + source.split('        private void Finish(', 1)[1].split('        private void Cleanup(', 1)[0]
    assert 'FinishLootIfReady(r);' in source.split('private void Tick()', 1)[1].split('private void Settle(', 1)[0]
    assert 'if (IsActive(r)) Display(r);' in source
    # Carbon invokes this hook with BasePlayer, not PlayerLoot.
    assert "private void OnLootEntity(BasePlayer player, BaseEntity entity)" in actual_open
    assert "OnLootEntity(PlayerLoot" not in actual_open
    # Check call-site wiring as well as the production selection helper behavior.
    assert 'FindNativeMain(boxes, monument, mapMonuments, layout.NativeMainPrefab,' in source
    assert 'HasExtraCrate(boxes, main, layout.NativeMainPrefab,' in source
    swipe = source.split('private void Start(', 1)[1].split('// BEGIN NATIVE CRATE SELECTION', 1)[0]
    assert 'CreateCrate(' not in swipe and 'Dispatch(' not in swipe and 'CreateMarker(' not in swipe
    validation = source.split('private void ValidateActivation(', 1)[1].split('private object LootRule', 1)[0]
    assert 'IsOpen(' not in validation and 'NearEntity<Door>' not in validation
    program = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Vector3 = System.Numerics.Vector3;
public class Program {
RULES
sealed class Transform {
 public Vector3 position; public Transform Parent;
 public bool IsChildOf(Transform ancestor) { for(var p=this;p!=null;p=p.Parent) if(ReferenceEquals(p,ancestor)) return true; return false; }
}
sealed class MonumentInfo { public Transform transform=new Transform(); }
sealed class SpawnGroup { public Transform transform=new Transform(); public MonumentInfo Monument; public List<SpawnPointInstance> SpawnInstances=new List<SpawnPointInstance>(); }
sealed class BaseSpawnPoint { public Transform transform=new Transform(); }
sealed class SpawnPointInstance {
 private LootContainer Entity; private SpawnGroup parentSpawnPointUser; private BaseSpawnPoint parentSpawnPoint;
 public SpawnPointInstance(LootContainer entity, SpawnGroup group, BaseSpawnPoint point) {Entity=entity;parentSpawnPointUser=group;parentSpawnPoint=point;}
}
class BaseNetworkable {}
class BaseEntity:BaseNetworkable {public Net net=new Net();public bool IsDestroyed;}
class ItemContainer {public List<int> itemList=new List<int>();}
class LootContainer:BaseEntity {
 public Transform transform=new Transform(); public string PrefabName="locked"; public SpawnPointInstance Link;
 public T GetComponent<T>() where T:class => Link as T;
}
sealed class NetId {public ulong Value=1;}
sealed class Net {public NetId ID=new NetId();}
class StorageContainer:LootContainer {public ItemContainer inventory=new ItemContainer();}
sealed class HackableLockedCrate:StorageContainer {}
NATIVE_SELECTION
static HackableLockedCrate NativeBox(MonumentInfo monument, Vector3 position) {
 var c=new HackableLockedCrate(); c.transform.position=position;
 var group=new SpawnGroup {Monument=monument}; group.transform.Parent=monument.transform;
 var point=new BaseSpawnPoint(); point.transform.Parent=group.transform;
 c.Link=new SpawnPointInstance(c,group,point); group.SpawnInstances.Add(c.Link); return c;
}
static void NativeSelectionTests() {
 var oil=new MonumentInfo(); var otherOil=new MonumentInfo(); var map=new[]{oil,otherOil};
 var main=NativeBox(oil,Vector3.Zero); var stray=new HackableLockedCrate(); stray.transform.position=new Vector3(1.21f,0,0);
 Check(ReferenceEquals(FindNativeMain(new[]{main,stray},oil,map,"locked",Vector3.Zero,1f),main), "native exact main selected despite unrelated extra crate");
 Check(HasExtraCrate(new[]{main,stray},main,"locked",c=>true), "extra same-prefab platform crate rejects startup rather than being deleted");
 Check(!HasExtraCrate(new[]{main,stray},main,"locked",c=>false), "another platform extra does not block this oil rig");
 var native=NativeBox(oil,Vector3.Zero); native.PrefabName="native_oilrig";
 var reward=NativeBox(oil,Vector3.Zero); reward.PrefabName="ordinary_reward";
 Check(ReferenceEquals(FindNativeMain(new[]{reward,native},oil,map,"native_oilrig",Vector3.Zero,1f),native),"distinct native/reward prefabs select native");
 Check(!HasExtraCrate(new[]{reward,native},native,"native_oilrig",c=>true),"ordinary reward prefab is not native reinforcement conflict");
 var extraNative=new HackableLockedCrate {PrefabName="native_oilrig"};
 Check(HasExtraCrate(new[]{reward,native,extraNative},native,"native_oilrig",c=>true),"extra native still conflicts when reward prefab differs");
 var nearStray=new HackableLockedCrate();
 Check(ReferenceEquals(FindNativeMain(new[]{nearStray,main},oil,map,"locked",Vector3.Zero,1f),main), "closer unlinked box cannot impersonate native main");
 Check(FindNativeMain(new[]{nearStray},oil,map,"locked",Vector3.Zero,1f)==null, "same prefab and position alone insufficient");
 Check(FindNativeMain(new[]{main},otherOil,map,"locked",Vector3.Zero,1f)==null, "native link to other oil rig refused");
 Check(FindNativeMain(new[]{main},oil,new[]{otherOil},"locked",Vector3.Zero,1f)==null, "monument absent from current map refused");
 Check(FindNativeMain(new[]{main},oil,map,"different",Vector3.Zero,1f)==null, "different prefab refused");
 Check(FindNativeMain(new[]{main},oil,map,"locked",new Vector3(1.001f,0,0),1f)==null, "existing one-meter tolerance not silently enlarged");
 var duplicate=NativeBox(oil,Vector3.Zero);
 Check(FindNativeMain(new[]{main,duplicate},oil,map,"locked",Vector3.Zero,1f)==null, "two valid native matches are ambiguous");
 var forged=new HackableLockedCrate {Link=main.Link};
 Check(!HasMapSpawnLink(forged,oil,map), "component backlink must name this exact entity");
 var originalGroup=(SpawnGroup)SpawnInstanceUser.GetValue(main.Link);
 originalGroup.SpawnInstances.Clear(); Check(!HasMapSpawnLink(main,oil,map), "group must own spawn instance"); originalGroup.SpawnInstances.Add(main.Link);
 originalGroup.transform.Parent=otherOil.transform; Check(!HasMapSpawnLink(main,oil,map), "group transform must descend from this monument"); originalGroup.transform.Parent=oil.transform;
 var point=(BaseSpawnPoint)SpawnInstancePoint.GetValue(main.Link);
 point.transform.Parent=otherOil.transform; Check(!HasMapSpawnLink(main,oil,map), "spawn point must descend from owning group"); point.transform.Parent=originalGroup.transform;
 main.IsDestroyed=true; Check(FindNativeMain(new[]{main},oil,map,"locked",Vector3.Zero,1f)==null,"destroyed native main not reused");
 stray.IsDestroyed=true; Check(!HasExtraCrate(new[]{stray},null,"locked",c=>true), "destroyed extra no longer conflicts");
}
sealed class PlayerLoot {public BasePlayer Owner;public BaseEntity entitySource;public List<ItemContainer> containers=new List<ItemContainer>();public BasePlayer GetCastedEntity()=>Owner;}
sealed class PlayerInventory {public PlayerLoot loot;}
sealed class BasePlayer {public bool Member=true,Connected=true,Dead,Inside=true,Closed;public ulong userID=1;public PlayerInventory inventory=new PlayerInventory();public BasePlayer(){inventory.loot=new PlayerLoot{Owner=this};}public void EndLooting(){Closed=true;inventory.loot.entitySource=null;inventory.loot.containers.Clear();}}
sealed class ActivationHarness {
 public sealed class Layout {public bool Large; public List<int> Crates=Enumerable.Range(0,10).ToList();}
 public sealed class Run {public bool Closing; public Progress Progress; public ulong MainId=1; public string Tier="easy"; public Layout Layout=new Layout();}
 public double Now=1000; public Run Current; public bool Valid=true, Persist=true, DoorOpen=false; public int FailCreateAt;
 public int Created, Markers, Dispatches, Refunds, Cancelled; public bool Ordinary;
 Run Claim(HackableLockedCrate crate)=>Ordinary?null:Current;
 bool MemberIn(Run r,BasePlayer player)=>player!=null && player.Member;
 void ValidateActivation(Run r,HackableLockedCrate c) {if(!Valid) throw new Exception("dependency/native conflict");}
 bool Save(Run r=null)=>Persist;
 void CreateCrate(Run r,int point) {Created++; if(FailCreateAt==Created) throw new Exception("partial scene creation");}
 void CreateMarker(Run r) {Markers++;}
 void Tell(Run r,string text) {}
 void Dispatch(Run r) {if(r.Progress.Dispatch(Now,300)) Dispatches++;}
 void Cancel(Run r,bool fault,string why) {if(r.Progress.Cancel(fault)) Refunds++; Cancelled++;}
ACTIVATION
 public object Invoke(BasePlayer p,HackableLockedCrate c)=>CanHackCrate(p,c);
}
static Progress Await(double until=1300)=>new Progress {Phase=Phase.AwaitingActivation,ActivationUntil=until,Consumed=true,Waves=3,PerWave=6};
static void ActivationTests() {
 var p=Await(); Check(!p.IsBattle && p.IsUnfinished,"reservation active but never battle");
 Check(!p.Dispatch(200,300),"reservation cannot dispatch");
 for(int i=0;i<10;i++) Check(p.Tick(1000+i,true)==null && p.ActivationUntil==1300 && p.EmptySince==0,"presence cannot extend reservation or start absence clock");
 Check(p.Tick(1300,true)=="activation deadline","inclusive reservation deadline");
 Check(!p.Activate(1300),"late activation refused");
 Check(!p.Cancel(false) && p.Phase==Phase.Cancelled,"abandoned reservation consumes ticket without refund");
 var tech=Await(); Check(tech.Cancel(true),"provable pending debit refunded on technical interruption"); Check(!tech.Cancel(true),"pending technical cancellation only once");
 var h=new ActivationHarness {Current=new ActivationHarness.Run {Progress=Await()}}; var crate=new HackableLockedCrate(); var member=new BasePlayer();
 Check(h.Invoke(new BasePlayer {Member=false},crate) is false && h.Created==0 && h.Current.Progress.Started==0,"outsider cannot activate or start clock");
 crate.net.ID.Value=2; Check(h.Invoke(member,crate) is false && h.Created==0,"only native main activates"); crate.net.ID.Value=1;
 Check(h.Invoke(member,crate) is false && h.Created==2 && h.Markers==1 && h.Dispatches==0,"actual handler creates small easy scene but holds aircraft for preparation");
 Check(h.Current.Progress.Started==1000 && h.Current.Progress.EmptySince==0 && h.Current.Progress.NextWaveAt==1060,"actual handler starts fixed 60 second preparation at activation");
 h.Invoke(member,crate); Check(h.Created==2 && h.Dispatches==0,"duplicate activation cannot respawn or dispatch twice");
 var late=new ActivationHarness {Now=1300,Current=new ActivationHarness.Run {Progress=Await()}}; late.Invoke(member,crate);
 Check(late.Created==0 && late.Dispatches==0 && late.Refunds==0 && late.Current.Progress.Phase==Phase.Cancelled,"late handler releases without reward or refund");
 var invalid=new ActivationHarness {Valid=false,Current=new ActivationHarness.Run {Progress=Await()}}; invalid.Invoke(member,crate); invalid.Invoke(member,crate);
 Check(invalid.Created==0 && invalid.Refunds==1,"native conflict/dependency failure before activation permits one technical refund");
 var io=new ActivationHarness {Persist=false,Current=new ActivationHarness.Run {Progress=Await()}}; io.Invoke(member,crate);
 Check(io.Created==0 && io.Dispatches==0,"failed transition write cannot create scene");
 var partial=new ActivationHarness {FailCreateAt=1,Current=new ActivationHarness.Run {Progress=Await()}}; partial.Invoke(member,crate); partial.Invoke(member,crate);
 Check(partial.Created==1 && partial.Dispatches==0 && partial.Refunds==1,"partial scene failure cancels once without dispatch or retry");
 var ordinary=new ActivationHarness {Ordinary=true}; Check(ordinary.Invoke(member,crate)==null,"unreserved ordinary main follows vanilla hook");
 var elite=new ActivationHarness {Current=new ActivationHarness.Run {Progress=Await(),Tier="elite",Layout=new ActivationHarness.Layout {Large=true}}}; elite.Invoke(member,crate);
 Check(elite.Created==10 && elite.Dispatches==0,"large elite handler creates ten bonus crates without premature aircraft");
}
sealed class StubRun { public Progress Progress; }
sealed class StubTransform { public System.Numerics.Vector3 position, forward; }
sealed class StubHeli {
 public StubTransform transform = new StubTransform();
 public List<System.Numerics.Vector3> passengers = new List<System.Numerics.Vector3>();
 public void SpawnPassenger(System.Numerics.Vector3 position) => passengers.Add(position);
}
static void Board(StubHeli heli, StubRun r) {
 for(int i=0;i<r.Progress.PerWave;i++) {
BOARDING
 }
}
sealed class CleanupHarness {
 public sealed class Entity {public bool Owned=true,Destroyed,Fail;public int Kills; public void Kill(){Kills++;if(Fail)throw new Exception("injected cleanup failure");Destroyed=true;}}
 public sealed class EntityRecord {public ulong Id;public string Kind;public Entity Entity;}
 public sealed class Run {public bool RadiationCleaned,RadiationCleanupPending=true,Closing,NativeResetObserved;public string SiteId="large";public Progress Progress=new Progress{TimedSurvival=true,Phase=Phase.Finished,SettlementCommitted=true};public List<EntityRecord> Entities=new List<EntityRecord>();}
 public Dictionary<ulong,Run> owned=new Dictionary<ulong,Run>();public Dictionary<string,Run> sites=new Dictionary<string,Run>();
 public int Saves,Errors,Notices,ZonesErased;
 Entity Matching(Run r,EntityRecord e)=>e.Entity.Owned&&!e.Entity.Destroyed?e.Entity:null;
 void ForgetOwned(Run r,ulong id){if(owned.TryGetValue(id,out var owner)&&ReferenceEquals(owner,r))owned.Remove(id);}
 void Cancel(Run r,bool fault,string why){r.Progress.Cancel(fault);}
 void Finish(Run r){r.Progress.Phase=Phase.Finished;}
 void DeferRunSave(Run r){} // Real persistence boundary is tested separately.
 void Save(Run r=null){Saves++;} void Tell(Run r,string notice){Notices++;}void PrintError(string e){Errors++;}void EraseZone(Run r){ZonesErased++;}
CLEANUP_METHOD
 public void Invoke(Run r)=>CleanupRetainedEnemies(r,"test");
}
static void CleanupTests(){
 var h=new CleanupHarness();var r=new CleanupHarness.Run();
 var npc=new CleanupHarness.Entity();var plane=new CleanupHarness.Entity{Fail=true};var native=new CleanupHarness.Entity{Owned=false};var box=new CleanupHarness.Entity();var corpse=new CleanupHarness.Entity();
 r.Entities.Add(new CleanupHarness.EntityRecord{Id=1,Kind="npc",Entity=npc});r.Entities.Add(new CleanupHarness.EntityRecord{Id=2,Kind="plane",Entity=plane});r.Entities.Add(new CleanupHarness.EntityRecord{Id=3,Kind="npc",Entity=native});r.Entities.Add(new CleanupHarness.EntityRecord{Id=4,Kind="crate",Entity=box});r.Entities.Add(new CleanupHarness.EntityRecord{Id=5,Kind="corpse",Entity=corpse});
 h.sites[r.SiteId]=r;h.owned[1]=r;h.owned[2]=r;h.Invoke(r);
 Check(npc.Destroyed&&!plane.Destroyed&&!r.RadiationCleaned&&r.RadiationCleanupPending&&!r.Closing,"partial cleanup retains retry intent without disabling surviving enemy claims");
 Check(h.owned.ContainsKey(2)&&h.sites.ContainsKey(r.SiteId)&&h.ZonesErased==0,"failed cleanup preserves remaining ownership and protection zone");
 plane.Fail=false;h.Invoke(r);
 Check(plane.Destroyed&&r.RadiationCleaned&&!r.RadiationCleanupPending&&h.ZonesErased==1,"retry completes enemy cleanup then releases retained scene");
 Check(npc.Kills==1&&plane.Kills==2&&native.Kills==0&&box.Kills==0&&corpse.Kills==0,"cleanup retries exact owned live enemies only, preserves native/loot/corpse entities");
 h.Invoke(r);Check(h.Notices==1&&h.ZonesErased==1,"replayed cleanup neither deletes nor announces again");
 var loot=new CleanupHarness.Run();loot.Progress.Phase=Phase.Looting;h.sites[loot.SiteId]=loot;h.Invoke(loot);
 Check(loot.RadiationCleaned&&h.sites.ContainsKey(loot.SiteId)&&h.ZonesErased==1&&loot.Progress.Phase==Phase.Looting,"native enemy cleanup does not prematurely terminate reward looting or its protection zone");
}
sealed class OpenHarness {
 public sealed class EntityRecord {public ulong Id;public string Kind;public BaseEntity Entity;}
 public sealed class Run {public ActivationHarness.Layout Layout=new ActivationHarness.Layout();public string Tier="easy";public bool Closing,RewardsApplied=true,LootSuspended;public string Reason;public List<ulong> Members=new List<ulong>{1,2};public Progress Progress=new Progress{Phase=Phase.AwaitingLoot,TimedSurvival=true,SettlementCommitted=true};public List<EntityRecord> Entities=new List<EntityRecord>();}
 public Run Current=new Run();public double Now=1000;public bool Ready=true,Persist=true;public int Saves,Notices,Locks,Displays;public Queue<Action> ticks=new Queue<Action>();
 public HackableLockedCrate Add(string kind,ulong id=1){var c=new HackableLockedCrate();c.net.ID.Value=id;Current.Entities.Add(new EntityRecord{Id=id,Kind=kind,Entity=c});return c;}
 EntityRecord OwnedRecord(Run r,ulong id)=>r.Entities.FirstOrDefault(x=>x.Id==id);
 Run Claim(BaseEntity e)=>e!=null&&!e.IsDestroyed&&Current.Entities.Any(x=>x.Id==e.net.ID.Value&&ReferenceEquals(x.Entity,e))?Current:null;
 BaseEntity Matching(Run r,EntityRecord rec)=>rec.Entity.IsDestroyed?null:rec.Entity;
 bool ProtectionDependencies()=>Ready;bool MemberIn(Run r,BasePlayer p)=>p!=null&&p.Member&&p.Connected&&!p.Dead&&p.Inside&&r.Members.Contains(p.userID);
 bool ChangeNativeCandidate(BaseNetworkable entity,bool add)=>true;bool Save(Run r=null){Saves++;return Persist;}void Tell(Run r,string t){Notices++;}void Display(Run r){Displays++;}void LockCrate(HackableLockedCrate c){Locks++;}void NextTick(Action a){ticks.Enqueue(a);}
LOOT_RULE
OPEN_METHOD
 public object Probe(BasePlayer p,BaseEntity e)=>LootRule(p,e);public bool Move(BasePlayer p,BaseEntity e)=>TransferAllowed(p,e);
 public void Hook(BasePlayer p,BaseEntity e)=>OnLootEntity(p,e);
 public void Flush(){while(ticks.Count>0)ticks.Dequeue()();}
 public void Open(BasePlayer p,StorageContainer c){p.inventory.loot.entitySource=c;Hook(p,c);p.inventory.loot.containers.Add(c.inventory);}
}
sealed class RemovalHarness {
 public sealed class EntityRecord {public ulong Id;public string Kind;public bool EmptyOnRemoval;public StorageContainer Entity;}
 public sealed class Run {public bool Closing,RewardsApplied=true;public double EndedAt;public string Reason;public Progress Progress=new Progress{Phase=Phase.Looting,LootUntil=9000,TimedSurvival=true};public List<EntityRecord> Entities=new List<EntityRecord>();}
 bool DispatchRunWorldValid(Run r)=>true; // No native dispatch work in reward-removal fixture.
 public Run Current=new Run();public double Now=1000;public bool Persist=true,Identity=true,Hud=true;public int Saves,Finishes,Notices,Cancels;
 public StorageContainer Add(string kind,int count=0,ulong id=1){var c=new StorageContainer();c.net.ID.Value=id;for(int i=0;i<count;i++)c.inventory.itemList.Add(1);Current.Entities.Add(new EntityRecord{Id=id,Kind=kind,Entity=c});return c;}
 EntityRecord OwnedRecord(Run r,ulong id)=>r.Entities.FirstOrDefault(x=>x.Id==id);
 Run Claim(BaseEntity e)=>Identity&&e!=null&&!e.IsDestroyed&&Current.Entities.Any(x=>x.Id==e.net.ID.Value&&ReferenceEquals(e,x.Entity))?Current:null;
 BaseEntity Matching(Run r,EntityRecord x)=>Identity&&x.Entity!=null&&!x.Entity.IsDestroyed?x.Entity:null;
 bool ChangeNativeCandidate(BaseNetworkable entity,bool add)=>true;bool Save(Run r=null){Saves++;return Persist;}void Tell(Run r,string t){Notices++;}void Cleanup(Run r,bool success){Finishes++;Hud=false;}
 void Cancel(Run r,bool fault,string reason){Cancels++;}
REMOVAL_METHOD
FINISH_METHOD
 public void Kill(StorageContainer c){OnEntityKill(c);c.IsDestroyed=true;}
 public bool Poll()=>FinishLootIfReady(Current);
}
static void RemovalTests(){
 foreach(var order in new[]{new[]{"main","crate"},new[]{"crate","main"}}){
  var h=new RemovalHarness();var first=h.Add(order[0]);var last=h.Add(order[1],1,2);
  h.Kill(first);Check(h.Current.Entities[0].EmptyOnRemoval&&!h.Poll()&&h.Hud,"first depleted native-destroyed box cannot hide remaining reward and HUD");
  last.inventory.itemList.Clear();h.Kill(last);Check(h.Poll()&&h.Current.Progress.Phase==Phase.Finished&&!h.Hud&&h.Current.Reason=="all reward crates emptied","last native-destroyed box completes production finish and clears HUD before deadline");
  Check(!h.Poll()&&h.Finishes==1,"repeated ticks cannot complete or notify twice");
 }
 var live=new RemovalHarness();live.Add("main");live.Add("crate",0,2);live.Add("corpse",1,3);
 Check(live.Poll()&&!live.Hud,"all live empty boxes finish without looting corpses");
 var full=new RemovalHarness();var fullBox=full.Add("crate",1);full.Kill(fullBox);Check(!full.Current.Entities[0].EmptyOnRemoval&&!full.Poll(),"destruction with items is not evidence of successful looting");
 var unknown=new RemovalHarness();var gone=unknown.Add("main");gone.IsDestroyed=true;Check(!unknown.Poll(),"missing box with no observed removal remains unresolved");
 var emptyWithoutInventory=new RemovalHarness();var inv=emptyWithoutInventory.Add("main");inv.inventory=null;emptyWithoutInventory.Kill(inv);Check(!emptyWithoutInventory.Poll(),"missing inventory at death cannot prove looted box");
 var wrong=new RemovalHarness{Identity=false};var wrongBox=wrong.Add("main");wrong.Kill(wrongBox);Check(!wrong.Current.Entities[0].EmptyOnRemoval&&!wrong.Poll(),"unmatched map or reused entity identity cannot create removal proof");
 var disk=new RemovalHarness{Persist=false};var d=disk.Add("main");disk.Kill(d);Check(!disk.Current.Entities[0].EmptyOnRemoval&&!disk.Poll(),"failed proof save cannot trigger early completion");
 var unfinished=new RemovalHarness();unfinished.Current.Progress.Phase=Phase.Fighting;var locked=unfinished.Add("crate");unfinished.Kill(locked);Check(unfinished.Cancels==1&&!unfinished.Current.Entities[0].EmptyOnRemoval,"locked reward disappearance still cancels unfinished fight");
 var closing=new RemovalHarness();closing.Current.Closing=true;var cleanup=closing.Add("crate");closing.Kill(cleanup);Check(closing.Saves==0&&!closing.Current.Entities[0].EmptyOnRemoval,"plugin cleanup cannot fabricate natural empty-removal evidence");
 var restored=System.Text.Json.JsonSerializer.Deserialize<RemovalHarness.EntityRecord>(System.Text.Json.JsonSerializer.Serialize(new RemovalHarness.EntityRecord{Kind="main",EmptyOnRemoval=true},new System.Text.Json.JsonSerializerOptions{IncludeFields=true}),new System.Text.Json.JsonSerializerOptions{IncludeFields=true});
 var after=new RemovalHarness();after.Current.Entities.Add(restored);Check(after.Poll(),"persisted depletion survives reload without refilling absent box");
 var refilled=new RemovalHarness();var c=refilled.Add("main",1);refilled.Current.Entities[0].EmptyOnRemoval=true;Check(!refilled.Poll(),"actual live inventory takes precedence over stored evidence");
 var filledRemoval=new RemovalHarness();var filled=filledRemoval.Add("main",1);filledRemoval.Current.Entities[0].EmptyOnRemoval=true;filledRemoval.Kill(filled);Check(!filledRemoval.Current.Entities[0].EmptyOnRemoval&&!filledRemoval.Poll(),"nonempty destruction revokes stale empty evidence from an earlier cancelled kill");
 unknown.Now=9000;Check(unknown.Poll()&&unknown.Current.Reason=="loot deadline","unknown box retains bounded deadline cleanup");
}
static void ActualOpenTests(){
 for(int tier=0;tier<4;tier++) foreach(bool large in new[]{false,true}) {
  var timed=new OpenHarness();timed.Current.Tier=new[]{"easy","medium","hard","elite"}[tier];timed.Current.Layout.Large=large;
  var reward=timed.Add("main");timed.Open(new BasePlayer(),reward);timed.Flush();
  var seconds=(30+tier*5+(large?5:0))*60;
  Check(timed.Current.Progress.LootUntil==1000+seconds,"actual opening uses rig and tier duration");
  var restored=System.Text.Json.JsonSerializer.Deserialize<Progress>(System.Text.Json.JsonSerializer.Serialize(timed.Current.Progress,new System.Text.Json.JsonSerializerOptions{IncludeFields=true}),new System.Text.Json.JsonSerializerOptions{IncludeFields=true});
  Check(!restored.StartLoot(2000,3000)&&restored.LootUntil==1000+seconds,"reload and repeated opening preserve absolute deadline for each tier");
 }
 Check(Rules.AllRewardCratesEmpty(new int?[]{0,0,0}),"all original and additional reward crates empty ends early");
 Check(!Rules.AllRewardCratesEmpty(new int?[]{1,0})&&!Rules.AllRewardCratesEmpty(new int?[]{0,1}),"either original or added box still containing items prevents early finish");
 Check(!Rules.AllRewardCratesEmpty(new int?[]{null,0})&&!Rules.AllRewardCratesEmpty(new int?[]{}),"missing inventory or missing records cannot prove rewards empty");

 Check((int)Phase.AwaitingLoot==10&&(int)Phase.Looting==5&&(int)Phase.Finished==7,"new state appended without altering persisted enum values");
 var h=new OpenHarness();var box=h.Add("crate");var player=new BasePlayer();
 for(int i=0;i<5;i++)Check(h.Probe(player,box)==null&&!h.Move(player,box)&&h.Current.Progress.LootUntil==0&&h.Saves==0,"permission and quick-sort probes remain side-effect-free and cannot take unopened rewards");
 h.Hook(player,box);h.Flush();Check(h.Current.Progress.Phase==Phase.AwaitingLoot&&h.Saves==0,"hook without actual entity source or container cannot start timer");
 h.Open(player,box);Check(h.Current.Progress.LootUntil==0,"hook waits for actual container attachment");h.Flush();
 Check(h.Current.Progress.Phase==Phase.Looting&&h.Current.Progress.LootUntil==2800&&h.Saves==1&&h.Notices==1&&h.Move(player,box),"actual reward opening durably starts shared timer before allowing item transfers");
 h.Now=1100;h.Hook(player,box);h.Flush();Check(h.Current.Progress.LootUntil==2800&&h.Saves==1,"repeated opening cannot renew timer");
 var teammate=new BasePlayer{userID=2};var other=h.Add("main",2);h.Open(teammate,other);h.Flush();Check(h.Current.Progress.LootUntil==2800&&h.Saves==1,"other fixed member and original main share same timer");
 var missed=new OpenHarness();var missedBox=missed.Add("crate");var missedPlayer=new BasePlayer();
 missedPlayer.inventory.loot.entitySource=missedBox;missedPlayer.inventory.loot.containers.Add(missedBox.inventory);
 Check(missed.Move(missedPlayer,missedBox)&&missed.Current.Progress.Phase==Phase.Looting&&missed.Saves==1,"actual attached loot UI recovers a missed hook before item transfer");
 missed.Move(missedPlayer,missedBox);Check(missed.Saves==1&&missed.Current.Progress.LootUntil==2800,"transfer fallback cannot reset loot deadline");
 var denied=new OpenHarness();var deniedBox=denied.Add("crate");var stranger=new BasePlayer{userID=3};stranger.inventory.loot.entitySource=deniedBox;stranger.inventory.loot.containers.Add(deniedBox.inventory);
 Check(!denied.Move(stranger,deniedBox)&&denied.Saves==0,"attached stranger UI cannot start timer or transfer");
 var disk=new OpenHarness{Persist=false};var diskBox=disk.Add("crate");var diskPlayer=new BasePlayer();diskPlayer.inventory.loot.entitySource=diskBox;diskPlayer.inventory.loot.containers.Add(diskBox.inventory);
 Check(!disk.Move(diskPlayer,diskBox)&&disk.Current.Progress.Phase==Phase.Review&&diskPlayer.Closed,"fallback save failure locks rewards and refuses transfer");
 var main=new OpenHarness();var mainBox=main.Add("main");main.Open(new BasePlayer(),mainBox);main.Flush();Check(main.Current.Progress.Phase==Phase.Looting,"original main can be the first actual reward opening");
 var corpse=new OpenHarness();var body=corpse.Add("corpse");var looter=new BasePlayer();corpse.Open(looter,body);corpse.Flush();Check(corpse.Current.Progress.Phase==Phase.AwaitingLoot&&corpse.Current.Progress.LootUntil==0&&corpse.Move(looter,body),"scientist corpse loot neither starts nor requires reward timer");
 foreach(string reason in new[]{"outsider","disconnected","dead","outside","destroyed","switched","container-missing","dependency"}){
  var stale=new OpenHarness();var reward=stale.Add("crate");var who=new BasePlayer();stale.Open(who,reward);
  if(reason=="outsider")who.userID=99;if(reason=="disconnected")who.Connected=false;if(reason=="dead")who.Dead=true;if(reason=="outside")who.Inside=false;if(reason=="destroyed")reward.IsDestroyed=true;if(reason=="switched")who.inventory.loot.entitySource=null;if(reason=="container-missing")who.inventory.loot.containers.Clear();if(reason=="dependency")stale.Ready=false;
  stale.Flush();Check(stale.Current.Progress.Phase==Phase.AwaitingLoot&&stale.Saves==0,"stale or unauthorized deferred open rejected: "+reason);
 }
 var failed=new OpenHarness{Persist=false};var failedBox=failed.Add("crate");var failedPlayer=new BasePlayer();failed.Open(failedPlayer,failedBox);failed.Flush();
 Check(failed.Current.Progress.Phase==Phase.Review&&failed.Current.LootSuspended&&failedPlayer.Closed&&failed.Locks==1&&!failed.Move(failedPlayer,failedBox),"failed durable first-open transition closes loot and blocks reward transfer for review");
 var waiting=new Progress{Phase=Phase.Settling,TimedSurvival=true,SettlementCommitted=true,Started=100,EmptySince=900};waiting.CommitLoot(1000);
 Check(waiting.EmptySince==900&&waiting.LootUntil==0&&waiting.Tick(2099,false)==null&&waiting.Tick(2100,false)=="absence deadline","unlock preserves prior absence and ends unattended rewards at inclusive twenty-minute boundary");
 var returning=new Progress{Phase=Phase.AwaitingLoot,TimedSurvival=true,SettlementCommitted=true,EmptySince=900};returning.Tick(2000,true);returning.Tick(2200,false);
 Check(returning.EmptySince==2200&&returning.Tick(3399,false)==null&&returning.Tick(3400,false)=="absence deadline","returning fixed member resets absence while loot timer remains unstarted");
 var natural=new CleanupHarness();var awaiting=new CleanupHarness.Run{NativeResetObserved=true};awaiting.Progress.Phase=Phase.AwaitingLoot;natural.Invoke(awaiting);
 Check(awaiting.Progress.Phase==Phase.Finished&&awaiting.RadiationCleaned,"native refresh ends awaiting rewards before retained enemy cleanup");
 var maintenance=new CleanupHarness();var retained=new CleanupHarness.Run();retained.Progress.Phase=Phase.AwaitingLoot;maintenance.Invoke(retained);
 Check(retained.Progress.Phase==Phase.AwaitingLoot&&retained.RadiationCleaned,"maintenance cleanup preserves already-settled unopened reward state");
 retained.NativeResetObserved=true;retained.RadiationCleanupPending=true;maintenance.Invoke(retained);
 Check(retained.Progress.Phase==Phase.Finished&&!retained.RadiationCleanupPending,"later native reset ends pending rewards even when maintenance previously cleaned every NPC");
 var savedWaiting=new Progress{Phase=Phase.AwaitingLoot,SettlementCommitted=true,TimedSurvival=true,EmptySince=1234,LootUntil=0};
 var options=new System.Text.Json.JsonSerializerOptions{IncludeFields=true};
 var reloaded=System.Text.Json.JsonSerializer.Deserialize<Progress>(System.Text.Json.JsonSerializer.Serialize(savedWaiting,options),options);
 Check(reloaded.Phase==Phase.AwaitingLoot&&reloaded.LootUntil==0&&reloaded.EmptySince==1234,"persisted awaiting state recovers without inventing loot deadline or resetting absence");
 Check(!Rules.EndAwaitingLootOnRecovery(reloaded,false,true,2000)&&Rules.EndAwaitingLootOnRecovery(reloaded,false,true,2434),"recovery preserves awaiting rewards until existing absence deadline");
 Check(Rules.EndAwaitingLootOnRecovery(reloaded,false,false,1300)&&Rules.EndAwaitingLootOnRecovery(reloaded,true,true,1300),"missing original native main or observed reset ends awaiting reward extras on recovery");
 reloaded.StartLoot(2000,1800);var oldDeadline=reloaded.LootUntil;
 Check(!Rules.EndAwaitingLootOnRecovery(reloaded,true,false,2100)&&!reloaded.StartLoot(2100,3000)&&reloaded.LootUntil==oldDeadline,"already-open loot deadline never restarts or becomes awaiting on reload");
}
static int checks;
static void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
static Progress Start(int waves=3, int count=6) {var p=new Progress { Waves=waves, PerWave=count, Consumed=true,Phase=Phase.AwaitingActivation,ActivationUntil=1300 };p.Activate(100);return p;}
static void Load(Progress p, ulong first) {
 for(int i=0;i<p.PerWave;i++) Check(p.Register(first+(ulong)i), "each real passenger registers");
 Check(!p.Register(first), "duplicate registration rejected");
 Check(!p.Register(first+100), "surplus payload rejected");
}
static void Clear(Progress p, ulong first, double now) {
 for(int i=0;i<p.PerWave;i++) {
  ulong id=first+(ulong)i;
  p.Land(id); // synchronous dismount observation also runs in damage/death hooks
  Check(p.Death(id,true,now), "landed participant kill counts");
  Check(!p.Death(id,true,now), "replayed death cannot progress or settle twice");
 }
}
static void Main() {
 NativeSelectionTests();
 ActivationTests();
 foreach(int count in new[] {6,10}) {
  foreach(var forward in new[] {System.Numerics.Vector3.UnitZ, -System.Numerics.Vector3.UnitX}) {
   var h = new StubHeli(); h.transform.position = new System.Numerics.Vector3(31,80,-27); h.transform.forward = forward;
   Board(h,new StubRun {Progress=Start(1,count)});
   Check(h.passengers.Count==count, "production boarding emits precisely six/ten passengers");
   Check(h.passengers.Take(count-1).All(x=>x==h.transform.position+forward*10f), "all earlier passengers enter ten meters ahead");
   Check(h.passengers.Last()==h.transform.position-forward*15f, "last passenger enters fifteen meters behind");
   Check(h.passengers.Count(x=>x==h.transform.position-forward*15f)==1, "rear passenger is not an extra soldier");
  }
 }
 var slots = new HashSet<string>();
 Check(Rules.Reserve(slots,"small"), "first request reserves site");
 Check(!Rules.Reserve(slots,"small"), "concurrent request cannot consume a second ticket");
 Check(Rules.Reserve(slots,"large"), "different oil rigs are independent");
 for(int t=0;t<4;t++) {
  Check(Rules.Waves(false,t)==3+t && Rules.Waves(true,t)==4+t, "confirmed wave tables");
  Check(Rules.Crates(false,t)==2+2*t && Rules.Crates(true,t)==4+2*t, "confirmed crate tables");
 }
 var p=Start();
 Check(!p.Dispatch(100,300)&&!p.Dispatch(159.99,300), "first plane waits a full minute after hacking");
 Check(p.Dispatch(160,300), "first plane dispatched after preparation"); Check(!p.Dispatch(160,300), "duplicate dispatch blocked");
 Load(p,10); Check(!p.Death(10,true,161), "unlanded death cannot prove delivery");
 Check(p.Dispatch(220,300), "second aircraft dispatched while first wave remains in flight"); Load(p,30);
 Check(p.Deliveries.Count==2&&p.Expected.Count==12&&p.Deliveries[0].Deadline==460&&p.Deliveries[1].Deadline==520,"simultaneous flights have separate payloads and deadlines");
 Check(!p.Dispatch(279.9,300)&&p.Dispatch(280,300),"third plane follows fixed minute cadence without any kills");Load(p,50);
 for(ulong id=50;id<56;id++)p.Land(id);
 Check(!p.CompleteArrivals()&&!p.SettlementCommitted,"last wave alone arriving cannot bypass earlier undelivered aircraft");
 for(ulong id=30;id<36;id++)p.Land(id);
 Check(!p.CompleteArrivals(),"middle wave arriving still waits for oldest delivery");
 for(ulong id=10;id<16;id++)p.Land(id);
 Check(p.CompleteArrivals()&&p.Killed.Count==0&&p.Phase==Phase.Settling,"all wave arrivals unlock with every scientist alive");
 Check(!p.CompleteArrivals()&&!p.Dispatch(400,300),"arrival settlement and finite wave count cannot replay");
 Check(!p.Cancel(true), "settlement cannot become refundable failure");
 Check(p.CommitLoot(300)&&!p.CommitLoot(400),"existing crates enter awaiting-first-open stage only once");
 Check(p.Phase==Phase.AwaitingLoot&&p.LootUntil==0&&p.CombatOpen,"unlock does not start a timer or stop scientists");
 Check(p.Tick(10000,true)==null&&p.LootUntil==0,"present team awaiting first open has no added hard battle cap");
 Check(p.StartLoot(10000,1800)&&!p.StartLoot(10100,3000),"first actual opening starts one immutable shared deadline");
 Check(p.LootUntil==11800,"thirty minutes measured from actual opening");
 Check(p.Death(10,false,301)&&!p.Death(10,true,301),"even uncredited landed death only changes statistics once");
 Check(p.Phase==Phase.Looting&&p.LootUntil==11800,"scientist death cannot extend loot or dispatch another wave");
 p.Phase=Phase.Finished;Check(p.CombatOpen,"surviving scientists remain active after ordinary loot cleanup");
 var legacy=new Progress {Phase=Phase.Finished,SettlementCommitted=true};Check(!legacy.CombatOpen&&legacy.Deliveries.Count==0,"completed legacy schema stays readable without becoming a new survival run");
 for(int tier=0;tier<4;tier++)foreach(bool large in new[]{false,true}) {
  var all=Start(Rules.Waves(large,tier),large?10:6);
  for(int wave=0;wave<all.Waves;wave++) {
   double at=160+60*wave;Check(all.Dispatch(at,300),"all eight difficulty/site schedules dispatch every minute");
   ulong first=(ulong)(1000+wave*100);for(int n=0;n<all.PerWave;n++){Check(all.Register(first+(ulong)n),"full scheduled payload registered");all.Land(first+(ulong)n);}
   if(wave+1<all.Waves)Check(!all.CompleteArrivals(),"early arrivals cannot unlock higher tiers");
  }
  Check(all.Expected.Count==all.Waves*all.PerWave&&all.Killed.Count==0&&all.CompleteArrivals(),"complete planned payload unlocks without combat-clear requirement");
 }
 var firstDelivery=new Delivery{Number=1,PlaneId=11};var secondDelivery=new Delivery{Number=2,PlaneId=22};
 var traffic=new[]{firstDelivery,secondDelivery};
 Check(Rules.CanDescend(firstDelivery,traffic,1,id=>false),"first aircraft uses native landing without waiting for later aircraft");
 Check(!Rules.CanDescend(secondDelivery,traffic,1,id=>true),"later aircraft cannot descend before earlier payload arrival");
 firstDelivery.Expected.Add(9000);firstDelivery.Landed.Add(9000);
 Check(!Rules.CanDescend(secondDelivery,traffic,1,id=>false),"arrived payload still waits for previous airframe to clear pad");
 Check(Rules.CanDescend(secondDelivery,traffic,1,id=>true),"next plane released after payload arrival and physical pad clearance without kills");
 Check(!Rules.CanDescend(null,traffic,1,id=>true),"unknown delivery cannot enter scoped queue");
 var solo=Start();
 Check(solo.Tick(150,false)==null && solo.EmptySince==150, "last member leaving starts grace");
 Check(solo.Tick(1349,false)==null, "grace lasts 20 minutes");
 Check(solo.Tick(1349,true)==null && solo.EmptySince==0, "alive member returning resets full grace");
 solo.Tick(1350,false); Check(solo.Tick(2549,false)==null, "renewed absence has full allowance");
 Check(solo.Tick(2550,false)=="absence deadline", "renewed grace eventually expires");
 Check(!solo.Cancel(false) && solo.Phase==Phase.Cancelled, "normal timeout is not refundable");
 var hard=Start(); Check(hard.Tick(7300,true)=="combat deadline", "present member cannot extend 120 minute cap");
 var badFlight=Start(); badFlight.Dispatch(160,300);badFlight.Dispatch(220,300);
 Check(badFlight.Tick(459,true)==null&&badFlight.Tick(460,true)=="delivery fault", "oldest unfinished aircraft retains independent bounded deadline");
 Check(badFlight.Cancel(true), "proven consumed ticket refunded for technical cancellation");
 Check(!badFlight.Cancel(true), "repeated cancellation cannot issue another refund");
 Check(Rules.CanRefund(badFlight,RefundStatus.Pending), "one pending refund can be claimed");
 Check(!Rules.CanRefund(badFlight,RefundStatus.Prepared), "uncertain delivery cannot retry");
 Check(!Rules.CanRefund(badFlight,RefundStatus.Delivered), "delivered refund cannot repeat");
 var arrived=Start(2,1);arrived.Dispatch(160,100);arrived.Register(7000);arrived.Land(7000);arrived.Dispatch(220,100);arrived.Register(8000);
 Check(arrived.Tick(261,true)==null,"fully arrived older wave cannot expire while next aircraft approaches");
 Check(arrived.Tick(320,true)=="delivery fault","new aircraft has its own deadline");
 var delayed=Start();Check(delayed.Dispatch(220,300)&&!delayed.Dispatch(221,300)&&delayed.NextWaveAt==280,"server delay never bursts catch-up aircraft");
 var ambiguous=Start(); ambiguous.Consumed=false;
 Check(!ambiguous.Cancel(true), "interrupted debit without proof does not auto-refund");
 Check(!Rules.SameMap("wipe-a","wipe-b"), "old entity ids cannot cross map identity");
 Check(!Rules.CanRestoreNative(false,true,false), "old-map main crate never touched");
 Check(!Rules.CanRestoreNative(true,false,false), "mismatched crate never touched");
 Check(!Rules.CanRestoreNative(true,true,true), "committed reward not rolled back");
 Check(Rules.CanRestoreNative(true,true,false), "same original untouched main crate restored after failure");
 Check(!Rules.CanFightEnemy(true,false,true,true), "transport cannot be destroyed to manufacture a refund");
 Check(!Rules.CanFightEnemy(false,true,true,true), "mounted passengers cannot be killed before delivery");
 Check(!Rules.CanFightEnemy(false,false,false,true), "escaped enemy is not an outside-zone shooting target");
 Check(!Rules.CanFightEnemy(false,false,true,false), "spectators and outside participants cannot deal damage");
 Check(Rules.CanFightEnemy(false,false,true,true), "landed enemy accepts inside participant combat");
 ActualOpenTests();
 RemovalTests();
 CleanupTests();
 Console.WriteLine($"PASS: {checks} production timed-delivery/cleanup/boarding/native-selection/activation assertions; no server loaded.");
}
}
'''
    program = program.replace('RULES', rules).replace('BOARDING', boarding).replace('NATIVE_SELECTION', native_selection).replace('ACTIVATION', activation).replace('CLEANUP_METHOD', cleanup).replace('OPEN_METHOD', actual_open).replace('LOOT_RULE', loot_rule).replace('REMOVAL_METHOD', removal).replace('FINISH_METHOD', finish)
    with tempfile.TemporaryDirectory(prefix='oilrig-state-tests-') as directory:
        work = Path(directory)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><Compile Include="Program.cs"/></ItemGroup></Project>')
        (work / 'Program.cs').write_text(program)
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
