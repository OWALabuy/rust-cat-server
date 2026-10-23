#!/usr/bin/env python3
"""Execute production combat/settlement handler bodies with deterministic native-entity doubles.

The real Unity HP/physics/death chain still requires game acceptance; this harness
injects native spawn results and verifies ownership, callbacks, expiry and failures.
"""
import argparse
import os
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def member(source, name):
    match = re.search(r'^        (?:private|public)[^(){};=\n]*\b' + re.escape(name) + r'(?:\s*\(|\s*$|\s*\{)', source, re.M)
    if not match:
        raise AssertionError(name)
    start = match.start()
    body = source.index('{', match.start())
    arrow = source.find('=>', match.start(), body)
    if arrow >= 0:
        return source[start:source.index(';', arrow) + 1]
    depth = 0
    for end in range(body, len(source)):
        depth += (source[end] == '{') - (source[end] == '}')
        if depth == 0:
            return source[start:end + 1]
    raise AssertionError(name)


STUBS = r'''
using System;using System.Collections.Generic;using System.Linq;
class JsonIgnoreAttribute:Attribute{}
class Plugin { public string Name="ConvoyEvent";public bool IsLoaded=true;public List<string> Calls=new();public Action<string,object[]> Action;public object Call(string n,params object[] a){Calls.Add(n);Action?.Invoke(n,a);return true;} }
struct Vector3 {public float x,y,z;public Vector3(float x,float y=0,float z=0){this.x=x;this.y=y;this.z=z;}public float sqrMagnitude=>x*x+y*y+z*z; public static Vector3 zero=>new(); public static Vector3 up=>new(0,1,0);public static Vector3 right=>new(1); public static Vector3 operator +(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z); public static Vector3 operator -(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z); public static Vector3 operator *(Vector3 a,float f)=>new(a.x*f,a.y*f,a.z*f); public static Vector3 MoveTowards(Vector3 a,Vector3 b,float d){var v=b-a;var m=MathF.Sqrt(v.sqrMagnitude);return m<=d?b:a+v*(d/m);} public static float Distance(Vector3 a,Vector3 b)=>MathF.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));}
namespace UnityEngine.AI{struct NavMeshHit{public Vector3 position;}static class NavMesh{public const int AllAreas=-1;public static bool SamplePosition(Vector3 p,out NavMeshHit h,float n,int a){h=new NavMeshHit{position=p};return true;}}}
class Transform {public Vector3 position;}
struct Quaternion{}
static class GameManager{public static Manager server=new();public class Manager{public Func<string,Vector3,Quaternion,BaseEntity> Factory;public BaseEntity CreateEntity(string prefab,Vector3 p,Quaternion q=default)=>Factory(prefab,p,q);}}
class Rigidbody{public bool isKinematic;}
class WheelCollider{public bool enabled;}
class Collider{public bool isTrigger,enabled;}
class TriggerHurtEx{public bool damageEnabled,enabled;public void CancelInvoke(){}public T[] GetComponents<T>()=>Array.Empty<T>();}
class TriggerHurtNotChild{public bool enabled;public Collider triggerCollider;public void CancelInvoke(){}}
class NetId {public ulong Value;}
class Net {public NetId ID=new();}
static class ConsoleSystem{public class Arg{public object Connection;public string Reply;public void ReplyWith(string value){Reply=value;}}}
class BaseNetworkable {}
class BaseEntity:BaseNetworkable {
 public static int TreeSnapshots;static ulong sequence; public Net net=new(){ID=new(){Value=++sequence}};public ulong OwnerID;public string PrefabName="test";public bool enableSaving,IsDestroyed;public BaseEntity creatorEntity;public Transform transform=new();
 public Action SpawnAction,HealthAction,ParentAction,NetworkAction;public void Spawn()=>SpawnAction?.Invoke();public void InitializeHealth(float a,float b)=>HealthAction?.Invoke();public void CancelInvoke(Action a){}public void StopAllCoroutines(){}public void SendNetworkUpdateImmediate()=>NetworkAction?.Invoke();
 public BaseEntity Parent;public BaseEntity GetParentEntity()=>Parent;public List<BaseEntity> Children=new();public List<BaseEntity> children=>Children;public void SetParent(BaseEntity parent,bool world=true,bool send=true){Parent?.Children.Remove(this);Parent=parent;parent?.Children.Add(this);ParentAction?.Invoke();}public T[] GetComponentsInChildren<T>(bool inactive=false){TreeSnapshots++;var all=new List<object>();var work=new Queue<BaseEntity>();work.Enqueue(this);while(work.Count>0){var e=work.Dequeue();all.Add(e);foreach(var child in e.Children)work.Enqueue(child);}return all.OfType<T>().ToArray();}
 public Action KillAction;public object Component;public virtual void Kill(){IsDestroyed=true;KillAction?.Invoke();} public T GetComponent<T>() where T:new()=>Component is T value?value:new T();
}
class BaseMountable{public void DismountPlayer(BasePlayer p,bool lite){if(!lite)throw new Exception("unsafe dismount");p.EnsureDismounted();}}
class BasePlayer:BaseEntity {public BaseMountable GetMounted()=>Mounted?new():null;public ulong userID;public bool dead,IsNpc,Mounted,RefuseDismount;public bool isMounted=>Mounted;public int Dismounts;public Action TeleportAction;public void EnsureDismounted(){if(!RefuseDismount)Mounted=false;Dismounts++;}public void Teleport(Vector3 p){if(Mounted)throw new Exception("teleport before dismount");transform.position=p;TeleportAction?.Invoke();}}
class ScientistNPC:BasePlayer {public bool IsDead()=>dead;}
class BaseCombatEntity:BaseEntity{}
class StorageContainer:BaseCombatEntity{}
class BaseVehicle:BaseEntity{}
class BradleyAPC:BaseEntity{public class ScientistSpawnGroup{}public int ScientistSpawnCount,maxCratesToSpawn;public List<ScientistSpawnGroup> ScientistSpawns;public bool DoAI;public Rigidbody myRigidBody=new();public void BuildingCheck(){}public void UpdateTargetList(){}public void UpdateTargetVisibilities(){}}
class BaseMelee:BaseEntity{}
class PatrolHelicopter:BaseEntity{public int maxCratesToSpawn;public class Weakspot{public float health,maxHealth;}public Weakspot[] weakspots=new[]{new Weakspot(),new Weakspot()};}
static class Time {public static float realtimeSinceStartup;public static int frameCount;}
static class Mathf {public const float PI=MathF.PI;public static float Min(float a,float b)=>MathF.Min(a,b);public static float Max(float a,float b)=>MathF.Max(a,b);public static float Clamp(float v,float a,float b)=>Math.Clamp(v,a,b);public static float Sin(float v)=>MathF.Sin(v);public static float Cos(float v)=>MathF.Cos(v);}
class Animation {public int updates;public void UpdateLastPosition(){updates++;}}
class HelicopterTurret {public PatrolHelicopterAI _heliAI;}
class PatrolHelicopterAI {public HelicopterTurret leftGun,rightGun;public bool hasInterestZone;public float throttleSpeed;public Vector3 _lastPos,_lastMoveDir,pushVec;public Animation anim=new();public bool IsDead;public PatrolHelicopter helicopterBase; public enum aiState {IDLE,MOVE,ORBIT,STRAFE,DEATH} public aiState _currentState;public float maxSpeed=25,maxRotationSpeed=90,rotationSpeed=90,courseAdjustLerpTime=2,windForce=5,targetThrottleSpeed,moveSpeed;public Vector3 interestZoneOrigin,destination;public int exits,enters,clears; public void ExitCurrentState(){exits++;}public void State_Orbit_Enter(float radius){enters++;_currentState=aiState.ORBIT;}public void State_Move_Enter(Vector3 v){enters++;_currentState=aiState.MOVE;destination=v;}public void SetTargetDestination(Vector3 v,float a=5,float b=30){destination=v;}public void ClearAimTarget(){} }
class ClearTargets {public void Invoke(PatrolHelicopterAI ai,object unused){ai.clears++;}}
class MapMarker:BaseEntity{}
class TimedExplosive:BaseEntity{}
class FlameThrower {public ScientistNPC Owner;public bool Burning=true;public ScientistNPC GetOwnerPlayer()=>Owner;public void SetFlameState(bool state){Burning=state;}}
class FireBall:BaseEntity {public bool canMerge,ignoreNPC;}
class Item {public ItemContainer parent;}
class ItemContainer {public List<Item> itemList=new();public BasePlayer playerOwner;public BaseEntity entityOwner;public Item parent;
 public BaseEntity GetEntityOwner(){var c=this;for(int i=0;i<10;i++){if(c.entityOwner!=null)return c.entityOwner;if(c.playerOwner!=null)return c.playerOwner;var next=c.parent?.parent;if(next==null||next==c)return null;c=next;}return null;}}
class DroppedItemContainer:BaseEntity{}
class LootableCorpse:BaseEntity {public ItemContainer[] containers;}
class LootContainer:BaseEntity {public ItemContainer inventory=new();public float minSecondsBetweenRefresh,maxSecondsBetweenRefresh;public void SpawnLoot(){}public void CancelInvoke(Action a){} }
class LockedByEntCrate:LootContainer {public BaseEntity lockingEnt;public void SetLockingEnt(BaseEntity e){lockingEnt=e;} }
class HelicopterDebris:BaseEntity {public bool Cooled;public void OnCooledDown(){Cooled=true;}public void RemoveMe(){}public void CancelInvoke(Action a){} }
class HitInfo {public float Amount=20;public BaseEntity Initiator,WeaponPrefab;public BasePlayer InitiatorPlayer=>Initiator as BasePlayer;}
static class Identity {public static bool IsSteamId(this ulong id)=>id>0;}
class Program {
 static Program instance;static Record fireScope,rocketScope,deathScope;static PatrolHelicopter hurtHeli;static BasePlayer hurtPlayer;
 Dictionary<string,Event> events=new();Dictionary<BaseEntity,NpcSource> npcs=new();Dictionary<ulong,NpcSource> npcById=new();Dictionary<string,HashSet<BaseEntity>> eventNpcs=new();int indexVisits;Dictionary<BaseEntity,Record> pending=new(),history=new();Dictionary<ulong,BaseEntity> world=new();Ledger ledger=new();bool healthy=true,cleaning,initialized=true;int writes;Settings settings=new();
 class Settings{public float FireLifetime=12,EscortHeight=55;}
 Dictionary<ulong,Escort> escorts=new();static ClearTargets HeliClearTargets=new();
 static System.Reflection.FieldInfo HeliLastPosition=typeof(PatrolHelicopterAI).GetField("_lastPos"),HeliLastMoveDirection=typeof(PatrolHelicopterAI).GetField("_lastMoveDir"),HeliPush=typeof(PatrolHelicopterAI).GetField("pushVec");
 static double clock=1000;static double Now=>clock;
 // Injected persistence/batch boundaries for native behavior; real files/batches have a separate test.
 bool BeginCombatRemovals()=>true;void EndCombatRemovals(bool owner){}
 bool Save(Record record=null,ulong removed=0,bool force=false){writes++;if(record!=null)IndexEntityDeadline(record);return healthy;}
 bool failBatch; bool SaveCombatRecords(IEnumerable<Record> records){if(failBatch)return false;foreach(var r in records)IndexEntityDeadline(r);return Save();}
 bool combatStorageFailed;
 bool IsReady()=>healthy;
 static bool Real(BasePlayer p)=>p!=null&&p is not ScientistNPC&&!p.dead;
 static bool Within(Vector3 p,Vector3 c,float d)=>Vector3.Distance(p,c)<=d;
 bool Fighter(Event e,BasePlayer p)=>e!=null&&Rules.Member(healthy&&e.Combat&&!e.Failed&&!e.Complete,Real(p),p!=null&&e.Members.Contains(p.userID),p==null?999:Vector3.Distance(p.transform.position,e.Center));
 Event Get(string id)=>events.TryGetValue(id,out var e)?e:null;
 BaseEntity Resolve(Record r)=>world.TryGetValue(r.Id,out var e)&&!e.IsDestroyed?e:null;
 Record Find(BaseEntity e)=>e!=null&&history.TryGetValue(e,out var r)?r:e!=null&&pending.TryGetValue(e,out var p)?p:null;

 Dictionary<ItemContainer,BaseEntity> containerOwners=new();Dictionary<BaseEntity,HashSet<ItemContainer>> entityContainers=new();
 void Attach(BaseEntity e,Record r){r.Id=e.net.ID.Value;TrackCombatRecord(r);RememberHistory(e,r);world[r.Id]=e;pending.Remove(e);IndexContainers(e);}
 Record NewRecord(BaseEntity e,string id,string kind,Record source=null){var r=new Record{EventId=id,Kind=kind,SourceId=source==null?0:source.SourceId!=0?source.SourceId:source.Id,Members=source?.Members.ToList()??Get(id).Members.ToList(),Prefab=e.PrefabName};pending[e]=r;return r;}
 class Scheduler {public Queue<Action> Jobs=new();public void Once(float n,Action a){Jobs.Enqueue(a);}public void Step(bool next=true){if(next)Time.frameCount++;Jobs.Dequeue()();}public void Drain(){int guard=10000;while(Jobs.Count>0&&guard-->0)Step();if(guard<=0)throw new Exception("unbounded expiry");}}Scheduler timer=new();
 void PrintError(string s){}
 void NextTick(Action a)=>a();
 void Fail(string id,string reason){var e=Get(id);if(e==null)return;e.Failed=true;e.Owner.Call("OnMobileCombatFailure",id,reason);EndEvent(id,false);}
 static int checks;static void Check(bool b,string msg){checks++;if(!b)throw new Exception(msg);}
 Program(){instance=this;events["e"]=new Event{Id="e",Owner=new Plugin(),Combat=true,Members=new(){1}};}
 Record Add(BaseEntity entity,string kind,ulong source=0){var r=NewRecord(entity,"e",kind);r.SourceId=source;Attach(entity,r);return r;}
 static void NativeDeath(Program p,BaseEntity boss,int boxes){
  bool go=DeathPrefix(boss,out var scope);
  if(go){for(int n=0;n<boxes;n++){var c=new LockedByEntCrate();c.inventory.itemList.Add(new Item());p.OnEntitySpawned(c);}p.OnEntitySpawned(new HelicopterDebris());p.OnEntitySpawned(new FireBall());}
  DeathFinalizer(scope,null);
 }
 public static void Main(){
  foreach(var kind in new[]{"tank","heli"}){
   var p=new Program();var boss=new BaseEntity();var r=p.Add(boss,kind);p.Get("e").Bosses.Add(r.Id);int expected=kind=="tank"?3:4;
   p.Get("e").Owner.Action=(n,a)=>{if(n=="OnMobileBossDefeated")Check(p.CanComplete("e"),"defeat callback only after boss removed");};
   NativeDeath(p,boss,expected);Check(p.ledger.Entities.Values.Count(x=>x.Kind=="box")==expected,"exact native reward count");
   Check(p.ledger.Entities.Values.Where(Reward).All(x=>x.Members.SequenceEqual(new ulong[]{1})&&x.Expires==2200),"death snapshot and independent expiry");
   NativeDeath(p,boss,expected);Check(p.Get("e").Owner.Calls.Count(x=>x=="OnMobileBossDefeated")==1,"duplicate death cannot duplicate callback or boxes");
   Check(p.ledger.Entities.Values.Where(x=>x.Kind=="fire").All(x=>!p.LiveEmitter(x)),"death fire immediately loses damage authorization");p.timer.Drain();Check(p.ledger.Entities.Values.Where(x=>x.Kind=="fire").All(x=>p.Resolve(x)==null),"death fire clears through shared frame budget");
   var box=p.ledger.Entities.Values.First(x=>x.Kind=="box");var entity=(LootContainer)p.Resolve(box);var oldMember=new BasePlayer{userID=1};var stranger=new BasePlayer{userID=2};
   Check(p.Transfer(new Item{parent=entity.inventory},new ItemContainer{playerOwner=oldMember}),"old member can withdraw");
   var backpack=new ItemContainer{parent=new Item{parent=new ItemContainer{playerOwner=oldMember}}};
   Check(p.Transfer(new Item{parent=entity.inventory},backpack),"old member can withdraw directly into nested backpack");
   Check(!p.Transfer(new Item{parent=entity.inventory},new ItemContainer{playerOwner=stranger}),"new team cannot take old boxes");
   var strangerBackpack=new ItemContainer{parent=new Item{parent=new ItemContainer{playerOwner=stranger}}};
   Check(!p.Transfer(new Item{parent=entity.inventory},strangerBackpack),"new team nested backpack cannot take old boxes");
   Check(!p.Transfer(new Item{parent=entity.inventory},new ItemContainer{entityOwner=new BaseEntity()}),"world and entity containers cannot take event rewards");
   Check(!p.Transfer(new Item(),entity.inventory),"split or newly detached private item cannot deposit");
   clock=1100;p.UpdateEvent("e",new Vector3(),true,new ulong[]{2});Check(box.Members.SequenceEqual(new ulong[]{1}),"claim update preserves old loot snapshot");
   var empty=p.ledger.Entities.Values.Last(x=>x.Kind=="box");((LootContainer)p.Resolve(empty)).inventory.itemList.Clear();
   Check(p.CompleteEvent("e"),"completion succeeds");Check(box.Expires==2300&&empty.Expires==2200,"extend existing nonempty only");
   clock=1200;Check(p.CompleteEvent("e")&&box.Expires==2300,"repeat complete does not extend forever");
   Check(p.UpdateEvent("e",new Vector3(100),true,new ulong[]{3})&&p.Get("e").Members.Contains(2),"looting sync harmless no roster overwrite");
   p.EndEvent("e",false);Check(!entity.IsDestroyed,"ordinary end keeps unexpired rewards");
   p.EndEvent("e",true);Check(entity.IsDestroyed,"maintenance cleans historical rewards even absent active event");clock=1000;
  }
  {var p=new Program();var boss=new BaseEntity();var r=p.Add(boss,"heli");p.Get("e").Bosses.Add(r.Id);r.Downed=true;r.DownedAt=1000;var owner=p.Get("e").Owner;
   clock=1010;Check(!p.CheckCrashTimeout(r)&&p.Get("e")!=null,"normal native ten second crash not interrupted");
   clock=1060;Check(!p.CheckCrashTimeout(r),"60 second crash grace boundary inclusive");clock=1060.001;
   Check(p.CheckCrashTimeout(r)&&p.Get("e")==null&&boss.IsDestroyed,"overlong crash safely removes event");
   Check(owner.Calls.Count(x=>x=="OnMobileCombatFailure")==1&&owner.Calls.All(x=>x!="OnMobileBossDefeated")&&!p.ledger.Entities.Values.Any(Reward),"timeout never grants loot or victory");
   p.CheckCrashTimeout(r);Check(owner.Calls.Count(x=>x=="OnMobileCombatFailure")==1,"timeout retry cannot emit duplicate callback");
   r.Dead=true;Check(!p.CheckCrashTimeout(r),"already settled death cannot time out");clock=1000;
  }
  {var p=new Program();var boss=new BaseEntity();var r=p.Add(boss,"tank");p.Get("e").Bosses.Add(r.Id);NativeDeath(p,boss,2);Check(p.Get("e")==null,"wrong native count aborts completion");}
  {var p=new Program();var boss=new BaseEntity();var r=p.Add(boss,"heli");p.Get("e").Bosses.Add(r.Id);DeathPrefix(boss,out var scope);for(int n=0;n<4;n++)p.OnEntitySpawned(new LootContainer());DeathFinalizer(scope,null);Check(p.Get("e")==null,"empty native rewards fail closed");}
  {var p=new Program();var boss=new BaseEntity();var r=p.Add(boss,"tank");p.Get("e").Bosses.Add(r.Id);var member=new BasePlayer{userID=1};var outsider=new BasePlayer{userID=2};
   Check(p.Damage(boss,new HitInfo{Initiator=member}) is true,"member damages boss");Check(p.Damage(boss,new HitInfo{Initiator=outsider}) is false,"outsider cannot damage boss");member.transform.position=new Vector3(151);Check(p.Damage(boss,new HitInfo{Initiator=member}) is false,"outside fighter denied");
   member.transform.position=new Vector3();Check(p.Damage(outsider,new HitInfo{Initiator=boss}) is false,"boss cannot hurt spectator");Check(p.Damage(new BaseEntity(),new HitInfo{Initiator=boss}) is false,"boss cannot hurt buildings");Check(p.Damage(new BaseVehicle{OwnerID=1},new HitInfo{Initiator=boss}) is true,"participant vehicle admitted");
   var debris=new HelicopterDebris();var dr=p.Add(debris,"debris");dr.Expires=2200;Check(p.Damage(debris,new HitInfo{Initiator=member}) is false,"explosive or gun damage cannot harvest");Check(p.Damage(debris,new HitInfo{Initiator=member,WeaponPrefab=new BaseMelee()}) is true,"owned native melee harvest admitted");
   r.Downed=true;Check(p.HasPendingBossDeath("e"),"native falling helicopter gate exposed");p.UpdateEvent("e",new Vector3(),true,new ulong[]{2});Check(r.Members.SequenceEqual(new ulong[]{1}),"downed credit cannot transfer before impact");p.UpdateEvent("e",new Vector3(),true,new ulong[]{1});
   var npc=new ScientistNPC();p.RegisterNpc("e",npc);var fire=new FireBall();var fr=p.Add(fire,"fire",npc.net.ID.Value);fr.Expires=1012;
   Check(p.Damage(member,new HitInfo{Initiator=fire}) is true,"live NPC owned flame hurts participant");
   var flamethrower=new FlameThrower{Owner=npc};instance=p;
   npc.transform.position=new Vector3(151);Check(p.Damage(member,new HitInfo{Initiator=fire}) is false,"out-of-zone NPC cannot hurt players with existing fire");
   Check(!FlameTickPrefix(flamethrower,out _)&&!flamethrower.Burning&&fireScope==null,"out-of-zone flamethrower stops native emission");
   fireScope=new Record{EventId="e"};Check(p.Damage(member,new HitInfo{Initiator=npc}) is false,"out-of-zone direct NPC flame is blocked within source scope");
   npc.transform.position=new Vector3(150);Check(p.Damage(member,new HitInfo{Initiator=fire}) is true,"NPC at inclusive boundary can emit owned fire");
   Check(FlameTickPrefix(flamethrower,out _)&&fireScope?.EventId=="e","in-zone native flame scope restored");fireScope=null;
   npc.dead=true;Check(p.Damage(member,new HitInfo{Initiator=fire}) is false,"late flame after emitter death cannot hurt");p.ClearFire("e",npc.net.ID.Value);p.timer.Drain();Check(fire.IsDestroyed,"source death clears exactly own fire");
   int before=p.writes;p.UpdateEvent("e",new Vector3(2),true,new ulong[]{1});Check(p.writes==before,"unchanged roster movement no write");
  }
  {
   var p=new Program();var ev=p.Get("e");ev.Combat=false;Time.realtimeSinceStartup=100;
   var heli=new PatrolHelicopter();var r=p.Add(heli,"heli");ev.Bosses.Add(r.Id);var ai=new PatrolHelicopterAI{helicopterBase=heli};heli.Component=ai;
   ev.Bosses.Remove(r.Id);heli.transform.position=new Vector3(3000,0,3000);ai._lastPos=heli.transform.position;ai._lastMoveDir=ai.pushVec=new Vector3(1);ai.throttleSpeed=ai.moveSpeed=20;
   p.InitializeEscortPosition(ev,r,heli,ai,new Vector3(20,45,30));
   Check(heli.transform.position.x==20&&heli.transform.position.y==55&&heli.transform.position.z==30,"new escort initialized near requested formation rather than offshore");
   Check(Vector3.Distance(ai._lastPos,heli.transform.position)==0&&ai._lastMoveDir.sqrMagnitude==0&&ai.pushVec.sqrMagnitude==0&&ai.moveSpeed==0&&ai.throttleSpeed==0&&ai.anim.updates==1,"spawn rebases movement and animation caches once");
   ev.Bosses.Add(r.Id);p.TickEscort(ev,r,heli,ai);var orbit=p.escorts[r.Id];
   bool rejected=false;try{p.InitializeEscortPosition(ev,r,heli,ai,new Vector3(999));}catch(InvalidOperationException){rejected=true;}Check(rejected&&heli.transform.position.x==20,"existing flight cannot be reinitialized");
   Check(ai._currentState==PatrolHelicopterAI.aiState.ORBIT&&ai.exits==1&&orbit.Controlled,"patrol enters native orbit once");
   Check(ai.maxSpeed==18&&ai.maxRotationSpeed==1.5f&&ai.courseAdjustLerpTime==3&&ai.windForce==0,"bounded native flight parameters");
   var first=orbit.Target;Time.realtimeSinceStartup=100.5f;p.TickEscort(ev,r,heli,ai);
   Check(Vector3.Distance(first,orbit.Target)>4&&ai.exits==1,"stationary convoy gets advancing orbit without repeated resets");
   Check(MathF.Abs(MathF.Sqrt(orbit.Target.x*orbit.Target.x+orbit.Target.z*orbit.Target.z)-45)<.001f,"45m patrol radius");
   ev.Center=new Vector3(100,0,0);Time.realtimeSinceStartup=101;p.TickEscort(ev,r,heli,ai);Check(MathF.Abs(orbit.Center.x-6)<.001f,"moving center limited to 12m per second");
   Time.realtimeSinceStartup=201;p.TickEscort(ev,r,heli,ai);Check(MathF.Abs(orbit.Center.x-18)<.001f,"stalled tick cannot teleport center");
   var h2=new PatrolHelicopter();var r2=p.Add(h2,"heli");var ai2=new PatrolHelicopterAI{helicopterBase=h2};p.InitializeEscortPosition(ev,r2,h2,ai2,new Vector3(-20,45,30));Check(h2.transform.position.y==63,"second new escort begins eight metres higher");ev.Bosses.Add(r2.Id);p.TickEscort(ev,r2,h2,ai2);var o2=p.escorts[r2.Id];
   Check(o2.Slot==1&&MathF.Abs(o2.Angle-MathF.PI)<.001f&&o2.Target.y-orbit.Target.y==8,"second escort starts opposite phase and eight metres higher");
   var destination=new Vector3(999);DestinationPrefix(ai,ref destination);Check(Vector3.Distance(destination,orbit.Target)<.001f&&!EscortOrbitPrefix(ai),"own patrol replaces native destination and orbit auto-break");
   var foreign=new PatrolHelicopterAI{helicopterBase=new PatrolHelicopter()};destination=new Vector3(999);DestinationPrefix(foreign,ref destination);Check(destination.x==999&&EscortOrbitPrefix(foreign),"unrelated helicopter untouched");
   p.UpdateEvent("e",ev.Center,true,new ulong[]{1});Check(!orbit.Controlled&&ai.maxSpeed==25,"first claim synchronously restores native flight before damage");ai._currentState=PatrolHelicopterAI.aiState.STRAFE;int exits=ai.exits;p.TickEscort(ev,r,heli,ai);
   Check(!orbit.Controlled&&ai.maxSpeed==25&&ai.maxRotationSpeed==90&&ai.courseAdjustLerpTime==2&&ai.windForce==5&&ai.exits==exits,"battle restores original flight without resetting native combat");
   ai.maxRotationSpeed=120;p.TickEscort(ev,r,heli,ai);Check(ai.maxRotationSpeed==120&&EscortOrbitPrefix(ai),"repeated battle tick does not overwrite native modifiers");
   heli.transform.position=ev.Center+new Vector3(201);p.TickEscort(ev,r,heli,ai);exits=ai.exits;p.TickEscort(ev,r,heli,ai);Check(ai._currentState==PatrolHelicopterAI.aiState.MOVE&&ai.exits==exits,"200m boundary returns without repeated state resets");
   r.Downed=true;ai._currentState=PatrolHelicopterAI.aiState.DEATH;destination=new Vector3(999);DestinationPrefix(ai,ref destination);p.TickEscort(ev,r,heli,ai);Check(destination.x==999&&ai.exits==exits&&EscortOrbitPrefix(ai),"downed native crash never overridden");
  }
  {
   var p=new Program();var ev=p.Get("e");ev.Combat=false;ev.Members.Clear();var tank=new BradleyAPC();p.Add(tank,"tank");var player=new BasePlayer{userID=1};var hit=new HitInfo{Initiator=player};
   Check(!TankAttackPrefix(tank,hit)&&!ev.Combat,"failed safe dismount blocks native tank hurt and retaliation");
   int calls=ev.Owner.Calls.Count;player.transform.position=new Vector3(101);Check(!TankAttackPrefix(tank,hit)&&ev.Owner.Calls.Count==calls,"tank first hit beyond 100m cannot claim");
   tank.transform.position=new Vector3(100);player.transform.position=new Vector3(151);Check(!TankAttackPrefix(tank,hit)&&ev.Owner.Calls.Count==calls,"tank within reach but fighter beyond 150m cannot claim");
   player.transform.position=tank.transform.position=new Vector3();p.healthy=false;Check(!TankAttackPrefix(tank,hit)&&ev.Owner.Calls.Count==calls,"unready integration rejects before owner mutation");p.healthy=true;
   ev.Owner.Action=(n,a)=>{if(n=="TryClaimMobileEvent"&&((HitInfo)a[3]).Amount>0)p.UpdateEvent("e",ev.Center,true,new ulong[]{1});};
   hit.Amount=0;Check(p.Damage(tank,hit) is false&&!ev.Combat,"late post-armour hook cannot satisfy owner positive-hit contract");hit.Amount=20;
   Check(TankAttackPrefix(tank,hit)&&ev.Combat,"native OnAttacked entry claims before armour and PVE hooks");calls=ev.Owner.Calls.Count;hit.Amount=0; // Native Bradley armour may erase bullet damage after the early prefix.
   Check(TankAttackPrefix(tank,hit)&&p.Damage(tank,hit) is true&&ev.Owner.Calls.Count==calls,"nested Hurt and downstream damage hooks cannot claim twice");
   Check(!TankAttackPrefix(tank,new HitInfo{Initiator=new BasePlayer{userID=2}}),"claimed tank denies outsider native hit");
   Check(!TankAttackPrefix(tank,new HitInfo{Initiator=new ScientistNPC{userID=1}}),"NPC cannot impersonate claimant");
   Check(TankAttackPrefix(new BradleyAPC(),hit),"native non-event Bradley remains untouched");
   ev.Combat=false;ev.Members.Clear();hit.Amount=20;Check(TankAttackPrefix(tank,hit)&&ev.Combat,"direct native Hurt entry also claims without OnAttacked");
  }
  LifecycleHarness.Run();
  {
   var p=new Program();ScientistNPC emitter=null;
   for(int i=0;i<100000;i++){emitter=new ScientistNPC();p.RegisterNpc("e",emitter);}
   var source=p.Source(emitter);Check(source!=null&&source.Kind=="npc"&&source.Id==emitter.net.ID.Value,"registered NPC exposes one cached source record");
   for(int i=0;i<100;i++){p.Source(emitter);p.LiveEmitter(source);}
   long allocated=GC.GetAllocatedBytesForCurrentThread();bool exact=true;
   for(int i=0;i<10000;i++)exact &= ReferenceEquals(p.Source(emitter),source)&&p.LiveEmitter(source);
   long used=GC.GetAllocatedBytesForCurrentThread()-allocated;Check(exact&&used==0,"10000 exact source/emitter queries beside 100000 NPCs allocate no source records or LINQ iterators; allocated="+used+" exact="+exact);
   var oldId=emitter.net.ID.Value;var replacement=new ScientistNPC();replacement.net.ID.Value=oldId;Check(p.RegisterNpc("e",replacement)&&p.Source(emitter)==null&&p.LiveEmitter(source),"same-ID replacement retires prior exact NPC registration");
   p.ForgetNpc(emitter);Check(p.LiveEmitter(source),"late old-object removal cannot evict replacement");
   replacement.net.ID.Value++;Check(!p.LiveEmitter(source),"changed network identity cannot emit through stale index");replacement.net.ID.Value=oldId;
   p.events["other"]=new Event{Id="other",Owner=new Plugin(),Combat=true};p.RegisterNpc("other",replacement);Check(!p.LiveEmitter(source)&&p.Source(replacement).EventId=="other","event reassignment cannot authorize previous event fire");
   p.ForgetNpc(replacement);Check(p.Source(replacement)==null&&!p.npcById.ContainsKey(oldId),"explicit removal clears both exact-object and network indexes");
   var cycle=new BaseEntity();cycle.creatorEntity=cycle;Check(p.Source(cycle)==null,"self-creating foreign entity terminates lookup");
   var invalid=new ScientistNPC();invalid.net.ID.Value=0;Check(!p.RegisterNpc("e",invalid),"zero network identity is not registered");
   p.EndEvent("e",true);p.EndEvent("other",true);Check(p.npcs.Count==0&&p.npcById.Count==0,"maintenance clears all NPC source registrations");
  }
  {
   var p=new Program();var heli=new PatrolHelicopter();var record=p.Add(heli,"heli");var ai=new PatrolHelicopterAI{helicopterBase=heli};heli.Component=ai;
   var left=new HelicopterTurret{_heliAI=ai};ai.leftGun=left;var outsider=new BasePlayer{userID=2};var member=new BasePlayer{userID=1};
   p.ledger.Entities=null;Check(p.OnHelicopterTarget(left,outsider) is true&&p.OnHelicopterTarget(left,member)==null,"turret protection resolves exact native owner without visiting entity ledger");
   p.Get("e").Members=new HashSet<ulong>{2};Check(p.OnHelicopterTarget(left,member) is true&&p.OnHelicopterTarget(left,outsider)==null,"turret reads current roster after ownership handoff");
   var next=new HelicopterTurret{_heliAI=ai};ai.leftGun=next;Check(p.OnHelicopterTarget(left,member)==null&&p.OnHelicopterTarget(next,member) is true,"replaced native gun is immediately checked without a cache refresh gap");
   Check(p.OnHelicopterTarget(new HelicopterTurret(),member)==null,"unrelated native turret is ignored");
   record.Kind="tank";Check(p.OnHelicopterTarget(next,member)==null,"non-helicopter record cannot capture turret targeting");
   p.ledger.Entities=new Dictionary<ulong,Record>{{record.Id,record}};Check(!p.LiveEmitter(new Record{EventId="other",SourceId=record.Id}),"a reused boss ID cannot authorize another event source");
  }
  {
   var p=new Program();var boss=new BaseEntity();var record=p.Add(boss,"tank");p.Get("e").Bosses.Add(record.Id);var owner=p.Get("e").Owner;p.healthy=false;
   NativeDeath(p,boss,3);Check(p.Get("e")==null&&p.ledger.Entities.Values.All(x=>!Reward(x))&&owner.Calls.Contains("OnMobileCombatFailure")&&!owner.Calls.Contains("OnMobileBossDefeated"),"failed durable death intent blocks native output and reports failure");
   p=new Program();boss=new BaseEntity();record=p.Add(boss,"tank");p.Get("e").Bosses.Add(record.Id);owner=p.Get("e").Owner;p.failBatch=true;
   NativeDeath(p,boss,3);Check(p.Get("e")==null&&!owner.Calls.Contains("OnMobileBossDefeated")&&owner.Calls.Contains("OnMobileCombatFailure"),"failed reward ownership batch never reports successful boss completion");
  }
  {
   var p=new Program();p.events["other"]=new Event{Id="other",Owner=new Plugin(),Combat=true};
   for(ulong i=1000000;i<1100000;i++)p.TrackCombatRecord(new Record{Id=i,EventId="other",Kind="box"});
   var local=p.Add(new LootContainer(),"box");local.Expires=2200;p.indexVisits=0;
   Check(p.CombatRecords("e").Single()==local&&p.indexVisits==1,"local query visits one indexed record beside 100000 foreign records");
   var first=new FireBall();var firstRecord=p.Add(first,"fire",1);var second=new FireBall();p.Add(second,"projectile",2);var marker=new MapMarker();p.Add(marker,"marker",1);p.indexVisits=0;p.ClearFire("e",1);p.timer.Drain();
   Check(first.IsDestroyed&&!second.IsDestroyed&&!marker.IsDestroyed&&p.indexVisits==0,"source cleanup uses its direct bucket without scanning event or history");
   var mixed=new Program();var mixedNpc=new ScientistNPC();mixed.RegisterNpc("e",mixedNpc);var freshFire=new FireBall();var freshRecord=mixed.Add(freshFire,"fire",mixedNpc.net.ID.Value);var staleFire=new FireBall();var staleRecord=mixed.Add(staleFire,"fire",mixedNpc.net.ID.Value);mixed.Get("e").FireEpoch=1;freshRecord.FireEpoch=1;staleRecord.FireEpoch=0;mixed.RebuildCombatIndexes();mixed.ClearFire("e",mixedNpc.net.ID.Value);mixed.timer.Drain();Check(!freshFire.IsDestroyed&&staleFire.IsDestroyed&&mixed.fireClearQueue.Count==0,"reindexed mixed-generation bucket rotates a live head and still removes revoked later fire");
   p.RemoveCombatRecord(firstRecord.Id);Check(p.CombatRecords("e",true).Count()==1,"removal retires fire candidate immediately");
   var oldNpc=new ScientistNPC();var otherNpc=new ScientistNPC();p.RegisterNpc("e",oldNpc);p.RegisterNpc("other",otherNpc);p.indexVisits=0;
   Check(p.EndEvent("e",false)&&p.indexVisits==3&&p.ledger.Entities.Count==100001&&p.CombatRecords("e").Single()==local,"ordinary end visits current records and keeps independent unexpired reward");
   Check(p.Source(oldNpc)==null&&p.Source(otherNpc)!=null&&!p.eventNpcs.ContainsKey("e")&&p.eventNpcs["other"].Count==1,"event cleanup removes only its NPC source set");
   p.indexVisits=0;p.EndEvent("e",true);Check(p.indexVisits==1&&!p.eventEntityIds.ContainsKey("e")&&!p.eventFireIds.ContainsKey("e"),"maintenance can later clean retained reward after event registration ended");
   var replacement=new Record{Id=1000000,EventId="next",Kind="fire"};p.TrackCombatRecord(replacement);p.indexVisits=0;
   Check(p.CombatRecords("next",true).Single()==replacement&&p.indexVisits==1&&p.CombatRecords("other").Count()==99999,"same-ID replacement moves exact event and kind indexes");
   p.RebuildCombatIndexes();Check(p.CombatRecords("other").Count()==99999&&p.CombatRecords("next",true).Single()==replacement,"cold rebuild reconstructs precise event views");
   p.RemoveCombatRecord(replacement.Id);Check(!p.eventEntityIds.ContainsKey("next")&&!p.eventFireIds.ContainsKey("next"),"last indexed record retires empty event buckets");
   p.ClearCombatRecords();Check(p.ledger.Entities.Count==0&&p.eventEntityIds.Count==0&&p.eventFireIds.Count==0,"global maintenance clears ledger and both entity views together");
  }
  {
   var p=new Program();clock=1000;
   for(ulong id=3000000;id<3100000;id++)p.TrackCombatRecord(new Record{Id=id,EventId="future",Kind="box",Expires=2000});
   p.ScheduleExpiry();Check(p.timer.Jobs.Count==0&&p.entityDeadlines.Count==100000,"100000 future deadlines create no due work or complete-ledger array");
   var killed=new Dictionary<int,int>();for(int i=0;i<100;i++){var entity=new LootContainer();var record=p.Add(entity,"box");record.Expires=999;p.IndexEntityDeadline(record);entity.KillAction=()=>{killed[Time.frameCount]=killed.TryGetValue(Time.frameCount,out var old)?old+1:1;p.OnEntityKill(entity);};}
   p.ScheduleExpiry();p.ScheduleExpiry();Check(p.timer.Jobs.Count==1,"expiry schedules one continuation for all due entities");Time.frameCount++;RewardFrameBudget.TryTake(Time.frameCount);p.timer.Step(false);
   Check(killed.Count==0&&p.timer.Jobs.Count==1,"other plugin's shared slot postpones native destruction without losing work");p.timer.Step(false);Check(killed.Count==0,"same-frame callback cannot renew expiry budget");p.timer.Drain();
   Check(killed.Values.Sum()==100&&killed.Values.All(value=>value<=1)&&p.ledger.Entities.Count==100000&&p.entityDeadlines.Count==100000,"100 due crates clean at most one per shared frame and preserve all future records");
   Check(p.historyDeadlineByEntity.Count==100&&p.historyDeadlines.Count==100,"each destroyed entity retains one indexed late-source deadline");
   clock=1090;p.ScheduleExpiry();Check(p.timer.Jobs.Count==0,"90 second history boundary remains inclusive");clock=1090.001;p.ScheduleExpiry();p.timer.Drain();Check(p.history.Count==0&&p.historyEntities.Count==0&&p.historyDeadlines.Count==0&&p.historyDeadlineByEntity.Count==0,"history cleanup releases exact dead references after original retention");clock=1000;
  }
  {
   var p=new Program();var entity=new LootContainer();var record=p.Add(entity,"box");record.Expires=999;p.IndexEntityDeadline(record);p.ScheduleExpiry();record.Expires=1200;p.SaveCombatRecords(new[]{record});p.timer.Drain();
   Check(!entity.IsDestroyed&&p.entityDeadlineById[record.Id].At==1200,"extended reward deadline invalidates queued old expiration before destruction");clock=1200;p.ScheduleExpiry();p.timer.Drain();Check(entity.IsDestroyed,"entity expiry uses inclusive deadline");clock=1000;
   p=new Program();entity=new LootContainer();record=p.Add(entity,"box");record.Expires=999;p.IndexEntityDeadline(record);p.ScheduleExpiry();var newer=new Record{Id=record.Id,Kind="box",EventId="new",Expires=2000};p.TrackCombatRecord(newer);p.escorts[record.Id]=new Escort();int writes=p.writes;entity.IsDestroyed=true;p.OnEntityKill(entity);p.timer.Drain();
   Check(ReferenceEquals(p.ledger.Entities[record.Id],newer)&&p.entityDeadlineById[record.Id].At==2000&&p.escorts.ContainsKey(record.Id)&&p.writes==writes,"late old-object kill cannot erase replacement record, deadline, escort or append its tombstone");
   p=new Program();clock=1;for(int i=0;i<1000;i++){var retained=new BaseEntity();p.Add(retained,"marker");retained.IsDestroyed=true;p.OnEntityKill(retained);}clock=1000;p.ScheduleExpiry();int frames=0;
   while(p.timer.Jobs.Count>0){int before=p.history.Count;p.timer.Step();Check(before-p.history.Count<=128,"history cleanup stays within 128 cheap operations per frame");frames++;}
   Check(p.history.Count==0&&frames>=8,"large historical cleanup continues across bounded slices");
   p=new Program();entity=new LootContainer();record=p.Add(entity,"box");record.Expires=999;p.IndexEntityDeadline(record);p.ScheduleExpiry();p.expiryStopped=true;p.timer.Drain();Check(!entity.IsDestroyed&&p.ledger.Entities.ContainsKey(record.Id),"stopped/unloaded continuation cannot touch entities");
   p=new Program();var npc=new ScientistNPC();p.RegisterNpc("e",npc);var fire=new FireBall();var flame=p.Add(fire,"fire",npc.net.ID.Value);flame.Expires=999;p.IndexEntityDeadline(flame);Check(!p.LiveEmitter(flame)&&p.Damage(new BasePlayer{userID=1},new HitInfo{Initiator=fire}) is false,"expired fire cannot keep damaging players while native removal awaits frame budget");
  }
  {
   var p=new Program();p.TrackCombatRecord(new Record{Id=6000000,EventId="bad-clock",Kind="fire",Expires=double.NaN});p.TrackCombatRecord(new Record{Id=6000001,EventId="due",Kind="fire",Expires=999});p.ScheduleExpiry();p.timer.Drain();Check(p.ledger.Entities.ContainsKey(6000000)&&!p.ledger.Entities.ContainsKey(6000001),"nonfinite transient expiry cannot block the ordered queue");
   p=new Program();clock=1;for(int i=0;i<50;i++){var dead=new BaseEntity();p.Add(dead,"marker");dead.IsDestroyed=true;p.OnEntityKill(dead);}clock=1000;
   var slow=new LootContainer();var record=p.Add(slow,"box");record.Expires=999;p.IndexEntityDeadline(record);slow.KillAction=()=>{System.Threading.Thread.Sleep(4);p.OnEntityKill(slow);};p.ScheduleExpiry();int before=0,after=0;
   while(!slow.IsDestroyed&&p.timer.Jobs.Count>0){before=p.history.Count;p.timer.Step();after=p.history.Count;}
   Check(slow.IsDestroyed&&before-after<=32&&p.expiryMaxMs>=2,"slow native removal yields before the second history phase and records actual maximum slice");
   var request=new ConsoleSystem.Arg{Connection=new object()};p.ExpiryPerformance(request);Check(request.Reply==null,"client cannot read server-only performance command");request.Connection=null;p.ExpiryPerformance(request);Check(request.Reply.Contains("maxExpirySliceMs=")&&request.Reply.Contains("deadlines="),"server-only diagnostics report queue and measured slice cost");p.timer.Drain();
   p=new Program();var failedEntity=new LootContainer();var failedRecord=p.Add(failedEntity,"box");failedRecord.Expires=999;p.IndexEntityDeadline(failedRecord);failedEntity.KillAction=()=>throw new InvalidOperationException("simulated native removal failure");p.ScheduleExpiry();p.timer.Drain();Check(p.expiryStopped&&!p.healthy&&p.ledger.Entities.ContainsKey(failedRecord.Id)&&p.timer.Jobs.Count==0,"native cleanup exception stops work without dropping ownership proof or retrying indefinitely");
   p=new Program();var oldBoss=new BaseEntity();record=p.Add(oldBoss,"tank");p.Get("e").Bosses.Add(record.Id);var replacement=new Record{Id=record.Id,Kind="tank",EventId="e"};p.TrackCombatRecord(replacement);p.OnEntityKill(oldBoss);Check(p.Get("e")!=null&&ReferenceEquals(p.ledger.Entities[record.Id],replacement),"late old boss hook cannot fail the replacement's active event");
  }
  {
   var p=new Program();var missing=new BaseEntity();var record=p.Add(missing,"fire");missing.IsDestroyed=true;p.world.Remove(record.Id);p.EndEvent("e",true);Check(p.historyDeadlines.Count==1,"end schedules exact old-source retention after confirmed native destruction");clock=1090.001;p.ScheduleExpiry();p.timer.Drain();Check(p.history.Count==0&&p.historyEntities.Count==0,"destroyed native entity cannot leak old history indefinitely");clock=1000;
  }
  Console.WriteLine("PASS: "+checks+" production combat/settlement handler checks; Unity physics and native HP/death remain game acceptance.");
 }
'''


LIFECYCLE = r"""
class LifecycleHarness {
 void PrintError(string message){}
 const string PatchId="test";
 bool healthy=true,initialized,patched;
 class Settings {public bool Enabled=true;}
 Settings settings=new();
 Plugin TruePVE=new(),PreventLooting,BetterLoot=new();
 class Harmony {public int removals;public void UnpatchAll(string id){removals++;}}
 Harmony harmony;
 class Event {public string Id;public Plugin Owner;}
 class Ledger {public Dictionary<ulong,BaseEntity> Entities=new();}
 Ledger ledger=new();Dictionary<string,Event> events=new();
 Queue<Action> callbacks=new();int installs;Plugin lastPatched;bool failInstall;
 void NextTick(Action a)=>callbacks.Enqueue(a);
 void Drain(){while(callbacks.Count>0)callbacks.Dequeue()();}
 bool BetterLootingReady()=>true;
 bool InstallPatches(){installs++;lastPatched=PreventLooting;harmony??=new();return !failInstall;}
 bool Save(bool force=false)=>healthy;
 bool BeginCombatRemovals()=>true;void EndCombatRemovals(bool owner){}
 void ClearCombatRecords()=>ledger.Entities.Clear();
 bool DrainCombatMaintenance(){foreach(var entity in ledger.Entities.Values.ToArray())entity.Kill();ClearCombatRecords();return true;}
 BaseEntity Resolve(BaseEntity e)=>e;
 void EndEvent(string id,bool maintenance)=>events.Remove(id);
 static void Check(bool condition,string label){if(!condition)throw new Exception(label);Console.WriteLine("PASS lifecycle "+label);}
 public static void Run(){
  var p=new LifecycleHarness();p.RestoreProtection();Check(!p.IsReady()&&p.installs==0,"no patches before initialization");
  p.initialized=true;p.RestoreProtection();Check(!p.IsReady()&&p.installs==0,"missing dependency remains closed without poisoning storage health");
  p.PreventLooting=new Plugin{Name="PreventLooting"};p.OnPluginLoaded(p.PreventLooting);Check(p.installs==0,"dependency repair waits until next tick");p.Drain();Check(p.IsReady()&&p.installs==1,"late dependency restores healthy startup");
  var old=p.PreventLooting;var entity=new BaseEntity();p.ledger.Entities[1]=entity;var owner=new Plugin();p.events["old"]=new Event{Id="old",Owner=owner};
  p.OnPluginUnloaded(old);Check(!p.IsReady()&&p.healthy&&p.events.Count==0&&entity.IsDestroyed&&p.ledger.Entities.Count==0,"dependency unload tears down events but retains storage health");
  Check(owner.Calls.Contains("OnMobileCombatFailure"),"event owner notified of lost protection");
  p.PreventLooting=new Plugin{Name="PreventLooting"};p.OnPluginLoaded(p.PreventLooting);p.Drain();Check(p.IsReady()&&ReferenceEquals(p.lastPatched,p.PreventLooting)&&!ReferenceEquals(p.lastPatched,old)&&p.harmony.removals==1,"reload patches replacement dependency after removing old patches");
  p.OnPluginLoaded(p.PreventLooting);p.Drain();Check(p.harmony.removals==2,"repeated dependency callback removes previous patch set");
  int before=p.installs;p.healthy=false;p.OnPluginLoaded(p.PreventLooting);p.Drain();Check(!p.IsReady()&&p.installs==before&&!p.healthy,"storage failure never revived by dependency load");
  p=new LifecycleHarness{initialized=true,PreventLooting=new Plugin{Name="PreventLooting"},failInstall=true};p.RestoreProtection();Check(!p.IsReady()&&p.healthy,"patch failure distinct from storage health");p.failInstall=false;p.RestoreProtection();Check(p.IsReady(),"retry repairs transient patch failure");
  p=new LifecycleHarness{ledger=null};p.OnPluginUnloaded(p.BetterLoot);Check(!p.IsReady(),"dependency unload before ledger initialization does not throw");
 }
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/MobileEventCombat.cs').read_text()
    spawn = member(source, 'SpawnHeli')
    assert spawn.index('ai.hasInterestZone = true') < spawn.index('heli.Spawn()') < spawn.index('InitializeEscortPosition(') < spawn.index('TickEscort(')
    assert 'InitializeEscortPosition(' not in member(source, 'TickEscort')
    names = ['TankAttackPrefix', 'InitializeEscortPosition', 'Escort', 'AdvanceEscort', 'RestoreEscort', 'TickEscort', 'DestinationPrefix', 'EscortOrbitPrefix', 'Event', 'NpcSource', 'Record', 'Ledger', 'Rules', 'DeathState', 'Reward', 'Boss',
             'CompleteEvent', 'EndEvent', 'ClearFire', 'LiveEmitter', 'Damage', 'OnEntitySpawned',
             'Transient', 'FinalizeDeath', 'DeathPrefix', 'DeathFinalizer', 'UpdateEvent', 'CanComplete', 'HasPendingBossDeath', 'CheckCrashTimeout', 'Transfer', 'Container', 'OwnsIndexedContainer', 'ForgetContainers', 'IndexContainers', 'ContainerEntity', 'Source', 'FlameTickPrefix', 'RegisterNpc', 'ForgetNpc', 'OnHelicopterTarget', 'OnEntityKill']
    indexes=source.split('// BEGIN COMBAT EVENT INDEXES')[1].split('// END COMBAT EVENT INDEXES')[0].replace('foreach (ulong id in ids)\n            {', 'foreach (ulong id in ids)\n            { indexVisits++;')
    expiry=source.split('// BEGIN COMBAT EXPIRY WORK')[1].split('// END COMBAT EXPIRY WORK')[0].replace('[ConsoleCommand("mobilecombat.perf")]', '')+(ROOT/'src/shared/RewardFrameBudget.cs').read_text()
    cleanup=source.split('// BEGIN COMBAT CLEANUP WORK')[1].split('// END COMBAT CLEANUP WORK')[0]
    cleanup=cleanup.replace(member(source,'CleanupMapMatches'), 'private bool CleanupMapMatches()=>true;')
    cleanup=cleanup.replace('BaseNetworkable.serverEntities.Find(new NetworkableId(captured.Id)) as BaseEntity','world.GetValueOrDefault(captured.Id)')
    code = STUBS + indexes + expiry + cleanup + '\n'.join(member(source, name) for name in names) + member(source, 'CurrentRecordEvent') + '\n}'
    code += LIFECYCLE + '\n'.join(member(source, name) for name in ['RestoreProtection', 'OnPluginLoaded', 'OnPluginUnloaded', 'IsReady']) + '\n}'
    with tempfile.TemporaryDirectory(prefix='mobile-combat-test-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(code)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><NoWarn>0649</NoWarn></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True, env={**os.environ,'DOTNET_TieredCompilation':'0'})


if __name__ == '__main__':
    main()
