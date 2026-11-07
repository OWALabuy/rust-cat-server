#!/usr/bin/env python3
"""Exercise production startup binding and live save fences with real journal files."""
import argparse
import importlib.util
from pathlib import Path

spec = importlib.util.spec_from_file_location('recycling_harness', Path(__file__).with_name('test-shop-recycling.py'))
harness = importlib.util.module_from_spec(spec)
spec.loader.exec_module(harness)

TESTS = harness.TESTS[:harness.TESTS.index(' static void Main(){')] + r'''
 static readonly DateTime Birth=new DateTime(2026,11,5,23,54,35,DateTimeKind.Utc);
 static Oxide.Plugins.ShopRecycling Fresh(DateTime date){SaveRestore.SaveCreatedTime=date;SaveRestore.WipeId="same-world";World.Seed=1264853808;World.Size=4250;return Setup();}
 static void Snapshot(object p){var log=Get(p,"transactionJournal");Call(p,"WriteTransactionSnapshot",(long)log.GetType().GetProperty("Sequence").GetValue(log));}
 static string LedgerFile()=>Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.json");
 static void Main(){
  var p=Fresh(Birth.AddTicks(3931320));prices["flamethrower"]=3;var item=Add("flamethrower",player.inventory.containerMain);
  Assert(Sell(p,"flamethrower",1)==null&&deposits==1&&item.Destroyed,"real completed sale fixture credits once and consumes its exact original");
  var ledger=Get(p,"ledger");string epoch=(string)Get(ledger,"Epoch");Set(ledger,"Process","previous-process");Snapshot(p);SaveRestore.SaveCreatedTime=Birth;
  Call(p,"OnServerInitialized");Assert((bool)Get(p,"ready")&&(bool)Get(p,"healthy"),"fractional first-start birth binds to persisted whole-second birth");
  ledger=Get(p,"ledger");Assert((string)Get(ledger,"Map")==Birth.ToString("o")&&((string)Get(ledger,"Scope")).Contains(":"+Birth.ToString("o")+":"),"both current raw fields rebound only during startup");
  Assert((string)Get(ledger,"Epoch")==epoch&&deposits==1&&balance==3&&item.Destroyed,"binding retains journal epoch, credit and consumed-item result without replay");
  Assert(((System.Collections.IDictionary)Get(p,"transactionsById")).Count==1,"completed receipt survives binding for normal proof retirement");
  Call(p,"OnServerInitialized");Assert((bool)Get(p,"ready")&&deposits==1&&balance==3,"repeat reload stays healthy without re-credit");

  SaveRestore.SaveCreatedTime=Birth.AddTicks(1);Assert(!(bool)Call(p,"RecoveryWorldMatches"),"live work does not normalize a changing same-second birth");SaveRestore.SaveCreatedTime=Birth;
  SaveRestore.WipeId="different-world";Assert(!(bool)Call(p,"RecoveryWorldMatches"),"live work rejects a new wipe ID even with the same seed/birth");SaveRestore.WipeId="same-world";
  World.Seed++;Assert(!(bool)Call(p,"RecoveryWorldMatches"),"live work rejects a changed seed");World.Seed--;
  World.Size++;Assert(!(bool)Call(p,"RecoveryWorldMatches"),"live work rejects a changed map size");World.Size--;
  Assert((bool)Call(p,"RecoveryWorldMatches"),"unchanged exact current world remains eligible");

  foreach(string mode in new[]{"wipe","seed","size","second","malformed","mismatched-birth"}){
   p=Fresh(Birth.AddTicks(3931320));prices["flamethrower"]=3;item=Add("flamethrower",player.inventory.containerMain);Sell(p,"flamethrower",1);ledger=Get(p,"ledger");var uncertain=((System.Collections.IDictionary)Get(p,"transactionsById")).Values.Cast<object>().Single();Set(uncertain,"Phase","Review");Call(p,"SaveLedger",uncertain);
   if(mode=="malformed")Set(ledger,"Scope","invalid");if(mode=="mismatched-birth")Set(ledger,"Map",Birth.AddSeconds(-1).ToString("o"));Snapshot(p);
   var before=File.ReadAllBytes(LedgerFile());var journal=File.ReadAllBytes(Path.ChangeExtension(LedgerFile(),".journal"));
   SaveRestore.SaveCreatedTime=mode=="second"?Birth.AddSeconds(1):Birth;if(mode=="wipe")SaveRestore.WipeId="new-world";if(mode=="seed")World.Seed++;if(mode=="size")World.Size++;
   Call(p,"OnServerInitialized");Call(p,"Unload");
   Assert(!(bool)Get(p,"ready")&&!(bool)Get(p,"healthy"),mode+" startup retains uncertain old-world property and stays closed");
   Assert(File.ReadAllBytes(LedgerFile()).SequenceEqual(before)&&File.ReadAllBytes(Path.ChangeExtension(LedgerFile(),".journal")).SequenceEqual(journal)&&deposits==1&&balance==3,mode+" rejection preserves exact snapshot/journal and credited amount");
  }

  p=Fresh(Birth);ledger=Get(p,"ledger");Set(ledger,"Scope",null);Snapshot(p);Call(p,"OnServerInitialized");Assert((bool)Get(p,"ready")&&!string.IsNullOrEmpty((string)Get(Get(p,"ledger"),"Scope")),"exact legacy timestamp upgrades to a strong scope");
  p=Fresh(Birth.AddTicks(3931320));prices["flamethrower"]=3;item=Add("flamethrower",player.inventory.containerMain);Sell(p,"flamethrower",1);ledger=Get(p,"ledger");var review=((System.Collections.IDictionary)Get(p,"transactionsById")).Values.Cast<object>().Single();Set(review,"Phase","Review");Call(p,"SaveLedger",review);Set(ledger,"Scope",null);Snapshot(p);var legacy=File.ReadAllBytes(LedgerFile());var legacyJournal=File.ReadAllBytes(Path.ChangeExtension(LedgerFile(),".journal"));SaveRestore.SaveCreatedTime=Birth;
  Call(p,"OnServerInitialized");Assert(!(bool)Get(p,"healthy")&&File.ReadAllBytes(LedgerFile()).SequenceEqual(legacy)&&File.ReadAllBytes(Path.ChangeExtension(LedgerFile(),".journal")).SequenceEqual(legacyJournal),"ambiguous legacy fractional receipt requires operator review instead of automatic cross-world migration");
  ledger=Get(p,"ledger");Set(ledger,"Map",Birth.ToString("o"));Set(ledger,"Scope","same-world:"+Birth.ToString("o")+":1264853808:4250");Snapshot(p);Call(p,"OnServerInitialized");Assert((bool)Get(p,"ready")&&deposits==1&&balance==3,"reviewed legacy binding restores service without another credit");
  Console.WriteLine("ALL "+passed+" startup/live world identity and real-file checks passed.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    harness.run_tests(args.dotnet, TESTS)


if __name__ == '__main__':
    main()
