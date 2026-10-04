#!/usr/bin/env python3
"""Exercise actual icon matching/mutation methods with small Item substitutes."""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def method(source, name):
    match = re.search(r'        private (?:static )?[^\n{;]+\b' + re.escape(name) + r'\(', source)
    if not match:
        raise ValueError(name)
    start = match.start()
    line = source[start:source.index('\n', start)]
    if '=>' in line:
        return line + '\n'
    pos = source.index('{', start)
    depth = 0
    for end in range(pos, len(source)):
        depth += (source[end] == '{') - (source[end] == '}')
        if depth == 0:
            return source[start:end + 1] + '\n'
    raise ValueError(name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/ServerItemIcons.cs').read_text()
    methods = ''.join(method(source, name) for name in ('BigEndian', 'ValidatePng', 'Lookup', 'ApplyIcon', 'BeforeCanStack'))
    assert '__result' not in method(source, 'BeforeCanStack'), 'The icon patch must not override native stacking'
    harness = r'''
using System;
using System.Linq;
using System.Collections.Generic;
class Definition { public string shortname; }
class Item {
 public Definition info; public ulong skin, uid=123; public uint iconImageId;
 public int amount=7, position=4, dirty; public float condition=18;
 public string name="existing name"; public object parent=new object();
 public void MarkDirty(){dirty++;}
}
class Test {
 static Test instance; bool initialized=true; static int checks;
 Dictionary<string,Dictionary<ulong,uint>> icons=new Dictionary<string,Dictionary<ulong,uint>>(StringComparer.Ordinal);
 METHODS
 static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;}
 static Item Make(string shortname,ulong skin,uint crc=0)=>new Item{info=new Definition{shortname=shortname},skin=skin,iconImageId=crc};
 static void Reject(byte[] bytes,string name){try{ValidatePng(bytes);}catch(InvalidOperationException){checks++;return;}throw new Exception(name);}
 static void Main(){
  var p=new Test();instance=p;
  p.icons["supply.signal"]=new Dictionary<ulong,uint>{{78802410101UL,111},{78802410201UL,222}};
  p.icons["keycard_red"]=new Dictionary<ulong,uint>{{910260901UL,333}};
  Check(!p.ApplyIcon(null),"null item");
  Check(!p.ApplyIcon(new Item()),"null definition");
  var vanilla=Make("supply.signal",0,999);Check(!p.ApplyIcon(vanilla)&&vanilla.iconImageId==999&&vanilla.dirty==0,"vanilla preserved");
  var other=Make("supply.signal",888,999);Check(!p.ApplyIcon(other)&&other.iconImageId==999,"unregistered custom preserved");
  Check(!p.ApplyIcon(Make("wood",78802410101UL)),"matching skin on wrong carrier rejected");
  var zao=Make("radiationresisttea",9100000000000000011UL,999);Check(!p.ApplyIcon(zao)&&zao.iconImageId==999,"ZaoPills icon untouched");
  var heli=Make("supply.signal",78802410101UL);object parent=heli.parent;
  Check(p.ApplyIcon(heli)&&heli.iconImageId==111,"helicopter mapped");
  Check(heli.amount==7&&heli.position==4&&heli.uid==123&&heli.condition==18&&heli.name=="existing name"&&heli.parent==parent&&heli.skin==78802410101UL,"only image changes");
  Check(!p.ApplyIcon(heli)&&heli.dirty==1,"idempotent refresh");
  var tank=Make("supply.signal",78802410201UL);Check(p.ApplyIcon(tank)&&tank.iconImageId==222,"same carrier other identity");
  var card=Make("keycard_red",910260901UL);Check(p.ApplyIcon(card)&&card.iconImageId==333,"card mapped");
  var fresh=Make("supply.signal",78802410101UL);BeforeCanStack(heli,fresh);Check(fresh.iconImageId==heli.iconImageId&&fresh.amount==7&&heli.amount==7,"old/new icon normalized before stacking without merging");
  BeforeCanStack(heli,tank);Check(heli.skin!=tank.skin&&heli.iconImageId!=tank.iconImageId,"different tiers remain different");
  p.icons["supply.signal"][78802410101UL]=444;BeforeCanStack(heli,fresh);Check(heli.iconImageId==444&&fresh.iconImageId==444,"updated artwork changes both sides");
  p.initialized=false;var inactive=Make("supply.signal",78802410101UL,12);Check(!p.ApplyIcon(inactive)&&inactive.iconImageId==12,"uninitialized plugin does not mutate");
  instance=null;BeforeCanStack(heli,fresh);Check(heli.amount==7&&fresh.amount==7,"unloaded prefix inert");
  byte[] png=new byte[33];byte[] sig={137,80,78,71,13,10,26,10};Array.Copy(sig,png,8);
  png[11]=13;png[12]=73;png[13]=72;png[14]=68;png[15]=82;png[18]=1;png[22]=1;png[24]=8;png[25]=6;
  ValidatePng(png);checks++; // Header validation only; production files are decoded separately by Pillow.
  Reject(null,"null PNG");Reject(new byte[23],"truncated PNG");Reject(new byte[2097153],"oversized PNG");
  var bad=(byte[])png.Clone();bad[0]=0;Reject(bad,"bad signature");
  bad=(byte[])png.Clone();bad[18]=0;Reject(bad,"zero width");
  bad=(byte[])png.Clone();bad[18]=3;Reject(bad,"width exceeds 512");
  bad=(byte[])png.Clone();bad[25]=2;Reject(bad,"opaque RGB rejected");
  Console.WriteLine("PASS: "+checks+" actual-method checks; identity/quantity/ownership unchanged; no runtime access.");
 }
}
'''.replace('METHODS', methods)
    with tempfile.TemporaryDirectory(prefix='server-icons-tests-') as directory:
        work = Path(directory)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings><Nullable>disable</Nullable></PropertyGroup></Project>')
        (work / 'Program.cs').write_text(harness)
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
