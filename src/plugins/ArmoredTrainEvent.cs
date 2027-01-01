using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("ArmoredTrainEvent", "OWALabuy", "1.0.0")]
    [Description("Surface railway armored train PVE event built on EventCore.")]
    public sealed class ArmoredTrainEvent : RustPlugin
    {
        private const string EventTag = "ArmoredTrainEvent";
        private const string PatchId = "owalabuy.armoredtrainevent";

        private const string TankPrefab = "assets/prefabs/npc/m2bradley/bradleyapc.prefab";
        private const string HeliPrefab = "assets/prefabs/npc/patrol helicopter/patrolhelicopter.prefab";

        private static readonly string[] TierOrder = { "normal", "elite", "heavy", "hell" };

        // Cached reflection handles (resolved once per type load, never on hot paths)
        private static readonly FieldInfo TerrainRailsField = AccessTools.Field(typeof(TerrainPath), "Rails");
        private static readonly FieldInfo FrontBogieOffsetField = AccessTools.Field(typeof(TrainCar), "frontBogieLocalOffset");
        private static readonly FieldInfo TrainDecayingForField = AccessTools.Field(typeof(TrainCar), "decayingFor");
        private static readonly FieldInfo MainGunTargetField = AccessTools.Field(typeof(BradleyAPC), "mainGunTarget");
        private static readonly FieldInfo TurretAimVectorField = AccessTools.Field(typeof(BradleyAPC), "turretAimVector");
        private static readonly FieldInfo HeliSpawnTimeField = AccessTools.Field(typeof(PatrolHelicopterAI), "spawnTime");
        private static readonly FieldInfo HeliLastPosField = AccessTools.Field(typeof(PatrolHelicopterAI), "_lastPos");
        private static readonly FieldInfo HeliLastDirField = AccessTools.Field(typeof(PatrolHelicopterAI), "_lastMoveDir");
        private static readonly FieldInfo HeliPushField = AccessTools.Field(typeof(PatrolHelicopterAI), "pushVec");
        private static readonly FieldInfo HeliTargetSetField = AccessTools.Field(typeof(PatrolHelicopterAI), "_targetSet");
        private static readonly MethodInfo HeliClearTargetsMethod = AccessTools.Method(typeof(PatrolHelicopterAI), "ClearTargets");
        private static readonly FieldInfo CrateMapMarkerField = AccessTools.Field(typeof(HackableLockedCrate), "mapMarkerInstance");
        private static readonly FieldInfo SenseListenRangeField = AccessTools.Field(typeof(AIBrainSenses), "listenRange");
        private static readonly FieldInfo EntityTriggersField = AccessTools.Field(typeof(BaseEntity), "triggers");
        private static readonly MethodInfo TriggerEnterMethod = AccessTools.Method(typeof(TriggerBase), "OnEntityEnter", new[] { typeof(BaseEntity) });
        private static readonly MethodInfo TriggerLeaveMethod = AccessTools.Method(typeof(TriggerBase), "OnEntityLeave", new[] { typeof(BaseEntity) });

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

        private static ArmoredTrainEvent instance;

        private PluginConfig settings;
        private StoreData store;
        private Harmony harmony;
        private bool dataLoadFailed;
        private bool dirty;
        private bool ready;
        private bool unloading;

        private Timer mainTimer;
        private Timer deckTimer;
        private Timer bossTimer;
        private Timer saveTimer;

        // Cached static surface railway tracks (built once per map load)
        private readonly HashSet<TrainTrackSpline> surfaceTracks = new HashSet<TrainTrackSpline>();
        private readonly List<TrainTrackSpline> surfaceTrackList = new List<TrainTrackSpline>();

        // Active encounter runtime state
        private ActiveTrain active;
        private TrainCar spawningWagon;
        private TrainCar spawningWagonPartner;
        private readonly Dictionary<ulong, BaseEntity> ownedEntities = new Dictionary<ulong, BaseEntity>();
        private readonly HashSet<ulong> trainCarIds = new HashSet<ulong>();
        private readonly HashSet<ulong> deckNpcIds = new HashSet<ulong>();
        private readonly HashSet<ulong> turretIds = new HashSet<ulong>();
        private readonly HashSet<ulong> activeCrates = new HashSet<ulong>();
        private readonly Dictionary<ulong, TankState> activeTanks = new Dictionary<ulong, TankState>();
        private readonly Dictionary<ulong, HeliState> activeHelis = new Dictionary<ulong, HeliState>();
        private readonly Dictionary<ulong, BossDeathWindow> bossDeathWindows = new Dictionary<ulong, BossDeathWindow>();
        private readonly Dictionary<ulong, HashSet<ulong>> historicalCorpseClaims = new Dictionary<ulong, HashSet<ulong>>();
        private BossDeathWindow currentBossDeath;

        private string lastEndSummary = "none";

        #region Config & Data Models

        private sealed class PluginConfig
        {
            public bool AutomaticScheduling = false;
            public bool DeckLayoutValidated = true;
            public float SpeedMetresPerSecond = 6.0f;
            public string EnginePrefab = "assets/content/vehicles/trains/locomotive/locomotive.entity.prefab";
            public string WagonPrefab = "assets/content/vehicles/trains/wagons/trainwagona.entity.prefab";
            public string TankWagonPrefab = "assets/content/vehicles/trains/wagons/trainwagona.entity.prefab";
            public string ScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
            public string HeavyScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
            public string TurretPrefab = "assets/prefabs/npc/autoturret/autoturret_deployed.prefab";
            public string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
            public Vector3 TurretLocalPosition = new Vector3(0f, 1.8f, 4.5f);
            public Vector3 TankLocalPosition = new Vector3(0f, 1.8f, 0f);
            public float DeckMovementSpeed = 0.8f;
            public float DeckHalfWidth = 1.9f;
            public float DeckHalfLength = 6.0f;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vector3> GuardNpcPositions = DefaultGuardPositions();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vector3> CargoNpcPositions = DefaultCargoPositions();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vector3> CargoCratePositions = DefaultCratePositions();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ValidatedTiers = new List<string> { "normal", "elite", "heavy", "hell" };
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, int> AutomaticTierWeights = DefaultTierWeights();
            public ScheduleConfig Schedule = new ScheduleConfig();
            public CombatConfig Combat = new CombatConfig();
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
            public float BlockedDespawnSeconds = 60f;
            public float AbandonTimeoutSeconds = 300f;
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
            public float NormalNpcHealth = 150f;
            public float HeavyNpcHealth = 300f;
            public float TurretHealth = 1000f;
            public float TankHealth = 1000f;
            public float HeliHealth = 10000f;
            public float HeliMainRotorHealth = 750f;
            public float HeliTailRotorHealth = 375f;
            public int TankCrateCount = 3;
            public int HeliCrateCount = 4;
            public string NormalWeapon = "rifle.ak";
            public string TurretWeapon = "rifle.ak";
            public string TurretAmmo = "ammo.rifle";
            public int TurretAmmoRefillThreshold = 30;
            public int TurretAmmoRefillAmount = 128;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> HeavyWeaponCycle = new List<string> { "lmg.m249", "lmg.m249", "rifle.lr300", "shotgun.spas12" };
        }

        private sealed class MarkerConfig
        {
            public float Radius = 0.25f;
            public string ColorHex = "#E6730D";
            public string OutlineHex = "#000000";
            public float Alpha = 0.65f;
            public float UpdateIntervalSeconds = 5f;
        }

        private sealed class TierConfig
        {
            public string Name = "普通";
            public string OutputRewardTier = "easy";
            public List<string> Roles = new List<string>();
            public List<int> NormalPerWagon = new List<int>();
            public List<int> HeavyPerWagon = new List<int>();
            public List<int> TurretsPerWagon = new List<int>();
            public List<int> CratesPerWagon = new List<int>();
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

        private enum TrainPhase
        {
            Forming,
            Patrol,
            Combat,
            Looting
        }

        private sealed class ActiveTrain
        {
            public string Id;
            public string TierKey;
            public TierConfig Tier;
            public TrainPhase Phase;
            public TrainEngine Engine;
            public Vector3 CombatCenter;
            public float PatrolSeconds;
            public float BlockedSeconds;
            public float AbsentSeconds;
            public float LootUntilRealtime;
            public float LastTickAt;
            public float LastMarkerAt;
            public string MarkerId;
            public Vector3 LastMarkerPos;
            public string LastMarkerLabel;
            public bool HasMarkerState;
            public bool RewardsGranted;

            public readonly List<TrainCar> Cars = new List<TrainCar>();
            public readonly List<HackableLockedCrate> MainCrates = new List<HackableLockedCrate>();
            public readonly Dictionary<ulong, DeckGuard> Guards = new Dictionary<ulong, DeckGuard>();
            public readonly Dictionary<ulong, AutoTurret> Turrets = new Dictionary<ulong, AutoTurret>();
            public readonly HashSet<ulong> AliveEnemies = new HashSet<ulong>();
            public readonly HashSet<ulong> BossIds = new HashSet<ulong>();
            public readonly HashSet<ulong> DefeatedBossIds = new HashSet<ulong>();
            public readonly HashSet<ulong> Members = new HashSet<ulong>();
            public readonly HashSet<ulong> XpParticipants = new HashSet<ulong>();
        }

        private sealed class DeckGuard
        {
            public ulong NetId;
            public ScientistNPC Npc;
            public TrainCar Wagon;
            public Vector3 SpawnLocal;
            public Vector3 MoveTarget;
            public float NextMovePickAt;
            public float NextStateSwitchAt;
            public float LastDeckTickAt;
            public BasePlayer LastTarget;
            public bool GroundedOnce;
            public bool Alive = true;
            public HashSet<ulong> DeathMembers;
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
            public HashSet<ulong> Members;
            public float ExpiresAt;
        }

        private sealed class RailStart
        {
            public Vector3 Position;
            public Vector3 Tangent;
        }

        private static List<Vector3> DefaultGuardPositions()
        {
            return new List<Vector3>
            {
                new Vector3(-1.45f, 1.8f, -4f), new Vector3(1.45f, 1.8f, -4f),
                new Vector3(-1.45f, 1.8f, -1f), new Vector3(1.45f, 1.8f, -1f),
                new Vector3(-1.45f, 1.8f, 2f),  new Vector3(1.45f, 1.8f, 2f)
            };
        }

        private static List<Vector3> DefaultCargoPositions()
        {
            return new List<Vector3>
            {
                new Vector3(-1.55f, 1.8f, -4f), new Vector3(1.55f, 1.8f, -4f),
                new Vector3(-1.55f, 1.8f, -1f), new Vector3(1.55f, 1.8f, -1f),
                new Vector3(-1.55f, 1.8f, 2f),  new Vector3(1.55f, 1.8f, 2f)
            };
        }

        private static List<Vector3> DefaultCratePositions()
        {
            return new List<Vector3>
            {
                new Vector3(0f, 1.8f, -3f),
                new Vector3(0f, 1.8f, 0f),
                new Vector3(0f, 1.8f, 3f)
            };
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
                    Roles = new List<string> { "guard", "cargo" },
                    NormalPerWagon = new List<int> { 4, 2 },
                    HeavyPerWagon = new List<int> { 0, 0 },
                    TurretsPerWagon = new List<int> { 1, 1 },
                    CratesPerWagon = new List<int> { 0, 2 },
                    Helis = 0,
                    CardDropChance = 0.20f,
                    SignalDropChance = 0.05f
                },
                ["elite"] = new TierConfig
                {
                    Name = "精英",
                    OutputRewardTier = "medium",
                    Roles = new List<string> { "guard", "cargo", "cargo" },
                    NormalPerWagon = new List<int> { 2, 3, 3 },
                    HeavyPerWagon = new List<int> { 4, 0, 0 },
                    TurretsPerWagon = new List<int> { 1, 0, 1 },
                    CratesPerWagon = new List<int> { 0, 2, 1 },
                    Helis = 0,
                    CardDropChance = 0.20f,
                    SignalDropChance = 0.08f
                },
                ["heavy"] = new TierConfig
                {
                    Name = "重装",
                    OutputRewardTier = "hard",
                    Roles = new List<string> { "tank", "guard", "cargo", "cargo" },
                    NormalPerWagon = new List<int> { 0, 2, 4, 4 },
                    HeavyPerWagon = new List<int> { 0, 4, 2, 2 },
                    TurretsPerWagon = new List<int> { 0, 1, 0, 1 },
                    CratesPerWagon = new List<int> { 0, 0, 3, 2 },
                    Helis = 1,
                    CardDropChance = 0.25f,
                    SignalDropChance = 0.13f
                },
                ["hell"] = new TierConfig
                {
                    Name = "地狱",
                    OutputRewardTier = "elite",
                    Roles = new List<string> { "tank", "guard", "cargo", "tank", "guard", "cargo" },
                    NormalPerWagon = new List<int> { 0, 2, 4, 0, 2, 4 },
                    HeavyPerWagon = new List<int> { 0, 4, 2, 0, 4, 2 },
                    TurretsPerWagon = new List<int> { 0, 1, 1, 0, 1, 1 },
                    CratesPerWagon = new List<int> { 0, 1, 3, 0, 0, 3 },
                    Helis = 2,
                    CardDropChance = 0.25f,
                    SignalDropChance = 0.15f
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
                PrintWarning("Invalid ArmoredTrainEvent config; using defaults: " + ex.Message);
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
            settings.SpeedMetresPerSecond = Mathf.Clamp(settings.SpeedMetresPerSecond, 1f, 8f);
            settings.DeckMovementSpeed = Mathf.Clamp(settings.DeckMovementSpeed, 0.1f, 2f);
            if (settings.DeckHalfWidth < 0.5f) settings.DeckHalfWidth = 1.9f;
            if (settings.DeckHalfLength < 1f) settings.DeckHalfLength = 6.0f;

            if (settings.GuardNpcPositions == null || settings.GuardNpcPositions.Count == 0) settings.GuardNpcPositions = DefaultGuardPositions();
            if (settings.CargoNpcPositions == null || settings.CargoNpcPositions.Count == 0) settings.CargoNpcPositions = DefaultCargoPositions();
            if (settings.CargoCratePositions == null || settings.CargoCratePositions.Count == 0) settings.CargoCratePositions = DefaultCratePositions();
            if (settings.ValidatedTiers == null) settings.ValidatedTiers = new List<string> { "normal", "elite", "heavy", "hell" };
            if (settings.AutomaticTierWeights == null || settings.AutomaticTierWeights.Count == 0) settings.AutomaticTierWeights = DefaultTierWeights();

            if (settings.Schedule == null) settings.Schedule = new ScheduleConfig();
            if (settings.Combat == null) settings.Combat = new CombatConfig();
            if (settings.Marker == null) settings.Marker = new MarkerConfig();

            if (settings.Schedule.MinIntervalSeconds < 60) settings.Schedule.MinIntervalSeconds = 3600;
            if (settings.Schedule.MaxIntervalSeconds < settings.Schedule.MinIntervalSeconds)
            {
                settings.Schedule.MaxIntervalSeconds = settings.Schedule.MinIntervalSeconds;
            }
            if (settings.Schedule.PreAnnounceSeconds < 0) settings.Schedule.PreAnnounceSeconds = 300;
            if (settings.Schedule.PatrolMaxSeconds < 60f) settings.Schedule.PatrolMaxSeconds = 3600f;
            if (settings.Schedule.BlockedDespawnSeconds < 10f) settings.Schedule.BlockedDespawnSeconds = 60f;
            if (settings.Schedule.AbandonTimeoutSeconds < 30f) settings.Schedule.AbandonTimeoutSeconds = 300f;
            if (settings.Schedule.LootDurationSeconds < 60f) settings.Schedule.LootDurationSeconds = 1200f;
            if (settings.Schedule.BossLootDurationSeconds < 60f) settings.Schedule.BossLootDurationSeconds = 1200f;
            if (settings.Schedule.BossCrashTimeoutSeconds < 15f) settings.Schedule.BossCrashTimeoutSeconds = 60f;
            settings.Schedule.FireLifetimeSeconds = Mathf.Clamp(settings.Schedule.FireLifetimeSeconds, 1f, 20f);

            settings.Combat.EscortHeight = Mathf.Clamp(settings.Combat.EscortHeight, 35f, 80f);
            if (settings.Combat.CombatZoneRadius < 50f) settings.Combat.CombatZoneRadius = 150f;
            if (settings.Combat.HeliLeashRadius < settings.Combat.CombatZoneRadius) settings.Combat.HeliLeashRadius = 200f;
            if (settings.Combat.HeavyWeaponCycle == null || settings.Combat.HeavyWeaponCycle.Count == 0)
            {
                settings.Combat.HeavyWeaponCycle = new List<string> { "lmg.m249", "lmg.m249", "rifle.lr300", "shotgun.spas12" };
            }

            Dictionary<string, TierConfig> defaults = DefaultTiers();
            if (settings.Tiers == null) settings.Tiers = defaults;
            foreach (string key in TierOrder)
            {
                if (!settings.Tiers.TryGetValue(key, out TierConfig tier) || tier == null || tier.Roles == null || tier.Roles.Count == 0)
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
                ["PreAnnounce"] = "<color=#F28C52>[Ministry of Peace]</color> Rail alert: rogue [{0}] Armored Train hits the surface tracks in {1} min. Bring heavy ordnance.",
                ["PatrolStarted"] = "<color=#F28C52>[Ministry of Peace]</color> [{0}] Armored Train is rolling! Wipe all guards, turrets, and escorts to unlock {1} locked crates.",
                ["Claimed"] = "<color=#F28C52>[Ministry of Peace]</color> [{0}] Armored Train intercepted! {1}m combat zone locked—leave for {2} min and you forfeit the claim.",
                ["Released"] = "<color=#F28C52>[Ministry of Peace]</color> [{0}] Armored Train claim dropped—surviving crew is rolling again (kills saved).",
                ["Cleared"] = "<color=#F28C52>[Ministry of Peace]</color> Victory! [{0}] Armored Train pacified—claim team has {1} min to loot {2} locked crates.",
                ["Ended"] = "<color=#F28C52>[Ministry of Peace]</color> [{0}] Armored Train operation closed: {1}.",
                ["EndWipe"] = "map wipe",
                ["EndUnload"] = "server reload",
                ["EndAdmin"] = "stopped by staff",
                ["EndSpawnFail"] = "formation aborted",
                ["EndMissingCar"] = "train derailed during assembly",
                ["EndCouplingFail"] = "train derailed during assembly",
                ["EndDeckFail"] = "guard deployment failed",
                ["EndAiTimeout"] = "guard deployment failed",
                ["EndInterrupted"] = "formation aborted",
                ["EndPatrolCap"] = "patrol time limit reached",
                ["EndLootDone"] = "loot timer expired",
                ["EndOffTrack"] = "train left track",
                ["EndBlocked"] = "tracks blocked ahead"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Tier.normal"] = "普通",
                ["Tier.elite"] = "精英",
                ["Tier.heavy"] = "重装",
                ["Tier.hell"] = "地狱",
                ["PreAnnounce"] = "<color=#F28C52>[和平部]</color> 铁路战情：一列[{0}]非法装甲列车将于 {1} 分钟后闯入地表铁轨，请备好重火力截击。",
                ["PatrolStarted"] = "<color=#F28C52>[和平部]</color> [{0}]装甲列车已闯入园区铁轨！肃清全车守军、炮塔与护卫，收缴 {1} 个军用主箱。",
                ["Claimed"] = "<color=#F28C52>[和平部]</color> [{0}]装甲列车已被先锋截停，{1} 米内划为戒严战区；全员离场超 {2} 分钟将移交战权。",
                ["Released"] = "<color=#F28C52>[和平部]</color> [{0}]装甲列车戒严解除，残余车组恢复流窜；已毁炮塔与战果永久保留。",
                ["Cleared"] = "<color=#F28C52>[和平部]</color> 捷报：[{0}]装甲列车已全数和平化！先锋队伍请在 {1} 分钟内搬空 {2} 个主箱。",
                ["Ended"] = "<color=#F28C52>[和平部]</color> [{0}]装甲列车战情归档：{1}。",
                ["EndWipe"] = "新档重置",
                ["EndUnload"] = "插件重载",
                ["EndAdmin"] = "管理员终止",
                ["EndSpawnFail"] = "编组生成失败",
                ["EndMissingCar"] = "车厢缺失",
                ["EndCouplingFail"] = "车厢挂钩失败",
                ["EndDeckFail"] = "甲板守军或箱子创建失败",
                ["EndAiTimeout"] = "甲板守军初始化超时",
                ["EndInterrupted"] = "编组异常撤离",
                ["EndPatrolCap"] = "巡逻超时撤离",
                ["EndLootDone"] = "搜刮时间结束",
                ["EndOffTrack"] = "脱离轨道撤离",
                ["EndBlocked"] = "前方轨道受阻撤离"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Tier.normal"] = "Обычный",
                ["Tier.elite"] = "Элитный",
                ["Tier.heavy"] = "Тяжёлый",
                ["Tier.hell"] = "Адский",
                ["PreAnnounce"] = "<color=#F28C52>[Министерство мира]</color> Железнодорожная тревога! Через {1} мин на наземные пути выйдет незаконный бронепоезд [{0}]. Подготовьте тяжёлое вооружение.",
                ["PatrolStarted"] = "<color=#F28C52>[Министерство мира]</color> На железную дорогу комплекса прорвался бронепоезд [{0}]! Уничтожьте охрану, турели и эскорт. Основных ящиков к изъятию: {1}.",
                ["Claimed"] = "<color=#F28C52>[Министерство мира]</color> Бронепоезд [{0}] остановлен! В радиусе {1} м введено военное положение. Если вся команда покинет зону на {2} мин, поезд снова будет доступен всем.",
                ["Released"] = "<color=#F28C52>[Министерство мира]</color> Оцепление снято. Бронепоезд [{0}] снова в пути. Потери личного состава и техники восполнению не подлежат.",
                ["Cleared"] = "<color=#F28C52>[Министерство мира]</color> Победа! Бронепоезд [{0}] полностью умиротворён. Команде отводится {1} мин на изъятие трофеев. Открыто основных ящиков: {2}.",
                ["Ended"] = "<color=#F28C52>[Министерство мира]</color> Сводка по бронепоезду [{0}] сдана в архив: {1}.",
                ["EndWipe"] = "вайп карты",
                ["EndUnload"] = "перезапуск события",
                ["EndAdmin"] = "операцию прекратила администрация",
                ["EndSpawnFail"] = "не удалось сформировать состав",
                ["EndMissingCar"] = "пропал вагон",
                ["EndCouplingFail"] = "не удалось сцепить вагоны",
                ["EndDeckFail"] = "не удалось разместить охрану или ящики на платформе",
                ["EndAiTimeout"] = "охрана не заступила на пост в срок",
                ["EndInterrupted"] = "состав снят с маршрута из-за неисправности",
                ["EndPatrolCap"] = "истекло время патруля",
                ["EndLootDone"] = "срок изъятия трофеев истёк",
                ["EndOffTrack"] = "сход поезда с рельсов",
                ["EndBlocked"] = "пути впереди заблокированы"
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
            nameof(CanLootEntity),
            nameof(CanHackCrate),
            nameof(CanMountEntity),
            nameof(CanPickupEntity),
            nameof(OnTurretAuthorize),
            nameof(OnTurretClearList),
            nameof(OnTrainCarUncouple),
            nameof(CanTrainCarCouple)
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
            CacheSurfaceTracks();
            InstallPatches();

            EventCore?.Call("SetEventFireLifetime", EventTag, settings.Schedule.FireLifetimeSeconds);

            mainTimer = timer.Every(1f, TickMain);
            deckTimer = timer.Every(0.25f, TickDeckGuards);
            bossTimer = timer.Every(0.5f, TickBosses);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
        }

        private void OnNewSave(string filename)
        {
            EndActiveTrain("EndWipe", true);
            CacheSurfaceTracks();
            if (dataLoadFailed)
            {
                PrintError("ArmoredTrainEvent dataLoadFailed write-lock active; skipping OnNewSave reset to protect disk file.");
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
                deckTimer?.Destroy();
                deckTimer = null;
                bossTimer?.Destroy();
                bossTimer = null;
                saveTimer?.Destroy();
                saveTimer = null;

                try
                {
                    EndActiveTrain("EndUnload", true);
                }
                catch (Exception ex)
                {
                    PrintError("ArmoredTrainEvent EndActiveTrain failed during Unload: " + ex.Message);
                }

                try
                {
                    CleanupHistoricalCorpses();
                }
                catch (Exception ex)
                {
                    PrintError("ArmoredTrainEvent corpse cleanup failed during Unload: " + ex.Message);
                }

                SaveStore(false);
            }
            finally
            {
                if (harmony != null)
                {
                    harmony.UnpatchAll(PatchId);
                    harmony = null;
                }

                EventCore?.Call("CleanupEvent", EventTag, true);

                surfaceTracks.Clear();
                surfaceTrackList.Clear();
                ownedEntities.Clear();
                trainCarIds.Clear();
                deckNpcIds.Clear();
                turretIds.Clear();
                activeCrates.Clear();
                activeTanks.Clear();
                activeHelis.Clear();
                bossDeathWindows.Clear();
                historicalCorpseClaims.Clear();
                currentBossDeath = null;
                spawningWagon = null;
                spawningWagonPartner = null;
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
                    PrintError("Failed to read existing ArmoredTrainEvent data file; activating write-lock to prevent overwriting disk file: " + ex.Message);
                    store = CreateFreshStore();
                    return;
                }

                if (loaded == null)
                {
                    dataLoadFailed = true;
                    PrintError("Existing ArmoredTrainEvent data file deserialized to null; activating write-lock to prevent overwriting disk file.");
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
                PrintError("Failed to save ArmoredTrainEvent data: " + ex.Message);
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
            return ready && !unloading && EventCore != null && EventCore.IsLoaded && surfaceTrackList.Count > 0;
        }

        #endregion

        #region Minimal Guarded Harmony Patches

        private void InstallPatches()
        {
            harmony = new Harmony(PatchId);

            PatchPostfix(
                AccessTools.Method(typeof(TrainCar), "SpaceIsClear", Type.EmptyTypes),
                nameof(SpaceIsClearPostfix));
        }

        private void PatchPostfix(MethodInfo target, string methodName)
        {
            if (target == null)
            {
                PrintWarning("ArmoredTrainEvent could not locate Harmony target for " + methodName);
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(AccessTools.Method(typeof(ArmoredTrainEvent), methodName)));
        }

        private static void SpaceIsClearPostfix(TrainCar __instance, ref bool __result)
        {
            ArmoredTrainEvent plugin = instance;
            if (__result || plugin == null || plugin.spawningWagonPartner == null || __instance == null) return;
            if (Vector3.Distance(__instance.transform.position, plugin.spawningWagonPartner.transform.position) <= 30f)
            {
                __result = true;
            }
        }

        #endregion

        #region Console Commands

        [ConsoleCommand("armoredtrain.start")]
        private void CmdStart(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (!IsCoreReady())
            {
                arg.ReplyWith("ArmoredTrainEvent or EventCore is not ready (surface tracks=" + surfaceTrackList.Count + ").");
                return;
            }
            if (active != null)
            {
                arg.ReplyWith("An armored train event is already active (" + active.TierKey + ", phase=" + active.Phase + ").");
                return;
            }

            string tierKey = arg.HasArgs(1) ? arg.GetString(0).ToLowerInvariant() : (store?.NextTier ?? "normal");
            bool staging = arg.HasArgs(2) && arg.GetString(1).Equals("staging", StringComparison.OrdinalIgnoreCase);

            if (!settings.Tiers.ContainsKey(tierKey))
            {
                arg.ReplyWith("Unknown tier: " + tierKey + ". Valid tiers: normal, elite, heavy, hell.");
                return;
            }
            if (!staging && (!settings.DeckLayoutValidated || !settings.ValidatedTiers.Contains(tierKey)))
            {
                arg.ReplyWith("Tier " + tierKey + " is not validated in config; pass 'staging' to override.");
                return;
            }

            if (StartTrain(tierKey, out string error))
            {
                arg.ReplyWith("ArmoredTrainEvent started: tier=" + tierKey);
            }
            else
            {
                arg.ReplyWith("Failed to start ArmoredTrainEvent: " + error);
            }
        }

        [ConsoleCommand("armoredtrain.stop")]
        private void CmdStop(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (active == null)
            {
                arg.ReplyWith("No active armored train event.");
                return;
            }
            EndActiveTrain("EndAdmin", true);
            arg.ReplyWith("ArmoredTrainEvent stopped.");
        }

        [ConsoleCommand("armoredtrain.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            long now = NowUnix();
            long inSeconds = store != null ? Math.Max(0L, store.NextSpawnUnix - now) : 0L;

            if (active == null)
            {
                arg.ReplyWith(
                    $"Ready={IsCoreReady()} Auto={settings.AutomaticScheduling} SurfaceTracks={surfaceTrackList.Count} " +
                    $"NextTier={store?.NextTier} NextIn={inSeconds}s LastEnd={lastEndSummary}");
                return;
            }

            arg.ReplyWith(
                $"Active={active.Id} Tier={active.TierKey} Phase={active.Phase} Cars={active.Cars.Count} " +
                $"Patrol={active.PatrolSeconds:0}s AliveEnemies={active.AliveEnemies.Count} " +
                $"Bosses={active.BossIds.Count - active.DefeatedBossIds.Count}/{active.BossIds.Count} " +
                $"Members={active.Members.Count} Center={GetTrainCenter(active)}");
        }

        [ConsoleCommand("armoredtrain.inspect")]
        private void CmdInspect(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (active == null)
            {
                arg.ReplyWith("No active armored train event.");
                return;
            }

            BasePlayer caller = arg.Player();
            var lines = new List<string>();
            for (int i = 0; i < active.Cars.Count; i++)
            {
                TrainCar car = active.Cars[i];
                if (car == null || car.IsDestroyed)
                {
                    lines.Add($"[{i}] destroyed");
                    continue;
                }
                string localStr = caller != null
                    ? " callerLocal=" + car.transform.InverseTransformPoint(caller.transform.position).ToString("F2")
                    : string.Empty;
                lines.Add($"[{i}] {car.ShortPrefabName} pos={car.transform.position:F1} speed={car.GetTrackSpeed():F1} backwards={car.IsCoupledBackwards()} fwd={car.transform.forward:F2}{localStr}");
            }
            arg.ReplyWith(string.Join("\n", lines));
        }

        [ConsoleCommand("armoredtrain.tracks")]
        private void CmdTracks(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;

            TrainTrackSpline[] all = UnityEngine.Object.FindObjectsByType<TrainTrackSpline>(FindObjectsSortMode.None);
            TrainCar[] obstacles = UnityEngine.Object.FindObjectsByType<TrainCar>(FindObjectsSortMode.None);

            int spawnFlagCount = 0;
            foreach (TrainTrackSpline s in all) if (s != null && s.aboveGroundSpawn) spawnFlagCount++;

            int over80 = 0;
            float minLen = float.PositiveInfinity;
            float maxLen = 0f;
            foreach (TrainTrackSpline s in surfaceTrackList)
            {
                float len = s.GetLength();
                if (len > 80f) over80++;
                if (len < minLen) minLen = len;
                if (len > maxLen) maxLen = len;
            }

            string tierKey = store?.NextTier ?? "normal";
            TierConfig tier = settings.Tiers.TryGetValue(tierKey, out TierConfig tc) ? tc : settings.Tiers["normal"];
            int rearClearance = 20 * (tier.Roles.Count + 1) + 10;

            var reasons = new Dictionary<string, int>();
            int limit = Math.Min(128, surfaceTrackList.Count);
            for (int i = 0; i < limit; i++)
            {
                TryRailStart(surfaceTrackList[i], obstacles, rearClearance, out _, out string reason);
                reasons.TryGetValue(reason, out int c);
                reasons[reason] = c + 1;
            }

            var reasonParts = new List<string>();
            foreach (KeyValuePair<string, int> pair in reasons) reasonParts.Add(pair.Key + "=" + pair.Value);

            string lenSummary = surfaceTrackList.Count == 0 ? string.Empty : $"; surface-length-min/max={minLen:0.0}/{maxLen:0.0}";
            arg.ReplyWith(
                $"Rail splines={all.Length}; spawn-flag={spawnFlagCount}; surface-path-confirmed={surfaceTrackList.Count}; " +
                $"single-segment-over-80m={over80}{lenSummary}\n" +
                $"Single-spline diagnostics ({limit} splines, rear={rearClearance}m): {string.Join(", ", reasonParts)}");
        }

        [ConsoleCommand("armoredtrain.reloadweights")]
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

        #region Surface Rail Discovery & Train Spawning

        private void CacheSurfaceTracks()
        {
            surfaceTracks.Clear();
            surfaceTrackList.Clear();

            var railPointsByName = new Dictionary<string, HashSet<Vector3>>(StringComparer.Ordinal);
            List<PathList> rails = TerrainMeta.Path != null ? TerrainRailsField?.GetValue(TerrainMeta.Path) as List<PathList> : null;
            if (rails != null)
            {
                foreach (PathList rail in rails)
                {
                    if (rail?.Path?.Points == null) continue;
                    if (!railPointsByName.TryGetValue(rail.Name, out HashSet<Vector3> pts))
                    {
                        pts = new HashSet<Vector3>();
                        railPointsByName[rail.Name] = pts;
                    }
                    foreach (Vector3 pt in rail.Path.Points)
                    {
                        pts.Add(pt + Vector3.up * 0.41f);
                    }
                }
            }

            TrainTrackSpline[] all = UnityEngine.Object.FindObjectsByType<TrainTrackSpline>(FindObjectsSortMode.None);
            foreach (TrainTrackSpline spline in all)
            {
                if (spline == null || spline.points == null || spline.points.Length < 2) continue;
                if (!railPointsByName.TryGetValue(spline.gameObject.name, out HashSet<Vector3> validPts)) continue;
                if (spline.transform.position.sqrMagnitude > 0.0001f || spline.transform.rotation != Quaternion.identity) continue;

                bool allMatch = true;
                for (int i = 0; i < spline.points.Length; i++)
                {
                    if (!validPts.Contains(spline.points[i]))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    surfaceTracks.Add(spline);
                    surfaceTrackList.Add(spline);
                }
            }
        }

        private bool FindClearRailStart(int wagonCount, out RailStart chosen, out string summary)
        {
            chosen = null;
            summary = "no-surface-tracks";
            if (surfaceTrackList.Count == 0) return false;

            int rearClearance = 20 * (wagonCount + 1) + 10;
            TrainCar[] obstacles = UnityEngine.Object.FindObjectsByType<TrainCar>(FindObjectsSortMode.None);

            // Build shuffled sample of up to 128 surface splines
            var pool = new List<TrainTrackSpline>(surfaceTrackList);
            int sampleCount = Math.Min(128, pool.Count);
            var counts = new Dictionary<string, int>();

            for (int i = 0; i < sampleCount; i++)
            {
                int pick = UnityEngine.Random.Range(i, pool.Count);
                TrainTrackSpline candidate = pool[pick];
                pool[pick] = pool[i];

                if (TryRailStart(candidate, obstacles, rearClearance, out RailStart start, out string reason))
                {
                    chosen = start;
                    summary = "clear";
                    return true;
                }

                counts.TryGetValue(reason, out int c);
                counts[reason] = c + 1;
            }

            var parts = new List<string>();
            foreach (KeyValuePair<string, int> pair in counts) parts.Add(pair.Key + "=" + pair.Value);
            summary = string.Join(", ", parts);
            return false;
        }

        private bool TryRailStart(TrainTrackSpline seed, TrainCar[] obstacles, int rearClearance, out RailStart start, out string reason)
        {
            start = null;
            reason = "not-surface";
            if (seed == null || !surfaceTracks.Contains(seed)) return false;

            float length = seed.GetLength();
            if (length < rearClearance + 40f)
            {
                reason = "short-single-spline";
                return false;
            }

            var carPositions = new List<Vector3>();
            foreach (TrainCar c in obstacles)
            {
                if (c != null && !c.IsDestroyed) carPositions.Add(c.transform.position);
            }
            var playerPositions = new List<Vector3>();
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc) playerPositions.Add(p.transform.position);
            }

            for (int dir = 0; dir < 2; dir++)
            {
                float along = dir == 0 ? rearClearance + 5f : length - rearClearance - 5f;
                Vector3 pos = seed.GetPositionAndTangent(along, Vector3.forward, out Vector3 tangent);
                Vector3 forward = dir == 0 ? tangent : -tangent;

                bool ok = true;
                string failReason = "clear";
                Vector3 lastTangent = Vector3.zero;

                for (int offset = -rearClearance; offset <= 30; offset += 5)
                {
                    bool allSurface = true;
                    TrainTrackSpline.MoveResult mr = seed.MoveAlongSpline(along, forward, offset, default(TrainTrackSpline.TrackRequest),
                        (res, req, part, dist) =>
                        {
                            allSurface &= surfaceTracks.Contains(part);
                            return res;
                        });

                    if (mr.spline == null || mr.atEndOfLine || mr.totalDistMoved + 0.1f < Math.Abs(offset) || mr.spline != seed)
                    {
                        ok = false;
                        failReason = "short-connected-route";
                        break;
                    }
                    if (!allSurface)
                    {
                        ok = false;
                        failReason = "non-surface-connection";
                        break;
                    }

                    Vector3 world = mr.spline.GetPositionAndTangent(mr.distAlongSpline, forward, out Vector3 sampleTan);
                    if (lastTangent != Vector3.zero && Vector3.Angle(lastTangent, sampleTan) > 2f)
                    {
                        ok = false;
                        failReason = "curved-formation-corridor";
                        break;
                    }
                    lastTangent = sampleTan;

                    for (int i = 0; i < carPositions.Count; i++)
                    {
                        if (Vector3.Distance(carPositions[i], world) < 25f)
                        {
                            ok = false;
                            failReason = "occupied-track";
                            break;
                        }
                    }
                    if (!ok) break;

                    for (int i = 0; i < playerPositions.Count; i++)
                    {
                        if (Vector3.Distance(playerPositions[i], world) < 100f)
                        {
                            ok = false;
                            failReason = "player-within-100m";
                            break;
                        }
                    }
                    if (!ok) break;
                }

                if (ok)
                {
                    start = new RailStart { Position = pos + Vector3.up * 0.5f, Tangent = forward };
                    reason = "clear";
                    return true;
                }
                reason = failReason;
            }

            return false;
        }

        private bool StartTrain(string tierKey, out string error)
        {
            error = null;
            if (!settings.Tiers.TryGetValue(tierKey, out TierConfig tier) || tier == null)
            {
                error = "Invalid tier config";
                return false;
            }

            // Safety: disallow TrainCarUnloadable prefabs
            GameObject wagonCheck = GameManager.server.FindPrefab(settings.WagonPrefab);
            GameObject tankWagonCheck = GameManager.server.FindPrefab(settings.TankWagonPrefab);
            if (wagonCheck?.GetComponent<TrainCarUnloadable>() != null || tankWagonCheck?.GetComponent<TrainCarUnloadable>() != null)
            {
                error = "TrainCarUnloadable is forbidden for ArmoredTrainEvent";
                return false;
            }

            if (!FindClearRailStart(tier.Roles.Count, out RailStart start, out string diag))
            {
                error = "No clear surface rail corridor (" + diag + ")";
                return false;
            }

            var run = new ActiveTrain
            {
                Id = Guid.NewGuid().ToString("N"),
                TierKey = tierKey,
                Tier = tier,
                Phase = TrainPhase.Forming,
                LastTickAt = Time.realtimeSinceStartup
            };
            active = run;
            SetActiveHooks(true);

            try
            {
                SpawnTrainCars(run, start);
                StopTrain(run);

                // Allow 2s for physics/coupling settle, then verify coupling and populate deck/bosses
                string runId = run.Id;
                timer.Once(2f, () => FinishTrainCouplingAndPopulate(runId, 8));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                PrintError("ArmoredTrainEvent spawn failed: " + ex);
                EndActiveTrain("EndSpawnFail", true);
                return false;
            }
        }

        private void SpawnTrainCars(ActiveTrain run, RailStart start)
        {
            TrainEngine engine = GameManager.server.CreateEntity(settings.EnginePrefab, start.Position, Quaternion.LookRotation(start.Tangent)) as TrainEngine;
            if (engine == null) throw new InvalidOperationException("Failed to create locomotive entity");

            engine.enableSaving = false;
            engine.Spawn();
            CancelTrainDecay(engine);

            if (engine.FrontTrackSection == null)
            {
                engine.Kill();
                throw new InvalidOperationException("Locomotive failed track placement");
            }

            run.Engine = engine;
            run.Cars.Add(engine);
            RegisterTrainCar(engine);

            TrainCar previous = engine;
            for (int i = 0; i < run.Tier.Roles.Count; i++)
            {
                string role = run.Tier.Roles[i];
                string prefabPath = role == "tank" ? settings.TankWagonPrefab : settings.WagonPrefab;
                TrainCar prefabCar = GameManager.server.FindPrefab(prefabPath)?.GetComponent<TrainCar>();
                if (prefabCar == null || FrontBogieOffsetField == null || !(FrontBogieOffsetField.GetValue(prefabCar) is Vector3 frontOffset))
                {
                    throw new InvalidOperationException("Wagon prefab geometry unavailable: " + prefabPath);
                }

                float separation = previous.DistFrontWheelToBackCoupling + prefabCar.DistFrontWheelToFrontCoupling + 0.25f;
                TrainTrackSpline.MoveResult back = previous.FrontTrackSection.MoveAlongSpline(
                    previous.FrontWheelSplineDist, previous.transform.forward, -separation);

                if (back.atEndOfLine || back.spline == null || !surfaceTracks.Contains(back.spline))
                {
                    throw new InvalidOperationException("Wagon " + i + " left validated surface track");
                }

                Vector3 wheelPos = back.spline.GetPositionAndTangent(back.distAlongSpline, previous.transform.forward, out Vector3 tan);
                Quaternion rot = Quaternion.LookRotation(tan);
                Vector3 pos = wheelPos - rot * frontOffset;

                TrainCar wagon;
                spawningWagonPartner = previous;
                try
                {
                    wagon = GameManager.server.CreateEntity(prefabPath, pos, rot) as TrainCar;
                    if (wagon == null) throw new InvalidOperationException("Failed to create wagon " + i);
                    spawningWagon = wagon;
                    wagon.enableSaving = false;
                    wagon.Spawn();
                    CancelTrainDecay(wagon);
                }
                finally
                {
                    spawningWagon = null;
                    spawningWagonPartner = null;
                }

                if (wagon.FrontTrackSection == null)
                {
                    wagon.Kill();
                    throw new InvalidOperationException("Wagon " + i + " failed track placement");
                }

                run.Cars.Add(wagon);
                RegisterTrainCar(wagon);

                AlignCoupling(previous, wagon);
                StopTrain(run);
                previous.coupling.TryCouple(wagon, TriggerTrainCollisions.Location.Rear);
                previous = wagon;
            }
        }

        private void AlignCoupling(TrainCar previous, TrainCar wagon)
        {
            for (int step = 0; step < 12; step++)
            {
                if (previous.coupling.IsCoupledTo(wagon)) return;
                Vector3 delta = previous.rearCoupling.position - wagon.frontCoupling.position;
                if (delta.sqrMagnitude <= 0.25f) return;
                if (delta.sqrMagnitude > 4f || Vector3.Angle(previous.transform.forward, wagon.transform.forward) > 25f) return;

                float shift = Mathf.Clamp(Vector3.Dot(delta, wagon.transform.forward), -0.15f, 0.15f);
                if (Mathf.Abs(shift) < 0.005f) return;

                TrainTrackSpline.MoveResult next = wagon.FrontTrackSection.MoveAlongSpline(wagon.FrontWheelSplineDist, wagon.transform.forward, shift);
                if (next.atEndOfLine || next.spline == null || !surfaceTracks.Contains(next.spline)) return;

                wagon.OtherTrainCarTick(wagon.FrontTrackSection, wagon.FrontWheelSplineDist, shift);
            }
        }

        private void FinishTrainCouplingAndPopulate(string runId, int retriesLeft)
        {
            if (unloading || active == null || active.Id != runId || active.Phase != TrainPhase.Forming) return;
            ActiveTrain run = active;

            StopTrain(run);

            bool allCoupled = true;
            for (int i = 1; i < run.Cars.Count; i++)
            {
                TrainCar a = run.Cars[i - 1];
                TrainCar b = run.Cars[i];
                if (a == null || a.IsDestroyed || b == null || b.IsDestroyed)
                {
                    EndActiveTrain("EndMissingCar", true);
                    return;
                }
                if (!a.coupling.IsCoupledTo(b) && !a.coupling.TryCouple(b, TriggerTrainCollisions.Location.Rear))
                {
                    allCoupled = false;
                }
            }

            if (!allCoupled)
            {
                if (retriesLeft > 0)
                {
                    timer.Once(0.25f, () => FinishTrainCouplingAndPopulate(runId, retriesLeft - 1));
                    return;
                }
                EndActiveTrain("EndCouplingFail", true);
                return;
            }

            try
            {
                PopulateTrainDeckAndBosses(run);
                WaitForDeckAiReady(runId, 40);
            }
            catch (Exception ex)
            {
                PrintError("ArmoredTrainEvent deck population failed: " + ex);
                EndActiveTrain("EndDeckFail", true);
            }
        }

        private void PopulateTrainDeckAndBosses(ActiveTrain run)
        {
            TierConfig tier = run.Tier;
            int heavyWeaponIdx = 0;

            for (int w = 0; w < tier.Roles.Count; w++)
            {
                TrainCar wagon = run.Cars[w + 1];
                string role = tier.Roles[w];

                if (role == "tank")
                {
                    SpawnTrainTank(run, wagon);
                    continue;
                }

                List<Vector3> npcSlots = role == "guard" ? settings.GuardNpcPositions : settings.CargoNpcPositions;
                int normalCount = w < tier.NormalPerWagon.Count ? tier.NormalPerWagon[w] : 0;
                int heavyCount = w < tier.HeavyPerWagon.Count ? tier.HeavyPerWagon[w] : 0;
                int totalNpcs = Math.Min(npcSlots.Count, normalCount + heavyCount);

                for (int s = 0; s < totalNpcs; s++)
                {
                    bool heavy = s >= normalCount;
                    string weapon = heavy
                        ? settings.Combat.HeavyWeaponCycle[heavyWeaponIdx++ % settings.Combat.HeavyWeaponCycle.Count]
                        : settings.Combat.NormalWeapon;
                    SpawnDeckGuard(run, wagon, npcSlots[s], heavy, weapon);
                }

                int turretCount = w < tier.TurretsPerWagon.Count ? tier.TurretsPerWagon[w] : 0;
                for (int t = 0; t < turretCount; t++)
                {
                    SpawnDeckTurret(run, wagon, settings.TurretLocalPosition);
                }

                int crateCount = w < tier.CratesPerWagon.Count ? tier.CratesPerWagon[w] : 0;
                for (int c = 0; c < crateCount && c < settings.CargoCratePositions.Count; c++)
                {
                    SpawnDeckCrate(run, wagon, settings.CargoCratePositions[c]);
                }
            }

            ReserveRewardSlots(run);

            for (int h = 0; h < tier.Helis; h++)
            {
                SpawnEscortHeli(run, h);
            }
        }

        private void SpawnDeckGuard(ActiveTrain run, TrainCar wagon, Vector3 localPos, bool heavy, string weaponShortname)
        {
            string prefab = heavy ? settings.HeavyScientistPrefab : settings.ScientistPrefab;
            Vector3 worldPos = wagon.transform.TransformPoint(localPos);
            ScientistNPC npc = GameManager.server.CreateEntity(prefab, worldPos, wagon.transform.rotation) as ScientistNPC;
            if (npc == null) throw new InvalidOperationException("Invalid scientist prefab: " + prefab);

            npc.enableSaving = false;
            npc.Spawn();
            npc.SetParent(wagon, true, true);
            npc.transform.localPosition = localPos;
            npc.transform.localRotation = Quaternion.identity;

            float hp = heavy ? settings.Combat.HeavyNpcHealth : settings.Combat.NormalNpcHealth;
            npc.startHealth = hp;
            npc.InitializeHealth(hp, hp);

            if (npc.inventory?.containerBelt != null)
            {
                npc.inventory.containerBelt.Clear();
                ItemManager.DoRemoves();
            }

            Item gun = ItemManager.CreateByName(weaponShortname);
            if (gun == null || !gun.MoveToContainer(npc.inventory.containerBelt))
            {
                gun?.Remove();
                npc.Kill();
                throw new InvalidOperationException("Failed to equip deck NPC weapon: " + weaponShortname);
            }

            npc.UpdateActiveItem(gun.uid);
            npc.EquipWeapon();
            if (gun.GetHeldEntity() is BaseProjectile proj && proj.primaryMagazine != null)
            {
                proj.primaryMagazine.contents = proj.primaryMagazine.capacity;
                proj.SendNetworkUpdate();
            }

            DisableDeckNavigator(npc);

            RegisterOwnedEntity(npc);
            ulong id = npc.net.ID.Value;
            deckNpcIds.Add(id);
            run.AliveEnemies.Add(id);
            run.Guards[id] = new DeckGuard
            {
                NetId = id,
                Npc = npc,
                Wagon = wagon,
                SpawnLocal = localPos,
                MoveTarget = localPos,
                LastDeckTickAt = Time.realtimeSinceStartup
            };
        }

        private void SpawnDeckTurret(ActiveTrain run, TrainCar wagon, Vector3 localPos)
        {
            Vector3 worldPos = wagon.transform.TransformPoint(localPos);
            AutoTurret turret = GameManager.server.CreateEntity(settings.TurretPrefab, worldPos, wagon.transform.rotation) as AutoTurret;
            if (turret == null) throw new InvalidOperationException("Invalid turret prefab");

            turret.enableSaving = false;
            turret.Spawn();
            turret.SetParent(wagon, true, true);
            turret.transform.localPosition = localPos;
            turret.transform.localRotation = Quaternion.identity;

            turret.InitializeHealth(settings.Combat.TurretHealth, settings.Combat.TurretHealth);
            turret.inventory.Clear();
            ItemManager.DoRemoves();

            Item gun = ItemManager.CreateByName(settings.Combat.TurretWeapon, 1);
            if (gun == null || !gun.MoveToContainer(turret.inventory))
            {
                gun?.Remove();
                turret.Kill();
                throw new InvalidOperationException("Failed to equip train turret weapon");
            }
            turret.UpdateAttachedWeapon();

            Item ammo = ItemManager.CreateByName(settings.Combat.TurretAmmo, settings.Combat.TurretAmmoRefillAmount);
            if (ammo != null && !ammo.MoveToContainer(turret.inventory)) ammo.Remove();

            turret.EnsureReloaded();
            turret.SetIsOnline(false);

            RegisterOwnedEntity(turret);
            ulong id = turret.net.ID.Value;
            turretIds.Add(id);
            run.Turrets[id] = turret;
            run.AliveEnemies.Add(id);
        }

        private void SpawnDeckCrate(ActiveTrain run, TrainCar wagon, Vector3 localPos)
        {
            Vector3 worldPos = wagon.transform.TransformPoint(localPos);
            HackableLockedCrate crate = GameManager.server.CreateEntity(settings.CratePrefab, worldPos, wagon.transform.rotation) as HackableLockedCrate;
            if (crate == null) throw new InvalidOperationException("Invalid crate prefab");

            crate.enableSaving = false;
            crate.shouldDecay = false;
            crate.shouldParent = false;
            crate.minSecondsBetweenRefresh = 0f;
            crate.maxSecondsBetweenRefresh = 0f;
            crate.OwnerID = 0UL;
            crate.Spawn();

            crate.CancelInvoke(crate.SpawnLoot);

            Rigidbody rb = crate.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.useGravity = false;
                rb.isKinematic = true;
            }
            crate.SetParent(wagon, true, true);
            crate.transform.localPosition = localPos;
            crate.transform.localRotation = Quaternion.identity;
            crate.syncPosition = true;

            ConfigureHackableCrate(crate, false);
            RegisterOwnedEntity(crate);
            activeCrates.Add(crate.net.ID.Value);
            run.MainCrates.Add(crate);

            EventCore?.Call("ProtectLoot", crate, null, settings.Schedule.PatrolMaxSeconds + settings.Schedule.LootDurationSeconds, EventTag, run.Id, 0UL, true);
        }

        private void ReserveRewardSlots(ActiveTrain run)
        {
            if (run.MainCrates.Count == 0) return;
            int free = 0;
            foreach (HackableLockedCrate c in run.MainCrates)
            {
                if (c?.inventory != null) free += Math.Max(0, c.inventory.capacity - c.inventory.itemList.Count);
            }
            if (free < 2 && run.MainCrates[0]?.inventory != null)
            {
                run.MainCrates[0].inventory.capacity += 2 - free;
                run.MainCrates[0].inventory.MarkDirty();
            }
        }

        private void SpawnTrainTank(ActiveTrain run, TrainCar wagon)
        {
            Vector3 worldPos = wagon.transform.TransformPoint(settings.TankLocalPosition);
            BradleyAPC tank = GameManager.server.CreateEntity(TankPrefab, worldPos, wagon.transform.rotation) as BradleyAPC;
            if (tank == null) throw new InvalidOperationException("Failed to create train BradleyAPC");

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

            tank.SetParent(wagon, true, true);
            tank.transform.localPosition = settings.TankLocalPosition;
            tank.transform.localRotation = Quaternion.identity;
            tank.InitializeHealth(settings.Combat.TankHealth, settings.Combat.TankHealth);
            tank.SendNetworkUpdateImmediate();

            RegisterOwnedEntity(tank);
            ulong id = tank.net.ID.Value;
            run.BossIds.Add(id);
            activeTanks[id] = new TankState
            {
                NetId = id,
                Tank = tank,
                MaxAllowedHp = settings.Combat.TankHealth
            };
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

        private void SpawnEscortHeli(ActiveTrain run, int slot)
        {
            Vector3 center = GetTrainCenter(run);
            float height = settings.Combat.EscortHeight + (slot % 2) * 8f;
            Vector3 spawnPos = center + new Vector3(slot == 0 ? -45f : 45f, height, 0f);

            PatrolHelicopter heli = GameManager.server.CreateEntity(HeliPrefab, spawnPos) as PatrolHelicopter;
            if (heli == null) throw new InvalidOperationException("Failed to create train escort helicopter");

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

            Vector3 initial = new Vector3(spawnPos.x, Mathf.Max(spawnPos.y, center.y + height), spawnPos.z);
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
                OrbitCenter = center,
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

        private void WaitForDeckAiReady(string runId, int attemptsLeft)
        {
            if (unloading || active == null || active.Id != runId || active.Phase != TrainPhase.Forming) return;
            ActiveTrain run = active;

            bool allReady = true;
            foreach (DeckGuard g in run.Guards.Values)
            {
                if (!g.Alive || g.Npc == null || g.Npc.IsDestroyed) continue;
                if (g.Npc.Brain?.Senses == null || g.Npc.Brain.Events == null || g.Npc.Brain.Navigator == null || GetDeckAttackContainer(g.Npc.Brain) == null)
                {
                    allReady = false;
                    break;
                }
            }

            if (!allReady)
            {
                if (attemptsLeft > 0)
                {
                    timer.Once(0.25f, () => WaitForDeckAiReady(runId, attemptsLeft - 1));
                    return;
                }
                EndActiveTrain("EndAiTimeout", true);
                return;
            }

            foreach (DeckGuard g in run.Guards.Values)
            {
                if (!g.Alive || g.Npc == null || g.Npc.IsDestroyed) continue;
                g.Npc.Brain.ListenRange = 10f;
                if (SenseListenRangeField != null && g.Npc.Brain.Senses != null)
                {
                    SenseListenRangeField.SetValue(g.Npc.Brain.Senses, 10f);
                }
                DisableDeckNavigator(g.Npc);
            }

            run.Phase = TrainPhase.Patrol;
            run.LastTickAt = Time.realtimeSinceStartup;
            EventCore?.Call("SetEventFireLifetime", EventTag, settings.Schedule.FireLifetimeSeconds);
            UpdateMapMarker(true);

            BroadcastKey("PatrolStarted", p => new object[] { TierLabel(p, run.TierKey), run.MainCrates.Count });
        }

        private static void DisableDeckNavigator(ScientistNPC npc)
        {
            BaseNavigator nav = npc?.Brain?.Navigator;
            if (nav == null) return;
            nav.CanUseNavMesh = false;
            nav.CanUseAStar = false;
            nav.CanUseBaseNav = false;
            nav.CanUseCustomNav = false;
            nav.Pause();
            if (nav.Agent != null && nav.Agent.enabled)
            {
                nav.Agent.enabled = false;
            }
        }

        private void RegisterTrainCar(TrainCar car)
        {
            if (car?.net == null) return;
            trainCarIds.Add(car.net.ID.Value);
            RegisterOwnedEntity(car);
        }

        private void CancelTrainDecay(TrainCar car)
        {
            if (car == null) return;
            car.CancelInvoke("DecayTick");
            CancelFacepunchInvokeByName(car, "DecayTick");
            TrainDecayingForField?.SetValue(car, 0f);
            NextTick(() =>
            {
                if (car == null || car.IsDestroyed) return;
                car.CancelInvoke("DecayTick");
                CancelFacepunchInvokeByName(car, "DecayTick");
                TrainDecayingForField?.SetValue(car, 0f);
            });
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

        private void RegisterOwnedEntity(BaseEntity entity)
        {
            if (entity == null || entity.IsDestroyed || entity.net == null) return;
            ownedEntities[entity.net.ID.Value] = entity;
            EventCore?.Call("RegisterEntity", entity, EventTag, 0UL, null, active?.Id);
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

            if (CrateMapMarkerField != null)
            {
                BaseEntity marker = CrateMapMarkerField.GetValue(crate) as BaseEntity;
                if (marker != null && !marker.IsDestroyed) marker.Kill();
                CrateMapMarkerField.SetValue(crate, null);
            }
        }

        #endregion

        #region Main, Deck AI & Boss Ticks

        private void TickMain()
        {
            if (!IsCoreReady()) return;

            float rtNow = Time.realtimeSinceStartup;
            long unixNow = NowUnix();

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
                if (!settings.AutomaticScheduling || !settings.DeckLayoutValidated || store == null) return;
                if (!settings.ValidatedTiers.Contains(store.NextTier)) return;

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
                    if (!StartTrain(store.NextTier, out string err))
                    {
                        PrintWarning("Scheduled ArmoredTrainEvent failed to start (" + err + "); retrying in 5 minutes.");
                        store.NextSpawnUnix = unixNow + 300;
                        dirty = true;
                    }
                }
                return;
            }

            ActiveTrain run = active;
            float elapsed = Mathf.Clamp(rtNow - run.LastTickAt, 0f, 5f);
            run.LastTickAt = rtNow;

            if (run.Phase == TrainPhase.Forming) return;

            if (!AreTrainCarsIntact(run))
            {
                EndActiveTrain("EndInterrupted", true);
                return;
            }

            // Refill turret ammo in combat and keep decay zeroed
            foreach (TrainCar car in run.Cars)
            {
                if (car != null && !car.IsDestroyed) TrainDecayingForField?.SetValue(car, 0f);
            }
            if (run.Phase == TrainPhase.Combat)
            {
                foreach (AutoTurret turret in run.Turrets.Values)
                {
                    if (turret == null || turret.IsDestroyed || !run.AliveEnemies.Contains(turret.net.ID.Value)) continue;
                    if (turret.GetTotalAmmo() < settings.Combat.TurretAmmoRefillThreshold)
                    {
                        Item ammo = ItemManager.CreateByName(settings.Combat.TurretAmmo, settings.Combat.TurretAmmoRefillAmount);
                        if (ammo != null && !ammo.MoveToContainer(turret.inventory)) ammo.Remove();
                    }
                }
            }

            if (run.Phase == TrainPhase.Patrol)
            {
                run.PatrolSeconds += elapsed;
                if (run.PatrolSeconds >= settings.Schedule.PatrolMaxSeconds)
                {
                    EndActiveTrain("EndPatrolCap", false);
                    return;
                }

                StepTrainPatrolMotion(run, elapsed);
            }
            else if (run.Phase == TrainPhase.Combat)
            {
                StopTrain(run);
                TrySettleVictory(run);
                if (active != run || run.Phase != TrainPhase.Combat) return;

                if (HasPresentFighter(run) || HasPendingBossCrash(run))
                {
                    run.AbsentSeconds = 0f;
                }
                else
                {
                    run.AbsentSeconds += elapsed;
                    if (run.AbsentSeconds >= settings.Schedule.AbandonTimeoutSeconds)
                    {
                        AbandonToPatrol(run);
                    }
                }
            }
            else if (run.Phase == TrainPhase.Looting)
            {
                StopTrain(run);
                if (rtNow >= run.LootUntilRealtime)
                {
                    EndActiveTrain("EndLootDone", false);
                    return;
                }
            }

            if (rtNow - run.LastMarkerAt >= settings.Marker.UpdateIntervalSeconds)
            {
                UpdateMapMarker(false);
            }
        }

        private void StepTrainPatrolMotion(ActiveTrain run, float elapsed)
        {
            TrainEngine engine = run.Engine;
            if (engine == null || engine.IsDestroyed || engine.FrontTrackSection == null || engine.completeTrain == null)
            {
                EndActiveTrain("EndOffTrack", true);
                return;
            }

            bool hazard = engine.FrontAtEndOfLine
                || engine.FrontTrackSection.HasValidHazardWithin(
                    engine,
                    engine.FrontWheelSplineDist,
                    0f,
                    60f,
                    TrainTrackSpline.TrackSelection.Default,
                    Mathf.Max(1f, engine.GetTrackSpeed()),
                    engine.RearTrackSection,
                    null);

            if (!hazard)
            {
                Vector3 frontPos = engine.GetFrontOfTrainPos();
                Vector3 enginePos = engine.transform.position;
                Vector3 engineFwd = engine.transform.forward;
                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p == null || p.IsNpc) continue;
                    if (Vector3.Distance(p.transform.position, frontPos) < 15f
                        && Vector3.Dot(p.transform.position - enginePos, engineFwd) > 0f)
                    {
                        hazard = true;
                        break;
                    }
                }
            }

            if (hazard)
            {
                StopTrain(run);
                run.BlockedSeconds += elapsed;
                if (run.BlockedSeconds >= settings.Schedule.BlockedDespawnSeconds)
                {
                    EndActiveTrain("EndBlocked", false);
                }
            }
            else
            {
                run.BlockedSeconds = 0f;
                if (engine.GetTrackSpeed() < -0.05f)
                {
                    StopTrain(run);
                }
                else
                {
                    float targetSpeed = engine.IsCoupledBackwards() ? -settings.SpeedMetresPerSecond : settings.SpeedMetresPerSecond;
                    engine.completeTrain.SetTrackSpeedCinematic(targetSpeed, 100000f);
                }
            }
        }

        private static void StopTrain(ActiveTrain run)
        {
            if (run == null) return;
            foreach (TrainCar car in run.Cars)
            {
                if (car == null || car.IsDestroyed || car.completeTrain == null) continue;
                car.completeTrain.SetTrackSpeedCinematic(0f, 1000000f);
                car.completeTrain.CinematicBrake(1000000f);
            }
        }

        private static bool AreTrainCarsIntact(ActiveTrain run)
        {
            if (run == null || run.Engine == null || run.Engine.IsDestroyed || run.Engine.completeTrain == null) return false;
            CompleteTrain ct = run.Engine.completeTrain;
            for (int i = 0; i < run.Cars.Count; i++)
            {
                TrainCar car = run.Cars[i];
                if (car == null || car.IsDestroyed || car.completeTrain != ct) return false;
            }
            return true;
        }

        private void TickDeckGuards()
        {
            ActiveTrain run = active;
            if (run == null || (run.Phase != TrainPhase.Patrol && run.Phase != TrainPhase.Combat)) return;

            float rtNow = Time.realtimeSinceStartup;

            foreach (DeckGuard g in run.Guards.Values)
            {
                if (!g.Alive || g.Npc == null || g.Npc.IsDestroyed || g.Npc.IsDead()) continue;
                if (g.Wagon == null || g.Wagon.IsDestroyed) continue;

                float dt = Mathf.Clamp(rtNow - g.LastDeckTickAt, 0f, 1f);
                g.LastDeckTickAt = rtNow;

                ScientistNPC npc = g.Npc;
                if (npc.GetParentEntity() != g.Wagon) npc.SetParent(g.Wagon, true, true);
                DisableDeckNavigator(npc);

                BasePlayer visibleEnemy = UpdateDeckCombat(run, g, rtNow);
                if (run.Phase != TrainPhase.Combat) continue;

                Vector3 currentLocal = npc.transform.localPosition;
                if (rtNow >= g.NextMovePickAt)
                {
                    Vector3 desired = visibleEnemy == null
                        ? g.SpawnLocal
                        : g.Wagon.transform.InverseTransformPoint(visibleEnemy.transform.position);
                    float x = Mathf.Clamp(
                        Mathf.Clamp(desired.x, g.SpawnLocal.x - 0.4f, g.SpawnLocal.x + 0.4f),
                        -settings.DeckHalfWidth, settings.DeckHalfWidth);
                    float z = Mathf.Clamp(
                        Mathf.Clamp(desired.z, g.SpawnLocal.z - 0.7f, g.SpawnLocal.z + 0.7f),
                        -settings.DeckHalfLength, settings.DeckHalfLength);
                    g.MoveTarget = new Vector3(x, currentLocal.y, z);
                    g.NextMovePickAt = rtNow + UnityEngine.Random.Range(2f, 4f);
                }

                Vector3 step = Vector3.MoveTowards(currentLocal, g.MoveTarget, settings.DeckMovementSpeed * dt);
                if (g.GroundedOnce && (step - currentLocal).sqrMagnitude <= 0.0004f) continue;
                if (!TryFindDeckFloor(g.Wagon, step, out Vector3 grounded)) continue;
                g.GroundedOnce = true;
                g.MoveTarget.y = grounded.y;
                if ((grounded - currentLocal).sqrMagnitude <= 0.0004f) continue;

                Vector3 worldDelta = g.Wagon.transform.TransformPoint(grounded) - npc.transform.position;
                if (worldDelta.sqrMagnitude > 0.0001f)
                {
                    RaycastHit[] hits = Physics.CapsuleCastAll(
                        npc.transform.position + g.Wagon.transform.up * 0.35f,
                        npc.transform.position + g.Wagon.transform.up * 1.5f,
                        0.28f,
                        worldDelta.normalized,
                        worldDelta.magnitude,
                        Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore);

                    bool blocked = false;
                    for (int h = 0; h < hits.Length; h++)
                    {
                        BaseEntity e = hits[h].collider?.ToBaseEntity();
                        if (e != null && e != npc && e != g.Wagon && e.GetParentEntity() != npc)
                        {
                            blocked = true;
                            break;
                        }
                    }
                    if (blocked) continue;
                }

                npc.transform.localPosition = grounded;
                npc.SendNetworkUpdate();
            }
        }

        private BasePlayer UpdateDeckCombat(ActiveTrain run, DeckGuard g, float rtNow)
        {
            ScientistNPC npc = g.Npc;
            BaseAIBrain brain = npc.Brain;
            AIStateContainer container = GetDeckAttackContainer(brain);
            if (brain?.Senses == null || brain.Events == null || brain.Navigator == null || container == null) return null;

            BasePlayer target = null;
            if (run.Phase == TrainPhase.Combat && Vector3.Distance(npc.transform.position, run.CombatCenter) <= settings.Combat.CombatZoneRadius)
            {
                float bestSqr = brain.SenseRange * brain.SenseRange;
                foreach (ulong memberId in run.Members)
                {
                    BasePlayer p = BasePlayer.FindByID(memberId);
                    if (!IsFighter(run, p)) continue;
                    float sqr = (p.transform.position - npc.transform.position).sqrMagnitude;
                    if (sqr < bestSqr && npc.CanSeeTarget(p))
                    {
                        bestSqr = sqr;
                        target = p;
                    }
                }
            }

            if (g.LastTarget != null && g.LastTarget != target)
            {
                brain.Senses.Memory.SetLOS(g.LastTarget, false);
            }

            g.LastTarget = target;
            if (target == null)
            {
                SetDeckTargetMemory(brain, container, null);
                brain.Navigator.ClearFacingDirectionOverride();
                return null;
            }

            brain.Senses.Memory.SetKnown(target, npc, brain.Senses);
            brain.Senses.Memory.SetLOS(target, true);
            SetDeckTargetMemory(brain, container, target);
            brain.Navigator.SetFacingDirectionEntity(target);
            brain.Navigator.ApplyFacingDirectionOverride();

            if (brain.CurrentState?.StateType != container.State && rtNow >= g.NextStateSwitchAt)
            {
                g.NextStateSwitchAt = rtNow + 2f;
                if (brain.SwitchToState(container.State, container.ID))
                {
                    SetDeckTargetMemory(brain, container, target);
                }
            }

            return target;
        }

        private static AIStateContainer GetDeckAttackContainer(BaseAIBrain brain)
        {
            AIStateContainer container = brain?.AIDesign?.GetFirstStateContainerOfType(AIState.Combat);
            if (container?.Events == null) return null;
            for (int i = 0; i < container.Events.Count; i++)
            {
                if (container.Events[i].EventType == AIEventType.AttackTick) return container;
            }
            return null;
        }

        private static void SetDeckTargetMemory(BaseAIBrain brain, AIStateContainer container, BasePlayer target)
        {
            if (brain?.Events?.Memory == null || container == null) return;
            if (brain.Events.CurrentInputMemorySlot >= 0 && brain.Events.CurrentInputMemorySlot != 4)
            {
                brain.Events.Memory.Entity.Set(target, brain.Events.CurrentInputMemorySlot);
            }
            if (container.InputMemorySlot >= 0)
            {
                brain.Events.Memory.Entity.Set(target, container.InputMemorySlot);
            }
            for (int i = 0; i < container.Events.Count; i++)
            {
                BaseAIEvent ev = container.Events[i];
                if (ev.EventType == AIEventType.AttackTick && ev.InputEntityMemorySlot >= 0)
                {
                    brain.Events.Memory.Entity.Set(target, ev.InputEntityMemorySlot);
                }
            }
        }

        private bool TryFindDeckFloor(TrainCar wagon, Vector3 local, out Vector3 grounded)
        {
            grounded = local;
            if (Mathf.Abs(local.x) > settings.DeckHalfWidth || Mathf.Abs(local.z) > settings.DeckHalfLength) return false;

            Vector3 origin = wagon.transform.TransformPoint(local) + wagon.transform.up * 2f;
            RaycastHit[] hits = Physics.RaycastAll(origin, -wagon.transform.up, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            for (int i = 0; i < hits.Length; i++)
            {
                BaseEntity entity = hits[i].collider?.ToBaseEntity();
                if (entity == wagon && Vector3.Dot(hits[i].normal, wagon.transform.up) >= 0.65f)
                {
                    grounded = wagon.transform.InverseTransformPoint(hits[i].point) + Vector3.up * 0.05f;
                    return true;
                }
            }
            return false;
        }

        private void TickBosses()
        {
            if (active == null || (activeTanks.Count == 0 && activeHelis.Count == 0)) return;
            ActiveTrain run = active;
            float rtNow = Time.realtimeSinceStartup;
            bool inCombat = run.Phase == TrainPhase.Combat;
            Vector3 anchor = inCombat ? run.CombatCenter : GetTrainCenter(run);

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

        private bool HasPendingBossCrash(ActiveTrain run)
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
            ActiveTrain run = active;
            if (run == null || run.Phase != TrainPhase.Patrol || target == null || hit == null) return false;
            if (!IsRealAlivePlayer(player) || !ReferenceEquals(hit.Initiator, player)) return false;
            if (hit.damageTypes != null && hit.damageTypes.Total() <= 0f) return false;

            Vector3 center = GetTrainCenter(run);
            if (Vector3.Distance(player.transform.position, target.transform.position) > settings.Combat.ClaimMaxTargetDistance) return false;
            if (Vector3.Distance(player.transform.position, center) > settings.Combat.ClaimMaxCenterDistance) return false;

            StopTrain(run);
            run.CombatCenter = center;
            run.Phase = TrainPhase.Combat;
            run.AbsentSeconds = 0f;
            run.Members.Clear();

            HashSet<ulong> team = GetCurrentTeam(player.userID);
            foreach (ulong id in team) run.Members.Add(id);

            SetTrainTurretsOnline(run, true);
            RefreshNearbyTeamTurrets(run);
            UpdateMapMarker(true);

            BroadcastKey("Claimed", p => new object[] { TierLabel(p, run.TierKey), settings.Combat.CombatZoneRadius.ToString("0", CultureInfo.InvariantCulture), (settings.Schedule.AbandonTimeoutSeconds / 60f).ToString("0", CultureInfo.InvariantCulture) });
            return true;
        }

        private void AbandonToPatrol(ActiveTrain run)
        {
            run.Members.Clear();
            run.AbsentSeconds = 0f;
            run.Phase = TrainPhase.Patrol;

            EventCore?.Call("ClearEventFire", EventTag);
            SetTrainTurretsOnline(run, false);

            foreach (TankState ts in activeTanks.Values)
            {
                if (ts.Tank != null && !ts.Tank.IsDestroyed) ts.Tank.targetList.Clear();
            }

            RefreshNearbyTeamTurrets(run);
            UpdateMapMarker(true);
            BroadcastKey("Released", p => new object[] { TierLabel(p, run.TierKey) });
        }

        private void SetTrainTurretsOnline(ActiveTrain run, bool online)
        {
            foreach (AutoTurret turret in run.Turrets.Values)
            {
                if (turret == null || turret.IsDestroyed) continue;
                turret.SetTarget(null);
                turret.SetIsOnline(online);
            }
        }

        private void TrySettleVictory(ActiveTrain run)
        {
            if (run == null || run.Phase != TrainPhase.Combat) return;
            if (run.AliveEnemies.Count > 0) return;
            if (run.DefeatedBossIds.Count < run.BossIds.Count) return;

            StopTrain(run);
            SetTrainTurretsOnline(run, false);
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
                    CatExperience?.Call("AwardEventXp", "train." + run.TierKey, run.XpParticipants, false);
                }
            }

            EventCore?.Call("ExtendLootProtection", EventTag, settings.Schedule.LootDurationSeconds, true);

            foreach (HackableLockedCrate crate in run.MainCrates)
            {
                if (crate != null && !crate.IsDestroyed)
                {
                    ConfigureHackableCrate(crate, true);
                    EventCore?.Call("ProtectLoot", crate, run.Members, settings.Schedule.LootDurationSeconds, EventTag, run.Id, 0UL, false);
                }
            }

            run.Phase = TrainPhase.Looting;
            run.LootUntilRealtime = Time.realtimeSinceStartup + settings.Schedule.LootDurationSeconds;
            UpdateMapMarker(true);

            int mins = Mathf.RoundToInt(settings.Schedule.LootDurationSeconds / 60f);
            BroadcastKey("Cleared", p => new object[] { TierLabel(p, run.TierKey), mins, run.MainCrates.Count });
        }

        private void GrantCompletionBonuses(ActiveTrain run)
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
                    foreach (HackableLockedCrate crate in run.MainCrates)
                    {
                        if (crate != null && !crate.IsDestroyed && crate.inventory != null)
                        {
                            CatRaidMe.Call("TryInjectEventDrop", crate.inventory, "train." + run.TierKey);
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

        private static bool InsertIntoAnyMainCrate(ActiveTrain run, Item item)
        {
            foreach (HackableLockedCrate crate in run.MainCrates)
            {
                if (crate == null || crate.IsDestroyed || crate.inventory == null) continue;
                if (crate.inventory.itemList.Count >= crate.inventory.capacity) continue;
                if (item.MoveToContainer(crate.inventory, -1, false))
                {
                    crate.inventory.MarkDirty();
                    return true;
                }
            }
            return false;
        }

        private void EndActiveTrain(string reason, bool maintenance)
        {
            ActiveTrain run = active;
            if (run == null) return;

            active = null;
            lastEndSummary = reason;

            StopTrain(run);

            if (!string.IsNullOrEmpty(run.MarkerId))
            {
                EventCore?.Call("RemoveMarker", run.MarkerId);
                run.MarkerId = null;
            }

            EventCore?.Call("ClearEventFire", EventTag);

            foreach (HackableLockedCrate crate in run.MainCrates) SafeDestroyLoot(crate);
            foreach (DeckGuard g in run.Guards.Values)
            {
                if (g.Npc != null && !g.Npc.IsDestroyed) g.Npc.Kill();
            }
            foreach (AutoTurret t in run.Turrets.Values)
            {
                if (t != null && !t.IsDestroyed)
                {
                    t.inventory?.Clear();
                    ItemManager.DoRemoves();
                    t.Kill();
                }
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
            foreach (TrainCar car in run.Cars)
            {
                if (car != null && !car.IsDestroyed)
                {
                    DetachNonNpcPlayers(car);
                    car.Kill();
                }
            }

            if (maintenance)
            {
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
            trainCarIds.Clear();
            deckNpcIds.Clear();
            turretIds.Clear();
            activeCrates.Clear();
            activeTanks.Clear();
            activeHelis.Clear();
            bossDeathWindows.Clear();
            currentBossDeath = null;
            SetActiveHooks(false);

            ScheduleNextRun();

            bool silentPatrolEnd = (reason == "EndPatrolCap" || reason == "EndBlocked") && run.Phase == TrainPhase.Patrol;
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

            if (active != null && active.Phase == TrainPhase.Combat && !ts.Dead)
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

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit)
        {
            if (active == null || victim == null || hit == null) return null;
            return EvaluateDamage(victim, hit) == true ? (object)true : null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (active == null || victim == null || hit == null) return null;
            if (EvaluateDamage(victim, hit) == false)
            {
                hit.damageTypes.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                return true;
            }
            return null;
        }

        private bool? EvaluateDamage(BaseEntity victim, HitInfo hit)
        {
            ActiveTrain run = active;
            if (run == null) return null;

            bool victimOwned = IsOurEntity(victim);
            if (run.Phase == TrainPhase.Looting) return victimOwned ? (bool?)false : null;

            if (victimOwned)
            {
                if (run.Phase == TrainPhase.Patrol && hit.InitiatorPlayer != null && !hit.InitiatorPlayer.IsNpc)
                {
                    TryClaim(hit.InitiatorPlayer, victim, hit);
                }

                ulong vid = victim.net?.ID.Value ?? 0UL;
                bool isGuard = run.Guards.ContainsKey(vid);
                bool isTurret = run.Turrets.ContainsKey(vid);
                bool isBoss = activeTanks.ContainsKey(vid) || activeHelis.ContainsKey(vid);

                // Locomotive, wagons, crates are 100% invulnerable (including decay)
                if (!isGuard && !isTurret && !isBoss) return false;
                if (run.Phase != TrainPhase.Combat) return false;

                BasePlayer attacker = hit.InitiatorPlayer;
                if (attacker != null && !attacker.IsNpc)
                {
                    if (!IsFighter(run, attacker)) return false;
                    if (!activeHelis.ContainsKey(vid)
                        && Vector3.Distance(victim.transform.position, run.CombatCenter) > settings.Combat.CombatZoneRadius + 10f)
                    {
                        return false;
                    }
                    bool directOrExplosive = ReferenceEquals(hit.Initiator, attacker)
                        || hit.Initiator is TimedExplosive
                        || hit.Initiator is BaseProjectile;
                    if (directOrExplosive)
                    {
                        run.XpParticipants.Add(attacker.userID);
                        if (activeHelis.TryGetValue(vid, out HeliState hitHeli))
                        {
                            hitHeli.LastValidAttacker = attacker.userID;
                        }
                    }
                    return directOrExplosive ? (bool?)true : false;
                }

                // Native PatrolHelicopter internal Generic hull damage (weakspot destruction / crash kill)
                if (activeHelis.TryGetValue(vid, out HeliState internalHeli)
                    && !internalHeli.Dead
                    && internalHeli.LastValidAttacker != 0UL
                    && IsHeliInternalGenericDamage(hit))
                {
                    return true;
                }

                // Team-owned player AutoTurret exception: Scientists ONLY (never train turrets or bosses)
                if (isGuard && hit.Initiator is AutoTurret turret && IsTeamPlayerTurret(run, turret))
                {
                    if (Vector3.Distance(victim.transform.position, run.CombatCenter) <= settings.Combat.CombatZoneRadius)
                    {
                        return true;
                    }
                }

                return false;
            }

            if (!IsOurDamageSource(hit)) return null;
            if (run.Phase != TrainPhase.Combat) return false;

            if (victim is BasePlayer player)
            {
                return IsFighter(run, player);
            }

            if (victim is BaseVehicle vehicle)
            {
                return vehicle.OwnerID != 0
                    && run.Members.Contains(vehicle.OwnerID)
                    && Vector3.Distance(vehicle.transform.position, run.CombatCenter) <= settings.Combat.CombatZoneRadius;
            }

            return false;
        }

        private void OnEntityDeath(ScientistNPC npc, HitInfo info)
        {
            if (active == null || npc?.net == null) return;
            ulong id = npc.net.ID.Value;
            if (!active.Guards.TryGetValue(id, out DeckGuard guard) || !guard.Alive) return;

            guard.Alive = false;
            guard.DeathMembers = new HashSet<ulong>(active.Members);
            active.AliveEnemies.Remove(id);
            deckNpcIds.Remove(id);

            UpdateMapMarker(false);
            TrySettleVictory(active);
        }

        private void OnEntityDeath(AutoTurret turret, HitInfo info)
        {
            if (active == null || turret?.net == null) return;
            ulong id = turret.net.ID.Value;
            if (!active.Turrets.ContainsKey(id)) return;

            turret.inventory?.Clear();
            ItemManager.DoRemoves();
            active.AliveEnemies.Remove(id);
            turretIds.Remove(id);

            UpdateMapMarker(false);
            TrySettleVictory(active);
        }

        private void OnEntityDeath(BradleyAPC tank, HitInfo info)
        {
            if (active == null || tank?.net == null) return;
            ulong id = tank.net.ID.Value;
            if (!activeTanks.TryGetValue(id, out TankState ts) || ts.Dead) return;

            ts.Dead = true;
            BeginBossDeathWindow(active, id, tank.transform.position);
        }

        private object OnPatrolHelicopterKill(PatrolHelicopter heli, HitInfo info)
        {
            if (active == null || heli?.net == null) return null;
            ulong id = heli.net.ID.Value;
            if (!activeHelis.TryGetValue(id, out HeliState hs)) return null;

            if (hs.Dead || active.Phase != TrainPhase.Combat) return true;

            bool validKill = hs.Downed;
            if (!validKill && info != null)
            {
                BasePlayer attacker = info.InitiatorPlayer;
                if (attacker != null && !attacker.IsNpc)
                {
                    bool directOrExplosive = ReferenceEquals(info.Initiator, attacker)
                        || info.Initiator is TimedExplosive
                        || info.Initiator is BaseProjectile;
                    validKill = directOrExplosive && IsFighter(active, attacker);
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

        private void DetonateEscortHeli(ActiveTrain run, HeliState hs, HitInfo info)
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

            BeginBossDeathWindow(run, hs.NetId, heli.transform.position);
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
            BeginBossDeathWindow(active, id, heli.transform.position);
        }

        private void BeginBossDeathWindow(ActiveTrain run, ulong bossId, Vector3 pos)
        {
            var window = new BossDeathWindow
            {
                BossId = bossId,
                EventId = run.Id,
                Position = pos,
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

        private void MarkBossDefeated(ActiveTrain run, ulong bossId)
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
            if (!active.Guards.TryGetValue(npc.net.ID.Value, out DeckGuard guard)) return;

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
            trainCarIds.Remove(id);
            deckNpcIds.Remove(id);
            turretIds.Remove(id);
            activeCrates.Remove(id);
            if (historicalCorpseClaims.Remove(id) && active == null && ownedEntities.Count == 0 && historicalCorpseClaims.Count == 0)
            {
                SyncEntityKillHook();
            }
        }

        private object OnNpcTarget(NPCPlayer npc, BaseEntity target)
        {
            if (active == null || npc?.net == null || !active.Guards.ContainsKey(npc.net.ID.Value)) return null;
            if (active.Phase != TrainPhase.Combat || !IsFighter(active, target as BasePlayer)) return true;
            return null;
        }

        private object CanEntityBeTargeted(BaseEntity target, BaseEntity attacker)
        {
            if (active == null) return null;

            if (attacker?.net != null && turretIds.Contains(attacker.net.ID.Value))
            {
                return active.Phase == TrainPhase.Combat && IsFighter(active, target as BasePlayer);
            }

            if (target?.net != null && active.Guards.ContainsKey(target.net.ID.Value) && attacker is AutoTurret turret)
            {
                return active.Phase == TrainPhase.Combat
                    && IsTeamPlayerTurret(active, turret)
                    && Vector3.Distance(target.transform.position, active.CombatCenter) <= settings.Combat.CombatZoneRadius;
            }

            return null;
        }

        private object OnTurretTarget(AutoTurret turret, BaseCombatEntity target)
        {
            if (active == null || turret?.net == null) return null;

            if (turretIds.Contains(turret.net.ID.Value))
            {
                return active.Phase == TrainPhase.Combat && IsFighter(active, target as BasePlayer) ? null : (object)true;
            }

            if (target?.net != null && active.Guards.ContainsKey(target.net.ID.Value))
            {
                if (active.Phase == TrainPhase.Combat
                    && IsTeamPlayerTurret(active, turret)
                    && Vector3.Distance(target.transform.position, active.CombatCenter) <= settings.Combat.CombatZoneRadius)
                {
                    return null;
                }
                return true;
            }

            return null;
        }

        private object CanHelicopterTarget(PatrolHelicopterAI ai, BasePlayer player)
        {
            if (activeHelis.Count == 0 || ai?.helicopterBase?.net == null) return null;
            if (!activeHelis.TryGetValue(ai.helicopterBase.net.ID.Value, out HeliState hs)) return null;
            if (hs.Dead || hs.Downed || ai.IsDead || active == null || active.Phase != TrainPhase.Combat || !IsFighter(active, player)) return false;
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
            if (hs.Dead || hs.Downed || turret._heliAI.IsDead || active == null || active.Phase != TrainPhase.Combat || !IsFighter(active, target as BasePlayer)) return true;
            return null;
        }

        private object CanLootEntity(BasePlayer player, StorageContainer container)
        {
            if (turretIds.Count == 0 || container?.net == null) return null;
            return turretIds.Contains(container.net.ID.Value) ? (object)false : null;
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

        private object OnTurretAuthorize(AutoTurret turret, BasePlayer player)
        {
            if (turretIds.Count == 0 || turret?.net == null) return null;
            return turretIds.Contains(turret.net.ID.Value) ? (object)false : null;
        }

        private object OnTurretClearList(AutoTurret turret, BasePlayer player)
        {
            if (turretIds.Count == 0 || turret?.net == null) return null;
            return turretIds.Contains(turret.net.ID.Value) ? (object)false : null;
        }

        private object OnTrainCarUncouple(TrainCar trainCar, BasePlayer player)
        {
            if (trainCarIds.Count == 0 || trainCar?.net == null) return null;
            return trainCarIds.Contains(trainCar.net.ID.Value) ? (object)false : null;
        }

        private object CanTrainCarCouple(TrainCar trainCar, TrainCar them)
        {
            if (trainCarIds.Count == 0 && spawningWagon == null && spawningWagonPartner == null) return null;

            bool firstOurs = (trainCar?.net != null && trainCarIds.Contains(trainCar.net.ID.Value))
                || (spawningWagon != null && ReferenceEquals(trainCar, spawningWagon))
                || (spawningWagonPartner != null && ReferenceEquals(trainCar, spawningWagonPartner));
            bool secondOurs = (them?.net != null && trainCarIds.Contains(them.net.ID.Value))
                || (spawningWagon != null && ReferenceEquals(them, spawningWagon))
                || (spawningWagonPartner != null && ReferenceEquals(them, spawningWagonPartner));

            if (!firstOurs && !secondOurs) return null;
            if (firstOurs && secondOurs && active?.Phase == TrainPhase.Forming) return null;
            return false;
        }

        private object ShouldBLPopulate_Container(ulong id)
        {
            return activeCrates.Contains(id) ? (object)false : null;
        }

        private void RefreshNearbyTeamTurrets(ActiveTrain run)
        {
            if (run == null || TriggerEnterMethod == null) return;
            var turrets = new List<AutoTurret>();
            Vis.Entities(run.CombatCenter, settings.Combat.CombatZoneRadius + 40f, turrets);

            foreach (AutoTurret turret in turrets)
            {
                if (turret == null || turret.IsDestroyed || turret is NPCAutoTurret) continue;
                if (turret.net != null && turretIds.Contains(turret.net.ID.Value)) continue;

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
                    bool allowed = teamOwned && run.Phase == TrainPhase.Combat && !npc.IsDead();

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
            ActiveTrain run = active;
            if (run == null) return;

            run.LastMarkerAt = Time.realtimeSinceStartup;
            Vector3 pos = run.Phase == TrainPhase.Combat || run.Phase == TrainPhase.Looting
                ? run.CombatCenter
                : GetTrainCenter(run);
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

        private string BuildMarkerLabel(ActiveTrain run)
        {
            string state;
            switch (run.Phase)
            {
                case TrainPhase.Forming:
                    state = "编组中 / Forming / Сборка";
                    break;
                case TrainPhase.Patrol:
                    state = "巡逻·可认领 / Open / Свободен";
                    break;
                case TrainPhase.Combat:
                    int remaining = run.AliveEnemies.Count + (run.BossIds.Count - run.DefeatedBossIds.Count);
                    state = $"交战·余 / Combat ({remaining}) / Бой: {remaining}";
                    break;
                case TrainPhase.Looting:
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
            return $"[{run.Tier.Name}]列车 / {tierEn} Train / {tierRu} поезд | {state}";
        }

        private static Vector3 GetTrainCenter(ActiveTrain run)
        {
            if (run == null || run.Cars.Count == 0) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            int count = 0;
            for (int i = 0; i < run.Cars.Count; i++)
            {
                TrainCar car = run.Cars[i];
                if (car != null && !car.IsDestroyed)
                {
                    sum += car.transform.position;
                    count++;
                }
            }
            return count > 0 ? sum / count : Vector3.zero;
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

        private bool IsFighter(ActiveTrain run, BasePlayer player)
        {
            if (run == null || run.Phase != TrainPhase.Combat || !IsRealAlivePlayer(player)) return false;
            if (!run.Members.Contains(player.userID)) return false;
            return Vector3.Distance(player.transform.position, run.CombatCenter) <= settings.Combat.CombatZoneRadius;
        }

        private bool HasPresentFighter(ActiveTrain run)
        {
            foreach (ulong memberId in run.Members)
            {
                if (IsFighter(run, BasePlayer.FindByID(memberId))) return true;
            }
            return false;
        }

        private bool IsTeamPlayerTurret(ActiveTrain run, AutoTurret turret)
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
