#!/usr/bin/env python3
"""Run actual aircraft capture/save methods with real journals and native-read doubles."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('mini_store', ROOT/'tools/test-portable-mini-persistence.py')
base = importlib.util.module_from_spec(spec)
spec.loader.exec_module(base)
DOUBLES = r'''
class BaseEntity{public List<BaseEntity>children=new();public bool IsDestroyed;}
class Minicopter:BaseEntity{public ulong skinID=17;public float Hp=75;public EntityFuelSystem Fuel=new();public object GetFuelSystem()=>Fuel;public float Health()=>Hp;}
class EntityFuelSystem{public StorageContainer Tank=new();public StorageContainer GetFuelContainer()=>Tank;}
class StorageContainer:BaseEntity{public string ShortPrefabName="storage";public ItemContainer inventory=new();}
class ItemContainer{public List<Item>itemList=new();}
class ItemDefinition{public int itemid=42;}
class InstanceData{public int dataInt=9;public float dataFloat=.125f;}
class Item{public ItemDefinition info=new();public int amount=400,position=2,blueprintTarget=99,flags=3;public ulong skin=123;public float condition=5,maxCondition=10,fuel=.5f;public string name="2026-10-23",text="saved text";public InstanceData instanceData=new();public ItemContainer contents;}
'''
TESTS = r'''
 Dictionary<ulong,Minicopter>live=new();
 static string root;
 static Test Fresh(string name,int history=0,int fleet=0,string text="saved text"){
 Interface.Oxide.DataDirectory=Path.Combine(root,name);var p=Boot();
 for(ulong i=1;i<=(ulong)history;i++){p.data.StowPreferences[100000+i]=30;p.data.Players[100000+i]=new MiniState{GiftClaimed=true};}
 for(ulong i=1;i<=(ulong)fleet;i++){var mini=new Minicopter();mini.Fuel.Tank.inventory.itemList.Add(new Item{text=text,contents=new ItemContainer{itemList=new(){new Item{amount=1,name="attachment",contents=null}}}});p.live[i]=mini;p.data.Players[i]=new MiniState{GiftClaimed=true,InWorld=true,LastEntityId=i};p.data.StowPreferences[i]=30;}
 p.SaveDataNow(0,true);return p;
 }
 static void Grow(RecordJournal journal,string key,object record){var body=Newtonsoft.Json.Linq.JObject.FromObject(record);body["fixture_padding"]=new string('x',60000);while(journal.Bytes<4L*1024*1024)journal.Append(key,body);}
 static void Main(string[]args){root=args[0];try{
 var p=Fresh("history",100000,65);string snapshot=p.dataPath,journal=Path.ChangeExtension(snapshot,".journal");var original=File.ReadAllBytes(snapshot);int before=snapshots;long sequence=p.stateJournal.Sequence;
 p.OnServerSave();Check(!p.storageFailed&&p.stateJournal.Sequence==sequence+3&&snapshots==before&&File.ReadAllBytes(snapshot).SequenceEqual(original),"65 real native captures use three durable batches without rewriting 100000 stored owners");
 var cold=Boot();Check(cold.data.Players.Count==100065&&cold.data.Players[1].GiftClaimed&&cold.data.Players[1].InWorld&&cold.data.Players[1].LastEntityId==1&&cold.data.Players[1].Containers[0].Items[0].Name=="2026-10-23"&&cold.data.Players[1].Containers[0].Items[0].Contents[0].Amount==1,"cold actual journal replay preserves original entitlement, world identity and nested item fields");
 // Cold initialization sealed the shared files. Continue with that current journal host.
 cold.live=p.live;p=cold;original=File.ReadAllBytes(snapshot);before=snapshots;sequence=p.stateJournal.Sequence;long bytes=p.stateJournal.Bytes;var watch=System.Diagnostics.Stopwatch.StartNew();for(int n=0;n<2000;n++)p.OnServerSave();watch.Stop();Check(p.stateJournal.Sequence==sequence&&p.stateJournal.Bytes==bytes&&snapshots==before&&File.ReadAllBytes(snapshot).SequenceEqual(original),"2000 unchanged fleet saves perform no append or historical snapshot");
 Console.WriteLine($"MEASURE storedOwners=100065 liveCaptures=65 initialBatches=3 idleSaves=2000 idleMs={watch.Elapsed.TotalMilliseconds} snapshotBytes={original.Length}");
 p.live[1].Fuel.Tank.inventory.itemList[0].amount=399;p.OnServerSave();Check(p.stateJournal.Sequence==sequence+1&&snapshots==before,"one changed fuel stack appends only its original owner");cold=Boot();Check(cold.data.Players[1].Containers[0].Items[0].Amount==399&&cold.data.Players[2].Containers[0].Items[0].Amount==400,"cold replay changes only the correct owner's captured stack");cold.live=p.live;p=cold;
 var saved=p.data.Players[1].Containers[0].Items;foreach(var field in typeof(ItemState).GetFields()){
 var copy=JsonConvert.DeserializeObject<List<ItemState>>(JsonConvert.SerializeObject(saved));var row=copy[0];
 if(field.FieldType==typeof(int))field.SetValue(row,(int)field.GetValue(row)+1);else if(field.FieldType==typeof(float))field.SetValue(row,(float)field.GetValue(row)+.25f);else if(field.FieldType==typeof(ulong))field.SetValue(row,(ulong)field.GetValue(row)+1);else if(field.FieldType==typeof(string))field.SetValue(row,(string)field.GetValue(row)+"!");else if(field.Name=="Contents")field.SetValue(row,new List<ItemState>());else throw new Exception("new item field requires equality review: "+field.Name);
 Check(!SameMiniItems(saved,copy),"capture equality detects persistent item field "+field.Name);
 }
 p.live[1].Fuel.Tank.inventory.itemList[0].amount=398;var confirmed=File.ReadAllBytes(journal);using(var locked=new FileStream(journal,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){p.OnServerSave();Check(p.storageFailed&&!p.serverReady,"actual capture append lock closes summons before unknown persistence can be reused");}Check(File.ReadAllBytes(journal).SequenceEqual(confirmed),"failed capture batch retains confirmed journal bytes");cold=Boot();Check(cold.data.Players[1].Containers[0].Items[0].Amount==399,"failed capture cannot overwrite last durable item amount");
 p=Fresh("bytes",0,65,new string('x',40000));before=snapshots;p.OnServerSave();Check(!p.storageFailed&&p.stateJournal.Sequence>=6&&snapshots==before&&p.stateJournal.Bytes<4L*1024*1024,"large business strings split fleet journal batches below ordinary byte limit");using(var input=File.OpenRead(Path.ChangeExtension(p.dataPath,".journal")))using(var reader=new BinaryReader(input)){while(input.Position<input.Length){int size=reader.ReadInt32();reader.ReadInt32();Check(size<512*1024,"actual frame payload stays below 512KiB capture budget");input.Position+=size+32;}}Check(Boot().data.Players[65].Containers[0].Items[0].Text.Length==40000,"byte-split snapshots preserve complete business strings on real replay");
 p=Fresh("oversize",0,2,new string('x',600000));p.live[2].Hp=33;before=snapshots;p.OnServerSave();Check(!p.storageFailed&&snapshots==before+1&&p.stateJournal.Bytes==0,"one legal oversized aircraft retains original full-snapshot fallback");cold=Boot();Check(cold.data.Players[1].Containers[0].Items[0].Text.Length==600000&&cold.data.Players[2].Health==33,"oversize fallback captures the entire remaining fleet before checkpoint");
 p=Fresh("threshold",0,2);p.OnServerSave();Grow(p.stateJournal,"p:1",p.data.Players[1]);p.live[2].Hp=44;before=snapshots;p.OnServerSave();Check(p.stateJournal.Bytes==0&&snapshots==before+1&&Boot().data.Players[2].Health==44,"threshold snapshot includes live changes observed in the original server boundary");
 p=Fresh("snapshot-failure",0,1);p.OnServerSave();Grow(p.stateJournal,"p:1",p.data.Players[1]);snapshot=p.dataPath;journal=Path.ChangeExtension(snapshot,".journal");confirmed=File.ReadAllBytes(journal);original=File.ReadAllBytes(snapshot);Directory.CreateDirectory(snapshot+".tmp");p.OnServerSave();Check(p.storageFailed&&File.ReadAllBytes(snapshot).SequenceEqual(original)&&File.ReadAllBytes(journal).SequenceEqual(confirmed),"actual threshold snapshot failure never truncates confirmed active-aircraft capture");Directory.Delete(snapshot+".tmp");Check(Boot().data.Players[1].GiftClaimed,"real repair retains entitlement without recreating a gift");
 p=Fresh("forced",0,1);before=snapshots;p.SaveActiveMiniCaptures(true);Check(snapshots==before+1&&p.stateJournal.Bytes==0&&Boot().data.Players[1].InWorld,"original unload force boundary still captures and checkpoints current live contents");
 Console.WriteLine("PASS: "+checks+" production mini capture/equality/server-save/real-file/threshold/bounds checks; native reads are doubles");
 }finally{if(Directory.Exists(root))Directory.Delete(root,true);}}
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT/'src/plugins/PortableMini.cs').read_text()
    pieces = [base.helper.member(source, 'private sealed class '+name) for name in ('ItemState', 'ContainerState', 'MiniState', 'SaveData')]
    for name in ('ValidateMiniData', 'ReplayMiniRecord', 'OpenMiniJournal', 'Init', 'WriteMiniSnapshot', 'SaveDataNow', 'OnServerSave', 'SameMiniItems', 'SameMiniCapture', 'CommitMiniCaptures', 'SaveActiveMiniCaptures', 'Capture', 'CaptureItem', 'GetContainers', 'AddChildContainers', 'ContainerKey'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+'+name+r'\(', source, re.M)
        pieces.append(base.helper.member(source, source[match.start():source.index('(', match.start())+1].strip()))
    pieces.append((ROOT/'src/shared/RecordJournal.cs').read_text())
    prefix = base.CODE.split(' static void Main(string[] args)')[0]
    program = prefix.replace('class Test{', DOUBLES+'\nclass Test{').replace(' MEMBERS', '\n'.join(pieces))+TESTS
    program = program.replace('data.Sequence = sequence;', 'snapshots++;data.Sequence = sequence;')
    with tempfile.TemporaryDirectory(prefix='mini-save-boundary-') as folder:
        work = Path(folder)
        (work/'Program.cs').write_text(program)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = escape(str(ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'))
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work/'Test.csproj'), '--verbosity', 'quiet', '--', str(work/'data')], check=True)


if __name__ == '__main__':
    main()
