#!/usr/bin/env python3
"""Run the actual completion reward plugin with deterministic item/storage doubles.

No running server, player inventory or deployment files are used.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
STUBS = r'''
using System;
using System.Collections.Generic;
using System.Text.Json;
public static class SaveRestore { public static DateTime SaveCreatedTime=new DateTime(2026,9,26,0,0,0,DateTimeKind.Utc); public static string WipeId="world-a"; }
public static class ConsoleSystem {public class Arg {public object Connection;public bool IsAdmin;public string Reply;public void ReplyWith(string value){Reply=value;}}}
public static class World { public static uint Seed=1,Size=4000; }
public class NetId { public ulong Value; public override string ToString()=>Value.ToString(System.Globalization.CultureInfo.InvariantCulture); }
public class Net { public NetId ID=new NetId(); }
public class LootContainer { public Net net=new Net();public ItemContainer inventory=new ItemContainer();public bool IsDestroyed; }
public class HackableLockedCrate:LootContainer {}
public class ItemContainer { public int capacity=4; public List<Item> itemList=new List<Item>(); }
public class ItemDefinition {}
public class Item {
 public int amount=1;public ulong skin;public ItemDefinition info=new ItemDefinition();
 static ulong next; public NetId uid=new NetId{Value=++next};public ItemContainer parent;public bool Removed;public string Kind;
 public static int Moves,FailMove,Removes; public static Func<Item,ItemContainer,bool> Guard; public static Action<Item,ItemContainer> AfterMove; public static Action<Item> OnRemove; public bool IsValid()=>!Removed; public object WorldEntity; public object GetWorldEntity()=>WorldEntity;
 public bool MoveToContainer(ItemContainer dest,int slot,bool stack) {
  Moves++;if(Moves==FailMove || dest.itemList.Count>=dest.capacity || (Guard!=null&&!Guard(this,dest)))return false;
  parent=dest;dest.itemList.Add(this);AfterMove?.Invoke(this,dest);return true;
 }
 public void Remove(){Removes++;parent?.itemList.Remove(this);parent=null;Removed=true;OnRemove?.Invoke(this);}
}
namespace Oxide.Core.Plugins {
 [AttributeUsage(AttributeTargets.Field)]public class PluginReferenceAttribute:Attribute{}
 public class Plugin {
  public Action<string> BeforeCall;public Action<string,Item> AfterCall; public bool Ready=true,FailCreate,SwallowCreateException;public List<Item> Created=new List<Item>();public List<string> Outputs=new List<string>();
  public object Call(string name,params object[] args){
   BeforeCall?.Invoke(name);if(name=="IsReady"||name=="IsRewardReady")return Ready;
   if(FailCreate)return null;
   Outputs.Add((string)args[0]);var item=new Item{Kind=name};Created.Add(item);try{AfterCall?.Invoke(name,item);}catch(Exception)when(SwallowCreateException){return null;}return item;
  }
 }
}
namespace Oxide.Core {
 public static class Interface { public static Host Oxide=new Host(); }
 public class Host { public string DataDirectory;public Store DataFileSystem=new Store(); }
 public class Store {
  public Dictionary<string,string> Data=new Dictionary<string,string>();public int Writes,FailWrite,Snapshots;
  static JsonSerializerOptions options=new JsonSerializerOptions{IncludeFields=true};
  public bool ExistsDatafile(string key)=>Data.ContainsKey(key);
  public T ReadObject<T>(string key)=>JsonSerializer.Deserialize<T>(Data[key],options);
  public void WriteObject<T>(string key,T obj){Writes++;if(Writes==FailWrite)throw new Exception("injected storage fault");Data[key]=JsonSerializer.Serialize(obj,options);}
 }
}
namespace Oxide.Plugins {
 [AttributeUsage(AttributeTargets.Method)]public class ConsoleCommandAttribute:Attribute{public ConsoleCommandAttribute(string name){}}
 [AttributeUsage(AttributeTargets.Class)]public class InfoAttribute:Attribute{public InfoAttribute(string a,string b,string c){}}
 [AttributeUsage(AttributeTargets.Class)]public class DescriptionAttribute:Attribute{public DescriptionAttribute(string a){}}
 public class RustPlugin {public List<string> Errors=new List<string>();protected void PrintError(string s)=>Errors.Add(s);}
}
'''
TESTS = r'''
namespace Oxide.Plugins {
 public partial class MobileEventRewards {
  static int checks;
  static void Check(bool condition,string message){checks++;if(!condition)throw new Exception(message);}
  static MobileEventRewards Start(){
   var p=new MobileEventRewards{OilRigCards=new Plugin(),HeliChallenge=new Plugin()};p.OnServerInitialized();
   Item.Guard=(item,dest)=>p.CanInsertReward(item,dest);Item.Moves=0;Item.FailMove=0;return p;
  }
  static LootContainer[] Boxes(int count=2,ulong first=1)=>Enumerable.Range(0,count).Select(n=>(LootContainer)new HackableLockedCrate{net=new Net{ID=new NetId{Value=first+(ulong)n}}}).ToArray();
  static void Seed(MobileEventRewards p,string id,LootContainer[] boxes,string tier="normal",double card=0,double smoke=0){
   p.ledger.Events[id]=Plan(tier,boxes.Select(c=>c.net.ID.Value),card,smoke);p.Persist(id);
  }
  static string FixtureRoot=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"mobile-reward-"+Guid.NewGuid());
  static void Fresh(){Interface.Oxide.DataDirectory=System.IO.Path.Combine(FixtureRoot,Guid.NewGuid().ToString());Interface.Oxide.DataFileSystem=new Oxide.Core.Store();Item.AfterMove=null;Item.OnRemove=null;Item.Removes=0;SaveRestore.WipeId="world-a";World.Seed=1;World.Size=4000;}

 static void GrowPolicyJournal(RecordJournal journal,string key,object record){var body=Newtonsoft.Json.Linq.JObject.FromObject(record);body["fixture_padding"]=new string('x',60000);while(journal.Bytes<4L*1024*1024)journal.Append(key,body);}
  public static void Main(){try{
   var names=new[]{"normal","elite","heavy","hell"};var outputs=new[]{"easy","medium","hard","elite"};
   var counts=new[]{2,3,4,6};var cards=new[]{.20,.25,.30,.35};var signals=new[]{.05,.08,.10,.12};
   for(int n=0;n<4;n++){
    var r=Rule(names[n]);Check(r.Output==outputs[n]&&r.MainBoxes==counts[n]&&r.Card==cards[n]&&r.Signal==signals[n],"tier mapping");
    var ids=Enumerable.Range(1,counts[n]).Select(i=>(ulong)i);
    Check(!Plan(names[n],ids,cards[n],signals[n]).Card&&!Plan(names[n],ids,cards[n],signals[n]).Signal,"threshold exclusive");
    Check(Plan(names[n],ids,0,0).Card&&Plan(names[n],ids,0,0).Signal,"independent simultaneous wins");
    Check(Plan(names[n],ids,0,.99).Card&&!Plan(names[n],ids,0,.99).Signal,"card-only win");
    Check(!Plan(names[n],ids,.99,0).Card&&Plan(names[n],ids,.99,0).Signal,"smoke-only win");
   }
   Check(Plan("normal",new ulong[]{1,1},0,0)==null&&Plan("normal",new ulong[]{0,1},0,0)==null,"unique live box identities");
   Check(Plan("normal",new ulong[]{1,2},double.NaN,0)==null&&Plan("normal",new ulong[]{1,2},1,0)==null,"invalid roll rejected");
   Fresh();var p=Start();var boxes=Boxes();Seed(p,"win",boxes);
   Check(p.GrantCompletion("win","normal",boxes),"both awarded");
   Check(boxes.Sum(c=>c.inventory.itemList.Count)==2,"one card and one smoke only");
   Check(p.OilRigCards.Outputs.Single()=="easy"&&p.HeliChallenge.Outputs.Single()=="easy","existing identity factory");
   Check(!p.CanInsertReward(new Item(),boxes[0].inventory),"no deposit scope leak");
   Check(p.GrantCompletion("win","normal",boxes)&&p.OilRigCards.Created.Count==1,"repeat cannot mint");
   Check(!p.GrantCompletion("takeover-new-id","normal",boxes)&&p.OilRigCards.Created.Count==1,"new event id cannot reuse already bound cargo");
   Check(!p.GrantCompletion("win","normal",Boxes(2,20)),"same id different boxes rejected");
   var hot=Start();Check(hot.GrantCompletion("win","normal",boxes)&&hot.OilRigCards.Created.Count==0,"hotload receipt no reissue");
   var miss=Boxes(2,30);Seed(hot,"miss",miss,card:.99,smoke:.99);
   Check(hot.GrantCompletion("miss","normal",miss)&&miss.All(c=>c.inventory.itemList.Count==0),"no guaranteed rare");
   var full=Boxes(2,40);full.ToList().ForEach(c=>c.inventory.capacity=0);Seed(hot,"full",full);
   Check(!hot.GrantCompletion("full","normal",full)&&hot.ledger.Events["full"].State=="planned","full preserves roll for retry");
   Check(hot.OilRigCards.Created.Last().Removed&&hot.HeliChallenge.Created.Last().Removed,"full destroys unattached items");
   full[1].inventory.capacity=2;Check(hot.GrantCompletion("full","normal",full)&&full[1].inventory.itemList.Count==2,"retry same roll fits another main box");
   var dep=Boxes(2,50);Seed(hot,"dependency",dep);hot.HeliChallenge.Ready=false;
   Check(!hot.GrantCompletion("dependency","normal",dep)&&hot.ledger.Events["dependency"].State=="planned","dependency outage not consumed");
   hot.HeliChallenge.Ready=true;hot.HeliChallenge.FailCreate=true;
   Check(!hot.GrantCompletion("dependency","normal",dep)&&hot.OilRigCards.Created.Last().Removed,"factory failure cleans first allocation");
   hot.HeliChallenge.FailCreate=false;Check(!hot.GrantCompletion("dependency","normal",dep)&&hot.ledger.Events["dependency"].State=="committed","ambiguous null factory cannot automatically allocate a second reward");
   var rejected=Boxes(2,60);Seed(hot,"rejected",rejected);Item.FailMove=Item.Moves+2;
   Check(!hot.GrantCompletion("rejected","normal",rejected)&&rejected.Sum(c=>c.inventory.itemList.Count)==0,"second move rejection rolls back first");
   Check(!hot.GrantCompletion("rejected","normal",rejected)&&hot.ledger.Events["rejected"].State=="failed","rejection tombstone no reroll");
   var commit=Boxes(2,70);Seed(hot,"commit",commit);hot.ledger.Events["commit"].State="committed";hot.Persist("commit");
   Check(!Start().GrantCompletion("commit","normal",commit)&&commit.Sum(c=>c.inventory.itemList.Count)==0,"crash intent cannot reissue");
   Fresh();p=Start();boxes=Boxes();Seed(p,"fault",boxes);
   Interface.Oxide.DataFileSystem.FailWrite=Interface.Oxide.DataFileSystem.Writes+1;
   Check(!p.GrantCompletion("fault","normal",boxes)&&!p.IsReady()&&boxes.Sum(c=>c.inventory.itemList.Count)==0,"commit write fault emits nothing");
   Fresh();p=Start();boxes=Boxes();Seed(p,"finalfault",boxes);
   Interface.Oxide.DataFileSystem.FailWrite=Interface.Oxide.DataFileSystem.Writes+3;
   Check(!p.GrantCompletion("finalfault","normal",boxes)&&boxes.Sum(c=>c.inventory.itemList.Count)==0,"final save fault removes locked emissions");
   Interface.Oxide.DataFileSystem.FailWrite=0;p=Start();Check(!p.GrantCompletion("finalfault","normal",boxes),"durable intent after final save failure blocks reissue");
   SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddDays(1);p=Start();Check(p.ledger.Events.Count==0,"new save isolates receipts");
   Check(JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(Path.Combine(Interface.Oxide.DataDirectory,DataFile+"-previous-map.json"))).Events["finalfault"].State=="committed","wipe archives replayed intent instead of stale pre-journal snapshot");
   Seed(p,"corrupt",Boxes());p.ledger.Events["corrupt"].State="unrecognized";p.Persist("corrupt");
   Check(!Start().IsReady(),"corrupt receipt locks service without resetting reward history");
   Fresh();p=Start();for(int i=0;i<100000;i++){var receipt=Plan("normal",new ulong[]{1000+(ulong)i*2,1001+(ulong)i*2},.99,.99);receipt.State="delivered";p.ledger.Events["history-"+i]=receipt;}p.RebuildRewardBindings();p.CheckpointRewards(true);int snapshots=Interface.Oxide.DataFileSystem.Snapshots;
   boxes=Boxes(2,1000000);Check(p.GrantCompletion("new-completion","normal",boxes),"new event completes beside 100000 historical receipts");Check(p.rewardJournal.Sequence==3+(p.ledger.Events["new-completion"].Card||p.ledger.Events["new-completion"].Signal?1:0)&&p.rewardJournal.Bytes<4096&&Interface.Oxide.DataFileSystem.Snapshots==snapshots,"only current transitions and optional allocation intent persist, no historical snapshot");Check(!p.GrantCompletion("new-id-old-box","normal",Boxes(2,1010)),"historical box index prevents a second event from binding old cargo");
   p=Start();Check(p.ledger.Events.Count==100001&&p.rewardBindings.Count==200002&&p.OilRigCards.Created.Count==0,"real cold recovery restores every binding without minting items");snapshots=Interface.Oxide.DataFileSystem.Snapshots;p.OnServerSave();p.OnServerSave();Check(Interface.Oxide.DataFileSystem.Snapshots==snapshots,"idle saves do not rewrite history");
   Fresh();p=Start();boxes=Boxes();Seed(p,"actual-failure",boxes);string journal=Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal");string snapshot=Path.Combine(Interface.Oxide.DataDirectory,DataFile+".json");var committedSnapshot=File.ReadAllBytes(snapshot);File.Delete(journal);Directory.CreateDirectory(journal);Check(!p.GrantCompletion("actual-failure","normal",boxes)&&!p.IsReady()&&boxes.Sum(c=>c.inventory.itemList.Count)==0,"actual append I/O failure emits nothing and closes service");p.Unload();Check(File.ReadAllBytes(snapshot).SequenceEqual(committedSnapshot),"failed append cannot overwrite committed checkpoint on unload");
   Fresh();p=Start();Seed(p,"missing-snapshot",Boxes());File.Delete(Path.Combine(Interface.Oxide.DataDirectory,DataFile+".json"));long bytes=new FileInfo(Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal")).Length;Check(!Start().IsReady()&&new FileInfo(Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal")).Length==bytes,"orphan journal fails closed without treating its payments as fresh history");

   Fresh();p=Start();boxes=Boxes();Seed(p,"factory-reentry",boxes);bool nested=true;
   p.OilRigCards.AfterCall=(name,item)=>nested=p.GrantCompletion("factory-reentry","normal",boxes);
   Check(p.GrantCompletion("factory-reentry","normal",boxes)&&!nested&&p.OilRigCards.Created.Count==1&&p.HeliChallenge.Created.Count==1,"factory reentry cannot allocate or commit twice");
   Fresh();p=Start();boxes=Boxes();Seed(p,"readiness-reentry",boxes);nested=true;
   p.OilRigCards.BeforeCall=name=>{if(name=="IsReady")nested=p.GrantCompletion("readiness-reentry","normal",boxes);};
   Check(p.GrantCompletion("readiness-reentry","normal",boxes)&&!nested&&p.OilRigCards.Created.Count==1,"busy gate precedes external readiness callback");
   Fresh();p=Start();boxes=Boxes();Seed(p,"unload-factory",boxes);long before=p.rewardJournal.Sequence;
   p.OilRigCards.AfterCall=(name,item)=>p.Unload();
   Check(!p.GrantCompletion("unload-factory","normal",boxes)&&p.HeliChallenge.Created.Count==0&&p.OilRigCards.Created.Single().Removed,"same-world factory unload stops and rolls back exact allocation");
   Check(p.rewardJournal.Sequence==before+1&&Start().ledger.Events["unload-factory"].State=="committed","old factory call cannot append committed intent after unload");
   for(int field=0;field<4;field++){
    Fresh();p=Start();boxes=Boxes();Seed(p,"factory-world",boxes);before=p.rewardJournal.Sequence;var birth=SaveRestore.SaveCreatedTime;
    p.OilRigCards.AfterCall=(name,item)=>{if(field==0)SaveRestore.WipeId="world-b";if(field==1)SaveRestore.SaveCreatedTime=birth.AddTicks(1);if(field==2)World.Seed++;if(field==3)World.Size++;};
    Check(!p.GrantCompletion("factory-world","normal",boxes)&&p.HeliChallenge.Created.Count==0&&Item.Removes==0,"factory world change stops without cross-world cleanup "+field);
    Check(p.rewardJournal.Sequence==before+1&&p.ledger.Events["factory-world"].State=="committed"&&!p.IsReady(),"world change cannot commit or advertise ready "+field);
    long journalBytes=new FileInfo(Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal")).Length;p.OnServerSave();p.Unload();
    Check(new FileInfo(Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal")).Length==journalBytes,"old world server-save/unload preserves journal "+field);
    SaveRestore.SaveCreatedTime=birth;
   }
   Fresh();p=Start();boxes=Boxes();Seed(p,"move-world",boxes);before=p.rewardJournal.Sequence;
   Item.AfterMove=(item,target)=>SaveRestore.WipeId="world-b";
   Check(!p.GrantCompletion("move-world","normal",boxes)&&Item.Moves==1&&Item.Removes==0,"move world callback stops second move and old cleanup");
   Check(p.rewardJournal.Sequence==before+2&&p.ledger.Events["move-world"].State=="committed","move world callback preserves durable intent without final write");
   Fresh();p=Start();boxes=Boxes();Seed(p,"crate-replaced",boxes);
   p.OilRigCards.AfterCall=(name,item)=>boxes[0].inventory=new ItemContainer();
   Check(!p.GrantCompletion("crate-replaced","normal",boxes)&&p.HeliChallenge.Created.Count==0&&Item.Moves==0&&p.OilRigCards.Created.Single().Removed,"factory cannot switch to replacement crate inventory");
   Fresh();p=Start();boxes=Boxes();Seed(p,"crate-id-reused",boxes);
   p.OilRigCards.AfterCall=(name,item)=>boxes[0].net.ID.Value=99;
   Check(!p.GrantCompletion("crate-id-reused","normal",boxes)&&Item.Moves==0&&p.OilRigCards.Created.Single().Removed,"same crate reference with changed network identity rejected");
   Fresh();p=Start();boxes=Boxes();Seed(p,"dependency-replaced",boxes);var oldSignals=p.HeliChallenge;
   p.OilRigCards.AfterCall=(name,item)=>p.HeliChallenge=new Plugin();
   Check(!p.GrantCompletion("dependency-replaced","normal",boxes)&&oldSignals.Created.Count==0&&p.HeliChallenge.Created.Count==0,"factory dependency replacement stops old grant");
   Fresh();p=Start();boxes=Boxes();Seed(p,"foreign-allocation",boxes);var foreign=new ItemContainer();
   p.OilRigCards.AfterCall=(name,item)=>{item.parent=foreign;foreign.itemList.Add(item);};
   Check(!p.GrantCompletion("foreign-allocation","normal",boxes)&&Item.Moves==0&&!p.OilRigCards.Created.Single().Removed&&foreign.itemList.Count==1,"factory callback transferred allocation is neither moved nor deleted");
   Fresh();p=Start();boxes=Boxes();Seed(p,"second-transferred",boxes);foreign=new ItemContainer();
   Item.AfterMove=(item,target)=>{var second=p.HeliChallenge.Created.Single();second.parent=foreign;foreign.itemList.Add(second);};
   Check(!p.GrantCompletion("second-transferred","normal",boxes)&&Item.Moves==1&&p.OilRigCards.Created.Single().Removed&&!p.HeliChallenge.Created.Single().Removed,"move callback cannot transfer the next allocation then make old call reclaim it");
   Check(p.ledger.Events["second-transferred"].State=="committed"&&!p.GrantCompletion("second-transferred","normal",boxes),"transferred allocation preserves no-redelivery intent");
   Fresh();p=Start();boxes=Boxes();Seed(p,"same-instance-reinit",boxes);var firstLedger=p.ledger;
   p.OilRigCards.AfterCall=(name,item)=>p.OnServerInitialized();
   Check(!p.GrantCompletion("same-instance-reinit","normal",boxes)&&!ReferenceEquals(firstLedger,p.ledger)&&p.ledger.Events["same-instance-reinit"].State=="committed"&&p.OilRigCards.Created.Single().Removed,"same-world same-instance reinit cannot commit into new ledger");
   Fresh();p=Start();boxes=Boxes();Seed(p,"cleanup-world",boxes);boxes.ToList().ForEach(c=>c.inventory.capacity=0);
   Item.OnRemove=item=>SaveRestore.WipeId="world-b";
   Check(!p.GrantCompletion("cleanup-world","normal",boxes)&&Item.Removes==1&&!p.HeliChallenge.Created.Single().Removed,"world change during cleanup stops later original item removes");

   Fresh();p=Start();boxes=Boxes();Seed(p,"factory-world-item",boxes);
   p.OilRigCards.AfterCall=(name,item)=>item.WorldEntity=new object();
   Check(!p.GrantCompletion("factory-world-item","normal",boxes)&&Item.Moves==0&&Item.Removes==0&&p.HeliChallenge.Created.Count==0,"factory callback dropped item is neither moved nor removed");
   Fresh();p=Start();boxes=Boxes();Seed(p,"second-world-item",boxes);
   Item.AfterMove=(item,target)=>p.HeliChallenge.Created.Single().WorldEntity=new object();
   Check(!p.GrantCompletion("second-world-item","normal",boxes)&&Item.Moves==1&&p.OilRigCards.Created.Single().Removed&&!p.HeliChallenge.Created.Single().Removed,"move callback dropped next allocation remains public and tombstoned");
   Fresh();p=Start();boxes=Boxes();Seed(p,"factory-removed",boxes);
   p.OilRigCards.AfterCall=(name,item)=>item.Remove();
   Check(!p.GrantCompletion("factory-removed","normal",boxes)&&Item.Moves==0&&Item.Removes==1,"already removed factory item is not removed twice");

   Fresh();p=Start();boxes=Boxes();Seed(p,"foreign-cold",boxes);foreign=new ItemContainer();
   p.OilRigCards.AfterCall=(name,item)=>{item.parent=foreign;foreign.itemList.Add(item);};
   Check(!p.GrantCompletion("foreign-cold","normal",boxes)&&!p.GrantCompletion("foreign-cold","normal",boxes)&&p.OilRigCards.Created.Count==1,"factory transfer cannot be retried in same instance");
   p=Start();Check(!p.GrantCompletion("foreign-cold","normal",boxes)&&p.OilRigCards.Created.Count==0&&foreign.itemList.Count==1,"real cold replay blocks a second allocation after factory transfer");
   Fresh();p=Start();boxes=Boxes();Seed(p,"foreign-unload",boxes);foreign=new ItemContainer();
   p.OilRigCards.AfterCall=(name,item)=>{item.parent=foreign;foreign.itemList.Add(item);p.Unload();};
   Check(!p.GrantCompletion("foreign-unload","normal",boxes)&&foreign.itemList.Count==1,"factory transfer and unload preserve foreign allocation");
   p=Start();Check(!p.GrantCompletion("foreign-unload","normal",boxes)&&p.OilRigCards.Created.Count==0,"factory unload has durable pre-allocation intent on cold replay");
   Fresh();p=Start();boxes=Boxes();Seed(p,"array-replaced",boxes);var frozenBox=boxes[0];var otherBox=Boxes(2,900)[0];
   p.OilRigCards.AfterCall=(name,item)=>boxes[0]=otherBox;
   Check(p.GrantCompletion("array-replaced","normal",boxes)&&otherBox.inventory.itemList.Count==0&&frozenBox.inventory.itemList.Count==2,"caller array mutation cannot redirect grant outside frozen crates");

   Fresh();p=Start();boxes=Boxes();Seed(p,"changed-amount",boxes);
   p.HeliChallenge.AfterCall=(name,item)=>p.OilRigCards.Created.Single().amount=2;
   Check(!p.GrantCompletion("changed-amount","normal",boxes)&&Item.Moves==0&&!p.OilRigCards.Created.Single().Removed,"changed factory allocation quantity is not delivered or consumed by old rollback");
   p=Start();Check(!p.GrantCompletion("changed-amount","normal",boxes)&&p.OilRigCards.Created.Count==0,"quantity callback uncertainty remains no-redelivery on real replay");
   Fresh();p=Start();boxes=Boxes();Seed(p,"exact-uids",boxes);
   Check(p.GrantCompletion("exact-uids","normal",boxes)&&p.ledger.Events["exact-uids"].Items.SequenceEqual(new[]{p.OilRigCards.Created.Single().uid.ToString(),p.HeliChallenge.Created.Single().uid.ToString()}),"durable receipt carries exact distinct native UID strings");
   var writtenUids=p.ledger.Events["exact-uids"].Items.ToArray();p=Start();Check(p.ledger.Events["exact-uids"].Items.SequenceEqual(writtenUids)&&writtenUids.Distinct().Count()==2,"cold real journal replay preserves each UID exactly");

   var ordinary=new ConsoleSystem.Arg{Connection=new object()};p.RewardStatus(ordinary);Check(ordinary.Reply==null,"ordinary player cannot read admin diagnostic");
   var admin=new ConsoleSystem.Arg{Connection=new object(),IsAdmin=true};p.RewardStatus(admin);Check(admin.Reply.Contains("worldCurrent=True")&&admin.Reply.Contains("receipts=1"),"admin status reports health without receipt or player identities");

   Fresh();p=Start();boxes=Boxes();Seed(p,"factory-consumed",boxes);
   p.OilRigCards.AfterCall=(name,item)=>item.Remove();
   Check(!p.GrantCompletion("factory-consumed","normal",boxes)&&!p.GrantCompletion("factory-consumed","normal",boxes)&&p.OilRigCards.Created.Count==1,"factory-consumed original cannot reopen planned retry");
   p=Start();Check(!p.GrantCompletion("factory-consumed","normal",boxes)&&p.OilRigCards.Created.Count==0,"factory consumption no-redelivery survives cold replay");
   Fresh();p=Start();boxes=Boxes();Seed(p,"factory-zero-uid",boxes);
   p.OilRigCards.AfterCall=(name,item)=>item.uid.Value=0;
   Check(!p.GrantCompletion("factory-zero-uid","normal",boxes)&&p.ledger.Events["factory-zero-uid"].State=="committed"&&!p.GrantCompletion("factory-zero-uid","normal",boxes),"returned zero UID is uncertain allocation and cannot retry");
   Fresh();p=Start();boxes=Boxes();Seed(p,"cleanup-consumed-next",boxes);boxes.ToList().ForEach(c=>c.inventory.capacity=0);
   Item.OnRemove=item=>{Item.OnRemove=null;p.HeliChallenge.Created.Single().Remove();};
   Check(!p.GrantCompletion("cleanup-consumed-next","normal",boxes)&&p.ledger.Events["cleanup-consumed-next"].State=="committed","cleanup callback consumption of another item is not a verified rollback");

   Fresh();p=Start();boxes=Boxes();Seed(p,"insert-generation",boxes);bool oldBypass=true;
   Item.Guard=(item,target)=>{p.OnServerInitialized();oldBypass=p.CanInsertReward(item,target);return oldBypass;};
   Check(!p.GrantCompletion("insert-generation","normal",boxes)&&!oldBypass&&boxes.All(c=>c.inventory.itemList.Count==0),"same-instance reinit inside native Move cannot retain old deposit bypass");

   Fresh();p=Start();boxes=Boxes();Seed(p,"factory-exception",boxes);
   p.OilRigCards.BeforeCall=name=>{if(name=="CreateCard")throw new Exception("factory interrupted");};
   Check(!p.GrantCompletion("factory-exception","normal",boxes)&&p.ledger.Events["factory-exception"].State=="committed"&&!p.GrantCompletion("factory-exception","normal",boxes),"throwing factory preserves durable intent before unknown allocation result");
   Fresh();p=Start();boxes=Boxes();Seed(p,"factory-null",boxes);p.OilRigCards.FailCreate=true;
   Check(!p.GrantCompletion("factory-null","normal",boxes),"null factory closes grant");p=Start();Check(!p.GrantCompletion("factory-null","normal",boxes)&&p.OilRigCards.Created.Count==0,"null could hide a swallowed exception and cannot authorize cold reissue");

   Fresh();p=Start();boxes=Boxes();Seed(p,"rollback-io",boxes);boxes.ToList().ForEach(c=>c.inventory.capacity=0);FileStream heldJournal=null;
   Item.OnRemove=item=>{if(heldJournal==null)heldJournal=new FileStream(Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);};
   try{Check(!p.GrantCompletion("rollback-io","normal",boxes)&&!p.IsReady()&&p.OilRigCards.Created.Single().Removed&&p.HeliChallenge.Created.Single().Removed,"real rollback-append file lock closes service after exact allocation cleanup");}finally{heldJournal?.Dispose();Item.OnRemove=null;}
   p=Start();Check(p.ledger.Events["rollback-io"].State=="committed"&&!p.GrantCompletion("rollback-io","normal",boxes),"failed durable rollback cannot reopen grant after real cold replay");
   Fresh();p=Start();boxes=Boxes();Seed(p,"delivered-io",boxes);heldJournal=null;
   Item.AfterMove=(item,target)=>{if(Item.Moves==2)heldJournal=new FileStream(Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);};
   try{Check(!p.GrantCompletion("delivered-io","normal",boxes)&&!p.IsReady()&&Item.Moves==2&&boxes.All(c=>c.inventory.itemList.Count==0),"real final-append file lock rolls back exact inserted allocations without reissuing");}finally{heldJournal?.Dispose();Item.AfterMove=null;}
   p=Start();Check(p.ledger.Events["delivered-io"].State=="committed"&&!p.GrantCompletion("delivered-io","normal",boxes),"real final-append failure preserves no-redelivery intent on cold replay");

   Fresh();p=Start();boxes=Boxes();Seed(p,"swallowed-factory",boxes);foreign=new ItemContainer();p.OilRigCards.SwallowCreateException=true;
   p.OilRigCards.AfterCall=(name,item)=>{item.parent=foreign;foreign.itemList.Add(item);throw new Exception("framework catches this after transfer");};
   Check(!p.GrantCompletion("swallowed-factory","normal",boxes)&&foreign.itemList.Count==1&&!p.GrantCompletion("swallowed-factory","normal",boxes)&&p.OilRigCards.Created.Count==1,"framework-swallowed exception after allocation and transfer cannot reopen hot retry");
   p=Start();Check(!p.GrantCompletion("swallowed-factory","normal",boxes)&&p.OilRigCards.Created.Count==0&&foreign.itemList.Count==1,"real cold replay blocks second reward when framework hid first allocation behind null");
   {
 Fresh();var policy=Start();var policyBoxes=Boxes();Seed(policy,"policy-current",policyBoxes);var one=policy.ledger.Events["policy-current"];string snapshotPath=Path.Combine(Interface.Oxide.DataDirectory,DataFile+".json"),policyJournalPath=Path.ChangeExtension(snapshotPath,".journal");var original=File.ReadAllBytes(snapshotPath);long small=policy.rewardJournal.Bytes;for(int n=0;n<2000;n++)policy.OnServerSave();Check(policy.rewardJournal.Bytes==small&&File.ReadAllBytes(snapshotPath).SequenceEqual(original),"2000 production mobile reward saves retain small durable receipts without full history");GrowPolicyJournal(policy.rewardJournal,"policy-current",one);policy.OnServerSave();Check(policy.rewardJournal.Bytes==0&&!policy.storageFailed&&Start().ledger.Events.ContainsKey("policy-current"),"mobile reward threshold checkpoint and cold replay preserve receipt");GrowPolicyJournal(policy.rewardJournal,"policy-current",one);var policyFull=File.ReadAllBytes(policyJournalPath);original=File.ReadAllBytes(snapshotPath);Directory.CreateDirectory(snapshotPath+".tmp");policy.OnServerSave();Check(policy.storageFailed&&File.ReadAllBytes(policyJournalPath).SequenceEqual(policyFull)&&File.ReadAllBytes(snapshotPath).SequenceEqual(original),"actual mobile reward threshold snapshot fault preserves both files");Directory.Delete(snapshotPath+".tmp");Check(Start().ledger.Events.ContainsKey("policy-current"),"mobile receipt survives real threshold failure and repair");
 }
 Console.WriteLine("PASS: "+checks+" actual-source mobile reward behavior checks; not game acceptance.");
  }finally{if(Directory.Exists(FixtureRoot))Directory.Delete(FixtureRoot,true);}}
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='mobile-rewards-test-') as directory:
        work = Path(directory)
        source = (ROOT / 'src/plugins/MobileEventRewards.cs').read_text().replace(
            'public class MobileEventRewards :', 'public partial class MobileEventRewards :')
        source=source.replace('byte[] bytes = Encoding.UTF8.GetBytes(', 'Interface.Oxide.DataFileSystem.Snapshots++;byte[] bytes = Encoding.UTF8.GetBytes(')
        source=source.replace('rewardJournal.Append(eventId, receipt);','Interface.Oxide.DataFileSystem.Writes++;if(Interface.Oxide.DataFileSystem.Writes==Interface.Oxide.DataFileSystem.FailWrite)throw new IOException(\"injected append fault\");rewardJournal.Append(eventId, receipt);')
        (work / 'Plugin.cs').write_text(source + TESTS)
        (work / 'Doubles.cs').write_text(STUBS)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>' + escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll')) + '</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
