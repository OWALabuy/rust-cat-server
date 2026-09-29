#!/usr/bin/env python3
"""Check the real installed Harmony on Mono, using Convoy's production prefix.

Exercises duplicate-registration failure, then the actual InstallPatches prelude
before every install. No Rust process is contacted or patched. Only the isolated
test's dummy SpawnLoot is detoured; it is not a game loot/physics acceptance test.
"""
import argparse
import os
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def body(source, name):
    match = re.search(r'private (?:static )?bool ' + name + r'\(', source)
    if not match:
        raise AssertionError('Missing production method ' + name)
    opening = source.index('{', match.end())
    depth = 0
    for end in range(opening, len(source)):
        depth += (source[end] == '{') - (source[end] == '}')
        if depth == 0:
            return source[match.start():end + 1]
    raise AssertionError(name)


PROGRAM = r'''
using System;using System.Reflection;using System.Linq;using System.Runtime.CompilerServices;using HarmonyLib;
class LootContainer {
 public int Calls;
 [MethodImpl(MethodImplOptions.NoInlining)] public void SpawnLoot(){Calls++;}
}
class Test {
 const string PatchId="mobile-event-lifecycle-isolated-test";
 static Test instance;Harmony harmony;object PreventLooting=new object();
 class Record{public string Kind="box";public bool Populated;}
 Record record=new Record();LootContainer own;
 Record Find(LootContainer box){return Object.ReferenceEquals(box,own)?record:null;}
 static int checks;static void Check(bool b,string text){checks++;if(!b)throw new Exception(text);}
 PRODUCTION_PREFIX
 void InstallPrelude(){PRODUCTION_PRELUDE
  harmony.Patch(AccessTools.Method(typeof(LootContainer),"SpawnLoot"),new HarmonyMethod(typeof(Test),"SpawnLootPrefix"));
 }
 static void Main(){
  instance=new Test();var p=instance;var target=AccessTools.Method(typeof(LootContainer),"SpawnLoot");var prefix=new HarmonyMethod(typeof(Test),"SpawnLootPrefix");
  p.own=new LootContainer();p.harmony=new Harmony(PatchId);
  try{
   // Witness the bug with the actual runtime and actual production prefix.
   p.harmony.Patch(target,prefix);p.harmony.Patch(target,prefix);
   Check(Harmony.GetPatchInfo(target).Prefixes.Count(x=>x.owner==PatchId)==2,"actual Harmony must retain duplicate registration for this witness");
   p.own.SpawnLoot();Check(p.record.Populated&&p.own.Calls==0,"duplicate production prefix must reproduce attempted=true empty first fill");
   p.harmony.UnpatchAll(PatchId);
   p.own=new LootContainer();p.record=new Record();
   // Dependency-loaded before server-initialized, then another dependency reload.
   p.InstallPrelude();p.InstallPrelude();p.InstallPrelude();
   Check(Harmony.GetPatchInfo(target).Prefixes.Count(x=>x.owner==PatchId)==1,"production install prelude must leave exactly one prefix");
   p.own.SpawnLoot();Check(p.own.Calls==1,"first native fill executes after repeated lifecycle installs");
   p.own.SpawnLoot();Check(p.own.Calls==1,"second fill still blocked rather than rerolled");
   var unrelated=new LootContainer();unrelated.SpawnLoot();unrelated.SpawnLoot();Check(unrelated.Calls==2,"unrelated native containers unchanged");
   p.InstallPrelude();p.own.SpawnLoot();Check(p.own.Calls==1,"dependency reload cannot refill a populated crate");
   p.own=new LootContainer();p.record=new Record();p.own.SpawnLoot();Check(p.own.Calls==1,"new crate fills normally after reload");
   Console.WriteLine("PASS: "+checks+" real Mono/Harmony checks using production Convoy prefix and install prelude; no live server calls.");
  }finally{p.harmony.UnpatchAll(PatchId);}
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mono-root', type=Path, default=Path('/tmp/rustserver-mono/root'),
                        help='Existing isolated Mono distribution root; nothing is downloaded')
    args = parser.parse_args()
    mono = args.mono_root / 'usr/bin/mono-sgen'
    mcs = args.mono_root / 'usr/lib/mono/4.5/mcs.exe'
    config = args.mono_root / 'etc/mono/config'
    harmony = ROOT / 'carbon/managed/lib/0Harmony.dll'
    for path in (mono, mcs, config, harmony):
        if not path.is_file():
            parser.error('Existing local dependency missing: ' + str(path))
    source = (ROOT / 'src/plugins/ConvoyEvent.cs').read_text()
    install = body(source, 'InstallPatches')
    begin = install.index('{', install.index('try')) + 1
    end = install.index('Patch(AccessTools.Method', begin)
    prelude = install[begin:end]
    # Fail before running if the actual source loses its lifecycle guard.
    if 'UnpatchAll(PatchId)' not in prelude:
        raise AssertionError('InstallPatches must remove this owner before installing its first patch')
    program = PROGRAM.replace('PRODUCTION_PREFIX', body(source, 'SpawnLootPrefix')).replace('PRODUCTION_PRELUDE', prelude)
    environment = dict(os.environ)
    environment['MONO_PATH'] = os.pathsep.join((str(args.mono_root / 'usr/lib/mono/4.5'), str(harmony.parent)))
    environment['LD_LIBRARY_PATH'] = str(args.mono_root / 'usr/lib') + os.pathsep + environment.get('LD_LIBRARY_PATH', '')
    run = [str(mono), '--config', str(config)]
    with tempfile.TemporaryDirectory(prefix='mobile-patch-lifecycle-') as directory:
        work = Path(directory)
        (work / 'Test.cs').write_text(program)
        executable = work / 'Test.exe'
        subprocess.run(run + [str(mcs), '-r:' + str(harmony), '-out:' + str(executable), str(work / 'Test.cs')], env=environment, check=True)
        subprocess.run(run + [str(executable)], env=environment, check=True)


if __name__ == '__main__':
    main()
