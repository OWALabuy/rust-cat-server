#!/usr/bin/env python3
"""Check tracked/staged source-repository boundaries without touching the server."""
import json
import re
import subprocess
import struct
import sys
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TOP_FILES = {
    '.gitignore', '.gitattributes', '.editorconfig', 'LICENSE',
    'README.md', 'README.zh-CN.md', 'README.ru.md', 'AGENTS.md',
    'start-local.sh', 'start-public.sh', 'start-public-wireguard.sh',
}
TOP_DIRS = {'docs', 'src', 'manifests', 'tools', 'config-templates'}


def valid_art_png(path):
    """Validate the PNG envelope without decoding binary artwork as UTF-8."""
    data = path.read_bytes()
    if not data.startswith(b'\x89PNG\r\n\x1a\n'):
        return False
    offset, first, image_data = 8, True, False
    while offset + 12 <= len(data):
        size = struct.unpack('>I', data[offset:offset + 4])[0]
        end = offset + 12 + size
        if end > len(data):
            return False
        kind = data[offset + 4:offset + 8]
        payload = data[offset + 8:offset + 8 + size]
        crc = struct.unpack('>I', data[offset + 8 + size:end])[0]
        if zlib.crc32(kind + payload) & 0xffffffff != crc:
            return False
        if first:
            if kind != b'IHDR' or size != 13:
                return False
            width, height = struct.unpack('>II', payload[:8])
            if not (0 < width <= 8192 and 0 < height <= 8192):
                return False
            first = False
        image_data |= kind == b'IDAT'
        if kind == b'IEND':
            return size == 0 and image_data and end == len(data)
        offset = end
    return False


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
        art_png = path.suffix == '.png' and (
            name.startswith('docs/assets/zao-pills/')
            or name.startswith('docs/assets/server-item-icons/')
            or name.startswith('docs/assets/server-list/')
            or name.startswith('config-templates/zao-pills/icons/')
            or name.startswith('config-templates/server-item-icons/icons/')
            or name.startswith('config-templates/victory-plaza/')
        )
        if path.stat().st_size > (8_000_000 if art_png and name.startswith('docs/') else 2_000_000):
            errors.append(f'Unexpected large file: {name}')
        if path.suffix in {'.db', '.sav', '.map', '.dll', '.so', '.log', '.pem', '.key'} or path.name.endswith('.env'):
            errors.append(f'Runtime or secret file: {name}')
        if art_png:
            if not valid_art_png(path):
                errors.append(f'Invalid PNG artwork: {name}')
            continue
        try:
            text = path.read_text(encoding='utf-8')
        except UnicodeDecodeError:
            errors.append(f'Unexpected binary file: {name}')
            continue
        if chr(0xFF0F) in text:
            errors.append(f'Fullwidth slash U+FF0F is forbidden; use ASCII /: {name}')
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
    for generator in ('tools/sync-reward-frame-budget.py',):
        if generator not in tracked:
            continue
        result = subprocess.run([sys.executable, str(ROOT / generator), '--check'], cwd=ROOT,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        if result.returncode:
            errors.append(f'Generated source differs from canonical inputs; run {generator} and review: ' + result.stdout.strip())
    if errors:
        raise SystemExit('\n'.join(errors))
    print(f'PASS: {len(tracked)} tracked files; boundaries, text, JSON, local links and generated source checked.')
    print('This is a lightweight repository check, not a comprehensive secret scan or runtime test.')


if __name__ == '__main__':
    main()
