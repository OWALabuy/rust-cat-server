#!/usr/bin/env python3
"""Compile actual FurnaceProgression against installed DLLs and test extracted production methods. No deployment."""
import argparse
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET
ROOT = Path(__file__).resolve().parents[1]

def member(source, marker):
    start = source.index(marker)
    brace = source.index('{', start)
    arrow = source.find('=>', start, brace)
    if arrow >= 0:
        return source[start:source.index(';', arrow) + 1]
    depth, end = 1, brace + 1
    while depth:
        depth += (source[end] == '{') - (source[end] == '}')
        end += 1
    return source[start:end]

def build(work, source, exe, native):
    (work / 'Program.cs').write_text(source)
    (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    root = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
    props = ET.SubElement(root, 'PropertyGroup')
    for key, value in {'TargetFramework':'net8.0', 'OutputType':'Exe' if exe else 'Library',
                       'Nullable':'disable', 'ImplicitUsings':'disable', 'NoWarn':'1701;1702;3277;0649;0169;0436'}.items():
        ET.SubElement(props, key).text = value
    refs = {}
    for directory in (ROOT / 'RustDedicated_Data/Managed', ROOT / 'carbon/managed'):
        for path in sorted(directory.rglob('*.dll')):
            if path.stem in ('mscorlib', 'netstandard', 'SQLite.Interop') or path.stem.startswith('System'):
                continue
            if native or path.stem == 'Newtonsoft.Json':
                refs.setdefault(path.stem, path)
    items = ET.SubElement(root, 'ItemGroup')
    for name, path in refs.items():
        ref = ET.SubElement(items, 'Reference', Include=name)
        ET.SubElement(ref, 'HintPath').text = str(path)
    target = work / 'Test.csproj'
    ET.ElementTree(root).write(target, encoding='unicode')
    return target

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    parser.add_argument('--native-only', action='store_true')
    parser.add_argument('--core-only', action='store_true')
    args = parser.parse_args()
    subprocess.run(['python3', str(ROOT / 'tools/sync-furnace-progression.py'), '--check'], check=True)
    source = (ROOT / 'src/plugins/FurnaceProgression.cs').read_text()
    if not args.core_only:
        with tempfile.TemporaryDirectory(prefix='furnace-native-') as temp:
            target = build(Path(temp), source, False, True)
            subprocess.run([args.dotnet, 'build', str(target), '--verbosity', 'quiet', '/clp:ErrorsOnly;Summary'], check=True)
        print('PASS: actual FurnaceProgression compiled against installed Rust/Carbon DLLs; no runtime load.')
    if not args.native_only:
        classes = ('ExactDecimalConverter','Settings','FacilitySettings','Level','Material','Slot','Bank','State','Operation','Snapshot','Store','RecipeInput','CookPlan','Live','View','Transfer','RestoreContract','RestoreContext')
        parts = [member(source, 'private sealed class ' + name) for name in classes]
        for marker in ('private static readonly JsonSerializerSettings JsonSettings', 'private static T Copy<T>',
                       'private static void Atomic(', 'private static void ValidateState(', 'private static void ValidateSettings(', 'private static bool NeedsDiscovery(',
                       'private static string Kind(', 'private static decimal Gain(', 'private static uint Draw(',
                       'private static State RecoverInventory(', 'private static string InputClockKey(', 'private static Dictionary<string, double> CaptureCookTimes(', 'private static void RestoreCookTimes(', 'private static int Whole(', 'private static CookPlan PlanCook(', 'private static void ApplySlots(', 'private State StateOf(',
                       'private bool WriteOperation(', 'private Transfer BeginTransfer(', 'private bool Stamp(',
                       'private static string CarrierShortname(', 'private void CompleteTransfer(', 'private static bool RestorePrefix(', 'private static void RestorePostfix(',
                       'private static Exception RemoveFinalizer(', 'private static bool Marked(', 'private void Observe(',
                       'private static bool Plain(', 'private static List<Slot> Capture(', 'private static string InventoryHash(',
                       'private State NewState(', 'private Level NextLevel(', 'private static string Quote(', 'private Level VisibleLevel(', 'private bool Access(',
                       'private static bool OwnerOrTeammate(', 'private static Dictionary<string, string> EnglishMessages(', 'private static Dictionary<string, string> ChineseMessages(', 'private string Message(', 'private void Say(', 'private bool Balance(', 'private void Upgrade(', 'private void ApplyUpgrade(', 'private void CancelUpgrade(', 'private void Track('):
            if marker == 'private static readonly JsonSerializerSettings JsonSettings':
                start = source.index(marker)
                parts.append(source[start:source.index(';', start) + 1])
            else:
                parts.append(member(source, marker))
        for name in ('RecordJournal','FrozenJournalCheckpoint','MapIdentity','AccountSnapshot'):
            parts.append((ROOT / f'src/shared/{name}.cs').read_text())
        preamble = 'using System;using System.Reflection;using System.Globalization;using System.IO;using System.Linq;using System.Text;using System.Security.Cryptography;using System.Collections.Generic;using Newtonsoft.Json;using Newtonsoft.Json.Linq;\nclass Tests { const string Marker="furnaceprogression:1:"; const int MaximumFacilities=4096,MaximumOperations=16384,MaximumItems=64,MaximumUnits=32; static readonly string[] Routes={"Speed","Output","Charcoal"};\n'
        fixture = (ROOT / 'tools/fixtures/furnace-progression-core.cs').read_text()
        with tempfile.TemporaryDirectory(prefix='furnace-core-') as temp:
            work = Path(temp)
            target = build(work, preamble + '\n'.join(parts) + fixture + '\n}', True, False)
            subprocess.run([args.dotnet, 'build', str(target), '--verbosity', 'quiet', '/clp:ErrorsOnly;Summary'], check=True)
            subprocess.run([args.dotnet, str(work / 'bin/Debug/net8.0/Test.dll'), str(work / 'data'), str(ROOT / 'config-templates/furnace-progression/FurnaceProgression.json')], check=True)

if __name__ == '__main__':
    main()
