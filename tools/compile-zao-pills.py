#!/usr/bin/env python3
"""Compile ZaoPills against locally installed DLLs; never hotload or deploy."""
import argparse
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--boss-adapters', action='store_true', help='Also compile the heli/tank producer adapters and tank loot protection.')
    args = parser.parse_args()
    if not (ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll').is_file():
        parser.error('Installed Rust assemblies are required; no binaries are downloaded.')
    references = {}
    for directory in (ROOT / 'RustDedicated_Data/Managed', ROOT / 'carbon/managed'):
        for path in sorted(directory.rglob('*.dll')):
            if path.stem in ('mscorlib', 'netstandard', 'SQLite.Interop') or path.stem.startswith('System'):
                continue
            references.setdefault(path.stem, path)
    with tempfile.TemporaryDirectory(prefix='zao-api-build-') as directory:
        work = Path(directory)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        project = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
        props = ET.SubElement(project, 'PropertyGroup')
        for key, value in {'TargetFramework': 'net8.0', 'EnableDefaultCompileItems': 'false',
                           'Nullable': 'disable', 'ImplicitUsings': 'disable', 'NoWarn': '1701;1702;3277'}.items():
            ET.SubElement(props, key).text = value
        entries = ET.SubElement(project, 'ItemGroup')
        plugins = ['ZaoPills'] + (['HeliChallenge', 'TankChallenge', 'TankChallengeLoot'] if args.boss_adapters else [])
        for plugin in plugins:
            ET.SubElement(entries, 'Compile', Include=str(ROOT / 'src/plugins' / (plugin + '.cs')))
        for name, path in references.items():
            ref = ET.SubElement(entries, 'Reference', Include=name)
            ET.SubElement(ref, 'HintPath').text = str(path)
            ET.SubElement(ref, 'Private').text = 'false'
        target = work / 'ZaoPills.csproj'
        ET.ElementTree(project).write(target, encoding='unicode')
        subprocess.run([args.dotnet, 'build', str(target), '--verbosity', 'quiet', '/clp:ErrorsOnly;Summary'], check=True)
    print('PASS: ' + ', '.join(plugins) + ' compiled against installed Rust/Carbon DLLs; no runtime load.')


if __name__ == '__main__':
    main()
