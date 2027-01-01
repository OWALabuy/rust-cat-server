using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("OilRigWaves", "OWALabuy", "2.2.0")]
    [Description("Unified Small/Large Oil Rig wave event, helipad tank & nuclear warhead boss phase, activity card drops, and native crate spawn restoration powered by EventCore.")]
    public sealed class OilRigWaves : RustPlugin
    {
        private const string EventTag = "OilRigWaves";
        private const string PatchId = "owalabuy.oilrigwaves.v2";
        private const string HudUi = "OilRigWaves.Status";
        private const string PermissionCardTest = "oilrigcards.test";
        private const string CardShortname = "keycard_red";
        private const string M249Shortname = "lmg.m249";
        private const string SmallRigPrefab = "assets/bundled/prefabs/autospawn/monument/offshore/oilrig_2.prefab";
        private const string LargeRigPrefab = "assets/bundled/prefabs/autospawn/monument/offshore/oilrig_1.prefab";
        private const string NativeOilRigCratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_oilrig.prefab";
        private const string HeliCratePrefab = "assets/prefabs/npc/patrol helicopter/heli_crate.prefab";
        private const string BradleyCratePrefab = "assets/prefabs/npc/m2bradley/bradley_crate.prefab";
        private const string TankPrefab = "assets/prefabs/npc/m2bradley/bradleyapc.prefab";
        private const string TankExplosionEffect = "assets/prefabs/npc/m2bradley/effects/bradley_explosion.prefab";
        private const string DefaultWarheadPrefab = "assets/bundled/prefabs/modding/events/twitch/nuclear_warhead.prefab";
        private const string DefaultWarheadCorePrefab = "assets/prefabs/deployable/water barrel/waterbarrel.prefab";
        private const string DefaultSirenPrefab = "assets/prefabs/deployable/playerioents/lights/sirenlight/electric.sirenlight.deployed.prefab";
        private static readonly HashSet<string> WildMilitaryPrefabs = new HashSet<string>(StringComparer.Ordinal)
        {
            "assets/bundled/prefabs/radtown/crate_normal.prefab",
            "assets/bundled/prefabs/radtown/underwater_labs/crate_normal.prefab"
        };
        private static readonly HashSet<string> WildElitePrefabs = new HashSet<string>(StringComparer.Ordinal)
        {
            "assets/bundled/prefabs/radtown/crate_elite.prefab",
            "assets/bundled/prefabs/radtown/underwater_labs/crate_elite.prefab"
        };
        private static readonly string[] TierOrder = { "easy", "medium", "hard", "elite" };

        private const BindingFlags AllInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // Cached reflection members for native Rust oil-rig internals (zero per-call lookup).
        private static readonly FieldInfo MonumentsField = typeof(TerrainPath).GetField("Monuments", AllInstance);
        private static readonly MethodInfo CancelLootTimerMethod = typeof(LootContainer).GetMethod("CancelLootRefreshCountdown", AllInstance);
        private static readonly MethodInfo StartLootTimerMethod = typeof(LootContainer).GetMethod("StartLootRefreshCountdown", AllInstance);
        private static readonly FieldInfo LootTimerLengthField = typeof(LootContainer).GetField("currentLootCountdownLength", AllInstance);
        private static readonly FieldInfo LootTimerStartField = typeof(LootContainer).GetField("timeAtLootCountdownStarted", AllInstance);
        private static readonly FieldInfo SpawnInstanceEntityField = typeof(SpawnPointInstance).GetField("Entity", AllInstance);
        private static readonly FieldInfo SpawnInstanceUserField = typeof(SpawnPointInstance).GetField("parentSpawnPointUser", AllInstance);
        private static readonly FieldInfo SpawnInstancePointField = typeof(SpawnPointInstance).GetField("parentSpawnPoint", AllInstance);
        private static readonly FieldInfo SpawnInstanceNotifiedField = typeof(SpawnPointInstance).GetField("notified", AllInstance);
        private static readonly FieldInfo SpawnGroupPointsField = typeof(SpawnGroup).GetField("spawnPoints", AllInstance);
        private static readonly MethodInfo SetSpawningActiveMethod = typeof(BaseSpawnPoint).GetMethod("SetSpawningActive", AllInstance);
        private static readonly FieldInfo MainGunTargetField = typeof(BradleyAPC).GetField("mainGunTarget", AllInstance);
        private static readonly FieldInfo TurretAimVectorField = typeof(BradleyAPC).GetField("turretAimVector", AllInstance);
        private static readonly FieldInfo TriggerInterestLayersField = typeof(TriggerBase).GetField("interestLayers", AllInstance);
        private static readonly FieldInfo TriggerSphereColliderField = typeof(TriggerRadiation).GetField("sphereCollider", AllInstance);

        [PluginReference]
        private Plugin EventCore;

        [PluginReference]
        private Plugin RaidableBases;

        [PluginReference]
        private Plugin CatExperience;

        [PluginReference]
        private Plugin CatRaidMe;

        private static OilRigWaves instance;

        private PluginConfig settings;
        private StoreData data;
        private Harmony harmony;
        private Timer tickTimer;
        private Timer saveTimer;
        private bool ready;
        private bool dirty;
        private bool dataLoadFailed;

        // Bound monuments on current map
        private readonly Dictionary<string, BoundSite> sites = new Dictionary<string, BoundSite>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, BoundSite> readerToSite = new Dictionary<ulong, BoundSite>();

        // Active & retained runs
        private readonly Dictionary<string, ActiveRun> runsBySite = new Dictionary<string, ActiveRun>(StringComparer.Ordinal);
        private readonly Dictionary<string, ActiveRun> runsById = new Dictionary<string, ActiveRun>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, ActiveRun> mainCrateToRun = new Dictionary<ulong, ActiveRun>();
        private readonly Dictionary<ulong, ActiveRun> extraCrateToRun = new Dictionary<ulong, ActiveRun>();
        private readonly Dictionary<ulong, ActiveRun> tankCrateToRun = new Dictionary<ulong, ActiveRun>();
        private readonly Dictionary<ulong, ActiveRun> npcToRun = new Dictionary<ulong, ActiveRun>();
        private readonly Dictionary<ulong, ActiveRun> planeToRun = new Dictionary<ulong, ActiveRun>();
        private readonly Dictionary<ulong, ActiveRun> corpseToRun = new Dictionary<ulong, ActiveRun>();
        private readonly Dictionary<ulong, ActiveRun> tankToRun = new Dictionary<ulong, ActiveRun>();
        private readonly Dictionary<ulong, ActiveRun> warheadToRun = new Dictionary<ulong, ActiveRun>();
        private readonly Dictionary<ulong, WarheadNodeState> warheadVisualToNode = new Dictionary<ulong, WarheadNodeState>();
        private readonly HashSet<ulong> warheadAuxIds = new HashSet<ulong>();
        private readonly Dictionary<string, RetainedRun> retainedBySite = new Dictionary<string, RetainedRun>(StringComparer.Ordinal);
        private readonly List<BurnedCorpseWindow> burnedCorpseWindows = new List<BurnedCorpseWindow>();

        // Runtime prefab probe results for nuclear warhead node (populated once in OnServerInitialized)
        private bool warheadPrefabReady;
        private string warheadPrefabType = string.Empty;
        private bool warheadPrefabHasCollider;

        // Card drop lookup & idempotent tracking
        private readonly Dictionary<ulong, string> skinToTier = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, RegisteredCardCrate> pendingCardCrates = new Dictionary<ulong, RegisteredCardCrate>();

        // Rate-limited player warnings & HUD text cache
        private readonly Dictionary<ulong, float> noticeCooldown = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, string> lastHudText = new Dictionary<ulong, string>();

        // Narrow synchronous boarding capture scope (replaces global GameManager.CreateEntity patch!)
        private ActiveRun boardingRun;
        private WaveDelivery boardingDelivery;

        #region Config & Data Models

        private sealed class Vec3
        {
            public float X;
            public float Y;
            public float Z;

            public Vec3() { }
            public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
            public Vector3 ToVector3() => new Vector3(X, Y, Z);
        }

        private sealed class RigLayoutConfig
        {
            public string Id = string.Empty;
            public string MonumentPrefab = string.Empty;
            public bool Large;
            public Vec3 Reader = new Vec3();
            public Vec3 MainCrate = new Vec3();
            public Vec3 Door = new Vec3();
            public Vec3 ZoneCenter = new Vec3();
            public Vec3 ZoneSize = new Vec3();
            public Vec3 Landing = new Vec3();
            public Vec3 Approach = new Vec3();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3> Crates = new List<Vec3>();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3> WarheadNodes = new List<Vec3>();
            public float TankSpawnYOffset = 0.25f;
            public string NativeMainPrefab = NativeOilRigCratePrefab;
            public string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
            public string Ch47Prefab = "assets/prefabs/npc/ch47/ch47scientists.entity.prefab";
            public string HeavyPassengerPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
            public float MatchTolerance = 1.0f;
            public float LandingClearance = 8.0f;
        }

        private sealed class TierWaveConfig
        {
            public int Waves = 3;
            public int HeavyPerWave = 6;
            public int ExtraCrates = 2;
            public int LootSeconds = 1800;
            public bool EnableTankBoss;
            public float TankHealth = 1500f;
            public int TankCrateCount = 1;
            public bool GuaranteeM249InTankCrate = true;
            public int WarheadNodeCount;
            public float WarheadNodeHealth = 800f;
            public float WarheadShieldPerNode = 0.5f;
            public float WarheadRadiationRadius = 14f;
            public float WarheadRadiationAmount = 15f;
        }

        private sealed class BossMechanicsConfig
        {
            public string WarheadVisualPrefab = DefaultWarheadPrefab;
            public string WarheadFallbackCorePrefab = DefaultWarheadCorePrefab;
            public string SirenLightPrefab = DefaultSirenPrefab;
            public float SirenLocalOffsetY = 2.15f;
            public float WarheadRadiationFalloff = 0.25f;
            public bool WarheadRadiationScaleByArmor = true;
            public bool WarheadRadiationBypassArmor = false;
            public float TankDeployMinDelaySeconds = 10f;
            public float TankDeployMaxWaitSeconds = 28f;
            public float TankPadSafeRadius = 7.5f;
            public float TankBulletDamageScale = 0.25f;
            public float TankDamageToPlayerScale = 0.75f;
            public float TankTargetRange = 95f;
            public float MaxWarheadShieldReduction = 0.85f;
            public string TankBonusAmmoShortname = "ammo.rifle";
            public int TankBonusAmmoAmount = 100;
        }

        private sealed class CardDropConfig
        {
            public bool Enabled = true;
            public bool EnableBossAdapter = true;
            public bool EnableNativeAdapter = true;
            public bool EnableTestCommand = false;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, ulong> Skins = DefaultCardSkins();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, string> Names = DefaultCardNames();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, double> DropChances = DefaultDropChances();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, double> OilRigRunCardChances = DefaultOilRigRunCardChances();
            public double LargeRigCardChanceBonus = 0.0;
        }

        private sealed class TimersConfig
        {
            public int ActivationTimeoutSeconds = 1200;
            public int CombatTimeoutSeconds = 7200;
            public int AbsenceTimeoutSeconds = 1200;
            public int FirstWaveDelaySeconds = 60;
            public int WaveIntervalSeconds = 60;
            public float HelipadClearDistance = 40f;
            public int HudRefreshSeconds = 5;
            public float PostFinishCrateProtectSeconds = 1800f;
        }

        private sealed class PluginConfig
        {
            public bool Enabled;
            public int MaxConcurrent = 2;
            public int MaxLivingNpcs = 140;
            public int DeliveryTimeoutSeconds = 300;
            public int LootWarningSeconds = 60;
            public CardDropConfig Cards = new CardDropConfig();
            public TimersConfig Timers = new TimersConfig();
            public BossMechanicsConfig Boss = new BossMechanicsConfig();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, TierWaveConfig> SmallRigTiers = DefaultSmallTiers();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, TierWaveConfig> LargeRigTiers = DefaultLargeTiers();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<RigLayoutConfig> Layouts = DefaultLayouts();
        }

        private sealed class ActiveRunRecord
        {
            public ulong OwnerId;
            public string TierKey = string.Empty;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public HashSet<ulong> RolledCrateNetIds = new HashSet<ulong>();
            public Dictionary<ulong, List<string>> PendingRefunds = new Dictionary<ulong, List<string>>();
            public Dictionary<string, ActiveRunRecord> ActiveRunRecords = new Dictionary<string, ActiveRunRecord>(StringComparer.Ordinal);
        }

        private sealed class BoundSite
        {
            public RigLayoutConfig Layout;
            public MonumentInfo Monument;
            public Vector3 Origin;
            public Quaternion Rotation;
            public Quaternion InverseRotation;
            public Vector3 WorldZoneCenter;
            public Vector3 HalfZoneSize;
            public Vector3 WorldReader;
            public Vector3 WorldMainCrate;
            public Vector3 WorldDoor;
            public Vector3 WorldLanding;
            public Vector3 WorldApproach;
            public readonly List<PuzzleReset> Resets = new List<PuzzleReset>();
        }

        private sealed class WaveDelivery
        {
            public int WaveNumber;
            public ulong PlaneNetId;
            public CH47HelicopterAIController Plane;
            public Vector3 HoldPosition;
            public float DispatchedAt;
            public float DeadlineAt;
            public int ExpectedPassengers;
            public int LandedPassengers;
            public bool Completed;
            public readonly List<HumanNPC> Passengers = new List<HumanNPC>();
        }

        private sealed class NativeCrateBackup
        {
            public bool ShouldDecay;
            public bool ShouldRefresh;
            public float MinRefresh;
            public float MaxRefresh;
            public float RefreshRemaining;
            public bool WasHacking;
            public bool WasHacked;
            public bool WasLootable;
        }

        private sealed class WarheadNodeState
        {
            public ulong NodeId;
            public ulong VisualNetId;
            public ulong SirenNetId;
            public ActiveRun Run;
            public BaseCombatEntity CombatEntity;
            public BaseEntity VisualEntity;
            public SirenLight SirenEntity;
            public GameObject RadiationObject;
            public ProtectionProperties ProtectionClone;
            public Vector3 Position;
            public float MaxHealth;
            public bool Alive;
        }

        private sealed class ActiveRun
        {
            public string Id;
            public BoundSite Site;
            public string TierKey;
            public TierWaveConfig Tier;
            public ulong Owner;
            public HashSet<ulong> Members;
            public readonly HashSet<ulong> XpParticipants = new HashSet<ulong>();
            public string Phase; // AwaitingActivation | Battle | AwaitingLoot | Looting
            public bool RunCardRolled;
            public HackableLockedCrate MainCrate;
            public NativeCrateBackup MainBackup;
            public readonly List<HackableLockedCrate> ExtraCrates = new List<HackableLockedCrate>();
            public readonly List<LootContainer> TankCrates = new List<LootContainer>();
            public readonly List<WaveDelivery> Deliveries = new List<WaveDelivery>();
            public readonly Dictionary<ulong, Vector3> NpcHomes = new Dictionary<ulong, Vector3>();
            public readonly HashSet<HumanNPC> LivingNpcs = new HashSet<HumanNPC>();
            public readonly List<WarheadNodeState> Warheads = new List<WarheadNodeState>();
            public bool BossScheduled;
            public bool BossDeployed;
            public float BossDeployEarliestAt;
            public float BossDeployDeadlineAt;
            public BradleyAPC Tank;
            public ulong TankNetId;
            public ProtectionProperties TankProtectionClone;
            public Vector3 TankLastSentAim;
            public float TankLastAimSyncAt;
            public bool TankAlive;
            public bool TankDefeated;
            public int TotalExpectedNpcs;
            public int TotalLandedNpcs;
            public int TotalKilledNpcs;
            public int WavesDispatched;
            public float ActivationDeadline;
            public float CombatDeadline;
            public float AbsenceDeadline;
            public float NextWaveAt;
            public float LootDeadline;
            public float NextHudUpdateAt;
            public bool LootWarningSent;
            public bool MainCrateEmptied;
            public int ExtraCratesEmptied;
            public string MarkerId;
            public bool Ended;
        }

        private sealed class RetainedRun
        {
            public string Id;
            public BoundSite Site;
            public ulong Owner;
            public HashSet<ulong> Members;
            public readonly HashSet<ulong> XpParticipants = new HashSet<ulong>();
            public readonly HashSet<HumanNPC> LivingNpcs = new HashSet<HumanNPC>();
            public readonly List<CH47HelicopterAIController> Planes = new List<CH47HelicopterAIController>();
        }

        private sealed class BurnedCorpseWindow
        {
            public Vector3 Position;
            public string RunId;
            public HashSet<ulong> Members;
            public float ExpiresAt;
        }

        private sealed class RegisteredCardCrate
        {
            public ulong NetId;
            public string EventId;
            public string Source;
            public string Difficulty;
        }

        private static Dictionary<string, ulong> DefaultCardSkins()
        {
            return new Dictionary<string, ulong>(StringComparer.Ordinal)
            {
                ["easy"] = 910260901UL,
                ["medium"] = 910260902UL,
                ["hard"] = 910260903UL,
                ["elite"] = 910260904UL
            };
        }

        private static Dictionary<string, string> DefaultCardNames()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["easy"] = "Oil Rig Card - Easy",
                ["medium"] = "Oil Rig Card - Medium",
                ["hard"] = "Oil Rig Card - Hard",
                ["elite"] = "Oil Rig Card - Elite"
            };
        }

        private static Dictionary<string, double> DefaultDropChances()
        {
            return new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["dome"] = 0.15,
                ["boss_heli"] = 0.04,
                ["boss_tank"] = 0.04,
                ["wild_military"] = 0.15,
                ["wild_elite"] = 0.0,
                ["wild_locked"] = 0.0
            };
        }

        private static Dictionary<string, double> DefaultOilRigRunCardChances()
        {
            return new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["easy"] = 0.50,
                ["medium"] = 0.40,
                ["hard"] = 0.30,
                ["elite"] = 0.15
            };
        }

        private static Dictionary<string, TierWaveConfig> DefaultSmallTiers()
        {
            return new Dictionary<string, TierWaveConfig>(StringComparer.Ordinal)
            {
                ["easy"] = new TierWaveConfig { Waves = 3, HeavyPerWave = 6, ExtraCrates = 2, LootSeconds = 1800, EnableTankBoss = false },
                ["medium"] = new TierWaveConfig { Waves = 4, HeavyPerWave = 6, ExtraCrates = 4, LootSeconds = 2100, EnableTankBoss = false },
                ["hard"] = new TierWaveConfig
                {
                    Waves = 4, HeavyPerWave = 6, ExtraCrates = 6, LootSeconds = 2400,
                    EnableTankBoss = true, TankHealth = 1500f, TankCrateCount = 1, GuaranteeM249InTankCrate = true,
                    WarheadNodeCount = 1, WarheadNodeHealth = 800f, WarheadShieldPerNode = 0.50f,
                    WarheadRadiationRadius = 14f, WarheadRadiationAmount = 15f
                },
                ["elite"] = new TierWaveConfig
                {
                    Waves = 5, HeavyPerWave = 6, ExtraCrates = 8, LootSeconds = 2700,
                    EnableTankBoss = true, TankHealth = 2500f, TankCrateCount = 2, GuaranteeM249InTankCrate = true,
                    WarheadNodeCount = 2, WarheadNodeHealth = 1000f, WarheadShieldPerNode = 0.35f,
                    WarheadRadiationRadius = 16f, WarheadRadiationAmount = 22f
                }
            };
        }

        private static Dictionary<string, TierWaveConfig> DefaultLargeTiers()
        {
            return new Dictionary<string, TierWaveConfig>(StringComparer.Ordinal)
            {
                ["easy"] = new TierWaveConfig { Waves = 4, HeavyPerWave = 10, ExtraCrates = 4, LootSeconds = 2100, EnableTankBoss = false },
                ["medium"] = new TierWaveConfig { Waves = 5, HeavyPerWave = 10, ExtraCrates = 6, LootSeconds = 2400, EnableTankBoss = false },
                ["hard"] = new TierWaveConfig
                {
                    Waves = 4, HeavyPerWave = 10, ExtraCrates = 8, LootSeconds = 2700,
                    EnableTankBoss = true, TankHealth = 1500f, TankCrateCount = 1, GuaranteeM249InTankCrate = true,
                    WarheadNodeCount = 1, WarheadNodeHealth = 800f, WarheadShieldPerNode = 0.50f,
                    WarheadRadiationRadius = 14f, WarheadRadiationAmount = 15f
                },
                ["elite"] = new TierWaveConfig
                {
                    Waves = 5, HeavyPerWave = 10, ExtraCrates = 10, LootSeconds = 3000,
                    EnableTankBoss = true, TankHealth = 2500f, TankCrateCount = 2, GuaranteeM249InTankCrate = true,
                    WarheadNodeCount = 2, WarheadNodeHealth = 1000f, WarheadShieldPerNode = 0.35f,
                    WarheadRadiationRadius = 16f, WarheadRadiationAmount = 22f
                }
            };
        }

        private static List<Vec3> DefaultWarheadNodes(bool large)
        {
            if (large)
            {
                return new List<Vec3>
                {
                    new Vec3(13.8f, 36.4f, 9.6f),
                    new Vec3(3.5f, 36.4f, -1.2f)
                };
            }
            return new List<Vec3>
            {
                new Vec3(13.6f, 30.02f, -1.2f),
                new Vec3(11.3f, 30.02f, -28.5f)
            };
        }

        private static List<RigLayoutConfig> DefaultLayouts()
        {
            return new List<RigLayoutConfig>
            {
                new RigLayoutConfig
                {
                    Id = "small-oilrig",
                    MonumentPrefab = SmallRigPrefab,
                    Large = false,
                    Reader = new Vec3(26.23204f, 27.0059814f, -7.65036f),
                    MainCrate = new Vec3(27.0659f, 27.1812668f, -9.36541f),
                    Door = new Vec3(27.074976f, 27.1919975f, -7.708254f),
                    ZoneCenter = new Vec3(18.7174988f, 14.91f, -16.68471f),
                    ZoneSize = new Vec3(79.99717f, 90.28f, 84.94948f),
                    Landing = new Vec3(38.7160835f, 31.5149975f, -10.39332f),
                    Approach = new Vec3(158.71608f, 91.515f, -10.39332f),
                    Crates = new List<Vec3>
                    {
                        new Vec3(17.93f, 30.02f, 0.5f),
                        new Vec3(17.93f, 30.02f, 3.91f),
                        new Vec3(9.29f, 30.0f, -2.84f),
                        new Vec3(6.65f, 30.02f, 1.79f),
                        new Vec3(10.05f, 30.0f, -31.89f),
                        new Vec3(13.22f, 30.03f, -29.49f),
                        new Vec3(12.57f, 30.03f, -25.16f),
                        new Vec3(9.12f, 29.99f, -24.34f)
                    },
                    WarheadNodes = DefaultWarheadNodes(false)
                },
                new RigLayoutConfig
                {
                    Id = "large-oilrig",
                    MonumentPrefab = LargeRigPrefab,
                    Large = true,
                    Reader = new Vec3(-12.0038195f, 36.398f, 2.544951f),
                    MainCrate = new Vec3(-13.1002588f, 36.401844f, -1.15582037f),
                    Door = new Vec3(-12.1019754f, 36.3211441f, 1.65389013f),
                    ZoneCenter = new Vec3(6.466014f, 35.0590019f, -0.02f),
                    ZoneSize = new Vec3(83.2680359f, 126.342f, 119.979958f),
                    Landing = new Vec3(28.10003f, 45.13f, 4.850019f),
                    Approach = new Vec3(148.100037f, 105.13f, 4.850019f),
                    Crates = new List<Vec3>
                    {
                        new Vec3(15.88f, 36.4f, 11.51f),
                        new Vec3(12.3f, 36.4f, 11.7f),
                        new Vec3(11.17f, 36.4f, 7.45f),
                        new Vec3(11.28f, 36.4f, 4.51f),
                        new Vec3(15.14f, 36.4f, 4.05f),
                        new Vec3(14.92f, 36.4f, 1.79f),
                        new Vec3(2.26f, 36.4f, 1.09f),
                        new Vec3(15.81f, 36.15f, -2.6f),
                        new Vec3(12.41f, 36.15f, -2.35f),
                        new Vec3(9.53f, 36.15f, -2.22f)
                    },
                    WarheadNodes = DefaultWarheadNodes(true)
                }
            };
        }

        protected override void LoadDefaultConfig()
        {
            settings = new PluginConfig { Enabled = false };
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<PluginConfig>() ?? new PluginConfig { Enabled = false };
            }
            catch (Exception ex)
            {
                PrintError("Failed to read OilRigWaves config; plugin disabled: " + ex.Message);
                settings = new PluginConfig { Enabled = false };
            }

            NormalizeConfig(settings);
            RebuildCardSkinMap();
        }

        private static void NormalizeConfig(PluginConfig cfg)
        {
            cfg.MaxConcurrent = Mathf.Clamp(cfg.MaxConcurrent, 1, 4);
            cfg.MaxLivingNpcs = Mathf.Clamp(cfg.MaxLivingNpcs, 10, 300);
            cfg.DeliveryTimeoutSeconds = Math.Max(60, cfg.DeliveryTimeoutSeconds);
            cfg.LootWarningSeconds = Math.Max(10, cfg.LootWarningSeconds);

            if (cfg.Cards == null) cfg.Cards = new CardDropConfig();
            if (cfg.Cards.Skins == null) cfg.Cards.Skins = DefaultCardSkins();
            if (cfg.Cards.Names == null) cfg.Cards.Names = DefaultCardNames();
            if (cfg.Cards.DropChances == null) cfg.Cards.DropChances = DefaultDropChances();
            if (cfg.Cards.OilRigRunCardChances == null) cfg.Cards.OilRigRunCardChances = DefaultOilRigRunCardChances();

            Dictionary<string, ulong> defSkins = DefaultCardSkins();
            Dictionary<string, string> defNames = DefaultCardNames();
            Dictionary<string, double> defRunChances = DefaultOilRigRunCardChances();
            foreach (string key in TierOrder)
            {
                if (!cfg.Cards.Skins.TryGetValue(key, out ulong sk) || sk == 0) cfg.Cards.Skins[key] = defSkins[key];
                if (!cfg.Cards.Names.TryGetValue(key, out string nm) || string.IsNullOrWhiteSpace(nm)) cfg.Cards.Names[key] = defNames[key];
                if (!cfg.Cards.OilRigRunCardChances.TryGetValue(key, out double rc) || double.IsNaN(rc) || double.IsInfinity(rc))
                {
                    cfg.Cards.OilRigRunCardChances[key] = defRunChances[key];
                }
                else
                {
                    cfg.Cards.OilRigRunCardChances[key] = Math.Max(0d, Math.Min(1d, rc));
                }
            }
            if (double.IsNaN(cfg.Cards.LargeRigCardChanceBonus) || double.IsInfinity(cfg.Cards.LargeRigCardChanceBonus))
            {
                cfg.Cards.LargeRigCardChanceBonus = 0d;
            }
            cfg.Cards.LargeRigCardChanceBonus = Math.Max(0d, Math.Min(0.5d, cfg.Cards.LargeRigCardChanceBonus));

            foreach (KeyValuePair<string, double> pair in DefaultDropChances())
            {
                if (!cfg.Cards.DropChances.ContainsKey(pair.Key)) cfg.Cards.DropChances[pair.Key] = pair.Value;
            }
            foreach (string key in new List<string>(cfg.Cards.DropChances.Keys))
            {
                double v = cfg.Cards.DropChances[key];
                cfg.Cards.DropChances[key] = (double.IsNaN(v) || double.IsInfinity(v)) ? 0d : Math.Max(0d, Math.Min(1d, v));
            }

            if (cfg.Timers == null) cfg.Timers = new TimersConfig();
            if (cfg.Timers.ActivationTimeoutSeconds < 60) cfg.Timers.ActivationTimeoutSeconds = 1200;
            if (cfg.Timers.CombatTimeoutSeconds < 300) cfg.Timers.CombatTimeoutSeconds = 7200;
            if (cfg.Timers.AbsenceTimeoutSeconds < 60) cfg.Timers.AbsenceTimeoutSeconds = 1200;
            if (cfg.Timers.FirstWaveDelaySeconds < 5) cfg.Timers.FirstWaveDelaySeconds = 60;
            if (cfg.Timers.WaveIntervalSeconds < 10) cfg.Timers.WaveIntervalSeconds = 60;
            if (cfg.Timers.HelipadClearDistance < 10f) cfg.Timers.HelipadClearDistance = 40f;
            if (cfg.Timers.HudRefreshSeconds < 1) cfg.Timers.HudRefreshSeconds = 5;
            if (cfg.Timers.PostFinishCrateProtectSeconds < 60f) cfg.Timers.PostFinishCrateProtectSeconds = 1800f;

            if (cfg.Boss == null) cfg.Boss = new BossMechanicsConfig();
            if (string.IsNullOrWhiteSpace(cfg.Boss.WarheadVisualPrefab)) cfg.Boss.WarheadVisualPrefab = DefaultWarheadPrefab;
            if (string.IsNullOrWhiteSpace(cfg.Boss.WarheadFallbackCorePrefab)) cfg.Boss.WarheadFallbackCorePrefab = DefaultWarheadCorePrefab;
            if (string.IsNullOrWhiteSpace(cfg.Boss.SirenLightPrefab)) cfg.Boss.SirenLightPrefab = DefaultSirenPrefab;
            cfg.Boss.WarheadRadiationFalloff = Mathf.Clamp01(cfg.Boss.WarheadRadiationFalloff);
            cfg.Boss.TankDeployMinDelaySeconds = Mathf.Clamp(cfg.Boss.TankDeployMinDelaySeconds, 3f, 60f);
            cfg.Boss.TankDeployMaxWaitSeconds = Mathf.Max(cfg.Boss.TankDeployMinDelaySeconds + 5f, cfg.Boss.TankDeployMaxWaitSeconds);
            cfg.Boss.TankPadSafeRadius = Mathf.Clamp(cfg.Boss.TankPadSafeRadius, 3f, 18f);
            cfg.Boss.TankBulletDamageScale = Mathf.Clamp(cfg.Boss.TankBulletDamageScale, 0.05f, 1f);
            cfg.Boss.TankDamageToPlayerScale = Mathf.Clamp(cfg.Boss.TankDamageToPlayerScale, 0.1f, 2f);
            cfg.Boss.TankTargetRange = Mathf.Clamp(cfg.Boss.TankTargetRange, 30f, 150f);
            cfg.Boss.MaxWarheadShieldReduction = Mathf.Clamp(cfg.Boss.MaxWarheadShieldReduction, 0f, 0.90f);
            cfg.Boss.TankBonusAmmoAmount = Math.Max(0, cfg.Boss.TankBonusAmmoAmount);

            if (cfg.SmallRigTiers == null || cfg.SmallRigTiers.Count == 0) cfg.SmallRigTiers = DefaultSmallTiers();
            if (cfg.LargeRigTiers == null || cfg.LargeRigTiers.Count == 0) cfg.LargeRigTiers = DefaultLargeTiers();
            Dictionary<string, TierWaveConfig> defSmall = DefaultSmallTiers();
            Dictionary<string, TierWaveConfig> defLarge = DefaultLargeTiers();
            foreach (string key in TierOrder)
            {
                if (!cfg.SmallRigTiers.ContainsKey(key)) cfg.SmallRigTiers[key] = defSmall[key];
                if (!cfg.LargeRigTiers.ContainsKey(key)) cfg.LargeRigTiers[key] = defLarge[key];
                NormalizeTier(cfg.SmallRigTiers[key]);
                NormalizeTier(cfg.LargeRigTiers[key]);
            }

            if (cfg.Layouts == null || cfg.Layouts.Count == 0) cfg.Layouts = DefaultLayouts();
            foreach (RigLayoutConfig layout in cfg.Layouts)
            {
                if (layout == null) continue;
                if (layout.WarheadNodes == null || layout.WarheadNodes.Count == 0)
                {
                    layout.WarheadNodes = DefaultWarheadNodes(layout.Large);
                }
                if (layout.TankSpawnYOffset < 0f || layout.TankSpawnYOffset > 3f)
                {
                    layout.TankSpawnYOffset = 0.25f;
                }
            }
        }

        private static void NormalizeTier(TierWaveConfig tier)
        {
            if (tier == null) return;
            tier.Waves = Mathf.Clamp(tier.Waves, 1, 12);
            tier.HeavyPerWave = Mathf.Clamp(tier.HeavyPerWave, 1, 20);
            tier.ExtraCrates = Mathf.Clamp(tier.ExtraCrates, 0, 12);
            tier.LootSeconds = Math.Max(300, tier.LootSeconds);
            tier.TankHealth = Mathf.Clamp(tier.TankHealth, 250f, 20000f);
            tier.TankCrateCount = Mathf.Clamp(tier.TankCrateCount, 1, 4);
            tier.WarheadNodeCount = Mathf.Clamp(tier.WarheadNodeCount, 0, 4);
            tier.WarheadNodeHealth = Mathf.Clamp(tier.WarheadNodeHealth, 100f, 10000f);
            tier.WarheadShieldPerNode = Mathf.Clamp(tier.WarheadShieldPerNode, 0f, 0.85f);
            tier.WarheadRadiationRadius = Mathf.Clamp(tier.WarheadRadiationRadius, 4f, 40f);
            tier.WarheadRadiationAmount = Mathf.Clamp(tier.WarheadRadiationAmount, 1f, 100f);
        }

        private void RebuildCardSkinMap()
        {
            skinToTier.Clear();
            if (settings?.Cards?.Skins == null) return;
            foreach (string key in TierOrder)
            {
                if (settings.Cards.Skins.TryGetValue(key, out ulong skin) && skin != 0)
                {
                    skinToTier[skin] = key;
                }
            }
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            permission.RegisterPermission(PermissionCardTest, this);
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Tier.easy"] = "Easy",
                ["Tier.medium"] = "Medium",
                ["Tier.hard"] = "Hard",
                ["Tier.elite"] = "Elite",
                ["CardBanner"] = "Oil Rig Card - {0}",
                ["SiteLarge"] = "Large Oil Rig",
                ["SiteSmall"] = "Small Oil Rig",
                ["StatusRefundHint"] = " | Pending card refunds: {0} (/oilrig claim)",
                ["StatusLine"] = "Swipe an Oil Rig card at Small/Large Oil Rig's red door ({0}/{1} active).{2}",
                ["TestCardUsage"] = "Usage: /oilrigcard.test easy|medium|hard|elite",
                ["TestCardGiven"] = "Issued {0} Oil Rig card.",
                ["ErrClosed"] = "Oil Rig waves are currently closed.",
                ["ErrPlayerState"] = "Cannot swipe right now.",
                ["ErrWrongReader"] = "Rig cards only work on Small/Large Oil Rig red doors.",
                ["ErrSiteBusy"] = "This Oil Rig already has an active run.",
                ["ErrServerCap"] = "Server Oil Rig cap reached ({0}).",
                ["ErrBadTier"] = "This tier isn't configured.",
                ["ErrNpcCap"] = "Too many active heavies on the server—try again shortly.",
                ["ErrOutsiders"] = "Non-team players are on the rig.",
                ["ErrDoorState"] = "Red card door isn't closed or ready.",
                ["ErrCrateSuffix"] = "{0}.",
                ["ErrCrateMissing"] = "Main locked crate hasn't spawned yet",
                ["ErrCrateDuplicate"] = "Duplicate main crates detected; contact staff",
                ["ErrCrateActive"] = "Main locked crate is already hacking or unlocked",
                ["ErrLeftovers"] = "Residual heavies or CH47 still on the rig — clear them first.",
                ["ErrHelipadBlocked"] = "Helipad is blocked by a vehicle — clear it first.",
                ["CardSwiped"] = "<color=#F28C52>[Ministry of Peace]</color> {0} Oil Rig clearance active! Hack the main crate within {1} min to draw out heavy hostiles.",
                ["CrateLockedWait"] = "Bonus crates unlock once every wave lands.",
                ["MainCrateBattle"] = "Waves active — crates unlock automatically after the final drop.",
                ["MainCrateOpen"] = "Main crate is already unlocked.",
                ["MembersOnlyTrigger"] = "Only locked team members on the rig can hack the crate.",
                ["ErrNativeConflict"] = "Regular Oil Rig heavies or Chinook are still active—clear them or try again shortly.",
                ["WavesStarted"] = "<color=#F28C52>[Ministry of Peace]</color> {0} Oil Rig assault live: {1} hostile waves of {2} heavies inbound; first CH47 arrives in {3}s.",
                ["LootWarning"] = "<color=#F28C52>[Ministry of Peace]</color> Only {0}s left to clear Oil Rig crates.",
                ["AllWavesLanded"] = "<color=#F28C52>[Ministry of Peace]</color> All {0} waves deployed—every locked crate is open! {1} min collection window starts on first loot.",
                ["LootTimerStarted"] = "Loot timer started ({0} min). Empty all crates to finish early.",
                ["RunFinished"] = "<color=#F28C52>[Ministry of Peace]</color> Oil Rig operation closed: {0}.",
                ["RefundNote"] = " (card refunded; run /oilrig claim if inventory is full)",
                ["RunCancelled"] = "<color=#F28C52>[Ministry of Peace]</color> Oil Rig operation aborted: {0}{1}.",
                ["EndWipe"] = "map wipe",
                ["EndReload"] = "server reload",
                ["EndNotActivated"] = "main crate wasn't hacked within 20 min",
                ["EndCrateLost"] = "main crate disappeared unexpectedly",
                ["EndAbandoned"] = "team left the rig for 20 min",
                ["EndTimeout"] = "2-hour fight cap reached",
                ["EndLootExpired"] = "loot timer ended",
                ["EndLootCleared"] = "all crates looted",
                ["EndHelipadBlocked"] = "helipad blocked by a vehicle",
                ["EndNoHelipad"] = "no valid helipad landing zone",
                ["EndCh47Failed"] = "CH47 failed to spawn",
                ["EndBoardingShort"] = "wave {0} Chinook failed to load all heavies ({1}/{2})",
                ["EndWaveTimeout"] = "wave {0} CH47 delivery timed out",
                ["MembersOnlyAttack"] = "Only locked team members inside the rig zone can fight event enemies.",
                ["HudAwaiting"] = "{0} · {1} | Hack main crate\nTime left {2}",
                ["HudNextWave"] = " | Next {0}",
                ["HudLastWave"] = " | Final drop inbound",
                ["HudBattle"] = "{0} · {1} | Wave {2}/{3}{4}\nDropped {5}/{6} · Heavies {7} · Time {8}",
                ["HudAwaitingLoot"] = "{0} · {1} | Crates open (loot to start timer)\nHeavies {2} · Forfeit {3}",
                ["HudLooting"] = "{0} · {1} | Looting (empty all crates to finish)\nTime left {2}",
                ["ClaimNone"] = "No refunded Oil Rig cards waiting.",
                ["ClaimBagFull"] = "Inventory full. Free a slot, then run /oilrig claim.",
                ["ClaimPartial"] = "Claimed {0} card(s); {1} still stored (inventory full).",
                ["ClaimAll"] = "Claimed all {0} refunded Oil Rig card(s).",
                ["BossIncoming"] = "<color=#F28C52>[Ministry of Peace]</color> Final wave landed! Clear the helipad — Bradley APC and {0} nuclear radiation node(s) deploy once CH47 clears.",
                ["BossDeployed"] = "<color=#F28C52>[Ministry of Peace]</color> Helipad Bradley ({0} HP) deployed with {1} nuclear warhead node(s) ({2}% shield)! Destroy the warheads to break its shield and clear deck radiation.",
                ["BossDeployedNoNodes"] = "<color=#F28C52>[Ministry of Peace]</color> Helipad Bradley ({0} HP) deployed! Destroy it to unlock all crates and drop its M249 Bradley crate.",
                ["WarheadDownRemaining"] = "<color=#F28C52>[Ministry of Peace]</color> Nuclear warhead destroyed ({0} left)! Tank shield dropped to {1}%.",
                ["WarheadAllDown"] = "<color=#F28C52>[Ministry of Peace]</color> All nuclear warheads destroyed! Deck radiation cleared and tank shield broken!",
                ["TankDefeated"] = "<color=#F28C52>[Ministry of Peace]</color> Helipad Bradley destroyed! {0} Bradley crate(s) dropped on the helipad (M249 guaranteed) and all rig crates are unlocked!",
                ["HudBossDeploying"] = "{0} · {1} | Clear helipad! Tank deploying in {2}\nHeavies {3} · Time {4}",
                ["HudBossCombat"] = "{0} · {1} | Tank {2}/{3} HP · Warheads {4} ({5})\nHeavies {6} · Time {7}",
                ["HudShieldActive"] = "Shield {0}%",
                ["HudShieldBroken"] = "Shield down"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Tier.easy"] = "简单",
                ["Tier.medium"] = "中等",
                ["Tier.hard"] = "困难",
                ["Tier.elite"] = "精英",
                ["CardBanner"] = "油井活动卡 · {0}",
                ["SiteLarge"] = "大油井",
                ["SiteSmall"] = "小油井",
                ["StatusRefundHint"] = " | 待领退卡：{0} 张（/oilrig claim）",
                ["StatusLine"] = "大小油井红卡门刷油井活动卡开打（进行中 {0}/{1}）。{2}",
                ["TestCardUsage"] = "用法：/oilrigcard.test easy|medium|hard|elite",
                ["TestCardGiven"] = "已发放 {0} 油井活动卡。",
                ["ErrClosed"] = "油井活动暂未开放。",
                ["ErrPlayerState"] = "当前状态无法刷卡。",
                ["ErrWrongReader"] = "油井活动卡只能刷大小油井红卡门。",
                ["ErrSiteBusy"] = "这座油井正在打活动。",
                ["ErrServerCap"] = "全服油井活动已达上限（{0} 场）。",
                ["ErrBadTier"] = "该档位配置不可用。",
                ["ErrNpcCap"] = "全服重装人数达上限，稍后再刷。",
                ["ErrOutsiders"] = "油井上有外队玩家，请先清场再刷。",
                ["ErrDoorState"] = "红卡门未关闭或状态异常。",
                ["ErrCrateSuffix"] = "{0}。",
                ["ErrCrateMissing"] = "油井主密码箱还没刷新",
                ["ErrCrateDuplicate"] = "检测到重复主箱，请联系管理员处理",
                ["ErrCrateActive"] = "油井主密码箱已在破解或已解锁",
                ["ErrLeftovers"] = "油井还有残留重装或 CH47，清完再刷。",
                ["ErrHelipadBlocked"] = "停机坪被载具占用，请先移开再刷。",
                ["CardSwiped"] = "<color=#F28C52>[和平部]</color> {0} 油井战区通行令已生效！请在 {1} 分钟内启动主密码箱，引出敌方重装增援。",
                ["CrateLockedWait"] = "所有增援波次送达后箱子会自动解锁。",
                ["MainCrateBattle"] = "活动已开打，全部波次抵达后自动解锁所有箱子。",
                ["MainCrateOpen"] = "主密码箱已解锁，直接开舔。",
                ["MembersOnlyTrigger"] = "只有本场锁定队员在油井上才能摸主箱。",
                ["ErrNativeConflict"] = "油井有原生重装或运输机冲突，稍后再试。",
                ["WavesStarted"] = "<color=#F28C52>[和平部]</color> {0}油井清剿打响：敌方将派 {1} 波增援、每波 {2} 名重装，首架敌机 {3} 秒后抵近。",
                ["LootWarning"] = "<color=#F28C52>[和平部]</color> 油井收缴倒计时仅余 {0} 秒，请抓紧撤离物资。",
                ["AllWavesLanded"] = "<color=#F28C52>[和平部]</color> 全部 {0} 波敌军已投入战场，全数密码箱解锁！首开箱后享有 {1} 分钟战利品收缴权。",
                ["LootTimerStarted"] = "搜刮倒计时开启（{0} 分钟），搬空全部箱子提前结束。",
                ["RunFinished"] = "<color=#F28C52>[和平部]</color> 油井清剿行动结案：{0}。",
                ["RefundNote"] = "（卡已退还，包满用 /oilrig claim 补领）",
                ["RunCancelled"] = "<color=#F28C52>[和平部]</color> 油井行动提前终止：{0}{1}。",
                ["EndWipe"] = "新档重置",
                ["EndReload"] = "插件重载",
                ["EndNotActivated"] = "20 分钟内未触发主密码箱",
                ["EndCrateLost"] = "主密码箱异常消失",
                ["EndAbandoned"] = "全队撤离油井超 20 分钟",
                ["EndTimeout"] = "超过 2 小时战斗上限",
                ["EndLootExpired"] = "搜刮时间结束",
                ["EndLootCleared"] = "全部箱子已搬空",
                ["EndHelipadBlocked"] = "停机坪被载具堵住，无法派波",
                ["EndNoHelipad"] = "未找到可用停机坪落点",
                ["EndCh47Failed"] = "增援 CH47 生成失败",
                ["EndBoardingShort"] = "第 {0} 波重装登机异常（{1}/{2}）",
                ["EndWaveTimeout"] = "第 {0} 波运输机投送超时",
                ["MembersOnlyAttack"] = "非本场锁定队员，无法攻击活动敌人。",
                ["HudAwaiting"] = "{0} · {1} | 等待摸主密码箱\n激活剩余 {2}",
                ["HudNextWave"] = " | 下波 {0}",
                ["HudLastWave"] = " | 最后一波抵达中",
                ["HudBattle"] = "{0} · {1} | 波次 {2}/{3}{4}\n已抵达 {5}/{6} · 存活 {7} · 剩余 {8}",
                ["HudAwaitingLoot"] = "{0} · {1} | 箱子已解锁（首开箱开始计时）\n存活敌人 {2} · 离场 {3}",
                ["HudLooting"] = "{0} · {1} | 搜刮阶段（搬空提前结束）\n剩余时间 {2}",
                ["ClaimNone"] = "没有待领的退还油井卡。",
                ["ClaimBagFull"] = "背包满了，腾出空位后再输 /oilrig claim。",
                ["ClaimPartial"] = "已领 {0} 张退卡，还有 {1} 张因包满暂存。",
                ["ClaimAll"] = "已领回全部 {0} 张退还油井卡。",
                ["BossIncoming"] = "<color=#F28C52>[和平部]</color> 全部波次已着陆！请立刻撤离停机坪，敌机撤离后将部署布雷德利坦克与 {0} 颗核辐射节点。",
                ["BossDeployed"] = "<color=#F28C52>[和平部]</color> 停机坪布雷德利（{0} 血）与 {1} 颗核弹头节点（{2}% 减伤护盾）已就位！先炸毁核弹头破盾清辐射，再击毁坦克解锁全数宝箱。",
                ["BossDeployedNoNodes"] = "<color=#F28C52>[和平部]</color> 停机坪布雷德利（{0} 血）已就位！击毁坦克即可掉落 M249 坦克箱并解锁全数宝箱。",
                ["WarheadDownRemaining"] = "<color=#F28C52>[和平部]</color> 核弹头已引爆（剩余 {0} 颗），坦克护盾降至 {1}%！",
                ["WarheadAllDown"] = "<color=#F28C52>[和平部]</color> 全部核弹头已清除！甲板辐射消散，停机坪坦克护盾彻底破除！",
                ["TankDefeated"] = "<color=#F28C52>[和平部]</color> 停机坪布雷德利已击毁！停机坪已掉落 {0} 个坦克箱（保底 M249），全数油井密码箱已解锁！",
                ["HudBossDeploying"] = "{0} · {1} | 撤离停机坪！坦克即将部署 {2}\n存活敌人 {3} · 剩余 {4}",
                ["HudBossCombat"] = "{0} · {1} | 坦克 {2}/{3} · 核弹头 {4}（{5}）\n存活敌人 {6} · 剩余 {7}",
                ["HudShieldActive"] = "护盾 {0}%",
                ["HudShieldBroken"] = "已破盾"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Tier.easy"] = "Лёгкий",
                ["Tier.medium"] = "Средний",
                ["Tier.hard"] = "Сложный",
                ["Tier.elite"] = "Элитный",
                ["CardBanner"] = "Карта нефтевышки [{0}]",
                ["SiteLarge"] = "Большая нефтевышка",
                ["SiteSmall"] = "Малая нефтевышка",
                ["StatusRefundHint"] = " | Карт к возврату: {0} (/oilrig claim)",
                ["StatusLine"] = "Проведите картой нефтевышки по красному считывателю на малой или большой вышке. Активных операций: {0}/{1}.{2}",
                ["TestCardUsage"] = "Использование: /oilrigcard.test easy|medium|hard|elite",
                ["TestCardGiven"] = "Выдана карта нефтевышки [{0}].",
                ["ErrClosed"] = "Операции на нефтевышках временно приостановлены.",
                ["ErrPlayerState"] = "Не удалось считать карту. Проверьте карту и красный считыватель, затем попробуйте снова.",
                ["ErrWrongReader"] = "Карта подходит только к красным считывателям на малой и большой нефтевышках.",
                ["ErrSiteBusy"] = "На этой нефтевышке уже идёт операция.",
                ["ErrServerCap"] = "Достигнут лимит операций на нефтевышках ({0}). Попробуйте позже.",
                ["ErrBadTier"] = "Этот уровень сложности недоступен.",
                ["ErrNpcCap"] = "Достигнут лимит тяжёлых учёных на сервере. Попробуйте позже.",
                ["ErrOutsiders"] = "На нефтевышке есть посторонние. Дождитесь их ухода.",
                ["ErrDoorState"] = "Дверь с красным считывателем открыта или недоступна. Дождитесь закрытия.",
                ["ErrCrateSuffix"] = "{0}.",
                ["ErrCrateMissing"] = "Главный запертый ящик ещё не появился",
                ["ErrCrateDuplicate"] = "На вышке несколько главных ящиков. Сообщите администрации",
                ["ErrCrateActive"] = "Главный ящик уже взламывают или он разблокирован",
                ["ErrLeftovers"] = "На вышке ещё есть тяжёлые учёные или CH47. Повторите попытку, когда вышка освободится.",
                ["ErrHelipadBlocked"] = "Вертолётная площадка занята транспортом. Освободите её перед запуском.",
                ["CardSwiped"] = "<color=#F28C52>[Министерство мира]</color> Допуск на нефтевышку [{0}] выдан! Начните взлом главного ящика в течение {1} мин, чтобы вызвать отряд тяжёлых учёных. Если не успеете, карту не вернут.",
                ["CrateLockedWait"] = "Дополнительные ящики разблокируются после высадки последней волны.",
                ["MainCrateBattle"] = "Подкрепление в пути. После последней высадки все ящики разблокируются автоматически.",
                ["MainCrateOpen"] = "Главный ящик уже разблокирован. Забирайте добычу.",
                ["MembersOnlyTrigger"] = "Начать взлом могут только участники операции на самой нефтевышке.",
                ["ErrNativeConflict"] = "На вышке ещё есть тяжёлые учёные или CH47. Попробуйте позже.",
                ["WavesStarted"] = "<color=#F28C52>[Министерство мира]</color> Операция на нефтевышке [{0}] началась! Волн подкрепления — {1}, тяжёлых учёных в каждой — {2}. Первый CH47 вылетит через {3} с.",
                ["LootWarning"] = "<color=#F28C52>[Министерство мира]</color> На вывоз трофеев с нефтевышки осталось всего {0} с.",
                ["AllWavesLanded"] = "<color=#F28C52>[Министерство мира]</color> Высадка завершена. Всего волн: {0}. Все ящики разблокированы! С момента открытия первого ящика на сбор трофеев отводится {1} мин.",
                ["LootTimerStarted"] = "На сбор добычи отведено {0} мин. Если опустошить все ящики, операция завершится досрочно.",
                ["RunFinished"] = "<color=#F28C52>[Министерство мира]</color> Операция на нефтевышке завершена: {0}.",
                ["RefundNote"] = " (возврат карты оформлен. Если карты нет в инвентаре, владелец может забрать её через /oilrig claim)",
                ["RunCancelled"] = "<color=#F28C52>[Министерство мира]</color> Операция на нефтевышке прервана: {0}{1}.",
                ["EndWipe"] = "вайп карты",
                ["EndReload"] = "перезапуск события",
                ["EndNotActivated"] = "взлом главного ящика не начат за 20 мин",
                ["EndCrateLost"] = "главный ящик неожиданно исчез",
                ["EndAbandoned"] = "вся команда отсутствовала на вышке более 20 мин",
                ["EndTimeout"] = "время боя истекло (2 ч)",
                ["EndLootExpired"] = "время на сбор добычи истекло",
                ["EndLootCleared"] = "все ящики пусты",
                ["EndHelipadBlocked"] = "вертолётная площадка заблокирована транспортом",
                ["EndNoHelipad"] = "нет подходящей площадки для посадки",
                ["EndCh47Failed"] = "не удалось отправить CH47",
                ["EndBoardingShort"] = "волна {0} недоукомплектована, тяжёлых учёных на борту: {1}/{2}",
                ["EndWaveTimeout"] = "CH47 с волной № {0} не прибыл в срок",
                ["MembersOnlyAttack"] = "Вступить в бой могут только участники операции в зоне нефтевышки.",
                ["HudAwaiting"] = "{0} [{1}] | Начните взлом главного ящика\nОсталось {2}",
                ["HudNextWave"] = " · Далее через {0}",
                ["HudLastWave"] = " · Последняя в пути",
                ["HudBattle"] = "{0} [{1}] | Волна {2}/{3}{4}\nВысажено: {5}/{6} · В живых: {7} · До конца боя: {8}",
                ["HudAwaitingLoot"] = "{0} [{1}] | Открытие ящика запустит отсчёт\nВрагов: {2} · Если все уйдут, отмена через {3}",
                ["HudLooting"] = "{0} [{1}] | На сбор осталось {2}\nОпустошите все ящики, чтобы закончить раньше",
                ["ClaimNone"] = "Нет карт нефтевышки к возврату.",
                ["ClaimBagFull"] = "Инвентарь полон. Освободите слот и введите /oilrig claim.",
                ["ClaimPartial"] = "Получено карт: {0}. В запасе: {1}. Освободите место и снова введите /oilrig claim.",
                ["ClaimAll"] = "Все карты нефтевышки возвращены. Получено: {0}.",
                ["BossIncoming"] = "<color=#F28C52>[Министерство мира]</color> Все волны высажены! Освободите вертолётную площадку — после отлёта CH47 появятся танк Брэдли и {0} ядерных узла радиации.",
                ["BossDeployed"] = "<color=#F28C52>[Министерство мира]</color> На площадке развёрнут Брэдли ({0} ОЗ) и {1} ядерных узла (щит {2}%)! Уничтожьте боеголовки, чтобы снять щит и радиацию.",
                ["BossDeployedNoNodes"] = "<color=#F28C52>[Министерство мира]</color> На площадке развёрнут Брэдли ({0} ОЗ)! Уничтожьте его, чтобы получить ящик с M249 и открыть все ящики вышки.",
                ["WarheadDownRemaining"] = "<color=#F28C52>[Министерство мира]</color> Боеголовка уничтожена (осталось: {0})! Щит танка снижен до {1}%.",
                ["WarheadAllDown"] = "<color=#F28C52>[Министерство мира]</color> Все боеголовки уничтожены! Радиация рассеялась, щит танка снят!",
                ["TankDefeated"] = "<color=#F28C52>[Министерство мира]</color> Брэдли уничтожен! На площадке выпало ящиков танка: {0} (гарантирован M249), все ящики вышки открыты!",
                ["HudBossDeploying"] = "{0} [{1}] | Освободите площадку! Танк через {2}\nВрагов: {3} · Время: {4}",
                ["HudBossCombat"] = "{0} [{1}] | Танк {2}/{3} ОЗ · Узлы: {4} ({5})\nВрагов: {6} · Время: {7}",
                ["HudShieldActive"] = "щит {0}%",
                ["HudShieldBroken"] = "щит снят"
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

        private string TierLabel(BasePlayer player, string tierKey) => Msg(player, "Tier." + tierKey);

        private void NoticeKey(BasePlayer player, string key, params object[] args)
        {
            if (player == null || !player.IsConnected) return;
            Notice(player, Msg(player, key, args));
        }

        private void BroadcastKey(ActiveRun run, string key, Func<BasePlayer, object[]> argsFactory = null)
        {
            foreach (ulong id in run.Members)
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (p == null || !p.IsConnected) continue;
                object[] args = argsFactory != null ? argsFactory(p) : null;
                SendReply(p, Msg(p, key, args));
            }
        }

        private bool activeHooksSubscribed = true;

        private static readonly string[] ActiveHookNames =
        {
            nameof(OnNpcTarget),
            nameof(OnNpcTargetSense),
            nameof(CanEntityTakeDamage),
            nameof(OnEntityTakeDamage),
            nameof(OnEntitySpawned),
            nameof(OnEntityDeath),
            nameof(OnCorpsePopulate),
            nameof(CanMountEntity),
            nameof(OnBradleyApcPatrol),
            nameof(OnBradleyApcHunt),
            nameof(CanBradleyApcTarget),
            nameof(OnBradleyApcThink),
            nameof(OnPlayerAttack),
            nameof(CanLootEntity),
            nameof(CanPickupEntity)
        };

        private void SetActiveHooks(bool enabled)
        {
            if (activeHooksSubscribed == enabled) return;
            activeHooksSubscribed = enabled;
            for (int i = 0; i < ActiveHookNames.Length; i++)
            {
                if (enabled) Subscribe(ActiveHookNames[i]);
                else Unsubscribe(ActiveHookNames[i]);
            }
        }

        private void SyncActiveHooks()
        {
            bool needed = runsBySite.Count > 0
                || retainedBySite.Count > 0
                || npcToRun.Count > 0
                || planeToRun.Count > 0
                || corpseToRun.Count > 0
                || burnedCorpseWindows.Count > 0
                || mainCrateToRun.Count > 0
                || extraCrateToRun.Count > 0
                || tankCrateToRun.Count > 0
                || tankToRun.Count > 0
                || warheadToRun.Count > 0
                || warheadAuxIds.Count > 0;
            SetActiveHooks(needed);
        }

        private void OnServerInitialized()
        {
            instance = this;
            SyncActiveHooks();
            LoadStore();
            DiscoverMonuments();
            ProbeWarheadPrefab();
            ReconcileNativeOilRigCrates();
            InstallPatches();

            tickTimer = timer.Every(1f, TickRuns);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
        }

        private void ProbeWarheadPrefab()
        {
            warheadPrefabReady = false;
            warheadPrefabType = "missing";
            warheadPrefabHasCollider = false;
            string prefabPath = settings?.Boss?.WarheadVisualPrefab;
            if (string.IsNullOrEmpty(prefabPath)) return;

            GameObject prefab = GameManager.server.FindPrefab(prefabPath);
            if (prefab == null) return;

            BaseEntity ent = prefab.GetComponent<BaseEntity>();
            warheadPrefabReady = ent != null;
            warheadPrefabType = ent != null ? ent.GetType().Name : "no-BaseEntity";
            Collider[] cols = prefab.GetComponentsInChildren<Collider>(true);
            if (cols != null)
            {
                for (int i = 0; i < cols.Length; i++)
                {
                    if (cols[i] != null && !cols[i].isTrigger)
                    {
                        warheadPrefabHasCollider = true;
                        break;
                    }
                }
            }
        }

        private void OnNewSave(string filename)
        {
            CancelAllRuns(false, "EndWipe");
            CleanupAllRetained();
            if (dataLoadFailed) return;
            data = CreateFreshStore();
            dirty = true;
            SaveStore(true);
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void Unload()
        {
            ready = false;
            tickTimer?.Destroy();
            tickTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                CancelAllRuns(true, "EndReload");
                CleanupAllRetained();
            }
            catch (Exception ex)
            {
                PrintError("Error cancelling runs during OilRigWaves Unload: " + ex.Message);
            }
            finally
            {
                try
                {
                    SaveStore(false);
                }
                catch (Exception ex)
                {
                    PrintError("Failed to save OilRigWaves data during Unload: " + ex.Message);
                }
                finally
                {
                    if (harmony != null)
                    {
                        harmony.UnpatchAll(PatchId);
                        harmony = null;
                    }

                    foreach (BasePlayer p in BasePlayer.activePlayerList)
                    {
                        if (p != null) CuiHelper.DestroyUi(p, HudUi);
                    }

                    EventCore?.Call("CleanupEvent", EventTag, false);

                    sites.Clear();
                    readerToSite.Clear();
                    runsBySite.Clear();
                    runsById.Clear();
                    mainCrateToRun.Clear();
                    extraCrateToRun.Clear();
                    tankCrateToRun.Clear();
                    npcToRun.Clear();
                    planeToRun.Clear();
                    corpseToRun.Clear();
                    tankToRun.Clear();
                    warheadToRun.Clear();
                    warheadVisualToNode.Clear();
                    warheadAuxIds.Clear();
                    retainedBySite.Clear();
                    burnedCorpseWindows.Clear();
                    pendingCardCrates.Clear();
                    lastHudText.Clear();
                    noticeCooldown.Clear();
                    boardingRun = null;
                    boardingDelivery = null;
                    instance = null;
                }
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc || data == null) return;
            if (data.PendingRefunds.TryGetValue(player.userID, out List<string> pending) && pending.Count > 0)
            {
                timer.Once(2f, () =>
                {
                    if (player != null && player.IsConnected)
                    {
                        TryDeliverRefunds(player, true);
                    }
                });
            }
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            lastHudText.Remove(player.userID);
            noticeCooldown.Remove(player.userID);
            CuiHelper.DestroyUi(player, HudUi);
        }

        private void LoadStore()
        {
            dataLoadFailed = false;
            string wipeId = SaveRestore.WipeId ?? string.Empty;

            if (!Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                data = CreateFreshStore();
                dirty = true;
                return;
            }

            StoreData loaded;
            try
            {
                loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
            }
            catch (Exception ex)
            {
                dataLoadFailed = true;
                PrintError("Failed reading existing OilRigWaves data; write-back locked to protect original PendingRefunds: " + ex.Message);
                data = CreateFreshStore();
                return;
            }

            if (loaded == null)
            {
                dataLoadFailed = true;
                PrintError("OilRigWaves data file exists but deserialized to null; write-back locked to protect original PendingRefunds.");
                data = CreateFreshStore();
                return;
            }

            bool sameWipe = !string.IsNullOrEmpty(wipeId)
                && loaded.WipeId == wipeId
                && loaded.Seed == World.Seed
                && loaded.WorldSize == World.Size;

            data = sameWipe ? loaded : CreateFreshStore();
            if (data.RolledCrateNetIds == null) data.RolledCrateNetIds = new HashSet<ulong>();
            if (data.PendingRefunds == null) data.PendingRefunds = new Dictionary<ulong, List<string>>();
            if (data.ActiveRunRecords == null)
            {
                data.ActiveRunRecords = new Dictionary<string, ActiveRunRecord>(StringComparer.Ordinal);
            }

            if (sameWipe && data.ActiveRunRecords.Count > 0)
            {
                int recovered = 0;
                foreach (KeyValuePair<string, ActiveRunRecord> pair in data.ActiveRunRecords)
                {
                    ActiveRunRecord rec = pair.Value;
                    if (rec == null || rec.OwnerId == 0UL || string.IsNullOrEmpty(rec.TierKey)) continue;
                    if (!data.PendingRefunds.TryGetValue(rec.OwnerId, out List<string> list))
                    {
                        list = new List<string>();
                        data.PendingRefunds[rec.OwnerId] = list;
                    }
                    list.Add(rec.TierKey);
                    recovered++;
                }
                data.ActiveRunRecords.Clear();
                dirty = true;
                if (recovered > 0)
                {
                    Puts($"Recovered {recovered} unsettled OilRigWaves card refund(s) after unexpected shutdown.");
                }
            }

            if (!sameWipe) dirty = true;
        }

        private static StoreData CreateFreshStore()
        {
            return new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size
            };
        }

        private void SaveStore(bool force)
        {
            if (dataLoadFailed || data == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save OilRigWaves data: " + ex.Message);
            }
        }

        #endregion

        #region Dynamic Monument Discovery & Native Crate Spawn Restore

        private static List<MonumentInfo> GetMonuments()
        {
            return TerrainMeta.Path != null
                ? MonumentsField?.GetValue(TerrainMeta.Path) as List<MonumentInfo>
                : null;
        }

        private void DiscoverMonuments()
        {
            sites.Clear();
            readerToSite.Clear();

            List<MonumentInfo> monuments = GetMonuments();
            if (monuments == null || settings?.Layouts == null) return;

            foreach (RigLayoutConfig layout in settings.Layouts)
            {
                if (layout == null || string.IsNullOrEmpty(layout.Id) || string.IsNullOrEmpty(layout.MonumentPrefab)) continue;

                MonumentInfo matched = null;
                foreach (MonumentInfo m in monuments)
                {
                    if (m != null && string.Equals(m.name, layout.MonumentPrefab, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = m;
                        break;
                    }
                }
                if (matched == null) continue;

                Quaternion rot = matched.transform.rotation;
                var site = new BoundSite
                {
                    Layout = layout,
                    Monument = matched,
                    Origin = matched.transform.position,
                    Rotation = rot,
                    InverseRotation = Quaternion.Inverse(rot),
                    WorldZoneCenter = matched.transform.TransformPoint(layout.ZoneCenter.ToVector3()),
                    HalfZoneSize = layout.ZoneSize.ToVector3() * 0.5f,
                    WorldReader = matched.transform.TransformPoint(layout.Reader.ToVector3()),
                    WorldMainCrate = matched.transform.TransformPoint(layout.MainCrate.ToVector3()),
                    WorldDoor = matched.transform.TransformPoint(layout.Door.ToVector3()),
                    WorldLanding = matched.transform.TransformPoint(layout.Landing.ToVector3()),
                    WorldApproach = matched.transform.TransformPoint(layout.Approach.ToVector3())
                };

                if (PuzzleReset.AllResets != null)
                {
                    foreach (PuzzleReset pr in PuzzleReset.AllResets)
                    {
                        if (pr == null) continue;
                        if (pr.transform.IsChildOf(matched.transform) || ResetUsesMonument(pr, matched))
                        {
                            site.Resets.Add(pr);
                        }
                    }
                }

                sites[layout.Id] = site;

                // Index red card reader within MatchTolerance for O(1) OnCardSwipe lookup.
                var readers = new List<CardReader>();
                Vis.Entities(site.WorldReader, Math.Max(1.5f, layout.MatchTolerance + 0.5f), readers);
                foreach (CardReader reader in readers)
                {
                    if (reader?.net != null && reader.accessLevel == 3
                        && Vector3.Distance(reader.transform.position, site.WorldReader) <= layout.MatchTolerance + 0.5f)
                    {
                        readerToSite[reader.net.ID.Value] = site;
                    }
                }
            }
        }

        private static bool ResetUsesMonument(PuzzleReset reset, MonumentInfo monument)
        {
            List<SpawnGroup> groups = reset.GetSpawnGroups();
            if (groups == null) return false;
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i] != null && groups[i].Monument == monument) return true;
            }
            return false;
        }

        private static bool IsInsideSite(BoundSite site, Vector3 worldPos)
        {
            Vector3 local = site.InverseRotation * (worldPos - site.WorldZoneCenter);
            return Mathf.Abs(local.x) <= site.HalfZoneSize.x
                && Mathf.Abs(local.y) <= site.HalfZoneSize.y
                && Mathf.Abs(local.z) <= site.HalfZoneSize.z;
        }

        // Folded from retired OilRigSpawnRestore: repairs missing SpawnPointInstance on saved native crates across restarts.
        private int ReconcileNativeOilRigCrates()
        {
            int restored = 0;
            var seen = new HashSet<SpawnGroup>();
            foreach (BoundSite site in sites.Values)
            {
                foreach (PuzzleReset pr in site.Resets)
                {
                    List<SpawnGroup> groups = pr?.GetSpawnGroups();
                    if (groups == null) continue;
                    for (int i = 0; i < groups.Count; i++)
                    {
                        SpawnGroup group = groups[i];
                        if (group != null && seen.Add(group) && IsOilRigCrateSpawnGroup(group) && EnsureNativeCrateMembership(group))
                        {
                            restored++;
                        }
                    }
                }
            }
            return restored;
        }

        private static bool IsOilRigCrateSpawnGroup(SpawnGroup group)
        {
            if (group == null || group.name != "HackedCrateSpawn" || group.Monument == null) return false;
            string name = group.Monument.name;
            return name == SmallRigPrefab || name == LargeRigPrefab;
        }

        private bool EnsureNativeCrateMembership(SpawnGroup group)
        {
            if (group == null || group.maxPopulation != 1 || group.currentPopulation > 0) return false;

            BaseSpawnPoint[] points = SpawnGroupPointsField?.GetValue(group) as BaseSpawnPoint[];
            if (points == null || points.Length != 1 || !(points[0] is GenericSpawnPoint spawnPoint)) return false;

            Vector3 ptPos = spawnPoint.transform.position;
            var crates = new List<HackableLockedCrate>();
            Vis.Entities(ptPos, 4f, crates);

            HackableLockedCrate match = null;
            int matchCount = 0;
            foreach (HackableLockedCrate crate in crates)
            {
                if (crate == null || crate.IsDestroyed || crate.PrefabName != NativeOilRigCratePrefab) continue;
                if (crate.OwnerID != 0 || !crate.enableSaving || crate.GetParentEntity() != null) continue;
                if (crate.GetComponent<SpawnPointInstance>() != null) continue;

                Vector3 delta = crate.transform.position - ptPos;
                float horiz = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);
                if (horiz <= 3f && Mathf.Abs(delta.y) <= 1.25f)
                {
                    match = crate;
                    matchCount++;
                }
            }

            if (matchCount != 1 || match == null) return false;

            SpawnPointInstance link = match.gameObject.AddComponent<SpawnPointInstance>();
            link.blockSpawnHandlerRespawns = true;
            SpawnInstanceEntityField?.SetValue(link, match);
            SpawnInstanceUserField?.SetValue(link, group);
            SpawnInstancePointField?.SetValue(link, spawnPoint);
            group.ObjectSpawned(link);
            SetSpawningActiveMethod?.Invoke(spawnPoint, new object[] { false });
            SpawnInstanceNotifiedField?.SetValue(link, true);
            return true;
        }

        #endregion

        #region Minimal Justified Harmony Patches (3 Cold-Path Prefixes)

        private void InstallPatches()
        {
            harmony = new Harmony(PatchId);
            try
            {
                // 1. Hold multi-wave CH47s in holding area until previous wave clears the helipad (O(1) exit when no planes).
                MethodInfo landThink = typeof(CH47AIBrain.LandState).GetMethod(nameof(CH47AIBrain.LandState.StateThink));
                if (landThink != null)
                {
                    harmony.Patch(landThink, prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(BeforeTransportLanding)));
                }

                // 2. Clean up retained event heavy scientists when oil rig native PuzzleReset triggers (fires ~once per 30-60m).
                MethodInfo doReset = typeof(PuzzleReset).GetMethod(nameof(PuzzleReset.DoReset));
                if (doReset != null)
                {
                    harmony.Patch(doReset, prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(BeforePuzzleReset)));
                }

                // 3. Prevent duplicate native oil-rig locked crate spawns across restarts (O(1) exit on group.name != "HackedCrateSpawn").
                MethodInfo groupSpawn = typeof(SpawnGroup).GetMethod("Spawn", AllInstance, null, new[] { typeof(int) }, null);
                if (groupSpawn != null)
                {
                    harmony.Patch(groupSpawn, prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(BeforeSpawnGroupSpawn)));
                }
            }
            catch (Exception ex)
            {
                PrintError("OilRigWaves Harmony patch failed; rolling back patches: " + ex.Message);
                try
                {
                    harmony.UnpatchAll(PatchId);
                }
                catch (Exception unpatchEx)
                {
                    PrintWarning("OilRigWaves Harmony rollback warning: " + unpatchEx.Message);
                }
                harmony = null;
                throw;
            }
        }

        private static bool BeforeTransportLanding(BaseEntity entity, ref StateStatus __result)
        {
            OilRigWaves plugin = instance;
            if (plugin == null || plugin.planeToRun.Count == 0) return true;

            CH47HelicopterAIController heli = entity as CH47HelicopterAIController;
            if (heli?.net == null || !plugin.planeToRun.TryGetValue(heli.net.ID.Value, out ActiveRun run)) return true;

            WaveDelivery delivery = null;
            for (int i = 0; i < run.Deliveries.Count; i++)
            {
                if (run.Deliveries[i].PlaneNetId == heli.net.ID.Value)
                {
                    delivery = run.Deliveries[i];
                    break;
                }
            }
            if (delivery == null) return true;

            if (plugin.CanWaveDescend(run, delivery)) return true;

            heli.SetMoveTarget(delivery.HoldPosition);
            heli.EnableFacingOverride(false);
            heli.SetAltitudeProtection(true);
            __result = StateStatus.Running;
            return false;
        }

        private static void BeforePuzzleReset(PuzzleReset __instance)
        {
            OilRigWaves plugin = instance;
            if (plugin == null || plugin.retainedBySite.Count == 0 || __instance == null) return;
            plugin.HandlePuzzleReset(__instance);
        }

        private static bool BeforeSpawnGroupSpawn(SpawnGroup __instance)
        {
            OilRigWaves plugin = instance;
            if (plugin == null || __instance == null || __instance.name != "HackedCrateSpawn") return true;
            if (!IsOilRigCrateSpawnGroup(__instance)) return true;

            if (plugin.EnsureNativeCrateMembership(__instance))
            {
                return false;
            }
            return __instance.currentPopulation < __instance.maxPopulation;
        }

        #endregion

        #region Unified Activity Card API (Replaces OilRigCards)

        [HookMethod("IsReady")]
        public bool IsReady()
        {
            return ready && settings != null && settings.Cards != null && settings.Cards.Enabled;
        }

        public Dictionary<string, ulong> GetCardSkins()
        {
            return settings?.Cards?.Skins != null
                ? new Dictionary<string, ulong>(settings.Cards.Skins, StringComparer.Ordinal)
                : DefaultCardSkins();
        }

        [HookMethod("IdentifyCard")]
        public string IdentifyCard(Item item)
        {
            if (item?.info == null || item.info.shortname != CardShortname || item.skin == 0) return null;
            return skinToTier.TryGetValue(item.skin, out string tier) ? tier : null;
        }

        [HookMethod("CreateCard")]
        public Item CreateCard(string tier)
        {
            if (!IsReady() || string.IsNullOrEmpty(tier)) return null;
            if (!settings.Cards.Skins.TryGetValue(tier, out ulong skin) || skin == 0) return null;

            Item item = ItemManager.CreateByName(CardShortname, 1, skin);
            if (item == null) return null;

            if (settings.Cards.Names.TryGetValue(tier, out string displayName) && !string.IsNullOrEmpty(displayName))
            {
                item.name = displayName;
            }
            item.MarkDirty();
            return item;
        }

        [HookMethod("CanShopBuy")]
        private bool CanShopBuy(string shortname, ulong skinId)
        {
            return false;
        }

        [HookMethod("CreateShopItem")]
        private Item CreateShopItem(string shortname, ulong skinId)
        {
            if (shortname != CardShortname || skinId == 0 || !skinToTier.TryGetValue(skinId, out string tier))
            {
                return null;
            }

            Item item = ItemManager.CreateByName(CardShortname, 1, skinId);
            if (item == null) return null;

            if (settings?.Cards?.Names != null && settings.Cards.Names.TryGetValue(tier, out string displayName) && !string.IsNullOrEmpty(displayName))
            {
                item.name = displayName;
            }
            else if (DefaultCardNames().TryGetValue(tier, out string fallbackName))
            {
                item.name = fallbackName;
            }
            item.MarkDirty();
            return item;
        }

        [HookMethod("IsShopItem")]
        private bool IsShopItem(Item item, string shortname, ulong skinId)
        {
            return item != null
                && item.IsValid()
                && shortname == CardShortname
                && item.info?.shortname == shortname
                && skinId != 0
                && item.skin == skinId
                && item.blueprintTarget == 0
                && item.instanceData == null
                && skinToTier.ContainsKey(skinId);
        }

        [HookMethod("GetShopDisplayName")]
        private string GetShopDisplayName(string shortname, ulong skinId, string userId)
        {
            if (shortname != CardShortname || skinId == 0 || !skinToTier.TryGetValue(skinId, out string tier))
            {
                return null;
            }

            string code = lang.GetLanguage(userId) ?? "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                switch (tier)
                {
                    case "easy": return "油井活动卡 · 简单";
                    case "medium": return "油井活动卡 · 中等";
                    case "hard": return "油井活动卡 · 困难";
                    case "elite": return "油井活动卡 · 精英";
                }
            }
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
            {
                switch (tier)
                {
                    case "easy": return "Карта вышки · Лёгкая";
                    case "medium": return "Карта вышки · Средняя";
                    case "hard": return "Карта вышки · Сложная";
                    case "elite": return "Карта вышки · Элитная";
                }
            }
            switch (tier)
            {
                case "easy": return "Oil Rig Card - Easy";
                case "medium": return "Oil Rig Card - Medium";
                case "hard": return "Oil Rig Card - Hard";
                case "elite": return "Oil Rig Card - Elite";
                default: return null;
            }
        }

        [HookMethod("ApplyBossCard")]
        public Dictionary<string, object> ApplyBossCard(LootContainer crate, string source)
        {
            return ApplyBossCardTier(crate, source, null);
        }

        [HookMethod("ApplyBossCardTier")]
        public Dictionary<string, object> ApplyBossCardTier(LootContainer crate, string source, string difficulty)
        {
            if (!IsReady() || !settings.Cards.EnableBossAdapter) return CardReply(true, string.Empty, "disabled");
            if (crate == null || crate.IsDestroyed || crate.net == null || crate.inventory == null)
            {
                return CardReply(false, "Invalid crate");
            }
            if (source == "boss_heli" && crate.PrefabName != HeliCratePrefab) return CardReply(false, "Prefab mismatch");
            if (source == "boss_tank" && crate.PrefabName != BradleyCratePrefab) return CardReply(false, "Prefab mismatch");
            if (source != "boss_heli" && source != "boss_tank") return CardReply(false, "Unsupported boss source");

            return RollAndInsertCardOnce(crate, source, difficulty);
        }

        [HookMethod("RegisterEventCrate")]
        public Dictionary<string, object> RegisterEventCrate(LootContainer crate, string eventId, string source, string difficulty)
        {
            if (!IsReady()) return CardReply(false, "Card system not ready");
            if (crate == null || crate.IsDestroyed || crate.net == null || string.IsNullOrEmpty(eventId))
            {
                return CardReply(false, "Invalid crate or eventId");
            }
            if (source != "oilrig" && source != "dome") return CardReply(false, "Unsupported event source");

            pendingCardCrates[crate.net.ID.Value] = new RegisteredCardCrate
            {
                NetId = crate.net.ID.Value,
                EventId = eventId,
                Source = source,
                Difficulty = difficulty
            };
            return CardReply(true, string.Empty, "registered");
        }

        [HookMethod("FinalizeEventCrate")]
        public Dictionary<string, object> FinalizeEventCrate(LootContainer crate)
        {
            if (!IsReady()) return CardReply(false, "Card system not ready");
            if (crate == null || crate.IsDestroyed || crate.net == null) return CardReply(false, "Invalid crate");

            if (!pendingCardCrates.TryGetValue(crate.net.ID.Value, out RegisteredCardCrate reg))
            {
                return CardReply(true, string.Empty, "miss");
            }
            pendingCardCrates.Remove(crate.net.ID.Value);
            return RollAndInsertCardOnce(crate, reg.Source, reg.Difficulty);
        }

        [HookMethod("CancelEventCrate")]
        public Dictionary<string, object> CancelEventCrate(LootContainer crate, string eventId)
        {
            if (crate?.net != null && pendingCardCrates.TryGetValue(crate.net.ID.Value, out RegisteredCardCrate reg)
                && reg.EventId == eventId)
            {
                pendingCardCrates.Remove(crate.net.ID.Value);
            }
            return CardReply(true, string.Empty, "cancelled");
        }

        [HookMethod("ReleaseEventCrate")]
        public Dictionary<string, object> ReleaseEventCrate(LootContainer crate, string eventId)
        {
            return CancelEventCrate(crate, eventId);
        }

        private Dictionary<string, object> RollAndInsertCardOnce(LootContainer crate, string source, string difficulty)
        {
            ulong netId = crate.net.ID.Value;
            if (!data.RolledCrateNetIds.Add(netId))
            {
                return CardReply(true, string.Empty, "already_rolled");
            }
            dirty = true;

            double chance = settings.Cards.DropChances.TryGetValue(source, out double c) ? c : 0d;
            if (chance <= 0d || UnityEngine.Random.value >= chance)
            {
                return CardReply(true, string.Empty, "miss");
            }

            string outputTier = ResolveCardOutputTier(source, difficulty);
            if (string.IsNullOrEmpty(outputTier))
            {
                return CardReply(true, string.Empty, "terminal_no_card");
            }

            Item card = CreateCard(outputTier);
            if (card == null)
            {
                return CardReply(false, "Failed to create card item");
            }

            ItemContainer inv = crate.inventory;
            if (inv.itemList.Count >= inv.capacity && inv.capacity < 48)
            {
                inv.capacity++;
            }

            if (!card.MoveToContainer(inv, -1, false))
            {
                card.Remove();
                return CardReply(true, string.Empty, "full");
            }

            inv.MarkDirty();
            return CardReply(true, string.Empty, "delivered");
        }

        private static string ResolveCardOutputTier(string source, string difficulty)
        {
            if (source == "oilrig")
            {
                switch (difficulty)
                {
                    case "easy": return "medium";
                    case "medium": return "hard";
                    case "hard": return "elite";
                    case "elite": return "elite";
                    default: return "medium";
                }
            }
            if (source == "wild_military" || source == "dome") return "easy";
            if (source == "boss_heli" || source == "boss_tank")
            {
                if (string.Equals(difficulty, "easy", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(difficulty, "medium", StringComparison.OrdinalIgnoreCase))
                {
                    return "easy";
                }
                return "medium";
            }
            return "medium"; // wild_elite, wild_locked
        }

        private static string ResolveNativeCrateSource(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName)) return null;
            if (WildMilitaryPrefabs.Contains(prefabName)) return "wild_military";
            if (WildElitePrefabs.Contains(prefabName)) return "wild_elite";
            return null;
        }

        private void TryRollNativeCrate(LootContainer crate)
        {
            if (!ready || !settings.Cards.Enabled || !settings.Cards.EnableNativeAdapter) return;
            if (crate == null || crate.IsDestroyed || crate.net == null || crate.inventory == null || crate.OwnerID != 0) return;

            string source = ResolveNativeCrateSource(crate.PrefabName);
            if (source == null) return;
            if (!settings.Cards.DropChances.TryGetValue(source, out double chance) || chance <= 0d) return;
            if (data.RolledCrateNetIds.Contains(crate.net.ID.Value)) return;

            if (EventCore != null && EventCore.IsLoaded)
            {
                if (EventCore.Call("IsEventEntity", crate) is bool isEv && isEv) return;
                if (EventCore.Call("IsLootProtected", crate) is bool isProt && isProt) return;
            }
            if (RaidableBases != null && RaidableBases.IsLoaded
                && RaidableBases.Call("EventTerritory", crate.transform.position, 0f) is bool inRaid && inRaid)
            {
                return;
            }

            RollAndInsertCardOnce(crate, source, null);
        }

        private static Dictionary<string, object> CardReply(bool ok, string error, string outcome = "")
        {
            return new Dictionary<string, object>
            {
                ["ok"] = ok,
                ["error"] = error ?? string.Empty,
                ["committed"] = ok,
                ["outcome"] = outcome
            };
        }

        // Native boss drops (vanilla wild PatrolHelicopter / BradleyAPC) — zero StackTrace!
        private void OnCrateSpawned(PatrolHelicopter heli, LootContainer crate)
        {
            if (!IsReady() || !settings.Cards.EnableBossAdapter || crate == null) return;
            if (EventCore != null && EventCore.IsLoaded)
            {
                if (EventCore.Call("IsEventEntity", heli) is bool owned && owned) return;
                if (EventCore.Call("IsOtherEventSpawningRewards", EventTag) is bool sp && sp) return;
            }
            timer.Once(0.25f, () =>
            {
                if (crate != null && !crate.IsDestroyed) ApplyBossCard(crate, "boss_heli");
            });
        }

        private void OnCrateSpawned(BradleyAPC bradley, LootContainer crate)
        {
            if (!IsReady() || !settings.Cards.EnableBossAdapter || crate == null) return;
            if (EventCore != null && EventCore.IsLoaded)
            {
                if (EventCore.Call("IsEventEntity", bradley) is bool owned && owned) return;
                if (EventCore.Call("IsOtherEventSpawningRewards", EventTag) is bool sp && sp) return;
            }
            timer.Once(0.25f, () =>
            {
                if (crate != null && !crate.IsDestroyed) ApplyBossCard(crate, "boss_tank");
            });
        }

        #endregion

        #region Commands

        [ChatCommand("oilrig")]
        private void CmdOilRig(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            string sub = args != null && args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;

            if (sub == "claim")
            {
                TryDeliverRefunds(player, false);
                return;
            }

            ActiveRun myRun = FindPlayerRun(player.userID);
            if (myRun != null)
            {
                SendReply(player, BuildHudText(myRun, player).Replace("\n", " | "));
                return;
            }

            int pending = data.PendingRefunds.TryGetValue(player.userID, out List<string> list) ? list.Count : 0;
            string refundHint = pending > 0 ? Msg(player, "StatusRefundHint", pending) : string.Empty;
            SendReply(player, Msg(player, "StatusLine", runsBySite.Count, settings.MaxConcurrent, refundHint));
        }

        [ChatCommand("oilrigcard.test")]
        private void CmdCardTest(BasePlayer player, string command, string[] args)
        {
            if (player == null || !settings.Cards.EnableTestCommand) return;
            if (!player.IsAdmin && !permission.UserHasPermission(player.UserIDString, PermissionCardTest)) return;

            string tier = args != null && args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
            Item card = CreateCard(tier);
            if (card == null)
            {
                SendReply(player, Msg(player, "TestCardUsage"));
                return;
            }
            if (!TryGiveCardToPlayer(player, card))
            {
                card.Drop(player.transform.position + Vector3.up * 0.25f, Vector3.up * 0.5f);
            }
            SendReply(player, Msg(player, "TestCardGiven", TierLabel(player, tier)));
        }

        [ConsoleCommand("oilrig.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            int pendingTotal = 0;
            foreach (List<string> list in data.PendingRefunds.Values) pendingTotal += list.Count;

            var summary = new
            {
                ready,
                enabled = settings?.Enabled ?? false,
                cardsEnabled = settings?.Cards?.Enabled ?? false,
                eventCore = EventCore != null && EventCore.IsLoaded,
                boundSites = new List<string>(sites.Keys),
                activeRuns = runsBySite.Count,
                retainedSites = retainedBySite.Count,
                livingNpcs = CountLivingEventNpcs(),
                activeTanks = tankToRun.Count,
                activeWarheads = warheadToRun.Count,
                warheadPrefabReady,
                warheadPrefabType,
                warheadPrefabHasCollider,
                oilRigRunCardChances = settings?.Cards?.OilRigRunCardChances,
                largeRigCardChanceBonus = settings?.Cards?.LargeRigCardChanceBonus ?? 0d,
                rolledCrates = data?.RolledCrateNetIds?.Count ?? 0,
                pendingRefunds = pendingTotal
            };
            arg.ReplyWith(JsonConvert.SerializeObject(summary));
        }

        [ConsoleCommand("oilrig.reconcile")]
        private void CmdReconcile(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            int count = ReconcileNativeOilRigCrates();
            arg.ReplyWith($"Reconciled native oil-rig crate memberships: restored={count}.");
        }

        [ConsoleCommand("oilrig.layout.inspect")]
        private void CmdLayoutInspect(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsAdmin) return;

            foreach (BoundSite site in sites.Values)
            {
                if (IsInsideSite(site, player.transform.position))
                {
                    Vector3 local = site.Monument.transform.InverseTransformPoint(player.transform.position);
                    arg.ReplyWith($"Site={site.Layout.Id} Monument={site.Monument.name} Origin={site.Origin} Yaw={site.Rotation.eulerAngles.y:F2} Local=({local.x:F4}, {local.y:F4}, {local.z:F4})");
                    return;
                }
            }
            arg.ReplyWith("You are not inside any bound oil rig site.");
        }

        #endregion

        #region Entry (OnCardSwipe) & Activation (CanHackCrate)

        private object OnCardSwipe(CardReader reader, Keycard keycard, BasePlayer player)
        {
            if (reader == null || keycard == null) return null;
            Item item = keycard.GetItem();
            string tierKey = IdentifyCard(item);
            if (tierKey == null) return null; // Not an oil-rig event card: pass through untouched!

            // Always block vanilla swipe for event cards so an invalid swipe never consumes durability/card.
            if (!ready || !settings.Enabled || EventCore == null || !EventCore.IsLoaded)
            {
                NoticeKey(player, "ErrClosed");
                return false;
            }

            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()
                || item.amount < 1 || item.parent?.playerOwner != player || item.conditionNormalized <= 0f
                || keycard.accessLevel != 3 || reader.accessLevel != 3 || !reader.IsPowered() || reader.IsOn()
                || reader.IsInvoking(reader.GrantCard) || reader.IsInvoking(reader.FailCard)
                || Vector3.Distance(player.transform.position, reader.transform.position) > 3f)
            {
                NoticeKey(player, "ErrPlayerState");
                return false;
            }

            if (reader.net == null || !readerToSite.TryGetValue(reader.net.ID.Value, out BoundSite site))
            {
                NoticeKey(player, "ErrWrongReader");
                return false;
            }

            if (runsBySite.ContainsKey(site.Layout.Id))
            {
                NoticeKey(player, "ErrSiteBusy");
                return false;
            }

            if (runsBySite.Count >= settings.MaxConcurrent)
            {
                NoticeKey(player, "ErrServerCap", settings.MaxConcurrent);
                return false;
            }

            Dictionary<string, TierWaveConfig> tierTable = site.Layout.Large ? settings.LargeRigTiers : settings.SmallRigTiers;
            if (!tierTable.TryGetValue(tierKey, out TierWaveConfig tier))
            {
                NoticeKey(player, "ErrBadTier");
                return false;
            }

            int expectedNpcs = tier.Waves * tier.HeavyPerWave;
            if (CountReservedNpcs() + expectedNpcs > settings.MaxLivingNpcs)
            {
                NoticeKey(player, "ErrNpcCap");
                return false;
            }

            // Snapshot fixed team roster NOW.
            HashSet<ulong> members = GetCurrentTeam(player.userID);

            // Reject if any non-member online player is inside the oil rig zone.
            foreach (BasePlayer other in BasePlayer.activePlayerList)
            {
                if (other == null || other.IsNpc || !other.IsConnected || members.Contains(other.userID)) continue;
                if (IsInsideSite(site, other.transform.position))
                {
                    NoticeKey(player, "ErrOutsiders");
                    return false;
                }
            }

            // Verify closed red-card door & unique untouched native main crate.
            Door door = FindSiteDoor(site);
            if (door == null || door.IsOpen())
            {
                NoticeKey(player, "ErrDoorState");
                return false;
            }

            HackableLockedCrate mainCrate = FindUniqueUntouchedMainCrate(site, out string crateError);
            if (mainCrate == null)
            {
                NoticeKey(player, "ErrCrateSuffix", Msg(player, crateError));
                return false;
            }

            // Check no living heavy scientists or active CH47 conflicting on this rig.
            if (HasRigEnemyConflict(site))
            {
                NoticeKey(player, "ErrLeftovers");
                return false;
            }

            // Reject BEFORE consuming the card if any player vehicle is blocking the helipad.
            if (!IsHelipadClearForLanding(site))
            {
                NoticeKey(player, "ErrHelipadBlocked");
                return false;
            }

            // Clean up any retained enemies from a prior finished run on this site before starting a fresh one.
            CleanupRetainedSite(site.Layout.Id);

            // Consume exactly 1 event card and reserve the native main crate.
            item.UseItem(1);
            NativeCrateBackup backup = ReserveMainCrate(mainCrate);
            reader.GrantCard();

            float now = Time.realtimeSinceStartup;
            var run = new ActiveRun
            {
                Id = Guid.NewGuid().ToString("N"),
                Site = site,
                TierKey = tierKey,
                Tier = tier,
                Owner = player.userID,
                Members = members,
                Phase = "AwaitingActivation",
                MainCrate = mainCrate,
                MainBackup = backup,
                TotalExpectedNpcs = expectedNpcs,
                ActivationDeadline = now + settings.Timers.ActivationTimeoutSeconds,
                AbsenceDeadline = now + settings.Timers.AbsenceTimeoutSeconds
            };

            runsBySite[site.Layout.Id] = run;
            runsById[run.Id] = run;
            mainCrateToRun[mainCrate.net.ID.Value] = run;
            if (data != null)
            {
                data.ActiveRunRecords[site.Layout.Id] = new ActiveRunRecord
                {
                    OwnerId = player.userID,
                    TierKey = tierKey
                };
                dirty = true;
                SaveStore(false);
            }
            SyncActiveHooks();
            EventCore.Call("ProtectLoot", mainCrate, run.Members, settings.Timers.CombatTimeoutSeconds + tier.LootSeconds,
                EventTag, run.Id, 0UL, true);
            RegisterEventCrate(mainCrate, run.Id, "oilrig", tierKey);

            BroadcastKey(run, "CardSwiped", p => new object[] { TierLabel(p, tierKey), settings.Timers.ActivationTimeoutSeconds / 60 });
            UpdateHudForRun(run, true);
            return false;
        }

        private object CanHackCrate(BasePlayer player, HackableLockedCrate crate)
        {
            if (crate?.net == null) return null;

            // Extra crates cannot be hacked directly (they unlock automatically on wave completion).
            if (extraCrateToRun.ContainsKey(crate.net.ID.Value))
            {
                NoticeKey(player, "CrateLockedWait");
                return false;
            }

            if (!mainCrateToRun.TryGetValue(crate.net.ID.Value, out ActiveRun run)) return null;

            // Always return false to prevent vanilla StartHacking() and vanilla CH47 spawn!
            if (run.Phase != "AwaitingActivation")
            {
                NoticeKey(player, run.Phase == "Battle" ? "MainCrateBattle" : "MainCrateOpen");
                return false;
            }

            if (player == null || !run.Members.Contains(player.userID) || !IsInsideSite(run.Site, player.transform.position))
            {
                NoticeKey(player, "MembersOnlyTrigger");
                return false;
            }

            if (Time.realtimeSinceStartup >= run.ActivationDeadline)
            {
                CancelRun(run, false, "EndNotActivated");
                return false;
            }

            if (HasRigEnemyConflict(run.Site))
            {
                NoticeKey(player, "ErrNativeConflict");
                return false;
            }

            ActivateBattle(run);
            return false;
        }

        private void ActivateBattle(ActiveRun run)
        {
            float now = Time.realtimeSinceStartup;
            run.Phase = "Battle";
            run.CombatDeadline = now + settings.Timers.CombatTimeoutSeconds;
            run.AbsenceDeadline = now + settings.Timers.AbsenceTimeoutSeconds;
            run.NextWaveAt = now + settings.Timers.FirstWaveDelaySeconds;

            // Spawn extra locked crates at configured local offsets (OwnerID = 0 -> EventCore protects cleanly!).
            int extraCount = Math.Min(run.Tier.ExtraCrates, run.Site.Layout.Crates.Count);
            for (int i = 0; i < extraCount; i++)
            {
                Vector3 worldPos = run.Site.Monument.transform.TransformPoint(run.Site.Layout.Crates[i].ToVector3());
                HackableLockedCrate extra = GameManager.server.CreateEntity(run.Site.Layout.CratePrefab, worldPos, run.Site.Rotation) as HackableLockedCrate;
                if (extra == null) continue;

                extra.OwnerID = 0;
                extra.enableSaving = false;
                extra.shouldDecay = false;
                extra.minSecondsBetweenRefresh = 0f;
                extra.maxSecondsBetweenRefresh = 0f;
                extra.Spawn();
                LockCrateEntity(extra);

                run.ExtraCrates.Add(extra);
                extraCrateToRun[extra.net.ID.Value] = run;
                EventCore.Call("ProtectLoot", extra, run.Members, settings.Timers.CombatTimeoutSeconds + run.Tier.LootSeconds,
                    EventTag, run.Id, 0UL, true);
                RegisterEventCrate(extra, run.Id, "oilrig", run.TierKey);
            }

            string tierRu = lang.GetMessageByLanguage("Tier." + run.TierKey, this, "ru");
            run.MarkerId = EventCore.Call("CreateMarker", EventTag, run.Site.WorldZoneCenter,
                $"油井 · {TierChineseName(run.TierKey)} / Oil Rig · {TierEnglishName(run.TierKey)} / Нефтевышка [{tierRu}]", 0f, "#FF5533", 0.35f) as string;

            BroadcastKey(run, "WavesStarted", p => new object[] { TierLabel(p, run.TierKey), run.Tier.Waves, run.Tier.HeavyPerWave, settings.Timers.FirstWaveDelaySeconds });
            UpdateHudForRun(run, true);
        }

        #endregion

        #region Timed CH47 Wave Dispatch & Settlement

        private void TickRuns()
        {
            float now = Time.realtimeSinceStartup;

            // Prune expired burned-corpse windows.
            for (int i = burnedCorpseWindows.Count - 1; i >= 0; i--)
            {
                if (burnedCorpseWindows[i].ExpiresAt <= now) burnedCorpseWindows.RemoveAt(i);
            }

            // Poll native radiation on retained sites (fallback alongside PuzzleReset.DoReset prefix).
            if (retainedBySite.Count > 0)
            {
                foreach (RetainedRun ret in new List<RetainedRun>(retainedBySite.Values))
                {
                    foreach (PuzzleReset pr in ret.Site.Resets)
                    {
                        if (pr != null && pr.lastNormalizedRadiation > 0f)
                        {
                            CleanupRetainedSite(ret.Site.Layout.Id);
                            break;
                        }
                    }
                }
            }

            if (runsBySite.Count == 0)
            {
                SyncActiveHooks();
                return;
            }

            foreach (ActiveRun run in new List<ActiveRun>(runsBySite.Values))
            {
                if (run.Ended) continue;

                // 1. AwaitingActivation (20m absolute deadline).
                if (run.Phase == "AwaitingActivation")
                {
                    if (run.MainCrate == null || run.MainCrate.IsDestroyed)
                    {
                        CancelRun(run, true, "EndCrateLost");
                        continue;
                    }
                    if (now >= run.ActivationDeadline)
                    {
                        CancelRun(run, false, "EndNotActivated");
                        continue;
                    }
                    UpdateHudForRun(run, false);
                    continue;
                }

                // 2. Absence grace check (pauses & resets whenever >= 1 alive fixed member is inside rig zone).
                if (run.Phase == "Battle" || run.Phase == "AwaitingLoot")
                {
                    if (AnyFixedMemberInZone(run))
                    {
                        run.AbsenceDeadline = now + settings.Timers.AbsenceTimeoutSeconds;
                    }
                    else if (now >= run.AbsenceDeadline)
                    {
                        CancelRun(run, false, "EndAbandoned");
                        continue;
                    }
                }

                // 3. Battle phase: wave timer, landing checks, NPC leashing, settlement trigger.
                if (run.Phase == "Battle")
                {
                    if (now >= run.CombatDeadline)
                    {
                        CancelRun(run, false, "EndTimeout");
                        continue;
                    }

                    if (run.WavesDispatched < run.Tier.Waves && now >= run.NextWaveAt)
                    {
                        if (DispatchNextWave(run, now))
                        {
                            run.NextWaveAt = now + settings.Timers.WaveIntervalSeconds;
                        }
                        else if (!run.Ended)
                        {
                            run.NextWaveAt = now + 5f;
                        }
                    }

                    ObserveDeliveriesAndNpcs(run, now);
                    if (run.Ended) continue;

                    if (run.WavesDispatched >= run.Tier.Waves && AllDeliveriesLanded(run))
                    {
                        if (!run.Tier.EnableTankBoss)
                        {
                            SettleRunVictory(run, false);
                            continue;
                        }

                        if (!run.BossScheduled)
                        {
                            ScheduleBossDeployment(run, now);
                        }
                        else if (!run.BossDeployed)
                        {
                            TryDeployBossPhase(run, now);
                        }
                        else
                        {
                            TickRunTankTargeting(run);
                            if (run.TankDefeated || run.Tank == null || run.Tank.IsDestroyed)
                            {
                                HandleTankDefeated(run);
                                continue;
                            }
                        }
                    }

                    UpdateHudForRun(run, false);
                    continue;
                }

                // 4. AwaitingLoot / Looting phase.
                if (run.Phase == "Looting")
                {
                    float remaining = run.LootDeadline - now;
                    if (!run.LootWarningSent && remaining <= settings.LootWarningSeconds && remaining > 0f)
                    {
                        run.LootWarningSent = true;
                        BroadcastKey(run, "LootWarning", _ => new object[] { settings.LootWarningSeconds });
                    }

                    if (remaining <= 0f || AllRewardCratesEmptied(run))
                    {
                        FinishRunNormally(run, remaining <= 0f ? "EndLootExpired" : "EndLootCleared");
                        continue;
                    }
                }

                // Keep living NPCs leashed inside rig zone during loot phase too.
                LeashLivingNpcs(run);
                UpdateHudForRun(run, false);
            }
        }

        private bool IsHelipadClearForLanding(BoundSite site)
        {
            var vehicles = new List<BaseVehicle>();
            Vis.Entities(site.WorldLanding, site.Layout.LandingClearance, vehicles);
            foreach (BaseVehicle veh in vehicles)
            {
                if (veh != null && !veh.IsDestroyed && !(veh is CH47HelicopterAIController))
                {
                    return false;
                }
            }
            return true;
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

        private bool DispatchNextWave(ActiveRun run, float now)
        {
            // Clear unoccupied vehicles parked on the helipad; hold wave briefly if an occupied vehicle is passing over.
            var vehicles = new List<BaseVehicle>();
            Vis.Entities(run.Site.WorldLanding, run.Site.Layout.LandingClearance, vehicles);
            bool occupiedVehicleBlocking = false;
            foreach (BaseVehicle veh in vehicles)
            {
                if (veh == null || veh.IsDestroyed || veh is CH47HelicopterAIController) continue;
                if (!veh.AnyMounted())
                {
                    veh.Kill();
                }
                else
                {
                    occupiedVehicleBlocking = true;
                }
            }
            if (occupiedVehicleBlocking)
            {
                return false;
            }

            CH47LandingZone pad = CH47LandingZone.GetClosest(run.Site.WorldLanding);
            if (pad == null || Vector3.Distance(pad.transform.position, run.Site.WorldLanding) > 12f)
            {
                CancelRun(run, true, "EndNoHelipad");
                return false;
            }

            int waveNum = run.WavesDispatched + 1;
            Vector3 approachVec = run.Site.WorldApproach - run.Site.WorldLanding;
            Vector3 flat = new Vector3(approachVec.x, 0f, approachVec.z);
            if (flat.magnitude < 180f) flat = (flat.sqrMagnitude > 1f ? flat.normalized : Vector3.forward) * 180f;

            float yawStep = 360f * (waveNum - 1) / Math.Max(1, run.Tier.Waves);
            Vector3 rotated = Quaternion.Euler(0f, yawStep, 0f) * flat;
            float holdY = Math.Max(run.Site.WorldLanding.y + 70f, run.Site.WorldApproach.y);
            Vector3 holdPos = new Vector3(run.Site.WorldLanding.x + rotated.x, holdY, run.Site.WorldLanding.z + rotated.z);

            CH47HelicopterAIController heli = GameManager.server.CreateEntity(run.Site.Layout.Ch47Prefab, holdPos,
                Quaternion.LookRotation(run.Site.WorldLanding - holdPos)) as CH47HelicopterAIController;
            if (heli == null)
            {
                CancelRun(run, true, "EndCh47Failed");
                return false;
            }

            heli.enableSaving = false;
            heli.Spawn();

            // Disable vanilla automatic passenger spawning before manual boarding.
            heli.CancelInvoke(heli.SpawnScientists);
            heli.CancelInvoke("CheckSpawnScientists");
            NextTick(() =>
            {
                if (heli != null && !heli.IsDestroyed)
                {
                    heli.CancelInvoke(heli.SpawnScientists);
                    CancelFacepunchInvokeByName(heli, "CheckSpawnScientists");
                }
            });

            var delivery = new WaveDelivery
            {
                WaveNumber = waveNum,
                PlaneNetId = heli.net.ID.Value,
                Plane = heli,
                HoldPosition = holdPos,
                DispatchedAt = now,
                DeadlineAt = now + settings.DeliveryTimeoutSeconds,
                ExpectedPassengers = run.Tier.HeavyPerWave
            };

            run.Deliveries.Add(delivery);
            run.WavesDispatched = waveNum;
            planeToRun[heli.net.ID.Value] = run;
            EventCore.Call("RegisterEntity", heli, EventTag, run.Owner, run.Members, run.Id);

            // Board exact PerWave heavy scientists inside synchronous capture scope (zero GameManager.CreateEntity patch!).
            boardingRun = run;
            boardingDelivery = delivery;
            try
            {
                for (int i = 0; i < delivery.ExpectedPassengers; i++)
                {
                    float entryOffset = i == delivery.ExpectedPassengers - 1 ? -15f : 10f;
                    heli.SpawnPassenger(heli.transform.position + heli.transform.forward * entryOffset);
                }
            }
            finally
            {
                boardingRun = null;
                boardingDelivery = null;
            }

            int mountedPassengers = 0;
            for (int i = 0; i < delivery.Passengers.Count; i++)
            {
                HumanNPC passenger = delivery.Passengers[i];
                if (passenger != null && !passenger.IsDestroyed && (passenger.GetMounted() != null || passenger.GetParentEntity() == heli))
                {
                    mountedPassengers++;
                }
            }

            if (mountedPassengers < delivery.ExpectedPassengers)
            {
                CancelRun(run, true, "EndBoardingShort", waveNum, mountedPassengers, delivery.ExpectedPassengers);
                return false;
            }

            heli.SetLandingTarget(pad.transform.position);
            return true;
        }

        private bool CanWaveDescend(ActiveRun run, WaveDelivery delivery)
        {
            if (boardingDelivery == delivery) return false;
            float clearDist = settings.Timers.HelipadClearDistance;

            for (int i = 0; i < run.Deliveries.Count; i++)
            {
                WaveDelivery earlier = run.Deliveries[i];
                if (earlier.WaveNumber >= delivery.WaveNumber) continue;
                if (!earlier.Completed) return false;
                if (earlier.Plane != null && !earlier.Plane.IsDestroyed
                    && Vector3.Distance(earlier.Plane.transform.position, run.Site.WorldLanding) < clearDist)
                {
                    return false;
                }
            }
            return true;
        }

        private void ObserveDeliveriesAndNpcs(ActiveRun run, float now)
        {
            for (int i = 0; i < run.Deliveries.Count; i++)
            {
                WaveDelivery d = run.Deliveries[i];
                if (d.Completed) continue;

                int landed = 0;
                for (int p = 0; p < d.Passengers.Count; p++)
                {
                    HumanNPC npc = d.Passengers[p];
                    if (npc == null || npc.IsDestroyed || npc.IsDead())
                    {
                        landed++;
                        continue;
                    }

                    if (npc.GetMounted() == null && npc.GetParentEntity() == null && IsInsideSite(run.Site, npc.transform.position))
                    {
                        if (!run.NpcHomes.ContainsKey(npc.net.ID.Value))
                        {
                            run.NpcHomes[npc.net.ID.Value] = npc.transform.position;
                            run.TotalLandedNpcs++;
                        }
                        landed++;
                    }
                }

                d.LandedPassengers = landed;
                if (landed >= d.ExpectedPassengers)
                {
                    d.Completed = true;
                }
                else if (now >= d.DeadlineAt)
                {
                    CancelRun(run, true, "EndWaveTimeout", d.WaveNumber);
                    return;
                }
            }

            LeashLivingNpcs(run);
        }

        private void LeashLivingNpcs(ActiveRun run)
        {
            foreach (HumanNPC npc in new List<HumanNPC>(run.LivingNpcs))
            {
                if (npc == null || npc.IsDestroyed || npc.IsDead())
                {
                    run.LivingNpcs.Remove(npc);
                    continue;
                }
                if (npc.net == null || !run.NpcHomes.TryGetValue(npc.net.ID.Value, out Vector3 home)) continue;
                if (!IsInsideSite(run.Site, npc.transform.position))
                {
                    npc.Brain?.Navigator?.SetDestination(home, BaseNavigator.NavigationSpeed.Fast);
                }
            }
        }

        private static bool AllDeliveriesLanded(ActiveRun run)
        {
            if (run.Deliveries.Count < run.Tier.Waves) return false;
            for (int i = 0; i < run.Deliveries.Count; i++)
            {
                if (!run.Deliveries[i].Completed) return false;
            }
            return true;
        }

        private void SettleRunVictory(ActiveRun run, bool suppressWavesBroadcast)
        {
            run.Phase = "AwaitingLoot";
            if (data != null && run.Site?.Layout?.Id != null && data.ActiveRunRecords.Remove(run.Site.Layout.Id))
            {
                dirty = true;
            }

            // Collect main crate + all extra crates, roll at most ONE activity card per run, then unlock all crates.
            var allCrates = new List<HackableLockedCrate>(1 + run.ExtraCrates.Count);
            if (run.MainCrate != null && !run.MainCrate.IsDestroyed) allCrates.Add(run.MainCrate);
            foreach (HackableLockedCrate extra in run.ExtraCrates)
            {
                if (extra != null && !extra.IsDestroyed) allCrates.Add(extra);
            }

            RollOilRigRunCardOnce(run, allCrates);

            if (CatRaidMe != null && CatRaidMe.IsLoaded && allCrates.Count > 0)
            {
                HackableLockedCrate pick = allCrates[UnityEngine.Random.Range(0, allCrates.Count)];
                if (pick != null && !pick.IsDestroyed && pick.inventory != null)
                {
                    CatRaidMe.Call("TryInjectEventDrop", pick.inventory, "oilrig." + run.TierKey);
                }
            }

            foreach (HackableLockedCrate crate in allCrates)
            {
                UnlockCrateEntity(crate);
                EventCore.Call("SetLootReady", crate);
            }

            if (!suppressWavesBroadcast)
            {
                BroadcastKey(run, "AllWavesLanded", _ => new object[] { run.Tier.Waves, run.Tier.LootSeconds / 60 });
            }
            UpdateHudForRun(run, true);
        }

        private void RollOilRigRunCardOnce(ActiveRun run, List<HackableLockedCrate> crates)
        {
            if (run == null || crates == null || crates.Count == 0) return;

            // Mark all run crates as finalized/rolled so no single-crate fallback can ever double-roll.
            bool anyNewCrate = false;
            for (int i = 0; i < crates.Count; i++)
            {
                HackableLockedCrate crate = crates[i];
                if (crate == null || crate.IsDestroyed || crate.net == null) continue;
                ulong netId = crate.net.ID.Value;
                pendingCardCrates.Remove(netId);
                if (data.RolledCrateNetIds.Add(netId))
                {
                    anyNewCrate = true;
                }
            }
            if (anyNewCrate) dirty = true;

            if (run.RunCardRolled) return;
            run.RunCardRolled = true;

            if (!IsReady() || !anyNewCrate) return;

            double chance = 0d;
            if (settings.Cards.OilRigRunCardChances != null
                && settings.Cards.OilRigRunCardChances.TryGetValue(run.TierKey, out double configuredChance))
            {
                chance = configuredChance;
            }
            if (run.Site?.Layout?.Large == true)
            {
                chance += settings.Cards.LargeRigCardChanceBonus;
            }
            chance = Math.Max(0d, Math.Min(1d, chance));
            if (chance <= 0d || UnityEngine.Random.value >= chance) return;

            string outputTier = ResolveCardOutputTier("oilrig", run.TierKey);
            if (string.IsNullOrEmpty(outputTier)) return;

            Item card = CreateCard(outputTier);
            if (card == null) return;

            // Pick a random crate from this run so loot discovery stays fun while strictly capping output at 1 card/run.
            int start = UnityEngine.Random.Range(0, crates.Count);
            for (int offset = 0; offset < crates.Count; offset++)
            {
                HackableLockedCrate target = crates[(start + offset) % crates.Count];
                if (target == null || target.IsDestroyed || target.inventory == null) continue;

                ItemContainer inv = target.inventory;
                if (inv.itemList.Count >= inv.capacity && inv.capacity < 48)
                {
                    inv.capacity++;
                }
                if (card.MoveToContainer(inv, -1, false))
                {
                    inv.MarkDirty();
                    return;
                }
            }

            card.Remove();
        }

        #region Helipad Tank & Nuclear Warhead Boss Phase

        private void ScheduleBossDeployment(ActiveRun run, float now)
        {
            run.BossScheduled = true;
            run.BossDeployEarliestAt = now + settings.Boss.TankDeployMinDelaySeconds;
            run.BossDeployDeadlineAt = now + settings.Boss.TankDeployMaxWaitSeconds;

            int nodeCount = Math.Min(run.Tier.WarheadNodeCount, run.Site.Layout.WarheadNodes.Count);
            BroadcastKey(run, "BossIncoming", _ => new object[] { nodeCount });
            UpdateHudForRun(run, true);
        }

        private void TryDeployBossPhase(ActiveRun run, float now)
        {
            if (now < run.BossDeployEarliestAt) return;

            bool deadlineReached = now >= run.BossDeployDeadlineAt;
            float clearDist = deadlineReached ? Math.Min(18f, settings.Timers.HelipadClearDistance) : settings.Timers.HelipadClearDistance;

            // Never drop the tank while any CH47 is still over or departing near the helipad.
            for (int i = 0; i < run.Deliveries.Count; i++)
            {
                CH47HelicopterAIController plane = run.Deliveries[i].Plane;
                if (plane != null && !plane.IsDestroyed
                    && Vector3.Distance(plane.transform.position, run.Site.WorldLanding) < clearDist)
                {
                    if (now < run.BossDeployDeadlineAt + 12f) return;
                }
            }

            // Wait for disembarked heavy scientists to step off the helipad before deploying the tank.
            if (!deadlineReached && HasLivingHeavyNearHelipad(run, settings.Boss.TankPadSafeRadius))
            {
                return;
            }

            DeployBossPhase(run);
        }

        private bool HasLivingHeavyNearHelipad(ActiveRun run, float radius)
        {
            Vector3 pad = run.Site.WorldLanding;
            float rSq = radius * radius;
            foreach (HumanNPC npc in run.LivingNpcs)
            {
                if (npc == null || npc.IsDestroyed || npc.IsDead()) continue;
                Vector3 delta = npc.transform.position - pad;
                if (Mathf.Abs(delta.y) <= 4.5f && (delta.x * delta.x + delta.z * delta.z) <= rSq)
                {
                    return true;
                }
            }
            return false;
        }

        private void ClearHelipadCenterSafely(ActiveRun run)
        {
            Vector3 pad = run.Site.WorldLanding;
            Vector3 inward = run.Site.WorldMainCrate - pad;
            inward.y = 0f;
            inward = inward.sqrMagnitude > 0.01f ? inward.normalized : -(run.Site.Rotation * Vector3.forward);

            // Gently nudge any lingering heavy scientist off the tank footprint toward the deck/stairs (never into the sea).
            foreach (HumanNPC npc in run.LivingNpcs)
            {
                if (npc == null || npc.IsDestroyed || npc.IsDead()) continue;
                Vector3 delta = npc.transform.position - pad;
                if (Mathf.Abs(delta.y) <= 4.5f && (delta.x * delta.x + delta.z * delta.z) < 5.5f * 5.5f)
                {
                    Vector3 target = SnapToSurface(pad + inward * 6.5f, 3f, 8f);
                    npc.Teleport(target + Vector3.up * 0.2f);
                }
            }

            // Gently nudge any team player standing dead-center on the spawn footprint so they never clip inside the hull.
            foreach (ulong memberId in run.Members)
            {
                BasePlayer p = BasePlayer.FindByID(memberId);
                if (p == null || !p.IsConnected || p.IsDead() || p.isMounted) continue;
                Vector3 delta = p.transform.position - pad;
                if (Mathf.Abs(delta.y) <= 4.0f && (delta.x * delta.x + delta.z * delta.z) < 4.0f * 4.0f)
                {
                    Vector3 target = SnapToSurface(pad + inward * 5.2f, 3f, 8f);
                    p.Teleport(target + Vector3.up * 0.2f);
                }
            }
        }

        private void DeployBossPhase(ActiveRun run)
        {
            run.BossDeployed = true;
            ClearHelipadCenterSafely(run);
            SpawnWarheadNodes(run);

            if (!SpawnHelipadTank(run))
            {
                PrintError($"Failed to spawn helipad Bradley for {run.Site.Layout.Id} ({run.TierKey}); settling run safely.");
                DestroyRunWarheads(run, false);
                SettleRunVictory(run, false);
                return;
            }

            int aliveNodes = CountAliveWarheads(run);
            int shieldPct = Mathf.RoundToInt(ComputeTankShield(run) * 100f);
            if (aliveNodes > 0)
            {
                BroadcastKey(run, "BossDeployed", _ => new object[] { Mathf.RoundToInt(run.Tier.TankHealth), aliveNodes, shieldPct });
            }
            else
            {
                BroadcastKey(run, "BossDeployedNoNodes", _ => new object[] { Mathf.RoundToInt(run.Tier.TankHealth) });
            }

            SyncActiveHooks();
            UpdateHudForRun(run, true);
        }

        private void SpawnWarheadNodes(ActiveRun run)
        {
            int count = Math.Min(run.Tier.WarheadNodeCount, run.Site.Layout.WarheadNodes.Count);
            if (count <= 0) return;

            for (int i = 0; i < count; i++)
            {
                Vector3 rawPos = run.Site.Monument.transform.TransformPoint(run.Site.Layout.WarheadNodes[i].ToVector3());
                Vector3 pos = SnapToSurface(rawPos, 2.5f, 6f);
                Quaternion rot = run.Site.Rotation;

                WarheadNodeState node = CreateWarheadNode(run, pos, rot);
                if (node != null)
                {
                    run.Warheads.Add(node);
                }
            }
        }

        private WarheadNodeState CreateWarheadNode(ActiveRun run, Vector3 pos, Quaternion rot)
        {
            BaseEntity visual = GameManager.server.CreateEntity(settings.Boss.WarheadVisualPrefab, pos, rot);
            BaseCombatEntity combat = visual as BaseCombatEntity;
            bool visualHasCollider = visual != null && HasSolidCollider(visual);

            BaseEntity separateVisual = null;
            if (combat != null && visualHasCollider)
            {
                combat.OwnerID = 0;
                combat.enableSaving = false;
                combat.Spawn();
            }
            else
            {
                if (visual != null)
                {
                    visual.OwnerID = 0;
                    visual.enableSaving = false;
                    visual.Spawn();
                    separateVisual = visual;
                }

                combat = GameManager.server.CreateEntity(settings.Boss.WarheadFallbackCorePrefab, pos, rot) as BaseCombatEntity;
                if (combat == null)
                {
                    if (separateVisual != null && !separateVisual.IsDestroyed) separateVisual.Kill();
                    return null;
                }

                combat.OwnerID = 0;
                combat.enableSaving = false;
                combat.pickup.enabled = false;
                combat.Spawn();

                if (combat is StorageContainer sc)
                {
                    sc.inventory?.Clear();
                    using (var flags = sc.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                    {
                        flags.Set(BaseEntity.Flags.Locked, true);
                    }
                }
            }

            ProtectionProperties protClone = null;
            if (combat.baseProtection != null)
            {
                protClone = UnityEngine.Object.Instantiate(combat.baseProtection);
                protClone.amounts[(int)Rust.DamageType.Bullet] = 0f;
                protClone.amounts[(int)Rust.DamageType.Explosion] = 0f;
                protClone.amounts[(int)Rust.DamageType.Heat] = 0f;
                protClone.amounts[(int)Rust.DamageType.Blunt] = 0f;
                protClone.amounts[(int)Rust.DamageType.Slash] = 0f;
                protClone.amounts[(int)Rust.DamageType.Stab] = 0f;
                combat.baseProtection = protClone;
            }

            combat.pickup.enabled = false;
            combat.startHealth = run.Tier.WarheadNodeHealth;
            combat.InitializeHealth(run.Tier.WarheadNodeHealth, run.Tier.WarheadNodeHealth);
            combat.SendNetworkUpdateImmediate();

            // Mount a live spinning red siren beacon atop the warhead for immediate visual identification.
            SirenLight siren = GameManager.server.CreateEntity(settings.Boss.SirenLightPrefab,
                pos + Vector3.up * settings.Boss.SirenLocalOffsetY, rot) as SirenLight;
            if (siren != null)
            {
                siren.OwnerID = 0;
                siren.enableSaving = false;
                siren.pickup.enabled = false;
                siren.Spawn();
                siren.UpdateHasPower(10, 0);
                using (var flags = siren.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                {
                    flags.Set(BaseEntity.Flags.On, true);
                    flags.Set(BaseEntity.Flags.Reserved8, true);
                }
                siren.SendNetworkUpdateImmediate();
            }

            // Attach Rust native TriggerRadiation sphere so players get real Geiger ticks & armor/tea/pill interaction.
            GameObject radObj = CreateNativeRadiationZone(pos + Vector3.up * 1.0f,
                run.Tier.WarheadRadiationRadius, run.Tier.WarheadRadiationAmount);

            var node = new WarheadNodeState
            {
                NodeId = combat.net.ID.Value,
                VisualNetId = separateVisual?.net != null ? separateVisual.net.ID.Value : 0UL,
                SirenNetId = siren?.net != null ? siren.net.ID.Value : 0UL,
                Run = run,
                CombatEntity = combat,
                VisualEntity = separateVisual,
                SirenEntity = siren,
                RadiationObject = radObj,
                ProtectionClone = protClone,
                Position = pos,
                MaxHealth = run.Tier.WarheadNodeHealth,
                Alive = true
            };

            warheadToRun[node.NodeId] = run;
            EventCore?.Call("RegisterEntity", combat, EventTag, run.Owner, run.Members, run.Id);

            if (node.VisualNetId != 0UL)
            {
                warheadVisualToNode[node.VisualNetId] = node;
                warheadAuxIds.Add(node.VisualNetId);
            }
            if (node.SirenNetId != 0UL)
            {
                warheadAuxIds.Add(node.SirenNetId);
            }

            return node;
        }

        private GameObject CreateNativeRadiationZone(Vector3 worldPos, float radius, float amount)
        {
            var radObj = new GameObject("OilRigWaves.WarheadRadiation");
            radObj.SetActive(false);
            radObj.layer = (int)Rust.Layer.Trigger;
            radObj.transform.position = worldPos;

            SphereCollider col = radObj.AddComponent<SphereCollider>();
            col.isTrigger = true;
            col.radius = radius;

            TriggerRadiation rad = radObj.AddComponent<TriggerRadiation>();
            TriggerInterestLayersField?.SetValue(rad, (LayerMask)LayerMask.GetMask("Player (Server)"));
            TriggerSphereColliderField?.SetValue(rad, col);
            rad.RadiationAmountOverride = amount;
            rad.falloff = settings.Boss.WarheadRadiationFalloff;
            rad.ScaleByArmor = settings.Boss.WarheadRadiationScaleByArmor;
            rad.BypassArmor = settings.Boss.WarheadRadiationBypassArmor;
            rad.UseLOSCheck = false;

            radObj.SetActive(true);
            return radObj;
        }

        private bool SpawnHelipadTank(ActiveRun run)
        {
            Vector3 padSurface = SnapToSurface(run.Site.WorldLanding, 3f, 6f);
            Vector3 spawnPos = padSurface + Vector3.up * run.Site.Layout.TankSpawnYOffset;
            Vector3 faceDir = run.Site.WorldMainCrate - padSurface;
            faceDir.y = 0f;
            Quaternion spawnRot = faceDir.sqrMagnitude > 0.01f
                ? Quaternion.LookRotation(faceDir.normalized, Vector3.up)
                : run.Site.Rotation;

            BradleyAPC tank = GameManager.server.CreateEntity(TankPrefab, spawnPos, spawnRot) as BradleyAPC;
            if (tank == null) return false;

            // Keep DoAI = true so BradleyAPC.DoSimpleAI invokes OnBradleyApcThink (zero Harmony turret AI).
            tank.DoAI = true;
            tank.ScientistSpawnCount = 0;
            tank.ScientistSpawns = new List<BradleyAPC.ScientistSpawnGroup>();
            tank.maxCratesToSpawn = 0;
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

            if (tank.baseProtection != null)
            {
                ProtectionProperties clone = UnityEngine.Object.Instantiate(tank.baseProtection);
                clone.amounts[(int)Rust.DamageType.Bullet] = Mathf.Clamp01(1f - settings.Boss.TankBulletDamageScale);
                tank.baseProtection = clone;
                run.TankProtectionClone = clone;
            }

            tank.startHealth = run.Tier.TankHealth;
            tank.InitializeHealth(run.Tier.TankHealth, run.Tier.TankHealth);
            tank.SendNetworkUpdateImmediate();

            run.Tank = tank;
            run.TankNetId = tank.net.ID.Value;
            run.TankAlive = true;
            run.TankDefeated = false;

            tankToRun[run.TankNetId] = run;
            EventCore?.Call("RegisterEntity", tank, EventTag, run.Owner, run.Members, run.Id);
            return true;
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

        private void TickRunTankTargeting(ActiveRun run)
        {
            BradleyAPC tank = run.Tank;
            if (!run.TankAlive || tank == null || tank.IsDestroyed) return;

            tank.targetList.Clear();
            float rangeSq = settings.Boss.TankTargetRange * settings.Boss.TankTargetRange;
            var candidates = new List<KeyValuePair<BasePlayer, float>>();
            foreach (ulong memberId in run.Members)
            {
                BasePlayer p = BasePlayer.FindByID(memberId);
                if (p == null || p.IsNpc || !p.IsConnected || p.IsDead() || !IsInsideSite(run.Site, p.transform.position)) continue;
                float distSq = (tank.transform.position - p.transform.position).sqrMagnitude;
                if (distSq > rangeSq) continue;
                if (!tank.VisibilityTest(p)) continue;
                candidates.Add(new KeyValuePair<BasePlayer, float>(p, distSq));
            }
            candidates.Sort((a, b) => a.Value.CompareTo(b.Value));

            for (int i = 0; i < candidates.Count; i++)
            {
                BasePlayer target = candidates[i].Key;
                tank.targetList.Add(new BradleyAPC.TargetInfo
                {
                    entity = target,
                    lastSeenPosition = target.transform.position,
                    lastSeenTime = Time.time
                });
            }
        }

        private int CountAliveWarheads(ActiveRun run)
        {
            int count = 0;
            for (int i = 0; i < run.Warheads.Count; i++)
            {
                WarheadNodeState n = run.Warheads[i];
                if (n.Alive && n.CombatEntity != null && !n.CombatEntity.IsDestroyed) count++;
            }
            return count;
        }

        private float ComputeTankShield(ActiveRun run)
        {
            int alive = CountAliveWarheads(run);
            if (alive <= 0) return 0f;
            return Mathf.Clamp(alive * run.Tier.WarheadShieldPerNode, 0f, settings.Boss.MaxWarheadShieldReduction);
        }

        private void HandleWarheadDestroyed(ActiveRun run, ulong nodeId)
        {
            WarheadNodeState node = null;
            for (int i = 0; i < run.Warheads.Count; i++)
            {
                if (run.Warheads[i].NodeId == nodeId)
                {
                    node = run.Warheads[i];
                    break;
                }
            }
            if (node == null || !node.Alive) return;

            Effect.server.Run(TankExplosionEffect, node.Position + Vector3.up * 0.8f);
            CleanupWarheadNode(node, false);

            int remaining = CountAliveWarheads(run);
            if (remaining > 0)
            {
                int shieldPct = Mathf.RoundToInt(ComputeTankShield(run) * 100f);
                BroadcastKey(run, "WarheadDownRemaining", _ => new object[] { remaining, shieldPct });
            }
            else
            {
                BroadcastKey(run, "WarheadAllDown");
            }
            UpdateHudForRun(run, true);
        }

        private void HandleTankDefeated(ActiveRun run)
        {
            if (run.Ended || run.TankDefeated) return;
            run.TankDefeated = true;
            run.TankAlive = false;

            if (run.TankNetId != 0UL)
            {
                tankToRun.Remove(run.TankNetId);
            }
            if (run.Tank != null)
            {
                EventCore?.Call("UnregisterEntity", run.Tank);
            }
            if (run.TankProtectionClone != null)
            {
                UnityEngine.Object.Destroy(run.TankProtectionClone);
                run.TankProtectionClone = null;
            }

            // Detonate any remaining nuclear warheads automatically so deck radiation clears on tank kill.
            DestroyRunWarheads(run, true);

            // Spawn protected Bradley crate(s) on the helipad with guaranteed M249.
            int spawnedCrates = SpawnTankRewardCrates(run);
            BroadcastKey(run, "TankDefeated", _ => new object[] { spawnedCrates });
            SettleRunVictory(run, true);
        }

        private int SpawnTankRewardCrates(ActiveRun run)
        {
            int crateCount = Math.Max(1, run.Tier.TankCrateCount);
            Vector3 padCenter = SnapToSurface(run.Site.WorldLanding, 3f, 6f);
            Vector3 inward = run.Site.WorldMainCrate - padCenter;
            inward.y = 0f;
            inward = inward.sqrMagnitude > 0.01f ? inward.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, inward).normalized;

            int spawned = 0;
            for (int i = 0; i < crateCount; i++)
            {
                float lateral = crateCount == 1 ? 0f : (i == 0 ? -2.2f : 2.2f) + (i >= 2 ? (i - 1) * 1.8f : 0f);
                Vector3 candidate = padCenter + inward * 2.4f + right * lateral;
                Vector3 worldPos = SnapToSurface(candidate, 3f, 6f) + Vector3.up * 0.08f;

                LootContainer crate = GameManager.server.CreateEntity(BradleyCratePrefab, worldPos, run.Site.Rotation) as LootContainer;
                if (crate == null) continue;

                crate.OwnerID = 0;
                crate.enableSaving = false;
                crate.minSecondsBetweenRefresh = 0f;
                crate.maxSecondsBetweenRefresh = 0f;
                crate.Spawn();

                if (spawned == 0 && run.Tier.GuaranteeM249InTankCrate)
                {
                    EnsureGuaranteedM249Loot(crate);
                }

                run.TankCrates.Add(crate);
                tankCrateToRun[crate.net.ID.Value] = run;
                EventCore?.Call("ProtectLoot", crate, run.Members, settings.Timers.CombatTimeoutSeconds + run.Tier.LootSeconds,
                    EventTag, run.Id, 0UL, false);
                spawned++;

                // Clear any tank wreck fireballs right on top of the reward crate so players can loot immediately.
                Vector3 cratePos = worldPos;
                NextTick(() => ClearFireNearPosition(cratePos, 3.5f));
            }
            return spawned;
        }

        private void EnsureGuaranteedM249Loot(LootContainer crate)
        {
            if (crate?.inventory == null) return;
            ItemContainer inv = crate.inventory;

            bool hasM249 = false;
            for (int i = 0; i < inv.itemList.Count; i++)
            {
                if (inv.itemList[i]?.info?.shortname == M249Shortname)
                {
                    hasM249 = true;
                    break;
                }
            }

            if (!hasM249)
            {
                Item m249 = ItemManager.CreateByName(M249Shortname, 1);
                if (m249 != null)
                {
                    if (inv.itemList.Count >= inv.capacity && inv.capacity < 48) inv.capacity++;
                    if (!m249.MoveToContainer(inv, -1, false))
                    {
                        m249.Remove();
                    }
                }
            }

            if (settings.Boss.TankBonusAmmoAmount > 0 && !string.IsNullOrEmpty(settings.Boss.TankBonusAmmoShortname))
            {
                Item ammo = ItemManager.CreateByName(settings.Boss.TankBonusAmmoShortname, settings.Boss.TankBonusAmmoAmount);
                if (ammo != null)
                {
                    if (inv.itemList.Count >= inv.capacity && inv.capacity < 48) inv.capacity++;
                    if (!ammo.MoveToContainer(inv, -1, false))
                    {
                        ammo.Remove();
                    }
                }
            }

            inv.MarkDirty();
        }

        private static void ClearFireNearPosition(Vector3 pos, float radius)
        {
            var fires = new List<FireBall>();
            Vis.Entities(pos, radius, fires);
            for (int i = 0; i < fires.Count; i++)
            {
                if (fires[i] != null && !fires[i].IsDestroyed) fires[i].Kill();
            }
        }

        private void CleanupWarheadNode(WarheadNodeState node, bool killCombatEntity)
        {
            if (node == null) return;
            node.Alive = false;

            if (node.NodeId != 0UL) warheadToRun.Remove(node.NodeId);
            if (node.VisualNetId != 0UL)
            {
                warheadVisualToNode.Remove(node.VisualNetId);
                warheadAuxIds.Remove(node.VisualNetId);
            }
            if (node.SirenNetId != 0UL) warheadAuxIds.Remove(node.SirenNetId);

            if (node.RadiationObject != null)
            {
                UnityEngine.Object.Destroy(node.RadiationObject);
                node.RadiationObject = null;
            }
            if (node.SirenEntity != null && !node.SirenEntity.IsDestroyed)
            {
                node.SirenEntity.Kill();
            }
            node.SirenEntity = null;

            if (node.VisualEntity != null && !node.VisualEntity.IsDestroyed)
            {
                node.VisualEntity.Kill();
            }
            node.VisualEntity = null;

            if (node.CombatEntity != null)
            {
                EventCore?.Call("UnregisterEntity", node.CombatEntity);
                if (killCombatEntity && !node.CombatEntity.IsDestroyed)
                {
                    if (node.CombatEntity is StorageContainer sc) sc.inventory?.Clear();
                    node.CombatEntity.Kill();
                }
            }
            node.CombatEntity = null;

            if (node.ProtectionClone != null)
            {
                UnityEngine.Object.Destroy(node.ProtectionClone);
                node.ProtectionClone = null;
            }
        }

        private void DestroyRunWarheads(ActiveRun run, bool playExplosionFx)
        {
            for (int i = 0; i < run.Warheads.Count; i++)
            {
                WarheadNodeState node = run.Warheads[i];
                if (playExplosionFx && node.Alive)
                {
                    Effect.server.Run(TankExplosionEffect, node.Position + Vector3.up * 0.8f);
                }
                CleanupWarheadNode(node, true);
            }
            run.Warheads.Clear();
        }

        private void DestroyRunBossAndNodes(ActiveRun run)
        {
            DestroyRunWarheads(run, false);

            if (run.TankNetId != 0UL)
            {
                tankToRun.Remove(run.TankNetId);
                run.TankNetId = 0UL;
            }
            if (run.Tank != null)
            {
                EventCore?.Call("UnregisterEntity", run.Tank);
                if (!run.Tank.IsDestroyed)
                {
                    run.Tank.maxCratesToSpawn = 0;
                    run.Tank.Kill();
                }
                run.Tank = null;
            }
            run.TankAlive = false;

            if (run.TankProtectionClone != null)
            {
                UnityEngine.Object.Destroy(run.TankProtectionClone);
                run.TankProtectionClone = null;
            }
        }

        private static bool HasSolidCollider(BaseEntity entity)
        {
            if (entity == null) return false;
            Collider[] cols = entity.GetComponentsInChildren<Collider>(true);
            if (cols == null) return false;
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null && !cols[i].isTrigger) return true;
            }
            return false;
        }

        private static Vector3 SnapToSurface(Vector3 worldPos, float upOffset, float maxDistance)
        {
            Vector3 origin = worldPos + Vector3.up * upOffset;
            int mask = LayerMask.GetMask("Construction", "World", "Default", "Terrain", "Deployed");
            if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit, maxDistance, mask, QueryTriggerInteraction.Ignore))
            {
                return hit.point;
            }
            return worldPos;
        }

        #endregion

        private void StartLootPhase(ActiveRun run)
        {
            if (run.Phase != "AwaitingLoot") return;
            run.Phase = "Looting";
            run.LootDeadline = Time.realtimeSinceStartup + run.Tier.LootSeconds;
            run.LootWarningSent = false;

            BroadcastKey(run, "LootTimerStarted", _ => new object[] { run.Tier.LootSeconds / 60 });
            UpdateHudForRun(run, true);
            foreach (ulong mid in run.Members)
            {
                BasePlayer mp = BasePlayer.FindByID(mid);
                if (mp != null && !mp.IsNpc && mp.IsConnected && !mp.IsDead() && IsInsideSite(run.Site, mp.transform.position))
                {
                    run.XpParticipants.Add(mid);
                }
            }
            if (run.XpParticipants.Count > 0)
            {
                CatExperience?.Call("AwardEventXp", "oilrig." + run.TierKey, run.XpParticipants, true);
            }
        }

        private bool AllRewardCratesEmptied(ActiveRun run)
        {
            bool mainEmpty = run.MainCrateEmptied || run.MainCrate == null || run.MainCrate.IsDestroyed
                || run.MainCrate.inventory == null || run.MainCrate.inventory.itemList.Count == 0;
            if (!mainEmpty) return false;

            foreach (HackableLockedCrate extra in run.ExtraCrates)
            {
                if (extra != null && !extra.IsDestroyed && extra.inventory != null && extra.inventory.itemList.Count > 0)
                {
                    return false;
                }
            }
            foreach (LootContainer tc in run.TankCrates)
            {
                if (tc != null && !tc.IsDestroyed && tc.inventory != null && tc.inventory.itemList.Count > 0)
                {
                    return false;
                }
            }
            return true;
        }

        private void FinishRunNormally(ActiveRun run, string reason)
        {
            if (run == null || run.Ended) return;
            run.Ended = true;

            if (!string.IsNullOrEmpty(run.MarkerId))
            {
                EventCore?.Call("RemoveMarker", run.MarkerId);
            }
            DestroyHudForRun(run);
            DestroyRunBossAndNodes(run);

            // Delete extra crates & tank crates; restore native main crate decay/refresh (stays EventCore-protected until despawn).
            foreach (HackableLockedCrate extra in run.ExtraCrates)
            {
                if (extra == null) continue;
                if (extra.net != null) extraCrateToRun.Remove(extra.net.ID.Value);
                EventCore?.Call("UnprotectLoot", extra);
                if (!extra.IsDestroyed) extra.Kill();
            }
            run.ExtraCrates.Clear();

            foreach (LootContainer tc in run.TankCrates)
            {
                if (tc == null) continue;
                if (tc.net != null) tankCrateToRun.Remove(tc.net.ID.Value);
                EventCore?.Call("UnprotectLoot", tc);
                if (!tc.IsDestroyed) tc.Kill();
            }
            run.TankCrates.Clear();

            if (run.MainCrate != null && !run.MainCrate.IsDestroyed)
            {
                mainCrateToRun.Remove(run.MainCrate.net.ID.Value);
                RestoreMainCrateTimersOnly(run.MainCrate, run.MainBackup);
                EventCore?.Call("ProtectLoot", run.MainCrate, run.Members, settings.Timers.PostFinishCrateProtectSeconds,
                    EventTag, run.Id, 0UL, false);
            }

            // Retain living event scientists & departing CH47 until oil rig PuzzleReset.
            var retained = new RetainedRun
            {
                Id = run.Id,
                Site = run.Site,
                Owner = run.Owner,
                Members = run.Members
            };
            foreach (HumanNPC npc in run.LivingNpcs)
            {
                if (npc != null && !npc.IsDestroyed && !npc.IsDead()) retained.LivingNpcs.Add(npc);
            }
            foreach (WaveDelivery d in run.Deliveries)
            {
                if (d.Plane != null && !d.Plane.IsDestroyed) retained.Planes.Add(d.Plane);
            }
            if (retained.LivingNpcs.Count > 0 || retained.Planes.Count > 0)
            {
                retainedBySite[run.Site.Layout.Id] = retained;
            }

            runsBySite.Remove(run.Site.Layout.Id);
            runsById.Remove(run.Id);
            if (data != null && data.ActiveRunRecords.Remove(run.Site.Layout.Id))
            {
                dirty = true;
            }
            SyncActiveHooks();
            BroadcastKey(run, "RunFinished", p => new object[] { Msg(p, reason) });
        }

        private void CancelRun(ActiveRun run, bool refundCard, string reason, params object[] reasonArgs)
        {
            if (run == null || run.Ended) return;
            run.Ended = true;

            if (!string.IsNullOrEmpty(run.MarkerId))
            {
                EventCore?.Call("RemoveMarker", run.MarkerId);
            }
            DestroyHudForRun(run);
            DestroyRunBossAndNodes(run);

            // Restore native main crate cleanly (never free-unlock on cancel!).
            if (run.MainCrate != null && !run.MainCrate.IsDestroyed)
            {
                mainCrateToRun.Remove(run.MainCrate.net.ID.Value);
                CancelEventCrate(run.MainCrate, run.Id);
                EventCore?.Call("UnprotectLoot", run.MainCrate);
                RestoreMainCrateFull(run.MainCrate, run.MainBackup);
            }

            foreach (HackableLockedCrate extra in run.ExtraCrates)
            {
                if (extra == null) continue;
                if (extra.net != null) extraCrateToRun.Remove(extra.net.ID.Value);
                CancelEventCrate(extra, run.Id);
                EventCore?.Call("UnprotectLoot", extra);
                if (!extra.IsDestroyed) extra.Kill();
            }
            run.ExtraCrates.Clear();

            foreach (LootContainer tc in run.TankCrates)
            {
                if (tc == null) continue;
                if (tc.net != null) tankCrateToRun.Remove(tc.net.ID.Value);
                EventCore?.Call("UnprotectLoot", tc);
                if (!tc.IsDestroyed) tc.Kill();
            }
            run.TankCrates.Clear();

            foreach (WaveDelivery d in run.Deliveries)
            {
                if (d.Plane == null) continue;
                if (d.Plane.net != null) planeToRun.Remove(d.Plane.net.ID.Value);
                EventCore?.Call("UnregisterEntity", d.Plane);
                if (!d.Plane.IsDestroyed) d.Plane.Kill();
            }

            foreach (HumanNPC npc in new List<HumanNPC>(run.LivingNpcs))
            {
                if (npc == null) continue;
                if (npc.net != null) npcToRun.Remove(npc.net.ID.Value);
                EventCore?.Call("UnregisterEntity", npc);
                if (!npc.IsDestroyed) npc.Kill();
            }
            run.LivingNpcs.Clear();

            runsBySite.Remove(run.Site.Layout.Id);
            runsById.Remove(run.Id);
            if (data != null && data.ActiveRunRecords.Remove(run.Site.Layout.Id))
            {
                dirty = true;
            }
            SyncActiveHooks();

            if (refundCard)
            {
                QueueOrDeliverRefund(run.Owner, run.TierKey);
            }

            BroadcastKey(run, "RunCancelled", p =>
            {
                string reasonText = Msg(p, reason, reasonArgs);
                string refundText = refundCard ? Msg(p, "RefundNote") : string.Empty;
                return new object[] { reasonText, refundText };
            });
        }

        private void CancelAllRuns(bool refundUnsettled, string reason)
        {
            foreach (ActiveRun run in new List<ActiveRun>(runsBySite.Values))
            {
                bool canRefund = refundUnsettled && (run.Phase == "AwaitingActivation" || run.Phase == "Battle");
                CancelRun(run, canRefund, reason);
            }
        }

        private void HandlePuzzleReset(PuzzleReset reset)
        {
            foreach (RetainedRun ret in new List<RetainedRun>(retainedBySite.Values))
            {
                if (ret.Site.Resets.Contains(reset))
                {
                    CleanupRetainedSite(ret.Site.Layout.Id);
                }
            }
        }

        private void CleanupRetainedSite(string siteId)
        {
            if (!retainedBySite.TryGetValue(siteId, out RetainedRun ret)) return;
            retainedBySite.Remove(siteId);

            foreach (HumanNPC npc in ret.LivingNpcs)
            {
                if (npc == null) continue;
                if (npc.net != null) npcToRun.Remove(npc.net.ID.Value);
                EventCore?.Call("UnregisterEntity", npc);
                if (!npc.IsDestroyed) npc.Kill();
            }
            foreach (CH47HelicopterAIController plane in ret.Planes)
            {
                if (plane == null) continue;
                if (plane.net != null) planeToRun.Remove(plane.net.ID.Value);
                EventCore?.Call("UnregisterEntity", plane);
                if (!plane.IsDestroyed) plane.Kill();
            }
            SyncActiveHooks();
        }

        private void CleanupAllRetained()
        {
            foreach (string siteId in new List<string>(retainedBySite.Keys))
            {
                CleanupRetainedSite(siteId);
            }
        }

        #endregion

        #region Entity, Combat, Loot & Corpse Hooks

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (entity == null) return;

            // 1. Synchronous CH47 passenger boarding capture (zero GameManager.CreateEntity Harmony!).
            if (boardingRun != null && boardingDelivery != null && entity is HumanNPC npc)
            {
                boardingDelivery.Passengers.Add(npc);
                boardingRun.LivingNpcs.Add(npc);
                npcToRun[npc.net.ID.Value] = boardingRun;
                EventCore?.Call("RegisterEntity", npc, EventTag, boardingRun.Owner, boardingRun.Members, boardingRun.Id);
                return;
            }

            // 2. Burned event corpse -> protect dropped loot bag.
            if (burnedCorpseWindows.Count > 0 && entity is DroppedItemContainer bag)
            {
                float now = Time.realtimeSinceStartup;
                for (int i = burnedCorpseWindows.Count - 1; i >= 0; i--)
                {
                    BurnedCorpseWindow win = burnedCorpseWindows[i];
                    if (win.ExpiresAt <= now)
                    {
                        burnedCorpseWindows.RemoveAt(i);
                        continue;
                    }
                    if (Vector3.Distance(bag.transform.position, win.Position) <= 2.5f)
                    {
                        bag.OwnerID = 0;
                        EventCore?.Call("ProtectLoot", bag, win.Members, settings.Timers.PostFinishCrateProtectSeconds,
                            EventTag, win.RunId, 0UL, false);
                        return;
                    }
                }
            }
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            if (entity is HumanNPC npc && npcToRun.TryGetValue(id, out ActiveRun npcRun))
            {
                npcRun.LivingNpcs.Remove(npc);
                npcRun.TotalKilledNpcs++;
                UpdateHudForRun(npcRun, false);
                return;
            }

            if (warheadToRun.TryGetValue(id, out ActiveRun whRun))
            {
                if (entity is StorageContainer sc) sc.inventory?.Clear();
                HandleWarheadDestroyed(whRun, id);
                return;
            }

            if (entity is BradleyAPC && tankToRun.TryGetValue(id, out ActiveRun tankRun))
            {
                HandleTankDefeated(tankRun);
            }
        }

        private void OnCorpsePopulate(BaseEntity entity, LootableCorpse corpse)
        {
            if (entity?.net == null || corpse?.net == null) return;
            if (!npcToRun.TryGetValue(entity.net.ID.Value, out ActiveRun run)) return;

            corpseToRun[corpse.net.ID.Value] = run;
            EventCore?.Call("ProtectLoot", corpse, run.Members, settings.Timers.PostFinishCrateProtectSeconds,
                EventTag, run.Id, 0UL, false);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (runsBySite.Count == 0 && retainedBySite.Count == 0 && pendingCardCrates.Count == 0
                && corpseToRun.Count == 0 && (data == null || data.RolledCrateNetIds.Count == 0))
            {
                return;
            }
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            if (data != null && data.RolledCrateNetIds.Remove(id))
            {
                dirty = true;
            }
            pendingCardCrates.Remove(id);

            if (corpseToRun.TryGetValue(id, out ActiveRun corpseRun))
            {
                corpseToRun.Remove(id);
                if (entity is BaseEntity corpseEnt)
                {
                    burnedCorpseWindows.Add(new BurnedCorpseWindow
                    {
                        Position = corpseEnt.transform.position,
                        RunId = corpseRun.Id,
                        Members = corpseRun.Members,
                        ExpiresAt = Time.realtimeSinceStartup + 1.5f
                    });
                }
                return;
            }

            if (npcToRun.TryGetValue(id, out ActiveRun npcRun))
            {
                npcToRun.Remove(id);
                if (entity is HumanNPC npc) npcRun.LivingNpcs.Remove(npc);
                return;
            }

            if (planeToRun.Remove(id)) return;

            if (mainCrateToRun.TryGetValue(id, out ActiveRun mainRun))
            {
                if (entity is HackableLockedCrate crate && (crate.inventory == null || crate.inventory.itemList.Count == 0))
                {
                    mainRun.MainCrateEmptied = true;
                }
                mainCrateToRun.Remove(id);
                return;
            }

            if (extraCrateToRun.TryGetValue(id, out ActiveRun extraRun))
            {
                extraRun.ExtraCratesEmptied++;
                extraCrateToRun.Remove(id);
                return;
            }

            if (tankCrateToRun.Remove(id)) return;

            if (warheadToRun.TryGetValue(id, out ActiveRun whRun))
            {
                HandleWarheadDestroyed(whRun, id);
                return;
            }

            if (tankToRun.TryGetValue(id, out ActiveRun tankRun))
            {
                HandleTankDefeated(tankRun);
            }
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (player == null || player.IsNpc || entity?.net == null) return;

            if (entity is LootContainer lootCrate)
            {
                TryRollNativeCrate(lootCrate);
            }

            if (runsBySite.Count == 0) return;

            ActiveRun run = null;
            if (!mainCrateToRun.TryGetValue(entity.net.ID.Value, out run)
                && !extraCrateToRun.TryGetValue(entity.net.ID.Value, out run)
                && !tankCrateToRun.TryGetValue(entity.net.ID.Value, out run))
            {
                return;
            }

            if (run.Phase != "AwaitingLoot" || !run.Members.Contains(player.userID) || !IsInsideSite(run.Site, player.transform.position))
            {
                return;
            }

            // Confirm actual open on NextTick (not blocked/failed open).
            LootContainer container = entity as LootContainer;
            NextTick(() =>
            {
                if (run.Ended || run.Phase != "AwaitingLoot" || player == null || !player.IsConnected || container == null || container.IsDestroyed) return;
                if (ReferenceEquals(player.inventory?.loot?.entitySource, container)
                    && player.inventory.loot.containers != null
                    && player.inventory.loot.containers.Contains(container.inventory))
                {
                    StartLootPhase(run);
                }
            });
        }

        private object CanLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (entity?.net == null) return null;
            ulong id = entity.net.ID.Value;
            if (warheadToRun.ContainsKey(id) || warheadAuxIds.Contains(id))
            {
                return false;
            }
            return null;
        }

        private object CanPickupEntity(BasePlayer player, BaseEntity entity)
        {
            if (entity?.net == null) return null;
            ulong id = entity.net.ID.Value;
            if (warheadToRun.ContainsKey(id) || warheadAuxIds.Contains(id))
            {
                return false;
            }
            return null;
        }

        private object QuickSortExcluded(BasePlayer player, BaseEntity entity)
        {
            if (entity?.net == null) return null;
            if (!mainCrateToRun.TryGetValue(entity.net.ID.Value, out ActiveRun run)
                && !extraCrateToRun.TryGetValue(entity.net.ID.Value, out run)
                && !tankCrateToRun.TryGetValue(entity.net.ID.Value, out run))
            {
                return null;
            }
            if (run.Phase == "AwaitingActivation" || run.Phase == "Battle") return true;
            if (player == null || !run.Members.Contains(player.userID)) return true;
            return null;
        }

        private object OnBradleyApcPatrol(BradleyAPC apc)
        {
            return apc?.net != null && tankToRun.ContainsKey(apc.net.ID.Value) ? (object)true : null;
        }

        private object OnBradleyApcHunt(BradleyAPC apc)
        {
            return apc?.net != null && tankToRun.ContainsKey(apc.net.ID.Value) ? (object)true : null;
        }

        private object CanBradleyApcTarget(BradleyAPC apc, BaseEntity target)
        {
            if (tankToRun.Count == 0 || apc?.net == null) return null;
            if (!tankToRun.TryGetValue(apc.net.ID.Value, out ActiveRun run)) return null;

            BasePlayer p = target as BasePlayer;
            if (p == null || p.IsNpc || !p.IsConnected || p.IsDead()
                || !run.Members.Contains(p.userID) || !IsInsideSite(run.Site, p.transform.position))
            {
                return false;
            }
            return null;
        }

        private object OnBradleyApcThink(BradleyAPC apc)
        {
            if (tankToRun.Count == 0 || apc?.net == null) return null;
            if (!tankToRun.TryGetValue(apc.net.ID.Value, out ActiveRun run)) return null;

            apc.throttle = 0f;
            apc.turning = 0f;
            apc.leftThrottle = 0f;
            apc.rightThrottle = 0f;
            apc.brake = true;

            if (!run.Ended && run.TankAlive && run.Phase == "Battle")
            {
                BaseCombatEntity target = apc.targetList.Count > 0 ? apc.targetList[0].entity as BaseCombatEntity : null;
                MainGunTargetField?.SetValue(apc, target);
                apc.DoWeaponAiming();
            }
            else
            {
                MainGunTargetField?.SetValue(apc, null);
            }

            Vector3 aim = TurretAimVectorField?.GetValue(apc) is Vector3 v ? v : apc.transform.forward;
            float now = Time.realtimeSinceStartup;
            if (now - run.TankLastAimSyncAt >= 0.2f && (aim - run.TankLastSentAim).sqrMagnitude > 0.001f)
            {
                run.TankLastSentAim = aim;
                run.TankLastAimSyncAt = now;
                apc.SendNetworkUpdate();
            }
            return true;
        }

        // If nuclear_warhead.prefab is a pure visual BaseEntity with client colliders, forward bullet hits onto its paired BaseCombatEntity core.
        private object OnPlayerAttack(BasePlayer attacker, HitInfo info)
        {
            if (warheadVisualToNode.Count == 0 || attacker == null || attacker.IsNpc || info?.HitEntity?.net == null) return null;
            if (!warheadVisualToNode.TryGetValue(info.HitEntity.net.ID.Value, out WarheadNodeState node)) return null;
            if (!node.Alive || node.CombatEntity == null || node.CombatEntity.IsDestroyed) return true;

            ActiveRun run = node.Run;
            if (run == null || run.Ended || !run.Members.Contains(attacker.userID) || !IsInsideSite(run.Site, attacker.transform.position))
            {
                NoticeKey(attacker, "MembersOnlyAttack");
                return true;
            }

            info.HitEntity = node.CombatEntity;
            info.DoHitEffects = true;
            node.CombatEntity.OnAttacked(info);
            Effect.server.ImpactEffect(info);
            return true;
        }

        private object CanMountEntity(BasePlayer player, BaseMountable mountable)
        {
            if (planeToRun.Count == 0 || player == null || player.IsNpc || mountable == null) return null;
            CH47HelicopterAIController heli = mountable.GetParentEntity() as CH47HelicopterAIController;
            return heli?.net != null && planeToRun.ContainsKey(heli.net.ID.Value) ? (object)false : null;
        }

        private object OnNpcTarget(NPCPlayer npc, BaseEntity target)
        {
            if (npcToRun.Count == 0 || npc?.net == null) return null;
            if (!npcToRun.TryGetValue(npc.net.ID.Value, out ActiveRun run)) return null;

            BasePlayer p = target as BasePlayer;
            if (p == null || p.IsNpc || !p.IsConnected || p.IsDead()
                || !run.Members.Contains(p.userID) || !IsInsideSite(run.Site, p.transform.position))
            {
                return true;
            }
            return null;
        }

        private object OnNpcTargetSense(NPCPlayer npc, BaseEntity target)
        {
            return OnNpcTarget(npc, target);
        }

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit)
        {
            if (victim == null || hit == null) return null;
            if (runsBySite.Count == 0 && retainedBySite.Count == 0 && corpseToRun.Count == 0) return null;
            bool? decision = EvaluateCombatDamage(victim, hit);
            return decision.HasValue ? (object)decision.Value : null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (victim == null || hit == null) return null;
            if (runsBySite.Count == 0 && retainedBySite.Count == 0 && corpseToRun.Count == 0) return null;
            bool? decision = EvaluateCombatDamage(victim, hit);
            if (decision.HasValue && !decision.Value)
            {
                hit.damageTypes.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                return true;
            }

            ulong vid = victim.net != null ? victim.net.ID.Value : 0UL;
            if (vid != 0UL && victim is BradleyAPC && tankToRun.TryGetValue(vid, out ActiveRun tankRun))
            {
                float shield = ComputeTankShield(tankRun);
                if (shield > 0f)
                {
                    hit.damageTypes.ScaleAll(1f - shield);
                }
                UpdateHudForRun(tankRun, false);
                return null;
            }

            if (victim is BasePlayer && !((BasePlayer)victim).IsNpc && tankToRun.Count > 0)
            {
                if (IsFromOurTank(hit) && Math.Abs(settings.Boss.TankDamageToPlayerScale - 1f) > 0.001f)
                {
                    hit.damageTypes.ScaleAll(settings.Boss.TankDamageToPlayerScale);
                }
            }

            return null;
        }

        private bool? EvaluateCombatDamage(BaseEntity victim, HitInfo hit)
        {
            ulong vid = victim.net != null ? victim.net.ID.Value : 0UL;

            // 1. Event CH47, reward crates, and warhead visual/siren auxiliaries are always invulnerable.
            if (vid != 0 && (planeToRun.ContainsKey(vid)
                || mainCrateToRun.ContainsKey(vid)
                || extraCrateToRun.ContainsKey(vid)
                || tankCrateToRun.ContainsKey(vid)
                || warheadAuxIds.Contains(vid)))
            {
                return false;
            }

            // 1b. Damage TO a nuclear warhead radiation node: in-zone fixed team members only (direct weapon or explosive).
            if (vid != 0 && warheadToRun.TryGetValue(vid, out ActiveRun whRun))
            {
                if (whRun.Ended || whRun.Phase != "Battle") return false;
                BasePlayer attacker = hit.InitiatorPlayer;
                if (attacker == null || attacker.IsNpc || !attacker.IsConnected || attacker.IsDead()
                    || !whRun.Members.Contains(attacker.userID) || !IsInsideSite(whRun.Site, attacker.transform.position))
                {
                    if (attacker != null && !attacker.IsNpc) NoticeKey(attacker, "MembersOnlyAttack");
                    return false;
                }
                bool directOrExplosive = ReferenceEquals(hit.Initiator, attacker)
                    || hit.Initiator is TimedExplosive
                    || hit.Initiator is BaseProjectile;
                if (!directOrExplosive) return false;
                whRun.XpParticipants.Add(attacker.userID);
                return true;
            }

            // 1c. Damage TO the helipad Bradley tank: in-zone fixed team members only (direct weapon or explosive).
            if (vid != 0 && victim is BradleyAPC && tankToRun.TryGetValue(vid, out ActiveRun tankRun))
            {
                if (tankRun.Ended || !tankRun.TankAlive || tankRun.Phase != "Battle") return false;
                BasePlayer attacker = hit.InitiatorPlayer;
                if (attacker == null || attacker.IsNpc || !attacker.IsConnected || attacker.IsDead()
                    || !tankRun.Members.Contains(attacker.userID) || !IsInsideSite(tankRun.Site, attacker.transform.position))
                {
                    if (attacker != null && !attacker.IsNpc) NoticeKey(attacker, "MembersOnlyAttack");
                    return false;
                }
                bool directOrExplosive = ReferenceEquals(hit.Initiator, attacker)
                    || hit.Initiator is TimedExplosive
                    || hit.Initiator is BaseProjectile;
                if (!directOrExplosive) return false;
                tankRun.XpParticipants.Add(attacker.userID);
                return true;
            }

            // 2. Event heavy scientist corpses: allow ONLY pure Heat (Molotov) damage from in-zone fixed member!
            if (vid != 0 && victim is NPCPlayerCorpse && corpseToRun.TryGetValue(vid, out ActiveRun corpseRun))
            {
                float heat = hit.damageTypes.Get(Rust.DamageType.Heat);
                float total = hit.damageTypes.Total();
                if (heat <= 0f || Math.Abs(total - heat) > 0.01f) return false;

                ulong burnerId = ResolveFireOwnerId(hit);
                if (burnerId == 0 || !corpseRun.Members.Contains(burnerId)) return false;

                BasePlayer burner = BasePlayer.FindByID(burnerId);
                return burner != null && burner.IsConnected && !burner.IsDead() && IsInsideSite(corpseRun.Site, burner.transform.position);
            }

            // 3. Damage TO an event heavy scientist: only landed/dismounted, by in-zone fixed member.
            if (vid != 0 && victim is HumanNPC npc && npcToRun.TryGetValue(vid, out ActiveRun npcRun))
            {
                if (npc.GetMounted() != null || npc.GetParentEntity() != null) return false;

                BasePlayer attacker = hit.InitiatorPlayer;
                if (attacker == null || attacker.IsNpc || !attacker.IsConnected || attacker.IsDead()
                    || !npcRun.Members.Contains(attacker.userID) || !IsInsideSite(npcRun.Site, attacker.transform.position))
                {
                    if (attacker != null && !attacker.IsNpc)
                    {
                        NoticeKey(attacker, "MembersOnlyAttack");
                    }
                    return false;
                }
                npcRun.XpParticipants.Add(attacker.userID);
                return true;
            }

            // 4. Damage FROM an event heavy scientist or CH47: only in-zone fixed members or their in-zone vehicles.
            ActiveRun sourceRun = ResolveSourceRun(hit);
            if (sourceRun != null)
            {
                if (victim is BasePlayer targetPlayer && !targetPlayer.IsNpc)
                {
                    return sourceRun.Members.Contains(targetPlayer.userID) && IsInsideSite(sourceRun.Site, targetPlayer.transform.position);
                }
                if (victim is BaseVehicle vehicle)
                {
                    return vehicle.OwnerID != 0 && sourceRun.Members.Contains(vehicle.OwnerID) && IsInsideSite(sourceRun.Site, vehicle.transform.position);
                }
                return false;
            }

            return null;
        }

        private ActiveRun ResolveSourceRun(HitInfo hit)
        {
            BaseEntity current = hit.Initiator ?? hit.WeaponPrefab;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null)
                {
                    ulong id = current.net.ID.Value;
                    if (npcToRun.TryGetValue(id, out ActiveRun nr)) return nr;
                    if (planeToRun.TryGetValue(id, out ActiveRun pr)) return pr;
                    if (tankToRun.TryGetValue(id, out ActiveRun tr)) return tr;
                }
                BaseEntity next = current.creatorEntity ?? current.GetParentEntity();
                if (ReferenceEquals(next, current)) break;
                current = next;
            }
            return null;
        }

        private bool IsFromOurTank(HitInfo hit)
        {
            BaseEntity current = hit.Initiator ?? hit.WeaponPrefab;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null && tankToRun.ContainsKey(current.net.ID.Value)) return true;
                BaseEntity next = current.creatorEntity ?? current.GetParentEntity();
                if (ReferenceEquals(next, current)) break;
                current = next;
            }
            return false;
        }

        private static ulong ResolveFireOwnerId(HitInfo hit)
        {
            if (hit.InitiatorPlayer != null && !hit.InitiatorPlayer.IsNpc) return hit.InitiatorPlayer.userID;
            BaseEntity current = hit.Initiator;
            for (int depth = 0; depth < 5 && current != null; depth++)
            {
                if (current is BasePlayer bp && !bp.IsNpc) return bp.userID;
                if (current.OwnerID != 0 && current.OwnerID >= 76561197960265728UL) return current.OwnerID;
                BaseEntity next = current.creatorEntity ?? current.GetParentEntity();
                if (ReferenceEquals(next, current)) break;
                current = next;
            }
            return 0UL;
        }

        #endregion

        #region HUD & Refunds

        private void UpdateHudForRun(ActiveRun run, bool force)
        {
            float now = Time.realtimeSinceStartup;
            if (!force && now < run.NextHudUpdateAt) return;
            run.NextHudUpdateAt = now + settings.Timers.HudRefreshSeconds;

            foreach (ulong memberId in run.Members)
            {
                BasePlayer p = BasePlayer.FindByID(memberId);
                if (p == null || !p.IsConnected) continue;

                string text = BuildHudText(run, p);
                if (lastHudText.TryGetValue(memberId, out string prev) && prev == text) continue;
                lastHudText[memberId] = text;

                // Gruvbox After Dark event status HUD
                var ui = new CuiElementContainer();
                ui.Add(new CuiPanel
                {
                    Image = { Color = "0.314 0.286 0.271 1" },
                    RectTransform = { AnchorMin = "0.5 1", AnchorMax = "0.5 1", OffsetMin = "-230 -44", OffsetMax = "230 -10" }
                }, "Hud", HudUi);
                string body = HudUi + ".Body";
                ui.Add(new CuiPanel
                {
                    Image = { Color = "0.090 0.094 0.098 0.96" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
                }, HudUi, body);
                ui.Add(new CuiPanel
                {
                    Image = { Color = "0.980 0.741 0.184 1" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
                }, body);
                ui.Add(new CuiLabel
                {
                    Text = { Text = text, FontSize = 12, Align = TextAnchor.MiddleCenter, Color = "0.922 0.859 0.698 1" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "8 0", OffsetMax = "-6 0" }
                }, body);

                CuiHelper.DestroyUi(p, HudUi);
                CuiHelper.AddUi(p, ui);
            }
        }

        private void DestroyHudForRun(ActiveRun run)
        {
            foreach (ulong memberId in run.Members)
            {
                lastHudText.Remove(memberId);
                BasePlayer p = BasePlayer.FindByID(memberId);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, HudUi);
            }
        }

        private string BuildHudText(ActiveRun run, BasePlayer player)
        {
            float now = Time.realtimeSinceStartup;
            string siteName = Msg(player, run.Site.Layout.Large ? "SiteLarge" : "SiteSmall");
            string tierName = TierLabel(player, run.TierKey);

            if (run.Phase == "AwaitingActivation")
            {
                return Msg(player, "HudAwaiting", siteName, tierName, FormatClock(run.ActivationDeadline - now));
            }
            if (run.Phase == "Battle")
            {
                if (run.BossDeployed && run.TankAlive && run.Tank != null && !run.Tank.IsDestroyed)
                {
                    int tankHp = Mathf.CeilToInt(run.Tank.health);
                    int tankMax = Mathf.CeilToInt(run.Tier.TankHealth);
                    int aliveNodes = CountAliveWarheads(run);
                    int shieldPct = Mathf.RoundToInt(ComputeTankShield(run) * 100f);
                    string shieldTag = shieldPct > 0 ? Msg(player, "HudShieldActive", shieldPct) : Msg(player, "HudShieldBroken");
                    return Msg(player, "HudBossCombat", siteName, tierName, tankHp, tankMax, aliveNodes, shieldTag,
                        run.LivingNpcs.Count, FormatClock(run.CombatDeadline - now));
                }
                if (run.BossScheduled && !run.BossDeployed)
                {
                    return Msg(player, "HudBossDeploying", siteName, tierName, FormatClock(run.BossDeployEarliestAt - now),
                        run.LivingNpcs.Count, FormatClock(run.CombatDeadline - now));
                }
                string nextWave = run.WavesDispatched < run.Tier.Waves
                    ? Msg(player, "HudNextWave", FormatClock(run.NextWaveAt - now))
                    : Msg(player, "HudLastWave");
                return Msg(player, "HudBattle", siteName, tierName, run.WavesDispatched, run.Tier.Waves, nextWave,
                    run.TotalLandedNpcs, run.TotalExpectedNpcs, run.LivingNpcs.Count, FormatClock(run.CombatDeadline - now));
            }
            if (run.Phase == "AwaitingLoot")
            {
                return Msg(player, "HudAwaitingLoot", siteName, tierName, run.LivingNpcs.Count, FormatClock(run.AbsenceDeadline - now));
            }
            return Msg(player, "HudLooting", siteName, tierName, FormatClock(run.LootDeadline - now));
        }

        private void QueueOrDeliverRefund(ulong userId, string tierKey)
        {
            BasePlayer player = BasePlayer.FindByID(userId);
            if (player != null && player.IsConnected && !player.IsDead() && HasMainFreeSlot(player))
            {
                Item card = CreateCard(tierKey);
                if (card != null && TryGiveCardToPlayer(player, card))
                {
                    return;
                }
                card?.Remove();
            }

            if (!data.PendingRefunds.TryGetValue(userId, out List<string> list))
            {
                list = new List<string>();
                data.PendingRefunds[userId] = list;
            }
            list.Add(tierKey);
            dirty = true;
        }

        private void TryDeliverRefunds(BasePlayer player, bool silentIfEmpty)
        {
            if (!data.PendingRefunds.TryGetValue(player.userID, out List<string> list) || list.Count == 0)
            {
                if (!silentIfEmpty) SendReply(player, Msg(player, "ClaimNone"));
                return;
            }

            int delivered = 0;
            while (list.Count > 0 && HasMainFreeSlot(player))
            {
                Item card = CreateCard(list[0]);
                if (card == null) break;
                if (!TryGiveCardToPlayer(player, card))
                {
                    card.Remove();
                    break;
                }
                list.RemoveAt(0);
                delivered++;
            }

            if (list.Count == 0) data.PendingRefunds.Remove(player.userID);
            if (delivered > 0) dirty = true;

            if (delivered == 0)
            {
                SendReply(player, Msg(player, "ClaimBagFull"));
            }
            else if (list.Count > 0)
            {
                SendReply(player, Msg(player, "ClaimPartial", delivered, list.Count));
            }
            else
            {
                SendReply(player, Msg(player, "ClaimAll", delivered));
            }
        }

        #endregion

        #region Helpers

        private Door FindSiteDoor(BoundSite site)
        {
            var doors = new List<Door>();
            Vis.Entities(site.WorldDoor, site.Layout.MatchTolerance + 0.5f, doors);
            Door best = null;
            float bestDist = site.Layout.MatchTolerance + 0.5f;
            foreach (Door d in doors)
            {
                if (d == null || d.IsDestroyed) continue;
                float dist = Vector3.Distance(d.transform.position, site.WorldDoor);
                if (dist <= bestDist)
                {
                    bestDist = dist;
                    best = d;
                }
            }
            return best;
        }

        private HackableLockedCrate FindUniqueUntouchedMainCrate(BoundSite site, out string error)
        {
            error = null;
            var all = new List<HackableLockedCrate>();
            Vis.Entities(site.WorldMainCrate, 45f, all);

            HackableLockedCrate match = null;
            int totalNativeOnRig = 0;
            foreach (HackableLockedCrate c in all)
            {
                if (c == null || c.IsDestroyed || c.PrefabName != site.Layout.NativeMainPrefab) continue;
                if (!IsInsideSite(site, c.transform.position)) continue;
                totalNativeOnRig++;

                if (Vector3.Distance(c.transform.position, site.WorldMainCrate) <= site.Layout.MatchTolerance + 0.5f)
                {
                    match = c;
                }
            }

            if (match == null) { error = "ErrCrateMissing"; return null; }
            if (totalNativeOnRig != 1) { error = "ErrCrateDuplicate"; return null; }
            if (match.HasFlag(HackableLockedCrate.Flag_Hacking) || match.HasFlag(HackableLockedCrate.Flag_FullyHacked) || match.isLootable)
            {
                error = "ErrCrateActive";
                return null;
            }
            return match;
        }

        private bool HasRigEnemyConflict(BoundSite site)
        {
            var npcs = new List<HumanNPC>();
            Vis.Entities(site.WorldZoneCenter, Mathf.Max(site.HalfZoneSize.x, site.HalfZoneSize.z) + 10f, npcs);
            foreach (HumanNPC npc in npcs)
            {
                if (npc == null || npc.IsDestroyed || npc.IsDead()) continue;
                if (npc.PrefabName != site.Layout.HeavyPassengerPrefab) continue;
                if (!IsInsideSite(site, npc.transform.position)) continue;
                if (npc.net != null && npcToRun.ContainsKey(npc.net.ID.Value)) continue; // Retained handled separately
                return true;
            }

            if (CH47HelicopterAIController.activeScientistCH47s != null)
            {
                foreach (CH47HelicopterAIController heli in CH47HelicopterAIController.activeScientistCH47s)
                {
                    if (heli == null || heli.IsDestroyed) continue;
                    if (heli.net != null && planeToRun.ContainsKey(heli.net.ID.Value)) continue;
                    if (Vector3.Distance(heli.landingTarget, site.WorldLanding) < 100f || IsInsideSite(site, heli.transform.position))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static NativeCrateBackup ReserveMainCrate(HackableLockedCrate crate)
        {
            float remaining = 0f;
            if (LootTimerLengthField != null && LootTimerStartField != null)
            {
                object lenObj = LootTimerLengthField.GetValue(crate);
                object startObj = LootTimerStartField.GetValue(crate);
                if (lenObj is float len && startObj is float start)
                {
                    remaining = Mathf.Max(0f, len - (Time.time - start));
                }
            }

            var backup = new NativeCrateBackup
            {
                ShouldDecay = crate.shouldDecay,
                ShouldRefresh = crate.shouldRefreshContents,
                MinRefresh = crate.minSecondsBetweenRefresh,
                MaxRefresh = crate.maxSecondsBetweenRefresh,
                RefreshRemaining = remaining,
                WasHacking = crate.HasFlag(HackableLockedCrate.Flag_Hacking),
                WasHacked = crate.HasFlag(HackableLockedCrate.Flag_FullyHacked),
                WasLootable = crate.isLootable
            };

            CancelLootTimerMethod?.Invoke(crate, null);
            crate.shouldDecay = false;
            crate.minSecondsBetweenRefresh = 0f;
            crate.maxSecondsBetweenRefresh = 0f;
            LockCrateEntity(crate);
            return backup;
        }

        private static void LockCrateEntity(HackableLockedCrate crate)
        {
            crate.CancelInvoke(crate.HackProgress);
            crate.isLootable = false;
            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(HackableLockedCrate.Flag_Hacking, false);
                flags.Set(HackableLockedCrate.Flag_FullyHacked, false);
            }
        }

        private static void UnlockCrateEntity(HackableLockedCrate crate)
        {
            crate.CancelInvoke(crate.HackProgress);
            crate.isLootable = true;
            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(HackableLockedCrate.Flag_Hacking, false);
                flags.Set(HackableLockedCrate.Flag_FullyHacked, true);
            }
        }

        private static void RestoreMainCrateTimersOnly(HackableLockedCrate crate, NativeCrateBackup backup)
        {
            if (crate == null || crate.IsDestroyed || backup == null) return;
            crate.shouldDecay = backup.ShouldDecay;
            crate.minSecondsBetweenRefresh = backup.MinRefresh;
            crate.maxSecondsBetweenRefresh = backup.MaxRefresh;
            crate.RefreshDecay();
            if (backup.ShouldRefresh && StartLootTimerMethod != null)
            {
                StartLootTimerMethod.Invoke(crate, new object[] { (float?)backup.RefreshRemaining });
            }
        }

        private static void RestoreMainCrateFull(HackableLockedCrate crate, NativeCrateBackup backup)
        {
            if (crate == null || crate.IsDestroyed || backup == null) return;
            RestoreMainCrateTimersOnly(crate, backup);
            crate.isLootable = backup.WasLootable;
            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(HackableLockedCrate.Flag_Hacking, backup.WasHacking);
                flags.Set(HackableLockedCrate.Flag_FullyHacked, backup.WasHacked);
            }
        }

        private bool AnyFixedMemberInZone(ActiveRun run)
        {
            foreach (ulong id in run.Members)
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (p != null && p.IsConnected && !p.IsDead() && IsInsideSite(run.Site, p.transform.position))
                {
                    return true;
                }
            }
            return false;
        }

        private ActiveRun FindPlayerRun(ulong userId)
        {
            foreach (ActiveRun run in runsBySite.Values)
            {
                if (run.Members.Contains(userId)) return run;
            }
            return null;
        }

        private int CountReservedNpcs()
        {
            int total = 0;
            foreach (ActiveRun run in runsBySite.Values) total += run.TotalExpectedNpcs;
            foreach (RetainedRun ret in retainedBySite.Values) total += ret.LivingNpcs.Count;
            return total;
        }

        private int CountLivingEventNpcs()
        {
            int total = 0;
            foreach (ActiveRun run in runsBySite.Values) total += run.LivingNpcs.Count;
            foreach (RetainedRun ret in retainedBySite.Values) total += ret.LivingNpcs.Count;
            return total;
        }

        private HashSet<ulong> GetCurrentTeam(ulong ownerId)
        {
            if (EventCore != null && EventCore.IsLoaded
                && EventCore.Call("GetCurrentTeamMembers", ownerId) is HashSet<ulong> set)
            {
                return set;
            }
            var fallback = new HashSet<ulong> { ownerId };
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            if (team?.members != null)
            {
                foreach (ulong id in team.members) fallback.Add(id);
            }
            return fallback;
        }

        private static bool HasMainFreeSlot(BasePlayer player)
        {
            if (player?.inventory == null) return false;
            ItemContainer main = player.inventory.containerMain;
            ItemContainer belt = player.inventory.containerBelt;
            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
            return (main != null && main.itemList.Count < main.capacity)
                || (belt != null && belt.itemList.Count < belt.capacity)
                || (wearBackpack != null && wearBackpack.itemList.Count < wearBackpack.capacity);
        }

        private bool TryGiveCardToPlayer(BasePlayer player, Item card)
        {
            if (player?.inventory == null || card == null) return false;
            int itemId = card.info?.itemid ?? 0;
            int amt = card.amount;
            // Keep the shop's exact item name intact and localize only the banner.
            string name = skinToTier.TryGetValue(card.skin, out string key)
                ? Msg(player, "CardBanner", TierLabel(player, key))
                : card.name ?? string.Empty;

            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
            bool stored = card.MoveToContainer(player.inventory.containerMain, -1, false)
                || card.MoveToContainer(player.inventory.containerBelt, -1, false)
                || (wearBackpack != null && card.MoveToContainer(wearBackpack, -1, false));

            if (stored && itemId != 0 && player.IsConnected)
            {
                player.Command("note.inv", itemId, amt, name, (int)BaseEntity.GiveItemReason.PickedUp);
            }
            return stored;
        }

        private void Notice(BasePlayer player, string message)
        {
            if (player == null || !player.IsConnected) return;
            float now = Time.realtimeSinceStartup;
            if (noticeCooldown.TryGetValue(player.userID, out float last) && now - last < 3f) return;
            noticeCooldown[player.userID] = now;
            SendReply(player, message);
        }

        private static string TierEnglishName(string tierKey)
        {
            switch (tierKey)
            {
                case "easy": return "Easy";
                case "medium": return "Medium";
                case "hard": return "Hard";
                case "elite": return "Elite";
                default: return tierKey ?? string.Empty;
            }
        }

        private static string TierChineseName(string tierKey)
        {
            switch (tierKey)
            {
                case "easy": return "简单";
                case "medium": return "中等";
                case "hard": return "困难";
                case "elite": return "精英";
                default: return tierKey ?? string.Empty;
            }
        }

        private static string FormatClock(float seconds)
        {
            int s = Math.Max(0, Mathf.CeilToInt(seconds));
            return $"{s / 60:00}:{s % 60:00}";
        }

        #endregion
    }
}
