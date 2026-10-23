#!/usr/bin/env python3
"""Embed the pure-file frozen checkpoint helper; never deploy or touch runtime files."""
import argparse
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
TARGETS=('OilRigWaves',)
START='// BEGIN FROZEN JOURNAL CHECKPOINT (generated; edit src/shared/FrozenJournalCheckpoint.cs)'
END='// END FROZEN JOURNAL CHECKPOINT'
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--check',action='store_true');p.add_argument('--plugin',action='append',choices=TARGETS);a=p.parse_args();block=START+'\n'+(ROOT/'src/shared/FrozenJournalCheckpoint.cs').read_text()+END
 for name in a.plugin or TARGETS:
  path=ROOT/'src/plugins'/f'{name}.cs';source=path.read_text()
  if START in source:
   start=source.index(START);end=source.index(END,start)+len(END);expected=source[:start]+block+source[end:]
  else:
   at=source.rindex('    }\n}');expected=source[:at]+block+'\n'+source[at:]
  if a.check:
   if source!=expected:p.error(str(path.relative_to(ROOT))+' differs; run generator without --check')
  else:path.write_text(expected)
 print('PASS: frozen checkpoint embeddings current; no deployment.' if a.check else 'Updated frozen checkpoint embeddings; no deployment.')
if __name__=='__main__':main()
