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
pass_classes = source[source.index('        private sealed class PassState'):source.index('        private Vector3 center;')]
pass_release = source[source.index('        private void ReleasePass('):source.index('        private void UpdatePasses()')]
module_methods = source[source.index('        private void PrepareEmptyCar('):source.index('        private BaseEntity Spawn(')]
harness = r'''
    static void Assert(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
    static Run Fresh() { return new Run { Phase = Phase.Patrol, Npcs = Enumerable.Range(1, 8).Select(x => (ulong)x).ToList() }; }
    static void Main()
    {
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
        Assert(r.Phase == Phase.Looting && r.LootUntil == 3200, "last kill starts one twenty-minute loot window");
        Assert(!Rules.Release(r, 9999, false) && !Rules.Claim(r, new ulong[]{31}) && !Rules.Defeat(r,8,2100) && r.LootUntil==3200, "completed event cannot release reclaim or duplicate settlement");
        r = Fresh(); Rules.Claim(r,new ulong[]{11}); Rules.Release(r,1000,false);
        for (ulong i=1;i<=8;i++) Rules.Defeat(r,i,1300);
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

with tempfile.TemporaryDirectory(prefix='convoy-rules-') as folder:
    work = Path(folder)
    (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    (work / 'test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings></PropertyGroup><ItemGroup><Reference Include="Rust.Global"><HintPath>' + str(ROOT / 'RustDedicated_Data/Managed/Rust.Global.dll') + '</HintPath></Reference></ItemGroup></Project>')
    (work / 'Program.cs').write_text('using System; using System.Collections.Generic; using System.Linq; class Test {\n' + rules + harness + '\n}\n' + module_harness + '\n' + pass_harness)
    dotnet = os.environ.get('DOTNET', '/tmp/dotnet-portablemini/dotnet')
    subprocess.run([dotnet, 'run', '--project', str(work / 'test.csproj'), '--verbosity', 'quiet'], check=True)
print('PASS: exact production rules; no deployment or game-physics claims')
