#!/usr/bin/env python3
"""Execute production convoy plan, steps and spawn lifecycle with native doubles.

Uses the actual shared frame slot. Does not load or deploy any runtime plugin.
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
using System;using System.Linq;using System.Collections.Generic;using System.Reflection;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public static Vector3 up=>new(0,1,0);public static Vector3 operator+(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator*(Vector3 a,float n)=>new(a.x*n,a.y*n,a.z*n);}
struct Quaternion{public static Quaternion identity=>new();public static Quaternion LookRotation(Vector3 direction)=>new();}
class Transform{public Vector3 position;public Transform Parent;public bool IsChildOf(Transform root){for(var t=this;t!=null;t=t.Parent)if(ReferenceEquals(t,root))return true;return false;}}class NetId{public ulong Value;}class Net{public NetId ID=new();}class Rigidbody{public bool isKinematic;}
class BaseEntity{public string PrefabName;public ulong OwnerID;public bool enableSaving,IsDestroyed;public Net net=new();public Transform transform=new();public Rigidbody Body=new();public Action OnSpawn,OnInspect;public BasePlayer PlayerParent;public List<BaseEntity> Children=new();public int Kills;public virtual void Spawn(){OnSpawn?.Invoke();}public void Kill(){IsDestroyed=true;Kills++;}public T[] GetComponentsInChildren<T>() where T:class{if(typeof(T)==typeof(Rigidbody))return new[]{Body as T};OnInspect?.Invoke();return new[]{this as T}.Concat(Children.Select(x=>x as T)).ToArray();}public T GetComponentInParent<T>()where T:class=>PlayerParent as T;}
class VendingMachineMapMarker:BaseEntity{public bool enabled;}class BasePlayer:BaseEntity{public bool IsNpc;}class HeldEntity:BaseEntity{public BasePlayer Owner;public BasePlayer GetOwnerPlayer()=>Owner;}class Bike:BaseEntity{}class TravellingVendor:BaseEntity{public const string PREFAB_PATH="vendor";public bool DoAI=true;}
class ModularCar:BaseEntity{public class SpawnSettings{public bool useSpawnSettings=true;}public SpawnSettings spawnSettings=new();public List<string> Modules=new();}
class Inventory{public int capacity=10;public List<Item> itemList=new(){new Item("native")};public int Dirty;public void MarkDirty(){Dirty++;}}
class LootContainer:BaseEntity{public float minSecondsBetweenRefresh,maxSecondsBetweenRefresh;public Inventory inventory=new();public bool initialLootSpawn=true,isLootable;public void SpawnLoot(){}public void CancelInvoke(Action action){}public void SendNetworkUpdate(){}}
class HackableLockedCrate:LootContainer{public bool shouldDecay=true,shouldParent=true,Unlocked;}
class NpcInventory{public Inventory containerBelt=new();}class ScientistNPC:BaseEntity{public float startHealth,Health;public NpcInventory inventory=new();public void InitializeHealth(float a,float b){Health=a;}public void UpdateActiveItem(ulong uid){}}
class Magazine{public int contents,capacity=30;}class BaseProjectile:BaseEntity{public Magazine primaryMagazine=new();public void SendNetworkUpdate(){}}class FlameThrower:BaseEntity{}
class Item{public string Name;public ulong uid=1;public bool Removed;public Item(string name){Name=name;}public void RemoveFromContainer(){}public void Remove(){Removed=true;}public bool MoveToContainer(Inventory inv){if(ItemManager.Reject)return false;inv.itemList.Add(this);return true;}public BaseEntity GetHeldEntity()=>ItemManager.WrongClass?new BaseEntity():Name=="flamethrower"?new FlameThrower():new BaseProjectile();}
static class ItemManager{public static bool Reject,WrongClass,Missing;public static Item Last;public static Item CreateByName(string name){Last=Missing?null:new Item(name);return Last;}}
static class AccessTools{public static FieldInfo Field(Type type,string name)=>type.GetField(name);}
static class Time{public static int frameCount;}
class Timers{public Queue<Action> Calls=new();public void Once(float delay,Action action){Calls.Enqueue(action);}public void One(){if(Calls.Count>0)Calls.Dequeue()();}}
static class GameManager{public static Server server=new();public class Server{public Func<string,Vector3,Quaternion,BaseEntity> Factory;public BaseEntity CreateEntity(string p,Vector3 v,Quaternion q)=>Factory(p,v,q);}}
class Combat{public Test Host;public object Call(string name,params object[] args){if(name=="RegisterNpc"){Host.Registered++;return !Host.BadRegistration;}if(name=="SpawnTank"||name=="SpawnHeli"){Host.Work(name);var e=Host.Make("boss",(Vector3)args[1]);Host.NativeCallback?.Invoke(e);return Host.NullBoss?null:e;}return null;}}
class Test{
 enum Phase{Preparing,Patrol,Battle}
 class Run{public string Id=Guid.NewGuid().ToString("N");public Phase Phase;public int ExpectedNpcs;public double PrepareUntil;public List<ulong> Cars=new(),Npcs=new(),Boxes=new(),MilitaryBoxes=new(),Bosses=new();public Dictionary<ulong,ulong> NpcCar=new();public Dictionary<ulong,int> NpcSlot=new();}
 class Record{public string Event,Prefab,Kind;public ulong Id,Token;public bool Populated,Filled;}
 class Ledger{public Dictionary<ulong,Record> Entities=new();}Ledger ledger=new();
 Run Current;public bool healthy=true,cleaning,spawning,Dependencies=true,FailSave,FailSync,BadRegistration,NullBoss,NativeAttach=true;double Now=100;public int Saves,Errors,Finished,Registered,Markers,Children,Military,Modules,slowMilliseconds;ulong serial;float distance=300;int travelDirection=1;object road=new();Vector3 center=new(1,2,3);Timers timer=new();Combat MobileEventCombat;
 Dictionary<BaseEntity,Record> pending=new();Dictionary<ulong,BaseEntity> live=new();Dictionary<ulong,Vector3> carOrigins=new(),carObservedPositions=new();Dictionary<ulong,float> carTravelled=new();Dictionary<int,int> WorkFrames=new();List<string> Operations=new();public Action<BaseEntity> NativeCallback;
 const string NpcPrefab="scientist",HeavyNpcPrefab="scientist-heavy",CratePrefab="crate",MilitaryPrefab="military";
 class Rules{RULES}
 MEMBERS
 public void Work(string name){if(slowMilliseconds>0)System.Threading.Thread.Sleep(slowMilliseconds);Operations.Add(name);WorkFrames[Time.frameCount]=WorkFrames.GetValueOrDefault(Time.frameCount)+1;}
 public BaseEntity Make(string prefab,Vector3 position){BaseEntity e=prefab.Contains("scientist")?new ScientistNPC():prefab=="crate"?new HackableLockedCrate():prefab.Contains("motorbike")?new Bike():prefab=="vendor"?new TravellingVendor():prefab.Contains("modularcar")?new ModularCar():new BaseEntity();e.PrefabName=prefab;e.net.ID.Value=++serial;e.transform.position=position;e.OnInspect=()=>{Children++;Work("child-discovery");};if(e is Bike||e is TravellingVendor||e is ModularCar)for(int i=0;i<3;i++){var child=new BaseEntity{PrefabName="part-"+i};child.net.ID.Value=++serial;child.transform.Parent=e.transform;e.Children.Add(child);}live[e.net.ID.Value]=e;e.OnSpawn=()=>{if(NativeAttach&&pending.TryGetValue(e,out var r))Attach(e,r);NativeCallback?.Invoke(e);};return e;}
 bool CoreReady()=>healthy&&Dependencies;bool Save(){Saves++;if(FailSave)healthy=false;return healthy;}void PrintError(string text){Errors++;}
 void Attach(BaseEntity entity,Record record){if(record.Kind=="part")Work("child-registration");record.Id=entity.net.ID.Value;ledger.Entities[record.Id]=record;if(!Save())throw new Exception("injected real boundary failure");}void MarkConvoyRecord(Record record){}
 void Finish(string reason){Finished++;CancelConvoyDeployment();foreach(var e in live.Values)e.Kill();Current=null;}
 Vector3 RoadPoint(object route,float along)=>new(along,0,0);Vector3 RoadTangent(object route,float along)=>new(0,0,1);BaseEntity Entity(ulong id)=>live.TryGetValue(id,out var e)?e:null;
 Record FindExact(BaseEntity e)=>e!=null&&ledger.Entities.TryGetValue(e.net.ID.Value,out var r)?r:null;
 void DisableVendor(TravellingVendor vendor){vendor.DoAI=false;}void PrepareEmptyCar(ModularCar car){if(!spawning)throw new Exception("outside spawn step");car.Modules.Clear();}
 void AddModule(ModularCar car,string module,int socket){Work("module");car.Modules.Add(module);NativeCallback?.Invoke(car);}
 void BindCargo(LootContainer box,BaseEntity car,Vector3 local){if(car==null||car.IsDestroyed)throw new Exception("cargo parent missing");}void SetCrate(HackableLockedCrate box,bool unlocked){box.Unlocked=unlocked;}
 void SpawnMilitaryCargo(TierSpec tier,int index){Work("military");Military++;var e=Make("military",center);Current.MilitaryBoxes.Add(e.net.ID.Value);}
 bool IsOurBoss(BaseEntity car)=>Current.Bosses.Contains(car.net.ID.Value);
 bool SyncCombat(bool force){Work("sync");return !FailSync;}void UpdateMarkers(){Work("markers");Markers++;}
 static int checks;static void Check(bool yes,string why){if(!yes)throw new Exception(why);checks++;}
 static Test Fresh(string tier="normal"){AppDomain.CurrentDomain.SetData("owalabuy.rustserver.reward-frame-budget.v1",new[]{int.MinValue});Time.frameCount+=1000;ItemManager.Reject=ItemManager.WrongClass=ItemManager.Missing=false;var t=new Test();t.MobileEventCombat=new Combat{Host=t};t.Current=new Run{ExpectedNpcs=Tiers.Single(x=>x.Key==tier).Npcs};GameManager.server.Factory=(p,v,q)=>{t.Work("spawn");return t.Make(p,v);};return t;}
 void Pump(int limit=300){for(int i=0;convoyDeployment!=null&&i<limit;i++){Time.frameCount++;Now+=.02;timer.One();}if(convoyDeployment!=null)throw new Exception("queue not drained");}
 static void Main(){
  foreach(var tier in Tiers){var p=Fresh(tier.Key);p.BeginConvoyDeployment(tier);var plan=p.convoyDeployment;Check(plan!=null&&plan.Steps.Count<128&&p.Operations.Count==1,"bounded first vehicle only: "+tier.Key);p.Pump();Check(p.Current!=null&&p.Current.Cars.Count==tier.Vehicles.Length&&p.Current.Npcs.Count==tier.Npcs&&p.Current.Boxes.Count==tier.Boxes&&p.Current.MilitaryBoxes.Count==tier.Boxes&&p.Current.Bosses.Count==tier.Tanks+tier.Helis&&p.Registered==tier.Npcs,"original full layout and registration: "+tier.Key);Check(p.WorkFrames.Values.All(n=>n==1)&&p.Children==tier.Vehicles.Length-tier.Tanks&&p.Markers==1&&p.timer.Calls.Count==0&&p.ledger.Entities.Values.Count(r=>r.Kind=="part")==3*(tier.Vehicles.Length-tier.Tanks),"one heavy step per frame, no multiplied callbacks: "+tier.Key);Check(p.Current.PrepareUntil==p.Now+30&&p.Current.Phase==Phase.Preparing&&p.live.Values.OfType<HackableLockedCrate>().All(b=>!b.Unlocked),"original navigator grace starts after final save and cargo remains locked: "+tier.Key);var roster=p.Current.Npcs.Select(id=>(ScientistNPC)p.Entity(id)).ToArray();Check(p.Current.NpcCar.Count==tier.Npcs&&p.Current.NpcSlot.Count==tier.Npcs&&p.Current.NpcCar.Values.All(id=>p.Current.Cars.Contains(id))&&p.live.Values.OfType<ModularCar>().All(c=>c.Modules.Count==2&&c.Body.isKinematic),"original seats and independently attached frozen vehicle modules: "+tier.Key);Check(roster.Count(n=>n.Health==300)==tier.Heavy.Sum()&&roster.Count(n=>n.Health==150)==tier.Regular.Sum()&&roster.All(n=>n.inventory.containerBelt.itemList.Count(i=>i.Name!="native")==1),"health and exact native equipment count: "+tier.Key);}
  var h=Fresh();h.BeginConvoyDeployment(Tiers[0]);var old=h.convoyDeployment;int work=h.Operations.Count;for(int i=0;i<20;i++)h.ContinueConvoyDeployment(old);Check(h.Operations.Count==work&&h.timer.Calls.Count==1,"same-frame twenty repeated requests consume no extra shared slot and schedule once");Time.frameCount++;RewardFrameBudget.TryTake(Time.frameCount);h.timer.One();Check(h.Operations.Count==work&&h.timer.Calls.Count==1,"other plugin shared slot blocks convoy heavy step");h.Pump();
  h=Fresh();var mutable=new TierSpec{Key="normal",Vehicles=(string[])Tiers[0].Vehicles.Clone(),Regular=(int[])Tiers[0].Regular.Clone(),Heavy=(int[])Tiers[0].Heavy.Clone(),Boxes=2};h.BeginConvoyDeployment(mutable);old=h.convoyDeployment;mutable.Vehicles[1]="tank";mutable.Regular[0]=8;h.distance=999;h.Pump();Check(h.Current.Npcs.Count==8&&h.Current.Bosses.Count==0&&h.Entity(h.Current.Cars[1]).transform.position.x==288,"layout and vehicle road coordinates are frozen at admission");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);old=h.convoyDeployment;h.Finish("cancel");work=h.Operations.Count;h.timer.One();Check(h.Operations.Count==work&&h.convoyDeployment==null&&old.Remaining==0,"cancel stops partial generation and old timer cannot resume it");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);old=h.convoyDeployment;h.CancelConvoyDeployment();h.Current=new Run{ExpectedNpcs=8};Time.frameCount++;h.BeginConvoyDeployment(Tiers[0]);var newer=h.convoyDeployment;h.ContinueConvoyDeployment(old);Check(ReferenceEquals(h.convoyDeployment,newer)&&h.Finished==0,"old generation callback cannot clear or finish a newer run");h.Pump();
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);h.Dependencies=false;Time.frameCount++;h.timer.One();Check(h.Finished==1&&h.convoyDeployment==null&&h.Current==null,"dependency failure cancels before next heavy step");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);h.unloading=true;h.CancelConvoyDeployment();work=h.Operations.Count;h.timer.One();Check(h.Operations.Count==work&&h.convoyDeployment==null,"unload stops pending steps");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);h.Now+=121;Time.frameCount++;h.timer.One();Check(h.Finished==1&&h.Operations.Count==1,"bounded overall generation timeout prevents indefinite incomplete convoy");
  h=Fresh();h.FailSave=true;h.BeginConvoyDeployment(Tiers[0]);Check(h.Current==null&&h.convoyDeployment==null&&h.live.Values.All(e=>e.IsDestroyed),"registration failure destroys incomplete source spawn and cancels plan");
  h=Fresh();h.NativeCallback=e=>{h.NativeCallback=null;h.Finish("native cancellation");};h.BeginConvoyDeployment(Tiers[0]);Check(h.convoyDeployment==null&&h.live.Values.All(e=>e.IsDestroyed)&&h.Saves==1,"actual spawn detects cancellation before duplicate attachment or new run mutation");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);Check(h.Saves==1,"actual spawn hook registration is not persisted twice");h.Pump();
  h=Fresh();h.NativeAttach=false;h.BeginConvoyDeployment(Tiers[0]);Check(h.Saves==1&&h.ledger.Entities.Count==1,"actual spawn fallback registers once if native callback did not attach");h.Pump();
  h=Fresh();h.BadRegistration=true;h.BeginConvoyDeployment(Tiers[0]);h.Pump();Check(h.Current==null&&h.Registered==1,"first failed NPC component registration stops remaining guards and cargo");
  h=Fresh();ItemManager.Reject=true;h.BeginConvoyDeployment(Tiers[0]);h.Pump();Check(h.Current==null&&ItemManager.Last.Removed&&h.Registered==0,"failed weapon move destroys new unattached item and cancels before registration");
  h=Fresh();ItemManager.WrongClass=true;h.BeginConvoyDeployment(Tiers[0]);h.Pump();Check(h.Current==null&&h.Registered==0,"wrong native weapon class cancels partial deployment");
  h=Fresh();h.FailSync=true;h.BeginConvoyDeployment(Tiers[0]);h.Pump();Check(h.Current==null&&h.Markers==0,"failed final sync stops before marker completion or patrol");
  h=Fresh("heavy");h.NullBoss=true;h.BeginConvoyDeployment(Tiers[2]);h.Pump();Check(h.Current==null&&h.Registered==0,"missing component tank aborts before guards or boxes");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);var first=h.Entity(h.Current.Cars[0]);first.Children[0].PlayerParent=new BasePlayer{IsNpc=false};h.Pump();Check(h.Current!=null&&h.ledger.Entities.Values.Count(r=>r.Kind=="part")==11,"deferred child registration still excludes real player equipment");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);old=h.convoyDeployment;for(int i=0;old.Parts.Count==0&&i<100;i++){Time.frameCount++;h.Now+=.02;h.timer.One();}Check(old.Parts.Count==3,"native child discovery queues individual registrations before later generation stages");h.Entity(h.Current.Cars[0]).Children[0].transform.Parent=null;Time.frameCount++;h.timer.One();Check(h.Current==null&&old.Remaining==0&&h.ledger.Entities.Values.All(r=>r.Kind!="part"),"child detached between discovery and registration cancels without acquiring foreign ownership");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);first=h.Entity(h.Current.Cars[0]);first.Children.Clear();for(int i=0;i<129;i++){var child=new BaseEntity{PrefabName="oversized"};child.net.ID.Value=(ulong)(10000+i);child.transform.Parent=first.transform;first.Children.Add(child);}h.Pump();Check(h.Current==null&&h.ledger.Entities.Values.All(r=>r.Kind!="part"),"oversized native component tree fails before enqueuing partial registrations");
  h=Fresh();h.BeginConvoyDeployment(Tiers[0]);old=h.convoyDeployment;for(int i=0;old.Remaining>1&&i<150;i++){Time.frameCount++;h.Now+=.02;h.timer.One();}h.FailSave=true;Time.frameCount++;h.timer.One();Check(h.Current==null&&h.convoyDeployment==null&&old.Remaining==0,"final metadata commit failure cannot start navigator grace or leave a partial queue");
  h=Fresh();h.NativeCallback=e=>{h.NativeCallback=null;h.CancelConvoyDeployment();h.Current=new Run{ExpectedNpcs=8};h.BeginConvoyDeployment(Tiers[0]);};h.BeginConvoyDeployment(Tiers[0]);Check(h.Current!=null&&h.convoyDeployment!=null&&h.Finished==0&&h.Current.Cars.Count==0,"cancelled source spawn cannot clear or mutate a reentrant replacement generation");h.Pump();Check(h.Current.Cars.Count==4&&h.Current.Npcs.Count==8,"replacement generation completes with its own original roster");
  h=Fresh();h.slowMilliseconds=5;h.BeginConvoyDeployment(Tiers[0]);Check(h.maxDeploymentMilliseconds>=5&&h.Operations.Count==1,"slow indivisible native call is included in measured slice without claiming hard two milliseconds");h.Finish("stop");
  h=Fresh();bool rejected=false;try{h.BeginConvoyDeployment(new TierSpec{Vehicles=new string[129],Regular=new int[129],Heavy=new int[129],Boxes=1});}catch{rejected=true;}Check(rejected&&h.Operations.Count==0&&h.convoyDeployment==null,"invalid unbounded layout performs no native work");
  Console.WriteLine("PASS: "+checks+" production convoy bounded plan/shared-frame/step/spawn/cancellation/equipment/lifecycle checks; native and saves are doubles");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/ConvoyEvent.cs').read_text()
    block = source.split('// BEGIN CONVOY DEPLOYMENT')[1].split('\n', 1)[1].split('// END CONVOY DEPLOYMENT')[0]
    tiers = source[source.index('        public sealed class TierSpec'):source.index('        private TierSpec CurrentTier')]
    rules = '\n'.join(helper.member(source, 'public static ' + signature) for signature in ('float CarDistance(', 'string HeavyWeapon('))
    program = CODE.replace(' MEMBERS', tiers + block + helper.member(source, 'private BaseEntity Spawn(') + helper.member(source, 'private void RegisterChildren(') + helper.member(source, 'private void RegisterConvoyChild(') + (ROOT / 'src/shared/RewardFrameBudget.cs').read_text()).replace('RULES', rules)
    tick = helper.member(source, 'private void Tick(')
    assert tick.index('if (convoyDeployment != null) return;') < tick.index('UpdateMarkers()')
    assert 'CancelConvoyDeployment();' in helper.member(source, 'private void Finish(')
    assert 'unloading = true; CancelConvoyDeployment();' in helper.member(source, 'private void Unload(')
    with tempfile.TemporaryDirectory(prefix='convoy-deployment-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(program)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414</NoWarn></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
