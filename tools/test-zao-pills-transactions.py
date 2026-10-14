#!/usr/bin/env python3
"""Run production crafting member code against a small deterministic inventory fixture.

Does not boot Rust or load a plugin. Extracts the actual C# transaction functions,
so conservation/rollback tests do not duplicate their implementation in Python.
The fixture models inventory rejection; it does not prove in-game UI/Carbon hooks.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile
ROOT = Path(__file__).resolve().parents[1]


def members(source):
    start = source.index('private List<JObject> CraftInputs(')
    return source[start:source.index('private string CraftFamilyTitle(', start)]


FIXTURE = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
public struct Vector3 { public static Vector3 zero => new Vector3(); }
public class ItemContainer {
 public List<Item> itemList = new List<Item>(); public int capacity; public Vector3 dropPosition;
 public Item GetSlot(int pos) => itemList.FirstOrDefault(i=>i.position==pos);
 public void MarkDirty() { }
}
public class Item {
 public string Id; public string Metadata="same"; public int amount; public ItemContainer parent; public int position; public bool Removed;
 public static List<Item> All=new List<Item>(); public static int FailInsertAt=-1, Inserts;
 public Item(string id,int n) { Id=id; amount=n; All.Add(this); }
 public int MaxStackable()=> Program.Limits[Id];
 public bool CanStack(Item other)=> !Removed && !other.Removed && Id==other.Id && Metadata==other.Metadata && MaxStackable()>1;
 public Item SplitItem(int n) { if(n<=0 || n>=amount) return null; amount-=n; return new Item(Id,n){ Metadata=Metadata }; }
 public void RemoveFromContainer() { parent?.itemList.Remove(this); parent=null; }
 public bool MoveToContainer(ItemContainer c,int pos=-1,bool allowStack=true,bool ignoreStackLimit=false,object player=null,bool allowSwap=true) {
  Inserts++; if(Inserts==FailInsertAt) return false;
  if(pos<0) pos=Enumerable.Range(0,c.capacity).Where(n=>c.GetSlot(n)==null).DefaultIfEmpty(-1).First();
  if(pos<0 || pos>=c.capacity || c.GetSlot(pos)!=null) return false;
  RemoveFromContainer(); parent=c; position=pos; c.itemList.Add(this); return true;
 }
 public void Remove() { RemoveFromContainer(); Removed=true; amount=0; }
 public void MarkDirty() { }
 public void MigrateItemOwnership(Item target,int n) { }
 public object Drop(Vector3 pos,Vector3 velocity) { RemoveFromContainer(); return new object(); }
}
public class Inventory { public ItemContainer containerMain=new ItemContainer{capacity=20}, containerBelt=new ItemContainer{capacity=6}; }
public class BasePlayer { public Inventory inventory=new Inventory(); }
public class MixingTable { public ItemContainer inventory=new ItemContainer{capacity=6}; }
public class Program {
 public static Dictionary<string,int> Limits=new Dictionary<string,int> { ["base.q1"]=2000,["base.q4"]=2000,["powder"]=2000,["heart"]=2000,["drug"]=2000,["knife"]=1,["junk"]=2000,["mushroom"]=1000,["metal.fragments"]=1000,["cloth"]=10000,["bio"]=2000,["catalyst"]=2000,["huazi.q4"]=2000,["sodium_nitrite"]=2000,["broken_glass"]=2000,["metal.refined"]=100,["durability.q4"]=2000 };
 private JArray inputs=new JArray();
 private bool durabilityReady=true;
 private bool sleepBagReady=true;
 private bool IsSleepBagItem(string id)=>id.StartsWith("sleep_bag.");
 private bool IsDurabilityItem(string id)=>id=="durability.q4";
 private bool smokingReady=true;
 private bool RespawnReady=true;
 private JObject RespawnProfile(string id)=>id=="sodium_nitrite"||id=="broken_glass"?new JObject():null;
 private JObject SmokingProfile(string id)=>id=="huazi.q4"?new JObject():null;
 private static string S(JToken r,string k)=>r[k]?.ToString()??"";
 private static int I(JToken r,string k)=>int.Parse(S(r,k));
 private IEnumerable<JObject> Rows(string table)=>inputs.OfType<JObject>();
 private bool Matches(Item i,string id)=>i.Id==id;
 private string ItemId(Item i)=>i.Id;
 private int StackLimit(string id)=>id=="mushroom"?10:Limits[id];
 private Item CreateCustom(string id,int n)=>new Item(id,n);
 private void Notice(BasePlayer p,string message) { }
 private void PrintWarning(string message) { throw new Exception("Rollback attempted unsafe drop: "+message); }
'''
TESTS = r'''
 public static void Require(bool good,string msg) { if(!good) throw new Exception(msg); }
 private static Item Put(ItemContainer c,string id,int n,string metadata="same") {
  var item=new Item(id,n){Metadata=metadata}; Require(item.MoveToContainer(c),"fixture full"); return item;
 }
 private JObject Recipe(string output,params object[] pairs) {
  inputs.Clear(); for(int n=0;n<pairs.Length;n+=2) inputs.Add(new JObject { ["recipe_id"]="test", ["input_item_id"]=(string)pairs[n], ["amount"]=(int)pairs[n+1] });
  return new JObject { ["recipe_id"]="test", ["output_item_id"]=output,["output_count"]=1 };
 }
 private static void Reset() { Item.All.Clear(); Item.FailInsertAt=-1; Item.Inserts=0; }
 private static int Total(string id)=>Item.All.Where(i=>!i.Removed&&i.Id==id).Sum(i=>i.amount);
 private void Test() {
  Reset(); var p=new BasePlayer(); var t=new MixingTable(); var r=Recipe("drug","base.q1",2,"powder",2);
  Put(p.inventory.containerMain,"base.q1",8); Put(p.inventory.containerMain,"powder",8); Put(t.inventory,"base.q1",1);
  CraftFill(p,t,r,false); Require(CraftCount(t.inventory.itemList,"base.q1")==2,"existing base counted"); Require(CraftCount(t.inventory.itemList,"powder")==2,"filled powder");
  Require(Total("base.q1")==9&&Total("powder")==8,"fill conserved");
  CraftMake(p,t,r,false); Require(Total("base.q1")==7&&Total("powder")==6&&Total("drug")==1,"paid once and emitted once");
  Console.WriteLine("PASS existing inputs, fill and synth conservation");
  Reset(); p=new BasePlayer(); t=new MixingTable(); r=Recipe("drug","base.q1",2,"powder",2);
  Put(p.inventory.containerMain,"base.q1",1); Put(p.inventory.containerMain,"base.q1",1); Put(p.inventory.containerMain,"powder",2);
  CraftFill(p,t,r,false); Require(Total("base.q1")==2&&CraftCount(t.inventory.itemList,"base.q1")==2,"multi-source fill joins actual parts");
  Console.WriteLine("PASS fill multiple source stacks");
  Reset(); p=new BasePlayer(); t=new MixingTable(); r=Recipe("drug","base.q1",2,"powder",2);
  Put(p.inventory.containerMain,"base.q1",8); Put(p.inventory.containerMain,"powder",8);
  Item.FailInsertAt=Item.Inserts+2; bool failed=false; try { CraftFill(p,t,r,false); } catch {failed=true;}
  Require(failed && t.inventory.itemList.Count==0,"fill rejection reverted output"); Require(Total("base.q1")==8&&Total("powder")==8,"fill rejection no loss/dup");
  Require(CraftCount(p.inventory.containerMain.itemList,"base.q1")==8&&CraftCount(p.inventory.containerMain.itemList,"powder")==8,"fill returned to backpack");
  Console.WriteLine("PASS rejection on second fill insertion rolls first back");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=2; r=Recipe("drug","base.q1",2,"powder",2);
  Put(t.inventory,"base.q1",2); Put(t.inventory,"powder",2); CraftMake(p,t,r,false);
  Require(Total("drug")==1&&Total("base.q1")==0&&Total("powder")==0,"consumption frees output slot");
  Console.WriteLine("PASS capacity simulated after consumption");
  Reset(); p=new BasePlayer(); t=new MixingTable(); r=Recipe("drug","base.q1",2,"powder",2);
  Put(t.inventory,"base.q4",2); Put(t.inventory,"powder",2); CraftMake(p,t,r,false); Require(Total("drug")==0&&Total("base.q4")==2,"high grade cannot substitute");
  Console.WriteLine("PASS exact quality matching");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=3; r=Recipe("drug","base.q1",2,"powder",2);
  Limits["drug"]=2; Put(t.inventory,"base.q1",20); Put(t.inventory,"powder",20); Put(t.inventory,"drug",1); CraftMake(p,t,r,true);
  Require(Total("drug")==2&&Total("base.q1")==18&&Total("powder")==18,"max craft limited by physical output capacity");
  Console.WriteLine("PASS max output space bound"); Limits["drug"]=2000;
  Reset(); p=new BasePlayer(); t=new MixingTable(); r=Recipe("knife","base.q1",2,"powder",2);
  Put(t.inventory,"base.q1",4); Put(t.inventory,"powder",4); Item.FailInsertAt=Item.Inserts+2; failed=false;
  try { CraftMake(p,t,r,true); } catch {failed=true;}
  Require(failed&&Total("knife")==0&&Total("base.q1")==4&&Total("powder")==4,"second output reject restores real inputs");
  Require(t.inventory.itemList.Count==2,"no detached paid materials after rollback");
  Console.WriteLine("PASS multi-output rejection atomic rollback");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=2; r=Recipe("drug","base.q1",2,"powder",2);
  Put(p.inventory.containerMain,"base.q1",8000); Put(p.inventory.containerMain,"powder",8000); CraftFill(p,t,r,true);
  Require(CraftCount(t.inventory.itemList,"base.q1")==2000&&CraftCount(t.inventory.itemList,"powder")==2000,"max fill takes physical feasible batch");
  Require(Total("base.q1")==8000&&Total("powder")==8000,"max fill conserved huge backpack stacks");
  Console.WriteLine("PASS max fill finds feasible amount instead of all-or-nothing failure");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=1; r=Recipe("drug","base.q1",2,"powder",2);
  Put(t.inventory,"junk",1); Put(p.inventory.containerMain,"base.q1",2); Put(p.inventory.containerMain,"powder",2); CraftFill(p,t,r,true);
  Require(Total("base.q1")==2&&Total("powder")==2&&t.inventory.itemList.Count==1,"full station no mutation");
  Console.WriteLine("PASS full station no material loss");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=2; r=Recipe("drug","base.q1",2,"mushroom",2);
  Put(p.inventory.containerMain,"base.q1",1000); Put(p.inventory.containerMain,"mushroom",1000); CraftFill(p,t,r,true);
  Require(CraftCount(t.inventory.itemList,"mushroom")==1000&&CraftCount(t.inventory.itemList,"base.q1")==1000,"native ingredient follows runtime stack manager, not table reference");
  Require(Total("mushroom")==1000&&Total("base.q1")==1000,"native ingredient max fill conserved");
  Console.WriteLine("PASS native ingredient uses current server stack limit");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=4; r=Recipe("knife","metal.fragments",25,"powder",4);
  var originals=new List<Item> {Put(p.inventory.containerMain,"metal.fragments",1000),Put(p.inventory.containerMain,"metal.fragments",1000),Put(p.inventory.containerMain,"metal.fragments",1000)};
  Put(p.inventory.containerMain,"powder",480); CraftFill(p,t,r,true);
  Require(CraftCount(t.inventory.itemList,"metal.fragments")==3000&&t.inventory.itemList.Count(i=>i.Id=="metal.fragments")==3,"same native ID gets three distinct physical stacks");
  Require(originals.All(i=>i.parent==t.inventory)&&originals.Select(i=>i.position).Distinct().Count()==3,"original stacks allocated once each");
  Require(Total("metal.fragments")==3000&&Total("powder")==480&&Item.All.All(i=>i.Removed||i.parent!=null),"no reserved stack left detached after success");
  Console.WriteLine("PASS same native ID multiple full physical input stacks");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=4; r=Recipe("knife","metal.fragments",25,"powder",4);
  originals=new List<Item> {Put(p.inventory.containerMain,"metal.fragments",1000),Put(p.inventory.containerMain,"metal.fragments",1000),Put(p.inventory.containerMain,"metal.fragments",1000)};
  Put(p.inventory.containerMain,"powder",480); Item.FailInsertAt=Item.Inserts+4; failed=false;
  try {CraftFill(p,t,r,true);} catch {failed=true;}
  Require(failed&&t.inventory.itemList.Count==0,"later material rejection clears all three earlier native stack placements");
  Require(CraftCount(p.inventory.containerMain.itemList,"metal.fragments")==3000&&CraftCount(p.inventory.containerMain.itemList,"powder")==480,"failed multi-slot fill returned all original materials");
  Require(originals.All(i=>i.parent==p.inventory.containerMain)&&Item.All.All(i=>i.Removed||i.parent!=null),"failed multi-slot fill preserves original stacks and no detached paid items");
  Console.WriteLine("PASS later insertion rejection rolls back multiple same native input stacks");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=5;
  r=Recipe("huazi.q4","cloth",5000,"base.q4",12,"bio",8,"heart",1,"catalyst",1);
  Put(p.inventory.containerMain,"cloth",5000); Put(p.inventory.containerMain,"base.q4",12); Put(p.inventory.containerMain,"bio",8); Put(p.inventory.containerMain,"heart",1); Put(p.inventory.containerMain,"catalyst",1);
  smokingReady=false; CraftFill(p,t,r,false);
  Require(t.inventory.itemList.Count==0&&Total("cloth")==5000&&Total("heart")==1,"disabled smoking module moved or consumed ingredients");
  smokingReady=true; Limits["cloth"]=1000; CraftFill(p,t,r,false);
  Require(t.inventory.itemList.Count==0&&Total("cloth")==5000&&Total("catalyst")==1,"insufficient native cloth stack capacity moved ingredients");
  Limits["cloth"]=10000; CraftFill(p,t,r,false);
  Require(t.inventory.itemList.Count==5&&CraftCount(t.inventory.itemList,"cloth")==5000,"pure cigarette five ingredient types did not fit five-slot station");
  smokingReady=false; CraftMake(p,t,r,false);
  Require(Total("huazi.q4")==0&&Total("cloth")==5000&&Total("heart")==1,"disabled smoking module charged a cigarette recipe");
  smokingReady=true; CraftMake(p,t,r,false);
  Require(Total("huazi.q4")==1&&Total("cloth")==0&&Total("base.q4")==0&&Total("bio")==0&&Total("heart")==0&&Total("catalyst")==0,"pure cigarette recipe did not consume exactly all five costs once");
  Console.WriteLine("PASS pure cigarette: module readiness, actual cloth capacity, five-slot filling and exact debit/output");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=2;
  r=Recipe("sodium_nitrite","base.q1",1,"powder",2);
  Put(p.inventory.containerMain,"base.q1",1); Put(p.inventory.containerMain,"powder",2);
  RespawnReady=false; CraftFill(p,t,r,false);
  Require(t.inventory.itemList.Count==0&&Total("base.q1")==1&&Total("powder")==2,"unready sodium moved ingredients");
  RespawnReady=true; CraftFill(p,t,r,false);
  Require(t.inventory.itemList.Count==2,"sodium did not fit a two-slot station");
  RespawnReady=false; CraftMake(p,t,r,false);
  Require(Total("sodium_nitrite")==0&&Total("base.q1")==1&&Total("powder")==2,"unready sodium charged inputs");
  RespawnReady=true; CraftMake(p,t,r,false);
  Require(Total("sodium_nitrite")==1&&Total("base.q1")==0&&Total("powder")==0,"sodium recipe wrong debit/output");
  Reset(); p=new BasePlayer(); t=new MixingTable(); Put(t.inventory,"base.q4",1); Put(t.inventory,"powder",2);
  CraftMake(p,t,r,false);
  Require(Total("sodium_nitrite")==0&&Total("base.q4")==1&&Total("powder")==2,"higher-grade base substituted for sodium recipe");
  Console.WriteLine("PASS sodium: readiness gates, two-slot fill, exact one-plus-two cost and grade exclusion");
  Reset(); p=new BasePlayer(); t=new MixingTable(); t.inventory.capacity=2;
  r=Recipe("broken_glass","base.q1",2,"powder",2);
  Put(p.inventory.containerMain,"base.q1",6); Put(p.inventory.containerMain,"powder",6);
  RespawnReady=false; CraftFill(p,t,r,true); Require(t.inventory.itemList.Count==0,"unready glass moved ingredients");
  RespawnReady=true; CraftFill(p,t,r,true); Require(t.inventory.itemList.Count==2&&Total("base.q1")==6&&Total("powder")==6,"glass max fill lost materials or exceeded two slots");
  RespawnReady=false; CraftMake(p,t,r,true); Require(Total("broken_glass")==0&&Total("base.q1")==6,"unready glass charged inputs");
  RespawnReady=true; CraftMake(p,t,r,true); Require(Total("broken_glass")==3&&Total("base.q1")==0&&Total("powder")==0,"glass batch did not debit 2/2 once per output");
  Reset(); p=new BasePlayer(); t=new MixingTable(); Put(t.inventory,"base.q4",2); Put(t.inventory,"powder",2);CraftMake(p,t,r,false);
  Require(Total("broken_glass")==0&&Total("base.q4")==2,"glass accepted higher grade");
  Console.WriteLine("PASS glass: readiness, two-slot max fill/craft, exact two-plus-two cost and grade exclusion");
 }
 private void TestDurability() {
  foreach(int stack in new[]{100,1000}) {
   Reset(); Limits["metal.refined"]=stack; var p=new BasePlayer();p.inventory.containerMain.capacity=40;var t=new MixingTable(); t.inventory.capacity=5;
   var r=Recipe("durability.q4","base.q4",16,"powder",16,"metal.refined",200,"catalyst",1);
   Put(p.inventory.containerMain,"base.q4",160);Put(p.inventory.containerMain,"powder",160);Put(p.inventory.containerMain,"catalyst",10);
   for(int n=0;n<2000/stack;n++) Put(p.inventory.containerMain,"metal.refined",stack);
   durabilityReady=false;CraftFill(p,t,r,true);Require(t.inventory.itemList.Count==0,"unready durability moved inputs");
   durabilityReady=true;CraftFill(p,t,r,true);
   int feasible=stack==100?1:10;
   Require(CraftCount(t.inventory.itemList,"metal.refined")==200*feasible,"actual HQM stack limit not respected");
   Require(t.inventory.itemList.Count==5,"HQM split batch should fit exactly five physical stacks");
   durabilityReady=false;CraftMake(p,t,r,true);Require(Total("durability.q4")==0&&Total("metal.refined")==2000,"unready durability consumed inputs");
   durabilityReady=true;CraftMake(p,t,r,true);Require(Total("durability.q4")==feasible&&Total("metal.refined")==2000-200*feasible&&Total("catalyst")==10-feasible,"durability batch wrong exact debit or output");
  }
  Console.WriteLine("PASS durability: unready safeguards, HQM100/1000 actual stacks, five-slot batch capacity and exact debit/output");
 }
 private void TestSleepBags() {
  for(int q=1;q<=4;q++) {
   string id="sleep_bag.q"+q,basis="base.q"+q;Limits[id]=2000;Limits[basis]=2000;
   int baseCost=new[]{2,2,4,6}[q-1],bioCost=new[]{1,1,1,2}[q-1];
   Reset();var p=new BasePlayer();var t=new MixingTable();t.inventory.capacity=5;
   var r=Recipe(id,basis,baseCost,"bio",bioCost);
   Put(p.inventory.containerMain,basis,baseCost*3);Put(p.inventory.containerMain,"bio",bioCost*3);
   sleepBagReady=false;CraftFill(p,t,r,true);Require(t.inventory.itemList.Count==0,"unready menghan moved materials");
   sleepBagReady=true;CraftFill(p,t,r,true);Require(t.inventory.itemList.Count==2,"menghan batch requires two material slots");
   sleepBagReady=false;CraftMake(p,t,r,true);Require(Total(id)==0&&Total(basis)==baseCost*3&&Total("bio")==bioCost*3,"unready menghan debited materials");
   sleepBagReady=true;CraftMake(p,t,r,true);Require(Total(id)==3&&Total(basis)==0&&Total("bio")==0,"menghan exact batch debit/output");
   Reset();p=new BasePlayer();t=new MixingTable();Put(t.inventory,basis,baseCost);Put(t.inventory,"bio",bioCost);
   Item.FailInsertAt=Item.Inserts+1;bool failed=false;try{CraftMake(p,t,r,false);}catch{failed=true;}
   Require(failed&&Total(id)==0&&Total(basis)==baseCost&&Total("bio")==bioCost,"menghan failed output returns all inputs");
   Reset();p=new BasePlayer();t=new MixingTable();string wrong=q==4?"base.q1":"base.q4";Put(t.inventory,wrong,baseCost);Put(t.inventory,"bio",bioCost);
   CraftMake(p,t,r,false);Require(Total(id)==0&&Total(wrong)==baseCost&&Total("bio")==bioCost,"menghan quality mismatch must not debit");
  }
  Console.WriteLine("PASS menghan: all four costs, two input slots, module failure, exact batch output, rollback and grade exclusion");
 }
 public static void Main() { var p=new Program(); p.Test(); p.TestDurability(); p.TestSleepBags(); }
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    args=parser.parse_args()
    source=(ROOT/'src/zao-pills/ZaoPills.Crafting.cs').read_text()
    with tempfile.TemporaryDirectory(prefix='zao-transactions-') as name:
        work=Path(name)
        (work/'Program.cs').write_text(FIXTURE+members(source)+TESTS)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'tests.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'tests.csproj'),'--verbosity','quiet'],check=True)


if __name__=='__main__':
    main()
