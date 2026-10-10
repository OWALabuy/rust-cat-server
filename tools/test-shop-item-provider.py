#!/usr/bin/env python3
"""Exercise actual shop provider and recycler identity methods with isolated inventory doubles."""
import argparse, subprocess, tempfile
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]
def method(source, signature):
    start = source.index(signature); brace = source.index('{', start); depth = 1; end = brace + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}'); end += 1
    return source[start:end].replace('private ', 'public ', 1)
STUBS = r'''
using System;using System.Collections.Generic;using System.Linq;
class ItemDefinition{public string shortname;}
class Container{public int Capacity=99;public List<Item> Items=new List<Item>();}
class Item{public ItemDefinition info;public ulong skin;public int amount=1,blueprintTarget;public string name;public object instanceData;public bool Removed;public Container Parent;
 public void Remove(){Removed=true;Parent?.Items.Remove(this);}public bool MoveToContainer(Container c){if(c.Items.Count>=c.Capacity)return false;Parent=c;c.Items.Add(this);return true;}}
class ItemManager{public static List<Item> All=new List<Item>();public static Item CreateByName(string sn,int count,ulong skin){var x=new Item{info=new ItemDefinition{shortname=sn},amount=count,skin=skin};All.Add(x);return x;}}
class Inventory{public Container containerMain=new Container(),containerBelt=new Container();}
class BasePlayer{public string UserIDString="test";public Inventory inventory=new Inventory();}
class Plugin{public bool IsLoaded=true;public Func<string,object[],object> Api;public object Call(string n,params object[] a)=>Api(n,a);}
class Registry{public Plugin Provider;public Plugin Find(string n)=>n=="ExtendedRecycler"?Provider:null;}
class ShopItem{public string Shortname="box.repair.bench",ItemProvider="ExtendedRecycler";public ulong SkinId=1594245394;public double Price=800;public double GetBuyPrice(string id)=>Price;}
class ShopCategory{}
class TestShop{public Registry plugins=new Registry();public double Refund;public int RefundCalls;public int PartialUnits;public void RecordPartialPurchase(BasePlayer player,ShopItem data,int delivered){PartialUnits+=delivered;}public void PrintError(string s){}public string Lang(string k,string id,params object[] a)=>k;public void AddCurrency(ShopCategory c,BasePlayer p,double n,string kind){Refund+=n;RefundCalls++;}
SHOP_METHODS
}
class RecyclerProvider{public const ulong skinID=1594245394;public static RecyclerProvider plugin;public RecyclerProvider(){plugin=this;}public string GetRecyclerName()=>"分解机 / Recycler";
RECYCLER_METHODS
}
class Tests{
 static int checks;static void Check(bool b,string name){if(!b)throw new Exception(name);checks++;}
 static void Main(){
 var recycler=new RecyclerProvider();var data=new ShopItem();var x=recycler.CreateShopItem(data.Shortname,data.SkinId);
 Check(recycler.IsShopItem(x,data.Shortname,data.SkinId),"factory identity");Check(x.amount==1&&x.name=="分解机 / Recycler","canonical single item");
 Check(recycler.CreateShopItem(data.Shortname,0)==null&&recycler.CreateShopItem("wood",data.SkinId)==null,"reject wrong requested identity");
 x.name="Recycler";Check(recycler.IsShopItem(x,data.Shortname,data.SkinId),"legacy English machine");x.name="Renamed";Check(!recycler.IsShopItem(x,data.Shortname,data.SkinId),"custom name protected");x.name="分解机 / Recycler";
 x.skin=0;Check(!recycler.IsShopItem(x,data.Shortname,data.SkinId),"ordinary repair bench protected");x.skin=data.SkinId+1;Check(!recycler.IsShopItem(x,data.Shortname,data.SkinId),"other cosmetic skin protected");x.skin=data.SkinId;
 x.blueprintTarget=1;Check(!recycler.IsShopItem(x,data.Shortname,data.SkinId),"blueprint protected");x.blueprintTarget=0;x.instanceData=new object();Check(!recycler.IsShopItem(x,data.Shortname,data.SkinId),"instance data protected");x.instanceData=null;
 var shop=new TestShop();var player=new BasePlayer();var cat=new ShopCategory();shop.plugins.Provider=new Plugin{Api=(n,a)=>n=="CreateShopItem"?(object)recycler.CreateShopItem((string)a[0],(ulong)a[1]):recycler.IsShopItem((Item)a[0],(string)a[1],(ulong)a[2])};
 Check(shop.ProviderMatches(x,data),"shop provider validates");shop.plugins.Provider.IsLoaded=false;Check(!shop.ProviderMatches(x,data),"unloaded provider blocks sale");shop.plugins.Provider.IsLoaded=true;
 Check(shop.GiveProvidedItems(player,data,3,cat)==null&&player.inventory.containerMain.Items.Count==3&&shop.Refund==0,"three delivered without refund");
 player=new BasePlayer();player.inventory.containerMain.Capacity=0;player.inventory.containerBelt.Capacity=1;shop.Refund=0;
 Check(shop.GiveProvidedItems(player,data,3,cat)!=null&&player.inventory.containerBelt.Items.Count==1&&shop.Refund==1600,"partial delivery refunds buy price for two");Check(shop.PartialUnits==1,"partial provider delivery records only the delivered unit");
 Check(ItemManager.All.Count(i=>!i.Removed&&i.Parent==null)==1,"undelivered items removed; only initial probe remains");
 player=new BasePlayer();player.inventory.containerMain.Capacity=0;player.inventory.containerBelt.Capacity=0;shop.Refund=0;
 Check(shop.GiveProvidedItems(player,data,1,cat)!=null&&shop.Refund==800,"full inventory refunds whole price");
 shop.plugins.Provider=null;shop.Refund=0;Check(shop.GiveProvidedItems(new BasePlayer(),data,2,cat)!=null&&shop.Refund==1600,"missing provider refund");
 int count=0;shop.plugins.Provider=new Plugin{Api=(n,a)=>{if(n=="IsShopItem")return recycler.IsShopItem((Item)a[0],(string)a[1],(ulong)a[2]);if(++count==2)return null;return recycler.CreateShopItem((string)a[0],(ulong)a[1]);}};shop.Refund=0;player=new BasePlayer();
 Check(shop.GiveProvidedItems(player,data,3,cat)!=null&&shop.Refund==2400&&player.inventory.containerMain.Items.Count==0,"factory failure rolls back all before delivery");
 shop.plugins.Provider=new Plugin{Api=(n,a)=>{if(n=="IsShopItem")return true;return ItemManager.CreateByName("wood",1,data.SkinId);}};shop.Refund=0;player=new BasePlayer();
 Check(shop.GiveProvidedItems(player,data,1,cat)!=null&&shop.Refund==800&&player.inventory.containerMain.Items.Count==0,"dishonest identity hook cannot override shortname");
 shop.plugins.Provider=new Plugin{Api=(n,a)=>throw new Exception("provider failure")};shop.Refund=0;Check(!shop.ProviderMatches(x,data),"identity exception closed");Check(shop.GiveProvidedItems(player,data,1,cat)!=null&&shop.Refund==800,"creation exception refund");
 Console.WriteLine("PASS: "+checks+" item provider behavior checks.");
 }}
'''
def main():
    p=argparse.ArgumentParser();p.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');args=p.parse_args()
    shop=(ROOT/'src/third-party/gui-shop/GUIShop.cs').read_text();recycler=(ROOT/'src/third-party/extended-recycler/ExtendedRecycler.cs').read_text()
    methods='\n'.join(method(shop,s) for s in ['private bool ProviderMatches(', 'private string GiveProvidedItems('])
    recycler_methods='\n'.join(method(recycler,s) for s in ['private Item CreateItem(', 'private Item CreateShopItem(', 'private bool IsShopItem('])
    with tempfile.TemporaryDirectory(prefix='shop-provider-') as d:
        w=Path(d);(w/'Source.cs').write_text(STUBS.replace('SHOP_METHODS',methods).replace('RECYCLER_METHODS',recycler_methods))
        (w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (w/'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(w/'Tests.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
