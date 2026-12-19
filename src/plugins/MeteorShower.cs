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
        private const float ToolTooWeakCooldownSeconds = 8f;

        private static readonly string[] MineralKeys = { "stone", "metal", "sulfur", "hqm" };
        private static readonly int[] ValidWidths = { 10, 20, 30 };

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
        private readonly Dictionary<int, MeteorNode> nodesById = new Dictionary<int, MeteorNode>();
        private readonly Dictionary<ulong, MeteorNode> nodesByNetId = new Dictionary<ulong, MeteorNode>();
        private readonly Dictionary<ulong, AttachedCharge> chargesByNetId = new Dictionary<ulong, AttachedCharge>();
        private readonly Dictionary<ulong, RewardCrate> cratesByNetId = new Dictionary<ulong, RewardCrate>();
        private readonly Dictionary<string, float> mineCooldowns = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> weakToolNoticeAt = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, Vector3> playerLastPos = new Dictionary<ulong, Vector3>();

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
            public string LabelLanguage = "bilingual";
            public string LargeColorHex = "#FF8C1A";
            public string SmallMediumColorHex = "#33BFFF";
            public string OutlineHex = "#000000";
        }

        private sealed class MedicinePowderConfig
        {
            public bool Enabled = false;
            public Dictionary<string, List<int>> Budgets = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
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
            Launching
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
            public readonly List<PlannedMeteor> Meteors = new List<PlannedMeteor>();
            public readonly Dictionary<string, int> Rejections = new Dictionary<string, int>(StringComparer.Ordinal);
            public ObstacleSnapshot Obstacles;
        }

        private sealed class ObstacleSnapshot
        {
            public readonly List<Bounds> Buildings = new List<Bounds>();
            public readonly List<Bounds> Zones = new List<Bounds>();
            public readonly List<Vector3> Vehicles = new List<Vector3>();
            public readonly List<Vector3> NaturalResources = new List<Vector3>();
        }

        private sealed class MeteorNode
        {
            public int Id;
            public ulong NetId;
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
            if (string.IsNullOrEmpty(settings.MapMarkers.LabelLanguage)) settings.MapMarkers.LabelLanguage = "bilingual";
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
        }

        protected override void LoadDefaultMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["IncomingNow"] = "<color=#F5C97A>[Ministry of Plenty]</color> Orbital ration meteors landing now! Look up in gratitude.",
                ["IncomingWarning"] = "<color=#F5C97A>[Ministry of Plenty]</color> Orbital ration drop in ~{0}m: zero casualties, rich ore & pill powder. Bring C4 for large nodes; do not question their origin.",
                ["Postponed"] = "<color=#F5C97A>[Ministry of Plenty]</color> Orbital drop postponed—insufficient clear landing sites.",
                ["C4Reserved"] = "Meteor ore: C4 reserved {0} {1} ({2} still open).",
                ["C4ReservedDry"] = "Meteor preview: C4 reserved {0} {1} ({2} open, no items).",
                ["Gathered"] = "Meteor ore: +{0} {1} (left: {2}, reserved: {3}).",
                ["GatheredDry"] = "Meteor preview: +{0} {1} simulated (left: {2}, reserved: {3}).",
                ["RefundDry"] = "Meteor preview: C4 cancelled (simulated refund).",
                ["Mineral.stone"] = "stone",
                ["Mineral.metal"] = "metal ore",
                ["Mineral.sulfur"] = "sulfur ore",
                ["Mineral.hqm"] = "HQM ore",
                ["MapSmall"] = "Small Meteor | {0} | {1}m",
                ["MapMedium"] = "Medium Meteor | {0} | {1}m",
                ["MapLarge"] = "Large Meteor | {0} | {1}m",
                ["PowderUnavailable"] = "Life Sciences powder service is offline; this node can't be mined right now.",
                ["PowderReceived"] = "+{0} mineral powder.",
                ["ToolTooWeak"] = "Your tool barely scratches it... maybe something that goes boom?",
                ["EventsStopped"] = "Auto meteor waves stopped; active nodes cleared & C4 refunded (existing crates kept).",
                ["AllCleared"] = "All meteor nodes, C4, and reward crates cleared.",
                ["NodeCleared"] = "Meteor node and attached C4 cleared."
            };

            var zh = new Dictionary<string, string>
            {
                ["IncomingNow"] = "<color=#F5C97A>[富裕部]</color> 轨道配给陨石正在着陆！请各位居民抬头致敬。",
                ["IncomingWarning"] = "<color=#F5C97A>[富裕部]</color> 轨道空投预警：约 {0} 分钟后荒野将降落高产陨石，零伤亡且富含矿石与药粉；大型陨石需 C4 破拆，请勿质疑来源。",
                ["Postponed"] = "<color=#F5C97A>[富裕部]</color> 本波轨道空投暂缓，荒野空地不足以保证安全落点。",
                ["C4Reserved"] = "流星矿：这颗 C4 已锁定 {0} {1}（还可采 {2}）。",
                ["C4ReservedDry"] = "流星矿预览（不发物）：已锁定 {0} {1}（还可采 {2}）。",
                ["Gathered"] = "流星矿：+{0} {1}（剩余 {2}，已锁 {3}）。",
                ["GatheredDry"] = "流星矿预览：模拟 +{0} {1}（剩余 {2}，已锁 {3}）。",
                ["RefundDry"] = "流星矿预览：C4 已取消（测试模式不返还实物）。",
                ["Mineral.stone"] = "石头",
                ["Mineral.metal"] = "铁矿",
                ["Mineral.sulfur"] = "硫磺矿",
                ["Mineral.hqm"] = "高金矿",
                ["MapSmall"] = "小型流星矿 | {0} | {1}米",
                ["MapMedium"] = "中型流星矿 | {0} | {1}米",
                ["MapLarge"] = "大型流星矿 | {0} | {1}米",
                ["PowderUnavailable"] = "制药材料服务未就绪，这块流星矿暂时采不了。",
                ["PowderReceived"] = "获得矿物粉末 {0} 份。",
                ["ToolTooWeak"] = "你手里这玩意儿刨不动它……换点能炸开的？",
                ["EventsStopped"] = "流星雨已停，矿体已清理并退回 C4（已出箱子保留）。",
                ["AllCleared"] = "所有流星矿、贴附 C4 和奖励箱已清理。",
                ["NodeCleared"] = "流星矿与贴附 C4 已清理。"
            };

            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");
        }

        private string Msg(string key, BasePlayer player = null, params object[] args)
        {
            string format = lang.GetMessage(key, this, player?.UserIDString);
            if (string.IsNullOrEmpty(format)) return key;
            return args == null || args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);
        }

        private string MsgLang(string key, string langCode, params object[] args)
        {
            Dictionary<string, string> table = lang.GetMessages(langCode, this);
            string format = table != null && table.TryGetValue(key, out string val) ? val : lang.GetMessage(key, this);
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
            flightTimer = timer.Every(0.1f, TickFlights);
            sweepTimer = timer.Every(5f, TickSweep);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
        }

        private void OnNewSave(string filename)
        {
            ClearAllNodesAndCharges(true);
            ClearAllCrates();
            activeWave = null;
            CacheRoadAndRailPaths();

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

            activeWave = null;
            ClearAllNodesAndCharges(true);
            // Earned crates are public & naturally despawn; remove our markers cleanly
            EventCore?.Call("RemoveMarkersByEvent", EventTag);

            if (harmony != null)
            {
                harmony.UnpatchAll(PatchId);
                harmony = null;
            }

            SaveStore(false);

            roadRailPolylines.Clear();
            nodesById.Clear();
            nodesByNetId.Clear();
            chargesByNetId.Clear();
            cratesByNetId.Clear();
            mineCooldowns.Clear();
            weakToolNoticeAt.Clear();
            playerLastPos.Clear();
            instance = null;
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player == null || player.IsNpc) return;
            playerLastPos[player.userID] = player.transform.position;
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null || player.IsNpc) return;
            playerLastPos[player.userID] = player.transform.position;
        }

        private void LoadStore()
        {
            string wipeId = SaveRestore.WipeId ?? string.Empty;
            StoreData loaded = null;

            try
            {
                if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
                {
                    loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                }
            }
            catch (Exception ex)
            {
                PrintWarning("Could not load MeteorShower data; starting fresh: " + ex.Message);
            }

            bool sameWipe = loaded != null
                && !string.IsNullOrEmpty(wipeId)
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
            if (store == null || (!dirty && !force)) return;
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
                $"MeteorShower v{Version} Enabled={settings.Enabled} Auto={settings.Automatic} Depletion={settings.EnableDepletion} Rewards={settings.EnableRewards}",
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
                arg.ReplyWith("Usage: meteor.node.spawn stone|metal|sulfur|hqm 10|20|30 <X> <Z>");
                return;
            }
            if (nodesById.Count >= settings.MaxActiveNodes)
            {
                arg.ReplyWith("MaxActiveNodes reached.");
                return;
            }

            float x = arg.GetFloat(2);
            float z = arg.GetFloat(3);
            Vector3 landing = new Vector3(x, TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z)), z);

            MeteorNode node = SpawnLandedNode(mineral, width, landing, false, false, width >= 20);
            arg.ReplyWith(node == null
                ? "Failed to spawn meteor node."
                : $"Spawned node #{node.Id} ({mineral} {width}m) at {landing:F1}, stock={node.TotalStock}");
        }

        [ConsoleCommand("meteor.node.testnear")]
        private void CmdNodeTestNear(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (!arg.HasArgs(2) || !ParseMineralWidth(arg.GetString(0), arg.GetInt(1), out string mineral, out int width))
            {
                arg.ReplyWith("Usage: meteor.node.testnear stone|metal|sulfur|hqm 10|20|30 [radius 160..1000]");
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

            float maxRadius = Mathf.Clamp(arg.GetFloat(2, 300f), 160f, 1000f);
            ObstacleSnapshot obs = BuildObstacleSnapshot();
            float r = EffectiveRadius(width);

            for (int attempt = 0; attempt < 400; attempt++)
            {
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                float dist = UnityEngine.Random.Range(r + 120f, maxRadius);
                Vector3 candidate = target.transform.position + new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);
                if (ValidateLandingSite(candidate, width, obs, null, false, out Vector3 landing, out _))
                {
                    MeteorNode node = SpawnLandedNode(mineral, width, landing, false, false, width >= 20);
                    arg.ReplyWith(node == null
                        ? "Failed to spawn meteor node."
                        : $"Spawned test node #{node.Id} ({mineral} {width}m) dist={Vector3.Distance(target.transform.position, landing):0}m at {landing:F1}");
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

            // 1. Buildings from native BuildingManager (fast, no full serverEntities scan!)
            if (BuildingManager.server?.buildingDictionary != null)
            {
                foreach (BuildingManager.Building building in BuildingManager.server.buildingDictionary.Values)
                {
                    if (building?.buildingBlocks == null) continue;
                    for (int i = 0; i < building.buildingBlocks.Count; i++)
                    {
                        BuildingBlock block = building.buildingBlocks[i];
                        if (block == null || block.IsDestroyed) continue;
                        snap.Buildings.Add(block.WorldSpaceBounds().ToBounds());
                    }
                }
            }

            // 2. Single fast pass over saveList for player-owned deployables, vehicles & optional natural resources
            foreach (BaseEntity ent in BaseEntity.saveList)
            {
                if (ent == null || ent.IsDestroyed) continue;
                if (ent is BuildingBlock) continue; // Already captured

                if (ent.OwnerID != 0UL && !(ent is BasePlayer))
                {
                    snap.Buildings.Add(ent.WorldSpaceBounds().ToBounds());
                }
                else if (ent is BaseVehicle)
                {
                    snap.Vehicles.Add(ent.transform.position);
                }
                else if (settings.AvoidNaturalResources && (ent is OreResourceEntity || ent is TreeEntity))
                {
                    snap.NaturalResources.Add(ent.transform.position);
                }
            }

            // 3. ZoneManager exclusion zones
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
                    activeWave = null;
                    lastWaveStatus = "landed";
                    if (!wave.IsPreview) ScheduleNextWave();
                    return;
                }

                PlannedMeteor pm = wave.Meteors[nextIdx];
                pm.Launched = true;
                wave.NextLaunchAtRt = rtNow + settings.LaunchSpacingSeconds;

                if (IsLandingLocallyClear(pm.Landing, pm.Width))
                {
                    LaunchMeteor(pm, wave.IsPreview);
                }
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
                    if (!wave.IsPreview) BroadcastLocalized("IncomingNow");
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
                BroadcastLocalized("Postponed");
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

            // Buildings & player-owned structures (>= BuildingGap from outer edge)
            if (obs != null)
            {
                float bGap = r + settings.BuildingGap;
                for (int i = 0; i < obs.Buildings.Count; i++)
                {
                    if (HorizontalBoundsDistance(point, obs.Buildings[i]) < bGap)
                    {
                        reason = "Building";
                        return false;
                    }
                }

                float zGap = r + 10f;
                for (int i = 0; i < obs.Zones.Count; i++)
                {
                    if (HorizontalBoundsDistance(point, obs.Zones[i]) < zGap)
                    {
                        reason = "Zone";
                        return false;
                    }
                }

                float vGap = r + 3f;
                for (int i = 0; i < obs.Vehicles.Count; i++)
                {
                    Vector3 vp = obs.Vehicles[i];
                    if (vp.y >= point.y - 3f && vp.y <= point.y + width * 1.2f && FlatDistance(point, vp) < vGap)
                    {
                        reason = "Vehicle";
                        return false;
                    }
                }

                if (settings.AvoidNaturalResources)
                {
                    float resGap = r + 5f;
                    for (int i = 0; i < obs.NaturalResources.Count; i++)
                    {
                        if (FlatDistance(point, obs.NaturalResources[i]) < resGap)
                        {
                            reason = "Resource";
                            return false;
                        }
                    }
                }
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
            if (obs == null || obs.Buildings.Count == 0) return true;
            float margin = EffectiveRadius(width) * 2f + 4f;

            for (int s = 0; s <= 12; s++)
            {
                float t = s / 12f;
                Vector3 pos = new Vector3(
                    Mathf.Lerp(start.x, landing.x, t),
                    start.y + (landing.y - start.y) * t * t,
                    Mathf.Lerp(start.z, landing.z, t));

                for (int i = 0; i < obs.Buildings.Count; i++)
                {
                    Bounds b = obs.Buildings[i];
                    if (pos.y <= b.max.y + margin && HorizontalBoundsDistance(pos, b) < margin)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private bool IsLandingLocallyClear(Vector3 landing, int width)
        {
            float r = EffectiveRadius(width);
            if (IsAnyPlayerNear(landing, r + 5f, width)) return false;

            // Lightweight local sphere check against newly placed player buildings/vehicles (O(local), zero full-server scan)
            Collider[] cols = Physics.OverlapSphere(landing + Vector3.up * 2f, r + 8f,
                LayerMask.GetMask("Construction", "Deployed", "Vehicle World", "Vehicle Detailed", "Vehicle Large"),
                QueryTriggerInteraction.Ignore);

            for (int i = 0; i < cols.Length; i++)
            {
                BaseEntity ent = cols[i]?.ToBaseEntity();
                if (ent == null || ent.IsDestroyed) continue;
                if (ent is BuildingBlock || ent is BaseVehicle || (ent.OwnerID != 0UL && !(ent is BasePlayer)))
                {
                    return false;
                }
            }
            return true;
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

        private void LaunchMeteor(PlannedMeteor pm, bool isPreview)
        {
            if (nodesById.Count >= settings.MaxActiveNodes) return;

            MeteorNode node = CreateOreNode(pm.Mineral, pm.Width, pm.Start, pm.Landing, true, true, isPreview, pm.ContainsCrate);
            if (node == null) return;

            node.FlightStartedAt = Time.realtimeSinceStartup;
            node.FlightDuration = settings.FlightSeconds;
        }

        private void TickFlights()
        {
            if (nodesById.Count == 0) return;

            float rtNow = Time.realtimeSinceStartup;
            List<MeteorNode> snapshot = null;

            foreach (MeteorNode node in nodesById.Values)
            {
                if (!node.InFlight) continue;
                if (snapshot == null) snapshot = new List<MeteorNode>();
                snapshot.Add(node);
            }

            if (snapshot == null) return;

            for (int i = 0; i < snapshot.Count; i++)
            {
                MeteorNode node = snapshot[i];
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
        }

        private void CompleteLanding(MeteorNode node)
        {
            if (!IsLandingLocallyClear(node.LandingPos, node.Width))
            {
                DestroyNode(node, true);
                return;
            }

            node.InFlight = false;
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
            if (node?.Ore == null || node.Ore.IsDestroyed) return;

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

            BaseMelee melee = info.Weapon as BaseMelee;
            if (melee == null) return;

            string toolShortname = melee.GetItem()?.info?.shortname;
            float efficiency = GetToolEfficiency(toolShortname);
            if (efficiency <= 0f) return;

            // 30m giant meteors reject all melee tools (C4 only)
            if (node.Width >= 30)
            {
                NotifyToolTooWeak(player, node.Id);
                return;
            }

            if (node.IsPreview)
            {
                SendReply(player, Msg("GatheredDry", player, 0, Msg("Mineral." + node.Mineral, player), node.Remaining, node.Reserved));
                return;
            }

            if (!settings.EnableDepletion) return;
            if (node.PowderTotal > 0 && !IsZaoPillsReady())
            {
                SendReply(player, Msg("PowderUnavailable", player));
                return;
            }

            float rtNow = Time.realtimeSinceStartup;
            string cdKey = player.userID + ":" + node.Id;
            if (mineCooldowns.TryGetValue(cdKey, out float nextAllowed) && rtNow < nextAllowed) return;
            mineCooldowns[cdKey] = rtNow + Mathf.Max(0.08f, melee.repeatDelay * 0.8f);

            if (node.Available <= 0) return;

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

        private void NotifyToolTooWeak(BasePlayer player, int nodeId)
        {
            float rtNow = Time.realtimeSinceStartup;
            string key = player.userID + ":" + nodeId;
            if (weakToolNoticeAt.TryGetValue(key, out float last) && rtNow - last < ToolTooWeakCooldownSeconds) return;
            weakToolNoticeAt[key] = rtNow;
            SendReply(player, Msg("ToolTooWeak", player));
        }

        private void HandleC4Stuck(TimedExplosive c4, MeteorNode node)
        {
            if (c4?.net == null || node == null) return;

            // Zero out per-instance damage so meteor C4 never hurts players, vehicles, or bases
            c4.damageTypes?.Clear();
            c4.enableSaving = false;

            BasePlayer owner = c4.creatorEntity as BasePlayer;
            ulong ownerId = owner != null && !owner.IsNpc ? owner.userID : 0UL;
            Vector3 ownerPos = owner != null ? owner.transform.position : c4.transform.position;
            if (ownerId != 0UL) playerLastPos[ownerId] = ownerPos;

            bool reject = node.InFlight || node.Completing || node.IsPreview
                || !settings.EnableDepletion
                || (node.PowderTotal > 0 && !IsZaoPillsReady());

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
                // Excess or rejected C4: remove and refund 1 C4 cleanly
                bool preview = node.IsPreview;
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
                            DeliverItemToPlayer(ownerId, ownerPos, "explosive.timed", 1);
                        }
                    }
                });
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
                string key = settings.EnableRewards ? "C4Reserved" : "C4ReservedDry";
                SendReply(owner, Msg(key, owner, reserve, Msg("Mineral." + node.Mineral, owner), node.Available));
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

            bool canDeliver = node != null && !node.Completing && node.Ore != null && !node.Ore.IsDestroyed
                && (node.PowderTotal <= 0 || IsZaoPillsReady());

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
                    DeliverItemToPlayer(charge.OwnerId, charge.LastOwnerPos, "explosive.timed", 1);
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
                DeliverItemToPlayer(playerId, fallbackPos, RawItemShortname(node.Mineral), oreAmount);
                if (powderAmount > 0)
                {
                    DeliverPowderToPlayer(playerId, fallbackPos, powderAmount);
                    if (online != null && online.IsConnected)
                    {
                        SendReply(online, Msg("PowderReceived", online, powderAmount));
                    }
                }
            }

            if (isC4 && online != null && online.IsConnected)
            {
                string key = settings.EnableRewards ? "Gathered" : "GatheredDry";
                SendReply(online, Msg(key, online, oreAmount, Msg("Mineral." + node.Mineral, online), node.Remaining, node.Reserved));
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

            if (!node.IsPreview && settings.EnableRewards && node.Contributors.Count > 0)
            {
                CatExperience?.Call("AwardEventXp", "meteor.node", node.Contributors, false);
            }

            Vector3 cratePos = node.LandingPos;
            bool spawnCrate = node.ContainsCrate && !node.IsPreview && settings.EnableRewards;
            int width = node.Width;

            if (node.Ore != null && !node.Ore.IsDestroyed)
            {
                node.Ore.FinishBonusAssigned();
            }

            DestroyNode(node, true);

            if (spawnCrate)
            {
                SpawnPublicRewardCrate(cratePos, width);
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

        private void DeliverItemToPlayer(ulong playerId, Vector3 fallbackPos, string shortname, int totalAmount)
        {
            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null || totalAmount <= 0) return;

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

                if (giveToInventory)
                {
                    if (!online.inventory.GiveItem(item))
                    {
                        DropPublicItem(item, dropPos);
                    }
                }
                else
                {
                    DropPublicItem(item, dropPos);
                }
            }
        }

        private void DeliverPowderToPlayer(ulong playerId, Vector3 fallbackPos, int totalAmount)
        {
            if (ZaoPills == null || !ZaoPills.IsLoaded || totalAmount <= 0) return;

            int stackLimit = ZaoPills.Call("ZaoPills_GetMeteorPowderStackLimit") is int limit && limit > 0 ? limit : 1000;
            int remaining = totalAmount;

            BasePlayer online = BasePlayer.FindByID(playerId);
            bool giveToInventory = online != null && online.IsConnected && !online.IsDead();
            Vector3 dropPos = ResolveDropPosition(playerId, online, fallbackPos);

            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, stackLimit);
                remaining -= chunk;

                Item item = ZaoPills.Call("ZaoPills_CreateMeteorPowder", chunk) as Item;
                if (item == null) break;

                if (giveToInventory)
                {
                    if (!online.inventory.GiveItem(item))
                    {
                        DropPublicItem(item, dropPos);
                    }
                }
                else
                {
                    DropPublicItem(item, dropPos);
                }
            }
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
                RemoveNodeMarker(node);
                nodesByNetId.Remove(id);
                nodesById.Remove(node.Id);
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

        private void DestroyNode(MeteorNode node, bool refundPendingCharges)
        {
            if (node == null) return;

            RemoveNodeMarker(node);
            nodesById.Remove(node.Id);
            nodesByNetId.Remove(node.NetId);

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
                    DeliverItemToPlayer(charge.OwnerId, charge.LastOwnerPos, "explosive.timed", 1);
                }
            }

            if (node.Ore != null && !node.Ore.IsDestroyed)
            {
                node.Ore.Kill();
            }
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
            string mode = settings.MapMarkers.LabelLanguage ?? "bilingual";

            if (mode.Equals("bilingual", StringComparison.OrdinalIgnoreCase))
            {
                string zh = MsgLang(mapKey, "zh-CN", MsgLang(mineralKey, "zh-CN"), node.Width);
                string en = MsgLang(mapKey, "en", MsgLang(mineralKey, "en"), node.Width);
                return zh + " / " + en;
            }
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
