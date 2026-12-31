using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using Rust.Ai.Gen2;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Cat Experience", "OWALabuy", "1.0.0")]
    [Description("Cross-wipe experience account, anti-exploit gather/combat/event XP, coin exchange, and prescription-exempt death penalty.")]
    public sealed class CatExperience : RustPlugin
    {
        private const string DataFileName = "CatExperience";
        private const string PanelName = "CatExperience.Panel";
        private const string HudName = "CatExperience.Hud";
        private const string ConsoleActionCmd = "catexp.ui";
        private const string PermAdmin = "catexperience.admin";

        private const string BlurBackdrop = "assets/content/ui/uibackgroundblur-ingamemenu.mat";

        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string ColorBackdrop = "0.078 0.082 0.086 0.84";
        private const string ColorBg = "0.114 0.125 0.129 0.99";
        private const string ColorHeader = "0.090 0.094 0.098 1";
        private const string ColorCard = "0.157 0.157 0.157 1";
        private const string ColorWell = "0.090 0.094 0.098 1";
        private const string ColorLine = "0.314 0.286 0.271 1";
        private const string ColorGreen = "0.259 0.302 0.102 1";
        private const string ColorGreenText = "0.722 0.733 0.149 1";
        private const string ColorBlue = "0.133 0.227 0.235 1";
        private const string ColorBlueText = "0.557 0.753 0.486 1";
        private const string ColorGold = "0.290 0.220 0.090 1";
        private const string ColorGoldBar = "0.980 0.741 0.184 1";
        private const string ColorGoldText = "0.980 0.741 0.184 1";
        private const string ColorBtn = "0.196 0.188 0.184 1";
        private const string ColorBtnMuted = "0.145 0.141 0.137 0.95";
        private const string ColorRed = "0.800 0.141 0.114 1";
        private const string ColorTitle = "0.922 0.859 0.698 1";
        private const string ColorText = "0.835 0.769 0.631 1";
        private const string ColorMuted = "0.659 0.600 0.518 1";

        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin ZaoPills;
        [PluginReference] private Plugin CatSkillTree;
        [PluginReference] private Plugin EventCore;

        private PluginConfig settings;
        private StoreData store;
        private bool ready;
        private bool dirty;
        private bool storeLoadFailed;

        private int[] requiredXpTable = Array.Empty<int>();
        private long[] cumulativeXpTable = Array.Empty<long>();
        private int[] cumulativeSpTable = Array.Empty<int>();

        private HashSet<string> collectibleKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> exemptZaoDrugs = new HashSet<string>(StringComparer.Ordinal);
        private Dictionary<string, double> oreXpMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, double> barrelXpMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, double> crateXpMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, double> npcXpMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, EventXpRule> eventXpMap = new Dictionary<string, EventXpRule>(StringComparer.OrdinalIgnoreCase);

        private readonly struct PendingDamageEntry
        {
            public readonly BaseCombatEntity Entity;
            public readonly ulong NetId;
            public readonly ulong AttackerId;
            public readonly float HpBefore;

            public PendingDamageEntry(BaseCombatEntity entity, ulong netId, ulong attackerId, float hpBefore)
            {
                Entity = entity;
                NetId = netId;
                AttackerId = attackerId;
                HpBefore = hpBefore;
            }
        }

        private readonly Dictionary<ulong, NodePoolState> nodePools = new Dictionary<ulong, NodePoolState>();
        private readonly Dictionary<ulong, Dictionary<ulong, float>> npcDamage = new Dictionary<ulong, Dictionary<ulong, float>>();
        private readonly List<PendingDamageEntry> pendingDamageChecks = new List<PendingDamageEntry>();
        private bool damageFlushScheduled;
        private Action flushPendingDamageAction;
        private readonly HashSet<ulong> settledBarrels = new HashSet<ulong>();
        private readonly HashSet<ulong> settledCollectibles = new HashSet<ulong>();
        private readonly Dictionary<ulong, List<double>> paidChallengeHistory = new Dictionary<ulong, List<double>>();
        private readonly Dictionary<ulong, double> lastNonSuicidePenaltyAt = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, string> pendingRespawnNotices = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, string> panelNotices = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, float> uiThrottle = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> openPanels = new HashSet<ulong>();
        private readonly HashSet<ulong> dirtyHudPlayers = new HashSet<ulong>();
        private readonly List<ulong> flushBuffer = new List<ulong>();

        private Timer saveTimer;
        private Timer debounceSaveTimer;
        private Timer hudFlushTimer;

        #region Config & Data Models

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public float SaveIntervalSeconds = 60f;
            public float HudFlushIntervalSeconds = 1.2f;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ChatCommands = new List<string> { "xp", "exp", "level" };

            public bool ShowMiniHudByDefault = true;
            public string MiniHudAnchorMin = "0.345 0.114";
            public string MiniHudAnchorMax = "0.640 0.133";

            public int MaxLevel = 60;
            public double CurveBaseXp = 150.0;
            public double CurveLinearXp = 50.0;
            public double CurveQuadXp = 1.0;
            public int CurveRoundTo = 50;

            public int SkillPointsPerLevel = 1;
            public int MilestoneInterval = 10;
            public int MilestoneBonusPoints = 5;

            public double TreeXpPool = 15.0;
            public double CollectibleXp = 5.0;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> AllowedCollectibleKeywords = new List<string>
            {
                "wood-collectable",
                "stone-collectable",
                "metal-collectable",
                "sulfur-collectable",
                "hemp-collectable",
                "mushroom-cluster",
                "berry-",
                "corn-collectable",
                "potato-collectable",
                "pumpkin-collectable",
                "wheat-collectable",
                "orchid-collectable",
                "sunflower-collectable",
                "rose-collectable"
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, double> OreXpByShortPrefab = new Dictionary<string, double>
            {
                ["stone-ore"] = 20.0,
                ["ore_stone"] = 20.0,
                ["metal-ore"] = 25.0,
                ["ore_metal"] = 25.0,
                ["sulfur-ore"] = 25.0,
                ["ore_sulfur"] = 25.0,
                ["hqm-ore"] = 40.0
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, double> BarrelXpByShortPrefab = new Dictionary<string, double>
            {
                ["loot-barrel-1"] = 8.0,
                ["loot-barrel-2"] = 8.0,
                ["loot_barrel_1"] = 8.0,
                ["loot_barrel_2"] = 8.0,
                ["oil_barrel"] = 8.0
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, double> NaturalCrateXpByShortPrefab = new Dictionary<string, double>
            {
                ["crate_normal_2"] = 12.0,
                ["crate_normal_2_food"] = 12.0,
                ["crate_normal_2_medical"] = 12.0,
                ["crate_tools"] = 12.0,
                ["crate_basic"] = 12.0,
                ["crate_mine"] = 12.0,
                ["crate_underwater_basic"] = 12.0,
                ["foodbox"] = 12.0,
                ["minecart"] = 12.0,
                ["crate_normal"] = 25.0,
                ["crate_underwater_advanced"] = 25.0,
                ["crate_elite"] = 50.0,
                ["codelockedhackablecrate"] = 50.0,
                ["codelockedhackablecrate_oilrig"] = 50.0
            };

            public double DefaultScientistXp = 30.0;
            public double DefaultHeavyScientistXp = 60.0;
            public double EventNpcXpMultiplier = 0.2;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, double> HuntingAndNpcXpByShortPrefab = new Dictionary<string, double>
            {
                ["chicken"] = 8.0,
                ["simplechicken"] = 8.0,
                ["boar"] = 20.0,
                ["stag"] = 20.0,
                ["wolf"] = 35.0,
                ["wolf2"] = 35.0,
                ["bear"] = 60.0,
                ["panther"] = 60.0,
                ["polarbear"] = 75.0,
                ["tiger"] = 75.0,
                ["crocodile"] = 75.0,
                ["simpleshark"] = 75.0,
                ["scientistnpc_roam"] = 30.0,
                ["scientistnpc_roamtethered"] = 30.0,
                ["scientistnpc_junkpile_pistol"] = 30.0,
                ["scientistnpc_cargo"] = 30.0,
                ["scientistnpc_cargo_turret_any"] = 30.0,
                ["scientistnpc_cargo_turret_lr300"] = 30.0,
                ["scientistnpc_ch47_gunner"] = 30.0,
                ["scientistnpc_full_any"] = 30.0,
                ["scientistnpc_full_lr300"] = 30.0,
                ["scientistnpc_full_mp5"] = 30.0,
                ["scientistnpc_full_pistol"] = 30.0,
                ["scientistnpc_full_shotgun"] = 30.0,
                ["scientistnpc_oilrig"] = 30.0,
                ["scientistnpc_patrol"] = 30.0,
                ["scientistnpc_excavator"] = 30.0,
                ["scientistnpc_tunneldweller"] = 30.0,
                ["npc_tunneldweller"] = 30.0,
                ["npc_underwaterdweller"] = 30.0,
                ["scarecrow"] = 30.0,
                ["murderer"] = 30.0,
                ["scientistnpc_heavy"] = 60.0
            };

            public float PaidChallengeWindowMinutes = 60f;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<float> PaidChallengeDiminishMultipliers = new List<float> { 1.0f, 1.0f, 0.8f, 0.6f, 0.4f };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, EventXpRule> EventXpRules = DefaultEventRules();

            public CoinExchangeConfig CoinExchange = new CoinExchangeConfig();
            public DeathPenaltyConfig DeathPenalty = new DeathPenaltyConfig();

            private static Dictionary<string, EventXpRule> DefaultEventRules()
            {
                return new Dictionary<string, EventXpRule>
                {
                    ["dome"] = new EventXpRule { SoloXp = 240, TeamPoolScale = 1.6f, MinPerPlayer = 150, MaxPerPlayer = 260 },
                    ["convoy.normal"] = new EventXpRule { SoloXp = 150, TeamPoolScale = 1.6f, MinPerPlayer = 100, MaxPerPlayer = 170 },
                    ["convoy.elite"] = new EventXpRule { SoloXp = 200, TeamPoolScale = 1.6f, MinPerPlayer = 130, MaxPerPlayer = 220 },
                    ["convoy.heavy"] = new EventXpRule { SoloXp = 250, TeamPoolScale = 1.6f, MinPerPlayer = 160, MaxPerPlayer = 280 },
                    ["convoy.hell"] = new EventXpRule { SoloXp = 300, TeamPoolScale = 1.6f, MinPerPlayer = 190, MaxPerPlayer = 300 },
                    ["train.normal"] = new EventXpRule { SoloXp = 160, TeamPoolScale = 1.6f, MinPerPlayer = 110, MaxPerPlayer = 180 },
                    ["train.elite"] = new EventXpRule { SoloXp = 210, TeamPoolScale = 1.6f, MinPerPlayer = 140, MaxPerPlayer = 230 },
                    ["train.heavy"] = new EventXpRule { SoloXp = 260, TeamPoolScale = 1.6f, MinPerPlayer = 170, MaxPerPlayer = 290 },
                    ["train.hell"] = new EventXpRule { SoloXp = 300, TeamPoolScale = 1.6f, MinPerPlayer = 190, MaxPerPlayer = 300 },
                    ["meteor.node"] = new EventXpRule { SoloXp = 45, TeamPoolScale = 1.4f, MinPerPlayer = 25, MaxPerPlayer = 55 },
                    ["raid.public.easy"] = new EventXpRule { SoloXp = 130, TeamPoolScale = 1.5f, MinPerPlayer = 80, MaxPerPlayer = 150 },
                    ["raid.public.normal"] = new EventXpRule { SoloXp = 200, TeamPoolScale = 1.5f, MinPerPlayer = 120, MaxPerPlayer = 220 },
                    ["raid.public.hard"] = new EventXpRule { SoloXp = 280, TeamPoolScale = 1.5f, MinPerPlayer = 170, MaxPerPlayer = 300 },
                    ["heli.easy"] = new EventXpRule { SoloXp = 120, TeamPoolScale = 1.5f, MinPerPlayer = 75, MaxPerPlayer = 130 },
                    ["heli.medium"] = new EventXpRule { SoloXp = 220, TeamPoolScale = 1.5f, MinPerPlayer = 135, MaxPerPlayer = 240 },
                    ["heli.normal"] = new EventXpRule { SoloXp = 220, TeamPoolScale = 1.5f, MinPerPlayer = 135, MaxPerPlayer = 240 },
                    ["heli.hard"] = new EventXpRule { SoloXp = 350, TeamPoolScale = 1.5f, MinPerPlayer = 210, MaxPerPlayer = 380 },
                    ["heli.elite"] = new EventXpRule { SoloXp = 500, TeamPoolScale = 1.5f, MinPerPlayer = 300, MaxPerPlayer = 520 },
                    ["heli.nightmare"] = new EventXpRule { SoloXp = 500, TeamPoolScale = 1.5f, MinPerPlayer = 300, MaxPerPlayer = 520 },
                    ["tank.easy"] = new EventXpRule { SoloXp = 120, TeamPoolScale = 1.5f, MinPerPlayer = 75, MaxPerPlayer = 130 },
                    ["tank.medium"] = new EventXpRule { SoloXp = 220, TeamPoolScale = 1.5f, MinPerPlayer = 135, MaxPerPlayer = 240 },
                    ["tank.hard"] = new EventXpRule { SoloXp = 350, TeamPoolScale = 1.5f, MinPerPlayer = 210, MaxPerPlayer = 380 },
                    ["tank.elite"] = new EventXpRule { SoloXp = 500, TeamPoolScale = 1.5f, MinPerPlayer = 300, MaxPerPlayer = 520 },
                    ["oilrig.easy"] = new EventXpRule { SoloXp = 120, TeamPoolScale = 1.6f, MinPerPlayer = 80, MaxPerPlayer = 140 },
                    ["oilrig.medium"] = new EventXpRule { SoloXp = 220, TeamPoolScale = 1.6f, MinPerPlayer = 140, MaxPerPlayer = 250 },
                    ["oilrig.hard"] = new EventXpRule { SoloXp = 350, TeamPoolScale = 1.6f, MinPerPlayer = 220, MaxPerPlayer = 390 },
                    ["oilrig.elite"] = new EventXpRule { SoloXp = 500, TeamPoolScale = 1.6f, MinPerPlayer = 310, MaxPerPlayer = 540 },
                    ["raid.easy"] = new EventXpRule { SoloXp = 120, TeamPoolScale = 1.5f, MinPerPlayer = 75, MaxPerPlayer = 130 },
                    ["raid.normal"] = new EventXpRule { SoloXp = 220, TeamPoolScale = 1.5f, MinPerPlayer = 135, MaxPerPlayer = 240 },
                    ["raid.hard"] = new EventXpRule { SoloXp = 350, TeamPoolScale = 1.5f, MinPerPlayer = 210, MaxPerPlayer = 380 },
                    ["raid.nightmare"] = new EventXpRule { SoloXp = 750, TeamPoolScale = 1.6f, MinPerPlayer = 460, MaxPerPlayer = 820 },
                    ["raid.public.expert"] = new EventXpRule { SoloXp = 400, TeamPoolScale = 1.5f, MinPerPlayer = 240, MaxPerPlayer = 430 },
                    ["raid.public.nightmare"] = new EventXpRule { SoloXp = 680, TeamPoolScale = 1.6f, MinPerPlayer = 420, MaxPerPlayer = 740 },
                    ["raid.expert"] = new EventXpRule { SoloXp = 440, TeamPoolScale = 1.5f, MinPerPlayer = 270, MaxPerPlayer = 480 },
                    ["roaming_boss_kun"] = new EventXpRule { SoloXp = 600, TeamPoolScale = 1.6f, MinPerPlayer = 250, MaxPerPlayer = 600 }
                };
            }
        }

        private sealed class EventXpRule
        {
            public int SoloXp = 150;
            public float TeamPoolScale = 1.5f;
            public int MinPerPlayer = 80;
            public int MaxPerPlayer = 300;
        }

        private sealed class CoinExchangeConfig
        {
            public bool Enabled = true;
            public double CoinsPerXp = 1.0;
            public int DailyXpCap = 2000;
            public int ResetHourUtc8 = 5;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<int> QuickAmounts = new List<int> { 100, 500, 1000 };
        }

        private sealed class DeathPenaltyConfig
        {
            public bool Enabled = true;
            public float CurrentLevelRequiredFraction = 0.10f;
            public float RepeatDeathProtectionSeconds = 180f;
            public bool ExemptOfflineSleepers = true;
            public bool ExemptAdminGodOrCreative = true;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ExemptZaoDrugIds = new List<string> { "sodium_nitrite", "broken_glass" };
        }

        private sealed class PlayerAccount
        {
            public string Name = string.Empty;
            public int Level;
            public int CurrentXp;
            public double FractionalXp;
            public long LifetimeEarnedXp;
            public string ExchangeDay = string.Empty;
            public int ExchangedToday;
            public bool HideMiniHud;
        }

        private sealed class StoreData
        {
            public int Version = 1;
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<ulong, PlayerAccount> Accounts = new Dictionary<ulong, PlayerAccount>();
            public HashSet<ulong> SettledCrates = new HashSet<ulong>();
        }

        private sealed class NodePoolState
        {
            public double TotalPool;
            public double Awarded;
            public double StartTotalAmount;
        }

        #endregion

        #region Config, Curve & Localization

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
                PrintWarning("Invalid CatExperience config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }

            SanitizeAndCacheConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void SanitizeAndCacheConfig()
        {
            settings.SaveIntervalSeconds = Mathf.Clamp(settings.SaveIntervalSeconds, 15f, 600f);
            settings.HudFlushIntervalSeconds = Mathf.Clamp(settings.HudFlushIntervalSeconds, 0.5f, 10f);
            settings.MaxLevel = Mathf.Clamp(settings.MaxLevel, 1, 200);
            settings.CurveBaseXp = Math.Max(10.0, settings.CurveBaseXp);
            settings.CurveLinearXp = Math.Max(0.0, settings.CurveLinearXp);
            settings.CurveQuadXp = Math.Max(0.0, settings.CurveQuadXp);
            settings.CurveRoundTo = Mathf.Clamp(settings.CurveRoundTo, 1, 1000);
            settings.SkillPointsPerLevel = Mathf.Clamp(settings.SkillPointsPerLevel, 1, 10);
            settings.MilestoneInterval = Mathf.Clamp(settings.MilestoneInterval, 1, 100);
            settings.MilestoneBonusPoints = Mathf.Clamp(settings.MilestoneBonusPoints, 0, 50);
            settings.TreeXpPool = Math.Max(0.0, settings.TreeXpPool);
            settings.CollectibleXp = Math.Max(0.0, settings.CollectibleXp);
            settings.PaidChallengeWindowMinutes = Mathf.Clamp(settings.PaidChallengeWindowMinutes, 1f, 360f);

            if (settings.ChatCommands == null || settings.ChatCommands.Count == 0)
            {
                settings.ChatCommands = new List<string> { "xp", "exp", "level" };
            }
            if (settings.CoinExchange == null) settings.CoinExchange = new CoinExchangeConfig();
            settings.CoinExchange.CoinsPerXp = Math.Max(0.01, settings.CoinExchange.CoinsPerXp);
            settings.CoinExchange.DailyXpCap = Mathf.Clamp(settings.CoinExchange.DailyXpCap, 0, 100000);
            settings.CoinExchange.ResetHourUtc8 = Mathf.Clamp(settings.CoinExchange.ResetHourUtc8, 0, 23);
            if (settings.CoinExchange.QuickAmounts == null || settings.CoinExchange.QuickAmounts.Count == 0)
            {
                settings.CoinExchange.QuickAmounts = new List<int> { 100, 500, 1000 };
            }

            if (settings.DeathPenalty == null) settings.DeathPenalty = new DeathPenaltyConfig();
            settings.DeathPenalty.CurrentLevelRequiredFraction = Mathf.Clamp(settings.DeathPenalty.CurrentLevelRequiredFraction, 0f, 1f);
            settings.DeathPenalty.RepeatDeathProtectionSeconds = Mathf.Clamp(settings.DeathPenalty.RepeatDeathProtectionSeconds, 0f, 3600f);

            if (settings.PaidChallengeDiminishMultipliers == null || settings.PaidChallengeDiminishMultipliers.Count == 0)
            {
                settings.PaidChallengeDiminishMultipliers = new List<float> { 1.0f, 1.0f, 0.8f, 0.6f, 0.4f };
            }

            // Build level & skill point lookup tables (1..MaxLevel)
            requiredXpTable = new int[settings.MaxLevel + 1];
            cumulativeXpTable = new long[settings.MaxLevel + 1];
            cumulativeSpTable = new int[settings.MaxLevel + 1];

            long cumXp = 0;
            int cumSp = 0;
            for (int n = 1; n <= settings.MaxLevel; n++)
            {
                double raw = settings.CurveBaseXp + settings.CurveLinearXp * (n - 1) + settings.CurveQuadXp * (n - 1) * (n - 1);
                int req = Math.Max(settings.CurveRoundTo, (int)(Math.Round(raw / settings.CurveRoundTo, MidpointRounding.ToEven) * settings.CurveRoundTo));
                requiredXpTable[n] = req;
                cumXp += req;
                cumulativeXpTable[n] = cumXp;

                cumSp += settings.SkillPointsPerLevel;
                if (settings.MilestoneInterval > 0 && n % settings.MilestoneInterval == 0)
                {
                    cumSp += settings.MilestoneBonusPoints;
                }
                cumulativeSpTable[n] = cumSp;
            }

            collectibleKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (settings.AllowedCollectibleKeywords != null)
            {
                foreach (string kw in settings.AllowedCollectibleKeywords)
                {
                    if (!string.IsNullOrWhiteSpace(kw)) collectibleKeywords.Add(kw.Trim());
                }
            }

            exemptZaoDrugs = new HashSet<string>(StringComparer.Ordinal);
            if (settings.DeathPenalty.ExemptZaoDrugIds != null)
            {
                foreach (string id in settings.DeathPenalty.ExemptZaoDrugIds)
                {
                    if (!string.IsNullOrWhiteSpace(id)) exemptZaoDrugs.Add(id.Trim());
                }
            }

            oreXpMap = CopyConfiguredXpMap(settings.OreXpByShortPrefab);
            barrelXpMap = CopyConfiguredXpMap(settings.BarrelXpByShortPrefab);
            crateXpMap = CopyConfiguredXpMap(settings.NaturalCrateXpByShortPrefab);
            npcXpMap = CopyConfiguredXpMap(settings.HuntingAndNpcXpByShortPrefab);

            eventXpMap = new Dictionary<string, EventXpRule>(StringComparer.OrdinalIgnoreCase);
            if (settings.EventXpRules != null)
            {
                foreach (KeyValuePair<string, EventXpRule> kv in settings.EventXpRules)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null && kv.Value.SoloXp > 0)
                    {
                        eventXpMap[kv.Key.Trim()] = kv.Value;
                    }
                }
            }
        }

        private static Dictionary<string, double> CopyConfiguredXpMap(Dictionary<string, double> src)
        {
            var dst = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (src == null) return dst;
            foreach (KeyValuePair<string, double> kv in src)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !double.IsNaN(kv.Value) && !double.IsInfinity(kv.Value))
                {
                    dst[kv.Key.Trim()] = kv.Value > 0.0 ? kv.Value : 0.0;
                }
            }
            return dst;
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["LevelUp"] = "<color=#7EC8E3>[Ministry of Truth]</color> Resident dossier promoted to Lv.{0}! Total Skill Points: {1} ({2} available). Open /st to assign.",
                ["EventXp"] = "<color=#F28C52>[Ministry of Peace]</color> Operation credited: +{0} XP{1}.",
                ["EventDiminished"] = " ({0}% repeat-run rate)",
                ["DeathExemptDrug"] = "<color=#E87A90>[Ministry of Love]</color> Approved prescription respawn verified. Current-level XP preserved.",
                ["DeathExemptWindow"] = "<color=#E87A90>[Ministry of Love]</color> Repeat-casualty protection active; no XP deducted.",
                ["DeathPenalty"] = "<color=#E87A90>[Ministry of Love]</color> Unapproved casualty logged: -{0} current-level XP (Lv.{1} retained).",
                ["DeathPenaltySuicide"] = "<color=#E87A90>[Ministry of Love]</color> Unauthorized self-termination (F1 kill): -{0} current-level XP. Use prescribed Sodium Nitrite or Broken Glass instead.",
                ["HudFormat"] = "Lv.{0}  {1}  |  SP: {2}",
                ["HudMaxProgress"] = "MAX",
                ["UiTitle"] = "RESIDENT DOSSIER · XP & PERFORMANCE",
                ["UiSubtitle"] = "Cross-wipe permanent rank · Big Cat records every honest swing",
                ["UiTabSkill"] = "Skill Tree (/st)",
                ["UiClose"] = "Close",
                ["UiLevelLabel"] = "CURRENT RANK",
                ["UiMaxRank"] = "Lv.{0} (MAX)",
                ["UiRankFmt"] = "Lv.{0} / {1}",
                ["UiProgressFmt"] = "Current Level Progress: {0} / {1} XP ({2}%)",
                ["UiProgressMax"] = "Maximum rank achieved — immune to death XP loss",
                ["UiSkillPointsLabel"] = "SKILL POINTS",
                ["UiSkillPointsFmt"] = "{0} Available / {1} Total",
                ["UiLifetimeFmt"] = "Lifetime Earned: {0} XP  |  Next +{1} SP Milestone: {2}",
                ["UiMilestoneDone"] = "All milestones unlocked",
                ["UiRulesTitle"] = "MINISTRY GUIDELINES",
                ["UiRulesBody"] = "• Woodcutting, mining, wild foraging, barrels, unopened world crates, hunting wildlife & PVE operations grant XP (unaffected by 5x night gather or teas).\n• Crop farming & coop/pen breeding yield 0 direct XP—sell produce for Cat Coins and convert below.\n• Death only deducts up to 10% of current-level progress (never loses a level). Sodium Nitrite & Broken Glass exempt; F1 kill pays full penalty.",
                ["UiExchangeTitle"] = "MINISTRY OF PLENTY · CAT COIN XP EXCHANGE",
                ["UiExchangeMeta"] = "Rate: {0}c = 1 XP  |  Today: {1} / {2} XP (resets {3}:00 UTC+8)  |  Balance: {4} Cat Coins",
                ["UiBuyBtn"] = "+{0} XP\n({1}c)",
                ["UiBuyMaxBtn"] = "Fill Quota\n(+{0} XP)",
                ["UiQuotaFull"] = "Daily Quota Full",
                ["UiHudOn"] = "Mini HUD: ON",
                ["UiHudOff"] = "Mini HUD: OFF",
                ["NoticeMaxLevel"] = "Already at max rank (Lv.{0})—no more XP needed.",
                ["NoticeExchangeOff"] = "XP exchange is currently closed.",
                ["NoticeQuotaFull"] = "Daily XP exchange cap reached ({0} XP). Resets at {1}:00 UTC+8.",
                ["NoticeEconomyDown"] = "Economy service unavailable. No coins charged.",
                ["NoticeNoCoins"] = "Not enough Cat Coins (need {0}, have {1}).",
                ["NoticeExchanged"] = "Converted {0} Cat Coins into +{1} XP!"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["LevelUp"] = "<color=#7EC8E3>[真理部]</color> 居民档案晋升至 Lv.{0}！累计技能点：{1}（可用 {2} 点），输入 /st 分配配额。",
                ["EventXp"] = "<color=#F28C52>[和平部]</color> 清剿行动绩效入账：+{0} 经验{1}。",
                ["EventDiminished"] = "（高频连战系数 {0}%）",
                ["DeathExemptDrug"] = "<color=#E87A90>[友爱部]</color> 核准使用合规处方药转生，本级经验免予扣除。",
                ["DeathExemptWindow"] = "<color=#E87A90>[友爱部]</color> 连续遇险保护生效，本次免扣经验。",
                ["DeathPenalty"] = "<color=#E87A90>[友爱部]</color> 意外折损登记：扣除本级经验 -{0}（Lv.{1} 等级与技能点保留）。",
                ["DeathPenaltySuicide"] = "<color=#E87A90>[友爱部]</color> 违规原版自杀（F1 kill）：扣除本级经验 -{0}。请改服亚硝酸钠或碎玻璃。",
                ["HudFormat"] = "Lv.{0}  {1}  |  可用技能点: {2}",
                ["HudMaxProgress"] = "已满级",
                ["UiTitle"] = "居民成长档案 · 经验与绩效补缴",
                ["UiSubtitle"] = "等级与总技能点跨档永久保留 · 大猫记录每一次诚实挥镐",
                ["UiTabSkill"] = "三大部技能树 (/st)",
                ["UiClose"] = "关闭",
                ["UiLevelLabel"] = "当前档案等级",
                ["UiMaxRank"] = "Lv.{0}（大圆满）",
                ["UiRankFmt"] = "Lv.{0} / {1}",
                ["UiProgressFmt"] = "本级进度：{0} / {1} XP（{2}%）",
                ["UiProgressMax"] = "已达最高等级，不再受死亡扣经验影响",
                ["UiSkillPointsLabel"] = "技能点配额",
                ["UiSkillPointsFmt"] = "可用 {0} 点 / 累计 {1} 点",
                ["UiLifetimeFmt"] = "累计获取：{0} XP  |  下次 +{1} 点整十里程碑：{2}",
                ["UiMilestoneDone"] = "已全部达成",
                ["UiRulesTitle"] = "四大部绩效核算准则",
                ["UiRulesBody"] = "• 砍树、挖矿、野外拾取、敲桶、首开自然箱、野外狩猎与 PVE 活动挑战均可获得经验（不受夜晚 5 倍与采集茶放大）。\n• 大棚收菜、鸡舍孵鸡与围栏繁殖不直接给经验，请通过卖菜制药赚取猫币后在下方补缴转化。\n• 死亡仅扣当前等级所需经验的 10%（扣完本级为止，永不降级）；亚硝酸钠与碎玻璃免扣，原版自杀照扣。",
                ["UiExchangeTitle"] = "富裕部 · 猫币绩效补缴通道",
                ["UiExchangeMeta"] = "固定汇率：{0} 猫币 = 1 XP  |  今日已兑：{1} / {2} XP（每日 {3}:00 重置）  |  余额：{4} 猫币",
                ["UiBuyBtn"] = "+{0} 经验\n（{1} 猫币）",
                ["UiBuyMaxBtn"] = "兑满今日余量\n（+{0} 经验）",
                ["UiQuotaFull"] = "今日额度已满",
                ["UiHudOn"] = "底栏进度条：显示",
                ["UiHudOff"] = "底栏进度条：隐藏",
                ["NoticeMaxLevel"] = "已达最高等级 Lv.{0}，无需继续补缴经验。",
                ["NoticeExchangeOff"] = "猫币换经验通道暂未开放。",
                ["NoticeQuotaFull"] = "今日补缴额度已用尽（{0} XP），每日 {1}:00 重置。",
                ["NoticeEconomyDown"] = "经济服务暂不可用，未扣猫币。",
                ["NoticeNoCoins"] = "猫币不足（需要 {0}，当前 {1}）。",
                ["NoticeExchanged"] = "已消耗 {0} 猫币补缴 +{1} 经验！"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["LevelUp"] = "<color=#7EC8E3>[Министерство правды]</color> В личное дело внесён новый уровень: {0}! Очков навыков: {1}, свободно: {2}. Распределите их в /st.",
                ["EventXp"] = "<color=#F28C52>[Министерство мира]</color> Операция зачтена: +{0} XP{1}.",
                ["EventDiminished"] = " (за частые вылазки начисляется {0}%)",
                ["DeathExemptDrug"] = "<color=#E87A90>[Министерство любви]</color> Возрождение по рецепту согласовано. Опыт сохранён.",
                ["DeathExemptWindow"] = "<color=#E87A90>[Министерство любви]</color> Повторное происшествие в льготный период. Опыт сохранён.",
                ["DeathPenalty"] = "<color=#E87A90>[Министерство любви]</color> Внеплановая убыль: −{0} XP. Уровень {1} и очки навыков сохранены.",
                ["DeathPenaltySuicide"] = "<color=#E87A90>[Министерство любви]</color> Самовольное выбытие (F1 kill): −{0} XP. Для возрождения без штрафа пользуйтесь предписанными препаратами «Нитрит натрия» или «Битое стекло».",
                ["HudFormat"] = "Ур. {0}  {1}  |  ОН: {2}",
                ["HudMaxProgress"] = "МАКС",
                ["UiTitle"] = "ДОСЬЕ ЖИТЕЛЯ · УЧЁТ ОПЫТА",
                ["UiSubtitle"] = "Уровень и ОН переживут вайп. Большой Кот учтёт каждый честный взмах кирки.",
                ["UiTabSkill"] = "Навыки (/st)",
                ["UiClose"] = "Закрыть",
                ["UiLevelLabel"] = "ТЕКУЩИЙ УРОВЕНЬ",
                ["UiMaxRank"] = "Ур. {0} (макс.)",
                ["UiRankFmt"] = "Ур. {0} / {1}",
                ["UiProgressFmt"] = "Прогресс уровня: {0} / {1} XP ({2}%)",
                ["UiProgressMax"] = "Уровень максимальный. При смерти опыт не теряется.",
                ["UiSkillPointsLabel"] = "ОЧКИ НАВЫКОВ (ОН)",
                ["UiSkillPointsFmt"] = "Свободно: {0} из {1}",
                ["UiLifetimeFmt"] = "Всего: {0} XP  |  Бонус +{1} ОН: {2}",
                ["UiMilestoneDone"] = "Все рубежи достигнуты",
                ["UiRulesTitle"] = "НОРМЫ УЧЁТА ТРУДА ЧЕТЫРЁХ МИНИСТЕРСТВ",
                ["UiRulesBody"] = "• XP дают за рубку, добычу руды, сбор в дикой природе, бочки, первое открытие ящиков на карте, охоту и PvE. Чай и ночной бонус ×5 на XP не влияют.\n• За грядки, курятники и разведение скота XP не дают. Продавайте урожай и препараты, чтобы купить XP ниже.\n• За смерть списывают до 10% от нормы XP на уровень. Уровень сохраняется. «Нитрит натрия» и «Битое стекло» освобождают от штрафа, F1 kill — нет.",
                ["UiExchangeTitle"] = "МИНИСТЕРСТВО ИЗОБИЛИЯ · ДОПЛАТА ЗА ПЛАН ВЫРАБОТКИ",
                ["UiExchangeMeta"] = "Котокоинов за 1 XP: {0}  |  Сегодня: {1}/{2} XP (сброс в {3}:00 UTC+8)  |  Баланс: {4}",
                ["UiBuyBtn"] = "+{0} XP\nЦена: {1}",
                ["UiBuyMaxBtn"] = "Купить максимум\n(до +{0} XP)",
                ["UiQuotaFull"] = "Лимит исчерпан",
                ["UiHudOn"] = "Шкала XP: вкл.",
                ["UiHudOff"] = "Шкала XP: выкл.",
                ["NoticeMaxLevel"] = "Достигнут максимальный уровень: {0}. Покупка опыта недоступна.",
                ["NoticeExchangeOff"] = "Обмен Котокоинов на опыт временно закрыт.",
                ["NoticeQuotaFull"] = "Дневной лимит исчерпан ({0} XP). Сброс в {1}:00 (UTC+8).",
                ["NoticeEconomyDown"] = "Обмен временно недоступен. Котокоины не списаны.",
                ["NoticeNoCoins"] = "Недостаточно Котокоинов (нужно {0}, есть {1}).",
                ["NoticeExchanged"] = "Списано Котокоинов: {0}. Начислено XP: +{1}!"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string PlayerLanguage(BasePlayer player)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return code == "zh" ? "zh" : "zh-CN";
            return "en";
        }

        private string CoinText(BasePlayer player, double amount) =>
            amount.ToString("0.##", PlayerLanguage(player) == "ru"
                ? CultureInfo.GetCultureInfo("ru-RU")
                : CultureInfo.InvariantCulture);

        private static string BalanceText(double balance) =>
            Math.Floor(balance).ToString("0", CultureInfo.InvariantCulture);

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string fmt = lang.GetMessageByLanguage(key, this, PlayerLanguage(player));
            return args == null || args.Length == 0 ? fmt : string.Format(CultureInfo.InvariantCulture, fmt, args);
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            permission.RegisterPermission(PermAdmin, this);
            LoadStore();

            var registered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in settings.ChatCommands)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string clean = raw.Trim().TrimStart('/');
                if (clean.Length > 0 && registered.Add(clean))
                {
                    cmd.AddChatCommand(clean, this, nameof(CmdOpenPanel));
                }
            }
        }

        private void OnServerInitialized()
        {
            if (storeLoadFailed)
            {
                PrintError("CatExperience paused because existing data file failed to load. Fix or restore the data file and reload; original file will NOT be overwritten.");
                return;
            }

            ReconcileWipeState();
            ready = true;

            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || player.IsNpc || !player.IsConnected) continue;
                PlayerAccount acc = GetOrCreateAccount(player.userID, player.displayName);
                acc.Name = player.displayName ?? acc.Name;
                if (!player.IsDead() && !player.IsSleeping())
                {
                    RenderMiniHud(player);
                }
            }

            saveTimer = timer.Every(settings.SaveIntervalSeconds, () => SaveStore(false));
            hudFlushTimer = timer.Every(settings.HudFlushIntervalSeconds, FlushDirtyHuds);
        }

        private void OnNewSave(string filename)
        {
            if (storeLoadFailed || store == null) return;
            store.SettledCrates.Clear();
            store.WipeId = SaveRestore.WipeId ?? string.Empty;
            store.Seed = World.Seed;
            store.WorldSize = World.Size;
            dirty = true;
        }

        private void OnServerSave() => SaveStore(false);

        private void Unload()
        {
            ready = false;
            saveTimer?.Destroy();
            saveTimer = null;
            debounceSaveTimer?.Destroy();
            debounceSaveTimer = null;
            hudFlushTimer?.Destroy();
            hudFlushTimer = null;

            try
            {
                SaveStore(false);
            }
            finally
            {
                foreach (BasePlayer player in BasePlayer.activePlayerList)
                {
                    if (player == null || player.IsNpc || !player.IsConnected) continue;
                    CuiHelper.DestroyUi(player, PanelName);
                    CuiHelper.DestroyUi(player, HudName);
                }

                nodePools.Clear();
                npcDamage.Clear();
                pendingDamageChecks.Clear();
                damageFlushScheduled = false;
                settledBarrels.Clear();
                settledCollectibles.Clear();
                paidChallengeHistory.Clear();
                lastNonSuicidePenaltyAt.Clear();
                pendingRespawnNotices.Clear();
                panelNotices.Clear();
                uiThrottle.Clear();
                openPanels.Clear();
                dirtyHudPlayers.Clear();
            }
        }

        private void LoadStore()
        {
            storeLoadFailed = false;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(DataFileName))
            {
                try
                {
                    StoreData loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(DataFileName);
                    if (loaded == null)
                    {
                        storeLoadFailed = true;
                        PrintError("CatExperience data file exists but deserialized to null; write-back locked to protect original save.");
                        store = new StoreData();
                    }
                    else
                    {
                        store = loaded;
                    }
                }
                catch (Exception ex)
                {
                    storeLoadFailed = true;
                    PrintError("Failed reading existing CatExperience data; write-back locked to protect original save: " + ex.Message);
                    store = new StoreData();
                }
            }
            else
            {
                store = new StoreData();
            }

            if (store.Accounts == null) store.Accounts = new Dictionary<ulong, PlayerAccount>();
            if (store.SettledCrates == null) store.SettledCrates = new HashSet<ulong>();

            foreach (PlayerAccount acc in store.Accounts.Values)
            {
                if (acc == null) continue;
                ClampAccountToCurve(acc);
            }
        }

        private void ReconcileWipeState()
        {
            if (storeLoadFailed || store == null) return;
            string currentWipe = SaveRestore.WipeId ?? string.Empty;
            if (store.WipeId != currentWipe || store.Seed != World.Seed || store.WorldSize != World.Size)
            {
                store.WipeId = currentWipe;
                store.Seed = World.Seed;
                store.WorldSize = World.Size;
                store.SettledCrates.Clear();
                dirty = true;
                SaveStore(true);
            }
        }

        private void ScheduleDebouncedSave()
        {
            dirty = true;
            if (storeLoadFailed || debounceSaveTimer != null) return;
            debounceSaveTimer = timer.Once(2f, () =>
            {
                debounceSaveTimer = null;
                SaveStore(false);
            });
        }

        private void SaveStore(bool force)
        {
            if (storeLoadFailed || store == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(DataFileName, store);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed saving CatExperience data: " + ex.Message);
            }
        }

        private PlayerAccount GetOrCreateAccount(ulong userId, string displayName = null)
        {
            if (!store.Accounts.TryGetValue(userId, out PlayerAccount acc) || acc == null)
            {
                acc = new PlayerAccount
                {
                    Name = displayName ?? string.Empty,
                    HideMiniHud = !settings.ShowMiniHudByDefault
                };
                store.Accounts[userId] = acc;
                dirty = true;
            }
            else if (!string.IsNullOrEmpty(displayName) && acc.Name != displayName)
            {
                acc.Name = displayName;
                dirty = true;
            }
            return acc;
        }

        private void ClampAccountToCurve(PlayerAccount acc)
        {
            acc.Level = Mathf.Clamp(acc.Level, 0, settings.MaxLevel);
            if (acc.Level >= settings.MaxLevel)
            {
                acc.Level = settings.MaxLevel;
                acc.CurrentXp = 0;
                acc.FractionalXp = 0.0;
                return;
            }

            int req = GetRequiredXpForTargetLevel(acc.Level + 1);
            if (acc.CurrentXp < 0) acc.CurrentXp = 0;
            while (acc.Level < settings.MaxLevel && acc.CurrentXp >= req)
            {
                acc.CurrentXp -= req;
                acc.Level++;
                if (acc.Level >= settings.MaxLevel)
                {
                    acc.CurrentXp = 0;
                    acc.FractionalXp = 0.0;
                    break;
                }
                req = GetRequiredXpForTargetLevel(acc.Level + 1);
            }
        }

        #endregion

        #region Core XP & Skill Point Math

        private int GetRequiredXpForTargetLevel(int targetLevel)
        {
            if (targetLevel < 1 || targetLevel > settings.MaxLevel) return 0;
            return requiredXpTable[targetLevel];
        }

        private int GetSkillPointsForLevel(int level)
        {
            int clamped = Mathf.Clamp(level, 0, settings.MaxLevel);
            return cumulativeSpTable[clamped];
        }

        private int GrantXpInternal(ulong userId, double amount, string sourceKey, bool notifyHud = true)
        {
            if (!ready || !settings.Enabled || !userId.IsSteamId() || amount <= 0.0 || double.IsNaN(amount) || double.IsInfinity(amount))
            {
                return 0;
            }

            BasePlayer online = BasePlayer.FindByID(userId);
            PlayerAccount acc = GetOrCreateAccount(userId, online?.displayName);
            if (acc.Level >= settings.MaxLevel)
            {
                return 0;
            }

            double totalFloat = acc.FractionalXp + amount;
            int whole = (int)Math.Floor(totalFloat + 1e-6);
            acc.FractionalXp = Math.Max(0.0, totalFloat - whole);
            if (whole <= 0)
            {
                dirty = true;
                return 0;
            }

            int oldLevel = acc.Level;
            int remaining = whole;
            int actuallyApplied = 0;

            while (remaining > 0 && acc.Level < settings.MaxLevel)
            {
                int req = GetRequiredXpForTargetLevel(acc.Level + 1);
                int needed = Math.Max(1, req - acc.CurrentXp);
                if (remaining >= needed)
                {
                    remaining -= needed;
                    actuallyApplied += needed;
                    acc.Level++;
                    acc.CurrentXp = 0;
                }
                else
                {
                    acc.CurrentXp += remaining;
                    actuallyApplied += remaining;
                    remaining = 0;
                }
            }

            if (acc.Level >= settings.MaxLevel)
            {
                acc.CurrentXp = 0;
                acc.FractionalXp = 0.0;
            }

            acc.LifetimeEarnedXp += actuallyApplied;
            dirty = true;

            if (acc.Level > oldLevel)
            {
                int totalSp = GetSkillPointsForLevel(acc.Level);
                Interface.CallHook("OnCatLevelChanged", userId, oldLevel, acc.Level, totalSp);

                if (online != null && online.IsConnected)
                {
                    int availSp = QueryAvailableSkillPoints(userId, totalSp);
                    SendReply(online, Msg(online, "LevelUp", acc.Level, totalSp, availSp));
                }
            }

            if (notifyHud && online != null && online.IsConnected)
            {
                dirtyHudPlayers.Add(userId);
            }

            return actuallyApplied;
        }

        private int QueryAvailableSkillPoints(ulong userId, int totalSp)
        {
            if (CatSkillTree != null && CatSkillTree.IsLoaded && CatSkillTree.Call("GetAvailableSkillPoints", userId) is int avail)
            {
                return Math.Max(0, avail);
            }
            return totalSp;
        }

        private float QuerySkillDeathPenaltyReduction(ulong userId)
        {
            if (CatSkillTree != null && CatSkillTree.IsLoaded && CatSkillTree.Call("GetDeathPenaltyReduction", userId) is float red)
            {
                return Mathf.Clamp(red, 0f, 0.90f);
            }
            return 0f;
        }

        #endregion

        #region Gather, Collectibles, Barrels & Natural Crates

        private void OnDispenserGather(ResourceDispenser dispenser, BasePlayer player, Item item)
        {
            if (!ready || !settings.Enabled || dispenser == null || player == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            BaseEntity entity = dispenser.GetBaseEntity();
            if (entity == null || entity.net == null || entity.OwnerID != 0) return;

            if (!TryGetResourceNodePool(entity, dispenser, out double pool) || pool <= 0.0)
            {
                return;
            }

            ulong netId = entity.net.ID.Value;
            if (!nodePools.TryGetValue(netId, out NodePoolState state))
            {
                double startSum = SumStartAmounts(dispenser);
                if (startSum <= 0.0) return;
                state = new NodePoolState { TotalPool = pool, Awarded = 0.0, StartTotalAmount = startSum };
                nodePools[netId] = state;
            }

            double currentRem = SumRemainingAmounts(dispenser);
            double depletedFrac = state.StartTotalAmount > 0.0
                ? Math.Clamp(1.0 - (currentRem / state.StartTotalAmount), 0.0, 1.0)
                : 0.0;

            double targetAward = state.TotalPool * depletedFrac;
            double delta = targetAward - state.Awarded;
            if (delta >= 0.25)
            {
                state.Awarded += delta;
                GrantXpInternal(player.userID, delta, "gather");
            }
        }

        private void OnDispenserBonus(ResourceDispenser dispenser, BasePlayer player, Item item)
        {
            if (!ready || !settings.Enabled || dispenser == null || player == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            BaseEntity entity = dispenser.GetBaseEntity();
            if (entity == null || entity.net == null || entity.OwnerID != 0) return;

            if (!TryGetResourceNodePool(entity, dispenser, out double pool) || pool <= 0.0)
            {
                return;
            }

            SettledRemainingNodePool(entity.net.ID.Value, pool, player.userID);
        }

        private bool TryGetResourceNodePool(BaseEntity entity, ResourceDispenser dispenser, out double pool)
        {
            pool = 0.0;
            if (entity is TreeEntity)
            {
                pool = settings.TreeXpPool;
                return pool > 0.0;
            }

            if (entity is OreResourceEntity ore)
            {
                // Exclude MeteorShower custom meteor nodes (which set useHotspotMinigame = false and clear containedItems)
                if (!ore.useHotspotMinigame || dispenser.containedItems == null || dispenser.containedItems.Count == 0)
                {
                    return false;
                }

                if (oreXpMap.TryGetValue(ore.ShortPrefabName, out pool))
                {
                    return pool > 0.0;
                }

                string shortName = ore.ShortPrefabName ?? string.Empty;
                if (shortName.IndexOf("sulfur", StringComparison.OrdinalIgnoreCase) >= 0) pool = 25.0;
                else if (shortName.IndexOf("metal", StringComparison.OrdinalIgnoreCase) >= 0) pool = 25.0;
                else if (shortName.IndexOf("stone", StringComparison.OrdinalIgnoreCase) >= 0) pool = 20.0;
                return pool > 0.0;
            }

            return false;
        }

        private static double SumStartAmounts(ResourceDispenser dispenser)
        {
            if (dispenser?.containedItems == null) return 0.0;
            double sum = 0.0;
            for (int i = 0; i < dispenser.containedItems.Count; i++)
            {
                ItemAmount amt = dispenser.containedItems[i];
                if (amt != null && amt.startAmount > 0f) sum += amt.startAmount;
            }
            return sum;
        }

        private static double SumRemainingAmounts(ResourceDispenser dispenser)
        {
            if (dispenser?.containedItems == null) return 0.0;
            double sum = 0.0;
            for (int i = 0; i < dispenser.containedItems.Count; i++)
            {
                ItemAmount amt = dispenser.containedItems[i];
                if (amt != null && amt.amount > 0f) sum += amt.amount;
            }
            return sum;
        }

        private void SettledRemainingNodePool(ulong netId, double totalPool, ulong userId)
        {
            if (!nodePools.TryGetValue(netId, out NodePoolState state))
            {
                state = new NodePoolState { TotalPool = totalPool, Awarded = 0.0, StartTotalAmount = 1.0 };
                nodePools[netId] = state;
            }

            double remaining = state.TotalPool - state.Awarded;
            state.Awarded = state.TotalPool;
            if (remaining > 0.01)
            {
                GrantXpInternal(userId, remaining, "gather_finish");
            }
        }

        private void OnCollectiblePickup(CollectibleEntity collectible, BasePlayer player)
        {
            if (!ready || !settings.Enabled || settings.CollectibleXp <= 0.0 || collectible?.net == null || collectible.OwnerID != 0)
            {
                return;
            }
            if (player == null || player.IsNpc || !player.userID.IsSteamId()) return;

            string prefab = collectible.PrefabName ?? collectible.ShortPrefabName ?? string.Empty;
            bool allowed = false;
            foreach (string kw in collectibleKeywords)
            {
                if (prefab.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    allowed = true;
                    break;
                }
            }
            if (!allowed) return;

            if (settledCollectibles.Count > 16384) settledCollectibles.Clear();
            if (!settledCollectibles.Add(collectible.net.ID.Value)) return;

            GrantXpInternal(player.userID, settings.CollectibleXp, "collectible");
        }

        private void OnLootSpawn(LootContainer container)
        {
            if (!ready || container?.net == null || store == null) return;
            // If a natural monument crate refreshes its loot in-place, allow its new generation to grant XP once
            if (store.SettledCrates.Remove(container.net.ID.Value))
            {
                dirty = true;
            }
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (!ready || !settings.Enabled || player == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            LootContainer crate = entity as LootContainer;
            if (crate == null || crate.net == null || crate.OwnerID != 0) return;
            if (!crateXpMap.TryGetValue(crate.ShortPrefabName, out double xp) || xp <= 0.0) return;

            if (crate is HackableLockedCrate hackable && !hackable.IsFullyHacked()) return;

            ulong netId = crate.net.ID.Value;
            if (store.SettledCrates.Contains(netId)) return;

            if (IsEventOwnedEntity(crate)) return;

            store.SettledCrates.Add(netId);
            dirty = true;
            GrantXpInternal(player.userID, xp, "crate");
        }

        private bool IsEventOwnedEntity(BaseEntity entity)
        {
            if (EventCore == null || !EventCore.IsLoaded) return false;
            if (EventCore.Call("IsEventEntity", entity) is bool isEv && isEv) return true;
            if (EventCore.Call("IsLootProtected", entity) is bool isProt && isProt) return true;
            return false;
        }

        #endregion

        #region Combat Damage Ledger, Barrels, Animals & NPCs

        private void OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (!ready || !settings.Enabled || entity?.net == null || info == null) return;
            if (entity is BasePlayer victimPlayer && victimPlayer.userID.IsSteamId()) return;

            BasePlayer attacker = info.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId()) return;

            // Exclude turrets, traps, and vehicle trample damage
            BaseEntity initiator = info.Initiator;
            if (initiator is AutoTurret || initiator is GunTrap || initiator is FlameTurret || initiator is SamSite || initiator is BaseVehicle)
            {
                return;
            }
            if (info.damageTypes != null && info.damageTypes.GetMajorityDamageType() == DamageType.Collision)
            {
                return;
            }

            if (!TryGetCombatXpPool(entity, out _)) return;

            float hpBefore = entity.Health();
            if (hpBefore <= 0f) return;

            pendingDamageChecks.Add(new PendingDamageEntry(entity, entity.net.ID.Value, attacker.userID, hpBefore));
            if (!damageFlushScheduled)
            {
                damageFlushScheduled = true;
                NextTick(flushPendingDamageAction ?? (flushPendingDamageAction = FlushPendingDamageChecks));
            }
        }

        private void FlushPendingDamageChecks()
        {
            damageFlushScheduled = false;
            if (!ready || pendingDamageChecks.Count == 0)
            {
                pendingDamageChecks.Clear();
                return;
            }

            for (int i = 0; i < pendingDamageChecks.Count; i++)
            {
                PendingDamageEntry entry = pendingDamageChecks[i];
                BaseCombatEntity entity = entry.Entity;
                if (entity == null || entity.IsDestroyed || entity.IsDead()) continue;

                float hpAfter = Mathf.Max(0f, entity.Health());
                float dealt = entry.HpBefore - hpAfter;
                if (dealt <= 0.05f) continue;

                if (!npcDamage.TryGetValue(entry.NetId, out Dictionary<ulong, float> byPlayer))
                {
                    byPlayer = new Dictionary<ulong, float>();
                    npcDamage[entry.NetId] = byPlayer;
                }

                byPlayer.TryGetValue(entry.AttackerId, out float prev);
                float maxCap = Math.Max(entry.HpBefore, entity.MaxHealth());
                byPlayer[entry.AttackerId] = Mathf.Min(maxCap, prev + dealt);
            }

            pendingDamageChecks.Clear();
        }

        private void OnEntityDeath(ResourceEntity entity, HitInfo info)
        {
            if (!ready || !settings.Enabled || entity?.net == null) return;

            ulong netId = entity.net.ID.Value;
            BasePlayer gatherer = info?.InitiatorPlayer;
            if (gatherer != null && !gatherer.IsNpc && gatherer.userID.IsSteamId() && entity.OwnerID == 0)
            {
                ResourceDispenser disp = entity.GetComponent<ResourceDispenser>();
                if (disp != null && TryGetResourceNodePool(entity, disp, out double nodePool) && nodePool > 0.0)
                {
                    SettledRemainingNodePool(netId, nodePool, gatherer.userID);
                }
            }
            nodePools.Remove(netId);
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (!ready || !settings.Enabled || entity?.net == null) return;

            ulong netId = entity.net.ID.Value;

            // 1. Roadside Barrels
            if (entity is LootContainer barrel && barrel.OwnerID == 0 && barrelXpMap.TryGetValue(barrel.ShortPrefabName, out double barrelXp))
            {
                if (barrelXp > 0.0)
                {
                    BasePlayer smasher = info?.InitiatorPlayer;
                    if (smasher != null && !smasher.IsNpc && smasher.userID.IsSteamId() && !IsEventOwnedEntity(barrel))
                    {
                        if (settledBarrels.Count > 16384) settledBarrels.Clear();
                        if (settledBarrels.Add(netId))
                        {
                            GrantXpInternal(smasher.userID, barrelXp, "barrel");
                        }
                    }
                }
                return;
            }

            // 3. Wild Animals & Hostile NPCs
            if (!TryGetCombatXpPool(entity, out double xpPool) || xpPool <= 0.0)
            {
                npcDamage.Remove(netId);
                return;
            }

            if (IsEventOwnedEntity(entity))
            {
                double mult = Math.Max(0.0, Math.Min(1.0, settings.EventNpcXpMultiplier));
                xpPool *= mult;
                if (xpPool <= 0.0)
                {
                    npcDamage.Remove(netId);
                    return;
                }
            }

            npcDamage.TryGetValue(netId, out Dictionary<ulong, float> ledger);
            npcDamage.Remove(netId);

            BasePlayer finalAttacker = info?.InitiatorPlayer;
            bool validFinalPlayer = finalAttacker != null && !finalAttacker.IsNpc && finalAttacker.userID.IsSteamId() &&
                                    !(info.Initiator is AutoTurret || info.Initiator is GunTrap || info.Initiator is FlameTurret || info.Initiator is BaseVehicle);

            if (ledger == null || ledger.Count == 0)
            {
                if (validFinalPlayer)
                {
                    GrantXpInternal(finalAttacker.userID, xpPool, "combat");
                }
                return;
            }

            float totalDealt = 0f;
            foreach (float d in ledger.Values)
            {
                if (d > 0f) totalDealt += d;
            }

            if (totalDealt <= 0.05f)
            {
                if (validFinalPlayer)
                {
                    GrantXpInternal(finalAttacker.userID, xpPool, "combat");
                }
                return;
            }

            foreach (KeyValuePair<ulong, float> kv in ledger)
            {
                if (kv.Value <= 0f) continue;
                double share = xpPool * (kv.Value / totalDealt);
                if (share >= 0.25)
                {
                    GrantXpInternal(kv.Key, share, "combat");
                }
            }
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            nodePools.Remove(id);
            npcDamage.Remove(id);
        }

        private bool TryGetCombatXpPool(BaseCombatEntity entity, out double xpPool)
        {
            xpPool = 0.0;
            if (entity == null || entity.OwnerID != 0) return false;

            // Strictly exclude coop-hatched chickens, domesticated/bred livestock, and ambient critters
            if (entity is FarmableAnimal || entity is CritterAnimal || entity is SeagullGroup || entity is BirdFlock || entity is RidableHorse)
            {
                return false;
            }
            if (entity is LivestockAnimal livestock &&
                (livestock.HasOwner || livestock.Generation > 0 || livestock.StandsInAPen || livestock.HomeTc.IsSet || livestock.IsBeingPurchased))
            {
                return false;
            }

            string shortPrefab = entity.ShortPrefabName;
            if (!string.IsNullOrEmpty(shortPrefab) && npcXpMap.TryGetValue(shortPrefab, out xpPool))
            {
                return xpPool > 0.0;
            }

            if (entity is ScientistNPC || entity is HumanNPC || entity is ScientistNPC2 || (entity is BasePlayer npcPlayer && npcPlayer.IsNpc))
            {
                bool heavy = !string.IsNullOrEmpty(shortPrefab) && shortPrefab.IndexOf("heavy", StringComparison.OrdinalIgnoreCase) >= 0;
                xpPool = heavy ? settings.DefaultHeavyScientistXp : settings.DefaultScientistXp;
                return xpPool > 0.0;
            }

            return false;
        }

        #endregion

        #region Death XP Penalty & Prescription Exemptions

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (!ready || !settings.Enabled || !settings.DeathPenalty.Enabled || player == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            if (!store.Accounts.TryGetValue(player.userID, out PlayerAccount acc) || acc == null)
            {
                return;
            }

            if (acc.Level >= settings.MaxLevel || acc.CurrentXp <= 0)
            {
                return;
            }

            if (settings.DeathPenalty.ExemptOfflineSleepers && (!player.IsConnected || player.IsSleeping()))
            {
                return;
            }

            // 1. ZaoPills Sodium Nitrite & Crushed Glass prescription exemption
            if (ZaoPills != null && ZaoPills.IsLoaded && exemptZaoDrugs.Count > 0)
            {
                string drugId = ZaoPills.Call("GetZaoRespawnDeathDrugId", player, info) as string;
                if (!string.IsNullOrEmpty(drugId) && exemptZaoDrugs.Contains(drugId))
                {
                    pendingRespawnNotices[player.userID] = Msg(player, "DeathExemptDrug");
                    return;
                }
            }

            bool isVanillaSuicide = (info?.damageTypes != null && info.damageTypes.GetMajorityDamageType() == DamageType.Suicide) ||
                                    player.lastDamage == DamageType.Suicide;

            if (!isVanillaSuicide && settings.DeathPenalty.ExemptAdminGodOrCreative && player.IsAdmin && (player.IsGod() || player.IsInCreativeMode))
            {
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;

            // 2. 180s repeat-death protection (non-suicide deaths only!)
            if (!isVanillaSuicide && settings.DeathPenalty.RepeatDeathProtectionSeconds > 0f &&
                lastNonSuicidePenaltyAt.TryGetValue(player.userID, out double lastAt) &&
                now - lastAt < settings.DeathPenalty.RepeatDeathProtectionSeconds)
            {
                pendingRespawnNotices[player.userID] = Msg(player, "DeathExemptWindow");
                return;
            }

            int req = GetRequiredXpForTargetLevel(acc.Level + 1);
            if (req <= 0) return;

            float skillReduction = QuerySkillDeathPenaltyReduction(player.userID);
            int rawPenalty = Mathf.RoundToInt(req * settings.DeathPenalty.CurrentLevelRequiredFraction * (1f - skillReduction));
            int deducted = Math.Min(acc.CurrentXp, Math.Max(0, rawPenalty));
            if (deducted <= 0) return;

            acc.CurrentXp -= deducted;
            dirty = true;

            if (!isVanillaSuicide)
            {
                lastNonSuicidePenaltyAt[player.userID] = now;
            }

            pendingRespawnNotices[player.userID] = isVanillaSuicide
                ? Msg(player, "DeathPenaltySuicide", deducted)
                : Msg(player, "DeathPenalty", deducted, acc.Level);

            dirtyHudPlayers.Add(player.userID);
        }

        private void OnPlayerRespawned(BasePlayer player)
        {
            if (!ready || player == null || player.IsNpc || !player.IsConnected) return;

            if (pendingRespawnNotices.TryGetValue(player.userID, out string notice))
            {
                pendingRespawnNotices.Remove(player.userID);
                if (!string.IsNullOrEmpty(notice))
                {
                    SendReply(player, notice);
                }
            }

            RenderMiniHud(player);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc) return;
            GetOrCreateAccount(player.userID, player.displayName);

            timer.Once(4f, () =>
            {
                if (!ready || player == null || !player.IsConnected || player.IsDead() || player.IsSleeping()) return;
                RenderMiniHud(player);
            });
        }

        private void OnPlayerSleepEnded(BasePlayer player)
        {
            if (!ready || player == null || player.IsNpc || !player.IsConnected) return;
            RenderMiniHud(player);
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            openPanels.Remove(player.userID);
            panelNotices.Remove(player.userID);
            uiThrottle.Remove(player.userID);
            dirtyHudPlayers.Remove(player.userID);
        }

        #endregion

        #region Public API & Event Completion Awards

        [HookMethod("GetLevel")]
        public int GetLevel(ulong userId)
        {
            return store != null && store.Accounts.TryGetValue(userId, out PlayerAccount acc) && acc != null ? acc.Level : 0;
        }

        [HookMethod("GetCurrentXp")]
        public int GetCurrentXp(ulong userId)
        {
            return store != null && store.Accounts.TryGetValue(userId, out PlayerAccount acc) && acc != null ? acc.CurrentXp : 0;
        }

        [HookMethod("GetNextLevelRequiredXp")]
        public int GetNextLevelRequiredXp(ulong userId)
        {
            int level = GetLevel(userId);
            return level >= settings.MaxLevel ? 0 : GetRequiredXpForTargetLevel(level + 1);
        }

        [HookMethod("GetLifetimeXp")]
        public long GetLifetimeXp(ulong userId)
        {
            return store != null && store.Accounts.TryGetValue(userId, out PlayerAccount acc) && acc != null ? acc.LifetimeEarnedXp : 0L;
        }

        [HookMethod("GetTotalSkillPoints")]
        public int GetTotalSkillPoints(ulong userId)
        {
            return GetSkillPointsForLevel(GetLevel(userId));
        }

        [HookMethod("AddXp")]
        public int AddXp(ulong userId, double amount, string sourceKey = "api")
        {
            return GrantXpInternal(userId, amount, sourceKey);
        }

        [HookMethod("NotifySkillPointsChanged")]
        public void NotifySkillPointsChanged(ulong userId)
        {
            if (!ready || !userId.IsSteamId()) return;
            dirtyHudPlayers.Add(userId);
            if (openPanels.Contains(userId))
            {
                BasePlayer player = BasePlayer.FindByID(userId);
                if (player != null && player.IsConnected)
                {
                    RenderMainPanel(player);
                }
            }
        }

        [HookMethod("OpenExperiencePanel")]
        public void OpenExperiencePanel(BasePlayer player)
        {
            if (!ready || !settings.Enabled || player == null || !player.IsConnected) return;
            panelNotices.Remove(player.userID);
            RenderMainPanel(player);
        }

        [HookMethod("AwardEventXp")]
        public void AwardEventXp(string eventKey, object participantsObj, bool isPaidChallenge)
        {
            if (!ready || !settings.Enabled || string.IsNullOrWhiteSpace(eventKey) || participantsObj == null)
            {
                return;
            }

            if (!eventXpMap.TryGetValue(eventKey.Trim(), out EventXpRule rule) || rule == null || rule.SoloXp <= 0)
            {
                return;
            }

            var recipients = new List<ulong>();
            var seen = new HashSet<ulong>();
            ExtractSteamIds(participantsObj, seen, recipients);
            if (recipients.Count == 0) return;

            int perPlayerBase;
            if (recipients.Count == 1)
            {
                perPlayerBase = Mathf.Clamp(rule.SoloXp, Math.Max(1, rule.MinPerPlayer), Math.Max(rule.SoloXp, rule.MaxPerPlayer));
            }
            else
            {
                float teamPool = rule.SoloXp * Mathf.Max(1f, rule.TeamPoolScale);
                int split = Mathf.RoundToInt(teamPool / recipients.Count);
                perPlayerBase = Mathf.Clamp(split, Math.Max(1, rule.MinPerPlayer), Math.Max(rule.MinPerPlayer, rule.MaxPerPlayer));
            }

            double now = Time.realtimeSinceStartupAsDouble;
            double windowSeconds = settings.PaidChallengeWindowMinutes * 60.0;

            for (int i = 0; i < recipients.Count; i++)
            {
                ulong uid = recipients[i];
                float mult = 1f;
                if (isPaidChallenge && windowSeconds > 0.0)
                {
                    if (!paidChallengeHistory.TryGetValue(uid, out List<double> hist))
                    {
                        hist = new List<double>();
                        paidChallengeHistory[uid] = hist;
                    }
                    hist.RemoveAll(ts => now - ts > windowSeconds);
                    int idx = Math.Min(hist.Count, settings.PaidChallengeDiminishMultipliers.Count - 1);
                    mult = Mathf.Clamp(settings.PaidChallengeDiminishMultipliers[idx], 0.1f, 1f);
                    hist.Add(now);
                }

                int finalXp = Math.Max(1, Mathf.RoundToInt(perPlayerBase * mult));
                int granted = GrantXpInternal(uid, finalXp, "event:" + eventKey);
                if (granted > 0)
                {
                    BasePlayer online = BasePlayer.FindByID(uid);
                    if (online != null && online.IsConnected)
                    {
                        string suffix = mult < 0.99f
                            ? Msg(online, "EventDiminished", Mathf.RoundToInt(mult * 100f))
                            : string.Empty;
                        SendReply(online, Msg(online, "EventXp", granted, suffix));
                    }
                }
            }
        }

        [HookMethod("AwardWeightedEventXp")]
        public void AwardWeightedEventXp(string eventKey, Dictionary<ulong, float> weights, bool isPaidChallenge)
        {
            if (!ready || !settings.Enabled || string.IsNullOrWhiteSpace(eventKey) || weights == null || weights.Count == 0)
            {
                return;
            }

            if (!eventXpMap.TryGetValue(eventKey.Trim(), out EventXpRule rule) || rule == null || rule.SoloXp <= 0)
            {
                return;
            }

            var valid = new List<KeyValuePair<ulong, float>>();
            float totalWeight = 0f;
            foreach (var kv in weights)
            {
                if (!kv.Key.IsSteamId() || kv.Value <= 0f || float.IsNaN(kv.Value) || float.IsInfinity(kv.Value))
                    continue;
                valid.Add(kv);
                totalWeight += kv.Value;
            }
            if (valid.Count == 0 || totalWeight <= 0f) return;

            float pool = valid.Count == 1
                ? Mathf.Clamp(rule.SoloXp, Math.Max(1, rule.MinPerPlayer), Math.Max(rule.SoloXp, rule.MaxPerPlayer))
                : rule.SoloXp * Mathf.Max(1f, rule.TeamPoolScale);

            double now = Time.realtimeSinceStartupAsDouble;
            double windowSeconds = settings.PaidChallengeWindowMinutes * 60.0;

            for (int i = 0; i < valid.Count; i++)
            {
                ulong uid = valid[i].Key;
                float share = valid.Count == 1 ? 1f : valid[i].Value / totalWeight;
                int baseXp = Math.Max(1, Mathf.RoundToInt(pool * share));
                if (rule.MaxPerPlayer > 0 && baseXp > rule.MaxPerPlayer)
                {
                    baseXp = rule.MaxPerPlayer;
                }

                float mult = 1f;
                if (isPaidChallenge && windowSeconds > 0.0)
                {
                    if (!paidChallengeHistory.TryGetValue(uid, out List<double> hist))
                    {
                        hist = new List<double>();
                        paidChallengeHistory[uid] = hist;
                    }
                    hist.RemoveAll(ts => now - ts > windowSeconds);
                    int idx = Math.Min(hist.Count, settings.PaidChallengeDiminishMultipliers.Count - 1);
                    mult = Mathf.Clamp(settings.PaidChallengeDiminishMultipliers[idx], 0.1f, 1f);
                    hist.Add(now);
                }

                int finalXp = Math.Max(1, Mathf.RoundToInt(baseXp * mult));
                int granted = GrantXpInternal(uid, finalXp, "event:" + eventKey);
                if (granted > 0)
                {
                    BasePlayer online = BasePlayer.FindByID(uid);
                    if (online != null && online.IsConnected)
                    {
                        string suffix = mult < 0.99f
                            ? Msg(online, "EventDiminished", Mathf.RoundToInt(mult * 100f))
                            : string.Empty;
                        SendReply(online, Msg(online, "EventXp", granted, suffix));
                    }
                }
            }
        }

        private static void ExtractSteamIds(object raw, HashSet<ulong> seen, List<ulong> output)
        {
            if (raw is ulong singleId)
            {
                if (singleId.IsSteamId() && seen.Add(singleId)) output.Add(singleId);
                return;
            }
            if (raw is BasePlayer singlePlayer)
            {
                if (singlePlayer != null && !singlePlayer.IsNpc && singlePlayer.userID.IsSteamId() && seen.Add(singlePlayer.userID))
                {
                    output.Add(singlePlayer.userID);
                }
                return;
            }
            if (raw is IEnumerable enumerable)
            {
                foreach (object item in enumerable)
                {
                    if (item is ulong id && id.IsSteamId() && seen.Add(id))
                    {
                        output.Add(id);
                    }
                    else if (item is BasePlayer bp && bp != null && !bp.IsNpc && bp.userID.IsSteamId() && seen.Add(bp.userID))
                    {
                        output.Add(bp.userID);
                    }
                }
            }
        }

        #endregion

        #region Cat Coin -> XP Exchange

        private string CurrentExchangeDayKey()
        {
            DateTimeOffset utc8 = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            DateTimeOffset shifted = utc8.AddHours(-settings.CoinExchange.ResetHourUtc8);
            return shifted.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private int GetRemainingDailyQuota(PlayerAccount acc)
        {
            string today = CurrentExchangeDayKey();
            if (acc.ExchangeDay != today)
            {
                acc.ExchangeDay = today;
                acc.ExchangedToday = 0;
                dirty = true;
            }
            return Math.Max(0, settings.CoinExchange.DailyXpCap - acc.ExchangedToday);
        }

        private double QueryCoinBalance(ulong userId)
        {
            if (Economics == null || !Economics.IsLoaded) return 0.0;
            object raw = Economics.Call("Balance", userId.ToString(CultureInfo.InvariantCulture));
            return raw != null ? Convert.ToDouble(raw, CultureInfo.InvariantCulture) : 0.0;
        }

        private void ExecuteCoinExchange(BasePlayer player, int requestedXp)
        {
            if (player == null || !player.IsConnected) return;
            PlayerAccount acc = GetOrCreateAccount(player.userID, player.displayName);

            if (!settings.CoinExchange.Enabled)
            {
                panelNotices[player.userID] = Msg(player, "NoticeExchangeOff");
                return;
            }

            if (acc.Level >= settings.MaxLevel)
            {
                panelNotices[player.userID] = Msg(player, "NoticeMaxLevel", settings.MaxLevel);
                return;
            }

            int quotaLeft = GetRemainingDailyQuota(acc);
            if (quotaLeft <= 0)
            {
                panelNotices[player.userID] = Msg(player, "NoticeQuotaFull", settings.CoinExchange.DailyXpCap, settings.CoinExchange.ResetHourUtc8.ToString("00", CultureInfo.InvariantCulture));
                return;
            }

            if (Economics == null || !Economics.IsLoaded)
            {
                panelNotices[player.userID] = Msg(player, "NoticeEconomyDown");
                return;
            }

            long xpToMax = GetRemainingXpToMaxLevel(acc);
            int targetXp = (int)Math.Min(Math.Min(requestedXp, quotaLeft), xpToMax);
            if (targetXp <= 0) return;

            double balance = QueryCoinBalance(player.userID);
            double cost = Math.Round(targetXp * settings.CoinExchange.CoinsPerXp, 2, MidpointRounding.AwayFromZero);

            if (balance + 1e-6 < cost)
            {
                // If clicking "Fill Quota", cap to affordable whole XP if > 0
                int affordableXp = (int)Math.Floor(balance / settings.CoinExchange.CoinsPerXp);
                if (requestedXp >= quotaLeft && affordableXp > 0)
                {
                    targetXp = Math.Min(targetXp, affordableXp);
                    cost = Math.Round(targetXp * settings.CoinExchange.CoinsPerXp, 2, MidpointRounding.AwayFromZero);
                }
                else
                {
                    panelNotices[player.userID] = Msg(player, "NoticeNoCoins", CoinText(player, cost), BalanceText(balance));
                    return;
                }
            }

            bool withdrawn = Economics.Call("Withdraw", player.userID.ToString(CultureInfo.InvariantCulture), cost) is bool ok && ok;
            if (!withdrawn)
            {
                panelNotices[player.userID] = Msg(player, "NoticeNoCoins", CoinText(player, cost), BalanceText(balance));
                return;
            }

            acc.ExchangedToday += targetXp;
            dirty = true;
            int granted = GrantXpInternal(player.userID, targetXp, "coin_exchange");
            ScheduleDebouncedSave();

            panelNotices[player.userID] = Msg(player, "NoticeExchanged", CoinText(player, cost), granted);
        }

        private long GetRemainingXpToMaxLevel(PlayerAccount acc)
        {
            if (acc.Level >= settings.MaxLevel) return 0L;
            long rem = GetRequiredXpForTargetLevel(acc.Level + 1) - acc.CurrentXp;
            for (int lv = acc.Level + 2; lv <= settings.MaxLevel; lv++)
            {
                rem += GetRequiredXpForTargetLevel(lv);
            }
            return Math.Max(0L, rem);
        }

        #endregion

        #region Commands & CUI (Mini HUD + /xp Dossier Panel)

        private void CmdOpenPanel(BasePlayer player, string command, string[] args)
        {
            if (!ready || !settings.Enabled || player == null || !player.IsConnected) return;
            panelNotices.Remove(player.userID);
            RenderMainPanel(player);
        }

        [ConsoleCommand(ConsoleActionCmd)]
        private void CmdUiAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || !settings.Enabled || player == null || !player.IsConnected) return;

            float now = Time.realtimeSinceStartup;
            if (uiThrottle.TryGetValue(player.userID, out float last) && now - last < 0.15f) return;
            uiThrottle[player.userID] = now;

            string action = arg.GetString(0, string.Empty);
            switch (action)
            {
                case "open":
                    panelNotices.Remove(player.userID);
                    RenderMainPanel(player);
                    return;

                case "close":
                    CloseMainPanel(player);
                    return;

                case "skill":
                    CloseMainPanel(player);
                    if (CatSkillTree != null && CatSkillTree.IsLoaded)
                    {
                        CatSkillTree.Call("OpenSkillTreePanel", player);
                    }
                    else
                    {
                        player.SendConsoleCommand("chat.say", "/st");
                    }
                    return;

                case "hud":
                    PlayerAccount acc = GetOrCreateAccount(player.userID, player.displayName);
                    acc.HideMiniHud = !acc.HideMiniHud;
                    dirty = true;
                    RenderMiniHud(player);
                    RenderMainPanel(player);
                    return;

                case "buy":
                    int amount = arg.GetInt(1, 0);
                    if (amount > 0)
                    {
                        ExecuteCoinExchange(player, amount);
                        RenderMiniHud(player);
                        RenderMainPanel(player);
                    }
                    return;
            }
        }

        [ConsoleCommand("catexp.status")]
        private void CmdConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            long maxCumXp = settings.MaxLevel >= 1 ? cumulativeXpTable[settings.MaxLevel] : 0L;
            int maxSp = settings.MaxLevel >= 1 ? cumulativeSpTable[settings.MaxLevel] : 0;
            arg.ReplyWith(
                $"enabled={settings.Enabled} accounts={store?.Accounts.Count ?? 0} maxLv={settings.MaxLevel} " +
                $"maxCumXp={maxCumXp} maxSp={maxSp} settledCrates={store?.SettledCrates.Count ?? 0} " +
                $"activeNodePools={nodePools.Count} activeNpcLedgers={npcDamage.Count} " +
                $"deps: Econ={Economics?.IsLoaded == true} ZaoPills={ZaoPills?.IsLoaded == true} SkillTree={CatSkillTree?.IsLoaded == true}");
        }

        [ConsoleCommand("catexp.inspect")]
        private void CmdConsoleInspect(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            ulong uid = arg.GetUInt64(0, 0UL);
            if (!uid.IsSteamId() || store == null || !store.Accounts.TryGetValue(uid, out PlayerAccount acc) || acc == null)
            {
                arg.ReplyWith("Account not found. Usage: catexp.inspect <steamId>");
                return;
            }
            int nextReq = acc.Level >= settings.MaxLevel ? 0 : GetRequiredXpForTargetLevel(acc.Level + 1);
            int totalSp = GetSkillPointsForLevel(acc.Level);
            int availSp = QueryAvailableSkillPoints(uid, totalSp);
            arg.ReplyWith($"uid={uid} name={acc.Name} lv={acc.Level}/{settings.MaxLevel} xp={acc.CurrentXp}/{nextReq} lifetime={acc.LifetimeEarnedXp} sp={availSp}/{totalSp} exchangedToday={acc.ExchangedToday}");
        }

        [ConsoleCommand("catexp.adjust")]
        private void CmdConsoleAdjust(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            ulong uid = arg.GetUInt64(0, 0UL);
            int delta = arg.GetInt(1, 0);
            if (!uid.IsSteamId() || delta == 0 || store == null || !store.Accounts.TryGetValue(uid, out PlayerAccount acc) || acc == null)
            {
                arg.ReplyWith("Usage: catexp.adjust <steamId> <deltaXp>");
                return;
            }

            int oldLevel = acc.Level;
            long currentTotal = (acc.Level >= 1 ? cumulativeXpTable[Math.Min(acc.Level, settings.MaxLevel)] : 0L) + acc.CurrentXp;
            long targetTotal = Math.Max(0L, currentTotal + delta);
            acc.LifetimeEarnedXp = Math.Max(0L, acc.LifetimeEarnedXp + delta);

            int newLv = 0;
            long rem = targetTotal;
            while (newLv < settings.MaxLevel)
            {
                int req = GetRequiredXpForTargetLevel(newLv + 1);
                if (rem < req) break;
                rem -= req;
                newLv++;
            }

            acc.Level = newLv;
            if (newLv >= settings.MaxLevel)
            {
                acc.CurrentXp = 0;
                acc.FractionalXp = 0.0;
            }
            else
            {
                acc.CurrentXp = (int)rem;
            }

            dirty = true;
            SaveStore(true);

            int totalSp = GetSkillPointsForLevel(acc.Level);
            if (acc.Level != oldLevel)
            {
                Interface.CallHook("OnCatLevelChanged", uid, oldLevel, acc.Level, totalSp);
            }

            BasePlayer online = BasePlayer.FindByID(uid);
            if (online != null && online.IsConnected)
            {
                RenderMiniHud(online);
                if (openPanels.Contains(uid)) RenderMainPanel(online);
            }

            int nextReq = acc.Level >= settings.MaxLevel ? 0 : GetRequiredXpForTargetLevel(acc.Level + 1);
            int availSp = QueryAvailableSkillPoints(uid, totalSp);
            arg.ReplyWith($"Adjusted uid={uid} by {delta} XP -> lv={acc.Level}/{settings.MaxLevel} xp={acc.CurrentXp}/{nextReq} lifetime={acc.LifetimeEarnedXp} sp={availSp}/{totalSp}");
        }

        private void CloseMainPanel(BasePlayer player)
        {
            if (player == null) return;
            openPanels.Remove(player.userID);
            CuiHelper.DestroyUi(player, PanelName);
        }

        private void FlushDirtyHuds()
        {
            if (!ready || dirtyHudPlayers.Count == 0) return;

            flushBuffer.Clear();
            foreach (ulong uid in dirtyHudPlayers) flushBuffer.Add(uid);
            dirtyHudPlayers.Clear();

            for (int i = 0; i < flushBuffer.Count; i++)
            {
                ulong uid = flushBuffer[i];
                BasePlayer player = BasePlayer.FindByID(uid);
                if (player == null || !player.IsConnected || player.IsDead() || player.IsSleeping()) continue;
                RenderMiniHud(player);
            }
        }

        private void RenderMiniHud(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            CuiHelper.DestroyUi(player, HudName);

            if (!settings.Enabled) return;
            PlayerAccount acc = GetOrCreateAccount(player.userID, player.displayName);
            if (acc.HideMiniHud) return;

            int nextReq = acc.Level >= settings.MaxLevel ? 0 : GetRequiredXpForTargetLevel(acc.Level + 1);
            float fill = acc.Level >= settings.MaxLevel ? 1f : (nextReq > 0 ? Mathf.Clamp01((float)acc.CurrentXp / nextReq) : 0f);
            int totalSp = GetSkillPointsForLevel(acc.Level);
            int availSp = QueryAvailableSkillPoints(player.userID, totalSp);

            string progText = acc.Level >= settings.MaxLevel
                ? Msg(player, "HudMaxProgress")
                : $"{acc.CurrentXp}/{nextReq} XP";
            string label = Msg(player, "HudFormat", acc.Level, progText, availSp);

            var elements = new CuiElementContainer();
            elements.Add(new CuiPanel
            {
                Image = { Color = "0.08 0.08 0.075 0.78" },
                RectTransform = { AnchorMin = settings.MiniHudAnchorMin, AnchorMax = settings.MiniHudAnchorMax },
                CursorEnabled = false
            }, "Hud", HudName);

            if (fill > 0.005f)
            {
                elements.Add(new CuiPanel
                {
                    Image = { Color = availSp > 0 ? "0.33 0.48 0.20 0.75" : "0.72 0.54 0.22 0.65" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = $"{fill:0.###} 1" }
                }, HudName);
            }

            elements.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} open", Color = "0 0 0 0" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = label, FontSize = 10, Align = TextAnchor.MiddleCenter, Color = ColorTitle }
            }, HudName);

            CuiHelper.AddUi(player, elements);
        }

        private void RenderMainPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            CuiHelper.DestroyUi(player, PanelName);
            openPanels.Add(player.userID);

            PlayerAccount acc = GetOrCreateAccount(player.userID, player.displayName);
            int quotaLeft = GetRemainingDailyQuota(acc);
            int usedToday = settings.CoinExchange.DailyXpCap - quotaLeft;
            int nextReq = acc.Level >= settings.MaxLevel ? 0 : GetRequiredXpForTargetLevel(acc.Level + 1);
            float ratio = acc.Level >= settings.MaxLevel ? 1f : (nextReq > 0 ? Mathf.Clamp01((float)acc.CurrentXp / nextReq) : 0f);
            int totalSp = GetSkillPointsForLevel(acc.Level);
            int availSp = QueryAvailableSkillPoints(player.userID, totalSp);
            double balance = QueryCoinBalance(player.userID);

            int nextMilestoneLv = ((acc.Level / settings.MilestoneInterval) + 1) * settings.MilestoneInterval;
            bool ru = PlayerLanguage(player) == "ru";
            string milestoneText = nextMilestoneLv <= settings.MaxLevel
                ? (ru ? $"ур. {nextMilestoneLv}" : $"Lv.{nextMilestoneLv}")
                : Msg(player, "UiMilestoneDone");

            var ui = new CuiElementContainer();

            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, "Overlay", PanelName);

            // Click outside to close
            ui.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} close", Color = "0 0 0 0" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, PanelName);

            string frame = ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0.20 0.14", AnchorMax = "0.80 0.86" }
            }, PanelName);

            string box = ui.Add(new CuiPanel
            {
                Image = { Color = ColorBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, frame);

            // Header + top yellow accent
            string header = ui.Add(new CuiPanel
            {
                Image = { Color = ColorHeader },
                RectTransform = { AnchorMin = "0 0.89", AnchorMax = "1 1" }
            }, box);

            ui.Add(new CuiPanel
            {
                Image = { Color = ColorGoldBar },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -2", OffsetMax = "0 0" }
            }, header);

            ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 1" }
            }, header);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiTitle"), FontSize = 16, Align = TextAnchor.UpperLeft, Color = ColorTitle },
                RectTransform = { AnchorMin = "0.03 0.42", AnchorMax = "0.60 0.90" }
            }, header);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiSubtitle"), FontSize = ru ? 10 : 11, Align = TextAnchor.LowerLeft, Color = ColorMuted },
                RectTransform = { AnchorMin = "0.03 0.06", AnchorMax = "0.52 0.48" }
            }, header);

            ui.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} hud", Color = acc.HideMiniHud ? ColorBtnMuted : ColorBtn },
                RectTransform = { AnchorMin = "0.53 0.22", AnchorMax = "0.68 0.78" },
                Text = { Text = Msg(player, acc.HideMiniHud ? "UiHudOff" : "UiHudOn"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = ColorText }
            }, header);

            ui.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} skill", Color = ColorBlue },
                RectTransform = { AnchorMin = "0.69 0.22", AnchorMax = "0.87 0.78" },
                Text = { Text = Msg(player, "UiTabSkill"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = ColorBlueText }
            }, header);

            ui.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} close", Color = ColorRed },
                RectTransform = { AnchorMin = "0.88 0.22", AnchorMax = "0.97 0.78" },
                Text = { Text = Msg(player, "UiClose"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = ColorTitle }
            }, header);

            // Top Summary Card (Rank + Skill Points + Progress Bar)
            string rankCard = ui.Add(new CuiPanel
            {
                Image = { Color = ColorCard },
                RectTransform = { AnchorMin = "0.03 0.62", AnchorMax = "0.97 0.86" }
            }, box);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiLevelLabel"), FontSize = 10, Align = TextAnchor.LowerLeft, Color = ColorMuted },
                RectTransform = { AnchorMin = "0.03 0.74", AnchorMax = "0.45 0.92" }
            }, rankCard);

            string rankValue = acc.Level >= settings.MaxLevel
                ? Msg(player, "UiMaxRank", acc.Level)
                : Msg(player, "UiRankFmt", acc.Level, settings.MaxLevel);

            ui.Add(new CuiLabel
            {
                Text = { Text = rankValue, FontSize = 20, Align = TextAnchor.MiddleLeft, Color = ColorGoldText },
                RectTransform = { AnchorMin = "0.03 0.44", AnchorMax = "0.45 0.74" }
            }, rankCard);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiSkillPointsLabel"), FontSize = 10, Align = TextAnchor.LowerRight, Color = ColorMuted },
                RectTransform = { AnchorMin = "0.52 0.74", AnchorMax = "0.97 0.92" }
            }, rankCard);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiSkillPointsFmt", availSp, totalSp), FontSize = 18, Align = TextAnchor.MiddleRight, Color = availSp > 0 ? ColorGreenText : ColorTitle },
                RectTransform = { AnchorMin = "0.52 0.44", AnchorMax = "0.97 0.74" }
            }, rankCard);

            // Progress Well
            string barWell = ui.Add(new CuiPanel
            {
                Image = { Color = ColorWell },
                RectTransform = { AnchorMin = "0.03 0.22", AnchorMax = "0.97 0.40" }
            }, rankCard);

            if (ratio > 0.004f)
            {
                ui.Add(new CuiPanel
                {
                    Image = { Color = ColorGoldBar },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = $"{ratio:0.###} 1" }
                }, barWell);
            }

            string progLabel = acc.Level >= settings.MaxLevel
                ? Msg(player, "UiProgressMax")
                : Msg(player, "UiProgressFmt", acc.CurrentXp, nextReq, Mathf.RoundToInt(ratio * 100f));

            ui.Add(new CuiLabel
            {
                Text = { Text = progLabel, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = ColorTitle },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, barWell);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiLifetimeFmt", acc.LifetimeEarnedXp, settings.MilestoneBonusPoints, milestoneText), FontSize = 11, Align = TextAnchor.MiddleLeft, Color = ColorMuted },
                RectTransform = { AnchorMin = "0.03 0.03", AnchorMax = "0.97 0.20" }
            }, rankCard);

            // Middle Rules Card
            string rulesCard = ui.Add(new CuiPanel
            {
                Image = { Color = ColorCard },
                RectTransform = { AnchorMin = "0.03 0.35", AnchorMax = "0.97 0.59" }
            }, box);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiRulesTitle"), FontSize = 12, Align = TextAnchor.UpperLeft, Color = ColorGoldText },
                RectTransform = { AnchorMin = "0.03 0.74", AnchorMax = "0.97 0.93" }
            }, rulesCard);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiRulesBody"), FontSize = 11, Align = TextAnchor.UpperLeft, Color = ColorText },
                RectTransform = { AnchorMin = "0.03 0.06", AnchorMax = "0.97 0.73" }
            }, rulesCard);

            // Bottom Coin -> XP Exchange Card
            string exchCard = ui.Add(new CuiPanel
            {
                Image = { Color = ColorCard },
                RectTransform = { AnchorMin = "0.03 0.09", AnchorMax = "0.97 0.32" }
            }, box);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiExchangeTitle"), FontSize = 12, Align = TextAnchor.UpperLeft, Color = ColorGoldText },
                RectTransform = { AnchorMin = "0.03 0.74", AnchorMax = "0.97 0.94" }
            }, exchCard);

            ui.Add(new CuiLabel
            {
                Text =
                {
                    Text = Msg(player, "UiExchangeMeta",
                        CoinText(player, settings.CoinExchange.CoinsPerXp),
                        usedToday,
                        settings.CoinExchange.DailyXpCap,
                        settings.CoinExchange.ResetHourUtc8.ToString("00", CultureInfo.InvariantCulture),
                        BalanceText(balance)),
                    FontSize = 11,
                    Align = TextAnchor.MiddleLeft,
                    Color = ColorText
                },
                RectTransform = { AnchorMin = "0.03 0.52", AnchorMax = "0.97 0.73" }
            }, exchCard);

            int btnCount = Math.Min(3, settings.CoinExchange.QuickAmounts.Count);
            float left = 0.03f;
            float gap = 0.02f;
            float width = 0.22f;

            for (int i = 0; i < btnCount; i++)
            {
                int amt = Math.Max(1, settings.CoinExchange.QuickAmounts[i]);
                double cost = Math.Round(amt * settings.CoinExchange.CoinsPerXp, 2, MidpointRounding.AwayFromZero);
                bool canClick = settings.CoinExchange.Enabled && acc.Level < settings.MaxLevel && quotaLeft > 0;
                float x0 = left + i * (width + gap);
                float x1 = x0 + width;

                ui.Add(new CuiButton
                {
                    Button = { Command = canClick ? $"{ConsoleActionCmd} buy {amt}" : string.Empty, Color = canClick ? ColorGold : ColorBtnMuted },
                    RectTransform = { AnchorMin = $"{x0:0.###} 0.10", AnchorMax = $"{x1:0.###} 0.46" },
                    Text =
                    {
                        Text = Msg(player, "UiBuyBtn", amt, CoinText(player, cost)),
                        FontSize = 11,
                        Align = TextAnchor.MiddleCenter,
                        Color = canClick ? ColorGoldText : ColorMuted
                    }
                }, exchCard);
            }

            float maxBtnX0 = left + btnCount * (width + gap);
            bool canFill = settings.CoinExchange.Enabled && acc.Level < settings.MaxLevel && quotaLeft > 0;
            string fillLabel = quotaLeft > 0
                ? Msg(player, "UiBuyMaxBtn", quotaLeft)
                : Msg(player, "UiQuotaFull");

            ui.Add(new CuiButton
            {
                Button = { Command = canFill ? $"{ConsoleActionCmd} buy {quotaLeft}" : string.Empty, Color = canFill ? ColorGreen : ColorBtnMuted },
                RectTransform = { AnchorMin = $"{maxBtnX0:0.###} 0.10", AnchorMax = "0.97 0.46" },
                Text = { Text = fillLabel, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = canFill ? ColorGreenText : ColorMuted }
            }, exchCard);

            if (panelNotices.TryGetValue(player.userID, out string notice) && !string.IsNullOrEmpty(notice))
            {
                ui.Add(new CuiLabel
                {
                    Text = { Text = notice, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = ColorGoldText },
                    RectTransform = { AnchorMin = "0.03 0.02", AnchorMax = "0.97 0.08" }
                }, box);
            }

            CuiHelper.AddUi(player, ui);
        }

        #endregion
    }
}
