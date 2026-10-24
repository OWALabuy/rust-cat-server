#!/usr/bin/env python3
"""Embed existing local shared helpers into FurnaceProgression; never deploy."""
import argparse
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]
HELPERS = {'RecordJournal': 'LOCAL RECORD JOURNAL', 'FrozenJournalCheckpoint': 'LOCAL FROZEN CHECKPOINT',
           'MapIdentity': 'LOCAL MAP IDENTITY', 'RewardFrameBudget': 'SHARED REWARD FRAME BUDGET', 'AccountSnapshot': 'LOCAL ACCOUNT SNAPSHOT'}

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    path = ROOT / 'src/plugins/FurnaceProgression.cs'
    source = path.read_text()
    expected = source
    for name, title in HELPERS.items():
        start = f'// BEGIN {title} (generated; edit src/shared/{name}.cs)'
        end = f'// END {title}'
        block = start + '\n' + (ROOT / f'src/shared/{name}.cs').read_text() + end
        if start in expected:
            lo = expected.index(start)
            hi = expected.index(end, lo) + len(end)
            expected = expected[:lo] + block + expected[hi:]
        else:
            expected = expected.replace('        // SHARED HELPERS', block + '\n        // SHARED HELPERS')
    if args.check:
        if expected != source:
            parser.error('FurnaceProgression shared helpers differ')
    else:
        path.write_text(expected)
    print('PASS: FurnaceProgression shared helpers current; no deployment.')

if __name__ == '__main__':
    main()
