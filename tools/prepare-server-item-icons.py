#!/usr/bin/env python3
"""Normalize generated item cutouts and verify local assets; never deploy.

Pillow required. --inputs accepts a local JSON list of {key,path}; without it,
verify existing exports and rebuild the manifest/previews only.
"""
import argparse
import hashlib
import json
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
BASE = ROOT / 'config-templates/server-item-icons'
ART = ROOT / 'docs/design/assets/server-item-icons'


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--inputs', type=Path)
    args = parser.parse_args()
    rows = json.loads((BASE / 'ServerItemIcons.json').read_text())['Bindings']
    keys = {r['Icon'] for r in rows}
    assert len(keys) == len(rows) == len({(r['Shortname'], r['Skin']) for r in rows})
    out = BASE / 'icons'; out.mkdir(exist_ok=True)
    manifest = BASE / 'icons.manifest.json'
    provenance = json.loads(manifest.read_text()).get('provenance', {}) if manifest.exists() else {}
    if args.inputs:
        inputs = json.loads(args.inputs.read_text())
        assert {r['key'] for r in inputs} <= keys
        for row in inputs:
            source = Path(row['path']); image = Image.open(source)
            assert image.mode == 'RGBA' and image.getchannel('A').getextrema()[0] < 16, row['key'] + ': background is not transparent'
            bounds = image.getchannel('A').point(lambda a: 255 if a > 16 else 0).getbbox()
            assert bounds, row['key']
            image = image.crop(bounds)
            scale = 208 / max(image.size)
            image = image.resize(tuple(max(1, round(n * scale)) for n in image.size), Image.Resampling.LANCZOS)
            canvas = Image.new('RGBA', (256, 256))
            canvas.alpha_composite(image, ((256 - image.width) // 2, (256 - image.height) // 2))
            canvas.save(out / (row['key'] + '.png'), optimize=True)
            provenance[row['key']] = {'method': 'built-in_image_gen_individual_cutout', 'source_sha256': sha(source)}
    assert {p.stem for p in out.glob('*.png')} == keys, 'Missing or unexpected icon'
    files = []
    for row in rows:
        path = out / (row['Icon'] + '.png'); image = Image.open(path)
        assert image.format == 'PNG' and image.mode == 'RGBA' and image.size == (256, 256), path.name
        image.load(); alpha = image.getchannel('A'); box = alpha.getbbox()
        assert alpha.getextrema()[0] == 0 and alpha.getextrema()[1] >= 200 and box, path.name
        assert box[0] >= 20 and box[1] >= 20 and box[2] <= 236 and box[3] <= 236, path.name
        assert path.stat().st_size <= 2 * 1024 * 1024, path.name
        files.append({'icon_key': row['Icon'], 'shortname': row['Shortname'], 'skin': str(row['Skin']), 'sha256': sha(path), 'bytes': path.stat().st_size})
    assert len({f['sha256'] for f in files}) == len(files), 'Duplicate images'
    manifest.write_text(json.dumps({'size': [256, 256], 'provenance': provenance, 'items': files}, indent=2) + '\n')
    font = ImageFont.load_default()
    for size in (64, 128):
        width, height = 180, size + 60
        sheet = Image.new('RGB', (4 * width, 3 * height), '#2c3033')
        draw = ImageDraw.Draw(sheet)
        for n, row in enumerate(rows):
            x, y = (n % 4) * width, (n // 4) * height
            image = Image.open(out / (row['Icon'] + '.png')).resize((size, size), Image.Resampling.LANCZOS)
            sheet.paste(image, (x + (width - size) // 2, y + 4), image)
            draw.text((x + 10, y + size + 15), row['Icon'].replace('event.', ''), font=font, fill='#efede5')
        sheet.save(ART / f'preview-{size}-v1.png', optimize=True)
    print(f'PASS: {len(rows)} unique transparent 256x256 icons, exact identity mapping; 64px/128px previews saved. No deployment.')


if __name__ == '__main__':
    main()
