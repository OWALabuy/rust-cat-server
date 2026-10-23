#!/usr/bin/env python3
"""Exercise actual corpse-fire and native bag-transfer methods without loading Rust."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--dotnet', default='dotnet')
args = p.parse_args()
source = (ROOT / 'src/plugins/OilRigWaves.cs').read_text()
methods = source.split('// BEGIN CORPSE FIRE', 1)[1].split('\n', 1)[1].split('// END CORPSE FIRE', 1)[0]
context = 'private sealed class CorpseDropContext' + source.split('private sealed class CorpseDropContext', 1)[1].split('private static CorpseDropContext corpseDrop;', 1)[0]
spawn = 'private void OnEntitySpawned(BaseNetworkable entity)' + source.split('private void OnEntitySpawned(BaseNetworkable entity)', 1)[1].split('            var npc = entity as HumanNPC;', 1)[0] + '\n}\n'
assert 'if (CanBurnCorpse(target, victim, hit))' in source
assert 'if (NativeCorpseBagTransfer(destination, item, player)) return null;' in source
for method in ('BeforeCorpseDrop', 'AfterCorpseDrop', 'BeforeCorpseBagTakeFrom'):
    assert 'nameof(' + method + ')' in source
program = r'''
using System; using System.Collections.Generic; using System.Linq;
namespace Rust { public enum DamageType { Heat } }
class BaseNetworkable { public Net net = new(); }
class Net { public ID ID = new(); } class ID { public ulong Value; }
class Transform { public bool position = true; }
class BaseEntity : BaseNetworkable { public ulong OwnerID; public string PrefabName="corpse"; public Transform transform=new(); }
class BaseCombatEntity : BaseEntity { }
class LootableCorpse : BaseCombatEntity { public ItemContainer[] containers; }
class NPCPlayerCorpse : LootableCorpse { }
class PlayerCorpse : LootableCorpse { }
class DroppedItemContainer : BaseEntity { public ItemContainer inventory=new(); }
class BasePlayer : BaseCombatEntity { public bool Member=true; public static BasePlayer Online; public static BasePlayer FindByID(ulong id)=>id==1?Online:null; }
class FireBall : BaseEntity { public BaseEntity creatorEntity; }
class HitInfo { public BasePlayer InitiatorPlayer; public BaseEntity Initiator; public Damage damageTypes=new(); }
class Damage { public float heat=2,other; public float Get(Rust.DamageType t)=>heat; public float Total()=>heat+other; }
class Item { public ItemContainer parent; } class ItemContainer { public List<Item> itemList=new(); }
class EntityRecord { public ulong Id; public string Kind="corpse",Prefab="corpse"; }
class Run { public bool Closing,Open=true,LootSuspended; public string MapId="map"; public ulong Token=7; public List<EntityRecord> Entities=new(); }
static class Rules { public static bool SameMap(string a,string b)=>a==b; }
static class SaveRestore { public static string WipeId="map"; }
class Harness {
bool RuntimeCurrent=>ReferenceEquals(instance,this);static Harness instance; static CorpseDropContext corpseDrop; bool ioFailed,saveOK=true; int saves;
class OwnedEntity {public Run Run;public EntityRecord Record;}
Dictionary<ulong,OwnedEntity> owned=new();
bool CombatEnabled(Run r)=>r.Open&&!r.LootSuspended;
bool PositionIn(Run r,bool p)=>p;
bool MemberIn(Run r,BasePlayer p)=>p!=null&&p.Member;
object LootRule(BasePlayer p,BaseEntity e)=>rLootBlocked?(object)false:null;
bool rLootBlocked;
void Record(Run r,BaseEntity e,string kind) { e.OwnerID=r.Token; var rec=new EntityRecord{Id=e.net.ID.Value,Kind=kind,Prefab=e.PrefabName};r.Entities.Add(rec);owned[rec.Id]=new OwnedEntity{Run=r,Record=rec}; }
bool ChangeNativeCandidate(BaseNetworkable entity,bool add)=>true;bool Save(Run r=null){saves++;return saveOK;}
CONTEXT
METHODS
SPAWN
static int checks; static void Check(bool b,string name){checks++;if(!b)throw new Exception(name);}
public static void Main(){
var h=new Harness();instance=h;var r=new Run();var c=new NPCPlayerCorpse();c.net.ID.Value=10;h.Record(r,c,"corpse");
var p=new BasePlayer();var hit=new HitInfo{InitiatorPlayer=p};
Check(h.CanBurnCorpse(r,c,hit),"member heat allowed");
Check(!h.CanBurnCorpse(r,new PlayerCorpse(),hit),"player corpse excluded");
Check(!h.CanBurnCorpse(r,new BaseCombatEntity(),hit),"crates excluded");
hit.damageTypes.heat=0;Check(!h.CanBurnCorpse(r,c,hit),"non heat blocked");hit.damageTypes.heat=2;
hit.damageTypes.other=1;Check(!h.CanBurnCorpse(r,c,hit),"mixed explosion blocked");hit.damageTypes.other=0;
p.Member=false;Check(!h.CanBurnCorpse(r,c,hit),"outsider blocked");p.Member=true;
c.transform.position=false;Check(!h.CanBurnCorpse(r,c,hit),"corpse outside blocked");c.transform.position=true;
r.Closing=true;Check(!h.CanBurnCorpse(r,c,hit),"cleanup blocked");r.Closing=false;
r.Open=false;Check(!h.CanBurnCorpse(r,c,hit),"closed combat blocked");r.Open=true;
r.LootSuspended=true;Check(!h.CanBurnCorpse(r,c,hit),"suspended blocked");r.LootSuspended=false;
h.ioFailed=true;Check(!h.CanBurnCorpse(r,c,hit),"persistence fault blocked");h.ioFailed=false;
h.rLootBlocked=true;Check(!h.CanBurnCorpse(r,c,hit),"loot lock blocked");h.rLootBlocked=false;
Check(!h.CanBurnCorpse(r,c,null),"unknown hit blocked");hit.InitiatorPlayer=null;
hit.Initiator=new FireBall{creatorEntity=p};Check(h.CanBurnCorpse(r,c,hit),"fire creator recovered");
BasePlayer.Online=p;hit.Initiator=new FireBall{OwnerID=1};Check(h.CanBurnCorpse(r,c,hit),"fire owner recovered");
hit.Initiator=null;Check(!h.CanBurnCorpse(r,c,hit),"unattributed fire blocked");
c.containers=new[]{new ItemContainer()};var item=new Item{parent=c.containers[0]};c.containers[0].itemList.Add(item);
BeforeCorpseDrop(c,out var previous);Check(corpseDrop?.Run==r,"exact corpse scope");
var bag=new DroppedItemContainer();bag.net.ID.Value=11;
BeforeCorpseBagTakeFrom(bag,new[]{c.containers[0]},0);Check(corpseDrop.Bag==null,"unrelated array rejected");
BeforeCorpseBagTakeFrom(bag,c.containers,0.5f);Check(corpseDrop.Bag==null,"non-native fraction rejected");
BeforeCorpseBagTakeFrom(bag,c.containers,0);Check(corpseDrop.Bag==bag,"pre-spawn destination bound");
item.parent=null;Check(h.NativeCorpseBagTransfer(bag.inventory,item,null),"native detached-item move allowed");
Check(!h.NativeCorpseBagTransfer(bag.inventory,item,p),"player cannot use scope");
Check(!h.NativeCorpseBagTransfer(new ItemContainer(),item,null),"wrong destination blocked");
Check(!h.NativeCorpseBagTransfer(bag.inventory,new Item(),null),"foreign item blocked");
var unrelated=new DroppedItemContainer();unrelated.net.ID.Value=12;h.OnEntitySpawned(unrelated);Check(!h.owned.ContainsKey(12),"unrelated spawn untouched");
h.OnEntitySpawned(bag);Check(h.owned[11].Run==r&&bag.OwnerID==7&&h.saves==1,"bag claimed and saved");
Check(r.Entities.Last().Kind=="corpse","bag shares corpse lifecycle");
BeforeCorpseDrop(new PlayerCorpse(),out var nested);Check(corpseDrop==null,"nested foreign drop isolated");AfterCorpseDrop(nested);Check(corpseDrop.Bag==bag,"nested finalizer restores scope");
AfterCorpseDrop(previous);Check(corpseDrop==null,"outer finalizer restores scope");
Check(!h.NativeCorpseBagTransfer(bag.inventory,item,null),"scope cannot leak after completion/exception");
c.OwnerID=99;BeforeCorpseDrop(c,out previous);Check(corpseDrop==null,"wrong owner excluded");AfterCorpseDrop(previous);c.OwnerID=7;
r.MapId="old";BeforeCorpseDrop(c,out previous);Check(corpseDrop==null,"old wipe excluded");AfterCorpseDrop(previous);r.MapId="map";
BeforeCorpseDrop(c,out previous);var failedBag=new DroppedItemContainer();failedBag.net.ID.Value=13;
BeforeCorpseBagTakeFrom(failedBag,c.containers,0);h.saveOK=false;h.OnEntitySpawned(failedBag);
Check(r.LootSuspended,"failed bag persistence suspends loot");AfterCorpseDrop(previous);
Console.WriteLine($"PASS: {checks} production corpse-fire/bag-scope assertions; no server loaded.");
}}
'''.replace('CONTEXT', context).replace('METHODS', methods).replace('SPAWN', spawn)
with tempfile.TemporaryDirectory(prefix='oilrig-corpse-tests-') as directory:
    work = Path(directory)
    (work / 'Program.cs').write_text(program)
    (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>')
    subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)
