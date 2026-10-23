#!/usr/bin/env python3
"""Production four-guard deployment scheduler with frame/native doubles, no runtime load."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('members', ROOT / 'tools/test-zao-pills-rewards.py')
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
CODE = r'''
using System;using System.Linq;using System.Collections.Generic;
static class Time{public static int frameCount;}
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}}
class BaseNavigator{public enum NavigationSpeed{Normal}public object Agent=new();public bool Valid=true;public int Calls;public int SlowMs;public bool SetDestination(Vector3 v,NavigationSpeed s){Native.Step();Calls++;if(SlowMs>0)System.Threading.Thread.Sleep(SlowMs);return Valid;}}
class Brain{public BaseNavigator Navigator=new();}class Transform{public Vector3 position;}
class Net{public ID ID=new();}class ID{public ulong Value;}
class BaseEntity{public bool IsDestroyed;public Net net=new();public ulong OwnerID=7;public string PrefabName="npc";public Transform transform=new();public static bool operator ==(BaseEntity a,BaseEntity b){bool an=ReferenceEquals(a,null)||a.IsDestroyed,bn=ReferenceEquals(b,null)||b.IsDestroyed;return an&&bn||!an&&!bn&&ReferenceEquals(a,b);}public static bool operator !=(BaseEntity a,BaseEntity b)=>!(a==b);public override bool Equals(object o)=>ReferenceEquals(this,o);public override int GetHashCode()=>base.GetHashCode();}
class ScientistNPC:BaseEntity{public Brain Brain=new();}
static class Native{public static Dictionary<int,int> Steps=new();public static void Step(){Steps.TryGetValue(Time.frameCount,out int n);Steps[Time.frameCount]=n+1;}}
class Timer{public Queue<Action> Queue=new();public void Once(float delay,Action action){Queue.Enqueue(action);}public void Run(bool advance=true){if(advance)Time.frameCount++;int count=Queue.Count;for(int i=0;i<count;i++)Queue.Dequeue()();}public void Drain(){int n=0;while(Queue.Count>0&&n++<100)Run();if(Queue.Count>0)throw new Exception("unbounded work");}}
class Test{
 sealed class Point{public float X,Y,Z;}sealed class Layout{public List<Point> GroundNormal=new(),GroundHeavy=new(),TopNormal=new(){new Point{X=1},new Point{X=2}},TopHeavy=new(){new Point{X=3},new Point{X=4}};}sealed class Settings{public Layout Layout=new();public string NormalScientistPrefab="normal",HeavyScientistPrefab="heavy";}
 sealed class Claim{public ulong Id,Token=7;public string EventId;public Kind Kind;public bool Killed;}enum Kind{Npc}
 sealed class Ledger{public Session Current=new(){Id="scene",Phase=Phase.Scientists};public Dictionary<ulong,Claim> Entities=new();}
 sealed class DomeContext{public Session Run;public string World,Epoch;}string world="world",epoch="epoch";bool DomeWorldMatches()=>true;DomeContext CaptureDomeContext()=>new(){Run=Current,World=world,Epoch=epoch};bool DomeContextMatches(DomeContext c)=>!unloading&&ReferenceEquals(Current,c.Run)&&world==c.World&&epoch==c.Epoch&&!Rules.Terminal(Current.Phase);void RequireDomeContext(DomeContext c){if(!DomeContextMatches(c))throw new Exception("context changed");}
 Settings settings=new();Ledger ledger=new();Session Current=>ledger.Current;Timer timer=new();bool unloading,generatingNpcs,Ready=true,SaveOk=true,ThrowSpawn,WrongType;int Spawns,Finishes,Notices,Errors;ulong nextId;List<ScientistNPC> actors=new();List<string> prefabs=new();
 bool DependenciesReady()=>Ready;bool Save()=>SaveOk;void PrintError(string message){Errors++;}void Say(string text){Notices++;}void Finish(bool completed,string reason){Finishes++;Current.Phase=Phase.Cancelled;StopScientistDeployment();}Vector3 Pos(Point point)=>new(point.X,point.Y,point.Z);
 Claim Find(BaseEntity e)=>e==null||!ledger.Entities.TryGetValue(e.net.ID.Value,out var c)||c.Token!=e.OwnerID?null:c;
 BaseEntity Spawn(string prefab,Vector3 position,Kind kind){Native.Step();Spawns++;if(ThrowSpawn)throw new Exception("spawn failure");if(WrongType)return new BaseEntity();var n=new ScientistNPC();n.net.ID.Value=++nextId;n.transform.position=position;actors.Add(n);prefabs.Add(prefab);ledger.Entities[n.net.ID.Value]=new Claim{Id=n.net.ID.Value,EventId=Current.Id,Kind=kind};return n;}
 MEMBERS
 static int checks;static void Check(bool yes,string name){if(!yes)throw new Exception(name);checks++;}
 static Test Fresh(){Time.frameCount++;Native.Steps.Clear();return new Test();}
 public static void Main(){var p=Fresh();p.SpawnScientists();p.SpawnScientists();Check(p.generatingNpcs&&p.Spawns==0&&p.timer.Queue.Count==1&&p.scientistDeployment.Plans.Count==4,"admission freezes exactly four plans and coalesces duplicate requests without native work");p.settings.Layout.TopNormal[0].X=999;p.timer.Run();Check(p.Spawns==1&&p.Current.Npcs.Count==1&&p.actors[0].transform.position.x==1&&p.actors[0].Brain.Navigator.Calls==0,"first frame spawns one guard using frozen geometry and defers native navigation");for(int i=0;i<20;i++)p.timer.Run(false);Check(p.Spawns==1&&p.actors[0].Brain.Navigator.Calls==0&&p.timer.Queue.Count==1,"same-frame timer reentry cannot consume another work slot or multiply pending callbacks");p.timer.Drain();Check(p.Spawns==4&&p.actors.Sum(n=>n.Brain.Navigator.Calls)==4&&p.Notices==1&&!p.generatingNpcs&&p.scientistDeployment==null&&Native.Steps.Values.All(n=>n==1),"all four guards spawn/init in separate shared frames and finish once");Check(p.prefabs.SequenceEqual(new[]{"normal","normal","heavy","heavy"}),"confirmed rooftop two-normal/two-heavy order is preserved");p.SpawnScientists();Check(p.Spawns==4&&p.timer.Queue.Count==0,"completed roster cannot be respawned by a duplicate callback");
 p=Fresh();p.SpawnScientists();Time.frameCount++;Check(RewardFrameBudget.TryTake(Time.frameCount),"another plugin reserves current global frame");p.timer.Run(false);Check(p.Spawns==0&&p.timer.Queue.Count==1,"Dome yields to a shared slot already used by another plugin");p.timer.Drain();Check(p.Spawns==4,"deferred deployment resumes in later frames");
 p=Fresh();p.SpawnScientists();p.Ready=false;p.timer.Drain();Check(p.Spawns==0&&p.Finishes==1&&!p.generatingNpcs,"dependency failure before first step cancels without spawning");
 p=Fresh();p.SpawnScientists();p.timer.Run();p.Ready=false;p.timer.Drain();Check(p.Spawns==1&&p.Finishes==1&&p.Notices==0,"dependency loss after partial spawn stops remaining work through existing cancellation");
 p=Fresh();p.SpawnScientists();p.timer.Run();p.SaveOk=false;p.timer.Run();Check(p.Spawns==1&&p.Finishes==0,"already persisted roster can finish its pending initialization before next spawn commit");p.timer.Drain();
 // Failure on the next spawn commit must stop before the remaining plans.
 Check(p.Finishes==1&&p.Spawns==2&&p.Notices==0,"roster persistence failure invokes cancellation and stops the queue");
 p=Fresh();p.ThrowSpawn=true;p.SpawnScientists();p.timer.Drain();Check(p.Spawns==1&&p.Finishes==1&&!p.generatingNpcs,"native spawn exception cancels once");p=Fresh();p.WrongType=true;p.SpawnScientists();p.timer.Drain();Check(p.Spawns==1&&p.Finishes==1,"wrong native prefab type cancels");
 p=Fresh();p.SpawnScientists();p.timer.Run();p.actors[0].Brain.Navigator.Agent=null;p.timer.Drain();Check(p.Spawns==1&&p.Finishes==1,"missing native navigation never spawns the rest of the wave");
 p=Fresh();p.SpawnScientists();p.timer.Run();p.actors[0].Brain.Navigator.Valid=false;p.timer.Drain();Check(p.Spawns==1&&p.Finishes==1,"unusable navigation point fails closed");
 p=Fresh();p.SpawnScientists();p.timer.Run();p.actors[0].OwnerID=99;p.timer.Drain();Check(p.Spawns==1&&p.Finishes==1,"native identity change cannot initialize a replacement entity");
 p=Fresh();p.SpawnScientists();while(p.timer.Queue.Count>0){p.timer.Run();foreach(var n in p.actors){p.ledger.Entities[n.net.ID.Value].Killed=true;if(!p.Current.DefeatedNpcs.Contains(n.net.ID.Value))p.Current.DefeatedNpcs.Add(n.net.ID.Value);n.IsDestroyed=true;}}Check(p.Spawns==4&&p.Finishes==0&&p.actors.Sum(n=>n.Brain.Navigator.Calls)==0,"authorized early kills including Unity-null destroyed guards never respawn a plan");
 p=Fresh();p.SpawnScientists();p.timer.Run();p.actors[0].IsDestroyed=true;p.ledger.Entities[1].Killed=true;p.timer.Drain();Check(p.Spawns==1&&p.Finishes==1,"unproven disappearance cannot count as an authorized early kill");
 p=Fresh();p.SpawnScientists();p.timer.Run();p.Current.Phase=Phase.Settling;p.timer.Drain();Check(p.Spawns==1&&p.Finishes==0&&!p.generatingNpcs,"legitimate phase transition stops pending work without canceling settlement");
 p=Fresh();p.SpawnScientists();var old=p.scientistDeployment;p.StopScientistDeployment();p.Current.Id="new-scene";p.SpawnScientists();p.ContinueScientists(old);p.timer.Drain();Check(p.Spawns==4&&p.Notices==1&&p.Finishes==0,"late old-generation callback cannot reset or cancel a new deployment");
 p=Fresh();p.SpawnScientists();p.unloading=true;p.StopScientistDeployment();p.timer.Drain();Check(p.Spawns==0&&p.Notices==0&&p.timer.Queue.Count==0,"unload retires queued work");
 p=Fresh();p.settings.Layout.TopHeavy.RemoveAt(0);bool failed=false;try{p.SpawnScientists();}catch{failed=true;}Check(failed&&p.Spawns==0&&p.timer.Queue.Count==0&&!p.generatingNpcs,"invalid layout rejected before queue admission");
 p=Fresh();p.SpawnScientists();p.timer.Run();p.actors[0].Brain.Navigator.SlowMs=5;p.timer.Run();Check(p.maxScientistSliceMs>=4&&Native.Steps.Values.All(n=>n==1),"non-preemptible slow native unit is measured and consumes only its own frame slot");p.timer.Drain();
 Console.WriteLine("PASS: "+checks+" production Dome scientist shared-frame/generation/native-order/failure checks; native APIs are doubles");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/DomeEvent.cs').read_text()
    spawn = helper.member(source, 'private BaseEntity Spawn(')
    assert spawn.index('e.Spawn();') < spawn.index('Event closed during entity spawn') < spawn.index('return e;')
    assert '"CancelEventCrate", box, c.EventId' in spawn
    members = source.split('// BEGIN DOME PURE RULES')[1].split('\n', 1)[1].split('// END DOME PURE RULES')[0]
    members += helper.member(source, 'private void SpawnScientists(')
    members += source.split('// BEGIN DOME SCIENTIST WORK')[1].split('\n', 1)[1].split('// END DOME SCIENTIST WORK')[0]
    members += (ROOT / 'src/shared/RewardFrameBudget.cs').read_text()
    with tempfile.TemporaryDirectory(prefix='dome-scientist-budget-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(CODE.replace(' MEMBERS', members))
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414</NoWarn></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
