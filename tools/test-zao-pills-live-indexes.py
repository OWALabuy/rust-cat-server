#!/usr/bin/env python3
"""Execute production live indexes/cleanup at large history and entity scales.

Uses operation counts, not guessed frame times. No server/data files are opened.
Persistent reward state transitions are covered by catalyst persistence tests.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('mining',Path(__file__).with_name('test-zao-pills-mining.py'))
mining = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mining)
member = mining.member

FIXTURE = r'''
using System;using System.Linq;using System.Collections.Generic;using System.Globalization;
class JsonPropertyAttribute:Attribute{public JsonPropertyAttribute(){}public Required Required;}
enum Required{Always,AllowNull}
struct NetworkableId {public ulong Value;public NetworkableId(ulong n){Value=n;}}
class BaseNetworkable{public static Registry serverEntities=new();}
class Registry{public HashSet<ulong> live=new();public int Lookups;public BaseNetworkable Find(NetworkableId id){Lookups++;return live.Contains(id.Value)?new BaseNetworkable():null;}}
class BaseEntity:BaseNetworkable{}
class BaseCombatEntity:BaseEntity{public bool Dead;public bool IsDead()=>Dead;}
class BasePlayer:BaseCombatEntity{public ulong userID;public bool Wounded;public bool IsWounded()=>Wounded;}
static class Time{public static float realtimeSinceStartup=1000;}
class LootContainer:BaseEntity{}
class Test {
 const string CatalystId="neural_catalyst";bool catalystStorageFailed,ready=true;bool CatalystReady=>ready&&catalystStore!=null&&!catalystStorageFailed;
 CatalystStore catalystStore=new();HarvestData harvestData=new();bool harvestDirty,harvestDirtyOverflow;HashSet<string> harvestDirtyEntities=new();
 class OrganProgress{public BasePlayer Player;public BaseCombatEntity Target;public float LastHit;}
 class ProgressMap:Dictionary<string,OrganProgress>{public int Lookups;public bool GuardKeys;public new KeyCollection Keys{get{if(GuardKeys)throw new Exception("unrelated progress key scan");return base.Keys;}}public new bool TryGetValue(string key,out OrganProgress value){Lookups++;return base.TryGetValue(key,out value);}}
 ProgressMap organProgress=new();object Settings;static float F(object row,string key,float fallback)=>fallback;bool CanHarvestEntity(BasePlayer player,BaseCombatEntity target)=>true;
 Dictionary<LootContainer,object> catalystBossCrates=new();HashSet<string> pendingLoot=new();
 Dictionary<string,object> catalystHeldRewards=new();List<string> deliveries=new();Queue<Action> ticks=new();
 string EntityKey(BaseNetworkable e)=>"unrelated";void NextTick(Action a){ticks.Enqueue(a);}
 void CatalystDeliver(string key){deliveries.Add(key);if(key.StartsWith("finish")){catalystStore.Receipts[key].State="delivered";IndexCatalystReceipt(key);}}
 static int checks;static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 MEMBERS
 static void Main(){var h=new Test();
 for(int i=0;i<100000;i++)h.catalystStore.Receipts["history"+i]=new CatalystReceipt{State="delivered"};
 for(int i=0;i<40;i++)h.catalystStore.Receipts["pending"+i]=new CatalystReceipt{Container=i.ToString(),State="reserved"};
 h.catalystStore.Receipts["finish"]=new CatalystReceipt{Container="finish",State="reserved"};
 h.RebuildCatalystIndex();Check(h.catalystPending.Count==41&&h.catalystPendingNodes.Count==41,"100000 terminal receipts excluded from scheduling");
 for(int i=0;i<10;i++)h.CatalystRetry();Check(h.deliveries.Distinct().Count()==41,"bounded round robin cannot starve later receipts");
 Check(h.catalystPending.Count==40&&!h.catalystPendingContainers.ContainsKey("finish"),"completion removes node and container index during iteration");
 Check(h.catalystPendingContainers["3"].SetEquals(new[]{"pending3"}),"container index returns exact receipts");
 h.deliveries.Clear();h.CatalystRetry();Check(h.deliveries.Count<=16,"maximum 16 attempts per retry");
 h.catalystStorageFailed=true;h.deliveries.Clear();h.CatalystRetry();Check(h.deliveries.Count==0,"storage failure closes retry");h.ClearCatalystIndex();Check(h.catalystPending.Count==0&&h.catalystPendingContainers.Count==0,"reset clears live index without deleting history");
 for(int i=1;i<=10000;i++){string k=i.ToString();h.harvestData.Settled.Add("node:"+k+":stage1");h.harvestData.Settled.Add("node:"+k+":stage2");BaseNetworkable.serverEntities.live.Add((ulong)i);}
 h.harvestData.Cultivated.Add("10001");h.harvestData.Corpses["10002"]=new CorpseSource();h.RebuildHarvestIndex();
 h.harvestDirty=false;h.HarvestForgetEntity("5000");Check(h.harvestData.Settled.Count==19998&&!h.harvestSettledByEntity.ContainsKey("5000")&&h.harvestDirty,"cleanup removes only exact entity's two settlements");
 h.harvestDirty=false;h.HarvestForgetEntity("unknown");Check(!h.harvestDirty,"unknown cleanup does not force writes");
 h.OnEntityKill(new BaseNetworkable());Check(h.ticks.Count==0,"unrelated global destruction schedules no work");
 h.harvestDirty=false;h.PruneHarvestData();Check(BaseNetworkable.serverEntities.Lookups<=128&&BaseNetworkable.serverEntities.Lookups>0&&!h.harvestDirty,"prune checks at most 128 owned identities with no idle save");
 h.HarvestForgetEntity("10001");h.HarvestForgetEntity("10002");Check(h.harvestData.Cultivated.Count==0&&h.harvestData.Corpses.Count==0,"planted/corpse metadata cleans by exact identity");
 h.organProgress["1:77"]=new OrganProgress();h.organProgress["2:77"]=new OrganProgress();h.organProgressByEntity["77"]=new HashSet<string>{"1:77","2:77"};h.ClearOrganEntity("77");Check(h.organProgress.Count==0&&h.organProgressByEntity.Count==0,"dead target progress cleans without resolving destroyed Unity object");
 BaseNetworkable.serverEntities.live.Remove(200);for(int tick=0;tick<1000&&h.harvestSettledByEntity.ContainsKey("200");tick++)h.PruneHarvestData();Check(!h.harvestSettledByEntity.ContainsKey("200")&&h.harvestDirty,"bounded sweep repairs missed destruction");
 h.RebuildHarvestIndex();Check(!h.harvestSettledByEntity.ContainsKey("5000"),"reload index rebuilt from remaining durable records");
 h.ClearOrganProgress();var actor=new BasePlayer{userID=7};
 for(ulong i=1000;i<101000;i++){string entity=(i+500000).ToString();string key=i+":"+entity;h.organProgress[key]=new OrganProgress();h.IndexOrganProgress(key,i,entity);}
 foreach(string entity in new[]{"91","92","93"}){string key="7:"+entity;h.organProgress[key]=new OrganProgress{Player=actor};h.IndexOrganProgress(key,7,entity);h.IndexOrganProgress(key,7,entity);}
 Check(h.organProgressByPlayer[7].Count==3,"repeated player/entity index updates are idempotent");
 h.organProgress.GuardKeys=true;h.organProgress.Lookups=0;h.HarvestClearPlayer(actor);h.HarvestClearPlayer(actor);
 Check(h.organProgress.Count==100000&&h.organProgress.Lookups==3&&!h.organProgressByPlayer.ContainsKey(7)&&!h.organProgressByEntity.ContainsKey("91"),"death/disconnect cleanup touches only this player's three targets beside 100000 unrelated progress entries");
 h.organProgress.GuardKeys=false;h.organProgress.Lookups=0;int progressCount=h.organProgress.Count;h.HarvestPrune();Check(h.organProgress.Lookups<=128&&h.organProgress.Count>=progressCount-128,"periodic organ sweep touches at most128 live entries beside100000 progress without copying history");h.ClearOrganProgress();Check(h.organProgress.Count==0&&h.organProgressByPlayer.Count==0&&h.organProgressByEntity.Count==0,"wipe/unload clears all three indexes");
 foreach(ulong id in new ulong[]{7,8})foreach(string entity in new[]{"91","92"}){string key=id+":"+entity;h.organProgress[key]=new OrganProgress{Player=new BasePlayer{userID=id},Target=new BaseCombatEntity(),LastHit=1000};h.IndexOrganProgress(key,id,entity);}
 h.ClearOrganEntity("91");h.ClearOrganEntity("91");Check(h.organProgress.Count==2&&h.organProgressByPlayer[7].SetEquals(new[]{"7:92"})&&h.organProgressByPlayer[8].SetEquals(new[]{"8:92"})&&h.organProgressByEntity.Count==1,"destroying shared target removes only it from both players and is repeatable");
 h.HarvestClearPlayer(actor);Check(h.organProgress.Count==1&&h.organProgressByEntity["92"].SetEquals(new[]{"8:92"})&&!h.organProgressByPlayer.ContainsKey(7),"death after target destruction preserves the other player's progress");
 h.organProgress["8:92"].LastHit=0;h.HarvestPrune();h.HarvestPrune();h.HarvestClearPlayer(new BasePlayer{userID=8});h.ClearOrganEntity("92");Check(h.organProgress.Count==0&&h.organProgressByPlayer.Count==0&&h.organProgressByEntity.Count==0,"expiration uses unified deletion and repeated expiry/death/destruction leaves no stale index");
 h.organProgress["7:93"]=new OrganProgress{Player=actor,Target=new BaseCombatEntity{Dead=true},LastHit=1000};h.IndexOrganProgress("7:93",7,"93");h.HarvestPrune();Check(h.organProgressByEntity.Count==0&&h.organProgressByPlayer.Count==0,"dead target sweep clears player and entity membership together");
 Console.WriteLine("PASS: "+checks+" production live-index behavior/scale checks; 100000 historical receipts, 100000 unrelated organ progress and 10000 tracked entities");}
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    args=parser.parse_args()
    catalyst=(ROOT/'src/zao-pills/ZaoPills.Catalyst.cs').read_text()
    harvest=(ROOT/'src/zao-pills/ZaoPills.Harvesting.cs').read_text()
    pieces=[]
    for source, markers in ((catalyst,('private sealed class CatalystStore','private sealed class CatalystReceipt','private void ClearCatalystIndex(', 'private void RebuildCatalystIndex(', 'private void IndexCatalystReceipt(', 'private void CatalystRetry(')),(harvest,('private sealed class HarvestData','private sealed class CorpseSource','private string HarvestSettlementEntity(', 'private void TrackHarvestEntity(', 'private void IndexHarvestSettlement(', 'private void RebuildHarvestIndex(', 'private void IndexOrganProgress(', 'private void RemoveOrganProgress(', 'private void HarvestClearPlayer(', 'private void HarvestPrune(', 'private void ClearOrganProgress(', 'private void ClearOrganEntity(', 'private void OnEntityKill(', 'private void HarvestForgetEntity(', 'private void PruneHarvestData('))):
        pieces.extend(member(source,marker) for marker in markers)
        pieces.extend(line for line in source.splitlines() if line.startswith('private readonly ') and any(name in line for name in ('catalystPending','harvestSettledByEntity','harvestTracked','organProgressByEntity','organProgressByPlayer','organProgressSweep')))
    code=FIXTURE.replace(' MEMBERS','\n'.join(pieces))
    with tempfile.TemporaryDirectory(prefix='zao-live-index-') as directory:
        work=Path(directory)
        (work/'Program.cs').write_text(code)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)


if __name__=='__main__':
    main()
