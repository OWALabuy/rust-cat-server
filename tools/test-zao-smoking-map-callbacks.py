#!/usr/bin/env python3
"""Production smoking split/rollback against reentrant native doubles and real files."""
import importlib.util
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('persist',ROOT/'tools/test-zao-smoking-persistence.py');p=importlib.util.module_from_spec(spec);spec.loader.exec_module(p)
f=p.smoke.FIXTURE
f=f.replace('public static int NextUid, Moves;', 'public static Action<Item> AfterSplit,AfterMove,AfterRemove,AfterDirty;public static int NextUid, Moves;')
f=f.replace('public void MarkDirty(){}','public void MarkDirty(){AfterDirty?.Invoke(this);}')
f=f.replace('return new Item{Id=Id,amount=amount,name=name};','var result=new Item{Id=Id,amount=amount,name=name};AfterSplit?.Invoke(result);return result;')
f=f.replace('Moves++;if(container.Reject || container.GetSlot(position)!=null)return false;','Moves++;if(container.Reject || container.GetSlot(position)!=null){AfterMove?.Invoke(this);return false;}')
f=f.replace('container.itemList.Add(this);return true;','container.itemList.Add(this);AfterMove?.Invoke(this);return true;')
f=f.replace('parent=null;amount=0;}','parent=null;amount=0;AfterRemove?.Invoke(this);}')
p.smoke.FIXTURE=f
insert=r'''
 foreach(string stage in new[]{"split","move","remove","initialize"})foreach(bool newWorld in new[]{false,true}){
  p=Fresh(root,"native-"+stage+"-"+newWorld,cfg);player=p.Player(amount:4,max:1000);item=player.Active;Item capturedSplit=null;int dirty=0;
  Action change=()=>{if(newWorld)SaveRestore.WipeId="replacement-world";else p.smokingGeneration++;};
  Item.AfterSplit=x=>{capturedSplit=x;if(stage=="split")change();};
  if(stage=="move")Item.AfterMove=x=>change();
  if(stage=="remove"){player.inventory.containerBelt.Reject=true;player.inventory.containerMain.Reject=true;Item.AfterRemove=x=>change();}
  if(stage=="initialize")Item.AfterDirty=x=>{dirty++;if(ReferenceEquals(x,capturedSplit))change();};
  int nativeMoves=Item.Moves;Check(!p.TrySmokingPuff(player,item)&&player.health==10&&item.condition==100&&p.smokingStore.Players.Count==0,"native "+stage+" callback cancels the old puff without heal/charge/penalty (newWorld="+newWorld+")");
  if(!newWorld)Check(p.Count(player)==4&&(capturedSplit.parent!=null||!capturedSplit.IsValid()),"same-world generation change preserves all four original charges without an orphan detached split at "+stage);
  else if(stage=="split"||stage=="initialize")Check(Item.Moves==nativeMoves&&capturedSplit.IsValid()&&capturedSplit.parent==null,"new-world return stops before any later native move/remove at "+stage);
  else if(stage=="remove")Check(item.amount==1&&!capturedSplit.IsValid(),"Remove changing worlds never adds quantity to the new context");
  Item.AfterSplit=Item.AfterMove=Item.AfterRemove=Item.AfterDirty=null;
 }
'''
p.TESTS=p.TESTS.replace(' Console.WriteLine("PASS: "+checks+',insert+' Console.WriteLine("PASS: "+checks+')
if __name__=='__main__':p.main()
