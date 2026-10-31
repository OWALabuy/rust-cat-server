#!/usr/bin/env python3
"""Run production collectible callbacks and guards; fixture is not a live pickup or disk test."""
import argparse
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('mining', Path(__file__).with_name('test-zao-pills-mining.py'))
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)

EXTRA = r'''
public class CollectibleEntity:BaseEntity { public ItemAmount[] itemList=new[]{new ItemAmount()}; }
public class ItemAmount { }
'''
TESTS = r'''
 private int PlantBase=>Rewards.TryGetValue("plant_base.q1",out var n)?n:0;
 private static int checks;
 private static void Check(bool ok,string why) { checks++;if(!ok)throw new Exception(why); }
 private CollectibleEntity Collectible(string prefab,bool natural=true) {
  var e=new CollectibleEntity{Key="entity"+Guid.NewGuid(),PrefabName=prefab};
  if(natural)e.Components[typeof(Spawnable)]=new Spawnable{Population=new object()};
  return e;
 }
 private void Reset() {
  Rewards.Clear();harvestData=new HarvestData();harvestSettledByEntity.Clear();harvestTracked.Clear();harvestTrackedNodes.Clear();
  FailSave=false;ready=true;TruePVE=new PvePlugin();PreventLooting=new LootPlugin();Interface.LootDecision=null;
 }
 private void Pickup(CollectibleEntity e,BasePlayer player,bool eat=false,bool ran=true,bool complete=true) {
  HarvestCollectPre(e,player,out var state);
  // Both installed DoPickup paths clear itemList after their native output/consumption.
  // Item quantities and eating never enter the bonus quantity calculation.
  if(ran&&complete){e.itemList=null;e.IsDestroyed=true;}
  HarvestCollectPost(e,player,state,ran);
 }
 private void Test(string path) {
  cfg=JObject.Parse(System.IO.File.ReadAllText(path));harvestInstance=this;
  foreach(var row in Rows("material_sources"))row["enabled"]=true;
  var player=new BasePlayer();
  Check(WildPlantCrops.Count==13,"expected the thirteen approved crops only");
  Check(WildPlantCrops.Values.OrderBy(s=>s).SequenceEqual(Rows("crop_biomes").Select(r=>S(r,"crop_id")).OrderBy(s=>s)),"wild map differs from approved crop list");
  foreach(var prefab in WildPlantCrops.Keys)foreach(bool eat in new[]{false,true}) {
   Reset();var e=Collectible(prefab);HarvestCollectPre(e,player,out var state);
   Check(state!=null,"known wild source rejected "+prefab);
   e.itemList=null;e.IsDestroyed=true;HarvestCollectPost(e,player,state,true);
   Check(PlantBase==2&&Rewards.Count==1,"wild pickup/eating did not give exactly coarse2 "+prefab);
   HarvestCollectPost(e,player,state,true);
   Check(PlantBase==2,"same completed pickup awarded twice");
   Pickup(e,player,eat);Check(PlantBase==2,"empty pickup replay awarded");
  }
  var plant=WildPlantCrops.Keys.First();
  Reset();var point=Collectible(plant,false);point.Components[typeof(SpawnPointInstance)]=new SpawnPointInstance{parentSpawnPointUser=new object()};Pickup(point,player);Check(PlantBase==2,"native monument point-spawn rejected");
  Reset();var arbitrary=Collectible(plant,false);Pickup(arbitrary,player);Check(Rewards.Count==0,"manually spawned identical prefab rewarded");
  Reset();arbitrary=Collectible(plant);arbitrary.OwnerID=player.userID;Pickup(arbitrary,player);Check(Rewards.Count==0,"owned collectible treated as wild");
  foreach(var prefab in new[]{"assets/bundled/prefabs/autospawn/collectable/mushrooms/mushroom-cluster-5.prefab","assets/bundled/prefabs/autospawn/collectable/wood/wood-collectable.prefab","assets/bundled/prefabs/autospawn/collectable/berry-black/berry-black-collectable.prefab","assets/custom/corn-collectable.prefab"}) {
   Reset();Pickup(Collectible(prefab),player);Check(Rewards.Count==0,"unapproved/lookalike collectible rewarded "+prefab);
  }
  foreach(var rule in Rows("material_sources").Where(r=>S(r,"event_kind")=="ground_collect")) {
   Reset();var e=Collectible(S(rule,"target_key"));Pickup(e,player);
   Check(PlantBase==0&&Rewards.Count==1&&Rewards[S(rule,"item_id")]==I(rule,"amount"),"existing ground mineral output changed");
  }
  Reset();Pickup(Collectible(plant),player,ran:false);Check(Rewards.Count==0,"cancelled pickup rewarded");
  Reset();Pickup(Collectible(plant),player,complete:false);Check(Rewards.Count==0,"incomplete pickup rewarded");
  Reset();var empty=Collectible(plant);empty.itemList=new ItemAmount[0];Pickup(empty,player);Check(Rewards.Count==0,"empty source rewarded");
  Reset();var nokey=Collectible(plant);nokey.Key="";Pickup(nokey,player);Check(Rewards.Count==0,"missing identity rewarded");
  Reset();Pickup(Collectible(plant),new BasePlayer{IsNpc=true});Check(Rewards.Count==0,"NPC rewarded");
  Reset();Pickup(Collectible(plant),new BasePlayer{IsConnected=false});Check(Rewards.Count==0,"disconnected player rewarded");
  Reset();Pickup(Collectible(plant),new BasePlayer{Dead=true});Check(Rewards.Count==0,"dead player rewarded");
  Reset();Pickup(Collectible(plant),null);Check(Rewards.Count==0,"null receiver rewarded");
  Reset();PreventLooting.Decision=false;Pickup(Collectible(plant),player);Check(Rewards.Count==0,"loot protection bypassed");
  Reset();TruePVE.IsLoaded=false;Pickup(Collectible(plant),player);Check(Rewards.Count==0,"missing protection bypassed");
  Reset();ready=false;Pickup(Collectible(plant),player);Check(Rewards.Count==0,"disabled module rewarded");
  Reset();FailSave=true;Pickup(Collectible(plant),player);Check(Rewards.Count==0&&harvestData.Settled.Count==0,"failed settlement rewarded");
  Reset();Settings["plant_base_amount"]=3;Pickup(Collectible(plant),player);Check(PlantBase==3,"configured amount ignored");Settings["plant_base_amount"]=2;
  Reset();var crop=Rows("crop_biomes").First(r=>S(r,"crop_id")==WildPlantCrops[plant]);crop.Remove();Pickup(Collectible(plant),player);Check(Rewards.Count==0,"disabled crop mapping rewarded");
  Console.WriteLine("PASS "+checks+" production wild-plant checks: thirteen crops, pickup/eating, replay, provenance, guards, configured quantity and ground minerals");
 }
 public static void Main(string[] args) {new ZaoPills().Test(args[0]);}
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    args=parser.parse_args()
    source=(ROOT/'src/zao-pills/ZaoPills.Harvesting.cs').read_text()
    core=(ROOT/'src/zao-pills/ZaoPills.Core.cs').read_text()
    mapping=helper.member(source,'private static readonly Dictionary<string, string> WildPlantCrops')+';\n'
    prefabs=re.findall(r'\["(assets/[^"\n]+)"\]',mapping)
    manifest=json.loads((ROOT/'Bundles/AssetSceneManifest.json').read_text())
    installed={path.lower() for scene in manifest['Scenes'] for path in scene['IncludedAssets']}
    assert len(prefabs)==13 and set(prefabs)<=installed, 'wild prefab missing from installed native manifest'
    code=helper.FIXTURE.replace('public class ZaoPills {', EXTRA+'\npublic class ZaoPills {')+mapping
    for marker in ('private sealed class CorpseSource','private sealed class HarvestGather','private sealed class CollectHarvest',
                   'private bool HarvestOnce(','private string HarvestSettlementEntity(','private void TrackHarvestEntity(',
                   'private void IndexHarvestSettlement(','private void RemoveHarvestSettlement(','private List<JObject> SourceRules(',
                   'private bool NativeNatural(','private static object HarvestMember(','private void SourceGive(',
                   'private static void HarvestCollectPre(','private static void HarvestCollectPost('):
        code+=helper.member(source,marker)
    code+=helper.member(core,'private bool CanUseEntity(')
    with tempfile.TemporaryDirectory(prefix='zao-wild-plants-') as name:
        work=Path(name)
        (work/'Program.cs').write_text(code+TESTS)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'tests.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable><NoWarn>0649;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'tests.csproj'),'--verbosity','quiet','--',str(ROOT/'config-templates/zao-pills/ZaoPills.json')],check=True)
    print('PASS thirteen exact wild prefab paths present in installed native AssetSceneManifest')


if __name__=='__main__':
    main()
