#!/usr/bin/env python3
"""Production tank geometry queue/footprints with deterministic main-thread native doubles."""
import argparse, importlib.util, re, subprocess, tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('motion',ROOT/'tools/test-tank-challenge-motion.py');motion=importlib.util.module_from_spec(spec);spec.loader.exec_module(motion)
FIELDS=r'''
static class Time {public static int frameCount;public static float realtimeSinceStartup;public static double realtimeSinceStartupAsDouble=>realtimeSinceStartup;}
static class SaveRestore {public static DateTime SaveCreatedTime=new(2026,10,23,0,0,0,DateTimeKind.Utc);public static string WipeId="save-a";public static bool IsSaving;}
static class World {public static uint Seed=17,Size=4000;}
struct RaycastHit {public Collider collider;public float distance;public Vector3 point,normal;}
class Net {public ID ID=new();}class ID {public ulong Value=1;}
class Body {public Vector3 linearVelocity;}
class Impact {public bool damageEnabled;}
class DestinationField {public void SetValue(BradleyAPC tank,object value){tank.finalDestination=(Vector3)value;}}
static class LayerMask {public static string LayerToName(int value)=>"world";}
class Timers {public Queue<Action> Jobs=new();public void Once(float delay,Action action)=>Jobs.Enqueue(action);public void Step(){Time.frameCount++;Time.realtimeSinceStartup+=.02f;int count=Jobs.Count;while(count-->0)Jobs.Dequeue()();}}
class GeometryPhysics
{
 public static int Calls,Closest;public static Dictionary<int,int>PerFrame=new();public static Action Hook;public static bool Saturated;public static Func<Vector3,Collider[]>OverlapAt=_=>Array.Empty<Collider>();
 public static Collider Floor=new();public static void Count(){Calls++;PerFrame[Time.frameCount]=PerFrame.GetValueOrDefault(Time.frameCount)+1;Hook?.Invoke();}
 public static int RaycastNonAlloc(Vector3 origin,Vector3 direction,RaycastHit[]hits,float distance,int mask,QueryTriggerInteraction mode){Count();if(Saturated)return hits.Length;hits[0]=new(){collider=Floor,point=new(origin.x,0,origin.z),normal=Vector3.up,distance=origin.y};return 1;}
 public static int OverlapBoxNonAlloc(Vector3 point,Vector3 size,Collider[]hits,Quaternion rotation,int mask,QueryTriggerInteraction mode){Count();var found=OverlapAt(point);if(found.Length>=hits.Length)return hits.Length;Array.Copy(found,hits,found.Length);return found.Length;}
 public static void Reset(){Calls=Closest=0;PerFrame.Clear();Hook=null;Saturated=false;OverlapAt=_=>Array.Empty<Collider>();}
}
'''
PROGRAM=r'''
class Program {
 static Program instance;bool healthy=true,patched=true,initialized=true,unloading,stopping,ReadyFlag=true;long[]runtimeSlot;long runtimeTicket;object ledgerJournal=new();Ledger data=new();Timers timer=new();int Ends,Errors;static DestinationField FinalDestination=new();
 class Ledger{public List<Battle>Battles=new();}
 class Record {public Battle Battle;public string Kind="tank";public ulong Id=1,Owner=7;public LinkedListNode<BradleyAPC>Node;}Dictionary<BradleyAPC,Record> records=new();Record Find(BradleyAPC tank)=>tank!=null&&records.TryGetValue(tank,out var record)?record:null;
 class Battle {public string Id="scene";public ulong Owner=1;public ulong Token=7;public BradleyAPC Tank=new();public Vector3 Center,PreferredHeading,LastProgressPosition,RecoveryOrigin,RecoveryTarget;public List<Vector3>Patrol=new(){new(3,0,3),new(3,0,23),new(3,0,3)},Trail=new();public bool CleanupPending,Blocked,RecoveryReverse;public string Phase="tank",Tier="easy",MotionFailure;public float LastProgress,NextProbe,NextPlan,RecoveryUntil;public int Recoveries,Replans;}
 const float Radius=100,Step=8,Clearance=5;const int Width=23;int groundMask,navigationObstacleMask,geometryBudget;string groundFailure;Collider[]overlaps=new Collider[64];RaycastHit[]groundHits=new RaycastHit[64];
 bool Ready()=>healthy&&patched&&initialized&&ReadyFlag;bool TankWorldCurrent()=>SaveRestore.WipeId=="save-a"&&World.Seed==17&&World.Size==4000;
 void End(Battle b,bool refund,string reason){Ends++;b.CleanupPending=true;}void PrintError(string s){Errors++;}void Puts(string s){}
 static float FlatDistance(Vector3 a,Vector3 b){a.y=b.y=0;return Vector3.Distance(a,b);}
 Program(){instance=this;BindRuntime();SaveRestore.WipeId="save-a";World.Seed=17;World.Size=4000;GeometryPhysics.Reset();}
 void Drain(){int frames=0;while(timer.Jobs.Count>0){if(++frames>100000)throw new Exception("unbounded geometry queue");timer.Step();}}
 Battle Own(){var b=new Battle{LastProgress=Time.realtimeSinceStartup,LastProgressPosition=new(3,0,3)};b.Tank.currentPath=new(){new(3,0,3),new(3,0,23)};data.Battles.Add(b);records[b.Tank]=new Record{Battle=b,Node=new LinkedList<BradleyAPC>().AddLast(b.Tank)};return b;}
 static int checks;static void Check(bool value,string label){if(!value)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
 MEMBERS
 public static void Main(){
 var p=new Program();int completed=0;for(ulong id=1;id<=8;id++){Check(p.QueueTankLocation(id,new(0,0,0),(ok,start,path)=>{Check(ok&&path.Count>=3&&FlatDistance(start,path.Last())<.01f,"full checked patrol return remains playable");completed++;}),"concurrent location admitted");}
 while(p.timer.Jobs.Count>0){int frame=Time.frameCount+1;p.timer.Step();int before=GeometryPhysics.Calls;p.ContinueGeometry();p.ContinueGeometry();Check(GeometryPhysics.Calls==before&&p.timer.Jobs.Count<=1,"duplicate same-frame callbacks add no native work or timers");}
 Check(completed==8&&GeometryPhysics.PerFrame.Values.Max()<=24,"eight complete locations share at most four footprints/24 physics calls per frame");
 Console.WriteLine("MEASURE nativeCalls="+GeometryPhysics.Calls+" frames="+GeometryPhysics.PerFrame.Count+" maxPhysicsPerFrame="+GeometryPhysics.PerFrame.Values.Max());
 p=new Program();completed=0;Check(p.QueueTankLocation(1,new(),(ok,start,path)=>completed++),"shared-slot case admitted");var slot=(int[])AppDomain.CurrentDomain.GetData("owalabuy.rustserver.reward-frame-budget.v1");slot[0]=Time.frameCount+1;p.timer.Step();Check(GeometryPhysics.Calls==0&&p.timer.Jobs.Count==1,"another plugin blocks the whole geometry slot without consuming any query");p.Drain();Check(completed==1,"blocked admission resumes without refunding a viable location");
 p=new Program();for(ulong id=1;id<=32;id++)Check(p.QueueTankLocation(id,new(),null),"bounded queue fill");Check(!p.QueueTankLocation(33,new(),null)&&p.geometryJobs.Count==32,"queue capacity rejects before native preparation");var late=p.timer.Jobs.Peek();p.CancelTankGeometry();late();p.Drain();Check(GeometryPhysics.Calls==0&&p.locationJobs.Count==0&&p.battleGeometry.Count==0,"unload cancellation invalidates queued iterators and old timer tickets");
 p=new Program();completed=0;p.QueueTankLocation(1,new(),(ok,start,path)=>completed++);p.timer.Step();int nativeBefore=GeometryPhysics.Calls;SaveRestore.WipeId="save-b";p.Drain();Check(completed==0&&GeometryPhysics.Calls==nativeBefore&&p.locationJobs.Count==0,"same seed new wipe cancels old lookup without invoking economic continuation");
 p=new Program();completed=0;p.QueueTankLocation(1,new(),(ok,start,path)=>completed++);p.data=new();p.Drain();Check(completed==0&&GeometryPhysics.Calls==0&&RewardFrameBudget.TryTake(Time.frameCount),"new ledger instance rejects old callbacks without terrain access or reserving the new context work slot");
 foreach(string field in new[]{"birth","seed","size","journal"}){p=new Program();completed=0;var birth=SaveRestore.SaveCreatedTime;p.QueueTankLocation(1,new(),(ok,start,path)=>completed++);p.timer.Step();nativeBefore=GeometryPhysics.Calls;if(field=="birth")SaveRestore.SaveCreatedTime=SaveRestore.SaveCreatedTime.AddTicks(1);if(field=="seed")World.Seed++;if(field=="size")World.Size++;if(field=="journal")p.ledgerJournal=new();p.Drain();Check(completed==0&&GeometryPhysics.Calls==nativeBefore,"frozen geometry context rejects changed "+field);SaveRestore.SaveCreatedTime=birth;}
 p=new Program();completed=0;p.QueueTankLocation(1,new(),(ok,start,path)=>completed++);p.timer.Step();nativeBefore=GeometryPhysics.Calls;p.runtimeSlot[0]++;p.Drain();Check(completed==0&&GeometryPhysics.Calls==nativeBefore,"new compiled-wrapper primitive ticket rejects the old stack even while its own static instance still matches");
 p=new Program();completed=0;p.QueueTankLocation(1,new(),(ok,start,path)=>completed++);p.ReadyFlag=false;p.Drain();Check(completed==1&&GeometryPhysics.Calls==0,"dependency failure reaches one same-world failure continuation without spending native geometry");
 p=new Program();var battle=p.Own();var oldTank=battle.Tank;p.QueueMotionProbe(battle,new(3,0,23),false);p.timer.Step();nativeBefore=GeometryPhysics.Calls;battle.Tank=new(){OwnerID=oldTank.OwnerID,PrefabName=oldTank.PrefabName};p.Drain();Check(GeometryPhysics.Calls==nativeBefore&&battle.Tank.Moves==0&&p.battleGeometry.Count==0,"same-ID same-proof replacement cannot inherit queued actor work");
 foreach(string field in new[]{"token","record"}){p=new Program();battle=p.Own();p.QueueMotionProbe(battle,new(3,0,23),false);p.timer.Step();nativeBefore=GeometryPhysics.Calls;if(field=="token")battle.Tank.OwnerID++;else p.records[battle.Tank]=new Record{Battle=battle};p.Drain();Check(GeometryPhysics.Calls==nativeBefore&&p.battleGeometry.Count==0,"queued motion rejects changed "+field+" ownership proof");}
 p=new Program();battle=p.Own();p.QueueMotionProbe(battle,new(3,0,23),false);p.Drive(battle);Check(battle.Tank.Moves==0&&battle.Tank.Brakes>0,"pending footprint certification brakes the native chassis");p.Drain();Check(!battle.Blocked&&GeometryPhysics.PerFrame.Values.Max()<=24,"probe continuation retains the original clear corridor and bounded fresh hull checks");
 p=new Program();battle=p.Own();p.QueueMotionProbe(battle,new(3,0,23),false);p.timer.Step();battle.Tank.transform.position=new(20,0,20);p.Drain();Check(battle.Blocked&&battle.NextPlan==0&&battle.Tank.Moves==0,"moved chassis discards stale geometry instead of applying its path");
 p=new Program();battle=p.Own();var result=new GeometryResult();p.geometryBudget=1200;var obstacle=new Collider{Away=new(0,0,1)};GeometryPhysics.OverlapAt=_=>new[]{obstacle};var work=p.RecoveryClearWork(battle,new(3,0,9),result).GetEnumerator();Check(work.MoveNext(),"recovery initial overlap yields");p.overlaps[0]=new Collider{Away=new(0,0,-1)};GeometryPhysics.OverlapAt=_=>Array.Empty<Collider>();while(work.MoveNext()){}Check(result.Ok,"shared query buffer mutation cannot replace frozen recovery overlap references");
 p=new Program();battle=p.Own();result=new();p.geometryBudget=1200;obstacle=new Collider{Away=new(0,0,1)};GeometryPhysics.OverlapAt=_=>new[]{obstacle};work=p.RecoveryClearWork(battle,new(3,0,9),result).GetEnumerator();work.MoveNext();work.MoveNext();obstacle.transform.position=new(100,0,100);GeometryPhysics.OverlapAt=_=>Array.Empty<Collider>();while(work.MoveNext()){}Check(!result.Ok,"moved initial obstacle cannot retain a stale recovery clearance exemption");
 p=new Program();battle=p.Own();result=new();p.geometryBudget=1200;obstacle=new Collider{Away=new(0,0,1),NativeIdentity=42};GeometryPhysics.OverlapAt=_=>new[]{obstacle};work=p.RecoveryClearWork(battle,new(3,0,9),result).GetEnumerator();work.MoveNext();work.MoveNext();var reusedCollider=new Collider{Away=new(0,0,1),NativeIdentity=42};GeometryPhysics.OverlapAt=_=>new[]{reusedCollider};while(work.MoveNext()){}Check(!result.Ok,"equal/reused native collider identity cannot inherit another managed object's departure exemption");
 p=new Program();completed=0;GeometryPhysics.Saturated=true;p.QueueTankLocation(1,new(),(ok,start,path)=>{Check(!ok,"saturated ground queries reject safely");completed++;});p.Drain();Check(completed==1&&p.Ends==0,"bounded terrain failure reports exactly one continuation");
 Console.WriteLine("PASS: "+checks+" production geometry scheduler/full-footprint/main-thread/cancellation checks; native calls are deterministic doubles.");
 }
}
'''
def main():
 a=argparse.ArgumentParser(description=__doc__);a.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');args=a.parse_args();source=(ROOT/'src/plugins/TankChallenge.cs').read_text();prefix=motion.STUBS.split('class Program {')[0]
 prefix=prefix.replace('public float sqrMagnitude=>','public float magnitude=>(float)Math.Sqrt(sqrMagnitude);public static Vector3 zero=>new();public static Vector3 down=>new(0,-1,0);public static float SignedAngle(Vector3 a,Vector3 b,Vector3 up)=>Angle(a,b);public float sqrMagnitude=>')
 prefix=prefix.replace('public static float Lerp(float a,float b,float t)=>','public static float Clamp(float value,float min,float max)=>Math.Clamp(value,min,max);public static float Lerp(float a,float b,float t)=>')
 prefix=prefix.replace('float angle;public static float Angle','public static Quaternion identity=>new();public static Quaternion FromToRotation(Vector3 a,Vector3 b)=>new();public static Quaternion operator*(Quaternion a,Quaternion b)=>a;float angle;public static float Angle')
 prefix=prefix.replace('public static HeightData HeightMap=new();','public static HeightData HeightMap=new();public static HeightData WaterMap=new(){Water=true};').replace('public class HeightData{public Vector3 GetNormal','public class HeightData{public bool Water;public float GetHeight(Vector3 p)=>Water?-10:0;public Vector3 GetNormal')
 prefix=prefix.replace('public Vector3 forward=Vector3.forward;','public Vector3 up=Vector3.up;public Vector3 forward=Vector3.forward;')
 prefix=prefix.replace('class BradleyAPC {public Transform transform=new();}','class BradleyAPC {public Transform transform=new();public bool IsDestroyed;public Net net=new();public ulong OwnerID=7;public string PrefabName="tank";public List<Vector3>currentPath=new();public int currentPathIndex=1;public bool pathLooping;public Vector3 destination,finalDestination;public Body myRigidBody=new();public Impact impactDamager=new();public float turning,throttle,leftThrottle,rightThrottle,stoppingDist=2;public int Moves,Brakes;public void DoPhysicsMove(){Moves++;}public void ApplyBrakes(float f){Brakes++;}public void SetMotorTorque(float t,bool right,int mode){}public void SendNetworkUpdate(){}}')
 prefix=prefix[:prefix.index('static class Physics')]
 prefix=prefix.replace('class Collider {public Transform transform=new();','class Collider {public int NativeIdentity;public override int GetHashCode()=>NativeIdentity;public override bool Equals(object value)=>value is Collider other&&other.NativeIdentity==NativeIdentity;public string name="test";public class GameObject{public int layer;}public GameObject gameObject=new();public Transform transform=new();')
 prefix=prefix.replace('public Vector3 ClosestPoint(Vector3 p)=>p-Away;','public Vector3 ClosestPoint(Vector3 p){GeometryPhysics.Closest++;return p-Away;}')
 pieces=[source.split('// BEGIN TANK GEOMETRY ALGORITHMS')[1].split('// END TANK GEOMETRY ALGORITHMS')[0],source.split('// BEGIN TANK GEOMETRY SCHEDULER')[1].split('// END TANK GEOMETRY SCHEDULER')[0]]
 pieces += [motion.member(source,name)for name in ('BindRuntime','GroundRay','Ground','SupportValid','SetPath','Drive','DriveRecovery','Brake','MaintainMotion')]
 pieces.append(re.search(r'^        private bool RuntimeGenerationCurrent.*$',source,re.M).group(0))
 pieces.append((ROOT/'src/shared/RewardFrameBudget.cs').read_text())
 code=(prefix+FIELDS+PROGRAM.replace(' MEMBERS','\n'.join(pieces))).replace('Physics.','GeometryPhysics.')
 code=code.replace('GeometryGeometryPhysics.','GeometryPhysics.')
 with tempfile.TemporaryDirectory(prefix='tank-geometry-budget-')as d:
  w=Path(d);(w/'Program.cs').write_text(code);(w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');(w/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><NoWarn>0649;0169</NoWarn></PropertyGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
