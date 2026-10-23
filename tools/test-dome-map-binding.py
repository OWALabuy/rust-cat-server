#!/usr/bin/env python3
"""Execute production Dome binding across translated/rotated scenes; no live server."""
import argparse
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
p=argparse.ArgumentParser(description=__doc__);p.add_argument('--dotnet',default='dotnet');args=p.parse_args()
s=(ROOT/'src/plugins/DomeEvent.cs').read_text()
rules=s.split('// BEGIN DOME PURE RULES',1)[1].split('\n',1)[1].split('// END DOME PURE RULES',1)[0]
binding=s.split('// BEGIN DOME MAP BINDING',1)[1].split('\n',1)[1].split('// END DOME MAP BINDING',1)[0]
code=r'''
using System;using System.Linq;using System.Collections.Generic;using System.Numerics;
struct Vector3 {
 public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}
 public float magnitude=>(float)Math.Sqrt(x*x+y*y+z*z);
 public static Vector3 operator +(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);
 public static Vector3 operator -(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z);
 public static float Distance(Vector3 a,Vector3 b)=>(a-b).magnitude;
 public static Vector3 Rotate(Vector3 p,float yaw){var v=System.Numerics.Vector3.Transform(new(p.x,p.y,p.z),Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY,yaw));return new(v.X,v.Y,v.Z);}
}
class Transform {public Vector3 position;public float yaw;public Vector3 TransformPoint(Vector3 p)=>position+Vector3.Rotate(p,yaw);}
class MonumentInfo{public string name;public Transform transform=new();}
class Point{public Vector3 Vector;public Point(float x=0,float y=0,float z=0){Vector=new(x,y,z);}}
class Layout{public bool Verified=true;public string MonumentName="assets/bundled/prefabs/autospawn/monument/small/sphere_tank.prefab";public float Radius=150;public Point CenterOffset=new(),InsideBox=new(0,10,0),TopBox=new(0,30,0),Helicopter=new(0,65,20);public List<Point> GroundNormal=new(),GroundHeavy=new(),TopNormal=new(){new(10,30,0),new(0,30,10)},TopHeavy=new(){new(-10,30,0),new(0,30,-10)};}
class Settings{public Layout Layout=new();public bool AllowUnverifiedTesting;}
class Test{
 RULES
 Settings settings=new();MonumentInfo monument;Vector3 center;string layoutBindingStatus,boundSave,save="old-save";double nextLayoutBind,Now=100;int scans;List<MonumentInfo> scene=new();
 IEnumerable<MonumentInfo> Monuments(){scans++;return scene;}
 bool DomeWorldMatches()=>true;
 string CurrentSaveIdentity()=>save;
 Vector3 Pos(Point p)=>monument.transform.TransformPoint(p.Vector);
 static bool Finite(Vector3 p)=>float.IsFinite(p.x)&&float.IsFinite(p.y)&&float.IsFinite(p.z);
 BINDING
 static int checks;static void Check(bool b,string why){checks++;if(!b)throw new Exception(why);}
 static Test Fresh(float x=0,float yaw=0){var t=new Test();t.scene.Add(new(){name=t.settings.Layout.MonumentName,transform=new(){position=new(x,15,-x),yaw=yaw}});return t;}
 static void Main(){var t=Fresh(100);Check(t.ResolveLayout(),"legacy seed/origin metadata cannot block the current scene");var first=t.Pos(t.settings.Layout.Helicopter);for(int i=0;i<1000;i++)Check(t.ResolveLayout(),"cached layout remains available");Check(t.scans==1,"idle polling never rescans monuments after successful binding");
 t.scene.Clear();var current=new MonumentInfo{name=t.settings.Layout.MonumentName,transform=new(){position=new(-900,25,750),yaw=1.57f}};t.scene.Add(current);t.save="same-seed-new-save";t.Now+=10;Check(t.ResolveLayout()&&ReferenceEquals(t.monument,current),"new save replaces the scene anchor even with same seed");Check(Vector3.Distance(t.Pos(t.settings.Layout.Helicopter),current.transform.TransformPoint(t.settings.Layout.Helicopter.Vector))<0.001f&&Vector3.Distance(first,t.Pos(t.settings.Layout.Helicopter))>1000,"new origin and rotation apply to flight point");Check(t.settings.Layout.Verified,"binding retains existing template verification");
 t=Fresh();t.scene.Add(t.scene[0]);Check(!t.ResolveLayout(),"duplicate Dome never chooses an old-origin nearest match");t.scene.RemoveAt(1);Check(!t.ResolveLayout()&&t.scans==1,"failed binding retries are throttled");t.Now+=5;Check(t.ResolveLayout(),"late native monument can bind on retry");
 t=Fresh();t.scene.Clear();Check(!t.ResolveLayout()&&t.monument==null,"absent monument cannot leave old anchor");
 t=Fresh();t.settings.Layout.Helicopter=new(float.NaN,0,0);Check(!t.ResolveLayout()&&t.monument==null,"nonfinite geometry rejected");
 t=Fresh();t.settings.Layout.TopNormal.Add(new());Check(!t.ResolveLayout(),"scientist count unchanged");
 t=Fresh();t.settings.Layout.Verified=false;Check(!t.ResolveLayout(),"manual verification not silently granted");t.settings.AllowUnverifiedTesting=true;Check(t.ResolveLayout()&&!t.settings.Layout.Verified,"existing explicit testing mode preserved");
 t=Fresh();t.settings.Layout.MonumentName="other.prefab";Check(!t.ResolveLayout(),"unknown prefab cannot inherit verified geometry");Console.WriteLine("PASS: "+checks+" production Dome scene-binding checks; native transforms are substitutes.");}
}
'''.replace(' RULES',rules).replace(' BINDING',binding)
with tempfile.TemporaryDirectory(prefix='dome-binding-') as d:
 w=Path(d);(w/'Program.cs').write_text(code);(w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(w/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet'],check=True)
