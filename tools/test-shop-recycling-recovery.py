#!/usr/bin/env python3
"""Exercise queued production recycling recovery with exact items and real journal files."""
import argparse
import importlib.util
from pathlib import Path

spec = importlib.util.spec_from_file_location('recycling_harness', Path(__file__).with_name('test-shop-recycling.py'))
harness = importlib.util.module_from_spec(spec)
spec.loader.exec_module(harness)

TESTS = harness.TESTS[:harness.TESTS.index(' static void Main(){')] + r'''
 static bool LargeRestart = true;
 static object Paid(Oxide.Plugins.ShopRecycling p,BasePlayer owner,Item item,int amount=0) {
  var tx=NewNested("Transaction");Set(tx,"Id",Guid.NewGuid().ToString("N"));Set(tx,"Player",owner.UserIDString);Set(tx,"Phase","Paid");
  Set(tx,"Amount",1d);Set(tx,"Before",0d);Set(tx,"After",1d);
  var line=NewNested("Line");Set(line,"Uid",item.uid.Value);Set(line,"Skin",item.skin);Set(line,"Shortname",item.info.shortname);
  Set(line,"OriginalAmount",item.amount);Set(line,"Amount",amount==0?item.amount:amount);Set(line,"CustomName",item.name);Set(line,"Unit",1d);
  ((System.Collections.IList)Get(tx,"Lines")).Add(line);((System.Collections.IList)Get(Get(p,"ledger"),"Transactions")).Add(tx);Call(p,"SaveLedger",tx);return tx;
 }
 static void Tick(Oxide.Plugins.ShopRecycling p) {
  var callbacks=p.timer.Tasks.ToArray();p.timer.Tasks.Clear();UnityEngine.Time.frameCount++;
  foreach(var callback in callbacks)callback();
 }
 static int QueueCount(Oxide.Plugins.ShopRecycling p)=>((HashSet<string>)Get(p,"recoveryPlayers")).Count;
 static string Phase(object tx)=>(string)Get(tx,"Phase");
 static Tuple<Oxide.Plugins.ShopRecycling,Item> ChainFixture() {
  var plugin=Setup();prices["wood"]=.02;var stack=Add("wood",player.inventory.containerMain,100);
  if(Sell(plugin,"wood",40)!=null||Sell(plugin,"wood",20)!=null||stack.amount!=40)throw new Exception("chain fixture sales failed");
  return Tuple.Create(plugin,stack);
 }
 static void PreviousProcess(Oxide.Plugins.ShopRecycling plugin) {
  Set(Get(plugin,"ledger"),"Process","previous-process");var log=Get(plugin,"transactionJournal");
  Call(plugin,"WriteTransactionSnapshot",(long)log.GetType().GetProperty("Sequence").GetValue(log));
 }
 static void Main(){
  var p=Setup();Call(p,"Recover",player);Drain(p);Assert(ItemManager.Scans==0&&QueueCount(p)==0,"clean connections do not scan the world");
  var item=Add("wood",player.inventory.containerMain,100);var tx=Paid(p,player,item,40);
  for(int i=0;i<100;i++)Call(p,"Recover",player);
  Assert(item.amount==60&&Phase(tx)=="Done"&&QueueCount(p)==0&&deposits==0&&ItemManager.Scans==0,"live exact partial stack is recovered synchronously once with no new bank call or frame wait");AssertMove(p,item,null);

  p=Setup();var ledger=Get(p,"ledger");var history=(System.Collections.IList)Get(ledger,"Transactions");
  for(int i=0;i<100000;i++){var h=NewNested("Transaction");Set(h,"Id","history-"+i);Set(h,"Player","42");Set(h,"Phase","SavedInProcess");Set(h,"Amount",1d);Set(h,"After",1d);history.Add(h);}
  Call(p,"RebuildTransactions");Call(p,"WriteTransactionSnapshot",0L);
  for(int i=0;i<100000;i++)ItemManager.Create(new ItemDefinition{shortname="stone"},1).MoveToContainer(new ItemContainer());
  var external=new ItemContainer{capacity=1000};var originals=new List<Item>();
  for(int i=0;i<100;i++){var value=Add("wood",external);originals.Add(value);Paid(p,player,value);}
  var other=new BasePlayer{userID=2};BasePlayer.activePlayerList.Add(other);BasePlayer.sleepingPlayerList.Add(player);var otherItem=Add("metal.fragments",external);Paid(p,other,otherItem);
  ItemManager.Scans=ItemManager.Visits=0;Call(p,"OnServerInitialized");
  Assert(ItemManager.Scans==1&&ItemManager.Visits==100101&&originals.All(x=>x.Destroyed)&&otherItem.Destroyed&&QueueCount(p)==0,"one cold lookup recovers both owners' 101 live receipts in the original synchronous call");
  Assert(deposits==0&&bankSaves==0&&(long)Get(p,"synchronousRecovered")==101,"live recovery never re-credits and does not defer consumable items into the frame queue");

  p=Setup();external=new ItemContainer();item=Add("wood",external);tx=Paid(p,player,item);ulong uid=item.uid.Value;item.Remove();
  for(int i=0;i<100;i++)Call(p,"Recover",player);
  Assert(ItemManager.Scans==1&&QueueCount(p)==1&&Phase(tx)=="Paid","100 missing-receipt requests reuse one completed observation and queue one owner");
  var appeared=Add("wood",player.inventory.containerMain);appeared.uid=new ItemId(uid);AssertMove(p,appeared,false);
  long recovered=(long)Get(p,"recoveredTransactions");Tick(p);
  Assert(!appeared.Destroyed&&Phase(tx)=="Done"&&(long)Get(p,"recoveredTransactions")==recovered+1&&ItemManager.Scans==1,"pure receipt callback never consumes a later same UID or rescans items");AssertMove(p,appeared,null);
  var fresh=Paid(p,player,appeared);Recover(p);Assert(appeared.Destroyed&&Phase(fresh)=="Done","a new transaction cannot inherit an old transaction's absence observation");

  p=Setup();external=new ItemContainer();item=Add("wood",external);tx=Paid(p,player,item);item.Remove();otherItem=Add("wood",external);var otherTx=Paid(p,player,otherItem);otherItem.Remove();Call(p,"Recover",player);
  var shared=(int[])AppDomain.CurrentDomain.GetData("owalabuy.rustserver.reward-frame-budget.v1");shared[0]=UnityEngine.Time.frameCount+1;Tick(p);
  Assert(Phase(tx)=="Paid"&&Phase(otherTx)=="Paid","another plugin's shared frame slot blocks pure receipt commits");
  int generation=(int)Get(p,"recoveryGeneration");Call(p,"ContinueRecovery",generation);Call(p,"ContinueRecovery",generation);
  Assert(Phase(otherTx)=="Paid","duplicate same-frame callbacks cannot use a reserved shared slot");
  player.inventory=null;Drain(p);Assert(Phase(otherTx)=="Done"&&QueueCount(p)==0&&ItemManager.Scans==1,"disconnect or lost body cannot prevent item-free receipt completion");

  p=Setup();var gun=Add("rifle.ak",player.inventory.containerMain);gun.Held=new BaseProjectile();gun.contents=new ItemContainer();var attachment=Add("scope",gun.contents);Add("laser",gun.contents);tx=Paid(p,player,gun);player.inventory.containerMain.capacity=1;
  Call(p,"Recover",player);var isolated=gun.parent;
  Assert(!gun.Destroyed&&attachment.parent==gun.contents&&isolated!=player.inventory.containerMain&&Phase(tx)=="Paid"&&Get(Get(tx,"Escrow"),"Fault")!=null&&QueueCount(p)==0&&deposits==0,"full main inventory isolates the exact paid gun and attachments without returning a usable paid source or re-credit");AssertMove(p,gun,false);
  Call(p,"OnServerInitialized");Drain(p);
  var heldTx=((System.Collections.IDictionary)Get(p,"transactionsById"))[(string)Get(tx,"Id")];
  Assert(!gun.Destroyed&&ReferenceEquals(gun.parent,isolated)&&attachment.parent==gun.contents&&Phase(heldTx)=="Paid"&&Get(Get(heldTx,"Escrow"),"Fault")!=null&&QueueCount(p)==0,"paid fault and exact isolated gun survive reload without automatic consume or return");AssertMove(p,gun,false);
  player.inventory.containerMain.capacity=4;
  Call(p,"Resolve",new ConsoleSystem.Arg{Args=new[]{(string)Get(tx,"Id"),"retry"}});
  Assert(gun.Destroyed&&attachment.parent==player.inventory.containerMain&&Phase(heldTx)=="Done"&&deposits==0&&bankSaves==0,"operator retry after capacity is available consumes only the isolated original, returns original attachments and never re-credits");

  p=Setup();external=new ItemContainer();item=Add("wood",external);tx=Paid(p,player,item);item.Remove();Call(p,"Recover",player);SaveRestore.IsSaving=true;Tick(p);
  Assert(Phase(tx)=="Paid"&&QueueCount(p)==1,"world save pauses pure receipt commits");SaveRestore.IsSaving=false;Drain(p);Assert(Phase(tx)=="Done","pure receipt work resumes after save");

  p=Setup();item=Add("wood",player.inventory.containerMain);tx=Paid(p,player,item);string path=Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.json"),journal=Path.ChangeExtension(path,".journal");var snapshot=File.ReadAllBytes(path);var evidence=File.ReadAllBytes(journal);
  using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Call(p,"Recover",player);
  Assert(item.Destroyed&&!(bool)Get(p,"healthy")&&QueueCount(p)==0&&File.ReadAllBytes(path).SequenceEqual(snapshot)&&File.ReadAllBytes(journal).SequenceEqual(evidence),"live Done append failure leaves durable Paid evidence and does not overwrite the original snapshot");
  Call(p,"Unload");Call(p,"OnServerInitialized");Drain(p);var current=((System.Collections.IDictionary)Get(p,"transactionsById")).Values.Cast<object>().Single();
  Assert((bool)Get(p,"healthy")&&Phase(current)=="Done"&&deposits==0&&bankSaves==0,"reload completes consumed live receipt without another credit");

  p=Setup();external=new ItemContainer();item=Add("wood",external);tx=Paid(p,player,item);uid=item.uid.Value;item.Remove();Call(p,"Recover",player);appeared=Add("wood",player.inventory.containerMain);appeared.uid=new ItemId(uid);
  journal=Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.journal");evidence=File.ReadAllBytes(journal);
  using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Tick(p);
  Assert(!appeared.Destroyed&&!(bool)Get(p,"healthy")&&File.ReadAllBytes(journal).SequenceEqual(evidence)&&QueueCount(p)==0,"pure Done append failure preserves appearing item and original Paid evidence");AssertMove(p,appeared,false);

  p=Setup();external=new ItemContainer();item=Add("wood",external);tx=Paid(p,player,item);uid=item.uid.Value;item.Remove();Call(p,"Recover",player);Call(p,"Unload");appeared=Add("wood",player.inventory.containerMain);appeared.uid=new ItemId(uid);Tick(p);
  Assert(!appeared.Destroyed&&Phase(tx)=="Paid"&&QueueCount(p)==0,"unload invalidates old pure receipt callbacks and observations");

  p=Setup();external=new ItemContainer();item=Add("wood",external);Paid(p,player,item);uid=item.uid.Value;item.Remove();Call(p,"Recover",player);var oldWorld=SaveRestore.SaveCreatedTime;SaveRestore.SaveCreatedTime=oldWorld.AddMinutes(1);appeared=Add("wood",player.inventory.containerMain);appeared.uid=new ItemId(uid);Tick(p);
  Assert(!appeared.Destroyed&&!(bool)Get(p,"ready")&&QueueCount(p)==0,"same-seed new save stops old receipt completion before touching reused IDs");Call(p,"OnServerInitialized");Drain(p);
  Assert((bool)Get(p,"healthy")&&!appeared.Destroyed&&((System.Collections.IDictionary)Get(p,"transactionsById")).Count==0,"new-world initialization discards old Paid receipts before any live recovery");SaveRestore.SaveCreatedTime=oldWorld;

  p=Setup();var owners=new List<BasePlayer>();var receipts=new List<object>();
  for(int i=0;i<257;i++){var owner=new BasePlayer{userID=(ulong)(1000+i)};owners.Add(owner);var value=Add("wood",owner.inventory.containerMain);receipts.Add(Paid(p,owner,value));value.Remove();Call(p,"Recover",owner);}
  Assert(QueueCount(p)==256&&(int)Get(p,"recoveryOverflows")==1&&receipts.All(x=>Phase(x)=="Paid"),"pure queue admits at most 256 owners and retains overflow debt without changing items");
  var liveOwner=new BasePlayer{userID=9000};var liveItem=Add("wood",liveOwner.inventory.containerMain);var liveTx=Paid(p,liveOwner,liveItem);Call(p,"Recover",liveOwner);
  Assert(liveItem.Destroyed&&Phase(liveTx)=="Done"&&QueueCount(p)==256,"queue saturation never defers live physical recovery");
  Tick(p);int afterBatch=QueueCount(p);Call(p,"Recover",owners.Last());Assert(QueueCount(p)==afterBatch+1&&(int)Get(p,"recoveryOverflows")==1,"overflow pure receipt is admitted by a later request after slots free");Drain(p);
  Assert(receipts.All(x=>Phase(x)=="Done")&&QueueCount(p)==0&&deposits==0,"pure queue drains admitted debt without any new credit");

  p=Setup();var receiptsForBatch=new List<object>();
  for(int i=0;i<32;i++){var value=Add("wood",player.inventory.containerMain);receiptsForBatch.Add(Paid(p,player,value));value.Remove();}Call(p,"Recover",player);
  Assert(((string)Call(p,"CheckPlayer",player)).Contains("processing"),"normal pure recovery uses the short processing message instead of operator-review guidance");Drain(p);
  Assert((int)Get(p,"largestRecoveryBatch")>1&&(int)Get(p,"largestRecoveryBatch")<=32,"pure recovery shares one durable append across at most 32 receipts");Call(p,"OnServerInitialized");
  Assert(((System.Collections.IDictionary)Get(p,"transactionsById")).Count==32&&((System.Collections.IDictionary)Get(p,"pendingPlayers")).Count==0&&deposits==0,"real multi-receipt journal frames replay all Done results without re-credit");

  p=Setup();for(int i=0;i<10;i++){var value=Add("wood",player.inventory.containerMain);value.name=new string('x',20000);Paid(p,player,value);value.Remove();}Recover(p);
  Assert((int)Get(p,"largestRecoveryBatch")<=3&&(long)Get(p,"largestRecoveryBytes")<=65536&&(int)Get(p,"oversizedRecoveryBatches")==0,"large business strings split batches by serialized bytes before the 32-receipt count limit");
  p=Setup();item=Add("wood",player.inventory.containerMain);item.name=new string('x',100000);tx=Paid(p,player,item);item.Remove();Recover(p);
  Assert(Phase(tx)=="Done"&&(int)Get(p,"largestRecoveryBatch")==1&&(int)Get(p,"oversizedRecoveryBatches")==1&&(long)Get(p,"largestRecoveryBytes")<1048576,"one previously valid record above the normal byte target commits alone under the journal frame cap");

  p=Setup();receiptsForBatch.Clear();for(int i=0;i<8;i++){var value=Add("wood",player.inventory.containerMain);receiptsForBatch.Add(Paid(p,player,value));value.Remove();}Call(p,"Recover",player);
  journal=Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.journal");evidence=File.ReadAllBytes(journal);
  using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Tick(p);
  Assert(receiptsForBatch.All(x=>Phase(x)=="Paid")&&((System.Collections.IDictionary)Get(p,"lockedItems")).Count==8&&((System.Collections.IDictionary)Get(p,"paidPositions")).Count==8&&File.ReadAllBytes(journal).SequenceEqual(evidence)&&!(bool)Get(p,"healthy"),"actual batch append failure preserves all original Paid phases and durable evidence");

  foreach(int restoredQuantity in new[]{100,60,40}) foreach(bool reversed in new[]{false,true}) {
   var fixture=ChainFixture();p=fixture.Item1;item=fixture.Item2;var records=(System.Collections.IList)Get(Get(p,"ledger"),"Transactions");
   if(reversed){var first=records[0];records[0]=records[1];records[1]=first;}
   external=new ItemContainer();item.amount=restoredQuantity;item.MoveToContainer(external);PreviousProcess(p);ItemManager.Scans=0;Call(p,"OnServerInitialized");
   Assert((bool)Get(p,"healthy")&&item.amount==40&&QueueCount(p)==0&&deposits==2&&bankSaves==2&&ItemManager.Scans==1,"actual serial partial sales recover synchronously from "+restoredQuantity+" reversed="+reversed+" and release the legitimate remainder");AssertMove(p,item,null);
  }
  foreach(int restoredQuantity in new[]{100,80,50}) foreach(bool reversed in new[]{false,true}) {
   p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);uid=item.uid.Value;
   Assert(Sell(p,"wood",20)==null&&item.amount==80,"mixed fixture performs the original first sale");
   var legacyTx=((System.Collections.IList)Get(Get(p,"ledger"),"Transactions"))[0];Set(legacyTx,"Escrow",null);Call(p,"SaveLedger",legacyTx);
   Assert(Sell(p,"wood",30)==null&&item.amount==50,"mixed legacy/new fixture completes its second sale");
   var mixed=(System.Collections.IList)Get(Get(p,"ledger"),"Transactions");
   if(reversed){var first=mixed[0];mixed[0]=mixed[1];mixed[1]=first;}
   external=new ItemContainer();item.amount=restoredQuantity;item.MoveToContainer(external);PreviousProcess(p);ItemManager.Scans=0;
   Call(p,"OnServerInitialized");Drain(p);
   Assert((bool)Get(p,"healthy")&&item.uid.Value==uid&&item.amount==50&&QueueCount(p)==0&&deposits==2&&bankSaves==2&&ItemManager.Scans==1&&ItemManager.All.Count==1&&((System.Collections.IDictionary)Get(p,"transactionsById")).Values.Cast<object>().All(x=>Phase(x)=="Done"),"legacy-before-escrow shared UID recovers from "+restoredQuantity+" reversed="+reversed+" in quantity order without re-credit or new item");AssertMove(p,item,null);
  }
  foreach(string defect in new[]{"owner","full","quantity","duplicate-original","skin","multi-line","Crediting","Prepared","Review","duplicate-line"}) {
   var fixture=ChainFixture();p=fixture.Item1;item=fixture.Item2;var records=(System.Collections.IList)Get(Get(p,"ledger"),"Transactions");var first=records[0];var last=records[1];var firstLine=((System.Collections.IList)Get(first,"Lines"))[0];var lastLine=((System.Collections.IList)Get(last,"Lines"))[0];
   if(defect=="owner")Set(last,"Player","2");
   else if(defect=="full"){Set(firstLine,"OriginalAmount",100);Set(firstLine,"Amount",100);Set(lastLine,"OriginalAmount",100);Set(lastLine,"Amount",100);}
   else if(defect=="quantity")Set(lastLine,"OriginalAmount",61);
   else if(defect=="duplicate-original")Set(lastLine,"OriginalAmount",100);
   else if(defect=="skin")Set(lastLine,"Skin",77UL);
   else if(defect=="multi-line"){var extra=NewNested("Line");Set(extra,"Uid",item.uid.Value+9000000);Set(extra,"Shortname","wood");Set(extra,"OriginalAmount",1);Set(extra,"Amount",1);((System.Collections.IList)Get(last,"Lines")).Add(extra);}
   else if(defect=="duplicate-line")((System.Collections.IList)Get(last,"Lines")).Add(lastLine);
   else {Set(first,"Phase","Paid");Set(last,"Phase",defect);}
   item.amount=100;PreviousProcess(p);Call(p,"OnServerInitialized");Drain(p);
   Assert(!(bool)Get(p,"healthy")&&item.amount==100&&deposits==2&&QueueCount(p)==0,"unsafe shared UID "+defect+" closes recovery without consuming or re-crediting");
  }
  {
   var fixture=ChainFixture();p=fixture.Item1;item=fixture.Item2;item.amount=80;PreviousProcess(p);Call(p,"OnServerInitialized");Drain(p);
   var faultReceipts=((System.Collections.IDictionary)Get(p,"transactionsById")).Values.Cast<object>().ToArray();
   Assert((bool)Get(p,"healthy")&&item.amount==80&&!ReferenceEquals(item.parent,player.inventory.containerMain)&&!ReferenceEquals(item.parent,player.inventory.containerBelt)&&!ReferenceEquals(item.parent,player.inventory.containerWear)&&deposits==2&&faultReceipts.All(x=>Phase(x)=="Paid")&&faultReceipts.Any(x=>Get(x,"Escrow")!=null&&Get(Get(x,"Escrow"),"Fault")!=null),"quantity outside every exact chain boundary isolates the exact original and stops its entire shared chain without re-credit");AssertMove(p,item,false);
   Assert(player.inventory.Take("wood",80)==0&&item.amount==80,"native inventory consumption cannot reach the quarantined uncertain partial stack");
   Call(p,"Recover",player);Drain(p);Assert(item.amount==80&&faultReceipts.All(x=>Phase(x)=="Paid")&&deposits==2,"repeated recovery cannot skip the faulted first transaction and consume the later shared UID record");
  }

  p=Setup();item=Add("wood",player.inventory.containerMain,100);tx=Paid(p,player,item,40);item.amount=60;var inconsistent=Paid(p,player,item,20);
  // Corrupt a valid already-indexed chain in memory; index construction itself
  // now rejects invalid shared records even during rebuild.
  Set(tx,"Phase","Review");Set(((System.Collections.IList)Get(inconsistent,"Lines"))[0],"OriginalAmount",80);item.amount=80;
  journal=Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.journal");evidence=File.ReadAllBytes(journal);bool rejected=false;
  try{Call(p,"Resolve",new ConsoleSystem.Arg{Args=new[]{(string)Get(tx,"Id"),"paid"}});}catch(TargetInvocationException){rejected=true;}
  Assert(rejected&&!(bool)Get(p,"healthy")&&item.amount==80&&File.ReadAllBytes(journal).SequenceEqual(evidence),"already-indexed Review-to-Paid transition revalidates an invalid shared chain before persistence or item operations");

  if(LargeRestart) {
   p=Setup();var hugeLedger=Get(p,"ledger");var huge=(System.Collections.IList)Get(hugeLedger,"Transactions");
   for(int i=0;i<100000;i++) {
    var old=NewNested("Transaction");Set(old,"Id","completed-"+i);Set(old,"Player",player.UserIDString);Set(old,"Phase","Done");Set(old,"Amount",1d);Set(old,"After",1d);var line=NewNested("Line");Set(line,"Uid",9000000000UL+(ulong)i);Set(line,"Shortname","wood");Set(line,"OriginalAmount",1);Set(line,"Amount",1);Set(line,"Unit",1d);((System.Collections.IList)Get(old,"Lines")).Add(line);huge.Add(old);
   }
   var live=Add("wood",player.inventory.containerMain,100);var chainFirst=Paid(p,player,live,40);live.amount=60;var chainSecond=Paid(p,player,live,20);live.amount=100;
   Set(hugeLedger,"Process","previous-process");Call(p,"RebuildTransactions");Call(p,"WriteTransactionSnapshot",0L);balance=100000;
   var initialization=System.Diagnostics.Stopwatch.StartNew();Call(p,"OnServerInitialized");initialization.Stop();
   Assert((bool)Get(p,"healthy")&&live.amount==40&&QueueCount(p)==1&&ItemManager.Scans==1&&(long)Get(p,"synchronousRecovered")==2&&((HashSet<string>)Get(p,"missingRecovery")).Count==100000,"100000 old Done share one lookup while the same owner's live partial chain and valid remainder settle before initialization returns");
   path=Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.json");journal=Path.ChangeExtension(path,".journal");byte[] coldHash;using(var input=File.OpenRead(path))coldHash=System.Security.Cryptography.SHA256.HashData(input);
   AssertMove(p,live,null);long previous=(long)Get(p,"recoveredTransactions");bool bounded=true;int frames=0;
   while(p.timer.Tasks.Count>0){Tick(p);long progress=(long)Get(p,"recoveredTransactions");bounded &= progress-previous<=32;previous=progress;if(++frames%25000==0)Console.WriteLine("Old Done recovery progress="+frames+", worldScans="+ItemManager.Scans);if(frames>100005)throw new Exception("historical recovery stuck");}
   byte[] finalHash;using(var input=File.OpenRead(path))finalHash=System.Security.Cryptography.SHA256.HashData(input);
   Assert(bounded&&previous==100002&&frames>=3125&&QueueCount(p)==0&&((HashSet<string>)Get(p,"missingRecovery")).Count==0,"100000 pure missing receipts commit at most 32 per shared frame and release all frozen IDs");
   Assert(ItemManager.Scans==1&&deposits==0&&bankSaves==0&&balance==100000&&ItemManager.All.Count==1,"pure commits never inspect items, create goods, re-credit or save the bank");
   Assert(coldHash.SequenceEqual(finalHash)&&new FileInfo(journal).Length<64L*1024*1024,"pure receipt commits append below the journal limit without rewriting the historical snapshot");
   Console.WriteLine("Recovery runtime=net8.0/Linux; oldDone=100000; liveReceipts=2; frames="+frames+"; worldScans="+ItemManager.Scans+"; journalBytes="+new FileInfo(journal).Length+"; coldInitializationMs="+initialization.Elapsed.TotalMilliseconds+"; maximumCommitMs="+Get(p,"maximumRecoveryMs")+"; largestBatch="+Get(p,"largestRecoveryBatch")+"; largestBatchBytes="+Get(p,"largestRecoveryBytes")+"; maximumPrepareMs="+Get(p,"maximumRecoveryPrepareMs")+" (stand-ins and real temporary files)");
  }
  Console.WriteLine("ALL "+passed+" queued recovery checks passed.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/dotnet-portablemini/dotnet')
    parser.add_argument('--skip-large-restart', action='store_true', help='Skip the 100000-receipt restart scenario during focused iteration.')
    args = parser.parse_args()
    tests = TESTS.replace('static bool LargeRestart = true;', 'static bool LargeRestart = false;') if args.skip_large_restart else TESTS
    harness.run_tests(args.dotnet, tests)


if __name__ == '__main__':
    main()
