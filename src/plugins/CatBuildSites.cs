using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Plugins;
using UnityEngine;

namespace Carbon.Plugins
{
    [Info("CatBuildSites", "OWALabuy", "1.2.2")]
    [Description("Dynamic, reclaimable custom building sites (floating islands, airships, turbine citadels, rock bunkers, sea rigs) with 9 built-in presets, preview, and in-game micro-editor.")]
    public class CatBuildSites : CarbonPlugin
    {
        private const string PermAdmin = "catbuildsites.admin";
        private const string PermUse = "catbuildsites.use";

        private const BaseEntity.Flags BalloonHalfInflated = (BaseEntity.Flags)128;
        private const BaseEntity.Flags BalloonFullInflated = (BaseEntity.Flags)256;

        private const string PrefabHelipad = "assets/prefabs/npc/bandit/airwolf_helipad.repairable.prefab";
        private const string PrefabRockA = "assets/bundled/prefabs/modding/admin/admin_rock_formation_a.prefab";
        private const string PrefabRockMed = "assets/bundled/prefabs/modding/admin/admin_rock_formation_medium_a.prefab";
        private const string PrefabCliffMed = "assets/bundled/prefabs/modding/admin/admin_cliff_med_a.prefab";
        private const string PrefabBalloon = "assets/prefabs/deployable/hot air balloon/hotairballoon.prefab";
        private const string PrefabWindmill = "assets/prefabs/deployable/windmill/electric.windmill.small.prefab";
        private const string PrefabLighthouse = "assets/prefabs/misc/lighthouse/lighthouse_beacon.repairable.prefab";
        private const string PrefabSearchLight = "assets/prefabs/deployable/search light/searchlight.deployed.prefab";
        private const string PrefabSirenOrange = "assets/prefabs/io/electric/lights/sirenlightorange.prefab";
        private const string PrefabSirenBlue = "assets/prefabs/io/electric/lights/sirenlightblue.prefab";
        private const string PrefabLantern = "assets/bundled/prefabs/static/lantern_on.static.prefab";

        private static readonly Dictionary<string, string> EditorAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["helipad"] = PrefabHelipad,
            ["rock"] = PrefabRockA,
            ["rockmed"] = PrefabRockMed,
            ["cliff"] = PrefabCliffMed,
            ["balloon"] = PrefabBalloon,
            ["windmill"] = PrefabWindmill,
            ["lighthouse"] = PrefabLighthouse,
            ["searchlight"] = PrefabSearchLight,
            ["siren_orange"] = PrefabSirenOrange,
            ["siren_blue"] = PrefabSirenBlue,
            ["lantern"] = PrefabLantern
        };

        private PluginConfig _config;
        private SiteDatabase _db;
        private readonly Dictionary<string, SitePreset> _presets = new Dictionary<string, SitePreset>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, SitePreset> _presetsBySkin = new Dictionary<ulong, SitePreset>();
        private readonly HashSet<ulong> _siteEntityIds = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> _entityToSiteId = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, PreviewSession> _previews = new Dictionary<ulong, PreviewSession>();
        private readonly Dictionary<ulong, EditorSession> _editors = new Dictionary<ulong, EditorSession>();
        private readonly HashSet<ulong> _queuedBeaconEntities = new HashSet<ulong>();
        private readonly List<Vector3> _monumentPositions = new List<Vector3>();

        private bool _configLoadFailed;
        private bool _dataDirty;
        private bool _dataLoadFailed;
        private Timer _saveTimer;

        #region Config & Data Models

        private class PluginConfig
        {
            [JsonProperty("AutoSpawnOnWipe")]
            public bool AutoSpawnOnWipe = false;

            [JsonProperty("AutoSpawnCounts")]
            public Dictionary<string, int> AutoSpawnCounts = new Dictionary<string, int>
            {
                ["ground"] = 0,
                ["sea"] = 0,
                ["sky"] = 0
            };

            [JsonProperty("MaxSitesPerPlayer")]
            public int MaxSitesPerPlayer = 1;

            [JsonProperty("BeaconItemShortname")]
            public string BeaconItemShortname = "flare";

            [JsonProperty("PreviewDurationSeconds")]
            public float PreviewDurationSeconds = 60f;

            [JsonProperty("DefaultSkyHeightAboveGround")]
            public float DefaultSkyHeightAboveGround = 65f;

            [JsonProperty("MinSkyAltitude")]
            public float MinSkyAltitude = 40f;

            [JsonProperty("MaxSkyAltitude")]
            public float MaxSkyAltitude = 140f;

            [JsonProperty("SeaSurfaceOffset")]
            public float SeaSurfaceOffset = 2.5f;

            [JsonProperty("MinSurfaceAltitudeOffset")]
            public float MinSurfaceAltitudeOffset = -4f;

            [JsonProperty("MaxSurfaceAltitudeOffset")]
            public float MaxSurfaceAltitudeOffset = 20f;

            [JsonProperty("MinDistanceFromMonuments")]
            public float MinDistanceFromMonuments = 120f;

            [JsonProperty("MinDistanceFromOtherSites")]
            public float MinDistanceFromOtherSites = 90f;

            [JsonProperty("MinDistanceFromPlayerBuildings")]
            public float MinDistanceFromPlayerBuildings = 60f;

            [JsonProperty("AllowPlayerReclaimWhenEmpty")]
            public bool AllowPlayerReclaimWhenEmpty = true;

            [JsonProperty("BroadcastSiteSpawn")]
            public bool BroadcastSiteSpawn = true;

            [JsonProperty("BroadcastCooldownSeconds")]
            public float BroadcastCooldownSeconds = 600f;

            [JsonProperty("ReclaimCheckRadius")]
            public float ReclaimCheckRadius = 32f;

            [JsonProperty("AllowSkyAccessCommand")]
            public bool AllowSkyAccessCommand = false;

            [JsonProperty("SkyAccessCooldownSeconds")]
            public float SkyAccessCooldownSeconds = 30f;

            [JsonProperty("SaveIntervalSeconds")]
            public float SaveIntervalSeconds = 120f;

            [JsonProperty("SitePresetsDirectory")]
            public string SitePresetsDirectory = "CatBuildSites/presets";

            [JsonProperty("BeaconSkinBase")]
            public ulong BeaconSkinBase = 9200000000000000000UL;
        }

        private class PresetPart
        {
            public string Prefab;
            public float[] Pos = new float[3];
            public float[] Rot = new float[3];
            public int Grade = -1;
            public ulong Skin;
            public bool ForceRepaired = true;
            public bool FreezeBalloon = true;
            public bool PoweredLight = false;
        }

        private class SitePreset
        {
            public string Id;
            public string DisplayName;
            public string Category; // "sky", "sea", "ground"
            public float FootprintRadius = 24f;
            public float DefaultAltitudeOffset = 0f;
            public ulong BeaconSkinId;
            public bool Enabled = true;
            public List<PresetPart> Parts = new List<PresetPart>();
        }

        private class TrackedEntityRecord
        {
            public ulong NetId;
            public string Prefab;
            public bool ForceRepaired;
            public bool FreezeBalloon;
            public bool PoweredLight;
        }

        private class SiteInstance
        {
            public string SiteId;
            public string PresetId;
            public ulong OwnerId;
            public string OwnerName;
            public float[] Origin = new float[3];
            public float Yaw;
            public float FootprintRadius;
            public long CreatedUnix;
            public List<TrackedEntityRecord> Entities = new List<TrackedEntityRecord>();
        }

        private class SiteDatabase
        {
            public string WipeId;
            public uint WorldSeed;
            public uint WorldSize;
            public List<SiteInstance> Sites = new List<SiteInstance>();
        }

        private class PreviewSession
        {
            public ulong PlayerId;
            public string PresetId;
            public Vector3 Origin;
            public float Yaw;
            public bool RequiresBeacon;
            public ulong BeaconSkinId;
            public float ExpireTime;
            public Timer DrawTimer;
        }

        private class EditorSession
        {
            public ulong PlayerId;
            public Vector3 Origin;
            public BaseEntity Selected;
            public List<BaseEntity> Entities = new List<BaseEntity>();
        }

        private readonly Dictionary<ulong, float> _skyAccessCooldowns = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> _broadcastCooldowns = new Dictionary<ulong, float>();

        #endregion

        #region Config & Lang

        protected override void LoadDefaultConfig()
        {
            _config = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            _configLoadFailed = false;
            try
            {
                _config = Config.ReadObject<PluginConfig>();
                if (_config == null)
                {
                    _configLoadFailed = true;
                    PrintError("CatBuildSites config deserialized to null; using in-memory defaults without overwriting disk config.");
                    _config = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                _configLoadFailed = true;
                PrintError("Invalid CatBuildSites config; using in-memory defaults without overwriting disk config: " + ex.Message);
                _config = new PluginConfig();
            }

            if (!_configLoadFailed)
            {
                SaveConfig();
            }
        }

        protected override void SaveConfig()
        {
            if (_configLoadFailed) return;
            Config.WriteObject(_config, true);
        }

        protected override void LoadDefaultMessages()
        {
            var zh = new Dictionary<string, string>
            {
                ["DataLoadFailed"] = "<color=#ff6b6b>[场地]</color> 场地数据加载异常，已暂停操作，请联系管理员。",
                ["NoPermission"] = "<color=#ff6b6b>[场地]</color> 你没有权限使用此命令。",
                ["CannotRemoveSiteEntity"] = "<color=#ff6b6b>[场地]</color> 自定义场地组件不可用拆除工具移除；如需回收空场地请用 /site reclaim。",
                ["CannotModifyBeacon"] = "<color=#ff6b6b>[场地]</color> 场地信标不可分解或改皮肤。",
                ["InvalidNumber"] = "<color=#ff6b6b>[场地]</color> 输入的数值无效。",
                ["BeaconItemName"] = "[场地信标] {0}",
                ["PresetNotFound"] = "<color=#ff6b6b>[场地]</color> 未找到预设 <color=#ffd166>{0}</color>。输入 <color=#7bf1a8>/site list</color> 查看可用列表。",
                ["MaxSitesReached"] = "<color=#ff6b6b>[场地]</color> 你已达到个人场地数量上限（{0} 座）。如需更换，请先用 <color=#ffd166>/site reclaim</color> 回收空场地。",
                ["NoBeaconItem"] = "<color=#ff6b6b>[场地]</color> 背包里没有 <color=#ffd166>{0}</color> 场地信标。",
                ["PreviewStarted"] = "<color=#7bf1a8>[场地预览]</color> <color=#ffd166>{0}</color> | 坐标 {1} | 朝向 {2:F0}°\n微调: <color=#90e0ef>/site rot <角度></color> / <color=#90e0ef>/site height <±米></color> / <color=#90e0ef>/site move</color>\n确认落地: <color=#7bf1a8>/site confirm</color> | 取消: <color=#ff6b6b>/site cancel</color>",
                ["PreviewRotated"] = "<color=#7bf1a8>[预览]</color> 朝向已调整为 <color=#ffd166>{0:F0}°</color>。确认请输 <color=#7bf1a8>/site confirm</color>。",
                ["PreviewHeightAdjusted"] = "<color=#7bf1a8>[预览]</color> 高度已调整为 <color=#ffd166>Y={0:F1}m</color>。",
                ["PreviewMoved"] = "<color=#7bf1a8>[预览]</color> 落点已移至 {0}。",
                ["PreviewInvalid"] = "<color=#ff6b6b>[位置不可用]</color> {0}",
                ["PreviewNone"] = "<color=#ffd166>[场地]</color> 当前没有进行中的预览。手持场地信标扔出或输入 <color=#7bf1a8>/site preview <预设名></color> 开始。",
                ["PreviewCancelled"] = "<color=#ffd166>[场地]</color> 已取消本次预览。",
                ["SiteSpawned"] = "<color=#7bf1a8>[场地落地]</color> <color=#ffd166>{0}</color> 已生成在 {1}！现在可以直接掏出建造图纸自由建家啦。",
                ["SiteSpawnBroadcast"] = "<color=#ffd166>【富裕部地产局】</color> 大户人家 <color=#7bf1a8>{0}</color> 购置的 <color=#90e0ef>{1}</color> 已正式落成，欢迎园区居民观摩学习致富经验。",
                ["SiteSpawnBroadcast.sky"] = "<color=#ffd166>【富裕部地产局】</color> 大户人家 <color=#7bf1a8>{0}</color> 购置的 <color=#90e0ef>{1}</color> 已在园区上空正式落成，欢迎居民抬头仰望学习致富经验。",
                ["SiteSpawnBroadcast.sea"] = "<color=#ffd166>【富裕部地产局】</color> 大户人家 <color=#7bf1a8>{0}</color> 购置的 <color=#90e0ef>{1}</color> 已在近海海域正式落成，欢迎居民乘船观摩学习致富经验。",
                ["SiteSpawnBroadcast.ground"] = "<color=#ffd166>【富裕部地产局】</color> 大户人家 <color=#7bf1a8>{0}</color> 购置的 <color=#90e0ef>{1}</color> 已在园区正式落成，欢迎居民路过观摩学习致富经验。",
                ["SiteReclaimed"] = "<color=#7bf1a8>[场地回收]</color> 已回收你的场地 <color=#ffd166>{0}</color>，信标已退回背包。",
                ["ReclaimNotEmpty"] = "<color=#ff6b6b>[无法回收]</color> 场地范围内已有建筑或部署物（共 {0} 个），请先拆除后再回收。",
                ["ReclaimDisabled"] = "<color=#ff6b6b>[场地]</color> 当前服务器未开启玩家自助回收。",
                ["ReclaimNoSite"] = "<color=#ffd166>[场地]</color> 未找到你拥有的可回收场地（请站在场地附近或直接输入命令回收你唯一的场地）。",
                ["SiteKilled"] = "<color=#7bf1a8>[场地]</color> 已彻底清理场地 <color=#ffd166>{0}</color>（移除 {1} 个实体）。",
                ["AllSitesKilled"] = "<color=#7bf1a8>[场地]</color> 已清空全部 {0} 座场地（移除 {1} 个实体）。",
                ["BeaconGiven"] = "<color=#7bf1a8>[场地]</color> 已向 <color=#ffd166>{0}</color> 发放 {1} 个 <color=#90e0ef>{2}</color> 信标。",
                ["BeaconReceived"] = "<color=#7bf1a8>[场地信标]</color> 你获得了 <color=#ffd166>{0}</color> 信标！扔出或输入 <color=#90e0ef>/site preview {1}</color> 即可预览并召唤场地。",
                ["GiveSiteUsage"] = "<color=#ffd166>用法:</color> /givesite <预设名> [玩家名/SteamID] [数量]",
                ["TargetNotFound"] = "<color=#ff6b6b>[场地]</color> 未找到目标玩家。",
                ["SitesRespawned"] = "<color=#7bf1a8>[场地]</color> 自动刷新完成，新增 {0} 座场地。",
                ["SitePresetsReloaded"] = "<color=#7bf1a8>[场地]</color> 已重新加载 {0} 套预设。",
                ["NoSiteInSight"] = "<color=#ffd166>[场地]</color> 准星未对准任何自定义场地实体。",
                ["SkyAccessDisabled"] = "<color=#ff6b6b>[场地]</color> 本服未开启快捷登岛命令，请使用飞行器前往空中场地。",
                ["SkyAccessCooldown"] = "<color=#ffd166>[场地]</color> 快捷登岛冷却中，请等待 {0:F0} 秒。",
                ["SkyAccessDone"] = "<color=#7bf1a8>[场地]</color> 已传送到你的空中场地 <color=#ffd166>{0}</color>。",
                ["SkyAccessNone"] = "<color=#ffd166>[场地]</color> 你当前没有空中场地。",
                ["ErrMonument"] = "距离纪念碑或安全区过近（需至少 {0:F0}m）。",
                ["ErrOtherSite"] = "距离其他自定义场地过近（需至少 {0:F0}m）。",
                ["ErrBuilding"] = "附近已有其他玩家的建筑或领地柜（需至少 {0:F0}m）。",
                ["ErrNeedWater"] = "海上场地必须选在水域上方（当前位置不是深水/海面）。",
                ["ErrNeedLand"] = "陆地场地不能建在水里，请选在陆地平缓区域。",
                ["ErrSkyHeight"] = "空中场地相对地表/海面高度必须在 {0:F0}m ~ {1:F0}m 之间。",
                ["ErrSurfaceHeight"] = "相对地表/水面高度偏移必须在 {0:F0}m ~ {1:F0}m 之间。",
                ["ListHeader"] = "<color=#7bf1a8>=== 可用自定义场地预设 ===</color>",
                ["ListRow"] = "• <color=#ffd166>{0}</color> — {1} [{2}] ({3} 部件)",
                ["ListFooter"] = "用法: <color=#90e0ef>/site preview <预设名></color> 或直接扔出场地信标。",
                ["HelpHeader"] = "<color=#7bf1a8>=== 园区自定义场地 ===</color>",
                ["HelpList"] = "• <color=#ffd166>/site list</color> — 查看所有可用场地预设",
                ["HelpPreview"] = "• <color=#ffd166>/site preview <预设名></color> — 预览落点与朝向（或直接扔出信标）",
                ["HelpAdjust"] = "• <color=#ffd166>/site rot <角度></color> / <color=#ffd166>/site height <±米></color> / <color=#ffd166>/site move</color> — 微调预览",
                ["HelpConfirm"] = "• <color=#ffd166>/site confirm</color> / <color=#ffd166>/site cancel</color> — 确认落地 / 取消预览",
                ["HelpReclaim"] = "• <color=#ffd166>/site reclaim</color> — 空场地一键收回并退还信标",
                ["HelpUp"] = "• <color=#ffd166>/site up</color> — 快捷传送到你的空中场地",
                ["HelpAdmin"] = "<color=#90e0ef>[管理员]</color> /spawnsite <预设> | /killsite | /killallsites | /givesite <预设> [玩家]",
                ["HelpEditor"] = "<color=#90e0ef>[编辑器]</color> /site add <零件> | pick | nudge x y z | spin rx ry rz | clone [x y z] | del | editclear | export <新预设名>",
                ["EditorAvailableParts"] = "<color=#ffd166>[编辑器]</color> 可用零件: <color=#90e0ef>{0}</color>\n用法: /site add <零件名>",
                ["EditorCleared"] = "<color=#7bf1a8>[编辑器]</color> 已清空本次编辑摆放的临时零件。",
                ["EditorExportUsage"] = "<color=#ffd166>用法:</color> /site export <预设ID> [radius=30] [sky|sea|ground]",
                ["ExportNoParts"] = "<color=#ff6b6b>[蓝图导出]</color> 半径 {0:F0}m 内未检测到可导出的场地零件。",
                ["ExportSaved"] = "<color=#7bf1a8>[蓝图导出]</color> 已保存预设 <color=#ffd166>{0}</color>（共 {1} 个零件）-> <color=#90e0ef>{0}.json</color>！",
                ["ExportSaveFailed"] = "<color=#ff6b6b>[蓝图导出]</color> 保存预设失败，请联系管理员。",
                ["EditorSpawnFailed"] = "<color=#ff6b6b>[编辑器]</color> 生成零件失败。",
                ["EditorPartSpawned"] = "<color=#7bf1a8>[编辑器]</color> 已生成并选中 <color=#ffd166>{0}</color> @ {1}。可用 /site nudge / spin / clone / del 微调。",
                ["EditorNoHit"] = "<color=#ffd166>[编辑器]</color> 准星未命中任何零件。",
                ["EditorPicked"] = "<color=#7bf1a8>[编辑器]</color> 已选中 <color=#ffd166>{0}</color> @ {1} | Rot {2:F0}。",
                ["EditorNeedPick"] = "<color=#ffd166>[编辑器]</color> 请先 /site pick 或准星对准零件。",
                ["EditorMoved"] = "<color=#7bf1a8>[编辑器]</color> 已移动 <color=#ffd166>{0}</color> -> {1}",
                ["EditorRotated"] = "<color=#7bf1a8>[编辑器]</color> 已旋转 <color=#ffd166>{0}</color> -> {1:F0}",
                ["EditorCloneFailed"] = "<color=#ff6b6b>[编辑器]</color> 复制失败。",
                ["EditorCloned"] = "<color=#7bf1a8>[编辑器]</color> 已复制 <color=#ffd166>{0}</color> -> {1}。",
                ["EditorNoSelection"] = "<color=#ffd166>[编辑器]</color> 未选中任何零件。",
                ["EditorDeleted"] = "<color=#7bf1a8>[编辑器]</color> 已删除零件 <color=#ffd166>{0}</color>。",
                ["preset.sky_rock_island"] = "巨型浮空岩台空岛 (10×11地基)",
                ["preset.sky_airship"] = "天空航母飞艇 (10×6地基)",
                ["preset.sky_turbine_citadel"] = "浮空涡轮堡垒 (10×11地基)",
                ["preset.sky_rock_mini"] = "独狼精致浮空岛 (5×6地基)",
                ["preset.sea_island"] = "海上超级浮岛 (10×11地基)",
                ["preset.sea_turbine_rig"] = "海上风电钻井台 (10×6地基)",
                ["preset.sea_mini_atoll"] = "独狼海上礁台 (5×6地基)",
                ["preset.ground_rock_bunker"] = "巨岩掩体地堡 (10×6地基)",
                ["preset.ground_mesa_fortress"] = "拔地高台平层 (10×11地基)"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["DataLoadFailed"] = "<color=#ff6b6b>[BuildSites]</color> Site data failed to load; actions are temporarily paused. Please contact an admin.",
                ["NoPermission"] = "<color=#ff6b6b>[BuildSites]</color> You don't have permission for this command.",
                ["CannotRemoveSiteEntity"] = "<color=#ff6b6b>[BuildSites]</color> Build site components cannot be removed with the remove tool. Use /site reclaim on an empty site.",
                ["CannotModifyBeacon"] = "<color=#ff6b6b>[BuildSites]</color> Site beacons cannot be recycled or reskinned.",
                ["InvalidNumber"] = "<color=#ff6b6b>[BuildSites]</color> Invalid numeric value.",
                ["BeaconItemName"] = "[Site Beacon] {0}",
                ["PresetNotFound"] = "<color=#ff6b6b>[BuildSites]</color> Preset <color=#ffd166>{0}</color> not found. Use <color=#7bf1a8>/site list</color>.",
                ["MaxSitesReached"] = "<color=#ff6b6b>[BuildSites]</color> You reached the personal limit ({0} site(s)). Reclaim an empty site with <color=#ffd166>/site reclaim</color> first.",
                ["NoBeaconItem"] = "<color=#ff6b6b>[BuildSites]</color> You do not have a <color=#ffd166>{0}</color> site beacon in your inventory.",
                ["PreviewStarted"] = "<color=#7bf1a8>[Site Preview]</color> <color=#ffd166>{0}</color> | Pos {1} | Yaw {2:F0}°\nAdjust: <color=#90e0ef>/site rot <deg></color> / <color=#90e0ef>/site height <±m></color> / <color=#90e0ef>/site move</color>\nConfirm: <color=#7bf1a8>/site confirm</color> | Cancel: <color=#ff6b6b>/site cancel</color>",
                ["PreviewRotated"] = "<color=#7bf1a8>[Preview]</color> Yaw adjusted to <color=#ffd166>{0:F0}°</color>. Type <color=#7bf1a8>/site confirm</color> to place.",
                ["PreviewHeightAdjusted"] = "<color=#7bf1a8>[Preview]</color> Altitude adjusted to <color=#ffd166>Y={0:F1}m</color>.",
                ["PreviewMoved"] = "<color=#7bf1a8>[Preview]</color> Target moved to {0}.",
                ["PreviewInvalid"] = "<color=#ff6b6b>[Invalid Spot]</color> {0}",
                ["PreviewNone"] = "<color=#ffd166>[BuildSites]</color> No active preview. Throw a site beacon or run <color=#7bf1a8>/site preview <preset></color>.",
                ["PreviewCancelled"] = "<color=#ffd166>[BuildSites]</color> Preview cancelled.",
                ["SiteSpawned"] = "<color=#7bf1a8>[BuildSites]</color> <color=#ffd166>{0}</color> spawned at {1}! Pull out your Building Plan and build freely.",
                ["SiteSpawnBroadcast"] = "<color=#ffd166>[Ministry of Plenty Realty]</color> <color=#7bf1a8>{0}</color> has commissioned a brand-new <color=#90e0ef>{1}</color>. Citizens are encouraged to admire and study their prosperity.",
                ["SiteSpawnBroadcast.sky"] = "<color=#ffd166>[Ministry of Plenty Realty]</color> <color=#7bf1a8>{0}</color> has commissioned a brand-new <color=#90e0ef>{1}</color> in the sky. Look up and study their prosperity.",
                ["SiteSpawnBroadcast.sea"] = "<color=#ffd166>[Ministry of Plenty Realty]</color> <color=#7bf1a8>{0}</color> has commissioned a brand-new <color=#90e0ef>{1}</color> offshore. Citizens may sail by to admire their prosperity.",
                ["SiteSpawnBroadcast.ground"] = "<color=#ffd166>[Ministry of Plenty Realty]</color> <color=#7bf1a8>{0}</color> has commissioned a brand-new <color=#90e0ef>{1}</color> on the mainland. Citizens are welcome to pass by and study their prosperity.",
                ["SiteReclaimed"] = "<color=#7bf1a8>[BuildSites]</color> Reclaimed <color=#ffd166>{0}</color> and returned the beacon to your inventory.",
                ["ReclaimNotEmpty"] = "<color=#ff6b6b>[BuildSites]</color> Cannot reclaim: {0} player building/deployable object(s) still exist on this site.",
                ["ReclaimDisabled"] = "<color=#ff6b6b>[BuildSites]</color> Player self-reclaim is disabled on this server.",
                ["ReclaimNoSite"] = "<color=#ffd166>[BuildSites]</color> No owned site found to reclaim.",
                ["SiteKilled"] = "<color=#7bf1a8>[BuildSites]</color> Removed site <color=#ffd166>{0}</color> ({1} entities).",
                ["AllSitesKilled"] = "<color=#7bf1a8>[BuildSites]</color> Removed all {0} sites ({1} entities).",
                ["BeaconGiven"] = "<color=#7bf1a8>[BuildSites]</color> Gave {1}x <color=#90e0ef>{2}</color> beacon to <color=#ffd166>{0}</color>.",
                ["BeaconReceived"] = "<color=#7bf1a8>[Site Beacon]</color> Received <color=#ffd166>{0}</color> beacon! Throw it or use <color=#90e0ef>/site preview {1}</color> to preview and place.",
                ["GiveSiteUsage"] = "<color=#ffd166>Usage:</color> /givesite <preset> [player/SteamID] [amount]",
                ["TargetNotFound"] = "<color=#ff6b6b>[BuildSites]</color> Target player not found.",
                ["SitesRespawned"] = "<color=#7bf1a8>[BuildSites]</color> Auto-spawn complete: added {0} site(s).",
                ["SitePresetsReloaded"] = "<color=#7bf1a8>[BuildSites]</color> Reloaded {0} preset(s).",
                ["NoSiteInSight"] = "<color=#ffd166>[BuildSites]</color> No build site entity in crosshair.",
                ["SkyAccessDisabled"] = "<color=#ff6b6b>[BuildSites]</color> Quick sky teleport is disabled on this server.",
                ["SkyAccessCooldown"] = "<color=#ffd166>[BuildSites]</color> Cooldown active: {0:F0}s remaining.",
                ["SkyAccessDone"] = "<color=#7bf1a8>[BuildSites]</color> Teleported to your sky site <color=#ffd166>{0}</color>.",
                ["SkyAccessNone"] = "<color=#ffd166>[BuildSites]</color> You don't own any sky site.",
                ["ErrMonument"] = "Too close to a monument or safezone (min {0:F0}m).",
                ["ErrOtherSite"] = "Too close to another build site (min {0:F0}m).",
                ["ErrBuilding"] = "Too close to another player's base (min {0:F0}m).",
                ["ErrNeedWater"] = "Sea sites must be placed over open water.",
                ["ErrNeedLand"] = "Ground sites must be placed on dry land.",
                ["ErrSkyHeight"] = "Sky altitude above terrain/water must be between {0:F0}m and {1:F0}m.",
                ["ErrSurfaceHeight"] = "Height offset relative to terrain/water must be between {0:F0}m and {1:F0}m.",
                ["ListHeader"] = "<color=#7bf1a8>=== Available Build Site Presets ===</color>",
                ["ListRow"] = "• <color=#ffd166>{0}</color> — {1} [{2}] ({3} parts)",
                ["ListFooter"] = "Usage: <color=#90e0ef>/site preview <preset></color> or throw a site beacon.",
                ["HelpHeader"] = "<color=#7bf1a8>=== Facility Custom Sites ===</color>",
                ["HelpList"] = "• <color=#ffd166>/site list</color> — List available site presets",
                ["HelpPreview"] = "• <color=#ffd166>/site preview <preset></color> — Preview placement (or throw beacon)",
                ["HelpAdjust"] = "• <color=#ffd166>/site rot <deg></color> / <color=#ffd166>/site height <±m></color> / <color=#ffd166>/site move</color> — Adjust preview",
                ["HelpConfirm"] = "• <color=#ffd166>/site confirm</color> / <color=#ffd166>/site cancel</color> — Confirm or cancel placement",
                ["HelpReclaim"] = "• <color=#ffd166>/site reclaim</color> — Reclaim an empty site and refund beacon",
                ["HelpUp"] = "• <color=#ffd166>/site up</color> — Teleport to your sky site",
                ["HelpAdmin"] = "<color=#90e0ef>[Admin]</color> /spawnsite <preset> | /killsite | /killallsites | /givesite <preset> [player]",
                ["HelpEditor"] = "<color=#90e0ef>[Editor]</color> /site add <part> | pick | nudge x y z | spin rx ry rz | clone [x y z] | del | editclear | export <id>",
                ["EditorAvailableParts"] = "<color=#ffd166>[Editor]</color> Available parts: <color=#90e0ef>{0}</color>\nUsage: /site add <part>",
                ["EditorCleared"] = "<color=#7bf1a8>[Editor]</color> Cleared temporary editor parts.",
                ["EditorExportUsage"] = "<color=#ffd166>Usage:</color> /site export <presetId> [radius=30] [sky|sea|ground]",
                ["ExportNoParts"] = "<color=#ff6b6b>[Export]</color> No exportable site parts found within {0:F0}m.",
                ["ExportSaved"] = "<color=#7bf1a8>[Export]</color> Saved preset <color=#ffd166>{0}</color> ({1} parts) -> <color=#90e0ef>{0}.json</color>!",
                ["ExportSaveFailed"] = "<color=#ff6b6b>[Export]</color> Failed to save preset. Contact an admin.",
                ["EditorSpawnFailed"] = "<color=#ff6b6b>[Editor]</color> Failed to spawn part.",
                ["EditorPartSpawned"] = "<color=#7bf1a8>[Editor]</color> Spawned and selected <color=#ffd166>{0}</color> @ {1}. Adjust with /site nudge / spin / clone / del.",
                ["EditorNoHit"] = "<color=#ffd166>[Editor]</color> No part in crosshair.",
                ["EditorPicked"] = "<color=#7bf1a8>[Editor]</color> Selected <color=#ffd166>{0}</color> @ {1} | Rot {2:F0}.",
                ["EditorNeedPick"] = "<color=#ffd166>[Editor]</color> Aim at a part or run /site pick first.",
                ["EditorMoved"] = "<color=#7bf1a8>[Editor]</color> Moved <color=#ffd166>{0}</color> -> {1}",
                ["EditorRotated"] = "<color=#7bf1a8>[Editor]</color> Rotated <color=#ffd166>{0}</color> -> {1:F0}",
                ["EditorCloneFailed"] = "<color=#ff6b6b>[Editor]</color> Clone failed.",
                ["EditorCloned"] = "<color=#7bf1a8>[Editor]</color> Cloned <color=#ffd166>{0}</color> -> {1}.",
                ["EditorNoSelection"] = "<color=#ffd166>[Editor]</color> No part selected.",
                ["EditorDeleted"] = "<color=#7bf1a8>[Editor]</color> Deleted part <color=#ffd166>{0}</color>.",
                ["preset.sky_rock_island"] = "Giant Floating Rock Island (10×11)",
                ["preset.sky_airship"] = "Sky Carrier Airship (10×6)",
                ["preset.sky_turbine_citadel"] = "Floating Turbine Citadel (10×11)",
                ["preset.sky_rock_mini"] = "Solo Floating Rock Isle (5×6)",
                ["preset.sea_island"] = "Super Floating Sea Island (10×11)",
                ["preset.sea_turbine_rig"] = "Offshore Wind Platform (10×6)",
                ["preset.sea_mini_atoll"] = "Solo Ocean Reef Atoll (5×6)",
                ["preset.ground_rock_bunker"] = "Giant Rock Cavern Bunker (10×6)",
                ["preset.ground_mesa_fortress"] = "Elevated Highland Mesa (10×11)"
            }, this, "en");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["DataLoadFailed"] = "<color=#ff6b6b>[Площадки]</color> Ошибка загрузки данных площадок; операции временно приостановлены. Обратитесь к администратору.",
                ["NoPermission"] = "<color=#ff6b6b>[Площадки]</color> У вас нет прав для этой команды.",
                ["CannotRemoveSiteEntity"] = "<color=#ff6b6b>[Площадки]</color> Компоненты площадки нельзя убрать через инструмент удаления. Для пустой площадки используйте /site reclaim.",
                ["CannotModifyBeacon"] = "<color=#ff6b6b>[Площадки]</color> Маяк площадки нельзя переработать или перекрасить.",
                ["InvalidNumber"] = "<color=#ff6b6b>[Площадки]</color> Некорректное число.",
                ["BeaconItemName"] = "[Маяк площадки] {0}",
                ["PresetNotFound"] = "<color=#ff6b6b>[Площадки]</color> Пресет <color=#ffd166>{0}</color> не найден. Список: <color=#7bf1a8>/site list</color>.",
                ["MaxSitesReached"] = "<color=#ff6b6b>[Площадки]</color> Достигнут лимит площадок ({0}). Сначала верните пустую площадку через <color=#ffd166>/site reclaim</color>.",
                ["NoBeaconItem"] = "<color=#ff6b6b>[Площадки]</color> В инвентаре нет маяка <color=#ffd166>{0}</color>.",
                ["PreviewStarted"] = "<color=#7bf1a8>[Предпросмотр]</color> <color=#ffd166>{0}</color> | Коорд. {1} | Угол {2:F0}°\nНастройка: <color=#90e0ef>/site rot <угол></color> / <color=#90e0ef>/site height <±м></color> / <color=#90e0ef>/site move</color>\nПодтвердить: <color=#7bf1a8>/site confirm</color> | Отмена: <color=#ff6b6b>/site cancel</color>",
                ["PreviewRotated"] = "<color=#7bf1a8>[Предпросмотр]</color> Поворот: <color=#ffd166>{0:F0}°</color>. Подтвердить: <color=#7bf1a8>/site confirm</color>.",
                ["PreviewHeightAdjusted"] = "<color=#7bf1a8>[Предпросмотр]</color> Высота изменена: <color=#ffd166>Y={0:F1}m</color>.",
                ["PreviewMoved"] = "<color=#7bf1a8>[Предпросмотр]</color> Точка перенесена в {0}.",
                ["PreviewInvalid"] = "<color=#ff6b6b>[Недоступное место]</color> {0}",
                ["PreviewNone"] = "<color=#ffd166>[Площадки]</color> Нет активного предпросмотра. Бросьте маяк или введите <color=#7bf1a8>/site preview <пресет></color>.",
                ["PreviewCancelled"] = "<color=#ffd166>[Площадки]</color> Предпросмотр отменён.",
                ["SiteSpawned"] = "<color=#7bf1a8>[Площадки]</color> <color=#ffd166>{0}</color> создана в {1}! Можно строить.",
                ["SiteSpawnBroadcast"] = "<color=#ffd166>[Министерство изобилия]</color> Житель <color=#7bf1a8>{0}</color> возвёл новый объект <color=#90e0ef>{1}</color>. Гражданам рекомендуется восхищаться и перенимать опыт процветания.",
                ["SiteSpawnBroadcast.sky"] = "<color=#ffd166>[Министерство изобилия]</color> Житель <color=#7bf1a8>{0}</color> возвёл <color=#90e0ef>{1}</color> в небе над комплексом. Поднимите взгляд и перенимайте опыт процветания.",
                ["SiteSpawnBroadcast.sea"] = "<color=#ffd166>[Министерство изобилия]</color> Житель <color=#7bf1a8>{0}</color> возвёл <color=#90e0ef>{1}</color> в прибрежных водах. Граждане могут подплыть и оценить размах процветания.",
                ["SiteSpawnBroadcast.ground"] = "<color=#ffd166>[Министерство изобилия]</color> Житель <color=#7bf1a8>{0}</color> возвёл <color=#90e0ef>{1}</color> на суше. Гражданам рекомендуется заглянуть и перенять опыт процветания.",
                ["SiteReclaimed"] = "<color=#7bf1a8>[Площадки]</color> Площадка <color=#ffd166>{0}</color> убрана, маяк возвращён в инвентарь.",
                ["ReclaimNotEmpty"] = "<color=#ff6b6b>[Площадки]</color> Нельзя убрать: на площадке остались постройки или предметы ({0} шт.).",
                ["ReclaimDisabled"] = "<color=#ff6b6b>[Площадки]</color> Самостоятельный возврат площадок отключён.",
                ["ReclaimNoSite"] = "<color=#ffd166>[Площадки]</color> Не найдено вашей площадки для возврата.",
                ["SiteKilled"] = "<color=#7bf1a8>[Площадки]</color> Площадка <color=#ffd166>{0}</color> удалена ({1} объектов).",
                ["AllSitesKilled"] = "<color=#7bf1a8>[Площадки]</color> Удалены все площадки: {0} ({1} объектов).",
                ["BeaconGiven"] = "<color=#7bf1a8>[Площадки]</color> Выдано {1}x <color=#90e0ef>{2}</color> игроку <color=#ffd166>{0}</color>.",
                ["BeaconReceived"] = "<color=#7bf1a8>[Маяк площадки]</color> Получен маяк <color=#ffd166>{0}</color>! Бросьте его или введите <color=#90e0ef>/site preview {1}</color>.",
                ["GiveSiteUsage"] = "<color=#ffd166>Использование:</color> /givesite <пресет> [игрок/SteamID] [кол-во]",
                ["TargetNotFound"] = "<color=#ff6b6b>[Площадки]</color> Игрок не найден.",
                ["SitesRespawned"] = "<color=#7bf1a8>[Площадки]</color> Автогенерация завершена: добавлено {0} площадок.",
                ["SitePresetsReloaded"] = "<color=#7bf1a8>[Площадки]</color> Перезагружено пресетов: {0}.",
                ["NoSiteInSight"] = "<color=#ffd166>[Площадки]</color> В прицеле нет объекта площадки.",
                ["SkyAccessDisabled"] = "<color=#ff6b6b>[Площадки]</color> Быстрый телепорт на небесный остров отключён.",
                ["SkyAccessCooldown"] = "<color=#ffd166>[Площадки]</color> Перезарядка: подождите {0:F0} сек.",
                ["SkyAccessDone"] = "<color=#7bf1a8>[Площадки]</color> Вы перемещены на небесную площадку <color=#ffd166>{0}</color>.",
                ["SkyAccessNone"] = "<color=#ffd166>[Площадки]</color> У вас нет небесной площадки.",
                ["ErrMonument"] = "Слишком близко к РТ или мирной зоне (мин. {0:F0}м).",
                ["ErrOtherSite"] = "Слишком близко к другой площадке (мин. {0:F0}м).",
                ["ErrBuilding"] = "Слишком близко к чужой постройке или шкафу (мин. {0:F0}м).",
                ["ErrNeedWater"] = "Морская площадка должна располагаться над открытой водой.",
                ["ErrNeedLand"] = "Наземная площадка должна располагаться на суше.",
                ["ErrSkyHeight"] = "Высота небесной площадки над землёй/водой должна быть от {0:F0}м до {1:F0}м.",
                ["ErrSurfaceHeight"] = "Смещение по высоте относительно земли/воды должно быть от {0:F0}м до {1:F0}м.",
                ["ListHeader"] = "<color=#7bf1a8>=== Доступные пресеты площадок ===</color>",
                ["ListRow"] = "• <color=#ffd166>{0}</color> — {1} [{2}] ({3} дет.)",
                ["ListFooter"] = "Используйте: <color=#90e0ef>/site preview <пресет></color> или бросьте маяк.",
                ["HelpHeader"] = "<color=#7bf1a8>=== Строительные площадки комплекса ===</color>",
                ["HelpList"] = "• <color=#ffd166>/site list</color> — Список доступных пресетов",
                ["HelpPreview"] = "• <color=#ffd166>/site preview <пресет></color> — Предпросмотр (или бросьте маяк)",
                ["HelpAdjust"] = "• <color=#ffd166>/site rot <угол></color> / <color=#ffd166>/site height <±м></color> / <color=#ffd166>/site move</color> — Настройка",
                ["HelpConfirm"] = "• <color=#ffd166>/site confirm</color> / <color=#ffd166>/site cancel</color> — Подтвердить / отменить",
                ["HelpReclaim"] = "• <color=#ffd166>/site reclaim</color> — Убрать пустую площадку и вернуть маяк",
                ["HelpUp"] = "• <color=#ffd166>/site up</color> — Телепорт на вашу небесную площадку",
                ["HelpAdmin"] = "<color=#90e0ef>[Админ]</color> /spawnsite <пресет> | /killsite | /killallsites | /givesite <пресет> [игрок]",
                ["HelpEditor"] = "<color=#90e0ef>[Редактор]</color> /site add <деталь> | pick | nudge x y z | spin rx ry rz | clone [x y z] | del | editclear | export <id>",
                ["EditorAvailableParts"] = "<color=#ffd166>[Редактор]</color> Доступные детали: <color=#90e0ef>{0}</color>\nИспользование: /site add <деталь>",
                ["EditorCleared"] = "<color=#7bf1a8>[Редактор]</color> Временные детали редактора очищены.",
                ["EditorExportUsage"] = "<color=#ffd166>Использование:</color> /site export <id> [radius=30] [sky|sea|ground]",
                ["ExportNoParts"] = "<color=#ff6b6b>[Экспорт]</color> В радиусе {0:F0}м не найдено деталей для экспорта.",
                ["ExportSaved"] = "<color=#7bf1a8>[Экспорт]</color> Сохранён пресет <color=#ffd166>{0}</color> ({1} дет.) -> <color=#90e0ef>{0}.json</color>!",
                ["ExportSaveFailed"] = "<color=#ff6b6b>[Экспорт]</color> Не удалось сохранить пресет. Обратитесь к администратору.",
                ["EditorSpawnFailed"] = "<color=#ff6b6b>[Редактор]</color> Не удалось создать деталь.",
                ["EditorPartSpawned"] = "<color=#7bf1a8>[Редактор]</color> Создано и выбрано <color=#ffd166>{0}</color> @ {1}. Используйте /site nudge / spin / clone / del.",
                ["EditorNoHit"] = "<color=#ffd166>[Редактор]</color> В прицеле нет детали.",
                ["EditorPicked"] = "<color=#7bf1a8>[Редактор]</color> Выбрано <color=#ffd166>{0}</color> @ {1} | Rot {2:F0}.",
                ["EditorNeedPick"] = "<color=#ffd166>[Редактор]</color> Сначала наведите прицел или введите /site pick.",
                ["EditorMoved"] = "<color=#7bf1a8>[Редактор]</color> Перемещено <color=#ffd166>{0}</color> -> {1}",
                ["EditorRotated"] = "<color=#7bf1a8>[Редактор]</color> Повёрнуто <color=#ffd166>{0}</color> -> {1:F0}",
                ["EditorCloneFailed"] = "<color=#ff6b6b>[Редактор]</color> Не удалось клонировать.",
                ["EditorCloned"] = "<color=#7bf1a8>[Редактор]</color> Клонировано <color=#ffd166>{0}</color> -> {1}.",
                ["EditorNoSelection"] = "<color=#ffd166>[Редактор]</color> Ничего не выбрано.",
                ["EditorDeleted"] = "<color=#7bf1a8>[Редактор]</color> Удалена деталь <color=#ffd166>{0}</color>.",
                ["preset.sky_rock_island"] = "Гигантский парящий остров (10×11)",
                ["preset.sky_airship"] = "Небесный дирижабль-авианосец (10×6)",
                ["preset.sky_turbine_citadel"] = "Парящая турбинная цитадель (10×11)",
                ["preset.sky_rock_mini"] = "Малый парящий остров (5×6)",
                ["preset.sea_island"] = "Супер-остров на воде (10×11)",
                ["preset.sea_turbine_rig"] = "Морская ветряная платформа (10×6)",
                ["preset.sea_mini_atoll"] = "Малый морской атолл (5×6)",
                ["preset.ground_rock_bunker"] = "Скальный пещерный бункер (10×6)",
                ["preset.ground_mesa_fortress"] = "Высокогорное плато (10×11)"
            }, this, "ru");
        }

        private string ResolveLang(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return "en";
            string code = lang.GetLanguage(userId) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return code == "zh" ? "zh" : "zh-CN";
            return "en";
        }

        private string MsgByLang(string language, string key, params object[] args)
        {
            string raw = lang.GetMessageByLanguage(key, this, language);
            if (string.IsNullOrEmpty(raw) || raw == key)
                raw = lang.GetMessageByLanguage(key, this, "en");
            return args != null && args.Length > 0 ? string.Format(CultureInfo.InvariantCulture, raw, args) : raw;
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            return MsgByLang(ResolveLang(player?.UserIDString), key, args);
        }

        private string PresetDisplayName(string userId, SitePreset preset)
        {
            if (preset == null) return string.Empty;
            string key = "preset." + preset.Id;
            if (!string.IsNullOrEmpty(userId))
            {
                string localized = lang.GetMessageByLanguage(key, this, ResolveLang(userId));
                if (!string.IsNullOrEmpty(localized) && localized != key)
                    return localized;
            }
            string en = lang.GetMessageByLanguage(key, this, "en");
            if (!string.IsNullOrEmpty(en) && en != key)
                return en;
            return !string.IsNullOrEmpty(preset.DisplayName) ? preset.DisplayName : preset.Id;
        }

        private string PresetDisplayName(BasePlayer player, SitePreset preset) =>
            PresetDisplayName(player?.UserIDString, preset);

        private string BeaconDisplayName(string userId, SitePreset preset)
        {
            if (preset == null) return string.Empty;
            return MsgByLang(ResolveLang(userId), "BeaconItemName", PresetDisplayName(userId, preset));
        }

        private string NeutralBeaconDisplayName(SitePreset preset)
        {
            if (preset == null) return string.Empty;
            string key = "preset." + preset.Id;
            string en = lang.GetMessageByLanguage(key, this, "en");
            string zh = lang.GetMessageByLanguage(key, this, "zh-CN");
            if (string.IsNullOrEmpty(zh) || zh == key) zh = preset.DisplayName;
            string inner = string.IsNullOrEmpty(en) || en == key || en == zh ? zh : $"{en} / {zh}";
            return MsgByLang("en", "BeaconItemName", inner);
        }

        private static BasePlayer ResolveItemOwner(Item item, ItemContainer container = null)
        {
            BasePlayer owner = item?.GetOwnerPlayer();
            if (owner == null && container != null)
                owner = container.GetOwnerPlayer() ?? (container.entityOwner as BasePlayer);
            if (owner != null && (owner.IsNpc || !owner.userID.IsSteamId()))
                return null;
            return owner;
        }

        private void ApplyBeaconVisual(Item item, BasePlayer ownerOverride = null)
        {
            if (item?.info == null || item.skin == 0UL || !_presetsBySkin.TryGetValue(item.skin, out var preset)) return;
            if (item.info.shortname != _config.BeaconItemShortname) return;

            BasePlayer owner = ownerOverride ?? ResolveItemOwner(item, item.parent);
            string expectedName = owner != null
                ? BeaconDisplayName(owner.UserIDString, preset)
                : NeutralBeaconDisplayName(preset);

            if (item.name != expectedName)
            {
                item.name = expectedName;
                item.MarkDirty();
            }
        }

        private void RefreshContainerBeacons(ItemContainer container, BasePlayer ownerOverride = null)
        {
            if (container?.itemList == null) return;
            for (int i = 0; i < container.itemList.Count; i++)
                ApplyBeaconVisual(container.itemList[i], ownerOverride);
        }

        private void RefreshPlayerBeacons(BasePlayer player)
        {
            if (player?.inventory == null) return;
            RefreshContainerBeacons(player.inventory.containerMain, player);
            RefreshContainerBeacons(player.inventory.containerBelt, player);
            RefreshContainerBeacons(player.inventory.containerWear, player);
            RefreshContainerBeacons(player.inventory.GetBackpackWithInventory()?.contents, player);
        }

        private void RefreshAllPlayerBeacons()
        {
            foreach (var player in BasePlayer.activePlayerList) RefreshPlayerBeacons(player);
            foreach (var player in BasePlayer.sleepingPlayerList) RefreshPlayerBeacons(player);
        }

        #endregion

        #region Lifecycle

        private void Init()
        {
            permission.RegisterPermission(PermAdmin, this);
            permission.RegisterPermission(PermUse, this);
        }

        private void OnServerInitialized()
        {
            CacheMonumentPositions();
            LoadOrSeedPresets();
            LoadDatabase();
            if (_dataLoadFailed)
            {
                PrintError("CatBuildSites paused because existing sites.json failed to load. Fix or restore the file and reload; original file will NOT be overwritten.");
                return;
            }
            RebindAndStabilizeSavedSites();
            RefreshAllPlayerBeacons();

            if (_config.AutoSpawnOnWipe && _db.Sites.Count == 0)
            {
                int spawned = AutoSpawnConfiguredSites();
                if (spawned > 0)
                    Puts($"AutoSpawnOnWipe spawned {spawned} building site(s).");
            }

            _saveTimer = timer.Every(Mathf.Max(30f, _config.SaveIntervalSeconds), () =>
            {
                if (_dataDirty) SaveDatabase();
            });
        }

        private void OnNewSave(string filename)
        {
            if (_dataLoadFailed) return;
            _db = CreateFreshDatabase();
            _siteEntityIds.Clear();
            _entityToSiteId.Clear();
            SaveDatabase();
        }

        private void OnServerSave()
        {
            if (_dataDirty) SaveDatabase();
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null) return;
            RefreshPlayerBeacons(player);
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            CancelPreview(player.userID);
            ClearEditorSession(player.userID);
            _skyAccessCooldowns.Remove(player.userID);
        }

        private void Unload()
        {
            try
            {
                _saveTimer?.Destroy();
                _saveTimer = null;

                foreach (var kv in _previews.Values.ToArray())
                    kv.DrawTimer?.Destroy();
                _previews.Clear();

                foreach (var uid in _editors.Keys.ToArray())
                    ClearEditorSession(uid);
                _editors.Clear();
            }
            finally
            {
                try
                {
                    if (_dataDirty) SaveDatabase();
                }
                catch (Exception ex)
                {
                    PrintError("Failed saving CatBuildSites database on Unload: " + ex.Message);
                }

                _siteEntityIds.Clear();
                _entityToSiteId.Clear();
                _skyAccessCooldowns.Clear();
                _broadcastCooldowns.Clear();
                _queuedBeaconEntities.Clear();
            }
        }

        #endregion

        #region Protection & Flare Interception Hooks (O(1) Hot Paths)

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (_siteEntityIds.Count == 0 || entity == null || entity.net == null) return null;
            if (!_siteEntityIds.Contains(entity.net.ID.Value)) return null;
            return true;
        }

        private object CanEntityBeTargeted(BasePlayer player, BaseEntity entity)
        {
            if (_siteEntityIds.Count == 0 || entity == null || entity.net == null) return null;
            if (!_siteEntityIds.Contains(entity.net.ID.Value)) return null;
            return false;
        }

        private object CanPickupEntity(BasePlayer player, BaseEntity entity)
        {
            if (_siteEntityIds.Count == 0 || entity == null || entity.net == null) return null;
            if (!_siteEntityIds.Contains(entity.net.ID.Value)) return null;
            return false;
        }

        private object OnWireConnect(BasePlayer player, IOEntity entity1, int inputs, IOEntity entity2, int outputs)
        {
            if (_siteEntityIds.Count == 0) return null;
            if ((entity1 != null && entity1.net != null && _siteEntityIds.Contains(entity1.net.ID.Value)) ||
                (entity2 != null && entity2.net != null && _siteEntityIds.Contains(entity2.net.ID.Value)))
            {
                return false;
            }
            return null;
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (_siteEntityIds.Count == 0 || entity == null || entity.net == null) return;
            ulong id = entity.net.ID.Value;
            if (!_siteEntityIds.Remove(id)) return;
            if (_entityToSiteId.TryGetValue(id, out string siteId))
            {
                _entityToSiteId.Remove(id);
                var site = _db?.Sites?.FirstOrDefault(s => s.SiteId == siteId);
                if (site != null)
                {
                    site.Entities.RemoveAll(e => e.NetId == id);
                    if (site.Entities.Count == 0)
                        _db.Sites.Remove(site);
                    _dataDirty = true;
                }
            }
        }

        private bool IsProtectedSiteOrEditorEntity(BaseEntity entity)
        {
            if (entity == null || entity.net == null) return false;
            ulong id = entity.net.ID.Value;
            if (_entityToSiteId.ContainsKey(id) || _siteEntityIds.Contains(id))
                return true;

            if (_editors.Count > 0)
            {
                foreach (var ed in _editors.Values)
                {
                    if (ed.Entities.Contains(entity))
                        return true;
                }
            }

            return false;
        }

        private object canRemove(BasePlayer player, BaseEntity entity)
        {
            if (_entityToSiteId.Count == 0 && _siteEntityIds.Count == 0 && _editors.Count == 0) return null;
            if (!IsProtectedSiteOrEditorEntity(entity)) return null;
            return Msg(player, "CannotRemoveSiteEntity");
        }

        private object CanAdminRemove(BasePlayer player, BaseEntity entity)
        {
            if (_entityToSiteId.Count == 0 && _siteEntityIds.Count == 0 && _editors.Count == 0) return null;
            if (!IsProtectedSiteOrEditorEntity(entity)) return null;
            return Msg(player, "CannotRemoveSiteEntity");
        }

        private bool IsBeaconItem(Item item)
        {
            if (item == null || item.skin == 0UL || item.info == null) return false;
            if (item.info.shortname != _config.BeaconItemShortname) return false;
            if (FindPresetBySkin(item.skin) != null) return true;
            return _config.BeaconSkinBase > 0UL
                && item.skin >= _config.BeaconSkinBase
                && item.skin < _config.BeaconSkinBase + 10000UL;
        }

        private object CanRecycle(Recycler recycler, Item item)
        {
            return IsBeaconItem(item) ? (object)false : null;
        }

        private object CanBeRecycled(Item item, Recycler recycler)
        {
            return IsBeaconItem(item) ? (object)false : null;
        }

        private object OnItemRecycle(Item item, Recycler recycler)
        {
            return IsBeaconItem(item) ? (object)false : null;
        }

        private object OnItemSkinChange(int skinId, Item item, RepairBench bench, BasePlayer player)
        {
            if (IsBeaconItem(item) || (skinId != 0 && FindPresetBySkin((ulong)(uint)skinId) != null))
            {
                if (player != null)
                    player.ChatMessage(Msg(player, "CannotModifyBeacon"));
                return false;
            }
            return null;
        }

        private void OnItemAddedToContainer(ItemContainer container, Item item)
        {
            if (item == null || item.skin == 0UL || !_presetsBySkin.ContainsKey(item.skin)) return;
            ApplyBeaconVisual(item, ResolveItemOwner(item, container));
        }

        private void OnItemStacked(Item target, Item source, ItemContainer container, int amount)
        {
            if (target == null || target.skin == 0UL || !_presetsBySkin.ContainsKey(target.skin)) return;
            ApplyBeaconVisual(target, ResolveItemOwner(target, container));
        }

        private void OnItemDropped(Item item, BaseEntity entity)
        {
            if (item == null || item.skin == 0UL || !_presetsBySkin.ContainsKey(item.skin)) return;
            ApplyBeaconVisual(item, null);
        }

        private object CanStackItem(Item source, Item target)
        {
            if (source == null || target == null) return null;
            bool srcBeacon = source.skin != 0UL && _presetsBySkin.ContainsKey(source.skin) && source.info?.shortname == _config.BeaconItemShortname;
            bool dstBeacon = target.skin != 0UL && _presetsBySkin.ContainsKey(target.skin) && target.info?.shortname == _config.BeaconItemShortname;
            if (!srcBeacon && !dstBeacon) return null;
            if (!srcBeacon || !dstBeacon || source.skin != target.skin) return false;
            if (source.blueprintTarget != 0 || target.blueprintTarget != 0 || source.instanceData != null || target.instanceData != null) return false;
            return true;
        }

        [HookMethod("CanShopBuy")]
        private bool CanShopBuy(string shortname, ulong skin)
        {
            return !_dataLoadFailed && shortname == _config.BeaconItemShortname && skin != 0UL && _presetsBySkin.ContainsKey(skin);
        }

        [HookMethod("GetShopDisplayName")]
        private string GetShopDisplayName(string shortname, ulong skin, string playerId)
        {
            if (shortname != _config.BeaconItemShortname || skin == 0UL || !_presetsBySkin.TryGetValue(skin, out var preset))
                return null;
            return BeaconDisplayName(playerId, preset);
        }

        [HookMethod("CreateShopItem")]
        private Item CreateShopItem(string shortname, ulong skin)
        {
            if (shortname != _config.BeaconItemShortname || skin == 0UL || !_presetsBySkin.TryGetValue(skin, out var preset))
                return null;
            var def = ItemManager.FindItemDefinition(_config.BeaconItemShortname);
            if (def == null) return null;
            Item item = ItemManager.Create(def, 1, preset.BeaconSkinId);
            if (item == null) return null;
            item.name = NeutralBeaconDisplayName(preset);
            return item;
        }

        [HookMethod("IsShopItem")]
        private bool IsShopItem(Item actual, string shortname, ulong skin)
        {
            if (actual == null || !actual.IsValid() || actual.info == null) return false;
            if (shortname != _config.BeaconItemShortname || actual.info.shortname != shortname) return false;
            if (skin == 0UL || actual.skin != skin || !_presetsBySkin.ContainsKey(skin)) return false;
            return actual.blueprintTarget == 0 && actual.instanceData == null && actual.amount >= 1;
        }

        [HookMethod("IsNearBuildSite")]
        private bool IsNearBuildSite(Vector3 pos, float extraPadding = 16f)
        {
            if (_db?.Sites == null || _db.Sites.Count == 0) return false;
            float pad = Mathf.Max(0f, extraPadding);
            for (int i = 0; i < _db.Sites.Count; i++)
            {
                SiteInstance site = _db.Sites[i];
                if (site?.Origin == null || site.Origin.Length < 3) continue;
                float r = Mathf.Max(12f, site.FootprintRadius) + pad;
                float dx = pos.x - site.Origin[0];
                float dz = pos.z - site.Origin[2];
                if (dx * dx + dz * dz <= r * r)
                    return true;
            }
            return false;
        }

        private void OnExplosiveThrown(BasePlayer player, BaseEntity entity, ThrownWeapon item)
        {
            HandleBeaconThrowOrDrop(player, entity, item);
        }

        private void OnExplosiveDropped(BasePlayer player, BaseEntity entity)
        {
            HandleBeaconThrowOrDrop(player, entity, player?.GetHeldEntity() as ThrownWeapon);
        }

        private void HandleBeaconThrowOrDrop(BasePlayer player, BaseEntity entity, ThrownWeapon weapon)
        {
            if (player == null) return;

            ulong skin = entity != null && entity.skinID != 0UL
                ? entity.skinID
                : (weapon?.GetItem()?.skin ?? player.GetActiveItem()?.skin ?? 0UL);
            if (skin == 0UL) return;

            SitePreset preset = FindPresetBySkin(skin);
            if (preset == null) return;

            ulong netId = entity?.net != null ? entity.net.ID.Value : 0UL;
            if (netId != 0UL && !_queuedBeaconEntities.Add(netId))
                return;

            if (entity != null)
            {
                entity.CancelInvoke();
                if (!entity.IsDestroyed)
                    entity.Kill();
            }

            ulong userId = player.userID;
            NextTick(() =>
            {
                if (netId != 0UL)
                    _queuedBeaconEntities.Remove(netId);

                if (entity != null && !entity.IsDestroyed)
                {
                    entity.CancelInvoke();
                    entity.Kill();
                }

                BasePlayer target = player != null && player.IsConnected
                    ? player
                    : (BasePlayer.FindByID(userId) ?? BasePlayer.FindSleeping(userId));
                if (target != null)
                    GiveBeaconItem(target, preset, 1, silent: true);

                if (target == null || !target.IsConnected)
                    return;

                if (_dataLoadFailed)
                {
                    target.ChatMessage(Msg(target, "DataLoadFailed"));
                    return;
                }

                if (!CanUse(target))
                {
                    target.ChatMessage(Msg(target, "NoPermission"));
                    return;
                }

                StartPreviewForPlayer(target, preset, requiresBeacon: true);
            });
        }

        #endregion

        #region Presets & Built-in High-Precision Designs

        private string GetPresetsDir()
        {
            string dir = Path.Combine(Interface.Oxide.DataDirectory, _config.SitePresetsDirectory);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        private void LoadOrSeedPresets()
        {
            _presets.Clear();
            _presetsBySkin.Clear();
            string dir = GetPresetsDir();
            foreach (var preset in BuildDefaultPresets())
            {
                string file = Path.Combine(dir, $"{preset.Id}.json");
                if (!File.Exists(file))
                {
                    try
                    {
                        File.WriteAllText(file, JsonConvert.SerializeObject(preset, Formatting.Indented));
                    }
                    catch (Exception ex)
                    {
                        PrintError($"Failed to seed default preset {file}: {ex.Message}");
                    }
                }
            }

            var files = Directory.GetFiles(dir, "*.json");
            foreach (var file in files)
            {
                try
                {
                    var preset = JsonConvert.DeserializeObject<SitePreset>(File.ReadAllText(file));
                    if (preset == null || string.IsNullOrEmpty(preset.Id) || !preset.Enabled) continue;
                    if (preset.BeaconSkinId == 0)
                        preset.BeaconSkinId = _config.BeaconSkinBase + (ulong)(_presets.Count + 1);
                    _presets[preset.Id] = preset;
                    if (preset.BeaconSkinId != 0UL)
                        _presetsBySkin[preset.BeaconSkinId] = preset;
                }
                catch (Exception ex)
                {
                    PrintError($"Failed to load preset {file}: {ex.Message}");
                }
            }

            Puts($"Loaded {_presets.Count} building site preset(s).");
        }

        private List<SitePreset> BuildDefaultPresets()
        {
            var list = new List<SitePreset>();

            // 1. sky_rock_island (36x38m): 5 inverted sealed rocks (pure natural rock plateau) + 4 angled underside windmills + 4 rim beacons
            var p1 = new SitePreset
            {
                Id = "sky_rock_island",
                DisplayName = "巨型浮空岩台空岛 (10×11地基)",
                Category = "sky",
                FootprintRadius = 26f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 1
            };
            p1.Parts.Add(MakePart(PrefabRockA, -8.0f, -1.8f, -8.5f, 180f, 0f, 0f));
            p1.Parts.Add(MakePart(PrefabRockA, 8.0f, -1.8f, -8.5f, 180f, 90f, 0f));
            p1.Parts.Add(MakePart(PrefabRockA, -8.0f, -1.8f, 8.5f, 180f, 270f, 0f));
            p1.Parts.Add(MakePart(PrefabRockA, 8.0f, -1.8f, 8.5f, 180f, 180f, 0f));
            p1.Parts.Add(MakePart(PrefabRockA, 0f, -4.4f, 0f, 180f, 45f, 0f));
            p1.Parts.Add(MakePart(PrefabWindmill, -13.5f, -2.4f, -15.0f, 145f, 225f, 0f));
            p1.Parts.Add(MakePart(PrefabWindmill, 13.5f, -2.4f, -15.0f, 145f, 135f, 0f));
            p1.Parts.Add(MakePart(PrefabWindmill, -13.5f, -2.4f, 15.0f, 145f, 315f, 0f));
            p1.Parts.Add(MakePart(PrefabWindmill, 13.5f, -2.4f, 15.0f, 145f, 45f, 0f));
            p1.Parts.Add(MakePart(PrefabSirenOrange, -15.0f, -3.55f, -16.0f, 180f, 0f, 0f, poweredLight: true));
            p1.Parts.Add(MakePart(PrefabSirenOrange, 15.0f, -3.05f, -18.0f, 180f, 0f, 0f, poweredLight: true));
            p1.Parts.Add(MakePart(PrefabSirenOrange, -15.0f, -3.05f, 18.0f, 180f, 0f, 0f, poweredLight: true));
            p1.Parts.Add(MakePart(PrefabSirenOrange, 15.0f, -3.55f, 16.0f, 180f, 0f, 0f, poweredLight: true));
            list.Add(p1);

            // 2. sky_airship (35x20m): 2x1 intact helipads + 3 frozen balloons + 4 underside turbines + 2 searchlights + 4 beacons
            var p2 = new SitePreset
            {
                Id = "sky_airship",
                DisplayName = "天空航母飞艇 (10×6地基)",
                Category = "sky",
                FootprintRadius = 24f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 2
            };
            p2.Parts.Add(MakePart(PrefabHelipad, -7.55f, 0f, 0f, 0f, 0f, 0f));
            p2.Parts.Add(MakePart(PrefabHelipad, 7.55f, 0f, 0f, 0f, 0f, 0f));
            p2.Parts.Add(MakePart(PrefabBalloon, -10.5f, 13.5f, 0f, 0f, 0f, 0f));
            p2.Parts.Add(MakePart(PrefabBalloon, 0f, 13.5f, 0f, 0f, 90f, 0f));
            p2.Parts.Add(MakePart(PrefabBalloon, 10.5f, 13.5f, 0f, 0f, 180f, 0f));
            p2.Parts.Add(MakePart(PrefabWindmill, -8.5f, -1.2f, 0f, 180f, 0f, 0f));
            p2.Parts.Add(MakePart(PrefabWindmill, 8.5f, -1.2f, 0f, 180f, 180f, 0f));
            p2.Parts.Add(MakePart(PrefabWindmill, 0f, -1.6f, -8.8f, 135f, 180f, 0f));
            p2.Parts.Add(MakePart(PrefabWindmill, 0f, -1.6f, 8.8f, 135f, 0f, 0f));
            p2.Parts.Add(MakePart(PrefabSearchLight, -14.5f, -2.6f, 0f, 180f, 270f, 0f, poweredLight: true));
            p2.Parts.Add(MakePart(PrefabSearchLight, 14.5f, -2.6f, 0f, 180f, 90f, 0f, poweredLight: true));
            p2.Parts.Add(MakePart(PrefabSirenOrange, -15.4f, -2.5f, -9.0f, 180f, 0f, 0f, poweredLight: true));
            p2.Parts.Add(MakePart(PrefabSirenOrange, 15.4f, -2.5f, -9.0f, 180f, 0f, 0f, poweredLight: true));
            p2.Parts.Add(MakePart(PrefabSirenOrange, -15.4f, -2.5f, 9.0f, 180f, 0f, 0f, poweredLight: true));
            p2.Parts.Add(MakePart(PrefabSirenOrange, 15.4f, -2.5f, 9.0f, 180f, 0f, 0f, poweredLight: true));
            list.Add(p2);

            // 3. sky_turbine_citadel (35x40m): Helicarrier-style 2x2 deck + 4 giant vertical inverted turbines + center lighthouse reactor core + lights
            var p3 = new SitePreset
            {
                Id = "sky_turbine_citadel",
                DisplayName = "浮空涡轮堡垒 (10×11地基)",
                Category = "sky",
                FootprintRadius = 26f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 3
            };
            p3.Parts.Add(MakePart(PrefabHelipad, -7.55f, 0f, -8.30f, 0f, 0f, 0f));
            p3.Parts.Add(MakePart(PrefabHelipad, 7.55f, 0f, -8.30f, 0f, 0f, 0f));
            p3.Parts.Add(MakePart(PrefabHelipad, -7.55f, 0f, 8.30f, 0f, 0f, 0f));
            p3.Parts.Add(MakePart(PrefabHelipad, 7.55f, 0f, 8.30f, 0f, 0f, 0f));
            p3.Parts.Add(MakePart(PrefabWindmill, -9.2f, -1.2f, -9.8f, 180f, 0f, 0f));
            p3.Parts.Add(MakePart(PrefabWindmill, 9.2f, -1.2f, -9.8f, 180f, 90f, 0f));
            p3.Parts.Add(MakePart(PrefabWindmill, -9.2f, -1.2f, 9.8f, 180f, 270f, 0f));
            p3.Parts.Add(MakePart(PrefabWindmill, 9.2f, -1.2f, 9.8f, 180f, 180f, 0f));
            p3.Parts.Add(MakePart(PrefabLighthouse, 0f, -6.2f, 0f, 180f, 0f, 0f));
            p3.Parts.Add(MakePart(PrefabSearchLight, -14.6f, -2.8f, -16.5f, 180f, 225f, 0f, poweredLight: true));
            p3.Parts.Add(MakePart(PrefabSearchLight, 14.6f, -2.8f, -16.5f, 180f, 135f, 0f, poweredLight: true));
            p3.Parts.Add(MakePart(PrefabSearchLight, -14.6f, -2.8f, 16.5f, 180f, 315f, 0f, poweredLight: true));
            p3.Parts.Add(MakePart(PrefabSearchLight, 14.6f, -2.8f, 16.5f, 180f, 45f, 0f, poweredLight: true));
            p3.Parts.Add(MakePart(PrefabSirenBlue, -15.4f, -2.5f, 0f, 180f, 0f, 0f, poweredLight: true));
            p3.Parts.Add(MakePart(PrefabSirenBlue, 15.4f, -2.5f, 0f, 180f, 0f, 0f, poweredLight: true));
            p3.Parts.Add(MakePart(PrefabSirenBlue, 0f, -2.5f, -17.2f, 180f, 0f, 0f, poweredLight: true));
            p3.Parts.Add(MakePart(PrefabSirenBlue, 0f, -2.5f, 17.2f, 180f, 0f, 0f, poweredLight: true));
            list.Add(p3);

            // 4. sky_rock_mini (22x20m): Compact solo floating rock island (pure natural rock plateau) + 2 underside thrusters
            var p4 = new SitePreset
            {
                Id = "sky_rock_mini",
                DisplayName = "独狼精致浮空岛 (5×6地基)",
                Category = "sky",
                FootprintRadius = 16f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 4
            };
            p4.Parts.Add(MakePart(PrefabRockA, 0f, -1.8f, -1.5f, 180f, 0f, 0f));
            p4.Parts.Add(MakePart(PrefabRockA, 0f, -1.8f, 1.5f, 180f, 180f, 0f));
            p4.Parts.Add(MakePart(PrefabWindmill, -8.2f, -2.2f, 0f, 145f, 270f, 0f));
            p4.Parts.Add(MakePart(PrefabWindmill, 8.2f, -2.2f, 0f, 145f, 90f, 0f));
            p4.Parts.Add(MakePart(PrefabSirenOrange, -10.0f, -2.05f, -7.0f, 180f, 0f, 0f, poweredLight: true));
            p4.Parts.Add(MakePart(PrefabSirenOrange, 10.0f, -2.05f, 7.0f, 180f, 0f, 0f, poweredLight: true));
            list.Add(p4);

            // 5. sea_island (36x38m): Pure natural rock ocean island + 4 coastal rim beacons
            var p5 = new SitePreset
            {
                Id = "sea_island",
                DisplayName = "海上超级浮岛 (10×11地基)",
                Category = "sea",
                FootprintRadius = 26f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 5
            };
            p5.Parts.Add(MakePart(PrefabRockA, -8.0f, -1.8f, -8.5f, 180f, 0f, 0f));
            p5.Parts.Add(MakePart(PrefabRockA, 8.0f, -1.8f, -8.5f, 180f, 90f, 0f));
            p5.Parts.Add(MakePart(PrefabRockA, -8.0f, -1.8f, 8.5f, 180f, 270f, 0f));
            p5.Parts.Add(MakePart(PrefabRockA, 8.0f, -1.8f, 8.5f, 180f, 180f, 0f));
            p5.Parts.Add(MakePart(PrefabSirenOrange, -15.0f, -0.83f, -16.0f, 0f, 0f, 0f, poweredLight: true));
            p5.Parts.Add(MakePart(PrefabSirenOrange, 15.0f, 0.09f, -18.0f, 0f, 0f, 0f, poweredLight: true));
            p5.Parts.Add(MakePart(PrefabSirenOrange, -15.0f, 0.09f, 18.0f, 0f, 0f, 0f, poweredLight: true));
            p5.Parts.Add(MakePart(PrefabSirenOrange, 15.0f, -0.83f, 16.0f, 0f, 0f, 0f, poweredLight: true));
            list.Add(p5);

            // 6. sea_turbine_rig (35x20m): Offshore wind platform + flanking reefs + 2 outer windmills + corner lighthouse beacon
            var p6 = new SitePreset
            {
                Id = "sea_turbine_rig",
                DisplayName = "海上风电钻井台 (10×6地基)",
                Category = "sea",
                FootprintRadius = 26f,
                DefaultAltitudeOffset = 0.5f,
                BeaconSkinId = _config.BeaconSkinBase + 6
            };
            p6.Parts.Add(MakePart(PrefabHelipad, -7.55f, 0f, 0f, 0f, 0f, 0f));
            p6.Parts.Add(MakePart(PrefabHelipad, 7.55f, 0f, 0f, 0f, 0f, 0f));
            p6.Parts.Add(MakePart(PrefabRockA, -8.0f, -2.6f, 0f, 180f, 0f, 0f));
            p6.Parts.Add(MakePart(PrefabRockA, 8.0f, -2.6f, 0f, 180f, 180f, 0f));
            p6.Parts.Add(MakePart(PrefabRockA, -18.0f, -4.5f, 5.0f, 180f, 90f, 0f));
            p6.Parts.Add(MakePart(PrefabWindmill, -20.4f, -3.0f, 6.5f, 0f, 0f, 0f));
            p6.Parts.Add(MakePart(PrefabRockA, 18.0f, -4.5f, 5.0f, 180f, 270f, 0f));
            p6.Parts.Add(MakePart(PrefabWindmill, 20.4f, -3.0f, 6.5f, 0f, 180f, 0f));
            p6.Parts.Add(MakePart(PrefabLighthouse, 17.4f, 1.2f, -10.5f, 0f, 0f, 0f));
            p6.Parts.Add(MakePart(PrefabSearchLight, -14.6f, -2.4f, -9.0f, 180f, 180f, 0f, poweredLight: true));
            p6.Parts.Add(MakePart(PrefabSearchLight, 14.6f, -2.4f, -9.0f, 180f, 180f, 0f, poweredLight: true));
            list.Add(p6);

            // 7. sea_mini_atoll (22x20m): Compact solo natural ocean reef island + 2 coastal rim beacons
            var p7 = new SitePreset
            {
                Id = "sea_mini_atoll",
                DisplayName = "独狼海上礁台 (5×6地基)",
                Category = "sea",
                FootprintRadius = 16f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 7
            };
            p7.Parts.Add(MakePart(PrefabRockA, 0f, -1.8f, -1.0f, 180f, 0f, 0f));
            p7.Parts.Add(MakePart(PrefabRockA, 0f, -1.8f, 1.0f, 180f, 180f, 0f));
            p7.Parts.Add(MakePart(PrefabSirenOrange, -10.0f, 0.02f, -7.0f, 0f, 0f, 0f, poweredLight: true));
            p7.Parts.Add(MakePart(PrefabSirenOrange, 10.0f, 0.02f, 7.0f, 0f, 0f, 0f, poweredLight: true));
            list.Add(p7);

            // 8. ground_rock_bunker (35x20m): Flat cavern floor + interlocking natural rock mountain cavern (zero scientists!)
            var p8 = new SitePreset
            {
                Id = "ground_rock_bunker",
                DisplayName = "巨岩掩体地堡 (10×6地基)",
                Category = "ground",
                FootprintRadius = 26f,
                DefaultAltitudeOffset = 0.6f,
                BeaconSkinId = _config.BeaconSkinBase + 8
            };
            p8.Parts.Add(MakePart(PrefabHelipad, -7.55f, 0f, 0f, 0f, 0f, 0f));
            p8.Parts.Add(MakePart(PrefabHelipad, 7.55f, 0f, 0f, 0f, 0f, 0f));
            p8.Parts.Add(MakePart(PrefabRockA, -25.5f, -2.0f, 1.0f, 0f, 90f, 0f));
            p8.Parts.Add(MakePart(PrefabRockA, 25.5f, -2.0f, 1.0f, 0f, 270f, 0f));
            p8.Parts.Add(MakePart(PrefabRockA, -9.5f, -2.0f, 19.8f, 0f, 0f, 0f));
            p8.Parts.Add(MakePart(PrefabRockA, 9.5f, -2.0f, 19.8f, 0f, 180f, 0f));
            p8.Parts.Add(MakePart(PrefabRockA, -9.0f, 11.0f, 5.5f, 0f, 30f, 0f));
            p8.Parts.Add(MakePart(PrefabRockA, 9.0f, 11.0f, 5.5f, 0f, 210f, 0f));
            p8.Parts.Add(MakePart(PrefabSirenOrange, -8.0f, 8.8f, -9.5f, 180f, 0f, 0f, poweredLight: true));
            p8.Parts.Add(MakePart(PrefabSirenOrange, 8.0f, 8.8f, -9.5f, 180f, 0f, 0f, poweredLight: true));
            list.Add(p8);

            // 9. ground_mesa_fortress (35x40m): Elevated flat highland mesa plateau (+7.5m) with interlocking natural rock cliff skirt
            var p9 = new SitePreset
            {
                Id = "ground_mesa_fortress",
                DisplayName = "拔地高台平层 (10×11地基)",
                Category = "ground",
                FootprintRadius = 28f,
                DefaultAltitudeOffset = 7.5f,
                BeaconSkinId = _config.BeaconSkinBase + 9
            };
            p9.Parts.Add(MakePart(PrefabHelipad, -7.55f, 0f, -8.30f, 0f, 0f, 0f));
            p9.Parts.Add(MakePart(PrefabHelipad, 7.55f, 0f, -8.30f, 0f, 0f, 0f));
            p9.Parts.Add(MakePart(PrefabHelipad, -7.55f, 0f, 8.30f, 0f, 0f, 0f));
            p9.Parts.Add(MakePart(PrefabHelipad, 7.55f, 0f, 8.30f, 0f, 0f, 0f));
            p9.Parts.Add(MakePart(PrefabRockA, -9.5f, -2.6f, -10.5f, 180f, 0f, 0f));
            p9.Parts.Add(MakePart(PrefabRockA, 9.5f, -2.6f, -10.5f, 180f, 90f, 0f));
            p9.Parts.Add(MakePart(PrefabRockA, -9.5f, -2.6f, 10.5f, 180f, 270f, 0f));
            p9.Parts.Add(MakePart(PrefabRockA, 9.5f, -2.6f, 10.5f, 180f, 180f, 0f));
            p9.Parts.Add(MakePart(PrefabRockA, -12.0f, -15.5f, 0f, 0f, 45f, 0f));
            p9.Parts.Add(MakePart(PrefabRockA, 12.0f, -15.5f, 0f, 0f, 225f, 0f));
            p9.Parts.Add(MakePart(PrefabRockA, 0f, -15.5f, 13.0f, 0f, 135f, 0f));
            p9.Parts.Add(MakePart(PrefabRockA, 0f, -15.5f, -13.0f, 0f, 315f, 0f));
            list.Add(p9);

            return list;
        }

        private static PresetPart MakePart(string prefab, float x, float y, float z, float rx, float ry, float rz, bool poweredLight = false)
        {
            return new PresetPart
            {
                Prefab = prefab,
                Pos = new[] { x, y, z },
                Rot = new[] { rx, ry, rz },
                Grade = -1,
                Skin = 0,
                ForceRepaired = true,
                FreezeBalloon = true,
                PoweredLight = poweredLight
            };
        }

        private SitePreset FindPresetBySkin(ulong skinId)
        {
            if (skinId == 0UL) return null;
            return _presetsBySkin.TryGetValue(skinId, out var preset) ? preset : null;
        }

        #endregion

        #region Database & Restart Stabilization

        private SiteDatabase CreateFreshDatabase()
        {
            return new SiteDatabase
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                WorldSeed = World.Seed,
                WorldSize = World.Size,
                Sites = new List<SiteInstance>()
            };
        }

        private void LoadDatabase()
        {
            _dataLoadFailed = false;
            _db = null;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile("CatBuildSites/sites"))
            {
                try
                {
                    _db = Interface.Oxide.DataFileSystem.ReadObject<SiteDatabase>("CatBuildSites/sites");
                    if (_db == null)
                    {
                        _dataLoadFailed = true;
                        PrintError("CatBuildSites/sites.json exists but deserialized to null; write-back locked to protect original save.");
                        _db = CreateFreshDatabase();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _dataLoadFailed = true;
                    PrintError("Failed reading existing CatBuildSites/sites.json; write-back locked to protect original save: " + ex.Message);
                    _db = CreateFreshDatabase();
                    return;
                }
            }

            string curWipe = SaveRestore.WipeId ?? string.Empty;
            if (_db == null || _db.WorldSeed != World.Seed || _db.WorldSize != World.Size ||
                (!string.IsNullOrEmpty(curWipe) && !string.IsNullOrEmpty(_db.WipeId) && _db.WipeId != curWipe))
            {
                _db = CreateFreshDatabase();
                SaveDatabase();
            }
            else if (string.IsNullOrEmpty(_db.WipeId))
            {
                _db.WipeId = curWipe;
                _dataDirty = true;
            }
        }

        private void SaveDatabase()
        {
            if (_dataLoadFailed || _db == null) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject("CatBuildSites/sites", _db);
                _dataDirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed saving CatBuildSites/sites.json: " + ex.Message);
            }
        }

        private void RebindAndStabilizeSavedSites()
        {
            _siteEntityIds.Clear();
            _entityToSiteId.Clear();
            int keptSites = 0, keptEntities = 0;

            for (int i = _db.Sites.Count - 1; i >= 0; i--)
            {
                var site = _db.Sites[i];
                for (int j = site.Entities.Count - 1; j >= 0; j--)
                {
                    var rec = site.Entities[j];
                    var ent = BaseNetworkable.serverEntities.Find(new NetworkableId(rec.NetId)) as BaseEntity;
                    if (ent == null || ent.IsDestroyed || !string.Equals(ent.PrefabName, rec.Prefab, StringComparison.OrdinalIgnoreCase))
                    {
                        site.Entities.RemoveAt(j);
                        _dataDirty = true;
                        continue;
                    }

                    ent.OwnerID = 0UL;
                    StabilizeEntity(ent, rec.ForceRepaired, rec.FreezeBalloon, rec.PoweredLight);
                    _siteEntityIds.Add(rec.NetId);
                    _entityToSiteId[rec.NetId] = site.SiteId;
                    keptEntities++;
                }

                if (site.Entities.Count == 0)
                {
                    _db.Sites.RemoveAt(i);
                    _dataDirty = true;
                }
                else
                {
                    keptSites++;
                }
            }

            if (keptSites > 0)
                Puts($"Rebound and stabilized {keptSites} saved build site(s) ({keptEntities} entities).");
        }

        private static void StabilizeEntity(BaseEntity ent, bool forceRepaired, bool freezeBalloon, bool poweredLight = false)
        {
            if (ent == null || ent.IsDestroyed) return;

            if (ent is ElectricWindmill wm)
            {
                // Disable vanilla AmIVisible occlusion polling (which stalls/jitters underslung turbines)
                // and lock constant smooth full-speed rotation with fixed vane aim.
                wm.CancelInvoke(wm.WindUpdate);
                wm.CancelInvoke("DecayTick");
                wm.SetHealth(wm.MaxHealth());
                wm.WindSpeedScale = 1f;
                wm.WindAimTime = 0f;
                wm.SetFlag(BaseEntity.Flags.Reserved8, true);
                wm.SendNetworkUpdateImmediate();
                return;
            }

            ent.CancelInvoke();

            if (ent is RepairableStructure rs && forceRepaired)
            {
                rs.ForceRepairedState(true);
                if (rs is BaseCombatEntity rsBce) rsBce.SetHealth(rsBce.MaxHealth());
                rs.SendNetworkUpdateImmediate();
            }
            else if (ent is HotAirBalloon hab && freezeBalloon)
            {
                hab.inflationLevel = 1f;
                hab.liftAmount = 0f;
                hab.windForce = 0f;
                hab.SetFlag(BaseEntity.Flags.On, false);
                hab.SetFlag(BalloonFullInflated, true);
                hab.SetFlag(BalloonHalfInflated, true);
                hab.SetFlag(BaseEntity.Flags.Locked, true);
                if (hab.myRigidbody != null)
                {
                    hab.myRigidbody.isKinematic = true;
                    hab.myRigidbody.useGravity = false;
                    hab.myRigidbody.constraints = RigidbodyConstraints.FreezeAll;
                }
                hab.CancelInvoke(hab.DecayTick);
                hab.CancelInvoke(hab.UpdateIsGrounded);
                hab.enabled = false;
                hab.SendNetworkUpdateImmediate();
            }
            else if (ent is SearchLight sl)
            {
                sl.needsBuildingPrivilegeToUse = true;
                sl.SetFlag(BaseEntity.Flags.Locked, true);
                if (poweredLight)
                {
                    sl.SetFlag(BaseEntity.Flags.Reserved8, true);
                    sl.SetFlag(BaseEntity.Flags.On, true);
                }
                sl.SetHealth(sl.MaxHealth());
                sl.SendNetworkUpdateImmediate();
            }
            else if (ent is IOEntity io && poweredLight)
            {
                io.SetFlag(BaseEntity.Flags.Reserved8, true);
                io.SetFlag(BaseEntity.Flags.On, true);
                io.SetHealth(io.MaxHealth());
                io.SendNetworkUpdateImmediate();
            }
            else if (ent is BuildingBlock bb)
            {
                bb.grounded = true;
                bb.SetHealthToMax();
            }
            else if (ent is BaseCombatEntity bce)
            {
                bce.SetHealth(bce.MaxHealth());
            }
        }

        private void CacheMonumentPositions()
        {
            _monumentPositions.Clear();
            var monuments = UnityEngine.Object.FindObjectsOfType<MonumentInfo>();
            if (monuments == null) return;
            for (int i = 0; i < monuments.Length; i++)
            {
                if (monuments[i] != null)
                    _monumentPositions.Add(monuments[i].transform.position);
            }
        }

        #endregion

        #region Placement Validation & Spawning

        private static bool IsSameOrTeammate(ulong userA, ulong userB)
        {
            if (userA == 0UL || userB == 0UL) return false;
            if (userA == userB) return true;
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(userA);
            return team?.members != null && team.members.Contains(userB);
        }

        private static bool IsFriendlyBuildingEntity(BasePlayer player, BaseEntity entity)
        {
            if (player == null || entity == null) return false;
            if (entity is BuildingPrivlidge tc)
                return tc.IsAuthed(player) || IsSameOrTeammate(player.userID, tc.OwnerID);

            BuildingPrivlidge blockTc = entity.GetBuildingPrivilege();
            if (blockTc != null)
                return blockTc.IsAuthed(player) || IsSameOrTeammate(player.userID, blockTc.OwnerID);

            return entity.OwnerID != 0UL && IsSameOrTeammate(player.userID, entity.OwnerID);
        }

        private static float GetSafeWaterHeight(Vector3 pos, out bool hasWater)
        {
            float raw = TerrainMeta.WaterMap != null ? TerrainMeta.WaterMap.GetHeight(pos) : 0f;
            // TerrainWaterMap returns TerrainMeta.Position.y (-500) where no water surface exists
            hasWater = raw > -100f;
            return hasWater ? raw : 0f;
        }

        private bool ValidateSitePlacement(BasePlayer player, SitePreset preset, Vector3 origin, bool isAdmin, out string errorMsg)
        {
            errorMsg = null;

            if (!IsFiniteVector(origin))
            {
                errorMsg = Msg(player, "InvalidNumber");
                return false;
            }

            float terrainY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(origin) : 0f;
            float waterY = GetSafeWaterHeight(origin, out bool hasWater);
            bool isOverWater = hasWater && waterY > terrainY + 1.5f;

            float surfaceY = hasWater ? Mathf.Max(terrainY, waterY) : terrainY;
            string cat = (preset.Category ?? "ground").ToLowerInvariant();
            if (cat == "sky")
            {
                float relSkyY = origin.y - surfaceY;
                if (!isAdmin && (relSkyY < _config.MinSkyAltitude || relSkyY > _config.MaxSkyAltitude))
                {
                    errorMsg = Msg(player, "ErrSkyHeight", _config.MinSkyAltitude, _config.MaxSkyAltitude);
                    return false;
                }
            }
            else if (cat == "sea")
            {
                if (!isOverWater && !isAdmin)
                {
                    errorMsg = Msg(player, "ErrNeedWater");
                    return false;
                }

                float relWaterY = origin.y - waterY;
                if (!isAdmin && (relWaterY < _config.MinSurfaceAltitudeOffset || relWaterY > _config.MaxSurfaceAltitudeOffset))
                {
                    errorMsg = Msg(player, "ErrSurfaceHeight", _config.MinSurfaceAltitudeOffset, _config.MaxSurfaceAltitudeOffset);
                    return false;
                }
            }
            else
            {
                if (isOverWater && !isAdmin)
                {
                    errorMsg = Msg(player, "ErrNeedLand");
                    return false;
                }

                float relTerrainY = origin.y - terrainY;
                if (!isAdmin && (relTerrainY < _config.MinSurfaceAltitudeOffset || relTerrainY > _config.MaxSurfaceAltitudeOffset))
                {
                    errorMsg = Msg(player, "ErrSurfaceHeight", _config.MinSurfaceAltitudeOffset, _config.MaxSurfaceAltitudeOffset);
                    return false;
                }
            }

            if (isAdmin) return true;

            // Check monuments (2D XZ)
            if (_config.MinDistanceFromMonuments > 0f && _monumentPositions.Count > 0)
            {
                float minSq = _config.MinDistanceFromMonuments * _config.MinDistanceFromMonuments;
                for (int i = 0; i < _monumentPositions.Count; i++)
                {
                    Vector3 mp = _monumentPositions[i];
                    float dx = origin.x - mp.x, dz = origin.z - mp.z;
                    if (dx * dx + dz * dz < minSq)
                    {
                        errorMsg = Msg(player, "ErrMonument", _config.MinDistanceFromMonuments);
                        return false;
                    }
                }
            }

            // Check other build sites (2D XZ)
            if (_config.MinDistanceFromOtherSites > 0f)
            {
                float minSq = _config.MinDistanceFromOtherSites * _config.MinDistanceFromOtherSites;
                foreach (var s in _db.Sites)
                {
                    float dx = origin.x - s.Origin[0], dz = origin.z - s.Origin[2];
                    if (dx * dx + dz * dz < minSq)
                    {
                        errorMsg = Msg(player, "ErrOtherSite", _config.MinDistanceFromOtherSites);
                        return false;
                    }
                }
            }

            // Check existing player buildings / TCs using 2D XZ horizontal distance across the full vertical column
            if (_config.MinDistanceFromPlayerBuildings > 0f)
            {
                float min2D = _config.MinDistanceFromPlayerBuildings;
                float minOwn3D = Mathf.Max(12f, preset.FootprintRadius + 4f);
                Vector2 originXZ = new Vector2(origin.x, origin.z);
                Vector3 colBottom = new Vector3(origin.x, Mathf.Min(terrainY, waterY) - 40f, origin.z);
                Vector3 colTop = new Vector3(origin.x, Mathf.Max(surfaceY + _config.MaxSkyAltitude, origin.y) + 100f, origin.z);
                Collider[] cols = Physics.OverlapCapsule(
                    colBottom,
                    colTop,
                    min2D + 4f,
                    LayerMask.GetMask("Construction", "Deployed"),
                    QueryTriggerInteraction.Ignore);

                for (int i = 0; i < cols.Length; i++)
                {
                    Collider col = cols[i];
                    if (col == null) continue;
                    BaseEntity h = col.ToBaseEntity();
                    if (h == null || h.IsDestroyed || h.net == null) continue;
                    if (_siteEntityIds.Contains(h.net.ID.Value)) continue;
                    if (!(h is BuildingBlock) && !(h is BuildingPrivlidge)) continue;

                    Vector3 hp = h.transform.position;
                    float dist2D = Vector2.Distance(originXZ, new Vector2(hp.x, hp.z));
                    if (dist2D >= min2D) continue;

                    if (!IsFriendlyBuildingEntity(player, h) || Vector3.Distance(origin, hp) < minOwn3D)
                    {
                        errorMsg = Msg(player, "ErrBuilding", _config.MinDistanceFromPlayerBuildings);
                        return false;
                    }
                }
            }

            return true;
        }

        private SiteInstance SpawnSite(SitePreset preset, Vector3 origin, float yaw, ulong ownerId, string ownerName)
        {
            var instance = new SiteInstance
            {
                SiteId = Guid.NewGuid().ToString("N").Substring(0, 8),
                PresetId = preset.Id,
                OwnerId = ownerId,
                OwnerName = ownerName ?? "Server",
                Origin = new[] { origin.x, origin.y, origin.z },
                Yaw = yaw,
                FootprintRadius = preset.FootprintRadius,
                CreatedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };

            Quaternion siteRot = Quaternion.Euler(0f, yaw, 0f);

            foreach (var part in preset.Parts)
            {
                Vector3 localPos = new Vector3(part.Pos[0], part.Pos[1], part.Pos[2]);
                Vector3 worldPos = origin + siteRot * localPos;
                Quaternion worldRot = siteRot * Quaternion.Euler(part.Rot[0], part.Rot[1], part.Rot[2]);

                var ent = GameManager.server.CreateEntity(part.Prefab, worldPos, worldRot);
                if (ent == null)
                {
                    PrintWarning($"Failed to create preset part prefab: {part.Prefab}");
                    continue;
                }

                ent.enableSaving = true;
                ent.OwnerID = 0UL;
                if (part.Skin != 0) ent.skinID = part.Skin;

                if (ent is BuildingBlock bb)
                {
                    bb.grounded = true;
                    bb.Spawn();
                    if (part.Grade >= 0)
                        bb.ChangeGradeAndSkin((BuildingGrade.Enum)part.Grade, part.Skin, false, true);
                }
                else
                {
                    ent.Spawn();
                }

                StabilizeEntity(ent, part.ForceRepaired, part.FreezeBalloon, part.PoweredLight);

                ulong netId = ent.net.ID.Value;
                _siteEntityIds.Add(netId);
                _entityToSiteId[netId] = instance.SiteId;
                instance.Entities.Add(new TrackedEntityRecord
                {
                    NetId = netId,
                    Prefab = ent.PrefabName,
                    ForceRepaired = part.ForceRepaired,
                    FreezeBalloon = part.FreezeBalloon,
                    PoweredLight = part.PoweredLight
                });
            }

            _db.Sites.Add(instance);
            _dataDirty = true;
            SaveDatabase();
            return instance;
        }

        private int KillSiteInstance(SiteInstance site)
        {
            if (site == null) return 0;
            int removed = 0;
            foreach (var rec in site.Entities.ToArray())
            {
                _siteEntityIds.Remove(rec.NetId);
                _entityToSiteId.Remove(rec.NetId);
                var ent = BaseNetworkable.serverEntities.Find(new NetworkableId(rec.NetId)) as BaseEntity;
                if (ent != null && !ent.IsDestroyed)
                {
                    ent.Kill();
                    removed++;
                }
            }
            _db.Sites.Remove(site);
            _dataDirty = true;
            SaveDatabase();
            return removed;
        }

        private int CountPlayerStructureObjectsOnSite(SiteInstance site)
        {
            Vector3 center = new Vector3(site.Origin[0], site.Origin[1], site.Origin[2]);
            float radius = Mathf.Max(site.FootprintRadius + 4f, _config.ReclaimCheckRadius);
            var list = Facepunch.Pool.Get<List<BaseEntity>>();
            int count = 0;
            try
            {
                Vis.Entities(center, radius, list, LayerMask.GetMask("Construction", "Deployed"));
                foreach (var ent in list)
                {
                    if (ent == null || ent.IsDestroyed || ent.net == null) continue;
                    if (_siteEntityIds.Contains(ent.net.ID.Value)) continue;
                    if (ent is BuildingBlock || ent is DecayEntity || ent is StorageContainer)
                        count++;
                }
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref list);
            }
            return count;
        }

        private int AutoSpawnConfiguredSites()
        {
            int spawned = 0;
            float halfWorld = World.Size * 0.42f;
            foreach (var kv in _config.AutoSpawnCounts)
            {
                int target = kv.Value;
                if (target <= 0) continue;
                var candidates = _presets.Values.Where(p => string.Equals(p.Category, kv.Key, StringComparison.OrdinalIgnoreCase)).ToList();
                if (candidates.Count == 0) continue;

                for (int n = 0; n < target; n++)
                {
                    var preset = candidates[UnityEngine.Random.Range(0, candidates.Count)];
                    for (int attempt = 0; attempt < 40; attempt++)
                    {
                        float x = UnityEngine.Random.Range(-halfWorld, halfWorld);
                        float z = UnityEngine.Random.Range(-halfWorld, halfWorld);
                        Vector3 pos = ComputeDefaultOriginForPreset(preset, new Vector3(x, 0f, z));
                        if (!ValidateSitePlacement(null, preset, pos, isAdmin: false, out _)) continue;
                        SpawnSite(preset, pos, UnityEngine.Random.Range(0f, 360f), 0UL, "Server");
                        spawned++;
                        break;
                    }
                }
            }
            return spawned;
        }

        #endregion

        #region Preview & Beacon Helpers

        private Vector3 ComputeDefaultOriginForPreset(SitePreset preset, Vector3 referencePos)
        {
            float terrainY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(referencePos) : 0f;
            float waterY = GetSafeWaterHeight(referencePos, out bool hasWater);
            string cat = (preset.Category ?? "ground").ToLowerInvariant();

            if (cat == "sky")
            {
                float surfaceY = hasWater ? Mathf.Max(terrainY, waterY) : terrainY;
                float relY = Mathf.Clamp(_config.DefaultSkyHeightAboveGround, _config.MinSkyAltitude, _config.MaxSkyAltitude);
                return new Vector3(referencePos.x, surfaceY + relY, referencePos.z);
            }
            if (cat == "sea")
            {
                float seaBaseY = hasWater ? waterY : Mathf.Max(0f, terrainY);
                return new Vector3(referencePos.x, seaBaseY + _config.SeaSurfaceOffset + preset.DefaultAltitudeOffset, referencePos.z);
            }
            return new Vector3(referencePos.x, terrainY + preset.DefaultAltitudeOffset, referencePos.z);
        }

        private Vector3 GetAimPoint(BasePlayer player, SitePreset preset)
        {
            Vector3 refPos = player.transform.position + player.eyes.BodyForward() * 25f;
            if (Physics.Raycast(player.eyes.HeadRay(), out RaycastHit hit, 120f, LayerMask.GetMask("Terrain", "World", "Water")))
                refPos = hit.point;
            return ComputeDefaultOriginForPreset(preset, refPos);
        }

        private void StartPreviewForPlayer(BasePlayer player, SitePreset preset, bool requiresBeacon)
        {
            CancelPreview(player.userID);

            bool isAdmin = IsAdmin(player);
            if (!isAdmin && _config.MaxSitesPerPlayer > 0)
            {
                int owned = _db.Sites.Count(s => s.OwnerId == player.userID);
                if (owned >= _config.MaxSitesPerPlayer)
                {
                    player.ChatMessage(Msg(player, "MaxSitesReached", _config.MaxSitesPerPlayer));
                    return;
                }
            }

            if (requiresBeacon && !HasBeaconItem(player, preset.BeaconSkinId))
            {
                player.ChatMessage(Msg(player, "NoBeaconItem", PresetDisplayName(player, preset)));
                return;
            }

            Vector3 origin = GetAimPoint(player, preset);
            float yaw = Mathf.Round(player.eyes.rotation.eulerAngles.y / 15f) * 15f;

            var session = new PreviewSession
            {
                PlayerId = player.userID,
                PresetId = preset.Id,
                Origin = origin,
                Yaw = yaw,
                RequiresBeacon = requiresBeacon,
                BeaconSkinId = preset.BeaconSkinId,
                ExpireTime = Time.realtimeSinceStartup + _config.PreviewDurationSeconds
            };

            _previews[player.userID] = session;
            DrawPreviewVisual(player, session, preset);

            session.DrawTimer = timer.Every(2f, () =>
            {
                if (!_previews.TryGetValue(session.PlayerId, out var cur) || cur != session)
                    return;
                var pl = BasePlayer.FindByID(session.PlayerId);
                if (pl == null || !pl.IsConnected || Time.realtimeSinceStartup >= session.ExpireTime)
                {
                    CancelPreview(session.PlayerId);
                    return;
                }
                if (_presets.TryGetValue(session.PresetId, out var pr))
                    DrawPreviewVisual(pl, session, pr);
            });

            player.ChatMessage(Msg(player, "PreviewStarted", PresetDisplayName(player, preset), FormatPos(origin), yaw));
            if (!ValidateSitePlacement(player, preset, origin, isAdmin, out string err))
                player.ChatMessage(Msg(player, "PreviewInvalid", err));
        }

        private void DrawPreviewVisual(BasePlayer player, PreviewSession session, SitePreset preset)
        {
            bool valid = ValidateSitePlacement(player, preset, session.Origin, IsAdmin(player), out _);
            Color col = valid ? Color.green : Color.red;

            // Note: ddraw requires admin flag on client to render; always safe to call and harmless for non-admins
            if (player.IsAdmin)
            {
                player.SendConsoleCommand("ddraw.sphere", 2.1f, col, session.Origin, preset.FootprintRadius);
                Vector3 fwd = Quaternion.Euler(0f, session.Yaw, 0f) * Vector3.forward * (preset.FootprintRadius + 4f);
                player.SendConsoleCommand("ddraw.arrow", 2.1f, Color.cyan, session.Origin + Vector3.up * 2f, session.Origin + Vector3.up * 2f + fwd, 1.5f);
                player.SendConsoleCommand("ddraw.text", 2.1f, col, session.Origin + Vector3.up * 5f,
                    $"{PresetDisplayName(player, preset)}\nYaw:{session.Yaw:F0}° Y:{session.Origin.y:F1}m [{(valid ? "OK" : "BLOCKED")}]");
            }
        }

        private void CancelPreview(ulong playerId)
        {
            if (_previews.TryGetValue(playerId, out var session))
            {
                session.DrawTimer?.Destroy();
                _previews.Remove(playerId);
            }
        }

        private bool HasBeaconItem(BasePlayer player, ulong skinId)
        {
            return FindBeaconItem(player, skinId) != null;
        }

        private Item FindBeaconInContainer(ItemContainer container, ulong skinId)
        {
            if (container?.itemList == null) return null;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item it = container.itemList[i];
                if (it != null && it.info != null && it.info.shortname == _config.BeaconItemShortname && it.skin == skinId)
                    return it;
            }
            return null;
        }

        private Item FindBeaconItem(BasePlayer player, ulong skinId)
        {
            if (player?.inventory == null) return null;
            return FindBeaconInContainer(player.inventory.containerBelt, skinId)
                ?? FindBeaconInContainer(player.inventory.containerMain, skinId)
                ?? FindBeaconInContainer(player.inventory.GetBackpackWithInventory()?.contents, skinId);
        }

        private bool ConsumeBeaconItem(BasePlayer player, ulong skinId)
        {
            var it = FindBeaconItem(player, skinId);
            if (it == null) return false;
            it.UseItem(1);
            return true;
        }

        private bool GiveBeaconItem(BasePlayer player, SitePreset preset, int amount, bool silent = false)
        {
            if (player == null) return false;
            var def = ItemManager.FindItemDefinition(_config.BeaconItemShortname);
            if (def == null)
            {
                PrintError($"Invalid BeaconItemShortname: {_config.BeaconItemShortname}");
                return false;
            }
            var item = ItemManager.Create(def, amount, preset.BeaconSkinId);
            if (item == null) return false;
            item.name = BeaconDisplayName(player.UserIDString, preset);

            ItemContainer wearBackpack = player.inventory?.GetBackpackWithInventory()?.contents;
            bool given = player.inventory != null && (
                player.inventory.GiveItem(item) ||
                (wearBackpack != null && item.MoveToContainer(wearBackpack)));
            if (!given)
            {
                ApplyBeaconVisual(item, null);
                item.Drop(player.GetDropPosition(), player.GetDropVelocity());
            }
            else
            {
                ApplyBeaconVisual(item, player);
            }

            if (!silent && player.IsConnected)
                player.ChatMessage(Msg(player, "BeaconReceived", PresetDisplayName(player, preset), preset.Id));
            return true;
        }

        #endregion

        #region Chat & Console Commands

        private bool IsAdmin(BasePlayer player)
        {
            return player != null && (player.IsAdmin || permission.UserHasPermission(player.UserIDString, PermAdmin));
        }

        private bool CanUse(BasePlayer player)
        {
            return player != null && (IsAdmin(player) || permission.UserHasPermission(player.UserIDString, PermUse));
        }

        [ChatCommand("site")]
        private void CmdSite(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            if (_dataLoadFailed)
            {
                player.ChatMessage(Msg(player, "DataLoadFailed"));
                return;
            }
            if (args == null || args.Length == 0)
            {
                RefreshPlayerBeacons(player);
                SendHelp(player);
                return;
            }

            RefreshPlayerBeacons(player);
            string sub = args[0].ToLowerInvariant();
            switch (sub)
            {
                case "list":
                {
                    var lines = new List<string> { Msg(player, "ListHeader") };
                    foreach (var p in _presets.Values)
                        lines.Add(Msg(player, "ListRow", p.Id, PresetDisplayName(player, p), p.Category, p.Parts.Count));
                    lines.Add(Msg(player, "ListFooter"));
                    player.ChatMessage(string.Join("\n", lines));
                    return;
                }

                case "preview":
                {
                    if (!CanUse(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    if (args.Length < 2 || !_presets.TryGetValue(args[1], out var preset))
                    {
                        player.ChatMessage(Msg(player, "PresetNotFound", args.Length > 1 ? args[1] : ""));
                        return;
                    }
                    bool requiresBeacon = !IsAdmin(player);
                    StartPreviewForPlayer(player, preset, requiresBeacon);
                    return;
                }

                case "rot":
                {
                    if (!_previews.TryGetValue(player.userID, out var s)) { player.ChatMessage(Msg(player, "PreviewNone")); return; }
                    float delta = 45f;
                    if (args.Length > 1 && (!TryParseFiniteFloat(args[1], out delta)))
                    {
                        player.ChatMessage(Msg(player, "InvalidNumber"));
                        return;
                    }
                    s.Yaw = (s.Yaw + delta) % 360f;
                    if (s.Yaw < 0f) s.Yaw += 360f;
                    s.ExpireTime = Time.realtimeSinceStartup + _config.PreviewDurationSeconds;
                    if (_presets.TryGetValue(s.PresetId, out var pr))
                    {
                        DrawPreviewVisual(player, s, pr);
                        player.ChatMessage(Msg(player, "PreviewRotated", s.Yaw));
                    }
                    return;
                }

                case "height":
                {
                    if (!_previews.TryGetValue(player.userID, out var s)) { player.ChatMessage(Msg(player, "PreviewNone")); return; }
                    float delta = 5f;
                    if (args.Length > 1 && (!TryParseFiniteFloat(args[1], out delta)))
                    {
                        player.ChatMessage(Msg(player, "InvalidNumber"));
                        return;
                    }
                    float nextY = s.Origin.y + delta;
                    if (float.IsNaN(nextY) || float.IsInfinity(nextY))
                    {
                        player.ChatMessage(Msg(player, "InvalidNumber"));
                        return;
                    }
                    s.Origin.y = nextY;
                    s.ExpireTime = Time.realtimeSinceStartup + _config.PreviewDurationSeconds;
                    if (_presets.TryGetValue(s.PresetId, out var pr))
                    {
                        DrawPreviewVisual(player, s, pr);
                        player.ChatMessage(Msg(player, "PreviewHeightAdjusted", s.Origin.y));
                        if (!ValidateSitePlacement(player, pr, s.Origin, IsAdmin(player), out string err))
                            player.ChatMessage(Msg(player, "PreviewInvalid", err));
                    }
                    return;
                }

                case "move":
                {
                    if (!_previews.TryGetValue(player.userID, out var s)) { player.ChatMessage(Msg(player, "PreviewNone")); return; }
                    if (_presets.TryGetValue(s.PresetId, out var pr))
                    {
                        s.Origin = GetAimPoint(player, pr);
                        s.ExpireTime = Time.realtimeSinceStartup + _config.PreviewDurationSeconds;
                        DrawPreviewVisual(player, s, pr);
                        player.ChatMessage(Msg(player, "PreviewMoved", FormatPos(s.Origin)));
                        if (!ValidateSitePlacement(player, pr, s.Origin, IsAdmin(player), out string err))
                            player.ChatMessage(Msg(player, "PreviewInvalid", err));
                    }
                    return;
                }

                case "cancel":
                {
                    if (!_previews.ContainsKey(player.userID)) { player.ChatMessage(Msg(player, "PreviewNone")); return; }
                    CancelPreview(player.userID);
                    player.ChatMessage(Msg(player, "PreviewCancelled"));
                    return;
                }

                case "confirm":
                {
                    if (!CanUse(player))
                    {
                        CancelPreview(player.userID);
                        player.ChatMessage(Msg(player, "NoPermission"));
                        return;
                    }
                    if (!_previews.TryGetValue(player.userID, out var s)) { player.ChatMessage(Msg(player, "PreviewNone")); return; }
                    if (!_presets.TryGetValue(s.PresetId, out var pr)) { CancelPreview(player.userID); return; }

                    bool isAdmin = IsAdmin(player);
                    if (!isAdmin && _config.MaxSitesPerPlayer > 0)
                    {
                        int owned = _db.Sites.Count(x => x.OwnerId == player.userID);
                        if (owned >= _config.MaxSitesPerPlayer)
                        {
                            CancelPreview(player.userID);
                            player.ChatMessage(Msg(player, "MaxSitesReached", _config.MaxSitesPerPlayer));
                            return;
                        }
                    }

                    if (!ValidateSitePlacement(player, pr, s.Origin, isAdmin, out string err))
                    {
                        player.ChatMessage(Msg(player, "PreviewInvalid", err));
                        return;
                    }

                    if (s.RequiresBeacon && !ConsumeBeaconItem(player, s.BeaconSkinId))
                    {
                        player.ChatMessage(Msg(player, "NoBeaconItem", PresetDisplayName(player, pr)));
                        CancelPreview(player.userID);
                        return;
                    }

                    bool broadcast = _config.BroadcastSiteSpawn && s.RequiresBeacon;
                    var origin = s.Origin;
                    var yaw = s.Yaw;
                    CancelPreview(player.userID);

                    SpawnSite(pr, origin, yaw, player.userID, player.displayName);
                    player.ChatMessage(Msg(player, "SiteSpawned", PresetDisplayName(player, pr), FormatPos(origin)));
                    if (broadcast)
                    {
                        float now = Time.realtimeSinceStartup;
                        float cd = Mathf.Max(0f, _config.BroadcastCooldownSeconds);
                        if (cd <= 0f || !_broadcastCooldowns.TryGetValue(player.userID, out float nextOk) || now >= nextOk)
                        {
                            if (cd > 0f) _broadcastCooldowns[player.userID] = now + cd;
                            string cat = (pr.Category ?? "ground").ToLowerInvariant();
                            string msgKey = (cat == "sky" || cat == "sea" || cat == "ground")
                                ? "SiteSpawnBroadcast." + cat
                                : "SiteSpawnBroadcast";
                            foreach (var viewer in BasePlayer.activePlayerList)
                            {
                                if (viewer == null || !viewer.IsConnected) continue;
                                viewer.ChatMessage(Msg(viewer, msgKey, player.displayName, PresetDisplayName(viewer, pr)));
                            }
                        }
                    }
                    return;
                }

                case "reclaim":
                {
                    if (!_config.AllowPlayerReclaimWhenEmpty && !IsAdmin(player))
                    {
                        player.ChatMessage(Msg(player, "ReclaimDisabled"));
                        return;
                    }
                    var owned = _db.Sites.Where(x => x.OwnerId == player.userID).ToList();
                    if (owned.Count == 0)
                    {
                        player.ChatMessage(Msg(player, "ReclaimNoSite"));
                        return;
                    }
                    // Pick nearest owned site
                    SiteInstance target = owned.OrderBy(x => Vector3.Distance(player.transform.position, new Vector3(x.Origin[0], x.Origin[1], x.Origin[2]))).First();
                    int objects = CountPlayerStructureObjectsOnSite(target);
                    if (objects > 0 && !IsAdmin(player))
                    {
                        player.ChatMessage(Msg(player, "ReclaimNotEmpty", objects));
                        return;
                    }
                    string presetId = target.PresetId;
                    KillSiteInstance(target);
                    if (_presets.TryGetValue(presetId, out var pr))
                    {
                        GiveBeaconItem(player, pr, 1, silent: true);
                        player.ChatMessage(Msg(player, "SiteReclaimed", PresetDisplayName(player, pr)));
                    }
                    else
                    {
                        player.ChatMessage(Msg(player, "SiteReclaimed", presetId));
                    }
                    return;
                }

                case "up":
                {
                    if (!_config.AllowSkyAccessCommand && !IsAdmin(player))
                    {
                        player.ChatMessage(Msg(player, "SkyAccessDisabled"));
                        return;
                    }
                    var skySite = _db.Sites.FirstOrDefault(x => x.OwnerId == player.userID && _presets.TryGetValue(x.PresetId, out var pr) && pr.Category == "sky");
                    if (skySite == null)
                    {
                        player.ChatMessage(Msg(player, "SkyAccessNone"));
                        return;
                    }
                    if (!IsAdmin(player) && _skyAccessCooldowns.TryGetValue(player.userID, out float nextOk) && Time.realtimeSinceStartup < nextOk)
                    {
                        player.ChatMessage(Msg(player, "SkyAccessCooldown", nextOk - Time.realtimeSinceStartup));
                        return;
                    }
                    _skyAccessCooldowns[player.userID] = Time.realtimeSinceStartup + _config.SkyAccessCooldownSeconds;
                    Vector3 dest = new Vector3(skySite.Origin[0], skySite.Origin[1] + 1.5f, skySite.Origin[2]);
                    player.Teleport(dest);
                    string skyLabel = _presets.TryGetValue(skySite.PresetId, out var skyPr) ? PresetDisplayName(player, skyPr) : skySite.PresetId;
                    player.ChatMessage(Msg(player, "SkyAccessDone", skyLabel));
                    return;
                }

                case "add":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    if (args.Length < 2 || !EditorAliases.TryGetValue(args[1], out string prefabPath))
                    {
                        player.ChatMessage(Msg(player, "EditorAvailableParts", string.Join(", ", EditorAliases.Keys)));
                        return;
                    }
                    EditorAddPart(player, prefabPath);
                    return;
                }

                case "pick":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    EditorPickTarget(player);
                    return;
                }

                case "nudge":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    float dx = args.Length > 1 && TryParseFiniteFloat(args[1], out float vx) ? vx : 0f;
                    float dy = args.Length > 2 && TryParseFiniteFloat(args[2], out float vy) ? vy : 0f;
                    float dz = args.Length > 3 && TryParseFiniteFloat(args[3], out float vz) ? vz : 0f;
                    EditorNudge(player, new Vector3(dx, dy, dz));
                    return;
                }

                case "spin":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    float rx = args.Length > 1 && TryParseFiniteFloat(args[1], out float vx) ? vx : 0f;
                    float ry = args.Length > 2 && TryParseFiniteFloat(args[2], out float vy) ? vy : 0f;
                    float rz = args.Length > 3 && TryParseFiniteFloat(args[3], out float vz) ? vz : 0f;
                    EditorSpin(player, new Vector3(rx, ry, rz));
                    return;
                }

                case "clone":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    float dx = args.Length > 1 && TryParseFiniteFloat(args[1], out float vx) ? vx : 0f;
                    float dy = args.Length > 2 && TryParseFiniteFloat(args[2], out float vy) ? vy : 0f;
                    float dz = args.Length > 3 && TryParseFiniteFloat(args[3], out float vz) ? vz : 0f;
                    EditorClone(player, new Vector3(dx, dy, dz));
                    return;
                }

                case "del":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    EditorDelete(player);
                    return;
                }

                case "editclear":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    ClearEditorSession(player.userID);
                    player.ChatMessage(Msg(player, "EditorCleared"));
                    return;
                }

                case "export":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    if (args.Length < 2)
                    {
                        player.ChatMessage(Msg(player, "EditorExportUsage"));
                        return;
                    }
                    string newId = args[1].Trim().ToLowerInvariant();
                    float radius = args.Length > 2 && TryParseFiniteFloat(args[2], out float r) ? Mathf.Clamp(r, 5f, 80f) : 30f;
                    string category = args.Length > 3 ? args[3].ToLowerInvariant() : "sky";
                    ExportPresetAroundPlayer(player, newId, radius, category);
                    return;
                }

                case "reload":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    LoadOrSeedPresets();
                    player.ChatMessage(Msg(player, "SitePresetsReloaded", _presets.Count));
                    return;
                }

                default:
                    SendHelp(player);
                    return;
            }
        }

        [ChatCommand("spawnsite")]
        private void CmdSpawnSite(BasePlayer player, string command, string[] args)
        {
            if (_dataLoadFailed) { player?.ChatMessage(Msg(player, "DataLoadFailed")); return; }
            if (!IsAdmin(player)) { player?.ChatMessage(Msg(player, "NoPermission")); return; }
            if (args == null || args.Length == 0 || !_presets.TryGetValue(args[0], out var preset))
            {
                player.ChatMessage(Msg(player, "PresetNotFound", args != null && args.Length > 0 ? args[0] : ""));
                return;
            }

            Vector3 origin = ComputeDefaultOriginForPreset(preset, player.transform.position);
            if (args.Length > 1)
            {
                if (!TryParseFiniteFloat(args[1], out float customY))
                {
                    player.ChatMessage(Msg(player, "InvalidNumber"));
                    return;
                }
                origin.y = customY;
            }
            float yaw = Mathf.Round(player.eyes.rotation.eulerAngles.y / 15f) * 15f;

            var inst = SpawnSite(preset, origin, yaw, player.userID, player.displayName);
            player.ChatMessage(Msg(player, "SiteSpawned", $"{PresetDisplayName(player, preset)} (#{inst.SiteId})", FormatPos(origin)));
        }

        [ChatCommand("killsite")]
        private void CmdKillSite(BasePlayer player, string command, string[] args)
        {
            if (_dataLoadFailed) { player?.ChatMessage(Msg(player, "DataLoadFailed")); return; }
            if (!IsAdmin(player)) { player?.ChatMessage(Msg(player, "NoPermission")); return; }

            SiteInstance target = null;
            if (args != null && args.Length > 0)
            {
                target = _db.Sites.FirstOrDefault(s => string.Equals(s.SiteId, args[0], StringComparison.OrdinalIgnoreCase));
            }
            else if (Physics.Raycast(player.eyes.HeadRay(), out RaycastHit hit, 120f))
            {
                var ent = hit.GetEntity();
                if (ent != null && ent.net != null && _entityToSiteId.TryGetValue(ent.net.ID.Value, out string siteId))
                    target = _db.Sites.FirstOrDefault(s => s.SiteId == siteId);
            }

            if (target == null)
            {
                // Fallback: nearest site within 35m
                target = _db.Sites
                    .Select(s => new { Site = s, Dist = Vector3.Distance(player.transform.position, new Vector3(s.Origin[0], s.Origin[1], s.Origin[2])) })
                    .Where(x => x.Dist <= 35f)
                    .OrderBy(x => x.Dist)
                    .FirstOrDefault()?.Site;
            }

            if (target == null)
            {
                player.ChatMessage(Msg(player, "NoSiteInSight"));
                return;
            }

            string label = $"{target.PresetId} (#{target.SiteId})";
            int n = KillSiteInstance(target);
            player.ChatMessage(Msg(player, "SiteKilled", label, n));
        }

        [ChatCommand("killallsites")]
        private void CmdKillAllSites(BasePlayer player, string command, string[] args)
        {
            if (_dataLoadFailed) { player?.ChatMessage(Msg(player, "DataLoadFailed")); return; }
            if (!IsAdmin(player)) { player?.ChatMessage(Msg(player, "NoPermission")); return; }
            int siteCount = _db.Sites.Count;
            int entCount = 0;
            foreach (var s in _db.Sites.ToArray())
                entCount += KillSiteInstance(s);
            player.ChatMessage(Msg(player, "AllSitesKilled", siteCount, entCount));
        }

        [ChatCommand("givesite")]
        private void CmdGiveSite(BasePlayer player, string command, string[] args)
        {
            if (!IsAdmin(player)) { player?.ChatMessage(Msg(player, "NoPermission")); return; }
            if (args == null || args.Length < 1)
            {
                player.ChatMessage(Msg(player, "GiveSiteUsage"));
                return;
            }
            if (!_presets.TryGetValue(args[0], out var preset))
            {
                player.ChatMessage(Msg(player, "PresetNotFound", args[0]));
                return;
            }
            BasePlayer target = args.Length >= 2 ? FindPlayer(args[1]) : player;
            if (target == null)
            {
                player.ChatMessage(Msg(player, "TargetNotFound"));
                return;
            }
            int amount = args.Length >= 3 && int.TryParse(args[2], out int a) ? Mathf.Clamp(a, 1, 20) : 1;
            if (GiveBeaconItem(target, preset, amount))
                player.ChatMessage(Msg(player, "BeaconGiven", target.displayName, amount, PresetDisplayName(player, preset)));
        }

        [ChatCommand("respawnsites")]
        private void CmdRespawnSites(BasePlayer player, string command, string[] args)
        {
            if (_dataLoadFailed) { player?.ChatMessage(Msg(player, "DataLoadFailed")); return; }
            if (!IsAdmin(player)) { player?.ChatMessage(Msg(player, "NoPermission")); return; }
            int n = AutoSpawnConfiguredSites();
            player.ChatMessage(Msg(player, "SitesRespawned", n));
        }

        // Console / RCON commands
        [ConsoleCommand("catbuildsites.give")]
        private void ConsoleGive(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAdmin(arg.Player())) return;
            string presetId = arg.GetString(0, "");
            string targetStr = arg.GetString(1, "");
            int amount = Mathf.Clamp(arg.GetInt(2, 1), 1, 20);
            if (!_presets.TryGetValue(presetId, out var preset)) { arg.ReplyWith($"Preset not found: {presetId}"); return; }
            var target = FindPlayer(targetStr);
            if (target == null) { arg.ReplyWith($"Player not found: {targetStr}"); return; }
            GiveBeaconItem(target, preset, amount);
            arg.ReplyWith($"Gave {amount}x {preset.Id} beacon to {target.displayName}.");
        }

        [ConsoleCommand("catbuildsites.spawn")]
        private void ConsoleSpawn(ConsoleSystem.Arg arg)
        {
            if (_dataLoadFailed) { arg.ReplyWith("CatBuildSites data load failed; writes are locked."); return; }
            if (arg.Player() != null && !IsAdmin(arg.Player())) return;
            string presetId = arg.GetString(0, "");
            if (!_presets.TryGetValue(presetId, out var preset)) { arg.ReplyWith($"Preset not found: {presetId}"); return; }
            float x = arg.GetFloat(1, 0f);
            float y = arg.GetFloat(2, 180f);
            float z = arg.GetFloat(3, 0f);
            float yaw = arg.GetFloat(4, 0f);
            if (!IsFiniteVector(new Vector3(x, y, z)) || float.IsNaN(yaw) || float.IsInfinity(yaw))
            {
                arg.ReplyWith("Invalid coordinates or yaw.");
                return;
            }
            ulong ownerId = arg.GetULong(5, 0UL);
            var inst = SpawnSite(preset, new Vector3(x, y, z), yaw, ownerId, ownerId == 0 ? "Server" : ownerId.ToString());
            arg.ReplyWith($"Spawned {preset.Id} (#{inst.SiteId}) at ({x:F1},{y:F1},{z:F1}) with {inst.Entities.Count} entities.");
        }

        [ConsoleCommand("catbuildsites.killall")]
        private void ConsoleKillAll(ConsoleSystem.Arg arg)
        {
            if (_dataLoadFailed) { arg.ReplyWith("CatBuildSites data load failed; writes are locked."); return; }
            if (arg.Player() != null && !IsAdmin(arg.Player())) return;
            int sc = _db.Sites.Count, ec = 0;
            foreach (var s in _db.Sites.ToArray()) ec += KillSiteInstance(s);
            arg.ReplyWith($"Removed {sc} sites ({ec} entities).");
        }

        [ConsoleCommand("catbuildsites.list")]
        private void ConsoleList(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAdmin(arg.Player())) return;
            var lines = new List<string> { $"Presets: {_presets.Count} | Active Sites: {_db.Sites.Count} | Tracked Entities: {_siteEntityIds.Count}" };
            foreach (var s in _db.Sites)
                lines.Add($"  #{s.SiteId} [{s.PresetId}] owner={s.OwnerName}({s.OwnerId}) @ ({s.Origin[0]:F1},{s.Origin[1]:F1},{s.Origin[2]:F1}) parts={s.Entities.Count}");
            arg.ReplyWith(string.Join("\n", lines));
        }

        #endregion

        #region Blueprint Exporter (Creator Tool)

        private void ExportPresetAroundPlayer(BasePlayer player, string presetId, float radius, string category)
        {
            Vector3 origin = player.transform.position;
            var found = Facepunch.Pool.Get<List<BaseEntity>>();
            var parts = new List<PresetPart>();
            try
            {
                Vis.Entities(origin, radius, found);
                foreach (var ent in found)
                {
                    if (ent == null || ent.IsDestroyed || ent is BasePlayer || ent is BaseNpc) continue;
                    // Capture admin rocks, helipads, balloons, windmills, lighthouses, lights, building blocks, static props
                    bool keep = ent is RepairableStructure || ent is HotAirBalloon || ent is ElectricWindmill ||
                                ent is SearchLight || ent is BuildingBlock ||
                                ent.PrefabName.Contains("/modding/admin/") || ent.PrefabName.Contains("/static/") ||
                                ent.PrefabName.Contains("sirenlight");
                    if (!keep) continue;

                    Vector3 relPos = ent.transform.position - origin;
                    Vector3 relRot = ent.transform.rotation.eulerAngles;
                    bool isPoweredLight = ent is SearchLight || ent.PrefabName.Contains("sirenlight");
                    parts.Add(new PresetPart
                    {
                        Prefab = ent.PrefabName,
                        Pos = new[] { R(relPos.x), R(relPos.y), R(relPos.z) },
                        Rot = new[] { R(relRot.x), R(relRot.y), R(relRot.z) },
                        Grade = ent is BuildingBlock bb ? (int)bb.grade : -1,
                        Skin = ent.skinID,
                        ForceRepaired = ent is RepairableStructure,
                        FreezeBalloon = ent is HotAirBalloon,
                        PoweredLight = isPoweredLight
                    });
                }
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref found);
            }

            if (parts.Count == 0)
            {
                player.ChatMessage(Msg(player, "ExportNoParts", radius));
                return;
            }

            var preset = new SitePreset
            {
                Id = presetId,
                DisplayName = presetId,
                Category = category,
                FootprintRadius = Mathf.Clamp(radius, 15f, 45f),
                BeaconSkinId = _config.BeaconSkinBase + (ulong)(_presets.Count + 100),
                Parts = parts
            };

            string file = Path.Combine(GetPresetsDir(), $"{presetId}.json");
            try
            {
                File.WriteAllText(file, JsonConvert.SerializeObject(preset, Formatting.Indented));
            }
            catch (Exception ex)
            {
                PrintError($"Failed to export preset {file}: {ex.Message}");
                player.ChatMessage(Msg(player, "ExportSaveFailed"));
                return;
            }
            _presets[presetId] = preset;
            player.ChatMessage(Msg(player, "ExportSaved", presetId, parts.Count));
        }

        private EditorSession GetOrCreateEditor(BasePlayer player)
        {
            if (!_editors.TryGetValue(player.userID, out var ed))
            {
                ed = new EditorSession { PlayerId = player.userID, Origin = player.transform.position };
                _editors[player.userID] = ed;
            }
            return ed;
        }

        private BaseEntity ResolveEditorTarget(BasePlayer player)
        {
            if (Physics.Raycast(player.eyes.HeadRay(), out RaycastHit hit, 80f))
            {
                var ent = hit.GetEntity();
                if (ent != null && !ent.IsDestroyed && !(ent is BasePlayer))
                    return ent;
            }
            if (_editors.TryGetValue(player.userID, out var ed) && ed.Selected != null && !ed.Selected.IsDestroyed)
                return ed.Selected;
            return null;
        }

        private void EditorAddPart(BasePlayer player, string prefabPath)
        {
            Vector3 pos = player.eyes.position + player.eyes.BodyForward() * 14f;
            if (Physics.Raycast(player.eyes.HeadRay(), out RaycastHit hit, 40f))
                pos = hit.point;
            var ent = GameManager.server.CreateEntity(prefabPath, pos, Quaternion.Euler(0f, Mathf.Round(player.eyes.rotation.eulerAngles.y / 15f) * 15f, 0f));
            if (ent == null) { player.ChatMessage(Msg(player, "EditorSpawnFailed")); return; }
            ent.enableSaving = false;
            ent.OwnerID = 0UL;
            ent.Spawn();
            bool powered = ent is SearchLight || prefabPath.Contains("sirenlight");
            StabilizeEntity(ent, forceRepaired: true, freezeBalloon: true, poweredLight: powered);
            var ed = GetOrCreateEditor(player);
            ed.Entities.Add(ent);
            ed.Selected = ent;
            player.ChatMessage(Msg(player, "EditorPartSpawned", ent.ShortPrefabName, FormatPos(pos)));
        }

        private void EditorPickTarget(BasePlayer player)
        {
            var target = ResolveEditorTarget(player);
            if (target == null) { player.ChatMessage(Msg(player, "EditorNoHit")); return; }
            var ed = GetOrCreateEditor(player);
            ed.Selected = target;
            player.ChatMessage(Msg(player, "EditorPicked", target.ShortPrefabName, FormatPos(target.transform.position), target.transform.rotation.eulerAngles));
        }

        private void EditorNudge(BasePlayer player, Vector3 delta)
        {
            var target = ResolveEditorTarget(player);
            if (target == null) { player.ChatMessage(Msg(player, "EditorNeedPick")); return; }
            target.transform.position += delta;
            target.SendNetworkUpdateImmediate();
            GetOrCreateEditor(player).Selected = target;
            player.ChatMessage(Msg(player, "EditorMoved", target.ShortPrefabName, FormatPos(target.transform.position)));
        }

        private void EditorSpin(BasePlayer player, Vector3 deltaEuler)
        {
            var target = ResolveEditorTarget(player);
            if (target == null) { player.ChatMessage(Msg(player, "EditorNeedPick")); return; }
            target.transform.rotation = Quaternion.Euler(target.transform.rotation.eulerAngles + deltaEuler);
            target.SendNetworkUpdateImmediate();
            GetOrCreateEditor(player).Selected = target;
            player.ChatMessage(Msg(player, "EditorRotated", target.ShortPrefabName, target.transform.rotation.eulerAngles));
        }

        private void EditorClone(BasePlayer player, Vector3 offset)
        {
            var target = ResolveEditorTarget(player);
            if (target == null) { player.ChatMessage(Msg(player, "EditorNeedPick")); return; }
            Vector3 pos = target.transform.position + (offset == Vector3.zero ? new Vector3(4f, 0f, 0f) : offset);
            var clone = GameManager.server.CreateEntity(target.PrefabName, pos, target.transform.rotation);
            if (clone == null) { player.ChatMessage(Msg(player, "EditorCloneFailed")); return; }
            clone.enableSaving = false;
            clone.OwnerID = 0UL;
            clone.skinID = target.skinID;
            if (clone is BuildingBlock bb && target is BuildingBlock srcBb)
            {
                bb.grounded = true;
                bb.Spawn();
                bb.ChangeGradeAndSkin(srcBb.grade, srcBb.skinID, false, true);
            }
            else
            {
                clone.Spawn();
            }
            bool powered = clone is SearchLight || clone.PrefabName.Contains("sirenlight");
            StabilizeEntity(clone, forceRepaired: true, freezeBalloon: true, poweredLight: powered);
            var ed = GetOrCreateEditor(player);
            ed.Entities.Add(clone);
            ed.Selected = clone;
            player.ChatMessage(Msg(player, "EditorCloned", clone.ShortPrefabName, FormatPos(pos)));
        }

        private void EditorDelete(BasePlayer player)
        {
            var target = ResolveEditorTarget(player);
            if (target == null) { player.ChatMessage(Msg(player, "EditorNoSelection")); return; }
            string name = target.ShortPrefabName;
            if (_editors.TryGetValue(player.userID, out var ed))
            {
                ed.Entities.Remove(target);
                if (ed.Selected == target) ed.Selected = null;
            }
            target.Kill();
            player.ChatMessage(Msg(player, "EditorDeleted", name));
        }

        private void ClearEditorSession(ulong uid)
        {
            if (!_editors.TryGetValue(uid, out var ed)) return;
            foreach (var e in ed.Entities)
                if (e != null && !e.IsDestroyed) e.Kill();
            _editors.Remove(uid);
        }

        #endregion

        #region Helpers

        private void SendHelp(BasePlayer player)
        {
            var sb = new List<string>
            {
                Msg(player, "HelpHeader"),
                Msg(player, "HelpList"),
                Msg(player, "HelpPreview"),
                Msg(player, "HelpAdjust"),
                Msg(player, "HelpConfirm"),
                Msg(player, "HelpReclaim")
            };
            if (_config.AllowSkyAccessCommand || IsAdmin(player))
                sb.Add(Msg(player, "HelpUp"));
            if (IsAdmin(player))
            {
                sb.Add(Msg(player, "HelpAdmin"));
                sb.Add(Msg(player, "HelpEditor"));
            }
            player.ChatMessage(string.Join("\n", sb));
        }

        private static bool TryParseFiniteFloat(string input, out float value)
        {
            if (float.TryParse(input, out value) && !float.IsNaN(value) && !float.IsInfinity(value))
                return true;
            value = 0f;
            return false;
        }

        private static bool IsFiniteVector(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsInfinity(v.x)
                && !float.IsNaN(v.y) && !float.IsInfinity(v.y)
                && !float.IsNaN(v.z) && !float.IsInfinity(v.z);
        }

        private static BasePlayer FindPlayer(string query)
        {
            if (string.IsNullOrEmpty(query)) return null;
            if (ulong.TryParse(query, out ulong id))
                return BasePlayer.FindByID(id);
            string low = query.ToLowerInvariant();
            return BasePlayer.activePlayerList.FirstOrDefault(p => p.displayName.ToLowerInvariant().Contains(low));
        }

        private static string FormatPos(Vector3 p) => $"({p.x:F0}, {p.y:F0}, {p.z:F0})";
        private static float R(float v) => (float)Math.Round(v, 2);

        #endregion
    }
}
