#!/usr/bin/env python3
"""Run production menghan members and emitted IL against clock/bag fixtures.

Also checks installed Rust IL: raw spawn timer guard, death wait and blocked
respawn locations. Harmony callbacks are called directly: Carbon's Mono-only
Harmony cannot patch a .NET SDK process. No runtime plugin or players are changed.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('runtime_checks', ROOT / 'tools/test-zao-pills-runtime.py')
runtime = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runtime)

FIXTURE = r'''
using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.IO;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Mono.Cecil;
public static class Time { public static double realtimeSinceStartupAsDouble; public static float realtimeSinceStartup => (float)realtimeSinceStartupAsDouble; }
public struct NetworkableId { public int Value; public NetworkableId(int n){Value=n;} }
public class EnvSync { public bool IsDestroyed; }
public class BasePlayer {
 public ulong userID=1; public bool IsConnected=true,IsNpc,Dead,Sleeping,Wounded,IsRestrained,CanRespawnNow=true; public int Options,Updates;
 public static List<BasePlayer> activePlayerList=new List<BasePlayer>();
 public static BasePlayer FindByID(ulong id)=>activePlayerList.FirstOrDefault(p=>p.userID==id);
 public bool IsDead()=>Dead; public bool IsSleeping()=>Sleeping;public bool IsWounded()=>Wounded;
 public bool CanInteract()=>true;public bool IsDucked()=>false;
 public void SendRespawnOptions(){Options++;}public void SendNetworkUpdate(){Updates++;}
 public void SignalBroadcast(BaseEntity.Signal s,string n){}
 public class Meta{public int Consumed;public void MarkConsumption(){Consumed++;}}public Meta metabolism=new Meta();
}
public class BaseEntity {public enum Signal{Gesture}}
public struct Vector3 {public Vector3(float x,float y,float z){}public static Vector3 zero;}
public class GameObjectRef {public bool isValid;public string resourcePath;}
public static class Effect {public static class server{public static void Run(string a,BasePlayer p,uint n,Vector3 v,Vector3 w){}}}
public class ItemModConsume {public string eatGesture;public bool CanDoAction(Item i,BasePlayer p)=>true;public GameObjectRef GetConsumeEffect()=>null;}
public class ItemInfo {public T GetComponent<T>() where T:new()=>new T();}
public class Item {public int amount=3,Debited,Dirty;public string Id;public bool Removed;public BasePlayer Owner;public ItemInfo info=new ItemInfo();
 public BasePlayer GetOwnerPlayer()=>Owner;public void ReduceItemOwnership(int n){Debited+=n;}public void Remove(){Removed=true;}public void MarkDirty(){Dirty++;}}
public static class CuiHelper{public static void DestroyUi(BasePlayer p,string n){}}
public class SleepingBag {
 public static List<SleepingBag> All=new List<SleepingBag>();public ulong deployerUserID=1;public bool isStatic,IsDestroyed,Blocked;public NetworkableId Id;
 internal float unlockTime=300;public Dictionary<ulong,float> PerPlayer=new Dictionary<ulong,float>();public int Seconds=300;
 [MethodImpl(MethodImplOptions.NoInlining)]public float GetUnlockSeconds(ulong playerID)=>ZaoPills.UnlockView(this,playerID,Math.Max(0,Math.Max(unlockTime,PerPlayer.GetValueOrDefault(playerID))-Time.realtimeSinceStartup));
 [MethodImpl(MethodImplOptions.NoInlining)]public bool ValidForPlayer(ulong playerID,bool ignoreTimers){ZaoPills.ValidityView(this,playerID,ref ignoreTimers);return deployerUserID==playerID&&(ignoreTimers||unlockTime<Time.realtimeSinceStartup);}
 [MethodImpl(MethodImplOptions.NoInlining)]public static bool SpawnPlayer(BasePlayer player,NetworkableId sleepingBag){
  foreach(var bag in All){
   if(bag.ValidForPlayer(player.userID,false)&&bag.Id.Value==sleepingBag.Value&&ZaoPills.SpawnTimer(player,bag)){
    if(bag.Blocked)return false;
    player.Dead=false;
    foreach(var owned in All.Where(b=>b.deployerUserID==player.userID))owned.unlockTime=Time.realtimeSinceStartup+owned.Seconds;
    return true;
   }
  }return false;
 }
 public static bool TrySpawnPlayer(BasePlayer p,NetworkableId id)=>p.IsDead()&&p.CanRespawnNow&&SpawnPlayer(p,id);
}
public class StaticRespawnArea:SleepingBag{}
public class CamperBag:SleepingBag{}
public class ZaoPills {
 private bool ready=true,effectPatchesReady=true,effectPaused,effectLoadingFailed,effectPersistenceFailed,durabilityReady=true;
 private EnvSync effectEnvironment;
 private EffectStore effectStore=new EffectStore();
 private HashSet<ulong> effectDirtyPlayers=new HashSet<ulong>();
 private Dictionary<ulong,double> effectOnlineClocks=new Dictionary<ulong,double>();
 private Dictionary<ulong,string> effectCancelRequests=new Dictionary<ulong,string>();
 private HashSet<ulong> effectOpenPanels=new HashSet<ulong>(),effectVisionShown=new HashSet<ulong>(),effectButtonShown=new HashSet<ulong>();
 private Dictionary<string,JObject> items,drugs;private Dictionary<string,List<JObject>> effectsByDrug;private JObject package;
 private const string EffectDataPath="Effects",EffectConfirmPanel="Confirm";
 private bool failWrite;private string saved;private int writes,notices;
 private void PrintError(string s){}
 private void WriteJsonAtomically(string p,object data){if(failWrite)throw new IOException("fixture write failure");saved=JsonConvert.SerializeObject(data);writes++;}
 // Injected writer for native bag behavior; actual journal/files run in test-zao-effects-persistence.py.
 private bool WriteEffectState(ulong playerId=0,bool force=false){
  if(effectLoadingFailed||effectPersistenceFailed)return false;
  try{WriteJsonAtomically(EffectDataPath,effectStore);effectDirtyPlayers.Clear();return true;}
  catch{effectPersistenceFailed=true;return false;}
 }
 private IEnumerable<JObject> Rows(string n)=>package[n].OfType<JObject>();
 private bool IsCustom(Item i)=>i!=null&&items.ContainsKey(i.Id);private string ItemId(Item i)=>i.Id;
 private void Notice(BasePlayer p,string text){notices++;}
 private string Msg(string key,Dictionary<string,string> values=null)=>key;
 private string EffectTime(double d)=>d.ToString();
 private void ApplyEffectVisuals(BasePlayer p){}private void SendRealEnvironment(BasePlayer p){}
 private void RefreshEffectAttire(BasePlayer p){}private void ClampEffectHealth(BasePlayer p){}
 private void ShowEffectPanel(BasePlayer p){}private void DestroyEffectUi(BasePlayer p){}private void AddEffectInventoryButton(BasePlayer p){}
 private void AdvanceDurabilityRepair(BasePlayer p,ActiveDrug a,double elapsed){}
 private Dictionary<string,string> EffectTemplateValues(BasePlayer p,ActiveDrug a)=>new Dictionary<string,string>();
 private void ShowEffectReminder(BasePlayer p,string text){}
 // PRODUCTION
 public static float UnlockView(SleepingBag bag,ulong id,float value){SleepBagUnlockPatch.Postfix(bag,id,true,ref value);return value;}
 public static void ValidityView(SleepingBag bag,ulong id,ref bool ignore){SleepBagValidityPatch.Prefix(bag,id,true,ref ignore);}
 public static Func<BasePlayer,SleepingBag,bool> SpawnTimer;
 private static List<CodeInstruction> RawGuard()=>new List<CodeInstruction>{new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_1),new CodeInstruction(System.Reflection.Emit.OpCodes.Ldfld,sleepBagUnlockField),new CodeInstruction(System.Reflection.Emit.OpCodes.Call,AccessTools.PropertyGetter(typeof(Time),nameof(Time.realtimeSinceStartup))),new CodeInstruction(System.Reflection.Emit.OpCodes.Clt),new CodeInstruction(System.Reflection.Emit.OpCodes.Ret)};
 private void EnableFixture(){
  var method=new System.Reflection.Emit.DynamicMethod("MenghanRawSpawnGuard",typeof(bool),new[]{typeof(BasePlayer),typeof(SleepingBag)},typeof(ZaoPills),true);
  var il=method.GetILGenerator();var code=RawGuard();code[1].labels.Add(il.DefineLabel());
  foreach(var instruction in RewriteSleepBagSpawn(code)){
   foreach(var label in instruction.labels)il.MarkLabel(label);
   if(instruction.operand is MethodInfo m)il.Emit(instruction.opcode,m);
   else if(instruction.operand is FieldInfo f)il.Emit(instruction.opcode,f);
   else if(instruction.operand==null)il.Emit(instruction.opcode);
   else throw new Exception("Unexpected guard operand");
  }
  SpawnTimer=(Func<BasePlayer,SleepingBag,bool>)method.CreateDelegate(typeof(Func<BasePlayer,SleepingBag,bool>));
  sleepBagHost=this;sleepBagReady=true;
 }
 private static int checks;
 private static void Check(bool yes,string name){if(!yes)throw new Exception(name);checks++;}
 private Item Pill(BasePlayer p,int q=1,int amount=3)=>new Item{Owner=p,Id="sleep_bag.q"+q,amount=amount};
 private ActiveDrug Buff(BasePlayer p,int q=1,double remaining=100){
  var active=EffectFromDefinition(drugs["sleep_bag.q"+q]);active.Remaining=remaining;
  PlayerEffects(p.userID,true)["sleep_bag"]=active;effectOnlineClocks[p.userID]=Time.realtimeSinceStartupAsDouble;return active;
 }
 private void Reset(BasePlayer p){
  ready=effectPatchesReady=durabilityReady=true;effectPaused=effectLoadingFailed=effectPersistenceFailed=failWrite=false;
  effectStore=new EffectStore();effectOnlineClocks.Clear();p.IsConnected=true;p.Dead=false;p.CanRespawnNow=true;
 }
 private void NativeContract(string root){
  using var module=ModuleDefinition.ReadModule(Path.Combine(root,"RustDedicated_Data/Managed/Assembly-CSharp.dll"));
  var type=module.Types.Single(t=>t.Name=="SleepingBag");
  var spawn=type.Methods.Single(m=>m.Name=="SpawnPlayer");
  var code=spawn.Body.Instructions;var timer=code.Where(i=>i.OpCode==Mono.Cecil.Cil.OpCodes.Ldfld&&i.Operand is FieldReference f&&f.DeclaringType.Name=="SleepingBag"&&f.Name=="unlockTime").ToList();
  Check(timer.Count==1,"installed Rust has exactly one raw timer comparison");
  Check(timer[0].Next.Operand is MethodReference time&&time.Name=="get_realtimeSinceStartup"&&timer[0].Next.Next.OpCode==Mono.Cecil.Cil.OpCodes.Clt,"installed raw timer pattern is exact");
  foreach(string name in new[]{"ValidForPlayer","GetRespawnState","RespawnAt","SetBagTimer"})
   Check(code.Any(i=>i.Operand is MethodReference m&&m.Name==name),"original spawn retains "+name);
  var attempt=type.Methods.Single(m=>m.Name=="TrySpawnPlayer");
  foreach(string name in new[]{"IsDead","CanRespawn","SpawnPlayer","MarkRespawn"})
   Check(attempt.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.Name==name),"original attempt retains "+name);
  var state=type.Methods.Single(m=>m.Name=="GetRespawnState");
  Check(state.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.DeclaringType.Name=="TriggerNoRespawnZone"),"blocked activity zones stay native");
  Check(state.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.DeclaringType.Name=="WaterLevel"),"submerged spawn restriction stays native");
  var playerType=module.Types.Single(t=>t.Name=="BasePlayer");var options=playerType.Methods.Single(m=>m.Name=="GetRespawnOptionsForPlayer");
  Check(options.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.Name=="GetUnlockSeconds"),"native death menu uses patched player-specific cooldown query");
 }
 private void Test(string root){
  package=JObject.Parse(File.ReadAllText(Path.Combine(root,"config-templates/zao-pills/ZaoPills.json")));
  items=Rows("items").ToDictionary(r=>S(r,"item_id"));drugs=Rows("drugs").ToDictionary(r=>S(r,"drug_id"));
  effectsByDrug=Rows("drug_effects").GroupBy(r=>S(r,"drug_id")).ToDictionary(g=>g.Key,g=>g.ToList());
  NativeContract(root);
  var p=new BasePlayer();var other=new BasePlayer{userID=2};BasePlayer.activePlayerList.AddRange(new[]{p,other});
  var bag=new SleepingBag{Id=new NetworkableId(1)};var bed=new SleepingBag{Id=new NetworkableId(2),Seconds=120};var foreign=new SleepingBag{Id=new NetworkableId(3),deployerUserID=2};
  SleepingBag.All.AddRange(new[]{bag,bed,foreign});Time.realtimeSinceStartupAsDouble=10;
  EnableFixture();Check(sleepBagReady,"production prefix/postfix callbacks and rewritten timer guard wired into fixture");
  Check(bag.GetUnlockSeconds(1)==290&&!bag.ValidForPlayer(1,false),"no drug keeps native cooldown");
  for(int q=1;q<=4;q++){
   Reset(p);var pill=Pill(p,q);Check((bool)EffectItemAction(pill,"consume",p)==false,"custom tea suppresses native consume path");
   var a=PlayerEffects(1)["sleep_bag"];Check(a.FreeSleepBags&&a.Quality==q,"actual effect definition activates all grades");
   Check(a.Remaining==new[]{3600,7200,14400,43200}[q-1],"actual configured online duration");
   Check(pill.amount==2&&pill.Debited==1,"consume exactly one formal medicine");
   Check(bag.GetUnlockSeconds(1)==0&&bed.GetUnlockSeconds(1)==0,"existing bag and bed cooldown removed");
   Check(foreign.GetUnlockSeconds(2)==290&&foreign.GetUnlockSeconds(1)==290,"no benefit for other owners/public borrowers");
   Check(bag.unlockTime==300&&bed.unlockTime==300,"consumption and queries do not change native timers");
  }
  float skipped=123;SleepBagUnlockPatch.Postfix(bag,1,false,ref skipped);Check(skipped==123,"another prefix skipping original query retains its result");
  bool ignore=false;SleepBagValidityPatch.Prefix(bag,1,false,ref ignore);Check(!ignore,"another prefix skipping original validation is preserved");
  Reset(p);var old=Buff(p,3,70);var low=Pill(p,1);int before=writes;
  Check(!TryConsumeEffect(low,p,drugs[low.Id])&&low.amount==3&&writes==before&&PlayerEffects(1)["sleep_bag"]==old,"lower quality neither consumes nor replaces");
  var same=Pill(p,3);Check(TryConsumeEffect(same,p,drugs[same.Id])&&PlayerEffects(1)["sleep_bag"].Remaining==14400&&PlayerEffects(1)["sleep_bag"].InstanceId!=old.InstanceId,"same quality refreshes with new instance");
  var higher=Pill(p,4);Check(TryConsumeEffect(higher,p,drugs[higher.Id])&&PlayerEffects(1)["sleep_bag"].Remaining==43200,"higher quality replaces");
  var life=new ActiveDrug{GroupId="life_boost",Remaining=500,MaxHealth=1000};PlayerEffects(1)["life_boost"]=life;
  Check(TryConsumeEffect(Pill(p,4),p,drugs["sleep_bag.q4"])&&PlayerEffects(1)["life_boost"]==life,"other buff groups coexist");
  Reset(p);old=Buff(p,1,70);failWrite=true;var failed=Pill(p,4);
  Check(!TryConsumeEffect(failed,p,drugs[failed.Id])&&failed.amount==3&&PlayerEffects(1)["sleep_bag"]==old,"failed persistence rolls back and preserves item");
  Check(effectPersistenceFailed&&bag.GetUnlockSeconds(1)==290,"storage outage removes cooldown bypass");
  failWrite=false;Check(!WriteEffectState()&&bag.GetUnlockSeconds(1)==290,"uncertain storage stays closed until reload rather than overwriting evidence");
  effectPersistenceFailed=false;Check(WriteEffectState()&&bag.GetUnlockSeconds(1)==0,"simulated healthy reload restores remaining effect");
  Reset(p);sleepBagReady=false;var unavailable=Pill(p);
  Check(!TryConsumeEffect(unavailable,p,drugs[unavailable.Id])&&unavailable.amount==3,"patch outage prevents medicine consumption");sleepBagReady=true;
  Reset(p);Buff(p);bag.unlockTime=300;bed.unlockTime=300;foreign.unlockTime=300;p.Dead=true;p.CanRespawnNow=false;
  Check(!SleepingBag.TrySpawnPlayer(p,bag.Id)&&p.IsDead(),"death screen wait is never bypassed");p.CanRespawnNow=true;
  Check(SleepingBag.TrySpawnPlayer(p,bag.Id)&&!p.IsDead(),"emitted production spawn timer guard accepts active drug");
  Check(bag.unlockTime==310&&bed.unlockTime==130&&foreign.unlockTime==300,"native use/shared timers still advance for owner only");
  Check(bag.GetUnlockSeconds(1)==0&&bed.GetUnlockSeconds(1)==0,"same and shared respawn points stay usable");
  p.Dead=true;bag.Blocked=true;Check(!SleepingBag.TrySpawnPlayer(p,bag.Id),"blocked location still rejects spawn");bag.Blocked=false;
  Check(!SleepingBag.TrySpawnPlayer(p,foreign.Id),"foreign bag cannot be used with buff");
  var fresh=new SleepingBag{Id=new NetworkableId(4),unlockTime=900};SleepingBag.All.Add(fresh);
  Check(fresh.GetUnlockSeconds(1)==0&&fresh.ValidForPlayer(1,false),"newly placed owned bag immediately eligible");
  fresh.deployerUserID=2;Check(!fresh.ValidForPlayer(1,false)&&fresh.GetUnlockSeconds(2)==890,"reassignment follows current owner, not old consumer");
  foreach(var excluded in new SleepingBag[]{new StaticRespawnArea(),new CamperBag(),new SleepingBag{isStatic=true},new SleepingBag{IsDestroyed=true}})
   Check(!SleepBagBypass(excluded,1),"special/unavailable respawn point excluded");
  bag.PerPlayer[1]=1000;Check(bag.GetUnlockSeconds(1)==0,"owned per-player cooldown also hidden");
  var active=PlayerEffects(1)["sleep_bag"];active.Remaining=1;int updates=p.Options;
  Time.realtimeSinceStartupAsDouble=11;
  Check(bag.GetUnlockSeconds(1)==989,"expiry settles before query and restores remaining per-player timer");
  Check(p.Options==updates+1,"expiry on death screen refreshes native respawn choices");
  Check(bag.unlockTime==310&&bag.PerPlayer[1]==1000,"expiry does not reset either native timer");
  bag.PerPlayer.Clear();bag.unlockTime=0;Check(bag.GetUnlockSeconds(1)==0,"elapsed native cooldown is not restarted at expiry");
  Reset(p);Time.realtimeSinceStartupAsDouble=20;active=Buff(p,1,50);Time.realtimeSinceStartupAsDouble=25;p.Dead=true;
  EffectPlayerDied(p);Check(PlayerEffects(1)["sleep_bag"]==active&&active.Remaining==45,"death preserves instance and settles online time");
  Time.realtimeSinceStartupAsDouble=30;EffectPlayerDisconnected(p);p.IsConnected=false;
  Check(active.Remaining==40&&!SleepBagBypass(bag,1),"disconnect settles once and removes offline bypass");
  Time.realtimeSinceStartupAsDouble=1000;p.IsConnected=true;EffectPlayerConnected(p);
  Check(active.Remaining==40&&SleepBagBypass(bag,1),"offline interval is paused on reconnect");
  var restored=JsonConvert.DeserializeObject<EffectStore>(saved);Check(restored.Players[1]["sleep_bag"].FreeSleepBags,"saved snapshot retains cooldown capability");
  StopSleepBags();Check(!sleepBagReady&&bag.GetUnlockSeconds(1)==Math.Max(0,bag.unlockTime-1000),"unload restores native query");
  effectStore=restored;effectOnlineClocks.Clear();effectOnlineClocks[1]=Time.realtimeSinceStartupAsDouble;EnableFixture();
  Check(sleepBagReady&&SleepBagBypass(bag,1)&&PlayerEffects(1)["sleep_bag"].Remaining==40,"reload restores saved remaining buff");
  old=PlayerEffects(1)["sleep_bag"];p.Dead=false;EndEffect(p,old);
  Check(!SleepBagBypass(bag,1)&&PlayerEffects(1)==null,"active cancellation restores native rules");
  Reset(p);Buff(p);Action[] disable={()=>ready=false,()=>effectPatchesReady=false,()=>effectPaused=true,()=>effectLoadingFailed=true,()=>effectPersistenceFailed=true,()=>p.IsConnected=false,()=>p.IsNpc=true};
  foreach(var action in disable){Reset(p);p.IsNpc=false;Buff(p);action();Check(!SleepBagBypass(bag,1),"module/player failure cannot grant bypass");}p.IsNpc=false;
  var original=RawGuard();
  var rewritten=RewriteSleepBagSpawn(original.Select(i=>new CodeInstruction(i))).ToList();
  Check(rewritten.Count==original.Count+1,"only player argument and raw timer read changed");
  Check(rewritten.Count(i=>i.Calls(AccessTools.Method(typeof(ZaoPills),nameof(SleepBagSpawnUnlock))))==1,"one selective timer replacement");
  foreach(var malformed in new[]{original.Where(i=>!i.LoadsField(sleepBagUnlockField)).ToList(),original.Concat(original).ToList()}){
   bool refused=false;try{RewriteSleepBagSpawn(malformed.Select(i=>new CodeInstruction(i))).ToList();}catch(InvalidOperationException){refused=true;}
   Check(refused,"changed IL fails closed rather than bypassing more gates");
  }
  var badComparison=RawGuard();badComparison[3].opcode=System.Reflection.Emit.OpCodes.Cgt;bool rejected=false;
  try{RewriteSleepBagSpawn(badComparison).ToList();}catch(InvalidOperationException){rejected=true;}
  Check(rejected,"changed timer comparison fails closed");
  StopSleepBags();Console.WriteLine($"PASS: {checks} production menghan/callback/emitted-IL/native-contract checks; Carbon patch loading remains an in-game check.");
 }
 public static void Main(string[] args){new ZaoPills().Test(args[0]);}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    effects = (ROOT / 'src/zao-pills/ZaoPills.Effects.cs').read_text()
    core = (ROOT / 'src/zao-pills/ZaoPills.Core.cs').read_text()
    members = (ROOT / 'src/zao-pills/ZaoPills.SleepBags.cs').read_text()
    members += ''.join(runtime.block(effects, n, True) for n in ('ActiveDrug', 'EffectStore'))
    members += ''.join(runtime.block(effects, n) for n in ('PlayerEffects', 'AdvancePlayerEffects', 'DecideEffectReminder', 'EffectFromDefinition', 'EffectRendererAvailable', 'EffectPriority', 'EffectItemAction', 'TryConsumeEffect', 'EffectDisplayName', 'EndEffect', 'EffectPlayerDied', 'EffectPlayerConnected', 'EffectPlayerDisconnected'))
    members += 'private enum EffectReminderDecision { Ignore, RecordSilently, Notify }\n'
    members += ''.join(runtime.block(core, n) for n in ('S', 'I', 'F'))
    with tempfile.TemporaryDirectory(prefix='zao-menghan-tests-') as folder:
        work = Path(folder)
        (work / 'Program.cs').write_text(FIXTURE.replace('// PRODUCTION', members))
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        refs = [(ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'), (ROOT / 'carbon/managed/lib/0Harmony.dll'), (ROOT / 'carbon/managed/lib/Mono.Cecil.dll')]
        references = ''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in refs)
        (work / 'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><NoWarn>0649;1701</NoWarn></PropertyGroup><ItemGroup>' + references + '</ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Tests.csproj'), '--verbosity', 'quiet', '--', str(ROOT)], check=True)


if __name__ == '__main__':
    main()
