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
class BaseCorpse {public bool IsDestroyed;public string Key;}
class Test {
 string EntityKey(BaseCorpse corpse)=>corpse.Key;
 private void SaveEffectState(){}private void SaveSmokingState(){}private bool WriteRespawnState()=>true;private void SaveCatalystState(){}
 static Test harvestInstance;HarvestData harvestData=new();RecordJournal harvestJournal;bool harvestDirty,harvestStorageFailed,harvestDirtyOverflow,ready=true;HashSet<string> harvestDirtyEntities=new();
 bool HarvestReady=>ready&&harvestData!=null&&!harvestStorageFailed;string CurrentWipe="world";
 string HarvestStatePath=>Path.Combine(Interface.Oxide.DataDirectory,"ZaoPills/harvesting.json");
 Dictionary<string,HashSet<string>> harvestSettledByEntity=new();LinkedList<string> harvestTracked=new();Dictionary<string,LinkedListNode<string>> harvestTrackedNodes=new();HashSet<string> pendingLoot=new();
 void ClearOrganEntity(string e){}void ClearOrganProgress(){}void PrintError(string s){}void PrintWarning(string s){}
 int snapshots;static int checks;static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 MEMBERS
 static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(Path.Combine(args[0],"ZaoPills"));var p=new Test();
 File.WriteAllText(p.HarvestStatePath,"{\"Wipe\":\"world\",\"Settled\":[\"node:100:stage1\"],\"Cultivated\":[\"200\"],\"Corpses\":{\"300\":{\"Prefab\":\"animal\",\"Adult\":true,\"Owner\":10}}}");
 p.InitHarvesting();Check(p.HarvestReady&&p.harvestData.Settled.Contains("node:100:stage1")&&p.harvestData.Cultivated.Contains("200")&&p.harvestData.Corpses["300"].Owner==10,"legacy source/settlement snapshot preserved");
 long corpseSequence=p.harvestJournal.Sequence;for(int repeat=0;repeat<1000;repeat++)p.StoreCorpseSource(new BaseCorpse{Key="300"},new CorpseSource{Prefab="animal",Adult=true,Owner=10});Check(p.harvestJournal.Sequence==corpseSequence,"repeated native corpse recovery skips unchanged persisted source instead of1000 fsyncs");p.StoreCorpseSource(new BaseCorpse{Key="300"},new CorpseSource{Prefab="animal",Adult=true,Owner=11});Check(p.harvestJournal.Sequence==corpseSequence+1,"changed corpse source remains durable at original immediate boundary");
 var baseline=File.ReadAllBytes(p.HarvestStatePath);int snapshots=p.snapshots;
 Check(p.HarvestOnce("node:100:stage2")&&!p.HarvestOnce("node:100:stage2"),"one reward per exact stage");
 Check(p.harvestJournal.Sequence==corpseSequence+2&&p.snapshots==snapshots&&File.ReadAllBytes(p.HarvestStatePath).SequenceEqual(baseline),"hot stage append never rewrites full harvest state");
 var reload=new Test();reload.InitHarvesting();Check(reload.harvestData.Settled.Contains("node:100:stage2")&&reload.harvestData.Cultivated.Contains("200"),"crash after durable intent retains exactly rolled stages and plant provenance");
 reload.HarvestForgetEntity("100");reload.SaveHarvestState();var cold=new Test();cold.InitHarvesting();Check(!cold.harvestData.Settled.Any(k=>k.StartsWith("node:100:")),"checkpointed dead entity is not resurrected from old journal");
 snapshots=cold.snapshots;cold.SaveHarvestState();cold.SaveHarvestState();Check(cold.snapshots==snapshots,"idle server saves do not rewrite harvest snapshot");
 cold.harvestData.Cultivated.Add("400");cold.TrackHarvestEntity("400");Check(cold.SaveHarvestEntity("400"),"plant source delta durable");var planted=new Test();planted.InitHarvesting();Check(planted.harvestData.Cultivated.Contains("400"),"plant provenance survives reload");
 // History size does not enter hot serialization. Indexes model a large live plantation/source set.
 for(int i=1000;i<101000;i++){string key="node:"+i+":stage1";planted.harvestData.Settled.Add(key);planted.IndexHarvestSettlement(key);}planted.harvestDirty=true;planted.SaveHarvestState(true);snapshots=planted.snapshots;
 Check(planted.HarvestOnce("node:101001:stage1")&&planted.harvestJournal.Bytes<512&&planted.snapshots==snapshots,"100000 unrelated settlements do not enlarge per-entity append");
 var largeSnapshot=File.ReadAllBytes(planted.HarvestStatePath);snapshots=planted.snapshots;long seq=planted.harvestJournal.Sequence;
 for(int i=1000;i<1256;i++)planted.HarvestForgetEntity(i.ToString());Check(planted.harvestDirtyEntities.Count==256&&!planted.harvestDirtyOverflow,"256 pending deletions occupy capped dirty set");planted.SaveHarvestState();
 Check(planted.harvestJournal.Sequence==seq+8&&planted.snapshots==snapshots&&File.ReadAllBytes(planted.HarvestStatePath).SequenceEqual(largeSnapshot),"256 deletions append eight 32-entity frames beside 100000 history without full snapshot");
 for(int tick=0;tick<2000;tick++)planted.OnServerSave();Check(planted.snapshots==snapshots,"2000 periodic saves do not merge small harvest journal");
 var deletionCold=new Test();deletionCold.InitHarvesting();Check(deletionCold.harvestData.Settled.Count==planted.harvestData.Settled.Count&&!deletionCold.harvestData.Settled.Contains("node:1000:stage1"),"deletion batches cold replay without resurrecting old stages");
 planted=deletionCold;for(int i=2000;i<2257;i++)planted.HarvestForgetEntity(i.ToString());snapshots=planted.snapshots;Check(planted.harvestDirtyEntities.Count==256&&planted.harvestDirtyOverflow,"257th deletion sets fallback without growing capped dirty set");planted.SaveHarvestState();Check(planted.snapshots==snapshots+1&&!planted.harvestDirtyOverflow&&planted.harvestDirtyEntities.Count==0,"overflow atomically snapshots all pending deletions at original boundary");
 var before=File.ReadAllBytes(planted.HarvestStatePath);string journal=Path.Combine(args[0],"ZaoPills/harvesting.journal");File.Delete(journal);Directory.CreateDirectory(journal);
 Check(!planted.HarvestOnce("node:101002:stage1")&&!planted.HarvestReady&&!planted.harvestData.Settled.Contains("node:101002:stage1"),"actual append failure emits no reward and closes new sources");
 planted.SaveHarvestState();Check(File.ReadAllBytes(planted.HarvestStatePath).SequenceEqual(before),"storage failure cannot overwrite durable state with uncertain memory");
 Directory.Delete(journal);Interface.Oxide.DataDirectory=Path.Combine(args[0],"wipe");Directory.CreateDirectory(Path.Combine(Interface.Oxide.DataDirectory,"ZaoPills"));var wipe=new Test();wipe.InitHarvesting();wipe.ResetHarvestState();Check(wipe.HarvestOnce("node:1:a"),"first wipe baseline precedes new source");wipe.CurrentWipe="next";wipe.ResetHarvestState();Check(wipe.harvestData.Settled.Count==0&&wipe.harvestJournal.Sequence==0,"new wipe isolates old deltas");
 // Passive deletion append failure keeps evidence and remains closed until reload.
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"delete-failure");Directory.CreateDirectory(Interface.Oxide.DataDirectory);var failed=new Test();failed.InitHarvesting();failed.ResetHarvestState();failed.HarvestOnce("node:3:stage1");failed.SaveHarvestState(true);var failSnapshot=File.ReadAllBytes(failed.HarvestStatePath);failed.HarvestForgetEntity("3");string failJournal=Path.Combine(Interface.Oxide.DataDirectory,"ZaoPills/harvesting.journal");using(var locked=new FileStream(failJournal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))failed.OnServerSave();Check(failed.harvestStorageFailed&&failed.harvestDirtyEntities.Count==1&&File.ReadAllBytes(failed.HarvestStatePath).SequenceEqual(failSnapshot),"actual passive deletion failure retains bounded dirty obligation and original snapshot");var failCold=new Test();failCold.InitHarvesting();Check(failCold.harvestData.Settled.Contains("node:3:stage1"),"failed passive removal cold-recovers previous durable防重 instead of uncertain RAM");
 Console.WriteLine("PASS: "+checks+" production harvest migration/recovery/failure/scale checks with real temporary files");}
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
    source=(ROOT/'src/zao-pills/ZaoPills.Harvesting.cs').read_text();core=(ROOT/'src/zao-pills/ZaoPills.Core.cs').read_text()
    names=('private sealed class HarvestData','private sealed class CorpseSource','private sealed class HarvestEntityRecord','private string HarvestSettlementEntity(', 'private void TrackHarvestEntity(', 'private void IndexHarvestSettlement(', 'private void RemoveHarvestSettlement(', 'private void RebuildHarvestIndex(', 'private void HarvestForgetEntity(', 'private void InitHarvesting(', 'private void ValidateHarvestData(', 'private void OpenHarvestJournal(', 'private HarvestEntityRecord CurrentHarvestRecord(', 'private bool SaveHarvestEntity(', 'private void SaveHarvestState(', 'private void ResetHarvestState(', 'private void StoreCorpseSource(', 'private bool HarvestOnce(')
    pieces='\n'.join(member(source,name) for name in names)+(ROOT/'src/shared/RecordJournal.cs').read_text()
    pieces+=member(core,'private void OnServerSave()')
    writer=member(core,'private void WriteJsonAtomically(');at=writer.index('{')+1;writer=writer[:at]+' snapshots++;'+writer[at:];pieces+=writer
    with tempfile.TemporaryDirectory(prefix='harvest-persistence-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',pieces));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)


if __name__=='__main__':main()
