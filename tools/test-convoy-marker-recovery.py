#!/usr/bin/env python3
"""Run actual Convoy marker recovery handlers with isolated entity/storage doubles.

Use --source for a review candidate before the owning worker applies its patch.
This never loads a plugin or contacts the server.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def member(source, name):
    match = re.search(r'        private (?:bool|void|string\[\]) ' + name + r'\(', source)
    if not match:
        raise AssertionError('Missing production handler: ' + name)
    opening = source.index('{', match.end())
    arrow = source.find('=>', match.end(), opening)
    if arrow >= 0:
        return source[match.start():source.index(';', arrow) + 1]
    depth = 0
    for end in range(opening, len(source)):
        depth += (source[end] == '{') - (source[end] == '}')
        if depth == 0:
            return source[match.start():end + 1]
    raise AssertionError(name)


PROGRAM = r'''
using System;using System.Linq;using System.Collections.Generic;
struct Vector3{public float x;public Vector3(float v){x=v;}}
class Transform{public Vector3 position;}
class NetId{public ulong Value;}
class Net{public NetId ID=new();}
struct Color{public int Value;public static Color yellow=new(){Value=1},black=new(){Value=2};}
class BaseEntity{public Net net=new();public ulong OwnerID;public string PrefabName;public bool IsDestroyed,FailUpdate;public int Kills,Updates;public Transform transform=new();public void Kill(){Kills++;IsDestroyed=true;}public void SendNetworkUpdate(){Updates++;if(FailUpdate)throw new Exception("injected send error");}}
class VendingMachineMapMarker:BaseEntity{public string markerShopName;}
class MapMarkerGenericRadius:BaseEntity{public float radius,alpha;public Color color1,color2;public int RadiusUpdates;public void SendUpdate(){RadiusUpdates++;}}
class GuardedDictionary<K,V>:Dictionary<K,V>,IEnumerable<KeyValuePair<K,V>>{public bool Full=true;public new KeyCollection Keys{get{if(!Full)throw new Exception("full history keys");return base.Keys;}}public new ValueCollection Values{get{if(!Full)throw new Exception("full history values");return base.Values;}}public new IEnumerator<KeyValuePair<K,V>> GetEnumerator(){if(!Full)throw new Exception("full history enumeration");return base.GetEnumerator();}IEnumerator<KeyValuePair<K,V>> IEnumerable<KeyValuePair<K,V>>.GetEnumerator()=>GetEnumerator();}
class Plugin{public bool IsLoaded=true;public string Name;public virtual object Call(string name)=>null;}
class CombatStub:Plugin{public bool Ready=true;public string[] Owned;public int Queries;public override object Call(string name){if(name=="IsReady")return Ready;if(name=="GetOwnedEventIds"){Queries++;return Owned;}return null;}}
class LootStub:Plugin{public static bool Initialized=true;}class MissingLoot:Plugin{}class InstanceLoot:Plugin{public bool Initialized=true;}
static class AccessTools{public static int Searches;public static System.Reflection.FieldInfo Field(Type type,string name){Searches++;return type.GetField(name,System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.FlattenHierarchy);}}
class Test{
 Plugin TruePVE=new(),PreventLooting=new(),BetterLoot=new LootStub(),lootComponent;CombatStub MobileEventCombat=new();System.Reflection.FieldInfo lootInitializedField;bool patched=true;
 enum Phase{Preparing,Patrol,Returning,Battle,Settling,Looting}
 class Run{public string Id="event-a";public Phase Phase=Phase.Battle;public int ExpectedNpcs=8;public HashSet<ulong> Defeated=new(){7};public double LootUntil=300;}
 class Tier{public string Name="普通";}
 class Record{public string Event="event-a",Kind,Prefab;public ulong Id,Token=99;}
 class Ledger{public GuardedDictionary<ulong,Record> Entities=new();public GuardedDictionary<string,double> CombatEvents=new();}
 Run Current=new();Tier CurrentTier=new();Ledger ledger=new();Dictionary<ulong,BaseEntity> live=new();
 bool healthy=true,boardingRecovery,FailSave,TransitActive;double Now=100,nextMarkerRecovery,nextMarkerWarning;Vector3 center=new(20);int Warnings,Attempts,Finds;Dictionary<ulong,Record> dirtyRecords=new();ulong serial=100;HashSet<string> FailSpawns=new();
 const string NameMarkerPrefab="assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab";
 const string RadiusMarkerPrefab="assets/prefabs/tools/map/genericradiusmarker.prefab";
 BaseEntity Entity(ulong id){Finds++;return live.TryGetValue(id,out var e)?e:null;}
 void PrintWarning(string m){Warnings++;}
 bool Save(){if(FailSave)healthy=false;return healthy;}
 void MarkConvoyRecord(Record record){}
 BaseEntity Spawn(string prefab,Vector3 position,string kind){Attempts++;if(FailSpawns.Contains(prefab))throw new Exception("injected spawn error");return Add(prefab);}
 BaseEntity Add(string prefab){BaseEntity e=prefab==NameMarkerPrefab?new VendingMachineMapMarker():new MapMarkerGenericRadius();e.PrefabName=prefab;e.OwnerID=99;e.net.ID.Value=++serial;live[serial]=e;TrackConvoyRecord(new Record{Id=serial,Kind="marker",Prefab=prefab});return e;}
 PRODUCTION_HANDLERS
 static int checks;static void Check(bool v,string m){checks++;if(!v)throw new Exception(m);}
 static void Main(){
  var p=new Test();var run=p.Current;var guard=new BaseEntity();var loot=new BaseEntity();p.live[1]=guard;p.live[2]=loot;p.ledger.Entities[1]=new Record{Kind="npc"};p.ledger.Entities[2]=new Record{Kind="box"};
  p.UpdateMarkers();Check(p.Attempts==2&&p.ledger.Entities.Count==4,"initially missing both markers created only");
  Check(ReferenceEquals(run,p.Current)&&p.Current.Phase==Phase.Battle&&p.Current.Defeated.SetEquals(new ulong[]{7})&&ReferenceEquals(p.live[1],guard)&&ReferenceEquals(p.live[2],loot),"phase enemy progress and cargo identities untouched");
  p.UpdateMarkers();Check(p.Attempts==2,"healthy markers never duplicated");
  var name=p.live.Values.OfType<VendingMachineMapMarker>().Single();var circle=p.live.Values.OfType<MapMarkerGenericRadius>().Single();name.IsDestroyed=true;
  p.Now=104;p.UpdateMarkers();Check(p.Attempts==2&&!p.ledger.Entities.ContainsKey(name.net.ID.Value),"stale marker record removed but recreation respects five seconds");
  p.Now=105;p.UpdateMarkers();Check(p.Attempts==3&&ReferenceEquals(p.live[circle.net.ID.Value],circle),"only missing type recreated");
  Check(p.live.Values.OfType<VendingMachineMapMarker>().Single().markerShopName.Contains("装甲车队")&&circle.transform.position.x==20,"replacement still renders current name and location");
  p.Now=110;circle.OwnerID=123;circle.transform.position=new Vector3(999);p.UpdateMarkers();
  Check(!p.live.ContainsKey(circle.net.ID.Value)&&!p.ledger.Entities.ContainsKey(circle.net.ID.Value)&&circle.Kills==0&&circle.transform.position.x==999,"foreign identity detached without killing or moving it");
  Check(p.Attempts==4,"foreign circle replaced with own type once");
  var other=new BaseEntity{OwnerID=99,PrefabName=NameMarkerPrefab};other.net.ID.Value=777;p.live[777]=other;p.ledger.Entities[777]=new Record{Event="different-event",Kind="marker",Prefab=NameMarkerPrefab};
  p.Now=115;p.UpdateMarkers();Check(p.live[777]==other&&other.Kills==0&&other.Updates==0,"other event marker untouched");
  var n=p.live.Values.OfType<VendingMachineMapMarker>().Single();n.FailUpdate=true;p.center=new Vector3(21);p.Now=120;p.UpdateMarkers();Check(p.Current==run&&p.Current.Phase==Phase.Battle&&p.Warnings==1,"send failure warns without escaping handler or ending combat");
  p.Now=121;p.UpdateMarkers();Check(p.Warnings==1,"update warnings rate limited");
  p=new Test();p.FailSpawns.Add(NameMarkerPrefab);p.UpdateMarkers();Check(p.Attempts==2&&p.live.Values.OfType<MapMarkerGenericRadius>().Count()==1,"one creation failure does not prevent other marker");
  p.Now=101;p.UpdateMarkers();Check(p.Attempts==2&&p.Warnings==1,"rapid callbacks do not hammer failed spawn");
  p.Now=105;p.UpdateMarkers();Check(p.Attempts==3&&p.Warnings==1,"five-second retry only missing marker with warning cooldown");
  p.FailSpawns.Clear();p.Now=110;p.UpdateMarkers();Check(p.Attempts==4&&p.live.Values.OfType<VendingMachineMapMarker>().Count()==1&&p.Current.Phase==Phase.Battle,"transient prefab error recovers without recreating event");
  var bad=p.live.Values.OfType<VendingMachineMapMarker>().Single();bad.PrefabName="foreign-prefab";p.Now=115;p.UpdateMarkers();Check(bad.Kills==0&&!p.live.ContainsKey(bad.net.ID.Value),"prefab identity mismatch also detached only");
  var wrongNet=p.live.Values.OfType<MapMarkerGenericRadius>().Single();ulong oldId=wrongNet.net.ID.Value;wrongNet.net.ID.Value=888;p.Now=120;p.UpdateMarkers();Check(!p.live.ContainsKey(oldId)&&wrongNet.Kills==0,"network identity mismatch cannot delete reused entity");
  p=new Test();var stale=p.Add(NameMarkerPrefab);stale.IsDestroyed=true;p.FailSave=true;p.UpdateMarkers();Check(!p.healthy&&p.Attempts==0&&p.Current!=null,"storage fault preserved for Tick fail-closed, no spawning after bad save");
  p=new Test();p.Current=null;p.UpdateMarkers();Check(p.Attempts==0,"no event no marker resurrection");
  p=new Test();p.Current.Phase=Phase.Patrol;p.TransitActive=true;p.UpdateMarkers();
  Check(p.live.Values.OfType<VendingMachineMapMarker>().Single().markerShopName.Contains("首击认领"),"retired obstacle transit state cannot block patrol claim marker");
  p.TransitActive=false;p.UpdateMarkers();Check(p.live.Values.OfType<VendingMachineMapMarker>().Single().markerShopName.Contains("首击认领"),"patrol claim marker remains stable without replacing entities");
  p=new Test();for(ulong i=1000;i<101000;i++)p.TrackConvoyRecord(new Record{Id=i,Event="history-"+i,Kind=i%2==0?"corpse":"npc"});p.TrackConvoyRecord(new Record{Id=1,Kind="npc"});p.ledger.Entities.Full=false;p.UpdateMarkers();name=p.live.Values.OfType<VendingMachineMapMarker>().Single();circle=p.live.Values.OfType<MapMarkerGenericRadius>().Single();int updates=name.Updates+circle.Updates,radial=circle.RadiusUpdates;p.Finds=0;
  for(int i=0;i<10000;i++){p.UpdateMarkers();if(p.ConvoyRecords("event-a").Count()!=3||p.ConvoyRecords("missing").Any())throw new Exception("scope");}
  Check(p.Finds==40000&&p.Attempts==2&&name.Updates+circle.Updates==updates&&circle.RadiusUpdates==radial,"10000 actual marker refreshes and event queries beside 100000 historical records perform only two current-marker checks per loop and zero duplicate network messages");
  Check(p.convoyBodies.Count==50000&&p.ConvoyBodyRecords().Count()==50000,"maintenance body index excludes all NPC and marker history");
  Check(circle.radius==.25f&&circle.alpha==.65f&&circle.color1.Equals(Color.yellow)&&circle.color2.Equals(Color.black),"radius, opacity and colors preserve original marker appearance");
  p.center=new Vector3(20.001f);p.UpdateMarkers();Check(name.Updates+circle.Updates==updates+2&&circle.RadiusUpdates==radial+1,"small actual position changes update both marker types with original radius protocol");updates=name.Updates+circle.Updates;
  p.Current.Defeated.Add(8);p.UpdateMarkers();Check(name.Updates+circle.Updates==updates+1&&name.markerShopName.Contains("剩余6人"),"progress change updates only marker name and preserves visible text");
  name.FailUpdate=true;p.center=new Vector3(22);p.Now=110;p.UpdateMarkers();Check(p.pendingMarkerUpdates.SetEquals(new[]{name.net.ID.Value}),"failed network send remains pending after native position/text values change");int failedAttempts=name.Updates;name.FailUpdate=false;p.UpdateMarkers();Check(name.Updates==failedAttempts+1&&p.pendingMarkerUpdates.Count==0,"unchanged native fields still retry a failed send once, then retire pending state");p.UpdateMarkers();Check(name.Updates==failedAttempts+1,"successful retry is not resent");
  var old=new Record{Id=2,Event="event-a",Kind="corpse"};p.TrackConvoyRecord(old);var newer=new Record{Id=2,Event="replacement",Kind="marker"};p.pendingMarkerUpdates.Add(2);p.TrackConvoyRecord(newer);p.RemoveConvoyRecord(2,old);Check(p.ConvoyRecords("replacement").Single().Value==newer&&!p.convoyBodies.Contains(2)&&!p.pendingMarkerUpdates.Contains(2),"same-ID replacement moves views, clears old pending network work and ignores stale deletion");p.RemoveConvoyRecord(2,newer);Check(!p.convoyEventRecords.ContainsKey("replacement"),"last exact deletion retires empty event bucket");
  var staleView=new Record{Id=3,Kind="npc"};p.TrackConvoyRecord(staleView);p.ledger.Entities[3]=new Record{Id=3,Event="foreign",Kind="npc"};Check(!p.ConvoyRecords("event-a").Any(x=>x.Key==3),"final event identity check rejects stale view entries");p.ledger.Entities.Remove(3);
  p.ledger.Entities.Full=true;p.RebuildConvoyViews();p.ledger.Entities.Full=false;Check(p.ConvoyRecords("event-a").Count()==3&&p.convoyBodies.Count==50000&&p.pendingMarkerUpdates.Count==0,"cold rebuild uses current records and exact body kinds, clears transient send state");
  p.ledger.CombatEvents["owned-history"]=1;p.ledger.CombatEvents.Full=false;p.MobileEventCombat.Owned=new[]{"owned-history","history-1000","event-a","foreign","event-a",null};var maintenance=p.ConvoyMaintenanceEvents();Check(maintenance.ToHashSet().SetEquals(new[]{"owned-history","history-1000","event-a"})&&p.MobileEventCombat.Queries==1,"maintenance queries component once and filters by exact original event/record/current ownership without historical enumeration");
  p.MobileEventCombat.Owned=Array.Empty<string>();Check(p.ConvoyMaintenanceEvents().Length==0,"empty companion ownership does not call historical events");p.MobileEventCombat.IsLoaded=false;int queries=p.MobileEventCombat.Queries;Check(p.ConvoyMaintenanceEvents().Length==0&&p.MobileEventCombat.Queries==queries,"unloaded companion performs no calls or historical fallback");p.MobileEventCombat.IsLoaded=true;
  p.ledger.CombatEvents.Full=true;p.MobileEventCombat.Owned=null;Check(p.ConvoyMaintenanceEvents().SequenceEqual(new[]{"owned-history"}),"older loaded component retains original historical scope");p.ledger.CombatEvents.Full=false;
  for(int i=0;i<1000;i++)if(!p.CoreReady())throw new Exception("dependency");Check(AccessTools.Searches==1,"1000 live readiness probes find BetterLoot field once");LootStub.Initialized=false;Check(!p.CoreReady()&&AccessTools.Searches==1,"cached field observes initialization changes");LootStub.Initialized=true;p.BetterLoot=new MissingLoot();Check(!p.CoreReady()&&AccessTools.Searches==2,"new component without field fails closed");for(int i=0;i<100;i++)p.CoreReady();Check(AccessTools.Searches==2,"missing field result is cached");p.BetterLoot=new InstanceLoot();Check(!p.CoreReady(),"wrong instance field cannot satisfy expected static initialization contract");p.BetterLoot=new LootStub();Check(p.CoreReady()&&AccessTools.Searches==4,"new valid component refreshes cached field");p.lootComponent=null;p.lootInitializedField=null;p.CoreReady();Check(AccessTools.Searches==5,"explicit lifecycle invalidation also supports reused component references");p.BetterLoot.IsLoaded=false;Check(!p.CoreReady()&&AccessTools.Searches==5,"unloaded loot component cannot reuse healthy cached value");p.BetterLoot.IsLoaded=true;p.MobileEventCombat.Ready=false;Check(!p.CoreReady(),"combat health remains live despite metadata caching");
  p.convoyEventRecords.Clear();p.convoyBodies.Clear();p.pendingMarkerUpdates.Clear();Check(!p.ConvoyRecords("event-a").Any()&&p.convoyBodies.Count==0,"unload release leaves no historical references in views");
  Console.WriteLine("PASS: "+checks+" production marker recovery/view/scale/network handler checks; no runtime plugin load.");
 }
}
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    parser.add_argument('--source', type=Path, default=ROOT / 'src/plugins/ConvoyEvent.cs')
    args = parser.parse_args()
    source = args.source.read_text()
    # Direct initial Spawn calls would still make one marker failure fatal during StartRun.
    initial = source[:source.index('private void UpdateMarkers()')]
    for prefab in ('assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab', 'assets/prefabs/tools/map/genericradiusmarker.prefab'):
        if 'Spawn("' + prefab + '", center, "marker")' in initial:
            raise AssertionError('Initial marker creation must use the recovery handler')
    views = source.split('// BEGIN CONVOY EVENT VIEWS')[1].split('\n', 1)[1].split('// END CONVOY EVENT VIEWS')[0]
    assert 'lootInitializedField = null' in source.split('private void OnPluginLoaded(', 1)[1].split('private void Unload(', 1)[0]
    assert 'lootInitializedField = null' in source.split('private void OnPluginUnloaded(', 1)[1].split('// Read-only', 1)[0]
    code = PROGRAM.replace('PRODUCTION_HANDLERS', views + '\n' + '\n'.join(member(source, m) for m in ('RemoveConvoyRecord', 'ValidMarker', 'MarkerWarning', 'UpdateMarkers', 'CoreReady', 'LootReady', 'ConvoyMaintenanceEvents')))
    with tempfile.TemporaryDirectory(prefix='convoy-marker-test-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(code)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><NoWarn>0649</NoWarn></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
