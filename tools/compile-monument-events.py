#!/usr/bin/env python3
"""Compile repository plugins against installed Rust/Carbon DLLs in a temporary folder.

Reads local assemblies only; never deploys or loads plugins into the server.
This checks API compatibility using a .NET 8 SDK, not Carbon runtime behavior.
"""
import argparse
from pathlib import Path
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_PLUGINS = ('OilRigWaves', 'DomeEvent', 'HeliChallenge')
SOURCES = {p.stem: p for directory in ('plugins', 'third-party')
           for p in (ROOT / 'src' / directory).rglob('*.cs')}
PLUGINS = tuple(sorted(p.stem for p in (ROOT / 'src/plugins').glob('*.cs')))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--all', action='store_true',
                        help='compile all in-house plugins, also third-party with --publicized-managed')
    parser.add_argument('--publicized-managed', type=Path, metavar='DIR',
                        help='offline copy of Rust Managed DLLs processed by Carbon Publicizer')
    parser.add_argument('plugins', nargs='*', metavar='PLUGIN')
    args = parser.parse_args()
    if args.all and args.plugins:
        parser.error('Choose --all or a plugin list.')
    for name in args.plugins:
        if name not in SOURCES:
            parser.error(f'Unknown plugin: {name}')
    managed = args.publicized_managed or ROOT / 'RustDedicated_Data/Managed'
    assembly = managed / 'Assembly-CSharp.dll'
    if not assembly.is_file():
        parser.error('Installed Rust assemblies are required; none are downloaded.')
    references = {}
    for directory in (managed.resolve(), ROOT / 'carbon/managed'):
        for path in sorted(directory.rglob('*.dll')):
            if path.stem == 'SQLite.Interop' or path.stem.endswith('.resources'):
                continue
            if not args.publicized_managed and (path.stem in ('mscorlib', 'netstandard') or path.stem.startswith('System')):
                continue
            references.setdefault(path.stem, path)
    selection = args.plugins or DEFAULT_PLUGINS
    if args.all:
        selection = sorted(SOURCES) if args.publicized_managed else PLUGINS
    with tempfile.TemporaryDirectory(prefix='monument-api-build-') as directory:
        work = Path(directory)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        for plugin in selection:
            project = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
            properties = ET.SubElement(project, 'PropertyGroup')
            for key, value in {'TargetFramework': 'net8.0', 'EnableDefaultCompileItems': 'false',
                               'Nullable': 'disable', 'ImplicitUsings': 'disable', 'NoWarn': '1701;1702'}.items():
                ET.SubElement(properties, key).text = value
            if args.publicized_managed:
                # Carbon compiles against the server's Mono framework, including mscorlib.
                ET.SubElement(properties, 'DisableImplicitFrameworkReferences').text = 'true'
                ET.SubElement(properties, 'NoStdLib').text = 'true'
                ET.SubElement(properties, 'DefineConstants').text = 'CARBON'
            items = ET.SubElement(project, 'ItemGroup')
            ET.SubElement(items, 'Compile', Include=str(SOURCES[plugin]))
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
