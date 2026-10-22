#!/usr/bin/env python3
"""Run train's actual deck target/state and closed Finish handlers; no game server."""
import argparse
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--dotnet', default='dotnet')
args = parser.parse_args()
from pathlib import Path
import re, subprocess,tempfile
root=Path(__file__).resolve().parents[1]
s=(root/'src/plugins/ArmoredTrainEvent.cs').read_text()
def block(name):
 m=re.search(r'        private (?:static )?[\w<>?,]+ '+name+r'\(',s); a=s.index('{',m.start());i=a+1;d=1
 while d:d+=(s[i]=='{')-(s[i]=='}');i+=1
 return s[m.start():i]
code='''using System;using System.Linq;using System.Collections.Generic;using System.Reflection;
enum AIState{Combat,TakeCover}enum AIEventType{AttackTick,Other}
class BaseAIEvent{public AIEventType EventType;public int InputEntityMemorySlot;}
class AIStateContainer{public AIState State;public int ID,InputMemorySlot;public List<BaseAIEvent> Events=new();}
class Design{public AIStateContainer C;public AIStateContainer GetFirstStateContainerOfType(AIState s)=>C;}
class Memory{public Slot Entity=new();public Dictionary<BasePlayer,bool> Los=new();public void SetLOS(BasePlayer p,bool b){Los[p]=b;}public void SetKnown(BasePlayer p,ScientistNPC n,AIBrainSenses s){}}
class Slot{public Dictionary<int,BasePlayer> Values=new();public void Set(BasePlayer p,int i){Values[i]=p;}}
class Events{public Memory Memory=new();public int CurrentInputMemorySlot=3;}
class AIBrainSenses{private float listenRange;public float Listen=>listenRange;public List<BasePlayer> Players=new();public Memory Memory=new();}
class Navigator{public bool AimApplied;public void ApplyFacingDirectionOverride(){AimApplied=true;}public BasePlayer Target;public void SetFacingDirectionEntity(BasePlayer p){Target=p;}public void ClearFacingDirectionOverride(){Target=null;}}
class State{public AIState StateType;}
class BaseAIBrain{public Design AIDesign=new();public Events Events=new();public AIBrainSenses Senses=new();public Navigator Navigator=new();public float ListenRange,SenseRange=60;public State CurrentState=new(){StateType=AIState.TakeCover};public int Switches,LastID;public bool SwitchToState(AIState s,int id){Switches++;LastID=id;CurrentState.StateType=s;return true;}}
class Transform{public Vector3 position;}
struct Vector3{public float x;public float sqrMagnitude=>x*x;public static Vector3 operator-(Vector3 a,Vector3 b)=>new(){x=a.x-b.x};public static float Distance(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x);}
class BasePlayer{public Transform transform=new();public bool Legal=true,Visible=true;}
class ScientistNPC:BasePlayer{public BaseAIBrain Brain=new();public bool CanSeeTarget(BasePlayer p)=>p.Visible;}
class Tests{
 enum Phase{Combat,Patrol,Closed}class Run{public Phase Phase=Phase.Combat;public string Id="x";public List<int> Cars=new(),Enemies=new(),Crates=new();}
 class Ledger{public string LastEndReason="natural";}class Claim{public ulong Id=1;}
 class Plugin{public void Call(string s,params object[] p){}}
 Plugin MobileEventCombat=new();Ledger ledger=new();Run Current=new();bool cleaning;double Now;int schedules,saves;void Schedule(){schedules++;}void Save(){saves++;}void StopTrain(){}void CancelTrainDeployment(){}bool TrainDeploymentWorldSafeToEnd()=>true;void RemoveMarkers(){}void CleanupOwned(string s){}void PrintToChat(string s){}void Puts(string s){}
 static FieldInfo SenseListenRange=typeof(AIBrainSenses).GetField("listenRange",BindingFlags.NonPublic|BindingFlags.Instance);
 Dictionary<ulong,double> nextDeckCombatState=new();Dictionary<ulong,BasePlayer> deckCombatTargets=new();
 bool Fighter(BasePlayer p)=>p.Legal;bool EnemyInZone(Claim c)=>true;
 METHODS
 static int count;static void Check(bool b,string s){if(!b)throw new Exception(s);count++;}
 static BasePlayer Player(float x,bool visible=true,bool legal=true)=>new(){transform=new(){position=new(){x=x}},Visible=visible,Legal=legal};
 public static void Main(){var h=new Tests();var n=new ScientistNPC();var c=new Claim();var container=new AIStateContainer{State=AIState.Combat,ID=19,InputMemorySlot=0};container.Events.Add(new(){EventType=AIEventType.AttackTick,InputEntityMemorySlot=2});n.Brain.AIDesign.C=container;
 ConfigureDeckSenses(n);Check(n.Brain.ListenRange==10&&n.Brain.Senses.Listen==10,"both instance hearing fields configured");
 var wall=Player(1,false);var bystander=Player(2,true,false);var visible=Player(4);n.Brain.Senses.Players.AddRange(new[]{wall,bystander,visible});
 Check(h.UpdateDeckCombat(n,c)==visible,"visible authorized sensed target beats nearer hidden and bystander");
 Check(n.Brain.LastID==19&&n.Brain.Switches==1,"real design container ID used");
 Check(new[]{0,2,3}.All(slot=>n.Brain.Events.Memory.Entity.Values[slot]==visible),"face/current/attack slots coherent");
 Check(n.Brain.Navigator.Target==visible&&n.Brain.Navigator.AimApplied&&n.Brain.Senses.Memory.Los[visible],"fresh LOS and facing maintained");
 n.Brain.CurrentState.StateType=AIState.TakeCover;h.Now=1;h.UpdateDeckCombat(n,c);Check(n.Brain.Switches==1,"cover transition bounded");
 h.Now=2;h.UpdateDeckCombat(n,c);Check(n.Brain.Switches==2,"failed cover can reenter attack container");
 visible.Visible=false;Check(h.UpdateDeckCombat(n,c)==null&&n.Brain.Navigator.Target==null,"LOS loss clears facing");
 Check(new[]{0,2,3}.All(slot=>n.Brain.Events.Memory.Entity.Values[slot]==null)&&!n.Brain.Senses.Memory.Los[visible],"LOS loss clears attack memories");
 visible.Visible=true;h.Current.Phase=Phase.Patrol;Check(h.UpdateDeckCombat(n,c)==null,"patrol does not acquire player");
 h.Current.Phase=Phase.Combat;visible.transform.position=new(){x=61};Check(h.UpdateDeckCombat(n,c)==null,"sense range retained");
 visible.transform.position=new(){x=4};n.Brain.Senses.Players.Clear();Check(h.UpdateDeckCombat(n,c)==null,"unsensed player not magically detected");
 n.Brain.Events.CurrentInputMemorySlot=4;n.Brain.Events.Memory.Entity.Set(bystander,4);DeckTargetMemory(n.Brain,container,null);Check(n.Brain.Events.Memory.Entity.Values[4]==bystander,"native owner slot four retained");
 container.Events.Clear();Check(DeckAttackContainer(n.Brain)==null,"nonattack container rejected");
 h.Current.Phase=Phase.Closed;h.Finish("maintenance",true);Check(h.schedules==0&&h.ledger.LastEndReason=="natural","closed finish preserves original schedule and reason");
 h.Current.Phase=Phase.Combat;h.Finish("done");h.Finish("again");Check(h.schedules==1&&h.ledger.LastEndReason=="done","active finish then repeat idempotent");
 Console.WriteLine("PASS "+count+" production deck AI/lifecycle checks");}
}'''.replace('METHODS','\n'.join(block(n) for n in ['DeckAttackContainer','ConfigureDeckSenses','DeckTargetMemory','UpdateDeckCombat','Finish','PlayerEndMessage']))
with tempfile.TemporaryDirectory(prefix='train-ai-') as d:
 p=Path(d);(p/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>');(p/'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>');(p/'Program.cs').write_text(code)
 subprocess.run([args.dotnet,'run','--project',str(p/'Tests.csproj'),'--verbosity','quiet'],check=True)
