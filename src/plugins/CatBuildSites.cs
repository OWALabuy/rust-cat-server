using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Plugins;
using UnityEngine;

namespace Carbon.Plugins
{
    [Info("CatBuildSites", "CatServer", "1.0.0")]
    [Description("Dynamic, reclaimable custom building sites (floating islands, airships, rock bunkers, sea platforms) with in-game preview and blueprint export.")]
    public class CatBuildSites : CarbonPlugin
    {
        private const string PermAdmin = "catbuildsites.admin";
        private const string PermUse = "catbuildsites.use";

        private const BaseEntity.Flags BalloonHalfInflated = (BaseEntity.Flags)128;
        private const BaseEntity.Flags BalloonFullInflated = (BaseEntity.Flags)256;

        private const string PrefabHelipad = "assets/prefabs/npc/bandit/airwolf_helipad.repairable.prefab";
        private const string PrefabRockA = "assets/bundled/prefabs/modding/admin/admin_rock_formation_a.prefab";
        private const string PrefabBalloon = "assets/prefabs/deployable/hot air balloon/hotairballoon.prefab";

        private PluginConfig _config;
        private SiteDatabase _db;
        private readonly Dictionary<string, SitePreset> _presets = new Dictionary<string, SitePreset>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<ulong> _siteEntityIds = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> _entityToSiteId = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, PreviewSession> _previews = new Dictionary<ulong, PreviewSession>();
        private readonly Dictionary<ulong, EditorSession> _editors = new Dictionary<ulong, EditorSession>();
        private readonly List<Vector3> _monumentPositions = new List<Vector3>();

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
            public float DefaultSkyHeightAboveGround = 140f;

            [JsonProperty("MinSkyAltitude")]
            public float MinSkyAltitude = 160f;

            [JsonProperty("MaxSkyAltitude")]
            public float MaxSkyAltitude = 300f;

            [JsonProperty("SeaSurfaceOffset")]
            public float SeaSurfaceOffset = 2.5f;

            [JsonProperty("MinDistanceFromMonuments")]
            public float MinDistanceFromMonuments = 120f;

            [JsonProperty("MinDistanceFromOtherSites")]
            public float MinDistanceFromOtherSites = 90f;

            [JsonProperty("MinDistanceFromPlayerBuildings")]
            public float MinDistanceFromPlayerBuildings = 60f;

            [JsonProperty("AllowPlayerReclaimWhenEmpty")]
            public bool AllowPlayerReclaimWhenEmpty = true;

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
            public List<BaseEntity> Entities = new List<BaseEntity>();
        }

        private readonly Dictionary<ulong, float> _skyAccessCooldowns = new Dictionary<ulong, float>();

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
            try
            {
                _config = Config.ReadObject<PluginConfig>();
                if (_config == null) LoadDefaultConfig();
            }
            catch
            {
                PrintWarning("Config invalid, regenerating default CatBuildSites.json.");
                LoadDefaultConfig();
            }
            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(_config, true);

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["NoPermission"] = "<color=#ff6b6b>[场地]</color> 你没有权限使用此命令。",
                ["PresetNotFound"] = "<color=#ff6b6b>[场地]</color> 未找到预设 <color=#ffd166>{0}</color>。输入 <color=#7bf1a8>/site list</color> 查看可用列表。",
                ["MaxSitesReached"] = "<color=#ff6b6b>[场地]</color> 你已达到个人场地数量上限（{0} 座）。如需更换，请先用 <color=#ffd166>/site reclaim</color> 回收空场地。",
                ["NoBeaconItem"] = "<color=#ff6b6b>[场地]</color> 背包里没有 <color=#ffd166>{0}</color> 场地信标。",
                ["PreviewStarted"] = "<color=#7bf1a8>[场地预览]</color> <color=#ffd166>{0}</color> | 坐标 {1} | 朝向 {2:F0}°\n微调: <color=#90e0ef>/site rot <角度></color> / <color=#90e0ef>/site height <±米></color> / <color=#90e0ef>/site move</color>\n确认落地: <color=#7bf1a8>/site confirm</color> | 取消: <color=#ff6b6b>/site cancel</color>",
                ["PreviewInvalid"] = "<color=#ff6b6b>[位置不可用]</color> {0}",
                ["PreviewNone"] = "<color=#ffd166>[场地]</color> 当前没有进行中的预览。手持场地信标扔出或输入 <color=#7bf1a8>/site preview <预设名></color> 开始。",
                ["PreviewCancelled"] = "<color=#ffd166>[场地]</color> 已取消本次预览。",
                ["SiteSpawned"] = "<color=#7bf1a8>[场地落地]</color> <color=#ffd166>{0}</color> 已生成在 {1}！现在可以直接掏出建造图纸自由建家啦。",
                ["SiteReclaimed"] = "<color=#7bf1a8>[场地回收]</color> 已回收你的场地 <color=#ffd166>{0}</color>，信标已退回背包。",
                ["ReclaimNotEmpty"] = "<color=#ff6b6b>[无法回收]</color> 场地范围内已有建筑或部署物（共 {0} 个），请先拆除后再回收。",
                ["ReclaimDisabled"] = "<color=#ff6b6b>[场地]</color> 当前服务器未开启玩家自助回收。",
                ["ReclaimNoSite"] = "<color=#ffd166>[场地]</color> 未找到你拥有的可回收场地（请站在场地附近或直接输入命令回收你唯一的场地）。",
                ["SiteKilled"] = "<color=#7bf1a8>[场地]</color> 已彻底清理场地 <color=#ffd166>{0}</color>（移除 {1} 个实体）。",
                ["AllSitesKilled"] = "<color=#7bf1a8>[场地]</color> 已清空全部 {0} 座场地（移除 {1} 个实体）。",
                ["BeaconGiven"] = "<color=#7bf1a8>[场地]</color> 已向 <color=#ffd166>{0}</color> 发放 {1} 个 <color=#90e0ef>{2}</color> 信标。",
                ["BeaconReceived"] = "<color=#7bf1a8>[场地信标]</color> 你获得了 <color=#ffd166>{0}</color> 信标！扔出或输入 <color=#90e0ef>/site preview {1}</color> 即可预览并召唤场地。",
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
                ["ErrSkyHeight"] = "空中高度必须在 {0:F0}m ~ {1:F0}m 之间。"
            }, this, "zh-CN");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["NoPermission"] = "<color=#ff6b6b>[BuildSites]</color> You don't have permission for this command.",
                ["PresetNotFound"] = "<color=#ff6b6b>[BuildSites]</color> Preset <color=#ffd166>{0}</color> not found. Use <color=#7bf1a8>/site list</color>.",
                ["MaxSitesReached"] = "<color=#ff6b6b>[BuildSites]</color> You reached the personal limit ({0} site(s)). Reclaim an empty site with <color=#ffd166>/site reclaim</color> first.",
                ["NoBeaconItem"] = "<color=#ff6b6b>[BuildSites]</color> You do not have a <color=#ffd166>{0}</color> site beacon in your inventory.",
                ["PreviewStarted"] = "<color=#7bf1a8>[Site Preview]</color> <color=#ffd166>{0}</color> | Pos {1} | Yaw {2:F0}°\nAdjust: <color=#90e0ef>/site rot <deg></color> / <color=#90e0ef>/site height <±m></color> / <color=#90e0ef>/site move</color>\nConfirm: <color=#7bf1a8>/site confirm</color> | Cancel: <color=#ff6b6b>/site cancel</color>",
                ["PreviewInvalid"] = "<color=#ff6b6b>[Invalid Spot]</color> {0}",
                ["PreviewNone"] = "<color=#ffd166>[BuildSites]</color> No active preview. Throw a site beacon or run <color=#7bf1a8>/site preview <preset></color>.",
                ["PreviewCancelled"] = "<color=#ffd166>[BuildSites]</color> Preview cancelled.",
                ["SiteSpawned"] = "<color=#7bf1a8>[BuildSites]</color> <color=#ffd166>{0}</color> spawned at {1}! Pull out your Building Plan and build freely.",
                ["SiteReclaimed"] = "<color=#7bf1a8>[BuildSites]</color> Reclaimed <color=#ffd166>{0}</color> and returned the beacon to your inventory.",
                ["ReclaimNotEmpty"] = "<color=#ff6b6b>[BuildSites]</color> Cannot reclaim: {0} player building/deployable object(s) still exist on this site.",
                ["ReclaimDisabled"] = "<color=#ff6b6b>[BuildSites]</color> Player self-reclaim is disabled on this server.",
                ["ReclaimNoSite"] = "<color=#ffd166>[BuildSites]</color> No owned site found to reclaim.",
                ["SiteKilled"] = "<color=#7bf1a8>[BuildSites]</color> Removed site <color=#ffd166>{0}</color> ({1} entities).",
                ["AllSitesKilled"] = "<color=#7bf1a8>[BuildSites]</color> Removed all {0} sites ({1} entities).",
                ["BeaconGiven"] = "<color=#7bf1a8>[BuildSites]</color> Gave {1}x <color=#90e0ef>{2}</color> beacon to <color=#ffd166>{0}</color>.",
                ["BeaconReceived"] = "<color=#7bf1a8>[Site Beacon]</color> Received <color=#ffd166>{0}</color> beacon! Throw it or use <color=#90e0ef>/site preview {1}</color> to preview and place.",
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
                ["ErrSkyHeight"] = "Sky altitude must be between {0:F0}m and {1:F0}m."
            }, this, "en");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string raw = lang.GetMessage(key, this, player != null ? player.UserIDString : null);
            return args != null && args.Length > 0 ? string.Format(raw, args) : raw;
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

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            CancelPreview(player.userID);
            ClearEditorSession(player.userID);
        }

        private void Unload()
        {
            _saveTimer?.Destroy();
            _saveTimer = null;

            foreach (var kv in _previews.Values.ToArray())
                kv.DrawTimer?.Destroy();
            _previews.Clear();

            foreach (var uid in _editors.Keys.ToArray())
                ClearEditorSession(uid);
            _editors.Clear();

            if (_dataDirty) SaveDatabase();
            _siteEntityIds.Clear();
            _entityToSiteId.Clear();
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

        private void OnExplosiveThrown(BasePlayer player, BaseEntity entity, ThrownWeapon item)
        {
            if (_dataLoadFailed || player == null || item == null) return;
            var active = item.GetItem();
            if (active == null || active.skin == 0) return;

            var preset = FindPresetBySkin(active.skin);
            if (preset == null) return;

            // Cancel the thrown flare entity cleanly and refund the beacon item so the player can preview first
            if (entity != null && !entity.IsDestroyed)
                entity.Kill();

            GiveBeaconItem(player, preset, 1, silent: true);
            StartPreviewForPlayer(player, preset, requiresBeacon: true);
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
            string dir = GetPresetsDir();
            var files = Directory.GetFiles(dir, "*.json");
            if (files.Length == 0)
            {
                foreach (var preset in BuildDefaultPresets())
                {
                    string file = Path.Combine(dir, $"{preset.Id}.json");
                    File.WriteAllText(file, JsonConvert.SerializeObject(preset, Formatting.Indented));
                }
                files = Directory.GetFiles(dir, "*.json");
            }

            foreach (var file in files)
            {
                try
                {
                    var preset = JsonConvert.DeserializeObject<SitePreset>(File.ReadAllText(file));
                    if (preset == null || string.IsNullOrEmpty(preset.Id) || !preset.Enabled) continue;
                    if (preset.BeaconSkinId == 0)
                        preset.BeaconSkinId = _config.BeaconSkinBase + (ulong)(_presets.Count + 1);
                    _presets[preset.Id] = preset;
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

            // 1. sky_rock_island: 2x2 intact helipads (35m x 40m = 11x13 foundations) + 5 inverted sealed rock belly
            var skyIsland = new SitePreset
            {
                Id = "sky_rock_island",
                DisplayName = "巨型浮空岩台空岛 (35×40m)",
                Category = "sky",
                FootprintRadius = 26f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 1
            };
            // 2x2 flush intact helipad deck (TopY = -0.24, zero gap)
            skyIsland.Parts.Add(MakePart(PrefabHelipad, -8.60f, 0f, -9.85f, 0f, 0f, 0f));
            skyIsland.Parts.Add(MakePart(PrefabHelipad, 8.60f, 0f, -9.85f, 0f, 0f, 0f));
            skyIsland.Parts.Add(MakePart(PrefabHelipad, -8.60f, 0f, 9.85f, 0f, 0f, 0f));
            skyIsland.Parts.Add(MakePart(PrefabHelipad, 8.60f, 0f, 9.85f, 0f, 0f, 0f));
            // 5 inverted closed rock formations sealing 100% of underside safely below deck (-0.81 < -0.24)
            skyIsland.Parts.Add(MakePart(PrefabRockA, -8.5f, -2.6f, -9.5f, 180f, 0f, 0f));
            skyIsland.Parts.Add(MakePart(PrefabRockA, 8.5f, -2.6f, -9.5f, 180f, 90f, 0f));
            skyIsland.Parts.Add(MakePart(PrefabRockA, -8.5f, -2.6f, 9.5f, 180f, 270f, 0f));
            skyIsland.Parts.Add(MakePart(PrefabRockA, 8.5f, -2.6f, 9.5f, 180f, 180f, 0f));
            skyIsland.Parts.Add(MakePart(PrefabRockA, 0f, -5.0f, 0f, 180f, 45f, 0f));
            list.Add(skyIsland);

            // 2. sky_airship: 2x1 intact helipads (35m x 20m = 11x6 foundations) + 3 frozen balloons
            var airship = new SitePreset
            {
                Id = "sky_airship",
                DisplayName = "天空航母飞艇 (35×20m)",
                Category = "sky",
                FootprintRadius = 24f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 2
            };
            // Top razor-flat build deck (2 intact helipads side-by-side along X)
            airship.Parts.Add(MakePart(PrefabHelipad, -8.60f, 0f, 0f, 0f, 0f, 0f));
            airship.Parts.Add(MakePart(PrefabHelipad, 8.60f, 0f, 0f, 0f, 0f, 0f));
            // Triple giant frozen inflated balloons hovering at Y=+13.5 (4+ stories clear build headroom!)
            airship.Parts.Add(MakePart(PrefabBalloon, -11.0f, 13.5f, 0f, 0f, 0f, 0f));
            airship.Parts.Add(MakePart(PrefabBalloon, 0.0f, 13.5f, 0f, 0f, 90f, 0f));
            airship.Parts.Add(MakePart(PrefabBalloon, 11.0f, 13.5f, 0f, 0f, 180f, 0f));
            list.Add(airship);

            // 3. ground_rock_bunker: 2x1 intact helipads (35m x 20m) + natural rock cavern shell (3 sides + high arch roof, zero scientists!)
            var bunker = new SitePreset
            {
                Id = "ground_rock_bunker",
                DisplayName = "巨岩掩体地堡 (35×20m)",
                Category = "ground",
                FootprintRadius = 26f,
                DefaultAltitudeOffset = 0.6f,
                BeaconSkinId = _config.BeaconSkinBase + 3
            };
            // Flat buildable cavern floor
            bunker.Parts.Add(MakePart(PrefabHelipad, -8.60f, 0f, 0f, 0f, 0f, 0f));
            bunker.Parts.Add(MakePart(PrefabHelipad, 8.60f, 0f, 0f, 0f, 0f, 0f));
            // Left, Right & Back massive rock cavern walls (kept cleanly outside 30m x 17m clear interior)
            bunker.Parts.Add(MakePart(PrefabRockA, -25.0f, -2.0f, 1.0f, 0f, 90f, 0f));
            bunker.Parts.Add(MakePart(PrefabRockA, 25.0f, -2.0f, 1.0f, 0f, 270f, 0f));
            bunker.Parts.Add(MakePart(PrefabRockA, -9.5f, -2.0f, 20.5f, 0f, 0f, 0f));
            bunker.Parts.Add(MakePart(PrefabRockA, 9.5f, -2.0f, 20.5f, 0f, 180f, 0f));
            // High arched rock cavern ceiling (bottom at ~Y=+9.0m -> 3 full stories clear indoor height!)
            bunker.Parts.Add(MakePart(PrefabRockA, -9.0f, 11.0f, 3.0f, 0f, 30f, 0f));
            bunker.Parts.Add(MakePart(PrefabRockA, 9.0f, 11.0f, 3.0f, 0f, 210f, 0f));
            list.Add(bunker);

            // 4. sea_island: 2x2 intact helipads (35m x 40m = 11x13 foundations) raised above ocean + 4 reef rock bases
            var sea = new SitePreset
            {
                Id = "sea_island",
                DisplayName = "海上超级浮岛 (35×40m)",
                Category = "sea",
                FootprintRadius = 26f,
                DefaultAltitudeOffset = 0f,
                BeaconSkinId = _config.BeaconSkinBase + 4
            };
            sea.Parts.Add(MakePart(PrefabHelipad, -8.60f, 0f, -9.85f, 0f, 0f, 0f));
            sea.Parts.Add(MakePart(PrefabHelipad, 8.60f, 0f, -9.85f, 0f, 0f, 0f));
            sea.Parts.Add(MakePart(PrefabHelipad, -8.60f, 0f, 9.85f, 0f, 0f, 0f));
            sea.Parts.Add(MakePart(PrefabHelipad, 8.60f, 0f, 9.85f, 0f, 0f, 0f));
            sea.Parts.Add(MakePart(PrefabRockA, -8.5f, -2.6f, -9.5f, 180f, 0f, 0f));
            sea.Parts.Add(MakePart(PrefabRockA, 8.5f, -2.6f, -9.5f, 180f, 90f, 0f));
            sea.Parts.Add(MakePart(PrefabRockA, -8.5f, -2.6f, 9.5f, 180f, 270f, 0f));
            sea.Parts.Add(MakePart(PrefabRockA, 8.5f, -2.6f, 9.5f, 180f, 180f, 0f));
            list.Add(sea);

            return list;
        }

        private static PresetPart MakePart(string prefab, float x, float y, float z, float rx, float ry, float rz)
        {
            return new PresetPart
            {
                Prefab = prefab,
                Pos = new[] { x, y, z },
                Rot = new[] { rx, ry, rz },
                Grade = -1,
                Skin = 0,
                ForceRepaired = true,
                FreezeBalloon = true
            };
        }

        private SitePreset FindPresetBySkin(ulong skinId)
        {
            if (skinId == 0) return null;
            foreach (var p in _presets.Values)
            {
                if (p.BeaconSkinId == skinId) return p;
            }
            return null;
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

                    StabilizeEntity(ent, rec.ForceRepaired, rec.FreezeBalloon);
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

        private static void StabilizeEntity(BaseEntity ent, bool forceRepaired, bool freezeBalloon)
        {
            if (ent == null || ent.IsDestroyed) return;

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

        private bool ValidateSitePlacement(BasePlayer player, SitePreset preset, Vector3 origin, bool isAdmin, out string errorMsg)
        {
            errorMsg = null;

            float terrainY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(origin) : 0f;
            float waterY = TerrainMeta.WaterMap != null ? TerrainMeta.WaterMap.GetHeight(origin) : 0f;
            bool isOverWater = waterY > terrainY + 1.5f;

            string cat = (preset.Category ?? "ground").ToLowerInvariant();
            if (cat == "sky")
            {
                if (origin.y < _config.MinSkyAltitude || origin.y > _config.MaxSkyAltitude)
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
            }
            else
            {
                if (isOverWater && !isAdmin)
                {
                    errorMsg = Msg(player, "ErrNeedLand");
                    return false;
                }
            }

            if (isAdmin) return true;

            // Check monuments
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

            // Check other build sites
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

            // Check existing player buildings / TCs
            if (_config.MinDistanceFromPlayerBuildings > 0f)
            {
                var hits = Facepunch.Pool.Get<List<BaseEntity>>();
                try
                {
                    Vis.Entities(origin, _config.MinDistanceFromPlayerBuildings, hits, LayerMask.GetMask("Construction", "Deployed"));
                    foreach (var h in hits)
                    {
                        if (h == null || h.IsDestroyed || h.net == null) continue;
                        if (_siteEntityIds.Contains(h.net.ID.Value)) continue;
                        if (h is BuildingBlock || h is BuildingPrivlidge)
                        {
                            errorMsg = Msg(player, "ErrBuilding", _config.MinDistanceFromPlayerBuildings);
                            return false;
                        }
                    }
                }
                finally
                {
                    Facepunch.Pool.FreeUnmanaged(ref hits);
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
                ent.OwnerID = ownerId;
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

                StabilizeEntity(ent, part.ForceRepaired, part.FreezeBalloon);

                ulong netId = ent.net.ID.Value;
                _siteEntityIds.Add(netId);
                _entityToSiteId[netId] = instance.SiteId;
                instance.Entities.Add(new TrackedEntityRecord
                {
                    NetId = netId,
                    Prefab = ent.PrefabName,
                    ForceRepaired = part.ForceRepaired,
                    FreezeBalloon = part.FreezeBalloon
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
            float waterY = TerrainMeta.WaterMap != null ? TerrainMeta.WaterMap.GetHeight(referencePos) : 0f;
            string cat = (preset.Category ?? "ground").ToLowerInvariant();

            if (cat == "sky")
            {
                float y = Mathf.Clamp(Mathf.Max(terrainY + _config.DefaultSkyHeightAboveGround, _config.MinSkyAltitude), _config.MinSkyAltitude, _config.MaxSkyAltitude);
                return new Vector3(referencePos.x, y, referencePos.z);
            }
            if (cat == "sea")
            {
                return new Vector3(referencePos.x, waterY + _config.SeaSurfaceOffset + preset.DefaultAltitudeOffset, referencePos.z);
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
                player.ChatMessage(Msg(player, "NoBeaconItem", preset.DisplayName));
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

            player.ChatMessage(Msg(player, "PreviewStarted", preset.DisplayName, FormatPos(origin), yaw));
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
                    $"{preset.DisplayName}\nYaw:{session.Yaw:F0}° Y:{session.Origin.y:F1}m [{(valid ? "OK" : "BLOCKED")}]");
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

        private Item FindBeaconItem(BasePlayer player, ulong skinId)
        {
            if (player?.inventory == null) return null;
            foreach (var container in new[] { player.inventory.containerBelt, player.inventory.containerMain })
            {
                if (container == null) continue;
                foreach (var it in container.itemList)
                {
                    if (it != null && it.info.shortname == _config.BeaconItemShortname && it.skin == skinId)
                        return it;
                }
            }
            return null;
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
            var def = ItemManager.FindItemDefinition(_config.BeaconItemShortname);
            if (def == null)
            {
                PrintError($"Invalid BeaconItemShortname: {_config.BeaconItemShortname}");
                return false;
            }
            var item = ItemManager.Create(def, amount, preset.BeaconSkinId);
            if (item == null) return false;
            item.name = $"[场地信标] {preset.DisplayName}";
            if (!player.inventory.GiveItem(item))
                item.Drop(player.GetDropPosition(), player.GetDropVelocity());
            if (!silent)
                player.ChatMessage(Msg(player, "BeaconReceived", preset.DisplayName, preset.Id));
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
            if (_dataLoadFailed)
            {
                player.ChatMessage("<color=#ff6b6b>[场地]</color> 存档读取失败，插件已暂停以保护原存档，请联系管理员检查日志。");
                return;
            }
            if (args == null || args.Length == 0)
            {
                SendHelp(player);
                return;
            }

            string sub = args[0].ToLowerInvariant();
            switch (sub)
            {
                case "list":
                {
                    var lines = new List<string> { "<color=#7bf1a8>=== 可用自定义场地预设 ===</color>" };
                    foreach (var p in _presets.Values)
                        lines.Add($"• <color=#ffd166>{p.Id}</color> — {p.DisplayName} [{p.Category}] ({p.Parts.Count} 部件)");
                    lines.Add("用法: <color=#90e0ef>/site preview <预设名></color> 或直接扔出场地信标。");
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
                    float delta = args.Length > 1 && float.TryParse(args[1], out float d) ? d : 45f;
                    s.Yaw = (s.Yaw + delta) % 360f;
                    if (s.Yaw < 0f) s.Yaw += 360f;
                    s.ExpireTime = Time.realtimeSinceStartup + _config.PreviewDurationSeconds;
                    if (_presets.TryGetValue(s.PresetId, out var pr))
                    {
                        DrawPreviewVisual(player, s, pr);
                        player.ChatMessage($"<color=#7bf1a8>[预览]</color> 朝向已调整为 <color=#ffd166>{s.Yaw:F0}°</color>。确认请输 <color=#7bf1a8>/site confirm</color>。");
                    }
                    return;
                }

                case "height":
                {
                    if (!_previews.TryGetValue(player.userID, out var s)) { player.ChatMessage(Msg(player, "PreviewNone")); return; }
                    float delta = args.Length > 1 && float.TryParse(args[1], out float d) ? d : 5f;
                    s.Origin.y += delta;
                    s.ExpireTime = Time.realtimeSinceStartup + _config.PreviewDurationSeconds;
                    if (_presets.TryGetValue(s.PresetId, out var pr))
                    {
                        DrawPreviewVisual(player, s, pr);
                        player.ChatMessage($"<color=#7bf1a8>[预览]</color> 高度已调整为 <color=#ffd166>Y={s.Origin.y:F1}m</color>。");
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
                        player.ChatMessage($"<color=#7bf1a8>[预览]</color> 落点已移至 {FormatPos(s.Origin)}。");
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
                    if (!_previews.TryGetValue(player.userID, out var s)) { player.ChatMessage(Msg(player, "PreviewNone")); return; }
                    if (!_presets.TryGetValue(s.PresetId, out var pr)) { CancelPreview(player.userID); return; }

                    bool isAdmin = IsAdmin(player);
                    if (!ValidateSitePlacement(player, pr, s.Origin, isAdmin, out string err))
                    {
                        player.ChatMessage(Msg(player, "PreviewInvalid", err));
                        return;
                    }

                    if (s.RequiresBeacon && !ConsumeBeaconItem(player, s.BeaconSkinId))
                    {
                        player.ChatMessage(Msg(player, "NoBeaconItem", pr.DisplayName));
                        CancelPreview(player.userID);
                        return;
                    }

                    var origin = s.Origin;
                    var yaw = s.Yaw;
                    CancelPreview(player.userID);

                    SpawnSite(pr, origin, yaw, player.userID, player.displayName);
                    player.ChatMessage(Msg(player, "SiteSpawned", pr.DisplayName, FormatPos(origin)));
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
                        player.ChatMessage(Msg(player, "SiteReclaimed", pr.DisplayName));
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
                    player.ChatMessage(Msg(player, "SkyAccessDone", skySite.PresetId));
                    return;
                }

                case "export":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    if (args.Length < 2)
                    {
                        player.ChatMessage("<color=#ffd166>用法:</color> /site export <预设ID> [radius=30] [sky|sea|ground]");
                        return;
                    }
                    string newId = args[1].Trim().ToLowerInvariant();
                    float radius = args.Length > 2 && float.TryParse(args[2], out float r) ? Mathf.Clamp(r, 5f, 80f) : 30f;
                    string category = args.Length > 3 ? args[3].ToLowerInvariant() : "sky";
                    ExportPresetAroundPlayer(player, newId, radius, category);
                    return;
                }

                case "reload":
                {
                    if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
                    LoadOrSeedPresets();
                    player.ChatMessage($"<color=#7bf1a8>[场地]</color> 已重新加载 {_presets.Count} 套预设。");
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
            if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
            if (args == null || args.Length == 0 || !_presets.TryGetValue(args[0], out var preset))
            {
                player.ChatMessage(Msg(player, "PresetNotFound", args != null && args.Length > 0 ? args[0] : ""));
                return;
            }

            Vector3 origin = ComputeDefaultOriginForPreset(preset, player.transform.position);
            if (args.Length > 1 && float.TryParse(args[1], out float customY))
                origin.y = customY;
            float yaw = Mathf.Round(player.eyes.rotation.eulerAngles.y / 15f) * 15f;

            var inst = SpawnSite(preset, origin, yaw, player.userID, player.displayName);
            player.ChatMessage(Msg(player, "SiteSpawned", $"{preset.DisplayName} (#{inst.SiteId})", FormatPos(origin)));
        }

        [ChatCommand("killsite")]
        private void CmdKillSite(BasePlayer player, string command, string[] args)
        {
            if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }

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
            if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
            int siteCount = _db.Sites.Count;
            int entCount = 0;
            foreach (var s in _db.Sites.ToArray())
                entCount += KillSiteInstance(s);
            player.ChatMessage(Msg(player, "AllSitesKilled", siteCount, entCount));
        }

        [ChatCommand("givesite")]
        private void CmdGiveSite(BasePlayer player, string command, string[] args)
        {
            if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
            if (args == null || args.Length < 1)
            {
                player.ChatMessage("<color=#ffd166>用法:</color> /givesite <预设名> [玩家名/SteamID] [数量]");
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
                player.ChatMessage("<color=#ff6b6b>[场地]</color> 未找到目标玩家。");
                return;
            }
            int amount = args.Length >= 3 && int.TryParse(args[2], out int a) ? Mathf.Clamp(a, 1, 20) : 1;
            if (GiveBeaconItem(target, preset, amount))
                player.ChatMessage(Msg(player, "BeaconGiven", target.displayName, amount, preset.DisplayName));
        }

        [ChatCommand("respawnsites")]
        private void CmdRespawnSites(BasePlayer player, string command, string[] args)
        {
            if (!IsAdmin(player)) { player.ChatMessage(Msg(player, "NoPermission")); return; }
            int n = AutoSpawnConfiguredSites();
            player.ChatMessage($"<color=#7bf1a8>[场地]</color> 自动刷新完成，新增 {n} 座场地（按配置 AutoSpawnCounts）。");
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
            if (arg.Player() != null && !IsAdmin(arg.Player())) return;
            string presetId = arg.GetString(0, "");
            if (!_presets.TryGetValue(presetId, out var preset)) { arg.ReplyWith($"Preset not found: {presetId}"); return; }
            float x = arg.GetFloat(1, 0f);
            float y = arg.GetFloat(2, 180f);
            float z = arg.GetFloat(3, 0f);
            float yaw = arg.GetFloat(4, 0f);
            ulong ownerId = arg.GetULong(5, 0UL);
            var inst = SpawnSite(preset, new Vector3(x, y, z), yaw, ownerId, ownerId == 0 ? "Server" : ownerId.ToString());
            arg.ReplyWith($"Spawned {preset.Id} (#{inst.SiteId}) at ({x:F1},{y:F1},{z:F1}) with {inst.Entities.Count} entities.");
        }

        [ConsoleCommand("catbuildsites.killall")]
        private void ConsoleKillAll(ConsoleSystem.Arg arg)
        {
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
                    // Capture admin rocks, helipads, balloons, building blocks, static props
                    bool keep = ent is RepairableStructure || ent is HotAirBalloon || ent is BuildingBlock ||
                                ent.PrefabName.Contains("/modding/admin/") || ent.PrefabName.Contains("/static/");
                    if (!keep) continue;

                    Vector3 relPos = ent.transform.position - origin;
                    Vector3 relRot = ent.transform.rotation.eulerAngles;
                    parts.Add(new PresetPart
                    {
                        Prefab = ent.PrefabName,
                        Pos = new[] { R(relPos.x), R(relPos.y), R(relPos.z) },
                        Rot = new[] { R(relRot.x), R(relRot.y), R(relRot.z) },
                        Grade = ent is BuildingBlock bb ? (int)bb.grade : -1,
                        Skin = ent.skinID,
                        ForceRepaired = ent is RepairableStructure,
                        FreezeBalloon = ent is HotAirBalloon
                    });
                }
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref found);
            }

            if (parts.Count == 0)
            {
                player.ChatMessage($"<color=#ff6b6b>[蓝图导出]</color> 半径 {radius:F0}m 内未检测到可导出的场地零件。");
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
            File.WriteAllText(file, JsonConvert.SerializeObject(preset, Formatting.Indented));
            _presets[presetId] = preset;
            player.ChatMessage($"<color=#7bf1a8>[蓝图导出]</color> 已保存预设 <color=#ffd166>{presetId}</color>（共 {parts.Count} 个零件）-> <color=#90e0ef>{presetId}.json</color>！");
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
                "<color=#7bf1a8>=== CatBuildSites 自定义场地 ===</color>",
                "• <color=#ffd166>/site list</color> — 查看所有可用场地预设",
                "• <color=#ffd166>/site preview <预设名></color> — 预览落点与朝向（或直接扔出信标）",
                "• <color=#ffd166>/site rot <角度></color> / <color=#ffd166>/site height <±米></color> / <color=#ffd166>/site move</color> — 微调预览",
                "• <color=#ffd166>/site confirm</color> / <color=#ffd166>/site cancel</color> — 确认落地 / 取消预览",
                "• <color=#ffd166>/site reclaim</color> — 空场地一键收回并退还信标"
            };
            if (_config.AllowSkyAccessCommand || IsAdmin(player))
                sb.Add("• <color=#ffd166>/site up</color> — 快捷传送到你的空中场地");
            if (IsAdmin(player))
            {
                sb.Add("<color=#90e0ef>[管理员]</color> /spawnsite <预设> | /killsite | /killallsites | /givesite <预设> [玩家] | /site export <新预设名>");
            }
            player.ChatMessage(string.Join("\n", sb));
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
