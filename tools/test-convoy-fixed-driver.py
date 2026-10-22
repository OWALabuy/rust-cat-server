#!/usr/bin/env python3
"""Execute production fixed-step movement and owned-contact handlers against deterministic scene stand-ins."""
from pathlib import Path
import re,subprocess,tempfile
s=Path('src/plugins/ConvoyEvent.cs').read_text()
def method(name):
 m=re.search(r'        private [^\n]+ '+name+r'\(',s);a=s.index('{',m.start());i=a+1;n=1
 while n:n+=(s[i]=='{')-(s[i]=='}');i+=1
 return s[m.start():i]
code=r'''
using System;using System.Collections.Generic;using System.Linq;
struct Vector3{public float x,y,z;public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}public static Vector3 zero=>new Vector3();public static Vector3 up=>new Vector3(0,1,0);public float sqrMagnitude=>x*x+y*y+z*z;public static Vector3 operator+(Vector3 a,Vector3 b)=>new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator*(Vector3 a,float n)=>new Vector3(a.x*n,a.y*n,a.z*n);public static Vector3 operator/(Vector3 a,float n)=>a*(1/n);}
struct Quaternion{public static Quaternion LookRotation(Vector3 v)=>new Quaternion();public static Vector3 operator*(Quaternion q,Vector3 p)=>p;public static Quaternion operator*(Quaternion a,Quaternion b)=>a;}
class Transform{public Vector3 localPosition;public Quaternion localRotation;}
class Rigidbody{public bool isKinematic=true,useGravity;public int Moves;public Vector3 position;public Quaternion rotation;public void MovePosition(Vector3 p){Moves++;position=p;}public void MoveRotation(Quaternion q){rotation=q;}}
class Net{public NetId ID=new NetId();}class NetId{public ulong Value;}
class BaseEntity{public bool IsDestroyed;public BaseEntity Parent;public Net net=new Net();public Transform transform=new Transform();public List<Collider> Colliders=new List<Collider>();public T[] GetComponentsInChildren<T>(bool b)=>Colliders.Cast<T>().ToArray();public BaseEntity GetParentEntity()=>Parent;}
class BasePlayer:BaseEntity{public bool IsNpc;}class NPCPlayer:BasePlayer{public bool Boarded=true;}class ScientistNPC:NPCPlayer{}
class HeldEntity:BaseEntity{public BasePlayer Owner;public BasePlayer GetOwnerPlayer()=>Owner;}
class LootContainer:BaseEntity{}
class Collider{public BaseEntity Owner;public BasePlayer PlayerParent;public int Writes;int exclude,priority;public int excludeLayers{get=>exclude;set{exclude=value;Writes++;}}public int layerOverridePriority{get=>priority;set{priority=value;Writes++;}}public T GetComponentInParent<T>()where T:class=>typeof(T)==typeof(BasePlayer)?PlayerParent as T:Owner as T;}
class Record{public string Event="run",Kind="car";}
enum Phase{Patrol,Battle,Returning}
class Run{public string Id="run";public Phase Phase=Phase.Patrol;public List<ulong> Cars=new List<ulong>{1};}
class Road{public float Length=9999;}
class Settings{public float SpeedMetresPerSecond=4;}
class Test{
class CarrierMotion{public BaseEntity Entity;public Rigidbody Body;public int Slot;public Vector3 Position;public Quaternion Rotation;}
class CargoMotion{public LootContainer Box;public CarrierMotion Carrier;public Rigidbody Body;public Vector3 Position,LocalPosition;public Quaternion Rotation,LocalRotation;}
class OwnedContact{public Collider Collider;public BaseEntity Owner;public int Exclude,Priority;}
Run Current=new Run();bool driveArmed=true,healthy=true,patched=true,boardingRecovery;double nextContactRefresh;string driveEvent="run",driveFault,contactEvent;CarrierMotion[] driveCars;CargoMotion[] driveCargo;float distance;int travelDirection=1,projectileContactMask=1<<20;Vector3 center;Road road=new Road();Settings settings=new Settings();
Dictionary<Collider,OwnedContact> ownedContacts=new Dictionary<Collider,OwnedContact>();Dictionary<ulong,BaseEntity> entities=new Dictionary<ulong,BaseEntity>();Dictionary<BaseEntity,Record> records=new Dictionary<BaseEntity,Record>();
int EntityLookups,PointSamples,TangentSamples;BaseEntity Entity(ulong id){EntityLookups++;return entities[id];}Record FindExact(BaseEntity e)=>records.TryGetValue(e,out var r)?r:null;bool IsOurBoss(BaseEntity e)=>false;bool IsAssignedBoardedGuard(NPCPlayer p)=>p!=null&&p.IsNpc&&p.Boarded;void ValidateProjectileContacts(){}
bool IsLoopRoad(Road r)=>true;Vector3 RoutePoint(float p){PointSamples++;return new Vector3(p,0,0);}Vector3 RouteTangent(float p){TangentSamples++;return new Vector3(1,0,0);}static class Rules{public static bool RoadEnd(float p,int d,float length)=>false;public static float CarDistance(float p,int d,int slot)=>p-d*slot*12;}
'''+''.join(method(n) for n in ['StopPatrolDriver','DrivePatrol','ApplyCargoMotion','OwnContactEntity','RefreshOwnedContacts','RestoreOwnedContact','RestoreGuardContacts','RestoreOwnedContacts'])+r'''
static int checks;static void Check(bool b,string label){if(!b)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
static Test New(){var h=new Test();var car=new BaseEntity();car.net.ID.Value=1;h.entities[1]=car;h.records[car]=new Record();var carrier=new CarrierMotion{Entity=car,Body=new Rigidbody(),Slot=0};h.driveCars=new[]{carrier};h.driveCargo=new[]{new CargoMotion{Box=new LootContainer{Parent=car},Carrier=carrier,Body=new Rigidbody(),LocalPosition=new Vector3(2,1,0)}};return h;}
static void Main(){
 var h=New();for(int i=0;i<16;i++)h.DrivePatrol(.0625f);Check(Math.Abs(h.distance-4)<.001,"native 16Hz fixed step advances four metres in one second");Check(h.driveCars[0].Body.Moves==16,"body driven per physics step not control Tick");Check(h.driveCargo[0].Body.position.x==6&&h.driveCargo[0].Body.position.y==1.4f,"cargo uses same-frame carrier pose and immutable mount");
 foreach(int unrelated in new[]{0,100000}){var fleet=New();fleet.Current.Cars=Enumerable.Range(1,9).Select(i=>(ulong)i).ToList();fleet.driveCars=Enumerable.Range(0,9).Select(i=>new CarrierMotion{Entity=new BaseEntity(),Body=new Rigidbody(),Slot=i}).ToArray();fleet.driveCargo=Enumerable.Range(0,12).Select(i=>new CargoMotion{Carrier=fleet.driveCars[i%9],Box=new LootContainer{Parent=fleet.driveCars[i%9].Entity},Body=new Rigidbody(),LocalPosition=new Vector3(1,1,0)}).ToArray();for(int i=0;i<unrelated;i++)fleet.entities[(ulong)(1000+i)]=new BaseEntity();for(int tick=0;tick<1000;tick++)fleet.DrivePatrol(.0625f);Check(fleet.EntityLookups==0&&fleet.PointSamples==9000&&fleet.TangentSamples==9000,"maximum nine-car twelve-cargo driver uses fixed work beside "+unrelated+" unrelated entities");Check(fleet.driveCars.All(c=>c.Body.Moves==1000)&&fleet.driveCargo.All(c=>c.Body.Moves==1000)&&Math.Abs(fleet.driveCars[0].Position.x-fleet.driveCars[8].Position.x-96)<.001,"maximum formation keeps same-frame cargo movement and twelve-metre car spacing beside "+unrelated+" unrelated entities");}
 var lag=New();lag.DrivePatrol(3);Check(lag.distance==1,"stall fixed delta bounded without oversized leap");
 var old=New();old.driveEvent="old";old.DrivePatrol(.1f);Check(old.distance==0&&old.driveCars[0].Body.Moves==0,"old event cache never advances new event");
 foreach(var phase in new[]{Phase.Battle,Phase.Returning}){var p=New();p.Current.Phase=phase;p.DrivePatrol(.1f);Check(p.distance==0,"no pending drive during "+phase);}
 var stop=New();stop.StopPatrolDriver();stop.DrivePatrol(.1f);Check(stop.distance==0&&stop.driveCars.Length==0,"claim stop removes unconsumed plans");
 var fail=New();var retained=fail.driveCars[0].Body;fail.driveCargo[0].Box.Parent=null;fail.DrivePatrol(.1f);Check(fail.driveFault!=null&&retained.Moves==0&&fail.distance==0,"cargo failure preflights before every car commit");
 var ghost=New();var collider=new Collider{Owner=ghost.entities[1]};collider.excludeLayers=8;collider.layerOverridePriority=4;ghost.entities[1].Colliders.Add(collider);ghost.RefreshOwnedContacts();Check(collider.excludeLayers==(8|~(1<<20))&&collider.layerOverridePriority==int.MaxValue,"only owned collider contact mask changes; projectile retained");int writes=collider.Writes;ghost.RefreshOwnedContacts();Check(collider.Writes==writes,"unchanged masks are not rewritten each control tick");
 var person=new BasePlayer();var pc=new Collider{Owner=person,PlayerParent=person};ghost.entities[1].Colliders.Add(pc);ghost.RefreshOwnedContacts();Check(pc.Writes==0,"standing real player collision settings never changed");
 var outsider=new Collider{Owner=new BaseEntity()};ghost.entities[1].Colliders.Add(outsider);ghost.RefreshOwnedContacts();Check(outsider.Writes==0,"unregistered child ownership not inferred from car");
 var guard=new ScientistNPC{IsNpc=true};var gun=new HeldEntity{Owner=guard};var gc=new Collider{Owner=gun,PlayerParent=guard};gc.excludeLayers=16;gc.layerOverridePriority=2;ghost.entities[1].Colliders.Add(gc);ghost.RefreshOwnedContacts();Check(ghost.ownedContacts[gc].Owner==guard,"held collider bookkeeping belongs to boarded NPC");ghost.RestoreGuardContacts(guard);Check(gc.excludeLayers==16&&gc.layerOverridePriority==2,"NPC dismount restores original equipment contact properties");
 ghost.RestoreOwnedContacts();Check(collider.excludeLayers==8&&collider.layerOverridePriority==4&&ghost.ownedContacts.Count==0,"final cleanup restores exact original mask and priority");
 Console.WriteLine(checks+" production fixed-driver/contact checks passed");}}
'''
assert 'PrepareContinuousPatrolPass(' not in method('Move') and 'UpdatePasses(' not in method('Tick')
assert 'Physics.' not in method('DrivePatrol') and 'SendNetworkUpdate' not in method('DrivePatrol')+method('ApplyCargoMotion')
assert 'Blocked(' not in method('SelectStart') and 'SolidObstacle(' not in method('SelectStart')
with tempfile.TemporaryDirectory(prefix='convoy-driver-') as d:
 p=Path(d);(p/'Program.cs').write_text(code);(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>');subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
