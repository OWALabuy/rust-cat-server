using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using Rust.Ai.Gen2;
using Rust.Ai.Gen2.Nav;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("CatRaidMe", "OWALabuy", "2.0.0")]
    [Description("20 Minutes Till Eviction — Roguelike PVE base-raid tower defense with 5 build archetypes, 8 synergies, fortification support, corpse-to-bag aggregation, AI director, and 4-stage bosses.")]
    public class CatRaidMe : RustPlugin
    {
        private const string EventTag = "CatRaidMe";
        private const string PermUse = "catraidme.use";
        private const string PermAdmin = "catraidme.admin";
        private const string DataFileName = "CatRaidMe";
        private const string HudName = "CatRaidMe.Hud";
        private const string ModalName = "CatRaidMe.Modal";

        private const string FlareShortname = "flare";
        private const string NormalScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
        private const string HeavyScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
        private const string SatchelPrefab = "assets/prefabs/weapons/satchelcharge/explosive.satchel.deployed.prefab";
        private const string C4Prefab = "assets/prefabs/tools/c4/explosive.timed.deployed.prefab";
        private const string RocketPrefab = "assets/prefabs/ammo/rocket/rocket_basic.prefab";
        private const string SmokeGrenadePrefab = "assets/prefabs/tools/smoke grenade/grenade.smoke.deployed.prefab";
        private const string HackableCratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
        private const string LootBagPrefab = "assets/prefabs/misc/item drop/item_drop_backpack.prefab";
        private const string LandminePrefab = "assets/prefabs/deployable/landmine/landmine.prefab";
        private const string ChickenPrefab = "assets/rust.ai/agents/chicken/chicken.prefab";
        private const string BullPrefab = "assets/rust.ai/agents/bull/bull.prefab";
        private const string PantherPrefab = "assets/rust.ai/agents/panther/panther.prefab";
        private const string HeliPrefab = "assets/prefabs/npc/patrol helicopter/patrolhelicopter.prefab";

        private const string FxRocketLaunch = "assets/prefabs/weapons/rocketlauncher/effects/rocket_launch.prefab";
        private const string FxExplosion = "assets/prefabs/npc/patrol helicopter/effects/rocket_fireball_explosion.prefab";
        private const string FxGasExplosion = "assets/bundled/prefabs/fx/gas_explosion_small.prefab";
        private const string FxShock = "assets/prefabs/locks/keypad/effects/lock.code.shock.prefab";
        private const string FxFire = "assets/content/effects/fire/fire arrow flame.prefab";
        private const string FxImpact = "assets/bundled/prefabs/fx/impacts/blunt/concrete/concrete1.prefab";

        // Gruvbox After Dark palette (unified server CUI standard, zero blur material)
        private const string UiOverlay = "0.055 0.059 0.063 0.72";
        private const string UiBgOuter = "0.114 0.125 0.129 0.98";
        private const string UiBgPanel = "0.090 0.094 0.098 0.96";
        private const string UiBgCard = "0.137 0.141 0.145 0.98";
        private const string UiBorder = "0.314 0.286 0.271 0.94";
        private const string UiAccentRed = "0.800 0.141 0.114 0.96";
        private const string UiAccentAmber = "0.843 0.600 0.129 0.96";
        private const string UiAccentGreen = "0.596 0.592 0.102 0.96";
        private const string UiAccentBlue = "0.271 0.522 0.533 0.96";
        private const string UiAccentPurple = "0.694 0.384 0.525 0.96";
        private const string UiAccentGold = "0.980 0.741 0.184 0.98";
        private const string UiBtnDark = "0.200 0.188 0.176 0.96";
        private const string UiTextPrimary = "0.922 0.859 0.698 1.0";
        private const string UiTextMuted = "0.659 0.600 0.518 1.0";

        private static readonly FieldInfo FsmFleeHpField =
            typeof(BasicAnimalFsm).GetField("fleeBelowHealthFraction", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FsmFleeShotField =
            typeof(BasicAnimalFsm).GetField("fleeWhenShot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FsmChaseGiveUpField =
            typeof(BasicAnimalFsm).GetField("chaseGiveUpSeconds", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo HeliLastPosField =
            typeof(PatrolHelicopterAI).GetField("lastPosition", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo HeliLastDirField =
            typeof(PatrolHelicopterAI).GetField("lastMoveDirection", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo HeliPushField =
            typeof(PatrolHelicopterAI).GetField("pushVec", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo HeliSpawnTimeField =
            typeof(PatrolHelicopterAI).GetField("spawnTime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo HeliTargetSetField =
            typeof(PatrolHelicopterAI).GetField("_targetSet", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo HeliClearTargetsMethod =
            typeof(PatrolHelicopterAI).GetMethod("ClearTargets", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PluginReference] private Plugin EventCore;
        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin ZaoPills;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin CatBuildSites;

        private PluginConfig config;
        private StoreData store;
        private bool configLoadFailed;
        private bool dataLoadFailed;
        private bool dirty;
        private bool unloading;

        private readonly Dictionary<string, TierConfig> tiersByKey = new Dictionary<string, TierConfig>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, TierConfig> tiersBySkin = new Dictionary<ulong, TierConfig>();
        private readonly Dictionary<string, CardDefinition> cardsById = new Dictionary<string, CardDefinition>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Vector3> monumentPositions = new List<Vector3>();

        private readonly Dictionary<string, RaidSession> activeSessions = new Dictionary<string, RaidSession>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, RaidSession> tcToSession = new Dictionary<ulong, RaidSession>();
        private readonly Dictionary<ulong, RaidSession> raiderToSession = new Dictionary<ulong, RaidSession>();
        private readonly Dictionary<ulong, RaidSession> summonToSession = new Dictionary<ulong, RaidSession>();
        private readonly Dictionary<ulong, RaidSession> explosiveToSession = new Dictionary<ulong, RaidSession>();
        private readonly HashSet<ulong> friendlyRocketIds = new HashSet<ulong>();
        private readonly Dictionary<ulong, RaidSession> heliToSession = new Dictionary<ulong, RaidSession>();
        private readonly Dictionary<ulong, RaidSession> tempMineToSession = new Dictionary<ulong, RaidSession>();
        private readonly Dictionary<ulong, RewardCrateRecord> rewardCrates = new Dictionary<ulong, RewardCrateRecord>();
        private readonly Dictionary<ulong, LootBagRecord> globalLootBags = new Dictionary<ulong, LootBagRecord>();
        private readonly List<GraceSession> graceSessions = new List<GraceSession>();
        private readonly HashSet<ulong> queuedFlareEntities = new HashSet<ulong>();
        private readonly HashSet<ulong> hudPlayers = new HashSet<ulong>();
        private readonly HashSet<ulong> modalPlayers = new HashSet<ulong>();

        // Synchronous OnTimedExplosiveExplode scope (main thread only, prevents dead-planter C4 / turret-rocket misattribution)
        private int detonatingFrame = -1;
        private RaidSession detonatingSession;
        private GraceSession detonatingGrace;
        private bool detonatingIsFriendlyRocket;
        private Vector3 detonatingPos;

        // Re-entrancy guard for synthetic roguelike AoE/DoT/thorns damage
        private bool applyingSyntheticDamage;

        private readonly Collider[] overlapBuffer = new Collider[64];
        private readonly RaycastHit[] rayBuffer = new RaycastHit[32];

        private Timer mainTickTimer;
        private Timer rocketPipeTimer;
        private Timer saveTimer;
        private int layerMaskWorld;
        private int layerMaskWorldTerrain;
        private int layerMaskStructure;
        private int layerMaskStructureWorld;

        #region Configuration

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public bool AllowShopPurchase = true;
            public int MaxConcurrentRaids = 2;
            public float PrepCountdownSeconds = 30f;
            public float WaveBreatherSeconds = 11f;
            public float DecisionTimeoutSeconds = 25f;
            public float GlobalExplosiveStaggerSeconds = 0.6f;
            public float RocketeerPlayerTargetChance = 0.35f;
            public float DefenderMaxDistanceMeters = 110f;
            public float DefenderAbsentFailSeconds = 90f;
            public float TcCooldownSeconds = 1800f;
            public float PlayerCooldownSeconds = 120f;
            public float RewardCrateProtectSeconds = 1200f;
            public float RewardCrateDespawnSeconds = 1200f;
            public float SpilledLootProtectSeconds = 1200f;
            public bool BlockBuildDuringCombat = true;
            public bool BlockUpgradeDuringCombat = true;
            public bool BlockRemoverDuringCombat = true;
            public float SaveIntervalSeconds = 120f;
            public BudgetConfig Budget = new BudgetConfig();
            public RoguelikeConfig Roguelike = new RoguelikeConfig();
            public MarkerConfig Marker = new MarkerConfig();
            public ValidationConfig Validation = new ValidationConfig();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<TierConfig> Tiers = DefaultTiers();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, DropSourceConfig> EventDropSources = DefaultDropSources();
        }

        private sealed class BudgetConfig
        {
            public int MaxAliveRaiders = 10;
            public int MaxAliveSummons = 12;
            public int MaxLiveRockets = 10;
            public float RocketSalvoStaggerSeconds = 0.12f;
            public int MaxActiveFireBalls = 6;
            public float CorpseToBagSeconds = 10f;
            public float LootBagAggregateRadiusMeters = 20f;
            public int LootBagSlots = 36;
            public int MaxLootBagsPerSession = 6;
            public float LootBagDespawnSeconds = 1200f;
            public float GunSplashIcdSeconds = 0.15f;
            public float ChainLightningIcdSeconds = 0.20f;
            public float ThornsIcdSeconds = 0.50f;
            public float ReloadEmpCooldownSeconds = 4.0f;
            public float HammerShockCooldownSeconds = 1.5f;
        }

        private sealed class RoguelikeConfig
        {
            public int StartingFreeRerolls = 1;
            public int BossBonusFreeRerolls = 1;
            public double RerollCostCoins = 15.0;
            public float SkipRepairPercent = 0.15f;
            public double KfcV50CostCoins = 50.0;
            public bool EnableThursdayAutoKfcBuff = true;
            public int MaxStackPerBaseCard = 2;
            public float FortificationScanPaddingMeters = 16f;
            public int TempPddMinesMax = 6;
            public float MineRegenSeconds = 8f;
            public float DirectorTurretShareThreshold = 0.45f;
            public float DirectorTrapShareThreshold = 0.45f;
            public float DirectorGunShareThreshold = 0.65f;
            public float DirectorSummonShareThreshold = 0.40f;
            public float GreedMultWave5 = 0.45f;
            public float GreedMultWave10 = 1.15f;
            public float GreedMultWave15 = 2.10f;
            public float GreedMultWave20 = 3.50f;
            public float GreedMultEndlessPer5 = 1.20f;
            public bool EnableWave20EscortHeli = true;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<float> MultiplayerScaleTable = new List<float> { 1.0f, 1.35f, 1.65f, 1.95f };
        }

        private sealed class MarkerConfig
        {
            public bool Enabled = true;
            public float MetersPerRadiusUnit = 150f;
            public float PaddingMeters = 24f;
            public float MinRadius = 0.25f;
            public float MaxRadius = 0.55f;
            public string ColorHex = "#CC241D";
            public float Alpha = 0.30f;
            public string OutlineHex = "#000000";
            public bool ShowRewardCrateMarker = true;
        }

        private sealed class ValidationConfig
        {
            public int MinFoundations = 4;
            public int MaxFoundations = 250;
            public float MaxBelowTerrainMeters = 1.5f;
            public float MaxAboveTerrainMeters = 4.5f;
            public float SkyClearanceMeters = 25f;
            public float MaxWaterDepthMeters = 1.0f;
            public float MaxFoundationSlopeDegrees = 42f;
            public float MinMonumentDistanceMeters = 45f;
            public float BuildSitePaddingMeters = 24f;
            public float MinSpawnDistanceMeters = 28f;
            public float MaxSpawnDistanceMeters = 62f;
            public int MinSpawnPoints = 3;
            public float MaxSpawnSlopeDegrees = 38f;
        }

        private sealed class TierConfig
        {
            public string Key = "t1";
            public ulong SkinId = 78802410301UL;
            public string NameZh = "T1 入门演习";
            public string NameEn = "T1 Entry Drill";
            public string NameRu = "T1 Вводный штурм";
            public string FlareNameZh = "RaidMe 抄家信号弹 [T1]";
            public string FlareNameEn = "RaidMe Flare [T1]";
            public string FlareNameRu = "Сигнальная шашка RaidMe [T1]";
            public int MaxWaves = 10;
            public bool AllowEndless = false;
            public string NextTierKey = "t2";
            public float BonusSameTierChance = 0f;
            public string BonusExtraTierKey = "";
            public float BonusExtraTierChance = 0f;
            public float WaveTimeoutSeconds = 180f;
            public float BaseRaiderHp = 150f;
            public float EndRaiderHp = 450f;
            public float EndlessHpFactorPer5 = 1.65f;
            public int BaseWaveQuota = 12;
            public int EndWaveQuota = 24;
            public string BreacherExplosive = "satchel";
            public float ExplosiveFuseSeconds = 8.5f;
            public float SatchelDudChance = 0.05f;
            public float ExplosiveDamageScale = 0.90f;
            public float RocketDamageScale = 0.85f;
            public float C4CooldownSeconds = 8.5f;
            public float RocketCooldownSeconds = 8.5f;
            public float RocketSpeed = 36f;
            public float BreacherStuckFallbackSeconds = 6f;
            public double BaseCatCoins = 600;
            public double BaseXp = 400;
            public float EscortHeliHp = 6000f;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<float> BossHpByStage = new List<float> { 1800f, 4200f, 8000f, 15000f };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> AssaultWeapons = new List<string> { "smg.thompson", "smg.mp5", "rifle.semiauto" };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> HeavyWeapons = new List<string> { "shotgun.spas12", "rifle.lr300" };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<LootEntryConfig> GuaranteedLoot = new List<LootEntryConfig>();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<LootEntryConfig> BonusLootPool = new List<LootEntryConfig>();

            public int BonusLootRolls = 3;
        }

        private sealed class LootEntryConfig
        {
            public string Kind = "vanilla";
            public string Id = "metal.refined";
            public int MinAmount = 1;
            public int MaxAmount = 1;
            public float Chance = 1.0f;
            public int Weight = 10;
        }

        private sealed class DropSourceConfig
        {
            public bool Enabled = true;
            public string TierKey = "t1";
            public float Chance = 0.10f;
        }

        private static List<TierConfig> DefaultTiers()
        {
            return new List<TierConfig>
            {
                new TierConfig
                {
                    Key = "t1",
                    SkinId = 78802410301UL,
                    NameZh = "T1 入门演习",
                    NameEn = "T1 Entry Drill",
                    NameRu = "T1 Вводный штурм",
                    FlareNameZh = "RaidMe 抄家信号弹 [T1]",
                    FlareNameEn = "RaidMe Flare [T1]",
                    FlareNameRu = "Сигнальная шашка RaidMe [T1]",
                    MaxWaves = 10,
                    AllowEndless = false,
                    NextTierKey = "t2",
                    WaveTimeoutSeconds = 180f,
                    BaseRaiderHp = 150f,
                    EndRaiderHp = 450f,
                    BaseWaveQuota = 12,
                    EndWaveQuota = 22,
                    BreacherExplosive = "satchel",
                    ExplosiveFuseSeconds = 8.5f,
                    SatchelDudChance = 0.05f,
                    ExplosiveDamageScale = 0.90f,
                    RocketDamageScale = 0.85f,
                    C4CooldownSeconds = 8.5f,
                    RocketCooldownSeconds = 9.0f,
                    RocketSpeed = 36f,
                    BreacherStuckFallbackSeconds = 6f,
                    BaseCatCoins = 600,
                    BaseXp = 450,
                    BossHpByStage = new List<float> { 1800f, 4200f, 8000f, 15000f },
                    AssaultWeapons = new List<string> { "smg.thompson", "smg.mp5", "rifle.semiauto" },
                    HeavyWeapons = new List<string> { "shotgun.spas12", "rifle.lr300" },
                    GuaranteedLoot = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "metal.refined", MinAmount = 50, MaxAmount = 80, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "explosive.satchel", MinAmount = 4, MaxAmount = 6, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q2", MinAmount = 12, MaxAmount = 18, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q3", MinAmount = 6, MaxAmount = 10, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_algae", MinAmount = 4, MaxAmount = 6, Chance = 0.90f }
                    },
                    BonusLootPool = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.lr300", MinAmount = 1, MaxAmount = 1, Weight = 20 },
                        new LootEntryConfig { Kind = "vanilla", Id = "smg.mp5", MinAmount = 1, MaxAmount = 1, Weight = 22 },
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.bolt", MinAmount = 1, MaxAmount = 1, Weight = 15 },
                        new LootEntryConfig { Kind = "vanilla", Id = "ammo.rifle.explosive", MinAmount = 60, MaxAmount = 100, Weight = 22 },
                        new LootEntryConfig { Kind = "vanilla", Id = "techparts", MinAmount = 8, MaxAmount = 14, Weight = 24 },
                        new LootEntryConfig { Kind = "zaopills", Id = "adrenaline.q2", MinAmount = 1, MaxAmount = 2, Weight = 18 },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_mid.q3", MinAmount = 1, MaxAmount = 2, Weight = 16 }
                    },
                    BonusLootRolls = 3
                },
                new TierConfig
                {
                    Key = "t2",
                    SkinId = 78802410302UL,
                    NameZh = "T2 进阶演习",
                    NameEn = "T2 Escalation",
                    NameRu = "T2 Усиленный штурм",
                    FlareNameZh = "RaidMe 抄家信号弹 [T2]",
                    FlareNameEn = "RaidMe Flare [T2]",
                    FlareNameRu = "Сигнальная шашка RaidMe [T2]",
                    MaxWaves = 15,
                    AllowEndless = false,
                    NextTierKey = "t3",
                    WaveTimeoutSeconds = 200f,
                    BaseRaiderHp = 320f,
                    EndRaiderHp = 1300f,
                    BaseWaveQuota = 14,
                    EndWaveQuota = 26,
                    BreacherExplosive = "c4",
                    ExplosiveFuseSeconds = 9.5f,
                    ExplosiveDamageScale = 0.90f,
                    RocketDamageScale = 0.95f,
                    C4CooldownSeconds = 8.5f,
                    RocketCooldownSeconds = 7.5f,
                    RocketSpeed = 38f,
                    BreacherStuckFallbackSeconds = 6f,
                    BaseCatCoins = 1500,
                    BaseXp = 900,
                    BossHpByStage = new List<float> { 3500f, 8500f, 16000f, 30000f },
                    AssaultWeapons = new List<string> { "smg.mp5", "rifle.lr300", "rifle.ak" },
                    HeavyWeapons = new List<string> { "rifle.ak", "lmg.m249" },
                    GuaranteedLoot = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "lmg.m249", MinAmount = 1, MaxAmount = 1, Chance = 0.60f },
                        new LootEntryConfig { Kind = "vanilla", Id = "metal.refined", MinAmount = 90, MaxAmount = 140, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "explosive.timed", MinAmount = 2, MaxAmount = 4, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "ammo.rocket.basic", MinAmount = 4, MaxAmount = 6, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q3", MinAmount = 12, MaxAmount = 18, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_algae", MinAmount = 8, MaxAmount = 12, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "neural_catalyst", MinAmount = 2, MaxAmount = 4, Chance = 0.95f }
                    },
                    BonusLootPool = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.ak", MinAmount = 1, MaxAmount = 1, Weight = 22 },
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.lr300", MinAmount = 1, MaxAmount = 1, Weight = 22 },
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.l96", MinAmount = 1, MaxAmount = 1, Weight = 14 },
                        new LootEntryConfig { Kind = "vanilla", Id = "autoturret", MinAmount = 1, MaxAmount = 2, Weight = 18 },
                        new LootEntryConfig { Kind = "zaopills", Id = "adrenaline.q3", MinAmount = 1, MaxAmount = 2, Weight = 18 },
                        new LootEntryConfig { Kind = "zaopills", Id = "half_step.q3", MinAmount = 1, MaxAmount = 2, Weight = 16 },
                        new LootEntryConfig { Kind = "zaopills", Id = "heart_rescue.q3", MinAmount = 1, MaxAmount = 1, Weight = 14 }
                    },
                    BonusLootRolls = 4
                },
                new TierConfig
                {
                    Key = "t3",
                    SkinId = 78802410303UL,
                    NameZh = "T3 满贯攻防",
                    NameEn = "T3 Full Siege",
                    NameRu = "T3 Полная осада",
                    FlareNameZh = "RaidMe 抄家信号弹 [T3]",
                    FlareNameEn = "RaidMe Flare [T3]",
                    FlareNameRu = "Сигнальная шашка RaidMe [T3]",
                    MaxWaves = 20,
                    AllowEndless = false,
                    NextTierKey = "t4",
                    WaveTimeoutSeconds = 220f,
                    BaseRaiderHp = 650f,
                    EndRaiderHp = 3800f,
                    BaseWaveQuota = 16,
                    EndWaveQuota = 30,
                    BreacherExplosive = "c4",
                    ExplosiveFuseSeconds = 9.0f,
                    ExplosiveDamageScale = 1.05f,
                    RocketDamageScale = 1.05f,
                    C4CooldownSeconds = 7.5f,
                    RocketCooldownSeconds = 6.5f,
                    RocketSpeed = 40f,
                    BreacherStuckFallbackSeconds = 5.5f,
                    BaseCatCoins = 3500,
                    BaseXp = 1800,
                    EscortHeliHp = 8000f,
                    BossHpByStage = new List<float> { 8000f, 20000f, 42000f, 75000f },
                    AssaultWeapons = new List<string> { "rifle.lr300", "rifle.ak" },
                    HeavyWeapons = new List<string> { "rifle.ak", "lmg.m249" },
                    GuaranteedLoot = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "lmg.m249", MinAmount = 1, MaxAmount = 2, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "metal.refined", MinAmount = 160, MaxAmount = 240, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "explosive.timed", MinAmount = 3, MaxAmount = 5, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "ammo.rocket.basic", MinAmount = 6, MaxAmount = 10, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q4", MinAmount = 10, MaxAmount = 14, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_algae", MinAmount = 12, MaxAmount = 18, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "neural_catalyst", MinAmount = 4, MaxAmount = 6, Chance = 1.0f }
                    },
                    BonusLootPool = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.l96", MinAmount = 1, MaxAmount = 1, Weight = 18 },
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.ak", MinAmount = 1, MaxAmount = 2, Weight = 20 },
                        new LootEntryConfig { Kind = "vanilla", Id = "autoturret", MinAmount = 2, MaxAmount = 3, Weight = 16 },
                        new LootEntryConfig { Kind = "zaopills", Id = "adrenaline.q4", MinAmount = 1, MaxAmount = 2, Weight = 18 },
                        new LootEntryConfig { Kind = "zaopills", Id = "half_step.q4", MinAmount = 1, MaxAmount = 2, Weight = 18 },
                        new LootEntryConfig { Kind = "zaopills", Id = "heart_rescue.q4", MinAmount = 1, MaxAmount = 1, Weight = 14 },
                        new LootEntryConfig { Kind = "zaopills", Id = "strong_heart", MinAmount = 1, MaxAmount = 2, Weight = 14 }
                    },
                    BonusLootRolls = 5
                },
                new TierConfig
                {
                    Key = "t4",
                    SkinId = 78802410304UL,
                    NameZh = "T4 钉子户无尽",
                    NameEn = "T4 Holdout Endless",
                    NameRu = "T4 Бесконечный снос",
                    FlareNameZh = "RaidMe 抄家信号弹 [T4]",
                    FlareNameEn = "RaidMe Flare [T4]",
                    FlareNameRu = "Сигнальная шашка RaidMe [T4]",
                    MaxWaves = 20,
                    AllowEndless = true,
                    NextTierKey = "",
                    BonusSameTierChance = 0.25f,
                    BonusExtraTierKey = "t3",
                    BonusExtraTierChance = 0.45f,
                    WaveTimeoutSeconds = 240f,
                    BaseRaiderHp = 1500f,
                    EndRaiderHp = 12000f,
                    EndlessHpFactorPer5 = 1.65f,
                    BaseWaveQuota = 18,
                    EndWaveQuota = 34,
                    BreacherExplosive = "c4",
                    ExplosiveFuseSeconds = 8.5f,
                    ExplosiveDamageScale = 1.20f,
                    RocketDamageScale = 1.20f,
                    C4CooldownSeconds = 7.0f,
                    RocketCooldownSeconds = 5.5f,
                    RocketSpeed = 42f,
                    BreacherStuckFallbackSeconds = 5.5f,
                    BaseCatCoins = 5000,
                    BaseXp = 3500,
                    EscortHeliHp = 15000f,
                    BossHpByStage = new List<float> { 22000f, 60000f, 140000f, 260000f },
                    AssaultWeapons = new List<string> { "rifle.ak", "rifle.lr300" },
                    HeavyWeapons = new List<string> { "lmg.m249", "rifle.ak" },
                    GuaranteedLoot = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "lmg.m249", MinAmount = 2, MaxAmount = 3, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "metal.refined", MinAmount = 260, MaxAmount = 380, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "explosive.timed", MinAmount = 5, MaxAmount = 7, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "ammo.rocket.basic", MinAmount = 10, MaxAmount = 14, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q4", MinAmount = 18, MaxAmount = 26, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_algae", MinAmount = 18, MaxAmount = 26, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "neural_catalyst", MinAmount = 6, MaxAmount = 10, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "strong_heart", MinAmount = 1, MaxAmount = 2, Chance = 1.0f }
                    },
                    BonusLootPool = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.l96", MinAmount = 1, MaxAmount = 2, Weight = 20 },
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.ak", MinAmount = 2, MaxAmount = 2, Weight = 18 },
                        new LootEntryConfig { Kind = "zaopills", Id = "adrenaline.q4", MinAmount = 2, MaxAmount = 3, Weight = 20 },
                        new LootEntryConfig { Kind = "zaopills", Id = "half_step.q4", MinAmount = 2, MaxAmount = 3, Weight = 20 },
                        new LootEntryConfig { Kind = "zaopills", Id = "heart_rescue.q4", MinAmount = 1, MaxAmount = 2, Weight = 16 },
                        new LootEntryConfig { Kind = "zaopills", Id = "prozac.q4", MinAmount = 2, MaxAmount = 3, Weight = 16 },
                        new LootEntryConfig { Kind = "zaopills", Id = "overtime_brew", MinAmount = 2, MaxAmount = 3, Weight = 16 }
                    },
                    BonusLootRolls = 6
                }
            };
        }

        private static Dictionary<string, DropSourceConfig> DefaultDropSources()
        {
            return new Dictionary<string, DropSourceConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["monument_beast.t2"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.14f },
                ["roaming_boss"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.20f },
                ["dome"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.22f },
                ["convoy.normal"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.14f },
                ["convoy.elite"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.20f },
                ["convoy.heavy"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.16f },
                ["convoy.hell"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.24f },
                ["train.normal"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.14f },
                ["train.elite"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.20f },
                ["train.heavy"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.16f },
                ["train.hell"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.24f },
                ["raid.easy"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.08f },
                ["raid.normal"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.14f },
                ["raid.hard"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.22f },
                ["raid.expert"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.16f },
                ["raid.nightmare"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.25f },
                ["raid.public.normal"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.06f },
                ["raid.public.hard"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.12f },
                ["raid.public.expert"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.18f },
                ["raid.public.nightmare"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.15f },
                ["oilrig.hard"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.18f },
                ["oilrig.elite"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.18f },
                ["animal_boss"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.20f }
            };
        }

        protected override void LoadDefaultConfig()
        {
            config = new PluginConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            configLoadFailed = false;
            try
            {
                config = Config.ReadObject<PluginConfig>();
                if (config == null)
                {
                    configLoadFailed = true;
                    config = new PluginConfig();
                    PrintError("CatRaidMe config deserialized to null; using in-memory defaults without overwriting disk config.");
                    return;
                }
                if (config.Budget == null) config.Budget = new BudgetConfig();
                if (config.Roguelike == null) config.Roguelike = new RoguelikeConfig();
                if (config.Marker == null) config.Marker = new MarkerConfig();
                if (config.Validation == null) config.Validation = new ValidationConfig();
                if (config.Tiers == null || config.Tiers.Count == 0) config.Tiers = DefaultTiers();
                if (config.EventDropSources == null) config.EventDropSources = DefaultDropSources();
                SaveConfig();
            }
            catch (Exception ex)
            {
                configLoadFailed = true;
                config = new PluginConfig();
                PrintError("Invalid CatRaidMe config; using in-memory defaults without overwriting disk config: " + ex.Message);
            }
        }

        protected override void SaveConfig()
        {
            if (configLoadFailed) return;
            Config.WriteObject(config, true);
        }

        #endregion

        #region Persistence (Three-State Save Lock + Endless Leaderboard)

        private sealed class LeaderboardEntry
        {
            public ulong SteamId;
            public string PlayerName = string.Empty;
            public string TierKey = "t4";
            public int BestWave;
            public long RecordedUnix;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<ulong, long> TcCooldownUntil = new Dictionary<ulong, long>();
            public Dictionary<ulong, long> PlayerCooldownUntil = new Dictionary<ulong, long>();
            public Dictionary<ulong, List<string>> PendingRefunds = new Dictionary<ulong, List<string>>();
            public List<LeaderboardEntry> EndlessLeaderboard = new List<LeaderboardEntry>();
        }

        private void LoadDataStore()
        {
            dataLoadFailed = false;
            if (!Interface.Oxide.DataFileSystem.ExistsDatafile(DataFileName))
            {
                store = CreateFreshStore();
                dirty = true;
                SaveDataStore();
                return;
            }

            try
            {
                store = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(DataFileName);
                if (store == null)
                {
                    dataLoadFailed = true;
                    PrintError("CatRaidMe data file exists but deserialized to null; write-back locked to protect original save.");
                    return;
                }
            }
            catch (Exception ex)
            {
                dataLoadFailed = true;
                PrintError("Failed reading existing CatRaidMe data; write-back locked to protect original save: " + ex.Message);
                return;
            }

            if (store.TcCooldownUntil == null) store.TcCooldownUntil = new Dictionary<ulong, long>();
            if (store.PlayerCooldownUntil == null) store.PlayerCooldownUntil = new Dictionary<ulong, long>();
            if (store.PendingRefunds == null) store.PendingRefunds = new Dictionary<ulong, List<string>>();
            if (store.EndlessLeaderboard == null) store.EndlessLeaderboard = new List<LeaderboardEntry>();

            string wipeId = SaveRestore.WipeId ?? string.Empty;
            if (!string.Equals(store.WipeId, wipeId, StringComparison.Ordinal) ||
                store.Seed != World.Seed || store.WorldSize != World.Size)
            {
                store = CreateFreshStore();
                dirty = true;
                SaveDataStore();
                return;
            }

            PruneExpiredCooldowns();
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

        private void PruneExpiredCooldowns()
        {
            if (store == null) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var expiredTcs = new List<ulong>();
            foreach (KeyValuePair<ulong, long> kv in store.TcCooldownUntil)
            {
                if (kv.Value <= now) expiredTcs.Add(kv.Key);
            }
            for (int i = 0; i < expiredTcs.Count; i++)
            {
                store.TcCooldownUntil.Remove(expiredTcs[i]);
                dirty = true;
            }

            var expiredPlayers = new List<ulong>();
            foreach (KeyValuePair<ulong, long> kv in store.PlayerCooldownUntil)
            {
                if (kv.Value <= now) expiredPlayers.Add(kv.Key);
            }
            for (int i = 0; i < expiredPlayers.Count; i++)
            {
                store.PlayerCooldownUntil.Remove(expiredPlayers[i]);
                dirty = true;
            }
        }

        private void SaveDataStore()
        {
            if (dataLoadFailed || store == null || !dirty) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(DataFileName, store);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed saving CatRaidMe data (will retry): " + ex.Message);
            }
        }

        private void RecordEndlessScore(ulong steamId, string playerName, string tierKey, int clearedWave)
        {
            if (dataLoadFailed || store == null || !steamId.IsSteamId() || clearedWave <= 0) return;
            LeaderboardEntry existing = null;
            for (int i = 0; i < store.EndlessLeaderboard.Count; i++)
            {
                if (store.EndlessLeaderboard[i].SteamId == steamId &&
                    string.Equals(store.EndlessLeaderboard[i].TierKey, tierKey, StringComparison.OrdinalIgnoreCase))
                {
                    existing = store.EndlessLeaderboard[i];
                    break;
                }
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (existing != null)
            {
                if (clearedWave > existing.BestWave)
                {
                    existing.BestWave = clearedWave;
                    existing.PlayerName = playerName;
                    existing.RecordedUnix = now;
                    dirty = true;
                }
            }
            else
            {
                store.EndlessLeaderboard.Add(new LeaderboardEntry
                {
                    SteamId = steamId,
                    PlayerName = playerName,
                    TierKey = tierKey,
                    BestWave = clearedWave,
                    RecordedUnix = now
                });
                dirty = true;
            }

            store.EndlessLeaderboard.Sort((a, b) =>
            {
                int cmp = b.BestWave.CompareTo(a.BestWave);
                return cmp != 0 ? cmp : a.RecordedUnix.CompareTo(b.RecordedUnix);
            });
            if (store.EndlessLeaderboard.Count > 20)
            {
                store.EndlessLeaderboard.RemoveRange(20, store.EndlessLeaderboard.Count - 20);
            }
        }

        private void QueueOfflineRefund(ulong userId, string tierKey)
        {
            if (dataLoadFailed || store == null || !userId.IsSteamId() || string.IsNullOrEmpty(tierKey)) return;
            if (!store.PendingRefunds.TryGetValue(userId, out List<string> list) || list == null)
            {
                list = new List<string>();
                store.PendingRefunds[userId] = list;
            }
            list.Add(tierKey);
            dirty = true;
        }

        private void FlushPendingRefunds(BasePlayer player)
        {
            if (dataLoadFailed || store == null || player == null || !player.IsConnected || player.IsNpc) return;
            if (!store.PendingRefunds.TryGetValue(player.userID, out List<string> list) || list == null || list.Count == 0) return;

            var remaining = new List<string>();
            int delivered = 0;
            for (int i = 0; i < list.Count; i++)
            {
                TierConfig tier = FindTierByKey(list[i]);
                if (tier == null) continue;
                if (GiveFlareToPlayer(player, tier, 1, allowDrop: false)) delivered++;
                else remaining.Add(tier.Key);
            }

            if (remaining.Count == 0) store.PendingRefunds.Remove(player.userID);
            else store.PendingRefunds[player.userID] = remaining;
            dirty = true;

            if (delivered > 0) SendReply(player, Msg(player, "PendingRefundDelivered", delivered));
        }

        #endregion

        #region Roguelike Card, Synergy & Affix Catalog

        private enum CardBranch
        {
            Turret,
            Gun,
            Trap,
            Wall,
            Summon,
            Synergy
        }

        private enum CardRarity
        {
            Common,
            Rare,
            Epic,
            Legendary,
            Synergy
        }

        private sealed class CardDefinition
        {
            public string Id;
            public CardBranch Branch;
            public CardRarity Rarity;
            public int TierRank; // 1..4 for core, 5 for synergy
            public bool IsPersonal; // Gun cards apply per player; base/turret/trap/wall/summon apply to base
            public string PrereqA;
            public string PrereqB;
            public string NameZh;
            public string NameEn;
            public string NameRu;
            public string DescZh;
            public string DescEn;
            public string DescRu;
        }

        private enum EnemyAffix
        {
            Haste996,
            ArmorVest,
            ScapegoatBomb,
            IncendiaryWarhead,
            SpawnShield
        }

        private enum DirectorTactic
        {
            Balanced,
            CounterTurret,
            CounterTrap,
            CounterGun,
            CounterSummon
        }

        private void BuildCardCatalog()
        {
            cardsById.Clear();
            CardDefinition[] all =
            {
                // 1. Turret Branch
                new CardDefinition
                {
                    Id = "turret_1", Branch = CardBranch.Turret, Rarity = CardRarity.Common, TierRank = 1, IsPersonal = false,
                    NameZh = "和平部授权超频", NameEn = "Peace Overclock", NameRu = "Разгон турелей",
                    DescZh = "在线炮塔伤害 +40%，命中炸出电火花",
                    DescEn = "Base turrets deal +40% dmg with shock sparks",
                    DescRu = "Урон турелей +40% с электроискрами"
                },
                new CardDefinition
                {
                    Id = "turret_2", Branch = CardBranch.Turret, Rarity = CardRarity.Rare, TierRank = 2, IsPersonal = false, PrereqA = "turret_1",
                    NameZh = "公费报销弹药", NameEn = "Tax-Funded Ammo", NameRu = "Казённые патроны",
                    DescZh = "炮塔命中 50% 概率原地返还 1 发子弹",
                    DescEn = "Turret hits have 50% chance to refund 1 bullet",
                    DescRu = "50% шанс вернуть патрон при попадании турели"
                },
                new CardDefinition
                {
                    Id = "turret_3", Branch = CardBranch.Turret, Rarity = CardRarity.Epic, TierRank = 3, IsPersonal = false, PrereqA = "turret_2",
                    NameZh = "全自动防弹亭", NameEn = "Armored Turret Pods", NameRu = "Бронеколпаки",
                    DescZh = "炮塔承伤 -45%，每击杀 1 怪为最残炮塔奶 15%",
                    DescEn = "Turrets take -45% dmg; kills heal lowest turret 15%",
                    DescRu = "Урон по турелям -45%, убийство чинит турель на 15%"
                },
                new CardDefinition
                {
                    Id = "turret_4", Branch = CardBranch.Turret, Rarity = CardRarity.Legendary, TierRank = 4, IsPersonal = false, PrereqA = "turret_3",
                    NameZh = "屋顶礼炮 · 火箭巢", NameEn = "Roof Rocket Salvo", NameRu = "Ракетные турели",
                    DescZh = "炮塔每命中 8 发错峰喷射 1 枚零友伤真火箭",
                    DescEn = "Every 8 turret hits fire a friendly-safe rocket",
                    DescRu = "Каждые 8 попаданий турель пускает ракету без урона базе"
                },

                // 2. Gun Branch (personal)
                new CardDefinition
                {
                    Id = "gun_1", Branch = CardBranch.Gun, Rarity = CardRarity.Common, TierRank = 1, IsPersonal = true,
                    NameZh = "加班特饮上头", NameEn = "Overtime Brew Rush", NameRu = "Доза сверхурочного",
                    DescZh = "你对拆迁怪伤害 +35%，击杀回 5% 血",
                    DescEn = "+35% weapon dmg vs raiders; kills heal 5% HP",
                    DescRu = "Урон по рейдерам +35%, убийство лечит 5% HP"
                },
                new CardDefinition
                {
                    Id = "gun_2", Branch = CardBranch.Gun, Rarity = CardRarity.Rare, TierRank = 2, IsPersonal = true, PrereqA = "gun_1",
                    NameZh = "狗粮枪改膛 · 高爆弹幕", NameEn = "High-Explosive Bore", NameRu = "Фугасная расточка",
                    DescZh = "枪械命中触发 4.5m 高爆溅射 + 1.5% 最大血量真伤（零伤自家）",
                    DescEn = "Shots trigger 4.5m splash + 1.5% max-HP blast (base-safe)",
                    DescRu = "Попадания бьют фугасом 4.5м + 1.5% макс. HP врага"
                },
                new CardDefinition
                {
                    Id = "gun_3", Branch = CardBranch.Gun, Rarity = CardRarity.Epic, TierRank = 3, IsPersonal = true, PrereqA = "gun_2",
                    NameZh = "换弹电磁脉冲", NameEn = "Reload EMP Pulse", NameRu = "ЭМИ при перезарядке",
                    DescZh = "换弹震晕 14m 工兵 2.5s（破盾打断贴药）+ 奶附近建筑 6%",
                    DescEn = "Reload stuns raiders in 14m for 2.5s & heals nearby walls 6%",
                    DescRu = "Перезарядка оглушает врагов (14м, 2.5с) и чинит стены на 6%"
                },
                new CardDefinition
                {
                    Id = "gun_4", Branch = CardBranch.Gun, Rarity = CardRarity.Legendary, TierRank = 4, IsPersonal = true, PrereqA = "gun_3",
                    NameZh = "高压电弧枪管", NameEn = "Arc Lightning Barrel", NameRu = "Дуговой ствол",
                    DescZh = "每第 3 发命中拉出 3 跳连锁雷电并强减速 -40%（3s）",
                    DescEn = "Every 3rd hit chains lightning to 3 raiders & slows 40%",
                    DescRu = "Каждый 3-й выстрел бьёт цепной молнией (3 цели, -40% скорости)"
                },

                // 3. Fortification & Trap Branch
                new CardDefinition
                {
                    Id = "trap_1", Branch = CardBranch.Trap, Rarity = CardRarity.Common, TierRank = 1, IsPersonal = false,
                    NameZh = "502 强力粘脚", NameEn = "502 Superglue Traps", NameRu = "Клей-ловушки 502",
                    DescZh = "全部 9 类工事/陷阱伤 x3 + 强减速 -50%（零友伤免自毁）",
                    DescEn = "All traps, spikes & barricades deal 3x dmg & slow 50%",
                    DescRu = "Урон всех ловушек и шипов x3, замедление -50%"
                },
                new CardDefinition
                {
                    Id = "trap_2", Branch = CardBranch.Trap, Rarity = CardRarity.Rare, TierRank = 2, IsPersonal = false, PrereqA = "trap_1",
                    NameZh = "拼多多包邮地雷", NameEn = "Bulk Auto-Mines", NameRu = "Самовосст. мины",
                    DescZh = "地雷/捕兽夹 8s 免费复原；门口另补最多 6 枚本局临时地雷",
                    DescEn = "Mines/beartraps reset in 8s; deploys up to 6 free temp mines",
                    DescRu = "Мины и капканы восстанавливаются за 8с (+6 временных мин)"
                },
                new CardDefinition
                {
                    Id = "trap_3", Branch = CardBranch.Trap, Rarity = CardRarity.Epic, TierRank = 3, IsPersonal = false, PrereqA = "trap_2",
                    NameZh = "含笑半步癫涂毒", NameEn = "Half-Step Venom", NameRu = "Яд «Полшага»",
                    DescZh = "踩中工事/陷阱沾毒 6s，只要移动就每秒掉 4% 最大血量",
                    DescEn = "Trapped foes take 4% max-HP/sec whenever they move (6s)",
                    DescRu = "Яд на 6с: враг теряет 4% макс. HP/с при движении"
                },
                new CardDefinition
                {
                    Id = "trap_4", Branch = CardBranch.Trap, Rarity = CardRarity.Legendary, TierRank = 4, IsPersonal = false, PrereqA = "trap_3",
                    NameZh = "深夜路边烧烤摊", NameEn = "Midnight BBQ Pit", NameRu = "Ночной мангал",
                    DescZh = "陷阱/火攻附 5s 百分比灼烧（5%/s），烧死再引爆煤气罐溅射",
                    DescEn = "Traps inflict 5%/s burn (5s); burning deaths explode",
                    DescRu = "Ожог 5% HP/с (5с); смерть от огня вызывает взрыв"
                },

                // 4. Building Thorns Branch
                new CardDefinition
                {
                    Id = "wall_1", Branch = CardBranch.Wall, Rarity = CardRarity.Common, TierRank = 1, IsPersonal = false,
                    NameZh = "钉子户抗拆条例", NameEn = "Holdout Ordinance", NameRu = "Закон о несносе",
                    DescZh = "全建筑/炮塔防爆减伤 -25%，领地柜每波自带 30% 产权护盾",
                    DescEn = "Base & turrets take -25% blast dmg; TC gains 30% wave shield",
                    DescRu = "Урон взрывов по базе -25%, шкаф получает щит 30% каждую волну"
                },
                new CardDefinition
                {
                    Id = "wall_2", Branch = CardBranch.Wall, Rarity = CardRarity.Rare, TierRank = 2, IsPersonal = false, PrereqA = "wall_1",
                    NameZh = "502 夜间抢修队", NameEn = "Night Repair Crew", NameRu = "Ночная рембригада",
                    DescZh = "每 6s 无视 30s 冷却，为最残 3 个建筑/炮塔/TC 回 8% 血",
                    DescEn = "Every 6s heals 3 lowest blocks/turrets/TC by 8% (ignores CD)",
                    DescRu = "Каждые 6с чинит 3 худших блока/турели/шкаф на 8%"
                },
                new CardDefinition
                {
                    Id = "wall_3", Branch = CardBranch.Wall, Rarity = CardRarity.Epic, TierRank = 3, IsPersonal = false, PrereqA = "wall_2",
                    NameZh = "违建反震墙", NameEn = "Thorns Shockwall", NameRu = "Шипастые стены",
                    DescZh = "墙/门/炮塔挨炸向 10m 拆迁怪反弹高伤冲击波并打断贴药",
                    DescEn = "Blasts on base reflect 10m shockwave + interrupt breachers",
                    DescRu = "Взрывы по базе отражают ударную волну (10м) и сбивают C4"
                },
                new CardDefinition
                {
                    Id = "wall_4", Branch = CardBranch.Wall, Rarity = CardRarity.Legendary, TierRank = 4, IsPersonal = false, PrereqA = "wall_3",
                    NameZh = "强拆违约金", NameEn = "Breach Penalty", NameRu = "Штраф за снос",
                    DescZh = "每毁 1 块结构爆发 16m 震波（35% 真伤+3s 晕）+ 全队满弹匣",
                    DescEn = "Destroyed blocks blast 16m (35% HP + 3s stun) & refill mags",
                    DescRu = "Снос блока бьёт волной 16м (35% HP, 3с стан) и заполняет магазины"
                },

                // 5. KFC Summon Branch
                new CardDefinition
                {
                    Id = "summon_1", Branch = CardBranch.Summon, Rarity = CardRarity.Common, TierRank = 1, IsPersonal = false,
                    NameZh = "疯狂星期四 · V 我 50", NameEn = "Crazy Thursday · V50", NameRu = "Безумный четверг · V50",
                    DescZh = "空降 5 只零添加白羽鸡追啄拆迁怪（周四或 V 50 猫币升级 8 只狂暴版）",
                    DescEn = "Deploy 5 Broilers to peck raiders (Thu or pay 50 for 8 frenzied)",
                    DescRu = "Вызов 5 бройлеров (в чт или за 50 монет — 8 яростных)"
                },
                new CardDefinition
                {
                    Id = "summon_2", Branch = CardBranch.Summon, Rarity = CardRarity.Rare, TierRank = 2, IsPersonal = false, PrereqA = "summon_1",
                    NameZh = "买一送一全家桶", NameEn = "BOGO Family Bucket", NameRu = "Ведро 1+1",
                    DescZh = "召唤上限提至 12，补货缩至 5s；每杀 3 怪加送 1 只（满编回血叠攻）",
                    DescEn = "Cap 12, 5s restock; every 3 kills spawn +1 broiler (buffs if full)",
                    DescRu = "Лимит 12, пополнение 5с; каждые 3 убийства +1 бройлер"
                },
                new CardDefinition
                {
                    Id = "summon_3", Branch = CardBranch.Summon, Rarity = CardRarity.Epic, TierRank = 3, IsPersonal = false, PrereqA = "summon_2",
                    NameZh = "外包临时工", NameEn = "Temp Kitchen Crew", NameRu = "Аутсорс-звери",
                    DescZh = "增派 1 头自愿加班牛（重甲冲锋）+ 1 只情绪稳定豹（切后排火箭手）",
                    DescEn = "Adds 1 Overtime Bull (tank) + 1 Chill Panther (hunts rocketeers)",
                    DescRu = "+1 Бык-трудоголик (танк) и +1 Спокойная пантера (охотник на РПГ)"
                },
                new CardDefinition
                {
                    Id = "summon_4", Branch = CardBranch.Summon, Rarity = CardRarity.Legendary, TierRank = 4, IsPersonal = false, PrereqA = "summon_3",
                    NameZh = "吮指原味鸡王", NameEn = "Original Recipe King", NameRu = "Король-бройлер",
                    DescZh = "满 6 只白羽鸡合体 3.5x 巨型鸡王：嘲讽抗伤 + 4s 震地啄击清场",
                    DescEn = "Fuses 6 broilers into a 3.5x Giant Chicken King with AoE stomps",
                    DescRu = "Слияние в гигантского Короля-бройлера 3.5x с ударным топотом"
                },

                // 6. Cross-Branch Synergies (8)
                new CardDefinition
                {
                    Id = "syn_gun_summon", Branch = CardBranch.Synergy, Rarity = CardRarity.Synergy, TierRank = 5, IsPersonal = false, PrereqA = "gun_2", PrereqB = "summon_1",
                    NameZh = "【融合】鸡哥配枪", NameEn = "[Synergy] Armed Broilers", NameRu = "[Синергия] Вооружённые куры",
                    DescZh = "白羽鸡 / 牛 / 豹 / 鸡王攻击同步继承高爆溅射与连锁雷电",
                    DescEn = "All summons inherit your High-Explosive & Arc Lightning procs",
                    DescRu = "Все союзные звери наследуют фугас и цепную молнию"
                },
                new CardDefinition
                {
                    Id = "syn_trap_summon", Branch = CardBranch.Synergy, Rarity = CardRarity.Synergy, TierRank = 5, IsPersonal = false, PrereqA = "trap_1", PrereqB = "summon_1",
                    NameZh = "【融合】现炸香辣鸡翅", NameEn = "[Synergy] Spicy Hot Wings", NameRu = "[Синергия] Острые крылышки",
                    DescZh = "白羽鸡啄击附带灼烧，阵亡原地爆开香辣油火溅射",
                    DescEn = "Broiler pecks ignite foes; dying broilers explode in spicy fire",
                    DescRu = "Атаки бройлеров поджигают, а гибель вызывает огненный взрыв"
                },
                new CardDefinition
                {
                    Id = "syn_turret_gun", Branch = CardBranch.Synergy, Rarity = CardRarity.Synergy, TierRank = 5, IsPersonal = false, PrereqA = "turret_1", PrereqB = "gun_3",
                    NameZh = "【融合】换弹火箭潮", NameEn = "[Synergy] Reload Rocket Tide", NameRu = "[Синергия] Залп на перезарядке",
                    DescZh = "玩家每次换弹，全基地在线炮塔错峰齐射一轮免费火箭弹",
                    DescEn = "Each reload triggers a staggered free rocket salvo from base turrets",
                    DescRu = "Перезарядка запускает бесплатный залп ракет со всех турелей"
                },
                new CardDefinition
                {
                    Id = "syn_turret_summon", Branch = CardBranch.Synergy, Rarity = CardRarity.Synergy, TierRank = 5, IsPersonal = false, PrereqA = "turret_1", PrereqB = "summon_1",
                    NameZh = "【融合】肯德基空投迫击炮", NameEn = "[Synergy] KFC Drop Mortar", NameRu = "[Синергия] Куриный миномёт",
                    DescZh = "炮塔每开火 12 次朝敌群空投自爆白羽鸡并炸裂溅射",
                    DescEn = "Every 12 turret hits air-drop a fiery kamikaze broiler on raiders",
                    DescRu = "Каждые 12 попаданий турели сбрасывают взрывного бройлера"
                },
                new CardDefinition
                {
                    Id = "syn_wall_gun", Branch = CardBranch.Synergy, Rarity = CardRarity.Synergy, TierRank = 5, IsPersonal = false, PrereqA = "wall_1", PrereqB = "gun_1",
                    NameZh = "【融合】战地木工大铁锤", NameEn = "[Synergy] Battle Carpenter", NameRu = "[Синергия] Боевой плотник",
                    DescZh = "拿锤子敲墙修血时，墙外 8m 工兵吃重锤震波（高伤 + 2s 晕）",
                    DescEn = "Hammer repairs unleash an 8m shockwave (high dmg + 2s stun)",
                    DescRu = "Ремонт киянкой бьёт волной 8м (высокий урон + 2с стан)"
                },
                new CardDefinition
                {
                    Id = "syn_wall_trap", Branch = CardBranch.Synergy, Rarity = CardRarity.Synergy, TierRank = 5, IsPersonal = false, PrereqA = "wall_3", PrereqB = "trap_2",
                    NameZh = "【融合】堡垒共振", NameEn = "[Synergy] Fortress Resonance", NameRu = "[Синергия] Резонанс крепости",
                    DescZh = "墙体每次触发反震时，原地立即重置 10m 内已爆地雷与捕兽夹",
                    DescEn = "Wall thorns instantly reset all triggered mines/traps within 10m",
                    DescRu = "Отражение урона стенами мгновенно перезаряжает мины в 10м"
                },
                new CardDefinition
                {
                    Id = "syn_gun_trap", Branch = CardBranch.Synergy, Rarity = CardRarity.Synergy, TierRank = 5, IsPersonal = false, PrereqA = "gun_4", PrereqB = "trap_4",
                    NameZh = "【融合】冰火两重天", NameEn = "[Synergy] Thermal Shock", NameRu = "[Синергия] Термошок",
                    DescZh = "同时身中减速与灼烧的敌人每 2s 引爆 12% 最大血量真伤溅射",
                    DescEn = "Slowed + burning foes detonate for 12% max-HP splash every 2s",
                    DescRu = "Замедленные и горящие враги взрываются на 12% HP каждые 2с"
                },
                new CardDefinition
                {
                    Id = "syn_wall_turret", Branch = CardBranch.Synergy, Rarity = CardRarity.Synergy, TierRank = 5, IsPersonal = false, PrereqA = "wall_1", PrereqB = "turret_1",
                    NameZh = "【融合】和平部应急电网", NameEn = "[Synergy] Peace Power Grid", NameRu = "[Синергия] Энергосеть мира",
                    DescZh = "炮塔击杀奶最残 2 块墙 4%；墙体反震为全基地炮塔补 5 发子弹",
                    DescEn = "Turret kills heal 2 walls 4%; wall thorns refill +5 turret ammo",
                    DescRu = "Убийства турелей чинят стены на 4%; стены дают +5 патронов турелям"
                }
            };

            for (int i = 0; i < all.Length; i++)
            {
                cardsById[all[i].Id] = all[i];
            }
        }

        #endregion

        #region Runtime Models

        private enum RaidPhase
        {
            Countdown,
            Active,
            WaveBreather,
            BossDecision
        }

        private enum RaiderRole
        {
            Assault,
            Heavy,
            Breacher,
            Rocketeer,
            SmokeSniper,
            FlameCleaner,
            BossManager,
            BossCaptain,
            BossTwinBreacher,
            BossTwinSniper,
            BossInspector
        }

        private enum SummonKind
        {
            Broiler,
            Bull,
            Panther,
            ChickenKing
        }

        private sealed class RaiderUnit
        {
            public ulong NetId;
            public ScientistNPC Npc;
            public RaiderRole Role;
            public bool IsBoss;
            public float MaxHp;
            public float ShieldHp;
            public float NextExplosiveAt;
            public float NextSpecialAt;
            public float StunnedUntil;
            public float SlowedUntil;
            public float PoisonedUntil;
            public float BurningUntil;
            public float NextThermalShockAt;
            public float BossShieldUntil;
            public int BossSummonStage;
            public bool BossEnraged;
            public Vector3 LastPos;
            public Vector3 LastProgressPos;
            public float LastProgressAt;
            public float SpawnedAt;
        }

        private sealed class SummonUnit
        {
            public ulong NetId;
            public BaseCombatEntity Entity;
            public RustNavMeshAgent NavAgent;
            public SenseComponent Senses;
            public SummonKind Kind;
            public float Damage;
            public float AttackRange;
            public float NextAttackAt;
            public float NextStompAt;
            public Vector3 HomePos;
        }

        private sealed class TrackedCorpse
        {
            public ulong NetId;
            public LootableCorpse Corpse;
            public Vector3 Pos;
            public float ConvertAt;
        }

        private sealed class LootBagRecord
        {
            public ulong NetId;
            public DroppedItemContainer Bag;
            public Vector3 Pos;
            public float ExpiresAt;
            public string SessionId;
            public ulong OwnerId;
            public HashSet<ulong> DefenderIds;
        }

        private sealed class PendingMineRegen
        {
            public Vector3 Pos;
            public Quaternion Rot;
            public float ReadyAt;
            public bool IsBearTrap;
            public BearTrap TrapRef;
        }

        private sealed class QueuedRocket
        {
            public bool IsFriendly;
            public Vector3 Origin;
            public Vector3 TargetPos;
            public float Speed;
            public float DamageScale;
            public BaseEntity Creator;
        }

        private sealed class EscortHeliState
        {
            public ulong NetId;
            public PatrolHelicopter Heli;
            public PatrolHelicopterAI Ai;
            public float Angle;
            public float LastTick;
            public float OrigMaxSpeed;
            public float OrigMaxRotation;
            public float OrigCourseLerp;
            public float OrigWindForce;
            public bool Downed;
            public float DownedAt;
        }

        private sealed class DefenseLineCache
        {
            public readonly List<AutoTurret> Turrets = new List<AutoTurret>();
            public readonly List<Barricade> Barricades = new List<Barricade>();
            public readonly List<NPCBarricadeTriggerBox> DisabledTriggerBoxes = new List<NPCBarricadeTriggerBox>();
            public readonly List<Landmine> Landmines = new List<Landmine>();
            public readonly List<BearTrap> BearTraps = new List<BearTrap>();
            public readonly List<GunTrap> GunTraps = new List<GunTrap>();
            public readonly List<FlameTurret> FlameTurrets = new List<FlameTurret>();
            public readonly List<TeslaCoil> TeslaCoils = new List<TeslaCoil>();
            public readonly Dictionary<ulong, float> SavedTeslaSelfDmg = new Dictionary<ulong, float>();
            public readonly List<BaseCombatEntity> HighWalls = new List<BaseCombatEntity>();
            public readonly List<Landmine> TempPddMines = new List<Landmine>();
            public readonly List<PendingMineRegen> PendingMineRegens = new List<PendingMineRegen>();
            public readonly HashSet<ulong> DefenseEntityIds = new HashSet<ulong>();
        }

        private sealed class PlayerCardOffer
        {
            public bool IsOpeningSpec;
            public bool IsBossBonus;
            public bool RerollUsedThisWave;
            public readonly List<string> CardIds = new List<string>();
        }

        private sealed class RaidSession
        {
            public string Id;
            public TierConfig Tier;
            public ulong OwnerId;
            public string OwnerName;
            public HashSet<ulong> DefenderIds = new HashSet<ulong>();
            public HashSet<ulong> AllowedOwners = new HashSet<ulong>();
            public BuildingPrivlidge TargetTc;
            public ulong TargetTcNetId;
            public uint TargetBuildingId;
            public Vector3 BaseCenter;
            public float BaseRadius;
            public List<BuildingBlock> Foundations = new List<BuildingBlock>();
            public HashSet<ulong> FoundationNetIds = new HashSet<ulong>();
            public int InitialFoundationCount;
            public List<Vector3> SpawnPoints = new List<Vector3>();
            public RaidPhase Phase;
            public float CountdownEndsAt;
            public int LastCountdownNotice;
            public float WaveTimeoutAt;
            public int CurrentWave; // 1-based wave number (1..20+)
            public int ClearedBossStage; // 0, 5, 10, 15, 20, 25...
            public int WaveTargetKills;
            public int WaveKilledCount;
            public int WaveSpawnedCount;
            public int SpawnSectorCursor;
            public float NextStreamSpawnAt;
            public float NextWaveAt;
            public float DecisionEndsAt;
            public float NextGlobalExplosiveAt;
            public float NextAutoRepairAt;
            public float NextFortificationTickAt;
            public float NextSummonRestockAt;
            public float NextBullPantherRestockAt;
            public float AbsentSince;
            public bool AbsentWarned;
            public string MarkerId;
            public float TcShieldHp;
            public float FuryBuffUntil;
            public float LastThornsAt;
            public int TurretHitCounter;
            public int TurretMortarCounter;
            public int KillChickenCounter;
            public bool KfcFrenziedBucket;
            public int ActiveFireBallCount;
            public CardBranch? PreferredBranch;

            // Roguelike cards & multiplayer state
            public readonly Dictionary<string, int> BaseCards = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<ulong, Dictionary<string, int>> PersonalCards = new Dictionary<ulong, Dictionary<string, int>>();
            public readonly Dictionary<ulong, int> FreeRerolls = new Dictionary<ulong, int>();
            public readonly Dictionary<ulong, PlayerCardOffer> PendingOffers = new Dictionary<ulong, PlayerCardOffer>();
            public readonly Dictionary<ulong, float> PlayerSplashIcd = new Dictionary<ulong, float>();
            public readonly Dictionary<ulong, float> PlayerChainIcd = new Dictionary<ulong, float>();
            public readonly Dictionary<ulong, int> PlayerHitCounter = new Dictionary<ulong, int>();
            public readonly Dictionary<ulong, float> PlayerReloadCd = new Dictionary<ulong, float>();
            public readonly Dictionary<ulong, float> PlayerHammerCd = new Dictionary<ulong, float>();

            // AI Director & Affixes
            public DirectorTactic ActiveTactic = DirectorTactic.Balanced;
            public readonly List<EnemyAffix> ActiveAffixes = new List<EnemyAffix>();
            public double StageDmgTurret;
            public double StageDmgTrap;
            public double StageDmgGun;
            public double StageDmgSummon;
            public double StageDmgWall;

            // Tracked entities & defense cache
            public readonly DefenseLineCache Defense = new DefenseLineCache();
            public readonly Dictionary<ulong, RaiderUnit> AliveRaiders = new Dictionary<ulong, RaiderUnit>();
            public readonly HashSet<ulong> AllRaiderIds = new HashSet<ulong>();
            public readonly Dictionary<ulong, SummonUnit> AliveSummons = new Dictionary<ulong, SummonUnit>();
            public readonly HashSet<ulong> ExplosiveIds = new HashSet<ulong>();
            public readonly List<TimedExplosive> LiveExplosives = new List<TimedExplosive>();
            public readonly Queue<QueuedRocket> RocketQueue = new Queue<QueuedRocket>();
            public readonly List<TrackedCorpse> TrackedCorpses = new List<TrackedCorpse>();
            public readonly List<LootBagRecord> LootBags = new List<LootBagRecord>();
            public EscortHeliState EscortHeli;
        }

        private sealed class GraceSession
        {
            public float ExpiresAt;
            public uint TargetBuildingId;
            public ulong TargetTcNetId;
            public Vector3 BaseCenter;
            public float BaseRadius;
            public ulong OwnerId;
            public HashSet<ulong> DefenderIds;
            public HashSet<ulong> AllowedOwners;
            public HashSet<ulong> AllRaiderIds;
            public HashSet<ulong> ExplosiveIds;
            public HashSet<ulong> DefenseEntityIds;
        }

        private sealed class RewardCrateRecord
        {
            public ulong NetId;
            public HackableLockedCrate Crate;
            public string MarkerId;
            public float ExpiresAt;
        }

        #endregion

        #region Lifecycle

        private void Init()
        {
            permission.RegisterPermission(PermUse, this);
            permission.RegisterPermission(PermAdmin, this);
            BuildCardCatalog();
            RegisterMessages();
            RebuildTierLookup();
        }

        private void OnServerInitialized()
        {
            unloading = false;
            layerMaskWorld = LayerMask.GetMask("World");
            layerMaskWorldTerrain = LayerMask.GetMask("World", "Terrain");
            layerMaskStructure = LayerMask.GetMask("Construction", "Deployed");
            layerMaskStructureWorld = LayerMask.GetMask("Construction", "Deployed", "World", "Terrain");

            CacheMonumentPositions();
            LoadDataStore();

            mainTickTimer = timer.Every(0.5f, TickAllSessions);
            float rocketInterval = Mathf.Clamp(config.Budget.RocketSalvoStaggerSeconds, 0.08f, 0.30f);
            rocketPipeTimer = timer.Every(rocketInterval, TickRocketPipelines);
            float saveInterval = Mathf.Max(30f, config.SaveIntervalSeconds);
            saveTimer = timer.Every(saveInterval, () =>
            {
                PruneExpiredCooldowns();
                SaveDataStore();
            });

            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player != null && player.IsConnected && !player.IsNpc)
                {
                    RefreshPlayerFlareNames(player);
                    FlushPendingRefunds(player);
                }
            }
        }

        private void OnServerSave()
        {
            SaveDataStore();
        }

        private void Unload()
        {
            unloading = true;
            try
            {
                mainTickTimer?.Destroy();
                mainTickTimer = null;
                rocketPipeTimer?.Destroy();
                rocketPipeTimer = null;
                saveTimer?.Destroy();
                saveTimer = null;

                var sessions = new List<RaidSession>(activeSessions.Values);
                for (int i = 0; i < sessions.Count; i++)
                {
                    RaidSession s = sessions[i];
                    try
                    {
                        QueueOfflineRefund(s.OwnerId, s.Tier.Key);
                        CleanupSessionEntities(s, destroyLootBags: true);
                    }
                    catch (Exception ex)
                    {
                        PrintError("Error cleaning RaidMe session on Unload: " + ex.Message);
                    }
                }
                activeSessions.Clear();
                tcToSession.Clear();
                raiderToSession.Clear();
                summonToSession.Clear();
                explosiveToSession.Clear();
                friendlyRocketIds.Clear();
                heliToSession.Clear();
                tempMineToSession.Clear();
                graceSessions.Clear();

                foreach (LootBagRecord bagRec in new List<LootBagRecord>(globalLootBags.Values))
                {
                    try
                    {
                        if (bagRec.Bag != null && !bagRec.Bag.IsDestroyed) bagRec.Bag.Kill();
                    }
                    catch { }
                }
                globalLootBags.Clear();

                foreach (RewardCrateRecord rec in new List<RewardCrateRecord>(rewardCrates.Values))
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(rec.MarkerId)) EventCore?.Call("RemoveMarker", rec.MarkerId);
                        if (rec.Crate != null && !rec.Crate.IsDestroyed) rec.Crate.Kill();
                    }
                    catch (Exception ex)
                    {
                        PrintWarning("Error removing RaidMe reward crate on Unload: " + ex.Message);
                    }
                }
                rewardCrates.Clear();

                try
                {
                    EventCore?.Call("CleanupEvent", EventTag);
                }
                catch (Exception ex)
                {
                    PrintWarning("EventCore.CleanupEvent warning on Unload: " + ex.Message);
                }

                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p != null && p.IsConnected)
                    {
                        CuiHelper.DestroyUi(p, HudName);
                        CuiHelper.DestroyUi(p, ModalName);
                    }
                }
                hudPlayers.Clear();
                modalPlayers.Clear();
            }
            finally
            {
                try
                {
                    SaveDataStore();
                }
                catch (Exception ex)
                {
                    PrintError("Failed saving CatRaidMe data on Unload: " + ex.Message);
                }
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc) return;
            NextTick(() =>
            {
                if (player == null || !player.IsConnected || player.IsNpc) return;
                RefreshPlayerFlareNames(player);
                FlushPendingRefunds(player);
            });
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            hudPlayers.Remove(player.userID);
            modalPlayers.Remove(player.userID);
        }

        private void RebuildTierLookup()
        {
            tiersByKey.Clear();
            tiersBySkin.Clear();
            if (config?.Tiers == null) return;
            for (int i = 0; i < config.Tiers.Count; i++)
            {
                TierConfig t = config.Tiers[i];
                if (t == null || string.IsNullOrWhiteSpace(t.Key)) continue;
                tiersByKey[t.Key.Trim()] = t;
                if (t.SkinId != 0UL) tiersBySkin[t.SkinId] = t;
            }
        }

        private void CacheMonumentPositions()
        {
            monumentPositions.Clear();
            MonumentInfo[] monuments = UnityEngine.Object.FindObjectsOfType<MonumentInfo>();
            if (monuments == null) return;
            for (int i = 0; i < monuments.Length; i++)
            {
                MonumentInfo m = monuments[i];
                if (m == null || m.transform == null) continue;
                if (!m.shouldDisplayOnMap) continue;
                string name = m.name ?? string.Empty;
                if (name.IndexOf("power_sub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("water_well", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }
                monumentPositions.Add(m.transform.position);
            }
        }

        #endregion

        #region Localization (Client Language Driven)

        private void RegisterMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["Disabled"] = "20 Minutes Till Eviction (RaidMe) is currently disabled.",
                ["DataLocked"] = "RaidMe save file failed to load; drills are paused to protect data.",
                ["NoPermission"] = "You do not have permission to start RaidMe.",
                ["MaxConcurrent"] = "Max concurrent RaidMe drills reached ({0}/{1}). Wait for one to finish.",
                ["AlreadyInRaid"] = "You or your team already have an active RaidMe drill.",
                ["NeedAuthorizedTc"] = "Throw the flare inside a base where you are authorized on the Tool Cupboard.",
                ["TcAlreadyActive"] = "This Tool Cupboard already has an active RaidMe drill.",
                ["TcOnCooldown"] = "This base is on RaidMe cooldown ({0} left). Defend another outpost or wait.",
                ["PlayerOnCooldown"] = "Your personal RaidMe cooldown has {0} remaining.",
                ["TooFewFoundations"] = "Base needs at least {0} connected foundations (found {1}).",
                ["TooManyFoundations"] = "Base has too many foundations ({0}/{1}).",
                ["BlockedBuildSite"] = "RaidMe cannot be started on floating islands, sea rigs, or special build sites.",
                ["TooCloseMonument"] = "Base is too close to a monument or safe zone (need at least {0}m).",
                ["InvalidRockOverlap"] = "Foundations or TC overlap rocks/cliffs. Build on open natural ground.",
                ["InvalidCave"] = "Foundations or TC are underground or inside a cave.",
                ["InvalidSky"] = "Foundations are too high off the terrain (max {0}m above ground).",
                ["InvalidUnderwater"] = "Foundations or TC are in water. Build on dry land.",
                ["NoSpawnPerimeter"] = "Not enough walkable land around the base for raiders (found < {0} spots).",
                ["FlareRefunded"] = "<color=#FABD2F>[RaidMe]</color> Your flare has been refunded.",
                ["CountdownWarning"] = "<color=#F28C52>[Ministry of Peace]</color> <color=#FABD2F>20 Minutes Till Eviction</color> ({0}) begins in <color=#FABD2F>{1}s</color>!\nRaiders breach with C4 & rockets — chests take splash if walls fail! Pick your starting spec or type <color=#FABD2F>/raidme cancel</color>.",
                ["FortScanSummary"] = "<color=#FABD2F>[RaidMe]</color> Defense scan: Foundations <color=#EBDBB2>{0}</color> | Online Turrets <color=#EBDBB2>{1}</color> | Traps & Barricades <color=#EBDBB2>{2}</color> (friendly-fire & NPC-smash protection active).",
                ["CountdownTick"] = "<color=#F28C52>[Ministry of Peace]</color> Eviction drill starts in <color=#FABD2F>{0}s</color> (use /raidme cancel to abort).",
                ["Cancelled"] = "<color=#FABD2F>[RaidMe]</color> Drill cancelled during countdown. Your {0} flare has been refunded.",
                ["CancelNotFound"] = "You have no active RaidMe countdown to cancel.",
                ["CancelLocked"] = "Combat has already started — this drill can no longer be cancelled.",
                ["BroadcastStart"] = "<color=#F28C52>[Ministry of Peace]</color> <color=#FABD2F>{0}</color> launched <color=#FABD2F>20 Minutes Till Eviction</color> ({1})!",
                ["WaveSpawned"] = "<color=#F28C52>[Ministry of Peace]</color> Wave <color=#FABD2F>{0}</color> incoming! Eliminate <color=#FABD2F>{1}</color> raiders.",
                ["BossWaveSpawned"] = "<color=#F28C52>[Ministry of Peace]</color> BOSS WAVE <color=#FABD2F>{0}</color>: <color=#FB4934>{1}</color> has arrived!",
                ["WaveCleared"] = "<color=#FABD2F>[RaidMe]</color> Wave {0} cleared! Choose an upgrade card ({1}s).",
                ["DirectorForecast"] = "<color=#F28C52>[Ministry of Peace]</color> AI Director intel: <color=#FABD2F>{0}</color> — Enemy Affix added: <color=#FB4934>{1}</color>!",
                ["CardPicked"] = "<color=#FABD2F>[RaidMe]</color> Acquired: <color=#FABD2F>{0}</color>.",
                ["SpecPicked"] = "<color=#FABD2F>[RaidMe]</color> Starting specialization locked: <color=#FABD2F>{0}</color>.",
                ["SkipRepaired"] = "<color=#FABD2F>[RaidMe]</color> Emergency repair restored <color=#B8BB26>{0}%</color> HP to {1} base blocks & turrets!",
                ["RerollUsed"] = "<color=#FABD2F>[RaidMe]</color> Card offer rerolled!",
                ["RerollNeedCoins"] = "<color=#FABD2F>[RaidMe]</color> Need {0} Cat Coins to reroll.",
                ["KfcV50Broadcast"] = "<color=#F28C52>[Ministry of Peace]</color> <color=#FABD2F>{0}</color> actually V'd 50 Cat Coins! Kitchen air-dropped 8 Frenzied Family Bucket Broilers!",
                ["KfcThursdayAuto"] = "<color=#FABD2F>[RaidMe]</color> Happy Crazy Thursday! Broilers automatically upgraded to Frenzied Family Bucket!",
                ["ChickenKingBorn"] = "<color=#FABD2F>[RaidMe]</color> 6 Broilers fused into the <color=#FABD2F>3.5x Original Recipe Chicken King</color>!",
                ["BossShieldBroken"] = "<color=#FABD2F>[RaidMe]</color> Boss Compliance Shield SHATTERED!",
                ["BossContinueGreed"] = "<color=#F28C52>[Ministry of Peace]</color> <color=#FABD2F>{0}</color> refused eviction at Wave {1} and chose to <color=#FB4934>STAY & GREED</color>!",
                ["VictoryDefender"] = "<color=#F28C52>[Ministry of Peace]</color> Eviction cancelled at Wave <color=#FABD2F>{0}</color>! Unlocked reward crate spawned outside. Payout: <color=#FABD2F>{1}</color> Cat Coins & <color=#FABD2F>+{2}</color> XP.",
                ["BroadcastVictory"] = "<color=#F28C52>[Ministry of Peace]</color> <color=#FABD2F>{0}</color> cleared Wave {2} of <color=#FABD2F>20 Minutes Till Eviction</color> ({1}) and secured residency!",
                ["BroadcastGrandVictory"] = "<color=#F28C52>[Ministry of Peace]</color> <color=#FABD2F>{0}</color> conquered Wave {2} ({1}) and earned the Permanent Residency Permit!",
                ["LossTcDestroyed"] = "<color=#F28C52>[Ministry of Peace]</color> Your Tool Cupboard fell! Forced eviction complete — no crate awarded (XP preserved).",
                ["LossFoundationsGone"] = "<color=#F28C52>[Ministry of Peace]</color> All registered foundations fell! Forced eviction complete.",
                ["LossTimeout"] = "<color=#F28C52>[Ministry of Peace]</color> Wave timed out. Eviction enforced.",
                ["LossAbandoned"] = "<color=#F28C52>[Ministry of Peace]</color> All defenders left the perimeter. Eviction enforced.",
                ["AbsentWarning"] = "<color=#FABD2F>[RaidMe]</color> Return to base within {0}s or the drill fails!",
                ["BroadcastLoss"] = "<color=#F28C52>[Ministry of Peace]</color> <color=#FABD2F>{0}</color>'s {1} fell at Wave {3} ({2}).",
                ["LossReasonTc"] = "TC destroyed",
                ["LossReasonFoundations"] = "Foundations destroyed",
                ["LossReasonTimeout"] = "Wave timed out",
                ["LossReasonAbandoned"] = "Base abandoned",
                ["BlockBuildCombat"] = "<color=#FABD2F>[RaidMe]</color> Structural building is disabled during active combat (manual hammer repairs are allowed).",
                ["BlockUpgradeCombat"] = "<color=#FABD2F>[RaidMe]</color> Upgrading building grades is disabled during active combat.",
                ["BlockRemoveCombat"] = "Remover Tool is disabled during active RaidMe combat.",
                ["PendingRefundDelivered"] = "<color=#FABD2F>[RaidMe]</color> Refunded {0} RaidMe flare(s) to your inventory.",
                ["EventDropReceived"] = "<color=#F28C52>[Ministry of Peace]</color> Bonus drop: <color=#FABD2F>{0}</color>!",
                ["HudCountdownTitle"] = "20 MIN TILL EVICTION — STARTS IN {0}s",
                ["HudCountdownSub"] = "{0} | Pick starting spec or type /raidme cancel",
                ["HudCombatTitle"] = "{0} | WAVE {1}/{2} | REMAINING {3}",
                ["HudEndlessTitle"] = "{0} | ENDLESS WAVE {1} | REMAINING {2}",
                ["HudCombatSub"] = "TC {0} | Found {1}/{2} | {3} | {4}",
                ["HudBreatherSub"] = "Pick upgrade ({0}s) | TC {1} | Found {2}/{3}",
                ["HudDecisionSub"] = "Boss down! Extract or Greed ({0}s) | TC {1}",
                ["HelpText"] = "<color=#FABD2F>=== 20 Minutes Till Eviction (RaidMe v2.0) ===</color>\nBuy or loot a RaidMe Flare [T1-T4] and throw it inside your authorized ground base.\n5 roguelike trees, 8 synergies, fortification support, 4 bosses & Extract/Greed.\nCommands: <color=#FABD2F>/raidme cancel</color> | <color=#FABD2F>/raidme status</color> | <color=#FABD2F>/raidme top</color>",
                ["TopEmpty"] = "<color=#FABD2F>[RaidMe]</color> No Wave records yet this wipe.",
                ["TopHeader"] = "<color=#FABD2F>=== Top Holdouts (20 Minutes Till Eviction) ===</color>"
            };
            lang.RegisterMessages(en, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Disabled"] = "《移民前 20 分钟》（RaidMe）当前已关闭。",
                ["DataLocked"] = "RaidMe 存档异常，为保护原档已暂停发起演习。",
                ["NoPermission"] = "你没有权限发起 RaidMe 守家演习。",
                ["MaxConcurrent"] = "全服同时进行的演习已达上限（{0}/{1}），请稍后再试。",
                ["AlreadyInRaid"] = "你或你的队友当前已有一场进行中的演习。",
                ["NeedAuthorizedTc"] = "请在你已授权的领地柜（TC）范围内投掷抄家信号弹。",
                ["TcAlreadyActive"] = "该领地柜当前正在进行守家演习。",
                ["TcOnCooldown"] = "该据点处于演习冷却中（剩余 {0}），可去其他据点挑战或稍后再来。",
                ["PlayerOnCooldown"] = "你的个人演习冷却剩余 {0}。",
                ["TooFewFoundations"] = "基地至少需要 {0} 块相连地基（当前仅 {1} 块）。",
                ["TooManyFoundations"] = "基地地基数量超过上限（{0}/{1}）。",
                ["BlockedBuildSite"] = "禁止在浮空岛、海岛或特殊建筑场地内发起演习。",
                ["TooCloseMonument"] = "基地距离纪念碑或安全区过近（需至少 {0} 米）。",
                ["InvalidRockOverlap"] = "检测到地基或领地柜与大石头/岩体交叠，请选址于自然陆地。",
                ["InvalidCave"] = "禁止在洞穴或地下据点发起演习。",
                ["InvalidSky"] = "地基离地过高（最高允许 {0} 米），禁止空中据点。",
                ["InvalidUnderwater"] = "地基或领地柜位于水中，请建在陆地上。",
                ["NoSpawnPerimeter"] = "基地外围可通行陆地不足（需至少 {0} 处刷新点）。",
                ["FlareRefunded"] = "<color=#FABD2F>[RaidMe]</color> 抄家信号弹已退回背包。",
                ["CountdownWarning"] = "<color=#F28C52>[和平部]</color> <color=#FABD2F>《移民前 20 分钟》</color>（{0}）将在 <color=#FABD2F>{1} 秒</color>后打响！\n敌人会使用炸药与火箭筒破墙，墙破后箱子也会吃真实溅射！请先选择开局专精，或输入 <color=#FABD2F>/raidme cancel</color> 取消退弹。",
                ["FortScanSummary"] = "<color=#FABD2F>[RaidMe]</color> 和平部防线扫描：地基 <color=#EBDBB2>{0}</color> | 在线炮塔 <color=#EBDBB2>{1}</color> | 工事/陷阱 <color=#EBDBB2>{2}</color>（已启用演习零友伤与防秒碎保护）。",
                ["CountdownTick"] = "<color=#F28C52>[和平部]</color> 强拆演习将在 <color=#FABD2F>{0} 秒</color>后开始（输入 /raidme cancel 可退弹）。",
                ["Cancelled"] = "<color=#FABD2F>[RaidMe]</color> 演习已在倒计时内取消，{0} 已退回背包。",
                ["CancelNotFound"] = "你当前没有处于准备倒计时中的演习。",
                ["CancelLocked"] = "战斗已经打响，无法取消本次演习。",
                ["BroadcastStart"] = "<color=#F28C52>[和平部]</color> <color=#FABD2F>{0}</color> 开启了 <color=#FABD2F>《移民前 20 分钟》</color>（{1}）！",
                ["WaveSpawned"] = "<color=#F28C52>[和平部]</color> 第 <color=#FABD2F>{0}</color> 波拆迁队抵达！本波需清剿 <color=#FABD2F>{1}</color> 人。",
                ["BossWaveSpawned"] = "<color=#F28C52>[和平部]</color> 第 <color=#FABD2F>{0}</color> 波首领降临：<color=#FB4934>{1}</color> 亲自督战！",
                ["WaveCleared"] = "<color=#FABD2F>[RaidMe]</color> 第 {0} 波守住！请选择强化词条（{1} 秒）。",
                ["DirectorForecast"] = "<color=#F28C52>[和平部]</color> 战情变阵预告：<color=#FABD2F>{0}</color> ｜ 敌方新增词条：<color=#FB4934>{1}</color>！",
                ["CardPicked"] = "<color=#FABD2F>[RaidMe]</color> 已获得强化：<color=#FABD2F>{0}</color>。",
                ["SpecPicked"] = "<color=#FABD2F>[RaidMe]</color> 已锁定开局专精：<color=#FABD2F>{0}</color>。",
                ["SkipRepaired"] = "<color=#FABD2F>[RaidMe]</color> 和平部应急抢修完成：为 {1} 个受损建筑/炮塔回复 <color=#B8BB26>{0}%</color> 血量！",
                ["RerollUsed"] = "<color=#FABD2F>[RaidMe]</color> 已刷新本次三选一词条！",
                ["RerollNeedCoins"] = "<color=#FABD2F>[RaidMe]</color> 猫币不足，重随需要 {0} 猫币。",
                ["KfcV50Broadcast"] = "<color=#F28C52>[和平部]</color> <color=#FABD2F>{0}</color> 真的 V 了 50 猫币！后厨连夜空投 8 只狂暴全家桶白羽鸡！",
                ["KfcThursdayAuto"] = "<color=#FABD2F>[RaidMe]</color> 疯狂星期四自动生效！白羽鸡直接升级为 8 只狂暴全家桶版！",
                ["ChickenKingBorn"] = "<color=#FABD2F>[RaidMe]</color> 6 只白羽鸡合体进化：<color=#FABD2F>3.5 倍巨型「吮指原味鸡王」</color>降临门口！",
                ["BossShieldBroken"] = "<color=#FABD2F>[RaidMe]</color> 首领合规护盾已被击碎打断！",
                ["BossContinueGreed"] = "<color=#F28C52>[和平部]</color> <color=#FABD2F>{0}</color> 在第 {1} 波拒签搬迁协议，选择 <color=#FB4934>继续贪！</color>",
                ["VictoryDefender"] = "<color=#F28C52>[和平部]</color> 第 <color=#FABD2F>{0}</color> 波安全撤离！已解锁奖励密码箱空投在据点外，结算 <color=#FABD2F>{1}</color> 猫币与 <color=#FABD2F>+{2}</color> 经验。",
                ["BroadcastVictory"] = "<color=#F28C52>[和平部]</color> <color=#FABD2F>{0}</color> 在《移民前 20 分钟》（{1}）守过第 {2} 波，成功签发居住证！",
                ["BroadcastGrandVictory"] = "<color=#F28C52>[和平部]</color> <color=#FABD2F>{0}</color> 打穿《移民前 20 分钟》（{1}）第 {2} 波，获颁「永久免移民居住证」！",
                ["LossTcDestroyed"] = "<color=#F28C52>[和平部]</color> 领地柜已失守，强制移民手续办结——本次无密码箱与猫币（保留已获经验）。",
                ["LossFoundationsGone"] = "<color=#F28C52>[和平部]</color> 全部登记地基已被摧毁，强制移民办结。",
                ["LossTimeout"] = "<color=#F28C52>[和平部]</color> 本波超时未清剿，强制移民办结。",
                ["LossAbandoned"] = "<color=#F28C52>[和平部]</color> 防守方全员脱战超时，强制移民办结。",
                ["AbsentWarning"] = "<color=#FABD2F>[RaidMe]</color> 请在 {0} 秒内返回基地范围，否则按弃守判负！",
                ["BroadcastLoss"] = "<color=#F28C52>[和平部]</color> <color=#FABD2F>{0}</color> 的 {1} 止步第 {3} 波（{2}），已安排强制移民。",
                ["LossReasonTc"] = "领地柜失守",
                ["LossReasonFoundations"] = "地基全毁",
                ["LossReasonTimeout"] = "清剿超时",
                ["LossReasonAbandoned"] = "弃守脱战",
                ["BlockBuildCombat"] = "<color=#FABD2F>[RaidMe]</color> 交战中禁止新建建筑结构（允许拿锤子亲手修墙）。",
                ["BlockUpgradeCombat"] = "<color=#FABD2F>[RaidMe]</color> 交战中禁止升级建筑材质。",
                ["BlockRemoveCombat"] = "演习交战期间禁止使用拆除工具。",
                ["PendingRefundDelivered"] = "<color=#FABD2F>[RaidMe]</color> 已为你补发 {0} 枚 RaidMe 抄家信号弹。",
                ["EventDropReceived"] = "<color=#F28C52>[和平部]</color> 额外缴获：<color=#FABD2F>{0}</color>！",
                ["HudCountdownTitle"] = "移民前 20 分钟 — {0} 秒后开战",
                ["HudCountdownSub"] = "{0} | 请选开局专精，或输入 /raidme cancel 取消",
                ["HudCombatTitle"] = "{0} | 第 {1}/{2} 波 | 剩余 {3}",
                ["HudEndlessTitle"] = "{0} | 无尽第 {1} 波 | 剩余 {2}",
                ["HudCombatSub"] = "领地柜 {0} | 地基 {1}/{2} | {3} | {4}",
                ["HudBreatherSub"] = "请选强化（{0}s）| 领地柜 {1} | 地基 {2}/{3}",
                ["HudDecisionSub"] = "首领击破！见好就收或继续贪（{0}s）| 领地柜 {1}",
                ["HelpText"] = "<color=#FABD2F>=== 移民前 20 分钟（RaidMe v2.0）===</color>\n在 /shop 购买或副本掉落 RaidMe 信号弹 [T1-T4]，在陆地基地领地柜内投掷开战。\n五大肉鸽流派、8 大融合神技、9 类工事零友伤防秒碎、4 阶段 Boss 与见好就收/继续贪。\n命令：<color=#FABD2F>/raidme cancel</color> | <color=#FABD2F>/raidme status</color> | <color=#FABD2F>/raidme top</color>",
                ["TopEmpty"] = "<color=#FABD2F>[RaidMe]</color> 本档暂无钉子户波数记录。",
                ["TopHeader"] = "<color=#FABD2F>=== 最强钉子户波数榜（移民前 20 分钟）===</color>"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Disabled"] = "Режим «20 минут до переезда» (RaidMe) отключён.",
                ["DataLocked"] = "Ошибка чтения данных RaidMe; запуски временно остановлены.",
                ["NoPermission"] = "У вас нет прав на запуск RaidMe.",
                ["MaxConcurrent"] = "Достигнут лимит активных штурмов ({0}/{1}). Подождите.",
                ["AlreadyInRaid"] = "У вас или вашей команды уже идёт штурм RaidMe.",
                ["NeedAuthorizedTc"] = "Бросьте шашку в зоне шкафа (TC), где вы авторизованы.",
                ["TcAlreadyActive"] = "На этом шкафу уже идёт штурм RaidMe.",
                ["TcOnCooldown"] = "У базы перезарядка RaidMe ({0}). Попробуйте на другой базе.",
                ["PlayerOnCooldown"] = "Личная перезарядка RaidMe: осталось {0}.",
                ["TooFewFoundations"] = "Базе нужно минимум {0} фундаментов (найдено {1}).",
                ["TooManyFoundations"] = "Слишком много фундаментов ({0}/{1}).",
                ["BlockedBuildSite"] = "Нельзя запускать RaidMe на спец-островах и платформах.",
                ["TooCloseMonument"] = "Слишком близко к РТ или мирной зоне (нужно минимум {0} м).",
                ["InvalidRockOverlap"] = "Фундаменты или шкаф пересекают скалы. Стройтесь на ровной земле.",
                ["InvalidCave"] = "Нельзя запускать RaidMe в пещерах или под землёй.",
                ["InvalidSky"] = "Фундаменты слишком высоко над землёй (макс. {0} м).",
                ["InvalidUnderwater"] = "Фундаменты или шкаф в воде. Стройтесь на суше.",
                ["NoSpawnPerimeter"] = "Недостаточно проходимой земли вокруг базы (меньше {0} точек).",
                ["FlareRefunded"] = "<color=#FABD2F>[RaidMe]</color> Шашка возвращена в инвентарь.",
                ["CountdownWarning"] = "<color=#F28C52>[Министерство мира]</color> <color=#FABD2F>20 минут до переезда</color> ({0}) начнётся через <color=#FABD2F>{1} с</color>!\nРейдеры рвут стены C4 и ракетами. Выберите специализацию или введите <color=#FABD2F>/raidme cancel</color>.",
                ["FortScanSummary"] = "<color=#FABD2F>[RaidMe]</color> Оборона: фундаментов <color=#EBDBB2>{0}</color> | турелей <color=#EBDBB2>{1}</color> | ловушек/шипов <color=#EBDBB2>{2}</color> (защита от огня по своим активна).",
                ["CountdownTick"] = "<color=#F28C52>[Министерство мира]</color> Штурм через <color=#FABD2F>{0} с</color> (/raidme cancel для отмены).",
                ["Cancelled"] = "<color=#FABD2F>[RaidMe]</color> Отменено во время отсчёта. Шашка {0} возвращена.",
                ["CancelNotFound"] = "Нет активного отсчёта RaidMe для отмены.",
                ["CancelLocked"] = "Бой уже начался — отмена невозможна.",
                ["BroadcastStart"] = "<color=#F28C52>[Министерство мира]</color> <color=#FABD2F>{0}</color> запустил <color=#FABD2F>20 минут до переезда</color> ({1})!",
                ["WaveSpawned"] = "<color=#F28C52>[Министерство мира]</color> Волна <color=#FABD2F>{0}</color>! Уничтожьте <color=#FABD2F>{1}</color> рейдеров.",
                ["BossWaveSpawned"] = "<color=#F28C52>[Министерство мира]</color> БОСС ВОЛНЫ <color=#FABD2F>{0}</color>: <color=#FB4934>{1}</color> вышел на штурм!",
                ["WaveCleared"] = "<color=#FABD2F>[RaidMe]</color> Волна {0} отбита! Выберите усиление ({1} с).",
                ["DirectorForecast"] = "<color=#F28C52>[Министерство мира]</color> Тактика ИИ: <color=#FABD2F>{0}</color> | Модификатор: <color=#FB4934>{1}</color>!",
                ["CardPicked"] = "<color=#FABD2F>[RaidMe]</color> Получена карта: <color=#FABD2F>{0}</color>.",
                ["SpecPicked"] = "<color=#FABD2F>[RaidMe]</color> Стартовая ветка: <color=#FABD2F>{0}</color>.",
                ["SkipRepaired"] = "<color=#FABD2F>[RaidMe]</color> Экстренный ремонт: +{0}% HP для {1} блоков и турелей!",
                ["RerollUsed"] = "<color=#FABD2F>[RaidMe]</color> Карты обновлены!",
                ["RerollNeedCoins"] = "<color=#FABD2F>[RaidMe]</color> Нужно {0} котокоинов для реролла.",
                ["KfcV50Broadcast"] = "<color=#F28C52>[Министерство мира]</color> <color=#FABD2F>{0}</color> реально скинул 50 монет! Сброшено 8 яростных бройлеров!",
                ["KfcThursdayAuto"] = "<color=#FABD2F>[RaidMe]</color> Безумный четверг! Бройлеры автоматически усилены до 8 шт.!",
                ["ChickenKingBorn"] = "<color=#FABD2F>[RaidMe]</color> 6 бройлеров слились в гигантского <color=#FABD2F>Короля-бройлера 3.5x</color>!",
                ["BossShieldBroken"] = "<color=#FABD2F>[RaidMe]</color> Щит босса ПРОБИТ!",
                ["BossContinueGreed"] = "<color=#F28C52>[Министерство мира]</color> <color=#FABD2F>{0}</color> отказался от эвакуации на волне {1} и пошёл <color=#FB4934>ЖАДНИЧАТЬ ДАЛЬШЕ!</color>",
                ["VictoryDefender"] = "<color=#F28C52>[Министерство мира]</color> Успешный выход на волне <color=#FABD2F>{0}</color>! Открытый ящик снаружи. Награда: <color=#FABD2F>{1}</color> котокоинов и <color=#FABD2F>+{2}</color> XP.",
                ["BroadcastVictory"] = "<color=#F28C52>[Министерство мира]</color> <color=#FABD2F>{0}</color> прошёл волну {2} ({1}) и сохранил прописку!",
                ["BroadcastGrandVictory"] = "<color=#F28C52>[Министерство мира]</color> <color=#FABD2F>{0}</color> покорил волну {2} ({1}) и получил бессрочную прописку!",
                ["LossTcDestroyed"] = "<color=#F28C52>[Министерство мира]</color> Шкаф разрушен! Принудительный переезд (опыт сохранён).",
                ["LossFoundationsGone"] = "<color=#F28C52>[Министерство мира]</color> Все фундаменты разрушены! Штурм провален.",
                ["LossTimeout"] = "<color=#F28C52>[Министерство мира]</color> Время волны истекло.",
                ["LossAbandoned"] = "<color=#F28C52>[Министерство мира]</color> Защитники покинули базу.",
                ["AbsentWarning"] = "<color=#FABD2F>[RaidMe]</color> Вернитесь к базе за {0} с, иначе поражение!",
                ["BroadcastLoss"] = "<color=#F28C52>[Министерство мира]</color> База <color=#FABD2F>{0}</color> ({1}) пала на волне {3} ({2}).",
                ["LossReasonTc"] = "шкаф уничтожен",
                ["LossReasonFoundations"] = "фундаменты снесены",
                ["LossReasonTimeout"] = "вышло время",
                ["LossReasonAbandoned"] = "база брошена",
                ["BlockBuildCombat"] = "<color=#FABD2F>[RaidMe]</color> Строительство отключено во время боя (ремонт киянкой разрешён).",
                ["BlockUpgradeCombat"] = "<color=#FABD2F>[RaidMe]</color> Улучшение стен отключено во время боя.",
                ["BlockRemoveCombat"] = "Удаление построек отключено во время боя RaidMe.",
                ["PendingRefundDelivered"] = "<color=#FABD2F>[RaidMe]</color> Возвращено шашек RaidMe: {0}.",
                ["EventDropReceived"] = "<color=#F28C52>[Министерство мира]</color> Бонусный трофей: <color=#FABD2F>{0}</color>!",
                ["HudCountdownTitle"] = "20 МИН ДО ПЕРЕЕЗДА — СТАРТ ЧЕРЕЗ {0}с",
                ["HudCountdownSub"] = "{0} | Выберите ветку или /raidme cancel",
                ["HudCombatTitle"] = "{0} | ВОЛНА {1}/{2} | ОСТАЛОСЬ {3}",
                ["HudEndlessTitle"] = "{0} | БЕСК. ВОЛНА {1} | ОСТАЛОСЬ {2}",
                ["HudCombatSub"] = "TC {0} | Фунд. {1}/{2} | {3} | {4}",
                ["HudBreatherSub"] = "Выбор карты ({0}с) | TC {1} | Фунд. {2}/{3}",
                ["HudDecisionSub"] = "Босс пал! Выйти или жадничать ({0}с) | TC {1}",
                ["HelpText"] = "<color=#FABD2F>=== 20 минут до переезда (RaidMe v2.0) ===</color>\nКупите в /shop или выбейте шашку RaidMe [T1-T4] и бросьте в зоне своего шкафа.\nКоманды: <color=#FABD2F>/raidme cancel</color> | <color=#FABD2F>/raidme status</color> | <color=#FABD2F>/raidme top</color>",
                ["TopEmpty"] = "<color=#FABD2F>[RaidMe]</color> Пока нет рекордов волн в этом вайпе.",
                ["TopHeader"] = "<color=#FABD2F>=== Топ защитников (20 минут до переезда) ===</color>"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string ResolveLang(string userId)
        {
            string code = string.IsNullOrEmpty(userId) ? "en" : (lang.GetLanguage(userId) ?? "en");
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            return "en";
        }

        private string ResolveLang(BasePlayer player) => ResolveLang(player?.UserIDString);

        private string MsgForLang(string langCode, string key, params object[] args)
        {
            string template = lang.GetMessageByLanguage(key, this, langCode);
            if (string.IsNullOrEmpty(template)) template = lang.GetMessageByLanguage(key, this, "en") ?? key;
            return args == null || args.Length == 0 ? template : string.Format(CultureInfo.InvariantCulture, template, args);
        }

        private string Msg(BasePlayer player, string key, params object[] args) => MsgForLang(ResolveLang(player), key, args);

        private static string TierDisplayName(TierConfig tier, string langCode)
        {
            if (tier == null) return "RaidMe";
            if (langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return tier.NameZh;
            if (langCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return tier.NameRu;
            return tier.NameEn;
        }

        private static string FlareDisplayName(TierConfig tier, string langCode)
        {
            if (tier == null) return "RaidMe Flare";
            if (langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return tier.FlareNameZh;
            if (langCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return tier.FlareNameRu;
            return tier.FlareNameEn;
        }

        private static string CardName(CardDefinition c, string langCode)
        {
            if (c == null) return string.Empty;
            if (langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return c.NameZh;
            if (langCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return c.NameRu;
            return c.NameEn;
        }

        private static string CardDesc(CardDefinition c, string langCode)
        {
            if (c == null) return string.Empty;
            if (langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return c.DescZh;
            if (langCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return c.DescRu;
            return c.DescEn;
        }

        private static string BranchLabel(CardBranch branch, string langCode)
        {
            bool zh = langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = langCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
            switch (branch)
            {
                case CardBranch.Turret: return zh ? "自动炮塔流" : (ru ? "Турели" : "Auto-Turret");
                case CardBranch.Gun: return zh ? "吃枣改枪流" : (ru ? "Оружие" : "Gunsmith");
                case CardBranch.Trap: return zh ? "工事陷阱流" : (ru ? "Ловушки" : "Fortifications");
                case CardBranch.Wall: return zh ? "建筑反伤流" : (ru ? "Стены" : "Thorns Base");
                case CardBranch.Summon: return zh ? "KFC 召唤流" : (ru ? "Призыв KFC" : "KFC Summons");
                default: return zh ? "跨流派融合" : (ru ? "Синергия" : "Synergy");
            }
        }

        private static string AffixLabel(EnemyAffix affix, string langCode)
        {
            bool zh = langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = langCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
            switch (affix)
            {
                case EnemyAffix.Haste996: return zh ? "996 冲业绩(移速/爆破+20%)" : (ru ? "Аврал 996 (+20% темп)" : "996 Crunch (+20% speed/CD)");
                case EnemyAffix.ArmorVest: return zh ? "劳保防弹服(减伤20%)" : (ru ? "Бронежилеты (-20% урона)" : "Safety Vests (-20% dmg)");
                case EnemyAffix.ScapegoatBomb: return zh ? "临时工背锅(死后残爆)" : (ru ? "Посмертный подрыв" : "Deadman Blast");
                case EnemyAffix.IncendiaryWarhead: return zh ? "加薪燃烧弹(火箭附灼烧)" : (ru ? "Зажигательные ракеты" : "Incendiary Rockets");
                default: return zh ? "专项护盾(首击15%盾)" : (ru ? "Стартовый щит 15%" : "15% Spawn Shield");
            }
        }

        private static string TacticLabel(DirectorTactic tactic, string langCode)
        {
            bool zh = langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = langCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
            switch (tactic)
            {
                case DirectorTactic.CounterTurret: return zh ? "反炮台分队(烟雾+火箭狙)" : (ru ? "Анти-турели (дым+РПГ)" : "Anti-Turret Squad (Smoke + RPG Snipers)");
                case DirectorTactic.CounterTrap: return zh ? "远程重炮营(避开陷阱轰墙)" : (ru ? "Дальний обстрел стен" : "Long-Range Siege Rockets");
                case DirectorTactic.CounterGun: return zh ? "360度四面分兵快冲" : (ru ? "Штурм со всех сторон" : "360-Degree Multi-Flank Rush");
                case DirectorTactic.CounterSummon: return zh ? "夜市喷火清鸡分队" : (ru ? "Огнемётчики против кур" : "Flame Cleaners vs Summons");
                default: return zh ? "标准混编拆迁队" : (ru ? "Стандартный штурм" : "Balanced Demolition Squad");
            }
        }

        private static string BossDisplayName(int stage, string langCode)
        {
            bool zh = langCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = langCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
            int idx = ((stage - 1) % 4) + 1;
            switch (idx)
            {
                case 1: return zh ? "强拆项目经理" : (ru ? "Менеджер по сносу" : "Demolition Project Manager");
                case 2: return zh ? "违建办特勤队长" : (ru ? "Капитан по сносу" : "Code Enforcement Captain");
                case 3: return zh ? "移民局高级督察（双子）" : (ru ? "Инспекторы-близнецы" : "Senior Eviction Twins");
                default: return zh ? "和平部终极验收专员" : (ru ? "Главный инспектор мира" : "Chief Peace Acceptance Officer");
            }
        }

        private void BroadcastLocalized(string key, Func<string, object[]> argsFactory)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected || p.IsNpc) continue;
                string langCode = ResolveLang(p);
                object[] args = argsFactory != null ? argsFactory(langCode) : null;
                p.ChatMessage(MsgForLang(langCode, key, args));
            }
        }

        private void NotifyDefenders(RaidSession s, string key, Func<string, object[]> argsFactory = null)
        {
            if (s == null) return;
            foreach (ulong uid in s.DefenderIds)
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected || p.IsNpc) continue;
                string langCode = ResolveLang(p);
                object[] args = argsFactory != null ? argsFactory(langCode) : null;
                p.ChatMessage(MsgForLang(langCode, key, args));
            }
        }

        #endregion

        #region Flare Items, GUIShop ItemProvider & Public APIs

        private TierConfig FindTierByKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            tiersByKey.TryGetValue(key.Trim(), out TierConfig tier);
            return tier;
        }

        private TierConfig FindTierBySkin(ulong skin)
        {
            if (skin == 0UL) return null;
            tiersBySkin.TryGetValue(skin, out TierConfig tier);
            return tier;
        }

        private Item CreateFlareItem(TierConfig tier, int amount, BasePlayer receiver)
        {
            if (tier == null) return null;
            ItemDefinition def = ItemManager.FindItemDefinition(FlareShortname);
            if (def == null) return null;
            Item item = ItemManager.Create(def, Math.Max(1, amount), tier.SkinId);
            if (item == null) return null;
            item.name = FlareDisplayName(tier, receiver != null ? ResolveLang(receiver) : "zh-CN");
            item.MarkDirty();
            return item;
        }

        private bool GiveFlareToPlayer(BasePlayer player, TierConfig tier, int amount, bool allowDrop)
        {
            if (player == null || tier == null || amount <= 0) return false;
            Item item = CreateFlareItem(tier, amount, player);
            if (item == null) return false;
            if (player.inventory.GiveItem(item)) return true;
            if (allowDrop)
            {
                item.Drop(player.GetDropPosition(), player.GetDropVelocity());
                return true;
            }
            item.Remove();
            return false;
        }

        private void RefreshPlayerFlareNames(BasePlayer player)
        {
            if (player?.inventory == null) return;
            string langCode = ResolveLang(player);
            RefreshContainerFlares(player.inventory.containerMain, langCode);
            RefreshContainerFlares(player.inventory.containerBelt, langCode);
        }

        private void RefreshContainerFlares(ItemContainer container, string langCode)
        {
            if (container?.itemList == null) return;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (item?.info == null || item.info.shortname != FlareShortname) continue;
                TierConfig tier = FindTierBySkin(item.skin);
                if (tier == null) continue;
                string desired = FlareDisplayName(tier, langCode);
                if (!string.Equals(item.name, desired, StringComparison.Ordinal))
                {
                    item.name = desired;
                    item.MarkDirty();
                }
            }
        }

        private object CanRecycle(Recycler recycler, Item item)
        {
            if (item == null) return null;
            if (item.info?.shortname == FlareShortname && tiersBySkin.ContainsKey(item.skin)) return false;
            return null;
        }

        [HookMethod("CanShopBuy")]
        private bool CanShopBuy(string shortname, ulong skin)
        {
            if (!config.Enabled || !config.AllowShopPurchase || shortname != FlareShortname) return false;
            return FindTierBySkin(skin) != null;
        }

        [HookMethod("GetShopDisplayName")]
        private string GetShopDisplayName(string shortname, ulong skin, string playerId)
        {
            if (shortname != FlareShortname) return null;
            TierConfig tier = FindTierBySkin(skin);
            return tier == null ? null : FlareDisplayName(tier, ResolveLang(playerId));
        }

        [HookMethod("CreateShopItem")]
        private Item CreateShopItem(string shortname, ulong skin)
        {
            if (shortname != FlareShortname) return null;
            TierConfig tier = FindTierBySkin(skin);
            return tier == null ? null : CreateFlareItem(tier, 1, null);
        }

        [HookMethod("IsShopItem")]
        private bool IsShopItem(Item actual, string shortname, ulong skin)
        {
            if (actual == null || !actual.IsValid() || actual.info == null) return false;
            if (shortname != FlareShortname || actual.info.shortname != FlareShortname) return false;
            if (skin == 0UL || actual.skin != skin || !tiersBySkin.ContainsKey(skin)) return false;
            return actual.blueprintTarget == 0 && actual.instanceData == null && actual.amount >= 1;
        }

        [HookMethod("IsTcInActiveRaid")]
        public bool IsTcInActiveRaid(ulong tcNetId)
        {
            if (tcNetId == 0UL || !tcToSession.TryGetValue(tcNetId, out RaidSession s)) return false;
            return s.Phase != RaidPhase.Countdown;
        }

        [HookMethod("CreateFlare")]
        public Item CreateFlare(string tierKey, int amount = 1, BasePlayer owner = null)
        {
            TierConfig tier = FindTierByKey(tierKey);
            return tier == null ? null : CreateFlareItem(tier, Math.Max(1, amount), owner);
        }

        [HookMethod("TryInjectEventDrop")]
        public bool TryInjectEventDrop(ItemContainer container, string sourceKey)
        {
            if (!config.Enabled || container == null || string.IsNullOrWhiteSpace(sourceKey)) return false;
            if (config.EventDropSources == null || !config.EventDropSources.TryGetValue(sourceKey.Trim(), out DropSourceConfig src)) return false;
            if (src == null || !src.Enabled || src.Chance <= 0f) return false;
            if (UnityEngine.Random.value > src.Chance) return false;

            TierConfig tier = FindTierByKey(src.TierKey);
            if (tier == null) return false;

            Item flare = CreateFlareItem(tier, 1, null);
            if (flare == null) return false;

            if (container.itemList.Count >= container.capacity && container.capacity < 30)
            {
                container.capacity = container.itemList.Count + 1;
            }
            if (!flare.MoveToContainer(container, -1, false))
            {
                flare.Remove();
                return false;
            }
            return true;
        }

        [HookMethod("TryDeliverEventDrop")]
        public bool TryDeliverEventDrop(object recipientsObj, string sourceKey)
        {
            if (!config.Enabled || recipientsObj == null || string.IsNullOrWhiteSpace(sourceKey)) return false;
            if (config.EventDropSources == null || !config.EventDropSources.TryGetValue(sourceKey.Trim(), out DropSourceConfig src)) return false;
            if (src == null || !src.Enabled || src.Chance <= 0f) return false;
            if (UnityEngine.Random.value > src.Chance) return false;

            TierConfig tier = FindTierByKey(src.TierKey);
            if (tier == null) return false;

            List<ulong> ids = ExtractSteamIds(recipientsObj);
            if (ids.Count == 0) return false;

            var online = new List<BasePlayer>();
            for (int i = 0; i < ids.Count; i++)
            {
                BasePlayer p = BasePlayer.FindByID(ids[i]);
                if (p != null && p.IsConnected && !p.IsNpc) online.Add(p);
            }

            if (online.Count > 0)
            {
                BasePlayer winner = online[UnityEngine.Random.Range(0, online.Count)];
                if (GiveFlareToPlayer(winner, tier, 1, allowDrop: false))
                {
                    winner.ChatMessage(Msg(winner, "EventDropReceived", FlareDisplayName(tier, ResolveLang(winner))));
                    return true;
                }
                QueueOfflineRefund(winner.userID, tier.Key);
                SaveDataStore();
                return true;
            }

            ulong fallbackId = ids[UnityEngine.Random.Range(0, ids.Count)];
            QueueOfflineRefund(fallbackId, tier.Key);
            SaveDataStore();
            return true;
        }

        #endregion

        #region Flare Handling, Anti-Cheese Validation & DefenseLine Scanner

        private void OnExplosiveThrown(BasePlayer player, BaseEntity entity, ThrownWeapon item)
        {
            HandleFlareTrigger(player, entity, item);
        }

        private void OnExplosiveDropped(BasePlayer player, BaseEntity entity)
        {
            HandleFlareTrigger(player, entity, player?.GetHeldEntity() as ThrownWeapon);
        }

        private void HandleFlareTrigger(BasePlayer player, BaseEntity entity, ThrownWeapon weapon)
        {
            if (player == null || player.IsNpc) return;

            ulong skin = entity != null && entity.skinID != 0UL
                ? entity.skinID
                : (weapon?.GetItem()?.skin ?? player.GetActiveItem()?.skin ?? 0UL);
            if (skin == 0UL) return;

            TierConfig tier = FindTierBySkin(skin);
            if (tier == null) return;

            string itemShortname = weapon?.GetItem()?.info?.shortname ?? player.GetActiveItem()?.info?.shortname;
            if (!string.IsNullOrEmpty(itemShortname) && itemShortname != FlareShortname) return;

            ulong netId = entity?.net != null ? entity.net.ID.Value : 0UL;
            if (netId != 0UL && !queuedFlareEntities.Add(netId)) return;

            if (entity != null)
            {
                entity.CancelInvoke();
                if (!entity.IsDestroyed) entity.Kill();
            }

            ulong userId = player.userID;
            NextTick(() =>
            {
                if (netId != 0UL) queuedFlareEntities.Remove(netId);
                if (entity != null && !entity.IsDestroyed)
                {
                    entity.CancelInvoke();
                    entity.Kill();
                }

                BasePlayer target = BasePlayer.FindByID(userId);
                if (target == null || !target.IsConnected)
                {
                    QueueOfflineRefund(userId, tier.Key);
                    SaveDataStore();
                    return;
                }

                if (!TryStartRaidForPlayer(target, tier, out string failMsg))
                {
                    GiveFlareToPlayer(target, tier, 1, allowDrop: true);
                    target.ChatMessage(failMsg + "\n" + Msg(target, "FlareRefunded"));
                }
            });
        }

        private bool TryStartRaidForPlayer(BasePlayer player, TierConfig tier, out string failReason)
        {
            failReason = string.Empty;

            if (!config.Enabled) { failReason = Msg(player, "Disabled"); return false; }
            if (dataLoadFailed) { failReason = Msg(player, "DataLocked"); return false; }
            if (!permission.UserHasPermission(player.UserIDString, PermUse) && !permission.UserHasPermission(player.UserIDString, PermAdmin))
            {
                failReason = Msg(player, "NoPermission");
                return false;
            }
            if (activeSessions.Count >= Math.Max(1, config.MaxConcurrentRaids))
            {
                failReason = Msg(player, "MaxConcurrent", activeSessions.Count, config.MaxConcurrentRaids);
                return false;
            }

            HashSet<ulong> teamIds = GetTeamMemberSet(player);
            foreach (RaidSession existing in activeSessions.Values)
            {
                if (existing.OwnerId == player.userID || existing.DefenderIds.Contains(player.userID))
                {
                    failReason = Msg(player, "AlreadyInRaid");
                    return false;
                }
                foreach (ulong mid in teamIds)
                {
                    if (existing.DefenderIds.Contains(mid))
                    {
                        failReason = Msg(player, "AlreadyInRaid");
                        return false;
                    }
                }
            }

            BuildingPrivlidge tc = player.GetBuildingPrivilege();
            if (tc == null || tc.IsDestroyed || tc.net == null || !tc.IsAuthed(player))
            {
                failReason = Msg(player, "NeedAuthorizedTc");
                return false;
            }

            ulong tcNetId = tc.net.ID.Value;
            if (tcToSession.ContainsKey(tcNetId))
            {
                failReason = Msg(player, "TcAlreadyActive");
                return false;
            }

            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (store != null && store.TcCooldownUntil.TryGetValue(tcNetId, out long tcCdUntil) && tcCdUntil > nowUnix)
            {
                failReason = Msg(player, "TcOnCooldown", FormatDuration(tcCdUntil - nowUnix));
                return false;
            }
            if (store != null && store.PlayerCooldownUntil.TryGetValue(player.userID, out long pCdUntil) && pCdUntil > nowUnix)
            {
                failReason = Msg(player, "PlayerOnCooldown", FormatDuration(pCdUntil - nowUnix));
                return false;
            }

            BuildingManager.Building building = tc.GetBuilding();
            if (building == null || building.buildingBlocks == null)
            {
                failReason = Msg(player, "TooFewFoundations", config.Validation.MinFoundations, 0);
                return false;
            }

            var foundations = new List<BuildingBlock>();
            Vector3 sumPos = Vector3.zero;
            foreach (BuildingBlock block in building.buildingBlocks)
            {
                if (block == null || block.IsDestroyed || block.net == null) continue;
                if (IsFoundationBlock(block))
                {
                    foundations.Add(block);
                    sumPos += block.transform.position;
                }
            }

            if (foundations.Count < config.Validation.MinFoundations)
            {
                failReason = Msg(player, "TooFewFoundations", config.Validation.MinFoundations, foundations.Count);
                return false;
            }
            if (foundations.Count > config.Validation.MaxFoundations)
            {
                failReason = Msg(player, "TooManyFoundations", foundations.Count, config.Validation.MaxFoundations);
                return false;
            }

            Vector3 baseCenter = sumPos / foundations.Count;
            float baseRadius = 12f;
            foreach (BuildingBlock block in building.buildingBlocks)
            {
                if (block == null || block.IsDestroyed) continue;
                float d = FlatDistance(block.transform.position, baseCenter);
                if (d > baseRadius) baseRadius = d;
            }
            baseRadius = Mathf.Clamp(baseRadius, 12f, 48f);

            if (IsInsideBuildSite(tc.transform.position) || IsInsideBuildSite(baseCenter))
            {
                failReason = Msg(player, "BlockedBuildSite");
                return false;
            }
            if (IsNearMonumentOrSafeZone(baseCenter, config.Validation.MinMonumentDistanceMeters))
            {
                failReason = Msg(player, "TooCloseMonument", Mathf.RoundToInt(config.Validation.MinMonumentDistanceMeters));
                return false;
            }
            if (!ValidatePointTerrain(tc.transform.position, tc.transform.rotation, player, out failReason)) return false;

            for (int i = 0; i < foundations.Count; i++)
            {
                BuildingBlock f = foundations[i];
                if (IsInsideBuildSite(f.transform.position))
                {
                    failReason = Msg(player, "BlockedBuildSite");
                    return false;
                }
                if (!ValidatePointTerrain(f.transform.position, f.transform.rotation, player, out failReason)) return false;
            }

            List<Vector3> spawnPoints = FindPerimeterSpawnPoints360(baseCenter, baseRadius);
            if (spawnPoints.Count < Math.Max(1, config.Validation.MinSpawnPoints))
            {
                failReason = Msg(player, "NoSpawnPerimeter", config.Validation.MinSpawnPoints);
                return false;
            }

            float rtNow = Time.realtimeSinceStartup;
            var session = new RaidSession
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 12),
                Tier = tier,
                OwnerId = player.userID,
                OwnerName = player.displayName,
                TargetTc = tc,
                TargetTcNetId = tcNetId,
                TargetBuildingId = building.ID,
                BaseCenter = baseCenter,
                BaseRadius = baseRadius,
                Foundations = foundations,
                InitialFoundationCount = foundations.Count,
                SpawnPoints = spawnPoints,
                Phase = RaidPhase.Countdown,
                CountdownEndsAt = rtNow + Mathf.Max(5f, config.PrepCountdownSeconds),
                LastCountdownNotice = Mathf.CeilToInt(config.PrepCountdownSeconds),
                NextAutoRepairAt = rtNow + 6f,
                NextFortificationTickAt = rtNow + 0.5f
            };

            for (int i = 0; i < foundations.Count; i++)
            {
                session.FoundationNetIds.Add(foundations[i].net.ID.Value);
            }

            PopulateSessionParticipants(session, player, tc);
            foreach (ulong uid in session.DefenderIds)
            {
                session.FreeRerolls[uid] = Math.Max(0, config.Roguelike.StartingFreeRerolls);
            }

            activeSessions[session.Id] = session;
            tcToSession[tcNetId] = session;

            // Scan base fortifications so players see live confirmation before combat begins
            ScanBaseFortifications(session, activateProtections: false);

            if (config.Marker.Enabled && EventCore != null && EventCore.IsLoaded)
            {
                string markerLabel = $"RaidMe {tier.Key.ToUpperInvariant()} ({player.displayName})";
                float metersPerUnit = Mathf.Max(50f, config.Marker.MetersPerRadiusUnit);
                float minR = Mathf.Clamp(config.Marker.MinRadius, 0.05f, 2.0f);
                float maxR = Mathf.Clamp(config.Marker.MaxRadius, minR, 2.5f);
                float markerRadius = Mathf.Clamp((baseRadius + Mathf.Max(0f, config.Marker.PaddingMeters)) / metersPerUnit, minR, maxR);
                session.MarkerId = EventCore.Call("CreateMarker", EventTag, baseCenter, markerLabel,
                    markerRadius, config.Marker.ColorHex, Mathf.Clamp01(config.Marker.Alpha), config.Marker.OutlineHex) as string;
            }

            int secs = Mathf.RoundToInt(Mathf.Max(5f, config.PrepCountdownSeconds));
            int onlineTurrets = CountOnlineTurrets(session);
            int trapCount = session.Defense.Barricades.Count + session.Defense.Landmines.Count +
                            session.Defense.BearTraps.Count + session.Defense.GunTraps.Count +
                            session.Defense.FlameTurrets.Count + session.Defense.TeslaCoils.Count +
                            session.Defense.HighWalls.Count;

            NotifyDefenders(session, "CountdownWarning", l => new object[] { TierDisplayName(tier, l), secs });
            NotifyDefenders(session, "FortScanSummary", _ => new object[] { foundations.Count, onlineTurrets, trapCount });

            // Opening 5-Choice Specialization during countdown!
            OpenOpeningSpecializationForDefenders(session);
            UpdateHudForSession(session);
            Puts($"RaidMe v2 countdown started: {session.Id} tier={tier.Key} owner={player.displayName}({player.userID}) foundations={foundations.Count} turrets={onlineTurrets} traps={trapCount} spawns={spawnPoints.Count}");
            return true;
        }

        private void ScanBaseFortifications(RaidSession s, bool activateProtections)
        {
            RestoreBaseFortifications(s);
            DefenseLineCache d = s.Defense;
            d.Turrets.Clear();
            d.Barricades.Clear();
            d.Landmines.Clear();
            d.BearTraps.Clear();
            d.GunTraps.Clear();
            d.FlameTurrets.Clear();
            d.TeslaCoils.Clear();
            d.HighWalls.Clear();
            d.DefenseEntityIds.Clear();

            float scanRadius = s.BaseRadius + Mathf.Clamp(config.Roguelike.FortificationScanPaddingMeters, 8f, 32f);
            var seen = new HashSet<ulong>();

            // Scan deployed & construction layers around the base footprint
            int hits = Physics.OverlapSphereNonAlloc(s.BaseCenter, scanRadius, overlapBuffer, layerMaskStructure, QueryTriggerInteraction.Collide);
            if (hits >= overlapBuffer.Length)
            {
                // Large fortified compound fallback: iterate building decay entities & Physics.OverlapSphere
                Collider[] allCols = Physics.OverlapSphere(s.BaseCenter, scanRadius, layerMaskStructure, QueryTriggerInteraction.Collide);
                for (int i = 0; i < allCols.Length; i++) RegisterFortificationCollider(s, allCols[i], seen, activateProtections);
            }
            else
            {
                for (int i = 0; i < hits; i++) RegisterFortificationCollider(s, overlapBuffer[i], seen, activateProtections);
            }
        }

        private void RegisterFortificationCollider(RaidSession s, Collider col, HashSet<ulong> seen, bool activateProtections)
        {
            if (col == null) return;
            BaseEntity ent = col.ToBaseEntity();
            if (ent == null || ent.IsDestroyed || ent.net == null) return;
            ulong id = ent.net.ID.Value;
            if (!seen.Add(id)) return;
            if (!IsTargetBaseEntity(s, ent)) return;

            DefenseLineCache d = s.Defense;
            if (ent is AutoTurret turret)
            {
                d.Turrets.Add(turret);
                d.DefenseEntityIds.Add(id);
            }
            else if (ent is Barricade barricade)
            {
                d.Barricades.Add(barricade);
                d.DefenseEntityIds.Add(id);
                if (activateProtections && barricade.NpcTriggerBox != null)
                {
                    barricade.NpcTriggerBox.enabled = false;
                    barricade.NpcTriggerBox.gameObject.SetActive(false);
                    d.DisabledTriggerBoxes.Add(barricade.NpcTriggerBox);
                }
            }
            else if (ent is Landmine mine)
            {
                d.Landmines.Add(mine);
                d.DefenseEntityIds.Add(id);
            }
            else if (ent is BearTrap bearTrap)
            {
                d.BearTraps.Add(bearTrap);
                d.DefenseEntityIds.Add(id);
            }
            else if (ent is GunTrap gunTrap)
            {
                d.GunTraps.Add(gunTrap);
                d.DefenseEntityIds.Add(id);
            }
            else if (ent is FlameTurret flameTurret)
            {
                d.FlameTurrets.Add(flameTurret);
                d.DefenseEntityIds.Add(id);
            }
            else if (ent is TeslaCoil tesla)
            {
                d.TeslaCoils.Add(tesla);
                d.DefenseEntityIds.Add(id);
                if (activateProtections && !d.SavedTeslaSelfDmg.ContainsKey(id))
                {
                    d.SavedTeslaSelfDmg[id] = tesla.maxDischargeSelfDamageSeconds;
                    tesla.maxDischargeSelfDamageSeconds = 99999f;
                }
            }
            else if (ent is BaseCombatEntity bce)
            {
                string sp = ent.ShortPrefabName ?? string.Empty;
                if (sp.IndexOf("wall.external.high", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    d.HighWalls.Add(bce);
                    d.DefenseEntityIds.Add(id);
                }
            }
        }

        private void RestoreBaseFortifications(RaidSession s)
        {
            if (s?.Defense == null) return;
            DefenseLineCache d = s.Defense;

            for (int i = 0; i < d.DisabledTriggerBoxes.Count; i++)
            {
                NPCBarricadeTriggerBox box = d.DisabledTriggerBoxes[i];
                if (box != null)
                {
                    box.gameObject.SetActive(true);
                    box.enabled = true;
                }
            }
            d.DisabledTriggerBoxes.Clear();

            for (int i = 0; i < d.TeslaCoils.Count; i++)
            {
                TeslaCoil tesla = d.TeslaCoils[i];
                if (tesla != null && !tesla.IsDestroyed && tesla.net != null &&
                    d.SavedTeslaSelfDmg.TryGetValue(tesla.net.ID.Value, out float orig))
                {
                    tesla.maxDischargeSelfDamageSeconds = orig;
                }
            }
            d.SavedTeslaSelfDmg.Clear();

            for (int i = 0; i < d.TempPddMines.Count; i++)
            {
                Landmine m = d.TempPddMines[i];
                if (m != null && !m.IsDestroyed)
                {
                    if (m.net != null) tempMineToSession.Remove(m.net.ID.Value);
                    m.Kill();
                }
            }
            d.TempPddMines.Clear();
            d.PendingMineRegens.Clear();
        }

        private static int CountOnlineTurrets(RaidSession s)
        {
            int count = 0;
            for (int i = 0; i < s.Defense.Turrets.Count; i++)
            {
                AutoTurret t = s.Defense.Turrets[i];
                if (t != null && !t.IsDestroyed && t.IsOnline()) count++;
            }
            return count;
        }

        private static bool IsFoundationBlock(BuildingBlock block)
        {
            if (block == null) return false;
            string sp = block.ShortPrefabName;
            return sp == "foundation" || sp == "foundation.triangle";
        }

        private bool IsInsideBuildSite(Vector3 pos)
        {
            if (CatBuildSites == null || !CatBuildSites.IsLoaded) return false;
            try
            {
                object res = CatBuildSites.Call("IsNearBuildSite", pos, config.Validation.BuildSitePaddingMeters);
                return res is bool b && b;
            }
            catch { return false; }
        }

        private bool IsNearMonumentOrSafeZone(Vector3 pos, float minDist)
        {
            if (minDist > 0f)
            {
                float sq = minDist * minDist;
                for (int i = 0; i < monumentPositions.Count; i++)
                {
                    Vector3 mp = monumentPositions[i];
                    float dx = pos.x - mp.x;
                    float dz = pos.z - mp.z;
                    if (dx * dx + dz * dz < sq) return true;
                }
            }

            int hits = Physics.OverlapSphereNonAlloc(pos, 25f, overlapBuffer);
            for (int i = 0; i < hits; i++)
            {
                Collider c = overlapBuffer[i];
                if (c == null) continue;
                if (c.GetComponent<TriggerSafeZone>() != null || c.GetComponentInParent<TriggerSafeZone>() != null) return true;
            }
            return false;
        }

        private bool ValidatePointTerrain(Vector3 pos, Quaternion rot, BasePlayer player, out string failReason)
        {
            failReason = string.Empty;
            ValidationConfig v = config.Validation;
            float terrainY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(pos) : pos.y;

            if (pos.y < terrainY - v.MaxBelowTerrainMeters)
            {
                failReason = Msg(player, "InvalidCave");
                return false;
            }
            if (pos.y > terrainY + v.MaxAboveTerrainMeters)
            {
                failReason = Msg(player, "InvalidSky", v.MaxAboveTerrainMeters.ToString("0.#", CultureInfo.InvariantCulture));
                return false;
            }

            if (v.SkyClearanceMeters > 1f)
            {
                Vector3 skyOrigin = pos + Vector3.up * 1.25f;
                int skyHits = Physics.RaycastNonAlloc(skyOrigin, Vector3.up, rayBuffer, v.SkyClearanceMeters, layerMaskWorldTerrain, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < skyHits; i++)
                {
                    Collider col = rayBuffer[i].collider;
                    if (col != null && IsRockOrTerrainCollider(col))
                    {
                        failReason = Msg(player, "InvalidCave");
                        return false;
                    }
                }
            }

            float waterY = GetSafeWaterHeight(pos);
            if (WaterLevel.Test(pos + Vector3.up * 0.2f, true, false) ||
                waterY > pos.y - 0.1f ||
                waterY > terrainY + v.MaxWaterDepthMeters)
            {
                failReason = Msg(player, "InvalidUnderwater");
                return false;
            }

            if (TerrainMeta.HeightMap != null)
            {
                float slope = Vector3.Angle(TerrainMeta.HeightMap.GetNormal(pos), Vector3.up);
                if (slope > v.MaxFoundationSlopeDegrees)
                {
                    failReason = Msg(player, "InvalidRockOverlap");
                    return false;
                }
            }

            int overlapCount = Physics.OverlapBoxNonAlloc(pos + Vector3.up * 0.45f, new Vector3(1.55f, 1.15f, 1.55f), overlapBuffer, rot, layerMaskWorld, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < overlapCount; i++)
            {
                Collider col = overlapBuffer[i];
                if (col != null && IsRockOrCliffCollider(col))
                {
                    failReason = Msg(player, "InvalidRockOverlap");
                    return false;
                }
            }

            return true;
        }

        private static float GetSafeWaterHeight(Vector3 pos)
        {
            float ocean = WaterSystem.OceanLevel;
            if (TerrainMeta.WaterMap == null) return ocean;
            float raw = TerrainMeta.WaterMap.GetHeight(pos);
            return raw > -100f ? Mathf.Max(raw, ocean) : ocean;
        }

        private static bool IsRockOrTerrainCollider(Collider col)
        {
            if (col == null) return false;
            return col is TerrainCollider || IsRockOrCliffCollider(col);
        }

        private static bool IsRockOrCliffCollider(Collider col)
        {
            if (col == null) return false;
            BaseEntity ent = col.ToBaseEntity();
            if (ent is ResourceEntity || ent is OreResourceEntity || ent is TreeEntity) return false;

            Transform t = col.transform;
            for (int depth = 0; depth < 4 && t != null; depth++)
            {
                string n = t.name;
                if (!string.IsNullOrEmpty(n))
                {
                    if (n.IndexOf("rock", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("cliff", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("boulder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("formation", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("cave", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("iceberg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("quarry", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
                t = t.parent;
            }
            return false;
        }

        private static bool TrySampleWalkablePosition(Vector3 raw, float maxDistance, out Vector3 snapped)
        {
            if (RustNavMeshHelpers.SamplePosition(raw, out NavMeshHit gen2Hit, maxDistance, RustNavMeshHelpers.AllAreas))
            {
                snapped = gen2Hit.position;
                return true;
            }
            if (NavMesh.SamplePosition(raw, out NavMeshHit legacyHit, maxDistance, NavMesh.AllAreas))
            {
                snapped = legacyHit.position;
                return true;
            }
            snapped = raw;
            return false;
        }

        // Sample 12 evenly distributed 30-degree angular sectors around the base so attacks come from 360 degrees
        private List<Vector3> FindPerimeterSpawnPoints360(Vector3 center, float baseRadius)
        {
            var points = new List<Vector3>();
            ValidationConfig v = config.Validation;
            float minR = Mathf.Max(22f, Mathf.Min(v.MinSpawnDistanceMeters, baseRadius + 15f));
            float maxR = Mathf.Max(minR + 18f, Mathf.Min(v.MaxSpawnDistanceMeters, baseRadius + 40f));

            const int sectors = 12;
            float[] ringFactors = { 0.25f, 0.55f, 0.85f, 1.0f };

            for (int sector = 0; sector < sectors; sector++)
            {
                bool foundInSector = false;
                float baseAngle = sector * (Mathf.PI * 2f / sectors);
                for (int ring = 0; ring < ringFactors.Length && !foundInSector; ring++)
                {
                    float radius = Mathf.Lerp(minR, maxR, ringFactors[ring]);
                    for (int sub = 0; sub < 2 && !foundInSector; sub++)
                    {
                        float angle = baseAngle + (sub == 0 ? 0f : 0.22f);
                        float x = center.x + Mathf.Cos(angle) * radius;
                        float z = center.z + Mathf.Sin(angle) * radius;
                        float y = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z)) : center.y;
                        Vector3 raw = new Vector3(x, y + 0.5f, z);

                        if (!TrySampleWalkablePosition(raw, 6f, out Vector3 p)) continue;
                        if (WaterLevel.Test(p + Vector3.up * 0.35f, true, false) || WaterLevel.GetWaterDepth(p, true, false) > 0.45f) continue;

                        if (TerrainMeta.HeightMap != null)
                        {
                            float ty = TerrainMeta.HeightMap.GetHeight(p);
                            if (Mathf.Abs(p.y - ty) > 4.5f) continue;
                            if (Vector3.Angle(TerrainMeta.HeightMap.GetNormal(p), Vector3.up) > v.MaxSpawnSlopeDegrees) continue;
                        }

                        int hits = Physics.OverlapSphereNonAlloc(p + Vector3.up * 1.0f, 1.6f, overlapBuffer, layerMaskStructure, QueryTriggerInteraction.Ignore);
                        if (hits > 0) continue;

                        Vector3 towardBase = center - p;
                        towardBase.y = 0f;
                        if (towardBase.sqrMagnitude < 1f) continue;
                        Vector3 dir = towardBase.normalized;
                        float approachDist = Mathf.Max(2f, towardBase.magnitude - baseRadius);
                        bool blocked = false;
                        for (int step = 1; step <= 2; step++)
                        {
                            Vector3 mid = p + dir * (approachDist * (step / 3f));
                            if (TerrainMeta.HeightMap != null) mid.y = TerrainMeta.HeightMap.GetHeight(mid);
                            if (WaterLevel.GetWaterDepth(mid, true, false) > 1.2f ||
                                (TerrainMeta.HeightMap != null && Vector3.Angle(TerrainMeta.HeightMap.GetNormal(mid), Vector3.up) > 52f))
                            {
                                blocked = true;
                                break;
                            }
                        }
                        if (blocked) continue;

                        points.Add(p);
                        foundInSector = true;
                    }
                }
            }

            return points;
        }

        private void PopulateSessionParticipants(RaidSession s, BasePlayer owner, BuildingPrivlidge tc)
        {
            s.DefenderIds.Clear();
            s.AllowedOwners.Clear();
            s.DefenderIds.Add(owner.userID);
            s.AllowedOwners.Add(owner.userID);

            foreach (ulong mid in GetTeamMemberSet(owner))
            {
                s.DefenderIds.Add(mid);
                s.AllowedOwners.Add(mid);
            }

            if (tc != null && tc.authorizedPlayers != null)
            {
                foreach (ulong authedId in tc.authorizedPlayers)
                {
                    if (authedId.IsSteamId())
                    {
                        s.DefenderIds.Add(authedId);
                        s.AllowedOwners.Add(authedId);
                    }
                }
            }
        }

        private HashSet<ulong> GetTeamMemberSet(BasePlayer player)
        {
            var result = new HashSet<ulong>();
            if (player == null) return result;
            result.Add(player.userID);

            if (EventCore != null && EventCore.IsLoaded)
            {
                object raw = EventCore.Call("GetCurrentTeamMembers", player.userID);
                foreach (ulong id in ExtractSteamIds(raw)) result.Add(id);
            }
            if (player.Team?.members != null)
            {
                foreach (ulong id in player.Team.members)
                {
                    if (id.IsSteamId()) result.Add(id);
                }
            }

            return result;
        }

        private static List<ulong> ExtractSteamIds(object raw)
        {
            var list = new List<ulong>();
            if (raw == null) return list;
            if (raw is ulong single && single.IsSteamId()) { list.Add(single); return list; }
            if (raw is IEnumerable<ulong> ulongs)
            {
                foreach (ulong id in ulongs) if (id.IsSteamId()) list.Add(id);
                return list;
            }
            if (raw is System.Collections.IEnumerable seq)
            {
                foreach (object item in seq)
                {
                    if (item is ulong u && u.IsSteamId()) list.Add(u);
                    else if (item is BasePlayer bp && !bp.IsNpc && bp.userID.IsSteamId()) list.Add(bp.userID);
                }
            }
            return list;
        }

        #endregion

        #region Combat State Machine, Streaming Waves, AI Director & 4-Stage Bosses

        private void TickAllSessions()
        {
            if (unloading) return;
            float rtNow = Time.realtimeSinceStartup;

            for (int i = graceSessions.Count - 1; i >= 0; i--)
            {
                if (rtNow >= graceSessions[i].ExpiresAt) graceSessions.RemoveAt(i);
            }

            // Prune expired or emptied reward crates
            if (rewardCrates.Count > 0)
            {
                foreach (KeyValuePair<ulong, RewardCrateRecord> kv in new List<KeyValuePair<ulong, RewardCrateRecord>>(rewardCrates))
                {
                    RewardCrateRecord rec = kv.Value;
                    bool emptyOrGone = rec.Crate == null || rec.Crate.IsDestroyed ||
                                       (rec.Crate.inventory != null && rec.Crate.inventory.itemList.Count == 0);
                    if (emptyOrGone || rtNow >= rec.ExpiresAt)
                    {
                        if (!string.IsNullOrEmpty(rec.MarkerId)) EventCore?.Call("RemoveMarker", rec.MarkerId);
                        if (rec.Crate != null && !rec.Crate.IsDestroyed && rtNow >= rec.ExpiresAt) rec.Crate.Kill();
                        rewardCrates.Remove(kv.Key);
                        CleanupOrphanMarkersIfIdle();
                    }
                }
            }

            // Prune emptied or expired NPC aggregated loot bags
            if (globalLootBags.Count > 0)
            {
                foreach (KeyValuePair<ulong, LootBagRecord> kv in new List<KeyValuePair<ulong, LootBagRecord>>(globalLootBags))
                {
                    LootBagRecord rec = kv.Value;
                    bool emptyOrGone = rec.Bag == null || rec.Bag.IsDestroyed ||
                                       (rec.Bag.inventory != null && rec.Bag.inventory.itemList.Count == 0);
                    if (emptyOrGone || rtNow >= rec.ExpiresAt)
                    {
                        if (rec.Bag != null && !rec.Bag.IsDestroyed) rec.Bag.Kill();
                        globalLootBags.Remove(kv.Key);
                        if (!string.IsNullOrEmpty(rec.SessionId) && activeSessions.TryGetValue(rec.SessionId, out RaidSession ownerSess))
                        {
                            ownerSess.LootBags.Remove(rec);
                        }
                    }
                }
            }

            if (activeSessions.Count == 0) return;

            foreach (RaidSession s in new List<RaidSession>(activeSessions.Values))
            {
                if (!activeSessions.ContainsKey(s.Id)) continue;
                TickSingleSession(s, rtNow);
            }
        }

        private void TickSingleSession(RaidSession s, float rtNow)
        {
            // Always convert due NPC corpses into nearby aggregated loot bags
            TickTrackedCorpses(s, rtNow);

            if (s.Phase == RaidPhase.Countdown)
            {
                if (s.TargetTc == null || s.TargetTc.IsDestroyed)
                {
                    CancelCountdownSession(s, refund: true);
                    return;
                }

                float remain = s.CountdownEndsAt - rtNow;
                if (remain <= 0f)
                {
                    BeginCombat(s, rtNow);
                    return;
                }

                int sec = Mathf.CeilToInt(remain);
                if ((sec == 15 || sec == 5) && s.LastCountdownNotice != sec)
                {
                    s.LastCountdownNotice = sec;
                    NotifyDefenders(s, "CountdownTick", _ => new object[] { sec });
                }

                UpdateHudForSession(s);
                return;
            }

            // Loss checks across Active / Breather / BossDecision
            if (s.TargetTc == null || s.TargetTc.IsDestroyed)
            {
                EndSessionLoss(s, "LossTcDestroyed", "LossReasonTc");
                return;
            }
            if (CountAliveFoundations(s) <= 0)
            {
                EndSessionLoss(s, "LossFoundationsGone", "LossReasonFoundations");
                return;
            }

            if (HasAnyDefenderInRange(s))
            {
                s.AbsentSince = 0f;
                s.AbsentWarned = false;
            }
            else
            {
                if (s.AbsentSince <= 0f) s.AbsentSince = rtNow;
                float absentFor = rtNow - s.AbsentSince;
                if (!s.AbsentWarned && absentFor >= 20f)
                {
                    s.AbsentWarned = true;
                    int left = Mathf.Max(1, Mathf.RoundToInt(config.DefenderAbsentFailSeconds - absentFor));
                    NotifyDefenders(s, "AbsentWarning", _ => new object[] { left });
                }
                if (absentFor >= config.DefenderAbsentFailSeconds)
                {
                    EndSessionLoss(s, "LossAbandoned", "LossReasonAbandoned");
                    return;
                }
            }

            // Keep defense fortifications, auto-repair, and summons ticking smoothly
            TickDefenseAndRoguelikeSystems(s, rtNow);

            if (s.Phase == RaidPhase.WaveBreather)
            {
                if (rtNow >= s.NextWaveAt)
                {
                    AutoResolvePendingOffers(s);
                    StartWave(s, s.CurrentWave + 1, rtNow);
                }
                UpdateHudForSession(s);
                return;
            }

            if (s.Phase == RaidPhase.BossDecision)
            {
                if (rtNow >= s.DecisionEndsAt)
                {
                    // Timeout defaults to safe extraction so owner never loses progress by accident
                    ResolveBossExtract(s);
                    return;
                }
                UpdateHudForSession(s);
                return;
            }

            // Active wave combat
            if (rtNow >= s.WaveTimeoutAt)
            {
                EndSessionLoss(s, "LossTimeout", "LossReasonTimeout");
                return;
            }

            StreamReplenishRaiders(s, rtNow);
            TickRaiders(s, rtNow);
            TickEscortHeli(s, rtNow);

            bool waveDone = s.WaveSpawnedCount >= s.WaveTargetKills &&
                            s.AliveRaiders.Count == 0 &&
                            (s.EscortHeli == null || s.EscortHeli.Downed || s.EscortHeli.Heli == null || s.EscortHeli.Heli.IsDestroyed);

            if (waveDone)
            {
                OnWaveCleared(s, rtNow);
                return;
            }

            UpdateHudForSession(s);
        }

        private void BeginCombat(RaidSession s, float rtNow)
        {
            if (s.TargetTc == null || s.TargetTc.IsDestroyed)
            {
                CancelCountdownSession(s, refund: true);
                return;
            }

            // Auto-resolve opening 5-choice specialization if defender hasn't clicked yet
            AutoResolvePendingOffers(s);
            ClearModalForSession(s);

            // Re-snapshot foundations & fortifications and activate NPCBarricadeTriggerBox + TeslaCoil protections
            BuildingManager.Building building = s.TargetTc.GetBuilding();
            if (building != null && building.buildingBlocks != null)
            {
                s.TargetBuildingId = building.ID;
                s.Foundations.Clear();
                s.FoundationNetIds.Clear();
                foreach (BuildingBlock b in building.buildingBlocks)
                {
                    if (b == null || b.IsDestroyed || b.net == null) continue;
                    if (IsFoundationBlock(b))
                    {
                        s.Foundations.Add(b);
                        s.FoundationNetIds.Add(b.net.ID.Value);
                    }
                }
                s.InitialFoundationCount = Math.Max(1, s.Foundations.Count);
            }

            ScanBaseFortifications(s, activateProtections: true);

            // Stamp cooldowns once combat begins
            if (store != null && !dataLoadFailed)
            {
                long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (config.TcCooldownSeconds > 0f) store.TcCooldownUntil[s.TargetTcNetId] = nowUnix + (long)Mathf.RoundToInt(config.TcCooldownSeconds);
                if (config.PlayerCooldownSeconds > 0f) store.PlayerCooldownUntil[s.OwnerId] = nowUnix + (long)Mathf.RoundToInt(config.PlayerCooldownSeconds);
                dirty = true;
            }

            BroadcastLocalized("BroadcastStart", l => new object[] { s.OwnerName, TierDisplayName(s.Tier, l) });
            StartWave(s, 1, rtNow);
            UpdateHudForSession(s);
        }

        private float GetMultiplayerScale(RaidSession s)
        {
            int activeDefenders = 0;
            foreach (ulong uid in s.DefenderIds)
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected && !p.IsNpc && FlatDistance(p.transform.position, s.BaseCenter) <= config.DefenderMaxDistanceMeters)
                {
                    activeDefenders++;
                }
            }
            activeDefenders = Math.Max(1, activeDefenders);
            List<float> tbl = config.Roguelike.MultiplayerScaleTable;
            if (tbl == null || tbl.Count == 0) return 1f + (activeDefenders - 1) * 0.35f;
            int idx = Math.Min(activeDefenders - 1, tbl.Count - 1);
            return Mathf.Max(1f, tbl[idx]);
        }

        private float ComputeRaiderHp(RaidSession s, int wave)
        {
            TierConfig t = s.Tier;
            int maxW = Math.Max(5, t.MaxWaves);
            float hp;
            if (wave <= maxW)
            {
                float prog = maxW <= 1 ? 1f : Mathf.Clamp01((wave - 1f) / (maxW - 1f));
                hp = Mathf.Lerp(t.BaseRaiderHp, t.EndRaiderHp, prog * prog * 0.65f + prog * 0.35f);
            }
            else
            {
                float endlessSteps = (wave - maxW) / 5f;
                hp = t.EndRaiderHp * Mathf.Pow(Mathf.Max(1.1f, t.EndlessHpFactorPer5), endlessSteps);
            }
            return hp * GetMultiplayerScale(s);
        }

        private float ComputeBossHp(RaidSession s, int stage)
        {
            TierConfig t = s.Tier;
            List<float> list = t.BossHpByStage;
            float baseHp;
            if (list != null && list.Count > 0)
            {
                int idx = Math.Min(Math.Max(0, stage - 1), list.Count - 1);
                baseHp = list[idx];
                if (stage > list.Count)
                {
                    baseHp *= Mathf.Pow(Mathf.Max(1.15f, t.EndlessHpFactorPer5), stage - list.Count);
                }
            }
            else
            {
                baseHp = ComputeRaiderHp(s, stage * 5) * 12f;
            }
            return baseHp * GetMultiplayerScale(s);
        }

        private void StartWave(RaidSession s, int waveNum, float rtNow)
        {
            s.Phase = RaidPhase.Active;
            s.CurrentWave = waveNum;
            s.WaveKilledCount = 0;
            s.WaveSpawnedCount = 0;
            s.WaveTimeoutAt = rtNow + Mathf.Max(90f, s.Tier.WaveTimeoutSeconds);
            s.NextStreamSpawnAt = rtNow;

            // Refresh TC Holdout shield at wave start if wall_1 is owned
            int wall1 = GetBaseCardStacks(s, "wall_1");
            if (wall1 > 0 && s.TargetTc != null && !s.TargetTc.IsDestroyed)
            {
                s.TcShieldHp = s.TargetTc.MaxHealth() * (0.30f * wall1);
            }

            // Refresh PDD temporary mines up to cap if trap_2 is owned
            if (GetBaseCardStacks(s, "trap_2") > 0)
            {
                EnsureTempPddMines(s);
            }

            // Ensure KFC summon roster is deployed at wave start
            EnsureSummonsForWave(s, rtNow);

            bool isBossWave = (waveNum % 5 == 0);
            int maxW = Math.Max(5, s.Tier.MaxWaves);
            float prog = Mathf.Clamp01((waveNum - 1f) / Math.Max(1f, maxW - 1f));
            int quota = Mathf.RoundToInt(Mathf.Lerp(s.Tier.BaseWaveQuota, s.Tier.EndWaveQuota, prog) * Mathf.Sqrt(GetMultiplayerScale(s)));
            if (waveNum > maxW) quota += ((waveNum - maxW) / 5) * 4;
            quota = Mathf.Clamp(quota, 8, 48);

            if (isBossWave)
            {
                int stage = waveNum / 5;
                int bossCount = SpawnBossForStage(s, stage, rtNow);
                // Boss wave also includes compact escort quota
                s.WaveTargetKills = bossCount + Math.Max(6, quota / 2);
                NotifyDefenders(s, "BossWaveSpawned", l => new object[] { waveNum, BossDisplayName(stage, l) });
            }
            else
            {
                s.WaveTargetKills = quota;
                NotifyDefenders(s, "WaveSpawned", _ => new object[] { waveNum, s.WaveTargetKills });
            }

            StreamReplenishRaiders(s, rtNow);
        }

        private void OnWaveCleared(RaidSession s, float rtNow)
        {
            CleanupEscortHeli(s);
            s.RocketQueue.Clear();

            int wave = s.CurrentWave;
            RecordEndlessScore(s.OwnerId, s.OwnerName, s.Tier.Key, wave);

            bool isBossWave = (wave % 5 == 0);
            bool hitCap = !s.Tier.AllowEndless && wave >= s.Tier.MaxWaves;

            if (hitCap)
            {
                EndSessionVictory(s, wave, isGrandClear: true);
                return;
            }

            if (isBossWave)
            {
                s.ClearedBossStage = wave;
                // Bonus free reroll on Boss defeat
                foreach (ulong uid in s.DefenderIds)
                {
                    s.FreeRerolls.TryGetValue(uid, out int cur);
                    s.FreeRerolls[uid] = cur + Math.Max(0, config.Roguelike.BossBonusFreeRerolls);
                }

                // Evaluate AI Director & next enemy affix right now so Extract/Greed modal previews it transparently!
                EvaluateDirectorAndAffix(s);

                // Boss defeated -> open Extract vs Greed decision modal (owner decides; teammates get bonus synergy/card on continue)
                s.Phase = RaidPhase.BossDecision;
                s.DecisionEndsAt = rtNow + Mathf.Max(15f, config.DecisionTimeoutSeconds);
                OpenBossDecisionModal(s);
                UpdateHudForSession(s);
                return;
            }

            // Standard wave cleared -> breather & per-wave 3-choice card selection
            s.Phase = RaidPhase.WaveBreather;
            float breather = Mathf.Clamp(config.WaveBreatherSeconds, 6f, 20f);
            s.NextWaveAt = rtNow + breather;
            NotifyDefenders(s, "WaveCleared", _ => new object[] { wave, Mathf.RoundToInt(breather) });
            OpenWaveCardOffers(s, isBossBonus: false);
            UpdateHudForSession(s);
        }

        private void EvaluateDirectorAndAffix(RaidSession s)
        {
            double total = s.StageDmgTurret + s.StageDmgTrap + s.StageDmgGun + s.StageDmgSummon + s.StageDmgWall;
            DirectorTactic nextTactic = DirectorTactic.Balanced;

            if (total > 100.0)
            {
                double tShare = s.StageDmgTurret / total;
                double trapShare = (s.StageDmgTrap + s.StageDmgWall) / total;
                double gunShare = s.StageDmgGun / total;
                double sumShare = s.StageDmgSummon / total;

                if (tShare >= config.Roguelike.DirectorTurretShareThreshold) nextTactic = DirectorTactic.CounterTurret;
                else if (sumShare >= config.Roguelike.DirectorSummonShareThreshold) nextTactic = DirectorTactic.CounterSummon;
                else if (trapShare >= config.Roguelike.DirectorTrapShareThreshold) nextTactic = DirectorTactic.CounterTrap;
                else if (gunShare >= config.Roguelike.DirectorGunShareThreshold) nextTactic = DirectorTactic.CounterGun;
            }

            s.ActiveTactic = nextTactic;
            s.StageDmgTurret = s.StageDmgTrap = s.StageDmgGun = s.StageDmgSummon = s.StageDmgWall = 0.0;

            // Add 1 new unpicked enemy affix every 5 waves (up to all 5)
            EnemyAffix[] allAffixes =
            {
                EnemyAffix.Haste996,
                EnemyAffix.ArmorVest,
                EnemyAffix.ScapegoatBomb,
                EnemyAffix.IncendiaryWarhead,
                EnemyAffix.SpawnShield
            };
            var remaining = new List<EnemyAffix>();
            for (int i = 0; i < allAffixes.Length; i++)
            {
                if (!s.ActiveAffixes.Contains(allAffixes[i])) remaining.Add(allAffixes[i]);
            }
            if (remaining.Count > 0)
            {
                EnemyAffix picked = remaining[UnityEngine.Random.Range(0, remaining.Count)];
                s.ActiveAffixes.Add(picked);
                NotifyDefenders(s, "DirectorForecast", l => new object[] { TacticLabel(nextTactic, l), AffixLabel(picked, l) });
            }
        }

        private bool HasAffix(RaidSession s, EnemyAffix affix) => s.ActiveAffixes.Contains(affix);

        private void StreamReplenishRaiders(RaidSession s, float rtNow)
        {
            if (s.WaveSpawnedCount >= s.WaveTargetKills) return;
            int cap = Mathf.Clamp(config.Budget.MaxAliveRaiders, 4, 10);
            if (s.AliveRaiders.Count >= cap) return;
            if (rtNow < s.NextStreamSpawnAt) return;

            int need = Math.Min(cap - s.AliveRaiders.Count, s.WaveTargetKills - s.WaveSpawnedCount);
            int batch = s.WaveSpawnedCount == 0 ? Math.Min(need, Math.Min(6, cap)) : Math.Min(need, 2);

            for (int i = 0; i < batch; i++)
            {
                RaiderRole role = RollRaiderRole(s);
                Vector3 spot = NextPerimeterSpawnPoint(s);
                float hp = ComputeRaiderHp(s, s.CurrentWave);
                if (role == RaiderRole.Heavy) hp *= 1.45f;
                else if (role == RaiderRole.Breacher) hp *= 1.15f;

                if (SpawnRaiderNpc(s, role, spot, hp, scale: 1.0f, isBoss: false, rtNow: rtNow) != null)
                {
                    s.WaveSpawnedCount++;
                }
            }

            s.NextStreamSpawnAt = rtNow + 1.2f;
        }

        private RaiderRole RollRaiderRole(RaidSession s)
        {
            float r = UnityEngine.Random.value;
            switch (s.ActiveTactic)
            {
                case DirectorTactic.CounterTurret:
                    if (r < 0.35f) return RaiderRole.SmokeSniper;
                    if (r < 0.65f) return RaiderRole.Rocketeer;
                    return RaiderRole.Breacher;
                case DirectorTactic.CounterTrap:
                    if (r < 0.60f) return RaiderRole.Rocketeer;
                    if (r < 0.85f) return RaiderRole.Breacher;
                    return RaiderRole.Heavy;
                case DirectorTactic.CounterSummon:
                    if (r < 0.35f) return RaiderRole.FlameCleaner;
                    if (r < 0.70f) return RaiderRole.Breacher;
                    return RaiderRole.Rocketeer;
                case DirectorTactic.CounterGun:
                    if (r < 0.55f) return RaiderRole.Breacher;
                    if (r < 0.90f) return RaiderRole.Rocketeer;
                    return RaiderRole.Heavy;
                default:
                    if (r < 0.48f) return RaiderRole.Breacher;
                    if (r < 0.86f) return RaiderRole.Rocketeer;
                    if (r < 0.94f) return RaiderRole.Heavy;
                    return RaiderRole.Assault;
            }
        }

        private Vector3 NextPerimeterSpawnPoint(RaidSession s)
        {
            if (s.SpawnPoints.Count == 0) return s.BaseCenter + new Vector3(30f, 0.5f, 0f);
            // Step across 360-degree sectors evenly so flanks surround the base instead of bunching on one side
            int idx = s.SpawnSectorCursor % s.SpawnPoints.Count;
            s.SpawnSectorCursor += Math.Max(1, s.SpawnPoints.Count / 4);
            Vector3 baseSpot = s.SpawnPoints[idx];
            Vector2 jitter = UnityEngine.Random.insideUnitCircle * 2.5f;
            Vector3 pos = baseSpot + new Vector3(jitter.x, 0.2f, jitter.y);
            if (TrySampleWalkablePosition(pos, 3f, out Vector3 snapped)) pos = snapped;
            return pos;
        }

        private int SpawnBossForStage(RaidSession s, int stage, float rtNow)
        {
            int variant = ((stage - 1) % 4) + 1;
            float bossHp = ComputeBossHp(s, stage);
            int spawned = 0;

            if (variant == 1)
            {
                if (SpawnRaiderNpc(s, RaiderRole.BossManager, NextPerimeterSpawnPoint(s), bossHp, 1.45f, true, rtNow) != null) spawned++;
            }
            else if (variant == 2)
            {
                if (SpawnRaiderNpc(s, RaiderRole.BossCaptain, NextPerimeterSpawnPoint(s), bossHp, 1.60f, true, rtNow) != null) spawned++;
            }
            else if (variant == 3)
            {
                // Twin Senior Inspectors (melee double-C4 breacher + anti-turret sniper)
                if (SpawnRaiderNpc(s, RaiderRole.BossTwinBreacher, NextPerimeterSpawnPoint(s), bossHp * 0.58f, 1.50f, true, rtNow) != null) spawned++;
                if (SpawnRaiderNpc(s, RaiderRole.BossTwinSniper, NextPerimeterSpawnPoint(s), bossHp * 0.48f, 1.50f, true, rtNow) != null) spawned++;
            }
            else
            {
                if (SpawnRaiderNpc(s, RaiderRole.BossInspector, NextPerimeterSpawnPoint(s), bossHp, 1.75f, true, rtNow) != null) spawned++;
                if (config.Roguelike.EnableWave20EscortHeli)
                {
                    SpawnWave20EscortHeli(s, rtNow);
                }
            }

            s.WaveSpawnedCount += spawned;
            return spawned;
        }

        private ScientistNPC SpawnRaiderNpc(RaidSession s, RaiderRole role, Vector3 pos, float hp, float scale, bool isBoss, float rtNow)
        {
            bool useHeavy = isBoss || role == RaiderRole.Heavy || role == RaiderRole.Breacher || role == RaiderRole.FlameCleaner;
            string prefab = useHeavy ? HeavyScientistPrefab : NormalScientistPrefab;

            ScientistNPC npc = GameManager.server.CreateEntity(prefab, pos, Quaternion.identity) as ScientistNPC;
            if (npc == null) return null;

            npc.enableSaving = false;
            if (scale > 1.01f)
            {
                npc.networkEntityScale = true;
                npc.transform.localScale = Vector3.one * scale;
            }
            npc.Spawn();

            npc.InitializeHealth(hp, hp);
            npc.displayName = RaiderDisplayName(role);
            EquipRaiderWeapon(npc, s.Tier, role);

            ulong netId = npc.net.ID.Value;
            float shield = HasAffix(s, EnemyAffix.SpawnShield) ? hp * 0.15f : 0f;
            var unit = new RaiderUnit
            {
                NetId = netId,
                Npc = npc,
                Role = role,
                IsBoss = isBoss,
                MaxHp = hp,
                ShieldHp = shield,
                NextExplosiveAt = rtNow + UnityEngine.Random.Range(2f, 4f),
                NextSpecialAt = rtNow + (isBoss ? 8f : 10f),
                LastPos = pos,
                LastProgressPos = pos,
                LastProgressAt = rtNow,
                SpawnedAt = rtNow
            };

            s.AliveRaiders[netId] = unit;
            s.AllRaiderIds.Add(netId);
            raiderToSession[netId] = s;
            EventCore?.Call("RegisterEntity", npc, EventTag, s.OwnerId, s.DefenderIds, s.Id);

            NextTick(() => InitializeRaiderBrain(s, unit, pos));
            return npc;
        }

        private static string RaiderDisplayName(RaiderRole role)
        {
            switch (role)
            {
                case RaiderRole.Heavy: return "RaidMe Heavy";
                case RaiderRole.Breacher: return "RaidMe Breacher";
                case RaiderRole.Rocketeer: return "RaidMe Rocketeer";
                case RaiderRole.SmokeSniper: return "RaidMe Anti-Turret";
                case RaiderRole.FlameCleaner: return "RaidMe Flame Cleaner";
                case RaiderRole.BossManager: return "[BOSS] 强拆项目经理";
                case RaiderRole.BossCaptain: return "[BOSS] 违建办特勤队长";
                case RaiderRole.BossTwinBreacher: return "[BOSS] 移民督察·执达官";
                case RaiderRole.BossTwinSniper: return "[BOSS] 移民督察·测绘狙";
                case RaiderRole.BossInspector: return "[BOSS] 和平部验收专员";
                default: return "RaidMe Raider";
            }
        }

        private static void EquipRaiderWeapon(ScientistNPC npc, TierConfig tier, RaiderRole role)
        {
            if (npc?.inventory?.containerBelt == null) return;
            string weaponShortname;
            switch (role)
            {
                case RaiderRole.Rocketeer:
                case RaiderRole.SmokeSniper:
                case RaiderRole.BossManager:
                case RaiderRole.BossCaptain:
                case RaiderRole.BossTwinSniper:
                case RaiderRole.BossInspector:
                    weaponShortname = "rocket.launcher";
                    break;
                case RaiderRole.Breacher:
                case RaiderRole.BossTwinBreacher:
                    weaponShortname = string.Equals(tier.BreacherExplosive, "satchel", StringComparison.OrdinalIgnoreCase)
                        ? "explosive.satchel"
                        : "explosive.timed";
                    break;
                case RaiderRole.FlameCleaner:
                    weaponShortname = "flamethrower";
                    break;
                case RaiderRole.Heavy:
                    weaponShortname = (tier.HeavyWeapons != null && tier.HeavyWeapons.Count > 0)
                        ? tier.HeavyWeapons[UnityEngine.Random.Range(0, tier.HeavyWeapons.Count)]
                        : "lmg.m249";
                    break;
                default:
                    weaponShortname = (tier.AssaultWeapons != null && tier.AssaultWeapons.Count > 0)
                        ? tier.AssaultWeapons[UnityEngine.Random.Range(0, tier.AssaultWeapons.Count)]
                        : "smg.mp5";
                    break;
            }

            Item gun = ItemManager.CreateByName(weaponShortname, 1);
            if (gun == null) return;

            for (int i = npc.inventory.containerBelt.itemList.Count - 1; i >= 0; i--)
            {
                Item old = npc.inventory.containerBelt.itemList[i];
                if (old != null)
                {
                    old.RemoveFromContainer();
                    old.Remove();
                }
            }

            if (!gun.MoveToContainer(npc.inventory.containerBelt, 0))
            {
                gun.Remove();
                return;
            }
            npc.EquipWeapon(true);
        }

        private void InitializeRaiderBrain(RaidSession s, RaiderUnit unit, Vector3 spawnPos)
        {
            if (unloading || !activeSessions.ContainsKey(s.Id) || unit.Npc == null || unit.Npc.IsDestroyed || unit.Npc.Brain == null)
            {
                return;
            }

            ScientistNPC npc = unit.Npc;
            bool isDemoControlled = unit.Role != RaiderRole.Assault && unit.Role != RaiderRole.Heavy;
            try
            {
                if (npc.Brain.InstanceSpecificDesign == null && npc.Brain.LoadAIDesignAtIndex(0))
                {
                    ProtoBuf.AIDesign design = npc.Brain.AIDesign.ToProto(0);
                    if (isDemoControlled) StripDemoCombatStates(design);
                    else StripRoamStates(design);
                    npc.Brain.InstanceSpecificDesign = design;
                }

                npc.Brain.LoadAIDesignAtIndex(0);
                npc.Brain.Navigator?.PlaceOnNavMesh(2f);
                if (npc.Brain.Navigator != null)
                {
                    npc.Brain.Navigator.CanPathFindToChaseTargetIfNoMovePoint = true;
                }

                if (isDemoControlled)
                {
                    npc.Brain.SenseRange = 0f;
                    npc.Brain.ListenRange = 0f;
                    npc.Brain.SenseTypes = (EntityType)0;
                    AIStateContainer idle = npc.Brain.AIDesign?.GetFirstStateContainerOfType(AIState.Idle);
                    if (idle != null) npc.Brain.SwitchToState(AIState.Idle, idle.ID);
                    return;
                }

                if (npc.Brain.Events?.Memory?.Position != null)
                {
                    npc.Brain.Events.Memory.Position.Set(s.BaseCenter, 4);
                    npc.Brain.Events.Memory.Position.Set(spawnPos, 7);
                }

                BasePlayer defender = FindNearestDefender(s, spawnPos);
                if (defender != null)
                {
                    npc.Brain.Senses?.Memory?.SetKnown(defender, npc, null);
                    npc.Brain.Events?.Memory?.Entity?.Set(defender, 0);
                }
            }
            catch (Exception ex)
            {
                PrintWarning("RaidMe brain init warning: " + ex.Message);
            }
        }

        private static void StripRoamStates(ProtoBuf.AIDesign design)
        {
            if (design?.stateContainers == null) return;
            foreach (ProtoBuf.AIStateContainer sc in design.stateContainers)
            {
                if (sc != null && (sc.state == (int)AIState.Flee || sc.state == (int)AIState.TakeCover))
                {
                    sc.state = (int)AIState.Chase;
                }
            }
        }

        private static void StripDemoCombatStates(ProtoBuf.AIDesign design)
        {
            if (design?.stateContainers == null) return;
            foreach (ProtoBuf.AIStateContainer sc in design.stateContainers)
            {
                if (sc != null && sc.state != (int)AIState.Idle) sc.state = (int)AIState.Idle;
            }
        }

        private void TickRaiders(RaidSession s, float rtNow)
        {
            float hasteFactor = HasAffix(s, EnemyAffix.Haste996) ? 0.80f : 1.0f;

            foreach (KeyValuePair<ulong, RaiderUnit> kv in new List<KeyValuePair<ulong, RaiderUnit>>(s.AliveRaiders))
            {
                RaiderUnit u = kv.Value;
                ScientistNPC npc = u.Npc;
                if (npc == null || npc.IsDestroyed || npc.IsDead())
                {
                    s.AliveRaiders.Remove(kv.Key);
                    continue;
                }

                Vector3 npcPos = npc.transform.position;

                // Apply DoT status effects (Half-Step Moving Poison, BBQ Burn, Thermal Shock)
                if (TickRaiderStatusEffects(s, u, npcPos, rtNow)) continue;

                // Stunned check (from Reload EMP, Battle Carpenter Hammer, Breach Penalty)
                if (rtNow < u.StunnedUntil)
                {
                    npc.Brain?.Navigator?.Stop();
                    u.LastPos = npcPos;
                    continue;
                }

                // Leash & water rescue
                if (FlatDistance(npcPos, s.BaseCenter) > s.BaseRadius + 75f || WaterLevel.Test(npcPos + Vector3.up * 0.5f, true, false))
                {
                    Vector3 rescue = NextPerimeterSpawnPoint(s);
                    npc.Brain?.Navigator?.Stop();
                    npc.ServerPosition = rescue;
                    npc.transform.position = rescue;
                    npc.Brain?.Navigator?.PlaceOnNavMesh(2f);
                    npc.SendNetworkUpdate();
                    u.LastPos = rescue;
                    u.LastProgressPos = rescue;
                    u.LastProgressAt = rtNow;
                    continue;
                }

                BaseNavigator.NavigationSpeed moveSpeed = rtNow < u.SlowedUntil
                    ? BaseNavigator.NavigationSpeed.Slowest
                    : (HasAffix(s, EnemyAffix.Haste996) || u.BossEnraged ? BaseNavigator.NavigationSpeed.Fast : BaseNavigator.NavigationSpeed.Normal);

                BasePlayer nearestDefender = FindNearestDefender(s, npcPos);

                if (u.IsBoss)
                {
                    TickBossRaider(s, u, nearestDefender, moveSpeed, hasteFactor, rtNow);
                }
                else
                {
                    switch (u.Role)
                    {
                        case RaiderRole.Breacher:
                            TickBreacher(s, u, moveSpeed, hasteFactor, rtNow);
                            break;
                        case RaiderRole.Rocketeer:
                        case RaiderRole.SmokeSniper:
                            TickRocketeer(s, u, nearestDefender, moveSpeed, hasteFactor, rtNow);
                            break;
                        case RaiderRole.FlameCleaner:
                            TickFlameCleaner(s, u, nearestDefender, moveSpeed, rtNow);
                            break;
                        default:
                            if (nearestDefender != null && Vector3.Distance(npcPos, nearestDefender.transform.position) <= 65f)
                            {
                                npc.Brain?.Senses?.Memory?.SetKnown(nearestDefender, npc, null);
                            }
                            TickAssault(s, u, nearestDefender, moveSpeed);
                            break;
                    }
                }

                u.LastPos = npcPos;
            }
        }

        private bool TickRaiderStatusEffects(RaidSession s, RaiderUnit u, Vector3 pos, float rtNow)
        {
            // Runs at 0.5s tick rate -> multiply per-second percentages by 0.5f
            bool slowed = rtNow < u.SlowedUntil;
            bool burning = rtNow < u.BurningUntil;

            // Half-Step Venom (trap_3): 4% max HP/sec while moving
            if (rtNow < u.PoisonedUntil && Vector3.Distance(pos, u.LastPos) > 0.35f)
            {
                float dmg = Mathf.Clamp(u.MaxHp * 0.02f, 6f, 220f);
                ApplySyntheticRaiderDamage(s, u, dmg, DamageType.Poison, "trap", null);
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) return true;
            }

            // BBQ Pit / Spicy Wings burn (5% max HP/sec)
            if (burning)
            {
                float dmg = Mathf.Clamp(u.MaxHp * 0.025f, 8f, 280f);
                ApplySyntheticRaiderDamage(s, u, dmg, DamageType.Heat, "trap", null);
                if (UnityEngine.Random.value < 0.35f) Effect.server.Run(FxFire, pos + Vector3.up * 0.9f);
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) return true;
            }

            // Thermal Shock Synergy (syn_gun_trap): slowed + burning -> 12% max HP splash every 2s
            if (slowed && burning && GetBaseCardStacks(s, "syn_gun_trap") > 0 && rtNow >= u.NextThermalShockAt)
            {
                u.NextThermalShockAt = rtNow + 2.0f;
                Effect.server.Run(FxGasExplosion, pos + Vector3.up * 0.8f);
                float burst = Mathf.Clamp(u.MaxHp * 0.12f, 40f, 1800f);
                DamageRaidersInRadius(s, pos, 5.5f, burst, DamageType.Explosion, "trap", null);
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) return true;
            }

            return false;
        }

        private void TickBossRaider(RaidSession s, RaiderUnit u, BasePlayer nearestDefender, BaseNavigator.NavigationSpeed speed, float hasteFactor, float rtNow)
        {
            ScientistNPC npc = u.Npc;
            Vector3 pos = npc.transform.position;
            float enrageFactor = u.BossEnraged ? 0.78f : 1.0f;

            // Boss Stage 1: Project Manager — 3-rocket salvo + intern breacher whistle at 65% & 30% HP
            if (u.Role == RaiderRole.BossManager)
            {
                float hpRatio = u.MaxHp > 0f ? npc.health / u.MaxHp : 0f;
                if ((u.BossSummonStage == 0 && hpRatio <= 0.65f) || (u.BossSummonStage == 1 && hpRatio <= 0.30f))
                {
                    u.BossSummonStage++;
                    int cap = Mathf.Clamp(config.Budget.MaxAliveRaiders, 4, 10);
                    for (int i = 0; i < 3 && s.AliveRaiders.Count < cap; i++)
                    {
                        SpawnRaiderNpc(s, RaiderRole.Breacher, pos + UnityEngine.Random.insideUnitSphere * 3f, ComputeRaiderHp(s, s.CurrentWave) * 0.65f, 1f, false, rtNow);
                    }
                }
                if (rtNow >= u.NextSpecialAt && FindBreachTarget(s, pos, true, out BaseCombatEntity tgt, out Vector3 aim, out _, out _))
                {
                    u.NextSpecialAt = rtNow + 8f * hasteFactor;
                    for (int k = 0; k < 3; k++)
                    {
                        QueueRocket(s, isFriendly: false, pos + Vector3.up * 2.1f, aim + UnityEngine.Random.insideUnitSphere * 1.2f, s.Tier.RocketSpeed, s.Tier.RocketDamageScale, npc);
                    }
                }
                TickRocketeer(s, u, nearestDefender, speed, hasteFactor, rtNow);
                return;
            }

            // Boss Stage 2: Code Enforcement Captain — periodic breakable 65% Compliance Shield + breacher push
            if (u.Role == RaiderRole.BossCaptain)
            {
                if (rtNow >= u.NextSpecialAt)
                {
                    u.NextSpecialAt = rtNow + 18f * hasteFactor;
                    u.BossShieldUntil = rtNow + 4.5f;
                    Effect.server.Run(FxShock, pos + Vector3.up * 1.6f);
                }
                if (rtNow < u.BossShieldUntil && UnityEngine.Random.value < 0.4f)
                {
                    Effect.server.Run(FxShock, pos + Vector3.up * 1.4f);
                }
                TickBreacher(s, u, speed, hasteFactor * 0.85f, rtNow);
                return;
            }

            // Boss Stage 3A: Twin Breacher — fast C4 breacher
            if (u.Role == RaiderRole.BossTwinBreacher)
            {
                TickBreacher(s, u, speed, hasteFactor * 0.55f * enrageFactor, rtNow);
                return;
            }

            // Boss Stage 3B: Twin Anti-Turret Sniper — prioritizes turrets + smoke grenade
            if (u.Role == RaiderRole.BossTwinSniper)
            {
                TickRocketeer(s, u, nearestDefender, speed, hasteFactor * 0.85f * enrageFactor, rtNow);
                return;
            }

            // Boss Stage 4: Chief Peace Acceptance Officer — 5-rocket salvo + half-HP omni burst + reinforcements
            if (rtNow >= u.NextSpecialAt && FindBreachTarget(s, pos, true, out _, out Vector3 aim4, out _, out _))
            {
                u.NextSpecialAt = rtNow + 9.5f * hasteFactor;
                for (int k = 0; k < 5; k++)
                {
                    QueueRocket(s, isFriendly: false, pos + Vector3.up * 2.4f, aim4 + UnityEngine.Random.insideUnitSphere * 2.0f, s.Tier.RocketSpeed + 2f, s.Tier.RocketDamageScale, npc);
                }
            }
            if (u.BossSummonStage == 0 && u.MaxHp > 0f && npc.health / u.MaxHp <= 0.50f)
            {
                u.BossSummonStage = 1;
                for (int k = 0; k < 4; k++)
                {
                    float ang = k * (Mathf.PI * 0.5f);
                    Vector3 target = s.BaseCenter + new Vector3(Mathf.Cos(ang) * s.BaseRadius, 1.5f, Mathf.Sin(ang) * s.BaseRadius);
                    QueueRocket(s, false, pos + Vector3.up * 2.4f, target, s.Tier.RocketSpeed, s.Tier.RocketDamageScale, npc);
                }
            }
            TickRocketeer(s, u, nearestDefender, speed, hasteFactor * 0.85f, rtNow);
        }

        private void TickAssault(RaidSession s, RaiderUnit u, BasePlayer nearestDefender, BaseNavigator.NavigationSpeed speed)
        {
            ScientistNPC npc = u.Npc;
            Vector3 npcPos = npc.transform.position;
            if (nearestDefender != null && Vector3.Distance(npcPos, nearestDefender.transform.position) > 22f)
            {
                npc.Brain?.Navigator?.SetDestination(nearestDefender.transform.position, speed);
            }
            else if (FlatDistance(npcPos, s.BaseCenter) > s.BaseRadius + 10f)
            {
                npc.Brain?.Navigator?.SetDestination(s.BaseCenter, speed);
            }
        }

        private void TickFlameCleaner(RaidSession s, RaiderUnit u, BasePlayer nearestDefender, BaseNavigator.NavigationSpeed speed, float rtNow)
        {
            ScientistNPC npc = u.Npc;
            Vector3 npcPos = npc.transform.position;

            // Prioritize nearest friendly summon (KFC chickens/bull/panther), fallback to breacher push
            SummonUnit nearestSummon = FindNearestSummon(s, npcPos);
            if (nearestSummon != null && nearestSummon.Entity != null && !nearestSummon.Entity.IsDestroyed)
            {
                Vector3 targetPos = nearestSummon.Entity.transform.position;
                float d = Vector3.Distance(npcPos, targetPos);
                if (d <= 6.5f)
                {
                    Vector3 look = targetPos - npcPos;
                    if (look.sqrMagnitude > 0.01f) npc.SetAimDirection(look.normalized);
                    if (rtNow >= u.NextExplosiveAt)
                    {
                        u.NextExplosiveAt = rtNow + 1.5f;
                        Effect.server.Run(FxFire, targetPos + Vector3.up * 0.4f);
                        foreach (SummonUnit sum in new List<SummonUnit>(s.AliveSummons.Values))
                        {
                            if (sum.Entity == null || sum.Entity.IsDestroyed) continue;
                            if (Vector3.Distance(sum.Entity.transform.position, targetPos) <= 4.5f)
                            {
                                sum.Entity.Hurt(Mathf.Max(35f, sum.Entity.MaxHealth() * 0.16f), DamageType.Heat, npc, false);
                            }
                        }
                    }
                    return;
                }
                npc.Brain?.Navigator?.SetDestination(targetPos, speed);
                return;
            }

            TickBreacher(s, u, speed, 1f, rtNow);
        }

        private void TickBreacher(RaidSession s, RaiderUnit u, BaseNavigator.NavigationSpeed speed, float cdScale, float rtNow)
        {
            ScientistNPC npc = u.Npc;
            Vector3 npcPos = npc.transform.position;

            if (!FindBreachTarget(s, npcPos, preferTurrets: false, out BaseCombatEntity target, out Vector3 aimPoint, out Vector3 hitNormal, out Collider hitCollider))
            {
                return;
            }

            float dist = Vector3.Distance(npcPos, aimPoint);
            if (Vector3.Distance(npcPos, u.LastProgressPos) >= 1.5f)
            {
                u.LastProgressPos = npcPos;
                u.LastProgressAt = rtNow;
            }

            if (dist <= 4.3f)
            {
                u.LastProgressAt = rtNow;
                if (rtNow >= u.NextExplosiveAt && rtNow >= s.NextGlobalExplosiveAt)
                {
                    Vector3 faceDir = aimPoint - (npcPos + Vector3.up * 1.4f);
                    if (faceDir.sqrMagnitude > 0.01f) npc.SetAimDirection(faceDir.normalized);
                    if (PlantBreachExplosive(s, npc, target, aimPoint, hitNormal, hitCollider))
                    {
                        u.NextExplosiveAt = rtNow + Mathf.Max(3.5f, s.Tier.C4CooldownSeconds * cdScale);
                        s.NextGlobalExplosiveAt = rtNow + Mathf.Max(0.25f, config.GlobalExplosiveStaggerSeconds);
                        Vector3 retreatDir = npcPos - aimPoint;
                        retreatDir.y = 0f;
                        if (retreatDir.sqrMagnitude > 0.1f)
                        {
                            npc.Brain?.Navigator?.SetDestination(npcPos + retreatDir.normalized * 5f, speed);
                        }
                    }
                }
                return;
            }

            // Anti-stuck rocket fallback
            if (rtNow - u.LastProgressAt >= Mathf.Max(4.5f, s.Tier.BreacherStuckFallbackSeconds) &&
                dist <= 38f &&
                rtNow >= u.NextExplosiveAt && rtNow >= s.NextGlobalExplosiveAt)
            {
                QueueRocket(s, false, npcPos + Vector3.up * 1.55f, aimPoint, s.Tier.RocketSpeed, s.Tier.RocketDamageScale, npc);
                u.NextExplosiveAt = rtNow + Mathf.Max(4.5f, s.Tier.RocketCooldownSeconds * cdScale);
                s.NextGlobalExplosiveAt = rtNow + Mathf.Max(0.25f, config.GlobalExplosiveStaggerSeconds);
                u.LastProgressAt = rtNow;
                return;
            }

            Vector3 approach = aimPoint + hitNormal * 1.4f;
            if (TrySampleWalkablePosition(approach, 4f, out Vector3 approachPos))
            {
                npc.Brain?.Navigator?.SetDestination(approachPos, speed);
            }
            else
            {
                npc.Brain?.Navigator?.SetDestination(s.BaseCenter, speed);
            }
        }

        private void TickRocketeer(RaidSession s, RaiderUnit u, BasePlayer nearestDefender, BaseNavigator.NavigationSpeed speed, float cdScale, float rtNow)
        {
            ScientistNPC npc = u.Npc;
            Vector3 npcPos = npc.transform.position;
            Vector3 eyePos = npcPos + Vector3.up * 1.55f;

            bool isAntiTurret = u.Role == RaiderRole.SmokeSniper || u.Role == RaiderRole.BossTwinSniper;
            if (!FindBreachTarget(s, npcPos, preferTurrets: true, out BaseCombatEntity target, out Vector3 aimPoint, out Vector3 hitNormal, out Collider _))
            {
                return;
            }

            // SmokeSniper / TwinSniper periodically drops smoke near exposed turrets
            if (isAntiTurret && target is AutoTurret && rtNow >= u.NextSpecialAt && Vector3.Distance(npcPos, aimPoint) <= 42f)
            {
                u.NextSpecialAt = rtNow + 16f;
                SpawnSmokeNearPoint(aimPoint);
            }

            Vector3 firePoint = aimPoint;
            bool targetingDefender = false;
            if (!isAntiTurret && nearestDefender != null && config.RocketeerPlayerTargetChance > 0f)
            {
                Vector3 defFeet = nearestDefender.transform.position + Vector3.up * 0.25f;
                float defDist = Vector3.Distance(npcPos, defFeet);
                if (defDist >= 4f && defDist <= 40f &&
                    HasClearRocketLine(eyePos, defFeet, nearestDefender) &&
                    UnityEngine.Random.value <= config.RocketeerPlayerTargetChance)
                {
                    firePoint = defFeet;
                    targetingDefender = true;
                }
            }

            float maxRange = isAntiTurret ? 44f : 38f;
            float dist = Vector3.Distance(npcPos, aimPoint);
            bool hasLos = targetingDefender || HasClearRocketLine(eyePos, aimPoint, target);

            if ((targetingDefender || dist <= maxRange) && hasLos)
            {
                Vector3 lookDir = firePoint - eyePos;
                if (lookDir.sqrMagnitude > 0.01f)
                {
                    npc.SetAimDirection(lookDir.normalized);
                    npc.SetStationaryAimPoint(firePoint);
                }

                if (rtNow >= u.NextExplosiveAt && rtNow >= s.NextGlobalExplosiveAt)
                {
                    QueueRocket(s, false, eyePos, firePoint, s.Tier.RocketSpeed, s.Tier.RocketDamageScale, npc);
                    u.NextExplosiveAt = rtNow + Mathf.Max(3.5f, s.Tier.RocketCooldownSeconds * cdScale);
                    s.NextGlobalExplosiveAt = rtNow + Mathf.Max(0.25f, config.GlobalExplosiveStaggerSeconds);
                }

                if (dist < 10f)
                {
                    Vector3 backOff = npcPos - aimPoint;
                    backOff.y = 0f;
                    if (backOff.sqrMagnitude > 0.1f) npc.Brain?.Navigator?.SetDestination(npcPos + backOff.normalized * 12f, speed);
                }
                return;
            }

            Vector3 idealPos = aimPoint + hitNormal * (isAntiTurret ? 28f : 20f);
            if (TrySampleWalkablePosition(idealPos, 8f, out Vector3 idealSnapped))
            {
                npc.Brain?.Navigator?.SetDestination(idealSnapped, speed);
            }
            else
            {
                npc.Brain?.Navigator?.SetDestination(s.BaseCenter, speed);
            }
        }

        private void SpawnSmokeNearPoint(Vector3 pos)
        {
            BaseEntity smoke = GameManager.server.CreateEntity(SmokeGrenadePrefab, pos + Vector3.up * 0.5f, Quaternion.identity);
            if (smoke == null) return;
            smoke.enableSaving = false;
            smoke.Spawn();
            timer.Once(12f, () =>
            {
                if (smoke != null && !smoke.IsDestroyed) smoke.Kill();
            });
        }

        // Skip empty wall/floor frames, stairs, roofs, ramps so raiders always target real solid defenses!
        private static bool IsValidBreachBlock(BaseCombatEntity ent)
        {
            if (ent == null || ent.IsDestroyed) return false;
            string sp = ent.ShortPrefabName ?? string.Empty;
            if (sp.Contains("wall.frame") || sp.Contains("floor.frame") || sp.Contains("floor.triangle.frame") ||
                sp.Contains("stairs") || sp.Contains("roof") || sp.Contains("ramp") || sp.Contains("steps"))
            {
                return false;
            }
            return true;
        }

        private bool FindBreachTarget(RaidSession s, Vector3 fromPos, bool preferTurrets,
            out BaseCombatEntity target, out Vector3 hitPoint, out Vector3 hitNormal, out Collider hitCollider)
        {
            target = null;
            hitPoint = s.BaseCenter;
            hitNormal = Vector3.up;
            hitCollider = null;

            Vector3 eyePos = fromPos + Vector3.up * 1.45f;

            if (preferTurrets)
            {
                AutoTurret threatTurret = FindExposedTargetTurret(s, eyePos, 42f);
                if (threatTurret != null)
                {
                    target = threatTurret;
                    hitPoint = threatTurret.WorldSpaceBounds().ToBounds().center;
                    hitNormal = (eyePos - hitPoint).normalized;
                    hitCollider = threatTurret.GetComponentInChildren<Collider>();
                    return true;
                }
            }

            // Pick closest surviving foundation or TC from this raider's own 360-degree flank!
            BaseCombatEntity coreTarget = null;
            float bestDistSq = float.MaxValue;

            if (s.TargetTc != null && !s.TargetTc.IsDestroyed)
            {
                coreTarget = s.TargetTc;
                bestDistSq = (s.TargetTc.transform.position - fromPos).sqrMagnitude * 0.85f;
            }

            for (int i = 0; i < s.Foundations.Count; i++)
            {
                BuildingBlock f = s.Foundations[i];
                if (f == null || f.IsDestroyed) continue;
                float sq = (f.transform.position - fromPos).sqrMagnitude;
                if (sq < bestDistSq)
                {
                    bestDistSq = sq;
                    coreTarget = f;
                }
            }

            if (coreTarget == null) return false;

            Vector3 coreCenter = coreTarget.WorldSpaceBounds().ToBounds().center;
            Vector3 dir = coreCenter - eyePos;
            float totalDist = dir.magnitude;
            if (totalDist < 0.25f)
            {
                target = coreTarget;
                hitPoint = coreCenter;
                hitNormal = Vector3.up;
                hitCollider = coreTarget.GetComponentInChildren<Collider>();
                return true;
            }

            int count = Physics.RaycastNonAlloc(eyePos, dir / totalDist, rayBuffer, totalDist + 1f, layerMaskStructure, QueryTriggerInteraction.Ignore);
            float closestHitDist = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit rh = rayBuffer[i];
                if (rh.collider == null || rh.distance >= closestHitDist) continue;
                BaseCombatEntity hitEnt = rh.collider.ToBaseEntity() as BaseCombatEntity;
                if (hitEnt == null || hitEnt.IsDestroyed) continue;
                if (!IsTargetBaseEntity(s, hitEnt)) continue;
                if (!IsValidBreachBlock(hitEnt)) continue;

                closestHitDist = rh.distance;
                target = hitEnt;
                hitPoint = rh.point;
                hitNormal = rh.normal.sqrMagnitude > 0.01f ? rh.normal.normalized : (-dir / totalDist);
                hitCollider = rh.collider;
            }

            if (target != null) return true;

            target = coreTarget;
            hitPoint = coreCenter;
            hitNormal = -dir / totalDist;
            hitCollider = coreTarget.GetComponentInChildren<Collider>();
            return true;
        }

        private AutoTurret FindExposedTargetTurret(RaidSession s, Vector3 eyePos, float maxDist)
        {
            AutoTurret best = null;
            float bestDistSq = maxDist * maxDist;
            for (int i = 0; i < s.Defense.Turrets.Count; i++)
            {
                AutoTurret t = s.Defense.Turrets[i];
                if (t == null || t.IsDestroyed || !t.IsOnline()) continue;
                Vector3 center = t.WorldSpaceBounds().ToBounds().center;
                float sq = (center - eyePos).sqrMagnitude;
                if (sq >= bestDistSq) continue;
                if (HasClearRocketLine(eyePos, center, t))
                {
                    bestDistSq = sq;
                    best = t;
                }
            }
            return best;
        }

        private bool HasClearRocketLine(Vector3 fromPos, Vector3 targetPos, BaseEntity targetEnt)
        {
            Vector3 diff = targetPos - fromPos;
            float dist = diff.magnitude;
            if (dist < 1f) return true;
            if (Physics.Raycast(fromPos, diff / dist, out RaycastHit hit, dist - 0.35f, layerMaskStructureWorld, QueryTriggerInteraction.Ignore))
            {
                BaseEntity hitEnt = hit.collider?.ToBaseEntity();
                return hitEnt != null && (ReferenceEquals(hitEnt, targetEnt) || hitEnt.net?.ID == targetEnt?.net?.ID);
            }
            return true;
        }

        private bool PlantBreachExplosive(RaidSession s, ScientistNPC npc, BaseCombatEntity target, Vector3 stickPos, Vector3 stickNormal, Collider hitCollider)
        {
            if (npc == null || npc.IsDestroyed || target == null || target.IsDestroyed) return false;
            string prefab = string.Equals(s.Tier.BreacherExplosive, "satchel", StringComparison.OrdinalIgnoreCase) ? SatchelPrefab : C4Prefab;
            Vector3 spawnPos = stickPos + stickNormal * 0.06f;
            Quaternion rot = stickNormal.sqrMagnitude > 0.01f ? Quaternion.LookRotation(stickNormal) : Quaternion.identity;

            TimedExplosive exp = GameManager.server.CreateEntity(prefab, spawnPos, rot) as TimedExplosive;
            if (exp == null) return false;

            exp.enableSaving = false;
            exp.creatorEntity = npc;
            exp.OwnerID = npc.userID;
            exp.Spawn();
            exp.SetCreator(npc);
            if (s.Tier.ExplosiveDamageScale > 0f) exp.SetDamageScale(s.Tier.ExplosiveDamageScale);
            if (exp is DudTimedExplosive dud) dud.dudChance = Mathf.Clamp01(s.Tier.SatchelDudChance);

            exp.DoStick(spawnPos, stickNormal, target, hitCollider);
            exp.SetFuse(Mathf.Clamp(s.Tier.ExplosiveFuseSeconds, 4f, 15f));

            ulong expId = exp.net.ID.Value;
            explosiveToSession[expId] = s;
            s.ExplosiveIds.Add(expId);
            s.LiveExplosives.Add(exp);
            return true;
        }

        // Staggered Rocket Pipeline: enforces hard MaxLiveRockets <= 10 & 0.12s interval across enemy + friendly turret salvos
        private void QueueRocket(RaidSession s, bool isFriendly, Vector3 origin, Vector3 targetPos, float speed, float dmgScale, BaseEntity creator)
        {
            if (s == null || s.RocketQueue.Count >= 18) return;
            s.RocketQueue.Enqueue(new QueuedRocket
            {
                IsFriendly = isFriendly,
                Origin = origin,
                TargetPos = targetPos,
                Speed = speed,
                DamageScale = dmgScale,
                Creator = creator
            });
        }

        private void TickRocketPipelines()
        {
            if (unloading || activeSessions.Count == 0) return;
            int maxLive = Mathf.Clamp(config.Budget.MaxLiveRockets, 4, 10);

            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.RocketQueue.Count == 0) continue;

                // Prune already-exploded rockets before checking cap
                int liveRockets = 0;
                for (int i = s.LiveExplosives.Count - 1; i >= 0; i--)
                {
                    TimedExplosive e = s.LiveExplosives[i];
                    if (e == null || e.IsDestroyed) { s.LiveExplosives.RemoveAt(i); continue; }
                    if (e.GetComponent<ServerProjectile>() != null) liveRockets++;
                }
                if (liveRockets >= maxLive) continue;

                QueuedRocket req = s.RocketQueue.Dequeue();
                SpawnSingleRocket(s, req);
            }
        }

        private void SpawnSingleRocket(RaidSession s, QueuedRocket req)
        {
            Vector3 toTarget = req.TargetPos - req.Origin;
            float dist = toTarget.magnitude;
            if (dist < 1.5f) return;

            float speed = Mathf.Clamp(req.Speed, 22f, 55f);
            Vector3 roughDir = toTarget / dist;
            Vector3 spawnPos = req.Origin + roughDir * 1.15f;

            TimedExplosive rocket = GameManager.server.CreateEntity(RocketPrefab, spawnPos, Quaternion.LookRotation(roughDir)) as TimedExplosive;
            if (rocket == null) return;

            rocket.enableSaving = false;
            if (req.Creator != null && !req.Creator.IsDestroyed)
            {
                rocket.creatorEntity = req.Creator;
                rocket.OwnerID = req.IsFriendly ? s.OwnerId : req.Creator.OwnerID;
            }

            ServerProjectile proj = rocket.GetComponent<ServerProjectile>();
            if (proj != null)
            {
                float flightTime = dist / speed;
                float gravityDrop = 0.5f * Mathf.Abs(Physics.gravity.y) * Mathf.Max(0f, proj.gravityModifier) * flightTime * flightTime;
                Vector3 aimedPoint = req.TargetPos + Vector3.up * gravityDrop;
                Vector3 aimDir = (aimedPoint - spawnPos).normalized;
                rocket.transform.rotation = Quaternion.LookRotation(aimDir);
                if (req.Creator != null && !req.Creator.IsDestroyed) proj.ignoreEntity = req.Creator;
                proj.IgnoreAI = !req.IsFriendly;
                proj.InitializeVelocity(aimDir * speed);
            }

            rocket.Spawn();
            if (req.Creator is BasePlayer creatorPlayer && !creatorPlayer.IsDestroyed) rocket.SetCreator(creatorPlayer);
            if (req.DamageScale > 0f) rocket.SetDamageScale(req.DamageScale);

            Effect.server.Run(FxRocketLaunch, req.Origin);

            ulong rocketId = rocket.net.ID.Value;
            explosiveToSession[rocketId] = s;
            s.ExplosiveIds.Add(rocketId);
            s.LiveExplosives.Add(rocket);
            if (req.IsFriendly) friendlyRocketIds.Add(rocketId);
        }

        private void SpawnWave20EscortHeli(RaidSession s, float rtNow)
        {
            CleanupEscortHeli(s);
            Vector3 spawnPos = s.BaseCenter + new Vector3(45f, 38f, 30f);
            PatrolHelicopter heli = GameManager.server.CreateEntity(HeliPrefab, spawnPos) as PatrolHelicopter;
            if (heli == null) return;

            heli.enableSaving = false;
            heli.maxCratesToSpawn = 0;
            heli.Spawn();

            float hp = Mathf.Max(4000f, s.Tier.EscortHeliHp * GetMultiplayerScale(s));
            heli.InitializeHealth(hp, hp);

            PatrolHelicopterAI ai = heli.GetComponent<PatrolHelicopterAI>();
            if (ai == null)
            {
                heli.Kill();
                return;
            }

            heli.transform.position = spawnPos;
            HeliLastPosField?.SetValue(ai, spawnPos);
            HeliLastDirField?.SetValue(ai, Vector3.forward);
            HeliPushField?.SetValue(ai, Vector3.zero);

            EventCore?.Call("RegisterEntity", heli, EventTag, s.OwnerId, s.DefenderIds, s.Id);
            EventCore?.Call("SetHeliEscortMode", heli, true);

            ulong id = heli.net.ID.Value;
            heliToSession[id] = s;
            s.EscortHeli = new EscortHeliState
            {
                NetId = id,
                Heli = heli,
                Ai = ai,
                Angle = 0f,
                LastTick = rtNow,
                OrigMaxSpeed = ai.maxSpeed,
                OrigMaxRotation = ai.maxRotationSpeed,
                OrigCourseLerp = ai.courseAdjustLerpTime,
                OrigWindForce = ai.windForce
            };
        }

        private void TickEscortHeli(RaidSession s, float rtNow)
        {
            EscortHeliState hs = s.EscortHeli;
            if (hs == null) return;
            if (hs.Heli == null || hs.Heli.IsDestroyed || hs.Ai == null)
            {
                CleanupEscortHeli(s);
                return;
            }

            PatrolHelicopterAI ai = hs.Ai;
            HeliSpawnTimeField?.SetValue(ai, rtNow);

            if (ai.IsDead)
            {
                if (!hs.Downed)
                {
                    hs.Downed = true;
                    hs.DownedAt = rtNow;
                    HeliClearTargetsMethod?.Invoke(ai, null);
                }
                else if (rtNow - hs.DownedAt >= 6f)
                {
                    CleanupEscortHeli(s);
                }
                return;
            }

            // Keep heli orbiting cleanly over the player's base and prune non-defender targets
            float dt = Mathf.Clamp(rtNow - hs.LastTick, 0f, 1f);
            hs.LastTick = rtNow;
            hs.Angle = (hs.Angle + 0.28f * dt) % (2f * Mathf.PI);

            ai.maxSpeed = Mathf.Min(hs.OrigMaxSpeed, 20f);
            ai.maxRotationSpeed = Mathf.Min(hs.OrigMaxRotation, 1.8f);
            ai.windForce = 0f;
            ai.interestZoneOrigin = s.BaseCenter;

            if (ai._targetList != null)
            {
                HashSet<BasePlayer> targetSet = HeliTargetSetField?.GetValue(ai) as HashSet<BasePlayer>;
                for (int i = ai._targetList.Count - 1; i >= 0; i--)
                {
                    BasePlayer t = ai._targetList[i]?.ply;
                    if (t == null || !s.DefenderIds.Contains(t.userID))
                    {
                        ai._targetList.RemoveAt(i);
                        if (t != null) targetSet?.Remove(t);
                    }
                }
            }

            float r = Mathf.Clamp(s.BaseRadius + 24f, 34f, 58f);
            Vector3 orbitPos = s.BaseCenter + new Vector3(Mathf.Sin(hs.Angle) * r, 34f, Mathf.Cos(hs.Angle) * r);
            ai.SetTargetDestination(orbitPos);
        }

        private void CleanupEscortHeli(RaidSession s)
        {
            EscortHeliState hs = s?.EscortHeli;
            if (hs == null) return;
            heliToSession.Remove(hs.NetId);
            if (hs.Heli != null && !hs.Heli.IsDestroyed)
            {
                hs.Heli.maxCratesToSpawn = 0;
                EventCore?.Call("UnregisterEntity", hs.Heli);
                hs.Heli.Kill();
            }
            s.EscortHeli = null;
        }

        #endregion

        #region Roguelike Fortifications, KFC Summons & Corpse-to-Bag Aggregation

        private int GetBaseCardStacks(RaidSession s, string cardId)
        {
            return s != null && s.BaseCards.TryGetValue(cardId, out int count) ? count : 0;
        }

        private int GetPlayerCardStacks(RaidSession s, ulong playerId, string cardId)
        {
            if (s == null) return 0;
            if (s.BaseCards.TryGetValue(cardId, out int bc) && bc > 0) return bc;
            if (playerId != 0UL && s.PersonalCards.TryGetValue(playerId, out Dictionary<string, int> map) &&
                map.TryGetValue(cardId, out int pc))
            {
                return pc;
            }
            return 0;
        }

        private bool AnyDefenderHasPersonalCard(RaidSession s, string cardId)
        {
            foreach (Dictionary<string, int> map in s.PersonalCards.Values)
            {
                if (map.TryGetValue(cardId, out int c) && c > 0) return true;
            }
            return false;
        }

        private void RecordDirectorDamage(RaidSession s, string source, float dmg)
        {
            if (s == null || dmg <= 0f) return;
            switch (source)
            {
                case "turret": s.StageDmgTurret += dmg; break;
                case "trap": s.StageDmgTrap += dmg; break;
                case "gun": s.StageDmgGun += dmg; break;
                case "summon": s.StageDmgSummon += dmg; break;
                case "wall": s.StageDmgWall += dmg; break;
            }
        }

        private void ApplySyntheticRaiderDamage(RaidSession s, RaiderUnit u, float amount, DamageType dmgType, string sourceKey, BaseEntity attacker)
        {
            if (s == null || u == null || u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead() || amount <= 0f) return;

            // Boss Captain Compliance Shield reduces non-EMP damage by 65%
            float rtNow = Time.realtimeSinceStartup;
            if (u.Role == RaiderRole.BossCaptain && rtNow < u.BossShieldUntil && dmgType != DamageType.ElectricShock)
            {
                amount *= 0.35f;
            }

            if (u.ShieldHp > 0f)
            {
                float absorbed = Mathf.Min(u.ShieldHp, amount);
                u.ShieldHp -= absorbed;
                amount -= absorbed;
                if (amount <= 0.1f) return;
            }

            RecordDirectorDamage(s, sourceKey, amount);
            applyingSyntheticDamage = true;
            try
            {
                u.Npc.Hurt(amount, dmgType, attacker, false);
            }
            finally
            {
                applyingSyntheticDamage = false;
            }
        }

        private void DamageRaidersInRadius(RaidSession s, Vector3 center, float radius, float dmg, DamageType dmgType, string sourceKey, BaseEntity attacker, float stunSec = 0f, bool breakBossShield = false)
        {
            float rSq = radius * radius;
            float rtNow = Time.realtimeSinceStartup;
            foreach (RaiderUnit u in new List<RaiderUnit>(s.AliveRaiders.Values))
            {
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) continue;
                if ((u.Npc.transform.position - center).sqrMagnitude > rSq) continue;

                if (breakBossShield && u.Role == RaiderRole.BossCaptain && rtNow < u.BossShieldUntil)
                {
                    u.BossShieldUntil = 0f;
                    NotifyDefenders(s, "BossShieldBroken");
                    Effect.server.Run(FxShock, u.Npc.transform.position + Vector3.up * 1.5f);
                }
                if (stunSec > 0f)
                {
                    u.StunnedUntil = Mathf.Max(u.StunnedUntil, rtNow + (u.IsBoss ? stunSec * 0.55f : stunSec));
                }
                ApplySyntheticRaiderDamage(s, u, dmg, dmgType, sourceKey, attacker);
            }
        }

        private void TickDefenseAndRoguelikeSystems(RaidSession s, float rtNow)
        {
            // 1. Night Repair Crew (wall_2): every 6s heal 3 lowest blocks/turrets/TC by 8% ignoring 30s combat CD
            int wall2 = GetBaseCardStacks(s, "wall_2");
            if (wall2 > 0 && rtNow >= s.NextAutoRepairAt)
            {
                s.NextAutoRepairAt = rtNow + 6f;
                RepairLowestBaseTargets(s, maxTargets: 3 * wall2, healRatio: 0.08f);
            }

            // 2. Pending PDD mine & beartrap auto-regen (trap_2)
            if (s.Defense.PendingMineRegens.Count > 0)
            {
                for (int i = s.Defense.PendingMineRegens.Count - 1; i >= 0; i--)
                {
                    PendingMineRegen reg = s.Defense.PendingMineRegens[i];
                    if (rtNow < reg.ReadyAt) continue;
                    s.Defense.PendingMineRegens.RemoveAt(i);
                    if (reg.IsBearTrap)
                    {
                        if (reg.TrapRef != null && !reg.TrapRef.IsDestroyed && !reg.TrapRef.Armed()) reg.TrapRef.Arm();
                    }
                    else
                    {
                        SpawnTempPddMine(s, reg.Pos, reg.Rot);
                    }
                }
            }

            // 3. Fortification active proximity loop (spikes, barricades, high walls, mine/beartrap fallback)
            if (rtNow >= s.NextFortificationTickAt && s.AliveRaiders.Count > 0)
            {
                s.NextFortificationTickAt = rtNow + 0.5f;
                TickFortificationHits(s, rtNow);
            }

            // 4. KFC Summon roster maintenance & active direct AI
            TickSummons(s, rtNow);
        }

        private void TickFortificationHits(RaidSession s, float rtNow)
        {
            DefenseLineCache d = s.Defense;
            int trap1 = GetBaseCardStacks(s, "trap_1");
            int trap3 = GetBaseCardStacks(s, "trap_3");
            int trap4 = GetBaseCardStacks(s, "trap_4");
            float mult = trap1 > 0 ? (1f + 2f * trap1) : 1f;

            // Prune destroyed fortifications lazily
            d.Barricades.RemoveAll(b => b == null || b.IsDestroyed);
            d.Landmines.RemoveAll(m => m == null || m.IsDestroyed);
            d.TempPddMines.RemoveAll(m => m == null || m.IsDestroyed);
            d.BearTraps.RemoveAll(t => t == null || t.IsDestroyed);
            d.HighWalls.RemoveAll(w => w == null || w.IsDestroyed);

            foreach (RaiderUnit u in new List<RaiderUnit>(s.AliveRaiders.Values))
            {
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) continue;
                Vector3 rp = u.Npc.transform.position;

                // Barricades & floor spikes (reliably damage & slow raiders even when native TriggerHurtEx misses NPCs!)
                for (int i = 0; i < d.Barricades.Count; i++)
                {
                    Barricade bar = d.Barricades[i];
                    if ((bar.transform.position - rp).sqrMagnitude <= 4.4f)
                    {
                        float dmg = (14f + u.MaxHp * 0.015f) * mult;
                        ApplySyntheticRaiderDamage(s, u, dmg, DamageType.Slash, "trap", bar);
                        u.SlowedUntil = Mathf.Max(u.SlowedUntil, rtNow + (trap1 > 0 ? 4.0f : 1.5f));
                        if (trap3 > 0) u.PoisonedUntil = Mathf.Max(u.PoisonedUntil, rtNow + 6.0f);
                        if (trap4 > 0) u.BurningUntil = Mathf.Max(u.BurningUntil, rtNow + 5.0f);
                        break;
                    }
                }
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) continue;

                // High external wall barbed wire contact
                for (int i = 0; i < d.HighWalls.Count; i++)
                {
                    BaseCombatEntity hw = d.HighWalls[i];
                    if ((hw.transform.position - rp).sqrMagnitude <= 5.5f)
                    {
                        float dmg = (10f + u.MaxHp * 0.01f) * mult;
                        ApplySyntheticRaiderDamage(s, u, dmg, DamageType.Slash, "trap", hw);
                        u.SlowedUntil = Mathf.Max(u.SlowedUntil, rtNow + 2.5f);
                        if (trap3 > 0) u.PoisonedUntil = Mathf.Max(u.PoisonedUntil, rtNow + 6.0f);
                        break;
                    }
                }
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) continue;

                // BearTrap proximity fallback & auto-arm scheduling
                for (int i = 0; i < d.BearTraps.Count; i++)
                {
                    BearTrap bt = d.BearTraps[i];
                    if (!bt.Armed()) continue;
                    if ((bt.transform.position - rp).sqrMagnitude <= 2.4f)
                    {
                        bt.Fire();
                        float dmg = (35f + u.MaxHp * 0.06f) * mult;
                        ApplySyntheticRaiderDamage(s, u, dmg, DamageType.Bite, "trap", bt);
                        u.SlowedUntil = Mathf.Max(u.SlowedUntil, rtNow + 4.5f);
                        if (trap3 > 0) u.PoisonedUntil = Mathf.Max(u.PoisonedUntil, rtNow + 6.0f);
                        if (GetBaseCardStacks(s, "trap_2") > 0)
                        {
                            d.PendingMineRegens.Add(new PendingMineRegen
                            {
                                IsBearTrap = true,
                                TrapRef = bt,
                                ReadyAt = rtNow + Mathf.Max(3f, config.Roguelike.MineRegenSeconds)
                            });
                        }
                        break;
                    }
                }
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) continue;

                // Landmine (base + PDD temp mines) proximity fallback
                TriggerNearbyMineList(s, d.Landmines, u, rp, mult, trap3, trap4, rtNow);
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) continue;
                TriggerNearbyMineList(s, d.TempPddMines, u, rp, mult, trap3, trap4, rtNow);
            }
        }

        private void TriggerNearbyMineList(RaidSession s, List<Landmine> mines, RaiderUnit u, Vector3 rp, float mult, int trap3, int trap4, float rtNow)
        {
            for (int i = mines.Count - 1; i >= 0; i--)
            {
                Landmine m = mines[i];
                if (m == null || m.IsDestroyed || !m.Armed()) continue;
                if ((m.transform.position - rp).sqrMagnitude > 2.6f) continue;

                Vector3 mPos = m.transform.position;
                Quaternion mRot = m.transform.rotation;
                Effect.server.Run(FxGasExplosion, mPos + Vector3.up * 0.2f);
                float blast = (75f + u.MaxHp * 0.10f) * mult;
                DamageRaidersInRadius(s, mPos, 4.8f, blast, DamageType.Explosion, "trap", m, stunSec: 1.0f, breakBossShield: true);

                foreach (RaiderUnit near in s.AliveRaiders.Values)
                {
                    if (near.Npc == null || near.Npc.IsDestroyed) continue;
                    if ((near.Npc.transform.position - mPos).sqrMagnitude <= 23f)
                    {
                        near.SlowedUntil = Mathf.Max(near.SlowedUntil, rtNow + 4f);
                        if (trap3 > 0) near.PoisonedUntil = Mathf.Max(near.PoisonedUntil, rtNow + 6f);
                        if (trap4 > 0) near.BurningUntil = Mathf.Max(near.BurningUntil, rtNow + 5f);
                    }
                }

                if (m.net != null) tempMineToSession.Remove(m.net.ID.Value);
                mines.RemoveAt(i);
                m.Kill();

                if (GetBaseCardStacks(s, "trap_2") > 0)
                {
                    s.Defense.PendingMineRegens.Add(new PendingMineRegen
                    {
                        IsBearTrap = false,
                        Pos = mPos,
                        Rot = mRot,
                        ReadyAt = rtNow + Mathf.Max(3f, config.Roguelike.MineRegenSeconds)
                    });
                }
                break;
            }
        }

        private void EnsureTempPddMines(RaidSession s)
        {
            int cap = Mathf.Clamp(config.Roguelike.TempPddMinesMax, 1, 10);
            s.Defense.TempPddMines.RemoveAll(m => m == null || m.IsDestroyed);
            int need = cap - s.Defense.TempPddMines.Count;
            for (int i = 0; i < need; i++)
            {
                float angle = (i * (Mathf.PI * 2f / cap)) + UnityEngine.Random.Range(-0.2f, 0.2f);
                float dist = s.BaseRadius + UnityEngine.Random.Range(3.5f, 8.5f);
                float x = s.BaseCenter.x + Mathf.Cos(angle) * dist;
                float z = s.BaseCenter.z + Mathf.Sin(angle) * dist;
                float y = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z)) : s.BaseCenter.y;
                Vector3 candidate = new Vector3(x, y + 0.05f, z);
                if (WaterLevel.Test(candidate, true, false)) continue;
                SpawnTempPddMine(s, candidate, Quaternion.identity);
            }
        }

        private void SpawnTempPddMine(RaidSession s, Vector3 pos, Quaternion rot)
        {
            if (s.Defense.TempPddMines.Count >= Mathf.Clamp(config.Roguelike.TempPddMinesMax + 4, 4, 12)) return;
            Landmine mine = GameManager.server.CreateEntity(LandminePrefab, pos, rot) as Landmine;
            if (mine == null) return;
            mine.enableSaving = false;
            mine.OwnerID = s.OwnerId;
            mine.Spawn();
            mine.Arm();
            ulong id = mine.net.ID.Value;
            s.Defense.TempPddMines.Add(mine);
            s.Defense.DefenseEntityIds.Add(id);
            tempMineToSession[id] = s;
        }

        private void ResetNearbyRegenMines(RaidSession s, Vector3 center, float radius)
        {
            float rSq = radius * radius;
            for (int i = s.Defense.PendingMineRegens.Count - 1; i >= 0; i--)
            {
                PendingMineRegen reg = s.Defense.PendingMineRegens[i];
                Vector3 pos = reg.IsBearTrap && reg.TrapRef != null ? reg.TrapRef.transform.position : reg.Pos;
                if ((pos - center).sqrMagnitude > rSq) continue;
                s.Defense.PendingMineRegens.RemoveAt(i);
                if (reg.IsBearTrap)
                {
                    if (reg.TrapRef != null && !reg.TrapRef.IsDestroyed && !reg.TrapRef.Armed()) reg.TrapRef.Arm();
                }
                else
                {
                    SpawnTempPddMine(s, reg.Pos, reg.Rot);
                }
            }
        }

        private int RepairLowestBaseTargets(RaidSession s, int maxTargets, float healRatio, Vector3? nearPos = null, float nearRadius = 0f)
        {
            var candidates = new List<BaseCombatEntity>();
            if (s.TargetTc != null && !s.TargetTc.IsDestroyed && s.TargetTc.health < s.TargetTc.MaxHealth() - 0.5f)
            {
                candidates.Add(s.TargetTc);
            }

            BuildingManager.Building b = s.TargetTc?.GetBuilding();
            if (b != null)
            {
                if (b.buildingBlocks != null)
                {
                    foreach (BuildingBlock blk in b.buildingBlocks)
                    {
                        if (blk != null && !blk.IsDestroyed && blk.health < blk.MaxHealth() - 0.5f) candidates.Add(blk);
                    }
                }
                if (b.decayEntities != null)
                {
                    foreach (DecayEntity dec in b.decayEntities)
                    {
                        if (dec == null || dec.IsDestroyed || dec is BuildingBlock || ReferenceEquals(dec, s.TargetTc)) continue;
                        if (dec.health < dec.MaxHealth() - 0.5f) candidates.Add(dec);
                    }
                }
            }

            for (int i = 0; i < s.Defense.Turrets.Count; i++)
            {
                AutoTurret t = s.Defense.Turrets[i];
                if (t != null && !t.IsDestroyed && t.health < t.MaxHealth() - 0.5f && !candidates.Contains(t))
                {
                    candidates.Add(t);
                }
            }

            if (nearPos.HasValue && nearRadius > 0f)
            {
                float rSq = nearRadius * nearRadius;
                candidates.RemoveAll(e => (e.transform.position - nearPos.Value).sqrMagnitude > rSq);
            }

            if (candidates.Count == 0) return 0;

            candidates.Sort((a, c) => (a.health / Mathf.Max(1f, a.MaxHealth())).CompareTo(c.health / Mathf.Max(1f, c.MaxHealth())));
            int limit = maxTargets <= 0 ? candidates.Count : Math.Min(maxTargets, candidates.Count);
            int healed = 0;
            for (int i = 0; i < limit; i++)
            {
                BaseCombatEntity ent = candidates[i];
                float add = ent.MaxHealth() * healRatio;
                ent.SetHealth(Mathf.Min(ent.MaxHealth(), ent.health + add));
                ent.SendNetworkUpdate();
                healed++;
            }
            return healed;
        }

        private void HealLowestTurret(RaidSession s, float healRatio)
        {
            AutoTurret lowest = null;
            float bestRatio = 0.999f;
            for (int i = 0; i < s.Defense.Turrets.Count; i++)
            {
                AutoTurret t = s.Defense.Turrets[i];
                if (t == null || t.IsDestroyed) continue;
                float r = t.health / Mathf.Max(1f, t.MaxHealth());
                if (r < bestRatio) { bestRatio = r; lowest = t; }
            }
            if (lowest != null)
            {
                lowest.SetHealth(Mathf.Min(lowest.MaxHealth(), lowest.health + lowest.MaxHealth() * healRatio));
                lowest.SendNetworkUpdate();
            }
        }

        private void RefillAllBaseTurretAmmo(RaidSession s, int bullets)
        {
            for (int i = 0; i < s.Defense.Turrets.Count; i++)
            {
                AutoTurret t = s.Defense.Turrets[i];
                if (t == null || t.IsDestroyed || !t.IsOnline()) continue;
                BaseProjectile gun = t.GetAttachedWeapon();
                if (gun?.primaryMagazine == null) continue;
                gun.primaryMagazine.contents = Math.Min(gun.primaryMagazine.capacity, gun.primaryMagazine.contents + bullets);
                gun.SendNetworkUpdate();
            }
        }

        #endregion

        #region KFC Crazy Thursday Summons (Gen2 Direct Steering, <= 12 Cap, 3.5x Chicken King)

        private int DesiredBroilerCap(RaidSession s)
        {
            int sum1 = GetBaseCardStacks(s, "summon_1");
            if (sum1 <= 0) return 0;
            int baseCap = s.KfcFrenziedBucket ? 8 : 5;
            if (GetBaseCardStacks(s, "summon_2") > 0) baseCap += 4;
            return Math.Min(baseCap, Mathf.Clamp(config.Budget.MaxAliveSummons, 4, 12));
        }

        private void EnsureSummonsForWave(RaidSession s, float rtNow)
        {
            if (GetBaseCardStacks(s, "summon_1") <= 0) return;

            // Auto Thursday Crazy Thursday bonus!
            if (!s.KfcFrenziedBucket && config.Roguelike.EnableThursdayAutoKfcBuff && DateTime.Now.DayOfWeek == DayOfWeek.Thursday)
            {
                s.KfcFrenziedBucket = true;
                NotifyDefenders(s, "KfcThursdayAuto");
            }

            int cap = DesiredBroilerCap(s);
            int curBroilers = CountSummonsOfKind(s, SummonKind.Broiler);
            int maxTotal = Mathf.Clamp(config.Budget.MaxAliveSummons, 4, 12);

            while (curBroilers < cap && s.AliveSummons.Count < maxTotal)
            {
                if (SpawnFriendlySummon(s, SummonKind.Broiler, PickSummonSpawnPoint(s), rtNow) == null) break;
                curBroilers++;
            }

            if (GetBaseCardStacks(s, "summon_3") > 0)
            {
                if (CountSummonsOfKind(s, SummonKind.Bull) == 0 && s.AliveSummons.Count < maxTotal)
                {
                    SpawnFriendlySummon(s, SummonKind.Bull, PickSummonSpawnPoint(s), rtNow);
                }
                if (CountSummonsOfKind(s, SummonKind.Panther) == 0 && s.AliveSummons.Count < maxTotal)
                {
                    SpawnFriendlySummon(s, SummonKind.Panther, PickSummonSpawnPoint(s), rtNow);
                }
            }

            TryFuseChickenKing(s, rtNow);
        }

        private void TryFuseChickenKing(RaidSession s, float rtNow)
        {
            if (GetBaseCardStacks(s, "summon_4") <= 0) return;
            if (CountSummonsOfKind(s, SummonKind.ChickenKing) > 0) return;

            var broilers = new List<SummonUnit>();
            foreach (SummonUnit su in s.AliveSummons.Values)
            {
                if (su.Kind == SummonKind.Broiler && su.Entity != null && !su.Entity.IsDestroyed) broilers.Add(su);
            }
            if (broilers.Count < 6) return;

            Vector3 fusePos = broilers[0].Entity.transform.position;
            // Fuse 4 broilers into the 3.5x Giant Chicken King (keeps total entity count lower!)
            for (int i = 0; i < 4; i++)
            {
                SummonUnit b = broilers[i];
                s.AliveSummons.Remove(b.NetId);
                summonToSession.Remove(b.NetId);
                if (b.Entity != null && !b.Entity.IsDestroyed) b.Entity.Kill();
            }

            if (SpawnFriendlySummon(s, SummonKind.ChickenKing, fusePos, rtNow) != null)
            {
                Effect.server.Run(FxExplosion, fusePos + Vector3.up * 0.8f);
                NotifyDefenders(s, "ChickenKingBorn");
            }
        }

        private Vector3 PickSummonSpawnPoint(RaidSession s)
        {
            float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            float dist = s.BaseRadius + UnityEngine.Random.Range(3f, 8f);
            Vector3 raw = s.BaseCenter + new Vector3(Mathf.Cos(ang) * dist, 1f, Mathf.Sin(ang) * dist);
            if (TerrainMeta.HeightMap != null) raw.y = TerrainMeta.HeightMap.GetHeight(raw) + 0.25f;
            if (TrySampleWalkablePosition(raw, 6f, out Vector3 snapped)) return snapped;
            return s.SpawnPoints.Count > 0 ? Vector3.Lerp(s.BaseCenter, s.SpawnPoints[0], 0.45f) : raw;
        }

        private SummonUnit SpawnFriendlySummon(RaidSession s, SummonKind kind, Vector3 pos, float rtNow)
        {
            int maxTotal = Mathf.Clamp(config.Budget.MaxAliveSummons, 4, 12);
            if (s.AliveSummons.Count >= maxTotal) return null;

            string prefab;
            float scale;
            float hp;
            float dmg;
            float range;
            float baseRaiderHp = ComputeRaiderHp(s, Math.Max(1, s.CurrentWave));

            switch (kind)
            {
                case SummonKind.Bull:
                    prefab = BullPrefab;
                    scale = 1.25f;
                    hp = Mathf.Max(600f, baseRaiderHp * 2.2f);
                    dmg = Mathf.Max(45f, baseRaiderHp * 0.22f);
                    range = 3.2f;
                    break;
                case SummonKind.Panther:
                    prefab = PantherPrefab;
                    scale = 1.15f;
                    hp = Mathf.Max(420f, baseRaiderHp * 1.4f);
                    dmg = Mathf.Max(65f, baseRaiderHp * 0.30f);
                    range = 3.0f;
                    break;
                case SummonKind.ChickenKing:
                    prefab = ChickenPrefab;
                    scale = 3.5f;
                    hp = Mathf.Max(1800f, baseRaiderHp * 5.5f);
                    dmg = Mathf.Max(95f, baseRaiderHp * 0.40f);
                    range = 4.2f;
                    break;
                default:
                    prefab = ChickenPrefab;
                    scale = s.KfcFrenziedBucket ? 1.45f : 1.15f;
                    hp = Mathf.Max(180f, baseRaiderHp * (s.KfcFrenziedBucket ? 0.85f : 0.60f));
                    dmg = Mathf.Max(28f, baseRaiderHp * (s.KfcFrenziedBucket ? 0.16f : 0.11f));
                    range = 2.6f;
                    break;
            }

            BaseCombatEntity combat = GameManager.server.CreateEntity(prefab, pos, Quaternion.identity) as BaseCombatEntity;
            if (combat == null) return null;

            combat.enableSaving = false;
            combat.OwnerID = s.OwnerId;
            if (scale > 1.01f)
            {
                combat.networkEntityScale = true;
                combat.transform.localScale = Vector3.one * scale;
            }

            // Configure Gen2 BasicAnimalFsm before Spawn so chickens never flee!
            BasicAnimalFsm fsm = combat.GetComponent<BasicAnimalFsm>();
            if (fsm != null)
            {
                FsmFleeHpField?.SetValue(fsm, 0f);
                FsmFleeShotField?.SetValue(fsm, 0f);
                FsmChaseGiveUpField?.SetValue(fsm, 60f);
            }

            combat.Spawn();
            combat.InitializeHealth(hp, hp);
            combat.SendNetworkUpdateImmediate();

            SenseComponent senses = (combat as BaseNPC2)?.Senses ?? combat.GetComponent<SenseComponent>();
            senses?.ClearTarget();

            ulong netId = combat.net.ID.Value;
            var unit = new SummonUnit
            {
                NetId = netId,
                Entity = combat,
                NavAgent = combat.GetComponent<RustNavMeshAgent>(),
                Senses = senses,
                Kind = kind,
                Damage = dmg,
                AttackRange = range,
                NextAttackAt = rtNow + 0.5f,
                NextStompAt = rtNow + 4.0f,
                HomePos = pos
            };

            s.AliveSummons[netId] = unit;
            summonToSession[netId] = s;
            EventCore?.Call("RegisterEntity", combat, EventTag, s.OwnerId, s.DefenderIds, s.Id);
            return unit;
        }

        private void TickSummons(RaidSession s, float rtNow)
        {
            if (GetBaseCardStacks(s, "summon_1") <= 0) return;

            // Periodic kitchen restock
            float restockCd = GetBaseCardStacks(s, "summon_2") > 0 ? 5f : 10f;
            if (rtNow >= s.NextSummonRestockAt)
            {
                s.NextSummonRestockAt = rtNow + restockCd;
                int cap = DesiredBroilerCap(s);
                if (CountSummonsOfKind(s, SummonKind.Broiler) < cap && s.AliveSummons.Count < Mathf.Clamp(config.Budget.MaxAliveSummons, 4, 12))
                {
                    SpawnFriendlySummon(s, SummonKind.Broiler, PickSummonSpawnPoint(s), rtNow);
                    TryFuseChickenKing(s, rtNow);
                }
            }

            if (GetBaseCardStacks(s, "summon_3") > 0 && rtNow >= s.NextBullPantherRestockAt)
            {
                s.NextBullPantherRestockAt = rtNow + 15f;
                int maxTotal = Mathf.Clamp(config.Budget.MaxAliveSummons, 4, 12);
                if (CountSummonsOfKind(s, SummonKind.Bull) == 0 && s.AliveSummons.Count < maxTotal)
                {
                    SpawnFriendlySummon(s, SummonKind.Bull, PickSummonSpawnPoint(s), rtNow);
                }
                if (CountSummonsOfKind(s, SummonKind.Panther) == 0 && s.AliveSummons.Count < maxTotal)
                {
                    SpawnFriendlySummon(s, SummonKind.Panther, PickSummonSpawnPoint(s), rtNow);
                }
            }

            bool hasArmedSynergy = GetBaseCardStacks(s, "syn_gun_summon") > 0;
            bool hasSpicyWings = GetBaseCardStacks(s, "syn_trap_summon") > 0;
            bool inheritExplosive = hasArmedSynergy && AnyDefenderHasPersonalCard(s, "gun_2");
            bool inheritArc = hasArmedSynergy && AnyDefenderHasPersonalCard(s, "gun_4");
            float atkCd = s.KfcFrenziedBucket ? 0.85f : 1.15f;

            foreach (KeyValuePair<ulong, SummonUnit> kv in new List<KeyValuePair<ulong, SummonUnit>>(s.AliveSummons))
            {
                SummonUnit su = kv.Value;
                if (su.Entity == null || su.Entity.IsDestroyed || su.Entity.IsDead())
                {
                    s.AliveSummons.Remove(kv.Key);
                    summonToSession.Remove(kv.Key);
                    continue;
                }

                // Clear native player aggro so friendly chickens NEVER chase players!
                su.Senses?.ClearTarget();

                Vector3 pos = su.Entity.transform.position;
                bool preferRocketeers = su.Kind == SummonKind.Panther;
                RaiderUnit target = FindBestRaiderForSummon(s, pos, preferRocketeers);

                if (target == null || target.Npc == null || target.Npc.IsDestroyed)
                {
                    if (Vector3.Distance(pos, su.HomePos) > 8f) su.NavAgent?.SetDestination(su.HomePos);
                    continue;
                }

                Vector3 tPos = target.Npc.transform.position;
                float dist = Vector3.Distance(pos, tPos);

                if (dist <= su.AttackRange)
                {
                    if (rtNow >= su.NextAttackAt)
                    {
                        su.NextAttackAt = rtNow + atkCd;
                        ApplySyntheticRaiderDamage(s, target, su.Damage, DamageType.Bite, "summon", su.Entity);

                        if (su.Kind == SummonKind.Bull)
                        {
                            // Bull slams & briefly stuns breachers
                            target.StunnedUntil = Mathf.Max(target.StunnedUntil, rtNow + 0.9f);
                            Effect.server.Run(FxImpact, tPos + Vector3.up * 0.8f);
                        }
                        if (hasSpicyWings)
                        {
                            target.BurningUntil = Mathf.Max(target.BurningUntil, rtNow + 4.5f);
                            Effect.server.Run(FxFire, tPos + Vector3.up * 0.8f);
                        }
                        if (inheritExplosive)
                        {
                            Effect.server.Run(FxGasExplosion, tPos + Vector3.up * 0.6f);
                            DamageRaidersInRadius(s, tPos, 4.0f, su.Damage * 0.55f + target.MaxHp * 0.015f, DamageType.Explosion, "summon", su.Entity);
                        }
                        if (inheritArc)
                        {
                            TriggerChainLightning(s, target, su.Damage * 0.55f, "summon", su.Entity, rtNow);
                        }
                    }

                    // Chicken King 4s AoE stomp shockwave
                    if (su.Kind == SummonKind.ChickenKing && rtNow >= su.NextStompAt)
                    {
                        su.NextStompAt = rtNow + 4.0f;
                        Effect.server.Run(FxExplosion, pos + Vector3.up * 0.4f);
                        DamageRaidersInRadius(s, pos, 7.5f, su.Damage * 1.45f, DamageType.Blunt, "summon", su.Entity, stunSec: 1.2f, breakBossShield: true);
                    }
                }
                else
                {
                    su.NavAgent?.SetDestination(tPos);
                }
            }
        }

        private static int CountSummonsOfKind(RaidSession s, SummonKind kind)
        {
            int n = 0;
            foreach (SummonUnit su in s.AliveSummons.Values)
            {
                if (su.Kind == kind && su.Entity != null && !su.Entity.IsDestroyed) n++;
            }
            return n;
        }

        private static RaiderUnit FindBestRaiderForSummon(RaidSession s, Vector3 pos, bool preferRocketeers)
        {
            RaiderUnit best = null;
            float bestScore = float.MaxValue;
            foreach (RaiderUnit u in s.AliveRaiders.Values)
            {
                if (u.Npc == null || u.Npc.IsDestroyed || u.Npc.IsDead()) continue;
                float dSq = (u.Npc.transform.position - pos).sqrMagnitude;
                if (preferRocketeers && (u.Role == RaiderRole.Rocketeer || u.Role == RaiderRole.SmokeSniper || u.Role == RaiderRole.BossTwinSniper))
                {
                    dSq *= 0.25f;
                }
                if (dSq < bestScore) { bestScore = dSq; best = u; }
            }
            return best;
        }

        private static SummonUnit FindNearestSummon(RaidSession s, Vector3 pos)
        {
            SummonUnit best = null;
            float bestSq = float.MaxValue;
            foreach (SummonUnit su in s.AliveSummons.Values)
            {
                if (su.Entity == null || su.Entity.IsDestroyed || su.Entity.IsDead()) continue;
                float sq = (su.Entity.transform.position - pos).sqrMagnitude;
                if (sq < bestSq) { bestSq = sq; best = su; }
            }
            return best;
        }

        #endregion

        #region NPC Corpse Timed Conversion & Nearby 36-Slot Bag Aggregation

        private void TickTrackedCorpses(RaidSession s, float rtNow)
        {
            if (s.TrackedCorpses.Count == 0) return;
            for (int i = s.TrackedCorpses.Count - 1; i >= 0; i--)
            {
                TrackedCorpse tc = s.TrackedCorpses[i];
                if (tc.Corpse == null || tc.Corpse.IsDestroyed)
                {
                    s.TrackedCorpses.RemoveAt(i);
                    continue;
                }
                if (rtNow < tc.ConvertAt) continue;

                s.TrackedCorpses.RemoveAt(i);
                ConvertCorpseIntoAggregatedBag(s, tc.Corpse, tc.Pos, rtNow);
            }
        }

        private void ConvertCorpseIntoAggregatedBag(RaidSession s, LootableCorpse corpse, Vector3 fallbackPos, float rtNow)
        {
            if (corpse == null || corpse.IsDestroyed) return;
            Vector3 pos = corpse.transform != null ? corpse.transform.position : fallbackPos;

            ItemContainer mainPocket = (corpse.containers != null && corpse.containers.Length > 0) ? corpse.containers[0] : null;
            if (mainPocket == null || mainPocket.itemList == null || mainPocket.itemList.Count == 0)
            {
                corpse.Kill();
                return;
            }

            float aggRadius = Mathf.Clamp(config.Budget.LootBagAggregateRadiusMeters, 8f, 45f);
            int maxBags = Mathf.Clamp(config.Budget.MaxLootBagsPerSession, 2, 12);
            float despawnSec = Mathf.Max(300f, config.Budget.LootBagDespawnSeconds);

            var items = new List<Item>(mainPocket.itemList);
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (item == null) continue;

                LootBagRecord targetBag = FindNearestAvailableLootBag(s, pos, aggRadius, item);
                if (targetBag == null && s.LootBags.Count < maxBags)
                {
                    targetBag = SpawnAggregatedLootBag(s, pos, rtNow, despawnSec);
                }
                if (targetBag == null)
                {
                    // Cap reached -> try any bag in session that can still stack or accept the item
                    targetBag = FindNearestAvailableLootBag(s, pos, 999f, item);
                }

                if (targetBag?.Bag?.inventory != null)
                {
                    if (item.MoveToContainer(targetBag.Bag.inventory, -1, allowStack: true))
                    {
                        targetBag.ExpiresAt = rtNow + despawnSec;
                        targetBag.Bag.ResetRemovalTime(despawnSec);
                        targetBag.Bag.SendNetworkUpdate();
                    }
                }
            }

            corpse.Kill();
        }

        private static LootBagRecord FindNearestAvailableLootBag(RaidSession s, Vector3 pos, float maxRadius, Item sampleItem)
        {
            float rSq = maxRadius * maxRadius;
            LootBagRecord best = null;
            float bestSq = rSq;

            for (int i = s.LootBags.Count - 1; i >= 0; i--)
            {
                LootBagRecord rec = s.LootBags[i];
                if (rec.Bag == null || rec.Bag.IsDestroyed || rec.Bag.inventory == null)
                {
                    s.LootBags.RemoveAt(i);
                    continue;
                }

                float sq = (rec.Pos - pos).sqrMagnitude;
                if (sq > bestSq) continue;

                ItemContainer inv = rec.Bag.inventory;
                bool hasSpace = inv.itemList.Count < inv.capacity;
                if (!hasSpace && sampleItem != null && sampleItem.info.stackable > 1)
                {
                    for (int k = 0; k < inv.itemList.Count; k++)
                    {
                        Item ex = inv.itemList[k];
                        if (ex != null && ex.info.itemid == sampleItem.info.itemid && ex.skin == sampleItem.skin && ex.amount < ex.MaxStackable())
                        {
                            hasSpace = true;
                            break;
                        }
                    }
                }

                if (hasSpace)
                {
                    bestSq = sq;
                    best = rec;
                }
            }
            return best;
        }

        private LootBagRecord SpawnAggregatedLootBag(RaidSession s, Vector3 pos, float rtNow, float despawnSec)
        {
            if (TrySampleWalkablePosition(pos, 3f, out Vector3 snapped)) pos = snapped;
            DroppedItemContainer bag = GameManager.server.CreateEntity(LootBagPrefab, pos + Vector3.up * 0.2f, Quaternion.identity) as DroppedItemContainer;
            if (bag == null) return null;

            int slots = Mathf.Clamp(config.Budget.LootBagSlots, 24, 48);
            bag.enableSaving = false;
            bag.lootPanelName = "generic_resizable";
            bag._playerName = $"RaidMe Loot ({s.OwnerName})";
            bag.playerSteamID = 0UL;
            bag.OwnerID = 0UL;
            bag.ItemBasedDespawn = false;
            bag.Spawn();

            if (bag.inventory == null)
            {
                bag.inventory = new ItemContainer();
                bag.inventory.ServerInitialize(null, slots);
                bag.inventory.GiveUID();
            }
            else if (bag.inventory.capacity < slots)
            {
                bag.inventory.capacity = slots;
            }

            bag.ResetRemovalTime(despawnSec);
            bag.SendNetworkUpdate();

            EventCore?.Call("ProtectLoot", bag, s.DefenderIds, despawnSec, EventTag, s.Id + "_loot", s.OwnerId, false);

            var rec = new LootBagRecord
            {
                NetId = bag.net.ID.Value,
                Bag = bag,
                Pos = pos,
                ExpiresAt = rtNow + despawnSec,
                SessionId = s.Id,
                OwnerId = s.OwnerId,
                DefenderIds = new HashSet<ulong>(s.DefenderIds)
            };
            s.LootBags.Add(rec);
            globalLootBags[rec.NetId] = rec;
            return rec;
        }

        #endregion

        #region Combat Hooks, Zero-Harmony Damage Whitelist & Card Procs

        // Synchronously bind explosive ownership during the detonation frame (fixes dead-planter C4 & friendly turret rockets!)
        private void OnTimedExplosiveExplode(TimedExplosive exp, Vector3 pos)
        {
            if (exp?.net == null || (activeSessions.Count == 0 && graceSessions.Count == 0)) return;
            ulong id = exp.net.ID.Value;

            if (explosiveToSession.TryGetValue(id, out RaidSession s))
            {
                detonatingFrame = Time.frameCount;
                detonatingSession = s;
                detonatingGrace = null;
                detonatingIsFriendlyRocket = friendlyRocketIds.Contains(id);
                detonatingPos = pos;

                // Incendiary Warhead affix: enemy rockets apply brief capped burn to defenders/walls visual
                if (!detonatingIsFriendlyRocket && HasAffix(s, EnemyAffix.IncendiaryWarhead) && exp.GetComponent<ServerProjectile>() != null)
                {
                    Effect.server.Run(FxFire, pos + Vector3.up * 0.4f);
                }
                return;
            }

            for (int i = 0; i < graceSessions.Count; i++)
            {
                if (graceSessions[i].ExplosiveIds.Contains(id))
                {
                    detonatingFrame = Time.frameCount;
                    detonatingSession = null;
                    detonatingGrace = graceSessions[i];
                    detonatingIsFriendlyRocket = friendlyRocketIds.Contains(id);
                    detonatingPos = pos;
                    return;
                }
            }
        }

        private object CanEntityTakeDamage(BaseEntity entity, HitInfo info)
        {
            if (activeSessions.Count == 0 && graceSessions.Count == 0) return null;
            if (entity == null || info == null) return null;

            // Clear stale synchronous detonation scope if frame moved on
            if (detonatingFrame != Time.frameCount)
            {
                detonatingSession = null;
                detonatingGrace = null;
                detonatingIsFriendlyRocket = false;
            }

            ulong victimId = entity.net != null ? entity.net.ID.Value : 0UL;

            // 0. Friendly turret rockets ONLY damage RaidMe raiders & escort heli (zero self/base/summon damage!)
            bool isFriendlyRocket = (detonatingSession != null && detonatingIsFriendlyRocket) ||
                                    (info.WeaponPrefab?.net != null && friendlyRocketIds.Contains(info.WeaponPrefab.net.ID.Value)) ||
                                    (info.Initiator?.net != null && friendlyRocketIds.Contains(info.Initiator.net.ID.Value));
            if (isFriendlyRocket)
            {
                if (victimId != 0UL && (raiderToSession.ContainsKey(victimId) || heliToSession.ContainsKey(victimId))) return true;
                return false;
            }

            // 1. Target base traps/barricades/landmines/turrets: zero friendly fire on own base, defenders, summons, or Tesla self-damage!
            if (TryResolveDefenseSource(info, out RaidSession defSrc))
            {
                if (victimId != 0UL && (raiderToSession.ContainsKey(victimId) || heliToSession.ContainsKey(victimId))) return true;
                // Block TeslaCoil self-damage, spikes self-damage, landmine base splash, flame turret base burn, and friendly summon/defender hits
                if (entity is BasePlayer vp && !vp.IsNpc) return false;
                if (victimId != 0UL && summonToSession.ContainsKey(victimId)) return false;
                if (IsTargetBaseEntity(defSrc, entity)) return false;
            }

            // 2. Raider / enemy explosive / escort heli damage
            if (TryResolveRaiderDamageSource(info, out RaidSession activeSrc, out GraceSession graceSrc))
            {
                // No friendly-fire between RaidMe raiders or escort heli
                if (victimId != 0UL)
                {
                    if (activeSrc != null && (activeSrc.AllRaiderIds.Contains(victimId) || (activeSrc.EscortHeli != null && activeSrc.EscortHeli.NetId == victimId))) return false;
                    if (graceSrc != null && graceSrc.AllRaiderIds.Contains(victimId)) return false;
                    // Friendly summons CAN be hurt by raiders
                    if (activeSrc != null && activeSrc.AliveSummons.ContainsKey(victimId)) return true;
                }

                if (entity is BasePlayer victimPlayer && !victimPlayer.IsNpc)
                {
                    if (activeSrc != null) return IsSessionDefender(activeSrc, victimPlayer);
                    if (graceSrc != null) return graceSrc.DefenderIds.Contains(victimPlayer.userID);
                    return false;
                }

                if (activeSrc != null) return IsTargetBaseEntity(activeSrc, entity);
                if (graceSrc != null) return IsGraceBaseEntity(graceSrc, entity);
                return false;
            }

            // 3. Victim IS a RaidMe raider or Wave 20 escort heli -> allow defenders, base turrets/traps, and friendly summons!
            RaidSession victimSession = null;
            if (victimId != 0UL)
            {
                if (!raiderToSession.TryGetValue(victimId, out victimSession))
                {
                    heliToSession.TryGetValue(victimId, out victimSession);
                }
            }
            if (victimSession != null)
            {
                BaseEntity attacker = info.Initiator;
                if (attacker == null && applyingSyntheticDamage) return true;
                if (attacker is BasePlayer atkPlayer && !atkPlayer.IsNpc)
                {
                    if (IsSessionDefender(victimSession, atkPlayer)) return true;
                }
                else if (attacker?.net != null && victimSession.AliveSummons.ContainsKey(attacker.net.ID.Value))
                {
                    return true;
                }
                else if (attacker != null && attacker.OwnerID.IsSteamId() && victimSession.AllowedOwners.Contains(attacker.OwnerID))
                {
                    return true;
                }
            }

            // 4. Protect friendly summons from defenders & base traps
            if (victimId != 0UL && summonToSession.TryGetValue(victimId, out RaidSession sumSess))
            {
                if (info.Initiator is BasePlayer p && !p.IsNpc) return false;
                if (info.Initiator != null && info.Initiator.OwnerID.IsSteamId() && sumSess.AllowedOwners.Contains(info.Initiator.OwnerID)) return false;
            }

            return null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo info)
        {
            if (applyingSyntheticDamage || activeSessions.Count == 0 || victim == null || info == null) return null;
            ulong victimId = victim.net != null ? victim.net.ID.Value : 0UL;
            float rtNow = Time.realtimeSinceStartup;

            // A. Victim is a RaidMe raider -> apply card multipliers, affixes, boss shield & on-hit roguelike procs!
            if (victimId != 0UL && raiderToSession.TryGetValue(victimId, out RaidSession s) &&
                s.AliveRaiders.TryGetValue(victimId, out RaiderUnit u))
            {
                BaseEntity initiator = info.Initiator;
                BasePlayer atkPlayer = info.InitiatorPlayer;

                // Enemy Affix: Armor Vest (-20% dmg)
                if (HasAffix(s, EnemyAffix.ArmorVest))
                {
                    info.damageTypes.ScaleAll(0.80f);
                }

                // Boss Captain Compliance Shield (-65% dmg)
                if (u.Role == RaiderRole.BossCaptain && rtNow < u.BossShieldUntil)
                {
                    info.damageTypes.ScaleAll(0.35f);
                }

                // AutoTurret hits
                if (initiator is AutoTurret turret && IsTargetBaseEntity(s, turret))
                {
                    int t1 = GetBaseCardStacks(s, "turret_1");
                    if (t1 > 0)
                    {
                        info.damageTypes.ScaleAll(1f + 0.40f * t1);
                        if (UnityEngine.Random.value < 0.25f) Effect.server.Run(FxShock, victim.transform.position + Vector3.up * 1.1f);
                    }

                    // turret_2: 50% chance to refund 1 bullet directly into turret mag
                    if (GetBaseCardStacks(s, "turret_2") > 0 && UnityEngine.Random.value < 0.50f)
                    {
                        BaseProjectile gun = turret.GetAttachedWeapon();
                        if (gun?.primaryMagazine != null && gun.primaryMagazine.contents < gun.primaryMagazine.capacity)
                        {
                            gun.primaryMagazine.contents++;
                        }
                    }

                    // turret_4: every 8 turret hits launch a staggered base-safe rocket!
                    if (GetBaseCardStacks(s, "turret_4") > 0)
                    {
                        s.TurretHitCounter++;
                        if (s.TurretHitCounter >= 8)
                        {
                            s.TurretHitCounter = 0;
                            Vector3 muzzle = turret.muzzlePos != null ? turret.muzzlePos.position : (turret.transform.position + Vector3.up * 0.9f);
                            QueueRocket(s, isFriendly: true, muzzle, victim.transform.position + Vector3.up * 0.8f, 44f, 1.4f, turret);
                        }
                    }

                    // syn_turret_summon: KFC Drop Mortar every 12 turret hits!
                    if (GetBaseCardStacks(s, "syn_turret_summon") > 0)
                    {
                        s.TurretMortarCounter++;
                        if (s.TurretMortarCounter >= 12)
                        {
                            s.TurretMortarCounter = 0;
                            Vector3 dropPos = victim.transform.position;
                            Effect.server.Run(FxGasExplosion, dropPos + Vector3.up * 0.6f);
                            DamageRaidersInRadius(s, dropPos, 5.0f, u.MaxHp * 0.14f + 60f, DamageType.Explosion, "summon", turret);
                            if (s.AliveSummons.Count < Mathf.Clamp(config.Budget.MaxAliveSummons, 4, 12))
                            {
                                SpawnFriendlySummon(s, SummonKind.Broiler, dropPos, rtNow);
                            }
                        }
                    }

                    RecordDirectorDamage(s, "turret", info.damageTypes.Total());
                }
                // Defender Trap / GunTrap / FlameTurret / TeslaCoil hits
                else if (initiator != null && (initiator is GunTrap || initiator is FlameTurret || initiator is TeslaCoil || initiator is BaseTrap || initiator is Barricade))
                {
                    int trap1 = GetBaseCardStacks(s, "trap_1");
                    if (trap1 > 0)
                    {
                        info.damageTypes.ScaleAll(1f + 2f * trap1);
                        u.SlowedUntil = Mathf.Max(u.SlowedUntil, rtNow + 4f);
                    }
                    if (GetBaseCardStacks(s, "trap_3") > 0) u.PoisonedUntil = Mathf.Max(u.PoisonedUntil, rtNow + 6f);
                    if (GetBaseCardStacks(s, "trap_4") > 0) u.BurningUntil = Mathf.Max(u.BurningUntil, rtNow + 5f);
                    RecordDirectorDamage(s, "trap", info.damageTypes.Total());
                }
                // Defender Gun hits
                else if (atkPlayer != null && !atkPlayer.IsNpc && IsSessionDefender(s, atkPlayer))
                {
                    int g1 = GetPlayerCardStacks(s, atkPlayer.userID, "gun_1");
                    float gunMult = 1f + 0.35f * g1;
                    if (rtNow < s.FuryBuffUntil) gunMult *= 1.50f;
                    if (gunMult > 1.001f) info.damageTypes.ScaleAll(gunMult);

                    float totalHitDmg = info.damageTypes.Total();
                    RecordDirectorDamage(s, "gun", totalHitDmg);

                    // gun_2: High-Explosive Bore (0-entity splash + 1.5% MaxHP true blast, 0.15s ICD)
                    if (GetPlayerCardStacks(s, atkPlayer.userID, "gun_2") > 0)
                    {
                        s.PlayerSplashIcd.TryGetValue(atkPlayer.userID, out float lastSplash);
                        if (rtNow - lastSplash >= config.Budget.GunSplashIcdSeconds)
                        {
                            s.PlayerSplashIcd[atkPlayer.userID] = rtNow;
                            Vector3 hitPt = victim.transform.position + Vector3.up * 0.9f;
                            Effect.server.Run(FxGasExplosion, hitPt);
                            float splashDmg = totalHitDmg * 0.55f + u.MaxHp * 0.015f;
                            DamageRaidersInRadius(s, victim.transform.position, 4.5f, splashDmg, DamageType.Explosion, "gun", atkPlayer);
                        }
                    }

                    // gun_4: Arc Lightning Barrel (every 3rd hit chains to 3 raiders + 40% slow, 0.20s ICD)
                    if (GetPlayerCardStacks(s, atkPlayer.userID, "gun_4") > 0)
                    {
                        s.PlayerHitCounter.TryGetValue(atkPlayer.userID, out int hc);
                        hc++;
                        s.PlayerHitCounter[atkPlayer.userID] = hc;
                        if (hc % 3 == 0)
                        {
                            s.PlayerChainIcd.TryGetValue(atkPlayer.userID, out float lastChain);
                            if (rtNow - lastChain >= config.Budget.ChainLightningIcdSeconds)
                            {
                                s.PlayerChainIcd[atkPlayer.userID] = rtNow;
                                TriggerChainLightning(s, u, totalHitDmg * 0.65f + u.MaxHp * 0.02f, "gun", atkPlayer, rtNow);
                            }
                        }
                    }
                }

                // Spawn Shield absorption
                if (u.ShieldHp > 0f)
                {
                    float total = info.damageTypes.Total();
                    if (total > 0f)
                    {
                        float absorb = Mathf.Min(u.ShieldHp, total);
                        u.ShieldHp -= absorb;
                        float keepRatio = Mathf.Clamp01((total - absorb) / total);
                        info.damageTypes.ScaleAll(keepRatio);
                    }
                }
                return null;
            }

            // B. Victim is a target base structure / turret / TC taking raider damage -> apply DR, TC Shield, Thorns, Fortress Resonance & Power Grid!
            if (TryResolveRaiderDamageSource(info, out RaidSession baseSession, out _) && baseSession != null && IsTargetBaseEntity(baseSession, victim))
            {
                bool isExplosive = info.damageTypes.Has(DamageType.Explosion) || info.damageTypes.Has(DamageType.Heat);

                // Turret armor (turret_3): -45% dmg
                if (victim is AutoTurret && GetBaseCardStacks(baseSession, "turret_3") > 0)
                {
                    info.damageTypes.ScaleAll(0.55f);
                }

                // Holdout Ordinance (wall_1): -25% blast dmg on base/turrets + TC wave shield
                int wall1 = GetBaseCardStacks(baseSession, "wall_1");
                if (wall1 > 0 && isExplosive)
                {
                    info.damageTypes.ScaleAll(Mathf.Pow(0.75f, wall1));
                }

                if (ReferenceEquals(victim, baseSession.TargetTc) && baseSession.TcShieldHp > 0f)
                {
                    float total = info.damageTypes.Total();
                    if (total > 0f)
                    {
                        float absorb = Mathf.Min(baseSession.TcShieldHp, total);
                        baseSession.TcShieldHp -= absorb;
                        info.damageTypes.ScaleAll(Mathf.Clamp01((total - absorb) / total));
                    }
                }

                // Thorns Shockwall (wall_3): blasts on base reflect 10m shockwave + interrupt breachers
                int wall3 = GetBaseCardStacks(baseSession, "wall_3");
                if (wall3 > 0 && isExplosive && rtNow - baseSession.LastThornsAt >= config.Budget.ThornsIcdSeconds)
                {
                    baseSession.LastThornsAt = rtNow;
                    Vector3 blastPt = victim.transform.position;
                    float dmgTotal = Mathf.Max(40f, info.damageTypes.Total());
                    Effect.server.Run(FxShock, blastPt + Vector3.up * 0.9f);
                    DamageRaidersInRadius(baseSession, blastPt, 10f, dmgTotal * (1.8f * wall3), DamageType.ElectricShock, "wall", victim, stunSec: 1.5f, breakBossShield: true);

                    // syn_wall_trap: Fortress Resonance instantly resets triggered mines/beartraps in 10m!
                    if (GetBaseCardStacks(baseSession, "syn_wall_trap") > 0)
                    {
                        ResetNearbyRegenMines(baseSession, blastPt, 10f);
                    }
                    // syn_wall_turret: Peace Power Grid refills +5 bullets to all online turrets!
                    if (GetBaseCardStacks(baseSession, "syn_wall_turret") > 0)
                    {
                        RefillAllBaseTurretAmmo(baseSession, 5);
                    }
                }
            }

            return null;
        }

        private void TriggerChainLightning(RaidSession s, RaiderUnit primary, float arcDmg, string sourceKey, BaseEntity attacker, float rtNow)
        {
            if (primary?.Npc == null || primary.Npc.IsDestroyed) return;
            Vector3 origin = primary.Npc.transform.position;
            primary.SlowedUntil = Mathf.Max(primary.SlowedUntil, rtNow + 3.0f);
            Effect.server.Run(FxShock, origin + Vector3.up * 1.1f);

            int jumps = 0;
            foreach (RaiderUnit other in new List<RaiderUnit>(s.AliveRaiders.Values))
            {
                if (jumps >= 3) break;
                if (other.NetId == primary.NetId || other.Npc == null || other.Npc.IsDestroyed || other.Npc.IsDead()) continue;
                if ((other.Npc.transform.position - origin).sqrMagnitude > 144f) continue; // 12m jump radius

                jumps++;
                other.SlowedUntil = Mathf.Max(other.SlowedUntil, rtNow + 3.0f);
                Effect.server.Run(FxShock, other.Npc.transform.position + Vector3.up * 1.1f);
                ApplySyntheticRaiderDamage(s, other, arcDmg, DamageType.ElectricShock, sourceKey, attacker);
            }
        }

        private void OnWeaponReload(BaseProjectile weapon, BasePlayer player)
        {
            if (activeSessions.Count == 0 || player == null || player.IsNpc) return;
            RaidSession s = FindActiveSessionForDefender(player.userID);
            if (s == null || s.Phase != RaidPhase.Active) return;

            float rtNow = Time.realtimeSinceStartup;
            s.PlayerReloadCd.TryGetValue(player.userID, out float lastCd);
            if (rtNow - lastCd < Mathf.Max(2f, config.Budget.ReloadEmpCooldownSeconds)) return;

            bool hasEmp = GetPlayerCardStacks(s, player.userID, "gun_3") > 0;
            bool hasRocketTide = GetBaseCardStacks(s, "syn_turret_gun") > 0;
            if (!hasEmp && !hasRocketTide) return;

            s.PlayerReloadCd[player.userID] = rtNow;

            if (hasEmp)
            {
                Vector3 pPos = player.transform.position;
                Effect.server.Run(FxShock, pPos + Vector3.up * 1.0f);
                DamageRaidersInRadius(s, pPos, 14f, ComputeRaiderHp(s, s.CurrentWave) * 0.25f + 50f, DamageType.ElectricShock, "gun", player, stunSec: 2.5f, breakBossShield: true);
                RepairLowestBaseTargets(s, maxTargets: 4, healRatio: 0.06f, nearPos: pPos, nearRadius: 14f);
            }

            if (hasRocketTide && s.AliveRaiders.Count > 0)
            {
                // Staggered free rocket salvo from online turrets (respects MaxLiveRockets <= 10!)
                int queued = 0;
                for (int i = 0; i < s.Defense.Turrets.Count && queued < 6; i++)
                {
                    AutoTurret t = s.Defense.Turrets[i];
                    if (t == null || t.IsDestroyed || !t.IsOnline()) continue;
                    Vector3 muzzle = t.muzzlePos != null ? t.muzzlePos.position : (t.transform.position + Vector3.up * 0.9f);
                    RaiderUnit target = FindBestRaiderForSummon(s, muzzle, preferRocketeers: false);
                    if (target?.Npc == null || target.Npc.IsDestroyed) continue;
                    QueueRocket(s, isFriendly: true, muzzle, target.Npc.transform.position + Vector3.up * 0.7f, 44f, 1.3f, t);
                    queued++;
                }
            }
        }

        private void OnStructureRepair(BaseCombatEntity entity, BasePlayer player)
        {
            if (activeSessions.Count == 0 || entity == null || player == null || player.IsNpc) return;
            RaidSession s = FindActiveSessionForDefender(player.userID);
            if (s == null || s.Phase != RaidPhase.Active) return;
            if (GetBaseCardStacks(s, "syn_wall_gun") <= 0) return;
            if (!IsTargetBaseEntity(s, entity)) return;

            float rtNow = Time.realtimeSinceStartup;
            s.PlayerHammerCd.TryGetValue(player.userID, out float lastCd);
            if (rtNow - lastCd < Mathf.Max(0.8f, config.Budget.HammerShockCooldownSeconds)) return;
            s.PlayerHammerCd[player.userID] = rtNow;

            Vector3 pos = entity.transform.position;
            Effect.server.Run(FxExplosion, pos + Vector3.up * 0.8f);
            float dmg = ComputeRaiderHp(s, s.CurrentWave) * 0.45f + 120f;
            DamageRaidersInRadius(s, pos, 8.5f, dmg, DamageType.Blunt, "wall", player, stunSec: 2.0f, breakBossShield: true);
        }

        private object OnStructureUpgrade(BuildingBlock block, BasePlayer player, BuildingGrade.Enum grade, ulong skin)
        {
            if (!config.BlockUpgradeDuringCombat || activeSessions.Count == 0 || block == null) return null;
            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.Phase == RaidPhase.Countdown) continue;
                if (IsTargetBaseEntity(s, block))
                {
                    if (player != null && player.IsConnected) player.ChatMessage(Msg(player, "BlockUpgradeCombat"));
                    return false;
                }
            }
            return null;
        }

        private bool TryResolveDefenseSource(HitInfo info, out RaidSession defSrc)
        {
            defSrc = null;
            BaseEntity src = info.Initiator ?? info.WeaponPrefab;
            if (src?.net == null) return false;
            ulong id = src.net.ID.Value;
            if (tempMineToSession.TryGetValue(id, out defSrc)) return true;

            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.Defense.DefenseEntityIds.Contains(id))
                {
                    defSrc = s;
                    return true;
                }
                if (src is FireBall fb && fb.creatorEntity?.net != null && s.Defense.DefenseEntityIds.Contains(fb.creatorEntity.net.ID.Value))
                {
                    defSrc = s;
                    return true;
                }
            }
            return false;
        }

        private bool TryResolveRaiderDamageSource(HitInfo info, out RaidSession activeSrc, out GraceSession graceSrc)
        {
            activeSrc = null;
            graceSrc = null;

            if (detonatingFrame == Time.frameCount && !detonatingIsFriendlyRocket && (detonatingSession != null || detonatingGrace != null))
            {
                activeSrc = detonatingSession;
                graceSrc = detonatingGrace;
                return true;
            }

            if (TryMatchEntityToSession(info.Initiator, out activeSrc, out graceSrc)) return true;
            if (TryMatchEntityToSession(info.WeaponPrefab, out activeSrc, out graceSrc)) return true;
            if (info.Initiator != null && TryMatchEntityToSession(info.Initiator.creatorEntity, out activeSrc, out graceSrc)) return true;
            return false;
        }

        private bool TryMatchEntityToSession(BaseEntity ent, out RaidSession activeSrc, out GraceSession graceSrc)
        {
            activeSrc = null;
            graceSrc = null;
            if (ent?.net == null) return false;
            ulong id = ent.net.ID.Value;

            if (raiderToSession.TryGetValue(id, out activeSrc)) return true;
            if (heliToSession.TryGetValue(id, out activeSrc)) return true;
            if (explosiveToSession.TryGetValue(id, out activeSrc) && !friendlyRocketIds.Contains(id)) return true;

            for (int i = 0; i < graceSessions.Count; i++)
            {
                GraceSession g = graceSessions[i];
                if (g.AllRaiderIds.Contains(id) || (g.ExplosiveIds.Contains(id) && !friendlyRocketIds.Contains(id)))
                {
                    graceSrc = g;
                    return true;
                }
            }
            return false;
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (activeSessions.Count == 0 || entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            float rtNow = Time.realtimeSinceStartup;

            // 1. Raider death
            if (raiderToSession.TryGetValue(id, out RaidSession s))
            {
                s.AliveRaiders.TryGetValue(id, out RaiderUnit deadUnit);
                s.AliveRaiders.Remove(id);
                s.WaveKilledCount++;

                // Strip belt so rocket launchers & C4 never drop free
                if (entity is ScientistNPC deadNpc && deadNpc.inventory?.containerBelt?.itemList != null)
                {
                    for (int i = deadNpc.inventory.containerBelt.itemList.Count - 1; i >= 0; i--)
                    {
                        deadNpc.inventory.containerBelt.itemList[i]?.Remove();
                    }
                    ItemManager.DoRemoves();
                }

                Vector3 deathPos = entity.transform.position;

                // Twin boss enrage when one twin falls
                if (deadUnit != null && (deadUnit.Role == RaiderRole.BossTwinBreacher || deadUnit.Role == RaiderRole.BossTwinSniper))
                {
                    foreach (RaiderUnit other in s.AliveRaiders.Values)
                    {
                        if (other.Role == RaiderRole.BossTwinBreacher || other.Role == RaiderRole.BossTwinSniper) other.BossEnraged = true;
                    }
                }

                // Kill-triggered roguelike cards
                BasePlayer killer = info?.InitiatorPlayer;
                if (killer != null && !killer.IsNpc && GetPlayerCardStacks(s, killer.userID, "gun_1") > 0)
                {
                    killer.Heal(killer.MaxHealth() * 0.05f);
                }

                if (GetBaseCardStacks(s, "turret_3") > 0)
                {
                    HealLowestTurret(s, 0.15f);
                }
                if (info?.Initiator is AutoTurret && GetBaseCardStacks(s, "syn_wall_turret") > 0)
                {
                    RepairLowestBaseTargets(s, maxTargets: 2, healRatio: 0.04f);
                }

                // trap_4: burning deaths explode in a gas canister splash!
                if (deadUnit != null && rtNow < deadUnit.BurningUntil && GetBaseCardStacks(s, "trap_4") > 0)
                {
                    Effect.server.Run(FxGasExplosion, deathPos + Vector3.up * 0.7f);
                    DamageRaidersInRadius(s, deathPos, 5.0f, deadUnit.MaxHp * 0.22f + 60f, DamageType.Explosion, "trap", null);
                }

                // summon_2: every 3 kills spawns +1 broiler (or buffs living summons if capped)
                if (GetBaseCardStacks(s, "summon_2") > 0)
                {
                    s.KillChickenCounter++;
                    if (s.KillChickenCounter >= 3)
                    {
                        s.KillChickenCounter = 0;
                        if (s.AliveSummons.Count < Mathf.Clamp(config.Budget.MaxAliveSummons, 4, 12))
                        {
                            SpawnFriendlySummon(s, SummonKind.Broiler, PickSummonSpawnPoint(s), rtNow);
                            TryFuseChickenKing(s, rtNow);
                        }
                        else
                        {
                            foreach (SummonUnit su in s.AliveSummons.Values)
                            {
                                if (su.Entity != null && !su.Entity.IsDestroyed)
                                {
                                    su.Entity.SetHealth(su.Entity.MaxHealth());
                                    su.Damage *= 1.05f;
                                }
                            }
                        }
                    }
                }

                // Enemy Affix: Scapegoat Bomb — short 2.5s deadman blast on breacher death (zero extra physics entity!)
                if (deadUnit != null && !deadUnit.IsBoss && deadUnit.Role == RaiderRole.Breacher && HasAffix(s, EnemyAffix.ScapegoatBomb))
                {
                    Effect.server.Run(FxFire, deathPos + Vector3.up * 0.5f);
                    timer.Once(2.5f, () =>
                    {
                        if (unloading || !activeSessions.ContainsKey(s.Id)) return;
                        Effect.server.Run(FxGasExplosion, deathPos + Vector3.up * 0.6f);
                        int hits = Physics.OverlapSphereNonAlloc(deathPos, 4.0f, overlapBuffer, layerMaskStructure, QueryTriggerInteraction.Ignore);
                        for (int i = 0; i < hits; i++)
                        {
                            BaseCombatEntity bce = overlapBuffer[i]?.ToBaseEntity() as BaseCombatEntity;
                            if (bce != null && !bce.IsDestroyed && IsTargetBaseEntity(s, bce))
                            {
                                bce.Hurt(70f * s.Tier.ExplosiveDamageScale, DamageType.Explosion, null, false);
                            }
                        }
                    });
                }
                return;
            }

            // 2. Friendly summon death -> Spicy Hot Wings burst
            if (summonToSession.TryGetValue(id, out RaidSession sumSess))
            {
                sumSess.AliveSummons.Remove(id);
                summonToSession.Remove(id);
                if (GetBaseCardStacks(sumSess, "syn_trap_summon") > 0)
                {
                    Vector3 pos = entity.transform.position;
                    Effect.server.Run(FxGasExplosion, pos + Vector3.up * 0.5f);
                    DamageRaidersInRadius(sumSess, pos, 5.5f, ComputeRaiderHp(sumSess, sumSess.CurrentWave) * 0.25f + 80f, DamageType.Heat, "summon", null);
                }
                return;
            }

            // 3. Native Landmine detonation -> schedule trap_2 PDD 8s auto-regen if not already removed by fallback loop
            if (entity is Landmine deadMine)
            {
                foreach (RaidSession ms in activeSessions.Values)
                {
                    if (ms.Phase == RaidPhase.Countdown || GetBaseCardStacks(ms, "trap_2") <= 0) continue;
                    bool tracked = ms.Defense.Landmines.Remove(deadMine) || ms.Defense.TempPddMines.Remove(deadMine);
                    if (!tracked) continue;
                    ms.Defense.PendingMineRegens.Add(new PendingMineRegen
                    {
                        IsBearTrap = false,
                        Pos = deadMine.transform.position,
                        Rot = deadMine.transform.rotation,
                        ReadyAt = rtNow + Mathf.Max(3f, config.Roguelike.MineRegenSeconds)
                    });
                    break;
                }
                return;
            }

            // 4. Target base block/door destroyed -> Breach Penalty (wall_4)
            if (entity is BuildingBlock || entity is Door)
            {
                foreach (RaidSession bs in activeSessions.Values)
                {
                    if (bs.Phase != RaidPhase.Active || GetBaseCardStacks(bs, "wall_4") <= 0) continue;
                    if (!IsTargetBaseEntity(bs, entity)) continue;

                    Vector3 pos = entity.transform.position;
                    Effect.server.Run(FxExplosion, pos + Vector3.up * 1.0f);
                    DamageRaidersInRadius(bs, pos, 16f, ComputeRaiderHp(bs, bs.CurrentWave) * 0.35f + 150f, DamageType.Explosion, "wall", null, stunSec: 3.0f, breakBossShield: true);
                    bs.FuryBuffUntil = Mathf.Max(bs.FuryBuffUntil, rtNow + 6.0f);
                    RefillAllDefenderMagazines(bs);
                    break;
                }
            }
        }

        private static void RefillAllDefenderMagazines(RaidSession s)
        {
            foreach (ulong uid in s.DefenderIds)
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected || p.IsNpc) continue;
                BaseProjectile gun = p.GetHeldEntity() as BaseProjectile;
                if (gun?.primaryMagazine == null) continue;
                gun.primaryMagazine.contents = gun.primaryMagazine.capacity;
                gun.SendNetworkUpdate();
            }
        }

        private void OnCorpsePopulate(BaseEntity entity, LootableCorpse corpse)
        {
            if (activeSessions.Count == 0 && graceSessions.Count == 0) return;
            if (entity?.net == null || corpse == null) return;
            ulong id = entity.net.ID.Value;

            RaidSession ownerSession = null;
            bool isOurRaider = raiderToSession.TryGetValue(id, out ownerSession);
            if (!isOurRaider)
            {
                for (int i = 0; i < graceSessions.Count; i++)
                {
                    if (graceSessions[i].AllRaiderIds.Contains(id)) { isOurRaider = true; break; }
                }
            }
            if (!isOurRaider) return;

            if (corpse is NPCPlayerCorpse npcCorpse && npcCorpse.containers != null)
            {
                for (int c = 1; c < npcCorpse.containers.Length; c++)
                {
                    npcCorpse.containers[c]?.Clear();
                }
                ItemManager.DoRemoves();
            }

            float convertSec = Mathf.Clamp(config.Budget.CorpseToBagSeconds, 4f, 60f);
            corpse.ResetRemovalTime(convertSec + 5f);

            if (ownerSession != null && corpse.net != null)
            {
                ownerSession.TrackedCorpses.Add(new TrackedCorpse
                {
                    NetId = corpse.net.ID.Value,
                    Corpse = corpse,
                    Pos = corpse.transform.position,
                    ConvertAt = Time.realtimeSinceStartup + convertSec
                });
            }
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            friendlyRocketIds.Remove(id);
            tempMineToSession.Remove(id);

            if (rewardCrates.TryGetValue(id, out RewardCrateRecord rec))
            {
                if (!string.IsNullOrEmpty(rec.MarkerId)) EventCore?.Call("RemoveMarker", rec.MarkerId);
                rewardCrates.Remove(id);
                CleanupOrphanMarkersIfIdle();
            }

            if (globalLootBags.TryGetValue(id, out LootBagRecord bagRec))
            {
                globalLootBags.Remove(id);
                if (!string.IsNullOrEmpty(bagRec.SessionId) && activeSessions.TryGetValue(bagRec.SessionId, out RaidSession bs))
                {
                    bs.LootBags.Remove(bagRec);
                }
            }

            if (activeSessions.Count == 0) return;

            if (raiderToSession.TryGetValue(id, out RaidSession s))
            {
                s.AliveRaiders.Remove(id);
            }
            if (summonToSession.TryGetValue(id, out RaidSession sumSess))
            {
                sumSess.AliveSummons.Remove(id);
                summonToSession.Remove(id);
            }
            if (heliToSession.TryGetValue(id, out RaidSession hs))
            {
                heliToSession.Remove(id);
                if (hs.EscortHeli != null && hs.EscortHeli.NetId == id) hs.EscortHeli = null;
            }
        }

        private void OnEntitySpawned(FireBall fireBall)
        {
            if (activeSessions.Count == 0 || fireBall == null || fireBall.IsDestroyed) return;
            Vector3 pos = fireBall.transform.position;
            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.Phase == RaidPhase.Countdown) continue;
                if (FlatDistance(pos, s.BaseCenter) > s.BaseRadius + 30f) continue;

                // Enforce FireBall <= 6 per session budget!
                if (s.ActiveFireBallCount >= Mathf.Clamp(config.Budget.MaxActiveFireBalls, 2, 10))
                {
                    NextTick(() =>
                    {
                        if (fireBall != null && !fireBall.IsDestroyed) fireBall.Kill();
                    });
                    return;
                }

                s.ActiveFireBallCount++;
                fireBall.lifeTimeMin = 4f;
                fireBall.lifeTimeMax = 4f;
                fireBall.canMerge = false;
                timer.Once(4.2f, () =>
                {
                    if (s.ActiveFireBallCount > 0) s.ActiveFireBallCount--;
                });
                return;
            }
        }

        private void OnEntitySpawned(DroppedItemContainer bag)
        {
            if (bag == null || bag.IsDestroyed) return;
            if (activeSessions.Count == 0 && graceSessions.Count == 0) return;
            if (bag.net != null && globalLootBags.ContainsKey(bag.net.ID.Value)) return;

            // Player's blown-up chest bags stay separate & protected by EventCore (never mixed with NPC loot bags!)
            Vector3 pos = bag.transform.position;
            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.Phase == RaidPhase.Countdown) continue;
                if (FlatDistance(pos, s.BaseCenter) <= s.BaseRadius + 14f)
                {
                    ProtectSpilledBag(bag, s.DefenderIds, s.OwnerId, s.Id);
                    return;
                }
            }

            for (int i = 0; i < graceSessions.Count; i++)
            {
                GraceSession g = graceSessions[i];
                if (FlatDistance(pos, g.BaseCenter) <= g.BaseRadius + 14f)
                {
                    ProtectSpilledBag(bag, g.DefenderIds, g.OwnerId, "grace");
                    return;
                }
            }
        }

        private void ProtectSpilledBag(DroppedItemContainer bag, HashSet<ulong> defenders, ulong ownerId, string sourceId)
        {
            float dur = Mathf.Max(600f, config.SpilledLootProtectSeconds);
            bag.ResetRemovalTime(dur);
            EventCore?.Call("ProtectLoot", bag, defenders, dur, EventTag, sourceId, ownerId, false);
        }

        private object ShouldBLPopulate_Container(ulong id)
        {
            return rewardCrates.ContainsKey(id) ? (object)false : null;
        }

        private object CanBuild(Planner planner, Construction prefab, Construction.Target target)
        {
            if (!config.BlockBuildDuringCombat || activeSessions.Count == 0 || planner == null || prefab == null) return null;
            string fullName = prefab.fullName ?? string.Empty;
            bool isStructural = fullName.IndexOf("/building/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                fullName.IndexOf("wall.external", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isStructural) return null;

            Vector3 pos = target.position;
            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.Phase == RaidPhase.Countdown) continue;
                if (FlatDistance(pos, s.BaseCenter) <= s.BaseRadius + 16f)
                {
                    BasePlayer p = planner.GetOwnerPlayer();
                    if (p != null && p.IsConnected) p.ChatMessage(Msg(p, "BlockBuildCombat"));
                    return false;
                }
            }
            return null;
        }

        private object canRemove(BasePlayer player, BaseEntity entity)
        {
            if (!config.BlockRemoverDuringCombat || activeSessions.Count == 0 || entity == null) return null;
            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.Phase == RaidPhase.Countdown) continue;
                if (IsTargetBaseEntity(s, entity)) return Msg(player, "BlockRemoveCombat");
            }
            return null;
        }

        #endregion

        #region Roguelike Card Offers, Reroll, Skip Repair & Boss Extract/Greed

        private void OpenOpeningSpecializationForDefenders(RaidSession s)
        {
            string[] specCards = { "turret_1", "gun_1", "trap_1", "wall_1", "summon_1" };
            foreach (ulong uid in s.DefenderIds)
            {
                var offer = new PlayerCardOffer { IsOpeningSpec = true };
                offer.CardIds.AddRange(specCards);
                s.PendingOffers[uid] = offer;

                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected && !p.IsNpc)
                {
                    RenderOpeningSpecModal(s, p);
                }
            }
        }

        private void OpenWaveCardOffers(RaidSession s, bool isBossBonus)
        {
            s.PendingOffers.Clear();
            foreach (ulong uid in s.DefenderIds)
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected || p.IsNpc) continue;

                var offer = new PlayerCardOffer { IsBossBonus = isBossBonus };
                PopulateCardChoices(s, uid, offer, isBossBonus);
                if (offer.CardIds.Count > 0)
                {
                    s.PendingOffers[uid] = offer;
                    RenderCardOfferModal(s, p, offer);
                }
            }
        }

        private void PopulateCardChoices(RaidSession s, ulong playerId, PlayerCardOffer offer, bool prioritizeSynergy)
        {
            offer.CardIds.Clear();
            var eligible = new List<CardDefinition>();
            var weights = new List<int>();
            int baseCap = Math.Max(1, config.Roguelike.MaxStackPerBaseCard);
            int onlineTurrets = CountOnlineTurrets(s);

            foreach (CardDefinition c in cardsById.Values)
            {
                if (!IsCardEligibleForPlayer(s, playerId, c, baseCap)) continue;
                int w = 20;

                if (c.Branch == CardBranch.Synergy)
                {
                    w = prioritizeSynergy ? 95 : 42;
                }
                else
                {
                    if (s.PreferredBranch.HasValue && c.Branch == s.PreferredBranch.Value) w += 26;
                    if (c.TierRank >= 2) w += 12;
                    if (prioritizeSynergy && c.Rarity >= CardRarity.Epic) w += 28;
                    if (c.Branch == CardBranch.Turret && onlineTurrets == 0 && s.PreferredBranch != CardBranch.Turret) w = 5;
                }

                eligible.Add(c);
                weights.Add(w);
            }

            // Pick up to 3 distinct cards via weighted sampling
            for (int pick = 0; pick < 3 && eligible.Count > 0; pick++)
            {
                int totalW = 0;
                for (int i = 0; i < weights.Count; i++) totalW += weights[i];
                int roll = UnityEngine.Random.Range(0, Math.Max(1, totalW));
                int acc = 0;
                int chosen = 0;
                for (int i = 0; i < weights.Count; i++)
                {
                    acc += weights[i];
                    if (roll < acc) { chosen = i; break; }
                }

                offer.CardIds.Add(eligible[chosen].Id);
                eligible.RemoveAt(chosen);
                weights.RemoveAt(chosen);
            }
        }

        private bool IsCardEligibleForPlayer(RaidSession s, ulong playerId, CardDefinition c, int baseCap)
        {
            if (c.IsPersonal)
            {
                int cur = GetPlayerCardStacks(s, playerId, c.Id);
                if (cur >= 2) return false;
                if (!string.IsNullOrEmpty(c.PrereqA) && GetPlayerCardStacks(s, playerId, c.PrereqA) <= 0) return false;
                return true;
            }

            if (c.Branch == CardBranch.Synergy)
            {
                if (GetBaseCardStacks(s, c.Id) > 0) return false;
                bool hasA = string.IsNullOrEmpty(c.PrereqA) || HasCardInSessionOrPlayer(s, playerId, c.PrereqA);
                bool hasB = string.IsNullOrEmpty(c.PrereqB) || HasCardInSessionOrPlayer(s, playerId, c.PrereqB);
                return hasA && hasB;
            }

            int curBase = GetBaseCardStacks(s, c.Id);
            int maxStack = c.TierRank >= 4 ? 1 : baseCap;
            if (curBase >= maxStack) return false;
            if (!string.IsNullOrEmpty(c.PrereqA) && GetBaseCardStacks(s, c.PrereqA) <= 0) return false;
            return true;
        }

        private bool HasCardInSessionOrPlayer(RaidSession s, ulong playerId, string cardId)
        {
            if (GetBaseCardStacks(s, cardId) > 0) return true;
            if (GetPlayerCardStacks(s, playerId, cardId) > 0) return true;
            return AnyDefenderHasPersonalCard(s, cardId);
        }

        private void GrantCardToSession(RaidSession s, BasePlayer player, string cardId, bool payKfcV50)
        {
            if (s == null || player == null || !cardsById.TryGetValue(cardId, out CardDefinition card)) return;

            if (card.IsPersonal)
            {
                if (!s.PersonalCards.TryGetValue(player.userID, out Dictionary<string, int> map))
                {
                    map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    s.PersonalCards[player.userID] = map;
                }
                map.TryGetValue(card.Id, out int cur);
                map[card.Id] = cur + 1;
            }
            else
            {
                s.BaseCards.TryGetValue(card.Id, out int cur);
                s.BaseCards[card.Id] = cur + 1;
            }

            // Immediate side-effects when picking certain cards
            if (card.Id == "summon_1")
            {
                if (payKfcV50 && !s.KfcFrenziedBucket)
                {
                    double cost = Math.Max(0.0, config.Roguelike.KfcV50CostCoins);
                    if (cost <= 0.0 || TryWithdrawCoins(player.userID, cost))
                    {
                        s.KfcFrenziedBucket = true;
                        BroadcastLocalized("KfcV50Broadcast", _ => new object[] { player.displayName });
                    }
                }
                if (s.Phase != RaidPhase.Countdown) EnsureSummonsForWave(s, Time.realtimeSinceStartup);
            }
            else if (card.Id == "summon_2" || card.Id == "summon_3" || card.Id == "summon_4")
            {
                if (s.Phase != RaidPhase.Countdown) EnsureSummonsForWave(s, Time.realtimeSinceStartup);
            }
            else if (card.Id == "trap_2" && s.Phase != RaidPhase.Countdown)
            {
                EnsureTempPddMines(s);
            }
            else if (card.Id == "wall_1" && s.TargetTc != null && !s.TargetTc.IsDestroyed)
            {
                s.TcShieldHp += s.TargetTc.MaxHealth() * 0.30f;
            }
        }

        private void AutoResolvePendingOffers(RaidSession s)
        {
            if (s.PendingOffers.Count == 0) return;
            foreach (KeyValuePair<ulong, PlayerCardOffer> kv in new List<KeyValuePair<ulong, PlayerCardOffer>>(s.PendingOffers))
            {
                PlayerCardOffer offer = kv.Value;
                BasePlayer p = BasePlayer.FindByID(kv.Key);
                if (offer.CardIds.Count > 0 && p != null)
                {
                    string pickId = offer.IsOpeningSpec ? "gun_1" : offer.CardIds[UnityEngine.Random.Range(0, offer.CardIds.Count)];
                    if (offer.IsOpeningSpec && !s.PreferredBranch.HasValue) s.PreferredBranch = CardBranch.Gun;
                    GrantCardToSession(s, p, pickId, payKfcV50: false);
                }
                if (p != null && p.IsConnected) DestroyModal(p);
            }
            s.PendingOffers.Clear();
        }

        private void OpenBossDecisionModal(RaidSession s)
        {
            BasePlayer owner = BasePlayer.FindByID(s.OwnerId);
            if (owner != null && owner.IsConnected && !owner.IsNpc)
            {
                RenderBossDecisionModal(s, owner);
            }
            else
            {
                // Fallback to any connected defender if owner disconnected
                foreach (ulong uid in s.DefenderIds)
                {
                    BasePlayer p = BasePlayer.FindByID(uid);
                    if (p != null && p.IsConnected && !p.IsNpc)
                    {
                        RenderBossDecisionModal(s, p);
                        break;
                    }
                }
            }
        }

        private void ResolveBossExtract(RaidSession s)
        {
            if (s == null || !activeSessions.ContainsKey(s.Id)) return;
            ClearModalForSession(s);
            bool isGrand = s.CurrentWave >= 20;
            EndSessionVictory(s, s.CurrentWave, isGrandClear: isGrand);
        }

        private void ResolveBossGreed(RaidSession s)
        {
            if (s == null || !activeSessions.ContainsKey(s.Id)) return;
            ClearModalForSession(s);
            BroadcastLocalized("BossContinueGreed", _ => new object[] { s.OwnerName, s.CurrentWave });

            // Reward surviving the Boss with a Synergy/Legendary-boosted breather card pick before next 5 waves!
            float rtNow = Time.realtimeSinceStartup;
            s.Phase = RaidPhase.WaveBreather;
            float breather = Mathf.Clamp(config.WaveBreatherSeconds + 2f, 8f, 22f);
            s.NextWaveAt = rtNow + breather;
            OpenWaveCardOffers(s, isBossBonus: true);
            UpdateHudForSession(s);
        }

        private float GetGreedMultiplierForWave(int clearedWave)
        {
            RoguelikeConfig r = config.Roguelike;
            if (clearedWave < 5) return 0.25f;
            if (clearedWave < 10) return r.GreedMultWave5;
            if (clearedWave < 15) return r.GreedMultWave10;
            if (clearedWave < 20) return r.GreedMultWave15;
            if (clearedWave == 20) return r.GreedMultWave20;
            int extraStages = (clearedWave - 20) / 5;
            return r.GreedMultWave20 + extraStages * r.GreedMultEndlessPer5;
        }

        private bool TryWithdrawCoins(ulong steamId, double amount)
        {
            if (amount <= 0.0) return true;
            if (Economics == null || !Economics.IsLoaded) return false;
            object balObj = Economics.Call("Balance", steamId);
            double bal = balObj is double d ? d : 0.0;
            if (bal < amount) return false;
            object res = Economics.Call("Withdraw", steamId, amount);
            return res is bool b && b;
        }

        #endregion

        #region Win, Loss, Cancellation, Cleanup & Reward Crate

        private void CancelCountdownSession(RaidSession s, bool refund)
        {
            if (s == null || !activeSessions.ContainsKey(s.Id)) return;

            CleanupSessionEntities(s, destroyLootBags: true);
            RemoveSessionIndexes(s, addGrace: false);
            CleanupOrphanMarkersIfIdle();
            ClearHudForSession(s);
            ClearModalForSession(s);

            if (refund)
            {
                BasePlayer owner = BasePlayer.FindByID(s.OwnerId);
                if (owner != null && owner.IsConnected)
                {
                    GiveFlareToPlayer(owner, s.Tier, 1, allowDrop: true);
                    owner.ChatMessage(Msg(owner, "Cancelled", FlareDisplayName(s.Tier, ResolveLang(owner))));
                }
                else
                {
                    QueueOfflineRefund(s.OwnerId, s.Tier.Key);
                    SaveDataStore();
                }
            }
        }

        private void EndSessionVictory(RaidSession s, int clearedWave, bool isGrandClear)
        {
            if (s == null || !activeSessions.ContainsKey(s.Id)) return;

            RecordEndlessScore(s.OwnerId, s.OwnerName, s.Tier.Key, clearedWave);

            // Convert any lingering corpses immediately into aggregated bags before closing session
            TickTrackedCorpses(s, float.MaxValue);

            CleanupSessionEntities(s, destroyLootBags: false);
            RemoveSessionIndexes(s, addGrace: true);
            CleanupOrphanMarkersIfIdle();
            ClearHudForSession(s);
            ClearModalForSession(s);

            float mult = GetGreedMultiplierForWave(clearedWave);
            double payoutCoins = Math.Round(s.Tier.BaseCatCoins * mult);
            double payoutXp = Math.Round(s.Tier.BaseXp * Mathf.Max(0.5f, mult));

            Vector3 cratePos = FindRewardCratePosition(s);
            HackableLockedCrate crate = SpawnUnlockedRewardCrate(s, cratePos);
            if (crate != null)
            {
                PopulateRewardCrate(s, crate, clearedWave, mult);
            }

            foreach (ulong uid in s.DefenderIds)
            {
                if (payoutCoins > 0) Economics?.Call("Deposit", uid, payoutCoins);
                if (payoutXp > 0) CatExperience?.Call("AddXp", uid, payoutXp, "raidme." + s.Tier.Key);
            }

            NotifyDefenders(s, "VictoryDefender", _ => new object[]
            {
                clearedWave,
                Mathf.RoundToInt((float)payoutCoins),
                Mathf.RoundToInt((float)payoutXp)
            });

            string bKey = isGrandClear ? "BroadcastGrandVictory" : "BroadcastVictory";
            BroadcastLocalized(bKey, l => new object[] { s.OwnerName, TierDisplayName(s.Tier, l), clearedWave });
            Puts($"RaidMe v2 VICTORY: {s.Id} tier={s.Tier.Key} wave={clearedWave} mult={mult:0.00} coins={payoutCoins} owner={s.OwnerName}({s.OwnerId})");
            SaveDataStore();
        }

        private void EndSessionLoss(RaidSession s, string defenderMsgKey, string reasonKey)
        {
            if (s == null || !activeSessions.ContainsKey(s.Id)) return;

            int completedWaves = Math.Max(0, s.CurrentWave - 1);
            if (completedWaves > 0) RecordEndlessScore(s.OwnerId, s.OwnerName, s.Tier.Key, completedWaves);

            CleanupSessionEntities(s, destroyLootBags: false);
            RemoveSessionIndexes(s, addGrace: true);
            CleanupOrphanMarkersIfIdle();
            ClearHudForSession(s);
            ClearModalForSession(s);

            // Preserve partial cross-wipe XP for waves already cleared even on a greedy loss!
            if (completedWaves > 0 && s.Tier.BaseXp > 0)
            {
                double partialXp = Math.Round(s.Tier.BaseXp * Mathf.Clamp(completedWaves / 15f, 0.15f, 1.0f));
                foreach (ulong uid in s.DefenderIds)
                {
                    CatExperience?.Call("AddXp", uid, partialXp, "raidme." + s.Tier.Key + ".xp");
                }
            }

            NotifyDefenders(s, defenderMsgKey);
            BroadcastLocalized("BroadcastLoss", l => new object[]
            {
                s.OwnerName,
                TierDisplayName(s.Tier, l),
                MsgForLang(l, reasonKey),
                Math.Max(1, s.CurrentWave)
            });
            Puts($"RaidMe v2 LOSS: {s.Id} tier={s.Tier.Key} wave={s.CurrentWave} owner={s.OwnerName}({s.OwnerId}) reason={reasonKey}");
            SaveDataStore();
        }

        private void CleanupOrphanMarkersIfIdle()
        {
            if (activeSessions.Count == 0 && rewardCrates.Count == 0)
            {
                EventCore?.Call("RemoveMarkersByEvent", EventTag);
            }
        }

        private void CleanupSessionEntities(RaidSession s, bool destroyLootBags)
        {
            if (!string.IsNullOrEmpty(s.MarkerId))
            {
                EventCore?.Call("RemoveMarker", s.MarkerId);
                s.MarkerId = null;
            }

            // Always restore NPCBarricadeTriggerBox, TeslaCoil self-dmg & remove temp PDD mines!
            RestoreBaseFortifications(s);
            CleanupEscortHeli(s);
            s.RocketQueue.Clear();

            foreach (RaiderUnit u in new List<RaiderUnit>(s.AliveRaiders.Values))
            {
                if (u.Npc != null && !u.Npc.IsDestroyed)
                {
                    EventCore?.Call("UnregisterEntity", u.Npc);
                    u.Npc.Kill();
                }
            }
            s.AliveRaiders.Clear();

            foreach (SummonUnit su in new List<SummonUnit>(s.AliveSummons.Values))
            {
                summonToSession.Remove(su.NetId);
                if (su.Entity != null && !su.Entity.IsDestroyed)
                {
                    EventCore?.Call("UnregisterEntity", su.Entity);
                    su.Entity.Kill();
                }
            }
            s.AliveSummons.Clear();

            for (int i = 0; i < s.LiveExplosives.Count; i++)
            {
                TimedExplosive exp = s.LiveExplosives[i];
                if (exp != null && !exp.IsDestroyed)
                {
                    exp.CancelInvoke();
                    exp.Kill();
                }
            }
            s.LiveExplosives.Clear();

            if (destroyLootBags)
            {
                for (int i = 0; i < s.TrackedCorpses.Count; i++)
                {
                    LootableCorpse c = s.TrackedCorpses[i].Corpse;
                    if (c != null && !c.IsDestroyed) c.Kill();
                }
                s.TrackedCorpses.Clear();

                for (int i = 0; i < s.LootBags.Count; i++)
                {
                    LootBagRecord rec = s.LootBags[i];
                    globalLootBags.Remove(rec.NetId);
                    if (rec.Bag != null && !rec.Bag.IsDestroyed) rec.Bag.Kill();
                }
                s.LootBags.Clear();
            }
            else
            {
                // Detach session ID on surviving aggregated bags so they remain lootable until empty or expired
                for (int i = 0; i < s.LootBags.Count; i++) s.LootBags[i].SessionId = null;
                s.LootBags.Clear();
            }
        }

        private void RemoveSessionIndexes(RaidSession s, bool addGrace)
        {
            activeSessions.Remove(s.Id);
            tcToSession.Remove(s.TargetTcNetId);

            foreach (ulong rid in s.AllRaiderIds) raiderToSession.Remove(rid);
            foreach (ulong eid in s.ExplosiveIds) explosiveToSession.Remove(eid);

            if (addGrace)
            {
                graceSessions.Add(new GraceSession
                {
                    ExpiresAt = Time.realtimeSinceStartup + 15f,
                    TargetBuildingId = s.TargetBuildingId,
                    TargetTcNetId = s.TargetTcNetId,
                    BaseCenter = s.BaseCenter,
                    BaseRadius = s.BaseRadius,
                    OwnerId = s.OwnerId,
                    DefenderIds = new HashSet<ulong>(s.DefenderIds),
                    AllowedOwners = new HashSet<ulong>(s.AllowedOwners),
                    AllRaiderIds = new HashSet<ulong>(s.AllRaiderIds),
                    ExplosiveIds = new HashSet<ulong>(s.ExplosiveIds),
                    DefenseEntityIds = new HashSet<ulong>(s.Defense.DefenseEntityIds)
                });
            }
        }

        private Vector3 FindRewardCratePosition(RaidSession s)
        {
            for (int i = 0; i < 12; i++)
            {
                float angle = i * (Mathf.PI * 2f / 12f);
                float dist = s.BaseRadius + 6f;
                float x = s.BaseCenter.x + Mathf.Cos(angle) * dist;
                float z = s.BaseCenter.z + Mathf.Sin(angle) * dist;
                float y = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z)) : s.BaseCenter.y;
                Vector3 candidate = new Vector3(x, y + 0.25f, z);
                if (WaterLevel.Test(candidate, true, false)) continue;
                int hits = Physics.OverlapSphereNonAlloc(candidate + Vector3.up * 0.9f, 1.3f, overlapBuffer, layerMaskStructureWorld, QueryTriggerInteraction.Ignore);
                if (hits == 0) return candidate;
            }
            if (s.SpawnPoints.Count > 0) return s.SpawnPoints[0] + Vector3.up * 0.25f;
            if (s.TargetTc != null && !s.TargetTc.IsDestroyed) return s.TargetTc.transform.position + Vector3.up * 0.5f;
            return s.BaseCenter + Vector3.up * 0.5f;
        }

        private HackableLockedCrate SpawnUnlockedRewardCrate(RaidSession s, Vector3 pos)
        {
            HackableLockedCrate crate = GameManager.server.CreateEntity(HackableCratePrefab, pos, Quaternion.identity) as HackableLockedCrate;
            if (crate == null) return null;

            crate.enableSaving = false;
            crate.shouldDecay = false;
            crate.shouldParent = false;
            crate.minSecondsBetweenRefresh = 0f;
            crate.maxSecondsBetweenRefresh = 0f;
            crate.OwnerID = s.OwnerId;
            crate.Spawn();

            ulong netId = crate.net.ID.Value;
            string markerId = null;
            if (config.Marker.ShowRewardCrateMarker && EventCore != null && EventCore.IsLoaded)
            {
                string label = $"RaidMe {s.Tier.Key.ToUpperInvariant()} Crate ({s.OwnerName})";
                markerId = EventCore.Call("CreateMarker", EventTag, pos, label, 0f, "#D79921", 0.45f, "#000000") as string;
            }

            rewardCrates[netId] = new RewardCrateRecord
            {
                NetId = netId,
                Crate = crate,
                MarkerId = markerId,
                ExpiresAt = Time.realtimeSinceStartup + Mathf.Max(300f, config.RewardCrateDespawnSeconds)
            };

            crate.CancelInvoke(crate.SpawnLoot);
            crate.CancelInvoke(crate.HackProgress);
            crate.isLootable = true;
            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(HackableLockedCrate.Flag_Hacking, false);
                flags.Set(HackableLockedCrate.Flag_FullyHacked, true);
            }

            EventCore?.Call("ProtectLoot", crate, s.DefenderIds, config.RewardCrateProtectSeconds, EventTag, s.Id, s.OwnerId, false);
            return crate;
        }

        private void PopulateRewardCrate(RaidSession s, HackableLockedCrate crate, int clearedWave, float greedMult)
        {
            if (crate?.inventory == null) return;
            ItemContainer inv = crate.inventory;

            for (int i = inv.itemList.Count - 1; i >= 0; i--)
            {
                Item old = inv.itemList[i];
                if (old != null) { old.RemoveFromContainer(); old.Remove(); }
            }

            if (inv.capacity < 30) inv.capacity = 30;
            BasePlayer owner = BasePlayer.FindByID(s.OwnerId);
            TierConfig tier = s.Tier;

            // 1. Next-tier flare logic tied to wave depth (prevents wave-5 buy-and-farm abuse!)
            float nextFlareChance = clearedWave >= tier.MaxWaves ? 1.0f : (clearedWave >= 15 ? 1.0f : (clearedWave >= 10 ? 0.60f : 0.25f));
            if (!string.IsNullOrWhiteSpace(tier.NextTierKey) && UnityEngine.Random.value <= nextFlareChance)
            {
                TierConfig nextTier = FindTierByKey(tier.NextTierKey);
                if (nextTier != null) InsertRewardItem(inv, CreateFlareItem(nextTier, 1, owner));
            }

            if (clearedWave >= 15 && tier.BonusSameTierChance > 0f && UnityEngine.Random.value <= tier.BonusSameTierChance)
            {
                InsertRewardItem(inv, CreateFlareItem(tier, 1, owner));
            }
            if (clearedWave >= 15 && !string.IsNullOrWhiteSpace(tier.BonusExtraTierKey) && tier.BonusExtraTierChance > 0f &&
                UnityEngine.Random.value <= tier.BonusExtraTierChance)
            {
                TierConfig extraTier = FindTierByKey(tier.BonusExtraTierKey);
                if (extraTier != null) InsertRewardItem(inv, CreateFlareItem(extraTier, 1, owner));
            }
            if (clearedWave > 20 && UnityEngine.Random.value <= 0.35f)
            {
                InsertRewardItem(inv, CreateFlareItem(tier, 1, owner));
            }

            // 2. Guaranteed loot scaled cleanly by greed depth (wave 5 = 0.5x, wave 10 = 1.0x, wave 15 = 1.4x, wave 20+ = 1.8x+)
            float qtyScale = Mathf.Clamp(0.45f + greedMult * 0.40f, 0.45f, 2.5f);
            if (tier.GuaranteedLoot != null)
            {
                for (int i = 0; i < tier.GuaranteedLoot.Count; i++)
                {
                    LootEntryConfig entry = tier.GuaranteedLoot[i];
                    if (entry == null || entry.Chance <= 0f) continue;
                    if (clearedWave < 10 && entry.Id == "lmg.m249") continue; // M249 unlocks at Wave 10+
                    if (entry.Chance < 1f && UnityEngine.Random.value > entry.Chance) continue;
                    GiveLootEntry(inv, entry, owner, qtyScale);
                }
            }

            // 3. Weighted bonus rolls (scales with every 5 waves cleared!)
            int extraRolls = clearedWave > 20 ? ((clearedWave - 20) / 5) * 2 : 0;
            int rolls = Math.Max(2, Mathf.RoundToInt(tier.BonusLootRolls * Mathf.Clamp(0.55f + (clearedWave / 20f) * 0.7f, 0.55f, 1.5f)) + extraRolls);
            if (tier.BonusLootPool != null && tier.BonusLootPool.Count > 0 && rolls > 0)
            {
                int totalWeight = 0;
                for (int i = 0; i < tier.BonusLootPool.Count; i++) totalWeight += Math.Max(1, tier.BonusLootPool[i].Weight);
                for (int roll = 0; roll < rolls && totalWeight > 0; roll++)
                {
                    int pick = UnityEngine.Random.Range(0, totalWeight);
                    int acc = 0;
                    for (int i = 0; i < tier.BonusLootPool.Count; i++)
                    {
                        acc += Math.Max(1, tier.BonusLootPool[i].Weight);
                        if (pick < acc)
                        {
                            GiveLootEntry(inv, tier.BonusLootPool[i], owner, 1.0f);
                            break;
                        }
                    }
                }
            }

            crate.SendNetworkUpdate();
        }

        private void GiveLootEntry(ItemContainer inv, LootEntryConfig entry, BasePlayer owner, float qtyScale)
        {
            if (inv == null || entry == null || string.IsNullOrWhiteSpace(entry.Id)) return;
            int minAmt = Math.Max(1, entry.MinAmount);
            int maxAmt = Math.Max(minAmt, entry.MaxAmount);
            int raw = UnityEngine.Random.Range(minAmt, maxAmt + 1);
            int amt = Math.Max(1, Mathf.RoundToInt(raw * qtyScale));

            if (string.Equals(entry.Kind, "zaopills", StringComparison.OrdinalIgnoreCase))
            {
                if (ZaoPills == null || !ZaoPills.IsLoaded) return;
                Item zaoItem = ZaoPills.Call("ZaoPills_CreateItem", entry.Id, amt, owner) as Item;
                InsertRewardItem(inv, zaoItem);
                return;
            }

            ItemDefinition def = ItemManager.FindItemDefinition(entry.Id);
            if (def == null) return;
            if (def.stackable <= 1)
            {
                int cap = Math.Min(amt, 4);
                for (int i = 0; i < cap; i++) InsertRewardItem(inv, ItemManager.Create(def, 1));
            }
            else
            {
                InsertRewardItem(inv, ItemManager.Create(def, amt));
            }
        }

        private static void InsertRewardItem(ItemContainer inv, Item item)
        {
            if (inv == null || item == null) return;
            if (inv.itemList.Count >= inv.capacity && inv.capacity < 42) inv.capacity = inv.itemList.Count + 1;
            if (!item.MoveToContainer(inv, -1, false)) item.Remove();
        }

        #endregion

        #region Gruvbox After Dark CUI (HUD, Opening 5-Choice, Per-Wave 3-Choice & Extract/Greed Modal)

        private void UpdateHudForSession(RaidSession s)
        {
            if (s == null) return;
            float rtNow = Time.realtimeSinceStartup;
            int aliveFoundations = CountAliveFoundations(s);
            string tcPct = s.TargetTc != null && !s.TargetTc.IsDestroyed && s.TargetTc.MaxHealth() > 0f
                ? Mathf.RoundToInt((s.TargetTc.health / s.TargetTc.MaxHealth()) * 100f) + "%"
                : "0%";
            if (s.TcShieldHp > 1f) tcPct += $" (+{Mathf.RoundToInt(s.TcShieldHp)})";

            int remainingRaiders = Math.Max(0, s.WaveTargetKills - s.WaveSpawnedCount) + s.AliveRaiders.Count;

            foreach (ulong uid in s.DefenderIds)
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected || p.IsNpc) continue;

                string langCode = ResolveLang(p);
                string title;
                string sub;
                string accent = s.Phase == RaidPhase.Countdown ? UiAccentAmber : (s.Phase == RaidPhase.BossDecision ? UiAccentGold : UiAccentRed);

                if (s.Phase == RaidPhase.Countdown)
                {
                    int sec = Mathf.Max(0, Mathf.CeilToInt(s.CountdownEndsAt - rtNow));
                    title = MsgForLang(langCode, "HudCountdownTitle", sec);
                    sub = MsgForLang(langCode, "HudCountdownSub", TierDisplayName(s.Tier, langCode));
                }
                else if (s.Phase == RaidPhase.WaveBreather)
                {
                    int nextSec = Mathf.Max(0, Mathf.CeilToInt(s.NextWaveAt - rtNow));
                    title = s.CurrentWave > s.Tier.MaxWaves
                        ? MsgForLang(langCode, "HudEndlessTitle", s.Tier.Key.ToUpperInvariant(), s.CurrentWave, 0)
                        : MsgForLang(langCode, "HudCombatTitle", s.Tier.Key.ToUpperInvariant(), s.CurrentWave, s.Tier.MaxWaves, 0);
                    sub = MsgForLang(langCode, "HudBreatherSub", nextSec, tcPct, aliveFoundations, s.InitialFoundationCount);
                }
                else if (s.Phase == RaidPhase.BossDecision)
                {
                    int decSec = Mathf.Max(0, Mathf.CeilToInt(s.DecisionEndsAt - rtNow));
                    title = MsgForLang(langCode, "HudCombatTitle", s.Tier.Key.ToUpperInvariant(), s.CurrentWave, s.Tier.MaxWaves, 0);
                    sub = MsgForLang(langCode, "HudDecisionSub", decSec, tcPct);
                }
                else
                {
                    int remSec = Mathf.Max(0, Mathf.CeilToInt(s.WaveTimeoutAt - rtNow));
                    title = s.CurrentWave > s.Tier.MaxWaves
                        ? MsgForLang(langCode, "HudEndlessTitle", s.Tier.Key.ToUpperInvariant(), s.CurrentWave, remainingRaiders)
                        : MsgForLang(langCode, "HudCombatTitle", s.Tier.Key.ToUpperInvariant(), s.CurrentWave, s.Tier.MaxWaves, remainingRaiders);
                    string affixTag = s.ActiveAffixes.Count > 0 ? AffixLabel(s.ActiveAffixes[s.ActiveAffixes.Count - 1], langCode) : TacticLabel(s.ActiveTactic, langCode);
                    sub = MsgForLang(langCode, "HudCombatSub", tcPct, aliveFoundations, s.InitialFoundationCount, FormatShortClock(remSec), affixTag);
                }

                RenderHud(p, title, sub, accent);
            }
        }

        private void RenderHud(BasePlayer player, string title, string sub, string accentColor)
        {
            CuiHelper.DestroyUi(player, HudName);

            var elements = new CuiElementContainer();
            elements.Add(new CuiPanel
            {
                Image = { Color = UiBorder },
                RectTransform = { AnchorMin = "0.28 0.908", AnchorMax = "0.72 0.972" },
                CursorEnabled = false
            }, "Hud", HudName);

            elements.Add(new CuiPanel
            {
                Image = { Color = UiBgPanel },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, HudName, HudName + ".Inner");

            elements.Add(new CuiPanel
            {
                Image = { Color = accentColor },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0.01 1" }
            }, HudName + ".Inner");

            elements.Add(new CuiLabel
            {
                Text = { Text = title, FontSize = 13, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiTextPrimary },
                RectTransform = { AnchorMin = "0.02 0.48", AnchorMax = "0.98 0.96" }
            }, HudName + ".Inner");

            elements.Add(new CuiLabel
            {
                Text = { Text = sub, FontSize = 11, Font = "robotocondensed-regular.ttf", Align = TextAnchor.MiddleCenter, Color = UiTextMuted },
                RectTransform = { AnchorMin = "0.02 0.04", AnchorMax = "0.98 0.50" }
            }, HudName + ".Inner");

            CuiHelper.AddUi(player, elements);
            hudPlayers.Add(player.userID);
        }

        private void RenderOpeningSpecModal(RaidSession s, BasePlayer player)
        {
            DestroyModal(player);
            string l = ResolveLang(player);
            bool zh = l.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = l.StartsWith("ru", StringComparison.OrdinalIgnoreCase);

            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiOverlay },
                RectTransform = { AnchorMin = "0.10 0.22", AnchorMax = "0.90 0.78" },
                CursorEnabled = true
            }, "Overlay", ModalName);

            ui.Add(new CuiPanel
            {
                Image = { Color = UiBorder },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, ModalName, ModalName + ".Frame");

            ui.Add(new CuiPanel
            {
                Image = { Color = UiBgOuter },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "2 2", OffsetMax = "-2 -2" }
            }, ModalName + ".Frame", ModalName + ".Body");

            string header = zh ? "移民前 20 分钟 · 选择开局专精（5 选 1，开战赠送 1 阶起点卡）"
                : (ru ? "20 минут до переезда · Выбор стартовой ветки (1 из 5)" : "20 Minutes Till Eviction · Pick Starting Specialization (1 of 5)");
            ui.Add(new CuiLabel
            {
                Text = { Text = header, FontSize = 16, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiAccentGold },
                RectTransform = { AnchorMin = "0.02 0.85", AnchorMax = "0.98 0.96" }
            }, ModalName + ".Body");

            string[] ids = { "turret_1", "gun_1", "trap_1", "wall_1", "summon_1" };
            string[] colors = { UiAccentBlue, UiAccentRed, UiAccentGreen, UiAccentAmber, UiAccentGold };
            float w = 0.184f;
            float gap = 0.012f;
            float startX = 0.016f;

            for (int i = 0; i < ids.Length; i++)
            {
                CardDefinition c = cardsById[ids[i]];
                float x0 = startX + i * (w + gap);
                float x1 = x0 + w;
                string cardPanel = $"{ModalName}.Spec{i}";

                ui.Add(new CuiPanel
                {
                    Image = { Color = UiBorder },
                    RectTransform = { AnchorMin = $"{x0:0.000} 0.10", AnchorMax = $"{x1:0.000} 0.82" }
                }, ModalName + ".Body", cardPanel);

                ui.Add(new CuiPanel
                {
                    Image = { Color = UiBgCard },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
                }, cardPanel, cardPanel + ".In");

                ui.Add(new CuiPanel
                {
                    Image = { Color = colors[i] },
                    RectTransform = { AnchorMin = "0 0.92", AnchorMax = "1 1" }
                }, cardPanel + ".In");

                ui.Add(new CuiLabel
                {
                    Text = { Text = BranchLabel(c.Branch, l), FontSize = 12, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = colors[i] },
                    RectTransform = { AnchorMin = "0.05 0.78", AnchorMax = "0.95 0.90" }
                }, cardPanel + ".In");

                ui.Add(new CuiLabel
                {
                    Text = { Text = CardName(c, l), FontSize = 14, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiTextPrimary },
                    RectTransform = { AnchorMin = "0.05 0.58", AnchorMax = "0.95 0.77" }
                }, cardPanel + ".In");

                ui.Add(new CuiLabel
                {
                    Text = { Text = CardDesc(c, l), FontSize = 11, Font = "robotocondensed-regular.ttf", Align = TextAnchor.UpperCenter, Color = UiTextMuted },
                    RectTransform = { AnchorMin = "0.06 0.22", AnchorMax = "0.94 0.56" }
                }, cardPanel + ".In");

                if (c.Id == "summon_1" && !s.KfcFrenziedBucket)
                {
                    string v50Text = zh ? $"V {config.Roguelike.KfcV50CostCoins:0} · 狂暴版"
                        : (ru ? $"V {config.Roguelike.KfcV50CostCoins:0} · Ярость" : $"Pay {config.Roguelike.KfcV50CostCoins:0} · Frenzied");
                    ui.Add(new CuiButton
                    {
                        Button = { Command = "catraidme.ui.kfc50", Color = UiAccentRed },
                        RectTransform = { AnchorMin = "0.08 0.19", AnchorMax = "0.92 0.29" },
                        Text = { Text = v50Text, FontSize = 11, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiTextPrimary }
                    }, cardPanel + ".In");
                }

                string btnText = zh ? "锁定此流派" : (ru ? "Выбрать" : "Pick Branch");
                ui.Add(new CuiButton
                {
                    Button = { Command = $"catraidme.ui.pick {c.Id}", Color = colors[i] },
                    RectTransform = { AnchorMin = "0.08 0.05", AnchorMax = "0.92 0.17" },
                    Text = { Text = btnText, FontSize = 12, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = "0.09 0.09 0.10 1" }
                }, cardPanel + ".In");
            }

            CuiHelper.AddUi(player, ui);
            modalPlayers.Add(player.userID);
        }

        private void RenderCardOfferModal(RaidSession s, BasePlayer player, PlayerCardOffer offer)
        {
            DestroyModal(player);
            string l = ResolveLang(player);
            bool zh = l.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = l.StartsWith("ru", StringComparison.OrdinalIgnoreCase);

            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiOverlay },
                RectTransform = { AnchorMin = "0.14 0.18", AnchorMax = "0.86 0.82" },
                CursorEnabled = true
            }, "Overlay", ModalName);

            ui.Add(new CuiPanel
            {
                Image = { Color = UiBorder },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, ModalName, ModalName + ".Frame");

            ui.Add(new CuiPanel
            {
                Image = { Color = UiBgOuter },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "2 2", OffsetMax = "-2 -2" }
            }, ModalName + ".Frame", ModalName + ".Body");

            string header = offer.IsBossBonus
                ? (zh ? $"首领击破特选 · 优先融合/高阶词条（第 {s.CurrentWave} 波）" : (ru ? $"Награда за босса · Волна {s.CurrentWave}" : $"Boss Bonus Draft · Wave {s.CurrentWave}"))
                : (zh ? $"第 {s.CurrentWave} 波守住 · 三选一强化" : (ru ? $"Волна {s.CurrentWave} отбита · Выбор усиления" : $"Wave {s.CurrentWave} Cleared · Pick 1 Upgrade"));

            ui.Add(new CuiLabel
            {
                Text = { Text = header, FontSize = 17, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiAccentGold },
                RectTransform = { AnchorMin = "0.02 0.87", AnchorMax = "0.98 0.96" }
            }, ModalName + ".Body");

            int count = offer.CardIds.Count;
            float cardW = 0.305f;
            float gap = 0.018f;
            float totalW = count * cardW + Math.Max(0, count - 1) * gap;
            float startX = (1f - totalW) * 0.5f;

            for (int i = 0; i < count; i++)
            {
                if (!cardsById.TryGetValue(offer.CardIds[i], out CardDefinition c)) continue;
                float x0 = startX + i * (cardW + gap);
                float x1 = x0 + cardW;
                string cardPanel = $"{ModalName}.Card{i}";
                string accent = RarityColor(c.Rarity);

                ui.Add(new CuiPanel
                {
                    Image = { Color = accent },
                    RectTransform = { AnchorMin = $"{x0:0.000} 0.19", AnchorMax = $"{x1:0.000} 0.84" }
                }, ModalName + ".Body", cardPanel);

                ui.Add(new CuiPanel
                {
                    Image = { Color = UiBgCard },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
                }, cardPanel, cardPanel + ".In");

                ui.Add(new CuiPanel
                {
                    Image = { Color = accent },
                    RectTransform = { AnchorMin = "0 0.93", AnchorMax = "1 1" }
                }, cardPanel + ".In");

                int curStacks = c.IsPersonal ? GetPlayerCardStacks(s, player.userID, c.Id) : GetBaseCardStacks(s, c.Id);
                string badge = curStacks > 0 ? $"{BranchLabel(c.Branch, l)}  Lv.{curStacks + 1}" : BranchLabel(c.Branch, l);
                ui.Add(new CuiLabel
                {
                    Text = { Text = badge, FontSize = 12, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = accent },
                    RectTransform = { AnchorMin = "0.05 0.80", AnchorMax = "0.95 0.91" }
                }, cardPanel + ".In");

                ui.Add(new CuiLabel
                {
                    Text = { Text = CardName(c, l), FontSize = 15, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiTextPrimary },
                    RectTransform = { AnchorMin = "0.05 0.63", AnchorMax = "0.95 0.79" }
                }, cardPanel + ".In");

                ui.Add(new CuiLabel
                {
                    Text = { Text = CardDesc(c, l), FontSize = 12, Font = "robotocondensed-regular.ttf", Align = TextAnchor.UpperCenter, Color = UiTextMuted },
                    RectTransform = { AnchorMin = "0.07 0.28", AnchorMax = "0.93 0.61" }
                }, cardPanel + ".In");

                // Optional V-Me-50 button on KFC summon_1 if not yet frenzied!
                if (c.Id == "summon_1" && !s.KfcFrenziedBucket)
                {
                    string v50Text = zh ? $"V {config.Roguelike.KfcV50CostCoins:0} 猫币 · 升级 8 只狂暴全家桶"
                        : (ru ? $"V {config.Roguelike.KfcV50CostCoins:0} монет · 8 яростных кур" : $"Pay {config.Roguelike.KfcV50CostCoins:0} Coins · 8 Frenzied");
                    ui.Add(new CuiButton
                    {
                        Button = { Command = "catraidme.ui.kfc50", Color = UiAccentGold },
                        RectTransform = { AnchorMin = "0.07 0.17", AnchorMax = "0.93 0.27" },
                        Text = { Text = v50Text, FontSize = 11, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = "0.09 0.09 0.10 1" }
                    }, cardPanel + ".In");
                }

                string pickTxt = zh ? "选择此强化" : (ru ? "Взять карту" : "Choose Upgrade");
                ui.Add(new CuiButton
                {
                    Button = { Command = $"catraidme.ui.pick {c.Id}", Color = accent },
                    RectTransform = { AnchorMin = "0.07 0.04", AnchorMax = "0.93 0.14" },
                    Text = { Text = pickTxt, FontSize = 12, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = "0.09 0.09 0.10 1" }
                }, cardPanel + ".In");
            }

            // Bottom Action Bar: Reroll (Free or 15 Cat Coins) + Skip & Emergency Repair 15% Base+Turrets
            s.FreeRerolls.TryGetValue(player.userID, out int freeLeft);
            if (!offer.RerollUsedThisWave)
            {
                string rerollTxt = freeLeft > 0
                    ? (zh ? $"重随词条（免费 ×{freeLeft}）" : (ru ? $"Реролл (бесплатно ×{freeLeft})" : $"Reroll (Free ×{freeLeft})"))
                    : (zh ? $"重随词条（{config.Roguelike.RerollCostCoins:0} 猫币）" : (ru ? $"Реролл ({config.Roguelike.RerollCostCoins:0} монет)" : $"Reroll ({config.Roguelike.RerollCostCoins:0} Coins)"));
                ui.Add(new CuiButton
                {
                    Button = { Command = "catraidme.ui.reroll", Color = UiBtnDark },
                    RectTransform = { AnchorMin = "0.08 0.05", AnchorMax = "0.46 0.14" },
                    Text = { Text = rerollTxt, FontSize = 13, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiTextPrimary }
                }, ModalName + ".Body");
            }

            int healPct = Mathf.RoundToInt(config.Roguelike.SkipRepairPercent * 100f);
            string skipTxt = zh ? $"跳过 · 全基地与炮塔急修 {healPct}%"
                : (ru ? $"Пропустить · Ремонт базы и турелей +{healPct}%" : $"Skip · Repair All Base & Turrets +{healPct}%");
            ui.Add(new CuiButton
            {
                Button = { Command = "catraidme.ui.skip", Color = UiAccentGreen },
                RectTransform = { AnchorMin = "0.52 0.05", AnchorMax = "0.92 0.14" },
                Text = { Text = skipTxt, FontSize = 13, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = "0.09 0.09 0.10 1" }
            }, ModalName + ".Body");

            CuiHelper.AddUi(player, ui);
            modalPlayers.Add(player.userID);
        }

        private void RenderBossDecisionModal(RaidSession s, BasePlayer player)
        {
            DestroyModal(player);
            string l = ResolveLang(player);
            bool zh = l.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = l.StartsWith("ru", StringComparison.OrdinalIgnoreCase);

            float curMult = GetGreedMultiplierForWave(s.CurrentWave);
            float nextMult = GetGreedMultiplierForWave(s.CurrentWave + 5);
            int curCoins = Mathf.RoundToInt((float)(s.Tier.BaseCatCoins * curMult));
            int nextCoins = Mathf.RoundToInt((float)(s.Tier.BaseCatCoins * nextMult));
            string affixTxt = s.ActiveAffixes.Count > 0 ? AffixLabel(s.ActiveAffixes[s.ActiveAffixes.Count - 1], l) : "-";

            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiOverlay },
                RectTransform = { AnchorMin = "0.22 0.25", AnchorMax = "0.78 0.75" },
                CursorEnabled = true
            }, "Overlay", ModalName);

            ui.Add(new CuiPanel
            {
                Image = { Color = UiAccentGold },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, ModalName, ModalName + ".Frame");

            ui.Add(new CuiPanel
            {
                Image = { Color = UiBgOuter },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "2 2", OffsetMax = "-2 -2" }
            }, ModalName + ".Frame", ModalName + ".Body");

            string title = zh ? $"第 {s.CurrentWave} 波首领击破 · 和平部移民抉择"
                : (ru ? $"Босс волны {s.CurrentWave} повержен · Выбор эвакуации" : $"Wave {s.CurrentWave} Boss Defeated · Residency Decision");
            ui.Add(new CuiLabel
            {
                Text = { Text = title, FontSize = 18, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiAccentGold },
                RectTransform = { AnchorMin = "0.04 0.80", AnchorMax = "0.96 0.94" }
            }, ModalName + ".Body");

            string summary = zh
                ? $"当前稳拿撤离收益：{curCoins} 猫币（倍率 {curMult:0.00}x）+ 已解锁密码箱\n继续贪下 5 波预期：{nextCoins} 猫币（倍率 {nextMult:0.00}x）+ 首领融合特选\n\n下阶段 AI 导演变阵：{TacticLabel(s.ActiveTactic, l)}\n新增敌方词条：{affixTxt}"
                : (ru
                    ? $"Забрать сейчас: {curCoins} монет ({curMult:0.00}x) + открытый ящик\nЖадничать +5 волн: {nextCoins} монет ({nextMult:0.00}x) + бонус-карта\n\nТактика ИИ: {TacticLabel(s.ActiveTactic, l)} | Модификатор: {affixTxt}"
                    : $"Safe Extract Now: {curCoins} Cat Coins ({curMult:0.00}x) + Unlocked Crate\nStay & Greed (+5 Waves): {nextCoins} Cat Coins ({nextMult:0.00}x) + Boss Synergy Pick\n\nNext AI Director Tactic: {TacticLabel(s.ActiveTactic, l)}\nAdded Affix: {affixTxt}");

            ui.Add(new CuiLabel
            {
                Text = { Text = summary, FontSize = 13, Font = "robotocondensed-regular.ttf", Align = TextAnchor.MiddleCenter, Color = UiTextPrimary },
                RectTransform = { AnchorMin = "0.06 0.32", AnchorMax = "0.94 0.77" }
            }, ModalName + ".Body");

            string extractBtn = zh ? "取消移民 · 见好就收" : (ru ? "Забрать награду сейчас" : "Extract & Cash Out");
            ui.Add(new CuiButton
            {
                Button = { Command = "catraidme.ui.extract", Color = UiAccentGreen },
                RectTransform = { AnchorMin = "0.07 0.09", AnchorMax = "0.47 0.25" },
                Text = { Text = extractBtn, FontSize = 14, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = "0.09 0.09 0.10 1" }
            }, ModalName + ".Body");

            string greedBtn = zh ? "拒签 · 继续贪 5 波！" : (ru ? "Рискнуть · Ещё 5 волн!" : "Refuse · Stay & Greed!");
            ui.Add(new CuiButton
            {
                Button = { Command = "catraidme.ui.greed", Color = UiAccentRed },
                RectTransform = { AnchorMin = "0.53 0.09", AnchorMax = "0.93 0.25" },
                Text = { Text = greedBtn, FontSize = 14, Font = "robotocondensed-bold.ttf", Align = TextAnchor.MiddleCenter, Color = UiTextPrimary }
            }, ModalName + ".Body");

            CuiHelper.AddUi(player, ui);
            modalPlayers.Add(player.userID);
        }

        private static string RarityColor(CardRarity r)
        {
            switch (r)
            {
                case CardRarity.Rare: return UiAccentBlue;
                case CardRarity.Epic: return UiAccentPurple;
                case CardRarity.Legendary: return UiAccentGold;
                case CardRarity.Synergy: return UiAccentRed;
                default: return UiBorder;
            }
        }

        private void DestroyModal(BasePlayer player)
        {
            if (player == null) return;
            modalPlayers.Remove(player.userID);
            if (player.IsConnected) CuiHelper.DestroyUi(player, ModalName);
        }

        private void ClearHudForSession(RaidSession s)
        {
            if (s == null) return;
            foreach (ulong uid in s.DefenderIds)
            {
                hudPlayers.Remove(uid);
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, HudName);
            }
        }

        private void ClearModalForSession(RaidSession s)
        {
            if (s == null) return;
            foreach (ulong uid in s.DefenderIds)
            {
                modalPlayers.Remove(uid);
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, ModalName);
            }
        }

        [ConsoleCommand("catraidme.ui.pick")]
        private void UiCmdPick(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !arg.HasArgs(1)) return;
            RaidSession s = FindActiveSessionForDefender(player.userID);
            if (s == null || !s.PendingOffers.TryGetValue(player.userID, out PlayerCardOffer offer)) return;

            string cardId = arg.GetString(0, "");
            if (!offer.CardIds.Contains(cardId) || !cardsById.TryGetValue(cardId, out CardDefinition card)) return;

            if (offer.IsOpeningSpec)
            {
                s.PreferredBranch = card.Branch;
                GrantCardToSession(s, player, cardId, payKfcV50: false);
                player.ChatMessage(Msg(player, "SpecPicked", BranchLabel(card.Branch, ResolveLang(player))));
            }
            else
            {
                GrantCardToSession(s, player, cardId, payKfcV50: false);
                player.ChatMessage(Msg(player, "CardPicked", CardName(card, ResolveLang(player))));
            }

            s.PendingOffers.Remove(player.userID);
            DestroyModal(player);
            if (s.Phase == RaidPhase.WaveBreather && s.PendingOffers.Count == 0)
            {
                s.NextWaveAt = Mathf.Min(s.NextWaveAt, Time.realtimeSinceStartup + 2.5f);
            }
        }

        [ConsoleCommand("catraidme.ui.kfc50")]
        private void UiCmdKfc50(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            RaidSession s = FindActiveSessionForDefender(player.userID);
            if (s == null || !s.PendingOffers.TryGetValue(player.userID, out PlayerCardOffer offer)) return;
            if (!offer.CardIds.Contains("summon_1")) return;

            if (offer.IsOpeningSpec) s.PreferredBranch = CardBranch.Summon;
            GrantCardToSession(s, player, "summon_1", payKfcV50: true);
            s.PendingOffers.Remove(player.userID);
            DestroyModal(player);
            if (s.Phase == RaidPhase.WaveBreather && s.PendingOffers.Count == 0)
            {
                s.NextWaveAt = Mathf.Min(s.NextWaveAt, Time.realtimeSinceStartup + 2.5f);
            }
        }

        [ConsoleCommand("catraidme.ui.reroll")]
        private void UiCmdReroll(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            RaidSession s = FindActiveSessionForDefender(player.userID);
            if (s == null || !s.PendingOffers.TryGetValue(player.userID, out PlayerCardOffer offer) || offer.IsOpeningSpec || offer.RerollUsedThisWave) return;

            s.FreeRerolls.TryGetValue(player.userID, out int freeLeft);
            if (freeLeft > 0)
            {
                s.FreeRerolls[player.userID] = freeLeft - 1;
            }
            else
            {
                double cost = Math.Max(0.0, config.Roguelike.RerollCostCoins);
                if (cost > 0.0 && !TryWithdrawCoins(player.userID, cost))
                {
                    player.ChatMessage(Msg(player, "RerollNeedCoins", Mathf.RoundToInt((float)cost)));
                    return;
                }
            }

            offer.RerollUsedThisWave = true;
            PopulateCardChoices(s, player.userID, offer, offer.IsBossBonus);
            RenderCardOfferModal(s, player, offer);
            player.ChatMessage(Msg(player, "RerollUsed"));
        }

        [ConsoleCommand("catraidme.ui.skip")]
        private void UiCmdSkip(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            RaidSession s = FindActiveSessionForDefender(player.userID);
            if (s == null || !s.PendingOffers.TryGetValue(player.userID, out PlayerCardOffer offer) || offer.IsOpeningSpec) return;

            float healPct = Mathf.Clamp(config.Roguelike.SkipRepairPercent, 0.05f, 0.50f);
            int healed = RepairLowestBaseTargets(s, maxTargets: 0, healRatio: healPct);
            s.PendingOffers.Remove(player.userID);
            DestroyModal(player);
            if (s.Phase == RaidPhase.WaveBreather && s.PendingOffers.Count == 0)
            {
                s.NextWaveAt = Mathf.Min(s.NextWaveAt, Time.realtimeSinceStartup + 2.5f);
            }
            NotifyDefenders(s, "SkipRepaired", _ => new object[] { Mathf.RoundToInt(healPct * 100f), healed });
        }

        [ConsoleCommand("catraidme.ui.extract")]
        private void UiCmdExtract(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            RaidSession s = FindActiveSessionForDefender(player.userID);
            if (s == null || s.Phase != RaidPhase.BossDecision) return;
            if (player.userID != s.OwnerId && BasePlayer.FindByID(s.OwnerId)?.IsConnected == true) return;
            ResolveBossExtract(s);
        }

        [ConsoleCommand("catraidme.ui.greed")]
        private void UiCmdGreed(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            RaidSession s = FindActiveSessionForDefender(player.userID);
            if (s == null || s.Phase != RaidPhase.BossDecision) return;
            if (player.userID != s.OwnerId && BasePlayer.FindByID(s.OwnerId)?.IsConnected == true) return;
            ResolveBossGreed(s);
        }

        #endregion

        #region Helpers

        private RaidSession FindActiveSessionForDefender(ulong userId)
        {
            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.OwnerId == userId || s.DefenderIds.Contains(userId)) return s;
            }
            return null;
        }

        private static bool IsSessionDefender(RaidSession s, BasePlayer player)
        {
            if (s == null || player == null || player.IsNpc) return false;
            if (s.DefenderIds.Contains(player.userID)) return true;
            if (s.TargetTc != null && !s.TargetTc.IsDestroyed && s.TargetTc.IsAuthed(player))
            {
                s.DefenderIds.Add(player.userID);
                s.AllowedOwners.Add(player.userID);
                return true;
            }
            return false;
        }

        private static bool IsTargetBaseEntity(RaidSession s, BaseEntity entity)
        {
            if (s == null || entity == null || entity.IsDestroyed) return false;
            if (s.TargetTc != null && ReferenceEquals(entity, s.TargetTc)) return true;
            if (entity.net != null && entity.net.ID.Value == s.TargetTcNetId) return true;
            if (entity.net != null && s.Defense.DefenseEntityIds.Contains(entity.net.ID.Value)) return true;

            if (entity is DecayEntity decay && decay.buildingID != 0U)
            {
                if (decay.buildingID == s.TargetBuildingId) return true;
                return false;
            }

            BuildingPrivlidge priv = entity.GetBuildingPrivilege();
            if (priv != null && !priv.IsDestroyed)
            {
                return priv.net != null && priv.net.ID.Value == s.TargetTcNetId;
            }

            if (entity.OwnerID.IsSteamId() && s.AllowedOwners.Contains(entity.OwnerID) &&
                FlatDistance(entity.transform.position, s.BaseCenter) <= s.BaseRadius + 16f)
            {
                return true;
            }

            return false;
        }

        private static bool IsGraceBaseEntity(GraceSession g, BaseEntity entity)
        {
            if (g == null || entity == null || entity.IsDestroyed) return false;
            if (entity.net != null && (entity.net.ID.Value == g.TargetTcNetId || g.DefenseEntityIds.Contains(entity.net.ID.Value))) return true;
            if (entity is DecayEntity decay && decay.buildingID != 0U) return decay.buildingID == g.TargetBuildingId;
            if (entity.OwnerID.IsSteamId() && g.AllowedOwners.Contains(entity.OwnerID) &&
                FlatDistance(entity.transform.position, g.BaseCenter) <= g.BaseRadius + 16f)
            {
                return true;
            }
            return false;
        }

        private int CountAliveFoundations(RaidSession s)
        {
            int alive = 0;
            for (int i = 0; i < s.Foundations.Count; i++)
            {
                BuildingBlock f = s.Foundations[i];
                if (f != null && !f.IsDestroyed) alive++;
            }
            return alive;
        }

        private bool HasAnyDefenderInRange(RaidSession s)
        {
            float maxDist = Mathf.Max(30f, config.DefenderMaxDistanceMeters);
            foreach (ulong uid in s.DefenderIds)
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected || p.IsNpc) continue;
                if (FlatDistance(p.transform.position, s.BaseCenter) <= maxDist) return true;
            }
            return false;
        }

        private BasePlayer FindNearestDefender(RaidSession s, Vector3 pos)
        {
            BasePlayer best = null;
            float bestSq = float.MaxValue;
            foreach (ulong uid in s.DefenderIds)
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected || p.IsNpc || p.IsDead() || p.IsSleeping()) continue;
                float sq = (p.transform.position - pos).sqrMagnitude;
                if (sq < bestSq) { bestSq = sq; best = p; }
            }
            return best;
        }

        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static string FormatShortClock(int totalSec)
        {
            int m = totalSec / 60;
            int s = totalSec % 60;
            return $"{m:00}:{s:00}";
        }

        private static string FormatDuration(long totalSec)
        {
            if (totalSec <= 0) return "0s";
            long h = totalSec / 3600;
            long m = (totalSec % 3600) / 60;
            long s = totalSec % 60;
            if (h > 0) return $"{h}h {m}m";
            if (m > 0) return $"{m}m {s}s";
            return $"{s}s";
        }

        #endregion

        #region Commands

        [ChatCommand("raidme")]
        private void CmdRaidMe(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            if (args == null || args.Length == 0) { SendReply(player, Msg(player, "HelpText")); return; }

            string sub = args[0].ToLowerInvariant();
            if (sub == "cancel") { HandleCancelCommand(player); return; }
            if (sub == "status") { HandleStatusCommand(player); return; }
            if (sub == "top") { HandleTopCommand(player); return; }

            if (!permission.UserHasPermission(player.UserIDString, PermAdmin) && !player.IsAdmin)
            {
                SendReply(player, Msg(player, "HelpText"));
                return;
            }

            if (sub == "give")
            {
                if (args.Length < 2) { SendReply(player, "Usage: /raidme give <t1|t2|t3|t4> [player] [amount]"); return; }
                TierConfig tier = FindTierByKey(args[1]);
                if (tier == null) { SendReply(player, "Unknown tier. Use t1, t2, t3, or t4."); return; }

                BasePlayer target = player;
                int amount = 1;
                if (args.Length >= 3)
                {
                    if (int.TryParse(args[2], out int parsedAmt)) amount = Mathf.Clamp(parsedAmt, 1, 20);
                    else
                    {
                        target = FindPlayerByNameOrId(args[2]);
                        if (target == null) { SendReply(player, "Player not found: " + args[2]); return; }
                        if (args.Length >= 4 && int.TryParse(args[3], out int amt4)) amount = Mathf.Clamp(amt4, 1, 20);
                    }
                }

                GiveFlareToPlayer(target, tier, amount, allowDrop: true);
                SendReply(player, $"Gave {amount}x {tier.FlareNameZh} to {target.displayName}.");
                return;
            }

            if (sub == "stop")
            {
                int stopped = StopAllActiveSessions(refund: true);
                SendReply(player, $"Stopped {stopped} active RaidMe session(s) and refunded flares.");
                return;
            }

            if (sub == "resetcd")
            {
                if (store != null && !dataLoadFailed)
                {
                    store.TcCooldownUntil.Clear();
                    store.PlayerCooldownUntil.Clear();
                    dirty = true;
                    SaveDataStore();
                }
                SendReply(player, "Cleared all RaidMe TC and player cooldowns.");
                return;
            }

            SendReply(player, Msg(player, "HelpText"));
        }

        private void HandleCancelCommand(BasePlayer player)
        {
            RaidSession match = FindActiveSessionForDefender(player.userID);
            if (match == null) { SendReply(player, Msg(player, "CancelNotFound")); return; }
            if (match.Phase != RaidPhase.Countdown) { SendReply(player, Msg(player, "CancelLocked")); return; }
            CancelCountdownSession(match, refund: true);
        }

        private void HandleStatusCommand(BasePlayer player)
        {
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string pCd = "0s";
            if (store != null && store.PlayerCooldownUntil.TryGetValue(player.userID, out long pUntil) && pUntil > nowUnix)
            {
                pCd = FormatDuration(pUntil - nowUnix);
            }

            string tcCd = "0s";
            BuildingPrivlidge tc = player.GetBuildingPrivilege();
            if (tc != null && tc.net != null && store != null && store.TcCooldownUntil.TryGetValue(tc.net.ID.Value, out long tcUntil) && tcUntil > nowUnix)
            {
                tcCd = FormatDuration(tcUntil - nowUnix);
            }

            SendReply(player, $"RaidMe v2: active={activeSessions.Count}/{config.MaxConcurrentRaids} | bags={globalLootBags.Count} | player CD={pCd} | TC CD={tcCd}");
        }

        private void HandleTopCommand(BasePlayer player)
        {
            if (store?.EndlessLeaderboard == null || store.EndlessLeaderboard.Count == 0)
            {
                SendReply(player, Msg(player, "TopEmpty"));
                return;
            }
            var lines = new List<string> { Msg(player, "TopHeader") };
            int limit = Math.Min(10, store.EndlessLeaderboard.Count);
            for (int i = 0; i < limit; i++)
            {
                LeaderboardEntry e = store.EndlessLeaderboard[i];
                lines.Add($"#{i + 1} <color=#FABD2F>{e.PlayerName}</color> — [{e.TierKey.ToUpperInvariant()}] Wave <color=#B8BB26>{e.BestWave}</color>");
            }
            SendReply(player, string.Join("\n", lines));
        }

        [ConsoleCommand("raidme.status")]
        private void ConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            arg.ReplyWith($"CatRaidMe v2.0.0 enabled={config.Enabled} shopBuy={config.AllowShopPurchase} dataLocked={dataLoadFailed} active={activeSessions.Count}/{config.MaxConcurrentRaids} crates={rewardCrates.Count} bags={globalLootBags.Count} cards={cardsById.Count} tiers={tiersByKey.Count} sources={config.EventDropSources.Count}");
        }

        [ConsoleCommand("raidme.give")]
        private void ConsoleGive(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            string targetArg = arg.GetString(0, "");
            string tierArg = arg.GetString(1, "");
            if (string.IsNullOrWhiteSpace(targetArg) || string.IsNullOrWhiteSpace(tierArg))
            {
                arg.ReplyWith("Usage: raidme.give <steamid|name> <t1|t2|t3|t4> [amount]");
                return;
            }

            BasePlayer target = FindPlayerByNameOrId(targetArg);
            TierConfig tier = FindTierByKey(tierArg);
            int amount = Mathf.Clamp(arg.GetInt(2, 1), 1, 20);
            if (tier == null) { arg.ReplyWith("Unknown tier: " + tierArg); return; }

            if (target == null)
            {
                if (ulong.TryParse(targetArg, out ulong steamId) && steamId.IsSteamId())
                {
                    for (int i = 0; i < amount; i++) QueueOfflineRefund(steamId, tier.Key);
                    SaveDataStore();
                    arg.ReplyWith($"Player offline; queued {amount}x {tier.Key} flare for {steamId}.");
                    return;
                }
                arg.ReplyWith("Player not found: " + targetArg);
                return;
            }

            GiveFlareToPlayer(target, tier, amount, allowDrop: true);
            arg.ReplyWith($"Gave {amount}x {tier.Key} flare to {target.displayName} ({target.userID}).");
        }

        [ConsoleCommand("raidme.stop")]
        private void ConsoleStop(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            int stopped = StopAllActiveSessions(refund: true);
            arg.ReplyWith($"Stopped {stopped} active RaidMe session(s) and refunded flares.");
        }

        [ConsoleCommand("raidme.resetcd")]
        private void ConsoleResetCd(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            if (store != null && !dataLoadFailed)
            {
                store.TcCooldownUntil.Clear();
                store.PlayerCooldownUntil.Clear();
                dirty = true;
                SaveDataStore();
            }
            arg.ReplyWith("Cleared all RaidMe TC and player cooldowns.");
        }

        private int StopAllActiveSessions(bool refund)
        {
            var list = new List<RaidSession>(activeSessions.Values);
            for (int i = 0; i < list.Count; i++) CancelCountdownSession(list[i], refund);
            return list.Count;
        }

        private static BasePlayer FindPlayerByNameOrId(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return null;
            if (ulong.TryParse(query, out ulong id)) return BasePlayer.FindByID(id);
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc && p.displayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return p;
            }
            return null;
        }

        #endregion
    }
}
