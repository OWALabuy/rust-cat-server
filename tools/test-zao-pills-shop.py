#!/usr/bin/env python3
"""Exercise production medicine factories, shop identity/value hooks and quotes in isolation."""
import argparse, subprocess, tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
def member(source, signature):
    start=source.index(signature); brace=source.index('{',start); arrow=source.find('=>',start,brace)
    if arrow>=0:return source[start:source.index(';',arrow)+1].replace('private ','public ',1)
    end=brace+1;depth=1
    while depth:
        depth+=(source[end]=='{')-(source[end]=='}');end+=1
    return source[start:end].replace('private ','public ',1)
FIXTURE=r'''
using System;using System.Linq;using System.IO;using System.Collections.Generic;using System.Globalization;using Newtonsoft.Json.Linq;
class ItemDefinition{public T GetComponent<T>() where T:class=>null;public ItemDefinition isRedirectOf;public string shortname;public int itemid;public Cond condition=new Cond();public class Cond{public float max=100;}}

public class ItemModSetFrequency{}
public class ItemModFoodSpoiling{public float TotalSpoilTimeHours=48;}
namespace ProtoBuf{public class Item{public class InstanceData{public int dataInt,blueprintTarget,blueprintAmount;public NetworkId subEntity;public float dataFloat,refrigeratedSeconds;}public struct NetworkId{public ulong Value;}}}

class ItemContainer{public int capacity=99;public List<Item> itemList=new List<Item>();}
class BaseProjectile{}
class Item{public ItemDefinition info;public ulong skin;public int amount,blueprintTarget;public object instanceData;public string name;public uint iconImageId;public bool hasCondition,Removed;public float condition,maxCondition;public ItemContainer parent,contents;public Id uid=new Id();public class Id{public ulong Value=1;}
 public void MarkDirty(){}public bool IsValid()=>!Removed;public object GetHeldEntity()=>null;public void Remove(){Removed=true;parent?.itemList.Remove(this);}public bool MoveToContainer(ItemContainer c){if(c==null||c.itemList.Count>=c.capacity)return false;parent=c;c.itemList.Add(this);return true;}}
class ItemManager{public static List<Item> All=new List<Item>();public static Item CreateByName(string sn,int n,ulong skin){var i=new Item{info=new ItemDefinition{shortname=sn},skin=skin,amount=n,hasCondition=sn=="horse.shoes.basic",condition=100,maxCondition=100};All.Add(i);return i;}}
class Inventory{public ItemContainer containerMain=new ItemContainer(),containerBelt=new ItemContainer();}
class BasePlayer{public string UserIDString="test";public Inventory inventory=new Inventory();}
class Plugin{public bool IsLoaded=true;public Func<string,object[],object> Api;public object Call(string n,params object[] a)=>Api(n,a);}
class Registry{public Plugin Provider;public Plugin Find(string n)=>n=="ZaoPills"?Provider:null;}
class Permissions{public bool Allowed=true;public bool UserHasPermission(string id,string p)=>Allowed;}
static class Extensions{public static bool IsNullOrEmpty<T>(this List<T> x)=>x==null||x.Count==0;}
class ShopItem{public string Shortname,ItemProvider,DisplayName,KitName="";public ulong SkinId;public bool UseProviderConditionFactor,EnableSell=true,MakeBlueprint,CraftAsDisplayName=true,AllowCosmeticSkins,RequireExactIdentity,AllowNativeFoodMetadata,AllowNativeFrequencyMetadata,AllowSellOfUsedItems=true;public int ItemId,SellLimit,SellLimitResetCoolDown,SellCooldown;public List<string> Command=new List<string>();public double BuyPrice,SellPrice;public double GetBuyPrice(string id)=>BuyPrice;public double GetSellPrice(string id)=>SellPrice;}
class ShopCategory{public bool EnabledCategory=true;public string Currency="";}
class Config{public bool Economics=true;public List<string> SafeRecyclingItems=new List<string>();public Dictionary<string,ShopItem> ShopItems=new Dictionary<string,ShopItem>();public Dictionary<string,ShopCategory> ShopCategories=new Dictionary<string,ShopCategory>{{"药品",new ShopCategory()}};}
class Shop{public Registry plugins=new Registry();public Config _config=new Config();public Permissions permission=new Permissions();public Plugin Economics=new Plugin(),OilRigCards;public bool _wipeReady=true;public string Use="guishop.use";public double Refund;public void RecordPartialPurchase(BasePlayer player,ShopItem data,int delivered){}public void PrintError(string s){}public string Lang(string n,string p,params object[] a)=>n;public void AddCurrency(ShopCategory c,BasePlayer p,double n,string kind){Refund+=n;}public string IsShop(BasePlayer p,string category)=>null;public string CheckAction(BasePlayer p,string c,string k,string action)=>_config.ShopItems.ContainsKey(k)?null:"bad";public string GetItemDisplayName(string sn,string name,string id)=>name;
SHOP
}
class Recycler{public Plugin GUIShop;public Settings settings=new Settings();public class Settings{public bool ScalePriceByCondition=true;}
 public class Line{public ulong Uid,Skin;public string Shortname,Name,Category,Key,CustomName;public int OriginalAmount,Amount;public float Condition;public double Unit;public Item Item;}
RECYCLING
}
class Zao{public bool sleepBagReady=true;public bool IsSleepBagItem(string id)=>id.StartsWith("sleep_bag.");public bool IsDurabilityItem(string id)=>id.StartsWith("durability.");public bool ready=true,configValid=true,durabilityReady=true,smokingReady=true,respawnStarted=true,effectPatchesReady=true,respawnLoadFailed,respawnStorageFailed;public JObject cfg;public Dictionary<string,JObject> items=new Dictionary<string,JObject>(),drugs=new Dictionary<string,JObject>();public Dictionary<string,string> customBindings=new Dictionary<string,string>();public Dictionary<string,uint> iconCrcs=new Dictionary<string,uint>();public JObject Settings=new JObject();
 public Zao(JObject c){cfg=c;foreach(var row in Rows("items")){items[(string)row["item_id"]]=row;if(S(row,"identity_kind")=="custom")customBindings[Binding(S(row,"native_shortname"),Skin(row))]=S(row,"item_id");}foreach(var row in Rows("drugs"))drugs[S(row,"drug_id")]=row;}
 public IEnumerable<JObject> Rows(string k)=>(cfg[k] as JArray??new JArray()).OfType<JObject>();public static string S(JToken r,string k,string d="")=>r?[k]?.ToString()??d;public static float F(JToken r,string k,float d=0)=>r?[k]?.Value<float>()??d;public static int I(JToken r,string k,int d=0)=>r?[k]?.Value<int>()??d;public static ulong Skin(JObject row)=>row["skin_id"].Value<ulong>();public static string Binding(string sn,ulong skin)=>sn+":"+skin.ToString(CultureInfo.InvariantCulture);public string ItemId(Item x){string id;return x?.info!=null&&customBindings.TryGetValue(Binding(x.info.shortname,x.skin),out id)?id:null;}public bool IsCustom(Item x)=>ItemId(x)!=null;public int StackLimit(string id)=>I(items[id],"stack_limit",1);
ZAO
}
class Tests{static int checks;static void Check(bool b,string s){if(!b)throw new Exception(s);checks++;}static void Main(string[] args){
 var cfg=JObject.Parse(File.ReadAllText(args[0]));var catalog=JObject.Parse(File.ReadAllText(args[1]));var zao=new Zao(cfg);var shop=new Shop();var player=new BasePlayer();
 Func<string,object[],object> api=(n,a)=>n=="CanShopBuy"?(object)zao.CanShopBuy((string)a[0],(ulong)a[1]):n=="CreateShopItem"?zao.CreateShopItem((string)a[0],(ulong)a[1]):n=="IsShopItem"?(object)zao.IsShopItem((Item)a[0],(string)a[1],(ulong)a[2]):n=="GetShopConditionFactor"?(object)zao.GetShopConditionFactor((Item)a[0],(string)a[1],(ulong)a[2]):null;
 shop.plugins.Provider=new Plugin{Api=api};var recycler=new Recycler{GUIShop=new Plugin{Api=(n,a)=>shop.GetRecyclingOffer((BasePlayer)a[0],(Item)a[1],(string)a[2],(string)a[3])}};
 var rows=catalog["items"].OfType<JObject>().Where(r=>(string)r["group"]=="药品").ToList();Check(rows.Count==32,"all 32 buyback medicines");
 foreach(var row in rows){string key=(string)row["name"];var data=new ShopItem{Shortname=(string)row["shortname"],DisplayName=key,SkinId=row["skin"].Value<ulong>(),BuyPrice=row["buy"].Value<double>(),SellPrice=row["sell"].Value<double>(),ItemProvider=(string)row["provider"],UseProviderConditionFactor=row["provider_condition_factor"].Value<bool>()};shop._config.SafeRecyclingItems.Add(key);shop._config.ShopItems[key]=data;
  Check(shop.ProviderBuyReady(data),key+" readiness");var x=zao.CreateShopItem(data.Shortname,data.SkinId);Check(x!=null&&x.amount==1&&x.name==key,key+" factory");Check(shop.ProviderMatches(x,data),key+" exact provider identity");Check(shop.ProviderConditionFactor(x,data)==1d,key+" full value");var line=recycler.QuoteItem(player,x,1,key,"药品");Check(line!=null&&line.Unit==data.SellPrice,key+" full quote");
  x.skin=0;Check(shop.GetRecyclingOffer(player,x,key,"药品")==null,key+" native carrier rejected");x.skin=data.SkinId;
  x.name="Renamed";Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" arbitrary name");x.name=key;
  x.blueprintTarget=1;Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" blueprint");x.blueprintTarget=0;x.instanceData=new object();Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" metadata");x.instanceData=null;
  if(key.Contains("502胶水")||key.Contains("蒙汗药")){
   bool durability=key.Contains("502胶水");if(durability)zao.durabilityReady=false;else zao.sleepBagReady=false;
   Check(!shop.ProviderBuyReady(data)&&zao.CreateShopItem(data.Shortname,data.SkinId)==null&&!shop.ProviderMatches(x,data),key+" disabled module blocks buying and recycling");if(durability)zao.durabilityReady=true;else zao.sleepBagReady=true;
   player=new BasePlayer();shop.Refund=0;Check(shop.GiveProvidedItems(player,data,3,new ShopCategory())==null&&player.inventory.containerMain.itemList.Count==3&&shop.Refund==0,key+" delivers three full medicines");
   player=new BasePlayer();player.inventory.containerMain.capacity=0;player.inventory.containerBelt.capacity=1;shop.Refund=0;Check(shop.GiveProvidedItems(player,data,3,new ShopCategory())!=null&&player.inventory.containerBelt.itemList.Count==1&&shop.Refund==2*data.BuyPrice,key+" partial delivery refunds missing units at buy price");
   player=new BasePlayer();player.inventory.containerMain.capacity=0;player.inventory.containerBelt.capacity=0;shop.Refund=0;Check(shop.GiveProvidedItems(player,data,3,new ShopCategory())!=null&&shop.Refund==3*data.BuyPrice&&player.inventory.containerMain.itemList.Count==0,key+" full inventory refunds all");
   shop.plugins.Provider=new Plugin{Api=(n,a)=>n=="CreateShopItem"?zao.CreateCustom("plant_base.q1",1):api(n,a)};player=new BasePlayer();shop.Refund=0;Check(shop.GiveProvidedItems(player,data,2,new ShopCategory())!=null&&shop.Refund==2*data.BuyPrice&&player.inventory.containerMain.itemList.Count==0,key+" wrong factory identity rejected and refunded");shop.plugins.Provider=new Plugin{Api=api};
  }
  x.Remove();Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" destroyed");
 }

 var purchases=catalog["purchases"].OfType<JObject>().Where(r=>(string)r["group"]=="药品").ToList();Check(purchases.Count==2,"two purchase-only respawn medicines");
 foreach(var row in purchases){string key=(string)row["name"],id=key=="亚硝酸钠"?"sodium_nitrite":"broken_glass";var data=new ShopItem{Shortname=(string)row["shortname"],DisplayName=key,SkinId=row["skin"].Value<ulong>(),BuyPrice=row["buy"].Value<double>(),SellPrice=0,EnableSell=false,ItemProvider=(string)row["provider"],UseProviderConditionFactor=row["provider_condition_factor"].Value<bool>()};shop._config.ShopItems[key]=data;
  Check(row["sell"]==null&&data.BuyPrice==(id=="sodium_nitrite"?2:3),key+" approved purchase-only price");
  Check(!shop._config.SafeRecyclingItems.Contains(key),key+" excluded from buyback list");Check(shop.ProviderBuyReady(data),key+" respawn provider ready");
  var x=zao.CreateShopItem(data.Shortname,data.SkinId);Check(x!=null&&x.amount==1&&!x.hasCondition&&x.name==key,key+" formal medicine factory");Check(shop.ProviderMatches(x,data),key+" exact identity");
  Check(recycler.QuoteItem(player,x,1,key,"药品")==null&&shop.GetRecyclingOffer(player,x)==null,key+" never quoted as a sale or ordinary tea");
  x.name="wrong";Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" custom name protected");x.name=key;
  x.skin=0;Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" native tea cannot impersonate medicine");x.skin=data.SkinId;
  x.instanceData=new object();Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" metadata protected");x.instanceData=null;
  x.blueprintTarget=1;Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" blueprint protected");x.blueprintTarget=0;
  x.amount=0;Check(!zao.IsShopItem(x,data.Shortname,data.SkinId),key+" zero amount protected");x.amount=1;
  zao.respawnStarted=false;Check(!shop.ProviderBuyReady(data)&&zao.CreateShopItem(data.Shortname,data.SkinId)==null,key+" module stopped before purchase");zao.respawnStarted=true;
  zao.effectPatchesReady=false;Check(!shop.ProviderBuyReady(data)&&!shop.ProviderMatches(x,data),key+" native consume patches unavailable");zao.effectPatchesReady=true;
  zao.respawnLoadFailed=true;Check(!shop.ProviderBuyReady(data),key+" bad receipt storage blocks purchase");zao.respawnLoadFailed=false;
  zao.respawnStorageFailed=true;Check(!shop.ProviderBuyReady(data),key+" receipt write fault blocks purchase");zao.respawnStorageFailed=false;
  zao.smokingReady=false;Check(shop.ProviderBuyReady(data),key+" smoking module irrelevant");zao.smokingReady=true;
  x.Remove();player=new BasePlayer();shop.Refund=0;Check(shop.GiveProvidedItems(player,data,3,new ShopCategory())==null&&player.inventory.containerMain.itemList.Count==3&&shop.Refund==0,key+" delivers three formal medicines");
  player=new BasePlayer();player.inventory.containerMain.capacity=0;player.inventory.containerBelt.capacity=1;shop.Refund=0;Check(shop.GiveProvidedItems(player,data,3,new ShopCategory())!=null&&shop.Refund==2*data.BuyPrice&&player.inventory.containerBelt.itemList.Count==1,key+" partial inventory refunds purchase price");
  player=new BasePlayer();player.inventory.containerMain.capacity=0;player.inventory.containerBelt.capacity=0;shop.Refund=0;Check(shop.GiveProvidedItems(player,data,3,new ShopCategory())!=null&&shop.Refund==3*data.BuyPrice&&player.inventory.containerMain.itemList.Count==0&&player.inventory.containerBelt.itemList.Count==0,key+" full inventory fully refunds purchase");
  shop.plugins.Provider=new Plugin{Api=(n,a)=>n=="CreateShopItem"?zao.CreateCustom("plant_base.q1",1):api(n,a)};player=new BasePlayer();shop.Refund=0;Check(shop.GiveProvidedItems(player,data,2,new ShopCategory())!=null&&shop.Refund==2*data.BuyPrice&&player.inventory.containerMain.itemList.Count==0,key+" wrong factory identity refunds all");shop.plugins.Provider=new Plugin{Api=api};
 }
 var durable=zao.items["durability.q4"];string dsn=Zao.S(durable,"native_shortname");ulong dskin=Zao.Skin(durable);
 Check(zao.CanShopBuy(dsn,dskin),"durability provider accepts formal identity when ready");
 var ditem=zao.CreateShopItem(dsn,dskin);Check(ditem!=null&&ditem.name=="至纯502胶水","durability formal factory");
 zao.durabilityReady=false;Check(!zao.CanShopBuy(dsn,dskin)&&zao.CreateShopItem(dsn,dskin)==null,"unready durability factory gate");
 Check(zao.CanShopBuy("radiationresisttea",Zao.Skin(zao.items["night_vision.q1"])),"durability outage isolated from other medicine");zao.durabilityReady=true;
 foreach(int q in new[]{1,2,3,4}) {
  var definition=zao.items["sleep_bag.q"+q];string native=Zao.S(definition,"native_shortname");ulong skin=Zao.Skin(definition);
  Check(zao.CanShopBuy(native,skin)&&zao.CreateShopItem(native,skin).name==Zao.S(definition,"display_name"),"formal menghan factory identity "+q);
  zao.sleepBagReady=false;Check(!zao.CanShopBuy(native,skin)&&zao.CreateShopItem(native,skin)==null,"unready menghan factory gate "+q);
  Check(zao.CanShopBuy("radiationresisttea",Zao.Skin(zao.items["night_vision.q1"])),"menghan outage isolated from existing medicine");zao.sleepBagReady=true;
 }
 zao.respawnStorageFailed=true;Check(shop.ProviderBuyReady(shop._config.ShopItems["粗制LSD"]),"respawn storage does not disable ordinary medicines");zao.respawnStorageFailed=false;
 var huazi=shop._config.ShopItems["至纯华子"];var smoke=zao.CreateShopItem(huazi.Shortname,huazi.SkinId);var profile=zao.SmokingProfile("huazi.q4");
 for(int n=1;n<=8;n++){smoke.condition=zao.SmokingConditionForPuffs(n,profile);smoke.name=zao.SmokingDisplayName(smoke,zao.items["huazi.q4"]);var line=recycler.QuoteItem(player,smoke,1,"至纯华子","药品");Check(line!=null&&line.Unit==110d*n/8,"remaining puff quote "+n);}
 smoke.condition=50;smoke.name="至纯华子 [4/8]";recycler.settings.ScalePriceByCondition=false;Check(recycler.QuoteItem(player,smoke,1,"至纯华子","药品").Unit==55,"charge value cannot be disabled by ordinary durability switch");recycler.settings.ScalePriceByCondition=true;
 smoke.amount=2;Check(!zao.IsShopItem(smoke,huazi.Shortname,huazi.SkinId),"partial stack rejected");smoke.amount=1;
 foreach(float invalid in new[]{0f,-1f,101f,float.NaN,float.PositiveInfinity,37.4f}){smoke.condition=invalid;Check(shop.GetRecyclingOffer(player,smoke,"至纯华子","药品")==null,"bad condition "+invalid);}smoke.condition=50;
 smoke.maxCondition=50;Check(!zao.IsShopItem(smoke,huazi.Shortname,huazi.SkinId),"forged max rejected");smoke.maxCondition=100;
 smoke.name="至纯华子 [8/8]";Check(!zao.IsShopItem(smoke,huazi.Shortname,huazi.SkinId),"wrong displayed charge count");
 profile["max_condition"]=75;smoke.maxCondition=75;smoke.condition=zao.SmokingConditionForPuffs(4,profile);smoke.name="至纯华子 [4/8]";Check(recycler.QuoteItem(player,smoke,1,"至纯华子","药品").Unit==55,"configured charge maximum independent of native carrier max");profile["max_condition"]=100;
 zao.smokingReady=false;Check(!shop.ProviderBuyReady(huazi)&&zao.CreateShopItem(huazi.Shortname,huazi.SkinId)==null,"smoking unavailable prevents factory and readiness");zao.smokingReady=true;
 zao.ready=false;Check(!shop.ProviderBuyReady(huazi)&&shop.GetRecyclingOffer(player,smoke,"至纯华子","药品")==null,"disabled medicine service rejects both paths");zao.ready=true;
 var raw=zao.items["strong_heart"];Check(zao.CreateShopItem((string)raw["native_shortname"],Zao.Skin(raw))==null,"raw material not exposed");Check(zao.CreateShopItem("radiationresisttea",0)==null,"native tea not exposed");
 var giant=shop._config.ShopItems["巨型蓝色药丸"];Check(giant.BuyPrice==800&&giant.SellPrice==200,"approved giant price");Check(zao.CreateShopItem(giant.Shortname,giant.SkinId)!=null&&Zao.S(zao.drugs["blue_giant"],"source_policy")=="boss_only","shop giant without changing natural source policy");
 foreach(var data in new[]{huazi,giant}){player=new BasePlayer();Check(shop.GiveProvidedItems(player,data,3,new ShopCategory())==null&&player.inventory.containerMain.itemList.Count==3,"formal deliveries "+data.DisplayName);player=new BasePlayer();player.inventory.containerMain.capacity=0;player.inventory.containerBelt.capacity=1;shop.Refund=0;Check(shop.GiveProvidedItems(player,data,3,new ShopCategory())!=null&&shop.Refund==2*data.BuyPrice&&player.inventory.containerBelt.itemList.Count==1,"partial refund "+data.DisplayName);}
 shop.plugins.Provider=null;Check(!shop.ProviderBuyReady(giant)&&!shop.ProviderMatches(smoke,huazi),"missing provider fails closed");
 foreach(object invalid in new object[]{null,-1d,0d,1.01d,double.NaN,double.PositiveInfinity,"0.5"}){shop.plugins.Provider=new Plugin{Api=(n,a)=>n=="IsShopItem"?(object)true:n=="GetShopConditionFactor"?invalid:null};Check(shop.ProviderConditionFactor(smoke,huazi)==null&&shop.GetRecyclingOffer(new BasePlayer(),smoke,"至纯华子","药品")==null,"bad provider value rejected");}
 shop.plugins.Provider=new Plugin{Api=(n,a)=>false};Check(!shop.ProviderBuyReady(giant),"not ready blocks before purchase");shop.plugins.Provider=new Plugin{Api=(n,a)=>null};Check(shop.ProviderBuyReady(giant),"older provider missing optional readiness hook compatible");
 shop.plugins.Provider=new Plugin{Api=(n,a)=>throw new Exception("failure")};Check(!shop.ProviderBuyReady(giant)&&shop.ProviderConditionFactor(smoke,huazi)==null,"provider exceptions closed");
 Console.WriteLine("PASS: "+checks+" medicine shop behavior checks.");
}}
'''
def main():
 p=argparse.ArgumentParser();p.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');a=p.parse_args()
 core=(ROOT/'src/zao-pills/ZaoPills.Core.cs').read_text();smoke=(ROOT/'src/zao-pills/ZaoPills.Smoking.cs').read_text();adapter=(ROOT/'src/zao-pills/ZaoPills.Shop.cs').read_text();shop=(ROOT/'src/third-party/gui-shop/GUIShop.cs').read_text();recycle=(ROOT/'src/plugins/ShopRecycling.cs').read_text();respawn=(ROOT/'src/zao-pills/ZaoPills.Respawn.cs').read_text()
 zao='\n'.join(member(adapter,s) for s in ('private string ShopMedicineId(', 'private bool CanShopBuy(', 'private Item CreateShopItem(', 'private bool IsShopItem(', 'private double GetShopConditionFactor('))+'\n'+member(respawn,'private JObject RespawnProfile(')+'\n'+member(respawn,'private bool RespawnReady =>')+'\n'+member(core,'private Item CreateCustom(')+'\n'+'\n'.join(member(smoke,s) for s in ('private JObject SmokingProfile(string','private JObject SmokingProfile(Item','private bool IsSmokingItem(','private int SmokingPuffsLeft(','private float SmokingConditionForPuffs(','private bool SmokingUnused(','private string SmokingDisplayName(','private void InitializeSmokingItem('))
 shop_methods='\n'.join(member(shop,s) for s in ('private bool ProviderBuyReady(','private double? ProviderConditionFactor(','private bool ProviderMatches(','private string GiveProvidedItems(','private static bool RecyclingSkinMatches(','private static bool RecyclingMetadataMatches(','private Dictionary<string, object> GetRecyclingOffer('))
 recycle_methods='\n'.join(member(recycle,s) for s in ('private static double ConditionFactor(','private Line QuoteItem('))
 with tempfile.TemporaryDirectory(prefix='zao-shop-tests-') as d:
  w=Path(d);(w/'Program.cs').write_text(FIXTURE.replace('ZAO',zao).replace('SHOP',shop_methods).replace('RECYCLING',recycle_methods))
  ref=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
  (w/'Tests.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{ref}</HintPath></Reference></ItemGroup></Project>')
  (w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
  subprocess.run([a.dotnet,'run','--project',str(w/'Tests.csproj'),'--verbosity','quiet','--',str(ROOT/'config-templates/zao-pills/ZaoPills.json'),str(ROOT/'config-templates/gui-shop/economy-v2-catalog.json')],check=True)
 # Verify purchase-only generation independently of provider identity support.
 from economy_v2_config import prepare
 import json
 catalog=json.loads((ROOT/'config-templates/gui-shop/economy-v2-catalog.json').read_text());current=json.loads((ROOT/'carbon/configs/GUIShop.json').read_text())
 configured,cleanup=prepare(current,catalog);again,other=prepare(configured,catalog);assert configured==again and cleanup==other
 assert len(configured['Safe recycling item keys'])==314 and len(cleanup['DefaultSellShortnames'])==122
 for row in catalog['items']:
  if row.get('provider')!='ZaoPills' or not row.get('shop_key'):continue
  key=row['shop_key'];product=configured['Shop - Shop List'][key]
  assert product['DisplayName']==row['name'] and row['name'] not in configured['Shop - Shop List']
  assert key in configured['Shop - Shop Categories']['药品']['Items']
  assert product['BuyPrice']==row['buy'] and product['SellPrice']==row['sell']
  assert product['SkinId']==row['skin'] and product['ItemProvider']=='ZaoPills'
 for row in catalog['purchases']:
  if row['group']!='药品':continue
  product=configured['Shop - Shop List'][row['name']]
  assert product['EnableBuy'] and not product['EnableSell'] and product['SellPrice']==0
  assert product['BuyPrice']==row['buy'] and product['SkinId']==row['skin'] and product['CraftAsDisplayName']
  assert product['ItemProvider']=='ZaoPills' and not product['AllowCosmeticSkins']
  assert row['name'] in configured['Shop - Shop Categories']['药品']['Items']
  assert row['name'] not in configured['Safe recycling item keys'] and row['shortname'] not in cleanup['DefaultSellShortnames']
 print('PASS: purchase-only generation is idempotent; 314 buybacks and 122 cleanup defaults preserved.')
if __name__=='__main__':main()
