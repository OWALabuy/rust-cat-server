#!/usr/bin/env python3
"""Real journal/snapshot boundaries for normal recycling world saves; native operations doubled."""
import argparse
import importlib.util
from pathlib import Path
spec=importlib.util.spec_from_file_location('harness',Path(__file__).with_name('test-shop-recycling.py'));harness=importlib.util.module_from_spec(spec);spec.loader.exec_module(harness)
TESTS=harness.TESTS[:harness.TESTS.index(' static void Main(){')]+r'''
 static string Journal()=>Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.journal");
 static void Grow(object p){var map=(System.Collections.IDictionary)Get(p,"transactionsById");var tx=map.Values.Cast<object>().Last();var token=Newtonsoft.Json.Linq.JObject.FromObject(tx);token["fixture_padding"]=new string('x',60000);var journal=Get(p,"transactionJournal");while((long)journal.GetType().GetProperty("Bytes").GetValue(journal)<4L*1024*1024)journal.GetType().GetMethods(flags).Single(m=>m.Name=="Append"&&m.GetParameters().Length==1).Invoke(journal,new object[]{new Dictionary<string,object>{{"t:"+(string)Get(tx,"Id"),token}}});}
 static void Main(){
 var p=Setup();prices["wood"]=.02;var item=Add("wood",player.inventory.containerMain,100);Assert(Sell(p,"wood",40)==null,"fixture partial sale creates a durable returned-asset obligation");string path=Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.json");var snapshot=File.ReadAllBytes(path);var journal=File.ReadAllBytes(Journal());for(int i=0;i<2000;i++)Call(p,"OnServerSave");Assert(File.ReadAllBytes(path).SequenceEqual(snapshot)&&File.ReadAllBytes(Journal()).SequenceEqual(journal),"2000 ordinary saves do not rewrite small recycling history");Grow(p);Call(p,"OnServerSave");Assert(new FileInfo(Journal()).Length==0&&!File.ReadAllBytes(path).SequenceEqual(snapshot)&&(long)Get(p,"escrowBytes")>0,"4MiB checkpoint bounds log growth without releasing any return evidence");Call(p,"OnServerInitialized");Assert((bool)Get(p,"healthy")&&item.amount==60&&balance==.8&&deposits==1&&((System.Collections.IDictionary)Get(p,"transactionsById")).Count==1,"cold replay of checkpoint preserves exact original remainder, paid amount and outstanding native proof");
 p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);Sell(p,"wood",40);path=Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.json");Grow(p);snapshot=File.ReadAllBytes(path);journal=File.ReadAllBytes(Journal());Directory.CreateDirectory(path+".tmp");Call(p,"OnServerSave");Assert(!(bool)Get(p,"healthy")&&File.ReadAllBytes(path).SequenceEqual(snapshot)&&File.ReadAllBytes(Journal()).SequenceEqual(journal),"real checkpoint refusal keeps the complete original evidence and closes new sales");Directory.Delete(path+".tmp");Call(p,"OnServerInitialized");Assert((bool)Get(p,"healthy")&&item.amount==60&&deposits==1&&(long)Get(p,"escrowBytes")>0,"cold recovery after repair retains original asset obligations without repeat credit");
 Console.WriteLine("ALL "+passed+" production recycling checkpoint checks passed.");}
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');harness.run_tests(parser.parse_args().dotnet,TESTS)
if __name__=='__main__':main()
