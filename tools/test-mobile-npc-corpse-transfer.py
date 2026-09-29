#!/usr/bin/env python3
"""Execute both plugins' actual transfer/scope handlers against native corpse transfer/clear ordering."""
from pathlib import Path
import re,subprocess,tempfile
ROOT=Path(__file__).resolve().parents[1]
def block(s,name):
 m=re.search(r'        private (?:static )?[\w<>?,]+ '+name+r'\(',s); a=s.index('{',m.start());i=a+1;d=1
 while d:d+=(s[i]=='{')-(s[i]=='}');i+=1
 return s[m.start():i]
common='''using System;using System.Linq;using System.Collections.Generic;
class BaseEntity{} class BasePlayer:BaseEntity{} class NPCPlayer:BasePlayer {public Inventory inventory=new();}
class Inventory{public ItemContainer containerMain=new(),containerWear=new(),containerBelt=new();}
class LootableCorpse:BaseEntity{public ItemContainer[] containers;}class NPCPlayerCorpse:LootableCorpse{}
class ItemContainer{public BaseEntity entityOwner;public BasePlayer playerOwner;public List<Item> Items=new();}
class Item{public ItemContainer parent;public int uid;}
class Plugin{public object Call(string n,params object[] a)=>null;}
class Tests{static int count;static void Check(bool ok,string text){if(!ok)throw new Exception(text);count++;}
'''
for plugin,rec,kind,npcKind,corpseKind,transfer,scope in [('ConvoyEvent','Record','string','"npc"','"corpse"','Transfer','corpseDrop'),('ArmoredTrainEvent','Claim','Kind','Kind.Npc','Kind.Corpse','CanTransfer','corpseScope')]:
 s=(ROOT/'src/plugins'/f'{plugin}.cs').read_text()
 handlers='\n'.join(block(s,n) for n in ['NpcCorpsePrefix','NpcCorpseFinalizer','NpcTakeFromPrefix','NpcTakeFromFinalizer','NativeNpcCorpseTransfer',transfer])
 rules='''public static bool AllowDeposit(bool sameContainer,bool playerActor,bool nativeCreation)=>sameContainer || !playerActor && nativeCreation;'''
 if plugin=='ArmoredTrainEvent':
  a=s.index('            public static bool Transfer(');b=s.index('{',a)+1;depth=1
  while depth:depth+=(s[b]=='{')-(s[b]=='}');b+=1
  rules=s[a:b]
 code=common+f'''
 enum Kind{{Npc,Corpse,Bag}}
 class {rec}{{public {kind} Kind;public string Event="event",EventId="event";public List<ulong> Members=new();}}
 class NpcCorpseContext{{public {rec} Record;public NPCPlayer Npc;public ItemContainer Main,Wear,Belt;public NPCPlayerCorpse Corpse;}}
 static NpcCorpseContext npcCorpseContext;static NPCPlayerCorpse npcTransferCorpse;static {rec} npcDeathScope,{scope};static Tests instance;
 Dictionary<BaseEntity,{rec}> registered=new();Plugin MobileEventRewards;bool spawning;BaseEntity spawningEntity;HashSet<ItemContainer> supplyContainers=new();
 {rec} Find(BaseEntity e)=>e!=null && registered.TryGetValue(e,out var r)?r:null;{rec} FindExact(BaseEntity e)=>Find(e);{rec} Source(BaseEntity e)=>Find(e);
 BaseEntity ContainerEntity(ItemContainer c)=>c?.entityOwner '''+('?? c?.playerOwner;' if plugin=='ArmoredTrainEvent' else ';')+'''
 object Loot(BasePlayer p,BaseEntity e)=>false;object LootDecision(BasePlayer p,BaseEntity e)=>false;
 static class Rules{'''+rules+'}\n'+handlers+f'''
 public static void Main(){{
 var h=new Tests();instance=h;var npc=new NPCPlayer();foreach(var c in new[]{{npc.inventory.containerMain,npc.inventory.containerWear,npc.inventory.containerBelt}})c.playerOwner=npc;
 h.registered[npc]=new {rec}{{Kind={npcKind}}};var corpse=new NPCPlayerCorpse();var belt=new Item{{uid=1,parent=npc.inventory.containerBelt}};var target=new ItemContainer{{entityOwner=corpse}};
 bool before=h.{transfer}(belt,target,null);
 Check(before=={str(plugin=='ConvoyEvent').lower()},"{plugin}: preserve evidence-specific pre-scope behavior (Train rejects source playerOwner; Convoy leaves unrecognized source alone)");
 int fallbackDrops=before?0:1;Check(fallbackDrops=={1 if plugin=='ArmoredTrainEvent' else 0},"old native MoveToContainer rejection reaches DropAndTossUpwards for Train");
 NpcCorpsePrefix(npc,out var deathPrevious);NpcTakeFromPrefix(corpse,npc,npc.inventory.containerMain,npc.inventory.containerWear,npc.inventory.containerBelt,out var takePrevious);
 Check(NativeNpcCorpseTransfer(belt,target,null) && h.{transfer}(belt,target,null),"exact original NPC belt reaches exact unspawned corpse through production transfer handler");
 Check(!NativeNpcCorpseTransfer(belt,new ItemContainer{{entityOwner=new NPCPlayerCorpse()}},null),"another corpse in same death callback is not allowed");
 Check(!NativeNpcCorpseTransfer(belt,target,new BasePlayer()),"player-driven insertion is not disguised as native transfer");
 var outsider=new Item{{parent=new ItemContainer{{playerOwner=new BasePlayer()}}}};Check(!NativeNpcCorpseTransfer(outsider,target,null),"other source container is not allowed");
 // Model native TakeFrom -> Clear main/belt -> ApplyLoot: an admitted issued item does not reach the ground fallback.
 fallbackDrops=0;if(h.{transfer}(belt,target,null)){{belt.parent=target;target.Items.Add(belt);}}else fallbackDrops++;
 NpcTakeFromFinalizer(takePrevious);Check(!NativeNpcCorpseTransfer(new Item{{parent=npc.inventory.containerBelt}},target,null),"CreateCorpse scope alone does not allow transfers after TakeFrom ended");
 target.Items.Clear();h.registered[corpse]=new {rec}{{Kind={corpseKind}}};var normalLoot=new Item{{uid=2}};
 Check(h.{transfer}(normalLoot,target,null),"native loot generation remains allowed only for exact bound corpse");target.Items.Add(normalLoot);
 Check(fallbackDrops==0 && target.Items.Count==1 && target.Items[0].uid==2,"native belt Clear removes issued gear and normal new-UID loot survives without ground drops");
 var unrelatedCorpse=new NPCPlayerCorpse();h.registered[unrelatedCorpse]=new {rec}{{Kind={corpseKind}}};Check(!h.{transfer}(new Item(),new ItemContainer{{entityOwner=unrelatedCorpse}},null),"normal loot creation cannot insert into a different same-event corpse");
 NpcCorpseFinalizer(deathPrevious);Check(npcCorpseContext==null && npcDeathScope==null && npcTransferCorpse==null,"outer scopes restored after native death");
 NpcCorpsePrefix(npc,out deathPrevious);NpcTakeFromPrefix(new NPCPlayerCorpse(),npc,npc.inventory.containerMain,npc.inventory.containerWear,new ItemContainer(),out takePrevious);Check(npcTransferCorpse==null,"wrong original belt argument rejects the whole transfer scope");NpcTakeFromFinalizer(takePrevious);NpcCorpseFinalizer(deathPrevious);
 NpcCorpsePrefix(npc,out deathPrevious);corpse=new NPCPlayerCorpse();NpcTakeFromPrefix(corpse,npc,npc.inventory.containerMain,npc.inventory.containerWear,npc.inventory.containerBelt,out takePrevious);target=new ItemContainer{{entityOwner=corpse}};belt.parent=npc.inventory.containerBelt;
 var otherNpc=new NPCPlayer();NpcCorpsePrefix(otherNpc,out var nestedDeath);NpcTakeFromPrefix(new NPCPlayerCorpse(),otherNpc,otherNpc.inventory.containerMain,otherNpc.inventory.containerWear,otherNpc.inventory.containerBelt,out var nestedTake);Check(!NativeNpcCorpseTransfer(belt,target,null),"unregistered nested NPC cannot inherit outer transfer privilege");
 try{{throw new Exception("native failure");}}catch{{}}finally{{NpcTakeFromFinalizer(nestedTake);NpcCorpseFinalizer(nestedDeath);}}
 Check(NativeNpcCorpseTransfer(belt,target,null),"nested exceptional callback restores exact outer source and corpse");NpcTakeFromFinalizer(takePrevious);NpcCorpseFinalizer(deathPrevious);
 Console.WriteLine("PASS "+count+" {plugin} native corpse production-handler checks");
 }}
}}
'''
 with tempfile.TemporaryDirectory(prefix='npc-corpse-transfer-') as td:
  p=Path(td);(p/'Program.cs').write_text(code);(p/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(p/'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>')
  subprocess.run(['/tmp/dotnet-portablemini/dotnet','run','--project',str(p/'Tests.csproj'),'--verbosity','quiet'],check=True)
