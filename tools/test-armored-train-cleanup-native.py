#!/usr/bin/env python3
"""Inspect installed train/parent destruction IL without invoking Unity methods."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('parent_contracts', ROOT / 'tools/test-dome-cleanup-native.py')
parent = importlib.util.module_from_spec(spec)
spec.loader.exec_module(parent)
EXTRA = r'''
 var car=Method(game,"TrainCar","DoServerDestroy");
 Check(car.Body.Instructions.Count(i=>Calls(i,"TrainCouplingController","Uncouple"))==2&&At(car,"TrainCar","RemoveFromCompleteTrain")>At(car,"TrainCouplingController","Uncouple")&&At(car,"BaseMountable","DoServerDestroy")>At(car,"TrainCar","RemoveFromCompleteTrain"),"train destruction uncouples both ends and removes itself before native mount/child cleanup");
 foreach(var pair in new[]{new[]{"TrainCar","DoServerDestroy"},new[]{"TrainCar","RemoveFromCompleteTrain"},new[]{"CompleteTrain","RemoveTrainCar"},new[]{"TrainCouplingController","Uncouple"},new[]{"TrainCoupling","Uncouple"}})
 Check(At(Method(game,pair[0],pair[1]),"BaseNetworkable","Kill")<0,"coupling cleanup does not directly Kill other cars: "+pair[0]+"."+pair[1]);
 Check(car.Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="itemStorageInstance")&&At(car,"StorageContainer","DropItems")>=0,"native train item storage may hold player goods and participates in original drop behavior");
 var mount=Method(game,"BaseMountable","DoServerDestroy");Check(At(mount,"BaseMountable","DismountAllPlayers")>=0&&At(mount,"BaseEntity","DoServerDestroy")>At(mount,"BaseMountable","DismountAllPlayers"),"native carrier detaches seated players before inherited child recursion");
 var unloadable=Method(game,"TrainCarUnloadable","DoServerDestroy");Check(unloadable.Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="lootContainers")&&At(unloadable,"StorageContainer","DropItems")>=0,"unloadable wagons have additional resource-list work and remain rejected by production Spawn");
 Console.WriteLine("PASS: "+checks+" installed parent/train cleanup contracts; no native method executed");
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/ArmoredTrainEvent.cs').read_text()
    assert 'if (e is TrainCarUnloadable)' in source and 'Unloadable cargo wagons are not supported' in source
    cleanup = source.split('// BEGIN TRAIN CLEANUP WORK')[1].split('// END TRAIN CLEANUP WORK')[0]
    assert '.GetItemContainer(' not in cleanup
    code = parent.CODE.replace('Console.WriteLine("NATIVE_MVID "+game.Mvid);', 'Console.WriteLine("NATIVE_MVID "+game.Mvid);' + EXTRA)
    with tempfile.TemporaryDirectory(prefix='train-cleanup-native-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(code)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Mono.Cecil.dll'
        (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="Mono.Cecil"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet', '--', str(ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll')], check=True)


if __name__ == '__main__':
    main()
