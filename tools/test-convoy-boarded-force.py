#!/usr/bin/env python3
"""Execute the precise production inherited-force guard; model native failed-nav zero separately."""
from pathlib import Path
import re,subprocess,tempfile
root=Path(__file__).resolve().parents[1];src=(root/'src/plugins/ConvoyEvent.cs').read_text()
def method(name):
 m=re.search(r'        private (?:static )?[\w<>?]+ '+name+r'\(',src);i=src.index('{',m.start())+1;d=1
 while d:d+=(src[i]=='{')-(src[i]=='}');i+=1
 return src[m.start():i]
code='''using System;using System.Collections.Generic;
class Network{public ID ID=new();}class ID{public ulong Value=1;}
class BaseEntity{public bool IsDestroyed;public Network net=new();}
class NPCPlayer:BaseEntity{public bool Dead;public BaseEntity Parent;public float Local=1.5f;public bool IsDead()=>Dead;public BaseEntity GetParentEntity()=>Parent;}
class Tests{
 class Run{public string Id="run";public List<ulong> Npcs=new(){1},Cars=new(){2};public HashSet<ulong> Defeated=new();public Dictionary<ulong,ulong> NpcCar=new(){{1,2}};}
 class Record{public string Kind="npc",Event="run";}
 Run Current=new();Dictionary<BaseEntity,Record> records=new();Dictionary<ulong,BaseEntity> entities=new();static Tests instance;
 Record FindExact(BaseEntity e)=>records.TryGetValue(e,out var r)?r:null;BaseEntity Entity(ulong id)=>entities.TryGetValue(id,out var e)?e:null;
 METHODS
 static int count;static void Check(bool b,string s){if(!b)throw new Exception(s);count++;Console.WriteLine("PASS "+s);}
 static void NativeFailedNavForce(NPCPlayer npc){if(BoardedInheritedVelocityPrefix(npc))npc.Local=0;}
 public static void Main(){var h=new Tests();instance=h;var car=new BaseEntity();car.net.ID.Value=2;var npc=new NPCPlayer{Parent=car};h.entities[2]=car;h.records[npc]=new Record();
 Check(!BoardedInheritedVelocityPrefix(npc),"own guard carried by exact assigned car blocks external ground force");NativeFailedNavForce(npc);Check(npc.Local==1.5f,"native failed-nav zero cannot overwrite authored local slot");
 npc.Parent=null;Check(BoardedInheritedVelocityPrefix(npc),"dismounted guard retains normal inherited movement");NativeFailedNavForce(npc);Check(npc.Local==0,"unparented native method remains callable rather than globally patched off");npc.Parent=car;
 npc.Parent=new BaseEntity();Check(BoardedInheritedVelocityPrefix(npc),"wrong parent outside exact attachment scope");npc.Parent=car;
 h.records[npc].Event="other";Check(BoardedInheritedVelocityPrefix(npc),"foreign event NPC untouched");h.records[npc].Event="run";
 h.records[npc].Kind="car";Check(BoardedInheritedVelocityPrefix(npc),"non-NPC registry kind untouched");h.records[npc].Kind="npc";
 h.Current.Npcs.Clear();Check(BoardedInheritedVelocityPrefix(npc),"NPC absent from current roster untouched");h.Current.Npcs.Add(1);
 h.Current.Defeated.Add(1);Check(BoardedInheritedVelocityPrefix(npc),"defeated registry entry untouched");h.Current.Defeated.Clear();
 h.Current.NpcCar.Clear();Check(BoardedInheritedVelocityPrefix(npc),"missing assignment not guessed from parent");h.Current.NpcCar[1]=2;
 h.Current.Cars.Clear();Check(BoardedInheritedVelocityPrefix(npc),"non-event assigned car rejected");h.Current.Cars.Add(2);
 car.IsDestroyed=true;Check(BoardedInheritedVelocityPrefix(npc),"destroyed carrier not protected");car.IsDestroyed=false;
 npc.Dead=true;Check(BoardedInheritedVelocityPrefix(npc),"dead NPC does not acquire new force exception");npc.Dead=false;
 var other=new NPCPlayer{Parent=car};Check(BoardedInheritedVelocityPrefix(other),"unregistered NPC standing on same car untouched");
 h.Current=null;Check(BoardedInheritedVelocityPrefix(npc),"no current run preserves native behavior");instance=null;Check(BoardedInheritedVelocityPrefix(npc),"unloaded plugin preserves native behavior");
 Console.WriteLine("PASS "+count+" production boarded-force scope checks");}
}'''.replace('METHODS',method('IsAssignedBoardedGuard')+'\n'+method('BoardedInheritedVelocityPrefix'))
assert 'typeof(NPCPlayer),"ApplyInheritedVelocity",new[]{typeof(Vector3)}' in src
with tempfile.TemporaryDirectory(prefix='convoy-force-') as d:
 p=Path(d);(p/'Program.cs').write_text(code);(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>');(p/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>')
 subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
