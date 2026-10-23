#!/usr/bin/env python3
"""Execute the actual OilRigCards source against deterministic game/storage doubles.
No deployment or runtime data touched. Requires .NET 8 SDK; --dotnet overrides executable.
"""
import argparse
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
STUBS = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Runtime.CompilerServices;
namespace UnityEngine {
 public static class Random { public static float value = .05f; }
 public class Transform { public Vector3 position = new Vector3(); public Transform parent;
  public bool IsChildOf(Transform other) { for(var p=this;p!=null;p=p.parent)if(ReferenceEquals(p,other))return true; return false; }
 }
 public enum FindObjectsInactive { Exclude } public enum FindObjectsSortMode { None }
 public static class Object { public static List<object> Objects=new List<object>();public static T[] FindObjectsByType<T>(FindObjectsInactive i,FindObjectsSortMode s)=>Objects.OfType<T>().ToArray(); }
 public class Vector3 { public float x, y, z; }
}
public static class World { public static int Seed=1, Size=4500; }
public static class SaveRestore { public static DateTime SaveCreatedTime = new DateTime(2026,9,26,0,0,0,DateTimeKind.Utc);
 [MethodImpl(MethodImplOptions.NoInlining)]public static void SpawnMapEntities(Action a){a();GC.KeepAlive(a);}
}
public class NetID { public ulong Value; }
public class Net { public NetID ID = new NetID(); }
public class MonumentInfo { public UnityEngine.Transform transform=new UnityEngine.Transform(); }
public class TerrainPath { internal List<MonumentInfo> Monuments=new List<MonumentInfo>(); }
public static class TerrainMeta { public static TerrainPath Path=new TerrainPath(); }
public class SpawnGroup {
 public MonumentInfo Monument; public UnityEngine.Transform transform=new UnityEngine.Transform();
 public List<SpawnPointInstance> SpawnInstances=new List<SpawnPointInstance>();
 [MethodImpl(MethodImplOptions.NoInlining)]public void Spawn(Action action){action();GC.KeepAlive(this);}
}
public class BaseSpawnPoint { public UnityEngine.Transform transform=new UnityEngine.Transform(); }
public class SpawnPointInstance { internal object Entity; internal object parentSpawnPointUser; internal BaseSpawnPoint parentSpawnPoint; }
public class SpawnHandler { [MethodImpl(MethodImplOptions.NoInlining)]public void Spawn(Action a){a();GC.KeepAlive(this);} }
public class CargoShip { [MethodImpl(MethodImplOptions.NoInlining)]public void SpawnCrate(Action a){a();GC.KeepAlive(this);} }
public class CH47HelicopterAIController { [MethodImpl(MethodImplOptions.NoInlining)]public void DropCrate(Action a){a();GC.KeepAlive(this);} }
public class BradleyAPC { [MethodImpl(MethodImplOptions.NoInlining)]public void OnDied(Action a){a();GC.KeepAlive(this);} }
public class PatrolHelicopter { [MethodImpl(MethodImplOptions.NoInlining)]public void OnDied(Action a){a();GC.KeepAlive(this);} }
public class LootContainer {
 public Net net; public ItemContainer inventory = new ItemContainer(); public string PrefabName="test/locked";
 public object Component; public T GetComponent<T>() where T:class => Component as T;
 public bool IsDestroyed; public UnityEngine.Transform transform = new UnityEngine.Transform();
}
public class ItemContainer {
 public void MarkDirty(){}
 static int ids; public int uid=++ids; public int capacity=30; public List<Item> itemList = new List<Item>();
}
public class Definition { public string shortname; }
public class Item {
 static int ids; public int uid=++ids; public ulong skin; public Definition info; public int amount=1; public string name;
 public ItemContainer parent; public bool Removed;
 public void MarkDirty() {}
 public bool MoveToContainer(ItemContainer container,int slot,bool stack) {
  if(container.itemList.Count>=container.capacity)return false;
  RemoveFromContainer(); parent=container;container.itemList.Add(this); return true;
 }
 public void RemoveFromContainer() { if(parent!=null)parent.itemList.Remove(this);parent=null; }
 public void Remove() { RemoveFromContainer();Removed=true; }
}
public static class ItemManager { public static Item CreateByName(string name,int count,ulong skin) => new Item { info=new Definition{shortname=name},amount=count,skin=skin }; }
public class Inventory { public ItemContainer containerMain=new ItemContainer(); }
public class BasePlayer { public string UserIDString="test"; public Inventory inventory=new Inventory(); }
namespace Oxide.Core.Plugins {
 [AttributeUsage(AttributeTargets.Field)]public class PluginReferenceAttribute:Attribute {}
 public class Plugin { public bool IsLoaded=true; public bool RewardScope; public object Call(string method)=>RewardScope; }
 public class FakeBetterLoot:Plugin { private static bool Initialized; public static void SetReady(bool ready)=>Initialized=ready; }
}
namespace Oxide.Core {
 public static class Interface { public static OxideApi Oxide=new OxideApi(); }
 public class OxideApi { public Store DataFileSystem=new Store(); public string DataDirectory=>DataFileSystem.Directory; }
 public class Store {
  public string Directory=System.IO.Path.Combine(Environment.GetEnvironmentVariable("PLUGIN_TEST_DATA"),Guid.NewGuid().ToString("N")); public bool Fail;
  string PathFor(string key)=>System.IO.Path.Combine(Directory,key+".json");
  static JsonSerializerOptions options=new JsonSerializerOptions{IncludeFields=true};
  public bool ExistsDatafile(string key)=>System.IO.File.Exists(PathFor(key));
  public T ReadObject<T>(string key)=>JsonSerializer.Deserialize<T>(System.IO.File.ReadAllText(PathFor(key)),options);
  public void WriteObject<T>(string key,T data) { if(Fail)throw new Exception("injected write failure"); System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathFor(key)));System.IO.File.WriteAllText(PathFor(key),JsonSerializer.Serialize(data,options)); }
 }
}
namespace Oxide.Plugins {
 [AttributeUsage(AttributeTargets.Class)] public class InfoAttribute:Attribute { public InfoAttribute(string a,string b,string c){} }
 [AttributeUsage(AttributeTargets.Class)] public class DescriptionAttribute:Attribute { public DescriptionAttribute(string a){} }
 [AttributeUsage(AttributeTargets.Method)] public class ChatCommandAttribute:Attribute { public ChatCommandAttribute(string a){} }
 public class Configuration { public T ReadObject<T>()=>default(T);public void WriteObject<T>(T o,bool b){} }
 public class Permission {public void RegisterPermission(string p,object o){}public bool UserHasPermission(string u,string p)=>true;}
 public class Timer {public Queue<Action> ticks;public void Once(float delay,Action action)=>ticks.Enqueue(action);}
 public class RustPlugin {
  protected Timer timer;public RustPlugin(){timer=new Timer{ticks=ticks};}
  protected Configuration Config=new Configuration();protected Permission permission=new Permission();
  protected virtual void LoadDefaultConfig(){}protected virtual void LoadConfig(){}protected void PrintError(string s){}
  protected void SendReply(BasePlayer p,string s){} protected void PrintWarning(string s){}
  public Queue<Action> ticks=new Queue<Action>();protected void NextTick(Action action)=>ticks.Enqueue(action);
  public void FlushTicks(){while(ticks.Count>0)ticks.Dequeue()();}
 }
}
'''
TESTS = r'''
using System;
using System.Collections.Generic;
using System.Linq;
namespace Oxide.Plugins {
 public class OtherPlugin:RustPlugin {
  [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
  public void BorrowNative(SpawnGroup group,Action action){group.Spawn(action);GC.KeepAlive(this);}
 }
 public partial class OilRigCards {
  static int checks;
  static void Check(bool condition,string label) { if(!condition)throw new Exception(label);checks++; }
  static bool Ok(object obj) => (bool)((Dictionary<string,object>)obj)["ok"];
  static OilRigCards Start(bool enabled=true) {
   var p=new OilRigCards {settings=new Settings{Enabled=enabled,EnableNativeAdapter=true}};p.OnServerInitialized();return p;
  }
  static LootContainer Crate(ulong id) { var c=new LootContainer(); if(id!=0)c.net=new Net{ID=new NetID{Value=id}};return c; }
  static void Fresh() { Oxide.Core.Interface.Oxide.DataFileSystem=new Oxide.Core.Store();UnityEngine.Random.value=.05f;UnityEngine.Object.Objects.Clear();TerrainMeta.Path=new TerrainPath(); }
 static void GrowPolicyJournal(RecordJournal journal,string key,object record){var body=Newtonsoft.Json.Linq.JObject.FromObject(record);body["fixture_padding"]=new string('x',60000);while(journal.Bytes<4L*1024*1024)journal.Append(key,body);}
  public static void Main() {
   Fresh(); var p=Start(false);Check(p.CreateCard("easy")==null && !p.IsReady(),"disabled creates nothing");
   var snapshot=p.GetCardSkins();Check(snapshot!=null&&snapshot.Count==4,"disabled read-only skin API remains available");
   snapshot["easy"]=1;Check(p.GetCardSkins()["easy"]!=1,"skin API returns independent copy");
   var originalEasy=p.settings.Skins["easy"];p.settings.Skins["easy"]=p.settings.Skins["medium"];
   Check(p.GetCardSkins()==null,"invalid duplicate skins not exported");p.settings.Skins["easy"]=originalEasy;
   Check(p.IdentifyCard(ItemManager.CreateByName("keycard_red",1,originalEasy))=="easy","disabled valid card stays identifiable");
   p.settings.Enabled=true;
   Check(p.IdentifyCard(ItemManager.CreateByName("keycard_red",1,0))==null,"ordinary red not card");
   Check(p.IdentifyCard(ItemManager.CreateByName("wood",1,p.settings.Skins["easy"]))==null,"wrong base not card");
   foreach(var tier in new[]{"easy","medium","hard","elite"})Check(p.IdentifyCard(p.CreateCard(tier))==tier,"four identities");
   var cancelled=Crate(0);p.RegisterEventCrate(cancelled,"cancel","dome",null);p.CancelEventCrate(cancelled,"cancel");
   Check(!Ok(p.RegisterEventCrate(cancelled,"cancel2","dome",null)),"cancel does not reroll same prespawn instance");
   var a=Crate(0);Check(Ok(p.RegisterEventCrate(a,"event","oilrig","hard")),"pre-spawn registration");
   Check(!Ok(p.RegisterNativeCrate(a,"wild_locked")),"explicit event beats wild source");
   Check(!Ok(p.FinalizeEventCrate(a)),"cannot finalize before spawn");
   a.net=new Net{ID=new NetID{Value=1}};p.OnEntitySpawned(a);
   Check(p.ledger.Records.Count==1,"spawn persists reservation before victory");
   Check(Ok(p.FinalizeEventCrate(a)) && p.IdentifyCard(a.inventory.itemList.Single())=="elite","hard -> elite");
   Check(Ok(p.FinalizeEventCrate(a))&&a.inventory.itemList.Count==1,"repeat finalization no duplicate");
   Check(!Ok(p.CancelEventCrate(a,"event")),"no rollback after commit");
   var reload=Start();Check(!Ok(reload.RegisterEventCrate(a,"event","oilrig","hard")),"reload tombstone prevents reroll");
   Check(!Ok(reload.FinalizeEventCrate(a))&&a.inventory.itemList.Count==1,"reload no refill");
   p.OnEntityKill(a);Check(!Ok(p.RegisterEventCrate(Crate(1),"new","oilrig","elite")),"same-map netID reuse rejected");
   var b=Crate(2);var normal=ItemManager.CreateByName("wood",10,0);normal.MoveToContainer(b.inventory,-1,false);
   var unrelated=p.CreateCard("medium");unrelated.MoveToContainer(b.inventory,-1,false);
   Check(Ok(p.RegisterNativeCrate(b,"wild_locked"))&&Ok(p.FinalizeEventCrate(b)),"native 10 percent");
   var original=b.inventory.itemList.Last();Check(Ok(p.RegisterEventCrate(b,"convert","oilrig","medium")),"reserve native conversion");
   Check(b.inventory.itemList.Contains(original),"reserve does not remove old card");
   Check(Ok(p.CancelEventCrate(b,"convert"))&&b.inventory.itemList.Contains(original),"cancel restores original record without touching card");
   Check(Ok(p.RegisterEventCrate(b,"convert","oilrig","medium"))&&Ok(p.FinalizeEventCrate(b)),"convert finalize");
   Check(!b.inventory.itemList.Contains(original)&&b.inventory.itemList.Contains(unrelated)&&b.inventory.itemList.Contains(normal),"only exact overlay UID removed");
   Check(b.inventory.itemList.Count==3&&p.IdentifyCard(b.inventory.itemList.Last())=="hard","conversion no double card");
   var c=Crate(3);p.RegisterNativeCrate(c,"wild_locked");p.FinalizeEventCrate(c);c.inventory.itemList.Single().Remove();
   Check(!Ok(p.RegisterEventCrate(c,"stolen","oilrig","elite")),"taken native card rejects conversion before consuming entry");
   UnityEngine.Random.value=.15f;var d=Crate(4);p.RegisterNativeCrate(d,"wild_locked");p.FinalizeEventCrate(d);
   Check(d.inventory.itemList.Count==0,"10 percent miss");p.RegisterEventCrate(d,"upgrade","oilrig","elite");p.FinalizeEventCrate(d);
   Check(p.IdentifyCard(d.inventory.itemList.Single())=="elite","same draw 20 percent elite -> elite");
   UnityEngine.Random.value=.25f;var e=Crate(5);p.RegisterEventCrate(e,"miss","oilrig","easy");p.FinalizeEventCrate(e);
   Check(e.inventory.itemList.Count==0,"20 percent miss no guarantee");
   UnityEngine.Random.value=.05f;var f=Crate(6);p.RegisterEventCrate(f,"dome","dome",null);p.FinalizeEventCrate(f);
   Check(p.IdentifyCard(f.inventory.itemList.Single())=="medium","dome medium");
   Check(!Ok(p.RegisterEventCrate(Crate(7),"x","helicopter","easy")),"unapproved source rejected");
   var full=Crate(8);full.inventory.capacity=48;for(int n=0;n<48;n++)ItemManager.CreateByName("wood",1,0).MoveToContainer(full.inventory,-1,false);p.RegisterEventCrate(full,"full","oilrig","easy");
   var fullResult=(Dictionary<string,object>)p.FinalizeEventCrate(full);
   Check(Ok(fullResult)&&(bool)fullResult["committed"]&&(string)fullResult["outcome"]=="terminal_no_card","full terminal permits event unlock");full.inventory.capacity=49;p.FinalizeEventCrate(full);Check(full.inventory.itemList.Count==48,"full does not retry");
   var interrupted=Crate(9);p.RegisterEventCrate(interrupted,"crash","oilrig","easy");p.live[interrupted].State="committed";p.Save();
   Check(!Ok(p.FinalizeEventCrate(interrupted))&&interrupted.inventory.itemList.Count==0,"committed interruption not reissued");
   var broken=Crate(10);p.RegisterEventCrate(broken,"write","oilrig","easy");Oxide.Core.Interface.Oxide.DataFileSystem.Fail=true;
   Check(!Ok(p.FinalizeEventCrate(broken))&&broken.inventory.itemList.Count==0&&!p.IsReady(),"write failure locks before item emission");
   Oxide.Core.Interface.Oxide.DataFileSystem.Fail=false;SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddDays(1);var nextMap=Start();
   Check(nextMap.ledger.Records.Count==0,"new map does not bind old ids");
   var reused=Crate(1);Check(Ok(nextMap.RegisterEventCrate(reused,"newmap","oilrig","easy")),"new-map ID safe new lifecycle");

   Fresh();p=Start();
   var moved=Crate(20);p.RegisterEventCrate(moved,"settling-position","oilrig","easy");
   var firstFingerprint=p.live[moved].Fingerprint;
   moved.transform.position.x+=.001f;moved.transform.position.y-=.2f;moved.transform.position.z+=.03f;
   Check(MatchesFingerprint(firstFingerprint,moved),"position drift preserves prefab/container lifecycle");
   Check(Ok(p.RegisterEventCrate(moved,"settling-position","oilrig","easy")),"repeat reservation tolerates physics settling");
   Check(Ok(p.FinalizeEventCrate(moved))&&moved.inventory.itemList.Count==1,"settled crate finalizes original roll");
   moved.transform.position.y-=.005f;
   Check(Ok(p.FinalizeEventCrate(moved))&&moved.inventory.itemList.Count==1,"further movement does not duplicate card");
   Check(p.live[moved].Fingerprint==firstFingerprint,"original position retained for audit");
   var altered=Crate(21);p.RegisterEventCrate(altered,"identity-change","oilrig","easy");
   var oldPrefab=altered.PrefabName;altered.PrefabName="changed/prefab";
   Check(!MatchesFingerprint(p.live[altered].Fingerprint,altered)&&!Ok(p.RegisterEventCrate(altered,"identity-change","oilrig","easy"))&&!Ok(p.FinalizeEventCrate(altered)),"prefab change refused without rewards");
   altered.PrefabName=oldPrefab;var oldInventory=altered.inventory;altered.inventory=new ItemContainer();
   Check(!MatchesFingerprint(p.live[altered].Fingerprint,altered)&&!Ok(p.RegisterEventCrate(altered,"identity-change","oilrig","easy"))&&!Ok(p.FinalizeEventCrate(altered)),"inventory UID change refused without rewards");
   Check(oldInventory.itemList.Count==0&&altered.inventory.itemList.Count==0&&p.live[altered].State=="reserved","identity rejection leaves roll uncommitted");
   var impostor=Crate(21);impostor.inventory=oldInventory;
   Check(MatchesFingerprint(p.live[altered].Fingerprint,impostor)&&!Ok(p.FinalizeEventCrate(impostor))&&!Ok(p.RegisterEventCrate(impostor,"identity-change","oilrig","easy")),"same net ID prefab and container cannot replace live reference");
   Check(!MatchesFingerprint(null,moved)&&!MatchesFingerprint("bad",moved),"missing or malformed fingerprint rejected");
   Fresh();p=Start();p.settings.EnableNativeAdapter=false;p.settings.EnableBossAdapter=true;
   var bossTank=Crate(90);bossTank.PrefabName="assets/prefabs/npc/m2bradley/bradley_crate.prefab";
   UnityEngine.Random.value=.069f;new BradleyAPC().OnDied(()=>p.OnEntitySpawned(bossTank));p.FlushTicks();
   Check(p.IdentifyCard(bossTank.inventory.itemList.Single())=="medium","native tank 6.9 percent hits medium with wild adapter off");
   Check(Ok(p.ApplyBossCard(bossTank,"boss_tank"))&&bossTank.inventory.itemList.Count==1,"boss API after native finalize never duplicates");
   var tankMiss=Crate(91);tankMiss.PrefabName=bossTank.PrefabName;UnityEngine.Random.value=.07f;
   Check(Ok(p.ApplyBossCard(tankMiss,"boss_tank"))&&tankMiss.inventory.itemList.Count==0,"tank exact 7 percent boundary misses");
   UnityEngine.Random.value=0;Check(Ok(p.ApplyBossCard(tankMiss,"boss_tank"))&&tankMiss.inventory.itemList.Count==0,"tank miss cannot reroll");
   var bossHeli=Crate(92);bossHeli.PrefabName="assets/prefabs/npc/patrol helicopter/heli_crate.prefab";
   UnityEngine.Random.value=.099f;new PatrolHelicopter().OnDied(()=>p.OnEntitySpawned(bossHeli));p.FlushTicks();
   Check(p.IdentifyCard(bossHeli.inventory.itemList.Single())=="medium","native heli 9.9 percent hits medium");
   var heliMiss=Crate(93);heliMiss.PrefabName=bossHeli.PrefabName;UnityEngine.Random.value=.10f;
   Check(Ok(p.ApplyBossCard(heliMiss,"boss_heli"))&&heliMiss.inventory.itemList.Count==0,"heli exact 10 percent boundary misses");
   Check(!Ok(p.ApplyBossCard(heliMiss,"boss_tank")),"boss API rejects source prefab mismatch");
   var bossCopy=Crate(94);bossCopy.PrefabName=bossHeli.PrefabName;UnityEngine.Random.value=0;
   p.OnEntitySpawned(bossCopy);p.FlushTicks();Check(bossCopy.inventory.itemList.Count==0,"unproven boss prefab gets no automatic card");
   var scoped=Crate(95);scoped.PrefabName=bossTank.PrefabName;
   p.MobileEventCombat=new Oxide.Core.Plugins.Plugin{RewardScope=true};new BradleyAPC().OnDied(()=>p.OnEntitySpawned(scoped));p.FlushTicks();
   Check(scoped.inventory.itemList.Count==0,"mobile native death scope excludes boss card");p.MobileEventCombat=null;
   p.TankChallenge=new Oxide.Core.Plugins.Plugin{RewardScope=true};new BradleyAPC().OnDied(()=>p.OnEntitySpawned(scoped));p.FlushTicks();
   Check(scoped.inventory.itemList.Count==0,"tank test/challenge scope waits for explicit adapter");p.TankChallenge=null;
   var bossReload=Start();bossReload.settings.EnableBossAdapter=true;
   Check(!Ok(bossReload.ApplyBossCard(bossHeli,"boss_heli"))&&bossHeli.inventory.itemList.Count==1,"boss restart tombstone prevents duplicate");
   p.settings.EnableBossAdapter=false;Check(!Ok(p.ApplyBossCard(bossCopy,"boss_heli")),"boss toggle off prevents card");
   Fresh();p=Start();var group=new SpawnGroup();
   var native=Crate(100);native.PrefabName="assets/bundled/prefabs/radtown/crate_normal.prefab";
   var regular=ItemManager.CreateByName("wood",50,0);regular.MoveToContainer(native.inventory,-1,false);native.inventory.capacity=1;
   group.Spawn(()=>p.OnEntitySpawned(native));Check(native.inventory.itemList.Count==1,"overlay waits until ordinary loot hook returns");p.FlushTicks();
   Check(native.inventory.itemList.Contains(regular)&&p.IdentifyCard(native.inventory.itemList.Last())=="easy","native military automatic overlay");
   Check(native.inventory.capacity==2&&native.inventory.itemList.Count==2,"BetterLoot capacity=count gets exactly one card slot");
   group.Spawn(()=>p.OnEntitySpawned(native));p.FlushTicks();Check(native.inventory.itemList.Count==2,"repeat spawn hook no reroll");
   var spawnedAgain=Crate(101);spawnedAgain.PrefabName=native.PrefabName;group.Spawn(()=>p.OnEntitySpawned(spawnedAgain));p.FlushTicks();
   Check(spawnedAgain.inventory.itemList.Count==1,"new native respawn gets new opportunity");
   var unknown=Crate(102);unknown.PrefabName=native.PrefabName;p.OnEntitySpawned(unknown);p.FlushTicks();Check(unknown.inventory.itemList.Count==0,"same prefab direct plugin crate excluded");
   var borrowed=Crate(103);borrowed.PrefabName=native.PrefabName;new OtherPlugin().BorrowNative(group,()=>p.OnEntitySpawned(borrowed));p.FlushTicks();
   Check(borrowed.inventory.itemList.Count==0,"plugin-invoked native path excluded");
   var eventBox=Crate(104);eventBox.PrefabName="assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
   p.RegisterEventCrate(eventBox,"activity","oilrig","medium");group.Spawn(()=>p.OnEntitySpawned(eventBox));p.FlushTicks();
   Check(eventBox.inventory.itemList.Count==0,"activity reservation excludes auto overlay until victory");p.FinalizeEventCrate(eventBox);
   Check(p.IdentifyCard(eventBox.inventory.itemList.Single())=="hard","explicit source wins");
   var lateEvent=Crate(105);lateEvent.PrefabName=eventBox.PrefabName;group.Spawn(()=>p.OnEntitySpawned(lateEvent));
   p.RegisterEventCrate(lateEvent,"late","oilrig","medium");p.FlushTicks();Check(lateEvent.inventory.itemList.Count==0,"registration before queued native callback wins");
   var elite=Crate(106);elite.PrefabName="assets/bundled/prefabs/radtown/crate_elite.prefab";new SpawnHandler().Spawn(()=>p.OnEntitySpawned(elite));p.FlushTicks();
   Check(p.IdentifyCard(elite.inventory.itemList.Single())=="medium","SpawnHandler elite source");
   var locked=Crate(107);locked.PrefabName=eventBox.PrefabName;new CH47HelicopterAIController().DropCrate(()=>p.OnEntitySpawned(locked));p.FlushTicks();
   Check(p.IdentifyCard(locked.inventory.itemList.Single())=="medium","native CH47 locked source");
   var cargo=Crate(108);cargo.PrefabName=eventBox.PrefabName;new CargoShip().SpawnCrate(()=>p.OnEntitySpawned(cargo));p.FlushTicks();
   Check(p.IdentifyCard(cargo.inventory.itemList.Single())=="medium","native cargo source");
   var saved=Crate(109);saved.PrefabName=native.PrefabName;var monument=new MonumentInfo();TerrainMeta.Path.Monuments.Add(monument);
   group.Monument=monument;group.transform.parent=monument.transform;var point=new BaseSpawnPoint();point.transform.parent=group.transform;
   var link=new SpawnPointInstance{Entity=saved,parentSpawnPointUser=group,parentSpawnPoint=point};group.SpawnInstances.Add(link);saved.Component=link;
   UnityEngine.Object.Objects.Add(saved);var hot=Start();hot.FlushTicks();Check(saved.inventory.itemList.Count==1,"hotload complete map group link accepted");
   var hotAgain=Start();hotAgain.FlushTicks();Check(saved.inventory.itemList.Count==1,"hotreload map group box not rerolled");
   var forged=Crate(110);forged.PrefabName=native.PrefabName;forged.Component=new SpawnPointInstance{Entity=forged,parentSpawnPointUser=group,parentSpawnPoint=point};
   UnityEngine.Object.Objects.Add(forged);var partial=Start();partial.FlushTicks();Check(forged.inventory.itemList.Count==0,"incomplete group backlink rejected");
   var initial=new OilRigCards{settings=new Settings{Enabled=true,EnableNativeAdapter=true}};var mapCrate=Crate(111);mapCrate.PrefabName=native.PrefabName;
   SaveRestore.SpawnMapEntities(()=>initial.OnEntitySpawned(mapCrate));Check(initial.observedNative.Count==1,"pre-initialize map creation observed");
   initial.OnServerInitialized();initial.FlushTicks();Check(mapCrate.inventory.itemList.Count==1,"pre-initialize native creation finalized once ready");

   var waiting=Crate(112);waiting.PrefabName=native.PrefabName;var waitingPlugin=Start();
   waitingPlugin.BetterLoot=new Oxide.Core.Plugins.FakeBetterLoot();Oxide.Core.Plugins.FakeBetterLoot.SetReady(false);
   group.Spawn(()=>waitingPlugin.OnEntitySpawned(waiting));waitingPlugin.ticks.Dequeue()();
   Check(waiting.inventory.itemList.Count==0&&!waitingPlugin.ledger.Records.ContainsKey("112"),"no card or consumed roll before BetterLoot initialized");
   Oxide.Core.Plugins.FakeBetterLoot.SetReady(true);waitingPlugin.FlushTicks();
   Check(waiting.inventory.itemList.Count==1,"overlay after deferred BetterLoot initialization");
   var cardBeforeRefresh=locked.inventory.itemList.Single();cardBeforeRefresh.Remove();
   Check(!Ok(p.RegisterEventCrate(locked,"after_betterloot_refill","oilrig","hard")),"BetterLoot reload removed overlay: UID conversion refuses");
   group.Spawn(()=>p.OnEntitySpawned(locked));p.FlushTicks();Check(locked.inventory.itemList.Count==0,"BetterLoot refill does not reissue consumed roll");
   Fresh();p=Start();
   for(int n=100000;n<110000;n++){string key=n.ToString();p.ledger.Records[key]=new Record{Key=key,Fingerprint="retired",State="miss",Source="wild_locked",Roll=.9};}
   p.Save(true);var scaleSnapshot=System.IO.File.ReadAllBytes(p.LedgerPath);var scale=Crate(900);
   Check(Ok(p.RegisterEventCrate(scale,"scale","oilrig","hard"))&&Ok(p.FinalizeEventCrate(scale)),"large history event settlement");
   Check(p.cardJournal.Sequence==4&&p.cardJournal.Bytes<4096&&System.IO.File.ReadAllBytes(p.LedgerPath).SequenceEqual(scaleSnapshot),"four reward transitions append current record without rewriting 10000 historical records");
   var recovered=Start();Check(recovered.ledger.Records["900"].State=="delivered"&&recovered.ledger.Records.Count==10001&&!Ok(recovered.FinalizeEventCrate(scale)),"real journal replay retains delivered tombstone and prevents reload reissue");
   var corrupt=Crate(901);recovered.RegisterEventCrate(corrupt,"corrupt","oilrig","hard");
   string journal=System.IO.Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"OilRigCards/ledger.journal");var bytes=System.IO.File.ReadAllBytes(journal);bytes[9]^=1;System.IO.File.WriteAllBytes(journal,bytes);
   var corruptSnapshotBytes=System.IO.File.ReadAllBytes(recovered.LedgerPath);Check(!Start().IsReady()&&System.IO.File.ReadAllBytes(recovered.LedgerPath).SequenceEqual(corruptSnapshotBytes),"complete corrupt journal closes service without overwriting snapshot");
{
 Fresh();var policy=Start();var policyRecord=new Record{Key="policy-current",Fingerprint="retired",State="miss",Source="wild_locked",Roll=.9};policy.ledger.Records.Add(policyRecord.Key,policyRecord);Check(policy.PersistRecord(policyRecord),"policy card receipt appended");string policySnapshot=policy.LedgerPath,policyJournal=System.IO.Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"OilRigCards/ledger.journal");var policyOriginal=System.IO.File.ReadAllBytes(policySnapshot);long small=policy.cardJournal.Bytes;for(int n=0;n<2000;n++)policy.OnServerSave();Check(policy.cardJournal.Bytes==small&&System.IO.File.ReadAllBytes(policySnapshot).SequenceEqual(policyOriginal),"2000 card server saves retain small confirmed receipt journal");GrowPolicyJournal(policy.cardJournal,policyRecord.Key,policyRecord);policy.OnServerSave();Check(policy.cardJournal.Bytes==0&&policy.ready&&Start().ledger.Records.ContainsKey(policyRecord.Key),"card threshold checkpoint and cold replay preserve no-reroll receipt");GrowPolicyJournal(policy.cardJournal,policyRecord.Key,policyRecord);var policyFull=System.IO.File.ReadAllBytes(policyJournal);policyOriginal=System.IO.File.ReadAllBytes(policySnapshot);System.IO.Directory.CreateDirectory(policySnapshot+".new");policy.OnServerSave();Check(!policy.ready&&System.IO.File.ReadAllBytes(policyJournal).SequenceEqual(policyFull)&&System.IO.File.ReadAllBytes(policySnapshot).SequenceEqual(policyOriginal),"actual card threshold snapshot failure preserves authoritative receipt files");System.IO.Directory.Delete(policySnapshot+".new");var policyRepaired=Start();Check(policyRepaired.ledger.Records.ContainsKey(policyRecord.Key),"card threshold failure repairs without reroll");policyRepaired.PersistRecord(policyRepaired.ledger.Records[policyRecord.Key]);policyRepaired.Unload();Check(policyRepaired.cardJournal.Bytes==0,"card unload still seals a small durable journal");
 }
   Console.WriteLine("PASS "+checks+" production-source behavior checks (game doubles; not live acceptance)");
  }
 }
}
'''

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='oilrig-cards-test-') as td:
        d = Path(td)
        source = (ROOT / 'src/plugins/OilRigCards.cs').read_text().replace('public class OilRigCards :', 'public partial class OilRigCards :')
        # Inject the same pre-write disk refusal into the real append method. All framing/replay I/O remains production code.
        marker='public void Append(System.Collections.Generic.Dictionary<string, object> values)'
        at=source.index('        try\n        {',source.index(marker))+len('        try\n        {')
        source=source[:at]+'\n            if (Interface.Oxide.DataFileSystem.Fail) throw new System.IO.IOException("injected write failure");'+source[at:]
        (d / 'OilRigCards.cs').write_text(source)
        (d / 'Doubles.cs').write_text(STUBS)
        (d / 'Tests.cs').write_text(TESTS)
        dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (d / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(d / 'Test.csproj'), '--verbosity', 'quiet'], check=True, env={**os.environ,'PLUGIN_TEST_DATA':str(d/'data')})

if __name__ == '__main__':
    main()
