#!/usr/bin/env python3
"""Exercise actual adapted vending source with isolated inventory and scheduler doubles."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
STUBS = r'''
using System; using System.Collections.Generic;
namespace Oxide.Plugins {
 [AttributeUsage(AttributeTargets.Class)] public class InfoAttribute:Attribute {public InfoAttribute(string a,string b,string c){}}
 [AttributeUsage(AttributeTargets.Class)] public class DescriptionAttribute:Attribute {public DescriptionAttribute(string s){}}
 public class Scheduler {public List<Action> OnceQueue=new(); public Action EveryAction;
  public void Once(float seconds,Action a){if(seconds!=2f)throw new Exception("delay");OnceQueue.Add(a);}
  public void Every(float seconds,Action a){if(seconds!=5f)throw new Exception("interval");EveryAction=a;}
  public void RunOnce(){var q=OnceQueue.ToArray();OnceQueue.Clear();foreach(var a in q)a();}}
 public class CovalencePlugin {public Scheduler timer=new();public List<Action> Ticks=new();public void NextTick(Action a)=>Ticks.Add(a);
  public void RunTicks(){var q=Ticks.ToArray();Ticks.Clear();foreach(var a in q)a();}}
}
public class BaseNetworkable {public static List<BaseNetworkable> serverEntities=new(); public bool IsDestroyed;}
public class VendingMachine:BaseNetworkable {}
public class NPCVendingMachine:VendingMachine {public ItemContainer inventory=new(); public OrderCollection sellOrders=new(); public int Refreshes,Updates;
 public void RefreshSellOrderStockLevel(){Refreshes++;} public void SendNetworkUpdate(){Updates++;}}
public class RentableShopVendingMachine:NPCVendingMachine {}
public class OrderCollection {public List<Order> sellOrders=new();}
public class Order {public int itemToSellID,itemToSellAmount=1; public bool itemToSellIsBP;public ulong sellSkinId;}
public class ItemDefinition {public int itemid;public string shortname;}
public class ItemContainer {public List<Item> itemList=new();public int Capacity=128;}
public class Item {public ItemDefinition info;public int amount,blueprintTarget;public ulong skin;public bool Removed;public int Dirty;
 public void MarkDirty(){Dirty++;} public bool MoveToContainer(ItemContainer c){if(c.itemList.Count>=c.Capacity)return false;c.itemList.Add(this);return true;}
 public void Remove(){Removed=true;}}
public static class ItemManager {public static Dictionary<int,ItemDefinition> Definitions=new();public static List<Item> Created=new();public static bool FailCreate;
 public static ItemDefinition FindItemDefinition(int id)=>Definitions.GetValueOrDefault(id);
 public static ItemDefinition FindItemDefinition(string name){foreach(var d in Definitions.Values)if(d.shortname==name)return d;return null;}
 public static Item Create(ItemDefinition d,int count,ulong skin){if(FailCreate)return null;var i=new Item{info=d,amount=count,skin=skin};Created.Add(i);return i;}}
'''
TESTS = r'''
using System;using System.Linq;using System.Reflection;using Oxide.Plugins;
class Tests {
 static int checks;static void Check(bool b,string s){if(!b)throw new Exception(s);checks++;}
 static void Call(InfiniteVendingStock p,string n,params object[] args)=>typeof(InfiniteVendingStock).GetMethod(n,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(p,args);
 static NPCVendingMachine Machine(int id=1){var m=new NPCVendingMachine();m.sellOrders.sellOrders.Add(new Order{itemToSellID=id});return m;}
 static Item Add(NPCVendingMachine m,int id,int amount,ulong skin=0,int bp=0){var i=new Item{info=ItemManager.FindItemDefinition(id),amount=amount,skin=skin,blueprintTarget=bp};m.inventory.itemList.Add(i);return i;}
 static void Main(){
 ItemManager.Definitions[1]=new ItemDefinition{itemid=1,shortname="scrap"};ItemManager.Definitions[2]=new ItemDefinition{itemid=2,shortname="wood"};ItemManager.Definitions[3]=new ItemDefinition{itemid=3,shortname="blueprintbase"};
 var p=new InfiniteVendingStock();var m=Machine();var first=Add(m,1,10);BaseNetworkable.serverEntities.Add(m);Call(p,"OnServerInitialized");
 Check(first.amount==10,"initialization waits for native orders");
 m.inventory.itemList.Clear();var native=Add(m,1,10);p.timer.RunOnce();Check(native.amount==1000000,"delayed pass fills rebuilt inventory");
 Check(m.Refreshes==1&&m.Updates==1,"stock display refreshed");p.timer.EveryAction();Check(m.Refreshes==1,"unchanged inventory sends no repeated update");
 m.inventory.itemList.Clear();p.timer.EveryAction();Check(m.inventory.itemList.Single().amount==1000000,"periodic pass recreates exhausted stock");
 var replacement=m.inventory.itemList.Single();p.timer.EveryAction();Check(m.inventory.itemList.Count==1&&ReferenceEquals(m.inventory.itemList[0],replacement),"repeat pass does not duplicate stock");
 m.inventory.itemList.Clear();Call(p,"OnVendingTransaction",m);Check(m.inventory.itemList.Count==0,"transaction hook does not mutate synchronous payment");p.RunTicks();Check(m.inventory.itemList.Count==1,"transaction next tick recreates sold-out entry");
 var spawned=Machine(2);Call(p,"OnEntitySpawned",spawned);Call(p,"OnEntitySpawned",spawned);Check(p.timer.OnceQueue.Count==1,"duplicate spawn tracking is bounded");p.timer.RunOnce();Check(spawned.inventory.itemList.Single().info.itemid==2,"new machines stocked");
 var rented=new RentableShopVendingMachine();rented.sellOrders.sellOrders.Add(new Order{itemToSellID=1});var rentItem=Add(rented,1,2);Call(p,"OnEntitySpawned",rented);Call(p,"OnVendingTransaction",rented);Call(p,"RestockItems",rented);p.RunTicks();Check(rentItem.amount==2,"rentable shop inventory untouched");
 Call(p,"OnVendingTransaction",new VendingMachine());Check(p.Ticks.Count==0,"player vending machine ignored");
 var bp=Machine(2);bp.sellOrders.sellOrders[0].itemToSellIsBP=true;Add(bp,3,5,0,1);Call(p,"RestockItems",bp);Check(bp.inventory.itemList.Count==2&&bp.inventory.itemList.Any(i=>i.blueprintTarget==2&&i.amount==1000000),"blueprint target identity preserved");
 var skin=Machine();skin.sellOrders.sellOrders[0].sellSkinId=99;Add(skin,1,2,88);Call(p,"RestockItems",skin);Check(skin.inventory.itemList.Any(i=>i.skin==99),"skin-specific order restored");
 var wildcard=Machine();Add(wildcard,1,2,88);Call(p,"RestockItems",wildcard);Check(wildcard.inventory.itemList.Count==1,"zero skin accepts existing skinned stock");
 var full=Machine();full.inventory.Capacity=0;Call(p,"RestockItems",full);Check(full.inventory.itemList.Count==0&&ItemManager.Created.Last().Removed,"failed insert destroys unplaced replacement");full.inventory.Capacity=128;Call(p,"RestockItems",full);Check(full.inventory.itemList.Count==1,"failed insert can retry safely");
 var fail=Machine();ItemManager.FailCreate=true;Call(p,"RestockItems",fail);Check(fail.inventory.itemList.Count==0,"failed creation leaves no phantom stock");ItemManager.FailCreate=false;
 var invalid=Machine(999);Call(p,"RestockItems",invalid);Check(invalid.inventory.itemList.Count==0,"unknown definition ignored");
 var empty=new NPCVendingMachine();Call(p,"RestockItems",empty);Check(empty.inventory.itemList.Count==0,"uninstalled orders do not generate unsold goods");empty.inventory=null;Call(p,"RestockItems",empty);
 m.IsDestroyed=true;Call(p,"RestockItems",m);p.timer.EveryAction();Check(m.Refreshes==3,"destroyed machine not changed");
 var killed=Machine();Call(p,"OnEntitySpawned",killed);Call(p,"OnEntityKill",killed);killed.IsDestroyed=true;p.timer.RunOnce();Check(killed.inventory.itemList.Count==0,"killed entity pending callback is safe");
 var late=Machine();Call(p,"OnEntitySpawned",late);Call(p,"OnVendingTransaction",late);Call(p,"Unload");p.timer.RunOnce();p.RunTicks();p.timer.EveryAction();Check(late.inventory.itemList.Count==0,"unload prevents delayed stock injection");
 Console.WriteLine($"PASS: {checks} vending behavior checks; no live server or transactions used.");
 }}
'''

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='vending-behavior-') as directory:
        work = Path(directory)
        (work / 'Source.cs').write_text((ROOT / 'src/third-party/infinite-vending-stock/InfiniteVendingStock.cs').read_text())
        (work / 'Stubs.cs').write_text(STUBS)
        (work / 'Tests.cs').write_text(TESTS)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Tests.csproj'), '--verbosity', 'quiet'], check=True)

if __name__ == '__main__':
    main()
