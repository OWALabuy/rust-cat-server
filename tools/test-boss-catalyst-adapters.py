#!/usr/bin/env python3
"""Run actual heli/tank producer proof and tank settlement against ownership/window doubles."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def member(source, marker):
    start = source.index(marker)
    opening = source.index('{', start)
    depth, end = 1, opening + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end]


STUBS = r'''
using System; using System.Collections.Generic; using System.Linq;
public class Id { public ulong Value; }
public class Net { public Id ID=new Id{Value=5}; }
public struct NetworkableId {public ulong Value;public NetworkableId(ulong value){Value=value;}}
public class EntityIndex {public BaseEntity Find(NetworkableId id)=>BaseEntity.All.FirstOrDefault(e=>e.net.ID.Value==id.Value);}
public class BaseNetworkable {public static EntityIndex serverEntities=new EntityIndex();}
public class BaseEntity:BaseNetworkable { public static List<BaseEntity> All=new List<BaseEntity>();public BaseEntity(){All.Add(this);} public Net net=new Net(); public bool IsDestroyed; public ulong OwnerID; public string PrefabName; public void Kill(){IsDestroyed=true;} }
public class ItemContainer { public List<string> Items=new List<string>{"native.weapon","native.ammo"}; }
public class LootContainer:BaseEntity { public ItemContainer inventory=new ItemContainer(); }
public class LockedByEntCrate:LootContainer { public BaseEntity lockingEnt; public void SetLockingEnt(BaseEntity e){lockingEnt=e;} }
public class HelicopterDebris:BaseEntity { public void OnCooledDown(){} }
public class NPCPlayerCorpse:BaseEntity {}
public static class Time {public static int frameCount;}
public class Scheduler {public Queue<Action> Work=new Queue<Action>();public void Once(float delay,Action action){Work.Enqueue(action);}public void Step(bool nextFrame=true){if(nextFrame)Time.frameCount++;Work.Dequeue()();}public void Drain(){while(Work.Count>0)Step();}}
public class Plug { public Func<string,object[],object> Handler; public object Call(string m,params object[] a)=>Handler?.Invoke(m,a); }
public static class Check { public static int Count; public static void That(bool value,string why){Count++;if(!value)throw new Exception(why);} }
public class LootProof {
 public class Claim { public bool Filled; }
 public Dictionary<BaseEntity,Claim> claims=new Dictionary<BaseEntity,Claim>(); public HashSet<BaseEntity> creating=new HashSet<BaseEntity>();
 public bool ready=true; private bool IsReady()=>ready; private Claim Find(BaseEntity e)=>e!=null&&claims.TryGetValue(e,out var c)?c:null;
 private bool SaveClaim(Claim c)=>true; private void NextTick(Action a){a();} private void ConvertCorpseToBag(NPCPlayerCorpse corpse){}
'''

LOOT_TEST = r'''
 public void Register(BaseEntity e){claims[e]=new Claim();creating.Add(e);}
 public object Call(string method,object[] args){if(method=="BeginNativeCleanup")return false;if(method=="CanAppendNative")return CanAppendNative((BaseEntity)args[0]);if(method=="FinishNative"){FinishNative((BaseEntity)args[0]);return null;}throw new Exception(method);}
 public void Test(){var a=new LootContainer();Check.That(!CanAppendNative(a),"unknown reward cannot open input window");Register(a);Check.That(CanAppendNative(a),"registered native creation permits append");FinishNative(a);Check.That(!CanAppendNative(a),"finish closes creation permanently");var b=new LootContainer();Register(b);ready=false;Check.That(!CanAppendNative(b),"unhealthy protection cannot approve append");ready=true;b.IsDestroyed=true;Check.That(!CanAppendNative(b),"destroyed reward refused");}
}
public class HeliProof {
 public class LootClaim { public ulong Owner=10; public List<ulong> Looters=new List<ulong>{10};public string FlightId="flight"; }
 public bool ready=true;public Dictionary<BaseEntity,LootClaim> claims=new Dictionary<BaseEntity,LootClaim>(); private LootClaim ClaimFor(BaseEntity e)=>e!=null&&claims.TryGetValue(e,out var c)?c:null;
'''

HELI_TEST = r'''
 public void Test(){var e=new LootContainer{OwnerID=10,PrefabName="assets/prefabs/npc/patrol helicopter/heli_crate.prefab"};Check.That(CatalystRewardSource(e)==null,"same prefab and owner alone is not producer proof");var c=new LootClaim();claims[e]=c;Check.That(CatalystRewardSource(e)=="flight","exact registered heli crate accepted");e.OwnerID=11;Check.That(CatalystRewardSource(e)==null,"changed heli ownership rejected");e.OwnerID=10;c.Looters.Clear();Check.That(CatalystRewardSource(e)==null,"empty ownership snapshot rejected");c.Looters.Add(10);ready=false;Check.That(CatalystRewardSource(e)==null,"paused heli producer rejected");ready=true;e.PrefabName="other";Check.That(CatalystRewardSource(e)==null,"wrong crate variant rejected");}
}
public class TankProof {
 public class Battle { public bool Test;public string Id="battle",Tier="easy",Phase="settling";public List<ulong> Rewards=new List<ulong>{5};public List<ulong> Npcs=new List<ulong>(); }
 public class Record { public Battle Battle; }
 public class Ledger { public List<Battle> Battles=new List<Battle>(); }
 public class Tier { public int Crates=1; }
 public Ledger data=new Ledger();public bool ready=true;private bool Ready()=>ready;
 public List<BaseEntity> nativeRewards=new List<BaseEntity>();public Plug TankChallengeLoot,ZaoPills,OilRigCards;
 private Dictionary<string,Tier> Tiers=new Dictionary<string,Tier>{{"easy",new Tier()}};
 private int tankSettlementFrame=-1;public Scheduler timer=new Scheduler();private void Puts(string text){} private Record Find(BaseEntity e)=>null;private bool Save()=>true;private void PrintError(string message){}private void PrintWarning(string message){}
 private void SpawnScientists(Battle b,Record r){if(b.Npcs.Count==0)b.Npcs.Add(1);} private void End(Battle b,bool fail,string why){CloseTankSettlement(b);data.Battles.Remove(b);}
'''

TANK_TEST = r'''
 public string Proof(LootContainer e)=>CatalystRewardSource(e);
 public void Test(){var guard=new LootProof();TankChallengeLoot=new Plug{Handler=guard.Call};var b=new Battle();data.Battles.Add(b);var e=new LockedByEntCrate{OwnerID=0x7A11000000000001,PrefabName="assets/prefabs/npc/m2bradley/bradley_crate.prefab"};guard.Register(e);
 Check.That(Proof(e)==null,"registered guardian alone cannot prove current battle crate");nativeRewards.Add(e);Check.That(Proof(e)=="battle","current exact tank reward proves event");b.Test=true;Check.That(Proof(e)==null,"test battle rejected");b.Test=false;b.Phase="tank";Check.That(Proof(e)==null,"unfinished live combat rejected");b.Phase="settling";b.Rewards.Clear();Check.That(Proof(e)==null,"unlisted reward ID rejected");b.Rewards.Add(5);
 int calls=0;ZaoPills=new Plug{Handler=(method,args)=>{Check.That(method=="ApplyBossCatalyst"&&ReferenceEquals(args[0],e)&&(string)args[1]=="tank"&&(string)args[2]==b.Id,"exact crate and event passed to overlay");Check.That(Proof(e)==b.Id,"producer remains writable while actual SettleTank calls overlay");e.inventory.Items.Add("neural_catalyst");calls++;return true;}};
 SettleTank(new Record{Battle=b});Check.That(calls==0&&Proof(e)==b.Id,"scheduled box remains protected and authorized before processing");timer.Drain();Check.That(calls==1&&e.inventory.Items.SequenceEqual(new[]{"native.weapon","native.ammo","neural_catalyst"}),"actual settle appends after native items without clearing");Check.That(!guard.creating.Contains(e)&&guard.claims[e].Filled&&Proof(e)==null,"actual settle closes input after overlay");Check.That(b.Phase=="scientists"&&nativeRewards.Count==0,"normal battle transition preserved");
 b.Phase="settling";b.Test=true;nativeRewards.Add(e);guard.Register(e);SettleTank(new Record{Battle=b});timer.Drain();Check.That(calls==1,"actual test settlement never invokes catalyst");
 b.Phase="settling";b.Test=false;nativeRewards.Add(e);guard.Register(e);ZaoPills.Handler=(m,a)=>throw new Exception("optional addon failed");SettleTank(new Record{Battle=b});timer.Drain();Check.That(guard.claims[e].Filled&&b.Phase=="scientists","overlay exception does not strand native loot or battle");
 // Maximum tier, one box per update, repeated scheduling and overlapping battles.
 data.Battles.Clear();nativeRewards.Clear();calls=0;
 b=new Battle{Id="max",Tier="easy"};Tiers["easy"].Crates=27;b.Rewards.Clear();data.Battles.Add(b);
 var boxes=new List<LockedByEntCrate>();
 for(int i=0;i<27;i++){var box=new LockedByEntCrate{PrefabName=e.PrefabName};box.net.ID.Value=(ulong)(100+i);boxes.Add(box);b.Rewards.Add(box.net.ID.Value);nativeRewards.Add(box);guard.Register(box);}
 ZaoPills.Handler=(m,a)=>{calls++;Check.That(Proof((LootContainer)a[0])==b.Id,"batch proof holds until exact box is sealed");return true;};
 SettleTank(new Record{Battle=b});SettleTank(new Record{Battle=b});Check.That(timer.Work.Count==1,"duplicate settle cannot queue another batch");
 timer.Step();Check.That(calls==1&&guard.claims[boxes[0]].Filled&&!guard.claims[boxes[1]].Filled&&b.Phase=="settling","one box per server update, later boxes remain closed");
 var other=new Battle{Id="other"};data.Battles.Add(other);var foreign=new LockedByEntCrate{PrefabName=e.PrefabName};foreign.net.ID.Value=999;other.Rewards=new List<ulong>{999};nativeRewards.Add(foreign);guard.Register(foreign);
 ZaoPills.Handler=(m,a)=>{calls++;return true;};SettleTank(new Record{Battle=other});timer.Step(false);timer.Step(false);Check.That(calls==1,"multiple battles share a single per-frame box budget");timer.Drain();
 Check.That(calls==28&&boxes.All(box=>guard.claims[box].Filled)&&guard.claims[foreign].Filled&&nativeRewards.Count==0,"overlapping battle batches each seal only their own rewards");
 // Cancel between slices: native contents remain, no pending overlay can run afterward.
 b=new Battle();b.Rewards=new List<ulong>{5,6};data.Battles.Add(b);var pending=new LockedByEntCrate{PrefabName=e.PrefabName};pending.net.ID.Value=6;guard.Register(e);guard.Register(pending);nativeRewards.Add(e);nativeRewards.Add(pending);calls=0;
 SettleTank(new Record{Battle=b});timer.Step();End(b,true,"reload/cancel");timer.Drain();Check.That(calls==1&&guard.claims[pending].Filled&&nativeRewards.Count==0,"cancellation seals remainder and stale callbacks never replay");
 // Cold startup loses queues but persisted reward IDs can still seal known native contents once.
 BaseEntity.All.Clear();b=new Battle();data.Battles.Add(b);var recovered=new LockedByEntCrate{PrefabName=e.PrefabName};guard.Register(recovered);calls=0;End(b,true,"cold restart");timer.Drain();
 Check.That(calls==0&&guard.claims[recovered].Filled,"cold restart seals persisted exact rewards without optional delivery or replay");
 // A dependency failure closes input without optional reward delivery.
 b=new Battle();data.Battles.Add(b);nativeRewards.Add(e);guard.Register(e);calls=0;SettleTank(new Record{Battle=b});ready=false;timer.Drain();ready=true;
 Check.That(calls==0&&guard.claims[e].Filled&&!data.Battles.Contains(b),"dependency failure stops batch, keeps ordinary loot and closes input");
 }
}
public class Program { public static void Main(){new LootProof().Test();new HeliProof().Test();new TankProof().Test();Console.WriteLine("PASS: "+Check.Count+" production boss producer/window/settlement checks; no live combat claim.");} }
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    heli = (ROOT/'src/plugins/HeliChallenge.cs').read_text()
    tank = (ROOT/'src/plugins/TankChallenge.cs').read_text()
    loot = (ROOT/'src/plugins/TankChallengeLoot.cs').read_text()
    # Assert the call lives after actual custom fill, not in a pre-fill hook.
    callback = member(heli, 'private void ContinueHeliRewards(')
    assert callback.index('FillCustomLoot(crate, claim.Tier)') < callback.index('Call("ApplyBossCatalyst"')
    code = STUBS + member(loot,'private bool CanAppendNative(') + member(loot,'private void FinishNative(') + LOOT_TEST
    code += member(heli,'private string CatalystRewardSource(') + HELI_TEST
    code += member(tank,'private string CatalystRewardSource(') + member(tank,'private sealed class TankSettlement') + '\nprivate readonly Dictionary<Battle,TankSettlement> tankSettlements=new Dictionary<Battle,TankSettlement>();\n' + member(tank,'private void SettleTank(') + member(tank,'private void ContinueTankSettlement(') + member(tank,'private void CloseTankSettlement(') + (ROOT/'src/shared/RewardFrameBudget.cs').read_text() + TANK_TEST
    with tempfile.TemporaryDirectory(prefix='boss-catalyst-adapters-') as directory:
        work = Path(directory)
        (work/'Program.cs').write_text(code)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)


if __name__ == '__main__':
    main()
