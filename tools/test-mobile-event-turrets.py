#!/usr/bin/env python3
"""Execute production mobile-event turret target, damage, death and corpse handlers offline."""
from pathlib import Path
import argparse,re,subprocess,tempfile
ROOT=Path(__file__).resolve().parents[1]
def method(s,n):
 m=re.search(r'        private [^\n=]+ '+re.escape(n)+r'\(',s)
 st=s.index('{',m.start());end=st+1;d=1
 while d:
  d+=(s[end]=='{')-(s[end]=='}');end+=1
 return s[m.start():end]
def line(s,n): return next(l for l in s.splitlines() if 'private ' in l and re.search(r'\b'+n+r'\(',l))
COMMON=r'''
using System;using System.Collections.Generic;using System.Linq;using System.Reflection;
namespace Rust {enum DamageType{Collision}}
struct Vector3 {public float x;public static float Distance(Vector3 a,Vector3 b)=>Math.Abs(a.x-b.x);}
class Transform{public Vector3 position;}
class GameObject {public BaseEntity Entity;public BaseEntity ToBaseEntity()=>Entity;}
class BaseEntity {public GameObject gameObject;public BaseEntity(){gameObject=new GameObject{Entity=this};}public Transform transform=new();public bool IsDestroyed;public ulong OwnerID;public BaseEntity creatorEntity;public string PrefabName="npc-corpse";public object net=new();}
class BaseCombatEntity:BaseEntity{}
class BasePlayer:BaseCombatEntity{public bool IsNpc,IsConnected=true,Dead;public ulong userID;public bool IsDead()=>Dead;public bool IsSleeping()=>false;}
class NPCPlayer:BasePlayer{}
class ScientistNPC:NPCPlayer{}
class NPCPlayerCorpse:BaseEntity{}
class BaseVehicle:BaseCombatEntity{}
class HotAirBalloon:BaseCombatEntity{}
class Inventory{public void Clear(){}}
class TriggerBase {
 public bool enabled=true,BlockEntry;public int EntryCalls;public HashSet<GameObject> contents=new();public HashSet<BaseEntity> entityContents=new();
 public Action<BaseEntity> OnEntityEnterTrigger,OnEntityLeaveTrigger;
 public void OnEntityEnter(BaseEntity entity){EntryCalls++;if(BlockEntry)return;entityContents.Add(entity);OnEntityEnterTrigger?.Invoke(entity);}
}
class AccessTools {public static MethodInfo Method(Type t,string name,Type[] types)=>t.GetMethod(name,types);}
class AutoTurret:BaseCombatEntity{public Inventory inventory=new();public TriggerBase targetTrigger=new();public ScientistNPC target;public float sightRange=30;public void SetTarget(ScientistNPC npc){target=npc;}}
class NPCAutoTurret:AutoTurret{}
class HitInfo {public BaseEntity Initiator,WeaponPrefab,Weapon;public BasePlayer InitiatorPlayer=>Initiator as BasePlayer;public DamageList damageTypes=new();public bool DidHit=true,DoHitEffects=true;}
class DamageList{public bool Has(Rust.DamageType t)=>false;public void Set(Rust.DamageType t,float v){}public float Total()=>10;public void Clear(){}}
class Plugin {public object Call(string s,params object[] a)=>null;}
static class Checks{public static int Count;public static void Check(bool ok,string text){if(!ok)throw new Exception(text);Count++;Console.WriteLine("PASS "+text);}}
'''
BASE=r'''
 enum Phase{Patrol,Battle,Combat,Looting} enum Kind{Npc,Turret,Engine,Wagon,Corpse}
 class Run{public double AbsentSince=42;public string Id="current";public Phase Phase;public HashSet<ulong> Members=new(){7,8};public HashSet<ulong> Defeated=new();}
 class REC{public string Event="current",EventId="current",Prefab,KindString;public KIND Kind;public bool Dead,Filled;public ulong Id,Token;public List<ulong> Members=new();}
 Run Current=new();bool healthy=true,patched=true,cleaning;Vector3 center,Center;
 Dictionary<BaseEntity,REC> records=new(),pending=new();Dictionary<ulong,BaseEntity> entities=new();Plugin MobileEventCombat=new();
 int claims,completed;bool finished;int turretCandidateRepairs,turretCandidateRemovals;
 private static readonly MethodInfo TurretEnterMethod=AccessTools.Method(typeof(TriggerBase),"OnEntityEnter",new[]{typeof(BaseEntity)});
 REC Find(BaseEntity e)=>e!=null&&records.TryGetValue(e,out var r)?r:null;
 REC FindExact(BaseEntity e)=>Find(e);REC Source(BaseEntity e)=>Find(e);BaseEntity Entity(ulong id)=>entities.TryGetValue(id,out var e)?e:null;
 bool SharedEntity(BaseEntity e)=>false;bool CoreReady()=>healthy&&patched;AutoTurret ProtectedPushedCar(BaseEntity e)=>null;
 bool Save()=>true;void TryComplete(){completed++;}void TrySettlement(){completed++;}void IndexContainers(BaseEntity e){} void Finish(string reason){finished=true;}
 void ClaimActor(BasePlayer p,BaseEntity e,HitInfo hit){claims++;}void ClaimAttack(BasePlayer p,BaseEntity e,HitInfo hit){claims++;}
 void NextTick(Action a)=>a();void Attach(BaseEntity e,REC r){records[e]=r;}
 REC Prepare(BaseEntity e,Kind k){var r=new REC{Kind=KCORPSE};pending[e]=r;return r;}
 static class Rules {public static bool GuardInZone(float d)=>d<=150;public static bool Defeat(Run r,ulong id,double now){r.Defeated.Add(id);return true;}public static bool Fighter(bool member,bool online,bool alive,bool sleeping,float d)=>member&&online&&alive&&!sleeping&&d<=150;}
 double Now=>100;
 public static void RunCandidateTests(){
  var h=new CASE();var npc=new ScientistNPC{IsNpc=true};var rec=new REC{Id=1,Kind=KNPC};h.records[npc]=rec;h.entities[1]=npc;
  var turret=new AutoTurret{OwnerID=7};turret.targetTrigger.contents.Add(npc.gameObject);int callbacks=0;
  turret.targetTrigger.OnEntityEnterTrigger=e=>callbacks++;
  h.Current.Phase=Phase.Patrol;h.RefreshTurretCandidates(turret);
  Checks.Check(turret.targetTrigger.entityContents.Count==0,"LABEL patrol does not register candidates or claim");
  h.Current.Phase=COMBAT;h.RefreshTurretCandidates(turret);
  Checks.Check(turret.targetTrigger.entityContents.Contains(npc)&&callbacks==1&&h.turretCandidateRepairs==1,"LABEL first claim repairs pre-existing blocked entrant");
  Checks.Check(turret.target==null,"LABEL repair only registers candidate and preserves native target selection");
  h.RefreshTurretCandidates(turret);Checks.Check(callbacks==1&&turret.targetTrigger.EntryCalls==1,"LABEL repeated native scans do not duplicate registration");
  turret.target=npc;h.Current.Phase=Phase.Patrol;h.RefreshTurretCandidates(turret);
  Checks.Check(turret.target==null&&!turret.targetTrigger.entityContents.Contains(npc)&&turret.targetTrigger.contents.Contains(npc.gameObject),"LABEL disengage revokes target but preserves physical entrant for re-claim");
  h.Current.Phase=COMBAT;h.Current.Members=new HashSet<ulong>{99};turret.target=npc;h.RefreshTurretCandidates(turret);
  Checks.Check(turret.target==null,"LABEL handoff clears stale target even after candidate already left");
  Checks.Check(!turret.targetTrigger.entityContents.Contains(npc),"LABEL handoff excludes previous owner's turret");
  var next=new AutoTurret{OwnerID=99};next.targetTrigger.contents.Add(npc.gameObject);h.RefreshTurretCandidates(next);
  Checks.Check(next.targetTrigger.entityContents.Contains(npc),"LABEL new team's turret registers same survivor without movement or respawn");
  h.Current.Members.Add(7);turret.targetTrigger.BlockEntry=true;h.RefreshTurretCandidates(turret);
  Checks.Check(!turret.targetTrigger.entityContents.Contains(npc),"LABEL native entry hook veto remains effective");
  turret.targetTrigger.BlockEntry=false;h.RefreshTurretCandidates(turret);Checks.Check(turret.targetTrigger.entityContents.Contains(npc),"LABEL lifted hook veto allows later scan repair");
  npc.transform.position=new Vector3{x=31};h.RefreshTurretCandidates(turret);
  Checks.Check(!turret.targetTrigger.entityContents.Contains(npc),"LABEL out of native sight range is removed");
  npc.transform.position=new Vector3{x=30};h.RefreshTurretCandidates(turret);
  Checks.Check(turret.targetTrigger.entityContents.Contains(npc),"LABEL native sight range boundary is accepted");
  npc.Dead=true;h.RefreshTurretCandidates(turret);Checks.Check(!turret.targetTrigger.entityContents.Contains(npc),"LABEL dead guard is removed");npc.Dead=false;
  npc.transform.position=new Vector3{x=151};turret.sightRange=200;h.RefreshTurretCandidates(turret);Checks.Check(!turret.targetTrigger.entityContents.Contains(npc),"LABEL battle zone boundary remains protected even with larger turret range");
  var foreign=new ScientistNPC();turret.targetTrigger.contents.Add(foreign.gameObject);h.RefreshTurretCandidates(turret);Checks.Check(!turret.targetTrigger.entityContents.Contains(foreign),"LABEL unrelated NPC untouched");
  npc.transform.position=new Vector3();turret.targetTrigger.enabled=false;h.RefreshTurretCandidates(turret);Checks.Check(!turret.targetTrigger.entityContents.Contains(npc),"LABEL disabled native trigger is not repaired");
  turret.targetTrigger.enabled=true;h.Current=null;h.RefreshTurretCandidates(turret);Checks.Check(!turret.targetTrigger.entityContents.Contains(npc),"LABEL no active event does no repair work");
 }
 public static void RunTests(){
  var h=new CASE();h.Current.Phase=COMBAT;
  var npc=new ScientistNPC{IsNpc=true};var rec=new REC{Id=1,Kind=KNPC};h.records[npc]=rec;h.entities[1]=npc;
  var owner=new BasePlayer{userID=7};var turret=new AutoTurret{OwnerID=7};var hit=new HitInfo{Initiator=turret};
  Checks.Check(h.DECISION(npc,hit)==true,"LABEL team turret can damage native scientist");
  turret.transform.position=new Vector3{x=900};Checks.Check(h.DECISION(npc,hit)==true,"LABEL no hidden center-distance restriction on team turret");
  Checks.Check(h.Current.AbsentSince==42,"LABEL automatic damage does not refresh human absence timer");
  owner.IsConnected=false;owner.Dead=true;Checks.Check(h.DECISION(npc,hit)==true,"LABEL owner online/alive is not required during retained team ownership");
  Checks.Check(h.CanEntityBeTargeted(npc,turret) is bool yes&&yes,"LABEL TruePVE targeting override explicitly allows owned team turret");
  Checks.Check(h.OnTurretTarget(turret,npc)==null,"LABEL native OnTurretTarget allow uses null not non-null true");
  turret.OwnerID=99;Checks.Check(h.DECISION(npc,hit)==false&&h.OnTurretTarget(turret,npc) is bool,"LABEL outsider turret cannot target or damage");
  turret.OwnerID=0;Checks.Check(h.DECISION(npc,hit)==false,"LABEL unowned turret rejected");
  turret.OwnerID=7;hit.Initiator=new NPCAutoTurret{OwnerID=7};Checks.Check(h.DECISION(npc,hit)==false,"LABEL native NPC turret cannot impersonate player turret");
  hit.Initiator=new BaseEntity{OwnerID=7,creatorEntity=turret};Checks.Check(h.DECISION(npc,hit)==false,"LABEL creator and owner metadata alone never authorize automatic source");
  hit.Initiator=turret;npc.transform.position=new Vector3{x=151};Checks.Check(h.DECISION(npc,hit)==false&&h.OnTurretTarget(turret,npc) is bool,"LABEL guard outside battle zone is protected from turret");
  npc.transform.position=new Vector3{x=150};Checks.Check(h.DECISION(npc,hit)==true,"LABEL exact 150m guard boundary allowed");npc.transform.position=new Vector3();
  h.Current.Phase=Phase.Patrol;Checks.Check(h.DECISION(npc,hit)==false&&h.claims==0,"LABEL turret neither damages nor invokes automatic first-claim path during patrol");
  h.Current.Phase=COMBAT;h.Current.Members=new HashSet<ulong>{8};Checks.Check(h.DECISION(npc,hit)==false,"LABEL departed original owner loses turret authorization after handoff");
  h.Current.Members.Add(7);h.healthy=false;Checks.Check(h.DECISION(npc,hit)==false,"LABEL unhealthy protection fails closed");h.healthy=true;
  hit.Initiator=owner;owner.IsConnected=true;owner.Dead=false;Checks.Check(h.DECISION(npc,hit)==true,"LABEL existing personal bullet/HV player attribution preserved");
  hit.Initiator=npc;var building=new BaseCombatEntity();Checks.Check(h.DECISION(building,hit)==false,"LABEL enemy fire still cannot damage buildings");
  Checks.Check(h.CanEntityBeTargeted(new ScientistNPC(),turret)==null,"LABEL foreign NPC targeting remains unhandled");
  EXTRA
  hit.Initiator=turret;h.OnEntityDeath(npc,hit);Checks.Check(!h.finished&&rec.Dead&&h.Current.Defeated.Contains(1)&&h.completed==1,"LABEL valid turret kill records defeat and settles instead of abnormal retreat");
  Checks.Check(rec.Members.SequenceEqual(new ulong[]{8,7})||rec.Members.OrderBy(x=>x).SequenceEqual(new ulong[]{7,8}),"LABEL turret kill copies current fixed team for loot");
  var corpse=new NPCPlayerCorpse();h.OnCorpsePopulate(npc,corpse);var corpseRec=h.records[corpse];
  h.Current.Members.Clear();rec.Members.Clear();Checks.Check(corpseRec.Members.OrderBy(x=>x).SequenceEqual(new ulong[]{7,8}),"LABEL NPC corpse keeps copied death-team after ownership changes");
  h=new CASE();h.Current.Phase=COMBAT;rec=new REC{Id=1,Kind=KNPC};h.records[npc]=rec;h.entities[1]=npc;hit.Initiator=new AutoTurret{OwnerID=99};h.OnEntityDeath(npc,hit);
  Checks.Check(h.finished&&!rec.Dead&&h.completed==0,"LABEL unauthorized turret death fails closed without victory reward");
 }
'''
def build_case(source,train):
 case='TrainTests' if train else 'ConvoyTests';rec='Claim' if train else 'Record'
 methods=['RefreshTurretCandidates','TeamTurret','DefenderAttack' if train else 'GuardAttack','DamageDecision' if train else 'Damage','CanEntityBeTargeted','OnTurretTarget','OnEntityDeath','OnCorpsePopulate']
 if train:methods+=['EnemyInZone']
 lines=line(source,'Fighter')+('\n'+line(source,'Direct') if not train else '')
 # Convoy OnTurretTarget has a body on a separate line; all methods are extracted verbatim.
 extra=''
 if train:
  extra='var activityTurret=new AutoTurret();var tr=new Claim{Id=2,Kind=Kind.Turret};h.records[activityTurret]=tr;h.entities[2]=activityTurret;hit.Initiator=turret;Checks.Check(h.DamageDecision(activityTurret,hit)==false,"train activity turrets remain personal-combat targets");'
 base=BASE.replace('CASE',case).replace('REC',rec).replace('KIND','Kind' if train else 'string').replace('KCORPSE','Kind.Corpse' if train else '"corpse"').replace('KNPC','Kind.Npc' if train else '"npc"').replace('COMBAT','Phase.Combat' if train else 'Phase.Battle').replace('DECISION','DamageDecision' if train else 'Damage').replace('LABEL','train' if train else 'convoy').replace('EXTRA',extra)
 return 'class '+case+'{\n'+base+'\n'+lines+'\n'+'\n'.join(method(source,n) for n in methods)+'\n}'
def main():
 p=argparse.ArgumentParser();p.add_argument('--dotnet',default='/tmp/dotnet-portablemini/dotnet');a=p.parse_args()
 convoy=(ROOT/'src/plugins/ConvoyEvent.cs').read_text();train=(ROOT/'src/plugins/ArmoredTrainEvent.cs').read_text()
 program=COMMON+build_case(convoy,False)+build_case(train,True)+'\nclass Program{static void Main(){ConvoyTests.RunTests();TrainTests.RunTests();ConvoyTests.RunCandidateTests();TrainTests.RunCandidateTests();Console.WriteLine(Checks.Count+" production turret handler checks passed");}}'
 with tempfile.TemporaryDirectory(prefix='mobile-turret-tests-') as folder:
  d=Path(folder);(d/'Program.cs').write_text(program);(d/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(d/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169</NoWarn></PropertyGroup></Project>')
  subprocess.run([a.dotnet,'run','--project',str(d),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
