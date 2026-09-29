#!/usr/bin/env python3
"""Execute production sensor/ignore-repair helpers with deterministic native state stand-ins."""
from pathlib import Path
import re,subprocess,tempfile
s=Path('src/plugins/ConvoyEvent.cs').read_text()
def method(name):
 m=re.search(r'        private [^\n]+ '+name+r'\(',s);a=s.index('{',m.start());i=a+1;n=1
 while n:n+=(s[i]=='{')-(s[i]=='}');i+=1
 return s[m.start():i]
code='''using System;using System.Linq;using System.Collections.Generic;
static class Time{public static int frameCount;}
class BaseEntity{public Collider[] Colliders=new Collider[0];public bool IsDestroyed;public int Reads;public T[] GetComponentsInChildren<T>(bool b){Reads++;return Colliders.Cast<T>().ToArray();}}
class BasePlayer:BaseEntity{public bool IsNpc;}
class Record{public string Kind="npc",Event="run";}
class Run{public string Id="run";public List<ulong> Cars=new List<ulong>{1};public HashSet<ulong> DefeatedBosses=new HashSet<ulong>();}
class GameObject{public bool activeInHierarchy=true;}
class TriggerBase{public int Exits;public void OnTriggerExit(Collider c){Exits++;}}
class TriggerRadiation:TriggerBase{} class TriggerSafeZone:TriggerBase{} class TriggerForce:TriggerBase{} class CustomTrigger:TriggerBase{}
class Collider{public BaseEntity Entity;public bool enabled=true,isTrigger;public GameObject gameObject=new GameObject();public TriggerBase Trigger;public T GetComponent<T>()where T:class=>Trigger as T;}
static class Physics{public static bool Ignored;public static int Writes;public static bool GetIgnoreCollision(Collider a,Collider b)=>Ignored;public static void IgnoreCollision(Collider a,Collider b,bool value){Ignored=value;Writes++;}}
class Test{Run Current=new Run();int passColliderFrame=-1;string passColliderEvent;Collider[] passOwnColliders=Array.Empty<Collider>();Dictionary<ulong,BaseEntity> entities=new Dictionary<ulong,BaseEntity>();BaseEntity Entity(ulong id)=>entities[id];BaseEntity ObstacleEntity(Collider c)=>c.Entity;Record Find(BaseEntity e)=>e is BasePlayer p&&p.IsNpc?new Record():null;
class PassState{public int RefreshedFrame=-1;} class CollisionPair{public Collider Own,Other;public TriggerBase TargetTrigger;}
'''+method('RelevantPassCollider')+method('EnsurePassIgnored')+method('BeginPassRefresh')+method('PassOwnColliders')+'''
static int tests;static void Check(bool b,string label){if(!b)throw new Exception(label);tests++;Console.WriteLine("PASS "+label);}
static void Main(){
 Check(!RelevantPassCollider(null),"missing collider excluded");
 var c=new Collider{isTrigger=true,Trigger=new TriggerRadiation()};Check(!RelevantPassCollider(c),"native radiation logical volume excluded");
 c.Trigger=new TriggerSafeZone();Check(!RelevantPassCollider(c),"native safezone sensor excluded");
 c.isTrigger=false;Check(RelevantPassCollider(c),"solid collider never dropped for component name");
 c.isTrigger=true;c.Trigger=new TriggerForce();Check(RelevantPassCollider(c),"force trigger preserved");
 c.Trigger=new CustomTrigger();Check(RelevantPassCollider(c),"unknown plugin trigger preserved");
 c.Trigger=null;Check(RelevantPassCollider(c),"unknown trigger without TriggerBase preserved");
 c.enabled=false;Check(!RelevantPassCollider(c),"disabled collider excluded");c.enabled=true;c.gameObject.activeInHierarchy=false;Check(!RelevantPassCollider(c),"inactive hierarchy excluded");c.gameObject.activeInHierarchy=true;
 var t=new TriggerBase();var pair=new CollisionPair{Own=new Collider(),Other=c,TargetTrigger=t};
 Physics.Ignored=false;EnsurePassIgnored(pair);Check(Physics.Writes==1&&t.Exits==1,"new ignore applied and exact trigger cache cleared");
 for(int i=0;i<1000;i++)EnsurePassIgnored(pair);Check(Physics.Writes==1&&t.Exits==1,"unchanged pair incurs no repeated native writes or exits");
 Physics.Ignored=false;EnsurePassIgnored(pair);Check(Physics.Writes==2&&t.Exits==2,"native reset on collider reenable repairs exact pair");
 pair.Other.enabled=false;Physics.Ignored=false;EnsurePassIgnored(pair);Check(Physics.Writes==2,"inactive pair not mutated");
 Physics.Ignored=true;pair.Other.enabled=true;EnsurePassIgnored(pair,true);Check(Physics.Writes==2&&t.Exits==3,"preexisting original ignore still receives one cache purge at registration");
 var first=new PassState();var second=new PassState();Check(BeginPassRefresh(first,5),"first state refresh enters");Check(!BeginPassRefresh(first,5),"Update and Prepare same frame deduplicated");Check(BeginPassRefresh(second,5),"new obstacle state in same frame not suppressed");Check(BeginPassRefresh(first,6),"next frame rescans newly added colliders");
 var h=new Test();var car=new BaseEntity();car.Colliders=new[]{new Collider()};h.entities[1]=car;Time.frameCount=10;
 Check(h.PassOwnColliders().Length==1&&car.Reads==1,"first frame enumerates own assembly");h.PassOwnColliders();Check(car.Reads==1,"same frame reuses assembly cache");
 car.Colliders=new[]{new Collider(),new Collider()};Time.frameCount++;Check(h.PassOwnColliders().Length==2&&car.Reads==2,"next frame detects rebuilt and added colliders");
 h.Current.Id="new-run";Check(h.PassOwnColliders().Length==2&&car.Reads==3,"new event invalidates cache even in same frame");
 h.Current=null;Check(h.PassOwnColliders().Length==0,"ended event never reuses old colliders");
 Console.WriteLine(tests+" production performance checks passed");}}
'''
with tempfile.TemporaryDirectory(prefix='convoy-pass-perf-') as d:
 p=Path(d);(p/'Program.cs').write_text(code);(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>');subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
