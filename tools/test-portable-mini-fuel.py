#!/usr/bin/env python3
"""Exercise PortableMini's production fuel-ownership hooks with entity stand-ins."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

SOURCE = (Path(__file__).resolve().parents[1] / 'src/plugins/PortableMini.cs').read_text()


def method(name):
    match = re.search(r'        private [^\n]+ ' + name + r'\(', SOURCE)
    assert match, name
    begin = SOURCE.index('{', match.start())
    end, depth = begin + 1, 1
    while depth:
        depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
        end += 1
    return SOURCE[match.start():end]


CODE = '''using System;
using System.Collections.Generic;
class BaseEntity { public BaseEntity Parent; public bool IsDestroyed; public ulong OwnerID; public BaseEntity GetParentEntity() => Parent; }
class Net { public Id ID = new Id(); } class Id { public ulong Value; }
class Minicopter : BaseEntity { public Net net = new Net(); public EntityFuelSystem Fuel = new EntityFuelSystem(); public object GetFuelSystem() => Fuel; }
class StorageContainer : BaseEntity { public ItemContainer inventory; }
class EntityFuelSystem { public StorageContainer Tank; public StorageContainer GetFuelContainer() => Tank; }
class MiniState { public bool InWorld; public ulong LastEntityId; }
class SaveData { public Dictionary<ulong,MiniState> Players = new Dictionary<ulong,MiniState>(); }
class BasePlayer : BaseEntity { public ulong userID; public bool IsAdmin; }
class ItemContainer { public BaseEntity entityOwner; }
class Item { public ItemContainer parent; }
class ItemContainerId {}
class PlayerInventory { public BasePlayer Player; public BasePlayer GetCastedEntity() => Player; }
class Test {
    SaveData data = new SaveData();
    Dictionary<ulong,Minicopter> live = new Dictionary<ulong,Minicopter>();
''' + '\n'.join(method(n) for n in ['ManagedFuelAircraft', 'CanLootEntity', 'CanMoveItem']) + '''
    static int checks;
    static void Check(bool result,string name) { if(!result) throw new Exception(name); checks++; }
    static void Main() {
        var t=new Test(); var owner=new BasePlayer{userID=1}; var other=new BasePlayer{userID=2}; var admin=new BasePlayer{userID=3,IsAdmin=true};
        var mini=new Minicopter{OwnerID=1}; mini.net.ID.Value=101;
        var tank=new StorageContainer{Parent=mini,OwnerID=0}; tank.inventory=new ItemContainer{entityOwner=tank}; mini.Fuel.Tank=tank;
        t.data.Players[1]=new MiniState{InWorld=true,LastEntityId=101};t.live[1]=mini;
        Check(t.CanLootEntity(owner,tank)==null,"owner can open fuel");
        Check(t.CanLootEntity(other,tank) is false,"other player cannot open fuel");
        Check(t.CanLootEntity(admin,tank) is false,"admin does not receive hidden exception");
        Check(t.CanLootEntity(null,tank) is false,"missing player is denied");
        var item=new Item{parent=tank.inventory}; var target=new ItemContainerId();
        Check(t.CanMoveItem(item,new PlayerInventory{Player=other},target,0,1) is false,"other player cannot withdraw through open panel");
        Check(t.CanMoveItem(item,new PlayerInventory{Player=owner},target,0,1)==null,"owner can withdraw");
        Check(t.CanMoveItem(item,null,target,0,1) is false,"unknown actor cannot withdraw");
        var nested=new BaseEntity{Parent=mini};tank.Parent=nested;
        Check(t.CanLootEntity(other,tank) is false,"nested fuel remains protected");
        var cargo=new StorageContainer{Parent=mini};
        Check(t.CanLootEntity(other,cargo)==null,"cargo is not misidentified as fuel");
        var wild=new Minicopter{OwnerID=4};wild.net.ID.Value=404;
        var wildTank=new StorageContainer{Parent=wild};wild.Fuel.Tank=wildTank;
        Check(t.CanLootEntity(other,wildTank)==null,"unmanaged aircraft untouched");
        t.live.Clear();Check(t.CanLootEntity(other,tank) is false,"persisted identity protects after reload");
        t.data.Players[1].LastEntityId=999;
        Check(t.CanLootEntity(other,tank)==null,"stale identity cannot claim foreign aircraft");
        t.live[1]=mini;Check(t.CanLootEntity(other,tank) is false,"tracked entity protected during reconciliation");
        mini.IsDestroyed=true;Check(t.CanLootEntity(other,tank)==null,"destroyed aircraft ignored");
        Console.WriteLine(checks+" PortableMini fuel ownership checks passed.");
    }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='portable-mini-fuel-') as folder:
        path = Path(folder)
        (path / 'Program.cs').write_text(CODE)
        (path / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (path / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(path / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
