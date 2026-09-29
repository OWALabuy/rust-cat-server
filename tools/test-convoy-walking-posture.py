#!/usr/bin/env python3
"""Execute production upright guard repair, including measured 52/61.6 degree LOS fixtures."""
from pathlib import Path
import re,subprocess,tempfile
root=Path(__file__).resolve().parents[1];s=(root/'src/plugins/ConvoyEvent.cs').read_text()
a=s.index('        private bool NormalizeWalkingGuard(');b=s.index('        private bool PolicyGuard(',a);methods=s[a:b]
code=r'''
using System;using System.Collections.Generic;
struct Vector3{public float x,y,z;public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}}
struct Quaternion{public Vector3 Angles;public static Quaternion Euler(float x,float y,float z)=>new Quaternion{Angles=new Vector3(x,y,z)};}
class Transform{public Quaternion rotation;public Vector3 eulerAngles=>rotation.Angles;}
static class Mathf{public static float DeltaAngle(float a,float b){float d=(b-a)%360;return d>180?d-360:d;}}
class ID{public ulong Value=5;}class Net{public ID ID=new ID();}
class HumanNPC{public Net net=new Net();public Transform transform=new Transform();public bool IsDestroyed,Dead,isMounted;public object Parent;public object EyesAim=new object();public int Sends;public float Health=71;public object Equipment=new object();public bool IsDead()=>Dead;public object GetParentEntity()=>Parent;public void SendNetworkUpdate(){Sends++;}}
enum Phase{Patrol,Battle,Returning,Looting}
class Run{public string Id="run";public Phase Phase=Phase.Battle;public List<ulong>Npcs=new List<ulong>{5};public HashSet<ulong>Defeated=new HashSet<ulong>();}
class Record{public string Kind="npc",Event="run";}
class Test{static Test instance;Run Current=new Run();Dictionary<HumanNPC,Record> records=new Dictionary<HumanNPC,Record>();Record FindExact(HumanNPC n)=>records.TryGetValue(n,out var r)?r:null;
'''+methods+r'''
 static int tests;static void Check(bool b,string m){if(!b)throw new Exception(m);tests++;Console.WriteLine("PASS "+m);}
 static HumanNPC Npc(float roll=308){var n=new HumanNPC();n.transform.rotation=Quaternion.Euler(0,99.9f,roll);return n;}
 static bool StandingEyeInsideBounds(HumanNPC n){double r=n.transform.eulerAngles.z*Math.PI/180;double x=1.5*Math.Sin(r),y=1.5*Math.Cos(r);return Math.Abs(x)<=.5&&Math.Abs(y-.9)<=.9;}
 static void Main(){var h=new Test();instance=h;
 foreach(float roll in new[]{308f,298.4f}){var n=Npc(roll);h.records[n]=new Record();var eyes=n.EyesAim;var gear=n.Equipment;
 Check(!StandingEyeInsideBounds(n),"measured inherited roll "+roll+" places world-up standing eye outside own upright-sized OBB");
 Check(h.NormalizeWalkingGuard(n)&&n.transform.eulerAngles.x==0&&n.transform.eulerAngles.z==0&&n.transform.eulerAngles.y==99.9f,"native body root repair clears pitch/roll and preserves yaw");
 Check(StandingEyeInsideBounds(n),"same standing eye fits own body after repair without enlarging bounds or weakening LOS");
 Check(ReferenceEquals(eyes,n.EyesAim)&&ReferenceEquals(gear,n.Equipment)&&n.Health==71,"repair retains native gun aim, equipment and wounds");
 Check(!h.NormalizeWalkingGuard(n)&&n.Sends==1,"already upright body does not produce repeated network updates");}
 var foreign=Npc();Check(!h.NormalizeWalkingGuard(foreign),"unregistered foreign scientist unchanged");h.records[foreign]=new Record{Event="other"};Check(!h.NormalizeWalkingGuard(foreign),"other activity record excluded");
 var mounted=Npc();h.records[mounted]=new Record();mounted.isMounted=true;Check(!h.NormalizeWalkingGuard(mounted),"native seat passenger not rotated");mounted.isMounted=false;mounted.Parent=new object();Check(!h.NormalizeWalkingGuard(mounted),"parented car or deck guard not rotated");mounted.Parent=null;
 h.Current.Phase=Phase.Patrol;Check(!h.NormalizeWalkingGuard(mounted),"patrol carrying posture remains owned by carrier");h.Current.Phase=Phase.Returning;Check(h.NormalizeWalkingGuard(mounted),"dismounted returning guard repaired");
 var defeated=Npc();h.records[defeated]=new Record();h.Current.Defeated.Add(5);Check(!h.NormalizeWalkingGuard(defeated),"defeated roster entry not changed");h.Current.Defeated.Clear();defeated.Dead=true;Check(!h.NormalizeWalkingGuard(defeated),"dead guard not changed");defeated.Dead=false;h.Current.Npcs.Clear();Check(!h.NormalizeWalkingGuard(defeated),"missing roster identity rejected");h.Current.Npcs.Add(5);h.Current.Phase=Phase.Battle;
 var aimed=Npc();h.records[aimed]=new Record();aimed.transform.rotation=Quaternion.Euler(25,47,61);var nativeAim=aimed.EyesAim;WalkingAimPostfix(aimed);Check(aimed.transform.eulerAngles.x==0&&aimed.transform.eulerAngles.y==47&&aimed.transform.eulerAngles.z==0&&ReferenceEquals(nativeAim,aimed.EyesAim),"after native SetAimDirection writes full aim rotation only walking root is normalized");
 Console.WriteLine(tests+" production posture checks passed");}}
'''
with tempfile.TemporaryDirectory(prefix='convoy-posture-') as d:
 p=Path(d);(p/'Program.cs').write_text(code);(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
 subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
