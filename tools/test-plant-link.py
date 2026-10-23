#!/usr/bin/env python3
"""Run extracted PlantLink batch/geometry methods against inventory/game stand-ins.

Also check installed game IL metadata. No server commands, physics or live patches.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SOURCE = (ROOT / 'src/plugins/PlantLink.cs').read_text()


def member(name):
    match = re.search(r'^        private (?:static )?[^\n]+? ' + name + r'\(', SOURCE, re.M)
    if not match:
        raise AssertionError(name)
    start = match.start()
    brace = SOURCE.find('{', match.end())
    arrow = SOURCE.find('=>', match.end())
    if 0 <= arrow < brace:
        return SOURCE[start:SOURCE.index(';', arrow) + 1]
    end, depth = brace + 1, 1
    while depth:
        depth += (SOURCE[end] == '{') - (SOURCE[end] == '}')
        end += 1
    return SOURCE[start:end]


assert 'BaseNetworkable.serverEntities' not in member('FindFloor')
assert 'building.decayEntities' in member('FindFloor')

STUBS = r'''
using System;using System.Collections.Generic;using System.Linq;using System.Reflection;using System.Globalization;
struct Vector2 { public float x,y; public Vector2(float x,float y){this.x=x;this.y=y;} public float sqrMagnitude=>x*x+y*y; public static Vector2 operator -(Vector2 a,Vector2 b)=>new Vector2(a.x-b.x,a.y-b.y);public static Vector2 operator +(Vector2 a,Vector2 b)=>new Vector2(a.x+b.x,a.y+b.y);public static Vector2 operator *(Vector2 a,float t)=>new Vector2(a.x*t,a.y*t);public static float Dot(Vector2 a,Vector2 b)=>a.x*b.x+a.y*b.y;public static float Distance(Vector2 a,Vector2 b)=>(float)Math.Sqrt((a-b).sqrMagnitude); }
struct Vector3 {public float x,y,z;public Vector3(float x,float y,float z){this.x=x;this.y=y;this.z=z;}public static Vector3 zero=>default;public static Vector3 up=>new Vector3(0,1,0);public static Vector3 down=>new Vector3(0,-1,0);public static Vector3 operator +(Vector3 a,Vector3 b)=>new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);public static Vector3 operator -(Vector3 a,Vector3 b)=>new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);public static Vector3 operator *(Vector3 a,float t)=>new Vector3(a.x*t,a.y*t,a.z*t);public static float SqrMagnitude(Vector3 a)=>a.x*a.x+a.y*a.y+a.z*a.z;public static float Distance(Vector3 a,Vector3 b)=>(float)Math.Sqrt(SqrMagnitude(a-b));}
struct Quaternion { public float AngleValue;public static float Angle(Quaternion a,Quaternion b)=>Math.Abs(a.AngleValue-b.AngleValue); }
struct Ray {public Ray(Vector3 a,Vector3 b){} }
static class Mathf {public static float Clamp01(float t)=>Math.Max(0,Math.Min(1,t));}
static class Time {public static float realtimeSinceStartup=100;public static int frameCount;}
class Transform {public Vector3 position;public Quaternion rotation;public Vector3 TransformPoint(Vector3 p)=>position+p;}
class Network {public ID ID=new ID();}class ID {public ulong Value;}
class SwapList<T>:System.Collections.Generic.IEnumerable<T> {readonly List<T> values=new();public int Count=>values.Count;public void Add(T x)=>values.Add(x);public void Clear()=>values.Clear();public bool Remove(T x){int i=values.IndexOf(x);if(i<0)return false;values[i]=values[values.Count-1];values.RemoveAt(values.Count-1);return true;}public IEnumerator<T> GetEnumerator(){for(int i=0;i<values.Count;i++)yield return values[i];}System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();}
class BaseNetworkable {public static SwapList<BaseEntity> serverEntities=new SwapList<BaseEntity>();}
class BuildingManager {public static BuildingManager server=new();public class Building {public uint ID;public IEnumerable<BaseEntity> decayEntities;}readonly Dictionary<uint,Building> buildings=new();public Building GetBuilding(uint id){if(!buildings.TryGetValue(id,out var b))buildings[id]=b=new Building{ID=id};b.decayEntities=BaseNetworkable.serverEntities.Where(e=>!(e is PlanterBox p)||p.buildingID==id);return b;}}
class BaseEntity {public bool IsDestroyed;public Transform transform=new Transform();public Network net=new Network();public BaseEntity Parent;public virtual BaseEntity GetParentEntity()=>Parent;}
class Cupboard {public bool Authorized=true;public bool IsAuthed(BasePlayer p)=>Authorized;}
class PlanterBox:BaseEntity {public bool Allowed=true,Supported=true,PlantPot;public uint buildingID=1;public float Height;public Cupboard TC=new Cupboard();public List<BaseEntity> children=new List<BaseEntity>();public Socket_Base[] Sockets=Enumerable.Range(0,3).Select(i=>new Socket_Base{worldPosition=new Vector3(i*.1f,0,0)}).ToArray();public HashSet<Socket_Base> Occupied=new HashSet<Socket_Base>();public Vector2[] Polygon;public bool IsOccupied(Socket_Base s)=>Occupied.Contains(s);public Cupboard GetBuildingPrivilege()=>TC;}
class PlanterBoxStatic:PlanterBox{}
class Socket_Base {public bool female=true;public Vector3 worldPosition;}
class ItemInfo {public string shortname="seed.pumpkin";}
class InstanceData {public int dataInt;}
class ItemContainer {public List<Item> itemList=new List<Item>();public bool Reject;}
class Inventory {public ItemContainer containerBelt=new ItemContainer(),containerMain=new ItemContainer();public Item Backpack;public Item GetBackpackWithInventory()=>Backpack;}
class BasePlayer:BaseEntity {public ulong userID=1;public bool IsConnected=true,IsNpc,Dead,IsInCreativeMode;public bool IsDead()=>Dead;public Inventory inventory=new Inventory();public Item Held;public Planner Planner;public bool Full;public int Bag;public Item GetActiveItem()=>Held;public BaseEntity GetHeldEntity()=>Planner;public void UpdateActiveItem(int uid){Held=inventory.containerBelt.itemList.FirstOrDefault(i=>i.uid==uid);Planner=new Planner{Player=this};}public void GiveItem(Item item){PlantLink.GiveForTest(this,item);if(Full)item.Drop(transform.position+new Vector3(9,0,0),Vector3.up);else{Bag+=item.amount;item.parent=inventory.containerMain;inventory.containerMain.itemList.Add(item);}}}
class Item {public ItemInfo info=new ItemInfo();public InstanceData instanceData;public int amount=1,position,uid;public bool Removed,FailDrop;public ItemContainer parent,contents;public Vector3 LastDrop;public int DropCalls;public bool IsRemoved()=>Removed;public bool MoveToContainer(ItemContainer container,int slot){if(container.Reject)return false;parent?.itemList.Remove(this);parent=container;position=slot;container.itemList.Add(this);return true;}public BaseEntity Drop(Vector3 p,Vector3 velocity){int state=PlantLink.DropBeforeTest(this,ref p,ref velocity);LastDrop=p;DropCalls++;BaseEntity result=FailDrop?null:new BaseEntity();if(result!=null){Removed=true;parent?.itemList.Remove(this);parent=null;}PlantLink.DropAfterTest(this,result,state);return result;}}
static class PlantProperties {public enum State {Seedling,Mature,Ripe,Dying}}
class Properties {public ItemInfo SeedItem=new ItemInfo();public object removeDyingItem=new object();}
class Genes {public int Value;}
static class GrowableGeneEncoding {public static int EncodeGenesToInt(Genes g)=>g.Value;}
class GrowableEntity:BaseEntity {public Properties Properties=new Properties();public Genes Genes=new Genes{Value=17};public PlantProperties.State State=PlantProperties.State.Ripe;public int harvests;public bool FailPick,FailClear,MultiHarvest,Immediate,CloneAllowed=true;public Action OnPick;public bool CanClone(BasePlayer p)=>CloneAllowed&&State!=PlantProperties.State.Dying;public void PickFruit(BasePlayer p,bool eat=false){if(FailPick)return;harvests++;p.GiveItem(new Item{amount=5});if(Immediate)Die();else State=MultiHarvest?PlantProperties.State.Mature:PlantProperties.State.Dying;OnPick?.Invoke();}public void RemoveDying(BasePlayer p){if(FailClear)return;p.GiveItem(new Item());Die();}public void TakeClones(BasePlayer p){if(!CanClone(p))return;p.GiveItem(new Item{amount=2});Die();}void Die(){IsDestroyed=true;(Parent as PlanterBox)?.children.Remove(this);}}
class Deployable {public uint prefabID=1;}
class Construction {public struct Target {public BaseEntity entity;public Ray ray;public Vector3 position,normal,rotation;public BasePlayer player;public bool valid,buildingBlocked;public Socket_Base socket;public Vector3 GetWorldPosition()=>entity.transform.TransformPoint(socket.worldPosition);}}
static class PrefabAttribute {public static Server server=new Server();public class Server {public T Find<T>(uint id) where T:new()=>new T();}}
class Planner:BaseEntity {public BasePlayer Player;public bool Reject;public BasePlayer GetOwnerPlayer()=>Player;public Item GetItem()=>Player.Held;public Deployable GetDeployable()=>new Deployable();public BaseEntity DoBuild(Construction.Target target,Construction c){if(Reject)return null;var seed=Player.Held;seed.amount--;var p=(PlanterBox)target.entity;p.Occupied.Add(target.socket);var crop=new GrowableEntity{Parent=p};p.children.Add(crop);if(seed.amount==0){seed.Removed=true;seed.parent?.itemList.Remove(seed);seed.parent=null;Item old=Player.Held;Player.Held=null;PlantLink.HandForTest(Player,old,null);}return crop;}}
static class AccessTools {public static FieldInfo Field(Type t,string n)=>t.GetField(n,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);}
class Harmony {public void UnpatchAll(string id){}}
static class Vis {public static int Queries;public static double DelayMs;public static void Entities(Vector3 p,float r,List<PlanterBox> boxes){Queries++;if(DelayMs>0){var c=System.Diagnostics.Stopwatch.StartNew();while(c.Elapsed.TotalMilliseconds<DelayMs){}}boxes.AddRange(BaseNetworkable.serverEntities.OfType<PlanterBox>());}}
class PlantLink {
'''

METHODS = ('SessionAdmissionSteps','ScanAll','ScanPlayer','CurrentSession','IsSeedOrCloneType','IsPlantable','SeedKey','CarriedItems','CarriedAmount','CanUseFloor','CropKey','HarvestCount',
           'TouchFloor','Capture','FruitPre','ClonePre','ClearPre','CollectFinal','BuildPre','BuildFinal','QueueTrigger',
           'GivePre','DropPre','DropPost','DropFinal','ScopedTarget','PlannerLosPre','PlacementLosPre','PlacementPre','PlacementFinal','PlacementDistance',
           'Cross','ConvexHull','SegmentDistance','PolygonGap','TryFloorRange','FloorCell','IndexFloorNode','NearbyFloorNodes','FindFloor','BuildingChanged','PreviewSteps','BeginBatch','PrepareBatch','PreparingBatch','ScheduleSteps','MaintainLinking','MaintenanceSteps','ValidBatch','ValidWork','RunBatches','CollectLinked',
           'AcquireSeed','PlantLinked','FloorItemChanged','FinishBatch','FinishBatchSteps','SayBatchSummary','RetryDropSteps','RestoreDropHandoff','StopLinking','DisableFloor')
SESSION_DATA = SOURCE[SOURCE.index('        private enum CollectMode'):SOURCE.index('        private void Init()')]
DATA = SESSION_DATA+SOURCE[SOURCE.index('        private const string LinkPatchId'):SOURCE.index('        private void InitLinking')]

HARNESS = r'''
const float IdleSeconds=30;const int OperationsPerScan=4;
int AuraOperations;bool TryRefill(Session s)=>false;void Close(ulong id,string why){RemoveSession(id);}void ClearSessions(){foreach(ulong id in sessions.Keys.ToArray())RemoveSession(id);}
int CollectFromCrop(Session s,PlanterBox p,GrowableEntity c,int limit){AuraOperations++;return 1;}
int PlantInPlanter(Session s,PlanterBox p,int limit){AuraOperations++;return 1;}

static readonly MethodInfo TakeClonesMethod=typeof(GrowableEntity).GetMethod("TakeClones");
readonly Queue<Action> ticks=new Queue<Action>();public List<object[]> Summaries=new List<object[]>();public int Errors,IdleNotices,FarmBusyNotices;
static bool CanUse(BasePlayer p,PlanterBox b)=>p!=null&&b!=null&&!b.IsDestroyed&&b.Allowed;
static bool InReach(BasePlayer p,GrowableEntity c,float r)=>Vector3.Distance(p.transform.position,c.transform.position)<=r;

void NextTick(Action a)=>ticks.Enqueue(a);void Flush(){while(ticks.Count>0)ticks.Dequeue()();ReadyAll();}
void ReadyAll(){foreach(var j in stepJobs.ToArray())if(j.Batch!=null)for(int n=0;!j.Batch.Prepared&&batches.ContainsKey(j.Batch.Trigger.Player.userID);n++){if(n>200000)throw new Exception("preparation stuck");if(!j.Steps.MoveNext())break;}}
void ReadyBatch(Trigger trigger){BeginBatch(trigger);ReadyAll();}
void RetryDrops(){foreach(int step in RetryDropSteps()){}}
void Frame(){Time.frameCount++;RunBatches();}
List<Geometry> FindFloorSync(BasePlayer player,PlanterBox root,out bool huge){var search=new FloorSearch();foreach(var step in FindFloor(player,root,search)){}huge=search.TooLarge;return search.Area;}
void Say(BasePlayer p,string key,params object[] args){if(key=="LinkSummary")Summaries.Add(args);if(key=="LinkOff"&&args[0].ToString()=="Idle")IdleNotices++;if(key=="FarmBusy")FarmBusyNotices++;}
string Text(BasePlayer p,string key)=>key;void PrintError(string text){Errors++;}
static Socket_Base[] FemaleSockets(PlanterBox p)=>p.Sockets.Where(s=>s.female).ToArray();
static double SlowGeometryMs;static Geometry ReadGeometry(PlanterBox p,bool polygon=true){geometryReads++;if(SlowGeometryMs>0){var c=System.Diagnostics.Stopwatch.StartNew();while(c.Elapsed.TotalMilliseconds<SlowGeometryMs){}}return p==null||p.IsDestroyed||!p.Supported||p.buildingID==0?null:new Geometry{Planter=p,Building=p.buildingID,Height=p.Height,Polygon=p.Polygon??Square(p.transform.position.x,p.transform.position.z),Position=p.transform.position,Rotation=p.transform.rotation};}
static Vector2[] Square(float x,float z)=>new[]{new Vector2(x-1.4f,z-1.4f),new Vector2(x+1.4f,z-1.4f),new Vector2(x+1.4f,z+1.4f),new Vector2(x-1.4f,z+1.4f)};
public static void GiveForTest(BasePlayer p,Item i)=>GivePre(p,i);
public static int DropBeforeTest(Item i,ref Vector3 p,ref Vector3 v){int s;DropPre(i,ref p,ref v,out s);return s;}
public static void DropAfterTest(Item i,BaseEntity e,int s)=>DropPost(i,e,s);
public static void HandForTest(BasePlayer p,Item o,Item n)=>linkInstance?.FloorItemChanged(p,o,n);
static long polygonTests, geometryReads;
static int checks;static void Check(bool b,string label){checks++;if(!b)throw new Exception(label);}
static (PlantLink t,BasePlayer p,PlanterBox root,FloorMode mode) Setup(){BaseNetworkable.serverEntities.Clear();Time.realtimeSinceStartup=100;var t=new PlantLink{linkingReady=true};linkInstance=t;var p=new BasePlayer();var root=AddPlanter(0);var mode=new FloorMode{Player=p,LastActivity=Time.realtimeSinceStartup,Actions=LinkAction.Harvest|LinkAction.Clone|LinkAction.Plant|LinkAction.Clear};t.TrackFloor(p.userID,mode);return(t,p,root,mode);}
static PlanterBox AddPlanter(float x,float y=0,uint building=1){var p=new PlanterBox{buildingID=building,Height=y};p.transform.position=new Vector3(x,y,0);p.net.ID.Value=(ulong)BaseNetworkable.serverEntities.Count+1;BaseNetworkable.serverEntities.Add(p);BuildingChanged(BuildingManager.server.GetBuilding(building));return p;}
static GrowableEntity Crop(PlanterBox p,int genes=17,PlantProperties.State state=PlantProperties.State.Ripe,string type="seed.pumpkin"){var c=new GrowableEntity{Parent=p,State=state,Genes=new Genes{Value=genes}};c.Properties.SeedItem.shortname=type;c.net.ID.Value=(ulong)p.children.Count+1;c.transform.position=p.transform.position;p.children.Add(c);return c;}
static Item Seed(BasePlayer p,int amount=1,int? genes=17,string type="clone.pumpkin",bool belt=true){var i=new Item{info=new ItemInfo{shortname=type},amount=amount,instanceData=genes.HasValue?new InstanceData{dataInt=genes.Value}:null,uid=p.inventory.containerBelt.itemList.Count+p.inventory.containerMain.itemList.Count+1};i.MoveToContainer(belt?p.inventory.containerBelt:p.inventory.containerMain,0);return i;}
static Trigger PlantTrigger(BasePlayer p,PlanterBox root,FloorMode mode,Item seed,bool exhausted=false){if(exhausted){seed.amount=0;seed.Removed=true;seed.parent?.itemList.Remove(seed);seed.parent=null;p.Held=null;}else p.Held=seed;root.Occupied.Add(root.Sockets[0]);p.Planner=new Planner{Player=p};return new Trigger{Player=p,Root=root,Mode=mode,Action=LinkAction.Plant,Key=seed.info.shortname+":"+(seed.instanceData==null?"none":"gene:"+seed.instanceData.dataInt),Seed=seed,SeedAmount=seed.amount+1,SelectedAfter=p.Held};}
static void ManualHarvest(PlantLink t,BasePlayer p,GrowableEntity c){Trigger s;FruitPre(c,p,false,out s);c.PickFruit(p);CollectFinal(c,s,null);t.Flush();}
static void Drain(PlantLink t){for(int i=0;i<1000&&(t.batches.Count>0||t.stepJobs.Count>0);i++){t.Frame();if(t.batches.Count>0||t.stepJobs.Count>0)Time.realtimeSinceStartup+=.11f;}Check(t.batches.Count==0&&t.stepJobs.Count==0,"batch eventually stops");}
        private List<Geometry> FindFloorReference(BasePlayer player, PlanterBox root, out bool tooLarge)
        {
            tooLarge = false; Geometry start = ReadGeometry(root);
            if (start == null || !CanUseFloor(player, root)) return new List<Geometry>();
            var nodes = new List<Geometry>();
            var building = BuildingManager.server.GetBuilding(start.Building);
            var candidates = building == null ? Enumerable.Empty<PlanterBox>() : building.decayEntities.OfType<PlanterBox>();
            foreach (var planter in candidates)
            {
                if (planter == null || planter.buildingID != start.Building || !CanUseFloor(player, planter)) continue;
                Geometry node = planter == root ? start : ReadGeometry(planter);
                if (node != null && node.Building == start.Building && Math.Abs(node.Height - start.Height) <= FloorTolerance) nodes.Add(node);
            }
            var result = new List<Geometry> { start }; var seen = new HashSet<PlanterBox> { root }; var queue = new Queue<Geometry>(); queue.Enqueue(start);
            while (queue.Count > 0)
            {
                Geometry current = queue.Dequeue();
                foreach (Geometry next in nodes)
                {
                    if (seen.Contains(next.Planter) || PolygonGap(current.Polygon, next.Polygon) > NeighborGap + .0001f) continue;
                    seen.Add(next.Planter); result.Add(next); queue.Enqueue(next);
                    if (result.Count > MaxLinkedPlanters) { tooLarge = true; return new List<Geometry>(); }
                }
            }
            return result.OrderBy(n => Vector3.SqrMagnitude(n.Planter.transform.position - root.transform.position)).ThenBy(n => n.Planter.net.ID.Value).ToList();
        }

static void Main(){
var x=Setup();AddPlanter(3);AddPlanter(6);AddPlanter(6,3);AddPlanter(9,0,2);bool huge;Check(x.t.FindFloorSync(x.p,x.root,out huge).Count==3&&!huge,"BFS follows same-floor chain, excludes upper floor and neighboring building");
x=Setup();AddPlanter(3,.3f);AddPlanter(6,.6f);Check(x.t.FindFloorSync(x.p,x.root,out huge).Count==2,"height anchored at root, no stair drift");
x=Setup();var denied=AddPlanter(3);denied.TC.Authorized=false;AddPlanter(6);Check(x.t.FindFloorSync(x.p,x.root,out huge).Count==1,"unauthorized planter cannot bridge to remote farm");
x=Setup();for(int i=1;i<=512;i++)AddPlanter(i*3);Check(x.t.FindFloorSync(x.p,x.root,out huge).Count==0&&huge,"oversized connected farm fails before bulk mutations");
var triangle=ConvexHull(new[]{new Vector2(0,0),new Vector2(2,0),new Vector2(0,2),new Vector2(.2f,.2f),new Vector2(0,0)});Check(triangle.Length==3,"hull retains triangular footprint");Check(PolygonGap(triangle,ConvexHull(new[]{new Vector2(2,2),new Vector2(3,2),new Vector2(2,3)}))>1.4f,"triangle empty corner not treated as a rectangle");Check(Math.Abs(PolygonGap(Square(0,0),Square(3,0))-.2f)<.0001f,"actual edge spacing");
x=Setup();var manual=Crop(x.root);var linked=AddPlanter(3);Crop(linked);var otherGenes=Crop(linked,18);var otherSpecies=Crop(linked,17,type:"seed.corn");var immature=Crop(linked,17,PlantProperties.State.Seedling);ManualHarvest(x.t,x.p,manual);var batch=x.t.batches[x.p.userID];Drain(x.t);Check(batch.Harvested==2&&batch.Cleared==2&&batch.InBag==12&&batch.Dropped==0&&batch.Skipped==1,"mature matching species/genes harvested and cleared with exact totals");Check(!otherGenes.IsDestroyed&&!otherSpecies.IsDestroyed&&!immature.IsDestroyed,"different genes/species and unripe preserved");
x=Setup();x.p.Full=true;manual=Crop(x.root);linked=AddPlanter(3);Crop(linked);ManualHarvest(x.t,x.p,manual);batch=x.t.batches[x.p.userID];x.p.transform.position=new Vector3(20,0,0);Drain(x.t);Check(batch.Dropped==12&&batch.InBag==0&&batch.Harvested==2&&batch.Cleared==2,"full inventory still finishes native harvest/clear, all output counted");
x=Setup();manual=Crop(x.root);manual.MultiHarvest=true;ManualHarvest(x.t,x.p,manual);Drain(x.t);Check(!manual.IsDestroyed&&manual.State==PlantProperties.State.Mature,"multi-harvest living plant preserved");
x=Setup();manual=Crop(x.root);manual.Immediate=true;ManualHarvest(x.t,x.p,manual);batch=x.t.batches[x.p.userID];Drain(x.t);Check(batch.Harvested==1&&batch.Cleared==0,"destroyed native crop counted via managed harvest counter");
x=Setup();manual=Crop(x.root,17,PlantProperties.State.Seedling);var clone=Crop(AddPlanter(3),17,PlantProperties.State.Seedling);Trigger state;ClonePre(manual,x.p,out state);manual.TakeClones(x.p);CollectFinal(manual,state,null);x.t.Flush();batch=x.t.batches[x.p.userID];Drain(x.t);Check(batch.Cloned==2&&batch.InBag==4&&clone.IsDestroyed,"immature clone uses native availability and same genes");
x=Setup();manual=Crop(x.root);x.t.automaticDepth=1;FruitPre(manual,x.p,false,out state);Check(state==null,"automatic callback never triggers another batch");x.t.automaticDepth=0;FruitPre(manual,x.p,true,out state);Check(state==null,"eating fruit cannot trigger a harvest batch");
x=Setup();manual=Crop(x.root);manual.FailPick=true;ManualHarvest(x.t,x.p,manual);Check(x.t.batches.Count==0&&x.t.pendingTriggers.Count==0&&x.t.delivery==null,"rejected native harvest creates no batch and restores delivery");
x=Setup();manual=Crop(x.root);FruitPre(manual,x.p,false,out state);var err=new Exception();Check(CollectFinal(manual,state,err)==err&&x.t.delivery==null,"native exception preserved, scoped delivery restored");
x=Setup();var seed=Seed(x.p,3);linked=AddPlanter(3);var mixed=Crop(linked,18);var trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];Check(batch.Work.Count==5,"plant queue includes all empty slots of mixed planter");Drain(x.t);Check(batch.Planted==4&&batch.Remaining==2&&batch.StopReason=="NoSeeds"&&!mixed.IsDestroyed,"plant until matching seedlings exhausted; report remaining, leave existing plant");
x=Setup();seed=Seed(x.p,1);var matching=Seed(x.p,2,belt:false);var wrong=Seed(x.p,5,18,belt:false);trigger=PlantTrigger(x.p,x.root,x.mode,seed,true);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];Drain(x.t);Check(batch.Planted==3&&matching.Removed&&wrong.amount==5,"final manual seed exhaustion refills exact carried gene template");
x=Setup();seed=Seed(x.p,1,genes:null,type:"seed.corn");matching=Seed(x.p,2,genes:null,type:"seed.corn",belt:false);wrong=Seed(x.p,4,genes:0,type:"seed.corn",belt:false);trigger=PlantTrigger(x.p,x.root,x.mode,seed,true);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];Drain(x.t);Check(batch.Planted==3&&wrong.amount==4,"no-gene seed refill stays separate from encoded zero");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];var tool=new Item{info=new ItemInfo{shortname="hammer"}};x.p.Held=tool;x.t.FloorItemChanged(x.p,seed,tool);Drain(x.t);Check(batch.Planted==1&&seed.amount==10&&batch.StopReason=="SeedChanged","manual tool switch stops planting without extra cost");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];x.root.TC.Authorized=false;Drain(x.t);Check(batch.Planted==1&&seed.amount==10,"permission revoked before work prevents placement");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];x.root.transform.position+=new Vector3(.1f,0,0);Drain(x.t);Check(batch.Planted==1&&seed.amount==10,"moved root invalidates snapshot");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];x.p.IsConnected=false;Drain(x.t);Check(batch.Planted==1&&seed.amount==10,"disconnect preserves completed part and stops remaining work");
x=Setup();seed=Seed(x.p,30);for(int i=1;i<5;i++)AddPlanter(i*3);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];x.t.Frame();Check(batch.Planted>1&&batch.Cursor<=8&&batch.Planted==batch.Cursor+1,"per-player tick budget includes attempts");x.t.DisableFloor(x.p.userID,"Manual",false);Drain(x.t);Check(x.t.batches.Count==0&&seed.amount==30-batch.Cursor&&batch.Remaining==14-batch.Cursor,"off retains completed placements, no rollback or replay");
x=Setup();var output=new Delivery{Player=x.p};x.t.delivery=output;var reward=new Item{amount=7};GivePre(x.p,reward);reward.Drop(new Vector3(100,0,100),Vector3.up);Check(output.Dropped==7&&Vector3.Distance(reward.LastDrop,x.p.transform.position+Vector3.up*.25f)<.001f,"native overflow relocated to current player feet");var unrelated=new Item{amount=8};unrelated.Drop(new Vector3(99,0,0),Vector3.up);Check(output.Dropped==7&&unrelated.LastDrop.x==99,"unrelated drop unchanged");
reward=new Item{amount=9,FailDrop=true};GivePre(x.p,reward);reward.Drop(Vector3.zero,Vector3.zero);Check(output.Failed&&output.Dropped==7&&x.t.failedDrops.Count==1&&!reward.Removed,"failed drop retains actual item and never counts it delivered");x.t.StopLinking();var t2=new PlantLink();linkInstance=t2;t2.RestoreDropHandoff();Check(t2.failedDrops.Count==1&&ReferenceEquals(t2.failedDrops[0].Item,reward),"hot reload handoff retains same item rather than recreating output");reward.FailDrop=false;x.p.transform.position=new Vector3(55,0,0);t2.RetryDrops();t2.RetryDrops();Check(t2.failedDrops.Count==0&&reward.Removed&&reward.DropCalls==2&&reward.LastDrop.x==55,"recovery follows player, success removes retry exactly once");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];var construction=new Construction();var target=new Construction.Target{entity=x.root,player=x.p,socket=x.root.Sockets[1],position=x.root.transform.position,valid=true};x.t.plantScope=new PlantScope{Batch=batch,Planner=x.p.Planner,Component=construction,Target=target};x.t.automaticDepth=1;bool result=false;Check(!PlannerLosPre(target,construction,ref result)&&result,"only authorized scoped automatic target relaxes remote LOS");target.socket=x.root.Sockets[2];result=false;Check(PlannerLosPre(target,construction,ref result)&&!result,"other socket cannot inherit scoped LOS");x.t.automaticDepth=0;Check(PlannerLosPre(x.t.plantScope.Target,construction,ref result),"ordinary and nearby placement retain native LOS");x.t.plantScope.DistanceAllowed=true;var pos=x.t.plantScope.Target.GetWorldPosition();Check(PlacementDistance(pos,new Vector3(99,0,0))==0&&PlacementDistance(new Vector3(8,0,0),new Vector3(99,0,0))>90,"distance relaxation only affects exact scoped placement");x.t.plantScope=null;Check(PlacementDistance(Vector3.zero,new Vector3(9,0,0))==9,"distance fully native outside scope");
x=Setup();seed=Seed(x.p,1);matching=Seed(x.p,3,belt:false);matching.parent.itemList.Remove(matching);x.p.inventory.Backpack=new Item{contents=new ItemContainer()};matching.parent=x.p.inventory.Backpack.contents;matching.parent.itemList.Add(matching);trigger=PlantTrigger(x.p,x.root,x.mode,seed,true);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];Drain(x.t);Check(batch.Planted==3&&matching.amount==1,"native carried backpack can supply strictly matching seedlings");
x=Setup();manual=Crop(x.root);var changed=Crop(AddPlanter(3));ManualHarvest(x.t,x.p,manual);batch=x.t.batches[x.p.userID];changed.Genes.Value=99;Drain(x.t);Check(batch.Harvested==1&&!changed.IsDestroyed,"recheck actual genes immediately before collection");
x=Setup();manual=Crop(x.root);manual.FailClear=true;ManualHarvest(x.t,x.p,manual);batch=x.t.batches[x.p.userID];Drain(x.t);Check(batch.Harvested==1&&batch.Cleared==0&&!manual.IsDestroyed&&batch.Skipped==1,"failed native clear preserves dying crop, no false success");
x=Setup();manual=Crop(x.root);FruitPre(manual,x.p,false,out state);manual.PickFruit(x.p);CollectFinal(manual,state,null);x.t.DisableFloor(x.p.userID,"Manual",false);x.t.Flush();Check(x.t.batches.Count==0&&manual.State==PlantProperties.State.Dying,"off cancels pending callback; no deferred work after mode closed");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];Time.realtimeSinceStartup+=181;x.t.Frame();Check(batch.Planted==1&&seed.amount==10&&x.t.batches.Count==0,"stale batch has finite lifetime and never resumes automatically");
x=Setup();x.t.delivery=new Delivery{Player=x.p};reward=new Item{amount=4};GivePre(x.p,reward);var dropError=new Exception("failed spawn");Check(DropFinal(reward,null,4,dropError)==dropError&&x.t.failedDrops.Count==1&&x.t.delivery.Dropped==0,"throwing native drop retains original item, preserves exception and never claims delivery");x.t.failedDrops.Clear();x.t.delivery=null;
x=Setup();for(int user=1;user<=10;user++){var player=user==1?x.p:new BasePlayer{userID=(ulong)user};var farm=user==1?x.root:AddPlanter(user*100,building:(uint)user);for(int j=1;j<7;j++)AddPlanter(farm.transform.position.x+j*3,building:(uint)user);var mode=new FloorMode{Player=player,LastActivity=Time.realtimeSinceStartup,Actions=LinkAction.Plant};x.t.TrackFloor(player.userID,mode);var stock=Seed(player,100);x.t.ReadyBatch(PlantTrigger(player,farm,mode,stock));}x.t.Frame();Check(x.t.batches.Values.Sum(b=>b.Cursor)>0&&x.t.batches.Values.Sum(b=>b.Cursor)<=64,"global tick budget caps simultaneous players at 64 attempts");for(int tick=0;tick<20&&!x.t.batches.Values.All(b=>b.Cursor>0);tick++){Time.realtimeSinceStartup+=.11f;x.t.Frame();}Check(x.t.batches.Values.All(b=>b.Cursor>0),"rotating start lets later players progress");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];x.p.Planner.Reject=true;Drain(x.t);Check(seed.amount==10&&batch.Planted==1&&batch.Skipped==2&&batch.Remaining==2,"native placement rejection does not charge seeds and summary counts still-empty attempted slots");
x=Setup();Time.realtimeSinceStartup=129.9f;x.t.Frame();Check(x.t.floors.Count==1,"armed floor remains before 30 seconds");Time.realtimeSinceStartup=130;x.t.Frame();x.t.Frame();Check(x.t.floors.Count==0&&x.t.IdleNotices==1,"30 seconds idle closes once even with no batch");
x=Setup();manual=Crop(x.root);Time.realtimeSinceStartup=129;ManualHarvest(x.t,x.p,manual);Check(x.mode.LastActivity==129,"successful manual harvest renews idle timer");Drain(x.t);Time.realtimeSinceStartup=158;x.t.Frame();Check(x.t.floors.Count==1,"success extends idle lifetime");Time.realtimeSinceStartup=159;x.t.Frame();Check(x.t.floors.Count==0,"idle timeout starts at last successful collection");
x=Setup();manual=Crop(x.root);manual.FailPick=true;Time.realtimeSinceStartup=129;ManualHarvest(x.t,x.p,manual);Check(x.mode.LastActivity==100,"rejected manual operation cannot renew idle timer");Time.realtimeSinceStartup=130;x.t.Frame();Check(x.t.floors.Count==0,"rejected operation still expires");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];Time.realtimeSinceStartup=129;x.t.Frame();Check(x.mode.LastActivity==129&&batch.Planted==3,"successful automatic paid planting renews floor timer");Time.realtimeSinceStartup=158;x.t.Frame();Check(x.t.floors.Count==1,"completed planting keeps mode only for remaining idle window");
x=Setup();seed=Seed(x.p,10);trigger=PlantTrigger(x.p,x.root,x.mode,seed);x.t.ReadyBatch(trigger);batch=x.t.batches[x.p.userID];Time.realtimeSinceStartup=130;x.t.Frame();Check(x.t.floors.Count==0&&x.t.batches.Count==0&&batch.Planted==1&&seed.amount==10&&batch.Remaining==2,"idle closure cancels unfinished batch without charges or rollback");
x=Setup();manual=Crop(x.root);Time.realtimeSinceStartup=129;FruitPre(manual,x.p,false,out state);manual.PickFruit(x.p);CollectFinal(manual,state,null);x.mode.LastActivity=100;Time.realtimeSinceStartup=130;x.t.Frame();x.t.Flush();Check(x.t.pendingTriggers.Count==0&&x.t.batches.Count==0,"idle closure clears deferred trigger");
x=Setup();manual=Crop(x.root);var second=Crop(x.root);ManualHarvest(x.t,x.p,manual);Time.realtimeSinceStartup=129;ManualHarvest(x.t,x.p,second);Check(x.mode.LastActivity==129&&x.t.batches.Count==1&&x.t.pendingTriggers.Count==0,"manual success during a batch renews timer without queueing another batch");
x=Setup();var stale=x.mode;x.t.DisableFloor(x.p.userID,"Manual",false);x.t.TrackFloor(x.p.userID,new FloorMode{Player=x.p,LastActivity=100});Time.realtimeSinceStartup=129;x.t.TouchFloor(stale);Check(x.t.floors[x.p.userID].LastActivity==100,"stale callback cannot renew replacement mode");

x=Setup();for(int i=1;i<50;i++)AddPlanter(i*3);for(int i=0;i<10000;i++)AddPlanter(100000+i*10);polygonTests=0;var indexed=x.t.FindFloorSync(x.p,x.root,out huge);long fast=polygonTests;polygonTests=0;bool slowHuge;var reference=x.t.FindFloorReference(x.p,x.root,out slowHuge);Check(!huge&&!slowHuge&&indexed.Select(g=>g.Planter.net.ID.Value).SequenceEqual(reference.Select(g=>g.Planter.net.ID.Value)),"indexed connectivity matches original order beside 10000 disconnected same-building planters");Check(fast<1000&&polygonTests>400000,"grid avoids unrelated polygon comparisons before execution begins");
x=Setup();for(int i=1;i<50;i++)AddPlanter(i*3);for(int i=0;i<10000;i++)AddPlanter(100000+i*10,3);geometryReads=0;indexed=x.t.FindFloorSync(x.p,x.root,out huge);long reads=geometryReads;geometryReads=0;reference=x.t.FindFloorReference(x.p,x.root,out slowHuge);Check(indexed.Select(g=>g.Planter.net.ID.Value).SequenceEqual(reference.Select(g=>g.Planter.net.ID.Value))&&reads<=50&&geometryReads>10000,"existing ray range excludes upper floors before footprint/physics preparation without changing reachability");
var rng=new Random(741);for(int scenario=0;scenario<50;scenario++){x=Setup();for(int i=0;i<80;i++){var node=AddPlanter(rng.Next(-20,21),rng.Next(4)==0?.5f:0);node.transform.position.z=rng.Next(-20,21);float px=node.transform.position.x,pz=node.transform.position.z;node.Polygon=i%4==0?new[]{new Vector2(px-1,pz-1),new Vector2(px+2,pz-1),new Vector2(px,pz+2)}:Square(px,pz);if(i%9==0)node.TC.Authorized=false;}indexed=x.t.FindFloorSync(x.p,x.root,out huge);reference=x.t.FindFloorReference(x.p,x.root,out slowHuge);Check(huge==slowHuge&&indexed.Select(g=>g.Planter.net.ID.Value).SequenceEqual(reference.Select(g=>g.Planter.net.ID.Value)),"randomized footprint/permission/floor connectivity preserves original final ordering");}
x=Setup();var giant=AddPlanter(100);giant.Polygon=new[]{new Vector2(-100,-1),new Vector2(100,-1),new Vector2(100,1),new Vector2(-100,1)};AddPlanter(101.5f);indexed=x.t.FindFloorSync(x.p,x.root,out huge);reference=x.t.FindFloorReference(x.p,x.root,out slowHuge);Check(indexed.Select(g=>g.Planter.net.ID.Value).SequenceEqual(reference.Select(g=>g.Planter.net.ID.Value)),"oversized footprints fall back without changing graph reachability");
foreach(float boundary in new[]{-4.3001f,-3.3001f,-.3001f,.3001f,3.3001f,4.3001f}){x=Setup();var edge=AddPlanter(boundary);edge.Polygon=new[]{new Vector2(boundary-.5f,-1),new Vector2(boundary+.5f,-1),new Vector2(boundary+.5f,1),new Vector2(boundary-.5f,1)};indexed=x.t.FindFloorSync(x.p,x.root,out huge);reference=x.t.FindFloorReference(x.p,x.root,out slowHuge);Check(indexed.Count==reference.Count,"grid-cell edges and negative coordinates preserve original gap decisions");}

x=Setup();seed=Seed(x.p,10);for(int i=0;i<10000;i++)BaseNetworkable.serverEntities.Add(new BaseEntity());x.t.BeginBatch(PlantTrigger(x.p,x.root,x.mode,seed));x.t.Frame();Check(x.t.batches[x.p.userID].Work.Count==0&&!x.t.batches[x.p.userID].Prepared&&x.t.frameSteps<=128,"unrelated building entities also yield individually instead of hiding an entire OfType traversal inside one step");x.t.StopLinking();
x=Setup();seed=Seed(x.p,200);for(int i=1;i<20;i++)AddPlanter(i*3);x.t.ReadyBatch(PlantTrigger(x.p,x.root,x.mode,seed));batch=x.t.batches[x.p.userID];x.t.Frame();int firstWindow=batch.Cursor;Time.realtimeSinceStartup+=.05f;x.t.Frame();Check(firstWindow==8&&batch.Cursor==8,"extra preparation frames do not accelerate original eight attempts per 0.1 second player cadence");Time.realtimeSinceStartup+=.05f;x.t.Frame();Check(batch.Cursor==16,"next original execution window permits another eight attempts");x.t.StopLinking();
x=Setup();seed=Seed(x.p,50);for(int i=1;i<10000;i++)AddPlanter(1000+i*10);geometryReads=0;var prepareClock=System.Diagnostics.Stopwatch.StartNew();x.t.BeginBatch(PlantTrigger(x.p,x.root,x.mode,seed));Check(geometryReads==0&&x.t.batches[x.p.userID].Work.Count==0,"begin callback freezes scalar state without reading or copying entire farm");long maxFrameReads=0;double maxSlice=0;int preparationFrames=0;var preparing=x.t.batches[x.p.userID];while(!preparing.Prepared&&x.t.batches.Count>0){long before=geometryReads;var slice=System.Diagnostics.Stopwatch.StartNew();x.t.Frame();maxSlice=Math.Max(maxSlice,slice.Elapsed.TotalMilliseconds);maxFrameReads=Math.Max(maxFrameReads,geometryReads-before);if(++preparationFrames>10000)throw new Exception("large preparation stalled");}Check(preparationFrames>50&&maxFrameReads<=128,"10000 same-floor physics/footprint reads and grid creation are spread under shared 128 steps/frame");Console.WriteLine($"PREPARATION: 10000 same-floor candidates, {preparationFrames} simulated frames, total={prepareClock.Elapsed.TotalMilliseconds:F3} ms, maxSlice={maxSlice:F3} ms, maxReads={maxFrameReads}; stand-in geometry, not Unity timing");Drain(x.t);
x=Setup();seed=Seed(x.p,10);for(int i=1;i<1000;i++)AddPlanter(i*10);x.t.BeginBatch(PlantTrigger(x.p,x.root,x.mode,seed));geometryReads=0;SlowGeometryMs=3;Time.frameCount++;x.t.RunBatches();long afterSlow=geometryReads;int afterSteps=x.t.frameSteps;x.t.RunBatches();SlowGeometryMs=0;Check(afterSlow==1&&geometryReads==afterSlow&&x.t.frameSteps==afterSteps,"one slow native unit exhausts frame time and same-frame reentry cannot reset time budget");x.t.StopLinking();Check(x.t.stepJobs.Count==0&&seed.amount==10&&x.t.batches.Count==0,"unload disposes a partial candidate enumerator without consuming seed or leaving queued world access");
x=Setup();seed=Seed(x.p,10);for(int i=1;i<1000;i++)AddPlanter(i*10);x.t.BeginBatch(PlantTrigger(x.p,x.root,x.mode,seed));x.t.Frame();batch=x.t.batches[x.p.userID];AddPlanter(30000);for(int i=0;i<2000&&!batch.Prepared&&x.t.batches.Count>0;i++)x.t.Frame();Check(batch.Prepared&&x.t.Errors==0,"building mutation discards the partial pass and discovers the current building without an exception");Drain(x.t);
x=Setup();seed=Seed(x.p,10);for(int i=1;i<1000;i++)AddPlanter(i*10);x.t.BeginBatch(PlantTrigger(x.p,x.root,x.mode,seed));x.t.Frame();batch=x.t.batches[x.p.userID];x.root.transform.position+=new Vector3(.1f,0,0);x.t.Frame();Check(x.t.batches.Count==0&&seed.amount==10&&batch.Planted==1,"root movement while discovering rejects remaining work using trigger-time transform");
x=Setup();bool accepted=true;for(int i=0;i<MaximumScheduledJobs;i++)accepted&=x.t.ScheduleSteps(Enumerable.Repeat(0,1000).GetEnumerator(),null);Check(accepted,"bounded scheduler accepts available slots");Check(!x.t.ScheduleSteps(Enumerable.Repeat(0,1).GetEnumerator(),null)&&x.t.stepJobs.Count==MaximumScheduledJobs,"queue upper bound rejects excess work without creating entities");x.t.StopLinking();Check(x.t.stepJobs.Count==0,"unload disposes all queued jobs");

x=Setup();for(int i=1;i<1000;i++)AddPlanter(i*.01f);for(int u=1;u<=20;u++){var player=new BasePlayer{userID=(ulong)u};x.t.TrackSession(player.userID,new Session{Player=player,Plant=true,Radius=4,LastActivity=100});}Vis.Queries=0;x.t.ScanAll();Check(Vis.Queries==0&&x.t.stepJobs.Count==1,"one aura admission job replaces eager all-player copying and enqueuing");Time.frameCount++;x.t.RunBatches();Check(x.t.frameSteps<=128&&x.t.stepJobs.Count<=21&&x.t.AuraOperations==0,"nearby candidate preparation across twenty players shares the same per-frame step limit");int queued=x.t.stepJobs.Count;x.t.ScanAll();Check(x.t.stepJobs.Count<=queued+1,"in-progress player scans add at most one coalesced admission job");Vis.DelayMs=3;var fresh=new BasePlayer{userID=100};x.t.ClearSessions();x.t.StopLinking();x.t.TrackSession(fresh.userID,new Session{Player=fresh,Plant=true,Radius=4,LastActivity=100});x.t.ScanAll();Vis.Queries=0;Time.frameCount++;x.t.RunBatches();Check(Vis.Queries==1&&x.t.frameSteps<=3,"admission plus one slow native proximity query exhausts shared time before any further preparation");Vis.DelayMs=0;x.t.ClearSessions();for(int i=0;i<3;i++)x.t.Frame();Check(x.t.AuraOperations==0&&x.t.stepJobs.Count==0,"closed aura session cancels suspended preparation before planting or collecting");

x=Setup();seed=Seed(x.p,20);var removed=AddPlanter(3);for(int i=0;i<1000;i++)AddPlanter(1000+i*10);x.t.BeginBatch(PlantTrigger(x.p,x.root,x.mode,seed));batch=x.t.batches[x.p.userID];x.t.Frame();removed.IsDestroyed=true;BaseNetworkable.serverEntities.Remove(removed);BuildingChanged(BuildingManager.server.GetBuilding(1));var replacement=AddPlanter(3);for(int i=0;i<2000&&!batch.Prepared&&x.t.batches.Count>0;i++)x.t.Frame();Check(batch.Prepared&&batch.Area.ContainsKey(replacement)&&!batch.Area.ContainsKey(removed)&&x.t.Errors==0,"native-style swap-back removal plus equal-count addition restarts and includes the replacement instead of retaining or missing entities");Drain(x.t);Check(x.t.buildingRevisions.Count==0,"active building revision state is released after successful batch completion");
x=Setup();var bridge=AddPlanter(3);AddPlanter(6);var graph=new FloorSearch();using(var scanner=x.t.FindFloor(x.p,x.root,graph).GetEnumerator()){while(scanner.MoveNext()&&scanner.Current!=2){}Check(scanner.MoveNext(),"native discovery complete and index preparation has begun");bridge.IsDestroyed=true;BaseNetworkable.serverEntities.Remove(bridge);BuildingChanged(BuildingManager.server.GetBuilding(1));while(scanner.MoveNext()){} }Check(graph.Interrupted&&graph.Area.Count==0&&x.t.buildingRevisions.Count==0,"bridge removed after discovery cannot publish a stale connectivity graph during index/BFS preparation");
x=Setup();seed=Seed(x.p,20);bridge=AddPlanter(3);var remote=AddPlanter(6);x.t.BeginBatch(PlantTrigger(x.p,x.root,x.mode,seed));batch=x.t.batches[x.p.userID];var prep=x.t.stepJobs.Single(j=>j.Batch==batch);while(batch.DiscoveredArea==null&&prep.Steps.MoveNext()){}bridge.IsDestroyed=true;BaseNetworkable.serverEntities.Remove(bridge);BuildingChanged(BuildingManager.server.GetBuilding(1));Drain(x.t);Check(seed.amount==20&&batch.Planted==1&&remote.Occupied.Count==0&&x.t.buildingRevisions.Count==0,"bridge removal during work-item preparation cancels the batch before any remote planting and releases its building watcher");
x=Setup();var unstable=new FloorSearch();using(var scanner=x.t.FindFloor(x.p,x.root,unstable).GetEnumerator()){int n=0;while(scanner.MoveNext()){AddPlanter(1000+n++);if(n>30)throw new Exception("unbounded mutation retry");}}Check(unstable.Interrupted&&unstable.Area.Count==0&&x.t.buildingRevisions.Count==0,"continuously mutated native collection stops after three passes without partial area or leaked watcher");
x=Setup();var preview=x.t.PreviewSteps(x.p,x.root).GetEnumerator();int changes=0;while(preview.MoveNext()){AddPlanter(1000+changes++);if(changes>30)throw new Exception("unbounded preview retry");}preview.Dispose();Check(x.t.FarmBusyNotices==1&&x.t.Errors==0,"preview reports a repeatedly changing farm after bounded retries");
x=Setup();for(int i=0;i<1000;i++)AddPlanter(1000+i);var aura=new Session{Player=x.p,Plant=true,Radius=4,LastActivity=100};x.t.TrackSession(x.p.userID,aura);x.t.ScanAll();x.t.Frame();Time.realtimeSinceStartup=130;x.t.Frame();Check(x.t.AuraOperations==0&&!x.t.sessions.ContainsKey(x.p.userID)&&!aura.Scanning,"nearby preparation crossing idle deadline closes the same session before any seed or crop operation");
x=Setup();var retained=new Item{amount=9,FailDrop=true};x.p.Full=true;x.p.inventory.containerMain.Reject=true;x.p.inventory.containerBelt.Reject=true;x.p.inventory.Backpack=new Item{contents=new ItemContainer{Reject=true}};x.t.delivery=new Delivery{Player=x.p};GivePre(x.p,retained);retained.Drop(Vector3.zero,Vector3.zero);x.t.StopLinking();var nextLoad=new PlantLink();linkInstance=nextLoad;nextLoad.RestoreDropHandoff();nextLoad.RetryDrops();Check(nextLoad.failedDrops.Count==1&&ReferenceEquals(nextLoad.failedDrops[0].Item,retained)&&!retained.Removed&&retained.parent==null,"all containers and Drop refusing retains the original unparented Item after unload and failed recovery");nextLoad.StopLinking();var thirdLoad=new PlantLink();linkInstance=thirdLoad;thirdLoad.RestoreDropHandoff();Check(thirdLoad.failedDrops.Count==1&&ReferenceEquals(thirdLoad.failedDrops[0].Item,retained),"second reload keeps the exact retained Item via AppDomain handoff");retained.FailDrop=false;thirdLoad.RetryDrops();thirdLoad.RetryDrops();Check(retained.Removed&&thirdLoad.failedDrops.Count==0&&thirdLoad.failedDropItems.Count==0,"eventual successful drop releases retained ownership exactly once");
x=Setup();for(int i=0;i<1000;i++){var item=new Item{FailDrop=true};x.t.failedDrops.Add(new FailedDrop{Item=item,Player=x.p});x.t.failedDropItems.Add(item);}x.t.Frame();int tried=x.t.failedDrops.Sum(f=>f.Item.DropCalls);Check(tried>0&&tried<=128&&x.t.failedDrops.Count==1000,"large permanently failed drop retry set shares frame steps and keeps every Item");x.t.StopLinking();AppDomain.CurrentDomain.SetData(RecoveryHandoff,null);

x=Setup();for(int user=1;user<=1200;user++){var player=new BasePlayer{userID=(ulong)user};x.t.TrackSession(player.userID,new Session{Player=player,Plant=true,Radius=4,LastActivity=100});}Vis.Queries=0;x.t.ScanAll();Check(x.t.scheduledJobs==1&&x.t.sessionOrder.Count==1200&&Vis.Queries==0,"1200 current aura users require one bounded admission job and no eager native queries");int admissionFrames=0;while(x.t.stepJobs.Count>0&&admissionFrames++<10000){x.t.Frame();Check(x.t.scheduledJobs<=MaximumScheduledJobs&&x.t.frameSteps<=PreparationStepsPerFrame,"aura admission and all native scans retain the global queue and frame bounds");}Check(Vis.Queries==1200&&x.t.stepJobs.Count==0&&!x.t.sessionAdmissionQueued&&x.t.sessions.Values.All(s=>!s.Scanning),"queue saturation eventually admits every aura user without starving late users");
var oldSession=x.t.sessions[1200];var replacedPlayer=new BasePlayer{userID=1200};var newSession=new Session{Player=replacedPlayer,Plant=true,Radius=4,LastActivity=100};x.t.TrackSession(1200,newSession);x.t.RemoveSession(1200,oldSession);Check(x.t.sessions[1200]==newSession&&x.t.sessionOrder.Count==1200&&oldSession.ScanNode==null,"stale native session cleanup cannot remove a replacement or leave a linked index");x.t.ClearSessions();Check(x.t.sessionOrder.Count==0&&x.t.sessions.Count==0,"disconnect cleanup empties both current-session indexes");
x=Setup();for(int user=2;user<=1200;user++)x.t.TrackFloor((ulong)user,new FloorMode{Player=new BasePlayer{userID=(ulong)user},LastActivity=0});var maintain=x.t.MaintenanceSteps().GetEnumerator();Check(x.t.floorOrder.Count==1200,"floor maintenance index contains current modes only");int visits=0;while(maintain.MoveNext()){visits++;if(visits==5){x.t.DisableFloor(1200,"Manual",false);x.t.TrackFloor(1200,new FloorMode{Player=new BasePlayer{userID=1200},LastActivity=100});}}maintain.Dispose();Check(visits<=1200&&x.t.floorOrder.Count==2&&x.t.floors.Count==2&&x.t.floors.ContainsKey(1200)&&x.t.floorOrder.All(m=>m.MaintenanceNode.List==x.t.floorOrder),"yielded maintenance removes expired modes while preserving an equal-count replacement and exact live ring");x.t.StopLinking();Check(x.t.floorOrder.Count==0&&x.t.floors.Count==0&&!x.t.sessionAdmissionQueued,"unload retires floor indexes and unstarted admission state");
Console.WriteLine(checks+" production PlantLink behavior checks passed (stand-ins, not live acceptance).");
}
}
'''


def run(dotnet, program, extra=''):
    with tempfile.TemporaryDirectory(prefix='plantlink-tests-') as folder:
        work = Path(folder)
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings><NoWarn>0649</NoWarn></PropertyGroup>'+extra+'</Project>')
        (work / 'Program.cs').write_text(program)
        subprocess.run([dotnet,'run','--project',str(work / 'Test.csproj'),'--verbosity','quiet'],check=True)


def check_native(dotnet):
    cecil = ROOT / 'carbon/managed/lib/Mono.Cecil.dll'
    assembly = ROOT / 'RustDedicated_Data/Managed/Assembly-CSharp.dll'
    program = r'''using System;using System.Linq;using Mono.Cecil;using Mono.Cecil.Cil;
class Check {static void Main(){using var m=ModuleDefinition.ReadModule(@"ASSEMBLY");
var type=m.Types.Single(t=>t.Name=="Construction");var method=type.Methods.Single(x=>x.Name=="UpdatePlacement"&&x.Parameters.Count==3&&x.Parameters[2].ParameterType.FullName=="Construction/Target&");
var il=method.Body.Instructions;int found=0;for(int i=0;i+2<il.Count;i++)if(il[i].Operand is MethodReference call&&call.DeclaringType.FullName=="UnityEngine.Vector3"&&call.Name=="Distance"&&il[i+2].Operand is FieldReference f&&f.Name=="maxplaceDistance")found++;
if(found!=1)throw new Exception("Placement distance patch pattern changed");
void Target(string owner,string name,string[] args,string[] names){var t=m.Types.Single(x=>x.Name==owner);var hits=t.Methods.Where(x=>x.Name==name&&x.Parameters.Select(p=>p.ParameterType.FullName).SequenceEqual(args)).ToArray();if(hits.Length!=1||!hits[0].Parameters.Select(p=>p.Name).SequenceEqual(names))throw new Exception(owner+"."+name+" patch signature changed");}
Target("GrowableEntity","PickFruit",new[]{"BasePlayer","System.Boolean"},new[]{"player","eat"});Target("GrowableEntity","TakeClones",new[]{"BasePlayer"},new[]{"player"});Target("GrowableEntity","RemoveDying",new[]{"BasePlayer"},new[]{"receiver"});
Target("Planner","DoBuild",new[]{"Construction/Target","Construction"},new[]{"target","component"});
Target("Planner","HasLineOfSight",new[]{"BasePlayer","UnityEngine.Vector3","Construction/Target","Construction"},new[]{"player","deployPos","target","component"});
Target("Planner","HasLineOfSight",new[]{"Construction/Placement&","Construction","Construction/Target"},new[]{"placement","construction","target"});
Target("Construction","UpdatePlacement",new[]{"UnityEngine.Transform","Construction","Construction/Target&"},new[]{"transform","common","target"});
Target("BasePlayer","GiveItem",new[]{"Item","BaseEntity/GiveItemReason","GiveItemOptions"},new[]{"item","reason","options"});
Target("Item","Drop",new[]{"UnityEngine.Vector3","UnityEngine.Vector3","UnityEngine.Quaternion"},new[]{"vPos","vVelocity","rotation"});
foreach(string name in new[]{"AddDecayEntity","RemoveDecayEntity"}){var b=m.GetTypes().Single(t=>t.FullName=="BuildingManager/Building");var mutate=b.Methods.Single(x=>x.Name==name&&x.Parameters.Count==1&&x.Parameters[0].ParameterType.FullName=="DecayEntity");if(!mutate.Body.Instructions.Any(x=>x.Operand is FieldReference f&&f.Name=="decayEntities")||!mutate.Body.Instructions.Any(x=>x.Operand is MethodReference c&&c.DeclaringType.Name.StartsWith("ListHashSet")&&(c.Name=="Add"||c.Name=="Remove")))throw new Exception("building mutation API changed");}
if(!m.Types.Single(t=>t.Name=="GrowableEntity").Fields.Any(f=>f.Name=="harvests"&&f.FieldType.FullName=="System.Int32"))throw new Exception("Harvest counter changed");
Console.WriteLine("PASS: 11 native patch signatures, harvest counter and unique placement IL pattern match installed assemblies; no game execution.");}}
'''.replace('ASSEMBLY',str(assembly))
    extra='<ItemGroup><Reference Include="Mono.Cecil"><HintPath>'+str(cecil)+'</HintPath></Reference></ItemGroup>'
    run(dotnet,program,extra)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    args=parser.parse_args()
    program=STUBS+DATA+'\n'.join(member(n) for n in METHODS)+HARNESS
    program=program.replace('private static float PolygonGap(Vector2[] a, Vector2[] b)\n        {','private static float PolygonGap(Vector2[] a, Vector2[] b)\n        { polygonTests++;')
    run(args.dotnet,program)
    check_native(args.dotnet)


if __name__=='__main__':
    main()
