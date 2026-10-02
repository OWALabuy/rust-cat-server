#!/usr/bin/env python3
"""Exercise actual prototype rules, command gates and entity lifecycle with stand-ins.

Does not load Unity/Carbon, spawn live entities or prove client rendering/physics.
Native API compatibility is checked separately by compile-monument-events.py.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SOURCE = (ROOT / 'src/plugins/MeteorShowerPrototype.cs').read_text()


def extract(pattern):
    match = re.search(pattern, SOURCE, re.M)
    if not match:
        raise ValueError(pattern)
    opening = SOURCE.index('{', match.start())
    end, depth = opening + 1, 1
    while depth:
        depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
        end += 1
    return SOURCE[match.start():end]


PARTS = [extract(r'^        public static class Rules'),
         extract(r'^        private sealed class Settings'),
         extract(r'^        private sealed class Node'),
         extract(r'^        private sealed class Charge'),
         extract(r'^        public sealed class Stock'),
         extract(r'^        private sealed class Actor'),
         extract(r'^        private sealed class Receipt'),
         extract(r'^        private sealed class Audit'),
         extract(r'^        private struct Delivery')]
for name in ('OnServerInitialized', 'Patch', 'Unload', 'Sweep', 'OnEntityKill', 'RemoveNode',
             'OreAttackPrefix', 'RecordHit', 'StickPrefix', 'ExplodePrefix', 'Prefab', 'Manage',
             'SpawnCommand', 'SpawnAt', 'NearCommand', 'PointCommand', 'StatusCommand', 'SetScale',
             'LoadAudit', 'SaveAudit', 'TrackActor', 'ObserveActor', 'ActorFor', 'OnPlayerDisconnected', 'OnPlayerDeath',
             'OnEntitySpawned', 'DeliveryPosition', 'ReleaseReservation', 'RetireCharge', 'DeliverAudited', 'DeliverItems',
             'Settle', 'UpdateWear', 'ApplyWearFraction', 'ReattachAfterWear', 'CompleteNode', 'LootRefreshPrefix', 'ShouldBLPopulate_Container', 'LootReady', 'CreateRewardCrate', 'RemoveCrate'):
    PARTS.append(extract(r'^        private (?:static )?[^\n]+\b' + name + r'\('))
# Expression-bodied helpers have no brace block.
for name in ('Find', 'Number', 'MarkerPrefix'):
    PARTS.append(re.search(r'^        private (?:static )?[^\n]+\b' + name + r'\([^;]+;', SOURCE, re.M).group())

STUBS = r'''
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using HarmonyLib;
using UnityEngine;
using Oxide.Core;
using Oxide.Core.Plugins;
namespace Oxide.Core.Plugins { class Plugin {public bool IsLoaded=true;public static bool Initialized=true;} }
namespace Oxide.Core { static class Interface { public static Host Oxide=new Host();public class Host {public Store DataFileSystem=new Store();} public class Store {public object Value;public bool FailRead,FailWrite;public int Writes;public T ReadObject<T>(string name) {if(FailRead)throw new Exception("read failed");return Value==null?default(T):(T)Value;}public void WriteObject<T>(string name,T value) {Writes++;if(FailWrite)throw new Exception("write failed");Value=value;}}} }
namespace Newtonsoft.Json { class JsonPropertyAttribute : Attribute { public JsonPropertyAttribute(string s) {} } }
namespace HarmonyLib {
 class HarmonyMethod {public HarmonyMethod(Type t,string name) {}}
 class Harmony {
  public static int Active, Calls, FailAt;
  public Harmony(string id) {}
  public void Patch(MethodInfo m,HarmonyMethod prefix) {Calls++;if(Calls==FailAt)throw new Exception("partial patch failure");Active++;}
  public void UnpatchAll(string id) {Active=0;}
 }
 static class AccessTools {public static MethodInfo Method(Type t,string name,Type[] args) => t.GetMethod(name, BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,args,null);}
}
namespace UnityEngine {
 struct Vector3 {
  public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}
  public static Vector3 zero => new Vector3();public static Vector3 down => new Vector3(0,-1,0);
  public static Vector3 one => new Vector3(1,1,1);public static Vector3 up => new Vector3(0,1,0);
  public float sqrMagnitude=>x*x+y*y+z*z;public float magnitude=>(float)Math.Sqrt(sqrMagnitude);public Vector3 normalized=>magnitude==0?zero:this*(1/magnitude);
  public static Vector3 operator -(Vector3 a)=>new Vector3(-a.x,-a.y,-a.z);public static Vector3 operator -(Vector3 a,Vector3 b)=>a+(-b);
  public static Vector3 operator +(Vector3 a,Vector3 b)=>new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);
  public static bool operator ==(Vector3 a,Vector3 b)=>a.x==b.x&&a.y==b.y&&a.z==b.z;public static bool operator !=(Vector3 a,Vector3 b)=>!(a==b);
  public override bool Equals(object other)=>other is Vector3 v && this==v;public override int GetHashCode()=>x.GetHashCode();
  public static Vector3 operator *(Vector3 a,float b) => new Vector3(a.x*b,a.y*b,a.z*b);
 }
 struct Quaternion { public static Quaternion identity => new Quaternion();public static Quaternion LookRotation(Vector3 n,Vector3 up)=>new Quaternion(); }
 class Transform {public Vector3 localScale=Vector3.one,position;public Quaternion rotation;public Vector3 forward=>new Vector3(0,0,1);public Vector3 up=>Vector3.up;}
 struct Bounds {public Vector3 center,size;}
 struct Ray {public Vector3 origin,direction;public Ray(Vector3 o,Vector3 d){origin=o;direction=d;}}
 class Collider {public bool enabled=true,isTrigger=false;public Bounds bounds=new Bounds{size=new Vector3(10,10,10)};}
 class MeshCollider : Collider {public Vector3 Surface=new Vector3(1,1,1);public bool HasSurface=true;public bool Raycast(Ray ray,out RaycastHit hit,float length){hit=new RaycastHit{point=Surface,normal=Vector3.up};return HasSurface;}}
 static class LayerMask {public static int GetMask(params string[] s)=>0;}
 struct RaycastHit {public Vector3 point,normal;}
 enum QueryTriggerInteraction {Ignore}
 static class Physics {public static bool Raycast(Vector3 a,Vector3 b,out RaycastHit h,float d,int l,QueryTriggerInteraction q){h=new RaycastHit();return false;}public static void SyncTransforms() {}}
 static class Time {public static float realtimeSinceStartup;}
}
namespace Rust {class DamageTypeEntry {}}
static class WaterSystem {public static float OceanLevel=0;}
class TerrainPath {public List<object> Monuments=new List<object>();}
class Net {public Ident ID=new Ident();}class Ident {private static ulong serial;public ulong Value=++serial;}
static class TerrainMeta {public static Height HeightMap=new Height();public class Height {public float GetHeight(Vector3 point)=>point.y;}}
class BaseNetworkable {
 public bool IsDestroyed;public int Kills;public Net net=new Net();
 public virtual void Kill() {if(!IsDestroyed){Kills++;IsDestroyed=true;MeteorShowerPrototype.Events.Add("kill:"+Name);}}
 public string Name="entity";
}
class BaseEntity : BaseNetworkable {
 public enum FlagsUpdateMode {SendNetworkUpdate}
 public ulong OwnerID;
 public BaseEntity Parent; public string PrefabName;public bool enableSaving=true,networkEntityScale;public Transform transform=new Transform();
 public virtual void Spawn() {} public BaseEntity GetParentEntity()=>Parent;public void SendNetworkUpdateImmediate() {MeteorShowerPrototype.Events.Add("scale");}
}
class ResourceEntity : BaseEntity {protected float health=500;public float Health()=>health;public float MaxHealth()=>500;}
class StagedResourceEntity : ResourceEntity {
 public int Stage,StageUpdates;public bool FailWear;public MeshCollider[] ResourceMeshColliders=new[]{new MeshCollider()};
 public int GetStage()=>Stage;
 protected void UpdateNetworkStage(){if(FailWear)throw new Exception("stage failure");StageUpdates++;float f=health/MaxHealth();Stage=f>=.75f?0:f>=.5f?1:f>=.25f?2:3;foreach(var c in ResourceMeshColliders)if(c!=null)c.bounds.size=new Vector3(10-Stage*2,10-Stage*2,10-Stage*2);}
}
class ItemAmount {}
class ResourceDispenser {public List<ItemAmount> containedItems=new List<ItemAmount>{new ItemAmount()},finishBonus=new List<ItemAmount>{new ItemAmount()};}
class OreResourceEntity : StagedResourceEntity {
 public bool useHotspotMinigame=true,ThrowSpawn,DestroyOnSpawn;
 public int FinishCalls;public bool FailFinish;
 public void FinishBonusAssigned(){FinishCalls++;MeteorShowerPrototype.Events.Add("finish:"+Name);if(FailFinish)throw new Exception("finish effect failed");}
 public ResourceDispenser Dispenser=new ResourceDispenser();public Collider[] Colliders=new[]{new Collider()};
 public void OnAttacked(HitInfo h) {} public void CleanupBonus() {}
 public T GetComponent<T>() where T:class => Dispenser as T;
 public T[] GetComponentsInChildren<T>() where T:class => Colliders.Cast<T>().ToArray();
 public override void Spawn(){if(ThrowSpawn)throw new Exception("spawn failed");if(DestroyOnSpawn)IsDestroyed=true;}
}
class BasePlayer : BaseEntity {
 public static List<BasePlayer> activePlayerList=new List<BasePlayer>(); public bool IsAdmin,IsNpc,IsConnected=true,Alive=true;public ulong userID=123;
 public PlayerInventory inventory=new PlayerInventory();public List<string> Messages=new List<string>();public void ChatMessage(string s){Messages.Add(s);}
 public static BasePlayer FindByID(ulong id)=>activePlayerList.FirstOrDefault(p=>p.userID==id);public static BasePlayer FindSleeping(ulong id)=>null;
 public bool IsAlive()=>Alive;
}
class PlayerCorpse : BaseEntity {public ulong playerSteamID;}
class PlayerInventory {
 public ItemContainer containerMain=new ItemContainer(),containerBelt=new ItemContainer();public List<Item> Delivered=new List<Item>();
 public bool Full,ThrowGive;public int Partial,PartialDelivered;public Action Callback;
 public bool GiveItem(Item item){Callback?.Invoke();if(ThrowGive){Delivered.Add(item);item.parent=containerMain;throw new Exception("callback after transfer");}if(Partial>0){int n=Math.Min(Partial,item.amount);item.amount-=n;Partial-=n;PartialDelivered+=n;return false;}if(Full)return false;item.parent=containerMain;Delivered.Add(item);return true;}
}
class ItemContainer {public int maxStackSize;public List<Item> itemList=new List<Item>();}
class ItemDefinition {public string shortname;public int stackable=1000;}
class Item {
 public ItemDefinition info=new ItemDefinition();public int amount=1;public ItemContainer parent;public DroppedItem World;public bool Removed;
 public int MaxStackable()=>info.stackable;public void Remove(){Removed=true;}public BaseEntity GetWorldEntity()=>World;
 public BaseEntity Drop(Vector3 p,Vector3 v,Quaternion q){if(ItemManager.FailDrop)return null;World=new DroppedItem{item=this};World.transform.position=p;ItemManager.Drops.Add(World);return World;}
}
class DroppedItem : BaseEntity {public Item item;public ulong DroppedBy;}
static class ItemManager {
 public static Dictionary<string,ItemDefinition> Definitions=new Dictionary<string,ItemDefinition>();public static List<Item> Created=new List<Item>();public static List<DroppedItem> Drops=new List<DroppedItem>();public static int FailCreateAt=-1;public static bool FailDrop;
 public static ItemDefinition FindItemDefinition(string n)=>Definitions.TryGetValue(n,out var d)?d:null;
 public static Item CreateByName(string n,int amount){if(Created.Count==FailCreateAt)return null;var i=new Item{info=FindItemDefinition(n),amount=amount};Created.Add(i);return i;}
}
class LootContainer : BaseEntity {
 public ItemContainer inventory=new ItemContainer();public float minSecondsBetweenRefresh,maxSecondsBetweenRefresh;
 public static int Fills;public bool ThrowCrateSpawn;public void SpawnLoot(){Fills++;inventory.itemList.Add(new Item());}
 public override void Spawn(){if(ThrowCrateSpawn)throw new Exception("crate spawn failed");SpawnLoot();}public void SendNetworkUpdate() {}
}
class HackableLockedCrate : LootContainer {
 public const int Flag_Hacking=1,Flag_FullyHacked=2;public bool shouldDecay=true,isLootable;
 public Dictionary<int,bool> Flags=new Dictionary<int,bool>();public void HackProgress() {}public void DelayedDestroy() {}public void CancelInvoke(Action a){}public void CreateMapMarker(float seconds){}
 public FlagScope StartSetFlags(FlagsUpdateMode mode)=>new FlagScope{crate=this};
 public struct FlagScope:IDisposable {public HackableLockedCrate crate;public void Set(int f,bool b){crate.Flags[f]=b;}public void Dispose(){}}
}
class AttackEntity {public float repeatDelay=1.5f;public Item item=new Item();public Item GetItem()=>item;}
class BaseMelee : AttackEntity {}
class HitInfo {public BasePlayer InitiatorPlayer;public AttackEntity Weapon;public Vector3 HitPositionWorld;}
class GameObjectRef {public string resourcePath="test-effect";}
class TimedExplosive : BaseEntity {
 protected BasePlayer creatorPlayer;public void Creator(BasePlayer p){creatorPlayer=p;}
 public List<Rust.DamageTypeEntry> damageTypes=new List<Rust.DamageTypeEntry>{new Rust.DamageTypeEntry()},playerDamage=new List<Rust.DamageTypeEntry>{new Rust.DamageTypeEntry()};
 public GameObjectRef explosionEffect=new GameObjectRef();public void DoStick(Vector3 p,Vector3 n,BaseEntity entity,Collider collider) {}public void Explode(Vector3 pos) {}
}
static class Effect {public static class server {public static bool Fail;public static int Calls;public static void Run(string path,Vector3 pos,Vector3 normal){Calls++;if(Fail)throw new Exception("effect failed");}}}
static class GameManager {public static Factory server=new Factory();public class Factory {public BaseEntity Next;public int Calls;public BaseEntity CreateEntity(string prefab,Vector3 pos,Quaternion rot){Calls++;var n=Next;Next=null;if(n!=null){n.PrefabName=prefab;n.transform.position=pos;}return n;}}}
static class ConsoleSystem {public class Arg {public BasePlayer actor;public string[] Args;public string Reply;public BasePlayer Player()=>actor;public void ReplyWith(string s){Reply=s;}}}
class Timers {public void Every(float delay,Action a) {}}
class MeteorShowerPrototype {
 private const string PatchId="test";
 private const string C4Prefab="assets/prefabs/tools/c4/explosive.timed.deployed.prefab";
 private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
 private static readonly FieldInfo MonumentsField=typeof(TerrainPath).GetField("Monuments",Members);
 private static readonly FieldInfo HealthField=typeof(ResourceEntity).GetField("health",Members);
 private static readonly FieldInfo CreatorField=typeof(TimedExplosive).GetField("creatorPlayer",Members);
 private static readonly MethodInfo UpdateStageMethod=AccessTools.Method(typeof(StagedResourceEntity),"UpdateNetworkStage",Type.EmptyTypes);
 private static MeteorShowerPrototype instance;
 private Plugin BetterLoot;private string Name="MeteorShowerPrototype";private bool auditReady;private Audit audit=new Audit();
 private HashSet<LootContainer> filledCrates=new HashSet<LootContainer>();
 private Dictionary<LootContainer,float> crates=new Dictionary<LootContainer,float>();private Dictionary<ulong,Actor> actors=new Dictionary<ulong,Actor>();
 private Harmony harmony;private Settings settings=new Settings();private bool ready,unloading;private int serial;
 private Dictionary<int,Node> nodes=new Dictionary<int,Node>();private Dictionary<TimedExplosive,Charge> charges=new Dictionary<TimedExplosive,Charge>();
 private Timers timer=new Timers();public static List<string> Events=new List<string>();
 private List<Action> Deferred=new List<Action>();private void NextTick(Action a){Deferred.Add(a);}private void RunDeferred(){var q=Deferred.ToArray();Deferred.Clear();foreach(var a in q)a();}
 private void Puts(string s) {}private void PrintError(string s) {}private void PrintWarning(string s) {}
 // Site sampling and diagnostics are explicit stand-ins; actual geometric clearance rules are tested below.
 private int SiteCalls;private string SiteProblem;private Func<Vector3,bool> SiteFilter;
 private bool LastAvoidNatural;private string ValidateSite(ref Vector3 p,float w,bool avoidNaturalResources=true) {LastAvoidNatural=avoidNaturalResources;SiteCalls++;return SiteProblem ?? (SiteFilter!=null&&!SiteFilter(p)?"blocked":null);}
 private string Report(Node n)=>"test-report";private static string Vec(Vector3 p)=>p.x+","+p.y+","+p.z;
'''

TESTS = r'''
 static int checks;
 static void Check(bool ok,string label){checks++;if(!ok)throw new Exception(label);}
 static bool Near(float a,float b)=>Math.Abs(a-b)<.001f;
 static BasePlayer Admin()=>new BasePlayer{IsAdmin=true};
 static ConsoleSystem.Arg Command(BasePlayer p,params string[] a)=>new ConsoleSystem.Arg{actor=p,Args=a};
 static TimedExplosive C4(Node n,BasePlayer p=null)=>new TimedExplosive{PrefabName=C4Prefab,Parent=n.Ore,Name="C4"};
 static MeteorShowerPrototype Boot(bool rewards=false){
  Time.realtimeSinceStartup=0;Interface.Oxide.DataFileSystem=new Interface.Store();ItemManager.Created.Clear();ItemManager.Drops.Clear();ItemManager.FailCreateAt=-1;ItemManager.FailDrop=false;
  foreach(string key in new[]{"stones","metal.ore","sulfur.ore","hq.metal.ore","explosive.timed"})ItemManager.Definitions[key]=new ItemDefinition{shortname=key,stackable=1000};
  var t=new MeteorShowerPrototype();t.settings.Enabled=true;t.settings.Depletion=true;t.settings.Rewards=rewards;t.OnServerInitialized();return t;
 }
 static Node NewNode(MeteorShowerPrototype t,string mineral,float width){GameManager.server.Next=new OreResourceEntity();t.SpawnAt(Command(Admin()),mineral,width,new Vector3(10,1,10));return t.nodes.Values.Last();}
 static TimedExplosive Attach(MeteorShowerPrototype t,Node n,BasePlayer player){var c=C4(n);c.Creator(player);StickPrefix(c,n.Ore);return c;}
 static HitInfo Pick(BasePlayer p,string name="pickaxe",float delay=1.5f){var w=new BaseMelee{repeatDelay=delay};w.item.info.shortname=name;return new HitInfo{InitiatorPlayer=p,Weapon=w};}
 static void SettlementChecks(){
  foreach(string mineral in new[]{"stone","metal","sulfur","hqm"})foreach(float width in new[]{10f,20f,30f}){
   var t=Boot();var node=NewNode(t,mineral,width);var p=new BasePlayer();int total=node.Stock.Total;
   var bombs=new List<TimedExplosive>();for(int i=0;i<Rules.RequiredC4(width);i++)bombs.Add(Attach(t,node,p));
   Check(node.Stock.Reserved==total&&node.Stock.Available==0,"reserve exactly one shared budget "+mineral+width);
   OreAttackPrefix(node.Ore,Pick(p));Check(node.Stock.Remaining==total,"pick cannot consume C4 reservations "+mineral+width);
   int consumed=0;foreach(var c in bombs){int before=node.Stock.Remaining;ExplodePrefix(c,new Vector3());consumed+=before-node.Stock.Remaining;}
   Check(consumed==total&&node.Stock.Remaining==0&&t.nodes.Count==0,"all C4 shares plus final remainder "+mineral+width);
   Check(t.crates.Count==0&&ItemManager.Created.Count==0,"simulation emits no real items or boxes "+mineral+width);t.Unload();
  }
  Check(Rules.Budget("metal",30)==400000&&Rules.Budget("hqm",10)==2500,"approved uneven metal and HQM budgets");
  Check(Rules.MiningShare(200000,1.5f,90f,1f)==3334,"iron pick duration quote");
  Check(Rules.MiningShare(200000,float.NaN,90f,1f)==0,"invalid tool cadence closed");
  Check(Rules.Efficiency("jackhammer",2)>Rules.Efficiency("pickaxe",2),"electric efficiency exceeds normal pick");
  var x=Boot();var n=NewNode(x,"hqm",10);var miner=new BasePlayer();var charge=Attach(x,n,miner);
  OreAttackPrefix(n.Ore,Pick(miner));int after=n.Stock.Remaining;OreAttackPrefix(n.Ore,Pick(miner));Check(n.Stock.Remaining==after,"repeated same-frame hit cannot mint twice");
  Check(n.Stock.Remaining<n.Stock.Total&&n.Stock.Remaining>=n.Stock.Reserved,"mixed pick and bomb share one stock");
  charge.Parent=new BaseEntity();ExplodePrefix(charge,new Vector3());Check(n.Stock.Reserved==0&&n.Blasts==0,"detached charge releases its reservation");
  Time.realtimeSinceStartup=2;var h=Pick(miner);while(x.nodes.Count>0){OreAttackPrefix(n.Ore,h);Time.realtimeSinceStartup+=1.5f;}
  Check(n.Stock.Remaining==0&&ItemManager.Created.Count==0,"free mining can exhaust one finite simulated node");x.Unload();
  x=Boot();n=NewNode(x,"stone",30);var bombs2=new List<TimedExplosive>();for(int i=0;i<15;i++)bombs2.Add(Attach(x,n,miner));
  var extra=Attach(x,n,miner);Check(x.charges[extra].ReservedAmount==0,"excess C4 cannot reserve another budget");x.RunDeferred();
  Check(extra.IsDestroyed&&!x.charges.ContainsKey(extra)&&n.Stock.Reserved==n.Stock.Total,"excess C4 detached safely without reducing reservations");
  Check(miner.Messages.Any(m=>m.Contains("模拟返还")),"simulation clearly reports refund without real production items");x.Unload();
  x=Boot(true);n=NewNode(x,"hqm",30);miner=new BasePlayer();var first=Attach(x,n,miner);ExplodePrefix(first,new Vector3());
  int received=miner.inventory.Delivered.Sum(i=>i.amount);Check(received==500&&n.Stock.Remaining==7000,"one live C4 share paid into placer bag");
  int receipts=x.audit.Receipts.Count;ExplodePrefix(first,new Vector3());Check(x.audit.Receipts.Count==receipts&&miner.inventory.Delivered.Sum(i=>i.amount)==received,"duplicate blast produces no receipt or reward");
  var other=new BasePlayer{userID=456};var second=Attach(x,n,other);ExplodePrefix(second,new Vector3());Check(other.inventory.Delivered.Sum(i=>i.amount)==500&&miner.inventory.Delivered.Sum(i=>i.amount)==500,"each player receives own C4 share");
  Check(x.audit.Receipts.All(r=>r.State=="Committed"&&r.Delivered==500),"write-before and final delivery recorded");x.Unload();
  x=Boot(true);miner=new BasePlayer();miner.inventory.Full=true;miner.inventory.Partial=40;var actor=x.TrackActor(miner);miner.transform.position=new Vector3(4,5,6);
  var delivery=x.DeliverItems("stones",2500,actor);Check(delivery.Delivered==2500&&!delivery.Uncertain&&miner.inventory.PartialDelivered==40,"false GiveItem result still counts actual partial stacking");
  Check(ItemManager.Drops.Sum(d=>d.item.amount)==2460&&ItemManager.Drops.All(d=>d.OwnerID==0&&d.DroppedBy==0),"only actual overflow drops publicly");
  Check(ItemManager.Drops.All(d=>Near(d.transform.position.x,4)&&Near(d.transform.position.z,6)),"drop anchored to player rather than mineral");
  ItemManager.Created.Clear();ItemManager.Drops.Clear();miner.IsConnected=false;x.OnPlayerDisconnected(miner,"test");miner.transform.position=new Vector3(50,50,50);delivery=x.DeliverItems("hq.metal.ore",500,actor);
  Check(delivery.Delivered==500&&Near(ItemManager.Drops.Single().transform.position.x,4),"offline drop uses last valid online position");
  ItemManager.Created.Clear();ItemManager.Drops.Clear();miner.IsConnected=true;miner.Alive=false;miner.transform.position=new Vector3(7,8,9);x.OnPlayerDeath(miner,null);var corpse=new PlayerCorpse{playerSteamID=miner.userID};corpse.transform.position=new Vector3(20,2,30);x.OnEntitySpawned(corpse);
  delivery=x.DeliverItems("hq.metal.ore",500,actor);Check(Near(ItemManager.Drops.Single().transform.position.x,20)&&Near(ItemManager.Drops.Single().transform.position.z,30),"dead delivery beside current corpse");
  corpse.IsDestroyed=true;ItemManager.Created.Clear();ItemManager.Drops.Clear();delivery=x.DeliverItems("hq.metal.ore",500,actor);Check(Near(ItemManager.Drops.Single().transform.position.x,7),"missing corpse falls back to recorded death location");x.Unload();
  x=Boot(true);miner=new BasePlayer();actor=x.TrackActor(miner);ItemManager.FailCreateAt=1;delivery=x.DeliverItems("stones",2500,actor);
  Check(delivery.Delivered==0&&!delivery.Uncertain&&ItemManager.Created.All(i=>i.Removed)&&ItemManager.Drops.Count==0,"all stack creation succeeds before any transfer");
  ItemManager.FailCreateAt=-1;ItemManager.Created.Clear();miner.inventory.Full=true;ItemManager.FailDrop=true;delivery=x.DeliverItems("hq.metal.ore",500,actor);
  Check(delivery.Delivered==0&&!delivery.Uncertain&&ItemManager.Created.All(i=>i.Removed),"known failed drop does not count as paid");ItemManager.FailDrop=false;x.Unload();
  x=Boot(true);n=NewNode(x,"hqm",10);miner=new BasePlayer();Interface.Oxide.DataFileSystem.FailWrite=true;var failed=Attach(x,n,miner);ExplodePrefix(failed,new Vector3());
  Check(ItemManager.Created.Count==0&&n.Stock.Remaining==n.Stock.Total,"failed prewrite creates nothing and restores budget");x.Unload();
  x=Boot(true);n=NewNode(x,"hqm",10);miner=new BasePlayer();miner.inventory.ThrowGive=true;var ambiguous=Attach(x,n,miner);ExplodePrefix(ambiguous,new Vector3());
  Check(n.Faulted&&!x.auditReady&&x.audit.Receipts.Single().State=="Uncertain","callback exception after transfer quarantines possible reward");
  int created=ItemManager.Created.Count;var next=Attach(x,n,miner);ExplodePrefix(next,new Vector3());Check(ItemManager.Created.Count==created,"uncertain delivery cannot replay or continue live payout");x.Unload();
  var recovery=new MeteorShowerPrototype();recovery.settings.Enabled=true;recovery.settings.Depletion=true;recovery.settings.Rewards=true;recovery.OnServerInitialized();Check(!recovery.ready,"uncertain audit closes live rewards on restart");recovery.Unload();
  x=Boot(true);n=NewNode(x,"hqm",10);miner=new BasePlayer();miner.inventory.Callback=()=>OreAttackPrefix(n.Ore,Pick(miner));var cb=Attach(x,n,miner);ExplodePrefix(cb,new Vector3());
  Check(n.Stock.Remaining==2000&&miner.inventory.Delivered.Sum(i=>i.amount)==500,"inventory callback cannot reenter mining delivery");x.Unload();
  x=Boot(true);n=NewNode(x,"hqm",20);n.Stock.Remaining=1;miner=new BasePlayer();var reward=new LootContainer();GameManager.server.Next=reward;OreAttackPrefix(n.Ore,Pick(miner));
  Check(x.nodes.Count==0&&x.crates.Count==1&&reward.inventory.itemList.Count==1&&reward.OwnerID==0,"last paid resource replaces node with one public elite reward");
  Check(!LootRefreshPrefix(reward)&&x.ShouldBLPopulate_Container(reward.net.ID.Value)!=null,"native and BetterLoot refresh blocked after initial fill");
  Check(LootRefreshPrefix(new LootContainer())&&x.ShouldBLPopulate_Container(ulong.MaxValue)==null,"other event and natural crates remain untouched");
  float expires=x.crates[reward];Check(Near(expires,Time.realtimeSinceStartup+900),"crate owns a complete 15 minute lifetime");Time.realtimeSinceStartup=expires-1;x.Sweep();Check(!reward.IsDestroyed,"crate not tied to ore expiration");Time.realtimeSinceStartup=expires;x.Sweep();Check(reward.IsDestroyed&&x.crates.Count==0,"crate lifetime retires only own box");x.Unload();
  x=Boot(true);var hack=new HackableLockedCrate();GameManager.server.Next=hack;x.CreateRewardCrate(new Vector3(10,1,10),true);
  Check(hack.isLootable&&!hack.shouldDecay&&hack.Flags[HackableLockedCrate.Flag_FullyHacked]&&!hack.Flags[HackableLockedCrate.Flag_Hacking],"hackable immediately unlocked without native StartHacking reinforcements");
  Check(!MarkerPrefix(hack)&&MarkerPrefix(new HackableLockedCrate()),"only own map marker suppressed");
  hack.inventory.itemList.Clear();x.Sweep();Check(hack.IsDestroyed,"empty reward cleaned early");x.Unload();
  x=Boot(true);n=NewNode(x,"hqm",10);miner=new BasePlayer();var queued=new List<TimedExplosive>();for(int i=0;i<5;i++)queued.Add(Attach(x,n,miner));var surplus=Attach(x,n,miner);x.RunDeferred();
  Check(miner.inventory.Delivered.Count(i=>i.info.shortname=="explosive.timed")==1&&surplus.IsDestroyed,"live excess refunds exactly one actual C4");x.RunDeferred();Check(miner.inventory.Delivered.Count(i=>i.info.shortname=="explosive.timed")==1,"excess cancellation callback cannot refund again");x.Unload();
  Check(miner.inventory.Delivered.Count(i=>i.info.shortname=="explosive.timed")==6,"graceful unload refunds remaining pending charges once");
  x=Boot(true);miner=new BasePlayer();miner.inventory.Full=true;miner.inventory.containerMain.maxStackSize=200;miner.inventory.containerBelt.maxStackSize=500;delivery=x.DeliverItems("stones",500,x.TrackActor(miner));
  Check(delivery.Delivered==500&&ItemManager.Created.Count==3&&ItemManager.Created.All(i=>i.amount<=200),"runtime container cap used before native MoveToContainer can split unexpectedly");x.Unload();
  x=Boot(true);n=NewNode(x,"hqm",20);n.Stock.Remaining=1;miner=new BasePlayer();miner.inventory.Full=true;ItemManager.FailDrop=true;OreAttackPrefix(n.Ore,Pick(miner));
  Check(x.nodes.Count==1&&n.Stock.Remaining==1&&x.crates.Count==0,"known failed final delivery restores stock and never opens box early");x.Unload();
  x=Boot(true);n=NewNode(x,"hqm",20);miner=new BasePlayer();var q=new List<TimedExplosive>();for(int i=0;i<10;i++)q.Add(Attach(x,n,miner));
  for(int i=0;i<9;i++)ExplodePrefix(q[i],new Vector3());Check(x.crates.Count==0&&x.nodes.Count==1&&n.Stock.Remaining==500,"reserved last share still prevents early crate");var lastBox=new LootContainer();GameManager.server.Next=lastBox;ExplodePrefix(q[9],new Vector3());
  int fills=LootContainer.Fills;ExplodePrefix(q[9],new Vector3());Check(x.crates.Count==1&&LootContainer.Fills==fills&&miner.inventory.Delivered.Sum(i=>i.amount)==5000,"last charge creates one box and duplicate never refills");x.Unload();
  x=Boot(true);miner=new BasePlayer{IsConnected=false};miner.transform.position=new Vector3(99,2,88);var offlineActor=x.TrackActor(miner);delivery=x.DeliverItems("hq.metal.ore",500,offlineActor);
  Check(Near(ItemManager.Drops.Single().transform.position.x,99),"first seen offline actor uses known position rather than world zero");x.Unload();
  x=Boot(true);var born=new LootContainer();x.crates[born]=-1;Check(LootRefreshPrefix(born)&&!LootRefreshPrefix(born),"initial native fill allowed at most once even inside Spawn");x.RemoveCrate(born);x.Unload();
  x=Boot(true);var bad=new LootContainer{ThrowCrateSpawn=true};GameManager.server.Next=bad;x.CreateRewardCrate(new Vector3(10,1,10),false);Check(bad.IsDestroyed&&x.crates.Count==0,"failed crate spawn cleaned without second fill or retry");x.Unload();
 }
 static void WearChecks(){
  var t=Boot();var n=NewNode(t,"stone",10);float scale=n.Ore.transform.localScale.x;
  var samples=new[]{200000,150000,149999,100000,99999,50000,49999,1};var expected=new[]{0,0,1,1,2,2,3,3};
  for(int i=0;i<samples.Length;i++){n.Stock.Remaining=samples[i];t.UpdateWear(n);
   Check(n.Ore.GetStage()==expected[i],"vanilla wear boundary from remaining inventory "+samples[i]);
   Check(Near(n.Ore.Health()/n.Ore.MaxHealth(),(float)samples[i]/200000)&&Near(n.Ore.transform.localScale.x,scale),"inventory drives native health, tier multiplier retained "+samples[i]);
  }
  t.Unload();
  foreach(string tool in new[]{"pickaxe","stone.pickaxe","icepick.salvaged","jackhammer"}){
   t=Boot();n=NewNode(t,"hqm",10);var p=new BasePlayer();var hit=Pick(p,tool);bool intermediate=false;int count=0;
   while(t.nodes.Count>0&&count++<300){OreAttackPrefix(n.Ore,hit);intermediate|=n.Ore.GetStage()>0;Time.realtimeSinceStartup+=1.5f;}
   Check(intermediate&&n.Stock.Remaining==0&&n.Ore.IsDestroyed,"actual accepted tool progresses wear then exhausts "+tool);t.Unload();
  }
  t=Boot();n=NewNode(t,"hqm",30);var placer=new BasePlayer();var q=new List<TimedExplosive>();for(int i=0;i<15;i++)q.Add(Attach(t,n,placer));
  Check(n.Ore.GetStage()==0&&n.Stock.Remaining==7500,"reservations do not visually consume minerals");
  for(int i=0;i<4;i++)ExplodePrefix(q[i],new Vector3());
  Check(n.Ore.GetStage()==1&&n.Stock.Remaining==5500,"C4 settlement drives wear as well as pick");
  var pending=q[4];int reserved=t.charges[pending].ReservedAmount;
  Check(Near(pending.transform.position.x,1)&&Near(pending.transform.position.y,1.02f)&&ReferenceEquals(pending.Parent,n.Ore),"queued C4 reprojected to worn surface, same parent");
  Check(t.charges[pending].ReservedAmount==reserved&&!t.charges[pending].Consumed&&pending.Kills==0,"wear keeps original reservation and pending explosive alive");
  ExplodePrefix(pending,new Vector3());Check(n.Stock.Remaining==5000&&n.Blasts==5,"reprojected C4 still settles exactly once");t.Unload();
  t=Boot(true);n=NewNode(t,"hqm",10);n.Stock.Remaining=1900;var full=new BasePlayer();full.inventory.Full=true;ItemManager.FailDrop=true;int updates=n.Ore.StageUpdates;var c=Attach(t,n,full);ExplodePrefix(c,new Vector3());
  Check(n.Stock.Remaining==1900&&n.Ore.GetStage()==0,"failed delivery restores budget before wear, no false shrink");t.Unload();
  t=Boot();n=NewNode(t,"hqm",10);var detached=Attach(t,n,new BasePlayer());detached.Parent=new BaseEntity();detached.transform.position=new Vector3(90,90,90);n.Stock.Remaining=1000;t.UpdateWear(n);
  Check(Near(detached.transform.position.x,90),"wear never reattaches foreign/detached explosive");t.Unload();
  t=Boot();n=NewNode(t,"hqm",10);var retained=Attach(t,n,new BasePlayer());n.Ore.ResourceMeshColliders[0].HasSurface=false;n.Stock.Remaining=1000;t.UpdateWear(n);
  Check(!retained.IsDestroyed&&t.charges[retained].ReservedAmount==500&&n.Ore.GetStage()==2,"projection miss preserves owner, fuse and reserved inventory");t.Unload();
  t=Boot();n=NewNode(t,"hqm",10);n.Ore.FailWear=true;var miner=new BasePlayer();OreAttackPrefix(n.Ore,Pick(miner));int left=n.Stock.Remaining;OreAttackPrefix(n.Ore,Pick(miner));
  Check(n.Faulted&&n.Stock.Remaining==left,"native stage failure closes node without a second payout");t.Unload();
 }
 static void FinishChecks(){
  foreach(string mineral in new[]{"stone","metal","sulfur","hqm"})foreach(float width in new[]{10f,20f,30f}){
   var t=Boot();var n=NewNode(t,mineral,width);var p=new BasePlayer();var bombs=new List<TimedExplosive>();
   for(int i=0;i<Rules.RequiredC4(width);i++)bombs.Add(Attach(t,n,p));
   for(int i=0;i<bombs.Count-1;i++)ExplodePrefix(bombs[i],Vector3.zero);
   Check(n.Ore.FinishCalls==0,"no finish flash while reserved stock remains "+mineral+width);
   Events.Clear();ExplodePrefix(bombs.Last(),Vector3.zero);t.CompleteNode(n);ExplodePrefix(bombs.Last(),Vector3.zero);
   Check(n.Ore.FinishCalls==1&&n.Ore.IsDestroyed&&Events.IndexOf("finish:"+n.Ore.Name)<Events.IndexOf("kill:"+n.Ore.Name),"one native finish before destruction, no replay "+mineral+width);t.Unload();
  }
  foreach(string tool in new[]{"pickaxe","stone.pickaxe","icepick.salvaged","jackhammer"}){
   var t=Boot();var n=NewNode(t,"stone",10);var p=new BasePlayer();n.Stock.Remaining=1;OreAttackPrefix(n.Ore,Pick(p,tool));
   Check(n.Ore.FinishCalls==1&&n.Ore.IsDestroyed,"final tool hit plays native finish "+tool);t.Unload();
  }
  var x=Boot(true);var node=NewNode(x,"hqm",20);node.Stock.Remaining=1;node.Ore.FailFinish=true;var box=new LootContainer();GameManager.server.Next=box;
  var player=new BasePlayer();OreAttackPrefix(node.Ore,Pick(player));x.CompleteNode(node);
  Check(node.Ore.FinishCalls==1&&node.Ore.IsDestroyed&&x.crates.Count==1&&!node.Faulted&&player.inventory.Delivered.Sum(i=>i.amount)==1,"presentation failure never blocks final payout, cleanup or single reward box");x.Unload();
  x=Boot(true);node=NewNode(x,"hqm",10);node.Stock.Remaining=1;player=new BasePlayer();player.inventory.Full=true;ItemManager.FailDrop=true;OreAttackPrefix(node.Ore,Pick(player));
  Check(node.Ore.FinishCalls==0&&node.Stock.Remaining==1&&!node.Ore.IsDestroyed,"failed final payout does not play completion");x.Unload();
  Check(node.Ore.FinishCalls==0,"unload never plays completion");
  x=Boot();node=NewNode(x,"stone",10);Time.realtimeSinceStartup=node.ExpireAt;x.Sweep();Check(node.Ore.FinishCalls==0,"expiration never plays completion");x.Unload();
  x=Boot();node=NewNode(x,"stone",10);x.RemoveNode(node);Check(node.Ore.FinishCalls==0,"manual clear never plays completion");x.Unload();
  x=Boot();node=NewNode(x,"stone",10);node.Stock.Remaining=0;node.Faulted=true;x.CompleteNode(node);Check(node.Ore.FinishCalls==0,"quarantined node never plays completion");x.Unload();
 }
 static void Main(){
  foreach(float w in new[]{10f,20f,30f}) {
   Check(Rules.ValidWidth(w)&&Near(Rules.Scale(w)*Rules.FullMeshWidth,w),"absolute target width "+w);
   Check(Rules.Radius(w)>w/2,"full collision footprint "+w);
   foreach(string tool in new[]{"pickaxe","stone.pickaxe","icepick.salvaged","jackhammer"})
    Check(Rules.MayMine(w,tool)==(w!=30),"tools and C4-only tier "+w+tool);
   Check(!Rules.MayMine(w,"rock")&&!Rules.MayMine(w,"rifle.ak"),"unsupported weapons "+w);
  }
  Check(!Rules.ValidWidth(19)&&!Rules.ValidWidth(float.NaN)&&!Rules.ValidWidth(float.PositiveInfinity),"invalid sizes");
  float ignored;Check(!Number("NaN",out ignored)&&!Number("Infinity",out ignored)&&!Number("1,000",out ignored),"non-finite/ambiguous coordinates");
  Check(Rules.ValidFraction(.01f)&&Rules.ValidFraction(1f)&&!Rules.ValidFraction(0)&&!Rules.ValidFraction(1.01f)&&!Rules.ValidFraction(float.NaN),"stage health bounds");
  Check(Near(Rules.EdgeGap(120,0,-10,10,-10,10,10),100),"exact building edge clearance");
  Check(Rules.EdgeGap(119.99f,0,-10,10,-10,10,10)<100,"building too close");
  Check(Near(Rules.EdgeGap(0,220,-10,10,-10,10,10),200),"monument full boundary");
  Check(Rules.EdgeGap(0,0,-10,10,-10,10,10)<0,"inside boundary rejected");
  Check(Near(Rules.EdgeGap(13,14,-10,10,-10,10,2),3),"corner clearance accounts for diagonal");
  Check(!Rules.DryGround(-27,-500,0),"ocean exclusion when terrain water map omits sea");
  Check(!Rules.DryGround(0,0,0)&&!Rules.DryGround(.5f,-500,0),"shoreline exclusion");
  Check(Rules.DryGround(1,-500,0),"dry land above ocean");
  Check(!Rules.DryGround(20,21,0),"river/lake exclusion");
  Check(!Rules.DryGround(20,float.NaN,0)&&!Rules.DryGround(20,0,float.NaN),"missing water metadata closes placement");
  var t=new MeteorShowerPrototype();t.OnServerInitialized();
  Check(!t.ready&&instance==null&&Harmony.Calls==0,"disabled prototype does not patch");
  t.settings.Enabled=true;Harmony.FailAt=2;t.OnServerInitialized();
  Check(!t.ready&&instance==null&&Harmony.Active==0,"partial patch failure closes and removes patches");
  Harmony.FailAt=0;t.OnServerInitialized();Check(t.ready&&ReferenceEquals(instance,t)&&Harmony.Active==5,"all scoped patches ready");
  int calls=GameManager.server.Calls;
  foreach(var player in new[]{(BasePlayer)null,new BasePlayer(),new BasePlayer{IsAdmin=true,IsConnected=false},new BasePlayer{IsAdmin=true,Alive=false}}) {
   t.SpawnCommand(Command(player,"stone","10","0","0"));Check(GameManager.server.Calls==calls&&t.nodes.Count==0,"unauthorized/dead spawn denied");
  }
  foreach(var a in new[]{new[]{"stone","10"},new[]{"fake","10","0","0"},new[]{"stone","1","0","0"},new[]{"stone","10","NaN","0"},new[]{"stone","10","0","Infinity"}}) {
   t.SpawnCommand(Command(Admin(),a));Check(GameManager.server.Calls==calls&&t.nodes.Count==0,"bad command does not mutate");
  }
  t.SiteProblem="protected boundary";t.SpawnCommand(Command(Admin(),"stone","10","0","0"));Check(GameManager.server.Calls==calls,"unsafe site not created");t.SiteProblem=null;
  t.SpawnCommand(Command(Admin(),"stone","10","0","0"));Check(t.nodes.Count==0,"null factory failure clean");
  var wrong=new BaseEntity();GameManager.server.Next=wrong;t.SpawnCommand(Command(Admin(),"stone","10","0","0"));Check(wrong.IsDestroyed&&t.nodes.Count==0,"wrong native entity killed");
  foreach(var ore in new[]{new OreResourceEntity{Dispenser=null},new OreResourceEntity{ThrowSpawn=true},new OreResourceEntity{DestroyOnSpawn=true},new OreResourceEntity{Colliders=new Collider[0]}}) {
   GameManager.server.Next=ore;t.SpawnCommand(Command(Admin(),"stone","10","0","0"));Check(t.nodes.Count==0&&ore.IsDestroyed,"spawn failure/absent physics rolls back");
  }
  var live=new OreResourceEntity{Name="ore"};var shared=live.Dispenser.containedItems;var bonus=live.Dispenser.finishBonus;
  GameManager.server.Next=live;t.SpawnCommand(Command(Admin(),"hqm","10","0","0"));var n=t.nodes.Values.Single();
  Check(!live.enableSaving&&!live.useHotspotMinigame&&live.Dispenser.containedItems.Count==0&&live.Dispenser.finishBonus.Count==0,"test cannot produce native ore/bonus");
  Check(shared.Count==1&&bonus.Count==1,"shared source lists remain intact");
  Check(live.networkEntityScale&&Near(live.transform.localScale.x,Rules.Scale(10)),"server scale packet and absolute scale");
  t.settings.MaxActiveNodes=1;calls=GameManager.server.Calls;t.SpawnCommand(Command(Admin(),"metal","20","0","0"));Check(GameManager.server.Calls==calls,"active cap before spawn");
  var foreign=new OreResourceEntity();var mining=new HitInfo{InitiatorPlayer=new BasePlayer(),Weapon=new AttackEntity()};mining.Weapon.item.info.shortname="pickaxe";
  Check(OreAttackPrefix(foreign,mining),"ordinary ore follows native path");
  Check(!OreAttackPrefix(live,mining)&&n.PickHits==1,"ordinary player mines test surface with zero rewards");
  mining.Weapon.item.info.shortname="jackhammer";OreAttackPrefix(live,mining);Check(n.JackhammerHits==1,"electric tool counted");
  n.Width=30;OreAttackPrefix(live,mining);Check(n.JackhammerHits==1&&n.BlockedHits==1,"large node disallows tool");n.Width=10;
  var other=new TimedExplosive{PrefabName=C4Prefab,Parent=foreign};var otherDamage=other.damageTypes;
  StickPrefix(other,foreign);Check(ReferenceEquals(other.damageTypes,otherDamage)&&ExplodePrefix(other,new Vector3()),"ordinary C4 unaffected");
  var satchel=new TimedExplosive{PrefabName="satchel",Parent=live};StickPrefix(satchel,live);Check(!t.charges.ContainsKey(satchel)&&satchel.damageTypes.Count==1,"satchel is not valid C4");
  var missing=C4(n);StickPrefix(missing,live);Check(!ExplodePrefix(missing,new Vector3())&&n.Blasts==0&&missing.IsDestroyed,"unbound placer safely rejected, no native damage");
  for(int i=0;i<7;i++) {
   var charge=C4(n);charge.Creator(Admin());var original=charge.damageTypes;
   StickPrefix(charge,live);StickPrefix(charge,live);Check(t.charges[charge].OwnerBound&&charge.damageTypes.Count==0&&charge.playerDamage.Count==0&&!charge.enableSaving&&original.Count==1,"test C4 neutralized by instance");
   ExplodePrefix(charge,new Vector3());int count=n.Blasts;ExplodePrefix(charge,new Vector3());
   Check(n.Blasts==count&&charge.IsDestroyed&&charge.Kills==1,"duplicate explosion counted/cleaned once");
  }
  Check(n.Blasts==5,"dry run capped at small tier C4 requirement");
  var detached=C4(n);detached.Creator(Admin());StickPrefix(detached,live);detached.Parent=foreign;ExplodePrefix(detached,new Vector3());Check(n.Blasts==5&&detached.IsDestroyed,"detach cannot mine former target");
  n.Blasts=0;var fx=C4(n);fx.Creator(Admin());StickPrefix(fx,live);Effect.server.Fail=true;ExplodePrefix(fx,new Vector3());Effect.server.Fail=false;Check(n.Blasts==1&&fx.IsDestroyed,"effect failure still consumes one valid dry blast and cleans C4");
  var waiting=C4(n);waiting.Creator(Admin());StickPrefix(waiting,live);Events.Clear();t.Unload();
  Check(waiting.IsDestroyed&&live.IsDestroyed&&!foreign.IsDestroyed&&!other.IsDestroyed&&t.nodes.Count==0&&t.charges.Count==0,"unload removes only owned nodes and linked C4");
  Check(Events.IndexOf("kill:C4")<Events.IndexOf("kill:ore")&&Harmony.Active==0&&instance==null,"cleanup explosives before ore/unpatch");
  t=new MeteorShowerPrototype();t.settings.Enabled=true;t.OnServerInitialized();live=new OreResourceEntity();GameManager.server.Next=live;t.SpawnCommand(Command(Admin(),"metal","20","0","0"));n=t.nodes.Values.Single();
  Time.realtimeSinceStartup=n.ExpireAt;t.Sweep();Check(t.nodes.Count==0&&live.IsDestroyed,"test timeout cleans node");
  live=new OreResourceEntity();GameManager.server.Next=live;t.SpawnCommand(Command(Admin(),"sulfur","30","0","0"));t.OnEntityKill(live);Check(t.nodes.Count==0&&!live.IsDestroyed&&live.Kills==0,"external kill hook retires without re-entering native Kill");live.Kill();Check(live.Kills==1,"original native kill executes once");t.Unload();
  t=new MeteorShowerPrototype();var status=Command(null);t.StatusCommand(status);Check(status.Reply.Contains("Enabled=False")&&status.Reply.Contains("ready=False"),"read-only closed status");
  status=Command(new BasePlayer());t.StatusCommand(status);Check(status.Reply=="Administrator only.","non-admin status denied");
  t.settings.Enabled=true;t.OnServerInitialized();calls=GameManager.server.Calls;
  t.NearCommand(Command(Admin(),"stone","30"));Check(GameManager.server.Calls==calls,"near command is server-only");
  t.NearCommand(Command(null,"stone","30"));Check(GameManager.server.Calls==calls,"no connected player blocks near spawn");
  BasePlayer.activePlayerList.Add(Admin());BasePlayer.activePlayerList.Add(Admin());t.NearCommand(Command(null,"stone","30"));Check(GameManager.server.Calls==calls,"ambiguous players blocked");
  BasePlayer.activePlayerList.RemoveAt(1);BasePlayer.activePlayerList[0].Alive=false;t.NearCommand(Command(null,"stone","30"));Check(GameManager.server.Calls==calls,"dead nearby player blocked");BasePlayer.activePlayerList[0].Alive=true;
  t.NearCommand(Command(null,"stone","NaN"));Check(GameManager.server.Calls==calls,"bad nearby width rejected");
  t.SiteProblem="unsafe";t.SiteCalls=0;t.NearCommand(Command(null,"stone","30"));Check(t.SiteCalls==264&&GameManager.server.Calls==calls,"bounded search never relaxes protection");t.SiteProblem=null;
  t.SiteFilter=p=>p.z>=200&&Math.Abs(p.x)<.1;GameManager.server.Next=new OreResourceEntity();var near=Command(null,"stone","30");t.NearCommand(near);n=t.nodes.Values.Single();
  Check(n.Width==30&&Near(n.Ore.transform.position.z,200)&&Near(n.Ore.transform.position.x,0),"closest valid sampled ring and requested tier");
  Check(near.Reply.Contains("direction=north")&&near.Reply.Contains("200m"),"nearby direction and distance reported");
  status=Command(null);t.StatusCommand(status);Check(status.Reply.Contains("nodes=1")&&status.Reply.Contains("rewards=0"),"read-only live status");
  var details=Command(null,"details");t.StatusCommand(details);Check(details.Reply.Contains("test-report"),"server details provide only readonly owned diagnostics");
  t.settings.MaxActiveNodes=1;calls=GameManager.server.Calls;t.NearCommand(Command(null,"metal","20"));Check(GameManager.server.Calls==calls,"nearby cap checked before creating");
  Check(t.LastAvoidNatural,"normal nearby spawn preserves resource avoidance");
  t.RemoveNode(n);GameManager.server.Next=new OreResourceEntity();t.NearCommand(Command(null,"stone","30","1000","allow-natural"));
  Check(t.nodes.Count==1&&!t.LastAvoidNatural,"explicit server visual test may overlap natural resources without deleting them");
  t.RemoveNode(t.nodes.Values.Single());calls=GameManager.server.Calls;
  t.PointCommand(Command(Admin(),"stone","30","0","0"));Check(GameManager.server.Calls==calls,"point command server-only");
  t.PointCommand(Command(null,"stone","60","0","0"));Check(GameManager.server.Calls==calls,"retired 60m tier rejected");
  t.PointCommand(Command(null,"stone","30","NaN","0"));Check(GameManager.server.Calls==calls,"invalid point rejected");
  t.SiteFilter=null;GameManager.server.Next=new OreResourceEntity();t.PointCommand(Command(null,"stone","30","0","0","allow-natural"));
  Check(t.nodes.Count==1&&t.nodes.Values.Single().Width==30&&!t.LastAvoidNatural,"explicit point uses revised largest tier and safety validation");
  t.Unload();BasePlayer.activePlayerList.Clear();
  foreach(int required in new[]{5,10,15}) {int b=0;for(int i=0;i<required+2;i++){bool used=false;bool accepted=Rules.AcceptBlast(ref used,true,true,ref b,required);Check(accepted==(i<required),"tier blast cap "+required);Check(!Rules.AcceptBlast(ref used,true,true,ref b,required),"same receipt cannot replay");}Check(b==required,"fixed tier blast count");}
  SettlementChecks();
  WearChecks();
  FinishChecks();
  Console.WriteLine(checks+" production meteor prototype checks passed (stand-ins; not game acceptance).");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='meteor-prototype-tests-') as folder:
        work = Path(folder)
        (work / 'Program.cs').write_text(STUBS + '\n'.join(PARTS) + TESTS)
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings><NoWarn>0649;0169;8981</NoWarn></PropertyGroup></Project>')
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
