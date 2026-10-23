#!/usr/bin/env python3
"""Exercise production tank claim migration/batching/sealing with real temp I/O.

Game doubles model exact item owner checks. Native death-hook wiring is checked
separately; this does not claim a live Rust death/loot acceptance run.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('reward_members',Path(__file__).with_name('test-zao-pills-rewards.py'))
helpers=importlib.util.module_from_spec(spec);spec.loader.exec_module(helpers)
member=helpers.member

CODE=r'''
using System;using System.IO;using System.Linq;using System.Collections.Generic;using Newtonsoft.Json;
static class Interface {public static class Oxide {public static string DataDirectory;}}
struct NetworkableId{public ulong Value;public NetworkableId(ulong n){Value=n;}}
class BaseNetworkable {public static Registry serverEntities=new();}
class Registry {public Dictionary<ulong,BaseEntity> all=new();public BaseEntity Find(NetworkableId id)=>all.TryGetValue(id.Value,out var e)?e:null;}
class Net {public NetworkableId ID;}
class BaseEntity:BaseNetworkable {public ulong OwnerID;public bool enableSaving,IsDestroyed;public string PrefabName="crate";public Net net;}
class NPCPlayerCorpse:BaseEntity{}
class BasePlayer:BaseEntity{public ulong userID;public bool IsNpc;}
class Timers{public void Every(float n,Action a){}}
static class SaveRestore{public static DateTime SaveCreatedTime=new DateTime(2026,10,16,0,0,0,DateTimeKind.Utc);public static string WipeId="save-a";}
static class World{public static uint Seed=100,Size=4250;}
class Test {
 string Name=>"TankChallengeLoot";bool healthy,patched=true;bool IsReady()=>healthy&&patched;
 Dictionary<ulong,Claim> claims=new();Dictionary<BaseEntity,Claim> pending=new();HashSet<BaseEntity> creating=new();
 long claimBirth;uint claimSeed,claimSize;string claimWipe;Dictionary<ulong,Claim>retiredClaims=new();bool ClaimWorldCurrent()=>true;void TrackClaim(Claim c){}void QueueCorpseConversion(NPCPlayerCorpse c){}
 ClaimStore claimStore;RecordJournal claimJournal;int nativeBatchDepth;Dictionary<string,object> nativeBatchRecords=new();Timers timer=new();
 string StatePath=>Path.Combine(Interface.Oxide.DataDirectory,Name,"claims.json");string DataPath=>Path.Combine(Interface.Oxide.DataDirectory,Name+".json");
 void IndexContainers(BaseEntity e){}void Install(){}void NextTick(Action a){}void ConvertCorpseToBag(NPCPlayerCorpse c){}void Sweep(){}void PrintError(string s){}
 static bool Tagged(BaseEntity e)=>e!=null&&(e.OwnerID>>48)==0x7A11;
 static int checks;static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 MEMBERS
 static BaseEntity Entity(ulong id){var e=new BaseEntity{net=new Net{ID=new NetworkableId(id)}};BaseNetworkable.serverEntities.all[id]=e;return e;}
 static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(args[0]);var p=new Test();
 var legacy=Entity(1);legacy.OwnerID=0x7A11000000000001;File.WriteAllText(p.DataPath,JsonConvert.SerializeObject(new Dictionary<ulong,Claim>{[1]=new Claim{Id=1,Token=legacy.OwnerID,Prefab="crate",Members=new List<ulong>{10},Filled=true}}));
 var legacyBytes=File.ReadAllBytes(p.DataPath);p.OnServerInitialized();Check(p.healthy&&p.claims.Count==0&&File.Exists(p.StatePath)&&Directory.GetFiles(Path.GetDirectoryName(p.StatePath),"*.map-review-*.json").Length==1,"unbound legacy claims are archived without binding old net IDs");
 var baseline=File.ReadAllBytes(p.StatePath);Check(p.BeginNativeRewards(),"begin native death batch");
 var boxes=new List<BaseEntity>();for(ulong i=100;i<127;i++){var e=Entity(i);boxes.Add(e);Check(p.Register(e,new ulong[]{10},true),"register pending native claim");Check(p.LootDecision(new BasePlayer{userID=10},e) is bool denied&&!denied,"uncommitted native box stays closed");}
 Check(p.claimJournal.Sequence==0&&p.claimJournal.Bytes==0&&File.ReadAllBytes(p.StatePath).SequenceEqual(baseline),"27 registrations perform no per-box disk writes inside native generation");
 Check(p.EndNativeRewards()&&p.claimJournal.Sequence==1&&p.claimJournal.Bytes<12000,"whole native death commits one bounded ownership frame");
 p.FinishNative(boxes[0]);long sealedSequence=p.claimJournal.Sequence;p.FinishNative(boxes[0]);Check(p.claimJournal.Sequence==sealedSequence,"duplicate seal performs no write");
 Check(p.LootDecision(new BasePlayer{userID=10},boxes[0])==null&&p.LootDecision(new BasePlayer{userID=20},boxes[0]) is bool outsider&&!outsider,"seal preserves snapshot claimant and excludes outsider");
 Check(p.LootDecision(new BasePlayer{userID=10},boxes[1]) is bool closed&&!closed,"other batch boxes remain closed");
 var reload=new Test();reload.OnServerInitialized();Check(reload.healthy&&reload.claims.Count==27&&reload.claims[100].Filled&&!reload.claims[101].Filled,"cold restart restores whole batch and exact sealed state");
 Check(File.ReadAllBytes(p.DataPath).SequenceEqual(legacyBytes),"migration retains legacy file for inspection");
 var cleanupSequence=reload.claimJournal.Sequence;reload.BeginNativeCleanup();foreach(var e in boxes)reload.FinishNative(e);Check(reload.EndNativeRewards()&&reload.claimJournal.Sequence==cleanupSequence+1,"cancel/reload seals remaining boxes in one durable frame");
 // Simulated interruption before the native batch reaches its durable boundary never authorizes those entities.
 Check(reload.BeginNativeRewards(),"begin interrupted batch");var interrupted=Entity(200);reload.Register(interrupted,new ulong[]{10},true);
 var cold=new Test();cold.OnServerInitialized();Check(!cold.claims.ContainsKey(200)&&cold.LootDecision(new BasePlayer{userID=10},interrupted) is bool unknown&&!unknown,"uncommitted tagged entity cannot grant loot after restart");
 // Real append failure closes access before any Filled flag can authorize loot.
 cold.BeginNativeRewards();var failed=Entity(201);cold.Register(failed,new ulong[]{10},true);var journalPath=Path.Combine(args[0],"TankChallengeLoot/claims.journal");File.Delete(journalPath);Directory.CreateDirectory(journalPath);
 Check(!cold.EndNativeRewards()&&!cold.healthy,"native batch I/O failure closes service");
 Check(cold.LootDecision(new BasePlayer{userID=10},legacy) is bool protectedOld&&!protectedOld,"storage failure closes old and new rewards");
 Console.WriteLine("PASS: "+checks+" production tank ownership migration/batch/seal checks with real temporary files");}
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
    source=(ROOT/'src/plugins/TankChallengeLoot.cs').read_text()
    names=('private sealed class Claim {','private sealed class ClaimStore','private void OnServerInitialized(', 'private void ValidateClaims(', 'private void BindClaimMap(', 'private void WriteClaimSnapshot(', 'private bool SaveClaim(', 'private bool BeginNativeRewards(', 'private bool EndNativeRewards(', 'private bool BeginNativeCleanup(', 'private Claim Find(', 'private BaseEntity Resolve(', 'private bool Register(', 'private void FinishNative(', 'private object LootDecision(')
    pieces='\n'.join(member(source,name) for name in names)+(ROOT/'src/shared/RecordJournal.cs').read_text()+(ROOT/'src/shared/MapIdentity.cs').read_text()
    tank=(ROOT/'src/plugins/TankChallenge.cs').read_text()
    prefix=member(tank,'private static bool DeathPrefix(');finalizer=member(tank,'private static void DeathFinalizer(')
    assert 'BeginNativeRewards' in prefix and 'EndNativeRewards' in finalizer
    assert finalizer.index('EndNativeRewards')<finalizer.index('SettleTank')
    with tempfile.TemporaryDirectory(prefix='tank-claim-persistence-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',pieces))
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)


if __name__=='__main__':main()
