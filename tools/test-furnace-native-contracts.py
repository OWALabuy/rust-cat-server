#!/usr/bin/env python3
"""Check installed Rust per-item smelting and item-clock persistence contracts by IL."""
import argparse
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
CODE=r'''
using System;using System.Linq;using Mono.Cecil;using Mono.Cecil.Cil;
class Test{
static int checks;static void Check(bool ok,string text){if(!ok)throw new Exception(text);checks++;Console.WriteLine("PASS "+text);}
static bool Call(Instruction i,string type,string method)=>i.Operand is MethodReference r&&r.DeclaringType.FullName==type&&r.Name==method;
static bool Field(Instruction i,string type,string field)=>i.Operand is FieldReference f&&f.DeclaringType.FullName==type&&f.Name==field;
static void Main(string[]args){using var game=ModuleDefinition.ReadModule(args[0]);
Func<string,string,MethodDefinition> method=(t,n)=>game.Types.Single(x=>x.Name==t).Methods.Single(x=>x.Name==n);
var cook=method("BaseOven","Cook").Body.Instructions;
Check(cook.Any(i=>Call(i,"BaseOven","GetSmeltingSpeed"))&&cook.Any(i=>Call(i,"BaseOven","IncreaseCookTime")),"oven delegates scaled total time to IncreaseCookTime");
var split=method("BaseOven","IncreaseCookTime").Body.Instructions;
Check(split.Any(i=>i.OpCode.Code==Code.Div)&&split.Any(i=>i.Operand is MethodReference m&&m.Name=="get_Count"&&m.DeclaringType.Name.StartsWith("List"))&&split.Any(i=>Call(i,"Item","OnCycle")),"native smelting divides by active stack count and cycles each item");
var cycle=method("ItemModCookable","CycleCooking").Body.Instructions;
Check(cycle.Any(i=>i.OpCode.Code==Code.Ldfld&&Field(i,"Item","cookTimeLeft"))&&cycle.Any(i=>i.OpCode.Code==Code.Stfld&&Field(i,"Item","cookTimeLeft"))&&cycle.Any(i=>i.OpCode.Code==Code.Sub),"each item owns and decrements its own cook time");
Check(cycle.Any(i=>i.OpCode.Code==Code.Stfld&&Field(i,"Item","amount"))&&cycle.Any(i=>Call(i,"Item","Remove")),"native completion consumes that item rather than another ore stack");
var save=method("Item","Save").Body.Instructions;
Check(save.Any(i=>Field(i,"Item","cookTimeLeft"))&&save.Any(i=>i.OpCode.Code==Code.Stfld&&Field(i,"ProtoBuf.Item","cooktime")),"item clock is serialized in native item protobuf");
var load=method("Item","Load").Body.Instructions;
int timer=load.ToList().FindIndex(i=>i.OpCode.Code==Code.Stfld&&Field(i,"Item","cookTimeLeft"));int created=load.ToList().FindIndex(i=>Call(i,"Item","OnItemCreated"));
Check(timer>=0&&created>timer,"server Item.Load invokes item-created callbacks after loading saved cook time");
var init=method("ItemModCookable","OnItemCreated").Body.Instructions;
Check(init.Any(i=>i.OpCode.Code==Code.Stfld&&Field(i,"Item","cookTimeLeft")),"cookable item-created callback resets the native clock, requiring matched-bank restore");
Console.WriteLine("PASS: "+checks+" installed smelting/item-clock contracts; no Unity method executed. MVID="+game.Mvid);
}}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');args=parser.parse_args()
 with tempfile.TemporaryDirectory(prefix='furnace-native-contract-') as tmp:
  p=Path(tmp);(p/'Program.cs').write_text(CODE);(p/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
  dll=ROOT/'RustDedicated_Data/Managed/Mono.Cecil.dll'
  (p/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="Mono.Cecil"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
  subprocess.run([args.dotnet,'run','--project',str(p/'Test.csproj'),'--verbosity','quiet','--',str(ROOT/'RustDedicated_Data/Managed/Assembly-CSharp.dll')],check=True)
if __name__=='__main__':main()
