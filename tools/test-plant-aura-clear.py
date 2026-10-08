#!/usr/bin/env python3
"""Exercise production crop collection/clear and scan budget with game stand-ins."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SOURCE = (ROOT / 'src/plugins/PlantAura.cs').read_text()


def method(name):
    match = re.search(r'^        private (?:int|bool|void) ' + name + r'\(', SOURCE, re.M)
    if not match:
        raise ValueError(name)
    start = match.start()
    end = SOURCE.index('{', start) + 1
    depth = 1
    while depth:
        depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
        end += 1
    return SOURCE[start:end]


def build_code():
    return '''using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
static class Time { public static float realtimeSinceStartup=100; }
struct Vector3 { public static Vector3 operator -(Vector3 a,Vector3 b)=>a; public static float SqrMagnitude(Vector3 a)=>0; }
class Transform { public Vector3 position; }
class BasePlayer { public ulong userID=1; public int Amount,Free=4; public Transform transform=new Transform(); }
class PlanterBox { public bool Allowed=true,IsDestroyed; public Transform transform=new Transform(); public List<object> children=new List<object>(); }
static class Vis { public static PlanterBox Current; public static void Entities(Vector3 p,float radius,List<PlanterBox> targets){targets.Add(Current);} }
static class PlantProperties { public enum State { Seedling,Ripe,Mature,Dying } }
class Properties { public object removeDyingItem=new object(); }
class GrowableEntity {
 public bool IsDestroyed,Reach=true,PickAllowed=true,DestroyOnPick,MultiHarvest,FailClear,FillOnPick;
 public PlanterBox Parent; public Transform transform=new Transform(); public Properties Properties=new Properties();
 public PlantProperties.State State=PlantProperties.State.Ripe; public int Picks,Clears,Clones;
 public Action OnPick; public object GetParentEntity()=>Parent;
 public bool CanClone(BasePlayer p)=>State!=PlantProperties.State.Dying;
 public void PickFruit(BasePlayer p){Picks++;if(!PickAllowed)return;p.Amount+=5;
  if(FillOnPick)p.Free=3;if(DestroyOnPick){IsDestroyed=true;Parent.children.Remove(this);}
  else State=MultiHarvest?PlantProperties.State.Mature:PlantProperties.State.Dying;OnPick?.Invoke();}
 public void TakeClones(BasePlayer p){Clones++;p.Amount+=2;IsDestroyed=true;Parent.children.Remove(this);}
 public void RemoveDying(BasePlayer p){Clears++;if(FailClear)return;p.Amount++;IsDestroyed=true;Parent.children.Remove(this);}
}
class Test {
 enum CollectMode { None,Harvest,Clone }
 class Session { public BasePlayer Player=new BasePlayer(); public CollectMode Collect=CollectMode.Harvest;public float Radius=4,LastActivity=1;public bool Plant; }
 const int OperationsPerScan=4;
 static readonly MethodInfo TakeClonesMethod=typeof(GrowableEntity).GetMethod("TakeClones");
 readonly Dictionary<ulong,Session> sessions=new Dictionary<ulong,Session>();
 int Warnings,PlantCalls;
 static bool CanUse(BasePlayer p,PlanterBox b)=>b!=null&&!b.IsDestroyed&&b.Allowed;
 static bool InReach(BasePlayer p,GrowableEntity c,float r)=>c.Reach;
 static bool CanCollectSafely(BasePlayer p)=>p.Free>=4;
 static int InventoryAmount(BasePlayer p)=>p.Amount;
 void WarnFull(Session s){Warnings++;} void PrintError(string s){throw new Exception(s);}
 void Close(ulong id,string reason){sessions.Remove(id);}
 int PlantInPlanter(Session s,PlanterBox p,int limit){PlantCalls++;return 0;}
'''+method('ScanPlayer')+'\n'+method('CollectFromCrop')+'\n'+method('TryClearCrop')+'''
 static int checks;
 static void Check(bool ok,string label){checks++;if(!ok)throw new Exception(label);}
 static (Test t,Session s,PlanterBox p,GrowableEntity c) Setup(){var t=new Test();var s=new Session();var p=new PlanterBox();var c=new GrowableEntity{Parent=p};p.children.Add(c);t.sessions.Add(s.Player.userID,s);return(t,s,p,c);}
 static void Main(){
 var x=Setup();Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==2&&x.c.IsDestroyed&&x.c.Picks==1&&x.c.Clears==1&&x.s.Player.Amount==6&&x.p.children.Count==0&&x.s.LastActivity==100,"ripe berry harvest gives fruit and residue, clears socket, counts both operations");
 Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==0&&x.s.Player.Amount==6,"repeat scan does not duplicate fruit or residue");
 x=Setup();x.c.DestroyOnPick=true;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==1&&x.c.Clears==0,"immediately disappearing crop not cleared again");
 x=Setup();x.c.MultiHarvest=true;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==1&&!x.c.IsDestroyed&&x.c.Clears==0,"living crop capable of another harvest preserved");
 x=Setup();x.c.State=PlantProperties.State.Seedling;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==0&&x.c.Picks==0&&x.c.Clears==0,"immature plant untouched");
 x=Setup();x.c.State=PlantProperties.State.Dying;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==1&&x.c.Picks==0&&x.s.Player.Amount==1,"previously dying plant cleared without harvesting twice");
 x=Setup();x.c.State=PlantProperties.State.Dying;x.s.Player.Free=3;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==0&&!x.c.IsDestroyed&&x.c.Clears==0&&x.t.Warnings==1&&x.s.LastActivity==1,"full inventory preserves residue and does not extend idle time");
 x=Setup();x.c.FillOnPick=true;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==1&&x.c.State==PlantProperties.State.Dying&&x.c.Clears==0,"capacity rechecked after fruit consumes space");x.s.Player.Free=4;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==1&&x.c.Picks==1&&x.s.Player.Amount==6,"later scan resumes clear safely");
 foreach(var reason in new[]{"permission","reach","parent","removed","no-item","no-properties"}){x=Setup();x.c.State=PlantProperties.State.Dying;
  if(reason=="permission")x.p.Allowed=false;if(reason=="reach")x.c.Reach=false;if(reason=="parent")x.c.Parent=new PlanterBox();if(reason=="removed")x.c.IsDestroyed=true;if(reason=="no-item")x.c.Properties.removeDyingItem=null;if(reason=="no-properties")x.c.Properties=null;
  Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==0&&x.c.Clears==0&&x.s.Player.Amount==0,"clear rejects "+reason);}
 foreach(var reason in new[]{"permission","reach","parent"}){x=Setup();var y=x;x.c.OnPick=()=>{if(reason=="permission")y.p.Allowed=false;if(reason=="reach")y.c.Reach=false;if(reason=="parent")y.c.Parent=new PlanterBox();};Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==1&&x.c.Clears==0,"revalidate after harvest: "+reason);}
 x=Setup();Check(x.t.CollectFromCrop(x.s,x.p,x.c,1)==1&&x.c.Clears==0,"one remaining operation defers clear");Check(x.t.CollectFromCrop(x.s,x.p,x.c,1)==1&&x.c.Picks==1&&x.c.Clears==1,"next scan clears within budget");
 x=Setup();Check(x.t.CollectFromCrop(x.s,x.p,x.c,0)==0&&x.c.Picks==0,"exhausted operation budget causes no changes");
 foreach(var mode in new[]{CollectMode.None,CollectMode.Clone}){x=Setup();x.s.Collect=mode;x.c.State=PlantProperties.State.Dying;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==0&&x.c.Clears==0,"dying plant not cleared in "+mode);}
 x=Setup();x.s.Collect=CollectMode.Clone;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==1&&x.c.Clones==1&&x.c.Clears==0&&x.s.Player.Amount==2,"clone path preserved");
 x=Setup();x.c.State=PlantProperties.State.Dying;x.c.FailClear=true;Check(x.t.CollectFromCrop(x.s,x.p,x.c,4)==0&&x.s.LastActivity==1,"failed native clear does not count as activity");
 x=Setup();var second=new GrowableEntity{Parent=x.p};var third=new GrowableEntity{Parent=x.p};x.p.children.Add(second);x.p.children.Add(third);x.s.Plant=true;Vis.Current=x.p;x.t.ScanPlayer(x.s);
 Check(x.c.IsDestroyed&&second.IsDestroyed&&!third.IsDestroyed&&third.Picks==0&&x.s.Player.Amount==12&&x.t.PlantCalls==0,"scan caps fruit plus clear at four operations");x.t.ScanPlayer(x.s);Check(third.IsDestroyed&&x.t.PlantCalls==1&&x.s.Player.Amount==18,"next scan finishes collection and reaches planting");
 Console.WriteLine(checks+" production Plant Aura harvest/clear checks passed (stand-ins, not game acceptance).");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--source', type=Path, default=ROOT / 'src/plugins/PlantAura.cs')
    args = parser.parse_args()
    global SOURCE
    SOURCE = args.source.read_text()
    with tempfile.TemporaryDirectory(prefix='plant-aura-clear-tests-') as folder:
        work = Path(folder)
        (work / 'Program.cs').write_text(build_code())
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings><NoWarn>0649</NoWarn></PropertyGroup></Project>')
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
