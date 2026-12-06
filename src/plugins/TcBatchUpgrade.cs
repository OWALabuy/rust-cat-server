using System;
using System.Collections.Generic;
using System.Globalization;
using Oxide.Core;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("TcBatchUpgrade", "OWALabuy", "1.0.0")]
    [Description("Tool Cupboard batch upgrade, reskin, and repair with zero Harmony patches.")]
    public sealed class TcBatchUpgrade : RustPlugin
    {
        private const string PermissionUse = "tcbatchupgrade.use";
        private const string PanelName = "TcBatchUpgrade.Panel";
        private const ulong ContainerSkinId = 10221UL;
        private const int MaxScanEntities = 65536;

        private PluginConfig settings;
        private readonly Dictionary<ulong, PlayerUiState> uiStates = new Dictionary<ulong, PlayerUiState>();
        private readonly Dictionary<uint, ActiveJob> jobsByBuilding = new Dictionary<uint, ActiveJob>();
        private readonly Dictionary<ulong, ActiveJob> jobsByPlayer = new Dictionary<ulong, ActiveJob>();

        private struct ColourInfo
        {
            public readonly uint Id;
            public readonly string En;
            public readonly string Zh;
            public readonly string Rgba;
            public readonly bool LightText;

            public ColourInfo(uint id, string en, string zh, string rgba, bool lightText)
            {
                Id = id;
                En = en;
                Zh = zh;
                Rgba = rgba;
                LightText = lightText;
            }
        }

        private static readonly ColourInfo[] ContainerColours =
        {
            new ColourInfo(1,  "Light blue",  "浅蓝", "0.376 0.557 0.749 1", true),
            new ColourInfo(2,  "Light green", "浅绿", "0.455 0.718 0.353 1", true),
            new ColourInfo(3,  "Purple",      "紫色", "0.573 0.290 0.831 1", true),
            new ColourInfo(4,  "Dark red",    "暗红", "0.420 0.173 0.114 1", true),
            new ColourInfo(5,  "Orange",      "橙色", "0.820 0.455 0.141 1", true),
            new ColourInfo(6,  "White",       "白色", "0.867 0.867 0.867 1", false),
            new ColourInfo(7,  "Black",       "黑色", "0.204 0.188 0.176 1", true),
            new ColourInfo(8,  "Brown",       "棕色", "0.400 0.329 0.275 1", true),
            new ColourInfo(9,  "Dark blue",   "深蓝", "0.196 0.224 0.333 1", true),
            new ColourInfo(10, "Dark green",  "深绿", "0.243 0.345 0.200 1", true),
            new ColourInfo(11, "Red",         "红色", "0.729 0.294 0.188 1", true),
            new ColourInfo(12, "Beige",       "米色", "0.780 0.529 0.392 1", false),
            new ColourInfo(13, "Yellow",      "黄色", "0.843 0.663 0.224 1", false),
            new ColourInfo(14, "Dark grey",   "深灰", "0.341 0.325 0.314 1", true),
            new ColourInfo(15, "Teal",        "蓝绿", "0.212 0.341 0.376 1", true),
            new ColourInfo(16, "Light grey",  "浅灰", "0.663 0.608 0.565 1", false)
        };

        #region Config & Models

        private sealed class SkinOption
        {
            public string Name = string.Empty;
            public string NameZh = string.Empty;
            public ulong Id;
        }

        private sealed class PluginConfig
        {
            public int MaxBlocksPerBuilding = 500;
            public int BlocksPerBatch = 10;
            public float BatchDelaySeconds = 0.1f;
            public float MaxDistanceFromCupboard = 5.0f;
            public bool AllowNativeTeamBlocks = true;
            [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
            public Dictionary<string, List<SkinOption>> Skins = DefaultSkins();
        }

        private sealed class PlayerUiState
        {
            public BuildingPrivlidge Cupboard;
            public bool Collapsed;
            public int SelectedGrade = 2;
            public ulong SelectedSkin;
            public bool HasSelection;
            public uint SelectedColour;
            public string Notice;
        }

        private enum JobKind
        {
            Upgrade,
            Reskin,
            Repair
        }

        private sealed class ActiveJob
        {
            public BasePlayer Player;
            public BuildingPrivlidge Cupboard;
            public uint BuildingId;
            public JobKind Kind;
            public BuildingGrade.Enum TargetGrade;
            public ulong TargetSkin;
            public uint TargetColour;
            public Queue<BuildingBlock> Queue;
            public Timer StepTimer;
            public int TotalCount;
            public int DoneCount;
            public int MissingMaterials;
            public int CoolingDown;
            public int Skipped;
            public readonly Dictionary<int, int> SpentCosts = new Dictionary<int, int>();
        }

        private static Dictionary<string, List<SkinOption>> DefaultSkins()
        {
            return new Dictionary<string, List<SkinOption>>
            {
                ["1"] = new List<SkinOption>
                {
                    new SkinOption { Name = "Legacy Wood", NameZh = "古代木刻", Id = 10232 }
                },
                ["2"] = new List<SkinOption>
                {
                    new SkinOption { Name = "Adobe", NameZh = "土坯", Id = 10220 },
                    new SkinOption { Name = "Brick", NameZh = "砖墙", Id = 10223 },
                    new SkinOption { Name = "Brutalist", NameZh = "粗野主义", Id = 10225 },
                    new SkinOption { Name = "Jungle", NameZh = "丛林", Id = 10326 },
                    new SkinOption { Name = "Crypt", NameZh = "墓穴", Id = 10472 }
                },
                ["3"] = new List<SkinOption>
                {
                    new SkinOption { Name = "Shipping Container", NameZh = "集装箱", Id = 10221 }
                },
                ["4"] = new List<SkinOption>
                {
                    new SkinOption { Name = "Space Station", NameZh = "空间站", Id = 10430 }
                }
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
                PrintWarning("Invalid TcBatchUpgrade config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }

            settings.MaxBlocksPerBuilding = Mathf.Clamp(settings.MaxBlocksPerBuilding, 1, 5000);
            settings.BlocksPerBatch = Mathf.Clamp(settings.BlocksPerBatch, 1, 50);
            settings.BatchDelaySeconds = Mathf.Clamp(settings.BatchDelaySeconds, 0.05f, 5f);
            settings.MaxDistanceFromCupboard = Mathf.Clamp(settings.MaxDistanceFromCupboard, 1f, 20f);
            if (settings.Skins == null) settings.Skins = DefaultSkins();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        private Dictionary<string, string> defaultEn;
        private Dictionary<string, string> defaultZh;

        protected override void LoadDefaultMessages()
        {
            defaultEn = new Dictionary<string, string>
            {
                ["Title"] = "TC Batch Upgrade",
                ["MaintenanceTitle"] = "TC Building Maintenance",
                ["ChooseAction"] = "Select grade and skin to preview cost, or click Repair.",
                ["RepairButton"] = "Batch Repair (TC)",
                ["RepairQuoteButton"] = "Repair Quote",
                ["RepairPreview"] = "Repair {0} blocks (cooling down: {1}). Cost: {2}",
                ["RepairDone"] = "Repaired {0} blocks (missing: {1}, cooling: {2}, skipped: {3}). Spent: {4}.",
                ["NoRepairBlocks"] = "No damaged owned blocks ready to repair (cooling down: {0}).",
                ["Collapse"] = "Collapse",
                ["Expand"] = "Building Menu",
                ["Wood"] = "Wood",
                ["Stone"] = "Stone",
                ["Metal"] = "Metal",
                ["Armored"] = "Armored",
                ["Vanilla"] = "Default",
                ["Locked"] = "Locked",
                ["ContainerColour"] = "Container colour",
                ["RandomColour"] = "Random",
                ["ChooseGrade"] = "Choose a grade first.",
                ["ChooseSkin"] = "Choose a skin first.",
                ["ChooseFirst"] = "Select a grade and skin first.",
                ["UpgradeButton"] = "Upgrade (TC)",
                ["ReskinButton"] = "Reskin Free",
                ["Preview"] = "Upgrade {0} blocks (cost: {1}) | Reskin {2} blocks (free).",
                ["PreparationExpired"] = "Preview expired; select again.",
                ["Preparing"] = "Scanning building...",
                ["PreparationBusy"] = "Scan already in progress.",
                ["BuildingChanged"] = "Building changed; try again.",
                ["BuildingTooLarge"] = "Building is too large to scan.",
                ["NoCost"] = "None",
                ["TooMany"] = "Building has {0} blocks, exceeding the limit of {1}.",
                ["NotOwned"] = "No eligible owned blocks found.",
                ["NoAccess"] = "You must be authorized and standing near this Tool Cupboard.",
                ["Busy"] = "This building already has a maintenance job running.",
                ["SkinUnavailable"] = "You do not own that building skin.",
                ["NoBlocks"] = "No eligible blocks to update.",
                ["Running"] = "Processing {0} blocks... keep the cupboard open.",
                ["Cancelled"] = "Maintenance stopped early. Completed {0} blocks.",
                ["AccessChanged"] = "Access or cupboard changed; job stopped after {0} blocks.",
                ["Error"] = "Operation failed; try again.",
                ["UpgradeDone"] = "Upgraded {0} blocks (missing: {1}, skipped: {2}). Spent: {3}.",
                ["ReskinDone"] = "Reskinned {0} blocks (skipped: {1}).",
                ["WoodItem"] = "Wood",
                ["StoneItem"] = "Stone",
                ["MetalItem"] = "Metal Frags",
                ["HqmItem"] = "HQM"
            };
            lang.RegisterMessages(defaultEn, this, "en");

            defaultZh = new Dictionary<string, string>
            {
                ["Title"] = "领地柜批量升级",
                ["MaintenanceTitle"] = "领地柜批量升级与维修",
                ["ChooseAction"] = "选择材质与皮肤查看消耗，或直接点击批量维修。",
                ["RepairButton"] = "批量维修（扣领地柜）",
                ["RepairQuoteButton"] = "维修报价",
                ["RepairPreview"] = "可维修 {0} 块（攻击冷却中 {1} 块），预计消耗：{2}",
                ["RepairDone"] = "维修完成：成功 {0} 块（缺料 {1}，冷却 {2}，跳过 {3}），消耗：{4}。",
                ["NoRepairBlocks"] = "当前没有可维修的己方受损建筑块（冷却中 {0} 块）。",
                ["Collapse"] = "收起",
                ["Expand"] = "建筑批量面板",
                ["Wood"] = "木头",
                ["Stone"] = "石头",
                ["Metal"] = "铁皮",
                ["Armored"] = "装甲",
                ["Vanilla"] = "原版",
                ["Locked"] = "未拥有",
                ["ContainerColour"] = "集装箱配色",
                ["RandomColour"] = "随机配色",
                ["ChooseGrade"] = "请先选择目标材质。",
                ["ChooseSkin"] = "请先选择目标皮肤。",
                ["ChooseFirst"] = "请先选择材质和皮肤。",
                ["UpgradeButton"] = "批量升级（扣领地柜）",
                ["ReskinButton"] = "免费换皮",
                ["Preview"] = "可升级 {0} 块（耗材：{1}）| 可换皮 {2} 块（免费）。",
                ["PreparationExpired"] = "预览已过期，请重新选择。",
                ["Preparing"] = "正在扫描建筑...",
                ["PreparationBusy"] = "正在扫描中，请稍候。",
                ["BuildingChanged"] = "建筑已变动，请重试。",
                ["BuildingTooLarge"] = "建筑实体过多，无法扫描。",
                ["NoCost"] = "无",
                ["TooMany"] = "当前建筑共 {0} 块，超出单次上限 {1} 块。",
                ["NotOwned"] = "未找到属于你或队友的可操作建筑块。",
                ["NoAccess"] = "需要领地柜权限且保持在领地柜附近。",
                ["Busy"] = "该建筑正在执行批量任务，请等待完成。",
                ["SkinUnavailable"] = "你尚未拥有该建筑皮肤。",
                ["NoBlocks"] = "没有需要变更的建筑块。",
                ["Running"] = "正在处理 {0} 块，请保持领地柜打开...",
                ["Cancelled"] = "任务已中断，已完成 {0} 块。",
                ["AccessChanged"] = "权限或领地柜状态变化，已完成 {0} 块后停止。",
                ["Error"] = "执行异常，请重试。",
                ["UpgradeDone"] = "升级完成：成功 {0} 块（缺料 {1}，跳过 {2}），消耗：{3}。",
                ["ReskinDone"] = "换皮完成：成功 {0} 块（跳过 {1}）。",
                ["WoodItem"] = "木头",
                ["StoneItem"] = "石头",
                ["MetalItem"] = "金属碎片",
                ["HqmItem"] = "高金"
            };

            lang.RegisterMessages(defaultZh, this, "zh-CN");
            lang.RegisterMessages(defaultZh, this, "zh");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string format = lang.GetMessage(key, this, player?.UserIDString);
            if (string.IsNullOrEmpty(format)) return key;
            if (args == null || args.Length == 0) return format;

            try
            {
                return string.Format(CultureInfo.InvariantCulture, format, args);
            }
            catch (FormatException)
            {
                Dictionary<string, string> fallbackMap = IsChinese(player) ? defaultZh : defaultEn;
                if (fallbackMap != null && fallbackMap.TryGetValue(key, out string fallback) && !string.IsNullOrEmpty(fallback))
                {
                    try
                    {
                        return string.Format(CultureInfo.InvariantCulture, fallback, args);
                    }
                    catch (FormatException) { }
                }
                return format;
            }
        }

        private bool IsChinese(BasePlayer player)
        {
            string code = player != null ? lang.GetLanguage(player.UserIDString) : "en";
            return !string.IsNullOrEmpty(code) && code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Lifecycle & Loot Hooks

        private void Init()
        {
            permission.RegisterPermission(PermissionUse, this);
        }

        private void Unload()
        {
            foreach (ActiveJob job in new List<ActiveJob>(jobsByPlayer.Values))
            {
                CancelJob(job, null);
            }
            foreach (ulong uid in new List<ulong>(uiStates.Keys))
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, PanelName);
            }
            uiStates.Clear();
            jobsByBuilding.Clear();
            jobsByPlayer.Clear();
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (player == null || player.IsNpc || !(entity is BuildingPrivlidge tc)) return;
            if (!permission.UserHasPermission(player.UserIDString, PermissionUse)) return;

            timer.Once(0.1f, () =>
            {
                if (player == null || !player.IsConnected || tc == null || tc.IsDestroyed) return;
                if (!HasAccess(player, tc, true)) return;

                if (!uiStates.TryGetValue(player.userID, out PlayerUiState state))
                {
                    state = new PlayerUiState { SelectedGrade = 2 };
                    uiStates[player.userID] = state;
                }
                state.Cupboard = tc;
                state.Notice = Msg(player, "ChooseAction");
                RenderPanel(player, state);
            });
        }

        private void OnPlayerLootEnd(PlayerLoot inventory)
        {
            BasePlayer player = inventory?.GetComponent<BasePlayer>();
            if (player == null) return;
            CloseUi(player);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            CloseUi(player);
        }

        private void CloseUi(BasePlayer player)
        {
            if (player == null) return;
            if (jobsByPlayer.TryGetValue(player.userID, out ActiveJob job))
            {
                CancelJob(job, Msg(player, "Cancelled", job.DoneCount));
            }
            if (uiStates.TryGetValue(player.userID, out PlayerUiState state))
            {
                state.Cupboard = null;
            }
            CuiHelper.DestroyUi(player, PanelName);
        }

        #endregion

        #region Chat & Console Commands

        [ChatCommand("tcupconfirm")]
        private void CmdChatUpgrade(BasePlayer player, string cmd, string[] args)
        {
            HandleRun(player, JobKind.Upgrade);
        }

        [ChatCommand("tcupskin")]
        private void CmdChatReskin(BasePlayer player, string cmd, string[] args)
        {
            HandleRun(player, JobKind.Reskin);
        }

        [ConsoleCommand("tcbatchupgrade.toggle")]
        private void CmdToggle(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!TryGetUiContext(player, out PlayerUiState state, out _)) return;
            state.Collapsed = !state.Collapsed;
            RenderPanel(player, state);
        }

        [ConsoleCommand("tcbatchupgrade.grade")]
        private void CmdGrade(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!TryGetUiContext(player, out PlayerUiState state, out BuildingPrivlidge tc)) return;

            int grade = arg.GetInt(0, 0);
            if (grade < 1 || grade > 4) return;

            state.SelectedGrade = grade;
            state.SelectedSkin = 0UL;
            state.HasSelection = true;
            state.Notice = BuildUpgradePreview(player, tc, (BuildingGrade.Enum)grade, 0UL, state.SelectedColour);
            RenderPanel(player, state);
        }

        [ConsoleCommand("tcbatchupgrade.select")]
        private void CmdSelect(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!TryGetUiContext(player, out PlayerUiState state, out BuildingPrivlidge tc)) return;

            int grade = arg.GetInt(0, 0);
            ulong skin = arg.GetULong(1, 0UL);
            if (grade < 1 || grade > 4) return;

            if (!IsValidConfiguredSkin(grade, skin))
            {
                state.Notice = Msg(player, "SkinUnavailable");
                RenderPanel(player, state);
                return;
            }
            if (!PlayerOwnsSkin(player, skin))
            {
                state.Notice = Msg(player, "SkinUnavailable");
                RenderPanel(player, state);
                return;
            }

            state.SelectedGrade = grade;
            state.SelectedSkin = skin;
            state.HasSelection = true;
            state.Notice = BuildUpgradePreview(player, tc, (BuildingGrade.Enum)grade, skin, state.SelectedColour);
            RenderPanel(player, state);
        }

        [ConsoleCommand("tcbatchupgrade.colour")]
        private void CmdColour(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!TryGetUiContext(player, out PlayerUiState state, out BuildingPrivlidge tc)) return;
            if (!state.HasSelection || state.SelectedGrade != 3 || state.SelectedSkin != ContainerSkinId) return;

            uint colour = arg.GetUInt(0, 0U);
            if (colour > 16U) return;

            state.SelectedColour = colour;
            state.Notice = BuildUpgradePreview(player, tc, BuildingGrade.Enum.Metal, ContainerSkinId, colour);
            RenderPanel(player, state);
        }

        [ConsoleCommand("tcbatchupgrade.run")]
        private void CmdRun(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !arg.HasArgs(1)) return;
            string action = arg.GetString(0).ToLowerInvariant();

            switch (action)
            {
                case "upgrade":
                    HandleRun(player, JobKind.Upgrade);
                    break;
                case "skin":
                    HandleRun(player, JobKind.Reskin);
                    break;
                case "repair":
                    HandleRun(player, JobKind.Repair);
                    break;
                case "repairquote":
                    if (TryGetUiContext(player, out PlayerUiState state, out BuildingPrivlidge tc))
                    {
                        state.Notice = BuildRepairPreview(player, tc);
                        RenderPanel(player, state);
                    }
                    break;
            }
        }

        #endregion

        #region Preview & Batch Execution (Zero Harmony, Snapshot-Based)

        private string BuildUpgradePreview(BasePlayer player, BuildingPrivlidge tc, BuildingGrade.Enum targetGrade, ulong skin, uint colour)
        {
            if (!TrySnapshotBlocks(tc, out BuildingManager.Building building, out List<BuildingBlock> blocks, out string errKey, out int rawCount))
            {
                return errKey == "TooMany" ? Msg(player, "TooMany", rawCount, settings.MaxBlocksPerBuilding) : Msg(player, errKey);
            }

            HashSet<ulong> team = GetAllowedOwners(player);
            int upgradeCount = 0;
            int reskinCount = 0;
            var costs = new Dictionary<int, int>();

            for (int i = 0; i < blocks.Count; i++)
            {
                BuildingBlock block = blocks[i];
                if (!IsBlockEligibleOwner(block, building, tc, team)) continue;

                if (IsUpgradeEligible(block, targetGrade, skin))
                {
                    upgradeCount++;
                    AccumulateCost(costs, block.blockDefinition.GetGrade(targetGrade, skin)?.CostToBuild());
                }
                else if (IsReskinEligible(block, targetGrade, skin, colour))
                {
                    reskinCount++;
                }
            }

            if (upgradeCount == 0 && reskinCount == 0)
            {
                return Msg(player, "NoBlocks");
            }

            return Msg(player, "Preview", upgradeCount, FormatCosts(player, costs), reskinCount);
        }

        private string BuildRepairPreview(BasePlayer player, BuildingPrivlidge tc)
        {
            if (!TrySnapshotBlocks(tc, out BuildingManager.Building building, out List<BuildingBlock> blocks, out string errKey, out int rawCount))
            {
                return errKey == "TooMany" ? Msg(player, "TooMany", rawCount, settings.MaxBlocksPerBuilding) : Msg(player, errKey);
            }

            HashSet<ulong> team = GetAllowedOwners(player);
            int repairCount = 0;
            int coolingCount = 0;
            var costs = new Dictionary<int, int>();

            for (int i = 0; i < blocks.Count; i++)
            {
                BuildingBlock block = blocks[i];
                if (!IsBlockEligibleOwner(block, building, tc, team)) continue;
                if (!IsRepairDamaged(block)) continue;

                if (IsRepairCoolingDown(block))
                {
                    coolingCount++;
                    continue;
                }

                repairCount++;
                AccumulateCost(costs, GetRepairCostList(block));
            }

            if (repairCount == 0)
            {
                return Msg(player, "NoRepairBlocks", coolingCount);
            }

            return Msg(player, "RepairPreview", repairCount, coolingCount, FormatCosts(player, costs));
        }

        private void HandleRun(BasePlayer player, JobKind kind)
        {
            if (!TryGetUiContext(player, out PlayerUiState state, out BuildingPrivlidge tc)) return;

            if (jobsByPlayer.ContainsKey(player.userID))
            {
                state.Notice = Msg(player, "Busy");
                RenderPanel(player, state);
                return;
            }

            BuildingGrade.Enum targetGrade = (BuildingGrade.Enum)state.SelectedGrade;
            ulong targetSkin = state.SelectedSkin;
            uint targetColour = state.SelectedColour;

            if (kind != JobKind.Repair)
            {
                if (!state.HasSelection)
                {
                    state.Notice = Msg(player, "ChooseFirst");
                    RenderPanel(player, state);
                    return;
                }
                if (!IsValidConfiguredSkin(state.SelectedGrade, targetSkin) || !PlayerOwnsSkin(player, targetSkin))
                {
                    state.Notice = Msg(player, "SkinUnavailable");
                    RenderPanel(player, state);
                    return;
                }
            }

            if (!TrySnapshotBlocks(tc, out BuildingManager.Building building, out List<BuildingBlock> blocks, out string errKey, out int rawCount))
            {
                state.Notice = errKey == "TooMany" ? Msg(player, "TooMany", rawCount, settings.MaxBlocksPerBuilding) : Msg(player, errKey);
                RenderPanel(player, state);
                return;
            }

            if (jobsByBuilding.ContainsKey(building.ID))
            {
                state.Notice = Msg(player, "Busy");
                RenderPanel(player, state);
                return;
            }

            HashSet<ulong> team = GetAllowedOwners(player);
            var eligible = new List<BuildingBlock>();
            int coolingCount = 0;

            for (int i = 0; i < blocks.Count; i++)
            {
                BuildingBlock block = blocks[i];
                if (!IsBlockEligibleOwner(block, building, tc, team)) continue;

                if (kind == JobKind.Repair)
                {
                    if (!IsRepairDamaged(block)) continue;
                    if (IsRepairCoolingDown(block))
                    {
                        coolingCount++;
                        continue;
                    }
                    eligible.Add(block);
                    continue;
                }

                bool match = kind == JobKind.Upgrade
                    ? IsUpgradeEligible(block, targetGrade, targetSkin)
                    : IsReskinEligible(block, targetGrade, targetSkin, targetColour);

                if (match) eligible.Add(block);
            }

            if (eligible.Count == 0)
            {
                state.Notice = kind == JobKind.Repair ? Msg(player, "NoRepairBlocks", coolingCount) : Msg(player, "NoBlocks");
                RenderPanel(player, state);
                return;
            }

            eligible.Sort((a, b) =>
            {
                int cmp = a.transform.position.x.CompareTo(b.transform.position.x);
                return cmp != 0 ? cmp : a.transform.position.z.CompareTo(b.transform.position.z);
            });

            var job = new ActiveJob
            {
                Player = player,
                Cupboard = tc,
                BuildingId = building.ID,
                Kind = kind,
                TargetGrade = targetGrade,
                TargetSkin = targetSkin,
                TargetColour = targetColour,
                TotalCount = eligible.Count,
                CoolingDown = coolingCount,
                Queue = new Queue<BuildingBlock>(eligible)
            };

            jobsByBuilding[building.ID] = job;
            jobsByPlayer[player.userID] = job;
            job.StepTimer = timer.Every(settings.BatchDelaySeconds, () => StepJob(job));
            StepJob(job);

            if (jobsByPlayer.TryGetValue(player.userID, out ActiveJob stillRunning) && ReferenceEquals(stillRunning, job))
            {
                state.Notice = Msg(player, "Running", job.TotalCount);
                RenderPanel(player, state);
            }
        }

        private void StepJob(ActiveJob job)
        {
            if (job == null) return;

            if (!HasAccess(job.Player, job.Cupboard, true))
            {
                CancelJob(job, Msg(job.Player, "AccessChanged", job.DoneCount));
                return;
            }

            BuildingManager.Building building = job.Cupboard.GetBuilding();
            if (building == null || building.ID != job.BuildingId || !ReferenceEquals(building.GetDominatingBuildingPrivilege(), job.Cupboard))
            {
                CancelJob(job, Msg(job.Player, "BuildingChanged"));
                return;
            }

            HashSet<ulong> team = GetAllowedOwners(job.Player);
            int processed = 0;

            while (processed < settings.BlocksPerBatch && job.Queue.Count > 0)
            {
                BuildingBlock block = job.Queue.Dequeue();
                processed++;

                if (!IsBlockEligibleOwner(block, building, job.Cupboard, team))
                {
                    job.Skipped++;
                    continue;
                }

                if (job.Kind == JobKind.Upgrade)
                {
                    ProcessUpgradeBlock(job, block);
                }
                else if (job.Kind == JobKind.Reskin)
                {
                    ProcessReskinBlock(job, block);
                }
                else
                {
                    ProcessRepairBlock(job, block);
                }
            }

            if (job.Queue.Count == 0)
            {
                FinishJob(job);
            }
        }

        private void ProcessUpgradeBlock(ActiveJob job, BuildingBlock block)
        {
            if (!IsUpgradeEligible(block, job.TargetGrade, job.TargetSkin))
            {
                job.Skipped++;
                return;
            }

            if (Interface.CallHook("OnStructureUpgrade", block, job.Player, job.TargetGrade, job.TargetSkin) != null)
            {
                job.Skipped++;
                return;
            }

            List<ItemAmount> costList = block.blockDefinition.GetGrade(job.TargetGrade, job.TargetSkin)?.CostToBuild();
            Dictionary<int, int> cost = ToCostMap(costList);
            if (!CanCupboardPay(job.Cupboard, cost))
            {
                job.MissingMaterials++;
                return;
            }

            var escrow = new List<Item>();
            if (!TakeFromCupboard(job.Cupboard, cost, escrow))
            {
                RefundEscrow(job.Cupboard, escrow);
                job.MissingMaterials++;
                return;
            }

            try
            {
                uint colour = job.TargetSkin == ContainerSkinId ? PickContainerColour(job.TargetColour, 0U) : 0U;
                block.ChangeGradeAndSkin(job.TargetGrade, job.TargetSkin, false, true);
                if (colour != 0U) block.SetCustomColour(colour);
                block.SetHealthToMax();
                block.ResetUpkeepTime();
                block.SendNetworkUpdateImmediate();
                DestroyEscrow(escrow);
                AddCostMap(job.SpentCosts, cost);
                job.DoneCount++;
            }
            catch (Exception ex)
            {
                PrintWarning("TcBatchUpgrade upgrade block error: " + ex.Message);
                RefundEscrow(job.Cupboard, escrow);
                job.Skipped++;
            }
        }

        private void ProcessReskinBlock(ActiveJob job, BuildingBlock block)
        {
            if (!IsReskinEligible(block, job.TargetGrade, job.TargetSkin, job.TargetColour))
            {
                job.Skipped++;
                return;
            }

            uint colour = job.TargetSkin == ContainerSkinId ? PickContainerColour(job.TargetColour, block.customColour) : 0U;
            block.ChangeGradeAndSkin(job.TargetGrade, job.TargetSkin, false, true);
            if (job.TargetSkin == ContainerSkinId)
            {
                block.SetCustomColour(colour);
            }
            block.SendNetworkUpdateImmediate();
            job.DoneCount++;
        }

        private void ProcessRepairBlock(ActiveJob job, BuildingBlock block)
        {
            if (!IsRepairDamaged(block))
            {
                job.Skipped++;
                return;
            }
            if (IsRepairCoolingDown(block))
            {
                job.CoolingDown++;
                return;
            }

            if (Interface.CallHook("OnStructureRepair", block, job.Player) != null)
            {
                job.Skipped++;
                return;
            }

            Dictionary<int, int> cost = ToCostMap(GetRepairCostList(block));
            if (!CanCupboardPay(job.Cupboard, cost))
            {
                job.MissingMaterials++;
                return;
            }

            var escrow = new List<Item>();
            if (!TakeFromCupboard(job.Cupboard, cost, escrow))
            {
                RefundEscrow(job.Cupboard, escrow);
                job.MissingMaterials++;
                return;
            }

            try
            {
                block.health = block.MaxHealth();
                block.SendNetworkUpdateImmediate();
                DestroyEscrow(escrow);
                AddCostMap(job.SpentCosts, cost);
                job.DoneCount++;
            }
            catch (Exception ex)
            {
                PrintWarning("TcBatchUpgrade repair block error: " + ex.Message);
                RefundEscrow(job.Cupboard, escrow);
                job.Skipped++;
            }
        }

        private void FinishJob(ActiveJob job)
        {
            ReleaseJob(job);
            if (job == null) return;

            string summary;
            if (job.Kind == JobKind.Upgrade)
            {
                summary = Msg(job.Player, "UpgradeDone", job.DoneCount, job.MissingMaterials, job.Skipped, FormatCosts(job.Player, job.SpentCosts));
            }
            else if (job.Kind == JobKind.Reskin)
            {
                summary = Msg(job.Player, "ReskinDone", job.DoneCount, job.Skipped);
            }
            else
            {
                summary = Msg(job.Player, "RepairDone", job.DoneCount, job.MissingMaterials, job.CoolingDown, job.Skipped, FormatCosts(job.Player, job.SpentCosts));
            }

            NotifyJobResult(job, summary);
        }

        private void CancelJob(ActiveJob job, string notice)
        {
            ReleaseJob(job);
            NotifyJobResult(job, notice);
        }

        private void ReleaseJob(ActiveJob job)
        {
            if (job == null) return;
            job.StepTimer?.Destroy();
            job.StepTimer = null;

            if (jobsByBuilding.TryGetValue(job.BuildingId, out ActiveJob buildingJob) && ReferenceEquals(buildingJob, job))
            {
                jobsByBuilding.Remove(job.BuildingId);
            }
            if (job.Player != null && jobsByPlayer.TryGetValue(job.Player.userID, out ActiveJob playerJob) && ReferenceEquals(playerJob, job))
            {
                jobsByPlayer.Remove(job.Player.userID);
            }
        }

        private void NotifyJobResult(ActiveJob job, string notice)
        {
            if (job?.Player == null || string.IsNullOrEmpty(notice)) return;
            SendReply(job.Player, notice);
            if (uiStates.TryGetValue(job.Player.userID, out PlayerUiState state) && state.Cupboard == job.Cupboard)
            {
                state.Notice = notice;
                if (HasAccess(job.Player, job.Cupboard, true)) RenderPanel(job.Player, state);
            }
        }

        #endregion

        #region CUI Rendering

        private void RenderPanel(BasePlayer player, PlayerUiState state)
        {
            if (player == null || !player.IsConnected || state == null) return;
            CuiHelper.DestroyUi(player, PanelName);

            var container = new CuiElementContainer();

            if (state.Collapsed)
            {
                container.Add(new CuiButton
                {
                    Button = { Color = "0.08 0.12 0.16 0.94", Command = "tcbatchupgrade.toggle" },
                    RectTransform = { AnchorMin = "0.02 0.86", AnchorMax = "0.20 0.92" },
                    Text = { Text = Msg(player, "Expand"), FontSize = 14, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
                }, "Overlay", PanelName);
                CuiHelper.AddUi(player, container);
                return;
            }

            bool containerGrade = state.SelectedGrade == 3;
            bool showColours = containerGrade && state.HasSelection && state.SelectedSkin == ContainerSkinId;
            bool zh = IsChinese(player);

            container.Add(new CuiPanel
            {
                Image = { Color = "0.08 0.12 0.16 0.94" },
                RectTransform = { AnchorMin = containerGrade ? "0.02 0.32" : "0.02 0.50", AnchorMax = "0.315 0.92" },
                CursorEnabled = true
            }, "Overlay", PanelName);

            container.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "MaintenanceTitle"), FontSize = 16, Align = TextAnchor.MiddleLeft, Color = "1 1 1 1" },
                RectTransform = { AnchorMin = "0.02 0.86", AnchorMax = "0.80 0.98" }
            }, PanelName);

            container.Add(new CuiButton
            {
                Button = { Color = "0.24 0.32 0.38 1", Command = "tcbatchupgrade.toggle" },
                RectTransform = { AnchorMin = "0.82 0.88", AnchorMax = "0.98 0.97" },
                Text = { Text = Msg(player, "Collapse"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
            }, PanelName);

            // 4 Grade buttons
            string[] gradeKeys = { "Wood", "Stone", "Metal", "Armored" };
            for (int g = 1; g <= 4; g++)
            {
                float left = 0.03f + (g - 1) * 0.245f;
                string color = state.SelectedGrade == g ? "0.36 0.55 0.42 1" : "0.20 0.42 0.35 1";
                container.Add(new CuiButton
                {
                    Button = { Color = color, Command = "tcbatchupgrade.grade " + g },
                    RectTransform = { AnchorMin = $"{left:0.###} 0.72", AnchorMax = $"{left + 0.23f:0.###} 0.84" },
                    Text = { Text = Msg(player, gradeKeys[g - 1]), FontSize = 16, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
                }, PanelName);
            }

            // Skin grid (Default + configured skins for selected grade)
            var skinList = new List<SkinOption> { new SkinOption { Id = 0UL, Name = Msg(player, "Vanilla"), NameZh = Msg(player, "Vanilla") } };
            if (settings.Skins.TryGetValue(state.SelectedGrade.ToString(CultureInfo.InvariantCulture), out List<SkinOption> cfgSkins) && cfgSkins != null)
            {
                skinList.AddRange(cfgSkins);
            }

            float skinHeight = containerGrade ? 0.08f : 0.14f;
            float skinTopBase = containerGrade ? 0.70f : 0.68f;
            for (int i = 0; i < skinList.Count && i < 8; i++)
            {
                SkinOption opt = skinList[i];
                int row = i / 4;
                int col = i % 4;
                float left = 0.03f + col * 0.245f;
                float top = skinTopBase - row * 0.16f;
                float bottom = top - skinHeight;

                bool owned = PlayerOwnsSkin(player, opt.Id);
                bool selected = state.HasSelection && state.SelectedSkin == opt.Id;
                string btnColor = selected ? "0.52 0.48 0.24 1" : (owned ? "0.32 0.38 0.54 1" : "0.25 0.25 0.25 1");
                string label = zh && !string.IsNullOrEmpty(opt.NameZh) ? opt.NameZh : opt.Name;
                if (!owned) label += "\n(" + Msg(player, "Locked") + ")";

                container.Add(new CuiButton
                {
                    Button = { Color = btnColor, Command = $"tcbatchupgrade.select {state.SelectedGrade} {opt.Id}" },
                    RectTransform = { AnchorMin = $"{left:0.###} {bottom:0.###}", AnchorMax = $"{left + 0.23f:0.###} {top:0.###}" },
                    Text = { Text = label, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
                }, PanelName);
            }

            // Shipping Container 16-colour picker
            if (showColours)
            {
                container.Add(new CuiLabel
                {
                    Text = { Text = Msg(player, "ContainerColour"), FontSize = 11, Align = TextAnchor.MiddleLeft, Color = "0.9 0.9 0.9 1" },
                    RectTransform = { AnchorMin = "0.03 0.56", AnchorMax = "0.48 0.60" }
                }, PanelName);

                container.Add(new CuiButton
                {
                    Button = { Color = state.SelectedColour == 0U ? "0.36 0.55 0.42 1" : "0.30 0.38 0.57 1", Command = "tcbatchupgrade.colour 0" },
                    RectTransform = { AnchorMin = "0.52 0.56", AnchorMax = "0.97 0.60" },
                    Text = { Text = Msg(player, "RandomColour"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
                }, PanelName);

                for (int i = 0; i < ContainerColours.Length; i++)
                {
                    ColourInfo c = ContainerColours[i];
                    int row = i / 4;
                    int col = i % 4;
                    float left = 0.03f + col * 0.245f;
                    float top = 0.54f - row * 0.055f;
                    string label = (state.SelectedColour == c.Id ? "✓ " : string.Empty) + (zh ? c.Zh : c.En);

                    container.Add(new CuiButton
                    {
                        Button = { Color = c.Rgba, Command = "tcbatchupgrade.colour " + c.Id },
                        RectTransform = { AnchorMin = $"{left:0.###} {top - 0.05f:0.###}", AnchorMax = $"{left + 0.23f:0.###} {top:0.###}" },
                        Text = { Text = label, FontSize = 10, Align = TextAnchor.MiddleCenter, Color = c.LightText ? "1 1 1 1" : "0.08 0.08 0.08 1" }
                    }, PanelName);
                }
            }

            // Status / notice label
            container.Add(new CuiLabel
            {
                Text = { Text = state.Notice ?? Msg(player, "ChooseAction"), FontSize = 11, Align = TextAnchor.MiddleLeft, Color = "0.95 0.90 0.72 1" },
                RectTransform = { AnchorMin = containerGrade ? "0.03 0.22" : "0.03 0.24", AnchorMax = containerGrade ? "0.97 0.32" : "0.97 0.39" }
            }, PanelName);

            // Action buttons
            string actionTop = containerGrade ? "0.21" : "0.23";
            container.Add(new CuiButton
            {
                Button = { Color = "0.20 0.48 0.34 1", Command = "tcbatchupgrade.run upgrade" },
                RectTransform = { AnchorMin = "0.03 0.12", AnchorMax = "0.48 " + actionTop },
                Text = { Text = Msg(player, "UpgradeButton"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
            }, PanelName);

            container.Add(new CuiButton
            {
                Button = { Color = "0.30 0.38 0.57 1", Command = "tcbatchupgrade.run skin" },
                RectTransform = { AnchorMin = "0.52 0.12", AnchorMax = "0.97 " + actionTop },
                Text = { Text = Msg(player, "ReskinButton"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
            }, PanelName);

            container.Add(new CuiButton
            {
                Button = { Color = "0.45 0.34 0.17 1", Command = "tcbatchupgrade.run repair" },
                RectTransform = { AnchorMin = "0.03 0.02", AnchorMax = "0.69 0.10" },
                Text = { Text = Msg(player, "RepairButton"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
            }, PanelName);

            container.Add(new CuiButton
            {
                Button = { Color = "0.24 0.32 0.38 1", Command = "tcbatchupgrade.run repairquote" },
                RectTransform = { AnchorMin = "0.72 0.02", AnchorMax = "0.97 0.10" },
                Text = { Text = Msg(player, "RepairQuoteButton"), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
            }, PanelName);

            CuiHelper.AddUi(player, container);
        }

        #endregion

        #region Helpers

        private bool TryGetUiContext(BasePlayer player, out PlayerUiState state, out BuildingPrivlidge tc)
        {
            state = null;
            tc = null;
            if (player == null || !player.IsConnected) return false;
            if (!uiStates.TryGetValue(player.userID, out state) || state.Cupboard == null)
            {
                tc = player.inventory?.loot?.entitySource as BuildingPrivlidge;
                if (tc == null) return false;
                state = new PlayerUiState { Cupboard = tc, SelectedGrade = 2 };
                uiStates[player.userID] = state;
            }
            tc = state.Cupboard;
            if (!HasAccess(player, tc, true))
            {
                SendReply(player, Msg(player, "NoAccess"));
                CloseUi(player);
                return false;
            }
            return true;
        }

        private bool HasAccess(BasePlayer player, BuildingPrivlidge tc, bool requireLoot)
        {
            if (player == null || !player.IsConnected || player.IsDead() || tc == null || tc.IsDestroyed) return false;
            if (!permission.UserHasPermission(player.UserIDString, PermissionUse)) return false;
            if (!tc.IsAuthed(player) || !player.CanBuild()) return false;
            if (Vector3.Distance(player.transform.position, tc.transform.position) > settings.MaxDistanceFromCupboard) return false;
            if (requireLoot && !ReferenceEquals(player.inventory?.loot?.entitySource, tc)) return false;
            return true;
        }

        private bool TrySnapshotBlocks(BuildingPrivlidge tc, out BuildingManager.Building building, out List<BuildingBlock> blocks, out string errKey, out int rawBlockCount)
        {
            building = tc?.GetBuilding();
            blocks = new List<BuildingBlock>();
            errKey = "BuildingChanged";
            rawBlockCount = 0;

            if (building == null || !ReferenceEquals(building.GetDominatingBuildingPrivilege(), tc) || building.decayEntities == null)
            {
                return false;
            }
            if (building.decayEntities.Count > MaxScanEntities)
            {
                errKey = "BuildingTooLarge";
                return false;
            }

            foreach (DecayEntity entity in building.decayEntities)
            {
                if (entity is BuildingBlock block && !block.IsDestroyed)
                {
                    blocks.Add(block);
                }
            }

            rawBlockCount = blocks.Count;
            if (rawBlockCount > settings.MaxBlocksPerBuilding)
            {
                errKey = "TooMany";
                return false;
            }
            return true;
        }

        private HashSet<ulong> GetAllowedOwners(BasePlayer player)
        {
            var set = new HashSet<ulong> { player.userID };
            if (settings.AllowNativeTeamBlocks)
            {
                RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(player.userID);
                if (team?.members != null)
                {
                    foreach (ulong id in team.members) if (id != 0UL) set.Add(id);
                }
            }
            return set;
        }

        private static bool IsBlockEligibleOwner(BuildingBlock block, BuildingManager.Building building, BuildingPrivlidge tc, HashSet<ulong> allowedOwners)
        {
            if (block == null || block.IsDestroyed || block.OwnerID == 0UL || !allowedOwners.Contains(block.OwnerID)) return false;
            if (block.GetBuilding() != building) return false;
            return ReferenceEquals(block.GetBuildingPrivilege(), tc);
        }

        private static bool IsUpgradeEligible(BuildingBlock block, BuildingGrade.Enum targetGrade, ulong skin)
        {
            if (block.grade >= targetGrade) return false;
            ConstructionGrade grade = block.blockDefinition?.GetGrade(targetGrade, skin);
            return grade != null && grade.gradeBase.type == targetGrade && grade.gradeBase.skin == skin;
        }

        private static bool IsReskinEligible(BuildingBlock block, BuildingGrade.Enum targetGrade, ulong skin, uint colour)
        {
            if (block.grade != targetGrade) return false;
            ConstructionGrade grade = block.blockDefinition?.GetGrade(targetGrade, skin);
            if (grade == null || grade.gradeBase.type != targetGrade || grade.gradeBase.skin != skin) return false;

            if (block.skinID != skin) return true;
            if (skin == ContainerSkinId)
            {
                return colour == 0U || block.customColour != colour;
            }
            return false;
        }

        private static bool IsRepairDamaged(BuildingBlock block)
        {
            return block.repair.enabled && block.Health() > 0f && block.Health() < block.MaxHealth();
        }

        private static bool IsRepairCoolingDown(BuildingBlock block)
        {
            return block.SecondsSinceAttacked <= block.GetDamageRepairCooldown();
        }

        private static List<ItemAmount> GetRepairCostList(BuildingBlock block)
        {
            float missingFrac = (block.MaxHealth() - block.Health()) / Mathf.Max(1f, block.MaxHealth());
            return block.RepairCost(missingFrac);
        }

        private bool IsValidConfiguredSkin(int grade, ulong skin)
        {
            if (skin == 0UL) return true;
            if (!settings.Skins.TryGetValue(grade.ToString(CultureInfo.InvariantCulture), out List<SkinOption> list) || list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && list[i].Id == skin) return true;
            }
            return false;
        }

        private static bool PlayerOwnsSkin(BasePlayer player, ulong skin)
        {
            if (skin == 0UL) return true;
            return player?.blueprints != null && player.blueprints.CheckSkinOwnership((int)skin, player);
        }

        private static uint PickContainerColour(uint requested, uint previous)
        {
            if (requested >= 1U && requested <= 16U) return requested;
            if (previous >= 1U && previous <= 16U)
            {
                uint roll = (uint)UnityEngine.Random.Range(1, 16);
                return roll >= previous ? roll + 1U : roll;
            }
            return (uint)UnityEngine.Random.Range(1, 17);
        }

        private static void AccumulateCost(Dictionary<int, int> totals, List<ItemAmount> amounts)
        {
            if (amounts == null) return;
            for (int i = 0; i < amounts.Count; i++)
            {
                ItemAmount ia = amounts[i];
                if (ia?.itemDef == null) continue;
                int need = Mathf.CeilToInt(ia.amount);
                if (need <= 0) continue;
                totals.TryGetValue(ia.itemDef.itemid, out int cur);
                totals[ia.itemDef.itemid] = cur + need;
            }
        }

        private static Dictionary<int, int> ToCostMap(List<ItemAmount> amounts)
        {
            var map = new Dictionary<int, int>();
            AccumulateCost(map, amounts);
            return map;
        }

        private static void AddCostMap(Dictionary<int, int> totals, Dictionary<int, int> delta)
        {
            if (totals == null || delta == null) return;
            foreach (KeyValuePair<int, int> pair in delta)
            {
                if (pair.Value <= 0) continue;
                totals.TryGetValue(pair.Key, out int cur);
                totals[pair.Key] = cur + pair.Value;
            }
        }

        private static bool CanCupboardPay(BuildingPrivlidge tc, Dictionary<int, int> cost)
        {
            if (tc?.inventory == null) return false;
            foreach (KeyValuePair<int, int> pair in cost)
            {
                if (tc.inventory.GetAmount(pair.Key, false) < pair.Value) return false;
            }
            return true;
        }

        private static bool TakeFromCupboard(BuildingPrivlidge tc, Dictionary<int, int> cost, List<Item> escrow)
        {
            if (tc?.inventory == null) return false;
            foreach (KeyValuePair<int, int> pair in cost)
            {
                int taken = tc.inventory.Take(escrow, pair.Key, pair.Value);
                if (taken < pair.Value) return false;
            }
            return true;
        }

        private static void DestroyEscrow(List<Item> escrow)
        {
            for (int i = 0; i < escrow.Count; i++)
            {
                escrow[i]?.Remove();
            }
            ItemManager.DoRemoves();
            escrow.Clear();
        }

        private static void RefundEscrow(BuildingPrivlidge tc, List<Item> escrow)
        {
            Vector3 dropPos = tc != null ? tc.transform.position + Vector3.up : Vector3.zero;
            for (int i = 0; i < escrow.Count; i++)
            {
                Item item = escrow[i];
                if (item == null) continue;
                if (tc == null || tc.IsDestroyed || tc.inventory == null || !item.MoveToContainer(tc.inventory))
                {
                    item.Drop(dropPos, Vector3.up * 0.5f);
                }
            }
            escrow.Clear();
        }

        private string FormatCosts(BasePlayer player, Dictionary<int, int> costs)
        {
            if (costs == null || costs.Count == 0) return Msg(player, "NoCost");
            var parts = new List<string>();
            foreach (KeyValuePair<int, int> pair in costs)
            {
                ItemDefinition def = ItemManager.FindItemDefinition(pair.Key);
                string label;
                switch (def?.shortname)
                {
                    case "wood": label = Msg(player, "WoodItem"); break;
                    case "stones": label = Msg(player, "StoneItem"); break;
                    case "metal.fragments": label = Msg(player, "MetalItem"); break;
                    case "metal.refined": label = Msg(player, "HqmItem"); break;
                    default: label = def?.displayName?.english ?? pair.Key.ToString(CultureInfo.InvariantCulture); break;
                }
                parts.Add($"{label} x{pair.Value}");
            }
            return string.Join(", ", parts);
        }

        #endregion
    }
}
