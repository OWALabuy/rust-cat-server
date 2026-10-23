#!/usr/bin/env python3
"""Run actual smoking transaction/charge/clock members in a native-order C# fixture.

No runtime load. This covers item conservation, rejection, right-click edges and
reload clocks; it does not prove client horseshoe selection or live CUI/Harmony.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def member(source, marker):
    start = source.index(marker)
    body = source.index('{', start)
    arrow = source.find('=>', start, body)
    if arrow >= 0:
        return source[start:source.index(';', arrow) + 1] + '\n'
    end, depth = body + 1, 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end] + '\n'


FIXTURE = r'''
using System; using System.Linq; using System.Collections.Generic; using System.Globalization;
using Newtonsoft.Json; using Newtonsoft.Json.Linq;
class HookMethodAttribute : Attribute { public HookMethodAttribute(string name){} }
namespace UnityEngine { public static class Time { public static float realtimeSinceStartup;public static double realtimeSinceStartupAsDouble=>realtimeSinceStartup; } }
enum BUTTON { FIRE_PRIMARY=1, FIRE_SECONDARY=2, FIRE_THIRD=4 }
class InputState {
 public int Current, Previous, Swallowed;
 public bool WasJustPressed(BUTTON button)=> (Current & (int)button)!=0 && (Previous & (int)button)==0 && (Swallowed & (int)button)==0;
 public void SwallowButton(BUTTON button){Swallowed |= (int)button;}
}
class RidableHorse {} class BaseAnimalNPC {}
class ItemDefinition { public string shortname="horse.shoes.basic"; }
class Item {
 public static int NextUid, Moves; public int uid=++NextUid, amount=1, position; public bool Removed, hasCondition=true;
 public string Id="huazi.q1", name="粗制华子"; public ItemDefinition info=new ItemDefinition();
 public float condition=100,maxCondition=100; public ItemContainer parent;
 public bool IsValid()=>!Removed;public object GetWorldEntity()=>null;
 public void MarkDirty(){}
 public Item SplitItem(int amount) {
  if(amount<=0||amount>=this.amount)return null;
  this.amount-=amount;
  // Native SplitItem creates fresh max=100/condition=100, without condition-copy.
  return new Item{Id=Id,amount=amount,name=name};
 }
 public bool MoveToContainer(ItemContainer container,int position,bool allowStack=false,bool allowSwap=false){
  Moves++;if(container.Reject || container.GetSlot(position)!=null)return false;
  parent?.itemList.Remove(this); parent=container;this.position=position;container.itemList.Add(this);return true;
 }
 public void Remove(){Removed=true;parent?.itemList.Remove(this);parent=null;amount=0;}
}
class ItemContainer {
 public enum CanAcceptResult { CanAccept,CannotAccept,CannotAcceptRightNow }
 public int capacity=3; public bool Reject; public object entityOwner; public List<Item> itemList=new List<Item>();
 public Item GetSlot(int n)=>itemList.FirstOrDefault(item=>item.position==n);
}
class Inventory { public ItemContainer containerMain=new ItemContainer(),containerBelt=new ItemContainer(); }
class BasePlayer {
 public static List<BasePlayer> activePlayerList=new List<BasePlayer>();
 public ulong userID=1;public Inventory inventory=new Inventory();public Item Active; public bool Connected=true,Dead,Sleeping,Wounded,IsRestrained,Interact=true;
 public float health=10,Maximum=100,Bleeding=25,Radiation=40; public int NetworkUpdates; public List<string> Messages=new List<string>();
 public bool IsConnected=>Connected;public bool IsDead()=>Dead;public bool IsSleeping()=>Sleeping;public bool IsWounded()=>Wounded;
 public bool CanInteract()=>Interact;public Item GetActiveItem()=>Active?.Removed==true?null:Active;public float MaxHealth()=>Maximum;
 public void SendNetworkUpdateImmediate(){NetworkUpdates++;} public void ChatMessage(string text){Messages.Add(text);}
}
class ZaoPills {
 private static ZaoPills smokingHost; private bool ready=true,smokingReady=true,smokingLoadFailed;
 private HashSet<ulong> smokingDirtyPlayers=new();private bool smokingStorageFailed;private SmokingStore smokingStore=new SmokingStore(); private Dictionary<ulong,double> smokingClocks=new Dictionary<ulong,double>();
 private HashSet<ulong> smokingImmunePlayers=new HashSet<ulong>(),smokingTransactions=new HashSet<ulong>();
 private Dictionary<ulong,string> smokingUiKeys=new Dictionary<ulong,string>();
 private JObject cfg; private Dictionary<string,JObject> items=new Dictionary<string,JObject>();
 private bool SmokingWorldMatches()=>true;private bool smokingBindingMap;private int smokingGeneration,smokingSeed,smokingSize;private long smokingBirth;private string smokingIdentity,smokingWipe;private static bool SmokingRawWorldMatches(long b,int s,int z,string w)=>true;private bool SmokingContextMatches(int g,string w,string e)=>SmokingWorldMatches();private void StartSmokingTimer(){}
 private bool FailWrite,FailUi;private string Persisted;private int Writes,Draws,Destroyed,Errors; private string CurrentWipe=>"fixture-wipe";
 private const string SmokingStatePath="fixture";
 private static string S(JToken row,string key,string fallback="")=>row?[key]?.ToString()??fallback;
 private static float F(JToken row,string key,float fallback=0)=>row?[key]==null?fallback:float.Parse(row[key].ToString(),CultureInfo.InvariantCulture);
 private static int I(JToken row,string key,int fallback=0)=>row?[key]==null?fallback:(int)row[key];
 private IEnumerable<JObject> Rows(string name)=>(cfg[name] as JArray ??new JArray()).OfType<JObject>();
 private string ItemId(Item item)=>item?.Id; private bool IsCustom(Item item)=>item?.Id?.StartsWith("huazi.")==true;
 private int StackLimit(string id)=>2000;
 private void PrintError(string message){Errors++;}
 private bool ShowSmokingDizziness(BasePlayer player){Draws++;return !FailUi;}
 private void RenderSmokingUi(BasePlayer player){Draws++;}
 private void DestroySmokingUi(BasePlayer player,bool force=false){Destroyed++;smokingUiKeys.Remove(player.userID);}
 private void OnItemAddedToContainer(ItemContainer parent,Item item){item.name=SmokingDisplayName(item,items[item.Id]);}
 private void WriteJsonAtomically(string path,object state){if(FailWrite)throw new Exception("disk unavailable");Writes++;Persisted=JsonConvert.SerializeObject(state);}
 private static int checks;
 static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
 ZaoPills(JObject config){cfg=config;foreach(JObject row in Rows("items"))items[S(row,"item_id")]=row;smokingHost=this;}
 private BasePlayer Player(string id="huazi.q1",int amount=1,float max=100) {
  var p=new BasePlayer{Maximum=max};var i=new Item{Id=id,amount=amount};i.MoveToContainer(p.inventory.containerBelt,0);p.Active=i;smokingClocks[p.userID]=SmokingNow();return p;
 }
 private int Count(BasePlayer p)=>p.inventory.containerMain.itemList.Concat(p.inventory.containerBelt.itemList).Sum(item=>item.amount);
 private void Reset(){smokingStore=new SmokingStore();smokingClocks.Clear();smokingDirtyPlayers.Clear();smokingStorageFailed=false;smokingImmunePlayers.Clear();smokingTransactions.Clear();smokingReady=ready=true;FailWrite=FailUi=false;UnityEngine.Time.realtimeSinceStartup=0;Writes=Errors=0;}
'''

TESTS = r'''
 private void Test() {
  foreach(var pair in new[]{("huazi.q1",50f),("huazi.q2",200f),("huazi.q3",800f),("huazi.q4",2500f)}){
   Reset();var p=Player(pair.Item1,max:10000);p.health=1000;var root=p.Active;
   Check(TrySmokingPuff(p,root),"successful "+pair.Item1);Check(p.health==1000+pair.Item2,"quality heal "+pair.Item1);
   Check(root.condition==87.5f && root.maxCondition==100 && SmokingPuffsLeft(root,SmokingProfile(root))==7,"one of eight "+pair.Item1);
   Check(p.Bleeding==25&&p.Radiation==40,"only health changes "+pair.Item1);
   Check(root.name.EndsWith("[7/8]"),"remaining name "+pair.Item1);
  }
  Reset();var cap=Player("huazi.q4",max:1000);cap.health=900;Check(TrySmokingPuff(cap,cap.Active)&&cap.health==1000,"clamps 1000 HP");
  Reset();cap=Player("huazi.q4",max:10000);cap.health=9900;Check(TrySmokingPuff(cap,cap.Active)&&cap.health==10000,"clamps 10000 HP");
  Reset();cap=Player("huazi.q4",max:100);cap.health=80;Check(TrySmokingPuff(cap,cap.Active)&&cap.health==100,"clamps ordinary HP");
  Reset();var full=Player(amount:3);full.health=100;int moves=Item.Moves;Check(!TrySmokingPuff(full,full.Active)&&full.Active.amount==3&&full.Active.condition==100&&Writes==0&&Item.Moves==moves,"full HP no split, charge or persistence");
  Reset();var p1=Player("huazi.q1",3,max:10000);var original=p1.Active;int activeUid=original.uid;Check(TrySmokingPuff(p1,original),"open stacked item");
  Check(original.amount==1&&original.condition==87.5&&Count(p1)==3&&p1.Active.uid==activeUid,"active root and total retained");
  var rest=p1.inventory.containerBelt.itemList.First(i=>i!=original);Check(rest.amount==2&&rest.condition==100,"remainder unopened");
  for(int n=1;n<8;n++){UnityEngine.Time.realtimeSinceStartup=n*4;Check(TrySmokingPuff(p1,original),"same active puff "+n);}
  Check(original.Removed&&Count(p1)==2&&rest.amount==2&&rest.condition==100&&p1.health==410,"eight puffs destroys one root, retains two whole items");
  Reset();p1=Player(amount:2);p1.inventory.containerBelt.capacity=1;p1.inventory.containerMain.capacity=0;Check(!TrySmokingPuff(p1,p1.Active)&&Count(p1)==2&&p1.health==10&&p1.Active.condition==100&&Writes==0,"full inventory rejection atomic");
  Reset();p1=Player(amount:4);p1.inventory.containerMain.Reject=p1.inventory.containerBelt.Reject=true;Check(!TrySmokingPuff(p1,p1.Active)&&Count(p1)==4&&p1.Active.amount==4&&Writes==0,"all container vetoes restore quantity");
  Reset();p1=Player(amount:4);FailWrite=true;Check(!TrySmokingPuff(p1,p1.Active)&&Count(p1)==4&&p1.Active.amount==4&&p1.Active.condition==100&&p1.health==10&&!smokingReady&&smokingStore.Players.Count==0,"disk failure no healing/charge, one stack restored");
  Reset();p1=Player(amount:4);FailUi=true;Check(!TrySmokingPuff(p1,p1.Active)&&Count(p1)==4&&p1.Active.amount==4&&p1.Active.condition==100&&p1.health==10&&Writes==0,"visual unavailable no free unpenalized heal");
  Reset();p1=Player(max:1000);Check(TrySmokingPuff(p1,p1.Active),"initial cooldown");var second=new Item{Id="huazi.q4"};second.MoveToContainer(p1.inventory.containerBelt,1);p1.Active=second;
  Check(!TrySmokingPuff(p1,second)&&second.condition==100&&p1.health==60,"switching quality/item cannot bypass interval");
  UnityEngine.Time.realtimeSinceStartup=3.99f;Check(!TrySmokingPuff(p1,second),"four seconds exclusive boundary");UnityEngine.Time.realtimeSinceStartup=4;Check(TrySmokingPuff(p1,second)&&p1.health==1000,"four seconds elapsed permits puff");
  Reset();p1=Player(max:1000);var input=new InputState{Current=(int)BUTTON.FIRE_SECONDARY};OnPlayerInput(p1,input);Check(p1.Active.condition==87.5,"right-click rising edge");
  input.Previous=input.Current;input.Swallowed=0;UnityEngine.Time.realtimeSinceStartup=4;OnPlayerInput(p1,input);Check(p1.Active.condition==87.5,"held right click never repeats");
  input.Current=0;OnPlayerInput(p1,input);input.Previous=0;input.Current=(int)BUTTON.FIRE_SECONDARY;OnPlayerInput(p1,input);Check(p1.Active.condition==75,"release then press uses next puff");
  Reset();p1=Player(max:1000);Check(SmokingSetImmunity(p1,true)&&TrySmokingPuff(p1,p1.Active),"future immunity integration accepts");
  Check(!SmokingAttackBlocked(p1)&&!TrySmokingPuff(p1,p1.Active)&&smokingStore.Players[1].Cooldown==4,"immunity clears attack lock but retains cooldown");
  Reset();p1=Player(max:1000);Check(TrySmokingPuff(p1,p1.Active)&&SmokingAttackBlocked(p1),"real attack lock active");
  foreach(uint rpc in new uint[]{3168282921u,4088326849u,2215098782u,1974840882u,1513023343u,3749570935u}){bool dispatchResult=false;Check(!SmokingAttackRpcPrefix(p1,rpc,ref dispatchResult)&&dispatchResult,"native attack RPC refused "+rpc);}
  bool accepted=false;Check(SmokingAttackRpcPrefix(p1,0,ref accepted)&&!accepted,"noncombat RPC unaffected");ready=false;Check(SmokingAttackRpcPrefix(p1,3168282921u,ref accepted),"protection pause never locks attacks forever");ready=true;
  Check(SmokingClearDizziness(p1)&&!SmokingAttackBlocked(p1)&&!TrySmokingPuff(p1,p1.Active),"clear dizzy does not clear cooldown");
  Reset();p1=Player(max:1000);TrySmokingPuff(p1,p1.Active);UnityEngine.Time.realtimeSinceStartup=1;SmokingPlayerDisconnected(p1);string saved=Persisted;float charge=p1.Active.condition;
  UnityEngine.Time.realtimeSinceStartup=100;SmokingPlayerConnected(p1);Check(smokingStore.Players[1].Cooldown==3&&!TrySmokingPuff(p1,p1.Active),"offline does not expire clock");
  smokingStore=JsonConvert.DeserializeObject<SmokingStore>(saved);smokingClocks.Clear();UnityEngine.Time.realtimeSinceStartup=200;SmokingPlayerConnected(p1);
  Check(smokingStore.Players[1].Cooldown==3&&p1.Active.condition==charge&&!TrySmokingPuff(p1,p1.Active),"reload preserves charge and remaining clock");
  UnityEngine.Time.realtimeSinceStartup=203;Check(TrySmokingPuff(p1,p1.Active)&&p1.Active.condition==75,"reload never refills charges");
  Reset();p1=Player(max:1000);TrySmokingPuff(p1,p1.Active);UnityEngine.Time.realtimeSinceStartup=1;SmokingPlayerDied(p1);Check(smokingStore.Players[1].Cooldown==3&&p1.Active.condition==87.5,"death does not reset clock or item");
  UnityEngine.Time.realtimeSinceStartup=4;SaveSmokingState();Check(smokingStore.Players.Count==0&&!smokingClocks.ContainsKey(1),"expired state and clocks pruned");
  Reset();var whole=new Item();var whole2=new Item();var partial=new Item{condition=87.5f};Check(SmokingCanStack(whole,whole2)&&!SmokingCanStack(whole,partial)&&!SmokingCanStack(partial,partial),"only unopened same-identity items stack");
  Check(!SmokingCanStack(whole,new Item{Id="huazi.q2"})&&SmokingStackLimit(whole)==2000&&SmokingStackLimit(partial)==1,"quality isolated and opened limit one");
  Check(!IsSmokingItem(new Item{Id=null})&&!IsSmokingItem(new Item{Id="vanilla.horseshoe"}),"native horseshoes never heal");
  Check(!SmokingRepairPrefix(whole)&&!SmokingDoRepairPrefix(whole)&&SmokingDoRepairPrefix(new Item{Id=null}),"both repair paths refuse only cigarettes");
  var animal=new ItemContainer{entityOwner=new RidableHorse()};var disposition=ItemContainer.CanAcceptResult.CanAccept;
  Check(!SmokingAcceptPrefix(animal,whole,ref disposition)&&disposition==ItemContainer.CanAcceptResult.CannotAccept,"animal gear veto");
  disposition=ItemContainer.CanAcceptResult.CanAccept;Check(SmokingAcceptPrefix(new ItemContainer(),whole,ref disposition),"ordinary storage unaffected");
  SmokingSplitSnapshot snapshot;Item result=null;Check(!SmokingSplitPrefix(partial,ref result,out snapshot)&&snapshot==null&&result==null,"partial cigarettes cannot use native refill split");
  Check(SmokingSplitPrefix(whole,ref result,out snapshot),"whole split permitted");var split=new Item{condition=100,maxCondition=100};snapshot.Maximum=80;snapshot.Condition=80;SmokingSplitPostfix(split,snapshot);Check(split.maxCondition==80&&split.condition==80,"native manual split copies real condition");
  var tiny=(JObject)SmokingProfile("huazi.q1").DeepClone();tiny["puffs_per_item"]=1000000;
  Check(SmokingUnused(whole,tiny)&&!SmokingUnused(new Item{condition=99.9999f},tiny),"small-cost partially used item is never classified unopened");
  foreach(int total in new[]{3,7,10000}){
   Reset();JObject modified=SmokingProfile("huazi.q1");modified["puffs_per_item"]=total;var varied=Player(max:1000000000);var root=varied.Active;
   for(int n=0;n<total;n++){
    UnityEngine.Time.realtimeSinceStartup=n*4;
    Check(SmokingPuffsLeft(root,modified)==total-n,"nondefault exact charge before "+total+"/"+n);
    Check(TrySmokingPuff(varied,root),"nondefault puff "+total+"/"+n);
    Check(root.Removed || SmokingPuffsLeft(root,modified)==total-n-1,"one charge per puff "+total+"/"+n);
   }
   Check(root.Removed&&varied.health==10+50*total&&!TrySmokingPuff(varied,root),"nondefault exactly exhausted "+total);modified["puffs_per_item"]=8;
  }
  Reset();foreach(string reason in new[]{"dead","sleeping","wounded","restrained","interact","unselected","outside-belt","not-connected","ordinary","invalid"}){
   var p=Player();var item=p.Active;
   if(reason=="dead")p.Dead=true;if(reason=="sleeping")p.Sleeping=true;if(reason=="wounded")p.Wounded=true;if(reason=="restrained")p.IsRestrained=true;
   if(reason=="interact")p.Interact=false;if(reason=="unselected")p.Active=null;if(reason=="outside-belt")item.MoveToContainer(p.inventory.containerMain,0);
   if(reason=="not-connected")p.Connected=false;if(reason=="ordinary")item.Id="vanilla.horseshoe";if(reason=="invalid")item.Removed=true;
   Check(!TrySmokingPuff(p,item)&&item.condition==100&&p.health==10,"invalid action rejected "+reason);
  }
  Console.WriteLine("PASS: "+checks+" production smoking invariants; no live client/Harmony claim.");
 }
 public static void Main(string[] args){new ZaoPills(JObject.Parse(System.IO.File.ReadAllText(args[0]))).Test();}
}
'''


def production_members(source):
    code = member(source,'private void WriteSmokingState(')
    for marker in ('private sealed class SmokingStore', 'private sealed class SmokingClock',
                   'private int SmokingPuffsLeft(', 'private float SmokingConditionForPuffs(', 'private bool SmokingUnused(', 'private int SmokingStackLimit(',
                   'private bool SmokingCanStack(', 'private void RestoreSmokingSplit(', 'private string SmokingDisplayName(', 'private void InitializeSmokingItem(',
                   'private SmokingClock AdvanceSmokingPlayer(', 'private void SaveSmokingState(', 'private void SmokingPlayerConnected(',
                   'private void SmokingPlayerDisconnected(', 'private bool SmokingSetImmunity(', 'private bool SmokingClearDizziness(',
                   'private sealed class SmokingSplitSnapshot', 'private static bool SmokingSplitPrefix(', 'private static void SmokingSplitPostfix(',
                   'private static bool SmokingAcceptPrefix(', 'private static bool SmokingAttackRpcPrefix(',
                   'private void OnPlayerInput(', 'private bool SmokingPrepareOne(', 'private void SmokingUndoSplit(', 'private bool TrySmokingPuff('):
        code += member(source, marker)
    for marker in ('private JObject SmokingProfile(string', 'private JObject SmokingProfile(Item', 'private bool IsSmokingItem(',
                   'private static double SmokingNow()', 'private void SmokingPlayerDied(',
                   'private bool SmokingAttackBlocked(', 'private static bool SmokingRepairPrefix(', 'private static bool SmokingDoRepairPrefix('):
        start = source.index(marker)
        code += source[start:source.index('\n', start)] + '\n'
    start = source.index('private static bool SmokingIsAttackRpc(')
    code += source[start:source.index(';', start) + 1] + '\n'
    return code


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/zao-pills/ZaoPills.Smoking.cs').read_text()
    write=member(source,'private void WriteSmokingState(')
    source=source.replace(write,'private void WriteSmokingState(ulong playerId=0,bool force=false)=>WriteJsonAtomically(SmokingStatePath,smokingStore);\n')
    code = FIXTURE + production_members(source)
    with tempfile.TemporaryDirectory(prefix='zao-smoking-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(code + TESTS)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'tests.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'tests.csproj'), '--verbosity', 'quiet', '--', str(ROOT / 'config-templates/zao-pills/ZaoPills.json')], check=True)


if __name__ == '__main__':
    main()
