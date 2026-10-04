#!/usr/bin/env python3
"""Exercise production ownership traversal and the live bridge's player boundary."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--dotnet', default='dotnet')
args = parser.parse_args()
source = (ROOT / 'src/plugins/ArmoredTrainEvent.cs').read_text()
method = source.split('        private Claim Source(BaseEntity e)', 1)[1].split('        private Claim Prepare', 1)[0]
bridge = (ROOT / 'src/plugins/ArmoredTrainLootHotfix.cs').read_text().split('private static bool SourcePrefix(BaseEntity __0) => ', 1)[1].split(';', 1)[0]
program = '''using System;
class BaseEntity { public BaseEntity Parent; public Claim Record; public BaseEntity GetParentEntity()=>Parent; }
class BasePlayer:BaseEntity { public bool IsNpc; }
class Claim {}
class Test {
Claim Find(BaseEntity e)=>e.Record;
bool SharedEntity(BaseEntity e)=>false;
private Claim Source(BaseEntity e) METHOD
static bool Prefix(BaseEntity __0)=>BRIDGE;
static void Check(bool b,string message){if(!b)throw new Exception(message);Console.WriteLine("PASS "+message);}
static void Main(){var t=new Test();var claim=new Claim();var wagon=new BaseEntity{Record=claim};
var player=new BasePlayer{Parent=wagon};var npc=new BasePlayer{Parent=wagon,IsNpc=true};
Check(t.Source(player)==null,"player on wagon is not an event container");
Check(t.Source(new BaseEntity{Parent=player})==null,"player child stops ownership traversal");
Check(t.Source(npc)==claim,"NPC ownership preserved");
Check(t.Source(new BaseEntity{Parent=wagon})==claim,"wagon child ownership preserved");
var box=new BaseEntity{Parent=wagon,Record=new Claim()};Check(t.Source(box)==box.Record,"crate retains own reward claim");
player.Parent=null;Check(t.Source(player)==null,"ground player remains ordinary inventory");
Check(!Prefix(player)&&Prefix(npc)&&Prefix(box)&&Prefix(null),"live bridge only skips real player ownership");
}}
'''.replace('METHOD', method).replace('BRIDGE', bridge)
with tempfile.TemporaryDirectory(prefix='train-player-inventory-') as d:
    p = Path(d)
    (p/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    (p/'test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
    (p/'Program.cs').write_text(program)
    subprocess.run([args.dotnet, 'run', '--project', str(p/'test.csproj'), '--verbosity', 'quiet'], check=True)
