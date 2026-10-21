#!/usr/bin/env python3
"""Execute production coupling correction/retry and decay scope with native stand-ins."""
import argparse
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--dotnet', default='dotnet')
args = parser.parse_args()
from pathlib import Path
import re,subprocess,tempfile
s=(Path(__file__).resolve().parents[1]/'src/plugins/ArmoredTrainEvent.cs').read_text()
def method(n):
 m=re.search(r'        private (?:static )?[\w<>?,]+ '+n+r'\(',s);i=s.index('{',m.start())+1;d=1
 while d:d+=(s[i]=='{')-(s[i]=='}');i+=1
 return s[m.start():i]
code=r'''
using System;using System.Linq;using System.Collections.Generic;
struct Vector3{public float x,y;public Vector3(float x,float y=0){this.x=x;this.y=y;}public float sqrMagnitude=>x*x+y*y;public static Vector3 operator-(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y);public static float Dot(Vector3 a,Vector3 b)=>a.x*b.x+a.y*b.y;public static float Angle(Vector3 a,Vector3 b)=>0;public static float SqrMagnitude(Vector3 a)=>a.sqrMagnitude;public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt((a-b).sqrMagnitude);}
static class Mathf{public static float Abs(float v)=>Math.Abs(v);public static float Clamp(float v,float a,float b)=>Math.Clamp(v,a,b);}
class Transform{public Vector3 position;public Vector3 forward=new(1);}
class TrainTrackSpline{public bool End;public float Ground;public class Result{public bool atEndOfLine;public TrainTrackSpline spline;}public Result MoveAlongSpline(float d,Vector3 f,float s)=>new(){atEndOfLine=End,spline=this};}
class TriggerTrainCollisions{public enum Location{Rear}}
class Coupling{public bool Joined;public int Reject;public bool IsCoupledTo(TrainCar c)=>Joined;public bool TryCouple(TrainCar c,TriggerTrainCollisions.Location l){if(Reject-->0)return false;Joined=true;return true;}}
class TrainCar{public Coupling coupling=new();public Transform transform=new(),frontCoupling=new(),rearCoupling=new();public TrainTrackSpline FrontTrackSection=new(),RearTrackSection;public float FrontWheelSplineDist;public int Moves;public TrainCar(){RearTrackSection=FrontTrackSection;}public void OtherTrainCarTick(TrainTrackSpline s,float d,float shift){Moves++;FrontWheelSplineDist+=shift;frontCoupling.position=new(frontCoupling.position.x+shift,frontCoupling.position.y);}}
class Timer{public Queue<Action> Calls=new();public void Once(float s,Action a)=>Calls.Enqueue(a);}
class Test{
 enum Phase{Forming,Patrol,Closed}enum Kind{Engine,Wagon,Npc}class Claim{public Kind Kind;public string EventId="a";}
 class Run{public string Id="a";public Phase Phase=Phase.Forming;public List<int> Cars=new(){1,2};}
 static Test instance;Run Current=new();Dictionary<TrainCar,Claim> claims=new();Dictionary<int,TrainCar> entities=new(){{1,new()},{2,new()}};Timer timer=new();int formed,finished;
 Claim Find(TrainCar c)=>claims.TryGetValue(c,out var r)?r:null;TrainCar Entity(int id)=>entities.TryGetValue(id,out var e)?e:null;
 void StopTrain(){}void FormTrain(){formed++;Current.Phase=Phase.Patrol;}void PrintError(string s){}void Finish(string s){finished++;Current.Phase=Phase.Closed;}
 METHODS
 static void Check(bool b,string s){if(!b)throw new Exception(s);Console.WriteLine("PASS "+s);}
 static void Main(){
 var t=instance=new Test();var engine=t.entities[1];Check(TrainDecayPrefix(engine),"ordinary player train retains decay");t.claims[engine]=new(){Kind=Kind.Engine};
 Check(!TrainDecayPrefix(engine),"active event engine skips native direct decay death");t.claims[engine].Kind=Kind.Wagon;Check(!TrainDecayPrefix(engine),"active wagon also protected");
 t.claims[engine].EventId="old";Check(TrainDecayPrefix(engine),"other event is not exempt");t.claims[engine].EventId="a";t.Current.Phase=Phase.Closed;Check(TrainDecayPrefix(engine),"closed event is not exempt");
 t=new Test();var a=t.entities[1];var b=t.entities[2];b.frontCoupling.position=new(-.853f);t.AlignFormationCoupling(a,b,new(){b.FrontTrackSection});Check(Vector3.Distance(a.rearCoupling.position,b.frontCoupling.position)<=.5f&&b.Moves<=12,"observed 0.853m gap corrected below native threshold on rail");
 b.frontCoupling.position=new(-.3f);int moves=b.Moves;t.AlignFormationCoupling(a,b,new(){b.FrontTrackSection});Check(b.Moves==moves,"good gap does not move");
 b.frontCoupling.position=new(0,1);bool rejected=false;try{t.AlignFormationCoupling(a,b,new(){b.FrontTrackSection});}catch{rejected=true;}Check(rejected,"lateral mismatch not forced into coupling");
 b.frontCoupling.position=new(-.85f);b.FrontTrackSection.End=true;rejected=false;try{t.AlignFormationCoupling(a,b,new(){b.FrontTrackSection});}catch{rejected=true;}Check(rejected,"end of line rejected before motion");
 t=new Test();t.entities[1].coupling.Reject=2;t.PrepareFormation("a",8);Check(t.formed==0,"cooldown cannot spawn rewards early");t.timer.Calls.Dequeue()();t.timer.Calls.Dequeue()();Check(t.formed==1&&t.finished==0,"cooldown retry succeeds once");
 t=new Test();t.entities[1].coupling.Reject=100;t.PrepareFormation("a",2);while(t.timer.Calls.Count>0)t.timer.Calls.Dequeue()();Check(t.finished==1&&t.formed==0,"bounded retry cleans failed formation");
 t=new Test();t.entities[1].coupling.Reject=1;t.PrepareFormation("a",8);t.Current.Id="b";t.timer.Calls.Dequeue()();Check(t.formed==0&&t.finished==0,"stale callback ignores replacement event");
 }
}
'''.replace('METHODS','\n'.join(method(n) for n in ['TrainDecayPrefix','AlignFormationCoupling','PrepareFormation']))
with tempfile.TemporaryDirectory(prefix='train-couple-') as d:
 p=Path(d);(p/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>');(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>');(p/'Program.cs').write_text(code)
 subprocess.run([args.dotnet,'run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
