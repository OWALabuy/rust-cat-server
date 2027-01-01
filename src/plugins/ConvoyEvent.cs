using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("ConvoyEvent", "OWALabuy", "1.0.0")]
    [Description("Road patrol armored convoy PVE event built on EventCore.")]
    public sealed class ConvoyEvent : RustPlugin
    {
        private const string EventTag = "ConvoyEvent";
        private const string PatchId = "owalabuy.convoyevent";

        private const string BikePrefab = "assets/content/vehicles/bikes/motorbike.prefab";
        private const string SidecarPrefab = "assets/content/vehicles/bikes/motorbike_sidecar.prefab";
        private const string TransportPrefab = "assets/content/vehicles/modularcar/4module_car_spawned.entity.prefab";
        private const string EscortPrefab = "assets/content/vehicles/modularcar/3module_car_spawned.entity.prefab";
        private const string NpcPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
        private const string HeavyNpcPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
        private const string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
        private const string MilitaryPrefab = "assets/bundled/prefabs/radtown/crate_normal.prefab";
        private const string TankPrefab = "assets/prefabs/npc/m2bradley/bradleyapc.prefab";
        private const string HeliPrefab = "assets/prefabs/npc/patrol helicopter/patrolhelicopter.prefab";

        private static readonly string[] ContactProjectilePrefabs =
        {
            "assets/prefabs/tools/c4/explosive.timed.deployed.prefab",
            "assets/prefabs/weapons/satchelcharge/explosive.satchel.deployed.prefab",
            "assets/prefabs/weapons/f1 grenade/grenade.f1.deployed.prefab",
            "assets/prefabs/weapons/beancan grenade/grenade.beancan.deployed.prefab"
        };

        private static readonly string[] TierOrder = { "normal", "elite", "heavy", "hell" };

        private static readonly int VehicleObstacleMask = LayerMask.GetMask("Terrain", "World", "Construction", "Deployed", "Tree", "Prevent Building");
        private static readonly int DynamicObstacleMask = LayerMask.GetMask("Player (Server)", "Vehicle World", "Vehicle Detailed", "Vehicle Large", "AI");

        // Cached reflection handles (resolved once per type load, never on hot paths)
        private static readonly FieldInfo MainGunTargetField = AccessTools.Field(typeof(BradleyAPC), "mainGunTarget");
        private static readonly FieldInfo TurretAimVectorField = AccessTools.Field(typeof(BradleyAPC), "turretAimVector");
        private static readonly FieldInfo HeliSpawnTimeField = AccessTools.Field(typeof(PatrolHelicopterAI), "spawnTime");
        private static readonly FieldInfo HeliLastPosField = AccessTools.Field(typeof(PatrolHelicopterAI), "_lastPos");
        private static readonly FieldInfo HeliLastDirField = AccessTools.Field(typeof(PatrolHelicopterAI), "_lastMoveDir");
        private static readonly FieldInfo HeliPushField = AccessTools.Field(typeof(PatrolHelicopterAI), "pushVec");
        private static readonly FieldInfo HeliTargetSetField = AccessTools.Field(typeof(PatrolHelicopterAI), "_targetSet");
        private static readonly MethodInfo HeliClearTargetsMethod = AccessTools.Method(typeof(PatrolHelicopterAI), "ClearTargets");
        private static readonly FieldInfo ModularCarSpawnSettingsField = AccessTools.Field(typeof(ModularCar), "spawnSettings");
        private static readonly FieldInfo CrateMapMarkerField = AccessTools.Field(typeof(HackableLockedCrate), "mapMarkerInstance");
        private static readonly FieldInfo TerrainMainRoadsField = AccessTools.Field(typeof(TerrainPath), "MainRoads");
        private static readonly FieldInfo TerrainRoadsField = AccessTools.Field(typeof(TerrainPath), "Roads");
        private static readonly FieldInfo SenseListenRangeField = AccessTools.Field(typeof(AIBrainSenses), "listenRange");
        private static readonly FieldInfo EntityTriggersField = AccessTools.Field(typeof(BaseEntity), "triggers");
        private static readonly MethodInfo TriggerEnterMethod = AccessTools.Method(typeof(TriggerBase), "OnEntityEnter", new[] { typeof(BaseEntity) });
        private static readonly MethodInfo TriggerLeaveMethod = AccessTools.Method(typeof(TriggerBase), "OnEntityLeave", new[] { typeof(BaseEntity) });

        private static readonly string[] VendorCancelInvokes = { "UpdateObstacles", "UpdateMarker", "BuildingCheck", "NightCheck", "CheckForSplineStart" };
        private static readonly FieldInfo VendorMarkerField = AccessTools.Field(typeof(TravellingVendor), "mapMarkerInstance");
        private static readonly FieldInfo VendorPreventBuildingField = AccessTools.Field(typeof(TravellingVendor), "preventBuildingInstance");

        [PluginReference]
        private Plugin EventCore;

        [PluginReference]
        private Plugin OilRigWaves;

        [PluginReference]
        private Plugin HeliChallenge;

        [PluginReference]
        private Plugin CatExperience;

        [PluginReference]
        private Plugin CatRaidMe;

        private static ConvoyEvent instance;

        private PluginConfig settings;
        private StoreData store;
        private Harmony harmony;
        private bool dataLoadFailed;
        private bool dirty;
        private bool ready;
        private bool unloading;

        private Timer mainTimer;
        private Timer bossTimer;
        private Timer saveTimer;

        private GameObject driveObject;
        private ConvoyPhysicsDriver physicsDriver;
        private int projectileContactMask;

        // Active encounter runtime state
        private ActiveConvoy active;
        private readonly Dictionary<ulong, BaseEntity> ownedEntities = new Dictionary<ulong, BaseEntity>();
        private readonly HashSet<ulong> vendorIds = new HashSet<ulong>();
        private readonly HashSet<ulong> boardedNpcIds = new HashSet<ulong>();
        private readonly HashSet<ulong> dismountedNpcIds = new HashSet<ulong>();
        private readonly Dictionary<ulong, TankState> activeTanks = new Dictionary<ulong, TankState>();
        private readonly Dictionary<ulong, HeliState> activeHelis = new Dictionary<ulong, HeliState>();
        private readonly Dictionary<ulong, BossDeathWindow> bossDeathWindows = new Dictionary<ulong, BossDeathWindow>();
        private readonly HashSet<ulong> activeCrates = new HashSet<ulong>();
        private readonly Dictionary<ulong, HashSet<ulong>> historicalCorpseClaims = new Dictionary<ulong, HashSet<ulong>>();
        private readonly Dictionary<Collider, SavedContact> ownedContacts = new Dictionary<Collider, SavedContact>();

        private BossDeathWindow currentBossDeath;
        private GameObject combatZoneRoot;
        private AIInformationZone combatZone;
        private readonly Dictionary<ScientistNPC, GuardPost> guardPosts = new Dictionary<ScientistNPC, GuardPost>();
        private readonly Dictionary<ScientistNPC, AIInformationZone> prevInfoZones = new Dictionary<ScientistNPC, AIInformationZone>();
        private readonly Dictionary<ScientistNPC, float> prevRoamLimits = new Dictionary<ScientistNPC, float>();

        private string lastEndSummary = "none";
        private string lastDismountStatus = "none";

        #region Config & Data Models

        private sealed class PluginConfig
        {
            public bool AutomaticScheduling = false;
            public float SpeedMetresPerSecond = 4.0f;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, int> AutomaticTierWeights = DefaultTierWeights();
            public ScheduleConfig Schedule = new ScheduleConfig();
            public CombatConfig Combat = new CombatConfig();
            public MilitaryBonusConfig MilitaryBonus = new MilitaryBonusConfig();
            public MarkerConfig Marker = new MarkerConfig();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, TierConfig> Tiers = DefaultTiers();
        }

        private sealed class ScheduleConfig
        {
            public int MinIntervalSeconds = 3600;
            public int MaxIntervalSeconds = 5400;
            public int PreAnnounceSeconds = 300;
            public float PatrolMaxSeconds = 3600f;
            public float AbandonTimeoutSeconds = 300f;
            public float ReturnTimeoutSeconds = 60f;
            public float LootDurationSeconds = 1200f;
            public float BossLootDurationSeconds = 1200f;
            public float BossCrashTimeoutSeconds = 60f;
            public float FireLifetimeSeconds = 12f;
        }

        private sealed class CombatConfig
        {
            public float ClaimMaxTargetDistance = 100f;
            public float ClaimMaxCenterDistance = 150f;
            public float CombatZoneRadius = 150f;
            public float HeliLeashRadius = 200f;
            public float EscortHeight = 55f;
            public float EscortOrbitRadius = 45f;
            public float GuardRoamRadius = 20f;
            public float VehicleSpacing = 12f;
            public float NormalNpcHealth = 150f;
            public float HeavyNpcHealth = 300f;
            public float TankHealth = 1000f;
            public float HeliHealth = 10000f;
            public float HeliMainRotorHealth = 750f;
            public float HeliTailRotorHealth = 375f;
            public int TankCrateCount = 3;
            public int HeliCrateCount = 4;
            public string NormalWeapon = "rifle.ak";
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> HeavyWeaponCycle = new List<string> { "lmg.m249", "lmg.m249", "flamethrower", "shotgun.spas12" };
        }

        private sealed class MilitaryBonusConfig
        {
            public bool Enabled = true;
            public int DistinctComponents = 4;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> Components = new List<string>
            {
                "gears", "metalpipe", "metalspring", "metalblade",
                "sewingkit", "rope", "roadsigns", "techparts"
            };
            public int DefaultMinAmount = 3;
            public int DefaultMaxAmount = 6;
            public int TechPartsMinAmount = 1;
            public int TechPartsMaxAmount = 2;
            public int LowGradeFuelMin = 60;
            public int LowGradeFuelMax = 100;
        }

        private sealed class MarkerConfig
        {
            public float Radius = 0.25f;
            public string ColorHex = "#FFFF00";
            public string OutlineHex = "#000000";
            public float Alpha = 0.65f;
            public float UpdateIntervalSeconds = 5f;
        }

        private sealed class TierConfig
        {
            public string Name = "普通";
            public string OutputRewardTier = "easy";
            public List<string> Vehicles = new List<string>();
            public List<int> RegularPerCar = new List<int>();
            public List<int> HeavyPerCar = new List<int>();
            public int MainCrates = 2;
            public int MilitaryCrates = 2;
            public int Helis = 0;
            public float CardDropChance = 0.20f;
            public float SignalDropChance = 0.05f;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public long NextSpawnUnix;
            public string NextTier = "normal";
            public bool Announced;
        }

        private enum EventPhase
        {
            Preparing,
            Patrol,
            Battle,
            Returning,
            Looting
        }

        private sealed class ActiveConvoy
        {
            public string Id;
            public string TierKey;
            public TierConfig Tier;
            public EventPhase Phase;
            public PathInterpolator Road;
            public bool IsLoop;
            public float Distance;
            public int TravelDirection = 1;
            public Vector3 Center;
            public Vector3 BattleCenter;
            public float PatrolSeconds;
            public float AbsentSeconds;
            public float ReturnStartedAt;
            public float LootUntilRealtime;
            public float LastTickAt;
            public float LastMarkerAt;
            public float NextDismountAttemptAt;
            public float NextContactRefreshAt;
            public float PreparingSince;
            public bool DriveArmed;
            public string DriveFault;
            public string MarkerId;
            public Vector3 LastMarkerPos;
            public string LastMarkerLabel;
            public bool HasMarkerState;
            public bool RewardsGranted;

            public readonly List<CarrierInfo> Cars = new List<CarrierInfo>();
            public readonly List<CargoInfo> MainCrates = new List<CargoInfo>();
            public readonly List<CargoInfo> MilitaryCrates = new List<CargoInfo>();
            public readonly Dictionary<ulong, GuardInfo> Guards = new Dictionary<ulong, GuardInfo>();
            public readonly HashSet<ulong> AliveEnemies = new HashSet<ulong>();
            public readonly HashSet<ulong> BossIds = new HashSet<ulong>();
            public readonly HashSet<ulong> DefeatedBossIds = new HashSet<ulong>();
            public readonly HashSet<ulong> Members = new HashSet<ulong>();
            public readonly HashSet<ulong> XpParticipants = new HashSet<ulong>();
        }

        private sealed class CarrierInfo
        {
            public ulong NetId;
            public int Slot;
            public string Kind;
            public BaseEntity Entity;
            public Rigidbody Body;
            public Vector3 TargetPos;
            public Quaternion TargetRot;
        }

        private sealed class CargoInfo
        {
            public ulong NetId;
            public LootContainer Box;
            public Rigidbody Body;
            public CarrierInfo Carrier;
            public Vector3 LocalPos;
            public Quaternion LocalRot;
            public bool IsMilitary;
        }

        private sealed class GuardInfo
        {
            public ulong NetId;
            public ScientistNPC Npc;
            public CarrierInfo Carrier;
            public int SeatSlot;
            public bool Heavy;
            public bool Alive = true;
            public HashSet<ulong> DeathMembers;
        }

        private sealed class GuardPost
        {
            public Vector3 Home;
            public Vector3 Landing;
            public float OldListen;
            public float OldCachedListen;
            public float LastSeenEnemyAt;
            public float StuckSince;
            public bool TeleportRecovered;
        }

        private sealed class TankState
        {
            public ulong NetId;
            public BradleyAPC Tank;
            public float MaxAllowedHp;
            public Vector3 LastSentAim;
            public float LastAimSyncAt;
            public bool Dead;
        }

        private sealed class HeliState
        {
            public ulong NetId;
            public PatrolHelicopter Heli;
            public PatrolHelicopterAI Ai;
            public int Slot;
            public Vector3 OrbitCenter;
            public Vector3 OrbitTarget;
            public float Angle;
            public float LastTick;
            public float OrigMaxSpeed;
            public float OrigMaxRotation;
            public float OrigCourseLerp;
            public float OrigWindForce;
            public bool EscortControlled;
            public bool Downed;
            public float DownedAt;
            public bool Dead;
            public ulong LastValidAttacker;
        }

        private sealed class BossDeathWindow
        {
            public ulong BossId;
            public string EventId;
            public Vector3 Position;
            public int ExpectedCrates;
            public int CratesCaptured;
            public HashSet<ulong> Members;
            public float ExpiresAt;
        }

        private sealed class SavedContact
        {
            public Collider Collider;
            public BaseEntity Owner;
            public int ExcludeLayers;
            public int Priority;
        }

        public sealed class ConvoyPhysicsDriver : MonoBehaviour
        {
            public ConvoyEvent Owner;

            private void FixedUpdate()
            {
                Owner?.DrivePatrol(Time.fixedDeltaTime);
            }
        }

        private static Dictionary<string, int> DefaultTierWeights()
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["normal"] = 3,
                ["elite"] = 3,
                ["heavy"] = 2,
                ["hell"] = 1
            };
        }

        private static Dictionary<string, TierConfig> DefaultTiers()
        {
            return new Dictionary<string, TierConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["normal"] = new TierConfig
                {
                    Name = "普通",
                    OutputRewardTier = "easy",
                    Vehicles = new List<string> { "bike", "bike", "transport", "escort" },
                    RegularPerCar = new List<int> { 1, 1, 2, 4 },
                    HeavyPerCar = new List<int> { 0, 0, 0, 0 },
                    MainCrates = 2,
                    MilitaryCrates = 2,
                    Helis = 0,
                    CardDropChance = 0.20f,
                    SignalDropChance = 0.05f
                },
                ["elite"] = new TierConfig
                {
                    Name = "精英",
                    OutputRewardTier = "medium",
                    Vehicles = new List<string> { "sidecar", "sidecar", "vendor", "escort", "escort" },
                    RegularPerCar = new List<int> { 2, 2, 2, 1, 1 },
                    HeavyPerCar = new List<int> { 0, 0, 0, 2, 2 },
                    MainCrates = 3,
                    MilitaryCrates = 3,
                    Helis = 0,
                    CardDropChance = 0.20f,
                    SignalDropChance = 0.08f
                },
                ["heavy"] = new TierConfig
                {
                    Name = "重装",
                    OutputRewardTier = "hard",
                    Vehicles = new List<string> { "sidecar", "sidecar", "transport", "tank", "vendor", "escort", "escort" },
                    RegularPerCar = new List<int> { 2, 2, 2, 0, 2, 1, 1 },
                    HeavyPerCar = new List<int> { 0, 0, 2, 0, 0, 3, 3 },
                    MainCrates = 4,
                    MilitaryCrates = 4,
                    Helis = 1,
                    CardDropChance = 0.25f,
                    SignalDropChance = 0.10f
                },
                ["hell"] = new TierConfig
                {
                    Name = "地狱",
                    OutputRewardTier = "elite",
                    Vehicles = new List<string> { "sidecar", "sidecar", "transport", "tank", "vendor", "escort", "tank", "escort", "escort" },
                    RegularPerCar = new List<int> { 2, 2, 3, 0, 2, 1, 0, 1, 1 },
                    HeavyPerCar = new List<int> { 0, 0, 3, 0, 0, 3, 0, 3, 3 },
                    MainCrates = 6,
                    MilitaryCrates = 6,
                    Helis = 2,
                    CardDropChance = 0.25f,
                    SignalDropChance = 0.12f
                }
            };
        }

        protected override void LoadDefaultConfig()
        {
            settings = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<PluginConfig>() ?? new PluginConfig();
            }
            catch (Exception ex)
            {
                PrintWarning("Invalid ConvoyEvent config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }

            SanitizeConfig();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        private void SanitizeConfig()
        {
            settings.SpeedMetresPerSecond = Mathf.Clamp(settings.SpeedMetresPerSecond, 1f, 6f);
            if (settings.AutomaticTierWeights == null || settings.AutomaticTierWeights.Count == 0)
            {
                settings.AutomaticTierWeights = DefaultTierWeights();
            }
            if (settings.Schedule == null) settings.Schedule = new ScheduleConfig();
            if (settings.Combat == null) settings.Combat = new CombatConfig();
            if (settings.MilitaryBonus == null) settings.MilitaryBonus = new MilitaryBonusConfig();
            if (settings.Marker == null) settings.Marker = new MarkerConfig();

            if (settings.Schedule.MinIntervalSeconds < 60) settings.Schedule.MinIntervalSeconds = 3600;
            if (settings.Schedule.MaxIntervalSeconds < settings.Schedule.MinIntervalSeconds)
            {
                settings.Schedule.MaxIntervalSeconds = settings.Schedule.MinIntervalSeconds;
            }
            if (settings.Schedule.PreAnnounceSeconds < 0) settings.Schedule.PreAnnounceSeconds = 300;
            if (settings.Schedule.PatrolMaxSeconds < 60f) settings.Schedule.PatrolMaxSeconds = 3600f;
            if (settings.Schedule.AbandonTimeoutSeconds < 30f) settings.Schedule.AbandonTimeoutSeconds = 300f;
            if (settings.Schedule.ReturnTimeoutSeconds < 10f) settings.Schedule.ReturnTimeoutSeconds = 60f;
            if (settings.Schedule.LootDurationSeconds < 60f) settings.Schedule.LootDurationSeconds = 1200f;
            if (settings.Schedule.BossLootDurationSeconds < 60f) settings.Schedule.BossLootDurationSeconds = 1200f;
            if (settings.Schedule.BossCrashTimeoutSeconds < 15f) settings.Schedule.BossCrashTimeoutSeconds = 60f;
            settings.Schedule.FireLifetimeSeconds = Mathf.Clamp(settings.Schedule.FireLifetimeSeconds, 1f, 20f);

            settings.Combat.EscortHeight = Mathf.Clamp(settings.Combat.EscortHeight, 35f, 80f);
            if (settings.Combat.CombatZoneRadius < 50f) settings.Combat.CombatZoneRadius = 150f;
            if (settings.Combat.HeliLeashRadius < settings.Combat.CombatZoneRadius) settings.Combat.HeliLeashRadius = 200f;
            if (settings.Combat.VehicleSpacing < 8f) settings.Combat.VehicleSpacing = 12f;
            if (settings.Combat.HeavyWeaponCycle == null || settings.Combat.HeavyWeaponCycle.Count == 0)
            {
                settings.Combat.HeavyWeaponCycle = new List<string> { "lmg.m249", "lmg.m249", "flamethrower", "shotgun.spas12" };
            }

            Dictionary<string, TierConfig> defaults = DefaultTiers();
            if (settings.Tiers == null) settings.Tiers = defaults;
            foreach (string key in TierOrder)
            {
                if (!settings.Tiers.TryGetValue(key, out TierConfig tier) || tier == null || tier.Vehicles == null || tier.Vehicles.Count == 0)
                {
                    settings.Tiers[key] = defaults[key];
                }
            }
        }

        #endregion

        #region Lifecycle & Persistence

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Tier.normal"] = "Normal",
                ["Tier.elite"] = "Elite",
                ["Tier.heavy"] = "Heavy",
                ["Tier.hell"] = "Hell",
                ["PreAnnounce"] = "<color=#F28C52>[Ministry of Peace]</color> Alert: rogue {0} Armored Convoy hits the ring road in {1} min. Patriotic residents, ready heavy ordnance.",
                ["PatrolStarted"] = "<color=#F28C52>[Ministry of Peace]</color> Rogue {0} Armored Convoy is on the road! First hit claims it—clear all hostiles for {1} locked crates & {2} military crates.",
                ["ClaimTerrainBlocked"] = "Road's too tight for guards to dismount—convoy keeps rolling. Hit it again on a clearer stretch.",
                ["ClaimDeployFailed"] = "Guard dismount failed—convoy stays on patrol. Try again in a moment.",
                ["Claimed"] = "<color=#F28C52>[Ministry of Peace]</color> {0} Armored Convoy intercepted! {1}m combat zone locked—eliminate all hostiles to unlock the cargo.",
                ["Released"] = "<color=#F28C52>[Ministry of Peace]</color> {0} Armored Convoy cordon lifted—surviving hostiles back on the move; kill progress stays.",
                ["AbandonReboarding"] = "<color=#F28C52>[Ministry of Peace]</color> Vanguard withdrew—surviving {0} Convoy forces are reboarding; progress stays.",
                ["Reboarded"] = "<color=#F28C52>[Ministry of Peace]</color> Surviving {0} Convoy forces are back on the road.",
                ["Cleared"] = "<color=#F28C52>[Ministry of Peace]</color> Victory! {0} Armored Convoy pacified—claim team has {1} min to loot all crates.",
                ["Ended"] = "<color=#F28C52>[Ministry of Peace]</color> {0} Armored Convoy operation closed: {1}.",
                ["EndWipe"] = "map wipe",
                ["EndUnload"] = "server reload",
                ["EndAdmin"] = "stopped by staff",
                ["EndSpawnFail"] = "convoy assembly failed",
                ["EndRoadEnd"] = "reached end of road",
                ["EndGuardInit"] = "guard deployment timed out",
                ["EndPatrolCap"] = "patrol time limit reached",
                ["EndLootDone"] = "loot timer expired"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Tier.normal"] = "普通",
                ["Tier.elite"] = "精英",
                ["Tier.heavy"] = "重装",
                ["Tier.hell"] = "地狱",
                ["PreAnnounce"] = "<color=#F28C52>[和平部]</color> 战情速报：一支{0}非法装甲车队将于 {1} 分钟后渗入主路，请爱国居民备好重火力迎敌。",
                ["PatrolStarted"] = "<color=#F28C52>[和平部]</color> {0}非法装甲车队已侵入园区公路！首击即授予维和专权，肃清全敌解锁 {1} 主箱与 {2} 车顶箱。",
                ["ClaimTerrainBlocked"] = "这段路太窄，守军下不了车，等开到宽点儿的路再打。",
                ["ClaimDeployFailed"] = "守军下车失败，车队继续巡逻，稍后再打。",
                ["Claimed"] = "<color=#F28C52>[和平部]</color> {0}装甲车队已被爱国先锋截停，{1} 米内划为戒严战区，全歼守军即可收缴战利品。",
                ["Released"] = "<color=#F28C52>[和平部]</color> {0}装甲车队战区戒严解除，残余敌军恢复流窜，既有战果照常保留。",
                ["AbandonReboarding"] = "<color=#F28C52>[和平部]</color> 截击部队久离战区，{0}装甲车队残部正重整登车，既有战果保留。",
                ["Reboarded"] = "<color=#F28C52>[和平部]</color> {0}装甲车队残部已重新上路流窜。",
                ["Cleared"] = "<color=#F28C52>[和平部]</color> 捷报：{0}装甲车队已被彻底和平化！维和先锋享有 {1} 分钟战利品收缴权。",
                ["Ended"] = "<color=#F28C52>[和平部]</color> {0}装甲车队战情归档：{1}。",
                ["EndWipe"] = "新档重置",
                ["EndUnload"] = "插件重载",
                ["EndAdmin"] = "管理员终止",
                ["EndSpawnFail"] = "生成失败",
                ["EndRoadEnd"] = "抵达路段终点撤离",
                ["EndGuardInit"] = "守军初始化超时",
                ["EndPatrolCap"] = "巡逻超时撤离",
                ["EndLootDone"] = "搜刮时间结束"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Tier.normal"] = "Обычный",
                ["Tier.elite"] = "Элитный",
                ["Tier.heavy"] = "Тяжёлый",
                ["Tier.hell"] = "Адский",
                ["PreAnnounce"] = "<color=#F28C52>[Министерство мира]</color> Срочная сводка! Через {1} мин на главную дорогу выйдет незаконный бронеконвой [{0}]. Жителям-патриотам надлежит подготовить тяжёлое вооружение.",
                ["PatrolStarted"] = "<color=#F28C52>[Министерство мира]</color> Незаконный бронеконвой [{0}] вторгся в комплекс! Первый удар закрепит конвой за командой. Уничтожьте всех врагов, чтобы открыть ящики (основных — {1}, на крышах машин — {2}).",
                ["ClaimTerrainBlocked"] = "Здесь дорога слишком узкая для высадки охраны. Конвой едет дальше — атакуйте на более широком участке.",
                ["ClaimDeployFailed"] = "Высадка охраны не удалась. Конвой продолжает патруль — попробуйте ещё раз чуть позже.",
                ["Claimed"] = "<color=#F28C52>[Министерство мира]</color> Бронеконвой [{0}] перехвачен! В радиусе {1} м введено военное положение. Для изъятия груза уничтожьте всех противников.",
                ["Released"] = "<color=#F28C52>[Министерство мира]</color> Оцепление снято. Бронеконвой [{0}] снова в пути. Потери противника восполнению не подлежат.",
                ["AbandonReboarding"] = "<color=#F28C52>[Министерство мира]</color> Команда слишком долго отсутствовала. Уцелевшие бойцы бронеконвоя [{0}] возвращаются в машины. Потери противника сохраняются.",
                ["Reboarded"] = "<color=#F28C52>[Министерство мира]</color> Уцелевшие силы бронеконвоя [{0}] снова вышли на маршрут.",
                ["Cleared"] = "<color=#F28C52>[Министерство мира]</color> Победа! Бронеконвой [{0}] полностью умиротворён. Команде отводится {1} мин на изъятие трофеев.",
                ["Ended"] = "<color=#F28C52>[Министерство мира]</color> Сводка по бронеконвою [{0}] сдана в архив: {1}.",
                ["EndWipe"] = "вайп карты",
                ["EndUnload"] = "перезапуск события",
                ["EndAdmin"] = "операцию прекратила администрация",
                ["EndSpawnFail"] = "не удалось сформировать конвой",
                ["EndRoadEnd"] = "достигнут конец дороги",
                ["EndGuardInit"] = "охрана не заступила на пост в срок",
                ["EndPatrolCap"] = "истекло время патруля",
                ["EndLootDone"] = "срок изъятия трофеев истёк"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            string fmt = lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
            return args == null || args.Length == 0 ? fmt : string.Format(CultureInfo.InvariantCulture, fmt, args);
        }

        private string TierLabel(BasePlayer player, string tierKey)
        {
            string key = "Tier." + (tierKey ?? string.Empty);
            string val = Msg(player, key);
            if (!string.IsNullOrEmpty(val) && val != key) return val;
            return settings.Tiers.TryGetValue(tierKey ?? string.Empty, out TierConfig tc) ? tc.Name : (tierKey ?? string.Empty);
        }

        private void BroadcastKey(string key, Func<BasePlayer, object[]> argsFactory)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected) continue;
                SendReply(p, Msg(p, key, argsFactory != null ? argsFactory(p) : null));
            }
        }

        private bool activeHooksSubscribed = true;
        private bool entityKillHookSubscribed = true;

        private static readonly string[] ActiveHookNames =
        {
            nameof(OnBradleyApcThink),
            nameof(OnPlayerAttack),
            nameof(CanEntityTakeDamage),
            nameof(OnEntityTakeDamage),
            nameof(OnEntityDeath),
            nameof(OnPatrolHelicopterKill),
            nameof(OnEntitySpawned),
            nameof(OnCorpsePopulate),
            nameof(OnNpcTarget),
            nameof(CanEntityBeTargeted),
            nameof(OnTurretTarget),
            nameof(CanHelicopterTarget),
            nameof(CanHelicopterStrafeTarget),
            nameof(OnHelicopterTarget),
            nameof(CanHackCrate),
            nameof(CanMountEntity),
            nameof(CanPickupEntity),
            nameof(OnVendingShopOpen)
        };

        private void SetActiveHooks(bool enabled)
        {
            if (activeHooksSubscribed != enabled)
            {
                activeHooksSubscribed = enabled;
                for (int i = 0; i < ActiveHookNames.Length; i++)
                {
                    if (enabled) Subscribe(ActiveHookNames[i]);
                    else Unsubscribe(ActiveHookNames[i]);
                }
            }
            SyncEntityKillHook();
        }

        private void SyncEntityKillHook()
        {
            bool shouldSubscribe = !unloading && (active != null || ownedEntities.Count > 0 || historicalCorpseClaims.Count > 0);
            if (entityKillHookSubscribed == shouldSubscribe) return;
            entityKillHookSubscribed = shouldSubscribe;
            if (shouldSubscribe) Subscribe(nameof(OnEntityKill));
            else Unsubscribe(nameof(OnEntityKill));
        }

        private void Init()
        {
            instance = this;
        }

        private void OnServerInitialized()
        {
            instance = this;
            unloading = false;
            SetActiveHooks(false);
            LoadStore();
            BuildProjectileContactMask();
            InstallPatches();
            StartPhysicsDriver();

            EventCore?.Call("SetEventFireLifetime", EventTag, settings.Schedule.FireLifetimeSeconds);

            mainTimer = timer.Every(1f, TickMain);
            bossTimer = timer.Every(0.5f, TickBosses);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
        }

        private void OnNewSave(string filename)
        {
            EndActiveConvoy("EndWipe", true);
            if (dataLoadFailed)
            {
                PrintError("ConvoyEvent dataLoadFailed write-lock active; skipping OnNewSave reset to protect disk file.");
                return;
            }
            store = CreateFreshStore();
            dirty = true;
            SaveStore(true);
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void Unload()
        {
            unloading = true;
            ready = false;

            try
            {
                mainTimer?.Destroy();
                mainTimer = null;
                bossTimer?.Destroy();
                bossTimer = null;
                saveTimer?.Destroy();
                saveTimer = null;

                try
                {
                    EndActiveConvoy("EndUnload", true);
                }
                catch (Exception ex)
                {
                    PrintError("ConvoyEvent EndActiveConvoy failed during Unload: " + ex.Message);
                }

                try
                {
                    CleanupHistoricalCorpses();
                    RestoreAllContacts();
                    ClearCombatZone();
                }
                catch (Exception ex)
                {
                    PrintError("ConvoyEvent cleanup failed during Unload: " + ex.Message);
                }

                SaveStore(false);
            }
            finally
            {
                if (driveObject != null)
                {
                    UnityEngine.Object.Destroy(driveObject);
                    driveObject = null;
                }
                physicsDriver = null;

                if (harmony != null)
                {
                    harmony.UnpatchAll(PatchId);
                    harmony = null;
                }

                EventCore?.Call("CleanupEvent", EventTag, true);

                ownedEntities.Clear();
                vendorIds.Clear();
                boardedNpcIds.Clear();
                dismountedNpcIds.Clear();
                activeTanks.Clear();
                activeHelis.Clear();
                bossDeathWindows.Clear();
                activeCrates.Clear();
                historicalCorpseClaims.Clear();
                currentBossDeath = null;
                instance = null;
            }
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin != null && plugin.Name == "EventCore")
            {
                EventCore?.Call("SetEventFireLifetime", EventTag, settings.Schedule.FireLifetimeSeconds);
            }
        }

        private void LoadStore()
        {
            dataLoadFailed = false;
            string wipeId = SaveRestore.WipeId ?? string.Empty;
            StoreData loaded = null;
            bool fileExists = Interface.Oxide.DataFileSystem.ExistsDatafile(Name);

            if (fileExists)
            {
                try
                {
                    loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                }
                catch (Exception ex)
                {
                    dataLoadFailed = true;
                    PrintError("Failed to read existing ConvoyEvent data file; activating write-lock to prevent overwriting disk file: " + ex.Message);
                    store = CreateFreshStore();
                    return;
                }

                if (loaded == null)
                {
                    dataLoadFailed = true;
                    PrintError("Existing ConvoyEvent data file deserialized to null; activating write-lock to prevent overwriting disk file.");
                    store = CreateFreshStore();
                    return;
                }
            }

            bool sameWipe = loaded != null
                && !string.IsNullOrEmpty(wipeId)
                && loaded.WipeId == wipeId
                && loaded.Seed == World.Seed
                && loaded.WorldSize == World.Size;

            store = sameWipe ? loaded : CreateFreshStore();
            if (string.IsNullOrEmpty(store.NextTier) || !settings.Tiers.ContainsKey(store.NextTier))
            {
                store.NextTier = PickWeightedTier();
                dirty = true;
            }
            if (store.NextSpawnUnix <= 0)
            {
                ScheduleNextRun();
            }
            if (!sameWipe) dirty = true;
        }

        private StoreData CreateFreshStore()
        {
            long now = NowUnix();
            int delay = UnityEngine.Random.Range(settings.Schedule.MinIntervalSeconds, settings.Schedule.MaxIntervalSeconds + 1);
            return new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size,
                NextSpawnUnix = now + delay,
                NextTier = PickWeightedTier(),
                Announced = false
            };
        }

        private void SaveStore(bool force)
        {
            if (dataLoadFailed || store == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, store);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save ConvoyEvent data: " + ex.Message);
            }
        }

        private void ScheduleNextRun()
        {
            if (store == null) return;
            long now = NowUnix();
            int delay = UnityEngine.Random.Range(settings.Schedule.MinIntervalSeconds, settings.Schedule.MaxIntervalSeconds + 1);
            store.NextSpawnUnix = now + delay;
            store.NextTier = PickWeightedTier();
            store.Announced = false;
            dirty = true;
        }

        private string PickWeightedTier()
        {
            int total = 0;
            foreach (string key in TierOrder)
            {
                if (settings.AutomaticTierWeights.TryGetValue(key, out int w) && w > 0)
                {
                    total += w;
                }
            }
            if (total <= 0) return "normal";

            int roll = UnityEngine.Random.Range(0, total);
            int acc = 0;
            foreach (string key in TierOrder)
            {
                if (!settings.AutomaticTierWeights.TryGetValue(key, out int w) || w <= 0) continue;
                acc += w;
                if (roll < acc) return key;
            }
            return "normal";
        }

        private bool IsCoreReady()
        {
            return ready && !unloading && EventCore != null && EventCore.IsLoaded;
        }

        #endregion

        #region Minimal Guarded Harmony Patches

        private void InstallPatches()
        {
            harmony = new Harmony(PatchId);
            try
            {
                PatchMethod(
                    AccessTools.Method(typeof(TravellingVendor), "OnAttacked", new[] { typeof(HitInfo) }),
                    nameof(VendorOnAttackedPrefix));

                PatchMethod(
                    AccessTools.Method(typeof(NPCPlayer), "ApplyInheritedVelocity", new[] { typeof(Vector3) }),
                    nameof(BoardedInheritedVelocityPrefix));
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(PatchId);
                harmony = null;
                PrintError("Failed to install ConvoyEvent Harmony patches: " + ex.Message);
            }
        }

        private void PatchMethod(MethodInfo target, string prefixName)
        {
            if (target == null)
            {
                PrintWarning("ConvoyEvent could not locate Harmony target for " + prefixName);
                return;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(AccessTools.Method(typeof(ConvoyEvent), prefixName)));
        }

        private static bool VendorOnAttackedPrefix(TravellingVendor __instance, HitInfo info)
        {
            ConvoyEvent plugin = instance;
            if (plugin == null || plugin.vendorIds.Count == 0 || __instance?.net == null) return true;
            if (!plugin.vendorIds.Contains(__instance.net.ID.Value)) return true;

            if (info?.InitiatorPlayer != null && !info.InitiatorPlayer.IsNpc)
            {
                plugin.TryClaim(info.InitiatorPlayer, __instance, info);
            }
            return false;
        }

        private static bool BoardedInheritedVelocityPrefix(NPCPlayer __instance)
        {
            ConvoyEvent plugin = instance;
            if (plugin == null || plugin.boardedNpcIds.Count == 0 || __instance?.net == null) return true;
            return !plugin.boardedNpcIds.Contains(__instance.net.ID.Value);
        }

        #endregion

        #region Console Commands

        [ConsoleCommand("convoyevent.start")]
        private void CmdStart(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (!IsCoreReady())
            {
                arg.ReplyWith("ConvoyEvent or EventCore is not ready.");
                return;
            }
            if (active != null)
            {
                arg.ReplyWith("A convoy event is already active (" + active.TierKey + ", phase=" + active.Phase + ").");
                return;
            }

            string tierKey = arg.HasArgs(1) ? arg.GetString(0).ToLowerInvariant() : (store?.NextTier ?? "normal");
            bool testSeam = arg.HasArgs(2) && arg.GetString(1).Equals("seam", StringComparison.OrdinalIgnoreCase);

            if (!settings.Tiers.ContainsKey(tierKey))
            {
                arg.ReplyWith("Unknown tier: " + tierKey + ". Valid tiers: normal, elite, heavy, hell.");
                return;
            }

            if (StartConvoy(tierKey, testSeam, out string error))
            {
                arg.ReplyWith("ConvoyEvent started: tier=" + tierKey + (testSeam ? " (seam test)" : string.Empty));
            }
            else
            {
                arg.ReplyWith("Failed to start ConvoyEvent: " + error);
            }
        }

        [ConsoleCommand("convoyevent.stop")]
        private void CmdStop(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (active == null)
            {
                arg.ReplyWith("No active convoy event.");
                return;
            }
            EndActiveConvoy("EndAdmin", true);
            arg.ReplyWith("ConvoyEvent stopped.");
        }

        [ConsoleCommand("convoyevent.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            long now = NowUnix();
            long inSeconds = store != null ? Math.Max(0L, store.NextSpawnUnix - now) : 0L;

            if (active == null)
            {
                arg.ReplyWith(
                    $"Ready={IsCoreReady()} Auto={settings.AutomaticScheduling} NextTier={store?.NextTier} " +
                    $"NextIn={inSeconds}s LastEnd={lastEndSummary}");
                return;
            }

            arg.ReplyWith(
                $"Active={active.Id} Tier={active.TierKey} Phase={active.Phase} Loop={active.IsLoop} " +
                $"Dist={active.Distance:0.0}/{active.Road?.Length ?? 0:0.0} Patrol={active.PatrolSeconds:0}s " +
                $"Cars={active.Cars.Count} AliveGuards={active.AliveEnemies.Count} " +
                $"Bosses={active.BossIds.Count - active.DefeatedBossIds.Count}/{active.BossIds.Count} " +
                $"Members={active.Members.Count} Center={active.Center}");
        }

        [ConsoleCommand("convoyevent.inspect")]
        private void CmdInspect(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (active == null)
            {
                arg.ReplyWith("No active convoy. LastDismount=" + lastDismountStatus);
                return;
            }

            arg.ReplyWith(
                $"Id={active.Id} Phase={active.Phase} DriveArmed={active.DriveArmed} " +
                $"DriveFault={active.DriveFault ?? "none"} Contacts={ownedContacts.Count} " +
                $"Boarded={boardedNpcIds.Count} Dismounted={dismountedNpcIds.Count} " +
                $"LastDismount={lastDismountStatus}");
        }

        [ConsoleCommand("convoyevent.reloadweights")]
        private void CmdReloadWeights(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            LoadConfig();
            if (store != null)
            {
                store.NextTier = PickWeightedTier();
                dirty = true;
            }
            arg.ReplyWith("Reloaded weights. NextTier=" + store?.NextTier);
        }

        #endregion

        #region Road Selection & Spawning

        private bool StartConvoy(string tierKey, bool testSeam, out string error)
        {
            error = null;
            if (!settings.Tiers.TryGetValue(tierKey, out TierConfig tier) || tier == null)
            {
                error = "Invalid tier config";
                return false;
            }

            if (!FindRoadStart(tier.Vehicles.Count, testSeam, out PathInterpolator road, out bool isLoop, out float startDist, out int dir))
            {
                error = "No clear road segment available";
                return false;
            }

            var run = new ActiveConvoy
            {
                Id = Guid.NewGuid().ToString("N"),
                TierKey = tierKey,
                Tier = tier,
                Phase = EventPhase.Preparing,
                Road = road,
                IsLoop = isLoop,
                Distance = startDist,
                TravelDirection = dir,
                LastTickAt = Time.realtimeSinceStartup,
                PreparingSince = Time.realtimeSinceStartup
            };

            active = run;
            SetActiveHooks(true);

            try
            {
                SpawnFormation(run);
                EventCore?.Call("SetEventFireLifetime", EventTag, settings.Schedule.FireLifetimeSeconds);
                RefreshOwnedContacts();
                UpdateMapMarker(true);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                PrintError("ConvoyEvent spawn failed: " + ex);
                EndActiveConvoy("EndSpawnFail", true);
                return false;
            }
        }

        private bool FindRoadStart(int carCount, bool testSeam, out PathInterpolator chosenRoad, out bool isLoop, out float startDist, out int dir)
        {
            chosenRoad = null;
            isLoop = false;
            startDist = 0f;
            dir = 1;

            if (TerrainMeta.Path == null) return false;

            float spacing = settings.Combat.VehicleSpacing;
            float minLength = Mathf.Max(200f, (carCount - 1) * spacing + 80f);

            var mainRoads = new List<PathList>();
            var otherRoads = new List<PathList>();

            List<PathList> rawMain = TerrainMainRoadsField?.GetValue(TerrainMeta.Path) as List<PathList>;
            if (rawMain != null)
            {
                foreach (PathList r in rawMain)
                {
                    if (r?.Path != null && r.Path.Length >= minLength) mainRoads.Add(r);
                }
            }
            List<PathList> rawAll = TerrainRoadsField?.GetValue(TerrainMeta.Path) as List<PathList>;
            if (rawAll != null)
            {
                foreach (PathList r in rawAll)
                {
                    if (r?.Path != null && r.Path.Length >= minLength && !mainRoads.Contains(r)) otherRoads.Add(r);
                }
            }

            if (mainRoads.Count == 0 && otherRoads.Count == 0) return false;

            for (int attempt = 0; attempt < 16; attempt++)
            {
                List<PathList> pool = (attempt < 10 && mainRoads.Count > 0) || otherRoads.Count == 0 ? mainRoads : otherRoads;
                PathList candidate = pool[UnityEngine.Random.Range(0, pool.Count)];
                PathInterpolator path = candidate.Path;
                bool loop = IsLoopRoad(path);

                if (testSeam && !loop) continue;

                int travelDir = testSeam ? -1 : (UnityEngine.Random.value < 0.5f ? 1 : -1);
                float dist;
                if (testSeam)
                {
                    dist = 25f;
                }
                else if (loop)
                {
                    dist = UnityEngine.Random.Range(0f, path.Length);
                }
                else
                {
                    float margin = (carCount - 1) * spacing + 20f;
                    dist = travelDir > 0 ? margin : (path.Length - margin);
                }

                if (!IsSpawnFootprintClear(path, loop, dist, travelDir, carCount)) continue;

                chosenRoad = path;
                isLoop = loop;
                startDist = dist;
                dir = travelDir;
                return true;
            }

            return false;
        }

        private static bool IsLoopRoad(PathInterpolator path)
        {
            return path != null
                && path.Circular
                && path.Length > 0f
                && path.MinIndex == path.DefaultMinIndex
                && path.MaxIndex == path.DefaultMaxIndex;
        }

        private bool IsSpawnFootprintClear(PathInterpolator path, bool isLoop, float startDist, int dir, int carCount)
        {
            float spacing = settings.Combat.VehicleSpacing;
            for (int i = 0; i < carCount; i++)
            {
                float along = CarDistance(startDist, dir, i, spacing);
                Vector3 pos = RoutePoint(path, isLoop, along);

                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p != null && !p.IsNpc && Vector3.Distance(p.transform.position, pos) < 8f) return false;
                }
                foreach (BasePlayer p in BasePlayer.sleepingPlayerList)
                {
                    if (p != null && !p.IsNpc && Vector3.Distance(p.transform.position, pos) < 8f) return false;
                }
            }
            return true;
        }

        private static float CarDistance(float leadDistance, int dir, int slot, float spacing)
        {
            return leadDistance - dir * slot * spacing;
        }

        private static float WrapDistance(PathInterpolator path, bool isLoop, float dist)
        {
            if (path == null || path.Length <= 0f) return 0f;
            if (!isLoop) return Mathf.Clamp(dist, 0f, path.Length);
            float m = dist % path.Length;
            return m < 0f ? m + path.Length : m;
        }

        private static Vector3 RoutePoint(PathInterpolator path, bool isLoop, float dist)
        {
            return path.GetPoint(WrapDistance(path, isLoop, dist));
        }

        private static Vector3 RouteTangent(PathInterpolator path, bool isLoop, float dist, int dir)
        {
            Vector3 t = path.GetTangent(WrapDistance(path, isLoop, dist)) * dir;
            t.y = 0f;
            return t.sqrMagnitude > 0.001f ? t.normalized : Vector3.forward;
        }

        private void SpawnFormation(ActiveConvoy run)
        {
            TierConfig tier = run.Tier;
            float spacing = settings.Combat.VehicleSpacing;
            Vector3 sum = Vector3.zero;

            // 1. Spawn vehicles
            for (int i = 0; i < tier.Vehicles.Count; i++)
            {
                string kind = tier.Vehicles[i];
                float along = CarDistance(run.Distance, run.TravelDirection, i, spacing);
                Vector3 pos = RoutePoint(run.Road, run.IsLoop, along) + Vector3.up * 0.4f;
                Vector3 tan = RouteTangent(run.Road, run.IsLoop, along, run.TravelDirection);
                Quaternion rot = Quaternion.LookRotation(tan);

                BaseEntity vehicle = SpawnConvoyVehicle(run, kind, pos, rot);
                if (vehicle == null || vehicle.net == null)
                {
                    throw new InvalidOperationException("Failed to spawn convoy vehicle slot " + i + " (" + kind + ")");
                }

                FreezeEntityBodies(vehicle);

                var carrier = new CarrierInfo
                {
                    NetId = vehicle.net.ID.Value,
                    Slot = i,
                    Kind = kind,
                    Entity = vehicle,
                    Body = vehicle.GetComponent<Rigidbody>(),
                    TargetPos = pos,
                    TargetRot = rot
                };
                run.Cars.Add(carrier);
                sum += pos;
            }

            run.Center = sum / run.Cars.Count;

            // 2. Spawn main HackableLockedCrates on transport / vendor vehicles
            var mainCarriers = new List<CarrierInfo>();
            foreach (CarrierInfo c in run.Cars)
            {
                if (c.Kind == "transport" || c.Kind == "vendor") mainCarriers.Add(c);
            }
            if (mainCarriers.Count == 0)
            {
                throw new InvalidOperationException("No transport or vendor carrier for main crates");
            }

            for (int i = 0; i < tier.MainCrates; i++)
            {
                CarrierInfo carrier = mainCarriers[i % mainCarriers.Count];
                int slot = i / mainCarriers.Count;
                Vector3 localPos = new Vector3(slot % 2 == 0 ? -0.7f : 0.7f, 1.5f, -1.4f - (slot / 2) * 1.5f);
                HackableLockedCrate crate = SpawnMainCrate(run, carrier, localPos);
                if (crate == null) throw new InvalidOperationException("Failed to spawn main crate " + i);
            }
            ReserveRewardSlots(run);

            // 3. Spawn guards (regular + heavy)
            int heavyWeaponIdx = 0;
            for (int i = 0; i < run.Cars.Count; i++)
            {
                CarrierInfo carrier = run.Cars[i];
                if (carrier.Kind == "tank") continue;

                int regCount = i < tier.RegularPerCar.Count ? tier.RegularPerCar[i] : 0;
                int heavyCount = i < tier.HeavyPerCar.Count ? tier.HeavyPerCar[i] : 0;
                int seat = 0;

                for (int r = 0; r < regCount; r++)
                {
                    SpawnGuard(run, carrier, seat++, false, settings.Combat.NormalWeapon);
                }
                for (int h = 0; h < heavyCount; h++)
                {
                    string weapon = settings.Combat.HeavyWeaponCycle[heavyWeaponIdx++ % settings.Combat.HeavyWeaponCycle.Count];
                    SpawnGuard(run, carrier, seat++, true, weapon);
                }
            }

            // 4. Spawn roof military crates (after guards so slot clearance knows guard positions)
            if (tier.MilitaryCrates > 0)
            {
                SpawnMilitaryCrates(run, tier.MilitaryCrates);
            }

            // 5. Spawn escort PatrolHelicopters
            for (int h = 0; h < tier.Helis; h++)
            {
                SpawnEscortHeli(run, h);
            }
        }

        private BaseEntity SpawnConvoyVehicle(ActiveConvoy run, string kind, Vector3 pos, Quaternion rot)
        {
            if (kind == "tank")
            {
                return SpawnConvoyTank(run, pos, rot);
            }

            string prefab;
            switch (kind)
            {
                case "bike": prefab = BikePrefab; break;
                case "sidecar": prefab = SidecarPrefab; break;
                case "vendor": prefab = TravellingVendor.PREFAB_PATH; break;
                case "transport": prefab = TransportPrefab; break;
                default: prefab = EscortPrefab; break;
            }

            BaseEntity entity = GameManager.server.CreateEntity(prefab, pos, rot);
            if (entity == null) return null;

            entity.enableSaving = false;

            if (entity is TravellingVendor preVendor)
            {
                preVendor.DoAI = false;
            }
            else if (entity is ModularCar preCar && ModularCarSpawnSettingsField != null)
            {
                ModularCarSpawnSettingsField.SetValue(preCar, new ModularCar.SpawnSettings { useSpawnSettings = false });
            }

            entity.Spawn();
            RegisterOwnedEntity(entity);

            if (entity is TravellingVendor vendor)
            {
                DisableTravellingVendor(vendor);
                vendorIds.Add(vendor.net.ID.Value);
            }
            else if (entity is ModularCar car)
            {
                PrepareModularCar(car, kind);
            }

            RegisterVehicleChildren(entity);
            return entity;
        }

        private void PrepareModularCar(ModularCar car, string kind)
        {
            if (car.Inventory?.ModuleContainer?.itemList != null)
            {
                var existing = new List<Item>(car.Inventory.ModuleContainer.itemList);
                foreach (Item mod in existing)
                {
                    car.Inventory.RemoveAndDestroy(mod);
                }
            }

            AddCarModule(car, "vehicle.1mod.cockpit.armored", 0);
            if (kind == "transport")
            {
                AddCarModule(car, "vehicle.2mod.flatbed", 1);
            }
            else
            {
                AddCarModule(car, "vehicle.2mod.passengers", 1);
            }
        }

        private static void AddCarModule(ModularCar car, string shortname, int socket)
        {
            Item item = ItemManager.CreateByName(shortname);
            if (item == null) throw new InvalidOperationException("Missing car module: " + shortname);
            if (!car.TryAddModule(item, socket))
            {
                item.RemoveFromContainer();
                item.Remove();
                throw new InvalidOperationException("Could not attach module " + shortname + " at socket " + socket);
            }
        }

        private void DisableTravellingVendor(TravellingVendor vendor)
        {
            vendor.DoAI = false;
            foreach (string methodName in VendorCancelInvokes)
            {
                vendor.CancelInvoke(methodName);
                CancelFacepunchInvokeByName(vendor, methodName);
            }
            NextTick(() =>
            {
                if (vendor == null || vendor.IsDestroyed) return;
                foreach (string methodName in VendorCancelInvokes)
                {
                    vendor.CancelInvoke(methodName);
                    CancelFacepunchInvokeByName(vendor, methodName);
                }
            });

            KillFieldEntity(vendor, VendorMarkerField);
            KillFieldEntity(vendor, VendorPreventBuildingField);

            foreach (NPCVendingMachine vm in vendor.GetComponentsInChildren<NPCVendingMachine>())
            {
                if (vm == null || vm.IsDestroyed) continue;
                vm.CancelInvoke();
                CancelAllFacepunchInvokes(vm);
                vm.sellOrders?.sellOrders?.Clear();
                vm.inventory?.Clear();
                vm.SetFlag(BaseEntity.Flags.Reserved4, false);
                vm.UpdateMapMarker(false);
                if (vm.net != null)
                {
                    vendorIds.Add(vm.net.ID.Value);
                }
                NPCVendingMachine capturedVm = vm;
                NextTick(() =>
                {
                    if (capturedVm == null || capturedVm.IsDestroyed) return;
                    capturedVm.CancelInvoke();
                    CancelAllFacepunchInvokes(capturedVm);
                    capturedVm.sellOrders?.sellOrders?.Clear();
                    capturedVm.inventory?.Clear();
                    capturedVm.SetFlag(BaseEntity.Flags.Reserved4, false);
                    capturedVm.UpdateMapMarker(false);
                });
            }

            foreach (TriggerPlayerForce t in vendor.GetComponentsInChildren<TriggerPlayerForce>())
            {
                if (t != null && t.gameObject != vendor.gameObject) t.gameObject.SetActive(false);
            }
            foreach (TriggerVehiclePush t in vendor.GetComponentsInChildren<TriggerVehiclePush>())
            {
                if (t != null && t.gameObject != vendor.gameObject) t.gameObject.SetActive(false);
            }
        }

        private static void CancelFacepunchInvokeByName(Behaviour sender, string methodName)
        {
            if (sender == null || string.IsNullOrEmpty(methodName)) return;
            var invokes = Facepunch.Pool.Get<List<InvokeAction>>();
            try
            {
                InvokeHandler.FindInvokes(sender, invokes);
                for (int i = 0; i < invokes.Count; i++)
                {
                    Action action = invokes[i].action;
                    if (action != null && string.Equals(action.Method.Name, methodName, StringComparison.Ordinal))
                    {
                        InvokeHandler.CancelInvoke(sender, action);
                    }
                }
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref invokes);
            }
        }

        private static void CancelAllFacepunchInvokes(Behaviour sender)
        {
            if (sender == null) return;
            var invokes = Facepunch.Pool.Get<List<InvokeAction>>();
            try
            {
                InvokeHandler.FindInvokes(sender, invokes);
                for (int i = 0; i < invokes.Count; i++)
                {
                    Action action = invokes[i].action;
                    if (action != null)
                    {
                        InvokeHandler.CancelInvoke(sender, action);
                    }
                }
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref invokes);
            }
        }

        private static void KillFieldEntity(object target, FieldInfo field)
        {
            if (field == null) return;
            BaseEntity ent = field.GetValue(target) as BaseEntity;
            if (ent != null && !ent.IsDestroyed) ent.Kill();
            field.SetValue(target, null);
        }

        private void RegisterVehicleChildren(BaseEntity car)
        {
            foreach (BaseEntity child in car.GetComponentsInChildren<BaseEntity>())
            {
                if (child == null || child.IsDestroyed || child.net == null || ReferenceEquals(child, car)) continue;
                BasePlayer playerParent = child.GetComponentInParent<BasePlayer>();
                if (playerParent != null && !playerParent.IsNpc) continue;
                RegisterOwnedEntity(child);
            }
        }

        private BradleyAPC SpawnConvoyTank(ActiveConvoy run, Vector3 pos, Quaternion rot)
        {
            BradleyAPC tank = GameManager.server.CreateEntity(TankPrefab, pos, rot) as BradleyAPC;
            if (tank == null) return null;

            tank.DoAI = false;
            tank.ScientistSpawnCount = 0;
            tank.ScientistSpawns = new List<BradleyAPC.ScientistSpawnGroup>();
            tank.maxCratesToSpawn = settings.Combat.TankCrateCount;
            tank.enableSaving = false;

            DisableTankTriggers(tank);
            tank.Spawn();
            tank.CancelInvoke(tank.BuildingCheck);
            tank.CancelInvoke(tank.UpdateTargetList);
            tank.CancelInvoke(tank.UpdateTargetVisibilities);
            tank.StopAllCoroutines();
            tank.targetList.Clear();
            DisableTankTriggers(tank);

            foreach (WheelCollider wc in tank.GetComponentsInChildren<WheelCollider>(true))
            {
                if (wc != null) wc.enabled = false;
            }
            if (tank.myRigidBody != null)
            {
                tank.myRigidBody.isKinematic = true;
                tank.myRigidBody.useGravity = false;
            }

            tank.InitializeHealth(settings.Combat.TankHealth, settings.Combat.TankHealth);
            RegisterOwnedEntity(tank);

            ulong id = tank.net.ID.Value;
            run.BossIds.Add(id);
            activeTanks[id] = new TankState
            {
                NetId = id,
                Tank = tank,
                MaxAllowedHp = settings.Combat.TankHealth
            };
            return tank;
        }

        private static void DisableTankTriggers(BradleyAPC tank)
        {
            foreach (TriggerHurtEx t in tank.GetComponentsInChildren<TriggerHurtEx>(true))
            {
                t.damageEnabled = false;
                t.enabled = false;
                t.CancelInvoke();
                foreach (Collider c in t.GetComponents<Collider>())
                {
                    if (c.isTrigger) c.enabled = false;
                }
            }
            foreach (TriggerHurtNotChild t in tank.GetComponentsInChildren<TriggerHurtNotChild>(true))
            {
                t.enabled = false;
                t.CancelInvoke();
                if (t.triggerCollider != null) t.triggerCollider.enabled = false;
            }
        }

        private void SpawnEscortHeli(ActiveConvoy run, int slot)
        {
            float height = settings.Combat.EscortHeight + (slot % 2) * 8f;
            Vector3 offset = new Vector3(slot == 0 ? -40f : 40f, height, 30f);
            Vector3 spawnPos = run.Center + offset;

            PatrolHelicopter heli = GameManager.server.CreateEntity(HeliPrefab, spawnPos) as PatrolHelicopter;
            if (heli == null) throw new InvalidOperationException("Failed to spawn escort helicopter");

            heli.enableSaving = false;
            heli.maxCratesToSpawn = settings.Combat.HeliCrateCount;
            heli.Spawn();

            heli.InitializeHealth(settings.Combat.HeliHealth, settings.Combat.HeliHealth);
            ApplyHeliWeakspots(heli);

            PatrolHelicopterAI ai = heli.GetComponent<PatrolHelicopterAI>();
            if (ai == null)
            {
                heli.maxCratesToSpawn = 0;
                heli.Kill();
                throw new InvalidOperationException("Escort helicopter missing PatrolHelicopterAI");
            }

            // Override native offshore start position cleanly
            Vector3 initial = new Vector3(spawnPos.x, Mathf.Max(spawnPos.y, run.Center.y + height), spawnPos.z);
            heli.transform.position = initial;
            HeliLastPosField?.SetValue(ai, initial);
            HeliLastDirField?.SetValue(ai, Vector3.forward);
            HeliPushField?.SetValue(ai, Vector3.zero);

            RegisterOwnedEntity(heli);
            EventCore?.Call("SetHeliEscortMode", heli, true);

            ulong id = heli.net.ID.Value;
            run.BossIds.Add(id);
            activeHelis[id] = new HeliState
            {
                NetId = id,
                Heli = heli,
                Ai = ai,
                Slot = slot,
                OrbitCenter = run.Center,
                Angle = slot * Mathf.PI,
                LastTick = Time.realtimeSinceStartup,
                OrigMaxSpeed = ai.maxSpeed,
                OrigMaxRotation = ai.maxRotationSpeed,
                OrigCourseLerp = ai.courseAdjustLerpTime,
                OrigWindForce = ai.windForce
            };
        }

        private void ApplyHeliWeakspots(PatrolHelicopter heli)
        {
            if (heli.weakspots == null) return;
            for (int i = 0; i < heli.weakspots.Length; i++)
            {
                PatrolHelicopter.weakspot spot = heli.weakspots[i];
                if (spot == null) continue;
                bool isTail = i == 1;
                if (spot.bonenames != null)
                {
                    foreach (string bone in spot.bonenames)
                    {
                        if (bone != null && bone.IndexOf("tail", StringComparison.OrdinalIgnoreCase) >= 0) isTail = true;
                        else if (bone != null && bone.IndexOf("main", StringComparison.OrdinalIgnoreCase) >= 0) isTail = false;
                    }
                }
                float hp = isTail ? settings.Combat.HeliTailRotorHealth : settings.Combat.HeliMainRotorHealth;
                spot.maxHealth = hp;
                spot.health = hp;
            }
        }

        private void SpawnGuard(ActiveConvoy run, CarrierInfo carrier, int seatSlot, bool heavy, string weaponShortname)
        {
            string prefab = heavy ? HeavyNpcPrefab : NpcPrefab;
            ScientistNPC npc = GameManager.server.CreateEntity(prefab, carrier.Entity.transform.position + Vector3.up, Quaternion.identity) as ScientistNPC;
            if (npc == null) throw new InvalidOperationException("Failed to spawn scientist prefab: " + prefab);

            npc.enableSaving = false;
            npc.Spawn();

            float hp = heavy ? settings.Combat.HeavyNpcHealth : settings.Combat.NormalNpcHealth;
            npc.startHealth = hp;
            npc.InitializeHealth(hp, hp);

            if (npc.inventory?.containerBelt?.itemList != null)
            {
                var oldItems = new List<Item>(npc.inventory.containerBelt.itemList);
                foreach (Item old in oldItems)
                {
                    old.RemoveFromContainer();
                    old.Remove();
                }
                ItemManager.DoRemoves();
            }

            Item gun = ItemManager.CreateByName(weaponShortname);
            if (gun == null || !gun.MoveToContainer(npc.inventory.containerBelt))
            {
                gun?.Remove();
                npc.Kill();
                throw new InvalidOperationException("Could not equip NPC weapon: " + weaponShortname);
            }

            npc.UpdateActiveItem(gun.uid);
            npc.EquipWeapon();
            if (gun.GetHeldEntity() is BaseProjectile proj && proj.primaryMagazine != null)
            {
                proj.primaryMagazine.contents = proj.primaryMagazine.capacity;
                proj.SendNetworkUpdate();
            }

            RegisterOwnedEntity(npc);

            ulong id = npc.net.ID.Value;
            run.Guards[id] = new GuardInfo
            {
                NetId = id,
                Npc = npc,
                Carrier = carrier,
                SeatSlot = seatSlot,
                Heavy = heavy,
                Alive = true
            };
            run.AliveEnemies.Add(id);
        }

        private HackableLockedCrate SpawnMainCrate(ActiveConvoy run, CarrierInfo carrier, Vector3 localPos)
        {
            HackableLockedCrate crate = GameManager.server.CreateEntity(CratePrefab, carrier.Entity.transform.TransformPoint(localPos), carrier.Entity.transform.rotation) as HackableLockedCrate;
            if (crate == null) return null;

            crate.enableSaving = false;
            crate.shouldDecay = false;
            crate.shouldParent = false;
            crate.minSecondsBetweenRefresh = 0f;
            crate.maxSecondsBetweenRefresh = 0f;
            crate.OwnerID = 0UL;
            crate.Spawn();

            crate.CancelInvoke(crate.SpawnLoot);
            ConfigureHackableCrate(crate, false);
            BindCrateToCarrier(crate, carrier, localPos);
            RegisterOwnedEntity(crate);
            activeCrates.Add(crate.net.ID.Value);

            EventCore?.Call("ProtectLoot", crate, null, settings.Schedule.PatrolMaxSeconds + settings.Schedule.LootDurationSeconds, EventTag, run.Id, 0UL, true);

            run.MainCrates.Add(new CargoInfo
            {
                NetId = crate.net.ID.Value,
                Box = crate,
                Body = crate.GetComponent<Rigidbody>(),
                Carrier = carrier,
                LocalPos = localPos,
                LocalRot = Quaternion.identity,
                IsMilitary = false
            });
            return crate;
        }

        private void ReserveRewardSlots(ActiveConvoy run)
        {
            if (run.MainCrates.Count == 0) return;
            int free = 0;
            foreach (CargoInfo c in run.MainCrates)
            {
                if (c.Box?.inventory != null)
                {
                    free += Math.Max(0, c.Box.inventory.capacity - c.Box.inventory.itemList.Count);
                }
            }
            if (free < 2 && run.MainCrates[0].Box?.inventory != null)
            {
                run.MainCrates[0].Box.inventory.capacity += 2 - free;
                run.MainCrates[0].Box.inventory.MarkDirty();
            }
        }

        private void SpawnMilitaryCrates(ActiveConvoy run, int count)
        {
            var carriers = new List<CarrierInfo>();
            foreach (CarrierInfo c in run.Cars) if (c.Kind == "escort") carriers.Add(c);
            foreach (CarrierInfo c in run.Cars) if (c.Kind == "vendor") carriers.Add(c);
            foreach (CarrierInfo c in run.Cars) if (c.Kind == "transport") carriers.Add(c);
            if (carriers.Count == 0) return;

            for (int i = 0; i < count; i++)
            {
                LootContainer box = GameManager.server.CreateEntity(MilitaryPrefab, run.Center + Vector3.up * 3f, Quaternion.identity) as LootContainer;
                if (box == null) continue;

                box.enableSaving = false;
                box.minSecondsBetweenRefresh = 0f;
                box.maxSecondsBetweenRefresh = 0f;
                box.OwnerID = 0UL;
                box.Spawn();
                box.CancelInvoke(box.SpawnLoot);

                CarrierInfo chosen = null;
                Vector3 chosenLocal = Vector3.zero;
                for (int attempt = 0; attempt < carriers.Count; attempt++)
                {
                    CarrierInfo candidate = carriers[(i + attempt) % carriers.Count];
                    if (FindMilitaryRoofSpot(run, candidate, box, out Vector3 roofLocal))
                    {
                        chosen = candidate;
                        chosenLocal = roofLocal;
                        break;
                    }
                }

                if (chosen == null)
                {
                    box.Kill();
                    PrintWarning("ConvoyEvent skipped military crate " + (i + 1) + "/" + count + ": no clear roof spot found.");
                    continue;
                }

                BindCrateToCarrier(box, chosen, chosenLocal);
                box.isLootable = false;
                if (settings.MilitaryBonus.Enabled)
                {
                    AddMilitaryCrateBonus(box);
                }
                box.SendNetworkUpdate();

                RegisterOwnedEntity(box);
                activeCrates.Add(box.net.ID.Value);
                EventCore?.Call("ProtectLoot", box, null, settings.Schedule.PatrolMaxSeconds + settings.Schedule.LootDurationSeconds, EventTag, run.Id, 0UL, true);

                run.MilitaryCrates.Add(new CargoInfo
                {
                    NetId = box.net.ID.Value,
                    Box = box,
                    Body = box.GetComponent<Rigidbody>(),
                    Carrier = chosen,
                    LocalPos = chosenLocal,
                    LocalRot = Quaternion.identity,
                    IsMilitary = true
                });
            }
        }

        private bool FindMilitaryRoofSpot(ActiveConvoy run, CarrierInfo carrier, LootContainer box, out Vector3 bestLocal)
        {
            bestLocal = Vector3.zero;
            BaseEntity car = carrier.Entity;
            if (car == null || car.IsDestroyed) return false;

            var carColliders = new List<Collider>();
            foreach (Collider col in car.GetComponentsInChildren<Collider>())
            {
                if (col == null || !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger) continue;
                if (col.GetComponentInParent<BasePlayer>() != null || col.GetComponentInParent<LootContainer>() != null) continue;
                BaseEntity owner = col.GetComponentInParent<BaseEntity>();
                if (owner == car || owner?.GetParentEntity() == car)
                {
                    carColliders.Add(col);
                }
            }
            if (carColliders.Count == 0) return false;

            float halfX = box.bounds.extents.x;
            float halfZ = box.bounds.extents.z;
            Vector3[] sampleOffsets =
            {
                Vector3.zero,
                new Vector3(-halfX, 0f, -halfZ),
                new Vector3(-halfX, 0f, halfZ),
                new Vector3(halfX, 0f, -halfZ),
                new Vector3(halfX, 0f, halfZ)
            };

            bool found = false;
            float bestY = float.NegativeInfinity;
            float bestAbsZ = float.PositiveInfinity;

            for (float z = -3f; z <= 3f; z += 0.5f)
            {
                float minH = float.PositiveInfinity;
                float maxH = float.NegativeInfinity;
                bool allHit = true;

                for (int s = 0; s < sampleOffsets.Length; s++)
                {
                    Vector3 off = sampleOffsets[s];
                    Ray ray = new Ray(car.transform.TransformPoint(new Vector3(off.x, 7f, z + off.z)), -car.transform.up);
                    float top = float.NegativeInfinity;

                    for (int c = 0; c < carColliders.Count; c++)
                    {
                        if (carColliders[c].Raycast(ray, out RaycastHit hit, 9f) && Vector3.Dot(hit.normal, car.transform.up) >= 0.94f)
                        {
                            float localY = car.transform.InverseTransformPoint(hit.point).y;
                            if (localY > top) top = localY;
                        }
                    }

                    if (float.IsNegativeInfinity(top))
                    {
                        allHit = false;
                        break;
                    }
                    if (top < minH) minH = top;
                    if (top > maxH) maxH = top;
                }

                if (!allHit || minH < 0.7f || maxH > 6f || (maxH - minH) > 0.22f) continue;

                Vector3 local = new Vector3(-box.bounds.center.x, maxH - (box.bounds.center.y - box.bounds.extents.y) + 0.12f, z - box.bounds.center.z);
                if (!IsRoofSpotClear(run, carrier, box, local)) continue;

                if (local.y > bestY + 0.01f || (Mathf.Abs(local.y - bestY) <= 0.01f && Mathf.Abs(local.z) < bestAbsZ))
                {
                    found = true;
                    bestY = local.y;
                    bestAbsZ = Mathf.Abs(local.z);
                    bestLocal = local;
                }
            }

            return found;
        }

        private bool IsRoofSpotClear(ActiveConvoy run, CarrierInfo carrier, LootContainer box, Vector3 local)
        {
            Bounds candidate = new Bounds(local + box.bounds.center, box.bounds.size + Vector3.one * 0.16f);

            foreach (CargoInfo existing in run.MainCrates)
            {
                if (existing.Carrier == carrier && existing.Box != null && existing.Box != box)
                {
                    Bounds b = new Bounds(existing.LocalPos + existing.Box.bounds.center, existing.Box.bounds.size);
                    if (candidate.Intersects(b)) return false;
                }
            }
            foreach (CargoInfo existing in run.MilitaryCrates)
            {
                if (existing.Carrier == carrier && existing.Box != null && existing.Box != box)
                {
                    Bounds b = new Bounds(existing.LocalPos + existing.Box.bounds.center, existing.Box.bounds.size);
                    if (candidate.Intersects(b)) return false;
                }
            }
            foreach (GuardInfo guard in run.Guards.Values)
            {
                if (!guard.Alive || guard.Carrier != carrier) continue;
                Vector3 feet = BoardLocal(guard.SeatSlot);
                Bounds gb = new Bounds(feet + Vector3.up * 0.9f, new Vector3(1f, 1.8f, 1f));
                if (candidate.Intersects(gb)) return false;
            }
            return true;
        }

        private void AddMilitaryCrateBonus(LootContainer box)
        {
            if (box?.inventory == null) return;
            MilitaryBonusConfig bonus = settings.MilitaryBonus;
            List<string> pool = bonus.Components != null ? new List<string>(bonus.Components) : new List<string>();
            int picks = Mathf.Clamp(bonus.DistinctComponents, 0, pool.Count);

            box.inventory.capacity = Math.Max(box.inventory.capacity, box.inventory.itemList.Count + picks + 1);

            for (int i = 0; i < picks; i++)
            {
                int idx = UnityEngine.Random.Range(i, pool.Count);
                string chosen = pool[idx];
                pool[idx] = pool[i];

                int min = chosen == "techparts" ? bonus.TechPartsMinAmount : bonus.DefaultMinAmount;
                int max = chosen == "techparts" ? bonus.TechPartsMaxAmount : bonus.DefaultMaxAmount;
                int amount = UnityEngine.Random.Range(min, Math.Max(min, max) + 1);
                if (amount > 0)
                {
                    Item item = ItemManager.CreateByName(chosen, amount);
                    if (item != null && !item.MoveToContainer(box.inventory)) item.Remove();
                }
            }

            int fuel = UnityEngine.Random.Range(bonus.LowGradeFuelMin, Math.Max(bonus.LowGradeFuelMin, bonus.LowGradeFuelMax) + 1);
            if (fuel > 0)
            {
                Item fuelItem = ItemManager.CreateByName("lowgradefuel", fuel);
                if (fuelItem != null && !fuelItem.MoveToContainer(box.inventory)) fuelItem.Remove();
            }

            box.inventory.MarkDirty();
        }

        private static void BindCrateToCarrier(LootContainer box, CarrierInfo carrier, Vector3 localPos)
        {
            Rigidbody body = box.GetComponent<Rigidbody>();
            if (body != null)
            {
                if (!body.isKinematic)
                {
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
                body.useGravity = false;
                body.isKinematic = true;
            }

            box.SetParent(carrier.Entity, true, true);
            box.transform.localPosition = localPos;
            box.transform.localRotation = Quaternion.identity;
            if (body != null)
            {
                body.position = box.transform.position;
                body.rotation = box.transform.rotation;
            }
            box.syncPosition = true;
            box.SendNetworkUpdateImmediate();
        }

        private void ConfigureHackableCrate(HackableLockedCrate crate, bool open)
        {
            if (crate == null || crate.IsDestroyed) return;
            crate.CancelInvoke(crate.HackProgress);
            crate.CancelInvoke(crate.SpawnLoot);
            crate.shouldDecay = false;

            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(BaseEntity.Flags.Reserved1, false);
                flags.Set(BaseEntity.Flags.Reserved3, open);
                flags.Set(BaseEntity.Flags.Locked, false);
            }

            crate.isLootable = open;
            crate.SendNetworkUpdate();
            KillFieldEntity(crate, CrateMapMarkerField);
        }

        private static void FreezeEntityBodies(BaseEntity entity)
        {
            foreach (Rigidbody rb in entity.GetComponentsInChildren<Rigidbody>(true))
            {
                if (rb == null) continue;
                rb.useGravity = false;
                rb.isKinematic = true;
            }
        }

        private void RegisterOwnedEntity(BaseEntity entity)
        {
            if (entity == null || entity.IsDestroyed || entity.net == null) return;
            ownedEntities[entity.net.ID.Value] = entity;
            EventCore?.Call("RegisterEntity", entity, EventTag, 0UL, null, active?.Id);
        }

        #endregion

        #region Physics Driver & Contact Isolation

        private void StartPhysicsDriver()
        {
            if (driveObject != null) return;
            driveObject = new GameObject("ConvoyEvent_PhysicsDriver");
            physicsDriver = driveObject.AddComponent<ConvoyPhysicsDriver>();
            physicsDriver.Owner = this;
            physicsDriver.enabled = false;
        }

        private void SyncPhysicsDriver()
        {
            if (physicsDriver == null) return;
            bool shouldEnable = active != null && active.DriveArmed && active.Phase == EventPhase.Patrol;
            if (physicsDriver.enabled != shouldEnable)
            {
                physicsDriver.enabled = shouldEnable;
            }
        }

        private void BuildProjectileContactMask()
        {
            int keep = Rust.Layers.Mask.Physics_Projectile;
            foreach (string path in ContactProjectilePrefabs)
            {
                GameObject prefab = GameManager.server.FindPrefab(path);
                if (prefab == null) continue;
                foreach (Collider col in prefab.GetComponentsInChildren<Collider>(true))
                {
                    if (col != null && !col.isTrigger)
                    {
                        keep |= 1 << col.gameObject.layer;
                    }
                }
            }
            projectileContactMask = keep;
        }

        private void RefreshOwnedContacts()
        {
            if (active == null || projectileContactMask == 0) return;

            foreach (CarrierInfo carrier in active.Cars)
            {
                BaseEntity car = carrier.Entity;
                if (car == null || car.IsDestroyed) continue;

                foreach (Collider col in car.GetComponentsInChildren<Collider>(true))
                {
                    if (col == null) continue;
                    BasePlayer playerParent = col.GetComponentInParent<BasePlayer>();
                    if (playerParent != null && !playerParent.IsNpc) continue;

                    BaseEntity owner = playerParent ?? col.GetComponentInParent<BaseEntity>();
                    if (owner is HeldEntity held && held.GetOwnerPlayer() is ScientistNPC heldGuard && boardedNpcIds.Contains(heldGuard.net.ID.Value))
                    {
                        owner = heldGuard;
                    }
                    if (!ShouldIsolateContact(owner)) continue;

                    if (!ownedContacts.TryGetValue(col, out SavedContact saved))
                    {
                        saved = new SavedContact
                        {
                            Collider = col,
                            Owner = owner,
                            ExcludeLayers = col.excludeLayers,
                            Priority = col.layerOverridePriority
                        };
                        ownedContacts[col] = saved;
                    }

                    int exclusion = saved.ExcludeLayers | ~projectileContactMask;
                    if ((int)col.excludeLayers != exclusion) col.excludeLayers = exclusion;
                    if (col.layerOverridePriority != int.MaxValue) col.layerOverridePriority = int.MaxValue;
                }
            }

            var stale = new List<Collider>();
            foreach (KeyValuePair<Collider, SavedContact> pair in ownedContacts)
            {
                if (pair.Key == null || !ShouldIsolateContact(pair.Value.Owner)) stale.Add(pair.Key);
            }
            foreach (Collider key in stale)
            {
                RestoreContact(key);
            }
        }

        private bool ShouldIsolateContact(BaseEntity owner)
        {
            if (owner == null || owner.IsDestroyed || owner.net == null || active == null) return false;
            ulong id = owner.net.ID.Value;
            if (owner is ScientistNPC) return boardedNpcIds.Contains(id);
            return ownedEntities.ContainsKey(id);
        }

        private void RestoreGuardContacts(ScientistNPC npc)
        {
            if (npc == null || ownedContacts.Count == 0) return;
            var toRestore = new List<Collider>();
            foreach (KeyValuePair<Collider, SavedContact> pair in ownedContacts)
            {
                if (ReferenceEquals(pair.Value.Owner, npc)) toRestore.Add(pair.Key);
            }
            foreach (Collider col in toRestore) RestoreContact(col);
        }

        private void RestoreContact(Collider key)
        {
            if (!ownedContacts.TryGetValue(key, out SavedContact saved)) return;
            ownedContacts.Remove(key);
            if (saved.Collider != null)
            {
                saved.Collider.excludeLayers = saved.ExcludeLayers;
                saved.Collider.layerOverridePriority = saved.Priority;
            }
        }

        private void RestoreAllContacts()
        {
            foreach (SavedContact saved in ownedContacts.Values)
            {
                if (saved.Collider != null)
                {
                    saved.Collider.excludeLayers = saved.ExcludeLayers;
                    saved.Collider.layerOverridePriority = saved.Priority;
                }
            }
            ownedContacts.Clear();
        }

        private void DrivePatrol(float fixedDelta)
        {
            ActiveConvoy run = active;
            if (run == null || !run.DriveArmed || run.Phase != EventPhase.Patrol || run.Road == null)
            {
                SyncPhysicsDriver();
                return;
            }

            try
            {
                float dt = Mathf.Clamp(fixedDelta, 0f, 0.25f);
                float next = run.Distance + run.TravelDirection * settings.SpeedMetresPerSecond * dt;

                if (!run.IsLoop)
                {
                    if ((run.TravelDirection > 0 && next >= run.Road.Length - 10f)
                        || (run.TravelDirection < 0 && next <= 10f))
                    {
                        run.DriveFault = "EndRoadEnd";
                        run.DriveArmed = false;
                        SyncPhysicsDriver();
                        return;
                    }
                }
                else
                {
                    next = WrapDistance(run.Road, true, next);
                }

                float spacing = settings.Combat.VehicleSpacing;
                Vector3 sum = Vector3.zero;
                int aliveCars = 0;

                for (int i = 0; i < run.Cars.Count; i++)
                {
                    CarrierInfo carrier = run.Cars[i];
                    if (carrier.Kind == "tank" && run.DefeatedBossIds.Contains(carrier.NetId)) continue;
                    if (carrier.Entity == null || carrier.Entity.IsDestroyed || carrier.Body == null) continue;

                    float along = CarDistance(next, run.TravelDirection, carrier.Slot, spacing);
                    Vector3 tan = RouteTangent(run.Road, run.IsLoop, along, run.TravelDirection);
                    Vector3 pos = RoutePoint(run.Road, run.IsLoop, along) + Vector3.up * 0.4f;
                    Quaternion rot = Quaternion.LookRotation(tan);

                    carrier.TargetPos = pos;
                    carrier.TargetRot = rot;
                    carrier.Body.MovePosition(pos);
                    carrier.Body.MoveRotation(rot);

                    sum += pos;
                    aliveCars++;
                }

                MoveCargoList(run.MainCrates);
                MoveCargoList(run.MilitaryCrates);

                run.Distance = next;
                if (aliveCars > 0) run.Center = sum / aliveCars;
            }
            catch (Exception ex)
            {
                run.DriveFault = ex.Message;
                run.DriveArmed = false;
                SyncPhysicsDriver();
            }
        }

        private static void MoveCargoList(List<CargoInfo> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                CargoInfo c = list[i];
                if (c.Box == null || c.Box.IsDestroyed || c.Carrier == null) continue;
                Vector3 pos = c.Carrier.TargetPos + c.Carrier.TargetRot * c.LocalPos;
                Quaternion rot = c.Carrier.TargetRot * c.LocalRot;
                if (c.Body != null)
                {
                    c.Body.MovePosition(pos);
                    c.Body.MoveRotation(rot);
                }
                else
                {
                    c.Box.transform.localPosition = c.LocalPos;
                    c.Box.transform.localRotation = c.LocalRot;
                }
            }
        }

        #endregion

        #region Boarding, Dismounting & Combat Zone AI

        private static Vector3 BoardLocal(int slot)
        {
            return new Vector3(slot % 2 == 0 ? -0.65f : 0.65f, 1.5f, -1f - (slot / 2) * 0.65f);
        }

        private bool AreAllGuardsReadyForBoarding(ActiveConvoy run)
        {
            foreach (GuardInfo g in run.Guards.Values)
            {
                if (!g.Alive) continue;
                if (g.Npc == null || g.Npc.IsDestroyed || g.Npc.IsDead()) return false;
                if (g.Npc.Brain?.Navigator?.Agent == null) return false;
            }
            return true;
        }

        private bool BoardSurvivingGuards(ActiveConvoy run)
        {
            run.DriveArmed = false;
            SyncPhysicsDriver();
            boardedNpcIds.Clear();
            dismountedNpcIds.Clear();

            var usedSeats = new HashSet<BaseMountable>();
            foreach (GuardInfo g in run.Guards.Values)
            {
                if (!g.Alive) continue;
                ScientistNPC npc = g.Npc;
                BaseEntity vehicle = g.Carrier?.Entity;
                if (npc == null || npc.IsDestroyed || npc.IsDead() || vehicle == null || vehicle.IsDestroyed) continue;

                if (npc.Brain != null)
                {
                    npc.Brain.SetEnabled(false);
                    npc.Brain.Navigator?.Stop();
                    npc.Brain.Navigator?.ClearFacingDirectionOverride();
                    npc.Brain.enabled = false;
                    if (npc.Brain.Navigator?.Agent != null) npc.Brain.Navigator.Agent.enabled = false;
                }

                if (vehicle is Bike bike)
                {
                    BaseMountable seat = FindFreeBikeSeat(bike, npc, usedSeats);
                    if (seat != null)
                    {
                        usedSeats.Add(seat);
                        if (npc.GetMounted() != seat)
                        {
                            npc.GetMounted()?.DismountPlayer(npc, true);
                            seat.MountPlayer(npc);
                        }
                    }
                    else
                    {
                        npc.SetParent(vehicle, true);
                        npc.transform.localPosition = BoardLocal(g.SeatSlot);
                    }
                }
                else
                {
                    npc.GetMounted()?.DismountPlayer(npc, true);
                    npc.SetParent(vehicle, true);
                    npc.transform.localPosition = BoardLocal(g.SeatSlot);
                    npc.transform.localRotation = Quaternion.identity;
                }

                npc.SendNetworkUpdate();
                boardedNpcIds.Add(g.NetId);
            }

            ClearCombatZone();
            RefreshOwnedContacts();
            return true;
        }

        private static BaseMountable FindFreeBikeSeat(Bike bike, ScientistNPC npc, HashSet<BaseMountable> reserved)
        {
            BaseMountable[] seats = bike.GetComponentsInChildren<BaseMountable>();
            foreach (BaseMountable m in seats)
            {
                if (m != null && !m.IsDestroyed && !reserved.Contains(m) && m.GetMounted() == npc) return m;
            }
            foreach (BaseMountable m in seats)
            {
                if (m != null && !m.IsDestroyed && !reserved.Contains(m) && m.GetMounted() == null) return m;
            }
            return null;
        }

        private bool PlanGuardDismount(ActiveConvoy run, out Dictionary<GuardInfo, Vector3> landings)
        {
            landings = new Dictionary<GuardInfo, Vector3>();
            var reserved = new List<Vector3>();

            foreach (GuardInfo g in run.Guards.Values)
            {
                if (!g.Alive) continue;
                if (g.Npc == null || g.Npc.IsDestroyed || g.Npc.IsDead() || g.Carrier?.Entity == null)
                {
                    lastDismountStatus = "living guard or carrier missing";
                    return false;
                }

                if (!TryFindLandingSpot(run, g.Npc, g.Carrier.Entity, reserved, out Vector3 point))
                {
                    lastDismountStatus = "no safe landing for guard " + g.NetId + " near " + g.Carrier.Entity.transform.position;
                    return false;
                }

                landings[g] = point;
                reserved.Add(point);
            }

            lastDismountStatus = "planned=" + landings.Count;
            return true;
        }

        private static readonly Vector3[] NearDismountOffsets =
        {
            new Vector3(4, 0, 0), new Vector3(-4, 0, 0),
            new Vector3(4, 0, 3), new Vector3(-4, 0, 3),
            new Vector3(4, 0, -3), new Vector3(-4, 0, -3),
            new Vector3(6, 0, 0), new Vector3(-6, 0, 0),
            new Vector3(6, 0, 3), new Vector3(-6, 0, 3),
            new Vector3(8, 0, 0), new Vector3(-8, 0, 0)
        };

        private static readonly Vector3[] FallbackDismountOffsets =
        {
            new Vector3(12, 0, 0), new Vector3(-12, 0, 0),
            new Vector3(12, 0, 6), new Vector3(-12, 0, 6),
            new Vector3(12, 0, -6), new Vector3(-12, 0, -6),
            new Vector3(18, 0, 0), new Vector3(-18, 0, 0),
            new Vector3(18, 0, 12), new Vector3(-18, 0, 12),
            new Vector3(24, 0, 0), new Vector3(-24, 0, 0)
        };

        private bool TryFindLandingSpot(ActiveConvoy run, ScientistNPC npc, BaseEntity car, List<Vector3> reserved, out Vector3 point)
        {
            point = Vector3.zero;
            var agent = npc?.Brain?.Navigator?.Agent;
            if (agent == null) return false;

            float maxCenterDist = Mathf.Max(30f, settings.Combat.CombatZoneRadius - 10f);

            for (int pass = 0; pass < 2; pass++)
            {
                bool fallback = pass == 1;
                Vector3[] offsets = fallback ? FallbackDismountOffsets : NearDismountOffsets;
                float maxCarDist = fallback ? 30f : 12f;

                for (int i = 0; i < offsets.Length; i++)
                {
                    Vector3 candidate = car.transform.TransformPoint(offsets[i]);
                    if (!agent.SamplePosition(candidate, out NavMeshHit nav, 3f, false)) continue;

                    Vector3 pos = nav.position;
                    if (Vector3.Distance(pos, run.Center) > maxCenterDist) continue;
                    if (Vector3.Distance(pos, car.transform.position) > maxCarDist) continue;
                    if (WaterLevel.Test(pos + Vector3.up * 0.1f, true, true, npc)) continue;

                    if (!Physics.Raycast(pos + Vector3.up * 0.5f, Vector3.down, out RaycastHit ground, 1.5f, VehicleObstacleMask, QueryTriggerInteraction.Ignore))
                    {
                        continue;
                    }
                    if (ground.normal.y < 0.8f || Mathf.Abs(ground.point.y - pos.y) > 0.6f) continue;

                    bool tooClose = false;
                    for (int r = 0; r < reserved.Count; r++)
                    {
                        if (Vector3.Distance(reserved[r], pos) < 1.3f) { tooClose = true; break; }
                    }
                    if (tooClose) continue;

                    if (fallback)
                    {
                        bool nearPlayer = false;
                        foreach (BasePlayer p in BasePlayer.activePlayerList)
                        {
                            if (p != null && !p.IsNpc && Vector3.Distance(p.transform.position, pos) < 8f) { nearPlayer = true; break; }
                        }
                        if (nearPlayer) continue;
                    }

                    Collider[] overlaps = Physics.OverlapCapsule(pos + Vector3.up * 0.55f, pos + Vector3.up * 1.45f, 0.45f,
                        VehicleObstacleMask | DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                    bool blocked = false;
                    for (int o = 0; o < overlaps.Length; o++)
                    {
                        Collider col = overlaps[o];
                        if (col == null || col is TerrainCollider) continue;
                        if (col.GetComponentInParent<ScientistNPC>() == npc) continue;
                        blocked = true;
                        break;
                    }
                    if (blocked) continue;

                    point = pos;
                    return true;
                }
            }

            return false;
        }

        private bool DeployGuards(ActiveConvoy run, Dictionary<GuardInfo, Vector3> landings)
        {
            BuildCombatZone(run, landings);

            var deployed = new List<GuardInfo>();
            try
            {
                foreach (KeyValuePair<GuardInfo, Vector3> pair in landings)
                {
                    GuardInfo g = pair.Key;
                    ScientistNPC npc = g.Npc;
                    Vector3 pos = pair.Value;

                    npc.GetMounted()?.DismountPlayer(npc, true);
                    npc.SetParent(null, true);
                    RestoreGuardContacts(npc);
                    NormalizeGuardPosture(npc);
                    npc.Teleport(pos);

                    var agent = npc.Brain.Navigator.Agent;
                    agent.enabled = true;
                    if (!agent.Warp(pos) || !agent.isOnNavMesh)
                    {
                        throw new InvalidOperationException("NavMesh Warp failed for guard " + g.NetId);
                    }

                    npc.Brain.enabled = true;
                    npc.Brain.SetEnabled(true);
                    npc.Brain.Navigator.SetDestination(pos, BaseNavigator.NavigationSpeed.Normal);
                    npc.SendNetworkUpdate();

                    boardedNpcIds.Remove(g.NetId);
                    dismountedNpcIds.Add(g.NetId);
                    deployed.Add(g);

                    if (combatZone != null)
                    {
                        prevInfoZones[npc] = npc.VirtualInfoZone;
                        prevRoamLimits[npc] = npc.Brain.Navigator.MaxRoamDistanceFromHome;
                        npc.VirtualInfoZone = combatZone;
                        npc.Brain.Navigator.MaxRoamDistanceFromHome = settings.Combat.GuardRoamRadius;

                        float oldListen = npc.Brain.ListenRange;
                        float oldCached = SenseListenRangeField != null && npc.Brain.Senses != null
                            ? (float)SenseListenRangeField.GetValue(npc.Brain.Senses)
                            : oldListen;
                        npc.Brain.ListenRange = Mathf.Max(10f, oldListen);
                        if (SenseListenRangeField != null && npc.Brain.Senses != null)
                        {
                            SenseListenRangeField.SetValue(npc.Brain.Senses, npc.Brain.ListenRange);
                        }

                        Vector3 home = g.Carrier?.Entity != null ? g.Carrier.Entity.transform.position : pos;
                        npc.Brain.Events?.Memory?.Position?.Set(home, 4);

                        guardPosts[npc] = new GuardPost
                        {
                            Home = home,
                            Landing = pos,
                            OldListen = oldListen,
                            OldCachedListen = oldCached,
                            LastSeenEnemyAt = Time.realtimeSinceStartup
                        };

                        foreach (AIInformationZone z in AIInformationZone.zones.ToArray())
                        {
                            if (z != null && z != combatZone) z.UnregisterSleepableEntity(npc.Brain);
                        }
                        combatZone.RegisterSleepableEntity(npc.Brain);
                        ((IAISleepable)npc.Brain).WakeAI();
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                PrintWarning("ConvoyEvent guard dismount failed; rolling back to patrol: " + ex.Message);
                BoardSurvivingGuards(run);
                return false;
            }
        }

        private void BuildCombatZone(ActiveConvoy run, Dictionary<GuardInfo, Vector3> landings)
        {
            ClearCombatZone();
            if (landings.Count == 0) return;

            ScientistNPC sampler = null;
            foreach (GuardInfo g in landings.Keys) { sampler = g.Npc; break; }
            var agent = sampler?.Brain?.Navigator?.Agent;
            if (agent == null) return;

            var points = new List<Vector3>();
            Vector3[] deltas = { Vector3.zero, Vector3.right * 6f, Vector3.left * 6f, Vector3.forward * 6f, Vector3.back * 6f };

            foreach (Vector3 landing in landings.Values)
            {
                foreach (Vector3 d in deltas)
                {
                    if (agent.SamplePosition(landing + d, out NavMeshHit nav, 3f, false)
                        && Vector3.Distance(nav.position, run.BattleCenter) <= settings.Combat.CombatZoneRadius - 10f
                        && !WaterLevel.Test(nav.position + Vector3.up * 0.1f, true, true, sampler)
                        && IsSpaced(points, nav.position, 3f))
                    {
                        points.Add(nav.position);
                    }
                }
            }

            if (points.Count == 0) return;

            combatZoneRoot = new GameObject("ConvoyEvent_TacticalZone");
            combatZoneRoot.SetActive(false);
            combatZoneRoot.transform.position = run.BattleCenter;

            combatZone = combatZoneRoot.AddComponent<AIInformationZone>();
            combatZone.Virtual = true;
            combatZone.ShouldSleepAI = false;
            combatZone.UseCalculatedCoverDistances = false;
            float size = settings.Combat.CombatZoneRadius * 2f;
            combatZone.bounds = new Bounds(Vector3.zero, new Vector3(size, size, size));

            int covers = 0;
            foreach (Vector3 pt in points)
            {
                var moveObj = new GameObject("ConvoyMovePoint");
                moveObj.transform.SetParent(combatZoneRoot.transform, true);
                moveObj.transform.position = pt;
                moveObj.AddComponent<AIMovePoint>().radius = 0.5f;

                if (covers >= 64) continue;
                for (int dir = 0; dir < 8; dir++)
                {
                    Vector3 fwd = Quaternion.Euler(0f, dir * 45f, 0f) * Vector3.forward;
                    if (!Physics.Raycast(pt + Vector3.up, fwd, out RaycastHit hit, 2.5f, VehicleObstacleMask, QueryTriggerInteraction.Ignore)) continue;
                    if (hit.collider == null || hit.collider is TerrainCollider || hit.collider.GetComponentInParent<BasePlayer>() != null) continue;

                    var coverObj = new GameObject("ConvoyCoverPoint");
                    coverObj.transform.SetParent(combatZoneRoot.transform, true);
                    coverObj.transform.position = pt;
                    coverObj.transform.rotation = Quaternion.LookRotation(fwd);
                    coverObj.AddComponent<AICoverPoint>().coverDot = 0.35f;
                    covers++;
                    break;
                }
            }

            combatZoneRoot.SetActive(true);
            combatZone.Init();
        }

        private static bool IsSpaced(List<Vector3> points, Vector3 candidate, float minDist)
        {
            float sqr = minDist * minDist;
            for (int i = 0; i < points.Count; i++)
            {
                if ((points[i] - candidate).sqrMagnitude < sqr) return false;
            }
            return true;
        }

        private void ClearCombatZone()
        {
            foreach (KeyValuePair<ScientistNPC, AIInformationZone> pair in prevInfoZones)
            {
                ScientistNPC npc = pair.Key;
                if (npc == null || npc.IsDestroyed) continue;
                if (ReferenceEquals(npc.VirtualInfoZone, combatZone))
                {
                    if (npc.Brain != null) combatZone?.UnregisterSleepableEntity(npc.Brain);
                    npc.VirtualInfoZone = pair.Value;
                    if (prevRoamLimits.TryGetValue(npc, out float prevRoam) && npc.Brain?.Navigator != null)
                    {
                        npc.Brain.Navigator.MaxRoamDistanceFromHome = prevRoam;
                    }
                }
            }

            foreach (KeyValuePair<ScientistNPC, GuardPost> pair in guardPosts)
            {
                ScientistNPC npc = pair.Key;
                if (npc == null || npc.IsDestroyed || npc.Brain == null) continue;
                npc.Brain.ListenRange = pair.Value.OldListen;
                if (SenseListenRangeField != null && npc.Brain.Senses != null)
                {
                    SenseListenRangeField.SetValue(npc.Brain.Senses, pair.Value.OldCachedListen);
                }
            }

            guardPosts.Clear();
            prevInfoZones.Clear();
            prevRoamLimits.Clear();

            if (combatZoneRoot != null)
            {
                UnityEngine.Object.Destroy(combatZoneRoot);
                combatZoneRoot = null;
            }
            combatZone = null;
        }

        private static void NormalizeGuardPosture(ScientistNPC npc)
        {
            if (npc == null || npc.IsDestroyed) return;
            Vector3 euler = npc.transform.eulerAngles;
            npc.transform.rotation = Quaternion.Euler(0f, euler.y, 0f);
        }

        private void TickGuards(ActiveConvoy run, float rtNow)
        {
            if (run.Phase == EventPhase.Battle)
            {
                float maxDist = Mathf.Max(30f, settings.Combat.CombatZoneRadius - 10f);
                foreach (GuardInfo g in run.Guards.Values)
                {
                    if (!g.Alive || g.Npc == null || g.Npc.IsDestroyed || g.Npc.IsDead()) continue;
                    ScientistNPC npc = g.Npc;
                    NormalizeGuardPosture(npc);

                    if (!guardPosts.TryGetValue(npc, out GuardPost post)) continue;

                    float distFromCenter = Vector3.Distance(npc.transform.position, run.BattleCenter);
                    if (distFromCenter > maxDist)
                    {
                        npc.Brain?.Navigator?.SetDestination(post.Landing, BaseNavigator.NavigationSpeed.Fast);
                        continue;
                    }

                    BasePlayer target = FindNearestVisibleFighter(run, npc);
                    if (target != null)
                    {
                        post.LastSeenEnemyAt = rtNow;
                        post.StuckSince = 0f;
                        npc.Brain?.Senses?.Memory?.SetKnown(target, npc, npc.Brain.Senses);
                        npc.Brain?.Senses?.Memory?.SetLOS(target, true);
                    }
                    else if (rtNow - post.LastSeenEnemyAt > 4f)
                    {
                        float distToPost = Vector3.Distance(npc.transform.position, post.Landing);
                        if (distToPost > settings.Combat.GuardRoamRadius)
                        {
                            npc.Brain?.Navigator?.SetDestination(post.Landing, BaseNavigator.NavigationSpeed.Normal);
                            if (post.StuckSince <= 0f) post.StuckSince = rtNow;
                            else if (!post.TeleportRecovered && rtNow - post.StuckSince > 30f)
                            {
                                post.TeleportRecovered = true;
                                npc.Brain?.Navigator?.Agent?.Warp(post.Landing);
                            }
                        }
                        else
                        {
                            post.StuckSince = 0f;
                        }
                    }
                }
            }
            else if (run.Phase == EventPhase.Returning)
            {
                bool allClose = true;
                foreach (GuardInfo g in run.Guards.Values)
                {
                    if (!g.Alive || g.Npc == null || g.Npc.IsDestroyed || g.Npc.IsDead()) continue;
                    Vector3 carPos = g.Carrier?.Entity != null ? g.Carrier.Entity.transform.position : run.Center;
                    if (Vector3.Distance(g.Npc.transform.position, carPos) > 6f)
                    {
                        allClose = false;
                        g.Npc.Brain?.Navigator?.SetDestination(carPos, BaseNavigator.NavigationSpeed.Fast);
                    }
                }

                if (allClose || rtNow - run.ReturnStartedAt >= settings.Schedule.ReturnTimeoutSeconds)
                {
                    BoardSurvivingGuards(run);
                    run.Phase = EventPhase.Patrol;
                    run.DriveArmed = true;
                    SyncPhysicsDriver();
                    UpdateMapMarker(true);
                }
            }
        }

        private BasePlayer FindNearestVisibleFighter(ActiveConvoy run, ScientistNPC npc)
        {
            if (npc.Brain == null) return null;
            float range = npc.Brain.SenseRange;
            BasePlayer best = null;
            float bestSqr = range * range;

            foreach (ulong memberId in run.Members)
            {
                BasePlayer p = BasePlayer.FindByID(memberId);
                if (!IsFighter(run, p)) continue;
                float sqr = (p.transform.position - npc.transform.position).sqrMagnitude;
                if (sqr < bestSqr && npc.CanSeeTarget(p))
                {
                    bestSqr = sqr;
                    best = p;
                }
            }
            return best;
        }

        #endregion

        #region Main & Boss Ticks

        private void TickMain()
        {
            if (!IsCoreReady()) return;

            float rtNow = Time.realtimeSinceStartup;
            long unixNow = NowUnix();

            // Prune expired boss death windows
            if (bossDeathWindows.Count > 0)
            {
                var expired = new List<ulong>();
                foreach (KeyValuePair<ulong, BossDeathWindow> pair in bossDeathWindows)
                {
                    if (rtNow >= pair.Value.ExpiresAt) expired.Add(pair.Key);
                }
                foreach (ulong id in expired) bossDeathWindows.Remove(id);
            }

            if (active == null)
            {
                if (!settings.AutomaticScheduling || store == null) return;

                if (!store.Announced && settings.Schedule.PreAnnounceSeconds > 0
                    && unixNow >= store.NextSpawnUnix - settings.Schedule.PreAnnounceSeconds)
                {
                    store.Announced = true;
                    if (store.NextSpawnUnix < unixNow + settings.Schedule.PreAnnounceSeconds)
                    {
                        store.NextSpawnUnix = unixNow + settings.Schedule.PreAnnounceSeconds;
                    }
                    dirty = true;
                    BroadcastKey("PreAnnounce", p => new object[] { TierLabel(p, store.NextTier), settings.Schedule.PreAnnounceSeconds / 60 });
                }

                if (unixNow >= store.NextSpawnUnix)
                {
                    if (!StartConvoy(store.NextTier, false, out string err))
                    {
                        PrintWarning("Scheduled ConvoyEvent failed to start (" + err + "); retrying in 5 minutes.");
                        store.NextSpawnUnix = unixNow + 300;
                        dirty = true;
                    }
                }
                return;
            }

            ActiveConvoy run = active;
            float elapsed = Mathf.Clamp(rtNow - run.LastTickAt, 0f, 5f);
            run.LastTickAt = rtNow;

            if (run.Phase == EventPhase.Preparing)
            {
                if (AreAllGuardsReadyForBoarding(run))
                {
                    BoardSurvivingGuards(run);
                    run.Phase = EventPhase.Patrol;
                    run.DriveArmed = true;
                    SyncPhysicsDriver();
                    UpdateMapMarker(true);
                    BroadcastKey("PatrolStarted", p => new object[] { TierLabel(p, run.TierKey), run.Tier.MainCrates, run.MilitaryCrates.Count });
                }
                else if (rtNow - run.PreparingSince > 30f)
                {
                    EndActiveConvoy("EndGuardInit", true);
                }
                return;
            }

            if (run.Phase == EventPhase.Patrol)
            {
                if (!string.IsNullOrEmpty(run.DriveFault))
                {
                    EndActiveConvoy(run.DriveFault, false);
                    return;
                }

                run.PatrolSeconds += elapsed;
                if (run.PatrolSeconds >= settings.Schedule.PatrolMaxSeconds)
                {
                    EndActiveConvoy("EndPatrolCap", false);
                    return;
                }

                if (rtNow >= run.NextContactRefreshAt)
                {
                    RefreshOwnedContacts();
                    run.NextContactRefreshAt = rtNow + 5f;
                }

                if (!run.DriveArmed) run.DriveArmed = true;
                SyncPhysicsDriver();
            }
            else if (run.Phase == EventPhase.Battle)
            {
                TickGuards(run, rtNow);

                if (HasPresentFighter(run) || HasPendingBossCrash(run))
                {
                    run.AbsentSeconds = 0f;
                }
                else
                {
                    run.AbsentSeconds += elapsed;
                    if (run.AbsentSeconds >= settings.Schedule.AbandonTimeoutSeconds)
                    {
                        AbandonToReturning(run, rtNow);
                    }
                }

                TrySettleVictory(run);
            }
            else if (run.Phase == EventPhase.Returning)
            {
                TickGuards(run, rtNow);
            }
            else if (run.Phase == EventPhase.Looting)
            {
                if (rtNow >= run.LootUntilRealtime)
                {
                    EndActiveConvoy("EndLootDone", false);
                    return;
                }
            }

            if (rtNow - run.LastMarkerAt >= settings.Marker.UpdateIntervalSeconds)
            {
                UpdateMapMarker(false);
            }
        }

        private void TickBosses()
        {
            if (active == null || (activeTanks.Count == 0 && activeHelis.Count == 0)) return;
            ActiveConvoy run = active;
            float rtNow = Time.realtimeSinceStartup;
            bool inCombat = run.Phase == EventPhase.Battle;
            Vector3 anchor = inCombat ? run.BattleCenter : run.Center;

            // Update BradleyAPC target lists strictly from Fighters
            foreach (TankState ts in new List<TankState>(activeTanks.Values))
            {
                if (ts.Dead || ts.Tank == null || ts.Tank.IsDestroyed) continue;
                ts.Tank.targetList.Clear();
                if (!inCombat) continue;

                var candidates = new List<KeyValuePair<BasePlayer, float>>();
                foreach (ulong memberId in run.Members)
                {
                    BasePlayer p = BasePlayer.FindByID(memberId);
                    if (!IsFighter(run, p)) continue;
                    if (!ts.Tank.VisibilityTest(p)) continue;
                    candidates.Add(new KeyValuePair<BasePlayer, float>(p, Vector3.Distance(ts.Tank.transform.position, p.transform.position)));
                }
                candidates.Sort((a, b) => a.Value.CompareTo(b.Value));
                foreach (KeyValuePair<BasePlayer, float> c in candidates)
                {
                    ts.Tank.targetList.Add(new BradleyAPC.TargetInfo
                    {
                        entity = c.Key,
                        lastSeenPosition = c.Key.transform.position,
                        lastSeenTime = Time.time
                    });
                }
            }

            // Update PatrolHelicopter escort / combat leash / crash timeout
            foreach (HeliState hs in new List<HeliState>(activeHelis.Values))
            {
                if (hs.Dead) continue;
                if (hs.Heli == null || hs.Heli.IsDestroyed)
                {
                    MarkBossDefeated(run, hs.NetId);
                    hs.Dead = true;
                    continue;
                }

                PatrolHelicopterAI ai = hs.Ai;
                if (ai == null) continue;

                // Keep helicopter from natively retiring on age
                HeliSpawnTimeField?.SetValue(ai, Time.realtimeSinceStartup);

                if (ai.IsDead)
                {
                    if (!hs.Downed)
                    {
                        hs.Downed = true;
                        hs.DownedAt = rtNow;
                        HeliClearTargetsMethod?.Invoke(ai, null);
                        ai.leftGun?.ClearTarget();
                        ai.rightGun?.ClearTarget();
                    }
                    else if (rtNow - hs.DownedAt >= settings.Schedule.BossCrashTimeoutSeconds)
                    {
                        DetonateEscortHeli(run, hs, null);
                    }
                    continue;
                }

                if (inCombat)
                {
                    RestoreHeliEscortParams(ai, hs);
                    EventCore?.Call("SetHeliEscortMode", hs.Heli, false);

                    // Prune non-fighters from native target list
                    if (ai._targetList != null)
                    {
                        HashSet<BasePlayer> targetSet = HeliTargetSetField?.GetValue(ai) as HashSet<BasePlayer>;
                        for (int i = ai._targetList.Count - 1; i >= 0; i--)
                        {
                            BasePlayer target = ai._targetList[i]?.ply;
                            if (!IsFighter(run, target))
                            {
                                ai._targetList.RemoveAt(i);
                                if (target != null) targetSet?.Remove(target);
                            }
                        }
                    }

                    Vector3 horiz = hs.Heli.transform.position - anchor;
                    horiz.y = 0f;
                    if (horiz.sqrMagnitude > settings.Combat.HeliLeashRadius * settings.Combat.HeliLeashRadius)
                    {
                        HeliClearTargetsMethod?.Invoke(ai, null);
                        Vector3 dest = anchor + Vector3.up * settings.Combat.EscortHeight;
                        if (ai._currentState != PatrolHelicopterAI.aiState.MOVE)
                        {
                            ai.ExitCurrentState();
                            ai.State_Move_Enter(dest);
                        }
                        else
                        {
                            ai.SetTargetDestination(dest);
                        }
                    }
                }
                else
                {
                    ApplyHeliEscortOrbit(ai, hs, anchor, rtNow);
                }
            }
        }

        private void ApplyHeliEscortOrbit(PatrolHelicopterAI ai, HeliState hs, Vector3 anchor, float rtNow)
        {
            if (!hs.EscortControlled)
            {
                hs.OrbitCenter = anchor;
                hs.LastTick = rtNow;
                hs.EscortControlled = true;
                ai.maxSpeed = Mathf.Min(hs.OrigMaxSpeed, 18f);
                ai.maxRotationSpeed = Mathf.Min(hs.OrigMaxRotation, 1.5f);
                ai.rotationSpeed = Mathf.Min(ai.rotationSpeed, ai.maxRotationSpeed);
                ai.courseAdjustLerpTime = Mathf.Max(hs.OrigCourseLerp, 3f);
                ai.windForce = 0f;
                EventCore?.Call("SetHeliEscortMode", hs.Heli, true);
            }

            float dt = Mathf.Clamp(rtNow - hs.LastTick, 0f, 1f);
            hs.LastTick = rtNow;
            hs.OrbitCenter = Vector3.MoveTowards(hs.OrbitCenter, anchor, 12f * dt);
            hs.Angle = (hs.Angle + 0.2f * dt) % (2f * Mathf.PI);

            float height = settings.Combat.EscortHeight + (hs.Slot % 2) * 8f;
            float r = settings.Combat.EscortOrbitRadius;
            hs.OrbitTarget = hs.OrbitCenter + new Vector3(Mathf.Sin(hs.Angle) * r, height, Mathf.Cos(hs.Angle) * r);

            HeliClearTargetsMethod?.Invoke(ai, null);
            ai.ClearAimTarget();
            ai.interestZoneOrigin = hs.OrbitCenter;

            if (ai._currentState != PatrolHelicopterAI.aiState.ORBIT)
            {
                ai.ExitCurrentState();
                ai.State_Orbit_Enter(r);
            }
            ai.SetTargetDestination(hs.OrbitTarget, 2f, 1f);
            ai.targetThrottleSpeed = Mathf.Clamp(Vector3.Distance(hs.Heli.transform.position, hs.OrbitTarget) / 25f, 0.45f, 1f);
        }

        private static void RestoreHeliEscortParams(PatrolHelicopterAI ai, HeliState hs)
        {
            if (!hs.EscortControlled) return;
            ai.maxSpeed = hs.OrigMaxSpeed;
            ai.maxRotationSpeed = hs.OrigMaxRotation;
            ai.courseAdjustLerpTime = hs.OrigCourseLerp;
            ai.windForce = hs.OrigWindForce;
            hs.EscortControlled = false;
        }

        private bool HasPendingBossCrash(ActiveConvoy run)
        {
            foreach (HeliState hs in activeHelis.Values)
            {
                if (hs.Downed && !hs.Dead) return true;
            }
            return false;
        }

        #endregion

        #region Claim, Abandon, Victory & Cleanup

        private bool TryClaim(BasePlayer player, BaseEntity target, HitInfo hit)
        {
            ActiveConvoy run = active;
            if (run == null || run.Phase != EventPhase.Patrol || target == null || hit == null) return false;
            if (!IsRealAlivePlayer(player) || !ReferenceEquals(hit.Initiator, player)) return false;
            if (hit.damageTypes != null && hit.damageTypes.Total() <= 0f) return false;

            float rtNow = Time.realtimeSinceStartup;
            if (rtNow < run.NextDismountAttemptAt) return false;

            if (Vector3.Distance(player.transform.position, target.transform.position) > settings.Combat.ClaimMaxTargetDistance) return false;
            if (Vector3.Distance(player.transform.position, run.Center) > settings.Combat.ClaimMaxCenterDistance) return false;

            run.NextDismountAttemptAt = rtNow + 2f;

            if (!PlanGuardDismount(run, out Dictionary<GuardInfo, Vector3> landings))
            {
                SendReply(player, Msg(player, "ClaimTerrainBlocked"));
                return false;
            }

            run.DriveArmed = false;
            SyncPhysicsDriver();
            run.BattleCenter = run.Center;
            run.Members.Clear();
            HashSet<ulong> team = GetCurrentTeam(player.userID);
            foreach (ulong id in team) run.Members.Add(id);

            if (!DeployGuards(run, landings))
            {
                run.Members.Clear();
                run.DriveArmed = true;
                SyncPhysicsDriver();
                SendReply(player, Msg(player, "ClaimDeployFailed"));
                return false;
            }

            run.Phase = EventPhase.Battle;
            SyncPhysicsDriver();
            run.AbsentSeconds = 0f;

            RefreshNearbyTeamTurrets(run);
            UpdateMapMarker(true);
            BroadcastKey("Claimed", p => new object[] { TierLabel(p, run.TierKey), settings.Combat.CombatZoneRadius.ToString("0", CultureInfo.InvariantCulture) });
            return true;
        }

        private void AbandonToReturning(ActiveConvoy run, float rtNow)
        {
            run.Members.Clear();
            run.AbsentSeconds = 0f;
            EventCore?.Call("ClearEventFire", EventTag);

            foreach (TankState ts in activeTanks.Values)
            {
                if (ts.Tank != null && !ts.Tank.IsDestroyed) ts.Tank.targetList.Clear();
            }

            RefreshNearbyTeamTurrets(run);

            if (run.AliveEnemies.Count == 0)
            {
                BoardSurvivingGuards(run);
                run.Phase = EventPhase.Patrol;
                run.DriveArmed = true;
                SyncPhysicsDriver();
                UpdateMapMarker(true);
                BroadcastKey("Released", p => new object[] { TierLabel(p, run.TierKey) });
                return;
            }

            run.Phase = EventPhase.Returning;
            SyncPhysicsDriver();
            run.ReturnStartedAt = rtNow;
            UpdateMapMarker(true);
            BroadcastKey("AbandonReboarding", p => new object[] { TierLabel(p, run.TierKey) });
        }

        private void TrySettleVictory(ActiveConvoy run)
        {
            if (run == null || run.Phase != EventPhase.Battle) return;
            if (run.AliveEnemies.Count > 0) return;
            if (run.DefeatedBossIds.Count < run.BossIds.Count) return;

            EventCore?.Call("ClearEventFire", EventTag);

            if (!run.RewardsGranted)
            {
                GrantCompletionBonuses(run);
                run.RewardsGranted = true;
                foreach (ulong mid in run.Members)
                {
                    BasePlayer mp = BasePlayer.FindByID(mid);
                    if (IsFighter(run, mp)) run.XpParticipants.Add(mid);
                }
                if (run.XpParticipants.Count > 0)
                {
                    CatExperience?.Call("AwardEventXp", "convoy." + run.TierKey, run.XpParticipants, false);
                }
            }

            // Extend early boss crates/debris protection to match victory loot window
            EventCore?.Call("ExtendLootProtection", EventTag, settings.Schedule.LootDurationSeconds, true);

            // Unlock main & military crates for claiming team
            foreach (CargoInfo c in run.MainCrates)
            {
                if (c.Box is HackableLockedCrate hlc && !hlc.IsDestroyed)
                {
                    ConfigureHackableCrate(hlc, true);
                    EventCore?.Call("ProtectLoot", hlc, run.Members, settings.Schedule.LootDurationSeconds, EventTag, run.Id, 0UL, false);
                }
            }
            foreach (CargoInfo c in run.MilitaryCrates)
            {
                if (c.Box != null && !c.Box.IsDestroyed)
                {
                    c.Box.isLootable = true;
                    c.Box.SendNetworkUpdate();
                    EventCore?.Call("ProtectLoot", c.Box, run.Members, settings.Schedule.LootDurationSeconds, EventTag, run.Id, 0UL, false);
                }
            }

            run.Phase = EventPhase.Looting;
            SyncPhysicsDriver();
            run.LootUntilRealtime = Time.realtimeSinceStartup + settings.Schedule.LootDurationSeconds;
            UpdateMapMarker(true);

            int mins = Mathf.RoundToInt(settings.Schedule.LootDurationSeconds / 60f);
            BroadcastKey("Cleared", p => new object[] { TierLabel(p, run.TierKey), mins });
        }

        private void GrantCompletionBonuses(ActiveConvoy run)
        {
            EventCore?.Call("BeginRewardSpawn", EventTag);
            try
            {
                string outTier = run.Tier.OutputRewardTier;

                if (run.Tier.CardDropChance > 0f && UnityEngine.Random.value < run.Tier.CardDropChance
                    && OilRigWaves != null && OilRigWaves.IsLoaded)
                {
                    Item card = OilRigWaves.Call("CreateCard", outTier) as Item;
                    if (card != null && !InsertIntoAnyMainCrate(run, card))
                    {
                        card.Remove();
                    }
                }

                if (run.Tier.SignalDropChance > 0f && UnityEngine.Random.value < run.Tier.SignalDropChance
                    && HeliChallenge != null && HeliChallenge.IsLoaded)
                {
                    Item signal = HeliChallenge.Call("CreateSignal", outTier) as Item;
                    if (signal != null && !InsertIntoAnyMainCrate(run, signal))
                    {
                        signal.Remove();
                    }
                }

                if (CatRaidMe != null && CatRaidMe.IsLoaded)
                {
                    foreach (CargoInfo c in run.MainCrates)
                    {
                        if (c?.Box != null && !c.Box.IsDestroyed && c.Box.inventory != null)
                        {
                            CatRaidMe.Call("TryInjectEventDrop", c.Box.inventory, "convoy." + run.TierKey);
                            break;
                        }
                    }
                }
            }
            finally
            {
                EventCore?.Call("EndRewardSpawn", EventTag);
            }
        }

        private static bool InsertIntoAnyMainCrate(ActiveConvoy run, Item item)
        {
            foreach (CargoInfo c in run.MainCrates)
            {
                if (c.Box == null || c.Box.IsDestroyed || c.Box.inventory == null) continue;
                if (c.Box.inventory.itemList.Count >= c.Box.inventory.capacity) continue;
                if (item.MoveToContainer(c.Box.inventory, -1, false))
                {
                    c.Box.inventory.MarkDirty();
                    return true;
                }
            }
            return false;
        }

        private void EndActiveConvoy(string reason, bool maintenance)
        {
            ActiveConvoy run = active;
            if (run == null) return;

            active = null;
            run.DriveArmed = false;
            SyncPhysicsDriver();
            lastEndSummary = reason;

            ClearCombatZone();
            RestoreAllContacts();

            if (!string.IsNullOrEmpty(run.MarkerId))
            {
                EventCore?.Call("RemoveMarker", run.MarkerId);
                run.MarkerId = null;
            }

            EventCore?.Call("ClearEventFire", EventTag);

            // Kill vehicles, crates, NPCs, bosses
            foreach (CargoInfo c in run.MainCrates) SafeDestroyLoot(c.Box);
            foreach (CargoInfo c in run.MilitaryCrates) SafeDestroyLoot(c.Box);
            foreach (GuardInfo g in run.Guards.Values)
            {
                if (g.Npc != null && !g.Npc.IsDestroyed) g.Npc.Kill();
            }
            foreach (HeliState hs in activeHelis.Values)
            {
                if (hs.Heli != null && !hs.Heli.IsDestroyed)
                {
                    hs.Heli.maxCratesToSpawn = 0;
                    hs.Heli.Kill();
                }
            }
            foreach (TankState ts in activeTanks.Values)
            {
                if (ts.Tank != null && !ts.Tank.IsDestroyed)
                {
                    ts.Tank.maxCratesToSpawn = 0;
                    ts.Tank.Kill();
                }
            }
            foreach (CarrierInfo c in run.Cars)
            {
                if (c.Entity != null && !c.Entity.IsDestroyed)
                {
                    DetachNonNpcPlayers(c.Entity);
                    c.Entity.Kill();
                }
            }

            if (maintenance)
            {
                // Maintenance / unload policy: also clean any unprotected boss crates/debris & historical corpses
                var lootIds = EventCore?.Call("GetLootIdsByEvent", EventTag) as List<ulong>;
                if (lootIds != null)
                {
                    foreach (ulong id in lootIds)
                    {
                        BaseEntity ent = BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity;
                        SafeDestroyLoot(ent);
                    }
                }
                CleanupHistoricalCorpses();
                EventCore?.Call("CleanupEvent", EventTag, true);
            }
            else
            {
                EventCore?.Call("CleanupEvent", EventTag, false);
            }

            ownedEntities.Clear();
            vendorIds.Clear();
            boardedNpcIds.Clear();
            dismountedNpcIds.Clear();
            activeTanks.Clear();
            activeHelis.Clear();
            bossDeathWindows.Clear();
            activeCrates.Clear();
            currentBossDeath = null;
            SetActiveHooks(false);

            ScheduleNextRun();

            bool silentPatrolEnd = (reason == "EndPatrolCap" || reason == "EndRoadEnd") && run.Phase == EventPhase.Patrol;
            if (!unloading && !silentPatrolEnd)
            {
                BroadcastKey("Ended", p => new object[] { TierLabel(p, run.TierKey), Msg(p, reason) });
            }
        }

        private static void SafeDestroyLoot(BaseEntity entity)
        {
            if (entity == null || entity.IsDestroyed) return;
            if (entity is StorageContainer sc && sc.inventory != null)
            {
                sc.inventory.Clear();
                ItemManager.DoRemoves();
            }
            else if (entity is LootableCorpse corpse)
            {
                corpse.blockBagDrop = true;
                if (corpse.containers != null)
                {
                    foreach (ItemContainer c in corpse.containers) c?.Clear();
                    ItemManager.DoRemoves();
                }
            }
            else if (entity is DroppedItemContainer bag && bag.inventory != null)
            {
                bag.inventory.Clear();
                ItemManager.DoRemoves();
            }
            entity.Kill();
        }

        private void CleanupHistoricalCorpses()
        {
            foreach (ulong id in new List<ulong>(historicalCorpseClaims.Keys))
            {
                BaseEntity ent = BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity;
                SafeDestroyLoot(ent);
            }
            historicalCorpseClaims.Clear();
            SyncEntityKillHook();
        }

        private static void DetachNonNpcPlayers(BaseEntity root)
        {
            foreach (BasePlayer p in root.GetComponentsInChildren<BasePlayer>(true))
            {
                if (p == null || p.IsNpc) continue;
                p.GetMounted()?.DismountPlayer(p, true);
                p.SetParent(null, true);
            }
        }

        #endregion

        #region Native Combat, Loot & Turret Hooks (O(1) Early Exit)

        private object OnBradleyApcThink(BradleyAPC apc)
        {
            if (activeTanks.Count == 0 || apc?.net == null) return null;
            if (!activeTanks.TryGetValue(apc.net.ID.Value, out TankState ts)) return null;

            if (!ts.Dead)
            {
                if (ts.MaxAllowedHp <= 0f) ts.MaxAllowedHp = apc.MaxHealth();
                if (apc.health < ts.MaxAllowedHp)
                {
                    ts.MaxAllowedHp = apc.health;
                }
                else if (apc.health > ts.MaxAllowedHp + 0.01f)
                {
                    apc.SetHealth(ts.MaxAllowedHp);
                    apc.SendNetworkUpdate();
                }

                if (ts.MaxAllowedHp < apc.MaxHealth())
                {
                    apc.lastAttackedTime = Time.time;
                }
            }

            if (active != null && active.Phase == EventPhase.Battle && !ts.Dead)
            {
                BaseCombatEntity target = apc.targetList.Count > 0 ? apc.targetList[0].entity as BaseCombatEntity : null;
                MainGunTargetField?.SetValue(apc, target);
                apc.DoWeaponAiming();
                if (TurretAimVectorField?.GetValue(apc) is Vector3 aim)
                {
                    float now = Time.realtimeSinceStartup;
                    if (now - ts.LastAimSyncAt >= 0.2f && (aim - ts.LastSentAim).sqrMagnitude > 0.001f)
                    {
                        ts.LastSentAim = aim;
                        ts.LastAimSyncAt = now;
                        apc.SendNetworkUpdate();
                    }
                }
            }
            else
            {
                MainGunTargetField?.SetValue(apc, null);
            }
            return true;
        }

        private void OnPlayerAttack(BasePlayer attacker, HitInfo info)
        {
            if (active == null || active.Phase != EventPhase.Patrol || attacker == null || attacker.IsNpc) return;
            BaseEntity hitEnt = info?.HitEntity;
            if (hitEnt?.net == null || !ownedEntities.ContainsKey(hitEnt.net.ID.Value)) return;

            TryClaim(attacker, hitEnt, info);
        }

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit)
        {
            if (active == null || victim == null || hit == null) return null;
            return EvaluateDamage(victim, hit, false) == true ? (object)true : null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (active == null || victim == null || hit == null) return null;
            bool? decision = EvaluateDamage(victim, hit, true);
            if (decision == false)
            {
                hit.damageTypes.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                return true;
            }
            return null;
        }

        private bool? EvaluateDamage(BaseEntity victim, HitInfo hit, bool applyMountedScaling)
        {
            ActiveConvoy run = active;
            if (run == null) return null;

            bool victimOwned = IsOurEntity(victim);
            if (run.Phase == EventPhase.Looting) return victimOwned ? (bool?)false : null;

            if (victimOwned)
            {
                // Claim on direct player hit during Patrol
                if (run.Phase == EventPhase.Patrol && hit.InitiatorPlayer != null && !hit.InitiatorPlayer.IsNpc)
                {
                    TryClaim(hit.InitiatorPlayer, victim, hit);
                }

                // Vehicles, modules, crates are invulnerable
                ulong vid = victim.net?.ID.Value ?? 0UL;
                bool isGuard = run.Guards.ContainsKey(vid);
                bool isBoss = activeTanks.ContainsKey(vid) || activeHelis.ContainsKey(vid);
                if (!isGuard && !isBoss) return false;

                if (run.Phase != EventPhase.Battle) return false;

                // Player attack
                BasePlayer attacker = hit.InitiatorPlayer;
                if (attacker != null && !attacker.IsNpc)
                {
                    bool directOrHeli = ReferenceEquals(hit.Initiator, attacker)
                        || hit.Initiator is TimedExplosive
                        || hit.Initiator is BaseProjectile;
                    if (!IsFighter(run, attacker)) return false;

                    // Allow shooting heli out to HeliLeashRadius while player stands inside CombatZoneRadius
                    if (!activeHelis.ContainsKey(vid)
                        && Vector3.Distance(victim.transform.position, run.BattleCenter) > settings.Combat.CombatZoneRadius + 10f)
                    {
                        return false;
                    }

                    // Counter Rust's native 0.1x mounted NPC damage reduction (applied in HumanNPC.Hurt before OnEntityTakeDamage)
                    if (applyMountedScaling && isGuard && victim is ScientistNPC guardNpc && guardNpc.isMounted)
                    {
                        hit.damageTypes.ScaleAll(10f);
                    }
                    if (directOrHeli)
                    {
                        run.XpParticipants.Add(attacker.userID);
                        if (activeHelis.TryGetValue(vid, out HeliState hitHeli))
                        {
                            hitHeli.LastValidAttacker = attacker.userID;
                        }
                    }
                    return directOrHeli ? (bool?)true : false;
                }

                // Native PatrolHelicopter internal Generic hull damage (weakspot destruction / crash kill)
                if (activeHelis.TryGetValue(vid, out HeliState internalHeli)
                    && !internalHeli.Dead
                    && internalHeli.LastValidAttacker != 0UL
                    && IsHeliInternalGenericDamage(hit))
                {
                    return true;
                }

                // Team-owned player AutoTurret exception: Scientists ONLY (never tanks/helis)
                if (isGuard && hit.Initiator is AutoTurret turret && IsTeamPlayerTurret(run, turret))
                {
                    if (Vector3.Distance(victim.transform.position, run.BattleCenter) <= settings.Combat.CombatZoneRadius)
                    {
                        return true;
                    }
                }

                return false;
            }

            // Check if damage comes from our convoy enemies / bosses / rockets / fire
            if (!IsOurDamageSource(hit)) return null;

            if (run.Phase != EventPhase.Battle) return false;

            if (victim is BasePlayer player)
            {
                return IsFighter(run, player);
            }

            if (victim is BaseVehicle vehicle)
            {
                return vehicle.OwnerID != 0
                    && run.Members.Contains(vehicle.OwnerID)
                    && Vector3.Distance(vehicle.transform.position, run.BattleCenter) <= settings.Combat.CombatZoneRadius;
            }

            // Block all bystander, building, crate, corpse, debris damage
            return false;
        }

        private void OnEntityDeath(ScientistNPC npc, HitInfo info)
        {
            if (active == null || npc?.net == null) return;
            ulong id = npc.net.ID.Value;
            if (!active.Guards.TryGetValue(id, out GuardInfo guard) || !guard.Alive) return;

            guard.Alive = false;
            guard.DeathMembers = new HashSet<ulong>(active.Members);
            active.AliveEnemies.Remove(id);
            boardedNpcIds.Remove(id);
            dismountedNpcIds.Remove(id);
            RestoreGuardContacts(npc);

            UpdateMapMarker(false);
            TrySettleVictory(active);
        }

        private void OnEntityDeath(BradleyAPC tank, HitInfo info)
        {
            if (active == null || tank?.net == null) return;
            ulong id = tank.net.ID.Value;
            if (!activeTanks.TryGetValue(id, out TankState ts) || ts.Dead) return;

            ts.Dead = true;
            BeginBossDeathWindow(active, id, tank.transform.position, settings.Combat.TankCrateCount);
        }

        private object OnPatrolHelicopterKill(PatrolHelicopter heli, HitInfo info)
        {
            if (active == null || heli?.net == null) return null;
            ulong id = heli.net.ID.Value;
            if (!activeHelis.TryGetValue(id, out HeliState hs)) return null;

            if (hs.Dead || active.Phase != EventPhase.Battle) return true;

            bool validKill = hs.Downed;
            if (!validKill && info != null)
            {
                BasePlayer attacker = info.InitiatorPlayer;
                if (attacker != null && !attacker.IsNpc)
                {
                    bool directOrHeli = ReferenceEquals(info.Initiator, attacker)
                        || info.Initiator is TimedExplosive
                        || info.Initiator is BaseProjectile;
                    validKill = directOrHeli && IsFighter(active, attacker);
                }
                else if (hs.LastValidAttacker != 0UL && IsHeliInternalGenericDamage(info))
                {
                    validKill = true;
                }
            }
            if (!validKill) return true;

            DetonateEscortHeli(active, hs, info);
            return true;
        }

        private void DetonateEscortHeli(ActiveConvoy run, HeliState hs, HitInfo info)
        {
            if (run == null || hs == null || hs.Dead) return;
            hs.Dead = true;
            hs.Downed = false;

            PatrolHelicopter heli = hs.Heli;
            if (heli == null || heli.IsDestroyed)
            {
                MarkBossDefeated(run, hs.NetId);
                return;
            }

            if (hs.Ai != null)
            {
                HeliClearTargetsMethod?.Invoke(hs.Ai, null);
                hs.Ai.leftGun?.ClearTarget();
                hs.Ai.rightGun?.ClearTarget();
            }

            BeginBossDeathWindow(run, hs.NetId, heli.transform.position, settings.Combat.HeliCrateCount);
            HitInfo killInfo = info ?? new HitInfo(null, heli, Rust.DamageType.Generic, heli.MaxHealth(), heli.transform.position);
            heli.Die(killInfo);
        }

        private static bool IsHeliInternalGenericDamage(HitInfo hit)
        {
            return hit != null
                && hit.Initiator == null
                && hit.InitiatorPlayer == null
                && hit.Weapon == null
                && hit.WeaponPrefab == null
                && !hit.UseProtection
                && hit.damageTypes != null
                && hit.damageTypes.GetMajorityDamageType() == Rust.DamageType.Generic;
        }

        private static void UnlockAndExtinguishCrate(LootContainer crate)
        {
            if (crate == null || crate.IsDestroyed) return;
            if (crate is LockedByEntCrate locked) locked.SetLockingEnt(null);
            if (crate.children != null && crate.children.Count > 0)
            {
                for (int i = crate.children.Count - 1; i >= 0; i--)
                {
                    if (crate.children[i] is FireBall fire && !fire.IsDestroyed)
                    {
                        fire.Kill();
                    }
                }
            }
            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(BaseEntity.Flags.OnFire, false);
                flags.Set(BaseEntity.Flags.Locked, false);
            }
            crate.isLootable = true;
            crate.SendNetworkUpdateImmediate();
        }

        private void OnEntityDeath(PatrolHelicopter heli, HitInfo info)
        {
            if (active == null || heli?.net == null) return;
            ulong id = heli.net.ID.Value;
            if (!activeHelis.TryGetValue(id, out HeliState hs) || hs.Dead) return;

            hs.Dead = true;
            hs.Downed = false;
            BeginBossDeathWindow(active, id, heli.transform.position, settings.Combat.HeliCrateCount);
        }

        private void BeginBossDeathWindow(ActiveConvoy run, ulong bossId, Vector3 pos, int expectedCrates)
        {
            var window = new BossDeathWindow
            {
                BossId = bossId,
                EventId = run.Id,
                Position = pos,
                ExpectedCrates = expectedCrates,
                Members = new HashSet<ulong>(run.Members),
                ExpiresAt = Time.realtimeSinceStartup + 10f
            };
            bossDeathWindows[bossId] = window;
            currentBossDeath = window;
            EventCore?.Call("BeginRewardSpawn", EventTag);

            NextTick(() =>
            {
                if (ReferenceEquals(currentBossDeath, window)) currentBossDeath = null;
                EventCore?.Call("EndRewardSpawn", EventTag);
                if (active != null && active.Id == window.EventId)
                {
                    MarkBossDefeated(active, bossId);
                }
            });
        }

        private void MarkBossDefeated(ActiveConvoy run, ulong bossId)
        {
            if (run == null || !run.BossIds.Contains(bossId)) return;
            if (run.DefeatedBossIds.Add(bossId))
            {
                UpdateMapMarker(false);
                TrySettleVictory(run);
            }
        }

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (entity == null) return;
            if (bossDeathWindows.Count == 0 && currentBossDeath == null) return;

            BossDeathWindow window = MatchBossDeathWindow(entity.transform.position);
            if (window == null) return;

            if (entity is LootContainer crate)
            {
                string shortName = crate.ShortPrefabName ?? string.Empty;
                if (shortName.IndexOf("bradley_crate", StringComparison.OrdinalIgnoreCase) >= 0
                    || shortName.IndexOf("heli_crate", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    crate.OwnerID = 0UL;
                    crate.CancelInvoke(crate.SpawnLoot);
                    if (crate is LockedByEntCrate locked) locked.SetLockingEnt(null);
                    using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                    {
                        flags.Set(BaseEntity.Flags.OnFire, false);
                        flags.Set(BaseEntity.Flags.Locked, false);
                    }
                    crate.isLootable = true;
                    crate.SendNetworkUpdate();
                    NextTick(() => UnlockAndExtinguishCrate(crate));

                    window.CratesCaptured++;
                    EventCore?.Call("ProtectLoot", crate, window.Members, settings.Schedule.BossLootDurationSeconds, EventTag, window.EventId, 0UL, false);
                }
            }
            else if (entity is HelicopterDebris debris)
            {
                debris.OwnerID = 0UL;
                debris.OnCooledDown();
                EventCore?.Call("ProtectLoot", debris, window.Members, settings.Schedule.BossLootDurationSeconds, EventTag, window.EventId, 0UL, false);
            }
            else if (entity is FireBall fire)
            {
                // Extinguish boss-crate fire quickly so crates are immediately lootable
                fire.Invoke(fire.Extinguish, 0.5f);
            }
        }

        private BossDeathWindow MatchBossDeathWindow(Vector3 pos)
        {
            if (currentBossDeath != null) return currentBossDeath;
            float rtNow = Time.realtimeSinceStartup;
            foreach (BossDeathWindow w in bossDeathWindows.Values)
            {
                if (rtNow <= w.ExpiresAt && Vector3.Distance(w.Position, pos) <= 45f) return w;
            }
            return null;
        }

        private void OnCorpsePopulate(NPCPlayer npc, NPCPlayerCorpse corpse)
        {
            if (active == null || npc?.net == null || corpse?.net == null) return;
            if (!active.Guards.TryGetValue(npc.net.ID.Value, out GuardInfo guard)) return;

            HashSet<ulong> members = guard.DeathMembers ?? new HashSet<ulong>(active.Members);
            corpse.OwnerID = 0UL;
            historicalCorpseClaims[corpse.net.ID.Value] = members;
            SyncEntityKillHook();
            EventCore?.Call("ProtectLoot", corpse, members, settings.Schedule.LootDurationSeconds, EventTag, active.Id, 0UL, false);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (ownedEntities.Count == 0 && historicalCorpseClaims.Count == 0) return;
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            ownedEntities.Remove(id);
            vendorIds.Remove(id);
            boardedNpcIds.Remove(id);
            dismountedNpcIds.Remove(id);
            activeCrates.Remove(id);
            if (historicalCorpseClaims.Remove(id) && active == null && ownedEntities.Count == 0 && historicalCorpseClaims.Count == 0)
            {
                SyncEntityKillHook();
            }
        }

        private object OnNpcTarget(NPCPlayer npc, BaseEntity target)
        {
            if (active == null || npc?.net == null || !active.Guards.ContainsKey(npc.net.ID.Value)) return null;
            if (active.Phase != EventPhase.Battle || !IsFighter(active, target as BasePlayer)) return true;
            return null;
        }

        private object CanEntityBeTargeted(BaseEntity target, BaseEntity attacker)
        {
            if (active == null || target?.net == null) return null;
            if (!active.Guards.ContainsKey(target.net.ID.Value)) return null;
            if (!(attacker is AutoTurret turret)) return null;

            return active.Phase == EventPhase.Battle
                && IsTeamPlayerTurret(active, turret)
                && Vector3.Distance(target.transform.position, active.BattleCenter) <= settings.Combat.CombatZoneRadius;
        }

        private object OnTurretTarget(AutoTurret turret, BaseCombatEntity target)
        {
            if (active == null || target?.net == null || !active.Guards.ContainsKey(target.net.ID.Value)) return null;
            if (active.Phase == EventPhase.Battle
                && IsTeamPlayerTurret(active, turret)
                && Vector3.Distance(target.transform.position, active.BattleCenter) <= settings.Combat.CombatZoneRadius)
            {
                return null;
            }
            return true;
        }

        private object CanHelicopterTarget(PatrolHelicopterAI ai, BasePlayer player)
        {
            if (activeHelis.Count == 0 || ai?.helicopterBase?.net == null) return null;
            if (!activeHelis.TryGetValue(ai.helicopterBase.net.ID.Value, out HeliState hs)) return null;
            if (hs.Dead || hs.Downed || ai.IsDead || active == null || active.Phase != EventPhase.Battle || !IsFighter(active, player)) return false;
            return null;
        }

        private object CanHelicopterStrafeTarget(PatrolHelicopterAI ai, BasePlayer player)
        {
            return CanHelicopterTarget(ai, player);
        }

        private object OnHelicopterTarget(HelicopterTurret turret, BaseCombatEntity target)
        {
            if (activeHelis.Count == 0 || turret?._heliAI?.helicopterBase?.net == null) return null;
            if (!activeHelis.TryGetValue(turret._heliAI.helicopterBase.net.ID.Value, out HeliState hs)) return null;
            if (hs.Dead || hs.Downed || turret._heliAI.IsDead || active == null || active.Phase != EventPhase.Battle || !IsFighter(active, target as BasePlayer)) return true;
            return null;
        }

        private object CanHackCrate(BasePlayer player, HackableLockedCrate crate)
        {
            if (activeCrates.Count == 0 || crate?.net == null) return null;
            return activeCrates.Contains(crate.net.ID.Value) ? (object)false : null;
        }

        private object CanMountEntity(BasePlayer player, BaseMountable mount)
        {
            if (ownedEntities.Count == 0 || player == null || player.IsNpc) return null;
            return IsOurEntity(mount) ? (object)false : null;
        }

        private object CanPickupEntity(BasePlayer player, BaseEntity entity)
        {
            if (ownedEntities.Count == 0) return null;
            return IsOurEntity(entity) ? (object)false : null;
        }

        private object OnVendingShopOpen(NPCVendingMachine machine, BasePlayer player)
        {
            if (vendorIds.Count == 0 || machine?.net == null) return null;
            return vendorIds.Contains(machine.net.ID.Value) ? (object)false : null;
        }

        private object ShouldBLPopulate_Container(ulong id)
        {
            return activeCrates.Contains(id) ? (object)false : null;
        }

        private void RefreshNearbyTeamTurrets(ActiveConvoy run)
        {
            if (run == null || TriggerEnterMethod == null) return;
            var turrets = new List<AutoTurret>();
            Vis.Entities(run.BattleCenter, settings.Combat.CombatZoneRadius + 40f, turrets);

            foreach (AutoTurret turret in turrets)
            {
                if (turret == null || turret.IsDestroyed || turret is NPCAutoTurret) continue;
                var trigger = turret.targetTrigger;
                if (trigger == null || !trigger.enabled || trigger.contents == null) continue;

                bool teamOwned = IsTeamPlayerTurret(run, turret);
                if (!teamOwned && turret.target is ScientistNPC cur && cur.net != null && run.Guards.ContainsKey(cur.net.ID.Value))
                {
                    turret.SetTarget(null);
                }

                var visitedNpcs = new HashSet<ulong>();
                foreach (GameObject obj in new List<GameObject>(trigger.contents))
                {
                    if (obj == null) continue;
                    ScientistNPC npc = obj.ToBaseEntity() as ScientistNPC;
                    if (npc?.net == null) continue;
                    ulong npcId = npc.net.ID.Value;
                    if (!run.Guards.ContainsKey(npcId) || !visitedNpcs.Add(npcId)) continue;

                    List<TriggerBase> npcTriggers = EntityTriggersField?.GetValue(npc) as List<TriggerBase>;
                    bool registered = trigger.entityContents != null && trigger.entityContents.Contains(npc);
                    bool allowed = teamOwned && run.Phase == EventPhase.Battle && !npc.IsDead();

                    if (registered && !allowed)
                    {
                        if (TriggerLeaveMethod != null)
                        {
                            TriggerLeaveMethod.Invoke(trigger, new object[] { npc });
                        }
                        else
                        {
                            trigger.entityContents.Remove(npc);
                            npc.LeaveTrigger(trigger);
                            trigger.OnEntityLeaveTrigger?.Invoke(npc);
                        }
                        while (npcTriggers != null && npcTriggers.Contains(trigger))
                        {
                            npc.LeaveTrigger(trigger);
                        }
                        if (turret.target == npc) turret.SetTarget(null);
                    }
                    else if (!registered && allowed)
                    {
                        while (npcTriggers != null && npcTriggers.Contains(trigger))
                        {
                            npc.LeaveTrigger(trigger);
                        }
                        TriggerEnterMethod.Invoke(trigger, new object[] { npc });
                    }
                }
            }
        }

        #endregion

        #region Helpers & Map Marker

        private void UpdateMapMarker(bool forceRecreate)
        {
            ActiveConvoy run = active;
            if (run == null) return;

            run.LastMarkerAt = Time.realtimeSinceStartup;
            Vector3 pos = run.Phase == EventPhase.Battle || run.Phase == EventPhase.Looting ? run.BattleCenter : run.Center;
            string label = BuildMarkerLabel(run);

            if (!forceRecreate
                && !string.IsNullOrEmpty(run.MarkerId)
                && run.HasMarkerState
                && run.LastMarkerLabel == label
                && (pos - run.LastMarkerPos).sqrMagnitude <= 1f)
            {
                return;
            }

            if (forceRecreate && !string.IsNullOrEmpty(run.MarkerId))
            {
                EventCore?.Call("RemoveMarker", run.MarkerId);
                run.MarkerId = null;
                run.HasMarkerState = false;
            }

            if (!string.IsNullOrEmpty(run.MarkerId))
            {
                if (EventCore?.Call("UpdateMarker", run.MarkerId, pos, label) is bool ok && ok)
                {
                    run.LastMarkerPos = pos;
                    run.LastMarkerLabel = label;
                    run.HasMarkerState = true;
                    return;
                }
                run.MarkerId = null;
                run.HasMarkerState = false;
            }

            run.MarkerId = EventCore?.Call(
                "CreateMarker",
                EventTag,
                pos,
                label,
                settings.Marker.Radius,
                settings.Marker.ColorHex,
                settings.Marker.Alpha,
                settings.Marker.OutlineHex) as string;

            if (!string.IsNullOrEmpty(run.MarkerId))
            {
                run.LastMarkerPos = pos;
                run.LastMarkerLabel = label;
                run.HasMarkerState = true;
            }
        }

        private string BuildMarkerLabel(ActiveConvoy run)
        {
            string state;
            switch (run.Phase)
            {
                case EventPhase.Preparing:
                    state = "准备中 / Preparing / Подготовка";
                    break;
                case EventPhase.Patrol:
                    state = "巡逻·可认领 / Open / Свободен";
                    break;
                case EventPhase.Battle:
                    int remaining = run.AliveEnemies.Count + (run.BossIds.Count - run.DefeatedBossIds.Count);
                    state = $"交战 / Combat ({remaining}) / Бой: {remaining}";
                    break;
                case EventPhase.Returning:
                    state = "回车 / Reboarding / Возврат";
                    break;
                case EventPhase.Looting:
                    int mins = Mathf.Max(1, Mathf.CeilToInt((run.LootUntilRealtime - Time.realtimeSinceStartup) / 60f));
                    state = $"搜刮 / Loot {mins}m / Лут {mins}м";
                    break;
                default:
                    state = run.Phase.ToString();
                    break;
            }

            // A native map marker has one label shared by all clients.
            string tierEn = lang.GetMessageByLanguage("Tier." + run.TierKey, this, "en");
            string tierRu = lang.GetMessageByLanguage("Tier." + run.TierKey, this, "ru");
            return $"{run.Tier.Name}车队 / {tierEn} Convoy / {tierRu} конвой | {state}";
        }

        private bool IsOurEntity(BaseEntity entity)
        {
            BaseEntity current = entity;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null && ownedEntities.ContainsKey(current.net.ID.Value)) return true;
                BaseEntity parent = current.GetParentEntity();
                if (ReferenceEquals(parent, current)) break;
                current = parent;
            }
            return false;
        }

        private bool IsOurDamageSource(HitInfo hit)
        {
            if (hit == null) return false;
            return IsOurEntityChain(hit.Initiator) || IsOurEntityChain(hit.WeaponPrefab) || IsOurEntityChain(hit.Weapon);
        }

        private bool IsOurEntityChain(BaseEntity entity)
        {
            BaseEntity current = entity;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null && ownedEntities.ContainsKey(current.net.ID.Value)) return true;
                BaseEntity next = current.creatorEntity ?? current.GetParentEntity();
                if (ReferenceEquals(next, current)) break;
                current = next;
            }
            return false;
        }

        private bool IsFighter(ActiveConvoy run, BasePlayer player)
        {
            if (run == null || run.Phase != EventPhase.Battle || !IsRealAlivePlayer(player)) return false;
            if (!run.Members.Contains(player.userID)) return false;
            return Vector3.Distance(player.transform.position, run.BattleCenter) <= settings.Combat.CombatZoneRadius;
        }

        private bool HasPresentFighter(ActiveConvoy run)
        {
            foreach (ulong memberId in run.Members)
            {
                if (IsFighter(run, BasePlayer.FindByID(memberId))) return true;
            }
            return false;
        }

        private bool IsTeamPlayerTurret(ActiveConvoy run, AutoTurret turret)
        {
            return run != null
                && turret != null
                && !turret.IsDestroyed
                && !(turret is NPCAutoTurret)
                && turret.OwnerID != 0
                && run.Members.Contains(turret.OwnerID)
                && !IsOurEntity(turret);
        }

        private static bool IsRealAlivePlayer(BasePlayer player)
        {
            return player != null
                && !player.IsNpc
                && player.userID.IsSteamId()
                && player.IsConnected
                && !player.IsDead()
                && !player.IsSleeping();
        }

        private HashSet<ulong> GetCurrentTeam(ulong ownerId)
        {
            if (EventCore?.Call("GetCurrentTeamMembers", ownerId) is HashSet<ulong> coreTeam && coreTeam.Count > 0)
            {
                return coreTeam;
            }
            var set = new HashSet<ulong> { ownerId };
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            if (team?.members != null)
            {
                foreach (ulong id in team.members) if (id != 0) set.Add(id);
            }
            return set;
        }

        private static long NowUnix()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        #endregion
    }
}
