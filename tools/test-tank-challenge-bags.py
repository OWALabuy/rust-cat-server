#!/usr/bin/env python3
"""Run the actual guarded corpse-to-bag conversion against transfer failure doubles."""
import argparse, runpy, subprocess, tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
member=runpy.run_path(str(ROOT/'tools/test-tank-challenge-state.py'))['member']
STUBS=r'''
using System;using System.Linq;using System.Collections.Generic;
class BaseEntity{public bool IsDestroyed;public List<BaseEntity>children=new();}
class Item{public int amount=10;public ItemContainer parent;}
class ItemContainer{public BaseEntity entityOwner;public List<Item> itemList=new();}
class DroppedItemContainer:BaseEntity{}
class NPCPlayerCorpse:BaseEntity{
 public ItemContainer[] containers;public bool blockBagDrop,Open;public dynamic net=new {ID=123};public int Drops;public Action Drop;
 public bool IsOpen()=>Open;public void DropItems(){Drops++;Drop();}public void Kill(){IsDestroyed=true;}
}
class Timer{public int Calls;public void Once(float seconds,Action action){Calls++;}}
class Program{
 class Claim{public bool Filled=true;public List<ulong> Members=new(){1,2};}
 class ClaimStore{}class RecordJournal{}ClaimStore claimStore=new();RecordJournal claimJournal=new();bool ClaimContext(ClaimStore s,RecordJournal j,Claim c,BaseEntity e)=>true;bool BeginNativeCleanup()=>true;bool EndNativeRewards()=>true;void QueueCorpseConversion(NPCPlayerCorpse c){timer.Once(1,()=>{});}void PrintWarning(string s){}
 Dictionary<BaseEntity,Claim> claims=new();bool ready=true;Timer timer=new();int errors;
 bool IsReady()=>ready;Claim Find(BaseEntity e)=>e!=null&&claims.TryGetValue(e,out var c)?c:null;
 BaseEntity ContainerEntity(ItemContainer c)=>c?.entityOwner;void PrintError(string s){errors++;}void Puts(string s){}
 static int checks;static void Check(bool yes,string why){checks++;if(!yes)throw new Exception(why);}
'''
HARNESS=r'''
 static (Program,NPCPlayerCorpse,Item,DroppedItemContainer) Scenario(bool move=true){
  var p=new Program();var c=new NPCPlayerCorpse();var bag=new DroppedItemContainer();var source=new ItemContainer{entityOwner=c};var dest=new ItemContainer{entityOwner=bag};var item=new Item{parent=source};source.itemList.Add(item);c.containers=new[]{source};p.claims[c]=new();p.claims[bag]=new();
  c.Drop=()=>{if(move){source.itemList.Remove(item);dest.itemList.Add(item);item.parent=dest;}};return(p,c,item,bag);
 }
 static void Main(){
  var (p,c,item,bag)=Scenario();p.ConvertCorpseToBag(c);Check(c.IsDestroyed&&c.blockBagDrop&&item.parent.entityOwner==bag&&item.amount==10,"move same item and remove source only after verified transfer");
  p.ConvertCorpseToBag(c);Check(c.Drops==1,"duplicate completion cannot drop again");
  (p,c,item,bag)=Scenario(false);p.ConvertCorpseToBag(c);Check(!c.IsDestroyed&&c.containers[0].itemList.Contains(item)&&p.errors==1,"disabled/failed bag drop preserves original loot");
  (p,c,item,bag)=Scenario();p.claims[bag].Members=new(){3};p.ConvertCorpseToBag(c);Check(!c.IsDestroyed&&p.errors==1,"wrong ownership does not destroy source");
  (p,c,item,bag)=Scenario();p.claims[bag].Filled=false;p.ConvertCorpseToBag(c);Check(!c.IsDestroyed&&p.errors==1,"unfinished target remains fail closed");
  (p,c,item,bag)=Scenario();c.Open=true;p.ConvertCorpseToBag(c);Check(c.Drops==0&&p.timer.Calls==1,"do not move container from under a looting player");
  (p,c,item,bag)=Scenario();p.ready=false;p.ConvertCorpseToBag(c);Check(c.Drops==0,"dependency failure cannot convert");
  (p,c,item,bag)=Scenario();p.claims.Clear();p.ConvertCorpseToBag(c);Check(c.Drops==0,"unrelated corpse untouched");
  Console.WriteLine($"PASS: {checks} production bag conversion safeguards; native spawning requires server validation.");
 }
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
 source=(ROOT/'src/plugins/TankChallengeLoot.cs').read_text()
 with tempfile.TemporaryDirectory(prefix='tank-bags-') as folder:
  work=Path(folder);(work/'Program.cs').write_text(STUBS+member(source,'ConvertCorpseToBag')+HARNESS)
  (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
  (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>')
  subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
