#!/usr/bin/env python3
"""Compare production live flight checks with the original algorithm and bounded same-call memo.
Native bounds/rays use deterministic geometry substitutes; never connects to the server.
"""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('grid',ROOT/'tools/test-meteor-site-grid.py');grid=importlib.util.module_from_spec(spec);spec.loader.exec_module(grid)
source=(ROOT/'src/plugins/MeteorShower.cs').read_text()
# Reuse the independent geometry fixture, execute the actual production validators and launch preparation.
code=grid.CODE[:grid.CODE.index(' static void Main(){')]
code=code.replace('public static Vector3 zero=>new();','public float magnitude=>(float)Math.Sqrt(x*x+y*y+z*z);public Vector3 normalized=>magnitude==0?zero:new(x/magnitude,y/magnitude,z/magnitude);public static Vector3 operator -(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z);public static Vector3 zero=>new();',1)
code=code.replace('struct Bounds{','''struct Ray{public Vector3 origin,direction;public Ray(Vector3 a,Vector3 b){origin=a;direction=b;}}
struct Bounds{public static int RayChecks;public void Expand(float n){size=size+new Vector3(n,n,n);}public bool Contains(Vector3 p)=>p.x>=min.x&&p.x<=max.x&&p.y>=min.y&&p.y<=max.y&&p.z>=min.z&&p.z<=max.z;
 static bool Axis(float p,float d,float min,float max,ref float near,ref float far){if(d==0)return p>=min&&p<=max;float a=(min-p)/d,b=(max-p)/d;if(a>b){float t=a;a=b;b=t;}near=Math.Max(near,a);far=Math.Min(far,b);return far>=near;}
 public bool IntersectRay(Ray r,out float distance){RayChecks++;float near=0,far=float.PositiveInfinity;bool hit=Axis(r.origin.x,r.direction.x,min.x,max.x,ref near,ref far)&&Axis(r.origin.y,r.direction.y,min.y,max.y,ref near,ref far)&&Axis(r.origin.z,r.direction.z,min.z,max.z,ref near,ref far);distance=near;return hit;}
''',1)
code=code.replace('class Test{','static class UnityEngine{public static class Random{public static float Range(float a,float b)=>0;}}\nclass Test{',1)
code=code.replace('public float BuildingGap=100;', 'public float BuildingGap=100,FlightHeight=300,FlightTravel=500,LaunchSpacingSeconds=2;',1)
code=code.replace('class Node{public BaseEntity Ore;public float Width;}', 'class Node{public BaseEntity Ore;public float Width;public string Wave;}',1)
code=code.replace(' MEMBERS', ''' class PointPlan{public Vector3 Landing,Start;public float Width=10;public double LaunchUtc;}
 class EventState{public string Phase="Announced",Wave="current";public List<PointPlan> Points=new();}EventState eventState=new();double Now=>1000;bool refreshFault;int saves,retirements;
 void RefreshScene(){if(refreshFault)throw new Exception("query fault");siteEntities=BaseNetworkable.serverEntities.ToArray();}
 string ValidateEventSite(ref Vector3 point,float width,bool ignoreOldNodes,PointPlan selected)=>ValidateSite(ref point,width);
 void PostponeWave(string reason){eventState.Phase="Idle";}
 bool SaveEventState(){saves++;return true;}
 void RemoveNode(Node n){Check(safetyBounds==null,"native retirement callback never sees memo");retirements++;n.Ore.transform.position=new();}
 MEMBERS''',1)
reference=r'''
 bool ReferenceFlight(PointPlan plan){float radius=Rules.Radius(plan.Width);var entities=siteEntities??BaseNetworkable.serverEntities.OfType<BaseEntity>();foreach(var e in entities){if(e==null||e.IsDestroyed||e is BasePlayer)continue;if(!(e is BuildingBlock)&&e.OwnerID==0)continue;var bounds=e.WorldSpaceBounds().ToBounds();bounds.Expand(radius*2f+4f);for(int i=1;i<=24;i++){Vector3 a=FlightPoint(plan,(i-1)/24f),b=FlightPoint(plan,i/24f),d=b-a;if(bounds.Contains(a)||bounds.IntersectRay(new Ray(a,d.normalized),out float distance)&&distance<=d.magnitude)return false;}}return true;}
 static Test Fresh(){BaseNetworkable.serverEntities.Clear();BasePlayer.activePlayerList.Clear();BasePlayer.sleepingPlayerList.Clear();Physics.NoBuild=false;BaseEntity.Reads=Bounds.RayChecks=0;return new();}
 static void Main(){var clock=System.Diagnostics.Stopwatch.StartNew();var t=Fresh();var plan=new PointPlan{Start=new(0,300,-500),Landing=new(),Width=30};
 for(int i=0;i<100000;i++)BaseNetworkable.serverEntities.Add(At<BuildingBlock>(5000+i%1000*5,5000+i/1000*5));
 Check(t.FlightClear(plan)&&BaseEntity.Reads==100000&&Bounds.RayChecks==0,"100000 distant obstacles retain current native bounds reads but execute zero exact ray checks");
 // Compare the original validator over diverse actual segment positions, broad bounds and source classes.
 var random=new Random(4917);for(int i=0;i<1000;i++){t=Fresh();plan=new(){Start=new(random.Next(-1000,1000),random.Next(1,500),random.Next(-1000,1000)),Landing=new(random.Next(-500,500),random.Next(0,50),random.Next(-500,500)),Width=new[]{10,20,30}[i%3]};
 for(int j=0;j<20;j++){BaseEntity e=j%4==0?new BuildingBlock():j%4==1?new BaseVehicle():j%4==2?new ResourceEntity():new BaseEntity();e.OwnerID=j%3==0?123UL:0;e.Size=new(random.Next(1,400),random.Next(1,500),random.Next(1,400));e.transform.position=new(random.Next(-1000,1000),random.Next(0,500),random.Next(-1000,1000));BaseNetworkable.serverEntities.Add(e);}Check(t.FlightClear(plan)==t.ReferenceFlight(plan),"broad phase agrees with original flight blocking");}
 t=Fresh();plan=new(){Start=new(-356.0786438f,399.3720703f,-222.0624390f),Landing=new(4.493763924f,148.5366058f,-45.52512360f),Width=10};var boundary=new BuildingBlock{Size=new(1.6f,1.6f,1.6f)};boundary.transform.position=new(14.49377537f,150,-45);BaseNetworkable.serverEntities.Add(boundary);Bounds.RayChecks=0;bool optimized=t.FlightClear(plan);Check(Bounds.RayChecks>0&&optimized==t.ReferenceFlight(plan),"endpoint-adjacent ULP obstacle reaches exact rays rather than being discarded by broad phase");
 for(int sample=0;sample<=24;sample++){t=Fresh();plan=new(){Start=new(0,300,-500),Landing=new(),Width=10};var p=FlightPoint(plan,sample/24f);var block=At<BuildingBlock>(p.x,p.z);block.transform.position=p;BaseNetworkable.serverEntities.Add(block);Check(!t.FlightClear(plan)&&!t.ReferenceFlight(plan),"every sampled segment endpoint retains collision protection");}
 t=Fresh();for(int i=0;i<50000;i++)BaseNetworkable.serverEntities.Add(At<BuildingBlock>(5000+i%1000*5,5000+i/1000*5));t.eventState.Points.Add(new(){Landing=new(-500,0,-500)});t.eventState.Points.Add(new(){Landing=new(500,0,500)});t.nodes[1]=new(){Ore=At<BaseEntity>(1000,1000),Width=10,Wave="previous"};t.StartLaunches();Check(t.eventState.Phase=="Falling"&&BaseEntity.Reads==50000&&t.launchSafetyBoundsReads==50000&&t.safetyBounds==null&&t.retirements==1,"two sites plus two flight checks read each of 50000 native bounds once, then discard memo before retirement");
 // A later actual launch/landing is unfiltered, never authorized by the preparation memo.
 var moved=BaseNetworkable.serverEntities[0];moved.transform.position=new(0,0,0);t.siteEntities=null;Check(!t.FlightClear(new(){Start=new(0,300,-500),Landing=new(),Width=10}),"moved building after preparation still blocks current flight");var site=new Vector3();Check(t.ValidateSite(ref site,10)!=null,"moved building after preparation still blocks landing");
 t=Fresh();t.safetyBounds=new();for(int i=0;i<MaximumSafetyBounds+10;i++){var e=At<BuildingBlock>(5000+i,5000);t.CurrentSiteBounds(e);}Check(t.safetyBounds.Count==MaximumSafetyBounds,"memo capacity is hard bounded and overflow falls back to live reads");var overflow=At<BuildingBlock>(80000,80000);t.CurrentSiteBounds(overflow);overflow.transform.position=new();Check(t.CurrentSiteBounds(overflow).center.x==0,"uncached overflow never retains a stale bound");t.safetyBounds=null;
 t=Fresh();t.eventState.Points.Add(new(){Landing=new()});Physics.NoBuild=true;t.StartLaunches();Check(t.eventState.Phase=="Idle"&&t.safetyBounds==null&&t.retirements==0,"denied preparation releases memo without retiring previous ore");
 t=Fresh();t.refreshFault=true;bool threw=false;try{t.StartLaunches();}catch{threw=true;}Check(threw&&t.safetyBounds==null,"native query exception releases scope");
 Console.WriteLine("PASS: "+checks+" production flight/reference/same-call-memo checks; "+clock.Elapsed.TotalMilliseconds.ToString("F1")+" ms total on .NET 8 substitutes (not live frame timing).");}
}
'''
names=('public static class Rules','private sealed class SiteGrid','private IEnumerable<BaseEntity> SiteCandidates(','private string ValidateSite(','private static bool OverlapsNoBuild(','private void StartLaunches(','private bool FlightClear(')
members='\n'.join(grid.helper.member(source,n)for n in names)+'\n'+re.search(r'private static float Gap\([^;]+;',source).group()+'\n'+re.search(r'private static Vector3 FlightPoint\([^;]+;',source).group()+'\n'+source.split('// BEGIN METEOR LIVE SAFETY')[1].split('\n',1)[1].split('// END METEOR LIVE SAFETY')[0]
code=(code+reference).replace(' MEMBERS',members)
p=argparse.ArgumentParser(description=__doc__);p.add_argument('--dotnet',default='dotnet');args=p.parse_args()
with tempfile.TemporaryDirectory(prefix='meteor-flight-tests-')as d:
 w=Path(d);(w/'Program.cs').write_text(code);(w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(w/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet'],check=True)
