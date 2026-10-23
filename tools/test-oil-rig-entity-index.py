#!/usr/bin/env python3
"""Production rig ownership and exact entity-record queries, without a running server."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('members', ROOT / 'tools/test-zao-pills-rewards.py')
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)

CODE = r'''
using System;using System.IO;using System.Linq;using System.Collections;using System.Collections.Generic;using Newtonsoft.Json;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public static float Distance(Vector3 a,Vector3 b)=>MathF.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));}
class Transform{public Vector3 position;}
class Net{public Id ID=new();}class Id{public ulong Value;}
class BaseEntity{public Net net=new();public bool IsDestroyed;public string PrefabName="npc";public ulong OwnerID;public Transform transform=new();}
class HackableLockedCrate:BaseEntity{}
class HumanNPC:BaseEntity{public bool Dead;public bool IsDead()=>Dead;}
static class SaveRestore{public static string WipeId="world-a";}
class CountingList<T>:List<T>,IEnumerable<T>{public static int Visits;public new IEnumerator<T> GetEnumerator(){foreach(var item in (List<T>)this){Visits++;yield return item;}}IEnumerator<T> IEnumerable<T>.GetEnumerator()=>GetEnumerator();}
class Test{bool RuntimeCurrent=>true;
 State data=new();Dictionary<ulong,OwnedEntity> owned=new();LinkedList<OwnedEntity> ownedSweep=new();Dictionary<ulong,BaseEntity> world=new();Dictionary<string,Run> activeRuns=new();int Finds;
 BaseEntity Find(ulong id){Finds++;return world.TryGetValue(id,out var entity)?entity:null;}
 void DeferRunSave(Run r){} // Persistence boundary is tested in test-oil-rig-save-boundary.py.
 void SceneRecordAdded(Run r){}
 MEMBERS
 static int checks;static void Check(bool yes,string why){if(!yes)throw new Exception(why);checks++;}
 Run NewRun(string name="run",ulong token=7){var r=new Run{Id=name,MapId="world-a",Token=token,Origin=new Point(),Layout=new Layout(),Progress=new Progress{Phase=Phase.Finished}};data.Runs.Add(r);return r;}
 BaseEntity Entity(ulong id,string prefab="npc",ulong token=7){var e=new BaseEntity{PrefabName=prefab,OwnerID=token};e.net.ID.Value=id;world[id]=e;return e;}
 public static void Main(){var p=new Test();var r=p.NewRun();for(ulong id=1000;id<101000;id++)r.Entities.Add(new EntityRecord{Id=id,Prefab="retired",Kind="corpse",Position=new Point()});
 var npc=p.Entity(1);p.Record(r,npc,"npc");var corpse=p.Entity(2,"corpse");p.Record(r,corpse,"corpse");p.RestoreOwnedRecords();Check(p.owned.Count==2,"cold restoration indexes only exact surviving identities, excluding 100000 missing records");
 CountingList<EntityRecord>.Visits=0;p.Finds=0;var ordinary=p.Entity(999999,"ordinary",0);
 for(int i=0;i<10000;i++){if(p.Claim(ordinary)!=null||p.Claim(npc)!=r||p.Claim(corpse)!=r||!p.Enemy(r,npc)||p.Enemy(r,corpse))throw new Exception("lookup behavior");}
 Check(CountingList<EntityRecord>.Visits==0&&p.Finds==20000,"10000 ordinary and two owned hook queries never enumerate entity history; ordinary queries perform no native Find");
 var original=p.OwnedRecord(r,1);int count=r.Entities.Count;for(int i=0;i<10000;i++)if(p.Record(r,npc,"npc")!=original)throw new Exception("duplicate registration");
 Check(r.Entities.Count==count&&CountingList<EntityRecord>.Visits==0,"duplicate native registration reuses exact record without scanning or appending");
 Check(p.OwnedRecord(r,1,"plane")==null&&p.OwnedRecord(p.NewRun("foreign"),1)==null,"record query requires exact run reference and kind");
 npc.OwnerID=99;Check(p.Claim(npc)==null,"token replacement cannot inherit NPC protection");npc.OwnerID=7;npc.PrefabName="different";Check(p.Claim(npc)==null,"reused network ID with another prefab is rejected");npc.PrefabName="npc";npc.IsDestroyed=true;Check(p.Claim(npc)==null,"destroyed entity cannot remain a live claim");npc.IsDestroyed=false;
 r.MapId="world-b";Check(p.Claim(npc)==null,"other-map records cannot claim a native entity");r.MapId="world-a";
 var main=p.Entity(3,"native-main",0);p.Record(r,main,"main");Check(p.Claim(main)==r,"native main crate keeps native owner while matching recorded position");main.transform.position=new Vector3(2,0,0);Check(p.Claim(main)==null,"moved native main crate is rejected");main.transform.position=new Vector3();r.NativeReleased=true;Check(p.Claim(main)==null,"released native main crate loses event claim");r.NativeReleased=false;
 var replacement=p.NewRun("replacement",9);var newer=p.Entity(1,"npc",9);p.Record(replacement,newer,"npc");p.ForgetOwned(r,1);Check(p.Claim(newer)==replacement&&p.OwnedRecord(r,1)==null,"late cleanup from old run cannot remove ownership of replacement native ID");p.ForgetOwned(replacement,1);Check(p.Claim(newer)==null,"exact owner cleanup retires its record lookup");
 var saved=JsonConvert.SerializeObject(p.data);Check(!saved.Contains("OwnedEntity")&&!saved.Contains("EntityIndex"),"runtime ownership view adds no persistent copies or schema fields");p.data=JsonConvert.DeserializeObject<State>(saved);p.RestoreOwnedRecords();var restored=p.data.Runs.Single(x=>x.Id=="replacement");Check(p.Claim(newer)==restored&&p.OwnedRecord(replacement,1)==null,"cold reconstruction points to deserialized current run and record instances");
 p.ClearOwnedClaims();Check(p.Claim(newer)==null&&p.ownedSweep.Count==0,"unload clears exact ownership references");
 Console.WriteLine("PASS: "+checks+" production rig ownership/record/history/recovery/replacement checks beside 100000 entity records");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/OilRigWaves.cs').read_text()
    pieces = [source.split('// BEGIN PURE EVENT RULES')[1].split('\n', 1)[1].split('// END PURE EVENT RULES')[0]]
    pieces += [helper.member(source, 'private sealed class ' + n) for n in ('Point', 'Layout', 'EntityRecord', 'Run', 'State', 'OwnedEntity')]
    for name in ('Matching', 'Claim', 'OwnedRecord', 'RememberOwned', 'ForgetOwned', 'RestoreOwnedRecords', 'ClearOwnedClaims', 'Record', 'IndexSceneRecord', 'Enemy'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(helper.member(source, source[match.start():source.index('(', match.start()) + 1].strip()))
    program = CODE.replace(' MEMBERS', '\n'.join(pieces)).replace('public List<EntityRecord> Entities = new List<EntityRecord>();', 'public CountingList<EntityRecord> Entities = new CountingList<EntityRecord>();')
    with tempfile.TemporaryDirectory(prefix='rig-entity-index-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(program)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
