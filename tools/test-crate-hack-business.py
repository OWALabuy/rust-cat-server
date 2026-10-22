#!/usr/bin/env python3
"""Execute four production CanHackCrate callbacks and Oil/Dome activation methods.

Game objects, lookup/zone/dependency helpers, Save and native spawning are doubles.
This verifies callback business rules, not Carbon IL, real disk durability or Unity.
The installed-Harmony contract is validated separately by the compatibility suite.
"""
import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def method(source, signature):
    start = source.index(signature)
    body = source.index('{', start)
    expression = source.find('=>', start, body)
    if expression >= 0:
        return source[start:source.index(';', expression) + 1]
    depth, end = 1, body + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default=shutil.which('dotnet') or '/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    sources = {name: (ROOT / f'src/plugins/{name}.cs').read_text() for name in
               ('OilRigWaves', 'DomeEvent', 'ArmoredTrainEvent', 'ConvoyEvent')}
    oil = sources['OilRigWaves']
    oil_rules = oil.split('// BEGIN PURE EVENT RULES', 1)[1].split('\n', 1)[1].split('// END PURE EVENT RULES', 1)[0]
    dome = sources['DomeEvent']
    program = r'''
using System;using System.Collections.Generic;using System.Linq;
class BasePlayer {public ulong userID=1;public bool IsNpc,Dead,IsConnected=true,In=true;public bool IsDead()=>Dead;}
class Net {public Id ID=new();}class Id {public ulong Value=1;}
class HackableLockedCrate {public Net net=new();public bool Owned=true;}
class Program {
 public static int Checks;
 public static void Check(bool valid,string name){if(!valid)throw new Exception(name);Checks++;Console.WriteLine("PASS "+name);}
 static void Main(){Oil.RunTests();Dome.RunTests();Train.RunTests();Convoy.RunTests();Console.WriteLine($"PASS: {Checks} production crate-hack business checks; Save/native/lookup doubles, no Carbon IL or Unity/disk claim");}
}
class Oil {
 OIL_RULES
 sealed class Layout {public bool Large;public List<int> Crates=Enumerable.Range(0,10).ToList();}
 sealed class Run {public bool Closing;public Progress Progress=new(){Phase=Phase.AwaitingActivation,Consumed=true,ActivationUntil=3000};public ulong MainId=1;public string Tier="easy";public Layout Layout=new();}
 Run Current=new();double Now=100;bool Valid=true,Persist=true;int Created,Markers,Saves,Cancels;List<string> Effects=new();
 Run Claim(HackableLockedCrate crate)=>crate?.Owned==true?Current:null;
 bool MemberIn(Run r,BasePlayer p)=>p!=null&&!p.IsNpc&&p.IsConnected&&!p.IsDead()&&p.userID==1&&p.In;
 void ValidateActivation(Run r,HackableLockedCrate c){if(!Valid)throw new Exception("native/dependency mismatch");}
 bool Save(Run r){Saves++;Effects.Add("save");return Persist;}void CreateCrate(Run r,int point){Created++;Effects.Add("crate");}void CreateMarker(Run r){Markers++;Effects.Add("marker");}void Tell(Run r,string s){}
 void Cancel(Run r,bool fault,string reason){r.Progress.Cancel(fault);Cancels++;}
 OIL_HOOK
 public static void RunTests(){
  var h=new Oil();var member=new BasePlayer();var crate=new HackableLockedCrate();
  Program.Check(h.CanHackCrate(member,new HackableLockedCrate{Owned=false})==null&&h.Saves==0&&h.Created==0,"Oil ordinary crate returns null without effects");
  Program.Check(h.CanHackCrate(member,crate) is false&&h.Created==2&&h.Markers==1&&h.Saves==2&&h.Current.Progress.Phase==Phase.Prepared&&h.Current.Progress.Started==100&&h.Current.Progress.NextWaveAt==160&&h.Effects.SequenceEqual(new[]{"save","crate","crate","marker","save"}),"Oil valid main calls Save before scene creation and always suppresses native hack");
  h.CanHackCrate(member,crate);h.CanHackCrate(new BasePlayer{userID=2},crate);Program.Check(h.Created==2&&h.Markers==1&&h.Saves==2,"Oil duplicate or competing activation cannot create a second scene");
  foreach(var defect in new[]{"outsider","outside","dead","offline","npc","null","non-main","closing","phase","expired","unconsumed","dependency","save"}){
   h=new Oil();member=new BasePlayer();crate=new();if(defect=="outsider")member.userID=2;if(defect=="outside")member.In=false;if(defect=="dead")member.Dead=true;if(defect=="offline")member.IsConnected=false;if(defect=="npc")member.IsNpc=true;if(defect=="null")member=null;if(defect=="non-main")crate.net.ID.Value=2;if(defect=="closing")h.Current.Closing=true;if(defect=="phase")h.Current.Progress.Phase=Phase.AwaitingLoot;if(defect=="expired")h.Now=3000;if(defect=="unconsumed")h.Current.Progress.Consumed=false;if(defect=="dependency")h.Valid=false;if(defect=="save")h.Persist=false;
   Program.Check(h.CanHackCrate(member,crate) is false&&h.Created==0&&h.Markers==0,"Oil rejects "+defect+" without creating reward entities");
  }
 }
}
class Dome {
 enum Kind {InsideBox,TopBox,HeliBox,Heli}enum Phase {Waiting,Helicopter,Looting}
 sealed class Session {public string Id="e";public Phase Phase=Phase.Waiting;public double OpenUntil=3000,AbsentUntil;public List<ulong> Members=new();public ulong Heli;}
 sealed class Claim {public Kind Kind;public string EventId="e";public List<ulong> Members=new();}
 static class Rules { DOME_CLAIM }
 sealed class Settings {public bool Enabled=true;public Layout Layout=new();}sealed class Layout{public string Helicopter="heli";}
 sealed class PatrolHelicopterAI {public string interestZoneOrigin="anchor",destination="target";public void ExitCurrentState(){}}
 sealed class PatrolHelicopter {public Net net=new();public Transform transform=new();public T GetComponent<T>()where T:new()=>new();public void InitializeHealth(float a,float b){}}
 sealed class Transform {public string position="here";}
 Settings settings=new();Session Current=new();bool Deps=true,Persist=true;double Now=100;int Spawns,Flags,Saves,Ends;const string HeliPrefab="heli";
 Dictionary<HackableLockedCrate,Claim> claims=new();
 HackableLockedCrate Box(Kind kind=Kind.InsideBox,string id="e"){var crate=new HackableLockedCrate();claims[crate]=new Claim{Kind=kind,EventId=id};return crate;}
 Claim Find(HackableLockedCrate c)=>c!=null&&claims.TryGetValue(c,out var claim)?claim:null;
 bool DependenciesReady()=>Deps;bool Inside(BasePlayer p)=>p.In;IEnumerable<ulong> Team(ulong id)=>new[]{id,99UL};IEnumerable<Claim> DomeClaims(string id)=>claims.Values.Where(c=>c.EventId==id);void MarkClaim(Claim c){}
 void SetCrate(HackableLockedCrate c,bool unlocked,bool hacking){Flags++;}bool Save(){Saves++;return Persist;}void Finish(bool ok,string reason){Ends++;Current=null;}object Pos(string p)=>p;
 object Spawn(string prefab,object position,Kind kind){Spawns++;return new PatrolHelicopter();}void StartLocalPatrol(PatrolHelicopterAI ai){}void PrintWarning(string s){}void PrintError(string s){}void Say(string s){}void NextTick(Action a){a();}
 DOME_HOOK
 DOME_BEGIN
 public static void RunTests(){
  var h=new Dome();var member=new BasePlayer();var crate=h.Box();Program.Check(h.CanHackCrate(member,crate) is false&&h.Spawns==1&&h.Flags==1&&h.Current.Phase==Phase.Helicopter&&h.Current.Members.SequenceEqual(new[]{1UL,99UL})&&h.claims[crate].Members.SequenceEqual(new[]{1UL,99UL}),"Dome production BeginHack claims and copies fixed team once while suppressing native hack");
  h.CanHackCrate(new BasePlayer{userID=2},crate);Program.Check(h.Spawns==1&&h.Flags==1&&h.Current.Members[0]==1,"Dome repeated competing request cannot respawn helicopter or replace members");
  h=new();Program.Check(h.CanHackCrate(member,new HackableLockedCrate())==null&&h.Spawns==0,"Dome ordinary native crate returns null");
  foreach(var kind in new[]{Kind.TopBox,Kind.HeliBox}){h=new();var result=h.CanHackCrate(member,h.Box(kind));Program.Check((kind==Kind.TopBox?result is false:result==null)&&h.Spawns==0,"Dome native hack boundary for "+kind);}
  foreach(var defect in new[]{"outside","dead","offline","null","disabled","dependency","old-event","expired","already-looting"}){h=new();member=new();crate=h.Box();if(defect=="outside")member.In=false;if(defect=="dead")member.Dead=true;if(defect=="offline")member.IsConnected=false;if(defect=="null")member=null;if(defect=="disabled")h.settings.Enabled=false;if(defect=="dependency")h.Deps=false;if(defect=="old-event")h.claims[crate].EventId="old";if(defect=="expired")h.Now=3000;if(defect=="already-looting")h.Current.Phase=Phase.Looting;
   Program.Check(h.CanHackCrate(member,crate) is false&&h.Spawns==0&&h.Flags==0&&h.Current.Members.Count==0,"Dome rejects "+defect+" before activity spawn");}
  h=new(){Persist=false};Program.Check(h.CanHackCrate(new BasePlayer(),h.Box()) is false&&h.Spawns==0&&h.Ends==1,"Dome failed claim Save cannot spawn helicopter");
 }
}
class Train {
 object Find(HackableLockedCrate e)=>e?.Owned==true?e:null;
 TRAIN_HOOK
 public static void RunTests(){var h=new Train();foreach(var member in new[]{true,false}){var p=new BasePlayer{userID=member?1UL:2UL};Program.Check(h.CanHackCrate(p,new HackableLockedCrate()) is false,"Train activity crate refuses native hacking for "+(member?"member":"outsider"));Program.Check(h.CanHackCrate(p,new HackableLockedCrate{Owned=false})==null,"Train ordinary native crate remains unclaimed for "+(member?"member":"outsider"));}}
}
class Convoy {
 object Find(HackableLockedCrate e)=>e?.Owned==true?e:null;
 CONVOY_HOOK
 public static void RunTests(){var h=new Convoy();foreach(var member in new[]{true,false}){var p=new BasePlayer{userID=member?1UL:2UL};Program.Check(h.CanHackCrate(p,new HackableLockedCrate()) is false,"Convoy activity crate refuses native hacking for "+(member?"member":"outsider"));Program.Check(h.CanHackCrate(p,new HackableLockedCrate{Owned=false})==null,"Convoy ordinary native crate remains unclaimed for "+(member?"member":"outsider"));}}
}
'''
    replacements = {
        'OIL_RULES': oil_rules,
        'OIL_HOOK': method(oil, 'private object CanHackCrate('),
        'DOME_CLAIM': method(dome, 'public static bool Claim('),
        'DOME_HOOK': method(dome, 'private object CanHackCrate('),
        'DOME_BEGIN': method(dome, 'private object BeginHack('),
        'TRAIN_HOOK': method(sources['ArmoredTrainEvent'], 'private object CanHackCrate('),
        'CONVOY_HOOK': method(sources['ConvoyEvent'], 'private object CanHackCrate('),
    }
    for placeholder, content in replacements.items():
        program = program.replace(placeholder, content)
    with tempfile.TemporaryDirectory(prefix='crate-hack-business-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(program)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
