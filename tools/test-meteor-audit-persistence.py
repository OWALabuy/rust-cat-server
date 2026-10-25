#!/usr/bin/env python3
"""Exercise production meteor audit deltas/indexes with real temporary files; never deploy."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.IO;using System.Linq;using System.Text;using System.Collections.Generic;using Newtonsoft.Json;
static class Interface{public static class Oxide{public static string DataDirectory;}}
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public Vector3 normalized=>throw new Exception("Unity computed properties must not be serialized");}
class Test{private long[] meteorRuntime;private bool MeteorWorkCurrent()=>true;private bool MeteorPersistenceCurrent()=>true;private void CheckpointMeteorEvent(){}
 const string Name="MeteorShower";class Settings{public bool Rewards=true;}Settings settings=new();Audit audit=new();bool auditReady;
 static readonly JsonSerializerSettings SnapshotJson=new(){Converters=new List<JsonConverter>{new VectorJson()}};
 static int checks,snapshots;void PrintError(string message){} MEMBERS
 static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static Receipt Paid(string id)=>new(){Id=id,Requested=1,Delivered=1,State="Committed",Item="stones"};
 static Receipt Pending(string id)=>new(){Id=id,Actor=123,Requested=1,Delivered=1,State="Committed",Item="stones",PowderBudget=1,OreTotal=1,PowderRequested=1,PowderState="Pending",PowderPosition=new Vector3(10,2,20)};
 static Test Boot(){var p=new Test();p.LoadAudit();return p;}

 static void GrowPolicyJournal(RecordJournal journal,string key,object record){var body=Newtonsoft.Json.Linq.JObject.FromObject(record,JsonSerializer.Create(SnapshotJson));body["fixture_padding"]=new string('x',60000);while(journal.Bytes<4L*1024*1024)journal.Append(key,body);}
 static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(args[0]);var p=new Test();
 var debt=Pending("old-debt");p.audit.Receipts.Add(debt);for(int i=0;i<100000;i++)p.audit.Receipts.Add(Paid("history-"+i));p.audit.Tickets.Add(new(){Id="old-c4",Owner=123,State="RefundDue",Position=new Vector3(5,4,3)});
 // Legacy snapshot with a debt before all resolved history.
 p.AtomicWrite(Name+"/settlements",p.audit);p=Boot();Check(p.audit.Epoch?.Length==32&&p.audit.Sequence==0&&p.powderPending.Count==1&&p.refundsPending.Count==1,"legacy identity and pending indexes migrate once");
 int before=snapshots;var current=Paid("current");p.audit.Receipts.Add(current);Check(p.SaveAudit(current),"append current receipt");Check(p.auditJournal.Sequence==1&&p.auditJournal.Bytes<1024&&snapshots==before,"100000 historical receipts are excluded from hot-path serialization");
 var ticket=new ChargeTicket{Id="new-c4",Owner=123,State="Reserved",Position=new Vector3(7,8,9)};p.audit.Tickets.Add(ticket);Check(p.SaveAudit(null,ticket),"reserve C4 delta");current.Ticket=ticket.Id;current.State="Started";ticket.State="Settling";Check(p.SaveAudit(current,ticket)&&p.auditJournal.Sequence==3,"receipt and C4 state commit in one frame");
 var replay=Boot();Check(!replay.auditReady&&replay.receiptIndex["current"].State=="Started"&&replay.FindTicket("new-c4").Position.z==9,"uncertain payment recovers closed with exact finite vector");Check(replay.audit.Receipts.Count==1002&&replay.powderPending.Count==1&&replay.refundsPending.Count==1,"checkpoint trims old resolved records behind pending debt and retains uncertain payment");
 replay.receiptIndex["current"].State="Committed";replay.FindTicket("new-c4").State="Reviewed";Check(replay.SaveAudit(replay.receiptIndex["current"],replay.FindTicket("new-c4")),"operator acknowledgement persists without replay");
 var first=replay.powderPending.First;replay.powderPending.RemoveFirst();replay.powderPending.AddLast(first);first.Value.PowderState="Started";Check(replay.SaveAudit(first.Value)&&replay.powderPending.Count==0,"payment intent retires only current pending index before native delivery");first.Value.PowderState="Pending";Check(replay.SaveAudit(first.Value)&&replay.powderPending.Count==1,"partial payment requeues exact remaining debt");
 var failed=Pending("failed");replay.audit.Receipts.Add(failed);string file=Path.Combine(args[0],Name,"settlements.journal");File.Delete(file);Directory.CreateDirectory(file);var saved=File.ReadAllBytes(Path.Combine(args[0],Name,"settlements.json"));Check(!replay.SaveAudit(failed)&&replay.auditStorageFailed&&!replay.auditReady,"actual append failure closes settlement");Check(!replay.SaveAudit()&&!replay.powderPendingNodes.ContainsKey("failed"),"uncertain memory cannot be checkpointed or queued");replay.OnServerSave();Check(File.ReadAllBytes(Path.Combine(args[0],Name,"settlements.json")).SequenceEqual(saved),"failed append preserves committed snapshot");Directory.Delete(file);
 p=Boot();p.OnServerSave();before=snapshots;p.OnServerSave();Check(snapshots==before,"unchanged server-save does not rewrite full history");
 // Duplicate snapshot identities must fail before a migration rewrites its input.
 p.audit.Epoch=null;p.audit.Receipts.Add(p.audit.Receipts[0]);p.AtomicWrite(Name+"/settlements",p.audit);saved=File.ReadAllBytes(Path.Combine(args[0],Name,"settlements.json"));bool denied=false;try{Boot();}catch{denied=true;}Check(denied&&File.ReadAllBytes(Path.Combine(args[0],Name,"settlements.json")).SequenceEqual(saved),"duplicate legacy identities fail closed without overwrite");
 p.audit.Receipts.RemoveAt(p.audit.Receipts.Count-1);p.AtomicWrite(Name+"/settlements",p.audit);File.WriteAllBytes(file,new byte[]{1});denied=false;try{Boot();}catch{denied=true;}Check(denied&&new FileInfo(file).Length==1,"unbound journal cannot silently attach to a restored legacy snapshot");
{
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"periodic-policy");Directory.CreateDirectory(Interface.Oxide.DataDirectory);var policy=Boot();var one=Paid("policy-current");policy.audit.Receipts.Add(one);policy.SaveAudit(one);string snapshotPath=Path.Combine(Interface.Oxide.DataDirectory,Name+"/settlements.json"),journalPath=Path.ChangeExtension(snapshotPath,".journal");var original=File.ReadAllBytes(snapshotPath);long small=policy.auditJournal.Bytes;for(int n=0;n<2000;n++)policy.OnServerSave();Check(policy.auditJournal.Bytes==small&&File.ReadAllBytes(snapshotPath).SequenceEqual(original),"2000 meteor server saves retain small confirmed reward increments");GrowPolicyJournal(policy.auditJournal,"r:"+one.Id,one);policy.OnServerSave();Check(policy.auditJournal.Bytes==0&&!policy.auditStorageFailed&&Boot().receiptIndex.ContainsKey(one.Id),"meteor threshold checkpoint retains confirmed audit on cold replay");GrowPolicyJournal(policy.auditJournal,"r:"+one.Id,one);var full=File.ReadAllBytes(journalPath);original=File.ReadAllBytes(snapshotPath);Directory.CreateDirectory(snapshotPath+".tmp");policy.OnServerSave();Check(policy.auditStorageFailed&&File.ReadAllBytes(journalPath).SequenceEqual(full)&&File.ReadAllBytes(snapshotPath).SequenceEqual(original),"actual meteor threshold snapshot failure retains audit and journal");Directory.Delete(snapshotPath+".tmp");Check(Boot().receiptIndex.ContainsKey(one.Id),"meteor threshold failure recovers without replaying reward creation");
 }
 Console.WriteLine("PASS: "+checks+" production meteor audit migration/index/delta/replay/failure checks with real files");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/MeteorShower.cs').read_text()
    names=('public static class Rules','private sealed class Receipt','private sealed class Audit','private sealed class ChargeTicket','private sealed class VectorJson','private T ReadSnapshot<','private void AtomicWrite(','private static bool ReceiptCertain(','private static bool ReceiptResolved(','private static bool ValidPowderReceipt(','private void ValidateAudit(','private void IndexReceipt(','private void IndexTicket(','private void RebuildAuditIndexes(','private ChargeTicket FindTicket(','private void ReplayAuditRecord(','private void OpenAuditJournal(','private void WriteAuditSnapshot(','private static bool TicketResolved(','private void LoadAudit(','private bool SaveAudit(','private void OnServerSave(', 'private void CheckpointMeteorAudit(')
    # Expression-bodied helpers are bounded by their semicolon, not the following method body.
    pieces=[]
    for name in names:
        at=source.index(name)
        if name in ('private static bool ReceiptCertain(','private static bool ReceiptResolved('):pieces.append(source[at:source.index(';',at)+1])
        else:pieces.append(helper.member(source,name))
    pieces.append(source.split('// BEGIN METEOR AUDIT INDEXES')[1].split('// END METEOR AUDIT INDEXES')[0]);pieces.append((ROOT/'src/shared/RecordJournal.cs').read_text());program=CODE.replace(' MEMBERS','\n'.join(pieces));program=program.replace('private void AtomicWrite(string relative, object value)\n        {','private void AtomicWrite(string relative, object value)\n        {\n            snapshots++;')
    with tempfile.TemporaryDirectory(prefix='meteor-audit-tests-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(program);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'));(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)
if __name__=='__main__':main()
