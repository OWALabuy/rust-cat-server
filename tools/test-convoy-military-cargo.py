#!/usr/bin/env python3
"""Execute production military selection/fill and shared cargo access/refill handlers."""
from pathlib import Path
import re,subprocess,tempfile
ROOT=Path(__file__).resolve().parents[1];s=(ROOT/'src/plugins/ConvoyEvent.cs').read_text()
def method(name):
 m=re.search(r'        private [^\n]+ '+name+r'\(',s);start=m.start();a=s.index('{',start);n=1;b=a+1
 while n:n+=(s[b]=='{')-(s[b]=='}');b+=1
 return s[start:b]
field=re.search(r'        private static readonly string\[\] MilitaryComponents = .*;',s).group()
code=r'''
using System;using System.Linq;using System.Collections.Generic;
namespace UnityEngine{static class Random{public static bool Max;public static int Range(int min,int max)=>Max?max-1:min;}}
struct Vector3{public float x,y,z;public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}public static Vector3 one=>new Vector3(1,1,1);public static Vector3 up=>new Vector3(0,1,0);public static Vector3 operator+(Vector3 a,Vector3 b)=>new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator*(Vector3 a,float b)=>new Vector3(a.x*b,a.y*b,a.z*b);}
struct Bounds{public Vector3 center,size;public Bounds(Vector3 c,Vector3 s){center=c;size=s;}public bool Intersects(Bounds b)=>Math.Abs(center.x-b.center.x)*2<=size.x+b.size.x&&Math.Abs(center.y-b.center.y)*2<=size.y+b.size.y&&Math.Abs(center.z-b.center.z)*2<=size.z+b.size.z;}
class Transform{public Vector3 localPosition;}
class ID{public ulong Value=10;}class Net{public ID ID=new ID();}
class BaseEntity{public Net net=new Net();public Transform transform=new Transform();public BaseEntity Parent;public BaseEntity GetParentEntity()=>Parent;}
class BasePlayer{public ulong userID;}
class Item{public string Name;public int Amount;public bool Removed;public Item(string n,int a){Name=n;Amount=a;}public bool MoveToContainer(Inventory inventory){if(inventory.Reject)return false;inventory.itemList.Add(this);return true;}public void Remove(){Removed=true;}}
class Inventory{public List<Item> itemList=new List<Item>();public int capacity=6,Dirty;public bool Reject;public void MarkDirty(){Dirty++;}}
class LootContainer:BaseEntity{public Bounds bounds=new Bounds(new Vector3(0,.5f,0),new Vector3(1,1,1));public Inventory inventory=new Inventory();}
static class ItemManager{public static List<Item> Made=new List<Item>();public static Item CreateByName(string n,int a){var item=new Item(n,a);Made.Add(item);return item;}}
enum Phase{Patrol,Battle,Looting}
class Run{public List<ulong> Boxes=new List<ulong>(),MilitaryBoxes=new List<ulong>();public Dictionary<ulong,ulong> NpcCar=new Dictionary<ulong,ulong>();public Dictionary<ulong,int> NpcSlot=new Dictionary<ulong,int>();public HashSet<ulong> Defeated=new HashSet<ulong>();public string Id="run";public Phase Phase;public double LootUntil=100;}
class Record{public string Kind="box",Event="run";public List<ulong> Members=new List<ulong>{1};public bool Populated;}
class Test{
 void MarkConvoyRecord(Record r){}
 Dictionary<ulong,BaseEntity> live=new Dictionary<ulong,BaseEntity>();BaseEntity Entity(ulong id)=>live.TryGetValue(id,out var e)?e:null;
 static Test instance;bool healthy=true,patched=true;Run Current=new Run();double Now=10;Dictionary<BaseEntity,Record> records=new Dictionary<BaseEntity,Record>();Record Find(BaseEntity e)=>e!=null&&records.TryGetValue(e,out var r)?r:null;
'''+field+method('MilitarySelection')+method('FillMilitaryBonus')+method('InsertMilitaryItem')+method('Loot')+method('SpawnLootPrefix')+method('MilitaryClearLocal')+r'''
 static int checks;static void Check(bool b,string label){if(!b)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
 static void Main(){
  // Exhaust every legal ordered draw: all 70 distinct four-component subsets must have the same 24 permutations.
  var subsets=new Dictionary<string,int>();for(int a=0;a<8;a++)for(int b=1;b<8;b++)for(int c=2;c<8;c++)for(int d=3;d<8;d++){
   var q=new Queue<int>(new[]{a,b,c,d});var chosen=MilitarySelection((lo,hi)=>q.Dequeue());if(chosen.Distinct().Count()!=4)throw new Exception("duplicate component");var key=string.Join(",",chosen.OrderBy(x=>x));subsets[key]=subsets.TryGetValue(key,out var count)?count+1:1;
  }
  Check(subsets.Count==70&&subsets.Values.All(n=>n==24),"uniform four distinct components across all legal random outcomes");
  var h=new Test();var box=new LootContainer();var vanilla=new Item("native-reward",2);box.inventory.itemList.Add(vanilla);h.FillMilitaryBonus(box);
  Check(box.inventory.itemList.Count==6&&ReferenceEquals(box.inventory.itemList[0],vanilla)&&vanilla.Amount==2,"original normal loot retained without replacement");
  Check(box.inventory.itemList.Skip(1).Take(4).All(i=>i.Amount==3)&&box.inventory.itemList.Last().Amount==60,"inclusive component and fuel minimums");
  UnityEngine.Random.Max=true;var high=new LootContainer();for(int i=0;i<18;i++)high.inventory.itemList.Add(new Item("old",1));h.FillMilitaryBonus(high);
  Check(high.inventory.capacity>=23&&high.inventory.itemList.Count==23,"five extra slots reserved without evicting native loot");
  Check(high.inventory.itemList.Any(i=>i.Name=="techparts"&&i.Amount==2)&&high.inventory.itemList.Any(i=>i.Name=="lowgradefuel"&&i.Amount==100)&&high.inventory.itemList.Where(i=>MilitaryComponents.Contains(i.Name)&&i.Name!="techparts").All(i=>i.Amount==6),"tech trash distinct 1-2 range and other component/fuel maxima");
  var rejected=new LootContainer();rejected.inventory.Reject=true;bool threw=false;try{h.InsertMilitaryItem(rejected,"gears",3);}catch{threw=true;}Check(threw&&ItemManager.Made.Last().Removed&&rejected.inventory.itemList.Count==0,"failed insert destroys only newly created item and aborts without a ground drop");
  var r=new Record();h.records[box]=r;var owner=new BasePlayer{userID=1};var other=new BasePlayer{userID=2};
  Check(Equals(h.Loot(owner,box),false),"military cargo locked during patrol");h.Current.Phase=Phase.Battle;Check(Equals(h.Loot(owner,box),false),"military cargo locked during combat");h.Current.Phase=Phase.Looting;
  Check(h.Loot(owner,box)==null&&Equals(h.Loot(other,box),false),"only completion team can loot military box");
  var inventory=box.inventory;r.Members=new List<ulong>{2};Check(h.Loot(other,box)==null&&Equals(h.Loot(owner,box),false)&&ReferenceEquals(inventory,box.inventory),"handover changes access without regenerating contents");
  h.Now=100;Check(Equals(h.Loot(other,box),false),"twenty minute loot deadline applies to military box");instance=h;
  Check(SpawnLootPrefix(box)&&!SpawnLootPrefix(box),"military box shares exact one-time native SpawnLoot guard");Check(SpawnLootPrefix(new LootContainer()),"foreign military crates keep native refresh behavior");
  var car=new BaseEntity();var prior=new LootContainer{Parent=car};prior.transform.localPosition=new Vector3(0,3,0);h.live[1]=prior;h.Current.Boxes.Add(1);
  Check(!h.MilitaryClearLocal(car,box,new Vector3(0,3,0)),"local overlap rejects already bound main box without Physics transform sync");
  h.Current.Boxes.Clear();h.Current.MilitaryBoxes.Add(1);Check(!h.MilitaryClearLocal(car,box,new Vector3(0,3,0)),"local overlap rejects previously bound military box in same spawn tick");
  Check(h.MilitaryClearLocal(car,box,new Vector3(0,3,2)),"separated same-car boxes retain usable roof space");h.Current.MilitaryBoxes.Clear();h.Current.NpcCar[5]=10;h.Current.NpcSlot[5]=0;
  Check(!h.MilitaryClearLocal(car,box,new Vector3(-.65f,2,-1)),"future boarding NPC body reserved before that NPC is parented");
  Check(h.MilitaryClearLocal(car,box,new Vector3(0,3,2)),"front roof point clear of rear guard boarding envelope");
  h.Current.Defeated.Add(5);Check(h.MilitaryClearLocal(car,box,new Vector3(-.65f,2,-1)),"defeated guard does not reserve a nonexistent boarding body");
  Console.WriteLine(checks+" military production-handler checks passed");
 }
}
'''
# Ensure completion sends only the original main-crate collection to the shared rare-reward grant.
complete=method('CompleteMainRewards')
assert 'var boxes = Current.Boxes.Select(Entity)' in complete and '"GrantCompletion", Current.Id, Current.Tier, boxes' in complete
assert 'var military = Current.MilitaryBoxes.Select(Entity)' in complete
assert s.count('FillMilitaryBonus(box);')==1
with tempfile.TemporaryDirectory(prefix='convoy-military-test-') as d:
 p=Path(d);(p/'Program.cs').write_text(code);(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
 subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
