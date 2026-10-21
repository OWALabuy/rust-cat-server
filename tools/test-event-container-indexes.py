#!/usr/bin/env python3
"""Execute production container indexes for four global movement adapters.

Operation counts are independent of 10000 unrelated owners. This checks exact
container identity and lifecycle invalidation; native hook timing remains a live
acceptance item. Local index design reused from ConvoyEvent.
"""
import argparse
import re
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
PLUGINS = ('TankChallengeLoot', 'ArmoredTrainEvent', 'DomeEvent', 'MobileEventCombat')


def member(source, name):
    start = re.search(r'        private [^\n]+ ' + re.escape(name), source).start()
    body = source.index('{', start)
    end, depth = body + 1, 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end]


FIXTURE = r'''
using System;using System.Collections.Generic;
class ItemContainer { public BaseEntity entityOwner; public BasePlayer playerOwner; }
class BaseEntity {public bool IsDestroyed;public ulong Token=1;}
class BasePlayer:BaseEntity{}
class LootContainer:BaseEntity{public ItemContainer inventory=new ItemContainer();}
class LootableCorpse:BaseEntity{public ItemContainer[] containers;}
class Test {
 Dictionary<ItemContainer,BaseEntity> containerOwners=new();Dictionary<BaseEntity,HashSet<ItemContainer>> entityContainers=new();
 Dictionary<BaseEntity,ulong> records=new();int lookups;static int checks;
 object Find(BaseEntity e){lookups++;return e!=null&&records.TryGetValue(e,out var token)&&token==e.Token?e:null;}
 static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 void Register(BaseEntity e){records[e]=e.Token;IndexContainers(e);}
 METHODS
 static void Main(){var h=new Test();for(int i=0;i<10000;i++)h.Register(new LootContainer());h.lookups=0;
 var ordinary=new ItemContainer{playerOwner=new BasePlayer()};var nested=new ItemContainer();
 var npcInventory=new ItemContainer{playerOwner=new BasePlayer()};Check(h.ContainerEntity(npcInventory)==null,"native NPC inventory owner contract");
 for(int i=0;i<10000;i++){Check(h.ContainerEntity(ordinary)==null,"ordinary inventory");Check(h.ContainerEntity(nested)==null,"nested/unowned inventory");}
 Check(h.lookups==0,"unrelated moves perform zero owned-entity lookups at 10000-owner scale");
 var corpse=new LootableCorpse{containers=new[]{new ItemContainer(),new ItemContainer(),new ItemContainer()}};h.Register(corpse);
 foreach(var c in corpse.containers)Check(h.ContainerEntity(c)==corpse,"exact corpse slots");
 var box=new LootContainer();h.Register(box);h.lookups=0;Check(h.ContainerEntity(box.inventory)==box&&h.lookups==1,"one known-owner lookup");
 var old=box.inventory;box.inventory=new ItemContainer();Check(h.ContainerEntity(old)==null,"old slot retires on lookup");Check(h.ContainerEntity(box.inventory)==box,"known owner rebuild indexes replacement");
 var replacement=new ItemContainer();var retired=corpse.containers[0];corpse.containers[0]=replacement;h.IndexContainers(corpse);
 Check(h.ContainerEntity(retired)==null&&h.ContainerEntity(replacement)==corpse,"populate/reindex exact replacement");
 box.Token++;Check(h.ContainerEntity(box.inventory)==null&&!h.entityContainers.ContainsKey(box),"changed ownership invalidates index");
 corpse.IsDestroyed=true;Check(h.ContainerEntity(replacement)==null&&!h.entityContainers.ContainsKey(corpse),"destroy invalidates all owner slots");
 box.Token--;h.Register(box);h.ForgetContainers(box);Check(h.ContainerEntity(box.inventory)==null,"kill cleanup");h.IndexContainers(box);h.IndexContainers(box);
 Check(h.entityContainers[box].Count==1,"repeated restore idempotent");var explicitOwner=new BaseEntity();box.inventory.entityOwner=explicitOwner;
 Check(h.ContainerEntity(box.inventory)==explicitOwner,"native explicit owner precedence");
 h.containerOwners.Clear();h.entityContainers.Clear();Check(h.ContainerEntity(replacement)==null,"unload reset");
 Console.WriteLine("PASS: "+checks+" index behavior/scale checks");}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    for plugin in PLUGINS:
        source = (ROOT/'src/plugins'/f'{plugin}.cs').read_text()
        methods = '\n'.join(member(source, name+'(') for name in (
            'OwnsIndexedContainer', 'ForgetContainers', 'IndexContainers', 'ContainerEntity'))
        # Native lifecycle wiring, additional to executing exact helper code.
        assert 'IndexContainers(e)' in source
        assert 'ForgetContainers(e)' in source or 'ForgetContainers(entity as BaseEntity)' in source
        assert 'containerOwners.Clear(); entityContainers.Clear();' in source
        with tempfile.TemporaryDirectory(prefix='event-container-index-') as directory:
            work = Path(directory)
            fixture=FIXTURE
            if plugin=='ArmoredTrainEvent':
                fixture=fixture.replace('h.ContainerEntity(ordinary)==null','h.ContainerEntity(ordinary)==ordinary.playerOwner').replace('h.ContainerEntity(npcInventory)==null','h.ContainerEntity(npcInventory)==npcInventory.playerOwner')
            (work/'Program.cs').write_text(fixture.replace(' METHODS',methods))
            (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
            (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>')
            subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
        print(f'PASS: {plugin} production index and lifecycle wiring',flush=True)


if __name__ == '__main__':
    main()
