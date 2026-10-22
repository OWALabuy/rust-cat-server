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
    static Session Patrol(string tier="normal") { var t=Rules.Spec(tier); return new Session {Tier=tier,Phase=Phase.Patrol,
        Enemies=Enumerable.Range(1,t.EnemyCount).Select(x=>(ulong)x).ToList(), Bosses=Enumerable.Range(100,t.BossCount).Select(x=>(ulong)x).ToList(),
        Crates=Enumerable.Range(1000,t.BoxCount).Select(x=>(ulong)x).ToList()}; }
    public static void Main() {
        var keys=new[]{"normal","elite","heavy","hell"};
        var expectedNpcs=new[]{6,12,18,24}; var expectedCars=new[]{2,3,4,6}; var expectedTurrets=new[]{2,2,2,4};
        var expectedBoxes=new[]{2,3,4,6}; var expectedBosses=new[]{0,0,2,4};
        for(int n=0;n<4;n++) {
            var t=Rules.Spec(keys[n]);
            Check(t.NpcCount==expectedNpcs[n] && t.Roles.Length==expectedCars[n] && t.Turrets.Sum()==expectedTurrets[n] && t.BoxCount==expectedBoxes[n] && t.BossCount==expectedBosses[n],"confirmed dynamic formation "+keys[n]);
            Check(t.Roles.Select((role,i)=>role!="tank" || t.Normal[i]+t.Heavy[i]+t.Crates[i]+t.Turrets[i]==0).All(x=>x),"tank-only deck carries no extra NPC/cargo/turret "+keys[n]);
            Check(t.Normal.Zip(t.Heavy,(x,y)=>x+y).All(x=>x<=6),"each guard/cargo deck fits configured six candidate slots "+keys[n]);
            var guns=Enumerable.Range(0,t.Heavy.Sum()).Select(Rules.HeavyWeapon).ToArray();
            Check(guns.Count(x=>x=="lmg.m249")==t.Heavy.Sum()/2 && guns.Count(x=>x=="flamethrower")==t.Heavy.Sum()/4 && guns.Count(x=>x=="shotgun.spas12")==t.Heavy.Sum()/4,"heavy weapons keep 2:1:1 composition "+keys[n]);
        }
        var draws=Enumerable.Range(0,100).Select(x=>Rules.SelectTier(x+.5f)).ToArray();
        Check(keys.Select(k=>draws.Count(x=>x==k)).SequenceEqual(new[]{50,30,15,5}),"weighted tier selection is exactly 50/30/15/5 bins");
        Check(Rules.SelectTier(50)=="elite" && Rules.SelectTier(80)=="heavy" && Rules.SelectTier(95)=="hell","tier boundary values choose the next bucket");
        var bossRun=Patrol("heavy"); Rules.Claim(bossRun,new ulong[]{5}); bossRun.Defeated=new HashSet<ulong>(bossRun.Enemies);
        Check(!Rules.BeginSettlement(bossRun,true),"local NPC/turret clear cannot bypass living Bosses");
        Rules.ReturnToPatrol(bossRun,10,false);
        Check(Rules.ReturnToPatrol(bossRun,310,false),"Boss-only remaining encounter can release and be handed off");
        Check(Rules.Claim(bossRun,new ulong[]{6}) && bossRun.Defeated.Count==20,"handoff preserves all previous local kills");
        bossRun.DefeatedBosses=new HashSet<ulong>(bossRun.Bosses);
        Check(!Rules.BeginSettlement(bossRun,false),"companion completion denial keeps main crates locked");
        Check(Rules.BeginSettlement(bossRun,true) && !Rules.BeginSettlement(bossRun,true),"dynamic full clear reserves once");
        Check(!Rules.Win(bossRun,400),"rare reward failure cannot falsely complete a high-tier encounter");
        bossRun.RewardGranted=true;
        Check(!Rules.Win(bossRun,400),"Boss box extension must commit before unlocking main reward");
        bossRun.BossLootExtended=true;
        Check(Rules.Win(bossRun,400) && bossRun.LootUntil==1600,"successful high-tier settlement starts one twenty-minute window");
        Check(Rules.DeckCoordinate(100,1.55f,.4f,1.9f)==1.9f,"deck movement cannot chase target past usable side");
        Check(Rules.DeckCoordinate(-100,2,.7f,6)==1.3f,"deck adjustment stays in original NPC station rather than chasing off carriage");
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
        Check(!Rules.BeginSettlement(a,true) && !Rules.Win(a,900),"partial kill cannot unlock two crates");
        a.Defeated=new HashSet<ulong>(a.Enemies);
        Check(!Rules.ReturnToPatrol(a,1200,false),"last kill same tick as timeout cannot reopen empty encounter");
        Check(Rules.BeginSettlement(a,true),"full roster reserves settlement exactly once");
        Check(!Rules.Win(a,1200),"uncommitted rare reward cannot unlock crates");
        a.RewardGranted=true; a.BossLootExtended=true;
        Check(Rules.Win(a,1200) && a.LootUntil==2400,"complete six NPC plus two turrets unlocks twenty minute looting");
        Check(!Rules.Win(a,1300) && a.LootUntil==2400,"duplicate death neither refills nor extends loot");
        Check(!Rules.ReturnToPatrol(a,999999,false),"loot does not return to patrol");
        var halfHour=Patrol(); halfHour.PatrolSeconds=1800;
        Check(Rules.Claim(halfHour,new ulong[]{1}),"thirty minutes no longer expires patrol");
        var beforeHour=Patrol(); beforeHour.PatrolSeconds=3599.999;
        Check(Rules.Claim(beforeHour,new ulong[]{1}),"claim allowed just before one hour");
        var expired=Patrol(); expired.PatrolSeconds=3600;
        Check(!Rules.Claim(expired,new ulong[]{1}),"patrol deadline has precedence over hit");
        var empty=Patrol(); empty.Defeated=new HashSet<ulong>(empty.Enemies);
        Check(!Rules.Claim(empty,new ulong[]{1}),"corrupt/recovered empty patrol cannot be claimed");
        var missing=Patrol(); missing.Enemies.RemoveAt(0);
        Check(!Rules.Claim(missing,new ulong[]{1}),"incomplete formation cannot be claimed");
        var noBoxes=Patrol(); Rules.Claim(noBoxes,new ulong[]{1}); noBoxes.Defeated=new HashSet<ulong>(noBoxes.Enemies); noBoxes.Crates.RemoveAt(0);
        Check(!Rules.BeginSettlement(noBoxes,true) && !Rules.Win(noBoxes,1),"missing reward never causes respawn or partial win");
        Check(Rules.Fighter(true,true,true,false,150),"alive connected member at boundary can fight");
        Check(!Rules.Fighter(true,true,true,false,151),"out of zone member cannot fight");
        Check(!Rules.Fighter(false,true,true,false,20),"spectator cannot fight");
        Check(!Rules.Fighter(true,false,true,true,20),"disconnected sleeping member cannot sustain combat");
        Check(!Rules.Fighter(true,true,false,false,20),"dead member cannot sustain combat");
        Check(Rules.CinematicTarget(6,false)==6,"ordinary coupling frame drives locomotive forward");
        Check(Rules.CinematicTarget(6,true)==-6,"reversed coupling frame inverts internal cinematic command");
        Check(-Rules.CinematicTarget(6,true)==6,"native GetTrackSpeedFor inversion yields positive locomotive-relative speed");
        Check(Rules.CinematicTarget(6,false)==-Rules.CinematicTarget(6,true),"coupling-frame change recomputes command after reformation or restore");
        Check(!Rules.PlayerBlocksFormation(8,0,0,2.5f,2.75f,8.53f),"spectator eight metres beside wagon does not block expected coupling overlap");
        Check(Rules.PlayerBlocksFormation(0,0,0,2.5f,2.75f,8.53f),"player inside wagon spawn still blocks");
        Check(Rules.PlayerBlocksFormation(3.1f,0,0,2.5f,2.75f,8.53f) && !Rules.PlayerBlocksFormation(3.11f,0,0,2.5f,2.75f,8.53f),"conservative player width retained at oriented boundary");
        Check(Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,true,.175f,1.797f,false),"observed same-event expected coupling overlap allowed during wagon Spawn only");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,false,"e","e",1,1,true,.175f,1.797f,false),"foreign train or out-of-Spawn scope receives no collision exception");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,false,.175f,1.797f,false),"additional world/player-vehicle blocker keeps native spawn rejection");
        Check(Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,true,.7303064f,6.701566f,false),"observed own-partner spawn overlap accepted before rail alignment");
        Check(!Rules.ExpectedCouplingOverlap(Phase.Forming,true,"e","e",1,1,true,1.6f,1.797f,false),"outside bounded formation correction rejected");
        Check(!Rules.FormationCorridor(179,140) && Rules.FormationCorridor(180,140),"whole train needs one spline with front and rear margins");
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
        Check(!Rules.Dependencies(true,false,true),"new encounter requires reward service");
        Check(Rules.Dependencies(true,false,false),"active combat/settlement remains protected while reward service reloads");
        Check(Rules.Dependencies(true,true,false),"restored rewards permits settlement retry on same encounter");
        Check(!Rules.Dependencies(false,true,false),"missing core protection cancels in every phase");
        var falling = Patrol("heavy"); Rules.Claim(falling,new ulong[]{1}); falling.AbsentSince=100;
        Check(!Rules.ReturnToPatrol(falling,401,false,true) && falling.Phase==Phase.Combat && falling.Members.Contains(1),"fatal helicopter pending native crash retains original claimant past 5 minute grace");
        Check(Rules.ReturnToPatrol(falling,402,false,false) && falling.Phase==Phase.Patrol,"handoff resumes after pending native crash resolved when enemies remain");
        Console.WriteLine($"PASS {checks} production rule checks; movement, hooks and deck accessibility still need staging.");
    }
}
'''.replace('RULES', rules)
    def method(name):
        import re
        found = re.search(r'        private [^\n]+ '+re.escape(name)+r'\(', source)
        begin = source.index('{', found.start()); depth=1; end=begin+1
        while depth:
            depth += (source[end]=='{')-(source[end]=='}'); end+=1
        return source[found.start():end]
    handlers = r'''
using System;
class Quaternion { public static Quaternion identity=new Quaternion(); }
class Rigidbody { public bool isKinematic,useGravity=true; public Vector3 linearVelocity=new Vector3(),angularVelocity=new Vector3(),position; public Quaternion rotation; }
class TrainCar:BaseEntity {} class HackableLockedCrate:BaseEntity { public bool Registered=true; }
class Vector3 { public static Vector3 zero=>new Vector3(); public float x; public static float Distance(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x); }
class Transform { public Vector3 position=new Vector3(),localPosition; public Quaternion rotation=new Quaternion(),localRotation; }
class Color { public Color(float a,float b,float c){} public static Color black=new Color(0,0,0); }
class BaseEntity { public bool syncPosition; public BaseEntity Parent; public Rigidbody body; public T GetComponent<T>() where T:class=>body as T; public void SetParent(BaseEntity parent,bool a,bool b){Parent=parent;} public void SendNetworkUpdateImmediate(){} public object net; public bool IsDestroyed,enableSaving; public Transform transform=new Transform(); public void Kill(){IsDestroyed=true;} public virtual void Spawn(){ if(GameManager.server.FailSpawn)throw new Exception("spawn"); net=new object(); GameManager.server.Callback?.Invoke("spawn"); } public void SendNetworkUpdate(){} }
class MapMarkerGenericRadius:BaseEntity { public float alpha,radius; public Color color1,color2; public void SendUpdate(){} }
class VendingMachineMapMarker:BaseEntity { public bool enabled; public string markerShopName; }
class Factory { public Action<string> Callback; public bool FailCreate,FailSpawn; public int Created; public BaseEntity CreateEntity(string p,Vector3 v){if(FailCreate)return null; Created++; var entity=p.Contains("genericradius")?(BaseEntity)new MapMarkerGenericRadius():new VendingMachineMapMarker(); Callback?.Invoke("create"); return entity;} }
static class GameManager { public static Factory server=new Factory(); }
class Handlers {
 enum Phase { Patrol,Forming,Combat,Settling,Looting,Closed }
 class Run { public Phase Phase=Phase.Combat; public System.Collections.Generic.List<int> Cars=new System.Collections.Generic.List<int>{1}; public string Tier="normal"; public double LootUntil; }
 enum Kind { Crate,Npc }
 class Claim { public ulong Id;public Kind Kind; }
 Claim Find(BaseEntity e)=>e is HackableLockedCrate box && box.Registered?new Claim{Kind=Kind.Crate}:null;
 class Spec { public string Name="normal"; }
 static class Rules { public static Spec Spec(string x)=>new Spec(); }
 Run Current=new Run(); MapMarkerGenericRadius radiusMarker; VendingMachineMapMarker nameMarker; double Now,lastMarker,nextMarkerWarning; int warnings;
 Vector3 Center=new Vector3(); Vector3 TrainCenter()=>Center; void PrintWarning(string x){warnings++;}
 BaseEntity enemy=new BaseEntity(); BaseEntity Entity(ulong id)=>id==1?enemy:null;
 METHODS
 static void Check(bool v,string n){if(!v)throw new Exception(n);Console.WriteLine("PASS handler "+n);}
 public static void Main(){
 var h=new Handlers(); h.UpdateMarkers(); Check(GameManager.server.Created==2,"creates only two map entities");
 var existing=h.nameMarker; h.radiusMarker.Kill(); h.UpdateMarkers(); Check(GameManager.server.Created==3 && ReferenceEquals(existing,h.nameMarker),"lost radius restored without replacing name");
 h.nameMarker.Kill(); GameManager.server.FailCreate=true; h.Now=5; h.UpdateMarkers(); Check(h.Current.Phase==Phase.Combat && h.warnings==1,"marker allocation failure preserves live encounter");
 h.UpdateMarkers(); Check(h.warnings==1,"failure warnings are bounded"); GameManager.server.FailCreate=false; GameManager.server.FailSpawn=true;h.Now=10;h.UpdateMarkers();
 Check(h.Current.Phase==Phase.Combat,"marker Spawn failure preserves live encounter"); GameManager.server.FailSpawn=false;h.Now=15;h.UpdateMarkers();Check(h.nameMarker.net!=null && !h.nameMarker.IsDestroyed,"unspawned marker retries successfully");
 h.enemy.transform.position.x=150;Check(h.EnemyInZone(new Claim{Id=1}),"enemy exactly at boundary valid");h.enemy.transform.position.x=150.01f;Check(!h.EnemyInZone(new Claim{Id=1}),"enemy beyond boundary excluded");h.enemy.IsDestroyed=true;Check(!h.EnemyInZone(new Claim{Id=1}),"destroyed enemy excluded");
 var cargo=new HackableLockedCrate{body=new Rigidbody()};var wagon=new TrainCar{body=new Rigidbody()};var position=new Vector3{x=2};h.BindTrainCargo(cargo,wagon,position);
 Check(cargo.body.isKinematic && !cargo.body.useGravity && ReferenceEquals(cargo.Parent,wagon) && ReferenceEquals(cargo.transform.localPosition,position) && cargo.syncPosition,"cargo root physics frozen at registered local position");
 Check(!wagon.body.isKinematic && wagon.body.useGravity,"cargo attachment never freezes parent wagon physics");
 var unknown=new HackableLockedCrate{Registered=false,body=new Rigidbody()};bool rejected=false;try{h.BindTrainCargo(unknown,wagon,position);}catch(InvalidOperationException){rejected=true;}Check(rejected && !unknown.body.isKinematic,"unregistered crate cannot be frozen by cargo helper");
 foreach(var stage in new[]{"create","spawn"}) { GameManager.server=new Factory();var guarded=new Handlers();bool invalid=false;GameManager.server.Callback=s=>{if(s==stage)invalid=true;};guarded.UpdateMarkers(()=>{if(invalid)throw new InvalidOperationException("context lost");});Check(GameManager.server.Created==1 && guarded.nameMarker==null && (stage!="create" || guarded.radiusMarker.net==null),"marker native "+stage+" return validates before next entity/action"); }
 Console.WriteLine("PASS 14 production handler checks"); }
}
'''.replace('METHODS', '\n'.join(method(n) for n in ['UpdateMarkers','UpdateMarkerEntities','EnemyInZone','BindTrainCargo']))
    with tempfile.TemporaryDirectory(prefix='armored-train-rules-') as temp:
        path = Path(temp)
        (path / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (path / 'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        (path / 'Program.cs').write_text(harness)
        subprocess.run([args.dotnet, 'run', '--project', str(path / 'Tests.csproj'), '--verbosity', 'quiet'], check=True)
        (path / 'Program.cs').write_text(handlers)
        subprocess.run([args.dotnet, 'run', '--project', str(path / 'Tests.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
