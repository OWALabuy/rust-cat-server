#!/usr/bin/env python3
"""Run the real cargo-attachment handler with parent/physics/network test doubles; no server mutation."""
from pathlib import Path
import argparse,re,subprocess,tempfile
ROOT=Path(__file__).resolve().parents[1]
def extract(source,name):
 match=re.search(r'        private [^\n=]+ '+name+r'\(',source);a=source.index('{',match.start());b=a+1;depth=1
 while depth:depth+=(source[b]=='{')-(source[b]=='}');b+=1
 return source[match.start():b]
def main():
 p=argparse.ArgumentParser();p.add_argument('--dotnet',default='/tmp/dotnet-portablemini/dotnet');args=p.parse_args()
 source=(ROOT/'src/plugins/ConvoyEvent.cs').read_text()
 program=r'''
using System;using System.Collections.Generic;using System.Linq;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public static Vector3 zero=>new();public static Vector3 operator+(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator-(Vector3 a,Vector3 b)=>new(a.x-b.x,a.y-b.y,a.z-b.z);public static float Distance(Vector3 a,Vector3 b){var d=a-b;return (float)Math.Sqrt(d.x*d.x+d.y*d.y+d.z*d.z);}}
struct Quaternion{public float yaw,pitch;public static Quaternion operator*(Quaternion a,Quaternion b)=>new(){yaw=a.yaw+b.yaw,pitch=a.pitch+b.pitch};public static Vector3 operator*(Quaternion q,Vector3 v){double a=q.pitch*Math.PI/180,b=q.yaw*Math.PI/180;double y=v.y*Math.Cos(a)-v.z*Math.Sin(a),z=v.y*Math.Sin(a)+v.z*Math.Cos(a);return new((float)(v.x*Math.Cos(b)+z*Math.Sin(b)),(float)y,(float)(z*Math.Cos(b)-v.x*Math.Sin(b)));}public static Quaternion identity=>new();public static Quaternion operator+(Quaternion a,Quaternion b)=>new(){yaw=a.yaw+b.yaw};}
class Transform{public Transform parent;public Vector3 localPosition;public Quaternion localRotation;public Vector3 position{get=>parent==null?localPosition:parent.position+Rotate(localPosition,parent.rotation.yaw);set=>localPosition=parent==null?value:Rotate(value-parent.position,-parent.rotation.yaw);}public Quaternion rotation{get=>parent==null?localRotation:parent.rotation+localRotation;set=>localRotation=new(){yaw=value.yaw-(parent?.rotation.yaw??0)};}static Vector3 Rotate(Vector3 v,float angle){var r=angle*Math.PI/180;return new((float)(v.x*Math.Cos(r)+v.z*Math.Sin(r)),v.y,(float)(v.z*Math.Cos(r)-v.x*Math.Sin(r)));}}
class Rigidbody{public bool isKinematic,useGravity=true;public Vector3 linearVelocity,angularVelocity,position;public Quaternion rotation;public Vector3 PlannedPosition;public Quaternion PlannedRotation;public int Moves;public void MovePosition(Vector3 p){PlannedPosition=p;Moves++;}public void MoveRotation(Quaternion q){PlannedRotation=q;}}
class NetId{public ulong Value;}class Network{public NetId ID=new(){Value=42};}
class BaseEntity{public bool IsDestroyed;public Network net=new();public Transform transform=new();public BaseEntity Parent;public Rigidbody body;public T GetComponent<T>() where T:class=>body as T;public BaseEntity GetParentEntity()=>Parent;}
class LootContainer:BaseEntity{public bool syncPosition;public int Sends;public object inventory=new();public void SetParent(BaseEntity p,bool stay,bool immediate){var world=transform.position;Parent=p;transform.parent=p?.transform;if(stay)transform.position=world;}public void SendNetworkUpdateImmediate(){Sends++;}public void SendNetworkUpdate(){Sends++;}}
class HackableLockedCrate:LootContainer{}
class Tests{
 class Run{public string Id="run";public List<ulong> Cars=new(){42},Boxes=new(),MilitaryBoxes=new();}class Record{public string Kind="box",Event="run";public bool HasCargoMount;public ulong CargoParent;public Vector3 CargoLocalPosition;public Quaternion CargoLocalRotation;}
 void MarkConvoyRecord(Record record){}bool Save()=>true;BaseEntity Entity(ulong id)=>records.Keys.FirstOrDefault(x=>x.net.ID.Value==id);
 Run Current=new();Dictionary<BaseEntity,Record> records=new();Record FindExact(BaseEntity b)=>b!=null&&records.TryGetValue(b,out var r)?r:null;
 static int count;static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
 static void ExpectFailure(Action action,string name){try{action();throw new Exception("not rejected");}catch(Exception ex){Check(ex.Message=="Cargo attachment identity mismatch",name);}}
 static void Main(){
  var h=new Tests();var car=new BaseEntity{body=new Rigidbody()};car.transform.position=new Vector3(100,10,500);car.transform.localRotation=new Quaternion{yaw=90};
  var box=new HackableLockedCrate{body=new Rigidbody{linearVelocity=new Vector3(3,0,0),angularVelocity=new Vector3(0,1,0)}};box.transform.position=new Vector3(-50,0,-50);h.records[box]=new Record();var inventory=box.inventory;var local=new Vector3(-.7f,1.5f,-1.4f);
  h.BindCargo(box,car,local);
  Check(box.body.isKinematic&&!box.body.useGravity,"crate independent dynamic gravity/integration disabled before carrying");
  Check(Vector3.Distance(box.body.linearVelocity,Vector3.zero)==0&&Vector3.Distance(box.body.angularVelocity,Vector3.zero)==0,"old crate linear and angular movement cleared");
  Check(!car.body.isKinematic&&car.body.useGravity,"carrier rigidbody never modified");
  Check(box.GetParentEntity()==car&&Vector3.Distance(box.transform.localPosition,local)<.001f,"server and transform parent retain prescribed local offset");
  Check(box.transform.localRotation.yaw==0,"cargo orientation aligns with carrier rather than original world heading");
  Check(Vector3.Distance(box.body.position,box.transform.position)<.001f&&box.body.rotation.yaw==box.transform.rotation.yaw,"native cargo body pose synchronized to final parent transform");
  Check(box.syncPosition&&box.Sends==1,"final parent/local pose immediately networked with position synchronization");
  Check(ReferenceEquals(inventory,box.inventory),"original reward inventory reference untouched");
  var oldWorld=box.transform.position;car.transform.position+=new Vector3(300,2,-100);car.transform.localRotation=new Quaternion{yaw=180};
  Check(Vector3.Distance(oldWorld,box.transform.position)>250&&Vector3.Distance(box.transform.localPosition,local)==0,"parent translation and rotation preserve cargo local attachment");
  h.BindCargo(box,car,local);Check(box.body.isKinematic&&box.Sends==2&&ReferenceEquals(inventory,box.inventory),"reapplying original attachment never refills/replaces inventory");
  var foreign=new HackableLockedCrate{body=new Rigidbody()};ExpectFailure(()=>h.BindCargo(foreign,car,local),"unregistered crate rejected before physics mutation");Check(!foreign.body.isKinematic,"rejected foreign crate body unchanged");
  h.records[foreign]=new Record{Event="other"};ExpectFailure(()=>h.BindCargo(foreign,car,local),"other encounter crate rejected");
  var missing=new BaseEntity{net=null};ExpectFailure(()=>h.BindCargo(box,missing,local),"unspawned carrier rejected");
  var outsider=new BaseEntity();outsider.net.ID.Value=99;ExpectFailure(()=>h.BindCargo(box,outsider,local),"non-event carrier rejected");
  var noBody=new HackableLockedCrate();h.records[noBody]=new Record();h.BindCargo(noBody,car,local);Check(noBody.GetParentEntity()==car,"bodyless static cargo still uses native parenting");
  box.net.ID.Value=1;noBody.net.ID.Value=2;h.Current.Boxes.Add(1);h.Current.MilitaryBoxes.Add(2);
  Check(h.records[box].HasCargoMount&&h.records[box].CargoParent==42&&Vector3.Distance(h.records[box].CargoLocalPosition,local)==0,"initial authored mount persists independently of later transform");
  box.transform.localPosition=new Vector3(400,-17,-390);var beforeBody=box.body.position;var planned=new Vector3(800,30,900);
  var carriers=new Dictionary<ulong,CarrierMotion>{{42,new CarrierMotion{Entity=car,Body=car.body,Position=planned,Rotation=new Quaternion{yaw=90,pitch=10}}}};
  var motions=h.PlanCargoMotion(carriers);Check(motions.Count==2,"plans both main and separate military lists");
  Check(Vector3.Distance(motions[0].Position,planned+carriers[42].Rotation*local)<.001f,"planned parent pose not stale current transform or corrupted local used");
  Check(Vector3.Distance(motions[0].Position,box.transform.position)>100,"hundreds of meters drift cannot overwrite authored mount");
  Check(Vector3.Distance(beforeBody,box.body.position)==0&&box.body.Moves==0,"preflight makes no partial physics mutation");
  ApplyCargoMotion(motions.ToArray());Check(box.body.Moves==1&&Vector3.Distance(box.body.PlannedPosition,motions[0].Position)==0&&box.body.PlannedRotation.pitch==10,"independent child rigidbody gets same-step position and slope rotation target");
  Check(Vector3.Distance(beforeBody,box.body.position)==0,"test models deferred MovePosition rather than incorrectly assuming immediate transform update");
  Check(Vector3.Distance(noBody.transform.localPosition,local)==0,"bodyless military cargo retains immutable local mount");
  Check(ReferenceEquals(inventory,box.inventory),"physics target update leaves reward inventory untouched");
  var otherCar=new BaseEntity();otherCar.net.ID.Value=43;h.Current.Cars.Add(43);var otherBox=new LootContainer{body=new Rigidbody()};otherBox.net.ID.Value=3;h.records[otherBox]=new Record();h.BindCargo(otherBox,otherCar,new Vector3(0,2,0));h.Current.MilitaryBoxes.Add(3);carriers[43]=new CarrierMotion{Entity=otherCar,Position=new Vector3(-200,5,0),Rotation=Quaternion.identity};
  var second=h.PlanCargoMotion(carriers);Check(Vector3.Distance(second[2].Position,new Vector3(-200,7,0))==0,"different cargo car uses its own planned pose");
  bool rejected=false;h.records[otherBox].HasCargoMount=false;try{h.PlanCargoMotion(carriers);}catch{rejected=true;}Check(rejected,"missing mount ledger fails before any carrier motion no replacement");h.records[otherBox].HasCargoMount=true;
  otherBox.IsDestroyed=true;rejected=false;try{h.PlanCargoMotion(carriers);}catch{rejected=true;}Check(rejected,"lost crate cannot silently recreate or roll loot");otherBox.IsDestroyed=false;
  h.records[otherBox].Event="foreign";rejected=false;try{h.PlanCargoMotion(carriers);}catch{rejected=true;}Check(rejected,"foreign event crate rejected");
  Console.WriteLine(count+" production cargo binding checks passed");
 }
HANDLER
}
'''.replace('HANDLER',extract(source,'BindCargo')+source[source.index('        private sealed class CarrierMotion'):source.index('        private static readonly string[] MilitaryComponents')])
 with tempfile.TemporaryDirectory(prefix='convoy-cargo-tests-') as temp:
  d=Path(temp);(d/'Program.cs').write_text(program);(d/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup></Project>');(d/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
  subprocess.run([args.dotnet,'run','--project',str(d),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
