#!/usr/bin/env python3
"""Run retained geometry helpers and current claim policy. Legacy detour/support helpers are historical regression coverage, NOT the 0.2.17 patrol movement path; immediate motion is tested separately. No server mutation."""
from pathlib import Path
import argparse,subprocess,tempfile,re
ROOT=Path(__file__).resolve().parents[1]
def extract(source,name):
 m=re.search(r'        private (?:static )?[\w<>,?\[\]]+\s+'+re.escape(name)+r'\(',source)
 start=source.index('{',m.start());arrow=source.find('=>',m.start(),start)
 if arrow!=-1:return source[m.start():source.index(';',arrow)+1]
 i=start+1;depth=1
 while depth:
  depth+=(source[i]=='{')-(source[i]=='}');i+=1
 return source[m.start():i]
def main():
 a=argparse.ArgumentParser();a.add_argument('--dotnet',default='/tmp/dotnet-portablemini/dotnet');a.add_argument('--source',default=str(ROOT/'src/plugins/ConvoyEvent.cs'));args=a.parse_args()
 source=Path(args.source).read_text()
 assert 'PlanDeployment(out var landings)' in extract(source,'ClaimActor')
 rules=source.split('// BEGIN CONVOY DETOUR RULES')[1].split('// END CONVOY DETOUR RULES')[0]
 profile_tests='\n  var measured=new[]{new Hit{point=new Vector3{x=-1273.440000f,y=14.179000f,z=-769.720000f},normal=new Vector3{x=0.000000f,y=1.000000f,z=-0.010000f}},\nnew Hit{point=new Vector3{x=-1272.030000f,y=14.286000f,z=-767.980000f},normal=new Vector3{x=-0.110000f,y=0.990000f,z=-0.090000f}},\nnew Hit{point=new Vector3{x=-1270.620000f,y=14.558000f,z=-766.230000f},normal=new Vector3{x=-0.160000f,y=0.980000f,z=-0.080000f}},\nnew Hit{point=new Vector3{x=-1269.210000f,y=15.105000f,z=-764.490000f},normal=new Vector3{x=-0.180000f,y=0.970000f,z=-0.150000f}},\nnew Hit{point=new Vector3{x=-1267.800000f,y=15.591000f,z=-762.740000f},normal=new Vector3{x=-0.150000f,y=0.980000f,z=-0.130000f}},\nnew Hit{point=new Vector3{x=-1272.120000f,y=14.164000f,z=-770.790000f},normal=new Vector3{x=0.030000f,y=1.000000f,z=-0.030000f}},\nnew Hit{point=new Vector3{x=-1270.710000f,y=14.332000f,z=-769.050000f},normal=new Vector3{x=-0.060000f,y=0.990000f,z=-0.130000f}},\nnew Hit{point=new Vector3{x=-1269.300000f,y=14.687000f,z=-767.300000f},normal=new Vector3{x=-0.160000f,y=0.980000f,z=-0.080000f}},\nnew Hit{point=new Vector3{x=-1267.890000f,y=15.181000f,z=-765.550000f},normal=new Vector3{x=-0.180000f,y=0.970000f,z=-0.150000f}},\nnew Hit{point=new Vector3{x=-1266.480000f,y=15.649000f,z=-763.810000f},normal=new Vector3{x=-0.150000f,y=0.980000f,z=-0.130000f}},\nnew Hit{point=new Vector3{x=-1270.800000f,y=14.083000f,z=-771.860000f},normal=new Vector3{x=0.030000f,y=1.000000f,z=-0.030000f}},\nnew Hit{point=new Vector3{x=-1269.390000f,y=14.275000f,z=-770.110000f},normal=new Vector3{x=-0.060000f,y=0.990000f,z=-0.130000f}},\nnew Hit{point=new Vector3{x=-1267.980000f,y=14.719000f,z=-768.370000f},normal=new Vector3{x=-0.210000f,y=0.960000f,z=-0.170000f}},\nnew Hit{point=new Vector3{x=-1266.570000f,y=15.236000f,z=-766.620000f},normal=new Vector3{x=-0.110000f,y=0.990000f,z=-0.110000f}},\nnew Hit{point=new Vector3{x=-1265.160000f,y=15.673000f,z=-764.880000f},normal=new Vector3{x=-0.100000f,y=0.990000f,z=-0.120000f}}};\n  mesh=new MeshCollider{Samples=measured};var oldStop=new Vector3{x=-1269.3f,y=14.5f,z=-767.3f};var oldForward=new Vector3{x=.63f,y=.07f,z=.78f};\n  Check(SupportedRoadSurface(mesh,oldStop,oldForward,extent),"measured fifteen-point old blocked RoadMesh profile is recognized as continuous ground");\n  Physics.Slope=false;Physics.Hits=new[]{new Hit{collider=mesh}};\n  Check(h.NativeSupport(oldStop,oldForward,extent),"detour support reuses same verified road surface instead of rejecting curved road by spline pitch");\n  Check(!RoadSurfaceLink(new Vector3(),Vector3.up,new Vector3{x=1,y=.8f},Vector3.up),"smooth-road exception still rejects abrupt step not explained by surface normals");\n  measured[9]=new Hit{point=new Vector3{x=measured[9].point.x,y=measured[9].point.y+1,z=measured[9].point.z},normal=Vector3.up};\n  Check(!SupportedRoadSurface(mesh,oldStop,oldForward,extent),"raised obstacle inserted into observed road footprint remains blocked");\n' if 'private static bool RoadSurfaceLink(' in source else ''
 code=r'''
using System;using System.Linq;using System.Collections.Generic;
class Vector3 {public Vector3(){}public Vector3(float a,float b,float c){x=a;y=b;z=c;}public float x,y,z;public float sqrMagnitude=>x*x+y*y+z*z;public static Vector3 Cross(Vector3 a,Vector3 b)=>new Vector3{x=a.y*b.z-a.z*b.y,y=a.z*b.x-a.x*b.z,z=a.x*b.y-a.y*b.x};public static Vector3 up=>new Vector3{y=1};public static Vector3 down=>new Vector3{y=-1};public static Vector3 operator+(Vector3 a,Vector3 b)=>new Vector3{x=a.x+b.x,y=a.y+b.y,z=a.z+b.z};public static Vector3 operator*(Vector3 a,float b)=>new Vector3{x=a.x*b,y=a.y*b,z=a.z*b};public static float Angle(Vector3 a,Vector3 b)=>(float)(Math.Acos(Math.Clamp((a.x*b.x+a.y*b.y+a.z*b.z)/Math.Sqrt(a.sqrMagnitude*b.sqrMagnitude),-1,1))*180/Math.PI);public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));public Vector3 normalized=>this;public static Vector3 operator*(Vector3 x,int y)=>new Vector3{x=x.x*y,y=x.y*y,z=x.z*y};}
class HotAirBalloon:BaseEntity{} class BaseNpc:BaseEntity{} namespace Rust.Ai.Gen2{class BaseNPC2:global::BaseEntity{}} class BaseNPC2:Rust.Ai.Gen2.BaseNPC2{}
class BaseEntity{public BaseEntity Parent;public BaseEntity GetParentEntity()=>Parent;public ulong OwnerID;public string ShortPrefabName;public bool IsDestroyed;public Transform transform=new Transform();} class BaseVehicle:BaseEntity{} class ModularCar:BaseVehicle{} class TrainCar:BaseVehicle{} class BradleyAPC:BaseEntity{} class StorageContainer:BaseEntity{} class BuildingBlock:BaseEntity{}
class GameObject{public string name="Road Mesh";public bool activeInHierarchy=true;}
class Transform{public Quaternion rotation=new Quaternion();public Vector3 position=new Vector3();public string name="Road 0";public Transform parent;}
class Quaternion{public static Quaternion LookRotation(Vector3 v)=>new Quaternion();}
class Bounds{public bool Overlap=true;public bool Intersects(Bounds other)=>Overlap && other.Overlap;public Vector3 center=new Vector3();}
class Ray{public Vector3 origin;public Ray(Vector3 o,Vector3 d){origin=o;}}
class BoxCollider:Collider{} class SphereCollider:Collider{} class CapsuleCollider:Collider{} class WheelCollider:Collider{}
class Collider{public bool enabled=true;public string name="collider";public Bounds bounds=new Bounds();public bool isTrigger;public BaseEntity Entity;public GameObject gameObject=new GameObject();public Transform transform=new Transform{parent=new Transform()};public T GetComponentInParent<T>()where T:class=>Entity as T;public virtual bool Raycast(Ray ray,out Hit hit,float d){hit=null;return false;}}
class TerrainCollider:Collider{}
class MeshCollider:Collider{public bool convex;public Hit[] Samples;public int Mode,Queries;public override bool Raycast(Ray ray,out Hit hit,float d){Queries++;if(Samples!=null){hit=Samples.OrderBy(h=>Math.Abs(h.point.x-ray.origin.x)+Math.Abs(h.point.z-ray.origin.z)).First();return true;}hit=new Hit{point=new Vector3{x=ray.origin.x,y=ray.origin.y-2+(Mode==1?2:0),z=ray.origin.z},normal=new Vector3{y=Mode==2?.5f:1}};return Mode!=3;}}
static class Mathf{public static float Abs(float f)=>Math.Abs(f);}
class Hit{public Collider collider=new TerrainCollider();public Vector3 point,normal;public float distance;}
enum QueryTriggerInteraction{Ignore}
static class Physics{public static bool Penetrates;public static int PenetrationCalls,Restores;public static Vector3 PenetrationDirection=Vector3.up;public static float Depth=.1f;public static void IgnoreCollision(Collider a,Collider b,bool ignored){Restores++;}public static bool ComputePenetration(Collider a,Vector3 pa,Quaternion qa,Collider b,Vector3 pb,Quaternion qb,out Vector3 d,out float depth){PenetrationCalls++;d=PenetrationDirection;depth=Depth;return Penetrates;}public static Collider[] Overlaps=new Collider[0];public static Collider[] OverlapBox(Vector3 p,Vector3 e,Quaternion q,int m,QueryTriggerInteraction t)=>Overlaps;public static Func<Vector3,Hit[]> Surface;public static bool Slope,Offset;public static Hit[] Hits=new Hit[0];public static Hit[] RaycastAll(Vector3 a,Vector3 b,float d,int m,QueryTriggerInteraction q)=>Surface!=null?Surface(a):Offset?new[]{new Hit{point=new Vector3{x=a.x,y=a.y-2+.26f,z=a.z},normal=Vector3.up,distance=2}}:Slope?new[]{new Hit{point=new Vector3{x=a.x,y=.2f*a.x,z=a.z},normal=new Vector3{x=-.1961161f,y=.9805807f},distance=2}}:Hits;}
static class WaterLevel{public static bool Test(Vector3 a,bool b,bool c,object d)=>false;}
class ScientistNPC:BasePlayer{}
class BasePlayer:BaseEntity {public bool IsConnected=true;public bool IsDead()=>false;public BaseVehicle mounted;public BaseVehicle GetMountedVehicle()=>mounted;public BaseVehicle GetMounted()=>mounted;public bool IsNpc;public int Notices;public void ChatMessage(string s){Notices++;}}
class PathInterpolator {public bool Circular;public int MinIndex=0,MaxIndex=100,DefaultMinIndex=0,DefaultMaxIndex=100;public float Length=1500;public Vector3 GetPoint(float x)=>Circular?new Vector3{x=(float)(Math.Sin(Math.Clamp(x,0,Length)/Length*2*Math.PI)*Length/(2*Math.PI)),z=(float)(Math.Cos(Math.Clamp(x,0,Length)/Length*2*Math.PI)*Length/(2*Math.PI))}:new Vector3{x=x};public Vector3 GetTangent(float x)=>new Vector3{x=1};}
class Tests {
RULES
 class LocalDetour{public float Start,Length;public int Direction;public Vector3[] Points;public bool Transit,CollectStatic;public HashSet<Collider> StaticColliders=new HashSet<Collider>();}
 static class Rules{public const int DynamicObstacleMask=1;public static BaseEntity PreferExisting(List<BaseEntity> targets,BaseEntity prior)=>targets.Contains(prior)?prior:targets.FirstOrDefault();public static bool MayPass(Phase phase,bool sameTarget,double elapsed)=>phase==Phase.Patrol && sameTarget && elapsed>=8;public const int VehicleObstacleMask=1;public static float CarDistance(float head,int direction,int index)=>head-direction*index*12;}
 class Record{public string Event,Kind;}
 Record Find(BaseEntity e)=>e is ScientistNPC && e.ShortPrefabName==null?new Record{Kind="npc"}:null;bool IsOurBoss(BaseEntity e)=>false;bool IsPassing(BaseEntity e)=>passes.Any(p=>p.Members.Contains(e));
 string DescribeBlocker(BaseEntity e,Vector3 p,BaseEntity own)=>"blocker";bool TransitCollider(Collider c)=>false;
 BaseEntity ObstacleEntity(Collider c)=>c.Entity;
 Vector3 RoutePoint(float p)=>new Vector3{x=p+.01f*p*p};
 enum Phase{Patrol,Battle}
 class Run{public string Id="test";public Phase Phase=Phase.Patrol;public HashSet<int> DefeatedBosses=new HashSet<int>();public List<int> Cars=Enumerable.Range(1,9).ToList();}
 Run Current=new Run();PathInterpolator road=new PathInterpolator();float distance=500;int travelDirection=1;double Now=10,nextTransitNotice;LocalDetour localDetour;
 class PassState{public BaseEntity Target;public bool Fixed,Immediate;public Collider FixedCollider;public float StartDistance;public HashSet<string> Pairs=new HashSet<string>();public HashSet<BaseEntity> Members=new HashSet<BaseEntity>();}
 class ObstacleWait{public double Since,LastSeen;public bool Connected;}Dictionary<BaseEntity,ObstacleWait> obstacleWaits=new Dictionary<BaseEntity,ObstacleWait>();BaseEntity waitingPassTarget;double waitingPassSince,nextImmediateCapacityWarning;
 List<PassState> passes=new List<PassState>();bool healthy=true,patched=true,overlapping;Vector3 center=new Vector3();
 bool PassOverlaps(PassState p)=>overlapping;
 class CollisionPair{public Collider Own,Other;public bool OriginalIgnored;public HashSet<PassState> Users=new HashSet<PassState>();}Dictionary<string,CollisionPair> collisionPairs=new Dictionary<string,CollisionPair>();
 string claimBlockCache,claimBlockEvent;Phase claimBlockPhase;double claimBlockChecked=-1;float claimBlockDistance;
 bool FixedPassActive=>passes.Any(p=>p.Fixed);bool TransitActive=>FixedPassActive;
 bool CanTransitCollider(Collider c)=>c!=null && !(c is TerrainCollider) && !(c.Entity is BaseVehicle) && !(c.Entity is BasePlayer);
 void RefreshPassPairs(PassState p)=>RefreshFixedPassPairs(p);
 void RefreshFixedPassPairs(PassState p){p.Pairs.Add("precise-pair");collisionPairs["precise-pair"]=new CollisionPair{Own=new Collider(),Other=p.FixedCollider};pairs++;}
 void ReleasePass(PassState p){passes.Remove(p);}
 bool BuildGeometry(float span,out LocalDetour p)=>TryBuildTransitGeometry(road,distance,travelDirection,Current.Cars.Count,new Vector3(),span,out p);
 bool BuildFirstGeometry(){foreach(float span in new[]{64f,128f,192f,256f})if(BuildGeometry(span,out localDetour))return true;return false;}
 string lastDetourFailure;bool DetourFailed(string reason){lastDetourFailure=reason;return false;}string FormatPosition(Vector3 p)=>p.x+","+p.y+","+p.z;string DetourColliderLabel(Collider c)=>"stub";
 double nextDetourAttempt;const float DetourLength=64;Vector3 DetourExtents()=>new Vector3();bool measuredTurn,invalidTangent;
 Vector3 RouteTangent(float p,LocalDetour candidate=null){if(invalidTangent)return new Vector3();if(measuredTurn && p>=6137.16f && p<=6138.16f){float d=p-6137.16f;float degrees=d<=.1f?.54644f*d/.1f:d<=.25f?.54644f+(4.19003f-.54644f)*(d-.1f)/.15f:d<=.5f?4.19003f+(10.31791f-4.19003f)*(d-.25f)/.25f:d<=.98f?10.31791f+(12.20253f-10.31791f)*(d-.5f)/.48f:12.20253f+(12.21648f-12.20253f)*(d-.98f)/.02f;double radians=degrees*Math.PI/180;return new Vector3{x=(float)Math.Sin(radians),z=(float)Math.Cos(radians)};}return new Vector3{x=1};}void ReportDetourFailures(List<string> failures){}
 class Ledger{public string LastBlockReason;}Ledger ledger=new Ledger();BaseEntity blockingEntity;Collider blockingCollider;
 bool badSupport,dynamicBlock,exitBlocked,geometricSweepFailure;float extraObstacleProgress=-1;int pairs,logs;Collider obstacle=new Collider();
 void Puts(string s){logs++;}void RefreshTransitPairs(){pairs++;}void UpdateMarkers(){}
 bool DetourSupport(Vector3 p,Vector3 t,Vector3 e){if(badSupport){lastDetourFailure="ground wet=true";return false;}return true;}
 bool DetourSweep(Vector3 from,Vector3 to,Vector3 a,Vector3 b,Vector3 e,bool pass=false,LocalDetour plan=null){
   if(plan==null){if(geometricSweepFailure){lastDetourFailure="sweep turn=15";return false;}return true;}
   if(dynamicBlock)return false;
   float progress=(to.x-plan.Start)*plan.Direction;
   if(progress==20 || progress==extraObstacleProgress || exitBlocked && progress>160){if(!plan.CollectStatic)return false;plan.StaticColliders.Add(obstacle);}
   return true;
 }
HANDLERS
 static int checks;static void Check(bool value,string label){if(!value)throw new Exception(label);checks++;}
 public static void Main(){
  Check(DetourRules.Lateral(0,64,8)==0 && DetourRules.Lateral(64,64,8)==0,"both joins have exactly zero offset");
  Check(Math.Abs(DetourRules.Lateral(32,64,8)-8)<.001,"bounded peak offset");
  Check(DetourRules.Lateral(-12,64,8)==0,"rear car behind start never jumps sideways");
  Check(DetourRules.Lateral(16,64,8)==-DetourRules.Lateral(16,64,-8),"left/right symmetry");
  Check(DetourRules.EndFits(500,-1,268,1500),"reverse transit fits same signed rule");
  Check(!DetourRules.EndFits(100,-1,268,1500),"reverse road endpoint rejected");
  Check(!DetourRules.EndFits(1400,1,268,1500),"forward road endpoint rejected");
  Check(!DetourRules.EndFits(500,0,268,1500),"invalid direction denied");
  Check(DetourRules.LimitStep(1,2,1)==.5f && DetourRules.LimitStep(-1,2,1)==-.5f,"curved route limits forward/reverse speed");
  Check(!DetourRules.TailPassed(600,500,1,9,64),"path retained until ninth car clear");
  Check(DetourRules.TailPassed(680,500,1,9,64),"path released after tail clearance");
  Check(!DetourRules.Ground(0,1,true),"water rejected");Check(!DetourRules.Ground(1,1,false),"cliff rejected");Check(!DetourRules.Ground(0,.8f,false),"steep ground rejected");
  var h=new Tests();Check(h.BuildFirstGeometry(),"native planning handler accepts supported bounded fixed obstacle");
  Check(h.localDetour.Start==404 && h.localDetour.Length==268,"nine car exit buffer includes entire 96m formation");
  Check(h.localDetour.Points[96].x==500,"activation leaves leader exactly at current position");
  Check(h.localDetour.Points[0].x==404,"activation leaves last vehicle exactly at current position");
  Check(!h.localDetour.CollectStatic && h.localDetour.StaticColliders.Count==1,"static whitelist frozen after planning");
  Check(h.pairs==0,"read-only full corridor geometry never activates collision pairs");h.localDetour=null;Check(h.TryPassFixedObstacle(h.obstacle),"fixed obstacle pass activates without distant exit preflight");
  var p=new BasePlayer();Check(!h.RejectTransitClaim(p) && p.Notices==0,"current policy fixed passage alone does not reject first hit");h.RejectTransitClaim(p);Check(p.Notices==0,"current policy sends no obsolete passage rejection notice");
  h.passes.Clear();h.localDetour=null;Check(!h.RejectTransitClaim(p),"normal claiming restored without queued claimant");
  h=new Tests{travelDirection=-1};Check(h.BuildFirstGeometry() && h.localDetour.Start==596 && h.localDetour.Points[96].x==500,"reverse formation follows same path without jumps");
  h=new Tests{exitBlocked=true};Check(!h.BuildFirstGeometry() && h.localDetour==null && h.pairs==0,"blocked full formation exit never enables transit");
  h=new Tests{dynamicBlock=true};Check(!h.BuildFirstGeometry() && h.pairs==0,"dynamic people and vehicles not waived by fixed obstacle fallback");
  h=new Tests{badSupport=true};Check(!h.BuildFirstGeometry() && h.pairs==0,"unsupported surface never enables transit");
  h=new Tests{distance=1400};Check(!h.BuildFirstGeometry(),"insufficient road rejected by actual planner");
  h=new Tests();h.BuildFirstGeometry();float step=h.DetourStep(1);Check(step>0 && step<1 && Enumerable.Range(0,9).All(i=>{float q=Rules.CarDistance(h.distance,1,i);return Vector3.Distance(h.RoutePoint(q),h.RoutePoint(q+step))<=1.00001f;}),"actual curved-step handler caps every vehicle physical step");
  h.travelDirection=-1;step=h.DetourStep(-1);Check(step<0 && step>-1 && Enumerable.Range(0,9).All(i=>{float q=Rules.CarDistance(h.distance,-1,i);return Vector3.Distance(h.RoutePoint(q),h.RoutePoint(q+step))<=1.00001f;}),"actual reverse curved-step handler caps every vehicle physical step");
  Physics.Hits=new[]{new Hit{point=new Vector3{y=2},normal=Vector3.up,distance=0},new Hit{point=new Vector3{y=0},normal=Vector3.up,distance=2}};
  Check(h.DetourGround(new Vector3(),out var ground) && ground.y==0,"actual surface handler skips invalid top hit and finds legitimate road below");
  Physics.Hits=new[]{new Hit{point=new Vector3{y=-2},normal=Vector3.up,distance=4}};
  Check(!h.DetourGround(new Vector3(),out ground),"actual surface handler still rejects deep unsupported ground");
  Physics.Hits=new[]{new Hit{collider=new Collider(),point=new Vector3{y=.5301f},normal=new Vector3{y=.97f},distance=1.4699f},new Hit{collider=new Collider(),point=new Vector3{y=.2877f},normal=new Vector3{x=-.1961161f,y=.9805807f},distance=1.7123f},new Hit{collider=new Collider(),point=new Vector3{y=.2746f},normal=new Vector3{y=.97f},distance=1.7254f},new Hit{collider=new MeshCollider(),point=new Vector3{y=.2858f},normal=Vector3.up,distance=1.7142f},new Hit{point=new Vector3{y=.0123f},normal=Vector3.up,distance=1.9877f}};
  Check(h.DetourGround(new Vector3(),out ground) && Math.Abs(ground.y-.2858f)<.0001f,"observed radiation-town rubble stack uses road deck below instead of rubble top or buried terrain");
  Physics.Hits=new[]{new Hit{collider=new Collider(),point=new Vector3{y=.1f},normal=Vector3.up,distance=1.9f}};
  Check(!h.DetourGround(new Vector3(),out ground),"upward static prop alone is not traversable support");
  Physics.Hits=new[]{new Hit{collider=new MeshCollider(),point=new Vector3{y=1},normal=Vector3.up,distance=1},new Hit{point=new Vector3{y=0},normal=Vector3.up,distance=2}};
  Check(h.DetourGround(new Vector3(),out ground) && ground.y==0,"invalid elevated road deck leaves valid underlying terrain for sweep to validate");
  Physics.Slope=true;Check(h.NativeSupport(new Vector3(),new Vector3{x=.9805807f,y=.1961161f},new Vector3{x=2.2f,z=5.5f}),"actual nine-point footprint follows ordinary longitudinal slope instead of falsely rejecting long hull");
  var mesh=new MeshCollider();var extent=new Vector3{x=1.7f,z=4.5f};var forward=new Vector3{z=1};
  Check(SupportedRoadSurface(mesh,new Vector3(),forward,extent) && mesh.Queries==15,"production road classifier requires all fifteen local support probes");
  mesh=new MeshCollider{Mode=1};Check(!SupportedRoadSurface(mesh,new Vector3(),forward,extent),"raised road-mesh wall still blocks");
  mesh=new MeshCollider{Mode=2};Check(!SupportedRoadSurface(mesh,new Vector3(),forward,extent),"vertical or excessive road normal still blocks");
  mesh=new MeshCollider{Mode=3};Check(!SupportedRoadSurface(mesh,new Vector3(),forward,extent),"unsupported road edge still blocks");
  mesh=new MeshCollider();mesh.Entity=new BuildingBlock();Check(!SupportedRoadSurface(mesh,new Vector3(),forward,extent) && mesh.Queries==0,"player building cannot qualify by road name");
  mesh=new MeshCollider();mesh.gameObject.name="Wall";Check(!SupportedRoadSurface(mesh,new Vector3(),forward,extent),"unrelated world mesh not globally waived");
  Physics.Slope=false;Physics.Hits=new Hit[0];h=new Tests();Check(!h.TryPlanDetour(false) && h.nextDetourAttempt==0,"clear front preprobe does not consume rear-obstacle retry cooldown");
  Check(!h.TryPlanDetour(true) && h.nextDetourAttempt==15 && h.localDetour==null,"same-tick rear obstacle reaches planner but unsafe sides never auto-activate old corridor transit");
  Check(DetourRules.BlendedHeight(0,.26f,0,64)==0 && DetourRules.BlendedHeight(0,.26f,64,64)==0,"height blend anchors both ends exactly without jump");
  Check(DetourRules.BlendedHeight(0,.65f,4,64)==.325f && DetourRules.BlendedHeight(0,.65f,8,64)==.65f,"height blend reaches sampled ground smoothly over eight metres");
  h=new Tests{extraObstacleProgress=161};Check(h.BuildFirstGeometry() && h.localDetour.Length==332,"next static vehicle in old exit advances bounded search to 128m span");
  h=new Tests{extraObstacleProgress=353};Check(h.BuildFirstGeometry() && h.localDetour.Length==268,"distant obstacle outside first safe full formation exit does not force extra transit");
  Physics.Offset=true;Physics.Slope=false;h=new Tests();Check(h.TryPlanDetour(true) && !h.localDetour.Transit && h.localDetour.Points[0].y==0 && h.localDetour.Points[1].y>0 && h.localDetour.Points[1].y<.26f && h.localDetour.Points[8].y==.26f && h.localDetour.Points[64].y==0,"actual planner accepts natural .26m road offset while preserving entry and exit anchors");Physics.Offset=false;
 ROAD_PROFILE_TESTS
  h=new Tests();h.Current=null;Check(h.TryBuildTransitGeometry(h.road,500,1,9,new Vector3(),128,out var diagnostic) && diagnostic.Length==332 && h.localDetour==null && h.pairs==0 && h.logs==0,"same production geometry validates scene without active run or collision/marker mutations");
  h=new Tests{exitBlocked=true};Check(h.TryPassFixedObstacle(h.obstacle) && h.passes.Count==1,"fixed pass is independent of distant occupied exit on same road");
  Check(!h.RejectTransitClaim(new BasePlayer()),"fixed pass no longer suspends claim; deployment preflight remains authoritative");
  Check(!DetourRules.FixedPassCleared(500,500,1,9) && !DetourRules.FixedPassCleared(620,500,1,9) && DetourRules.FixedPassCleared(622,500,1,9),"full nine-car progress gate prevents premature restoration before first overlap");
  Check(DetourRules.FixedPassCleared(378,500,-1,9),"reverse whole-formation passage uses signed road distance");
  h=new Tests{badSupport=true};Check(!h.TryPassFixedObstacle(h.obstacle) && h.pairs==0,"fixed pass refuses unsupported terrain before installing exceptions");
  h=new Tests();Check(!h.TryPassFixedObstacle(new TerrainCollider()) && !h.TryPassFixedObstacle(new Collider{Entity=new BaseVehicle()}) && !h.TryPassFixedObstacle(new Collider{Entity=new BasePlayer()}),"terrain and dynamic targets are outside fixed pass");
  h=new Tests();h.Current.Phase=Phase.Battle;Check(!h.TryPassFixedObstacle(h.obstacle),"battle cannot start a fixed exception");
  h=new Tests();bool allocated=true;for(int i=0;i<64;i++)allocated &= h.TryPassFixedObstacle(new Collider());Check(allocated,"first 64 fixed instances have precise pass state");
  Check(!h.TryPassFixedObstacle(new Collider()) && h.passes.Count==64,"sixty-fifth simultaneous fixed obstacle denied");
  h=new Tests();h.TryPassFixedObstacle(h.obstacle);h.TryPassFixedObstacle(h.obstacle);Check(h.passes.Count==1,"same collider reuses existing pass state");
  h=new Tests();h.TryPassFixedObstacle(h.obstacle);h.UpdatePasses();Check(h.passes.Count==1,"actual UpdatePasses retains pre-overlap fixed exception until tail can clear");
  h.distance=622;h.overlapping=true;h.UpdatePasses();Check(h.passes.Count==1,"actual UpdatePasses does not restore while any exact pair still overlaps");
  h.overlapping=false;h.UpdatePasses();Check(h.passes.Count==0,"actual UpdatePasses restores only after signed full formation progress and separation");
  h=new Tests();h.localDetour=new LocalDetour{Length=64};Check(h.TryPassFixedObstacle(h.obstacle) && h.localDetour.Length==64,"new fixed obstruction on validated detour uses same path and retains original rejoin");
  h=new Tests();for(int i=0;i<64;i++)h.passes.Add(new PassState{Fixed=true});Check(!h.PassCapacity(true) && h.PassCapacity(false),"64 fixed exceptions do not consume dynamic eight-target capacity");
  h=new Tests();for(int i=0;i<8;i++)h.passes.Add(new PassState());Check(h.PassCapacity(true) && !h.PassCapacity(false),"eight dynamic targets do not consume fixed capacity");
  h=new Tests{badSupport=true};foreach(var id in h.Current.Cars)h.Current.DefeatedBosses.Add(id);Check(h.TryPassFixedObstacle(h.obstacle),"destroyed slots do not impose phantom terrain support checks");
  h=new Tests();h.Current=null;Check(!h.DetourColliderIgnored(new Collider{Entity=new BaseVehicle()},false),"read-only no-active-event geometry still sees unregistered vehicles instead of null ownership equality");
  h=new Tests{geometricSweepFailure=true,blockingEntity=new BasePlayer(),blockingCollider=new Collider(),lastDetourFailure="old cause"};h.ledger.LastBlockReason="dynamic old player";h.localDetour=new LocalDetour();
  Check(!h.ValidateDetourMotion(501) && h.blockingEntity==null && h.blockingCollider==null && h.ledger.LastBlockReason.Contains("sweep turn=15") && !h.ledger.LastBlockReason.Contains("player"),"motion turn rejection replaces old player diagnostic and cannot reuse previous target");
  h=new Tests{badSupport=true,blockingEntity=new BasePlayer(),blockingCollider=new Collider()};h.localDetour=new LocalDetour();
  Check(!h.ValidateDetourMotion(501) && h.blockingEntity==null && h.blockingCollider==null && h.ledger.LastBlockReason.Contains("wet=true") && h.ledger.LastBlockReason.Contains("car=0"),"motion support rejection reports exact probe and underlying reason with no pass target");
  h=new Tests();var targetA=new ModularCar();var targetB=new ModularCar();
  for(int tick=0;tick<=18;tick++){h.Now=10+tick*.5;h.TryPassObstacle(tick%2==0?targetA:targetB);}
  Check(h.passes.Any(x=>ReferenceEquals(x.Target,targetA)) && h.passes.Any(x=>ReferenceEquals(x.Target,targetB)),"actual dynamic pass handler allows independently observed alternating A/B to reach eight seconds");
  h=new Tests();h.TryPassObstacle(targetA);h.Now=11;h.TryPassObstacle(null);h.Now=11.5;h.TryPassObstacle(targetA);Check(h.obstacleWaits[targetA].Since==10,"short null geometric sample cannot reset independently observed live target");
  h.Now=15;h.TryPassObstacle(null);h.TryPassObstacle(targetA);Check(h.obstacleWaits[targetA].Since==15 && h.passes.Count==0,"unobserved stale target loses clock and cannot inherit old pass eligibility");
  h=new Tests();h.TryPassObstacle(targetA);targetA.transform.position=new Vector3{x=500};h.PruneObstacleWaits();Check(h.obstacleWaits.Count==0,"far departed blocker loses accumulated wait immediately");targetA.transform.position=new Vector3();
  h=new Tests{measuredTurn=true,distance=6161.16f};h.passes.Add(new PassState{Fixed=true});
  Check(h.TryMotionTurnStep(.98f,out var safeStep) && safeStep>0 && safeStep<=.5f && safeStep<.98f,"production step selector shrinks observed slot2 12.202-degree full-step corner without relaxing angle limit");
  Check(Vector3.Angle(h.RouteTangent(6137.16f),h.RouteTangent(6137.16f+safeStep))<=12,"selected measured-profile step satisfies original twelve-degree rotation bound");
  h=new Tests{invalidTangent=true};h.passes.Add(new PassState{Fixed=true});h.blockingEntity=new BasePlayer();Check(!h.TryMotionTurnStep(.98f,out safeStep) && safeStep==0 && h.blockingEntity==null && h.ledger.LastBlockReason.Contains("tangent/turn"),"degenerate tangent never becomes forced traversal or stale-player blame after bounded retries");
  h=new Tests();var sleeper=new BasePlayer{IsConnected=false};for(int tick=0;tick<=16;tick++){h.Now=10+tick*.5;h.TryPassObstacle(sleeper);}Check(h.passes.Any(x=>ReferenceEquals(x.Target,sleeper)),"real repeatedly detected disconnected sleeper can accumulate fresh eight seconds and cannot permanently block patrol");
  h=new Tests();var disconnecting=new BasePlayer();h.ObserveObstacleWait(disconnecting);h.Now=11;disconnecting.IsConnected=false;h.ObserveObstacleWait(disconnecting);Check(h.obstacleWaits[disconnecting].Since==11,"disconnect resets previous online wait exactly once instead of inheriting it");
  h=new Tests();var walker=new BasePlayer();Check(h.TryImmediatePass(walker) && h.passes.Count==1 && h.passes[0].Immediate,"walking player receives exact pass immediately without eight-second wait");h.TryImmediatePass(walker);Check(h.passes.Count==1,"repeated same player probes reuse one pass state");
  h=new Tests();Check(h.TryImmediatePass(new BasePlayer{IsConnected=false}),"offline sleeping player receives same immediate pass");
  h=new Tests();Check(!h.TryImmediatePass(new BasePlayer{mounted=new ModularCar()}) && !h.TryImmediatePass(new BasePlayer{IsNpc=true}),"mounted player and NPC do not enter walking-player exception");
  h=new Tests();Check(h.TryImmediatePass(new BaseNPC2{ShortPrefabName="boar"}) && !h.TryImmediatePass(new BaseNPC2{ShortPrefabName="boar",OwnerID=42}) && !h.TryImmediatePass(new BaseNPC2{ShortPrefabName="eventboss"}),"only unowned exact native animal prefab enters immediate pass");
  h=new Tests();for(int i=0;i<256;i++)h.passes.Add(new PassState{Immediate=true});Check(!h.TryImmediatePass(new BasePlayer()) && h.PassCapacity(false) && h.PassCapacity(true),"bounded immediate crowd capacity never consumes existing vehicle/fixed capacities");
  h=new Tests();walker=new BasePlayer();Physics.Overlaps=new[]{new Collider{Entity=walker}};Check(h.Blocked(new Vector3(),new Vector3{z=1},null,false) && h.passes.Count==0,"read-only/pre-spawn narrow obstacle probe does not mutate pass state");Check(!h.Blocked(new Vector3(),new Vector3{z=1},null,true) && h.passes.Count==1,"real movement narrow probe installs immediate exact player pass and continues same tick");Physics.Overlaps=new Collider[0];
  h=new Tests();var footCollider=new Collider{Entity=new BasePlayer()};Check(h.RejectDetourCollider(footCollider,false,null,new Vector3(),new Vector3{z=1},new Vector3()) && h.passes.Count==0,"read-only wide planner cannot grant pass during future candidate inspection");Check(!h.RejectDetourCollider(footCollider,true,null,new Vector3(),new Vector3{z=1},new Vector3()) && h.passes.Count==1,"real wide sweep installs immediate player pass and does not return blockage");
  h=new Tests();Physics.Overlaps=new[]{new Collider{Entity=new BaseNPC2{ShortPrefabName="boar"}}};Check(!h.Blocked(new Vector3(),new Vector3{z=1},null,true) && h.passes.Count==1,"AI-layer native animal reaches narrow movement immediate-pass rather than being filtered out");Physics.Overlaps=new Collider[0];
  var body=new BoxCollider();var roadContact=new MeshCollider();Physics.Penetrates=false;Check(RoadContactClaimBlock(body,roadContact)==null,"huge road bounds without actual body penetration cannot lock claiming");
  Physics.Penetrates=true;Physics.PenetrationDirection=Vector3.up;Physics.Depth=.1f;Check(RoadContactClaimBlock(body,roadContact)==null,"normal shallow upward road support allows parked claiming");
  Physics.PenetrationDirection=new Vector3{x=1};Check(RoadContactClaimBlock(body,roadContact).Contains("penetration"),"bridge side wall penetration still blocks claiming despite native road name");
  Physics.PenetrationDirection=Vector3.up;Physics.Depth=.8f;Check(RoadContactClaimBlock(body,roadContact)!=null,"deep road mesh penetration remains blocked");
  Check(RoadContactClaimBlock(new Collider(),roadContact).Contains("unsupported"),"unsupported body collider is explicit conservative claim blocker");
  var dormant=new MeshCollider{convex=false};dormant.gameObject.activeInHierarchy=false;Check(RoadContactClaimBlock(dormant,roadContact)==null,"inactive tread effect Plane cannot block claiming even with enabled collider");
  dormant.gameObject.activeInHierarchy=true;Check(RoadContactClaimBlock(dormant,roadContact)!=null,"reactivated unsupported solid mesh remains protected");
  Check(RoadContactClaimBlock(new WheelCollider(),roadContact)==null && RoadContactClaimBlock(new BoxCollider{enabled=false},roadContact)==null,"wheel/disabled colliders cannot turn normal road contact into claim lock");
  h=new Tests();var roadPass=new PassState{Fixed=true,FixedCollider=roadContact};roadPass.Pairs.Add("road");h.passes.Add(roadPass);h.collisionPairs["road"]=new CollisionPair{Own=body,Other=roadContact};Physics.Depth=.1f;Physics.PenetrationCalls=0;
  Check(h.ClaimBlockingReason()==null && Physics.PenetrationCalls==0,"current policy skips retired road contact gate");h.ClaimBlockingReason();Check(Physics.PenetrationCalls==0,"current policy does not invoke retired contact cache");
  Physics.PenetrationDirection=new Vector3{x=1};Check(h.ClaimBlockingReason(true)==null && Physics.PenetrationCalls==0,"current passage policy defers real guard landing safety to deployment preflight");
  h=new Tests();var rail=new Collider();var railPass=new PassState{Fixed=true,FixedCollider=rail};railPass.Pairs.Add("rail");h.passes.Add(railPass);h.collisionPairs["rail"]=new CollisionPair{Own=new BoxCollider(),Other=rail};Physics.Penetrates=false;Check(h.ClaimBlockingReason(true)==null,"non-road fixed mesh AABB without true body contact no longer locks claiming");
  Physics.Penetrates=true;Physics.PenetrationDirection=Vector3.up;Physics.Depth=.1f;Check(h.ClaimBlockingReason(true)==null,"shallow upward fixed support still permits subsequent ground and deployment transaction");
  Physics.PenetrationDirection=new Vector3{x=1};Check(h.ClaimBlockingReason(true)==null,"fixed wall exception does not independently reject current claim");Physics.PenetrationDirection=Vector3.up;Physics.Depth=.8f;Check(h.ClaimBlockingReason(true)==null,"deep fixed exception likewise defers to safe guard deployment");
  h=new Tests();var npcPair=new CollisionPair{Own=new BoxCollider{Entity=new ScientistNPC()},Other=roadContact};var carPair=new CollisionPair{Own=new BoxCollider(),Other=roadContact};var history=new PassState();history.Pairs.Add("npc");history.Pairs.Add("car");npcPair.Users.Add(history);carPair.Users.Add(history);h.collisionPairs["npc"]=npcPair;h.collisionPairs["car"]=carPair;h.RestoreGuardCollisionPairs();Check(!h.collisionPairs.ContainsKey("npc") && !history.Pairs.Contains("npc") && h.collisionPairs.ContainsKey("car"),"successful dismount restores NPC road collision without changing vehicle exceptions");
  var loopRoad=new PathInterpolator{Circular=true};Check(RoadSampleProgress(loopRoad,-.5f)==1499.5f && RoadSampleProgress(loopRoad,3000.5f)==.5f,"native circular road samples wrap negative and multi-lap progress without changing logical distance");
  Check(RoadSegmentFits(loopRoad,5,-1,64) && RoadSegmentFits(loopRoad,1495,1,64),"validated detour corridor may cross either circular seam");
  Check(!RoadSegmentFits(new PathInterpolator(),5,-1,64) && !IsLoopRoad(new PathInterpolator{Circular=true,MinIndex=1}),"open and trimmed paths retain actual endpoint protection");
  bool seamContinuous=true;for(int car=0;car<9;car++){float before=Rules.CarDistance(.2f,-1,car);var a=RoadPoint(loopRoad,before);var b=RoadPoint(loopRoad,before-1);float delta=(float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.z-b.z)*(a.z-b.z));seamContinuous &= delta<1.01f && delta>.99f;}Check(seamContinuous,"all nine car samples move one metre across reverse seam instead of teleporting the train");
  Check(!DetourRules.FixedPassCleared(-10,5,-1,9) && DetourRules.FixedPassCleared(-130,5,-1,9),"fixed-pass clearance keeps unfolded signed progress over road seam");
  var inactiveBody=new MeshCollider();inactiveBody.gameObject.activeInHierarchy=false;Check(RoadContactClaimBlock(inactiveBody,new MeshCollider())==null,"inactive Plane-style collider never blocks claim");
  Physics.Hits=new Hit[0];Physics.Surface=origin=>new[]{new Hit{collider=origin.x<0?new TerrainCollider():new MeshCollider(),point=new Vector3{x=origin.x,y=.25f*origin.x+.05f,z=origin.z},normal=new Vector3{x=-.2425356f,y=.9701425f},distance=2}};
  h=new Tests();Check(h.NativeSupport(new Vector3(),new Vector3{z=1},new Vector3{x=2.2f,z=5.5f}),"continuous terrain/road footprint with .60m outer-corner offset passes measured-normal slope continuity instead of false .5m cliff");
  Physics.Surface=origin=>new[]{new Hit{collider=new TerrainCollider(),point=new Vector3{x=origin.x,y=origin.x>0?.6f:0,z=origin.z},normal=Vector3.up,distance=2}};
  Check(!h.NativeSupport(new Vector3(),new Vector3{z=1},new Vector3{x=2.2f,z=5.5f}) && h.lastDetourFailure.Contains("discontinuity"),"real .6m terrain step still fails despite all samples individually satisfying ground .65m bound");Physics.Surface=null;
  h=new Tests();Check(h.TryImmediatePass(new ScientistNPC{IsNpc=true,ShortPrefabName="scientistnpc_junkpile_pistol"}),"exact unowned roadside junkpile scientist uses no-stop collision pass");
  Check(!h.TryImmediatePass(new ScientistNPC{IsNpc=true,ShortPrefabName="scientistnpc_junkpile_pistol",OwnerID=5}) && !h.TryImmediatePass(new ScientistNPC{IsNpc=true,ShortPrefabName="scientistnpc_heavy"}),"owned or other scientist prefab never enters roadside whitelist");
  Check(!h.TryImmediatePass(new ScientistNPC{IsNpc=true}),"registered event guard never enters roadside whitelist");
  Physics.Surface=origin=>{float z=origin.z;float slope=z<=1.375f?.32f*(1-z/1.375f):0;float y=z<=1.375f?.32f*(z-z*z/2.75f):.22f;return new[]{new Hit{point=new Vector3{x=origin.x,y=y,z=z},normal=new Vector3{y=1,z=-slope},distance=2}};};
  h=new Tests();int refineBudget=64;var from=new Vector3();var to=new Vector3{z=2.75f,y=.22f};var fromNormal=new Vector3{y=1,z=-.32f};
  Check(!RoadSurfaceLink(from,fromNormal,to,Vector3.up) && h.SupportSurfaceLink(from,fromNormal,new Vector3(),to,Vector3.up,new Vector3{z=2.75f},0,ref refineBudget) && refineBudget<64,"adaptive native support refines curved 2.75m link without widening .2m continuity tolerance");
  Physics.Surface=origin=>new[]{new Hit{point=new Vector3{x=origin.x,y=origin.z<1.3f?0:.6f,z=origin.z},normal=Vector3.up,distance=2}};refineBudget=64;
  Check(!h.SupportSurfaceLink(new Vector3(),Vector3.up,new Vector3(),new Vector3{z=2.75f,y=.6f},Vector3.up,new Vector3{z=2.75f},0,ref refineBudget) && refineBudget>=60,"true step stays rejected after bounded midpoint subdivision");Physics.Surface=null;
  var observedCurve=new[]{
   new Hit{point=new Vector3{x=672.9442f,y=39.0923f,z=774.7173f},normal=new Vector3{x=.1092f,y=.9910f,z=.0773f}},
   new Hit{point=new Vector3{x=673.4457f,y=38.9389f,z=775.1655f},normal=new Vector3{x=.2295f,y=.9542f,z=.1918f}},
   new Hit{point=new Vector3{x=673.9473f,y=38.7339f,z=775.6138f},normal=new Vector3{x=.0975f,y=.9840f,z=.1491f}},
   new Hit{point=new Vector3{x=674.4488f,y=38.6163f,z=776.0620f},normal=new Vector3{x=.0975f,y=.9840f,z=.1491f}},
   new Hit{point=new Vector3{x=674.9503f,y=38.5329f,z=776.5102f},normal=new Vector3{x=.0417f,y=.9946f,z=.0947f}}};
  Physics.Surface=origin=>new[]{observedCurve.OrderBy(hit=>Math.Abs(hit.point.x-origin.x)+Math.Abs(hit.point.z-origin.z)).First()};
  h=new Tests();refineBudget=64;var observedA=observedCurve[0];var observedB=observedCurve[4];
  Check(!RoadSurfaceLink(observedA.point,observedA.normal,observedB.point,observedB.normal) && h.SupportSurfaceLink(observedA.point,observedA.normal,observedA.point,observedB.point,observedB.normal,observedB.point,0,ref refineBudget) && refineBudget==63,"actual stopped-road 0.2515m coarse residual resolves using its measured middle surface sample");Physics.Surface=null;
  Console.WriteLine("PASS "+checks+" retained geometry/current policy checks; legacy detour is not the current movement path; physics requires staging.");
 }
}
'''.replace('ROAD_PROFILE_TESTS',profile_tests).replace('RULES',rules).replace('HANDLERS','\n'.join(extract(source,n) for n in ['IsLoopRoad','RoadSampleProgress','RoadPoint','RoadTangent','RoadSegmentFits','RestoreGuardCollisionPairs','RoadContactClaimBlock','ClaimBlockingReason','BalloonParent','Blocked','RejectDetourCollider','ImmediatePassTarget','TryImmediatePass','TryMotionTurnStep','PruneObstacleWaits','ObserveObstacleWait','SupportedPassTarget','TryPassObstacle','ValidateDetourMotion','DetourColliderIgnored','PassCapacity','UpdatePasses','TryBuildTransitGeometry','TryPassFixedObstacle','RejectTransitClaim','DetourStep','DetourGround','DetourGroundSample','SupportSurfaceLink','TryPlanDetour'])+'\n'+extract(source,'DetourSupport').replace('private bool DetourSupport(', 'private bool NativeSupport(')+'\n'+extract(source,'NativeRoadSurface')+'\n'+extract(source,'SupportedRoadSurface')+('\n'+extract(source,'RoadSurfaceLink') if 'private static bool RoadSurfaceLink(' in source else ''))
 with tempfile.TemporaryDirectory(prefix='convoy-detours-') as d:
  p=Path(d);(p/'Program.cs').write_text(code);(p/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
  subprocess.run([args.dotnet,'run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
