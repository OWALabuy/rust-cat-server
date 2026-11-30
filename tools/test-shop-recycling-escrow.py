#!/usr/bin/env python3
"""Production escrow, failure, exact-reference handoff and durable bank retirement.
Inventory/native operations are explicit synchronous doubles; actual journal files
and bank fsync/hash are real. Native IL/protobuf are checked by the sibling suites.
"""
import argparse
import importlib.util
from pathlib import Path
spec=importlib.util.spec_from_file_location('harness',Path(__file__).with_name('test-shop-recycling.py'))
harness=importlib.util.module_from_spec(spec);spec.loader.exec_module(harness)
TESTS=harness.TESTS[:harness.TESTS.index(' static void Main(){')]+r'''
 static object Last(object p)=>((System.Collections.IDictionary)Get(p,"transactionsById")).Values.Cast<object>().Last();
 static string Phase(object tx)=>(string)Get(tx,"Phase");
 static object Escrow(object tx)=>Get(tx,"Escrow");
 static bool Held(Item item)=>!item.Destroyed&&item.parent!=null&&item.parent!=player.inventory.containerMain&&item.parent!=player.inventory.containerBelt&&item.parent!=player.inventory.containerWear;
 static Oxide.Plugins.ShopRecycling Reload(Oxide.Plugins.ShopRecycling old){Call(old,"Unload");var p=new Oxide.Plugins.ShopRecycling();Set(p,"settings",Get(old,"settings"));Set(p,"GUIShop",Get(old,"GUIShop"));Set(p,"Economics",Get(old,"Economics"));Call(p,"LoadDefaultMessages");Call(p,"Init");Call(p,"OnServerInitialized");return p;}
 static string Journal()=>Path.Combine(Oxide.Core.Interface.Oxide.DataDirectory,"ShopRecycling.journal");
 static bool HasReceipt(object p)=>((System.Collections.IDictionary)Get(p,"transactionsById")).Count!=0;
 static void Main(){
  var p=Setup();prices["rifle.ak"]=6;var item=Add("rifle.ak",player.inventory.containerBelt);var weapon=new BaseProjectile();item.Held=weapon;player.Active=item.uid;var uid=item.uid.Value;var beforeDirty=item.dirty;
  onDeposit=()=>{Assert(Held(item)&&player.GetActiveItem()==null&&!weapon.Active,"original root is private and inactive before bank call");Assert(player.inventory.FindItemUID(uid)==null&&player.inventory.Take("rifle.ak",1)==0,"inventory lookup and native-style Take cannot reach private escrow");var log=File.ReadAllText(Journal());Assert(log.Contains("Crediting")&&log.Contains("Payload"),"durable native source payload and credit intent precede Deposit");};
  Assert(Sell(p,"rifle.ak",1)==null&&item.Destroyed&&balance==6&&deposits==1,"normal authorized sale disposes exact original once");
  Assert((int)Get(Escrow(Last(p)),"ReservedBytes")==0&&((System.Collections.IDictionary)Get(p,"escrowSizes")).Count==0,"full disposal without returns releases its large payload only after durable Done");

  foreach(string kind in new[]{"flame","chainsaw","melee","thrown"}){
   p=Setup();prices["flamethrower"]=3;item=Add("flamethrower",player.inventory.containerBelt);HeldEntity held=kind=="flame"?(HeldEntity)new FlameThrower{ammo=23}:kind=="chainsaw"?new Chainsaw{ammo=17}:new HeldEntity();item.Held=held;player.Active=item.uid;diskFails=true;
   Assert(Sell(p,"flamethrower",1)!=null&&Held(item)&&player.GetActiveItem()==null&&!held.Active&&balance==3,kind+" ordinary native held type is accepted and isolated on bank failure");
   Assert(!(held is FlameThrower flame)||!flame.Firing,"flame automatic update stopped on deactivation");Assert(!(held is Chainsaw saw)||!saw.Running,"chainsaw automatic update stopped on deactivation");
   var original=item;p=Reload(p);Assert(Held(original)&&deposits==1&&player.inventory.Take("flamethrower",1)==0,"hot reload retains same exact unavailable item without credit retry");
  }

  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);depositFails=true;Assert(Sell(p,"wood",40)!=null&&item.amount==100&&item.parent==player.inventory.containerMain&&balance==0,"unchanged rejected bank returns the entire exact original stack");var tx=Last(p);Assert(Phase(tx)=="Cancelled"&&(bool)Get(Escrow(tx),"Complete"),"rejected credit keeps a durable whole-return receipt");
  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);var root=item;uid=item.uid.Value;
  Assert(Sell(p,"wood",40)==null&&item.uid.Value==uid&&item.amount==60&&item.parent==player.inventory.containerMain&&balance==.8,"partial sale returns the exact original UID and only unsold quantity");
  tx=Last(p);Assert((bool)Get(Escrow(tx),"Complete")&&((System.Collections.IList)Get(Escrow(tx),"Returns")).Count==1,"Done includes a durable delivered remainder obligation");
  Call(p,"OnServerSave");Drain(p);Assert(HasReceipt(p)&&((System.Collections.IDictionary)Get(p,"escrowSizes")).Count==1,"timer and OnServerSave cannot discard unproven return evidence");Proof(p);Assert(!HasReceipt(p)&&(long)Get(p,"escrowBytes")==0,"complete durable native bank sustainably retires returned payload and capacity");

  p=Setup();prices["rifle.ak"]=6;item=Add("rifle.ak",player.inventory.containerMain);var child=Add("scope",new ItemContainer());item.contents=child.parent;var nested=Add("nested",new ItemContainer());child.contents=nested.parent;var ammoDef=new ItemDefinition{shortname="ammo.rifle",stackable=4};item.Held=new BaseProjectile{primaryMagazine=new BaseProjectile.Magazine{contents=10,ammoType=ammoDef}};var childUid=child.uid.Value;var nestedUid=nested.uid.Value;
  Assert(Sell(p,"rifle.ak",1)==null&&item.Destroyed&&child.parent==player.inventory.containerMain&&child.uid.Value==childUid&&nested.parent==child.contents&&nested.uid.Value==nestedUid,"full sale preserves exact attachment and nested UID tree");
  Assert(ItemManager.All.Where(x=>!x.Destroyed&&x.info==ammoDef).Sum(x=>x.amount)==10&&ItemManager.All.Where(x=>!x.Destroyed&&x.info==ammoDef).All(x=>x.amount<=4),"captured exact magazine ammo type/count returns legal stacks once");p=Reload(p);Assert(deposits==1&&ItemManager.All.Where(x=>!x.Destroyed&&x.info==ammoDef).Sum(x=>x.amount)==10,"hot reload never duplicates delivered ammo or attachments");

  p=Setup();prices["flamethrower"]=3;item=Add("flamethrower",player.inventory.containerMain);FileStream locked=null;onBankSave=()=>locked=new FileStream(Journal(),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
  Assert(Sell(p,"flamethrower",1)!=null&&Held(item)&&balance==3&&!(bool)Get(p,"healthy"),"actual Paid journal failure leaves already-paid item unavailable");locked.Dispose();onBankSave=null;p=Reload(p);tx=Last(p);
  Assert(Phase(tx)=="Crediting"&&Held(item)&&deposits==1,"journal replay does not infer payment from transient Paid memory");Reconcile(p,"paid");Assert(item.Destroyed&&Phase(Last(p))=="Done"&&deposits==1,"operator-confirmed bank payment consumes exact same-process original without another deposit");

  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);root=item;locked=null;Item.AfterDirty=x=>{if(x==root&&x.amount==60&&locked==null)locked=new FileStream(Journal(),FileMode.Open,FileAccess.ReadWrite,FileShare.None);};
  Assert(Sell(p,"wood",40)!=null&&Held(item)&&item.amount==60&&balance==.8,"quantity changed but Applied append failure retains exact unsold remainder");locked.Dispose();Item.AfterDirty=null;p=Reload(p);Assert(item.amount==60&&Held(item),"same-process reload retains native debit action receipt");Reconcile(p,"retry");Assert(item.amount==60&&item.parent==player.inventory.containerMain&&deposits==1,"review retry delivers remainder once without second deduction");

  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);root=item;Item.AfterDirty=x=>{if(x==root&&x.amount==60)player.inventory.containerMain.capacity=0;};
  Assert(Sell(p,"wood",40)!=null&&Held(item)&&item.amount==60,"full destination after native deduction keeps all return property held");Item.AfterDirty=null;player.inventory.containerMain.capacity=24;Recover(p);Assert(Held(item),"automatic recovery does not retry an operator-review fault");Reconcile(p,"retry");Assert(item.parent==player.inventory.containerMain&&item.amount==60&&deposits==1,"operator retry after space becomes available conserves partial stack");

  p=Setup();prices["rifle.ak"]=6;item=Add("rifle.ak",player.inventory.containerMain);ammoDef=new ItemDefinition{shortname="ammo.rifle"};item.Held=new BaseProjectile{primaryMagazine=new BaseProjectile.Magazine{contents=10,ammoType=ammoDef}};Item.BeforeSave=x=>{if(x.info==ammoDef)throw new IOException("native payload fault");};
  Assert(Sell(p,"rifle.ak",1)!=null&&Held(item)&&((BaseProjectile)item.Held).primaryMagazine.contents==10,"native ammo payload fault retains source magazine and claimed native result");var allocated=ItemManager.All.Count;Item.BeforeSave=null;Reconcile(p,"retry");Assert(ItemManager.All.Count==allocated&&Held(item),"unfrozen ammo result cannot cause a second allocation on retry");

  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);diskFails=true;Sell(p,"wood",40);tx=Last(p);var store=(Dictionary<string,object[]>)AppDomain.CurrentDomain.GetData("RustPve.ShopRecycling.Escrow.v1");store.Clear();ItemManager.All.Clear();item.parent.itemList.Clear();p=Reload(p);Assert(HasReceipt(p)&&Phase(Last(p))=="Review"&&deposits==1&&ItemManager.All.Count==0,"cold missing original never creates a shortname replacement or loads a payload");

  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);Item.BeforeSave=x=>{if(x==item)throw new IOException("unsupported item payload");};Assert(Sell(p,"wood",40)!=null&&item.parent==player.inventory.containerMain&&deposits==0&&item.amount==100,"unprovable native payload is rejected before payment and detachment");Item.BeforeSave=null;
  var foreign=new ItemContainer();onDeposit=null;var gui=(Oxide.Core.Plugins.Plugin)Get(p,"GUIShop");var api=gui.Api;gui.Api=(n,a)=>{if(n=="CanRecyclingCredit")item.MoveToContainer(foreign);return api(n,a);};Assert(Sell(p,"wood",40)!=null&&deposits==0&&item.parent==foreign,"credit-cap callback cannot make a live sale seize a moved foreign item");

  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);for(int i=0;i<257;i++){depositFails=true;var answer=Sell(p,"wood",1);if(i<256)Assert(answer!=null&&item.parent==player.inventory.containerMain,"bounded rejected credit returns original "+i);}Assert(deposits==256&&(long)Get(p,"escrowBytes")<=16*1024*1024,"retained payload capacity rejects before the 257th bank operation");Proof(p);Assert((long)Get(p,"escrowBytes")==0&&!HasReceipt(p),"bank-backed batched retirement releases all retained capacity");

  p=Setup();var history=(System.Collections.IList)Get(Get(p,"ledger"),"Transactions");
  for(int i=0;i<100000;i++){var oldReceipt=NewNested("Transaction");Set(oldReceipt,"Id","old-receipt-"+i);Set(oldReceipt,"Player","42");Set(oldReceipt,"Phase","SavedInProcess");Set(oldReceipt,"Amount",1d);Set(oldReceipt,"After",1d);history.Add(oldReceipt);}
  Call(p,"RebuildTransactions");Call(p,"WriteTransactionSnapshot",0L);prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);Sell(p,"wood",40);tx=Last(p);var currentReceipt=(string)Get(tx,"Id");
  var bankBytes=new byte[]{1,3,5,7};var priorityProof=BeginProof(p,bankBytes);var observation=Get(p,"bankObservation");
  Assert(((System.Collections.IDictionary)Get(observation,"Receipts")).Contains(currentReceipt)&&((System.Collections.IDictionary)Get(observation,"Receipts")).Count==4096,"one retained payload is selected before 100000 old thin receipts within the same bounded native proof");
  File.WriteAllBytes(((SaveIterator)priorityProof).strFilename,bankBytes);Call(p,"CompleteBank",priorityProof);Drain(p);
  Assert((long)Get(p,"escrowBytes")==0&&!((System.Collections.IDictionary)Get(p,"transactionsById")).Contains(currentReceipt)&&((System.Collections.IDictionary)Get(p,"transactionsById")).Count==95905,"the first proven native bank releases current payload capacity without waiting for old receipt history");

  foreach(string failure in new[]{"skip","file","world","generation","epoch","wrongiterator"}){
   p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);Sell(p,"wood",40);var bytes=new byte[]{1,2,3,4};BaseEntity.saveList.Add(new BaseEntity());var iterator=BeginProof(p,bytes,failure=="skip"?0:1);File.WriteAllBytes(((SaveIterator)iterator).strFilename,failure=="file"?new byte[]{4,3,2,1}:bytes);var world=SaveRestore.WipeId;
   if(failure=="world")SaveRestore.WipeId="different";if(failure=="generation")Set(p,"bankGeneration",(long)Get(p,"bankGeneration")+1);if(failure=="epoch")Set(Get(p,"ledger"),"Epoch",Guid.NewGuid().ToString("N"));Call(p,"CompleteBank",failure=="wrongiterator"?new SaveIterator():iterator);Drain(p);Assert(HasReceipt(p)&&((System.Collections.IDictionary)Get(p,"escrowSizes")).Count==1,failure+" cannot retire unproved completed property");SaveRestore.WipeId=world;
  }
  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);Sell(p,"wood",40);var payload=new byte[]{9,8,7};var save=BeginProof(p,payload);File.WriteAllBytes(((SaveIterator)save).strFilename,payload);Call(p,"CompleteBank",save);var evidence=File.ReadAllBytes(Journal());using(var file=new FileStream(Journal(),FileMode.Open,FileAccess.ReadWrite,FileShare.None))Drain(p);Assert(HasReceipt(p)&&(long)Get(p,"escrowBytes")>0&&!(bool)Get(p,"healthy")&&File.ReadAllBytes(Journal()).SequenceEqual(evidence),"real retirement append failure retains payload, indexes and original journal evidence");
  p=Setup();var idle=new SaveIterator{strFilename=Path.Combine(ConVar.Server.rootFolder,World.SaveFileName)};Call(p,"BeginBank",idle,new BinaryWriter(SaveRestore.SaveBuffer));Call(p,"CompleteBank",idle);Assert((long)Get(p,"bankBytesHashed")==0,"idle native save observation does no hash or disk IO");

  p=Setup();prices["flamethrower"]=3;item=Add("flamethrower",player.inventory.containerMain);root=item;onDeposit=()=>root.MoveToContainer(player.inventory.containerMain);Assert(Sell(p,"flamethrower",1)!=null&&Held(item)&&balance==3,"bank callback moving an unsettled paid source is isolated again on fault");onDeposit=null;Reconcile(p,"retry");Assert(item.Destroyed&&deposits==1,"same original resumes after callback movement without new credit");

  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);root=item;depositFails=true;onDeposit=()=>player.inventory.containerMain.capacity=0;Assert(Sell(p,"wood",40)!=null&&Held(item)&&balance==0,"rejected credit with newly full inventory holds whole original");player.inventory.containerMain.capacity=24;Reconcile(p,"paid");Assert(Held(item)&&balance==0,"paid confirmation cannot convert an already-proven whole-return obligation");Reconcile(p,"retry");Assert(item.parent==player.inventory.containerMain&&item.amount==100&&Phase(Last(p))=="Cancelled"&&deposits==1,"retry delivers exact declined-payment original with no second debit");

  foreach(string phase in new[]{"capture","detach","deposit"}){
   p=Setup();prices["flamethrower"]=3;item=Add("flamethrower",player.inventory.containerMain);root=item;Oxide.Plugins.RustPlugin.DeferNext=true;Oxide.Plugins.ShopRecycling next=null;
   Action reload=()=>{Item.BeforeSave=Item.AfterParent=null;onDeposit=null;next=Reload(p);};
   if(phase=="capture")Item.BeforeSave=x=>{if(x==root)reload();};
   if(phase=="detach")Item.AfterParent=x=>{if(x==root&&Held(x))reload();};
   if(phase=="deposit")onDeposit=reload;
   Assert(Sell(p,"flamethrower",1)!=null&&next!=null,phase+" callback invalidates the old native stack");
   var callbacks=Oxide.Plugins.RustPlugin.NextTasks.ToArray();Oxide.Plugins.RustPlugin.NextTasks.Clear();Oxide.Plugins.RustPlugin.DeferNext=false;foreach(var callback in callbacks)callback();
   if(phase=="deposit"){Assert(Held(item)&&deposits==1&&balance==3,"late native Deposit result stays uncertain and unavailable after hot reload");Reconcile(next,"paid");Assert(item.Destroyed&&deposits==1,"new instance can reconcile the one exact post-callback paid source");}
   else Assert(item.parent==player.inventory.containerMain&&item.amount==1&&deposits==0,phase+" cancellation returns/retains exact unpaid original without a bank call");
  }

  p=Setup();prices["flamethrower"]=3;item=Add("flamethrower",player.inventory.containerMain);root=item;var priorWorld=SaveRestore.SaveCreatedTime;Item.AfterParent=x=>{if(x==root&&Held(x))SaveRestore.SaveCreatedTime=priorWorld.AddSeconds(1);};var journalBefore=File.ReadAllBytes(Journal());Assert(Sell(p,"flamethrower",1)!=null&&Held(item)&&deposits==0&&!(bool)Get(p,"healthy"),"map change in native detach stops old payment and closes processing");var mapLog=File.ReadAllText(Journal());Assert(mapLog.Contains("Prepared")&&!mapLog.Contains("\"Phase\":\"Crediting\"")&&!mapLog.Contains("\"Phase\":\"Review\""),"map-change callback cannot append later old-world phase evidence");Item.AfterParent=null;SaveRestore.SaveCreatedTime=priorWorld;

  p=Setup();Set(p,"bankObserver",new HarmonyLib.Harmony("fixture"));HarmonyLib.Harmony.FailUnpatch=true;Call(p,"Unload");Assert(!(bool)Get(p,"ready")&&AppDomain.CurrentDomain.GetData("RustPve.ShopRecycling.Lease.v1")==null,"unpatch exception cannot skip unload readiness and lease invalidation");

  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);Sell(p,"wood",40);var type=p.GetType();var staticFlags=BindingFlags.Static|BindingFlags.NonPublic;var observerField=type.GetField("currentBankObserver",staticFlags);var iteratorField=type.GetField("currentBankIterator",staticFlags);observerField.SetValue(null,p);var oldIterator=new SaveIterator();object[] prefixArgs={oldIterator,null};type.GetMethod("BankMovePrefix",staticFlags).Invoke(null,prefixArgs);var oldState=(object[])prefixArgs[1];var old=p;p=Reload(p);observerField.SetValue(null,p);var newIterator=new SaveIterator();object[] newPrefix={newIterator,null};type.GetMethod("BankMovePrefix",staticFlags).Invoke(null,newPrefix);type.GetMethod("BankMovePostfix",staticFlags).Invoke(null,new object[]{oldIterator,false,oldState});var originalException=new IOException("original native exception");var exception=type.GetMethod("BankMoveFinalizer",staticFlags).Invoke(null,new object[]{oldIterator,originalException,oldState});Assert(ReferenceEquals(exception,originalException)&&ReferenceEquals(iteratorField.GetValue(null),newIterator)&&ReferenceEquals(observerField.GetValue(null),p),"old wrapper preserves the native exception and cannot clear/reuse the new observer iterator");Call(p,"Unload");Assert(observerField.GetValue(null)==null&&iteratorField.GetValue(null)==null,"unload clears all static host and native iterator references");

  foreach(string change in new[]{"reference","netid","prefab"}){
   p=Setup();prices["rifle.ak"]=6;item=Add("rifle.ak",player.inventory.containerMain);root=item;var captured=new BaseProjectile{primaryMagazine=new BaseProjectile.Magazine{contents=10,ammoType=new ItemDefinition{shortname="ammo.rifle"}}};item.Held=captured;var replacement=new BaseProjectile{primaryMagazine=new BaseProjectile.Magazine{contents=10,ammoType=captured.primaryMagazine.ammoType}};
   onBankSave=()=>{if(change=="reference")root.Held=replacement;else if(change=="netid")captured.net.ID=new NetworkableId{Value=captured.net.ID.Value+500};else captured.prefabID++;};
   Assert(Sell(p,"rifle.ak",1)!=null&&Held(item)&&!item.Destroyed&&captured.primaryMagazine.contents==10&&replacement.primaryMagazine.contents==10,change+" held replacement cannot authorize native ammo mutation or original removal");onBankSave=null;
   Assert(ItemManager.All.Count==1,"held identity is checked before preservation ammo allocation");
  }

  foreach(string callback in new[]{"held-save","active-clear"}){
   p=Setup();prices["rifle.ak"]=6;item=Add("rifle.ak",player.inventory.containerBelt);root=item;var captured=new BaseProjectile{primaryMagazine=new BaseProjectile.Magazine{contents=10,ammoType=new ItemDefinition{shortname="ammo.rifle"}}};item.Held=captured;var replacement=new BaseProjectile{primaryMagazine=new BaseProjectile.Magazine{contents=10,ammoType=captured.primaryMagazine.ammoType}};player.Active=item.uid;
   if(callback=="held-save")onBankSave=()=>BaseEntity.BeforeEntitySave=e=>{if(ReferenceEquals(e,captured)){BaseEntity.BeforeEntitySave=null;root.Held=replacement;}};
   else BasePlayer.AfterActive=owner=>{BasePlayer.AfterActive=null;root.Held=replacement;};
   Assert(Sell(p,"rifle.ak",1)!=null&&!item.Destroyed&&captured.primaryMagazine.contents==10&&replacement.primaryMagazine.contents==10&&replacement.Active,callback+" replacement after first identity check is neither deactivated nor consumed");
   Assert(deposits==(callback=="held-save"?1:0)&&ItemManager.All.Count==1,callback+" never allocates preservation or makes an unproved payment");
  }

  foreach(string food in new[]{"milk","apple","bearmeat","fish.cooked","corn"}){
   p=Setup();prices[food]=3;item=Add(food,player.inventory.containerMain);item.info.itemMods=new ItemMod[]{new ItemModFoodSpoiling()};
   Assert(Sell(p,food,1)==null&&deposits==1&&item.Destroyed,"native food refresh callback is supported for "+food);
  }
  p=Setup();prices["nightvisiongoggles"]=3;item=Add("nightvisiongoggles",player.inventory.containerMain);item.info.itemMods=new ItemMod[]{new ItemModActionContainerChange{actions=new ItemMod[]{new ItemModSwitchFlag{flag=Item.Flag.IsOn,state=false}}}};
  Assert(Sell(p,"nightvisiongoggles",1)==null&&deposits==1&&item.Destroyed,"reviewed NVG off-only container action is supported");
  foreach(bool on in new[]{true,false}){
   p=Setup();prices["nightvisiongoggles"]=3;item=Add("nightvisiongoggles",player.inventory.containerMain);item.info.itemMods=new ItemMod[]{new ItemModActionContainerChange{actions=on?new ItemMod[]{new ItemModSwitchFlag{flag=Item.Flag.IsOn,state=true}}:new ItemMod[]{new ItemMod()}}};
   Assert(Sell(p,"nightvisiongoggles",1)!=null&&deposits==0&&!item.Destroyed,"unreviewed container action is rejected");
  }
  p=Setup();prices["syringe.medical"]=1;item=Add("syringe.medical",player.inventory.containerMain);item.info.itemMods=new ItemMod[]{new ItemModEntity{playerOnlyEntity=true,entityPrefab=new GameObjectRef{resourcePath="assets/prefabs/tools/medical syringe/syringe_medical.entity.prefab"}}};
  Assert(Sell(p,"syringe.medical",1)==null&&deposits==1&&item.Destroyed,"medical consumable may lack its transient held tool");
  foreach(string door in new[]{"door.hinged.toptier","door.hinged.metal","door.double.hinged.toptier"}){
   p=Setup();prices[door]=3;item=Add(door,player.inventory.containerMain);item.info.itemMods=new ItemMod[]{new ItemModEntity{playerOnlyEntity=true,entityPrefab=new GameObjectRef{resourcePath="assets/prefabs/tools/planner/building_planner.entity.prefab"}}};
   Assert(Sell(p,door,1)==null&&deposits==1&&balance==3&&item.Destroyed,"native placement planner may be absent while recycling backpack "+door);
  }
  p=Setup();prices["door.hinged.toptier"]=3;item=Add("door.hinged.toptier",player.inventory.containerMain);item.info.itemMods=new ItemMod[]{new ItemModEntity{playerOnlyEntity=true,entityPrefab=new GameObjectRef{resourcePath="unknown/equipment.prefab"}}};
  Assert(Sell(p,"door.hinged.toptier",1)!=null&&deposits==0&&!item.Destroyed,"door shortname cannot bypass an unknown missing equipment entity");
  p=Setup();prices["rifle.ak"]=6;item=Add("rifle.ak",player.inventory.containerMain);item.info.itemMods=new ItemMod[]{new ItemModEntity{playerOnlyEntity=true}};Assert(Sell(p,"rifle.ak",1)!=null&&deposits==0&&item.parent==player.inventory.containerMain&&!HasReceipt(p),"uninitialized player-only native held module is rejected before payment or movement");item.Held=new BaseProjectile();Assert(Sell(p,"rifle.ak",1)==null&&deposits==1&&item.Destroyed,"the same ordinary weapon works after its normal native held initialization");
  p=Setup();prices["wood"]=.02;item=Add("wood",player.inventory.containerMain,100);root=item;var unexpected=new HeldEntity();onBankSave=()=>root.Held=unexpected;Assert(Sell(p,"wood",40)!=null&&Held(item)&&item.amount==100&&unexpected.Active,"captured None cannot authorize suddenly-added held native operations");
  p=Setup();prices["rifle.ak"]=6;item=Add("rifle.ak",player.inventory.containerMain);item.Held=new BaseProjectile();item.contents=new ItemContainer();var nestedFlame=Add("flamethrower",item.contents);var flameEntity=new FlameThrower{ammo=13};nestedFlame.Held=flameEntity;onDeposit=()=>Assert(!flameEntity.Active&&!flameEntity.Firing,"nested exact held entities are deactivated before payment");Assert(Sell(p,"rifle.ak",1)==null&&nestedFlame.parent==player.inventory.containerMain&&flameEntity.ammo==13&&!flameEntity.Active,"nested held property is returned intact after sale of its original parent");
  Console.WriteLine("ALL "+passed+" escrow/bank behavior checks passed.");
 }
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');harness.run_tests(parser.parse_args().dotnet,TESTS)
if __name__=='__main__':main()
