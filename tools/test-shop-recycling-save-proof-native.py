#!/usr/bin/env python3
"""Check installed native contracts used by ShopRecycling save-proof retirement.

Cecil inspects the actual installed DLL. No Unity method, live world save, item
creation, inventory mutation or RCON command runs. The separate production
behavior suite must prove generation guards, real files and retirement order.
This is this server's independent verification, with no third-party source copy.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
CODE = r'''
using System;using System.Linq;using Mono.Cecil;using Mono.Cecil.Cil;
class Review {
 static int checks;
 static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
 static MethodDefinition Method(ModuleDefinition m,string type,string name)=>m.GetTypes().Single(t=>t.FullName==type).Methods.Single(x=>x.Name==name);
 static bool Call(Instruction i,string type,string name)=>i.Operand is MethodReference r&&r.DeclaringType.FullName==type&&r.Name==name;
 static bool Field(Instruction i,string type,string name)=>i.Operand is FieldReference r&&r.DeclaringType.FullName==type&&r.Name==name;
 static int At(MethodDefinition m,string type,string name)=>m.Body.Instructions.ToList().FindIndex(i=>Call(i,type,name));
 static bool Has(MethodDefinition m,string type,string name)=>At(m,type,name)>=0;
 static void Main(string[] args){using var game=ModuleDefinition.ReadModule(args[0]);
 var active=Method(game,"BasePlayer","GetActiveItem");
 Check(Has(active,"BaseNetworkable","get_isServer")&&Has(active,"ItemContainer","FindItemByUID")&&active.Body.Instructions.Any(i=>Field(i,"BasePlayer","svActiveItemID"))&&active.Body.Instructions.Where(i=>i.Operand is FieldReference f&&f.FieldType.FullName=="ItemContainer").All(i=>Field(i,"PlayerInventory","containerBelt")),"native active-item lookup uses only the current server belt UID, not arbitrary owner containers");
 var activeRpc=Method(game,"BaseEntity/RPC_Server/IsActiveItem","Test");var ar=activeRpc.Body.Instructions.ToList();
 Check(At(activeRpc,"BasePlayer","GetActiveItem")>=0&&At(activeRpc,"Item","GetHeldEntity")>At(activeRpc,"BasePlayer","GetActiveItem")&&ar.Skip(At(activeRpc,"Item","GetHeldEntity")).Any(i=>Call(i,"UnityEngine.Object","op_Inequality"))&&ar.Any(i=>Field(i,"BaseNetworkable","parentEntity")),"native held-target RPC requires player parent, active item and exact GetHeldEntity target (player-self target is a separate allowed branch)");
 foreach(string methodName in new[]{"FindItemByUID","Take"}){
 var method=Method(game,"PlayerInventory",methodName);var fields=method.Body.Instructions.Where(i=>i.Operand is FieldReference f&&f.DeclaringType.FullName=="PlayerInventory").Select(i=>((FieldReference)i.Operand).Name).Distinct().OrderBy(x=>x).ToArray();
 var expected=methodName=="FindItemByUID"?new[]{"containerBelt","containerMain","containerWear","loot"}:new[]{"containerBelt","containerMain","containerWear"};
 Check(fields.SequenceEqual(expected)&&(methodName!="FindItemByUID"||Has(method,"PlayerLoot","FindItem")),"native PlayerInventory."+methodName+" searches only its published three containers"+(methodName=="FindItemByUID"?" and current loot, not all playerOwner containers":""));}
 var inventories=Method(game,"BasePlayer","GetAllInventories");
 Check(inventories.Body.Instructions.Where(i=>i.Operand is FieldReference).Select(i=>((FieldReference)i.Operand).FullName).Distinct().OrderBy(x=>x).SequenceEqual(new[]{"ItemContainer PlayerInventory::containerBelt","ItemContainer PlayerInventory::containerMain","ItemContainer PlayerInventory::containerWear"}),"native inventory-provider enumeration exposes only main, belt and wear, not private owner-preserving escrow");
 var mark=Method(game,"Item","MarkDirty");
 Check(Has(mark,"ItemContainer","MarkDirty")&&mark.Body.Instructions.Any(i=>Field(i,"Item","parent")),"native Item.MarkDirty propagates to its current parent container");
 var container=Method(game,"ItemContainer","MarkDirty");
 Check(Has(container,"Item","MarkDirty")&&container.Body.Instructions.Any(i=>Field(i,"ItemContainer","parent")),"native nested-container dirty state propagates through its parent Item");
 Check(container.Body.Instructions.Any(i=>Field(i,"ItemContainer","onDirty"))&&Has(container,"System.Action","Invoke"),"native container dirty notification invokes its owner callback");
 var init=Method(game,"PlayerInventory","ServerInit");var ii=init.Body.Instructions.ToList();
 Check(ii.Count(i=>i.OpCode==OpCodes.Ldftn&&Call(i,"PlayerInventory","OnContentsDirty"))==3&&ii.Count(i=>Call(i,"ItemContainer","add_onDirty"))==3,"all three native player inventory containers subscribe to OnContentsDirty");
 var contents=Method(game,"PlayerInventory","OnContentsDirty");
 Check(Has(contents,"BaseNetworkable","InvalidateNetworkCache"),"native inventory content changes invalidate the player entity cache");
 var invalidate=Method(game,"BaseNetworkable","InvalidateNetworkCache");var inv=invalidate.Body.Instructions.ToList();
 var invalidateSave=Method(game,"BaseNetworkable","InvalidateSaveCache");
 Check(Has(invalidate,"BaseNetworkable","InvalidateSaveCache"),"network invalidation delegates save-cache retirement to the new native helper");
 foreach(string cache in new[]{"_SaveCache","_NetworkCache"}){
 var owner=cache=="_SaveCache"?invalidateSave:invalidate;var body=owner.Body.Instructions;
 Check(body.Any(i=>i.OpCode==OpCodes.Stfld&&Field(i,"BaseNetworkable",cache)&&i.Previous.OpCode==OpCodes.Ldnull)&&Has(owner,"System.IO.Stream","SetLength")&&Has(owner,"System.IO.Stream","set_Position"),"native invalidation resets length/position and clears "+cache+" before reuse rather than only setting Item.dirty");}
 var remove=Method(game,"ItemContainer","Remove");
 Check(At(remove,"System.Collections.Generic.List`1<Item>","Remove")>=0&&At(remove,"ItemContainer","MarkDirty")>At(remove,"System.Collections.Generic.List`1<Item>","Remove"),"successful source-container removal invalidates its saved inventory after list mutation");
 var insert=Method(game,"ItemContainer","Insert");
 Check(At(insert,"System.Collections.Generic.List`1<Item>","Add")>=0&&At(insert,"ItemContainer","MarkDirty")>At(insert,"System.Collections.Generic.List`1<Item>","Add"),"successful destination-container insertion invalidates its saved inventory after list mutation");
 var parent=Method(game,"Item","SetParent");
 Check(At(parent,"ItemContainer","Remove")>=0&&At(parent,"ItemContainer","Insert")>At(parent,"ItemContainer","Remove")&&At(parent,"Item","MarkDirty")>At(parent,"ItemContainer","Insert"),"SetParent completes old remove and new insert before final item dirty notification");
 Check(At(remove,"System.Action`2<Item,BasePlayer>","Invoke")<At(remove,"ItemContainer","MarkDirty")&&At(insert,"System.Action`3<Item,System.Boolean,BasePlayer>","Invoke")>At(insert,"ItemContainer","MarkDirty"),"native callbacks can run during transfer, so terminal proof must wait for native return and postconditions");
 var cacheMethod=Method(game,"BaseNetworkable","GetSaveCache");
 Check(cacheMethod.Body.Instructions.Any(i=>i.OpCode==OpCodes.Stfld&&Field(i,"BaseNetworkable/SaveInfo","forDisk"))&&Has(cacheMethod,"BaseNetworkable","ToStream"),"uncached entity save uses the forDisk native serialization path");
 var playerSave=Method(game,"PlayerInventory","Save");var pi=playerSave.Body.Instructions.ToList();
 Check(new[]{"containerMain","containerBelt","containerWear"}.All(n=>pi.Any(i=>Field(i,"PlayerInventory",n)))&&pi.Count(i=>Call(i,"ItemContainer","Save"))==3,"forDisk player inventory serialization includes main, belt and wear containers");
 var itemContainerSave=Method(game,"ItemContainer","Save");
 Check(Has(itemContainerSave,"Item","Save")&&itemContainerSave.Body.Instructions.Any(i=>Field(i,"ItemContainer","itemList")),"native container snapshot serializes the current item list through Item.Save");
 var entities=Method(game,"SaveRestore","WriteEntities");var ei=entities.Body.Instructions.ToList();
 Check(ei.Count(i=>Field(i,"BaseEntity","saveList"))==1&&Has(entities,"BaseNetworkable","GetSaveCache"),"native entity pass enumerates saveList and gets each cached entity payload");
 var uncached=Method(game,"BaseNetworkable","WriteUncachedSave");
 Check(Has(entities,"BaseNetworkable","CanUseSaveCache")&&Has(entities,"BaseNetworkable","WriteUncachedSave")&&ei.Any(i=>Field(i,"SaveRestore","UncachedSaveBuffer")),"new native branch selects cached payload or the explicit shared uncached buffer");
 Check(Has(uncached,"System.IO.Stream","SetLength")&&uncached.Body.Instructions.Any(i=>Field(i,"BaseNetworkable/SaveInfo","forDisk"))&&Has(uncached,"BaseNetworkable","ToStream"),"uncached branch resets its buffer and serializes current forDisk state before record write");
 var headerMethod=Method(game,"SaveRestore","WriteHeader");
 Check(Has(headerMethod,"EventSchedule","SaveHoursRemaining")&&headerMethod.Body.Instructions.Any(i=>Field(i,"SaveRestore/SaveExtraData","EventHoursRemaining"))&&headerMethod.Body.Instructions.Any(i=>i.OpCode==OpCodes.Ldc_I4&&Equals(i.Operand,290)),"new header captures native event times and writes protocol 290 before the entity count");
 Check(entities.Body.ExceptionHandlers.Any(h=>h.HandlerType==ExceptionHandlerType.Catch)&&Has(entities,"UnityEngine.Debug","LogException"),"native entity pass catches cache-serialization exceptions: no outer exception alone is not completeness proof");
 Check(ei.Any(i=>Equals(i.Operand,"Skipping saving entity {0} - because {1}"))&&ei.Any(i=>Equals(i.Operand,"savecache is 0"))&&ei.Any(i=>Equals(i.Operand,"savecache is null")),"native pass explicitly skips empty or null caches; retirement must compare written count with frozen saveList.Count");
 Check(Has(entities,"BaseNetworkable","get_IsDestroyed")&&ei.Any(i=>Equals(i.Operand,"Entity is NULL but is still in saveList - not destroyed properly? ")),"null and destroyed saveList entries are also omitted and must reject a full-pass proof");
 int write=At(entities,"System.IO.MemoryStream","GetBuffer");
 Check(write>=0&&ei.Count(i=>Call(i,"System.IO.BinaryWriter","Write"))==2&&ei.Any(i=>i.OpCode==OpCodes.Conv_U4),"native entity records write uint length then exact MemoryStream bytes");
 Check(ei.Skip(write).Any(i=>i.OpCode==OpCodes.Add)&&ei[^2].OpCode==OpCodes.Ldloc_0&&entities.ReturnType.MetadataType==MetadataType.Int32,"native WriteEntities returns the count incremented after successful record writes");
 var iteratorType=game.GetTypes().Single(t=>t.FullName=="SaveRestore/<Save>d__26");
 Check(iteratorType.Interfaces.Any(i=>i.InterfaceType.FullName=="System.Collections.IEnumerator")&&iteratorType.Fields.Any(f=>f.Name=="strFilename"&&f.FieldType.FullName=="System.String"),"actual native save iterator exposes the original strFilename for exact-bank association");
 var factory=game.GetTypes().Single(t=>t.FullName=="SaveRestore").Methods.Single(m=>m.Name=="Save"&&m.Parameters.Count==2&&m.Parameters[0].ParameterType.FullName=="System.String");
 Check(factory.Body.Instructions.Any(i=>i.OpCode==OpCodes.Newobj&&i.Operand is MethodReference r&&r.DeclaringType.FullName==iteratorType.FullName)&&factory.Body.Instructions.Any(i=>i.OpCode==OpCodes.Stfld&&Field(i,iteratorType.FullName,"strFilename")),"Save(string,bool) creates this iterator and stores its exact target filename");
 Check(game.Mvid.ToString()=="1e62a074-0b72-46e8-bf05-a71e227d554d","installed native assembly matches the exact reviewed November save-protocol MVID");
 Console.WriteLine("NATIVE_MVID "+game.Mvid);
 var iterator=Method(game,"SaveRestore/<Save>d__26","MoveNext");var il=iterator.Body.Instructions.ToList();
 int header=At(iterator,"SaveRestore","WriteHeader"),pass=At(iterator,"SaveRestore","WriteEntities"),stream=At(iterator,"System.IO.Stream","CopyTo"),copy=At(iterator,"System.IO.File","Copy");
 Check(header>=0&&header<pass&&pass<stream&&stream<copy&&il.Count(i=>Call(i,"SaveRestore","WriteEntities"))==1,"one native bank writes its header and one entity pass before disk copies");
 Check(il[stream-2].OpCode==OpCodes.Ldsfld&&il[stream-2].Operand is FieldReference f&&f.Name=="SaveBuffer"&&il.Skip(pass).Take(stream-pass).Any(i=>Equals(i.Operand,".new")),"the exact observed SaveBuffer is copied into the native .new file");
 Check(!il.Skip(pass+1).Take(stream-pass-1).Any(i=>i.Operand is MethodReference r&&(r.Name.Contains("Compress")||r.DeclaringType.FullName=="System.IO.BinaryWriter"&&r.Name=="Write"))&&il[copy-1].OpCode==OpCodes.Ldc_I4_1,"no compression or trailing bank writer changes observed bytes before overwrite-copy to final sav");
 Check(iterator.Body.ExceptionHandlers.Count>0&&il.Any(i=>Equals(i.Operand,"Couldn't write save file! We got an exception: ")),"native disk errors are swallowed internally: successful save return cannot retire evidence without actual final-file hash and flush");
 var automated=Method(game,game.GetTypes().Single(t=>t.FullName.StartsWith("SaveRestore/<DoAutomatedSave>")).FullName,"MoveNext");
 Check(Has(automated,"ConVar.Server","get_rootFolder")&&Has(automated,"World","get_SaveFileName")&&Has(automated,"SaveRestore","Save"),"normal automated saves use current rootFolder/World.SaveFileName without a plugin-triggered full save");
 Console.WriteLine($"PASS: {checks} installed native inventory-cache/full-bank contracts; IL evidence only, no live save or Unity execution");}}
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
    with tempfile.TemporaryDirectory(prefix='shop-save-proof-native-') as directory:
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
        subprocess.run([args.dotnet, 'run', '--project', str(target), '--verbosity', 'quiet', '--', str(ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll')], check=True)


if __name__ == '__main__':
    main()
