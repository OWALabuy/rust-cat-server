#!/usr/bin/env python3
"""Execute production planner with terrain doubles; does not simulate Unity physics."""
import argparse, runpy, subprocess, tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
member=runpy.run_path(str(ROOT/'tools/test-tank-challenge-state.py'))['member']
STUBS=r'''
using System;using System.Linq;using System.Collections.Generic;
struct Vector3 {
 public float x,y,z;public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}
 public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt((a-b).sqrMagnitude);
 public float sqrMagnitude=>x*x+y*y+z*z;
 public Vector3 normalized=>sqrMagnitude>0?this/(float)Math.Sqrt(sqrMagnitude):this;
 public static float Angle(Vector3 a,Vector3 b)=>(float)(Math.Acos(Math.Clamp(Dot(a.normalized,b.normalized),-1,1))*180/Math.PI);public static float Dot(Vector3 a,Vector3 b)=>a.x*b.x+a.y*b.y+a.z*b.z;public static Vector3 forward=>new(0,0,1);public static Vector3 up=>new(0,1,0);
 public static Vector3 operator +(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);
 public static Vector3 operator -(Vector3 a)=>new(-a.x,-a.y,-a.z);
 public static Vector3 operator -(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z);
 public static Vector3 operator *(Vector3 a,float b)=>new(a.x*b,a.y*b,a.z*b);
 public static Vector3 operator /(Vector3 a,float b)=>a*(1/b);
 public static Vector3 Lerp(Vector3 a,Vector3 b,float t)=>a+(b-a)*t;
}
struct Quaternion {
 float angle;public static float Angle(Quaternion a,Quaternion b)=>Math.Abs(a.angle-b.angle)*180/(float)Math.PI;public static Quaternion Euler(float x,float y,float z)=>AngleAxis(y,Vector3.up);public static Quaternion AngleAxis(float a,Vector3 axis)=>new(){angle=a*(float)Math.PI/180};
 public static Vector3 operator *(Quaternion q,Vector3 v)=>new(v.x*(float)Math.Cos(q.angle)+v.z*(float)Math.Sin(q.angle),v.y,-v.x*(float)Math.Sin(q.angle)+v.z*(float)Math.Cos(q.angle));
}
static class Mathf {public const float PI=(float)Math.PI;public static float Cos(float v)=>(float)Math.Cos(v);public static float Sin(float v)=>(float)Math.Sin(v);public static float Abs(float a)=>Math.Abs(a);public static int CeilToInt(float a)=>(int)Math.Ceiling(a);public static float Lerp(float a,float b,float t)=>a+(b-a)*t;public static int RoundToInt(float a)=>(int)Math.Round(a);public static int Clamp(int a,int b,int c)=>Math.Clamp(a,b,c);}
namespace UnityEngine {static class Random{public static int Range(int a,int b)=>a;public static float Range(float a,float b)=>(a+b)/2;}}
static class TerrainMeta{public static HeightData HeightMap=new();public class HeightData{public Vector3 GetNormal(Vector3 p)=>Vector3.up;}}
class Transform {public Quaternion rotation;public Vector3 eulerAngles;public bool IsChildOf(Transform t)=>ReferenceEquals(this,t);public Vector3 forward=Vector3.forward;public Vector3 position=new(3,0,3);}
class BradleyAPC {public Transform transform=new();}
enum QueryTriggerInteraction{Ignore}
class Collider {public Transform transform=new();public Vector3 Away;public object ToBaseEntity()=>null;public Vector3 ClosestPoint(Vector3 p)=>p-Away;}
static class Physics {public static Collider[] Hits=Array.Empty<Collider>();public static int OverlapBoxNonAlloc(Vector3 a,Vector3 b,Collider[] result,Quaternion q,int mask,QueryTriggerInteraction mode){Array.Copy(Hits,result,Hits.Length);return Hits.Length;}}
class Program {
 Collider[] overlaps=new Collider[64];int navigationObstacleMask;
 const int Width=23;const float Step=8,Radius=100,Clearance=5;
 class Battle {public BradleyAPC Tank=new();public Vector3 Center=new(0,0,0),PreferredHeading;public List<Vector3> Patrol=new(){new(3,0,3),new(3,0,23),new(3,0,3)};}
 string groundFailure;int geometryBudget=3000,calls;bool allowDeparture;Func<Vector3,bool> open=_=>true;Func<Vector3,float> elevation=_=>0;
 static float FlatDistance(Vector3 a,Vector3 b)=>(float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.z-b.z)*(a.z-b.z));
 bool Ground(Vector3 p,Vector3 center,BradleyAPC tank,out Vector3 result,bool recovery=false,HashSet<Collider> leaving=null){calls++;geometryBudget-=6;result=p;result.y=elevation(p);return geometryBudget>=0&&FlatDistance(p,center)<92&&(open(p)||(allowDeparture&&recovery&&FlatDistance(p,new Vector3(3,0,3))<5));}
 static int cases;
 static void Check(bool ok,string why){cases++;if(!ok)throw new Exception(why);}
'''
HARNESS=r'''
 static void Main(){
  var tank=new BradleyAPC();var center=new Vector3(0,0,0);var start=new Vector3(3,0,3);
  var p=new Program();var path=p.Plan(center,start,tank);
  Check(path!=null&&path.Count==2&&path[1].z>start.z,"direct heading route");
  Check(p.calls<100,"direct route avoids broad grid search");
  p=new Program{open=v=>FlatDistance(v,new Vector3(0,0,0))>2};
  path=p.Plan(center,start,tank);Check(path!=null,"blocked nearest rounded node must not strand valid off-grid vehicle");
  p=new Program{open=v=>v.z<=10};path=p.Plan(center,start,tank);
  Check(path!=null&&path.Last().z<=10,"choose alternative corridor when forward terrain blocked");
  p=new Program{open=v=>Math.Abs(v.x-3)<2&&v.z<=4};path=p.Plan(center,start,tank);
  Check(path!=null&&path.Last().z<start.z,"backward route available without forward exit");
  p=new Program{open=v=>false};Check(p.Plan(center,start,tank)==null,"sealed terrain rejected");
  p=new Program();path=p.Plan(center,new Vector3(0,0,85),tank);
  Check(path!=null&&FlatDistance(path.Last(),center)<92,"turn inward at event edge");
  p=new Program{allowDeparture=true,open=v=>FlatDistance(v,start)>=5};
  Check(!p.Segment(start,new Vector3(3,0,23),center,tank),"strict maneuver margin rejects occupied edge");
  Check(p.Segment(start,new Vector3(3,0,23),center,tank,true),"hull corridor can depart conservative turning edge");
  p=new Program{open=v=>v.z<12};
  Check(!p.Segment(start,new Vector3(3,0,23),center,tank,true),"departure margin must not bypass future obstacle");
  p=new Program();var battle=new Battle();
  Check(p.RecoveryClear(battle,new Vector3(3,0,-3)),"short checked return track");
  Check(!p.RecoveryClear(battle,new Vector3(3,0,-20)),"recovery length bounded");
  p=new Program{open=v=>false};Check(!p.RecoveryClear(battle,new Vector3(3,0,-3)),"new blocker denies recovery");
  Physics.Hits=new[]{new Collider{Away=new Vector3(0,0,1)}};
  p=new Program();Check(!p.RecoveryClear(battle,new Vector3(3,0,-3)),"initial overlap cannot be traversed toward obstacle");
  p=new Program();Check(p.RecoveryClear(battle,new Vector3(3,0,9)),"initial inflated overlap permits moving away");
  Physics.Hits=new[]{new Collider{Away=new Vector3(0,0,0)}};
  p=new Program();Check(!p.RecoveryClear(battle,new Vector3(3,0,9)),"embedded collider is not waived");
  Physics.Hits=Array.Empty<Collider>();
  p=new Program();path=p.Plan(center,start,tank,new Vector3(0,0,-1));
  Check(path!=null&&path.Last().z<start.z,"recovered route continues away from failed direction");
  p=new Program();Check(p.SpawnClear(start,center),"spawn has settling clearance");
  p=new Program{open=v=>v.x<4};Check(!p.SpawnClear(start,center),"spawn near validity edge rejected before wheels settle");
  p=new Program();Check(p.PatrolClear(new(){start,new(3,0,23)},center),"complete patrol corridor accepted");
  p=new Program{open=v=>v.x<4};Check(!p.PatrolClear(new(){start,new(3,0,23)},center),"corridor without pivot clearance rejected");
  p=new Program();battle=new Battle();path=p.ResumePatrol(battle);
  Check(path!=null&&path.Skip(1).All(v=>battle.Patrol.Any(w=>FlatDistance(v,w)<0.01f)),"patrol never invents unchecked remote destination");
  Check(FlatDistance(path[1],path.Last())<0.01f,"patrol includes checked return leg");
  p=new Program{open=v=>v.z<10};Check(p.ResumePatrol(battle)==null,"new static blocker prevents unsafe patrol resume");
  p=new Program{elevation=v=>2f*(float)Math.Sin(v.z*Math.PI/20)};
  Check(p.Segment(new(0,0,0),new(0,0,20),center,null),"smooth hill may rise above endpoint chord");
  p=new Program{elevation=v=>v.z>8?3:0};
  Check(!p.Segment(new(0,0,0),new(0,3,20),center,null),"abrupt three metre ledge rejected");
  foreach(float degrees in new[]{8f,16f,22f,25f}){
   float angle=degrees*Mathf.PI/180;var normal=new Vector3(-Mathf.Sin(angle),Mathf.Cos(angle),0);
   Check(SupportValid(new(0,0,0),normal,new(5,5*(float)Math.Tan(angle),0),normal,false),"uniform slope support accepted");
   Check(!SupportValid(new(0,0,0),normal,new(5,5*(float)Math.Tan(angle)+2,0),normal,false),"ledge on slope rejected");
  }
  Check(!SupportValid(new(0,0,0),Vector3.up,new(0,0,0),new(0.7f,0.7f,0),false),"steep support rejected");
  Console.WriteLine($"PASS: {cases} production planner regressions (terrain doubles, no physics).");
 }
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
 source=(ROOT/'src/plugins/TankChallenge.cs').read_text()
 code=STUBS+source.split('// BEGIN TANK GEOMETRY ALGORITHMS')[1].split('// END TANK GEOMETRY ALGORITHMS')[0]+member(source,'Routes')+'\n'+member(source,'Plan')+'\n'+member(source,'SupportValid')+'\n'+member(source,'Segment')+'\n'+member(source,'RecoveryClear')+'\n'+member(source,'SpawnClear')+'\n'+member(source,'PatrolClear')+'\n'+member(source,'ResumePatrol')+HARNESS
 with tempfile.TemporaryDirectory(prefix='tank-motion-') as d:
  p=Path(d);(p/'Program.cs').write_text(code)
  (p/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
  (p/'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>')
  subprocess.run([args.dotnet,'run','--project',str(p/'Tests.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
