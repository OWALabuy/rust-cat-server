#!/usr/bin/env python3
"""Execute player feedback paths from C# source with isolated delivery stand-ins; never load plugins."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def member(path, marker):
    source = (ROOT / path).read_text()
    start = source.index(marker)
    end = source.index('{', start) + 1
    depth = 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end].replace('private ', 'public ', 1)


FIXTURE = r'''
using System;using System.Collections.Generic;using System.Linq;using System.Text;using System.Globalization;
class BasePlayer{public bool IsConnected=true;public List<string> Sent=new List<string>();public void ChatMessage(string s){Sent.Add(s);}public ulong userID=1;public string UserIDString=>userID.ToString();public Inventory inventory=new Inventory();}
class Inventory{public ItemContainer containerMain=new ItemContainer();}
class ItemContainer{public int capacity=6,AcceptLimit=99;public List<Item> itemList=new List<Item>();}
class ItemDefinition{public string shortname;public int stackable=1;}
class Item{public ItemDefinition info;public int amount;public ulong skin;public bool Removed;public void Remove(){Removed=true;}public bool MoveToContainer(ItemContainer c){if(c.itemList.Count>=c.AcceptLimit)return false;c.itemList.Add(this);return true;}}
static class ItemManager{public static bool Missing;public static ItemDefinition FindItemDefinition(string s)=>Missing?null:new ItemDefinition{shortname=s};public static Item CreateByName(string s,int n)=>new Item{info=FindItemDefinition(s),amount=n};}
class Plugin{public object Result=true;public object Call(string method,params object[] args){if(method=="Deposit")return Result;return new Item{info=new ItemDefinition{shortname="supply.signal"},amount=1,skin=1};}}
class Claim{public int Id,Amount=1;public ulong PlayerId=1;public string State="pending",Shortname="wood",HeliTier="";}
class EventGift{public ScheduleData Schedule=new ScheduleData();public class ScheduleData{public string EndUtc="";}}
class Store{public List<Claim> Claims=new List<Claim>();}
class DeliveryTest{
 public Store data=new Store();public bool ready=true;public int SaveFailures;public Plugin Economics=new Plugin(),HeliChallenge=new Plugin();public Dictionary<ulong,string> notices=new Dictionary<ulong,string>();
 const int ShanghaiOffsetHours=8;
 static DateTime EventTime(string value,DateTime fallback)=>string.IsNullOrEmpty(value)?fallback:DateTime.Parse(value,CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal|DateTimeStyles.AssumeUniversal);
 bool SaveData(){if(SaveFailures-->0){ready=false;return false;}return true;}
 string Msg(string key,BasePlayer p)=>key;
 void PrintError(string s){}void PrintWarning(string s){}
'''

TESTS = r'''
 static int passed;
 static void Check(bool ok,string label){if(!ok)throw new Exception(label);passed++;}
 public static void Main(){
  var p=new BasePlayer();var t=new DeliveryTest();var c=new Claim();t.data.Claims.Add(c);p.inventory.containerMain.capacity=0;t.Collect(p);
  Check(c.State=="pending"&&t.notices[1]=="InventoryFull","full bag preserves actionable failure");
  t=new DeliveryTest();t.Economics=null;c=new Claim{Shortname=""};t.data.Claims.Add(c);t.Collect(p);
  Check(c.State=="pending"&&t.notices[1]=="EconomicsMissing","missing economy is not overwritten by success");
  t=new DeliveryTest();t.Economics.Result=false;c=new Claim{Shortname=""};t.data.Claims.Add(c);t.Collect(p);
  Check(c.State=="pending"&&t.notices[1]=="DeliveryUnavailable","rejected payment reports pending delivery");
  t=new DeliveryTest();t.Economics.Result=null;c=new Claim{Shortname=""};t.data.Claims.Add(c);t.data.Claims.Add(new Claim());t.Collect(p);
  Check(c.State=="delivering"&&t.notices[1]=="NeedsReview","unknown payment outranks a later bag failure");
  p=new BasePlayer();p.inventory.containerMain.AcceptLimit=1;t=new DeliveryTest();c=new Claim{Amount=2};t.data.Claims.Add(c);t.data.Claims.Add(new Claim{Amount=10});t.Collect(p);
  Check(c.State=="delivering"&&p.inventory.containerMain.itemList.Count==1&&t.notices[1]=="NeedsReview","partial delivery stays under review after another failed reward");
  t=new DeliveryTest();p=new BasePlayer();t.notices[1]="InventoryFull";c=new Claim();t.data.Claims.Add(c);t.Collect(p);
  Check(c.State=="paid"&&!t.notices.ContainsKey(1),"retry succeeds without stale failure or duplicate success");
  t=new DeliveryTest();t.notices[1]="InventoryFull";t.Collect(p);Check(t.notices[1]=="NothingToCollect","empty collect removes stale failure");
  t=new DeliveryTest();t.data.Claims.Add(new Claim{State="delivering"});t.Collect(p);Check(t.notices[1]=="NeedsReview","review-only rewards are not called empty");
  t=new DeliveryTest();t.data.Claims.Add(new Claim{State="delivering"});c=new Claim();t.data.Claims.Add(c);t.Collect(p);Check(c.State=="paid"&&t.notices[1]=="NeedsReview","success keeps an earlier reward under review visible");
  var gift=new EventGift();Check(EventDeadline(gift,false)=="本档结束时关闭","open-ended event keeps wipe deadline");
  gift.Schedule.EndUtc="2026-10-12T20:30:00Z";Check(EventDeadline(gift,true)=="Ends: 10-13 04:30 UTC+8","deadline converts UTC across midnight with an explicit zone");
  gift.Schedule.EndUtc="9999-12-31T23:59:59Z";Check(EventDeadline(gift,false).Contains("北京时间"),"valid distant deadline does not overflow UI formatting");
  t=new DeliveryTest();t.HeliChallenge=null;c=new Claim{Shortname="supply.signal",HeliTier="easy"};t.data.Claims.Add(c);t.Collect(p);
  Check(c.State=="pending"&&t.notices[1]=="HeliMissing","missing signal provider remains pending");
  t=new DeliveryTest();ItemManager.Missing=true;c=new Claim();t.data.Claims.Add(c);t.Collect(p);ItemManager.Missing=false;
  Check(c.State=="pending"&&t.notices[1]=="DeliveryUnavailable","invalid item gives an actionable failure");
  t=new DeliveryTest();t.SaveFailures=1;c=new Claim();t.data.Claims.Add(c);var later=new Claim();t.data.Claims.Add(later);p=new BasePlayer();t.Collect(p);
  Check(!t.ready&&p.inventory.containerMain.itemList.Count==0&&later.State=="pending","save failure stops collection without issuing items");
  foreach(string reason in new[]{"组件失败: assets/prefab phase=Battle","receipt exception secret-detail"}){
   Check(!Train.PlayerEndMessage(reason).Contains(reason),"train hides internal failure");
   Check(!Convoy.PlayerEndMessage(reason).Contains(reason),"convoy hides internal failure");
   Check(!Dome.PlayerEndMessage(reason).Contains(reason),"dome hides internal failure");
   Check(!Tank.PlayerEndReason(reason).Contains(reason),"tank hides internal failure");
  }
  Check(Train.PlayerEndMessage("装甲列车20分钟搜刮结束").Contains("搜刮结束"),"normal train expiry keeps its consequence");
  Check(Convoy.PlayerEndMessage("搜刮20分钟结束").Contains("未取"),"normal convoy expiry keeps loot loss");
  Check(Tank.PlayerEndReason("主动放弃")=="主动放弃","voluntary abandonment remains distinct from a fault");
  FarmHelpTest.Run();PlantSummaryTest.Run();
  Console.WriteLine("PASS: actual C# delivery/end-feedback paths, "+passed+" cases; no runtime load.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    code = FIXTURE + '\n'.join(member('src/plugins/DailyRewards.cs', marker) for marker in (
        'private void Collect(', 'private void TryDeliver(', 'private void DeliveryNotice(', 'private static string EventDeadline(')) + TESTS
    for name, path, marker in (
        ('Train', 'src/plugins/ArmoredTrainEvent.cs', 'private static string PlayerEndMessage('),
        ('Convoy', 'src/plugins/ConvoyEvent.cs', 'private static string PlayerEndMessage('),
        ('Dome', 'src/plugins/DomeEvent.cs', 'private static string PlayerEndMessage('),
        ('Tank', 'src/plugins/TankChallenge.cs', 'private static string PlayerEndReason('),
    ):
        code += '\nclass ' + name + '{' + member(path, marker) + '}\n'
    code += r"""
class IPlayer{public bool IsServer;public object Object;}
class FakeLanguage{public string GetMessage(string key,object plugin,string id)=>key;}
class FakePermission{public HashSet<string> Allowed=new HashSet<string>();public bool UserHasPermission(string id,string perm)=>Allowed.Contains(perm);}
class FarmHelpTest{
 FakeLanguage lang=new FakeLanguage();FakePermission permission=new FakePermission();
 const string PERM_CLONE_ALL="cloneall",PERM_HARVEST_ALL="harvestall",PERM_PLANT_ALL="plantall",PERM_GENES="genes";
 void SendChatMsg(BasePlayer p,string msg,string prefix){p.Sent.Add(msg);}
""" + member('src/third-party/farm-tools/FarmTools.cs', 'private void ShowHelp(') + member('src/third-party/farm-tools/FarmTools.cs', 'private void FarmToolsCommand(') + r"""
 public static void Run(){
  var p=new BasePlayer();var h=new FarmHelpTest();var ip=new IPlayer{Object=p};h.FarmToolsCommand(ip,"farmtools",Array.Empty<string>());
  if(p.Sent.Count!=1||p.Sent[0].Contains("Bind")||p.Sent[0].Contains("HelpCloneAll"))throw new Exception("default help leaks binding or locked command");
  h.permission.Allowed.Add("cloneall");h.FarmToolsCommand(ip,"farmtools",new[]{"bind"});
  if(!p.Sent[1].Contains("HelpCloneAllBind")||p.Sent[1].Contains("HelpGenesBind"))throw new Exception("binding help ignores permission filter");
  ip.IsServer=true;h.FarmToolsCommand(ip,"farmtools",new[]{"bind"});if(p.Sent.Count!=2)throw new Exception("server receives player help");
  Console.WriteLine("PASS: actual FarmTools help routing and permission filtering, 3 cases.");
 }
}
class PlantSummaryTest{
 string Text(BasePlayer p,string key){switch(key){case "BatchDone":return "done";case "SummaryEmpty":return "empty";default:return key+" {0}";}}
""" + member('src/plugins/PlantLink.cs', 'private void Say(') + r"""
 public static void Run(){
  var h=new PlantSummaryTest();var p=new BasePlayer();h.Say(p,"LinkSummary",2,3,0,0,4,0,0,7,0,"done");
  if(p.Sent[0].Contains(" 0")||p.Sent[0].Contains("done")||!p.Sent[0].Contains("SummaryPlant 4"))throw new Exception("zero or duplicate success in summary");
  h.Say(p,"LinkSummary",2,0,0,0,2,1,5,0,3,"seeds exhausted");
  if(!p.Sent[1].Contains("SummaryDropped 3")||!p.Sent[1].Contains("SummaryRemaining 5")||!p.Sent[1].Contains("seeds exhausted"))throw new Exception("summary loses overflow, shortage or interruption");
  p.IsConnected=false;h.Say(p,"LinkSummary",2,0,0,0,0,0,0,0,0,"done");if(p.Sent.Count!=2)throw new Exception("summary sent while disconnected");
  Console.WriteLine("PASS: actual PlantLink summary, 3 cases.");
 }
}
"""
    with tempfile.TemporaryDirectory(prefix='player-copy-feedback-') as directory:
        work = Path(directory)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = work / 'Tests.csproj'
        project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings></PropertyGroup></Project>')
        (work / 'Program.cs').write_text(code)
        subprocess.run([args.dotnet, 'run', '--project', str(project), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
