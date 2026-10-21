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
public static class SaveRestore { public static DateTime SaveCreatedTime=new DateTime(2026,9,26,0,0,0,DateTimeKind.Utc); }
public static class World { public static int Seed=1,Size=4000; }
public class NetId { public ulong Value; }
public class Net { public NetId ID=new NetId(); }
public class LootContainer { public Net net=new Net();public ItemContainer inventory=new ItemContainer();public bool IsDestroyed; }
public class HackableLockedCrate:LootContainer {}
public class ItemContainer { public int capacity=4; public List<Item> itemList=new List<Item>(); }
public class Item {
 static int next; public int uid=++next;public ItemContainer parent;public bool Removed;public string Kind;
 public static int Moves,FailMove; public static Func<Item,ItemContainer,bool> Guard;
 public bool MoveToContainer(ItemContainer dest,int slot,bool stack) {
  Moves++;if(Moves==FailMove || dest.itemList.Count>=dest.capacity || (Guard!=null&&!Guard(this,dest)))return false;
  parent=dest;dest.itemList.Add(this);return true;
 }
 public void Remove(){parent?.itemList.Remove(this);parent=null;Removed=true;}
}
namespace Oxide.Core.Plugins {
 [AttributeUsage(AttributeTargets.Field)]public class PluginReferenceAttribute:Attribute{}
 public class Plugin {
  public bool Ready=true,FailCreate;public List<Item> Created=new List<Item>();public List<string> Outputs=new List<string>();
  public object Call(string name,params object[] args){
   if(name=="IsReady"||name=="IsRewardReady")return Ready;
   if(FailCreate)return null;
   Outputs.Add((string)args[0]);var item=new Item{Kind=name};Created.Add(item);return item;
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
  static void Fresh(){Interface.Oxide.DataDirectory=System.IO.Path.Combine(FixtureRoot,Guid.NewGuid().ToString());Interface.Oxide.DataFileSystem=new Oxide.Core.Store();}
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
   hot.HeliChallenge.FailCreate=false;Check(hot.GrantCompletion("dependency","normal",dep),"factory recovery retry");
   var rejected=Boxes(2,60);Seed(hot,"rejected",rejected);Item.FailMove=Item.Moves+2;
   Check(!hot.GrantCompletion("rejected","normal",rejected)&&rejected.Sum(c=>c.inventory.itemList.Count)==0,"second move rejection rolls back first");
   Check(!hot.GrantCompletion("rejected","normal",rejected)&&hot.ledger.Events["rejected"].State=="failed","rejection tombstone no reroll");
   var commit=Boxes(2,70);Seed(hot,"commit",commit);hot.ledger.Events["commit"].State="committed";hot.Persist("commit");
   Check(!Start().GrantCompletion("commit","normal",commit)&&commit.Sum(c=>c.inventory.itemList.Count)==0,"crash intent cannot reissue");
   Fresh();p=Start();boxes=Boxes();Seed(p,"fault",boxes);
   Interface.Oxide.DataFileSystem.FailWrite=Interface.Oxide.DataFileSystem.Writes+1;
   Check(!p.GrantCompletion("fault","normal",boxes)&&!p.IsReady()&&boxes.Sum(c=>c.inventory.itemList.Count)==0,"commit write fault emits nothing");
   Fresh();p=Start();boxes=Boxes();Seed(p,"finalfault",boxes);
   Interface.Oxide.DataFileSystem.FailWrite=Interface.Oxide.DataFileSystem.Writes+2;
   Check(!p.GrantCompletion("finalfault","normal",boxes)&&boxes.Sum(c=>c.inventory.itemList.Count)==0,"final save fault removes locked emissions");
   Interface.Oxide.DataFileSystem.FailWrite=0;p=Start();Check(!p.GrantCompletion("finalfault","normal",boxes),"durable intent after final save failure blocks reissue");
   SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddDays(1);p=Start();Check(p.ledger.Events.Count==0,"new save isolates receipts");
   Check(JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(Path.Combine(Interface.Oxide.DataDirectory,DataFile+"-previous-map.json"))).Events["finalfault"].State=="committed","wipe archives replayed intent instead of stale pre-journal snapshot");
   Seed(p,"corrupt",Boxes());p.ledger.Events["corrupt"].State="unrecognized";p.Persist("corrupt");
   Check(!Start().IsReady(),"corrupt receipt locks service without resetting reward history");
   Fresh();p=Start();for(int i=0;i<100000;i++){var receipt=Plan("normal",new ulong[]{1000+(ulong)i*2,1001+(ulong)i*2},.99,.99);receipt.State="delivered";p.ledger.Events["history-"+i]=receipt;}p.RebuildRewardBindings();p.CheckpointRewards(true);int snapshots=Interface.Oxide.DataFileSystem.Snapshots;
   boxes=Boxes(2,1000000);Check(p.GrantCompletion("new-completion","normal",boxes),"new event completes beside 100000 historical receipts");Check(p.rewardJournal.Sequence==3&&p.rewardJournal.Bytes<4096&&Interface.Oxide.DataFileSystem.Snapshots==snapshots,"only current three transitions persist, no historical snapshot");Check(!p.GrantCompletion("new-id-old-box","normal",Boxes(2,1010)),"historical box index prevents a second event from binding old cargo");
   p=Start();Check(p.ledger.Events.Count==100001&&p.rewardBindings.Count==200002&&p.OilRigCards.Created.Count==0,"real cold recovery restores every binding without minting items");snapshots=Interface.Oxide.DataFileSystem.Snapshots;p.OnServerSave();p.OnServerSave();Check(Interface.Oxide.DataFileSystem.Snapshots==snapshots,"idle saves do not rewrite history");
   Fresh();p=Start();boxes=Boxes();Seed(p,"actual-failure",boxes);string journal=Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal");string snapshot=Path.Combine(Interface.Oxide.DataDirectory,DataFile+".json");var committedSnapshot=File.ReadAllBytes(snapshot);File.Delete(journal);Directory.CreateDirectory(journal);Check(!p.GrantCompletion("actual-failure","normal",boxes)&&!p.IsReady()&&boxes.Sum(c=>c.inventory.itemList.Count)==0,"actual append I/O failure emits nothing and closes service");p.Unload();Check(File.ReadAllBytes(snapshot).SequenceEqual(committedSnapshot),"failed append cannot overwrite committed checkpoint on unload");
   Fresh();p=Start();Seed(p,"missing-snapshot",Boxes());File.Delete(Path.Combine(Interface.Oxide.DataDirectory,DataFile+".json"));long bytes=new FileInfo(Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal")).Length;Check(!Start().IsReady()&&new FileInfo(Path.Combine(Interface.Oxide.DataDirectory,"MobileEventRewards/ledger.journal")).Length==bytes,"orphan journal fails closed without treating its payments as fresh history");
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
