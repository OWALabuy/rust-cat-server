#!/usr/bin/env python3
"""Execute production ConvoyEvent Run/Rules directly; no Rust server or deployment."""
from pathlib import Path
import os
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
source = (ROOT / 'src/plugins/ConvoyEvent.cs').read_text()
start = source.index('        public enum Phase')
end = source.index('        public sealed class Record', start)
rules = source[start:end]
rules = "\n".join(line for line in rules.splitlines() if "private TierSpec CurrentTier =>" not in line)
pass_classes = source[source.index('        private sealed class PassState'):source.index('        private Vector3 center;')]
pass_release = source[source.index('        private void ReleasePass('):source.index('        private void UpdatePasses()')]
module_methods = source[source.index('        private void PrepareEmptyCar('):source.index('        private BaseEntity Spawn(')]
harness = r'''
    static void Assert(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
    static Run Fresh() { return new Run { Phase = Phase.Patrol, Npcs = Enumerable.Range(1, 8).Select(x => (ulong)x).ToList() }; }
    static void Main()
    {
        DeploymentHarness.Run(); BoardingHarness.Run(); ZoneHarness.Run();
        Assert(Rules.GuardInZone(150) && !Rules.GuardInZone(150.01f),"NPC source targeting and outgoing damage stop beyond same 150m boundary");
        Assert(Rules.TeleportOffsets().Count()==30 && Rules.TeleportOffsets().Distinct().Count()==30,"teleport fallback has thirty bounded candidate offsets");
        Assert(Rules.SafeDismount(130,29,0,1,true) && !Rules.SafeDismount(130,31,0,1,true) && !Rules.SafeDismount(141,29,0,1,true) && !Rules.SafeDismount(130,29,2,1,true) && !Rules.SafeDismount(130,29,0,0.5f,true) && !Rules.SafeDismount(130,29,0,1),"wider teleport retains zone ground slope boundaries without widening normal returns");
        foreach(var t in Tiers.Where(t=>t.Tanks>0)) {
            Assert(t.Vehicles.Last()!="tank" && t.Vehicles.Select((v,i)=>new{v,i}).Where(x=>x.v=="tank").All(x=>x.i>1 && x.i<t.Vehicles.Length-1 && t.Regular[x.i]==0 && t.Heavy[x.i]==0),"tanks interleaved inside formation without carrying hidden troops: "+t.Key);
        }
        var tactical=Rules.TacticalOffsets().ToArray();
        Assert(tactical.Length<=169 && tactical.Distinct().Count()==tactical.Length && tactical.All(v=>{int x=(int)Math.Round(v/1000.0);int z=v-x*1000;return x*x+z*z<=130*130;}),"private zone tactical grid has bounded unique candidates inside battle radius");
        Assert(Rules.TacticalPointAllowed(138,0.8f,1,false,false) && !Rules.TacticalPointAllowed(139,1,0,false,false) && !Rules.TacticalPointAllowed(100,0.7f,0,false,false) && !Rules.TacticalPointAllowed(100,1,2,false,false) && !Rules.TacticalPointAllowed(100,1,0,true,false) && !Rules.TacticalPointAllowed(100,1,0,false,true),"tactical points reject outer zone steep unsupported wet or occupied locations");
        var candidates=Rules.DismountOffsets().ToArray();
        Assert(candidates.Length==18 && candidates.Distinct().Count()==18 && candidates.Any(x=>x<0) && candidates.Any(x=>x>0),"dismount search bounded to eighteen distinct two-sided candidates");
        Assert(Rules.SafeDismount(139,11,0.4f,0.9f) && !Rules.SafeDismount(141,11,0,1) && !Rules.SafeDismount(130,13,0,1) && !Rules.SafeDismount(130,11,2,1) && !Rules.SafeDismount(130,11,0,0.5f),"dismount safety rejects distant vertical and steep landing");
        Assert(Rules.SameEvent("old","old",false) && !Rules.SameEvent("old","new",false) && !Rules.SameEvent("old",null,false) && !Rules.SameEvent("old","old",true),"stale deferred entity-loss callback cannot withdraw new event or cleanup");
        var first=new object(); var waiting=new object();
        Assert(ReferenceEquals(Rules.PreferExisting(new[]{first,waiting},waiting),waiting) && ReferenceEquals(Rules.PreferExisting(new[]{first},waiting),first),"overlap enumeration changes preserve current blocking target until it actually leaves");
        Assert(!Rules.MayPass(Phase.Patrol,true,7.9) && Rules.MayPass(Phase.Patrol,true,8) && !Rules.MayPass(Phase.Battle,true,10) && !Rules.MayPass(Phase.Patrol,false,100),"precise pass requires eight seconds on the same target and Patrol phase");
        PassHarness.Run();
        Assert(Rules.MayPush(0,0,0,0) && !Rules.MayPush(4,10,0,0) && !Rules.MayPush(1,1,2,0) && !Rules.MayPush(1,10,2,3),"nudge budget rejects exhausted attempts cooldown and observed distance limit");
        Assert(Rules.MotionDelta(10)==0.25f && Rules.MotionDelta(-1)==0 && Rules.Advance(100,1,6,Rules.MotionDelta(10))==101.5f,"lag cannot move convoy farther than one bounded 1.5 metre step");
        Assert((Rules.DynamicObstacleMask & (1 << 17)) != 0 && (Rules.DynamicObstacleMask & (1 << 13)) != 0 && (Rules.DynamicObstacleMask & (1 << 29)) == 0,"precise dynamic hull includes players and vehicle detail without logical no-build volumes");
        Assert((Rules.VehicleObstacleMask & (1 << 29)) == 0 && (Rules.VehicleObstacleMask & (1 << 16)) != 0 && (Rules.VehicleObstacleMask & (1 << 21)) != 0 && (Rules.VehicleObstacleMask & (1 << 27)) != 0 && (Rules.VehicleObstacleMask & (1 << 30)) != 0,"actual Rust vehicle mask ignores Prevent Building while retaining world construction large vehicles and trees");
        Assert(Rules.CorridorFits(1000,40,1) && Rules.CorridorFits(1000,960,-1) && !Rules.CorridorFits(600,40,1) && !Rules.CorridorFits(1000,400,1),"safe corridor includes full forward preview and trailing formation margins");
        var forward=Rules.CorridorSamples(40,1).ToArray(); var reverse=Rules.CorridorSamples(960,-1).ToArray();
        Assert(forward.Length==79 && reverse.Length==79 && forward.First()==16 && forward.Last()==640 && reverse.First()==984 && reverse.Last()==360,"corridor probing is bounded and covers either direction continuously at eight metre spacing");
        Assert(Rules.CarDistance(100,1,2)==76 && Rules.CarDistance(100,-1,2)==124 && Rules.Advance(100,-1,4,0.25f)==99 && Rules.Advance(100,1,4,0.25f)==101,"reverse route preserves trailing cars and movement direction");
        Assert(Rules.RoadEnd(990,1,1000) && Rules.RoadEnd(10,-1,1000) && !Rules.RoadEnd(500,-1,1000),"both road endpoints finish safely without teleport or stitching");
        Assert(Rules.Preparation(8,7,10,30)==0 && Rules.Preparation(8,8,11,30)==1 && Rules.Preparation(8,7,30,30)==-1 && Rules.Preparation(7,7,11,30)==-1,"initialization waits for all navigators, aborts missing guards or deadline");
        var preparing=Fresh(); preparing.Phase=Phase.Preparing;
        Assert(!Rules.Claim(preparing,new ulong[]{11}) && !Rules.CanNavigate(Phase.Preparing),"preparation stage cannot claim or move guards into combat");
        ModuleHarness.Run();
        Assert(!Rules.AllowDeposit(false,false,false) && !Rules.AllowDeposit(false,true,true) && Rules.AllowDeposit(false,false,true) && Rules.AllowDeposit(true,true,false), "no-actor automation and player split deposits denied except precise native creation or same-container sort");
        Assert(Rules.AnnounceAt(100,1000)==1300 && Rules.AnnounceAt(1300,1000)==1300 && Rules.AnnounceAt(1600,1000)==1600, "overdue plan grants full five minute notice without shortening future plan");
        Assert(Rules.CanNavigate(Phase.Returning) && Rules.CanNavigate(Phase.Battle) && !Rules.CanNavigate(Phase.Patrol) && !Rules.CanNavigate(Phase.Looting), "production navigator gate allows guards to return and freezes travel passengers");
        Assert(Enumerable.Range(0,100).Count(x=>Rules.DrawTier(x)=="normal")==50 && Enumerable.Range(0,100).Count(x=>Rules.DrawTier(x)=="elite")==30 && Enumerable.Range(0,100).Count(x=>Rules.DrawTier(x)=="heavy")==15 && Enumerable.Range(0,100).Count(x=>Rules.DrawTier(x)=="hell")==5,"production tier draw exactly 50/30/15/5");
        Assert(Tiers.Select(t=>t.Npcs).SequenceEqual(new[]{8,12,18,24}) && Tiers.Select(t=>t.Boxes).SequenceEqual(new[]{2,3,4,6}) && Tiers.Select(t=>t.Vehicles.Length).SequenceEqual(new[]{4,5,7,9}),"production tier roster main crates and real chassis counts match decisions");
        Assert(Enumerable.Range(0,12).Select(Rules.HeavyWeapon).Count(x=>x=="lmg.m249")==6 && Enumerable.Range(0,12).Select(Rules.HeavyWeapon).Count(x=>x=="flamethrower")==3 && Enumerable.Range(0,12).Select(Rules.HeavyWeapon).Count(x=>x=="shotgun.spas12")==3,"production heavy equipment cycle implements 2:1:1");
        var falling = new Run { Phase=Phase.Battle, AbsentSince=1, Members=new HashSet<ulong>{99} };
        Assert(!Rules.Release(falling,301,false,true) && falling.Phase==Phase.Battle && falling.Members.Contains(99) && falling.AbsentSince==1,"pending lethal helicopter crash preserves owner and original absence clock");
        Assert(Rules.Release(falling,311,false,false) && falling.Phase==Phase.Returning,"resolved crash allows overdue release without restarting five minute clock");
        Assert(Tiers.All(t=>t.Heavy.Sum()%4==0) && Tiers.Select(t=>t.Tanks).SequenceEqual(new[]{0,0,1,2}) && Tiers.Select(t=>t.Helis).SequenceEqual(new[]{0,0,1,2}),"heavy weapon 2:1:1 groups and boss counts match");
        Assert(Rules.CorridorFits(1200,120,1,9) && !Rules.CorridorFits(1200,50,1,9) && Rules.CorridorSamples(120,1,9).First()==24,"long hell formation preflight includes rear tank margin");
        var r = Fresh(); r.PatrolSeconds = 95;
        Assert(Rules.Claim(r, new ulong[]{11,12}), "first hit claims snapshot");
        Assert(!Rules.Claim(r, new ulong[]{21}) && r.Members.SetEquals(new ulong[]{11,12}), "duplicate hooks and competing first hit cannot steal");
        Assert(Rules.Defeat(r, 1, 1000) && !Rules.Defeat(r, 1, 1001), "duplicate death only counts once");
        Assert(!Rules.Defeat(r, 99, 1002), "unknown entity never counts as defeat");
        Assert(!Rules.Release(r, 1000, false) && !Rules.Release(r, 1299, false), "absence grants five-minute return window");
        Assert(!Rules.Release(r, 1299, true) && r.AbsentSince == 0, "return resets continuous absence");
        Rules.Release(r, 1300, false);
        Assert(Rules.Release(r, 1600, false) && r.Phase == Phase.Returning, "absence expiry releases claim into return stage");
        Assert(r.Defeated.SetEquals(new ulong[]{1}) && r.Npcs.Count == 8 && r.PatrolSeconds == 95, "release preserves roster defeats and cumulative patrol");
        Assert(!Rules.Claim(r,new ulong[]{21}), "return stage cannot be stolen before guards board"); r.Phase=Phase.Patrol;
        Assert(Rules.Claim(r, new ulong[]{21}) && !r.Members.Contains(11), "new team exclusively takes remaining encounter");
        for (ulong i = 2; i <= 8; i++) Assert(Rules.Defeat(r, i, 2000), "remaining guard death " + i);
        Assert(r.Phase == Phase.Battle && !Rules.BeginSettlement(r,false),"NPC clear alone cannot win while bosses remain");
        Assert(Rules.BeginSettlement(r,true) && r.Phase==Phase.Settling && !Rules.OpenRewards(r,2000),"all enemies enter locked settlement until rare reward receipt succeeds");
        r.RareGranted=true; Assert(Rules.OpenRewards(r,2000) && r.LootUntil==3200,"successful receipt opens exactly one twenty-minute main loot window");
        Assert(!Rules.Release(r, 9999, false) && !Rules.Claim(r, new ulong[]{31}) && !Rules.Defeat(r,8,2100) && r.LootUntil==3200, "completed event cannot release reclaim or duplicate settlement");
        r = Fresh(); Rules.Claim(r,new ulong[]{11}); Rules.Release(r,1000,false);
        for (ulong i=1;i<=8;i++) Rules.Defeat(r,i,1300); Rules.BeginSettlement(r,true);
        Assert(!Rules.Release(r,1300,false), "last kill wins over same-tick absence expiry");
        r=Fresh(); Rules.Claim(r,new ulong[]{11}); Rules.Release(r,1000,false); Rules.Release(r,1300,false);
        Assert(!Rules.Defeat(r,1,1300), "released event ignores stale death instead of winning");
        Assert(!Rules.Claim(new Run(),new ulong[]{11}), "incomplete spawn cannot claim");
    }
'''

module_harness = r'''class ModuleHarness {
    bool spawning = true;
    class Session { public string Id = "event"; }
    Session Current = new Session();
    class Claim { public string Kind = "car", Event = "event"; }
    Dictionary<ModularCar,Claim> registered = new Dictionary<ModularCar,Claim>();
    Claim FindExact(ModularCar car) => registered.TryGetValue(car,out var r) ? r : null;
    class Container { public List<Item> itemList = new List<Item>(); }
    class Item {
        public Container parent; public bool removed;
        public void RemoveFromContainer() { parent?.itemList.Remove(this); parent=null; }
        public void Remove() { removed=true; } // Native Remove is deferred; deliberately does not detach.
    }
    static class ItemManager {
        public static Item Last;
        public static Item CreateByName(string name) { return Last = new Item(); }
    }
    class InventoryType {
        public Container ModuleContainer = new Container();
        public bool RemoveAndDestroy(Item item) { item.RemoveFromContainer(); item.Remove(); return true; }
    }
    class ModularCar {
        public InventoryType Inventory = new InventoryType();
        public int NumAttachedModules => Inventory.ModuleContainer.itemList.Count;
        public bool AllowAdd = true;
        public bool TryAddModule(Item item,int socket) {
            if (!AllowAdd) return false;
            item.parent=Inventory.ModuleContainer; Inventory.ModuleContainer.itemList.Add(item); return true;
        }
    }
    static void Check(bool ok,string name) { if(!ok)throw new Exception(name); Console.WriteLine("PASS "+name); }
    public static void Run() {
        var h=new ModuleHarness(); var car=new ModularCar(); h.registered[car]=new Claim();
        var old=new Item {parent=car.Inventory.ModuleContainer}; car.Inventory.ModuleContainer.itemList.Add(old);
        h.PrepareEmptyCar(car);
        Check(car.NumAttachedModules==0 && old.removed && old.parent==null,"production preparation synchronously clears stale native modules before replacement");
        h.AddModule(car,"module",0); Check(car.NumAttachedModules==1 && !ItemManager.Last.removed,"production module insertion retains successfully attached item");
        car.AllowAdd=false; bool failed=false; try {h.AddModule(car,"module",1);}catch(Exception){failed=true;}
        Check(failed && ItemManager.Last.removed && ItemManager.Last.parent==null,"failed module insertion cannot leak an item");
        failed=false; try {h.PrepareEmptyCar(new ModularCar());}catch(InvalidOperationException){failed=true;}
        Check(failed,"unregistered player vehicle cannot be cleared");
        h.spawning=false; failed=false; try {h.PrepareEmptyCar(car);}catch(InvalidOperationException){failed=true;}
        Check(failed && car.NumAttachedModules==1,"existing registered vehicle cannot be cleared outside spawn transaction");
    }
''' + module_methods + '\n}'


pass_harness = r'''class PassHarness {
    class BaseEntity {} class Collider {} class TriggerBase {}
    static class Physics { public static int Calls; public static bool Last; public static void IgnoreCollision(Collider a,Collider b,bool value) { Calls++; Last=value; } }
    List<PassState> passes = new List<PassState>(); Dictionary<string,CollisionPair> collisionPairs = new Dictionary<string,CollisionPair>();
    static void Check(bool value,string label) { if(!value)throw new Exception(label); Console.WriteLine("PASS "+label); }
    public static void Run() {
        var h=new PassHarness(); var a=new PassState(); var b=new PassState();
        var pair=new CollisionPair {Own=new Collider(),Other=new Collider(),OriginalIgnored=true};
        pair.Users.Add(a);pair.Users.Add(b);a.Pairs.Add("pair");b.Pairs.Add("pair");h.passes.Add(a);h.passes.Add(b);h.collisionPairs["pair"]=pair;
        h.ReleasePass(a); Check(Physics.Calls==0 && h.collisionPairs.Count==1,"shared collision pair stays ignored until last target reference releases");
        h.ReleasePass(b); Check(Physics.Calls==1 && Physics.Last && h.collisionPairs.Count==0,"last release restores pre-existing true ignore state instead of forcing collisions");
        var c=new PassState();pair=new CollisionPair {Own=new Collider(),Other=new Collider(),OriginalIgnored=false};pair.Users.Add(c);c.Pairs.Add("pair");h.passes.Add(c);h.collisionPairs["pair"]=pair;
        h.ReleasePass(c);Check(Physics.Calls==2 && !Physics.Last,"ordinary originally-colliding pair restores false only once");
        h.ReleasePass(c);Check(Physics.Calls==2,"duplicate release does not touch unrelated collision state");
    }
''' + pass_classes + pass_release + '\n}'

deployment_methods = source[source.index('        private void Deploy(Dictionary'):source.index('        private void ResetPatrolWaits(')]
transaction = source[source.index('        private bool ApplyDeployment('):source.index('        // RustNavMeshAgent selects')]
sample_method = source[source.index('        private bool SampleLanding('):source.index('        private bool TryLanding(')]
deployment_harness = r'''class DeploymentHarness {
    struct Vector3 {}
    struct NavMeshHit {}
    class Transform { public Vector3 position; }
    class Agent { public bool UnityBackend, SampleWorks=true; public int UnityCalls, RustCalls; public bool SamplePosition(Vector3 p,out NavMeshHit hit,float distance,bool debugDraw){hit=new NavMeshHit();if(UnityBackend)UnityCalls++;else RustCalls++;return SampleWorks && distance==3f && !debugDraw;} public bool enabled, isOnNavMesh=true, RejectWarp; public bool Warp(Vector3 p) => !RejectWarp; }
    class Navigator { public Agent Agent=new Agent(); public bool RejectDestination; public bool SetDestination(Vector3 p, BaseNavigator.NavigationSpeed speed)=>!RejectDestination; }
    class Brain { public Navigator Navigator=new Navigator(); public bool enabled; public bool disabled;public void SetEnabled(bool value){disabled=!value;} }
    class BaseNavigator { public enum NavigationSpeed { Normal } }
    class BaseMountable {public void DismountPlayer(ScientistNPC n,bool lite){if(!lite)throw new Exception("unsafe dismount");n.EnsureDismounted();}}
    class ScientistNPC {
        public Brain Brain=new Brain(); public Transform transform=new Transform(); public bool Mounted=true; public float Health=73; public object Equipment=new object();
        public BaseMountable GetMounted()=>Mounted?new BaseMountable():null;public int Teleports; public void Teleport(Vector3 p){transform.position=p;Teleports++;} public void EnsureDismounted(){Mounted=false;} public void SetParent(object p,bool b){} public void SendNetworkUpdate(){}
    }
    Test.Run Current; bool boardingRecovery, RejectBoard; double nextReturnAttempt, Now=42;
    List<ScientistNPC> roster=new List<ScientistNPC>();
    static class Rules { public static bool DeploymentComplete(int a,int b,int c)=>Test.Rules.DeploymentComplete(a,b,c); }
    static class Phase { public const Test.Phase Patrol=Test.Phase.Patrol; }
    void Board() { if(RejectBoard)throw new Exception("board refused"); foreach(var npc in roster){npc.Mounted=true;npc.Brain.enabled=false;npc.Brain.Navigator.Agent.enabled=false;} }
    void RestoreGuardContacts(ScientistNPC n){} bool NormalizeWalkingGuard(ScientistNPC n)=>false; void CreateCombatZone(Dictionary<ScientistNPC,Vector3> plan){} void AssignCombatZone(Dictionary<ScientistNPC,Vector3> guards){} void ClearCombatZone(){}
    bool TryBoard(string context){try{Board();return true;}catch{boardingRecovery=true;nextReturnAttempt=Now+2;return false;}}
    bool Save()=>true; void UpdateMarkers(){} void PrintWarning(string x){}
    static void Check(bool x,string s){if(!x)throw new Exception(s);Console.WriteLine("PASS "+s);}
    static DeploymentHarness New() {
        var h=new DeploymentHarness{Current=new Test.Run{Phase=Test.Phase.Battle,ExpectedNpcs=4,Members=new HashSet<ulong>{7}}};
        for(int i=0;i<4;i++)h.roster.Add(new ScientistNPC());return h;
    }
    Dictionary<ScientistNPC,Vector3> Plan()=>roster.ToDictionary(n=>n,n=>new Vector3());
    public static void Run() {
        var routing=New();var rn=routing.roster[0];var ra=rn.Brain.Navigator.Agent;
        ra.UnityBackend=false;Check(routing.SampleLanding(rn,new Vector3(),out _) && ra.RustCalls==1 && ra.UnityCalls==0,"actual sampling delegates Rust backend to same NPC agent");
        ra.UnityBackend=true;Check(routing.SampleLanding(rn,new Vector3(),out _) && ra.UnityCalls==1,"actual sampling delegates Unity backend to same NPC agent");
        ra.SampleWorks=false;Check(!routing.SampleLanding(rn,new Vector3(),out _),"sampling failure is retained without cross-backend fallback");
        for(int fail=0;fail<4;fail++) {
            var h=New(); var gear=h.roster.Select(n=>n.Equipment).ToArray();h.roster[fail].Brain.Navigator.Agent.RejectWarp=true;
            Check(!h.ApplyDeployment(h.Plan()) && h.Current.Phase==Test.Phase.Patrol && h.Current.Members.Count==0 && h.roster.All(n=>n.Mounted && n.Health==73) && h.roster.Select(n=>n.Equipment).SequenceEqual(gear),"actual deployment Warp failure at guard "+fail+" rolls all back without replacement healing or ownership");
        }
        var nav=New();nav.roster[2].Brain.Navigator.RejectDestination=true;
        Check(!nav.ApplyDeployment(nav.Plan()) && nav.roster.All(n=>n.Mounted),"actual destination failure after partial deployment rolls everyone back");
        var board=New();board.RejectBoard=true;board.roster[1].Brain.Navigator.Agent.RejectWarp=true;
        Check(!board.ApplyDeployment(board.Plan()) && board.boardingRecovery && board.nextReturnAttempt==44,"failed rollback retains stopped recovery instead of destroying event");
        var ok=New();Check(ok.ApplyDeployment(ok.Plan()) && ok.roster.All(n=>!n.Mounted && n.Brain.enabled && n.Teleports==1) && ok.Current.Members.Contains(7),"successful actual deployment preserves owner after all agents warp and navigate");
    }
''' + deployment_methods + transaction + sample_method + '\n}'

boarding_methods=source[source.index('        private static readonly FieldInfo BrainDisabledField'):source.index('        private bool IsAssignedBoardedGuard(')]+source[source.index('        private sealed class BoardingFault'):source.index('        private bool TacticalPoint(')]
boarding_harness=r'''class BoardingHarness {
    struct Vector3 { public float x,y,z; public Vector3(float a,float b,float c){x=a;y=b;z=c;} public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z)); }
    struct Quaternion {}
    class Transform { public Vector3 position,localPosition;public Quaternion rotation; }
    class BaseEntity { public bool IsDestroyed;public Transform transform=new Transform();public virtual T[] GetComponentsInChildren<T>()=>new T[0]; }
    class BaseMountable:BaseEntity { public ScientistNPC Rider;public bool Reject; public ScientistNPC GetMounted()=>Rider;public void DismountPlayer(ScientistNPC n,bool lite){if(!lite)throw new Exception("unsafe dismount");if(Rider==n)Rider=null;n.Mounted=null;}public void MountPlayer(ScientistNPC n){if(Reject)return;Rider=n;n.Mounted=this;} }
    class Bike:BaseEntity { public BaseMountable[] Seats;public override T[] GetComponentsInChildren<T>()=>Seats.Cast<T>().ToArray(); }
    class Agent { public bool enabled=true,isOnNavMesh=true;public bool Warp(Vector3 p)=>true; }
    class BaseNavigator {public enum NavigationType{None,NavMesh}}
    class Navigator { public Agent Agent=new Agent();public BaseNavigator.NavigationType CurrentNavigationType=BaseNavigator.NavigationType.NavMesh;public void Stop(){CurrentNavigationType=BaseNavigator.NavigationType.None;Agent.enabled=false;}public void ClearFacingDirectionOverride(){} }
    class BaseAIBrain {public bool disabled;public void SetEnabled(bool value){disabled=!value;}}
    class Brain:BaseAIBrain {public bool enabled=true;public Navigator Navigator=new Navigator();}
    static class AccessTools {public static System.Reflection.FieldInfo Field(Type type,string name)=>type.GetField(name);}
    class Record {public string Kind="npc",Event;}
    Record FindExact(ScientistNPC n)=>n==null?null:new Record{Event=Current.Id};
    static class Phase {public const Test.Phase Patrol=Test.Phase.Patrol;}
    class ScientistNPC:BaseEntity {
        public Brain Brain=new Brain();public BaseEntity Parent;public BaseMountable Mounted;public bool Dead;public float Health=61;public object Equipment=new object();
        public bool IsDead()=>Dead;public BaseMountable GetMounted()=>Mounted;public BaseEntity GetParentEntity()=>Parent;
        public void EnsureDismounted(){if(Mounted!=null)Mounted.Rider=null;Mounted=null;}
        public void SetParent(BaseEntity p,bool b){Parent=p;}public void SendNetworkUpdate(){}
    }
    Test.Run Current;Dictionary<ulong,BaseEntity> entities=new Dictionary<ulong,BaseEntity>();BaseEntity Entity(ulong id)=>entities.TryGetValue(id,out var e)?e:null;
    bool boardingRecovery;string boardingEvent,boardingStatus;double nextReturnAttempt,nextBoardingWarning,Now=50;int Finished,Warnings;
    void StopPatrolDriver(){}
    void ClearCombatZone(){}
    void Finish(string reason){Finished++;Current=null;ResetBoarding();}void UpdateMarkers(){}void PrintWarning(string s){Warnings++;}
    static void Check(bool b,string s){if(!b)throw new Exception(s);Console.WriteLine("PASS "+s);}
    static BoardingHarness New(){var h=new BoardingHarness{Current=new Test.Run{ExpectedNpcs=3,Phase=Test.Phase.Patrol}};
        for(ulong i=1;i<=3;i++){h.Current.Npcs.Add(i);h.Current.Cars.Add(10+i);h.Current.NpcCar[i]=10+i;h.Current.NpcSlot[i]=0;h.entities[i]=new ScientistNPC();h.entities[10+i]=new Bike{Seats=new[]{new BaseMountable()}};}return h;}
    public static void Run(){
        var invariant=New();Check(invariant.EnsurePatrolBoarding()&&invariant.PatrolBoardingValid(out _),"production pre-move check repairs complete original roster");
        var guard=(ScientistNPC)invariant.entities[1];var original=guard.Equipment;
        Check(guard.Brain.disabled&&!guard.Brain.enabled&&!guard.Brain.Navigator.Agent.enabled&&guard.Brain.Navigator.CurrentNavigationType==BaseNavigator.NavigationType.None,"boarding stops native private think and navigation not just component");
        guard.EnsureDismounted();Check(invariant.EnsurePatrolBoarding()&&guard.Mounted!=null&&guard.Health==61&&ReferenceEquals(original,guard.Equipment),"lost bike rider repaired without healing or replacing gear");
        guard.Brain.SetEnabled(true);Check(invariant.EnsurePatrolBoarding()&&guard.Brain.disabled,"unexpected native think reactivation repaired before move");
        var platform=new BaseEntity();invariant.entities[11]=platform;guard.EnsureDismounted();Check(invariant.EnsurePatrolBoarding()&&guard.Parent==platform,"lost platform parent repaired onto original assigned car");
        guard.transform.localPosition=new Vector3(100,0,100);Check(invariant.EnsurePatrolBoarding()&&Vector3.Distance(guard.transform.localPosition,BoardLocal(0))==0,"world-to-local drift detected and transaction repaired");
        guard.Brain.Navigator.CurrentNavigationType=BaseNavigator.NavigationType.NavMesh;Check(invariant.EnsurePatrolBoarding()&&guard.Brain.Navigator.CurrentNavigationType==BaseNavigator.NavigationType.None,"stale ground navigation removed before movement");
        invariant.Current.Phase=Test.Phase.Battle;guard.SetParent(null,true);Check(!invariant.EnsurePatrolBoarding()&&guard.Parent==null,"battle guard never auto-boarded by patrol checker");
        var critical=New();critical.entities.Remove(13);Check(!critical.EnsurePatrolBoarding()&&critical.Current==null&&critical.Finished==1,"pre-move missing assigned car stops safely without post-Finish dereference");
        var missing=New();missing.entities.Remove(13);Check(!missing.TryBoard("test") && missing.Finished==1 && missing.entities.Values.OfType<ScientistNPC>().All(n=>n.Mounted==null&&n.Brain.enabled),"actual boarding missing last vehicle fails preflight before moving any guard");
        var duplicate=New();duplicate.Current.NpcCar[2]=11;
        Check(!duplicate.TryBoard("test")&&duplicate.Finished==0&&duplicate.entities.Values.OfType<ScientistNPC>().All(n=>n.Mounted==null),"whole roster preflight cannot reserve the same bike seat twice");
        var seats=New();((Bike)seats.entities[13]).Seats=new BaseMountable[0];
        Check(!seats.TryBoard("test") && seats.Finished==0 && seats.boardingRecovery && seats.entities.Values.OfType<ScientistNPC>().All(n=>n.Mounted==null&&n.Brain.enabled),"actual boarding unavailable last seat retains untouched roster and stops for recovery");
        ((Bike)seats.entities[13]).Seats=new[]{new BaseMountable()};Check(seats.TryBoard("retry") && !seats.boardingRecovery && seats.entities.Values.OfType<ScientistNPC>().All(n=>n.Mounted!=null),"actual seat recovery resumes with same surviving roster");
        for(ulong fail=1;fail<=3;fail++){var h=New();var roster=h.entities.Values.OfType<ScientistNPC>().ToArray();var gear=roster.Select(n=>n.Equipment).ToArray();((Bike)h.entities[10+fail]).Seats[0].Reject=true;
            Check(!h.TryBoard("test")&&h.Finished==0&&h.boardingRecovery&&roster.All(n=>n.Mounted==null&&n.Brain.enabled&&!n.Brain.disabled&&n.Brain.Navigator.Agent.enabled&&n.Health==61)&&roster.Select(n=>n.Equipment).SequenceEqual(gear),"actual boarding failure at guard "+fail+" restores all touched brains seats equipment and health");}
        var distant=New();foreach(var n in distant.entities.Values.OfType<ScientistNPC>())n.transform.position=new Vector3(1000,0,1000);
        distant.Current.Defeated.Add(3);var dead=(ScientistNPC)distant.entities[3];dead.Dead=true;
        Check(distant.TryBoard("60 second timeout")&&dead.Mounted==null&&distant.entities.Values.OfType<ScientistNPC>().Where(n=>!n.Dead).All(n=>n.Mounted!=null&&n.Health==61),"actual timeout boarding accepts distant survivors while never resurrecting defeated NPC");
        distant.boardingRecovery=true;distant.boardingEvent="old";distant.ResetBoarding();Check(!distant.boardingRecovery&&distant.boardingEvent==null&&distant.boardingStatus==null,"recovery identity and diagnostics reset completely between events");
    }
''' + boarding_methods.replace('readonly FieldInfo', 'readonly System.Reflection.FieldInfo') + '\n}'

zone_methods=source[source.index('        private void AssignCombatZone('):source.index('        private void ClearGuardPosts(')]+source[source.index('        private void ClearCombatZone('):source.index('        private bool ApplyDeployment(')]
zone_harness=r'''class ZoneHarness {
    struct Vector3{}
    void InitializeGuardPost(ScientistNPC npc,Vector3 landing){npc.Brain.Navigator.MaxRoamDistanceFromHome=20;}
    void ClearGuardPosts(){}
    public class GameObject { public bool Destroyed; }
    interface IAISleepable {void WakeAI();}
    class AIInformationZone {public static List<AIInformationZone> zones=new List<AIInformationZone>();public HashSet<Brain> Sleepers=new HashSet<Brain>();public void UnregisterSleepableEntity(Brain b){Sleepers.Remove(b);}public void RegisterSleepableEntity(Brain b){Sleepers.Add(b);}}
    class Navigator {public float MaxRoamDistanceFromHome=30;}
    class Brain : IAISleepable { public Navigator Navigator=new Navigator(); public bool Awake;public void WakeAI(){Awake=true;} }
    class ScientistNPC {public AIInformationZone VirtualInfoZone;public bool IsDestroyed;public Brain Brain=new Brain();}
    static class UnityEngine { public static class Object {public static void Destroy(GameObject obj){obj.Destroyed=true;} } }
    GameObject combatZoneRoot;AIInformationZone combatZone;
    readonly Dictionary<ScientistNPC,AIInformationZone> previousInfoZones=new Dictionary<ScientistNPC,AIInformationZone>();
    readonly Dictionary<ScientistNPC,float> previousRoamLimits=new Dictionary<ScientistNPC,float>();
    static void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
    public static void Run(){
        var h=new ZoneHarness{combatZone=new AIInformationZone(),combatZoneRoot=new GameObject()};var root=h.combatZoneRoot;
        var original=new AIInformationZone();var outsider=new AIInformationZone();
        var a=new ScientistNPC{VirtualInfoZone=original};var b=new ScientistNPC();var c=new ScientistNPC();
        AIInformationZone.zones.Add(original); original.Sleepers.Add(a.Brain);
        h.AssignCombatZone(new Dictionary<ScientistNPC,Vector3>{{a,new Vector3()},{b,new Vector3()},{c,new Vector3()}});
        Check(!original.Sleepers.Contains(a.Brain)&&h.combatZone.Sleepers.Contains(a.Brain)&&a.Brain.Awake,"private zone wakes only its guards and detaches them from stale monument sleep controller");
        Check(a.VirtualInfoZone==h.combatZone && b.VirtualInfoZone==h.combatZone && a.Brain.Navigator.MaxRoamDistanceFromHome==20,"actual per-guard zone assignment overrides remote monument and old roam anchor only locally");
        b.VirtualInfoZone=outsider;c.IsDestroyed=true;h.ClearCombatZone();
        Check(a.VirtualInfoZone==original && a.Brain.Navigator.MaxRoamDistanceFromHome==30 && b.VirtualInfoZone==outsider && root.Destroyed && h.combatZone==null && h.previousInfoZones.Count==0,"actual zone teardown restores prior references without overwriting unrelated replacement or touching dead guards");
        h.ClearCombatZone();Check(h.previousRoamLimits.Count==0,"duplicate zone cleanup is safe and clears private state");
    }
''' +zone_methods+'\n}'

with tempfile.TemporaryDirectory(prefix='convoy-rules-') as folder:
    work = Path(folder)
    (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    (work / 'test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings></PropertyGroup><ItemGroup><Reference Include="Rust.Global"><HintPath>' + str(ROOT / 'RustDedicated_Data/Managed/Rust.Global.dll') + '</HintPath></Reference></ItemGroup></Project>')
    (work / 'Program.cs').write_text('using System; using System.Collections.Generic; using System.Linq; class Test {\n' + rules + harness + '\n}\n' + module_harness + '\n' + pass_harness + '\n' + deployment_harness + '\n' + boarding_harness + '\n' + zone_harness)
    dotnet = os.environ.get('DOTNET', '/tmp/dotnet-portablemini/dotnet')
    subprocess.run([dotnet, 'run', '--project', str(work / 'test.csproj'), '--verbosity', 'quiet'], check=True)
print('PASS: exact production rules; no deployment or game-physics claims')
