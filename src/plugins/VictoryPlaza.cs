using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Victory Plaza", "OWALabuy", "1.0.0")]
    [Description("Cross-wipe Victory Plaza Great Cat Monolith with voluntary floral loyalty verification and native poster rendering.")]
    public sealed class VictoryPlaza : RustPlugin
    {
        private const string PermAdmin = "victoryplaza.admin";
        private const string EventTag = "VictoryPlaza";
        private const string HarmonyId = "com.owalabuy.victoryplaza.searchlight";
        private const string UiPanelName = "VictoryPlaza.Kiosk";
        private const string UiCmdAction = "vp.ui";

        private const string FlowerRose = "rose";
        private const string FlowerSunflower = "sunflower";
        private const string FlowerOrchid = "orchid";

        private const string ShortAltar = "frankensteintable";
        private const string ShortPosterXxl = "sign.pictureframe.xxl";
        private const string ShortSearchLight = "searchlight";
        private const string ShortSpeaker = "connected.speaker";
        private const string ShortCamera = "ptz.cctv.camera";
        private const string ShortBarricade = "barricade.metal";

        private static readonly string[] FireworkShortnames =
        {
            "firework.boomer.red",
            "firework.boomer.champagne",
            "firework.boomer.orange"
        };

        private static readonly string[] FireworkFallbackPrefabs =
        {
            "assets/prefabs/deployable/fireworks/boomer.red.deployed.prefab",
            "assets/prefabs/deployable/fireworks/boomer.champagne.deployed.prefab",
            "assets/prefabs/deployable/fireworks/boomer.orange.deployed.prefab"
        };

        private static readonly FieldInfo TerrainRoadsField = typeof(TerrainPath).GetField("Roads", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo TerrainRailsField = typeof(TerrainPath).GetField("Rails", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo TerrainMonumentsField = typeof(TerrainPath).GetField("Monuments", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PluginReference] private Plugin CopyPaste;
        [PluginReference] private Plugin EventCore;
        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin ZaoPills;
        [PluginReference] private Plugin HeliChallenge;
        [PluginReference] private Plugin TankChallenge;

        private PluginConfig settings;
        private StoreData store;
        private bool dataDirty;
        private bool dataLoadFailed;
        private bool configLoadFailed;
        private Timer saveTimer;
        private Timer debouncedSaveTimer;
        private Timer startupTimer;

        private readonly HashSet<ulong> plazaEntityIds = new HashSet<ulong>();
        private readonly HashSet<ulong> posterEntityIds = new HashSet<ulong>();
        private static readonly HashSet<ulong> LockedSearchLightIds = new HashSet<ulong>();
        private readonly HashSet<ulong> openUiPlayers = new HashSet<ulong>();
        private Harmony harmony;
        private readonly Dictionary<ulong, float> buildWarnCooldown = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> actionCooldown = new Dictionary<ulong, float>();

        private ulong altarNetId;
        private string activeMarkerId;
        private Vector3 plazaCenter;
        private float plazaYaw;
        private bool hasActivePlaza;
        private float protectionRadiusSq;
        private bool isSpawning;

        #region Config & Data Models

        private sealed class PluginConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("CopyPaste template filename (without .json)")]
            public string CopyPasteFile = "victory_plaza";

            [JsonProperty("Auto spawn plaza on server ready if not present")]
            public bool AutoSpawnOnStartup = true;

            [JsonProperty("Poster PNG filename inside carbon/data/VictoryPlaza/")]
            public string PosterFileName = "bigcat.png";

            [JsonProperty("Protection & no-build radius (meters)")]
            public float ProtectionRadius = 24f;

            [JsonProperty("Platform vertical offset above ground center (meters)")]
            public float FoundationRaise = 0.55f;

            [JsonProperty("HQM building block skin ID (10430 = Space Station, 0 = default)")]
            public ulong HqmBuildingSkinId = 10430UL;

            [JsonProperty("Interact max distance from altar (meters)")]
            public float InteractMaxDistance = 5.5f;

            [JsonProperty("Daily offering quota (shared across single & triple)")]
            public int DailyLimit = 3;

            [JsonProperty("Daily reset UTC offset hours")]
            public int ResetUtcOffsetHours = 8;

            [JsonProperty("Daily reset local hour (0-23)")]
            public int ResetLocalHour = 5;

            [JsonProperty("Single flower offering cost (any one flower)")]
            public int SingleFlowerCost = 15;

            [JsonProperty("Single flower XP award")]
            public int SingleFlowerXp = 30;

            [JsonProperty("Triple flower offering cost (per flower type)")]
            public int TripleFlowerEachCost = 20;

            [JsonProperty("Triple flower XP award")]
            public int TripleFlowerXp = 120;

            [JsonProperty("Launch celebratory firework on triple flower offering")]
            public bool TripleFireworkEnabled = true;

            [JsonProperty("Site search parameters")]
            public SiteSearchConfig SiteSearch = new SiteSearchConfig();

            [JsonProperty("Map marker settings")]
            public MapMarkerConfig MapMarker = new MapMarkerConfig();

            [JsonProperty("Dynamic props (auto-spawned if template does not include them)")]
            public PropsConfig Props = new PropsConfig();

            [JsonProperty("Single flower reward pool", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<RewardEntryConfig> SinglePool = DefaultSinglePool();

            [JsonProperty("Triple flower reward pool", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<RewardEntryConfig> TriplePool = DefaultTriplePool();
        }

        private sealed class SiteSearchConfig
        {
            public float MinCenterRadius = 60f;
            public float MaxCenterRadius = 1100f;
            public float EdgeMargin = 220f;
            public float FootprintHalfSize = 10.5f;
            public float MaxSlopeDegrees = 9.5f;
            public float MaxHeightDelta = 1.6f;
            public float MinMonumentDistance = 120f;
            public float MinRoadRailDistance = 30f;
            public float MinPlayerBuildingDistance = 45f;
            public float MinWaterMargin = 1.5f;
            public int CandidateAttempts = 500;
        }

        private sealed class MapMarkerConfig
        {
            public bool Enabled = true;
            public string Label = "胜利广场 / Victory Plaza";
            public float Radius = 0.22f;
            public string ColorHex = "#B81D24";
            public string OutlineHex = "#E4B852";
            public float Alpha = 0.35f;
        }

        private sealed class Vec3Offset
        {
            public float X;
            public float Y;
            public float Z;
            public float Yaw;

            public Vec3Offset() { }
            public Vec3Offset(float x, float y, float z, float yaw = 0f)
            {
                X = x;
                Y = y;
                Z = z;
                Yaw = yaw;
            }
        }

        private sealed class PropsConfig
        {
            public bool SpawnAltarIfMissing = true;
            public Vec3Offset AltarOffset = new Vec3Offset(0f, 0.12f, 2.3f, 0f);

            public bool SpawnFrontPosterIfMissing = true;
            public Vec3Offset FrontPosterOffset = new Vec3Offset(0f, 4.5f, -1.35f, 0f);

            public bool SpawnBackPosterIfMissing = true;
            public Vec3Offset BackPosterOffset = new Vec3Offset(0f, 4.5f, -4.65f, 180f);

            public bool SpawnSearchLights = true;
            public Vec3Offset SearchLightAimTarget = new Vec3Offset(0f, 4.8f, -1.35f, 0f);
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3Offset> SearchLightOffsets = new List<Vec3Offset>
            {
                new Vec3Offset(-4.2f, 0.12f, 4.2f, 215f),
                new Vec3Offset(4.2f, 0.12f, 4.2f, 145f)
            };

            public bool SpawnSpeakers = true;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3Offset> SpeakerOffsets = new List<Vec3Offset>
            {
                new Vec3Offset(-3.2f, 6.1f, -1.6f, 0f),
                new Vec3Offset(3.2f, 6.1f, -1.6f, 0f)
            };

            public bool SpawnCameras = true;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3Offset> CameraOffsets = new List<Vec3Offset>
            {
                new Vec3Offset(-5.6f, 1.65f, 5.6f, 135f),
                new Vec3Offset(5.6f, 1.65f, 5.6f, 225f)
            };

            public bool SpawnBarricades = true;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3Offset> BarricadeOffsets = new List<Vec3Offset>
            {
                new Vec3Offset(-9.5f, -0.45f, -5.5f, 90f),
                new Vec3Offset(9.5f, -0.45f, -5.5f, 90f),
                new Vec3Offset(-5.5f, -0.45f, -9.5f, 0f),
                new Vec3Offset(5.5f, -0.45f, -9.5f, 0f)
            };
        }

        private sealed class RewardItemSpec
        {
            [JsonProperty("Kind")]
            public string Kind = "vanilla"; // vanilla, zao, heli_signal, tank_signal

            [JsonProperty("Shortname")]
            public string Shortname = string.Empty;

            [JsonProperty("ZaoItemId")]
            public string ZaoItemId = string.Empty;

            [JsonProperty("RandomZaoItemIds")]
            public List<string> RandomZaoItemIds = new List<string>();

            [JsonProperty("TierKey")]
            public string TierKey = string.Empty;

            [JsonProperty("Amount")]
            public int Amount = 1;
        }

        private sealed class RewardEntryConfig
        {
            [JsonProperty("Id")]
            public string Id = string.Empty;

            [JsonProperty("Weight")]
            public int Weight = 10;

            [JsonProperty("Coins")]
            public double Coins;

            [JsonProperty("Items")]
            public List<RewardItemSpec> Items = new List<RewardItemSpec>();

            [JsonProperty("NameZh")]
            public string NameZh = string.Empty;

            [JsonProperty("NameEn")]
            public string NameEn = string.Empty;

            [JsonProperty("NameRu")]
            public string NameRu = string.Empty;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;

            public bool PlazaSpawned;
            public float CenterX;
            public float CenterY;
            public float CenterZ;
            public float RotationY;

            public ulong AltarNetId;
            public List<ulong> PosterNetIds = new List<ulong>();
            public List<ulong> EntityNetIds = new List<ulong>();

            public Dictionary<ulong, PlayerDailyRecord> DailyRecords = new Dictionary<ulong, PlayerDailyRecord>();
            public Dictionary<ulong, List<PendingRewardItem>> PendingItems = new Dictionary<ulong, List<PendingRewardItem>>();
        }

        private sealed class PlayerDailyRecord
        {
            public string DayKey = string.Empty;
            public int UsedToday;
            public int TotalSingle;
            public int TotalTriple;
        }

        private sealed class PendingRewardItem
        {
            public string Kind = "vanilla";
            public string Id = string.Empty;
            public int Amount = 1;
        }

        private static List<RewardEntryConfig> DefaultSinglePool()
        {
            return new List<RewardEntryConfig>
            {
                new RewardEntryConfig
                {
                    Id = "single_coins",
                    Weight = 25,
                    Coins = 10.0,
                    NameZh = "10 猫币",
                    NameEn = "10 Cat Coins",
                    NameRu = "10 Котокоинов"
                },
                new RewardEntryConfig
                {
                    Id = "single_scrap",
                    Weight = 20,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "vanilla", Shortname = "scrap", Amount = 150 }
                    },
                    NameZh = "废料 x150",
                    NameEn = "Scrap x150",
                    NameRu = "Металлолом x150"
                },
                new RewardEntryConfig
                {
                    Id = "single_fuel",
                    Weight = 18,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "vanilla", Shortname = "lowgradefuel", Amount = 150 }
                    },
                    NameZh = "低级燃料 x150",
                    NameEn = "Low Grade Fuel x150",
                    NameRu = "Топливо низкого качества x150"
                },
                new RewardEntryConfig
                {
                    Id = "single_bp_frag",
                    Weight = 15,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "vanilla", Shortname = "blueprintfragment", Amount = 5 }
                    },
                    NameZh = "蓝图碎片 x5",
                    NameEn = "Blueprint Fragment x5",
                    NameRu = "Фрагмент чертежа x5"
                },
                new RewardEntryConfig
                {
                    Id = "single_basic_pill",
                    Weight = 12,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec
                        {
                            Kind = "zao",
                            RandomZaoItemIds = new List<string>
                            {
                                "night_vision.q1",
                                "sleep_bag.q1",
                                "blue_small.q1",
                                "huazi.q1"
                            },
                            Amount = 1
                        }
                    },
                    NameZh = "基础吃枣药丸 x1",
                    NameEn = "Basic Alchemy Pill x1",
                    NameRu = "Базовая пилюля Цзао x1"
                },
                new RewardEntryConfig
                {
                    Id = "single_syringe",
                    Weight = 7,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "vanilla", Shortname = "syringe.medical", Amount = 6 }
                    },
                    NameZh = "医疗针 x6",
                    NameEn = "Medical Syringe x6",
                    NameRu = "Медшприц x6"
                },
                new RewardEntryConfig
                {
                    Id = "single_bonus_page",
                    Weight = 3,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "vanilla", Shortname = "blueprintpage", Amount = 2 }
                    },
                    NameZh = "蓝图页 x2",
                    NameEn = "Blueprint Page x2",
                    NameRu = "Страница чертежа x2"
                }
            };
        }

        private static List<RewardEntryConfig> DefaultTriplePool()
        {
            return new List<RewardEntryConfig>
            {
                new RewardEntryConfig
                {
                    Id = "triple_coins",
                    Weight = 240,
                    Coins = 30.0,
                    NameZh = "30 猫币",
                    NameEn = "30 Cat Coins",
                    NameRu = "30 Котокоинов"
                },
                new RewardEntryConfig
                {
                    Id = "triple_bp_page",
                    Weight = 180,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "vanilla", Shortname = "blueprintpage", Amount = 4 }
                    },
                    NameZh = "蓝图页 x4",
                    NameEn = "Blueprint Page x4",
                    NameRu = "Страница чертежа x4"
                },
                new RewardEntryConfig
                {
                    Id = "triple_mid_pill",
                    Weight = 160,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec
                        {
                            Kind = "zao",
                            RandomZaoItemIds = new List<string>
                            {
                                "blue_mid.q2",
                                "durability.q2",
                                "huazi.q2",
                                "night_vision.q3"
                            },
                            Amount = 1
                        }
                    },
                    NameZh = "中阶吃枣药丸 x1",
                    NameEn = "Mid-Tier Alchemy Pill x1",
                    NameRu = "Средняя пилюля Цзао x1"
                },
                new RewardEntryConfig
                {
                    Id = "triple_catalyst",
                    Weight = 140,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "zao", ZaoItemId = "neural_catalyst", Amount = 1 }
                    },
                    NameZh = "神经催化剂 x1",
                    NameEn = "Neural Catalyst x1",
                    NameRu = "Нейрокатализатор x1"
                },
                new RewardEntryConfig
                {
                    Id = "triple_redcard_book",
                    Weight = 120,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "vanilla", Shortname = "keycard_red", Amount = 1 },
                        new RewardItemSpec { Kind = "vanilla", Shortname = "blueprintbook", Amount = 1 }
                    },
                    NameZh = "红卡 x1 + 蓝图册 x1",
                    NameEn = "Red Keycard x1 + Blueprint Book x1",
                    NameRu = "Красная карта x1 + Книга чертежей x1"
                },
                new RewardEntryConfig
                {
                    Id = "triple_high_pill",
                    Weight = 80,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec
                        {
                            Kind = "zao",
                            RandomZaoItemIds = new List<string>
                            {
                                "blue_large.q1",
                                "durability.q3",
                                "huazi.q3"
                            },
                            Amount = 1
                        }
                    },
                    NameZh = "高阶吃枣药丸 x1",
                    NameEn = "High-Tier Alchemy Pill x1",
                    NameRu = "Высшая пилюля Цзао x1"
                },
                new RewardEntryConfig
                {
                    Id = "triple_easy_heli",
                    Weight = 25,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "heli_signal", TierKey = "easy", Amount = 1 }
                    },
                    NameZh = "简单武直信号烟 x1",
                    NameEn = "Easy Heli Signal x1",
                    NameRu = "Сигнал вертолета (Легкий) x1"
                },
                new RewardEntryConfig
                {
                    Id = "triple_easy_tank",
                    Weight = 25,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "tank_signal", TierKey = "easy", Amount = 1 }
                    },
                    NameZh = "简单坦克信号烟 x1",
                    NameEn = "Easy Tank Signal x1",
                    NameRu = "Сигнал танка (Легкий) x1"
                },
                new RewardEntryConfig
                {
                    Id = "triple_model_pack",
                    Weight = 25,
                    Coins = 60.0,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "zao", ZaoItemId = "neural_catalyst", Amount = 2 }
                    },
                    NameZh = "神经催化剂 x2 + 60 猫币",
                    NameEn = "Neural Catalyst x2 + 60 Cat Coins",
                    NameRu = "Нейрокатализатор x2 + 60 Котокоинов"
                },
                new RewardEntryConfig
                {
                    Id = "triple_jackpot",
                    Weight = 5,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "heli_signal", TierKey = "hard", Amount = 1 },
                        new RewardItemSpec { Kind = "zao", ZaoItemId = "blue_large.q2", Amount = 1 }
                    },
                    NameZh = "困难武直信号烟 x1 + 标准蓝色大药丸 x1",
                    NameEn = "Hard Heli Signal x1 + Standard Large Blue Pill x1",
                    NameRu = "Сигнал вертолета (Сложный) x1 + Большая синяя пилюля (Станд.) x1"
                }
            };
        }

        #endregion

        #region Lifecycle & Config Loading

        protected override void LoadDefaultConfig()
        {
            configLoadFailed = false;
            settings = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            configLoadFailed = false;
            try
            {
                settings = Config.ReadObject<PluginConfig>();
                if (settings == null)
                {
                    configLoadFailed = true;
                    PrintError("VictoryPlaza config deserialized to null; using in-memory defaults without overwriting disk config.");
                    settings = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                configLoadFailed = true;
                PrintError("VictoryPlaza config invalid; using in-memory defaults without overwriting disk config: " + ex.Message);
                settings = new PluginConfig();
            }

            NormalizeConfig();
            if (!configLoadFailed) SaveConfig();
        }

        protected override void SaveConfig()
        {
            if (configLoadFailed) return;
            Config.WriteObject(settings, true);
        }

        private void NormalizeConfig()
        {
            if (settings == null) settings = new PluginConfig();
            if (string.IsNullOrWhiteSpace(settings.CopyPasteFile)) settings.CopyPasteFile = "victory_plaza";
            if (string.IsNullOrWhiteSpace(settings.PosterFileName)) settings.PosterFileName = "bigcat.png";
            settings.ProtectionRadius = Mathf.Clamp(settings.ProtectionRadius, 12f, 60f);
            settings.FoundationRaise = Mathf.Clamp(settings.FoundationRaise, -0.5f, 3f);
            settings.InteractMaxDistance = Mathf.Clamp(settings.InteractMaxDistance, 2.5f, 12f);
            settings.DailyLimit = Mathf.Clamp(settings.DailyLimit, 1, 20);
            settings.ResetUtcOffsetHours = Mathf.Clamp(settings.ResetUtcOffsetHours, -12, 14);
            settings.ResetLocalHour = Mathf.Clamp(settings.ResetLocalHour, 0, 23);
            settings.SingleFlowerCost = Mathf.Clamp(settings.SingleFlowerCost, 1, 200);
            settings.SingleFlowerXp = Mathf.Clamp(settings.SingleFlowerXp, 0, 5000);
            settings.TripleFlowerEachCost = Mathf.Clamp(settings.TripleFlowerEachCost, 1, 200);
            settings.TripleFlowerXp = Mathf.Clamp(settings.TripleFlowerXp, 0, 10000);

            if (settings.SiteSearch == null) settings.SiteSearch = new SiteSearchConfig();
            if (settings.MapMarker == null) settings.MapMarker = new MapMarkerConfig();
            if (settings.Props == null) settings.Props = new PropsConfig();
            if (settings.SinglePool == null || settings.SinglePool.Count == 0) settings.SinglePool = DefaultSinglePool();
            if (settings.TriplePool == null || settings.TriplePool.Count == 0) settings.TriplePool = DefaultTriplePool();

            protectionRadiusSq = settings.ProtectionRadius * settings.ProtectionRadius;
        }

        protected override void LoadDefaultMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["UiTitle"] = "VICTORY PLAZA · LOYALTY VERIFICATION ALTAR",
                ["UiSubtitle"] = "Floral tribute is 100% voluntary—chronic abstainers are logged by the Ministry of Truth for \"insufficient affection toward Big Cat.\"",
                ["UiFlowersLabel"] = "Flowers in inventory:",
                ["UiQuotaLabel"] = "Daily loyalty quota left: {0} / {1}",
                ["UiQuotaFull"] = "Daily loyalty quota reached (0 / {0}). Resets at {1:00}:00.",
                ["UiSingleHeader"] = "ROUTINE TRIBUTE — {0} of any flower (+{1} XP + Standard Ration)",
                ["UiBtnRose"] = "ROSE x{0}",
                ["UiBtnSunflower"] = "SUNFLOWER x{0}",
                ["UiBtnOrchid"] = "ORCHID x{0}",
                ["UiTripleHeader"] = "TRIPLE TRIBUTE — {0} Roses + {0} Sunflowers + {0} Orchids (+{1} XP + Special Ration + Broadcast)",
                ["UiBtnTriple"] = "PRESENT ALL THREE FLOWERS ({0} EACH)",
                ["UiBtnClaim"] = "CLAIM PENDING RATIONS ({0})",
                ["UiBtnClose"] = "CLOSE",
                ["Flower.rose"] = "Rose",
                ["Flower.sunflower"] = "Sunflower",
                ["Flower.orchid"] = "Orchid",
                ["MsgSingleReward"] = "<color=#E4B852>[Ministry of Truth]</color> Your voluntary tribute ({0} x{1}) has been logged; thoughtcrime suspicion reduced by 12%. Compliance ration: <color=#F7E8B6>{2}</color>{3}.",
                ["MsgTripleBroadcast"] = "<color=#E25A5A>[Ministry of Love]</color> Commendation: Resident <color=#F5D57A>{0}</color> voluntarily presented all three flowers at Victory Plaza with verified ideological purity. Special ration granted: <color=#F7E8B6>{1}</color>{2}!",
                ["MsgXpSuffix"] = " (+{0} XP)",
                ["MsgNotEnoughSingle"] = "<color=#E25A5A>[Ministry of Love]</color> Verbal devotion to Big Cat doesn't count. Bring at least {0}x {1} for verification.",
                ["MsgNotEnoughTriple"] = "<color=#E25A5A>[Ministry of Love]</color> Surveillance shows incomplete tribute. Bring {0} Roses, {0} Sunflowers, and {0} Orchids.",
                ["MsgQuotaFull"] = "<color=#F5C97A>[Ministry of Plenty]</color> Resident {0}, your daily loyalty quota ({1}) is full. Excess devotion wastes resources—return to hitting barrels.",
                ["MsgTooFar"] = "<color=#E25A5A>[Ministry of Love]</color> Stand before the Victory Plaza altar to complete verification.",
                ["MsgPendingAdded"] = "<color=#F5C97A>[Ministry of Plenty]</color> Inventory full—{0} ration item(s) saved to the altar queue. Re-open the altar to claim.",
                ["MsgPendingClaimed"] = "<color=#E4B852>[Ministry of Plenty]</color> Claimed {0} queued ration item(s). Remaining in queue: {1}.",
                ["MsgPendingStillFull"] = "<color=#E25A5A>[Ministry of Plenty]</color> Still no free inventory slot. Clear space and click Claim again.",
                ["MsgBuildBlocked"] = "<color=#E25A5A>[Ministry of Love]</color> Construction inside Victory Plaza grounds is forbidden.",
                ["MsgNoPermission"] = "You do not have permission to use this command.",
                ["MsgPosterApplied"] = "Applied poster '{0}' to {1} sign(s).",
                ["MsgPosterMissing"] = "Poster file not found: {0}",
                ["MsgNoSignLook"] = "Look directly at a sign or picture frame within 15m.",
                ["MsgTpNoPlaza"] = "Victory Plaza is not spawned on this map yet."
            };

            var zh = new Dictionary<string, string>
            {
                ["UiTitle"] = "胜利广场 · 自愿忠诚核验台",
                ["UiSubtitle"] = "献花完全自愿——长期不献花将被真理部默认记录为「对大猫感情淡漠」。",
                ["UiFlowersLabel"] = "背包当前鲜花：",
                ["UiQuotaLabel"] = "今日剩余核验额度：{0} / {1}",
                ["UiQuotaFull"] = "今日忠诚额度已满（0 / {0}），每日 {1:00}:00 重置。",
                ["UiSingleHeader"] = "单花例行表忠 — 任意一种鲜花 x{0}（+{1} 经验 + 思想合格配给）",
                ["UiBtnRose"] = "献玫瑰 x{0}",
                ["UiBtnSunflower"] = "献向日葵 x{0}",
                ["UiBtnOrchid"] = "献兰花 x{0}",
                ["UiTripleHeader"] = "三花齐献 · 特等忠诚核验 — 玫瑰/向日葵/兰花 各 x{0}（+{1} 经验 + 大猫特批配给 + 全服通报）",
                ["UiBtnTriple"] = "敬献三色鲜花（各 {0} 朵）",
                ["UiBtnClaim"] = "领取待领配给（{0} 件）",
                ["UiBtnClose"] = "关闭",
                ["Flower.rose"] = "玫瑰",
                ["Flower.sunflower"] = "向日葵",
                ["Flower.orchid"] = "兰花",
                ["MsgSingleReward"] = "<color=#E4B852>[真理部]</color> 你的自愿献花（{0} x{1}）已录入档案，思想罪嫌疑暂时下调 12%。本次合规配给：<color=#F7E8B6>{2}</color>{3}。",
                ["MsgTripleBroadcast"] = "<color=#E25A5A>[友爱部]</color> 通报表扬：居民 <color=#F5D57A>{0}</color> 在胜利广场自愿敬献三色鲜花，经监控核实眼神清澈、毫无杂念，特批发放先进配给：<color=#F7E8B6>{1}</color>{2}！",
                ["MsgXpSuffix"] = "（+{0} 经验）",
                ["MsgNotEnoughSingle"] = "<color=#E25A5A>[友爱部]</color> 监控显示鲜花不足。口头爱大猫不算数，请携带至少 {0} 朵{1}再来核验。",
                ["MsgNotEnoughTriple"] = "<color=#E25A5A>[友爱部]</color> 监控显示三色鲜花不齐。请携带玫瑰、向日葵、兰花各 {0} 朵再来接受特等核验。",
                ["MsgQuotaFull"] = "<color=#F5C97A>[富裕部]</color> 居民 {0}，你今日的忠诚额度（{1} 次）已达上限。过度表忠属于资源浪费，请立刻回去刨桶。",
                ["MsgTooFar"] = "<color=#E25A5A>[友爱部]</color> 请站在胜利广场献花台前接受核验。",
                ["MsgPendingAdded"] = "<color=#F5C97A>[富裕部]</color> 背包空间不足，{0} 件配给已暂存核验台队列，清出格子后按 E 点击补领即可。",
                ["MsgPendingClaimed"] = "<color=#E4B852>[富裕部]</color> 已补领 {0} 件配给，队列剩余 {1} 件。",
                ["MsgPendingStillFull"] = "<color=#E25A5A>[富裕部]</color> 背包仍无空位，请整理后再点击补领。",
                ["MsgBuildBlocked"] = "<color=#E25A5A>[友爱部]</color> 胜利广场保护范围内禁止私搭乱建。",
                ["MsgNoPermission"] = "你没有权限执行此命令。",
                ["MsgPosterApplied"] = "已将海报「{0}」贴至 {1} 块画板。",
                ["MsgPosterMissing"] = "未找到海报文件：{0}",
                ["MsgNoSignLook"] = "请先在 15 米内正对一块画框或木牌。",
                ["MsgTpNoPlaza"] = "当前地图尚未落成胜利广场。"
            };

            var ru = new Dictionary<string, string>
            {
                ["UiTitle"] = "ПЛОЩАДЬ ПОБЕДЫ · ПОСТ ЛОЯЛЬНОСТИ",
                ["UiSubtitle"] = "Поднесение цветов добровольно. Отказ фиксируется Минправды как холодность к Большому Коту.",
                ["UiFlowersLabel"] = "Цветы в инвентаре:",
                ["UiQuotaLabel"] = "Осталось проверок сегодня: {0} / {1}",
                ["UiQuotaFull"] = "Дневная норма лояльности выполнена (0 / {0}). Сброс в {1:00}:00.",
                ["UiSingleHeader"] = "ОБЫЧНАЯ ПРОВЕРКА — {0} шт. одного вида (+{1} XP + стандартный паек)",
                ["UiBtnRose"] = "РОЗЫ x{0}",
                ["UiBtnSunflower"] = "ПОДСОЛНУХИ x{0}",
                ["UiBtnOrchid"] = "ОРХИДЕИ x{0}",
                ["UiTripleHeader"] = "ТРОЙНОЕ ПОДНОШЕНИЕ — по {0} шт. каждого вида (+{1} XP + особый паек + объявление)",
                ["UiBtnTriple"] = "ПОДНЕСТИ ВСЕ ТРИ ВИДА (ПО {0} ШТ.)",
                ["UiBtnClaim"] = "ЗАБРАТЬ ОТЛОЖЕННЫЙ ПАЕК ({0})",
                ["UiBtnClose"] = "ЗАКРЫТЬ",
                ["Flower.rose"] = "Розы",
                ["Flower.sunflower"] = "Подсолнухи",
                ["Flower.orchid"] = "Орхидеи",
                ["MsgSingleReward"] = "<color=#E4B852>[Минправды]</color> Ваше добровольное подношение ({0} x{1}) учтено; подозрение в мыслепреступлении снижено на 12%. Паек соответствия: <color=#F7E8B6>{2}</color>{3}.",
                ["MsgTripleBroadcast"] = "<color=#E25A5A>[Минлюб]</color> Благодарность: житель <color=#F5D57A>{0}</color> добровольно поднес все три цветка на Площади Победы с подтвержденной чистотой помыслов. Выдан особый паек: <color=#F7E8B6>{1}</color>{2}!",
                ["MsgXpSuffix"] = " (+{0} XP)",
                ["MsgNotEnoughSingle"] = "<color=#E25A5A>[Минлюб]</color> Камеры фиксируют нехватку цветов. Принесите минимум {0} шт. ({1}).",
                ["MsgNotEnoughTriple"] = "<color=#E25A5A>[Минлюб]</color> Неполный букет. Принесите по {0} роз, подсолнухов и орхидей.",
                ["MsgQuotaFull"] = "<color=#F5C97A>[Минизоб]</color> Житель {0}, дневной лимит лояльности ({1}) исчерпан. Избыточное рвение тратит ресурсы — вернитесь к бочкам.",
                ["MsgTooFar"] = "<color=#E25A5A>[Минлюб]</color> Встаньте перед алтарем на Площади Победы для прохождения проверки.",
                ["MsgPendingAdded"] = "<color=#F5C97A>[Минизоб]</color> Инвентарь полон — {0} предм. сохранены в очереди алтаря. Освободите место и откройте алтарь снова.",
                ["MsgPendingClaimed"] = "<color=#E4B852>[Минизоб]</color> Получено предметов из очереди: {0}. Осталось: {1}.",
                ["MsgPendingStillFull"] = "<color=#E25A5A>[Минизоб]</color> В инвентаре по-прежнему нет места.",
                ["MsgBuildBlocked"] = "<color=#E25A5A>[Минлюб]</color> Строительство на территории Площади Победы запрещено.",
                ["MsgNoPermission"] = "У вас нет прав на эту команду.",
                ["MsgPosterApplied"] = "Плакат '{0}' применен к {1} табличкам.",
                ["MsgPosterMissing"] = "Файл плаката не найден: {0}",
                ["MsgNoSignLook"] = "Посмотрите прямо на рамку или табличку в пределах 15 м.",
                ["MsgTpNoPlaza"] = "Площадь Победы еще не возведена на этой карте."
            };

            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(ru, this, "ru");
        }

        private void Init()
        {
            permission.RegisterPermission(PermAdmin, this);
            LoadData();
            ApplySearchLightUseLockPatch();
        }

        private void ApplySearchLightUseLockPatch()
        {
            try
            {
                harmony = new Harmony(HarmonyId);
                MethodInfo target = typeof(SearchLight).GetMethod("RPC_UseLight", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                MethodInfo prefix = typeof(VictoryPlaza).GetMethod(nameof(PrefixSearchLightUse), BindingFlags.Static | BindingFlags.NonPublic);
                if (target != null && prefix != null)
                {
                    harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                }
            }
            catch (Exception ex)
            {
                PrintWarning("Failed to patch SearchLight.RPC_UseLight: " + ex.Message);
            }
        }

        private static bool PrefixSearchLightUse(SearchLight __instance)
        {
            if (LockedSearchLightIds.Count == 0 || __instance == null || __instance.net == null) return true;
            return !LockedSearchLightIds.Contains(__instance.net.ID.Value);
        }

        private void OnServerInitialized()
        {
            if (dataLoadFailed)
            {
                PrintError("VictoryPlaza paused because existing data file failed to load. Fix or restore the data file and reload; original file will NOT be overwritten.");
                return;
            }
            VerifyWipeIdentity();
            saveTimer = timer.Every(120f, SaveDataIfDirty);

            if (!settings.Enabled) return;

            startupTimer = timer.Once(3f, () =>
            {
                if (!RestoreExistingPlaza() && settings.AutoSpawnOnStartup)
                {
                    SpawnPlazaAuto();
                }
            });
        }

        private void OnServerSave()
        {
            SaveDataIfDirty();
        }

        private void Unload()
        {
            startupTimer?.Destroy();
            startupTimer = null;
            debouncedSaveTimer?.Destroy();
            debouncedSaveTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                RemoveMapMarker();
                SaveData();
            }
            finally
            {
                if (harmony != null)
                {
                    harmony.UnpatchAll(HarmonyId);
                    harmony = null;
                }
                LockedSearchLightIds.Clear();

                foreach (ulong uid in openUiPlayers.ToArray())
                {
                    BasePlayer p = BasePlayer.FindByID(uid);
                    if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, UiPanelName);
                }
                openUiPlayers.Clear();
                buildWarnCooldown.Clear();
                actionCooldown.Clear();
            }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player != null)
            {
                openUiPlayers.Remove(player.userID);
                buildWarnCooldown.Remove(player.userID);
                actionCooldown.Remove(player.userID);
            }
        }

        private void LoadData()
        {
            dataLoadFailed = false;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                try
                {
                    StoreData loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                    if (loaded == null)
                    {
                        dataLoadFailed = true;
                        PrintError("VictoryPlaza data file exists but deserialized to null; write-back locked to protect original save.");
                        store = new StoreData();
                    }
                    else
                    {
                        store = loaded;
                    }
                }
                catch (Exception ex)
                {
                    dataLoadFailed = true;
                    PrintError("Failed reading existing VictoryPlaza data; write-back locked to protect original save: " + ex.Message);
                    store = new StoreData();
                }
            }
            else
            {
                store = new StoreData();
            }

            if (store.PosterNetIds == null) store.PosterNetIds = new List<ulong>();
            if (store.EntityNetIds == null) store.EntityNetIds = new List<ulong>();
            if (store.DailyRecords == null) store.DailyRecords = new Dictionary<ulong, PlayerDailyRecord>();
            if (store.PendingItems == null) store.PendingItems = new Dictionary<ulong, List<PendingRewardItem>>();
        }

        private void VerifyWipeIdentity()
        {
            if (dataLoadFailed || store == null) return;
            string wipeId = SaveRestore.WipeId ?? string.Empty;
            uint seed = World.Seed;
            uint size = World.Size;

            if (store.WipeId != wipeId || store.Seed != seed || store.WorldSize != size)
            {
                Puts($"Map/wipe changed ({store.WipeId}/{store.Seed} -> {wipeId}/{seed}); resetting VictoryPlaza placement & wipe-bound queues.");
                store = new StoreData
                {
                    WipeId = wipeId,
                    Seed = seed,
                    WorldSize = size
                };
                dataDirty = true;
                SaveData();
            }
        }

        private void ScheduleDebouncedSave()
        {
            dataDirty = true;
            if (debouncedSaveTimer != null && !debouncedSaveTimer.Destroyed) return;
            debouncedSaveTimer = timer.Once(2.5f, () =>
            {
                debouncedSaveTimer = null;
                SaveDataIfDirty();
            });
        }

        private void SaveDataIfDirty()
        {
            if (dataDirty) SaveData();
        }

        private void SaveData()
        {
            if (dataLoadFailed || store == null) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, store);
                dataDirty = false;
                debouncedSaveTimer?.Destroy();
                debouncedSaveTimer = null;
            }
            catch (Exception ex)
            {
                PrintError("Failed saving VictoryPlaza data: " + ex.Message);
            }
        }

        #endregion

        #region Hot-Path Protection & Altar Interaction Hooks

        private object CanLootEntity(BasePlayer player, StorageContainer container)
        {
            if (container == null || container.net == null || altarNetId == 0 || container.net.ID.Value != altarNetId)
            {
                return null;
            }

            if (player == null || !player.IsConnected) return false;
            OpenKioskUi(player);
            return false;
        }

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null || entity.net == null || plazaEntityIds.Count == 0) return null;
            if (!plazaEntityIds.Contains(entity.net.ID.Value)) return null;

            if (info != null)
            {
                info.damageTypes.ScaleAll(0f);
                info.DoHitEffects = false;
                info.HitMaterial = 0;
            }
            return true;
        }

        private object CanPickupEntity(BasePlayer player, BaseEntity entity)
        {
            if (entity == null || entity.net == null || plazaEntityIds.Count == 0) return null;
            if (!plazaEntityIds.Contains(entity.net.ID.Value)) return null;
            return false;
        }

        private object OnHammerHit(BasePlayer player, HitInfo info)
        {
            BaseEntity hit = info?.HitEntity;
            if (hit == null || hit.net == null || plazaEntityIds.Count == 0) return null;
            if (!plazaEntityIds.Contains(hit.net.ID.Value)) return null;
            return false;
        }

        private object CanDemolish(BasePlayer player, BuildingBlock block)
        {
            if (block == null || block.net == null || plazaEntityIds.Count == 0) return null;
            if (!plazaEntityIds.Contains(block.net.ID.Value)) return null;
            return false;
        }

        private object OnStructureUpgrade(BuildingBlock block, BasePlayer player, BuildingGrade.Enum grade)
        {
            if (block == null || block.net == null || plazaEntityIds.Count == 0) return null;
            if (!plazaEntityIds.Contains(block.net.ID.Value)) return null;
            return false;
        }

        private object CanUpdateSign(BasePlayer player, Signage sign)
        {
            if (sign == null || sign.net == null || plazaEntityIds.Count == 0) return null;
            if (!plazaEntityIds.Contains(sign.net.ID.Value)) return null;
            if (player != null && HasAdmin(player)) return null;
            return false;
        }

        private object CanMountEntity(BasePlayer player, BaseMountable entity)
        {
            if (entity == null || entity.net == null || plazaEntityIds.Count == 0) return null;
            if (!plazaEntityIds.Contains(entity.net.ID.Value)) return null;
            return false;
        }

        private object CanBuild(Planner planner, Construction prefab, Construction.Target target)
        {
            if (!hasActivePlaza || protectionRadiusSq <= 0f) return null;

            BasePlayer player = planner?.GetOwnerPlayer();
            if (player != null && HasAdmin(player)) return null;

            Vector3 pos = target.position;
            if (pos == Vector3.zero && target.entity != null) pos = target.entity.transform.position;

            float dx = pos.x - plazaCenter.x;
            float dz = pos.z - plazaCenter.z;
            if ((dx * dx + dz * dz) > protectionRadiusSq) return null;

            if (player != null)
            {
                float now = Time.realtimeSinceStartup;
                if (!buildWarnCooldown.TryGetValue(player.userID, out float last) || now - last >= 3f)
                {
                    buildWarnCooldown[player.userID] = now;
                    SendLocalized(player, "MsgBuildBlocked");
                }
            }
            return false;
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity == null || entity.net == null || plazaEntityIds.Count == 0) return;
            ulong id = entity.net.ID.Value;
            if (!plazaEntityIds.Remove(id)) return;

            posterEntityIds.Remove(id);
            LockedSearchLightIds.Remove(id);
            if (id == altarNetId) altarNetId = 0;
        }

        #endregion

        #region Plaza Restoration, Spawning & Site Selection

        private bool RestoreExistingPlaza()
        {
            if (!store.PlazaSpawned || store.EntityNetIds.Count == 0) return false;

            plazaEntityIds.Clear();
            posterEntityIds.Clear();
            LockedSearchLightIds.Clear();
            altarNetId = 0;

            int aliveCount = 0;
            var keptIds = new List<ulong>(store.EntityNetIds.Count);
            var keptPosters = new List<ulong>();

            foreach (ulong id in store.EntityNetIds)
            {
                BaseNetworkable net = BaseNetworkable.serverEntities.Find(new NetworkableId(id));
                BaseEntity ent = net as BaseEntity;
                if (ent == null || ent.IsDestroyed) continue;

                aliveCount++;
                keptIds.Add(id);
                plazaEntityIds.Add(id);
                ProtectEntity(ent);

                if (ent is FrankensteinTable)
                {
                    altarNetId = id;
                }
                else if (ent is Signage)
                {
                    posterEntityIds.Add(id);
                    keptPosters.Add(id);
                }
            }

            if (aliveCount < 5)
            {
                Puts($"Stored Victory Plaza has only {aliveCount} live entities; will respawn cleanly.");
                DespawnPlazaInternal();
                return false;
            }

            plazaCenter = new Vector3(store.CenterX, store.CenterY, store.CenterZ);
            plazaYaw = store.RotationY;
            hasActivePlaza = true;

            // Ensure altar and searchlights are intact
            if (altarNetId == 0 && settings.Props.SpawnAltarIfMissing)
            {
                SpawnAltarProp();
            }

            store.EntityNetIds = keptIds;
            store.PosterNetIds = keptPosters;
            store.AltarNetId = altarNetId;
            dataDirty = true;

            ReapplyPosterToPlazaSigns(settings.PosterFileName);
            ConfigurePlazaSearchLights();
            EnsureMapMarker();

            Puts($"Restored Victory Plaza at {plazaCenter} ({plazaEntityIds.Count} entities, altar={altarNetId}, posters={posterEntityIds.Count}).");
            return true;
        }

        private bool SpawnPlazaAuto()
        {
            if (!FindBestSite(out Vector3 sitePos, out float yaw))
            {
                PrintWarning("VictoryPlaza could not find a flat clear site automatically. Use '/vp spawn here' to place it manually.");
                return false;
            }

            return SpawnPlazaAt(sitePos, yaw);
        }

        private bool SpawnPlazaAt(Vector3 groundCenter, float yawDeg)
        {
            if (isSpawning) return false;
            if (CopyPaste == null || !CopyPaste.IsLoaded)
            {
                PrintWarning("CopyPaste plugin is not loaded; cannot spawn Victory Plaza.");
                return false;
            }

            DespawnPlazaInternal();
            isSpawning = true;

            Vector3 origin = new Vector3(groundCenter.x, groundCenter.y + settings.FoundationRaise, groundCenter.z);
            plazaCenter = origin;
            plazaYaw = yawDeg;

            var pasteArgs = new[]
            {
                "stability", "false",
                "deployables", "true",
                "inventories", "false",
                "autoheight", "false",
                "entityowner", "false",
                "auth", "false"
            };

            Action<BaseEntity> onEntitySpawned = ent =>
            {
                if (ent == null || ent.IsDestroyed || ent.net == null) return;
                RegisterPlazaEntity(ent);
            };

            Action onPasteComplete = () =>
            {
                isSpawning = false;
                FinalizePlazaAfterPaste();
            };

            object res = CopyPaste.Call("TryPasteFromVector3", origin, yawDeg * Mathf.Deg2Rad, settings.CopyPasteFile, pasteArgs, onPasteComplete, onEntitySpawned);
            if (res is string err && !string.IsNullOrEmpty(err))
            {
                isSpawning = false;
                PrintWarning($"CopyPaste failed for '{settings.CopyPasteFile}': {err}");
                DespawnPlazaInternal();
                return false;
            }

            return true;
        }

        private void FinalizePlazaAfterPaste()
        {
            hasActivePlaza = true;

            // Spawn altar if template did not include one
            if (altarNetId == 0 && settings.Props.SpawnAltarIfMissing)
            {
                SpawnAltarProp();
            }

            // Spawn XXL posters if template did not include any Signage
            if (posterEntityIds.Count == 0)
            {
                if (settings.Props.SpawnFrontPosterIfMissing)
                {
                    SpawnPropByShortname(ShortPosterXxl, settings.Props.FrontPosterOffset);
                }
                if (settings.Props.SpawnBackPosterIfMissing)
                {
                    SpawnPropByShortname(ShortPosterXxl, settings.Props.BackPosterOffset);
                }
            }

            if (settings.Props.SpawnSearchLights && settings.Props.SearchLightOffsets != null)
            {
                foreach (Vec3Offset off in settings.Props.SearchLightOffsets)
                {
                    SpawnPropByShortname(ShortSearchLight, off);
                }
            }

            if (settings.Props.SpawnSpeakers && settings.Props.SpeakerOffsets != null)
            {
                foreach (Vec3Offset off in settings.Props.SpeakerOffsets)
                {
                    SpawnPropByShortname(ShortSpeaker, off);
                }
            }

            if (settings.Props.SpawnCameras && settings.Props.CameraOffsets != null)
            {
                foreach (Vec3Offset off in settings.Props.CameraOffsets)
                {
                    SpawnPropByShortname(ShortCamera, off);
                }
            }

            if (settings.Props.SpawnBarricades && settings.Props.BarricadeOffsets != null)
            {
                foreach (Vec3Offset off in settings.Props.BarricadeOffsets)
                {
                    Vector3 worldPos = LocalToWorld(off);
                    float terrainY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(worldPos) : worldPos.y;
                    worldPos.y = terrainY;
                    Quaternion worldRot = Quaternion.Euler(0f, plazaYaw + off.Yaw, 0f);
                    SpawnDeployable(ShortBarricade, worldPos, worldRot);
                }
            }

            store.PlazaSpawned = true;
            store.CenterX = plazaCenter.x;
            store.CenterY = plazaCenter.y;
            store.CenterZ = plazaCenter.z;
            store.RotationY = plazaYaw;
            store.AltarNetId = altarNetId;
            store.EntityNetIds = plazaEntityIds.ToList();
            store.PosterNetIds = posterEntityIds.ToList();
            dataDirty = true;
            SaveData();

            ConfigurePlazaSearchLights();
            EnsureMapMarker();

            // Apply poster texture on next frame so newly spawned Signage network state is ready
            NextTick(() =>
            {
                int applied = ReapplyPosterToPlazaSigns(settings.PosterFileName);
                Puts($"Victory Plaza erected at {plazaCenter} (yaw={plazaYaw:F1}, entities={plazaEntityIds.Count}, altar={altarNetId}, posters={applied}).");
            });
        }

        private void SpawnAltarProp()
        {
            BaseEntity ent = SpawnPropByShortname(ShortAltar, settings.Props.AltarOffset);
            if (ent != null && ent.net != null)
            {
                altarNetId = ent.net.ID.Value;
                if (ent is StorageContainer sc && sc.inventory != null)
                {
                    sc.inventory.SetLocked(true);
                }
            }
        }

        private BaseEntity SpawnPropByShortname(string shortname, Vec3Offset offset)
        {
            if (offset == null) return null;
            Vector3 worldPos = LocalToWorld(offset);
            Quaternion worldRot = Quaternion.Euler(0f, plazaYaw + offset.Yaw, 0f);
            return SpawnDeployable(shortname, worldPos, worldRot);
        }

        private BaseEntity SpawnDeployable(string shortname, Vector3 worldPos, Quaternion worldRot)
        {
            string prefab = ResolveDeployablePrefab(shortname);
            if (string.IsNullOrEmpty(prefab))
            {
                PrintWarning($"Could not resolve deployable prefab for shortname '{shortname}'.");
                return null;
            }

            BaseEntity ent = GameManager.server.CreateEntity(prefab, worldPos, worldRot, true);
            if (ent == null) return null;

            ent.enableSaving = true;
            ent.OwnerID = 0UL;
            ent.Spawn();
            RegisterPlazaEntity(ent);
            return ent;
        }

        private void RegisterPlazaEntity(BaseEntity ent)
        {
            if (ent == null || ent.IsDestroyed || ent.net == null) return;
            ulong id = ent.net.ID.Value;
            plazaEntityIds.Add(id);
            ProtectEntity(ent);

            if (ent is FrankensteinTable && altarNetId == 0)
            {
                altarNetId = id;
                if (ent is StorageContainer sc && sc.inventory != null)
                {
                    sc.inventory.SetLocked(true);
                }
            }
            else if (ent is Signage)
            {
                posterEntityIds.Add(id);
            }
        }

        private void ProtectEntity(BaseEntity ent)
        {
            if (ent == null || ent.IsDestroyed) return;

            if (ent is BuildingBlock block && block.grade == BuildingGrade.Enum.TopTier && settings != null && settings.HqmBuildingSkinId != 0UL)
            {
                if (block.skinID != settings.HqmBuildingSkinId)
                {
                    block.ChangeGradeAndSkin(BuildingGrade.Enum.TopTier, settings.HqmBuildingSkinId, false, true);
                }
            }

            if (ent is StabilityEntity stab)
            {
                stab.grounded = true;
            }

            if (ent is DecayEntity decay)
            {
                decay.CancelInvoke("DecayTick");
            }

            if (ent is Signage sign)
            {
                sign.SetFlag(BaseEntity.Flags.Locked, true);
            }

            if (ent is StorageContainer sc && ent is FrankensteinTable && sc.inventory != null)
            {
                sc.inventory.SetLocked(true);
            }
        }

        private void ConfigurePlazaSearchLights()
        {
            if (settings?.Props == null) return;
            LockedSearchLightIds.Clear();
            Vector3 aimWorld = LocalToWorld(settings.Props.SearchLightAimTarget);

            foreach (ulong id in plazaEntityIds)
            {
                BaseNetworkable net = BaseNetworkable.serverEntities.Find(new NetworkableId(id));
                if (net is SearchLight sl && !sl.IsDestroyed)
                {
                    LockedSearchLightIds.Add(id);
                    sl.needsBuildingPrivilegeToUse = true;
                    sl.SetTargetAimpoint(aimWorld);
                    sl.SetFlag(BaseEntity.Flags.Reserved8, true);
                    sl.SetFlag(BaseEntity.Flags.On, true);
                    sl.SetFlag(BaseEntity.Flags.Reserved5, true); // Hide client-side Use prompt
                    sl.SendNetworkUpdate();
                }
            }
        }

        private void DespawnPlazaInternal()
        {
            RemoveMapMarker();

            foreach (ulong id in plazaEntityIds.ToArray())
            {
                BaseNetworkable net = BaseNetworkable.serverEntities.Find(new NetworkableId(id));
                if (net != null && !net.IsDestroyed)
                {
                    net.Kill();
                }
            }

            plazaEntityIds.Clear();
            posterEntityIds.Clear();
            LockedSearchLightIds.Clear();
            altarNetId = 0;
            hasActivePlaza = false;

            if (store != null)
            {
                store.PlazaSpawned = false;
                store.AltarNetId = 0;
                store.EntityNetIds.Clear();
                store.PosterNetIds.Clear();
                dataDirty = true;
                SaveData();
            }
        }

        private Vector3 LocalToWorld(Vec3Offset off)
        {
            Quaternion rot = Quaternion.Euler(0f, plazaYaw, 0f);
            return plazaCenter + rot * new Vector3(off.X, off.Y, off.Z);
        }

        private static string ResolveDeployablePrefab(string shortname)
        {
            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null) return null;
            ItemModDeployable deployable = def.GetComponent<ItemModDeployable>();
            return deployable?.entityPrefab?.resourcePath;
        }

        private bool FindBestSite(out Vector3 bestPos, out float bestYaw)
        {
            bestPos = Vector3.zero;
            bestYaw = 0f;

            if (TerrainMeta.HeightMap == null) return false;
            SiteSearchConfig cfg = settings.SiteSearch;

            float halfWorld = World.Size * 0.5f - cfg.EdgeMargin;
            if (halfWorld < 150f) halfWorld = 150f;

            var monuments = CollectMonuments();
            var roadPolylines = CollectPathPoints();

            float bestScore = float.MaxValue;
            bool found = false;

            int totalAttempts = Mathf.Clamp(cfg.CandidateAttempts, 100, 2000);
            float maxSearchR = Mathf.Min(cfg.MaxCenterRadius, halfWorld);

            for (int i = 0; i < totalAttempts; i++)
            {
                // Spiral-weighted random sampling: prefer closer to map center first
                float t = (float)i / totalAttempts;
                float radius = Mathf.Lerp(cfg.MinCenterRadius, maxSearchR, Mathf.Sqrt(UnityEngine.Random.Range(0f, 1f)) * (0.4f + 0.6f * t));
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                float x = Mathf.Cos(angle) * radius;
                float z = Mathf.Sin(angle) * radius;

                if (Mathf.Abs(x) > halfWorld || Mathf.Abs(z) > halfWorld) continue;

                float y = TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z));
                Vector3 candidate = new Vector3(x, y, z);

                // Water check
                if (TerrainMeta.WaterMap != null)
                {
                    float waterY = TerrainMeta.WaterMap.GetHeight(candidate);
                    if (y < waterY + cfg.MinWaterMargin) continue;
                }

                // Topology check: avoid ocean, river, lake, cliff, monument, road, rail, building
                if (TerrainMeta.TopologyMap != null)
                {
                    int topo = TerrainMeta.TopologyMap.GetTopology(candidate, cfg.FootprintHalfSize);
                    const int forbidden =
                        (int)TerrainTopology.Enum.Ocean |
                        (int)TerrainTopology.Enum.River |
                        (int)TerrainTopology.Enum.Lake |
                        (int)TerrainTopology.Enum.Cliff |
                        (int)TerrainTopology.Enum.Cliffside |
                        (int)TerrainTopology.Enum.Monument |
                        (int)TerrainTopology.Enum.Road |
                        (int)TerrainTopology.Enum.Roadside |
                        (int)TerrainTopology.Enum.Rail |
                        (int)TerrainTopology.Enum.Railside |
                        (int)TerrainTopology.Enum.Building |
                        (int)TerrainTopology.Enum.Offshore;
                    if ((topo & forbidden) != 0) continue;
                }

                // Flatness check across 9 footprint sample points
                float minH = y, maxH = y;
                float maxSlope = TerrainMeta.HeightMap.GetSlope(candidate);
                bool steep = maxSlope > cfg.MaxSlopeDegrees;

                if (!steep)
                {
                    float h = cfg.FootprintHalfSize;
                    Vector3[] pts =
                    {
                        new Vector3(x - h, 0f, z - h),
                        new Vector3(x + h, 0f, z - h),
                        new Vector3(x - h, 0f, z + h),
                        new Vector3(x + h, 0f, z + h),
                        new Vector3(x, 0f, z - h),
                        new Vector3(x, 0f, z + h),
                        new Vector3(x - h, 0f, z),
                        new Vector3(x + h, 0f, z)
                    };
                    foreach (Vector3 pt in pts)
                    {
                        float py = TerrainMeta.HeightMap.GetHeight(pt);
                        if (py < minH) minH = py;
                        if (py > maxH) maxH = py;
                        float s = TerrainMeta.HeightMap.GetSlope(pt);
                        if (s > maxSlope) maxSlope = s;
                    }
                    if (maxH - minH > cfg.MaxHeightDelta || maxSlope > cfg.MaxSlopeDegrees) continue;
                }
                else
                {
                    continue;
                }

                // Monument / safe-zone prevent-building trigger check
                if (Physics.CheckCapsule(candidate + Vector3.up * 0.5f, candidate + Vector3.up * 12f,
                    cfg.FootprintHalfSize + 4f, Rust.Layers.Mask.Prevent_Building, QueryTriggerInteraction.Collide))
                {
                    continue;
                }

                // Monument distance check
                if (monuments != null && IsNearMonument(candidate, monuments, cfg.MinMonumentDistance)) continue;

                // Road & rail distance check
                if (IsNearPolyline(candidate, roadPolylines, cfg.MinRoadRailDistance)) continue;

                // Player buildings / cupboards check
                if (HasNearbyBuilding(candidate, cfg.MinPlayerBuildingDistance)) continue;

                // Score: lower height delta & closer to map center wins
                float score = (maxH - minH) * 250f + maxSlope * 20f + radius * 0.25f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestPos = new Vector3(x, (minH + maxH) * 0.5f, z);
                    // Face toward map center (0,0) so players arriving from center see the front steps & poster
                    Vector3 toCenter = new Vector3(-x, 0f, -z);
                    bestYaw = toCenter.sqrMagnitude > 1f ? Quaternion.LookRotation(toCenter.normalized).eulerAngles.y : 0f;
                    found = true;
                }
            }

            return found;
        }

        private static List<MonumentInfo> CollectMonuments()
        {
            if (TerrainMeta.Path != null && TerrainMonumentsField?.GetValue(TerrainMeta.Path) is List<MonumentInfo> cached && cached.Count > 0)
            {
                return cached;
            }
            return UnityEngine.Object.FindObjectsOfType<MonumentInfo>()?.ToList() ?? new List<MonumentInfo>();
        }

        private static List<Vector3[]> CollectPathPoints()
        {
            var list = new List<Vector3[]>();
            if (TerrainMeta.Path == null) return list;

            if (TerrainRoadsField?.GetValue(TerrainMeta.Path) is List<PathList> roads)
            {
                foreach (PathList path in roads)
                {
                    if (path?.Path?.Points != null && path.Path.Points.Length > 0) list.Add(path.Path.Points);
                }
            }
            if (TerrainRailsField?.GetValue(TerrainMeta.Path) is List<PathList> rails)
            {
                foreach (PathList path in rails)
                {
                    if (path?.Path?.Points != null && path.Path.Points.Length > 0) list.Add(path.Path.Points);
                }
            }
            return list;
        }

        private static bool IsNearMonument(Vector3 pos, List<MonumentInfo> monuments, float minDist)
        {
            float minDistSq = minDist * minDist;
            foreach (MonumentInfo m in monuments)
            {
                if (m == null) continue;
                float extra = Mathf.Max(m.Bounds.extents.x, m.Bounds.extents.z);
                float req = minDist + extra;
                Vector3 mp = m.transform.position;
                float dx = pos.x - mp.x;
                float dz = pos.z - mp.z;
                if (dx * dx + dz * dz < req * req) return true;
            }
            return false;
        }

        private static bool IsNearPolyline(Vector3 pos, List<Vector3[]> polylines, float minDist)
        {
            float minDistSq = minDist * minDist;
            foreach (Vector3[] pts in polylines)
            {
                for (int i = 0; i < pts.Length; i++)
                {
                    float dx = pos.x - pts[i].x;
                    float dz = pos.z - pts[i].z;
                    if (dx * dx + dz * dz < minDistSq) return true;
                }
            }
            return false;
        }

        private static bool HasNearbyBuilding(Vector3 pos, float radius)
        {
            var hits = Facepunch.Pool.Get<List<BaseEntity>>();
            try
            {
                Vis.Entities(pos, radius, hits, LayerMask.GetMask("Construction", "Deployed"));
                foreach (BaseEntity e in hits)
                {
                    if (e != null && !e.IsDestroyed && (e is BuildingBlock || e is BuildingPrivlidge))
                    {
                        return true;
                    }
                }
                return false;
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref hits);
            }
        }

        #endregion

        #region Native Poster Rendering (Zero SignArtist / libgdiplus)

        private string GetPosterDirectory()
        {
            string dir = Path.Combine(Interface.Oxide.DataDirectory, "VictoryPlaza");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        private bool TryLoadPosterBytes(string filename, out byte[] bytes, out string fullPath)
        {
            bytes = null;
            string safeName = Path.GetFileName(filename ?? string.Empty);
            fullPath = Path.Combine(GetPosterDirectory(), safeName);
            if (string.IsNullOrEmpty(safeName) || !File.Exists(fullPath)) return false;

            bytes = File.ReadAllBytes(fullPath);
            return bytes != null && bytes.Length > 0;
        }

        private int ReapplyPosterToPlazaSigns(string filename)
        {
            if (!TryLoadPosterBytes(filename, out byte[] bytes, out string fullPath))
            {
                PrintWarning($"Poster image not found at '{fullPath}'; signs remain blank.");
                return 0;
            }

            int applied = 0;
            foreach (ulong id in posterEntityIds.ToArray())
            {
                BaseNetworkable net = BaseNetworkable.serverEntities.Find(new NetworkableId(id));
                if (net is Signage sign && !sign.IsDestroyed)
                {
                    if (ApplyBytesToSignage(sign, bytes, lockSign: true)) applied++;
                }
            }
            return applied;
        }

        private static bool ApplyBytesToSignage(Signage sign, byte[] imageBytes, bool lockSign)
        {
            if (sign == null || sign.IsDestroyed || sign.net == null || imageBytes == null || imageBytes.Length == 0)
            {
                return false;
            }

            if (sign.textureIDs == null || sign.textureIDs.Length == 0)
            {
                sign.textureIDs = new uint[Mathf.Max(1, sign.GetTextureCRCs()?.Length ?? 1)];
            }

            uint crc = FileStorage.server.Store(sign.net.ID, 0UL, FileStorage.Type.png, imageBytes);
            sign.textureIDs[0] = crc;
            if (lockSign)
            {
                sign.SetFlag(BaseEntity.Flags.Locked, true);
            }
            sign.SendNetworkUpdate();
            return true;
        }

        #endregion

        #region Map Marker via EventCore

        private void EnsureMapMarker()
        {
            RemoveMapMarker();
            if (!hasActivePlaza || !settings.MapMarker.Enabled) return;
            if (EventCore == null || !EventCore.IsLoaded) return;

            object idObj = EventCore.Call(
                "CreateMarker",
                EventTag,
                plazaCenter,
                settings.MapMarker.Label,
                settings.MapMarker.Radius,
                settings.MapMarker.ColorHex,
                settings.MapMarker.Alpha,
                settings.MapMarker.OutlineHex);

            activeMarkerId = idObj as string;
        }

        private void RemoveMapMarker()
        {
            if (EventCore != null && EventCore.IsLoaded)
            {
                if (!string.IsNullOrEmpty(activeMarkerId))
                {
                    EventCore.Call("RemoveMarker", activeMarkerId);
                }
                EventCore.Call("RemoveMarkersByEvent", EventTag);
            }
            activeMarkerId = null;
        }

        #endregion

        #region Loyalty Offering Logic & Rewards

        private string GetCurrentDayKey()
        {
            DateTime localNow = DateTime.UtcNow.AddHours(settings.ResetUtcOffsetHours);
            if (localNow.Hour < settings.ResetLocalHour)
            {
                localNow = localNow.AddDays(-1);
            }
            return localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private PlayerDailyRecord GetOrResetDailyRecord(ulong userId)
        {
            string today = GetCurrentDayKey();
            if (!store.DailyRecords.TryGetValue(userId, out PlayerDailyRecord rec) || rec == null)
            {
                rec = new PlayerDailyRecord { DayKey = today };
                store.DailyRecords[userId] = rec;
                dataDirty = true;
            }
            else if (rec.DayKey != today)
            {
                rec.DayKey = today;
                rec.UsedToday = 0;
                dataDirty = true;
            }
            return rec;
        }

        private int GetPendingCount(ulong userId)
        {
            return store.PendingItems.TryGetValue(userId, out List<PendingRewardItem> list) && list != null ? list.Count : 0;
        }

        private bool IsPlayerNearAltar(BasePlayer player)
        {
            if (player == null || !player.IsConnected || altarNetId == 0) return false;
            BaseNetworkable net = BaseNetworkable.serverEntities.Find(new NetworkableId(altarNetId));
            BaseEntity altar = net as BaseEntity;
            if (altar == null || altar.IsDestroyed) return false;
            return Vector3.Distance(player.transform.position, altar.transform.position) <= settings.InteractMaxDistance;
        }

        private static int CountItem(BasePlayer player, string shortname)
        {
            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null || player?.inventory == null) return 0;
            return player.inventory.GetAmount(def.itemid);
        }

        private static bool TryTakeItem(BasePlayer player, string shortname, int amount)
        {
            if (amount <= 0) return true;
            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null || player?.inventory == null) return false;
            if (player.inventory.GetAmount(def.itemid) < amount) return false;
            int taken = player.inventory.Take(null, def.itemid, amount);
            return taken >= amount;
        }

        private void HandleSingleOffering(BasePlayer player, string flowerShortname)
        {
            if (flowerShortname != FlowerRose && flowerShortname != FlowerSunflower && flowerShortname != FlowerOrchid) return;
            if (!ValidateOfferingPreconditions(player, out PlayerDailyRecord rec)) return;

            int cost = settings.SingleFlowerCost;
            if (CountItem(player, flowerShortname) < cost)
            {
                string flowerName = Msg(player, "Flower." + flowerShortname);
                SendLocalized(player, "MsgNotEnoughSingle", cost, flowerName);
                OpenKioskUi(player);
                return;
            }

            RewardEntryConfig picked = RollWeighted(settings.SinglePool);
            if (picked == null) return;

            if (!TryTakeItem(player, flowerShortname, cost))
            {
                OpenKioskUi(player);
                return;
            }

            rec.UsedToday++;
            rec.TotalSingle++;
            dataDirty = true;

            int queued = GrantRewardEntry(player, picked, out string rewardLabel);
            int xpGranted = GrantExperience(player, settings.SingleFlowerXp, "victory_plaza_single");
            string xpSuffix = xpGranted > 0 ? Msg(player, "MsgXpSuffix", xpGranted) : string.Empty;

            string fName = Msg(player, "Flower." + flowerShortname);
            SendLocalized(player, "MsgSingleReward", fName, cost, rewardLabel, xpSuffix);
            if (queued > 0) SendLocalized(player, "MsgPendingAdded", queued);

            ScheduleDebouncedSave();
            OpenKioskUi(player);
        }

        private void HandleTripleOffering(BasePlayer player)
        {
            if (!ValidateOfferingPreconditions(player, out PlayerDailyRecord rec)) return;

            int each = settings.TripleFlowerEachCost;
            if (CountItem(player, FlowerRose) < each ||
                CountItem(player, FlowerSunflower) < each ||
                CountItem(player, FlowerOrchid) < each)
            {
                SendLocalized(player, "MsgNotEnoughTriple", each);
                OpenKioskUi(player);
                return;
            }

            RewardEntryConfig picked = RollWeighted(settings.TriplePool);
            if (picked == null) return;

            // Take all three atomically (verify all first, rollback on unlikely failure)
            bool tookRose = TryTakeItem(player, FlowerRose, each);
            bool tookSun = tookRose && TryTakeItem(player, FlowerSunflower, each);
            bool tookOrchid = tookSun && TryTakeItem(player, FlowerOrchid, each);
            if (!tookOrchid)
            {
                if (tookRose) RefundVanillaItem(player, FlowerRose, each);
                if (tookSun) RefundVanillaItem(player, FlowerSunflower, each);
                OpenKioskUi(player);
                return;
            }

            rec.UsedToday++;
            rec.TotalTriple++;
            dataDirty = true;

            int queued = GrantRewardEntry(player, picked, out string _);
            int xpGranted = GrantExperience(player, settings.TripleFlowerXp, "victory_plaza_triple");

            if (settings.TripleFireworkEnabled)
            {
                LaunchCelebratoryFirework();
            }

            BroadcastTripleCommendation(player, picked, xpGranted);
            if (queued > 0) SendLocalized(player, "MsgPendingAdded", queued);

            ScheduleDebouncedSave();
            OpenKioskUi(player);
        }

        private bool ValidateOfferingPreconditions(BasePlayer player, out PlayerDailyRecord rec)
        {
            rec = null;
            if (player == null || !player.IsConnected) return false;

            float now = Time.realtimeSinceStartup;
            if (actionCooldown.TryGetValue(player.userID, out float last) && now - last < 0.75f)
            {
                return false;
            }
            actionCooldown[player.userID] = now;

            if (!IsPlayerNearAltar(player))
            {
                SendLocalized(player, "MsgTooFar");
                CloseKioskUi(player);
                return false;
            }

            rec = GetOrResetDailyRecord(player.userID);
            if (rec.UsedToday >= settings.DailyLimit)
            {
                SendLocalized(player, "MsgQuotaFull", player.displayName, settings.DailyLimit);
                OpenKioskUi(player);
                return false;
            }

            return true;
        }

        private int GrantRewardEntry(BasePlayer player, RewardEntryConfig entry, out string localizedName)
        {
            localizedName = FormatRewardEntryName(entry, player.UserIDString);

            if (entry.Coins > 0.0 && Economics != null && Economics.IsLoaded)
            {
                Economics.Call("Deposit", player.userID, entry.Coins);
            }

            int queuedCount = 0;
            if (entry.Items == null || entry.Items.Count == 0) return 0;

            var grantedItemNames = new List<string>();
            foreach (RewardItemSpec spec in entry.Items)
            {
                if (spec == null || spec.Amount <= 0) continue;

                string resolvedId = ResolveSpecId(spec);
                if (string.IsNullOrWhiteSpace(resolvedId)) continue;

                // If ZaoPills random pick, surface actual pill name to player
                if (string.Equals(spec.Kind, "zao", StringComparison.OrdinalIgnoreCase) &&
                    spec.RandomZaoItemIds != null && spec.RandomZaoItemIds.Count > 0)
                {
                    string pillName = ZaoPills?.Call("ZaoPills_GetDisplayName", resolvedId, player.UserIDString) as string;
                    if (!string.IsNullOrEmpty(pillName))
                    {
                        grantedItemNames.Add(spec.Amount > 1 ? $"{pillName} x{spec.Amount}" : pillName);
                    }
                }

                int remaining = DeliverRewardAmount(player, spec.Kind, resolvedId, spec.Amount);
                if (remaining > 0)
                {
                    EnqueuePendingItem(player.userID, spec.Kind, resolvedId, remaining);
                    queuedCount++;
                }
            }

            if (grantedItemNames.Count > 0 && entry.Coins <= 0.0)
            {
                localizedName = string.Join(" + ", grantedItemNames);
            }

            return queuedCount;
        }

        private int DeliverRewardAmount(BasePlayer player, string kind, string id, int totalAmount)
        {
            if (string.IsNullOrWhiteSpace(id) || totalAmount <= 0) return 0;
            if (player?.inventory == null) return totalAmount;

            string normKind = (kind ?? "vanilla").ToLowerInvariant();
            bool isSignal = normKind == "heli_signal" || normKind == "tank_signal";
            int chunkMax = totalAmount;
            if (isSignal)
            {
                chunkMax = 1;
            }
            else if (normKind == "vanilla")
            {
                ItemDefinition def = ItemManager.FindItemDefinition(id);
                if (def == null) return totalAmount;
                chunkMax = Math.Max(1, def.stackable);
            }

            int left = totalAmount;
            while (left > 0)
            {
                int req = Math.Min(left, chunkMax);
                Item item = CreateRewardItem(normKind, id, req, player);
                if (item == null && normKind == "zao" && req > 1)
                {
                    chunkMax = 1;
                    req = 1;
                    item = CreateRewardItem(normKind, id, 1, player);
                }
                if (item == null)
                {
                    break;
                }

                int before = item.amount;
                if (before <= 0)
                {
                    item.Remove();
                    break;
                }

                if (TryGiveToInventoryStrict(player, item))
                {
                    left -= Math.Min(left, before);
                }
                else
                {
                    int rem = Mathf.Clamp(item.amount, 0, before);
                    item.Remove();
                    int accepted = before - rem;
                    if (accepted > 0)
                    {
                        left -= Math.Min(left, accepted);
                    }
                    break;
                }
            }

            return left;
        }

        private string ResolveSpecId(RewardItemSpec spec)
        {
            switch ((spec.Kind ?? "vanilla").ToLowerInvariant())
            {
                case "zao":
                    if (spec.RandomZaoItemIds != null && spec.RandomZaoItemIds.Count > 0)
                    {
                        return spec.RandomZaoItemIds[UnityEngine.Random.Range(0, spec.RandomZaoItemIds.Count)];
                    }
                    return spec.ZaoItemId;
                case "heli_signal":
                case "tank_signal":
                    return spec.TierKey;
                default:
                    return spec.Shortname;
            }
        }

        private Item CreateRewardItem(string kind, string id, int amount, BasePlayer owner)
        {
            if (string.IsNullOrWhiteSpace(id) || amount <= 0) return null;
            switch ((kind ?? "vanilla").ToLowerInvariant())
            {
                case "zao":
                    if (ZaoPills == null || !ZaoPills.IsLoaded) return null;
                    return ZaoPills.Call("ZaoPills_CreateItem", id, amount, owner) as Item;
                case "heli_signal":
                    if (HeliChallenge == null || !HeliChallenge.IsLoaded) return null;
                    return HeliChallenge.Call("CreateSignal", id) as Item;
                case "tank_signal":
                    if (TankChallenge == null || !TankChallenge.IsLoaded) return null;
                    return TankChallenge.Call("CreateSignal", id) as Item;
                default:
                    return ItemManager.CreateByName(id, amount);
            }
        }

        private static bool TryGiveToInventoryStrict(BasePlayer player, Item item)
        {
            if (player?.inventory == null || item == null) return false;
            if (item.MoveToContainer(player.inventory.containerMain)) return true;
            if (item.MoveToContainer(player.inventory.containerBelt)) return true;
            return false;
        }

        private static void RefundVanillaItem(BasePlayer player, string shortname, int amount)
        {
            Item item = ItemManager.CreateByName(shortname, amount);
            if (item == null) return;
            if (!TryGiveToInventoryStrict(player, item))
            {
                item.Drop(player.GetDropPosition(), player.GetDropVelocity());
            }
        }

        private void EnqueuePendingItem(ulong userId, string kind, string id, int amount)
        {
            if (!store.PendingItems.TryGetValue(userId, out List<PendingRewardItem> list) || list == null)
            {
                list = new List<PendingRewardItem>();
                store.PendingItems[userId] = list;
            }
            list.Add(new PendingRewardItem { Kind = kind ?? "vanilla", Id = id ?? string.Empty, Amount = amount });
            dataDirty = true;
        }

        private void HandleClaimPending(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            if (!IsPlayerNearAltar(player))
            {
                SendLocalized(player, "MsgTooFar");
                CloseKioskUi(player);
                return;
            }

            if (!store.PendingItems.TryGetValue(player.userID, out List<PendingRewardItem> list) || list == null || list.Count == 0)
            {
                OpenKioskUi(player);
                return;
            }

            int claimed = 0;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                PendingRewardItem p = list[i];
                if (p == null || p.Amount <= 0)
                {
                    list.RemoveAt(i);
                    dataDirty = true;
                    continue;
                }

                int remaining = DeliverRewardAmount(player, p.Kind, p.Id, p.Amount);
                if (remaining <= 0)
                {
                    list.RemoveAt(i);
                    claimed++;
                    dataDirty = true;
                }
                else if (remaining < p.Amount)
                {
                    p.Amount = remaining;
                    claimed++;
                    dataDirty = true;
                }
            }

            if (list.Count == 0)
            {
                store.PendingItems.Remove(player.userID);
                dataDirty = true;
            }

            if (claimed > 0)
            {
                SendLocalized(player, "MsgPendingClaimed", claimed, GetPendingCount(player.userID));
                ScheduleDebouncedSave();
            }
            else
            {
                SendLocalized(player, "MsgPendingStillFull");
            }

            OpenKioskUi(player);
        }

        private int GrantExperience(BasePlayer player, int amount, string sourceKey)
        {
            if (amount <= 0 || player == null || CatExperience == null || !CatExperience.IsLoaded) return 0;
            object res = CatExperience.Call("AddXp", player.userID, (double)amount, sourceKey);
            return res is int n ? n : amount;
        }

        private void BroadcastTripleCommendation(BasePlayer actor, RewardEntryConfig entry, int xpGranted)
        {
            foreach (BasePlayer target in BasePlayer.activePlayerList)
            {
                if (target == null || !target.IsConnected) continue;
                string rewardLabel = FormatRewardEntryName(entry, target.UserIDString);
                string xpSuffix = xpGranted > 0 ? Msg(target, "MsgXpSuffix", xpGranted) : string.Empty;
                SendLocalized(target, "MsgTripleBroadcast", actor.displayName, rewardLabel, xpSuffix);
            }
        }

        private void LaunchCelebratoryFirework()
        {
            if (!hasActivePlaza) return;

            int idx = UnityEngine.Random.Range(0, FireworkShortnames.Length);
            string prefab = ResolveDeployablePrefab(FireworkShortnames[idx]) ?? FireworkFallbackPrefabs[idx];
            if (string.IsNullOrEmpty(prefab)) return;

            Vector3 spawnPos = LocalToWorld(new Vec3Offset(0f, 9.2f, -3.0f));
            BaseEntity ent = GameManager.server.CreateEntity(prefab, spawnPos, Quaternion.identity, true);
            if (ent == null) return;

            ent.enableSaving = false;
            ent.Spawn();

            if (ent is BaseFirework fw)
            {
                fw.Ignite(spawnPos);
            }

            timer.Once(12f, () =>
            {
                if (ent != null && !ent.IsDestroyed) ent.Kill();
            });
        }

        private static RewardEntryConfig RollWeighted(List<RewardEntryConfig> pool)
        {
            if (pool == null || pool.Count == 0) return null;
            int total = 0;
            foreach (RewardEntryConfig e in pool)
            {
                if (e != null && e.Weight > 0) total += e.Weight;
            }
            if (total <= 0) return pool[0];

            int roll = UnityEngine.Random.Range(0, total);
            int acc = 0;
            foreach (RewardEntryConfig e in pool)
            {
                if (e == null || e.Weight <= 0) continue;
                acc += e.Weight;
                if (roll < acc) return e;
            }
            return pool[pool.Count - 1];
        }

        private string FormatRewardEntryName(RewardEntryConfig entry, string userId)
        {
            if (entry == null) return string.Empty;
            string code = NormalizeLanguage(userId);
            if (code == "zh-CN" && !string.IsNullOrEmpty(entry.NameZh))
            {
                return entry.NameZh;
            }
            if (code == "ru" && !string.IsNullOrEmpty(entry.NameRu))
            {
                return entry.NameRu;
            }
            if (!string.IsNullOrEmpty(entry.NameEn)) return entry.NameEn;
            return entry.NameZh ?? entry.Id;
        }

        #endregion

        #region Minimal Trilingual Kiosk CUI

        private void OpenKioskUi(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            CloseKioskUi(player);

            PlayerDailyRecord rec = GetOrResetDailyRecord(player.userID);
            int remaining = Mathf.Max(0, settings.DailyLimit - rec.UsedToday);
            int roses = CountItem(player, FlowerRose);
            int suns = CountItem(player, FlowerSunflower);
            int orchids = CountItem(player, FlowerOrchid);
            int pending = GetPendingCount(player.userID);

            int sCost = settings.SingleFlowerCost;
            int tCost = settings.TripleFlowerEachCost;
            bool canAct = remaining > 0;

            var container = new CuiElementContainer();

            // Gruvbox After Dark modal card with 1px sharp border
            container.Add(new CuiPanel
            {
                Image = { Color = "0.314 0.286 0.271 1" },
                RectTransform = { AnchorMin = "0.29 0.23", AnchorMax = "0.71 0.77" },
                CursorEnabled = true
            }, "Overlay", UiPanelName);

            const string UiInner = UiPanelName + ".In";
            container.Add(new CuiPanel
            {
                Image = { Color = "0.114 0.125 0.129 0.99" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, UiPanelName, UiInner);

            // Top Gruvbox crimson ceremonial banner + yellow hairline
            container.Add(new CuiPanel
            {
                Image = { Color = "0.800 0.141 0.114 1" },
                RectTransform = { AnchorMin = "0 0.87", AnchorMax = "1 1" }
            }, UiInner);
            container.Add(new CuiPanel
            {
                Image = { Color = "0.980 0.741 0.184 1" },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -2", OffsetMax = "0 0" }
            }, UiInner);

            container.Add(new CuiLabel
            {
                Text =
                {
                    Text = Msg(player, "UiTitle"),
                    FontSize = 16,
                    Align = TextAnchor.MiddleLeft,
                    Color = "0.922 0.859 0.698 1"
                },
                RectTransform = { AnchorMin = "0.04 0.87", AnchorMax = "0.86 1" }
            }, UiInner);

            container.Add(new CuiButton
            {
                Button = { Color = "0.090 0.094 0.098 0.95", Command = UiCmdAction + " close" },
                RectTransform = { AnchorMin = "0.87 0.89", AnchorMax = "0.98 0.98" },
                Text = { Text = Msg(player, "UiBtnClose"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = "0.922 0.859 0.698 1" }
            }, UiInner);

            // Subtitle motto
            container.Add(new CuiLabel
            {
                Text =
                {
                    Text = Msg(player, "UiSubtitle"),
                    FontSize = 12,
                    Align = TextAnchor.MiddleLeft,
                    Color = "0.659 0.600 0.518 1"
                },
                RectTransform = { AnchorMin = "0.04 0.78", AnchorMax = "0.96 0.86" }
            }, UiInner);

            // Inventory flowers & daily quota status strip
            container.Add(new CuiPanel
            {
                Image = { Color = "0.157 0.157 0.157 1" },
                RectTransform = { AnchorMin = "0.04 0.64", AnchorMax = "0.96 0.77" }
            }, UiInner);

            string invText = $"{Msg(player, "UiFlowersLabel")}  " +
                $"<color=#fb4934>{Msg(player, "Flower.rose")}: {roses}</color>   |   " +
                $"<color=#fabd2f>{Msg(player, "Flower.sunflower")}: {suns}</color>   |   " +
                $"<color=#d3869b>{Msg(player, "Flower.orchid")}: {orchids}</color>";

            container.Add(new CuiLabel
            {
                Text = { Text = invText, FontSize = 13, Align = TextAnchor.MiddleLeft, Color = "0.922 0.859 0.698 1" },
                RectTransform = { AnchorMin = "0.06 0.705", AnchorMax = "0.94 0.765" }
            }, UiInner);

            string quotaText = canAct
                ? Msg(player, "UiQuotaLabel", remaining, settings.DailyLimit)
                : Msg(player, "UiQuotaFull", settings.DailyLimit, settings.ResetLocalHour);

            container.Add(new CuiLabel
            {
                Text = { Text = quotaText, FontSize = 12, Align = TextAnchor.MiddleLeft, Color = canAct ? "0.980 0.741 0.184 1" : "0.984 0.286 0.204 1" },
                RectTransform = { AnchorMin = "0.06 0.645", AnchorMax = "0.94 0.705" }
            }, UiInner);

            // Section 1: Single Flower Tribute
            container.Add(new CuiLabel
            {
                Text =
                {
                    Text = Msg(player, "UiSingleHeader", sCost, settings.SingleFlowerXp),
                    FontSize = 12,
                    Align = TextAnchor.MiddleLeft,
                    Color = "0.835 0.769 0.631 1"
                },
                RectTransform = { AnchorMin = "0.04 0.54", AnchorMax = "0.96 0.61" }
            }, UiInner);

            AddOfferButton(container, UiInner, "0.04 0.42", "0.33 0.53",
                Msg(player, "UiBtnRose", sCost),
                UiCmdAction + " single rose",
                canAct && roses >= sCost,
                "0.620 0.160 0.160 1");

            AddOfferButton(container, UiInner, "0.355 0.42", "0.645 0.53",
                Msg(player, "UiBtnSunflower", sCost),
                UiCmdAction + " single sunflower",
                canAct && suns >= sCost,
                "0.580 0.420 0.100 1");

            AddOfferButton(container, UiInner, "0.67 0.42", "0.96 0.53",
                Msg(player, "UiBtnOrchid", sCost),
                UiCmdAction + " single orchid",
                canAct && orchids >= sCost,
                "0.420 0.220 0.340 1");

            // Section 2: Triple Flower Tribute
            container.Add(new CuiLabel
            {
                Text =
                {
                    Text = Msg(player, "UiTripleHeader", tCost, settings.TripleFlowerXp),
                    FontSize = 12,
                    Align = TextAnchor.MiddleLeft,
                    Color = "0.980 0.741 0.184 1"
                },
                RectTransform = { AnchorMin = "0.04 0.30", AnchorMax = "0.96 0.38" }
            }, UiInner);

            bool canTriple = canAct && roses >= tCost && suns >= tCost && orchids >= tCost;
            AddOfferButton(container, UiInner, "0.04 0.17", "0.96 0.29",
                Msg(player, "UiBtnTriple", tCost),
                UiCmdAction + " triple",
                canTriple,
                "0.800 0.141 0.114 1");

            // Optional Pending Claim Button
            if (pending > 0)
            {
                container.Add(new CuiButton
                {
                    Button = { Color = "0.259 0.302 0.102 1", Command = UiCmdAction + " claim" },
                    RectTransform = { AnchorMin = "0.04 0.04", AnchorMax = "0.96 0.13" },
                    Text = { Text = Msg(player, "UiBtnClaim", pending), FontSize = 13, Align = TextAnchor.MiddleCenter, Color = "0.722 0.733 0.149 1" }
                }, UiInner);
            }

            CuiHelper.AddUi(player, container);
            openUiPlayers.Add(player.userID);
        }

        private static void AddOfferButton(CuiElementContainer container, string parent, string min, string max, string text, string command, bool enabled, string activeColor)
        {
            container.Add(new CuiButton
            {
                Button =
                {
                    Color = enabled ? activeColor : "0.145 0.141 0.137 0.95",
                    Command = enabled ? command : string.Empty
                },
                RectTransform = { AnchorMin = min, AnchorMax = max },
                Text =
                {
                    Text = text,
                    FontSize = 13,
                    Align = TextAnchor.MiddleCenter,
                    Color = enabled ? "0.922 0.859 0.698 1" : "0.520 0.480 0.420 0.9"
                }
            }, parent);
        }

        private void CloseKioskUi(BasePlayer player)
        {
            if (player == null) return;
            CuiHelper.DestroyUi(player, UiPanelName);
            openUiPlayers.Remove(player.userID);
        }

        [ConsoleCommand(UiCmdAction)]
        private void CmdUiAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsConnected) return;

            string action = arg.GetString(0, string.Empty).ToLowerInvariant();
            switch (action)
            {
                case "close":
                    CloseKioskUi(player);
                    break;
                case "single":
                    HandleSingleOffering(player, arg.GetString(1, string.Empty).ToLowerInvariant());
                    break;
                case "triple":
                    HandleTripleOffering(player);
                    break;
                case "claim":
                    HandleClaimPending(player);
                    break;
            }
        }

        #endregion

        #region Admin & Console Commands

        [ChatCommand("vp")]
        private void CmdChatVp(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            if (!HasAdmin(player))
            {
                SendLocalized(player, "MsgNoPermission");
                return;
            }

            string sub = args != null && args.Length > 0 ? args[0].ToLowerInvariant() : "status";
            switch (sub)
            {
                case "status":
                    player.ChatMessage(BuildStatusSummary());
                    break;
                case "tp":
                    if (!hasActivePlaza)
                    {
                        SendLocalized(player, "MsgTpNoPlaza");
                        return;
                    }
                    Vector3 tpPos = LocalToWorld(new Vec3Offset(0f, 0.35f, 6.0f));
                    player.Teleport(tpPos);
                    break;
                case "spawn":
                    if (args.Length > 1 && args[1].Equals("here", StringComparison.OrdinalIgnoreCase))
                    {
                        float yaw = player.eyes.rotation.eulerAngles.y;
                        Vector3 ground = player.transform.position;
                        if (TerrainMeta.HeightMap != null) ground.y = TerrainMeta.HeightMap.GetHeight(ground);
                        bool ok = SpawnPlazaAt(ground, yaw);
                        player.ChatMessage(ok ? $"Spawning Victory Plaza at {ground} (yaw {yaw:F1})..." : "Spawn failed; see server log.");
                    }
                    else
                    {
                        bool ok = SpawnPlazaAuto();
                        player.ChatMessage(ok ? "Auto-spawning Victory Plaza..." : "Auto-spawn failed; try '/vp spawn here'.");
                    }
                    break;
                case "despawn":
                    DespawnPlazaInternal();
                    player.ChatMessage("Victory Plaza despawned.");
                    break;
                case "rebuild":
                    if (hasActivePlaza)
                    {
                        Vector3 ground = new Vector3(plazaCenter.x, plazaCenter.y - settings.FoundationRaise, plazaCenter.z);
                        bool ok = SpawnPlazaAt(ground, plazaYaw);
                        player.ChatMessage(ok ? "Rebuilding Victory Plaza in place..." : "Rebuild failed.");
                    }
                    else
                    {
                        bool ok = SpawnPlazaAuto();
                        player.ChatMessage(ok ? "Spawning Victory Plaza..." : "Auto-spawn failed.");
                    }
                    break;
                case "reposter":
                    string file = args.Length > 1 ? args[1] : settings.PosterFileName;
                    int applied = ReapplyPosterToPlazaSigns(file);
                    if (applied > 0) SendLocalized(player, "MsgPosterApplied", file, applied);
                    else SendLocalized(player, "MsgPosterMissing", Path.Combine(GetPosterDirectory(), Path.GetFileName(file)));
                    break;
                case "testui":
                    OpenKioskUi(player);
                    break;
                default:
                    player.ChatMessage("Usage: /vp status | tp | spawn [here] | rebuild | despawn | reposter [file] | testui");
                    break;
            }
        }

        [ChatCommand("vpimg")]
        private void CmdChatVpImg(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            if (!HasAdmin(player))
            {
                SendLocalized(player, "MsgNoPermission");
                return;
            }

            string file = args != null && args.Length > 0 ? args[0] : settings.PosterFileName;
            if (!TryLoadPosterBytes(file, out byte[] bytes, out string fullPath))
            {
                SendLocalized(player, "MsgPosterMissing", fullPath);
                return;
            }

            if (!Physics.Raycast(player.eyes.HeadRay(), out RaycastHit hit, 15f))
            {
                SendLocalized(player, "MsgNoSignLook");
                return;
            }

            Signage sign = hit.GetEntity() as Signage;
            if (sign == null || sign.IsDestroyed)
            {
                SendLocalized(player, "MsgNoSignLook");
                return;
            }

            if (ApplyBytesToSignage(sign, bytes, lockSign: true))
            {
                SendLocalized(player, "MsgPosterApplied", Path.GetFileName(file), 1);
            }
        }

        [ConsoleCommand("vp.status")]
        private void CmdConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (!IsServerOrAdmin(arg)) return;
            arg.ReplyWith(BuildStatusSummary());
        }

        [ConsoleCommand("vp.spawn")]
        private void CmdConsoleSpawn(ConsoleSystem.Arg arg)
        {
            if (!IsServerOrAdmin(arg)) return;
            bool ok = SpawnPlazaAuto();
            arg.ReplyWith(ok ? "Victory Plaza spawn triggered." : "Victory Plaza spawn failed.");
        }

        [ConsoleCommand("vp.despawn")]
        private void CmdConsoleDespawn(ConsoleSystem.Arg arg)
        {
            if (!IsServerOrAdmin(arg)) return;
            DespawnPlazaInternal();
            arg.ReplyWith("Victory Plaza despawned.");
        }

        [ConsoleCommand("vp.rebuild")]
        private void CmdConsoleRebuild(ConsoleSystem.Arg arg)
        {
            if (!IsServerOrAdmin(arg)) return;
            if (hasActivePlaza)
            {
                Vector3 ground = new Vector3(plazaCenter.x, plazaCenter.y - settings.FoundationRaise, plazaCenter.z);
                bool ok = SpawnPlazaAt(ground, plazaYaw);
                arg.ReplyWith(ok ? "Victory Plaza rebuilding in place." : "Rebuild failed.");
            }
            else
            {
                bool ok = SpawnPlazaAuto();
                arg.ReplyWith(ok ? "Victory Plaza spawning automatically." : "Auto-spawn failed.");
            }
        }

        [ConsoleCommand("vp.reposter")]
        private void CmdConsoleReposter(ConsoleSystem.Arg arg)
        {
            if (!IsServerOrAdmin(arg)) return;
            string file = arg.GetString(0, settings.PosterFileName);
            int count = ReapplyPosterToPlazaSigns(file);
            arg.ReplyWith($"Applied '{file}' to {count} plaza sign(s).");
        }

        private string BuildStatusSummary()
        {
            return $"VictoryPlaza active={hasActivePlaza}, center=({plazaCenter.x:F1}, {plazaCenter.y:F1}, {plazaCenter.z:F1}), " +
                   $"yaw={plazaYaw:F1}, entities={plazaEntityIds.Count}, altar={altarNetId}, posters={posterEntityIds.Count}, marker={activeMarkerId ?? "none"}";
        }

        #endregion

        #region Helpers

        private bool HasAdmin(BasePlayer player)
        {
            if (player == null) return false;
            return player.IsAdmin || permission.UserHasPermission(player.UserIDString, PermAdmin);
        }

        private bool IsServerOrAdmin(ConsoleSystem.Arg arg)
        {
            BasePlayer p = arg?.Player();
            return p == null || HasAdmin(p);
        }

        private string NormalizeLanguage(string userId)
        {
            string code = lang.GetLanguage(userId) ?? "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            return "en";
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string template = lang.GetMessageByLanguage(key, this, NormalizeLanguage(player?.UserIDString));
            if (args == null || args.Length == 0) return template;
            return string.Format(CultureInfo.InvariantCulture, template, args);
        }

        private void SendLocalized(BasePlayer player, string key, params object[] args)
        {
            if (player == null || !player.IsConnected) return;
            player.ChatMessage(Msg(player, key, args));
        }

        #endregion
    }
}
