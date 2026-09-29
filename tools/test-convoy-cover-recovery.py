#!/usr/bin/env python3
"""Execute production failed-cover recovery and patrol-clock reset with native-state stubs."""
from pathlib import Path
import os, subprocess, tempfile
ROOT=Path(__file__).resolve().parents[1]
s=(ROOT/'src/plugins/ConvoyEvent.cs').read_text()
methods=s[s.index('        private bool RecoverFailedCover('):s.index('        private bool NormalizeWalkingGuard(')]
reset=s[s.index('        private void ResetPatrolWaits('):s.index('        private void ResetCoverRecovery(')]
code=r'''
using System;using System.Linq;using System.Collections.Generic;using System.Reflection;
enum StateStatus{Running,Finished,Error}enum AIState{Chase,Roam,Idle,TakeCover}enum Phase{Patrol,Battle,Returning}
struct Vector3{public float x;public Vector3(float x){this.x=x;}public static float Distance(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x);}
class Transform{public Vector3 position;}
class BaseEntity{public Transform transform=new Transform();}
class BasePlayer:BaseEntity{public bool Eligible=true,IsNpc;}
class ScientistNPC:BasePlayer{public Brain Brain=new Brain();public bool IsDestroyed,Dead,isMounted;public bool IsDead()=>Dead;public ScientistNPC(){IsNpc=true;}}
class ScientistBrain{public class TakeCoverState{private StateStatus status;public float TimeInState;public TakeCoverState(StateStatus s,float age){status=s;TimeInState=age;}}}
class EntityMemory{public Dictionary<int,BaseEntity> Data=new Dictionary<int,BaseEntity>();public BaseEntity Get(int slot)=>Data.TryGetValue(slot,out var e)?e:null;public void Set(BaseEntity entity,int slot){Data[slot]=entity;}}
class PointMemory{public int Clears;public void Set(object p,int slot){if(p==null)Clears++;}}
class Memory{public EntityMemory Entity=new EntityMemory();public PointMemory AIPoint=new PointMemory();}
class Events{public int CurrentInputMemorySlot=0;public Memory Memory=new Memory();}
class Container{public AIState State;public int ID,InputMemorySlot;}
class Design{public Dictionary<AIState,Container> Containers=new Dictionary<AIState,Container>();public Container GetFirstStateContainerOfType(AIState state)=>Containers.TryGetValue(state,out var c)?c:null;}
class Navigator{public int Clears;public void ClearFacingDirectionOverride(){Clears++;}}
class Senses{public List<BaseEntity> Players=new List<BaseEntity>();}
class Brain{
 public object CurrentState;public Events Events=new Events();public Design AIDesign=new Design();public Navigator Navigator=new Navigator();public Senses Senses=new Senses();public float SenseRange=100;
 public bool Refuse;public int Transitions,LeaveCalls;public AIState LastState;public int LastContainer;public BaseEntity TargetAtEnter;
 public bool HasState(AIState state)=>AIDesign.Containers.ContainsKey(state);
 public bool SwitchToState(AIState state,int id){if(Refuse)return false;LeaveCalls++;Transitions++;LastState=state;LastContainer=id;var c=AIDesign.Containers[state];Events.CurrentInputMemorySlot=c.InputMemorySlot;Events.Memory.Entity.Set(new BaseEntity(),4);TargetAtEnter=c.InputMemorySlot>=0?Events.Memory.Entity.Get(c.InputMemorySlot):null;CurrentState=new object();return true;}
}
class Test{
 class Run{public string Id="event";public Phase Phase=Phase.Battle;public List<ulong>Npcs=new List<ulong>{1};public HashSet<ulong>Defeated=new HashSet<ulong>();}
 class Record{public string Kind="npc",Event="event";public ulong Id=1;}
 Dictionary<int,int> obstacleWaits=new Dictionary<int,int>();
 Run Current=new Run();ScientistNPC Guard;Record record=new Record();Vector3 center;double Now=100;
 static readonly FieldInfo FailedCoverStatus=typeof(ScientistBrain.TakeCoverState).GetField("status",BindingFlags.Instance|BindingFlags.NonPublic);
 Dictionary<ulong,double> nextCoverRecovery=new Dictionary<ulong,double>();double nextCoverRecoveryLog;int coverRecoveryCount;string coverRecoveryStatus;
 double blockedSince=1,waitingPassSince=5,nextDetourAttempt=7;BaseEntity waitingPassTarget=new BaseEntity();
 class PushState{public double NextPulse=2,ProtectedUntil=102;public int Attempts=3;}
 Dictionary<int,PushState> pushes=new Dictionary<int,PushState>{{1,new PushState()}};List<object> pairs=new List<object>{new object()};
 static class Rules{public static bool GuardInZone(float d)=>d<=150;}
 Record Find(BaseEntity e)=>ReferenceEquals(e,Guard)?record:null;
 Container PolicyContainer(Brain brain,AIState state)=>brain.AIDesign.GetFirstStateContainerOfType(state);
 bool Fighter(BasePlayer p)=>p!=null&&!p.IsNpc&&p.Eligible&&Vector3.Distance(p.transform.position,center)<=150;
 void Puts(string message){}
 static Test Fresh(){var h=new Test{Guard=new ScientistNPC()};var b=h.Guard.Brain;b.CurrentState=new ScientistBrain.TakeCoverState(StateStatus.Error,200);b.AIDesign.Containers[AIState.Chase]=new Container{State=AIState.Chase,ID=8,InputMemorySlot=2};b.AIDesign.Containers[AIState.Roam]=new Container{State=AIState.Roam,ID=5,InputMemorySlot=-1};b.AIDesign.Containers[AIState.Idle]=new Container{State=AIState.Idle,ID=6,InputMemorySlot=-1};return h;}
 static void Check(bool result,string message){if(!result)throw new Exception(message);Console.WriteLine("PASS "+message);}
 static void Main(){
  foreach(var status in new[]{StateStatus.Running,StateStatus.Finished}){var h=Fresh();h.Guard.Brain.CurrentState=new ScientistBrain.TakeCoverState(status,200);Check(!h.RecoverFailedCover(h.Guard)&&h.Guard.Brain.Transitions==0,"healthy cover status "+status+" is untouched");}
  var young=Fresh();young.Guard.Brain.CurrentState=new ScientistBrain.TakeCoverState(StateStatus.Error,2.9f);Check(!young.RecoverFailedCover(young.Guard),"brief native cover error is allowed to resolve normally");
  var roam=Fresh();var outsider=new BasePlayer{Eligible=false};outsider.transform.position=new Vector3(190);roam.Guard.Brain.Events.Memory.Entity.Set(outsider,0);var original=roam.Guard.Brain.AIDesign;
  Check(roam.RecoverFailedCover(roam.Guard)&&roam.Guard.Brain.LastState==AIState.Roam&&roam.Guard.Brain.LastContainer==5&&roam.Guard.Brain.Events.Memory.Entity.Get(0)==null&&roam.Guard.Brain.Navigator.Clears==1,"expired outside target is cleared and native roam container selected");
  Check(ReferenceEquals(original,roam.Guard.Brain.AIDesign)&&roam.Guard.Brain.LeaveCalls==1&&roam.Guard.Brain.Events.Memory.AIPoint.Clears==1,"recovery uses native leave/enter without modifying shared AI design");
  var chase=Fresh();var enemy=new BasePlayer{Eligible=false};var valid=new BasePlayer();valid.transform.position=new Vector3(30);chase.Guard.Brain.Senses.Players.AddRange(new BaseEntity[]{enemy,valid});chase.Guard.Brain.Events.Memory.Entity.Set(enemy,0);
  Check(chase.RecoverFailedCover(chase.Guard)&&chase.Guard.Brain.LastState==AIState.Chase&&chase.Guard.Brain.LastContainer==8&&ReferenceEquals(chase.Guard.Brain.Events.Memory.Entity.Get(2),valid)&&ReferenceEquals(chase.Guard.Brain.TargetAtEnter,valid),"only sensed in-zone member becomes chase target in selected container slot");
  chase.Guard.Brain.CurrentState=new ScientistBrain.TakeCoverState(StateStatus.Error,200);Check(!chase.RecoverFailedCover(chase.Guard)&&chase.Guard.Brain.Transitions==1,"repeated errors cannot transition same guard more than once per ten seconds");chase.Now=110;Check(chase.RecoverFailedCover(chase.Guard),"cooldown expiry permits bounded recovery again");
  var unsensed=Fresh();unsensed.Guard.Brain.Events.Memory.Entity.Set(new BasePlayer(),0);Check(unsensed.RecoverFailedCover(unsensed.Guard)&&unsensed.Guard.Brain.LastState==AIState.Roam,"no target is invented outside native sensed player list");
  var far=Fresh();var outside=new BasePlayer();outside.transform.position=new Vector3(151);far.Guard.Brain.Senses.Players.Add(outside);Check(far.RecoverFailedCover(far.Guard)&&far.Guard.Brain.LastState==AIState.Roam,"zone outsiders never become recovery chase targets");
  var range=Fresh();var distant=new BasePlayer();distant.transform.position=new Vector3(120);range.Guard.Brain.Senses.Players.Add(distant);Check(range.RecoverFailedCover(range.Guard)&&range.Guard.Brain.LastState==AIState.Roam,"stale sensed player beyond native sensing range is not chased");
  var slot=Fresh();slot.Guard.Brain.AIDesign.Containers[AIState.Chase].InputMemorySlot=4;slot.Guard.Brain.Senses.Players.Add(valid);Check(slot.RecoverFailedCover(slot.Guard)&&ReferenceEquals(slot.Guard.Brain.Events.Memory.Entity.Get(4),valid),"native owner-slot initialization cannot overwrite authorized selected target");
  var missing=Fresh();missing.Guard.Brain.AIDesign.Containers.Clear();Check(!missing.RecoverFailedCover(missing.Guard)&&missing.Guard.Brain.Transitions==0,"missing native fallback container is fail-closed without fabricated state");
  var refusal=Fresh();refusal.Guard.Brain.Refuse=true;Check(!refusal.RecoverFailedCover(refusal.Guard)&&refusal.Guard.Brain.Transitions==0,"native CanLeave or switch refusal is respected");
  var scope=Fresh();Check(!scope.RecoverFailedCover(new ScientistNPC()),"foreign scientist is untouched");scope.Current.Phase=Phase.Patrol;Check(!scope.RecoverFailedCover(scope.Guard),"patrol scientist is untouched");scope.Current.Phase=Phase.Battle;scope.Guard.isMounted=true;Check(!scope.RecoverFailedCover(scope.Guard),"mounted scientist is untouched");scope.Guard.isMounted=false;scope.Current.Defeated.Add(1);Check(!scope.RecoverFailedCover(scope.Guard),"defeated scientist is never revived or reselected");
  var clocks=Fresh();var pair=clocks.pairs[0];var push=clocks.pushes[1];clocks.ResetPatrolWaits();Check(clocks.blockedSince==0&&clocks.waitingPassSince==0&&clocks.waitingPassTarget==null&&clocks.nextDetourAttempt==0,"successful claim clears patrol blocking and pass wait clocks before combat");
  Check(ReferenceEquals(clocks.pairs[0],pair)&&clocks.pairs.Count==1&&push.ProtectedUntil==102&&push.Attempts==3&&push.NextPulse==102,"clock reset preserves overlap pairs push protection and attempt budgets");
  clocks.Now=600;Check(clocks.blockedSince==0,"long combat duration cannot age a cleared patrol blockage clock");
 }
''' + methods + reset + '\n}\n'
with tempfile.TemporaryDirectory(prefix='convoy-cover-') as folder:
 p=Path(folder);(p/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(p/'test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings></PropertyGroup></Project>');(p/'Program.cs').write_text(code)
 subprocess.run([os.environ.get('DOTNET','/tmp/dotnet-portablemini/dotnet'),'run','--project',str(p/'test.csproj'),'--verbosity','quiet'],check=True)
