using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;
using UnityEngine.AI;
using Rust.Ai.Gen2;

namespace Oxide.Plugins
{
    [Info("TankChallenge", "OWALabuy", "1.1.6")]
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
        private int groundMask, obstacleMask, navigationObstacleMask, geometryBudget;
        private readonly Collider[] overlaps = new Collider[64];
        private readonly RaycastHit[] groundHits = new RaycastHit[64];
        private string groundFailure;
        private readonly Dictionary<BaseEntity, Record> entities = new Dictionary<BaseEntity, Record>();
        private static Record emission, deathScope, corpseScope;
        private readonly HashSet<ulong> queuedSignals = new HashSet<ulong>();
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
            public bool Test, ConsumptionCommitted;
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
        }
        private sealed class Refund { public ulong Owner, ItemUid, OriginalItem; public int OriginalAmount; public string Tier; public bool Delivered, ConsumptionCommitted; }
        private sealed class Preparation { public ulong Owner, ItemUid, SignalId; public int Amount; public string Tier; }
        private sealed class Ledger
        {
            public string Wipe;
            public bool CooldownReduced20260929;
            public List<Battle> Battles = new List<Battle>();
            public Dictionary<string, Refund> Refunds = new Dictionary<string, Refund>();
            public Dictionary<ulong, Dictionary<string,double>> Cooldowns = new Dictionary<ulong, Dictionary<string,double>>();
            public Dictionary<ulong,Preparation> Preparations = new Dictionary<ulong,Preparation>();
            public Dictionary<ulong,double> Signals = new Dictionary<ulong,double>();
        }
        private sealed class Record { public Battle Battle; public string Kind; public ulong Id; public double Expires; public bool Dead; public Vector3 Home; }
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
        private void Init() { instance = this; }
        private bool Ready() => healthy && patched && initialized && TruePVE != null && TruePVE.IsLoaded &&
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
        private bool Save()
        {
            try
            {
                string temp=DataPath+".new";
                using(var file=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(file)) {writer.Write(JsonConvert.SerializeObject(data));writer.Flush();file.Flush(true);}
                if(File.Exists(DataPath))File.Replace(temp,DataPath,null);else File.Move(temp,DataPath);
                return true;
            }
            catch(Exception ex) {healthy=false;PrintError("Ledger write failed; new activity closed: "+ex.Message);return false;}
        }
        private void OnServerInitialized()
        {
            groundMask=LayerMask.GetMask("Terrain","World","Construction");
            obstacleMask=LayerMask.GetMask("World","Construction","Deployed","Vehicle World","Player (Server)","AI","Tree");
            // Moving actors are not permanent terrain. Keep native collisions and
            // scoped damage protection; NPC placement still uses the full mask.
            navigationObstacleMask=obstacleMask & ~LayerMask.GetMask("Player (Server)","AI");
            try
            {
                data=File.Exists(DataPath)?JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(DataPath)):new Ledger();
                if(data==null||data.Battles==null||data.Refunds==null||data.Cooldowns==null||data.Signals==null)throw new Exception("Invalid ledger");
                string wipe=SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("O");
                if(data.Wipe!=null&&data.Wipe!=wipe) data=new Ledger();
                data.Wipe=wipe;healthy=true;initialized=true;
                if(!data.CooldownReduced20260929 && settings.Cooldown==900)
                {
                    foreach(var tiers in data.Cooldowns.Values)
                        foreach(var key in tiers.Keys.ToArray()) tiers[key]-=2700;
                    foreach(var battle in data.Battles) battle.CooldownUntil-=2700;
                    data.CooldownReduced20260929=true;
                    if(!Save())return;
                }
                RestorePatches();
                foreach(var ticket in data.Preparations.Values.ToArray())
                    if(!OriginalRestored(ticket.Owner,ticket.ItemUid,ticket.Amount))data.Refunds["prepare-"+ticket.Owner+"-"+ticket.ItemUid]=new Refund{Owner=ticket.Owner,Tier=ticket.Tier,OriginalItem=ticket.ItemUid,OriginalAmount=ticket.Amount};
                data.Preparations.Clear();
                foreach(var refund in data.Refunds.Values.Where(r=>!r.Delivered&&!r.ConsumptionCommitted))
                    if(OriginalRestored(refund.Owner,refund.OriginalItem,refund.OriginalAmount))refund.Delivered=true;
                foreach(var b in data.Battles.ToArray())
                {
                    // Recover identities before cleanup; never replay deaths or scientist waves.
                    foreach(var e in BaseNetworkable.serverEntities.OfType<BaseEntity>().Where(e=>e.OwnerID==b.Token).ToArray())
                        entities[e]=new Record{Battle=b,Kind=e is BradleyAPC?"tank":"npc",Id=e.net.ID.Value};
                    if(Rules.Refundable(b.Phase,true,false))
                        if(!b.ConsumptionCommitted&&OriginalRestored(b.Owner,b.OriginalItem,b.OriginalAmount))
                        {if(data.Cooldowns.TryGetValue(b.Owner,out var cd)&&cd.TryGetValue(b.Tier,out var until)&&until==b.CooldownUntil)cd.Remove(b.Tier);b.Phase="rolledback";}
                    End(b,true,"服务器/插件重载");
                }
                // A previous server snapshot can still contain an enemy already retired in the plugin ledger.
                foreach(var orphan in BaseNetworkable.serverEntities.OfType<BaseEntity>().Where(e=>(e.OwnerID>>48)==0x7A12).ToArray())orphan.Kill();
                Save(); timer.Every(1f,Tick);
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
        private bool Fighter(Battle b,BasePlayer p)=>Ready()&&b!=null&&data.Battles.Contains(b)&&Real(p)&&Member(b,p.userID)&&FlatDistance(p.transform.position,b.Center)<=Radius;
        private Record Find(BaseEntity e) => !ReferenceEquals(e,null)&&entities.TryGetValue(e,out var r)?r:null;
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
        private bool ReserveSignal(BasePlayer player,Item item)
        {
            if(!Ready()||!settings.Enabled||player==null||item==null||data.Preparations.ContainsKey(player.userID)||SaveRestore.IsSaving)return false;
            string tier=Tiers.FirstOrDefault(x=>x.Value.Skin==item.skin).Key;if(tier==null)return false;
            var ticket=new Preparation{Owner=player.userID,ItemUid=item.uid.Value,Amount=item.amount,Tier=tier};
            data.Preparations[player.userID]=ticket;
            if(!Save())return false;
            NextTick(()=>{if(data.Preparations.TryGetValue(player.userID,out var current)&&ReferenceEquals(current,ticket)&&ticket.SignalId==0){data.Preparations.Remove(player.userID);Save();}});
            return true;
        }
        private bool IsReservedItem(Item item)=>item!=null&&data!=null&&data.Preparations.Values.Any(p=>p.ItemUid==item.uid.Value);
        private bool IsRewardReady()=>Ready()&&settings.Enabled;
        private void OnExplosiveThrown(BasePlayer p,BaseEntity e)=>HandleSignal(p,e);
        private void OnExplosiveDropped(BasePlayer p,BaseEntity e)=>HandleSignal(p,e);
        private void HandleSignal(BasePlayer player,BaseEntity entity)
        {
            var signal=entity as SupplySignal;
            if(signal==null||signal.IsDestroyed||signal.net==null||player==null||!Tiers.Values.Any(t=>t.Skin==signal.skinID))return;
            signal.CancelInvoke();
            if(data?.Preparations.TryGetValue(player.userID,out var ticket)==true){ticket.SignalId=signal.net.ID.Value;Save();}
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
            signal.CancelInvoke(); // Never permit an airdrop, including a failed initialization.
            if(data==null){signal.Kill();PrintError("Recognized tank signal while ledger unavailable; administrator review required.");return;}
            ulong sid=signal.net.ID.Value;if(data.Signals.ContainsKey(sid)){if(!signal.IsDestroyed)signal.Kill();return;}
            data.Signals[sid]=Now;
            string refund="signal-"+sid;
            data.Preparations.TryGetValue(player.userID,out var preparation);
            var credit=new Refund{Owner=player.userID,Tier=key,OriginalItem=preparation?.ItemUid??0,OriginalAmount=preparation?.Amount??0};
            data.Refunds[refund]=credit;data.Preparations.Remove(player.userID);
            if(!Save()){signal.Kill();player.ChatMessage("召唤未能完成，请联系管理员核对退烟，勿重复投烟。");return;}
            signal.Kill();
            string reason=Reject(player,key);
            if(reason!=null){CheckpointRefund(refund);Deliver(refund);player.ChatMessage("召唤失败："+reason+"。坦克烟已退还或保存在 /tank refund 待领取。");return;}
            if(!TryLocation(player.transform.position,out var start,out var route))
            {CheckpointRefund(refund);Deliver(refund);player.ChatMessage("附近没有合适的坦克通行路线，已退烟；满包可用 /tank refund 领取。");return;}
            var b=new Battle{Id=Guid.NewGuid().ToString("N"),Tier=key,Owner=player.userID,SignalId=sid,OriginalItem=credit.OriginalItem,OriginalAmount=credit.OriginalAmount,Center=player.transform.position,
                Looters=Team(player.userID).Distinct().ToList(),Started=Now,CooldownUntil=Now+settings.Cooldown,
                Token=0x7A12000000000000UL|(BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(),0)&0x0000FFFFFFFFFFFFUL)};
            data.Battles.Add(b);
            // Transfer the preexisting refund entitlement to the preparing battle atomically.
            data.Refunds.Remove(refund);
            if(!Save()){End(b,true,"保存开场失败");return;}
            try
            {
                StartDelivery(b,start,route);
                SetCooldown(b);
                if(!Save()||!SaveRestore.Save(true))throw new Exception("Cannot checkpoint consumed signal and spawned tank");
                b.ConsumptionCommitted=true;if(!Save())throw new Exception("Cannot record native checkpoint");
                player.ChatMessage($"{Tiers[key].Name}坦克运输机已出发，约 20 秒后投放；坦克落地后开战：{Tiers[key].Health:F0} 血，{Tiers[key].Crates} 箱；击毁后出现 {Tiers[key].Normal+Tiers[key].Heavy} 名科学家。");
            }
            catch(Exception ex){PrintError(ex.ToString());End(b,true,"坦克生成故障");}
        }
        private string Reject(BasePlayer p,string tier)
        {
            if(!Ready()||!settings.Enabled)return "活动暂不可用";
            if(!Real(p)||p.InSafeZone())return "当前玩家状态或安全区不允许召唤";
            if(data.Battles.Any(b=>b.Owner==p.userID))return "你还有一场挑战未结束（包括科学家阶段）";
            if(data.Battles.Count>=settings.MaxActive)return "全服挑战已满";
            if(Until(p.userID,tier)>Now)return $"本难度还需冷却 {Math.Ceiling((Until(p.userID,tier)-Now)/60)} 分钟";
            if(data.Battles.Any(b=>FlatDistance(b.Center,p.transform.position)<200f))return "距其他挑战中心不足 200 米";
            return null;
        }
        private bool TryLocation(Vector3 center,out Vector3 start,out List<Vector3> path,bool slopeTest=false)
        {
            start=default(Vector3);path=null;geometryBudget=6000;
            for(int i=0;i<32&&geometryBudget>0;i++)
            {
                float a=UnityEngine.Random.Range(0f,Mathf.PI*2);
                var pos=center+new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*UnityEngine.Random.Range(40f,60f);
                if(Ground(pos,center,null,out start)&&(!slopeTest||Vector3.Angle(TerrainMeta.HeightMap.GetNormal(start),Vector3.up)>=8f)&&SpawnClear(start,center)&&(path=Plan(center,start,null))!=null&&PatrolClear(path,center))
                {
                    // A complete return is validated before the tank is created.
                    // Prefer a small triangle when room permits; otherwise retrace
                    // the connected route rather than exploring a new dead end.
                    var end=path[path.Count-1];var forward=(end-path[path.Count-2]).normalized;
                    bool loop=false;
                    foreach(float side in new[]{90f,-90f})
                    {
                        var requested=end+Quaternion.AngleAxis(side,Vector3.up)*forward*12f;
                        if(!Ground(requested,center,null,out var corner))continue;
                        var candidate=new List<Vector3>(path);candidate.Add(corner);candidate.Add(start);
                        if(!PatrolClear(candidate,center))continue;
                        path=candidate;loop=true;break;
                    }
                    if(!loop)for(int j=path.Count-2;j>=0;j--)path.Add(path[j]);
                    return true;
                }
            }
            return false;
        }
        private bool PatrolClear(List<Vector3> path,Vector3 center)
        {
            if(path==null||path.Count<2)return false;
            foreach(var node in path)if(!SpawnClear(node,center))return false;
            for(int edge=1;edge<path.Count;edge++)
            {
                var from=path[edge-1];var to=path[edge];var direction=(to-from).normalized;
                var side=new Vector3(-direction.z,0,direction.x)*1.5f;
                // Room for minor wheel drift along both sides, not only a valid
                // mathematical center line whose next sample becomes impassable.
                if(!Segment(from,to,center,null)||!Segment(from+side,to+side,center,null)||
                    !Segment(from-side,to-side,center,null))return false;
            }
            return true;
        }
        private List<Vector3> ResumePatrol(Battle b)
        {
            int count=b.Patrol.Count-1;if(count<2)return null;
            var start=b.Tank.transform.position;
            int nearest=Enumerable.Range(0,count).OrderBy(i=>FlatDistance(start,b.Patrol[i])).First();
            IEnumerable<int> candidates=Enumerable.Range(1,count).Select(n=>(nearest+n)%count);
            if(b.PreferredHeading.sqrMagnitude>0.01f)
                candidates=candidates.OrderBy(i=>Vector3.Angle(b.PreferredHeading,b.Patrol[i]-start));
            foreach(int index in candidates)
            {
                if(FlatDistance(start,b.Patrol[index])<4f||!Segment(start,b.Patrol[index],b.Center,b.Tank,true))continue;
                var path=new List<Vector3>{start,b.Patrol[index]};
                for(int n=1;n<=count;n++)path.Add(b.Patrol[(index+n)%count]);
                return path;
            }
            return null;
        }
        private bool SpawnClear(Vector3 start,Vector3 center)
        {
            // Wheels settle and the rigidbody may shift slightly after Spawn.
            // Reject knife-edge valid positions before consuming a challenge slot.
            for(int i=0;i<8;i++)
            {
                float angle=i*Mathf.PI/4;
                var sample=start+new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*2f;
                if(!Ground(sample,center,null,out _))return false;
            }
            return true;
        }
        private void StartDelivery(Battle b,Vector3 landing,List<Vector3> route)
        {
            b.Landing=landing;b.Patrol=new List<Vector3>(route);b.Phase="delivery";b.AirStarted=Now;
            var heading=(route[1]-route[0]);heading.y=0;heading.Normalize();
            float altitude=landing.y+120f;
            for(int n=-20;n<=20;n++)altitude=Mathf.Max(altitude,TerrainMeta.HeightMap.GetHeight(landing+heading*n*50f)+80f);
            var drop=new Vector3(landing.x,altitude,landing.z);
            var plane=GameManager.server.CreateEntity(PlanePrefab,drop-heading*1000f,Quaternion.LookRotation(heading)) as CargoPlane;
            if(plane==null)throw new Exception("Cargo plane unavailable");
            b.Plane=plane;entities[plane]=new Record{Battle=b,Kind="delivery"};plane.OwnerID=b.Token;plane.enableSaving=false;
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
                entities[chute]=new Record{Battle=b,Kind="canopy"};chute.OwnerID=b.Token;chute.enableSaving=false;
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
            foreach(var pair in entities.Where(x=>x.Value.Battle==b&&x.Value.Kind=="canopy").ToArray())if(pair.Key!=null&&!pair.Key.IsDestroyed)pair.Key.Kill();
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
            b.Tank=tank;entities[tank]=new Record{Battle=b,Kind="tank"};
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
        private void End(Battle b,bool systemFailure,string reason)
        {
            if(!data.Battles.Contains(b))return;
            CloseTankSettlement(b); CloseScientistDeployment(b);
            if(Rules.Refundable(b.Phase,systemFailure,b.Test))
            {
                string key="battle-"+b.Id;
                if(!data.Refunds.ContainsKey(key))data.Refunds[key]=new Refund{Owner=b.Owner,Tier=b.Tier,OriginalItem=b.OriginalItem,OriginalAmount=b.OriginalAmount,ConsumptionCommitted=b.ConsumptionCommitted};
                if(data.Cooldowns.TryGetValue(b.Owner,out var d)&&d.TryGetValue(b.Tier,out var until)&&until==b.CooldownUntil)d.Remove(b.Tier);
            }
            data.Battles.Remove(b);Save();
            bool was=cleaning;cleaning=true;
            try {foreach(var pair in entities.Where(x=>x.Value.Battle==b).ToArray()){if(pair.Key!=null&&!pair.Key.IsDestroyed)pair.Key.Kill();entities.Remove(pair.Key);}}
            finally{cleaning=was;}
            BasePlayer.FindByID(b.Owner)?.ChatMessage("坦克挑战结束："+PlayerEndReason(reason)+(systemFailure&&data.Refunds.ContainsKey("battle-"+b.Id)?"，坦克烟已退还或待 /tank refund 领取。":"。"));
            Puts("Challenge "+b.Id+" ended: "+reason);
            if(b.Test)CleanupTestRewards(b);
            else if(systemFailure&&data.Refunds.ContainsKey("battle-"+b.Id)){CheckpointRefund("battle-"+b.Id);Deliver("battle-"+b.Id);}
        }
        private void CheckpointRefund(string key)
        {
            if(!healthy||!data.Refunds.TryGetValue(key,out var r)||r.ConsumptionCommitted)return;
            if(SaveRestore.Save(true)){r.ConsumptionCommitted=true;Save();}
        }
        private void Deliver(string key)
        {
            if(!healthy||!data.Refunds.TryGetValue(key,out var r)||r.Delivered)return;
            var p=BasePlayer.FindByID(r.Owner);if(!Real(p))return;
            if(r.ItemUid!=0)
            {
                var existing=p.inventory.containerMain.itemList.Concat(p.inventory.containerBelt.itemList).Concat(p.inventory.containerWear.itemList).FirstOrDefault(i=>i.uid.Value==r.ItemUid);
                if(existing!=null){r.Delivered=true;Save();return;}
            }
            var item=CreateSignal(r.Tier);if(item==null)return;
            r.ItemUid=item.uid.Value;
            if(!Save()){item.Remove();return;}
            bool moved=item.MoveToContainer(p.inventory.containerMain,-1,false)||item.MoveToContainer(p.inventory.containerBelt,-1,false);
            if(!moved){item.Remove();r.ItemUid=0;Save();return;}
            // Synchronous native save closes the world/plugin ledger crash window before marking paid.
            if(!SaveRestore.Save(true)){item.Remove();r.ItemUid=0;Save();return;}
            r.Delivered=true;Save();
        }
        [ChatCommand("tank")]
        private void Command(BasePlayer p,string cmd,string[] args)
        {
            if(data==null){p.ChatMessage("坦克活动暂不可用，请联系管理员。");return;}
            if(args.Length>0&&args[0]=="refund")
            {foreach(var key in data.Refunds.Where(x=>x.Value.Owner==p.userID&&!x.Value.Delivered).Select(x=>x.Key).ToArray())Deliver(key);p.ChatMessage("退烟领取已处理；满包时保留待领取。");return;}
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
        private bool Segment(Vector3 from, Vector3 to, Vector3 center, BradleyAPC ignore, bool departure = false)
        {
            int samples = Math.Max(1, Mathf.CeilToInt(FlatDistance(from, to) / 2f));
            var previous=from;
            for (int i = 0; i <= samples; i++)
            {
                var requested=Vector3.Lerp(from,to,(float)i/samples);
                if(!Ground(requested,center,ignore,out var ground,departure&&FlatDistance(from,requested)<6f))return false;
                if(i==0 ? Mathf.Abs(ground.y-from.y)>1.2f : Mathf.Abs(ground.y-previous.y)>FlatDistance(ground,previous)*0.55f+0.25f)return false;
                previous=ground;
            }
            return true;
        }
        // Recovery follows our own recently traversed track using the chassis footprint,
        // not the larger square reserved for free pivoting in the normal planner.
        private bool RecoveryClear(Battle b,Vector3 target)
        {
            var tank=b.Tank;Vector3 from=tank.transform.position;
            float distance=FlatDistance(from,target);
            if(distance>12f||FlatDistance(target,b.Center)>Radius-Clearance-3f)return false;
            // An inflated hull may already touch a tree/rock after a pivot. Allow
            // leaving only that initial overlap, only while moving away from it;
            // new overlaps and an obstructed destination remain forbidden.
            var leaving=new HashSet<Collider>();
            Vector3 probe=from+Vector3.up*2.2f;
            int count=Physics.OverlapBoxNonAlloc(probe,new Vector3(2.2f,1.5f,3.8f),overlaps,
                Quaternion.Euler(0,tank.transform.eulerAngles.y,0),navigationObstacleMask,QueryTriggerInteraction.Ignore);
            if(count>=overlaps.Length)return false;
            Vector3 travel=target-from;travel.y=0;
            for(int n=0;n<count;n++)
            {
                var col=overlaps[n];if(col==null||col.transform.IsChildOf(tank.transform)||col.ToBaseEntity()==tank)continue;
                Vector3 away=probe-col.ClosestPoint(probe);away.y=0;
                if(Vector3.Dot(travel,away)<=0.1f)return false;
                leaving.Add(col);
            }
            int samples=Math.Max(1,Mathf.CeilToInt(distance));
            for(int i=0;i<=samples;i++)
            {
                var p=Vector3.Lerp(from,target,(float)i/samples);
                if(!Ground(p,b.Center,tank,out var ground,true,i<samples?leaving:null)||Mathf.Abs(ground.y-p.y)>1.2f)return false;
            }
            return true;
        }
        private bool BeginRecovery(Battle b)
        {
            if(b.Trail.Count<2||b.Recoveries>=3)return false;
            var tank=b.Tank;geometryBudget=1200;
            for(int i=b.Trail.Count-1;i>=0;i--)
            {
                var target=b.Trail[i];float distance=FlatDistance(tank.transform.position,target);
                if(distance<4f||distance>10f)continue;
                Vector3 toward=target-tank.transform.position;toward.y=0;
                bool reverse=Vector3.Angle(tank.transform.forward,toward)>90f;
                if(Vector3.Angle(tank.transform.forward,reverse?-toward:toward)>25f)continue;
                if(geometryBudget<120)break;
                if(!RecoveryClear(b,target))continue;
                SetPath(b,new List<Vector3>{tank.transform.position,target});
                b.RecoveryReverse=reverse;b.PreferredHeading=toward.normalized;
                b.RecoveryOrigin=tank.transform.position;b.RecoveryTarget=target;b.RecoveryUntil=Time.realtimeSinceStartup+8f;b.Recoveries++;
                b.NextProbe=0;b.Trail.RemoveRange(i+1,b.Trail.Count-i-1);
                Puts($"Motion recovery tier={b.Tier} from={tank.transform.position} to={target} cause={b.MotionFailure}");
                return true;
            }
            return false;
        }
        private void DriveRecovery(Battle b)
        {
            var tank=b.Tank;float now=Time.realtimeSinceStartup;
            if(now>=b.RecoveryUntil||FlatDistance(tank.transform.position,b.RecoveryTarget)<1.5f)
            {b.RecoveryUntil=0;b.NextPlan=0;b.Blocked=true;Brake(tank);return;}
            if(now>=b.NextProbe)
            {
                b.NextProbe=now+0.2f;geometryBudget=600;
                if(!RecoveryClear(b,b.RecoveryTarget))
                {b.MotionFailure="recovery: "+groundFailure;b.RecoveryUntil=0;Brake(tank);return;}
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
        private List<Vector3> Plan(Vector3 center, Vector3 start, BradleyAPC ignore, Vector3 preferred = default(Vector3))
        {
            // Connect from the actual hull position first. A valid vehicle position
            // must not depend on a single rounded 8 m grid node being traversable.
            Vector3 heading=preferred.sqrMagnitude>0.01f?preferred:(ignore!=null?ignore.transform.forward:(center-start).normalized);
            heading.y=0;if(heading.sqrMagnitude<0.01f)heading=Vector3.forward;
            foreach(float offset in new[]{0f,30f,-30f,60f,-60f,90f,-90f,120f,-120f,150f,-150f,180f})
            {
                Vector3 direction=Quaternion.AngleAxis(offset,Vector3.up)*heading.normalized;
                foreach(float length in new[]{20f,12f})
                {
                    if(Ground(start+direction*length,center,ignore,out var goalPoint)&&Segment(start,goalPoint,center,ignore,true))
                        return new List<Vector3>{start,goalPoint};
                    if(geometryBudget<120)break;
                }
                if(geometryBudget<120)break;
            }
            var positions = new Dictionary<int, Vector3>();
            var invalid = new HashSet<int>();
            var edges = new Dictionary<long, bool>();
            int probes = 0;
            bool Open(int index)
            {
                if (positions.ContainsKey(index)) return true;
                if (invalid.Contains(index) || ++probes > 240) return false;
                var requested = center + new Vector3(index % Width - Width / 2, 0, index / Width - Width / 2) * Step;
                if (!Ground(requested, center, ignore, out var point)) { invalid.Add(index); return false; }
                positions[index] = point; return true;
            }
            bool Edge(int a, int b)
            {
                long key = (long)Math.Min(a, b) * Width * Width + Math.Max(a, b);
                if (!edges.TryGetValue(key, out bool clear))
                { clear = Segment(positions[a], positions[b], center, ignore); edges[key] = clear; }
                return clear;
            }
            int sx = Mathf.Clamp(Mathf.RoundToInt((start.x - center.x) / Step) + Width / 2, 0, Width - 1);
            int sz = Mathf.Clamp(Mathf.RoundToInt((start.z - center.z) / Step) + Width / 2, 0, Width - 1);
            int first = sz * Width + sx;
            if (!Open(first) || !Segment(start, positions[first], center, ignore,true)) return null;
            for (int attempt = 0; attempt < 8 && probes <= 240; attempt++)
            {
                // Short connected legs keep each physics-query budget predictable;
                // repeated legs still explore the fixed event area.
                int length = UnityEngine.Random.Range(2, 4);
                int direction = UnityEngine.Random.Range(0, 4);
                if(attempt==0&&ignore!=null)
                {var forward=ignore.transform.forward;direction=Mathf.Abs(forward.x)>Mathf.Abs(forward.z)?(forward.x>0?0:1):(forward.z>0?2:3);}
                int gx = sx + (direction == 0 ? length : direction == 1 ? -length : 0);
                int gz = sz + (direction == 2 ? length : direction == 3 ? -length : 0);
                if (gx < 0 || gz < 0 || gx >= Width || gz >= Width) continue;
                int goal = gz * Width + gx;
                if (!Open(goal) || FlatDistance(start, positions[goal]) < 16f) continue;
                var found = Routes.Find(Width, first, goal, Open, Edge);
                if (found == null) continue;
                var result = new List<Vector3> { start };
                result.AddRange(found.Select(i => positions[i]));
                while(result.Count>2&&FlatDistance(start,result[1])<6f&&Segment(start,result[2],center,ignore,true))result.RemoveAt(1);
                return result;
            }
            return null;
        }
        private void SetPath(Battle trial,List<Vector3> path)
        {
            var tank = trial.Tank;
            tank.currentPath = path; tank.currentPathIndex = 1; tank.pathLooping = false;
            tank.destination = path[1]; FinalDestination.SetValue(tank, path[path.Count - 1]);
            trial.Blocked = false; trial.NextProbe = 0;
        }
        private void Drive(Battle trial)
        {
            var t = trial; var tank = t.Tank;
            if (!Ready() || tank.IsDestroyed) return;
            if (FlatDistance(tank.transform.position, t.Center) > Radius - Clearance ||
                Vector3.Angle(tank.transform.up, Vector3.up) > 40f)
            { End(t,true,"坦克越界或倾覆"); return; }
            if(t.RecoveryUntil>0){DriveRecovery(t);return;}
            while (tank.currentPathIndex < tank.currentPath.Count &&
                FlatDistance(tank.transform.position, tank.currentPath[tank.currentPathIndex]) < 2f) tank.currentPathIndex++;
            if (tank.currentPathIndex >= tank.currentPath.Count || t.Blocked) { Brake(tank); return; }
            Vector3 destination = tank.currentPath[tank.currentPathIndex];
            if (Time.realtimeSinceStartup >= t.NextProbe)
            {
                t.NextProbe = Time.realtimeSinceStartup + 0.25f;
                geometryBudget = 240;
                groundFailure=null;
                t.Blocked = !Segment(tank.transform.position, destination, t.Center, tank,true);
                if(t.Blocked)t.MotionFailure="drive: "+groundFailure;
                if (t.Blocked) { Brake(tank); return; }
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
            if (FlatDistance(tank.transform.position, t.LastProgressPosition) > 2f)
            {
                t.LastProgressPosition = tank.transform.position; t.LastProgress = now;
                if(t.RecoveryUntil<=0)
                {if(t.Recoveries>0&&FlatDistance(tank.transform.position,t.RecoveryOrigin)>16f)t.Recoveries=0;t.Trail.Add(tank.transform.position);if(t.Trail.Count>40)t.Trail.RemoveAt(0);}
            }
            if(t.RecoveryUntil>0)return;
            if (now - t.LastProgress > 45f) { Puts($"Motion stopped position={tank.transform.position} yaw={tank.transform.eulerAngles.y:F1} blocked={t.Blocked} path={tank.currentPathIndex}/{tank.currentPath.Count} velocity={tank.myRigidBody.linearVelocity} probes={t.MotionFailure}"); End(t,true,"坦克持续卡住"); return; }
            if (now < t.NextPlan) return;
            if (t.Blocked || tank.currentPathIndex >= tank.currentPath.Count || now - t.LastProgress > 10f)
            {
                t.NextPlan = now + 5f; t.Replans++;
                geometryBudget = 3000;
                Brake(tank);
                if(now-t.LastProgress>10f&&BeginRecovery(t))return;
                geometryBudget=3000;
                var path = ResumePatrol(t);
                if (path != null) {SetPath(t,path);t.PreferredHeading=Vector3.zero;}
                else {t.Blocked = true;t.MotionFailure="plan: "+groundFailure;BeginRecovery(t);}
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
                    if(r.Dead||!Ready()||(r.Kind=="tank"&&r.Battle.Phase!="tank"))return false;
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
                {entities[e]=new Record{Battle=deathScope.Battle,Kind="deathEffect",Expires=Now+1};NextTick(()=>{if(e!=null&&!e.IsDestroyed)e.Kill();});}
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
            entities[e]=new Record{Battle=source.Battle,Kind=e is FireBall?"fire":source.Kind=="tank"?"tankprojectile":"projectile",Expires=Now+30};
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
            NextTick(()=>entities.Remove(e));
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
            entities[npc]=new Record{Battle=b,Kind="npc",Home=point};npc.OwnerID=b.Token;npc.enableSaving=true;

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
                var target=BasePlayer.activePlayerList.FirstOrDefault(p=>Fighter(b,p));
                if(target!=null){npc.Brain.Senses.Memory.SetKnown(target,npc,null);npc.Brain.Events.Memory.Entity.Set(target,0);SwitchScientistState(npc,AIState.Chase);}
            }
            catch(Exception ex)
            {
                if(attempt<5){timer.Once(0.5f,()=>InitializeScientist(b,npc,point,attempt+1));return;}
                // One NPC failure must not delete an otherwise healthy wave or replay rewards.
                PrintError("Scientist setup exhausted retries: "+b.Id+" npc="+npc.net.ID+" "+ex);
            }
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
        private void Tick()
        {
            if(data==null)return;
            foreach(var b in data.Battles.ToArray())
            {
                if(!Ready()){End(b,true,"保护依赖不可用");continue;}
                if(Now-b.Started>settings.Lifetime){End(b,false,"挑战超过一小时");continue;}
                bool present=BasePlayer.activePlayerList.Any(p=>Real(p)&&Member(b,p.userID)&&FlatDistance(p.transform.position,b.Center)<=Radius);
                if(present)b.Absent=0;else if(b.Absent==0)b.Absent=Now;
                if(!b.Test&&b.Absent>0&&Now-b.Absent>=settings.Absence){End(b,false,"全队离场超过五分钟");continue;}
                if(b.Phase=="delivery"&&(b.Plane==null||b.Plane.IsDestroyed||Now-b.AirStarted>60)){End(b,true,"运输机未完成投放");continue;}
                if(b.Phase=="descending"&&(b.Tank==null||b.Tank.IsDestroyed)){End(b,true,"空投坦克丢失");continue;}
                if(b.Phase=="tank")
                {
                    if(b.Tank==null||b.Tank.IsDestroyed){End(b,true,"坦克丢失");continue;}
                    b.Tank.targetList.Clear();
                    foreach(var p in BasePlayer.activePlayerList.Where(p=>Fighter(b,p)&&b.Tank.VisibilityTest(p)).OrderBy(p=>FlatDistance(p.transform.position,b.Tank.transform.position)).Take(2))
                    {var target=new BradleyAPC.TargetInfo();target.Setup(p,Time.time);b.Tank.targetList.Add(target);}
                    MaintainMotion(b);
                }
                if(b.Phase=="scientists")foreach(var pair in entities.Where(x=>x.Value.Battle==b&&x.Value.Kind=="npc"&&!x.Value.Dead).ToArray())
                {
                    var npc=pair.Key as ScientistNPC;if(npc==null||npc.IsDestroyed)continue;
                    if(npc.Brain?.Navigator!=null&&FlatDistance(npc.transform.position,b.Center)>Radius-5)
                    {npc.Brain.Events.Memory.Position.Set(pair.Value.Home,4);npc.Brain.Events.Memory.Position.Set(pair.Value.Home,7);SwitchScientistState(npc,AIState.MoveToVector3);npc.Brain.Navigator.SetDestination(pair.Value.Home,BaseNavigator.NavigationSpeed.Normal);}
                }
            }
            foreach(var pair in entities.Where(x=>x.Value.Expires>0&&x.Value.Expires<=Now).ToArray())if(pair.Key!=null&&!pair.Key.IsDestroyed)pair.Key.Kill();
        }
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
        {if(data!=null)foreach(var b in data.Battles.ToArray())End(b,true,"插件卸载");harmony?.UnpatchAll(PatchId);instance=null;}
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
                var points=roads.SelectMany(r=>r.Path.Points).Where((p,i)=>i%12==0).ToArray();
                foreach(var center in points.OrderBy(p=>UnityEngine.Random.value).Take(40))
                {
                    if(BasePlayer.activePlayerList.Any(p=>!p.IsNpc&&FlatDistance(p.transform.position,center)<350)||
                       data.Battles.Any(x=>FlatDistance(x.Center,center)<300))continue;
                    if(!TryLocation(center,out var start,out var route,arg.GetString(3)=="slope"))continue;
                    b=new Battle{Id=Guid.NewGuid().ToString("N"),Tier=tier,Test=true,Owner=1,Looters=new List<ulong>{1},Center=center,Started=Now,
                        Token=0x7A12000000000000UL|(BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(),0)&0x0000FFFFFFFFFFFFUL)};
                    data.Battles.Add(b);
                    try{StartDelivery(b,start,route);Save();arg.ReplyWith("Isolated airdrop started: "+tier+" at "+start);return;}
                    catch(Exception ex){End(b,false,"测试生成失败");arg.ReplyWith(ex.ToString());return;}
                }
                arg.ReplyWith("No isolated traversable location found");return;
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
        {if(arg.Connection!=null&&arg.Connection.authLevel<2)return;arg.ReplyWith($"TankChallenge 1.1.6 ready={Ready()} enabled={settings.Enabled} active={data?.Battles.Count??0} settling={tankSettlements.Count} deploying={scientistDeployments.Count} pendingRefunds={data?.Refunds.Values.Count(x=>!x.Delivered)??0} ownedEntities={BaseNetworkable.serverEntities.OfType<BaseEntity>().Count(e=>(e.OwnerID>>48)==0x7A12)}");}

// BEGIN SHARED REWARD FRAME BUDGET (generated; edit src/shared/RewardFrameBudget.cs)
// Main-thread-only slot shared by independently compiled challenge plugins.
// Only primitive data is shared, so plugin reloads cannot retain old game/plugin objects.
private static class RewardFrameBudget
{
    private static int[] slot;
    public static bool TryTake(int frame)
    {
        if (slot == null)
        {
            const string key = "owalabuy.rustserver.reward-frame-budget.v1";
            slot = System.AppDomain.CurrentDomain.GetData(key) as int[];
            if (slot == null || slot.Length != 1)
            {
                slot = new[] { int.MinValue };
                System.AppDomain.CurrentDomain.SetData(key, slot);
            }
        }
        if (slot[0] == frame) return false;
        slot[0] = frame;
        return true;
    }
}
// END SHARED REWARD FRAME BUDGET
    }
}
