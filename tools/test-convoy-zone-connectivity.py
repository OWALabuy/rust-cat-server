#!/usr/bin/env python3
"""Run the exact convoy tactical-connectivity handlers with controlled native-path outcomes.
No deployment; the production implementation is also compiled against installed game DLLs separately.
"""
from pathlib import Path
import argparse
import os
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument('--source', type=Path, default=ROOT / 'src/plugins/ConvoyEvent.cs')
args = parser.parse_args()
source = args.source.read_text()
methods = source[source.index('        private bool TacticalPath('):source.index('        private void CreateCombatZone(')]
program = r'''
using System;using System.Collections.Generic;using System.Linq;
using UnityEngine.AI;
public struct Vector3 {
 public float x,y,z;public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}
 public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));
}
namespace UnityEngine.AI {public enum NavMeshPathStatus{PathComplete,PathPartial,PathInvalid}}
namespace Rust.Ai.Gen2 {
 public struct NavVector3 {public Vector3 Value;public NavVector3(Vector3 p){Value=p;}}
 public class RustNavMeshPath {public NavMeshPathStatus status;public List<NavVector3> corners=new List<NavVector3>();}
}
public class FakeAgent {
 public int agentTypeID=0,areaMask=1;public object independantNavmesh;public float Offset=1000;
 public List<(Vector3 start,Vector3 end)> Calls=new List<(Vector3,Vector3)>();
 public Func<Vector3,Vector3,(bool ok,NavMeshPathStatus status,Vector3[] corners)> Answer=(s,e)=>(true,NavMeshPathStatus.PathComplete,new[]{s,e});
 public Rust.Ai.Gen2.NavVector3 WorldToNavSpace(Vector3 p)=>new Rust.Ai.Gen2.NavVector3(new Vector3(p.x+Offset,p.y,p.z));
 public Vector3 NavToWorldSpace(Rust.Ai.Gen2.NavVector3 p)=>new Vector3(p.Value.x-Offset,p.Value.y,p.Value.z);
 public bool CalculatePath(Rust.Ai.Gen2.NavVector3 start,Rust.Ai.Gen2.NavVector3 end,Rust.Ai.Gen2.RustNavMeshPath path){
  Calls.Add((start.Value,end.Value));var r=Answer(start.Value,end.Value);path.status=r.status;path.corners.Clear();foreach(var p in r.corners)path.corners.Add(new Rust.Ai.Gen2.NavVector3(p));return r.ok;
 }
}
public class Navigator {public FakeAgent Agent=new FakeAgent();}
public class Brain {public Navigator Navigator=new Navigator();}
public class ScientistNPC {public Brain Brain=new Brain();}
class Test {
 Vector3 center=new Vector3(0,0,0);
 static void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
 static void Main(){
  var h=new Test();var n=new ScientistNPC();var a=n.Brain.Navigator.Agent;var path=new Rust.Ai.Gen2.RustNavMeshPath();var anchor=new Vector3(10,0,0);var target=new Vector3(30,0,0);
  Check(h.TacticalConnection(n,anchor,target,path)&&a.Calls.Count==2,"actual handler requires complete paths in both directions");
  Check(a.Calls[0].start.x==1010&&a.Calls[0].end.x==1030&&a.Calls[1].start.x==1030,"paths start from planned landings in this agent's nav space rather than mounted position");
  a.Answer=(s,e)=>(s.x<e.x,NavMeshPathStatus.PathComplete,new[]{s,e});a.Calls.Clear();
  Check(!h.TacticalConnection(n,anchor,target,path)&&a.Calls.Count==2,"one way link is not shared bidirectional connectivity");
  a.Answer=(s,e)=>(true,NavMeshPathStatus.PathPartial,new[]{s,e});Check(!h.TacticalPath(n,anchor,target,path),"native success with partial path is rejected");
  a.Answer=(s,e)=>(false,NavMeshPathStatus.PathComplete,new[]{s,e});Check(!h.TacticalPath(n,anchor,target,path),"native path failure cannot use stale complete status");
  a.Answer=(s,e)=>(true,NavMeshPathStatus.PathComplete,Array.Empty<Vector3>());Check(!h.TacticalPath(n,anchor,target,path),"nonzero route requires corners");
  a.Answer=(s,e)=>(true,NavMeshPathStatus.PathComplete,new[]{s,new Vector3(1151,0,0),e});Check(!h.TacticalPath(n,anchor,target,path),"inside endpoints cannot accept path detouring outside 150m");
  a.Answer=(s,e)=>(true,NavMeshPathStatus.PathComplete,new[]{s,new Vector3(1150,0,0),e});Check(h.TacticalPath(n,anchor,target,path),"nav-space corners convert back to world before inclusive boundary check");
  a.Calls.Clear();Check(!h.TacticalPath(n,new Vector3(151,0,0),target,path)&&a.Calls.Count==0,"outside endpoint is rejected before path work");
  Check(h.TacticalPath(n,anchor,anchor,path)&&a.Calls.Count==0,"same sampled landing safely needs no path calculation");
  a.Answer=(s,e)=>(true,NavMeshPathStatus.PathComplete,new[]{s,e});
  var b=new ScientistNPC();var landings=new Dictionary<ScientistNPC,Vector3>{{n,anchor},{b,target}};
  Check(h.CommonTacticalAnchor(landings,n,anchor,path),"all guards can share a reachable planned anchor");
  b.Brain.Navigator.Agent.areaMask=2;Check(!h.CommonTacticalAnchor(landings,n,anchor,path),"different navigation areas cannot silently share sampler graph");b.Brain.Navigator.Agent.areaMask=1;
  b.Brain.Navigator.Agent.independantNavmesh=new object();Check(!h.CommonTacticalAnchor(landings,n,anchor,path),"independent navmesh mismatch rejects this stop");b.Brain.Navigator.Agent.independantNavmesh=null;
  b.Brain.Navigator.Agent.Answer=(s,e)=>(false,NavMeshPathStatus.PathInvalid,Array.Empty<Vector3>());Check(!h.CommonTacticalAnchor(landings,n,anchor,path),"isolated guard island rejects shared graph before deployment");
  var many=new Dictionary<ScientistNPC,Vector3>();for(int i=0;i<24;i++)many.Add(new ScientistNPC(),new Vector3(i+1,0,0));var sampler=many.Keys.First();var shared=many[sampler];
  Check(h.CommonTacticalAnchor(many,sampler,shared,path),"maximum roster passes common anchor preflight");
  for(int i=0;i<100;i++)CheckSilent(h.TacticalConnection(sampler,shared,new Vector3(40,i%10,0),path));
  Check(many.Keys.Sum(g=>g.Brain.Navigator.Agent.Calls.Count)==46+200,"path queries grow as two per guard plus two per candidate, never guard times candidate");
 }
 static void CheckSilent(bool value){if(!value)throw new Exception("unexpected candidate rejection");}
''' + methods + '\n}\n'
with tempfile.TemporaryDirectory(prefix='convoy-connectivity-') as folder:
    work=Path(folder)
    (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    (work/'test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings></PropertyGroup></Project>')
    (work/'Program.cs').write_text(program)
    subprocess.run([os.environ.get('DOTNET','/tmp/dotnet-portablemini/dotnet'),'run','--project',str(work/'test.csproj'),'--verbosity','quiet'],check=True)
