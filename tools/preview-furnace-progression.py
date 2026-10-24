#!/usr/bin/env python3
"""Render the current furnace CUI geometry with synthetic examples; never deploy."""
import argparse
from html import escape
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--png', help='Optional local PNG output, uses cairosvg or ImageMagick')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/FurnaceProgression.cs').read_text()
    if 'OffsetMin = "-340 -215", OffsetMax = "340 215"' not in source:
        parser.error('CUI bounds changed; update preview geometry')
    parts = ['<svg xmlns="http://www.w3.org/2000/svg" width="680" height="430" viewBox="0 0 680 430">',
             '<rect width="680" height="430" rx="8" fill="#171a1a"/>',
             '<g font-family="Noto Sans CJK SC, sans-serif" fill="#eeeeee">',
             '<text x="34" y="44" font-size="21">设施升级</text>',
             '<text x="637" y="37" font-size="18">×</text>']
    examples = [('速度  1 倍 → 1.2 倍', ['12.34 猫币 + 石头 × 7']),
                ('成品得率  1.2 倍 → 1.37 倍', ['42.01 猫币 + 高品质金属 × 99999', '+ 金属碎片 × 999999 + 木头 × 999999']),
                ('木炭得率  1 倍 → 1.2 倍', ['12.34 猫币 + 木头 × 7'])]
    for index, (title, cost) in enumerate(examples):
        y = .62 - index * .26
        top, height = (1 - y - .18) * 430, .18 * 430
        lines = [title] + cost
        first = top + height / 2 - (len(lines) - 1) * 9 + 5
        for row, value in enumerate(lines):
            parts.append(f'<text x="34" y="{first + row * 18:.2f}" font-size="15">{escape(value)}</text>')
        parts.append(f'<rect x="550.8" y="{top:.2f}" width="102" height="{height:.2f}" fill="#477044"/>')
        parts.append(f'<text x="601.8" y="{top + height/2+6:.2f}" text-anchor="middle" font-size="16">升级</text>')
    parts.append('</g></svg>')
    svg = '\n'.join(parts) + '\n'
    target = ROOT / 'docs/design/assets/furnace-progression/ui-preview.svg'
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(svg)
    if args.png:
        try:
            import cairosvg
        except ImportError:
            import subprocess
            subprocess.run(['convert', '-background', 'none', str(target), args.png], check=True)
        else:
            cairosvg.svg2png(bytestring=svg.encode(), write_to=args.png, scale=1.5)
    print('Synthetic preview, not a Rust client screenshot:', target.relative_to(ROOT))

if __name__ == '__main__':
    main()
