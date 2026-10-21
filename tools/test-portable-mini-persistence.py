#!/usr/bin/env python3
"""Run production aircraft state journal methods against temporary real files; never load a server."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape
ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('members', ROOT/'tools/test-zao-pills-rewards.py')
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
CODE = r'''
using System;using System.IO;using System.Text;using System.Globalization;using System.Collections.Generic;using System.Linq;using Newtonsoft.Json;
static class Interface{public static class Oxide{public static string DataDirectory;}}
class Test{
 const string Name="PortableMini";SaveData data;string dataPath;RecordJournal stateJournal;bool storageFailed,serverReady=true;static int checks,snapshots;
 void RegisterMessages(){}void PrintError(string message){}static bool ValidStowSeconds(float seconds)=>!float.IsNaN(seconds)&&seconds>=1&&seconds<=3600;
 MEMBERS
 static void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
 static Test Boot(){var p=new Test();p.Init();return p;}
 static void Main(string[] args){Interface.Oxide.DataDirectory=args[0];Directory.CreateDirectory(args[0]);var legacy=new SaveData{WipeId="world-a"};for(ulong id=1;id<=100000;id++){legacy.StowPreferences[id]=30;if(id<=10000)legacy.Players[id]=new MiniState{GiftClaimed=true,LastEntityId=id,Containers=new(){new ContainerState{Key="fuel",Items=new(){new ItemState{Id=1,Amount=500,Position=0}}}}};}
 string file=Path.Combine(args[0],Name+".json"),journal=Path.ChangeExtension(file,".journal");File.WriteAllText(file,JsonConvert.SerializeObject(legacy));var p=Boot();Check(!p.storageFailed&&p.data.Epoch.Length==32&&p.data.Players.Count==10000&&p.data.StowPreferences.Count==100000,"legacy state and preferences migrate without losing gift or contents");byte[] snapshot=File.ReadAllBytes(file);int before=snapshots;p.data.Players[123].InWorld=true;p.data.Players[123].LastEntityId=999999;p.data.StowPreferences[123]=90;Check(p.SaveDataNow(123)&&p.stateJournal.Bytes<2048&&snapshots==before&&File.ReadAllBytes(file).SequenceEqual(snapshot),"current owner and preference append below 2 KiB beside large state without rewriting snapshot");var hot=Boot();Check(hot.data.Players[123].LastEntityId==999999&&hot.data.Players[123].InWorld&&hot.data.Players[123].GiftClaimed&&hot.data.Players[123].Containers[0].Items[0].Amount==500&&hot.data.StowPreferences[123]==90,"cold replay preserves contents, identity, entitlement and setting together");
 before=snapshots;hot.SaveDataNow();hot.SaveDataNow();Check(snapshots==before,"idle checkpoints do not rewrite history");hot.data.StowPreferences.Remove(123);hot.data.Players[123].InWorld=false;Check(hot.SaveDataNow(123),"stow records complete state before removing world entity");var stowed=Boot();Check(!stowed.data.Players[123].InWorld&&stowed.data.Players[123].LastEntityId==999999&&!stowed.data.StowPreferences.ContainsKey(123),"stowed last identity retained and removed preference does not resurrect");
 string epoch=stowed.data.Epoch;stowed.data=new SaveData{WipeId="world-b",Epoch=epoch,StowPreferences=stowed.data.StowPreferences};Check(stowed.SaveDataNow(0,true),"map reset checkpoints cleared aircraft and retained preferences atomically");var wiped=Boot();Check(wiped.data.WipeId=="world-b"&&wiped.data.Players.Count==0&&wiped.data.StowPreferences.Count==99999,"new world cannot replay former gifts or items while preferences survive");
 wiped.data.Players[123]=new MiniState{InWorld=true,GiftClaimed=true,LastEntityId=42};wiped.SaveDataNow(123);snapshot=File.ReadAllBytes(file);using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){wiped.data.Players[123].InWorld=false;Check(!wiped.SaveDataNow(123)&&wiped.storageFailed&&!wiped.serverReady,"real append failure disables summons and automatic removal");Check(!wiped.SaveDataNow(0,true),"failure latch forbids overwriting known durable snapshot");}Check(File.ReadAllBytes(file).SequenceEqual(snapshot),"uncertain memory never overwrites checkpoint");var recovered=Boot();Check(recovered.data.Players[123].InWorld&&recovered.data.Players[123].LastEntityId==42,"failed stow recovers last durable in-world identity");
 recovered.data.StowPreferences[123]=60;recovered.SaveDataNow(123);var bytes=File.ReadAllBytes(journal);bytes[12]^=1;File.WriteAllBytes(journal,bytes);snapshot=File.ReadAllBytes(file);var corrupt=Boot();Check(corrupt.storageFailed&&corrupt.data==null&&!corrupt.SaveDataNow(0,true)&&File.ReadAllBytes(file).SequenceEqual(snapshot)&&File.ReadAllBytes(journal).SequenceEqual(bytes),"corrupt journal closes initialization and preserves both evidence files");
 File.Delete(file);var unbound=Boot();Check(unbound.storageFailed&&!File.Exists(file)&&File.ReadAllBytes(journal).SequenceEqual(bytes),"missing snapshot with a journal cannot manufacture fresh free aircraft data");
 Console.WriteLine("PASS: "+checks+" production aircraft real-file migration/delta/stow/wipe/failure checks");}
}
'''
def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    args=parser.parse_args()
    source=(ROOT/'src/plugins/PortableMini.cs').read_text()
    pieces=[helper.member(source,'private sealed class '+name)for name in ('ItemState','ContainerState','MiniState','SaveData')]
    for name in ('ValidateMiniData','ReplayMiniRecord','OpenMiniJournal','Init','WriteMiniSnapshot','SaveDataNow'):
        match=re.search(r'^        private [^\n]+\b'+name+r'\(',source,re.M)
        pieces.append(helper.member(source,source[match.start():source.index('(',match.start())+1].strip()))
    pieces.append((ROOT/'src/shared/RecordJournal.cs').read_text())
    program=CODE.replace(' MEMBERS','\n'.join(pieces)).replace('data.Sequence = sequence;','snapshots++;data.Sequence = sequence;')
    with tempfile.TemporaryDirectory(prefix='mini-journal-tests-') as directory:
        work=Path(directory)
        (work/'Program.cs').write_text(program)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll=escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'))
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)
if __name__=='__main__':main()
