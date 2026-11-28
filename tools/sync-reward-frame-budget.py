#!/usr/bin/env python3
"""Embed the shared main-thread reward slot in challenge sources; never deploy."""
import argparse
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
START='// BEGIN SHARED REWARD FRAME BUDGET (generated; edit src/shared/RewardFrameBudget.cs)'
END='// END SHARED REWARD FRAME BUDGET'


def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--check',action='store_true')
    consumers=('TankChallenge','TankChallengeLoot','HeliChallenge','GuessNumber','DailyRewards','KittyRaidExtensions', 'PortableMini', 'MobileEventCombat', 'OilRigWaves', 'DomeEvent', 'ConvoyEvent', 'ShopRecycling', 'ArmoredTrainEvent', 'MeteorShower', 'FurnaceProgression', 'M249Forge')
    parser.add_argument('--plugin',action='append',choices=consumers,help='Limit generation to owned plugin files; repeat for multiple files.')
    args=parser.parse_args()
    block=START+'\n'+(ROOT/'src/shared/RewardFrameBudget.cs').read_text()+END
    for name in args.plugin or consumers:
        path=ROOT/'src/plugins'/f'{name}.cs';source=path.read_text()
        if START in source:
            a=source.index(START);b=source.index(END,a)+len(END);expected=source[:a]+block+source[b:]
        else:
            a=source.rindex('    }\n}');expected=source[:a]+block+'\n'+source[a:]
        if args.check:
            if source!=expected:parser.error(name+' differs; run this tool without --check')
        elif source!=expected:path.write_text(expected)
    print('PASS: reward frame-budget embeddings are current; no deployment.' if args.check else 'Updated reward frame-budget embeddings; no deployment.')


if __name__=='__main__':main()
