#!/usr/bin/env python3
"""Exercise the production scientist graph adaptation; native AI needs server tests."""
import argparse, runpy, subprocess, tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
member=runpy.run_path(str(ROOT/'tools/test-tank-challenge-state.py'))['member']
STUBS=r'''
using System;using System.Collections.Generic;using System.Linq;
enum AIState{Idle,Chase,MoveToVector3,KillSelf,MountAPC}
namespace ProtoBuf {
 class AIEventData {public int triggerStateContainer;}
 class AIStateContainer {public int id,state,inputMemorySlot;public List<AIEventData> events=new();}
 class AIDesign {public int defaultStateContainer;public List<AIStateContainer> stateContainers=new();}
}
class Container {public int ID;}
class Graph {public Container Chase=new(){ID=43};public Container GetFirstStateContainerOfType(AIState state)=>state==AIState.Chase?Chase:null;}
class Brain {public Graph AIDesign=new();public int Selected=-1;public void SwitchToState(AIState state,int id){Selected=id;}}
class ScientistNPC {public Brain Brain=new();}
class Program {
 static int checks;
 static void Check(bool value,string reason){checks++;if(!value)throw new Exception(reason);}
'''
HARNESS=r'''
 static ProtoBuf.AIStateContainer State(int id,AIState state,params int[] targets)=>new(){id=id,state=(int)state,inputMemorySlot=7,events=targets.Select(t=>new ProtoBuf.AIEventData{triggerStateContainer=t}).ToList()};
 static void Main(){
  var graph=new ProtoBuf.AIDesign{defaultStateContainer=90,stateContainers=new(){State(2,AIState.Idle,43),State(43,AIState.Chase,8),State(8,AIState.MoveToVector3,90,91),State(90,AIState.MountAPC,91),State(91,AIState.KillSelf)}};
  PrepareScientistDesign(graph);
  Check(graph.stateContainers.Count==3,"remove both native self-removal states");
  Check(graph.defaultStateContainer==2,"invalid initial state redirected to safe idle");
  Check(graph.stateContainers.Single(c=>c.id==8).events.All(e=>e.triggerStateContainer==2),"return completion cannot mount or delete reinforcement");
  Check(graph.stateContainers.Single(c=>c.id==43).events.Single().triggerStateContainer==8,"combat graph preserved");
  Check(graph.stateContainers.All(c=>c.inputMemorySlot==7),"native memory bindings preserved");
  Check(graph.stateContainers.SelectMany(c=>c.events).All(e=>graph.stateContainers.Any(c=>c.id==e.triggerStateContainer)),"no dangling event transitions");
  PrepareScientistDesign(graph);Check(graph.stateContainers.Count==3,"retry adaptation is idempotent");
  bool failed=false;try{PrepareScientistDesign(new());}catch(Exception){failed=true;}Check(failed,"unknown design fails safely");
  var npc=new ScientistNPC();SwitchScientistState(npc,AIState.Chase);Check(npc.Brain.Selected==43,"select actual state id rather than assumed six");
  failed=false;try{SwitchScientistState(npc,AIState.MoveToVector3);}catch(Exception){failed=true;}Check(failed&&npc.Brain.Selected==43,"missing state does not call native invalid transition");
  Console.WriteLine($"PASS: {checks} production scientist graph regressions; no native AI simulation.");
 }
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
 source=(ROOT/'src/plugins/TankChallenge.cs').read_text()
 with tempfile.TemporaryDirectory(prefix='tank-ai-') as folder:
  work=Path(folder);(work/'Program.cs').write_text(STUBS+member(source,'PrepareScientistDesign')+member(source,'SwitchScientistState')+HARNESS)
  (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
  (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>')
  subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
