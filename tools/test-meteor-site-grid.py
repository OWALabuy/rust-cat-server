#!/usr/bin/env python3
"""Compare production meteor site validation with/without provisional spatial filtering."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.Linq;using System.Collections.Generic;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public static Vector3 zero=>new();public static Vector3 up=>new(0,1,0);public static Vector3 operator +(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator *(Vector3 a,float n)=>new(a.x*n,a.y*n,a.z*n);}
struct Vector2{float x,y;public Vector2(float a,float b){x=a;y=b;}public float magnitude=>(float)Math.Sqrt(x*x+y*y);}
struct Bounds{public Vector3 center,size;public Bounds(Vector3 c,Vector3 s){center=c;size=s;}public Vector3 min=>new(center.x-size.x/2,center.y-size.y/2,center.z-size.z/2);public Vector3 max=>new(center.x+size.x/2,center.y+size.y/2,center.z+size.z/2);}
class Transform{public Vector3 position;}
class WorldBounds{public Bounds Value;public Bounds ToBounds()=>Value;}
class BaseNetworkable{public static List<BaseEntity> serverEntities=new();}
class BaseEntity:BaseNetworkable{public static int Reads;public bool IsDestroyed;public ulong OwnerID;public Transform transform=new();public Vector3 Size=new(4,4,4);public BaseEntity Parent;public BaseEntity GetParentEntity()=>Parent;public WorldBounds WorldSpaceBounds(){Reads++;return new(){Value=new Bounds(transform.position,Size)};}}
class BuildingBlock:BaseEntity{}class ResourceEntity:BaseEntity{}class BaseVehicle:BaseEntity{}class BasePlayer:BaseEntity{public static List<BasePlayer> activePlayerList=new(),sleepingPlayerList=new();}
static class TerrainMeta{public static Vector3 Position=new(-2000,0,-2000),Max=new(2000,0,2000);public static object Path=new();public static Map HeightMap=new(),WaterMap=new(){Value=-10},TopologyMap=new();public class Map{public float Value;public float GetHeight(Vector3 p)=>Value;public int GetTopology(Vector3 p)=>0;}}
static class WaterSystem{public const float OceanLevel=-10;}static class TerrainTopology{public const int RIVER=1,RIVERSIDE=2,OCEAN=4,OFFSHORE=8;}
enum QueryTriggerInteraction{Collide}static class Rust{public static class Layers{public static class Mask{public const int Prevent_Building=1;}}}
static class Physics{public static bool NoBuild;public static bool CheckCapsule(Vector3 a,Vector3 b,float r,int m,QueryTriggerInteraction q)=>NoBuild;}
class Test{
 class Settings{public bool AllowRivers,AvoidNaturalResources=true;public float BuildingGap=100;}Settings settings=new();BaseEntity[] siteEntities;bool selectingPlannedSite;SiteGrid planningGrid;
 readonly HashSet<BaseEntity> ignoredSiteOre=new();class Node{public BaseEntity Ore;public float Width;}readonly Dictionary<int,Node> nodes=new();static int checks;
 MEMBERS
 static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 void Build(params BaseEntity[] source){siteEntities=source;planningGrid=new SiteGrid(source);while(!planningGrid.Complete)planningGrid.BuildOne();}
 string Validate(Vector3 p,bool indexed,bool natural=true){selectingPlannedSite=indexed;return ValidateSite(ref p,10,natural);}
 static T At<T>(float x,float z)where T:BaseEntity,new()=>new(){transform=new Transform{position=new(x,0,z)}};
 static void Main(){var p=new Test();var entities=new List<BaseEntity>();for(int i=0;i<100000;i++)entities.Add(At<BuildingBlock>(5000+i%1000*5,5000+i/1000*5));var near=At<BuildingBlock>(100,100);entities.Add(near);p.Build(entities.ToArray());
 BaseEntity.Reads=0;Check(p.Validate(new(0,0,0),true)==null&&BaseEntity.Reads<=1,"100000 distant blocks are excluded from candidate bounds reads");BaseEntity.Reads=0;Check(p.Validate(new(0,0,0),false)==null&&BaseEntity.Reads==100001,"unfiltered reference retains whole scene semantics");
 Check(p.Validate(new(100,0,100),true)==p.Validate(new(100,0,100),false),"near building clearance matches");var random=new Random(17);for(int i=0;i<100;i++){var point=new Vector3(random.Next(-500,500),0,random.Next(-500,500));Check(p.Validate(point,true)==p.Validate(point,false),"indexed rejection agrees with full validation");}
 var wide=At<BuildingBlock>(300,0);wide.Size=new(400,4,20);p.Build(wide);Check(p.Validate(new(50,0,0),true)?.Contains("100 m")==true,"bounds overlap is indexed across cells even when entity origin is distant");Check(p.planningGrid.Query(new(300,0,0),500).Count()==1,"multi-cell entities deduplicate once");
 wide.Size=new(10000,4,10000);p.Build(wide);Check(p.Validate(new(0,0,0),true)!=null,"oversized entity uses safe live fallback");
 var vehicle=At<BaseVehicle>(1000,1000);p.Build(vehicle);vehicle.transform.position=new(0,0,0);Check(p.Validate(new(),true)?.Contains("Vehicle")==true,"moving unowned vehicle retains live footprint protection");
 var owned=At<BaseEntity>(1000,1000);owned.OwnerID=123;p.Build(owned);owned.transform.position=new();Check(p.Validate(new(),true)?.Contains("100 m")==true,"moving owned deployable retains live bounds");
 near=At<BuildingBlock>(1000,1000);near.Parent=vehicle;p.Build(near);near.transform.position=new();Check(p.Validate(new(),true)!=null,"parented building is never frozen into static grid");
 var ore=At<ResourceEntity>(0,0);p.Build(ore);Check(p.Validate(new(),true,false)==null&&p.Validate(new(),true,true)?.Contains("resource") == true,"natural-resource policy is unchanged");ore.OwnerID=123;Check(p.Validate(new(),true,false)?.Contains("100 m")==true,"owned resources remain protected when natural avoidance is disabled");
 ore.IsDestroyed=true;Check(p.Validate(new(),true)==null,"destroyed indexed entity no longer blocks");p.Build();BasePlayer.sleepingPlayerList.Add(At<BasePlayer>(0,0));Check(p.Validate(new(),true)?.Contains("sleeper")==true,"sleeping player remains a live check");BasePlayer.sleepingPlayerList.Clear();Physics.NoBuild=true;Check(p.Validate(new(),true)?.Contains("no-build")==true,"native no-build collider remains mandatory");Physics.NoBuild=false;
 near=At<BuildingBlock>(1000,1000);p.Build(near);near.transform.position=new();Check(p.Validate(new(),true)==null&&p.Validate(new(),false)!=null,"provisional stale placement cannot bypass unfiltered final validation");BaseNetworkable.serverEntities.Add(near);p.siteEntities=null;Check(p.Validate(new(),false)!=null,"final launch sees entities created after original scene snapshot");
 Check(p.planningGrid.Query(new(),float.MaxValue).Count()==1,"unusually large configured clearance cannot cause unbounded grid-cell enumeration");
 Console.WriteLine("PASS: "+checks+" production meteor geometry/grid equivalence and 100000-entity bounds-count checks");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/MeteorShower.cs').read_text();names=('public static class Rules','private sealed class SiteGrid','private IEnumerable<BaseEntity> SiteCandidates(','private string ValidateSite(','private static bool OverlapsNoBuild(');pieces='\n'.join(helper.member(source,n)for n in names);pieces+='\n'+source.split('// BEGIN METEOR LIVE SAFETY')[1].split('\n',1)[1].split('// END METEOR LIVE SAFETY')[0];pieces+='\n'+re.search(r'private static float Gap\([^;]+;',source).group()
    with tempfile.TemporaryDirectory(prefix='meteor-site-tests-')as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',pieces));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
