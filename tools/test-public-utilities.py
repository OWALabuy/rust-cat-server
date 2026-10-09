#!/usr/bin/env python3
"""Run the actual plugin with isolated native adapters; optionally check local DLL compatibility."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
STUBS = r'''
using System; using System.Collections.Generic;
namespace Newtonsoft.Json {public class JsonPropertyAttribute:Attribute {public JsonPropertyAttribute(string s){}}}
namespace Oxide.Plugins {
 public class InfoAttribute:Attribute {public InfoAttribute(string a,string b,string c){}}
 public class DescriptionAttribute:Attribute {public DescriptionAttribute(string s){}}
 public class ConsoleCommandAttribute:Attribute {public ConsoleCommandAttribute(string s){}}
 public class ConfigFile {public bool Fail;public object Value;public T ReadObject<T>(){if(Fail)throw new Exception("invalid JSON");return (T)Value;} public void WriteObject(object o,bool b){Value=o;}}
 public class Scheduler {public Action EveryAction;public void Every(float s,Action a){EveryAction=a;}}
 public class RustPlugin {public ConfigFile Config=new();public Scheduler timer=new();public List<Action> ticks=new();public int Warnings;
  protected virtual void LoadDefaultConfig(){} protected virtual void LoadConfig(){} protected virtual void SaveConfig(){}
  public void Puts(string s){} public void PrintError(string s){} public void PrintWarning(string s){Warnings++;}
  public void NextTick(Action a){ticks.Add(a);} public void RunTicks(){var q=ticks.ToArray();ticks.Clear();foreach(var a in q)a();}}
}
public class ConsoleSystem {public class Arg {public object Connection;public bool IsAdmin;public string Reply;public void ReplyWith(string s){Reply=s;}}}
public class BaseNetworkable {public static List<BaseNetworkable> serverEntities=new();public bool IsDestroyed;}
public class Item {}
public class WaterTreatmentWaterTank:BaseNetworkable {public static float maximumPressure=360;public float Pressure;public float timeSinceLastPressureIncrease=99;}
public class WaterTreatmentFlowRateBroadcast {public static float WaterTreatmentBroadcastFlowRate;}
public class Powergrid {public static bool enabled=true;public static int simulatePowerPlantFuses;}
public class PowergridManager:BaseNetworkable {
 public static PowergridManager ServerInstance;public int CurrentStage=4;public int Real, Sockets=18;
 public static int GetCurrentStage(bool b)=>ServerInstance?.CurrentStage??0;
 public int Server_GetFuseSocketsCount()=>Sockets;
 public int Server_GetPowerPlantInsertedFuses()=>Math.Max(0,Real+Powergrid.simulatePowerPlantFuses);
 public static void Server_GatherInsertedFuses(List<Item> items){for(int i=0;i<(ServerInstance?.Real??0);i++)items.Add(new Item());}}
public class PowergridStageConfig {
 public static PowergridStageConfig instance=new();public class StageData {public int requiredFuses;}
 public int GetNumberOfStages()=>4;
 public bool TryGetStageDataForStage(int n,out StageData d){d=n<1||n>4?null:new StageData{requiredFuses=new[]{1,4,10,18}[n-1]};return d!=null;}}
'''
TESTS = r'''
using System;using System.Reflection;using Oxide.Plugins;
class Tests {
 static int checks;
 static void Check(bool ok,string why){if(!ok)throw new Exception(why);checks++;}
 static object Call(PublicUtilities p,string method,params object[] args)=>typeof(PublicUtilities).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(p,args);
 static void Set(PublicUtilities p,string field,object value){var s=typeof(PublicUtilities).GetField("settings",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(p);s.GetType().GetField(field).SetValue(s,value);}
 static PublicUtilities New(bool enabled=true){var p=new PublicUtilities();Call(p,"LoadDefaultConfig");Set(p,"Enabled",enabled);return p;}
 static void Reset(int real=0,int baseline=0){BaseNetworkable.serverEntities.Clear();Powergrid.enabled=true;Powergrid.simulatePowerPlantFuses=baseline;PowergridManager.ServerInstance=new PowergridManager{Real=real};WaterTreatmentWaterTank.maximumPressure=360;}
 static void Main(){
  Reset();var off=New(false);var t=new WaterTreatmentWaterTank{Pressure=40};BaseNetworkable.serverEntities.Add(t);Call(off,"OnServerInitialized");Check(t.Pressure==40&&Powergrid.simulatePowerPlantFuses==0,"disabled plugin changes nothing");Call(off,"Unload");
  Reset(3,2);var p=New();t=new WaterTreatmentWaterTank{Pressure=40};BaseNetworkable.serverEntities.Add(t);Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==15,"only missing fuses simulated");Check(t.Pressure==360&&t.timeSinceLastPressureIncrease==0,"native tank pressure topped up");
  p.timer.EveryAction();Check(Powergrid.simulatePowerPlantFuses==15,"repeat checks do not compound simulation");
  PowergridManager.ServerInstance.Real=7;p.timer.EveryAction();Check(Powergrid.simulatePowerPlantFuses==11,"player fuses reduce deficit");
  PowergridManager.ServerInstance.Real=0;p.timer.EveryAction();Check(Powergrid.simulatePowerPlantFuses==18,"fuse exhaustion repaired");
  t.Pressure=400;p.timer.EveryAction();Check(t.Pressure==400,"existing higher pressure not reduced");
  t.Pressure=320;Call(p,"Unload");Check(Powergrid.simulatePowerPlantFuses==2&&t.Pressure==320,"unload restores baseline and leaves pressure to decay");p.timer.EveryAction();Check(t.Pressure==320,"queued timer cannot refill after unload");
  var reload=New();Call(reload,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==18,"reload reacquires without accumulating");Call(reload,"Unload");Check(Powergrid.simulatePowerPlantFuses==2,"reload preserves original baseline");
  Reset(0,-100);p=New();Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==18,"negative native simulation cannot hide real fuse count");Call(p,"Unload");Check(Powergrid.simulatePowerPlantFuses==-100,"negative baseline restored");
  Reset(0,40);p=New();Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==40,"higher existing simulation retained");Call(p,"Unload");
  Reset();p=New();Call(p,"OnServerInitialized");Powergrid.simulatePowerPlantFuses=5;p.timer.EveryAction();Check(Powergrid.simulatePowerPlantFuses==5&&p.Warnings==2,"external write suspends ownership (initial missing tank warning included)");p.timer.EveryAction();Check(p.Warnings==2,"conflict warning not spammed");Call(p,"Unload");Check(Powergrid.simulatePowerPlantFuses==5,"unload preserves external override");
  Reset();p=New();Set(p,"Power",false);t=new WaterTreatmentWaterTank();BaseNetworkable.serverEntities.Add(t);Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==0&&t.Pressure==360,"water switch works independently");Call(p,"Unload");
  Reset();p=New();Set(p,"Water",false);t=new WaterTreatmentWaterTank();BaseNetworkable.serverEntities.Add(t);Call(p,"OnServerInitialized");Check(t.Pressure==0&&Powergrid.simulatePowerPlantFuses==18,"power switch works independently");Call(p,"Unload");
  Reset();Powergrid.enabled=false;p=New();t=new WaterTreatmentWaterTank();BaseNetworkable.serverEntities.Add(t);Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==0&&t.Pressure==0,"disabled native grid respected");Call(p,"Unload");
  Reset();PowergridManager.ServerInstance=null;p=New();Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==0,"missing native manager safe");Call(p,"Unload");
  Reset();PowergridManager.ServerInstance.Sockets=0;p=New();Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==0,"no plant sockets safe");Call(p,"Unload");
  Reset();p=New();Set(p,"Stage",2);Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==4,"optional stage uses native threshold");Call(p,"Unload");
  Reset();p=New();Set(p,"Stage",99);Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==0,"invalid stage does not force power");Call(p,"Unload");
  Reset();p=New();t=new WaterTreatmentWaterTank();Call(p,"OnEntitySpawned",t);Call(p,"Unload");p.RunTicks();Check(t.Pressure==0,"pending spawn safe after unload");
  Reset();p=New();Call(p,"OnServerInitialized");t=new WaterTreatmentWaterTank();Call(p,"OnEntitySpawned",t);p.RunTicks();Check(t.Pressure==360,"replacement native tank discovered");Call(p,"OnEntitySpawned",t);p.RunTicks();Call(p,"OnEntityKill",t);t.Pressure=10;p.timer.EveryAction();Check(t.Pressure==10,"killed tank removed even after duplicate spawn");Call(p,"Unload");
  Reset();p=New();PowergridManager.ServerInstance.CurrentStage=0;t=new WaterTreatmentWaterTank();BaseNetworkable.serverEntities.Add(t);Call(p,"OnServerInitialized");Check(t.Pressure==0,"water waits for native stage propagation");PowergridManager.ServerInstance.CurrentStage=4;p.timer.EveryAction();Check(t.Pressure==360,"water starts on later native power tick");
  WaterTreatmentWaterTank.maximumPressure=float.NaN;t.Pressure=10;p.timer.EveryAction();Check(t.Pressure==10,"invalid native maximum not propagated");WaterTreatmentWaterTank.maximumPressure=360;
  var ordinary=new ConsoleSystem.Arg{Connection=new object()};Call(p,"Status",ordinary);Check(ordinary.Reply==null,"ordinary player cannot invoke admin diagnostics");var admin=new ConsoleSystem.Arg{Connection=new object(),IsAdmin=true};Call(p,"Status",admin);Check(admin.Reply.Contains("stage=4"),"admin diagnostics available");var console=new ConsoleSystem.Arg();Call(p,"Status",console);Check(console.Reply!=null,"server console diagnostics available");Call(p,"Unload");
  Reset();p=New();Set(p,"Interval",float.NaN);Call(p,"LoadConfig");Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==0,"invalid configuration fails closed");Call(p,"Unload");
  p=New();p.Config.Fail=true;Call(p,"LoadConfig");Call(p,"OnServerInitialized");Check(Powergrid.simulatePowerPlantFuses==0,"malformed config fails closed");Call(p,"Unload");
  Console.WriteLine($"PASS: {checks} PublicUtilities behavior checks; isolated adapters, no live server.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--compile', action='store_true')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='public-utilities-test-') as directory:
        work = Path(directory)
        (work / 'Source.cs').write_text((ROOT / 'src/plugins/PublicUtilities.cs').read_text())
        (work / 'Stubs.cs').write_text(STUBS)
        (work / 'Tests.cs').write_text(TESTS)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Tests.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Tests.csproj'), '--verbosity', 'quiet'], check=True)
    if args.compile:
        spec = importlib.util.spec_from_file_location('compiler', ROOT / 'tools/compile-monument-events.py')
        compiler = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(compiler)
        compiler.PLUGINS += ('PublicUtilities',)
        sys.argv = ['compile', '--dotnet', args.dotnet, 'PublicUtilities']
        compiler.main()


if __name__ == '__main__':
    main()
