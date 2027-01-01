using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("PlantLink", "OWALabuy", "2.0.0")]
    [Description("Zero-Harmony same-floor planter linking for harvesting, cloning, clearing, and planting.")]
    public sealed class PlantLink : RustPlugin
    {
        private const string HudPanel = "PlantLink.Hud";
        private const string HudCloseCmd = "plantlink.hudclose";

        private static readonly MethodInfo TakeClonesMethod =
            typeof(GrowableEntity).GetMethod(
                "TakeClones",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                new[] { typeof(BasePlayer) },
                null);

        #region Config

        private sealed class PluginConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Floor height tolerance (meters)")]
            public float FloorHeightTolerance = 0.75f;

            [JsonProperty("Max link radius from triggered planter (meters)")]
            public float MaxRadiusMeters = 45.0f;

            [JsonProperty("Max linked planters per batch")]
            public int MaxLinkedPlanters = 512;

            [JsonProperty("Actions per player per tick")]
            public int ActionsPerPlayerPerTick = 12;

            [JsonProperty("Global actions per tick")]
            public int GlobalActionsPerTick = 64;

            [JsonProperty("Tick interval (seconds)")]
            public float TickIntervalSeconds = 0.08f;

            [JsonProperty("Max batch duration (seconds)")]
            public float MaxBatchDurationSeconds = 180.0f;

            [JsonProperty("Idle auto-off timeout (seconds, 0 = stay on)")]
            public float IdleAutoOffSeconds = 0.0f;

            [JsonProperty("Min free inventory slots to collect")]
            public int MinFreeSlotsForCollect = 2;

            [JsonProperty("Clone requires exact matching genes")]
            public bool CloneMatchExactGenes = true;

            [JsonProperty("Preview raycast reach (meters)")]
            public float PreviewReachMeters = 5.0f;

            [JsonProperty("Show HUD indicator while active")]
            public bool ShowHud = true;

            [JsonProperty("HUD anchor")]
            public string HudAnchor = "1 1";

            [JsonProperty("HUD offset min")]
            public string HudOffsetMin = "-168 -86";

            [JsonProperty("HUD offset max")]
            public string HudOffsetMax = "-6 -60";
        }

        private PluginConfig settings;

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
                PrintWarning("Invalid PlantLink config, using defaults: " + ex.Message);
                settings = new PluginConfig();
            }
            NormalizeConfig();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        private void NormalizeConfig()
        {
            settings.FloorHeightTolerance = Mathf.Clamp(settings.FloorHeightTolerance, 0.25f, 2.5f);
            settings.MaxRadiusMeters = Mathf.Clamp(settings.MaxRadiusMeters, 4f, 120f);
            settings.MaxLinkedPlanters = Mathf.Clamp(settings.MaxLinkedPlanters, 1, 1024);
            settings.ActionsPerPlayerPerTick = Mathf.Clamp(settings.ActionsPerPlayerPerTick, 1, 32);
            settings.GlobalActionsPerTick = Mathf.Clamp(settings.GlobalActionsPerTick, settings.ActionsPerPlayerPerTick, 256);
            settings.TickIntervalSeconds = Mathf.Clamp(settings.TickIntervalSeconds, 0.05f, 1.0f);
            settings.MaxBatchDurationSeconds = Mathf.Clamp(settings.MaxBatchDurationSeconds, 15f, 600f);
            settings.IdleAutoOffSeconds = Mathf.Max(0f, settings.IdleAutoOffSeconds);
            settings.MinFreeSlotsForCollect = Mathf.Clamp(settings.MinFreeSlotsForCollect, 1, 12);
            settings.PreviewReachMeters = Mathf.Clamp(settings.PreviewReachMeters, 2f, 10f);
            if (string.IsNullOrWhiteSpace(settings.HudAnchor)) settings.HudAnchor = "1 1";
            if (string.IsNullOrWhiteSpace(settings.HudOffsetMin)) settings.HudOffsetMin = "-168 -86";
            if (string.IsNullOrWhiteSpace(settings.HudOffsetMax)) settings.HudOffsetMax = "-6 -60";
        }

        #endregion

        #region State

        private enum BatchKind
        {
            Harvest,
            Clone,
            Clear,
            Plant
        }

        private sealed class ToggleState
        {
            public BasePlayer Player;
            public float LastActivity;
            public float LastHudUpdate;
        }

        private sealed class WorkItem
        {
            public PlanterBox Planter;
            public GrowableEntity Crop;
            public Socket_Base Socket;
            public BatchKind Kind;
        }

        private sealed class ActiveBatch
        {
            public BasePlayer Player;
            public BatchKind Kind;
            public PlanterBox RootPlanter;
            public uint BuildingId;
            public float FloorY;
            public string CropPrefab;
            public string SeedShortname;
            public bool IsCloneSeed;
            public int GeneInt;
            public ItemDefinition ExpectedItemDef;
            public Planner TriggerPlanner;
            public float StartedAt;
            public int PlanterCount;
            public int DoneCount;
            public int ExtraClearedCount;
            public int SkippedCount;
            public int Cursor;
            public readonly List<WorkItem> Queue = new List<WorkItem>();
        }

        private readonly Dictionary<ulong, ToggleState> enabledPlayers = new Dictionary<ulong, ToggleState>();
        private readonly Dictionary<ulong, ActiveBatch> activeBatches = new Dictionary<ulong, ActiveBatch>();
        private readonly HashSet<ulong> pendingPlayers = new HashSet<ulong>();
        private readonly List<ulong> idBuffer = new List<ulong>();
        private readonly List<GrowableEntity> cropBuffer = new List<GrowableEntity>();
        private readonly object[] singlePlayerArg = new object[1];

        private Timer batchTimer;
        private Timer idleTimer;
        private bool suppressHooks;

        #endregion

        #region Lifecycle & Localization

        private void Init()
        {
            if (TakeClonesMethod == null)
            {
                PrintWarning("GrowableEntity.TakeClones not found; floor cloning will be unavailable.");
            }
        }

        private void OnServerInitialized()
        {
            EnsureIdleTimer();
        }

        private void Unload()
        {
            batchTimer?.Destroy();
            batchTimer = null;
            idleTimer?.Destroy();
            idleTimer = null;

            foreach (var pair in enabledPlayers)
            {
                if (pair.Value?.Player != null && pair.Value.Player.IsConnected)
                {
                    DestroyHud(pair.Value.Player);
                }
            }

            enabledPlayers.Clear();
            activeBatches.Clear();
            pendingPlayers.Clear();
            suppressHooks = false;
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Disabled"] = "PlantLink is currently disabled.",
                ["ToggledOn"] = "<color=#71d97a>[PlantLink]</color> Floor-wide farming <color=#71d97a>ON</color>. Harvest, clone, clear, or plant one crop to link all planters on the same floor. Type <color=#ffd57a>/plink</color> again to turn off.",
                ["ToggledOff"] = "<color=#71d97a>[PlantLink]</color> Floor-wide farming <color=#ff8a7a>OFF</color>.",
                ["ToggledOffIdle"] = "<color=#71d97a>[PlantLink]</color> Turned off after inactivity.",
                ["StatusOn"] = "<color=#71d97a>[PlantLink]</color> Status: <color=#71d97a>ON</color> ({0}).",
                ["StatusOff"] = "<color=#71d97a>[PlantLink]</color> Status: <color=#ff8a7a>OFF</color>. Type <color=#ffd57a>/plink</color> to enable.",
                ["StatusIdle"] = "ready",
                ["StatusBusy"] = "running {0}/{1}",
                ["Help"] = "<color=#71d97a>/plink — Floor-Wide Farming</color>\n" +
                    "<color=#ffd57a>/plink</color> — Toggle ON/OFF (stays active until you turn it off)\n" +
                    "With it ON, your normal action links all your planters on the same floor:\n" +
                    "• Harvest / clear dying: all same-species crops on the floor (any genes)\n" +
                    "• Take clones: same-species & same-gene crops on the floor\n" +
                    "• Plant: fills empty slots using matching seeds/clones from belt, bag & backpack\n" +
                    "<color=#ffd57a>/plink preview</color> — Check linked planters & empty slots ahead\n" +
                    "<color=#ffd57a>/plink off</color> — Turn off and stop any active batch",
                ["PreviewNone"] = "<color=#71d97a>[PlantLink]</color> Look at one of your planters within reach to preview its floor link.",
                ["PreviewResult"] = "<color=#71d97a>[PlantLink]</color> Floor link: <color=#ffd57a>{0}</color> planters, <color=#ffd57a>{1}</color> empty slots.",
                ["SummaryHarvest"] = "<color=#71d97a>[PlantLink]</color> Harvested <color=#ffd57a>{0}</color> crops across {1} planters{2}.",
                ["SummaryHarvestCleared"] = " (cleared {0} dying)",
                ["SummaryClone"] = "<color=#71d97a>[PlantLink]</color> Cloned <color=#ffd57a>{0}</color> crops across {1} planters.",
                ["SummaryClear"] = "<color=#71d97a>[PlantLink]</color> Cleared <color=#ffd57a>{0}</color> dying crops across {1} planters.",
                ["SummaryPlant"] = "<color=#71d97a>[PlantLink]</color> Planted <color=#ffd57a>{0}</color> crops across {1} planters.",
                ["StopBagFull"] = " <color=#ffae5c>(paused: bag nearly full — clear space and pick one more to continue)</color>",
                ["StopNoSeeds"] = " <color=#ffae5c>(out of matching seeds/clones; {0} empty slots left)</color>",
                ["StopTimeout"] = " <color=#ffae5c>(stopped: batch time limit reached)</color>",
                ["StopInterrupted"] = " <color=#ffae5c>(stopped early)</color>",
                ["HudOn"] = "PLINK  ON",
                ["HudHarvest"] = "HARVEST {0}/{1}",
                ["HudClone"] = "CLONE {0}/{1}",
                ["HudClear"] = "CLEAR {0}/{1}",
                ["HudPlant"] = "PLANT {0}/{1}"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Disabled"] = "整层种田当前未开启。",
                ["ToggledOn"] = "<color=#71d97a>[整层种田]</color> 已<color=#71d97a>开启</color>：正常收菜、剪克隆、清枯株或种一株，都会自动联动同楼层所有种植箱。再次输入 <color=#ffd57a>/plink</color> 关闭。",
                ["ToggledOff"] = "<color=#71d97a>[整层种田]</color> 已<color=#ff8a7a>关闭</color>。",
                ["ToggledOffIdle"] = "<color=#71d97a>[整层种田]</color> 长时间未操作，已自动关闭。",
                ["StatusOn"] = "<color=#71d97a>[整层种田]</color> 当前状态：<color=#71d97a>开启</color>（{0}）。",
                ["StatusOff"] = "<color=#71d97a>[整层种田]</color> 当前状态：<color=#ff8a7a>关闭</color>。输入 <color=#ffd57a>/plink</color> 开启。",
                ["StatusIdle"] = "待命",
                ["StatusBusy"] = "进行中 {0}/{1}",
                ["Help"] = "<color=#71d97a>/plink — 同楼层一键种田</color>\n" +
                    "<color=#ffd57a>/plink</color> — 开关整层联动（默认常驻，不会 30 秒乱关）\n" +
                    "开启后直接正常操作 1 株即可联动同栋同层全部己方种植箱：\n" +
                    "• 收获 / 清枯株：同品种整层全收（不限基因，满包自动暂停不洒地）\n" +
                    "• 取克隆：同品种且同基因整层克隆（防串基因）\n" +
                    "• 播种：自动从快捷栏 / 主背包 / 穿戴背包续同款种子或同基因克隆，中途可自由走动切手\n" +
                    "<color=#ffd57a>/plink preview</color> — 准星查看同层种植箱数与空位\n" +
                    "<color=#ffd57a>/plink off</color> — 关闭并停止当前批次",
                ["PreviewNone"] = "<color=#71d97a>[整层种田]</color> 请准星对准你或队友的种植箱再输入 /plink preview。",
                ["PreviewResult"] = "<color=#71d97a>[整层种田]</color> 同层联动范围：<color=#ffd57a>{0}</color> 个种植箱，当前 <color=#ffd57a>{1}</color> 个空位。",
                ["SummaryHarvest"] = "<color=#71d97a>[整层种田]</color> 已跨 {1} 个种植箱收获 <color=#ffd57a>{0}</color> 株{2}。",
                ["SummaryHarvestCleared"] = "（顺手清理枯株 {0} 株）",
                ["SummaryClone"] = "<color=#71d97a>[整层种田]</color> 已跨 {1} 个种植箱克隆 <color=#ffd57a>{0}</color> 株。",
                ["SummaryClear"] = "<color=#71d97a>[整层种田]</color> 已跨 {1} 个种植箱清理枯株 <color=#ffd57a>{0}</color> 株。",
                ["SummaryPlant"] = "<color=#71d97a>[整层种田]</color> 已跨 {1} 个种植箱播种 <color=#ffd57a>{0}</color> 株。",
                ["StopBagFull"] = " <color=#ffae5c>（背包空间不足已暂停，清包后再点一株继续）</color>",
                ["StopNoSeeds"] = " <color=#ffae5c>（同款种子/克隆已用完，还剩 {0} 个空位）</color>",
                ["StopTimeout"] = " <color=#ffae5c>（已达单批时长上限）</color>",
                ["StopInterrupted"] = " <color=#ffae5c>（批次提前停止）</color>",
                ["HudOn"] = "整层种田  开",
                ["HudHarvest"] = "收获 {0}/{1}",
                ["HudClone"] = "克隆 {0}/{1}",
                ["HudClear"] = "清枯 {0}/{1}",
                ["HudPlant"] = "播种 {0}/{1}"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Disabled"] = "PlantLink сейчас отключён.",
                ["ToggledOn"] = "<color=#71d97a>[PlantLink]</color> Режим этажа <color=#71d97a>ВКЛ</color>. Соберите, клонируйте, уберите или посадите один куст — остальные грядки этажа обработаются сами. Повторите <color=#ffd57a>/plink</color> для выключения.",
                ["ToggledOff"] = "<color=#71d97a>[PlantLink]</color> Режим этажа <color=#ff8a7a>ВЫКЛ</color>.",
                ["ToggledOffIdle"] = "<color=#71d97a>[PlantLink]</color> Автоотключение из-за бездействия.",
                ["StatusOn"] = "<color=#71d97a>[PlantLink]</color> Статус: <color=#71d97a>ВКЛ</color> ({0}).",
                ["StatusOff"] = "<color=#71d97a>[PlantLink]</color> Статус: <color=#ff8a7a>ВЫКЛ</color>. Введите <color=#ffd57a>/plink</color>.",
                ["StatusIdle"] = "готов",
                ["StatusBusy"] = "в работе {0}/{1}",
                ["Help"] = "<color=#71d97a>/plink — Ферма на весь этаж</color>\n" +
                    "<color=#ffd57a>/plink</color> — Включить/выключить (не отключается само)\n" +
                    "Когда включено, обычное действие повторяется по всем вашим грядкам этажа:\n" +
                    "• Сбор / уборка сухих: все кусты того же вида на этаже (любые гены)\n" +
                    "• Клонирование: тот же вид и точные гены\n" +
                    "• Посадка: автодобор семян/клонов из пояса, рюкзака и инвентаря\n" +
                    "<color=#ffd57a>/plink preview</color> — Показать охват грядок и пустых слотов\n" +
                    "<color=#ffd57a>/plink off</color> — Выключить и остановить текущую задачу",
                ["PreviewNone"] = "<color=#71d97a>[PlantLink]</color> Посмотрите на свою грядку рядом и введите /plink preview.",
                ["PreviewResult"] = "<color=#71d97a>[PlantLink]</color> Охват этажа: <color=#ffd57a>{0}</color> грядок, <color=#ffd57a>{1}</color> пустых слотов.",
                ["SummaryHarvest"] = "<color=#71d97a>[PlantLink]</color> Собрано <color=#ffd57a>{0}</color> кустов с {1} грядок{2}.",
                ["SummaryHarvestCleared"] = " (убрано сухих: {0})",
                ["SummaryClone"] = "<color=#71d97a>[PlantLink]</color> Клонировано <color=#ffd57a>{0}</color> кустов с {1} грядок.",
                ["SummaryClear"] = "<color=#71d97a>[PlantLink]</color> Убрано <color=#ffd57a>{0}</color> сухих кустов с {1} грядок.",
                ["SummaryPlant"] = "<color=#71d97a>[PlantLink]</color> Посажено <color=#ffd57a>{0}</color> кустов на {1} грядках.",
                ["StopBagFull"] = " <color=#ffae5c>(пауза: мало места в инвентаре — освободите слот и соберите ещё один куст)</color>",
                ["StopNoSeeds"] = " <color=#ffae5c>(закончились подходящие семена/клоны; пустых слотов: {0})</color>",
                ["StopTimeout"] = " <color=#ffae5c>(достигнут лимит времени)</color>",
                ["StopInterrupted"] = " <color=#ffae5c>(остановлено)</color>",
                ["HudOn"] = "PLINK  ВКЛ",
                ["HudHarvest"] = "СБОР {0}/{1}",
                ["HudClone"] = "КЛОН {0}/{1}",
                ["HudClear"] = "УБОРКА {0}/{1}",
                ["HudPlant"] = "ПОСАДКА {0}/{1}"
            }, this, "ru");
        }

        private string ResolveLang(string userId)
        {
            string code = lang.GetLanguage(userId) ?? "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            return "en";
        }

        private string L(BasePlayer player, string key, params object[] args)
        {
            string raw = lang.GetMessageByLanguage(key, this, ResolveLang(player?.UserIDString));
            return args != null && args.Length > 0 ? string.Format(CultureInfo.InvariantCulture, raw, args) : raw;
        }

        private void Say(BasePlayer player, string key, params object[] args)
        {
            if (player != null && player.IsConnected)
            {
                SendReply(player, L(player, key, args));
            }
        }

        #endregion

        #region Commands & Player Lifecycle

        [ChatCommand("plink")]
        private void CmdPlink(BasePlayer player, string command, string[] args)
        {
            HandlePlink(player, args);
        }

        [ConsoleCommand("plink")]
        private void ConsolePlink(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            string[] args = Array.Empty<string>();
            if (arg.Args != null && arg.Args.Length > 0)
            {
                args = new string[arg.Args.Length];
                for (int i = 0; i < arg.Args.Length; i++)
                {
                    args[i] = arg.GetString(i);
                }
            }
            HandlePlink(player, args);
        }

        [ConsoleCommand(HudCloseCmd)]
        private void ConsoleHudClose(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            DisableForPlayer(player, true);
        }

        [ConsoleCommand("plantlink.status")]
        private void ConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;

            int playerPlanters = 0;
            int noBuildingPlanters = 0;
            var prefabSockets = new Dictionary<string, string>(StringComparer.Ordinal);
            if (BaseNetworkable.serverEntities != null)
            {
                foreach (BaseNetworkable entity in BaseNetworkable.serverEntities)
                {
                    var planter = entity as PlanterBox;
                    if (planter == null || planter.IsDestroyed || planter.OwnerID == 0 || planter is PlanterBoxStatic || planter.PlantPot) continue;
                    playerPlanters++;
                    if (planter.buildingID == 0) noBuildingPlanters++;

                    if (!prefabSockets.ContainsKey(planter.ShortPrefabName))
                    {
                        Socket_Base[] sockets = PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID);
                        int totalFemale = 0;
                        int plantSlots = 0;
                        if (sockets != null)
                        {
                            for (int i = 0; i < sockets.Length; i++)
                            {
                                if (sockets[i] == null || !sockets[i].female) continue;
                                totalFemale++;
                                if (IsPlantSocket(sockets[i], null)) plantSlots++;
                            }
                        }
                        prefabSockets[planter.ShortPrefabName] = $"{plantSlots}/{totalFemale}";
                    }
                }
            }

            string socketSummary = prefabSockets.Count == 0 ? "none" : string.Join(", ", prefabSockets);
            arg.ReplyWith(string.Format(
                "PlantLink v{0} enabled={1} activePlayers={2} activeBatches={3} maxPlanters={4} maxRadius={5:0.#}m floorTol={6:0.##}m pace={7}/{8:0.##}s idleOff={9:0.#}s\nPlanters: player={10} (buildingId0={11}) sockets(plant/female)=[{12}]",
                Version,
                settings.Enabled,
                enabledPlayers.Count,
                activeBatches.Count,
                settings.MaxLinkedPlanters,
                settings.MaxRadiusMeters,
                settings.FloorHeightTolerance,
                settings.ActionsPerPlayerPerTick,
                settings.TickIntervalSeconds,
                settings.IdleAutoOffSeconds,
                playerPlanters,
                noBuildingPlanters,
                socketSummary));
        }

        private void HandlePlink(BasePlayer player, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsDead()) return;
            if (!settings.Enabled)
            {
                Say(player, "Disabled");
                return;
            }

            if (args == null || args.Length == 0)
            {
                if (enabledPlayers.ContainsKey(player.userID))
                {
                    DisableForPlayer(player, true);
                }
                else
                {
                    EnableForPlayer(player);
                }
                return;
            }

            string sub = args[0].ToLowerInvariant();
            switch (sub)
            {
                case "on":
                    EnableForPlayer(player);
                    return;
                case "off":
                    DisableForPlayer(player, true);
                    return;
                case "help":
                case "?":
                    Say(player, "Help");
                    return;
                case "preview":
                    HandlePreview(player);
                    return;
                case "status":
                    if (enabledPlayers.ContainsKey(player.userID))
                    {
                        string detail = activeBatches.TryGetValue(player.userID, out ActiveBatch b)
                            ? L(player, "StatusBusy", b.Cursor, b.Queue.Count)
                            : L(player, "StatusIdle");
                        Say(player, "StatusOn", detail);
                    }
                    else
                    {
                        Say(player, "StatusOff");
                    }
                    return;
                default:
                    // Accept legacy "/plink h", "/plink c", "/plink p" gracefully by enabling unified floor link.
                    if (sub == "h" || sub == "c" || sub == "p" || sub == "harvest" || sub == "clone" || sub == "plant")
                    {
                        EnableForPlayer(player);
                        return;
                    }
                    Say(player, "Help");
                    return;
            }
        }

        private void EnableForPlayer(BasePlayer player)
        {
            enabledPlayers[player.userID] = new ToggleState
            {
                Player = player,
                LastActivity = Time.realtimeSinceStartup,
                LastHudUpdate = 0f
            };
            EnsureIdleTimer();
            RenderHud(player, null);
            Say(player, "ToggledOn");
        }

        private void DisableForPlayer(BasePlayer player, bool notify, string reasonKey = "ToggledOff")
        {
            if (player == null) return;
            ulong id = player.userID;
            bool wasOn = enabledPlayers.Remove(id);
            pendingPlayers.Remove(id);
            activeBatches.Remove(id);
            DestroyHud(player);
            EnsureBatchTimer();
            EnsureIdleTimer();
            if (notify && wasOn)
            {
                Say(player, reasonKey);
            }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            ulong id = player.userID;
            if (!enabledPlayers.ContainsKey(id) && !activeBatches.ContainsKey(id)) return;
            enabledPlayers.Remove(id);
            pendingPlayers.Remove(id);
            activeBatches.Remove(id);
            EnsureBatchTimer();
            EnsureIdleTimer();
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player == null) return;
            ulong id = player.userID;
            if (!activeBatches.ContainsKey(id)) return;
            pendingPlayers.Remove(id);
            activeBatches.Remove(id);
            EnsureBatchTimer();
            if (enabledPlayers.ContainsKey(id))
            {
                RenderHud(player, null);
            }
        }

        #endregion

        #region Native Carbon/Oxide Hooks (Zero Harmony)

        private void OnGrowableGathered(GrowableEntity plant, Item item, BasePlayer player)
        {
            if (suppressHooks || enabledPlayers.Count == 0 || !settings.Enabled) return;
            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()) return;
            if (item == null || item.amount <= 0) return;
            if (!enabledPlayers.ContainsKey(player.userID)) return;
            if (activeBatches.ContainsKey(player.userID) || pendingPlayers.Contains(player.userID)) return;
            if (plant == null || plant.IsDestroyed) return;

            var root = plant.GetParentEntity() as PlanterBox;
            if (!CanUsePlanter(player, root, true)) return;

            string prefab = plant.PrefabName;
            ItemDefinition expectedDef = plant.Properties?.pickupItem ?? item.info;
            pendingPlayers.Add(player.userID);

            NextTick(() =>
            {
                pendingPlayers.Remove(player.userID);
                if (!CanContinueTrigger(player, root)) return;
                StartCollectBatch(player, root, BatchKind.Harvest, prefab, 0, expectedDef, plant);
            });
        }

        // Carbon's OnCuttingTaken runs after GrowableEntity.Die() (when plant.IsDestroyed is already true
        // and GetParentEntity() is null). Use OnCuttingTake, which runs right after EncodeGenesToItem and
        // before Die(), then verify on NextTick that the plant actually completed cloning before starting.
        private void OnCuttingTake(GrowableEntity plant, BasePlayer player, Item item)
        {
            if (suppressHooks || enabledPlayers.Count == 0 || !settings.Enabled) return;
            if (TakeClonesMethod == null) return;
            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()) return;
            if (!enabledPlayers.ContainsKey(player.userID)) return;
            if (activeBatches.ContainsKey(player.userID) || pendingPlayers.Contains(player.userID)) return;
            if (plant == null || plant.IsDestroyed) return;

            var root = plant.GetParentEntity() as PlanterBox;
            if (!CanUsePlanter(player, root, true)) return;

            string prefab = plant.PrefabName;
            int geneInt = plant.Genes != null ? GrowableGeneEncoding.EncodeGenesToInt(plant.Genes) : 0;
            ItemDefinition expectedDef = item?.info ?? plant.Properties?.CloneItem;
            pendingPlayers.Add(player.userID);

            NextTick(() =>
            {
                pendingPlayers.Remove(player.userID);
                if (plant != null && !plant.IsDestroyed) return;
                if (!CanContinueTrigger(player, root)) return;
                StartCollectBatch(player, root, BatchKind.Clone, prefab, geneInt, expectedDef, plant);
            });
        }

        private void OnRemoveDying(GrowableEntity plant, BasePlayer player)
        {
            if (suppressHooks || enabledPlayers.Count == 0 || !settings.Enabled) return;
            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()) return;
            if (!enabledPlayers.ContainsKey(player.userID)) return;
            if (activeBatches.ContainsKey(player.userID) || pendingPlayers.Contains(player.userID)) return;
            if (plant == null || plant.IsDestroyed) return;

            var root = plant.GetParentEntity() as PlanterBox;
            if (!CanUsePlanter(player, root, true)) return;

            string prefab = plant.PrefabName;
            pendingPlayers.Add(player.userID);

            NextTick(() =>
            {
                pendingPlayers.Remove(player.userID);
                if (!CanContinueTrigger(player, root)) return;
                StartCollectBatch(player, root, BatchKind.Clear, prefab, 0, null, plant);
            });
        }

        // Carbon's OnEntityBuilt runs in Planner.DoBuild BEFORE BaseEntity.SetParent(planter) and BEFORE
        // OnConstructionBuilt (ReceiveInstanceData / OnDeployed / PayForPlacement). Capture the seed/clone
        // item metadata synchronously before PayForPlacement can consume the last item in the stack, then
        // resolve the parent PlanterBox on NextTick once parenting and clone gene decoding have completed.
        private void OnEntityBuilt(Planner plan, GameObject go)
        {
            if (suppressHooks || enabledPlayers.Count == 0 || !settings.Enabled) return;
            if (go == null) return;

            var plant = go.ToBaseEntity() as GrowableEntity;
            if (plant == null || plant.IsDestroyed) return;

            BasePlayer player = plan?.GetOwnerPlayer();
            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()) return;
            if (!enabledPlayers.ContainsKey(player.userID)) return;
            if (activeBatches.ContainsKey(player.userID) || pendingPlayers.Contains(player.userID)) return;

            Item heldSeed = plan.GetItem();
            string seedShortname = heldSeed?.info?.shortname ?? plant.SourceItemDef?.shortname;
            if (string.IsNullOrEmpty(seedShortname)) return;

            bool isClone = seedShortname.StartsWith("clone.", StringComparison.OrdinalIgnoreCase);
            int geneInt = isClone && heldSeed?.instanceData != null && heldSeed.instanceData.dataInt != 0
                ? heldSeed.instanceData.dataInt
                : 0;

            string cropPrefab = plant.PrefabName;
            uint cropPrefabId = plant.prefabID;
            pendingPlayers.Add(player.userID);

            NextTick(() =>
            {
                pendingPlayers.Remove(player.userID);
                if (plant == null || plant.IsDestroyed) return;

                var root = plant.GetParentEntity() as PlanterBox;
                if (!CanContinueTrigger(player, root)) return;

                if (isClone && geneInt == 0 && plant.Genes != null)
                {
                    geneInt = GrowableGeneEncoding.EncodeGenesToInt(plant.Genes);
                }

                StartPlantBatch(player, root, cropPrefab, cropPrefabId, seedShortname, isClone, geneInt, plan);
            });
        }

        private bool CanContinueTrigger(BasePlayer player, PlanterBox root)
        {
            return player != null && player.IsConnected && !player.IsDead()
                && enabledPlayers.ContainsKey(player.userID)
                && !activeBatches.ContainsKey(player.userID)
                && CanUsePlanter(player, root, true);
        }

        #endregion

        #region Floor Discovery (Same Building + Same Floor)

        private List<PlanterBox> DiscoverFloorPlanters(BasePlayer player, PlanterBox root)
        {
            if (player == null || root == null || root.IsDestroyed)
            {
                return null;
            }

            if (root.buildingID == 0)
            {
                return new List<PlanterBox>(1) { root };
            }

            BuildingManager.Building building = BuildingManager.server.GetBuilding(root.buildingID);
            if (building?.decayEntities == null)
            {
                return new List<PlanterBox>(1) { root };
            }

            Vector3 rootPos = root.transform.position;
            float rootY = rootPos.y;
            float yTol = settings.FloorHeightTolerance;
            float maxDistSq = settings.MaxRadiusMeters * settings.MaxRadiusMeters;

            // Snapshot eligible planters synchronously (never hold a live building enumerator across frames).
            var result = new List<PlanterBox>(32) { root };
            foreach (DecayEntity entity in building.decayEntities)
            {
                var planter = entity as PlanterBox;
                if (planter == null || planter == root || planter.IsDestroyed) continue;
                if (planter.buildingID != root.buildingID) continue;

                Vector3 pos = planter.transform.position;
                if (Mathf.Abs(pos.y - rootY) > yTol) continue;

                Vector3 delta = pos - rootPos;
                delta.y = 0f;
                if (delta.sqrMagnitude > maxDistSq) continue;

                if (!CanUsePlanter(player, planter, true)) continue;

                result.Add(planter);
            }

            // Sort nearest-to-root first for a clean outward ripple, then cap at MaxLinkedPlanters.
            result.Sort((a, b) =>
            {
                if (a == root) return -1;
                if (b == root) return 1;
                int cmp = Vector3.SqrMagnitude(a.transform.position - rootPos)
                    .CompareTo(Vector3.SqrMagnitude(b.transform.position - rootPos));
                return cmp != 0 ? cmp : a.net.ID.Value.CompareTo(b.net.ID.Value);
            });

            if (result.Count > settings.MaxLinkedPlanters)
            {
                result.RemoveRange(settings.MaxLinkedPlanters, result.Count - settings.MaxLinkedPlanters);
            }

            return result;
        }

        private void HandlePreview(BasePlayer player)
        {
            PlanterBox root = null;
            RaycastHit[] hits = Physics.RaycastAll(player.eyes.HeadRay(), settings.PreviewReachMeters, ~0, QueryTriggerInteraction.Ignore);
            if (hits.Length > 0)
            {
                Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                for (int i = 0; i < hits.Length; i++)
                {
                    BaseEntity entity = hits[i].collider?.GetComponentInParent<BaseEntity>();
                    var candidate = entity as PlanterBox ?? entity?.GetParentEntity() as PlanterBox;
                    if (candidate != null)
                    {
                        root = candidate;
                        break;
                    }
                }
            }

            if (!CanUsePlanter(player, root, true))
            {
                Say(player, "PreviewNone");
                return;
            }

            List<PlanterBox> planters = DiscoverFloorPlanters(player, root);
            if (planters == null || planters.Count == 0)
            {
                Say(player, "PreviewNone");
                return;
            }

            int emptySlots = 0;
            for (int i = 0; i < planters.Count; i++)
            {
                emptySlots += CountEmptySockets(planters[i]);
            }
            Say(player, "PreviewResult", planters.Count, emptySlots);
        }

        private static bool CanUsePlanter(BasePlayer player, PlanterBox planter, bool checkCupboard)
        {
            if (player == null || planter == null || planter.IsDestroyed) return false;
            if (planter.OwnerID == 0 || planter is PlanterBoxStatic || planter.PlantPot) return false;

            if (planter.OwnerID != player.userID)
            {
                RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance.FindTeam(player.currentTeam);
                if (team == null || !team.members.Contains(planter.OwnerID)) return false;
            }

            if (checkCupboard)
            {
                BuildingPrivlidge tc = planter.GetBuildingPrivilege();
                if (tc != null && !tc.IsAuthed(player)) return false;
            }

            return true;
        }

        #endregion

        #region Batch Creation & Execution

        private void StartCollectBatch(
            BasePlayer player,
            PlanterBox root,
            BatchKind kind,
            string cropPrefab,
            int geneInt,
            ItemDefinition expectedItemDef,
            GrowableEntity triggeredPlant)
        {
            List<PlanterBox> planters = DiscoverFloorPlanters(player, root);
            if (planters == null || planters.Count == 0) return;

            var batch = new ActiveBatch
            {
                Player = player,
                Kind = kind,
                RootPlanter = root,
                BuildingId = root.buildingID,
                FloorY = root.transform.position.y,
                CropPrefab = cropPrefab,
                GeneInt = geneInt,
                ExpectedItemDef = expectedItemDef,
                StartedAt = Time.realtimeSinceStartup,
                PlanterCount = planters.Count,
                DoneCount = 1 // Count the manually triggered crop.
            };

            for (int i = 0; i < planters.Count; i++)
            {
                PlanterBox planter = planters[i];
                if (planter?.children == null || planter.children.Count == 0) continue;

                cropBuffer.Clear();
                for (int j = 0; j < planter.children.Count; j++)
                {
                    var crop = planter.children[j] as GrowableEntity;
                    if (crop == null || crop.IsDestroyed) continue;
                    if (!string.Equals(crop.PrefabName, cropPrefab, StringComparison.Ordinal)) continue;
                    cropBuffer.Add(crop);
                }

                for (int j = 0; j < cropBuffer.Count; j++)
                {
                    GrowableEntity crop = cropBuffer[j];

                    // If the manually harvested crop entered Dying right after picking, auto-clear it too.
                    if (crop == triggeredPlant)
                    {
                        if (kind == BatchKind.Harvest && crop.State == PlantProperties.State.Dying)
                        {
                            batch.Queue.Add(new WorkItem { Planter = planter, Crop = crop, Kind = BatchKind.Clear });
                        }
                        continue;
                    }

                    if (kind == BatchKind.Harvest)
                    {
                        if (crop.State == PlantProperties.State.Ripe)
                        {
                            batch.Queue.Add(new WorkItem { Planter = planter, Crop = crop, Kind = BatchKind.Harvest });
                        }
                        else if (crop.State == PlantProperties.State.Dying)
                        {
                            batch.Queue.Add(new WorkItem { Planter = planter, Crop = crop, Kind = BatchKind.Clear });
                        }
                    }
                    else if (kind == BatchKind.Clone)
                    {
                        if (!crop.CanClone(player)) continue;
                        if (settings.CloneMatchExactGenes)
                        {
                            int g = crop.Genes != null ? GrowableGeneEncoding.EncodeGenesToInt(crop.Genes) : 0;
                            if (g != geneInt) continue;
                        }
                        batch.Queue.Add(new WorkItem { Planter = planter, Crop = crop, Kind = BatchKind.Clone });
                    }
                    else if (kind == BatchKind.Clear)
                    {
                        if (crop.State == PlantProperties.State.Dying)
                        {
                            batch.Queue.Add(new WorkItem { Planter = planter, Crop = crop, Kind = BatchKind.Clear });
                        }
                    }
                }
            }

            if (batch.Queue.Count == 0)
            {
                TouchPlayer(player.userID);
                return;
            }

            activeBatches[player.userID] = batch;
            TouchPlayer(player.userID);
            RenderHud(player, batch);
            EnsureBatchTimer();
        }

        private void StartPlantBatch(
            BasePlayer player,
            PlanterBox root,
            string cropPrefab,
            uint cropPrefabId,
            string seedShortname,
            bool isClone,
            int geneInt,
            Planner triggerPlanner)
        {
            List<PlanterBox> planters = DiscoverFloorPlanters(player, root);
            if (planters == null || planters.Count == 0) return;

            Socket_Specific[] cropMaleSockets = cropPrefabId != 0
                ? PrefabAttribute.server.FindAll<Socket_Specific>(cropPrefabId)
                : null;

            var batch = new ActiveBatch
            {
                Player = player,
                Kind = BatchKind.Plant,
                RootPlanter = root,
                BuildingId = root.buildingID,
                FloorY = root.transform.position.y,
                CropPrefab = cropPrefab,
                SeedShortname = seedShortname,
                IsCloneSeed = isClone,
                GeneInt = geneInt,
                TriggerPlanner = triggerPlanner,
                StartedAt = Time.realtimeSinceStartup,
                PlanterCount = planters.Count,
                DoneCount = 1 // Count the manually planted crop.
            };

            for (int i = 0; i < planters.Count; i++)
            {
                PlanterBox planter = planters[i];
                Socket_Base[] sockets = PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID);
                if (sockets == null) continue;

                for (int j = 0; j < sockets.Length; j++)
                {
                    Socket_Base socket = sockets[j];
                    if (!IsPlantSocket(socket, cropMaleSockets)) continue;
                    if (IsSocketOccupied(planter, socket)) continue;

                    batch.Queue.Add(new WorkItem { Planter = planter, Socket = socket, Kind = BatchKind.Plant });
                }
            }

            if (batch.Queue.Count == 0)
            {
                TouchPlayer(player.userID);
                return;
            }

            activeBatches[player.userID] = batch;
            TouchPlayer(player.userID);
            RenderHud(player, batch);
            EnsureBatchTimer();
        }

        private void ProcessBatches()
        {
            if (activeBatches.Count == 0)
            {
                EnsureBatchTimer();
                return;
            }

            idBuffer.Clear();
            foreach (ulong id in activeBatches.Keys) idBuffer.Add(id);

            int globalBudget = settings.GlobalActionsPerTick;
            int perPlayerBudget = settings.ActionsPerPlayerPerTick;
            float now = Time.realtimeSinceStartup;

            for (int i = 0; i < idBuffer.Count && globalBudget > 0; i++)
            {
                ulong userId = idBuffer[i];
                if (!activeBatches.TryGetValue(userId, out ActiveBatch batch)) continue;

                BasePlayer player = batch.Player;
                if (player == null || !player.IsConnected || player.IsDead() || !enabledPlayers.ContainsKey(userId))
                {
                    FinishBatch(userId, batch, "StopInterrupted", false);
                    continue;
                }

                if (now - batch.StartedAt > settings.MaxBatchDurationSeconds)
                {
                    FinishBatch(userId, batch, "StopTimeout", true);
                    continue;
                }

                if (batch.RootPlanter == null || batch.RootPlanter.IsDestroyed)
                {
                    FinishBatch(userId, batch, "StopInterrupted", true);
                    continue;
                }

                int taken = 0;
                string stopKey = null;

                while (taken < perPlayerBudget && globalBudget > 0)
                {
                    if (batch.Cursor >= batch.Queue.Count)
                    {
                        stopKey = string.Empty;
                        break;
                    }

                    WorkItem work = batch.Queue[batch.Cursor++];
                    taken++;
                    globalBudget--;

                    if (work.Planter == null || work.Planter.IsDestroyed || work.Planter.buildingID != batch.BuildingId
                        || !CanUsePlanter(player, work.Planter, true))
                    {
                        batch.SkippedCount++;
                        continue;
                    }

                    if (work.Kind == BatchKind.Plant)
                    {
                        string plantStop = ExecutePlantWork(batch, work);
                        if (plantStop != null)
                        {
                            stopKey = plantStop;
                            break;
                        }
                    }
                    else
                    {
                        string collectStop = ExecuteCollectWork(batch, work);
                        if (collectStop != null)
                        {
                            stopKey = collectStop;
                            break;
                        }
                    }
                }

                TouchPlayer(userId);

                if (stopKey != null)
                {
                    FinishBatch(userId, batch, stopKey, true);
                }
                else if (enabledPlayers.TryGetValue(userId, out ToggleState st) && now - st.LastHudUpdate >= 0.25f)
                {
                    st.LastHudUpdate = now;
                    RenderHud(player, batch);
                }
            }

            EnsureBatchTimer();
        }

        private string ExecuteCollectWork(ActiveBatch batch, WorkItem work)
        {
            BasePlayer player = batch.Player;
            GrowableEntity crop = work.Crop;
            if (crop == null || crop.IsDestroyed || crop.GetParentEntity() != work.Planter)
            {
                batch.SkippedCount++;
                return null;
            }

            if (work.Kind == BatchKind.Harvest)
            {
                if (crop.State != PlantProperties.State.Ripe)
                {
                    batch.SkippedCount++;
                    return null;
                }
                if (!HasInventorySpace(player, batch.ExpectedItemDef, 0))
                {
                    return "StopBagFull";
                }

                suppressHooks = true;
                try
                {
                    crop.PickFruit(player, false);
                }
                catch (Exception ex)
                {
                    PrintError("PlantLink harvest error: " + ex.Message);
                    return "StopInterrupted";
                }
                finally
                {
                    suppressHooks = false;
                }

                batch.DoneCount++;
                if (!crop.IsDestroyed && crop.State == PlantProperties.State.Dying)
                {
                    batch.Queue.Insert(batch.Cursor, new WorkItem { Planter = work.Planter, Crop = crop, Kind = BatchKind.Clear });
                }
                return null;
            }

            if (work.Kind == BatchKind.Clone)
            {
                if (TakeClonesMethod == null || !crop.CanClone(player))
                {
                    batch.SkippedCount++;
                    return null;
                }
                if (!HasInventorySpace(player, batch.ExpectedItemDef, batch.GeneInt))
                {
                    return "StopBagFull";
                }

                suppressHooks = true;
                try
                {
                    singlePlayerArg[0] = player;
                    TakeClonesMethod.Invoke(crop, singlePlayerArg);
                }
                catch (Exception ex)
                {
                    PrintError("PlantLink clone error: " + ex.Message);
                    return "StopInterrupted";
                }
                finally
                {
                    suppressHooks = false;
                }

                batch.DoneCount++;
                return null;
            }

            if (work.Kind == BatchKind.Clear)
            {
                if (crop.State != PlantProperties.State.Dying)
                {
                    batch.SkippedCount++;
                    return null;
                }

                suppressHooks = true;
                try
                {
                    crop.RemoveDying(player);
                }
                catch (Exception ex)
                {
                    PrintError("PlantLink clear error: " + ex.Message);
                    return "StopInterrupted";
                }
                finally
                {
                    suppressHooks = false;
                }

                if (batch.Kind == BatchKind.Harvest) batch.ExtraClearedCount++;
                else batch.DoneCount++;
                return null;
            }

            return null;
        }

        private string ExecutePlantWork(ActiveBatch batch, WorkItem work)
        {
            BasePlayer player = batch.Player;
            PlanterBox planter = work.Planter;
            Socket_Base socket = work.Socket;
            if (socket == null || IsSocketOccupied(planter, socket))
            {
                batch.SkippedCount++;
                return null;
            }

            Item seedItem = FindMatchingSeed(player, batch.SeedShortname, batch.IsCloneSeed, batch.GeneInt);
            if (seedItem == null || seedItem.amount <= 0)
            {
                return "StopNoSeeds";
            }

            Vector3 worldPos = planter.transform.TransformPoint(socket.worldPosition);
            Quaternion worldRot = planter.transform.rotation * Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f);

            var created = GameManager.server.CreateEntity(batch.CropPrefab, worldPos, worldRot) as GrowableEntity;
            if (created == null)
            {
                batch.SkippedCount++;
                return null;
            }

            Planner planner = (seedItem.GetHeldEntity() as Planner)
                ?? (batch.TriggerPlanner != null && !batch.TriggerPlanner.IsDestroyed ? batch.TriggerPlanner : null);

            suppressHooks = true;
            try
            {
                created.OwnerID = player.userID;
                created.SourceItemDef = seedItem.info;
                created.SetParent(planter, true, false);
                created.Spawn();

                // Apply clone genes AFTER Spawn() so GrowableEntity.ServerInit's GenerateRandom does not overwrite them.
                if (batch.IsCloneSeed && seedItem.instanceData != null && seedItem.instanceData.dataInt != 0)
                {
                    created.ReceiveInstanceData(seedItem.instanceData);
                }

                created.OnDeployed(planter, player, seedItem);
                seedItem.UseItem(1);

                // Notify ZaoPills and other plugins that this crop was cultivated by the player.
                Interface.CallHook("OnEntityBuilt", planner, created.gameObject);
            }
            catch (Exception ex)
            {
                PrintError("PlantLink plant error: " + ex.Message);
                if (!created.IsDestroyed) created.Kill();
                return "StopInterrupted";
            }
            finally
            {
                suppressHooks = false;
            }

            batch.DoneCount++;
            return null;
        }

        private void FinishBatch(ulong userId, ActiveBatch batch, string stopKey, bool notify)
        {
            activeBatches.Remove(userId);
            BasePlayer player = batch.Player;

            if (notify && player != null && player.IsConnected)
            {
                string summary;
                switch (batch.Kind)
                {
                    case BatchKind.Harvest:
                        string clearedNote = batch.ExtraClearedCount > 0
                            ? L(player, "SummaryHarvestCleared", batch.ExtraClearedCount)
                            : string.Empty;
                        summary = L(player, "SummaryHarvest", batch.DoneCount, batch.PlanterCount, clearedNote);
                        break;
                    case BatchKind.Clone:
                        summary = L(player, "SummaryClone", batch.DoneCount, batch.PlanterCount);
                        break;
                    case BatchKind.Clear:
                        summary = L(player, "SummaryClear", batch.DoneCount, batch.PlanterCount);
                        break;
                    default:
                        summary = L(player, "SummaryPlant", batch.DoneCount, batch.PlanterCount);
                        break;
                }

                if (!string.IsNullOrEmpty(stopKey))
                {
                    if (stopKey == "StopNoSeeds")
                    {
                        int remaining = Math.Max(0, batch.Queue.Count - batch.Cursor + 1);
                        summary += L(player, stopKey, remaining);
                    }
                    else
                    {
                        summary += L(player, stopKey);
                    }
                }

                SendReply(player, summary);
            }

            if (player != null && player.IsConnected && enabledPlayers.ContainsKey(userId))
            {
                RenderHud(player, null);
            }
        }

        #endregion

        #region Inventory & Socket Helpers

        private static bool IsSocketOccupied(PlanterBox planter, Socket_Base socket)
        {
            if (planter == null || planter.IsDestroyed || socket == null) return true;
            if (planter.IsOccupied(socket)) return true;

            if (planter.children != null)
            {
                Vector3 localSlot = socket.worldPosition;
                for (int i = 0; i < planter.children.Count; i++)
                {
                    var child = planter.children[i] as GrowableEntity;
                    if (child == null || child.IsDestroyed) continue;
                    if (Vector3.SqrMagnitude(child.transform.localPosition - localSlot) < 0.0625f) // 0.25m^2
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool IsPlantSocket(Socket_Base socket, Socket_Specific[] cropMaleSockets)
        {
            if (socket == null || !socket.female) return false;
            var specificFemale = socket as Socket_Specific_Female;
            if (specificFemale == null) return true;

            if (cropMaleSockets != null && cropMaleSockets.Length > 0)
            {
                for (int i = 0; i < cropMaleSockets.Length; i++)
                {
                    if (cropMaleSockets[i] != null && specificFemale.CanAccept(cropMaleSockets[i]))
                    {
                        return true;
                    }
                }
                return false;
            }

            if (specificFemale.allowedMaleSockets == null || specificFemale.allowedMaleSockets.Length == 0)
            {
                return true;
            }

            for (int i = 0; i < specificFemale.allowedMaleSockets.Length; i++)
            {
                string name = specificFemale.allowedMaleSockets[i];
                if (!string.IsNullOrEmpty(name) &&
                    (name.IndexOf("plant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("seed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("growable", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }
            }

            return false;
        }

        private static int CountEmptySockets(PlanterBox planter)
        {
            if (planter == null || planter.IsDestroyed) return 0;
            Socket_Base[] sockets = PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID);
            if (sockets == null) return 0;

            int count = 0;
            for (int i = 0; i < sockets.Length; i++)
            {
                Socket_Base socket = sockets[i];
                if (IsPlantSocket(socket, null) && !IsSocketOccupied(planter, socket))
                {
                    count++;
                }
            }
            return count;
        }

        private bool HasInventorySpace(BasePlayer player, ItemDefinition expectedDef, int expectedGeneInt)
        {
            ItemContainer main = player.inventory.containerMain;
            if (main == null) return false;

            int freeSlots = Math.Max(0, main.capacity - main.itemList.Count);
            ItemContainer backpack = player.inventory.GetBackpackWithInventory()?.contents;
            if (backpack != null)
            {
                freeSlots += Math.Max(0, backpack.capacity - backpack.itemList.Count);
            }

            if (freeSlots >= settings.MinFreeSlotsForCollect)
            {
                return true;
            }

            // Allow continuing when an existing stack has ample room and at least 1 spare slot remains (e.g. for ZaoPills base).
            if (freeSlots >= 1 && expectedDef != null)
            {
                if (HasStackRoom(main, expectedDef, expectedGeneInt)
                    || HasStackRoom(player.inventory.containerBelt, expectedDef, expectedGeneInt)
                    || HasStackRoom(backpack, expectedDef, expectedGeneInt))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasStackRoom(ItemContainer container, ItemDefinition def, int geneInt)
        {
            if (container?.itemList == null || def == null) return false;
            int reserve = geneInt != 0 ? 6 : 25;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (item == null || item.info != def || item.skin != 0) continue;
                if (geneInt != 0 && (item.instanceData == null || item.instanceData.dataInt != geneInt)) continue;
                int maxStack = Math.Max(1, item.MaxStackable());
                if (item.amount <= maxStack - Math.Min(reserve, maxStack - 1)) return true;
            }
            return false;
        }

        private static Item FindMatchingSeed(BasePlayer player, string shortname, bool isClone, int geneInt)
        {
            if (player?.inventory == null || string.IsNullOrEmpty(shortname)) return null;

            // Prefer active item first, then belt, then main bag, then worn backpack.
            Item active = player.GetActiveItem();
            if (MatchesSeed(active, shortname, isClone, geneInt)) return active;

            Item found = FindSeedInContainer(player.inventory.containerBelt, shortname, isClone, geneInt)
                ?? FindSeedInContainer(player.inventory.containerMain, shortname, isClone, geneInt);
            if (found != null) return found;

            ItemContainer backpack = player.inventory.GetBackpackWithInventory()?.contents;
            return FindSeedInContainer(backpack, shortname, isClone, geneInt);
        }

        private static Item FindSeedInContainer(ItemContainer container, string shortname, bool isClone, int geneInt)
        {
            if (container?.itemList == null) return null;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (MatchesSeed(item, shortname, isClone, geneInt)) return item;
            }
            return null;
        }

        private static bool MatchesSeed(Item item, string shortname, bool isClone, int geneInt)
        {
            if (item == null || item.info == null || item.amount <= 0) return false;
            if (!string.Equals(item.info.shortname, shortname, StringComparison.Ordinal)) return false;
            if (!isClone) return true;
            int itemGene = item.instanceData?.dataInt ?? 0;
            return itemGene == geneInt;
        }

        #endregion

        #region Timers & Minimal HUD

        private void TouchPlayer(ulong userId)
        {
            if (enabledPlayers.TryGetValue(userId, out ToggleState st))
            {
                st.LastActivity = Time.realtimeSinceStartup;
            }
        }

        private void EnsureBatchTimer()
        {
            if (activeBatches.Count == 0)
            {
                batchTimer?.Destroy();
                batchTimer = null;
                return;
            }

            if (batchTimer == null || batchTimer.Destroyed)
            {
                batchTimer = timer.Every(settings.TickIntervalSeconds, ProcessBatches);
            }
        }

        private void EnsureIdleTimer()
        {
            if (settings.IdleAutoOffSeconds <= 0f || enabledPlayers.Count == 0)
            {
                idleTimer?.Destroy();
                idleTimer = null;
                return;
            }

            if (idleTimer == null || idleTimer.Destroyed)
            {
                idleTimer = timer.Every(10f, CheckIdlePlayers);
            }
        }

        private void CheckIdlePlayers()
        {
            if (settings.IdleAutoOffSeconds <= 0f || enabledPlayers.Count == 0)
            {
                EnsureIdleTimer();
                return;
            }

            float now = Time.realtimeSinceStartup;
            idBuffer.Clear();
            foreach (var pair in enabledPlayers)
            {
                if (!activeBatches.ContainsKey(pair.Key) && now - pair.Value.LastActivity >= settings.IdleAutoOffSeconds)
                {
                    idBuffer.Add(pair.Key);
                }
            }

            for (int i = 0; i < idBuffer.Count; i++)
            {
                if (enabledPlayers.TryGetValue(idBuffer[i], out ToggleState st) && st.Player != null)
                {
                    DisableForPlayer(st.Player, true, "ToggledOffIdle");
                }
            }
        }

        private void RenderHud(BasePlayer player, ActiveBatch batch)
        {
            if (!settings.ShowHud || player == null || !player.IsConnected) return;

            string label;
            string accentColor;
            if (batch == null)
            {
                label = L(player, "HudOn");
                accentColor = "0.722 0.733 0.149 1";
            }
            else
            {
                int total = batch.Queue.Count + 1;
                int done = Math.Min(total, batch.Cursor + 1);
                string key = batch.Kind == BatchKind.Harvest ? "HudHarvest"
                    : batch.Kind == BatchKind.Clone ? "HudClone"
                    : batch.Kind == BatchKind.Clear ? "HudClear"
                    : "HudPlant";
                label = L(player, key, done, total);
                accentColor = "0.980 0.741 0.184 1";
            }

            // Gruvbox After Dark compact HUD bar
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.314 0.286 0.271 1" },
                RectTransform =
                {
                    AnchorMin = settings.HudAnchor,
                    AnchorMax = settings.HudAnchor,
                    OffsetMin = settings.HudOffsetMin,
                    OffsetMax = settings.HudOffsetMax
                },
                CursorEnabled = false
            }, "Hud", HudPanel);

            string body = HudPanel + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.090 0.094 0.098 0.96" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, HudPanel, body);

            ui.Add(new CuiPanel
            {
                Image = { Color = accentColor },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
            }, body);

            ui.Add(new CuiLabel
            {
                Text =
                {
                    Text = label,
                    FontSize = 11,
                    Align = TextAnchor.MiddleLeft,
                    Color = "0.922 0.859 0.698 1"
                },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "10 0", OffsetMax = "-26 0" }
            }, body);

            ui.Add(new CuiButton
            {
                Button = { Command = HudCloseCmd, Color = "0.260 0.110 0.100 1" },
                RectTransform = { AnchorMin = "1 0", AnchorMax = "1 1", OffsetMin = "-24 2", OffsetMax = "-2 -2" },
                Text = { Text = "×", FontSize = 12, Align = TextAnchor.MiddleCenter, Color = "0.984 0.286 0.204 1" }
            }, body);

            CuiHelper.DestroyUi(player, HudPanel);
            CuiHelper.AddUi(player, ui);
        }

        private static void DestroyHud(BasePlayer player)
        {
            if (player != null && player.IsConnected)
            {
                CuiHelper.DestroyUi(player, HudPanel);
            }
        }

        #endregion
    }
}
