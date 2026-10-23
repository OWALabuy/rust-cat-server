#!/usr/bin/env python3
"""Production convoy current-record journal and cargo codecs with temporary real files.

Optional --legacy-read-only validates a supplied old JSON without writing any
data files; it reports no stored IDs, positions, membership or text values.
"""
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
using System;using System.IO;using System.Linq;using System.Collections.Generic;using Newtonsoft.Json;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public float magnitude=>throw new Exception("computed vector property");}
struct Quaternion{public float x,y,z,w;public Quaternion(float a,float b,float c,float d){x=a;y=b;z=c;w=d;}public Quaternion normalized=>throw new Exception("computed quaternion property");}
static class Interface{public static class Oxide{public static string DataDirectory;}}
class BaseNetworkable{public Net net=new();}class Net{public Id ID=new();}class Id{public ulong Value;}
class BaseEntity:BaseNetworkable{public string PrefabName="owned";public ulong OwnerID=7;public BaseEntity Parent;public BaseEntity GetParentEntity()=>Parent;}
class ScientistNPC:BaseEntity{}class LootContainer:BaseEntity{public Inventory inventory=new();}class Inventory{public List<int> itemList=new();}class HitInfo{}
static class SaveRestore{public static DateTime SaveCreatedTime=new DateTime(2026,10,16,0,0,0,DateTimeKind.Utc);public static string WipeId="save-a";}
static class World{public static int Seed=100,Size=4250;}
class Test{
 const string DataFile="ConvoyEvent/ledger";static Test instance;Ledger ledger;RecordJournal convoyJournal;bool healthy,cleaning,spawning,AttackAllowed=true,mapBound=true;int Errors,Indexes,Finishes,Completed;double Now=>1000;double nextContactRefresh=50;
 class ConfigStub{public T ReadObject<T>()=>(T)(object)new Settings();}ConfigStub Config=new();Settings settings;
 Dictionary<ulong,Record> dirtyRecords=new();Dictionary<string,object> dirtyCombatEvents=new();Dictionary<ulong,BaseEntity> live=new();Dictionary<BaseEntity,Record> pending=new(),npcHistory=new();Queue<Action> ticks=new();
 string ConvoyPath=>Path.Combine(Interface.Oxide.DataDirectory,DataFile+".json");Run Current=>ledger?.Current;
 void PrintError(string message){Errors++;}void IndexContainers(BaseEntity e){Indexes++;}void ForgetContainers(BaseEntity e){}void NextTick(Action action){ticks.Enqueue(action);}bool GuardAttack(BaseEntity e,Record r,HitInfo hit)=>AttackAllowed;void Finish(string reason){Finishes++;}void TryComplete(){Completed++;}
 MEMBERS
 static int checks;static void Check(bool yes,string why){if(!yes)throw new Exception(why);checks++;}
 static Test Boot(){var p=new Test();p.Init();return p;}
 static Test Fresh(string root,string name){Interface.Oxide.DataDirectory=Path.Combine(root,name);Directory.CreateDirectory(Interface.Oxide.DataDirectory);var p=Boot();p.ledger.Current=new Run{Id="scene",Phase=Phase.Battle,Members=new(){10,20}};p.CheckpointConvoy(true);return p;}
 Record R(ulong id,string kind="npc")=>new Record{Id=id,Token=7,Event="scene",Prefab="owned",Kind=kind,Members=new(){10,20}};
 ScientistNPC E(ulong id){var e=new ScientistNPC();e.net.ID.Value=id;return e;}
 public static void Main(string[]args){
 if(args.Length>1&&args[1]=="--legacy-read-only"){try{var read=new Test{ledger=JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(args[0]))};read.ValidateConvoyLedger();Console.WriteLine("PASS: supplied legacy convoy JSON validates; no data files written and no stored values reported");}catch(Exception ex){Console.WriteLine("FAIL: supplied legacy structure rejected ("+ex.GetType().Name+"); no files written");Environment.ExitCode=1;}return;}
 string root=args[0];var p=Fresh(root,"large");for(ulong id=1000;id<101000;id++){p.ledger.Entities[id]=p.R(id,"corpse");p.ledger.CombatEvents["history-"+id]=1000;}p.CheckpointConvoy(true);var baseline=File.ReadAllBytes(p.ConvoyPath);p.Current.Npcs.Add(1);var npc=p.E(1);var rec=p.R(1);p.Attach(npc,rec);var cargo=new LootContainer();cargo.net.ID.Value=2;var mount=p.R(2,"box");p.Attach(cargo,mount);mount.HasCargoMount=true;mount.CargoParent=31;mount.CargoLocalPosition=new Vector3(1.25f,-2.5f,3);mount.CargoLocalRotation=new Quaternion(0,.70710677f,0,.70710677f);mount.Filled=true;p.MarkConvoyRecord(mount);p.Save();p.OnEntityDeath(npc,new HitInfo());p.SetCombatEvent("current",1000);p.Current.PatrolSeconds=17;p.Save();
 Check(p.convoyJournal.Bytes<16384&&File.ReadAllBytes(p.ConvoyPath).SequenceEqual(baseline),"native registration, cargo mount, NPC death and event time write current deltas beside 100000 records and combat events");var idleSnapshot=File.ReadAllBytes(p.ConvoyPath);long idleSequence=p.convoyJournal.Sequence;long idleBytes=p.convoyJournal.Bytes;for(int idle=0;idle<2000;idle++)p.OnServerSave();Check(p.convoyJournal.Sequence==idleSequence&&p.convoyJournal.Bytes==idleBytes&&File.ReadAllBytes(p.ConvoyPath).SequenceEqual(idleSnapshot),"2000 unchanged periodic saves append zero frames/bytes beside large history");p.Current.PatrolSeconds=19;p.OnServerSave();Check(p.convoyJournal.Sequence==idleSequence+1&&Boot().Current.PatrolSeconds==19,"periodic save durably captures changed bounded current metadata");p.Current.PatrolSeconds=17;p.Save();var cold=Boot();var restored=cold.ledger.Entities[2];Check(cold.healthy&&cold.ledger.Entities.Count==100002&&cold.ledger.CombatEvents.Count==100001&&cold.Current.Defeated.Contains(1)&&cold.Current.PatrolSeconds==17&&restored.Filled&&restored.CargoParent==31&&restored.CargoLocalPosition.y==-2.5f&&restored.CargoLocalRotation.w==mount.CargoLocalRotation.w,"cold replay preserves parent, finite quaternion/position, population, members and progress");Check(!File.ReadAllText(p.ConvoyPath).Contains("normalized")&&!File.ReadAllText(p.ConvoyPath).Contains("magnitude"),"new persisted records exclude Unity computed properties");baseline=File.ReadAllBytes(cold.ConvoyPath);cold.CheckpointConvoy();cold.CheckpointConvoy();Check(File.ReadAllBytes(cold.ConvoyPath).SequenceEqual(baseline),"unchanged checkpoint does not rewrite file");
 p=Fresh(root,"active-save");p.Current.PatrolSeconds=18;p.OnServerSave();Check(Boot().Current.PatrolSeconds==18,"server save captures active RAM-only patrol time even without a new journal frame");
 p=Fresh(root,"event-retirement");for(int i=0;i<300;i++)p.ledger.CombatEvents["old-"+i]=1;p.CheckpointConvoy(true);baseline=File.ReadAllBytes(p.ConvoyPath);long sequence=p.convoyJournal.Sequence;foreach(string id in p.ledger.CombatEvents.Keys.ToArray())p.SetCombatEvent(id,null);p.Save();Check(p.convoyJournal.Sequence==sequence+3&&p.dirtyCombatEvents.Count==0&&File.ReadAllBytes(p.ConvoyPath).SequenceEqual(baseline)&&Boot().ledger.CombatEvents.Count==0,"300 event retirements submit bounded metadata batches and replay exact deletions without a whole-file rewrite");
 p=Fresh(root,"native-population");cargo=new LootContainer();cargo.net.ID.Value=3;rec=p.R(3,"box");p.pending[cargo]=rec;Check(SpawnLootPrefix(cargo)&&!SpawnLootPrefix(cargo),"actual native cargo prefix permits one population only");p.Attach(cargo,rec);Check(Boot().ledger.Entities[3].Populated,"native initial population flag survives registration replay");
 p=Fresh(root,"ordinary-kill");p.OnEntityKill(new BaseEntity());Check(p.convoyJournal.Bytes==0,"unowned native kill writes no convoy state");
 p=Fresh(root,"body-removal");cargo=new LootContainer();cargo.net.ID.Value=4;rec=p.R(4,"corpse");p.Attach(cargo,rec);p.OnEntityKill(cargo);Check(!Boot().ledger.Entities.ContainsKey(4),"actual body destruction persists exact tombstone");
 p=Fresh(root,"old-callback");npc=p.E(5);rec=p.R(5);p.Attach(npc,rec);var replacement=p.R(5,"corpse");replacement.Token=9;var newEntity=p.E(5);newEntity.OwnerID=9;p.Attach(newEntity,replacement);p.Current.Id="new-scene";p.AttackAllowed=false;p.OnEntityDeath(npc,new HitInfo());p.OnEntityKill(npc);Check(p.Finishes==0&&ReferenceEquals(p.live[5],newEntity)&&ReferenceEquals(p.ledger.Entities[5],replacement),"old NPC history callback cannot cancel a new scene or retire same-ID replacement live/record state");
 p=Fresh(root,"append-failure");baseline=File.ReadAllBytes(p.ConvoyPath);string journal=Path.ChangeExtension(p.ConvoyPath,".journal");bool failed=false;using(var held=new FileStream(journal,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){try{p.Attach(p.E(6),p.R(6));}catch{failed=true;}}Check(failed&&!p.healthy&&!p.Save()&&!p.CheckpointConvoy(true)&&File.ReadAllBytes(p.ConvoyPath).SequenceEqual(baseline)&&!Boot().ledger.Entities.ContainsKey(6),"real registration append failure closes storage without inventing durable ownership or overwriting snapshot");
 p=Fresh(root,"snapshot-failure");p.Attach(p.E(7),p.R(7));baseline=File.ReadAllBytes(p.ConvoyPath);journal=Path.ChangeExtension(p.ConvoyPath,".journal");var delta=File.ReadAllBytes(journal);string directory=Interface.Oxide.DataDirectory;Interface.Oxide.DataDirectory=p.ConvoyPath;bool saved=p.CheckpointConvoy(true);Interface.Oxide.DataDirectory=directory;Check(!saved&&!p.healthy&&File.ReadAllBytes(p.ConvoyPath).SequenceEqual(baseline)&&File.ReadAllBytes(journal).SequenceEqual(delta)&&Boot().ledger.Entities.ContainsKey(7),"real snapshot path failure preserves committed delta");
 p=Fresh(root,"bad-rotation");rec=p.R(8);rec.CargoLocalRotation.w=float.NaN;p.convoyJournal.Append("8",rec);baseline=File.ReadAllBytes(p.ConvoyPath);journal=Path.ChangeExtension(p.ConvoyPath,".journal");delta=File.ReadAllBytes(journal);cold=Boot();Check(!cold.healthy&&cold.ledger==null&&File.ReadAllBytes(p.ConvoyPath).SequenceEqual(baseline)&&File.ReadAllBytes(journal).SequenceEqual(delta),"invalid checked rotation closes before any recovery or checkpoint and retains evidence");
 p=Fresh(root,"missing-state");p.convoyJournal.Append("state",new object());baseline=File.ReadAllBytes(p.ConvoyPath);cold=Boot();Check(!cold.healthy&&File.ReadAllBytes(p.ConvoyPath).SequenceEqual(baseline),"missing state fields cannot reset current battle");
 p=Fresh(root,"event-type");p.convoyJournal.Append("e:bad","1000");baseline=File.ReadAllBytes(p.ConvoyPath);cold=Boot();Check(!cold.healthy&&File.ReadAllBytes(p.ConvoyPath).SequenceEqual(baseline),"non-numeric event delta does not silently convert to a timestamp");
 p=Fresh(root,"missing-identity");p.Attach(p.E(9),p.R(9));File.Delete(p.ConvoyPath);cold=Boot();Check(!cold.healthy&&!File.Exists(p.ConvoyPath),"missing snapshot cannot adopt old journal");
 p=Fresh(root,"legacy-shape");string legacy="{\"Entities\":{\"10\":{\"Id\":10,\"Token\":7,\"Event\":\"scene\",\"Prefab\":\"owned\",\"Kind\":\"box\",\"HasCargoMount\":true,\"CargoParent\":31,\"CargoLocalPosition\":{\"x\":1,\"y\":2,\"z\":3,\"magnitude\":4},\"CargoLocalRotation\":{\"x\":0,\"y\":0,\"z\":0,\"w\":1,\"normalized\":{\"x\":0,\"y\":0,\"z\":0,\"w\":1},\"eulerAngles\":{\"x\":0,\"y\":0,\"z\":0}}}}}";File.WriteAllText(p.ConvoyPath,legacy);cold=Boot();Check(cold.healthy&&cold.ledger.Epoch.Length==32&&cold.ledger.Entities[10].CargoLocalRotation.w==1&&cold.ledger.Entities[10].CargoLocalPosition.z==3,"legacy runtime xyz/xyzw plus computed metadata migrates without applying or serializing computed values");
 p=Fresh(root,"new-map");p.ledger.SaveIdentity=MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId);p.Attach(p.E(77),p.R(77));p.SetCombatEvent("old",1000);p.CheckpointConvoy(true);SaveRestore.WipeId="save-b";p.mapBound=false;p.BindConvoyMap();Check(p.mapBound&&p.ledger.Entities.Count==0&&p.ledger.Current==null&&p.ledger.CombatEvents.Count==0&&Directory.GetFiles(Path.GetDirectoryName(p.ConvoyPath),"*.map-review-*.json").Length==1,"same-seed new save archives old cargo, route and combat state before restoring any entity");var bound=File.ReadAllBytes(p.ConvoyPath);p.BindConvoyMap();Check(File.ReadAllBytes(p.ConvoyPath).SequenceEqual(bound),"same-save binding is idempotent");
 Console.WriteLine("PASS: "+checks+" production convoy current-record/cargo/event/real-file/failure/lifecycle checks; native APIs are doubles");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--legacy-read-only', type=Path)
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/ConvoyEvent.cs').read_text()
    rules = source[source.index('        public enum Phase'):source.index('        public sealed class Record')]
    rules = '\n'.join(line for line in rules.splitlines() if 'private TierSpec CurrentTier =>' not in line)
    pieces = [rules]
    pieces += [helper.member(source, access + ' sealed class ' + name) for access, name in (('public', 'Record'), ('public', 'Ledger'), ('public', 'Settings'), ('private', 'ConvoyState'), ('private', 'CargoJson'))]
    names = ('Init', 'BindConvoyMap', 'Save', 'MarkConvoyRecord', 'RemoveConvoyRecord', 'SetCombatEvent', 'ConvoyMetadata', 'FiniteConvoy', 'ConvoyTier', 'ValidateConvoyState', 'ValidateConvoyRecord', 'ValidateConvoyLedger', 'OpenConvoyJournal', 'WriteConvoySnapshot', 'CheckpointConvoy', 'OnServerSave', 'Attach', 'FindExact', 'Find', 'OnEntityKill', 'OnEntityDeath', 'SpawnLootPrefix')
    for name in names:
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(helper.member(source, source[match.start():source.index('(', match.start()) + 1].strip()))
    pieces.append(source.split('// BEGIN CONVOY EVENT VIEWS')[1].split('\n', 1)[1].split('// END CONVOY EVENT VIEWS')[0])
    pieces.append((ROOT / 'src/shared/RecordJournal.cs').read_text() + (ROOT / 'src/shared/MapIdentity.cs').read_text())
    with tempfile.TemporaryDirectory(prefix='convoy-journal-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(CODE.replace(' MEMBERS', '\n'.join(pieces)))
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        refs = (ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll', ROOT / 'RustDedicated_Data/Managed/Rust.Global.dll')
        references = ''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in refs)
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414</NoWarn></PropertyGroup><ItemGroup>' + references + '</ItemGroup></Project>')
        options = [str(args.legacy_read_only.resolve()), '--legacy-read-only'] if args.legacy_read_only else [str(work / 'data')]
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet', '--'] + options, check=True)


if __name__ == '__main__':
    main()
