#!/usr/bin/env python3
"""Check mobile-event prefab references against the installed server asset manifest.

Read-only. Existence does not establish spawnability, deck geometry, or gameplay.
No runtime config, player data, credentials, or asset bundles are modified.
"""
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SOURCES = tuple(ROOT / 'src/plugins' / (name + '.cs') for name in ('ConvoyEvent', 'ArmoredTrainEvent', 'MobileEventCombat'))
TEMPLATES = tuple(ROOT / 'config-templates' / name for name in ('convoy-event', 'armored-train-event', 'mobile-event-combat'))


def strings(value):
    if isinstance(value, str):
        yield value
    elif isinstance(value, list):
        for item in value:
            yield from strings(item)
    elif isinstance(value, dict):
        for item in value.values():
            yield from strings(item)


def main():
    manifest = ROOT / 'Bundles/AssetSceneManifest.json'
    assets = {value.lower() for value in strings(json.loads(manifest.read_text()))}
    refs = set()
    errors = []
    for source in SOURCES:
        if not source.is_file():
            errors.append(f'Missing source: {source.relative_to(ROOT)}')
            continue
        refs.update(re.findall(r'"(assets/[^"\n]+\.prefab)"', source.read_text(), re.I))
    for directory in TEMPLATES:
        for path in directory.glob('*.json'):
            refs.update(value for value in strings(json.loads(path.read_text()))
                        if value.lower().startswith('assets/') and value.lower().endswith('.prefab'))
    errors.extend(f'Prefab absent from installed manifest: {ref}' for ref in sorted(refs)
                  if ref.lower() not in assets)
    if errors:
        raise SystemExit('\n'.join(errors))
    if not refs:
        raise SystemExit('No prefab references found; cannot verify.')
    print(f'PASS: {len(refs)} unique mobile-event prefab references exist in installed asset manifest.')
    print('This checks reference existence only, not spawn behavior or geometry.')


if __name__ == '__main__':
    main()
