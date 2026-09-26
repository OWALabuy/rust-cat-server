#!/usr/bin/env python3
"""Run ArmoredTrainEvent's production lifecycle and transfer rules without a server."""
import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default=shutil.which('dotnet') or '/tmp/dotnet-portablemini/dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/ArmoredTrainEvent.cs').read_text()
    rules = source.split('// BEGIN TRAIN PURE RULES', 1)[1].split('\n', 1)[1].split('// END TRAIN PURE RULES', 1)[0]
    harness = r'''
using System;
using System.Linq;
using System.Collections.Generic;
public static class Tests {
RULES
    static int checks;
    static void Check(bool ok, string message) { if(!ok) throw new Exception(message); checks++; Console.WriteLine("PASS " + message); }
    static Session Patrol() => new Session { Phase=Phase.Patrol, Enemies=Enumerable.Range(1,8).Select(x=>(ulong)x).ToList(), Crates=new List<ulong>{30,31} };
    public static void Main() {
        var a=Patrol(); var members=new List<ulong>{11,12,12};
        Check(Rules.Claim(a,members),"first hit claims patrol"); members.Add(13);
        Check(a.Members.SequenceEqual(new ulong[]{11,12}),"claim freezes distinct team snapshot");
        Check(!Rules.Claim(a,new ulong[]{20}),"second damage hook on same hit cannot claim again");
        Check(!Rules.Claim(a,new ulong[]{21}),"simultaneous competing claimant cannot replace ownership");
        Check(!Rules.ReturnToPatrol(a,100,false),"first absence starts five minute return timer");
        Check(!Rules.ReturnToPatrol(a,399,false),"absence before five minutes does not release");
        Check(!Rules.ReturnToPatrol(a,400,true) && a.AbsentSince==0,"returning alive member resets timer");
        Rules.ReturnToPatrol(a,500,false); a.PatrolSeconds=210; a.Defeated.Add(1);
        var oldCorpseOwners=a.Members.ToList();
        Check(Rules.ReturnToPatrol(a,800,false),"five minutes absent releases ownership");
        Check(a.Phase==Phase.Patrol && a.Members.Count==0 && a.Defeated.SetEquals(new ulong[]{1}) && a.PatrolSeconds==210,"handoff preserves casualties and cumulative patrol clock");
        Check(Rules.Claim(a,new ulong[]{20}),"new team can claim remaining battle");
        Check(oldCorpseOwners.SequenceEqual(new ulong[]{11,12}),"historical corpse snapshot unaffected by handoff");
        Check(!Rules.Win(a,900),"partial kill cannot unlock two crates");
        a.Defeated=new HashSet<ulong>(a.Enemies);
        Check(!Rules.ReturnToPatrol(a,1200,false),"last kill same tick as timeout cannot reopen empty encounter");
        Check(Rules.Win(a,1200) && a.LootUntil==2400,"complete six NPC plus two turrets unlocks twenty minute looting");
        Check(!Rules.Win(a,1300) && a.LootUntil==2400,"duplicate death neither refills nor extends loot");
        Check(!Rules.ReturnToPatrol(a,999999,false),"loot does not return to patrol");
        var expired=Patrol(); expired.PatrolSeconds=1800;
        Check(!Rules.Claim(expired,new ulong[]{1}),"patrol deadline has precedence over hit");
        var empty=Patrol(); empty.Defeated=new HashSet<ulong>(empty.Enemies);
        Check(!Rules.Claim(empty,new ulong[]{1}),"corrupt/recovered empty patrol cannot be claimed");
        var missing=Patrol(); missing.Enemies.RemoveAt(0);
        Check(!Rules.Claim(missing,new ulong[]{1}),"incomplete formation cannot be claimed");
        var noBoxes=Patrol(); Rules.Claim(noBoxes,new ulong[]{1}); noBoxes.Defeated=new HashSet<ulong>(noBoxes.Enemies); noBoxes.Crates.RemoveAt(0);
        Check(!Rules.Win(noBoxes,1),"missing reward never causes respawn or partial win");
        Check(Rules.Fighter(true,true,true,false,150),"alive connected member at boundary can fight");
        Check(!Rules.Fighter(true,true,true,false,151),"out of zone member cannot fight");
        Check(!Rules.Fighter(false,true,true,false,20),"spectator cannot fight");
        Check(!Rules.Fighter(true,false,true,true,20),"disconnected sleeping member cannot sustain combat");
        Check(!Rules.Fighter(true,true,false,false,20),"dead member cannot sustain combat");
        Check(Rules.CinematicTarget(6,false)==6,"ordinary coupling frame drives locomotive forward");
        Check(Rules.CinematicTarget(6,true)==-6,"reversed coupling frame inverts internal cinematic command");
        Check(-Rules.CinematicTarget(6,true)==6,"native GetTrackSpeedFor inversion yields positive locomotive-relative speed");
        Check(Rules.CinematicTarget(6,false)==-Rules.CinematicTarget(6,true),"coupling-frame change recomputes command after reformation or restore");
        Check(Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,true,.175f,1.797f,false),"observed same-event expected coupling overlap allowed during wagon Spawn only");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,false,"e","e",1,1,true,.175f,1.797f,false),"foreign train or out-of-Spawn scope receives no collision exception");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,false,.175f,1.797f,false),"additional world/player-vehicle blocker keeps native spawn rejection");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,true,.8f,1.797f,false),"outside native coupling distance rejected");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,true,.175f,26,false),"outside native coupling alignment rejected");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,true,.175f,1.797f,true),"nearby real player prevents formation overlap exception");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Patrol,true,"e","e",1,1,true,.175f,1,false),"outside Forming cannot exempt even own coupled train");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","other",1,1,true,.175f,1,false),"other event partner rejected");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,2,true,.175f,1,false),"same-event but non-previous car rejected");
        Check(Rules.SurfacePath(true,true,3,true),"surface mainline accepted from Rails geometry despite aboveGroundSpawn=false");
        Check(!Rules.SurfacePath(false,true,3,false),"underground spline with aboveGroundSpawn=false and no Rails provenance rejected");
        Check(!Rules.SurfacePath(false,true,3,true),"spawn flag alone never substitutes for surface path provenance");
        Check(!Rules.SurfacePath(true,true,3,false),"matching path name cannot admit foreign underground geometry");
        Check(!Rules.SurfacePath(true,false,3,true),"translated copy of surface geometry rejected");
        Check(Rules.Announce(1000,900)==1300,"overdue automatic schedule grants complete five minute warning");
        Check(Rules.Announce(1000,1400)==1400,"future scheduled appearance preserved");
        Check(Rules.Identity("a","a","npc","npc",7,7),"exact same save prefab token identity recovers");
        Check(!Rules.Identity("a","b","npc","npc",7,7),"new wipe ID reuse never binds or deletes");
        Check(!Rules.Identity("a","a","npc","npc",7,8),"same prefab foreign owner token never binds");
        Check(!Rules.Identity("a","a","npc","turret",7,7),"different prefab never binds");
        Check(!Rules.Transfer(false,true,false,false,false,false),"player private item into event container denied");
        Check(!Rules.Transfer(false,true,false,false,false,false),"parentless split item with no supply scope denied");
        Check(Rules.Transfer(false,true,false,false,true,false),"exact server population/supply scope can fill destination");
        Check(!Rules.Transfer(true,false,false,false,false,false),"unauthorized/unknown automation cannot drain event items");
        Check(Rules.Transfer(true,false,false,false,false,true),"authorized player destination can receive loot");
        Check(Rules.Transfer(true,true,true,false,false,false),"same-container rearrangement preserves loot");
        Check(Rules.Transfer(true,true,false,true,false,false),"precisely attributed corpse-to-bag transfer preserves loot");
        Check(!Rules.Transfer(true,true,false,false,true,false),"supply flag cannot launder existing event loot");
        Console.WriteLine($"PASS {checks} production rule checks; movement, hooks and deck accessibility still need staging.");
    }
}
'''.replace('RULES', rules)
    with tempfile.TemporaryDirectory(prefix='armored-train-rules-') as temp:
        path = Path(temp)
        (path / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (path / 'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        (path / 'Program.cs').write_text(harness)
        subprocess.run([args.dotnet, 'run', '--project', str(path / 'Tests.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
