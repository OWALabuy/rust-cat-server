#!/usr/bin/env python3
"""Check the production TruePVE exception against damage/target doubles; no live damage."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
STUBS = r'''
namespace UnityEngine {
 public class GameObject { public bool HasExplosive=true; public T GetComponent<T>() where T:class => HasExplosive ? new TimedExplosive() as T : null; }
}
public class BaseEntity { public ulong OwnerID; public bool IsDestroyed; public string PrefabName; }
public class BasePlayer : BaseEntity { public bool IsNpc; }
public class TrainCar : BaseEntity {}
public class TrainEngine : TrainCar {}
public class TimedExplosive : BaseEntity {}
public class HitInfo { public BaseEntity Initiator, WeaponPrefab; public float Damage=10; }
public class GameManager { public static GameManager server=new(); public UnityEngine.GameObject Prefab=new(); public UnityEngine.GameObject FindPrefab(string path)=>Prefab; }
namespace Oxide.Plugins {
 [System.AttributeUsage(System.AttributeTargets.Class)] public class InfoAttribute:System.Attribute { public InfoAttribute(string n,string a,string v){} }
 [System.AttributeUsage(System.AttributeTargets.Class)] public class DescriptionAttribute:System.Attribute { public DescriptionAttribute(string d){} }
 public class RustPlugin { protected void PrintError(string s){} protected void Puts(string s){} }
 public partial class TrainRocketDamage {
  static int checks;
  static void Check(bool ok,string why){checks++;if(!ok)throw new System.Exception(why);}
  public static void Main(){
   var p=new TrainRocketDamage();var wagon=new TrainCar();var player=new BasePlayer();
   var hit=new HitInfo{Initiator=player,WeaponPrefab=new TimedExplosive{PrefabName=HvRocketPrefab}};
   Check(p.CanEntityTakeDamage(wagon,hit)==null,"uninitialized fails closed");p.OnServerInitialized();
   Check(p.CanEntityTakeDamage(wagon,hit) is true,"player HV rocket reaches ordinary wagon");
   Check(hit.Damage==10,"native damage amount remains intact");
   Check(p.CanEntityTakeDamage(new TrainEngine(),hit)==null,"locomotive protected");
   Check(p.CanEntityTakeDamage(new TrainCar{OwnerID=1UL<<63},hit)==null,"activity ownership token protected");
   Check(p.CanEntityTakeDamage(new TrainCar{OwnerID=76561198000000000UL},hit)==null,"owned wagon protected");
   Check(p.CanEntityTakeDamage(new BaseEntity(),hit)==null,"building/other entity protected");
   Check(p.CanEntityTakeDamage(new BasePlayer(),hit)==null,"player target protected");
   Check(p.CanEntityTakeDamage(new TrainCar{IsDestroyed=true},hit)==null,"destroyed wagon ignored");
   Check(p.CanEntityTakeDamage(null,hit)==null && p.CanEntityTakeDamage(wagon,null)==null,"missing target/hit ignored");
   hit.Initiator=new BasePlayer{IsNpc=true};Check(p.CanEntityTakeDamage(wagon,hit)==null,"NPC HV rockets not allowed");
   hit.Initiator=new BaseEntity();Check(p.CanEntityTakeDamage(wagon,hit)==null,"vehicle/collision damage not allowed");
   hit.Initiator=null;Check(p.CanEntityTakeDamage(wagon,hit)==null,"unknown source not allowed");
   hit.Initiator=new BasePlayer{IsDestroyed=true};Check(p.CanEntityTakeDamage(wagon,hit)==null,"destroyed attacker ignored");
   hit.Initiator=player;
   foreach(var prefab in new[]{"assets/prefabs/ammo/rocket/rocket_basic.prefab","assets/prefabs/ammo/rocket/rocket_fire.prefab","explosive.timed","rocket_hv","assets/other/rocket_hv.prefab"}) {
    hit.WeaponPrefab=new TimedExplosive{PrefabName=prefab};Check(p.CanEntityTakeDamage(wagon,hit)==null,"other weapon rejected: "+prefab);
   }
   hit.WeaponPrefab=null;Check(p.CanEntityTakeDamage(wagon,hit)==null,"missing weapon ignored");
   hit.WeaponPrefab=new TimedExplosive{PrefabName=HvRocketPrefab};p.Unload();Check(p.CanEntityTakeDamage(wagon,hit)==null,"unloaded disabled");
   GameManager.server.Prefab=null;p.OnServerInitialized();Check(p.CanEntityTakeDamage(wagon,hit)==null,"missing installed prefab fails closed");
   GameManager.server.Prefab=new UnityEngine.GameObject{HasExplosive=false};p.OnServerInitialized();Check(p.CanEntityTakeDamage(wagon,hit)==null,"unexpected prefab component fails closed");
   System.Console.WriteLine($"PASS: {checks} production-source train rocket checks; no live damage.");
  }
 }
}
'''

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    args=parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='train-rocket-test-') as directory:
        work=Path(directory)
        source=(ROOT/'src/plugins/TrainRocketDamage.cs').read_text().replace('public class TrainRocketDamage :','public partial class TrainRocketDamage :')
        (work/'Program.cs').write_text(source+'\n'+STUBS)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work/'test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'test.csproj'),'--nologo'],check=True,cwd=work)

if __name__=='__main__':
    main()
