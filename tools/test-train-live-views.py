#!/usr/bin/env python3
"""Production train views, dependency caches and combat maintenance enumeration; no runtime load."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('train_files', ROOT / 'tools/test-train-persistence.py')
train = importlib.util.module_from_spec(spec)
spec.loader.exec_module(train)
TYPES = r'''
class Plugin{public bool IsLoaded=true;public string Name;public virtual object Call(string name)=>null;}
class CombatStub:Plugin{public int Version=1,VersionCalls,OwnedCalls;public bool Ready=true;public string[] Owned;public override object Call(string name){if(name=="IsReady")return Ready;if(name=="MaintenanceIndexVersion"){VersionCalls++;return Version;}if(name=="GetOwnedEventIds"){OwnedCalls++;return Owned;}return null;}}
class LootStub:Plugin{public static bool Initialized=true;}class MissingLoot:Plugin{}
static class AccessTools{public static int Searches;public static System.Reflection.FieldInfo Field(Type t,string name){Searches++;return t.GetField(name,System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.FlattenHierarchy);}}
class GuardedDictionary<K,V>:Dictionary<K,V>{public static bool Full=true;public new ValueCollection Values{get{if(!Full)throw new Exception("full entity history access");return base.Values;}}}
class GuardedSet<T>:HashSet<T>,IEnumerable<T>{public static bool Full=true;public new IEnumerator<T> GetEnumerator(){if(!Full)throw new Exception("full event history access");return base.GetEnumerator();}IEnumerator<T> IEnumerable<T>.GetEnumerator()=>GetEnumerator();}
class CombatMaintenance{
 public Dictionary<string,HashSet<ulong>> eventEntityIds=new();public Dictionary<string,object> events=new(),eventNpcs=new(),cleanupPlans=new();
 COMBAT_METHODS
 public string[] Snapshot()=>GetOwnedEventIds();public int Protocol=>MaintenanceIndexVersion();
}
'''
TESTS = r'''
 Plugin TruePVE=new(),PreventLooting=new(),BetterLoot=new LootStub();Plugin maintenanceComponent,lootComponent;bool maintenanceSupported;System.Reflection.FieldInfo lootInitializedField;
 private sealed class RecordJournal{}
 static int checks;static void Check(bool yes,string why){if(!yes)throw new Exception(why);checks++;}
 Claim C(ulong id,string ev="current",Kind kind=Kind.Npc)=>new Claim{Id=id,Token=7,EventId=ev,Kind=kind,Prefab="npc"};
 public static void Main(){var p=new Test{ledger=new Ledger{Current=new Session{Id="current"}},MobileEventCombat=new CombatStub(),healthy=true,patched=true};
 for(ulong id=1000;id<101000;id++){p.TrackTrainClaim(p.C(id,"history-"+id));p.ledger.EventIds.Add("history-"+id);}p.ledger.EventIds.Add("live-owned");p.TrackTrainClaim(p.C(1));p.TrackTrainClaim(p.C(2,"current",Kind.Corpse));p.TrackTrainClaim(p.C(3,"old-bag",Kind.Bag));GuardedDictionary<ulong,Claim>.Full=GuardedSet<string>.Full=false;
 for(int i=0;i<10000;i++)if(p.TrainClaims("current").Count()!=2||p.TrainClaims("none").Any())throw new Exception("scope");Check(true,"10000 current-event queries never enumerate 100000 entity or event history entries");Check(p.trainBodies.SetEquals(new ulong[]{2,3}),"body maintenance view excludes all old NPC and vehicle history");
 var previous=p.ledger.Entities[2];var replacement=p.C(2,"replacement",Kind.Turret);p.TrackTrainClaim(replacement);p.RemoveTrainClaim(2,previous);Check(p.TrainClaims("current").Count()==1&&p.TrainClaims("replacement").Single()==replacement&&!p.trainBodies.Contains(2),"replacement moves event and body views while stale deletion is ignored");p.RemoveTrainClaim(2,replacement);Check(!p.trainEventClaims.ContainsKey("replacement"),"last removal retires empty event bucket");
 p.MobileEventCombat.Owned=new[]{"live-owned","old-bag","foreign","current","current",null};var ids=p.TrainMaintenanceEvents();Check(ids.ToHashSet().SetEquals(new[]{"live-owned","old-bag","current"})&&p.MobileEventCombat.OwnedCalls==1,"maintenance queries live component once then checks original event/record/current ownership without scanning history");
 p.MobileEventCombat.Owned=Array.Empty<string>();Check(p.TrainMaintenanceEvents().Length==0,"empty companion ownership performs no historical cleanup calls");p.MobileEventCombat.IsLoaded=false;int calls=p.MobileEventCombat.OwnedCalls;Check(p.TrainMaintenanceEvents().Length==0&&p.MobileEventCombat.OwnedCalls==calls,"unloaded companion does not trigger historical fallback or null calls");p.MobileEventCombat.IsLoaded=true;
 for(int i=0;i<1000;i++)if(!p.CoreReady())throw new Exception("ready");Check(p.MobileEventCombat.VersionCalls==1&&AccessTools.Searches==1,"1000 readiness probes resolve maintenance protocol and loot field once while checking live health");LootStub.Initialized=false;Check(!p.CoreReady()&&AccessTools.Searches==1,"cached reflection still observes current initialized flag");LootStub.Initialized=true;p.BetterLoot=new MissingLoot();Check(!p.CoreReady()&&AccessTools.Searches==2,"replacement loot component with missing field is rejected");for(int i=0;i<100;i++)p.CoreReady();Check(AccessTools.Searches==2,"missing-field cache does not repeat reflection on every combat hook");p.BetterLoot=new LootStub();Check(p.CoreReady()&&AccessTools.Searches==3,"new valid loot instance refreshes cached field");
 p.MobileEventCombat=new CombatStub{Version=0};Check(!p.CoreReady()&&p.MobileEventCombat.VersionCalls==1,"older combat component cannot open a new train run");p.MobileEventCombat=new CombatStub{Version=1,Owned=new[]{"current"}};Check(p.CoreReady()&&p.MobileEventCombat.VersionCalls==1,"component replacement refreshes protocol once");p.maintenanceComponent=null;p.maintenanceSupported=false;p.CoreReady();Check(p.MobileEventCombat.VersionCalls==2,"explicit reload invalidation supports a reused plugin reference");
 GuardedSet<string>.Full=true;p.MobileEventCombat.Owned=null;var legacy=p.TrainMaintenanceEvents();Check(legacy.Contains("history-1000")&&legacy.Contains("old-bag"),"older loaded component retains original maintenance scope during an upgrade");GuardedSet<string>.Full=false;
 GuardedDictionary<ulong,Claim>.Full=true;GuardedSet<string>.Full=true;p.ledger=JsonConvert.DeserializeObject<Ledger>(JsonConvert.SerializeObject(p.ledger));p.RebuildTrainViews();GuardedDictionary<ulong,Claim>.Full=GuardedSet<string>.Full=false;Check(p.TrainClaims("current").Single().Id==1&&p.trainBodies.SetEquals(new ulong[]{3}),"cold reconstruction uses restored record instances and exact body kinds");
 var combat=new CombatMaintenance();combat.eventEntityIds["reward-only"]=new(){1};combat.events["active"]=new();combat.eventNpcs["npc-only"]=new();combat.eventNpcs["active"]=new();var snapshot=combat.Snapshot();Check(combat.Protocol==1&&snapshot.ToHashSet().SetEquals(new[]{"reward-only","active","npc-only"}),"production component API includes retained rewards, active empty events and NPC-only sources once");combat.events.Clear();combat.eventNpcs.Clear();combat.eventEntityIds.Clear();Check(snapshot.Length==3&&combat.Snapshot().Length==0,"maintenance API returns independent immutable-in-time IDs rather than mutable dictionaries");
 combat.cleanupPlans["pending-only"]=new();Check(combat.Snapshot().SequenceEqual(new[]{"pending-only"}),"pending cleanup remains visible even after its last physical record retired");combat.cleanupPlans.Clear();
 Console.WriteLine("PASS: "+checks+" production train live-view/maintenance/dependency-cache/reload checks beside 100000 historical records and event IDs");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/ArmoredTrainEvent.cs').read_text()
    combat = (ROOT / 'src/plugins/MobileEventCombat.cs').read_text()
    prefix = train.CODE.split(' static int checks;')[0]
    prefix = prefix.replace('class CombatStub{public bool IsLoaded=true;public object Call(string method)=>null;}CombatStub MobileEventCombat;', 'CombatStub MobileEventCombat;')
    prefix = prefix.replace('class Test{', TYPES + '\nclass Test{', 1)
    pieces = [source.split('// BEGIN TRAIN PURE RULES')[1].split('\n', 1)[1].split('// END TRAIN PURE RULES')[0]]
    pieces += [train.helper.member(source, 'private sealed class ' + name) for name in ('Claim', 'Ledger', 'TrainLocalJson', 'DeckWork')]
    pieces.append('private enum Kind' + source.split('private enum Kind', 1)[1].split('\n', 1)[0])
    pieces.append(source.split('// BEGIN TRAIN EVENT VIEWS')[1].split('\n', 1)[1].split('// END TRAIN EVENT VIEWS')[0])
    for name in ('MarkTrainClaim', 'RemoveTrainClaim', 'FiniteTrain', 'CoreReady', 'MaintenanceReady', 'LootReady'):
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(train.helper.member(source, source[match.start():source.index('(', match.start()) + 1].strip()))
    methods = train.helper.member(combat, 'private int MaintenanceIndexVersion(') + train.helper.member(combat, 'private string[] GetOwnedEventIds(')
    program = (prefix + TESTS).replace(' MEMBERS', '\n'.join(pieces)).replace(' COMBAT_METHODS', methods)
    program = program.replace('public Dictionary<ulong, Claim> Entities = new Dictionary<ulong, Claim>();', 'public GuardedDictionary<ulong, Claim> Entities = new GuardedDictionary<ulong, Claim>();').replace('public HashSet<string> EventIds = new HashSet<string>();', 'public GuardedSet<string> EventIds = new GuardedSet<string>();')
    assert 'maintenanceComponent = null' in train.helper.member(source, 'private void OnPluginLoaded(')
    assert 'lootInitializedField = null' in train.helper.member(source, 'private void OnPluginUnloaded(')
    with tempfile.TemporaryDirectory(prefix='train-live-views-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(program)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work / 'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414;0169</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
