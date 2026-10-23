#!/usr/bin/env python3
"""Exercise production catalyst journal/checkpoint code with real temporary file I/O.

No live files are opened. This verifies persistence boundaries, not live gameplay.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('catalyst_behavior', Path(__file__).with_name('test-zao-pills-catalyst.py'))
behavior = importlib.util.module_from_spec(spec)
spec.loader.exec_module(behavior)
member = behavior.member

FIXTURE = r'''
using System; using System.IO; using System.Linq; using System.Collections.Generic;
using System.Globalization; using System.Diagnostics; using Newtonsoft.Json;
public static class Interface { public static class Oxide { public static string DataDirectory; } }
public class Program {
 private const string CatalystId="neural_catalyst";
 private CatalystStore catalystStore;private bool catalystStorageFailed,catalystCheckpointDirty;private long catalystCheckpointSequence=-1,catalystJournalBytes;
 private void SaveEffectState(){}private void SaveHarvestState(){}private void SaveSmokingState(){}private bool WriteRespawnState()=>true;
 private int Snapshots;private bool FailSnapshot;
 private void PrintError(string text){}
 private static int Checks;
 private static void Check(bool ok,string why){Checks++;if(!ok)throw new Exception(why);}
 private static Program Reload(){var p=new Program();p.LoadCatalystState();return p;}
 private void Add(string key,int amount=1,long generation=1){catalystStore.Generations["100"]=generation;catalystStore.Receipts[key]=new CatalystReceipt{ItemId=CatalystId,Amount=amount,Container="100",Generation=generation,State=amount==0?"delivered":"reserved"};SaveCatalystReceipt(key);Check(!catalystStorageFailed,"append healthy");}
 private static byte[] Frame(CatalystJournalRecord record){var bytes=System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(record));using(var m=new MemoryStream())using(var w=new BinaryWriter(m))using(var h=System.Security.Cryptography.SHA256.Create()){w.Write(bytes.Length);w.Write(~bytes.Length);w.Write(bytes);w.Write(h.ComputeHash(bytes));return m.ToArray();}}
 private static void Reject(byte[] bytes,string why){File.WriteAllBytes(Path.Combine(Interface.Oxide.DataDirectory,"ZaoPills/catalyst.journal"),bytes);bool failed=false;try{Reload();}catch{failed=true;}Check(failed,why);}
 public static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(Path.Combine(args[0],"ZaoPills"));var p=new Program();p.catalystStore=new CatalystStore{Wipe="fixture"};p.SaveCatalystState(true);
 // Old Version=1 snapshots lack Sequence and must migrate without deleting historical receipts.
 p.Add("legacy",0);p.SaveCatalystState(true);var legacy=File.ReadAllText(p.CatalystSnapshotPath);var token=Newtonsoft.Json.Linq.JObject.Parse(legacy);token.Remove("Sequence");File.WriteAllText(p.CatalystSnapshotPath,token.ToString());
 p=Reload();Check(p.catalystStore.Sequence==0&&p.catalystStore.Receipts.ContainsKey("legacy"),"legacy snapshot migration");p.SaveCatalystState(true);
 var checkpoint=File.ReadAllBytes(p.CatalystSnapshotPath);
 p.Add("new");long reserve=p.catalystStore.Sequence;var r=Reload();Check(r.catalystStore.Receipts["new"].State=="reserved"&&r.catalystStore.Sequence==reserve,"crash after reserve replays same fixed draw");
 p.catalystStore.Receipts["new"].RewardUid="42";p.catalystStore.Receipts["new"].State="materialized";p.SaveCatalystReceipt("new");
 r=Reload();Check(r.catalystStore.Receipts["new"].State=="materialized"&&r.catalystStore.Receipts["new"].RewardUid=="42","crash before delivery retains exact materialized UID");
 var beforeLast=File.ReadAllBytes(p.CatalystJournalPath);
 p.catalystStore.Receipts["new"].State="delivered";p.SaveCatalystReceipt("new");var complete=File.ReadAllBytes(p.CatalystJournalPath);
 r=Reload();Check(r.catalystStore.Receipts["new"].State=="delivered","crash after delivery replays completion");
 // Every byte boundary in the last frame: earlier committed frames survive, incomplete final append is ignored.
 for(int n=beforeLast.Length;n<complete.Length;n++){File.WriteAllBytes(p.CatalystJournalPath,complete.Take(n).ToArray());r=Reload();Check(r.catalystStore.Sequence==reserve+1&&r.catalystStore.Receipts["new"].State=="materialized","partial tail never loses earlier commits or invents completion");}
 File.WriteAllBytes(p.CatalystJournalPath,complete);p=Reload();p.SaveCatalystState(true);Check(new FileInfo(p.CatalystJournalPath).Length==0,"checkpoint truncates only after snapshot succeeds");int idleSnapshots=p.Snapshots;p.SaveCatalystState(true);Check(p.Snapshots==idleSnapshots,"idle checkpoint does not rewrite historical receipts");
 // Crash after checkpoint replace, before journal truncate: old frames must not regress the newer snapshot.
 File.WriteAllBytes(p.CatalystJournalPath,complete);r=Reload();Check(r.catalystStore.Receipts["new"].State=="delivered"&&r.catalystStore.Sequence==reserve+2,"old journal below checkpoint is idempotent");
 var corrupt=(byte[])complete.Clone();corrupt[9]^=1;Reject(corrupt,"complete corrupt frame fails closed");
 var badLength=(byte[])complete.Clone();badLength[0]^=1;Reject(badLength,"corrupted complete length header fails closed rather than masquerading as partial tail");
 File.WriteAllBytes(p.CatalystSnapshotPath,checkpoint);var bad=new CatalystJournalRecord{Wipe="fixture",Sequence=2,Key="gap",Generation=1,Receipt=new CatalystReceipt{ItemId=CatalystId,Amount=0,Container="100",Generation=1,State="delivered"}};
 Reject(Frame(bad),"sequence gap fails closed");bad.Sequence=1;bad.Generation=2;Reject(Frame(bad),"generation mismatch fails closed");bad.Generation=1;bad.Receipt.State="bogus";Reject(Frame(bad),"invalid receipt fails closed");Reject(new byte[]{0,0,0,0,255,255,255,255},"invalid frame length fails closed");
 bad.Receipt.State="delivered";bad.Wipe="old-wipe";File.WriteAllBytes(p.CatalystJournalPath,Frame(bad));r=Reload();Check(!r.catalystStore.Receipts.ContainsKey("gap"),"old wipe never contaminates current snapshot");
 File.WriteAllBytes(p.CatalystJournalPath,beforeLast);p=Reload();p.FailSnapshot=true;p.SaveCatalystState(true);Check(p.catalystStorageFailed&&File.ReadAllBytes(p.CatalystJournalPath).SequenceEqual(beforeLast),"checkpoint failure keeps journal intact and closes writes");
 File.Delete(p.CatalystJournalPath);Directory.CreateDirectory(p.CatalystJournalPath);p=ReloadWithoutJournal();p.catalystStore.Receipts["fail"]=new CatalystReceipt{ItemId=CatalystId,Amount=0,Player=9,State="delivered"};p.SaveCatalystReceipt("fail");Check(p.catalystStorageFailed,"append I/O error fails closed");p.SaveCatalystState(true);Check(File.ReadAllBytes(p.CatalystSnapshotPath).SequenceEqual(checkpoint),"failed append cannot checkpoint uncertain memory");Directory.Delete(p.CatalystJournalPath);
 // Periodic boundaries coalesce small logs without rewriting even a changed ledger.
 File.Delete(p.CatalystJournalPath);p=Reload();p.Add("periodic");var periodicSnapshot=File.ReadAllBytes(p.CatalystSnapshotPath);var periodicJournal=File.ReadAllBytes(p.CatalystJournalPath);int periodicWrites=p.Snapshots;
 for(int tick=0;tick<2000;tick++)p.OnServerSave();Check(p.Snapshots==periodicWrites&&File.ReadAllBytes(p.CatalystSnapshotPath).SequenceEqual(periodicSnapshot)&&File.ReadAllBytes(p.CatalystJournalPath).SequenceEqual(periodicJournal),"2000 small-log periodic saves do not rewrite snapshot or journal");
 Check(Reload().catalystStore.Receipts.ContainsKey("periodic"),"coalesced records remain crash replayable");
 p.catalystJournalBytes=4L*1024*1024-1;p.SaveCatalystState();Check(p.Snapshots==periodicWrites,"strict threshold does not checkpoint one byte below 4 MiB");p.catalystJournalBytes++;p.SaveCatalystState();Check(p.Snapshots==periodicWrites+1&&p.catalystJournalBytes==0&&new FileInfo(p.CatalystJournalPath).Length==0,"at threshold snapshot commits before truncate and resets byte accounting");
 // Large ledger benchmark: actual 59 durable transitions for 27 crates / 16 wins, no full snapshots on the hot path.
 p=new Program{catalystStore=new CatalystStore{Wipe="large"}};
 for(int i=0;i<15401;i++)p.catalystStore.Receipts["history:"+i]=new CatalystReceipt{ItemId=CatalystId,Amount=0,Container="100",Generation=1,State="delivered"};p.catalystStore.Generations["100"]=1;p.SaveCatalystState(true);long snapshotBytes=new FileInfo(p.CatalystSnapshotPath).Length;var clock=Stopwatch.StartNew();
 for(int i=0;i<27;i++){string key="boss:"+i;p.Add(key,i<16?1:0);if(i<16){var receipt=p.catalystStore.Receipts[key];receipt.RewardUid=(1000+i).ToString();receipt.State="materialized";p.SaveCatalystReceipt(key);receipt.State="delivered";p.SaveCatalystReceipt(key);}}
 clock.Stop();long journalBytes=new FileInfo(p.CatalystJournalPath).Length;
 Check(p.Snapshots==1&&p.catalystStore.Sequence==59,"59 transitions never rewrite history");Check(journalBytes<40000&&journalBytes*100<snapshotBytes*59,"hot path bytes independent of 15401 historical receipts");
 int periodicLargeWrites=p.Snapshots;for(int tick=0;tick<2000;tick++)p.OnServerSave();Check(p.Snapshots==periodicLargeWrites&&new FileInfo(p.CatalystSnapshotPath).Length==snapshotBytes,"changed 15401-history ledger stays unchanged through 2000 ServerSave-equivalent boundaries");
 r=Reload();Check(r.catalystStore.Receipts.Count==15428&&r.catalystStore.Sequence==59&&r.catalystStore.Receipts.Values.All(x=>x.State=="delivered"),"all 59 transitions survive real reload");
 // Real 4MiB log threshold, checked against physical file length rather than synthetic counters.
 p=Reload();p.SaveCatalystState(true);periodicLargeWrites=p.Snapshots;string largeKey=new string('x',60000);for(int n=0;p.catalystJournalBytes<4L*1024*1024;n++){p.Add(largeKey,0);Check(p.catalystJournalBytes==new FileInfo(p.CatalystJournalPath).Length,"journal byte accounting matches each actual durable frame");if(n>100)throw new Exception("threshold never reached");}p.SaveCatalystState();Check(p.Snapshots==periodicLargeWrites+1&&new FileInfo(p.CatalystJournalPath).Length==0&&Reload().catalystStore.Receipts.ContainsKey(largeKey),"physical4MiB log checkpoints and cold-recovers full history plus exact last record");
 // Actual filesystem checkpoint/truncate failures preserve durable records and cold replay ordering.
 p=Reload();p.Add("fs-snapshot-failure",0);string oldDirectory=Interface.Oxide.DataDirectory,snapshotFile=p.CatalystSnapshotPath,journalFile=p.CatalystJournalPath;var oldSnapshot=File.ReadAllBytes(snapshotFile);var oldJournal=File.ReadAllBytes(journalFile);Interface.Oxide.DataDirectory=snapshotFile;p.SaveCatalystState(true);Interface.Oxide.DataDirectory=oldDirectory;Check(p.catalystStorageFailed&&File.ReadAllBytes(snapshotFile).SequenceEqual(oldSnapshot)&&File.ReadAllBytes(journalFile).SequenceEqual(oldJournal)&&Reload().catalystStore.Receipts.ContainsKey("fs-snapshot-failure"),"actual snapshot parent-path failure preserves complete durable receipt and original files");
 p=Reload();p.Add("fs-truncate-failure",0);oldJournal=File.ReadAllBytes(p.CatalystJournalPath);using(var locked=new FileStream(p.CatalystJournalPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))p.SaveCatalystState(true);Check(p.catalystStorageFailed&&File.ReadAllBytes(p.CatalystJournalPath).SequenceEqual(oldJournal),"actual truncate lock fails closed after durable snapshot without losing old journal");r=Reload();Check(r.catalystStore.Receipts.ContainsKey("fs-truncate-failure")&&r.catalystStore.Sequence==p.catalystStore.Sequence,"cold replay cannot regress new snapshot through retained pre-checkpoint journal");
 r.SaveCatalystState(true);using(var tail=new FileStream(r.CatalystJournalPath,FileMode.Append))tail.Write(new byte[]{1,2,3});p=Reload();p.SaveCatalystState(true);Check(new FileInfo(p.CatalystJournalPath).Length==0&&!p.catalystStorageFailed,"forced initialization seal removes recoverable partial tail before new append");p.Add("after-sealed-tail",0);Check(Reload().catalystStore.Receipts.ContainsKey("after-sealed-tail"),"new append remains replayable after forced incomplete-tail seal");
 Console.WriteLine($"PASS: {Checks} persistence checks; 27 crates / 59 durable records: {journalBytes} journal bytes vs {snapshotBytes*59} repeated snapshot bytes, {clock.Elapsed.TotalMilliseconds:F1} ms total on .NET 8 temporary filesystem (not live Mono frame timing).");
 }
 private static Program ReloadWithoutJournal(){var p=new Program();p.catalystStore=JsonConvert.DeserializeObject<CatalystStore>(File.ReadAllText(Path.Combine(Interface.Oxide.DataDirectory,"ZaoPills/catalyst.json")));return p;}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT/'src/zao-pills/ZaoPills.Catalyst.cs').read_text()
    core = (ROOT/'src/zao-pills/ZaoPills.Core.cs').read_text()
    declarations = ''.join(member(source, marker) for marker in (
        'private sealed class CatalystStore', 'private sealed class CatalystReceipt',
        'private sealed class CatalystJournalRecord', 'private static void ValidateCatalystStore(',
        'private void ClearCatalystIndex()', 'private void RebuildCatalystIndex()', 'private void IndexCatalystReceipt(',
        'private void LoadCatalystState()', 'private void SaveCatalystState(', 'private void SaveCatalystReceipt('))
    declarations += member(core, 'private void OnServerSave()')
    declarations += '\n'.join(line for line in source.splitlines() if line.startswith('private readonly LinkedList<string> catalystPending') or line.startswith('private readonly Dictionary<string, LinkedListNode<string>> catalystPendingNodes') or line.startswith('private readonly Dictionary<string, HashSet<string>> catalystPendingContainers'))+'\n'
    for name in ('CatalystSnapshotPath', 'CatalystJournalPath'):
        declarations += next(line for line in source.splitlines() if line.startswith('private string '+name))+'\n'
    writer = member(core, 'private void WriteJsonAtomically(')
    opening = writer.index('{')+1
    writer = writer[:opening]+'\nSnapshots++;if(FailSnapshot)throw new IOException("injected checkpoint error");'+writer[opening:]
    code = FIXTURE.replace(' private const string CatalystId=', declarations+writer+'\n private const string CatalystId=')
    with tempfile.TemporaryDirectory(prefix='zao-journal-test-') as directory:
        work = Path(directory)
        (work/'Program.cs').write_text(code)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
        props = ET.SubElement(project, 'PropertyGroup')
        for key, value in {'TargetFramework':'net8.0','OutputType':'Exe','NoWarn':'0649'}.items():
            ET.SubElement(props,key).text=value
        ref = ET.SubElement(ET.SubElement(project,'ItemGroup'),'Reference',Include='Newtonsoft.Json')
        ET.SubElement(ref,'HintPath').text=str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll')
        target=work/'Test.csproj'
        ET.ElementTree(project).write(target,encoding='unicode')
        subprocess.run([args.dotnet,'run','--project',str(target),'--verbosity','quiet','--',str(work/'data')],check=True)


if __name__ == '__main__':
    main()
