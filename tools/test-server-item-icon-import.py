#!/usr/bin/env python3
"""Production icon import state machine with real bounded PNG reads and a fake ImageLibrary boundary."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
from xml.sax.saxutils import escape
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('icons',ROOT/'tools/test-server-item-icons.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
spec2=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');members=importlib.util.module_from_spec(spec2);spec2.loader.exec_module(members)
CODE=r'''
using System;using System.Linq;using System.IO;using System.Collections.Generic;using System.Security.Cryptography;
namespace UnityEngine{static class Time{public static int frameCount;}}
static class Interface{public static class Oxide{public static string DataDirectory;}}
class Plugin{public string Name="ImageLibrary";public bool IsLoaded=true,Inline,Missing;public int Imports,Lookups;public Dictionary<string,string> Urls;public Action Callback;public object Call(string name,params object[] args){if(name=="ImportImageList"){Imports++;Urls=(Dictionary<string,string>)args[1];Callback=(Action)args[4];if(Inline)Complete();return null;}throw new Exception("unexpected API "+name);}public T Call<T>(string name,params object[] args){Lookups++;if(name=="HasImage")return (T)(object)!Missing;if(name=="GetImage")return (T)(object)"123";throw new Exception("unexpected lookup");}public void Complete(){var cb=Callback;Callback=null;cb?.Invoke();}}
class Timer{readonly List<(double due,Action action)> work=new();double now;public void Once(float delay,Action callback){work.Add((now+delay,callback));}public void Frame(){now+=.021;UnityEngine.Time.frameCount++;var due=work.Where(x=>x.due<=now).ToArray();foreach(var x in due){work.Remove(x);x.action();}}public void Frames(int count){for(int i=0;i<count;i++)Frame();}}
class Test{
 const string Name="ServerItemIcons";Settings settings=new();bool stopped,initialized=true,importing;int generation,refreshes;Plugin ImageLibrary=new();Timer timer=new();Dictionary<string,Dictionary<ulong,uint>> icons=new(){{"old",new(){{1,99}}}};static int reads,largest,checks;void BeginWorldRefresh(){refreshes++;}void PrintWarning(string s){}void PrintError(string s){}void Puts(string s){}
 int budgetFrame=int.MinValue;double frameSpentMs;
 MEMBERS
 static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static Test New(int count){var p=new Test();for(int i=0;i<count;i++)p.settings.Bindings.Add(new Binding{Shortname="signal",Skin=(ulong)i+1,Icon="icon"+i});return p;}
 static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];string path=Path.Combine(args[0],Name,"icons");Directory.CreateDirectory(path);byte[] png=new byte[33];new byte[]{137,80,78,71,13,10,26,10}.CopyTo(png,0);png[11]=13;png[12]=73;png[13]=72;png[14]=68;png[15]=82;png[18]=1;png[22]=1;png[24]=8;png[25]=6;for(int i=0;i<256;i++)File.WriteAllBytes(Path.Combine(path,"icon"+i+".png"),png);
 var p=New(256);p.ImportIcons();Check(reads==0&&p.ImageLibrary.Imports==0,"starting import only freezes bounded config and schedules work");for(int i=0;i<256;i++){int before=reads;p.timer.Frame();Check(reads-before==1&&p.ImageLibrary.Imports==0,"at most one real PNG read/hash per frame before one final external batch");}p.timer.Frame();Check(p.ImageLibrary.Imports==1&&p.ImageLibrary.Urls.Count==256&&p.importing&&p.icons.ContainsKey("old"),"single URL batch retains previous mappings until every imported CRC is confirmed");Check(p.ImageLibrary.Urls.Values.All(x=>new Uri(x).IsFile&&File.Exists(new Uri(x).LocalPath))&&largest==33,"external batch holds only valid local file URIs, not all PNG buffers");p.ImageLibrary.Complete();p.timer.Frames(20);Check(!p.importing&&p.icons["signal"].Count==256&&p.refreshes==1&&p.ImageLibrary.Imports==1&&p.ImageLibrary.Lookups==512,"bounded registration publishes all mappings once and refreshes once");
 p=New(2);p.settings.Bindings[1].Icon="icon0";int previous=reads;p.ImageLibrary.Inline=true;p.ImportIcons();p.timer.Frames(10);Check(reads-previous==1&&p.ImageLibrary.Imports==1&&p.ImageLibrary.Lookups==2&&p.icons["signal"].Count==2,"duplicate image bindings share one read/lookup and inline callbacks cannot recurse into a second batch");
 p=New(1);p.ImportIcons();p.timer.Frames(2);var late=p.ImageLibrary.Callback;p.generation++;p.importing=false;p.importWork=null;late();p.timer.Frames(3);Check(p.icons.ContainsKey("old")&&p.refreshes==0,"stale dependency callback cannot replace registered mappings");
 p=New(1);p.ImageLibrary.Missing=true;p.ImportIcons();p.timer.Frames(2);p.ImageLibrary.Complete();p.timer.Frames(2);Check(!p.importing&&p.icons.ContainsKey("old")&&p.refreshes==0,"incomplete native registration leaves previous mappings intact");
 p=New(1);using(var file=new FileStream(Path.Combine(path,"icon0.png"),FileMode.Create)){file.SetLength(2097153);}previous=reads;p.ImportIcons();p.timer.Frames(2);Check(!p.importing&&p.ImageLibrary.Imports==0&&reads==previous&&p.icons.ContainsKey("old"),"oversized file is rejected before allocating a buffer or importing anything");File.WriteAllBytes(Path.Combine(path,"icon0.png"),png);
 p=New(1);p.ImportIcons();p.timer.Frames(2);late=p.ImageLibrary.Callback;p.timer.Frames(3000);Check(!p.importing&&p.importWork==null&&p.icons.ContainsKey("old"),"missing external callback times out without publishing partial mappings");late();Check(p.refreshes==0,"timed-out callback remains inert");
 p=New(1);p.ImportIcons();p.budgetFrame=UnityEngine.Time.frameCount+1;p.frameSpentMs=2;previous=reads;p.timer.Frame();Check(reads==previous,"refresh work that spent the shared plugin frame defers PNG preparation");p.timer.Frame();Check(reads==previous+1,"shared frame budget renews on next frame");
 p=New(1);p.ImportIcons();p.stopped=true;p.initialized=false;p.generation++;p.importWork=null;p.importing=false;previous=reads;p.timer.Frames(3);Check(reads==previous&&p.ImageLibrary.Imports==0,"unload prevents queued file work and native import");
 Console.WriteLine("PASS: "+checks+" production icon real-file/frame/import/dependency/timeout checks");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/ServerItemIcons.cs').read_text()
    pieces=[members.member(source,'private sealed class '+n)for n in ('Binding','Settings','IconImport')]
    pieces+=['private IconImport importWork;private double maximumImportMs;']
    pieces +=[helper.method(source,n)for n in ('BigEndian','Hash','ValidatePng','ActiveImport','ImportIcons','FailImport','ReadIcon','FrameBudgetAvailable','ScheduleImport','ContinueImport')]
    program=CODE.replace(' MEMBERS','\n'.join(pieces)).replace('byte[] bytes = new byte[(int)stream.Length];','reads++;largest=Math.Max(largest,(int)stream.Length);byte[] bytes = new byte[(int)stream.Length];')
    with tempfile.TemporaryDirectory(prefix='icon-import-tests-') as directory:
        work=Path(directory);(work/'Program.cs').write_text(program);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'));(work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data with space')],check=True)
if __name__=='__main__':main()
