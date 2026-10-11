#!/usr/bin/env python3
"""Test production reward delivery and stacking against a native-order C# fixture.

The fixture reproduces Item.MoveToContainer's native info.stackable auto-scan gate,
explicit-slot partial merges, and refusal/overflow behavior. It extracts actual
production members; it does not prove live Carbon/Harmony installation.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
ROOT = Path(__file__).resolve().parents[1]


def member(source, marker):
    start = source.index(marker)
    arrow = source.find('=>', start)
    semicolon = source.find(';', start)
    body = source.index('{', start)
    if start < arrow < semicolon < body:
        return source[start:semicolon + 1] + '\n'
    depth = 1
    end = body + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end] + '\n'


FIXTURE = r'''
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
public struct Vector3 {
 public static Vector3 up=>new Vector3(); public static Vector3 zero=>new Vector3();
 public static Vector3 operator +(Vector3 a,Vector3 b)=>a; public static Vector3 operator *(Vector3 a,float n)=>a;
}
public class Transform { public Vector3 position; }
public class BasePlayer { public Inventory inventory=new Inventory(); public Transform transform=new Transform(); }
public class Inventory { public ItemContainer containerMain=new ItemContainer{capacity=24},containerBelt=new ItemContainer{capacity=6}; }
public class ItemContainer {
 public int capacity; public List<Item> itemList=new List<Item>(); public bool RejectMoves;
 public HashSet<int> RejectSlots=new HashSet<int>();
 public Item GetSlot(int n)=>itemList.FirstOrDefault(i=>i.position==n);
}
public class ItemDefinition { public string shortname; public int itemid,stackable; public bool Condition; }
public static class ItemManager {
 public static Dictionary<string,ItemDefinition> Definitions=new Dictionary<string,ItemDefinition>();
 public static Item CreateByName(string n,int amount,ulong skin)=>new Item{info=Definitions[n],amount=amount,skin=skin,hasCondition=Definitions[n].Condition};
}
public class Item {
 public ItemDefinition info; public int amount,position; public ulong skin,uid; public uint iconImageId;
 public bool hasCondition,Removed,Dropped; public float maxCondition,condition; public string name; public ItemContainer parent;
 public static List<Item> All=new List<Item>(); public static int Moves,NativeStackEvents; public static bool DropFails;
 public Item() { uid=(ulong)All.Count+1; All.Add(this); }
 public bool IsValid()=>!Removed; public void MarkDirty(){}
 public int MaxStackable()=>ZaoPills.StackMax(this,info.stackable);
 public bool CanStack(Item other)=>ZaoPills.StackAllowed(this,other);
 public bool MoveToContainer(ItemContainer c,int pos=-1,bool allowStack=true,bool ignoreStackLimit=false,BasePlayer sourcePlayer=null,bool allowSwap=true) {
  Moves++; if(c==null||c.RejectMoves||Removed)return false;
  bool auto=pos==-1;
  // Exact native gate: automatic stacking checks the shared native definition,
  // not the per-item patched MaxStackable. captainslog has native stackable=1.
  if(auto&&allowStack&&info.stackable>1) {
   foreach(var t in c.itemList) if(t.info.itemid==info.itemid&&t.CanStack(this)&&t.amount<t.MaxStackable())pos=t.position;
  }
  if(pos==-1)pos=Enumerable.Range(0,c.capacity).Where(n=>c.GetSlot(n)==null&&!c.RejectSlots.Contains(n)).DefaultIfEmpty(-1).First();
  if(pos<0||pos>=c.capacity||c.RejectSlots.Contains(pos))return false;
  var target=c.GetSlot(pos);
  if(target!=null) {
   if(!allowStack||!target.CanStack(this)||target.amount>=target.MaxStackable())return false;
   int n=Math.Min(target.MaxStackable()-target.amount,amount); target.amount+=n; amount-=n; NativeStackEvents++;
   if(amount<=0){Remove();return true;}
   return auto?MoveToContainer(c,-1,allowStack,ignoreStackLimit,sourcePlayer,allowSwap):false;
  }
  parent?.itemList.Remove(this); parent=c;position=pos;c.itemList.Add(this);return true;
 }
 public void Remove(){parent?.itemList.Remove(this);parent=null;Removed=true;amount=0;}
 public object Drop(Vector3 p,Vector3 v){if(DropFails)return null;parent?.itemList.Remove(this);parent=null;Dropped=true;return new object();}
}
public static class Interface {
 public static object StackDecision; public static bool ThrowStack;
 public static object CallHook(string n,params object[] args){if(ThrowStack)throw new Exception("other-plugin hook failed");return StackDecision;}
}
public class ZaoPills {
 private static ZaoPills coreInstance; private bool ready=true,configValid=true,harvestAvailable=true;private bool HarvestReady=>ready&&harvestAvailable;
 private Dictionary<string,JObject> items=new Dictionary<string,JObject>();
 private JArray smokingProfiles=new JArray();
 private IEnumerable<JObject> Rows(string table)=>table=="smoking_profiles"?smokingProfiles.OfType<JObject>():Enumerable.Empty<JObject>();
 private Dictionary<string,string> customBindings=new Dictionary<string,string>(); private Dictionary<string,uint> iconCrcs=new Dictionary<string,uint>();
 private JObject Settings=new JObject{["tool_max_condition"]=100}; private int Errors;
 private static string S(JToken row,string k)=>row[k]?.ToString()??"";
 private static int I(JToken row,string k,int fallback=0)=>row[k]==null?fallback:int.Parse(row[k].ToString(),CultureInfo.InvariantCulture);
 private static float F(JToken row,string k,float fallback=0)=>row[k]==null?fallback:float.Parse(row[k].ToString(Newtonsoft.Json.Formatting.None),CultureInfo.InvariantCulture);
 private static ulong Skin(JObject row)=>ulong.Parse(S(row,"skin_id"),CultureInfo.InvariantCulture);
 private static string Binding(string n,ulong skin)=>n+":"+skin.ToString(CultureInfo.InvariantCulture);
 private void PrintError(string msg){Errors++;}
 public static int StackMax(Item item,int native){CoreMaxStackPostfix(item,ref native);return native;}
 public static bool StackAllowed(Item a,Item b){bool result=false;if(!CoreCanStackPrefix(a,b,ref result))return result;return a!=b&&a.IsValid()&&b.IsValid()&&a.info==b.info&&b.info.stackable>1&&a.skin==b.skin;}
'''
TESTS = r'''
 private static void Require(bool good,string why){if(!good)throw new Exception(why);}
 private void Reset(){Item.All.Clear();Item.Moves=Item.NativeStackEvents=0;Item.DropFails=false;Interface.StackDecision=null;Interface.ThrowStack=false;Errors=0;}
 private Item Put(ItemContainer c,string id,int n){var item=CreateCustom(id,n);item.parent=c;item.position=Enumerable.Range(0,c.capacity).First(i=>c.GetSlot(i)==null);c.itemList.Add(item);return item;}
 private int Total(string id)=>Item.All.Where(i=>!i.Removed&&ItemId(i)==id).Sum(i=>i.amount);
 private int Dropped(string id)=>Item.All.Where(i=>!i.Removed&&i.Dropped&&ItemId(i)==id).Sum(i=>i.amount);
 private void Test(string path){
  var cfg=JObject.Parse(System.IO.File.ReadAllText(path));
  smokingProfiles=(JArray)cfg["smoking_profiles"]??new JArray();
  foreach(var row in ((JArray)cfg["items"]).OfType<JObject>()){
   string id=S(row,"item_id"),native=S(row,"native_shortname");items[id]=row;
   if(S(row,"identity_kind")=="custom")customBindings[Binding(native,Skin(row))]=id;
   if(!ItemManager.Definitions.ContainsKey(native))ItemManager.Definitions[native]=new ItemDefinition{shortname=native,itemid=ItemManager.Definitions.Count+1,stackable=native=="captainslog"||native=="map"||native=="knife.combat"||native=="horse.shoes.basic"?1:10,Condition=native=="knife.combat"||native=="horse.shoes.basic"};
  }
  coreInstance=this;
  iconCrcs[S(items["mineral_powder"],"icon_key")]=1234;
  var meteor=CreateMeteorPowder(16);Require(meteor!=null&&ItemId(meteor)=="mineral_powder"&&meteor.name==S(items["mineral_powder"],"display_name")&&meteor.iconImageId==1234&&meteor.amount==16,"meteor factory returns genuine medicine identity and icon");
  Require(CreateMeteorPowder(0)==null&&CreateMeteorPowder(-1)==null&&CreateMeteorPowder(MeteorPowderStackLimit()+1)==null,"meteor factory rejects invalid or oversized amounts");
  harvestAvailable=false;Require(MeteorPowderStackLimit()==0&&CreateMeteorPowder(1)==null,"harvest shutdown closes meteor API");harvestAvailable=true;
  ready=false;Require(CreateMeteorPowder(1)==null,"plugin shutdown closes meteor API");ready=true;configValid=false;Require(CreateMeteorPowder(1)==null,"invalid config closes meteor API");configValid=true;
  Console.WriteLine("PASS meteor powder API identity, icons, limits and readiness gates");

  // Every formal stackable custom item, not just plant bases, must consolidate.
  foreach(var row in items.Values.Where(r=>S(r,"identity_kind")=="custom"&&I(r,"stack_limit")>1)){
   Reset();var p=new BasePlayer();string id=S(row,"item_id");var existing=Put(p.inventory.containerMain,id,10);
   GiveReward(p,id,3);Require(existing.amount==13&&p.inventory.containerMain.itemList.Count==1&&Total(id)==13&&Item.NativeStackEvents==1,"existing formal reward did not consolidate: "+id);
  }
  Console.WriteLine("PASS every formal stackable custom identity consolidates into existing stack via native events");
  Reset();var player=new BasePlayer();player.inventory.containerMain.capacity=2;player.inventory.containerBelt.capacity=0;
  var a=Put(player.inventory.containerMain,"plant_base.q3",1998);var b=Put(player.inventory.containerMain,"plant_base.q3",1997);
  GiveReward(player,"plant_base.q3",5);Require(a.amount==2000&&b.amount==2000&&Dropped("plant_base.q3")==0&&Total("plant_base.q3")==4000,"full main inventory with merge room dropped/split reward");
  Console.WriteLine("PASS full main inventory, two existing stacks filled to 2000");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=0;var belt=Put(player.inventory.containerBelt,"plant_base.q4",20);
  GiveReward(player,"plant_base.q4",2);Require(belt.amount==22&&player.inventory.containerBelt.itemList.Count==1&&Dropped("plant_base.q4")==0,"belt fallback did not merge");
  Console.WriteLine("PASS belt fallback merges existing same-quality stack");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=1;player.inventory.containerBelt.capacity=1;
  a=Put(player.inventory.containerMain,"plant_base.q3",1998);b=Put(player.inventory.containerBelt,"plant_base.q3",1999);
  GiveReward(player,"plant_base.q3",8);Require(a.amount==2000&&b.amount==2000&&Dropped("plant_base.q3")==5&&Total("plant_base.q3")==4005,"partial main/belt merge changed total or dropped original amount");
  Console.WriteLine("PASS partial main and belt merges drop only 5 remaining from reward of 8");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=2;player.inventory.containerBelt.capacity=0;
  a=Put(player.inventory.containerMain,"plant_base.q2",11);b=ItemManager.CreateByName("captainslog",1,0);b.parent=player.inventory.containerMain;b.position=1;player.inventory.containerMain.itemList.Add(b);
  GiveReward(player,"plant_base.q3",3);Require(a.amount==11&&b.amount==1&&Dropped("plant_base.q3")==3&&Total("plant_base.q3")==3,"cross-quality or native-carrier mixed");
  Console.WriteLine("PASS different quality and unskinned native carrier cannot merge");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=1;player.inventory.containerBelt.capacity=0;
  a=ItemManager.CreateByName("captainslog",7,123456);a.parent=player.inventory.containerMain;a.position=0;player.inventory.containerMain.itemList.Add(a);
  GiveReward(player,"plant_base.q3",3);Require(a.amount==7&&Dropped("plant_base.q3")==3&&Total("plant_base.q3")==3,"unknown carrier skin mistaken for formal identity");
  Console.WriteLine("PASS unknown carrier skin remains distinct from formal mod identity");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=2;player.inventory.containerBelt.capacity=0;
  a=Put(player.inventory.containerMain,"ordinary_heart",7);b=Put(player.inventory.containerMain,"strong_heart",9);
  GiveReward(player,"bio_concentrate",3);Require(a.amount==7&&b.amount==9&&Dropped("bio_concentrate")==3,"different blood-carrier identities mixed");
  Console.WriteLine("PASS different mod identities sharing a carrier cannot merge");
  Reset();player=new BasePlayer();a=Put(player.inventory.containerMain,"cat_claw",1);a.condition=37;
  GiveReward(player,"cat_claw",2);Require(a.amount==1&&a.condition==37&&player.inventory.containerMain.itemList.Count==3&&Total("cat_claw")==3,"condition tool stacked or repaired");
  Console.WriteLine("PASS tools remain separate with original durability untouched");
  Reset();player=new BasePlayer();a=Put(player.inventory.containerMain,"huazi.q4",1);a.condition=87.5f;
  Require(a.MaxStackable()==1,"opened cigarette retained full-stack limit");
  GiveReward(player,"huazi.q4",3);
  Require(a.amount==1&&a.condition==87.5f&&player.inventory.containerMain.itemList.Count==2&&Total("huazi.q4")==4,"reward repaired or merged into opened cigarette");
  var unopened=player.inventory.containerMain.itemList.Single(i=>i!=a);
  Require(unopened.amount==3&&unopened.condition==100f&&unopened.maxCondition==100f&&unopened.MaxStackable()==2000,"new cigarettes missing full durability or configured stacking");
  Require(!a.CanStack(unopened),"opened cigarette could merge into full stack");
  Console.WriteLine("PASS untouched cigarettes stack; opened cigarettes keep their condition and remain separate");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=1;player.inventory.containerBelt.capacity=0;
  a=Put(player.inventory.containerMain,"plant_base.q3",15);Interface.StackDecision=false;GiveReward(player,"plant_base.q3",3);
  Require(a.amount==15&&Dropped("plant_base.q3")==3&&Total("plant_base.q3")==18,"another plugin stack refusal bypassed");
  Reset();player=new BasePlayer();a=Put(player.inventory.containerMain,"plant_base.q2",2);b=CreateCustom("plant_base.q3",2);Interface.StackDecision=true;
  Require(!a.CanStack(b),"other plugin true overrode exact quality identity");
  Console.WriteLine("PASS other plugin false is respected; true cannot permit cross-quality merge");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=1;player.inventory.containerBelt.capacity=0;
  a=Put(player.inventory.containerMain,"plant_base.q3",15);Interface.ThrowStack=true;GiveReward(player,"plant_base.q3",3);
  Require(a.amount==15&&Dropped("plant_base.q3")==3,"failed stack hook bypassed protection");
  Console.WriteLine("PASS failing stack hook refuses merge without losing reward");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=1;player.inventory.containerBelt.capacity=0;
  a=Put(player.inventory.containerMain,"plant_base.q3",15);player.inventory.containerMain.RejectSlots.Add(0);GiveReward(player,"plant_base.q3",3);
  Require(a.amount==15&&Dropped("plant_base.q3")==3&&Total("plant_base.q3")==18,"native move restriction bypassed");
  Reset();player=new BasePlayer();player.inventory.containerMain.RejectMoves=player.inventory.containerBelt.RejectMoves=true;
  GiveReward(player,"plant_base.q3",2003);Require(Total("plant_base.q3")==2003&&Dropped("plant_base.q3")==2003&&player.inventory.containerMain.itemList.Count==0,"all rejects duplicated/lost chunks");
  Require(Item.All.Where(i=>!i.Removed).All(i=>i.amount<=2000),"formal limit exceeded");
  Console.WriteLine("PASS native slot refusal and all-container refusal conserve chunked drops");
  Reset();player=new BasePlayer();player.inventory.containerMain.capacity=1;player.inventory.containerBelt.capacity=0;
  a=Put(player.inventory.containerMain,"plant_base.q4",1999);Item.DropFails=true;GiveReward(player,"plant_base.q4",3);
  Require(a.amount==2000&&Total("plant_base.q4")==2002&&Item.All.Any(i=>i.parent==null&&!i.Removed&&i.amount==2)&&Errors==1,"failed drop deleted or recreated actual remainder");
  Console.WriteLine("PASS failed drop retains actual remaining item for recovery");
  Require(ItemManager.Definitions["captainslog"].stackable==1&&ItemManager.Definitions["map"].stackable==1,"global native definitions were mutated");
  Console.WriteLine("PASS native carrier definitions remain unchanged");
 }
 public static void Main(string[] args){new ZaoPills().Test(args[0]);}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT/'src/zao-pills/ZaoPills.Core.cs').read_text()
    code = FIXTURE
    for marker in ('private static void CoreMaxStackPostfix(', 'private static bool CoreCanStackPrefix(',
                   'private string ItemId(', 'private Item CreateMeteorPowder(', 'private Item CreateCustom(',
                   'private void GiveReward(', 'private bool RewardMoveToContainer('):
        code += member(source, marker)
    for marker in ('private int MeteorPowderStackLimit(', 'private bool IsCustom(', 'private bool Matches(', 'private int StackLimit('):
        start = source.index(marker)
        code += source[start:source.index('\n', start)] + '\n'
    smoking = (ROOT/'src/zao-pills/ZaoPills.Smoking.cs').read_text()
    for marker in ('private JObject SmokingProfile(string ', 'private JObject SmokingProfile(Item ',
                   'private bool IsSmokingItem(', 'private int SmokingPuffsLeft(',
                   'private bool SmokingUnused(', 'private int SmokingStackLimit(',
                   'private bool SmokingCanStack(', 'private void InitializeSmokingItem('):
        code += member(smoking, marker)
    with tempfile.TemporaryDirectory(prefix='zao-rewards-') as name:
        work = Path(name)
        (work/'Program.cs').write_text(code + TESTS)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'tests.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work/'tests.csproj'), '--verbosity', 'quiet', '--', str(ROOT/'config-templates/zao-pills/ZaoPills.json')], check=True)


if __name__ == '__main__':
    main()
