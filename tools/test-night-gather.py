#!/usr/bin/env python3
"""Check the production night-gather multiplier with item/player/sky stand-ins."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
SOURCE=(ROOT/'src/plugins/NightGather.cs').read_text()
def extract(pattern):
    m=re.search(pattern,SOURCE,re.M)
    if not m:raise ValueError(pattern)
    start=m.start();opening=SOURCE.index('{',start);end=opening+1;depth=1
    while depth:
        depth+=(SOURCE[end]=='{')-(SOURCE[end]=='}');end+=1
    return SOURCE[start:end]
CONFIG=re.sub(r'\[JsonProperty\([^\n]+\)\]\s*','',extract(r'^        private sealed class GatherConfig'))
APPLY=extract(r'^        private void ApplyNightMultiplier\(')
CODE='''using System;
using System.Collections.Generic;
class BasePlayer {public bool IsConnected=true;}
class Definition {public string shortname;}
class Item {public Definition info;public int amount;}
class TOD_Sky {public static TOD_Sky Instance;public bool IsNight;}
class Test {
'''+CONFIG+'''
 GatherConfig settings=new GatherConfig();HashSet<string> affectedItems;
'''+APPLY+'''
 static int checks;static void Check(bool ok,string label){checks++;if(!ok)throw new Exception(label);}
 static void Main(){var t=new Test();t.affectedItems=new HashSet<string>(t.settings.Shortnames);var p=new BasePlayer();
 Check(t.settings.NightMultiplier==5,"source default is 5x");
 foreach(var night in new[]{false,true})foreach(var name in new[]{"wood","stones","metal.ore","sulfur.ore","hq.metal.ore","hemp","scrap"}){
  TOD_Sky.Instance=new TOD_Sky{IsNight=night};var item=new Item{info=new Definition{shortname=name},amount=100};t.ApplyNightMultiplier(p,item);
  Check(item.amount==(night&&t.affectedItems.Contains(name)?500:100),"scope and rate "+name+night);
 }
 var n=new Item{info=new Definition{shortname="wood"},amount=10};TOD_Sky.Instance=new TOD_Sky{IsNight=true};t.settings.Enabled=false;t.ApplyNightMultiplier(p,n);Check(n.amount==10,"disabled");t.settings.Enabled=true;
 p.IsConnected=false;t.ApplyNightMultiplier(p,n);Check(n.amount==10,"disconnected");p.IsConnected=true;
 TOD_Sky.Instance=null;t.ApplyNightMultiplier(p,n);Check(n.amount==10,"missing sky");TOD_Sky.Instance=new TOD_Sky{IsNight=true};
 n.amount=int.MaxValue;t.ApplyNightMultiplier(p,n);Check(n.amount==int.MaxValue,"no integer overflow");
 n.amount=0;t.ApplyNightMultiplier(p,n);Check(n.amount==0,"zero amount");
 t.ApplyNightMultiplier(null,n);t.ApplyNightMultiplier(p,null);Check(true,"null inputs do not throw");
 Console.WriteLine(checks+" production NightGather scope/rate checks passed (stand-ins; not in-game gathering acceptance).");
 }}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='night-gather-tests-') as folder:
        work=Path(folder);(work/'Program.cs').write_text(CODE)
        (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings></PropertyGroup></Project>')
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
