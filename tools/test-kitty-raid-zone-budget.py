#!/usr/bin/env python3
"""Execute production raid periodic enforcement and native exit boundary with player doubles."""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import tempfile
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members', ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.Collections.Generic;
struct Vector3{public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}public static Vector3 zero=>new();}
class Transform{public Vector3 position;}
class Seat{public int Calls;public void DismountPlayer(BasePlayer p,bool lite){if(!lite)throw new Exception("native lethal exit path");Calls++;p.isMounted=false;}}
class BasePlayer{public ulong userID;public bool IsConnected=true,Dead,isMounted;public bool IsDead()=>Dead;public Transform transform=new();public Seat seat=new();public Seat GetMounted()=>seat;public int Teleports,Kicks,Ends,Detaches;public void EndLooting(){Ends++;}public void SetParent(object p,bool a,bool b){Detaches++;}public void Teleport(Vector3 p){Teleports++;transform.position=p;}public void Kick(string x){Kicks++;}public static List<BasePlayer> activePlayerList=new();}
static class Time{public static int frameCount;}
class Timer{public Queue<Action> Work=new();public void Once(float d,Action a){Work.Enqueue(a);}public void Frame(bool advance=true){if(advance)Time.frameCount++;int n=Work.Count;for(int i=0;i<n;i++)Work.Dequeue()();}public void Drain(){for(int i=0;Work.Count>0&&i<10000;i++)Frame();if(Work.Count>0)throw new Exception("undrained");}}
class Zone{public Vector3 Center;public float Radius=50;}
class Test{
 bool stopping;Dictionary<string,Zone> zones=new();Dictionary<ulong,Vector3> lastOutside=new();Timer timer=new();int checksPlayer,safeCalls,denials;bool NoSafe;
 Zone DeniedZone(BasePlayer p,Vector3 v){checksPlayer++;return v.x<50&&zones.Count>0?zones["zone"]:null;}
 bool SafePosition(BasePlayer p,Vector3 v,out Vector3 target){safeCalls++;target=new Vector3(100,0,0);return !NoSafe;}
 void DeniedMessage(BasePlayer p){denials++;}
 const float PI=(float)Math.PI;
 static class Mathf{public const float PI=(float)Math.PI;public static float Cos(float a)=>(float)Math.Cos(a);public static float Sin(float a)=>(float)Math.Sin(a);}
 MEMBERS
 static int checks;static void Check(bool yes,string why){checks++;if(!yes)throw new Exception(why);}
 static Test Fresh(int n,bool denied=false){BasePlayer.activePlayerList.Clear();var t=new Test();t.zones.Add("zone",new());for(int i=0;i<n;i++)BasePlayer.activePlayerList.Add(new(){userID=(ulong)i+1,transform=new(){position=new Vector3(denied?0:100,0,0)}});Time.frameCount++;return t;}
 static void Main(){
 var t=Fresh(10000);t.EnforceZones();Check(t.checksPlayer==0&&t.timer.Work.Count==1,"periodic entry does no eager all-player preparation");for(int i=0;i<2000;i++)t.EnforceZones();Check(t.timer.Work.Count==1&&t.zoneSweepRemaining==10000,"repeated requests coalesce into one constant-size sweep state");int slices=0;while(t.timer.Work.Count>0){int before=t.checksPlayer;t.timer.Frame();Check(t.checksPlayer-before<=128,"one periodic slice visits at most 128 players");slices++;}Check(t.checksPlayer==10000&&t.lastOutside.Count==10000&&slices>=79,"all authorized players eventually observed without a copied player array");
 t=Fresh(65,true);t.EnforceZones();int searches=0;while(t.timer.Work.Count>0){int before=t.safeCalls;t.timer.Frame();Check(t.safeCalls-before<=1,"at most one successful native exit search per shared frame");searches++;}Check(searches==65&&t.denials==65&&BasePlayer.activePlayerList.TrueForAll(p=>p.Teleports==1),"every denied player is eventually ejected once");
 t=Fresh(2,true);t.NoSafe=true;t.EnforceZones();t.timer.Frame();Check(t.safeCalls==48&&BasePlayer.activePlayerList[0].Kicks==1&&BasePlayer.activePlayerList[1].Kicks==0,"one player's 48 bounded native candidates never multiply by all online players");t.timer.Drain();Check(t.safeCalls==96&&BasePlayer.activePlayerList[1].Kicks==1,"later failed exit is handled in a later slice");
 t=Fresh(1,true);var mounted=BasePlayer.activePlayerList[0];mounted.isMounted=true;t.EnforcePlayer(mounted);Check(mounted.seat.Calls==1&&mounted.Detaches==1&&mounted.Teleports==1&&mounted.Ends==1,"direct entry protection remains immediate and uses native lite dismount before safe teleport");
 t=Fresh(1000);t.EnforceZones();RewardFrameBudget.TryTake(Time.frameCount+1);t.timer.Frame();Check(t.checksPlayer==0&&t.zoneSweepRemaining==1000,"another plugin's shared slot defers the entire enforcement slice");t.timer.Drain();Check(t.checksPlayer==1000,"competition does not lose the sweep");
 t=Fresh(1000);t.EnforceZones();t.timer.Frame();int seen=t.checksPlayer;t.ContinueZoneSweep();Check(t.checksPlayer==seen,"same-frame callback cannot perform a second enforcement slice");t.timer.Drain();
 t=Fresh(1000);t.EnforceZones();BasePlayer.activePlayerList.Clear();t.timer.Drain();Check(t.zoneSweepRemaining==0,"disconnecting everyone retires pending work");
 t=Fresh(1000);t.EnforceZones();t.zones.Clear();t.timer.Drain();Check(t.checksPlayer==0&&t.zoneSweepRemaining==0,"closing the last raid invalidates the pending sweep");
 t=Fresh(1000);t.EnforceZones();t.stopping=true;t.timer.Drain();Check(t.checksPlayer==0&&t.zoneSweepRemaining==0,"unloaded callbacks cannot teleport or query players");
 t=Fresh(3);BasePlayer.activePlayerList[0].Dead=true;BasePlayer.activePlayerList[1].IsConnected=false;t.EnforceZones();t.timer.Drain();Check(t.checksPlayer==1,"periodic enforcement retains dead/offline exclusions");
 Console.WriteLine("PASS: "+checks+" production raid enforcement/queue/native exit checks; 10000 players, "+slices+" or more slices; doubles, not live frames.");}
}
'''
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--dotnet',default='dotnet');args=parser.parse_args();source=(ROOT/'src/plugins/KittyRaidExtensions.cs').read_text();pieces=[source.split('// BEGIN KITTY ZONE SWEEP')[1].split('// END KITTY ZONE SWEEP')[0],(ROOT/'src/shared/RewardFrameBudget.cs').read_text()]
 for name in ('Eject','EnforcePlayer'):pieces.append(helper.member(source,'private void '+name+'('))
 program=CODE.replace(' MEMBERS','\n'.join(pieces)).replace('public static Vector3 zero=>new();','public static Vector3 zero=>new();public static Vector3 operator +(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);')
 with tempfile.TemporaryDirectory(prefix='kitty-zone-tests-')as directory:
  work=Path(directory);(work/'Program.cs').write_text(program);(work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
