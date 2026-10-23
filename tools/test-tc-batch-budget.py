#!/usr/bin/env python3
"""Count the production budget shared by concurrent building operations."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',Path(__file__).with_name('test-zao-pills-rewards.py'));helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;
static class Time{public static int frameCount;}
class Test{class Settings{public int BlocksPerBatch=10;}Settings settings=new();int batchFrame=-1,blocksThisFrame,preparationsThisFrame;readonly System.Diagnostics.Stopwatch batchClock=new();
METHOD
static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
static void Main(){var t=new Test();int total=0;for(int job=0;job<100;job++)for(int block=0;block<10;block++)if(t.TrySpendBatchBudget())total++;
Check(total>0&&total<=10,"100 concurrent jobs share ten attempts rather than ten each");Time.frameCount++;Check(t.TrySpendBatchBudget(),"next frame resumes work");System.Threading.Thread.Sleep(4);Check(!t.TrySpendBatchBudget(),"elapsed slice stops later operations");Time.frameCount++;Check(t.TrySpendBatchBudget(),"spent time does not poison next frame");Console.WriteLine("PASS: production shared block-count/time budget; resource/permission behavior covered by repair tests");}}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/TcBatchUpgrade.cs').read_text();method=helper.member(source,'private bool TrySpendBatchBudget(')
    assert 'job.Blocks.Count > 0 && TrySpendBatchBudget()' in helper.member(source,'private void Tick(')
    with tempfile.TemporaryDirectory(prefix='tc-budget-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(CODE.replace('METHOD',method));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)


if __name__=='__main__':main()
