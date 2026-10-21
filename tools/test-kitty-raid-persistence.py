#!/usr/bin/env python3
"""Production raid ledger migration/deltas/recovery using real temporary files."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.Linq;using System.IO;using System.Text;using System.Globalization;using System.Collections.Generic;using Newtonsoft.Json;
static class Interface{public static class Oxide{public static string DataDirectory;}}
class Permission{public void RegisterPermission(string p,object plugin){}}
class Test{
 const string Name="KittyRaidExtensions",UsePermission="use",AdminPermission="admin",BypassPermission="bypass";Permission permission=new();Ledger ledger;bool initialized;static int snapshots,checks;void PrintWarning(string s){}void PrintError(string s){}
 MEMBERS
 static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static Test Boot(){var p=new Test();p.Init();p.initialized=true;return p;}
 static Purchase Add(Test p,string id,ulong owner=777,string state="queued",bool pub=false){var purchase=new Purchase{Id=id,Owner=owner,Members=owner==0?new():new(){owner},Price=pub?0:100,State=state,Pool="easy",Public=pub};p.ledger.Purchases.Add(purchase);p.SaveLedger(purchase);return purchase;}
 static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(args[0]);var legacy=new Ledger();for(int i=0;i<100000;i++){legacy.Purchases.Add(new(){Id="history-"+i,Owner=123,Members=new(){123},Price=100,State=i%2==0?"closed":"refunded",Pool="easy"});legacy.Cooldowns[(ulong)i+1]=1000;}
 string file=Path.Combine(args[0],Name+".json"),journal=Path.Combine(args[0],Name+".journal");File.WriteAllText(file,JsonConvert.SerializeObject(legacy));var p=Boot();Check(p.ledger.Epoch.Length==32&&p.ledger.Purchases.Count==100000,"legacy purchases/cooldowns migrate without replaying a payment");int before=snapshots;var purchase=Add(p,"current");p.ledger.Cooldowns[777]=2000000;purchase.State="active";p.SaveLedger(purchase);Check(p.purchaseJournal.Sequence==2&&p.purchaseJournal.Bytes<2048&&snapshots==before,"100000 purchases and cooldowns are absent from hot-path serialization");
 var pub=Add(p,"public",0,pub:true);pub.State="closed";p.ledger.PublicNext["easy/0"]=3000000;p.SaveLedger(pub);Check(p.purchaseJournal.Bytes<4096&&snapshots==before,"public slot cooldown commits with its exact closing request");var cold=Boot();Check(cold.FindPurchase("current").State=="active"&&cold.ledger.Cooldowns[777]==2000000&&cold.ledger.PublicNext["easy/0"]==3000000&&cold.publicOpen.Count==0,"replay restores purchase, owner cooldown and public refill deadline together");
 purchase=cold.FindPurchase("current");purchase.State="refund_intent";cold.SaveLedger(purchase);var review=Boot();Check(review.FindPurchase("current").State=="review"&&review.HasReview(777)&&review.refundWork.Count==0,"interrupted refund intent becomes manual review, never automatic refund");var debit=Add(review,"debit",888,"debit_intent");review=Boot();Check(review.FindPurchase("debit").State=="review"&&!review.HasOpenRaid(888),"interrupted withdrawal blocks recharging and retires active participation");
 before=snapshots;review.OnServerSave();review.OnServerSave();Check(snapshots==before,"unchanged server saves do not rewrite historical ledger");var pending=Add(review,"append-fault",999);var snapshot=File.ReadAllBytes(file);pending.State="refund_intent";using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){bool failed=false;try{review.SaveLedger(pending);}catch{failed=true;}Check(failed&&review.ledgerFailed&&!review.initialized,"actual append failure stops transactions before any next native action");review.OnServerSave();}Check(File.ReadAllBytes(file).SequenceEqual(snapshot),"failed append cannot overwrite durable snapshot with uncertain memory");var restored=Boot();Check(restored.FindPurchase("append-fault").State=="queued","failed intent recovers last durable queued state instead of invented refund completion");
 // A complete corrupt frame must not reset earlier history or truncate evidence.
 var bytes=File.ReadAllBytes(journal);if(bytes.Length==0){Add(restored,"corrupt-frame",1000);bytes=File.ReadAllBytes(journal);}bytes[12]^=1;File.WriteAllBytes(journal,bytes);snapshot=File.ReadAllBytes(file);bool rejected=false;try{Boot();}catch{rejected=true;}Check(rejected&&File.ReadAllBytes(file).SequenceEqual(snapshot)&&File.ReadAllBytes(journal).SequenceEqual(bytes),"journal corruption preserves both authoritative files for review");
 Interface.Oxide.DataDirectory=Path.Combine(args[0],"semantic");Directory.CreateDirectory(Interface.Oxide.DataDirectory);var semantic=Boot();semantic.purchaseJournal.Append("p:invalid",new Purchase{Id="invalid",Owner=777,Members=new(){777},Price=100,State="unknown"});string semanticFile=Path.Combine(Interface.Oxide.DataDirectory,Name+".json"),semanticJournal=Path.Combine(Interface.Oxide.DataDirectory,Name+".journal");var originalSnapshot=File.ReadAllBytes(semanticFile);var originalJournal=File.ReadAllBytes(semanticJournal);var invalid=new Test();rejected=false;try{invalid.Init();}catch{rejected=true;}invalid.OnServerSave();Check(rejected&&invalid.ledgerFailed&&File.ReadAllBytes(semanticFile).SequenceEqual(originalSnapshot)&&File.ReadAllBytes(semanticJournal).SequenceEqual(originalJournal),"semantic replay failure latches storage before failed-init cleanup can replace snapshot or truncate evidence");
 Console.WriteLine("PASS: "+checks+" production raid journal migration/current-delta/refill/recovery/failure checks with real files");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/KittyRaidExtensions.cs').read_text();pieces=[helper.member(source,'public class '+name)for name in ('Purchase','Ledger')];pieces.append(helper.member(source,'public static class Policy'))
    names=('IndexPoll','RemoveRaidMember','IndexPurchase','FindPurchase','HasOpenRaid','HasReview','LatestUncertain','RebuildPurchaseIndexes','ReplayPurchaseRecord','WritePurchaseSnapshot','ValidatePurchaseLedger','OpenPurchaseJournal','SaveLedger','OnServerSave','Init')
    for name in names:
        match=re.search(r'^        private [^\n]+\b'+name+r'\(',source,re.M);pieces.append(helper.member(source,source[match.start():source.index('(',match.start())+1].strip()))
    pieces.append(source.split('// BEGIN KITTY LIVE INDEXES')[1].split('// END KITTY LIVE INDEXES')[0]);pieces.append(source.split('// BEGIN KITTY POLL STATE')[1].split('// END KITTY POLL STATE')[0]);pieces.append('private RecordJournal purchaseJournal;private bool ledgerFailed;private readonly Dictionary<string,int> purchasePositions=new();');pieces.append((ROOT/'src/shared/RecordJournal.cs').read_text());members='\n'.join(pieces).replace('byte[] bytes = Encoding.UTF8.GetBytes(', 'snapshots++;byte[] bytes = Encoding.UTF8.GetBytes(')
    with tempfile.TemporaryDirectory(prefix='kitty-journal-tests-')as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',members));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'));(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)
if __name__=='__main__':main()
