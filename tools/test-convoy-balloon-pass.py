#!/usr/bin/env python3
"""Historical balloon pair-handler regression (retired runtime); direct first-hit protection remains current."""
from pathlib import Path
import argparse, re, subprocess, tempfile

ROOT = Path(__file__).resolve().parents[1]

def method(source, name):
    match = re.search(r"        private [^\n=]+ " + name + r"\(", source)
    start = source.index("{", match.start())
    depth, end = 1, start + 1
    while depth:
        depth += (source[end] == "{") - (source[end] == "}")
        end += 1
    return source[match.start():end]

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--dotnet", default="/tmp/dotnet-portablemini/dotnet")
    args = parser.parse_args()
    source = (ROOT / "src/plugins/ConvoyEvent.cs").read_text()
    names = ["BalloonParent", "BalloonPassengers", "BalloonCrushTriggers", "SupportedPassTarget",
             "ImmediatePassTarget", "RefreshPassPairs", "IsPartOf", "ReleasePass", "PassOverlaps", "MaintainPassPairs", "RelevantPassCollider", "PassOwnColliders", "EnsurePassIgnored", "BeginPassRefresh"]
    methods = "\n".join(method(source, name) for name in names)
    for name in ["TriggerCollider", "Direct"]:
        methods += "\n" + next(line for line in source.splitlines() if "private " in line and name + "(" in line)
    classes = source[source.index("        private sealed class PassState"):source.index("        private Vector3 center;")]
    program = r'''
using System;using System.Linq;using System.Collections.Generic;
static class Time{public static int frameCount;}
namespace Rust.Ai.Gen2 {class BaseNPC2:BaseEntity{}}
class BaseEntity {
 public bool IsDestroyed;public ulong OwnerID;public string ShortPrefabName="";public BaseEntity Parent;
 public List<object> Components=new();public List<BaseEntity> Children=new();
 public BaseEntity GetParentEntity()=>Parent;
 public T[] GetComponentsInChildren<T>(bool inactive)=>Components.OfType<T>().Concat(Children.SelectMany(c=>c.GetComponentsInChildren<T>(inactive))).ToArray();
}
class BasePlayer:BaseEntity {public bool IsNpc,Dead,IsConnected=true;public BaseVehicle Vehicle;public BaseEntity Seat;
 public bool IsDead()=>Dead;public BaseEntity GetMounted()=>Seat;public BaseVehicle GetMountedVehicle()=>Vehicle;}
class ScientistNPC:BasePlayer{}
class BaseVehicle:BaseEntity {public void GetMountedPlayers(List<BasePlayer> p){}}
class ModularCar:BaseVehicle{} class TrainCar:BaseVehicle{public TriggerTrainCollisions FrontCollisionTrigger,RearCollisionTrigger;}
class HotAirBalloon:BaseEntity {public GameObject[] crushTriggers;}
class BaseNpc:BaseEntity{} class BuildingBlock:BaseEntity{}
class GameObject {public bool activeInHierarchy=true;public List<object> Components=new();public T[] GetComponentsInChildren<T>(bool inactive)=>Components.OfType<T>().ToArray();}
class Bounds {public bool Intersects(Bounds b)=>true;}
class Collider {public Bounds bounds=new();public bool enabled=true,isTrigger;public T GetComponent<T>() where T:class=>gameObject.Components.OfType<T>().FirstOrDefault();public GameObject gameObject=new();static int next;public int Id=++next;public BaseEntity Entity;public int GetInstanceID()=>Id;public T GetComponentInParent<T>() where T:class=>Entity as T;}
class TriggerBase {public List<Collider> Removed=new();public void OnTriggerExit(Collider own)=>Removed.Add(own);}
class TriggerHurtNotChild:TriggerBase {public BaseEntity SourceEntity;public Collider triggerCollider;}
class TriggerTrainCollisions:TriggerBase {public Collider triggerCollider;}
class HitInfo {public BaseEntity Initiator,WeaponPrefab;public DamageList damageTypes=new();}
class DamageList {public float Amount=10;public float Total()=>Amount;}
static class Physics {public static Dictionary<string,bool> States=new();public static string Key(Collider a,Collider b)=>a.Id+":"+b.Id;
 public static bool GetIgnoreCollision(Collider a,Collider b)=>States.TryGetValue(Key(a,b),out var value)&&value;
 public static void IgnoreCollision(Collider a,Collider b,bool value)=>States[Key(a,b)]=value;}
class Test {
 enum Phase{Patrol,Battle}class Run{public string Id="event";public Phase Phase;public List<ulong> Cars=new(){1};public HashSet<ulong> DefeatedBosses=new();}
 class Record{public string Kind,Event;}
 int passColliderFrame=-1;string passColliderEvent;Collider[] passOwnColliders=Array.Empty<Collider>();
 Run Current=new(); Dictionary<ulong,BaseEntity> entities=new();List<PassState> passes=new();Dictionary<string,CollisionPair> collisionPairs=new();
 BaseEntity Entity(ulong id)=>entities[id];Record Find(BaseEntity e)=>null;bool IsOurBoss(BaseEntity e)=>false;
 BaseEntity ObstacleEntity(Collider c)=>c.Entity;void RefreshFixedPassPairs(PassState s){}
 static int checks;static void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
 static Collider AddCollider(BaseEntity e){var c=new Collider{Entity=e};e.Components.Add(c);return c;}
 static BasePlayer Rider(HotAirBalloon b){var p=new BasePlayer{Parent=b};p.Components.Add(p);b.Children.Add(p);AddCollider(p);return p;}
 static void Main(){
  var h=new Test();var balloon=new HotAirBalloon();var own=new BaseEntity();var ownCollider=AddCollider(own);h.entities[1]=own;
  var body=AddCollider(balloon);var rider=Rider(balloon);var outsider=new BasePlayer();var walking=new BasePlayer();
  Check(ReferenceEquals(h.SupportedPassTarget(balloon),balloon),"native balloon is an explicit supported delayed vehicle target");
  Check(ReferenceEquals(h.SupportedPassTarget(rider),balloon),"standing balloon rider resolves to balloon rather than independent player");
  Check(!h.ImmediatePassTarget(rider)&&h.ImmediatePassTarget(walking),"balloon rider never uses walking immediate pass");
  var roadside=new ScientistNPC{IsNpc=true,ShortPrefabName="scientistnpc_junkpile_pistol"};
  Check(h.ImmediatePassTarget(roadside),"unowned exact native roadside scientist passes immediately");
  roadside.OwnerID=12;Check(!h.ImmediatePassTarget(roadside),"owned roadside scientist is not automatically ignored");
  roadside.OwnerID=0;roadside.ShortPrefabName="scientistnpc_heavy";Check(!h.ImmediatePassTarget(roadside),"other scientist prefabs retain existing protection and targeting rules");
  var dead=new BasePlayer{Dead=true};Check(!h.ImmediatePassTarget(dead),"dead player not immediate actor");
  var intermediate=new BaseEntity{Parent=balloon};rider.Parent=intermediate;
  Check(ReferenceEquals(BalloonParent(rider),balloon),"nested native parent chain still identifies balloon");
  Check(h.BalloonPassengers(balloon).Single()==rider,"passengers come from exact actual parent tree");
  var foreign=new BasePlayer();foreign.Components.Add(foreign);balloon.Children.Add(foreign);
  Check(!h.BalloonPassengers(balloon).Contains(foreign),"unrelated stale child transform is not an added passenger");
  var crush=new TriggerHurtNotChild{SourceEntity=balloon,triggerCollider=new Collider{Entity=balloon}};
  var foreignCrush=new TriggerHurtNotChild{SourceEntity=new HotAirBalloon(),triggerCollider=new Collider()};
  var detachedTrigger=new GameObject();detachedTrigger.Components.Add(crush);detachedTrigger.Components.Add(foreignCrush);balloon.crushTriggers=new[]{detachedTrigger};
  Check(h.BalloonCrushTriggers(balloon).Single()==crush,"explicit crush array accepts exact source only, including inactive external trigger");
  var state=new PassState{Target=balloon};state.Members.Add(balloon);h.passes.Add(state);
  Physics.IgnoreCollision(ownCollider,body,true);Time.frameCount++;h.RefreshPassPairs(state);
  Check(state.Members.Contains(rider)&&!state.Members.Contains(outsider),"actual pair handler registers original standing rider only");
  Check(Physics.GetIgnoreCollision(ownCollider,crush.triggerCollider),"actual pair handler includes external crush trigger collider");
  Check(crush.Removed.SequenceEqual(new[]{ownCollider})&&foreignCrush.Removed.Count==0,"native crush cache removes only owned convoy collider");
  Check(Physics.GetIgnoreCollision(ownCollider,rider.Components.OfType<Collider>().Single()),"standing passenger collision pair is ignored without dismount or teleport");
  Check(rider.Parent==intermediate,"pair setup preserves passenger parent");
  Check(h.PassOverlaps(state),"live colliders with intersecting bounds retain exact pass");
  ownCollider.gameObject.activeInHierarchy=false;var exits=crush.Removed.Count;h.MaintainPassPairs(state);
  Check(!h.PassOverlaps(state)&&crush.Removed.Count==exits,"inactive owned hierarchy neither blocks separation nor mutates trigger cache");
  ownCollider.gameObject.activeInHierarchy=true;
  var pairCount=h.collisionPairs.Count;Time.frameCount++;h.RefreshPassPairs(state);Check(h.collisionPairs.Count==pairCount,"repeated refresh does not duplicate pair ledger");
  h.Current.Phase=Phase.Battle;var newRider=Rider(balloon);Time.frameCount++;h.RefreshPassPairs(state);
  Check(!state.Members.Contains(newRider),"parked battle never expands exception to new passenger");
  h.Current.Phase=Phase.Patrol;var inactive=AddCollider(balloon);inactive.gameObject.activeInHierarchy=false;
  Time.frameCount++;h.RefreshPassPairs(state);Check(!Physics.GetIgnoreCollision(ownCollider,inactive),"inactive child collider does not create a physical pair");
  inactive.gameObject.activeInHierarchy=true;Time.frameCount++;h.RefreshPassPairs(state);Check(Physics.GetIgnoreCollision(ownCollider,inactive),"later activation is covered by next patrol pair refresh");
  h.ReleasePass(state);Check(Physics.GetIgnoreCollision(ownCollider,body),"release restores original ignored pair state");
  Check(!Physics.GetIgnoreCollision(ownCollider,crush.triggerCollider),"release restores originally colliding crush pair");
  Check(h.collisionPairs.Count==0,"pair bookkeeping fully released");
  var actor=new BasePlayer();var hit=new HitInfo{Initiator=actor,WeaponPrefab=balloon};
  Check(!h.Direct(actor,hit),"balloon crush attributed to passenger never counts as personal first hit");
  hit.WeaponPrefab=new BaseVehicle();Check(!h.Direct(actor,hit),"existing vehicle source rejection preserved");
  hit.WeaponPrefab=new BaseEntity();Check(h.Direct(actor,hit),"personal gun or native player-attributed explosive still allowed");
  hit.Initiator=new BaseEntity();Check(!h.Direct(actor,hit),"unknown automatic initiator still rejected");
  Console.WriteLine(checks+" historical balloon pair-handler checks passed; not current contact-isolation acceptance");
 }
''' + classes + methods + '\n}\n'
    with tempfile.TemporaryDirectory(prefix="convoy-balloon-tests-") as temp:
        work = Path(temp)
        (work / "Test.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>true</EnableDefaultCompileItems><NoWarn>0649;0169</NoWarn></PropertyGroup></Project>')
        (work / "NuGet.Config").write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / "Program.cs").write_text(program)
        subprocess.run([args.dotnet, "run", "--project", str(work), "--verbosity", "quiet"], check=True)

if __name__ == "__main__":
    main()
