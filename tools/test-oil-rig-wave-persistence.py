#!/usr/bin/env python3
"""Production oil-rig run journal migration and failure checks with temporary real files."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
# These legacy persistence/refund fixtures execute the real journal and forced IO.
# Background admission is delegated; full scheduling/publication is covered by
# test-oil-rig-frozen-checkpoint.py with the complete production adapter.
LEGACY_CHECKPOINT_STUBS = r'''
 private string PreviousRunJournalPath=>Path.ChangeExtension(statePath,".journal")+".previous";
 int CheckpointRequests;void CancelRunCheckpoint(){}void RequestRunCheckpoint(){CheckpointRequests++;}
'''
CODE=r'''
using System;using System.IO;using System.Text;using System.Globalization;using System.Linq;using System.Collections.Generic;using Newtonsoft.Json;
static class SaveRestore{public static string WipeId="world-a";}
static class Interface{public static class Oxide{public static string DataDirectory;}}
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public string Computed=>throw new Exception("Unity computed properties must not be serialized");}
class Test{
 bool RuntimeCurrent=>ReferenceEquals(instance,this);void ClaimRuntime(){}
 const string DataName="OilRigWaves/state";static Test instance;State data;RecordJournal runJournal;string statePath;bool ioFailed;Dictionary<string,int> runPositions=new();static int checks,snapshots;void PrintError(string message){}
 bool DispatchPersistenceWorldValid()=>true; // No dispatch plans in this persistence/refund-only fixture.
 MEMBERS
 static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static Test Boot(){var p=new Test();p.Init();return p;}
 static Run Make(string id){return new Run{Id=id,SiteId="large",MapId="world-a",Owner=123,Members=new(){123,456},Layout=new Layout(),Origin=new Point(new Vector3(1,2,3)),MainId=9,NativeRegistered=true,Progress=new Progress{Phase=Phase.Finished,SettlementCommitted=true},Entities=new(){new EntityRecord{Id=9,Prefab="native-main",Kind="main",Position=new Point(new Vector3(4,5,6))}}};}
 static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(Path.Combine(args[0],"OilRigWaves"));var legacy=new State{MapId="world-a"};for(int i=0;i<10000;i++)legacy.Runs.Add(Make("history-"+i));string file=Path.Combine(args[0],DataName+".json"),journal=Path.ChangeExtension(file,".journal");File.WriteAllText(file,JsonConvert.SerializeObject(legacy));var p=Boot();Check(!p.ioFailed&&p.data.Epoch.Length==32&&p.data.Runs.Count==10000,"legacy runs retain native identity, membership and settlement during migration");var snapshot=File.ReadAllBytes(file);int before=snapshots;var current=Make("current");current.Progress.Phase=Phase.Prepared;current.Progress.SettlementCommitted=false;p.data.Runs.Add(current);Check(p.Save(current),"new current run writes before card consumption");current.Progress.Consumed=true;current.Progress.Phase=Phase.AwaitingActivation;Check(p.Save(current)&&p.runJournal.Bytes<8192&&snapshots==before&&File.ReadAllBytes(file).SequenceEqual(snapshot),"two current-run states stay below 8 KiB beside 10000 historical scenes without full snapshot");
 var cold=Boot();var run=cold.data.Runs.Last();Check(run.Id=="current"&&run.Progress.Consumed&&run.Progress.Phase==Phase.AwaitingActivation&&run.NativeRegistered&&run.MainId==9&&run.Members.SequenceEqual(new ulong[]{123,456})&&run.Entities[0].Position.Vector.z==6,"replay restores payment stage, member protection, original crate identity and geometry together");before=snapshots;cold.Save();cold.Save();Check(snapshots==before,"unchanged explicit checkpoints skip full historical serialization");
 run.Refund=RefundStatus.Prepared;run.RefundUid=777;run.Progress.Phase=Phase.Cancelled;cold.Save(run);var interrupted=Boot();Check(interrupted.data.Runs.Last().Refund==RefundStatus.Prepared&&interrupted.data.Runs.Last().RefundUid==777,"interrupted refund remains exact prepared intent, never silently pending or delivered");
 run=interrupted.data.Runs.Last();run.Progress.Phase=Phase.Settling;run.Progress.SettlementCommitted=true;interrupted.Save(run);snapshot=File.ReadAllBytes(file);using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){run.RewardsApplied=true;Check(!interrupted.Save(run)&&interrupted.ioFailed,"real append lock failure stops settlement advancement");Check(!interrupted.Save(null,true),"failed storage cannot overwrite snapshot with uncertain completion");}Check(File.ReadAllBytes(file).SequenceEqual(snapshot),"failed append preserves original authoritative snapshot");var restored=Boot();Check(restored.data.Runs.Last().Progress.Phase==Phase.Settling&&!restored.data.Runs.Last().RewardsApplied,"cold state retains confirmed settlement intent instead of invented rewards");
 restored.data.KnownCardSkins[99]="easy";restored.runJournal.Append("cards",restored.data.KnownCardSkins);var cards=Boot();Check(cards.data.KnownCardSkins[99]=="easy","card identity metadata replays independently from scene history");
 cards.data.Runs.Last().Reason="corruption-fixture";cards.Save(cards.data.Runs.Last());var bytes=File.ReadAllBytes(journal);bytes[12]^=1;File.WriteAllBytes(journal,bytes);snapshot=File.ReadAllBytes(file);var broken=Boot();Check(broken.ioFailed&&!broken.Save(null,true)&&File.ReadAllBytes(file).SequenceEqual(snapshot)&&File.ReadAllBytes(journal).SequenceEqual(bytes),"corrupt journal closes state and preserves both files through cleanup saves");File.Delete(file);broken=Boot();Check(broken.ioFailed&&!File.Exists(file)&&File.ReadAllBytes(journal).SequenceEqual(bytes),"missing snapshot cannot discard an unbound settlement journal");
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"semantic");Directory.CreateDirectory(Interface.Oxide.DataDirectory);var semantic=Boot();var invalid=Make("invalid");invalid.Progress.Phase=(Phase)999;semantic.runJournal.Append("r:invalid",invalid);string semanticFile=Path.Combine(Interface.Oxide.DataDirectory,DataName+".json"),semanticJournal=Path.ChangeExtension(semanticFile,".journal");snapshot=File.ReadAllBytes(semanticFile);bytes=File.ReadAllBytes(semanticJournal);var rejected=Boot();Check(rejected.ioFailed&&!rejected.Save(null,true)&&File.ReadAllBytes(semanticFile).SequenceEqual(snapshot)&&File.ReadAllBytes(semanticJournal).SequenceEqual(bytes),"semantic replay failure cannot checkpoint an unrecognized event phase or truncate evidence");
 Console.WriteLine("PASS: "+checks+" production oil-rig real-file migration/current-run/native/refund/recovery/failure checks");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/OilRigWaves.cs').read_text();pieces=[source.split('// BEGIN PURE EVENT RULES')[1].split('\n',1)[1].split('// END PURE EVENT RULES')[0]]
    pieces += [helper.member(source,'private sealed class '+n)for n in ('Point','Layout','EntityRecord','Run','State')]
    for name in ('SetRunView','IndexRunViews','RebuildRunViews','PlayerRefunds','LatestMemberRun','ValidateState','ReplayRun','WriteStateSnapshot','OpenRunJournal','Init','Save'):
        match=re.search(r'^        private [^\n]+\b'+name+r'\(',source,re.M);pieces.append(helper.member(source,source[match.start():source.index('(',match.start())+1].strip()))
    pieces.append(source.split('// BEGIN RIG SAVE BOUNDARY')[1].split('// END RIG SAVE BOUNDARY')[0]);pieces.append(source.split('// BEGIN RIG LIVE VIEWS')[1].split('// END RIG LIVE VIEWS')[0]);pieces.append(re.search(r'^        private bool IsActive[^\n]+',source,re.M).group());pieces.append((ROOT/'src/shared/RecordJournal.cs').read_text());pieces.append((ROOT/'src/shared/FrozenJournalCheckpoint.cs').read_text());pieces.append(LEGACY_CHECKPOINT_STUBS);program=CODE.replace(' MEMBERS','\n'.join(pieces)).replace('data.Sequence = sequence;','snapshots++;data.Sequence = sequence;')
    with tempfile.TemporaryDirectory(prefix='rig-journal-tests-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(program);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'));(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)
if __name__=='__main__':main()
