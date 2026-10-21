#!/usr/bin/env python3
"""Exercise production mining callbacks and PVE guards with deterministic C# fixtures.

Models the installed native DoGather ordering (including its non-gathering recursive
OnAttacked call). Uses real member code and checked-in source rows, without booting
Rust. This verifies behavior, not live Harmony/Carbon hook installation.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
ROOT = Path(__file__).resolve().parents[1]


def member(source, marker):
    start = source.index(marker)
    body = source.index('{', start)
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
using System.Reflection;
using Newtonsoft.Json.Linq;
public class BaseEntity {
 public string PrefabName, Key; public ulong OwnerID; public bool IsDestroyed;
 public Dictionary<Type,object> Components=new Dictionary<Type,object>();
 public T GetComponent<T>() where T:class => this is T t?t:Components.TryGetValue(typeof(T),out var v)?v as T:null;
}
// Match the installed native inheritance. An ore is deliberately NOT a combat entity.
public class ResourceEntity:BaseEntity { }
public class OreResourceEntity:ResourceEntity { }
public class BaseCombatEntity:BaseEntity { public bool Dead; public bool IsDead()=>Dead; }
public class BasePlayer:BaseCombatEntity {
 public ulong userID=1,currentTeam; public bool IsNpc,IsConnected=true,Safe;
 public bool InSafeZone()=>Safe;
}
public class AttackEntity { }
public class BaseMelee:AttackEntity { }
public class Jackhammer:BaseMelee { }
public class Spawnable { public object Population; }
public class SpawnPointInstance { public object parentSpawnPointUser; }
public class ResourceDispenser {
 public enum GatherType { Tree,Ore,Flesh }
 public BaseEntity Entity; public GatherType gatherType=GatherType.Ore; public float fractionRemaining=1;
 public T GetComponent<T>() where T:class => Entity.GetComponent<T>();
}
public class DamageList { public void Set(Rust.DamageType t,float n){} }
namespace Rust { public enum DamageType { Slash } }
public class HitInfo {
 public BaseEntity Initiator,HitEntity; public BasePlayer InitiatorPlayer=>Initiator as BasePlayer;
 public AttackEntity Weapon; public bool CanGather=true,DidGather; public DamageList damageTypes=new DamageList();
}
public class Item { public int amount=1; public bool Custom; }
public class RelationshipManager {
 public static RelationshipManager ServerInstance=new RelationshipManager();
 public class Team { public List<ulong> members=new List<ulong>(); }
 public Team CurrentTeam; public Team FindTeam(ulong n)=>CurrentTeam;
}
public class PvePlugin {
 public bool IsLoaded=true,Allowed=true; public int Checked;
 private bool AllowDamage(BaseEntity entity,HitInfo hit) { Checked++; return Allowed; }
}
public class LootPlugin { public bool IsLoaded=true; public object Decision; public object Call(string hook,params object[] args)=>Decision; }
public class LootableCorpse:BaseCombatEntity { }
public static class Interface {
 public static object DamageDecision,LootDecision;
 public static object CallHook(string name,params object[] args)=>name=="CanEntityTakeDamage"?DamageDecision:LootDecision;
}
public static class AccessTools {
 public static FieldInfo Field(Type t,string n)=>t.GetField(n,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
 public static PropertyInfo Property(Type t,string n)=>t.GetProperty(n,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
 public static MethodInfo Method(Type t,string n,Type[] args)=>t.GetMethod(n,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance,null,args,null);
}
namespace UnityEngine { public static class Random { public static float value=>0.5f; } }
public class ZaoPills {
 private static ZaoPills harvestInstance;
 private bool ready=true,FailSave;
 private PvePlugin TruePVE=new PvePlugin(); private LootPlugin PreventLooting=new LootPlugin();
 private bool ProtectionReady()=>TruePVE!=null&&TruePVE.IsLoaded&&PreventLooting.IsLoaded;
 private class HarvestData {
  public HashSet<string> Settled=new HashSet<string>(); public Dictionary<string,CorpseSource> Corpses=new Dictionary<string,CorpseSource>();
 }
 private HarvestData harvestData=new HarvestData(); private bool harvestDirty;
 private readonly Dictionary<string,HashSet<string>> harvestSettledByEntity=new Dictionary<string,HashSet<string>>();
 private readonly LinkedList<string> harvestTracked=new LinkedList<string>();
 private readonly Dictionary<string,LinkedListNode<string>> harvestTrackedNodes=new Dictionary<string,LinkedListNode<string>>();
 private Dictionary<ResourceDispenser,HarvestGather> activeGathers=new Dictionary<ResourceDispenser,HarvestGather>();
 private bool HarvestReady=>ready&&harvestData!=null;
 private JObject cfg; private JObject Settings=> (JObject)cfg["settings"];
 private IEnumerable<JObject> Rows(string n)=>((JArray)cfg[n]).OfType<JObject>();
 private static string S(JToken row,string k)=>row[k]?.ToString()??"";
 private static bool B(JToken row,string k,bool fallback=false)=>row[k]==null?fallback:row[k].Type==JTokenType.Boolean?(bool)row[k]:row[k].ToString()=="1";
 private static int I(JToken row,string k,int fallback=0)=>row[k]==null?fallback:int.Parse(row[k].ToString(),CultureInfo.InvariantCulture);
 private static float F(JToken row,string k,float fallback=0)=>row[k]==null?fallback:float.Parse(row[k].ToString(Newtonsoft.Json.Formatting.None),CultureInfo.InvariantCulture);
 private string EntityKey(BaseEntity e)=>e.Key;
 private bool IsCustom(Item item)=>item.Custom;
 private void SaveHarvestState() { if(FailSave) throw new Exception("simulated persistence failure"); }
 private void PrintError(string msg){} private void PrintWarning(string msg){}
 private Dictionary<string,int> Rewards=new Dictionary<string,int>();
 private void GiveReward(BasePlayer p,string id,int n) { Rewards[id]=Rewards.TryGetValue(id,out var before)?before+n:n; }
'''
TESTS = r'''
 private static void Require(bool condition,string message) { if(!condition) throw new Exception(message); }
 private int Powder=>Rewards.TryGetValue("mineral_powder",out var n)?n:0;
 private ResourceDispenser Node(string prefab,bool natural=true) {
  var e=new OreResourceEntity { Key="node"+Guid.NewGuid(),PrefabName=prefab };
  if(natural) e.Components[typeof(Spawnable)]=new Spawnable{Population=new object()};
  return new ResourceDispenser{Entity=e};
 }
 private HitInfo Hit(BasePlayer player,AttackEntity tool)=>new HitInfo{Initiator=player,Weapon=tool};
 private void Gather(ResourceDispenser d,HitInfo hit,float after,bool yield=true,bool ran=true,bool recursive=true,bool bonus=false) {
  HarvestGatherPre(d,hit,out var state);
  if(ran) {
   hit.DidGather=true;
   if(yield) {
    if(bonus) OnDispenserBonusReceived(d,hit.InitiatorPlayer,new Item());
    else OnDispenserGathered(d,hit.InitiatorPlayer,new Item());
   }
   d.fractionRemaining=after;
   // Native DoGather updates fraction then re-enters via resource.OnAttacked.
   // The nested hit cannot gather. Its postfix must leave the outer context intact.
   if(recursive) {
    var nested=Hit(hit.InitiatorPlayer,hit.Weapon); nested.CanGather=false;
    HarvestGatherPre(d,nested,out var nestedState);
    HarvestGatherPost(d,nestedState,true);
    if(state!=null) Require(activeGathers.TryGetValue(d,out var active)&&ReferenceEquals(active,state),"nested no-gather postfix destroyed outer context");
   }
  }
  HarvestGatherPost(d,state,ran);
  Require(!activeGathers.ContainsKey(d),"gather context leaked");
 }
 private void Reset() {
  Rewards.Clear(); harvestData=new HarvestData(); harvestSettledByEntity.Clear(); harvestTracked.Clear(); harvestTrackedNodes.Clear(); activeGathers.Clear(); FailSave=false;
  TruePVE=new PvePlugin(); PreventLooting=new LootPlugin(); ready=true;
  Interface.DamageDecision=null; Interface.LootDecision=null; RelationshipManager.ServerInstance.CurrentTeam=null;
 }
 private void Test(string configPath) {
  cfg=JObject.Parse(System.IO.File.ReadAllText(configPath));
  foreach(var r in Rows("material_sources")) if(S(r,"event_kind")=="node_stage"||S(r,"event_kind")=="corpse_harvest") r["enabled"]=true;
  harvestInstance=this; var player=new BasePlayer();
  var prefabs=Rows("material_sources").Where(r=>S(r,"event_kind")=="node_stage").Select(r=>S(r,"target_key")).Distinct().ToList();
  Require(prefabs.Count==10,"fixture source rows drift: expected 10 native ore prefabs");
  foreach(var prefab in prefabs) {
   Reset(); var d=Node(prefab); Require(!(d.Entity is BaseCombatEntity),"ore fixture accidentally combat type");
   int total=SourceRules("node_stage",prefab).Sum(r=>I(r,"amount"));
   Require(total==4||total==8,"source row total changed");
   for(int n=1;n<=4;n++) { Gather(d,Hit(player,new BaseMelee()),1f-n*.25f); Require(Powder==total*n/4,"quarter stage missing or duplicate"); }
   Require(TruePVE.Checked==4,"ore skipped PVE checks");
   // Replayed callbacks on a completed node cannot award any quarter again.
   d.fractionRemaining=1; Gather(d,Hit(player,new BaseMelee()),0); Require(Powder==total,"same node stage replayed reward");
  }
  Console.WriteLine("PASS all 10 native node prefabs: four quarter stages, ordinary total 4 / HQM 8, recursive native callbacks, no replay");
  var basic=prefabs.First();
  Reset(); var node=Node(basic); Gather(node,Hit(player,new Jackhammer()),.2f); Require(Powder==3,"jackhammer crossing three stages");
  Gather(node,Hit(player,new Jackhammer()),0,bonus:true); Require(Powder==4,"final bonus-observed hit");
  Console.WriteLine("PASS jackhammer crosses multiple stages, final bonus yield");
  Reset(); node=Node(basic); Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==4,"one hit crosses all stages");
  Console.WriteLine("PASS one hit finishes all stages");
  Reset(); node=Node(basic); Gather(node,Hit(player,new BaseMelee()),.5f,yield:false); Require(Powder==0&&harvestData.Settled.Count==0,"no native yield awarded");
  Reset(); node=Node(basic); Gather(node,Hit(player,new BaseMelee()),0,ran:false); Require(Powder==0,"cancelled native original awarded");
  Console.WriteLine("PASS no-yield and cancelled gathers do not settle");
  Reset(); node=Node(basic); var h=Hit(player,new BaseMelee()); h.CanGather=false; Gather(node,h,0); Require(Powder==0,"non-gathering hit awarded");
  Reset(); node=Node(basic); h=Hit(player,new BaseMelee()); h.DidGather=true; Gather(node,h,0); Require(Powder==0,"already-gathered hit entered twice");
  Reset(); node=Node(basic); Gather(node,Hit(player,new AttackEntity()),0); Require(Powder==0,"gun/destruction entered gather adapter");
  Console.WriteLine("PASS invalid, duplicate and non-melee gathering inputs are rejected");
  Reset(); node=Node(basic); HarvestGatherPre(node,Hit(player,new BaseMelee()),out var context);
  HarvestObservedYield(node,new BasePlayer(),new Item()); HarvestObservedYield(node,player,new Item{amount=0}); HarvestObservedYield(node,player,new Item{Custom=true});
  Require(!context.Yield,"unrelated/empty/custom reward mistaken as native yield");
  node.fractionRemaining=0; context.Hit.DidGather=true; HarvestGatherPost(node,context,true); Require(Powder==0,"invalid observer awarded");
  Console.WriteLine("PASS actual native observer rejects unrelated player, empty and custom items");
  Reset(); node=Node(basic,false); Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==0,"artificial node mistaken as natural");
  Reset(); node=Node("assets/custom/giant-ore.prefab"); Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==0,"unconfigured giant node awarded");
  Reset(); node=Node(basic,false); node.Entity.Components[typeof(SpawnPointInstance)]=new SpawnPointInstance{parentSpawnPointUser=new object()};
  Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==4,"native point-spawn node blocked");
  Console.WriteLine("PASS native natural provenance remains required; artificial and unconfigured giant nodes stay excluded");
  Reset(); node=Node(basic); TruePVE.Allowed=false; Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==0&&TruePVE.Checked==1,"TruePVE refusal bypassed");
  Reset(); node=Node(basic); Interface.DamageDecision=false; Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==0,"damage hook refusal bypassed");
  Reset(); node=Node(basic); PreventLooting.Decision=false; Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==0,"PreventLooting refusal bypassed");
  Reset(); node=Node(basic); node.Entity.OwnerID=99; Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==0,"foreign owner refusal bypassed");
  Reset(); node=Node(basic); player.Safe=true; Gather(node,Hit(player,new BaseMelee()),0); player.Safe=false; Require(Powder==0,"safe zone refusal bypassed");
  Reset(); node=Node(basic); TruePVE.IsLoaded=false; Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==0,"missing PVE dependencies bypassed");
  Console.WriteLine("PASS production PVE, loot, ownership, safety and missing-dependency guards");
  Reset(); var corpseRule=Rows("material_sources").First(r=>S(r,"event_kind")=="corpse_harvest"&&!B(r,"adult_only"));
  var corpse=new BaseCombatEntity{Key="corpse1",PrefabName=S(corpseRule,"target_key"),Dead=true};
  var flesh=new ResourceDispenser{Entity=corpse,gatherType=ResourceDispenser.GatherType.Flesh};
  Gather(flesh,Hit(player,new BaseMelee()),.5f); Gather(flesh,Hit(player,new BaseMelee()),0);
  Require(Rewards[S(corpseRule,"item_id")]==I(corpseRule,"amount"),"shared gather changes broke or duplicated corpse reward");
  Reset(); corpse=new BaseCombatEntity{Key="corpse2",PrefabName="shared-npc-corpse",Dead=true};
  harvestData.Corpses[corpse.Key]=new CorpseSource{Prefab=S(corpseRule,"target_key"),Adult=true,Owner=99};
  flesh=new ResourceDispenser{Entity=corpse,gatherType=ResourceDispenser.GatherType.Flesh};
  Gather(flesh,Hit(player,new BaseMelee()),0); Require(Rewards.Count==0,"foreign corpse snapshot owner bypassed");
  Console.WriteLine("PASS existing corpse harvest still pays once and respects recorded ownership");
  Reset(); node=Node(basic); FailSave=true; Gather(node,Hit(player,new BaseMelee()),0); Require(Powder==0&&harvestData.Settled.Count==0,"failed persistence emitted reward");
  Console.WriteLine("PASS failed settlement persistence emits no powder");
 }
 public static void Main(string[] args) { new ZaoPills().Test(args[0]); }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT/'src/zao-pills/ZaoPills.Harvesting.cs').read_text()
    core = (ROOT/'src/zao-pills/ZaoPills.Core.cs').read_text()
    code = FIXTURE
    for marker in ('private sealed class CorpseSource', 'private sealed class HarvestGather',
                   'private bool HarvestOnce(', 'private string HarvestSettlementEntity(', 'private void TrackHarvestEntity(', 'private void IndexHarvestSettlement(', 'private void RemoveHarvestSettlement(', 'private List<JObject> SourceRules(',
                   'private bool NativeNatural(', 'private static object HarvestMember(',
                   'private void SourceGive(', 'private static void HarvestGatherPre(',
                   'private void OnDispenserGathered(', 'private void OnDispenserBonusReceived(',
                   'private void HarvestObservedYield(', 'private static void HarvestGatherPost('):
        code += member(source, marker)
    code += member(core, 'private bool CanUseEntity(')
    code += member(core, 'private bool CanHarvestEntity(')
    with tempfile.TemporaryDirectory(prefix='zao-mining-') as name:
        work = Path(name)
        (work/'Program.cs').write_text(code + TESTS)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'tests.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work/'tests.csproj'), '--verbosity', 'quiet', '--', str(ROOT/'config-templates/zao-pills/ZaoPills.json')], check=True)


if __name__ == '__main__':
    main()
