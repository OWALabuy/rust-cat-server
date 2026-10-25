#!/usr/bin/env python3
"""Run production meteor settlement, scheduling and recovery code with native stand-ins.

No connection to a live server. Geometry sampling/Unity physics are stand-ins; DLL
compilation and a no-reward server preview are separate checks.
"""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import tempfile
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('prototype_tests', ROOT / 'tools/test-meteor-prototype.py')
base = importlib.util.module_from_spec(spec)
spec.loader.exec_module(base)
SOURCE = (ROOT / 'src/plugins/MeteorShower.cs').read_text()
base.SOURCE = SOURCE
extract = base.extract
parts = []
for old in base.PARTS:
    declaration = old.split('{', 1)[0].strip()
    name = re.search(r'(?:class|struct) (\w+)', declaration)
    if name:
        parts.append(extract(r'^        (?:public|private) (?:static |sealed |partial )*(?:class|struct) ' + name[1] + r'\b'))
    else:
        name = re.search(r'\b(\w+)\(', declaration)[1]
        if name in ('Find', 'Number', 'MarkerPrefix'):
            parts.append(re.search(r'^        private (?:static )?[^;{=\n]+\b' + name + r'\([^;]+;', SOURCE, re.M).group())
        else:
            parts.append(extract(r'^        private (?:static )?[^;{=\n]+\b' + name + r'\('))
# First and second Settings declarations are merged by the production partial class.
parts[1] = parts[1].replace('sealed class Settings', 'sealed partial class Settings')
base.SOURCE = SOURCE[SOURCE.rindex('        private sealed partial class Settings'):]
parts.append(extract(r'^        private sealed partial class Settings'))
base.SOURCE = SOURCE
for name in ('MedicinePowderSettings', 'MapMarkerSettings', 'PointOverride', 'PointPlan', 'EventState', 'CrateRecord', 'CrateDebt', 'ChargeTicket', 'Corridor', 'SiteGrid'):
    parts.append(extract(r'^        private (?:sealed )?(?:class|struct) ' + name + r'\b'))
for name in ('ValidateAudit', 'IndexReceipt', 'IndexTicket', 'RebuildAuditIndexes', 'FindTicket', 'ReplayAuditRecord', 'OpenAuditJournal', 'WriteAuditSnapshot', 'TicketResolved', 'OnServerSave', 'CheckpointMeteorAudit', 'PowderStackLimit', 'ValidPowderReceipt', 'ProcessPowderReceipt', 'ProcessPendingPowder', 'ValidateEventConfig', 'FixedPointsMatch', 'LoadEventState', 'RandomInterval', 'SaveEventState', 'TrackCrate', 'QueueRefund', 'ProcessRefunds',
             'RefreshScene', 'SegmentDistance', 'ValidateEventSite', 'PickMineral', 'BeginWave', 'TickEvent', 'PlanTick', 'SchedulePlanning', 'SiteCandidates', 'PostponeWave', 'StartLaunches',
             'FlightClear', 'CreateEventOre', 'Launch', 'ValidateLanding', 'CancelWave', 'Admin', 'EventStatus', 'EventStart',
             'WantsMapMarker', 'MapMarkerLabel', 'RemoveMapMarkers', 'RefreshMapMarkers', 'MapMarkersCommand', 'EventPreview', 'EventStop', 'EventAuto', 'EventAudit', 'OverlapsNoBuild', 'FulfillCrate', 'MarkCrateOpened', 'UpdateTicketPositions'):
    pattern = r'^        (?:private|public) (?:static )?[^;{=\n]+\b' + name + r'\('
    if name in ('RandomInterval', 'FixedPointsMatch'):
        parts.append(re.search(pattern + r'[^;]+;', SOURCE, re.M).group())
    else:
        parts.append(extract(pattern))
for name in ('PowderBudget', 'PowderAvailable', 'ReceiptCertain', 'ReceiptResolved', 'Tier', 'C4Required', 'FlightPoint', 'Gap'):
    parts.append(re.search(r'^        private (?:static )?[^;{=\n]+\b' + name + r'\([^;]+;', SOURCE, re.M).group())

parts.append(SOURCE.split('// BEGIN METEOR CHARGE INDEX')[1].split('// END METEOR CHARGE INDEX')[0])
parts.append(SOURCE.split('// BEGIN METEOR NODE INDEX')[1].split('// END METEOR NODE INDEX')[0].split('        private Node Find')[0])
parts.append(extract(r'^        private void OnPlayerConnected\('))
# Production continuation helpers; legacy behavior runs drain their real queue.
for block in ('SHARED WORK','LIVE RINGS','GEOMETRY WORK','FLIGHT WORK'):
    parts.append(SOURCE.split('// BEGIN METEOR '+block)[1].split('// END METEOR '+block)[0])
parts.append((ROOT/'src/shared/RewardFrameBudget.cs').read_text())
parts.append(SOURCE.split('// BEGIN METEOR EVENT JOURNAL')[1].split('// END METEOR EVENT JOURNAL')[0].replace(extract(r'^        private bool SaveEventState\('),''))
for name in ('MeteorLeaf','FulfillCrateSteps','TicketPositionSteps','DrainMeteorPayments','MeteorPayment','PaymentCurrent','QueuePayment','StepPayment','PendingPowderSteps','RefundSteps','QueueChargeRetirement','RetireExplosiveSteps','RemoveNodeSteps','ReattachSteps'):
    parts.append(extract(r'^        private sealed class MeteorPayment\b' if name=='MeteorPayment' else r'^        private (?:static )?[^;{=\n]+\b'+name+r'\('))
parts.append(re.search(r'^        private bool PaymentRuntimeCurrent[^;]+;',SOURCE,re.M).group())
parts.append(re.search(r'^        private bool NodeOreCurrent[^;]+;',SOURCE,re.M).group())
parts.append(re.search(r'^        private static bool MeteorFactoryUnregistered[^;]+;',SOURCE,re.M).group())
parts.append('private bool powderProcessing,ticketPositionsQueued;private readonly HashSet<LootContainer>blockedCrates=new HashSet<LootContainer>();')
for marker_const in ('PowderItem', 'NameMarkerPrefab', 'RadiusMarkerPrefab'):
    parts.append(re.search(r'^        private const string ' + marker_const + r' = [^;]+;', SOURCE, re.M).group())

parts.append(extract(r'^        private sealed class VectorJson'))
parts.append(re.search(r'^        private static readonly JsonSerializerSettings SnapshotJson[^;]+;', SOURCE, re.M).group())
parts.append((ROOT/'src/shared/RecordJournal.cs').read_text())
parts.append(SOURCE.split('// BEGIN METEOR AUDIT INDEXES')[1].split('// END METEOR AUDIT INDEXES')[0])
parts.append(SOURCE.split('// BEGIN METEOR LIVE SAFETY')[1].split('\n',1)[1].split('// END METEOR LIVE SAFETY')[0])
parts.append(SOURCE.split('// BEGIN METEOR PLANNING STATE')[1].split('// END METEOR PLANNING STATE')[0])
# Exercise the actual i18n helpers with per-player language and English fallback.
parts.append(extract(r'^        protected override void LoadDefaultMessages\(').replace('protected override', 'private'))
parts.append(extract(r'^        private string Reason\('))
for helper in ('Say', 'Broadcast'):
    parts.append(extract(r'^        private void ' + helper + r'\('))
for helper in ('Text', 'Reply'):
    parts.append(re.search(r'^        private (?:string|void) ' + helper + r'\([^;]+;', SOURCE, re.M).group())
stubs = base.STUBS.replace('MeteorShowerPrototype', 'MeteorShower')
stubs = stubs.replace('public static BasePlayer FindByID(ulong id)=>activePlayerList.FirstOrDefault(p=>p.userID==id);public static BasePlayer FindSleeping(ulong id)=>null;', 'public static int OwnerLookups;public static BasePlayer FindByID(ulong id){OwnerLookups++;return activePlayerList.FirstOrDefault(p=>p.userID==id);}public static BasePlayer FindSleeping(ulong id){OwnerLookups++;return null;}')
stubs = stubs.replace('class Item {','class ItemUid{public ulong Value;}class Item {public static ulong NextUid=1;public ItemUid uid=new ItemUid{Value=NextUid++};')
stubs = stubs.replace('using System;', 'using System;using System.IO;using System.Text;')
stubs = stubs.replace('public Store DataFileSystem=', 'public string DataDirectory;public Store DataFileSystem=')
stubs = stubs.replace('namespace Newtonsoft.Json { class JsonPropertyAttribute : Attribute { public JsonPropertyAttribute(string s) {} } }', '')
stubs = stubs.replace('class BasePlayer : BaseEntity {', 'class BasePlayer : BaseEntity {public static List<BasePlayer>sleepingPlayerList=new List<BasePlayer>();')
stubs = stubs.replace('public ulong userID=123;', 'public ulong userID=123;public string UserIDString=>userID.ToString();')
stubs = stubs.replace('class MeteorShower {', 'class MeteorShower {private FakeLang lang=new FakeLang();private void SendReply(BasePlayer player,string text){player.ChatMessage(text);Chats.Add(text);}')
stubs += r'''
class FakeLang {public Dictionary<string,Dictionary<string,string>> Tables=new Dictionary<string,Dictionary<string,string>>();public Dictionary<string,string> Languages=new Dictionary<string,string>();public void RegisterMessages(Dictionary<string,string> texts,object plugin,string language){Tables[language]=texts;}public string GetMessage(string key,object plugin,string userId){string locale=userId!=null&&Languages.TryGetValue(userId,out var selected)?selected:"en";return Tables.TryGetValue(locale,out var table)&&table.TryGetValue(key,out var found)?found:Tables["en"].TryGetValue(key,out var english)?english:key;}}
'''
stubs = stubs.replace('struct Quaternion {', 'struct Quaternion {public static bool operator==(Quaternion a,Quaternion b)=>true;public static bool operator!=(Quaternion a,Quaternion b)=>false;')
stubs = stubs.replace('struct Vector3 {', 'struct Vector2 {public float x,y;public Vector2(float a,float b){x=a;y=b;}public float magnitude=>(float)Math.Sqrt(x*x+y*y); }struct Vector3 {')
stubs = stubs.replace('struct Vector3 {', 'struct Color {public float r,g,b,a;public Color(float red,float green,float blue){r=red;g=green;b=blue;a=1;}public static Color black=>new Color(0,0,0); }\n struct Vector3 {')
stubs = stubs.replace('class BaseEntity : BaseNetworkable {', 'class BaseEntity : BaseNetworkable {public List<BaseEntity>children=new();public bool enabled=true;public void SendNetworkUpdate(){}')
stubs = stubs.replace('class ResourceEntity :', r'''
class MapMarkerGenericRadius:BaseEntity {public float radius,alpha;public Color color1,color2;public int Updates;public void SendUpdate(){Updates++;}}
class VendingMachineMapMarker:BaseEntity {public string markerShopName;public static bool FailSpawn;public override void Spawn(){if(FailSpawn)throw new Exception("marker spawn failure");}}
class ResourceEntity :''')
stubs = stubs.replace('public string GetMessage(string key,object plugin,string userId)', 'public string GetMessageByLanguage(string key,object plugin,string locale){return Tables.TryGetValue(locale,out var t)&&t.TryGetValue(key,out var value)?value:Tables["en"].TryGetValue(key,out var fallback)?fallback:key;}public string GetMessage(string key,object plugin,string userId)')
stubs = stubs.replace('class Plugin {', 'class Plugin {public Func<string,object[],object> Handler;public object Call(string name,params object[] args)=>Handler!=null?Handler(name,args):name=="GetZoneIDs"?Array.Empty<string>():null;')
stubs += '\nclass PluginReferenceAttribute:Attribute {}\n'
stubs = stubs.replace('struct Bounds {public Vector3 center,size;}', '''struct Bounds {public Vector3 center,size;public Bounds(Vector3 c,Vector3 s){center=c;size=s;}public Vector3 min=>center-size*.5f;public Vector3 max=>center+size*.5f;public void Expand(float n){size+=Vector3.one*n;}public bool Contains(Vector3 p)=>p.x>=min.x&&p.x<=max.x&&p.y>=min.y&&p.y<=max.y&&p.z>=min.z&&p.z<=max.z;public bool IntersectRay(Ray ray,out float distance){distance=0;return false;}}''')
stubs = stubs.replace('enum QueryTriggerInteraction {Ignore}', 'enum QueryTriggerInteraction {Ignore,Collide}')
stubs = stubs.replace('public static void SyncTransforms() {}', 'public static bool NoBuildHits;public static float LastRadius;public static int LastMask;public static QueryTriggerInteraction LastInteraction;public static bool CheckCapsule(Vector3 from,Vector3 to,float radius,int mask,QueryTriggerInteraction interaction){LastRadius=radius;LastMask=mask;LastInteraction=interaction;return NoBuildHits;}public static void SyncTransforms() {}')
stubs = stubs.replace('namespace Rust {class DamageTypeEntry {}}','namespace Rust {class DamageTypeEntry {}static class Layers {public static class Mask {public const int Prevent_Building=1<<29;}}}')
stubs = stubs.replace('public static float realtimeSinceStartup;', 'public static double realtimeSinceStartupAsDouble=>realtimeSinceStartup;public static int frameCount;public static float realtimeSinceStartup;')
stubs = stubs.replace('static class Time', 'static class Random {public static System.Random Generator=new System.Random(41);public static int Range(int a,int b)=>Generator.Next(a,b);public static float Range(float a,float b)=>(float)(a+Generator.NextDouble()*(b-a));}\n static class Time')
stubs = stubs.replace('class TerrainPath {', 'class PathList {public PathData Path=new PathData();}class PathData {public Vector3[] Points=Array.Empty<Vector3>();}\nclass TerrainPath {public List<PathList> Roads=new List<PathList>(),Rails=new List<PathList>();')
stubs = stubs.replace('public static Height HeightMap=', 'public static TerrainPath Path=new TerrainPath();public static Vector3 Position=new Vector3(-2000,0,-2000),Max=new Vector3(2000,0,2000);public static Height HeightMap=')
stubs = stubs.replace('public bool IsDestroyed;', 'public static List<BaseNetworkable> serverEntities=new List<BaseNetworkable>();public bool IsDestroyed;')
stubs = stubs.replace('public virtual void Spawn() {} public BaseEntity', 'public bool globalBroadcast,syncPosition;public void UpdateNetworkGroup(){}public void Invoke(Action a,float d){}public string ShortPrefabName=>PrefabName;public static int BoundsReads;public WorldBounds WorldSpaceBounds(){BoundsReads++;return new WorldBounds{Bounds=new Bounds(transform.position,new Vector3(4,4,4))};}public virtual void Spawn() {} public BaseEntity')
stubs = stubs.replace('class ResourceEntity :', 'class WorldBounds {public Bounds Bounds;public Bounds ToBounds()=>Bounds;}class BuildingBlock:BaseEntity {}class BaseVehicle:BaseEntity {}\nclass ResourceEntity :')
stubs = stubs.replace('public ItemContainer inventory=new ItemContainer();', 'public bool isLootable=true;public ItemContainer inventory=new ItemContainer();')
stubs = stubs.replace('public FlagScope StartSetFlags', 'public bool IsFullyHacked()=>Flags.TryGetValue(Flag_FullyHacked,out var f)&&f;public FlagScope StartSetFlags')
stubs = stubs.replace('var n=Next;Next=null;', 'var n=Next;Next=null;if(n==null&&AutoFactory)n=prefab.Contains("genericradiusmarker")?(BaseEntity)new MapMarkerGenericRadius():prefab.Contains("vending_mapmarker")?new VendingMachineMapMarker():prefab.Contains("crate")?(prefab.Contains("hackable")?(BaseEntity)new HackableLockedCrate():new LootContainer()):new OreResourceEntity();')
# Native CreateEntity returns an unregistered object; Spawn -> ServerInit registers it.
# Preserve that boundary so factory-return custody tests do not invent a live entity.
stubs = stubs.replace('public virtual void Spawn() {}', 'public virtual void Spawn() {if(!BaseNetworkable.serverEntities.Contains(this))BaseNetworkable.serverEntities.Add(this);}')
stubs = stubs.replace('public override void Spawn(){', 'public override void Spawn(){base.Spawn();')
stubs = stubs.replace('Kills++;IsDestroyed=true;', 'Kills++;IsDestroyed=true;serverEntities.Remove(this);')
stubs = stubs.replace('public BaseEntity Next;public int Calls;', 'public bool AutoFactory;public BaseEntity Next;public int Calls;')
stubs = stubs.replace('class Timers {public void Every(float delay,Action a) {}}', 'class Timers {public List<Action> OnceQueue=new List<Action>();public void Once(float d,Action a){OnceQueue.Add(a);}public void Frame(bool advance=true){if(advance)Time.frameCount++;var tasks=OnceQueue.ToArray();OnceQueue.Clear();foreach(var a in tasks)a();}public List<Action> Repeats=new List<Action>();public void Every(float delay,Action a) {}public void Repeat(float d,int count,Action a){Repeats.Add(a);}public void Step(){foreach(var a in Repeats.ToArray())a();}}')
stubs = stubs.replace('class Transform {','class Transform {public object Owner;public int childCount=>0;public Transform GetChild(int i)=>throw new Exception("no child");public T[] GetComponents<T>()=>Owner is OreResourceEntity ore?ore.Colliders.OfType<T>().ToArray():Array.Empty<T>();')
stubs = stubs.replace('class BaseEntity : BaseNetworkable {','class BaseEntity : BaseNetworkable {public BaseEntity(){transform.Owner=this;}')
stubs += '''
 private Plugin ZaoPills;private Plugin ZoneManager;private EventState eventState=new EventState();private BaseEntity[] siteEntities;
 private readonly HashSet<BaseEntity> ignoredSiteOre=new HashSet<BaseEntity>();private readonly List<Corridor> roads=new List<Corridor>();private readonly List<Bounds> zones=new List<Bounds>();
 private int searchAttempts,planningIndex;private Dictionary<string,int> rejectedSites=new Dictionary<string,int>();private bool processingRefunds,eventLoaded,eventStorageReady=true;private string currentTicket,currentCrateDebt;private const string ImpactEffect="impact";
 private void TickFrame(){Time.frameCount++;TickEvent();}
 private double Now=>1000000+Time.realtimeSinceStartup;
 private void SaveConfig(){}private List<string> Chats=new List<string>();private void PrintToChat(string text){Chats.Add(text);}
 private static readonly string FixtureRoot=Path.Combine(Path.GetTempPath(),"meteor-fixture-"+Guid.NewGuid());
 private static readonly Dictionary<string,object> Snapshots=new Dictionary<string,object>();
 private T ReadSnapshot<T>(string name){if(Interface.Oxide.DataFileSystem.FailRead)throw new Exception("read failed");return Snapshots.TryGetValue(name,out var v)?JsonConvert.DeserializeObject<T>((string)v,SnapshotJson):default(T);}
 private void AtomicWrite(string name,object value){var store=Interface.Oxide.DataFileSystem;store.Writes++;if(store.FailWrite)throw new Exception("write failed");Snapshots[name]=JsonConvert.SerializeObject(value,SnapshotJson);}
'''
stubs = stubs.replace('class MeteorShower {', 'static class ConVar {public static class Server {public static int seed=42,worldsize=4000;}}static class World{public static int Seed=42,Size=4000;}static class SaveRestore {public static string WipeId="current-save";public static DateTime SaveCreatedTime=new DateTime(2026,10,3,0,0,0,DateTimeKind.Utc);}\nclass MeteorShower {')
# Reuse actual-core regression scenarios; fixture reset is isolated from live data.
tests = base.TESTS[:base.TESTS.index(' static void Main(){')].replace('MeteorShowerPrototype', 'MeteorShower')
tests = tests.replace('t.nodes.Add(n.Id,n);', 't.IndexNode(n);').replace('t.nodes.Add(node.Id,node);', 't.IndexNode(node);')
tests = tests.replace('Time.realtimeSinceStartup=0;Interface.', 'Time.realtimeSinceStartup=0;BasePlayer.activePlayerList.Clear();VendingMachineMapMarker.FailSpawn=false;Snapshots.Clear();BaseNetworkable.serverEntities.Clear();GameManager.server.AutoFactory=false;Interface.')
tests = tests.replace('Time.realtimeSinceStartup=0;', 'Interface.Oxide.DataDirectory=Path.Combine(FixtureRoot,Guid.NewGuid().ToString());Time.realtimeSinceStartup=0;')
tests = tests.replace('模拟返还', 'simulated refund')
tests = tests.replace('x.crates[born]=-1;', 'x.IndexCrate(born,-1);')
tests = tests.replace('t.settings.Enabled=true;', 't.LoadDefaultMessages();t.settings.Enabled=true;')
# Formal unload preserves earned crates; each isolated Boot starts a new fake world.
# Pure prototype test expected failed audits to be swallowed; production rejects corrupt reads.
tests += r'''
 static MeteorShower PowderBoot(bool rewards=true){
  var t=Boot(rewards);t.settings.MedicinePowder.Enabled=true;
  t.settings.MedicinePowder.Budgets=new Dictionary<string,int[]>{{"stone",new[]{40,80,120}},{"metal",new[]{40,80,120}},{"sulfur",new[]{40,80,120}},{"hqm",new[]{80,160,240}}};
  ItemManager.Definitions["coal"]=new ItemDefinition{shortname="coal",stackable=1000};
  t.ZaoPills=new Plugin{Handler=(name,args)=>name=="ZaoPills_GetMeteorPowderStackLimit"?(object)2000:name=="ZaoPills_CreateMeteorPowder"?ItemManager.CreateByName("coal",(int)args[0]):null};return t;
 }
 static int PowderPaid(BasePlayer p)=>p.inventory.Delivered.Where(i=>i.info.shortname=="coal").Sum(i=>i.amount)+ItemManager.Drops.Where(w=>w.item.info.shortname=="coal").Sum(w=>w.item.amount);
 static void PowderChecks(){
  foreach(string mineral in new[]{"stone","metal","sulfur","hqm"})foreach(float width in new[]{10f,20f,30f}){
   var t=PowderBoot();var n=NewNode(t,mineral,width);var miner=new BasePlayer();int required=C4Required(n),expected=t.settings.MedicinePowder.Budgets[mineral][Tier(width)];
   for(int i=0;i<required;i++)ExplodePrefix(Attach(t,n,miner),new Vector3());
   Check(PowderPaid(miner)==expected&&n.Stock.Remaining==0,"all mineral/tier C4 exhaust exactly configured medicine budget");
   Check(t.audit.Receipts.All(r=>r.PowderRequested==Rules.PowderShare(expected,n.Stock.Total,r.OreBefore,r.Delivered)&&Math.Abs(r.PowderRequested-(mineral=="hqm"?16:8))<=1&&r.PowderDelivered==r.PowderRequested&&ReceiptResolved(r)&&ValidPowderReceipt(r)),"each full C4 share audited once");
   int count=ItemManager.Created.Count;t.ProcessPendingPowder();Check(ItemManager.Created.Count==count,"completed powder never replayed");t.Unload();
  }
  var x=PowderBoot();x.settings.MedicinePowder.Budgets["stone"]=new[]{7,11,19};var node=NewNode(x,"stone",10);var a=new BasePlayer{userID=11};var b=new BasePlayer{userID=12};
  int paidBefore=0,steps=0;while(node.Stock.Remaining>0){var who=steps++%2==0?a:b;int claim=node.Stock.Claim(Math.Min(1379,node.Stock.Available),false);int target=Rules.PowderShare(7,node.Stock.Total,node.Stock.Total-node.Stock.Remaining-claim,claim);int old=PowderPaid(a)+PowderPaid(b);x.Settle(node,x.TrackActor(who),claim);Check(PowderPaid(a)+PowderPaid(b)-old==target,"tiny mixed mining hits keep integer carry");paidBefore+=claim;}
  Check(paidBefore==node.Stock.Total&&PowderPaid(a)+PowderPaid(b)==7&&PowderPaid(a)>0&&PowderPaid(b)>0,"custom budgets used and multiple miners share finite powder");x.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",20);a=new BasePlayer();b=new BasePlayer{userID=99};int picked=node.Stock.Claim(node.Stock.Total/2,false);x.Settle(node,x.TrackActor(a),picked);
  for(int i=0;i<5;i++)ExplodePrefix(Attach(x,node,b),new Vector3());Check(PowderPaid(a)==80&&PowderPaid(b)==80,"mixed tools and C4 share one powder budget");x.Unload();
  x=PowderBoot();node=NewNode(x,"stone",10);a=new BasePlayer();x.ZaoPills=null;var oldStock=node.Stock.Remaining;OreAttackPrefix(node.Ore,Pick(a));Check(node.Stock.Remaining==oldStock&&a.Messages.Last().Contains("unavailable"),"missing provider blocks mining without charging ore");var c=Attach(x,node,a);ExplodePrefix(c,new Vector3());x.ProcessRefunds();Check(node.Stock.Remaining==oldStock&&PowderPaid(a)==0&&a.inventory.Delivered.All(i=>i.info.shortname=="explosive.timed"),"unavailable provider cannot consume a new C4");x.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",10);a=new BasePlayer();c=Attach(x,node,a);x.ZaoPills=null;ExplodePrefix(c,new Vector3());x.ProcessRefunds();Check(node.Stock.Remaining==node.Stock.Total&&a.inventory.Delivered.Sum(i=>i.amount)==1,"provider unload before explosion releases reservation and refunds C4");x.Unload();
  x=PowderBoot();node=NewNode(x,"stone",10);a=new BasePlayer();var provider=x.ZaoPills;bool fail=true;provider.Handler=(name,args)=>name=="ZaoPills_GetMeteorPowderStackLimit"?(object)2000:name=="ZaoPills_CreateMeteorPowder"?(fail?null:ItemManager.CreateByName("coal",(int)args[0])):null;
  x.Settle(node,x.TrackActor(a),node.Stock.Claim(40000,false));var receipt=x.audit.Receipts.Last();Check(receipt.PowderState=="Pending"&&receipt.PowderRequested==8&&node.Stock.Remaining==160000&&x.auditReady,"known factory failure retains powder debt and only pays ore once");
  x.Unload();var y=new MeteorShower();y.settings.Enabled=true;y.settings.Rewards=true;y.LoadAudit();y.LoadDefaultMessages();y.ZaoPills=provider;BasePlayer.activePlayerList.Add(a);fail=false;y.ProcessPendingPowder();Check(PowderPaid(a)==8&&y.audit.Receipts.Last().PowderState=="Committed"&&y.auditReady,"powder debt survives unload and audit load without original ore replay");int made=ItemManager.Created.Count;y.ProcessPendingPowder();Check(made==ItemManager.Created.Count,"recovery never repeats powder");y.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",10);a=new BasePlayer();a.inventory.Full=true;x.Settle(node,x.TrackActor(a),node.Stock.Claim(500,false));Check(ItemManager.Drops.Any(w=>w.item.info.shortname=="coal"&&w.item.amount==16&&w.OwnerID==0&&w.DroppedBy==0),"full bag powder uses public drop");x.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",10);a=new BasePlayer();a.inventory.Callback=()=>{if(ItemManager.Created.Last().info.shortname=="coal")a.inventory.ThrowGive=true;};x.Settle(node,x.TrackActor(a),node.Stock.Claim(500,false));receipt=x.audit.Receipts.Last();Check(receipt.State=="Committed"&&receipt.PowderState=="Uncertain"&&!x.auditReady&&node.Faulted,"ambiguous powder transfer quarantines without ore refund");made=ItemManager.Created.Count;x.ProcessPendingPowder();Check(made==ItemManager.Created.Count,"ambiguous medicine payment never retried");x.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",10);a=new BasePlayer();provider=x.ZaoPills;provider.Handler=(name,args)=>name=="ZaoPills_GetMeteorPowderStackLimit"?(object)2000:null;x.Settle(node,x.TrackActor(a),node.Stock.Claim(500,false));receipt=x.audit.Receipts.Last();receipt.PowderState="Started";x.SaveAudit(receipt);bool failed=false;try{x.LoadAudit();}catch{failed=true;}Check(!x.auditReady,"crash during powder delivery not automatically replayed");receipt=x.audit.Receipts.Last();receipt.PowderState="Pending";receipt.PowderRequested++;x.SaveAudit(receipt);failed=false;try{x.LoadAudit();}catch{failed=true;}Check(failed,"corrupt medicine entitlement fails closed");x.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",10);a=new BasePlayer();a.inventory.Callback=()=>{if(ItemManager.Created.Last().info.shortname=="coal"){a.inventory.Full=true;a.inventory.Partial=3;ItemManager.FailDrop=true;}};
  x.Settle(node,x.TrackActor(a),node.Stock.Claim(500,false));receipt=x.audit.Receipts.Last();Check(receipt.PowderState=="Pending"&&receipt.PowderDelivered==3&&receipt.PowderRequested==16&&node.Stock.Remaining==2000,"known partial powder payment retains only unpaid 13");a.inventory.Callback=null;a.inventory.Full=false;ItemManager.FailDrop=false;x.ProcessPendingPowder();Check(receipt.PowderDelivered==16&&receipt.PowderState=="Committed"&&a.inventory.PartialDelivered+a.inventory.Delivered.Where(i=>i.info.shortname=="coal").Sum(i=>i.amount)==16,"partial powder retry does not duplicate paid fraction");x.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",10);a=new BasePlayer();a.inventory.Full=true;a.inventory.Partial=100;ItemManager.FailDrop=true;x.Settle(node,x.TrackActor(a),node.Stock.Claim(500,false));receipt=x.audit.Receipts.Last();Check(node.Stock.Remaining==2400&&receipt.PowderRequested==3&&receipt.PowderState=="Pending","powder follows actual raw delivery, not claimed amount");ItemManager.FailDrop=false;a.inventory.Full=false;x.ProcessPendingPowder();Check(PowderPaid(a)==3,"known partial raw payment does not award full C4 powder");x.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",10);a=new BasePlayer();var tracked=x.TrackActor(a);a.transform.position=new Vector3(41,2,57);x.OnPlayerDisconnected(a,"test");a.IsConnected=false;a.transform.position=Vector3.zero;x.Settle(node,tracked,node.Stock.Claim(500,false));Check(ItemManager.Drops.Single(w=>w.item.info.shortname=="coal").transform.position.x==41,"offline powder drops at recorded last position");x.Unload();
  x=PowderBoot();node=NewNode(x,"hqm",10);a=new BasePlayer();tracked=x.TrackActor(a);a.Alive=false;a.transform.position=new Vector3(41,2,57);x.OnPlayerDeath(a,null);var deadBody=new PlayerCorpse{playerSteamID=a.userID};deadBody.transform.position=new Vector3(50,3,60);x.OnEntitySpawned(deadBody);x.Settle(node,tracked,node.Stock.Claim(500,false));Check(ItemManager.Drops.Single(w=>w.item.info.shortname=="coal").transform.position.x==50,"dead powder follows same corpse position as raw ore");x.Unload();
  x=PowderBoot();receipt=new Receipt{Id="keep-debt",Item="stones",Requested=1,Delivered=1,State="Committed",PowderBudget=1,OreTotal=1,PowderRequested=1,PowderState="Pending"};x.audit.Receipts.Add(receipt);for(int i=0;i<2100;i++)x.audit.Receipts.Add(new Receipt{Id="paid"+i,Item="stones",Requested=1,Delivered=1,State="Committed"});x.SaveAudit();Check(x.audit.Receipts.Contains(receipt),"history pruning preserves pending powder");x.Unload();
  x=PowderBoot(false);node=NewNode(x,"hqm",10);a=new BasePlayer();x.Settle(node,x.TrackActor(a),node.Stock.Claim(500,false));Check(ItemManager.Created.Count==0,"dry run never creates medicine powder");x.Unload();
  foreach(int bad in new[]{-1,100001}){x=PowderBoot();x.settings.MedicinePowder.Budgets["stone"][0]=bad;bool failConfig=false;try{x.ValidateEventConfig();}catch{failConfig=true;}Check(failConfig,"invalid medicine budget refused");x.Unload();}
  x=PowderBoot();x.settings.MedicinePowder.Budgets.Remove("hqm");bool rejected=false;try{x.ValidateEventConfig();}catch{rejected=true;}Check(rejected,"missing medicine mineral rejected");x.Unload();
  x=Boot(true);Check(!x.settings.MedicinePowder.Enabled&&x.settings.MedicinePowder.Budgets.Count==0,"legacy config adds no hardcoded medicine output");x.Unload();
  x=PowderBoot();x.settings.MedicinePowder.Budgets["stone"]=new[]{0,0,0};x.ValidateEventConfig();node=NewNode(x,"stone",10);x.ZaoPills=null;a=new BasePlayer();x.Settle(node,x.TrackActor(a),node.Stock.Claim(40000,false));Check(node.PowderTotal==0&&a.inventory.Delivered.All(i=>i.info.shortname=="stones"),"zero budget works without provider");x.Unload();
 }
'''

tests += r'''
 static void ToolHintChecks(){
  var t=Boot(true);var n=NewNode(t,"metal",30);var p=new BasePlayer();t.lang.Languages[p.UserIDString]="zh-CN";
  OreAttackPrefix(n.Ore,Pick(p,"stone.pickaxe"));Check(p.Messages.Single()=="你的工具似乎刨不动它……怎样才能把它弄碎呢？","large stone pick hint uses final Chinese copy");
  for(int i=0;i<20;i++)OreAttackPrefix(n.Ore,Pick(p,"stone.pickaxe"));Check(p.Messages.Count==1,"repeated strikes do not flood tool hints");Time.realtimeSinceStartup=7.9f;OreAttackPrefix(n.Ore,Pick(p));Check(p.Messages.Count==1,"tool switch cannot bypass per-player node cooldown");Time.realtimeSinceStartup=8;OreAttackPrefix(n.Ore,Pick(p));Check(p.Messages.Count==2,"tool hint available again after eight seconds");
  ulong hintPlayer=100;foreach(string tool in new[]{"pickaxe","stone.pickaxe","icepick.salvaged","jackhammer"}){var other=new BasePlayer{userID=hintPlayer++};OreAttackPrefix(n.Ore,Pick(other,tool));Check(other.Messages.Single()=="Your tool doesn't seem to make a dent… How could you break it apart?","each valid mining tool hints in player language independently");}
  Check(n.Stock.Remaining==n.Stock.Total&&n.Stock.Reserved==0&&ItemManager.Created.Count==0,"large tool hint changes no stock, reservation or rewards");
  var invalid=new BasePlayer{userID=900};OreAttackPrefix(n.Ore,Pick(invalid,"rock"));OreAttackPrefix(n.Ore,Pick(invalid,"hatchet"));Check(invalid.Messages.Count==0,"unrelated attacks do not suggest the large mining rule");
  foreach(string mode in new[]{"falling","preview","faulted","completing","settling","npc","offline","dead"}){var other=new BasePlayer{userID=901};n.Falling=mode=="falling";n.Preview=mode=="preview";n.Faulted=mode=="faulted";n.Completing=mode=="completing";n.Settling=mode=="settling";other.IsNpc=mode=="npc";other.IsConnected=mode!="offline";other.Alive=mode!="dead";OreAttackPrefix(n.Ore,Pick(other,"stone.pickaxe"));Check(other.Messages.Count==0,"ineligible stage/player never receives misleading tool hint: "+mode);}
  n.Falling=n.Preview=n.Faulted=n.Completing=n.Settling=false;var zh=new BasePlayer{userID=902};t.lang.Languages[zh.UserIDString]="zh";OreAttackPrefix(n.Ore,Pick(zh));Check(zh.Messages.Single()==t.Text(p,"ToolTooWeak"),"zh and zh-CN share final tool hint");t.Unload();
  foreach(float width in new[]{10f,20f}){t=Boot(true);n=NewNode(t,"metal",width);p=new BasePlayer();OreAttackPrefix(n.Ore,Pick(p,"stone.pickaxe"));Check(n.Stock.Remaining<n.Stock.Total&&!p.Messages.Any(m=>m.Contains("make a dent")||m.Contains("刨不动")),"small and medium stone pick gathering unchanged");t.Unload();}
 }
'''

tests += r'''
 static void EventChecks(){
  var locale=Boot(true);var en=new BasePlayer{userID=1};var zh=new BasePlayer{userID=2};var cn=new BasePlayer{userID=3};var fallback=new BasePlayer{userID=4};
  locale.lang.Languages[zh.UserIDString]="zh";locale.lang.Languages[cn.UserIDString]="zh-CN";locale.lang.Languages[fallback.UserIDString]="missing";
  BasePlayer.activePlayerList.AddRange(new[]{en,zh,cn,fallback,new BasePlayer{IsConnected=false},new BasePlayer{IsNpc=true}});
  locale.Broadcast("IncomingWarning",5);
  Check(en.Messages.Single().Contains("5 minutes")&&zh.Messages.Single().Contains("5 分钟")&&cn.Messages.Single()==zh.Messages.Single()&&fallback.Messages.Single()==en.Messages.Single(),"mixed language broadcast and unsupported-language fallback");
  Check(locale.Chats.Count==4,"broadcast excludes disconnected players and NPCs");
  locale.Say(zh,"C4Reserved",500,locale.Text(zh,"Mineral.hqm"),4500);Check(zh.Messages.Last().Contains("500 高品质金属矿")&&zh.Messages.Last().Contains("4500"),"C4 reservation includes localized mineral and exact amounts");
  locale.Say(en,"Gathered",500,locale.Text(en,"Mineral.hqm"),4500,1000);Check(en.Messages.Last().Contains("500 high quality metal ore")&&en.Messages.Last().Contains("4500")&&en.Messages.Last().Contains("1000"),"mining settlement English amounts preserved");
  foreach(var language in new[]{"en","zh","zh-CN"})foreach(var key in locale.lang.Tables["en"].Keys)Check(locale.lang.Tables[language].ContainsKey(key)&&!string.IsNullOrWhiteSpace(locale.lang.Tables[language][key]),"all message keys translated");
  Check(locale.Reason(zh,"Footprint intersects a native no-build volume.").Contains("禁止建造")&&locale.Reason(en,"Footprint intersects a native no-build volume.")=="Footprint intersects a native no-build volume.","known rejection follows player language");Check(locale.Reason(zh,"native diagnostic")=="native diagnostic","unknown native diagnostics retained");locale.Say(null,"Gathered",1,"ore",0,0);locale.Unload();

  for(int wave=0;wave<100;wave++){
   var t=Boot(true);BasePlayer.activePlayerList.Add(new BasePlayer());t.BeginWave(false,false);var plans=t.eventState.Points;
   Check(plans.Count>=7&&plans.Count<=10,"wave count range");Check(plans.Select(p=>p.Mineral).Distinct().Count()==4,"four minerals guaranteed");
   Check(plans.Count(p=>p.Width==30&&p.ContainsCrate)==1&&plans.Count(p=>p.Width==20&&p.ContainsCrate)==2&&plans.Where(p=>p.Width==10).All(p=>!p.ContainsCrate),"default sizes and boxes");
   Check(t.Chats.Count==1&&!t.Chats[0].Contains("X")&&Near((float)t.eventState.DueUtc-(float)t.Now,300),"generic five-minute warning");t.Unload();
  }
  var markers=Boot(true);GameManager.server.AutoFactory=true;var medium=NewNode(markers,"sulfur",20);medium.Wave="own";markers.RefreshMapMarkers(medium);
  Check(medium.NameMarker!=null&&medium.RadiusMarker!=null&&medium.NameMarker.markerShopName.Contains("中型")&&medium.NameMarker.markerShopName.Contains("Medium")&&medium.NameMarker.markerShopName.Contains("sulfur")&&medium.NameMarker.markerShopName.Contains("20"),"default medium marker bilingual mineral size");
  Check(!medium.NameMarker.enableSaving&&!medium.RadiusMarker.enableSaving&&!medium.NameMarker.enabled&&medium.NameMarker.OwnerID==0&&Near(medium.RadiusMarker.radius,.18f),"markers public non-saving with native radius");
  int markerCalls=GameManager.server.Calls;markers.RefreshMapMarkers(medium);markers.Sweep();Check(GameManager.server.Calls==markerCalls,"marker refresh never duplicates pair");
  markers.settings.MapMarkers.LabelLanguage="en";markers.RefreshMapMarkers(medium);Check(!medium.NameMarker.markerShopName.Contains("中型")&&medium.NameMarker.markerShopName.Contains("Medium"),"shared map label language configurable");
  var small=NewNode(markers,"stone",10);small.Wave="own";markers.RefreshMapMarkers(small);Check(small.NameMarker==null&&small.RadiusMarker==null,"small unmarked by default");markers.settings.MapMarkers.ShowSmall=true;markers.RefreshMapMarkers(small);Check(small.NameMarker!=null,"small optional marker");
  var large=NewNode(markers,"metal",30);large.Wave="own";markers.RefreshMapMarkers(large);Check(large.NameMarker!=null&&large.RadiusMarker.color1.r==1,"large orange pair by default");
  var hidden=NewNode(markers,"hqm",20);hidden.Wave="own";hidden.Preview=true;markers.RefreshMapMarkers(hidden);Check(hidden.NameMarker==null,"preview unmarked");hidden.Preview=false;hidden.Falling=true;markers.RefreshMapMarkers(hidden);Check(hidden.NameMarker==null,"falling point not leaked");hidden.Falling=false;hidden.Wave=null;markers.RefreshMapMarkers(hidden);Check(hidden.NameMarker==null,"manual diagnostic nodes unmarked");
  var foreign=new MapMarkerGenericRadius();int stockBefore=medium.Stock.Remaining;var removedName=medium.NameMarker;var removedRadius=medium.RadiusMarker;markers.MapMarkersCommand(Command(null,"off"));Check(removedName.IsDestroyed&&removedRadius.IsDestroyed&&medium.Stock.Remaining==stockBefore&&markers.nodes.ContainsKey(medium.Id)&&!foreign.IsDestroyed,"global off removes only own markers preserving ores and stock");
  markers.MapMarkersCommand(Command(new BasePlayer(),"on"));Check(!markers.settings.MapMarkers.Enabled,"ordinary players cannot enable map markers");markers.MapMarkersCommand(Command(null,"on"));Check(medium.NameMarker!=null&&medium.Stock.Remaining==stockBefore,"admin toggle restores marker without resources");
  removedName=medium.NameMarker;removedRadius=medium.RadiusMarker;markers.RemoveNode(medium);Check(removedName.IsDestroyed&&removedRadius.IsDestroyed&&!foreign.IsDestroyed,"remove or swap cleans marker pair only");
  var depletedName=large.NameMarker;var depletedRadius=large.RadiusMarker;large.Stock.Claim(large.Stock.Available,false);markers.CompleteNode(large);Check(depletedName.IsDestroyed&&depletedRadius.IsDestroyed,"depletion removes markers before public crate");
  var killedName=small.NameMarker;var killedRadius=small.RadiusMarker;small.Ore.Kill();markers.OnEntityKill(small.Ore);Check(killedName.IsDestroyed&&killedRadius.IsDestroyed,"external ore death clears markers");markers.Unload();
  markers=Boot(true);GameManager.server.AutoFactory=true;medium=NewNode(markers,"hqm",20);medium.Wave="own";VendingMachineMapMarker.FailSpawn=true;markers.RefreshMapMarkers(medium);Check(markers.nodes.ContainsKey(medium.Id)&&medium.Stock.Remaining==medium.Stock.Total&&!medium.Faulted&&medium.NameMarker==null&&medium.RadiusMarker==null,"partial marker spawn failure cleans both but keeps mine economy");markerCalls=GameManager.server.Calls;markers.RefreshMapMarkers(medium);Check(GameManager.server.Calls==markerCalls,"marker failure retry throttled");VendingMachineMapMarker.FailSpawn=false;Time.realtimeSinceStartup=11;markers.Sweep();Check(medium.NameMarker!=null&&medium.RadiusMarker!=null,"missing markers recover from same ore");removedName=medium.NameMarker;removedRadius=medium.RadiusMarker;markers.Unload();Check(removedName.IsDestroyed&&removedRadius.IsDestroyed,"unload clears only live markers");
  foreach(float invalidRadius in new[]{0f,float.NaN,3f}){markers=Boot(true);markers.settings.MapMarkers.Radius=invalidRadius;bool rejected=false;try{markers.ValidateEventConfig();}catch{rejected=true;}Check(rejected,"invalid radius refused");markers.Unload();}
  markers=Boot(true);markers.settings.MapMarkers.LabelLanguage="unknown";bool invalidLocale=false;try{markers.ValidateEventConfig();}catch{invalidLocale=true;}Check(invalidLocale,"unknown shared marker language refused");markers.Unload();
  var policy=Boot(true);Check(!policy.settings.AvoidNaturalResources&&policy.settings.AllowRivers,"latest default permits natural resources and rivers");
  foreach(float ground in new[]{-2f,0f,2f})Check(Rules.WaterAllowed(ground,3,0,true,true,false),"river bed may be submerged or below sea level");
  Check(!Rules.WaterAllowed(-2,0,0,true,false,true),"open ocean remains blocked");
  Check(!Rules.WaterAllowed(-2,0,0,true,true,true),"ocean at river mouth remains blocked");
  Check(!Rules.WaterAllowed(2,3,0,false,true,false),"explicit river avoidance restores dry-ground rule");
  Check(!Rules.WaterAllowed(2,3,0,true,false,false),"lake or unknown water not mistaken for river");
  Check(Rules.WaterAllowed(4,3,0,true,false,false),"ordinary dry land still allowed");
  Check(!Rules.WaterAllowed(float.NaN,3,0,true,true,false)&&!Rules.WaterAllowed(1,float.NaN,0,true,true,false),"river permission never bypasses invalid height data");
  var noBuildPoint=new Vector3(10,1,20);Physics.NoBuildHits=false;Check(!OverlapsNoBuild(noBuildPoint,30),"outside native no-build volume is allowed without 200m buffer");
  Physics.NoBuildHits=true;Check(OverlapsNoBuild(noBuildPoint,30)&&Near(Physics.LastRadius,Rules.Radius(30))&&Physics.LastMask==Rust.Layers.Mask.Prevent_Building&&Physics.LastInteraction==QueryTriggerInteraction.Collide,"full giant footprint checks exact native prevention layer including trigger colliders");Physics.NoBuildHits=false;
  var site=new Vector3(300,1,300);policy.ValidateEventSite(ref site,10);Check(!policy.LastAvoidNatural,"event validator receives current natural-resource policy");
  BaseNetworkable.serverEntities.Add(new ResourceEntity());BaseNetworkable.serverEntities.Add(new BaseVehicle());BaseNetworkable.serverEntities.Add(new BuildingBlock());BaseNetworkable.serverEntities.Add(new ResourceEntity{OwnerID=456});
  policy.RefreshScene();Check(policy.siteEntities.Count(e=>e is ResourceEntity&&e.OwnerID==0)==0&&policy.siteEntities.Any(e=>e is BaseVehicle)&&policy.siteEntities.Any(e=>e is BuildingBlock)&&policy.siteEntities.Any(e=>e.OwnerID!=0),"natural resource removal preserves owned entities, buildings and vehicles");
  policy.roads.Add(new Corridor{A=new Vector3(200,0,300),B=new Vector3(400,0,300)});Check(policy.ValidateEventSite(ref site,10)=="Road/rail corridor.","road and railway clearance retained when rivers and natural resources allowed");policy.Unload();
  var x=Boot(true);x.settings.MineralWeights["unknown"]=1;bool invalid=false;try{x.ValidateEventConfig();}catch{invalid=true;}Check(invalid,"unknown weight rejected");x.Unload();
  x=Boot(true);x.settings.MaximumMeteors=33;invalid=false;try{x.ValidateEventConfig();}catch{invalid=true;}Check(invalid,"invalid cap rejected");x.Unload();
  x=Boot(true);x.BeginWave(true,true);x.SiteProblem="unsafe";for(int i=0;i<2000&&x.eventState.Phase=="Planning";i++){x.TickFrame();x.DrainMeteor();}
  Check(x.searchAttempts==12000&&x.eventState.Phase=="Idle"&&x.nodes.Count==0&&ItemManager.Created.Count==0,"bounded failed planning emits no items");x.Unload();
  x=Boot(true);var old=NewNode(x,"stone",10);old.Wave="old";x.settings.CandidatesPerTick=1;x.BeginWave(false,false);x.SiteProblem="unsafe";x.TickFrame();x.DrainMeteor();
  Check(x.searchAttempts==1&&!old.Ore.IsDestroyed,"warning/planning retains previous ore and tick cap");x.SiteProblem=null;
  // deterministic spread prevents stand-in candidates from colliding.
  for(int i=0;i<500&&x.eventState.Phase=="Planning";i++){x.TickFrame();x.DrainMeteor();}Check(x.eventState.Phase=="Announced","safe search plans all nodes");
  x.settings.Automatic=true;x.SiteProblem="built after planning";Time.realtimeSinceStartup=300;x.TickFrame();x.DrainMeteor();Check(!old.Ore.IsDestroyed&&x.eventState.Phase=="Idle"&&x.settings.Automatic,"prelaunch recheck preserves old ore");x.Unload();
  x=Boot(true);GameManager.server.AutoFactory=true;x.BeginWave(true,true);for(int i=0;i<500&&x.eventState.Phase=="Planning";i++){x.TickFrame();x.DrainMeteor();}
  x.TickFrame();x.DrainMeteor();x.TickFrame();x.DrainMeteor();var all=x.eventState.Points.ToArray();Check(x.eventState.Phase=="Falling"&&x.nodes.Count==1,"first launch follows full planning");
  var air=x.nodes.Values.Single();Check(air.Falling&&air.Preview&&air.Ore.Colliders.All(c=>!c.enabled)&&Near(air.Ore.transform.localScale.x,Rules.Scale(30)),"full-scale harmless airborne preview");
  var miner=new BasePlayer();int total=air.Stock.Remaining;OreAttackPrefix(air.Ore,Pick(miner));Check(air.Stock.Remaining==total&&ItemManager.Created.Count==0,"airborne preview mining closed");
  Time.realtimeSinceStartup=2;x.TickFrame();x.DrainMeteor();Check(x.nodes.Count==1,"launch spacing prevents early second meteor");Time.realtimeSinceStartup=3;x.TickFrame();x.DrainMeteor();Check(x.nodes.Count==2,"next meteor starts three seconds later");
  for(int s=4;s<=45;s++){Time.realtimeSinceStartup=s;x.timer.Step();x.TickFrame();x.DrainMeteor();}
  Check(x.eventState.Phase=="Active"&&x.nodes.Count==all.Length&&x.nodes.Values.All(n=>!n.Falling&&n.Ore.Colliders.All(c=>c.enabled)),"entire wave lands and re-enables colliders");
  Check(x.eventState.NextUtc-x.Now>=90*60&&x.eventState.NextUtc-x.Now<=120*60,"next wave randomized after final landing");
  foreach(var n in x.nodes.Values.ToArray()){OreAttackPrefix(n.Ore,Pick(miner));Check(n.Stock.Remaining==n.Stock.Total,"landed preview cannot harvest");}
  Check(ItemManager.Created.Count==0&&x.audit.Receipts.Count==0&&x.crates.Count==0,"preview has no economic outputs");x.EventStop(Command(null));x.DrainMeteor();Check(x.nodes.Count==0&&!x.settings.Automatic,"stop cleans all preview ore");x.Unload();
  x=Boot(true);GameManager.server.AutoFactory=true;x.BeginWave(true,true);while(x.eventState.Phase=="Planning"){x.TickFrame();x.DrainMeteor();}x.TickFrame();x.DrainMeteor();x.TickFrame();x.DrainMeteor();air=x.nodes.Values.Single();x.SiteProblem="player moved in";Time.realtimeSinceStartup=8;x.timer.Step();x.DrainMeteor();Check(air.Ore.IsDestroyed&&air.Plan.State=="Cancelled"&&ItemManager.Created.Count==0,"unsafe landing cancels harmlessly");x.Unload();
  x=Boot(true);var p=new PointPlan{Start=new Vector3(0,250,0),Landing=new Vector3(300,0,300)};var mid=FlightPoint(p,.5f);Check(Near(mid.x,150)&&Near(mid.y,187.5f)&&FlightPoint(p,1)==p.Landing,"diagonal accelerating curve endpoints");
  Check(Near(SegmentDistance(new Vector3(5,0,5),Vector3.zero,new Vector3(10,0,0)),5)&&Near(SegmentDistance(new Vector3(20,0,0),Vector3.zero,new Vector3(10,0,0)),10),"road segment and endpoint clearance");
  var earned=new LootContainer();GameManager.server.Next=earned;x.CreateRewardCrate(new Vector3(10,1,10),false);double deadline=x.eventState.Crates.Single().Expires;
  x.CancelWave(true);Check(!earned.IsDestroyed&&x.eventState.Crates.Single().Expires==deadline,"cancel/next wave preserves earned box deadline");int fills=LootContainer.Fills;x.Unload();
  var reload=new MeteorShower();reload.settings.Enabled=true;reload.LoadAudit();reload.LoadEventState();Check(reload.crates.ContainsKey(earned)&&LootContainer.Fills==fills&&reload.eventState.Crates.Single().Expires==deadline,"normal reload adopts actual box without refill or timer reset");reload.Unload();
  x=Boot(true);var reserved=new ChargeTicket{Id="restart-c4",State="Reserved",Owner=123,Position=new Vector3(9,1,12)};x.audit.Tickets.Add(reserved);x.SaveAudit();x.LoadEventState();
  Check(reserved.State=="RefundDue","restart restores known unconsumed C4 refund");x.ProcessRefunds();x.ProcessRefunds();Check(reserved.State=="Refunded"&&ItemManager.Drops.Sum(d=>d.item.amount)==1,"restart refund exactly once at last known position");x.Unload();
  x=Boot(true);var debt=new CrateDebt{Id="earned",Position=new Vector3(10,1,10)};x.eventState.OwedCrates.Add(debt);x.SaveEventState(debt);x.BetterLoot=new Plugin{IsLoaded=false};x.FulfillCrate(debt);Check(debt.State=="Pending"&&x.crates.Count==0,"loot provider not ready retains unissued reward");
  x.BetterLoot.IsLoaded=true;GameManager.server.Next=new LootContainer();x.FulfillCrate(debt);fills=LootContainer.Fills;x.FulfillCrate(debt);Check(debt.State=="Done"&&x.crates.Count==1&&LootContainer.Fills==fills,"earned box issued once after provider ready");x.Unload();
  x=Boot(true);debt=new CrateDebt{Id="broken",Position=Vector3.zero};x.eventState.OwedCrates.Add(debt);x.SaveEventState(debt);GameManager.server.Next=new LootContainer{ThrowCrateSpawn=true};x.FulfillCrate(debt);int calls=GameManager.server.Calls;x.FulfillCrate(debt);Check(debt.State=="Review"&&GameManager.server.Calls==calls,"ambiguous crate spawn is not replayed");x.Unload();
  x=Boot(true);x.audit.Created-=100;x.audit.Tickets.Add(new ChargeTicket{Id="old-wipe",State="Reserved",Owner=123});x.SaveAudit();x.LoadEventState();x.ProcessRefunds();Check(x.audit.Tickets.Count==0&&ItemManager.Created.Count==0,"wipe archives tickets without paying into new economy");x.Unload();
  x=Boot(true);x.audit.Tickets.Add(new ChargeTicket{Id="ambiguous-only",State="Uncertain",Owner=123});x.SaveAudit();x.LoadAudit();Check(!x.auditReady,"uncertain ticket alone closes settlement");x.Unload();
  x=Boot(true);var held=NewNode(x,"hqm",10);var placer=new BasePlayer();var a=Attach(x,held,placer);var nestedCharge=Attach(x,held,placer);placer.inventory.Callback=()=>ExplodePrefix(nestedCharge,Vector3.zero);ExplodePrefix(a,Vector3.zero);placer.inventory.Callback=null;x.ProcessRefunds();Check(held.Stock.Remaining==2000&&held.Stock.Reserved==0&&placer.inventory.Delivered.Where(i=>i.info.shortname=="hq.metal.ore").Sum(i=>i.amount)==500&&placer.inventory.Delivered.Count(i=>i.info.shortname=="explosive.timed")==1,"reentrant explosive callback cannot claim another share, unused C4 refunded");x.Unload();
  x=Boot(true);bool beforeLoad=x.eventLoaded;x.Unload();Check(beforeLoad,"successful initialization records loaded state");
  var disabled=new MeteorShower();int saved=Interface.Oxide.DataFileSystem.Writes;disabled.Unload();Check(Interface.Oxide.DataFileSystem.Writes==saved,"disabled or failed initialization unload does not overwrite recovery state");
  x=Boot(true);Interface.Oxide.DataFileSystem.FailRead=true;int writes=Interface.Oxide.DataFileSystem.Writes;invalid=false;try{x.LoadAudit();}catch{invalid=true;}Check(invalid&&Interface.Oxide.DataFileSystem.Writes==writes,"corrupt financial input never overwritten");Interface.Oxide.DataFileSystem.FailRead=false;x.Unload();
  x=Boot(true);for(int c=1;c<=10;c++){var n=NewNode(x,"hqm",10);n.C4Count=c;n.Stock=new Stock(31);var owner=new BasePlayer();var bombs=new List<TimedExplosive>();for(int i=0;i<c;i++)bombs.Add(Attach(x,n,owner));Check(n.Stock.Reserved==31,"custom uneven budget reserves exact C4 count");foreach(var b in bombs)ExplodePrefix(b,Vector3.zero);Check(owner.inventory.Delivered.Sum(i=>i.amount)==31&&n.Stock.Remaining==0,"custom count settles exact budget");}x.Unload();
 }
 static void PlanningBudgetChecks(){
  var x=Boot(true);for(int i=0;i<1000;i++)BaseNetworkable.serverEntities.Add(new BuildingBlock());x.BeginWave(true,true);int before=BaseEntity.BoundsReads;x.TickFrame();Check(BaseEntity.BoundsReads==before&&x.searchAttempts==0,"event tick queues planning without a synchronous world snapshot");x.timer.Frame();Check(BaseEntity.BoundsReads==before&&x.geometryMaxSteps<=128,"first bounded scene collection slice precedes bounds indexing");
  before=BaseEntity.BoundsReads;x.PlanTick();x.timer.Frame(false);Check(BaseEntity.BoundsReads==before&&x.timer.OnceQueue.Count==1,"same-frame timer catchup cannot build another slice or duplicate pump");
  for(int i=0;i<200&&x.eventState.Phase=="Planning";i++){before=BaseEntity.BoundsReads;x.timer.Frame();Check(BaseEntity.BoundsReads-before<=128&&x.geometryMaxSteps<=128,"scene and remaining grid preparation keep the shared item cap");}
  Check(x.eventState.Phase=="Announced"&&x.searchAttempts>0,"deferred scene/index preparation resumes through the original candidate quota");x.Unload();
  x=Boot(true);x.BeginWave(true,true);x.SiteFilter=point=>{System.Threading.Thread.Sleep(4);return false;};x.TickFrame();for(int i=0;i<100&&x.searchAttempts==0;i++)x.timer.Frame();Check(x.searchAttempts==1,"slow candidate begins only after sliced scene preparation");x.PlanTick();x.timer.Frame(false);Check(x.searchAttempts==1,"slow candidate budget cannot reset in the same frame");x.timer.Frame();Check(x.searchAttempts==2,"pending candidate resumes on next frame");
  x.DrainMeteor();Check(x.searchAttempts==x.settings.CandidatesPerTick&&x.timer.OnceQueue.Count==0,"deferred slices preserve configured per-tick candidate ceiling");x.TickFrame();x.timer.Frame();Check(x.searchAttempts==x.settings.CandidatesPerTick+1,"next event tick replenishes quota once");int attempts=x.searchAttempts;x.Unload();x.timer.Frame();Check(x.searchAttempts==attempts&&x.planningGrid==null,"unload retires cached scene and pending planning callbacks");
 }
 static void ExactIndexChecks(){
 var t=Boot(true);var node=NewNode(t,"stone",10);var original=node.Ore;Check(t.Find(original)==node&&t.oreNodes.Count==1,"real node spawn installs exact managed ore index before native spawn callbacks");for(int i=0;i<100000;i++)if(t.Find(new BaseEntity())!=null)throw new Exception("foreign object claimed");Check(t.Find(new OreResourceEntity())==null&&t.oreNodes.Count==1,"100000 unrelated global-hook objects never enter the active ore index");t.nodes.Remove(node.Id);Check(t.Find(original)==null,"temporarily hidden planner node cannot be claimed through stale ore index");t.nodes[node.Id]=node;Check(t.Find(original)==node,"restoring planner visibility reuses the exact identity");original.Kill();t.OnEntityKill(original);Check(t.oreNodes.Count==0&&t.nodes.Count==0,"native ore destruction retires both exact indexes");
 var indexed=Boot(true);var indexedNode=NewNode(indexed,"stone",10);var a=new BasePlayer{userID=7};var b=new BasePlayer{userID=8};var first=Attach(indexed,indexedNode,a);var second=Attach(indexed,indexedNode,a);var third=Attach(indexed,indexedNode,b);Check(indexed.chargeOrder.Count==3&&indexed.chargeOwners[7]==2&&indexed.chargeOwners[8]==1&&indexed.NodeChargeSnapshot(indexedNode).Length==3,"native attachment populates exact node and current-owner indexes");indexed.charges[first].Consumed=true;indexed.ConsumeChargeOwner(first);indexed.ConsumeChargeOwner(first);Check(indexed.chargeOwners[7]==1,"repeat consumption retires exactly one current owner slot");indexed.RetireCharge(first,indexed.charges[first],false);Check(indexed.chargeOrder.Count==2&&indexed.chargeSlots.Count==2&&indexed.chargeOwners[7]==1,"exact retirement does not decrement a consumed owner twice");indexed.RemoveNode(indexedNode);Check(indexed.chargeOrder.Count==0&&indexed.nodeCharges.Count==0&&indexed.chargeSlots.Count==0&&indexed.chargeOwners.Count==0,"node cleanup retires all linked charge identities and current owners");
 var charge=new Charge{Owner=987654,LastPosition=new Vector3(4,5,6)};BasePlayer.OwnerLookups=0;for(int i=0;i<10000;i++)t.ActorFor(charge);Check(BasePlayer.OwnerLookups==2,"10000 missing-owner charges share one active/sleeping player lookup per retry interval");var actor=t.actors[charge.Owner];var connected=new BasePlayer{userID=charge.Owner};t.OnPlayerConnected(connected);Check(ReferenceEquals(t.ActorFor(charge).Player,connected)&&BasePlayer.OwnerLookups==2,"connection event replaces exact actor identity without another global lookup");connected.IsDestroyed=true;Time.realtimeSinceStartup+=2;t.ActorFor(charge);Check(BasePlayer.OwnerLookups==4,"destroyed actor allows one bounded identity refresh after the retry interval");
 }
 static void Main(){try{ExactIndexChecks();SettlementChecks();WearChecks();FinishChecks();EventChecks();PowderChecks();ToolHintChecks();PlanningBudgetChecks();Console.WriteLine(checks+" production meteor shower checks passed (stand-ins; not game acceptance).");}finally{if(Directory.Exists(FixtureRoot))Directory.Delete(FixtureRoot,true);}}
}
'''

def atomic_program():
    methods = [extract(r'^        private sealed class VectorJson'),
               extract(r'^        private T ReadSnapshot<T>'),
               extract(r'^        private void AtomicWrite'), extract(r'^        private sealed class Receipt')]
    setting = re.search(r'^        private static readonly JsonSerializerSettings SnapshotJson[^;]+;', SOURCE, re.M).group()
    return r"""
using System;using System.IO;using System.Text;using System.Collections.Generic;using Newtonsoft.Json;using UnityEngine;using Oxide.Core;
namespace UnityEngine {struct Vector3 {public float x,y,z;public Vector3(float a,float b,float c){x=a;y=b;z=c;}}}
namespace Oxide.Core {static class Interface {public static Host Oxide=new Host();public class Host {public string DataDirectory;}}}
class SnapshotTest {
 static class Rules {public static bool Finite(float n)=>!float.IsNaN(n)&&!float.IsInfinity(n);}
 class Payload {public int Count;public Vector3 Position;}
 class BadPayload {public int Broken=>throw new Exception("serialize failed");}
""" + setting + '\n'.join(methods) + r"""
 static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
 static void Main(){
  string dir=Path.Combine(Path.GetTempPath(),"meteor-atomic-"+Guid.NewGuid().ToString("N"));Interface.Oxide.DataDirectory=dir;
  try {
   var t=new SnapshotTest();t.AtomicWrite("event/state",new Payload{Count=1,Position=new Vector3(4,5,6)});
   var a=t.ReadSnapshot<Payload>("event/state");Check(a.Count==1&&a.Position.x==4&&a.Position.y==5&&a.Position.z==6,"exact vector roundtrip");
   t.AtomicWrite("event/state",new Payload{Count=2,Position=new Vector3(7,8,9)});a=t.ReadSnapshot<Payload>("event/state");Check(a.Count==2&&a.Position.z==9,"atomic replace roundtrip");
   string file=Path.Combine(dir,"event/state.json"), before=File.ReadAllText(file);bool failed=false;
   try{t.AtomicWrite("event/state",new BadPayload());}catch{failed=true;}Check(failed&&File.ReadAllText(file)==before,"serialize failure preserves committed file");
   Check(!File.Exists(file+".tmp")&&t.ReadSnapshot<Payload>("missing")==null,"no temporary residue, absent file recognized");
   File.WriteAllText(file,"{\"Position\":{\"x\":\"NaN\",\"y\":0,\"z\":0}}");failed=false;try{t.ReadSnapshot<Payload>("event/state");}catch{failed=true;}Check(failed,"nonfinite persisted vector refused");
   File.WriteAllText(file,"broken");failed=false;try{t.ReadSnapshot<Payload>("event/state");}catch{failed=true;}Check(failed&&File.ReadAllText(file)=="broken","corrupt input preserved for operator review");
   var debt=new Receipt{Id="powder",Item="hq.metal.ore",Actor=123,Requested=500,Delivered=500,State="Committed",PowderBudget=80,OreTotal=2500,OreBefore=0,PowderRequested=16,PowderDelivered=3,PowderState="Pending",PowderPosition=new Vector3(10,2,20)};
   t.AtomicWrite("event/medicine",debt);var restored=t.ReadSnapshot<Receipt>("event/medicine");Check(restored.PowderState=="Pending"&&restored.PowderDelivered==3&&restored.PowderRequested==16&&restored.PowderPosition.z==20,"production powder receipt survives real filesystem JSON roundtrip");
   Console.WriteLine("7 production atomic storage checks passed.");
  } finally {if(Directory.Exists(dir))Directory.Delete(dir,true);}
 }
}
"""


def production_program(body, *, real_files=False, geometry_adapter=False):
    """Actual continuations without auto-draining; native APIs remain explicit doubles."""
    program=stubs+'\n'.join(parts)+tests[:tests.index(' static void SettlementChecks(){')]+body+'\n}'
    program=program.replace('private BaseEntity[] siteEntities;', 'private IEnumerable<BaseEntity> siteEntities;')
    program=program.replace('private readonly List<Corridor> roads=', 'private List<Corridor> roads=').replace('private readonly List<Bounds> zones=', 'private List<Bounds> zones=')
    program=program.replace('private string ValidateSite(ref Vector3 p,float w,bool avoidNaturalResources=true)', 'private string ValidateSite(ref Vector3 p,float w,bool avoidNaturalResources=true,Node own=null)')
    program=program.replace('public static List<BaseNetworkable> serverEntities=new List<BaseNetworkable>();','public static EntityRegistry serverEntities=new EntityRegistry();')
    program=program.replace('class BaseNetworkable {','class EntityRegistry:List<BaseNetworkable>{public BaseNetworkable Find(NetworkableId id)=>this.FirstOrDefault(e=>e is BaseEntity b&&b.net!=null&&b.net.ID.Value==id.Value);}class NetworkableId{public ulong Value;public NetworkableId(ulong value){Value=value;}}class BaseNetworkable {')
    program=program.replace('public class Height {', 'public static Height WaterMap=new Height();public static Topology TopologyMap=new Topology();public class Topology{public int GetTopology(Vector3 point)=>0;}public class Height {')
    program=program.replace('static class TerrainMeta {','static class TerrainTopology{public const int RIVER=1,RIVERSIDE=2,OCEAN=4,OFFSHORE=8;}static class TerrainMeta {')
    if geometry_adapter:
        # Explicit legacy-site double; full geometry is covered by its dedicated production fixture.
        program=program.replace(extract(r'^        private IEnumerable<int> SiteSteps\('),"private IEnumerable<int> SiteSteps(GeometryContext context,SiteResult result,float width,bool oldNodes,PointPlan selected,Node own=null){var point=result.Point;result.Problem=ValidateEventSite(ref point,width,oldNodes,selected,own);result.Point=point;yield return 1;}")
    if real_files:
        for name in ('ReadSnapshot<T>','AtomicWrite'):
            pattern=r'^        private (?:T|void) '+name.replace('<','\\<').replace('>','\\>')+r'\('
            actual=extract(pattern)
            marker=' private T ReadSnapshot<T>(' if name.startswith('Read') else ' private void AtomicWrite('
            a=program.index(marker);opening=program.index('{',a);b=opening+1;depth=1
            while depth:depth+=(program[b]=='{')-(program[b]=='}');b+=1
            program=program[:a]+actual+program[b:]
    return program

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='meteor-shower-tests-') as folder:
        work = Path(folder)
        map_tests = r''' static void FixedPointMapChecks(){
 var t=Boot(true);t.settings.Points=Enumerable.Range(0,4).Select(i=>new PointOverride{X=100+i*100,Z=100,Width=10}).ToList();t.settings.FixedPointSeed=42;t.settings.FixedPointSize=4000;t.settings.FixedPointWipe="current-save";t.BeginWave(true,true);Check(t.eventState.Points.All(p=>p.Fixed),"explicitly current map keeps authored fixed coordinates");
 t=Boot(true);t.settings.Points=Enumerable.Range(0,4).Select(i=>new PointOverride{X=100+i*100,Z=100,Width=10}).ToList();t.settings.FixedPointSeed=42;t.settings.FixedPointSize=4000;t.settings.FixedPointWipe="old-save";t.BeginWave(true,true);Check(t.eventState.Points.All(p=>!p.Fixed),"same seed new save uses current-world safe planner");
 t=Boot(true);t.settings.Points=Enumerable.Range(0,4).Select(i=>new PointOverride{X=100+i*100,Z=100,Width=10}).ToList();t.BeginWave(true,true);Check(t.eventState.Points.All(p=>!p.Fixed),"unknown fixed-point map cannot inherit world coordinates");
 }'''
        program=stubs + '\n'.join(parts) + tests
        program=program.replace(extract(r'^        private IEnumerable<int> SiteSteps\('),"private IEnumerable<int> SiteSteps(GeometryContext context,SiteResult result,float width,bool oldNodes,PointPlan selected,Node own=null){var point=result.Point;result.Problem=ValidateEventSite(ref point,width,oldNodes,selected);result.Point=point;yield return 1;}")
        program=program.replace('private readonly List<Corridor> roads=', 'private List<Corridor> roads=').replace('private readonly List<Bounds> zones=', 'private List<Bounds> zones=')

        rename=('Settle','ProcessRefunds','ProcessPendingPowder','Sweep','RemoveNode','LoadAudit','LoadEventState','FulfillCrate')
        for name in rename:
            program=re.sub(r'(private (?:void|bool) )'+name+r'(\()',r'\1Queued'+name+r'\2',program,count=1)
        program=program.replace('private static bool ExplodePrefix(', 'private static bool QueuedExplodePrefix(',1).replace('private static void StickPrefix(', 'private static void QueuedStickPrefix(',1)
        program=program.replace('LoadAudit();if(!MeteorRuntimeOwned())return;', 'QueuedLoadAudit();if(!MeteorRuntimeOwned())return;').replace('LoadEventState();if(!MeteorRuntimeOwned())return;', 'QueuedLoadEventState();if(!MeteorRuntimeOwned())return;')
        wrappers=r''' void LoadAudit(){meteorRuntime=null;QueuedLoadAudit();instance=this;ClaimMeteorRuntime();BindMeteorWork();}void LoadEventState(){instance=this;ClaimMeteorRuntime();QueuedLoadEventState();BindMeteorWork();} bool draining;void DrainMeteor(){if(draining)return;draining=true;try{int cap=1000000;while(timer.OnceQueue.Count>0&&cap-->0)timer.Frame();if(cap<=0)throw new Exception("continuation did not drain");}finally{draining=false;}}
 void Settle(Node node,Actor actor,int amount){QueuedSettle(node,actor,amount);DrainMeteor();}
 void ProcessRefunds(){QueuedProcessRefunds();DrainMeteor();}void ProcessPendingPowder(){QueuedProcessPendingPowder();DrainMeteor();}
 void FulfillCrate(CrateDebt debt){QueuedFulfillCrate(debt);DrainMeteor();}
 void Sweep(){QueuedSweep();DrainMeteor();}void RemoveNode(Node node,bool killOre=true){QueuedRemoveNode(node,killOre);DrainMeteor();}
 static bool ExplodePrefix(TimedExplosive entity,Vector3 point){bool value=QueuedExplodePrefix(entity,point);instance?.DrainMeteor();return value;}
 static void StickPrefix(TimedExplosive entity,BaseEntity parent){QueuedStickPrefix(entity,parent);}
 Delivery DeliverItems(string name,int amount,Actor actor){Delivery result=new Delivery();QueuePayment(name,amount,actor,value=>result=value);DrainMeteor();return result;}
 '''
        program=program.replace('foreach(var a in q)a();}', 'foreach(var a in q)a();DrainMeteor();}')
        program=program.replace(' static void Main(){',wrappers+' static void Main(){',1)
        program=program.replace('private string ValidateSite(ref Vector3 p,float w,bool avoidNaturalResources=true)', 'private string ValidateSite(ref Vector3 p,float w,bool avoidNaturalResources=true,Node own=null)')
        program=program.replace('private BaseEntity[] siteEntities;', 'private IEnumerable<BaseEntity> siteEntities;')
        program=program.replace('public static List<BaseNetworkable> serverEntities=new List<BaseNetworkable>();','public static EntityRegistry serverEntities=new EntityRegistry();')
        program=program.replace('class BaseNetworkable {','class EntityRegistry:List<BaseNetworkable>{public BaseNetworkable Find(NetworkableId id)=>this.FirstOrDefault(e=>e is BaseEntity b&&b.net!=null&&b.net.ID.Value==id.Value);}class NetworkableId{public ulong Value;public NetworkableId(ulong value){Value=value;}}class BaseNetworkable {')

        program=program.replace(' static void Main(){',map_tests+' static void Main(){FixedPointMapChecks();',1)
        program=program.replace('auditJournal.Append(values);','Interface.Oxide.DataFileSystem.Writes++;if(Interface.Oxide.DataFileSystem.FailWrite)throw new IOException(\"write failed\");auditJournal.Append(values);')
        (work / 'Program.cs').write_text(program)
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings><NoWarn>0649;0169;8981;0108;0436</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>' + escape(str(ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll')) + '</HintPath></Reference></ItemGroup></Project>')
        (work / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)
        (work / 'Program.cs').write_text(atomic_program())
        newtonsoft = ROOT / 'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        if not newtonsoft.is_file():
            raise SystemExit('Installed Newtonsoft.Json.dll is required for the atomic storage check.')
        (work / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Nullable>disable</Nullable><ImplicitUsings>disable</ImplicitUsings></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>' + escape(str(newtonsoft)) + '</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet, 'run', '--project', str(work / 'Test.csproj'), '--verbosity', 'quiet'], check=True)

if __name__ == '__main__':
    main()
