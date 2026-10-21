#!/usr/bin/env python3
"""Exercise actual deferred formation completion with deterministic timer/AI stand-ins."""
import argparse
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--dotnet', default='dotnet')
args = parser.parse_args()
from pathlib import Path
import re, subprocess, tempfile
src=(Path(__file__).resolve().parents[1]/'src/plugins/ArmoredTrainEvent.cs').read_text()
m=re.search(r'        private void CompleteFormation\(',src);a=src.index('{',m.start());i=a+1;depth=1
while depth:
 depth+=(src[i]=='{')-(src[i]=='}');i+=1
method=src[m.start():i]
code=r'''
using System;using System.Linq;using System.Collections.Generic;
class Agent{public bool enabled=true;}class Navigator{public Agent Agent=new();}
class Brain{public object Senses=new(),Events=new(),AIDesign;public Navigator Navigator=new();}
class ScientistNPC{public Brain Brain=new();public string ShortPrefabName="scientist";}
class Timer{public Queue<Action> Calls=new();public void Once(float t,Action a)=>Calls.Enqueue(a);public void Step()=>Calls.Dequeue()();}
class Test{
 enum Phase{Forming,Patrol,Closed}class Run{public string Id="one",Tier="normal";public Phase Phase;public List<int> Enemies=new(){1};}
 class Spec{public string Name="normal";public int BoxCount=2;}class Rules{public static Spec Spec(string s)=>new();}
 Run Current=new();ScientistNPC npc=new();Timer timer=new();double Now,lastTick;bool valid=true,ready=true;int configured,finished,announced;
 object Entity(int i)=>npc;bool CoreReady()=>ready;bool ValidateEntities()=>valid;
 static object DeckAttackContainer(Brain b)=>b?.AIDesign;
 void ConfigureDeckSenses(ScientistNPC n){configured++;}bool Save()=>true;bool SyncCombat()=>true;
 void UpdateMarkers(){}void Puts(string s){}void PrintToChat(string s){announced++;}void PrintError(string s){}
 void Finish(string s){finished++;Current.Phase=Phase.Closed;}
 METHOD
 static void Check(bool b,string s){if(!b)throw new Exception(s);Console.WriteLine("PASS "+s);}
 static void Main(){
 var t=new Test();t.CompleteFormation("one",10,40);
 Check(t.Current.Phase==Phase.Forming&&t.configured==0&&t.timer.Calls.Count==1,"pending native Start keeps preparation, no announcement");
 t.npc.Brain.AIDesign=new();t.Now=.25;t.timer.Step();
 Check(t.Current.Phase==Phase.Patrol&&t.configured==1&&t.announced==1&&!t.npc.Brain.Navigator.Agent.enabled&&t.lastTick==.25,"ready AI configured once before patrol, preparation time excluded");
 t.CompleteFormation("one",10,40);Check(t.configured==1,"duplicate callback ignored");
 t=new Test();t.CompleteFormation("one",10,40);t.Current.Id="two";t.timer.Step();Check(t.finished==0&&t.configured==0&&t.timer.Calls.Count==0,"stale callback cannot affect replacement event");
 t=new Test();t.CompleteFormation("one",10,40);t.Current.Phase=Phase.Closed;t.timer.Step();Check(t.finished==0&&t.timer.Calls.Count==0,"closed event cannot resurrect");
 t=new Test();t.Now=10;t.CompleteFormation("one",10,40);Check(t.finished==1&&t.timer.Calls.Count==0,"deadline cleans unready formation");
 t=new Test();t.CompleteFormation("one",10,0);Check(t.finished==1,"attempt cap bounds retries even if clock moves backwards");
 t=new Test();t.valid=false;t.CompleteFormation("one",10,40);Check(t.finished==1&&t.configured==0,"lost entity prevents patrol");
 t=new Test();t.ready=false;t.CompleteFormation("one",10,40);Check(t.finished==1,"dependency loss prevents patrol");
 }
}
'''.replace('METHOD',method)
with tempfile.TemporaryDirectory(prefix='train-ready-') as d:
 p=Path(d);(p/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>');(p/'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>');(p/'Program.cs').write_text(code)
 subprocess.run([args.dotnet,'run','--project',str(p/'Tests.csproj'),'--verbosity','quiet'],check=True)
