#!/usr/bin/env python3
"""Embed the local durable journal in independent Carbon plugin files; never deploy."""
import argparse
from pathlib import Path

ROOT=Path(__file__).resolve().parents[1]
TARGETS=('src/plugins/TankChallenge.cs','src/plugins/TankChallengeLoot.cs','src/plugins/OilRigCards.cs','src/plugins/HeliChallenge.cs','src/plugins/MeteorShower.cs','src/plugins/MobileEventRewards.cs','src/plugins/GuessNumber.cs','src/plugins/DailyRewards.cs','src/plugins/KittyRaidExtensions.cs','src/plugins/ShopRecycling.cs','src/plugins/PortableMini.cs','src/plugins/OilRigWaves.cs','src/plugins/WipeTitles.cs','src/plugins/ServerMenu.cs','src/plugins/MobileEventCombat.cs','src/plugins/DomeEvent.cs','src/plugins/ArmoredTrainEvent.cs','src/plugins/ConvoyEvent.cs','src/zao-pills/ZaoPills.Storage.cs')
START='// BEGIN LOCAL RECORD JOURNAL (generated; edit src/shared/RecordJournal.cs)'
END='// END LOCAL RECORD JOURNAL'


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check',action='store_true')
    parser.add_argument('--plugin',action='append',choices=tuple(Path(name).stem for name in TARGETS),help='Limit generation to owned source files; repeat for multiple files.')
    args=parser.parse_args()
    block=START+'\n'+(ROOT/'src/shared/RecordJournal.cs').read_text()+END
    for name in TARGETS:
        if args.plugin and Path(name).stem not in args.plugin:continue
        path=ROOT/name
        source=path.read_text() if path.exists() else ''
        if START in source:
            start=source.index(START);end=source.index(END,start)+len(END)
            expected=source[:start]+block+source[end:]
        elif path.suffix=='.cs' and path.parent.name=='plugins':
            at=source.rindex('    }\n}')
            expected=source[:at]+block+'\n'+source[at:]
        else:
            expected=block+'\n'
        if args.check:
            if source!=expected:parser.error(name+' differs; run this tool without --check')
        else:path.write_text(expected)
    print('PASS: local journal embeddings are current; no deployment.' if args.check else 'Updated local journal embeddings; no deployment.')


if __name__=='__main__':
    main()
