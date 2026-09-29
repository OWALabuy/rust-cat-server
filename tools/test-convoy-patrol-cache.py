#!/usr/bin/env python3
"""Exercise production patrol cache control, without claiming Unity performance."""
from pathlib import Path
import re,subprocess,tempfile
s=(Path(__file__).resolve().parents[1]/'src/plugins/ConvoyEvent.cs').read_text()
def method(n):
 m=re.search(r'        private (?:static )?[\w<>\[\], ]+ '+n+r'\(',s);i=s.index('{',m.start())+1;d=1
 while d:d+=(s[i]=='{')-(s[i]=='}');i+=1
 return s[m.start():i]
code=r'''
using System;using System.Linq;using System.Collections.Generic;
class Body{public bool isKinematic=true;public int position,rotation;}
class Rigidbody:Body{}
class Entity{public bool IsDestroyed;public Rigidbody Body=new();public T GetComponent<T>()where T:class=>Body as T;}
class Record{public ulong CargoParent=1;}
class Run{public string Id="a";public List<ulong> Cars=new(){1};public HashSet<ulong> DefeatedBosses=new();}
class Road{public float Length=100;}
class Test{
 class CarrierMotion{public Entity Entity;public Rigidbody Body;public int Slot,Position,Rotation;}
 class CargoMotion{public Entity Box;public CarrierMotion Carrier;}
 Run Current=new();Road road=new();Entity car=new();bool boarded=true,driveArmed;string driveEvent,contactEvent;
 double Now,nextContactRefresh,blockedSince,waitingPassSince;long contactRefreshes,motionPlanBuilds;object waitingPassTarget,localDetour;List<int> obstacleWaits=new();
 CarrierMotion[] driveCars=Array.Empty<CarrierMotion>();CargoMotion[] driveCargo=Array.Empty<CargoMotion>();
 bool EnsurePatrolBoarding()=>boarded;void RefreshOwnedContacts(){contactEvent=Current.Id;}Entity Entity(ulong id)=>car;
 Record FindExact(Entity e)=>new();List<CargoMotion> PlanCargoMotion(Dictionary<ulong,CarrierMotion> c)=>new(){new(){Box=new()}};
 METHODS
 static void Check(bool b,string s){if(!b)throw new Exception(s);Console.WriteLine("PASS "+s);}
 static void Main(){var t=new Test();t.Move(0);var cars=t.driveCars;var cargo=t.driveCargo;
 for(int i=1;i<20;i++){t.Now=i*.25;t.Move(.25f);}
 Check(t.contactRefreshes==1&&t.motionPlanBuilds==1,"twenty control ticks reuse one hierarchy audit and motion plan");
 Check(ReferenceEquals(cars,t.driveCars)&&ReferenceEquals(cargo,t.driveCargo),"same motion arrays retained");
 t.Now=5;t.Move(.25f);Check(t.contactRefreshes==2&&t.motionPlanBuilds==1,"five second audit does not rebuild motion plans");
 t.nextContactRefresh=0;t.Now=5.25;t.Move(.25f);Check(t.contactRefreshes==3,"owned attachment invalidation triggers audit");
 t.StopPatrolDriver();t.Move(0);Check(t.motionPlanBuilds==2&&t.contactRefreshes==4,"park and reboard rebuild both caches");
 t.boarded=false;t.Move(.25f);Check(!t.driveArmed&&t.driveCars.Length==0,"boarding failure discards driver cache");
 t.boarded=true;t.Current.Id="b";t.Move(0);Check(t.driveEvent=="b"&&t.contactEvent=="b","replacement event cannot reuse old cache");
 }
}
'''.replace('METHODS','\n'.join(method(n) for n in ['Move','StopPatrolDriver']))
with tempfile.TemporaryDirectory(prefix='convoy-cache-') as d:
 p=Path(d);(p/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>');(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>');(p/'Program.cs').write_text(code)
 subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
