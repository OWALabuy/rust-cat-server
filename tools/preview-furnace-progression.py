#!/usr/bin/env python3
"""Preview current furnace CUI geometry. Icons are vector stand-ins; Rust uses native ItemId icons."""
import argparse
from html import escape
import json
from pathlib import Path
import re
ROOT = Path(__file__).resolve().parents[1]

def messages(source, name):
    body = source.split('Dictionary<string, string> ' + name + '()', 1)[1].split('};', 1)[0]
    return {json.loads(k): json.loads(v) for k, v in re.findall(r'\[("[^"\n]+")\] = ("(?:[^"\\]|\\.)*")', body)}

def icon(shortname):
    # Layout-only stand-ins, kept separate from the native icons shown in game.
    if shortname == 'wood':
        return '<g stroke="#6d482e" stroke-width="2"><path d="M4 22L32 4L43 14L15 34Z" fill="#986541"/><path d="M4 33L32 15L43 25L15 45Z" fill="#b58252"/><ellipse cx="10" cy="36" rx="7" ry="8" fill="#d4b57f"/><path d="M7 34L12 39M6 38L12 34"/></g>'
    if shortname == 'stones':
        return '<g stroke="#777c7d" stroke-width="2"><path d="M3 33L8 17L24 10L35 18L41 36L24 44L9 41Z" fill="#b2b5b1"/><path d="M8 17L24 26L35 18M24 26L24 44" fill="none"/></g>'
    color = '#b4bdc2' if shortname == 'metal.fragments' else '#c8d7df'
    return f'<g stroke="#697b86" stroke-width="2"><path d="M3 32L14 19L33 19L44 31L37 40L10 40Z" fill="{color}"/><path d="M3 32L44 31M12 20L19 7L34 7L41 19L33 26L19 26Z" fill="{color}"/><path d="M12 20L41 19"/></g>'

def render(source, config, language):
    width = int(re.search(r'UiWidth = (\d+)', source)[1])
    height = int(re.search(r'UiHeight = (\d+)', source)[1])
    row_height = int(re.search(r'UiRowHeight = (\d+)', source)[1])
    gap = int(re.search(r'UiRowGap = (\d+)', source)[1])
    assert (width, height, row_height, gap) == (760, 500, 124, 12), 'Update preview for changed CUI layout'
    words = messages(source, 'ChineseMessages' if language == 'zh' else 'EnglishMessages')
    parts = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}">',
             '<rect width="760" height="500" rx="8" fill="#171a1a"/>',
             '<g font-family="Noto Sans CJK SC, sans-serif" fill="#ebede8">']
    def text(x, y, value, size=16, anchor='start', color='#ebede8'):
        parts.append(f'<text x="{x}" y="{y}" font-size="{size}" text-anchor="{anchor}" fill="{color}">{escape(value)}</text>')
    text(32, 35, words['Title'], 22)
    text(32, 57, words['Subtitle'], 12, color='#a8b3a8')
    parts.append('<rect x="692" y="12" width="36" height="30" fill="#292e2b"/>')
    text(710, 34, '×', 20, 'middle')
    profile = config['Facilities']['furnace.large']['Tracks']
    for index, route in enumerate(('Speed', 'Output', 'Charcoal')):
        y = 72 + index * (row_height + gap)
        parts.append(f'<rect x="32" y="{y}" width="696" height="{row_height}" rx="4" fill="#242926"/>')
        levels = profile[route]
        previous, level = levels[1], levels[2]
        text(48, y + 29, words[route])
        effect = words['Multiplier'].format(f"{previous['Multiplier']:g}") + ' → ' + words['Multiplier'].format(f"{level['Multiplier']:g}")
        text(712, y + 29, effect, 16, 'end', '#b8d6a6')
        for number, material in enumerate(level['Materials']):
            x = 48 + number * 76
            parts.append(f'<rect x="{x}" y="{y+44}" width="68" height="68" fill="#383d3b"/>')
            parts.append(f'<g transform="translate({x+10},{y+45})">{icon(material["Shortname"])}</g>')
            text(x + 34, y + 107, f"{material['Amount']:,}", 14, 'middle')
        text(428, y + 84, words['Coins'].format(f"{level['Coins']:,}"), 16, 'middle')
        parts.append(f'<rect x="580" y="{y+52}" width="132" height="52" fill="#477044"/>')
        text(646, y + 84, words['Upgrade'], 16, 'middle')
    parts.append('</g></svg>')
    return '\n'.join(parts) + '\n'

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--png', help='Optional Chinese PNG path; English uses an adjacent -en.png')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/FurnaceProgression.cs').read_text()
    config = json.loads((ROOT / 'config-templates/furnace-progression/FurnaceProgression.json').read_text())
    for language in ('zh', 'en'):
        svg = render(source, config, language)
        target = ROOT / ('docs/design/assets/furnace-progression/ui-preview' + ('-en' if language == 'en' else '') + '.svg')
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(svg)
        if args.png:
            png = Path(args.png)
            if language == 'en':
                png = png.with_name(png.stem + '-en' + png.suffix)
            try:
                import cairosvg
            except ImportError:
                import subprocess
                subprocess.run(['convert', '-background', 'none', str(target), str(png)], check=True)
            else:
                cairosvg.svg2png(bytestring=svg.encode(), write_to=str(png), scale=1.5)
        print('Layout preview with vector icon stand-ins, not a Rust screenshot:', target.relative_to(ROOT))

if __name__ == '__main__':
    main()
