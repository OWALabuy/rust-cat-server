#!/usr/bin/env python3
"""Run actual HeliChallenge handler bodies against fake entities, without Rust.

This tests cross-plugin routing, not Unity physics, Carbon hook order or AI.
Set DOTNET to an installed SDK executable if it is not on PATH.
"""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def method(source, signature):
    start = source.index(signature)
    brace = source.index('{', start)
    depth = 1
    end = brace + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end]


def main():
    dotnet = os.environ.get('DOTNET') or shutil.which('dotnet')
    if not dotnet:
        raise SystemExit('Set DOTNET to a .NET 8 SDK executable.')
    source = (ROOT / 'src/plugins/HeliChallenge.cs').read_text()
    handlers = '\n'.join(method(source, signature) for signature in (
        'private object OnEntityTakeDamage(',
        'private static object CancelDamage(',
        'private bool DomeEventFlag(',
        'private bool MobileEventCombatFlag(',
        'private bool TankChallengeFlag(',
        'private bool EventLootUsesVanilla(',
        'private void OnEntitySpawned(BaseEntity entity)', 'private sealed class HeliRewardWork', 'private void QueueHeliReward(', 'private void ContinueHeliRewards(',
    ))
    handlers += (ROOT/'src/shared/RewardFrameBudget.cs').read_text()
    harness = r'''
using System;
using System.Collections.Generic;
using System.Linq;
class Net { public Id ID = new(); }
class Id { public ulong Value; }
class Transform { public float position; }
class Vector3 { public static float Distance(float a,float b)=>Math.Abs(a-b);public static float SqrMagnitude(float a)=>a*a; }
class Time { public static float realtimeSinceStartup=5;public static int frameCount; }
class BaseEntity { public Net net=new(); public Transform transform=new(); public string ShortPrefabName=""; public ulong OwnerID; }
class BaseCombatEntity:BaseEntity {}
class BasePlayer:BaseCombatEntity { public ulong userID; }
class PatrolHelicopter:BaseCombatEntity { public Flight Flight; }
class BuildingBlock:BaseCombatEntity {}
class DecayEntity:BaseCombatEntity {}
class LootContainer:BaseCombatEntity { public bool IsDestroyed; }
class HelicopterDebris:BaseCombatEntity {}
class DamageTypes { public int Amount=100; public void Clear()=>Amount=0; }
class HitInfo { public DamageTypes damageTypes=new(); public bool DidHit=true,DoHitEffects=true,Heli=true; public BasePlayer InitiatorPlayer; public Flight Source; }
class Plugin { public bool IsLoaded=true; public Func<string,object[],object> Handler; public int Calls; public object Call(string method,params object[] args) {Calls++;return Handler(method,args);} }
class Flight { public string Id="legacy",Tier="easy"; public ulong Owner=7; public bool Retiring,Downed; public List<ulong> Looters=new(){7}; }
class LootClaim { public string FlightId,Tier; public ulong Owner; public List<ulong> Looters; public bool Pending; }
class StoredState { public Dictionary<ulong,LootClaim> LootEntities=new(); }
class Crash { public Flight Flight=new(); public float Expires=30,Position; public int CratesLeft=4; }
class Timer {public Queue<Action> jobs=new(); public void Once(float seconds,Action action)=>jobs.Enqueue(action);public void Drain(){int n=10000;while(jobs.Count>0&&n-->0){Time.frameCount++;jobs.Dequeue()();}if(n<=0)throw new Exception("unbounded callbacks");}}
class TierSettings { public int CustomItemsPerCrate; }
class Settings { public Dictionary<string,TierSettings> Tiers=new(); }
class Test {
Settings settings;
Plugin DomeEvent;
Plugin MobileEventCombat;
Plugin TankChallenge;
Plugin OilRigCards;
Plugin ZaoPills;
StoredState state=new();
List<Crash> crashes=new();
Crash settlingCrash;
Timer timer=new();
int Saves, Fills;
 bool ready=true,rewardsStopped,stateStorageFailed,heliRewardScheduled;int heliRewardFrame=-1,heliRewardProcessed;double heliRewardMaxSliceMs;readonly System.Diagnostics.Stopwatch heliRewardClock=new System.Diagnostics.Stopwatch();
 Queue<HeliRewardWork> heliRewards=new();HashSet<ulong>heliRewardsQueued=new();
 bool SaveHeliClaim(ulong id,LootClaim claim){Saves++;return true;}void PrintError(string s){}void Puts(string s){}
Flight FlightFor(PatrolHelicopter heli)=>heli.Flight;
LootClaim ClaimFor(BaseEntity entity)=>state.LootEntities.GetValueOrDefault(entity.net.ID.Value);
Flight SourceFlight(HitInfo hit)=>hit.Source;
static bool IsCurrentMember(Flight flight,ulong id)=>flight.Looters.Contains(id);
static bool IsHeliDamage(HitInfo hit)=>hit.Heli;
static bool MayDamageBlock(Flight flight,BuildingBlock block)=>flight.Looters.Contains(block.OwnerID);
void AssignRocketOwner(BaseEntity entity){}
void SaveState()=>Saves++;
void NextTick(Action action)=>action();
void CoolChallengeDebris(HelicopterDebris debris){}
void ExtinguishChallengeCrate(BaseEntity entity){}
void FillCustomLoot(LootContainer crate,string tier){Fills++;}
void PrintWarning(string message){}
__HANDLERS__
static int checks;
static void Check(bool result,string name){checks++;if(!result)throw new Exception(name);}
static void Main(){
var t=new Test();
Check(!t.EventLootUsesVanilla("easy"),"uninitialized configuration does not promise vanilla loot");
t.settings=new Settings();
Check(!t.EventLootUsesVanilla("easy") && !t.EventLootUsesVanilla(null),"missing tier rejects integration");
t.settings.Tiers["easy"]=new TierSettings();
Check(t.EventLootUsesVanilla("easy"),"zero custom items uses existing native death loot");
t.settings.Tiers["easy"].CustomItemsPerCrate=3;
Check(!t.EventLootUsesVanilla("easy"),"custom tier cannot silently use different native loot");
var player=new BasePlayer{userID=7}; var hit=new HitInfo();
Check(t.OnEntityTakeDamage(player,hit) is false && hit.damageTypes.Amount==0,"unknown heli stays blocked with no DomeEvent");
t.DomeEvent=new Plugin{Handler=(m,a)=>m=="OwnsDamage" && a.Length==1 && a[0] is HitInfo};
hit=new();Check(t.OnEntityTakeDamage(player,hit)==null && hit.damageTypes.Amount==100,"confirmed Dome source delegates without mutating damage");
foreach(object response in new object[]{false,"true",1,null}){
 t.DomeEvent.Handler=(m,a)=>response; hit=new();
 Check(t.OnEntityTakeDamage(player,hit) is false && hit.damageTypes.Amount==0,"only boolean true may claim source");
}
t.DomeEvent.Handler=(m,a)=>throw new Exception("adapter failed");hit=new();
Check(t.OnEntityTakeDamage(player,hit) is false && hit.damageTypes.Amount==0,"adapter failure fails closed");
t.DomeEvent.IsLoaded=false;hit=new();
Check(t.OnEntityTakeDamage(player,hit) is false,"unloaded adapter fails closed");
t.DomeEvent.IsLoaded=true;t.DomeEvent.Handler=(m,a)=>true;t.DomeEvent.Calls=0;
var legacy=new Flight();hit=new(){Source=legacy};
Check(t.OnEntityTakeDamage(player,hit)==null && t.DomeEvent.Calls==0,"known legacy source never delegates");
hit=new(){Source=legacy};Check(t.OnEntityTakeDamage(new BasePlayer{userID=9},hit) is false,"legacy outsider protection retained");
hit=new(){InitiatorPlayer=new BasePlayer{userID=9}};
Check(t.OnEntityTakeDamage(new PatrolHelicopter{Flight=legacy},hit) is false,"legacy incoming damage retained");
t.state.LootEntities[20]=new LootClaim{Looters=new(){7}};
var protectedBox=new LootContainer();protectedBox.net.ID.Value=20;
hit=new(){InitiatorPlayer=new BasePlayer{userID=9}};
Check(t.OnEntityTakeDamage(protectedBox,hit) is false,"existing legacy loot guard precedes foreign adapter");
t=new Test();t.crashes.Add(new Crash());
t.DomeEvent=new Plugin{Handler=(m,a)=>m=="IsSpawningRewards"};
var domeBox=new LootContainer{ShortPrefabName="heli_crate"};domeBox.net.ID.Value=21;
t.OnEntitySpawned(domeBox);
Check(t.crashes[0].CratesLeft==4 && t.state.LootEntities.Count==0 && t.Saves==0,"nearby Dome box does not consume legacy drop quota");
var domeGib=new HelicopterDebris();domeGib.net.ID.Value=22;t.OnEntitySpawned(domeGib);
Check(t.state.LootEntities.Count==0,"nearby Dome debris is not stolen by legacy proximity fallback");
t.OilRigCards=new Plugin{Handler=(m,a)=>{Check(t.Fills==1,"card overlay runs after ordinary fill");Check(m=="ApplyBossCard" && ReferenceEquals(a[0],domeBox) && (string)a[1]=="boss_heli","challenge sends exact heli crate source");return new Dictionary<string,object>{{"ok",true}};}};
t.ZaoPills=new Plugin{Handler=(m,a)=>{Check(t.Fills==1,"catalyst follows ordinary heli fill");Check(m=="ApplyBossCatalyst" && ReferenceEquals(a[0],domeBox) && (string)a[1]=="heli" && (string)a[2]=="legacy","catalyst receives registered exact heli reward token");return true;}};
t.DomeEvent.Handler=(m,a)=>false;t.OnEntitySpawned(domeBox);t.timer.Drain();
Check(t.OilRigCards.Calls==1,"one card adapter call for settled heli crate");
Check(t.ZaoPills.Calls==1,"one catalyst adapter call for registered heli crate");
Check(t.crashes[0].CratesLeft==3 && t.state.LootEntities[21].FlightId=="legacy","legacy drop handling resumes outside Dome settlement");
t.OnEntitySpawned(domeGib);
Check(t.crashes[0].CratesLeft==3 && t.state.LootEntities.ContainsKey(22),"legacy debris does not consume box quota");
t=new Test();t.MobileEventCombat=new Plugin{Handler=(m,a)=>m=="OwnsDamage" && a.Length==1 && a[0] is HitInfo};
hit=new();Check(t.OnEntityTakeDamage(player,hit)==null && hit.damageTypes.Amount==100,"registered mobile damage delegates intact");
foreach(object response in new object[]{false,"true",1,null}){
 t.MobileEventCombat.Handler=(m,a)=>response;hit=new();
 Check(t.OnEntityTakeDamage(player,hit) is false && hit.damageTypes.Amount==0,"mobile adapter only boolean true accepted");
}
t.MobileEventCombat.Handler=(m,a)=>throw new Exception("mobile failure");hit=new();
Check(t.OnEntityTakeDamage(player,hit) is false,"mobile exception retains unknown-heli protection");
t.MobileEventCombat.IsLoaded=false;hit=new();Check(t.OnEntityTakeDamage(player,hit) is false,"unloaded mobile adapter does not allow damage");
t.MobileEventCombat.IsLoaded=true;t.MobileEventCombat.Handler=(m,a)=>true;t.MobileEventCombat.Calls=0;
hit=new(){Source=legacy};Check(t.OnEntityTakeDamage(player,hit)==null && t.MobileEventCombat.Calls==0,"registered legacy source not stolen by mobile adapter");
t.crashes.Add(new Crash());t.MobileEventCombat.Handler=(m,a)=>m=="IsSpawningRewards";
var mobileBox=new LootContainer{ShortPrefabName="heli_crate"};mobileBox.net.ID.Value=90;t.OnEntitySpawned(mobileBox);
Check(t.state.LootEntities.Count==0 && t.crashes[0].CratesLeft==4,"native mobile death scope excludes nearby legacy crash");
t.MobileEventCombat.Handler=(m,a)=>m=="OwnsEntity" && ReferenceEquals(a[0],mobileBox);t.OnEntitySpawned(mobileBox);
Check(t.state.LootEntities.Count==0 && t.crashes[0].CratesLeft==4,"registered mobile box excluded after death scope");
var mobileDebris=new HelicopterDebris();mobileDebris.net.ID.Value=91;t.MobileEventCombat.Handler=(m,a)=>m=="OwnsEntity" && ReferenceEquals(a[0],mobileDebris);
t.OnEntitySpawned(mobileDebris);Check(t.state.LootEntities.Count==0,"registered mobile wreck not stolen");
t.MobileEventCombat.Handler=(m,a)=>false;t.OnEntitySpawned(mobileBox);
Check(t.crashes[0].CratesLeft==3 && t.state.LootEntities[90].FlightId=="legacy","unowned native loot still follows legacy path");
Console.WriteLine($"PASS: {checks} actual-handler compatibility checks; no server loaded.");
}
}
'''.replace('__HANDLERS__', handlers)
    with tempfile.TemporaryDirectory(prefix='monument-heli-tests-') as directory:
        work = Path(directory)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'test.csproj').write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
            '<OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework>'
            '<Nullable>disable</Nullable><NoWarn>0649</NoWarn>'
            '</PropertyGroup></Project>')
        (work / 'Program.cs').write_text(harness)
        subprocess.run([dotnet, 'run', '--project', str(work / 'test.csproj'), '--nologo'], check=True, cwd=work)


if __name__ == '__main__':
    main()
