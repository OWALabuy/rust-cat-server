#!/usr/bin/env python3
"""Execute production map binding against entity substitutes; never load or modify the server."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--dotnet', default='dotnet')
args = parser.parse_args()
source = (ROOT / 'src/plugins/OilRigWaves.cs').read_text()
binding = source.split('// BEGIN AUTOMATIC MAP BINDING', 1)[1].split('// END AUTOMATIC MAP BINDING', 1)[0]
assert 'BindCurrentMap();' in source.split('private void OnServerInitialized()', 1)[1].split('private bool Save()', 1)[0]
assert 'x.RuntimeBound &&' in source.split('private void Start(', 1)[1]
program = r'''
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
static class JsonConvert {
 static JsonSerializerOptions options = new JsonSerializerOptions { IncludeFields=true };
 public static string SerializeObject(object o) => JsonSerializer.Serialize(o,options);
 public static T DeserializeObject<T>(string s) => JsonSerializer.Deserialize<T>(s,options);
}
class Transform {
 public Vector3 position;
 public Vector3 TransformPoint(Vector3 p) => position+p;
 public Vector3 InverseTransformPoint(Vector3 p) => p-position;
}
class MonumentInfo { public string name; public Transform transform=new Transform(); }
class BaseEntity {public bool IsDestroyed;public Transform transform=new Transform();public string PrefabName;}
class IOEntity:BaseEntity {public Slot[] outputs=new Slot[0];}
class Slot {public Connection connectedTo=new Connection();}
class Connection {public IOEntity target;public IOEntity Get()=>target;}
class CardReader:IOEntity {public int accessLevel=3;}
class Door:BaseEntity {}
class DoorManipulator:IOEntity {public Door targetDoor;}
class HackableLockedCrate:BaseEntity {public MonumentInfo Native;}
class CH47LandingZone:BaseEntity {
 public static List<CH47LandingZone> all=new List<CH47LandingZone>();
 public static CH47LandingZone GetClosest(Vector3 p)=>all.OrderBy(x=>Vector3.Distance(x.transform.position,p)).FirstOrDefault();
}
static class BaseNetworkable { public static List<BaseEntity> serverEntities=new List<BaseEntity>(); }
static class SaveRestore {public static string WipeId="new-map";}
static class Rules {public static int Crates(bool large,int tier)=>10;}
class Point {
 public float X,Y,Z;
 public Point(){}
 public Point(Vector3 p){X=p.X;Y=p.Y;Z=p.Z;}
 [JsonIgnore]public Vector3 Vector=>new Vector3(X,Y,Z);
}
class Layout {
 public string Id="large",MapId="old-map",MonumentPrefab="assets/bundled/prefabs/autospawn/monument/offshore/oilrig_1.prefab";
 public bool Large=true,Verified=true;
 [JsonIgnore]public bool RuntimeBound;
 public int ValidatedSeats=10;
 public Point MonumentPosition=new Point(),Reader=new Point(),Door=new Point(new Vector3(1,0,0)),Landing=new Point(new Vector3(5,0,0)),MainCrate=new Point(new Vector3(2,0,0));
 public string NativeMainPrefab="native";
 public float MatchTolerance=1;
}
class Settings {public List<Layout> Layouts=new List<Layout>();}
class Program {
 IEnumerable<HackableLockedCrate> nativeCrates=>BaseNetworkable.serverEntities.OfType<HackableLockedCrate>();
 Settings settings=new Settings(); List<MonumentInfo> Monuments=new List<MonumentInfo>();
 bool FailSave;int saves;
 void SaveConfig(){if(FailSave)throw new Exception("disk error");saves++;}
 void Puts(string s){}void PrintWarning(string s){}void PrintError(string s){}
 void ValidateLayout(Layout l,int people,int crates){}
 static bool HasMapSpawnLink(HackableLockedCrate c,MonumentInfo m,IEnumerable<MonumentInfo> ms)=>c.Native==m;
 static T NearEntity<T>(Vector3 p,float t) where T:BaseEntity {
 var found=BaseNetworkable.serverEntities.OfType<T>().Where(e=>!e.IsDestroyed&&Vector3.Distance(e.transform.position,p)<=t).Take(2).ToArray();return found.Length==1?found[0]:null;
 }
BINDING
 static Program Setup(bool main=true){
 BaseNetworkable.serverEntities.Clear();CH47LandingZone.all.Clear();
 var p=new Program();var l=new Layout();p.settings.Layouts.Add(l);
 var m=new MonumentInfo{name=l.MonumentPrefab};m.transform.position=new Vector3(100,0,100);p.Monuments.Add(m);
 var door=new Door();door.transform.position=m.transform.TransformPoint(l.Door.Vector);
 var manip=new DoorManipulator{targetDoor=door};manip.transform.position=door.transform.position;
 var reader=new CardReader();reader.transform.position=m.transform.TransformPoint(l.Reader.Vector);
 reader.outputs=new[]{new Slot{connectedTo=new Connection{target=manip}}};
 // A real IO circuit can contain a cycle; this must terminate without duplicating doors.
 manip.outputs=new[]{new Slot{connectedTo=new Connection{target=reader}}};
 BaseNetworkable.serverEntities.AddRange(new BaseEntity[]{reader,manip,door});
 var landing=new CH47LandingZone();landing.transform.position=m.transform.TransformPoint(l.Landing.Vector);CH47LandingZone.all.Add(landing);
 if(main){var crate=new HackableLockedCrate{PrefabName=l.NativeMainPrefab,Native=m};crate.transform.position=m.transform.TransformPoint(l.MainCrate.Vector);BaseNetworkable.serverEntities.Add(crate);}
 return p;
 }
 static int checks;static void Check(bool ok,string message){checks++;if(!ok)throw new Exception(message);}
 public static void Main(){
 var p=Setup();p.BindCurrentMap();var l=p.settings.Layouts[0];
 Check(l.RuntimeBound&&l.MapId==SaveRestore.WipeId,"new map must bind");
 Check(!l.Verified&&l.ValidatedSeats==0,"new map must reset manual verification");
 Check(l.MonumentPosition.X==100&&p.saves==1,"origin persisted");
 p.BindCurrentMap();Check(p.saves==1&&p.settings.Layouts[0].RuntimeBound,"same-map binding must be idempotent");
 p=Setup(false);p.BindCurrentMap();Check(p.settings.Layouts[0].RuntimeBound,"crate respawn absence must not block facility binding");
 p=Setup();p.Monuments.Add(p.Monuments[0]);p.BindCurrentMap();Check(!p.settings.Layouts[0].RuntimeBound&&p.saves==0,"duplicate monument refused");
 p=Setup();var reader=new CardReader();reader.transform.position=p.Monuments[0].transform.position;BaseNetworkable.serverEntities.Add(reader);p.BindCurrentMap();Check(!p.settings.Layouts[0].RuntimeBound,"duplicate reader refused");
 p=Setup();BaseNetworkable.serverEntities.OfType<DoorManipulator>().Single().targetDoor=null;p.BindCurrentMap();Check(!p.settings.Layouts[0].RuntimeBound,"missing linked door refused");
 p=Setup();var manip=BaseNetworkable.serverEntities.OfType<DoorManipulator>().Single();manip.targetDoor.transform.position+=new Vector3(10,0,0);p.BindCurrentMap();Check(!p.settings.Layouts[0].RuntimeBound,"changed door geometry refused");
 p=Setup();CH47LandingZone.all.Clear();p.BindCurrentMap();Check(!p.settings.Layouts[0].RuntimeBound,"missing landing refused");
 p=Setup();var main=BaseNetworkable.serverEntities.OfType<HackableLockedCrate>().Single();BaseNetworkable.serverEntities.Add(main);p.BindCurrentMap();Check(!p.settings.Layouts[0].RuntimeBound,"ambiguous native crate refused");
 p=Setup();var extra=new HackableLockedCrate{PrefabName="native"};BaseNetworkable.serverEntities.Add(extra);p.BindCurrentMap();Check(p.settings.Layouts[0].RuntimeBound&&BaseNetworkable.serverEntities.Contains(extra),"binding must neither choose nor delete extra crates");
 p=Setup();p.FailSave=true;p.BindCurrentMap();Check(!p.settings.Layouts[0].RuntimeBound,"save failure must disable entry");
 Console.WriteLine("PASS: "+checks+" production automatic-binding assertions (entity substitutes; no live server).");
 }
}
'''.replace('BINDING', binding)
with tempfile.TemporaryDirectory(prefix='oilrig-binding-') as directory:
    work = Path(directory)
    (work / 'Program.cs').write_text(program)
    (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    project = work / 'Test.csproj'
    project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><NoWarn>0649</NoWarn></PropertyGroup></Project>')
    subprocess.run([args.dotnet, 'run', '--project', str(project), '--verbosity', 'quiet'], check=True)
