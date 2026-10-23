#!/usr/bin/env python3
"""Execute production Dome Spawn/Finish/queue fences with reentrant native doubles."""
import argparse,importlib.util,subprocess,tempfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('members',ROOT/'tools/test-zao-pills-rewards.py');helper=importlib.util.module_from_spec(spec);spec.loader.exec_module(helper)
CODE=r'''
using System;using System.Linq;using System.Globalization;using System.Collections.Generic;
class JsonIgnoreAttribute:Attribute{}
struct Vector3{public float x,y,z;public static float Distance(Vector3 a,Vector3 b)=>0;}
struct Quaternion{public static Quaternion identity=>new();}
static class SaveRestore{public static DateTime SaveCreatedTime=new(2026,10,23,1,2,3,DateTimeKind.Utc);public static string WipeId="world";}
static class World{public static uint Seed=17,Size=4250;}
class ID{public ulong Value;}class Net{public ID ID=new();}class Transform{public Vector3 position;}
class BaseEntity{public Net net=new();public bool IsDestroyed,enableSaving;public ulong OwnerID;public string PrefabName;public Transform transform=new();public BaseEntity creatorEntity;public int Kills;public Action OnSpawn,OnKill;public void Spawn(){OnSpawn?.Invoke();}public void Kill(){Kills++;IsDestroyed=true;OnKill?.Invoke();}public T GetComponent<T>()where T:new()=>new();}
class LootContainer:BaseEntity{public float minSecondsBetweenRefresh,maxSecondsBetweenRefresh;public void SpawnLoot(){}public void CancelInvoke(Action a){}}
class HackableLockedCrate:LootContainer{public bool shouldDecay,shouldParent;}
class PatrolHelicopter:BaseEntity{public int maxCratesToSpawn;}
class Target{public BasePlayer ply;}class PatrolHelicopterAI{public List<Target> _targetList=new();public BasePlayer strafe_target;public Vector3 destination;public int _currentState;public void ExitCurrentState(){}public void State_Move_Enter(Vector3 p){}}
class BaseNavigator{public enum NavigationSpeed{Normal}public Action Callback;public bool SetDestination(Vector3 p,NavigationSpeed s){Callback?.Invoke();return true;}}class Brain{public BaseNavigator Navigator=new();}class ScientistNPC:BaseEntity{public Brain Brain=new();}class HelicopterDebris:BaseEntity{public Action Cooled;public void OnCooledDown(){Cooled?.Invoke();}}class LockedByEntCrate:LootContainer{public void SetLockingEnt(object o){}}
class FakeHarmony{public void UnpatchAll(string s){}}
class BasePlayer{public ulong userID;public static BasePlayer FindByID(ulong id)=>new(){userID=id};}
class NativeServer{public Func<string,Vector3,BaseEntity> Create;public BaseEntity CreateEntity(string p,Vector3 v,Quaternion q)=>Create(p,v);}
static class GameManager{public static NativeServer server=new();}
class Plugin{public int Register,Cancel,Release;public Action<string> Callback;public object Call(string n,params object[] args){if(n=="RegisterEventCrate")Register++;if(n=="CancelEventCrate")Cancel++;if(n=="ReleaseEventCrate")Release++;Callback?.Invoke(n);return new Dictionary<string,object>{{"ok",true}};}}
static class UnityEngine{public static class Random{public static float value=>.5f;}}
class DomeEvent{
 MEMBERS
 static DomeEvent instance;Ledger ledger=new();Session Current=>ledger.Current;Dictionary<BaseEntity,Claim> pending=new();Dictionary<ulong,BaseEntity> live=new();Plugin OilRigCards=new();bool unloading,cleaning;int Saves,Zones,Hides,CrateSets,Notices;ulong next=100;double Now=>100;
 bool mapBound,bindingMap,domeRetired,domeIdentityRetryPending;int domeIdentityRetryGeneration;long domeBirth;int domeSeed,domeSize;string domeWipe,domeIdentity;
 const string PatchId="fixture";FakeHarmony harmony=new();HashSet<ulong>uiPlayers=new();Dictionary<int,int>containerOwners=new(),entityContainers=new(),eventClaimIds=new(),eventMarkerIds=new(),uiTexts=new();Dictionary<BaseEntity,Claim>sourceHistory=new();Dictionary<BaseEntity,double>sourceRemovalAfter=new();Dictionary<ulong,double>boundarySince=new();void PrintWarning(string s){}int Quarantines,MarkerKills,Checkpoints,Boundary;bool storageHealthy=true;void QuarantineRetained(){Quarantines++;}void KillMarkers(){MarkerKills++;}bool CheckpointDome(bool force=false){Checkpoints++;return true;}bool Fighter(BasePlayer p)=>true;bool Within(Vector3 p)=>false;Vector3 Pos(object p)=>new();bool BoundaryTimedOut(ulong id){Boundary++;return false;}class Settings{public class LayoutData{public object Helicopter;}public LayoutData Layout=new();}Settings settings=new();bool generatingNpcs;
 Action<BaseEntity> CreateHook,SpawnHook;Action SetCrateHook,ZoneHook;Queue<Action> nextTicks=new();
 void NextTick(Action a)=>nextTicks.Enqueue(a);void RunNext(){while(nextTicks.Count>0)nextTicks.Dequeue()();}
 bool Save(){if(!DomeWorldMatches())return false;Saves++;return true;}void MarkClaim(Claim c){}void TrackDomeClaim(Claim c)=>ledger.Entities[c.Id]=c;void IndexContainers(BaseEntity e){}void RemoveClaim(ulong id,Claim c){if(ledger.Entities.TryGetValue(id,out var old)&&ReferenceEquals(old,c))ledger.Entities.Remove(id);}
 void Puts(string s){}void Say(string s){Notices++;}string PlayerEndMessage(string s)=>s;void StopScientistDeployment(){}void HideUi(BasePlayer p){Hides++;}
 IEnumerable<Claim>DomeClaims(string id)=>ledger.Entities.Values.Where(c=>c.EventId==id);static bool IsBox(Kind k)=>k==Kind.InsideBox||k==Kind.TopBox||k==Kind.HeliBox;
 void RemoveZone(){if(DomeWorldMatches()){Zones++;ZoneHook?.Invoke();}}void SetCrate(HackableLockedCrate c,bool a,bool b){CrateSets++;SetCrateHook?.Invoke();}
 void PrepareLocalFlight(PatrolHelicopterAI a,Vector3 b){}Vector3 FlightDestination(Vector3 p)=>p;Vector3 center;
 BaseEntity Create(string prefab,Vector3 pos){var e=new HackableLockedCrate{PrefabName=prefab};e.OnSpawn=()=>{e.net.ID.Value=++next;SpawnHook?.Invoke(e);if(pending.TryGetValue(e,out var c)&&DomeWorldMatches()&&(c.SpawnContext==null||DomeContextMatches(c.SpawnContext)))Attach(e,c);};Created=e;CreateHook?.Invoke(e);return e;}BaseEntity Created;
 static DomeEvent Fresh(){SaveRestore.SaveCreatedTime=new DateTime(2026,10,23,1,2,3,DateTimeKind.Utc);SaveRestore.WipeId="world";World.Seed=17;World.Size=4250;var p=new DomeEvent();instance=p;p.ledger.Epoch="epoch";p.ledger.Current=new Session{Id="scene",Phase=Phase.Waiting,Members=new(){1}};p.domeIdentity=p.ledger.SaveIdentity=CurrentSaveIdentity();p.domeBirth=SaveRestore.SaveCreatedTime.Ticks;p.domeSeed=17;p.domeSize=4250;p.domeWipe="world";p.mapBound=true;GameManager.server.Create=p.Create;return p;}
 void ReplaceScene()=>ledger.Current=new Session{Id="scene",Phase=Phase.Waiting,Members=new(){1}};
 static int checks;static void Check(bool b,string s){if(!b)throw new Exception(s);checks++;}
 static bool Reject(Action action){try{action();return false;}catch(InvalidOperationException){return true;}}
 public static void Main(){var p=Fresh();var entity=p.Spawn("crate",new(),Kind.InsideBox,true);Check(entity!=null&&p.Saves==1&&p.ledger.Entities.Count==1&&p.OilRigCards.Register==1&&p.pending.Count==0,"normal exact spawn registers and persists once");
 foreach(string stage in new[]{"create","register","spawn","flags"})foreach(bool newMap in new[]{false,true}){p=Fresh();Action change=()=>{if(newMap)SaveRestore.WipeId="other";else p.ReplaceScene();};if(stage=="create")p.CreateHook=e=>change();if(stage=="register")p.OilRigCards.Callback=n=>{if(n=="RegisterEventCrate")change();};if(stage=="spawn")p.SpawnHook=e=>change();if(stage=="flags")p.SetCrateHook=change;int before=p.Saves;Check(Reject(()=>p.Spawn("crate",new(),Kind.InsideBox,true)),"native "+stage+" context replacement rejects old spawn (newMap="+newMap+")");Check(p.Current.Phase==Phase.Waiting&&p.Notices==0,"old spawn cannot finish replacement scene at "+stage);if(newMap)Check(p.Created.Kills==0&&p.OilRigCards.Cancel==0,"wrong map never cancels or kills old returned object at "+stage);if(stage=="spawn")Check(p.ledger.Entities.Count==0&&p.Saves==0,"controlled pending callback cannot attach/persist into replacement scene");}
 p=Fresh();var old=p.CaptureDomeContext();var npc=new HackableLockedCrate{PrefabName="crate"};var c=p.Prepare(npc,Kind.Npc);npc.net.ID.Value=800;p.ReplaceScene();Check(Reject(()=>p.Attach(npc,c))&&p.Saves==0&&p.ledger.Entities.Count==0,"direct late controlled Attach rejects captured original Session even with identical event ID");
 p=Fresh();entity=p.Spawn("crate",new(),Kind.InsideBox,true);p.Saves=0;p.OilRigCards.Callback=n=>{if(n=="ReleaseEventCrate")SaveRestore.WipeId="other";};p.Finish(false,"test");Check(entity.Kills==0&&p.Zones==0&&p.Saves==1,"Finish rechecks map after release before Kill/EraseZone/final save");
 p=Fresh();entity=p.Spawn("crate",new(),Kind.InsideBox,true);p.OilRigCards.Callback=n=>{if(n=="ReleaseEventCrate")p.ReplaceScene();};p.Finish(false,"test");Check(entity.Kills==0&&p.Zones==0&&p.Current.Phase==Phase.Waiting,"Finish cannot kill or erase a same-ID replacement Session after release callback");
 p=Fresh();var second=p.Spawn("crate",new(),Kind.TopBox,true);entity=p.Spawn("crate",new(),Kind.InsideBox,true);second.OnKill=()=>p.ReplaceScene();p.Finish(false,"test");Check(second.Kills==1&&entity.Kills==0&&p.Zones==0,"native Kill callback replacing scene stops remaining cleanup and zone removal");
 p=Fresh();old=p.CaptureDomeContext();int callbacks=0;p.QueueDome(old,()=>callbacks++);p.ReplaceScene();p.RunNext();p.QueueDome(old,()=>callbacks++);p.RunNext();Check(callbacks==0,"entry-captured late queue/catch cannot schedule against replacement scene");
 p=Fresh();old=p.CaptureDomeContext();var replacement=Fresh();Check(!p.DomeWorldMatches()&&!p.DomeContextMatches(old)&&!p.Save(),"a replaced plugin host invalidates every old common world gate");
 p=Fresh();p.Current.Phase=Phase.Scientists;var scientist=new ScientistNPC{PrefabName="npc"};var owned=p.Prepare(scientist,Kind.Npc);scientist.net.ID.Value=801;p.Attach(scientist,owned);p.Current.Npcs.Add(801);scientist.Brain.Navigator.Callback=p.ReplaceScene;Check(Reject(()=>p.CheckEnemies())&&p.Boundary==0&&p.Current.Phase==Phase.Waiting,"ordinary scientist navigation return rejects replacement before boundary state or new-scene cancellation");
 p=Fresh();p.Current.Phase=Phase.Looting;var debris=new HelicopterDebris{PrefabName="debris"};owned=p.Prepare(debris,Kind.Debris);debris.net.ID.Value=802;p.Attach(debris,owned);owned.Quarantined=true;debris.Cooled=p.ReplaceScene;p.RestoreQuarantine();Check(owned.Quarantined&&p.Checkpoints==0,"native debris restore callback cannot clear quarantine/checkpoint a replacement scene");
 p=Fresh();p.Current.Phase=Phase.Looting;p.ZoneHook=p.ReplaceScene;p.Unload();Check(p.Zones==1&&p.Quarantines==0&&p.MarkerKills==0&&p.Checkpoints==0&&p.domeRetired&&!p.mapBound,"EraseZone callback replacement stops old unload before quarantine/markers/save and still retires host");
 p=Fresh();var cached=new BaseEntity{PrefabName="npc"};p.sourceHistory[cached]=new Claim{Kind=Kind.Npc,EventId="scene"};Check(p.SourceEntity(cached)!=null,"current cached source remains recognized");SaveRestore.WipeId="replacement";Check(p.SourceEntity(cached)==null,"wrong-world cached source cannot bypass the common map fence");
 Console.WriteLine("PASS: "+checks+" production Dome native-return/session/UID/cleanup fences; native operations are doubles");}
}
'''
def main():
 a=argparse.ArgumentParser(description=__doc__);a.add_argument('--dotnet',default='/tmp/meteor-dotnet/dotnet');args=a.parse_args();s=(ROOT/'src/plugins/DomeEvent.cs').read_text();pieces=[s.split('// BEGIN DOME PURE RULES')[1].split('\n',1)[1].split('// END DOME PURE RULES')[0]]
 pieces += [helper.member(s,'private sealed class '+n)for n in ('Claim','Ledger','DomeContext')]
 pieces.append('private enum Kind'+s.split('private enum Kind',1)[1].split('\n',1)[0])
 for prefix in ('private static string CurrentSaveIdentity(','private bool DomeWorldMatches(','private DomeContext CaptureDomeContext(','private bool DomeContextMatches(','private void RequireDomeContext(','private void QueueDome(Action','private void QueueDome(DomeContext','private Claim Find(','private BaseEntity Entity(','private Claim Prepare(','private void Attach(','private BaseEntity Spawn(','private static bool CardOk(','private void Finish(','private void CheckEnemies(','private void RestoreQuarantine(','private void Unload(','private void CancelDomeIdentityRetry(','private Claim SourceEntity('):pieces.append(helper.member(s,prefix))
 pieces.append((ROOT/'src/shared/MapIdentity.cs').read_text());code=CODE.replace(' MEMBERS','\n'.join(pieces))
 with tempfile.TemporaryDirectory(prefix='dome-native-context-')as folder:
  w=Path(folder);(w/'Program.cs').write_text(code);(w/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>');dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll';(w/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649;0169;0414</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>');subprocess.run([args.dotnet,'run','--project',str(w/'Test.csproj'),'--verbosity','quiet'],check=True)
if __name__=='__main__':main()
