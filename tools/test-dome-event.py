#!/usr/bin/env python3
"""Execute DomeEvent's actual pure lifecycle rules, without Rust or a running server."""
import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--dotnet', default=shutil.which('dotnet') or '/tmp/dotnet-portablemini/dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/DomeEvent.cs').read_text()
    rules = source.split('// BEGIN DOME PURE RULES', 1)[1].split('\n', 1)[1].split('// END DOME PURE RULES', 1)[0]
    initialization = source.split('// BEGIN LOCAL FLIGHT INITIALIZATION', 1)[1].split('// END LOCAL FLIGHT INITIALIZATION', 1)[0]
    spawn = source.split('private BaseEntity Spawn(', 1)[1].split('private static bool CardOk', 1)[0]
    assert spawn.index('PrepareLocalFlight(') < spawn.index('e.Spawn();'), 'Interest zone must be set BEFORE native ServerInit'
    harness = r'''
using System;
using System.Linq;
using System.Collections.Generic;
public static class TestScope {
RULES
INITIALIZATION
    private struct Vector3 { public float x,y,z; public Vector3(float a,float b,float c) {x=a;y=b;z=c;} }
    private sealed class PatrolHelicopterAI { public bool hasInterestZone; public Vector3 interestZoneOrigin; }
    static int checks;
    static void Check(bool condition, string name) { if(!condition) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    static Session Waiting(double deadline=3000) => new Session { Id="test",Phase=Phase.Waiting,OpenUntil=deadline };
    static Session Ready() => new Session { Id="test",Phase=Phase.Scientists,Npcs=Enumerable.Range(1,4).Select(x=>(ulong)x).ToList(),DefeatedNpcs=Enumerable.Range(1,4).Select(x=>(ulong)x).ToList() };
    public static void Main() {
        Check(Rules.NextOpening(100,0)==1900,"random interval lower bound thirty minutes");
        Check(Rules.NextOpening(100,1)==3700,"random interval upper bound sixty minutes");
        Check(Rules.NextOpening(100,0.5)==2800,"random interval midpoint forty-five minutes");
        Check(Rules.NextOpening(100,-1)==1900 && Rules.NextOpening(100,2)==3700,"out-of-range samples cannot escape interval");
        var fresh = new PatrolHelicopterAI();
        var anchor = new Vector3(1,100,2);
        Check(!fresh.hasInterestZone,"fresh native AI would take offshore initialization branch");
        PrepareLocalFlight(fresh,anchor);
        Check(fresh.hasInterestZone,"production pre-spawn initialization disables native offshore branch");
        Check(fresh.interestZoneOrigin.Equals(anchor),"production pre-spawn initialization binds local anchor");
        bool rejected=false; try {PrepareLocalFlight(null,anchor);} catch(Exception) {rejected=true;}
        Check(rejected,"missing pre-spawn AI fails closed");
        foreach (var v in new[] { new float[]{5000,-100,4000}, new float[]{0,0,0}, new float[]{80,60,0}, new float[]{-5000,5000,1000} }) {
            var f=Rules.FlightOffset(v[0],v[1],v[2],150,24);
            Check(f[1]>=44 && f[1]<=80,"flight target clears Dome roof");
            Check(Math.Sqrt(f[0]*f[0]+f[2]*f[2])<=90.001,"inner flight disk leaves turn margin");
            Check(Math.Sqrt(f[0]*f[0]+f[1]*f[1]+f[2]*f[2])<140,"flight target remains inside original sphere");
        }
        var bad=Rules.FlightOffset(float.NaN,0,0,150,24);
        Check(bad[0]==0 && bad[1]==44 && bad[2]==0,"invalid target returns safe air anchor");
        var kept=Rules.FlightOffset(80,60,0,150,24);
        Check(kept.SequenceEqual(new float[]{80,60,0}),"safe target remains unchanged");
        Check(!Rules.LayoutPermitted(false,false),"unverified layout blocked by default");
        Check(Rules.LayoutPermitted(false,true),"explicit test mode accepts unverified layout");
        Check(Rules.LayoutPermitted(true,false),"verified layout needs no test mode");
        Check(Rules.LayoutPermitted(true,true),"verified layout remains accepted in test mode");
        Check(Rules.ValidScientistLayout(0,0,2,2),"confirmed four rooftop layout accepted");
        Check(!Rules.ValidScientistLayout(6,2,2,2),"old twelve-scientist layout rejected");
        Check(!Rules.ValidScientistLayout(0,0,4,0),"four ordinary NPCs cannot replace confirmed mixed group");
        Check(!Rules.ValidScientistLayout(0,0,2,1),"missing heavy position rejected");
        var late=Waiting();
        Check(Rules.Claim(late,2999,new ulong[]{1,2,2}),"late recognition succeeds before opening deadline");
        Check(late.Members.SequenceEqual(new ulong[]{1,2}),"all original teammates locked uniquely");
        Check(!Rules.Expired(late,3000,true),"old opening deadline cannot cancel newly claimed fight");
        Check(!Rules.Claim(late,3000,new ulong[]{3}),"second claimant cannot replace fixed team");
        Check(!Rules.Claim(Waiting(),3000,new ulong[]{1}),"claim at expired opening denied");
        Check(!Rules.Claim(Waiting(),20,new ulong[0]),"empty claim denied");
        var members=new List<ulong>{1,2};var fixedTeam=Waiting();Rules.Claim(fixedTeam,1,members);members.Add(3);
        Check(!fixedTeam.Members.Contains(3),"later external team mutation cannot add member");
        var single=Waiting();Check(Rules.Claim(single,0,new ulong[]{7}),"solo can start");
        Check(!Rules.Expired(single,100000,true),"living in-area member has no absolute fight timeout");
        Check(single.AbsentUntil==0,"one teammate alive pauses even if another died");
        Check(!Rules.Expired(single,100001,false) && single.AbsentUntil==103001,"last death/disconnect starts full 50 minutes");
        Check(!Rules.Expired(single,101000,true) && single.AbsentUntil==0,"return resets and pauses absence budget");
        Check(!Rules.Expired(single,102000,false) && single.AbsentUntil==105000,"next departure gets fresh 50 minutes");
        Check(Rules.Expired(single,105000,false),"absence expiry cancels eligibility");
        Check(!Rules.HeliComplete(single,3) && single.Phase==Phase.Helicopter,"partial helicopter boxes do not advance");
        Check(Rules.HeliComplete(single,4),"exact four boxes advance once");
        Check(!Rules.HeliComplete(single,4),"duplicate helicopter completion ignored");
        Check(!Rules.BeginSettlement(single),"unspawned scientists do not complete");
        var missing=Ready();missing.DefeatedNpcs.RemoveAt(0);Check(!Rules.BeginSettlement(missing),"one remaining scientist locks final boxes");
        var duplicate=Ready();duplicate.DefeatedNpcs[3]=1;Check(!Rules.BeginSettlement(duplicate),"duplicate death callback cannot replace missing kill");
        var done=Ready();Check(Rules.BeginSettlement(done),"all four valid defeats reserve settlement");
        Check(!Rules.BeginSettlement(done),"duplicate victory cannot spawn another top crate");
        Check(!Rules.CommitSettlement(done,100),"missing top crate/cards cannot commit");
        done.TopBox=999;Check(!Rules.CommitSettlement(done,100),"unfinalized cards cannot unlock");
        done.CardsFinalized=true;done.HeliBoxes=new List<ulong>{11,12,13,14};
        Check(Rules.CommitSettlement(done,100) && done.LootUntil==1300,"one victory starts twenty minute loot window");
        Check(!Rules.CommitSettlement(done,101) && done.LootUntil==1300,"duplicate commit neither refills nor extends");
        Check(Rules.Expired(done,1300,true),"loot deadline not paused by presence");
        Check(!Rules.CanEndEmpty(done,true,true,3),"remaining heli box prevents early end");
        Check(!Rules.CanEndEmpty(done,true,false,4),"remaining final box prevents early end");
        Check(Rules.CanEndEmpty(done,true,true,4),"all six boxes empty can end without corpse or debris requirement");
        Check(!Rules.CancelUnfinished(done),"restart never re-settles an already won session");
        var interrupted=Ready();Rules.BeginSettlement(interrupted);
        Check(Rules.CancelUnfinished(interrupted) && interrupted.Phase==Phase.Cancelled,"restart during settlement cancels unfinished combat");
        interrupted.TopBox=999;interrupted.CardsFinalized=true;
        Check(!Rules.CommitSettlement(interrupted,200) && !Rules.BeginSettlement(interrupted),"late callbacks after cancellation cannot award");
        Check(!Rules.CancelUnfinished(interrupted),"duplicate cancellation harmless");
        Check(!Rules.MayOpenNext(false,10000,0,null),"offline server does not generate");
        Check(Rules.MayOpenNext(true,10000,0,interrupted),"first online player can open one overdue event");
        Check(!Rules.MayOpenNext(true,10000,0,Waiting()),"active event prevents catch-up duplicates");
        Check(!Rules.MayOpenNext(true,100,100+Rules.MinIntervalSeconds,interrupted),"minimum waiting period after actual finish respected");
        Check(Rules.SameIdentity("wipe-a","wipe-a","crate","crate",99,99),"same map and token match can bind");
        Check(!Rules.SameIdentity("wipe-a","wipe-b","crate","crate",99,99),"new save with reused ID and prefab cannot bind/delete");
        Check(!Rules.SameIdentity("wipe-a","wipe-a","crate","crate",99,100),"same save with reused identity cannot bind");
        Check(!Rules.SameIdentity("wipe-a","wipe-a","crate","other",99,99),"wrong prefab cannot bind");
        Check(!Rules.SameIdentity("wipe-a","wipe-a","crate","crate",0,0),"legacy missing owner token fails closed");
        Check(!Rules.BoundaryExpired(101,100),"ordinary turn across boundary is not instant failure");
        Check(Rules.BoundaryExpired(130,100),"failed bounded return eventually cancels without respawning");
        Check(!Rules.NeedsRewardDependencies(Phase.Looting),"card/loot module reload cannot cancel finalized loot stage");
        Check(Rules.NeedsRewardDependencies(Phase.Settling),"uncommitted settlement still requires reward module");
        Check(Rules.MayFight(true,true,true,false,true),"living claimant inside may fight");
        Check(!Rules.MayFight(true,true,true,false,false),"claimant outside cannot damage enemies or sustain timer");
        Check(!Rules.MayFight(false,true,true,false,true),"spectator inside cannot fight or sustain timer");
        Check(!Rules.MayFight(true,true,false,false,true),"dead claimant cannot sustain timer");
        Check(!Rules.MayFight(true,false,true,true,true),"sleeping disconnected claimant cannot sustain timer");
        Console.WriteLine($"PASS: {checks} actual DomeEvent lifecycle assertions; no game load.");
    }
}
'''.replace('RULES', rules).replace('INITIALIZATION', initialization)
    with tempfile.TemporaryDirectory(prefix='dome-rules-') as temp:
        path = Path(temp)
        (path / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        (path / 'Program.cs').write_text(harness)
        subprocess.run([args.dotnet, 'run', '--project', str(path / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
