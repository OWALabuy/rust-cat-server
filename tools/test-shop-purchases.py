#!/usr/bin/env python3
"""Exercise production ordinary purchases and legacy signal sales in isolated inventories.

No server connection, player accounts, dropped entities or real balances are used.
Active runtime rows provide prices/quantities; native factories are verified separately
by recycling.catalogcheck on the game server.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def member(source, signature):
    start = source.index(signature)
    end = source.index('{', start) + 1
    depth = 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end].replace('private ', 'public ', 1)


FIXTURE = r'''
using System;using System.Collections.Generic;using System.Linq;using Newtonsoft.Json.Linq;
static class Extensions{public static bool IsNullOrEmpty(this string s)=>string.IsNullOrEmpty(s);public static bool IsNullOrEmpty<T>(this List<T> s)=>s==null||s.Count==0;}
static class Mathf{public static float Min(float a,float b)=>Math.Min(a,b);}
static class Interface{public static int Units,Calls;public static void Call(string hook,params object[] args){Calls++;Units+=(int)args[2];}}
static class Debug{public static void LogWarning(string s){}public static void LogError(string s){}}
class ItemDefinition{public string shortname;public int itemid,stackable=1;public bool isUsable;public Cond condition=new Cond();public class Cond{public bool enabled;public float max=100;}public class Display{public string english="item";}public Display displayName=new Display();public enum Flag{NotStraightToBelt}public bool HasFlag(Flag f)=>false;}
struct ItemId{public ulong Value;public ItemId(ulong id){Value=id;}}
static class Network{public static class Net{public static Server sv=new Server();public class Server{ulong uid;public ulong TakeUID()=>++uid;}}}
class ItemSkin{public ItemDefinition Redirect;}
static class ItemSkinDirectory{public struct Skin{public int id;public object invItem;}public static Skin FindByInventoryDefinitionId(int id)=>new Skin();}
class ItemContainer{public int capacity=100;public BasePlayer playerOwner;public bool Reject;public int AcceptLimit=int.MaxValue;public List<Item> itemList=new List<Item>();public Item FindItemByItemID(int id)=>itemList.FirstOrDefault(x=>x.info.itemid==id);}
class Item{public ItemDefinition info;public int amount;public bool isServer,Removed;public ulong skin;public string name;public ItemId uid;public ItemContainer parent;public ProtoBuf.Item.InstanceData instanceData;public float condition,maxCondition;public bool hasCondition=>info.condition.enabled;public bool isBroken=>hasCondition&&condition<=0;public static List<Item> All=new List<Item>();public static int Drops;public Item(){All.Add(this);}public object GetHeldEntity()=>null;public void OnItemCreated(){}public void MarkDirty(){}public void CollectedForCrafting(BasePlayer p){}public void RemoveFromContainer(){parent?.itemList.Remove(this);parent=null;}public void Remove(){RemoveFromContainer();Removed=true;}public bool MoveToContainer(ItemContainer c,int position=-1){if(c==null||c.Reject||c.itemList.Count>=Math.Min(c.capacity,c.AcceptLimit))return false;RemoveFromContainer();parent=c;c.itemList.Add(this);return true;}public bool DropAndTossUpwards(object pos){Drops++;return true;}}
class ItemManager{public static List<ItemDefinition> itemList=new List<ItemDefinition>();public static Dictionary<string,ItemDefinition> defs=new Dictionary<string,ItemDefinition>();public static ItemDefinition FindItemDefinition(string s)=>defs.TryGetValue(s,out var d)?d:null;public static ItemDefinition FindItemDefinition(int id)=>defs.Values.FirstOrDefault(x=>x.itemid==id);public static object FindBlueprint(ItemDefinition d)=>new object();public static Item CreateByItemID(int id,int n=1,ulong skin=0)=>new Item{info=FindItemDefinition(id),amount=n,skin=skin};}
class Inventory{public ItemContainer containerMain=new ItemContainer(),containerBelt=new ItemContainer();}
class BasePlayer{public ulong userID=1;public string UserIDString="isolated-test";public Inventory inventory=new Inventory();}
class Plugin{public Func<string,object[],object> Api;public object Call(string n,params object[] a)=>Api(n,a);}
class ShopItem{public string Shortname,DisplayName,ItemProvider="";public ulong SkinId;public float Condition;public bool MakeBlueprint,CraftAsDisplayName,AllowSellOfUsedItems=true;public List<char> GeneTypes=new List<char>();public bool SwapLimitToQuantityBuyLimit=true;public int BuyLimit,BuyCooldown,BuyLimitResetCoolDown;public double BuyPrice,SellPrice;public double GetBuyPrice(string id)=>BuyPrice;public double GetSellPrice(string id)=>SellPrice;}
class ShopCategory{}
class ShopConfig{public Dictionary<string,ShopItem> ShopItems=new Dictionary<string,ShopItem>();}
class Limits{public Dictionary<string,int> BLimit=new Dictionary<string,int>();public bool CheckBuyLimit(string key,int amount){if(!BLimit.ContainsKey(key))BLimit[key]=0;return BLimit[key]>=amount;}public void IncrementBuy(string key,int amount,bool quantity){BLimit[key]+=quantity?amount:1;}}
class Planner{}
class Gene{public void Set(int type,bool x){}}
class GrowableGenes{public Gene[] Genes=Enumerable.Range(0,6).Select(x=>new Gene()).ToArray();}
namespace ProtoBuf{public class Item{public class InstanceData{public bool ShouldPool;public int blueprintAmount,blueprintTarget;}}}
namespace Facepunch{static class Pool{public static T Get<T>()where T:new()=>new T();public static void FreeUnmanaged<T>(ref List<T> x){x=null;}}}
class Shop{
 public Dictionary<ulong,Dictionary<string,double>> _buyLimitResetCoolDownData=new Dictionary<ulong,Dictionary<string,double>>(),_buyCooldownData=new Dictionary<ulong,Dictionary<string,double>>();public Dictionary<string,ulong> _boughtData=new Dictionary<string,ulong>();public int CurrentTime()=>1000;public ShopConfig _config=new ShopConfig();public Limits limits=new Limits();public GrowableGenes Genes=new GrowableGenes();public Plugin HeliChallenge,TankChallenge;public double Refund,Balance=100;public int RefundCalls;public void PrintError(string s){}public string Lang(string key,string player,params object[] a)=>key;public void AddCurrency(ShopCategory c,BasePlayer p,double n,string type){Refund+=n;RefundCalls++;}public string GiveProvidedItems(BasePlayer p,ShopItem d,int n,ShopCategory c)=>"provider-not-used";public int CharToGeneType(char c)=>0;public void EncodeGenesToItem(GrowableGenes g,Item i){}public double GetCurrency(ShopCategory c,BasePlayer p)=>Balance;public Limits GetPlayerLimit(BasePlayer p)=>limits;
 METHODS
}
class Tests{
 static int checks;static void Check(bool b,string m){if(!b)throw new Exception(m);checks++;}
 static ItemDefinition Def(string s,int id,int stack,bool condition=false,float maximum=100){var d=new ItemDefinition{shortname=s,itemid=id,stackable=stack};d.condition.enabled=condition;d.condition.max=maximum;ItemManager.defs[s]=d;ItemManager.itemList.Add(d);return d;}
 static BasePlayer Player(int main=100,int belt=100){var p=new BasePlayer();p.inventory.containerMain.capacity=main;p.inventory.containerBelt.capacity=belt;return p;}
 static ShopItem Product(JObject r)=>new ShopItem{Shortname=(string)r["Shortname"],DisplayName=(string)r["DisplayName"],SkinId=r["SkinId"].Value<ulong>(),Condition=r["Condition"].Value<float>(),CraftAsDisplayName=r["CraftAsDisplayName"].Value<bool>(),BuyPrice=r["BuyPrice"].Value<double>(),SellPrice=r["SellPrice"].Value<double>(),BuyLimit=r["BuyLimit"].Value<int>()};
 static void Main(string[] args){
 var cfg=JObject.Parse(System.IO.File.ReadAllText(args[0]));var items=(JObject)cfg["Shop - Shop List"];var active=new HashSet<string>(((JObject)cfg["Shop - Shop Categories"]).Properties().Where(x=>x.Value["EnabledCategory"].Value<bool>()).SelectMany(x=>x.Value["Items"].Values<string>()));var shop=new Shop();var cat=new ShopCategory();int native=0,signals=0;
 foreach(var k in active){var r=(JObject)items[k];if(!r["EnableBuy"].Value<bool>()||!string.IsNullOrEmpty((string)r["ItemProvider"])||(string)r["Shortname"]=="supply.signal")continue;
  native++;var data=Product(r);shop._config.ShopItems[k]=data;var def=Def(data.Shortname,r["ItemId"].Value<int>(),1,data.Condition>0,data.Condition>0?data.Condition:100);
  var p=Player();shop.Refund=0;Check(shop.GiveItem(p,data,3,cat)==null&&p.inventory.containerMain.itemList.Count==3&&shop.Refund==0,k+" native three-item delivery");
  p=Player(1,0);shop.Refund=0;Check(shop.GiveItem(p,data,3,cat)!=null&&shop.Refund==3*data.BuyPrice&&p.inventory.containerMain.itemList.Count==0,k+" insufficient slots full BUY-price refund");
  p=Player();p.inventory.containerMain.Reject=true;p.inventory.containerBelt.Reject=true;shop.Refund=0;Check(shop.GiveItem(p,data,3,cat)!=null&&shop.Refund==3*data.BuyPrice&&Item.Drops==0,k+" inventory refusal refunds without a world drop");
  p=Player(100,0);p.inventory.containerMain.AcceptLimit=1;shop.Refund=0;Check(shop.GiveItem(p,data,3,cat)!=null&&shop.Refund==2*data.BuyPrice&&p.inventory.containerMain.itemList.Count==1&&Item.Drops==0&&shop._boughtData[data.Shortname]==1,k+" partial delivery refunds precisely the two missing units");
  ItemManager.itemList.Remove(def);p=Player();shop.Refund=0;Check(shop.GiveItem(p,data,3,cat)!=null&&shop.Refund==3*data.BuyPrice&&p.inventory.containerMain.itemList.Count==0,k+" missing native factory refunds");ItemManager.itemList.Add(def);
  ItemManager.defs.Remove(data.Shortname);shop.Refund=0;Check(shop.GiveItem(Player(),data,3,cat)!=null&&shop.Refund==3*data.BuyPrice,k+" definition unavailable refunds");ItemManager.defs[data.Shortname]=def;
 }
 Check(native==29,"all twenty-nine active ordinary native purchases covered");
 var supply=Def("supply.signal",1397052267,2000);foreach(var k in active){var r=(JObject)items[k];if((string)r["Shortname"]!="supply.signal"||!r["EnableSell"].Value<bool>())continue;signals++;var data=Product(r);shop._config.ShopItems[k]=data;supply.itemid=r["ItemId"].Value<int>();
  bool tank=data.SkinId>=78802410201UL;string[] names=tank?new[]{"简单","中等","困难","精英"}:new[]{"Easy","Medium","Hard","Elite"};var plug=new Plugin{Api=(n,a)=>{int tier=Array.IndexOf(new[]{"easy","medium","hard","elite"},(string)a[0]);return new Item{info=supply,amount=1,skin=(tank?78802410201UL:78802410101UL)+(ulong)tier,name=(tank?"坦克烟 - ":"Heli Signal - ")+names[tier]};}};
  if(tank)shop.TankChallenge=plug;else shop.HeliChallenge=plug;var p=Player();shop.Refund=0;Check(shop.GiveItem(p,data,3,cat)==null&&p.inventory.containerMain.itemList.Count==3,k+" signal delivery");
  p=Player(1,0);shop.Refund=0;ulong previous=shop._boughtData.TryGetValue(data.Shortname,out var bought)?bought:0;Check(shop.GiveItem(p,data,3,cat)!=null&&shop.Refund==2*data.BuyPrice&&p.inventory.containerMain.itemList.Count==1&&shop._boughtData[data.Shortname]==previous+1,k+" partial signal delivery refunds and records only delivered units");
  var c=new ItemContainer();var correct=new Item{info=supply,skin=data.SkinId,name=data.DisplayName,amount=3};correct.MoveToContainer(c);var wrong=new Item{info=supply,skin=data.SkinId+10,amount=5,name="other signal"};wrong.MoveToContainer(c);
  string display=data.CraftAsDisplayName?data.DisplayName:"";Check(shop.GetAmount(c,supply.itemid,display,true,data.SkinId)==3,k+" exact tier sell count");int before=Item.All.Count(x=>!x.Removed&&x.parent==null);
  Check(shop.Take(c,null,supply.itemid,1,true,display,data.SkinId)==1&&correct.amount==2&&correct.name==data.DisplayName&&correct.skin==data.SkinId&&wrong.amount==5,k+" partial sale preserves remaining signal identity");
  Check(Item.All.Count(x=>!x.Removed&&x.parent==null)==before,k+" partial sale leaves no orphan sample");Check(shop.Take(c,null,supply.itemid,2,true,display,data.SkinId)==2&&correct.Removed&&!wrong.Removed,k+" whole sale preserves wrong-tier signal");
 }
 Check(signals==8,"all eight active legacy signal identities covered");
 var durable=Def("future.durable",999,1,true,100);var fresh=Shop.Create(durable,1,"",0);Check(fresh.condition==100&&fresh.maxCondition==100,"zero condition config means native full condition");Check(Shop.Create(durable,1,"",25).condition==25,"explicit used condition retained");Check(Shop.Create(durable,1,"",200).condition==100,"condition bounded by native maximum");
 Check(Shop.CalculateBuyQuantity(1,.02,10,1000)==50,"buy all uses per-unit affordability, not stack multiplier");Check(Shop.CalculateBuyQuantity(100,.02,2,1000)==2000,"buy all respects slot capacity");Check(Shop.CalculateBuyQuantity(4.8,2.4,2,10)==2,"fractional prices counted exactly");Check(Shop.CalculateBuyQuantity(.01,.02,10,1000)==0,"insufficient balance cannot buy one unit");
 foreach(double bad in new[]{0d,-1d,double.NaN,double.PositiveInfinity}){Check(Shop.CalculateBuyQuantity(bad,1,2,100)==0,"bad balance rejected");Check(Shop.CalculateBuyQuantity(10,bad,2,100)==0,"bad price rejected");}
 Check(Shop.CalculateBuyQuantity(10,1,0,100)==0&&Shop.CalculateBuyQuantity(10,1,2,0)==0,"invalid capacity rejected");Check(Shop.CalculateBuyQuantity(double.MaxValue,double.Epsilon,int.MaxValue,int.MaxValue)==int.MaxValue,"buy all clamped without integer overflow");
 var wood=Def("budget.wood",998,1000);var budget=new ShopItem{Shortname=wood.shortname,BuyPrice=.02,BuyLimit=2000};shop._config.ShopItems["budget"]=budget;shop.Balance=1;Check(shop.GetAmountBuy(Player(),cat,"budget")==50,"actual buy-all adapter applies unit affordability");shop.limits.BLimit[wood.shortname]=1990;Check(shop.GetAmountBuy(Player(),cat,"budget")==10,"actual buy-all adapter applies remaining purchase quota");shop.limits.BLimit[wood.shortname]=2000;Check(shop.GetAmountBuy(Player(),cat,"budget")==0,"exhausted quota yields no units");
 var accounted=new Shop();var product=new ShopItem{Shortname="quota.item",DisplayName="Quota Item",BuyPrice=5,BuyLimit=3,BuyCooldown=60,BuyLimitResetCoolDown=100};accounted._config.ShopItems["quota-key"]=product;var buyer=Player();Interface.Units=Interface.Calls=0;
 accounted.RecordPartialPurchase(buyer,product,0);Check(Interface.Calls==0&&accounted._boughtData.Count==0&&accounted.limits.BLimit.Count==0,"no delivery means no quota, cooldown or purchase hook");
 accounted.RecordPartialPurchase(buyer,product,2);Check(accounted.limits.BLimit[product.Shortname]==2&&accounted._boughtData[product.Shortname]==2&&Interface.Units==2,"partial delivery records actual units once");Check(accounted._buyCooldownData[buyer.userID]["quota-key"]==1060,"partial purchase starts configured item cooldown");
 accounted.RecordPartialPurchase(buyer,product,1);Check(accounted.limits.BLimit[product.Shortname]==0&&accounted._buyLimitResetCoolDownData[buyer.userID][product.DisplayName]==1100,"partial purchase completing quota starts its reset timer");Check(accounted._boughtData[product.Shortname]==3&&Interface.Units==3&&Interface.Calls==2,"only delivered quantities reach purchase hook and statistics");
 product.SwapLimitToQuantityBuyLimit=false;accounted.RecordPartialPurchase(buyer,product,2);Check(accounted.limits.BLimit[product.Shortname]==1,"transaction-based quota retains configured counting mode");
 Console.WriteLine("PASS: "+checks+" ordinary purchase/refund and legacy signal behavior checks.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    parser.add_argument('--config', type=Path, default=ROOT / 'carbon/configs/GUIShop.json')
    args = parser.parse_args()
    source = (ROOT / 'src/third-party/gui-shop/GUIShop.cs').read_text()
    methods = '\n'.join(member(source, sig) for sig in (
        'private string GiveItem(BasePlayer player, ShopItem data,',
        'private string GiveNativeItems(', 'private void RecordPartialPurchase(', 'private static bool GiveItem(BasePlayer player, Item item,',
        'protected static void GetIdealPickupContainer(', 'private int FreeSlots(', 'private List<int> GetStacks(',
        'private static Item CreateByName(', 'private static Item CreateByItemID(', 'private static Item Create(',
        'private static void TrySkinChangeItem(', 'private int GetAmount(ItemContainer container,',
        'private int Take(ItemContainer container,', 'private static int CalculateBuyQuantity(', 'private int GetAmountBuy(')
    ).replace('protected static void GetIdealPickupContainer', 'public static void GetIdealPickupContainer')
    with tempfile.TemporaryDirectory(prefix='shop-purchases-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(FIXTURE.replace('METHODS', methods))
        reference = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'Tests.csproj').write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup>'
            '<ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>' + str(reference) +
            '</HintPath></Reference></ItemGroup></Project>')
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Tests.csproj'), '--verbosity', 'quiet', '--',
                        str(args.config)], check=True)


if __name__ == '__main__':
    main()
