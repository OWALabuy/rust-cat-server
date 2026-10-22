#!/usr/bin/env python3
"""Run the production one-shot medicine transaction/death/recovery against stateful doubles.

No server is touched. This does not verify Carbon patch injection, native death
inventory snapshots, client consumption, or actual respawn callbacks. Shutdown
sealing is isolated here and executed by test-zao-pills-respawn-shutdown.py.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]

STUBS = r'''
using System; using System.Collections.Generic; using System.Globalization; using System.Linq; using System.Reflection;
using Newtonsoft.Json; using Newtonsoft.Json.Linq;
public class Harmony {public Harmony(string s){}public void Patch(MethodInfo m,HarmonyMethod prefix=null,HarmonyMethod finalizer=null){}public void UnpatchAll(string s){}}
public class HarmonyMethod {public HarmonyMethod(Type t,string s){}}
public static class AccessTools {public static MethodInfo Method(Type t,string s,Type[] args)=>null;}
public class Timer {public Timer Every(float s,Action a)=>new Timer(); public void Destroy(){}}
public static class Interface {public static Root Oxide=new Root();public class Root {public string DataDirectory="unused-respawn-behavior-fixture";public Data DataFileSystem=new Data();}public class Data {public bool ExistsDatafile(string s)=>false;public T ReadObject<T>(string s)=>default(T);}}
namespace Rust {public enum DamageType {Suicide,Generic}}
public static class Time {public static double realtimeSinceStartupAsDouble=>42;}
public class HitInfo {public HitInfo(BasePlayer a,BasePlayer b,Rust.DamageType kind,float amount){}}
public class Meter {public float value,max;}
public class Metabolism {public Meter calories=new Meter{value=10,max=500},hydration=new Meter{value=20,max=250};public void MarkNeedsFullSnapshot(){}}
public class Inventory {public ItemContainer containerMain,containerBelt;public Inventory(BasePlayer p){containerMain=new ItemContainer{Owner=p};containerBelt=new ItemContainer{Owner=p};}}
public class BasePlayer {
 public static Dictionary<ulong,BasePlayer> All=new Dictionary<ulong,BasePlayer>();public static Action<BasePlayer,HitInfo> NativeDie;
 public ulong userID=1;public string respawnId="life.before";public bool Dead,Connected=true,Sleeping,Wounded,IsRestrained,CanUse=true,Cancel,ThrowBefore,ThrowAfter;
 public int DeathCalls;public Action BeforeDeath,DuringDeath;public float health=50,Ceiling=100;public Metabolism metabolism=new Metabolism();public Inventory inventory;public float MaxHealth()=>Ceiling;
 public BasePlayer(){inventory=new Inventory(this);All[userID]=this;}public bool IsDead()=>Dead;public bool IsConnected=>Connected;public bool IsSleeping()=>Sleeping;public bool IsWounded()=>Wounded;public bool CanInteract()=>CanUse;public void SendNetworkUpdate(){}
 public void Die(HitInfo hit){DeathCalls++;NativeDie(this,hit);}public static BasePlayer FindByID(ulong id)=>All.TryGetValue(id,out var p)?p:null;public static BasePlayer FindSleeping(ulong id)=>FindByID(id);
}
public class ItemModConsume {public bool Allowed=true;public bool CanDoAction(Item i,BasePlayer p)=>Allowed;}
public class Definition {public ItemModConsume Mod=new ItemModConsume();public T GetComponent<T>() where T:class=>Mod as T;}
public class ItemContainer {public BasePlayer Owner;public int capacity=24;public bool Reject;public List<Item> Items=new List<Item>();}
public class Item {
 public static List<Item> All=new List<Item>();static ulong Next;public ulong uid=++Next;public string Id="sodium_nitrite";public int amount=1,position=0;public bool Removed;public ItemContainer parent;public object World;public Definition info=new Definition();
 public Item(){All.Add(this);}public BasePlayer GetOwnerPlayer()=>parent?.Owner;public object GetWorldEntity()=>World;public bool IsRemoved()=>Removed;public void MarkDirty(){}public void ReduceItemOwnership(int n){}
 public void RemoveFromContainer(){parent?.Items.Remove(this);parent=null;}public void Remove(){RemoveFromContainer();Removed=true;All.Remove(this);}
 public bool MoveToContainer(ItemContainer target,int position=-1){if(target==null||target.Reject||target.Items.Count>=target.capacity)return false;RemoveFromContainer();parent=target;target.Items.Add(this);return true;}
}
// Installed Rust walks IInventoryProvider inventories and DroppedItem roots, never a global detached-item list.
public static class ItemManager {public static IEnumerable<Item> GetAllItems()=>Item.All.Where(i=>i.World!=null||i.parent!=null&&BasePlayer.All.Values.Any(p=>ReferenceEquals(i.parent,p.inventory.containerMain)||ReferenceEquals(i.parent,p.inventory.containerBelt)));}
public partial class ZaoPills {
 private bool ready=true,effectPatchesReady=true;private string TestWipe="fixture";private string CurrentWipe=>TestWipe;
 private bool PrepareRespawnWipe(){if(respawnStore.Wipe!=CurrentWipe)ResetRespawnState();return !respawnStorageFailed;}private void StartRespawnShutdown(){}private void StopRespawnShutdown(){}private void RestoreRespawnShutdown(Dictionary<string,List<Item>> found){}private Timer timer=new Timer();
 private JObject cfg=new JObject{["respawn_profiles"]=new JArray(new JObject{["item_id"]="sodium_nitrite",["use_message_key"]="use",["respawn_message_key"]="respawn"},new JObject{["item_id"]="broken_glass",["use_message_key"]="glass.use",["respawn_message_key"]="glass.respawn"}),["messages"]=new JObject{["use"]="好咸好苦喵",["respawn"]="吃饱喝足重新做猫",["glass.use"]="glass consume",["glass.respawn"]="glass restored"}};
 private static string S(JToken row,string key)=>row?[key]?.ToString()??"";
 private IEnumerable<JObject> Rows(string t)=>(cfg[t] as JArray??new JArray()).OfType<JObject>();
 private static void Require(bool b,string text){if(!b)throw new InvalidOperationException(text);}
 private bool IsCustom(Item i)=>i!=null&&(i.Id==SodiumId||i.Id==GlassId)&&!i.Removed;private string ItemId(Item i)=>i?.Id;private bool Matches(Item i,string id)=>i!=null&&!i.Removed&&i.Id==id;
 private Action<BasePlayer> SettleEffects;private void AdvancePlayerEffects(BasePlayer player,double now,bool reminders){SettleEffects?.Invoke(player);}
 private Item CreateCustom(string id,int amount)=>new Item{Id=id,amount=amount};private void PrintError(string s){}private void PrintWarning(string s){}
 private List<string> Messages=new List<string>();private void Notice(BasePlayer p,string text){Messages.Add(text);}
 private int Writes,FailOn;private string Durable;
 private void WriteJsonAtomically(string path,object value){Writes++;if(Writes==FailOn)throw new Exception("disk failure");Durable=JsonConvert.SerializeObject(value);}
 private static ZaoPills effectHost;private Dictionary<string,JObject> drugs=new Dictionary<string,JObject>();private bool TryConsumeEffect(Item i,BasePlayer p,JObject d)=>false;
 private static int checks;private static void Check(bool b,string text){checks++;if(!b)throw new Exception(text);}
 private static void Attach(Item item,ItemContainer box){item.parent=box;box.Items.Add(item);}
 private static (ZaoPills p,BasePlayer player,Item item) Fresh(int amount=1,string id=SodiumId){AppDomain.CurrentDomain.SetData(RespawnRefundHandoff,null);AppDomain.CurrentDomain.SetData(RespawnRefundReview,null);Item.All.Clear();BasePlayer.All.Clear();var p=new ZaoPills();var player=new BasePlayer();var item=new Item{amount=amount,Id=id};Attach(item,player.inventory.containerMain);p.respawnStore.Wipe=p.CurrentWipe;p.Durable=JsonConvert.SerializeObject(p.respawnStore);p.Activate();return(p,player,item);}
 private void Activate(){respawnHost=this;effectHost=this;respawnStarted=true;BasePlayer.NativeDie=(player,hit)=>{
  RespawnDeathPre(player,out var before);Exception error=null;
  try{player.BeforeDeath?.Invoke();if(player.ThrowBefore)throw new Exception("before native death");if(!player.Cancel){player.Dead=true;player.health=0;player.DuringDeath?.Invoke();}if(player.ThrowAfter)throw new Exception("after native death");}
  catch(Exception ex){error=ex;}finally{Check(ReferenceEquals(RespawnDeathFinal(player,hit,before,error),error),"native exception object preserved");}
  if(error!=null)throw error;
 };}
 private ZaoPills Reload(bool stopCurrent=true){if(stopCurrent)StopRespawn();var next=new ZaoPills();next.respawnStore=JsonConvert.DeserializeObject<RespawnStore>(Durable);UpgradeRespawnStore(next.respawnStore);ValidateRespawnStore(next.respawnStore);next.Activate();next.RecoverRespawnState();return next;}
 private int Count(BasePlayer p,string id=SodiumId)=>p.inventory.containerMain.Items.Concat(p.inventory.containerBelt.Items).Where(i=>i.Id==id&&!i.Removed).Sum(i=>i.amount);
 private static void Revive(ZaoPills p,BasePlayer player){player.Dead=false;player.health=50;player.respawnId=Guid.NewGuid().ToString("N");player.metabolism.calories.value=10;player.metabolism.hydration.value=20;p.RespawnPlayerRespawned(player);}
'''

TESTS = r'''
 public static void Main(){
 var (p,player,item)=Fresh(3);bool exact=false,foreign=true,reentrant=true;
 player.BeforeDeath=()=>{Check(!p.IsZaoDrugDeathExperienceExempt(player,p.respawnDeaths[1]),"pre-death notification is not experience exemption proof");reentrant=p.TryConsumeRespawn(item,player);};
 player.DuringDeath=()=>{var hit=p.respawnDeaths[player.userID];exact=p.IsZaoDrugDeathExperienceExempt(player,hit);foreign=p.IsZaoDrugDeathExperienceExempt(player,new HitInfo(player,player,Rust.DamageType.Suicide,1));};
 Check(!EffectConsumePatch.Prefix(item,player),"native consume intercepted for one-shot medicine");
 Check(player.Dead&&p.Count(player)==2&&p.respawnStore.Players[1].State=="dead","one exact pill consumed and actual death recorded");
 Check(exact&&!foreign&&!reentrant,"experience exemption is exact-hit and nested consumption is blocked");
 Check(p.Messages.Contains("好咸好苦喵")&&!p.IsZaoDrugDeathExperienceExempt(player,new HitInfo(player,player,Rust.DamageType.Suicide,1)),"use text and scoped exemption cleanup");
 Revive(p,player);Check(player.health==50&&player.metabolism.calories.value==500&&player.metabolism.hydration.value==250,"food/water full, health untouched");
 Check(p.Messages.Contains("吃饱喝足重新做猫"),"revival text emitted");player.metabolism.calories.value=17;p.RespawnPlayerRespawned(player);p.RespawnPlayerConnected(player);Check(player.metabolism.calories.value==17,"duplicate respawn and reconnect never refill");
 (p,player,item)=Fresh();player.Cancel=true;Check(!p.TryConsumeRespawn(item,player)&&!player.Dead&&p.Count(player)==1&&ReferenceEquals(item,player.inventory.containerMain.Items.Single()),"cancelled death refunds the exact last item");
 (p,player,item)=Fresh(4);player.ThrowBefore=true;Check(!p.TryConsumeRespawn(item,player)&&p.Count(player)==4&&p.respawnStore.Players[1].State=="done","pre-death exception returns exact charge without duplication");
 (p,player,item)=Fresh();player.ThrowAfter=true;Check(p.TryConsumeRespawn(item,player)&&player.Dead&&p.Count(player)==0,"exception after actual death keeps one payment and valid entitlement");
 (p,player,item)=Fresh();p.FailOn=1;Check(!p.TryConsumeRespawn(item,player)&&player.DeathCalls==0&&p.Count(player)==1,"initial disk failure returns pill and never calls native death");Check(!p.TryConsumeRespawn(item,player),"storage failure disables further use");
 (p,player,item)=Fresh();p.FailOn=2;p.TryConsumeRespawn(item,player);Check(player.Dead&&p.respawnStorageFailed,"death journal failure detected");p=p.Reload();Check(p.respawnStore.Players[1].State=="review","uncertain charged UID never becomes free entitlement on reload");Revive(p,player);Check(player.metabolism.calories.value==10,"uncertain death cannot grant refill");
 (p,player,item)=Fresh();p.TryConsumeRespawn(item,player);p=p.Reload();Check(p.respawnStore.Players[1].State=="dead","exact dead life survives normal hot reload");Revive(p,player);Check(player.metabolism.calories.value==500,"saved entitlement grants once on actual respawn");p=p.Reload();player.metabolism.calories.value=21;p.RespawnPlayerConnected(player);Check(player.metabolism.calories.value==21,"completed receipt persists across reload");
 (p,player,item)=Fresh();p.TryConsumeRespawn(item,player);player.Dead=false;player.respawnId="missed.callback";p=p.Reload();Check(p.respawnStore.Players[1].State=="done","already revived without callback is not refilled later");
 (p,player,item)=Fresh();p.TryConsumeRespawn(item,player);player.Dead=false;player.respawnId="another.life";player.Die(new HitInfo(player,player,Rust.DamageType.Generic,1));Revive(p,player);Check(player.metabolism.calories.value==10,"unrelated later death invalidates earlier missed entitlement");
 (p,player,item)=Fresh();p.TryConsumeRespawn(item,player);p.FailOn=p.Writes+1;Revive(p,player);Check(player.metabolism.calories.value==10&&p.respawnStorageFailed,"claim write failure grants no metabolism change");
 (p,player,item)=Fresh();player.Cancel=true;player.BeforeDeath=()=>{player.inventory.containerMain.Reject=true;player.inventory.containerBelt.Reject=true;};p.TryConsumeRespawn(item,player);var uid=item.uid;
 Check(p.Count(player)==0&&p.respawnEscrow[1].uid==uid&&p.respawnStore.Players[1].State=="refunding","full refund keeps same detached UID");p=p.Reload();player.inventory.containerMain.Reject=false;p.RetryRespawnRefunds();Check(p.Count(player)==1&&player.inventory.containerMain.Items.Single().uid==uid,"normal reload refunds same UID after space available");p.RetryRespawnRefunds();Check(p.Count(player)==1,"refund retry never duplicates");
 (p,player,item)=Fresh();player.Cancel=true;player.BeforeDeath=()=>{player.inventory.containerMain.Reject=true;player.inventory.containerBelt.Reject=true;};p.TryConsumeRespawn(item,player);item.Remove();p=p.Reload();Check(p.respawnStore.Players[1].State=="review"&&!Item.All.Any(),"missing refund UID audited, never recreated");
 (p,player,item)=Fresh();player.Cancel=true;p.FailOn=2;p.TryConsumeRespawn(item,player);Check(p.Count(player)==1&&!player.Dead,"refund journal failure still returns the same live item");
 (p,player,item)=Fresh();p.effectPatchesReady=false;Check(!p.TryConsumeRespawn(item,player)&&p.Count(player)==1&&player.DeathCalls==0,"missing native consume interception prevents charging");
 (p,player,item)=Fresh();player.Wounded=true;Check(!p.TryConsumeRespawn(item,player)&&p.Count(player)==1,"wounded cannot consume");player.Wounded=false;var owner=player.inventory.containerMain.Owner;player.inventory.containerMain.Owner=new BasePlayer{userID=2};Check(!p.TryConsumeRespawn(item,player)&&item.amount==1,"foreign item cannot be consumed");player.inventory.containerMain.Owner=owner;item.Id="native.tea";Check(EffectConsumePatch.Prefix(item,player),"vanilla tea path preserved");
 (p,player,item)=Fresh();player.Die(new HitInfo(player,player,Rust.DamageType.Suicide,1));Revive(p,player);Check(player.metabolism.calories.value==10&&p.Count(player)==1,"ordinary kill has no medicine benefit");
 (p,player,item)=Fresh();p.TryConsumeRespawn(item,player);p.ResetRespawnState();Revive(p,player);Check(player.metabolism.calories.value==10&&p.respawnStore.Players.Count==0,"wipe never restores prior entitlement");
 (p,player,item)=Fresh(3,GlassId);player.health=1000;player.Ceiling=1000;player.metabolism.calories.value=123;player.metabolism.hydration.value=45;
 bool glassExempt=true;player.DuringDeath=()=>{glassExempt=p.IsZaoDrugDeathExperienceExempt(player,p.respawnDeaths[1]);};
 Check(!EffectConsumePatch.Prefix(item,player)&&player.Dead&&p.Count(player,GlassId)==2,"glass native use consumes exactly one stacked item");
 Check(!glassExempt&&p.respawnStore.Players[1].SavedHealth==1000,"glass snapshot persisted before native death, no sodium XP exemption");
 p=p.Reload();Revive(p,player);Check(player.health==1000&&player.metabolism.calories.value==123&&player.metabolism.hydration.value==45,"glass hot reload restores original actual health/food/water");
 player.health=300;player.metabolism.calories.value=12;p.RespawnPlayerRespawned(player);p.RespawnPlayerConnected(player);Check(player.health==300&&player.metabolism.calories.value==12,"glass duplicate callbacks/reconnect never reapply");
 (p,player,item)=Fresh(1,GlassId);player.health=350;player.Ceiling=1000;p.TryConsumeRespawn(item,player);Revive(p,player);Check(player.health==350,"partially healed blue-pill player is not filled to 1000");
 (p,player,item)=Fresh(1,GlassId);player.health=10000;player.Ceiling=10000;p.TryConsumeRespawn(item,player);p.SettleEffects=b=>b.Ceiling=100;Revive(p,player);Check(player.health==100,"effect time settled before current ceiling clamps saved health");
 (p,player,item)=Fresh(1,GlassId);player.health=10000;player.Ceiling=10000;p.TryConsumeRespawn(item,player);Revive(p,player);Check(player.health==10000,"valid giant-pill health retained without artificial 1000 cap");
 (p,player,item)=Fresh(1,GlassId);player.metabolism.calories.value=450;player.metabolism.hydration.value=220;p.TryConsumeRespawn(item,player);player.metabolism.calories.max=100;player.metabolism.hydration.max=80;Revive(p,player);Check(player.metabolism.calories.value==100&&player.metabolism.hydration.value==80,"food/water obey changed effective caps");
 (p,player,item)=Fresh(1,GlassId);player.metabolism.calories.value=0;player.metabolism.hydration.value=0;p.TryConsumeRespawn(item,player);Revive(p,player);Check(player.metabolism.calories.value==0&&player.metabolism.hydration.value==0,"glass does not give sodium's free refill");
 (p,player,item)=Fresh(1,GlassId);player.Cancel=true;Check(!p.TryConsumeRespawn(item,player)&&p.Count(player,GlassId)==1&&ReferenceEquals(item,player.inventory.containerMain.Items.Single()),"cancelled glass death refunds exact glass, not sodium");
 (p,player,item)=Fresh(3,GlassId);player.ThrowBefore=true;p.TryConsumeRespawn(item,player);Check(p.Count(player,GlassId)==3&&!Item.All.Any(i=>i.Id==SodiumId),"glass stack exception refunds same medicine identity");
 (p,player,item)=Fresh(1,GlassId);player.Cancel=true;player.BeforeDeath=()=>{player.inventory.containerMain.Reject=true;player.inventory.containerBelt.Reject=true;};p.TryConsumeRespawn(item,player);uid=item.uid;p=p.Reload();player.inventory.containerMain.Reject=false;p.RetryRespawnRefunds();Check(p.Count(player,GlassId)==1&&player.inventory.containerMain.Items.Single().uid==uid,"glass pending refund retains exact UID over reload");
 (p,player,item)=Fresh(1,GlassId);p.FailOn=1;p.TryConsumeRespawn(item,player);Check(player.DeathCalls==0&&p.Count(player,GlassId)==1,"glass initial storage failure no death/item loss");
 (p,player,item)=Fresh(1,GlassId);player.health=float.NaN;Check(!p.TryConsumeRespawn(item,player)&&p.Count(player,GlassId)==1,"invalid saved health cannot consume");
 (p,player,item)=Fresh(1,GlassId);p.TryConsumeRespawn(item,player);p.FailOn=p.Writes+1;Revive(p,player);Check(player.health==50&&player.metabolism.calories.value==10,"glass claim journal failure restores nothing");
 (p,player,item)=Fresh(1,GlassId);p.TryConsumeRespawn(item,player);player.Dead=false;player.respawnId="later.life";player.Die(new HitInfo(player,player,Rust.DamageType.Generic,1));Revive(p,player);Check(player.health==50&&player.metabolism.calories.value==10,"unrelated later death cannot recover old glass snapshot");
 (p,player,item)=Fresh(1,GlassId);p.TryConsumeRespawn(item,player);var sodium=new Item{Id=SodiumId};player.Dead=false;player.respawnId="interrupted.life";Attach(sodium,player.inventory.containerMain);Check(!p.TryConsumeRespawn(sodium,player)&&p.Count(player)==1,"pending glass receipt cannot be replaced by sodium charge");
 (p,player,item)=Fresh();p.TryConsumeRespawn(item,player);var legacy=JObject.Parse(p.Durable);legacy["Version"]=1;var old=(JObject)legacy["Players"]["1"];foreach(var key in new[]{"ItemId","SavedHealth","SavedCalories","SavedHydration"})old.Remove(key);p.Durable=legacy.ToString();p=p.Reload(false);Revive(p,player);Check(p.respawnStore.Version==2&&player.health==50&&player.metabolism.calories.value==500,"version-1 dead sodium receipt migrates without preserving health");
 bool rejected=false;try{ValidateRespawnStore(new RespawnStore{Version=99});}catch{rejected=true;}Check(rejected,"unknown storage version fails closed");
 (p,player,item)=Fresh(1,GlassId);p.TryConsumeRespawn(item,player);p.respawnStore.Players[1].SavedHealth=null;rejected=false;try{ValidateRespawnStore(p.respawnStore);}catch{rejected=true;}Check(rejected,"missing glass snapshot fails closed");
 p.respawnStore.Players[1].SavedHealth=float.PositiveInfinity;rejected=false;try{ValidateRespawnStore(p.respawnStore);}catch{rejected=true;}Check(rejected,"nonfinite glass snapshot fails closed");
 Console.WriteLine("PASS: "+checks+" production one-shot consume/death/refund/respawn/recovery checks; native integration pending.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    fragment = (ROOT/'src/zao-pills/ZaoPills.Respawn.cs').read_text()
    effects = (ROOT/'src/zao-pills/ZaoPills.Effects.cs').read_text()
    start = effects.index('private static class EffectConsumePatch')
    opening = effects.index('{', start)
    depth, end = 1, opening+1
    while depth:
        depth += (effects[end]=='{') - (effects[end]=='}')
        end += 1
    storage=fragment.index('        private bool WriteRespawnState(');storage_end=fragment.index('        private void StartRespawn()',storage)
    fragment=fragment[:storage]+'''        private bool WriteRespawnState(ulong playerId=0,bool force=false) {
            if(respawnLoadFailed||respawnStorageFailed)return false;
            try{if(string.IsNullOrEmpty(respawnStore.Epoch))respawnStore.Epoch=Guid.NewGuid().ToString("N");WriteJsonAtomically(RespawnStatePath,respawnStore);return true;}
            catch(Exception){respawnStorageFailed=true;return false;}
        }
'''+fragment[storage_end:]
    code = STUBS + fragment + (ROOT/'src/shared/RecordJournal.cs').read_text() + effects[start:end] + TESTS
    with tempfile.TemporaryDirectory(prefix='zao-respawn-checks-') as directory:
        work = Path(directory)
        (work/'Program.cs').write_text(code)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>'+str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll')+'</HintPath></Reference></ItemGroup></Project>'
        (work/'Test.csproj').write_text(project)
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)


if __name__ == '__main__':
    main()
