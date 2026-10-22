#!/usr/bin/env python3
"""Verify the installed normal-shutdown bank protocol and native protobuf fidelity.

Cecil reads installed DLL IL, and the real native ProtoBuf serializer roundtrips
plain data. It does not execute Unity, Item.Load, a world save or server shutdown.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
CODE = r'''
using System;using System.Linq;using System.Collections.Generic;using Mono.Cecil;using Mono.Cecil.Cil;
class Review {
 static int checks;static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
 static MethodDefinition Method(ModuleDefinition m,string t,string n)=>m.GetTypes().Single(x=>x.FullName==t).Methods.Single(x=>x.Name==n);
 static bool Calls(Instruction i,string type,string name)=>i.Operand is MethodReference r&&r.DeclaringType.FullName==type&&r.Name==name;
 static int At(MethodDefinition m,string type,string name)=>m.Body.Instructions.ToList().FindIndex(i=>Calls(i,type,name));
 static void Main(string[] args){using var game=ModuleDefinition.ReadModule(args[0]);using var carbon=ModuleDefinition.ReadModule(args[1]);
 var shutdown=Method(game,"ServerMgr","Shutdown");var body=shutdown.Body.Instructions.ToList();Check(At(shutdown,"BasePlayer","Kick")>=0&&body.FindIndex(i=>Equals(i.Operand,"server.save"))>At(shutdown,"BasePlayer","Kick"),"native Shutdown kicks players before its original server.save");
 var hook=Method(carbon,"Carbon.Core.CorePlugin","IOnServerShutdown");int unload=At(hook,"Carbon.Core.ModLoader","UninitializePlugin");Check(unload>0&&hook.Body.Instructions.Take(unload).Count(i=>Calls(i,"Carbon.HookCaller","CallStaticHook"))==2,"installed Carbon dispatches both shutdown/save hooks before unloading plugins");
 var save=Method(game,"ConVar.Server","save");Check(save.Body.Instructions.Any(i=>Calls(i,"SaveRestore","Save"))&&save.Body.Instructions[At(save,"SaveRestore","Save")-1].OpCode==OpCodes.Ldc_I4_1,"original server.save calls synchronous SaveRestore.Save(true)");
 var direct=game.GetTypes().Single(t=>t.FullName=="SaveRestore").Methods.Single(m=>m.Name=="Save"&&m.ReturnType.MetadataType==MetadataType.Boolean);Check(At(direct,"System.Collections.IEnumerator","MoveNext")>=0,"synchronous Save drives the coroutine to completion instead of queueing later work");
 var automated=Method(game,"SaveRestore/<DoAutomatedSave>d__30","MoveNext");Check(At(automated,"ConVar.Server","get_rootFolder")>=0&&At(automated,"World","get_SaveFileName")>=0&&At(automated,"SaveRestore","Save")>=0,"native automated bank path is rootFolder/World.SaveFileName");
 var iterator=Method(game,"SaveRestore/<Save>d__24","MoveNext");var il=iterator.Body.Instructions.ToList();int header=At(iterator,"SaveRestore","WriteHeader"),entities=At(iterator,"SaveRestore","WriteEntities"),copyStream=At(iterator,"System.IO.Stream","CopyTo"),copyFile=At(iterator,"System.IO.File","Copy");
 Check(header>=0&&header<entities&&entities<copyStream&&copyStream<copyFile&&il.Count(i=>Calls(i,"SaveRestore","WriteEntities"))==1&&il.Count(i=>Calls(i,"SaveRestore","WriteHeader"))==1,"one complete native bank consists of header followed by one entity pass before disk copy");
 Check(il[copyStream-2].OpCode==OpCodes.Ldsfld&&il[copyStream-2].Operand is FieldReference f&&f.Name=="SaveBuffer"&&il.Take(copyStream).Skip(entities).Any(i=>Equals(i.Operand,".new")),"disk copy directly streams the same SaveBuffer into .new without a second serialized bank");
 Check(!il.Skip(entities+1).Take(copyStream-entities-1).Any(i=>i.Operand is MethodReference r&&(r.Name.Contains("Compress")||r.DeclaringType.FullName=="System.IO.BinaryWriter"&&r.Name=="Write"))&&il[copyFile-1].OpCode==OpCodes.Ldc_I4_1,"no compression or trailing native writer changes the observed buffer before overwrite-copy to final sav");
 Check(iterator.Body.ExceptionHandlers.Count>0&&il.Any(i=>Equals(i.Operand,"Couldn't write save file! We got an exception: ")),"native disk failure is caught internally, so the boolean alone cannot authorize a seal");
 var entitiesMethod=Method(game,"SaveRestore","WriteEntities");Check(At(entitiesMethod,"System.IO.BinaryWriter","Write")>=0&&At(entitiesMethod,"System.IO.MemoryStream","GetBuffer")>=0&&At(entitiesMethod,"BaseNetworkable","GetSaveCache")>=0,"native entity bank writes length-framed exact cached bytes to the supplied writer");
 var lastUsers=game.GetTypes().SelectMany(t=>t.Methods).Where(m=>m.HasBody&&m.Body.Instructions.Any(i=>Calls(i,"Network.Server","GetLastUIDGiven"))).ToArray();Check(lastUsers.Length==1&&lastUsers[0].DeclaringType.FullName=="Facepunch.Rust.Analytics/Azure","native world bank does not serialize the allocator high-water mark; only analytics queries it");
 var nativeItem=game.GetTypes().Single(t=>t.FullName=="Item");var itemSave=nativeItem.Methods.Single(m=>m.Name=="Save");var fields=itemSave.Body.Instructions.Where(i=>i.OpCode==OpCodes.Stfld&&i.Operand is FieldReference r&&r.DeclaringType.FullName=="ProtoBuf.Item").Select(i=>((FieldReference)i.Operand).Name).ToHashSet();Check(new[]{"UID","itemid","slot","amount","flags","instanceData","worldEntity","heldEntity","skinid","name","text","ownership","conditionData","contents"}.All(fields.Contains),"native Item.Save contains the original UID and complete condition/ownership/instance/nested payload");
 var itemLoad=nativeItem.Methods.Single(m=>m.Name=="Load");Check(itemLoad.Body.Instructions.Any(i=>i.OpCode==OpCodes.Stfld&&i.Operand is FieldReference r&&r.Name=="uid")&&At(itemLoad,"Network.Server","RegisterUID")>=0&&At(itemLoad,"Item","OnItemCreated")>=0,"native Item.Load restores and registers its saved UID then executes native item callbacks");
 var loader=Method(game,"ItemManager","Load");Check(At(loader,"Item","Load")>=0&&!loader.Body.Instructions.Any(i=>i.Operand is MethodReference r&&r.Name=="CreateByName"),"original-UID deserialization does not use shortname item manufacturing");
 var worldItems=Method(game,"ItemManager/<GetAllItemsInternal>d__36","MoveNext");Check(At(worldItems,"IInventoryProvider","GetAllInventories")>=0&&worldItems.Body.Instructions.Any(i=>i.Operand is TypeReference r&&r.FullName=="DroppedItem"),"actual UID discovery starts at native inventories and dropped roots, not detached Item.All");
 var precise=new DateTime(2026,10,15,18,40,26,DateTimeKind.Utc).AddTicks(3076180);var reloaded=Facepunch.Math.Epoch.ToDateTime(Facepunch.Math.Epoch.FromDateTime(precise));Check(reloaded.ToUniversalTime().Ticks==precise.Ticks-3076180,"real installed native epoch conversion drops fractional save-creation seconds");
 using(var original=new ProtoBuf.Item{UID=new ItemId{Value=9007199254740993UL},itemid=17,amount=1,skinid=9100000000000000036UL,name="2026-10-22T12:34:56Z",text="原药账目9007199254740993.99",contents=new ProtoBuf.ItemContainer{UID=new ItemContainerId{Value=100},slots=2,contents=new List<ProtoBuf.Item>{new ProtoBuf.Item{UID=new ItemId{Value=9007199254740994UL},amount=3,itemid=18,name="2026-10-23"}}}}){var bytes=original.ToProtoBytes();using(var restored=ProtoBuf.Item.Deserialize(bytes)){Check(restored.UID.Value==original.UID.Value&&restored.skinid==original.skinid&&restored.name==original.name&&restored.text==original.text,"real native protobuf bytes roundtrip large UID/skin/date-shaped and business strings");Check(restored.contents.UID.Value==100&&restored.contents.contents.Single().UID.Value==9007199254740994UL&&restored.contents.contents.Single().name=="2026-10-23","complete native protobuf preserves nested container and child UIDs (automatic tea loading still rejects contents)");}}
 Console.WriteLine($"PASS: {checks} installed native shutdown/bank/UID and real protobuf checks; no live save or Item.Load executed");}}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    references = {}
    for directory in (ROOT / 'RustDedicated_Data/Managed', ROOT / 'carbon/managed'):
        for path in sorted(directory.rglob('*.dll')):
            if path.stem in ('mscorlib', 'netstandard', 'SQLite.Interop') or path.stem.startswith('System'):
                continue
            references.setdefault(path.stem, path)
    with tempfile.TemporaryDirectory(prefix='zao-shutdown-native-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(CODE)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
        props = ET.SubElement(project, 'PropertyGroup')
        for key, value in {'TargetFramework': 'net8.0', 'OutputType': 'Exe', 'ImplicitUsings': 'enable', 'NoWarn': '1701;1702;3277'}.items():
            ET.SubElement(props, key).text = value
        items = ET.SubElement(project, 'ItemGroup')
        for name, path in references.items():
            ref = ET.SubElement(items, 'Reference', Include=name)
            ET.SubElement(ref, 'HintPath').text = str(path)
        target = work / 'Test.csproj'
        ET.ElementTree(project).write(target, encoding='unicode')
        subprocess.run([args.dotnet, 'run', '--project', str(target), '--verbosity', 'quiet', '--', str(ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll'), str(ROOT / 'carbon/managed/Carbon.Common.dll')], check=True)


if __name__ == '__main__':
    main()
