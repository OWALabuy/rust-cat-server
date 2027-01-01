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
    [Info("MeteorShower", "OWALabuy", "2.0.0")]
    [Description("Diagonal falling giant meteor ore shower with finite shared stock, C4 blasting, ZaoPills mineral powder, and public reward crates.")]
    public sealed class MeteorShower : RustPlugin
    {
        private const string EventTag = "MeteorShower";
        private const string PatchId = "owalabuy.meteorshower";

        private const string StoneOrePrefab = "assets/bundled/prefabs/autospawn/resource/ores/stone-ore.prefab";
        private const string MetalOrePrefab = "assets/bundled/prefabs/autospawn/resource/ores/metal-ore.prefab";
        private const string SulfurOrePrefab = "assets/bundled/prefabs/autospawn/resource/ores/sulfur-ore.prefab";
        private const string HqmOrePrefab = "assets/bundled/prefabs/autospawn/resource/ore_hqm/hqm-ore.prefab";

        private const string C4Prefab = "assets/prefabs/tools/c4/explosive.timed.deployed.prefab";
        private const string HackableCratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
        private const string EliteCratePrefab = "assets/bundled/prefabs/radtown/crate_elite.prefab";
        private const string ImpactFxPrefab = "assets/bundled/prefabs/fx/explosions/explosion_01.prefab";

        // Vanilla full-size ore mesh width used to compute exact target scale.
        private const float FullMeshWidth = 4.676335f;
        private const float CrateLifetimeSeconds = 900f;
        private const string ProgressHudUi = "MeteorShower.ProgressHud";

        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string HudBgColor = "0.090 0.094 0.098 0.96";
        private const string HudLineColor = "0.314 0.286 0.271 1";
        private const string HudBarBgColor = "0.157 0.157 0.157 1";
        private const string HudGoldColor = "0.980 0.741 0.184 1";
        private const string HudGoldFillColor = "0.980 0.741 0.184 1";
        private const string HudLargeAccentColor = "0.996 0.502 0.098 1";
        private const string HudReservedFillColor = "0.984 0.286 0.204 0.92";
        private const string HudFullAccentColor = "0.800 0.141 0.114 1";
        private const string HudDoneAccentColor = "0.722 0.733 0.149 1";
        private const string HudTitleColor = "0.980 0.741 0.184 1";
        private const string HudTextColor = "0.922 0.859 0.698 1";
        private const string HudMutedColor = "0.659 0.600 0.518 1";

        private static readonly string[] MineralKeys = { "stone", "metal", "sulfur", "hqm" };
        private static readonly int[] ValidWidths = { 10, 20, 30 };
        private static readonly NumberFormatInfo RussianNumbers = new NumberFormatInfo { NumberGroupSeparator = " " };
        private static readonly int BuildingAndVehicleMask =
            Rust.Layers.Mask.Construction |
            Rust.Layers.Mask.Deployed |
            Rust.Layers.Mask.Vehicle_Large |
            Rust.Layers.Mask.Vehicle_Detailed;

        private static readonly FieldInfo TerrainRoadsField = AccessTools.Field(typeof(TerrainPath), "Roads");
        private static readonly FieldInfo TerrainRailsField = AccessTools.Field(typeof(TerrainPath), "Rails");
        private static readonly FieldInfo CrateMapMarkerField = AccessTools.Field(typeof(HackableLockedCrate), "mapMarkerInstance");
        private static readonly FieldInfo ResourceHealthField = AccessTools.Field(typeof(ResourceEntity), "health");
        private static readonly FieldInfo StagedStageField = AccessTools.Field(typeof(StagedResourceEntity), "stage");
        private static readonly MethodInfo OreUpdateStageMethod = AccessTools.Method(typeof(OreResourceEntity), "UpdateNetworkStage", Type.EmptyTypes);

        [PluginReference]
        private Plugin EventCore;

        [PluginReference]
        private Plugin ZaoPills;

        [PluginReference]
        private Plugin ZoneManager;

        [PluginReference]
        private Plugin CatExperience;

        private static MeteorShower instance;

        private PluginConfig settings;
        private StoreData store;
        private Harmony harmony;
        private bool dirty;
        private bool dataLoadFailed;
        private bool ready;
        private bool unloading;

        private Timer schedulerTimer;
        private Timer flightTimer;
        private Timer sweepTimer;
        private Timer saveTimer;

        // Cached static road/rail segments (built once per map load)
        private readonly List<Vector3[]> roadRailPolylines = new List<Vector3[]>();

        // Active runtime state
        private int nextNodeId = 1;
        private WavePlan activeWave;
        private readonly List<MeteorNode> flights = new List<MeteorNode>();
        private readonly Dictionary<int, MeteorNode> nodesById = new Dictionary<int, MeteorNode>();
        private readonly Dictionary<ulong, MeteorNode> nodesByNetId = new Dictionary<ulong, MeteorNode>();
        private readonly Dictionary<ulong, AttachedCharge> chargesByNetId = new Dictionary<ulong, AttachedCharge>();
        private readonly Dictionary<ulong, RewardCrate> cratesByNetId = new Dictionary<ulong, RewardCrate>();
        private readonly Dictionary<string, float> mineCooldowns = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> noticeCooldowns = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, Vector3> playerLastPos = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, PlayerHudState> hudByPlayer = new Dictionary<ulong, PlayerHudState>();
        private readonly Dictionary<string, PendingC4Attach> pendingAttachByKey = new Dictionary<string, PendingC4Attach>(StringComparer.Ordinal);
        private readonly Dictionary<string, PendingC4Blast> pendingBlastByKey = new Dictionary<string, PendingC4Blast>(StringComparer.Ordinal);
        private readonly Dictionary<string, PendingC4Refund> pendingRefundByKey = new Dictionary<string, PendingC4Refund>(StringComparer.Ordinal);

        private string lastWaveStatus = "idle";

        #region Config & Data Models

        private sealed class MapMarkersConfig
        {
            public bool Enabled = true;
            public bool ShowSmall = false;
            public bool ShowMedium = true;
            public bool ShowLarge = true;
            public float Radius = 0.18f;
            public float Alpha = 0.65f;
            public string LabelLanguage = "trilingual";
            public string LargeColorHex = "#FF8C1A";
            public string SmallMediumColorHex = "#33BFFF";
            public string OutlineHex = "#000000";
        }

        private sealed class MedicinePowderConfig
        {
            public bool Enabled = false;
            public Dictionary<string, List<int>> Budgets = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class NotificationsConfig
        {
            public bool EnableProgressHud = true;
            public bool EnableInventoryBanners = true;
            public float HudHoldSeconds = 4.0f;
            public float HudMinRefreshSeconds = 0.15f;
            public string HudAnchorMin = "0.5 0.87";
            public string HudAnchorMax = "0.5 0.87";
            public float C4AttachMergeSeconds = 1.5f;
            public float C4BlastMergeSeconds = 1.0f;
            public float NoticeCooldownSeconds = 8.0f;
            public float BagFullNoticeCooldownSeconds = 6.0f;
            public float CompletionNotifyRadius = 40f;
            public bool BroadcastPostponed = false;
        }

        private sealed class FixedPointConfig
        {
            public string Mineral = "stone";
            public int Width = 10;
            public bool ContainsCrate;
            public float? X;
            public float? Z;
        }

        private sealed class PluginConfig
        {
            public bool Enabled = false;
            public int MaxActiveNodes = 32;
            public float TestLifetimeMinutes = 15f;
            public bool EnableDepletion = true;
            public bool EnableRewards = true;
            public bool OverflowToWearableBackpack = true;
            public bool EnableWearStages = false;
            public float SmallPickSeconds = 90f;
            public float MediumPickSeconds = 240f;
            public float JackhammerEfficiency = 2.0f;
            public bool Automatic = false;
            public int MinimumMeteors = 7;
            public int MaximumMeteors = 10;
            public float MinimumIntervalMinutes = 90f;
            public float MaximumIntervalMinutes = 120f;
            public float WarningSeconds = 300f;
            public float LaunchSpacingSeconds = 3.0f;
            public float FlightSeconds = 8.0f;
            public float FlightHeight = 250f;
            public float FlightTravel = 300f;
            public float BuildingGap = 100f;
            public float RoadGap = 15f;
            public float NodeGap = 30f;
            public int SearchAttempts = 12000;
            public int CandidatesPerTick = 64;
            public float RetryMinutes = 10f;
            public bool AvoidNaturalResources = false;
            public bool AllowRivers = true;
            public MapMarkersConfig MapMarkers = new MapMarkersConfig();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<int> C4Counts = new List<int> { 5, 10, 15 };
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, int> MineralWeights = DefaultMineralWeights();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, List<int>> ResourceBudgets = DefaultResourceBudgets();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<FixedPointConfig> Points = new List<FixedPointConfig>();
            public uint? FixedPointSeed;
            public uint? FixedPointSize;
            public string FixedPointWipe;
            public MedicinePowderConfig MedicinePowder = new MedicinePowderConfig();
            public NotificationsConfig Notifications = new NotificationsConfig();
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public long NextWaveUnix;
        }

        private enum WavePhase
        {
            Planning,
            Warning,
            Launching,
            Landing
        }

        private sealed class PlannedMeteor
        {
            public string Mineral;
            public int Width;
            public bool ContainsCrate;
            public Vector3 Landing;
            public Vector3 Start;
            public bool HasFixedXZ;
            public float FixedX;
            public float FixedZ;
            public bool Launched;
        }

        private sealed class WavePlan
        {
            public string Id;
            public bool IsPreview;
            public bool Immediate;
            public WavePhase Phase;
            public Vector3 Direction;
            public float LaunchAtRt;
            public float NextLaunchAtRt;
            public int NextPlanIndex;
            public int SearchAttemptsUsed;
            public int InFlightCount;
            public int LandedCount;
            public int MarkedCount;
            public readonly List<PlannedMeteor> Meteors = new List<PlannedMeteor>();
            public readonly Dictionary<string, int> Rejections = new Dictionary<string, int>(StringComparer.Ordinal);
            public ObstacleSnapshot Obstacles;
        }

        private sealed class ObstacleSnapshot
        {
            public readonly List<Bounds> Zones = new List<Bounds>();
        }

        private sealed class MeteorNode
        {
            public int Id;
            public ulong NetId;
            public string WaveId;
            public OreResourceEntity Ore;
            public string Mineral;
            public int Width;
            public int TierIndex;
            public float Scale;
            public bool IsEventWave;
            public bool IsPreview;
            public bool ContainsCrate;
            public bool InFlight;
            public Vector3 StartPos;
            public Vector3 LandingPos;
            public float FlightStartedAt;
            public float FlightDuration;
            public float ExpiresAtRt;

            public int TotalStock;
            public int Remaining;
            public int Reserved;
            public int DeliveredOre;
            public int PowderTotal;
            public int LastStage = -1;
            public bool Completing;
            public string MarkerId;
            public readonly HashSet<ulong> Contributors = new HashSet<ulong>();

            public int Available => Math.Max(0, Remaining - Reserved);
        }

        private sealed class AttachedCharge
        {
            public ulong NetId;
            public TimedExplosive Explosive;
            public MeteorNode Node;
            public ulong OwnerId;
            public Vector3 LastOwnerPos;
            public int ReservedOre;
            public bool Consumed;
        }

        private sealed class RewardCrate
        {
            public ulong NetId;
            public LootContainer Container;
            public float ExpiresAtRt;
        }

        private struct DeliveryResult
        {
            public int Given;
            public int Dropped;
        }

        private sealed class PlayerHudState
        {
            public int NodeId;
            public int SessionOre;
            public int SessionPowder;
            public int SessionC4Attached;
            public float LastRenderRt;
            public Timer HideTimer;
        }

        private sealed class PendingC4Attach
        {
            public string Key;
            public ulong PlayerId;
            public int NodeId;
            public string Mineral;
            public int Count;
            public int ReservedOre;
            public Timer FlushTimer;
        }

        private sealed class PendingC4Blast
        {
            public string Key;
            public ulong PlayerId;
            public int NodeId;
            public string Mineral;
            public int Count;
            public int Ore;
            public int Powder;
            public Timer FlushTimer;
        }

        private sealed class PendingC4Refund
        {
            public string Key;
            public ulong PlayerId;
            public string ReasonKey;
            public int Count;
            public Timer FlushTimer;
        }

        private static Dictionary<string, int> DefaultMineralWeights()
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["stone"] = 25,
                ["metal"] = 35,
                ["sulfur"] = 30,
                ["hqm"] = 10
            };
        }

        private static Dictionary<string, List<int>> DefaultResourceBudgets()
        {
            return new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase)
            {
                ["stone"] = new List<int> { 100000, 200000, 300000 },
                ["metal"] = new List<int> { 67500, 135000, 200000 },
                ["sulfur"] = new List<int> { 100000, 200000, 300000 },
                ["hqm"] = new List<int> { 1250, 2500, 3750 }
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
                PrintWarning("Invalid MeteorShower config; using defaults: " + ex.Message);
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
            settings.MaxActiveNodes = Mathf.Clamp(settings.MaxActiveNodes, 1, 32);
            settings.TestLifetimeMinutes = Mathf.Clamp(settings.TestLifetimeMinutes, 1f, 240f);
            if (!settings.EnableDepletion) settings.EnableRewards = false;
            if (!settings.EnableRewards) settings.Automatic = false;

            settings.SmallPickSeconds = Mathf.Clamp(settings.SmallPickSeconds, 60f, 120f);
            settings.MediumPickSeconds = Mathf.Clamp(settings.MediumPickSeconds, 180f, 300f);
            settings.JackhammerEfficiency = Mathf.Clamp(settings.JackhammerEfficiency, 1.01f, 5f);

            settings.MinimumMeteors = Mathf.Clamp(settings.MinimumMeteors, 4, settings.MaxActiveNodes);
            settings.MaximumMeteors = Mathf.Clamp(settings.MaximumMeteors, settings.MinimumMeteors, settings.MaxActiveNodes);
            settings.MinimumIntervalMinutes = Mathf.Clamp(settings.MinimumIntervalMinutes, 10f, 1440f);
            settings.MaximumIntervalMinutes = Mathf.Clamp(settings.MaximumIntervalMinutes, settings.MinimumIntervalMinutes, 1440f);
            settings.WarningSeconds = Mathf.Clamp(settings.WarningSeconds, 1f, 600f);
            settings.LaunchSpacingSeconds = Mathf.Clamp(settings.LaunchSpacingSeconds, 0.5f, 30f);
            settings.FlightSeconds = Mathf.Clamp(settings.FlightSeconds, 2f, 30f);
            settings.FlightHeight = Mathf.Clamp(settings.FlightHeight, 80f, 500f);
            settings.FlightTravel = Mathf.Clamp(settings.FlightTravel, 50f, 1000f);

            if (settings.BuildingGap < 100f) settings.BuildingGap = 100f;
            if (settings.RoadGap < 5f) settings.RoadGap = 5f;
            if (settings.NodeGap < 0f) settings.NodeGap = 0f;
            settings.SearchAttempts = Mathf.Clamp(settings.SearchAttempts, 100, 100000);
            settings.CandidatesPerTick = Mathf.Clamp(settings.CandidatesPerTick, 1, 128);
            settings.RetryMinutes = Mathf.Clamp(settings.RetryMinutes, 1f, 120f);

            if (settings.MapMarkers == null) settings.MapMarkers = new MapMarkersConfig();
            settings.MapMarkers.Radius = Mathf.Clamp(settings.MapMarkers.Radius, 0.01f, 2f);
            settings.MapMarkers.Alpha = Mathf.Clamp01(settings.MapMarkers.Alpha);
            if (string.IsNullOrWhiteSpace(settings.MapMarkers.LabelLanguage)) settings.MapMarkers.LabelLanguage = "trilingual";
            if (string.IsNullOrEmpty(settings.MapMarkers.LargeColorHex)) settings.MapMarkers.LargeColorHex = "#FF8C1A";
            if (string.IsNullOrEmpty(settings.MapMarkers.SmallMediumColorHex)) settings.MapMarkers.SmallMediumColorHex = "#33BFFF";
            if (string.IsNullOrEmpty(settings.MapMarkers.OutlineHex)) settings.MapMarkers.OutlineHex = "#000000";

            if (settings.C4Counts == null || settings.C4Counts.Count != 3)
            {
                settings.C4Counts = new List<int> { 5, 10, 15 };
            }
            settings.C4Counts[0] = Mathf.Clamp(settings.C4Counts[0], 1, 100);
            settings.C4Counts[1] = Mathf.Clamp(settings.C4Counts[1], 1, 100);
            settings.C4Counts[2] = Mathf.Clamp(settings.C4Counts[2], 15, 100);

            if (settings.MineralWeights == null || settings.MineralWeights.Count == 0)
            {
                settings.MineralWeights = DefaultMineralWeights();
            }

            Dictionary<string, List<int>> defBudgets = DefaultResourceBudgets();
            if (settings.ResourceBudgets == null) settings.ResourceBudgets = defBudgets;
            foreach (string key in MineralKeys)
            {
                if (!settings.ResourceBudgets.TryGetValue(key, out List<int> list) || list == null || list.Count != 3)
                {
                    settings.ResourceBudgets[key] = defBudgets[key];
                }
                else
                {
                    for (int i = 0; i < 3; i++)
                    {
                        list[i] = Mathf.Clamp(list[i], settings.C4Counts[i], 2000000);
                    }
                }
            }

            if (settings.Points == null) settings.Points = new List<FixedPointConfig>();
            if (settings.MedicinePowder == null) settings.MedicinePowder = new MedicinePowderConfig();
            if (settings.MedicinePowder.Budgets == null)
            {
                settings.MedicinePowder.Budgets = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            }

            if (settings.Notifications == null) settings.Notifications = new NotificationsConfig();
            settings.Notifications.HudHoldSeconds = Mathf.Clamp(settings.Notifications.HudHoldSeconds, 1.5f, 15f);
            settings.Notifications.HudMinRefreshSeconds = Mathf.Clamp(settings.Notifications.HudMinRefreshSeconds, 0.05f, 1f);
            if (string.IsNullOrWhiteSpace(settings.Notifications.HudAnchorMin)) settings.Notifications.HudAnchorMin = "0.5 0.87";
            if (string.IsNullOrWhiteSpace(settings.Notifications.HudAnchorMax)) settings.Notifications.HudAnchorMax = "0.5 0.87";
            settings.Notifications.C4AttachMergeSeconds = Mathf.Clamp(settings.Notifications.C4AttachMergeSeconds, 0.2f, 5f);
            settings.Notifications.C4BlastMergeSeconds = Mathf.Clamp(settings.Notifications.C4BlastMergeSeconds, 0.2f, 5f);
            settings.Notifications.NoticeCooldownSeconds = Mathf.Clamp(settings.Notifications.NoticeCooldownSeconds, 1f, 30f);
            settings.Notifications.BagFullNoticeCooldownSeconds = Mathf.Clamp(settings.Notifications.BagFullNoticeCooldownSeconds, 1f, 30f);
            settings.Notifications.CompletionNotifyRadius = Mathf.Clamp(settings.Notifications.CompletionNotifyRadius, 10f, 120f);
        }

        protected override void LoadDefaultMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["IncomingWarning"] = "<color=#F5C97A>[Ministry of Plenty]</color> Production triumph: orbital ration meteors arrive in ~{0} min (ore & mineral powder). Large nodes require C4; do not question their origin.",
                ["WaveLanded"] = "<color=#F5C97A>[Ministry of Plenty]</color> {0} orbital ration meteors have landed ({1} medium/large marked on map). Please sign for your rations promptly.",
                ["WaveLandedUnmarked"] = "<color=#F5C97A>[Ministry of Plenty]</color> {0} orbital ration meteors have landed in the wild. Please sign for your rations promptly.",
                ["Postponed"] = "<color=#F5C97A>[Ministry of Plenty]</color> Orbital ration drop deferred—insufficient clear sites.",

                ["C4ReservedBatch"] = "<color=#F5C97A>[Ministry of Plenty]</color> Logged {0} C4: reserved {1} {2} ({3}).",
                ["C4ReservedBatchDry"] = "<color=#F5C97A>[Ministry of Plenty]</color> Preview: logged {0} C4 for {1} {2} ({3}, no items).",
                ["C4BlastBatch"] = "<color=#F5C97A>[Ministry of Plenty]</color> Blast cleared ({0} C4): +{1} {2} ({3}).",
                ["C4BlastBatchPowder"] = "<color=#F5C97A>[Ministry of Plenty]</color> Blast cleared ({0} C4): +{1} {2}, +{3} mineral powder ({4}).",
                ["C4BlastBatchDry"] = "<color=#F5C97A>[Ministry of Plenty]</color> Preview ({0} C4): simulated +{1} {2} ({3}).",

                ["StatusOpen"] = "{0} still open",
                ["StatusQuotaFull"] = "quota fully reserved",
                ["StatusCompleted"] = "quota cleared",

                ["C4RefundFull"] = "<color=#F5C97A>[Ministry of Plenty]</color> Quota full—{0} excess C4 returned to you.",
                ["C4RefundUnavailable"] = "<color=#F5C97A>[Ministry of Plenty]</color> Ration node unavailable—{0} C4 returned to you.",
                ["C4RefundPowder"] = "<color=#F5C97A>[Ministry of Plenty]</color> Mineral powder is temporarily unavailable—{0} C4 returned to you.",
                ["C4RefundCleared"] = "<color=#F5C97A>[Ministry of Plenty]</color> Previous ration batch recalled—{0} unspent C4 returned to you.",
                ["RefundDry"] = "<color=#F5C97A>[Ministry of Plenty]</color> Preview: C4 cancelled (simulated refund).",

                ["ToolTooWeak"] = "<color=#F5C97A>[Ministry of Plenty]</color> Large ration shell too thick for hand tools—use C4 instead (~{0} C4 to clear).",
                ["WrongTool"] = "<color=#F5C97A>[Ministry of Plenty]</color> Sign for your rations using a pickaxe, jackhammer, or C4; other tools are not accepted at this counter.",
                ["QuotaReserved"] = "<color=#F5C97A>[Ministry of Plenty]</color> Remaining quota is fully reserved by C4—stand by for detonation.",
                ["PowderUnavailable"] = "<color=#F5C97A>[Ministry of Plenty]</color> Mineral powder is temporarily unavailable; please try again shortly.",
                ["BagFullDropped"] = "<color=#F5C97A>[Ministry of Plenty]</color> Inventory full—overflow rations placed at your feet. Do not abandon Facility assets.",

                ["NodeCompletedCrate"] = "<color=#F5C97A>[Ministry of Plenty]</color> Ration cleared! Public {0} dropped on site (reclaimed in {1} min)—share harmoniously.",
                ["NodeCompleted"] = "<color=#F5C97A>[Ministry of Plenty]</color> Small ration node cleared. Thank you for meeting today's quota.",
                ["CrateHackable"] = "unlocked hackable crate",
                ["CrateElite"] = "elite crate",

                ["TierSmall"] = "Small",
                ["TierMedium"] = "Medium",
                ["TierLarge"] = "Large",
                ["Mineral.stone"] = "stone",
                ["Mineral.metal"] = "metal ore",
                ["Mineral.sulfur"] = "sulfur ore",
                ["Mineral.hqm"] = "HQM ore",
                ["MineralPowderName"] = "Mineral Powder",
                ["HudMetal"] = "metal ore",

                ["HudHeader"] = "[Miniplenty] {0} {1} ({2}m wide)",
                ["HudStateOpen"] = "{0}% left",
                ["HudStateReserved"] = "C4 Reserved",
                ["HudStateDone"] = "Cleared",
                ["HudStockOpen"] = "Avail {0} / {1}",
                ["HudStockSplit"] = "Avail {0} · C4 {1}",
                ["HudStockLocked"] = "Pending C4 {0}",
                ["HudGainOre"] = "+{0}",
                ["HudGainOrePowder"] = "+{0} · Powder +{1}",
                ["HudGainC4"] = "C4 x{0}",

                ["MapSmall"] = "Small Meteor | {0} | Ø{1}m",
                ["MapMedium"] = "Medium Meteor | {0} | Ø{1}m",
                ["MapLarge"] = "Large Meteor | {0} | Ø{1}m",

                ["WaveQueued"] = "Meteor wave queued for site planning.",
                ["PreviewQueued"] = "Meteor preview wave queued.",
                ["AutoOffRequired"] = "Turn off automatic mode first (meteor.auto off).",
                ["Reason.PreviewOre"] = "Clear active nodes or wait for the current wave before previewing.",
                ["EventsStopped"] = "Auto meteor waves stopped; active nodes cleared & C4 refunded (existing crates kept).",
                ["AllCleared"] = "All meteor nodes, C4, and reward crates cleared.",
                ["NodeCleared"] = "Meteor node and attached C4 cleared."
            };

            var zh = new Dictionary<string, string>
            {
                ["IncomingWarning"] = "<color=#F5C97A>[富裕部]</color> 产能喜讯：约 {0} 分钟后轨道将投放配给陨石，含原矿与药粉；大型配给需 C4 破拆，请勿质疑来源。",
                ["WaveLanded"] = "<color=#F5C97A>[富裕部]</color> 本轮 {0} 处轨道配给已全部着陆（其中 {1} 处中/大型已标注地图），请及时前往签收。",
                ["WaveLandedUnmarked"] = "<color=#F5C97A>[富裕部]</color> 本轮 {0} 处轨道配给已全部着陆，请前往荒野签收。",
                ["Postponed"] = "<color=#F5C97A>[富裕部]</color> 本波轨道空投暂缓，荒野空地不足以保证安全落点。",

                ["C4ReservedBatch"] = "<color=#F5C97A>[富裕部]</color> 已登记 {0} 颗 C4，预约 {1} {2}（{3}）。",
                ["C4ReservedBatchDry"] = "<color=#F5C97A>[富裕部]</color> 预览：已登记 {0} 颗 C4，模拟预约 {1} {2}（{3}）。",
                ["C4BlastBatch"] = "<color=#F5C97A>[富裕部]</color> 爆破签收（{0} 颗 C4）：+{1} {2}（{3}）。",
                ["C4BlastBatchPowder"] = "<color=#F5C97A>[富裕部]</color> 爆破签收（{0} 颗 C4）：+{1} {2}、+{3} 矿物粉末（{4}）。",
                ["C4BlastBatchDry"] = "<color=#F5C97A>[富裕部]</color> 预览（{0} 颗 C4）：模拟 +{1} {2}（{3}）。",

                ["StatusOpen"] = "还可采 {0}",
                ["StatusQuotaFull"] = "配额已约满",
                ["StatusCompleted"] = "已核销完毕",

                ["C4RefundFull"] = "<color=#F5C97A>[富裕部]</color> 本处配额已满，多余的 {0} 颗 C4 已按规退回。",
                ["C4RefundUnavailable"] = "<color=#F5C97A>[富裕部]</color> 该配给矿暂不可用，{0} 颗 C4 已原路退回。",
                ["C4RefundPowder"] = "<color=#F5C97A>[富裕部]</color> 矿物粉末暂无法发放，{0} 颗 C4 已原路退回。",
                ["C4RefundCleared"] = "<color=#F5C97A>[富裕部]</color> 旧批配给已回收，未爆的 {0} 颗 C4 已原路退回。",
                ["RefundDry"] = "<color=#F5C97A>[富裕部]</color> 预览：C4 已取消（测试模式不返还实物）。",

                ["ToolTooWeak"] = "<color=#F5C97A>[富裕部]</color> 大型配给外壳过硬，常规工具不予受理——请改用 C4 破拆（满额约 {0} 颗）。",
                ["WrongTool"] = "<color=#F5C97A>[富裕部]</color> 请使用镐、电镐或 C4 签收配给，其他工具不在批准流程内。",
                ["QuotaReserved"] = "<color=#F5C97A>[富裕部]</color> 本处配额已被 C4 全额预约，请稍候爆破核销。",
                ["PowderUnavailable"] = "<color=#F5C97A>[富裕部]</color> 药粉暂无法发放，请稍后再试。",
                ["BagFullDropped"] = "<color=#F5C97A>[富裕部]</color> 背包已满，溢出配给已放至脚下——请勿遗弃园区资产。",

                ["NodeCompletedCrate"] = "<color=#F5C97A>[富裕部]</color> 配给核销完毕！原地留下无归属{0}（{1} 分钟后回收），请友善瓜分。",
                ["NodeCompleted"] = "<color=#F5C97A>[富裕部]</color> 本处小型配给已核销完毕，感谢配合今日指标。",
                ["CrateHackable"] = "已解锁密码箱",
                ["CrateElite"] = "精英箱",

                ["TierSmall"] = "小型",
                ["TierMedium"] = "中型",
                ["TierLarge"] = "大型",
                ["Mineral.stone"] = "石头",
                ["Mineral.metal"] = "铁矿",
                ["Mineral.sulfur"] = "硫磺矿",
                ["Mineral.hqm"] = "高金矿",
                ["MineralPowderName"] = "矿物粉末",
                ["HudMetal"] = "铁矿",

                ["HudHeader"] = "[富裕部] {0}{1} · {2}米",
                ["HudStateOpen"] = "可采 {0}%",
                ["HudStateReserved"] = "C4 已约满",
                ["HudStateDone"] = "已核销",
                ["HudStockOpen"] = "可采 {0} / {1}",
                ["HudStockSplit"] = "可采 {0} · 已锁 {1}",
                ["HudStockLocked"] = "待爆配额 {0}",
                ["HudGainOre"] = "+{0}",
                ["HudGainOrePowder"] = "+{0} · 药粉 +{1}",
                ["HudGainC4"] = "已贴 C4 x{0}",

                ["MapSmall"] = "小型流星矿 | {0} | {1}米",
                ["MapMedium"] = "中型流星矿 | {0} | {1}米",
                ["MapLarge"] = "大型流星矿 | {0} | {1}米",

                ["WaveQueued"] = "流星波次已进入选点队列。",
                ["PreviewQueued"] = "流星预览波次已进入队列。",
                ["AutoOffRequired"] = "请先关闭自动模式（meteor.auto off）。",
                ["Reason.PreviewOre"] = "当前已有流星矿或进行中波次，请先清理后再预览。",
                ["EventsStopped"] = "流星雨已停，矿体已清理并退回 C4（已出箱子保留）。",
                ["AllCleared"] = "所有流星矿、贴附 C4 和奖励箱已清理。",
                ["NodeCleared"] = "流星矿与贴附 C4 已清理。"
            };

            var ru = new Dictionary<string, string>
            {
                ["IncomingWarning"] = "<color=#F5C97A>[Министерство изобилия]</color> Радостная весть с орбиты! Примерно через {0} мин выпадут метеориты с рудой и минеральным порошком. Крупные пайки вскрывать только C4. Вопросы о происхождении пайков не предусмотрены.",
                ["WaveLanded"] = "<color=#F5C97A>[Министерство изобилия]</color> Орбитальная доставка завершена. Метеоритов прибыло: {0}. На карте отмечено: {1}. Просьба явиться и расписаться в получении пайка.",
                ["WaveLandedUnmarked"] = "<color=#F5C97A>[Министерство изобилия]</color> Орбитальная доставка завершена. Метеоритов прибыло: {0}. Разыщите свой паёк в глуши и распишитесь в получении.",
                ["Postponed"] = "<color=#F5C97A>[Министерство изобилия]</color> Орбитальный сброс пайков отложен — недостаточно свободных площадок.",

                ["C4ReservedBatch"] = "<color=#F5C97A>[Министерство изобилия]</color> Учтено зарядов C4: {0}. В резерве: {2} — {1} ед. ({3}).",
                ["C4ReservedBatchDry"] = "<color=#F5C97A>[Министерство изобилия]</color> Пробный расчёт. Зарядов C4: {0}. Условный резерв: {2} — {1} ед. ({3}).",
                ["C4BlastBatch"] = "<color=#F5C97A>[Министерство изобилия]</color> Подрыв оформлен (C4 ×{0}). Начислено: {2} +{1} ({3}).",
                ["C4BlastBatchPowder"] = "<color=#F5C97A>[Министерство изобилия]</color> Подрыв оформлен (C4 ×{0}). Начислено: {2} +{1}, минеральный порошок +{3} ({4}).",
                ["C4BlastBatchDry"] = "<color=#F5C97A>[Министерство изобилия]</color> Пробный расчёт (C4 ×{0}): {2} +{1} ({3}).",

                ["StatusOpen"] = "доступно {0}",
                ["StatusQuotaFull"] = "всё в резерве",
                ["StatusCompleted"] = "запас исчерпан",

                ["C4RefundFull"] = "<color=#F5C97A>[Министерство изобилия]</color> Свободной квоты не осталось. Возвращено лишних зарядов C4: {0}.",
                ["C4RefundUnavailable"] = "<color=#F5C97A>[Министерство изобилия]</color> Метеорит недоступен. Возвращено зарядов C4: {0}.",
                ["C4RefundPowder"] = "<color=#F5C97A>[Министерство изобилия]</color> Выдача минерального порошка приостановлена. Возвращено зарядов C4: {0}.",
                ["C4RefundCleared"] = "<color=#F5C97A>[Министерство изобилия]</color> Предыдущая партия пайков отозвана. Возвращено неизрасходованных зарядов C4: {0}.",
                ["RefundDry"] = "<color=#F5C97A>[Министерство изобилия]</color> Подрыв отменён. В тестовом режиме возврат C4 только на бумаге.",

                ["ToolTooWeak"] = "<color=#F5C97A>[Министерство изобилия]</color> Оболочка крупного пайка не поддаётся обычным инструментам. Для вскрытия утверждена только C4 (на весь метеорит — около {0} шт.).",
                ["WrongTool"] = "<color=#F5C97A>[Министерство изобилия]</color> Распишитесь в получении пайка киркой, отбойным молотком или C4. Прочие инструменты не утверждены.",
                ["QuotaReserved"] = "<color=#F5C97A>[Министерство изобилия]</color> Весь остаток зарезервирован под C4. Ожидайте подрыва.",
                ["PowderUnavailable"] = "<color=#F5C97A>[Министерство изобилия]</color> Выдача минерального порошка временно недоступна. Попробуйте позже.",
                ["BagFullDropped"] = "<color=#F5C97A>[Министерство изобилия]</color> Инвентарь полон — излишки пайка сложены у ваших ног. Не бросайте имущество комплекса.",

                ["NodeCompletedCrate"] = "<color=#F5C97A>[Министерство изобилия]</color> Паёк выдан полностью! Остался {0}, доступный всем. Через {1} мин его изымут. Делитесь дружно.",
                ["NodeCompleted"] = "<color=#F5C97A>[Министерство изобилия]</color> Малый паёк выдан полностью. Благодарим за выполнение дневной нормы.",
                ["CrateHackable"] = "разблокированный ящик с кодовым замком",
                ["CrateElite"] = "элитный ящик",

                ["TierSmall"] = "Малый",
                ["TierMedium"] = "Средний",
                ["TierLarge"] = "Крупный",
                ["Mineral.stone"] = "камень",
                ["Mineral.metal"] = "металлическая руда",
                ["Mineral.sulfur"] = "серная руда",
                ["Mineral.hqm"] = "руда МВК",
                ["MineralPowderName"] = "Минеральный порошок",
                ["HudMetal"] = "мет. руда",

                ["HudHeader"] = "[Изобилие] {0} · {1} · {2} м",
                ["HudStateOpen"] = "Доступно {0}%",
                ["HudStateReserved"] = "Резерв 100%",
                ["HudStateDone"] = "Исчерпано",
                ["HudStockOpen"] = "Доступно {0} / {1}",
                ["HudStockSplit"] = "Доступно {0} · Резерв {1}",
                ["HudStockLocked"] = "Под C4: {0}",
                ["HudGainOre"] = "+{0}",
                ["HudGainOrePowder"] = "+{0} · Порошок +{1}",
                ["HudGainC4"] = "C4 ×{0}",

                ["MapSmall"] = "Малый метеорит | {0} | {1} м",
                ["MapMedium"] = "Средний метеорит | {0} | {1} м",
                ["MapLarge"] = "Крупный метеорит | {0} | {1} м",

                ["WaveQueued"] = "Начат подбор мест падения метеоритов.",
                ["PreviewQueued"] = "Пробный метеоритный дождь поставлен в очередь.",
                ["AutoOffRequired"] = "Сначала отключите автоматический режим (meteor.auto off).",
                ["Reason.PreviewOre"] = "Перед пробным запуском уберите оставшиеся метеориты или дождитесь конца текущей волны.",
                ["EventsStopped"] = "Автозапуск метеоритного дождя отключён. Метеориты удалены, заряды C4 возвращены. Ящики оставлены на месте.",
                ["AllCleared"] = "Все метеориты, заряды C4 и наградные ящики удалены.",
                ["NodeCleared"] = "Метеорит и установленные на нём заряды C4 удалены."
            };

            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(ru, this, "ru");
        }

        private string PlayerLanguage(string userId)
        {
            string code = lang.GetLanguage(userId) ?? "en";
            return code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code;
        }

        private string Msg(string key, BasePlayer player = null, params object[] args)
        {
            return MsgLang(key, PlayerLanguage(player?.UserIDString), args);
        }

        private string MsgLang(string key, string langCode, params object[] args)
        {
            string format = lang.GetMessageByLanguage(key, this, langCode);
            if (string.IsNullOrEmpty(format)) return key;
            return args == null || args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);
        }

        private void BroadcastLocalized(string key, params object[] args)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected) continue;
                SendReply(p, Msg(key, p, args));
            }
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            instance = this;
        }

        private void OnServerInitialized()
        {
            instance = this;
            unloading = false;

            LoadStore();
            CacheRoadAndRailPaths();
            InstallPatches();

            schedulerTimer = timer.Every(1f, TickSchedulerAndPlanning);
            sweepTimer = timer.Every(5f, TickSweep);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
        }

        private void OnNewSave(string filename)
        {
            ClearAllPendingNotices();
            ClearAllProgressHuds();
            ClearAllNodesAndCharges(true);
            ClearAllCrates();
            activeWave = null;
            CacheRoadAndRailPaths();

            if (dataLoadFailed) return;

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

            schedulerTimer?.Destroy();
            schedulerTimer = null;
            flightTimer?.Destroy();
            flightTimer = null;
            sweepTimer?.Destroy();
            sweepTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                try
                {
                    SaveStore(false);
                }
                catch (Exception ex)
                {
                    PrintError("Failed to save MeteorShower data during Unload: " + ex.Message);
                }

                activeWave = null;

                try
                {
                    ClearAllPendingNotices();
                }
                catch (Exception ex)
                {
                    PrintError("Error clearing pending notices during Unload: " + ex.Message);
                }

                try
                {
                    ClearAllProgressHuds();
                }
                catch (Exception ex)
                {
                    PrintError("Error clearing progress HUDs during Unload: " + ex.Message);
                }

                try
                {
                    ClearAllNodesAndCharges(true);
                }
                catch (Exception ex)
                {
                    PrintError("Error clearing nodes and charges during Unload: " + ex.Message);
                }

                try
                {
                    float rtNow = Time.realtimeSinceStartup;
                    foreach (RewardCrate rc in cratesByNetId.Values)
                    {
                        if (rc?.Container != null && !rc.Container.IsDestroyed)
                        {
                            float remainingSeconds = Mathf.Max(1f, rc.ExpiresAtRt - rtNow);
                            rc.Container.CancelInvoke(rc.Container.KillMessage);
                            rc.Container.Invoke(rc.Container.KillMessage, remainingSeconds);
                        }
                    }
                }
                catch (Exception ex)
                {
                    PrintError("Error updating reward crate timers during Unload: " + ex.Message);
                }

                // Earned crates are public & naturally despawn; remove our markers cleanly
                try
                {
                    EventCore?.Call("RemoveMarkersByEvent", EventTag);
                }
                catch (Exception ex)
                {
                    PrintError("Error removing EventCore markers during Unload: " + ex.Message);
                }
            }
            finally
            {
                if (harmony != null)
                {
                    try
                    {
                        harmony.UnpatchAll(PatchId);
                    }
                    catch (Exception ex)
                    {
                        PrintError("Error unpatching MeteorShower Harmony hooks: " + ex.Message);
                    }
                    harmony = null;
                }

                roadRailPolylines.Clear();
                flights.Clear();
                nodesById.Clear();
                nodesByNetId.Clear();
                chargesByNetId.Clear();
                cratesByNetId.Clear();
                mineCooldowns.Clear();
                noticeCooldowns.Clear();
                playerLastPos.Clear();
                instance = null;
            }
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player == null || player.IsNpc) return;
            playerLastPos[player.userID] = player.transform.position;
            DestroyProgressHud(player.userID, player);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null || player.IsNpc) return;
            ulong userId = player.userID;
            DestroyProgressHud(userId, player);
            PruneCooldownsForPlayer(userId);

            bool hasPendingCharge = false;
            foreach (AttachedCharge charge in chargesByNetId.Values)
            {
                if (!charge.Consumed && charge.OwnerId == userId)
                {
                    hasPendingCharge = true;
                    break;
                }
            }

            if (hasPendingCharge)
            {
                playerLastPos[userId] = player.transform.position;
            }
            else
            {
                playerLastPos.Remove(userId);
            }
        }

        private void LoadStore()
        {
            dataLoadFailed = false;
            string wipeId = SaveRestore.WipeId ?? string.Empty;

            if (!Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                store = CreateFreshStore();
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
                PrintError("Failed reading existing MeteorShower data; write-back locked to protect original save: " + ex.Message);
                store = CreateFreshStore();
                return;
            }

            if (loaded == null)
            {
                dataLoadFailed = true;
                PrintError("MeteorShower data file exists but deserialized to null; write-back locked to protect original save.");
                store = CreateFreshStore();
                return;
            }

            bool sameWipe = !string.IsNullOrEmpty(wipeId)
                && loaded.WipeId == wipeId
                && loaded.Seed == World.Seed
                && loaded.WorldSize == World.Size;

            store = sameWipe ? loaded : CreateFreshStore();
            long now = NowUnix();
            // Never launch an immediate catch-up wave right after restart
            if (store.NextWaveUnix <= now + (long)Math.Ceiling(settings.WarningSeconds))
            {
                ScheduleNextWave();
            }
            if (!sameWipe) dirty = true;
        }

        private StoreData CreateFreshStore()
        {
            long delay = RandomIntervalSeconds();
            return new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size,
                NextWaveUnix = NowUnix() + delay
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
                PrintError("Failed to save MeteorShower data: " + ex.Message);
            }
        }

        private long RandomIntervalSeconds()
        {
            float mins = UnityEngine.Random.Range(settings.MinimumIntervalMinutes, settings.MaximumIntervalMinutes);
            return Math.Max(60L, (long)Math.Round(mins * 60f));
        }

        private void ScheduleNextWave(long? overrideSeconds = null)
        {
            if (store == null) return;
            long delay = overrideSeconds ?? RandomIntervalSeconds();
            store.NextWaveUnix = NowUnix() + delay;
            dirty = true;
        }

        #endregion

        #region Minimal Guarded Harmony Patches (3 O(1) Prefixes)

        private void InstallPatches()
        {
            harmony = new Harmony(PatchId);
            try
            {
                MethodInfo onAttacked = AccessTools.Method(typeof(OreResourceEntity), "OnAttacked", new[] { typeof(HitInfo) });
                if (onAttacked != null)
                {
                    harmony.Patch(onAttacked, prefix: new HarmonyMethod(AccessTools.Method(typeof(MeteorShower), nameof(OreOnAttackedPrefix))));
                }

                MethodInfo doStick = AccessTools.Method(typeof(TimedExplosive), "DoStick", new[] { typeof(Vector3), typeof(Vector3), typeof(BaseEntity), typeof(Collider) });
                if (doStick != null)
                {
                    harmony.Patch(doStick, prefix: new HarmonyMethod(AccessTools.Method(typeof(MeteorShower), nameof(ExplosiveDoStickPrefix))));
                }

                MethodInfo explode = AccessTools.Method(typeof(TimedExplosive), "Explode", new[] { typeof(Vector3) });
                if (explode != null)
                {
                    harmony.Patch(explode, prefix: new HarmonyMethod(AccessTools.Method(typeof(MeteorShower), nameof(ExplosiveExplodePrefix))));
                }
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(PatchId);
                harmony = null;
                PrintError("Failed to install MeteorShower Harmony patches: " + ex.Message);
            }
        }

        private static bool OreOnAttackedPrefix(OreResourceEntity __instance, HitInfo info)
        {
            MeteorShower plugin = instance;
            if (plugin == null || plugin.nodesByNetId.Count == 0 || __instance?.net == null) return true;
            if (!plugin.nodesByNetId.TryGetValue(__instance.net.ID.Value, out MeteorNode node)) return true;

            plugin.HandleOreAttack(node, info);
            return false;
        }

        private static void ExplosiveDoStickPrefix(TimedExplosive __instance, BaseEntity ent)
        {
            MeteorShower plugin = instance;
            if (plugin == null || plugin.nodesByNetId.Count == 0 || __instance == null || ent == null) return;
            if (!string.Equals(__instance.PrefabName, C4Prefab, StringComparison.OrdinalIgnoreCase)) return;

            MeteorNode node = plugin.ResolveNodeFromTarget(ent);
            if (node == null) return;

            plugin.HandleC4Stuck(__instance, node);
        }

        private static bool ExplosiveExplodePrefix(TimedExplosive __instance, Vector3 explosionFxPos)
        {
            MeteorShower plugin = instance;
            if (plugin == null || plugin.chargesByNetId.Count == 0 || __instance?.net == null) return true;
            if (!plugin.chargesByNetId.TryGetValue(__instance.net.ID.Value, out AttachedCharge charge)) return true;

            plugin.HandleC4Detonate(charge, explosionFxPos);
            return false;
        }

        #endregion

        #region Console Commands

        [ConsoleCommand("meteor.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            bool details = arg.HasArgs(1) && arg.GetString(0).Equals("details", StringComparison.OrdinalIgnoreCase);

            long nextIn = store != null ? Math.Max(0L, store.NextWaveUnix - NowUnix()) : 0L;
            var lines = new List<string>
            {
                $"MeteorShower v{Version} Enabled={settings.Enabled} Auto={settings.Automatic} Depletion={settings.EnableDepletion} Rewards={settings.EnableRewards} WearStages={settings.EnableWearStages}",
                $"Wave={(activeWave == null ? "idle" : $"{activeWave.Id} Phase={activeWave.Phase} Preview={activeWave.IsPreview} Meteors={activeWave.Meteors.Count}")} NextIn={nextIn}s Last={lastWaveStatus}",
                $"Nodes={nodesById.Count}/{settings.MaxActiveNodes} Charges={chargesByNetId.Count} Crates={cratesByNetId.Count} Markers={settings.MapMarkers.Enabled} PowderEnabled={settings.MedicinePowder.Enabled} ZaoPills={ZaoPills?.IsLoaded == true}"
            };

            if (details)
            {
                foreach (MeteorNode n in nodesById.Values)
                {
                    lines.Add($"  Node #{n.Id} {n.Mineral} {n.Width}m flight={n.InFlight} stock={n.Remaining}/{n.TotalStock} reserved={n.Reserved} crate={n.ContainsCrate} pos={n.LandingPos:F1}");
                }
                foreach (RewardCrate c in cratesByNetId.Values)
                {
                    float rem = Math.Max(0f, c.ExpiresAtRt - Time.realtimeSinceStartup);
                    lines.Add($"  Crate {c.NetId} {c.Container?.ShortPrefabName} items={c.Container?.inventory?.itemList?.Count ?? 0} ttl={rem:0}s");
                }
            }

            arg.ReplyWith(string.Join("\n", lines));
        }

        [ConsoleCommand("meteor.start")]
        private void CmdStart(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (!settings.Enabled || !ready)
            {
                arg.ReplyWith("MeteorShower is disabled or not ready.");
                return;
            }
            if (activeWave != null)
            {
                arg.ReplyWith("A meteor wave is already in progress (" + activeWave.Phase + ").");
                return;
            }

            bool immediate = arg.HasArgs(1) && arg.GetString(0).Equals("now", StringComparison.OrdinalIgnoreCase);
            QueueWave(false, immediate);
            arg.ReplyWith(Msg("WaveQueued", arg.Player()));
        }

        [ConsoleCommand("meteor.preview")]
        private void CmdPreview(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (settings.Automatic)
            {
                arg.ReplyWith(Msg("AutoOffRequired", arg.Player()));
                return;
            }
            if (nodesById.Count > 0 || activeWave != null)
            {
                arg.ReplyWith(Msg("Reason.PreviewOre", arg.Player()));
                return;
            }

            QueueWave(true, true);
            arg.ReplyWith(Msg("PreviewQueued", arg.Player()));
        }

        [ConsoleCommand("meteor.stop")]
        private void CmdStop(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;

            settings.Automatic = false;
            SaveConfig();

            activeWave = null;
            ClearAllNodesAndCharges(true);
            lastWaveStatus = "stopped";
            arg.ReplyWith(Msg("EventsStopped", arg.Player()));
        }

        [ConsoleCommand("meteor.auto")]
        private void CmdAuto(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (!arg.HasArgs(1))
            {
                arg.ReplyWith("Usage: meteor.auto on|off");
                return;
            }
            string mode = arg.GetString(0).ToLowerInvariant();
            if (mode == "on")
            {
                if (!settings.EnableDepletion || !settings.EnableRewards)
                {
                    arg.ReplyWith("Cannot enable automatic waves while EnableDepletion or EnableRewards is false.");
                    return;
                }
                settings.Automatic = true;
            }
            else if (mode == "off")
            {
                settings.Automatic = false;
            }
            else
            {
                arg.ReplyWith("Usage: meteor.auto on|off");
                return;
            }

            SaveConfig();
            arg.ReplyWith($"Automatic={settings.Automatic}; NextWaveIn={Math.Max(0L, (store?.NextWaveUnix ?? 0L) - NowUnix())}s");
        }

        [ConsoleCommand("meteor.markers")]
        private void CmdMarkers(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (!arg.HasArgs(1))
            {
                arg.ReplyWith("Usage: meteor.markers on|off");
                return;
            }

            string mode = arg.GetString(0).ToLowerInvariant();
            if (mode == "on") settings.MapMarkers.Enabled = true;
            else if (mode == "off") settings.MapMarkers.Enabled = false;
            else { arg.ReplyWith("Usage: meteor.markers on|off"); return; }

            SaveConfig();
            RefreshAllNodeMarkers();
            arg.ReplyWith("MapMarkers.Enabled=" + settings.MapMarkers.Enabled);
        }

        [ConsoleCommand("meteor.node.spawn")]
        private void CmdNodeSpawn(ConsoleSystem.Arg arg)
        {
            BasePlayer admin = arg.Player();
            if (admin == null || !admin.IsAdmin || !settings.Enabled) return;
            if (!arg.HasArgs(4) || !ParseMineralWidth(arg.GetString(0), arg.GetInt(1), out string mineral, out int width))
            {
                arg.ReplyWith("Usage: meteor.node.spawn stone|metal|sulfur|hqm 10|20|30 <X> <Z> [live]");
                return;
            }
            if (nodesById.Count >= settings.MaxActiveNodes)
            {
                arg.ReplyWith("MaxActiveNodes reached.");
                return;
            }

            float x = arg.GetFloat(2);
            float z = arg.GetFloat(3);
            bool isLive = arg.HasArgs(5) && arg.GetString(4).Equals("live", StringComparison.OrdinalIgnoreCase);
            bool isPreview = !isLive;
            Vector3 landing = new Vector3(x, TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z)), z);

            MeteorNode node = SpawnLandedNode(mineral, width, landing, false, isPreview, width >= 20);
            arg.ReplyWith(node == null
                ? "Failed to spawn meteor node."
                : $"Spawned node #{node.Id} ({mineral} {width}m, preview={isPreview}) at {landing:F1}, stock={node.TotalStock}");
        }

        [ConsoleCommand("meteor.node.testnear")]
        private void CmdNodeTestNear(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (!arg.HasArgs(2) || !ParseMineralWidth(arg.GetString(0), arg.GetInt(1), out string mineral, out int width))
            {
                arg.ReplyWith("Usage: meteor.node.testnear stone|metal|sulfur|hqm 10|20|30 [radius 160..1000] [live]");
                return;
            }
            if (nodesById.Count >= settings.MaxActiveNodes)
            {
                arg.ReplyWith("MaxActiveNodes reached.");
                return;
            }

            BasePlayer target = arg.Player() ?? (BasePlayer.activePlayerList.Count == 1 ? BasePlayer.activePlayerList[0] : null);
            if (target == null || target.IsDead())
            {
                arg.ReplyWith("Requires an online living admin/test player.");
                return;
            }

            bool isLive = false;
            float rawRadius = 300f;
            if (arg.HasArgs(3))
            {
                string arg2 = arg.GetString(2);
                if (arg2.Equals("live", StringComparison.OrdinalIgnoreCase))
                {
                    isLive = true;
                }
                else
                {
                    rawRadius = arg.GetFloat(2, 300f);
                }
            }
            if (arg.HasArgs(4) && arg.GetString(3).Equals("live", StringComparison.OrdinalIgnoreCase))
            {
                isLive = true;
            }
            bool isPreview = !isLive;

            float maxRadius = Mathf.Clamp(rawRadius, 160f, 1000f);
            ObstacleSnapshot obs = BuildObstacleSnapshot();
            float r = EffectiveRadius(width);

            for (int attempt = 0; attempt < 400; attempt++)
            {
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                float dist = UnityEngine.Random.Range(r + 120f, maxRadius);
                Vector3 candidate = target.transform.position + new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);
                if (ValidateLandingSite(candidate, width, obs, null, false, out Vector3 landing, out _))
                {
                    MeteorNode node = SpawnLandedNode(mineral, width, landing, false, isPreview, width >= 20);
                    arg.ReplyWith(node == null
                        ? "Failed to spawn meteor node."
                        : $"Spawned test node #{node.Id} ({mineral} {width}m, preview={isPreview}) dist={Vector3.Distance(target.transform.position, landing):0}m at {landing:F1}");
                    return;
                }
            }

            arg.ReplyWith($"No safe site found within {maxRadius:0}m.");
        }

        [ConsoleCommand("meteor.node.list")]
        private void CmdNodeList(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (nodesById.Count == 0)
            {
                arg.ReplyWith("No active meteor nodes.");
                return;
            }
            var lines = new List<string>();
            foreach (MeteorNode n in nodesById.Values)
            {
                lines.Add($"#{n.Id} {n.Mineral} {n.Width}m flight={n.InFlight} rem={n.Remaining}/{n.TotalStock} res={n.Reserved} pos={n.LandingPos:F1}");
            }
            arg.ReplyWith(string.Join("\n", lines));
        }

        [ConsoleCommand("meteor.node.clear")]
        private void CmdNodeClear(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (!arg.HasArgs(1))
            {
                arg.ReplyWith("Usage: meteor.node.clear <id>|all");
                return;
            }

            string target = arg.GetString(0);
            if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                activeWave = null;
                ClearAllNodesAndCharges(true);
                ClearAllCrates();
                arg.ReplyWith(Msg("AllCleared", arg.Player()));
                return;
            }

            if (int.TryParse(target, out int id) && nodesById.TryGetValue(id, out MeteorNode node))
            {
                DestroyNode(node, true);
                arg.ReplyWith(Msg("NodeCleared", arg.Player()));
                return;
            }

            arg.ReplyWith("Unknown node id.");
        }

        [ConsoleCommand("meteor.node.probe")]
        private void CmdNodeProbe(ConsoleSystem.Arg arg)
        {
            BasePlayer admin = arg.Player();
            if (admin == null || !admin.IsAdmin) return;
            if (Physics.Raycast(admin.eyes.HeadRay(), out RaycastHit hit, 200f))
            {
                BaseEntity ent = hit.GetEntity();
                MeteorNode node = ent != null ? ResolveNodeFromTarget(ent) : null;
                arg.ReplyWith($"Hit {hit.collider?.name} dist={hit.distance:F1}m entity={ent?.ShortPrefabName} meteorNode={(node != null ? "#" + node.Id : "none")}");
            }
            else
            {
                arg.ReplyWith("No server collider hit within 200m.");
            }
        }

        #endregion

        #region Wave Planning, Safety Checks & Diagonal Flight

        private void CacheRoadAndRailPaths()
        {
            roadRailPolylines.Clear();
            if (TerrainMeta.Path == null) return;

            CollectPolylines(TerrainRoadsField?.GetValue(TerrainMeta.Path) as List<PathList>);
            CollectPolylines(TerrainRailsField?.GetValue(TerrainMeta.Path) as List<PathList>);
        }

        private void CollectPolylines(List<PathList> list)
        {
            if (list == null) return;
            foreach (PathList path in list)
            {
                if (path?.Path?.Points != null && path.Path.Points.Length >= 2)
                {
                    roadRailPolylines.Add(path.Path.Points);
                }
            }
        }

        private ObstacleSnapshot BuildObstacleSnapshot()
        {
            var snap = new ObstacleSnapshot();

            // ZoneManager exclusion zones (buildings & vehicles are queried directly via Unity's spatial octree)
            if (ZoneManager != null && ZoneManager.IsLoaded)
            {
                if (ZoneManager.Call("GetZoneIDs") is string[] zoneIds)
                {
                    foreach (string zid in zoneIds)
                    {
                        if (string.IsNullOrEmpty(zid)) continue;
                        if (!(ZoneManager.Call("GetZoneLocation", zid) is Vector3 loc)) continue;
                        if (ZoneManager.Call("GetZoneSize", zid) is Vector3 size && size != Vector3.zero)
                        {
                            snap.Zones.Add(new Bounds(loc, size));
                        }
                        else if (ZoneManager.Call("GetZoneRadius", zid) is float rad && rad > 0f)
                        {
                            snap.Zones.Add(new Bounds(loc, Vector3.one * (rad * 2f)));
                        }
                    }
                }
            }

            return snap;
        }

        private void QueueWave(bool isPreview, bool immediate)
        {
            float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            var wave = new WavePlan
            {
                Id = Guid.NewGuid().ToString("N"),
                IsPreview = isPreview,
                Immediate = immediate,
                Phase = WavePhase.Planning,
                Direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)),
                Obstacles = BuildObstacleSnapshot()
            };

            BuildWaveRoster(wave);
            activeWave = wave;
            lastWaveStatus = "planning";
        }

        private void BuildWaveRoster(WavePlan wave)
        {
            bool fixedWorldMatches = settings.Points.Count >= 4
                && settings.FixedPointSeed == World.Seed
                && settings.FixedPointSize == World.Size
                && string.Equals(settings.FixedPointWipe, SaveRestore.WipeId, StringComparison.Ordinal);

            if (settings.Points.Count >= 4)
            {
                foreach (FixedPointConfig pt in settings.Points)
                {
                    if (pt == null) continue;
                    string mineral = ParseMineralKey(pt.Mineral) ?? "stone";
                    int width = Array.IndexOf(ValidWidths, pt.Width) >= 0 ? pt.Width : 10;
                    wave.Meteors.Add(new PlannedMeteor
                    {
                        Mineral = mineral,
                        Width = width,
                        ContainsCrate = pt.ContainsCrate,
                        HasFixedXZ = fixedWorldMatches && pt.X.HasValue && pt.Z.HasValue,
                        FixedX = pt.X ?? 0f,
                        FixedZ = pt.Z ?? 0f
                    });
                }
            }
            else
            {
                int count = UnityEngine.Random.Range(settings.MinimumMeteors, settings.MaximumMeteors + 1);
                var minerals = new List<string>(MineralKeys);
                while (minerals.Count < count)
                {
                    minerals.Add(PickWeightedMineral());
                }
                // Fisher-Yates shuffle minerals so mineral is independent of size tier
                for (int i = minerals.Count - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    string tmp = minerals[i];
                    minerals[i] = minerals[j];
                    minerals[j] = tmp;
                }

                for (int i = 0; i < count; i++)
                {
                    int width = i == 0 ? 30 : (i <= 2 ? 20 : 10);
                    wave.Meteors.Add(new PlannedMeteor
                    {
                        Mineral = minerals[i],
                        Width = width,
                        ContainsCrate = width >= 20
                    });
                }
            }

            // Sort largest width first for highest site placement success
            wave.Meteors.Sort((a, b) => b.Width.CompareTo(a.Width));
        }

        private string PickWeightedMineral()
        {
            int total = 0;
            foreach (string key in MineralKeys)
            {
                if (settings.MineralWeights.TryGetValue(key, out int w) && w > 0) total += w;
            }
            if (total <= 0) return "stone";

            int roll = UnityEngine.Random.Range(0, total);
            int acc = 0;
            foreach (string key in MineralKeys)
            {
                if (!settings.MineralWeights.TryGetValue(key, out int w) || w <= 0) continue;
                acc += w;
                if (roll < acc) return key;
            }
            return "stone";
        }

        private void TickSchedulerAndPlanning()
        {
            if (!ready || unloading) return;
            float rtNow = Time.realtimeSinceStartup;
            long unixNow = NowUnix();

            if (activeWave == null)
            {
                if (!settings.Enabled || !settings.Automatic || store == null) return;
                if (unixNow >= store.NextWaveUnix - (long)Math.Ceiling(settings.WarningSeconds))
                {
                    QueueWave(false, false);
                }
                return;
            }

            WavePlan wave = activeWave;

            if (wave.Phase == WavePhase.Planning)
            {
                StepWavePlanning(wave, rtNow);
                return;
            }

            if (wave.Phase == WavePhase.Warning)
            {
                if (rtNow >= wave.LaunchAtRt)
                {
                    // Clear previous wave's unmined ores right before launching the new wave
                    ClearEventWaveNodesOnly();
                    wave.Phase = WavePhase.Launching;
                    wave.NextLaunchAtRt = rtNow;
                    wave.Obstacles = null; // Release snapshot memory immediately
                    lastWaveStatus = "launching";
                }
                return;
            }

            if (wave.Phase == WavePhase.Launching)
            {
                if (rtNow < wave.NextLaunchAtRt) return;

                int nextIdx = -1;
                for (int i = 0; i < wave.Meteors.Count; i++)
                {
                    if (!wave.Meteors[i].Launched) { nextIdx = i; break; }
                }

                if (nextIdx < 0)
                {
                    wave.Phase = WavePhase.Landing;
                    lastWaveStatus = "landing";
                    TryFinalizeWaveLanding();
                    return;
                }

                PlannedMeteor pm = wave.Meteors[nextIdx];
                pm.Launched = true;
                wave.NextLaunchAtRt = rtNow + settings.LaunchSpacingSeconds;

                if (IsLandingLocallyClear(pm.Landing, pm.Width))
                {
                    LaunchMeteor(wave, pm);
                }
                return;
            }

            if (wave.Phase == WavePhase.Landing)
            {
                TryFinalizeWaveLanding();
            }
        }

        private void StepWavePlanning(WavePlan wave, float rtNow)
        {
            if (TerrainMeta.HeightMap == null)
            {
                PostponeWave(wave, "TerrainMetadata");
                return;
            }

            Vector3 minPos = TerrainMeta.Position + new Vector3(40f, 0f, 40f);
            Vector3 maxPos = TerrainMeta.Position + TerrainMeta.Size - new Vector3(40f, 0f, 40f);

            int budget = settings.CandidatesPerTick;
            while (budget > 0 && wave.NextPlanIndex < wave.Meteors.Count)
            {
                PlannedMeteor pm = wave.Meteors[wave.NextPlanIndex];

                Vector3 candidate;
                if (pm.HasFixedXZ)
                {
                    candidate = new Vector3(pm.FixedX, 0f, pm.FixedZ);
                    pm.HasFixedXZ = false; // If fixed fails, fall back to random
                }
                else
                {
                    candidate = new Vector3(
                        UnityEngine.Random.Range(minPos.x, maxPos.x),
                        0f,
                        UnityEngine.Random.Range(minPos.z, maxPos.z));
                }

                budget--;
                wave.SearchAttemptsUsed++;

                if (ValidateLandingSite(candidate, pm.Width, wave.Obstacles, wave, true, out Vector3 landing, out string reason))
                {
                    Vector3 start = landing + Vector3.up * settings.FlightHeight - wave.Direction * settings.FlightTravel;
                    if (IsFlightCorridorClear(start, landing, pm.Width, wave.Obstacles))
                    {
                        pm.Landing = landing;
                        pm.Start = start;
                        wave.NextPlanIndex++;
                        continue;
                    }
                    reason = "Building";
                }

                wave.Rejections.TryGetValue(reason, out int c);
                wave.Rejections[reason] = c + 1;

                if (wave.SearchAttemptsUsed >= settings.SearchAttempts)
                {
                    PostponeWave(wave, "search-exhausted");
                    return;
                }
            }

            if (wave.NextPlanIndex >= wave.Meteors.Count)
            {
                wave.Phase = WavePhase.Warning;
                if (wave.Immediate)
                {
                    wave.LaunchAtRt = rtNow;
                }
                else
                {
                    wave.LaunchAtRt = rtNow + settings.WarningSeconds;
                    int mins = Mathf.Max(1, Mathf.CeilToInt(settings.WarningSeconds / 60f));
                    BroadcastLocalized("IncomingWarning", mins);
                }
                lastWaveStatus = wave.Immediate ? "launching" : "warning";
            }
        }

        private void PostponeWave(WavePlan wave, string reason)
        {
            PrintWarning($"MeteorShower wave {wave.Id} postponed ({reason}; attempts={wave.SearchAttemptsUsed}).");
            activeWave = null;
            lastWaveStatus = "postponed:" + reason;

            if (!wave.IsPreview)
            {
                if (settings.Notifications.BroadcastPostponed)
                {
                    BroadcastLocalized("Postponed");
                }
                ScheduleNextWave((long)Math.Round(settings.RetryMinutes * 60f + settings.WarningSeconds));
            }
        }

        private static float EffectiveRadius(int width) => width * 0.72f;

        private bool ValidateLandingSite(Vector3 rawPos, int width, ObstacleSnapshot obs, WavePlan wave, bool ignoreOldEventNodes, out Vector3 landing, out string reason)
        {
            landing = Vector3.zero;
            reason = "TerrainMetadata";
            if (TerrainMeta.HeightMap == null) return false;

            float r = EffectiveRadius(width);
            Vector3 tMin = TerrainMeta.Position;
            Vector3 tMax = TerrainMeta.Position + TerrainMeta.Size;

            if (rawPos.x - r < tMin.x || rawPos.x + r > tMax.x || rawPos.z - r < tMin.z || rawPos.z + r > tMax.z)
            {
                reason = "MapBounds";
                return false;
            }

            float centerY = TerrainMeta.HeightMap.GetHeight(rawPos);
            if (float.IsNaN(centerY) || float.IsInfinity(centerY))
            {
                reason = "TerrainHeight";
                return false;
            }

            // 9-point terrain flatness & water check
            float maxDelta = Mathf.Max(4f, width / 6f);
            float ocean = TerrainMeta.WaterMap != null ? WaterSystem.OceanLevel : 0f;
            float[] offs = { -r, 0f, r };

            for (int ix = 0; ix < 3; ix++)
            {
                for (int iz = 0; iz < 3; iz++)
                {
                    Vector3 sample = new Vector3(rawPos.x + offs[ix], 0f, rawPos.z + offs[iz]);
                    float y = TerrainMeta.HeightMap.GetHeight(sample);
                    if (Mathf.Abs(y - centerY) > maxDelta)
                    {
                        reason = "TerrainUneven";
                        return false;
                    }

                    float waterY = TerrainMeta.WaterMap != null ? TerrainMeta.WaterMap.GetHeight(sample) : ocean;
                    if (y <= Mathf.Max(waterY, ocean) + 0.5f)
                    {
                        bool riverAllowed = false;
                        if (settings.AllowRivers && TerrainMeta.TopologyMap != null)
                        {
                            int topo = TerrainMeta.TopologyMap.GetTopology(sample);
                            bool isRiver = (topo & (int)(TerrainTopology.Enum.River | TerrainTopology.Enum.Riverside)) != 0;
                            bool isOcean = (topo & (int)(TerrainTopology.Enum.Ocean | TerrainTopology.Enum.Offshore)) != 0;
                            riverAllowed = isRiver && !isOcean;
                        }
                        if (!riverAllowed)
                        {
                            reason = "Water";
                            return false;
                        }
                    }
                }
            }

            Vector3 point = new Vector3(rawPos.x, centerY, rawPos.z);

            // Monuments / safe zones / no-build
            if (Physics.CheckCapsule(point + Vector3.up * 0.5f, point + Vector3.up * (width * 1.2f), r,
                Rust.Layers.Mask.Prevent_Building, QueryTriggerInteraction.Collide))
            {
                reason = "NoBuild";
                return false;
            }

            // Buildings, deployables & vehicles via Unity spatial octree (>= BuildingGap from outer edge)
            if (Physics.CheckSphere(point, r + settings.BuildingGap, BuildingAndVehicleMask, QueryTriggerInteraction.Ignore))
            {
                reason = "Building";
                return false;
            }

            if (obs != null)
            {
                float zGap = r + 10f;
                for (int i = 0; i < obs.Zones.Count; i++)
                {
                    if (HorizontalBoundsDistance(point, obs.Zones[i]) < zGap)
                    {
                        reason = "Zone";
                        return false;
                    }
                }
            }

            if (settings.AvoidNaturalResources
                && Physics.CheckSphere(point, r + 5f, Rust.Layers.Mask.Tree | Rust.Layers.Mask.Harvestable, QueryTriggerInteraction.Ignore))
            {
                reason = "Resource";
                return false;
            }

            // Roads & rails
            float roadMin = r + settings.RoadGap;
            float roadMinSqr = roadMin * roadMin;
            for (int p = 0; p < roadRailPolylines.Count; p++)
            {
                Vector3[] pts = roadRailPolylines[p];
                for (int i = 0; i < pts.Length - 1; i++)
                {
                    if (PointToSegmentFlatSqr(point, pts[i], pts[i + 1]) < roadMinSqr)
                    {
                        reason = "Road";
                        return false;
                    }
                }
            }

            // Players & sleepers
            if (IsAnyPlayerNear(point, r + 5f, width))
            {
                reason = "Player";
                return false;
            }

            // Existing meteor nodes
            foreach (MeteorNode existing in nodesById.Values)
            {
                if (ignoreOldEventNodes && existing.IsEventWave) continue;
                if (FlatDistance(point, existing.LandingPos) < r + EffectiveRadius(existing.Width) + 5f)
                {
                    reason = "Node";
                    return false;
                }
            }

            // Already planned meteors in this wave
            if (wave != null)
            {
                for (int i = 0; i < wave.NextPlanIndex; i++)
                {
                    PlannedMeteor other = wave.Meteors[i];
                    if (FlatDistance(point, other.Landing) < r + EffectiveRadius(other.Width) + settings.NodeGap)
                    {
                        reason = "Planned";
                        return false;
                    }
                }
            }

            landing = point;
            reason = "ok";
            return true;
        }

        private bool IsFlightCorridorClear(Vector3 start, Vector3 landing, int width, ObstacleSnapshot obs)
        {
            float margin = EffectiveRadius(width) * 2f + 4f;
            Vector3 prev = start;

            for (int s = 1; s <= 4; s++)
            {
                float t = s / 4f;
                Vector3 pos = new Vector3(
                    Mathf.Lerp(start.x, landing.x, t),
                    start.y + (landing.y - start.y) * t * t,
                    Mathf.Lerp(start.z, landing.z, t));

                if (Physics.CheckCapsule(prev, pos, margin, BuildingAndVehicleMask, QueryTriggerInteraction.Ignore))
                {
                    return false;
                }
                prev = pos;
            }
            return true;
        }

        private bool IsLandingLocallyClear(Vector3 landing, int width)
        {
            float r = EffectiveRadius(width);
            if (IsAnyPlayerNear(landing, r + 5f, width)) return false;
            return !Physics.CheckSphere(landing + Vector3.up * 2f, r + 8f, BuildingAndVehicleMask, QueryTriggerInteraction.Ignore);
        }

        private static bool IsAnyPlayerNear(Vector3 point, float minDist, int width)
        {
            float minY = point.y - 3f;
            float maxY = point.y + width * 1.2f;

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc) continue;
                Vector3 pp = p.transform.position;
                if (pp.y >= minY && pp.y <= maxY && FlatDistance(point, pp) < minDist) return true;
            }
            foreach (BasePlayer p in BasePlayer.sleepingPlayerList)
            {
                if (p == null || p.IsNpc) continue;
                Vector3 pp = p.transform.position;
                if (pp.y >= minY && pp.y <= maxY && FlatDistance(point, pp) < minDist) return true;
            }
            return false;
        }

        private void LaunchMeteor(WavePlan wave, PlannedMeteor pm)
        {
            if (nodesById.Count >= settings.MaxActiveNodes) return;

            MeteorNode node = CreateOreNode(pm.Mineral, pm.Width, pm.Start, pm.Landing, true, true, wave.IsPreview, pm.ContainsCrate);
            if (node == null) return;

            node.WaveId = wave.Id;
            node.FlightStartedAt = Time.realtimeSinceStartup;
            node.FlightDuration = settings.FlightSeconds;
            wave.InFlightCount++;
        }

        private void OnWaveFlightEnded(MeteorNode node, bool landed)
        {
            if (node == null || activeWave == null || !string.Equals(node.WaveId, activeWave.Id, StringComparison.Ordinal)) return;

            activeWave.InFlightCount = Math.Max(0, activeWave.InFlightCount - 1);
            if (landed)
            {
                activeWave.LandedCount++;
                if (ShouldShowMarker(node)) activeWave.MarkedCount++;
            }
            TryFinalizeWaveLanding();
        }

        private void TryFinalizeWaveLanding()
        {
            WavePlan wave = activeWave;
            if (wave == null || wave.Phase != WavePhase.Landing) return;

            if (wave.InFlightCount > 0)
            {
                foreach (MeteorNode node in nodesById.Values)
                {
                    if (node.InFlight && string.Equals(node.WaveId, wave.Id, StringComparison.Ordinal)) return;
                }
                wave.InFlightCount = 0;
            }

            activeWave = null;
            lastWaveStatus = wave.LandedCount > 0 ? "landed" : "landed-empty";

            if (!wave.IsPreview)
            {
                if (wave.LandedCount > 0)
                {
                    if (wave.MarkedCount > 0)
                    {
                        BroadcastLocalized("WaveLanded", wave.LandedCount, wave.MarkedCount);
                    }
                    else
                    {
                        BroadcastLocalized("WaveLandedUnmarked", wave.LandedCount);
                    }
                }
                ScheduleNextWave();
            }
        }

        private void EnsureFlightTimerState()
        {
            if (flights.Count > 0)
            {
                if (flightTimer == null && !unloading)
                {
                    flightTimer = timer.Every(0.1f, TickFlights);
                }
            }
            else if (flightTimer != null)
            {
                flightTimer.Destroy();
                flightTimer = null;
            }
        }

        private void TickFlights()
        {
            if (flights.Count == 0)
            {
                EnsureFlightTimerState();
                return;
            }

            float rtNow = Time.realtimeSinceStartup;
            var snapshot = new List<MeteorNode>(flights);

            for (int i = 0; i < snapshot.Count; i++)
            {
                MeteorNode node = snapshot[i];
                if (!node.InFlight)
                {
                    flights.Remove(node);
                    continue;
                }
                if (node.Ore == null || node.Ore.IsDestroyed)
                {
                    DestroyNode(node, true);
                    continue;
                }

                float t = Mathf.Clamp01((rtNow - node.FlightStartedAt) / Mathf.Max(0.1f, node.FlightDuration));
                if (t >= 1f)
                {
                    CompleteLanding(node);
                }
                else
                {
                    Vector3 pos = new Vector3(
                        Mathf.Lerp(node.StartPos.x, node.LandingPos.x, t),
                        node.StartPos.y + (node.LandingPos.y - node.StartPos.y) * t * t,
                        Mathf.Lerp(node.StartPos.z, node.LandingPos.z, t));
                    node.Ore.transform.position = pos;
                    node.Ore.SendNetworkUpdate();
                }
            }

            EnsureFlightTimerState();
        }

        private void CompleteLanding(MeteorNode node)
        {
            if (!IsLandingLocallyClear(node.LandingPos, node.Width))
            {
                DestroyNode(node, true);
                return;
            }

            node.InFlight = false;
            flights.Remove(node);
            EnsureFlightTimerState();
            OreResourceEntity ore = node.Ore;
            ore.transform.position = node.LandingPos;
            // Switch off globalBroadcast/syncPosition after landing and refresh network group so clients render reliably
            ore.syncPosition = false;
            ore.globalBroadcast = false;
            SetCollidersEnabled(ore, true);
            SetScale(ore, node.Scale);
            Physics.SyncTransforms();
            ore.UpdateNetworkGroup();
            ore.SendNetworkUpdateImmediate();

            Effect.server.Run(ImpactFxPrefab, node.LandingPos + Vector3.up * 1.5f);
            EnsureNodeMarker(node);
            OnWaveFlightEnded(node, true);
        }

        #endregion

        #region Ore Node Creation, Scaling & Wear Stages

        private MeteorNode SpawnLandedNode(string mineral, int width, Vector3 landing, bool isEventWave, bool isPreview, bool containsCrate)
        {
            MeteorNode node = CreateOreNode(mineral, width, landing, landing, false, isEventWave, isPreview, containsCrate);
            if (node != null)
            {
                EnsureNodeMarker(node);
            }
            return node;
        }

        private MeteorNode CreateOreNode(string mineral, int width, Vector3 spawnPos, Vector3 landingPos, bool inFlight, bool isEventWave, bool isPreview, bool containsCrate)
        {
            string prefab = OrePrefabForMineral(mineral);
            OreResourceEntity ore = GameManager.server.CreateEntity(prefab, spawnPos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f)) as OreResourceEntity;
            if (ore == null) return null;

            ore.enableSaving = false;
            ore.globalBroadcast = inFlight;
            ore.syncPosition = inFlight;
            ore.useHotspotMinigame = false;
            ore.Spawn();

            // Clear native ResourceDispenser so no vanilla ore, hotspot bonus, or NightGather multiplier applies
            ResourceDispenser dispenser = ore.GetComponent<ResourceDispenser>();
            if (dispenser != null)
            {
                dispenser.containedItems?.Clear();
                dispenser.finishBonus?.Clear();
            }

            int tierIdx = WidthToTierIndex(width);
            float scale = width / FullMeshWidth;

            if (inFlight) SetCollidersEnabled(ore, false);
            SetScale(ore, scale);
            Physics.SyncTransforms();

            int stock = settings.ResourceBudgets[mineral][tierIdx];
            int powder = GetPowderBudget(mineral, tierIdx);

            var node = new MeteorNode
            {
                Id = nextNodeId++,
                NetId = ore.net.ID.Value,
                Ore = ore,
                Mineral = mineral,
                Width = width,
                TierIndex = tierIdx,
                Scale = scale,
                IsEventWave = isEventWave,
                IsPreview = isPreview,
                ContainsCrate = containsCrate,
                InFlight = inFlight,
                StartPos = spawnPos,
                LandingPos = landingPos,
                ExpiresAtRt = (!isEventWave || isPreview) ? Time.realtimeSinceStartup + settings.TestLifetimeMinutes * 60f : 0f,
                TotalStock = stock,
                Remaining = stock,
                PowderTotal = powder
            };

            nodesById[node.Id] = node;
            nodesByNetId[node.NetId] = node;
            if (inFlight)
            {
                flights.Add(node);
                EnsureFlightTimerState();
            }
            UpdateNodeWearStage(node);
            return node;
        }

        // Adapted under MIT license from EntityScaleManager 3.0.0 by WhiteThunder (see src/plugins/MeteorShower.NOTICE.md).
        private static void SetScale(BaseEntity entity, float scale)
        {
            if (entity == null || entity.IsDestroyed) return;
            entity.transform.localScale = Vector3.one * scale;
            entity.networkEntityScale = true;
            entity.SendNetworkUpdateImmediate();
        }

        private static void SetCollidersEnabled(BaseEntity entity, bool enabled)
        {
            foreach (Collider col in entity.GetComponentsInChildren<Collider>(true))
            {
                if (col != null) col.enabled = enabled;
            }
        }

        private void UpdateNodeWearStage(MeteorNode node)
        {
            if (!settings.EnableWearStages || node?.Ore == null || node.Ore.IsDestroyed) return;

            float frac = node.TotalStock > 0 ? Mathf.Clamp01((float)node.Remaining / node.TotalStock) : 0f;
            float targetHp = Mathf.Max(1f, node.Ore.MaxHealth() * frac);
            ResourceHealthField?.SetValue(node.Ore, targetHp);
            OreUpdateStageMethod?.Invoke(node.Ore, null);

            int curStage = StagedStageField != null ? (int)StagedStageField.GetValue(node.Ore) : node.LastStage;
            if (curStage != node.LastStage)
            {
                node.LastStage = curStage;
                SetScale(node.Ore, node.Scale);
                Physics.SyncTransforms();
                ProjectAttachedChargesOntoOre(node);
            }
        }

        private void ProjectAttachedChargesOntoOre(MeteorNode node)
        {
            if (chargesByNetId.Count == 0 || node?.Ore == null) return;
            Vector3 center = node.Ore.WorldSpaceBounds().position;
            Collider[] oreCols = node.Ore.GetComponentsInChildren<Collider>(false);
            if (oreCols.Length == 0) return;

            foreach (AttachedCharge charge in chargesByNetId.Values)
            {
                if (charge.Consumed || charge.Node != node || charge.Explosive == null || charge.Explosive.IsDestroyed) continue;

                Vector3 pos = charge.Explosive.transform.position;
                Vector3 dir = (center - pos).normalized;
                if (dir.sqrMagnitude < 0.001f) continue;

                Ray ray = new Ray(pos - dir * 2f, dir);
                float bestDist = float.PositiveInfinity;
                RaycastHit bestHit = default(RaycastHit);
                bool hitAny = false;

                for (int i = 0; i < oreCols.Length; i++)
                {
                    if (oreCols[i] != null && oreCols[i].Raycast(ray, out RaycastHit h, 40f) && h.distance < bestDist)
                    {
                        bestDist = h.distance;
                        bestHit = h;
                        hitAny = true;
                    }
                }

                if (hitAny)
                {
                    charge.Explosive.transform.position = bestHit.point + bestHit.normal * 0.05f;
                    charge.Explosive.transform.rotation = Quaternion.LookRotation(bestHit.normal);
                    charge.Explosive.SendNetworkUpdateImmediate();
                }
            }
        }

        #endregion

        #region Mining, C4 Blasting, Powder & Reward Crates

        private void HandleOreAttack(MeteorNode node, HitInfo info)
        {
            if (node == null || node.InFlight || node.Completing || info == null) return;

            BasePlayer player = info.InitiatorPlayer;
            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()) return;

            // Ignore C4 throw/explosion impacts so valid C4 users never get wrong-tool notices
            if (info.damageTypes != null && info.damageTypes.Has(Rust.DamageType.Explosion)) return;
            string weaponShortname = info.Weapon?.GetItem()?.info?.shortname;
            if (string.Equals(weaponShortname, "explosive.timed", StringComparison.Ordinal)) return;
            if (info.WeaponPrefab != null && info.WeaponPrefab.ShortPrefabName.IndexOf("explosive.timed", StringComparison.OrdinalIgnoreCase) >= 0) return;

            // 30m giant meteors reject all non-C4 attacks
            if (node.Width >= 30)
            {
                SendCooldownNotice(player, "weak:" + node.Id, settings.Notifications.NoticeCooldownSeconds, "ToolTooWeak", settings.C4Counts[node.TierIndex]);
                UpdateProgressHud(player, node, 0, 0, 0, true);
                return;
            }

            BaseMelee melee = info.Weapon as BaseMelee;
            float efficiency = melee != null ? GetToolEfficiency(melee.GetItem()?.info?.shortname) : 0f;
            if (melee == null || efficiency <= 0f)
            {
                SendCooldownNotice(player, "wrong:" + node.Id, settings.Notifications.NoticeCooldownSeconds, "WrongTool");
                return;
            }

            if (node.IsPreview)
            {
                UpdateProgressHud(player, node, 0, 0, 0, true);
                return;
            }

            if (!settings.EnableDepletion) return;
            if (node.PowderTotal > 0 && !IsZaoPillsReady())
            {
                SendCooldownNotice(player, "powder:" + node.Id, settings.Notifications.NoticeCooldownSeconds, "PowderUnavailable");
                return;
            }

            float rtNow = Time.realtimeSinceStartup;
            string cdKey = player.userID + ":" + node.Id;
            if (mineCooldowns.TryGetValue(cdKey, out float nextAllowed) && rtNow < nextAllowed) return;
            mineCooldowns[cdKey] = rtNow + Mathf.Max(0.08f, melee.repeatDelay * 0.8f);

            if (node.Available <= 0)
            {
                SendCooldownNotice(player, "reserved:" + node.Id, settings.Notifications.NoticeCooldownSeconds, "QuotaReserved");
                UpdateProgressHud(player, node, 0, 0, 0, true);
                return;
            }

            float targetSeconds = node.Width <= 10 ? settings.SmallPickSeconds : settings.MediumPickSeconds;
            int rawHit = Mathf.CeilToInt(node.TotalStock * melee.repeatDelay * efficiency / targetSeconds);
            int amount = Mathf.Clamp(rawHit, 1, node.Available);

            playerLastPos[player.userID] = player.transform.position;
            SettleOreAndPowder(node, player.userID, player.transform.position, amount, false);
        }

        private float GetToolEfficiency(string shortname)
        {
            switch (shortname)
            {
                case "stone.pickaxe": return 0.75f;
                case "pickaxe": return 1.0f;
                case "icepick.salvaged": return 1.25f;
                case "jackhammer": return settings.JackhammerEfficiency;
                default: return 0f;
            }
        }

        private void HandleC4Stuck(TimedExplosive c4, MeteorNode node)
        {
            if (c4?.net == null || node == null) return;

            // Zero out per-instance damage so meteor C4 never hurts players, vehicles, or bases.
            // Use EnableSaving(false) on already-spawned C4 so BaseEntity.saveList removes it cleanly.
            c4.damageTypes?.Clear();
            c4.EnableSaving(false);

            BasePlayer owner = c4.creatorEntity as BasePlayer;
            ulong ownerId = owner != null && !owner.IsNpc ? owner.userID : 0UL;
            Vector3 ownerPos = owner != null ? owner.transform.position : c4.transform.position;
            if (ownerId != 0UL) playerLastPos[ownerId] = ownerPos;

            bool powderBlocked = node.PowderTotal > 0 && !IsZaoPillsReady();
            bool unavailable = node.InFlight || node.Completing || !settings.EnableDepletion;
            bool reject = unavailable || node.IsPreview || powderBlocked;

            int reserve = 0;
            if (!reject && node.Available > 0)
            {
                int c4Count = settings.C4Counts[node.TierIndex];
                int share = Math.Max(1, node.TotalStock / c4Count);
                int remainder = node.TotalStock % c4Count;
                reserve = node.Available <= share + remainder ? node.Available : share;
            }

            if (reserve <= 0)
            {
                // Excess or rejected C4: remove and refund 1 C4 cleanly with notice
                bool preview = node.IsPreview;
                string refundReasonKey = powderBlocked
                    ? "C4RefundPowder"
                    : (unavailable ? "C4RefundUnavailable" : "C4RefundFull");

                NextTick(() =>
                {
                    if (c4 != null && !c4.IsDestroyed) c4.Kill();
                    if (ownerId != 0UL)
                    {
                        if (preview || !settings.EnableRewards)
                        {
                            BasePlayer p = BasePlayer.FindByID(ownerId);
                            if (p != null && p.IsConnected) SendReply(p, Msg("RefundDry", p));
                        }
                        else
                        {
                            DeliverItemToPlayer(ownerId, ownerPos, "explosive.timed", 1, BaseEntity.GiveItemReason.PickedUp);
                            QueueC4RefundNotice(ownerId, refundReasonKey, 1);
                        }
                    }
                });
                if (owner != null && owner.IsConnected && !unavailable)
                {
                    UpdateProgressHud(owner, node, 0, 0, 0, true);
                }
                return;
            }

            node.Reserved += reserve;
            chargesByNetId[c4.net.ID.Value] = new AttachedCharge
            {
                NetId = c4.net.ID.Value,
                Explosive = c4,
                Node = node,
                OwnerId = ownerId,
                LastOwnerPos = ownerPos,
                ReservedOre = reserve
            };

            if (owner != null && owner.IsConnected)
            {
                QueueC4AttachNotice(owner, node, reserve);
                UpdateProgressHud(owner, node, 0, 0, 1, true);
            }
        }

        private void HandleC4Detonate(AttachedCharge charge, Vector3 fxPos)
        {
            if (charge == null || charge.Consumed) return;
            charge.Consumed = true;
            chargesByNetId.Remove(charge.NetId);

            MeteorNode node = charge.Node;
            TimedExplosive c4 = charge.Explosive;

            if (c4 != null && !string.IsNullOrEmpty(c4.explosionEffect?.resourcePath))
            {
                Effect.server.Run(c4.explosionEffect.resourcePath, fxPos, Vector3.up);
            }

            bool powderBlocked = node != null && node.PowderTotal > 0 && !IsZaoPillsReady();
            bool canDeliver = node != null && !node.Completing && node.Ore != null && !node.Ore.IsDestroyed && !powderBlocked;

            if (canDeliver)
            {
                int claim = Math.Min(charge.ReservedOre, node.Remaining);
                node.Reserved = Math.Max(0, node.Reserved - charge.ReservedOre);
                if (claim > 0)
                {
                    SettleOreAndPowder(node, charge.OwnerId, charge.LastOwnerPos, claim, true);
                }
            }
            else
            {
                if (node != null) node.Reserved = Math.Max(0, node.Reserved - charge.ReservedOre);
                if (charge.OwnerId != 0UL && settings.EnableRewards)
                {
                    DeliverItemToPlayer(charge.OwnerId, charge.LastOwnerPos, "explosive.timed", 1, BaseEntity.GiveItemReason.PickedUp);
                    QueueC4RefundNotice(charge.OwnerId, powderBlocked ? "C4RefundPowder" : "C4RefundUnavailable", 1);
                }
            }

            if (c4 != null && !c4.IsDestroyed)
            {
                c4.Kill();
            }
        }

        private void SettleOreAndPowder(MeteorNode node, ulong playerId, Vector3 fallbackPos, int oreAmount, bool isC4)
        {
            if (node == null || oreAmount <= 0) return;

            int beforeDelivered = node.DeliveredOre;
            node.Remaining = Math.Max(0, node.Remaining - oreAmount);
            node.DeliveredOre += oreAmount;

            // Exact proportional cumulative floor formula for mineral powder
            int powderAmount = 0;
            if (node.PowderTotal > 0 && node.TotalStock > 0)
            {
                long prevFloor = (long)beforeDelivered * node.PowderTotal / node.TotalStock;
                long newFloor = (long)node.DeliveredOre * node.PowderTotal / node.TotalStock;
                powderAmount = (int)Math.Max(0L, newFloor - prevFloor);
            }

            BasePlayer online = playerId != 0UL ? BasePlayer.FindByID(playerId) : null;
            if (settings.EnableRewards && playerId != 0UL)
            {
                node.Contributors.Add(playerId);
                DeliverItemToPlayer(playerId, fallbackPos, RawItemShortname(node.Mineral), oreAmount, BaseEntity.GiveItemReason.ResourceHarvested);
                if (powderAmount > 0)
                {
                    DeliverPowderToPlayer(playerId, fallbackPos, powderAmount);
                }
            }

            if (isC4 && online != null && online.IsConnected)
            {
                QueueC4BlastNotice(online, node, oreAmount, powderAmount);
            }

            if (online != null && online.IsConnected)
            {
                bool forceHud = isC4 || node.Available <= 0 || node.Remaining <= 0;
                UpdateProgressHud(online, node, oreAmount, powderAmount, 0, forceHud);
            }

            if (node.Remaining <= 0)
            {
                CompleteNode(node);
            }
            else
            {
                UpdateNodeWearStage(node);
            }
        }

        private void CompleteNode(MeteorNode node)
        {
            if (node == null || node.Completing) return;
            node.Completing = true;

            FlushPendingNoticesForNode(node.Id);

            if (!node.IsPreview && settings.EnableRewards && node.Contributors.Count > 0)
            {
                CatExperience?.Call("AwardEventXp", "meteor.node", node.Contributors, false);
            }

            Vector3 cratePos = node.LandingPos;
            bool spawnCrate = node.ContainsCrate && !node.IsPreview && settings.EnableRewards;
            int width = node.Width;
            HashSet<ulong> notifyTargets = CollectCompletionRecipients(node);

            if (node.Ore != null && !node.Ore.IsDestroyed)
            {
                node.Ore.FinishBonusAssigned();
            }

            DestroyNode(node, true, true);

            if (spawnCrate)
            {
                SpawnPublicRewardCrate(cratePos, width);
            }

            if (!node.IsPreview && settings.EnableRewards && notifyTargets.Count > 0)
            {
                int crateMins = Mathf.Max(1, Mathf.RoundToInt(CrateLifetimeSeconds / 60f));
                string crateKey = width >= 30 ? "CrateHackable" : "CrateElite";
                foreach (ulong uid in notifyTargets)
                {
                    BasePlayer p = BasePlayer.FindByID(uid);
                    if (p == null || !p.IsConnected) continue;
                    if (spawnCrate)
                    {
                        SendReply(p, Msg("NodeCompletedCrate", p, Msg(crateKey, p), crateMins));
                    }
                    else
                    {
                        SendReply(p, Msg("NodeCompleted", p));
                    }
                }
            }
        }

        private void SpawnPublicRewardCrate(Vector3 landingPos, int width)
        {
            string prefab = width >= 30 ? HackableCratePrefab : EliteCratePrefab;
            Vector3 pos = GroundPosition(landingPos) + Vector3.up * 0.25f;

            LootContainer crate = GameManager.server.CreateEntity(prefab, pos, Quaternion.identity) as LootContainer;
            if (crate == null) return;

            crate.enableSaving = false;
            crate.OwnerID = 0UL; // Public loot: never protected by EventCore/PreventLooting
            crate.minSecondsBetweenRefresh = 0f;
            crate.maxSecondsBetweenRefresh = 0f;

            if (crate is HackableLockedCrate preHlc)
            {
                preHlc.shouldDecay = false;
                preHlc.shouldParent = false;
            }

            crate.Spawn();
            crate.CancelInvoke(crate.SpawnLoot);

            if (crate is HackableLockedCrate hlc)
            {
                hlc.CancelInvoke(hlc.HackProgress);
                hlc.CancelInvoke(hlc.DelayedDestroy);
                using (var flags = hlc.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                {
                    flags.Set(BaseEntity.Flags.Reserved1, false);
                    flags.Set(BaseEntity.Flags.Reserved3, true);
                    flags.Set(BaseEntity.Flags.Locked, false);
                }
                hlc.isLootable = true;
                hlc.SendNetworkUpdate();

                if (CrateMapMarkerField != null)
                {
                    BaseEntity marker = CrateMapMarkerField.GetValue(hlc) as BaseEntity;
                    if (marker != null && !marker.IsDestroyed) marker.Kill();
                    CrateMapMarkerField.SetValue(hlc, null);
                }
            }

            cratesByNetId[crate.net.ID.Value] = new RewardCrate
            {
                NetId = crate.net.ID.Value,
                Container = crate,
                ExpiresAtRt = Time.realtimeSinceStartup + CrateLifetimeSeconds
            };
        }

        private DeliveryResult DeliverItemToPlayer(ulong playerId, Vector3 fallbackPos, string shortname, int totalAmount, BaseEntity.GiveItemReason reason = BaseEntity.GiveItemReason.ResourceHarvested)
        {
            var result = default(DeliveryResult);
            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null || totalAmount <= 0) return result;

            int stackLimit = Math.Max(1, def.stackable);
            int remaining = totalAmount;

            BasePlayer online = BasePlayer.FindByID(playerId);
            bool giveToInventory = online != null && online.IsConnected && !online.IsDead();
            Vector3 dropPos = ResolveDropPosition(playerId, online, fallbackPos);

            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, stackLimit);
                remaining -= chunk;

                Item item = ItemManager.Create(def, chunk);
                if (item == null) break;

                StoreItemForPlayer(online, giveToInventory, item, dropPos, ref result);
            }

            if (giveToInventory)
            {
                if (result.Given > 0 && settings.Notifications.EnableInventoryBanners)
                {
                    online.Command("note.inv", def.itemid, result.Given, string.Empty, (int)reason);
                }
                if (result.Dropped > 0)
                {
                    SendCooldownNotice(online, "bagfull", settings.Notifications.BagFullNoticeCooldownSeconds, "BagFullDropped");
                }
            }

            return result;
        }

        private DeliveryResult DeliverPowderToPlayer(ulong playerId, Vector3 fallbackPos, int totalAmount)
        {
            var result = default(DeliveryResult);
            if (ZaoPills == null || !ZaoPills.IsLoaded || totalAmount <= 0) return result;

            int stackLimit = ZaoPills.Call("ZaoPills_GetMeteorPowderStackLimit") is int limit && limit > 0 ? limit : 1000;
            int remaining = totalAmount;

            BasePlayer online = BasePlayer.FindByID(playerId);
            bool giveToInventory = online != null && online.IsConnected && !online.IsDead();
            Vector3 dropPos = ResolveDropPosition(playerId, online, fallbackPos);

            int powderItemId = 0;

            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, stackLimit);
                remaining -= chunk;

                Item item = ZaoPills.Call("ZaoPills_CreateMeteorPowder", chunk) as Item;
                if (item == null) break;

                if (powderItemId == 0 && item.info != null)
                {
                    powderItemId = item.info.itemid;
                }

                StoreItemForPlayer(online, giveToInventory, item, dropPos, ref result);
            }

            if (giveToInventory)
            {
                if (result.Given > 0 && powderItemId != 0 && settings.Notifications.EnableInventoryBanners)
                {
                    string displayName = Msg("MineralPowderName", online);
                    online.Command("note.inv", powderItemId, result.Given, displayName, (int)BaseEntity.GiveItemReason.ResourceHarvested);
                }
                if (result.Dropped > 0)
                {
                    SendCooldownNotice(online, "bagfull", settings.Notifications.BagFullNoticeCooldownSeconds, "BagFullDropped");
                }
            }

            return result;
        }

        private void StoreItemForPlayer(BasePlayer online, bool giveToInventory, Item item, Vector3 dropPos, ref DeliveryResult result)
        {
            if (item == null) return;
            int originalAmount = item.amount;

            if (!giveToInventory)
            {
                DropPublicItem(item, dropPos);
                result.Dropped += originalAmount;
                return;
            }

            bool stored = online.inventory.GiveItem(item);
            if (!stored && settings.OverflowToWearableBackpack && !item.IsRemoved() && item.amount > 0)
            {
                ItemContainer wearBackpack = online.inventory.GetBackpackWithInventory()?.contents;
                if (wearBackpack != null)
                {
                    stored = item.MoveToContainer(wearBackpack);
                }
            }

            if (stored || item.IsRemoved() || item.amount <= 0)
            {
                result.Given += originalAmount;
                return;
            }

            int partialGiven = Math.Max(0, originalAmount - item.amount);
            result.Given += partialGiven;
            result.Dropped += item.amount;
            DropPublicItem(item, dropPos);
        }

        private Vector3 ResolveDropPosition(ulong playerId, BasePlayer online, Vector3 fallbackPos)
        {
            if (online != null && online.IsConnected && !online.IsDead())
            {
                return GroundPosition(online.transform.position) + Vector3.up * 0.3f;
            }
            if (playerLastPos.TryGetValue(playerId, out Vector3 last))
            {
                return GroundPosition(last) + Vector3.up * 0.3f;
            }
            return GroundPosition(fallbackPos) + Vector3.up * 0.3f;
        }

        private static void DropPublicItem(Item item, Vector3 pos)
        {
            BaseEntity dropped = item.Drop(pos, Vector3.up * 0.5f);
            if (dropped != null)
            {
                dropped.OwnerID = 0UL;
                if (dropped is DroppedItem di) di.DroppedBy = 0UL;
            }
        }

        #endregion

        #region Sweep, Cleanup & Native Hooks

        private void TickSweep()
        {
            float rtNow = Time.realtimeSinceStartup;

            // Update owner positions for attached C4 & prune dead C4
            foreach (AttachedCharge charge in new List<AttachedCharge>(chargesByNetId.Values))
            {
                if (charge.Consumed || charge.Explosive == null || charge.Explosive.IsDestroyed)
                {
                    chargesByNetId.Remove(charge.NetId);
                    if (!charge.Consumed && charge.Node != null)
                    {
                        charge.Node.Reserved = Math.Max(0, charge.Node.Reserved - charge.ReservedOre);
                    }
                    continue;
                }
                if (charge.OwnerId != 0UL)
                {
                    BasePlayer p = BasePlayer.FindByID(charge.OwnerId);
                    if (p != null && p.IsConnected && !p.IsDead())
                    {
                        charge.LastOwnerPos = p.transform.position;
                        playerLastPos[charge.OwnerId] = p.transform.position;
                    }
                }
            }

            // Expire manual / preview nodes
            foreach (MeteorNode node in new List<MeteorNode>(nodesById.Values))
            {
                if (node.Ore == null || node.Ore.IsDestroyed)
                {
                    DestroyNode(node, true);
                }
                else if (node.ExpiresAtRt > 0f && rtNow >= node.ExpiresAtRt)
                {
                    DestroyNode(node, true);
                }
            }

            // Expire or clean emptied public reward crates
            foreach (RewardCrate rc in new List<RewardCrate>(cratesByNetId.Values))
            {
                if (rc.Container == null || rc.Container.IsDestroyed)
                {
                    cratesByNetId.Remove(rc.NetId);
                }
                else if (rtNow >= rc.ExpiresAtRt || (rc.Container.inventory != null && rc.Container.inventory.itemList.Count == 0))
                {
                    cratesByNetId.Remove(rc.NetId);
                    if (rc.Container.inventory != null)
                    {
                        rc.Container.inventory.Clear();
                        ItemManager.DoRemoves();
                    }
                    rc.Container.Kill();
                }
            }
        }

        private object OnLootSpawn(LootContainer container)
        {
            if (cratesByNetId.Count == 0 || container?.net == null) return null;
            return cratesByNetId.ContainsKey(container.net.ID.Value) ? (object)true : null;
        }

        private object ShouldBLPopulate_Container(ulong id)
        {
            return cratesByNetId.ContainsKey(id) ? (object)false : null;
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (nodesByNetId.Count == 0 && chargesByNetId.Count == 0 && cratesByNetId.Count == 0) return;
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            cratesByNetId.Remove(id);

            if (chargesByNetId.TryGetValue(id, out AttachedCharge charge))
            {
                chargesByNetId.Remove(id);
                if (!charge.Consumed && charge.Node != null)
                {
                    charge.Node.Reserved = Math.Max(0, charge.Node.Reserved - charge.ReservedOre);
                }
            }

            if (nodesByNetId.TryGetValue(id, out MeteorNode node))
            {
                bool wasInFlight = node.InFlight;
                node.InFlight = false;
                flights.Remove(node);
                EnsureFlightTimerState();
                RemoveNodeMarker(node);
                nodesByNetId.Remove(id);
                nodesById.Remove(node.Id);
                PruneCooldownsForNode(node.Id);
                ClearProgressHudsForNode(node, false);
                if (wasInFlight) OnWaveFlightEnded(node, false);
            }
        }

        private void ClearEventWaveNodesOnly()
        {
            foreach (MeteorNode node in new List<MeteorNode>(nodesById.Values))
            {
                if (node.IsEventWave) DestroyNode(node, true);
            }
        }

        private void ClearAllNodesAndCharges(bool refundCharges)
        {
            foreach (MeteorNode node in new List<MeteorNode>(nodesById.Values))
            {
                DestroyNode(node, refundCharges);
            }
        }

        private void ClearAllCrates()
        {
            foreach (RewardCrate rc in new List<RewardCrate>(cratesByNetId.Values))
            {
                if (rc.Container != null && !rc.Container.IsDestroyed)
                {
                    rc.Container.inventory?.Clear();
                    ItemManager.DoRemoves();
                    rc.Container.Kill();
                }
            }
            cratesByNetId.Clear();
        }

        private void DestroyNode(MeteorNode node, bool refundPendingCharges, bool completed = false)
        {
            if (node == null) return;

            bool wasInFlight = node.InFlight;
            node.InFlight = false;
            flights.Remove(node);
            EnsureFlightTimerState();

            RemoveNodeMarker(node);
            nodesById.Remove(node.Id);
            nodesByNetId.Remove(node.NetId);
            PruneCooldownsForNode(node.Id);
            FlushPendingNoticesForNode(node.Id);
            ClearProgressHudsForNode(node, completed);

            Dictionary<ulong, int> refundedCounts = null;
            foreach (AttachedCharge charge in new List<AttachedCharge>(chargesByNetId.Values))
            {
                if (charge.Node != node) continue;
                charge.Consumed = true;
                chargesByNetId.Remove(charge.NetId);

                if (charge.Explosive != null && !charge.Explosive.IsDestroyed)
                {
                    charge.Explosive.Kill();
                }
                if (refundPendingCharges && !node.IsPreview && settings.EnableRewards && charge.OwnerId != 0UL)
                {
                    DeliverItemToPlayer(charge.OwnerId, charge.LastOwnerPos, "explosive.timed", 1, BaseEntity.GiveItemReason.PickedUp);
                    if (refundedCounts == null) refundedCounts = new Dictionary<ulong, int>();
                    refundedCounts.TryGetValue(charge.OwnerId, out int count);
                    refundedCounts[charge.OwnerId] = count + 1;
                }
            }

            if (refundedCounts != null && !unloading)
            {
                foreach (KeyValuePair<ulong, int> kv in refundedCounts)
                {
                    QueueC4RefundNotice(kv.Key, "C4RefundCleared", kv.Value);
                }
            }

            if (node.Ore != null && !node.Ore.IsDestroyed)
            {
                node.Ore.Kill();
            }

            if (wasInFlight)
            {
                OnWaveFlightEnded(node, false);
            }
        }

        #endregion

        #region Player HUD, Banners & Coalesced Notices

        private void PruneCooldownsForNode(int nodeId)
        {
            string suffix = ":" + nodeId;
            if (mineCooldowns.Count > 0)
            {
                var removeMine = new List<string>();
                foreach (string key in mineCooldowns.Keys)
                {
                    if (key.EndsWith(suffix, StringComparison.Ordinal)) removeMine.Add(key);
                }
                for (int i = 0; i < removeMine.Count; i++) mineCooldowns.Remove(removeMine[i]);
            }

            if (noticeCooldowns.Count > 0)
            {
                var removeNotice = new List<string>();
                foreach (string key in noticeCooldowns.Keys)
                {
                    if (key.EndsWith(suffix, StringComparison.Ordinal)) removeNotice.Add(key);
                }
                for (int i = 0; i < removeNotice.Count; i++) noticeCooldowns.Remove(removeNotice[i]);
            }
        }

        private void PruneCooldownsForPlayer(ulong userId)
        {
            string prefix = userId + ":";
            if (mineCooldowns.Count > 0)
            {
                var removeMine = new List<string>();
                foreach (string key in mineCooldowns.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.Ordinal)) removeMine.Add(key);
                }
                for (int i = 0; i < removeMine.Count; i++) mineCooldowns.Remove(removeMine[i]);
            }

            if (noticeCooldowns.Count > 0)
            {
                var removeNotice = new List<string>();
                foreach (string key in noticeCooldowns.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.Ordinal)) removeNotice.Add(key);
                }
                for (int i = 0; i < removeNotice.Count; i++) noticeCooldowns.Remove(removeNotice[i]);
            }
        }

        private void SendCooldownNotice(BasePlayer player, string scopeKey, float cooldownSeconds, string msgKey, params object[] args)
        {
            if (player == null || !player.IsConnected) return;
            float rtNow = Time.realtimeSinceStartup;
            string key = player.userID + ":" + scopeKey;
            if (noticeCooldowns.TryGetValue(key, out float last) && rtNow - last < cooldownSeconds) return;
            noticeCooldowns[key] = rtNow;
            SendReply(player, Msg(msgKey, player, args));
        }

        private HashSet<ulong> CollectCompletionRecipients(MeteorNode node)
        {
            var recipients = new HashSet<ulong>(node.Contributors);
            float radius = settings.Notifications.CompletionNotifyRadius;
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected) continue;
                if (FlatDistance(p.transform.position, node.LandingPos) <= radius)
                {
                    recipients.Add(p.userID);
                }
            }
            return recipients;
        }

        private string FormatNodeStatus(MeteorNode node, BasePlayer player)
        {
            if (node == null || node.Remaining <= 0)
            {
                return Msg("StatusCompleted", player);
            }
            if (node.Available <= 0)
            {
                return Msg("StatusQuotaFull", player);
            }
            return Msg("StatusOpen", player, FormatNumber(player, node.Available));
        }

        private string FormatNumber(BasePlayer player, int value)
        {
            NumberFormatInfo format = PlayerLanguage(player?.UserIDString) == "ru"
                ? RussianNumbers
                : CultureInfo.InvariantCulture.NumberFormat;
            return value.ToString("N0", format);
        }

        private void QueueC4AttachNotice(BasePlayer player, MeteorNode node, int reservedOre)
        {
            if (player == null || node == null) return;
            string key = player.userID + ":" + node.Id;
            if (!pendingAttachByKey.TryGetValue(key, out PendingC4Attach pending))
            {
                pending = new PendingC4Attach
                {
                    Key = key,
                    PlayerId = player.userID,
                    NodeId = node.Id,
                    Mineral = node.Mineral
                };
                pendingAttachByKey[key] = pending;
            }

            pending.Count++;
            pending.ReservedOre += reservedOre;
            pending.FlushTimer?.Destroy();

            if (node.Available <= 0)
            {
                FlushC4AttachNotice(pending);
                return;
            }

            pending.FlushTimer = timer.Once(settings.Notifications.C4AttachMergeSeconds, () => FlushC4AttachNotice(pending));
        }

        private void FlushC4AttachNotice(PendingC4Attach pending)
        {
            if (pending == null) return;
            pending.FlushTimer?.Destroy();
            pending.FlushTimer = null;
            if (!pendingAttachByKey.Remove(pending.Key) || unloading) return;

            BasePlayer p = BasePlayer.FindByID(pending.PlayerId);
            if (p == null || !p.IsConnected) return;

            nodesById.TryGetValue(pending.NodeId, out MeteorNode node);
            string msgKey = settings.EnableRewards ? "C4ReservedBatch" : "C4ReservedBatchDry";
            SendReply(p, Msg(msgKey, p,
                pending.Count,
                FormatNumber(p, pending.ReservedOre),
                Msg("Mineral." + pending.Mineral, p),
                FormatNodeStatus(node, p)));
        }

        private void QueueC4BlastNotice(BasePlayer player, MeteorNode node, int oreAmount, int powderAmount)
        {
            if (player == null || node == null) return;
            string key = player.userID + ":" + node.Id;
            if (!pendingBlastByKey.TryGetValue(key, out PendingC4Blast pending))
            {
                pending = new PendingC4Blast
                {
                    Key = key,
                    PlayerId = player.userID,
                    NodeId = node.Id,
                    Mineral = node.Mineral
                };
                pendingBlastByKey[key] = pending;
            }

            pending.Count++;
            pending.Ore += oreAmount;
            pending.Powder += powderAmount;
            pending.FlushTimer?.Destroy();

            if (node.Remaining <= 0)
            {
                FlushC4BlastNotice(pending);
                return;
            }

            pending.FlushTimer = timer.Once(settings.Notifications.C4BlastMergeSeconds, () => FlushC4BlastNotice(pending));
        }

        private void FlushC4BlastNotice(PendingC4Blast pending)
        {
            if (pending == null) return;
            pending.FlushTimer?.Destroy();
            pending.FlushTimer = null;
            if (!pendingBlastByKey.Remove(pending.Key) || unloading) return;

            BasePlayer p = BasePlayer.FindByID(pending.PlayerId);
            if (p == null || !p.IsConnected) return;

            nodesById.TryGetValue(pending.NodeId, out MeteorNode node);
            string status = FormatNodeStatus(node, p);
            string mineralName = Msg("Mineral." + pending.Mineral, p);

            if (!settings.EnableRewards)
            {
                SendReply(p, Msg("C4BlastBatchDry", p, pending.Count, FormatNumber(p, pending.Ore), mineralName, status));
                return;
            }

            if (pending.Powder > 0)
            {
                SendReply(p, Msg("C4BlastBatchPowder", p, pending.Count, FormatNumber(p, pending.Ore),
                    mineralName, FormatNumber(p, pending.Powder), status));
            }
            else
            {
                SendReply(p, Msg("C4BlastBatch", p, pending.Count, FormatNumber(p, pending.Ore), mineralName, status));
            }
        }

        private void QueueC4RefundNotice(ulong playerId, string reasonKey, int count)
        {
            if (playerId == 0UL || count <= 0 || unloading) return;
            string key = playerId + ":" + reasonKey;
            if (!pendingRefundByKey.TryGetValue(key, out PendingC4Refund pending))
            {
                pending = new PendingC4Refund
                {
                    Key = key,
                    PlayerId = playerId,
                    ReasonKey = reasonKey
                };
                pendingRefundByKey[key] = pending;
            }

            pending.Count += count;
            pending.FlushTimer?.Destroy();
            pending.FlushTimer = timer.Once(0.8f, () => FlushC4RefundNotice(pending));
        }

        private void FlushC4RefundNotice(PendingC4Refund pending)
        {
            if (pending == null) return;
            pending.FlushTimer?.Destroy();
            pending.FlushTimer = null;
            if (!pendingRefundByKey.Remove(pending.Key) || unloading) return;

            BasePlayer p = BasePlayer.FindByID(pending.PlayerId);
            if (p == null || !p.IsConnected) return;

            SendReply(p, Msg(pending.ReasonKey, p, pending.Count));
        }

        private void FlushPendingNoticesForNode(int nodeId)
        {
            foreach (PendingC4Attach attach in new List<PendingC4Attach>(pendingAttachByKey.Values))
            {
                if (attach.NodeId == nodeId) FlushC4AttachNotice(attach);
            }
            foreach (PendingC4Blast blast in new List<PendingC4Blast>(pendingBlastByKey.Values))
            {
                if (blast.NodeId == nodeId) FlushC4BlastNotice(blast);
            }
        }

        private void ClearAllPendingNotices()
        {
            foreach (PendingC4Attach attach in pendingAttachByKey.Values) attach.FlushTimer?.Destroy();
            pendingAttachByKey.Clear();

            foreach (PendingC4Blast blast in pendingBlastByKey.Values) blast.FlushTimer?.Destroy();
            pendingBlastByKey.Clear();

            foreach (PendingC4Refund refund in pendingRefundByKey.Values) refund.FlushTimer?.Destroy();
            pendingRefundByKey.Clear();
        }

        private void UpdateProgressHud(BasePlayer player, MeteorNode node, int addedOre, int addedPowder, int addedC4, bool forceRender)
        {
            if (!settings.Notifications.EnableProgressHud || unloading || player == null || !player.IsConnected || node == null) return;

            if (!hudByPlayer.TryGetValue(player.userID, out PlayerHudState state))
            {
                state = new PlayerHudState { NodeId = node.Id };
                hudByPlayer[player.userID] = state;
            }
            else if (state.NodeId != node.Id)
            {
                state.NodeId = node.Id;
                state.SessionOre = 0;
                state.SessionPowder = 0;
                state.SessionC4Attached = 0;
            }

            state.SessionOre += addedOre;
            state.SessionPowder += addedPowder;
            state.SessionC4Attached += addedC4;

            float holdSeconds = node.Remaining <= 0
                ? Math.Min(2.5f, settings.Notifications.HudHoldSeconds)
                : settings.Notifications.HudHoldSeconds;

            ulong uid = player.userID;
            state.HideTimer?.Destroy();
            state.HideTimer = timer.Once(holdSeconds, () => DestroyProgressHud(uid));

            float rtNow = Time.realtimeSinceStartup;
            if (!forceRender && rtNow - state.LastRenderRt < settings.Notifications.HudMinRefreshSeconds) return;
            state.LastRenderRt = rtNow;

            RenderProgressHud(player, node, state);
        }

        private void RenderProgressHud(BasePlayer player, MeteorNode node, PlayerHudState state)
        {
            CuiHelper.DestroyUi(player, ProgressHudUi);

            float total = Math.Max(1, node.TotalStock);
            float availFrac = Mathf.Clamp01(node.Available / total);
            float remFrac = Mathf.Clamp01(node.Remaining / total);
            bool completed = node.Remaining <= 0;
            bool quotaFull = !completed && node.Available <= 0;

            string accentColor = completed
                ? HudDoneAccentColor
                : (quotaFull ? HudFullAccentColor : (node.Width >= 30 ? HudLargeAccentColor : HudGoldColor));
            string availBarColor = node.Width >= 30 ? HudLargeAccentColor : HudGoldFillColor;

            string tierKey = node.Width >= 30 ? "TierLarge" : (node.Width >= 20 ? "TierMedium" : "TierSmall");
            string mineralKey = node.Mineral == "metal" ? "HudMetal" : "Mineral." + node.Mineral;
            string headerText = Msg("HudHeader", player, Msg(tierKey, player), Msg(mineralKey, player), node.Width);

            string rightStateText;
            if (completed)
            {
                rightStateText = Msg("HudStateDone", player);
            }
            else if (quotaFull)
            {
                rightStateText = Msg("HudStateReserved", player);
            }
            else
            {
                int pct = Mathf.Clamp(Mathf.RoundToInt(availFrac * 100f), 1, 100);
                rightStateText = Msg("HudStateOpen", player, pct);
            }

            string leftFooterText;
            if (completed)
            {
                leftFooterText = Msg("StatusCompleted", player);
            }
            else if (quotaFull)
            {
                leftFooterText = Msg("HudStockLocked", player, FormatNumber(player, node.Reserved));
            }
            else if (node.Reserved > 0)
            {
                leftFooterText = Msg("HudStockSplit", player, FormatNumber(player, node.Available), FormatNumber(player, node.Reserved));
            }
            else
            {
                leftFooterText = Msg("HudStockOpen", player, FormatNumber(player, node.Available), FormatNumber(player, node.TotalStock));
            }

            string rightFooterText = string.Empty;
            if (state.SessionOre > 0 && state.SessionPowder > 0)
            {
                rightFooterText = Msg("HudGainOrePowder", player, FormatNumber(player, state.SessionOre), FormatNumber(player, state.SessionPowder));
            }
            else if (state.SessionOre > 0)
            {
                rightFooterText = Msg("HudGainOre", player, FormatNumber(player, state.SessionOre));
            }
            else if (state.SessionC4Attached > 0)
            {
                rightFooterText = Msg("HudGainC4", player, state.SessionC4Attached);
            }

            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = HudLineColor, BlocksRaycast = false },
                RectTransform =
                {
                    AnchorMin = settings.Notifications.HudAnchorMin,
                    AnchorMax = settings.Notifications.HudAnchorMax,
                    OffsetMin = "-185 -34",
                    OffsetMax = "185 34"
                },
                CursorEnabled = false,
                KeyboardEnabled = false
            }, "Hud", ProgressHudUi);

            string body = ProgressHudUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = HudBgColor, BlocksRaycast = false },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, ProgressHudUi, body);

            // Left accent bar
            ui.Add(new CuiPanel
            {
                Image = { Color = accentColor, BlocksRaycast = false },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
            }, body);

            // Top row: mineral title (left) + status badge (right)
            ui.Add(new CuiLabel
            {
                Text = { Text = headerText, Align = TextAnchor.MiddleLeft, FontSize = 12, Color = HudTitleColor },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "12 -24", OffsetMax = "-105 -4" }
            }, body);

            ui.Add(new CuiLabel
            {
                Text = { Text = rightStateText, Align = TextAnchor.MiddleRight, FontSize = 11, Color = quotaFull ? HudReservedFillColor : (completed ? HudDoneAccentColor : HudTextColor) },
                RectTransform = { AnchorMin = "1 1", AnchorMax = "1 1", OffsetMin = "-105 -24", OffsetMax = "-12 -4" }
            }, body);

            // Middle progress track: available segment + reserved C4 segment
            string barBgName = ProgressHudUi + ".Bar";
            ui.Add(new CuiPanel
            {
                Image = { Color = HudBarBgColor, BlocksRaycast = false },
                RectTransform = { AnchorMin = "0 0.5", AnchorMax = "1 0.5", OffsetMin = "12 -4", OffsetMax = "-12 4" }
            }, body, barBgName);

            if (availFrac > 0.001f)
            {
                ui.Add(new CuiPanel
                {
                    Image = { Color = availBarColor, BlocksRaycast = false },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = $"{availFrac.ToString("0.####", CultureInfo.InvariantCulture)} 1" }
                }, barBgName);
            }

            if (remFrac > availFrac + 0.001f)
            {
                ui.Add(new CuiPanel
                {
                    Image = { Color = HudReservedFillColor, BlocksRaycast = false },
                    RectTransform =
                    {
                        AnchorMin = $"{availFrac.ToString("0.####", CultureInfo.InvariantCulture)} 0",
                        AnchorMax = $"{remFrac.ToString("0.####", CultureInfo.InvariantCulture)} 1"
                    }
                }, barBgName);
            }

            // Bottom row: stock details (left) + session gain (right)
            ui.Add(new CuiLabel
            {
                Text = { Text = leftFooterText, Align = TextAnchor.MiddleLeft, FontSize = 11, Color = HudMutedColor },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "12 4", OffsetMax = "-145 23" }
            }, body);

            if (!string.IsNullOrEmpty(rightFooterText))
            {
                ui.Add(new CuiLabel
                {
                    Text = { Text = rightFooterText, Align = TextAnchor.MiddleRight, FontSize = 11, Color = HudTextColor },
                    RectTransform = { AnchorMin = "1 0", AnchorMax = "1 0", OffsetMin = "-150 4", OffsetMax = "-12 23" }
                }, body);
            }

            CuiHelper.AddUi(player, ui);
        }

        private void DestroyProgressHud(ulong userId, BasePlayer knownPlayer = null)
        {
            if (hudByPlayer.TryGetValue(userId, out PlayerHudState state))
            {
                state.HideTimer?.Destroy();
                state.HideTimer = null;
                hudByPlayer.Remove(userId);
            }

            BasePlayer player = knownPlayer ?? BasePlayer.FindByID(userId);
            if (player != null && player.IsConnected)
            {
                CuiHelper.DestroyUi(player, ProgressHudUi);
            }
        }

        private void ClearProgressHudsForNode(MeteorNode node, bool keepCompletedBriefly)
        {
            if (node == null || hudByPlayer.Count == 0) return;
            foreach (KeyValuePair<ulong, PlayerHudState> kv in new List<KeyValuePair<ulong, PlayerHudState>>(hudByPlayer))
            {
                if (kv.Value.NodeId != node.Id) continue;
                if (!keepCompletedBriefly)
                {
                    DestroyProgressHud(kv.Key);
                    continue;
                }

                BasePlayer p = BasePlayer.FindByID(kv.Key);
                if (p == null || !p.IsConnected || unloading)
                {
                    DestroyProgressHud(kv.Key, p);
                    continue;
                }

                ulong uid = kv.Key;
                kv.Value.HideTimer?.Destroy();
                kv.Value.HideTimer = timer.Once(Math.Min(2.5f, settings.Notifications.HudHoldSeconds), () => DestroyProgressHud(uid));
                RenderProgressHud(p, node, kv.Value);
            }
        }

        private void ClearAllProgressHuds()
        {
            foreach (ulong uid in new List<ulong>(hudByPlayer.Keys))
            {
                DestroyProgressHud(uid);
            }
            hudByPlayer.Clear();
        }

        #endregion

        #region Map Markers via EventCore

        private void EnsureNodeMarker(MeteorNode node)
        {
            if (node == null || !ShouldShowMarker(node))
            {
                RemoveNodeMarker(node);
                return;
            }
            if (!string.IsNullOrEmpty(node.MarkerId)) return;

            string color = node.Width >= 30 ? settings.MapMarkers.LargeColorHex : settings.MapMarkers.SmallMediumColorHex;
            string label = BuildNodeMarkerLabel(node);

            node.MarkerId = EventCore?.Call(
                "CreateMarker",
                EventTag,
                node.LandingPos,
                label,
                settings.MapMarkers.Radius,
                color,
                settings.MapMarkers.Alpha,
                settings.MapMarkers.OutlineHex) as string;
        }

        private void RemoveNodeMarker(MeteorNode node)
        {
            if (node == null || string.IsNullOrEmpty(node.MarkerId)) return;
            EventCore?.Call("RemoveMarker", node.MarkerId);
            node.MarkerId = null;
        }

        private void RefreshAllNodeMarkers()
        {
            foreach (MeteorNode node in nodesById.Values)
            {
                if (ShouldShowMarker(node)) EnsureNodeMarker(node);
                else RemoveNodeMarker(node);
            }
        }

        private bool ShouldShowMarker(MeteorNode node)
        {
            if (node == null || !settings.MapMarkers.Enabled) return false;
            if (!node.IsEventWave || node.IsPreview || node.InFlight || node.Completing || node.Remaining <= 0) return false;
            if (node.Width >= 30) return settings.MapMarkers.ShowLarge;
            if (node.Width >= 20) return settings.MapMarkers.ShowMedium;
            return settings.MapMarkers.ShowSmall;
        }

        private string BuildNodeMarkerLabel(MeteorNode node)
        {
            string mapKey = node.Width >= 30 ? "MapLarge" : (node.Width >= 20 ? "MapMedium" : "MapSmall");
            string mineralKey = "Mineral." + node.Mineral;
            string mode = settings.MapMarkers.LabelLanguage ?? "trilingual";

            if (mode.Equals("trilingual", StringComparison.OrdinalIgnoreCase))
            {
                // All players share this marker. Print the width once to keep the label short.
                string tier = node.Width >= 30 ? "TierLarge" : (node.Width >= 20 ? "TierMedium" : "TierSmall");
                string zh = MsgLang(tier, "zh-CN") + "流星矿";
                string en = MsgLang(tier, "en") + " Meteor";
                string ru = MsgLang(tier, "ru") + " метеорит";
                string minerals = MsgLang(mineralKey, "zh-CN") + "/" + MsgLang(mineralKey, "en") + "/" + MsgLang(mineralKey, "ru");
                return $"{zh}/{en}/{ru} | {minerals} | Ø{node.Width}m";
            }
            if (mode.Equals("bilingual", StringComparison.OrdinalIgnoreCase))
            {
                string zh = MsgLang(mapKey, "zh-CN", MsgLang(mineralKey, "zh-CN"), node.Width);
                string en = MsgLang(mapKey, "en", MsgLang(mineralKey, "en"), node.Width);
                return zh + " / " + en;
            }
            if (mode.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) mode = "ru";
            return MsgLang(mapKey, mode, MsgLang(mineralKey, mode), node.Width);
        }

        #endregion

        #region Helpers

        private MeteorNode ResolveNodeFromTarget(BaseEntity ent)
        {
            BaseEntity cur = ent;
            for (int depth = 0; depth < 4 && cur != null; depth++)
            {
                if (cur.net != null)
                {
                    if (nodesByNetId.TryGetValue(cur.net.ID.Value, out MeteorNode node)) return node;
                    if (chargesByNetId.TryGetValue(cur.net.ID.Value, out AttachedCharge charge)) return charge.Node;
                }
                BaseEntity parent = cur.GetParentEntity();
                if (ReferenceEquals(parent, cur)) break;
                cur = parent;
            }
            return null;
        }

        private int GetPowderBudget(string mineral, int tierIdx)
        {
            if (!settings.MedicinePowder.Enabled || settings.MedicinePowder.Budgets == null) return 0;
            if (!settings.MedicinePowder.Budgets.TryGetValue(mineral, out List<int> list) || list == null || tierIdx >= list.Count) return 0;
            return Math.Max(0, list[tierIdx]);
        }

        private bool IsZaoPillsReady()
        {
            return ZaoPills != null && ZaoPills.IsLoaded;
        }

        private static int WidthToTierIndex(int width) => width >= 30 ? 2 : (width >= 20 ? 1 : 0);

        private static string OrePrefabForMineral(string mineral)
        {
            switch (mineral)
            {
                case "metal": return MetalOrePrefab;
                case "sulfur": return SulfurOrePrefab;
                case "hqm": return HqmOrePrefab;
                default: return StoneOrePrefab;
            }
        }

        private static string RawItemShortname(string mineral)
        {
            switch (mineral)
            {
                case "metal": return "metal.ore";
                case "sulfur": return "sulfur.ore";
                case "hqm": return "hq.metal.ore";
                default: return "stones";
            }
        }

        private static string ParseMineralKey(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string low = raw.Trim().ToLowerInvariant();
            foreach (string key in MineralKeys) if (key == low) return key;
            return null;
        }

        private static bool ParseMineralWidth(string rawMineral, int rawWidth, out string mineral, out int width)
        {
            mineral = ParseMineralKey(rawMineral);
            width = Array.IndexOf(ValidWidths, rawWidth) >= 0 ? rawWidth : 0;
            return mineral != null && width > 0;
        }

        private static Vector3 GroundPosition(Vector3 pos)
        {
            if (Physics.Raycast(pos + Vector3.up * 2f, Vector3.down, out RaycastHit hit, 10f,
                LayerMask.GetMask("Terrain", "World", "Construction", "Default")))
            {
                return hit.point;
            }
            if (TerrainMeta.HeightMap != null)
            {
                return new Vector3(pos.x, TerrainMeta.HeightMap.GetHeight(pos), pos.z);
            }
            return pos;
        }

        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static float HorizontalBoundsDistance(Vector3 point, Bounds b)
        {
            float dx = Mathf.Max(0f, Mathf.Max(b.min.x - point.x, point.x - b.max.x));
            float dz = Mathf.Max(0f, Mathf.Max(b.min.z - point.z, point.z - b.max.z));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static float PointToSegmentFlatSqr(Vector3 p, Vector3 a, Vector3 b)
        {
            float abx = b.x - a.x;
            float abz = b.z - a.z;
            float apx = p.x - a.x;
            float apz = p.z - a.z;
            float lenSqr = abx * abx + abz * abz;
            float t = lenSqr > 0.0001f ? Mathf.Clamp01((apx * abx + apz * abz) / lenSqr) : 0f;
            float cx = a.x + abx * t - p.x;
            float cz = a.z + abz * t - p.z;
            return cx * cx + cz * cz;
        }

        private static long NowUnix()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        #endregion
    }
}
