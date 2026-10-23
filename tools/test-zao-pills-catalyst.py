#!/usr/bin/env python3
"""Execute extracted production catalyst settlement against native-order C# doubles.

Covers cancellable pickup, exact natural spawn relations, one roll/entity, persistent
losing crate rolls, generation refresh, unlock gating, storage failure and overflow.
This does not certify live Harmony patch installation or map spawn provenance.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET
ROOT = Path(__file__).resolve().parents[1]


def member(source, marker):
    start = source.index(marker)
    body = source.index('{', start)
    depth, end = 1, body + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end] + '\n'


FIXTURE = r'''
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
public class Harmony {}
public class Timer { public void Once(float delay,Action action){action();} }
public class RustPlugin {}
public class IntegrationPlugin { public bool IsLoaded=true;public Func<string,object[],object> Handler;public object Call(string method,params object[] args)=>Handler?.Invoke(method,args); }
public class PatrolHelicopter:BaseEntity { [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] public void OnDied(Action action){action();} }
public class BradleyAPC:BaseEntity { [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] public void OnDied(Action action){action();} }
public class OtherEventPlugin:RustPlugin { [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] public void Drop(Action action){new PatrolHelicopter().OnDied(action);} }
public class Transform {
 public Transform Parent; public Vector3 position;
 public bool IsChildOf(Transform t){for(var p=this;p!=null;p=p.Parent)if(p==t)return true;return false;}
}
public struct Vector3 {
 public static Vector3 up=>new Vector3();public static Vector3 zero=>new Vector3();
 public static Vector3 operator +(Vector3 a,Vector3 b)=>a;public static Vector3 operator *(Vector3 a,float b)=>a;
}
public struct NetworkableId {public ulong Value;public NetworkableId(ulong value){Value=value;}}
public class EntityCollection:List<BaseNetworkable> {public BaseNetworkable Find(NetworkableId id)=>this.FirstOrDefault(e=>e.Key==id.Value.ToString(CultureInfo.InvariantCulture));}
public class BaseNetworkable { public static EntityCollection serverEntities=new EntityCollection();public string Key; }
public class BaseEntity:BaseNetworkable {
 public enum GiveItemReason { Generic,PickedUp }
 public struct RPCMessage { public BasePlayer player; }
 public bool IsDestroyed;public ulong OwnerID; public string PrefabName;public Transform transform=new Transform();
 public Dictionary<Type,object> Components=new Dictionary<Type,object>();
 public T GetComponent<T>() where T:class=>Components.TryGetValue(typeof(T),out var v)?v as T:null;
}
public class BasePlayer:BaseEntity {
 public bool IsNpc,IsConnected=true,Dead;public ulong userID=1;public Inventory inventory=new Inventory();
 public bool IsDead()=>Dead;
 public static BasePlayer FindByID(ulong id)=>serverEntities.OfType<BasePlayer>().FirstOrDefault(p=>p.userID==id);
}
public class Inventory {public ItemContainer containerMain=new ItemContainer(),containerBelt=new ItemContainer();}
public class ItemContainer { public int Capacity=30; public bool Reject;public List<Item> itemList=new List<Item>();public BasePlayer Owner; }
public class ItemDefinition {public string shortname;}
public class Item {
 public static ulong Next=1;public static List<Item> All=new List<Item>();public static bool FailDrop;
 public ulong uid=Next++,skin;public int amount;public bool Removed;public string Id;public ItemDefinition info;
 public ItemContainer parent;public BaseEntity World;
 public Item(){All.Add(this);} public bool IsValid()=>!Removed&&amount>0;
 public BasePlayer GetOwnerPlayer()=>parent?.Owner; public BaseEntity GetWorldEntity()=>World;
 public object Drop(Vector3 p,Vector3 v){if(FailDrop)return null;parent?.itemList.Remove(this);parent=null;World=new BaseEntity();return World;}
 public void Remove(){Removed=true;amount=0;parent?.itemList.Remove(this);parent=null;World=null;}
}
public static class ItemManager {public static IEnumerable<Item> GetAllItems()=>Item.All.Where(i=>i.IsValid());}
public class WorldItem:BaseEntity {public Item item;}
public class ItemPickup:WorldItem {public ItemDefinition itemDef;public ulong skinOverride;public int amount=1;}
public class LootContainer:BaseEntity {public ItemContainer inventory=new ItemContainer();}
public class HackableLockedCrate:LootContainer {public bool Hacked;public bool IsFullyHacked()=>Hacked;}
public class SpawnPointInstance {public BaseEntity Entity;public object parentSpawnPointUser;public BaseSpawnPoint parentSpawnPoint;}
public class BaseSpawnPoint {public Transform transform=new Transform();}
public class SpawnGroup {
 public class SpawnEntry {public GameObjectRef prefab;}
 public bool temporary;public Transform transform=new Transform();public List<SpawnPointInstance> SpawnInstances=new List<SpawnPointInstance>();public List<SpawnEntry> prefabs=new List<SpawnEntry>();
}
public class GameObjectRef {public string resourcePath;}
public class MonumentInfo {public Transform transform=new Transform();}
public class SpawnHandler {public List<SpawnGroup> SpawnGroups=new List<SpawnGroup>();}
public class SingletonComponent<T> where T:new(){public static T Instance=new T();}
public class TerrainPath {public List<MonumentInfo> Monuments=new List<MonumentInfo>();}
public static class TerrainMeta {public static TerrainPath Path=new TerrainPath();}
public static class UnityEngine {public static class Random {public static float value=0.01f;}}
public class Plugin:RustPlugin {
 private Timer timer=new Timer();
 private IntegrationPlugin HeliChallenge,TankChallenge,TankChallengeLoot,DomeEvent,MobileEventCombat;
 private bool ready=true;private string CurrentWipe="fixture";private int Writes,FailWrite=-1;private string Durable;
 private List<JObject> Table=new List<JObject>();private bool BetterLootReady=true;
 private static string S(JToken r,string k)=>r[k]?.ToString()??"";
 private static bool B(JToken r,string k,bool fallback=false)=>r[k]==null?fallback:r[k].Value<bool>();
 private static int I(JToken r,string k,int fallback=0)=>r[k]==null?fallback:r[k].Value<int>();
 private static float F(JToken r,string k,float fallback=0)=>r[k]==null?fallback:r[k].Value<float>();
 private IEnumerable<JObject> Rows(string name)=>Table.Where(row=>S(row,"table")==name);
 private string EntityKey(BaseNetworkable e)=>e?.Key??"";
 private bool IsCustom(Item i)=>i?.Id=="neural_catalyst";
 private bool Matches(Item i,string id)=>i?.Id==id;
 private bool CanUseEntity(BasePlayer p,BaseEntity e)=>true;
 private static object HarvestMember(object o,string k)=>o?.GetType().GetField(k)?.GetValue(o);
 private bool LootLocation(LootContainer l,string k)=>k=="any";
 private bool HarvestLootReady()=>BetterLootReady;
 private void NextTick(Action a)=>a(); private void PrintWarning(string m){} private void PrintError(string m){}
 private void WriteJsonAtomically(string path,object data){Writes++;if(Writes==FailWrite)throw new Exception("disk refused");Durable=JsonConvert.SerializeObject(data);}
 private object CraftLayout(ItemContainer c)=>new object();
 private bool CraftPlanAdd(object layout,ItemContainer c,string id,int n)=>c.itemList.Count<c.Capacity;
 private Item CreateCustom(string id,int n)=>new Item{Id=id,amount=n,info=new ItemDefinition{shortname="blood"}};
 private bool RewardMoveToContainer(Item i,ItemContainer c,BasePlayer p){if(c==null||c.Reject||c.itemList.Count>=c.Capacity)return false;i.parent=c;c.itemList.Add(i);return true;}
'''

TESTS = r'''
 private static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
 private Plugin Fresh(){Item.All.Clear();Item.Next=1;Item.FailDrop=false;BaseNetworkable.serverEntities.Clear();TerrainMeta.Path=new TerrainPath();SingletonComponent<SpawnHandler>.Instance=new SpawnHandler();var p=new Plugin();p.catalystStore=new CatalystStore{Wipe="fixture"};p.catalystSourcesReady=true;catalystInstance=p;return p;}
 private void NativeDeath(string source,Action action,bool cancelled=false,bool fail=false){CatalystBossDeath ctx;CatalystBossDeathPre(source=="heli"?(BaseEntity)new PatrolHelicopter():new BradleyAPC(),out ctx);Exception error=null;try{if(!cancelled)action();CatalystBossDeathPost(ctx,!cancelled);if(fail)error=new Exception("native death failed");}finally{Check(ReferenceEquals(CatalystBossDeathFinal(error,ctx),error),"native death exceptions preserved");}}
 private JObject Row(string table,params object[] values){var r=new JObject{["table"]=table};for(int i=0;i<values.Length;i+=2)r[(string)values[i]]=JToken.FromObject(values[i+1]);Table.Add(r);return r;}
 private void Pool(string pool,int amount,int weight=1){Row("loot_pool_entries","pool_id",pool,"item_id",CatalystId,"amount",amount,"weight",weight);}
 private BasePlayer Player(){var p=new BasePlayer{Key="player"};p.inventory.containerMain.Owner=p;p.inventory.containerBelt.Owner=p;BaseNetworkable.serverEntities.Add(p);return p;}
 private void Natural(BaseEntity e){var m=new MonumentInfo();TerrainMeta.Path.Monuments.Add(m);var g=new SpawnGroup();g.transform.Parent=m.transform;SingletonComponent<SpawnHandler>.Instance.SpawnGroups.Add(g);var point=new BaseSpawnPoint();point.transform.Parent=g.transform;var s=new SpawnPointInstance{Entity=e,parentSpawnPointUser=g,parentSpawnPoint=point};g.SpawnInstances.Add(s);g.prefabs.Add(new SpawnGroup.SpawnEntry{prefab=new GameObjectRef{resourcePath=e.PrefabName}});e.Components[typeof(SpawnPointInstance)]=s;}
 private ItemPickup Pickup(string key="1"){var e=new ItemPickup{Key=key,PrefabName=CatalystPickupPrefabs.Keys.First()};e.itemDef=new ItemDefinition{shortname="keycard_red"};e.item=new Item{amount=1,info=e.itemDef,World=e};Natural(e);BaseNetworkable.serverEntities.Add(e);Row("pickup_reward_rules","rule_id","red","target_prefab",e.PrefabName,"pool_id","red","enabled",true);Pool("red",1);return e;}
 private void NativePick(ItemPickup w,BasePlayer player,bool cancel=false,bool overflow=false){CatalystPickup s;CatalystPickupPre(w,new BaseEntity.RPCMessage{player=player},out s);if(!cancel){var item=w.item;w.item=null;item.World=null;if(overflow)item.Drop(new Vector3(),new Vector3());else{item.parent=player.inventory.containerMain;item.parent.itemList.Add(item);}CatalystGivePost(player,item,BaseEntity.GiveItemReason.PickedUp,true);}CatalystPickupPost(s,true);CatalystPickupFinal(null,s);}
 private LootContainer Crate(bool locked=false){LootContainer e=locked?new HackableLockedCrate():new LootContainer();e.Key="100";e.PrefabName="military";Natural(e);BaseNetworkable.serverEntities.Add(e);Row("loot_container_rules","rule_id","crate","target_prefab",e.PrefabName,"pool_id","crate","chance",1f,"location_kind","any","enabled",true);Pool("crate",1);return e;}
 public static void Main(){var boot=new Plugin();var p=boot.Fresh();var player=p.Player();var pickup=p.Pickup();p.NativePick(pickup,player,true);Check(p.catalystStore.Receipts.Count==0,"cancelled native pickup grants nothing");p.NativePick(pickup,player);Check(player.inventory.containerMain.itemList.Count(i=>i.Id==CatalystId)==1,"successful pickup grants once");p.NativePick(pickup,player,true);Check(p.catalystStore.Receipts.Count==1,"duplicate RPC cannot settle twice");
 p=boot.Fresh();player=p.Player();pickup=p.Pickup();pickup.Components.Clear();p.NativePick(pickup,player);Check(p.catalystStore.Receipts.Count==0,"admin identical prefab lacks native provenance");
 p=boot.Fresh();player=p.Player();pickup=p.Pickup();var relation=(SpawnPointInstance)pickup.Components[typeof(SpawnPointInstance)];((SpawnGroup)relation.parentSpawnPointUser).temporary=true;Check(!p.CatalystNaturalMap(pickup),"temporary activity spawn is closed");((SpawnGroup)relation.parentSpawnPointUser).temporary=false;SingletonComponent<SpawnHandler>.Instance.SpawnGroups.Clear();Check(!p.CatalystNaturalMap(pickup),"unregistered forged spawn group is closed");
 p=boot.Fresh();player=p.Player();pickup=p.Pickup();player.inventory.containerMain.Capacity=0;player.inventory.containerBelt.Capacity=0;p.NativePick(pickup,player,false,true);Check(Item.All.Count(i=>i.Id==CatalystId&&i.World!=null)==1,"original and reward overflow still settle once");
 p=boot.Fresh();player=p.Player();pickup=p.Pickup();p.FailWrite=1;p.NativePick(pickup,player);Check(p.catalystStorageFailed&&!Item.All.Any(i=>i.Id==CatalystId),"storage failure closes delivery");
 p=boot.Fresh();player=p.Player();pickup=p.Pickup();player.inventory.containerMain.Capacity=player.inventory.containerBelt.Capacity=0;Item.FailDrop=true;p.NativePick(pickup,player);Check(p.catalystHeldRewards.Count==1,"failed drop preserves actual reward");ulong uid=p.catalystHeldRewards.Values.Single().uid;p.CatalystRetry();Check(p.catalystHeldRewards.Values.Single().uid==uid,"retry never creates replacement reward");Item.FailDrop=false;p.CatalystRetry();Check(p.catalystHeldRewards.Count==0&&Item.All.Count(i=>i.Id==CatalystId)==1,"later delivery uses preserved actual UID");
 p=boot.Fresh();var crate=p.Crate(true);p.CatalystLootGeneration(crate);Check(crate.inventory.itemList.Count==0,"locked crate does not materialize before unlock");((HackableLockedCrate)crate).Hacked=true;CatalystHackPost((HackableLockedCrate)crate,true);Check(crate.inventory.itemList.Count==1,"unlock delivers reserved result");p.CatalystLootAvailable(crate);Check(crate.inventory.itemList.Count==1,"opening same crate never rerolls");crate.inventory.itemList.Clear();p.CatalystLootGeneration(crate);Check(crate.inventory.itemList.Count==1&&p.catalystStore.Generations[crate.Key]==2,"native refresh creates independent new generation");
 p=boot.Fresh();crate=p.Crate();p.Table.First(r=>S(r,"table")=="loot_container_rules")["chance"]=0; p.CatalystLootGeneration(crate);var before=p.Durable;p.CatalystLootAvailable(crate);Check(crate.inventory.itemList.Count==0&&p.catalystStore.Receipts.Values.Single().State=="delivered","losing roll is persisted");p.catalystStore=JsonConvert.DeserializeObject<CatalystStore>(before);p.CatalystLootAvailable(crate);Check(p.catalystStore.Receipts.Count==1&&crate.inventory.itemList.Count==0,"reload cannot redraw losing roll");
 p=boot.Fresh();p.Pool("distribution",1,80);p.Pool("distribution",2,20);Check(I(p.CatalystDraw("distribution",0.799f),"amount")==1&&I(p.CatalystDraw("distribution",0.8f),"amount")==2,"80/20 probability boundary");
 p=boot.Fresh();crate=p.Crate();crate.inventory.Reject=true;p.CatalystLootGeneration(crate);Check(p.catalystHeldRewards.Count==1,"external move refusal retains current generation reward");p.CatalystLootGeneration(crate);Check(p.catalystStore.Receipts.Values.Count(r=>r.State=="superseded")==1,"refresh retires old queued reward without replacing vanilla contents");p.CatalystRetry();Check(p.catalystStore.Receipts.Values.Count(r=>r.State=="superseded")==1,"old undelivered generation cannot enter refresh");p=boot.Fresh();player=p.Player();pickup=p.Pickup();CatalystPickup denied;CatalystPickupPre(pickup,new BaseEntity.RPCMessage{player=player},out denied);var original=pickup.item;pickup.item=null;original.World=null;CatalystGivePost(player,original,BaseEntity.GiveItemReason.PickedUp,false);CatalystPickupPost(denied,true);Check(p.catalystStore.Receipts.Count==0,"blocked original GiveItem never grants catalyst");
 p=boot.Fresh();player=p.Player();pickup=p.Pickup();var s=(SpawnPointInstance)pickup.Components[typeof(SpawnPointInstance)];s.parentSpawnPoint.transform.Parent=null;Check(!p.CatalystNaturalMap(pickup),"detached point cannot spoof map provenance");
 p=boot.Fresh();player=p.Player();p.catalystStore.Receipts["recovery"]=new CatalystReceipt{ItemId=CatalystId,Amount=1,Player=1,RewardUid="99999",State="materialized"};p.RecoverCatalystRewards();p.CatalystRetry();Check(!Item.All.Any(i=>i.Id==CatalystId)&&p.catalystStore.Receipts["recovery"].State=="materialized","unknown UID is auditable, never recreated");var actual=p.CreateCustom(CatalystId,1);actual.parent=player.inventory.containerMain;actual.parent.itemList.Add(actual);p.catalystStore.Receipts["recovery"].RewardUid=actual.uid.ToString();p.RecoverCatalystRewards();Check(p.catalystStore.Receipts["recovery"].State=="delivered"&&Item.All.Count(i=>i.Id==CatalystId)==1,"recovery sees same attached UID and does not replay");
p=boot.Fresh();crate=p.Crate();crate.inventory.Capacity=0;p.CatalystLootGeneration(crate);Check(p.catalystHeldRewards.Count==0&&p.catalystStore.Receipts.Values.Single().State=="skipped","full container persists skipped whole bundle");crate.inventory.Capacity=30;p.CatalystRetry();Check(!Item.All.Any(i=>i.Id==CatalystId),"clearing slots does not retroactively refill reward");
 p=boot.Fresh();ValidateCatalystStore(p.catalystStore);p.catalystStore.Version=2;bool invalid=false;try{ValidateCatalystStore(p.catalystStore);}catch{invalid=true;}Check(invalid,"unknown storage version fails closed");p.catalystStore.Version=1;p.catalystStore.Receipts=null;invalid=false;try{ValidateCatalystStore(p.catalystStore);}catch{invalid=true;}Check(invalid,"null receipt dictionary rejected without overwriting");

 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/patrol helicopter/heli_crate.prefab";crate.OwnerID=100;
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;
 var ordinary=new Item{Id="native.gun",amount=3};ordinary.parent=crate.inventory;crate.inventory.itemList.Add(ordinary);var originalUid=ordinary.uid;
 var exact=crate;p.HeliChallenge=new IntegrationPlugin{Handler=(method,args)=>method=="CatalystRewardSource"&&ReferenceEquals(args[0],exact)?"flight":null};
 Check(!p.ApplyBossCatalyst(crate,"heli","wrong")&&p.catalystStore.Receipts.Count==0,"wrong event token cannot mint boss reward");
 Check(p.ApplyBossCatalyst(crate,"heli","flight")&&crate.inventory.itemList.Count==2,"owned heli reward gets appended catalyst");
 Check(ordinary.uid==originalUid&&ordinary.amount==3&&ordinary.parent==crate.inventory&&crate.OwnerID==100,"ordinary UID/amount and ownership retained");
 p.ApplyBossCatalyst(crate,"heli","flight");p.CatalystLootGeneration(crate);Check(crate.inventory.itemList.Count==2&&p.catalystStore.Receipts.Count==1,"producer duplicate and map refill cannot reroll boss");
 var receipt=p.catalystStore.Receipts.Single();var saved=p.Durable;p.catalystStore=JsonConvert.DeserializeObject<CatalystStore>(saved);p.ApplyBossCatalyst(crate,"heli","flight");Check(crate.inventory.itemList.Count==2,"reload keeps boss settlement tombstone");
 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/m2bradley/bradley_crate.prefab";crate.OwnerID=0x7A11000000000001;
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;exact=crate;bool inputOpen=true;
 p.TankChallenge=new IntegrationPlugin{Handler=(method,args)=>method=="CatalystRewardSource"&&ReferenceEquals(args[0],exact)&&inputOpen?"battle":null};
 Check(p.ApplyBossCatalyst(crate,"tank","battle")&&crate.inventory.itemList.Single().Id==CatalystId,"tank source allowed only while native input open");inputOpen=false;
 Check(!p.ApplyBossCatalyst(crate,"tank","battle")&&crate.inventory.itemList.Count==1,"closed tank input cannot be reopened by adapter");
 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/m2bradley/bradley_crate.prefab";
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;p.CatalystObserveNativeBoss(crate);
 Check(p.catalystStore.Receipts.Count==0,"admin same-prefab birth without native death chain rejected");
 p.NativeDeath("tank",()=>p.CatalystObserveNativeBoss(crate));Check(crate.inventory.itemList.Count==1,"real native Bradley death chain accepted without map spawn relation");
 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/patrol helicopter/heli_crate.prefab";
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;
 new OtherEventPlugin().Drop(()=>p.NativeDeath("heli",()=>p.CatalystObserveNativeBoss(crate)));Check(p.catalystStore.Receipts.Count==0,"other plugin native death chain not adopted as natural boss");
 p.DomeEvent=new IntegrationPlugin{Handler=(method,args)=>method=="IsSpawningRewards"?(object)true:null};p.NativeDeath("heli",()=>p.CatalystObserveNativeBoss(crate));Check(p.catalystStore.Receipts.Count==0,"other registered event creation scope rejected");
 p.DomeEvent=null;p.NativeDeath("heli",()=>p.CatalystObserveNativeBoss(crate));Check(crate.inventory.itemList.Count==1,"native helicopter after event scope ends accepted");
 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/patrol helicopter/heli_crate.prefab";
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;
 p.NativeDeath("heli",()=>p.CatalystObserveNativeBoss(crate),cancelled:true);Check(p.catalystStore.Receipts.Count==0,"cancelled native death never authorizes crates");
 p.NativeDeath("heli",()=>p.CatalystObserveNativeBoss(crate),fail:true);Check(p.catalystStore.Receipts.Count==0&&catalystBossDeathScope==null,"throwing native death never awards and clears scope");
 p.NativeDeath("tank",()=>p.CatalystObserveNativeBoss(crate));Check(p.catalystStore.Receipts.Count==0,"wrong parent boss type rejected");
 p.NativeDeath("heli",()=>new OtherEventPlugin().Drop(()=>p.CatalystObserveNativeBoss(crate)));Check(p.catalystStore.Receipts.Count==0,"plugin-generated extra box inside native death scope rejected");
 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/patrol helicopter/heli_crate.prefab";
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;exact=crate;p.HeliChallenge=new IntegrationPlugin{Handler=(method,args)=>method=="CatalystRewardSource"&&ReferenceEquals(args[0],exact)?"flight":null};
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["chance"]=0.5;UnityEngine.Random.value=0.9f;
 p.ApplyBossCatalyst(crate,"heli","flight");UnityEngine.Random.value=0.01f;p.ApplyBossCatalyst(crate,"heli","flight");Check(crate.inventory.itemList.Count==0&&p.catalystStore.Receipts.Values.Single().Amount==0,"50 percent miss persisted and never redrawn");
 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/patrol helicopter/heli_crate.prefab";
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;exact=crate;p.HeliChallenge=new IntegrationPlugin{Handler=(method,args)=>method=="CatalystRewardSource"&&ReferenceEquals(args[0],exact)?"flight":null};crate.inventory.Capacity=1;
 ordinary=new Item{Id="native.gun",amount=7,parent=crate.inventory};crate.inventory.itemList.Add(ordinary);
 p.ApplyBossCatalyst(crate,"heli","flight");Check(crate.inventory.itemList.Count==1&&ordinary.amount==7&&p.catalystStore.Receipts.Values.Single().State=="skipped","full boss crate preserves ordinary loot and persists skip");crate.inventory.Capacity=2;p.ApplyBossCatalyst(crate,"heli","flight");Check(crate.inventory.itemList.Count==1,"later free boss slot never backfills a skipped roll");
 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/m2bradley/bradley_crate.prefab";
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;exact=crate;inputOpen=true;p.TankChallenge=new IntegrationPlugin{Handler=(method,args)=>method=="CatalystRewardSource"&&ReferenceEquals(args[0],exact)&&inputOpen?"battle":null};crate.inventory.Reject=true;
 p.ApplyBossCatalyst(crate,"tank","battle");Check(p.catalystHeldRewards.Count==1,"tank refusal keeps actual item during native input window");inputOpen=false;crate.inventory.Reject=false;p.CatalystRetry();Check(crate.inventory.itemList.Count==0&&p.catalystHeldRewards.Count==0&&p.catalystStore.Receipts.Values.Single().State=="skipped","closed native window retires undelivered item instead of bypassing protection");
 p=boot.Fresh();crate=p.Crate();crate.PrefabName="assets/prefabs/npc/patrol helicopter/heli_crate.prefab";
 p.Table.First(r=>S(r,"table")=="loot_container_rules")["target_prefab"]=crate.PrefabName;exact=crate;p.HeliChallenge=new IntegrationPlugin{Handler=(method,args)=>method=="CatalystRewardSource"&&ReferenceEquals(args[0],exact)?"flight":null};p.FailWrite=1;
 Check(!p.ApplyBossCatalyst(crate,"heli","flight")&&crate.inventory.itemList.Count==0&&!Item.All.Any(i=>i.Id==CatalystId),"boss durable reserve failure closes material creation");
 p=boot.Fresh();player=p.Player();pickup=p.Pickup();p.FailWrite=2;p.NativePick(pickup,player);Check(p.catalystStorageFailed&&p.catalystHeldRewards.Count==1&&!player.inventory.containerMain.itemList.Any(i=>i.Id==CatalystId),"materialization persistence failure never exposes a reward");p.CatalystRetry();Check(!player.inventory.containerMain.itemList.Any(i=>i.Id==CatalystId),"failed storage blocks later retries");
 p=boot.Fresh();player=p.Player();pickup=p.Pickup();p.FailWrite=3;p.NativePick(pickup,player);Check(p.catalystStorageFailed&&player.inventory.containerMain.itemList.Count(i=>i.Id==CatalystId)==1,"completion write failure keeps already delivered exact item");p.catalystStore=JsonConvert.DeserializeObject<CatalystStore>(p.Durable);p.catalystStorageFailed=false;p.catalystHeldRewards.Clear();p.RebuildCatalystIndex();p.RecoverCatalystRewards();p.CatalystRetry();Check(p.catalystStore.Receipts.Values.Single().State=="delivered"&&Item.All.Count(i=>i.Id==CatalystId)==1,"reload after completion failure recognizes attached UID and never duplicates");
 Console.WriteLine("PASS: production catalyst pickup, natural provenance, once-only rewards, overflow, durable loss, storage failure, unlock and generation settlement; boss provenance, ordinary loot preservation, duplicate/reload/miss/full/storage and sealed-input boundaries");}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/zao-pills/ZaoPills.Catalyst.cs').read_text()
    excluded = ('private void InitCatalyst()', 'private void StartCatalyst()', 'private void CatalystPatch(', 'private void StopCatalyst()')
    for marker in excluded:
        source = source.replace(member(source, marker), '')
    # Behavior tests inject storage failures; real framed journal/checkpoint I/O is tested separately.
    start = source.index('// Each delivery transition')
    end = source.index('private void ResetCatalystState()', start)
    source = source[:start] + r'''private void SaveCatalystState(bool force=false){if(catalystStorageFailed)return;try{WriteJsonAtomically("mock",catalystStore);}catch{catalystStorageFailed=true;}}
private void SaveCatalystReceipt(string key){IndexCatalystReceipt(key);SaveCatalystState();}
''' + source[end:]
    source = source.replace('ZaoPills', 'Plugin')
    with tempfile.TemporaryDirectory(prefix='zao-catalyst-test-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(FIXTURE + source + TESTS)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
        props = ET.SubElement(project, 'PropertyGroup')
        for key, value in {'TargetFramework': 'net8.0', 'OutputType': 'Exe', 'ImplicitUsings': 'disable', 'Nullable': 'disable', 'NoWarn': '0649'}.items():
            ET.SubElement(props, key).text = value
        ref = ET.SubElement(ET.SubElement(project, 'ItemGroup'), 'Reference', Include='Newtonsoft.Json')
        ET.SubElement(ref, 'HintPath').text = str(ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll')
        target = work / 'Tests.csproj'
        ET.ElementTree(project).write(target, encoding='unicode')
        subprocess.run([args.dotnet, 'run', '--project', str(target), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
