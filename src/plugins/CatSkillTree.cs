using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Facepunch;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using Rust.Ai.Gen2;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Cat Skill Tree", "OWALabuy", "1.0.0")]
    [Description("Three-Ministries 18-skill native PVE progression tree with auto free wipe respec and Cat Coin mid-wipe respec.")]
    public sealed class CatSkillTree : RustPlugin
    {
        private const string DataFileName = "CatSkillTree";
        private const string PanelName = "CatSkillTree.Panel";
        private const string ConsoleActionCmd = "catskill.ui";

        private const string BranchPlenty = "plenty";
        private const string BranchPeace = "peace";
        private const string BranchLove = "love";

        // 18 Canonical Skill IDs
        private const string SkHotspot = "plenty_hotspot";
        private const string SkHarvest = "plenty_harvest";
        private const string SkLumberCrit = "plenty_lumber_crit";
        private const string SkFastCraft = "plenty_fast_craft";
        private const string SkOreRegen = "plenty_ore_regen";
        private const string SkRecycler = "plenty_recycler";

        private const string SkHunter = "peace_hunter";
        private const string SkHeadshot = "peace_headshot";
        private const string SkThickSkin = "peace_thick_skin";
        private const string SkBloodthirst = "peace_bloodthirst";
        private const string SkExtMag = "peace_ext_mag";
        private const string SkAmmoMagic = "peace_ammo_magic";

        private const string SkBarrelSmash = "love_barrel_smash";
        private const string SkIronGut = "love_iron_gut";
        private const string SkCarefulGear = "love_careful_gear";
        private const string SkCatStep = "love_cat_step";
        private const string SkAcePilot = "love_ace_pilot";
        private const string SkScavenger = "love_scavenger";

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
        private const string ColorOrange = "0.340 0.175 0.075 1";
        private const string ColorOrangeText = "0.996 0.502 0.098 1";
        private const string ColorPink = "0.300 0.165 0.205 1";
        private const string ColorPinkText = "0.827 0.525 0.608 1";
        private const string ColorBtn = "0.196 0.188 0.184 1";
        private const string ColorBtnMuted = "0.145 0.141 0.137 0.95";
        private const string ColorRed = "0.800 0.141 0.114 1";
        private const string ColorTitle = "0.922 0.859 0.698 1";
        private const string ColorText = "0.835 0.769 0.631 1";
        private const string ColorMuted = "0.659 0.600 0.518 1";

        private static readonly FieldInfo HeliThrustField =
            typeof(BaseHelicopter).GetField("engineThrustMax", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin ZaoPills;
        [PluginReference] private Plugin EventCore;

        private PluginConfig settings;
        private StoreData store;
        private bool ready;
        private bool dirty;
        private bool storeLoadFailed;

        private readonly List<SkillDescriptor> allSkills = new List<SkillDescriptor>();
        private readonly Dictionary<string, SkillDescriptor> skillsById = new Dictionary<string, SkillDescriptor>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<SkillDescriptor>> skillsByBranch = new Dictionary<string, List<SkillDescriptor>>(StringComparer.Ordinal);

        private HashSet<string> barrelPrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> cratePrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> autoLootShortnames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<ulong> autoLootZaoSkins = new HashSet<ulong>();
        private HashSet<string> extMagBlacklist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> ammoMagicBlacklist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<int, int> vanillaMagCaps = new Dictionary<int, int>();
        private readonly Dictionary<ulong, int> regeneratedOreGen = new Dictionary<ulong, int>();
        private readonly HashSet<ulong> settledOreRegenRolls = new HashSet<ulong>();
        private readonly Dictionary<ulong, ulong> recyclerOperators = new Dictionary<ulong, ulong>();
        private readonly Dictionary<ulong, double> lastBloodthirstAt = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, Vector2> lastMetabolism = new Dictionary<ulong, Vector2>();
        private readonly Dictionary<ulong, ActivePilotBoost> activePilotHelis = new Dictionary<ulong, ActivePilotBoost>();
        private readonly HashSet<ulong> activeCrafters = new HashSet<ulong>();
        private readonly Dictionary<ulong, long> acceleratedCraftKey = new Dictionary<ulong, long>();

        private readonly Dictionary<ulong, string> selectedTabs = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, string> panelNotices = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, float> uiThrottle = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> openPanels = new HashSet<ulong>();
        private readonly List<ulong> idBuffer = new List<ulong>();

        private Timer saveTimer;
        private Timer craftTimer;

        #region Models & Config

        private sealed class SkillDescriptor
        {
            public string Id;
            public string Branch;
            public int Tier;
            public int MaxRank;
            public float[] PrimaryValues;
            public float[] SecondaryValues;
        }

        private sealed class ActivePilotBoost
        {
            public BaseHelicopter Heli;
            public ulong PilotId;
            public float BaselineThrust;
        }

        private sealed class SkillNodeConfig
        {
            public int Tier = 1;
            public int MaxRank = 5;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public float[] PrimaryValues = new float[5];

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public float[] SecondaryValues = Array.Empty<float>();
        }

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public float SaveIntervalSeconds = 60f;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ChatCommands = new List<string> { "st", "skill" };

            public int Tier1RequiredBranchPoints = 0;
            public int Tier2RequiredBranchPoints = 5;
            public int Tier3RequiredBranchPoints = 12;

            public bool AutoFreeRespecOnWipe = true;
            public double RespecCoinsPerPoint = 2.0;
            public int RespecCooldownSeconds = 600;

            public int MaxOreRegenChain = 2;
            public float BloodthirstCooldownSeconds = 1.5f;
            public float BloodthirstCalories = 12f;
            public float BloodthirstHydration = 8f;

            public ulong ExcludedCustomSkinMin = 9100000000000000000UL;

            public bool AutoLootZaoRoadsideDrugs = true;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<ulong> AutoLootZaoDrugSkinIds = new List<ulong>
            {
                9100000000000000011UL,
                9100000000000000015UL,
                9100000000000000018UL
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> BarrelAutoLootShortnames = new List<string>
            {
                "scrap",
                "crude.oil",
                "lowgradefuel",
                "blueprintfragment",
                "blueprintpage",
                "blueprintbook",
                "basicblueprintfragment",
                "advancedblueprintfragment",
                "metalblade",
                "metalpipe",
                "metalspring",
                "gears",
                "roadsigns",
                "rope",
                "sewingkit",
                "sheetmetal",
                "tarp",
                "propanetank",
                "fuse",
                "fuse.highgrade",
                "semibody",
                "smgbody",
                "riflebody",
                "techparts",
                "cctv.camera",
                "targeting.computer"
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> BarrelShortPrefabs = new List<string>
            {
                "loot-barrel-1",
                "loot-barrel-2",
                "loot_barrel_1",
                "loot_barrel_2",
                "oil_barrel",
                "roadsign1",
                "roadsign2",
                "roadsign3",
                "roadsign4",
                "roadsign5",
                "roadsign6",
                "roadsign7",
                "roadsign8",
                "roadsign9"
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> NaturalCrateShortPrefabs = new List<string>
            {
                "crate_normal_2",
                "crate_normal_2_food",
                "crate_normal_2_medical",
                "crate_tools",
                "crate_basic",
                "crate_mine",
                "crate_underwater_basic",
                "foodbox",
                "minecart",
                "crate_normal",
                "crate_underwater_advanced",
                "crate_elite",
                "codelockedhackablecrate",
                "codelockedhackablecrate_oilrig"
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ExtendedMagBlacklistShortnames = new List<string>
            {
                "rocket.launcher",
                "multiplegrenadelauncher",
                "homingmissile.launcher",
                "bow.hunting",
                "bow.compound",
                "crossbow",
                "minicrossbow",
                "pistol.eoka",
                "blunderbuss",
                "speargun"
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> AmmoMagicBlacklistShortnames = new List<string>
            {
                "rocket.launcher",
                "multiplegrenadelauncher",
                "homingmissile.launcher",
                "flamethrower",
                "militaryflamethrower"
            };

            public float ScavengerCoinChanceWeight = 0.5f;
            public int ScavengerScrapMin = 2;
            public int ScavengerScrapMax = 5;
            public int ScavengerCoinsMin = 3;
            public int ScavengerCoinsMax = 8;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, SkillNodeConfig> Skills = DefaultSkillNodes();

            public static Dictionary<string, SkillNodeConfig> DefaultSkillNodes()
            {
                return new Dictionary<string, SkillNodeConfig>
                {
                    [SkHotspot] = new SkillNodeConfig { Tier = 1, MaxRank = 5, PrimaryValues = new[] { 0.20f, 0.40f, 0.60f, 0.80f, 1.00f } },
                    [SkHarvest] = new SkillNodeConfig { Tier = 1, MaxRank = 5, PrimaryValues = new[] { 0.04f, 0.08f, 0.12f, 0.16f, 0.20f } },
                    [SkLumberCrit] = new SkillNodeConfig { Tier = 2, MaxRank = 5, PrimaryValues = new[] { 0.05f, 0.10f, 0.15f, 0.20f, 0.25f } },
                    [SkFastCraft] = new SkillNodeConfig { Tier = 2, MaxRank = 5, PrimaryValues = new[] { 0.15f, 0.30f, 0.45f, 0.60f, 0.75f } },
                    [SkOreRegen] = new SkillNodeConfig { Tier = 3, MaxRank = 5, PrimaryValues = new[] { 0.06f, 0.12f, 0.18f, 0.24f, 0.30f } },
                    [SkRecycler] = new SkillNodeConfig
                    {
                        Tier = 3,
                        MaxRank = 5,
                        PrimaryValues = new[] { 0.03f, 0.06f, 0.09f, 0.12f, 0.15f },
                        SecondaryValues = new[] { 0.05f, 0.10f, 0.15f, 0.20f, 0.25f }
                    },

                    [SkHunter] = new SkillNodeConfig { Tier = 1, MaxRank = 5, PrimaryValues = new[] { 0.03f, 0.06f, 0.09f, 0.12f, 0.15f } },
                    [SkHeadshot] = new SkillNodeConfig { Tier = 1, MaxRank = 5, PrimaryValues = new[] { 0.04f, 0.08f, 0.12f, 0.16f, 0.20f } },
                    [SkThickSkin] = new SkillNodeConfig { Tier = 2, MaxRank = 5, PrimaryValues = new[] { 0.03f, 0.06f, 0.09f, 0.12f, 0.15f } },
                    [SkBloodthirst] = new SkillNodeConfig { Tier = 2, MaxRank = 5, PrimaryValues = new[] { 3f, 6f, 9f, 12f, 15f } },
                    [SkExtMag] = new SkillNodeConfig { Tier = 3, MaxRank = 5, PrimaryValues = new[] { 0.10f, 0.20f, 0.30f, 0.40f, 0.50f } },
                    [SkAmmoMagic] = new SkillNodeConfig { Tier = 3, MaxRank = 5, PrimaryValues = new[] { 0.03f, 0.06f, 0.09f, 0.12f, 0.15f } },

                    [SkBarrelSmash] = new SkillNodeConfig { Tier = 1, MaxRank = 5, PrimaryValues = new[] { 0.60f, 1.20f, 1.80f, 2.50f, 99.0f } },
                    [SkIronGut] = new SkillNodeConfig
                    {
                        Tier = 1,
                        MaxRank = 5,
                        PrimaryValues = new[] { 0.07f, 0.14f, 0.21f, 0.28f, 0.35f },
                        SecondaryValues = new[] { 68f, 76f, 84f, 92f, 100f }
                    },
                    [SkCarefulGear] = new SkillNodeConfig { Tier = 2, MaxRank = 5, PrimaryValues = new[] { 0.05f, 0.10f, 0.15f, 0.20f, 0.25f } },
                    [SkCatStep] = new SkillNodeConfig { Tier = 2, MaxRank = 5, PrimaryValues = new[] { 0.16f, 0.32f, 0.48f, 0.64f, 0.80f } },
                    [SkAcePilot] = new SkillNodeConfig { Tier = 3, MaxRank = 5, PrimaryValues = new[] { 0.05f, 0.10f, 0.15f, 0.20f, 0.25f } },
                    [SkScavenger] = new SkillNodeConfig
                    {
                        Tier = 3,
                        MaxRank = 5,
                        PrimaryValues = new[] { 0.05f, 0.10f, 0.15f, 0.20f, 0.25f },
                        SecondaryValues = new[] { 0.08f, 0.16f, 0.24f, 0.32f, 0.40f }
                    }
                };
            }
        }

        private sealed class PlayerSkillProfile
        {
            public string Name = string.Empty;
            public Dictionary<string, int> Ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            public bool DisableAcePilot;
            public long LastRespecUnix;
            public bool PendingWipeRespecNotice;
        }

        private sealed class StoreData
        {
            public int Version = 1;
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<ulong, PlayerSkillProfile> Profiles = new Dictionary<ulong, PlayerSkillProfile>();
            public HashSet<ulong> ScavengedCrates = new HashSet<ulong>();
        }

        #endregion

        #region Config, Catalog & Localization

        private static readonly (string Id, string Branch)[] CanonicalOrder =
        {
            (SkHotspot, BranchPlenty),
            (SkHarvest, BranchPlenty),
            (SkLumberCrit, BranchPlenty),
            (SkFastCraft, BranchPlenty),
            (SkOreRegen, BranchPlenty),
            (SkRecycler, BranchPlenty),

            (SkHunter, BranchPeace),
            (SkHeadshot, BranchPeace),
            (SkThickSkin, BranchPeace),
            (SkBloodthirst, BranchPeace),
            (SkExtMag, BranchPeace),
            (SkAmmoMagic, BranchPeace),

            (SkBarrelSmash, BranchLove),
            (SkIronGut, BranchLove),
            (SkCarefulGear, BranchLove),
            (SkCatStep, BranchLove),
            (SkAcePilot, BranchLove),
            (SkScavenger, BranchLove)
        };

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
                PrintWarning("Invalid CatSkillTree config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }

            SanitizeAndBuildCatalog();
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void SanitizeAndBuildCatalog()
        {
            settings.SaveIntervalSeconds = Mathf.Clamp(settings.SaveIntervalSeconds, 15f, 600f);
            settings.Tier1RequiredBranchPoints = Math.Max(0, settings.Tier1RequiredBranchPoints);
            settings.Tier2RequiredBranchPoints = Math.Max(settings.Tier1RequiredBranchPoints, settings.Tier2RequiredBranchPoints);
            settings.Tier3RequiredBranchPoints = Math.Max(settings.Tier2RequiredBranchPoints, settings.Tier3RequiredBranchPoints);
            settings.RespecCoinsPerPoint = Math.Max(0.0, settings.RespecCoinsPerPoint);
            settings.RespecCooldownSeconds = Mathf.Clamp(settings.RespecCooldownSeconds, 0, 86400);
            settings.MaxOreRegenChain = Mathf.Clamp(settings.MaxOreRegenChain, 1, 5);
            settings.BloodthirstCooldownSeconds = Mathf.Clamp(settings.BloodthirstCooldownSeconds, 0.2f, 30f);
            settings.ScavengerCoinChanceWeight = Mathf.Clamp01(settings.ScavengerCoinChanceWeight);
            settings.ScavengerScrapMin = Math.Max(1, settings.ScavengerScrapMin);
            settings.ScavengerScrapMax = Math.Max(settings.ScavengerScrapMin, settings.ScavengerScrapMax);
            settings.ScavengerCoinsMin = Math.Max(1, settings.ScavengerCoinsMin);
            settings.ScavengerCoinsMax = Math.Max(settings.ScavengerCoinsMin, settings.ScavengerCoinsMax);

            if (settings.ChatCommands == null || settings.ChatCommands.Count == 0)
            {
                settings.ChatCommands = new List<string> { "st", "skill" };
            }

            Dictionary<string, SkillNodeConfig> defaults = PluginConfig.DefaultSkillNodes();
            if (settings.Skills == null) settings.Skills = defaults;

            allSkills.Clear();
            skillsById.Clear();
            skillsByBranch.Clear();
            skillsByBranch[BranchPlenty] = new List<SkillDescriptor>();
            skillsByBranch[BranchPeace] = new List<SkillDescriptor>();
            skillsByBranch[BranchLove] = new List<SkillDescriptor>();

            for (int i = 0; i < CanonicalOrder.Length; i++)
            {
                string id = CanonicalOrder[i].Id;
                string branch = CanonicalOrder[i].Branch;
                if (!settings.Skills.TryGetValue(id, out SkillNodeConfig cfg) || cfg == null || cfg.PrimaryValues == null || cfg.PrimaryValues.Length == 0)
                {
                    cfg = defaults[id];
                    settings.Skills[id] = cfg;
                }

                int maxRank = Mathf.Clamp(cfg.MaxRank, 1, cfg.PrimaryValues.Length);
                var desc = new SkillDescriptor
                {
                    Id = id,
                    Branch = branch,
                    Tier = Mathf.Clamp(cfg.Tier, 1, 3),
                    MaxRank = maxRank,
                    PrimaryValues = cfg.PrimaryValues,
                    SecondaryValues = cfg.SecondaryValues ?? Array.Empty<float>()
                };

                allSkills.Add(desc);
                skillsById[id] = desc;
                skillsByBranch[branch].Add(desc);
            }

            barrelPrefabs = ToCleanSet(settings.BarrelShortPrefabs);
            cratePrefabs = ToCleanSet(settings.NaturalCrateShortPrefabs);
            autoLootShortnames = ToCleanSet(settings.BarrelAutoLootShortnames);
            extMagBlacklist = ToCleanSet(settings.ExtendedMagBlacklistShortnames);
            ammoMagicBlacklist = ToCleanSet(settings.AmmoMagicBlacklistShortnames);

            autoLootZaoSkins = new HashSet<ulong>();
            if (settings.AutoLootZaoDrugSkinIds != null)
            {
                foreach (ulong s in settings.AutoLootZaoDrugSkinIds)
                {
                    if (s > 0) autoLootZaoSkins.Add(s);
                }
            }
        }

        private static HashSet<string> ToCleanSet(List<string> list)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (list == null) return set;
            for (int i = 0; i < list.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(list[i])) set.Add(list[i].Trim());
            }
            return set;
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["WipeRespec"] = "<color=#7EC8E3>[Ministry of Truth]</color> New wipe detected—all skill points automatically refunded for free ({0} SP ready in /st).",
                ["OreRegen"] = "<color=#F5C97A>[Ministry of Plenty]</color> Vein Regeneration triggered ({0}/{1})—a fresh ore node emerged!",
                ["ScavengerScrap"] = "<color=#E87A90>[Ministry of Love]</color> Cat Paw Scavenger dug up +{0} bonus Scrap!",
                ["ScavengerCoins"] = "<color=#E87A90>[Ministry of Love]</color> Cat Paw Scavenger snagged +{0} bonus Cat Coins!",
                ["UiTitle"] = "THREE MINISTRIES · SKILL ALLOCATION",
                ["UiSubtitle"] = "Lv.{0}  |  Available: {1} SP  |  Allocated: {2} / {3} SP  |  Balance: {4} Cat Coins",
                ["UiTabXp"] = "XP Dossier (/xp)",
                ["UiClose"] = "Close",
                ["UiRespecBranch"] = "Reset Branch ({0}c)",
                ["UiRespecAll"] = "Reset All ({0}c)",
                ["UiBranch.plenty"] = "Ministry of Plenty · Gather & Craft ({0}/30)",
                ["UiBranch.peace"] = "Ministry of Peace · Combat & Purge ({0}/30)",
                ["UiBranch.love"] = "Ministry of Love · Mobility & Logistics ({0}/30)",
                ["UiTierBadge"] = "T{0}",
                ["UiUpgradeBtn"] = "+1 Upgrade",
                ["UiMaxedBtn"] = "MAXED",
                ["UiNeedBranchPts"] = "Need {0} Branch SP",
                ["UiNoSpBtn"] = "0 SP Left",
                ["UiPilotOn"] = "Lift: ON",
                ["UiPilotOff"] = "Lift: OFF",
                ["UiFooterHint"] = "T2 requires {0} SP in branch · T3 requires {1} SP · Free auto-respec every wipe · Mid-wipe respec: {2} Cat Coins/SP",
                ["NoticeUpgraded"] = "Upgraded [{0}] to Lv.{1}!",
                ["NoticeNoSp"] = "No available Skill Points. Earn XP or open /xp.",
                ["NoticeTierLocked"] = "Requires {0} points invested in this Ministry branch first.",
                ["NoticeNothingToRespec"] = "No allocated Skill Points to refund.",
                ["NoticeRespecCd"] = "Respec cooldown active: {0}s remaining.",
                ["NoticeEconDown"] = "Economy service unavailable; no coins charged.",
                ["NoticeNoCoins"] = "Not enough Cat Coins for respec (need {0}, have {1}).",
                ["NoticeRespecDone"] = "Refunded {0} Skill Points (-{1} Cat Coins).",

                // Skill titles & concise descriptions
                ["Name.plenty_hotspot"] = "Sweet-Spot Magnet",
                ["Desc.plenty_hotspot"] = "Auto-hits tree X-markers & ore sparkles (faster gather pace).",
                ["Effect.plenty_hotspot"] = "Auto-hit chance: {0}%",

                ["Name.plenty_harvest"] = "Harvest Blessing",
                ["Desc.plenty_harvest"] = "Extra mature crop yield on hand-pick or /plink (excludes clones/seeds).",
                ["Effect.plenty_harvest"] = "Crop yield: +{0}%",

                ["Name.plenty_lumber_crit"] = "Lumberjack Crit",
                ["Desc.plenty_lumber_crit"] = "Chance per swing to fell the entire tree and collect remaining wood.",
                ["Effect.plenty_lumber_crit"] = "Instant fell: {0}%",

                ["Name.plenty_fast_craft"] = "Swift Artisan",
                ["Desc.plenty_fast_craft"] = "Shortens personal crafting duration without changing material costs.",
                ["Effect.plenty_fast_craft"] = "Craft time: -{0}%",

                ["Name.plenty_ore_regen"] = "Vein Regeneration",
                ["Desc.plenty_ore_regen"] = "Chance on ore depletion to respawn the same ore node (up to 2 chains).",
                ["Effect.plenty_ore_regen"] = "Respawn chance: {0}%",

                ["Name.plenty_recycler"] = "Precision Salvage",
                ["Desc.plenty_recycler"] = "Boosts recycler output and refunds gear & base repair costs.",
                ["Effect.plenty_recycler"] = "Recycle +{0}% · Repair -{1}%",

                ["Name.peace_hunter"] = "Purge Mastery",
                ["Desc.peace_hunter"] = "Increases direct damage dealt to hostile NPCs and wild animals.",
                ["Effect.peace_hunter"] = "PVE damage: +{0}%",

                ["Name.peace_headshot"] = "Deadeye",
                ["Desc.peace_headshot"] = "Extra headshot damage multiplier against hostile NPCs and wild animals.",
                ["Effect.peace_headshot"] = "Headshot bonus: +{0}%",

                ["Name.peace_thick_skin"] = "Thick Hide",
                ["Desc.peace_thick_skin"] = "Reduces incoming damage from NPCs, wild animals, and PVE blasts.",
                ["Effect.peace_thick_skin"] = "Damage taken: -{0}%",

                ["Name.peace_bloodthirst"] = "Bloodthirst",
                ["Desc.peace_bloodthirst"] = "Killing hostile NPCs or wild animals restores HP, food & water (excludes livestock).",
                ["Effect.peace_bloodthirst"] = "On kill: +{0} HP",

                ["Name.peace_ext_mag"] = "Extended Magazine",
                ["Desc.peace_ext_mag"] = "Expands firearm magazine capacity on reload (excludes launchers/bows).",
                ["Effect.peace_ext_mag"] = "Mag capacity: +{0}%",

                ["Name.peace_ammo_magic"] = "Lucky Chamber",
                ["Desc.peace_ammo_magic"] = "Chance per shot to refund the round to your mag (excludes rockets & launchers).",
                ["Effect.peace_ammo_magic"] = "Free shot: {0}%",

                ["Name.love_barrel_smash"] = "One-Hit Barrel",
                ["Desc.love_barrel_smash"] = "Boosts barrel & roadsign damage; Lv.5 one-hits & auto-loots scrap/oil/BPs/components.",
                ["Effect.love_barrel_smash"] = "Barrel/sign dmg +{0}%",
                ["EffectMax.love_barrel_smash"] = "1-Hit Kill + Auto-Loot",

                ["Name.love_iron_gut"] = "Iron Metabolism",
                ["Desc.love_iron_gut"] = "Slows calorie/water burn and raises base respawn HP (Lv.5 = 100 HP).",
                ["Effect.love_iron_gut"] = "Burn -{0}% · Respawn {1} HP",

                ["Name.love_careful_gear"] = "Respect State Property",
                ["Desc.love_careful_gear"] = "Reduces durability wear on weapons, tools, and armor.",
                ["Effect.love_careful_gear"] = "Wear loss: -{0}%",

                ["Name.love_cat_step"] = "Feline Footwork",
                ["Desc.love_cat_step"] = "Soft paw pads cushion high drops to reduce fall damage.",
                ["Effect.love_cat_step"] = "Fall damage: -{0}%",

                ["Name.love_ace_pilot"] = "Ace Pilot",
                ["Desc.love_ace_pilot"] = "Extra lift thrust while piloting mini/scrap/attack helis (toggleable).",
                ["Effect.love_ace_pilot"] = "Heli lift: +{0}%",

                ["Name.love_scavenger"] = "Cat Paw Scavenger",
                ["Desc.love_scavenger"] = "Bonus scrap/coins on barrels & natural crates; reduces death XP loss.",
                ["Effect.love_scavenger"] = "Bonus chance {0}% · Death XP -{1}%"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["WipeRespec"] = "<color=#7EC8E3>[真理部]</color> 新档已开启，技能点已自动免费全额退还（当前可用 {0} 点，输入 /st 重新配点）。",
                ["OreRegen"] = "<color=#F5C97A>[富裕部]</color> 矿脉再生触发（第 {0}/{1} 次），原地涌出新矿脉！",
                ["ScavengerScrap"] = "<color=#E87A90>[友爱部]</color> 猫爪拾荒额外扒出 +{0} 废料！",
                ["ScavengerCoins"] = "<color=#E87A90>[友爱部]</color> 猫爪拾荒额外摸出 +{0} 猫币！",
                ["UiTitle"] = "三大部 · 居民专长配给终端",
                ["UiSubtitle"] = "Lv.{0}  |  可用点数：{1}  |  已分配：{2} / {3}  |  余额：{4} 猫币",
                ["UiTabXp"] = "经验档案 (/xp)",
                ["UiClose"] = "关闭",
                ["UiRespecBranch"] = "重置本部 ({0}币)",
                ["UiRespecAll"] = "全洗点 ({0}币)",
                ["UiBranch.plenty"] = "富裕部 · 采集与工匠 ({0}/30)",
                ["UiBranch.peace"] = "和平部 · 武装与清剿 ({0}/30)",
                ["UiBranch.love"] = "友爱部 · 机动与后勤 ({0}/30)",
                ["UiTierBadge"] = "T{0}",
                ["UiUpgradeBtn"] = "+1 升级",
                ["UiMaxedBtn"] = "已满级",
                ["UiNeedBranchPts"] = "需本部 {0} 点",
                ["UiNoSpBtn"] = "点数不足",
                ["UiPilotOn"] = "升力:开",
                ["UiPilotOff"] = "升力:关",
                ["UiFooterHint"] = "同部满 {0} 点解锁 T2 · 满 {1} 点解锁 T3 · 每次清档自动免费全洗 · 平日洗点 {2} 猫币/点",
                ["NoticeUpgraded"] = "已将【{0}】提升至 Lv.{1}！",
                ["NoticeNoSp"] = "可用技能点不足，去肝经验或打开 /xp 查看。",
                ["NoticeTierLocked"] = "需先在本部累计投入 {0} 点才能解锁该阶技能。",
                ["NoticeNothingToRespec"] = "当前没有可退还的已分配技能点。",
                ["NoticeRespecCd"] = "洗点冷却中，还需等待 {0} 秒。",
                ["NoticeEconDown"] = "经济服务暂不可用，未扣猫币。",
                ["NoticeNoCoins"] = "洗点猫币不足（需要 {0}，当前 {1}）。",
                ["NoticeRespecDone"] = "已退还 {0} 点技能点（消耗 {1} 猫币）。",

                ["Name.plenty_hotspot"] = "弱点磁吸",
                ["Desc.plenty_hotspot"] = "砍树挖矿概率自动命中红叉与矿石亮点，显著加快采集节奏。",
                ["Effect.plenty_hotspot"] = "自动命中：{0}%",

                ["Name.plenty_harvest"] = "丰收祝福",
                ["Desc.plenty_harvest"] = "手收或 /plink 收成熟作物额外增产（不含克隆苗与种子）。",
                ["Effect.plenty_harvest"] = "作物增产：+{0}%",

                ["Name.plenty_lumber_crit"] = "伐木暴击",
                ["Desc.plenty_lumber_crit"] = "每次挥砍概率直接放倒整棵树并拿齐剩余全部木头。",
                ["Effect.plenty_lumber_crit"] = "一刀放倒：{0}%",

                ["Name.plenty_fast_craft"] = "巧匠疾造",
                ["Desc.plenty_fast_craft"] = "缩短个人搓物品制作耗时，不改变配方资源成本。",
                ["Effect.plenty_fast_craft"] = "制作耗时：-{0}%",

                ["Name.plenty_ore_regen"] = "矿脉再生",
                ["Desc.plenty_ore_regen"] = "挖完矿石概率原地再刷一块同类矿（单矿点上限连触 2 次）。",
                ["Effect.plenty_ore_regen"] = "再生概率：{0}%",

                ["Name.plenty_recycler"] = "精工拆解",
                ["Desc.plenty_recycler"] = "提高分解机废料与零件产出，并按比例返还修装备与修建筑材料。",
                ["Effect.plenty_recycler"] = "分解 +{0}% · 修理省 {1}%",

                ["Name.peace_hunter"] = "清剿专精",
                ["Desc.peace_hunter"] = "对敌对 NPC 与野生动物造成的直接伤害提升。",
                ["Effect.peace_hunter"] = "清剿伤害：+{0}%",

                ["Name.peace_headshot"] = "要害锁定",
                ["Desc.peace_headshot"] = "对敌对 NPC 与野生动物爆头时额外追加伤害。",
                ["Effect.peace_headshot"] = "爆头增伤：+{0}%",

                ["Name.peace_thick_skin"] = "皮糙肉厚",
                ["Desc.peace_thick_skin"] = "受到敌对 NPC、野生动物及 PVE 爆炸的伤害减免。",
                ["Effect.peace_thick_skin"] = "受伤减免：-{0}%",

                ["Name.peace_bloodthirst"] = "嗜血续航",
                ["Desc.peace_bloodthirst"] = "击杀敌对 NPC 或野生动物瞬回生命并补少量饱食水分（排除家禽家畜）。",
                ["Effect.peace_bloodthirst"] = "击杀回血：+{0} HP",

                ["Name.peace_ext_mag"] = "扩容弹匣",
                ["Desc.peace_ext_mag"] = "换弹时提高枪械弹匣容量（排除火箭筒/榴弹/弓弩/土喷，转交不吞弹）。",
                ["Effect.peace_ext_mag"] = "弹匣容量：+{0}%",

                ["Name.peace_ammo_magic"] = "弹药魔术",
                ["Desc.peace_ammo_magic"] = "开火时概率不消耗当前子弹（排除火箭弹与榴弹重武器）。",
                ["Effect.peace_ammo_magic"] = "免耗概率：{0}%",

                ["Name.love_barrel_smash"] = "一击破桶",
                ["Desc.love_barrel_smash"] = "大幅提高敲桶与路标伤害；满级一击必破并将废料/油/蓝图/零件自动收入背包。",
                ["Effect.love_barrel_smash"] = "桶/路标伤害 +{0}%",
                ["EffectMax.love_barrel_smash"] = "一击必破 + 白名单入包",

                ["Name.love_iron_gut"] = "铁胃代谢",
                ["Desc.love_iron_gut"] = "降低日常饥渴消耗，并提高复活初始血量（满级复活满 100 血）。",
                ["Effect.love_iron_gut"] = "消耗 -{0}% · 复活 {1} 血",

                ["Name.love_careful_gear"] = "爱惜公物",
                ["Desc.love_careful_gear"] = "降低工具、武器与护甲的日常耐久损耗。",
                ["Effect.love_careful_gear"] = "耐久损耗：-{0}%",

                ["Name.love_cat_step"] = "猫步轻功",
                ["Desc.love_cat_step"] = "高处落地肉垫缓冲，大幅减免坠落伤害。",
                ["Effect.love_cat_step"] = "坠落减伤：-{0}%",

                ["Name.love_ace_pilot"] = "王牌飞行员",
                ["Desc.love_ace_pilot"] = "驾驶小飞机/废料机/武直时提升升力推力（离座还原，可随时开关）。",
                ["Effect.love_ace_pilot"] = "直升机升力：+{0}%",

                ["Name.love_scavenger"] = "猫爪拾荒",
                ["Desc.love_scavenger"] = "敲桶与首开自然箱概率额外掉废料或猫币；同时减免死亡扣经验比例。",
                ["Effect.love_scavenger"] = "额外拾荒 {0}% · 死扣 -{1}%"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["WipeRespec"] = "<color=#7EC8E3>[Министерство правды]</color> Новый вайп. Все очки навыков возвращены бесплатно. Доступно ОН: {0}. Распределите их в /st.",
                ["OreRegen"] = "<color=#F5C97A>[Министерство изобилия]</color> Жила восстановилась ({0}/{1}). Можно снова за работу!",
                ["ScavengerScrap"] = "<color=#E87A90>[Министерство любви]</color> «Кошачья лапа» наскребла ещё +{0} металлолома!",
                ["ScavengerCoins"] = "<color=#E87A90>[Министерство любви]</color> «Кошачья лапа» наскребла ещё +{0} Котокоинов!",
                ["UiTitle"] = "ТРИ МИНИСТЕРСТВА · НАВЫКИ ЖИТЕЛЯ",
                ["UiSubtitle"] = "Ур. {0}  |  Свободно: {1} ОН  |  Вложено: {2}/{3} ОН  |  Котокоины: {4}",
                ["UiTabXp"] = "Досье (/xp)",
                ["UiClose"] = "Закрыть",
                ["UiRespecBranch"] = "Сброс ветки: {0}",
                ["UiRespecAll"] = "Сбросить всё: {0}",
                ["UiBranch.plenty"] = "Министерство изобилия\nДобыча и крафт ({0}/30)",
                ["UiBranch.peace"] = "Министерство мира\nБой и зачистка ({0}/30)",
                ["UiBranch.love"] = "Министерство любви\nМобильность и тыл ({0}/30)",
                ["UiTierBadge"] = "T{0}",
                ["UiUpgradeBtn"] = "Улучшить",
                ["UiMaxedBtn"] = "МАКС",
                ["UiNeedBranchPts"] = "В ветку: {0} ОН",
                ["UiNoSpBtn"] = "Нет ОН",
                ["UiPilotOn"] = "Тяга: ВКЛ",
                ["UiPilotOff"] = "Тяга: ВЫКЛ",
                ["UiFooterHint"] = "В одной ветке: T2 — {0} ОН, T3 — {1} ОН · При вайпе сброс бесплатный · Котокоинов за сброс 1 ОН: {2}",
                ["NoticeUpgraded"] = "Навык «{0}» повышен до ур. {1}!",
                ["NoticeNoSp"] = "Не хватает очков навыков. Наберите опыт. Подробнее в /xp.",
                ["NoticeTierLocked"] = "Сначала вложите {0} ОН в эту ветку.",
                ["NoticeNothingToRespec"] = "Вы ещё не вложили очков навыков.",
                ["NoticeRespecCd"] = "Снова сбросить навыки можно через {0} с.",
                ["NoticeEconDown"] = "Оплата временно недоступна. Котокоины не списаны.",
                ["NoticeNoCoins"] = "Недостаточно Котокоинов для сброса (нужно {0}, есть {1}).",
                ["NoticeRespecDone"] = "Возвращено ОН: {0}. Списано Котокоинов: {1}.",

                ["Name.plenty_hotspot"] = "Точный удар",
                ["Desc.plenty_hotspot"] = "При добыче есть шанс автоматически попасть в крестик на дереве или в блик на руде.",
                ["Effect.plenty_hotspot"] = "Автопопадание: {0}%",

                ["Name.plenty_harvest"] = "Щедрый урожай",
                ["Desc.plenty_harvest"] = "Больше урожая при сборе спелых растений вручную или через /plink. Кроме клонов и семян.",
                ["Effect.plenty_harvest"] = "Урожайность: +{0}%",

                ["Name.plenty_lumber_crit"] = "Крит лесоруба",
                ["Desc.plenty_lumber_crit"] = "С каждым ударом есть шанс свалить дерево и получить всю оставшуюся древесину.",
                ["Effect.plenty_lumber_crit"] = "Мгновенная рубка: {0}%",

                ["Name.plenty_fast_craft"] = "Ловкий мастер",
                ["Desc.plenty_fast_craft"] = "Вы крафтите быстрее. Расход материалов прежний.",
                ["Effect.plenty_fast_craft"] = "Время крафта: -{0}%",

                ["Name.plenty_ore_regen"] = "Вторая жила",
                ["Desc.plenty_ore_regen"] = "На месте добытой жилы может появиться такая же. До двух раз подряд.",
                ["Effect.plenty_ore_regen"] = "Новая жила: {0}%",

                ["Name.plenty_recycler"] = "Точная разборка",
                ["Desc.plenty_recycler"] = "Больше металлолома и компонентов при переработке. Возврат части затрат на ремонт вещей и построек.",
                ["Effect.plenty_recycler"] = "Выход +{0}% · Возврат {1}%",

                ["Name.peace_hunter"] = "Мастер зачистки",
                ["Desc.peace_hunter"] = "Увеличивает прямой урон по враждебным NPC и диким животным.",
                ["Effect.peace_hunter"] = "Урон в PvE: +{0}%",

                ["Name.peace_headshot"] = "Меткий стрелок",
                ["Desc.peace_headshot"] = "Больше урона при попадании в голову враждебному NPC или дикому животному.",
                ["Effect.peace_headshot"] = "Урон в голову: +{0}%",

                ["Name.peace_thick_skin"] = "Толстая шкура",
                ["Desc.peace_thick_skin"] = "Меньше урона от враждебных NPC, диких животных и взрывов в PvE.",
                ["Effect.peace_thick_skin"] = "Входящий урон: -{0}%",

                ["Name.peace_bloodthirst"] = "Кровожадность",
                ["Desc.peace_bloodthirst"] = "Убийство враждебного NPC или дикого зверя восстанавливает HP и слегка утоляет голод и жажду. Домашние животные не в счёт.",
                ["Effect.peace_bloodthirst"] = "За убийство: +{0} HP",

                ["Name.peace_ext_mag"] = "Ёмкий магазин",
                ["Desc.peace_ext_mag"] = "Больше патронов после перезарядки. Без ракетниц, гранатомётов, луков, арбалетов, самопалов и гарпунов.",
                ["Effect.peace_ext_mag"] = "Ёмкость магазина: +{0}%",

                ["Name.peace_ammo_magic"] = "Фокус с патронами",
                ["Desc.peace_ammo_magic"] = "Есть шанс не потратить патрон при выстреле. Не действует на ракетницы, гранатомёты и огнемёты.",
                ["Effect.peace_ammo_magic"] = "Экономия патрона: {0}%",

                ["Name.love_barrel_smash"] = "Гроза бочек",
                ["Desc.love_barrel_smash"] = "Больше урона по бочкам и дорожным знакам. На максимуме — один удар и автосбор металлолома, топлива, чертежей и компонентов.",
                ["Effect.love_barrel_smash"] = "Урон по бочкам/знакам +{0}%",
                ["EffectMax.love_barrel_smash"] = "Один удар + автосбор",

                ["Name.love_iron_gut"] = "Железный желудок",
                ["Desc.love_iron_gut"] = "Голод и жажда нарастают медленнее. Больше HP при возрождении, до 100 на высшем уровне навыка.",
                ["Effect.love_iron_gut"] = "Расход −{0}% · Старт: {1} HP",

                ["Name.love_careful_gear"] = "Береги казённое!",
                ["Desc.love_careful_gear"] = "Инструменты, оружие и броня изнашиваются медленнее.",
                ["Effect.love_careful_gear"] = "Износ: -{0}%",

                ["Name.love_cat_step"] = "Кошачья грация",
                ["Desc.love_cat_step"] = "Приземляйтесь на мягкие лапы и получайте меньше урона при падении.",
                ["Effect.love_cat_step"] = "Урон от падения: -{0}%",

                ["Name.love_ace_pilot"] = "Пилот-ас",
                ["Desc.love_ace_pilot"] = "Усиливает тягу миникоптера, транспортного и боевого вертолётов, пока вы за штурвалом. Можно отключить.",
                ["Effect.love_ace_pilot"] = "Тяга: +{0}%",

                ["Name.love_scavenger"] = "Кошачья лапа",
                ["Desc.love_scavenger"] = "Шанс найти ещё металлолом или Котокоины в бочках и при первом открытии ящиков на карте. Меньше потерь XP при смерти.",
                ["Effect.love_scavenger"] = "Находка: {0}% · Штраф −{1}%"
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
            LoadStore();

            var registered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in settings.ChatCommands)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string clean = raw.Trim().TrimStart('/');
                if (clean.Length > 0 && registered.Add(clean))
                {
                    cmd.AddChatCommand(clean, this, nameof(CmdOpenSkillTree));
                }
            }
        }

        private void OnServerInitialized()
        {
            if (storeLoadFailed)
            {
                PrintError("CatSkillTree paused because existing data file failed to load. Fix or restore the data file and reload; original file will NOT be overwritten.");
                return;
            }

            if (HeliThrustField == null)
            {
                PrintWarning("BaseHelicopter.engineThrustMax reflection lookup failed; love_ace_pilot will be inactive.");
            }

            ReconcileWipeAndAutoRespec();
            ready = true;

            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || player.IsNpc || !player.IsConnected) continue;
                GetOrCreateProfile(player.userID, player.displayName);
                SyncMountedPilotBoost(player);
                SyncPlayerInventoryMagazines(player);
            }

            saveTimer = timer.Every(settings.SaveIntervalSeconds, () => SaveStore(false));
        }

        private void OnNewSave(string filename)
        {
            ReconcileWipeAndAutoRespec(forceReset: true);
        }

        private void OnServerSave() => SaveStore(false);

        private void Unload()
        {
            ready = false;
            saveTimer?.Destroy();
            saveTimer = null;
            craftTimer?.Destroy();
            craftTimer = null;

            try
            {
                SaveStore(false);
            }
            finally
            {
                RestoreAllPilotHelicopters();

                foreach (BasePlayer player in BasePlayer.activePlayerList)
                {
                    if (player == null || player.IsNpc) continue;
                    RestorePlayerInventoryMagazines(player);
                    if (player.IsConnected)
                    {
                        CuiHelper.DestroyUi(player, PanelName);
                    }
                }

                vanillaMagCaps.Clear();
                regeneratedOreGen.Clear();
                settledOreRegenRolls.Clear();
                recyclerOperators.Clear();
                lastBloodthirstAt.Clear();
                lastMetabolism.Clear();
                activeCrafters.Clear();
                acceleratedCraftKey.Clear();
                selectedTabs.Clear();
                panelNotices.Clear();
                uiThrottle.Clear();
                openPanels.Clear();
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
                        PrintError("CatSkillTree data file exists but deserialized to null; write-back locked to protect original save.");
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
                    PrintError("Failed reading existing CatSkillTree data; write-back locked to protect original save: " + ex.Message);
                    store = new StoreData();
                }
            }
            else
            {
                store = new StoreData();
            }

            if (store.Profiles == null) store.Profiles = new Dictionary<ulong, PlayerSkillProfile>();
            if (store.ScavengedCrates == null) store.ScavengedCrates = new HashSet<ulong>();

            foreach (PlayerSkillProfile prof in store.Profiles.Values)
            {
                if (prof?.Ranks == null) continue;
                var invalidKeys = new List<string>();
                foreach (KeyValuePair<string, int> kv in prof.Ranks)
                {
                    if (!skillsById.TryGetValue(kv.Key, out SkillDescriptor desc) || kv.Value <= 0)
                    {
                        invalidKeys.Add(kv.Key);
                    }
                }
                for (int i = 0; i < invalidKeys.Count; i++) prof.Ranks.Remove(invalidKeys[i]);
            }
        }

        private void ReconcileWipeAndAutoRespec(bool forceReset = false)
        {
            if (storeLoadFailed || store == null) return;
            string currentWipe = SaveRestore.WipeId ?? string.Empty;
            bool wipeChanged = forceReset ||
                               (!string.IsNullOrEmpty(store.WipeId) &&
                                (store.WipeId != currentWipe || store.Seed != World.Seed || store.WorldSize != World.Size));

            if (wipeChanged || string.IsNullOrEmpty(store.WipeId))
            {
                if (wipeChanged && settings.AutoFreeRespecOnWipe)
                {
                    int resetCount = 0;
                    foreach (PlayerSkillProfile prof in store.Profiles.Values)
                    {
                        if (prof?.Ranks != null && prof.Ranks.Count > 0)
                        {
                            prof.Ranks.Clear();
                            prof.PendingWipeRespecNotice = true;
                            resetCount++;
                        }
                    }
                    Puts($"Wipe change detected: automatically refunded skill points for {resetCount} player profiles.");
                }

                store.WipeId = currentWipe;
                store.Seed = World.Seed;
                store.WorldSize = World.Size;
                store.ScavengedCrates.Clear();
                dirty = true;
                SaveStore(true);
            }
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
                PrintError("Failed saving CatSkillTree data: " + ex.Message);
            }
        }

        private PlayerSkillProfile GetOrCreateProfile(ulong userId, string displayName = null)
        {
            if (!store.Profiles.TryGetValue(userId, out PlayerSkillProfile prof) || prof == null)
            {
                prof = new PlayerSkillProfile { Name = displayName ?? string.Empty };
                store.Profiles[userId] = prof;
                dirty = true;
            }
            else if (!string.IsNullOrEmpty(displayName) && prof.Name != displayName)
            {
                prof.Name = displayName;
                dirty = true;
            }
            if (prof.Ranks == null) prof.Ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            return prof;
        }

        #endregion

        #region Skill Point Queries & Allocation Logic

        private int GetSkillRank(ulong userId, string skillId)
        {
            if (!ready || !settings.Enabled || store == null) return 0;
            if (!store.Profiles.TryGetValue(userId, out PlayerSkillProfile prof) || prof?.Ranks == null) return 0;
            if (!prof.Ranks.TryGetValue(skillId, out int rank) || rank <= 0) return 0;
            return skillsById.TryGetValue(skillId, out SkillDescriptor desc) ? Math.Min(rank, desc.MaxRank) : 0;
        }

        private float GetPrimaryValue(ulong userId, string skillId)
        {
            int rank = GetSkillRank(userId, skillId);
            if (rank <= 0 || !skillsById.TryGetValue(skillId, out SkillDescriptor desc)) return 0f;
            return desc.PrimaryValues[Math.Min(rank - 1, desc.PrimaryValues.Length - 1)];
        }

        private float GetSecondaryValue(ulong userId, string skillId)
        {
            int rank = GetSkillRank(userId, skillId);
            if (rank <= 0 || !skillsById.TryGetValue(skillId, out SkillDescriptor desc) || desc.SecondaryValues.Length == 0) return 0f;
            return desc.SecondaryValues[Math.Min(rank - 1, desc.SecondaryValues.Length - 1)];
        }

        private int QueryTotalSkillPoints(ulong userId)
        {
            if (CatExperience != null && CatExperience.IsLoaded && CatExperience.Call("GetTotalSkillPoints", userId) is int sp)
            {
                return Math.Max(0, sp);
            }
            return 0;
        }

        private int QueryPlayerLevel(ulong userId)
        {
            if (CatExperience != null && CatExperience.IsLoaded && CatExperience.Call("GetLevel", userId) is int lv)
            {
                return Math.Max(0, lv);
            }
            return 0;
        }

        private int GetSpentPoints(PlayerSkillProfile prof)
        {
            if (prof?.Ranks == null || prof.Ranks.Count == 0) return 0;
            int sum = 0;
            foreach (KeyValuePair<string, int> kv in prof.Ranks)
            {
                if (kv.Value > 0 && skillsById.TryGetValue(kv.Key, out SkillDescriptor d))
                {
                    sum += Math.Min(kv.Value, d.MaxRank);
                }
            }
            return sum;
        }

        private int GetBranchSpentPoints(PlayerSkillProfile prof, string branch)
        {
            if (prof?.Ranks == null || !skillsByBranch.TryGetValue(branch, out List<SkillDescriptor> list)) return 0;
            int sum = 0;
            for (int i = 0; i < list.Count; i++)
            {
                SkillDescriptor d = list[i];
                if (prof.Ranks.TryGetValue(d.Id, out int r) && r > 0)
                {
                    sum += Math.Min(r, d.MaxRank);
                }
            }
            return sum;
        }

        private int GetRequiredBranchPointsForTier(int tier)
        {
            switch (tier)
            {
                case 2: return settings.Tier2RequiredBranchPoints;
                case 3: return settings.Tier3RequiredBranchPoints;
                default: return settings.Tier1RequiredBranchPoints;
            }
        }

        [HookMethod("GetAvailableSkillPoints")]
        public int GetAvailableSkillPoints(ulong userId)
        {
            int total = QueryTotalSkillPoints(userId);
            if (store == null || !store.Profiles.TryGetValue(userId, out PlayerSkillProfile prof) || prof == null)
            {
                return total;
            }
            return Math.Max(0, total - GetSpentPoints(prof));
        }

        [HookMethod("GetDeathPenaltyReduction")]
        public float GetDeathPenaltyReduction(ulong userId)
        {
            return Mathf.Clamp(GetSecondaryValue(userId, SkScavenger), 0f, 0.90f);
        }

        [HookMethod("OpenSkillTreePanel")]
        public void OpenSkillTreePanel(BasePlayer player)
        {
            if (!ready || !settings.Enabled || player == null || !player.IsConnected) return;
            panelNotices.Remove(player.userID);
            RenderSkillPanel(player);
        }

        private void OnCatLevelChanged(ulong userId, int oldLevel, int newLevel, int totalSp)
        {
            if (!ready) return;

            BasePlayer player = BasePlayer.FindByID(userId);
            if (newLevel < oldLevel && store != null && store.Profiles.TryGetValue(userId, out PlayerSkillProfile prof) && prof != null)
            {
                if (GetSpentPoints(prof) > Math.Max(0, totalSp))
                {
                    prof.Ranks.Clear();
                    dirty = true;
                    SaveStore(false);
                    if (player != null && player.IsConnected)
                    {
                        SyncMountedPilotBoost(player);
                        SyncPlayerInventoryMagazines(player);
                    }
                }
            }

            if (openPanels.Contains(userId) && player != null && player.IsConnected)
            {
                RenderSkillPanel(player);
            }
        }

        private void TryUpgradeSkill(BasePlayer player, string skillId)
        {
            if (player == null || !skillsById.TryGetValue(skillId, out SkillDescriptor desc)) return;

            PlayerSkillProfile prof = GetOrCreateProfile(player.userID, player.displayName);
            int totalSp = QueryTotalSkillPoints(player.userID);
            int spent = GetSpentPoints(prof);
            int avail = Math.Max(0, totalSp - spent);
            if (avail <= 0)
            {
                panelNotices[player.userID] = Msg(player, "NoticeNoSp");
                return;
            }

            prof.Ranks.TryGetValue(skillId, out int curRank);
            curRank = Math.Clamp(curRank, 0, desc.MaxRank);
            if (curRank >= desc.MaxRank) return;

            int branchPts = GetBranchSpentPoints(prof, desc.Branch);
            int reqPts = GetRequiredBranchPointsForTier(desc.Tier);
            if (branchPts < reqPts)
            {
                panelNotices[player.userID] = Msg(player, "NoticeTierLocked", reqPts);
                return;
            }

            int nextRank = curRank + 1;
            prof.Ranks[skillId] = nextRank;
            if (skillId == SkAcePilot && curRank == 0)
            {
                prof.DisableAcePilot = false;
            }
            dirty = true;

            if (skillId == SkAcePilot) SyncMountedPilotBoost(player);
            else if (skillId == SkExtMag) SyncPlayerInventoryMagazines(player);

            CatExperience?.Call("NotifySkillPointsChanged", player.userID);
            panelNotices[player.userID] = Msg(player, "NoticeUpgraded", Msg(player, "Name." + skillId), nextRank);
        }

        private void TryRespec(BasePlayer player, string branchOrAll)
        {
            if (player == null || !player.IsConnected) return;
            PlayerSkillProfile prof = GetOrCreateProfile(player.userID, player.displayName);

            bool isAll = string.IsNullOrEmpty(branchOrAll) || branchOrAll == "all";
            int refundPts = isAll ? GetSpentPoints(prof) : GetBranchSpentPoints(prof, branchOrAll);
            if (refundPts <= 0)
            {
                panelNotices[player.userID] = Msg(player, "NoticeNothingToRespec");
                return;
            }

            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (settings.RespecCooldownSeconds > 0 && prof.LastRespecUnix > 0)
            {
                long elapsed = nowUnix - prof.LastRespecUnix;
                if (elapsed < settings.RespecCooldownSeconds)
                {
                    panelNotices[player.userID] = Msg(player, "NoticeRespecCd", settings.RespecCooldownSeconds - elapsed);
                    return;
                }
            }

            double cost = Math.Round(refundPts * settings.RespecCoinsPerPoint, 2, MidpointRounding.AwayFromZero);
            if (cost > 0.0)
            {
                if (Economics == null || !Economics.IsLoaded)
                {
                    panelNotices[player.userID] = Msg(player, "NoticeEconDown");
                    return;
                }

                double balance = QueryCoinBalance(player.userID);
                if (balance + 1e-6 < cost)
                {
                    panelNotices[player.userID] = Msg(player, "NoticeNoCoins", CoinText(player, cost), BalanceText(balance));
                    return;
                }

                bool ok = Economics.Call("Withdraw", player.userID.ToString(CultureInfo.InvariantCulture), cost) is bool w && w;
                if (!ok)
                {
                    panelNotices[player.userID] = Msg(player, "NoticeNoCoins", CoinText(player, cost), BalanceText(balance));
                    return;
                }
            }

            if (isAll)
            {
                prof.Ranks.Clear();
            }
            else if (skillsByBranch.TryGetValue(branchOrAll, out List<SkillDescriptor> branchList))
            {
                for (int i = 0; i < branchList.Count; i++)
                {
                    prof.Ranks.Remove(branchList[i].Id);
                }
            }

            prof.LastRespecUnix = nowUnix;
            dirty = true;
            SaveStore(false);

            SyncMountedPilotBoost(player);
            SyncPlayerInventoryMagazines(player);
            CatExperience?.Call("NotifySkillPointsChanged", player.userID);

            panelNotices[player.userID] = Msg(player, "NoticeRespecDone", refundPts, CoinText(player, cost));
        }

        private double QueryCoinBalance(ulong userId)
        {
            if (Economics == null || !Economics.IsLoaded) return 0.0;
            object raw = Economics.Call("Balance", userId.ToString(CultureInfo.InvariantCulture));
            return raw != null ? Convert.ToDouble(raw, CultureInfo.InvariantCulture) : 0.0;
        }

        #endregion

        #region Branch 1: Ministry of Plenty (Gather, Harvest, Craft, Ore Regen, Salvage)

        private void OnGrowableGathered(GrowableEntity plant, Item item, BasePlayer player)
        {
            if (!ready || !settings.Enabled || item?.info == null || item.amount <= 0 || player == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            float bonusPct = GetPrimaryValue(player.userID, SkHarvest);
            if (bonusPct <= 0f) return;

            string shortname = item.info.shortname;
            if (shortname.StartsWith("clone.", StringComparison.OrdinalIgnoreCase) ||
                shortname.StartsWith("seed.", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            int extra = RollFractionalBonus(item.amount, bonusPct);
            if (extra <= 0) return;

            int maxStack = Math.Max(1, item.MaxStackable());
            if (item.amount + extra <= maxStack)
            {
                item.amount += extra;
            }
            else
            {
                int addHere = Math.Max(0, maxStack - item.amount);
                item.amount += addHere;
                int overflow = extra - addHere;
                if (overflow > 0)
                {
                    Item extraItem = ItemManager.Create(item.info, overflow, item.skin);
                    if (extraItem != null)
                    {
                        if (item.hasCondition) extraItem.conditionNormalized = item.conditionNormalized;
                        GiveItemWithBackpack(player, extraItem, BaseEntity.GiveItemReason.ResourceHarvested);
                    }
                }
            }
        }

        private void OnItemCraft(ItemCraftTask task, BasePlayer player, Item item)
        {
            if (!ready || !settings.Enabled || task == null || player == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            if (GetSkillRank(player.userID, SkFastCraft) <= 0) return;

            activeCrafters.Add(player.userID);
            if (craftTimer == null)
            {
                craftTimer = timer.Every(0.15f, TickActiveCrafters);
            }
        }

        private void TickActiveCrafters()
        {
            if (!ready || activeCrafters.Count == 0)
            {
                craftTimer?.Destroy();
                craftTimer = null;
                acceleratedCraftKey.Clear();
                return;
            }

            float now = Time.realtimeSinceStartup;
            idBuffer.Clear();
            foreach (ulong uid in activeCrafters) idBuffer.Add(uid);

            for (int i = 0; i < idBuffer.Count; i++)
            {
                ulong uid = idBuffer[i];
                BasePlayer player = BasePlayer.FindByID(uid);
                ItemCraftTask head = player?.inventory?.crafting?.queue?.First?.Value;
                if (player == null || !player.IsConnected || head == null)
                {
                    activeCrafters.Remove(uid);
                    acceleratedCraftKey.Remove(uid);
                    continue;
                }

                float reduction = Mathf.Clamp(GetPrimaryValue(uid, SkFastCraft), 0f, 0.90f);
                if (reduction <= 0f)
                {
                    activeCrafters.Remove(uid);
                    acceleratedCraftKey.Remove(uid);
                    continue;
                }

                if (head.endTime <= now) continue;

                long unitKey = ((long)head.taskUID << 20) | (uint)Math.Max(0, head.numCrafted);
                if (acceleratedCraftKey.TryGetValue(uid, out long lastKey) && lastKey == unitKey)
                {
                    continue;
                }

                acceleratedCraftKey[uid] = unitKey;
                float remaining = head.endTime - now;
                float scaled = Mathf.Max(0.20f, remaining * (1f - reduction));
                if (scaled < remaining)
                {
                    head.endTime = now + scaled;
                    player.Command("note.craft_start", head.taskUID, scaled, head.amount);
                }
            }
        }

        private void OnDispenserBonus(ResourceDispenser dispenser, BasePlayer player, Item item)
        {
            if (!ready || !settings.Enabled || dispenser == null || player == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            BaseEntity baseEnt = dispenser.GetBaseEntity();
            if (baseEnt is OreResourceEntity ore)
            {
                TryRollOreRegeneration(ore, player);
            }
        }

        private void TryRollOreRegeneration(OreResourceEntity ore, BasePlayer player)
        {
            if (ore == null || ore.net == null || ore.OwnerID != 0 || !ore.useHotspotMinigame) return;

            ulong netId = ore.net.ID.Value;
            if (settledOreRegenRolls.Count > 16384) settledOreRegenRolls.Clear();
            if (!settledOreRegenRolls.Add(netId)) return;

            regeneratedOreGen.TryGetValue(netId, out int currentGen);
            regeneratedOreGen.Remove(netId);
            if (currentGen >= settings.MaxOreRegenChain) return;

            float chance = GetPrimaryValue(player.userID, SkOreRegen);
            if (chance <= 0f || UnityEngine.Random.value >= chance) return;

            string prefab = ore.PrefabName;
            Vector3 pos = ore.transform.position;
            Quaternion rot = ore.transform.rotation;
            int nextGen = currentGen + 1;
            ulong pid = player.userID;

            timer.Once(0.35f, () =>
            {
                if (!ready || string.IsNullOrEmpty(prefab)) return;
                OreResourceEntity fresh = GameManager.server.CreateEntity(prefab, pos, rot) as OreResourceEntity;
                if (fresh == null) return;
                fresh.Spawn();
                if (fresh.net != null)
                {
                    regeneratedOreGen[fresh.net.ID.Value] = nextGen;
                }

                BasePlayer online = BasePlayer.FindByID(pid);
                if (online != null && online.IsConnected)
                {
                    SendReply(online, Msg(online, "OreRegen", nextGen, settings.MaxOreRegenChain));
                }
            });
        }

        private void OnRecyclerToggle(Recycler recycler, BasePlayer player)
        {
            if (!ready || recycler?.net == null || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            recyclerOperators[recycler.net.ID.Value] = player.userID;
        }

        private void OnItemRecycle(Item item, Recycler recycler)
        {
            if (!ready || !settings.Enabled || item?.info?.Blueprint == null || recycler?.net == null) return;
            if (settings.ExcludedCustomSkinMin > 0 && item.skin >= settings.ExcludedCustomSkinMin) return;

            ulong operatorId = 0UL;
            if (!recyclerOperators.TryGetValue(recycler.net.ID.Value, out operatorId) || !operatorId.IsSteamId())
            {
                if (recycler.LastLootedByPlayer != null && recycler.LastLootedByPlayer.userID.IsSteamId())
                {
                    operatorId = recycler.LastLootedByPlayer.userID;
                }
            }
            if (!operatorId.IsSteamId()) return;

            float bonusPct = GetPrimaryValue(operatorId, SkRecycler);
            if (bonusPct <= 0f) return;

            recycler.GetRecyclerStats(out float eff, out _);
            if (item.hasCondition)
            {
                eff = Mathf.Clamp01(eff * Mathf.Clamp(item.conditionNormalized * item.maxConditionNormalized, 0.1f, 1f));
            }

            int units = item.amount > 1
                ? Mathf.CeilToInt(Mathf.Min(item.amount, item.MaxStackable() * 0.1f))
                : 1;

            ItemBlueprint bp = item.info.Blueprint;
            var bonusGrants = new List<KeyValuePair<ItemDefinition, int>>();

            if (bp.scrapFromRecycle > 0)
            {
                float vanillaScrap = bp.scrapFromRecycle * units;
                if (item.MaxStackable() == 1 && item.hasCondition) vanillaScrap *= item.conditionNormalized;
                vanillaScrap *= (eff / 0.5f);
                int extraScrap = RollFractionalBonus(vanillaScrap, bonusPct);
                if (extraScrap > 0)
                {
                    ItemDefinition scrapDef = ItemManager.FindItemDefinition("scrap");
                    if (scrapDef != null) bonusGrants.Add(new KeyValuePair<ItemDefinition, int>(scrapDef, extraScrap));
                }
            }

            List<ItemAmount> ingredients = bp.GetIngredients();
            if (ingredients != null)
            {
                for (int i = 0; i < ingredients.Count; i++)
                {
                    ItemAmount ing = ingredients[i];
                    if (ing?.itemDef == null || ing.itemDef.category != ItemCategory.Component) continue;
                    float vanillaComp = (ing.amount / Math.Max(1f, bp.amountToCreate)) * eff * units;
                    int extraComp = RollFractionalBonus(vanillaComp, bonusPct);
                    if (extraComp > 0)
                    {
                        bonusGrants.Add(new KeyValuePair<ItemDefinition, int>(ing.itemDef, extraComp));
                    }
                }
            }

            if (bonusGrants.Count == 0) return;

            int amountBefore = item.amount;
            ItemContainer parentBefore = item.parent;
            if (parentBefore == null || amountBefore <= 0) return;

            NextTick(() =>
            {
                if (!ready || recycler == null || recycler.IsDestroyed) return;
                if (item != null && item.parent != null && item.amount >= amountBefore) return;
                for (int i = 0; i < bonusGrants.Count; i++)
                {
                    Item bonusItem = ItemManager.Create(bonusGrants[i].Key, bonusGrants[i].Value);
                    if (bonusItem == null) continue;
                    if (!recycler.MoveItemToOutput(bonusItem))
                    {
                        bonusItem.Drop(recycler.GetDropPosition(), recycler.GetDropVelocity());
                    }
                }
            });
        }

        private readonly struct RepairCostSnapshot
        {
            public readonly int ItemId;
            public readonly int AmountBefore;
            public readonly int MaxAllowedCost;

            public RepairCostSnapshot(int itemId, int amountBefore, int maxAllowedCost)
            {
                ItemId = itemId;
                AmountBefore = amountBefore;
                MaxAllowedCost = maxAllowedCost;
            }
        }

        private void OnItemRepair(BasePlayer player, Item item)
        {
            if (!ready || !settings.Enabled || player?.inventory == null || player.IsNpc || !player.userID.IsSteamId() || item?.info == null)
            {
                return;
            }

            float condBefore = item.condition;
            float maxCondBefore = item.maxCondition;
            if (maxCondBefore <= 0f || condBefore >= maxCondBefore) return;

            ItemBlueprint bp = ItemManager.FindBlueprint(item.info) ?? item.info.Blueprint;
            if (bp == null) return;

            float savePct = GetSecondaryValue(player.userID, SkRecycler);
            if (savePct <= 0f) return;

            float costFrac = RepairBench.RepairCostFraction(item);
            if (costFrac <= 0f) return;

            var costList = Pool.Get<List<ItemAmount>>();
            RepairBench.GetRepairCostList(bp, costList);
            var maxByItem = new Dictionary<int, int>();
            for (int i = 0; i < costList.Count; i++)
            {
                ItemAmount ia = costList[i];
                if (ia?.itemDef == null || ia.itemDef.category == ItemCategory.Component || ia.amount <= 0f) continue;
                int maxIngredientCost = Mathf.Max(1, Mathf.CeilToInt(ia.amount * costFrac));
                maxByItem.TryGetValue(ia.itemDef.itemid, out int existingMax);
                maxByItem[ia.itemDef.itemid] = existingMax + maxIngredientCost;
            }
            Pool.FreeUnmanaged(ref costList);

            if (maxByItem.Count == 0) return;
            var snapshots = new List<RepairCostSnapshot>(maxByItem.Count);
            foreach (KeyValuePair<int, int> kv in maxByItem)
            {
                snapshots.Add(new RepairCostSnapshot(kv.Key, player.inventory.GetAmount(kv.Key), kv.Value));
            }

            NextTick(() =>
            {
                if (!ready || player?.inventory == null || !player.IsConnected || item == null || item.condition <= condBefore)
                {
                    return;
                }
                RefundSavedMaterials(player, snapshots, savePct);
            });
        }

        private void OnStructureRepair(BaseCombatEntity entity, BasePlayer player)
        {
            if (!ready || !settings.Enabled || entity == null || player?.inventory == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            float savePct = GetSecondaryValue(player.userID, SkRecycler);
            if (savePct <= 0f) return;

            float maxHp = entity.MaxHealth();
            float hpBefore = entity.Health();
            if (maxHp <= 0f || hpBefore >= maxHp) return;

            float missingFraction = Mathf.Clamp01((maxHp - hpBefore) / maxHp);
            List<ItemAmount> maxCosts = entity.RepairCost(missingFraction);
            if (maxCosts == null || maxCosts.Count == 0) return;

            var maxByItem = new Dictionary<int, float>();
            for (int i = 0; i < maxCosts.Count; i++)
            {
                ItemAmount ia = maxCosts[i];
                if (ia == null || ia.amount <= 0f) continue;
                maxByItem.TryGetValue(ia.itemid, out float prevAmt);
                maxByItem[ia.itemid] = prevAmt + ia.amount;
            }
            if (maxByItem.Count == 0) return;

            var snapshots = new List<RepairCostSnapshot>(maxByItem.Count);
            foreach (KeyValuePair<int, float> kv in maxByItem)
            {
                int expectedMax = Mathf.Max(1, Mathf.CeilToInt(kv.Value));
                snapshots.Add(new RepairCostSnapshot(kv.Key, player.inventory.GetAmount(kv.Key), expectedMax));
            }

            NextTick(() =>
            {
                if (!ready || player?.inventory == null || !player.IsConnected || entity == null || entity.IsDestroyed || entity.Health() <= hpBefore)
                {
                    return;
                }
                RefundSavedMaterials(player, snapshots, savePct);
            });
        }

        private static void RefundSavedMaterials(BasePlayer player, List<RepairCostSnapshot> snapshots, float savePct)
        {
            for (int i = 0; i < snapshots.Count; i++)
            {
                RepairCostSnapshot snap = snapshots[i];
                int after = player.inventory.GetAmount(snap.ItemId);
                int consumed = Mathf.Min(snap.AmountBefore - after, snap.MaxAllowedCost);
                if (consumed <= 0) continue;

                int refund = Math.Min(consumed, RollFractionalBonus(consumed, savePct));
                if (refund > 0)
                {
                    Item refundItem = ItemManager.CreateByItemID(snap.ItemId, refund);
                    if (refundItem != null)
                    {
                        GiveItemWithBackpack(player, refundItem, BaseEntity.GiveItemReason.PickedUp);
                    }
                }
            }
        }

        #endregion

        #region Branch 2 & 3 Combat, Damage, Magazines, Ammo, Barrels, Metabolism, Durability & Flight

        private void OnEntityTakeDamage(ResourceEntity entity, HitInfo info)
        {
            if (!ready || !settings.Enabled || entity == null || info == null) return;

            if (entity is TreeEntity tree)
            {
                HandleTreeAttack(tree, info);
            }
            else if (entity is OreResourceEntity ore)
            {
                HandleOreAttack(ore, info);
            }
        }

        private void OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (!ready || !settings.Enabled || entity == null || info == null) return;

            // A. Roadside Barrel Offense
            if (entity is LootContainer barrel && barrel.OwnerID == 0 && barrelPrefabs.Contains(barrel.ShortPrefabName))
            {
                HandleBarrelAttack(barrel, info);
                return;
            }

            // B. Player Defense (Cat Step Fall Reduction + Thick Skin PVE Reduction)
            if (entity is BasePlayer victim && !victim.IsNpc && victim.userID.IsSteamId())
            {
                HandlePlayerDefense(victim, info);
                return;
            }

            // C. Player Offense vs Hostile NPCs & Wild Animals (Purge Mastery + Vital Lock)
            BasePlayer attacker = info.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId()) return;
            if (info.Initiator is AutoTurret || info.Initiator is GunTrap || info.Initiator is FlameTurret || info.Initiator is BaseVehicle)
            {
                return;
            }

            if (!IsEligiblePveCombatTarget(entity)) return;

            float baseBonus = GetPrimaryValue(attacker.userID, SkHunter);
            float headBonus = info.isHeadshot ? GetPrimaryValue(attacker.userID, SkHeadshot) : 0f;
            float totalBonus = baseBonus + headBonus;
            if (totalBonus > 0.001f)
            {
                info.damageTypes.ScaleAll(1f + totalBonus);
            }
        }

        private void HandleTreeAttack(TreeEntity tree, HitInfo info)
        {
            if (!info.CanGather || info.DidGather || tree.OwnerID != 0 || tree.Health() <= 0f) return;
            BasePlayer attacker = info.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId()) return;

            // 1. Weakpoint Magnet (auto-hit X marker)
            float hotspotChance = GetPrimaryValue(attacker.userID, SkHotspot);
            if (hotspotChance > 0f && (hotspotChance >= 1f || UnityEngine.Random.value < hotspotChance))
            {
                BaseEntity marker = tree.GetBonusGame();
                if (marker != null && !marker.IsDestroyed)
                {
                    info.HitPositionWorld = marker.transform.position;
                }
            }

            // 2. Lumberjack Crit (instant fell + collect remaining wood)
            float critChance = GetPrimaryValue(attacker.userID, SkLumberCrit);
            if (critChance > 0f && UnityEngine.Random.value < critChance)
            {
                float curTotal = info.damageTypes.Total();
                if (curTotal > 0.01f)
                {
                    float targetDmg = tree.Health() + 15f;
                    if (curTotal < targetDmg)
                    {
                        info.damageTypes.ScaleAll(targetDmg / curTotal);
                    }
                    if (info.gatherScale < 1.5f) info.gatherScale = 1.5f;
                }
            }
        }

        private void HandleOreAttack(OreResourceEntity ore, HitInfo info)
        {
            if (!info.CanGather || info.DidGather || ore.OwnerID != 0 || !ore.useHotspotMinigame) return;
            BasePlayer attacker = info.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId()) return;

            float hotspotChance = GetPrimaryValue(attacker.userID, SkHotspot);
            if (hotspotChance > 0f && (hotspotChance >= 1f || UnityEngine.Random.value < hotspotChance))
            {
                OreHotSpot spot = ore.GetHotSpot();
                if (spot != null && !spot.IsDestroyed)
                {
                    info.HitPositionWorld = spot.transform.position;
                }
            }
        }

        private void HandleBarrelAttack(LootContainer barrel, HitInfo info)
        {
            BasePlayer attacker = info.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId()) return;

            int rank = GetSkillRank(attacker.userID, SkBarrelSmash);
            if (rank <= 0) return;

            float curTotal = info.damageTypes.Total();
            if (curTotal <= 0.01f) return;

            SkillDescriptor desc = skillsById[SkBarrelSmash];
            if (rank >= desc.MaxRank)
            {
                float lethal = barrel.Health() + 15f;
                if (curTotal < lethal)
                {
                    info.damageTypes.ScaleAll(lethal / curTotal);
                }
            }
            else
            {
                float bonus = GetPrimaryValue(attacker.userID, SkBarrelSmash);
                if (bonus > 0f)
                {
                    info.damageTypes.ScaleAll(1f + bonus);
                }
            }
        }

        private void HandlePlayerDefense(BasePlayer victim, HitInfo info)
        {
            if (info.damageTypes == null) return;

            // 1. Cat Paw Agility (Fall damage reduction)
            if (info.damageTypes.Has(DamageType.Fall))
            {
                float fallRed = Mathf.Clamp(GetPrimaryValue(victim.userID, SkCatStep), 0f, 0.95f);
                if (fallRed > 0f)
                {
                    info.damageTypes.Scale(DamageType.Fall, 1f - fallRed);
                }
            }

            // 2. Thick Hide (PVE combat & explosion damage reduction)
            float thickRed = Mathf.Clamp(GetPrimaryValue(victim.userID, SkThickSkin), 0f, 0.75f);
            if (thickRed <= 0f) return;

            DamageType maj = info.damageTypes.GetMajorityDamageType();
            if (maj == DamageType.Suicide || maj == DamageType.Fall || maj == DamageType.Drowned ||
                maj == DamageType.Hunger || maj == DamageType.Thirst || maj == DamageType.Cold ||
                maj == DamageType.ColdExposure || maj == DamageType.Heat || maj == DamageType.Radiation ||
                maj == DamageType.RadiationExposure || maj == DamageType.Bleeding)
            {
                return;
            }

            // Never reduce ZaoPills prescription respawn lethal hit (Sodium Nitrite / Broken Glass)
            if (ZaoPills != null && ZaoPills.IsLoaded && info.damageTypes.Total() >= victim.Health())
            {
                if (ZaoPills.Call("GetZaoRespawnDeathDrugId", victim, info) is string drug && !string.IsNullOrEmpty(drug))
                {
                    return;
                }
            }

            BasePlayer attackerPlayer = info.InitiatorPlayer;
            if (attackerPlayer != null && !attackerPlayer.IsNpc && attackerPlayer.userID.IsSteamId() && attackerPlayer.userID != victim.userID)
            {
                return;
            }

            info.damageTypes.ScaleAll(1f - thickRed);
        }

        private void OnEntityDeath(ResourceEntity entity, HitInfo info)
        {
            if (!ready || !settings.Enabled || !(entity is OreResourceEntity ore)) return;

            BasePlayer miner = info?.InitiatorPlayer;
            if (miner != null && !miner.IsNpc && miner.userID.IsSteamId())
            {
                TryRollOreRegeneration(ore, miner);
            }
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (!ready || !settings.Enabled || entity == null) return;

            // 1. Roadside Barrel Auto-Loot (Lv.5 One-Hit Barrel) & Cat Paw Scavenger
            if (entity is LootContainer barrel && barrel.OwnerID == 0 && barrelPrefabs.Contains(barrel.ShortPrefabName))
            {
                BasePlayer smasher = info?.InitiatorPlayer;
                if (smasher != null && !smasher.IsNpc && smasher.userID.IsSteamId() && smasher.IsConnected && !IsEventOwnedEntity(barrel))
                {
                    int smashRank = GetSkillRank(smasher.userID, SkBarrelSmash);
                    if (smashRank >= skillsById[SkBarrelSmash].MaxRank)
                    {
                        AutoLootWhitelistedBarrelItems(barrel, smasher);
                    }
                    TryRollScavengerBonus(smasher);
                }
                return;
            }

            // 3. Bloodthirst Sustain on Hostile NPC / Wild Animal Kill
            if (!IsEligiblePveCombatTarget(entity)) return;

            BasePlayer killer = info?.InitiatorPlayer;
            if (killer == null || killer.IsNpc || !killer.userID.IsSteamId() || !killer.IsConnected || killer.IsDead()) return;
            if (info.Initiator is AutoTurret || info.Initiator is GunTrap || info.Initiator is FlameTurret || info.Initiator is BaseVehicle)
            {
                return;
            }

            float heal = GetPrimaryValue(killer.userID, SkBloodthirst);
            if (heal <= 0f) return;

            double now = Time.realtimeSinceStartupAsDouble;
            if (lastBloodthirstAt.TryGetValue(killer.userID, out double last) && now - last < settings.BloodthirstCooldownSeconds)
            {
                return;
            }
            lastBloodthirstAt[killer.userID] = now;

            killer.Heal(heal);
            if (killer.metabolism != null)
            {
                if (settings.BloodthirstCalories > 0f) killer.metabolism.calories.Add(settings.BloodthirstCalories);
                if (settings.BloodthirstHydration > 0f) killer.metabolism.hydration.Add(settings.BloodthirstHydration);
            }
        }

        private void AutoLootWhitelistedBarrelItems(LootContainer barrel, BasePlayer player)
        {
            ItemContainer inv = barrel?.inventory;
            if (inv?.itemList == null || inv.itemList.Count == 0 || player?.inventory == null) return;

            for (int i = inv.itemList.Count - 1; i >= 0; i--)
            {
                Item item = inv.itemList[i];
                if (item?.info == null || item.amount <= 0) continue;
                if (!IsBarrelItemWhitelisted(item)) continue;

                int itemId = item.info.itemid;
                string itemName = item.name ?? string.Empty;
                if (item.skin != 0 && ZaoPills?.IsLoaded == true)
                {
                    itemName = ZaoPills.Call("GetShopDisplayName", item.info.shortname,
                        item.skin, player.UserIDString) as string ?? itemName;
                }
                int originalAmt = item.amount;
                item.SetItemOwnership(player, ItemOwnershipPhrases.LootedPhrase);

                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                bool moved = item.MoveToContainer(player.inventory.containerMain) ||
                             item.MoveToContainer(player.inventory.containerBelt) ||
                             (wearBackpack != null && item.MoveToContainer(wearBackpack));

                int remainingInBarrel = (item.parent == inv && !item.IsRemoved()) ? item.amount : 0;
                int pickedUp = originalAmt - remainingInBarrel;
                if (moved || pickedUp > 0)
                {
                    player.Command("note.inv", itemId, Math.Max(1, pickedUp), itemName, (int)BaseEntity.GiveItemReason.PickedUp);
                }
            }
        }

        private bool IsBarrelItemWhitelisted(Item item)
        {
            if (item.skin == 0UL)
            {
                return autoLootShortnames.Contains(item.info.shortname);
            }
            return settings.AutoLootZaoRoadsideDrugs && autoLootZaoSkins.Contains(item.skin);
        }

        private void OnLootSpawn(LootContainer container)
        {
            if (!ready || container?.net == null || store == null) return;
            if (store.ScavengedCrates.Remove(container.net.ID.Value))
            {
                dirty = true;
            }
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (!ready || !settings.Enabled || player == null || player.IsNpc || !player.userID.IsSteamId()) return;

            LootContainer crate = entity as LootContainer;
            if (crate == null || crate.net == null || crate.OwnerID != 0 || !cratePrefabs.Contains(crate.ShortPrefabName)) return;
            if (crate is HackableLockedCrate hackable && !hackable.IsFullyHacked()) return;

            ulong netId = crate.net.ID.Value;
            if (store.ScavengedCrates.Contains(netId)) return;
            if (IsEventOwnedEntity(crate)) return;

            store.ScavengedCrates.Add(netId);
            dirty = true;
            TryRollScavengerBonus(player);
        }

        private void TryRollScavengerBonus(BasePlayer player)
        {
            float chance = GetPrimaryValue(player.userID, SkScavenger);
            if (chance <= 0f || UnityEngine.Random.value >= chance) return;

            bool grantCoins = Economics != null && Economics.IsLoaded && UnityEngine.Random.value < settings.ScavengerCoinChanceWeight;
            if (grantCoins)
            {
                int coins = UnityEngine.Random.Range(settings.ScavengerCoinsMin, settings.ScavengerCoinsMax + 1);
                if (Economics.Call("Deposit", player.userID.ToString(CultureInfo.InvariantCulture), (double)coins) is bool ok && ok)
                {
                    SendReply(player, Msg(player, "ScavengerCoins", coins));
                    return;
                }
            }

            int scrapAmt = UnityEngine.Random.Range(settings.ScavengerScrapMin, settings.ScavengerScrapMax + 1);
            Item scrap = ItemManager.CreateByName("scrap", scrapAmt);
            if (scrap != null)
            {
                GiveItemWithBackpack(player, scrap, BaseEntity.GiveItemReason.PickedUp);
                SendReply(player, Msg(player, "ScavengerScrap", scrapAmt));
            }
        }

        private static void GiveItemWithBackpack(BasePlayer player, Item item, BaseEntity.GiveItemReason reason)
        {
            if (player?.inventory == null || item == null) return;
            int originalAmt = item.amount;
            int itemId = item.info?.itemid ?? 0;
            string itemName = item.name ?? string.Empty;

            bool stored = player.inventory.GiveItem(item);
            if (!stored && !item.IsRemoved() && item.amount > 0)
            {
                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                if (wearBackpack != null)
                {
                    stored = item.MoveToContainer(wearBackpack);
                }
            }

            int given = (stored || item.IsRemoved() || item.amount <= 0)
                ? originalAmt
                : Math.Max(0, originalAmt - item.amount);

            if (!stored && !item.IsRemoved() && item.amount > 0)
            {
                item.Drop(player.transform.position + Vector3.up * 0.25f, Vector3.up * 0.5f);
            }

            if (given > 0 && itemId != 0 && player.IsConnected)
            {
                player.Command("note.inv", itemId, given, itemName, (int)reason);
            }
        }

        // Extended Magazine & Ammo Sleight
        private void OnActiveItemChanged(BasePlayer player, Item oldItem, Item newItem)
        {
            if (!ready || !settings.Enabled || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            if (newItem?.GetHeldEntity() is BaseProjectile weapon)
            {
                ApplyMagazineCapacityForHolder(weapon, player);
            }
        }

        private void OnItemAddedToContainer(ItemContainer container, Item item)
        {
            if (!ready || !settings.Enabled || item?.info == null || container == null) return;

            if (container.parent?.info?.category == ItemCategory.Weapon)
            {
                HandleWeaponModChanged(container.parent, container);
                return;
            }

            BasePlayer owner = ResolveContainerPlayerOwner(container);
            if (item.info.category == ItemCategory.Weapon)
            {
                if (owner != null && !owner.IsNpc && owner.userID.IsSteamId())
                {
                    if (item.GetHeldEntity() is BaseProjectile weapon)
                    {
                        ApplyMagazineCapacityForHolder(weapon, owner);
                    }
                }
                else
                {
                    RestoreVanillaMagazineCapacity(item, null, container);
                }
                return;
            }

            if (owner == null && item.contents != null && item.contents.itemList.Count > 0)
            {
                RestoreWeaponsInContainer(item.contents, null, container);
            }
        }

        private void OnItemRemovedFromContainer(ItemContainer container, Item item)
        {
            if (!ready || !settings.Enabled || container?.parent?.info?.category != ItemCategory.Weapon) return;
            HandleWeaponModChanged(container.parent, container);
        }

        private void OnItemDropped(Item item, BaseEntity entity)
        {
            if (!ready || !settings.Enabled || item?.info == null) return;
            bool isWeapon = item.info.category == ItemCategory.Weapon;
            bool hasNestedItems = !isWeapon && item.contents != null && item.contents.itemList.Count > 0;
            if (!isWeapon && !hasNestedItems) return;

            ulong dropperId = (entity as DroppedItem)?.DroppedBy ?? 0UL;
            BasePlayer dropper = dropperId != 0UL ? BasePlayer.FindByID(dropperId) : null;
            Vector3 dropPos = entity != null ? entity.transform.position + Vector3.up * 0.25f : Vector3.zero;

            if (isWeapon)
            {
                RestoreVanillaMagazineCapacity(item, dropper, null, dropPos);
            }
            else
            {
                RestoreWeaponsInContainer(item.contents, dropper, null, dropPos);
            }
        }

        private void OnWeaponReload(BaseProjectile weapon, BasePlayer player)
        {
            if (!ready || !settings.Enabled || weapon == null || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            ApplyMagazineCapacityForHolder(weapon, player);
        }

        private object OnMagazineReload(BaseProjectile weapon, IAmmoContainer ammoSource, BasePlayer player)
        {
            if (ready && settings.Enabled && weapon != null && player != null && !player.IsNpc && player.userID.IsSteamId())
            {
                ApplyMagazineCapacityForHolder(weapon, player);
            }
            return null;
        }

        private void HandleWeaponModChanged(Item weaponItem, ItemContainer modContainer)
        {
            if (weaponItem == null) return;
            BaseProjectile weapon = weaponItem.GetHeldEntity() as BaseProjectile;
            if (weapon?.primaryMagazine == null || weapon is BaseLauncher) return;

            string shortname = weaponItem.info?.shortname ?? weapon.ShortPrefabName ?? string.Empty;
            if (extMagBlacklist.Contains(shortname)) return;

            BasePlayer owner = ResolveContainerPlayerOwner(modContainer);
            if (owner == null || owner.IsNpc || !owner.userID.IsSteamId()) return;
            if (GetPrimaryValue(owner.userID, SkExtMag) <= 0f) return;

            // Cancel native 0.1s DelayedModsChanged so swapping attachments does not wipe skill-expanded ammo.
            weapon.CancelInvoke(weapon.DelayedModsChanged);
            NextTick(() =>
            {
                if (!ready || !settings.Enabled || weapon == null || weapon.IsDestroyed) return;
                weapon.CancelInvoke(weapon.DelayedModsChanged);

                BasePlayer currentOwner = ResolveContainerPlayerOwner(weaponItem.parent);
                if (currentOwner != null && !currentOwner.IsNpc && currentOwner.userID.IsSteamId())
                {
                    ApplyMagazineCapacityForHolder(weapon, currentOwner);
                }
                else
                {
                    RestoreVanillaMagazineCapacity(weaponItem, owner, weaponItem.parent);
                }
            });
        }

        private static BasePlayer ResolveContainerPlayerOwner(ItemContainer container)
        {
            ItemContainer cur = container;
            int depth = 0;
            while (cur != null && depth++ < 4)
            {
                if (cur.playerOwner != null)
                {
                    return cur.playerOwner;
                }
                cur = cur.parent?.parent;
            }
            return null;
        }

        private static void CollectPlayerWeapons(BasePlayer player, List<Item> buffer)
        {
            if (player?.inventory == null) return;
            CollectContainerWeapons(player.inventory.containerBelt, buffer);
            CollectContainerWeapons(player.inventory.containerMain, buffer);
            ItemContainer wear = player.inventory.containerWear;
            if (wear?.itemList != null)
            {
                for (int i = 0; i < wear.itemList.Count; i++)
                {
                    Item worn = wear.itemList[i];
                    if (worn?.contents != null)
                    {
                        CollectContainerWeapons(worn.contents, buffer);
                    }
                }
            }
        }

        private static void CollectContainerWeapons(ItemContainer container, List<Item> buffer)
        {
            if (container?.itemList == null) return;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (item?.info != null && item.info.category == ItemCategory.Weapon)
                {
                    buffer.Add(item);
                }
            }
        }

        private void SyncPlayerInventoryMagazines(BasePlayer player)
        {
            if (player == null || player.IsNpc || !player.userID.IsSteamId() || player.inventory == null) return;
            List<Item> weapons = new List<Item>();
            CollectPlayerWeapons(player, weapons);
            for (int i = 0; i < weapons.Count; i++)
            {
                if (weapons[i]?.GetHeldEntity() is BaseProjectile weapon)
                {
                    ApplyMagazineCapacityForHolder(weapon, player);
                }
            }
        }

        private void RestorePlayerInventoryMagazines(BasePlayer player)
        {
            if (player == null || player.IsNpc || player.inventory == null) return;
            List<Item> weapons = new List<Item>();
            CollectPlayerWeapons(player, weapons);
            for (int i = 0; i < weapons.Count; i++)
            {
                RestoreVanillaMagazineCapacity(weapons[i], player);
            }
        }

        private void RestoreWeaponsInContainer(ItemContainer sourceContainer, BasePlayer fallbackOwner, ItemContainer targetContainer, Vector3 fallbackDropPos = default(Vector3))
        {
            if (sourceContainer?.itemList == null || sourceContainer.itemList.Count == 0) return;
            List<Item> weapons = new List<Item>();
            CollectContainerWeapons(sourceContainer, weapons);
            for (int i = 0; i < weapons.Count; i++)
            {
                RestoreVanillaMagazineCapacity(weapons[i], fallbackOwner, targetContainer, fallbackDropPos);
            }
        }

        private void ApplyMagazineCapacityForHolder(BaseProjectile weapon, BasePlayer player)
        {
            if (weapon?.primaryMagazine == null || weapon is BaseLauncher) return;
            Item ownerItem = weapon.GetItem();
            string shortname = ownerItem?.info?.shortname ?? weapon.ShortPrefabName ?? string.Empty;
            if (extMagBlacklist.Contains(shortname)) return;

            int nativeCap = ResolveNativeMagazineCapacity(ownerItem, weapon);
            if (nativeCap <= 1) return;

            float bonusPct = GetPrimaryValue(player.userID, SkExtMag);
            int targetCap = bonusPct > 0f
                ? Math.Max(nativeCap + 1, Mathf.RoundToInt(nativeCap * (1f + bonusPct)))
                : nativeCap;

            BaseProjectile.Magazine mag = weapon.primaryMagazine;
            bool changed = false;
            if (mag.contents > targetCap)
            {
                int excess = mag.contents - targetCap;
                mag.contents = targetCap;
                changed = true;
                RefundExcessMagazineAmmo(mag.ammoType, excess, player, null);
            }

            if (mag.capacity != targetCap)
            {
                mag.capacity = targetCap;
                changed = true;
            }

            if (changed)
            {
                weapon.SendNetworkUpdateImmediate();
            }
        }

        private void RestoreVanillaMagazineCapacity(Item item, BasePlayer fallbackOwner = null, ItemContainer targetContainer = null, Vector3 fallbackDropPos = default(Vector3))
        {
            if (item?.info == null || item.info.category != ItemCategory.Weapon) return;
            if (extMagBlacklist.Contains(item.info.shortname)) return;

            BaseProjectile weapon = item.GetHeldEntity() as BaseProjectile;
            if (weapon?.primaryMagazine == null || weapon is BaseLauncher) return;

            int baseCap = ResolveNativeMagazineCapacity(item, weapon);
            if (baseCap <= 1) return;

            BaseProjectile.Magazine mag = weapon.primaryMagazine;
            if (mag.capacity <= baseCap && mag.contents <= baseCap) return;

            if (mag.contents > baseCap)
            {
                int excess = mag.contents - baseCap;
                mag.contents = baseCap;
                BasePlayer refundTarget = fallbackOwner ?? ResolveContainerPlayerOwner(targetContainer) ?? item.GetOwnerPlayer();
                if (refundTarget == null && targetContainer?.entityOwner != null)
                {
                    BaseEntity containerEnt = targetContainer.entityOwner;
                    for (int i = 0; i < BasePlayer.activePlayerList.Count; i++)
                    {
                        BasePlayer candidate = BasePlayer.activePlayerList[i];
                        if (candidate != null && candidate.IsConnected && !candidate.IsDead() &&
                            ReferenceEquals(candidate.inventory?.loot?.entitySource, containerEnt))
                        {
                            refundTarget = candidate;
                            break;
                        }
                    }
                }
                RefundExcessMagazineAmmo(mag.ammoType, excess, refundTarget, targetContainer ?? item.parent, fallbackDropPos);
            }

            mag.capacity = baseCap;
            weapon.SendNetworkUpdateImmediate();
        }

        private static void RefundExcessMagazineAmmo(ItemDefinition ammoType, int excess, BasePlayer owner, ItemContainer fallbackContainer, Vector3 fallbackDropPos = default(Vector3))
        {
            if (ammoType == null || excess <= 0) return;

            int stackLimit = Math.Max(1, ammoType.stackable);
            int remaining = excess;
            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, stackLimit);
                remaining -= chunk;
                Item ammoItem = ItemManager.Create(ammoType, chunk);
                if (ammoItem == null) break;

                if (owner != null && owner.IsConnected && !owner.IsDead())
                {
                    GiveItemWithBackpack(owner, ammoItem, BaseEntity.GiveItemReason.PickedUp);
                }
                else if (fallbackContainer != null && ammoItem.MoveToContainer(fallbackContainer))
                {
                    continue;
                }
                else
                {
                    Vector3 dropPos = fallbackContainer?.entityOwner != null
                        ? fallbackContainer.entityOwner.transform.position + Vector3.up * 0.5f
                        : (owner != null ? owner.transform.position + Vector3.up * 0.25f : (fallbackDropPos != Vector3.zero ? fallbackDropPos : (fallbackContainer?.dropPosition ?? Vector3.zero)));
                    if (dropPos != Vector3.zero)
                    {
                        ammoItem.Drop(dropPos, Vector3.up * 0.5f);
                    }
                    else
                    {
                        ammoItem.Remove();
                    }
                }
            }
        }

        private int ResolveNativeMagazineCapacity(Item item, BaseProjectile weapon)
        {
            int builtIn = ResolveVanillaMagazineCapacity(item, weapon);
            if (builtIn <= 1 || weapon == null)
            {
                return builtIn;
            }

            float modMult = ProjectileWeaponMod.Mult(weapon, ProjectileWeaponMod.SelectMagCap, ProjectileWeaponMod.SelectScalar);
            if (modMult > 0f && !Mathf.Approximately(modMult, 1f))
            {
                return Math.Max(1, Mathf.CeilToInt(builtIn * modMult));
            }

            return builtIn;
        }

        private int ResolveVanillaMagazineCapacity(Item item, BaseProjectile weapon)
        {
            int itemId = item?.info?.itemid ?? 0;
            if (itemId != 0 && vanillaMagCaps.TryGetValue(itemId, out int cached))
            {
                return cached;
            }

            int cap = item?.info?.GetComponent<ItemModEntity>()?.entityPrefab?.Get()?.GetComponent<BaseProjectile>()?.primaryMagazine?.capacity ?? 0;
            if (cap <= 0 && weapon?.primaryMagazine != null)
            {
                cap = weapon.primaryMagazine.definition.builtInSize;
            }
            if (cap <= 0 && !string.IsNullOrEmpty(weapon?.PrefabName))
            {
                BaseProjectile prefabProj = GameManager.server.FindPrefab(weapon.PrefabName)?.GetComponent<BaseProjectile>();
                if (prefabProj?.primaryMagazine != null)
                {
                    cap = prefabProj.primaryMagazine.capacity;
                }
            }
            if (cap <= 0 && weapon?.primaryMagazine != null)
            {
                cap = weapon.primaryMagazine.capacity;
            }
            if (itemId != 0 && cap > 0)
            {
                vanillaMagCaps[itemId] = cap;
            }
            return cap;
        }

        private void OnWeaponFired(BaseProjectile weapon, BasePlayer player, ItemModProjectile mod, ProtoBuf.ProjectileShoot projectiles)
        {
            if (!ready || !settings.Enabled || weapon?.primaryMagazine == null || player == null || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            float chance = GetPrimaryValue(player.userID, SkAmmoMagic);
            if (chance <= 0f) return;

            string shortname = weapon.GetItem()?.info?.shortname ?? weapon.ShortPrefabName ?? string.Empty;
            if (ammoMagicBlacklist.Contains(shortname)) return;

            if (UnityEngine.Random.value < chance && weapon.primaryMagazine.contents < weapon.primaryMagazine.capacity)
            {
                weapon.ModifyAmmoCount(1);
                weapon.SendNetworkUpdateImmediate();
            }
        }

        // Iron Metabolism & Respawn HP
        private void OnRunPlayerMetabolism(PlayerMetabolism metabolism, BaseCombatEntity ownerEntity)
        {
            if (!ready || !settings.Enabled || metabolism == null || !(ownerEntity is BasePlayer player) || player.IsNpc || !player.userID.IsSteamId())
            {
                return;
            }

            float savePct = Mathf.Clamp(GetPrimaryValue(player.userID, SkIronGut), 0f, 0.85f);
            if (savePct <= 0f)
            {
                lastMetabolism.Remove(player.userID);
                return;
            }

            float curCal = metabolism.calories.value;
            float curHyd = metabolism.hydration.value;

            if (lastMetabolism.TryGetValue(player.userID, out Vector2 prev))
            {
                float calDrop = prev.x - curCal;
                if (calDrop > 0.001f && calDrop < 8f)
                {
                    curCal = Mathf.Min(metabolism.calories.max, curCal + calDrop * savePct);
                    metabolism.calories.value = curCal;
                }

                float hydDrop = prev.y - curHyd;
                if (hydDrop > 0.001f && hydDrop < 8f)
                {
                    curHyd = Mathf.Min(metabolism.hydration.max, curHyd + hydDrop * savePct);
                    metabolism.hydration.value = curHyd;
                }
            }

            lastMetabolism[player.userID] = new Vector2(curCal, curHyd);
        }

        private void OnPlayerRespawned(BasePlayer player)
        {
            if (!ready || !settings.Enabled || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            lastMetabolism.Remove(player.userID);

            float targetHp = GetSecondaryValue(player.userID, SkIronGut);
            if (targetHp <= 0f) return;

            NextTick(() =>
            {
                if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
                float clamped = Mathf.Min(targetHp, player.MaxHealth());
                if (player.health < clamped)
                {
                    player.health = clamped;
                    player.SendNetworkUpdate();
                }
            });
        }

        // Public Property Care (Durability Wear Reduction)
        private void OnLoseCondition(Item item, ref float amount)
        {
            if (!ready || !settings.Enabled || amount <= 0f || item?.info == null) return;
            if (settings.ExcludedCustomSkinMin > 0 && item.skin >= settings.ExcludedCustomSkinMin) return;

            ItemCategory cat = item.info.category;
            if (cat != ItemCategory.Weapon && cat != ItemCategory.Tool && cat != ItemCategory.Attire) return;

            BasePlayer owner = item.GetOwnerPlayer();
            if (owner == null || owner.IsNpc || !owner.userID.IsSteamId()) return;

            float reduction = Mathf.Clamp(GetPrimaryValue(owner.userID, SkCarefulGear), 0f, 0.80f);
            if (reduction > 0f)
            {
                amount *= (1f - reduction);
            }
        }

        // Ace Pilot (Minicopter / ScrapTransportHelicopter / AttackHelicopter Lift Thrust)
        private void OnEntityMounted(BaseMountable mountable, BasePlayer player)
        {
            if (!ready || !settings.Enabled || mountable == null || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            BaseHelicopter heli = mountable.VehicleParent() as BaseHelicopter;
            if (!IsSupportedPlayerHeli(heli) || heli.GetDriver() != player) return;

            ApplyPilotBoost(heli, player);
        }

        private void OnEntityDismounted(BaseMountable mountable, BasePlayer player)
        {
            if (mountable == null) return;
            BaseHelicopter heli = mountable.VehicleParent() as BaseHelicopter;
            if (heli?.net == null) return;

            ulong netId = heli.net.ID.Value;
            if (activePilotHelis.TryGetValue(netId, out ActivePilotBoost active))
            {
                if (player == null || active.PilotId == player.userID || heli.GetDriver() == null)
                {
                    RestorePilotHeli(netId, active);
                }
            }
        }

        private void SyncMountedPilotBoost(BasePlayer player)
        {
            if (player == null || !player.isMounted) return;
            BaseHelicopter heli = player.GetMountedVehicle() as BaseHelicopter;
            if (!IsSupportedPlayerHeli(heli) || heli.GetDriver() != player) return;

            if (heli.net != null && activePilotHelis.TryGetValue(heli.net.ID.Value, out ActivePilotBoost existing))
            {
                RestorePilotHeli(heli.net.ID.Value, existing);
            }
            ApplyPilotBoost(heli, player);
        }

        private void ApplyPilotBoost(BaseHelicopter heli, BasePlayer pilot)
        {
            if (heli?.net == null || heli.IsDestroyed || HeliThrustField == null || pilot == null) return;

            if (store.Profiles.TryGetValue(pilot.userID, out PlayerSkillProfile prof) && prof != null && prof.DisableAcePilot)
            {
                return;
            }

            float bonusPct = GetPrimaryValue(pilot.userID, SkAcePilot);
            if (bonusPct <= 0f) return;

            ulong netId = heli.net.ID.Value;
            float baseline;
            if (activePilotHelis.TryGetValue(netId, out ActivePilotBoost existing))
            {
                baseline = existing.BaselineThrust;
            }
            else
            {
                baseline = (float)HeliThrustField.GetValue(heli);
                if (baseline <= 0f || float.IsNaN(baseline) || float.IsInfinity(baseline)) return;
            }

            HeliThrustField.SetValue(heli, baseline * (1f + bonusPct));
            activePilotHelis[netId] = new ActivePilotBoost
            {
                Heli = heli,
                PilotId = pilot.userID,
                BaselineThrust = baseline
            };
        }

        private void RestorePilotHeli(ulong netId, ActivePilotBoost active)
        {
            activePilotHelis.Remove(netId);
            if (active?.Heli != null && !active.Heli.IsDestroyed && HeliThrustField != null && active.BaselineThrust > 0f)
            {
                HeliThrustField.SetValue(active.Heli, active.BaselineThrust);
            }
        }

        private void RestoreAllPilotHelicopters()
        {
            idBuffer.Clear();
            foreach (ulong id in activePilotHelis.Keys) idBuffer.Add(id);
            for (int i = 0; i < idBuffer.Count; i++)
            {
                ulong id = idBuffer[i];
                if (activePilotHelis.TryGetValue(id, out ActivePilotBoost active))
                {
                    RestorePilotHeli(id, active);
                }
            }
            activePilotHelis.Clear();
        }

        private static bool IsSupportedPlayerHeli(BaseHelicopter heli)
        {
            return heli is Minicopter || heli is ScrapTransportHelicopter || heli is AttackHelicopter;
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            regeneratedOreGen.Remove(id);
            recyclerOperators.Remove(id);
            activePilotHelis.Remove(id);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc) return;
            PlayerSkillProfile prof = GetOrCreateProfile(player.userID, player.displayName);
            SyncPlayerInventoryMagazines(player);
            if (prof.PendingWipeRespecNotice)
            {
                timer.Once(6f, () =>
                {
                    if (!ready || player == null || !player.IsConnected) return;
                    if (!prof.PendingWipeRespecNotice) return;
                    prof.PendingWipeRespecNotice = false;
                    dirty = true;
                    int avail = GetAvailableSkillPoints(player.userID);
                    if (avail > 0)
                    {
                        SendReply(player, Msg(player, "WipeRespec", avail));
                    }
                });
            }
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            openPanels.Remove(player.userID);
            panelNotices.Remove(player.userID);
            uiThrottle.Remove(player.userID);
            lastMetabolism.Remove(player.userID);
            activeCrafters.Remove(player.userID);
            acceleratedCraftKey.Remove(player.userID);
        }

        private static bool IsEligiblePveCombatTarget(BaseCombatEntity entity)
        {
            if (entity == null || entity.OwnerID != 0) return false;
            if (entity is BasePlayer bp && !bp.IsNpc) return false;
            if (entity is FarmableAnimal || entity is CritterAnimal || entity is SeagullGroup || entity is BirdFlock || entity is RidableHorse)
            {
                return false;
            }
            if (entity is LivestockAnimal livestock &&
                (livestock.HasOwner || livestock.Generation > 0 || livestock.StandsInAPen || livestock.HomeTc.IsSet || livestock.IsBeingPurchased))
            {
                return false;
            }
            return entity is BaseAnimalNPC || entity is BaseNPC2 || entity is ScientistNPC || entity is HumanNPC ||
                   entity is SimpleShark || (entity is BasePlayer npc && npc.IsNpc);
        }

        private bool IsEventOwnedEntity(BaseEntity entity)
        {
            if (EventCore == null || !EventCore.IsLoaded) return false;
            if (EventCore.Call("IsEventEntity", entity) is bool isEv && isEv) return true;
            if (EventCore.Call("IsLootProtected", entity) is bool isProt && isProt) return true;
            return false;
        }

        private static int RollFractionalBonus(float baseAmount, float bonusPct)
        {
            if (baseAmount <= 0f || bonusPct <= 0f) return 0;
            float expected = baseAmount * bonusPct;
            int whole = Mathf.FloorToInt(expected);
            float frac = expected - whole;
            if (frac > 1e-4f && UnityEngine.Random.value < frac)
            {
                whole++;
            }
            return whole;
        }

        #endregion

        #region Commands & CUI Skill Tree Panel

        private void CmdOpenSkillTree(BasePlayer player, string command, string[] args)
        {
            if (!ready || !settings.Enabled || player == null || !player.IsConnected) return;
            panelNotices.Remove(player.userID);
            RenderSkillPanel(player);
        }

        [ConsoleCommand(ConsoleActionCmd)]
        private void CmdUiAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || !settings.Enabled || player == null || !player.IsConnected) return;

            float now = Time.realtimeSinceStartup;
            if (uiThrottle.TryGetValue(player.userID, out float last) && now - last < 0.14f) return;
            uiThrottle[player.userID] = now;

            string action = arg.GetString(0, string.Empty);
            switch (action)
            {
                case "close":
                    openPanels.Remove(player.userID);
                    CuiHelper.DestroyUi(player, PanelName);
                    return;

                case "xp":
                    openPanels.Remove(player.userID);
                    CuiHelper.DestroyUi(player, PanelName);
                    if (CatExperience != null && CatExperience.IsLoaded)
                    {
                        CatExperience.Call("OpenExperiencePanel", player);
                    }
                    else
                    {
                        player.SendConsoleCommand("chat.say", "/xp");
                    }
                    return;

                case "tab":
                    string branch = arg.GetString(1, BranchPlenty);
                    if (skillsByBranch.ContainsKey(branch))
                    {
                        selectedTabs[player.userID] = branch;
                        panelNotices.Remove(player.userID);
                    }
                    RenderSkillPanel(player);
                    return;

                case "up":
                    string skId = arg.GetString(1, string.Empty);
                    TryUpgradeSkill(player, skId);
                    RenderSkillPanel(player);
                    return;

                case "pilot":
                    PlayerSkillProfile prof = GetOrCreateProfile(player.userID, player.displayName);
                    prof.DisableAcePilot = !prof.DisableAcePilot;
                    dirty = true;
                    SyncMountedPilotBoost(player);
                    RenderSkillPanel(player);
                    return;

                case "respec":
                    string scope = arg.GetString(1, "all");
                    TryRespec(player, scope);
                    RenderSkillPanel(player);
                    return;
            }
        }

        [ConsoleCommand("catskill.status")]
        private void CmdConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            arg.ReplyWith(
                $"enabled={settings.Enabled} profiles={store?.Profiles.Count ?? 0} skills={allSkills.Count} " +
                $"activeCrafters={activeCrafters.Count} activePilotHelis={activePilotHelis.Count} " +
                $"wipe={store?.WipeId} deps: CatExp={CatExperience?.IsLoaded == true} Econ={Economics?.IsLoaded == true} ZaoPills={ZaoPills?.IsLoaded == true}");
        }

        private void RenderSkillPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            CuiHelper.DestroyUi(player, PanelName);
            openPanels.Add(player.userID);

            PlayerSkillProfile prof = GetOrCreateProfile(player.userID, player.displayName);
            if (!selectedTabs.TryGetValue(player.userID, out string activeBranch) || !skillsByBranch.ContainsKey(activeBranch))
            {
                activeBranch = BranchPlenty;
                selectedTabs[player.userID] = activeBranch;
            }

            int level = QueryPlayerLevel(player.userID);
            int totalSp = QueryTotalSkillPoints(player.userID);
            int spentAll = GetSpentPoints(prof);
            int availSp = Math.Max(0, totalSp - spentAll);
            double balance = QueryCoinBalance(player.userID);

            int plentyPts = GetBranchSpentPoints(prof, BranchPlenty);
            int peacePts = GetBranchSpentPoints(prof, BranchPeace);
            int lovePts = GetBranchSpentPoints(prof, BranchLove);
            int activeBranchPts = activeBranch == BranchPlenty ? plentyPts : (activeBranch == BranchPeace ? peacePts : lovePts);

            double branchRespecCost = Math.Round(activeBranchPts * settings.RespecCoinsPerPoint, 2, MidpointRounding.AwayFromZero);
            double allRespecCost = Math.Round(spentAll * settings.RespecCoinsPerPoint, 2, MidpointRounding.AwayFromZero);

            var ui = new CuiElementContainer();

            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, "Overlay", PanelName);

            ui.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} close", Color = "0 0 0 0" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, PanelName);

            string frame = ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0.14 0.11", AnchorMax = "0.86 0.89" }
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
                RectTransform = { AnchorMin = "0.025 0.44", AnchorMax = "0.48 0.90" }
            }, header);

            ui.Add(new CuiLabel
            {
                Text =
                {
                    Text = Msg(player, "UiSubtitle", level, availSp, spentAll, totalSp, BalanceText(balance)),
                    FontSize = 11,
                    Align = TextAnchor.LowerLeft,
                    Color = availSp > 0 ? ColorGreenText : ColorMuted
                },
                RectTransform = { AnchorMin = "0.025 0.10", AnchorMax = "0.52 0.44" }
            }, header);

            ui.Add(new CuiButton
            {
                Button = { Command = activeBranchPts > 0 ? $"{ConsoleActionCmd} respec {activeBranch}" : string.Empty, Color = activeBranchPts > 0 ? ColorBtn : ColorBtnMuted },
                RectTransform = { AnchorMin = "0.51 0.22", AnchorMax = "0.64 0.78" },
                Text = { Text = Msg(player, "UiRespecBranch", CoinText(player, branchRespecCost)), FontSize = 10, Align = TextAnchor.MiddleCenter, Color = activeBranchPts > 0 ? ColorText : ColorMuted }
            }, header);

            ui.Add(new CuiButton
            {
                Button = { Command = spentAll > 0 ? $"{ConsoleActionCmd} respec all" : string.Empty, Color = spentAll > 0 ? ColorBtn : ColorBtnMuted },
                RectTransform = { AnchorMin = "0.65 0.22", AnchorMax = "0.77 0.78" },
                Text = { Text = Msg(player, "UiRespecAll", CoinText(player, allRespecCost)), FontSize = 10, Align = TextAnchor.MiddleCenter, Color = spentAll > 0 ? ColorText : ColorMuted }
            }, header);

            ui.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} xp", Color = ColorBlue },
                RectTransform = { AnchorMin = "0.78 0.22", AnchorMax = "0.90 0.78" },
                Text = { Text = Msg(player, "UiTabXp"), FontSize = 10, Align = TextAnchor.MiddleCenter, Color = ColorBlueText }
            }, header);

            ui.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} close", Color = ColorRed },
                RectTransform = { AnchorMin = "0.91 0.22", AnchorMax = "0.98 0.78" },
                Text = { Text = Msg(player, "UiClose"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = ColorTitle }
            }, header);

            // 3 Ministry Tabs
            AddBranchTab(ui, box, player, BranchPlenty, plentyPts, activeBranch == BranchPlenty, "0.025 0.80", "0.335 0.87", ColorGold, ColorGoldText);
            AddBranchTab(ui, box, player, BranchPeace, peacePts, activeBranch == BranchPeace, "0.345 0.80", "0.655 0.87", ColorOrange, ColorOrangeText);
            AddBranchTab(ui, box, player, BranchLove, lovePts, activeBranch == BranchLove, "0.665 0.80", "0.975 0.87", ColorPink, ColorPinkText);

            // 6 Skill Cards (3 rows x 2 columns: T1 row, T2 row, T3 row)
            List<SkillDescriptor> nodes = skillsByBranch[activeBranch];
            string accentText = activeBranch == BranchPlenty ? ColorGoldText : (activeBranch == BranchPeace ? ColorOrangeText : ColorPinkText);

            for (int i = 0; i < nodes.Count && i < 6; i++)
            {
                SkillDescriptor node = nodes[i];
                int row = i / 2;
                int col = i % 2;

                float x0 = col == 0 ? 0.025f : 0.508f;
                float x1 = col == 0 ? 0.492f : 0.975f;
                float yTop = 0.775f - row * 0.235f;
                float yBot = yTop - 0.215f;

                prof.Ranks.TryGetValue(node.Id, out int rank);
                rank = Math.Clamp(rank, 0, node.MaxRank);

                string card = ui.Add(new CuiPanel
                {
                    Image = { Color = ColorCard },
                    RectTransform = { AnchorMin = $"{x0:0.###} {yBot:0.###}", AnchorMax = $"{x1:0.###} {yTop:0.###}" }
                }, box);

                // Tier badge + Title + Rank pips
                ui.Add(new CuiPanel
                {
                    Image = { Color = ColorWell },
                    RectTransform = { AnchorMin = "0.03 0.68", AnchorMax = "0.13 0.90" }
                }, card);

                ui.Add(new CuiLabel
                {
                    Text = { Text = Msg(player, "UiTierBadge", node.Tier), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = accentText },
                    RectTransform = { AnchorMin = "0.03 0.68", AnchorMax = "0.13 0.90" }
                }, card);

                ui.Add(new CuiLabel
                {
                    Text = { Text = Msg(player, "Name." + node.Id), FontSize = 14, Align = TextAnchor.MiddleLeft, Color = ColorTitle },
                    RectTransform = { AnchorMin = "0.15 0.66", AnchorMax = "0.66 0.92" }
                }, card);

                ui.Add(new CuiLabel
                {
                    Text = { Text = BuildRankPips(rank, node.MaxRank), FontSize = 12, Align = TextAnchor.MiddleRight, Color = rank > 0 ? accentText : ColorMuted },
                    RectTransform = { AnchorMin = "0.66 0.66", AnchorMax = "0.97 0.92" }
                }, card);

                // Concise description
                ui.Add(new CuiLabel
                {
                    Text = { Text = Msg(player, "Desc." + node.Id), FontSize = 11, Align = TextAnchor.UpperLeft, Color = ColorText },
                    RectTransform = { AnchorMin = "0.03 0.34", AnchorMax = "0.97 0.64" }
                }, card);

                // Current / Next effect summary
                ui.Add(new CuiLabel
                {
                    Text = { Text = FormatSkillEffectLine(player, node, rank), FontSize = 11, Align = TextAnchor.MiddleLeft, Color = rank > 0 ? ColorGreenText : ColorMuted },
                    RectTransform = { AnchorMin = "0.03 0.08", AnchorMax = "0.56 0.32" }
                }, card);

                // Optional toggle for Ace Pilot
                if (node.Id == SkAcePilot && rank > 0)
                {
                    bool pilotOn = !prof.DisableAcePilot;
                    ui.Add(new CuiButton
                    {
                        Button = { Command = $"{ConsoleActionCmd} pilot", Color = pilotOn ? ColorBlue : ColorBtnMuted },
                        RectTransform = { AnchorMin = "0.55 0.08", AnchorMax = "0.73 0.34" },
                        Text = { Text = Msg(player, pilotOn ? "UiPilotOn" : "UiPilotOff"), FontSize = 10, Align = TextAnchor.MiddleCenter, Color = pilotOn ? ColorBlueText : ColorMuted }
                    }, card);
                }

                // Upgrade button
                int reqBranchPts = GetRequiredBranchPointsForTier(node.Tier);
                bool maxed = rank >= node.MaxRank;
                bool tierOk = activeBranchPts >= reqBranchPts;
                bool canUp = !maxed && tierOk && availSp > 0;

                string btnText = maxed
                    ? Msg(player, "UiMaxedBtn")
                    : (!tierOk
                        ? Msg(player, "UiNeedBranchPts", reqBranchPts)
                        : (availSp > 0 ? Msg(player, "UiUpgradeBtn") : Msg(player, "UiNoSpBtn")));

                ui.Add(new CuiButton
                {
                    Button = { Command = canUp ? $"{ConsoleActionCmd} up {node.Id}" : string.Empty, Color = canUp ? ColorGreen : ColorBtnMuted },
                    RectTransform = { AnchorMin = "0.75 0.08", AnchorMax = "0.97 0.34" },
                    Text = { Text = btnText, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = canUp ? ColorGreenText : ColorMuted }
                }, card);
            }

            // Footer notice / rules
            string footerText = panelNotices.TryGetValue(player.userID, out string notice) && !string.IsNullOrEmpty(notice)
                ? notice
                : Msg(player, "UiFooterHint",
                    settings.Tier2RequiredBranchPoints,
                    settings.Tier3RequiredBranchPoints,
                    CoinText(player, settings.RespecCoinsPerPoint));

            bool hasNotice = panelNotices.ContainsKey(player.userID);
            ui.Add(new CuiLabel
            {
                Text = { Text = footerText, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = hasNotice ? ColorGoldText : ColorMuted },
                RectTransform = { AnchorMin = "0.025 0.02", AnchorMax = "0.975 0.075" }
            }, box);

            CuiHelper.AddUi(player, ui);
        }

        private void AddBranchTab(
            CuiElementContainer ui, string parent, BasePlayer player, string branch, int pts,
            bool selected, string anchorMin, string anchorMax, string activeBg, string activeFg)
        {
            ui.Add(new CuiButton
            {
                Button = { Command = $"{ConsoleActionCmd} tab {branch}", Color = selected ? activeBg : ColorBtnMuted },
                RectTransform = { AnchorMin = anchorMin, AnchorMax = anchorMax },
                Text =
                {
                    Text = Msg(player, "UiBranch." + branch, pts),
                    FontSize = 12,
                    Align = TextAnchor.MiddleCenter,
                    Color = selected ? activeFg : ColorText
                }
            }, parent);
        }

        private static string BuildRankPips(int rank, int maxRank)
        {
            char[] buf = new char[maxRank * 2 - 1];
            for (int i = 0; i < maxRank; i++)
            {
                buf[i * 2] = i < rank ? '■' : '□';
                if (i < maxRank - 1) buf[i * 2 + 1] = ' ';
            }
            return $"{new string(buf)}  ({rank}/{maxRank})";
        }

        private string FormatSkillEffectLine(BasePlayer player, SkillDescriptor node, int rank)
        {
            int displayIdx = Math.Clamp(rank > 0 ? rank - 1 : 0, 0, node.PrimaryValues.Length - 1);
            float pVal = node.PrimaryValues[displayIdx];
            float sVal = node.SecondaryValues.Length > 0
                ? node.SecondaryValues[Math.Min(displayIdx, node.SecondaryValues.Length - 1)]
                : 0f;

            string prefix = rank == 0 ? (PlayerLanguage(player) == "ru" ? "Ур. 1: " : "Lv.1: ") : string.Empty;

            if (node.Id == SkBarrelSmash && rank >= node.MaxRank)
            {
                return Msg(player, "EffectMax.love_barrel_smash");
            }
            if (node.Id == SkBloodthirst)
            {
                return prefix + Msg(player, "Effect.peace_bloodthirst", Mathf.RoundToInt(pVal));
            }
            if (node.Id == SkIronGut)
            {
                return prefix + Msg(player, "Effect.love_iron_gut", Mathf.RoundToInt(pVal * 100f), Mathf.RoundToInt(sVal));
            }
            if (node.Id == SkRecycler || node.Id == SkScavenger)
            {
                return prefix + Msg(player, "Effect." + node.Id, Mathf.RoundToInt(pVal * 100f), Mathf.RoundToInt(sVal * 100f));
            }

            return prefix + Msg(player, "Effect." + node.Id, Mathf.RoundToInt(pVal * 100f));
        }

        #endregion
    }
}
