#!/usr/bin/env python3
"""Execute the canonical budget in distinct plugin-like types, including a reload."""
import argparse
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();helper=(ROOT/'src/shared/RewardFrameBudget.cs').read_text()
    code='using System;\n'+'\n'.join('class '+name+'{'+helper+'public static bool Take(int frame)=>RewardFrameBudget.TryTake(frame);}' for name in ('Tank','Heli','NpcInit','Daily','Kitty','Mini','MobileExpiry','Reloaded'))
    code+='''class Test{static void Main(){int grants=0;Func<int,bool>[] stages={Tank.Take,Heli.Take,NpcInit.Take,Daily.Take,Kitty.Take,Mini.Take,MobileExpiry.Take};for(int frame=0;frame<10000;frame++){int count=0;for(int i=0;i<stages.Length;i++)if(stages[(frame+i)%stages.Length](frame))count++;if(count!=1)throw new Exception("independent stages exceeded one shared slot");grants+=count;}if(Reloaded.Take(9999))throw new Exception("plugin reload reset server budget");if(!Reloaded.Take(10000)||Tank.Take(10000)||Heli.Take(10000)||MobileExpiry.Take(10000))throw new Exception("cross-plugin next-frame coordination");Console.WriteLine("PASS: "+grants+" frames share one slot across seven plugin-like stages and retain it over plugin reload");}}'''
    source=(ROOT/'src/plugins/TankChallenge.cs').read_text();at=source.index('private void InitializeScientist(');end=source.index('private void Tick()',at)
    assert 'RewardFrameBudget.TryTake' in source[at:end]
    with tempfile.TemporaryDirectory(prefix='shared-reward-budget-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(code);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)


if __name__=='__main__':main()
