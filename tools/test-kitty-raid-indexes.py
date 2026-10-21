#!/usr/bin/env python3
"""Production raid index/polling policy against large completed history; no live raids."""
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
using System;using System.Linq;using System.Collections.Generic;using Newtonsoft.Json;
class CountingList<T>:List<T>{public static int Visits;public new IEnumerator<T> GetEnumerator(){foreach(var item in (List<T>)this){Visits++;yield return item;}}}
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}}
class BaseEntity{public bool IsDestroyed;public void Kill(){IsDestroyed=true;}}
class BasePlayer{public static List<BasePlayer> activePlayerList=new();}
static class Random{public static int Range(int a,int b)=>a;}
class Plugin{public int StatusCalls;public object Call(string name,params object[] args){if(name=="KittyApiVersion")return 6;if(name=="KittyStatus"){StatusCalls++;return JsonConvert.SerializeObject(new{State="active",HasLocation=true,Delivered=true,X=1,Y=2,Z=3,Radius=50});}return true;}}
class Test{
 Settings settings=new();Ledger ledger=new();bool initialized=true,stopping;Plugin RaidableBases=new();Dictionary<string,Zone> zones=new();Dictionary<BaseEntity,Purchase> protectedDrops=new();const long Now=100000;int saves;
 void SaveLedger(Purchase p=null){if(p!=null)IndexPurchase(p);saves++;}void Refund(Purchase p){}void CancelAndRefund(Purchase p,string reason){}void Notify(Purchase p,string message){}void PrintError(string message){throw new Exception(message);}void PrintWarning(string message){}void Puts(string message){}
 MEMBERS
 static int checks;static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 Purchase Add(string id,ulong owner,string state="queued",bool pub=false,int slot=0){var p=new Purchase{Id=id,Owner=owner,Members=owner==0?new():new(){owner},State=state,Public=pub,Pool="easy",Slot=slot,Price=pub?0:100,Created=Now,Delivered=Now};ledger.Purchases.Add(p);IndexPurchase(p);return p;}
 static void Main(){var t=new Test();for(int i=0;i<100000;i++)t.ledger.Purchases.Add(new(){Id="history-"+i,Owner=123,Members=new(){123,456},State=i%2==0?"closed":"refunded",Pool="easy",Price=100});t.RebuildPurchaseIndexes();Check(t.privateOpen.Count==0&&t.publicOpen.Count==0&&t.refundWork.Count==0&&t.memberRaids.Count==0,"100000 terminal records are excluded from active work and member indexes");CountingList<Purchase>.Visits=0;
 var first=t.Add("first",1);first.Members.Add(2);t.IndexPurchase(first);Check(t.HasOpenRaid(1)&&t.HasOpenRaid(2)&&!t.HasOpenRaid(3)&&t.privateOpen.Count==1,"owner and purchase-time team members share one open private raid");first.Members.Remove(2);first.Members.Add(3);t.IndexPurchase(first);Check(!t.HasOpenRaid(2)&&t.HasOpenRaid(3),"membership replacement retires frozen previous members");
 first.State="review";t.IndexPurchase(first);Check(t.HasReview(1)&&!t.HasOpenRaid(1)&&!t.HasOpenRaid(3)&&t.privateOpen.Count==0,"review releases raid participation and blocks payer's new purchase");first.State="refund_due";t.IndexPurchase(first);Check(!t.HasReview(1)&&t.refundWork.Count==1,"refund queue is independent of review/history");first.State="refunded";t.IndexPurchase(first);Check(t.refundWork.Count==0&&t.ownerReviews.Count==0,"terminal refund retires all live work");
 var publicRaid=t.Add("public",0,pub:true);Check(!t.HasOpenRaid(0)&&t.publicSlots["easy/0"]==publicRaid,"unclaimed public slot has no phantom player membership");publicRaid.Owner=10;publicRaid.Members=new(){10,11};publicRaid.Claimed=Now;t.IndexPurchase(publicRaid);Check(t.HasOpenRaid(10)&&t.HasOpenRaid(11)&&!t.HasOpenRaid(10,"public"),"claim binds exact snapshot and excludes its own raid during conflict lookup");var other=t.Add("other",11);Check(t.HasOpenRaid(11,"public")&&t.HasOpenRaid(11,"other"),"conflicting second membership cannot bypass one raid via exclusion");other.State="closed";t.IndexPurchase(other);Check(!t.HasOpenRaid(11,"public"),"closing second raid removes only its membership");
 var debit=t.Add("debit",20,"debit_intent");var refund=t.Add("refund",20,"refund_intent");Check(t.LatestUncertain(20)==refund,"latest uncertain operation follows insertion order even within same second");refund.State="review";t.IndexPurchase(refund);Check(t.LatestUncertain(20)==debit&&t.HasReview(20),"review and in-flight payment lookup retain their separate meaning");debit.State="closed";t.IndexPurchase(debit);Check(t.LatestUncertain(20)==null,"closed payment cannot be selected by exception recovery");
 first.State="active";first.Members=new(){1,3};t.IndexPurchase(first);publicRaid.State="active";t.IndexPurchase(publicRaid);t.Tick();Check(t.RaidableBases.StatusCalls==2&&t.zones.Count==2,"periodic status polling touches only two live raids beside 100000 historical purchases");Check(CountingList<Purchase>.Visits==0,"ordinary membership/review/public-slot and polling paths never enumerate global history");
 var drop=new BaseEntity();publicRaid.Owner=0;publicRaid.Members.Clear();t.IndexPurchase(publicRaid);t.protectedDrops.Add(drop,publicRaid);t.Close(publicRaid);Check(drop.IsDestroyed&&t.publicOpen.Count==0&&!t.publicSlots.ContainsKey("easy/0")&&t.ledger.PublicNext["easy/0"]==Now+300,"unclaimed public close cleans owned drops, releases slot and retains refill cooldown");
 Check(Policy.HasAccess(10,10,new(){10,11},false)&&Policy.HasAccess(11,10,new(){10,11},false)&&!Policy.HasAccess(12,10,new(){10,11},false)&&Policy.HasAccess(12,10,new(){10,11},true),"owner/team snapshot and explicit bypass policy remain unchanged");
 var restored=JsonConvert.DeserializeObject<Ledger>(JsonConvert.SerializeObject(t.ledger));var hot=new Test{ledger=restored};hot.RebuildPurchaseIndexes();Check(hot.HasOpenRaid(1)&&!hot.HasOpenRaid(10)&&hot.HasReview(20)&&hot.FindPurchase("history-0").State=="closed","JSON reload rebuilds exact active and historical identity lookups");hot.ledger.Purchases.Add(hot.ledger.Purchases[0]);bool duplicate=false;try{hot.RebuildPurchaseIndexes();}catch{duplicate=true;}Check(duplicate,"duplicate persisted record IDs cannot silently replace an indexed owner");
 Console.WriteLine("PASS: "+checks+" production raid index/polling/team/refill/reload checks with 100000 historical records");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/KittyRaidExtensions.cs').read_text();pieces=[]
    for name in ('PoolConfig','PublicConfig','Settings','Purchase','Ledger'):
        pieces.append(helper.member(source,'public class '+name))
    for name in ('Snapshot','Zone'):pieces.append(helper.member(source,'private class '+name))
    pieces.append(helper.member(source,'public static class Policy'))
    for name in ('RemoveRaidMember','IndexPurchase','FindPurchase','HasOpenRaid','HasReview','LatestUncertain','RebuildPurchaseIndexes','Status','Tick','TickPublic','Close'):
        match=re.search(r'^        private [^\n]+\b'+name+r'\(',source,re.M);pieces.append(helper.member(source,source[match.start():source.index('(',match.start())+1].strip()))
    for name in ('BridgeReady','EnglishDifficulty'):
        pieces.append(re.search(r'^        private (?:static )?[^\n]+\b'+name+r'\([^;]+;',source,re.M).group())
    pieces.append(source.split('// BEGIN KITTY LIVE INDEXES')[1].split('// END KITTY LIVE INDEXES')[0]);program=CODE.replace(' MEMBERS','\n'.join(pieces)).replace('UnityEngine.Random.Range','Random.Range').replace('public List<Purchase> Purchases = new List<Purchase>();','public CountingList<Purchase> Purchases = new CountingList<Purchase>();')
    with tempfile.TemporaryDirectory(prefix='kitty-index-tests-')as directory:
        work=Path(directory);(work/'Program.cs').write_text(program);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'));(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
