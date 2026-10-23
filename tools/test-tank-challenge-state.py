#!/usr/bin/env python3
"""Execute production tank policies and end/refund handler with deterministic world doubles."""
from pathlib import Path
import re,subprocess,tempfile,argparse
ROOT=Path(__file__).resolve().parents[1]
def member(source,name):
 m=re.search(r'^        (?:private|public).*\b'+re.escape(name)+r'\s*(?:\(|\{)',source,re.M)
 if not m: raise AssertionError(name)
 a=source.index('{',m.start());i=a+1;d=1
 while d:d+=(source[i]=='{')-(source[i]=='}');i+=1
 return source[m.start():i]
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
 source=(ROOT/'src/plugins/TankChallenge.cs').read_text()
 code='''using System;using System.Linq;using System.Collections.Generic;
class BaseEntity{public ulong OwnerID;public bool IsDestroyed;public void Kill(){IsDestroyed=true;}}
class AutoTurret:BaseEntity{}
class Cupboard{public HashSet<ulong>Authorized=new();public bool IsAuthed(ulong id)=>Authorized.Contains(id);}
class BuildingBlock:BaseEntity{public Cupboard TC;public Cupboard GetBuildingPrivilege()=>TC;}
class HitInfo{public BaseEntity Initiator;public BasePlayer InitiatorPlayer=>Initiator as BasePlayer;}
class BasePlayer:BaseEntity {public ulong userID;public static BasePlayer FindByID(ulong id)=>null;public void ChatMessage(string s){}}
class Program {
 class Battle {public string Id="event",Tier="easy",Phase="tank";public ulong Owner=1,OriginalItem;public int OriginalAmount;public bool ConsumptionCommitted;public double CooldownUntil=4600;public bool Test,CleanupPending;public HashSet<BaseEntity>Entities=new();}
 class Refund{public ulong Owner,OriginalItem;public int OriginalAmount;public bool ConsumptionCommitted;public string Tier;}
 class Ledger{public List<Battle>Battles=new();public Dictionary<string,Refund>Refunds=new();public Dictionary<ulong,Dictionary<string,double>>Cooldowns=new();}
 class Record{public Battle Battle;public string Kind;public bool Dead;}
 static Record emission;
 HashSet<ulong>members=new(){1,2};bool ready=true;bool Ready()=>ready;
 IEnumerable<ulong>Team(ulong id)=>members;bool Member(Battle b,ulong id)=>members.Contains(id);
 bool Fighter(Battle b,BasePlayer p)=>ready&&data.Battles.Contains(b)&&p!=null&&members.Contains(p.userID);
 Record Find(BaseEntity e)=>e!=null&&entities.TryGetValue(e,out var r)?r:null;Record Source(BaseEntity e)=>Find(e);
 Ledger data=new();Dictionary<BaseEntity,Record>entities=new();bool cleaning;int writes;bool writeOK=true;
 class RecordJournal{}RecordJournal ledgerJournal;bool RuntimeContext(Ledger ledger,RecordJournal journal)=>true;
 bool Save(string refund=null,ulong owner=0){writes++;return writeOK;}void QueueBattleCleanup(Battle b){foreach(var entity in b.Entities.ToArray()){entity.Kill();entities.Remove(entity);}data.Battles.Remove(b);}void CloseTankSettlement(Battle b){}void CloseScientistDeployment(Battle b){}void Puts(string s){}void CleanupTestRewards(Battle b){}void CheckpointRefund(string key){}void Deliver(string key){}
 static int checks;static void Check(bool ok,string s){checks++;if(!ok)throw new Exception(s);}
'''+member(source,'Rules')+'\n'+member(source,'PlayerEndReason')+'\n'+member(source,'End')+'\n'+member(source,'Damage')+'''
 static Program Scenario(string phase="tank",bool test=false){var p=new Program();var b=new Battle{Phase=phase,Test=test};p.data.Battles.Add(b);p.data.Cooldowns[1]=new(){["easy"]=4600,["hard"]=7000};var entity=new BaseEntity();p.entities[entity]=new Record{Battle=b};b.Entities.Add(entity);return p;}
 static void Main(){
  var p=Scenario();var b=p.data.Battles[0];var e=p.entities.Keys.Single();p.End(b,true,"failure");
  Check(p.data.Refunds.Count==1&&!p.data.Cooldowns[1].ContainsKey("easy")&&p.data.Cooldowns[1]["hard"]==7000,"refund clears only this tier");
  Check(e.IsDestroyed&&p.data.Battles.Count==0,"failure removes enemy and releases slot");
  p.End(b,true,"duplicate");Check(p.data.Refunds.Count==1,"end callback idempotency");
  foreach(var phase in new[]{"delivery","descending"}){p=Scenario(phase);p.End(p.data.Battles[0],true,"air interruption");Check(p.data.Refunds.Count==1&&!p.data.Cooldowns[1].ContainsKey("easy"),"air interruption refunds own tier once");}
  foreach(var phase in new[]{"settling","scientists"}){p=Scenario(phase);p.End(p.data.Battles[0],true,"failure");Check(p.data.Refunds.Count==0&&p.data.Cooldowns[1]["easy"]==4600,"no refund after settlement begins");}
  p=Scenario();p.End(p.data.Battles[0],false,"timeout");Check(p.data.Refunds.Count==0&&p.data.Cooldowns[1].ContainsKey("easy"),"voluntary or timeout keeps cost");
  p=Scenario(test:true);p.End(p.data.Battles[0],true,"failure");Check(p.data.Refunds.Count==0,"test never enters formal economy");
  p=Scenario();p.data.Cooldowns[1]["easy"]=9999;p.End(p.data.Battles[0],true,"stale failure");Check(p.data.Cooldowns[1]["easy"]==9999,"stale event cannot erase later cooldown");
  p=Scenario();p.writeOK=false;p.End(p.data.Battles[0],true,"disk full");Check(p.data.Refunds.Count==1&&p.entities.Count==0,"save failure preserves in-memory entitlement while stopping enemy");
  Check(Rules.CanStart(false,3,4,1000,1000),"cooldown exact expiry");
  Check(!Rules.CanStart(true,1,4,0,1000),"one active event across tiers including scientists");
  Check(!Rules.CanStart(false,4,4,0,1000),"global capacity");
  Check(!Rules.CanStart(false,0,4,1001,1000),"tier cooldown enforced");
  Check(Rules.CanDamage(true,true,true,false,true,false),"team player damage");
  Check(!Rules.CanDamage(true,true,false,false,true,true),"outsider player protected despite TC");
  Check(Rules.CanDamage(true,false,false,true,true,true),"TC authorized block allowed without builder ownership");
  Check(!Rules.CanDamage(true,false,false,true,true,false),"unauthorized building protected");
  Check(!Rules.CanDamage(true,false,false,true,false,true),"scientist cannot damage authorized building");
  Check(!Rules.CanDamage(true,false,false,false,true,true),"doors containers TC vehicles protected");
  Check(!Rules.CanDamage(false,true,true,false,true,true),"inactive battle cannot damage");
  p=Scenario();b=p.data.Battles[0];var tank=new BaseEntity();var npc=new BaseEntity();p.entities[tank]=new Record{Battle=b,Kind="tank"};p.entities[npc]=new Record{Battle=b,Kind="npc"};
  var owner=new BasePlayer{userID=1};var teammate=new BasePlayer{userID=2};var outsider=new BasePlayer{userID=3};
  Check(p.Damage(owner,new HitInfo{Initiator=tank})==true,"production tank hits owner");
  Check(p.Damage(teammate,new HitInfo{Initiator=tank})==true,"production tank hits teammate");
  Check(p.Damage(outsider,new HitInfo{Initiator=tank})==false,"production blocks bystander");
  var block=new BuildingBlock{OwnerID=99,TC=new Cupboard{Authorized=new(){2}}};
  Check(p.Damage(block,new HitInfo{Initiator=tank})==true,"production allows teammate TC authorization despite different builder");
  block.TC.Authorized.Clear();Check(p.Damage(block,new HitInfo{Initiator=tank})==false,"TC revoke takes effect immediately");
  block.TC.Authorized.Add(1);Check(p.Damage(block,new HitInfo{Initiator=npc})==false,"scientist cannot damage TC authorized block");
  Check(p.Damage(new BaseEntity{OwnerID=1},new HitInfo{Initiator=tank})==false,"owned non-building remains protected");
  Check(p.Damage(tank,new HitInfo{Initiator=outsider})==false,"outsider cannot steal tank kill");
  Check(p.Damage(tank,new HitInfo{Initiator=owner})==true,"owner can damage tank");
  foreach(var phase in new[]{"delivery","descending"}){b.Phase=phase;Check(p.Damage(tank,new HitInfo{Initiator=owner})==false,"airborne tank invulnerable");Check(p.Damage(owner,new HitInfo{Initiator=tank})==false,"airborne tank cannot attack");}b.Phase="tank";
  var turret=new AutoTurret{OwnerID=2};Check(p.Damage(npc,new HitInfo{Initiator=turret})==true,"team turret can hit scientist");
  Check(p.Damage(tank,new HitInfo{Initiator=turret})==false,"turret cannot hit tank");
  p.members.Remove(2);Check(p.Damage(npc,new HitInfo{Initiator=turret})==false,"departed member turret loses access");
  p.members.Add(3);Check(p.Damage(tank,new HitInfo{Initiator=outsider})==true,"new teammate gains combat access");
  p.ready=false;Check(p.Damage(owner,new HitInfo{Initiator=tank})==false,"dependency failure blocks outgoing damage");
  Console.WriteLine($"PASS: {checks} production policy/refund lifecycle checks (native save/Unity not simulated).");
 }
}
'''
 with tempfile.TemporaryDirectory(prefix='tank-state-') as d:
  p=Path(d);(p/'Program.cs').write_text(code);(p/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(p/'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>')
  subprocess.run([args.dotnet,'run','--project',str(p/'Tests.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
