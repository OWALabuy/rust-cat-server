#!/usr/bin/env python3
"""Production convoy cleanup slices with native-tree doubles and real durable journal failures."""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('convoy_journal', ROOT / 'tools/test-convoy-persistence.py')
harness = importlib.util.module_from_spec(spec)
spec.loader.exec_module(harness)
helper = harness.helper

NATIVE = r'''
class Transform{public Vector3 position;}
class BasePlayer:BaseEntity{public bool IsNpc,IsConnected=true;public ulong userID=10;public bool IsDead()=>false;public static List<BasePlayer> activePlayerList=new(),sleepingPlayerList=new();public int Teleports,Dismounts;public bool isMounted,RefuseDismount,DetachedBeforeDismount;public void EnsureDismounted(){Dismounts++;if(!RefuseDismount)isMounted=false;}public new void SetParent(BaseEntity p,bool keep){if(isMounted)DetachedBeforeDismount=true;Parent=p;}public void Teleport(Vector3 p){transform.position=p;Teleports++;}}
class Navigator{public int Stops;public void Stop(){Stops++;}}class Brain{public bool enabled=true;public Navigator Navigator=new();public void SetEnabled(bool value){enabled=value;}}
class ModularCar:BaseEntity{public class CarInventory{public Inventory ModuleContainer=new(),ChassisContainer=new();}public CarInventory Inventory=new();}
class StorageContainer:BaseEntity{public Inventory inventory=new();}class LootableCorpse:BaseEntity{public bool blockBagDrop;}
class DroppedItemContainer:BaseEntity{public Inventory inventory=new();}
struct NavMeshHit{public Vector3 position;}
static class NavMesh{public const int AllAreas=-1;public static bool SamplePosition(Vector3 p,out NavMeshHit hit,float r,int mask){hit=new(){position=p};return true;}}
static class Time{public static int frameCount;}
namespace UnityEngine{static class Random{public static float value=>.5f;public static float Range(float a,float b)=>a;}}
class Timers{public Queue<Action> Calls=new();public void Once(float delay,Action a){Calls.Enqueue(a);}public void Tick(){Time.frameCount++;int count=Calls.Count;while(count-->0)Calls.Dequeue()();}}
class AutoTurret:BaseEntity{}class NPCAutoTurret:AutoTurret{}
class Combat{public bool Accept=true;public int Status=1,Queued,Ended;public object Call(string name,params object[] args){if(name=="QueueEventCleanup"){Queued++;return Accept;}if(name=="EventCleanupStatus")return Status;if(name=="EndEvent"){Ended++;Status=0;return true;}return null;}}
'''
FIELDS = r'''
 Vector3 center;bool unloading,patched=true;int Stops,Chats;bool Direct(BasePlayer p,HitInfo hit)=>p!=null;object road=new(),localDetour;Dictionary<int,object> pushes=new();Combat MobileEventCombat=new();Timers timer=new();
 void CancelConvoyDeployment(){}void StopPatrolDriver(){Stops++;}void SampleMotion(){}string MovementSummary()=>"motion";void ClearCombatZone(){}void ResetBoarding(){}void ResetCoverRecovery(){}void RestoreOwnedContacts(){}void Puts(string s){}void PrintWarning(string s){}void PrintToChat(string s){Chats++;}
 BaseEntity Entity(ulong id)=>live.TryGetValue(id,out var e)?e:null;
'''
TESTS = r'''
 static int checks;static void Check(bool value,string label){if(!value)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
 static Test Fresh(string root,string name){Interface.Oxide.DataDirectory=Path.Combine(root,name);Directory.CreateDirectory(Interface.Oxide.DataDirectory);BasePlayer.activePlayerList.Clear();BasePlayer.sleepingPlayerList.Clear();BaseEntity.All.Clear();BaseEntity.KillCounts.Clear();BaseEntity.KillHook=null;SaveRestore.WipeId="save-a";SaveRestore.IsSaving=false;var p=new Test();p.Init();p.ledger.SaveIdentity=MapIdentity.Current(SaveRestore.SaveCreatedTime,World.Seed,World.Size,SaveRestore.WipeId);p.ledger.Current=new Run{Id="scene",Phase=Phase.Battle,Members=new(){10}};p.CheckpointConvoy(true);BaseEntity.KillHook=e=>p.OnEntityKill(e);return p;}
 BaseEntity Add(ulong id,string kind="part",BaseEntity parent=null){BaseEntity e=kind=="npc"?new ScientistNPC():kind=="car"?new ModularCar():kind=="box"?new StorageContainer():kind=="corpse"?new DroppedItemContainer():new BaseEntity();e.net.ID.Value=id;e.Parent=parent;var r=new Record{Id=id,Token=7,Event="scene",Prefab="owned",Kind=kind,Members=new(){10}};Attach(e,r);if(kind=="npc")Current.Npcs.Add(id);if(kind=="car")Current.Cars.Add(id);return e;}
 static void Drain(Test p){int guard=0;while(p.timer.Calls.Count>0){p.timer.Tick();if(++guard>5000)throw new Exception("cleanup did not stop");}}
 static Test Boot(){var p=new Test();p.Init();return p;}
 public static void Main(string[] args){string root=args[0];
 var p=Fresh(root,"large");for(ulong i=10000;i<110000;i++){var record=new Record{Id=i,Token=7,Event="historic",Prefab="owned",Kind="corpse"};p.ledger.Entities[i]=record;}p.RebuildConvoyViews();p.CheckpointConvoy(true);
 var car=p.Add(1,"car");var module=p.Add(2,"part",car);for(ulong id=3;id<100;id++)p.Add(id,id<27?"npc":"part",module);var corpse=p.Add(200,"corpse");
 var player=new BasePlayer{IsNpc=false,Parent=car};BasePlayer.activePlayerList.Add(player);var snapshot=File.ReadAllBytes(p.ConvoyPath);p.Finish("test");var plan=p.convoyCleanup;
 Check(p.cleaning&&p.Current!=null&&plan.Items.Count==99&&p.MobileEventCombat.Queued==1&&BaseEntity.KillCounts.Count==0,"Finish revokes combat and schedules bounded current-event work without an immediate Kill beside 100000 history records");
 Check(player.Parent==null&&player.Teleports==1&&p.Current.Npcs.Select(p.Entity).Cast<ScientistNPC>().All(n=>!n.Brain.enabled&&n.Brain.Navigator.Stops==1),"initial finish detaches real riders and halts every living guard before yielding");
 p.Finish("duplicate");Check(ReferenceEquals(p.convoyCleanup,plan)&&p.MobileEventCombat.Queued==1,"duplicate Finish retains one plan and one combat cleanup request");
 var otherSlot=(int[])AppDomain.CurrentDomain.GetData("owalabuy.rustserver.reward-frame-budget.v1");if(otherSlot==null){RewardFrameBudget.TryTake(Time.frameCount);otherSlot=(int[])AppDomain.CurrentDomain.GetData("owalabuy.rustserver.reward-frame-budget.v1");}otherSlot[0]=Time.frameCount+1;p.timer.Tick();Check(plan.Items.Count==99,"another plugin's shared slot blocks this frame's Kill");
 int generation=p.cleanupGeneration;while(plan.Items.Count>0){p.timer.Tick();int frame=Time.frameCount;p.ContinueConvoyCleanup(plan);CheckSilent(BaseEntity.KillCounts.GetValueOrDefault(frame)<=1,"same frame only one registered/native leaf Kill");}
 Check(BaseEntity.KillCounts.Values.Sum()==99&&!corpse.IsDestroyed&&p.ledger.Entities.Count==100001,"leaf-before-parent teardown kills 99 exact current entities and preserves all historical/current corpses");
 p.timer.Tick();Check(p.Current!=null&&p.cleaning&&p.cleanupStatus.Contains("waiting"),"local completion retains event while combat cleanup is pending");
 Check(RewardFrameBudget.TryTake(Time.frameCount),"waiting for Mobile cleanup does not reserve its shared work slot");p.MobileEventCombat.Status=0;Drain(p);
 Check(p.Current==null&&!p.cleaning&&p.Chats==1&&p.cleanupSteps==99,"both components must finish before durable next schedule and one end announcement");
 bool snapshotUnchanged=File.ReadAllBytes(p.ConvoyPath).SequenceEqual(snapshot);var replayed=Boot();Check(snapshotUnchanged&&replayed.ledger.Current==null&&replayed.ledger.Entities.Count==100001,"per-item tombstones and final schedule replay through actual journal without rewriting historical snapshot during cleanup");
 Console.WriteLine("Cleanup runtime=net8.0/Linux; history=100000; current=99; nativeKills="+BaseEntity.KillCounts.Values.Sum()+"; maxRegisteredPerFrame="+BaseEntity.KillCounts.Values.Max()+"; preparationMs="+p.cleanupPreparationMs+"; maxSliceMs="+p.maximumCleanupMs+"; journalBytes="+p.convoyJournal.Bytes+" (native doubles, real temporary disk)");

 p=Fresh(root,"late-rider");car=p.Add(1,"car");p.Finish("test");player=new BasePlayer{Parent=car,isMounted=true};BasePlayer.sleepingPlayerList.Add(player);p.MobileEventCombat.Status=0;Drain(p);Check(!player.IsDestroyed&&player.Parent==null&&player.Teleports==1&&player.Dismounts==1&&!player.DetachedBeforeDismount&&!player.isMounted,"a sleeper boarding between slices is detached immediately before native parent destruction");
 p=Fresh(root,"dismount-refused");car=p.Add(1,"car");p.Finish("test");player=new BasePlayer{Parent=car,isMounted=true,RefuseDismount=true};p.timer.Tick();Check(p.convoyCleanup.Failed&&!car.IsDestroyed&&!player.IsDestroyed&&player.Parent==car&&p.Current!=null,"failed forced dismount prevents native carrier destruction and retains protection");
 p=Fresh(root,"nested-rider");car=p.Add(1,"car");BaseEntity middle=car;for(int depth=0;depth<20;depth++)middle=new BaseEntity{Parent=middle};player=new BasePlayer{Parent=middle};BasePlayer.activePlayerList.Add(player);p.Finish("test");Check(player.Parent!=null,"initial global ownership lookup does not guess through an unregistered twenty-level hierarchy");p.MobileEventCombat.Status=0;Drain(p);Check(!player.IsDestroyed&&player.Parent==null&&player.Teleports==1,"exact controlled subtree detaches every real descendant beyond the ordinary ownership walk bound");
 p=Fresh(root,"kept-descendant");car=p.Add(1,"car");middle=new BaseEntity{Parent=car};var keptBody=p.Add(2,"corpse",middle);var historical=p.ledger.Entities[2];p.UnindexConvoyRecord(historical);historical.Event="past-event";p.IndexConvoyRecord(historical);((DroppedItemContainer)keptBody).inventory.itemList.Add(777);p.Finish("test");p.MobileEventCombat.Status=0;Drain(p);Check(!keptBody.IsDestroyed&&keptBody.Parent==null&&((DroppedItemContainer)keptBody).inventory.itemList.SequenceEqual(new[]{777})&&ReferenceEquals(p.ledger.Entities[2],historical)&&p.Current==null,"exact historical corpse bag nested under an unregistered carrier child keeps its loot and protection after parent cleanup");
 p=Fresh(root,"unproven-descendant");car=p.Add(1,"car");middle=new BaseEntity{Parent=car};keptBody=p.Add(2,"corpse",middle);keptBody.OwnerID=99;p.Finish("test");p.MobileEventCombat.Status=0;Drain(p);Check(keptBody.Parent==middle,"changed corpse token never inherits retention authorization from its carrier");
 p=Fresh(root,"replacement");car=p.Add(1,"car");p.Finish("test");var replacement=new BaseEntity();replacement.net.ID.Value=1;p.live[1]=replacement;p.timer.Tick();Check(p.convoyCleanup.Failed&&!replacement.IsDestroyed&&!car.IsDestroyed&&p.Current!=null&&p.ledger.Entities.ContainsKey(1),"same UID replacement entity pauses cleanup without deleting original ownership");
 p=Fresh(root,"record-replacement");car=p.Add(1,"car");p.Finish("test");var changed=new Record{Id=1,Token=7,Event="scene",Kind="car",Prefab="owned"};p.ledger.Entities[1]=changed;p.timer.Tick();Check(p.convoyCleanup.Failed&&!car.IsDestroyed&&ReferenceEquals(p.ledger.Entities[1],changed),"same fields with a different record object do not inherit cleanup authorization");
 p=Fresh(root,"hierarchy");car=p.Add(1,"car");module=p.Add(2,"part",car);p.Finish("test");module.Parent=null;p.timer.Tick();Check(p.convoyCleanup.Failed&&!module.IsDestroyed&&!car.IsDestroyed&&p.Current!=null,"changed registered hierarchy pauses instead of trusting stale leaf order");
 p=Fresh(root,"identity");car=p.Add(1,"car");p.Finish("test");car.OwnerID=9;p.timer.Tick();Check(p.convoyCleanup.Failed&&!car.IsDestroyed&&p.Current!=null,"changed ownership token fails closed with scene retained");
 p=Fresh(root,"mutated-record");car=p.Add(1,"car");p.Finish("test");p.ledger.Entities[1].Token=9;car.OwnerID=9;p.timer.Tick();Check(p.convoyCleanup.Failed&&!car.IsDestroyed&&p.Current!=null,"mutating original record and entity together cannot change the frozen cleanup token");
 p=Fresh(root,"independent-kill");car=p.Add(1,"npc");p.Finish("test");car.Kill();p.MobileEventCombat.Status=0;Drain(p);Check(p.Current==null&&p.ledger.Entities.Count==0,"independently destroyed exact NPC record retires without inheriting a replacement or blocking cleanup");
 p=Fresh(root,"map");car=p.Add(1,"car");p.Finish("test");SaveRestore.WipeId="save-b";p.timer.Tick();Check(p.convoyCleanup.Failed&&!car.IsDestroyed&&p.Current!=null,"same seed new archive stops queued cleanup before native access or tombstones");SaveRestore.WipeId="save-a";
 p=Fresh(root,"old-event");car=p.Add(1,"car");p.Finish("test");plan=p.convoyCleanup;p.ledger.Current=new Run{Id="new"};p.timer.Tick();Check(!car.IsDestroyed&&p.Current.Id=="new"&&p.cleanupSteps==0,"old callback cannot act on a replacement event");
 p=Fresh(root,"native-reentry");car=p.Add(1,"car");p.Finish("test");string reentryJournal=Path.ChangeExtension(p.ConvoyPath,".journal");var reentryEvidence=File.ReadAllBytes(reentryJournal);BaseEntity.KillHook=e=>{p.OnEntityKill(e);p.ledger.Current=new Run{Id="replacement"};};p.timer.Tick();Check(p.Current.Id=="replacement"&&p.cleanupSteps==0&&File.ReadAllBytes(reentryJournal).SequenceEqual(reentryEvidence),"native Kill re-entry replacing the scene prevents old callback persistence or schedule completion");
 p=Fresh(root,"save-pause");car=p.Add(1,"car");p.Finish("test");SaveRestore.IsSaving=true;p.timer.Tick();Check(!car.IsDestroyed&&p.convoyCleanup.Items.Count==1,"server save pauses native removals");SaveRestore.IsSaving=false;p.MobileEventCombat.Status=0;Drain(p);Check(car.IsDestroyed&&p.Current==null,"save completion resumes same cleanup plan");
 p=Fresh(root,"disk-start");car=p.Add(1,"car");string journal=Path.ChangeExtension(p.ConvoyPath,".journal");var evidence=File.ReadAllBytes(journal);using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))p.Finish("test");Check(p.convoyCleanup.Failed&&!p.healthy&&!car.IsDestroyed&&p.Current!=null&&File.ReadAllBytes(journal).SequenceEqual(evidence),"actual initial append failure preserves live entity, scene and prior durable evidence");
 p=Fresh(root,"disk-step");car=p.Add(1,"car");module=p.Add(2,"part",car);p.Finish("test");journal=Path.ChangeExtension(p.ConvoyPath,".journal");evidence=File.ReadAllBytes(journal);using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))p.timer.Tick();Check(module.IsDestroyed&&!car.IsDestroyed&&p.convoyCleanup.Failed&&p.Current!=null&&p.convoyCleanup.Items.Count==2&&File.ReadAllBytes(journal).SequenceEqual(evidence),"actual tombstone append failure stops before next entity and keeps Current plus durable pre-Kill evidence");
 var cold=Boot();Check(cold.healthy&&cold.Current!=null&&cold.ledger.Entities.Count==2,"reload replays failed-slice evidence without re-crediting or inventing completed cleanup");
 p=Fresh(root,"native-fault");car=p.Add(1,"car");car.RefuseKill=true;p.Finish("test");p.timer.Tick();Check(p.convoyCleanup.Failed&&p.ledger.Entities.ContainsKey(1)&&p.Current!=null,"native Kill failure retains registration and scene");
 p=Fresh(root,"combat-fault");car=p.Add(1,"car");p.Finish("test");p.MobileEventCombat.Status=-1;Drain(p);Check(car.IsDestroyed&&p.Current!=null&&p.cleaning&&p.convoyCleanup.Failed&&p.Chats==0,"combat cleanup failure never publishes successful scene completion");
 p=Fresh(root,"completion-failure");car=p.Add(1,"car");p.Finish("test");p.MobileEventCombat.Status=0;p.timer.Tick();journal=Path.ChangeExtension(p.ConvoyPath,".journal");evidence=File.ReadAllBytes(journal);using(var held=new FileStream(journal,FileMode.Open,FileAccess.ReadWrite,FileShare.None))p.timer.Tick();Check(car.IsDestroyed&&p.convoyCleanup.Failed&&p.Current!=null&&p.cleaning&&p.Chats==0&&File.ReadAllBytes(journal).SequenceEqual(evidence),"failed final schedule restores Current in memory and never announces successful completion");
 p=Fresh(root,"protection");car=p.Add(1,"npc");var member=new BasePlayer{userID=10};var outside=new BasePlayer{userID=20};var turret=new AutoTurret{OwnerID=10};var hit=new HitInfo{Initiator=member};Check(p.Fighter(member)&&!p.Fighter(outside)&&p.GuardAttack(car,p.ledger.Entities[1],hit)&&p.TeamTurret(turret),"ordinary battle member and team turret retain their established permissions before cleanup");var box=p.Add(2,"box");var body=p.Add(3,"corpse");p.Current.Phase=Phase.Looting;p.Current.LootUntil=2000;Check(p.Loot(member,box)==null&&p.Loot(member,body)==null,"authorized open cargo and historical corpse loot work before cleanup");p.Finish("test");Check(!p.Fighter(member)&&!p.TeamTurret(turret)&&!p.GuardAttack(car,p.ledger.Entities[1],hit)&&(bool)p.Loot(member,box)==false&&p.Loot(member,body)==null,"cleanup closes combat and live cargo while retaining authorized historical corpse access");p.Current.Phase=Phase.Battle;Check(!p.Fighter(member)&&!p.TeamTurret(turret)&&!p.GuardAttack(car,p.ledger.Entities[1],hit),"cleaning gate denies combat even while the durable original phase remains Battle");
 p=Fresh(root,"reject-combat");car=p.Add(1,"npc");p.MobileEventCombat.Accept=false;p.Finish("test");Check(p.convoyCleanup.Failed&&p.Current!=null&&!car.IsDestroyed&&!((ScientistNPC)car).Brain.enabled,"rejected combat queue still stops local guard AI and retains protected scene");
 p=Fresh(root,"maintenance");car=p.Add(1,"car");module=p.Add(2,"part",car);p.Finish("normal");plan=p.convoyCleanup;middle=car;for(int depth=0;depth<20;depth++)middle=new BaseEntity{Parent=middle};player=new BasePlayer{Parent=middle};p.unloading=true;p.Finish("unload",true);Check(car.IsDestroyed&&module.IsDestroyed&&p.Current==null&&p.MobileEventCombat.Ended==1&&!player.IsDestroyed&&player.Parent==null,"unload drains synchronously using original EndEvent and cancels pending frame plans");long before=p.cleanupSteps;p.timer.Tick();Check(p.cleanupSteps==before&&p.Current==null,"old frame callback after synchronous drain cannot submit further work");
 p=Fresh(root,"maintenance-dismount-failure");car=p.Add(1,"car");var frozen=p.Add(2,"npc",car) as ScientistNPC;player=new BasePlayer{Parent=car,isMounted=true,RefuseDismount=true};BasePlayer.activePlayerList.Add(player);p.unloading=true;bool dismountFailed=false;try{p.Finish("unload",true);}catch{dismountFailed=true;}Check(dismountFailed&&p.cleaning&&p.Current!=null&&!frozen.Brain.enabled&&!car.IsDestroyed,"synchronous maintenance dismount failure keeps its scene closed and guards stopped");
 p=Fresh(root,"overflow");for(ulong i=1;i<=2049;i++)p.Add(i);p.Finish("test");Check(p.convoyCleanup.Failed&&p.Current!=null&&p.ledger.Entities.Count==2049&&BaseEntity.KillCounts.Count==0,"oversize cleanup plan keeps exact ownership for maintenance and never starts an unbounded queue");
 Console.WriteLine("PASS "+checks+" production cleanup/real-file failure/lifecycle checks");
 }
 static void CheckSilent(bool yes,string label){if(!yes)throw new Exception(label);}
}
'''

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='/tmp/meteor-dotnet/dotnet')
    args = parser.parse_args()
    source = (ROOT / 'src/plugins/ConvoyEvent.cs').read_text()
    prefix = harness.CODE[:harness.CODE.index(' static int checks;')]
    prefix = prefix.replace('public float magnitude=>throw', 'public static Vector3 up=>new(0,1,0);public static Vector3 right=>new(1,0,0);public static Vector3 operator+(Vector3 a,Vector3 b)=>new(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator*(Vector3 a,float b)=>new(a.x*b,a.y*b,a.z*b);public float magnitude=>throw')
    prefix = prefix.replace('class BaseEntity:BaseNetworkable{public string PrefabName="owned";public ulong OwnerID=7;public BaseEntity Parent;public BaseEntity GetParentEntity()=>Parent;}', r'''class BaseEntity:BaseNetworkable{public static List<BaseEntity> All=new();public static Dictionary<int,int> KillCounts=new();public static Action<BaseNetworkable> KillHook;public bool IsDestroyed,RefuseKill;public string PrefabName="owned";public ulong OwnerID=7;public Transform transform=new();public BaseEntity Parent;public BaseEntity(){All.Add(this);}public BaseEntity GetParentEntity()=>Parent;public void SetParent(BaseEntity parent,bool keep){Parent=parent;}public T[] GetComponentsInChildren<T>(bool inactive)where T:BaseEntity=>All.OfType<T>().Where(e=>Under(e,this)).ToArray();static bool Under(BaseEntity e,BaseEntity root){for(;e!=null;e=e.Parent)if(ReferenceEquals(e,root))return true;return false;}public void Kill(){if(RefuseKill)return;IsDestroyed=true;KillCounts[Time.frameCount]=KillCounts.GetValueOrDefault(Time.frameCount)+1;KillHook?.Invoke(this);foreach(var e in All.Where(x=>ReferenceEquals(x.Parent,this)&&!x.IsDestroyed).ToArray())e.Kill();}}''')
    prefix = prefix.replace('class ScientistNPC:BaseEntity{}', 'class ScientistNPC:BasePlayer{public Brain Brain=new();public ScientistNPC(){IsNpc=true;}}')
    prefix = prefix.replace('public List<int> itemList=new();', 'public List<int> itemList=new();public void Clear(){itemList.Clear();}')
    prefix = prefix.replace('public static string WipeId="save-a";', 'public static string WipeId="save-a";public static bool IsSaving;')
    prefix = prefix.replace('void Finish(string reason){Finishes++;}', '').replace('bool GuardAttack(BaseEntity e,Record r,HitInfo hit)=>AttackAllowed;', '')
    prefix = prefix.replace('class HitInfo{}','class HitInfo{public BaseEntity Initiator;public BasePlayer InitiatorPlayer=>Initiator as BasePlayer;}')
    prefix = prefix.replace('public static Vector3 up=>','public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.y-b.y)*(a.y-b.y)+(a.z-b.z)*(a.z-b.z));public static Vector3 up=>')
    prefix = prefix.replace('class Test{', NATIVE + '\nclass Test{')
    prefix = prefix.replace(' MEMBERS', FIELDS + '\n MEMBERS')
    pieces = [source[source.index('        public enum Phase'):source.index('        public sealed class Record')]]
    pieces[0] = '\n'.join(line for line in pieces[0].splitlines() if 'private TierSpec CurrentTier =>' not in line)
    pieces += [helper.member(source, access + ' sealed class ' + name) for access, name in (('public','Record'),('public','Ledger'),('public','Settings'),('private','ConvoyState'),('private','CargoJson'))]
    names = ('Init','BindConvoyMap','Save','MarkConvoyRecord','RemoveConvoyRecord','SetCombatEvent','ConvoyMetadata','FiniteConvoy','ConvoyTier','ValidateConvoyState','ValidateConvoyRecord','ValidateConvoyLedger','OpenConvoyJournal','WriteConvoySnapshot','CheckpointConvoy','Attach','FindExact','Find','OnEntityKill','Schedule','PlayerEndMessage','Fighter','Loot','TeamTurret','GuardAttack')
    for name in names:
        match = re.search(r'^        private (?:static )?[\w<>?,.]+\s+' + name + r'\(', source, re.M)
        pieces.append(helper.member(source, source[match.start():source.index('(',match.start())+1].strip()))
    pieces.append(source.split('// BEGIN CONVOY EVENT VIEWS')[1].split('\n',1)[1].split('// END CONVOY EVENT VIEWS')[0])
    pieces.append(source[source.index('        private sealed class ConvoyCleanupItem'):source.index('        private void OnServerSave()')])
    pieces += [(ROOT / ('src/shared/'+name+'.cs')).read_text() for name in ('RecordJournal','MapIdentity','RewardFrameBudget')]
    with tempfile.TemporaryDirectory(prefix='convoy-cleanup-') as directory:
        work=Path(directory)
        (work/'Program.cs').write_text(prefix.replace(' MEMBERS','\n'.join(pieces))+TESTS)
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        references=''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in (ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll',ROOT/'RustDedicated_Data/Managed/Rust.Global.dll'))
        (work/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0414</NoWarn></PropertyGroup><ItemGroup>'+references+'</ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)

if __name__ == '__main__':
    main()
