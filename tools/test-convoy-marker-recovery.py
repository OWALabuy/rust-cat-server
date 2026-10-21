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
    match = re.search(r'        private (?:bool|void) ' + name + r'\(', source)
    if not match:
        raise AssertionError('Missing production handler: ' + name)
    opening = source.index('{', match.end())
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
class Color{public static Color yellow=new(),black=new();}
class BaseEntity{public Net net=new();public ulong OwnerID;public string PrefabName;public bool IsDestroyed,FailUpdate;public int Kills,Updates;public Transform transform=new();public void Kill(){Kills++;IsDestroyed=true;}public void SendNetworkUpdate(){Updates++;if(FailUpdate)throw new Exception("injected send error");}}
class VendingMachineMapMarker:BaseEntity{public string markerShopName;}
class MapMarkerGenericRadius:BaseEntity{public float radius,alpha;public Color color1,color2;public void SendUpdate(){}}
class Test{
 enum Phase{Preparing,Patrol,Returning,Battle,Settling,Looting}
 class Run{public string Id="event-a";public Phase Phase=Phase.Battle;public int ExpectedNpcs=8;public HashSet<ulong> Defeated=new(){7};public double LootUntil=300;}
 class Tier{public string Name="普通";}
 class Record{public string Event="event-a",Kind,Prefab;public ulong Token=99;}
 class Ledger{public Dictionary<ulong,Record> Entities=new();}
 Run Current=new();Tier CurrentTier=new();Ledger ledger=new();Dictionary<ulong,BaseEntity> live=new();
 bool healthy=true,boardingRecovery,FailSave,TransitActive;double Now=100,nextMarkerRecovery,nextMarkerWarning;Vector3 center=new(20);int Warnings,Attempts;ulong serial=100;HashSet<string> FailSpawns=new();
 const string NameMarkerPrefab="assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab";
 const string RadiusMarkerPrefab="assets/prefabs/tools/map/genericradiusmarker.prefab";
 BaseEntity Entity(ulong id)=>live.TryGetValue(id,out var e)?e:null;
 void PrintWarning(string m){Warnings++;}
 bool Save(){if(FailSave)healthy=false;return healthy;}
 void RemoveConvoyRecord(ulong id,Record expected){if(ledger.Entities.TryGetValue(id,out var current)&&ReferenceEquals(current,expected))ledger.Entities.Remove(id);}
 BaseEntity Spawn(string prefab,Vector3 position,string kind){Attempts++;if(FailSpawns.Contains(prefab))throw new Exception("injected spawn error");return Add(prefab);}
 BaseEntity Add(string prefab){BaseEntity e=prefab==NameMarkerPrefab?new VendingMachineMapMarker():new MapMarkerGenericRadius();e.PrefabName=prefab;e.OwnerID=99;e.net.ID.Value=++serial;live[serial]=e;ledger.Entities[serial]=new Record{Kind="marker",Prefab=prefab};return e;}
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
  var n=p.live.Values.OfType<VendingMachineMapMarker>().Single();n.FailUpdate=true;p.Now=120;p.UpdateMarkers();Check(p.Current==run&&p.Current.Phase==Phase.Battle&&p.Warnings==1,"send failure warns without escaping handler or ending combat");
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
  Console.WriteLine("PASS: "+checks+" actual marker recovery handler checks; no runtime plugin load.");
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
    code = PROGRAM.replace('PRODUCTION_HANDLERS', '\n'.join(member(source, m) for m in ('ValidMarker', 'MarkerWarning', 'UpdateMarkers')))
    with tempfile.TemporaryDirectory(prefix='convoy-marker-test-') as directory:
        work = Path(directory)
        (work / 'Program.cs').write_text(code)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><NoWarn>0649</NoWarn></PropertyGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)


if __name__ == '__main__':
    main()
