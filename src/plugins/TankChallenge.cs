using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;
using UnityEngine.AI;
using Rust.Ai.Gen2;

namespace Oxide.Plugins
{
    [Info("TankChallenge", "OWALabuy", "1.1.7")]
    [Description("Four-tier smoke summoned PVE tank challenges with scientists, owned loot and durable refunds.")]
    public class TankChallenge : RustPlugin
    {
        [PluginReference] private Plugin TruePVE, PreventLooting, BetterLoot, TankChallengeLoot, OilRigCards, ZaoPills;
        private const string Prefab = "assets/prefabs/npc/m2bradley/bradleyapc.prefab";
        private const string NormalNpc = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_bradley.prefab";
        private const string HeavyNpc = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_bradley_heavy.prefab";
        private const string PlanePrefab="assets/prefabs/npc/cargo plane/cargo_plane.prefab";
        private const string ChutePrefab="assets/prefabs/misc/parachute/parachute.prefab";
        private const string PatchId = "owalabuy.tankchallenge";
        private const float Radius = 100f, Step = 8f, Clearance = 5f;
        private const int Width = 23;
        private static TankChallenge instance;
        private Harmony harmony;
        private bool healthy, patched, cleaning, initialized;
        private Plugin verifiedLootPlugin;
        private bool lootBatchProtocol;
        private Settings settings;
        private Ledger data;
        private long[] runtimeSlot;
        private long runtimeTicket;
        private void BindRuntime()
        {
            const string key="owalabuy.rustserver.tank-runtime.v1";
            runtimeSlot=AppDomain.CurrentDomain.GetData(key) as long[];
            if(runtimeSlot==null||runtimeSlot.Length!=1){runtimeSlot=new long[1];AppDomain.CurrentDomain.SetData(key,runtimeSlot);}
            runtimeSlot[0]=unchecked(runtimeSlot[0]+1);if(runtimeSlot[0]==0)runtimeSlot[0]++;
            runtimeTicket=runtimeSlot[0];
        }
        private bool RuntimeGenerationCurrent() => runtimeSlot!=null&&runtimeTicket!=0&&runtimeSlot[0]==runtimeTicket;
        private RecordJournal ledgerJournal;
        private readonly Dictionary<ulong, HashSet<string>> pendingRefundsByOwner = new Dictionary<ulong, HashSet<string>>();
        private readonly Dictionary<string, ulong> refundOwners = new Dictionary<string, ulong>();
        private readonly Dictionary<string, ulong> reviewRefundOwners = new Dictionary<string, ulong>();
        private readonly Dictionary<ulong,int> reviewRefundCounts = new Dictionary<ulong,int>();
        private readonly HashSet<ulong> reservedItems = new HashSet<ulong>();
        private readonly Dictionary<ulong, ulong> reservationOwners = new Dictionary<ulong, ulong>();
        private int groundMask, obstacleMask, navigationObstacleMask, geometryBudget;
        private readonly Collider[] overlaps = new Collider[64];
        private readonly RaycastHit[] groundHits = new RaycastHit[64];
        private string groundFailure;
        private readonly Dictionary<BaseEntity, Record> entities = new Dictionary<BaseEntity, Record>();
        private static Record emission, deathScope, corpseScope;
        private readonly HashSet<ulong> queuedSignals = new HashSet<ulong>();
        private readonly Dictionary<ulong,ulong> pendingLocations = new Dictionary<ulong,ulong>();
        private readonly List<BaseEntity> nativeRewards = new List<BaseEntity>();
        private static readonly FieldInfo FinalDestination = AccessTools.Field(typeof(BradleyAPC), "finalDestination");
        private static readonly FieldInfo TankTarget = AccessTools.Field(typeof(BradleyAPC), "mainGunTarget");
        private static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
        private string DataPath => Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");

        private sealed class Tier
        {
            public string Name; public ulong Skin; public float Health; public int Normal, Heavy, Crates;
        }
        private static readonly Dictionary<string, Tier> Tiers = new Dictionary<string, Tier>
        {
            ["easy"] = new Tier { Name="简单", Skin=78802410201, Health=1000, Normal=6, Heavy=2, Crates=9 },
            ["medium"] = new Tier { Name="中等", Skin=78802410202, Health=2000, Normal=7, Heavy=3, Crates=15 },
            ["hard"] = new Tier { Name="困难", Skin=78802410203, Health=3000, Normal=8, Heavy=4, Crates=21 },
            ["elite"] = new Tier { Name="精英", Skin=78802410204, Health=4000, Normal=10, Heavy=6, Crates=27 }
        };
        private sealed class Settings
        {
            [JsonProperty("Allow player tank signals")] public bool Enabled = false;
            [JsonProperty("Maximum simultaneous challenges")] public int MaxActive = 4;
            [JsonProperty("Cooldown seconds per player per tier")] public int Cooldown = 900;
            [JsonProperty("Challenge lifetime seconds")] public int Lifetime = 3600;
            [JsonProperty("Seconds without team in area")] public int Absence = 300;
            [JsonProperty("Tank crates per difficulty")] public Dictionary<string,int> CrateCounts = new Dictionary<string,int>
                { ["easy"]=9, ["medium"]=15, ["hard"]=21, ["elite"]=27 };
        }
        private sealed class Battle
        {
            public string Id, Tier, Phase = "preparing";
            public ulong Owner, TankId, Token, SignalId, OriginalItem; public int OriginalAmount;
            public List<ulong> Looters = new List<ulong>();
            public List<ulong> Npcs = new List<ulong>();
            public List<ulong> Rewards = new List<ulong>();
            public List<ulong> Issued = new List<ulong>();
            public float X, Y, Z;
            public double Started, Absent, CooldownUntil;
            public bool Test, ConsumptionCommitted, CleanupPending;
            [JsonIgnore] public Vector3 Center { get => new Vector3(X,Y,Z); set {X=value.x;Y=value.y;Z=value.z;} }
            [JsonIgnore] public BradleyAPC Tank;
            [JsonIgnore] public CargoPlane Plane;
            [JsonIgnore] public Vector3 Landing;
            [JsonIgnore] public double AirStarted;
            [JsonIgnore] public float LandingStable;
            [JsonIgnore] public RigidbodyConstraints GroundConstraints;
            [JsonIgnore] public WheelCollider[] Wheels;
            [JsonIgnore] public Vector3 LastProgressPosition;
            [JsonIgnore] public float LastProgress, NextProbe, NextPlan;
            [JsonIgnore] public int Replans;
            [JsonIgnore] public bool Blocked;
            [JsonIgnore] public string MotionFailure;
            [JsonIgnore] public List<Vector3> Trail = new List<Vector3>();
            [JsonIgnore] public List<Vector3> Patrol = new List<Vector3>();
            [JsonIgnore] public Vector3 RecoveryTarget, RecoveryOrigin, PreferredHeading;
            [JsonIgnore] public bool RecoveryReverse;
            [JsonIgnore] public float RecoveryUntil;
            [JsonIgnore] public int Recoveries;
            [JsonIgnore] public readonly HashSet<BaseEntity> Entities = new HashSet<BaseEntity>();
            [JsonIgnore] public readonly LinkedList<BaseEntity> EntityOrder = new LinkedList<BaseEntity>();
        }
        private sealed class Refund { public ulong Owner, ItemUid, OriginalItem; public int OriginalAmount; public string Tier; public bool Delivered, ConsumptionCommitted; [JsonProperty(DefaultValueHandling=DefaultValueHandling.Ignore)] public bool Materializing; [JsonProperty(DefaultValueHandling=DefaultValueHandling.Ignore)] public bool Review; }
        private sealed class Preparation { public ulong Owner, ItemUid, SignalId; public int Amount; public string Tier; }
        private sealed class Ledger
        {
            public string Wipe, Epoch;
            public long Sequence;
            public bool CooldownReduced20260929;
            public List<Battle> Battles = new List<Battle>();
            public Dictionary<string, Refund> Refunds = new Dictionary<string, Refund>();
            public Dictionary<ulong, Dictionary<string,double>> Cooldowns = new Dictionary<ulong, Dictionary<string,double>>();
            public Dictionary<ulong,Preparation> Preparations = new Dictionary<ulong,Preparation>();
            public Dictionary<ulong,double> Signals = new Dictionary<ulong,double>();
        }
        private sealed class Record { public Battle Battle; public string Kind; public ulong Id; public double Expires; public bool Dead, ExpiryWarned; public Vector3 Home; public ulong Owner; public LinkedListNode<BaseEntity> Node; }
        private readonly LinkedList<BaseEntity> expirySweep = new LinkedList<BaseEntity>();
        private readonly Dictionary<BaseEntity,LinkedListNode<BaseEntity>> expiryNodes = new Dictionary<BaseEntity,LinkedListNode<BaseEntity>>();
        private void TrackEntity(BaseEntity entity,Record record,bool plannedOwner=false)
        {
            if(entities.TryGetValue(entity,out var old)){old.Battle.Entities.Remove(entity);if(old.Node!=null)old.Battle.EntityOrder.Remove(old.Node);}
            record.Owner=plannedOwner?record.Battle.Token:entity.OwnerID;
            if(record.Id==0&&entity.net!=null)record.Id=entity.net.ID.Value;
            entities[entity]=record;record.Battle.Entities.Add(entity);record.Node=record.Battle.EntityOrder.AddLast(entity);
            if(expiryNodes.TryGetValue(entity,out var node)){expirySweep.Remove(node);expiryNodes.Remove(entity);}
            if(record.Expires>0)expiryNodes[entity]=expirySweep.AddLast(entity);
        }
        private void ForgetEntity(BaseEntity entity,Record expected=null)
        {
            if(!entities.TryGetValue(entity,out var record)||expected!=null&&!ReferenceEquals(record,expected))return;
            entities.Remove(entity);record.Battle.Entities.Remove(entity);if(record.Node!=null)record.Battle.EntityOrder.Remove(record.Node);record.Node=null;
            if(expiryNodes.TryGetValue(entity,out var node)){expirySweep.Remove(node);expiryNodes.Remove(entity);}
        }
        public static class Rules
        {
            public static bool Refundable(string phase, bool systemFailure, bool test) => systemFailure && !test && (phase == "preparing" || phase == "delivery" || phase == "descending" || phase == "tank");
            public static bool CanDamage(bool active, bool player, bool member, bool block, bool tankSource, bool authorizedTC)
                => active && (player ? member : block && tankSource && authorizedTC);
            public static bool CooldownActive(double until, double now) => until > now;
            public static bool CanStart(bool activeOwner, int count, int max, double until, double now) => !activeOwner && count < max && !CooldownActive(until,now);
        }
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try { settings = Config.ReadObject<Settings>() ?? new Settings(); }
            catch { settings = new Settings(); PrintError("Invalid configuration; player signals closed."); }
            settings.MaxActive = Mathf.Clamp(settings.MaxActive, 1, 16);
            settings.Cooldown = Math.Max(1, settings.Cooldown); settings.Lifetime = Math.Max(60, settings.Lifetime); settings.Absence = Math.Max(30, settings.Absence);
            var defaultCrates=new Settings().CrateCounts;
            if(settings.CrateCounts==null)settings.CrateCounts=new Dictionary<string,int>();
            foreach(var pair in defaultCrates)
            {
                if(!settings.CrateCounts.TryGetValue(pair.Key,out int count)||count<1||count>64)
                    settings.CrateCounts[pair.Key]=count=pair.Value;
                Tiers[pair.Key].Crates=count;
            }
            SaveConfig();
        }
        protected override void SaveConfig() => Config.WriteObject(settings,true);
        private void Init() { instance = this; BindRuntime(); }
        private bool Ready() => !stopping && RuntimeGenerationCurrent() && healthy && patched && initialized && TankWorldCurrent() && TruePVE != null && TruePVE.IsLoaded &&
            PreventLooting != null && PreventLooting.IsLoaded && BetterLoot != null && BetterLoot.IsLoaded && TankChallengeLoot?.Call("IsReady") is bool ok && ok && RewardBatchProtocolReady();
        private bool RewardBatchProtocolReady()
        {
            if (!ReferenceEquals(verifiedLootPlugin, TankChallengeLoot))
            {
                verifiedLootPlugin = TankChallengeLoot;
                lootBatchProtocol = TankChallengeLoot != null && TankChallengeLoot.Call("RewardBatchProtocol") is int protocol && protocol == 1;
            }
            return lootBatchProtocol;
        }
        private void WriteLedgerSnapshot(long sequence)
        {
            data.Sequence=sequence;
            string temp=DataPath+".new";
            Directory.CreateDirectory(Path.GetDirectoryName(DataPath));
            using(var file=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(file)) {writer.Write(JsonConvert.SerializeObject(data));writer.Flush();file.Flush(true);}
            if(File.Exists(DataPath))File.Replace(temp,DataPath,null);else File.Move(temp,DataPath);
        }
        private void OpenLedgerJournal()
        {
            string path=Path.Combine(Interface.Oxide.DataDirectory,Name+".journal");
            if(string.IsNullOrEmpty(data.Epoch))
            {
                if(data.Sequence!=0||File.Exists(path)&&new FileInfo(path).Length!=0)throw new Exception("Tank journal identity snapshot missing");
                data.Epoch=Guid.NewGuid().ToString("N");WriteLedgerSnapshot(0);
            }
            if(!Guid.TryParseExact(data.Epoch,"N",out _))throw new Exception("Invalid tank journal identity");
            ledgerJournal=new RecordJournal(path,data.Epoch,data.Sequence,ApplyLedgerRecord);
            ledgerJournal.Checkpoint(WriteLedgerSnapshot);
            RebuildLedgerIndexes();
        }
        private void ApplyLedgerRecord(string key,JToken value)
        {
            if(key=="battles")
            {var battles=value.ToObject<List<Battle>>();if(battles==null||battles.Any(b=>b==null||string.IsNullOrEmpty(b.Id)))throw new Exception("Invalid battle delta");data.Battles=battles;return;}
            int split=key.IndexOf(':');if(split<=0)throw new Exception("Invalid tank delta key");
            string kind=key.Substring(0,split),id=key.Substring(split+1);bool removed=value.Type==JTokenType.Null;
            if(kind=="refund")
            {if(id.Length==0)throw new Exception("Invalid refund identity");if(removed)data.Refunds.Remove(id);else{var refund=value.ToObject<Refund>();if(refund==null||refund.Owner==0||!Tiers.ContainsKey(refund.Tier))throw new Exception("Invalid refund delta");data.Refunds[id]=refund;}return;}
            if(!ulong.TryParse(id,out var owner)||owner==0)throw new Exception("Invalid tank actor identity");
            if(kind=="cooldown") {if(removed)data.Cooldowns.Remove(owner);else data.Cooldowns[owner]=value.ToObject<Dictionary<string,double>>()??throw new Exception("Invalid cooldown delta");}
            else if(kind=="prepare") {if(removed)data.Preparations.Remove(owner);else{var ticket=value.ToObject<Preparation>();if(ticket==null||ticket.Owner!=owner||ticket.ItemUid==0||ticket.Amount<1||!Tiers.ContainsKey(ticket.Tier))throw new Exception("Invalid preparation delta");data.Preparations[owner]=ticket;}}
            else if(kind=="signal") {if(removed)data.Signals.Remove(owner);else data.Signals[owner]=value.ToObject<double>();}
            else throw new Exception("Unknown tank delta");
        }
        private void IndexRefund(string key)
        {
            if(refundOwners.TryGetValue(key,out var owner)&&pendingRefundsByOwner.TryGetValue(owner,out var old))
            {old.Remove(key);if(old.Count==0)pendingRefundsByOwner.Remove(owner);refundOwners.Remove(key);}
            if(reviewRefundOwners.TryGetValue(key,out var previous))
            {reviewRefundOwners.Remove(key);int count=reviewRefundCounts[previous]-1;if(count==0)reviewRefundCounts.Remove(previous);else reviewRefundCounts[previous]=count;}
            if(!data.Refunds.TryGetValue(key,out var refund)||refund.Delivered)return;
            if(refund.Review||refund.Materializing&&refund.ItemUid==0)
            {reviewRefundOwners[key]=refund.Owner;reviewRefundCounts[refund.Owner]=reviewRefundCounts.TryGetValue(refund.Owner,out var count)?count+1:1;return;}
            if(!pendingRefundsByOwner.TryGetValue(refund.Owner,out var keys))pendingRefundsByOwner[refund.Owner]=keys=new HashSet<string>();
            keys.Add(key);refundOwners[key]=refund.Owner;
        }
        private void IndexPreparation(ulong owner)
        {
            if(reservationOwners.TryGetValue(owner,out var old)){reservedItems.Remove(old);reservationOwners.Remove(owner);}
            if(data.Preparations.TryGetValue(owner,out var ticket)){reservedItems.Add(ticket.ItemUid);reservationOwners[owner]=ticket.ItemUid;}
        }
        private void RebuildLedgerIndexes()
        {
            pendingRefundsByOwner.Clear();refundOwners.Clear();reviewRefundOwners.Clear();reviewRefundCounts.Clear();reservedItems.Clear();reservationOwners.Clear();
            foreach(string key in data.Refunds.Keys)IndexRefund(key);
            foreach(ulong owner in data.Preparations.Keys)IndexPreparation(owner);
        }
        private bool Save(string refund=null,ulong owner=0,ulong signal=0,ulong preparation=0,bool force=false)
        {
            if(!healthy||unloading||!RuntimeGenerationCurrent()||!ReferenceEquals(instance,this)||initialized&&!TankWorldCurrent())return false;
            try
            {
                if(ledgerJournal==null)OpenLedgerJournal();
                if(force){ledgerJournal.Checkpoint(WriteLedgerSnapshot,true);RebuildLedgerIndexes();return true;}
                var values=new Dictionary<string,object>{{"battles",data.Battles}};
                if(refund!=null){IndexRefund(refund);data.Refunds.TryGetValue(refund,out var value);values["refund:"+refund]=value;}
                if(owner!=0){data.Cooldowns.TryGetValue(owner,out var value);values["cooldown:"+owner]=value;}
                if(preparation!=0){IndexPreparation(preparation);data.Preparations.TryGetValue(preparation,out var value);values["prepare:"+preparation]=value;}
                if(signal!=0)values["signal:"+signal]=data.Signals.TryGetValue(signal,out var value)?(object)value:null;
                ledgerJournal.Append(values);return true;
            }
            catch(Exception ex) {healthy=false;PrintError("Ledger write failed; new activity closed: "+ex.Message);return false;}
        }
        private void OnServerSave()
        {if(healthy&&ledgerJournal!=null&&ledgerJournal.Bytes>=4L*1024*1024)Save(force:true);}
        private void OnServerInitialized()
        {
            if(!RuntimeGenerationCurrent())return;
            groundMask=LayerMask.GetMask("Terrain","World","Construction");
            obstacleMask=LayerMask.GetMask("World","Construction","Deployed","Vehicle World","Player (Server)","AI","Tree");
            // Moving actors are not permanent terrain. Keep native collisions and
            // scoped damage protection; NPC placement still uses the full mask.
            navigationObstacleMask=obstacleMask & ~LayerMask.GetMask("Player (Server)","AI");
            try
            {
                data=File.Exists(DataPath)?JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(DataPath)):new Ledger();
                if(data==null||data.Battles==null||data.Refunds==null||data.Cooldowns==null||data.Signals==null||data.Preparations==null)throw new Exception("Invalid ledger");
                OpenLedgerJournal();
                string wipe=SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("O");
                bool headerChanged=data.Wipe!=wipe;
                if(data.Wipe!=null&&data.Wipe!=wipe) data=new Ledger{Epoch=data.Epoch,Sequence=ledgerJournal.Sequence};
                data.Wipe=wipe;healthy=true;initialized=true;
                cleanupBirth=SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks;cleanupSeed=World.Seed;cleanupSize=World.Size;cleanupWipe=SaveRestore.WipeId;
                if(!data.CooldownReduced20260929 && settings.Cooldown==900)
                {
                    foreach(var tiers in data.Cooldowns.Values)
                        foreach(var key in tiers.Keys.ToArray()) tiers[key]-=2700;
                    foreach(var battle in data.Battles) battle.CooldownUntil-=2700;
                    data.CooldownReduced20260929=true;
                    if(!Save(force:true))return;headerChanged=false;
                }
                if(headerChanged&&!Save(force:true))return;
                RestorePatches();
                bool recoveryChanged=data.Preparations.Count>0;
                foreach(var ticket in data.Preparations.Values.ToArray())
                    if(!OriginalRestored(ticket.Owner,ticket.ItemUid,ticket.Amount))data.Refunds["prepare-"+ticket.Owner+"-"+ticket.ItemUid]=new Refund{Owner=ticket.Owner,Tier=ticket.Tier,OriginalItem=ticket.ItemUid,OriginalAmount=ticket.Amount};
                data.Preparations.Clear();
                foreach(var refund in data.Refunds.Values.Where(r=>!r.Delivered&&!r.ConsumptionCommitted))
                    if(OriginalRestored(refund.Owner,refund.OriginalItem,refund.OriginalAmount)){refund.Delivered=true;recoveryChanged=true;}
                if(recoveryChanged&&!Save(force:true))return;
                var recovered=new Dictionary<ulong,List<BaseEntity>>();
                var oldEnemies=new List<BaseEntity>();
                // One native cold scan for all battles and orphan cleanup, never one world pass per battle.
                foreach(BaseNetworkable candidate in BaseNetworkable.serverEntities)
                {
                    var entity=candidate as BaseEntity;
                    if(entity==null||(entity.OwnerID>>48)!=0x7A12)continue;
                    oldEnemies.Add(entity);
                    if(!recovered.TryGetValue(entity.OwnerID,out var list))recovered[entity.OwnerID]=list=new List<BaseEntity>();
                    list.Add(entity);
                }
                foreach(var b in data.Battles.ToArray())
                {
                    // Recover identities before cleanup; never replay deaths or scientist waves.
                    if(recovered.TryGetValue(b.Token,out var restored))foreach(var e in restored)
                        TrackEntity(e,new Record{Battle=b,Kind=e is BradleyAPC?"tank":"npc",Id=e.net.ID.Value});
                    if(Rules.Refundable(b.Phase,true,false))
                        if(!b.ConsumptionCommitted&&OriginalRestored(b.Owner,b.OriginalItem,b.OriginalAmount))
                        {if(data.Cooldowns.TryGetValue(b.Owner,out var cd)&&cd.TryGetValue(b.Tier,out var until)&&until==b.CooldownUntil)cd.Remove(b.Tier);b.Phase="rolledback";}
                    End(b,true,"服务器/插件重载");
                }
                // A previous server snapshot can still contain an enemy already retired in the plugin ledger.
                var orphans=new Battle{Id="cold-orphans",Phase="closed",CleanupPending=true};
                foreach(var orphan in oldEnemies)if(orphan!=null&&!orphan.IsDestroyed&&!entities.ContainsKey(orphan))TrackEntity(orphan,new Record{Battle=orphans,Kind="orphan"});
                if(orphans.EntityOrder.Count>0)QueueBattleCleanup(orphans,false);
                Save(force:true); timer.Every(1f,Tick);
            }
            catch(Exception ex){healthy=false;PrintError("Initialization closed: "+ex);}
        }
        private static IEnumerable<ulong> Team(ulong owner)
        {
            yield return owner;
            var team=RelationshipManager.ServerInstance.FindPlayersTeam(owner);
            if(team!=null)foreach(var id in team.members)if(id!=owner)yield return id;
        }
        private static bool Member(Battle b,ulong id)=>b!=null&&Team(b.Owner).Contains(id);
        private static bool Real(BasePlayer p)=>p!=null&&!p.IsNpc&&p.IsConnected&&!p.IsDead()&&!p.IsSleeping();
        private bool Fighter(Battle b,BasePlayer p)=>Ready()&&b!=null&&!b.CleanupPending&&data.Battles.Contains(b)&&Real(p)&&Member(b,p.userID)&&FlatDistance(p.transform.position,b.Center)<=Radius;
        private Record Find(BaseEntity e) => !ReferenceEquals(e,null)&&entities.TryGetValue(e,out var r)&&ReferenceEquals(r.Node?.Value,e)?r:null;
        private Record Source(BaseEntity e)
        {
            for(int i=0;!ReferenceEquals(e,null)&&i<8;i++)
            {var r=Find(e);if(r!=null)return r;if(e==null||ReferenceEquals(e,e.creatorEntity))break;e=e.creatorEntity;}
            return null;
        }
        private bool OwnsEntity(BaseEntity e)=>Find(e)!=null||TankChallengeLoot?.Call("OwnsEntity",e) is bool ok&&ok;
        private bool OwnsDamage(HitInfo hit)=>Source(hit?.Initiator)!=null||emission!=null;
        private bool IsSpawningRewards()=>deathScope!=null;
        private double Until(ulong id,string tier)=>data.Cooldowns.TryGetValue(id,out var d)&&d.TryGetValue(tier,out var v)?v:0;
        private void SetCooldown(Battle b)
        {if(!data.Cooldowns.TryGetValue(b.Owner,out var d))data.Cooldowns[b.Owner]=d=new Dictionary<string,double>();d[b.Tier]=b.CooldownUntil;}
        private Item CreateSignal(string tier)
        {
            if(!Tiers.TryGetValue(tier,out var t))return null;
            var item=ItemManager.CreateByName("supply.signal",1,t.Skin);if(item!=null)item.name="坦克烟 - "+t.Name;return item;
        }
        private static bool OriginalRestored(ulong owner,ulong uid,int amount)
        {
            if(uid==0||amount<=0)return false;
            var p=BasePlayer.FindByID(owner)??BasePlayer.FindSleeping(owner);
            return p!=null&&p.inventory.containerMain.itemList.Concat(p.inventory.containerBelt.itemList).Any(item=>item.uid.Value==uid&&item.amount>=amount);
        }
        private object ReserveSignal(BasePlayer player,Item item)
        {
            if(player==null||player.IsNpc||player.userID==0||item==null||item.uid.Value==0||item.amount<1||!Ready()||!settings.Enabled||data.Preparations.ContainsKey(player.userID)||pendingLocations.ContainsKey(player.userID)||SaveRestore.IsSaving)return false;
            string tier=Tiers.FirstOrDefault(x=>x.Value.Skin==item.skin).Key;if(tier==null)return false;
            string reason=Reject(player,tier);if(reason!=null)return "暂不能召唤："+reason+"。";
            if(data.Battles.Count+pendingLocations.Count+data.Preparations.Count>=settings.MaxActive)return "正在准备的挑战已满，请稍后再试。";
            var ticket=new Preparation{Owner=player.userID,ItemUid=item.uid.Value,Amount=item.amount,Tier=tier};
            data.Preparations[player.userID]=ticket;
            if(!Save(preparation:player.userID))return false;
            NextTick(()=>{if(data.Preparations.TryGetValue(player.userID,out var current)&&ReferenceEquals(current,ticket)&&ticket.SignalId==0){data.Preparations.Remove(player.userID);Save(preparation:player.userID);}});
            return true;
        }
        private bool IsReservedItem(Item item)=>item!=null&&data!=null&&reservedItems.Contains(item.uid.Value);
        private bool IsRewardReady()=>Ready()&&settings.Enabled;
        private void OnExplosiveThrown(BasePlayer p,BaseEntity e)=>HandleSignal(p,e);
        private void OnExplosiveDropped(BasePlayer p,BaseEntity e)=>HandleSignal(p,e);
        private void HandleSignal(BasePlayer player,BaseEntity entity)
        {
            var signal=entity as SupplySignal;
            if(signal==null||signal.IsDestroyed||signal.net==null||player==null||!Tiers.Values.Any(t=>t.Skin==signal.skinID))return;
            signal.CancelInvoke();
            if(data?.Preparations.TryGetValue(player.userID,out var ticket)==true){ticket.SignalId=signal.net.ID.Value;Save(preparation:player.userID);}
            if(!queuedSignals.Add(signal.net.ID.Value))return;
            ulong id=signal.net.ID.Value;
            // Rust consumes the held signal AFTER OnExplosiveThrown returns.
            // Defer the economic checkpoint until that native consumption has completed.
            NextTick(()=>{queuedSignals.Remove(id);if(signal!=null&&!signal.IsDestroyed)ProcessSignal(player,signal);});
        }
        private void ProcessSignal(BasePlayer player,BaseEntity entity)
        {
            if(!(entity is SupplySignal signal)||player==null)return;
            string key=Tiers.FirstOrDefault(x=>x.Value.Skin==signal.skinID).Key;if(key==null)return;
            signal.CancelInvoke();
            if(data==null){signal.Kill();PrintError("Recognized tank signal while ledger unavailable; administrator review required.");return;}
            var ledger=data;var journal=ledgerJournal;
            if(!RuntimeContext(ledger,journal))return;
            ulong sid=signal.net.ID.Value;if(data.Signals.ContainsKey(sid)){if(!signal.IsDestroyed)signal.Kill();return;}
            data.Signals[sid]=Now;
            string refund="signal-"+sid;
            data.Preparations.TryGetValue(player.userID,out var preparation);
            var credit=new Refund{Owner=player.userID,Tier=key,OriginalItem=preparation?.ItemUid??0,OriginalAmount=preparation?.Amount??0};
            data.Refunds[refund]=credit;data.Preparations.Remove(player.userID);
            if(!Save(refund:refund,signal:sid,preparation:player.userID)){signal.Kill();player.ChatMessage("召唤未能完成，请联系管理员核对退烟，勿重复投烟。");return;}
            signal.Kill();if(!RuntimeContext(ledger,journal))return;
            string reason=Reject(player,key);
            if(reason!=null){CheckpointRefund(refund);Deliver(refund);player.ChatMessage("召唤失败："+reason+"。坦克烟已退还或保存在 /tank refund 待领取。");return;}
            Vector3 center=player.transform.position;ulong owner=credit.Owner;pendingLocations[owner]=sid;
            // The transport is non-saving. Seal the already completed native debit before the first geometry yield.
            CheckpointRefund(refund);
            if(!RefundContext(ledger,journal,refund,credit))
            {if(RuntimeContext(ledger,journal)&&pendingLocations.TryGetValue(owner,out var pending)&&pending==sid)pendingLocations.Remove(owner);return;}
            if(!healthy||!credit.ConsumptionCommitted||credit.Delivered||credit.Materializing||credit.Review)
            {
                pendingLocations.Remove(owner);if(healthy&&!credit.Review&&!credit.Materializing&&!credit.Delivered)Deliver(refund);
                player.ChatMessage(credit.Review||credit.Materializing?"召唤未能完成，退烟需管理员核对。":"召唤未能完成，退烟可用 /tank refund 领取。");return;
            }
            bool accepted=QueueTankLocation(sid,center,(found,start,route)=>
            {
                if(!RuntimeContext(ledger,journal))return;
                if(pendingLocations.TryGetValue(owner,out var current)&&current==sid)pendingLocations.Remove(owner);
                CompleteSignalLocation(player,key,refund,credit,center,sid,ledger,journal,found,start,route);
            });
            if(!accepted)
            {
                if(pendingLocations.TryGetValue(owner,out var current)&&current==sid)pendingLocations.Remove(owner);
                CheckpointRefund(refund);Deliver(refund);player.ChatMessage("当前召唤较多，请稍后再试；退烟可用 /tank refund 领取。");
            }
        }
        private void CompleteSignalLocation(BasePlayer player,string key,string refund,Refund credit,Vector3 center,ulong sid,Ledger ledger,RecordJournal journal,bool found,Vector3 start,List<Vector3> route)
        {
            if(!RuntimeContext(ledger,journal)||!healthy||player==null||player.userID!=credit.Owner||!data.Refunds.TryGetValue(refund,out var current)||!ReferenceEquals(current,credit)||credit.Delivered||credit.Materializing||credit.Review)return;
            string reason=Reject(player,key);
            if(reason==null&&FlatDistance(player.transform.position,center)>Radius)reason="你已离开召唤区域";
            if(reason==null&&data.Battles.Any(b=>FlatDistance(b.Center,center)<200f))reason="距其他挑战中心不足 200 米";
            if(!RuntimeContext(ledger,journal))return;
            if(reason!=null||!found||route==null||route.Count<2)
            {CheckpointRefund(refund);Deliver(refund);player.ChatMessage(reason==null?"附近没有合适的坦克通行路线，已退烟；满包可用 /tank refund 领取。":"召唤失败："+reason+"。退烟可用 /tank refund 领取。");return;}
            var b=new Battle{Id=Guid.NewGuid().ToString("N"),Tier=key,Owner=player.userID,SignalId=sid,OriginalItem=credit.OriginalItem,OriginalAmount=credit.OriginalAmount,Center=center,
                Looters=Team(player.userID).Distinct().ToList(),Started=Now,CooldownUntil=Now+settings.Cooldown,
                Token=0x7A12000000000000UL|(BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(),0)&0x0000FFFFFFFFFFFFUL),ConsumptionCommitted=credit.ConsumptionCommitted};
            data.Battles.Add(b);
            // Transfer the preexisting refund entitlement to the preparing battle atomically.
            data.Refunds.Remove(refund);
            if(!Save(refund:refund)){End(b,true,"保存开场失败");return;}
            try
            {
                StartDelivery(b,start,route);
                if(!RuntimeContext(ledger,journal)||b.CleanupPending||!data.Battles.Contains(b))return;
                SetCooldown(b);
                if(!Save(owner:b.Owner))throw new Exception("Cannot persist transport and cooldown after sealed consumption");
                if(!RuntimeContext(ledger,journal)||b.CleanupPending||!data.Battles.Contains(b))return;
                player.ChatMessage($"{Tiers[key].Name}坦克运输机已出发，约 20 秒后投放；坦克落地后开战：{Tiers[key].Health:F0} 血，{Tiers[key].Crates} 箱；击毁后出现 {Tiers[key].Normal+Tiers[key].Heavy} 名科学家。");
            }
            catch(Exception ex){PrintError(ex.ToString());End(b,true,"坦克生成故障");}
        }
        private string Reject(BasePlayer p,string tier)
        {
            if(!Ready()||!settings.Enabled)return "活动暂不可用";
            if(!Real(p)||p.InSafeZone())return "当前玩家状态或安全区不允许召唤";
            if(pendingLocations.ContainsKey(p.userID))return "上一场挑战仍在准备";
            if(data.Battles.Any(b=>b.Owner==p.userID))return "你还有一场挑战未结束（包括科学家阶段）";
            if(data.Battles.Count>=settings.MaxActive)return "全服挑战已满";
            if(Until(p.userID,tier)>Now)return $"本难度还需冷却 {Math.Ceiling((Until(p.userID,tier)-Now)/60)} 分钟";
            if(data.Battles.Any(b=>FlatDistance(b.Center,p.transform.position)<200f))return "距其他挑战中心不足 200 米";
            return null;
        }
        private bool TryLocation(Vector3 center,out Vector3 start,out List<Vector3> path,bool slopeTest=false)
        { geometryBudget=6000;var result=new GeometryResult();foreach(int step in LocationWork(center,result,slopeTest)){}start=result.Point;path=result.Path;return result.Ok; }
        private bool PatrolClear(List<Vector3> path,Vector3 center)
        {var result=new GeometryResult();foreach(int step in PatrolClearWork(path,center,result)){}return result.Ok;}
        private List<Vector3> ResumePatrol(Battle battle)
        {var result=new GeometryResult();foreach(int step in ResumePatrolWork(battle,result)){}return result.Ok?result.Path:null;}
        private bool SpawnClear(Vector3 start,Vector3 center)
        {var result=new GeometryResult();foreach(int step in SpawnClearWork(start,center,result)){}return result.Ok;}
        // BEGIN TANK GEOMETRY ALGORITHMS
        // Each yielded heavy unit is one bounded footprint (five rays/one overlap,
        // each capped at 64 hits), or one recovery overlap/ClosestPoint query.
        private sealed class GeometryResult
        { public bool Ok, Recovery, Reverse; public Vector3 Point; public List<Vector3> Path; public int TrailIndex; public HashSet<Collider> Leaving; public List<RecoveryPose> Poses; }
        private sealed class ColliderReferenceComparer : IEqualityComparer<Collider>
        {
            public static readonly ColliderReferenceComparer Instance=new ColliderReferenceComparer();
            public bool Equals(Collider left,Collider right)=>ReferenceEquals(left,right);
            public int GetHashCode(Collider value)=>System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
        }
        private sealed class RecoveryPose { public Collider Collider; public Vector3 Position; public Quaternion Rotation; }
        private bool RecoveryPosesCurrent(List<RecoveryPose> poses)
        {
            if(poses==null)return true;
            foreach(var pose in poses) if(pose.Collider==null||Vector3.Distance(pose.Collider.transform.position,pose.Position)>.01f||Quaternion.Angle(pose.Collider.transform.rotation,pose.Rotation)>.1f) return false;
            return true;
        }
        private sealed class PlanSearch
        {
            public Vector3 Center; public BradleyAPC Tank; public int Probes;
            public readonly Dictionary<int, Vector3> Positions = new Dictionary<int, Vector3>();
            public readonly HashSet<int> Invalid = new HashSet<int>();
            public readonly Dictionary<long, bool> Edges = new Dictionary<long, bool>();
        }
        private IEnumerable<int> SegmentWork(Vector3 from, Vector3 to, Vector3 center, BradleyAPC ignore, GeometryResult result, bool departure = false)
        {
            result.Ok = false; int samples = Math.Max(1, Mathf.CeilToInt(FlatDistance(from, to) / 2f)); var previous = from;
            for (int i = 0; i <= samples; i++)
            {
                var requested = Vector3.Lerp(from, to, (float)i / samples);
                bool valid = Ground(requested, center, ignore, out var ground, departure && FlatDistance(from, requested) < 6f); yield return 1;
                if (!valid || (i == 0 ? Mathf.Abs(ground.y-from.y)>1.2f : Mathf.Abs(ground.y-previous.y)>FlatDistance(ground,previous)*.55f+.25f)) yield break;
                previous = ground;
            }
            result.Ok = true;
        }
        private IEnumerable<int> SpawnClearWork(Vector3 start, Vector3 center, GeometryResult result)
        {
            result.Ok = false;
            for (int i = 0; i < 8; i++)
            {
                float angle = i * Mathf.PI / 4;
                bool valid = Ground(start + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * 2f, center, null, out var ground); yield return 1;
                if (!valid) yield break;
            }
            result.Ok = true;
        }
        private IEnumerable<int> PatrolClearWork(List<Vector3> path, Vector3 center, GeometryResult result)
        {
            result.Ok = false; if (path == null || path.Count < 2 || path.Count > 512) yield break;
            var check = new GeometryResult();
            foreach (var node in path) { foreach (int step in SpawnClearWork(node, center, check)) yield return step; if (!check.Ok) yield break; }
            for (int edge = 1; edge < path.Count; edge++)
            {
                var from = path[edge-1]; var to = path[edge]; var direction = (to-from).normalized;
                var side = new Vector3(-direction.z, 0, direction.x) * 1.5f;
                for (int lane = 0; lane < 3; lane++)
                {
                    var shift = lane == 0 ? default(Vector3) : lane == 1 ? side : -side;
                    foreach (int step in SegmentWork(from+shift, to+shift, center, null, check)) yield return step;
                    if (!check.Ok) yield break;
                }
            }
            result.Ok = true;
        }
        private IEnumerable<int> OpenPlanNode(PlanSearch search, int index, GeometryResult result)
        {
            result.Ok = false;
            if (search.Positions.ContainsKey(index)) { result.Ok = true; yield break; }
            if (search.Invalid.Contains(index) || ++search.Probes > 240) yield break;
            var requested = search.Center + new Vector3(index % Width - Width/2, 0, index/Width - Width/2) * Step;
            bool valid = Ground(requested, search.Center, search.Tank, out var point); yield return 1;
            if (!valid) { search.Invalid.Add(index); yield break; }
            search.Positions[index] = point; result.Ok = true;
        }
        private IEnumerable<int> PlanWork(Vector3 center, Vector3 start, BradleyAPC ignore, GeometryResult result, Vector3 preferred = default(Vector3))
        {
            result.Ok = false; result.Path = null; var check = new GeometryResult();
            Vector3 heading = preferred.sqrMagnitude > .01f ? preferred : ignore != null ? ignore.transform.forward : (center-start).normalized;
            heading.y = 0; if (heading.sqrMagnitude < .01f) heading = Vector3.forward;
            foreach (float offset in new[] {0f,30f,-30f,60f,-60f,90f,-90f,120f,-120f,150f,-150f,180f})
            {
                var direction = Quaternion.AngleAxis(offset, Vector3.up) * heading.normalized;
                foreach (float length in new[] {20f,12f})
                {
                    bool valid = Ground(start+direction*length, center, ignore, out var goalPoint); yield return 1;
                    if (valid)
                    {
                        foreach (int step in SegmentWork(start, goalPoint, center, ignore, check, true)) yield return step;
                        if (check.Ok) { result.Path = new List<Vector3> {start,goalPoint}; result.Ok = true; yield break; }
                    }
                    if (geometryBudget < 120) break;
                }
                if (geometryBudget < 120) break;
            }
            var search = new PlanSearch {Center=center,Tank=ignore};
            int sx = Mathf.Clamp(Mathf.RoundToInt((start.x-center.x)/Step)+Width/2,0,Width-1);
            int sz = Mathf.Clamp(Mathf.RoundToInt((start.z-center.z)/Step)+Width/2,0,Width-1), first = sz*Width+sx;
            foreach (int step in OpenPlanNode(search, first, check)) yield return step; if (!check.Ok) yield break;
            foreach (int step in SegmentWork(start, search.Positions[first], center, ignore, check, true)) yield return step; if (!check.Ok) yield break;
            for (int attempt = 0; attempt < 8 && search.Probes <= 240; attempt++)
            {
                int length = UnityEngine.Random.Range(2,4), direction = UnityEngine.Random.Range(0,4);
                if (attempt == 0 && ignore != null) { var forward = ignore.transform.forward; direction = Mathf.Abs(forward.x)>Mathf.Abs(forward.z) ? forward.x>0?0:1 : forward.z>0?2:3; }
                int gx = sx+(direction==0?length:direction==1?-length:0), gz = sz+(direction==2?length:direction==3?-length:0);
                if (gx<0 || gz<0 || gx>=Width || gz>=Width) { yield return 0; continue; }
                int goal = gz*Width+gx;
                foreach (int step in OpenPlanNode(search, goal, check)) yield return step;
                if (!check.Ok || FlatDistance(start,search.Positions[goal])<16f) continue;
                var parent = new int[Width*Width]; for (int i=0;i<parent.Length;i++) { parent[i]=-1; yield return 0; }
                var queue = new Queue<int>(); parent[first]=first; queue.Enqueue(first); List<int> found = null;
                while (queue.Count>0)
                {
                    int current = queue.Dequeue();
                    if (current==goal) { found = new List<int>(); for(int n=goal;;n=parent[n]) { found.Add(n); if(n==first)break; } found.Reverse(); break; }
                    int x=current%Width,z=current/Width;
                    for (int side=0;side<4;side++)
                    {
                        if (side==0&&x==0 || side==1&&x+1==Width || side==2&&z==0 || side==3&&z+1==Width) continue;
                        int next=current+(side==0?-1:side==1?1:side==2?-Width:Width); if(parent[next]!=-1)continue;
                        foreach(int step in OpenPlanNode(search,next,check))yield return step; if(!check.Ok)continue;
                        long key=(long)Math.Min(current,next)*Width*Width+Math.Max(current,next);
                        if (!search.Edges.TryGetValue(key,out var clear))
                        { foreach(int step in SegmentWork(search.Positions[current],search.Positions[next],center,ignore,check))yield return step; clear=check.Ok;search.Edges[key]=clear; }
                        if(clear){parent[next]=current;queue.Enqueue(next);} yield return 0;
                    }
                }
                if(found==null)continue;
                var path=new List<Vector3>{start}; foreach(int index in found){path.Add(search.Positions[index]);yield return 0;}
                while(path.Count>2&&FlatDistance(start,path[1])<6f)
                { foreach(int step in SegmentWork(start,path[2],center,ignore,check,true))yield return step; if(!check.Ok)break;path.RemoveAt(1); }
                result.Path=path;result.Ok=true;yield break;
            }
        }
        private IEnumerable<int> LocationWork(Vector3 center, GeometryResult result, bool slopeTest)
        {
            result.Ok=false; var check=new GeometryResult();var planned=new GeometryResult();
            for(int i=0;i<32&&geometryBudget>0;i++)
            {
                float angle=UnityEngine.Random.Range(0f,Mathf.PI*2);var requested=center+new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*UnityEngine.Random.Range(40f,60f);
                bool valid=Ground(requested,center,null,out var start);yield return 1;
                if(!valid||slopeTest&&Vector3.Angle(TerrainMeta.HeightMap.GetNormal(start),Vector3.up)<8f)continue;
                foreach(int step in SpawnClearWork(start,center,check))yield return step;if(!check.Ok)continue;
                foreach(int step in PlanWork(center,start,null,planned))yield return step;if(!planned.Ok)continue;
                var path=planned.Path;foreach(int step in PatrolClearWork(path,center,check))yield return step;if(!check.Ok)continue;
                var end=path[path.Count-1];var forward=(end-path[path.Count-2]).normalized;bool loop=false;
                foreach(float side in new[]{90f,-90f})
                {
                    valid=Ground(end+Quaternion.AngleAxis(side,Vector3.up)*forward*12f,center,null,out var corner);yield return 1;if(!valid)continue;
                    var candidate=new List<Vector3>(path){corner,start};foreach(int step in PatrolClearWork(candidate,center,check))yield return step;
                    if(!check.Ok)continue;path=candidate;loop=true;break;
                }
                if(!loop)for(int n=path.Count-2;n>=0;n--){path.Add(path[n]);yield return 0;}
                result.Point=start;result.Path=path;result.Ok=true;yield break;
            }
        }
        private IEnumerable<int> ResumePatrolWork(Battle battle, GeometryResult result)
        {
            result.Ok=false;result.Path=null;int count=battle.Patrol.Count-1;if(count<2||count>=512)yield break;
            var patrol=battle.Patrol.ToArray();var start=battle.Tank.transform.position;var preferred=battle.PreferredHeading;
            int nearest=0;float best=float.MaxValue;for(int i=0;i<count;i++){float distance=FlatDistance(start,patrol[i]);if(distance<best){best=distance;nearest=i;}yield return 0;}
            var candidates=Enumerable.Range(1,count).Select(n=>(nearest+n)%count);
            if(preferred.sqrMagnitude>.01f)candidates=candidates.OrderBy(i=>Vector3.Angle(preferred,patrol[i]-start));
            var check=new GeometryResult();
            foreach(int index in candidates)
            {
                if(FlatDistance(start,patrol[index])<4f)continue;
                foreach(int step in SegmentWork(start,patrol[index],battle.Center,battle.Tank,check,true))yield return step;if(!check.Ok)continue;
                var path=new List<Vector3>{start,patrol[index]};for(int n=1;n<=count;n++){path.Add(patrol[(index+n)%count]);yield return 0;}
                result.Path=path;result.Ok=true;yield break;
            }
        }
        private IEnumerable<int> RecoveryClearWork(Battle battle, Vector3 target, GeometryResult result)
        {
            result.Ok=false;result.Leaving=null;result.Poses=null;var tank=battle.Tank;var from=tank.transform.position;float distance=FlatDistance(from,target);
            if(distance>12f||FlatDistance(target,battle.Center)>Radius-Clearance-3f)yield break;
            var leaving=new HashSet<Collider>(ColliderReferenceComparer.Instance);var poses=new List<RecoveryPose>();var probe=from+Vector3.up*2.2f;
            int count=Physics.OverlapBoxNonAlloc(probe,new Vector3(2.2f,1.5f,3.8f),overlaps,Quaternion.Euler(0,tank.transform.eulerAngles.y,0),navigationObstacleMask,QueryTriggerInteraction.Ignore);
            var initial=count>=overlaps.Length?null:new Collider[count];if(initial!=null)Array.Copy(overlaps,initial,count);yield return 1;
            if(initial==null)yield break;
            // The at-most-64 references were frozen before another consumer can own the query buffer.
            var travel=target-from;travel.y=0;
            for(int n=0;n<count;n++)
            {
                var col=initial[n];if(col==null||col.transform.IsChildOf(tank.transform)||col.ToBaseEntity()==tank)continue;
                var away=probe-col.ClosestPoint(probe);away.y=0;var pose=new RecoveryPose{Collider=col,Position=col.transform.position,Rotation=col.transform.rotation};yield return 1;if(Vector3.Dot(travel,away)<=.1f)yield break;leaving.Add(col);poses.Add(pose);
            }
            int samples=Math.Max(1,Mathf.CeilToInt(distance));for(int i=0;i<=samples;i++)
            {
                if(!RecoveryPosesCurrent(poses)){groundFailure="recovery obstacle moved";yield break;}
                var requested=Vector3.Lerp(from,target,(float)i/samples);bool valid=Ground(requested,battle.Center,tank,out var point,true,i<samples?leaving:null);yield return 1;
                if(!valid||Mathf.Abs(point.y-requested.y)>1.2f)yield break;
            }
            result.Leaving=leaving;result.Poses=poses;result.Ok=true;
        }
        // END TANK GEOMETRY ALGORITHMS
        // BEGIN TANK GEOMETRY SCHEDULER
        private sealed class GeometryJob
        {
            public object Ledger, Journal; public Battle Battle; public BradleyAPC Tank; public Record Record;
            public ulong Signal, Id, Token, Owner; public string Prefab, Wipe, Failure, EventId, Tier;
            public long Birth; public uint Seed, Size; public int Budget; public bool Done, Cancelled;
            public float Started; public double Deadline; public Vector3 Origin, Target, Center; public object Path; public int PathIndex;
            public IEnumerator<int> Work; public readonly GeometryResult Result = new GeometryResult(); public Action<GeometryJob> Complete;
        }
        private readonly Queue<GeometryJob> geometryJobs = new Queue<GeometryJob>();
        private readonly Dictionary<ulong, GeometryJob> locationJobs = new Dictionary<ulong, GeometryJob>();
        private readonly Dictionary<Battle, GeometryJob> battleGeometry = new Dictionary<Battle, GeometryJob>();
        private bool geometryScheduled; private int geometryFrame = -1, geometryTicket;
        private GeometryJob CaptureGeometryJob(Battle battle, int budget)
        {
            var job = new GeometryJob {Ledger=data,Journal=ledgerJournal,Battle=battle,Budget=budget,Started=Time.realtimeSinceStartup,
                Deadline=Time.realtimeSinceStartupAsDouble+180,Birth=SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks,Seed=World.Seed,Size=World.Size,Wipe=SaveRestore.WipeId};
            if(battle!=null)
            {
                var tank=battle.Tank;job.EventId=battle.Id;job.Tier=battle.Tier;job.Owner=battle.Owner;job.Center=battle.Center; job.Tank=tank; job.Record=Find(tank); job.Id=tank?.net?.ID.Value??0; job.Token=tank?.OwnerID??0; job.Prefab=tank?.PrefabName;
                job.Origin=tank==null?default(Vector3):tank.transform.position; job.Path=tank?.currentPath; job.PathIndex=tank?.currentPathIndex??0;
            }
            return job;
        }
        private bool GeometryCurrent(GeometryJob job)
        {
            if(job.Cancelled||stopping||unloading||!RuntimeGenerationCurrent()||!ReferenceEquals(instance,this)||!ReferenceEquals(data,job.Ledger)||!ReferenceEquals(ledgerJournal,job.Journal)||!TankWorldCurrent()||
                SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks!=job.Birth||World.Seed!=job.Seed||World.Size!=job.Size||SaveRestore.WipeId!=job.Wipe)return false;
            if(job.Battle==null)return true;
            var battle=job.Battle;var tank=battle.Tank;
            return !battle.CleanupPending&&battle.Phase=="tank"&&battle.Id==job.EventId&&battle.Tier==job.Tier&&battle.Owner==job.Owner&&Vector3.Distance(battle.Center,job.Center)<.001f&&data.Battles.Contains(battle)&&MotionOwned(battle,tank)&&ReferenceEquals(Find(tank),job.Record)&&ReferenceEquals(tank,job.Tank)&&tank!=null&&!tank.IsDestroyed&&
                tank.net!=null&&tank.net.ID.Value==job.Id&&tank.OwnerID==job.Token&&tank.PrefabName==job.Prefab&&ReferenceEquals(tank.currentPath,job.Path)&&tank.currentPathIndex==job.PathIndex;
        }
        private bool MotionOwned(Battle battle,BradleyAPC tank)
        {
            if(battle==null||tank==null||tank.IsDestroyed||tank.net==null||tank.OwnerID!=battle.Token)return false;
            var record=Find(tank);return record!=null&&ReferenceEquals(record.Battle,battle)&&record.Kind=="tank"&&record.Id==tank.net.ID.Value&&record.Owner==battle.Token&&record.Node!=null&&ReferenceEquals(record.Node.Value,tank);
        }
        private bool QueueTankLocation(ulong signalId, Vector3 center, Action<bool,Vector3,List<Vector3>> completed, bool slopeTest=false)
        {
            if(!Ready()||unloading||!TankWorldCurrent()||locationJobs.ContainsKey(signalId)||geometryJobs.Count>=32)return false;
            var job=CaptureGeometryJob(null,6000);job.Signal=signalId;
            job.Work=LocationWork(center,job.Result,slopeTest).GetEnumerator();job.Complete=done=>completed?.Invoke(done.Result.Ok,done.Result.Point,done.Result.Path);
            locationJobs.Add(signalId,job);geometryJobs.Enqueue(job);ScheduleGeometry();return true;
        }
        private void ScheduleGeometry()
        {
            if(geometryScheduled||geometryJobs.Count==0||unloading)return;geometryScheduled=true;int ticket=++geometryTicket;
            timer.Once(.01f,()=>{if(!geometryScheduled||ticket!=geometryTicket)return;geometryScheduled=false;ContinueGeometry();});
        }
        private void RetireGeometry(GeometryJob job)
        {
            job.Work?.Dispose();job.Work=null;
            if(job.Battle==null){if(locationJobs.TryGetValue(job.Signal,out var current)&&ReferenceEquals(current,job))locationJobs.Remove(job.Signal);}
            else if(battleGeometry.TryGetValue(job.Battle,out var current)&&ReferenceEquals(current,job))battleGeometry.Remove(job.Battle);
        }
        private void ContinueGeometry()
        {
            if(stopping||unloading||!RuntimeGenerationCurrent()||!ReferenceEquals(instance,this)||!TankWorldCurrent()){CancelTankGeometry();return;}
            // Retiring at most the 32 bounded stale entries needs no shared native slot.
            // An old wrapper/map must not reserve the next wrapper's work allowance.
            for(int retired=0;retired<32&&geometryJobs.Count>0&&!GeometryCurrent(geometryJobs.Peek());retired++)RetireGeometry(geometryJobs.Dequeue());
            if(geometryJobs.Count==0)return;
            if(geometryFrame==Time.frameCount||SaveRestore.IsSaving||!RewardFrameBudget.TryTake(Time.frameCount)){ScheduleGeometry();return;}
            geometryFrame=Time.frameCount;var job=geometryJobs.Dequeue();
            try
            {
                if(!GeometryCurrent(job)){RetireGeometry(job);return;}
                if(!Ready()||Time.realtimeSinceStartupAsDouble>=job.Deadline){job.Result.Ok=false;job.Done=true;}
                if(job.Done)
                {
                    RetireGeometry(job);
                    if(GeometryCurrent(job))job.Complete?.Invoke(job); // Completion/native delivery owns a separate shared slot.
                    return;
                }
                var watch=System.Diagnostics.Stopwatch.StartNew();int heavy=0;
                for(int steps=0;steps<128;steps++)
                {
                    if(!GeometryCurrent(job)){RetireGeometry(job);return;}
                    geometryBudget=job.Budget;groundFailure=job.Failure;
                    bool more=job.Work.MoveNext();job.Budget=geometryBudget;job.Failure=groundFailure;
                    if(!GeometryCurrent(job)){RetireGeometry(job);return;}
                    if(!more){job.Done=true;break;}
                    if(job.Work.Current!=0)heavy++;
                    if(heavy>=4||watch.Elapsed.TotalMilliseconds>=1)break;
                }
                geometryJobs.Enqueue(job);
            }
            catch(Exception ex)
            {
                PrintError("Tank geometry stopped: "+ex.Message);
                if(GeometryCurrent(job)){job.Work?.Dispose();job.Result.Ok=false;job.Done=true;job.Work=null;geometryJobs.Enqueue(job);}
                else RetireGeometry(job);
            }
            finally{ScheduleGeometry();}
        }
        private void CancelTankGeometry()
        {
            geometryTicket++;geometryScheduled=false;
            foreach(var job in locationJobs.Values)job.Cancelled=true;
            foreach(var job in battleGeometry.Values)job.Cancelled=true;
            while(geometryJobs.Count>0){var job=geometryJobs.Dequeue();job.Cancelled=true;job.Work?.Dispose();job.Work=null;}
            locationJobs.Clear();battleGeometry.Clear();
        }
        private void CancelBattleGeometry(Battle battle)
        {if(battleGeometry.TryGetValue(battle,out var job)){job.Cancelled=true;battleGeometry.Remove(battle);}}
        private bool QueueBattleGeometry(Battle battle, IEnumerable<int> work, GeometryJob job, Action<GeometryJob> completed)
        {
            if(battleGeometry.ContainsKey(battle)||geometryJobs.Count>=32||!GeometryCurrent(job))return false;
            job.Work=work.GetEnumerator();job.Complete=done=>
            {
                if(!GeometryCurrent(done))return;
                float now=Time.realtimeSinceStartup,wait=Math.Max(0,now-done.Started);
                // Shared-budget waiting is not physical stuck time; the existing 45s limit
                // still measures time in which the chassis could actually move.
                if(battle.LastProgress<=done.Started)battle.LastProgress=Math.Min(now,battle.LastProgress+wait);
                if(battle.RecoveryUntil>0)battle.RecoveryUntil+=wait;
                if(FlatDistance(battle.Tank.transform.position,done.Origin)>1.5f){battle.Blocked=true;battle.NextPlan=0;return;}
                if(done.Result.Ok)
                {
                    var target=done.Result.Path!=null&&done.Result.Path.Count>1?done.Result.Path[1]:done.Target;
                    var from=battle.Tank.transform.position;float distance=FlatDistance(from,target);
                    var near=distance>2f?Vector3.Lerp(from,target,2f/distance):target;
                    geometryBudget=12;
                    bool fresh=RecoveryPosesCurrent(done.Result.Poses)&&Ground(from,battle.Center,battle.Tank,out var originGround,true,done.Result.Leaving)&&
                        Mathf.Abs(originGround.y-from.y)<=1.2f&&Ground(near,battle.Center,battle.Tank,out var nearGround,true,distance<=2f?null:done.Result.Leaving)&&Mathf.Abs(nearGround.y-near.y)<=1.2f;
                    if(!GeometryCurrent(done))return;
                    if(!fresh){done.Result.Ok=false;done.Failure="fresh hull: "+groundFailure;}
                }
                completed(done);
            };
            battleGeometry.Add(battle,job);geometryJobs.Enqueue(job);ScheduleGeometry();return true;
        }
        private bool QueueMotionProbe(Battle battle,Vector3 destination,bool recovery)
        {
            var job=CaptureGeometryJob(battle,recovery?600:240);job.Target=destination;
            var work=recovery?RecoveryClearWork(battle,destination,job.Result):SegmentWork(job.Origin,destination,battle.Center,battle.Tank,job.Result,true);
            return QueueBattleGeometry(battle,work,job,done=>
            {
                battle.NextProbe=Time.realtimeSinceStartup+(recovery ? .2f : .25f);battle.Blocked=!done.Result.Ok;
                if(!done.Result.Ok){battle.MotionFailure=(recovery?"recovery: ":"drive: ")+done.Failure;if(recovery){battle.RecoveryUntil=0;battle.NextPlan=0;}}
            });
        }
        private IEnumerable<int> RecoveryPlanWork(Battle battle,GeometryResult result)
        {
            result.Ok=false;result.Recovery=false;if(battle.Trail.Count<2||battle.Trail.Count>40||battle.Recoveries>=3)yield break;
            var trail=battle.Trail.ToArray();var from=battle.Tank.transform.position;var forward=battle.Tank.transform.forward;var check=new GeometryResult();
            for(int i=trail.Length-1;i>=0;i--)
            {
                var target=trail[i];float distance=FlatDistance(from,target);if(distance<4f||distance>10f){yield return 0;continue;}
                var toward=target-from;toward.y=0;bool reverse=Vector3.Angle(forward,toward)>90f;
                if(Vector3.Angle(forward,reverse?-toward:toward)>25f)continue;if(geometryBudget<120)yield break;
                foreach(int step in RecoveryClearWork(battle,target,check))yield return step;if(!check.Ok)continue;
                result.Point=target;result.Path=new List<Vector3>{from,target};result.TrailIndex=i;result.Reverse=reverse;result.Recovery=true;result.Leaving=check.Leaving;result.Poses=check.Poses;result.Ok=true;yield break;
            }
        }
        private IEnumerable<int> MotionPlanWork(Battle battle,GeometryResult result,bool recoverFirst)
        {
            if(recoverFirst){geometryBudget=1200;foreach(int step in RecoveryPlanWork(battle,result))yield return step;if(result.Ok)yield break;}
            geometryBudget=3000;foreach(int step in ResumePatrolWork(battle,result))yield return step;if(result.Ok)yield break;
            geometryBudget=1200;foreach(int step in RecoveryPlanWork(battle,result))yield return step;
        }
        private bool QueueMotionPlan(Battle battle,bool recoverFirst)
        {
            var job=CaptureGeometryJob(battle,3000);
            return QueueBattleGeometry(battle,MotionPlanWork(battle,job.Result,recoverFirst),job,done=>
            {
                var result=done.Result;
                if(!result.Ok){battle.Blocked=true;battle.MotionFailure="plan: "+done.Failure;return;}
                SetPath(battle,result.Path);
                if(!result.Recovery){battle.PreferredHeading=Vector3.zero;battle.NextProbe=Time.realtimeSinceStartup+.25f;return;}
                var toward=result.Point-battle.Tank.transform.position;toward.y=0;
                battle.RecoveryReverse=result.Reverse;battle.PreferredHeading=toward.normalized;battle.RecoveryOrigin=battle.Tank.transform.position;battle.RecoveryTarget=result.Point;
                battle.RecoveryUntil=Time.realtimeSinceStartup+8f;battle.Recoveries++;battle.NextProbe=Time.realtimeSinceStartup+.2f;
                if(result.TrailIndex+1<battle.Trail.Count)battle.Trail.RemoveRange(result.TrailIndex+1,battle.Trail.Count-result.TrailIndex-1);
            });
        }
        // END TANK GEOMETRY SCHEDULER
        private void StartDelivery(Battle b,Vector3 landing,List<Vector3> route)
        {
            b.Landing=landing;b.Patrol=new List<Vector3>(route);b.Phase="delivery";b.AirStarted=Now;
            var heading=(route[1]-route[0]);heading.y=0;heading.Normalize();
            float altitude=landing.y+120f;
            for(int n=-20;n<=20;n++)altitude=Mathf.Max(altitude,TerrainMeta.HeightMap.GetHeight(landing+heading*n*50f)+80f);
            var drop=new Vector3(landing.x,altitude,landing.z);
            var plane=GameManager.server.CreateEntity(PlanePrefab,drop-heading*1000f,Quaternion.LookRotation(heading)) as CargoPlane;
            if(plane==null)throw new Exception("Cargo plane unavailable");
            b.Plane=plane;TrackEntity(plane,new Record{Battle=b,Kind="delivery"},true);plane.OwnerID=b.Token;plane.enableSaving=false;
            plane.InitDropPosition(landing);plane.Spawn();entities[plane].Id=plane.net.ID.Value;
            AccessTools.Field(typeof(CargoPlane),"dropped").SetValue(plane,true); // Never emit a free native supply crate.
            AccessTools.Field(typeof(CargoPlane),"startPos").SetValue(plane,drop-heading*1000f);
            AccessTools.Field(typeof(CargoPlane),"endPos").SetValue(plane,drop+heading*1000f);
            AccessTools.Field(typeof(CargoPlane),"secondsToTake").SetValue(plane,40f);
            AccessTools.Field(typeof(CargoPlane),"secondsTaken").SetValue(plane,0f);
            plane.transform.SetPositionAndRotation(drop-heading*1000f,Quaternion.LookRotation(heading));plane.SendNetworkUpdateImmediate();
        }
        private static bool PlanePrefix(CargoPlane __instance)
        {
            var r=instance?.Find(__instance);if(r==null||r.Battle.Phase!="delivery")return true;
            if((float)AccessTools.Field(typeof(CargoPlane),"secondsTaken").GetValue(__instance)+Time.deltaTime<20f)return true;
            try {instance.ReleaseTank(r.Battle);}
            catch(Exception ex){instance.PrintError("Tank airdrop: "+ex);instance.End(r.Battle,true,"空投异常");return false;}
            return true;
        }
        private void ReleaseTank(Battle b)
        {
            b.Phase="descending";b.AirStarted=Now;
            var aerial=new Vector3(b.Landing.x,b.Plane.transform.position.y-8f,b.Landing.z);
            SpawnTank(b,aerial,b.Patrol);
            var body=b.Tank.myRigidBody;b.GroundConstraints=body.constraints;
            body.constraints=RigidbodyConstraints.FreezePositionX|RigidbodyConstraints.FreezePositionZ|RigidbodyConstraints.FreezeRotation;
            body.linearVelocity=Vector3.down*5f;
            // Four native deployed canopies, visual-only: no mounted player, collision or item payout.
            foreach(float x in new[]{-1.8f,1.8f})foreach(float z in new[]{-2.8f,2.8f})
            {
                var chute=GameManager.server.CreateEntity(ChutePrefab,aerial+Vector3.up*3f) as Parachute;
                if(chute==null)throw new Exception("Parachute unavailable");
                TrackEntity(chute,new Record{Battle=b,Kind="canopy"},true);chute.OwnerID=b.Token;chute.enableSaving=false;
                chute.Spawn();entities[chute].Id=chute.net.ID.Value;
                foreach(var collider in chute.GetComponentsInChildren<Collider>())collider.enabled=false;
                foreach(var rb in chute.GetComponentsInChildren<Rigidbody>()){rb.isKinematic=true;rb.detectCollisions=false;}
                chute.SetParent(b.Tank,false,false);chute.transform.localPosition=new Vector3(x,2.5f,z);chute.transform.localRotation=Quaternion.identity;
                chute.SendNetworkUpdateImmediate();
            }
            Save();
        }
        private void Descend(Battle b)
        {
            var tank=b.Tank;var body=tank.myRigidBody;Brake(tank);tank.SendNetworkUpdate();
            if(Now-b.AirStarted>180){End(b,true,"空投落地超时");return;}
            float height=tank.transform.position.y-b.Landing.y;
            if(height>6f){body.linearVelocity=Vector3.down*5f;return;}
            body.constraints=RigidbodyConstraints.FreezePositionX|RigidbodyConstraints.FreezePositionZ;
            if(body.linearVelocity.y < -2f)body.linearVelocity=new Vector3(0,-2f,0);
            bool stable=b.Wheels.Count(w=>w.isGrounded)>=4&&
                Vector3.Angle(tank.transform.up,Vector3.up)<30f&&Mathf.Abs(body.linearVelocity.y)<0.5f;
            b.LandingStable=stable?b.LandingStable+Time.fixedDeltaTime:0f;
            if(b.LandingStable<0.6f)return;
            foreach(var entity in b.Entities.ToArray())if(Find(entity)?.Kind=="canopy"&&entity!=null&&!entity.IsDestroyed)entity.Kill();
            body.constraints=b.GroundConstraints;
            b.Phase="tank";b.LastProgress=Time.realtimeSinceStartup;b.LastProgressPosition=tank.transform.position;
            b.Trail.Clear();b.Trail.Add(tank.transform.position);b.NextProbe=0;b.NextPlan=0;SetPath(b,b.Patrol);Save();
            BasePlayer.FindByID(b.Owner)?.ChatMessage("坦克已落地，挑战开始！");
            Puts("Airdrop landed: "+b.Id+" slope="+Vector3.Angle(tank.transform.up,Vector3.up).ToString("F1"));
        }
        private static bool CanopyPrefix(Parachute __instance)=>instance?.Find(__instance)?.Kind!="canopy";
        private static bool CanopySamPrefix(Parachute __instance,ref bool __result)
        {if(instance?.Find(__instance)?.Kind!="canopy")return true;__result=false;return false;}
        private object CanMountEntity(BasePlayer player,BaseMountable mount)
        {return Find(mount)?.Kind=="canopy"||Find(mount?.GetParentEntity())?.Kind=="canopy"?(object)false:null;}
        private void SpawnTank(Battle b,Vector3 start,List<Vector3> path)
        {
            var tank=GameManager.server.CreateEntity(Prefab,start+Vector3.up*0.2f,Quaternion.LookRotation((path.First(p=>FlatDistance(p,path[0])>0.5f)-path[0]).normalized)) as BradleyAPC;
            if(tank==null)throw new Exception("Bradley prefab unavailable");
            b.Tank=tank;TrackEntity(tank,new Record{Battle=b,Kind="tank"},true);
            tank.OwnerID=b.Token;tank.enableSaving=true;tank.DoAI=false;
            tank.ScientistSpawnCount=0;tank.ScientistSpawns=new List<BradleyAPC.ScientistSpawnGroup>();tank.maxCratesToSpawn=Tiers[b.Tier].Crates;
            DisableTriggers(tank);tank.Spawn();tank.CancelInvoke(tank.BuildingCheck);tank.CancelInvoke(tank.UpdateTargetList);tank.CancelInvoke(tank.UpdateTargetVisibilities);
            tank.StopAllCoroutines();tank.targetList.Clear();DisableTriggers(tank);
            b.Wheels=tank.GetComponentsInChildren<WheelCollider>();
            b.TankId=tank.net.ID.Value;entities[tank].Id=b.TankId;
            tank.InitializeHealth(Tiers[b.Tier].Health,Tiers[b.Tier].Health);tank.myRigidBody.isKinematic=false;tank.stoppingDist=2f;
            b.LastProgress=Time.realtimeSinceStartup;b.LastProgressPosition=start;b.Trail.Add(start);b.Patrol=new List<Vector3>(path);SetPath(b,path);
        }
        private static string PlayerEndReason(string reason)
        {
            switch (reason)
            {
                case "主动放弃": case "挑战完成": case "挑战超过一小时": case "全队离场超过五分钟":
                case "坦克越界或倾覆": case "坦克持续卡住": return reason;
                case "坦克结算完成，增援无有效落点": return "坦克已击毁，本场没有科学家增援";
                default: return "活动发生故障，请联系管理员核对奖励";
            }
        }
        private sealed class BattleCleanup
        {public Battle Battle;public Ledger Ledger;public RecordJournal Journal;public bool Persisted,Stored;public int Stage,Blocked;}
        private readonly Queue<BattleCleanup> cleanupQueue=new Queue<BattleCleanup>();
        private readonly Dictionary<Battle,BattleCleanup> cleanupPlans=new Dictionary<Battle,BattleCleanup>();
        private bool cleanupScheduled,unloading,cleanupOverflow,stopping;
        private int cleanupFrame=-1,cleanupGeneration;
        private long cleanupBirth;
        private uint cleanupSeed,cleanupSize;
        private string cleanupWipe;
        private bool TankWorldCurrent() => SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks==cleanupBirth&&World.Seed==cleanupSeed&&World.Size==cleanupSize&&SaveRestore.WipeId==cleanupWipe;
        private bool RuntimeContext(Ledger ledger,RecordJournal journal) => !unloading&&RuntimeGenerationCurrent()&&ReferenceEquals(instance,this)&&ReferenceEquals(data,ledger)&&ReferenceEquals(ledgerJournal,journal)&&TankWorldCurrent();
        private bool CleanupContext(BattleCleanup plan)
        {return RuntimeContext(plan.Ledger,plan.Journal);}
        private bool RefundContext(Ledger ledger,RecordJournal journal,string key,Refund refund)
        {return healthy&&RuntimeContext(ledger,journal)&&data.Refunds.TryGetValue(key,out var current)&&ReferenceEquals(current,refund);}
        private void QueueBattleCleanup(Battle battle,bool persisted=true)
        {
            if(cleanupPlans.ContainsKey(battle)||!healthy&&battle.EntityOrder.Count==0)return;
            if(cleanupPlans.Count>=64){if(!cleanupOverflow){cleanupOverflow=true;PrintWarning("Tank cleanup queue full; closed battle retained for retry");}return;}
            cleanupOverflow=false;
            var plan=new BattleCleanup{Battle=battle,Ledger=data,Journal=ledgerJournal,Persisted=persisted};
            cleanupPlans[battle]=plan;cleanupQueue.Enqueue(plan);ScheduleCleanup();
        }
        private void ScheduleCleanup(float delay=0.01f)
        {
            if(cleanupScheduled||unloading)return;cleanupScheduled=true;int generation=cleanupGeneration;
            timer.Once(delay,()=>{if(generation!=cleanupGeneration)return;cleanupScheduled=false;PumpCleanup();});
        }
        private void PumpCleanup()
        {
            if(cleanupQueue.Count==0||unloading)return;
            if(cleanupFrame==Time.frameCount||!RewardFrameBudget.TryTake(Time.frameCount)){ScheduleCleanup();return;}
            cleanupFrame=Time.frameCount;var plan=cleanupQueue.Dequeue();
            if(!CleanupContext(plan)){cleanupPlans.Remove(plan.Battle);if(cleanupQueue.Count>0)ScheduleCleanup();return;}
            var battle=plan.Battle;
            if(plan.Stage==0&&battle.EntityOrder.First!=null)
            {
                var entity=battle.EntityOrder.First.Value;var record=Find(entity);
                if(record==null){battle.EntityOrder.RemoveFirst();battle.Entities.Remove(entity);}
                else if(entity==null||entity.IsDestroyed)ForgetEntity(entity,record);
                else
                {
                    // Native parent destruction can recurse. Only an exact registered leaf is killed in a slot.
                    var seen=new HashSet<BaseEntity>();int inspected=0;bool safe=true;
                    while(entity!=null&&!entity.IsDestroyed)
                    {
                        if(!seen.Add(entity)||++inspected>128||entity is BasePlayer player&&!player.IsNpc||entity is LootableCorpse||entity is DroppedItemContainer||entity is DroppedItem||entity is HelicopterDebris||entity is LootContainer){safe=false;break;}
                        BaseEntity child=null;
                        if(entity.children!=null)foreach(var candidate in entity.children)
                        {
                            if(++inspected>128){safe=false;break;}
                            var owned=Find(candidate);
                            if(candidate==null||owned==null||!ReferenceEquals(owned.Battle,battle)||candidate.OwnerID!=owned.Owner){safe=false;break;}
                            if(child==null)child=candidate;
                        }
                        if(!safe||child==null)break;entity=child;record=Find(entity);
                    }
                    if(safe&&record!=null&&entity!=null&&entity.OwnerID==record.Owner&&(record.Id==0||entity.net!=null&&entity.net.ID.Value==record.Id))
                    {
                        bool was=cleaning;cleaning=true;
                        try{entity.Kill();}finally{cleaning=was;}
                        if(!CleanupContext(plan))return;
                        if(entity==null||entity.IsDestroyed){ForgetEntity(entity,record);plan.Blocked=0;}
                        else plan.Blocked++;
                    }
                    else
                    {
                        plan.Blocked++;
                        if(record?.Node!=null){battle.EntityOrder.Remove(record.Node);battle.EntityOrder.AddLast(record.Node);}
                        if(plan.Blocked==1)PrintWarning("Tank cleanup paused for unknown child or changed entity; original objects retained");
                    }
                }
            }
            else if(plan.Stage==0)
            {
                if(plan.Persisted)
                {
                    if(!healthy){cleanupPlans.Remove(battle);if(cleanupQueue.Count>0)ScheduleCleanup();return;}
                    data.Battles.Remove(battle);
                    if(!Save(refund:"battle-"+battle.Id,owner:battle.Owner)){data.Battles.Add(battle);plan.Stored=true;cleanupPlans.Remove(battle);if(cleanupQueue.Count>0)ScheduleCleanup();return;}
                }
                plan.Stage=1;
            }
            else if(plan.Stage==1)
            {if(plan.Persisted&&!battle.Test&&data.Refunds.ContainsKey("battle-"+battle.Id))CheckpointRefund("battle-"+battle.Id);plan.Stage=2;}
            else
            {
                if(plan.Persisted&&battle.Test)CleanupTestRewards(battle);
                else if(plan.Persisted&&data.Refunds.ContainsKey("battle-"+battle.Id))Deliver("battle-"+battle.Id);
                if(!CleanupContext(plan))return;cleanupPlans.Remove(battle);if(cleanupQueue.Count>0)ScheduleCleanup();return;
            }
            cleanupQueue.Enqueue(plan);ScheduleCleanup(plan.Blocked>0?1f:0.01f);
        }
        private void End(Battle b,bool systemFailure,string reason)
        {
            if(!data.Battles.Contains(b))return;
            var ledger=data;var journal=ledgerJournal;
            if(!RuntimeContext(ledger,journal))return;
            if(b.CleanupPending){QueueBattleCleanup(b);return;}
            CloseTankSettlement(b); CloseScientistDeployment(b);
            if(!RuntimeContext(ledger,journal))return;
            if(Rules.Refundable(b.Phase,systemFailure,b.Test))
            {
                string key="battle-"+b.Id;
                if(!data.Refunds.ContainsKey(key))data.Refunds[key]=new Refund{Owner=b.Owner,Tier=b.Tier,OriginalItem=b.OriginalItem,OriginalAmount=b.OriginalAmount,ConsumptionCommitted=b.ConsumptionCommitted};
                if(data.Cooldowns.TryGetValue(b.Owner,out var d)&&d.TryGetValue(b.Tier,out var until)&&until==b.CooldownUntil)d.Remove(b.Tier);
            }
            b.CleanupPending=true;b.Phase="closed";
            Save(refund:"battle-"+b.Id,owner:b.Owner);
            QueueBattleCleanup(b);
            BasePlayer.FindByID(b.Owner)?.ChatMessage("坦克挑战结束："+PlayerEndReason(reason)+(systemFailure&&data.Refunds.ContainsKey("battle-"+b.Id)?"，坦克烟已退还或待 /tank refund 领取。":"。"));
            Puts("Challenge "+b.Id+" ended: "+reason);
        }
        private readonly Queue<string> refundQueue=new Queue<string>();
        private readonly HashSet<string> queuedRefunds=new HashSet<string>(),deliveringRefunds=new HashSet<string>();
        private bool refundScheduled;
        private int refundFrame=-1;
        private void QueueRefundClaims(ulong owner)
        {
            if(!healthy||unloading||!pendingRefundsByOwner.TryGetValue(owner,out var keys))return;
            foreach(string key in keys)
            {if(refundQueue.Count>=256)break;if(queuedRefunds.Add(key))refundQueue.Enqueue(key);}
            ScheduleRefunds();
        }
        private void ScheduleRefunds()
        {
            if(refundScheduled||unloading||refundQueue.Count==0)return;refundScheduled=true;int generation=cleanupGeneration;
            timer.Once(0.01f,()=>{if(generation!=cleanupGeneration)return;refundScheduled=false;PumpRefunds();});
        }
        private void PumpRefunds()
        {
            if(!healthy||unloading||!ReferenceEquals(instance,this)||!TankWorldCurrent()||refundQueue.Count==0)return;
            if(refundFrame==Time.frameCount||!RewardFrameBudget.TryTake(Time.frameCount)){ScheduleRefunds();return;}
            refundFrame=Time.frameCount;string key=refundQueue.Dequeue();queuedRefunds.Remove(key);Deliver(key);ScheduleRefunds();
        }
        private void CheckpointRefund(string key)
        {
            if(!healthy||!data.Refunds.TryGetValue(key,out var r)||r.ConsumptionCommitted)return;
            var ledger=data;var journal=ledgerJournal;
            if(!RefundContext(ledger,journal,key,r))return;
            try
            {
                bool saved=SaveRestore.Save(true);
                if(saved&&RefundContext(ledger,journal,key,r)){r.ConsumptionCommitted=true;Save(refund:key);}
            }
            catch(Exception ex)
            {
                if(RefundContext(ledger,journal,key,r)){r.Review=true;Save(refund:key);}
                PrintError("Native consumption checkpoint interrupted; refund retained for review: "+ex.Message);
            }
        }
        private void Deliver(string key)
        {
            if(!healthy||!data.Refunds.TryGetValue(key,out var r)||r.Delivered||r.Review||r.Materializing&&r.ItemUid==0||!deliveringRefunds.Add(key))return;
            var ledger=data;var journal=ledgerJournal;
            try
            {
                if(!RefundContext(ledger,journal,key,r))return;
                var p=BasePlayer.FindByID(r.Owner);if(!RefundContext(ledger,journal,key,r)||!Real(p)||p.userID!=r.Owner)return;
                if(r.ItemUid!=0)
                {
                    var existing=p.inventory.containerMain.itemList.Concat(p.inventory.containerBelt.itemList).Concat(p.inventory.containerWear.itemList).FirstOrDefault(i=>i.uid.Value==r.ItemUid);
                    if(existing!=null)
                    {if(SaveRestore.Save(true)&&RefundContext(ledger,journal,key,r)){r.Delivered=true;r.Materializing=false;Save(refund:key);}return;}
                    if(r.Materializing){r.Review=true;Save(refund:key);return;}
                }
                // Factory callbacks can reenter or unload the plugin. Persist the no-second-factory intent first.
                r.Materializing=true;if(!Save(refund:key))return;
                var item=CreateSignal(r.Tier);
                if(!RefundContext(ledger,journal,key,r))return;
                if(item==null){PrintError("Refund factory returned no exact item; entitlement retained for review");return;}
                ulong uid=item.uid.Value;
                r.ItemUid=uid;
                if(!Save(refund:key)){if(item.parent==null&&item.GetWorldEntity()==null)item.Remove();return;}
                if(p.userID!=r.Owner||item.parent!=null||item.GetWorldEntity()!=null||item.amount!=1||item.uid.Value!=uid)
                {r.Review=true;Save(refund:key);return;}
                bool moved=item.MoveToContainer(p.inventory.containerMain,-1,false);
                if(!RefundContext(ledger,journal,key,r))return;
                if(!moved&&item.parent==null&&item.GetWorldEntity()==null)moved=item.MoveToContainer(p.inventory.containerBelt,-1,false);
                if(!RefundContext(ledger,journal,key,r))return;
                if(p.userID!=r.Owner||item.uid.Value!=uid||item.amount!=1||item.GetWorldEntity()!=null||item.parent!=null&&!ReferenceEquals(item.parent,p.inventory.containerMain)&&!ReferenceEquals(item.parent,p.inventory.containerBelt))
                {r.Review=true;Save(refund:key);return;}
                if(!moved)
                {
                    if(item.parent!=null){r.Review=true;Save(refund:key);return;}
                    item.Remove();if(!RefundContext(ledger,journal,key,r))return;r.ItemUid=0;r.Materializing=false;Save(refund:key);return;
                }
                // Keep the original synchronous native bank boundary before marking the exact paid UID terminal.
                bool saved=SaveRestore.Save(true);
                if(!RefundContext(ledger,journal,key,r))return;
                if(!saved)
                {
                    if(item.uid.Value!=uid||item.amount!=1||item.GetWorldEntity()!=null||!ReferenceEquals(item.parent,p.inventory.containerMain)&&!ReferenceEquals(item.parent,p.inventory.containerBelt))
                    {r.Review=true;Save(refund:key);return;}
                    item.Remove();if(!RefundContext(ledger,journal,key,r))return;r.ItemUid=0;r.Materializing=false;Save(refund:key);return;
                }
                if(p.userID!=r.Owner){r.Review=true;Save(refund:key);return;}
                r.Delivered=true;r.Materializing=false;Save(refund:key);
            }
            catch(Exception ex)
            {
                if(RefundContext(ledger,journal,key,r)&&r.Materializing){r.Review=true;Save(refund:key);}
                PrintError("Refund interrupted; exact receipt retained for review: "+ex.Message);
            }
            finally{deliveringRefunds.Remove(key);}
        }
        [ChatCommand("tank")]
        private void Command(BasePlayer p,string cmd,string[] args)
        {
            if(data==null){p.ChatMessage("坦克活动暂不可用，请联系管理员。");return;}
            if(args.Length>0&&args[0]=="refund")
            {if(!healthy||unloading||!RuntimeGenerationCurrent()||!TankWorldCurrent()){p.ChatMessage("退烟暂不可用，请联系管理员。");return;}QueueRefundClaims(p.userID);bool pending=pendingRefundsByOwner.ContainsKey(p.userID);p.ChatMessage(reviewRefundCounts.ContainsKey(p.userID)?(pending?"正在处理退烟；部分退烟需管理员核对。":"退烟需管理员核对。"):(pending?"正在处理退烟，满包时保留待领取。":"暂无待领取的退烟。"));return;}
            if(args.Length>0&&args[0]=="leave")
            {foreach(var b in data.Battles.Where(x=>x.Owner==p.userID).ToArray())End(b,false,"主动放弃");return;}
            p.ChatMessage("坦克挑战：商店 → 挑战补给购买坦克烟。/tank refund 领取退烟；/tank leave 放弃当前挑战（不退款）。\n"+
                string.Join(" / ",Tiers.Select(x=>x.Value.Name+"："+(Until(p.userID,x.Key)>Now?Math.Ceiling((Until(p.userID,x.Key)-Now)/60)+" 分钟":"可召唤"))));
        }
        public static class Routes
        {
            public static List<int> Find(int width, int start, int goal,
                Func<int, bool> nodeOpen, Func<int, int, bool> edgeOpen)
            {
                if (width < 2 || width > 64 || start < 0 || goal < 0 ||
                    start >= width * width || goal >= width * width || !nodeOpen(start) || !nodeOpen(goal)) return null;
                var parent = new int[width * width];
                for (int i = 0; i < parent.Length; i++) parent[i] = -1;
                var queue = new Queue<int>();
                parent[start] = start; queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int current = queue.Dequeue();
                    if (current == goal)
                    {
                        var result = new List<int>();
                        for (int n = goal; ; n = parent[n])
                        { result.Add(n); if (n == start) break; }
                        result.Reverse(); return result;
                    }
                    int x = current % width, z = current / width;
                    if (x > 0) Visit(current - 1);
                    if (x + 1 < width) Visit(current + 1);
                    if (z > 0) Visit(current - width);
                    if (z + 1 < width) Visit(current + width);
                    void Visit(int next)
                    {
                        if (parent[next] != -1 || !nodeOpen(next) || !edgeOpen(current, next)) return;
                        parent[next] = current; queue.Enqueue(next);
                    }
                }
                return null;
            }
        }
        private static void DisableTriggers(BradleyAPC tank)
        {
            foreach (var trigger in tank.GetComponentsInChildren<TriggerHurtEx>(true))
            {
                trigger.damageEnabled = false; trigger.enabled = false; trigger.CancelInvoke();
                foreach (var col in trigger.GetComponents<Collider>()) if (col.isTrigger) col.enabled = false;
            }
            foreach (var trigger in tank.GetComponentsInChildren<TriggerHurtNotChild>(true))
            {
                trigger.enabled = false; trigger.CancelInvoke();
                if (trigger.triggerCollider != null) trigger.triggerCollider.enabled = false;
            }
        }
        private static float FlatDistance(Vector3 a, Vector3 b)
        { a.y = b.y = 0; return Vector3.Distance(a, b); }
        private bool GroundRay(Vector3 origin,float distance,BradleyAPC ignore,out RaycastHit nearest)
        {
            nearest=default(RaycastHit);
            int count=Physics.RaycastNonAlloc(origin,Vector3.down,groundHits,distance,groundMask,QueryTriggerInteraction.Ignore);
            if(count>=groundHits.Length)return false;
            float best=float.MaxValue;bool found=false;
            for(int i=0;i<count;i++)
            {
                var h=groundHits[i];if(h.collider==null)continue;
                if(ignore!=null&&(h.collider.transform.IsChildOf(ignore.transform)||h.collider.ToBaseEntity()==ignore))continue;
                if(h.distance<best){best=h.distance;nearest=h;found=true;}
            }
            return found;
        }
        private bool Ground(Vector3 requested, Vector3 center, BradleyAPC ignore, out Vector3 point, bool recovery = false, HashSet<Collider> leaving = null)
        {
            point = default(Vector3);
            // Bound expensive physics queries across all candidates in one command/tick.
            if (geometryBudget < 6) { groundFailure="query budget exhausted"; return false; }
            requested.y=TerrainMeta.HeightMap.GetHeight(requested);
            geometryBudget -= 6;
            if (FlatDistance(requested, center) > Radius - Clearance - 3f) { groundFailure="boundary"; return false; }
            if (!GroundRay(requested + Vector3.up * 12f,30f,ignore,out var hit)) { groundFailure="ground ray"; return false; }
            if (hit.collider.ToBaseEntity() != null || Vector3.Angle(hit.normal, Vector3.up) > (recovery ? 28f : 25f)) { groundFailure="ground entity/slope"; return false; }
            point = hit.point;
            if (TerrainMeta.WaterMap.GetHeight(point) > point.y - 0.3f) { groundFailure="water"; return false; }
            // Four support samples reject cliffs/ledges even if the center is flat.
            for (int i = 0; i < 4; i++)
            {
                float a = i * Mathf.PI / 2;
                Vector3 sample = point + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * (recovery ? 2.5f : Clearance);
                if (!GroundRay(sample + Vector3.up * 3f,6f,ignore,out var support) ||
                    support.collider.ToBaseEntity() != null || !SupportValid(point,hit.normal,support.point,support.normal,recovery)) { groundFailure="support ledge/slope"; return false; }
            }
            // Conservative square clearance permits turning at each route node.
            int count = Physics.OverlapBoxNonAlloc(point + hit.normal * 2.2f, recovery ? new Vector3(2.2f,1.5f,3.8f) : new Vector3(Clearance, 1.5f, Clearance),
                overlaps, Quaternion.FromToRotation(Vector3.up,hit.normal) * (recovery && ignore != null ? Quaternion.Euler(0,ignore.transform.eulerAngles.y,0) : Quaternion.identity), navigationObstacleMask, QueryTriggerInteraction.Ignore);
            if (count >= overlaps.Length) { groundFailure="overlap capacity"; return false; }
            for (int i = 0; i < count; i++)
            {
                var col = overlaps[i];
                if (col == null) continue;
                if (ignore != null && (col.transform.IsChildOf(ignore.transform) || col.ToBaseEntity() == ignore)) continue;
                if(leaving!=null&&leaving.Contains(col))continue;
                groundFailure="clearance: "+col.name+" layer="+LayerMask.LayerToName(col.gameObject.layer); return false;
            }
            return true;
        }
        private static bool SupportValid(Vector3 origin,Vector3 normal,Vector3 point,Vector3 supportNormal,bool recovery)
        { return Mathf.Abs(Vector3.Dot(point-origin,normal))<=0.8f&&Vector3.Angle(supportNormal,Vector3.up)<=(recovery?28f:25f); }
        private bool Segment(Vector3 from,Vector3 to,Vector3 center,BradleyAPC ignore,bool departure=false)
        {var result=new GeometryResult();foreach(int step in SegmentWork(from,to,center,ignore,result,departure)){}return result.Ok;}
        // Recovery follows our own recently traversed track using the chassis footprint,
        // not the larger square reserved for free pivoting in the normal planner.
        private bool RecoveryClear(Battle battle,Vector3 target)
        {var result=new GeometryResult();foreach(int step in RecoveryClearWork(battle,target,result)){}return result.Ok;}
        private bool BeginRecovery(Battle battle)
        { return QueueMotionPlan(battle,true); }
        private void DriveRecovery(Battle b)
        {
            var tank=b.Tank;float now=Time.realtimeSinceStartup;
            if(now>=b.RecoveryUntil||FlatDistance(tank.transform.position,b.RecoveryTarget)<1.5f)
            {b.RecoveryUntil=0;b.NextPlan=0;b.Blocked=true;Brake(tank);return;}
            if(now>=b.NextProbe)
            {
                if(!QueueMotionProbe(b,b.RecoveryTarget,true)){b.RecoveryUntil=0;b.Blocked=true;b.NextPlan=0;}
                Brake(tank);return;
            }
            Vector3 forward=b.RecoveryReverse?tank.transform.position-b.RecoveryTarget:b.RecoveryTarget-tank.transform.position;forward.y=0;
            float angle=Vector3.SignedAngle(tank.transform.forward,forward,Vector3.up);
            // No pivot in the smaller recovery corridor: stop if the hull deviates.
            if(Mathf.Abs(angle)>30f){b.RecoveryUntil=0;Brake(tank);return;}
            tank.turning=Mathf.Clamp(angle/90f,-0.25f,0.25f);
            tank.throttle=b.RecoveryReverse?-0.3f:0.3f;
            tank.stoppingDist=1.5f;
            try{tank.DoPhysicsMove();}finally{tank.stoppingDist=2f;}
            if(tank.myRigidBody.linearVelocity.magnitude>2f)tank.ApplyBrakes(1f);
            if(tank.impactDamager!=null)tank.impactDamager.damageEnabled=false;
            tank.SendNetworkUpdate();
        }
        private List<Vector3> Plan(Vector3 center,Vector3 start,BradleyAPC ignore,Vector3 preferred=default(Vector3))
        {var result=new GeometryResult();foreach(int step in PlanWork(center,start,ignore,result,preferred)){}return result.Ok?result.Path:null;}
        private void SetPath(Battle trial,List<Vector3> path)
        {
            CancelBattleGeometry(trial); var tank = trial.Tank;
            tank.currentPath = path; tank.currentPathIndex = 1; tank.pathLooping = false;
            tank.destination = path[1]; FinalDestination.SetValue(tank, path[path.Count - 1]);
            trial.Blocked = false; trial.NextProbe = 0;
        }
        private void Drive(Battle trial)
        {
            var t = trial; var tank = t.Tank;
            if (!Ready() || tank==null || tank.IsDestroyed) return;
            if(!MotionOwned(trial,tank)){End(trial,true,"坦克状态异常");return;}
            if(battleGeometry.ContainsKey(trial)){Brake(tank);return;}
            if (FlatDistance(tank.transform.position, t.Center) > Radius - Clearance ||
                Vector3.Angle(tank.transform.up, Vector3.up) > 40f)
            { End(t,true,"坦克越界或倾覆"); return; }
            if(t.RecoveryUntil>0){DriveRecovery(t);return;}
            if(tank.currentPath==null||tank.currentPath.Count<2||tank.currentPath.Count>512||tank.currentPathIndex<0){t.Blocked=true;t.NextPlan=0;Brake(tank);return;}
            var position=tank.transform.position;
            while (tank.currentPathIndex < tank.currentPath.Count &&
                FlatDistance(position, tank.currentPath[tank.currentPathIndex]) < 2f) tank.currentPathIndex++;
            if (tank.currentPathIndex >= tank.currentPath.Count || t.Blocked) { Brake(tank); return; }
            Vector3 destination = tank.currentPath[tank.currentPathIndex];
            if (Time.realtimeSinceStartup >= t.NextProbe)
            {
                if(!QueueMotionProbe(t,destination,false)){t.Blocked=true;t.MotionFailure="geometry queue busy";}
                Brake(tank);return;
            }
            tank.destination = destination;
            Vector3 direction = destination - tank.transform.position; direction.y = 0;
            float angle = Vector3.SignedAngle(tank.transform.forward, direction, Vector3.up);
            tank.turning = Mathf.Abs(angle) < 5f ? 0f : Mathf.Clamp(angle / 45f, -1f, 1f);
            float speedLimit=FlatDistance(tank.transform.position,destination)<6f?1.2f:4f;
            tank.throttle = Mathf.Abs(angle) > 35f || tank.myRigidBody.linearVelocity.magnitude > speedLimit ? 0f : (speedLimit<2f?0.2f:0.35f);
            tank.DoPhysicsMove(); // Wheels and rigidbody move the tank; never write its transform.
            if (tank.myRigidBody.linearVelocity.magnitude > (Mathf.Abs(angle)>35f?1.2f:speedLimit)) tank.ApplyBrakes(1f);
            // DoPhysicsMove reenables this flag: clear it before the next physics simulation.
            if (tank.impactDamager != null) tank.impactDamager.damageEnabled = false;
            tank.SendNetworkUpdate();
        }
        private static void Brake(BradleyAPC tank)
        {
            if (tank.myRigidBody == null) return;
            tank.throttle = tank.turning = tank.leftThrottle = tank.rightThrottle = 0;
            tank.SetMotorTorque(0, false, 0); tank.SetMotorTorque(0, true, 0);
            tank.ApplyBrakes(1f);
            if (tank.impactDamager != null) tank.impactDamager.damageEnabled = false;
        }
        private void MaintainMotion(Battle trial)
        {
            if (trial == null) return;
            var t = trial; var tank = t.Tank; float now = Time.realtimeSinceStartup;
            if (tank == null || tank.IsDestroyed)
            { End(t,true,"坦克丢失"); return; }
            if(!MotionOwned(t,tank)){End(t,true,"坦克状态异常");return;}
            if (FlatDistance(tank.transform.position, t.LastProgressPosition) > 2f)
            {
                t.LastProgressPosition = tank.transform.position; t.LastProgress = now;
                if(t.RecoveryUntil<=0)
                {if(t.Recoveries>0&&FlatDistance(tank.transform.position,t.RecoveryOrigin)>16f)t.Recoveries=0;t.Trail.Add(tank.transform.position);if(t.Trail.Count>40)t.Trail.RemoveAt(0);}
            }
            if(t.RecoveryUntil>0||battleGeometry.ContainsKey(t))return;
            if (now - t.LastProgress > 45f) { Puts($"Motion stopped position={tank.transform.position} yaw={tank.transform.eulerAngles.y:F1} blocked={t.Blocked} path={tank.currentPathIndex}/{tank.currentPath.Count} velocity={tank.myRigidBody.linearVelocity} probes={t.MotionFailure}"); End(t,true,"坦克持续卡住"); return; }
            if (now < t.NextPlan) return;
            if (t.Blocked || tank.currentPath==null || tank.currentPath.Count<2 || tank.currentPathIndex<0 || tank.currentPathIndex >= tank.currentPath.Count || now - t.LastProgress > 10f)
            {
                t.NextPlan = now + 5f; t.Replans++;
                Brake(tank);
                if(!QueueMotionPlan(t,now-t.LastProgress>10f)){t.Blocked=true;t.MotionFailure="geometry queue busy";}
            }
        }
        private bool? Damage(BaseEntity victim,HitInfo hit)
        {
            if(victim==null||hit==null)return null;
            var r=Find(victim);
            if(r!=null)
            {
                if(r.Kind=="tank"||r.Kind=="npc")
                {
                    if(r.Dead||r.Battle.CleanupPending||!Ready()||(r.Kind=="tank"&&r.Battle.Phase!="tank"))return false;
                    if(Fighter(r.Battle,hit.InitiatorPlayer)&&hit.Initiator==hit.InitiatorPlayer)return true;
                    return r.Kind=="npc"&&hit.Initiator is AutoTurret turret&&Member(r.Battle,turret.OwnerID)&&data.Battles.Contains(r.Battle);
                }
                return false;
            }
            var source=Source(hit.Initiator)??emission;if(source==null)return null;
            var b=source.Battle;
            bool active=Ready()&&!b.Test&&data.Battles.Contains(b)&&(b.Phase=="tank"||b.Phase=="scientists");
            if(victim is BasePlayer p)return Rules.CanDamage(active,true,Fighter(b,p),false,false,false);
            var block=victim as BuildingBlock;
            var tc=block?.GetBuildingPrivilege();
            bool authorized=tc!=null&&Team(b.Owner).Any(id=>tc.IsAuthed(id));
            return Rules.CanDamage(active,false,false,block!=null,source.Kind=="tank"||source.Kind=="tankprojectile",authorized);
        }
        private object CanEntityTakeDamage(BaseEntity victim,HitInfo hit)=>Damage(victim,hit);
        private object OnEntityTakeDamage(BaseCombatEntity victim,HitInfo hit)
        {if(Damage(victim,hit)!=false)return null;hit.damageTypes.Clear();hit.DidHit=false;hit.DoHitEffects=false;return true;}
        private object OnNpcTarget(BaseEntity npc,BaseEntity target)
        {var r=Find(npc);return r?.Kind=="npc"&&!Fighter(r.Battle,target as BasePlayer)?(object)true:null;}
        private object OnTurretTarget(AutoTurret turret,BaseCombatEntity target)
        {var r=Find(target);return r!=null&&(r.Kind=="tank"||!Member(r.Battle,turret.OwnerID))?(object)false:null;}
        private object CanLootEntity(BasePlayer p,StorageContainer e)=>FallbackLoot(e);
        private object CanLootEntity(BasePlayer p,LootableCorpse e)=>FallbackLoot(e);
        private object CanLootEntity(BasePlayer p,DroppedItemContainer e)=>FallbackLoot(e);
        private object FallbackLoot(BaseEntity e)=>(e!=null&&(e.OwnerID>>48)==0x7A11&&(TankChallengeLoot==null||!TankChallengeLoot.IsLoaded))?(object)false:null;
        private bool RegisterReward(BaseEntity e,Battle b)
        {
            if(!(TankChallengeLoot?.Call("Register",e,b.Looters.ToArray(),true) is bool ok)||!ok)throw new Exception("Reward ownership registration failed");
            nativeRewards.Add(e);if(e.net!=null)b.Rewards.Add(e.net.ID.Value);return true;
        }
        private void OnEntitySpawned(BaseEntity e)
        {
            if(e==null)return;
            if(deathScope!=null&&(e is LootContainer||e is HelicopterDebris||e is FireBall||e is MapMarker))
            {
                if(e is FireBall||e is MapMarker)
                {TrackEntity(e,new Record{Battle=deathScope.Battle,Kind="deathEffect",Expires=Now+1});NextTick(()=>{if(e!=null&&!e.IsDestroyed)e.Kill();});}
                else
                {
                    try{RegisterReward(e,deathScope.Battle);}
                    catch(Exception ex){PrintError(ex.ToString());e.OwnerID=0x7A11000000000001;NextTick(()=>{if(e!=null&&!e.IsDestroyed)e.Kill();});}
                }
                return;
            }
            if(corpseScope!=null&&e is NPCPlayerCorpse)
            {try{RegisterReward(e,corpseScope.Battle);}catch(Exception ex){PrintError(ex.ToString());e.Kill();}return;}
            var source=Source(e.creatorEntity)??emission;
            if(source==null||(!(e is FireBall)&&!(e is TimedExplosive)))return;
            TrackEntity(e,new Record{Battle=source.Battle,Kind=e is FireBall?"fire":source.Kind=="tank"?"tankprojectile":"projectile",Expires=Now+30});
            e.enableSaving=false;
            if(e is FireBall fire){fire.canMerge=false;fire.ignoreNPC=true;}
        }
        private void OnEntityDeath(ScientistNPC npc,HitInfo hit)
        {
            var r=Find(npc);if(r?.Kind!="npc"||r.Dead||cleaning)return;
            r.Dead=true;r.Battle.Npcs.Remove(r.Id);Save();
            NextTick(()=>{if(data.Battles.Contains(r.Battle)&&r.Battle.Phase=="scientists"&&!scientistDeployments.ContainsKey(r.Battle)&&r.Battle.Npcs.Count==0)End(r.Battle,false,"挑战完成");});
        }
        private void OnEntityKill(BaseNetworkable n)
        {
            var e=n as BaseEntity;var r=Find(e);if(r==null)return;
            // Keep dead source identity until synchronous corpse/fire generation has completed.
            NextTick(()=>ForgetEntity(e,r));
            if(!cleaning&&!r.Dead&&(r.Kind=="tank"||r.Kind=="npc"))NextTick(()=>End(r.Battle,true,"敌人异常消失"));
        }
        private sealed class TankSettlement
        {
            public Record Source;
            public BaseEntity[] Rewards;
            public int Index, Crates;
            public double MaxSliceMs;
            public System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        }
        private readonly Dictionary<Battle,TankSettlement> tankSettlements = new Dictionary<Battle,TankSettlement>();
        private int tankSettlementFrame = -1;
        private void SettleTank(Record r)
        {
            var b=r.Battle;
            if(!data.Battles.Contains(b)||b.Phase!="settling"||tankSettlements.ContainsKey(b))return;
            var batch=new TankSettlement { Source=r, Rewards=nativeRewards.Where(e=>e!=null&&e.net!=null&&b.Rewards.Contains(e.net.ID.Value)).ToArray() };
            tankSettlements.Add(b,batch);
            // Persist the exact reward IDs before yielding, so a cold restart can seal interrupted boxes.
            if(!Save()) { End(b,true,"坦克奖励登记保存失败");return; }
            // A timer schedules one box in a later server update; never loop the whole batch in OnDied.
            timer.Once(0.01f,()=>ContinueTankSettlement(batch));
        }
        private void CloseTankSettlement(Battle b)
        {
            TankSettlement batch;
            bool active=tankSettlements.TryGetValue(b,out batch);
            if(!active&&b.Phase!="settling")return;
            tankSettlements.Remove(b);
            // Cold restart has no in-memory batch; use only the reward IDs persisted before the first slice.
            var rewards=active?batch.Rewards:b.Rewards.Select(id=>BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity).ToArray();
            // Cancellation/reload seals the exact remainder in one durable ownership batch.
            bool grouped = TankChallengeLoot?.Call("BeginNativeCleanup") is bool began && began;
            try
            {
                foreach(var e in rewards)
                {
                    bool pending=nativeRewards.Remove(e);
                    if(active&&!pending||e==null||e.IsDestroyed)continue;
                    try { TankChallengeLoot?.Call("FinishNative",e); }
                    catch(Exception ex) { PrintError("Interrupted tank reward input cleanup failed: "+ex.Message); }
                }
            }
            finally
            {
                if (grouped && !(TankChallengeLoot.Call("EndNativeRewards") is bool committed && committed))
                    PrintError("Interrupted tank reward ownership could not be committed; access stays closed pending review.");
            }
        }
        private void ContinueTankSettlement(TankSettlement batch)
        {
            var b=batch.Source.Battle;
            TankSettlement current;
            if(!tankSettlements.TryGetValue(b,out current)||!ReferenceEquals(current,batch))return;
            if(!data.Battles.Contains(b)||b.Phase!="settling") { CloseTankSettlement(b);return; }
            if(!Ready()) { End(b,true,"坦克奖励结算依赖不可用");return; }
            if(tankSettlementFrame==Time.frameCount||!RewardFrameBudget.TryTake(Time.frameCount)) { timer.Once(0.01f,()=>ContinueTankSettlement(batch));return; }
            tankSettlementFrame=Time.frameCount;
            if(batch.Index<batch.Rewards.Length)
            {
                var slice=System.Diagnostics.Stopwatch.StartNew();
                var e=batch.Rewards[batch.Index++];
                try
                {
                    if(e!=null&&!e.IsDestroyed)
                    {
                        if(e is LockedByEntCrate box)
                        {var fire=box.lockingEnt;box.SetLockingEnt(null);if(fire!=null&&Find(fire)?.Battle==b)fire.Kill();batch.Crates++;}
                        if(e is HelicopterDebris debris)debris.OnCooledDown();
                        if(!b.Test&&e is LootContainer catalystCrate)
                        {
                            try { ZaoPills?.Call("ApplyBossCatalyst",catalystCrate,"tank",b.Id); }
                            catch(Exception ex) { PrintWarning("Tank catalyst overlay skipped; ordinary loot retained: "+ex.Message); }
                        }
                        // Seal before allowing players to loot; the card addon keeps its existing post-seal position.
                        TankChallengeLoot.Call("FinishNative",e);
                        if(!b.Test&&e is LootContainer crate)
                        {
                            var result=OilRigCards?.Call("ApplyBossCard",crate,"boss_tank") as Dictionary<string,object>;
                            if(result!=null&&result.TryGetValue("ok",out var ok)&&ok is bool success&&!success)
                                PrintWarning("Tank card overlay skipped: "+result["error"]);
                        }
                    }
                }
                catch(Exception ex)
                {
                    PrintError("Tank reward settlement interrupted; no replay: "+ex);
                    End(b,true,"坦克奖励结算失败");return;
                }
                // On failure End closes this box too. On success only this battle's exact entity is removed.
                nativeRewards.Remove(e);
                batch.MaxSliceMs=Math.Max(batch.MaxSliceMs,slice.Elapsed.TotalMilliseconds);
                timer.Once(0.01f,()=>ContinueTankSettlement(batch));
                return;
            }
            tankSettlements.Remove(b);
            if(batch.Crates!=Tiers[b.Tier].Crates)PrintError($"{b.Id}: native crate count {batch.Crates}/{Tiers[b.Tier].Crates}; never replay settlement.");
            Puts($"Tank reward settlement complete: {batch.Crates} crates, max slice {batch.MaxSliceMs:F1} ms, elapsed {batch.Clock.Elapsed.TotalMilliseconds:F0} ms.");
            b.Phase="scientists";
            if(!Save()) { End(b,true,"坦克奖励阶段保存失败");return; }
            try {SpawnScientists(b,batch.Source);}catch(Exception ex){PrintError("Scientist queue failed, no refund/replay: "+ex);End(b,false,"增援部署失败");}
        }
        private string CatalystRewardSource(LootContainer crate)
        {
            if (!Ready() || crate == null || crate.IsDestroyed || crate.net == null || crate.inventory == null ||
                crate.PrefabName != "assets/prefabs/npc/m2bradley/bradley_crate.prefab" || !nativeRewards.Contains(crate) ||
                !(TankChallengeLoot?.Call("CanAppendNative", crate) is bool allowed) || !allowed) return null;
            var battle = data.Battles.FirstOrDefault(b => !b.Test && b.Phase == "settling" && b.Rewards.Contains(crate.net.ID.Value));
            return battle?.Id;
        }
        private sealed class ScientistDeployment
        {
            public Battle Battle;
            public int Index, Attempts;
            public readonly List<Vector3> Positions = new List<Vector3>();
            public readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
            public double MaxSliceMs;
        }
        private readonly Dictionary<Battle, ScientistDeployment> scientistDeployments = new Dictionary<Battle, ScientistDeployment>();
        private void CloseScientistDeployment(Battle b) { scientistDeployments.Remove(b); }
        private void SpawnScientists(Battle b,Record source)
        {
            if (scientistDeployments.ContainsKey(b)) return;
            var deployment = new ScientistDeployment { Battle = b };
            scientistDeployments.Add(b, deployment);
            timer.Once(0.01f, () => ContinueScientistDeployment(deployment));
        }
        private void ContinueScientistDeployment(ScientistDeployment deployment)
        {
            var b = deployment.Battle; ScientistDeployment current;
            if (!scientistDeployments.TryGetValue(b, out current) || !ReferenceEquals(current, deployment)) return;
            if (!data.Battles.Contains(b) || b.Phase != "scientists") { CloseScientistDeployment(b); return; }
            if (!Ready()) { End(b,true,"增援部署依赖不可用"); return; }
            // Reinforcements and reward boxes share one heavy-work slot across all battles.
            if (tankSettlementFrame == Time.frameCount || !RewardFrameBudget.TryTake(Time.frameCount)) { timer.Once(0.01f, () => ContinueScientistDeployment(deployment)); return; }
            tankSettlementFrame = Time.frameCount;
            var slice = System.Diagnostics.Stopwatch.StartNew();
            var tier = Tiers[b.Tier];
            try
            {
                int probes = 0;
                while (deployment.Index < tier.Normal + tier.Heavy && probes++ < 8)
                {
                    Vector3 point; deployment.Attempts++;
                    if (TryScientistPoint(deployment, out point))
                    {
                        deployment.Positions.Add(point);
                        SpawnScientist(b, deployment.Index, point);
                        deployment.Index++; deployment.Attempts = 0;
                        break; // At most one native NPC Spawn in any shared work slot.
                    }
                    if (deployment.Attempts >= 48)
                    {
                        PrintError($"{b.Id}: no safe scientist point {deployment.Index+1}");
                        deployment.Index++; deployment.Attempts = 0; break;
                    }
                    if (slice.Elapsed.TotalMilliseconds >= 2) break;
                }
            }
            catch (Exception ex)
            {
                // Preserve already spawned enemies; never rerun a partially completed native spawn.
                PrintError("Partial scientist deployment, no refund/replay: " + ex);
                deployment.Index = tier.Normal + tier.Heavy;
            }
            if (deployment.Index >= tier.Normal + tier.Heavy)
            {
                CloseScientistDeployment(b);
                if (b.Npcs.Count == 0) End(b,false,"坦克结算完成，增援无有效落点");
                else if (!Save()) End(b,true,"增援阶段保存失败");
                deployment.MaxSliceMs = Math.Max(deployment.MaxSliceMs, slice.Elapsed.TotalMilliseconds);
                Puts($"Tank reinforcement deployment complete: max slice {deployment.MaxSliceMs:F1} ms, elapsed {deployment.Clock.Elapsed.TotalMilliseconds:F0} ms.");
                return;
            }
            deployment.MaxSliceMs = Math.Max(deployment.MaxSliceMs, slice.Elapsed.TotalMilliseconds);
            timer.Once(0.01f, () => ContinueScientistDeployment(deployment));
        }
        private bool TryScientistPoint(ScientistDeployment deployment, out Vector3 point)
        {
            var b = deployment.Battle; point = default(Vector3);
            float a=UnityEngine.Random.Range(0f,Mathf.PI*2), d=UnityEngine.Random.Range(7f,22f);
            var requested=b.LastProgressPosition+new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*d;
            if(FlatDistance(requested,b.Center)>Radius-8)return false;
            if(!Physics.Raycast(requested+Vector3.up*10,Vector3.down,out var hit,30,groundMask,QueryTriggerInteraction.Ignore)||hit.collider.ToBaseEntity()!=null)return false;
            if(TerrainMeta.WaterMap.GetHeight(hit.point)>hit.point.y-0.1f||Vector3.Angle(hit.normal,Vector3.up)>35)return false;
            if(!RustNavMeshHelpers.SamplePosition(hit.point+Vector3.up*0.3f,out var nav,3f,1<<NavMesh.GetAreaFromName("Walkable")))return false;
            point=nav.position;
            var sampled = point;
            return !deployment.Positions.Any(p=>FlatDistance(p,sampled)<2) && !Physics.CheckCapsule(point+Vector3.up*0.5f,point+Vector3.up*1.5f,0.4f,obstacleMask,QueryTriggerInteraction.Ignore);
        }
        private void SpawnScientist(Battle b, int index, Vector3 point)
        {
            var t = Tiers[b.Tier];
            var npc=GameManager.server.CreateEntity(index<t.Normal?NormalNpc:HeavyNpc,point) as ScientistNPC;
            if(npc==null)throw new Exception("Scientist prefab not found");
            TrackEntity(npc,new Record{Battle=b,Kind="npc",Home=point},true);npc.OwnerID=b.Token;npc.enableSaving=true;

            var agent=npc.GetComponent<RustNavMeshAgent>();if(agent!=null)agent.agentTypeID=BaseNavigator.GetNavMeshAgentID("Animal");
            var navigator=npc.GetComponent<NPCPlayerNavigator>();if(navigator!=null)navigator.DefaultArea="Walkable";
            npc.Spawn();npc.EquipTest();if(b.Test)b.Issued.AddRange(npc.inventory.containerBelt.itemList.Concat(npc.inventory.containerWear.itemList).Select(item=>item.uid.Value));npc.InitializeHealth(index<t.Normal?150:300,index<t.Normal?150:300);
            var r=entities[npc];r.Id=npc.net.ID.Value;b.Npcs.Add(r.Id);
            var spawned=npc;var spawnPoint=point;
            timer.Once(0.1f,()=>InitializeScientist(b,spawned,spawnPoint,0));
        }
        private void InitializeScientist(Battle b,ScientistNPC npc,Vector3 point,int attempt)
        {
            if(npc==null||npc.IsDestroyed||!data.Battles.Contains(b))return;
            if(npc.Brain?.Navigator==null||npc.Brain.Events?.Memory==null||npc.Brain.Senses?.Memory==null)
            {
                if(attempt<20){timer.Once(0.1f,()=>InitializeScientist(b,npc,point,attempt+1));return;}
                PrintError("Scientist brain failed to initialize: "+b.Id+" npc="+npc.net.ID);return;
            }
            if (!RewardFrameBudget.TryTake(Time.frameCount))
            { timer.Once(0.01f,()=>InitializeScientist(b,npc,point,attempt)); return; }
            try
            {
                // Index 1 is the native stationary after-Bradley-death design; it has no Chase.
                if(npc.Brain.InstanceSpecificDesign==null)
                {
                    if(!npc.Brain.LoadAIDesignAtIndex(0))throw new Exception("Scientist AI design unavailable");
                    // ToProto creates an instance copy; never mutate the shared native design cache.
                    var design=npc.Brain.AIDesign.ToProto(0);
                    PrepareScientistDesign(design);
                    npc.Brain.InstanceSpecificDesign=design;
                }
                if(!npc.Brain.LoadAIDesignAtIndex(0))throw new Exception("Scientist instance design unavailable");
                if(!npc.Brain.Navigator.PlaceOnNavMesh(2f))throw new Exception("Scientist navigation placement failed");
                npc.Brain.Navigator.CanPathFindToChaseTargetIfNoMovePoint=true;
                npc.Brain.Events.Memory.Position.Set(point,4);npc.Brain.Events.Memory.Position.Set(point,7);
                var target=FindScientistTarget(b);
                if(target!=null){npc.Brain.Senses.Memory.SetKnown(target,npc,null);npc.Brain.Events.Memory.Entity.Set(target,0);SwitchScientistState(npc,AIState.Chase);}
            }
            catch(Exception ex)
            {
                if(attempt<5){timer.Once(0.5f,()=>InitializeScientist(b,npc,point,attempt+1));return;}
                // One NPC failure must not delete an otherwise healthy wave or replay rewards.
                PrintError("Scientist setup exhausted retries: "+b.Id+" npc="+npc.net.ID+" "+ex);
            }
        }
        private BasePlayer FindScientistTarget(Battle battle)
        {
            var ledger=data;var journal=ledgerJournal;
            foreach(ulong id in Team(battle.Owner))
            {
                var player=BasePlayer.FindByID(id);
                if(!RuntimeContext(ledger,journal)||battle.CleanupPending||!data.Battles.Contains(battle))return null;
                if(player!=null&&player.userID==id&&Fighter(battle,player))return player;
            }
            return null;
        }
        private static void PrepareScientistDesign(ProtoBuf.AIDesign design)
        {
            var idle=design.stateContainers.FirstOrDefault(c=>(AIState)c.state==AIState.Idle);
            if(idle==null)throw new Exception("Scientist design has no safe idle state");
            var retired=new HashSet<int>(design.stateContainers.Where(c=>(AIState)c.state==AIState.KillSelf||(AIState)c.state==AIState.MountAPC).Select(c=>c.id));
            foreach(var c in design.stateContainers)
                if(c.events!=null)foreach(var e in c.events)if(retired.Contains(e.triggerStateContainer))e.triggerStateContainer=idle.id;
            if(retired.Contains(design.defaultStateContainer))design.defaultStateContainer=idle.id;
            design.stateContainers.RemoveAll(c=>retired.Contains(c.id));
        }
        private static void SwitchScientistState(ScientistNPC npc,AIState state)
        {
            var container=npc.Brain.AIDesign?.GetFirstStateContainerOfType(state);
            if(container==null)throw new Exception("Scientist design has no "+state+" state");
            npc.Brain.SwitchToState(state,container.ID);
        }
        private bool UpdateBattleParticipants(Battle battle)
        {
            var ledger=data;var journal=ledgerJournal;var tank=battle.Tank;
            bool target=battle.Phase=="tank"&&tank!=null&&!tank.IsDestroyed,present=false;
            BasePlayer first=null,second=null;float firstDistance=float.MaxValue,secondDistance=float.MaxValue;
            // Native team roster is small and current; no full online-player sort or repeated dependency dispatch per bystander.
            var members=Team(battle.Owner).ToArray();
            foreach(ulong id in members)
            {
                var player=BasePlayer.FindByID(id);
                if(!RuntimeContext(ledger,journal)||battle.CleanupPending||!data.Battles.Contains(battle)||!ReferenceEquals(battle.Tank,tank))return false;
                if(!Real(player)||player.userID!=id||FlatDistance(player.transform.position,battle.Center)>Radius)continue;
                present=true;if(!target)return true;
                bool visible=tank.VisibilityTest(player);
                if(!RuntimeContext(ledger,journal)||battle.CleanupPending||!ReferenceEquals(battle.Tank,tank))return false;
                if(!visible||ReferenceEquals(player,first)||ReferenceEquals(player,second))continue;
                float distance=FlatDistance(player.transform.position,tank.transform.position);
                if(distance<firstDistance){second=first;secondDistance=firstDistance;first=player;firstDistance=distance;}
                else if(distance<secondDistance){second=player;secondDistance=distance;}
            }
            if(target&&RuntimeContext(ledger,journal)&&ReferenceEquals(battle.Tank,tank)&&!battle.CleanupPending)
            {
                tank.targetList.Clear();
                if(first!=null){var info=new BradleyAPC.TargetInfo();info.Setup(first,Time.time);tank.targetList.Add(info);}
                if(second!=null){var info=new BradleyAPC.TargetInfo();info.Setup(second,Time.time);tank.targetList.Add(info);}
            }
            return present;
        }
        private sealed class ScientistLeash
        {public ScientistNPC Npc;public Record Record;public Ledger Ledger;public RecordJournal Journal;public Vector3 Home;}
        private readonly Queue<ScientistLeash> scientistLeashes=new Queue<ScientistLeash>();
        private readonly Dictionary<ScientistNPC,ScientistLeash> scientistLeashIndex=new Dictionary<ScientistNPC,ScientistLeash>();
        private bool leashScheduled,expiryScheduled;
        private int leashFrame=-1,expiryFrame=-1;
        private bool LeashCurrent(ScientistLeash job)
        {return RuntimeContext(job.Ledger,job.Journal)&&healthy&&job.Npc!=null&&!job.Npc.IsDestroyed&&ReferenceEquals(Find(job.Npc),job.Record)&&!job.Record.Dead&&!job.Record.Battle.CleanupPending&&data.Battles.Contains(job.Record.Battle)&&job.Record.Battle.Phase=="scientists"&&job.Npc.OwnerID==job.Record.Owner&&job.Npc.net!=null&&job.Npc.net.ID.Value==job.Record.Id&&job.Record.Home==job.Home;}
        private void QueueScientistLeash(ScientistNPC npc,Record record)
        {
            if(scientistLeashIndex.ContainsKey(npc)||scientistLeashIndex.Count>=512)return;
            var job=new ScientistLeash{Npc=npc,Record=record,Ledger=data,Journal=ledgerJournal,Home=record.Home};
            scientistLeashIndex[npc]=job;scientistLeashes.Enqueue(job);ScheduleLeashes();
        }
        private void ScheduleLeashes()
        {
            if(leashScheduled||unloading||scientistLeashes.Count==0)return;leashScheduled=true;int generation=cleanupGeneration;
            timer.Once(.01f,()=>{if(generation!=cleanupGeneration)return;leashScheduled=false;PumpScientistLeashes();});
        }
        private void PumpScientistLeashes()
        {
            if(unloading||scientistLeashes.Count==0)return;
            if(leashFrame==Time.frameCount||!RewardFrameBudget.TryTake(Time.frameCount)){ScheduleLeashes();return;}
            leashFrame=Time.frameCount;var job=scientistLeashes.Dequeue();
            try
            {
                if(!LeashCurrent(job)||!Ready()||!LeashCurrent(job))return;
                var npc=job.Npc;
                if(npc.Brain?.Navigator==null||FlatDistance(npc.transform.position,job.Record.Battle.Center)<=Radius-5)return;
                npc.Brain.Events.Memory.Position.Set(job.Home,4);npc.Brain.Events.Memory.Position.Set(job.Home,7);
                SwitchScientistState(npc,AIState.MoveToVector3);if(!LeashCurrent(job))return;
                npc.Brain.Navigator.SetDestination(job.Home,BaseNavigator.NavigationSpeed.Normal);
            }
            catch(Exception ex){PrintError("Scientist boundary return failed; next poll retries: "+ex.Message);}
            finally{scientistLeashIndex.Remove(job.Npc);ScheduleLeashes();}
        }
        private void ScheduleExpiry(float delay=.01f)
        {
            if(expiryScheduled||unloading||expirySweep.Count==0)return;expiryScheduled=true;int generation=cleanupGeneration;
            timer.Once(delay,()=>{if(generation!=cleanupGeneration)return;expiryScheduled=false;PumpExpiry();});
        }
        private void PumpExpiry()
        {
            if(unloading||expirySweep.Count==0)return;
            if(expiryFrame==Time.frameCount||!RewardFrameBudget.TryTake(Time.frameCount)){ScheduleExpiry();return;}
            expiryFrame=Time.frameCount;var ledger=data;var journal=ledgerJournal;
            if(!RuntimeContext(ledger,journal))return;
            int remaining=Math.Min(128,expirySweep.Count);var watch=System.Diagnostics.Stopwatch.StartNew();bool killed=false;
            while(remaining-->0&&expirySweep.First!=null)
            {
                var node=expirySweep.First;expirySweep.RemoveFirst();expirySweep.AddLast(node);
                var entity=node.Value;var record=Find(entity);
                if(record==null){if(expiryNodes.TryGetValue(entity,out var stale)){expirySweep.Remove(stale);expiryNodes.Remove(entity);}}
                else if(entity==null||entity.IsDestroyed)ForgetEntity(entity,record);
                else if(record.Expires>0&&record.Expires<=Now)
                {
                    if(entity.OwnerID!=record.Owner||record.Id!=0&&(entity.net==null||entity.net.ID.Value!=record.Id)||entity.children!=null&&entity.children.Count>0)
                    {if(!record.ExpiryWarned){record.ExpiryWarned=true;PrintWarning("Expired effect retained after ownership/child change");}}
                    else
                    {
                        entity.Kill();if(!RuntimeContext(ledger,journal))return;
                        if(entity==null||entity.IsDestroyed)ForgetEntity(entity,record);killed=true;break;
                    }
                }
                if(watch.Elapsed.TotalMilliseconds>=2)break;
            }
            ScheduleExpiry(killed?.01f:.25f);
        }
        private void Tick()
        {
            if(data==null||!RuntimeContext(data,ledgerJournal))return;
            var ledger=data;var journal=ledgerJournal;
            foreach(var b in data.Battles.ToArray())
            {
                if(b.CleanupPending){QueueBattleCleanup(b);continue;}
                if(!Ready()){End(b,true,"保护依赖不可用");continue;}
                if(Now-b.Started>settings.Lifetime){End(b,false,"挑战超过一小时");continue;}
                if(!RuntimeContext(ledger,journal))return;
                bool present=UpdateBattleParticipants(b);if(!RuntimeContext(ledger,journal))return;if(b.CleanupPending||!data.Battles.Contains(b))continue;
                if(present)b.Absent=0;else if(b.Absent==0)b.Absent=Now;
                if(!b.Test&&b.Absent>0&&Now-b.Absent>=settings.Absence){End(b,false,"全队离场超过五分钟");continue;}
                if(b.Phase=="delivery"&&(b.Plane==null||b.Plane.IsDestroyed||Now-b.AirStarted>60)){End(b,true,"运输机未完成投放");continue;}
                if(b.Phase=="descending"&&(b.Tank==null||b.Tank.IsDestroyed)){End(b,true,"空投坦克丢失");continue;}
                if(b.Phase=="tank")
                {
                    if(b.Tank==null||b.Tank.IsDestroyed){End(b,true,"坦克丢失");continue;}
                    MaintainMotion(b);
                }
                if(b.Phase=="scientists")foreach(var id in b.Npcs.ToArray())
                {
                    var npc=BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as ScientistNPC;var record=Find(npc);
                    if(npc==null||npc.IsDestroyed||record==null||record.Dead||!ReferenceEquals(record.Battle,b))continue;
                    if(npc.Brain?.Navigator!=null&&FlatDistance(npc.transform.position,b.Center)>Radius-5)
                    QueueScientistLeash(npc,record);
                }
            }
            SweepExpiredEntities();
        }
        private void SweepExpiredEntities(){ScheduleExpiry();}
        private void RestorePatches()
        {
            if(!initialized||!healthy)return;
            try
            {
                patched=false;harmony?.UnpatchAll(PatchId);harmony=new Harmony(PatchId);
                if(FinalDestination==null||TankTarget==null)throw new Exception("Tank fields missing");
                foreach(string field in new[]{"startPos","endPos","secondsToTake","secondsTaken","dropped"})
                    if(AccessTools.Field(typeof(CargoPlane),field)==null)throw new Exception("Cargo plane field missing: "+field);
                Patch(AccessTools.Method(typeof(CargoPlane),"Update"),nameof(PlanePrefix));
                Patch(AccessTools.Method(typeof(Parachute),"VehicleFixedUpdate"),nameof(CanopyPrefix));
                Patch(AccessTools.Method(typeof(Parachute),"OnCollision"),nameof(CanopyPrefix));
                Patch(AccessTools.Method(typeof(Parachute),"IsValidSAMTarget"),nameof(CanopySamPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC),"FixedUpdate"),nameof(DrivePrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC),"BuildingCheck"),nameof(SuppressPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC),"OnSplinePathTrigger"),nameof(SuppressPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC),"TrySpawnScientists"),nameof(SuppressPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC),"OnAttacked",new[]{typeof(HitInfo)}),nameof(AttackPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC),"Hurt",new[]{typeof(HitInfo)}),nameof(AttackPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC),"OnDied",new[]{typeof(HitInfo)}),nameof(DeathPrefix),nameof(DeathFinalizer));
                Patch(AccessTools.Method(typeof(BradleyAPC),"DoWeapons"),nameof(EmissionPrefix),nameof(EmissionFinalizer));
                Patch(AccessTools.Method(typeof(FlameThrower),"FlameTick"),nameof(FlamePrefix),nameof(EmissionFinalizer));
                Patch(AccessTools.Method(typeof(FireBall),"TryToSpread"),nameof(EmissionPrefix),nameof(EmissionFinalizer));
                Patch(AccessTools.Method(typeof(FlameExplosive),"FlameExplode"),nameof(EmissionPrefix),nameof(EmissionFinalizer));
                Patch(AccessTools.Method(typeof(TimedExplosive),"Explode",new[]{typeof(Vector3)}),nameof(EmissionPrefix),nameof(EmissionFinalizer));
                Patch(AccessTools.PropertyGetter(typeof(NPCPlayer),"CopyInventoryToCorpse"),nameof(InventoryPrefix));
                Patch(AccessTools.PropertyGetter(typeof(NPCPlayer),"KeepCorpseClothingIntact"),nameof(InventoryPrefix));
                Patch(AccessTools.PropertyGetter(typeof(NPCPlayer),"ShouldCorpseTakeChildren"),nameof(InventoryPrefix));
                Patch(AccessTools.Method(typeof(NPCPlayer),"CreateCorpse"),nameof(CorpsePrefix),nameof(CorpseFinalizer));
                Patch(AccessTools.Method(typeof(BaseNavigator),"SetDestination",new[]{typeof(Vector3),typeof(float),typeof(float),typeof(float)}),nameof(NavigationPrefix));
                patched=true;
            }
            catch(Exception ex){patched=false;PrintError("Combat patches failed: "+ex);}
        }
        private void Patch(MethodInfo m,string prefix,string finalizer=null)
        {if(m==null)throw new MissingMethodException(prefix);harmony.Patch(m,new HarmonyMethod(typeof(TankChallenge),prefix),finalizer:finalizer==null?null:new HarmonyMethod(typeof(TankChallenge),finalizer));}
        private static bool SuppressPrefix(BradleyAPC __instance)=>instance?.Find(__instance)==null;
        private static bool AttackPrefix(BradleyAPC __instance,HitInfo __0)=>instance?.Find(__instance)==null||instance.Damage(__instance,__0)==true;
        private static bool DrivePrefix(BradleyAPC __instance)
        {
            var r=instance?.Find(__instance);if(r==null)return true;
            if(!r.Dead&&r.Battle.Phase=="descending"&&instance.Ready())
            {try{instance.Descend(r.Battle);}catch(Exception ex){instance.PrintError(ex.ToString());instance.End(r.Battle,true,"降落控制异常");}return false;}
            if(r.Dead||r.Battle.Phase!="tank"||!instance.Ready()){Brake(__instance);return false;}
            try
            {
                instance.Drive(r.Battle);
                if(__instance==null||__instance.IsDestroyed)return false;
                TankTarget.SetValue(__instance,__instance.targetList.Count>0?__instance.targetList[0].entity as BaseCombatEntity:null);
                __instance.DoWeaponAiming();if(!r.Battle.Test)__instance.DoWeapons();
            }
            catch(Exception ex){instance.PrintError(ex.ToString());instance.End(r.Battle,true,"坦克运行故障");}
            return false;
        }
        private sealed class DeathState { public Record Previous,Current; public bool RewardsBatch; public System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew(); }
        private static bool DeathPrefix(BradleyAPC __instance,out DeathState __state)
        {
            __state=new DeathState{Previous=deathScope};deathScope=null;
            var r=instance?.Find(__instance);if(r==null)return true;
            if(r.Dead||instance.cleaning)return false;
            if(r.Battle.Phase!="tank"){instance.End(r.Battle,true,"落地前坦克异常死亡");return false;}
            r.Dead=true;r.Battle.LastProgressPosition=__instance.transform.position;r.Battle.Phase="settling";
            if(!instance.Save()){r.Battle.Phase="tank";instance.End(r.Battle,true,"死亡结算写入失败");return false;}
            if (!(instance.TankChallengeLoot.Call("BeginNativeRewards") is bool started) || !started)
            { instance.End(r.Battle,true,"奖励登记暂不可用"); return false; }
            deathScope=r;__state.Current=r;__state.RewardsBatch=true;return true;
        }
        private static void DeathFinalizer(DeathState __state,Exception __exception)
        {
            if(__state==null)return;deathScope=__state.Previous;
            if(__state.Current==null||instance==null)return;
            bool committed = !__state.RewardsBatch;
            try { if (__state.RewardsBatch) committed = instance.TankChallengeLoot.Call("EndNativeRewards") is bool ok && ok; }
            catch (Exception ex) { instance.PrintError("Native reward commit failed: " + ex.Message); }
            if (!committed) { instance.End(__state.Current.Battle,false,"奖励归属保存失败，记录待核查"); return; }
            if(__exception!=null){instance.PrintError("Native tank settlement failed; no replay: "+__exception);instance.End(__state.Current.Battle,false,"坦克结算异常，记录待核查");}
            else { instance.Puts($"Tank native reward registration complete: {__state.Clock.Elapsed.TotalMilliseconds:F1} ms."); instance.SettleTank(__state.Current); }
        }
        private static void EmissionPrefix(BaseEntity __instance,out Record __state){__state=emission;emission=instance?.Source(__instance);}
        private static void EmissionFinalizer(Record __state){emission=__state;}
        private static bool FlamePrefix(FlameThrower __instance,out Record __state)
        {
            __state=emission;emission=instance?.Find(__instance.GetOwnerPlayer());
            if(emission==null)return true;
            if(!instance.Ready()||emission.Battle.Test||emission.Dead){__instance.SetFlameState(false);return false;}return true;
        }
        private static bool InventoryPrefix(NPCPlayer __instance,ref bool __result)
        {if(instance?.Find(__instance)==null)return true;__result=false;return false;}
        private static void CorpsePrefix(NPCPlayer __instance,out Record __state)
        {__state=corpseScope;corpseScope=instance?.Find(__instance);}
        private static void CorpseFinalizer(Record __state)
        {
            if(corpseScope!=null&&instance!=null)
            {foreach(var e in instance.nativeRewards.Where(e=>e is NPCPlayerCorpse).ToArray()){instance.TankChallengeLoot.Call("FinishNative",e);instance.nativeRewards.Remove(e);}}
            corpseScope=__state;
        }
        private static void NavigationPrefix(BaseNavigator __instance,ref Vector3 __0)
        {var npc=__instance.GetComponent<ScientistNPC>();var r=instance?.Find(npc);if(r!=null&&FlatDistance(__0,r.Battle.Center)>Radius-5)__0=r.Home;}
        private void OnPluginLoaded(Plugin p){if(p.Name=="TankChallengeLoot")verifiedLootPlugin=null;if(p.Name=="TruePVE"||p.Name=="TankChallengeLoot")NextTick(RestorePatches);}
        private void OnPluginUnloaded(Plugin p)
        {if(p==TruePVE||p==TankChallengeLoot||p==PreventLooting||p==BetterLoot)foreach(var b in data?.Battles.ToArray()??new Battle[0])End(b,true,"依赖插件卸载");}
        private void Unload()
        {
            if(stopping)return;stopping=true;CancelTankGeometry();
            var ledger=data;var journal=ledgerJournal;
            try
            {
                if(data!=null&&RuntimeContext(ledger,journal))
                {
                    foreach(ulong signal in pendingLocations.Values.ToArray())
                    {
                        if(!RuntimeContext(ledger,journal))break;
                        string key="signal-"+signal;if(!data.Refunds.ContainsKey(key))continue;
                        CheckpointRefund(key);if(RuntimeContext(ledger,journal))Deliver(key);
                    }
                    foreach(var battle in data.Battles.ToArray())
                    {if(!RuntimeContext(ledger,journal))break;End(battle,true,"插件卸载");}
                    // Unload cannot leave financial callbacks owned by this instance. Preserve the original native-bank boundary.
                    foreach(var battle in data.Battles.ToArray())
                        if(RuntimeContext(ledger,journal)&&!battle.Test&&data.Refunds.ContainsKey("battle-"+battle.Id))
                        {CheckpointRefund("battle-"+battle.Id);if(RuntimeContext(ledger,journal))Deliver("battle-"+battle.Id);}
                    if(healthy&&RuntimeContext(ledger,journal))Save(force:true);
                }
            }
            finally
            {
                if(adminLocationJob!=null)FinishAdminLocation(adminLocationJob);
                unloading=true;cleanupGeneration++;cleanupScheduled=false;cleanupQueue.Clear();cleanupPlans.Clear();refundScheduled=false;refundQueue.Clear();queuedRefunds.Clear();pendingLocations.Clear();leashScheduled=false;expiryScheduled=false;scientistLeashes.Clear();scientistLeashIndex.Clear();
                if(ReferenceEquals(instance,this)){if(RuntimeGenerationCurrent())harmony?.UnpatchAll(PatchId);instance=null;}
                if(RuntimeGenerationCurrent())runtimeSlot[0]=unchecked(runtimeSlot[0]+1);
            }
        }
        private void CleanupTestRewards(Battle b)
        {foreach(var id in b.Rewards){var e=BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity;if(e!=null&&(e.OwnerID>>48)==0x7A11)e.Kill();}TankChallengeLoot?.Call("CleanupTestRewards");}
        [ConsoleCommand("tankchallenge.assets")]
        private void Assets(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&arg.Connection.authLevel<2)return;
            if(arg.GetString(0)=="loot")
            {
                arg.ReplyWith(JsonConvert.SerializeObject(BaseNetworkable.serverEntities.OfType<BaseEntity>().Where(e=>(e.OwnerID>>48)==0x7A11&&(e is NPCPlayerCorpse||e is DroppedItemContainer)).Select(e=>new{kind=e.ShortPrefabName,position=e.transform.position.ToString(),items=e is NPCPlayerCorpse corpse?corpse.containers?.Select(c=>new{capacity=c.capacity,count=c.itemList.Count,items=c.itemList.Select(i=>i.info.shortname).ToArray()}).ToArray():null,bagItems=(e as DroppedItemContainer)?.inventory?.itemList.Count}).ToArray()));return;
            }
            if(arg.GetString(0)=="ai")
            {foreach(var name in new[]{"scientist.bradleyapc","scientist.stationary.bradleyapc","scientist.roam"})arg.ReplyWith(name+": "+JsonConvert.SerializeObject(AIDesigns.GetByNameOrInstance(name,null).stateContainers.Select(c=>new{id=c.id,state=((AIState)c.state).ToString(),input=c.inputMemorySlot,events=c.events.Select(e=>new{type=((AIEventType)e.eventType).ToString(),to=e.triggerStateContainer}).ToArray()})));return;}
            arg.ReplyWith(string.Join("\n",GameManifest.Current.entities.Where(p=>p.Contains("parachute")||p.Contains("cargo_plane"))));
        }
        private sealed class AdminLocationJob
        {
            public ConsoleSystem.Arg Arg;public string Tier;public bool Slope,Concurrent;public IEnumerator<Vector3> Source;public object Terrain;public Ledger Ledger;public RecordJournal Journal;
            public int Seen,Index;public readonly List<Vector3> Samples=new List<Vector3>(40);
        }
        private AdminLocationJob adminLocationJob;
        private ulong adminSignalSequence;
        private bool AdminLocationCurrent(AdminLocationJob job)
        {return ReferenceEquals(adminLocationJob,job)&&RuntimeContext(job.Ledger,job.Journal)&&Ready()&&RuntimeContext(job.Ledger,job.Journal)&&ReferenceEquals(job.Terrain,TerrainMeta.Path)&&(job.Arg.Connection==null||job.Arg.Connection.authLevel>=2);}
        private void BeginAdminLocation(ConsoleSystem.Arg arg,string tier,IEnumerable<Vector3> points,bool slope,bool concurrent)
        {
            if(adminLocationJob!=null){arg.ReplyWith("Isolated location search already pending");return;}
            var job=new AdminLocationJob{Arg=arg,Tier=tier,Slope=slope,Concurrent=concurrent,Source=points.GetEnumerator(),Terrain=TerrainMeta.Path,Ledger=data,Journal=ledgerJournal};
            adminLocationJob=job;timer.Once(.01f,()=>ContinueAdminLocation(job));
        }
        private void FinishAdminLocation(AdminLocationJob job)
        {job.Source?.Dispose();job.Source=null;if(ReferenceEquals(adminLocationJob,job))adminLocationJob=null;}
        private void ContinueAdminLocation(AdminLocationJob job)
        {
            if(!AdminLocationCurrent(job)){FinishAdminLocation(job);return;}
            if(!RewardFrameBudget.TryTake(Time.frameCount)){timer.Once(.01f,()=>ContinueAdminLocation(job));return;}
            if(job.Source!=null)
            {
                var watch=System.Diagnostics.Stopwatch.StartNew();int remaining=128;bool ended=false;
                while(remaining-->0)
                {
                    if(!job.Source.MoveNext()){ended=true;break;}
                    if(++job.Seen>1000000){job.Arg.ReplyWith("Road sample bound exceeded");FinishAdminLocation(job);return;}
                    var point=job.Source.Current;
                    if(job.Samples.Count<40)job.Samples.Add(point);
                    else{int replace=UnityEngine.Random.Range(0,job.Seen);if(replace<40)job.Samples[replace]=point;}
                    if(watch.Elapsed.TotalMilliseconds>=2)break;
                }
                if(ended){job.Source.Dispose();job.Source=null;}
                timer.Once(.01f,()=>ContinueAdminLocation(job));return;
            }
            if(job.Index>=job.Samples.Count){job.Arg.ReplyWith("No isolated traversable location found");FinishAdminLocation(job);return;}
            var center=job.Samples[job.Index++];
            if(BasePlayer.activePlayerList.Any(p=>!p.IsNpc&&FlatDistance(p.transform.position,center)<350)||data.Battles.Any(b=>FlatDistance(b.Center,center)<300))
            {timer.Once(.01f,()=>ContinueAdminLocation(job));return;}
            ulong signal=ulong.MaxValue-(++adminSignalSequence);
            bool accepted=QueueTankLocation(signal,center,(found,start,route)=>
            {
                if(!AdminLocationCurrent(job)){FinishAdminLocation(job);return;}
                if(!found||data.Battles.Count>=settings.MaxActive||!job.Concurrent&&data.Battles.Any(b=>b.Test)||BasePlayer.activePlayerList.Any(p=>!p.IsNpc&&FlatDistance(p.transform.position,center)<350)||data.Battles.Any(b=>FlatDistance(b.Center,center)<300))
                {timer.Once(.01f,()=>ContinueAdminLocation(job));return;}
                var battle=new Battle{Id=Guid.NewGuid().ToString("N"),Tier=job.Tier,Test=true,Owner=1,Looters=new List<ulong>{1},Center=center,Started=Now,
                    Token=0x7A12000000000000UL|(BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(),0)&0x0000FFFFFFFFFFFFUL)};
                data.Battles.Add(battle);
                try
                {
                    StartDelivery(battle,start,route);if(!AdminLocationCurrent(job))return;
                    if(!Save())throw new Exception("Cannot persist isolated test");
                    job.Arg.ReplyWith("Isolated airdrop started: "+job.Tier+" at "+start);
                }
                catch(Exception ex){if(RuntimeContext(job.Ledger,job.Journal))End(battle,false,"测试生成失败");job.Arg.ReplyWith(ex.ToString());}
                finally{FinishAdminLocation(job);}
            },job.Slope);
            if(!accepted){job.Index--;timer.Once(.01f,()=>ContinueAdminLocation(job));}
        }
        [ConsoleCommand("tankchallenge.test")]
        private void Test(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&arg.Connection.authLevel<2)return;
            string mode=arg.GetString(0,"status");
            if(mode=="cleanupall"){foreach(var test in data.Battles.Where(x=>x.Test).ToArray())End(test,false,"并发测试结束");arg.ReplyWith("All test battles cleared");return;}
            if(mode=="all"){arg.ReplyWith(JsonConvert.SerializeObject(data.Battles.Where(x=>x.Test).Select(x=>new{tier=x.Tier,phase=x.Phase,position=x.Tank!=null&&!x.Tank.IsDestroyed?x.Tank.transform.position.ToString():"dead",replans=x.Replans,blocked=x.Blocked,yaw=x.Tank!=null&&!x.Tank.IsDestroyed?x.Tank.transform.eulerAngles.y:0,groundFailure=x.MotionFailure,recoveries=x.Recoveries,recovering=x.RecoveryUntil>0,speed=x.Tank!=null&&!x.Tank.IsDestroyed?x.Tank.myRigidBody.linearVelocity.magnitude:0,throttle=x.Tank!=null&&!x.Tank.IsDestroyed?x.Tank.throttle:0,turning=x.Tank!=null&&!x.Tank.IsDestroyed?x.Tank.turning:0,idle=Time.realtimeSinceStartup-x.LastProgress,hp=x.Tank!=null&&!x.Tank.IsDestroyed?x.Tank.Health():0})));return;}
            var b=data?.Battles.FirstOrDefault(x=>x.Test&&(mode!="status"||arg.GetString(1,"")==""||x.Tier==arg.GetString(1)));
            if(mode=="auto")
            {
                string tier=arg.GetString(1,"easy");
                if(!Ready()||(b!=null&&arg.GetString(2)!="concurrent")||data.Battles.Count>=settings.MaxActive||!Tiers.ContainsKey(tier)){arg.ReplyWith("Test unavailable or already active");return;}
                var roads=AccessTools.Field(typeof(TerrainPath),"MainRoads")?.GetValue(TerrainMeta.Path) as List<PathList>;
                if(roads==null){arg.ReplyWith("Road metadata unavailable");return;}
                BeginAdminLocation(arg,tier,roads.SelectMany(r=>r.Path.Points).Where((point,index)=>index%12==0),arg.GetString(3)=="slope",arg.GetString(2)=="concurrent");return;
            }
            if(b==null){arg.ReplyWith("No isolated test");return;}
            if(mode=="target")
            {
                var target=BasePlayer.activePlayerList.FirstOrDefault(p=>Real(p));
                if(target==null){arg.ReplyWith("A connected player is required for the AI target branch test");return;}
                int tested=0;
                foreach(var npc in entities.Where(x=>x.Value.Battle==b&&x.Value.Kind=="npc"&&x.Key!=null&&!x.Key.IsDestroyed).Select(x=>(ScientistNPC)x.Key).ToArray())
                {
                    npc.Brain.Senses.Memory.SetKnown(target,npc,null);npc.Brain.Events.Memory.Entity.Set(target,0);
                    SwitchScientistState(npc,AIState.Chase);tested++;
                    npc.Brain.Events.Memory.Entity.Set(null,0);npc.Brain.Events.Memory.Position.Set(npc.transform.position,4);npc.Brain.Events.Memory.Position.Set(npc.transform.position,7);
                    SwitchScientistState(npc,AIState.MoveToVector3);
                }
                arg.ReplyWith("Actual player memory + dynamic Chase and return states passed: "+tested);return;
            }
            if(mode=="kill") {if(b.Phase!="tank"){arg.ReplyWith("Wait until landing and combat phase");return;}if(b.Tank!=null&&!b.Tank.IsDestroyed)b.Tank.Die(new HitInfo());arg.ReplyWith("Native tank death invoked");return;}
            if(mode=="park") {b.Test=false;End(b,false,"隔离测试战斗结束，保留测试奖励验证持久化");arg.ReplyWith("Battle released; use tankloot.test cleanup after retention tests");return;}
            if(mode=="bag") {foreach(var id in b.Rewards.ToArray()){var c=BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as NPCPlayerCorpse;if(c!=null){c.DropItems();c.Kill();}}arg.ReplyWith("Native corpse-to-bag path invoked");return;}
            if(mode=="npcloot")
            {
                arg.ReplyWith(JsonConvert.SerializeObject(entities.Where(x=>x.Value.Battle==b&&x.Value.Kind=="npc"&&x.Key!=null&&!x.Key.IsDestroyed).Select(x=>(ScientistNPC)x.Key).Select(n=>new{hp=n.MaxHealth(),loadout=n.GetLoadoutName(),slots=n.LootSpawnSlots.Select(slot=>new{count=slot.numberToSpawn,chance=slot.probability,loadout=slot.onlyWithLoadoutNamed,definition=slot.definition.name}).ToArray()}).ToArray()));return;
            }
            if(mode=="killnpc") {var npc=entities.FirstOrDefault(x=>x.Value.Battle==b&&x.Value.Kind=="npc"&&!x.Value.Dead&&(arg.GetString(1)==""||((ScientistNPC)x.Key).MaxHealth()==(arg.GetString(1)=="heavy"?300:150))).Key as ScientistNPC;if(npc!=null)npc.Die(new HitInfo());arg.ReplyWith("One native scientist death invoked");return;}
            if(mode=="cleanup"){End(b,false,"隔离测试结束");arg.ReplyWith("Test enemies and exact test rewards removed");return;}
            var npcs=entities.Where(x=>x.Value.Battle==b&&x.Value.Kind=="npc"&&x.Key!=null&&!x.Key.IsDestroyed).Select(x=>(ScientistNPC)x.Key).ToArray();
            var rewards=b.Rewards.Select(id=>BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity).Where(e=>e!=null).ToArray();
            arg.ReplyWith(JsonConvert.SerializeObject(new {phase=b.Phase,tier=b.Tier,tankHP=b.Tank!=null&&!b.Tank.IsDestroyed?b.Tank.Health():0,
                groundFailure=b.MotionFailure,position=b.Tank!=null&&!b.Tank.IsDestroyed?b.Tank.transform.position.ToString():"dead",replans=b.Replans,npcs=npcs.Length,
                motion=b.Tank!=null&&!b.Tank.IsDestroyed? new {blocked=b.Blocked,throttle=b.Tank.throttle,turning=b.Tank.turning,brake=b.Tank.brake,index=b.Tank.currentPathIndex,recoveries=b.Recoveries,reversing=b.RecoveryUntil>0,path=b.Tank.currentPath.Select(p=>p.ToString()).ToArray(),velocity=b.Tank.myRigidBody.linearVelocity.ToString(),wheels=b.Tank.GetComponentsInChildren<WheelCollider>().Select(w=>new {enabled=w.enabled,grounded=w.isGrounded,torque=w.motorTorque,brake=w.brakeTorque}).ToArray()}:null,
                canopies=entities.Count(x=>x.Value.Battle==b&&x.Value.Kind=="canopy"&&x.Key!=null&&!x.Key.IsDestroyed),normal=npcs.Count(n=>n.MaxHealth()==150),heavy=npcs.Count(n=>n.MaxHealth()==300),
                ai=npcs.Select(n=>new{state=n.Brain?.CurrentState?.StateType.ToString(),design=n.Brain?.AIDesign?.Description}).ToArray(),weapons=npcs.Select(n=>n.inventory.containerBelt.itemList.FirstOrDefault()?.info.shortname).ToArray(),
                navigatorReady=npcs.Count(n=>n.Brain?.Navigator?.Agent!=null),
                corpses=rewards.OfType<NPCPlayerCorpse>().Count(),corpseItems=rewards.OfType<NPCPlayerCorpse>().SelectMany(c=>c.containers??new ItemContainer[0]).SelectMany(c=>c.itemList).Select(item=>item.info.shortname).ToArray(),
                issuedLeaks=rewards.OfType<NPCPlayerCorpse>().SelectMany(c=>c.containers??new ItemContainer[0]).SelectMany(c=>c.itemList).Count(item=>b.Issued.Contains(item.uid.Value)),
                crates=rewards.OfType<LootContainer>().Count(),locked=rewards.OfType<LockedByEntCrate>().Count(c=>c.lockingEnt!=null),
                items=rewards.OfType<LootContainer>().Sum(c=>c.inventory?.itemList.Count??0),debris=rewards.OfType<HelicopterDebris>().Count()}));
        }
        [ConsoleCommand("tankchallenge.maintenance")]
        private void Maintenance(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&arg.Connection.authLevel<2)return;
            if(arg.Args==null||arg.Args.Length!=1){arg.ReplyWith("Use tankchallenge.maintenance true|false");return;}
            if(!bool.TryParse(arg.GetString(0),out bool paused)){arg.ReplyWith("Expected true or false");return;}
            settings.Enabled=!paused;Config.WriteObject(settings,true);
            arg.ReplyWith("Player tank signals enabled="+settings.Enabled);
        }
        [ConsoleCommand("tankchallenge.status")]
        private void Status(ConsoleSystem.Arg arg)
        {if(arg.Connection!=null&&arg.Connection.authLevel<2)return;arg.ReplyWith($"TankChallenge 1.1.7 ready={Ready()} enabled={settings.Enabled} active={data?.Battles.Count??0} settling={tankSettlements.Count} deploying={scientistDeployments.Count} pendingRefunds={refundOwners.Count} reviewRefunds={reviewRefundOwners.Count} ownedEntities={entities.Count} cleanup={cleanupPlans.Count} pendingLocations={pendingLocations.Count} leashes={scientistLeashIndex.Count} expiry={expirySweep.Count}");}

// BEGIN SHARED REWARD FRAME BUDGET (generated; edit src/shared/RewardFrameBudget.cs)
// Main-thread-only slot shared by independently compiled challenge plugins.
// Only primitive data is shared, so plugin reloads cannot retain old game/plugin objects.
private static class RewardFrameBudget
{
    private const int Ordinary = 0, HeliReward = 1, LastGranted = 2;
    private const uint WaitLeaseFrames = 8;
    private static int[] slot;
    private static long[] turns;

    public static bool TryTake(int frame) => TryTake(frame, Ordinary);
    public static bool TryTakeHeliReward(int frame) => TryTake(frame, HeliReward);

    public static void CancelHeliRewardWait()
    {
        if (turns != null) turns[HeliReward] = -1;
    }

    private static bool TryTake(int frame, int lane)
    {
        if (slot == null)
        {
            // Keep the original slot during rolling upgrades so old consumers
            // still share the same one-grant-per-frame ceiling.
            const string key = "owalabuy.rustserver.reward-frame-budget.v1";
            slot = System.AppDomain.CurrentDomain.GetData(key) as int[];
            if (slot == null || slot.Length != 1)
            {
                slot = new[] { int.MinValue };
                System.AppDomain.CurrentDomain.SetData(key, slot);
            }
        }
        if (turns == null)
        {
            const string key = "owalabuy.rustserver.reward-frame-turns.v1";
            turns = System.AppDomain.CurrentDomain.GetData(key) as long[];
            if (turns == null)
            {
                turns = new long[] { -1, -1, -1 };
                System.AppDomain.CurrentDomain.SetData(key, turns);
            }
        }
        long otherWait = turns[1 - lane];
        bool otherWaiting = otherWait >= 0 && unchecked((uint)(frame - (int)otherWait)) <= WaitLeaseFrames;
        // A denied group gets the next turn after the previous winner. A short
        // lease releases the turn if its queue stops calling back.
        if (slot[0] == frame || (turns[LastGranted] == lane && otherWaiting))
        {
            turns[lane] = unchecked((uint)frame);
            return false;
        }
        slot[0] = frame;
        turns[LastGranted] = lane;
        turns[lane] = -1;
        return true;
    }
}
// END SHARED REWARD FRAME BUDGET
// BEGIN LOCAL RECORD JOURNAL (generated; edit src/shared/RecordJournal.cs)
// Independently implemented local record journal. Embedded by tools/sync-record-journal.py.
// Only plain record values cross this boundary; no game objects or background threads.
private sealed class RecordJournal
{
    private const int MaximumRecordBytes = 1024 * 1024;
    private const long MaximumJournalBytes = 64L * 1024 * 1024;
    private readonly string path, scope;
    private bool dirty, faulted, incompleteTail;
    public long Sequence { get; private set; }
    public long Bytes { get; private set; }
    private sealed class Frame
    {
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public int Version = 1;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public string Scope;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public long Sequence;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken> Values;
    }
    // Keep encoded decimal digits without sacrificing very small/large game floats.
    // The default JToken reader also interprets ISO-looking player/item names as dates.
    private sealed class RecordReader : Newtonsoft.Json.JsonTextReader
    {
        private readonly string json;
        private int line = 1, lineStart;
        public RecordReader(string value) : base(new System.IO.StringReader(value))
        { json = value; DateParseHandling = Newtonsoft.Json.DateParseHandling.None; CloseInput = true; }
        private static bool NumberCharacter(char value)
        { return value >= '0' && value <= '9' || value == '+' || value == '-' || value == '.' || value == 'e' || value == 'E'; }
        public override bool Read()
        {
            bool result = base.Read();
            if (!result || TokenType != Newtonsoft.Json.JsonToken.Float || !(Value is double)) return result;
            while (line < LineNumber && lineStart < json.Length)
            {
                while (lineStart < json.Length && json[lineStart] != '\r' && json[lineStart] != '\n') lineStart++;
                if (lineStart < json.Length && json[lineStart++] == '\r' && lineStart < json.Length && json[lineStart] == '\n') lineStart++;
                line++;
            }
            int end = lineStart + LinePosition, start = end;
            if (end > json.Length) return result;
            while (start > lineStart && NumberCharacter(json[start - 1])) start--;
            if (start < end && decimal.TryParse(json.Substring(start, end - start), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out decimal exact) && exact != 0 && (double)exact == (double)Value)
                SetToken(Newtonsoft.Json.JsonToken.Float, exact, false);
            return result;
        }
    }
    public RecordJournal(string file, string identity, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply)
    {
        if (string.IsNullOrEmpty(identity) || checkpoint < 0) throw new System.IO.InvalidDataException("Invalid journal identity/checkpoint.");
        path = file; scope = identity; Sequence = checkpoint;
        if (!System.IO.File.Exists(path)) return;
        using (var stream = System.IO.File.OpenRead(path))
        using (var reader = new System.IO.BinaryReader(stream))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            Bytes = stream.Length;
            if (Bytes > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal size limit exceeded.");
            dirty = Bytes > 0;
            while (stream.Position < stream.Length)
            {
                // Only an incomplete last frame may be a torn append. Complete corruption fails closed.
                if (stream.Length - stream.Position < 8) { incompleteTail = true; break; }
                int length = reader.ReadInt32(), complement = reader.ReadInt32();
                if (length < 1 || length > MaximumRecordBytes || complement != ~length) throw new System.IO.InvalidDataException("Invalid journal length.");
                if (stream.Length - stream.Position < length + 32) { incompleteTail = true; break; }
                byte[] payload = reader.ReadBytes(length), checksum = reader.ReadBytes(32), actual = hash.ComputeHash(payload);
                for (int i = 0; i < actual.Length; i++) if (actual[i] != checksum[i]) throw new System.IO.InvalidDataException("Journal checksum mismatch.");
                Frame frame;
                using (var json = new RecordReader(System.Text.Encoding.UTF8.GetString(payload)))
                    frame = Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings
                    { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Frame>(json);
                if (frame == null || frame.Version != 1 || string.IsNullOrEmpty(frame.Scope) || frame.Sequence < 1 ||
                    frame.Values == null || frame.Values.Count < 1 || frame.Values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal frame.");
                foreach (var entry in frame.Values) if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Invalid journal key.");
                if (frame.Scope != scope || frame.Sequence <= checkpoint) continue;
                if (Sequence == long.MaxValue || frame.Sequence != Sequence + 1) throw new System.IO.InvalidDataException("Journal sequence gap.");
                foreach (var entry in frame.Values) apply(entry.Key, entry.Value);
                Sequence = frame.Sequence;
            }
        }
    }
    public void Append(string key, object value)
    { Append(new System.Collections.Generic.Dictionary<string, object> { [key] = value }); }
    public void Append(System.Collections.Generic.Dictionary<string, object> values)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; reload required.");
        if (incompleteTail) throw new System.IO.IOException("Checkpoint incomplete journal tail before appending.");
        try
        {
            if (values == null || values.Count < 1 || values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal batch.");
            var frame = new Frame { Scope = scope, Sequence = checked(Sequence + 1), Values = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken>() };
            foreach (var entry in values)
            {
                if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Empty journal key.");
                frame.Values.Add(entry.Key, entry.Value == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : Newtonsoft.Json.Linq.JToken.FromObject(entry.Value));
            }
            byte[] payload = System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(frame, Newtonsoft.Json.Formatting.None));
            if (payload.Length > MaximumRecordBytes || Bytes + payload.Length + 40 > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal capacity exceeded; checkpoint required.");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Append, System.IO.FileAccess.Write, System.IO.FileShare.Read))
            using (var writer = new System.IO.BinaryWriter(stream))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                writer.Write(payload.Length); writer.Write(~payload.Length); writer.Write(payload); writer.Write(hash.ComputeHash(payload));
                writer.Flush(); stream.Flush(true);
            }
            Bytes += payload.Length + 40; Sequence = frame.Sequence; dirty = true;
        }
        catch { faulted = true; throw; }
    }
    public void Checkpoint(System.Action<long> writeSnapshot, bool force = false)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; uncertain writes cannot be checkpointed.");
        if (!dirty && !force) return;
        try
        {
            // Snapshot atomically commits Sequence before truncation. Retained old frames cannot regress it.
            writeSnapshot(Sequence);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.Read)) stream.Flush(true);
            Bytes = 0; dirty = false; incompleteTail = false;
        }
        catch { faulted = true; throw; }
    }
}
// END LOCAL RECORD JOURNAL
    }
}
