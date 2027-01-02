using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust.Ai.Gen2;
using Rust.Ai.Gen2.Nav;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("CatRaidMe", "OWALabuy", "1.0.0")]
    [Description("Tiered NPC base-raid defense drills with strict terrain anti-cheese, real C4/rocket breachers, and unlocked reward crates.")]
    public class CatRaidMe : RustPlugin
    {
        private const string EventTag = "CatRaidMe";
        private const string PermUse = "catraidme.use";
        private const string PermAdmin = "catraidme.admin";
        private const string DataFileName = "CatRaidMe";
        private const string HudName = "CatRaidMe.Hud";

        private const string FlareShortname = "flare";
        private const string NormalScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
        private const string HeavyScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
        private const string SatchelPrefab = "assets/prefabs/weapons/satchelcharge/explosive.satchel.deployed.prefab";
        private const string C4Prefab = "assets/prefabs/tools/c4/explosive.timed.deployed.prefab";
        private const string RocketPrefab = "assets/prefabs/ammo/rocket/rocket_basic.prefab";
        private const string RocketLaunchEffect = "assets/prefabs/weapons/rocketlauncher/effects/rocket_launch.prefab";
        private const string HackableCratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";

        // Gruvbox After Dark palette (matches unified server CUI standard)
        private const string UiBgPanel = "0.090 0.094 0.098 0.96";
        private const string UiBorder = "0.314 0.286 0.271 0.92";
        private const string UiAccentRed = "0.800 0.141 0.114 0.95";
        private const string UiAccentAmber = "0.843 0.600 0.129 0.95";
        private const string UiTextPrimary = "0.922 0.859 0.698 1.0";
        private const string UiTextMuted = "0.659 0.600 0.518 1.0";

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
        private readonly List<Vector3> monumentPositions = new List<Vector3>();

        private readonly Dictionary<string, RaidSession> activeSessions = new Dictionary<string, RaidSession>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, RaidSession> tcToSession = new Dictionary<ulong, RaidSession>();
        private readonly Dictionary<ulong, RaidSession> raiderToSession = new Dictionary<ulong, RaidSession>();
        private readonly Dictionary<ulong, RaidSession> explosiveToSession = new Dictionary<ulong, RaidSession>();
        private readonly Dictionary<ulong, RewardCrateRecord> rewardCrates = new Dictionary<ulong, RewardCrateRecord>();
        private readonly List<GraceSession> graceSessions = new List<GraceSession>();
        private readonly HashSet<ulong> queuedFlareEntities = new HashSet<ulong>();
        private readonly HashSet<ulong> hudPlayers = new HashSet<ulong>();

        private readonly Collider[] overlapBuffer = new Collider[48];
        private readonly RaycastHit[] rayBuffer = new RaycastHit[32];

        private Timer mainTickTimer;
        private Timer saveTimer;
        private int layerMaskWorld;
        private int layerMaskWorldTerrain;
        private int layerMaskStructure;
        private int layerMaskStructureWorld;

        #region Configuration

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public int MaxConcurrentRaids = 2;
            public float PrepCountdownSeconds = 30f;
            public float WaveBreatherSeconds = 8f;
            public float GlobalExplosiveStaggerSeconds = 0.6f;
            public float RocketeerPlayerTargetChance = 0.35f;
            public float DefenderMaxDistanceMeters = 100f;
            public float DefenderAbsentFailSeconds = 90f;
            public float TcCooldownSeconds = 1800f;
            public float PlayerCooldownSeconds = 120f;
            public float RewardCrateProtectSeconds = 1200f;
            public float RewardCrateDespawnSeconds = 1200f;
            public float RaiderCorpseDespawnSeconds = 20f;
            public float SpilledLootProtectSeconds = 1200f;
            public bool BlockBuildDuringCombat = true;
            public bool BlockRemoverDuringCombat = true;
            public float SaveIntervalSeconds = 120f;
            public MarkerConfig Marker = new MarkerConfig();
            public ValidationConfig Validation = new ValidationConfig();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<TierConfig> Tiers = DefaultTiers();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, DropSourceConfig> EventDropSources = DefaultDropSources();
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
            public string NameZh = "T1 初级攻防";
            public string NameEn = "T1 Light Assault";
            public string NameRu = "T1 Лёгкий штурм";
            public string FlareNameZh = "RaidMe 抄家信号弹 [T1]";
            public string FlareNameEn = "RaidMe Flare [T1]";
            public string FlareNameRu = "Сигнальная шашка RaidMe [T1]";
            public string NextTierKey = "t2";
            public float BonusSameTierChance = 0f;
            public string BonusExtraTierKey = "";
            public float BonusExtraTierChance = 0f;
            public float MaxDurationSeconds = 900f;
            public float NormalHp = 150f;
            public float HeavyHp = 280f;
            public float BreacherHp = 180f;
            public float RocketeerHp = 160f;
            public string BreacherExplosive = "satchel"; // "satchel" or "c4"
            public float ExplosiveFuseSeconds = 9f;
            public float SatchelDudChance = 0.05f;
            public float ExplosiveDamageScale = 1.0f;
            public float RocketDamageScale = 0.8f;
            public float C4CooldownSeconds = 12f;
            public float RocketCooldownSeconds = 16f;
            public float RocketSpeed = 36f;
            public float BreacherStuckFallbackSeconds = 10f;
            public double RewardCatCoins = 400;
            public double RewardXp = 350;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> AssaultWeapons = new List<string> { "smg.thompson", "smg.mp5" };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> HeavyWeapons = new List<string> { "rifle.lr300", "shotgun.spas12" };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<WaveConfig> Waves = new List<WaveConfig>();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<LootEntryConfig> GuaranteedLoot = new List<LootEntryConfig>();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<LootEntryConfig> BonusLootPool = new List<LootEntryConfig>();

            public int BonusLootRolls = 3;
        }

        private sealed class WaveConfig
        {
            public int Assault = 4;
            public int Heavy = 0;
            public int Breacher = 2;
            public int Rocketeer = 0;
        }

        private sealed class LootEntryConfig
        {
            public string Kind = "vanilla"; // "vanilla" or "zaopills"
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
            public float Chance = 0.08f;
        }

        private static List<TierConfig> DefaultTiers()
        {
            return new List<TierConfig>
            {
                new TierConfig
                {
                    Key = "t1",
                    SkinId = 78802410301UL,
                    NameZh = "T1 初级攻防",
                    NameEn = "T1 Light Assault",
                    NameRu = "T1 Лёгкий штурм",
                    FlareNameZh = "RaidMe 抄家信号弹 [T1]",
                    FlareNameEn = "RaidMe Flare [T1]",
                    FlareNameRu = "Сигнальная шашка RaidMe [T1]",
                    NextTierKey = "t2",
                    MaxDurationSeconds = 900f,
                    NormalHp = 150f,
                    HeavyHp = 300f,
                    BreacherHp = 200f,
                    RocketeerHp = 180f,
                    BreacherExplosive = "satchel",
                    ExplosiveFuseSeconds = 8.5f,
                    SatchelDudChance = 0.05f,
                    ExplosiveDamageScale = 1.0f,
                    RocketDamageScale = 0.85f,
                    C4CooldownSeconds = 8f,
                    RocketCooldownSeconds = 9f,
                    RocketSpeed = 36f,
                    BreacherStuckFallbackSeconds = 6f,
                    RewardCatCoins = 400,
                    RewardXp = 350,
                    AssaultWeapons = new List<string> { "smg.thompson", "smg.mp5", "rifle.semiauto" },
                    HeavyWeapons = new List<string> { "shotgun.spas12", "rifle.lr300" },
                    Waves = new List<WaveConfig>
                    {
                        new WaveConfig { Assault = 1, Heavy = 0, Breacher = 3, Rocketeer = 1 },
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 3, Rocketeer = 2 }
                    },
                    GuaranteedLoot = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "metal.refined", MinAmount = 45, MaxAmount = 75, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "explosive.satchel", MinAmount = 4, MaxAmount = 6, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q2", MinAmount = 12, MaxAmount = 18, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q3", MinAmount = 5, MaxAmount = 8, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_algae", MinAmount = 3, MaxAmount = 5, Chance = 0.85f }
                    },
                    BonusLootPool = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.lr300", MinAmount = 1, MaxAmount = 1, Weight = 18 },
                        new LootEntryConfig { Kind = "vanilla", Id = "smg.mp5", MinAmount = 1, MaxAmount = 1, Weight = 24 },
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.bolt", MinAmount = 1, MaxAmount = 1, Weight = 15 },
                        new LootEntryConfig { Kind = "vanilla", Id = "ammo.rifle.explosive", MinAmount = 60, MaxAmount = 100, Weight = 22 },
                        new LootEntryConfig { Kind = "vanilla", Id = "techparts", MinAmount = 6, MaxAmount = 12, Weight = 25 },
                        new LootEntryConfig { Kind = "zaopills", Id = "adrenaline.q2", MinAmount = 1, MaxAmount = 2, Weight = 18 },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_mid.q3", MinAmount = 1, MaxAmount = 2, Weight = 16 }
                    },
                    BonusLootRolls = 3
                },
                new TierConfig
                {
                    Key = "t2",
                    SkinId = 78802410302UL,
                    NameZh = "T2 中级攻防",
                    NameEn = "T2 Heavy Breach",
                    NameRu = "T2 Усиленный штурм",
                    FlareNameZh = "RaidMe 抄家信号弹 [T2]",
                    FlareNameEn = "RaidMe Flare [T2]",
                    FlareNameRu = "Сигнальная шашка RaidMe [T2]",
                    NextTierKey = "t3",
                    MaxDurationSeconds = 1080f,
                    NormalHp = 220f,
                    HeavyHp = 400f,
                    BreacherHp = 280f,
                    RocketeerHp = 240f,
                    BreacherExplosive = "c4",
                    ExplosiveFuseSeconds = 9.5f,
                    ExplosiveDamageScale = 0.90f,
                    RocketDamageScale = 0.95f,
                    C4CooldownSeconds = 9f,
                    RocketCooldownSeconds = 7.5f,
                    RocketSpeed = 38f,
                    BreacherStuckFallbackSeconds = 6f,
                    RewardCatCoins = 900,
                    RewardXp = 750,
                    AssaultWeapons = new List<string> { "smg.mp5", "rifle.lr300", "rifle.ak" },
                    HeavyWeapons = new List<string> { "rifle.ak", "lmg.m249" },
                    Waves = new List<WaveConfig>
                    {
                        new WaveConfig { Assault = 1, Heavy = 0, Breacher = 3, Rocketeer = 2 },
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 3, Rocketeer = 3 },
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 3, Rocketeer = 3 }
                    },
                    GuaranteedLoot = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "lmg.m249", MinAmount = 1, MaxAmount = 1, Chance = 0.45f },
                        new LootEntryConfig { Kind = "vanilla", Id = "metal.refined", MinAmount = 80, MaxAmount = 130, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "explosive.timed", MinAmount = 2, MaxAmount = 3, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "ammo.rocket.basic", MinAmount = 3, MaxAmount = 5, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q3", MinAmount = 10, MaxAmount = 15, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_algae", MinAmount = 6, MaxAmount = 10, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "neural_catalyst", MinAmount = 1, MaxAmount = 3, Chance = 0.90f }
                    },
                    BonusLootPool = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.ak", MinAmount = 1, MaxAmount = 1, Weight = 22 },
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.lr300", MinAmount = 1, MaxAmount = 1, Weight = 22 },
                        new LootEntryConfig { Kind = "vanilla", Id = "rifle.l96", MinAmount = 1, MaxAmount = 1, Weight = 12 },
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
                    NameZh = "T3 高级攻防",
                    NameEn = "T3 Siege Division",
                    NameRu = "T3 Осадный дивизион",
                    FlareNameZh = "RaidMe 抄家信号弹 [T3]",
                    FlareNameEn = "RaidMe Flare [T3]",
                    FlareNameRu = "Сигнальная шашка RaidMe [T3]",
                    NextTierKey = "t4",
                    MaxDurationSeconds = 1200f,
                    NormalHp = 280f,
                    HeavyHp = 550f,
                    BreacherHp = 380f,
                    RocketeerHp = 320f,
                    BreacherExplosive = "c4",
                    ExplosiveFuseSeconds = 9.5f,
                    ExplosiveDamageScale = 1.05f,
                    RocketDamageScale = 1.05f,
                    C4CooldownSeconds = 8f,
                    RocketCooldownSeconds = 6.5f,
                    RocketSpeed = 40f,
                    BreacherStuckFallbackSeconds = 6f,
                    RewardCatCoins = 2000,
                    RewardXp = 1500,
                    AssaultWeapons = new List<string> { "rifle.lr300", "rifle.ak" },
                    HeavyWeapons = new List<string> { "rifle.ak", "lmg.m249" },
                    Waves = new List<WaveConfig>
                    {
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 3, Rocketeer = 3 },
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 4, Rocketeer = 3 },
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 4, Rocketeer = 4 }
                    },
                    GuaranteedLoot = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "lmg.m249", MinAmount = 1, MaxAmount = 2, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "metal.refined", MinAmount = 150, MaxAmount = 220, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "explosive.timed", MinAmount = 3, MaxAmount = 4, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "ammo.rocket.basic", MinAmount = 6, MaxAmount = 8, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q4", MinAmount = 8, MaxAmount = 12, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_algae", MinAmount = 10, MaxAmount = 15, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "neural_catalyst", MinAmount = 3, MaxAmount = 5, Chance = 1.0f }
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
                    BonusLootRolls = 4
                },
                new TierConfig
                {
                    Key = "t4",
                    SkinId = 78802410304UL,
                    NameZh = "T4 终极强拆",
                    NameEn = "T4 Total Demolition",
                    NameRu = "T4 Тотальный снос",
                    FlareNameZh = "RaidMe 抄家信号弹 [T4]",
                    FlareNameEn = "RaidMe Flare [T4]",
                    FlareNameRu = "Сигнальная шашка RaidMe [T4]",
                    NextTierKey = "",
                    BonusSameTierChance = 0.15f,
                    BonusExtraTierKey = "t3",
                    BonusExtraTierChance = 0.35f,
                    MaxDurationSeconds = 1500f,
                    NormalHp = 360f,
                    HeavyHp = 750f,
                    BreacherHp = 550f,
                    RocketeerHp = 450f,
                    BreacherExplosive = "c4",
                    ExplosiveFuseSeconds = 8.5f,
                    ExplosiveDamageScale = 1.20f,
                    RocketDamageScale = 1.20f,
                    C4CooldownSeconds = 7f,
                    RocketCooldownSeconds = 5.5f,
                    RocketSpeed = 42f,
                    BreacherStuckFallbackSeconds = 5.5f,
                    RewardCatCoins = 4500,
                    RewardXp = 3000,
                    AssaultWeapons = new List<string> { "rifle.ak", "rifle.lr300" },
                    HeavyWeapons = new List<string> { "lmg.m249", "rifle.ak" },
                    Waves = new List<WaveConfig>
                    {
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 4, Rocketeer = 3 },
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 4, Rocketeer = 4 },
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 5, Rocketeer = 4 },
                        new WaveConfig { Assault = 0, Heavy = 1, Breacher = 5, Rocketeer = 4 }
                    },
                    GuaranteedLoot = new List<LootEntryConfig>
                    {
                        new LootEntryConfig { Kind = "vanilla", Id = "lmg.m249", MinAmount = 2, MaxAmount = 3, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "metal.refined", MinAmount = 250, MaxAmount = 350, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "explosive.timed", MinAmount = 5, MaxAmount = 6, Chance = 1.0f },
                        new LootEntryConfig { Kind = "vanilla", Id = "ammo.rocket.basic", MinAmount = 10, MaxAmount = 12, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "plant_base.q4", MinAmount = 16, MaxAmount = 24, Chance = 1.0f },
                        new LootEntryConfig { Kind = "zaopills", Id = "blue_algae", MinAmount = 16, MaxAmount = 24, Chance = 1.0f },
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
                        new LootEntryConfig { Kind = "zaopills", Id = "overtime_brew", MinAmount = 2, MaxAmount = 3, Weight = 14 }
                    },
                    BonusLootRolls = 5
                }
            };
        }

        private static Dictionary<string, DropSourceConfig> DefaultDropSources()
        {
            return new Dictionary<string, DropSourceConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["monument_beast.t2"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.08f },
                ["roaming_boss"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.12f },
                ["dome"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.12f },
                ["convoy.normal"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.08f },
                ["convoy.elite"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.12f },
                ["convoy.heavy"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.15f },
                ["convoy.hell"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.20f },
                ["train.normal"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.08f },
                ["train.elite"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.12f },
                ["train.heavy"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.15f },
                ["train.hell"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.20f },
                ["raid.easy"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.04f },
                ["raid.normal"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.07f },
                ["raid.hard"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.12f },
                ["raid.expert"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.15f },
                ["raid.nightmare"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.22f },
                ["raid.public.normal"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.03f },
                ["raid.public.hard"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.06f },
                ["raid.public.expert"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.08f },
                ["raid.public.nightmare"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.12f },
                ["oilrig.hard"] = new DropSourceConfig { Enabled = true, TierKey = "t1", Chance = 0.10f },
                ["oilrig.elite"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.10f },
                ["animal_boss"] = new DropSourceConfig { Enabled = true, TierKey = "t2", Chance = 0.10f }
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

        #region Persistence (Three-State Save Lock)

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<ulong, long> TcCooldownUntil = new Dictionary<ulong, long>();
            public Dictionary<ulong, long> PlayerCooldownUntil = new Dictionary<ulong, long>();
            public Dictionary<ulong, List<string>> PendingRefunds = new Dictionary<ulong, List<string>>();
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
                if (GiveFlareToPlayer(player, tier, 1, allowDrop: false))
                {
                    delivered++;
                }
                else
                {
                    remaining.Add(tier.Key);
                }
            }

            if (remaining.Count == 0)
            {
                store.PendingRefunds.Remove(player.userID);
            }
            else
            {
                store.PendingRefunds[player.userID] = remaining;
            }
            dirty = true;

            if (delivered > 0)
            {
                SendReply(player, Msg(player, "PendingRefundDelivered", delivered));
            }
        }

        #endregion

        #region Runtime Models

        private enum RaidPhase
        {
            Countdown,
            Active,
            WaveBreather
        }

        private enum RaiderRole
        {
            Assault,
            Heavy,
            Breacher,
            Rocketeer
        }

        private sealed class RaiderUnit
        {
            public ulong NetId;
            public ScientistNPC Npc;
            public RaiderRole Role;
            public float NextExplosiveAt;
            public Vector3 LastProgressPos;
            public float LastProgressAt;
            public float SpawnedAt;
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
            public float RaidTimeoutAt;
            public int CurrentWaveIndex;
            public float NextWaveAt;
            public float NextGlobalExplosiveAt;
            public float AbsentSince;
            public bool AbsentWarned;
            public string MarkerId;
            public readonly Dictionary<ulong, RaiderUnit> AliveRaiders = new Dictionary<ulong, RaiderUnit>();
            public readonly HashSet<ulong> AllRaiderIds = new HashSet<ulong>();
            public readonly HashSet<ulong> ExplosiveIds = new HashSet<ulong>();
            public readonly List<TimedExplosive> LiveExplosives = new List<TimedExplosive>();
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
                saveTimer?.Destroy();
                saveTimer = null;

                var sessions = new List<RaidSession>(activeSessions.Values);
                for (int i = 0; i < sessions.Count; i++)
                {
                    RaidSession s = sessions[i];
                    try
                    {
                        QueueOfflineRefund(s.OwnerId, s.Tier.Key);
                        CleanupSessionEntities(s);
                    }
                    catch (Exception ex)
                    {
                        PrintError("Error cleaning RaidMe session on Unload: " + ex.Message);
                    }
                }
                activeSessions.Clear();
                tcToSession.Clear();
                raiderToSession.Clear();
                explosiveToSession.Clear();
                graceSessions.Clear();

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
                    if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, HudName);
                }
                hudPlayers.Clear();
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

        private void RebuildTierLookup()
        {
            tiersByKey.Clear();
            tiersBySkin.Clear();
            if (config?.Tiers == null) return;
            for (int i = 0; i < config.Tiers.Count; i++)
            {
                TierConfig t = config.Tiers[i];
                if (t == null || string.IsNullOrWhiteSpace(t.Key) || t.SkinId == 0UL) continue;
                tiersByKey[t.Key.Trim()] = t;
                tiersBySkin[t.SkinId] = t;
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
                if (m == null || !m.shouldDisplayOnMap) continue;
                monumentPositions.Add(m.transform.position);
            }
        }

        private TierConfig FindTierByKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            return tiersByKey.TryGetValue(key.Trim(), out TierConfig tier) ? tier : null;
        }

        private TierConfig FindTierBySkin(ulong skin)
        {
            if (skin == 0UL) return null;
            return tiersBySkin.TryGetValue(skin, out TierConfig tier) ? tier : null;
        }

        #endregion

        #region Localization (Follows Client Language Only)

        private string ResolveLang(string userId)
        {
            string code = string.IsNullOrEmpty(userId) ? "zh-CN" : (lang.GetLanguage(userId) ?? "en");
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            return "en";
        }

        private string ResolveLang(BasePlayer player)
        {
            return player == null ? "zh-CN" : ResolveLang(player.UserIDString);
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string langCode = ResolveLang(player);
            string raw = lang.GetMessageByLanguage(key, this, langCode);
            if (string.IsNullOrEmpty(raw)) raw = lang.GetMessageByLanguage(key, this, "en");
            if (string.IsNullOrEmpty(raw)) return key;
            return args == null || args.Length == 0 ? raw : string.Format(CultureInfo.InvariantCulture, raw, args);
        }

        private string MsgForLang(string langCode, string key, params object[] args)
        {
            string raw = lang.GetMessageByLanguage(key, this, langCode);
            if (string.IsNullOrEmpty(raw)) raw = lang.GetMessageByLanguage(key, this, "en");
            if (string.IsNullOrEmpty(raw)) return key;
            return args == null || args.Length == 0 ? raw : string.Format(CultureInfo.InvariantCulture, raw, args);
        }

        private string TierDisplayName(TierConfig tier, string langCode)
        {
            if (tier == null) return string.Empty;
            if (langCode == "zh-CN") return tier.NameZh;
            if (langCode == "ru") return tier.NameRu;
            return tier.NameEn;
        }

        private string FlareDisplayName(TierConfig tier, string langCode)
        {
            if (tier == null) return string.Empty;
            if (langCode == "zh-CN") return tier.FlareNameZh;
            if (langCode == "ru") return tier.FlareNameRu;
            return tier.FlareNameEn;
        }

        private static string NeutralFlareName(TierConfig tier)
        {
            return tier == null ? "RaidMe Flare" : $"{tier.FlareNameZh} / {tier.FlareNameEn}";
        }

        private void RegisterMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Disabled"] = "RaidMe base-defense drills are currently disabled.",
                ["DataLocked"] = "RaidMe is temporarily paused while data is being verified. Try again later.",
                ["NoPermission"] = "You do not have permission to start a RaidMe drill.",
                ["MaxConcurrent"] = "Too many RaidMe drills are already active ({0}/{1}). Try again shortly.",
                ["AlreadyInRaid"] = "You or your team already have an active RaidMe drill.",
                ["NeedAuthorizedTc"] = "Throw the RaidMe flare inside a base where you are authorized on the Tool Cupboard.",
                ["TcAlreadyActive"] = "This base already has an active RaidMe drill.",
                ["TcOnCooldown"] = "This base is on RaidMe cooldown ({0} remaining). Build another defensive fort or wait.",
                ["PlayerOnCooldown"] = "Your RaidMe cooldown has {0} remaining.",
                ["TooFewFoundations"] = "Base needs at least {0} foundations connected to the Tool Cupboard (found {1}).",
                ["TooManyFoundations"] = "Base has too many foundations ({0}/{1} max) for a RaidMe drill.",
                ["BlockedBuildSite"] = "RaidMe cannot be started on floating islands, sea islands, or special build sites.",
                ["TooCloseMonument"] = "Base is too close to a monument or safe zone (need at least {0}m clearance).",
                ["InvalidRockOverlap"] = "Foundations cannot overlap large rocks, cliffs, or steep rock ledges.",
                ["InvalidCave"] = "RaidMe cannot be started underground or inside caves.",
                ["InvalidUnderwater"] = "RaidMe cannot be started on underwater or submerged foundations.",
                ["InvalidSky"] = "Foundations are too high above terrain (max {0}m). Floating or elevated sky bases are not allowed.",
                ["NoSpawnPerimeter"] = "Not enough walkable land around this base for raiders to approach (need {0} perimeter entry points).",
                ["FlareRefunded"] = "RaidMe flare returned to your inventory.",
                ["CountdownWarning"] = "<color=#F28C52>[Ministry of Peace]</color> {0} raiders will arrive in {1}s to assault this base! Enemies breach with rockets and explosives — if storage rooms are breached, boxes and loot take real blast damage (neighbors and passersby are safe). Run <color=#FABD2F>/raidme cancel</color> before countdown ends to abort and refund the flare.",
                ["CountdownTick"] = "<color=#FABD2F>[RaidMe]</color> Assault begins in {0}s. Run /raidme cancel to abort and refund the flare.",
                ["Cancelled"] = "<color=#FABD2F>[RaidMe]</color> Drill cancelled during countdown. Your {0} flare has been refunded.",
                ["CancelNotFound"] = "You have no active RaidMe countdown to cancel.",
                ["CancelLocked"] = "Combat has already started — this RaidMe drill can no longer be cancelled.",
                ["BroadcastStart"] = "<color=#F28C52>[Ministry of Peace]</color> {0} triggered a {1} RaidMe assault! Raiders are breaching the base with explosives.",
                ["WaveSpawned"] = "<color=#FABD2F>[RaidMe]</color> Wave {0}/{1} has arrived ({2} raiders). Defend the Tool Cupboard and foundations!",
                ["WaveCleared"] = "<color=#FABD2F>[RaidMe]</color> Wave {0}/{1} eliminated! Next wave arrives in {2}s.",
                ["BlockBuildCombat"] = "Cannot place new building structures during active RaidMe combat (repairing is still allowed).",
                ["BlockRemoveCombat"] = "Cannot use the remove tool during active RaidMe combat.",
                ["AbsentWarning"] = "<color=#FABD2F>[RaidMe]</color> No defenders near the base! Return within {0}s or the drill will fail.",
                ["VictoryDefender"] = "<color=#F28C52>[Ministry of Peace]</color> Victory! All waves eliminated. An unlocked reward crate has been dropped near your base (+{0} Cat Coins, +{1} XP).",
                ["BroadcastVictory"] = "<color=#F28C52>[Ministry of Peace]</color> {0}'s team survived a {1} RaidMe assault and secured the reward crate!",
                ["LossTcDestroyed"] = "<color=#F28C52>[Ministry of Peace]</color> Drill failed: Tool Cupboard destroyed. Raiders are withdrawing.",
                ["LossFoundationsGone"] = "<color=#F28C52>[Ministry of Peace]</color> Drill failed: all snapshotted foundations were destroyed.",
                ["LossTimeout"] = "<color=#F28C52>[Ministry of Peace]</color> Drill failed: time limit expired before all waves were cleared.",
                ["LossAbandoned"] = "<color=#F28C52>[Ministry of Peace]</color> Drill failed: all defenders stayed away from the base for too long.",
                ["BroadcastLoss"] = "<color=#F28C52>[Ministry of Peace]</color> {0}'s {1} RaidMe defense fell ({2}).",
                ["LossReasonTc"] = "TC destroyed",
                ["LossReasonFoundations"] = "base levelled",
                ["LossReasonTimeout"] = "time expired",
                ["LossReasonAbandoned"] = "abandoned",
                ["PendingRefundDelivered"] = "<color=#FABD2F>[RaidMe]</color> Refunded {0} flare(s) from an interrupted drill or pending delivery.",
                ["EventDropReceived"] = "<color=#FABD2F>[RaidMe]</color> Lucky drop! You received {0}.",
                ["HudCountdownTitle"] = "RAIDME · PREP {0}s",
                ["HudCountdownSub"] = "{0} | /raidme cancel to abort",
                ["HudCombatTitle"] = "RAIDME · {0} · WAVE {1}/{2}",
                ["HudCombatSub"] = "Raiders {0} | TC {1} | Fnd {2}/{3} | {4}",
                ["HudBreatherSub"] = "Next wave in {0}s | TC {1} | Fnd {2}/{3}",
                ["HelpText"] = "RaidMe Base Defense:\n• Throw a RaidMe flare [T1-T4] inside your authorized TC base to start a 30s prep countdown.\n• /raidme cancel — cancel & refund during the 30s countdown.\n• /raidme status — view active drills and your cooldown."
            }, this, "en");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Disabled"] = "RaidMe 守家演习当前未开启。",
                ["DataLocked"] = "RaidMe 数据正在核对中，暂时暂停发起，请稍后再试。",
                ["NoPermission"] = "你没有权限发起 RaidMe 守家演习。",
                ["MaxConcurrent"] = "全服同时进行的 RaidMe 演习已达上限（{0}/{1}），请稍后再试。",
                ["AlreadyInRaid"] = "你或你的队伍当前已有正在进行的 RaidMe 演习。",
                ["NeedAuthorizedTc"] = "请在已授权领地柜（TC）的自家基地内投掷 RaidMe 信号弹。",
                ["TcAlreadyActive"] = "该基地当前已有正在进行的 RaidMe 演习。",
                ["TcOnCooldown"] = "该基地仍在 RaidMe 冷却中（剩余 {0}）。可以换另一座据点发起，或等待冷却结束。",
                ["PlayerOnCooldown"] = "你的个人 RaidMe 冷却剩余 {0}。",
                ["TooFewFoundations"] = "据点至少需要 {0} 块与领地柜相连的地基（当前 {1} 块）。",
                ["TooManyFoundations"] = "据点地基数量超过演习上限（当前 {0}，上限 {1}）。",
                ["BlockedBuildSite"] = "不能在浮空岛、海岛等特殊建筑点上发起 RaidMe。",
                ["TooCloseMonument"] = "据点距离纪念碑或安全区过近（需至少相距 {0} 米）。",
                ["InvalidRockOverlap"] = "地基不能与大石头、岩体或悬崖峭壁交叠，请换平地据点。",
                ["InvalidCave"] = "不能在地下或洞穴据点发起 RaidMe。",
                ["InvalidUnderwater"] = "不能在水下或浸水地基上发起 RaidMe。",
                ["InvalidSky"] = "地基离地过高（最高允许 {0} 米），禁止空中或悬空据点。",
                ["NoSpawnPerimeter"] = "据点周围可通行陆地不足，攻城部队无法进场（至少需要 {0} 处外围刷新点）。",
                ["FlareRefunded"] = "RaidMe 信号弹已原样退回背包。",
                ["CountdownWarning"] = "<color=#F28C52>[和平部]</color> 演习预警：{0} 拆迁队将在 {1} 秒后抵达强攻本基地！敌人会使用火箭筒与炸药破墙，若仓库被炸破，箱子与物资也会承受真实爆炸溅射伤害（邻近基地与路人免伤）。倒计时结束前输入 <color=#FABD2F>/raidme cancel</color> 可取消并退回信号弹；开战后无法中止。",
                ["CountdownTick"] = "<color=#FABD2F>[RaidMe]</color> 距离强攻开始还有 {0} 秒，输入 /raidme cancel 可取消并退回信号弹。",
                ["Cancelled"] = "<color=#FABD2F>[RaidMe]</color> 演习已在倒计时内取消，{0} 已退回背包。",
                ["CancelNotFound"] = "你当前没有处于准备倒计时中的 RaidMe 演习。",
                ["CancelLocked"] = "战斗已经打响，无法取消本次 RaidMe 演习。",
                ["BroadcastStart"] = "<color=#F28C52>[和平部]</color> {0} 触发了 {1} RaidMe 守家演习！重装拆迁队正携爆炸物强攻据点。",
                ["WaveSpawned"] = "<color=#FABD2F>[RaidMe]</color> 第 {0}/{1} 波敌人已抵达（{2} 名），守住领地柜与地基！",
                ["WaveCleared"] = "<color=#FABD2F>[RaidMe]</color> 第 {0}/{1} 波已清剿！下一波将在 {2} 秒后抵达。",
                ["BlockBuildCombat"] = "交战期间禁止新建建筑结构（允许正常用锤子修墙）。",
                ["BlockRemoveCombat"] = "交战期间禁止使用拆除工具。",
                ["AbsentWarning"] = "<color=#FABD2F>[RaidMe]</color> 据点附近无防守队员！请在 {0} 秒内返回，否则将判负撤退。",
                ["VictoryDefender"] = "<color=#F28C52>[和平部]</color> 守家成功！已全歼敌军，解锁密码箱已空投在据点附近（+{0} 猫币，+{1} 经验）。",
                ["BroadcastVictory"] = "<color=#F28C52>[和平部]</color> {0} 小队扛住了 {1} RaidMe 强拆攻势，拿下了演习密码箱！",
                ["LossTcDestroyed"] = "<color=#F28C52>[和平部]</color> 防守失败：领地柜已被摧毁，拆迁队撤离。",
                ["LossFoundationsGone"] = "<color=#F28C52>[和平部]</color> 防守失败：登记的地基已全部被炸毁。",
                ["LossTimeout"] = "<color=#F28C52>[和平部]</color> 防守失败：超出时限未能清空全部波次。",
                ["LossAbandoned"] = "<color=#F28C52>[和平部]</color> 防守失败：防守队员长时间离开据点范围。",
                ["BroadcastLoss"] = "<color=#F28C52>[和平部]</color> {0} 的 {1} RaidMe 守家演习失守（{2}）。",
                ["LossReasonTc"] = "领地柜被毁",
                ["LossReasonFoundations"] = "地基全毁",
                ["LossReasonTimeout"] = "超时未清完",
                ["LossReasonAbandoned"] = "全员脱战",
                ["PendingRefundDelivered"] = "<color=#FABD2F>[RaidMe]</color> 已为你补发 {0} 根待领取的 RaidMe 信号弹。",
                ["EventDropReceived"] = "<color=#FABD2F>[RaidMe]</color> 额外掉落！你获得了 {0}。",
                ["HudCountdownTitle"] = "RAIDME · 准备倒计时 {0}s",
                ["HudCountdownSub"] = "{0} | 输入 /raidme cancel 可取消退弹",
                ["HudCombatTitle"] = "RAIDME · {0} · 第 {1}/{2} 波",
                ["HudCombatSub"] = "余敌 {0} | 领地柜 {1} | 地基 {2}/{3} | {4}",
                ["HudBreatherSub"] = "下波 {0}s | 领地柜 {1} | 地基 {2}/{3}",
                ["HelpText"] = "RaidMe 守家演习：\n• 在已授权领地柜的陆地据点投掷 RaidMe 信号弹 [T1-T4]，进入 30 秒预警倒计时。\n• /raidme cancel —— 倒计时内取消并退还信号弹。\n• /raidme status —— 查看当前演习与冷却状态。"
            }, this, "zh-CN");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Disabled"] = "Учения RaidMe сейчас отключены.",
                ["DataLocked"] = "RaidMe временно приостановлен на время проверки данных.",
                ["NoPermission"] = "У вас нет прав для запуска RaidMe.",
                ["MaxConcurrent"] = "Достигнут лимит одновременных штурмов RaidMe ({0}/{1}).",
                ["AlreadyInRaid"] = "У вас или вашей команды уже идёт штурм RaidMe.",
                ["NeedAuthorizedTc"] = "Бросьте шашку RaidMe на базе с вашим авторизованным шкафом (TC).",
                ["TcAlreadyActive"] = "На этой базе уже идёт штурм RaidMe.",
                ["TcOnCooldown"] = "Перезарядка RaidMe для этой базы: осталось {0}. Постройте другой опорный пункт или подождите.",
                ["PlayerOnCooldown"] = "Ваша личная перезарядка RaidMe: осталось {0}.",
                ["TooFewFoundations"] = "Базе нужно минимум {0} фундаментов при шкафе (найдено {1}).",
                ["TooManyFoundations"] = "Слишком много фундаментов для RaidMe ({0}/{1}).",
                ["BlockedBuildSite"] = "RaidMe нельзя запускать на летающих островах и спецплощадках.",
                ["TooCloseMonument"] = "База слишком близко к монументу или безопасной зоне (нужно минимум {0} м).",
                ["InvalidRockOverlap"] = "Фундаменты не должны пересекаться со скалами и крупными камнями.",
                ["InvalidCave"] = "RaidMe нельзя запускать под землёй или в пещерах.",
                ["InvalidUnderwater"] = "RaidMe нельзя запускать на подводных фундаментах.",
                ["InvalidSky"] = "Фундаменты слишком высоко над землёй (макс. {0} м).",
                ["NoSpawnPerimeter"] = "Вокруг базы недостаточно проходимой суши для подхода отряда (нужно минимум {0} точек).",
                ["FlareRefunded"] = "Шашка RaidMe возвращена в инвентарь.",
                ["CountdownWarning"] = "<color=#F28C52>[Министерство мира]</color> Тревога: отряд {0} начнёт штурм базы через {1} сек.! Враги пробивают стены ракетами и взрывчаткой — при прорыве ящики и лут получат реальный урон (соседи и прохожие защищены). Введите <color=#FABD2F>/raidme cancel</color> до конца отсчёта для отмены и возврата шашки.",
                ["CountdownTick"] = "<color=#FABD2F>[RaidMe]</color> Штурм начнётся через {0} сек. Введите /raidme cancel для отмены.",
                ["Cancelled"] = "<color=#FABD2F>[RaidMe]</color> Штурм отменён во время отсчёта. Шашка {0} возвращена.",
                ["CancelNotFound"] = "У вас нет активного отсчёта RaidMe для отмены.",
                ["CancelLocked"] = "Бой уже начался — отменить RaidMe больше нельзя.",
                ["BroadcastStart"] = "<color=#F28C52>[Министерство мира]</color> {0} запустил штурм RaidMe ({1})! Отряд прорывает базу взрывчаткой.",
                ["WaveSpawned"] = "<color=#FABD2F>[RaidMe]</color> Волна {0}/{1} прибыла ({2} бойцов). Защищайте шкаф и фундаменты!",
                ["WaveCleared"] = "<color=#FABD2F>[RaidMe]</color> Волна {0}/{1} уничтожена! Следующая через {2} сек.",
                ["BlockBuildCombat"] = "Во время боя RaidMe нельзя строить новые конструкции (ремонт киянкой разрешён).",
                ["BlockRemoveCombat"] = "Во время боя RaidMe инструмент удаления отключён.",
                ["AbsentWarning"] = "<color=#FABD2F>[RaidMe]</color> Рядом с базой нет защитников! Вернитесь в течение {0} сек., иначе штурм провален.",
                ["VictoryDefender"] = "<color=#F28C52>[Министерство мира]</color> Победа! Все волны отражены. Открытый ящик сброшен рядом с базой (+{0} монет, +{1} опыта).",
                ["BroadcastVictory"] = "<color=#F28C52>[Министерство мира]</color> Команда {0} выдержала штурм RaidMe ({1}) и забрала наградной ящик!",
                ["LossTcDestroyed"] = "<color=#F28C52>[Министерство мира]</color> Поражение: шкаф уничтожен, отряд отступает.",
                ["LossFoundationsGone"] = "<color=#F28C52>[Министерство мира]</color> Поражение: все фундаменты базы уничтожены.",
                ["LossTimeout"] = "<color=#F28C52>[Министерство мира]</color> Поражение: время на отражение волн истекло.",
                ["LossAbandoned"] = "<color=#F28C52>[Министерство мира]</color> Поражение: защитники покинули зону базы.",
                ["BroadcastLoss"] = "<color=#F28C52>[Министерство мира]</color> Оборона RaidMe ({1}) игрока {0} пала ({2}).",
                ["LossReasonTc"] = "шкаф уничтожен",
                ["LossReasonFoundations"] = "база снесена",
                ["LossReasonTimeout"] = "время вышло",
                ["LossReasonAbandoned"] = "база брошена",
                ["PendingRefundDelivered"] = "<color=#FABD2F>[RaidMe]</color> Выдано {0} ожидающих шашек RaidMe.",
                ["EventDropReceived"] = "<color=#FABD2F>[RaidMe]</color> Редкий трофей! Вы получили {0}.",
                ["HudCountdownTitle"] = "RAIDME · СТАРТ ЧЕРЕЗ {0}с",
                ["HudCountdownSub"] = "{0} | /raidme cancel для отмены",
                ["HudCombatTitle"] = "RAIDME · {0} · ВОЛНА {1}/{2}",
                ["HudCombatSub"] = "Враги {0} | TC {1} | Фунд {2}/{3} | {4}",
                ["HudBreatherSub"] = "След. волна {0}с | TC {1} | Фунд {2}/{3}",
                ["HelpText"] = "Оборона базы RaidMe:\n• Бросьте шашку RaidMe [T1-T4] на базе со своим шкафом (30 сек. отсчёт).\n• /raidme cancel — отмена и возврат во время отсчёта.\n• /raidme status — статус штурмов и перезарядки."
            }, this, "ru");
        }

        private void BroadcastLocalized(string key, Func<string, object[]> argsFactory)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected || p.IsNpc) continue;
                string langCode = ResolveLang(p);
                object[] args = argsFactory != null ? argsFactory(langCode) : Array.Empty<object>();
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
                object[] args = argsFactory != null ? argsFactory(langCode) : Array.Empty<object>();
                p.ChatMessage(MsgForLang(langCode, key, args));
            }
        }

        #endregion

        #region Flare Item Creation, Naming & GUIShop ItemProvider

        private Item CreateFlareItem(TierConfig tier, int amount, BasePlayer owner = null)
        {
            if (tier == null || amount <= 0) return null;
            ItemDefinition def = ItemManager.FindItemDefinition(FlareShortname);
            if (def == null) return null;
            Item item = ItemManager.Create(def, amount, tier.SkinId);
            if (item == null) return null;
            item.name = owner != null ? FlareDisplayName(tier, ResolveLang(owner)) : NeutralFlareName(tier);
            return item;
        }

        private bool GiveFlareToPlayer(BasePlayer player, TierConfig tier, int amount, bool allowDrop)
        {
            if (player == null || tier == null || amount <= 0) return false;
            Item item = CreateFlareItem(tier, amount, player);
            if (item == null) return false;
            if (player.inventory != null && player.inventory.GiveItem(item))
            {
                return true;
            }
            if (allowDrop)
            {
                item.Drop(player.transform.position + Vector3.up * 0.5f, Vector3.up * 1.5f);
                return true;
            }
            item.Remove();
            return false;
        }

        private void ApplyFlareVisual(Item item, BasePlayer owner)
        {
            if (item == null || item.skin == 0UL || item.info?.shortname != FlareShortname) return;
            TierConfig tier = FindTierBySkin(item.skin);
            if (tier == null) return;
            string desired = owner != null ? FlareDisplayName(tier, ResolveLang(owner)) : NeutralFlareName(tier);
            if (!string.Equals(item.name, desired, StringComparison.Ordinal))
            {
                item.name = desired;
                item.MarkDirty();
            }
        }

        private void RefreshPlayerFlareNames(BasePlayer player)
        {
            if (player?.inventory == null) return;
            RefreshContainerFlareNames(player.inventory.containerMain, player);
            RefreshContainerFlareNames(player.inventory.containerBelt, player);
        }

        private void RefreshContainerFlareNames(ItemContainer container, BasePlayer owner)
        {
            if (container?.itemList == null) return;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (item != null && item.skin != 0UL && tiersBySkin.ContainsKey(item.skin))
                {
                    ApplyFlareVisual(item, owner);
                }
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc) return;
            ulong uid = player.userID;
            timer.Once(1.5f, () =>
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected) return;
                RefreshPlayerFlareNames(p);
                FlushPendingRefunds(p);
            });
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            hudPlayers.Remove(player.userID);
        }

        private void OnItemAddedToContainer(ItemContainer container, Item item)
        {
            if (item == null || item.skin == 0UL || !tiersBySkin.ContainsKey(item.skin)) return;
            ApplyFlareVisual(item, container?.GetOwnerPlayer());
        }

        private void OnItemStacked(Item destination, Item source, ItemContainer container)
        {
            if (destination == null || destination.skin == 0UL || !tiersBySkin.ContainsKey(destination.skin)) return;
            ApplyFlareVisual(destination, container?.GetOwnerPlayer());
        }

        private void OnItemDropped(Item item, BaseEntity entity)
        {
            if (item == null || item.skin == 0UL || !tiersBySkin.ContainsKey(item.skin)) return;
            ApplyFlareVisual(item, null);
        }

        private object CanStackItem(Item source, Item target)
        {
            if (source == null || target == null) return null;
            bool srcFlare = source.skin != 0UL && tiersBySkin.ContainsKey(source.skin) && source.info?.shortname == FlareShortname;
            bool dstFlare = target.skin != 0UL && tiersBySkin.ContainsKey(target.skin) && target.info?.shortname == FlareShortname;
            if (!srcFlare && !dstFlare) return null;
            if (!srcFlare || !dstFlare || source.skin != target.skin) return false;
            if (source.blueprintTarget != 0 || target.blueprintTarget != 0 || source.instanceData != null || target.instanceData != null) return false;
            return true;
        }

        private object CanRecycle(Recycler recycler, Item item)
        {
            if (item == null || item.skin == 0UL) return null;
            if (item.info?.shortname == FlareShortname && tiersBySkin.ContainsKey(item.skin))
            {
                return false;
            }
            return null;
        }

        [HookMethod("CanShopBuy")]
        private bool CanShopBuy(string shortname, ulong skin)
        {
            return false; // Sell-only buyback in /shop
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

            var ids = ExtractSteamIds(recipientsObj);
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

        #region Flare Throw Handling & Anti-Cheese Validation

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

            // Ensure this is actually a flare (never collide with other shortnames)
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

            if (!config.Enabled)
            {
                failReason = Msg(player, "Disabled");
                return false;
            }
            if (dataLoadFailed)
            {
                failReason = Msg(player, "DataLocked");
                return false;
            }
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

            // Reject floating / sea / special CatBuildSites
            if (IsInsideBuildSite(tc.transform.position) || IsInsideBuildSite(baseCenter))
            {
                failReason = Msg(player, "BlockedBuildSite");
                return false;
            }

            // Reject monuments & safe zones
            if (IsNearMonumentOrSafeZone(baseCenter, config.Validation.MinMonumentDistanceMeters))
            {
                failReason = Msg(player, "TooCloseMonument", Mathf.RoundToInt(config.Validation.MinMonumentDistanceMeters));
                return false;
            }

            // Validate every foundation + TC against anti-cheese terrain rules
            if (!ValidatePointTerrain(tc.transform.position, tc.transform.rotation, player, out failReason))
            {
                return false;
            }
            for (int i = 0; i < foundations.Count; i++)
            {
                BuildingBlock f = foundations[i];
                if (IsInsideBuildSite(f.transform.position))
                {
                    failReason = Msg(player, "BlockedBuildSite");
                    return false;
                }
                if (!ValidatePointTerrain(f.transform.position, f.transform.rotation, player, out failReason))
                {
                    return false;
                }
            }

            // Pre-validate perimeter walkable spawn points
            List<Vector3> spawnPoints = FindPerimeterSpawnPoints(baseCenter, baseRadius);
            if (spawnPoints.Count < Math.Max(1, config.Validation.MinSpawnPoints))
            {
                failReason = Msg(player, "NoSpawnPerimeter", config.Validation.MinSpawnPoints);
                return false;
            }

            // All checks passed -> create Countdown session!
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
                CountdownEndsAt = Time.realtimeSinceStartup + Mathf.Max(5f, config.PrepCountdownSeconds),
                LastCountdownNotice = Mathf.CeilToInt(config.PrepCountdownSeconds)
            };

            for (int i = 0; i < foundations.Count; i++)
            {
                session.FoundationNetIds.Add(foundations[i].net.ID.Value);
            }

            PopulateSessionParticipants(session, player, tc);

            activeSessions[session.Id] = session;
            tcToSession[tcNetId] = session;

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
            NotifyDefenders(session, "CountdownWarning", l => new object[] { TierDisplayName(tier, l), secs });
            UpdateHudForSession(session);
            Puts($"RaidMe countdown started: {session.Id} tier={tier.Key} owner={player.displayName}({player.userID}) foundations={foundations.Count} spawns={spawnPoints.Count}");
            return true;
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
            catch
            {
                return false;
            }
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
                if (c.GetComponent<TriggerSafeZone>() != null || c.GetComponentInParent<TriggerSafeZone>() != null)
                {
                    return true;
                }
            }
            return false;
        }

        private bool ValidatePointTerrain(Vector3 pos, Quaternion rot, BasePlayer player, out string failReason)
        {
            failReason = string.Empty;
            ValidationConfig v = config.Validation;

            float terrainY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(pos) : pos.y;

            // 1. No underground / below terrain
            if (pos.y < terrainY - v.MaxBelowTerrainMeters)
            {
                failReason = Msg(player, "InvalidCave");
                return false;
            }

            // 2. No sky / floating bases
            if (pos.y > terrainY + v.MaxAboveTerrainMeters)
            {
                failReason = Msg(player, "InvalidSky", v.MaxAboveTerrainMeters.ToString("0.#", CultureInfo.InvariantCulture));
                return false;
            }

            // 3. No cave ceilings above foundation (check World + Terrain layers ONLY, ignores player roofs)
            if (v.SkyClearanceMeters > 1f)
            {
                Vector3 skyOrigin = pos + Vector3.up * 1.25f;
                int skyHits = Physics.RaycastNonAlloc(skyOrigin, Vector3.up, rayBuffer, v.SkyClearanceMeters, layerMaskWorldTerrain, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < skyHits; i++)
                {
                    Collider col = rayBuffer[i].collider;
                    if (col == null) continue;
                    if (IsRockOrTerrainCollider(col))
                    {
                        failReason = Msg(player, "InvalidCave");
                        return false;
                    }
                }
            }

            // 4. No underwater / deep water
            float waterY = GetSafeWaterHeight(pos);
            if (WaterLevel.Test(pos + Vector3.up * 0.2f, true, false) ||
                waterY > pos.y - 0.1f ||
                (waterY > terrainY + v.MaxWaterDepthMeters))
            {
                failReason = Msg(player, "InvalidUnderwater");
                return false;
            }

            // 5. No steep cliff faces
            if (TerrainMeta.HeightMap != null)
            {
                float slope = Vector3.Angle(TerrainMeta.HeightMap.GetNormal(pos), Vector3.up);
                if (slope > v.MaxFoundationSlopeDegrees)
                {
                    failReason = Msg(player, "InvalidRockOverlap");
                    return false;
                }
            }

            // 6. No overlapping large rocks / cliffs / rock formations
            int overlapCount = Physics.OverlapBoxNonAlloc(pos + Vector3.up * 0.45f, new Vector3(1.55f, 1.15f, 1.55f), overlapBuffer, rot, layerMaskWorld, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < overlapCount; i++)
            {
                Collider col = overlapBuffer[i];
                if (col == null) continue;
                if (IsRockOrCliffCollider(col))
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
            // TerrainWaterMap returns ~-500 where no inland water body exists
            return raw > -100f ? Mathf.Max(raw, ocean) : ocean;
        }

        private static bool IsRockOrTerrainCollider(Collider col)
        {
            if (col == null) return false;
            if (col is TerrainCollider) return true;
            return IsRockOrCliffCollider(col);
        }

        private static bool IsRockOrCliffCollider(Collider col)
        {
            if (col == null) return false;
            // Ignore harvestable resource ore nodes and trees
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

        private List<Vector3> FindPerimeterSpawnPoints(Vector3 center, float baseRadius)
        {
            var points = new List<Vector3>();
            ValidationConfig v = config.Validation;
            float minR = Mathf.Max(20f, Mathf.Min(v.MinSpawnDistanceMeters, baseRadius + 14f));
            float maxR = Mathf.Max(minR + 18f, Mathf.Min(v.MaxSpawnDistanceMeters, baseRadius + 40f));

            const int angularSteps = 24;
            float[] ringFactors = { 0.15f, 0.5f, 0.85f, 1.0f };

            int failNav = 0, failWater = 0, failSlope = 0, failStruct = 0, failApproach = 0;

            for (int ring = 0; ring < ringFactors.Length && points.Count < 12; ring++)
            {
                float radius = Mathf.Lerp(minR, maxR, ringFactors[ring]);
                for (int i = 0; i < angularSteps && points.Count < 12; i++)
                {
                    float angle = (i * (Mathf.PI * 2f) / angularSteps) + (ring * 0.13f);
                    float x = center.x + Mathf.Cos(angle) * radius;
                    float z = center.z + Mathf.Sin(angle) * radius;
                    float y = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z)) : center.y;
                    Vector3 raw = new Vector3(x, y + 0.5f, z);

                    if (!TrySampleWalkablePosition(raw, 6f, out Vector3 p))
                    {
                        failNav++;
                        continue;
                    }

                    if (WaterLevel.Test(p + Vector3.up * 0.35f, true, false) || WaterLevel.GetWaterDepth(p, true, false) > 0.45f)
                    {
                        failWater++;
                        continue;
                    }

                    if (TerrainMeta.HeightMap != null)
                    {
                        float ty = TerrainMeta.HeightMap.GetHeight(p);
                        if (Mathf.Abs(p.y - ty) > 4.5f)
                        {
                            failSlope++;
                            continue;
                        }
                        if (Vector3.Angle(TerrainMeta.HeightMap.GetNormal(p), Vector3.up) > v.MaxSpawnSlopeDegrees)
                        {
                            failSlope++;
                            continue;
                        }
                    }

                    // Avoid spawning inside another player's building
                    int hits = Physics.OverlapSphereNonAlloc(p + Vector3.up * 1.0f, 1.6f, overlapBuffer, layerMaskStructure, QueryTriggerInteraction.Ignore);
                    if (hits > 0)
                    {
                        failStruct++;
                        continue;
                    }

                    // Keep points reasonably spread
                    bool tooClose = false;
                    for (int k = 0; k < points.Count; k++)
                    {
                        if (FlatDistance(points[k], p) < 5f) { tooClose = true; break; }
                    }
                    if (tooClose) continue;

                    // Verify approach corridor isn't cut off by deep water or vertical cliff wall
                    Vector3 towardBase = center - p;
                    towardBase.y = 0f;
                    if (towardBase.sqrMagnitude < 1f) continue;
                    Vector3 dir = towardBase.normalized;
                    float approachDist = Mathf.Max(2f, towardBase.magnitude - baseRadius);
                    bool approachBlocked = false;
                    for (int step = 1; step <= 2; step++)
                    {
                        Vector3 mid = p + dir * (approachDist * (step / 3f));
                        if (TerrainMeta.HeightMap != null) mid.y = TerrainMeta.HeightMap.GetHeight(mid);
                        if (WaterLevel.GetWaterDepth(mid, true, false) > 1.2f)
                        {
                            approachBlocked = true;
                            break;
                        }
                        if (TerrainMeta.HeightMap != null && Vector3.Angle(TerrainMeta.HeightMap.GetNormal(mid), Vector3.up) > 52f)
                        {
                            approachBlocked = true;
                            break;
                        }
                    }
                    if (approachBlocked)
                    {
                        failApproach++;
                        continue;
                    }

                    points.Add(p);
                }
            }

            if (points.Count < Math.Max(1, v.MinSpawnPoints))
            {
                Puts($"RaidMe spawn search found {points.Count}/{v.MinSpawnPoints} at {center} (r={baseRadius:0.0}m): noNav={failNav} water={failWater} slope={failSlope} struct={failStruct} approach={failApproach}");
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
                foreach (ulong id in ExtractSteamIds(raw))
                {
                    result.Add(id);
                }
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
            if (raw is ulong single && single.IsSteamId())
            {
                list.Add(single);
                return list;
            }
            if (raw is IEnumerable<ulong> ulongs)
            {
                foreach (ulong id in ulongs)
                {
                    if (id.IsSteamId()) list.Add(id);
                }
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

        #region Combat State Machine & Wave Spawning

        private void TickAllSessions()
        {
            if (unloading) return;
            float rtNow = Time.realtimeSinceStartup;

            // Prune expired grace sessions
            for (int i = graceSessions.Count - 1; i >= 0; i--)
            {
                if (rtNow >= graceSessions[i].ExpiresAt)
                {
                    graceSessions.RemoveAt(i);
                }
            }

            // Prune expired reward crates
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
                        if (rec.Crate != null && !rec.Crate.IsDestroyed && rtNow >= rec.ExpiresAt)
                        {
                            rec.Crate.Kill();
                        }
                        rewardCrates.Remove(kv.Key);
                        CleanupOrphanMarkersIfIdle();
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

            // Combat or WaveBreather loss checks
            if (s.TargetTc == null || s.TargetTc.IsDestroyed)
            {
                EndSessionLoss(s, "LossTcDestroyed", "LossReasonTc");
                return;
            }

            int aliveFoundations = CountAliveFoundations(s);
            if (aliveFoundations <= 0)
            {
                EndSessionLoss(s, "LossFoundationsGone", "LossReasonFoundations");
                return;
            }

            if (rtNow >= s.RaidTimeoutAt)
            {
                EndSessionLoss(s, "LossTimeout", "LossReasonTimeout");
                return;
            }

            // Check defender presence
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

            if (s.Phase == RaidPhase.WaveBreather)
            {
                if (rtNow >= s.NextWaveAt)
                {
                    SpawnWave(s, s.CurrentWaveIndex, rtNow);
                }
                UpdateHudForSession(s);
                return;
            }

            // Active combat wave tick
            TickRaiders(s, rtNow);

            if (s.AliveRaiders.Count == 0)
            {
                int totalWaves = s.Tier.Waves.Count;
                if (s.CurrentWaveIndex + 1 >= totalWaves)
                {
                    EndSessionVictory(s);
                    return;
                }

                s.CurrentWaveIndex++;
                s.Phase = RaidPhase.WaveBreather;
                float breather = Mathf.Max(3f, config.WaveBreatherSeconds);
                s.NextWaveAt = rtNow + breather;
                NotifyDefenders(s, "WaveCleared", _ => new object[] { s.CurrentWaveIndex, totalWaves, Mathf.RoundToInt(breather) });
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

            // Re-snapshot foundations at combat start so anything modified during countdown is accounted for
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

            // Stamp cooldowns once combat actually starts
            if (store != null && !dataLoadFailed)
            {
                long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (config.TcCooldownSeconds > 0f)
                {
                    store.TcCooldownUntil[s.TargetTcNetId] = nowUnix + (long)Mathf.RoundToInt(config.TcCooldownSeconds);
                }
                if (config.PlayerCooldownSeconds > 0f)
                {
                    store.PlayerCooldownUntil[s.OwnerId] = nowUnix + (long)Mathf.RoundToInt(config.PlayerCooldownSeconds);
                }
                dirty = true;
            }

            s.Phase = RaidPhase.Active;
            s.CurrentWaveIndex = 0;
            s.RaidTimeoutAt = rtNow + Mathf.Max(120f, s.Tier.MaxDurationSeconds);

            BroadcastLocalized("BroadcastStart", l => new object[] { s.OwnerName, TierDisplayName(s.Tier, l) });
            SpawnWave(s, 0, rtNow);
            UpdateHudForSession(s);
        }

        private void SpawnWave(RaidSession s, int waveIndex, float rtNow)
        {
            if (s.Tier.Waves == null || waveIndex < 0 || waveIndex >= s.Tier.Waves.Count)
            {
                EndSessionVictory(s);
                return;
            }

            s.Phase = RaidPhase.Active;
            WaveConfig wave = s.Tier.Waves[waveIndex];
            int spawned = 0;
            int spawnCursor = UnityEngine.Random.Range(0, Math.Max(1, s.SpawnPoints.Count));

            spawned += SpawnRoleGroup(s, RaiderRole.Assault, wave.Assault, ref spawnCursor, rtNow);
            spawned += SpawnRoleGroup(s, RaiderRole.Heavy, wave.Heavy, ref spawnCursor, rtNow);
            spawned += SpawnRoleGroup(s, RaiderRole.Breacher, wave.Breacher, ref spawnCursor, rtNow);
            spawned += SpawnRoleGroup(s, RaiderRole.Rocketeer, wave.Rocketeer, ref spawnCursor, rtNow);

            if (spawned == 0)
            {
                PrintWarning($"RaidMe {s.Id} wave {waveIndex + 1} spawned 0 raiders; ending cleanly.");
                EndSessionVictory(s);
                return;
            }

            NotifyDefenders(s, "WaveSpawned", _ => new object[] { waveIndex + 1, s.Tier.Waves.Count, spawned });
        }

        private int SpawnRoleGroup(RaidSession s, RaiderRole role, int count, ref int spawnCursor, float rtNow)
        {
            int spawned = 0;
            for (int i = 0; i < count; i++)
            {
                Vector3 baseSpot = s.SpawnPoints[spawnCursor % s.SpawnPoints.Count];
                spawnCursor++;
                Vector2 jitter = UnityEngine.Random.insideUnitCircle * 2.5f;
                Vector3 pos = baseSpot + new Vector3(jitter.x, 0.2f, jitter.y);
                if (TrySampleWalkablePosition(pos, 3f, out Vector3 snappedSpawn))
                {
                    pos = snappedSpawn;
                }

                ScientistNPC npc = SpawnRaiderNpc(s, role, pos, rtNow);
                if (npc != null) spawned++;
            }
            return spawned;
        }

        private ScientistNPC SpawnRaiderNpc(RaidSession s, RaiderRole role, Vector3 pos, float rtNow)
        {
            string prefab = (role == RaiderRole.Heavy || role == RaiderRole.Breacher)
                ? HeavyScientistPrefab
                : NormalScientistPrefab;

            ScientistNPC npc = GameManager.server.CreateEntity(prefab, pos, Quaternion.identity) as ScientistNPC;
            if (npc == null) return null;

            npc.enableSaving = false;
            npc.Spawn();

            float hp = s.Tier.NormalHp;
            switch (role)
            {
                case RaiderRole.Heavy: hp = s.Tier.HeavyHp; break;
                case RaiderRole.Breacher: hp = s.Tier.BreacherHp; break;
                case RaiderRole.Rocketeer: hp = s.Tier.RocketeerHp; break;
            }
            npc.InitializeHealth(hp, hp);
            npc.displayName = RaiderDisplayName(role);

            EquipRaiderWeapon(npc, s.Tier, role);

            ulong netId = npc.net.ID.Value;
            var unit = new RaiderUnit
            {
                NetId = netId,
                Npc = npc,
                Role = role,
                NextExplosiveAt = rtNow + UnityEngine.Random.Range(2f, 4.5f),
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
                default: return "RaidMe Raider";
            }
        }

        private static void EquipRaiderWeapon(ScientistNPC npc, TierConfig tier, RaiderRole role)
        {
            if (npc?.inventory?.containerBelt == null) return;

            string weaponShortname;
            if (role == RaiderRole.Rocketeer)
            {
                weaponShortname = "rocket.launcher";
            }
            else if (role == RaiderRole.Breacher)
            {
                weaponShortname = string.Equals(tier.BreacherExplosive, "satchel", StringComparison.OrdinalIgnoreCase)
                    ? "explosive.satchel"
                    : "explosive.timed";
            }
            else if (role == RaiderRole.Heavy && tier.HeavyWeapons != null && tier.HeavyWeapons.Count > 0)
            {
                weaponShortname = tier.HeavyWeapons[UnityEngine.Random.Range(0, tier.HeavyWeapons.Count)];
            }
            else if (tier.AssaultWeapons != null && tier.AssaultWeapons.Count > 0)
            {
                weaponShortname = tier.AssaultWeapons[UnityEngine.Random.Range(0, tier.AssaultWeapons.Count)];
            }
            else
            {
                weaponShortname = "smg.mp5";
            }

            Item gun = ItemManager.CreateByName(weaponShortname, 1);
            if (gun == null) return;

            // Replace existing belt weapon cleanly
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
            bool isDemoUnit = unit.Role == RaiderRole.Breacher || unit.Role == RaiderRole.Rocketeer;
            try
            {
                if (npc.Brain.InstanceSpecificDesign == null && npc.Brain.LoadAIDesignAtIndex(0))
                {
                    ProtoBuf.AIDesign design = npc.Brain.AIDesign.ToProto(0);
                    if (isDemoUnit) StripDemoCombatStates(design);
                    else StripRoamStates(design);
                    npc.Brain.InstanceSpecificDesign = design;
                }

                npc.Brain.LoadAIDesignAtIndex(0);
                npc.Brain.Navigator?.PlaceOnNavMesh(2f);
                if (npc.Brain.Navigator != null)
                {
                    npc.Brain.Navigator.CanPathFindToChaseTargetIfNoMovePoint = true;
                }

                if (isDemoUnit)
                {
                    // Demolition specialists ignore rifle-baiting and stay 100% controlled by our breach/rocket AI
                    npc.Brain.SenseRange = 0f;
                    npc.Brain.ListenRange = 0f;
                    npc.Brain.SenseTypes = (EntityType)0;
                    AIStateContainer idle = npc.Brain.AIDesign?.GetFirstStateContainerOfType(AIState.Idle);
                    if (idle != null)
                    {
                        npc.Brain.SwitchToState(AIState.Idle, idle.ID);
                    }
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
                if (sc == null) continue;
                if (sc.state == (int)AIState.Flee || sc.state == (int)AIState.TakeCover)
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
                if (sc == null) continue;
                if (sc.state != (int)AIState.Idle)
                {
                    sc.state = (int)AIState.Idle;
                }
            }
        }

        #endregion

        #region Breacher & Rocketeer AI Controller

        private void TickRaiders(RaidSession s, float rtNow)
        {
            foreach (KeyValuePair<ulong, RaiderUnit> kv in new List<KeyValuePair<ulong, RaiderUnit>>(s.AliveRaiders))
            {
                RaiderUnit unit = kv.Value;
                ScientistNPC npc = unit.Npc;
                if (npc == null || npc.IsDestroyed || npc.IsDead())
                {
                    s.AliveRaiders.Remove(kv.Key);
                    continue;
                }

                Vector3 npcPos = npc.transform.position;

                // Leash & anti-fall recovery
                if (FlatDistance(npcPos, s.BaseCenter) > s.BaseRadius + 75f || WaterLevel.Test(npcPos + Vector3.up * 0.5f, true, false))
                {
                    Vector3 rescue = s.SpawnPoints[UnityEngine.Random.Range(0, s.SpawnPoints.Count)];
                    npc.Brain?.Navigator?.Stop();
                    npc.ServerPosition = rescue;
                    npc.transform.position = rescue;
                    npc.Brain?.Navigator?.PlaceOnNavMesh(2f);
                    npc.SendNetworkUpdate();
                    unit.LastProgressPos = rescue;
                    unit.LastProgressAt = rtNow;
                    continue;
                }

                BasePlayer nearestDefender = FindNearestDefender(s, npcPos);
                if (unit.Role == RaiderRole.Breacher)
                {
                    TickBreacher(s, unit, rtNow);
                }
                else if (unit.Role == RaiderRole.Rocketeer)
                {
                    TickRocketeer(s, unit, nearestDefender, rtNow);
                }
                else
                {
                    if (nearestDefender != null && Vector3.Distance(npcPos, nearestDefender.transform.position) <= 65f)
                    {
                        npc.Brain?.Senses?.Memory?.SetKnown(nearestDefender, npc, null);
                    }
                    TickAssault(s, unit, nearestDefender);
                }
            }
        }

        private void TickAssault(RaidSession s, RaiderUnit unit, BasePlayer nearestDefender)
        {
            ScientistNPC npc = unit.Npc;
            Vector3 npcPos = npc.transform.position;
            if (nearestDefender != null)
            {
                float d = Vector3.Distance(npcPos, nearestDefender.transform.position);
                if (d > 22f)
                {
                    npc.Brain?.Navigator?.SetDestination(nearestDefender.transform.position, BaseNavigator.NavigationSpeed.Fast);
                }
            }
            else
            {
                float distToBase = FlatDistance(npcPos, s.BaseCenter);
                if (distToBase > s.BaseRadius + 10f)
                {
                    npc.Brain?.Navigator?.SetDestination(s.BaseCenter, BaseNavigator.NavigationSpeed.Normal);
                }
            }
        }

        private void TickBreacher(RaidSession s, RaiderUnit unit, float rtNow)
        {
            ScientistNPC npc = unit.Npc;
            Vector3 npcPos = npc.transform.position;

            if (!FindBreachTarget(s, npcPos, preferTurrets: false, out BaseCombatEntity target, out Vector3 aimPoint, out Vector3 hitNormal, out Collider hitCollider))
            {
                return;
            }

            float dist = Vector3.Distance(npcPos, aimPoint);

            if (Vector3.Distance(npcPos, unit.LastProgressPos) >= 1.5f)
            {
                unit.LastProgressPos = npcPos;
                unit.LastProgressAt = rtNow;
            }

            if (dist <= 4.2f)
            {
                unit.LastProgressAt = rtNow;
                if (rtNow >= unit.NextExplosiveAt && rtNow >= s.NextGlobalExplosiveAt)
                {
                    Vector3 faceDir = (aimPoint - (npcPos + Vector3.up * 1.4f));
                    if (faceDir.sqrMagnitude > 0.01f) npc.SetAimDirection(faceDir.normalized);
                    if (PlantBreachExplosive(s, npc, target, aimPoint, hitNormal, hitCollider))
                    {
                        unit.NextExplosiveAt = rtNow + Mathf.Max(4f, s.Tier.C4CooldownSeconds);
                        s.NextGlobalExplosiveAt = rtNow + Mathf.Max(0.25f, config.GlobalExplosiveStaggerSeconds);

                        // Step slightly back after planting
                        Vector3 retreatDir = (npcPos - aimPoint);
                        retreatDir.y = 0f;
                        if (retreatDir.sqrMagnitude > 0.1f)
                        {
                            npc.Brain?.Navigator?.SetDestination(npcPos + retreatDir.normalized * 5f, BaseNavigator.NavigationSpeed.Fast);
                        }
                    }
                }
                return;
            }

            // Anti-stuck rocket fallback if breacher cannot reach the wall in time
            if (rtNow - unit.LastProgressAt >= Mathf.Max(4.5f, s.Tier.BreacherStuckFallbackSeconds) &&
                dist <= 38f &&
                rtNow >= unit.NextExplosiveAt && rtNow >= s.NextGlobalExplosiveAt)
            {
                if (FireRaiderRocket(s, npc, aimPoint))
                {
                    unit.NextExplosiveAt = rtNow + Mathf.Max(4.5f, s.Tier.RocketCooldownSeconds);
                    s.NextGlobalExplosiveAt = rtNow + Mathf.Max(0.25f, config.GlobalExplosiveStaggerSeconds);
                    unit.LastProgressAt = rtNow;
                    return;
                }
            }

            // Advance toward the breach point
            Vector3 approach = aimPoint + hitNormal * 1.4f;
            if (TrySampleWalkablePosition(approach, 4f, out Vector3 approachPos))
            {
                npc.Brain?.Navigator?.SetDestination(approachPos, BaseNavigator.NavigationSpeed.Fast);
            }
            else
            {
                npc.Brain?.Navigator?.SetDestination(s.BaseCenter, BaseNavigator.NavigationSpeed.Fast);
            }
        }

        private void TickRocketeer(RaidSession s, RaiderUnit unit, BasePlayer nearestDefender, float rtNow)
        {
            ScientistNPC npc = unit.Npc;
            Vector3 npcPos = npc.transform.position;
            Vector3 eyePos = npcPos + Vector3.up * 1.55f;

            if (!FindBreachTarget(s, npcPos, preferTurrets: true, out BaseCombatEntity target, out Vector3 aimPoint, out Vector3 hitNormal, out Collider _))
            {
                return;
            }

            // Anti-facetank: if a defender is standing out in the open within 38m, sometimes fire a rocket directly at their feet!
            Vector3 firePoint = aimPoint;
            bool targetingDefender = false;
            if (nearestDefender != null && config.RocketeerPlayerTargetChance > 0f)
            {
                Vector3 defFeet = nearestDefender.transform.position + Vector3.up * 0.25f;
                float defDist = Vector3.Distance(npcPos, defFeet);
                if (defDist >= 4f && defDist <= 38f &&
                    HasClearRocketLine(eyePos, defFeet, nearestDefender) &&
                    UnityEngine.Random.value <= config.RocketeerPlayerTargetChance)
                {
                    firePoint = defFeet;
                    targetingDefender = true;
                }
            }

            float dist = Vector3.Distance(npcPos, aimPoint);
            bool hasLos = targetingDefender || HasClearRocketLine(eyePos, aimPoint, target);

            if ((targetingDefender || dist <= 38f) && hasLos)
            {
                Vector3 lookDir = firePoint - eyePos;
                if (lookDir.sqrMagnitude > 0.01f)
                {
                    npc.SetAimDirection(lookDir.normalized);
                    npc.SetStationaryAimPoint(firePoint);
                }

                if (rtNow >= unit.NextExplosiveAt && rtNow >= s.NextGlobalExplosiveAt)
                {
                    if (FireRaiderRocket(s, npc, firePoint))
                    {
                        unit.NextExplosiveAt = rtNow + Mathf.Max(4f, s.Tier.RocketCooldownSeconds);
                        s.NextGlobalExplosiveAt = rtNow + Mathf.Max(0.25f, config.GlobalExplosiveStaggerSeconds);
                    }
                }

                // Back off slightly if player or wall is very close while continuing to fire rockets
                if (dist < 10f)
                {
                    Vector3 backOff = npcPos - aimPoint;
                    backOff.y = 0f;
                    if (backOff.sqrMagnitude > 0.1f)
                    {
                        npc.Brain?.Navigator?.SetDestination(npcPos + backOff.normalized * 12f, BaseNavigator.NavigationSpeed.Normal);
                    }
                }
                return;
            }

            Vector3 idealPos = aimPoint + hitNormal * 20f;
            if (TrySampleWalkablePosition(idealPos, 8f, out Vector3 idealSnapped))
            {
                npc.Brain?.Navigator?.SetDestination(idealSnapped, BaseNavigator.NavigationSpeed.Fast);
            }
            else
            {
                npc.Brain?.Navigator?.SetDestination(s.BaseCenter, BaseNavigator.NavigationSpeed.Fast);
            }
        }

        private bool FindBreachTarget(RaidSession s, Vector3 fromPos, bool preferTurrets,
            out BaseCombatEntity target, out Vector3 hitPoint, out Vector3 hitNormal, out Collider hitCollider)
        {
            target = null;
            hitPoint = s.BaseCenter;
            hitNormal = Vector3.up;
            hitCollider = null;

            Vector3 eyePos = fromPos + Vector3.up * 1.45f;

            // Optional active AutoTurret threat prioritization for Rocketeers
            if (preferTurrets)
            {
                AutoTurret threatTurret = FindExposedTargetTurret(s, eyePos, 34f);
                if (threatTurret != null)
                {
                    target = threatTurret;
                    hitPoint = threatTurret.WorldSpaceBounds().ToBounds().center;
                    hitNormal = (eyePos - hitPoint).normalized;
                    hitCollider = threatTurret.GetComponentInChildren<Collider>();
                    return true;
                }
            }

            // Pick closest alive core objective (TC or surviving foundation)
            BaseCombatEntity coreTarget = null;
            float bestDistSq = float.MaxValue;

            if (s.TargetTc != null && !s.TargetTc.IsDestroyed)
            {
                coreTarget = s.TargetTc;
                bestDistSq = (s.TargetTc.transform.position - fromPos).sqrMagnitude * 0.75f; // slight TC preference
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

            // Raycast toward core objective: first target-base wall/door/floor/high-wall/turret in the way becomes the breach target!
            int count = Physics.RaycastNonAlloc(eyePos, dir / totalDist, rayBuffer, totalDist + 1f, layerMaskStructure, QueryTriggerInteraction.Ignore);
            float closestHitDist = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit rh = rayBuffer[i];
                if (rh.collider == null || rh.distance >= closestHitDist) continue;
                BaseCombatEntity hitEnt = rh.collider.ToBaseEntity() as BaseCombatEntity;
                if (hitEnt == null || hitEnt.IsDestroyed) continue;
                if (!IsTargetBaseEntity(s, hitEnt)) continue;

                closestHitDist = rh.distance;
                target = hitEnt;
                hitPoint = rh.point;
                hitNormal = rh.normal.sqrMagnitude > 0.01f ? rh.normal.normalized : (-dir / totalDist);
                hitCollider = rh.collider;
            }

            if (target != null) return true;

            // Direct unobstructed path to core target
            target = coreTarget;
            hitPoint = coreCenter;
            hitNormal = (-dir / totalDist);
            hitCollider = coreTarget.GetComponentInChildren<Collider>();
            return true;
        }

        private AutoTurret FindExposedTargetTurret(RaidSession s, Vector3 eyePos, float maxDist)
        {
            int hits = Physics.OverlapSphereNonAlloc(s.BaseCenter, s.BaseRadius + 10f, overlapBuffer, layerMaskStructure, QueryTriggerInteraction.Ignore);
            AutoTurret best = null;
            float bestDistSq = maxDist * maxDist;
            for (int i = 0; i < hits; i++)
            {
                Collider c = overlapBuffer[i];
                if (c == null) continue;
                AutoTurret t = c.ToBaseEntity() as AutoTurret;
                if (t == null || t.IsDestroyed || !t.IsOnline()) continue;
                if (!IsTargetBaseEntity(s, t)) continue;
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

            string prefab = string.Equals(s.Tier.BreacherExplosive, "satchel", StringComparison.OrdinalIgnoreCase)
                ? SatchelPrefab
                : C4Prefab;

            Vector3 spawnPos = stickPos + stickNormal * 0.06f;
            Quaternion rot = stickNormal.sqrMagnitude > 0.01f ? Quaternion.LookRotation(stickNormal) : Quaternion.identity;

            TimedExplosive exp = GameManager.server.CreateEntity(prefab, spawnPos, rot) as TimedExplosive;
            if (exp == null) return false;

            exp.enableSaving = false;
            exp.creatorEntity = npc;
            exp.OwnerID = npc.userID;
            exp.Spawn();

            exp.SetCreator(npc);
            if (s.Tier.ExplosiveDamageScale > 0f)
            {
                exp.SetDamageScale(s.Tier.ExplosiveDamageScale);
            }
            if (exp is DudTimedExplosive dud)
            {
                dud.dudChance = Mathf.Clamp01(s.Tier.SatchelDudChance);
            }

            exp.DoStick(spawnPos, stickNormal, target, hitCollider);
            exp.SetFuse(Mathf.Clamp(s.Tier.ExplosiveFuseSeconds, 4f, 15f));

            ulong expId = exp.net.ID.Value;
            explosiveToSession[expId] = s;
            s.ExplosiveIds.Add(expId);
            s.LiveExplosives.Add(exp);
            return true;
        }

        private bool FireRaiderRocket(RaidSession s, ScientistNPC npc, Vector3 targetPos)
        {
            if (npc == null || npc.IsDestroyed) return false;

            Vector3 muzzle = npc.transform.position + Vector3.up * 1.55f;
            Vector3 toTarget = targetPos - muzzle;
            float dist = toTarget.magnitude;
            if (dist < 2f) return false;

            float speed = Mathf.Clamp(s.Tier.RocketSpeed, 22f, 55f);
            Vector3 roughDir = toTarget / dist;
            Vector3 spawnPos = muzzle + roughDir * 1.15f;

            TimedExplosive rocket = GameManager.server.CreateEntity(RocketPrefab, spawnPos, Quaternion.LookRotation(roughDir)) as TimedExplosive;
            if (rocket == null) return false;

            rocket.enableSaving = false;
            rocket.creatorEntity = npc;
            rocket.OwnerID = npc.userID;

            ServerProjectile proj = rocket.GetComponent<ServerProjectile>();
            if (proj != null)
            {
                float flightTime = dist / speed;
                float gravityDrop = 0.5f * Mathf.Abs(Physics.gravity.y) * Mathf.Max(0f, proj.gravityModifier) * flightTime * flightTime;
                Vector3 aimedPoint = targetPos + Vector3.up * gravityDrop;
                Vector3 aimDir = (aimedPoint - spawnPos).normalized;
                rocket.transform.rotation = Quaternion.LookRotation(aimDir);
                proj.ignoreEntity = npc;
                proj.IgnoreAI = true;
                proj.InitializeVelocity(aimDir * speed);
            }

            rocket.Spawn();
            rocket.SetCreator(npc);
            if (s.Tier.RocketDamageScale > 0f)
            {
                rocket.SetDamageScale(s.Tier.RocketDamageScale);
            }

            Effect.server.Run(RocketLaunchEffect, muzzle);

            ulong rocketId = rocket.net.ID.Value;
            explosiveToSession[rocketId] = s;
            s.ExplosiveIds.Add(rocketId);
            s.LiveExplosives.Add(rocket);
            return true;
        }

        #endregion

        #region Damage Whitelist, Spill Protection & Build/Remove Guards (O(1) Hot Paths)

        private object CanEntityTakeDamage(BaseEntity entity, HitInfo info)
        {
            if (activeSessions.Count == 0 && graceSessions.Count == 0) return null;
            if (entity == null || info == null) return null;

            // 1. Check if damage originates from a RaidMe raider or explosive
            if (TryResolveDamageSource(info, out RaidSession activeSrc, out GraceSession graceSrc))
            {
                // No friendly-fire between RaidMe raiders
                if (entity.net != null)
                {
                    ulong victimNetId = entity.net.ID.Value;
                    if (activeSrc != null && activeSrc.AllRaiderIds.Contains(victimNetId)) return false;
                    if (graceSrc != null && graceSrc.AllRaiderIds.Contains(victimNetId)) return false;
                }

                // Player victim: ONLY participating defenders take damage; passersby are 100% safe
                if (entity is BasePlayer victimPlayer && !victimPlayer.IsNpc)
                {
                    if (activeSrc != null) return IsSessionDefender(activeSrc, victimPlayer);
                    if (graceSrc != null) return graceSrc.DefenderIds.Contains(victimPlayer.userID);
                    return false;
                }

                // Entity victim: ONLY target base entities (walls, foundations, TC, boxes, turrets, etc.) take damage; neighbors are 100% safe
                if (activeSrc != null) return IsTargetBaseEntity(activeSrc, entity);
                if (graceSrc != null) return IsGraceBaseEntity(graceSrc, entity);
                return false;
            }

            // 2. Check if victim IS one of our RaidMe raiders (allow defenders & defender turrets/traps to damage raiders)
            if (entity.net != null && raiderToSession.TryGetValue(entity.net.ID.Value, out RaidSession victimSession))
            {
                BaseEntity attacker = info.Initiator;
                if (attacker is BasePlayer atkPlayer && !atkPlayer.IsNpc)
                {
                    if (IsSessionDefender(victimSession, atkPlayer)) return true;
                }
                else if (attacker != null && attacker.OwnerID.IsSteamId() && victimSession.AllowedOwners.Contains(attacker.OwnerID))
                {
                    // AutoTurret, GunTrap, FlameTurret, Landmine owned by defenders
                    return true;
                }
            }

            return null;
        }

        private bool TryResolveDamageSource(HitInfo info, out RaidSession activeSrc, out GraceSession graceSrc)
        {
            activeSrc = null;
            graceSrc = null;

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
            if (explosiveToSession.TryGetValue(id, out activeSrc)) return true;

            for (int i = 0; i < graceSessions.Count; i++)
            {
                GraceSession g = graceSessions[i];
                if (g.AllRaiderIds.Contains(id) || g.ExplosiveIds.Contains(id))
                {
                    graceSrc = g;
                    return true;
                }
            }
            return false;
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

            if (entity is DecayEntity decay && decay.buildingID != 0U)
            {
                if (decay.buildingID == s.TargetBuildingId) return true;
                // Distinct building ID -> definitely another neighbor base!
                return false;
            }

            BuildingPrivlidge priv = entity.GetBuildingPrivilege();
            if (priv != null && !priv.IsDestroyed)
            {
                return priv.net != null && priv.net.ID.Value == s.TargetTcNetId;
            }

            // Deployables / high external walls / exterior turrets placed by defenders within base footprint
            if (entity.OwnerID.IsSteamId() && s.AllowedOwners.Contains(entity.OwnerID) &&
                FlatDistance(entity.transform.position, s.BaseCenter) <= s.BaseRadius + 14f)
            {
                return true;
            }

            return false;
        }

        private static bool IsGraceBaseEntity(GraceSession g, BaseEntity entity)
        {
            if (g == null || entity == null || entity.IsDestroyed) return false;
            if (entity.net != null && entity.net.ID.Value == g.TargetTcNetId) return true;
            if (entity is DecayEntity decay && decay.buildingID != 0U)
            {
                return decay.buildingID == g.TargetBuildingId;
            }
            if (entity.OwnerID.IsSteamId() && g.AllowedOwners.Contains(entity.OwnerID) &&
                FlatDistance(entity.transform.position, g.BaseCenter) <= g.BaseRadius + 14f)
            {
                return true;
            }
            return false;
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (activeSessions.Count == 0 || entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            if (raiderToSession.TryGetValue(id, out RaidSession s))
            {
                s.AliveRaiders.Remove(id);
                // Clear belt loadout on death so Rocketeers/Breachers never drop free Rocket Launchers or C4!
                if (entity is ScientistNPC deadNpc && deadNpc.inventory?.containerBelt?.itemList != null)
                {
                    for (int i = deadNpc.inventory.containerBelt.itemList.Count - 1; i >= 0; i--)
                    {
                        deadNpc.inventory.containerBelt.itemList[i]?.Remove();
                    }
                    ItemManager.DoRemoves();
                }
                // Keep id in raiderToSession & s.AllRaiderIds until session ends so in-flight C4/rockets stay whitelisted!
            }
        }

        private void OnCorpsePopulate(BaseEntity entity, LootableCorpse corpse)
        {
            if (activeSessions.Count == 0 && graceSessions.Count == 0) return;
            if (entity?.net == null || corpse == null) return;
            ulong id = entity.net.ID.Value;

            bool isOurRaider = raiderToSession.ContainsKey(id);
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
                // Strip wear & belt containers so combat rocket launchers / C4 / heavy armor never leak into corpses
                for (int c = 1; c < npcCorpse.containers.Length; c++)
                {
                    npcCorpse.containers[c]?.Clear();
                }
                ItemManager.DoRemoves();
            }

            // Despawn RaidMe raider corpses quickly so multi-wave battles don't pile up corpses for 10m
            corpse.ResetRemovalTime(Mathf.Max(5f, config.RaiderCorpseDespawnSeconds));
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            if (rewardCrates.TryGetValue(id, out RewardCrateRecord rec))
            {
                if (!string.IsNullOrEmpty(rec.MarkerId)) EventCore?.Call("RemoveMarker", rec.MarkerId);
                rewardCrates.Remove(id);
                CleanupOrphanMarkersIfIdle();
            }

            if (activeSessions.Count == 0) return;

            if (raiderToSession.TryGetValue(id, out RaidSession s))
            {
                s.AliveRaiders.Remove(id);
            }
        }

        private void OnEntitySpawned(DroppedItemContainer bag)
        {
            if (bag == null || bag.IsDestroyed) return;
            if (activeSessions.Count == 0 && graceSessions.Count == 0) return;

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
                    if (p != null && p.IsConnected)
                    {
                        p.ChatMessage(Msg(p, "BlockBuildCombat"));
                    }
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
                if (IsTargetBaseEntity(s, entity))
                {
                    return Msg(player, "BlockRemoveCombat");
                }
            }
            return null;
        }

        #endregion

        #region Win, Loss, Cancellation & Reward Crate

        private void CancelCountdownSession(RaidSession s, bool refund)
        {
            if (s == null || !activeSessions.ContainsKey(s.Id)) return;

            CleanupSessionEntities(s);
            RemoveSessionIndexes(s, addGrace: false);
            CleanupOrphanMarkersIfIdle();
            ClearHudForSession(s);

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

        private void EndSessionVictory(RaidSession s)
        {
            if (s == null || !activeSessions.ContainsKey(s.Id)) return;

            CleanupSessionEntities(s);
            RemoveSessionIndexes(s, addGrace: true);
            CleanupOrphanMarkersIfIdle();
            ClearHudForSession(s);

            Vector3 cratePos = FindRewardCratePosition(s);
            HackableLockedCrate crate = SpawnUnlockedRewardCrate(s, cratePos);
            if (crate != null)
            {
                PopulateRewardCrate(s, crate);
            }

            // Award Cat Coins & Cross-Wipe XP to participating defenders
            foreach (ulong uid in s.DefenderIds)
            {
                if (s.Tier.RewardCatCoins > 0)
                {
                    Economics?.Call("Deposit", uid, s.Tier.RewardCatCoins);
                }
                if (s.Tier.RewardXp > 0)
                {
                    CatExperience?.Call("AddXp", uid, s.Tier.RewardXp, "raidme." + s.Tier.Key);
                }
            }

            NotifyDefenders(s, "VictoryDefender", _ => new object[]
            {
                Mathf.RoundToInt((float)s.Tier.RewardCatCoins),
                Mathf.RoundToInt((float)s.Tier.RewardXp)
            });
            BroadcastLocalized("BroadcastVictory", l => new object[] { s.OwnerName, TierDisplayName(s.Tier, l) });
            Puts($"RaidMe VICTORY: {s.Id} tier={s.Tier.Key} owner={s.OwnerName}({s.OwnerId})");
        }

        private void EndSessionLoss(RaidSession s, string defenderMsgKey, string reasonKey)
        {
            if (s == null || !activeSessions.ContainsKey(s.Id)) return;

            CleanupSessionEntities(s);
            RemoveSessionIndexes(s, addGrace: true);
            CleanupOrphanMarkersIfIdle();
            ClearHudForSession(s);

            NotifyDefenders(s, defenderMsgKey);
            BroadcastLocalized("BroadcastLoss", l => new object[]
            {
                s.OwnerName,
                TierDisplayName(s.Tier, l),
                MsgForLang(l, reasonKey)
            });
            Puts($"RaidMe LOSS: {s.Id} tier={s.Tier.Key} owner={s.OwnerName}({s.OwnerId}) reason={reasonKey}");
        }

        private void CleanupOrphanMarkersIfIdle()
        {
            if (activeSessions.Count == 0 && rewardCrates.Count == 0)
            {
                EventCore?.Call("RemoveMarkersByEvent", EventTag);
            }
        }

        private void CleanupSessionEntities(RaidSession s)
        {
            if (!string.IsNullOrEmpty(s.MarkerId))
            {
                EventCore?.Call("RemoveMarker", s.MarkerId);
                s.MarkerId = null;
            }

            foreach (RaiderUnit u in new List<RaiderUnit>(s.AliveRaiders.Values))
            {
                if (u.Npc != null && !u.Npc.IsDestroyed)
                {
                    EventCore?.Call("UnregisterEntity", u.Npc);
                    u.Npc.Kill();
                }
            }
            s.AliveRaiders.Clear();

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
                    ExplosiveIds = new HashSet<ulong>(s.ExplosiveIds)
                });
            }
        }

        private Vector3 FindRewardCratePosition(RaidSession s)
        {
            // Try open terrain just outside the base first so it never clips into roofs/rooms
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

            // Fallback: nearest spawn point or near TC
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

            // Register BEFORE unlocking/populating so BetterLoot skips this crate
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

            EventCore?.Call("ProtectLoot", crate, s.DefenderIds, config.RewardCrateProtectSeconds,
                EventTag, s.Id, s.OwnerId, false);
            return crate;
        }

        private void PopulateRewardCrate(RaidSession s, HackableLockedCrate crate)
        {
            if (crate?.inventory == null) return;
            ItemContainer inv = crate.inventory;

            for (int i = inv.itemList.Count - 1; i >= 0; i--)
            {
                Item old = inv.itemList[i];
                if (old != null)
                {
                    old.RemoveFromContainer();
                    old.Remove();
                }
            }

            if (inv.capacity < 24) inv.capacity = 24;
            BasePlayer owner = BasePlayer.FindByID(s.OwnerId);
            TierConfig tier = s.Tier;

            // 1. 100% guaranteed next-tier flare
            if (!string.IsNullOrWhiteSpace(tier.NextTierKey))
            {
                TierConfig nextTier = FindTierByKey(tier.NextTierKey);
                if (nextTier != null)
                {
                    InsertRewardItem(inv, CreateFlareItem(nextTier, 1, owner));
                }
            }

            // Optional endgame loop flare (e.g. T4 chance of T4 / T3 flare)
            if (tier.BonusSameTierChance > 0f && UnityEngine.Random.value <= tier.BonusSameTierChance)
            {
                InsertRewardItem(inv, CreateFlareItem(tier, 1, owner));
            }
            if (!string.IsNullOrWhiteSpace(tier.BonusExtraTierKey) && tier.BonusExtraTierChance > 0f &&
                UnityEngine.Random.value <= tier.BonusExtraTierChance)
            {
                TierConfig extraTier = FindTierByKey(tier.BonusExtraTierKey);
                if (extraTier != null)
                {
                    InsertRewardItem(inv, CreateFlareItem(extraTier, 1, owner));
                }
            }

            // 2. Guaranteed / high-value items
            if (tier.GuaranteedLoot != null)
            {
                for (int i = 0; i < tier.GuaranteedLoot.Count; i++)
                {
                    LootEntryConfig entry = tier.GuaranteedLoot[i];
                    if (entry == null || entry.Chance <= 0f) continue;
                    if (entry.Chance < 1f && UnityEngine.Random.value > entry.Chance) continue;
                    GiveLootEntry(inv, entry, owner);
                }
            }

            // 3. Weighted bonus rolls
            if (tier.BonusLootPool != null && tier.BonusLootPool.Count > 0 && tier.BonusLootRolls > 0)
            {
                int totalWeight = 0;
                for (int i = 0; i < tier.BonusLootPool.Count; i++)
                {
                    totalWeight += Math.Max(1, tier.BonusLootPool[i].Weight);
                }
                for (int roll = 0; roll < tier.BonusLootRolls && totalWeight > 0; roll++)
                {
                    int pick = UnityEngine.Random.Range(0, totalWeight);
                    int acc = 0;
                    for (int i = 0; i < tier.BonusLootPool.Count; i++)
                    {
                        acc += Math.Max(1, tier.BonusLootPool[i].Weight);
                        if (pick < acc)
                        {
                            GiveLootEntry(inv, tier.BonusLootPool[i], owner);
                            break;
                        }
                    }
                }
            }

            crate.SendNetworkUpdate();
        }

        private void GiveLootEntry(ItemContainer inv, LootEntryConfig entry, BasePlayer owner)
        {
            if (inv == null || entry == null || string.IsNullOrWhiteSpace(entry.Id)) return;
            int minAmt = Math.Max(1, entry.MinAmount);
            int maxAmt = Math.Max(minAmt, entry.MaxAmount);
            int amt = UnityEngine.Random.Range(minAmt, maxAmt + 1);

            if (string.Equals(entry.Kind, "zaopills", StringComparison.OrdinalIgnoreCase))
            {
                if (ZaoPills == null || !ZaoPills.IsLoaded) return;
                Item zaoItem = ZaoPills.Call("ZaoPills_CreateItem", entry.Id, amt, owner) as Item;
                InsertRewardItem(inv, zaoItem);
                return;
            }

            // Vanilla item (split unstackable guns like M249 into separate slots!)
            ItemDefinition def = ItemManager.FindItemDefinition(entry.Id);
            if (def == null) return;

            if (def.stackable <= 1 && amt > 1)
            {
                for (int i = 0; i < amt; i++)
                {
                    InsertRewardItem(inv, ItemManager.Create(def, 1));
                }
            }
            else
            {
                InsertRewardItem(inv, ItemManager.Create(def, amt));
            }
        }

        private static void InsertRewardItem(ItemContainer inv, Item item)
        {
            if (inv == null || item == null) return;
            if (inv.itemList.Count >= inv.capacity && inv.capacity < 36)
            {
                inv.capacity = inv.itemList.Count + 1;
            }
            if (!item.MoveToContainer(inv, -1, false))
            {
                item.Remove();
            }
        }

        #endregion

        #region Gruvbox HUD

        private void UpdateHudForSession(RaidSession s)
        {
            if (s == null) return;
            float rtNow = Time.realtimeSinceStartup;
            int aliveFoundations = CountAliveFoundations(s);
            string tcPct = s.TargetTc != null && !s.TargetTc.IsDestroyed && s.TargetTc.MaxHealth() > 0f
                ? Mathf.RoundToInt((s.TargetTc.health / s.TargetTc.MaxHealth()) * 100f) + "%"
                : "0%";

            foreach (ulong uid in s.DefenderIds)
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p == null || !p.IsConnected || p.IsNpc) continue;

                string langCode = ResolveLang(p);
                string title;
                string sub;
                string accent = s.Phase == RaidPhase.Countdown ? UiAccentAmber : UiAccentRed;

                if (s.Phase == RaidPhase.Countdown)
                {
                    int sec = Mathf.Max(0, Mathf.CeilToInt(s.CountdownEndsAt - rtNow));
                    title = MsgForLang(langCode, "HudCountdownTitle", sec);
                    sub = MsgForLang(langCode, "HudCountdownSub", TierDisplayName(s.Tier, langCode));
                }
                else if (s.Phase == RaidPhase.WaveBreather)
                {
                    int nextSec = Mathf.Max(0, Mathf.CeilToInt(s.NextWaveAt - rtNow));
                    title = MsgForLang(langCode, "HudCombatTitle", s.Tier.Key.ToUpperInvariant(), s.CurrentWaveIndex + 1, s.Tier.Waves.Count);
                    sub = MsgForLang(langCode, "HudBreatherSub", nextSec, tcPct, aliveFoundations, s.InitialFoundationCount);
                }
                else
                {
                    int remSec = Mathf.Max(0, Mathf.CeilToInt(s.RaidTimeoutAt - rtNow));
                    title = MsgForLang(langCode, "HudCombatTitle", s.Tier.Key.ToUpperInvariant(), s.CurrentWaveIndex + 1, s.Tier.Waves.Count);
                    sub = MsgForLang(langCode, "HudCombatSub", s.AliveRaiders.Count, tcPct, aliveFoundations, s.InitialFoundationCount, FormatShortClock(remSec));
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
                RectTransform = { AnchorMin = "0.34 0.905", AnchorMax = "0.66 0.968" },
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
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0.012 1" }
            }, HudName + ".Inner");

            elements.Add(new CuiLabel
            {
                Text =
                {
                    Text = title,
                    FontSize = 13,
                    Font = "robotocondensed-bold.ttf",
                    Align = TextAnchor.MiddleCenter,
                    Color = UiTextPrimary
                },
                RectTransform = { AnchorMin = "0.02 0.48", AnchorMax = "0.98 0.96" }
            }, HudName + ".Inner");

            elements.Add(new CuiLabel
            {
                Text =
                {
                    Text = sub,
                    FontSize = 11,
                    Font = "robotocondensed-regular.ttf",
                    Align = TextAnchor.MiddleCenter,
                    Color = UiTextMuted
                },
                RectTransform = { AnchorMin = "0.02 0.04", AnchorMax = "0.98 0.50" }
            }, HudName + ".Inner");

            CuiHelper.AddUi(player, elements);
            hudPlayers.Add(player.userID);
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

        #endregion

        #region Helpers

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
                if (FlatDistance(p.transform.position, s.BaseCenter) <= maxDist)
                {
                    return true;
                }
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
                if (sq < bestSq)
                {
                    bestSq = sq;
                    best = p;
                }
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
            if (args == null || args.Length == 0)
            {
                SendReply(player, Msg(player, "HelpText"));
                return;
            }

            string sub = args[0].ToLowerInvariant();
            if (sub == "cancel")
            {
                HandleCancelCommand(player);
                return;
            }

            if (sub == "status")
            {
                HandleStatusCommand(player);
                return;
            }

            if (!permission.UserHasPermission(player.UserIDString, PermAdmin) && !player.IsAdmin)
            {
                SendReply(player, Msg(player, "HelpText"));
                return;
            }

            if (sub == "give")
            {
                if (args.Length < 2)
                {
                    SendReply(player, "Usage: /raidme give <t1|t2|t3|t4> [player] [amount]");
                    return;
                }
                TierConfig tier = FindTierByKey(args[1]);
                if (tier == null)
                {
                    SendReply(player, "Unknown tier. Use t1, t2, t3, or t4.");
                    return;
                }

                BasePlayer target = player;
                int amount = 1;
                if (args.Length >= 3)
                {
                    if (int.TryParse(args[2], out int parsedAmt))
                    {
                        amount = Mathf.Clamp(parsedAmt, 1, 20);
                    }
                    else
                    {
                        target = FindPlayerByNameOrId(args[2]);
                        if (target == null)
                        {
                            SendReply(player, "Player not found: " + args[2]);
                            return;
                        }
                        if (args.Length >= 4 && int.TryParse(args[3], out int amt4))
                        {
                            amount = Mathf.Clamp(amt4, 1, 20);
                        }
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
            RaidSession match = null;
            foreach (RaidSession s in activeSessions.Values)
            {
                if (s.OwnerId == player.userID || s.DefenderIds.Contains(player.userID))
                {
                    match = s;
                    break;
                }
            }

            if (match == null)
            {
                SendReply(player, Msg(player, "CancelNotFound"));
                return;
            }

            if (match.Phase != RaidPhase.Countdown)
            {
                SendReply(player, Msg(player, "CancelLocked"));
                return;
            }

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

            SendReply(player, $"RaidMe: active={activeSessions.Count}/{config.MaxConcurrentRaids} | player CD={pCd} | current TC CD={tcCd}");
        }

        [ConsoleCommand("raidme.status")]
        private void ConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            arg.ReplyWith($"CatRaidMe enabled={config.Enabled} dataLocked={dataLoadFailed} active={activeSessions.Count}/{config.MaxConcurrentRaids} crates={rewardCrates.Count} tiers={tiersByKey.Count} sources={config.EventDropSources.Count}");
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

            if (tier == null)
            {
                arg.ReplyWith("Unknown tier: " + tierArg);
                return;
            }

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
            for (int i = 0; i < list.Count; i++)
            {
                CancelCountdownSession(list[i], refund);
            }
            return list.Count;
        }

        private static BasePlayer FindPlayerByNameOrId(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return null;
            if (ulong.TryParse(query, out ulong id))
            {
                return BasePlayer.FindByID(id);
            }
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc && p.displayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return p;
                }
            }
            return null;
        }

        #endregion
    }
}
