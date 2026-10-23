#!/usr/bin/env python3
"""Production Dome ledger/registration/removal with real files and native entity doubles."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('members', ROOT / 'tools/test-zao-pills-rewards.py')
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)

CODE = r'''
using System;using System.IO;using System.Linq;using System.Globalization;using System.Collections.Generic;using Newtonsoft.Json;
static class Interface{public static class Oxide{public static string DataDirectory;}}
class BaseNetworkable{public Net net=new();}class Net{public ID ID=new();}class ID{public ulong Value;}
class BaseEntity:BaseNetworkable{public bool IsDestroyed;public ulong OwnerID;public string PrefabName="crate";}
class NPCPlayer:BaseEntity{}class NPCPlayerCorpse:BaseEntity{}
class LootContainer:BaseEntity{public Inventory inventory=new();}class Inventory{public List<int> itemList=new();}
class BasePlayer{public ulong userID=123;}
class DomeEvent{
 const string DataName="DomeEvent/state";static DomeEvent instance;Ledger ledger;RecordJournal domeJournal;bool storageHealthy,cleaning,patchesReady=true;int Errors,Indexes,Finishes;double Now=>100;
 Dictionary<ulong,Claim> dirtyClaims=new();Dictionary<ulong,BaseEntity> live=new();Dictionary<BaseEntity,Claim> pending=new(),sourceHistory=new();Dictionary<BaseEntity,double> sourceRemovalAfter=new();
 sealed class DomeContext{}bool DomeWorldMatches()=>true;DomeContext CaptureDomeContext()=>new();bool DomeContextMatches(DomeContext c,bool ending=false)=>true;void RequireDomeContext(DomeContext c,bool ending=false){}bool bindingMap;void QueueDome(Action a)=>NextTick(a);
 string DomePath=>Path.Combine(Interface.Oxide.DataDirectory,DataName+".json");Session Current=>ledger?.Current;
 void PrintError(string text){Errors++;}void IndexContainers(BaseEntity e){Indexes++;}void ForgetContainers(BaseEntity e){}void NextTick(Action action){}void Finish(bool completed,string message){Finishes++;}
 static bool IsBox(Kind kind)=>kind==Kind.InsideBox||kind==Kind.TopBox||kind==Kind.HeliBox;
 MEMBERS
 static int checks;static void Check(bool yes,string why){if(!yes)throw new Exception(why);checks++;}
 static DomeEvent Boot(){var p=new DomeEvent();p.Init();return p;}
 static DomeEvent Fresh(string root,string name){Interface.Oxide.DataDirectory=Path.Combine(root,name);Directory.CreateDirectory(Interface.Oxide.DataDirectory);var p=Boot();p.ledger.SaveIdentity="fixture-wipe";p.ledger.Current=new Session{Id="scene",Phase=Phase.Waiting,OpenUntil=3000};p.CheckpointDome(true);return p;}
 Claim NewClaim(ulong id,Kind kind=Kind.HeliBox)=>new Claim{Id=id,Token=7,EventId="scene",Prefab="crate",Kind=kind,Members=new(){123,456}};
 LootContainer Entity(ulong id){var e=new LootContainer{OwnerID=7};e.net.ID.Value=id;return e;}
 public static void Main(string[]args){string root=args[0];var p=Fresh(root,"large");for(ulong id=1000;id<101000;id++)p.ledger.Entities[id]=p.NewClaim(id,Kind.Corpse);p.CheckpointDome(true);var baseline=File.ReadAllBytes(p.DomePath);var entity=p.Entity(1);var claim=p.NewClaim(1);p.Attach(entity,claim);
 Check(p.Indexes==1&&p.live[1]==entity&&p.Find(entity)==claim,"actual native registration indexes exact entity before durable claim");
 claim.Populated=true;claim.Ready=true;p.MarkClaim(claim);p.Current.Phase=Phase.Looting;p.Current.Members=new(){123,456};p.Current.HeliBoxes.Add(1);p.Current.LootUntil=1300;p.Save();entity.inventory.itemList.Clear();p.OnEntityKill(entity);
 Check(p.domeJournal.Bytes<8192&&File.ReadAllBytes(p.DomePath).SequenceEqual(baseline),"registration, ready and native empty removal append current state/claim only beside 100000 retained records");
 var idleSnapshot=File.ReadAllBytes(p.DomePath);long idleSequence=p.domeJournal.Sequence;long idleBytes=p.domeJournal.Bytes;for(int idle=0;idle<2000;idle++)p.OnServerSave();Check(p.domeJournal.Sequence==idleSequence&&p.domeJournal.Bytes==idleBytes&&File.ReadAllBytes(p.DomePath).SequenceEqual(idleSnapshot),"2000 unchanged periodic saves append zero frames/bytes beside large history");p.Current.LootUntil=1900;p.OnServerSave();Check(p.domeJournal.Sequence==idleSequence+1&&Boot().Current.LootUntil==1900,"periodic save durably captures changed bounded current metadata");p.Current.LootUntil=1300;p.Save();var cold=Boot();Check(cold.storageHealthy&&cold.ledger.Entities.Count==100001&&cold.ledger.Entities[1].Ready&&cold.ledger.Entities[1].Empty&&cold.ledger.Entities[1].Killed&&cold.Current.Phase==Phase.Looting&&cold.Current.LootUntil==1300&&cold.Current.Members.SequenceEqual(new ulong[]{123,456}),"cold replay restores access, proven empty destruction, fixed membership and original loot deadline together");
 long seq=cold.domeJournal.Sequence;cold.CheckpointDome();cold.CheckpointDome();Check(cold.domeJournal.Sequence==seq&&cold.domeJournal.Bytes==0,"unchanged checkpoints generate no new frame");
 p=Fresh(root,"removal");entity=p.Entity(2);claim=p.NewClaim(2,Kind.Corpse);p.Attach(entity,claim);p.OnEntityKill(entity);Check(!Boot().ledger.Entities.ContainsKey(2),"native corpse destruction writes tombstone rather than resurrecting protection");
 p=Fresh(root,"replace");var old=p.NewClaim(3);p.ledger.Entities[3]=old;p.MarkClaim(old);var replacement=p.NewClaim(3);replacement.Token=9;p.ledger.Entities[3]=replacement;p.MarkClaim(replacement);p.RemoveClaim(3,old);Check(p.Save()&&Boot().ledger.Entities[3].Token==9,"late old-record removal cannot retire replacement identity");
 p=Fresh(root,"metadata");p.ledger.NextOpen=1900;p.ledger.ScheduleVersion=1;p.Current.Phase=Phase.Cancelled;Check(p.Save()&&Boot().ledger.NextOpen==1900,"schedule and terminal phase persist without touching entity history");
 p=Fresh(root,"population");entity=p.Entity(13);claim=p.NewClaim(13);p.Attach(entity,claim);Check(LootSpawnPrefix(entity)&&!LootSpawnPrefix(entity),"actual native loot prefix populates once and marks existing claim");p.Save();Check(Boot().ledger.Entities[13].Populated,"population flag from native prefix survives delta replay");
 p=Fresh(root,"coupled-access");var inside=p.NewClaim(10,Kind.InsideBox);var top=p.NewClaim(11,Kind.TopBox);p.Attach(p.Entity(10),inside);p.Attach(p.Entity(11),top);inside.Ready=top.Ready=true;p.MarkClaim(inside);p.MarkClaim(top);p.Current.Phase=Phase.Looting;p.Current.CardsFinalized=true;p.Current.TopBox=11;p.Current.LootUntil=1400;long before=p.domeJournal.Sequence;p.Save();cold=Boot();Check(p.domeJournal.Sequence==before+1&&cold.Current.CardsFinalized&&cold.ledger.Entities[10].Ready&&cold.ledger.Entities[11].Ready,"both reward access flags and settlement phase commit in one frame");
 p=Fresh(root,"attach-failure");baseline=File.ReadAllBytes(p.DomePath);string journal=Path.ChangeExtension(p.DomePath,".journal");bool failed=false;
 using(var held=new FileStream(journal,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){try{p.Attach(p.Entity(4),p.NewClaim(4));}catch{failed=true;}}
 Check(failed&&!p.storageHealthy&&!p.Save()&&!p.CheckpointDome(true)&&File.ReadAllBytes(p.DomePath).SequenceEqual(baseline)&&!Boot().ledger.Entities.ContainsKey(4),"actual append lock closes native registration, preserves snapshot and cannot invent committed claim");
 p=Fresh(root,"access-failure");entity=p.Entity(14);claim=p.NewClaim(14,Kind.InsideBox);p.Attach(entity,claim);p.Current.Phase=Phase.Looting;p.Current.LootUntil=1300;claim.Ready=true;p.MarkClaim(claim);journal=Path.ChangeExtension(p.DomePath,".journal");using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Check(!p.Save()&&Equals(p.LootDecision(new BasePlayer(),entity),false),"actual access commit failure keeps member loot closed despite in-memory ready flag");
 p=Fresh(root,"checkpoint-failure");p.Attach(p.Entity(5),p.NewClaim(5));baseline=File.ReadAllBytes(p.DomePath);journal=Path.ChangeExtension(p.DomePath,".journal");var delta=File.ReadAllBytes(journal);string directory=Interface.Oxide.DataDirectory;Interface.Oxide.DataDirectory=p.DomePath;bool saved=p.CheckpointDome(true);Interface.Oxide.DataDirectory=directory;
 Check(!saved&&!p.storageHealthy&&File.ReadAllBytes(p.DomePath).SequenceEqual(baseline)&&File.ReadAllBytes(journal).SequenceEqual(delta)&&Boot().ledger.Entities.ContainsKey(5),"actual snapshot path failure retains exact committed native claim");
 p=Fresh(root,"bad-frame");var invalid=p.NewClaim(6);invalid.Kind=(Kind)999;p.domeJournal.Append("6",invalid);baseline=File.ReadAllBytes(p.DomePath);journal=Path.ChangeExtension(p.DomePath,".journal");delta=File.ReadAllBytes(journal);cold=Boot();Check(!cold.storageHealthy&&!cold.CheckpointDome(true)&&File.ReadAllBytes(p.DomePath).SequenceEqual(baseline)&&File.ReadAllBytes(journal).SequenceEqual(delta),"checksummed invalid claim is rejected without overwriting evidence");
 p=Fresh(root,"incomplete-state");p.domeJournal.Append("state",new object());baseline=File.ReadAllBytes(p.DomePath);journal=Path.ChangeExtension(p.DomePath,".journal");delta=File.ReadAllBytes(journal);cold=Boot();Check(!cold.storageHealthy&&File.ReadAllBytes(p.DomePath).SequenceEqual(baseline)&&File.ReadAllBytes(journal).SequenceEqual(delta),"missing state fields cannot silently reset a confirmed schedule and session");
 p=Fresh(root,"invalid-state");p.domeJournal.Append("state",new SessionState{SaveIdentity="fixture-wipe",NextOpen=double.NaN});baseline=File.ReadAllBytes(p.DomePath);cold=Boot();Check(!cold.storageHealthy&&File.ReadAllBytes(p.DomePath).SequenceEqual(baseline),"non-finite schedule fails replay before checkpoint");
 p=Fresh(root,"missing");p.Attach(p.Entity(7),p.NewClaim(7));File.Delete(p.DomePath);cold=Boot();Check(!cold.storageHealthy&&!File.Exists(p.DomePath),"missing identity snapshot cannot adopt old reward log");
 p=Fresh(root,"wipe");p.Attach(p.Entity(8),p.NewClaim(8));seq=p.domeJournal.Sequence;p.ledger=new Ledger{SaveIdentity="next-wipe",Epoch=p.ledger.Epoch,Sequence=seq,NextOpen=100,ScheduleVersion=1};p.dirtyClaims.Clear();p.CheckpointDome(true);cold=Boot();Check(cold.ledger.SaveIdentity=="next-wipe"&&cold.ledger.Entities.Count==0&&cold.ledger.Sequence==seq,"wipe checkpoint cannot replay old-world claims or schedule");
 p=Fresh(root,"legacy");var legacy=new Ledger{SaveIdentity="fixture-wipe",Current=new Session{Id="scene",Phase=Phase.Looting,LootUntil=700}};legacy.Entities[9]=p.NewClaim(9);File.WriteAllText(p.DomePath,JsonConvert.SerializeObject(legacy));cold=Boot();Check(cold.storageHealthy&&cold.ledger.Epoch.Length==32&&cold.ledger.Entities[9].Token==7&&cold.Current.LootUntil==700,"legacy migration preserves token and settled deadline without reward callbacks");
 p=Fresh(root,"untagged-legacy");legacy=new Ledger{SaveIdentity="fixture-wipe"};legacy.Entities[12]=p.NewClaim(12);legacy.Entities[12].Token=0;File.WriteAllText(p.DomePath,JsonConvert.SerializeObject(legacy));baseline=File.ReadAllBytes(p.DomePath);cold=Boot();Check(!cold.storageHealthy&&File.ReadAllBytes(p.DomePath).SequenceEqual(baseline),"legacy untagged claim requires review and cannot inherit native ownership");
 p=Fresh(root,"batch-limit");for(ulong id=1;id<=4096;id++){var c=p.NewClaim(id);p.ledger.Entities[id]=c;p.MarkClaim(c);}baseline=File.ReadAllBytes(p.DomePath);Check(!p.Save()&&!p.storageHealthy&&File.ReadAllBytes(p.DomePath).SequenceEqual(baseline),"metadata plus oversized entity batch fails closed at journal key limit");

 p=Fresh(root,"historical-corpse-terminal");var oldNpc=new NPCPlayer{OwnerID=7};oldNpc.net.ID.Value=901;var oldNpcClaim=p.NewClaim(901,Kind.Npc);p.Attach(oldNpc,oldNpcClaim);p.Current.Phase=Phase.Cancelled;p.Save();
 var afterTerminal=new NPCPlayerCorpse();afterTerminal.net.ID.Value=902;p.OnCorpsePopulate(oldNpc,afterTerminal);
 Check(p.ledger.Entities[902].EventId=="scene"&&p.ledger.Entities[902].Members.SequenceEqual(new ulong[]{123,456})&&p.ledger.Entities[902].SpawnContext==null&&p.LootDecision(new BasePlayer{userID=123},afterTerminal)==null&&Equals(p.LootDecision(new BasePlayer{userID=789},afterTerminal),false),"historical NPC corpse after terminal keeps original membership without a controlled SpawnContext");
 p.ledger.Current=new Session{Id="replacement",Phase=Phase.Waiting,Members=new(){789}};p.Save();var afterReplacement=new NPCPlayerCorpse();afterReplacement.net.ID.Value=903;p.OnCorpsePopulate(oldNpc,afterReplacement);
 Check(p.ledger.Entities[903].EventId=="scene"&&p.ledger.Entities[903].Members.SequenceEqual(new ulong[]{123,456})&&p.LootDecision(new BasePlayer{userID=123},afterReplacement)==null&&Equals(p.LootDecision(new BasePlayer{userID=789},afterReplacement),false),"historical NPC corpse after replacement Session belongs to original members rather than new participants");
 var historicalDebris=p.Entity(904);p.Attach(historicalDebris,p.NewClaim(904,Kind.Debris));p.Save();
 Check(p.LootDecision(new BasePlayer{userID=123},historicalDebris)==null&&Equals(p.LootDecision(new BasePlayer{userID=789},historicalDebris),false),"historical debris after a replacement Session keeps original member access");
 cold=Boot();Check(cold.Current.Id=="replacement"&&cold.ledger.Entities[903].SpawnContext==null&&cold.LootDecision(new BasePlayer{userID=123},afterReplacement)==null&&Equals(cold.LootDecision(new BasePlayer{userID=789},afterReplacement),false)&&cold.LootDecision(new BasePlayer{userID=123},historicalDebris)==null,"real cold journal replay retains corpse/debris original protection across Session replacement");
 Console.WriteLine("PASS: "+checks+" production Dome current-claim/registration/removal/real-file/recovery/failure checks; native callbacks are doubles");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/DomeEvent.cs').read_text()
    pieces = [source.split('// BEGIN DOME PURE RULES')[1].split('\n', 1)[1].split('// END DOME PURE RULES')[0]]
    pieces += [helper.member(source, 'private sealed class ' + n) for n in ('Claim', 'Ledger', 'SessionState')]
    pieces.append('private enum Kind' + source.split('private enum Kind', 1)[1].split('\n', 1)[0])
    for name in ('Init', 'DomeMetadata', 'Save', 'MarkClaim', 'RemoveClaim', 'FiniteTime', 'ValidateSessionState', 'ValidateClaim', 'ValidateDomeLedger', 'OpenDomeJournal', 'WriteDomeSnapshot', 'OnServerSave', 'CheckpointDome', 'Attach', 'Find', 'OnEntityKill', 'OnCorpsePopulate', 'LootSpawnPrefix', 'LootDecision'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(helper.member(source, source[match.start():source.index('(', match.start()) + 1].strip()))
    pieces.append(source.split('// BEGIN DOME EVENT INDEXES')[1].split('\n', 1)[1].split('// END DOME EVENT INDEXES')[0])
    pieces.append(source.split('// BEGIN DOME SOURCE DEADLINES')[1].split('// END DOME SOURCE DEADLINES')[0])
    pieces.append((ROOT / 'src/shared/RecordJournal.cs').read_text())
    with tempfile.TemporaryDirectory(prefix='dome-journal-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(CODE.replace(' MEMBERS', '\n'.join(pieces)))
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet', '--', str(work / 'data')], check=True)


if __name__ == '__main__':
    main()
