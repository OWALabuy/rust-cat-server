#!/usr/bin/env python3
"""Exercise production native-item quoting and bulk sales with isolated inventories.

Checks exact tea identity, provider-carrier separation, full catalog settings,
price/deduction consistency, native C4 frequencies, failed credit, and cleanup preservation.
Never connects to the game server or edits real balances.
"""
import argparse
import copy
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
GROUPS = {'农牧产物', '农业加工', '原版茶', '农业沿用试价'}


def member(source, signature):
    start = source.index(signature)
    end = source.index('{', start) + 1
    depth = 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end].replace('private ', 'public ', 1)


SHOP = r'''
using System;using System.Collections.Generic;using System.Linq;using Oxide.Core.Plugins;
static class ShopExtensions{public static bool IsNullOrEmpty<T>(this List<T> x)=>x==null||x.Count==0;}
class ShopItem{
 public string Shortname,DisplayName,ItemProvider="",KitName="";public int ItemId,SellLimit,SellCooldown,SellLimitResetCoolDown;
 public ulong SkinId;public bool AllowNativeFoodMetadata,AllowNativeFrequencyMetadata;public bool EnableSell=true,RequireExactIdentity,AllowCosmeticSkins,MakeBlueprint,CraftAsDisplayName,UseProviderConditionFactor,AllowSellOfUsedItems=true;
 public List<string> Command=new List<string>();public double SellPrice;public double GetSellPrice(string id)=>SellPrice;
}
class ShopCategory{public bool EnabledCategory=true;public string Currency="";public HashSet<string> Items=new HashSet<string>();}
class ShopConfig{public bool Economics=true;public List<string> SafeRecyclingItems=new List<string>();public Dictionary<string,ShopItem> ShopItems=new Dictionary<string,ShopItem>();public Dictionary<string,ShopCategory> ShopCategories=new Dictionary<string,ShopCategory>();}
class NativeShop{
 public bool _wipeReady=true;public ShopConfig _config=new ShopConfig();public Oxide.Plugins.Perms permission=new Oxide.Plugins.Perms();public Plugin Economics=new Plugin(),OilRigCards;public string Use="guishop.use";
 public string IsShop(BasePlayer p,string c)=>null;
 public string CheckAction(BasePlayer p,string c,string k,string a)=>_config.ShopCategories[c].Items.Contains(k)?null:"absent";
 public string GetItemDisplayName(string s,string n,string id)=>n;
 private bool ProviderMatches(Item i,ShopItem p)=>false;
 private double? ProviderConditionFactor(Item i,ShopItem p)=>null;
 METHODS
}
'''

TESTS = r'''
using System;using System.IO;using System.Collections.Generic;using System.Linq;using System.Reflection;using Newtonsoft.Json;using Newtonsoft.Json.Linq;using Oxide.Core.Plugins;
class Tests{
 static int checks;static double balance;static int deposits;static bool failDeposit;
 static BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
 static object Call(object x,string n,params object[] a)=>x.GetType().GetMethod(n,flags).Invoke(x,a);
 static void Set(object x,string n,object v)=>x.GetType().GetField(n,flags).SetValue(x,v);
 static object Get(object x,string n)=>x.GetType().GetField(n,flags).GetValue(x);
 static void Check(bool x,string n){if(!x)throw new Exception(n);checks++;}
 static object Nested(string n)=>Activator.CreateInstance(typeof(Oxide.Plugins.ShopRecycling).GetNestedType(n,BindingFlags.NonPublic),true);
 static Item Add(BasePlayer p,ShopItem r,int amount=1,ItemContainer target=null){var i=ItemManager.Create(new ItemDefinition{shortname=r.Shortname,itemid=r.ItemId},amount);i.skin=r.SkinId;if(r.AllowNativeFrequencyMetadata){i.info.Frequency=new ItemModSetFrequency();i.instanceData=new ProtoBuf.Item.InstanceData{dataInt=-1};}if(r.AllowNativeFoodMetadata){i.info.Spoiling=new ItemModFoodSpoiling();i.info.itemMods=new ItemMod[]{i.info.Spoiling};i.instanceData=new ProtoBuf.Item.InstanceData{dataFloat=48*3600};}i.MoveToContainer(target??p.inventory.containerMain);return i;}
 static void Main(string[] args){
 var catalog=JObject.Parse(File.ReadAllText(args[0]));var defaults=catalog["items"].OfType<JObject>().Where(r=>r["cleanup"].Value<bool>()).Select(r=>(string)r["shortname"]).ToList();
 var rows=catalog["items"].OfType<JObject>().Where(r=>new[]{"农牧产物","农业加工","原版茶","农业沿用试价"}.Contains((string)r["group"])).ToList();
 var player=new BasePlayer();player.inventory.containerMain.capacity=99;player.inventory.containerMain.playerOwner=player;player.inventory.containerBelt.playerOwner=player;player.inventory.containerWear.playerOwner=player;BasePlayer.activePlayerList.Add(player);
 var shop=new NativeShop();
 foreach(var row in rows){string key=(string)row["name"],category=(string)row["group"]=="原版茶"?"原版茶回收":"农业收购";
  var product=new ShopItem{Shortname=(string)row["shortname"],DisplayName=key,ItemId=row["itemid"].Value<int>(),SkinId=row["skin"].Value<ulong>(),RequireExactIdentity=row["exact_identity"].Value<bool>(),AllowNativeFoodMetadata=row["allow_native_food_metadata"]?.Value<bool>()??false,AllowCosmeticSkins=row["any_skin"].Value<bool>(),SellPrice=row["sell"].Value<double>()};
  shop._config.ShopItems[key]=product;shop._config.SafeRecyclingItems.Add(key);
  if(!shop._config.ShopCategories.ContainsKey(category))shop._config.ShopCategories[category]=new ShopCategory();shop._config.ShopCategories[category].Items.Add(key);
 }
 var p=new Oxide.Plugins.ShopRecycling();var settings=Nested("Settings");Set(settings,"Enabled",true);Set(settings,"DefaultSellShortnames",defaults);Set(p,"settings",settings);
 Oxide.Core.Interface.Oxide.DataDirectory=args[1];ConVar.Server.rootFolder=args[1];
 var gui=new Plugin{Api=(n,a)=>n=="GetRecyclingOffer"?(object)shop.GetRecyclingOffer((BasePlayer)a[0],(Item)a[1],(string)a[2],(string)a[3]):n=="GetRecyclingContainers"?new List<ItemContainer>{player.inventory.containerMain}:n=="CanRecyclingCredit"?(object)true:null};Set(p,"GUIShop",gui);
 var eco=new Plugin{Api=(n,a)=>{if(n=="Balance")return balance;if(n=="Deposit"){deposits++;if(failDeposit)return false;balance=Math.Round(balance+(double)a[1],2);return true;}if(n=="OnServerSave"){File.WriteAllText(Path.Combine(args[1],"Economics.json"),JsonConvert.SerializeObject(new{Balances=new Dictionary<string,double>{{player.UserIDString,balance}}}));}return null;}};Set(p,"Economics",eco);Call(p,"LoadDefaultMessages");Call(p,"Init");Call(p,"OnServerInitialized");
 foreach(var row in rows){string key=(string)row["name"],cat=(string)row["group"]=="原版茶"?"原版茶回收":"农业收购";var r=shop._config.ShopItems[key];var i=Add(player,r,2);
  var offer=shop.GetRecyclingOffer(player,i,key,cat);Check(offer!=null&&(double)offer["price"]==r.SellPrice,key+" canonical native identity and configured price");
  Check((int)Call(p,"CountSellable",player,key)==2,key+" bulk count follows quote");
  i.skin=1;Check(shop.GetRecyclingOffer(player,i,key,cat)==null,key+" wrong skin");
  r.AllowCosmeticSkins=true;Check(shop.GetRecyclingOffer(player,i,key,cat)==null,key+" exact guard overrides cosmetic setting");r.AllowCosmeticSkins=false;i.skin=0;
  i.info.itemid++;Check(shop.GetRecyclingOffer(player,i,key,cat)==null,key+" wrong item ID");i.info.itemid=r.ItemId;
  i.info.shortname="other";i.info.isRedirectOf=new ItemDefinition{shortname=r.Shortname};r.AllowCosmeticSkins=true;Check(shop.GetRecyclingOffer(player,i,key,cat)==null,key+" redirect is not exact native identity");i.info.isRedirectOf=null;i.info.shortname=r.Shortname;r.AllowCosmeticSkins=false;
  i.name="Plugin product";Check(shop.GetRecyclingOffer(player,i,key,cat)==null,key+" named plugin identity");i.name=null;
  i.instanceData=new object();Check(shop.GetRecyclingOffer(player,i,key,cat)==null,key+" metadata even with native skin");i.instanceData=null;
  i.blueprintTarget=r.ItemId;Check(shop.GetRecyclingOffer(player,i,key,cat)==null,key+" blueprint protected");i.blueprintTarget=0;
  shop._config.ShopCategories[cat].EnabledCategory=false;Check(shop.GetRecyclingOffer(player,i,key,cat)==null,key+" disabled category");shop._config.ShopCategories[cat].EnabledCategory=true;
  var preview=Call(p,"BuildPreview",player);Check((double)Get(preview,"Total")==0,key+" default cleanup retains agriculture");i.Remove();
 }
 Check(rows.Count(r=>(string)r["group"]=="原版茶")==33,"33 native tea variants");
 var exactKey=rows[0]["name"].Value<string>();Check(shop.RequiresSafeRecycling(exactKey),"exact product uses safe engine");shop._config.SafeRecyclingItems.Remove(exactKey);
 Check(shop.RequiresSafeRecycling(exactKey),"missing safe-list entry cannot fall back to legacy sale");var orphan=Add(player,shop._config.ShopItems[exactKey]);Check(shop.GetRecyclingOffer(player,orphan,exactKey,null)==null,"missing safe-list entry fails closed");orphan.Remove();shop._config.SafeRecyclingItems.Add(exactKey);
 var ordinary=new ShopItem{Shortname="rifle.ak",ItemId=1,DisplayName="ordinary",AllowCosmeticSkins=true,SellPrice=6};shop._config.ShopItems["ordinary"]=ordinary;shop._config.SafeRecyclingItems.Add("ordinary");shop._config.ShopCategories["农业收购"].Items.Add("ordinary");var cosmetic=Add(player,ordinary);cosmetic.skin=23;Check(shop.GetRecyclingOffer(player,cosmetic,"ordinary","农业收购")!=null,"ordinary configured gun cosmetics remain accepted");cosmetic.Remove();
 var milk=shop._config.ShopItems.Values.Single(r=>r.Shortname=="milk");var normalMilk=Add(player,milk,5);var timer=(ProtoBuf.Item.InstanceData)normalMilk.instanceData;
 Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")!=null,"native fresh milk expiry accepted");timer.refrigeratedSeconds=4*3600;timer.dataFloat=24*3600;Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")!=null,"native cold-stored milk remains sellable");
 foreach(float bad in new[]{0f,-1f,48*3600+1f,float.NaN,float.PositiveInfinity}){timer.dataFloat=bad;Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")==null,"invalid spoilage timer "+bad);}timer.dataFloat=24*3600;
 foreach(float bad in new[]{-1f,float.NaN,float.PositiveInfinity}){timer.refrigeratedSeconds=bad;Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")==null,"invalid cold-storage timer "+bad);}timer.refrigeratedSeconds=3600;
 timer.dataInt=3;Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")==null,"plugin integer metadata rejected on food");timer.dataInt=0;timer.blueprintAmount=1;Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")==null,"blueprint metadata rejected on food");timer.blueprintAmount=0;timer.subEntity=new NetworkableId{Value=5};Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")==null,"linked-entity metadata rejected on food");timer.subEntity=default(NetworkableId);
 normalMilk.instanceData=null;Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")==null,"native expiring food missing timer fails closed");normalMilk.instanceData=timer;normalMilk.info.Spoiling=null;Check(shop.GetRecyclingOffer(player,normalMilk,milk.DisplayName,"农业收购")==null,"configured metadata allowance requires actual native spoil component");normalMilk.info.Spoiling=new ItemModFoodSpoiling();
 Check(Call(p,"SellSingle",player,"农业收购",milk.DisplayName,2)==null&&normalMilk.amount==3&&balance==2&&timer.dataFloat==24*3600&&timer.refrigeratedSeconds==3600,"partial milk sale preserves original native timers");normalMilk.Remove();balance=0;deposits=0;

 var c4Row=catalog["items"].OfType<JObject>().Single(r=>(string)r["shortname"]=="explosive.timed");var c4=new ShopItem{Shortname=(string)c4Row["shortname"],ItemId=c4Row["itemid"].Value<int>(),DisplayName=(string)c4Row["name"],SellPrice=c4Row["sell"].Value<double>(),RequireExactIdentity=c4Row["exact_identity"].Value<bool>(),AllowNativeFrequencyMetadata=c4Row["allow_native_frequency_metadata"].Value<bool>()};
 shop._config.ShopItems[c4.DisplayName]=c4;shop._config.SafeRecyclingItems.Add(c4.DisplayName);shop._config.ShopCategories["战利品收购"]=new ShopCategory();shop._config.ShopCategories["战利品收购"].Items.Add(c4.DisplayName);
 var charge=Add(player,c4,4);var rf=(ProtoBuf.Item.InstanceData)charge.instanceData;
 Check((int)Call(p,"CountSellable",player,c4.DisplayName)==4,"fresh native C4 frequency metadata counted");
 foreach(int f in new[]{-1,0,1234,9999,int.MaxValue,int.MinValue}){rf.dataInt=f;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,"战利品收购")!=null,"native Int32 frequency accepted "+f);}rf.dataInt=1234;
 Check((double)Get(Call(p,"BuildPreview",player),"Total")==0,"C4 still retained by default cleanup");
 charge.name="special C4";Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"named C4 protected");charge.name=null;
 charge.skin=7;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"skinned C4 protected");charge.skin=0;
 charge.info.itemid++;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"wrong native C4 ID protected");charge.info.itemid=c4.ItemId;
 rf.blueprintTarget=1;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"C4 blueprint metadata protected");rf.blueprintTarget=0;
 rf.blueprintAmount=1;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"C4 blueprint amount protected");rf.blueprintAmount=0;
 rf.subEntity=new NetworkableId{Value=2};Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"C4 linked entities protected");rf.subEntity=default(NetworkableId);
 foreach(float f in new[]{1f,float.NaN,float.PositiveInfinity}){rf.dataFloat=f;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"C4 extra float data protected");}rf.dataFloat=0;
 rf.refrigeratedSeconds=1;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"C4 extra timer protected");rf.refrigeratedSeconds=0;
 charge.info.Frequency=null;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"C4 requires native frequency component");charge.info.Frequency=new ItemModSetFrequency();
 c4.RequireExactIdentity=false;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"frequency profile requires exact native identity");c4.RequireExactIdentity=true;
 c4.AllowNativeFoodMetadata=true;Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"conflicting metadata profiles fail closed");c4.AllowNativeFoodMetadata=false;
 c4.ItemProvider="special";Check(shop.GetRecyclingOffer(player,charge,c4.DisplayName,null)==null,"provider cannot use ordinary frequency profile");c4.ItemProvider="";
 c4.AllowNativeFrequencyMetadata=false;Check((int)Call(p,"CountSellable",player,c4.DisplayName)==0,"pre-fix C4 failure reproduced");c4.AllowNativeFrequencyMetadata=true;
 failDeposit=true;Check(Call(p,"SellSingle",player,"战利品收购",c4.DisplayName,1)!=null&&charge.amount==4&&balance==0,"C4 failed credit preserves item");failDeposit=false;
 Check(Call(p,"SellSingle",player,"战利品收购",c4.DisplayName,5)!=null&&charge.amount==4&&balance==0,"C4 insufficient stock preserves inventory");
 Check(Call(p,"SellSingle",player,"战利品收购",c4.DisplayName,1)==null&&charge.amount==3&&balance==6&&rf.dataInt==1234,"C4 partial sale credits 6 and preserves frequency");
 var protectedCharge=Add(player,c4,2);protectedCharge.name="plugin charge";Check((int)Call(p,"CountSellable",player,c4.DisplayName)==3,"C4 sell-all excludes protected stock");
 Check(Call(p,"SellSingle",player,"战利品收购",c4.DisplayName,3)==null&&charge.Destroyed&&balance==24&&!protectedCharge.Destroyed,"C4 sell-all credits 18 and leaves special C4");protectedCharge.Remove();balance=0;deposits=0;
 var tea=shop._config.ShopItems.Values.Single(r=>r.Shortname=="radiationresisttea");string teaKey=tea.DisplayName;var native=Add(player,tea,5);
 var drugs=catalog["items"].OfType<JObject>().Where(r=>(string)r["provider"]=="ZaoPills"&&(string)r["shortname"]==tea.Shortname).ToList();
 var protectedItems=new List<Item>();foreach(var d in drugs){var i=Add(player,tea,2);i.skin=d["skin"].Value<ulong>();i.name=(string)d["name"];protectedItems.Add(i);Check(shop.GetRecyclingOffer(player,i,teaKey,"原版茶回收")==null,"medicine never matches native tea");}
 var disguised=Add(player,tea,6);disguised.skin=12345;protectedItems.Add(disguised);Check(shop.GetRecyclingOffer(player,disguised,teaKey,"原版茶回收")==null,"unnamed skinned carrier protected");
 var metadata=Add(player,tea,7);metadata.instanceData=new object();protectedItems.Add(metadata);
 var named=Add(player,tea,8);named.name="Custom no-skin tea";protectedItems.Add(named);
 var other=Add(player,shop._config.ShopItems.Values.First(r=>r.Shortname=="healingtea"),9);protectedItems.Add(other);
 Check((int)Call(p,"CountSellable",player,teaKey)==5,"sell-all excludes all medicine, skins, names, metadata and other tea families");
 Check(Call(p,"SellSingle",player,"原版茶回收",teaKey,6)!=null&&native.amount==5&&balance==0&&deposits==0,"request larger than canonical native count rejects whole transaction");
 Check(Call(p,"SellSingle",player,"原版茶回收",teaKey,2)==null&&native.amount==3&&balance==4.8,"single sale deducts exact native quantity");
 int sellAll=(int)Call(p,"CountSellable",player,teaKey);Check(Call(p,"SellSingle",player,"原版茶回收",teaKey,sellAll)==null&&native.Destroyed&&balance==12,"sell-all pays only remaining native tea");
 Check(protectedItems.All(i=>!i.Destroyed)&&protectedItems.Sum(i=>i.amount)==drugs.Count*2+30,"mixed bag preserves every protected item and count");
 foreach(var i in protectedItems)i.Remove();
 var egg=shop._config.ShopItems.Values.Single(r=>r.Shortname=="egg");var eggs=Add(player,egg,100);Check(Call(p,"SellSingle",player,"农业收购",egg.DisplayName,100)==null&&eggs.Destroyed&&balance==62,"100 egg batch credits 50");
 var bone=shop._config.ShopItems.Values.Single(r=>r.Shortname=="bone.fragments");var bones=Add(player,bone,1000);Check(Call(p,"SellSingle",player,"农业收购",bone.DisplayName,1)!=null&&bones.amount==1000,"sub-cent unit sale preserves bones");Check(Call(p,"SellSingle",player,"农业收购",bone.DisplayName,1000)==null&&balance==64&&bones.Destroyed,"1000 bone batch credits 2");
 var fail=Add(player,egg,10);failDeposit=true;Check(Call(p,"SellSingle",player,"农业收购",egg.DisplayName,10)!=null&&fail.amount==10&&!fail.Destroyed&&balance==64,"failed currency deposit preserves farm products");failDeposit=false;
 shop.permission.Allow=false;Check(shop.GetRecyclingOffer(player,fail,egg.DisplayName,"农业收购")==null,"ordinary player shop permission required");shop.permission.Allow=true;
 Console.WriteLine("PASS: "+checks+" agricultural shop identity and transaction checks.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    catalog = json.loads((ROOT / 'config-templates/gui-shop/economy-v2-catalog.json').read_text())
    rows = [r for r in catalog['items'] if r['group'] in GROUPS]
    assert len(rows) == 105
    medicines = [r for r in catalog['items'] if r.get('provider') == 'ZaoPills']
    assert len(medicines) == 32
    for row in medicines:
        assert row['skin'] != 0 and row['named'] and row['provider_condition_factor']
        assert not row.get('exact_identity') and not row.get('allow_native_food_metadata')
    for row in rows:
        assert row['exact_identity'] and row['skin'] == 0 and not row['any_skin']
        assert row['disable_buy'] and not row['cleanup']
        assert row['sell'] > 0 and not row.get('provider')
    spec = importlib.util.spec_from_file_location('recycling_fixtures', ROOT / 'tools/test-shop-recycling.py')
    fixtures = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(fixtures)
    stubs = fixtures.STUBS.replace('public int itemid=>ItemManager.DefinitionId(this);', 'public int itemid;')
    stubs = stubs.replace('public int stackable=128;', 'public ItemModFoodSpoiling Spoiling;public ItemModSetFrequency Frequency;public T GetComponent<T>() where T:class=>(Spoiling as T)??(Frequency as T);public int stackable=128;')
    stubs = stubs.replace('public class Item:IDisposable{', 'public class Item:IDisposable{public class InstanceData{public int dataInt,blueprintTarget,blueprintAmount;public NetworkableId subEntity;public float dataFloat,refrigeratedSeconds;}')
    stubs = stubs.replace('public static Item Create(ItemDefinition d,int n){', 'public static Item Create(ItemDefinition d,int n){definitions[d.itemid]=d;')
    stubs += '\npublic class ItemModSetFrequency{}\n'
    source = (ROOT / 'src/third-party/gui-shop/GUIShop.cs').read_text()
    methods = '\n'.join(member(source, s) for s in (
        'private static bool RecyclingSkinMatches(', 'private static bool RecyclingMetadataMatches(', 'private bool RequiresSafeRecycling(', 'private Dictionary<string, object> GetRecyclingOffer('))
    with tempfile.TemporaryDirectory(prefix='agricultural-shop-tests-') as directory:
        work = Path(directory)
        ledger = work / 'data'
        ledger.mkdir()
        (work / 'Stubs.cs').write_text(stubs)
        (work / 'Shop.cs').write_text(SHOP.replace('METHODS', methods))
        (work / 'Tests.cs').write_text(TESTS)
        (work / 'ShopRecycling.cs').write_text((ROOT / 'src/plugins/ShopRecycling.cs').read_text())
        reference = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'Tests.csproj').write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup>'
            '<ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>' + str(reference) +
            '</HintPath></Reference></ItemGroup></Project>')
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Tests.csproj'), '--verbosity', 'quiet', '--',
                        str(ROOT / 'config-templates/gui-shop/economy-v2-catalog.json'), str(ledger)], check=True)
    # Verify the real generator is deterministic and preserves default cleanup choices.
    from economy_v2_config import prepare
    current = json.loads((ROOT / 'carbon/configs/GUIShop.json').read_text())
    prepared, cleanup = prepare(current, catalog)
    second, again = prepare(prepared, catalog)
    assert prepared == second and cleanup == again
    assert len(cleanup['DefaultSellShortnames']) == 122
    for retired in catalog.get('retired_items', []):
        for key, product in prepared['Shop - Shop List'].items():
            if product.get('Shortname') != retired['shortname']:
                continue
            assert not product['EnableBuy'] and not product['EnableSell']
            assert key not in prepared['Safe recycling item keys']
            assert all(key not in category['Items'] for category in prepared['Shop - Shop Categories'].values())
    for row in rows:
        key = row.get('shop_key', row['name'])
        product = prepared['Shop - Shop List'][key]
        assert product['RequireExactIdentity'] and product['SkinId'] == 0
        assert product['AllowNativeFoodMetadata'] == row.get('allow_native_food_metadata', False)
        if row['group'] == '原版茶':
            assert not product['AllowNativeFoodMetadata']
        assert product['EnableSell'] and not product['EnableBuy'] and not product['AllowCosmeticSkins']
        assert key in prepared['Safe recycling item keys']
        assert row['shortname'] not in cleanup['DefaultSellShortnames']
        assert product['SellQuantity'] == row['sell_quantities']
    frequencies = [r for r in catalog['items'] if r.get('allow_native_frequency_metadata')]
    assert len(frequencies) == 1 and frequencies[0]['shortname'] == 'explosive.timed'
    c4 = prepared['Shop - Shop List'][frequencies[0]['name']]
    assert c4['AllowNativeFrequencyMetadata'] and c4['RequireExactIdentity']
    assert not c4['AllowNativeFoodMetadata'] and not c4['AllowCosmeticSkins']
    assert c4['SellPrice'] == 6 and 'explosive.timed' not in cleanup['DefaultSellShortnames']
    print('PASS: configurable exact identities, only-sell categories, 122 cleanup defaults and idempotent generation.')


if __name__ == '__main__':
    main()
