#!/usr/bin/env python3
"""Test the shared streaming bank confirmation with real temporary snapshots."""
import argparse
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape
ROOT=Path(__file__).resolve().parents[1]
CODE=r'''
using System;using System.IO;using System.Linq;using System.Collections.Generic;using Newtonsoft.Json;
class Test{ MEMBERS
static int count;static void Check(bool yes,string why){count++;if(!yes)throw new Exception(why);}static void Main(string[] args){string file=args[0];var balances=Enumerable.Range(1,100000).ToDictionary(id=>id.ToString(),id=>(decimal)id+.25m);File.WriteAllText(file,JsonConvert.SerializeObject(new{Balances=balances}));var original=File.ReadAllBytes(file);Check(AccountSnapshot.Matches(file,new Dictionary<string,decimal>{{"1",1.25m},{"99999",99999.25m}},out long bytes)&&bytes==original.Length,"two exact accounts confirm beside 100000 accounts without a full DOM");Check(AccountSnapshot.HasBalances(file,out long checkedBytes)&&checkedBytes==original.Length,"schema-only streaming preflight covers full file");Check(File.ReadAllBytes(file).SequenceEqual(original),"sync and validation do not rewrite any account bytes");Check(!AccountSnapshot.Matches(file,new Dictionary<string,decimal>{{"missing",1}},out _),"every requested account must be present");Check(!AccountSnapshot.Matches(file,new Dictionary<string,decimal>{{"1",0}},out _),"a wrong balance cannot confirm credit");Check(!AccountSnapshot.Matches(file,new Dictionary<string,decimal>(),out _)&&!AccountSnapshot.Matches(file,Enumerable.Range(1,33).ToDictionary(i=>i.ToString(),i=>(decimal)i),out _),"confirmation target count is explicitly bounded");
foreach(string text in new[]{"{\"Balances\":{\"1\":1.25}","{\"Balances\":{\"1\":1.25,\"1\":0}}","{\"Balances\":{\"1\":1.25},\"Balances\":{}}","{\"Balances\":{\"1\":1.25}}{}","{\"Balances\":{\"1\":1.25,\"2\":{}}}","{\"Other\":1}"}){File.WriteAllText(file,text);bool matched=false;try{matched=AccountSnapshot.Matches(file,new Dictionary<string,decimal>{{"1",1.25m}},out _);}catch{}Check(!matched,"incomplete, duplicated, trailing or wrong-shaped bank data fails closed");}
File.WriteAllText(file,"{\"Metadata\":{\"ignored\":[1,2]},\"Balances\":{\"1\":1.25},\"Extra\":true}");Check(AccountSnapshot.Matches(file,new Dictionary<string,decimal>{{"1",1.25m}},out _),"harmless provider metadata can be skipped without changing balances");Check(AccountSnapshot.TryNumber(-20.25,out decimal negative)&&negative==-20.25m,"valid negative account balance is preserved");foreach(object value in new object[]{double.NaN,double.PositiveInfinity,true,"1.25"})Check(!AccountSnapshot.TryNumber(value,out _),"nonfinite or nonnumeric API output is rejected");Console.WriteLine("PASS: "+count+" shared account snapshot integrity/size/precision checks");}}
'''
def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--dotnet',default='dotnet');args=p.parse_args()
    with tempfile.TemporaryDirectory(prefix='account-snapshot-tests-')as folder:
        work=Path(folder);(work/'Program.cs').write_text(CODE.replace(' MEMBERS',(ROOT/'src/shared/AccountSnapshot.cs').read_text()));(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'));(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'bank.json')],check=True)
if __name__=='__main__':main()
