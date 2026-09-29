#!/usr/bin/env python3
"""Count production collision-ledger growth/release with native stand-ins, not Unity timing.
Bounds and destruction are deterministic inputs; no server, physics engine or runtime writes.
"""
from pathlib import Path
import re, subprocess, tempfile
source=Path('src/plugins/ConvoyEvent.cs').read_text()
def method(name):
    m=re.search(r'        private [^\n]+ '+name+r'\(',source)
    a=source.index('{',m.start()); i=a+1; depth=1
    while depth:
        depth+=(source[i]=='{')-(source[i]=='}'); i+=1
    return source[m.start():i]
code=r'''using System;using System.Linq;using System.Collections.Generic;
class GameObject{public bool activeInHierarchy=true;}
class Bounds{public bool Touch;public bool Intersects(Bounds b)=>Touch&&b.Touch;}
class Collider{static int sequence;public int Id=++sequence;public bool enabled=true;public GameObject gameObject=new GameObject();public Bounds bounds=new Bounds();public int GetInstanceID()=>Id;public T GetComponent<T>()where T:class=>null;}
class Transform{public Vector3 position=new Vector3();}
struct Vector3{public float x;public static float Distance(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x);}
class BaseEntity{public bool IsDestroyed;public Collider[] Colliders=Array.Empty<Collider>();public Transform transform=new Transform();public T[] GetComponentsInChildren<T>(bool b)=>typeof(T)==typeof(Collider)?Colliders.Cast<T>().ToArray():Array.Empty<T>();}
class BasePlayer:BaseEntity{public bool IsNpc;}
class BaseVehicle:BaseEntity{public List<BasePlayer> Riders=new List<BasePlayer>();public void GetMountedPlayers(List<BasePlayer> into)=>into.AddRange(Riders);}
class HotAirBalloon:BaseEntity{}
class TriggerBase{public void OnTriggerExit(Collider c){}}
class TriggerHurtNotChild:TriggerBase{public BaseEntity SourceEntity;public Collider triggerCollider;}
class TriggerTrainCollisions:TriggerBase{public Collider triggerCollider;}
class TrainCar:BaseEntity{public TriggerTrainCollisions FrontCollisionTrigger,RearCollisionTrigger;}
static class Time{public static int frameCount;}
static class Physics{public static Dictionary<string,bool> Ignored=new Dictionary<string,bool>();public static string Key(Collider a,Collider b)=>a.Id+":"+b.Id;public static bool GetIgnoreCollision(Collider a,Collider b)=>Ignored.TryGetValue(Key(a,b),out var v)&&v;public static void IgnoreCollision(Collider a,Collider b,bool v)=>Ignored[Key(a,b)]=v;}
class Test{
enum Phase{Patrol,Battle}class Run{public Phase Phase;public List<ulong> Cars=Enumerable.Range(1,9).Select(i=>(ulong)i).ToList();}Run Current=new Run();float distance;int travelDirection=1;Vector3 center;
class PassState{public BaseEntity Target;public Collider FixedCollider;public bool Fixed;public int RefreshedFrame=-1;public float StartDistance;public HashSet<BaseEntity> Members=new HashSet<BaseEntity>();public HashSet<string> Pairs=new HashSet<string>();}
class CollisionPair{public Collider Own,Other;public TriggerBase TargetTrigger;public bool OriginalIgnored;public HashSet<PassState> Users=new HashSet<PassState>();}
List<PassState> passes=new List<PassState>();Dictionary<string,CollisionPair> collisionPairs=new Dictionary<string,CollisionPair>();Collider[] own=Array.Empty<Collider>();Collider[] PassOwnColliders()=>own;
static bool RelevantPassCollider(Collider c)=>c!=null&&c.enabled&&c.gameObject.activeInHierarchy;
IEnumerable<BasePlayer> BalloonPassengers(HotAirBalloon b)=>Array.Empty<BasePlayer>();IEnumerable<TriggerBase> BalloonCrushTriggers(HotAirBalloon b)=>Array.Empty<TriggerBase>();bool IsPartOf(BaseEntity a,BaseEntity b)=>ReferenceEquals(a,b);
static Collider TriggerCollider(TriggerBase t)=>t is TriggerTrainCollisions a?a.triggerCollider:t is TriggerHurtNotChild b?b.triggerCollider:null;
void PruneObstacleWaits(){}void UpdateMarkers(){}void Puts(string s){}
class DetourRules{public static bool FixedPassCleared(float head,float start,int direction,int count)=>(head-start)*direction>=count*12+14;}
'''+''.join(method(n) for n in ['EnsurePassIgnored','BeginPassRefresh','RefreshPassPairs','RefreshFixedPassPairs','MaintainPassPairs','PassOverlaps','ReleasePass','UpdatePasses'])+r'''
static int checks;static void Check(bool b,string s){if(!b)throw new Exception(s);checks++;}
static Collider[] Make(int n)=>Enumerable.Range(0,n).Select(_=>new Collider()).ToArray();
PassState Fixed(Collider c){var s=new PassState{Fixed=true,FixedCollider=c};passes.Add(s);RefreshFixedPassPairs(s);return s;}
void Tick(){Time.frameCount++;UpdatePasses();}
static void Main(){
var h=new Test{own=Make(90)};var obstacle=new Collider();h.own[0].bounds.Touch=obstacle.bounds.Touch=true;var fixedState=h.Fixed(obstacle);
Check(h.collisionPairs.Count==90,"one localized obstacle expands to all nine cars, ten colliders each");Console.WriteLine("localized_fixed actual_contact_pairs=1 registered_pairs="+h.collisionPairs.Count);
for(int i=0;i<20;i++)h.Tick();Check(h.collisionPairs.Count==90,"stable refresh deduplicates keys");
h.distance=1000;h.Tick();Check(h.passes.Count==1&&h.collisionPairs.Count==90,"long RoadMesh overlap retains entire state past tail threshold");Console.WriteLine("long_mesh beyond_tail_distance=1000 retained_pairs="+h.collisionPairs.Count);
h.own[0].bounds.Touch=false;h.Tick();Check(h.passes.Count==0&&h.collisionPairs.Count==0,"whole-state release after all bounds separate");Check(!Physics.GetIgnoreCollision(h.own[0],obstacle),"original false restored");
h=new Test{own=Make(90)};obstacle=new Collider();Physics.IgnoreCollision(h.own[0],obstacle,true);var a=h.Fixed(obstacle);var b=h.Fixed(obstacle);Check(h.collisionPairs.Count==90&&h.collisionPairs.Values.All(p=>p.Users.Count==2),"shared users do not duplicate dictionary");h.ReleasePass(a);Check(h.collisionPairs.Count==90&&Physics.GetIgnoreCollision(h.own[0],obstacle),"one user release preserves remaining");h.ReleasePass(b);Check(h.collisionPairs.Count==0&&Physics.GetIgnoreCollision(h.own[0],obstacle),"last release preserves preexisting true");
h=new Test{own=Make(90)};obstacle=new Collider();var rebuild=h.Fixed(obstacle);for(int i=0;i<5;i++){foreach(var c in h.own)c.enabled=false;h.own=Make(90);h.Tick();}Check(h.collisionPairs.Count==540,"disabled and replaced collider generations remain until whole-state release");Console.WriteLine("collider_rebuild generations=6 active_own=90 ledger_pairs="+h.collisionPairs.Count);
h.distance=1000;h.Tick();Check(h.collisionPairs.Count==0,"disabled stale generations released with state");
h=new Test{own=Make(90)};var car=new BaseVehicle{Colliders=Make(2)};var rider=new BasePlayer{Colliders=Make(1)};car.Riders.Add(rider);var dynamicState=new PassState{Target=car};dynamicState.Members.Add(car);h.passes.Add(dynamicState);h.Tick();Check(h.collisionPairs.Count==270,"vehicle and passenger all-to-all pairs");car.Riders.Clear();h.Tick();Check(dynamicState.Members.Contains(rider)&&h.collisionPairs.Count==270,"dismounted passenger retained in Members until state release");rider.Colliders[0].bounds.Touch=h.own[0].bounds.Touch=true;h.distance=1000;h.Tick();Check(h.passes.Count==1,"dismounted rider overlap can retain whole vehicle state beyond tail");Console.WriteLine("departed_passenger mounted_count=0 retained_members="+dynamicState.Members.Count+" retained_pairs="+h.collisionPairs.Count);
car.IsDestroyed=true;h.Tick();Check(h.passes.Count==1,"destroyed root with surviving passenger overlap remains");rider.Colliders[0].enabled=false;h.Tick();Check(h.passes.Count==0&&h.collisionPairs.Count==0,"destroyed target retires after remaining active overlap gone");
h=new Test{own=Make(90)};for(int i=0;i<100;i++)h.Fixed(new Collider{bounds=new Bounds{Touch=true}});h.own[0].bounds.Touch=true;h.distance=10000;h.Tick();Check(h.passes.Count==100&&h.collisionPairs.Count==9000,"independent wide mesh states multiply retained ledger");Console.WriteLine("wide_fixed_states=100 own_colliders=90 retained_pairs="+h.collisionPairs.Count);foreach(var state in h.passes.ToArray())h.ReleasePass(state);Check(h.collisionPairs.Count==0,"explicit maintenance release clears ledger");
Console.WriteLine(checks+" production collision lifecycle checks passed; no Unity timing measured");}}
'''
with tempfile.TemporaryDirectory(prefix='convoy-collision-lifecycle-') as d:
    p=Path(d); (p/'Program.cs').write_text(code)
    (p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
    subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
