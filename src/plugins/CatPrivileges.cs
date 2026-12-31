using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Facepunch;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Cat Privileges", "OWALabuy", "1.0.1")]
    [Description("Cat Coin privilege shop (/vip) with single-wipe rental, permanent buyout, rocket launcher capacity, portable benches, instant craft, vehicle fuel exemption, building workbench, and non-growable home lighting.")]
    public class CatPrivileges : RustPlugin
    {
        #region Constants & Plugin References

        private const string PanelUi = "CatPrivileges.Panel";
        private const string RecyclerPrefab = "assets/bundled/prefabs/static/recycler_static.prefab";
        private const string RepairBenchPrefab = "assets/prefabs/deployable/repair bench/repairbench_deployed.prefab";

        // Privilege IDs
        private const string PrivRocket1 = "rocket_1";
        private const string PrivRocket2 = "rocket_2";
        private const string PrivRocket3 = "rocket_3";
        private const string PrivRocket4 = "rocket_4";
        private const string PrivPortableRecycler = "portable_recycler";
        private const string PrivInstantCraft = "instant_craft";
        private const string PrivPortableRepair = "portable_repair";
        private const string PrivVehicleNoFuel = "vehicle_no_fuel";
        private const string PrivBackpack2 = "backpack_2";
        private const string PrivBackpack3 = "backpack_3";
        private const string PrivHome1 = "home_vip_1";
        private const string PrivHome2 = "home_vip_2";
        private const string PrivBuildingWb = "building_wb";
        private const string PrivHomeLights = "home_lights";
        private const string PrivRemoverVip = "remover_vip";
        private const string PrivTitleDecent = "title_decent";
        private const string PrivTitleShareholder = "title_shareholder";
        private const string PrivTitlePatron = "title_patron";

        // Toggle keys
        private const string ToggleRocketBurst = "rocket_burst";
        private const string ToggleInstantCraft = "instant_craft";
        private const string ToggleBuildingWb = "building_wb";
        private const string ToggleAutoLights = "home_lights_auto";

        // Native Rust UI Palette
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
        private const string ColorLove = "0.300 0.165 0.205 1";
        private const string ColorLoveText = "0.827 0.525 0.608 1";
        private const string ColorBtn = "0.196 0.188 0.184 1";
        private const string ColorBtnMuted = "0.145 0.141 0.137 0.95";
        private const string ColorTitle = "0.922 0.859 0.698 1";
        private const string ColorText = "0.835 0.769 0.631 1";
        private const string ColorMuted = "0.659 0.600 0.518 1";
        private const string ColorNotice = "0.996 0.502 0.098 1";

        private static readonly string[] TabOrder = { "combat", "portable", "home", "titles" };
        private static readonly Regex ChatFormatRegex = new Regex(@"\[(?:\#[0-9A-Fa-f]{6}|\+\d+|/\+|/\#)\]|<[^>]*>", RegexOptions.Compiled);

        private static readonly MethodInfo FinishCraftingMethod =
            typeof(ItemCrafter).GetMethod("FinishCrafting", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo EntityTriggersField =
            typeof(BaseEntity).GetField("triggers", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin BetterChat;

        private PluginConfig settings;
        private StoreData store;
        private bool ready;
        private bool dirty;
        private bool storeLoadFailed;
        private bool configLoadFailed;

        private Timer saveTimer;
        private Timer workbenchTimer;
        private Timer craftTimer;
        private Timer portableMonitorTimer;

        private readonly Dictionary<string, PrivilegeItemConfig> itemsById = new Dictionary<string, PrivilegeItemConfig>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<PrivilegeItemConfig>> itemsByTab = new Dictionary<string, List<PrivilegeItemConfig>>(StringComparer.Ordinal);
        private readonly HashSet<string> managedExternalPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> fuelLightPrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> emptyOnlyOvenPrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> electricLightPrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> blockedLightPrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> ordinaryLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> rocketLauncherShortnames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Runtime caches
        private readonly Dictionary<ulong, string> openPanelTab = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, string> panelNotices = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, double> lastCombatHitAt = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, double> lastPatronJoinBroadcastAt = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, double> lastPortableUseAt = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, float> uiThrottle = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> lastLightAllAt = new Dictionary<ulong, float>();

        // Instant craft active queue
        private readonly HashSet<ulong> instantCraftActive = new HashSet<ulong>();
        private readonly List<ulong> idBuffer = new List<ulong>(32);

        // Building workbench virtual triggers
        private readonly Dictionary<ulong, TriggerWorkbench> activeWbTriggers = new Dictionary<ulong, TriggerWorkbench>();

        // Active portable Recycler / RepairBench sessions
        private readonly Dictionary<ulong, PortableSession> portableByOwner = new Dictionary<ulong, PortableSession>();
        private readonly Dictionary<ulong, PortableSession> portableByEntity = new Dictionary<ulong, PortableSession>();

        // Active rocket burst timers
        private readonly Dictionary<ulong, Timer> activeRocketBurstTimers = new Dictionary<ulong, Timer>();

        #endregion

        #region Config & Data Models

        private sealed class PrivilegeItemConfig
        {
            public string Id = string.Empty;
            public string Tab = "portable";
            public string PrereqId = string.Empty;
            public double WipePrice;
            public double PermPrice;
            public bool PermOnly;
            public string GrantPermission = string.Empty;
            public int ValueInt;
            public string TitleColor = string.Empty;
            public bool BroadcastOnPermanent = true;
            public bool Enabled = true;
        }

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public int SaveIntervalSeconds = 60;
            public bool AllowSameWipeUpgradeToPermanent = true;
            public float CombatBlockSeconds = 15f;
            public float PortableCommandCooldownSeconds = 3f;
            public float PortableMaxWalkDistance = 2.8f;
            public int InstantCraftUnitsPerTick = 64;
            public float BuildingWorkbenchPollSeconds = 1.0f;
            public float PatronJoinBroadcastCooldownSeconds = 300f;
            public float HomeLightScanRadius = 35f;
            public float RocketBurstIntervalSeconds = 0.14f;
            public float RocketBurstSpread = 0.012f;
            public float RocketBurstConditionPerExtraShot = 2.5f;
            public bool RocketBurstLockInitialAim = true;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> OrdinaryChatLabels = new List<string> { "[玩家]", "[Player]" };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> RocketLauncherShortnames = new List<string>
            {
                "rocket.launcher",
                "rocket.launcher.dragon",
                "rocket.launcher.rpg7"
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<PrivilegeItemConfig> Catalog = DefaultCatalog();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> FuelLightPrefabs = DefaultFuelLightPrefabs();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> EmptyOnlyOvenPrefabs = DefaultEmptyOnlyOvenPrefabs();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ElectricLightPrefabs = DefaultElectricLightPrefabs();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> BlockedLightPrefabs = DefaultBlockedLightPrefabs();
        }

        private sealed class PlayerPrivilegeData
        {
            public string Name = string.Empty;
            public HashSet<string> PermanentIds = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> WipeIds = new HashSet<string>(StringComparer.Ordinal);
            public Dictionary<string, double> WipePaid = new Dictionary<string, double>(StringComparer.Ordinal);
            public Dictionary<string, bool> Toggles = new Dictionary<string, bool>(StringComparer.Ordinal);
            public string WornTitleId = string.Empty;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<ulong, PlayerPrivilegeData> Players = new Dictionary<ulong, PlayerPrivilegeData>();
            public HashSet<ulong> FreeElectricLightIds = new HashSet<ulong>();
            public HashSet<ulong> FreeFuelLightIds = new HashSet<ulong>();
        }

        private sealed class PortableSession
        {
            public ulong OwnerId;
            public ulong EntityNetId;
            public string Kind = string.Empty;
            public StorageContainer Container;
            public Vector3 Origin;
        }

        private static List<PrivilegeItemConfig> DefaultCatalog()
        {
            return new List<PrivilegeItemConfig>
            {
                // Combat
                new PrivilegeItemConfig { Id = PrivRocket1, Tab = "combat", WipePrice = 400, PermPrice = 1600, ValueInt = 1, BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivRocket2, Tab = "combat", PrereqId = PrivRocket1, WipePrice = 700, PermPrice = 2800, ValueInt = 2, BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivRocket3, Tab = "combat", PrereqId = PrivRocket2, WipePrice = 1200, PermPrice = 4800, ValueInt = 3, BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivRocket4, Tab = "combat", PrereqId = PrivRocket3, WipePrice = 1500, PermPrice = 6000, ValueInt = 4, BroadcastOnPermanent = true },

                // Portable & Utility
                new PrivilegeItemConfig { Id = PrivPortableRecycler, Tab = "portable", WipePrice = 800, PermPrice = 3200, BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivInstantCraft, Tab = "portable", WipePrice = 1000, PermPrice = 4000, BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivPortableRepair, Tab = "portable", WipePrice = 500, PermPrice = 2000, BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivVehicleNoFuel, Tab = "portable", WipePrice = 600, PermPrice = 2400, BroadcastOnPermanent = true },

                // Home & Logistics
                new PrivilegeItemConfig { Id = PrivBackpack2, Tab = "home", WipePrice = 600, PermPrice = 2400, GrantPermission = "backpacks.size.96", BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivBackpack3, Tab = "home", PrereqId = PrivBackpack2, WipePrice = 1200, PermPrice = 4800, GrantPermission = "backpacks.size.144", BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivHome1, Tab = "home", WipePrice = 500, PermPrice = 2000, GrantPermission = "nteleportation.vip1", BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivHome2, Tab = "home", PrereqId = PrivHome1, WipePrice = 1000, PermPrice = 4000, GrantPermission = "nteleportation.vip2", BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivBuildingWb, Tab = "home", WipePrice = 500, PermPrice = 2000, BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivHomeLights, Tab = "home", WipePrice = 500, PermPrice = 2000, BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivRemoverVip, Tab = "home", WipePrice = 300, PermPrice = 1200, GrantPermission = "removertool.vip", BroadcastOnPermanent = false },

                // Titles (Permanent only)
                new PrivilegeItemConfig { Id = PrivTitleDecent, Tab = "titles", PermPrice = 1000, PermOnly = true, TitleColor = "#7EC8E3", BroadcastOnPermanent = false },
                new PrivilegeItemConfig { Id = PrivTitleShareholder, Tab = "titles", PrereqId = PrivTitleDecent, PermPrice = 3500, PermOnly = true, TitleColor = "#F5C97A", BroadcastOnPermanent = true },
                new PrivilegeItemConfig { Id = PrivTitlePatron, Tab = "titles", PrereqId = PrivTitleShareholder, PermPrice = 10000, PermOnly = true, TitleColor = "#E87A90", BroadcastOnPermanent = true }
            };
        }

        private static List<string> DefaultFuelLightPrefabs()
        {
            return new List<string>
            {
                "assets/prefabs/deployable/lantern/lantern.deployed.prefab",
                "assets/prefabs/deployable/tuna can wall lamp/tunalight.deployed.prefab",
                "assets/prefabs/deployable/tuna can wall lamp/skins/skull wall lamp/tunalight.skull.deployed.prefab",
                "assets/prefabs/misc/chinesenewyear/chineselantern/chineselantern.deployed.prefab",
                "assets/prefabs/misc/chinesenewyear/chineselantern/chineselantern_white.deployed.prefab",
                "assets/prefabs/deployable/jack o lantern/jackolantern.happy.prefab",
                "assets/prefabs/deployable/jack o lantern/jackolantern.angry.prefab",
                "assets/prefabs/misc/halloween/candles/largecandleset.prefab",
                "assets/prefabs/misc/halloween/candles/smallcandleset.prefab",
                "assets/prefabs/misc/decor_dlc/torchholder/torchholder.deployed.prefab"
            };
        }

        private static List<string> DefaultEmptyOnlyOvenPrefabs()
        {
            return new List<string>
            {
                "assets/prefabs/deployable/fireplace/fireplace.deployed.prefab",
                "assets/prefabs/deployable/campfire/campfire.prefab",
                "assets/prefabs/misc/halloween/skull_fire_pit/skull_fire_pit.prefab",
                "assets/prefabs/misc/twitch/hobobarrel/hobobarrel.deployed.prefab",
                "assets/prefabs/misc/halloween/cursed_cauldron/cursedcauldron.deployed.prefab"
            };
        }

        private static List<string> DefaultElectricLightPrefabs()
        {
            return new List<string>
            {
                // CozyPack / Decor DLC (strictly excluding Ceiling Fluorescent Light!)
                "assets/prefabs/deployable/playerioents/lights/cozypack/chandelier/electric.chandelier.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/cozypack/electrictablelamp/electric.tablelamp.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/cozypack/fairylights/electric.fairylights.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/cozypack/hangingbulbs/electric.bulbstringlights.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/cozypack/orientablespotlight/electric.spotlight.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/cozypack/orientablespotlight/tripod/electric.spotlight.tripod.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/cozypack/fluorescentlights/electric.fluorescentlight.deployed.prefab",

                // Vanilla & other decorative lights
                "assets/prefabs/deployable/search light/searchlight.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/simplelight.prefab",
                "assets/prefabs/deployable/playerioents/lights/sirenlight/electric.sirenlight.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/flasherlight/electric.flasherlight.deployed.prefab",
                "assets/prefabs/misc/permstore/industriallight/industrial.wall.lamp.deployed.prefab",
                "assets/prefabs/misc/permstore/industriallight/industrial.wall.lamp.blue.deployed.prefab",
                "assets/prefabs/misc/permstore/industriallight/industrial.wall.lamp.green.deployed.prefab",
                "assets/prefabs/misc/permstore/industriallight/industrial.wall.lamp.red.deployed.prefab",
                "assets/prefabs/deployable/halloween_string_lights/halloween.stringlights.deployed.prefab",
                "assets/prefabs/misc/xmas/poweredlights/xmas.advanced.lights.deployed.prefab",
                "assets/prefabs/misc/xmas/neon_sign/sign.neon.125x125.prefab",
                "assets/prefabs/misc/xmas/neon_sign/sign.neon.125x215.prefab",
                "assets/prefabs/misc/xmas/neon_sign/sign.neon.125x215.animated.prefab",
                "assets/prefabs/misc/xmas/neon_sign/sign.neon.xl.prefab",
                "assets/prefabs/misc/xmas/neon_sign/sign.neon.xl.animated.prefab",
                "assets/prefabs/deployable/neonsigntr/neonsigntr.deployed.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/lightupframe.small.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/lightupframe.medium.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/lightupframe.large.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/lightupframe.standing.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/lightupframe.xl.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/lightupframe.xxl.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/subents/lightupframe.ioent.small.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/subents/lightupframe.ioent.medium.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/subents/lightupframe.ioent.large.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/subents/lightupframe.ioent.standing.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/subents/lightupframe.ioent.xl.prefab",
                "assets/prefabs/misc/artist_dlc/light-up frame/subents/lightupframe.ioent.xxl.prefab",
                "assets/prefabs/misc/mirror/lightupmirror.small.prefab",
                "assets/prefabs/misc/mirror/lightupmirror.medium.prefab",
                "assets/prefabs/misc/mirror/lightupmirror.large.prefab",
                "assets/prefabs/misc/mirror/lightupmirror.standing.prefab"
            };
        }

        private static List<string> DefaultBlockedLightPrefabs()
        {
            return new List<string>
            {
                "assets/prefabs/deployable/ceiling light/ceilinglight.deployed.prefab",
                "assets/prefabs/deployable/playerioents/lights/cozypack/fluorescentlights/ceiling/electric.fluorescentlight.ceiling.deployed.prefab"
            };
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["UiTitle"] = "MINISTRY OF PLENTY · PRIVILEGE BUREAU",
                ["UiSubtitle"] = "Ministry of Truth notice: All residents are equal, but those paying in Cat Coins are more equal than others.",
                ["UiBalance"] = "Balance: {0}c",
                ["UiOwnedCount"] = "Perm {0} | Wipe {1}",
                ["UiClose"] = "CLOSE",
                ["UiTabCombat"] = "FIREPOWER",
                ["UiTabPortable"] = "PORTABLE",
                ["UiTabHome"] = "HOME & BASE",
                ["UiTabTitles"] = "TITLES",
                ["UiBtnWipe"] = "WIPE {0}c",
                ["UiBtnPerm"] = "PERM {0}c",
                ["UiBtnUpgradePerm"] = "BUY PERM {0}c",
                ["UiBtnOwnedPerm"] = "PERMANENT",
                ["UiBtnLocked"] = "LOCKED",
                ["UiBtnToggleOn"] = "ON",
                ["UiBtnToggleOff"] = "OFF",
                ["UiBtnAutoOn"] = "AUTO LIGHT",
                ["UiBtnAutoOff"] = "MANUAL",
                ["UiBtnBurstOn"] = "BURST ON",
                ["UiBtnBurstOff"] = "SINGLE",
                ["UiBtnWear"] = "EQUIP",
                ["UiBtnWearing"] = "EQUIPPED",
                ["UiBtnQuickOpen"] = "OPEN",
                ["UiBadgeWipe"] = "[WIPE]",
                ["UiBadgePerm"] = "[PERM]",
                ["UiFooterHint"] = "Wipe rentals last until next wipe; same-wipe upgrade to permanent pays only the difference.",

                ["Item.rocket_1.Name"] = "Rocket Burst Tier I (2-Shot)",
                ["Item.rocket_1.Desc"] = "Rocket Mag +1 & 2-shot salvo per click (consumes real rockets; toggleable).",
                ["Item.rocket_2.Name"] = "Rocket Burst Tier II (3-Shot)",
                ["Item.rocket_2.Desc"] = "Rocket Mag +2 & 3-shot salvo per click (all rocket types).",
                ["Item.rocket_3.Name"] = "Rocket Burst Tier III (4-Shot)",
                ["Item.rocket_3.Desc"] = "Rocket Mag +3 & 4-shot salvo per click.",
                ["Item.rocket_4.Name"] = "Rocket Burst Tier IV (5-Shot)",
                ["Item.rocket_4.Desc"] = "Rocket Mag +4 & 5-shot Katyusha salvo per click—Facility nuclear-grade privilege.",
                ["Item.portable_recycler.Name"] = "Portable Recycler (/rec)",
                ["Item.portable_recycler.Desc"] = "Open a personal recycler anywhere (15s combat CD; inherits salvage skill).",
                ["Item.instant_craft.Name"] = "Instant Craft Exemption",
                ["Item.instant_craft.Desc"] = "Personal crafting finishes in 0s (toggleable; safe inventory space check).",
                ["Item.portable_repair.Name"] = "Portable Repair Bench (/rep)",
                ["Item.portable_repair.Desc"] = "Repair gear anywhere using your own materials (15s combat CD).",
                ["Item.vehicle_no_fuel.Name"] = "Perpetual Vehicle Engine",
                ["Item.vehicle_no_fuel.Desc"] = "Zero low-grade fuel burn while piloting helis, boats, or cars (excludes quarries/generators).",
                ["Item.backpack_2.Name"] = "Backpack Page 2 (96 Slots)",
                ["Item.backpack_2.Desc"] = "Expand virtual backpack from 48 to 96 slots.",
                ["Item.backpack_3.Name"] = "Backpack Page 3 (144 Slots)",
                ["Item.backpack_3.Desc"] = "Expand virtual backpack from 96 to 144 slots—the ultimate loot-goblin paradise.",
                ["Item.home_vip_1.Name"] = "Island Teleport Tier I",
                ["Item.home_vip_1.Desc"] = "5 homes; /home (90s CD / 3s cast), /tpr, /outpost & /bandit (60s/3s), /tpb (3s).",
                ["Item.home_vip_2.Name"] = "Island Teleport Tier II",
                ["Item.home_vip_2.Desc"] = "8 homes; /home (20s CD / 1s cast), /tpr, /outpost & /bandit (15s/1s), /tpb (1s).",
                ["Item.building_wb.Name"] = "Building-Wide Workbench",
                ["Item.building_wb.Desc"] = "Use your base's highest Workbench anywhere inside your authed TC zone.",
                ["Item.home_lights.Name"] = "Wire-Free Home Lighting (/light)",
                ["Item.home_lights.Desc"] = "Fuel & decor lights run without fuel/wires (excludes plant grow lights).",
                ["Item.remover_vip.Name"] = "Bureau of Demolition Charter",
                ["Item.remover_vip.Desc"] = "RemoverTool: 6m reach, 5s CD, unlimited uses (own/team builds only; blocks non-empty containers).",
                ["Item.title_decent.Name"] = "Title: Decent Citizen",
                ["Item.title_decent.Desc"] = "Permanent cyan chat title [Decent Citizen].",
                ["Item.title_shareholder.Name"] = "Title: Major Shareholder",
                ["Item.title_shareholder.Desc"] = "Permanent gold chat title [Major Shareholder] + Ministry of Truth server-wide commendation.",
                ["Item.title_patron.Name"] = "Title: Big Cat's Chief Patron",
                ["Item.title_patron.Desc"] = "Permanent crimson title [Big Cat's Chief Patron] + login inspection broadcast ({0}s cooldown).",

                ["Title.title_decent"] = "Decent Citizen",
                ["Title.title_shareholder"] = "Major Shareholder",
                ["Title.title_patron"] = "Big Cat's Chief Patron",

                ["NoticeDisabled"] = "Privilege shop is currently closed.",
                ["NoticeEconDown"] = "Economy service unavailable.",
                ["NoticeNotFound"] = "Privilege not found.",
                ["NoticeAlreadyPerm"] = "You already own this privilege permanently.",
                ["NoticeAlreadyWipe"] = "You already rented this privilege for the current wipe.",
                ["NoticePermOnly"] = "This item is permanent buyout only.",
                ["NoticeNeedPrereq"] = "Unlock prerequisite first: {0}.",
                ["NoticeNeedPrereqPerm"] = "Permanent buyout requires permanent prerequisite: {0}.",
                ["NoticeNoCoins"] = "Need {0} Cat Coins (you have {1}).",
                ["NoticeBoughtWipe"] = "Rented {0} for this wipe (-{1}c).",
                ["NoticeBoughtPerm"] = "Purchased permanent {0} (-{1}c).",
                ["NoticeToggled"] = "{0}: {1}",
                ["NoticeTitleWorn"] = "Equipped title: [{0}].",
                ["NoticeTitleHidden"] = "VIP title hidden.",

                ["BroadcastPermanent"] = "<color=#7EC8E3>[Ministry of Truth]</color> Warmest congratulations to resident {0} for voluntarily paying {1} Cat Coins to the Ministry of Plenty for permanent [{2}]! All residents are equal, but those paying in Cat Coins are more equal than others.",
                ["BroadcastPatronJoin"] = "<color=#E87A90>[Ministry of Love]</color> All rise: Big Cat's Chief Patron {0} has arrived to inspect the Facility! All other residents, double your barrel-smashing pace.",

                ["PortableNoPerm"] = "<color=#F5C97A>[Ministry of Plenty]</color> You do not own this portable privilege. Check /vip.",
                ["PortableCombatBlock"] = "<color=#F5C97A>[Ministry of Plenty]</color> Recently took damage. Wait {0}s before opening.",
                ["PortableCooldown"] = "<color=#F5C97A>[Ministry of Plenty]</color> Please wait {0}s before opening again.",
                ["PortableUnavailable"] = "<color=#F5C97A>[Ministry of Plenty]</color> Cannot open while dead, mounted, swimming, or falling.",
                ["PortableReturned"] = "<color=#F5C97A>[Ministry of Plenty]</color> Returned {0} remaining item stack(s) from your portable bench.",
                ["InstantCraftFull"] = "<color=#F5C97A>[Ministry of Plenty]</color> Not enough free inventory slots for instant craft; using normal queue.",

                ["LightNoPerm"] = "<color=#F5C97A>[Ministry of Plenty]</color> Unlock Wire-Free Home Lighting in /vip first.",
                ["LightNeedAuth"] = "<color=#F5C97A>[Ministry of Plenty]</color> You must have building privilege to toggle free lights here.",
                ["LightBlockedGrow"] = "<color=#F5C97A>[Ministry of Plenty]</color> No free power for crops—wire up your Ceiling Lights & Fluorescents the honest way.",
                ["LightWired"] = "<color=#F5C97A>[Ministry of Plenty]</color> This light has wires attached; remove wires first to use wire-free mode.",
                ["LightUnsupported"] = "<color=#F5C97A>[Ministry of Plenty]</color> Look at a supported decorative lamp, or use /light all inside your base.",
                ["LightToggledOne"] = "<color=#F5C97A>[Ministry of Plenty]</color> Decorative light switched {0}.",
                ["LightToggledAll"] = "<color=#F5C97A>[Ministry of Plenty]</color> Switched {0} unwired decorative light(s) {1} in this base.",
                ["LightOn"] = "ON",
                ["LightOff"] = "OFF"
            }, this, "en");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["UiTitle"] = "富裕部 · 公民特权执照局",
                ["UiSubtitle"] = "真理部提醒：所有居民生而平等，但交了猫币的居民更平等。",
                ["UiBalance"] = "当前猫币：{0}",
                ["UiOwnedCount"] = "永久 {0} | 本档 {1}",
                ["UiClose"] = "关闭",
                ["UiTabCombat"] = "战斗火力",
                ["UiTabPortable"] = "随身便利",
                ["UiTabHome"] = "家园后勤",
                ["UiTabTitles"] = "尊贵身份",
                ["UiBtnWipe"] = "本档 {0}",
                ["UiBtnPerm"] = "永久 {0}",
                ["UiBtnUpgradePerm"] = "补差永久 {0}",
                ["UiBtnOwnedPerm"] = "已永久拥有",
                ["UiBtnLocked"] = "需前置",
                ["UiBtnToggleOn"] = "已开启",
                ["UiBtnToggleOff"] = "已关闭",
                ["UiBtnAutoOn"] = "自动亮灯",
                ["UiBtnAutoOff"] = "关闭自动",
                ["UiBtnBurstOn"] = "连发开",
                ["UiBtnBurstOff"] = "单发模式",
                ["UiBtnWear"] = "佩戴",
                ["UiBtnWearing"] = "佩戴中",
                ["UiBtnQuickOpen"] = "立即打开",
                ["UiBadgeWipe"] = "[本档]",
                ["UiBadgePerm"] = "[永久]",
                ["UiFooterHint"] = "本档租用持续至清档；同档内转永久买断仅补差价，绝不重复收费。",

                ["Item.rocket_1.Name"] = "火箭筒连发 · 1 阶（2 连发）",
                ["Item.rocket_1.Desc"] = "弹匣扩容 +1 且支持 2 连发齐射（消耗真实火箭弹，可切单发模式）。",
                ["Item.rocket_2.Name"] = "火箭筒连发 · 2 阶（3 连发）",
                ["Item.rocket_2.Desc"] = "弹匣扩容 +2 且支持 3 连发齐射（普通/高速/燃烧弹通用）。",
                ["Item.rocket_3.Name"] = "火箭筒连发 · 3 阶（4 连发）",
                ["Item.rocket_3.Desc"] = "弹匣扩容 +3 且支持 4 连发齐射，火力拉满。",
                ["Item.rocket_4.Name"] = "火箭筒连发 · 4 阶（5 连发）",
                ["Item.rocket_4.Desc"] = "弹匣扩容 +4 且支持 5 连发喀秋莎齐射，园区核武级特权。",
                ["Item.portable_recycler.Name"] = "随身分解机（/rec）",
                ["Item.portable_recycler.Desc"] = "随时弹窗拆货（受击 15s 禁开、关窗自动退货、继承精工拆解加成）。",
                ["Item.instant_craft.Name"] = "秒搓豁免令",
                ["Item.instant_craft.Desc"] = "个人制造 0 秒瞬出（可随时开关；自动校验背包剩余格数防掉地）。",
                ["Item.portable_repair.Name"] = "随身修理台（/rep）",
                ["Item.portable_repair.Desc"] = "野外随时弹窗修枪修甲（受击 15s 禁开，照常消耗自身材料与耐久上限）。",
                ["Item.vehicle_no_fuel.Name"] = "载具永动机（免油耗）",
                ["Item.vehicle_no_fuel.Desc"] = "驾驶小飞机、废料直升机、船或汽车消耗 0 低质油（不含采矿机/发电机）。",
                ["Item.backpack_2.Name"] = "大背包 · 2 页（96 格）",
                ["Item.backpack_2.Desc"] = "虚拟背包由 48 格扩至 96 格（本档租用保到清档不缩格）。",
                ["Item.backpack_3.Name"] = "大背包 · 3 页（144 格）",
                ["Item.backpack_3.Desc"] = "虚拟背包由 96 格扩至 144 格，仓鼠党终极归宿。",
                ["Item.home_vip_1.Name"] = "全岛传送特权 · 1 档",
                ["Item.home_vip_1.Desc"] = "/home 升至 5 家 (90s/3s)；/tpr、/outpost、/bandit 降至 60s/3s；/tpb 读条 3s。",
                ["Item.home_vip_2.Name"] = "全岛传送特权 · 2 档",
                ["Item.home_vip_2.Desc"] = "/home 升至 8 家 (20s/1s)；/tpr、/outpost、/bandit 降至 15s/1s；/tpb 读条 1s。",
                ["Item.building_wb.Name"] = "全屋工作台范围",
                ["Item.building_wb.Desc"] = "站在自家已授权领地柜范围内，全域自动享有屋里最高级工作台。",
                ["Item.home_lights.Name"] = "家居免油免电照明（/light）",
                ["Item.home_lights.Desc"] = "燃油灯、空壁炉/篝火及非植物家装电灯免油免电常亮（不含吸顶植物灯）。",
                ["Item.remover_vip.Name"] = "拆迁办特许证",
                ["Item.remover_vip.Desc"] = "拆除工具 6m 距离、5s 冷却、不限个数（仍限自家/队友且禁拆非空箱）。",
                ["Item.title_decent.Name"] = "爵位：[体面公民]",
                ["Item.title_decent.Desc"] = "跨档永久天青色聊天头衔，告别普通居民标签。",
                ["Item.title_shareholder.Name"] = "爵位：[园区大股东]",
                ["Item.title_shareholder.Desc"] = "跨档永久鎏金色头衔，购得时真理部全服红字通报表扬。",
                ["Item.title_patron.Name"] = "爵位：[大猫首席金主]",
                ["Item.title_patron.Desc"] = "跨档永久紫红尊贵头衔 + 上线全服专属迎宾播报（冷却 {0} 秒）。",

                ["Title.title_decent"] = "体面公民",
                ["Title.title_shareholder"] = "园区大股东",
                ["Title.title_patron"] = "大猫首席金主",

                ["NoticeDisabled"] = "特权执照局暂未开放。",
                ["NoticeEconDown"] = "猫币账户服务暂不可用。",
                ["NoticeNotFound"] = "未找到该特权项目。",
                ["NoticeAlreadyPerm"] = "你已永久拥有该特权，无需重复购买。",
                ["NoticeAlreadyWipe"] = "本档已租用该特权，可直接补差价升级永久。",
                ["NoticePermOnly"] = "该项目仅支持跨档永久买断。",
                ["NoticeNeedPrereq"] = "请先解锁前置项目：{0}。",
                ["NoticeNeedPrereqPerm"] = "永久买断此项前，需先永久买断前置：{0}。",
                ["NoticeNoCoins"] = "猫币不足：需要 {0}，当前仅有 {1}。",
                ["NoticeBoughtWipe"] = "已本档租用【{0}】（-{1} 猫币）。",
                ["NoticeBoughtPerm"] = "已永久买断【{0}】（-{1} 猫币）。",
                ["NoticeToggled"] = "{0}：{1}",
                ["NoticeTitleWorn"] = "已佩戴头衔：[{0}]。",
                ["NoticeTitleHidden"] = "已隐藏特权头衔。",

                ["BroadcastPermanent"] = "<color=#7EC8E3>[真理部]</color> 热烈祝贺居民 {0} 自愿向富裕部上供 {1} 猫币，购得【{2}】永久特许证！所有居民生而平等，但交了猫币的居民更平等。",
                ["BroadcastPatronJoin"] = "<color=#E87A90>[友爱部]</color> 全体起立：大猫首席金主 {0} 已莅临园区视察！其余居民请加快刨桶进度。",

                ["PortableNoPerm"] = "<color=#F5C97A>[富裕部]</color> 你尚未拥有该随身特权，请先在 /vip 办理。",
                ["PortableCombatBlock"] = "<color=#F5C97A>[富裕部]</color> 刚受到战斗伤害，请等待 {0} 秒后再打开。",
                ["PortableCooldown"] = "<color=#F5C97A>[富裕部]</color> 操作过快，请等待 {0} 秒。",
                ["PortableUnavailable"] = "<color=#F5C97A>[富裕部]</color> 死亡、乘载具、游泳或滞空时无法打开随身工作台。",
                ["PortableReturned"] = "<color=#F5C97A>[富裕部]</color> 已自动退回随身容器内剩余的 {0} 组物品。",
                ["InstantCraftFull"] = "<color=#F5C97A>[富裕部]</color> 背包剩余空位不足以安全秒搓，本次已自动走常规制作队列。",

                ["LightNoPerm"] = "<color=#F5C97A>[富裕部]</color> 请先在 /vip 办理【家居免油免电照明】特权。",
                ["LightNeedAuth"] = "<color=#F5C97A>[富裕部]</color> 仅可在已授权的自家领地柜范围内切换免油免电照明。",
                ["LightBlockedGrow"] = "<color=#F5C97A>[富裕部]</color> 植物照明灯（吸顶灯 / 吸顶日光灯）必须老实拉电线供电，不允许免电点亮。",
                ["LightWired"] = "<color=#F5C97A>[富裕部]</color> 该灯具已连接电线，请先拆除电线再使用免电模式。",
                ["LightUnsupported"] = "<color=#F5C97A>[富裕部]</color> 请对准支持的装饰灯具输入 /light，或在领地内输入 /light all 一键开关。",
                ["LightToggledOne"] = "<color=#F5C97A>[富裕部]</color> 已将该装饰灯切换为：{0}。",
                ["LightToggledAll"] = "<color=#F5C97A>[富裕部]</color> 已将本领地内 {0} 盏未接线装饰灯切换为：{1}。",
                ["LightOn"] = "常亮",
                ["LightOff"] = "关闭"
            }, this, "zh-CN");

            var ru = new Dictionary<string, string>
            {
                ["UiTitle"] = "МИНИСТЕРСТВО ИЗОБИЛИЯ · БЮРО ПРИВИЛЕГИЙ",
                ["UiSubtitle"] = "Напоминание Министерства правды: все жители равны, но те, кто платит Котокоинами, равнее других.",
                ["UiBalance"] = "Котокоины: {0}",
                ["UiOwnedCount"] = "Навсегда: {0} | На вайп: {1}",
                ["UiClose"] = "ЗАКРЫТЬ",
                ["UiTabCombat"] = "ВООРУЖЕНИЕ",
                ["UiTabPortable"] = "ПОД РУКОЙ",
                ["UiTabHome"] = "ДОМ И БАЗА",
                ["UiTabTitles"] = "ТИТУЛЫ",
                ["UiBtnWipe"] = "НА ВАЙП · {0}",
                ["UiBtnPerm"] = "НАВСЕГДА · {0}",
                ["UiBtnUpgradePerm"] = "ДОПЛАТА · {0}",
                ["UiBtnOwnedPerm"] = "КУПЛЕНО НАВСЕГДА",
                ["UiBtnLocked"] = "НУЖЕН ПРЕД.",
                ["UiBtnToggleOn"] = "ВКЛ",
                ["UiBtnToggleOff"] = "ВЫКЛ",
                ["UiBtnAutoOn"] = "АВТО: ВКЛ",
                ["UiBtnAutoOff"] = "АВТО: ВЫКЛ",
                ["UiBtnBurstOn"] = "ЗАЛП",
                ["UiBtnBurstOff"] = "ОДИНОЧНЫЙ",
                ["UiBtnWear"] = "НАДЕТЬ",
                ["UiBtnWearing"] = "СКРЫТЬ",
                ["UiBtnQuickOpen"] = "ОТКРЫТЬ",
                ["UiBadgeWipe"] = "[ДО ВАЙПА]",
                ["UiBadgePerm"] = "[НАВСЕГДА]",
                ["UiFooterHint"] = "Аренда действует до вайпа. Выкупите привилегию до его начала и заплатите только разницу.",

                ["Item.rocket_1.Name"] = "Залп из ракетницы I (2 ракеты)",
                ["Item.rocket_1.Desc"] = "Магазин +1. В залпе расходуются 2 ракеты. Можно переключиться на одиночные.",
                ["Item.rocket_2.Name"] = "Залп из ракетницы II (3 ракеты)",
                ["Item.rocket_2.Desc"] = "Магазин +2. Залп из 3 ракет любого типа.",
                ["Item.rocket_3.Name"] = "Залп из ракетницы III (4 ракеты)",
                ["Item.rocket_3.Desc"] = "Магазин +3 и залп из 4 ракет за клик.",
                ["Item.rocket_4.Name"] = "Залп из ракетницы IV (5 ракет)",
                ["Item.rocket_4.Desc"] = "Магазин +4. Залп из 5 ракет за клик. Собственная «Катюша» с одобрения комплекса.",
                ["Item.portable_recycler.Name"] = "Карманный переработчик (/rec)",
                ["Item.portable_recycler.Desc"] = "Действует «Точная разборка». Остатки вернутся при закрытии. После урона подождите 15 с.",
                ["Item.instant_craft.Name"] = "Разрешение на мгновенный крафт",
                ["Item.instant_craft.Desc"] = "Крафт за 0 с. Если не хватит места, заказ уйдёт в обычную очередь. Можно отключить.",
                ["Item.portable_repair.Name"] = "Карманный ремонтный верстак (/rep)",
                ["Item.portable_repair.Desc"] = "Ремонт за свои ресурсы со снижением макс. прочности. После урона подождите 15 с.",
                ["Item.vehicle_no_fuel.Name"] = "Вечный двигатель транспорта",
                ["Item.vehicle_no_fuel.Desc"] = "Управляйте вертолётом, лодкой или машиной без топлива. Карьерам и генераторам льгота не положена.",
                ["Item.backpack_2.Name"] = "Рюкзак на 2 страницы (96 слотов)",
                ["Item.backpack_2.Desc"] = "Виртуальный рюкзак расширяется с 48 до 96 слотов. При аренде — до самого вайпа.",
                ["Item.backpack_3.Name"] = "Рюкзак на 3 страницы (144 слота)",
                ["Item.backpack_3.Desc"] = "Виртуальный рюкзак расширяется с 96 до 144 слотов. Мечта любого хомяка.",
                ["Item.home_vip_1.Name"] = "Телепорт по острову I",
                ["Item.home_vip_1.Desc"] = "/home — 5 точек, КД 90 с. Для /tpr, /outpost, /bandit КД 60 с. Задержка 3 с для всех, включая /tpb.",
                ["Item.home_vip_2.Name"] = "Телепорт по острову II",
                ["Item.home_vip_2.Desc"] = "/home — 8 точек, КД 20 с. Для /tpr, /outpost, /bandit КД 15 с. Задержка 1 с для всех, включая /tpb.",
                ["Item.building_wb.Name"] = "Верстак на всю базу",
                ["Item.building_wb.Desc"] = "Лучший верстак базы доступен во всей зоне шкафа, в котором вы авторизованы.",
                ["Item.home_lights.Name"] = "Свет без проводов и топлива (/light)",
                ["Item.home_lights.Desc"] = "Фонари, пустые камины и костры, декор. Автосвет при установке. Фитолампам нужен ток.",
                ["Item.remover_vip.Name"] = "Мандат Главсноса",
                ["Item.remover_vip.Desc"] = "Снос без лимита: 6 м, КД 5 с. Только свои постройки и постройки команды. Ящики опустошите.",
                ["Item.title_decent.Name"] = "Титул: Порядочный гражданин",
                ["Item.title_decent.Desc"] = "Небесно-голубой титул в чате вместо метки простого жителя. Сохраняется после вайпа.",
                ["Item.title_shareholder.Name"] = "Титул: Крупный акционер комплекса",
                ["Item.title_shareholder.Desc"] = "Золотой титул навсегда. Министерство правды объявит о покупке всему серверу.",
                ["Item.title_patron.Name"] = "Титул: Главный спонсор Большого Кота",
                ["Item.title_patron.Desc"] = "Малиновый титул навсегда. При входе — приветствие на весь сервер (КД {0} с).",

                ["Title.title_decent"] = "Порядочный гражданин",
                ["Title.title_shareholder"] = "Крупный акционер комплекса",
                ["Title.title_patron"] = "Главный спонсор Большого Кота",

                ["NoticeDisabled"] = "Бюро привилегий сейчас закрыто.",
                ["NoticeEconDown"] = "Счёт Котокоинов недоступен. Попробуйте позже.",
                ["NoticeNotFound"] = "Привилегия не найдена.",
                ["NoticeAlreadyPerm"] = "Эта привилегия уже принадлежит вам навсегда.",
                ["NoticeAlreadyWipe"] = "Привилегия уже арендована до вайпа. Доплатите разницу, чтобы оставить её навсегда.",
                ["NoticePermOnly"] = "Эту привилегию можно купить только навсегда.",
                ["NoticeNeedPrereq"] = "Сначала откройте предыдущий уровень: {0}.",
                ["NoticeNeedPrereqPerm"] = "Сначала выкупите предыдущий уровень навсегда: {0}.",
                ["NoticeNoCoins"] = "Не хватает Котокоинов. Нужно {0}, на счету {1}.",
                ["NoticeBoughtWipe"] = "Арендовано до вайпа: {0}. Списано Котокоинов: {1}.",
                ["NoticeBoughtPerm"] = "Куплено навсегда: {0}. Списано Котокоинов: {1}.",
                ["NoticeToggled"] = "{0}: {1}",
                ["NoticeTitleWorn"] = "В чате теперь виден титул [{0}].",
                ["NoticeTitleHidden"] = "Титул скрыт.",

                ["BroadcastPermanent"] = "<color=#7EC8E3>[Министерство правды]</color> Поздравляем жителя {0} с бессрочной привилегией «{2}»! В Министерство изобилия добровольно принесена дань — {1} Котокоинов. Все жители равны, но те, кто платит Котокоинами, равнее других.",
                ["BroadcastPatronJoin"] = "<color=#E87A90>[Министерство любви]</color> Всем встать! В комплекс с проверкой прибыл Главный спонсор Большого Кота {0}. Остальным жителям предписано бить бочки в ускоренном темпе.",

                ["PortableNoPerm"] = "<color=#F5C97A>[Министерство изобилия]</color> Сначала оформите эту привилегию в /vip.",
                ["PortableCombatBlock"] = "<color=#F5C97A>[Министерство изобилия]</color> Недавно получен урон. Подождите {0} с.",
                ["PortableCooldown"] = "<color=#F5C97A>[Министерство изобилия]</color> Подождите {0} с перед повторным открытием.",
                ["PortableUnavailable"] = "<color=#F5C97A>[Министерство изобилия]</color> Открыть можно на земле, вне транспорта. После гибели возродитесь, после ранения встаньте на ноги.",
                ["PortableReturned"] = "<color=#F5C97A>[Министерство изобилия]</color> Возвращено стопок предметов: {0}.",
                ["InstantCraftFull"] = "<color=#F5C97A>[Министерство изобилия]</color> Для мгновенного крафта не хватило места в инвентаре. Заказ отправлен в обычную очередь.",

                ["LightNoPerm"] = "<color=#F5C97A>[Министерство изобилия]</color> Сначала откройте «Свет без проводов и топлива» в /vip.",
                ["LightNeedAuth"] = "<color=#F5C97A>[Министерство изобилия]</color> Для управления светом нужно быть в зоне своего шкафа и иметь в нём авторизацию.",
                ["LightBlockedGrow"] = "<color=#F5C97A>[Министерство изобилия]</color> Льготы для растений не предусмотрены. Потолочные светильники, в том числе люминесцентные, подключайте к электросети.",
                ["LightWired"] = "<color=#F5C97A>[Министерство изобилия]</color> К лампе подключены провода. Сначала отсоедините их.",
                ["LightUnsupported"] = "<color=#F5C97A>[Министерство изобилия]</color> Наведитесь на подходящий светильник и введите /light. Для всех сразу — /light all на базе. Костры и камины должны быть пустыми.",
                ["LightToggledOne"] = "<color=#F5C97A>[Министерство изобилия]</color> Освещение: {0}.",
                ["LightToggledAll"] = "<color=#F5C97A>[Министерство изобилия]</color> Светильников без проводки переключено: {0}. Освещение: {1}.",
                ["LightOn"] = "всегда включено",
                ["LightOff"] = "выключено"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string PlayerLanguage(string userId)
        {
            string code = string.IsNullOrEmpty(userId) ? "en" : lang.GetLanguage(userId) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            return "en";
        }

        private string CoinText(BasePlayer player, double amount)
        {
            CultureInfo culture = PlayerLanguage(player?.UserIDString) == "ru"
                ? CultureInfo.GetCultureInfo("ru-RU")
                : CultureInfo.InvariantCulture;
            return amount.ToString("0.##", culture);
        }

        private static string BalanceText(BasePlayer player, double balance) =>
            Math.Floor(balance).ToString("0", CultureInfo.InvariantCulture);

        private string Msg(BasePlayer player, string key, params object[] args) =>
            MsgById(player?.UserIDString, key, args);

        private string MsgById(string userId, string key, params object[] args)
        {
            string raw = lang.GetMessageByLanguage(key, this, PlayerLanguage(userId));
            if (args == null || args.Length == 0) return raw;
            try { return string.Format(CultureInfo.InvariantCulture, raw, args); }
            catch { return raw; }
        }

        #endregion

        #region Config & Lifecycle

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
                    PrintError("CatPrivileges config deserialized to null; using in-memory defaults without overwriting disk config.");
                    settings = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                configLoadFailed = true;
                PrintError("CatPrivileges config invalid; using in-memory defaults without overwriting disk config: " + ex.Message);
                settings = new PluginConfig();
            }

            if (settings.Catalog == null || settings.Catalog.Count == 0) settings.Catalog = DefaultCatalog();
            if (settings.FuelLightPrefabs == null) settings.FuelLightPrefabs = DefaultFuelLightPrefabs();
            if (settings.EmptyOnlyOvenPrefabs == null) settings.EmptyOnlyOvenPrefabs = DefaultEmptyOnlyOvenPrefabs();
            if (settings.ElectricLightPrefabs == null) settings.ElectricLightPrefabs = DefaultElectricLightPrefabs();
            if (settings.BlockedLightPrefabs == null) settings.BlockedLightPrefabs = DefaultBlockedLightPrefabs();
            if (settings.OrdinaryChatLabels == null) settings.OrdinaryChatLabels = new List<string> { "[玩家]", "[Player]" };
            if (settings.RocketLauncherShortnames == null || settings.RocketLauncherShortnames.Count == 0)
            {
                settings.RocketLauncherShortnames = new List<string> { "rocket.launcher", "rocket.launcher.dragon", "rocket.launcher.rpg7" };
            }
            settings.SaveIntervalSeconds = Mathf.Clamp(settings.SaveIntervalSeconds, 15, 600);
            settings.InstantCraftUnitsPerTick = Mathf.Clamp(settings.InstantCraftUnitsPerTick, 1, 256);
            settings.BuildingWorkbenchPollSeconds = Mathf.Clamp(settings.BuildingWorkbenchPollSeconds, 0.5f, 5f);
            SaveConfig();
        }

        protected override void SaveConfig()
        {
            if (configLoadFailed) return;
            Config.WriteObject(settings, true);
        }

        private void OnServerInitialized()
        {
            RebuildIndexes();
            LoadStore();
            if (storeLoadFailed)
            {
                PrintError("CatPrivileges paused because existing data file failed to load. Fix or restore the data file and reload; original file will NOT be overwritten.");
                return;
            }
            ReconcileWipeState();
            RestoreSavedFreeLights();
            RegisterBetterChatTitle();
            PurgeLeakedWorkbenchTriggers();

            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || player.IsNpc || !player.userID.IsSteamId()) continue;
                SyncExternalPermissions(player.userID);
                SyncHeldRocketLauncher(player);
            }

            saveTimer = timer.Every(settings.SaveIntervalSeconds, () => SaveStore(false));
            workbenchTimer = timer.Every(settings.BuildingWorkbenchPollSeconds, TickBuildingWorkbenches);
            ready = true;
            Puts($"CatPrivileges ready: {itemsById.Count} catalog items, {store.Players.Count} player profiles.");
        }

        private void OnNewSave(string filename)
        {
            if (storeLoadFailed || store == null) return;
            HandleWipeReset();
        }

        private void OnServerSave() => SaveStore(false);

        private void Unload()
        {
            ready = false;

            saveTimer?.Destroy();
            saveTimer = null;
            workbenchTimer?.Destroy();
            workbenchTimer = null;
            craftTimer?.Destroy();
            craftTimer = null;
            portableMonitorTimer?.Destroy();
            portableMonitorTimer = null;

            try
            {
                SaveStore(true);
            }
            finally
            {
                // Safely close all portable Recycler / RepairBench sessions and return every item
                var activeSessions = new List<PortableSession>(portableByOwner.Values);
                for (int i = 0; i < activeSessions.Count; i++)
                {
                    ClosePortableSession(activeSessions[i], true);
                }
                portableByOwner.Clear();
                portableByEntity.Clear();

                // Clean up all virtual workbench triggers
                var wbOwners = new List<ulong>(activeWbTriggers.Keys);
                for (int i = 0; i < wbOwners.Count; i++)
                {
                    ClearVirtualWorkbench(wbOwners[i]);
                }
                activeWbTriggers.Clear();
                PurgeLeakedWorkbenchTriggers();

                // Clean up active rocket burst timers
                foreach (Timer bt in activeRocketBurstTimers.Values)
                {
                    bt?.Destroy();
                }
                activeRocketBurstTimers.Clear();

                // Destroy UI panels
                foreach (BasePlayer player in BasePlayer.activePlayerList)
                {
                    if (player != null && player.IsConnected)
                    {
                        CuiHelper.DestroyUi(player, PanelUi);
                    }
                }
                openPanelTab.Clear();
                panelNotices.Clear();
                instantCraftActive.Clear();
                uiThrottle.Clear();
                lastLightAllAt.Clear();
                lastCombatHitAt.Clear();
                lastPortableUseAt.Clear();
            }
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (!ready || plugin == null) return;
            if (plugin.Name == "BetterChat")
            {
                NextTick(RegisterBetterChatTitle);
            }
            else if (plugin.Name == "Backpacks" || plugin.Name == "NTeleportation" || plugin.Name == "RemoverTool")
            {
                NextTick(() =>
                {
                    if (!ready || store == null) return;
                    foreach (ulong uid in store.Players.Keys)
                    {
                        SyncExternalPermissions(uid);
                    }
                });
            }
        }

        private void RebuildIndexes()
        {
            itemsById.Clear();
            itemsByTab.Clear();
            managedExternalPermissions.Clear();
            fuelLightPrefabs.Clear();
            emptyOnlyOvenPrefabs.Clear();
            electricLightPrefabs.Clear();
            blockedLightPrefabs.Clear();
            ordinaryLabels.Clear();
            rocketLauncherShortnames.Clear();

            for (int i = 0; i < TabOrder.Length; i++)
            {
                itemsByTab[TabOrder[i]] = new List<PrivilegeItemConfig>();
            }

            foreach (PrivilegeItemConfig item in settings.Catalog)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Id) || !item.Enabled) continue;
                itemsById[item.Id] = item;
                if (!itemsByTab.TryGetValue(item.Tab, out List<PrivilegeItemConfig> list))
                {
                    list = new List<PrivilegeItemConfig>();
                    itemsByTab[item.Tab] = list;
                }
                list.Add(item);
                if (!string.IsNullOrWhiteSpace(item.GrantPermission))
                {
                    managedExternalPermissions.Add(item.GrantPermission);
                }
            }

            foreach (string p in settings.FuelLightPrefabs)
                if (!string.IsNullOrWhiteSpace(p)) fuelLightPrefabs.Add(p.Trim().ToLowerInvariant());
            foreach (string p in settings.EmptyOnlyOvenPrefabs)
                if (!string.IsNullOrWhiteSpace(p)) emptyOnlyOvenPrefabs.Add(p.Trim().ToLowerInvariant());
            foreach (string p in settings.ElectricLightPrefabs)
                if (!string.IsNullOrWhiteSpace(p)) electricLightPrefabs.Add(p.Trim().ToLowerInvariant());
            foreach (string p in settings.BlockedLightPrefabs)
                if (!string.IsNullOrWhiteSpace(p)) blockedLightPrefabs.Add(p.Trim().ToLowerInvariant());
            foreach (string lbl in settings.OrdinaryChatLabels)
                if (!string.IsNullOrWhiteSpace(lbl)) ordinaryLabels.Add(lbl.Trim());
            foreach (string sn in settings.RocketLauncherShortnames)
                if (!string.IsNullOrWhiteSpace(sn)) rocketLauncherShortnames.Add(sn.Trim());
        }

        private void LoadStore()
        {
            storeLoadFailed = false;
            store = null;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                try
                {
                    store = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                    if (store == null)
                    {
                        storeLoadFailed = true;
                        PrintError("CatPrivileges data file exists but deserialized to null; write-back locked to protect original save.");
                    }
                }
                catch (Exception ex)
                {
                    storeLoadFailed = true;
                    PrintError("Failed reading existing CatPrivileges data; write-back locked to protect original save: " + ex.Message);
                }
            }

            if (store == null) store = new StoreData();
            if (store.Players == null) store.Players = new Dictionary<ulong, PlayerPrivilegeData>();
            if (store.FreeElectricLightIds == null) store.FreeElectricLightIds = new HashSet<ulong>();
            if (store.FreeFuelLightIds == null) store.FreeFuelLightIds = new HashSet<ulong>();

            foreach (var kv in store.Players)
            {
                if (kv.Value == null) continue;
                if (kv.Value.PermanentIds == null) kv.Value.PermanentIds = new HashSet<string>(StringComparer.Ordinal);
                if (kv.Value.WipeIds == null) kv.Value.WipeIds = new HashSet<string>(StringComparer.Ordinal);
                if (kv.Value.WipePaid == null) kv.Value.WipePaid = new Dictionary<string, double>(StringComparer.Ordinal);
                if (kv.Value.Toggles == null) kv.Value.Toggles = new Dictionary<string, bool>(StringComparer.Ordinal);
                if (kv.Value.WornTitleId == null) kv.Value.WornTitleId = string.Empty;
            }
        }

        private void SaveStore(bool force)
        {
            if (storeLoadFailed || store == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, store);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save CatPrivileges data: " + ex.Message);
            }
        }

        private void ReconcileWipeState()
        {
            if (storeLoadFailed || store == null) return;
            string currentWipe = SaveRestore.WipeId ?? string.Empty;
            bool initialized = !string.IsNullOrEmpty(store.WipeId) || store.Seed != 0 || store.WorldSize != 0;
            bool sameWipe = initialized
                && store.WipeId == currentWipe
                && store.Seed == World.Seed
                && store.WorldSize == World.Size;

            if (!initialized)
            {
                store.WipeId = currentWipe;
                store.Seed = World.Seed;
                store.WorldSize = World.Size;
                dirty = true;
            }
            else if (!sameWipe)
            {
                HandleWipeReset();
            }

            foreach (ulong uid in store.Players.Keys)
            {
                SyncExternalPermissions(uid);
            }
        }

        private void HandleWipeReset()
        {
            int clearedRentals = 0;
            foreach (var kv in store.Players)
            {
                PlayerPrivilegeData prof = kv.Value;
                if (prof == null) continue;
                if (prof.WipeIds.Count > 0 || prof.WipePaid.Count > 0)
                {
                    clearedRentals += prof.WipeIds.Count;
                    prof.WipeIds.Clear();
                    prof.WipePaid.Clear();
                }
                SyncExternalPermissions(kv.Key);
            }

            store.FreeElectricLightIds.Clear();
            store.FreeFuelLightIds.Clear();
            store.WipeId = SaveRestore.WipeId ?? string.Empty;
            store.Seed = World.Seed;
            store.WorldSize = World.Size;
            dirty = true;
            SaveStore(true);
            Puts($"New wipe detected: expired {clearedRentals} single-wipe privilege rental(s); all permanent privileges preserved.");
        }

        private PlayerPrivilegeData GetOrCreateProfile(ulong userId, string name = null)
        {
            if (!store.Players.TryGetValue(userId, out PlayerPrivilegeData prof) || prof == null)
            {
                prof = new PlayerPrivilegeData();
                store.Players[userId] = prof;
                dirty = true;
            }
            if (!string.IsNullOrEmpty(name) && prof.Name != name)
            {
                prof.Name = name;
                dirty = true;
            }
            return prof;
        }

        private bool HasPrivilege(ulong userId, string itemId)
        {
            if (store == null || !store.Players.TryGetValue(userId, out PlayerPrivilegeData prof) || prof == null)
            {
                return false;
            }
            return prof.PermanentIds.Contains(itemId) || prof.WipeIds.Contains(itemId);
        }

        private bool HasPermanent(ulong userId, string itemId)
        {
            if (store == null || !store.Players.TryGetValue(userId, out PlayerPrivilegeData prof) || prof == null)
            {
                return false;
            }
            return prof.PermanentIds.Contains(itemId);
        }

        private bool IsToggleEnabled(ulong userId, string toggleKey, bool defaultValue = true)
        {
            if (store == null || !store.Players.TryGetValue(userId, out PlayerPrivilegeData prof) || prof == null)
            {
                return defaultValue;
            }
            return prof.Toggles.TryGetValue(toggleKey, out bool val) ? val : defaultValue;
        }

        private void SyncExternalPermissions(ulong userId)
        {
            if (managedExternalPermissions.Count == 0) return;
            string uidStr = userId.ToString(CultureInfo.InvariantCulture);

            // Compute desired set of managed external permissions
            var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PrivilegeItemConfig item in itemsById.Values)
            {
                if (string.IsNullOrWhiteSpace(item.GrantPermission)) continue;
                if (HasPrivilege(userId, item.Id))
                {
                    desired.Add(item.GrantPermission);
                }
            }

            foreach (string perm in managedExternalPermissions)
            {
                bool shouldHave = desired.Contains(perm);
                bool hasNow = permission.UserHasPermission(uidStr, perm);
                if (shouldHave && !hasNow)
                {
                    permission.GrantUserPermission(uidStr, perm, null);
                }
                else if (!shouldHave && hasNow)
                {
                    permission.RevokeUserPermission(uidStr, perm);
                }
            }
        }

        #endregion

        #region Player Connection, Titles & Broadcasts

        private void OnPlayerConnected(BasePlayer player)
        {
            if (!ready || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            if (store.Players.TryGetValue(player.userID, out PlayerPrivilegeData prof) && prof != null)
            {
                if (prof.Name != player.displayName)
                {
                    prof.Name = player.displayName;
                    dirty = true;
                }
                SyncExternalPermissions(player.userID);
                SyncHeldRocketLauncher(player);

                if (prof.PermanentIds.Contains(PrivTitlePatron))
                {
                    double now = Time.realtimeSinceStartupAsDouble;
                    if (!lastPatronJoinBroadcastAt.TryGetValue(player.userID, out double lastAt) ||
                        now - lastAt >= settings.PatronJoinBroadcastCooldownSeconds)
                    {
                        lastPatronJoinBroadcastAt[player.userID] = now;
                        string patronName = player.displayName;
                        timer.Once(3f, () =>
                        {
                            if (!ready) return;
                            BroadcastLocalized("BroadcastPatronJoin", patronName);
                        });
                    }
                }
            }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            openPanelTab.Remove(player.userID);
            panelNotices.Remove(player.userID);
            instantCraftActive.Remove(player.userID);
            uiThrottle.Remove(player.userID);
            lastLightAllAt.Remove(player.userID);
            lastCombatHitAt.Remove(player.userID);
            lastPortableUseAt.Remove(player.userID);
            StopRocketBurst(player.userID);
            ClearVirtualWorkbench(player.userID);
            if (portableByOwner.TryGetValue(player.userID, out PortableSession sess))
            {
                ClosePortableSession(sess, true);
            }
        }

        private void OnEntityDeath(BasePlayer player, HitInfo info)
        {
            if (player == null || player.IsNpc) return;
            StopRocketBurst(player.userID);
            ClearVirtualWorkbench(player.userID);
            if (portableByOwner.TryGetValue(player.userID, out PortableSession sess))
            {
                ClosePortableSession(sess, true);
            }
        }

        private void RegisterBetterChatTitle()
        {
            if (BetterChat != null && BetterChat.IsLoaded)
            {
                BetterChat.Call("API_RegisterThirdPartyTitle", this, new Func<IPlayer, string>(GetChatTitle));
            }
        }

        private string GetChatTitle(IPlayer player)
        {
            if (!ready || !settings.Enabled || player == null) return string.Empty;
            if (!ulong.TryParse(player.Id, NumberStyles.None, CultureInfo.InvariantCulture, out ulong uid)) return string.Empty;
            if (!store.Players.TryGetValue(uid, out PlayerPrivilegeData prof) || prof == null) return string.Empty;
            if (string.IsNullOrEmpty(prof.WornTitleId) || !prof.PermanentIds.Contains(prof.WornTitleId)) return string.Empty;
            if (!itemsById.TryGetValue(prof.WornTitleId, out PrivilegeItemConfig item)) return string.Empty;

            string titleText = MsgById(player.Id, "Title." + item.Id);
            string color = string.IsNullOrEmpty(item.TitleColor) ? "#F5C97A" : item.TitleColor;
            return "[" + color + "][" + titleText + "][/#]";
        }

        private object OnBetterChat(Dictionary<string, object> message)
        {
            if (!ready || !settings.Enabled || message == null || ordinaryLabels.Count == 0) return null;

            object rawPlayer;
            IPlayer iplayer = message.TryGetValue("Player", out rawPlayer) ? rawPlayer as IPlayer : null;
            if (iplayer == null || iplayer.IsAdmin) return null;
            if (!ulong.TryParse(iplayer.Id, NumberStyles.None, CultureInfo.InvariantCulture, out ulong uid)) return null;
            if (!store.Players.TryGetValue(uid, out PlayerPrivilegeData prof) || prof == null) return null;
            if (string.IsNullOrEmpty(prof.WornTitleId) || !prof.PermanentIds.Contains(prof.WornTitleId)) return null;

            object rawTitles;
            var titles = message.TryGetValue("Titles", out rawTitles) ? rawTitles as List<string> : null;
            if (titles == null || titles.Count == 0) return null;

            for (int i = titles.Count - 1; i >= 0; i--)
            {
                string plain = ChatFormatRegex.Replace(titles[i] ?? string.Empty, string.Empty);
                if (ordinaryLabels.Contains(plain))
                {
                    titles.RemoveAt(i);
                }
            }
            return message;
        }

        private void BroadcastLocalized(string key, params object[] args)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected) continue;
                SendReply(p, Msg(p, key, args));
            }
        }

        private void BroadcastPermanentPurchase(BasePlayer buyer, PrivilegeItemConfig item, double paidAmount)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected) continue;
                string itemName = Msg(p, "Item." + item.Id + ".Name");
                SendReply(p, Msg(p, "BroadcastPermanent", buyer.displayName, CoinText(p, paidAmount), itemName));
            }
        }

        #endregion

        #region Privilege 1: Rocket Launcher Capacity (+1 to +4)

        private int GetRocketExtraCapacity(ulong userId)
        {
            int bonus = 0;
            if (HasPrivilege(userId, PrivRocket4)) bonus = Math.Max(bonus, itemsById.TryGetValue(PrivRocket4, out var i4) ? i4.ValueInt : 4);
            else if (HasPrivilege(userId, PrivRocket3)) bonus = Math.Max(bonus, itemsById.TryGetValue(PrivRocket3, out var i3) ? i3.ValueInt : 3);
            else if (HasPrivilege(userId, PrivRocket2)) bonus = Math.Max(bonus, itemsById.TryGetValue(PrivRocket2, out var i2) ? i2.ValueInt : 2);
            else if (HasPrivilege(userId, PrivRocket1)) bonus = Math.Max(bonus, itemsById.TryGetValue(PrivRocket1, out var i1) ? i1.ValueInt : 1);
            return bonus;
        }

        private void OnActiveItemChanged(BasePlayer player, Item oldItem, Item newItem)
        {
            if (!ready || !settings.Enabled || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            if (newItem?.GetHeldEntity() is BaseLauncher launcher)
            {
                ApplyRocketCapacity(launcher, player);
            }
        }

        private void OnWeaponReload(BaseProjectile weapon, BasePlayer player)
        {
            if (!ready || !settings.Enabled || !(weapon is BaseLauncher launcher) || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            ApplyRocketCapacity(launcher, player);
        }

        private object OnMagazineReload(BaseProjectile weapon, IAmmoContainer ammoSource, BasePlayer player)
        {
            if (ready && settings.Enabled && weapon is BaseLauncher launcher && player != null && !player.IsNpc && player.userID.IsSteamId())
            {
                ApplyRocketCapacity(launcher, player);
            }
            return null;
        }

        private void SyncHeldRocketLauncher(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            if (player.GetActiveItem()?.GetHeldEntity() is BaseLauncher launcher)
            {
                ApplyRocketCapacity(launcher, player);
            }
        }

        private bool IsSupportedRocketLauncher(string shortname)
        {
            return !string.IsNullOrEmpty(shortname) && rocketLauncherShortnames.Contains(shortname);
        }

        private void ApplyRocketCapacity(BaseLauncher launcher, BasePlayer player)
        {
            if (launcher?.primaryMagazine == null) return;
            Item ownerItem = launcher.GetItem();
            string shortname = ownerItem?.info?.shortname ?? string.Empty;
            if (!IsSupportedRocketLauncher(shortname)) return;

            int vanillaCap = Math.Max(1, launcher.primaryMagazine.definition.builtInSize);
            int targetCap = vanillaCap + GetRocketExtraCapacity(player.userID);
            // Never swallow already-loaded rockets if handed to someone with lower tier
            int safeCap = Math.Max(targetCap, launcher.primaryMagazine.contents);

            if (launcher.primaryMagazine.capacity != safeCap)
            {
                launcher.primaryMagazine.capacity = safeCap;
                launcher.SendNetworkUpdateImmediate();
            }
        }

        private string GetHighestOwnedRocketTierId(ulong userId)
        {
            if (HasPrivilege(userId, PrivRocket4)) return PrivRocket4;
            if (HasPrivilege(userId, PrivRocket3)) return PrivRocket3;
            if (HasPrivilege(userId, PrivRocket2)) return PrivRocket2;
            if (HasPrivilege(userId, PrivRocket1)) return PrivRocket1;
            return string.Empty;
        }

        private void StopRocketBurst(ulong userId)
        {
            if (activeRocketBurstTimers.TryGetValue(userId, out Timer existing))
            {
                existing?.Destroy();
                activeRocketBurstTimers.Remove(userId);
            }
        }

        private void OnRocketLaunched(BasePlayer player, BaseEntity entity)
        {
            if (!ready || !settings.Enabled || player == null || player.IsNpc || !player.userID.IsSteamId() || entity == null) return;

            int extraShots = GetRocketExtraCapacity(player.userID);
            if (extraShots <= 0) return;
            if (!IsToggleEnabled(player.userID, ToggleRocketBurst, true)) return;
            if (activeRocketBurstTimers.ContainsKey(player.userID)) return;

            Item activeItem = player.GetActiveItem();
            BaseLauncher launcher = activeItem?.GetHeldEntity() as BaseLauncher;
            if (launcher?.primaryMagazine == null) return;
            if (!IsSupportedRocketLauncher(activeItem.info?.shortname)) return;

            ItemDefinition ammoDef = launcher.primaryMagazine.ammoType;
            if (ammoDef == null) return;

            string rocketPrefab = entity.PrefabName;
            if (string.IsNullOrEmpty(rocketPrefab)) return;

            ServerProjectile firstProj = entity.GetComponent<ServerProjectile>();
            Vector3 firstVel = firstProj != null && firstProj.CurrentVelocity.sqrMagnitude > 1f
                ? firstProj.CurrentVelocity
                : (firstProj != null && firstProj.initialVelocity.sqrMagnitude > 1f
                    ? firstProj.initialVelocity
                    : player.eyes.HeadForward() * 18f);
            float launchSpeed = firstVel.magnitude;
            Vector3 lockedDir = firstVel.normalized;

            ItemId launcherUid = activeItem.uid;
            ulong uid = player.userID;
            float interval = Mathf.Clamp(settings.RocketBurstIntervalSeconds, 0.06f, 0.8f);
            float spread = Mathf.Clamp(settings.RocketBurstSpread, 0f, 0.08f);
            bool lockAim = settings.RocketBurstLockInitialAim;
            int remaining = extraShots;

            Timer burstTimer = null;
            burstTimer = timer.Repeat(interval, extraShots, () =>
            {
                remaining--;
                bool keepGoing = FireBurstFollowUpRocket(uid, launcherUid, ammoDef, rocketPrefab, lockedDir, launchSpeed, spread, lockAim);
                if (!keepGoing || remaining <= 0)
                {
                    StopRocketBurst(uid);
                }
            });
            activeRocketBurstTimers[uid] = burstTimer;
        }

        private bool FireBurstFollowUpRocket(ulong userId, ItemId launcherUid, ItemDefinition ammoDef, string rocketPrefab, Vector3 lockedDir, float launchSpeed, float spread, bool lockAim)
        {
            if (!ready || !settings.Enabled) return false;
            BasePlayer player = BasePlayer.FindByID(userId);
            if (player == null || !player.IsConnected || player.IsDead() || player.IsWounded()) return false;

            Item activeItem = player.GetActiveItem();
            if (activeItem == null || activeItem.uid != launcherUid || activeItem.isBroken) return false;
            BaseLauncher launcher = activeItem.GetHeldEntity() as BaseLauncher;
            if (launcher?.primaryMagazine == null || launcher.IsDestroyed) return false;

            // Consume 1 real rocket (prefer loaded magazine, fallback to inventory, then worn backpack)
            bool consumed = false;
            if (launcher.primaryMagazine.contents > 0 && launcher.primaryMagazine.ammoType == ammoDef)
            {
                launcher.primaryMagazine.contents--;
                launcher.SendNetworkUpdateImmediate();
                consumed = true;
            }
            else if (player.inventory != null && player.inventory.GetAmount(ammoDef.itemid) > 0)
            {
                consumed = player.inventory.Take(null, ammoDef.itemid, 1) >= 1;
            }
            else
            {
                ItemContainer wearBp = player.inventory?.GetBackpackWithInventory()?.contents;
                if (wearBp != null && wearBp.GetAmount(ammoDef.itemid, true) > 0)
                {
                    consumed = wearBp.Take(null, ammoDef.itemid, 1) >= 1;
                }
            }
            if (!consumed) return false;

            if (settings.RocketBurstConditionPerExtraShot > 0f)
            {
                activeItem.LoseCondition(settings.RocketBurstConditionPerExtraShot);
            }

            Vector3 baseDir = lockAim ? lockedDir : player.eyes.HeadForward();
            Vector3 dir = spread > 0f
                ? (baseDir + UnityEngine.Random.insideUnitSphere * spread).normalized
                : baseDir;
            Vector3 spawnPos = player.eyes.position + dir * 1.25f;

            BaseEntity rocket = GameManager.server.CreateEntity(rocketPrefab, spawnPos, Quaternion.LookRotation(dir));
            if (rocket == null) return false;

            rocket.creatorEntity = player;
            rocket.OwnerID = player.userID;

            ServerProjectile proj = rocket.GetComponent<ServerProjectile>();
            if (proj != null)
            {
                proj.ignoreEntity = player;
                proj.InitializeVelocity(dir * launchSpeed);
            }

            rocket.Spawn();
            launcher.SignalBroadcast(BaseEntity.Signal.Attack);
            return true;
        }

        #endregion

        #region Privilege 2 & 3: Portable Recycler (/rec) & Portable Repair Bench (/rep)

        private void OpenPortableBench(BasePlayer player, string kind)
        {
            if (!ready || !settings.Enabled || player == null || player.IsNpc || !player.IsConnected) return;

            string privId = kind == "recycler" ? PrivPortableRecycler : PrivPortableRepair;
            if (!HasPrivilege(player.userID, privId))
            {
                SendReply(player, Msg(player, "PortableNoPerm"));
                return;
            }

            if (player.IsDead() || player.IsWounded() || player.isMounted || player.IsSwimming() || !player.IsOnGround())
            {
                SendReply(player, Msg(player, "PortableUnavailable"));
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (settings.CombatBlockSeconds > 0f && lastCombatHitAt.TryGetValue(player.userID, out double hitAt))
            {
                double remainCombat = settings.CombatBlockSeconds - (now - hitAt);
                if (remainCombat > 0.05)
                {
                    SendReply(player, Msg(player, "PortableCombatBlock", Mathf.CeilToInt((float)remainCombat)));
                    return;
                }
            }

            if (settings.PortableCommandCooldownSeconds > 0f && lastPortableUseAt.TryGetValue(player.userID, out double lastUse))
            {
                double remainCd = settings.PortableCommandCooldownSeconds - (now - lastUse);
                if (remainCd > 0.05)
                {
                    SendReply(player, Msg(player, "PortableCooldown", Mathf.CeilToInt((float)remainCd)));
                    return;
                }
            }

            // Close any existing session first
            if (portableByOwner.TryGetValue(player.userID, out PortableSession existing))
            {
                ClosePortableSession(existing, true);
            }

            string prefab = kind == "recycler" ? RecyclerPrefab : RepairBenchPrefab;
            // Position within 3m RPC range (RepairBench requires IsVisible(3f); Recycler requires MaxDistance(3f))
            Vector3 spawnPos = kind == "recycler"
                ? player.transform.position + new Vector3(0f, -1.5f, 0f)
                : player.transform.position + new Vector3(0f, 0.1f, 0f);

            BaseEntity ent = GameManager.server.CreateEntity(prefab, spawnPos, Quaternion.identity);
            StorageContainer container = ent as StorageContainer;
            if (container == null)
            {
                ent?.Kill();
                return;
            }

            container.enableSaving = false;
            container.OwnerID = 0UL;
            container.isLockable = false;
            container.pickup.enabled = false;
            container.dropsLoot = false;
            container.Spawn();

            // Strip stability / ground destruction and colliders so it never blocks or self-destructs
            UnityEngine.Object.Destroy(container.GetComponent<DestroyOnGroundMissing>());
            UnityEngine.Object.Destroy(container.GetComponent<GroundWatch>());
            Collider[] colliders = container.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null) colliders[i].enabled = false;
            }

            var session = new PortableSession
            {
                OwnerId = player.userID,
                EntityNetId = container.net.ID.Value,
                Kind = kind,
                Container = container,
                Origin = player.transform.position
            };

            portableByOwner[player.userID] = session;
            portableByEntity[session.EntityNetId] = session;
            lastPortableUseAt[player.userID] = now;

            if (portableMonitorTimer == null)
            {
                portableMonitorTimer = timer.Every(0.5f, TickPortableSessions);
            }

            player.EndLooting();
            NextTick(() =>
            {
                if (!ready || player == null || !player.IsConnected || player.IsDead())
                {
                    ClosePortableSession(session, true);
                    return;
                }
                if (session.Container == null || session.Container.IsDestroyed)
                {
                    ClosePortableSession(session, false);
                    return;
                }

                // Register operator on CatSkillTree so recycler bonus applies automatically
                if (session.Container is Recycler rec)
                {
                    Interface.CallHook("OnRecyclerToggle", rec, player);
                }

                if (!session.Container.PlayerOpenLoot(player, string.Empty, false))
                {
                    ClosePortableSession(session, true);
                }
            });
        }

        private void TickPortableSessions()
        {
            if (portableByOwner.Count == 0)
            {
                portableMonitorTimer?.Destroy();
                portableMonitorTimer = null;
                return;
            }

            var toClose = Pool.Get<List<PortableSession>>();
            foreach (PortableSession session in portableByOwner.Values)
            {
                BasePlayer owner = BasePlayer.FindByID(session.OwnerId);
                if (owner == null || !owner.IsConnected || owner.IsDead() ||
                    session.Container == null || session.Container.IsDestroyed ||
                    Vector3.Distance(owner.transform.position, session.Origin) > settings.PortableMaxWalkDistance)
                {
                    toClose.Add(session);
                }
            }

            for (int i = 0; i < toClose.Count; i++)
            {
                ClosePortableSession(toClose[i], true);
            }
            Pool.FreeUnmanaged(ref toClose);

            if (portableByOwner.Count == 0)
            {
                portableMonitorTimer?.Destroy();
                portableMonitorTimer = null;
            }
        }

        private void ClosePortableSession(PortableSession session, bool notifyReturn)
        {
            if (session == null) return;
            portableByOwner.Remove(session.OwnerId);
            portableByEntity.Remove(session.EntityNetId);

            BasePlayer owner = BasePlayer.FindByID(session.OwnerId);
            StorageContainer container = session.Container;
            if (container != null && !container.IsDestroyed)
            {
                if (container is Recycler rec && rec.IsOn())
                {
                    rec.StopRecycling();
                }

                int returnedStacks = 0;
                ItemContainer inv = container.inventory;
                if (inv?.itemList != null && inv.itemList.Count > 0)
                {
                    for (int i = inv.itemList.Count - 1; i >= 0; i--)
                    {
                        Item item = inv.itemList[i];
                        if (item == null || item.amount <= 0) continue;
                        returnedStacks++;
                        if (owner != null && owner.IsConnected && !owner.IsDead())
                        {
                            GiveItemSafely(owner, item);
                        }
                        else
                        {
                            item.Drop(session.Origin + Vector3.up * 0.4f, Vector3.up * 0.5f);
                        }
                    }
                }

                if (owner != null && owner.IsConnected && ReferenceEquals(owner.inventory?.loot?.entitySource, container))
                {
                    owner.EndLooting();
                }

                container.Kill();

                if (notifyReturn && returnedStacks > 0 && owner != null && owner.IsConnected)
                {
                    SendReply(owner, Msg(owner, "PortableReturned", returnedStacks));
                }
            }
        }

        private void OnPlayerLootEnd(PlayerLoot inventory)
        {
            if (portableByEntity.Count == 0 || inventory?.entitySource?.net == null) return;
            if (portableByEntity.TryGetValue(inventory.entitySource.net.ID.Value, out PortableSession session))
            {
                NextTick(() => ClosePortableSession(session, true));
            }
        }

        private object CanLootEntity(BasePlayer player, StorageContainer container)
        {
            if (portableByEntity.Count == 0 || container?.net == null) return null;
            if (!portableByEntity.TryGetValue(container.net.ID.Value, out PortableSession session)) return null;
            return player != null && player.userID == session.OwnerId ? (object)null : false;
        }

        private object CanPickupEntity(BasePlayer player, BaseEntity entity)
        {
            if (portableByEntity.Count == 0 || entity?.net == null) return null;
            return portableByEntity.ContainsKey(entity.net.ID.Value) ? (object)false : null;
        }

        private object canRemove(BasePlayer player, BaseEntity entity)
        {
            if (portableByEntity.Count == 0 || entity?.net == null) return null;
            return portableByEntity.ContainsKey(entity.net.ID.Value) ? (object)false : null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null) return null;

            if (portableByEntity.Count > 0 && entity.net != null && portableByEntity.ContainsKey(entity.net.ID.Value))
            {
                return true;
            }

            // Prevent burn decay on home-lighting candles (vanilla IsAlwaysOn requires Creative.alwaysOnEnabled)
            if (ready && settings != null && settings.Enabled &&
                entity is Candle burnCandle && info?.Initiator == burnCandle &&
                info.damageTypes != null && info.damageTypes.Has(DamageType.Decay) &&
                IsProtectedFreeFuelLight(burnCandle))
            {
                info.damageTypes.ScaleAll(0f);
                return true;
            }

            // Track recent real combat hits for portable bench combat cooldown
            if (settings != null && settings.CombatBlockSeconds > 0f && entity is BasePlayer victim && !victim.IsNpc && victim.userID.IsSteamId() && info != null)
            {
                DamageType maj = info.damageTypes.GetMajorityDamageType();
                if (maj != DamageType.Hunger && maj != DamageType.Thirst && maj != DamageType.Cold &&
                    maj != DamageType.Heat && maj != DamageType.Radiation && maj != DamageType.Decay &&
                    info.damageTypes.Total() >= 1f)
                {
                    lastCombatHitAt[victim.userID] = Time.realtimeSinceStartupAsDouble;
                }
            }
            return null;
        }

        private static void GiveItemSafely(BasePlayer player, Item item)
        {
            if (player?.inventory == null || item == null) return;
            if (player.inventory.GiveItem(item)) return;

            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
            if (wearBackpack != null && item.MoveToContainer(wearBackpack)) return;

            if (!item.IsRemoved() && item.amount > 0)
            {
                item.Drop(player.transform.position + Vector3.up * 0.25f, Vector3.up * 0.5f);
            }
        }

        #endregion

        #region Privilege 4: Instant Craft Exemption

        private void OnItemCraft(ItemCraftTask task, BasePlayer player, Item item)
        {
            if (!ready || !settings.Enabled || task == null || player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            if (!HasPrivilege(player.userID, PrivInstantCraft) || !IsToggleEnabled(player.userID, ToggleInstantCraft, true)) return;

            if (!HasSafeCraftSpace(player, task.blueprint, task.amount, (ulong)task.skinID))
            {
                SendReply(player, Msg(player, "InstantCraftFull"));
                return;
            }

            instantCraftActive.Add(player.userID);
            if (craftTimer == null)
            {
                craftTimer = timer.Every(0.05f, TickInstantCraft);
            }
        }

        private void TickInstantCraft()
        {
            if (!ready || instantCraftActive.Count == 0)
            {
                craftTimer?.Destroy();
                craftTimer = null;
                return;
            }

            idBuffer.Clear();
            foreach (ulong uid in instantCraftActive) idBuffer.Add(uid);

            for (int i = 0; i < idBuffer.Count; i++)
            {
                ulong uid = idBuffer[i];
                BasePlayer player = BasePlayer.FindByID(uid);
                ItemCrafter crafter = player?.inventory?.crafting;
                if (player == null || !player.IsConnected || player.IsDead() || crafter?.queue == null || crafter.queue.Count == 0 ||
                    !HasPrivilege(uid, PrivInstantCraft) || !IsToggleEnabled(uid, ToggleInstantCraft, true))
                {
                    instantCraftActive.Remove(uid);
                    continue;
                }

                int budget = settings.InstantCraftUnitsPerTick;
                while (budget > 0 && crafter.queue.Count > 0)
                {
                    ItemCraftTask head = crafter.queue.First.Value;
                    if (head == null || head.amount <= 0)
                    {
                        crafter.queue.RemoveFirst();
                        if (head != null)
                        {
                            Pool.Free(ref head);
                        }
                        continue;
                    }

                    if (!HasSafeCraftSpace(player, head.blueprint, head.amount, (ulong)head.skinID))
                    {
                        instantCraftActive.Remove(uid);
                        break;
                    }

                    if (FinishCraftingMethod != null)
                    {
                        FinishCraftingMethod.Invoke(crafter, new object[] { head });
                        if (head.amount <= 0 && crafter.queue.Count > 0 && ReferenceEquals(crafter.queue.First.Value, head))
                        {
                            crafter.queue.RemoveFirst();
                            Pool.Free(ref head);
                        }
                    }
                    else
                    {
                        head.endTime = Time.realtimeSinceStartup - 0.1f;
                        break;
                    }
                    budget--;
                }

                if (crafter.queue.Count == 0)
                {
                    instantCraftActive.Remove(uid);
                }
            }

            if (instantCraftActive.Count == 0)
            {
                craftTimer?.Destroy();
                craftTimer = null;
            }
        }

        private static bool HasSafeCraftSpace(BasePlayer player, ItemBlueprint bp, int craftCount, ulong skinId = 0UL)
        {
            if (player?.inventory == null || bp?.targetItem == null || craftCount <= 0) return false;
            int stackSize = Math.Max(1, bp.targetItem.stackable);
            long totalOutput = (long)bp.amountToCreate * craftCount;

            // Native ItemCrafter.FinishCrafting calls GiveItem with GiveItemOptions.None (main + belt ONLY, never worn backpacks!)
            int freeSlots = CountFreeSlots(player.inventory.containerMain) + CountFreeSlots(player.inventory.containerBelt);
            long partialRoom = CountPartialStackRoom(player.inventory.containerMain, bp.targetItem.itemid, stackSize, skinId)
                             + CountPartialStackRoom(player.inventory.containerBelt, bp.targetItem.itemid, stackSize, skinId);
            long totalCapacity = partialRoom + (long)freeSlots * stackSize;
            return totalCapacity >= totalOutput;
        }

        private static int CountFreeSlots(ItemContainer container)
        {
            if (container?.itemList == null) return 0;
            return Math.Max(0, container.capacity - container.itemList.Count);
        }

        private static long CountPartialStackRoom(ItemContainer container, int itemId, int stackSize, ulong skinId = 0UL)
        {
            if (container?.itemList == null || stackSize <= 1) return 0;
            long room = 0;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item it = container.itemList[i];
                if (it != null && it.info != null && it.info.itemid == itemId && it.skin == skinId && !it.hasCondition && it.amount < stackSize)
                {
                    room += stackSize - it.amount;
                }
            }
            return room;
        }

        #endregion

        #region Privilege 5: Perpetual Vehicle Engine (Zero Fuel)

        private BasePlayer ResolveVipVehicleDriver(EntityFuelSystem fuelSystem)
        {
            if (!ready || !settings.Enabled || fuelSystem == null) return null;
            StorageContainer fuelBox = fuelSystem.GetFuelContainer();
            if (fuelBox == null) return null;

            BaseEntity parent = fuelBox.GetParentEntity();
            BaseVehicle vehicle = parent as BaseVehicle ?? parent?.GetParentEntity() as BaseVehicle;
            if (vehicle == null) return null;

            BasePlayer driver = vehicle.GetDriver();
            if (driver == null || driver.IsNpc || !driver.userID.IsSteamId()) return null;
            return HasPrivilege(driver.userID, PrivVehicleNoFuel) ? driver : null;
        }

        private object OnFuelCheck(EntityFuelSystem fuelSystem)
        {
            return ResolveVipVehicleDriver(fuelSystem) != null ? (object)true : null;
        }

        private object OnFuelAmountCheck(EntityFuelSystem fuelSystem, Item fuel)
        {
            return ResolveVipVehicleDriver(fuelSystem) != null ? (object)Math.Max(1, fuel?.amount ?? 1) : null;
        }

        private object OnFuelConsume(EntityFuelSystem fuelSystem, Item fuel, int amount)
        {
            return ResolveVipVehicleDriver(fuelSystem) != null ? (object)false : null;
        }

        #endregion

        #region Privilege 6: Building-Wide Workbench

        private void TickBuildingWorkbenches()
        {
            if (!ready || !settings.Enabled) return;

            for (int i = 0; i < BasePlayer.activePlayerList.Count; i++)
            {
                BasePlayer player = BasePlayer.activePlayerList[i];
                if (player == null || player.IsNpc || !player.IsConnected || player.IsDead() || !player.userID.IsSteamId()) continue;

                bool eligible = HasPrivilege(player.userID, PrivBuildingWb) && IsToggleEnabled(player.userID, ToggleBuildingWb, true);
                if (!eligible)
                {
                    if (activeWbTriggers.ContainsKey(player.userID))
                    {
                        ClearVirtualWorkbench(player.userID);
                    }
                    continue;
                }

                BuildingPrivlidge tc = player.GetBuildingPrivilege();
                TriggerWorkbench bestTrigger = null;
                if (tc != null && !tc.IsDestroyed && tc.IsAuthed(player))
                {
                    BuildingManager.Building building = tc.GetBuilding();
                    if (building?.decayEntities != null)
                    {
                        int bestLevel = 0;
                        foreach (DecayEntity de in building.decayEntities)
                        {
                            Workbench wb = de as Workbench;
                            if (wb == null || wb.IsDestroyed || wb.WorkbenchTrigger == null) continue;
                            if (wb.Workbenchlevel > bestLevel)
                            {
                                bestLevel = wb.Workbenchlevel;
                                bestTrigger = wb.WorkbenchTrigger;
                                if (bestLevel >= 3) break;
                            }
                        }
                    }
                }

                activeWbTriggers.TryGetValue(player.userID, out TriggerWorkbench currentTrigger);
                if (bestTrigger == null)
                {
                    if (currentTrigger != null) ClearVirtualWorkbench(player.userID);
                    continue;
                }

                if (!ReferenceEquals(currentTrigger, bestTrigger))
                {
                    if (currentTrigger != null)
                    {
                        SafeLeaveTrigger(player, currentTrigger);
                    }
                    activeWbTriggers[player.userID] = bestTrigger;
                }

                int triggerCount = CountTriggerCopies(player, bestTrigger);
                int maxAllowed = IsPhysicallyNearBench(player, bestTrigger) ? 2 : 1;
                if (triggerCount == 0)
                {
                    player.EnterTrigger(bestTrigger);
                    player.SendActiveWorkbenchIfChanged();
                }
                else if (triggerCount > maxAllowed)
                {
                    RemoveTriggerCopies(player, bestTrigger, maxAllowed);
                    player.SendActiveWorkbenchIfChanged();
                }
                else if (!ReferenceEquals(currentTrigger, bestTrigger))
                {
                    player.SendActiveWorkbenchIfChanged();
                }
            }
        }

        private void ClearVirtualWorkbench(ulong userId)
        {
            if (!activeWbTriggers.TryGetValue(userId, out TriggerWorkbench trigger)) return;
            activeWbTriggers.Remove(userId);
            BasePlayer player = BasePlayer.FindByID(userId) ?? BasePlayer.FindSleeping(userId);
            if (player != null && trigger != null)
            {
                SafeLeaveTrigger(player, trigger);
                if (player.IsConnected)
                {
                    player.SendActiveWorkbenchIfChanged();
                }
            }
        }

        private static List<TriggerBase> GetEntityTriggers(BaseEntity entity)
        {
            return entity == null || EntityTriggersField == null
                ? null
                : EntityTriggersField.GetValue(entity) as List<TriggerBase>;
        }

        private static bool IsPhysicallyNearBench(BasePlayer player, TriggerWorkbench trigger)
        {
            return player != null && trigger != null &&
                   trigger.parentBench != null && !trigger.parentBench.IsDestroyed &&
                   Vector3.Distance(player.transform.position, trigger.parentBench.transform.position) <= 2.5f;
        }

        private static int CountTriggerCopies(BasePlayer player, TriggerWorkbench trigger)
        {
            if (player == null || trigger == null) return 0;
            List<TriggerBase> list = GetEntityTriggers(player);
            if (list == null || list.Count == 0) return 0;

            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], trigger)) count++;
            }
            return count;
        }

        private static int RemoveTriggerCopies(BasePlayer player, TriggerWorkbench trigger, int keepCount)
        {
            if (player == null || trigger == null) return 0;
            List<TriggerBase> list = GetEntityTriggers(player);
            if (list == null || list.Count == 0) return 0;

            int keepTarget = keepCount <= 0 ? 1 : keepCount;
            int kept = 0;
            int write = 0;
            for (int read = 0; read < list.Count; read++)
            {
                TriggerBase item = list[read];
                if (ReferenceEquals(item, trigger))
                {
                    if (kept < keepTarget)
                    {
                        list[write++] = item;
                        kept++;
                    }
                }
                else
                {
                    list[write++] = item;
                }
            }

            int removed = list.Count - write;
            if (removed > 0)
            {
                list.RemoveRange(write, removed);
            }

            if (keepCount <= 0 && kept > 0)
            {
                player.LeaveTrigger(trigger);
                removed++;
            }
            return removed;
        }

        private static void SafeLeaveTrigger(BasePlayer player, TriggerWorkbench trigger)
        {
            if (player == null || trigger == null) return;
            int keepCount = IsPhysicallyNearBench(player, trigger) ? 1 : 0;
            RemoveTriggerCopies(player, trigger, keepCount);
        }

        private void PurgeLeakedWorkbenchTriggers()
        {
            int totalPurged = 0;
            int affectedPlayers = 0;
            var seenKept = new HashSet<TriggerWorkbench>();

            PurgeLeakedWorkbenchTriggersForList(BasePlayer.activePlayerList, seenKept, ref totalPurged, ref affectedPlayers);
            PurgeLeakedWorkbenchTriggersForList(BasePlayer.sleepingPlayerList, seenKept, ref totalPurged, ref affectedPlayers);

            if (totalPurged > 0)
            {
                Puts($"CatPrivileges purged {totalPurged} leaked TriggerWorkbench entries across {affectedPlayers} player(s).");
            }
        }

        private void PurgeLeakedWorkbenchTriggersForList(
            ListHashSet<BasePlayer> players,
            HashSet<TriggerWorkbench> seenKept,
            ref int totalPurged,
            ref int affectedPlayers)
        {
            if (players == null) return;
            for (int p = 0; p < players.Count; p++)
            {
                BasePlayer player = players[p];
                if (player == null || player.IsNpc || !player.userID.IsSteamId()) continue;

                List<TriggerBase> list = GetEntityTriggers(player);
                if (list == null || list.Count == 0) continue;

                activeWbTriggers.TryGetValue(player.userID, out TriggerWorkbench activeTracked);
                seenKept.Clear();

                int write = 0;
                TriggerBase lastRemoved = null;
                for (int read = 0; read < list.Count; read++)
                {
                    TriggerBase item = list[read];
                    if (item is TriggerWorkbench wb)
                    {
                        bool valid = wb != null && wb.parentBench != null && !wb.parentBench.IsDestroyed;
                        bool keepAllowed = valid && (IsPhysicallyNearBench(player, wb) || ReferenceEquals(wb, activeTracked));
                        if (keepAllowed && seenKept.Add(wb))
                        {
                            list[write++] = item;
                        }
                        else
                        {
                            lastRemoved = item;
                        }
                    }
                    else
                    {
                        list[write++] = item;
                    }
                }

                int removed = list.Count - write;
                if (removed <= 0) continue;

                if (write == 0 && lastRemoved != null)
                {
                    list[0] = lastRemoved;
                    if (list.Count > 1)
                    {
                        list.RemoveRange(1, list.Count - 1);
                    }
                    player.LeaveTrigger(lastRemoved);
                }
                else
                {
                    list.RemoveRange(write, removed);
                }

                if (player.IsConnected)
                {
                    player.SendActiveWorkbenchIfChanged();
                }

                totalPurged += removed;
                affectedPlayers++;
            }
        }

        #endregion

        #region Privilege 7: Wire-Free & Fuel-Free Home Lighting (Strictly Excluding Plant Grow Lights)

        private bool IsPlantGrowLight(BaseEntity entity)
        {
            if (entity == null) return false;
            string prefab = (entity.PrefabName ?? string.Empty).ToLowerInvariant();
            if (blockedLightPrefabs.Contains(prefab)) return true;
            // Runtime engine guard: any CeilingLight affecting GrowableEntity is strictly blocked!
            if (entity is CeilingLight cl && cl.shouldAffectGrowables) return true;
            return false;
        }

        private bool IsSupportedFuelLight(BaseEntity entity)
        {
            if (entity == null || IsPlantGrowLight(entity)) return false;
            string prefab = (entity.PrefabName ?? string.Empty).ToLowerInvariant();
            return fuelLightPrefabs.Contains(prefab);
        }

        private bool IsSupportedEmptyOnlyOven(BaseEntity entity)
        {
            if (entity == null || IsPlantGrowLight(entity)) return false;
            string prefab = (entity.PrefabName ?? string.Empty).ToLowerInvariant();
            return emptyOnlyOvenPrefabs.Contains(prefab);
        }

        private bool IsSupportedElectricDecorLight(BaseEntity entity)
        {
            if (entity == null || IsPlantGrowLight(entity)) return false;
            string prefab = (entity.PrefabName ?? string.Empty).ToLowerInvariant();
            if (electricLightPrefabs.Contains(prefab)) return true;
            // Wall cabinet with built-in DLC bulb
            if (entity is ContainerIOEntity && prefab.Contains("wallcabinet")) return true;
            return false;
        }

        private static bool HasAnyWires(IOEntity io)
        {
            if (io == null) return false;
            if (io.inputs != null)
            {
                for (int i = 0; i < io.inputs.Length; i++)
                {
                    if (io.inputs[i]?.connectedTo != null && io.inputs[i].connectedTo.Get() != null)
                    {
                        return true;
                    }
                }
            }
            if (io.outputs != null)
            {
                for (int i = 0; i < io.outputs.Length; i++)
                {
                    if (io.outputs[i]?.connectedTo != null && io.outputs[i].connectedTo.Get() != null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static IOEntity ResolveLightIoEntity(BaseEntity entity)
        {
            if (entity is IOEntity direct) return direct;
            if (entity?.children != null)
            {
                for (int i = 0; i < entity.children.Count; i++)
                {
                    if (entity.children[i] is IOEntity childIo) return childIo;
                }
            }
            return null;
        }

        private bool IsProtectedFreeFuelLight(BaseEntity entity)
        {
            if (!ready || settings == null || !settings.Enabled || store == null) return false;
            if (entity == null || entity.IsDestroyed || entity.net == null || !IsSupportedFuelLight(entity)) return false;

            ulong netId = entity.net.ID.Value;
            if (store.FreeFuelLightIds.Contains(netId)) return true;

            if (entity.OwnerID != 0 && HasPrivilege(entity.OwnerID, PrivHomeLights))
            {
                store.FreeFuelLightIds.Add(netId);
                dirty = true;
                return true;
            }

            BuildingPrivlidge tc = entity.GetBuildingPrivilege();
            if (tc != null && !tc.IsDestroyed && tc.authorizedPlayers != null)
            {
                foreach (ulong authId in tc.authorizedPlayers)
                {
                    if (HasPrivilege(authId, PrivHomeLights))
                    {
                        store.FreeFuelLightIds.Add(netId);
                        dirty = true;
                        return true;
                    }
                }
            }

            return false;
        }

        private void OnLoseCondition(Item item, ref float amount)
        {
            if (!ready || settings == null || !settings.Enabled || amount <= 0f || item?.parent == null) return;
            if (!(item.parent.entityOwner is TorchDeployableLightSource holder)) return;
            if (IsProtectedFreeFuelLight(holder))
            {
                amount = 0f;
            }
        }

        private static bool IsOvenEmpty(BaseOven oven)
        {
            return oven?.inventory?.itemList == null || oven.inventory.itemList.Count == 0;
        }

        private bool CanControlLight(BasePlayer player, BaseEntity entity)
        {
            if (player == null || entity == null || entity.IsDestroyed) return false;
            BuildingPrivlidge tc = entity.GetBuildingPrivilege();
            if (tc != null && !tc.IsDestroyed)
            {
                return tc.IsAuthed(player);
            }
            return entity.OwnerID == player.userID || IsSameTeam(player.userID, entity.OwnerID);
        }

        private static bool IsSameTeam(ulong a, ulong b)
        {
            if (a == 0 || b == 0) return false;
            if (a == b) return true;
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(a);
            return team?.members != null && team.members.Contains(b);
        }

        private object OnOvenToggle(BaseOven oven, BasePlayer player)
        {
            if (!ready || !settings.Enabled || oven?.net == null || player == null || player.IsNpc || !player.userID.IsSteamId()) return null;

            bool isPureFuel = IsSupportedFuelLight(oven);
            bool isEmptyOven = !isPureFuel && IsSupportedEmptyOnlyOven(oven);
            if (!isPureFuel && !isEmptyOven) return null;

            if (!HasPrivilege(player.userID, PrivHomeLights)) return null;
            if (!CanControlLight(player, oven)) return null;

            // For campfires/fireplaces, ONLY allow free-light mode when completely empty (0 wood, 0 meat => 0 free charcoal/cooking!)
            if (isEmptyOven && !IsOvenEmpty(oven))
            {
                store.FreeFuelLightIds.Remove(oven.net.ID.Value);
                return null;
            }

            // If a pure fuel light actually has fuel inside and player turned it on manually, still keep it free if empty
            if (isPureFuel && !IsOvenEmpty(oven))
            {
                return null;
            }

            bool turnOn = !oven.IsOn();
            oven.StopCooking();
            oven.SetFlag(BaseEntity.Flags.On, turnOn);
            oven.SendNetworkUpdateImmediate();

            if (turnOn)
            {
                store.FreeFuelLightIds.Add(oven.net.ID.Value);
            }
            else
            {
                store.FreeFuelLightIds.Remove(oven.net.ID.Value);
            }
            dirty = true;
            return false;
        }

        private void OnEntityBuilt(Planner plan, GameObject go)
        {
            if (!ready || !settings.Enabled || plan == null || go == null) return;
            BasePlayer player = plan.GetOwnerPlayer();
            if (player == null || player.IsNpc || !player.userID.IsSteamId()) return;
            if (!HasPrivilege(player.userID, PrivHomeLights) || !IsToggleEnabled(player.userID, ToggleAutoLights, true)) return;

            BaseEntity entity = go.ToBaseEntity();
            if (entity == null || entity.IsDestroyed || entity.net == null) return;
            if (IsPlantGrowLight(entity)) return;

            if (entity is Candle candle && IsSupportedFuelLight(candle))
            {
                candle.Ignite(candle.transform.position);
                store.FreeFuelLightIds.Add(candle.net.ID.Value);
                dirty = true;
                return;
            }

            if (entity is TorchDeployableLightSource torchHolder && IsSupportedFuelLight(torchHolder))
            {
                store.FreeFuelLightIds.Add(torchHolder.net.ID.Value);
                dirty = true;
                return;
            }

            if (entity is BaseOven oven && IsSupportedFuelLight(oven) && IsOvenEmpty(oven))
            {
                NextTick(() =>
                {
                    if (!ready || oven == null || oven.IsDestroyed || oven.net == null || !IsOvenEmpty(oven)) return;
                    if (!CanControlLight(player, oven)) return;
                    oven.StopCooking();
                    oven.SetFlag(BaseEntity.Flags.On, true);
                    oven.SendNetworkUpdateImmediate();
                    store.FreeFuelLightIds.Add(oven.net.ID.Value);
                    dirty = true;
                });
                return;
            }

            if (IsSupportedElectricDecorLight(entity))
            {
                NextTick(() =>
                {
                    if (!ready || entity == null || entity.IsDestroyed || entity.net == null) return;
                    if (!CanControlLight(player, entity)) return;
                    SetFreeElectricLightState(entity, true);
                });
            }
        }

        private void OnHammerHit(BasePlayer player, HitInfo info)
        {
            if (!ready || !settings.Enabled || player == null || player.IsNpc || !player.userID.IsSteamId() || info?.HitEntity == null) return;
            if (!HasPrivilege(player.userID, PrivHomeLights)) return;

            BaseEntity target = info.HitEntity;
            if (IsPlantGrowLight(target)) return;
            if (!IsSupportedElectricDecorLight(target)) return;
            if (!CanControlLight(player, target)) return;

            IOEntity io = ResolveLightIoEntity(target);
            if (io == null || HasAnyWires(io)) return;

            bool nextState = !io.IsOn();
            if (SetFreeElectricLightState(target, nextState))
            {
                SendReply(player, Msg(player, "LightToggledOne", Msg(player, nextState ? "LightOn" : "LightOff")));
            }
        }

        private bool SetFreeElectricLightState(BaseEntity entity, bool turnOn)
        {
            if (entity == null || entity.IsDestroyed || entity.net == null || IsPlantGrowLight(entity)) return false;
            IOEntity io = ResolveLightIoEntity(entity);
            if (io == null || io.IsDestroyed || io.net == null) return false;
            if (HasAnyWires(io)) return false;

            // Visual power flags ONLY — never feed currentEnergy / UpdateOutputs so zero power leaks to passthrough!
            io.SetFlag(IOEntity.Flag_HasPower, turnOn);
            io.SetFlag(BaseEntity.Flags.On, turnOn);
            io.SendNetworkUpdateImmediate();

            if (!ReferenceEquals(io, entity))
            {
                entity.SetFlag(BaseEntity.Flags.On, turnOn);
                entity.SendNetworkUpdateImmediate();
            }

            if (turnOn)
            {
                store.FreeElectricLightIds.Add(entity.net.ID.Value);
            }
            else
            {
                store.FreeElectricLightIds.Remove(entity.net.ID.Value);
            }
            dirty = true;
            return true;
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null || store == null) return;
            ulong id = entity.net.ID.Value;
            if (store.FreeElectricLightIds.Remove(id) || store.FreeFuelLightIds.Remove(id))
            {
                dirty = true;
            }
            if (portableByEntity.TryGetValue(id, out PortableSession sess))
            {
                portableByOwner.Remove(sess.OwnerId);
                portableByEntity.Remove(id);
            }
        }

        private void RestoreSavedFreeLights()
        {
            if (store == null) return;

            if (store.FreeElectricLightIds.Count > 0)
            {
                var stale = new List<ulong>();
                foreach (ulong netId in store.FreeElectricLightIds)
                {
                    BaseEntity ent = BaseNetworkable.serverEntities.Find(new NetworkableId(netId)) as BaseEntity;
                    if (ent == null || ent.IsDestroyed || IsPlantGrowLight(ent) || !IsSupportedElectricDecorLight(ent))
                    {
                        stale.Add(netId);
                        continue;
                    }
                    IOEntity io = ResolveLightIoEntity(ent);
                    if (io == null || HasAnyWires(io))
                    {
                        stale.Add(netId);
                        continue;
                    }
                    io.SetFlag(IOEntity.Flag_HasPower, true);
                    io.SetFlag(BaseEntity.Flags.On, true);
                    io.SendNetworkUpdateImmediate();
                    if (!ReferenceEquals(io, ent))
                    {
                        ent.SetFlag(BaseEntity.Flags.On, true);
                        ent.SendNetworkUpdateImmediate();
                    }
                }
                for (int i = 0; i < stale.Count; i++)
                {
                    store.FreeElectricLightIds.Remove(stale[i]);
                    dirty = true;
                }
            }

            if (store.FreeFuelLightIds.Count > 0)
            {
                var stale = new List<ulong>();
                foreach (ulong netId in store.FreeFuelLightIds)
                {
                    BaseEntity ent = BaseNetworkable.serverEntities.Find(new NetworkableId(netId)) as BaseEntity;
                    if (ent == null || ent.IsDestroyed)
                    {
                        stale.Add(netId);
                        continue;
                    }
                    if (ent is BaseOven oven && IsOvenEmpty(oven) && (IsSupportedFuelLight(oven) || IsSupportedEmptyOnlyOven(oven)))
                    {
                        oven.StopCooking();
                        oven.SetFlag(BaseEntity.Flags.On, true);
                        oven.SendNetworkUpdateImmediate();
                    }
                    else if (ent is Candle candle && IsSupportedFuelLight(candle))
                    {
                        candle.Ignite(candle.transform.position);
                    }
                    else if (ent is TorchDeployableLightSource torchHolder && IsSupportedFuelLight(torchHolder))
                    {
                        if (torchHolder.CanIgnite())
                        {
                            torchHolder.Ignite(torchHolder.transform.position);
                        }
                    }
                    else
                    {
                        stale.Add(netId);
                    }
                }
                for (int i = 0; i < stale.Count; i++)
                {
                    store.FreeFuelLightIds.Remove(stale[i]);
                    dirty = true;
                }
            }
        }

        private void HandleLightCommand(BasePlayer player, string[] args)
        {
            if (!ready || !settings.Enabled || player == null) return;
            if (!HasPrivilege(player.userID, PrivHomeLights))
            {
                SendReply(player, Msg(player, "LightNoPerm"));
                return;
            }

            if (args != null && args.Length > 0 && string.Equals(args[0], "all", StringComparison.OrdinalIgnoreCase))
            {
                float now = Time.realtimeSinceStartup;
                if (lastLightAllAt.TryGetValue(player.userID, out float lastAll) && now - lastAll < 1.5f)
                {
                    SendReply(player, Msg(player, "PortableCooldown", Mathf.CeilToInt(1.5f - (now - lastAll))));
                    return;
                }
                lastLightAllAt[player.userID] = now;

                BuildingPrivlidge tc = player.GetBuildingPrivilege();
                if (tc == null || tc.IsDestroyed || !tc.IsAuthed(player))
                {
                    SendReply(player, Msg(player, "LightNeedAuth"));
                    return;
                }

                var found = Pool.Get<List<BaseEntity>>();
                Vis.Entities(tc.transform.position, settings.HomeLightScanRadius, found);

                int onCount = 0;
                var candidates = new List<BaseEntity>();
                for (int i = 0; i < found.Count; i++)
                {
                    BaseEntity ent = found[i];
                    if (ent == null || ent.IsDestroyed || ent.net == null || IsPlantGrowLight(ent)) continue;
                    BuildingPrivlidge entTc = ent.GetBuildingPrivilege();
                    if (entTc != null && entTc.net != null && entTc.net.ID != tc.net.ID) continue;
                    if (!CanControlLight(player, ent)) continue;

                    if (IsSupportedElectricDecorLight(ent))
                    {
                        IOEntity io = ResolveLightIoEntity(ent);
                        if (io == null || HasAnyWires(io)) continue;
                        candidates.Add(ent);
                        if (io.IsOn()) onCount++;
                    }
                    else if (ent is BaseOven oven && IsOvenEmpty(oven) && (IsSupportedFuelLight(oven) || IsSupportedEmptyOnlyOven(oven)))
                    {
                        candidates.Add(ent);
                        if (oven.IsOn()) onCount++;
                    }
                    else if (ent is Candle c && IsSupportedFuelLight(c))
                    {
                        candidates.Add(ent);
                        if (c.IsOn()) onCount++;
                    }
                    else if (ent is TorchDeployableLightSource th && IsSupportedFuelLight(th) && th.HasFlag(TorchDeployableLightSource.HasTorch))
                    {
                        candidates.Add(ent);
                        if (th.IsOn()) onCount++;
                    }
                }
                Pool.FreeUnmanaged(ref found);

                bool turnOn = onCount < candidates.Count;
                int toggled = 0;
                for (int i = 0; i < candidates.Count; i++)
                {
                    BaseEntity ent = candidates[i];
                    if (IsSupportedElectricDecorLight(ent))
                    {
                        if (SetFreeElectricLightState(ent, turnOn)) toggled++;
                    }
                    else if (ent is BaseOven oven)
                    {
                        oven.StopCooking();
                        oven.SetFlag(BaseEntity.Flags.On, turnOn);
                        oven.SendNetworkUpdateImmediate();
                        if (turnOn) store.FreeFuelLightIds.Add(oven.net.ID.Value);
                        else store.FreeFuelLightIds.Remove(oven.net.ID.Value);
                        dirty = true;
                        toggled++;
                    }
                    else if (ent is Candle c)
                    {
                        if (turnOn)
                        {
                            c.Ignite(c.transform.position);
                            store.FreeFuelLightIds.Add(c.net.ID.Value);
                        }
                        else
                        {
                            c.SetFlag(BaseEntity.Flags.On, false);
                            c.UpdateInvokes();
                            store.FreeFuelLightIds.Remove(c.net.ID.Value);
                        }
                        dirty = true;
                        toggled++;
                    }
                    else if (ent is TorchDeployableLightSource th)
                    {
                        if (turnOn)
                        {
                            if (th.CanIgnite()) th.Ignite(th.transform.position);
                            store.FreeFuelLightIds.Add(th.net.ID.Value);
                        }
                        else
                        {
                            th.DoSplash(null, 10);
                            store.FreeFuelLightIds.Remove(th.net.ID.Value);
                        }
                        dirty = true;
                        toggled++;
                    }
                }

                SendReply(player, Msg(player, "LightToggledAll", toggled, Msg(player, turnOn ? "LightOn" : "LightOff")));
                return;
            }

            // Raycast targeted lamp
            if (!Physics.Raycast(player.eyes.HeadRay(), out RaycastHit hit, 8f))
            {
                SendReply(player, Msg(player, "LightUnsupported"));
                return;
            }

            BaseEntity target = hit.GetEntity();
            if (target == null || target.IsDestroyed)
            {
                SendReply(player, Msg(player, "LightUnsupported"));
                return;
            }

            if (IsPlantGrowLight(target))
            {
                SendReply(player, Msg(player, "LightBlockedGrow"));
                return;
            }

            if (!CanControlLight(player, target))
            {
                SendReply(player, Msg(player, "LightNeedAuth"));
                return;
            }

            if (IsSupportedElectricDecorLight(target))
            {
                IOEntity io = ResolveLightIoEntity(target);
                if (io == null || HasAnyWires(io))
                {
                    SendReply(player, Msg(player, "LightWired"));
                    return;
                }
                bool nextOn = !io.IsOn();
                if (SetFreeElectricLightState(target, nextOn))
                {
                    SendReply(player, Msg(player, "LightToggledOne", Msg(player, nextOn ? "LightOn" : "LightOff")));
                }
                return;
            }

            if (target is BaseOven targetOven && (IsSupportedFuelLight(targetOven) || IsSupportedEmptyOnlyOven(targetOven)))
            {
                if (!IsOvenEmpty(targetOven))
                {
                    SendReply(player, Msg(player, "LightUnsupported"));
                    return;
                }
                bool nextOn = !targetOven.IsOn();
                targetOven.StopCooking();
                targetOven.SetFlag(BaseEntity.Flags.On, nextOn);
                targetOven.SendNetworkUpdateImmediate();
                if (nextOn) store.FreeFuelLightIds.Add(targetOven.net.ID.Value);
                else store.FreeFuelLightIds.Remove(targetOven.net.ID.Value);
                dirty = true;
                SendReply(player, Msg(player, "LightToggledOne", Msg(player, nextOn ? "LightOn" : "LightOff")));
                return;
            }

            if (target is Candle targetCandle && IsSupportedFuelLight(targetCandle))
            {
                bool nextOn = !targetCandle.IsOn();
                if (nextOn)
                {
                    targetCandle.Ignite(targetCandle.transform.position);
                    store.FreeFuelLightIds.Add(targetCandle.net.ID.Value);
                }
                else
                {
                    targetCandle.SetFlag(BaseEntity.Flags.On, false);
                    targetCandle.UpdateInvokes();
                    store.FreeFuelLightIds.Remove(targetCandle.net.ID.Value);
                }
                dirty = true;
                SendReply(player, Msg(player, "LightToggledOne", Msg(player, nextOn ? "LightOn" : "LightOff")));
                return;
            }

            if (target is TorchDeployableLightSource targetHolder && IsSupportedFuelLight(targetHolder))
            {
                if (!targetHolder.HasFlag(TorchDeployableLightSource.HasTorch))
                {
                    SendReply(player, Msg(player, "LightUnsupported"));
                    return;
                }
                bool nextOn = !targetHolder.IsOn();
                if (nextOn)
                {
                    targetHolder.Ignite(targetHolder.transform.position);
                    store.FreeFuelLightIds.Add(targetHolder.net.ID.Value);
                }
                else
                {
                    targetHolder.DoSplash(null, 10);
                    store.FreeFuelLightIds.Remove(targetHolder.net.ID.Value);
                }
                dirty = true;
                SendReply(player, Msg(player, "LightToggledOne", Msg(player, nextOn ? "LightOn" : "LightOff")));
                return;
            }

            SendReply(player, Msg(player, "LightUnsupported"));
        }

        #endregion

        #region Purchase, Toggle & Title Logic

        private double QueryCoinBalance(ulong userId)
        {
            if (Economics == null || !Economics.IsLoaded) return 0.0;
            object raw = Economics.Call("Balance", userId.ToString(CultureInfo.InvariantCulture));
            return raw != null ? Convert.ToDouble(raw, CultureInfo.InvariantCulture) : 0.0;
        }

        private double ComputePermanentPrice(PlayerPrivilegeData prof, PrivilegeItemConfig item)
        {
            double basePerm = Math.Max(0.0, item.PermPrice);
            if (!settings.AllowSameWipeUpgradeToPermanent || prof == null) return basePerm;
            if (prof.WipeIds.Contains(item.Id) && prof.WipePaid.TryGetValue(item.Id, out double paid) && paid > 0.0)
            {
                return Math.Max(0.0, Math.Round(basePerm - paid, 2, MidpointRounding.AwayFromZero));
            }
            return basePerm;
        }

        private void HandlePurchase(BasePlayer player, string itemId, bool permanent)
        {
            if (!ready || !settings.Enabled)
            {
                panelNotices[player.userID] = Msg(player, "NoticeDisabled");
                return;
            }

            if (!itemsById.TryGetValue(itemId, out PrivilegeItemConfig item))
            {
                panelNotices[player.userID] = Msg(player, "NoticeNotFound");
                return;
            }

            PlayerPrivilegeData prof = GetOrCreateProfile(player.userID, player.displayName);
            if (prof.PermanentIds.Contains(item.Id))
            {
                panelNotices[player.userID] = Msg(player, "NoticeAlreadyPerm");
                return;
            }

            if (!permanent)
            {
                if (item.PermOnly || item.WipePrice <= 0.0)
                {
                    panelNotices[player.userID] = Msg(player, "NoticePermOnly");
                    return;
                }
                if (prof.WipeIds.Contains(item.Id))
                {
                    panelNotices[player.userID] = Msg(player, "NoticeAlreadyWipe");
                    return;
                }
            }

            // Prerequisite check
            if (!string.IsNullOrEmpty(item.PrereqId) && itemsById.TryGetValue(item.PrereqId, out PrivilegeItemConfig prereq))
            {
                if (permanent)
                {
                    if (!prof.PermanentIds.Contains(prereq.Id))
                    {
                        panelNotices[player.userID] = Msg(player, "NoticeNeedPrereqPerm", Msg(player, "Item." + prereq.Id + ".Name"));
                        return;
                    }
                }
                else
                {
                    if (!HasPrivilege(player.userID, prereq.Id))
                    {
                        panelNotices[player.userID] = Msg(player, "NoticeNeedPrereq", Msg(player, "Item." + prereq.Id + ".Name"));
                        return;
                    }
                }
            }

            double price = permanent ? ComputePermanentPrice(prof, item) : Math.Max(0.0, item.WipePrice);
            if (price > 0.0)
            {
                if (Economics == null || !Economics.IsLoaded)
                {
                    panelNotices[player.userID] = Msg(player, "NoticeEconDown");
                    return;
                }

                double balance = QueryCoinBalance(player.userID);
                if (balance + 1e-6 < price)
                {
                    panelNotices[player.userID] = Msg(player, "NoticeNoCoins",
                        CoinText(player, price),
                        BalanceText(player, balance));
                    return;
                }

                bool withdrawn = Economics.Call("Withdraw", player.userID.ToString(CultureInfo.InvariantCulture), price) is bool ok && ok;
                if (!withdrawn)
                {
                    panelNotices[player.userID] = Msg(player, "NoticeNoCoins",
                        CoinText(player, price),
                        BalanceText(player, balance));
                    return;
                }
            }

            if (permanent)
            {
                prof.PermanentIds.Add(item.Id);
                prof.WipeIds.Remove(item.Id);
                prof.WipePaid.Remove(item.Id);
                if (item.Tab == "titles")
                {
                    prof.WornTitleId = item.Id;
                }
            }
            else
            {
                prof.WipeIds.Add(item.Id);
                prof.WipePaid[item.Id] = price;
            }

            dirty = true;
            SaveStore(false);
            SyncExternalPermissions(player.userID);
            SyncHeldRocketLauncher(player);

            string itemName = Msg(player, "Item." + item.Id + ".Name");
            string priceStr = CoinText(player, price);
            panelNotices[player.userID] = Msg(player, permanent ? "NoticeBoughtPerm" : "NoticeBoughtWipe", itemName, priceStr);

            if (permanent && item.BroadcastOnPermanent)
            {
                BroadcastPermanentPurchase(player, item, price);
            }
        }

        private void HandleToggle(BasePlayer player, string toggleKey, string itemId)
        {
            if (!HasPrivilege(player.userID, itemId)) return;
            PlayerPrivilegeData prof = GetOrCreateProfile(player.userID, player.displayName);
            bool next = !IsToggleEnabled(player.userID, toggleKey, true);
            prof.Toggles[toggleKey] = next;
            dirty = true;

            if (toggleKey == ToggleBuildingWb && !next)
            {
                ClearVirtualWorkbench(player.userID);
            }
            else if (toggleKey == ToggleInstantCraft && !next)
            {
                instantCraftActive.Remove(player.userID);
            }

            panelNotices[player.userID] = Msg(player, "NoticeToggled",
                Msg(player, "Item." + itemId + ".Name"),
                ToggleLabel(player, toggleKey, next));
        }

        private string ToggleLabel(BasePlayer player, string key, bool on)
        {
            if (key == ToggleAutoLights) return Msg(player, on ? "UiBtnAutoOn" : "UiBtnAutoOff");
            return Msg(player, on ? "UiBtnToggleOn" : "UiBtnToggleOff");
        }

        private void HandleWearTitle(BasePlayer player, string titleId)
        {
            PlayerPrivilegeData prof = GetOrCreateProfile(player.userID, player.displayName);
            if (!prof.PermanentIds.Contains(titleId)) return;

            if (prof.WornTitleId == titleId)
            {
                prof.WornTitleId = string.Empty;
                panelNotices[player.userID] = Msg(player, "NoticeTitleHidden");
            }
            else
            {
                prof.WornTitleId = titleId;
                panelNotices[player.userID] = Msg(player, "NoticeTitleWorn", Msg(player, "Title." + titleId));
            }
            dirty = true;
        }

        #endregion

        #region Chat & Console Commands

        [ChatCommand("vip")]
        private void CmdVip(BasePlayer player, string command, string[] args)
        {
            OpenVipPanel(player, openPanelTab.TryGetValue(player.userID, out string tab) ? tab : "combat");
        }

        [ChatCommand("perm")]
        private void CmdPerm(BasePlayer player, string command, string[] args)
        {
            OpenVipPanel(player, openPanelTab.TryGetValue(player.userID, out string tab) ? tab : "combat");
        }

        [ChatCommand("rec")]
        private void CmdPortableRecycler(BasePlayer player, string command, string[] args)
        {
            OpenPortableBench(player, "recycler");
        }

        [ChatCommand("rep")]
        private void CmdPortableRepair(BasePlayer player, string command, string[] args)
        {
            OpenPortableBench(player, "repair");
        }

        [ChatCommand("light")]
        private void CmdLight(BasePlayer player, string command, string[] args)
        {
            HandleLightCommand(player, args);
        }

        [HookMethod("OpenPanel")]
        public void OpenPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            OpenVipPanel(player, openPanelTab.TryGetValue(player.userID, out string tab) ? tab : "combat");
        }

        [ConsoleCommand("catvip.ui")]
        private void CmdUiAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsConnected || arg.Args == null || arg.Args.Length == 0) return;

            float now = Time.realtimeSinceStartup;
            if (uiThrottle.TryGetValue(player.userID, out float lastUi) && now - lastUi < 0.2f) return;
            uiThrottle[player.userID] = now;

            string action = arg.GetString(0);
            if (action == "close")
            {
                openPanelTab.Remove(player.userID);
                panelNotices.Remove(player.userID);
                CuiHelper.DestroyUi(player, PanelUi);
                return;
            }

            if (action == "tab" && arg.Args.Length >= 2)
            {
                string nextTab = arg.GetString(1);
                if (itemsByTab.ContainsKey(nextTab))
                {
                    panelNotices.Remove(player.userID);
                    OpenVipPanel(player, nextTab);
                }
                return;
            }

            if (action == "buy" && arg.Args.Length >= 3)
            {
                string itemId = arg.GetString(1);
                bool permanent = arg.GetString(2) == "perm";
                HandlePurchase(player, itemId, permanent);
                OpenVipPanel(player, openPanelTab.TryGetValue(player.userID, out string tab) ? tab : "combat");
                return;
            }

            if (action == "toggle" && arg.Args.Length >= 3)
            {
                HandleToggle(player, arg.GetString(1), arg.GetString(2));
                OpenVipPanel(player, openPanelTab.TryGetValue(player.userID, out string tab) ? tab : "combat");
                return;
            }

            if (action == "wear" && arg.Args.Length >= 2)
            {
                HandleWearTitle(player, arg.GetString(1));
                OpenVipPanel(player, "titles");
                return;
            }

            if (action == "open" && arg.Args.Length >= 2)
            {
                string target = arg.GetString(1);
                openPanelTab.Remove(player.userID);
                CuiHelper.DestroyUi(player, PanelUi);
                if (target == "recycler" || target == "repair")
                {
                    OpenPortableBench(player, target);
                }
                else if (target == "light")
                {
                    HandleLightCommand(player, new[] { "all" });
                }
            }
        }

        [ConsoleCommand("catvip.status")]
        private void CmdAdminStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            int permTotal = 0;
            int wipeTotal = 0;
            foreach (PlayerPrivilegeData prof in store.Players.Values)
            {
                if (prof == null) continue;
                permTotal += prof.PermanentIds.Count;
                wipeTotal += prof.WipeIds.Count;
            }
            arg.ReplyWith($"CatPrivileges ready={ready} enabled={settings.Enabled} catalog={itemsById.Count} profiles={store.Players.Count} permGrants={permTotal} wipeGrants={wipeTotal} activePortables={portableByOwner.Count} activeWbTriggers={activeWbTriggers.Count} freeElectricLights={store.FreeElectricLightIds.Count} freeFuelLights={store.FreeFuelLightIds.Count} wipe={store.WipeId}");
        }

        [ConsoleCommand("catvip.inspect")]
        private void CmdAdminInspect(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            if (arg.Args == null || arg.Args.Length < 1 || !ulong.TryParse(arg.GetString(0), NumberStyles.None, CultureInfo.InvariantCulture, out ulong uid))
            {
                arg.ReplyWith("Usage: catvip.inspect <steamId>");
                return;
            }
            if (!store.Players.TryGetValue(uid, out PlayerPrivilegeData prof) || prof == null)
            {
                arg.ReplyWith($"No privilege profile for {uid}.");
                return;
            }
            arg.ReplyWith($"Player {uid} ({prof.Name}): perm=[{string.Join(",", prof.PermanentIds)}] wipe=[{string.Join(",", prof.WipeIds)}] title={prof.WornTitleId}");
        }

        [ConsoleCommand("catvip.grant")]
        private void CmdAdminGrant(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            if (arg.Args == null || arg.Args.Length < 3 || !ulong.TryParse(arg.GetString(0), NumberStyles.None, CultureInfo.InvariantCulture, out ulong uid))
            {
                arg.ReplyWith("Usage: catvip.grant <steamId> <itemId> <wipe|perm>");
                return;
            }
            string itemId = arg.GetString(1);
            string mode = arg.GetString(2).ToLowerInvariant();
            if (!itemsById.TryGetValue(itemId, out PrivilegeItemConfig item))
            {
                arg.ReplyWith("Unknown itemId: " + itemId);
                return;
            }

            PlayerPrivilegeData prof = GetOrCreateProfile(uid);
            if (mode == "perm")
            {
                prof.PermanentIds.Add(itemId);
                prof.WipeIds.Remove(itemId);
                prof.WipePaid.Remove(itemId);
            }
            else if (mode == "wipe")
            {
                prof.WipeIds.Add(itemId);
            }
            else
            {
                arg.ReplyWith("Mode must be wipe or perm.");
                return;
            }

            dirty = true;
            SaveStore(false);
            SyncExternalPermissions(uid);
            BasePlayer online = BasePlayer.FindByID(uid);
            if (online != null) SyncHeldRocketLauncher(online);
            arg.ReplyWith($"Granted {itemId} ({mode}) to {uid}.");
        }

        [ConsoleCommand("catvip.revoke")]
        private void CmdAdminRevoke(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            if (arg.Args == null || arg.Args.Length < 2 || !ulong.TryParse(arg.GetString(0), NumberStyles.None, CultureInfo.InvariantCulture, out ulong uid))
            {
                arg.ReplyWith("Usage: catvip.revoke <steamId> <itemId>");
                return;
            }
            string itemId = arg.GetString(1);
            if (!store.Players.TryGetValue(uid, out PlayerPrivilegeData prof) || prof == null)
            {
                arg.ReplyWith("No profile for " + uid);
                return;
            }
            prof.PermanentIds.Remove(itemId);
            prof.WipeIds.Remove(itemId);
            prof.WipePaid.Remove(itemId);
            if (prof.WornTitleId == itemId) prof.WornTitleId = string.Empty;
            dirty = true;
            SaveStore(false);
            SyncExternalPermissions(uid);
            BasePlayer online = BasePlayer.FindByID(uid);
            if (online != null) SyncHeldRocketLauncher(online);
            arg.ReplyWith($"Revoked {itemId} from {uid}.");
        }

        #endregion

        #region CUI Panel (/vip)

        private void OpenVipPanel(BasePlayer player, string tab)
        {
            if (!ready || player == null || !player.IsConnected) return;
            if (!itemsByTab.ContainsKey(tab)) tab = "combat";
            openPanelTab[player.userID] = tab;

            PlayerPrivilegeData prof = GetOrCreateProfile(player.userID, player.displayName);
            double balance = QueryCoinBalance(player.userID);
            string balStr = BalanceText(player, balance);

            var ui = new CuiElementContainer();

            // Dimmed backdrop
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, "Overlay", PanelUi);

            // Click-outside close
            ui.Add(new CuiButton
            {
                Button = { Command = "catvip.ui close", Color = "0 0 0 0" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, PanelUi);

            // Main window (860 x 590 centered) with Gruvbox 1px sharp frame
            const string frame = PanelUi + ".Frame";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-431 -296", OffsetMax = "431 296" }
            }, PanelUi, frame);

            const string win = PanelUi + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, frame, win);

            // Top brass accent line
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorGoldBar },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -3", OffsetMax = "0 0" }
            }, win);

            // Header bar
            const string hdr = win + ".Hdr";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorHeader },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -62", OffsetMax = "0 -3" }
            }, win, hdr);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiTitle"), FontSize = 16, Align = TextAnchor.MiddleLeft, Color = ColorGoldText },
                RectTransform = { AnchorMin = "0 0.42", AnchorMax = "0.62 1", OffsetMin = "18 0", OffsetMax = "0 -2" }
            }, hdr);

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiSubtitle"), FontSize = 11, Align = TextAnchor.MiddleLeft, Color = ColorMuted },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0.62 0.46", OffsetMin = "18 4", OffsetMax = "0 0" }
            }, hdr);

            // Balance pill
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorWell },
                RectTransform = { AnchorMin = "0.62 0.16", AnchorMax = "0.88 0.84" }
            }, hdr, hdr + ".Bal");

            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "UiBalance", balStr) + "  |  " + Msg(player, "UiOwnedCount", prof.PermanentIds.Count, prof.WipeIds.Count), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = ColorTitle },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, hdr + ".Bal");

            // Close button
            ui.Add(new CuiButton
            {
                Button = { Command = "catvip.ui close", Color = "0.42 0.17 0.14 0.95" },
                RectTransform = { AnchorMin = "0.90 0.20", AnchorMax = "0.98 0.80" },
                Text = { Text = Msg(player, "UiClose"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = ColorTitle }
            }, hdr);

            // Tab bar (4 equal tabs)
            const string tabBar = win + ".Tabs";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorWell },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "14 -102", OffsetMax = "-14 -70" }
            }, win, tabBar);

            string[] tabLabels =
            {
                Msg(player, "UiTabCombat"),
                Msg(player, "UiTabPortable"),
                Msg(player, "UiTabHome"),
                Msg(player, "UiTabTitles")
            };

            for (int i = 0; i < TabOrder.Length; i++)
            {
                string tKey = TabOrder[i];
                bool active = tKey == tab;
                float x0 = i * 0.25f;
                float x1 = (i + 1) * 0.25f;

                string activeColor = tKey == "combat" ? ColorGold
                    : tKey == "portable" ? ColorBlue
                    : tKey == "home" ? ColorGreen
                    : ColorLove;

                ui.Add(new CuiButton
                {
                    Button = { Command = "catvip.ui tab " + tKey, Color = active ? activeColor : ColorBtnMuted },
                    RectTransform = { AnchorMin = $"{x0:0.####} 0", AnchorMax = $"{x1:0.####} 1", OffsetMin = "2 2", OffsetMax = "-2 -2" },
                    Text = { Text = tabLabels[i], FontSize = 12, Align = TextAnchor.MiddleCenter, Color = active ? ColorTitle : ColorMuted }
                }, tabBar);
            }

            // Card list area
            List<PrivilegeItemConfig> list = itemsByTab[tab];
            float topOffset = -112f;
            float rowHeight = list.Count >= 7 ? 56f : 72f;
            float rowGap = 6f;

            for (int i = 0; i < list.Count; i++)
            {
                PrivilegeItemConfig item = list[i];
                float yMax = topOffset - i * (rowHeight + rowGap);
                float yMin = yMax - rowHeight;
                RenderItemRow(ui, win, player, prof, item, yMin, yMax);
            }

            // Bottom notice / footer bar
            const string footer = win + ".Footer";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorHeader },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 36" }
            }, win, footer);

            string footerText = panelNotices.TryGetValue(player.userID, out string notice) && !string.IsNullOrEmpty(notice)
                ? notice
                : Msg(player, "UiFooterHint");

            ui.Add(new CuiLabel
            {
                Text = { Text = footerText, FontSize = 11, Align = TextAnchor.MiddleLeft, Color = panelNotices.ContainsKey(player.userID) ? ColorNotice : ColorMuted },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "18 0", OffsetMax = "-18 0" }
            }, footer);

            CuiHelper.DestroyUi(player, PanelUi);
            CuiHelper.AddUi(player, ui);
        }

        private void RenderItemRow(CuiElementContainer ui, string parent, BasePlayer player, PlayerPrivilegeData prof, PrivilegeItemConfig item, float yMin, float yMax)
        {
            bool hasPerm = prof.PermanentIds.Contains(item.Id);
            bool hasWipe = !hasPerm && prof.WipeIds.Contains(item.Id);
            bool hasAny = hasPerm || hasWipe;

            bool prereqOkWipe = string.IsNullOrEmpty(item.PrereqId) || HasPrivilege(player.userID, item.PrereqId);
            bool prereqOkPerm = string.IsNullOrEmpty(item.PrereqId) || prof.PermanentIds.Contains(item.PrereqId);

            string rowName = parent + ".Row." + item.Id;
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorCard },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = $"14 {yMin:0.##}", OffsetMax = $"-14 {yMax:0.##}" }
            }, parent, rowName);

            // Left status bar
            string stripeColor = hasPerm ? ColorGoldBar : (hasWipe ? "0.46 0.65 0.28 1" : ColorLine);
            ui.Add(new CuiPanel
            {
                Image = { Color = stripeColor },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "4 0" }
            }, rowName);

            string badge = hasPerm ? "  " + Msg(player, "UiBadgePerm") : (hasWipe ? "  " + Msg(player, "UiBadgeWipe") : string.Empty);
            string nameText = Msg(player, "Item." + item.Id + ".Name") + badge;
            string descKey = "Item." + item.Id + ".Desc";
            string descText = item.Id == PrivTitlePatron
                ? Msg(player, descKey, settings.PatronJoinBroadcastCooldownSeconds)
                : Msg(player, descKey);

            ui.Add(new CuiLabel
            {
                Text = { Text = nameText, FontSize = 13, Align = TextAnchor.MiddleLeft, Color = hasPerm ? ColorGoldText : (hasWipe ? ColorGreenText : ColorTitle) },
                RectTransform = { AnchorMin = "0 0.46", AnchorMax = "0.60 1", OffsetMin = "14 0", OffsetMax = "0 -2" }
            }, rowName);

            ui.Add(new CuiLabel
            {
                Text = { Text = descText, FontSize = 10, Align = TextAnchor.MiddleLeft, Color = ColorText },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0.60 0.50", OffsetMin = "14 4", OffsetMax = "0 0" }
            }, rowName);

            // Optional utility toggle / quick open button (left of price buttons)
            if (hasAny)
            {
                if (item.Tab == "combat" && item.Id == GetHighestOwnedRocketTierId(player.userID))
                {
                    bool on = IsToggleEnabled(player.userID, ToggleRocketBurst, true);
                    AddRowButton(ui, rowName, 0.61f, 0.71f, "catvip.ui toggle " + ToggleRocketBurst + " " + item.Id,
                        Msg(player, on ? "UiBtnBurstOn" : "UiBtnBurstOff"), on ? ColorGold : ColorBtnMuted, on ? ColorGoldText : ColorMuted);
                }
                else if (item.Id == PrivInstantCraft)
                {
                    bool on = IsToggleEnabled(player.userID, ToggleInstantCraft, true);
                    AddRowButton(ui, rowName, 0.61f, 0.71f, "catvip.ui toggle " + ToggleInstantCraft + " " + PrivInstantCraft,
                        Msg(player, on ? "UiBtnToggleOn" : "UiBtnToggleOff"), on ? ColorGreen : ColorBtnMuted, on ? ColorGreenText : ColorMuted);
                }
                else if (item.Id == PrivBuildingWb)
                {
                    bool on = IsToggleEnabled(player.userID, ToggleBuildingWb, true);
                    AddRowButton(ui, rowName, 0.61f, 0.71f, "catvip.ui toggle " + ToggleBuildingWb + " " + PrivBuildingWb,
                        Msg(player, on ? "UiBtnToggleOn" : "UiBtnToggleOff"), on ? ColorGreen : ColorBtnMuted, on ? ColorGreenText : ColorMuted);
                }
                else if (item.Id == PrivHomeLights)
                {
                    bool on = IsToggleEnabled(player.userID, ToggleAutoLights, true);
                    AddRowButton(ui, rowName, 0.61f, 0.71f, "catvip.ui toggle " + ToggleAutoLights + " " + PrivHomeLights,
                        ToggleLabel(player, ToggleAutoLights, on), on ? ColorGreen : ColorBtnMuted, on ? ColorGreenText : ColorMuted);
                }
                else if (item.Id == PrivPortableRecycler)
                {
                    AddRowButton(ui, rowName, 0.61f, 0.71f, "catvip.ui open recycler",
                        Msg(player, "UiBtnQuickOpen"), ColorBlue, ColorBlueText);
                }
                else if (item.Id == PrivPortableRepair)
                {
                    AddRowButton(ui, rowName, 0.61f, 0.71f, "catvip.ui open repair",
                        Msg(player, "UiBtnQuickOpen"), ColorBlue, ColorBlueText);
                }
            }

            // Right-side purchase / wear buttons
            if (item.Tab == "titles")
            {
                if (hasPerm)
                {
                    bool wearing = prof.WornTitleId == item.Id;
                    AddRowButton(ui, rowName, 0.73f, 0.985f, "catvip.ui wear " + item.Id,
                        Msg(player, wearing ? "UiBtnWearing" : "UiBtnWear"),
                        wearing ? ColorLove : ColorBtn, wearing ? ColorLoveText : ColorTitle);
                }
                else if (!prereqOkPerm)
                {
                    AddRowButton(ui, rowName, 0.73f, 0.985f, string.Empty,
                        Msg(player, "UiBtnLocked"), ColorBtnMuted, ColorMuted);
                }
                else
                {
                    AddRowButton(ui, rowName, 0.73f, 0.985f, "catvip.ui buy " + item.Id + " perm",
                        Msg(player, "UiBtnPerm", CoinText(player, item.PermPrice)),
                        ColorGold, ColorGoldText);
                }
                return;
            }

            if (hasPerm)
            {
                AddRowButton(ui, rowName, 0.73f, 0.985f, string.Empty,
                    Msg(player, "UiBtnOwnedPerm"), ColorBtnMuted, ColorGoldText);
                return;
            }

            // Single-wipe rental button (0.725 -> 0.850)
            if (!item.PermOnly && item.WipePrice > 0.0)
            {
                if (hasWipe)
                {
                    AddRowButton(ui, rowName, 0.725f, 0.850f, string.Empty,
                        Msg(player, "UiBadgeWipe"), ColorBtnMuted, ColorGreenText);
                }
                else if (!prereqOkWipe)
                {
                    AddRowButton(ui, rowName, 0.725f, 0.850f, string.Empty,
                        Msg(player, "UiBtnLocked"), ColorBtnMuted, ColorMuted);
                }
                else
                {
                    AddRowButton(ui, rowName, 0.725f, 0.850f, "catvip.ui buy " + item.Id + " wipe",
                        Msg(player, "UiBtnWipe", CoinText(player, item.WipePrice)),
                        ColorGreen, ColorGreenText);
                }
            }

            // Permanent buyout / upgrade button (0.856 -> 0.985)
            double permCost = ComputePermanentPrice(prof, item);
            if (!prereqOkPerm)
            {
                AddRowButton(ui, rowName, 0.856f, 0.985f, string.Empty,
                    Msg(player, "UiBtnLocked"), ColorBtnMuted, ColorMuted);
            }
            else
            {
                string permLabel = hasWipe && settings.AllowSameWipeUpgradeToPermanent
                    ? Msg(player, "UiBtnUpgradePerm", CoinText(player, permCost))
                    : Msg(player, "UiBtnPerm", CoinText(player, permCost));
                AddRowButton(ui, rowName, 0.856f, 0.985f, "catvip.ui buy " + item.Id + " perm",
                    permLabel, ColorGold, ColorGoldText);
            }
        }

        private static void AddRowButton(CuiElementContainer ui, string parent, float x0, float x1, string cmd, string label, string bgColor, string textColor)
        {
            ui.Add(new CuiButton
            {
                Button = { Command = cmd, Color = bgColor },
                RectTransform = { AnchorMin = $"{x0:0.####} 0.16", AnchorMax = $"{x1:0.####} 0.84" },
                Text = { Text = label, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = textColor }
            }, parent);
        }

        #endregion
    }
}
