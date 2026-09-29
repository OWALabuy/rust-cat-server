#!/usr/bin/env python3
"""Execute production configuration loading; no live configuration or server changes."""
import argparse, runpy, subprocess, tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
member=runpy.run_path(str(ROOT/'tools/test-tank-challenge-state.py'))['member']
STUBS=r'''
using System;using System.Collections.Generic;using System.Linq;
class JsonPropertyAttribute:Attribute{public JsonPropertyAttribute(string name){}}
static class Mathf{public static int Clamp(int n,int min,int max)=>Math.Clamp(n,min,max);}
class ConfigFile{public object Value;public bool Fail;public T ReadObject<T>(){if(Fail)throw new Exception();return (T)Value;}}
class Parent{protected virtual void LoadConfig(){}}
class Program:Parent{
 ConfigFile Config=new();Settings settings;int saves;void SaveConfig(){saves++;}void PrintError(string s){}
 class Tier{public int Crates;}
 Dictionary<string,Tier> Tiers=new(){["easy"]=new(),["medium"]=new(),["hard"]=new(),["elite"]=new()};
 static int checks;static void Check(bool b,string why){checks++;if(!b)throw new Exception(why);}
'''
HARNESS=r'''
 static Program Load(Settings input,bool fail=false){var p=new Program();p.Config.Value=input;p.Config.Fail=fail;p.LoadConfig();return p;}
 static void Main(){
  var p=Load(new Settings());Check(p.Tiers.Values.Select(t=>t.Crates).SequenceEqual(new[]{9,15,21,27}),"new defaults applied to actual tier parameters");
  Check(p.settings.Cooldown==900,"latest cooldown preserved");
  p=Load(new Settings{CrateCounts=null});Check(p.Tiers["elite"].Crates==27&&p.saves==1,"legacy null configuration migrated and saved");
  p=Load(new Settings{CrateCounts=new(){["easy"]=12}});Check(p.Tiers["easy"].Crates==12&&p.Tiers["medium"].Crates==15,"explicit custom value kept, missing tiers filled");
  p=Load(new Settings{CrateCounts=new(){["easy"]=0,["medium"]=-1,["hard"]=65,["elite"]=64}});
  Check(p.Tiers.Values.Select(t=>t.Crates).SequenceEqual(new[]{9,15,21,64}),"invalid counts fall back and boundary value remains valid");
  p=Load(null,true);Check(!p.settings.Enabled&&p.Tiers["easy"].Crates==9,"invalid JSON fails closed with complete defaults");
  Console.WriteLine($"PASS: {checks} production crate configuration checks.");
 }
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
 source=(ROOT/'src/plugins/TankChallenge.cs').read_text()
 with tempfile.TemporaryDirectory(prefix='tank-crates-') as folder:
  work=Path(folder);(work/'Program.cs').write_text(STUBS+member(source,'Settings')+source[source.index('        protected override void LoadConfig()'):source.index('        protected override void SaveConfig()')]+HARNESS)
  (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
  (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>')
  subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
