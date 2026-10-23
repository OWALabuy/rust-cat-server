#!/usr/bin/env python3
"""Compile event sources against installed Rust/Carbon DLLs in a temporary folder.

Reads local assemblies only; never deploys or loads plugins into the server.
This checks API compatibility using a .NET 8 SDK, not Carbon runtime behavior.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_PLUGINS = ('OilRigCards', 'OilRigWaves', 'DomeEvent', 'HeliChallenge')
PLUGINS = DEFAULT_PLUGINS + ('ConvoyEvent', 'ArmoredTrainEvent', 'MobileEventCombat', 'MobileEventRewards', 'MonumentEventSurvey', 'MeteorShower', 'MeteorShowerAdminView', 'MeteorShowerPrototype', 'MeteorShowerTestView', 'ServerItemIcons', 'PlantAura', 'PlantationSurvey', 'PlantLink', 'TcBatchUpgrade', 'OilRigSpawnRestore', 'GuessNumber', 'DailyRewards', 'KittyRaidExtensions', 'ShopRecycling', 'PortableMini', 'ServerMenu', 'NightVote', 'NightGather', 'CarbonCrateHackFix')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('plugins', nargs='*', choices=PLUGINS)
    args = parser.parse_args()
    assembly = ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll'
    if not assembly.is_file():
        parser.error('Installed Rust assemblies are required; none are downloaded.')
    references = {}
    for directory in (ROOT / 'RustDedicated_Data/Managed', ROOT / 'carbon/managed'):
        for path in sorted(directory.rglob('*.dll')):
            # Framework reference assemblies come from the SDK; native DLLs cannot be references.
            if path.stem in ('mscorlib', 'netstandard', 'SQLite.Interop') or path.stem.startswith('System'):
                continue
            references.setdefault(path.stem, path)
    with tempfile.TemporaryDirectory(prefix='monument-api-build-') as directory:
        work = Path(directory)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        for plugin in args.plugins or DEFAULT_PLUGINS:
            project = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
            properties = ET.SubElement(project, 'PropertyGroup')
            for key, value in {'TargetFramework': 'net8.0', 'EnableDefaultCompileItems': 'false',
                               'Nullable': 'disable', 'ImplicitUsings': 'disable', 'NoWarn': '1701;1702'}.items():
                ET.SubElement(properties, key).text = value
            items = ET.SubElement(project, 'ItemGroup')
            ET.SubElement(items, 'Compile', Include=str(ROOT / 'src/plugins' / (plugin + '.cs')))
            for name, path in references.items():
                ref = ET.SubElement(items, 'Reference', Include=name)
                ET.SubElement(ref, 'HintPath').text = str(path)
                ET.SubElement(ref, 'Private').text = 'false'
            target = work / (plugin + '.csproj')
            ET.ElementTree(project).write(target, encoding='unicode')
            subprocess.run([args.dotnet, 'build', str(target), '--verbosity', 'quiet'], check=True)
            print(f'PASS: {plugin} compiled against installed DLLs; no runtime load.', flush=True)


if __name__ == '__main__':
    main()
