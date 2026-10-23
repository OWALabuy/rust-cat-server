#!/usr/bin/env python3
"""Production participant presence paths and installed native ID lookup metadata; no game execution."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape
ROOT=Path(__file__).resolve().parents[1]
def member(source,name):
 match=re.search(r'^        private [^\n]+\b'+name+r'\(',source,re.M)
 if not match:raise ValueError(name)
 start=match.start();brace=source.index('{',start);arrow=source.find('=>',start,brace)
 if arrow>=0:return source[start:source.index(';',arrow)+1]
 depth=1;end=brace+1
 while depth:
  depth+=(source[end]=='{')-(source[end]=='}');end+=1
 return source[start:end]
CODE=r'''
using System;using System.Collections;using System.Collections.Generic;using System.Linq;using Mono.Cecil;using Mono.Cecil.Cil;
struct Vector3{public float x;public static float Distance(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x);}
class Transform{public Vector3 position;}
class BasePlayer{public ulong userID;public bool IsNpc,IsConnected=true,Dead,Sleeping,InZone;public bool IsDead()=>Dead;public bool IsSleeping()=>Sleeping;public Transform transform=new();public static Dictionary<ulong,BasePlayer> Active=new();public static int Lookups;public static BasePlayer FindByID(ulong id){Lookups++;return Active.TryGetValue(id,out var p)?p:null;}public static IEnumerable<BasePlayer> activePlayerList=>throw new Exception("all-player traversal forbidden");}
enum Phase{Battle}class Run{public string Id="run";public Phase Phase=Phase.Battle;public List<ulong> Members=new(){3,14,22,49};}
class ZonePlugin{public int Queries;public Action DuringQuery;public object Call(string n,params object[] args){Queries++;DuringQuery?.Invoke();return ((BasePlayer)args[1]).InZone;}}
class Dome{
 public Run Current=new();bool domeRecovering;public ZonePlugin ZoneManager=new();
 DOME
 public bool Check()=>HasPresentFighter();public bool One(BasePlayer p)=>Fighter(p);
}
class Train{
 public Run Current=new();Vector3 Center;static class Rules{public static bool Fighter(bool member,bool online,bool alive,bool sleeping,float distance)=>member&&online&&alive&&!sleeping&&distance<=150;}
 TRAIN
 public bool Check()=>HasPresentFighter();
}
class Convoy{
 public Run Current=new();bool cleaning;bool healthy=true;Vector3 center;
 CONVOY
 public bool Check()=>HasPresentFighter();
}
class Test{
 static int checks;static void Check(bool yes,string why){checks++;if(!yes)throw new Exception(why);}
 static void Seed(){BasePlayer.Active.Clear();for(ulong id=1;id<=100000;id++)BasePlayer.Active[id]=new(){userID=id,transform=new(){position=new Vector3{x=10000}}};}
 static void Verify(Func<bool> present,Run run,Action<bool> setRecovery=null){
 BasePlayer.Lookups=0;Check(!present()&&BasePlayer.Lookups==4,"100000 unrelated online players require only four exact member lookups");var member=BasePlayer.Active[3];member.transform.position=new Vector3{x=0};member.InZone=true;BasePlayer.Lookups=0;Check(present()&&BasePlayer.Lookups==1,"first eligible current member short-circuits presence");member.Dead=true;Check(!present(),"dead member does not keep the event active");member.Dead=false;member.IsConnected=false;Check(!present(),"disconnected member does not keep the event active");member.IsConnected=true;BasePlayer.Active.Remove(3);Check(!present(),"native active lookup excludes a sleeping or absent body");var replacement=new BasePlayer{userID=3,InZone=true};BasePlayer.Active.Add(3,replacement);Check(present(),"native same-ID replacement is read fresh without an old entity cache");run.Members.Clear();BasePlayer.Lookups=0;Check(!present()&&BasePlayer.Lookups==0,"empty current membership performs zero native lookups");}
 static void Main(string[] args){
 using(var module=ModuleDefinition.ReadModule(args[0])){
 var type=module.Types.Single(t=>t.Name=="BasePlayer");foreach(string name in new[]{"FindByID","FindSleeping"}){var method=type.Methods.Single(m=>m.Name==name&&m.Parameters.Count==1&&m.Parameters[0].ParameterType.FullName=="System.UInt64");string expected=name=="FindByID"?"activePlayerLookup":"sleepingPlayerLookup";Check(method.Body.Instructions.Any(i=>i.OpCode==OpCodes.Ldsfld&&i.Operand is FieldReference f&&f.Name==expected&&f.FieldType.FullName.StartsWith("System.Collections.Generic.Dictionary`2")),"installed "+name+" reads its precise native player dictionary");Check(method.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.Name=="TryGetValue"&&m.DeclaringType.FullName.StartsWith("System.Collections.Generic.Dictionary`2"))&&!method.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.Name=="GetEnumerator"),"installed "+name+" performs a dictionary lookup without enumerating players");}}
 Seed();var dome=new Dome();Verify(dome.Check,dome.Current);Seed();var train=new Train();Verify(train.Check,train.Current);Seed();var convoy=new Convoy();Verify(convoy.Check,convoy.Current);
 dome=new Dome();dome.Current.Members=new(){3};dome.ZoneManager.Queries=0;for(ulong id=1000;id<11000;id++)Check(!dome.One(BasePlayer.Active[id]),"unrelated caller is not an eligible Dome fighter");Check(dome.ZoneManager.Queries==0,"10000 unrelated Dome checks perform zero external zone queries");var participant=BasePlayer.Active[3];participant.IsConnected=false;dome.One(participant);participant.IsConnected=true;participant.Dead=true;dome.One(participant);participant.Dead=false;participant.Sleeping=true;dome.One(participant);participant.Sleeping=false;Check(dome.ZoneManager.Queries==0,"offline/dead/sleeping Dome members are filtered before querying ZoneManager");participant.InZone=true;dome.ZoneManager.DuringQuery=()=>dome.Current=new Run();Check(!dome.Check(),"external zone callback replacing the current event cannot confirm the old event's presence");
 Console.WriteLine("PASS: "+checks+" production encounter presence checks; 100000 online entries and installed dictionary IL; no native game calls.");}
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();program=CODE
 for name,token in [('DomeEvent','DOME'),('ArmoredTrainEvent','TRAIN'),('ConvoyEvent','CONVOY')]:
  source=(ROOT/'src/plugins'/f'{name}.cs').read_text();pieces=[member(source,'Fighter'),member(source,'HasPresentFighter')]
  if name=='DomeEvent':pieces.extend(member(source,n)for n in ['Inside','Member','ZoneId'])
  program=program.replace(' '+token,'\n'.join(pieces))
 with tempfile.TemporaryDirectory(prefix='event-presence-')as directory:
  work=Path(directory);(work/'Program.cs').write_text(program);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');cecil=escape(str(ROOT/'RustDedicated_Data/Managed/Mono.Cecil.dll'));(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Mono.Cecil"><HintPath>{cecil}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(ROOT/'RustDedicated_Data/Managed/Assembly-CSharp.dll')],check=True)
if __name__=='__main__':main()
