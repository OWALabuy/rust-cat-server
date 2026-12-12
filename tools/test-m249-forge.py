#!/usr/bin/env python3
"""Compile actual M249Forge against installed server DLLs; run separate pure-file production checks. No deployment."""
import argparse,subprocess,tempfile,xml.etree.ElementTree as ET
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
def project(work,source,exe=False,full=True):
 (work/'Program.cs').write_text(source)
 (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
 root=ET.Element('Project',Sdk='Microsoft.NET.Sdk');p=ET.SubElement(root,'PropertyGroup')
 for k,v in {'TargetFramework':'net8.0','OutputType':'Exe' if exe else 'Library','NoWarn':'1701;1702;3277;0649;0169;0436','Nullable':'disable','ImplicitUsings':'disable','EnableDefaultCompileItems':'true'}.items():ET.SubElement(p,k).text=v
 refs={}
 for directory in (ROOT/'RustDedicated_Data/Managed',ROOT/'carbon/managed'):
  for path in sorted(directory.rglob('*.dll')):
   if path.stem in ('mscorlib','netstandard','SQLite.Interop') or path.stem.startswith('System'):continue
   if full or path.stem=='Newtonsoft.Json':refs.setdefault(path.stem,path)
 items=ET.SubElement(root,'ItemGroup')
 for name,path in refs.items():r=ET.SubElement(items,'Reference',Include=name);ET.SubElement(r,'HintPath').text=str(path)
 target=work/'Test.csproj';ET.ElementTree(root).write(target,encoding='unicode');return target

def member(source,marker):
 start=source.index(marker);opening=source.index('{',start);depth=1;end=opening+1
 while depth:
  depth+=(source[end]=='{')-(source[end]=='}');end+=1
 return source[start:end]+'\n'

def core_program():
 source=(ROOT/'src/plugins/M249Forge.cs').read_text()
 parts=[member(source,'private sealed class '+n) for n in ('Recipe','RecipeTable','Gun','Input','Plan','Progress','SkinRecord','Header','ForgeStore')]
 parts.append((ROOT/'src/shared/RecordJournal.cs').read_text())
 fixture=(ROOT/'tools/fixtures/m249-forge-core.cs').read_text()
 return 'using System;using System.Globalization;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text;using System.Security.Cryptography;using Newtonsoft.Json;using Newtonsoft.Json.Linq;\nclass Cases {const string Marker="m249forge:1:";\n'+'\n'.join(parts)+fixture+'\n}'

def game_program():
 source=(ROOT/'src/plugins/M249Forge.cs').read_text()
 classes=('BenchUi','Settings','View','Binding','Job','Shot','DamageStamp','ServerShot','Recipe','RecipeTable','Gun','Input','Plan','Progress','SkinRecord','Header','ForgeStore','SimStack')
 parts=[member(source,'private sealed class '+n) for n in classes]
 parts.append(member(source,'private struct ShotKey'))
 methods=('Available','IsDependency','ResetDependencyPatches','RemoveDependencyProvider','SuspendDependency','QueueDependencyRecovery','RecoverDependencies','PollDependencies','OnPluginLoaded','OnPluginUnloaded','AttachWorkbench','WorkbenchOpenPostfix','WorkbenchTechPostfix','CompleteEntry','HandleLootEnd','UiLayer','OnLootEntity','BenchReach','CopyGun','Dependencies','IsM2','Marked','Ordinary','Owned','Live','Inventory','Bind','Review','BenchAccess','Balance','WalletSnapshotWithinBudget','Payload','StartUpgrade','PlanCurrent','ReturnSpace','ScheduleWork','ContinueWork','Give','Finish','CancelBeforePayment','Release','Fail','Locked','FiredPrefix','FiredPostfix','ServerShotPostfix','ExpireShots','DamagePrefix','ClearHitPrefix','CopyHitPostfix')
 import re
 for name in methods:
  match=re.search(r'^        private (?:static )?[^()\n{};=]+ '+name+r'\(',source,re.M)
  if not match:raise ValueError(name)
  start=match.start();opening=source.find('{',start);arrow=source.find('=>',start)
  if start<arrow<opening:parts.append(source[start:source.index(';',arrow)+1])
  else:parts.append(member(source,source[start:source.index('(',start)]))
 for name in ('RecordJournal','RewardFrameBudget','AccountSnapshot'):parts.append((ROOT/f'src/shared/{name}.cs').read_text())
 return (ROOT/'tools/fixtures/m249-forge-game.cs').read_text().replace('// PRODUCTION MEMBERS','\n'.join(parts))

def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');p.add_argument('--compile-only',action='store_true');p.add_argument('--core-only',action='store_true');a=p.parse_args()
 subprocess.run(['python3',str(ROOT/'tools/sync-m249-forge.py'),'--check'],check=True)
 if not a.core_only:
  death=(ROOT/'carbon/plugins/RestoreUponDeath.cs').read_text()
  bags=(ROOT/'carbon/plugins/Backpacks.cs').read_text()
  assert 'public static Item CreateItem(ItemData itemData)' in death and 'item.text = itemData.text;' in death
  assert 'public Item ToItem(float foodSpoilingMultiplier, int amount = -1)' in bags and 'item.text = Text;' in bags and 'Text = item.text;' in bags
  print('PASS: installed restoration source signatures/text retention inspected (not a runtime compatibility test)')
  with tempfile.TemporaryDirectory(prefix='m249-native-build-') as tmp:
   work=Path(tmp);target=project(work,(ROOT/'src/plugins/M249Forge.cs').read_text())
   subprocess.run([a.dotnet,'build',str(target),'--verbosity','quiet','/clp:ErrorsOnly;Summary'],check=True)
  print('PASS: actual M249Forge source compiles against installed Rust/Carbon DLLs; no server load')
  with tempfile.TemporaryDirectory(prefix='m249-native-contracts-') as tmp:
   work=Path(tmp);target=project(work,(ROOT/'tools/fixtures/m249-forge-native.cs').read_text(),True)
   subprocess.run([a.dotnet,'build',str(target),'--verbosity','quiet','/clp:ErrorsOnly;Summary'],check=True)
   subprocess.run([a.dotnet,str(work/'bin/Debug/net8.0/Test.dll'),str(ROOT/'RustDedicated_Data/Managed/Assembly-CSharp.dll')],check=True)

 if not a.compile_only:
  for name,program in (('core',core_program()),('game',game_program())):
   with tempfile.TemporaryDirectory(prefix=f'm249-{name}-checks-') as tmp:
    work=Path(tmp);target=project(work,program,True,False)
    subprocess.run([a.dotnet,'build',str(target),'--verbosity','quiet','/clp:ErrorsOnly;Summary'],check=True)
    subprocess.run([a.dotnet,str(work/'bin/Debug/net8.0/Test.dll'),str(work/'data'),str(ROOT/'config-templates/m249-forge/recipes.csv')],check=True)

if __name__=='__main__':main()
