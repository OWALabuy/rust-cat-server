#!/usr/bin/env python3
"""Embed the local account snapshot confirmation helper; never deploy."""
import argparse
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
START='// BEGIN LOCAL ACCOUNT SNAPSHOT (generated; edit src/shared/AccountSnapshot.cs)'
END='// END LOCAL ACCOUNT SNAPSHOT'
def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--check',action='store_true');args=parser.parse_args();block=START+'\n'+(ROOT/'src/shared/AccountSnapshot.cs').read_text()+END
    for name in ('DailyRewards','KittyRaidExtensions','ShopRecycling','ServerMenu'):
        path=ROOT/'src/plugins'/f'{name}.cs';source=path.read_text()
        if START in source:
            a=source.index(START);b=source.index(END,a)+len(END);expected=source[:a]+block+source[b:]
        else:
            a=source.rindex('    }\n}');expected=source[:a]+block+'\n'+source[a:]
        if args.check:
            if source!=expected:parser.error(name+' differs; run this tool without --check')
        else:path.write_text(expected)
    print('PASS: account snapshot embeddings match; no deployment.' if args.check else 'Updated local account snapshot embeddings; no deployment.')
if __name__=='__main__':main()
