#!/usr/bin/env python3
"""Execute production durability members with held-item/clock fixtures; no server load.

Uses actual package whitelist and installed item definitions. Does not prove the
live Carbon hook dispatcher or client selection; those need in-game acceptance.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('runtime_tests', ROOT / 'tools/test-zao-pills-runtime.py')
runtime = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runtime)

FIXTURE = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
public static class Mathf { public static float Clamp01(float f)=>Math.Clamp(f,0,1); }
public static class Time { public static double realtimeSinceStartupAsDouble; }
public class ItemDefinition {
 public string shortname; public bool isHoldable=true;
 public class Condition { public bool enabled=true; }
 public Condition condition=new Condition();
}
public static class ItemManager {
 public static Dictionary<string,ItemDefinition> Definitions=new Dictionary<string,ItemDefinition>();
 public static ItemDefinition FindItemDefinition(string n)=>Definitions.TryGetValue(n,out var d)?d:null;
}
public class Item {
 public ItemDefinition info; public bool hasCondition=true; public float condition=20,maxCondition=80;
 public ulong skin; public BasePlayer Owner; public int Dirty;
 public BasePlayer GetOwnerPlayer()=>Owner;
 public void RepairCondition(float n) { condition=Math.Clamp(condition+n,0,maxCondition); }
 public void MarkDirty(){Dirty++;}
}
public class BasePlayer {
 public ulong userID=1; public bool IsConnected=true,Dead,Sleeping,Wounded,IsRestrained,Interact=true;
 public Item Active;
 public bool IsDead()=>Dead;public bool IsSleeping()=>Sleeping;public bool IsWounded()=>Wounded;
 public bool CanInteract()=>Interact;public Item GetActiveItem()=>Active;
}
public class Program {
 private JObject package;
 private Dictionary<string,JObject> items;
 private Dictionary<string,List<JObject>> effectsByDrug;
 private Dictionary<string,string> customBindings=new Dictionary<string,string>();
 private bool ready=true,effectPatchesReady=true,effectPaused,effectLoadingFailed,effectPersistenceFailed;
 private Dictionary<string,ActiveDrug> groups=new Dictionary<string,ActiveDrug>();
 private double clock;
 private static bool B(JToken r,string k)=>(bool?)r[k]??false;
 private IEnumerable<JObject> Rows(string n)=>package[n].OfType<JObject>();

 private void PrintError(string s) { }
 private Dictionary<string,ActiveDrug> PlayerEffects(ulong id)=>groups;
 private void AdvancePlayerEffects(BasePlayer player,double now,bool reminders) {
  double elapsed=Math.Max(0,now-clock);clock=now;
  if(!groups.TryGetValue("durability",out var active))return;
  active.Remaining=Math.Max(0,active.Remaining-elapsed);
  if(active.Remaining<=0) {groups.Remove("durability");return;}
  AdvanceDurabilityRepair(player,active,elapsed);
 }
 private static int passed;
 private static void Check(bool value,string name){if(!value)throw new Exception(name);passed++;}
 private static Item Held(BasePlayer p,string name="lmg.m249") {
  var item=new Item{info=ItemManager.Definitions[name],Owner=p};p.Active=item;return item;
 }
 private ActiveDrug Buff(float reduction=1,float repair=.01f) {
  var a=new ActiveDrug{GroupId="durability",Quality=repair>0?4:1,Remaining=100,DurabilityReduction=reduction,DurabilityRepairFraction=repair};
  groups["durability"]=a;clock=0;Time.realtimeSinceStartupAsDouble=0;return a;
 }
 private void Wear(BasePlayer p,Item item,float input,float expected,string name) {
  float n=input;OnLoseCondition(item,ref n);
  Check(float.IsNaN(expected)?float.IsNaN(n):n==expected,name);
 }
 private void Test(string root) {
  package=JObject.Parse(File.ReadAllText(Path.Combine(root,"config-templates/zao-pills/ZaoPills.json")));
  items=Rows("items").ToDictionary(r=>S(r,"item_id"));
  effectsByDrug=Rows("drug_effects").GroupBy(r=>S(r,"drug_id")).ToDictionary(g=>g.Key,g=>g.ToList());
  foreach(var row in Rows("items").Where(r=>S(r,"identity_kind")=="custom"))customBindings[Binding(S(row,"native_shortname"),row["skin_id"].Value<ulong>())]=S(row,"item_id");
  foreach(var row in Rows("items").Where(r=>new[]{"night_vision","deep_breath","durability"}.Contains(S(r,"menu_family")))) {
   var existing=new ActiveDrug{ItemId=S(row,"item_id"),DisplayName="old saved name",Remaining=123,DurabilityReduction=.8f};
   string before=Newtonsoft.Json.JsonConvert.SerializeObject(existing);
   Check(EffectDisplayName(existing)==S(row,"display_name"),"saved buff uses current configured name");
   Check(Newtonsoft.Json.JsonConvert.SerializeObject(existing)==before,"renaming does not mutate saved gameplay snapshots");
  }
  Check(EffectDisplayName(new ActiveDrug{ItemId="unknown.removed",DisplayName="saved fallback"})=="saved fallback","unknown saved item retains fallback name");
  foreach(var d in Rows("drugs").Where(r=>S(r,"group_id")=="durability")) {
   var a=EffectFromDefinition(d);int q=(int)d["quality_rank"];
   Check(a!=null&&a.Quality==q&&a.Remaining==(int)d["duration_seconds"]&&a.DurabilityRepairPhase==0,"formal durable instance creation");
   Check(a.DurabilityReduction==new[]{.5f,.8f,1f,1f}[q-1]&&a.DurabilityRepairFraction==(q==4?.01f:0),"actual configured effect snapshots");
  }
  foreach(var r in Rows("durability_targets")) {
   string n=S(r,"native_shortname");var d=JObject.Parse(File.ReadAllText(Path.Combine(root,"Bundles/items",n+".json")));
   ItemManager.Definitions[n]=new ItemDefinition{shortname=(string)d["shortname"],isHoldable=(bool)d["isHoldable"],condition=new ItemDefinition.Condition{enabled=(bool)d["condition"]["enabled"]}};
  }
  StartDurability();Check(durabilityReady&&durabilityTargets.Count==82,"native whitelist readiness");
  Check(IsDurabilityItem("durability.q4")&&!IsDurabilityItem("huazi.q4"),"formal family resolution");
  var p=new BasePlayer();var held=Held(p);
  foreach(var pair in new[]{(.5f,50f),(.8f,20f),(1f,0f)}) {
   Buff(pair.Item1,0);float amount=100;OnLoseCondition(held,ref amount);
   Check(Math.Abs(amount-pair.Item2)<.0001,"exact quality reduction");
  }
  Buff();Wear(p,held,-2,-2,"negative wear unchanged");Wear(p,held,float.NaN,float.NaN,"NaN unchanged");Wear(p,held,float.PositiveInfinity,float.PositiveInfinity,"infinity unchanged");
  foreach(string n in new[]{"lmg.m249","hatchet","jackhammer","knife.combat","chainsaw","bow.hunting","rocket.launcher","rocket.launcher.rpg7"}) {
   held=Held(p,n);Buff();Wear(p,held,10,0,"eligible "+n);
   held.skin=42;customBindings[Binding(n,42)]="fixture.custom";Wear(p,held,10,10,"registered mod identity excluded "+n);
   var a=Buff();float c=held.condition;AdvanceDurabilityRepair(p,a,5);Check(held.condition==c,"mod repair excluded "+n);
  }
  foreach(string n in new[]{"rocket.launcher","rocket.launcher.rpg7"}) {
   foreach(var drug in Rows("drugs").Where(d=>S(d,"group_id")=="durability")) {
    held=Held(p,n);var a=EffectFromDefinition(drug);groups["durability"]=a;clock=0;Time.realtimeSinceStartupAsDouble=0;
    float wear=1.5f;OnLoseCondition(held,ref wear);
    Check(Math.Abs(wear-1.5f*(1-a.DurabilityReduction))<.00001,"launcher quality wear "+n+" "+a.Quality);
    AdvanceDurabilityRepair(p,a,5);
    Check(Math.Abs(held.condition-(a.Quality==4?20.8f:20f))<.00001&&held.maxCondition==80,"launcher pure-only repair and permanent loss "+n+" "+a.Quality);
    held.condition=0;AdvanceDurabilityRepair(p,a,5);Check(held.condition==0,"broken launcher remains excluded "+n);
   }
  }
  held=Held(p,"knife.combat");held.skin=9100000000000000010;Buff();Wear(p,held,10,10,"actual cat claw skin identity excluded");
  held.skin=440;Wear(p,held,10,0,"ordinary cosmetic skin eligible");
  held=Held(p);held.info=new ItemDefinition{shortname="unknown.future.weapon"};Buff();Wear(p,held,10,10,"future unknown shortname");
  held=Held(p);var other=Held(p,"hatchet");Buff();Wear(p,held,10,10,"inventory item not active");
  other.Owner=new BasePlayer();Wear(p,other,10,10,"new owner must have own drug");
  held=Held(p);held.condition=0;Buff();Wear(p,held,10,10,"broken excluded from wear");var broken=Buff();AdvanceDurabilityRepair(p,broken,5);Check(held.condition==0,"zero durability not repaired");
  held=Held(p);var active=Buff();AdvanceDurabilityRepair(p,active,4);Check(held.condition==20,"no early repair");
  AdvanceDurabilityRepair(p,active,1);Check(Math.Abs(held.condition-20.8f)<.0001&&held.maxCondition==80,"current max fraction without restoring permanent loss");
  held.condition=79.8f;AdvanceDurabilityRepair(p,active,5);Check(held.condition==80&&held.maxCondition==80,"repair clamps current maximum");
  held.condition=20;active=Buff(1,0);AdvanceDurabilityRepair(p,active,500);Check(held.condition==20,"refined does not repair");
  active=Buff();AdvanceDurabilityRepair(p,active,1000);Check(Math.Abs(held.condition-20.8f)<.0001,"stalled clock has no repair backlog");
  held.condition=20;active=Buff();AdvanceDurabilityRepair(p,active,4);
  other=Held(p,"hatchet");AdvanceDurabilityRepair(p,active,.5);Check(other.condition==20,"switch does not create instant tick");
  AdvanceDurabilityRepair(p,active,.5);Check(Math.Abs(other.condition-20.8f)<.0001&&held.condition==20,"only held target at scheduled tick");
  p.Active=null;AdvanceDurabilityRepair(p,active,4);Check(active.DurabilityRepairPhase==0,"empty hands reset repair phase");
  held=Held(p);AdvanceDurabilityRepair(p,active,1);Check(held.condition==20,"no idle catchup after selecting");
  Action[] deny={ ()=>p.IsConnected=false,()=>p.Dead=true,()=>p.Sleeping=true,()=>p.Wounded=true,()=>p.IsRestrained=true,()=>p.Interact=false,
    ()=>ready=false,()=>effectPaused=true,()=>effectLoadingFailed=true,()=>effectPersistenceFailed=true,()=>effectPatchesReady=false,()=>durabilityReady=false };
  foreach(var disable in deny) {
   p.IsConnected=true;p.Dead=p.Sleeping=p.Wounded=p.IsRestrained=false;p.Interact=true;
   ready=effectPatchesReady=durabilityReady=true;effectPaused=effectLoadingFailed=effectPersistenceFailed=false;
   held=Held(p);active=Buff();disable();Wear(p,held,10,10,"paused/invalid wear must be paid");AdvanceDurabilityRepair(p,active,5);Check(held.condition==20,"paused/invalid repair blocked");
  }
  ready=effectPatchesReady=durabilityReady=true;effectPaused=effectLoadingFailed=effectPersistenceFailed=false;
  held=Held(p);active=Buff();active.Remaining=1;Time.realtimeSinceStartupAsDouble=2;
  Wear(p,held,10,10,"settle expiry before reducing wear");Check(held.condition==20,"expiry prevents repair");
  // Admin capability flags independently disable each benefit.
  active=Buff();durabilityTargets["lmg.m249"]["reduce_wear"]=false;Wear(p,held,10,10,"target wear opt-out");
  durabilityTargets["lmg.m249"]["allow_repair"]=false;AdvanceDurabilityRepair(p,active,5);Check(held.condition==20,"target repair opt-out");
  active=Buff();active.DurabilityRepairPhase=4;string saved=Newtonsoft.Json.JsonConvert.SerializeObject(active);
  var restored=Newtonsoft.Json.JsonConvert.DeserializeObject<ActiveDrug>(saved);Check(restored.DurabilityRepairPhase==4&&restored.DurabilityReduction==1,"saved snapshots and repair phase");
  var legacy=Newtonsoft.Json.JsonConvert.DeserializeObject<ActiveDrug>("{\"GroupId\":\"night_vision\",\"Remaining\":600}");Check(legacy.DurabilityReduction==0&&legacy.DurabilityRepairFraction==0,"old saved buffs remain inert");
  StopDurability();Check(!durabilityReady&&durabilityTargets.Count==0,"unload clears capability");
  ItemManager.Definitions["hatchet"].isHoldable=false;StartDurability();Check(!durabilityReady,"invalid native whitelist disables module");
  Console.WriteLine("PASS: production durability members, "+passed+" behavior checks, 82 installed native targets; no runtime load.");
 }
 public static void Main(string[] args){new Program().Test(args[0]);}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    module = (ROOT / 'src/zao-pills/ZaoPills.Durability.cs').read_text()
    active = runtime.block((ROOT / 'src/zao-pills/ZaoPills.Effects.cs').read_text(), 'ActiveDrug', True)
    core = (ROOT / 'src/zao-pills/ZaoPills.Core.cs').read_text()
    methods = runtime.block((ROOT / 'src/zao-pills/ZaoPills.Effects.cs').read_text(), 'EffectFromDefinition')
    methods += runtime.block((ROOT / 'src/zao-pills/ZaoPills.Effects.cs').read_text(), 'EffectDisplayName')
    methods += ''.join(runtime.block(core, name) for name in ('IsCustom', 'Binding', 'S', 'I', 'F'))
    insertion = ' private static int passed;'
    program = FIXTURE.replace(insertion, active + '\n' + module + '\n' + methods + '\n' + insertion)
    with tempfile.TemporaryDirectory(prefix='zao-durability-tests-') as name:
        work = Path(name)
        (work / 'Program.cs').write_text(program)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable>'
            '<NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json">'
            f'<HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'tests.csproj'), '--verbosity', 'quiet', '--', str(ROOT)], check=True)


if __name__ == '__main__':
    main()
