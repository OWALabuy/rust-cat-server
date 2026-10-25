#!/usr/bin/env python3
"""Strict save precision binding with installed Epoch/IL and production real-file replay.

Startup scenarios extend the existing four production persistence harnesses. Their
native integrations remain doubles; no entity is resolved by this script's new
Bind tests. This does not simulate a running Unity server restart.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def load(name):
    spec = importlib.util.spec_from_file_location(name, ROOT / 'tools' / (name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


PURE = r'''
using System;using System.Linq;using System.Globalization;using Mono.Cecil;
class Probe{
 MEMBERS
 static int checks;static void A(bool b,string s){if(!b)throw new Exception(s);checks++;}
 static void Main(string[] args){
 var born=new DateTime(2026,10,22,10,20,30,DateTimeKind.Utc).AddTicks(1234567);
 // Execute installed pure Epoch methods, rather than mirroring their truncation.
 int epoch=Facepunch.Math.Epoch.FromDateTime(born);var restored=Facepunch.Math.Epoch.ToDateTime(epoch);
 A(restored.Kind==DateTimeKind.Utc&&restored.Ticks==born.Ticks-born.Ticks%TimeSpan.TicksPerSecond,"installed Epoch roundtrip actually loses fractional save birth ticks");
 string precise=MapIdentity.Current(born,-100,4250,"wipe-id"),whole=MapIdentity.Current(restored,-100,4250,"wipe-id");
 A(precise!=whole&&precise.Contains(".1234567Z")&&whole.Contains(".0000000Z"),"Current retains raw full ticks");
 A(MapIdentity.SameSave(precise,whole)&&MapIdentity.SameSave(whole,precise),"startup equivalence accepts native precision loss in either direction");
 foreach(int tick in new[]{0,1,9,100,9999999})A(MapIdentity.SameSave(whole,MapIdentity.Current(restored.AddTicks(tick),-100,4250,"wipe-id")),"same UTC second accepts explicit fractional precision only");
 foreach(string other in new[]{MapIdentity.Current(born,-100,4250,"other-wipe"),MapIdentity.Current(born,-101,4250,"wipe-id"),MapIdentity.Current(born,-100,4251,"wipe-id"),MapIdentity.Current(born.AddSeconds(1),-100,4250,"wipe-id"),MapIdentity.Current(born.AddSeconds(-1),-100,4250,"wipe-id")})A(!MapIdentity.SameSave(precise,other)&&!MapIdentity.SameSave(other,precise),"new wipe/seed/size/birth second is never equivalent");
 foreach(string weak in new[]{null,"","wipe-id","2026-10-22T10:20:30.1234567Z:-100:4250",precise.Replace(".1234567Z","Z"),precise.Replace(".1234567Z",".123Z"),precise.Replace(".1234567Z",".1234567+00:00"),precise.Replace(".1234567Z",".1234567"),precise.Replace(":-100:",":-0100:"),precise.Replace(":4250",":04250"),precise.Replace(":4250",":0"),precise+":extra"," "+precise,precise+" "})A(!MapIdentity.SameSave(weak,precise)&&!MapIdentity.SameSave(weak,weak),"weak/malformed/noncanonical identity cannot self-authorize binding");
 foreach(var culture in new[]{"zh-CN","ar-SA","fr-FR"}){CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo(culture);A(MapIdentity.Current(born,-100,4250,"wipe-id")==precise&&MapIdentity.SameSave(precise,whole),"raw output and startup equality are culture invariant");}CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
 using(var game=ModuleDefinition.ReadModule(args[0])){
 var save=game.Types.Single(t=>t.FullName=="SaveRestore");var write=save.Methods.Single(m=>m.Name=="WriteHeader").Body.Instructions;
 int from=Enumerable.Range(0,write.Count).Single(i=>write[i].Operand is MethodReference m&&m.DeclaringType.FullName=="Facepunch.Math.Epoch"&&m.Name=="FromDateTime");
 A(write[from-1].Operand is FieldReference f&&f.Name=="SaveCreatedTime"&&write[from+1].Operand is MethodReference writer&&writer.FullName=="System.Void System.IO.BinaryWriter::Write(System.Int32)","actual Rust header writes birth via integer Epoch seconds");
 var read=save.Methods.Single(m=>m.Name=="Load"&&m.HasBody&&m.Body.Instructions.Any(i=>i.Operand is MethodReference x&&x.Name=="ToDateTime")).Body.Instructions;
 int to=Enumerable.Range(0,read.Count).Single(i=>read[i].Operand is MethodReference m&&m.DeclaringType.FullName=="Facepunch.Math.Epoch"&&m.Name=="ToDateTime");
 A(read[to-2].Operand is MethodReference reader&&reader.FullName=="System.Int32 System.IO.BinaryReader::ReadInt32()"&&read[to-1].OpCode.Code==Mono.Cecil.Cil.Code.Conv_I8&&read[to+1].Operand is FieldReference birth&&birth.Name=="SaveCreatedTime","actual Rust load restores integer Epoch seconds before publishing SaveCreatedTime");
 }
 Console.WriteLine("PASS: "+checks+" strict MapIdentity and installed Epoch/Rust IL checks; no game native execution");
 }
}
'''

CONVOY = r'''
 SaveRestore.WipeId="precision";SaveRestore.SaveCreatedTime=new DateTime(2026,10,22,10,20,30,DateTimeKind.Utc).AddTicks(1234567);
 p=Fresh(root,"precision");p.ledger.SaveIdentity=MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId);p.Attach(p.E(701),p.R(701));p.SetCombatEvent("must-retain",1000);p.CheckpointConvoy(true);var preciseBirth=SaveRestore.SaveCreatedTime;SaveRestore.SaveCreatedTime=preciseBirth.AddTicks(-1234567);var rebound=Boot();rebound.mapBound=false;rebound.BindConvoyMap();
 Check(rebound.mapBound&&rebound.ledger.Entities.ContainsKey(701)&&rebound.Current!=null&&rebound.ledger.CombatEvents.ContainsKey("must-retain")&&rebound.ledger.SaveIdentity==MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId),"fraction-loss startup retains convoy ownership, current run and combat identities before recovery");
 Check(rebound.CheckpointConvoy(true)&&Boot().ledger.SaveIdentity==rebound.ledger.SaveIdentity&&Boot().ledger.Entities.ContainsKey(701)&&Directory.GetFiles(Path.GetDirectoryName(rebound.ConvoyPath),"*.map-review-*.json").Length==0,"normal convoy initialization checkpoint persists rebound raw identity without quarantine");
 string frozen=rebound.ledger.SaveIdentity;Check(rebound.CleanupWorldMatches(frozen),"rebound convoy cleanup exact raw matches");SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(1);Check(!rebound.CleanupWorldMatches(frozen),"running convoy fence still rejects a one-tick world change");rebound.BindConvoyMap();Check(rebound.ledger.SaveIdentity!=frozen&&rebound.ledger.Entities.ContainsKey(701),"startup-only fractional equivalence does not alter ownership");
 Check(rebound.CheckpointConvoy(true),"persist reverse precision baseline");string oldPath=rebound.ConvoyPath;var stable=File.ReadAllBytes(oldPath);SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(1);string oldRoot=Interface.Oxide.DataDirectory;Interface.Oxide.DataDirectory=oldPath;bool bindFailed=false;int oldIndexes=rebound.Indexes;try{rebound.BindConvoyMap();}catch(IOException){bindFailed=true;}Check(bindFailed&&!rebound.mapBound&&!rebound.healthy&&rebound.Indexes==oldIndexes,"rebound convoy bind itself fails before world access if normalization snapshot cannot commit");Interface.Oxide.DataDirectory=oldRoot;Check(File.ReadAllBytes(oldPath).SequenceEqual(stable)&&Boot().ledger.Entities.ContainsKey(701),"failed rebind snapshot preserves authoritative ownership for retry");
'''

COMBAT = r'''
 SaveRestore.WipeId="precision";SaveRestore.SaveCreatedTime=new DateTime(2026,10,22,10,20,30,DateTimeKind.Utc).AddTicks(1234567);
 p=Fresh(root,"precision");p.ledger.SaveIdentity=MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId);r=R(701);p.TrackCombatRecord(r);p.Save(r);p.Save(force:true);SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(-1234567);var rebound=Boot();rebound.BindCombatMap();
 Check(rebound.ledger.Entities.ContainsKey(701)&&rebound.ledger.SaveIdentity==MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId)&&rebound.resolutions==0,"fraction-loss bind retains native boss/reward identity before any entity resolution");
 Check(rebound.Save(force:true)&&Boot().ledger.Entities.ContainsKey(701)&&Boot().ledger.SaveIdentity==rebound.ledger.SaveIdentity&&Directory.GetFiles(Path.GetDirectoryName(rebound.CombatPath),"*.map-review-*.json").Length==0,"combat normal cold checkpoint persists raw identity without quarantine");
 Check(rebound.CleanupMapMatches(),"rebound combat cleanup exact raw matches");SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(1);Check(!rebound.CleanupMapMatches(),"running combat cleanup still rejects a one-tick change");snapshot=Read(rebound.CombatPath);using(var locked=new FileStream(rebound.CombatPath+".new",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){bool bindFailed=false;try{rebound.BindCombatMap();}catch(IOException){bindFailed=true;}Check(bindFailed&&rebound.resolutions==0,"real normalization lock fails inside combat Bind before entity resolution");rebound.OnServerInitialized();Check(rebound.combatStorageFailed&&!rebound.healthy&&!rebound.initialized&&rebound.resolutions==0&&rebound.protection==0&&rebound.ledger==null,"production combat startup closes before maintenance when rebound identity is not durable");}Check(Read(rebound.CombatPath).SequenceEqual(snapshot)&&Boot().ledger.Entities.ContainsKey(701),"failed rebind keeps prior combat ownership durable");
'''

TANK = r'''
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"precision");Directory.CreateDirectory(Interface.Oxide.DataDirectory);SaveRestore.WipeId="precision";SaveRestore.SaveCreatedTime=new DateTime(2026,10,22,10,20,30,DateTimeKind.Utc).AddTicks(1234567);var precise=new Test();precise.OnServerInitialized();var owned=Entity(701);owned.OwnerID=0x7A11000000000001;Check(precise.Register(owned,new ulong[]{10},true),"precision baseline native claim commits");precise.FinishNative(owned);SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(-1234567);var rebound=new Test();rebound.OnServerInitialized();
 Check(rebound.healthy&&rebound.claims.ContainsKey(701)&&rebound.claims[701].Filled&&rebound.LootDecision(new BasePlayer{userID=10},owned)==null&&rebound.LootDecision(new BasePlayer{userID=20},owned) is false,"fraction-loss cold init retains filled tank loot and exact claimant protection");Check(JsonConvert.DeserializeObject<ClaimStore>(File.ReadAllText(rebound.StatePath)).SaveIdentity==MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId)&&Directory.GetFiles(Path.GetDirectoryName(rebound.StatePath),"*.map-review-*.json").Length==0,"tank normal initialization persists current raw identity without archive");
 var stable=File.ReadAllBytes(rebound.StatePath);SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(1);var blockedTank=new Test();using(var locked=new FileStream(rebound.StatePath+".new",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))blockedTank.OnServerInitialized();Check(!blockedTank.healthy&&blockedTank.claims.ContainsKey(701)&&File.ReadAllBytes(rebound.StatePath).SequenceEqual(stable),"rebind snapshot lock closes tank service while retaining original claims");
'''

RAID = r'''
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"precision");Directory.CreateDirectory(Interface.Oxide.DataDirectory);SaveRestore.WipeId="precision";SaveRestore.SaveCreatedTime=new DateTime(2026,10,22,10,20,30,DateTimeKind.Utc).AddTicks(1234567);var same=Boot();same.BindRaidMap();var active=Add(same,"keep-active",777,"active");var due=Add(same,"keep-refund",888,"refund_due");same.ledger.Cooldowns[777]=1234;same.ledger.PublicNext["easy/0"]=5678;same.purchaseJournal.Checkpoint(same.WritePurchaseSnapshot,true);SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(-1234567);var rebound=Boot();rebound.BindRaidMap();
 Check(rebound.FindPurchase("keep-active").State=="active"&&rebound.FindPurchase("keep-refund").State=="refund_due"&&rebound.ledger.Cooldowns[777]==1234&&rebound.ledger.PublicNext["easy/0"]==5678&&rebound.refundWork.Count==1&&rebound.HasOpenRaid(777),"fraction-loss startup keeps raid poll/refund work, cooldowns and exact states");Check(Boot().ledger.SaveIdentity==MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId)&&Directory.GetFiles(Interface.Oxide.DataDirectory,"*.map-review-*.json").Length==0,"raid bind immediately durably normalizes raw identity before readiness");
 string stablePath=Path.Combine(Interface.Oxide.DataDirectory,Name+".json");var stableBytes=File.ReadAllBytes(stablePath);SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(1);var lockedRaid=Boot();lockedRaid.initialized=false;using(var locked=new FileStream(stablePath+".tmp",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))lockedRaid.OnServerInitialized();Check(lockedRaid.ledgerFailed&&!lockedRaid.initialized&&File.ReadAllBytes(stablePath).SequenceEqual(stableBytes)&&Boot().FindPurchase("keep-active").State=="active","real rebind write failure stops raid startup without changing purchase evidence");
'''


def pure(dotnet):
    with tempfile.TemporaryDirectory(prefix='map-identity-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(PURE.replace(' MEMBERS', (ROOT / 'src/shared/MapIdentity.cs').read_text()))
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        refs = [ROOT / 'RustDedicated_Data/Managed' / name for name in ('Newtonsoft.Json.dll', 'Facepunch.Unity.dll')]
        refs.append(ROOT / 'carbon/managed/lib/Mono.Cecil.dll')
        references = ''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in refs)
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup>' + references + '</ItemGroup></Project>')
        subprocess.run([dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet', '--', str(ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll')], check=True)


def persistence(dotnet):
    for name, addition, plugin, extra in (
        ('test-convoy-persistence', CONVOY, 'ConvoyEvent', 'private bool CleanupWorldMatches('),
        ('test-mobile-combat-persistence', COMBAT, 'MobileEventCombat', None),
        ('test-tank-loot-persistence', TANK, 'TankChallengeLoot', None),
        ('test-kitty-raid-persistence', RAID, 'KittyRaidExtensions', 'private void OnServerInitialized('),
    ):
        module = load(name)
        marker = ' Console.WriteLine("PASS: '
        assert module.CODE.count(marker) == 1, name
        # Tank's production native world values are uint. Match its signed map
        # identity conversion without depending on each host fixture's int/uint.
        addition = addition.replace('World.Seed,World.Size', 'unchecked((int)World.Seed),unchecked((int)World.Size)')
        module.CODE = module.CODE.replace(marker, addition + marker)
        if extra:
            source = (ROOT / 'src/plugins' / (plugin + '.cs')).read_text()
            helpers = getattr(module, 'helper', getattr(module, 'helpers', None))
            member = helpers.member(source, extra)
            if plugin == 'KittyRaidExtensions':
                member += '\nclass MapTimer{public void Every(float n,Action a){}}MapTimer timer=new();class MapSettings{public float ZoneCheckSeconds=1;}MapSettings settings=new();void Tick(){}void EnforceZones(){}\n'
            module.CODE = module.CODE.replace(' MEMBERS', member + '\n MEMBERS')
        sys.argv = [name, '--dotnet', dotnet]
        module.main()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    pure(args.dotnet)
    persistence(args.dotnet)
