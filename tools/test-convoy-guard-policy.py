#!/usr/bin/env python3
"""Run actual convoy guard policy handlers against deterministic native-state doubles."""
from pathlib import Path
import subprocess,tempfile,os
ROOT=Path(__file__).resolve().parents[1]; src=(ROOT/'src/plugins/ConvoyEvent.cs').read_text()
def method(name):
 start=src.index('        private ',src.index(name)-50) if False else src.rfind('        private ',0,src.index(name))
 brace=src.index('{',start);level=1;i=brace+1
 while level:
  level+= (src[i]=='{')-(src[i]=='}');i+=1
 return src[start:i]
# Include expression-bodied methods explicitly.
container=method('PolicyContainer(BaseAIBrain')
switch=method('PolicySwitch(ScientistNPC')
update=method('UpdateGuardPolicy(ScientistNPC')
cover=method('GuardCoverPrefix(AIInformationZone')
point=src[src.index('        private bool PolicyPoint('):src.index('        private AIMovePoint GuardMovePoint(')]
target=src[src.index('        private bool PolicyTarget('):src.index('        private bool PolicyPoint(')]
code=r'''
using System;using System.Linq;using System.Collections.Generic;using System.Reflection;
struct Vector3{public float x;public Vector3(float x){this.x=x;}public static float Distance(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x);public static Vector3 operator-(Vector3 a,Vector3 b)=>new Vector3(a.x-b.x);public Vector3 normalized=>new Vector3(Math.Sign(x));public static float Dot(Vector3 a,Vector3 b)=>a.x*b.x;}
class Transform{public Vector3 position,forward=new Vector3(1);}
class AICoverPoint{public Transform transform=new Transform();public float coverDot=.35f;public bool Free=true;public bool CanBeUsedBy(ScientistNPC n)=>Free;}
class AIInformationZone{public AICoverPoint[] Covers=new AICoverPoint[0];public T[] GetComponentsInChildren<T>()=>Covers.Cast<T>().ToArray();}
class BaseEntity{public Transform transform=new Transform();}
class BasePlayer:BaseEntity{public static List<BasePlayer> activePlayerList=new List<BasePlayer>();public bool Eligible=true,IsNpc;}
enum AIState{Idle,Combat,Chase,TakeCover,Roam}
class BaseAIEvent{}class AttackTickAIEvent:BaseAIEvent{}
class AIStateContainer{public AIState State;public int ID,InputMemorySlot=0;public List<BaseAIEvent> Events=new List<BaseAIEvent>();}
class AIDesign{private Dictionary<int,AIStateContainer> stateContainers=new Dictionary<int,AIStateContainer>();public void Add(int id,AIState state,bool attack=false,bool empty=false){stateContainers[id]=new AIStateContainer{ID=id,State=state,Events=empty?new List<BaseAIEvent>():new List<BaseAIEvent>{attack?new AttackTickAIEvent():new BaseAIEvent()}};}}
class EntityMemory{public Dictionary<int,BaseEntity> Values=new Dictionary<int,BaseEntity>();public BaseEntity Get(int s)=>Values.TryGetValue(s,out var v)?v:null;public void Set(BaseEntity p,int s){Values[s]=p;}}
class Events{public int CurrentInputMemorySlot;public Memory Memory=new Memory();}
class Memory{public EntityMemory Entity=new EntityMemory();public bool LOS;public void SetLOS(BasePlayer p,bool yes){LOS=yes;}public void SetKnown(BasePlayer p,ScientistNPC n,Senses s){}}
class Senses{public List<BaseEntity> Players=new List<BaseEntity>();public Memory Memory=new Memory();}
class Agent{public bool enabled;public int Warps;public bool Warp(Vector3 v){Warps++;return true;}}
class BaseNavigator{public enum NavigationSpeed{Normal}public Agent Agent=new Agent();public int Stops,Moves;public Vector3 Destination;public void Stop(){Stops++;}public void ClearFacingDirectionOverride(){}public bool SetDestination(Vector3 v,NavigationSpeed s){Moves++;Destination=v;return true;}}
class BaseAIBrain{private int currentStateContainerID;public class BaseIdleState{}public AIDesign AIDesign=new AIDesign();public Events Events=new Events();public Senses Senses=new Senses();public BaseNavigator Navigator=new BaseNavigator();public object CurrentState=new BaseIdleState();public float SenseRange=30,TargetLostRange=40;public bool enabled;public int Switches;public bool HasState(AIState s)=>true;public void SetState(int id,AIState state){currentStateContainerID=id;CurrentState=state==AIState.Combat?new ScientistBrain.CombatState():state==AIState.Chase?new ScientistBrain.ChaseState():(object)new BaseIdleState();}public bool SwitchToState(AIState s,int id){Switches++;SetState(id,s);return true;}public int ID=>currentStateContainerID;}
class ScientistBrain{public class CombatState{}public class ChaseState{}}
class ScientistNPC:BasePlayer{public BaseAIBrain Brain=new BaseAIBrain();public bool Visible=true;public float Range=300,Health=77;public int Teleports;public bool CanSeeTarget(BasePlayer p)=>Visible;public bool IsTargetInRange(BasePlayer p,out float d){d=Vector3.Distance(transform.position,p.transform.position);return d<=Range;}public void Teleport(Vector3 v){Teleports++;transform.position=v;}public void SendNetworkUpdate(){}}
namespace Rust.Ai.Gen2{class RustNavMeshPath{}}
class Harness{
 class GuardPost{public Vector3 Home,Landing,LastSeenPosition;public BasePlayer Target;public double SeenAt,NextCorrection,ReturnSince,NextReturnAttempt,NextRecovery;public bool Returning,Recovered,SafeHomeException,Visible;}
 static readonly FieldInfo DesignContainers=typeof(AIDesign).GetField("stateContainers",BindingFlags.NonPublic|BindingFlags.Instance),CurrentContainer=typeof(BaseAIBrain).GetField("currentStateContainerID",BindingFlags.NonPublic|BindingFlags.Instance);
 static Harness instance;AIInformationZone combatZone=new AIInformationZone();ScientistNPC Own;GuardPost OwnPost;
 bool PolicyGuard(ScientistNPC n,out GuardPost post){post=OwnPost;return n!=null&&ReferenceEquals(n,Own);}
 double Now=100;Vector3 center=new Vector3(0);bool Path=true,Safe=true;int Warnings;
 bool NormalizeWalkingGuard(ScientistNPC n)=>false;
 bool Fighter(BasePlayer p)=>p!=null&&p.Eligible&&!p.IsNpc&&Vector3.Distance(p.transform.position,center)<=150;
 bool TacticalPath(ScientistNPC n,Vector3 a,Vector3 b,Rust.Ai.Gen2.RustNavMeshPath path)=>Path&&Vector3.Distance(a,center)<=150;
 bool TacticalPoint(ScientistNPC n,Vector3 p,out Vector3 safe){safe=p;return Safe;}
 void PrintWarning(string s){Warnings++;}
'''+container+switch+target+point+update+cover+r'''
 static ScientistNPC Npc(bool heavy=true){var n=new ScientistNPC();n.Brain.AIDesign.Add(0,AIState.Idle);n.Brain.AIDesign.Add(1,AIState.Combat,true);if(heavy)n.Brain.AIDesign.Add(3,AIState.Chase,false,true);n.Brain.AIDesign.Add(6,AIState.Chase);return n;}
 static BasePlayer Player(float x,bool good=true){var p=new BasePlayer{Eligible=good};p.transform.position=new Vector3(x);return p;}
 static int tests;static void Check(bool b,string s){if(!b)throw new Exception(s);tests++;Console.WriteLine("PASS "+s);}
 static void Main(){
  var h=new Harness();var n=Npc();var post=new GuardPost();var p=Player(10);n.Brain.Senses.Players.Add(p);
  Check(h.PolicyContainer(n.Brain,AIState.Chase).ID==6,"heavy empty Chase3 skipped for real Chase6");
  Check(h.PolicyContainer(Npc(false).Brain,AIState.Chase).ID==6,"ordinary Chase without AttackTick remains valid");
  var bad=Npc();bad.Brain.AIDesign=new AIDesign();bad.Brain.AIDesign.Add(1,AIState.Combat);Check(h.PolicyContainer(bad.Brain,AIState.Combat)==null,"Combat without attack event rejected");
  h.UpdateGuardPolicy(n,post);Check(n.Brain.ID==1&&ReferenceEquals(n.Brain.Events.Memory.Entity.Get(0),p)&&n.Brain.Senses.Memory.LOS,"visible sensed member enters shooting container with correct memory");
  h.Now+=4;int switches=n.Brain.Switches;h.UpdateGuardPolicy(n,post);Check(n.Brain.Switches==switches,"healthy Combat not reset every scan");
  n.Range=8;n.Brain.SetState(3,AIState.Chase);h.Now+=4;h.UpdateGuardPolicy(n,post);Check(n.Brain.ID==6,"empty current heavy Chase corrected even with same target");
  n.Range=16;h.Now+=4;h.UpdateGuardPolicy(n,post);Check(n.Brain.ID==1,"native flamethrower distance permits close combat only");
  p.transform.position=new Vector3(25);h.Now+=4;h.UpdateGuardPolicy(n,post);Check(n.Brain.ID==6,"flamethrower chases player outside native range");
  n.Range=30;h.Now+=4;h.UpdateGuardPolicy(n,post);Check(n.Brain.ID==1,"SPAS uses its own native range");
  n.Visible=false;h.Now+=1;h.UpdateGuardPolicy(n,post);p.transform.position=new Vector3(35);Check(post.LastSeenPosition.x==25&&!post.Visible&&!n.Brain.Senses.Memory.LOS,"lost LOS freezes last seen position and clears shooting LOS");
  h.Now+=5;n.transform.position=new Vector3(25);h.UpdateGuardPolicy(n,post);Check(post.Target==null&&post.Returning&&n.Brain.Navigator.Destination.x==0,"lost target clears memory and starts walking to fixed home");
  Check(!h.PolicyPoint(n,post,new Vector3(30),8,false),"far cover/roam rejected");Check(h.PolicyPoint(n,post,new Vector3(29),8,true),"short chase positioning may leave home radius");Check(!h.PolicyPoint(n,post,new Vector3(151),999,true),"chase points outside battle rejected");
  var silent=Npc();var outside=Player(5,false);silent.Brain.Senses.Players.Add(outside);BasePlayer.activePlayerList.Add(p);var quiet=new GuardPost();h.UpdateGuardPolicy(silent,quiet);Check(quiet.Target==null,"outsiders and unsensed active players never selected");BasePlayer.activePlayerList.Clear();
  var waiting=Npc();var waitpost=new GuardPost();h.UpdateGuardPolicy(waiting,waitpost);Check(waiting.Brain.Navigator.Stops==1&&waiting.Brain.Navigator.Moves==0,"no targets at home stays on guard without mountain roaming");
  h.Path=false;h.Now+=31;h.UpdateGuardPolicy(n,post);Check(n.Teleports==1&&n.Health==77&&post.Recovered,"failed walk recovers same wounded entity once");
  n.transform.position=new Vector3(25);h.Now+=10;h.UpdateGuardPolicy(n,post);Check(n.Teleports==1,"same return cycle does not repeatedly teleport");
  n.Visible=true;p.transform.position=new Vector3(27);h.Now+=1;h.UpdateGuardPolicy(n,post);n.Visible=false;h.Now+=5;h.UpdateGuardPolicy(n,post);h.Now+=31;h.UpdateGuardPolicy(n,post);Check(n.Teleports==1,"next return cycle respects global sixty second recovery cooldown");h.Now+=30;h.UpdateGuardPolicy(n,post);Check(n.Teleports==2,"later distinct return can recover once after cooldown");
  var exception=new GuardPost{Home=new Vector3(0),Landing=new Vector3(28),SafeHomeException=true};Check(h.PolicyPoint(n,exception,new Vector3(28),999,false)&&!h.PolicyPoint(n,exception,new Vector3(35),999,false),"fallback outside twenty meters is a fixed safe post not unlimited roam");
  var pushed=Npc();pushed.transform.position=new Vector3(151);var edge=Player(145);pushed.Brain.Senses.Players.Add(edge);var pushedPost=new GuardPost();h.UpdateGuardPolicy(pushed,pushedPost);Check(pushedPost.Target==null&&pushedPost.Returning,"guard pushed outside zone returns instead of entering stuck chase");h.Now+=31;h.UpdateGuardPolicy(pushed,pushedPost);Check(pushed.Teleports==1&&pushed.Health==77,"out-of-zone guard bounded recovery preserves health");
  instance=h;h.Own=n;h.OwnPost=post;n.transform.position=new Vector3(0);post.Target=p;post.LastSeenPosition=new Vector3(10);post.SeenAt=h.Now;p.Eligible=true;p.transform.position=new Vector3(10);
  var farCover=new AICoverPoint();farCover.transform.position=new Vector3(50);var nearCover=new AICoverPoint();nearCover.transform.position=new Vector3(4);h.combatZone.Covers=new[]{farCover,nearCover};h.Path=true;AICoverPoint picked=null;
  Check(!GuardCoverPrefix(h.combatZone,new Vector3(0),new Vector3(10),0,100,n,ref picked)&&ReferenceEquals(picked,nearCover),"production cover query rejects distant cover despite native maxrange100");
  h.Path=false;picked=null;GuardCoverPrefix(h.combatZone,new Vector3(0),new Vector3(10),0,100,n,ref picked);Check(picked==null,"production cover query rejects unreachable short cover");
  Check(GuardCoverPrefix(new AIInformationZone(),new Vector3(0),new Vector3(10),0,100,n,ref picked),"foreign zone original cover query remains untouched");
  Check(GuardCoverPrefix(h.combatZone,new Vector3(0),new Vector3(10),0,100,Npc(),ref picked),"foreign NPC original cover query remains untouched");
  Console.WriteLine("PASS total="+tests);
 }
}
'''
with tempfile.TemporaryDirectory(prefix='convoy-policy-test-') as d:
 p=Path(d);(p/'Program.cs').write_text(code);(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>true</EnableDefaultCompileItems><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
 subprocess.run([os.environ.get('DOTNET','/tmp/dotnet-portablemini/dotnet'),'run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
