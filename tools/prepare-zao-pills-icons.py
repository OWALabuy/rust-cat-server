#!/usr/bin/env python3
"""Prepare/verify authorized ZaoPills artwork; never write to the runtime directory.

Requires Pillow. --crop-study crops the approved board. --generated accepts a
local JSON list of {key,path} generated-image inputs. Without either flag this
only verifies the icon set and renders contact sheets. Raw source paths are not
written to the repository manifest; source hashes retain provenance.
"""
import argparse
import csv
import hashlib
import json
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
ART = ROOT / 'docs/design/assets/zao-pills'
BASE = ROOT / 'config-templates/zao-pills'
ICONS = BASE / 'icons'


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def normalize(image):
    image = image.convert('RGBA')
    # Ignore faint isolated alpha noise for bounds, preserve the source alpha.
    bbox = image.getchannel('A').point(lambda a: 255 if a > 16 else 0).getbbox()
    if not bbox:
        raise ValueError('Empty icon')
    image = image.crop(bbox)
    factor = 416 / max(image.size)
    image = image.resize(tuple(max(1, round(n * factor)) for n in image.size), Image.Resampling.LANCZOS)
    result = Image.new('RGBA', (512, 512))
    result.alpha_composite(image, ((512 - image.width) // 2, (512 - image.height) // 2))
    return result


def preview(rows, size):
    # Actual pixel sizes, with enough separate space for labels.
    width, height = max(160, size + 16), size + 48
    sheet = Image.new('RGB', (6 * width, ((len(rows) + 5) // 6) * height), '#292e30')
    draw = ImageDraw.Draw(sheet)
    font = ImageFont.load_default()
    for i, row in enumerate(rows):
        x, y = (i % 6) * width, (i // 6) * height
        icon = Image.open(ICONS / (row['icon_key'] + '.png')).resize((size, size), Image.Resampling.LANCZOS)
        sheet.paste(icon, (x + (width - size) // 2, y + 4), icon)
        draw.text((x + 5, y + size + 12), row['item_id'], fill='#eeeeea', font=font)
    sheet.save(ART / f'icons-preview-{size}-v1.png', optimize=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--crop-study', action='store_true')
    parser.add_argument('--generated', type=Path)
    args = parser.parse_args()
    rows = [r for r in csv.DictReader((BASE / 'tables/items.csv').open()) if r['icon_key']]
    expected = {r['icon_key'] for r in rows}
    ICONS.mkdir(exist_ok=True)
    manifest_path = BASE / 'icons.manifest.json'
    provenance = json.loads(manifest_path.read_text()).get('provenance', {}) if manifest_path.exists() else {}
    if args.crop_study:
        manifest = json.loads((ART / 'crop-manifest-v1.json').read_text())
        source = ART / manifest['source']
        study = Image.open(source).convert('RGBA')
        for row in manifest['items']:
            key = row['icon_key']
            if key not in expected:
                raise ValueError('Unknown icon key: ' + key)
            image = study.crop(row['crop'])
            image.putalpha(image.getchannel('A').point(lambda a: 0 if a < 100 else min(255, round((a - 100) * 255 / 153))))
            normalize(image).save(ICONS / (key + '.png'), optimize=True)
            provenance[key] = {'method': 'authorized_board_crop', 'source_sha256': digest(source), 'crop': row['crop']}
    if args.generated:
        for row in json.loads(args.generated.read_text()):
            key = row['key']
            if key not in expected:
                raise ValueError('Unknown icon key: ' + key)
            source = Path(row['path'])
            image = Image.open(source)
            if 'A' not in image.getbands() or image.getchannel('A').getextrema()[0] >= 255:
                raise ValueError('Generated image is not transparent: ' + key)
            normalize(image).save(ICONS / (key + '.png'), optimize=True)
            provenance[key] = {'method': 'built_in_image_gen', 'source_sha256': digest(source)}
    actual = {p.stem for p in ICONS.glob('*.png')}
    if actual != expected:
        raise ValueError(f'Icon mismatch: missing={expected - actual}; unexpected={actual - expected}')
    entries = []
    for row in rows:
        path = ICONS / (row['icon_key'] + '.png')
        image = Image.open(path)
        assert image.format == 'PNG' and image.mode == 'RGBA' and image.size == (512, 512), path.name
        image.load()
        alpha = image.getchannel('A')
        assert alpha.getextrema()[0] == 0 and alpha.getextrema()[1] >= 200, path.name
        bbox = alpha.getbbox()
        assert bbox and bbox[0] >= 40 and bbox[1] >= 40 and bbox[2] <= 472 and bbox[3] <= 472, path.name
        assert path.stat().st_size < 2 * 1024 * 1024, path.name
        entries.append({'item_id': row['item_id'], 'icon_key': row['icon_key'], 'file': 'icons/' + path.name,
                        'sha256': digest(path), 'bytes': path.stat().st_size})
    assert len({r['sha256'] for r in entries}) == len(entries), 'Duplicate icon artwork'
    manifest_path.write_text(json.dumps({'version': 1, 'size': [512, 512], 'provenance': provenance, 'items': entries}, ensure_ascii=False, indent=2) + '\n')
    for size in (64, 128):
        preview(rows, size)
    print(f'PASS: {len(entries)} unique transparent 512x512 PNGs, exact item-key coverage, safe margins; 64px/128px previews rendered. No runtime changes.')


if __name__ == '__main__':
    main()
