#!/usr/bin/env python3
"""Check tracked/staged source-repository boundaries without touching the server."""
import json
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TOP_FILES = {
    '.gitignore', '.gitattributes', '.editorconfig', 'README.md', 'AGENTS.md',
    'start-local.sh', 'start-public.sh', 'start-public-wireguard.sh',
}
TOP_DIRS = {'docs', 'src', 'manifests', 'tools', 'config-templates'}


def main():
    tracked = subprocess.check_output(
        ['git', 'ls-files', '-z'], cwd=ROOT
    ).decode().split('\0')
    tracked = {name for name in tracked if name}
    if not tracked:
        raise SystemExit('No tracked files: stage the intended source files first.')
    errors = []
    for name in sorted(tracked):
        rel = Path(name)
        if name not in TOP_FILES and rel.parts[0] not in TOP_DIRS:
            errors.append(f'Unexpected tracked path: {name}')
        path = ROOT / rel
        if path.is_symlink():
            errors.append(f'Review symlink before tracking: {name}')
            continue
        if not path.is_file():
            errors.append(f'Missing tracked file: {name}')
            continue
        if path.stat().st_size > 2_000_000:
            errors.append(f'Unexpected large file: {name}')
        if path.suffix in {'.db', '.sav', '.map', '.dll', '.so', '.log', '.pem', '.key'} or path.name.endswith('.env'):
            errors.append(f'Runtime or secret file: {name}')
        text = path.read_text(encoding='utf-8')
        # Report paths only, never the matched secret value.
        if re.search(r'-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----', text):
            errors.append(f'Private key marker: {name}')
        if re.search(r'\bgh[pousr]_[A-Za-z0-9]{25,}\b', text):
            errors.append(f'GitHub token pattern: {name}')
        if path.suffix == '.json':
            try:
                json.loads(text)
            except json.JSONDecodeError:
                errors.append(f'Invalid JSON: {name}')
        if path.suffix == '.md':
            for link in re.findall(r'\]\(([^)]+)\)', text):
                if '://' in link or link.startswith('#'):
                    continue
                target = (path.parent / link.split('#')[0]).resolve()
                try:
                    target_name = target.relative_to(ROOT).as_posix()
                except ValueError:
                    errors.append(f'Nonportable local link in {name}')
                    continue
                if target_name not in tracked and not any(p.startswith(target_name + '/') for p in tracked):
                    errors.append(f'Link target not tracked: {name} -> {target_name}')
    if errors:
        raise SystemExit('\n'.join(errors))
    print(f'PASS: {len(tracked)} tracked files; boundaries, text, JSON and local links checked.')
    print('This is a lightweight repository check, not a comprehensive secret scan or runtime test.')


if __name__ == '__main__':
    main()
