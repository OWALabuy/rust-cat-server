#!/usr/bin/env python3
"""Execute production container index and kill bookkeeping without Rust runtime.
Native lifecycle evidence (installed Assembly-CSharp): ModularVehicleInventory's
constructor is the only assignment site for its two containers; Dispose frees
both. BaseModularVehicle creates Inventory only in ServerInit/PreServerLoad when
null. LootableCorpse.TakeFrom asserts containers == null, then creates them once;
OnCorpsePopulate follows TakeFrom. Attach/restore/populate index those points.
Explicit IndexContainers tests model a known-owner rebuild, not detection of
unannounced private-field replacement by arbitrary external plugins.
"""
from pathlib import Path
import re,subprocess,tempfile
s=Path('src/plugins/ConvoyEvent.cs').read_text()
def method(n):
 m=re.search(r'        private [^\n]+ '+n+r'\(',s);a=s.index('{',m.start());i=a+1;d=1
 while d:d+=(s[i]=='{')-(s[i]=='}');i+=1
 return s[m.start():i]
code='''using System;using System.Linq;using System.Collections.Generic;
class BaseNetworkable{}class BaseEntity:BaseNetworkable{public bool IsDestroyed;}class BasePlayer:BaseEntity{}class ItemContainer{public BaseEntity entityOwner;public BasePlayer playerOwner;public List<int> itemList=new();}
class LootableCorpse:BaseEntity{public ItemContainer[] containers;}class Inventory{public ItemContainer ModuleContainer=new(),ChassisContainer=new();}class ModularCar:BaseEntity{public Inventory Inventory=new();}class LootContainer:BaseEntity{public ItemContainer inventory=new();}
class Test{Dictionary<ItemContainer,BaseEntity> containerOwners=new();Dictionary<BaseEntity,HashSet<ItemContainer>> entityContainers=new();Dictionary<ulong,BaseEntity> live=new();bool cleaning,spawning;int saves;class Record{public ulong Id;public string Kind,Event="run";public bool Dead;}class Ledger{public Dictionary<ulong,Record> Entities=new();}Ledger ledger=new();enum Phase{Patrol,Looting}class Run{public string Id="run";public Phase Phase;}Run Current=new();Dictionary<BaseEntity,Record> records=new();Record FindExact(BaseEntity e)=>e!=null&&records.TryGetValue(e,out var r)?r:null;bool Save(){saves++;return true;}void NextTick(Action a){}void Finish(string s){}class Rules{public static bool SameEvent(string a,string b,bool cleaning)=>!cleaning&&a==b;}
void RemoveConvoyRecord(ulong id,Record expected){if(ledger.Entities.TryGetValue(id,out var current)&&ReferenceEquals(current,expected))ledger.Entities.Remove(id);}
'''+''.join(method(n) for n in ['OwnsIndexedContainer','ForgetContainers','IndexContainers','ContainerEntity','OnEntityKill'])+'''
static int checks;static void Check(bool b,string s){if(!b)throw new Exception(s);checks++;}
static void Main(){var h=new Test();var player=new BasePlayer();var pc=new ItemContainer{playerOwner=player};Check(h.ContainerEntity(pc)==null,"ordinary player inventory stays outside activity index");var npc=new BasePlayer();Check(h.ContainerEntity(new ItemContainer{playerOwner=npc})==null,"NPC backpack semantics unchanged");var direct=new BaseEntity();Check(h.ContainerEntity(new ItemContainer{entityOwner=direct})==direct,"native entityOwner takes precedence");
var corpse=new LootableCorpse{containers=new[]{new ItemContainer(),new ItemContainer(),new ItemContainer()}};h.IndexContainers(corpse);Check(corpse.containers.All(c=>h.ContainerEntity(c)==corpse),"all corpse containers registered by exact identity");Check(h.ContainerEntity(new ItemContainer())==null,"unrelated new container not inferred from event");
var old=corpse.containers[0];var replacement=new ItemContainer();corpse.containers[0]=replacement;h.IndexContainers(corpse);Check(h.ContainerEntity(old)==null&&h.ContainerEntity(replacement)==corpse,"explicit owner rebuild removes obsolete container and maps replacement");corpse.IsDestroyed=true;Check(h.ContainerEntity(replacement)==null&&!h.entityContainers.ContainsKey(corpse),"destroyed owner lookup removes stale mappings");
var car=new ModularCar();h.IndexContainers(car);Check(h.ContainerEntity(car.Inventory.ModuleContainer)==car&&h.ContainerEntity(car.Inventory.ChassisContainer)==car,"both modular containers indexed");var original=car.Inventory.ModuleContainer;car.Inventory.ModuleContainer=new ItemContainer();Check(h.ContainerEntity(original)==null&&h.ContainerEntity(car.Inventory.ModuleContainer)==car,"known obsolete mapping rebuilds just its owner");
h.ForgetContainers(car);Check(h.containerOwners.Count==0,"owner removal clears every reverse mapping");h.IndexContainers(car);h.IndexContainers(car);Check(h.containerOwners.Count==2&&h.entityContainers.Count==1,"repeat attach/restore is idempotent");
var foreign=new BaseEntity();car.Inventory.ModuleContainer.entityOwner=foreign;Check(h.ContainerEntity(car.Inventory.ModuleContainer)==foreign,"explicit native owner remains authoritative");car.Inventory.ModuleContainer.entityOwner=null;
var r=new Record{Id=1,Kind="car"};h.records[car]=r;h.live[1]=car;h.ledger.Entities[1]=r;h.cleaning=true;h.OnEntityKill(car);Check(h.saves==0&&h.live.Count==0&&h.ledger.Entities.Count==0&&h.containerOwners.Count==0,"batch kill removes ledger/index without per-entity writes");
var body=new LootableCorpse{containers=new[]{new ItemContainer()}};r=new Record{Id=2,Kind="corpse"};h.records[body]=r;h.live[2]=body;h.ledger.Entities[2]=r;h.IndexContainers(body);h.cleaning=false;h.OnEntityKill(body);Check(h.saves==1&&!h.ledger.Entities.ContainsKey(2),"ordinary corpse disappearance remains durable");
var guard=new BaseEntity();r=new Record{Id=3,Kind="npc",Dead=true};h.records[guard]=r;h.ledger.Entities[3]=r;h.OnEntityKill(guard);Check(h.saves==2&&h.ledger.Entities.ContainsKey(3),"dead NPC record retained for native corpse creation");
Console.WriteLine(checks+" production container/kill checks passed");}}
'''
# Enforce persistence on exceptional cleanup, not only the successful Schedule path.
f=method('Finish');assert 'finally { cleaning = false; Save(); }' in f
assert f.index('try')<f.index('ClearCombatZone()')<f.index('EndEvent')<f.index('finally')
assert 'IndexContainers(entity)' in s[s.index('private void OnServerInitialized'):s.index('private bool CoreReady')]
assert 'IndexContainers(corpse)' in method('OnCorpsePopulate')
assert 'IndexContainers(e)' in method('Attach')
assert 'live.Values' not in method('ContainerEntity')
with tempfile.TemporaryDirectory(prefix='convoy-container-index-') as d:
 p=Path(d);(p/'Program.cs').write_text(code);(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><WarningLevel>0</WarningLevel></PropertyGroup></Project>');subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
print('6 lifecycle/persistence wiring checks passed')
