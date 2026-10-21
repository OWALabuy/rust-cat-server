#!/usr/bin/env python3
"""Execute production reinforcement scheduler with counted placement/spawn doubles."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',Path(__file__).with_name('test-zao-pills-rewards.py'));helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper);member=helper.member
CODE=r'''
using System;using System.Collections.Generic;
struct Vector3{}
static class Time{public static int frameCount;}
class Test {
 class Battle{public string Id="run",Tier="elite",Phase="scientists";public List<ulong>Npcs=new();}class Record{}
 class Ledger{public List<Battle>Battles=new();}Ledger data=new();class Tier{public int Normal=10,Heavy=6;}Dictionary<string,Tier>Tiers=new(){{"elite",new Tier()}};
 class Scheduler{public Queue<Action>jobs=new();public void Once(float delay,Action job){jobs.Enqueue(job);}public void Step(bool next=true){if(next)Time.frameCount++;jobs.Dequeue()();}public void Drain(){int count=10000;while(jobs.Count>0&&count-->0)Step();if(count<=0)throw new Exception("unbounded queue");}}
 Scheduler timer=new();bool ready=true,unsafeSite,failSpawn;int spawned,probes,ended,tankSettlementFrame=-1;bool Ready()=>ready;bool Save()=>true;
 Dictionary<int,int>spawnsPerFrame=new(),probesPerFrame=new();
 void End(Battle b,bool failure,string why){ended++;CloseScientistDeployment(b);data.Battles.Remove(b);}void PrintError(string s){}void Puts(string s){}
 bool TryScientistPoint(ScientistDeployment d,out Vector3 point){point=new Vector3();probes++;probesPerFrame[Time.frameCount]=probesPerFrame.TryGetValue(Time.frameCount,out var count)?count+1:1;return !unsafeSite;}
 void SpawnScientist(Battle b,int index,Vector3 point){if(failSpawn)throw new Exception("native spawn failure");spawned++;b.Npcs.Add((ulong)spawned);spawnsPerFrame[Time.frameCount]=spawnsPerFrame.TryGetValue(Time.frameCount,out var count)?count+1:1;}
 MEMBERS
 static int checks;static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 static void Main(){var p=new Test();var a=new Battle();var b=new Battle();p.data.Battles.Add(a);p.data.Battles.Add(b);p.SpawnScientists(a,new Record());p.SpawnScientists(b,new Record());p.SpawnScientists(a,new Record());Check(p.timer.jobs.Count==2&&p.spawned==0,"one deferred deployment per battle");
 p.timer.Step();p.timer.Step(false);Check(p.spawned==1,"two battles share a single spawn slot in same frame");p.timer.Drain();Check(p.spawned==32&&p.scientistDeployments.Count==0,"two elite tiers retain 16 NPCs each");foreach(var pair in p.spawnsPerFrame)Check(pair.Value<=1,"global one-spawn frame limit");
 p=new Test{unsafeSite=true};a=new Battle();p.data.Battles.Add(a);p.SpawnScientists(a,new Record());p.timer.Step();Check(p.probes<=8&&p.spawned==0,"at most eight safe-position probes per slice");p.timer.Drain();Check(p.probes==16*48&&p.ended==1,"placement attempts retain 48 per NPC and finish without valid landing");foreach(var pair in p.probesPerFrame)Check(pair.Value<=8,"global per-frame placement bound");
 p=new Test();a=new Battle();p.data.Battles.Add(a);p.SpawnScientists(a,new Record());p.timer.Step();p.End(a,false,"cancel");p.timer.Drain();Check(p.spawned==1,"cancelled stale callback never spawns again");
 p=new Test();a=new Battle();p.data.Battles.Add(a);p.SpawnScientists(a,new Record());p.ready=false;p.timer.Drain();Check(p.spawned==0&&p.ended==1,"lost dependency stops queued spawn");
 p=new Test{failSpawn=true};a=new Battle();p.data.Battles.Add(a);p.SpawnScientists(a,new Record());p.timer.Drain();Check(p.spawned==0&&p.ended==1,"native spawn exception does not replay remaining wave");
 p=new Test();a=new Battle();p.data.Battles.Add(a);p.SpawnScientists(a,new Record());p.tankSettlementFrame=Time.frameCount;p.timer.Step(false);Check(p.spawned==0,"reward slice consumes same shared frame slot");p.timer.Drain();Check(p.spawned==16,"deferred reinforcement completes after reward slot");
 Console.WriteLine("PASS: "+checks+" production reinforcement scheduling/budget checks; native navigation/AI remain game acceptance");}
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/TankChallenge.cs').read_text()
    members='\n'.join(member(source,name) for name in ('private sealed class ScientistDeployment','private void CloseScientistDeployment(', 'private void SpawnScientists(', 'private void ContinueScientistDeployment('))
    members+=(ROOT/'src/shared/RewardFrameBudget.cs').read_text()
    members+='\n'+next(line for line in source.splitlines() if 'private readonly Dictionary<Battle, ScientistDeployment>' in line)
    assert '!scientistDeployments.ContainsKey(r.Battle)' in member(source,'private void OnEntityDeath(')
    with tempfile.TemporaryDirectory(prefix='tank-reinforcement-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',members));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)


if __name__=='__main__':main()
