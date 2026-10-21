#!/usr/bin/env python3
"""Real temporary-file migration and per-entity persistence for production harvest methods."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',Path(__file__).with_name('test-zao-pills-rewards.py'))
helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
member=helper.member

CODE=r'''
using System;using System.IO;using System.Collections.Generic;using System.Globalization;using System.Linq;using Newtonsoft.Json;
static class Interface {public static class Oxide {public static string DataDirectory;}}
class Test {
 static Test harvestInstance;HarvestData harvestData=new();RecordJournal harvestJournal;bool harvestDirty,harvestStorageFailed,ready=true;
 bool HarvestReady=>ready&&harvestData!=null&&!harvestStorageFailed;string CurrentWipe="world";
 string HarvestStatePath=>Path.Combine(Interface.Oxide.DataDirectory,"ZaoPills/harvesting.json");
 Dictionary<string,HashSet<string>> harvestSettledByEntity=new();LinkedList<string> harvestTracked=new();Dictionary<string,LinkedListNode<string>> harvestTrackedNodes=new();HashSet<string> pendingLoot=new();
 void ClearOrganEntity(string e){}void ClearOrganProgress(){}void PrintError(string s){}void PrintWarning(string s){}
 int snapshots;static int checks;static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 MEMBERS
 static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(Path.Combine(args[0],"ZaoPills"));var p=new Test();
 File.WriteAllText(p.HarvestStatePath,"{\"Wipe\":\"world\",\"Settled\":[\"node:100:stage1\"],\"Cultivated\":[\"200\"],\"Corpses\":{\"300\":{\"Prefab\":\"animal\",\"Adult\":true,\"Owner\":10}}}");
 p.InitHarvesting();Check(p.HarvestReady&&p.harvestData.Settled.Contains("node:100:stage1")&&p.harvestData.Cultivated.Contains("200")&&p.harvestData.Corpses["300"].Owner==10,"legacy source/settlement snapshot preserved");
 var baseline=File.ReadAllBytes(p.HarvestStatePath);int snapshots=p.snapshots;
 Check(p.HarvestOnce("node:100:stage2")&&!p.HarvestOnce("node:100:stage2"),"one reward per exact stage");
 Check(p.harvestJournal.Sequence==1&&p.snapshots==snapshots&&File.ReadAllBytes(p.HarvestStatePath).SequenceEqual(baseline),"hot stage append never rewrites full harvest state");
 var reload=new Test();reload.InitHarvesting();Check(reload.harvestData.Settled.Contains("node:100:stage2")&&reload.harvestData.Cultivated.Contains("200"),"crash after durable intent retains exactly rolled stages and plant provenance");
 reload.HarvestForgetEntity("100");reload.SaveHarvestState();var cold=new Test();cold.InitHarvesting();Check(!cold.harvestData.Settled.Any(k=>k.StartsWith("node:100:")),"checkpointed dead entity is not resurrected from old journal");
 snapshots=cold.snapshots;cold.SaveHarvestState();cold.SaveHarvestState();Check(cold.snapshots==snapshots,"idle server saves do not rewrite harvest snapshot");
 cold.harvestData.Cultivated.Add("400");cold.TrackHarvestEntity("400");Check(cold.SaveHarvestEntity("400"),"plant source delta durable");var planted=new Test();planted.InitHarvesting();Check(planted.harvestData.Cultivated.Contains("400"),"plant provenance survives reload");
 // History size does not enter hot serialization. Indexes model a large live plantation/source set.
 for(int i=1000;i<101000;i++){string key="node:"+i+":stage1";planted.harvestData.Settled.Add(key);planted.IndexHarvestSettlement(key);}planted.harvestDirty=true;planted.SaveHarvestState();snapshots=planted.snapshots;
 Check(planted.HarvestOnce("node:101001:stage1")&&planted.harvestJournal.Bytes<512&&planted.snapshots==snapshots,"100000 unrelated settlements do not enlarge per-entity append");
 var before=File.ReadAllBytes(planted.HarvestStatePath);string journal=Path.Combine(args[0],"ZaoPills/harvesting.journal");File.Delete(journal);Directory.CreateDirectory(journal);
 Check(!planted.HarvestOnce("node:101002:stage1")&&!planted.HarvestReady&&!planted.harvestData.Settled.Contains("node:101002:stage1"),"actual append failure emits no reward and closes new sources");
 planted.SaveHarvestState();Check(File.ReadAllBytes(planted.HarvestStatePath).SequenceEqual(before),"storage failure cannot overwrite durable state with uncertain memory");
 Directory.Delete(journal);Interface.Oxide.DataDirectory=Path.Combine(args[0],"wipe");Directory.CreateDirectory(Path.Combine(Interface.Oxide.DataDirectory,"ZaoPills"));var wipe=new Test();wipe.InitHarvesting();wipe.ResetHarvestState();Check(wipe.HarvestOnce("node:1:a"),"first wipe baseline precedes new source");wipe.CurrentWipe="next";wipe.ResetHarvestState();Check(wipe.harvestData.Settled.Count==0&&wipe.harvestJournal.Sequence==0,"new wipe isolates old deltas");
 Console.WriteLine("PASS: "+checks+" production harvest migration/recovery/failure/scale checks with real temporary files");}
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
    source=(ROOT/'src/zao-pills/ZaoPills.Harvesting.cs').read_text();core=(ROOT/'src/zao-pills/ZaoPills.Core.cs').read_text()
    names=('private sealed class HarvestData','private sealed class CorpseSource','private sealed class HarvestEntityRecord','private string HarvestSettlementEntity(', 'private void TrackHarvestEntity(', 'private void IndexHarvestSettlement(', 'private void RemoveHarvestSettlement(', 'private void RebuildHarvestIndex(', 'private void HarvestForgetEntity(', 'private void InitHarvesting(', 'private void ValidateHarvestData(', 'private void OpenHarvestJournal(', 'private bool SaveHarvestEntity(', 'private void SaveHarvestState(', 'private void ResetHarvestState(', 'private bool HarvestOnce(')
    pieces='\n'.join(member(source,name) for name in names)+(ROOT/'src/shared/RecordJournal.cs').read_text()
    writer=member(core,'private void WriteJsonAtomically(');at=writer.index('{')+1;writer=writer[:at]+' snapshots++;'+writer[at:];pieces+=writer
    with tempfile.TemporaryDirectory(prefix='harvest-persistence-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',pieces));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)


if __name__=='__main__':main()
