#!/usr/bin/env python3
"""Embed the local map identity/quarantine helper; never deploy."""
import argparse
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
START='// BEGIN LOCAL MAP IDENTITY (generated; edit src/shared/MapIdentity.cs)'
END='// END LOCAL MAP IDENTITY'
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--check',action='store_true');args=parser.parse_args();block=START+'\n'+(ROOT/'src/shared/MapIdentity.cs').read_text()+END
    paths=[ROOT/'src/plugins'/f'{name}.cs' for name in ('ConvoyEvent','MobileEventCombat','TankChallengeLoot','KittyRaidExtensions','DomeEvent','ShopRecycling')]
    paths.append(ROOT/'src/zao-pills/ZaoPills.MapIdentity.cs')
    for path in paths:
        name=path.stem;source=path.read_text()
        if START in source:
            a=source.index(START);b=source.index(END,a)+len(END);expected=source[:a]+block+source[b:]
        else:
            a=source.rindex('    }\n}');expected=source[:a]+block+'\n'+source[a:]
        if args.check:
            if source!=expected:parser.error(name+' differs; run this tool without --check')
        else:path.write_text(expected)
    print('PASS: map identity embeddings match; no deployment.' if args.check else 'Updated local map identity embeddings; no deployment.')
if __name__=='__main__':main()
