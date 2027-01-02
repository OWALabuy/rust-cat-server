using System;
using System.Collections.Generic;
using System.Globalization;
using Oxide.Core;
using Oxide.Core.Plugins;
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
        private const float CommandCooldownSeconds = 0.25f;

        [PluginReference] private Plugin CatRaidMe;

        private PluginConfig settings;
        private readonly Dictionary<ulong, PlayerUiState> uiStates = new Dictionary<ulong, PlayerUiState>();
        private readonly Dictionary<ulong, float> commandCooldowns = new Dictionary<ulong, float>();
        private readonly Dictionary<uint, ActiveJob> jobsByBuilding = new Dictionary<uint, ActiveJob>();
        private readonly Dictionary<ulong, ActiveJob> jobsByPlayer = new Dictionary<ulong, ActiveJob>();

        private struct ColourInfo
        {
            public readonly uint Id;
            public readonly string En;
            public readonly string Zh;
            public readonly string Ru;
            public readonly string Rgba;
            public readonly bool LightText;

            public ColourInfo(uint id, string en, string zh, string ru, string rgba, bool lightText)
            {
                Id = id;
                En = en;
                Zh = zh;
                Ru = ru;
                Rgba = rgba;
                LightText = lightText;
            }
        }

        private static readonly ColourInfo[] ContainerColours =
        {
            new ColourInfo(1,  "Light blue",  "浅蓝", "Голубой", "0.376 0.557 0.749 1", true),
            new ColourInfo(2,  "Light green", "浅绿", "Салатовый", "0.455 0.718 0.353 1", true),
            new ColourInfo(3,  "Purple",      "紫色", "Фиолетовый", "0.573 0.290 0.831 1", true),
            new ColourInfo(4,  "Dark red",    "暗红", "Тёмно-красный", "0.420 0.173 0.114 1", true),
            new ColourInfo(5,  "Orange",      "橙色", "Оранжевый", "0.820 0.455 0.141 1", true),
            new ColourInfo(6,  "White",       "白色", "Белый", "0.867 0.867 0.867 1", false),
            new ColourInfo(7,  "Black",       "黑色", "Чёрный", "0.204 0.188 0.176 1", true),
            new ColourInfo(8,  "Brown",       "棕色", "Коричневый", "0.400 0.329 0.275 1", true),
            new ColourInfo(9,  "Dark blue",   "深蓝", "Тёмно-синий", "0.196 0.224 0.333 1", true),
            new ColourInfo(10, "Dark green",  "深绿", "Тёмно-зелёный", "0.243 0.345 0.200 1", true),
            new ColourInfo(11, "Red",         "红色", "Красный", "0.729 0.294 0.188 1", true),
            new ColourInfo(12, "Beige",       "米色", "Бежевый", "0.780 0.529 0.392 1", false),
            new ColourInfo(13, "Yellow",      "黄色", "Жёлтый", "0.843 0.663 0.224 1", false),
            new ColourInfo(14, "Dark gray",   "深灰", "Тёмно-серый", "0.341 0.325 0.314 1", true),
            new ColourInfo(15, "Teal",        "蓝绿", "Бирюзовый", "0.212 0.341 0.376 1", true),
            new ColourInfo(16, "Light gray",  "浅灰", "Светло-серый", "0.663 0.608 0.565 1", false)
        };

        #region Config & Models

        private sealed class SkinOption
        {
            public string Name = string.Empty;
            public string NameZh = string.Empty;
            public string NameRu = string.Empty;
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
                    new SkinOption { Name = "Legacy Wood", NameZh = "古代木刻", NameRu = "Резное дерево", Id = 10232 }
                },
                ["2"] = new List<SkinOption>
                {
                    new SkinOption { Name = "Adobe", NameZh = "土坯", NameRu = "Саман", Id = 10220 },
                    new SkinOption { Name = "Brick", NameZh = "砖墙", NameRu = "Кирпич", Id = 10223 },
                    new SkinOption { Name = "Brutalist", NameZh = "粗野主义", NameRu = "Брутализм", Id = 10225 },
                    new SkinOption { Name = "Jungle", NameZh = "丛林", NameRu = "Джунгли", Id = 10326 },
                    new SkinOption { Name = "Crypt", NameZh = "墓穴", NameRu = "Склеп", Id = 10472 }
                },
                ["3"] = new List<SkinOption>
                {
                    new SkinOption { Name = "Shipping Container", NameZh = "集装箱", NameRu = "Контейнер", Id = 10221 }
                },
                ["4"] = new List<SkinOption>
                {
                    new SkinOption { Name = "Space Station", NameZh = "空间站", NameRu = "Космостанция", Id = 10430 }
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
            var defaults = DefaultSkins();
            if (settings.Skins == null) settings.Skins = defaults;
            foreach (var grade in settings.Skins)
            {
                if (grade.Value == null || !defaults.TryGetValue(grade.Key, out var options)) continue;
                foreach (SkinOption skin in grade.Value)
                {
                    if (skin != null && string.IsNullOrWhiteSpace(skin.NameRu))
                        skin.NameRu = options.Find(option => option.Id == skin.Id)?.NameRu ?? string.Empty;
                }
            }
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        private Dictionary<string, string> defaultEn;
        private Dictionary<string, string> defaultZh;
        private Dictionary<string, string> defaultRu;

        protected override void LoadDefaultMessages()
        {
            defaultEn = new Dictionary<string, string>
            {
                ["Title"] = "TC Batch Upgrade",
                ["MaintenanceTitle"] = "TC Batch Maintenance",
                ["ChooseAction"] = "Pick a grade and skin to preview, or click Repair.",
                ["RepairButton"] = "Repair",
                ["RepairQuoteButton"] = "Repair Quote",
                ["RepairPreview"] = "Repair {0} blocks ({1} on cooldown). Cost: {2}",
                ["RepairDone"] = "Repaired {0} ({1} missing mats, {2} on cooldown, {3} skipped). Spent: {4}.",
                ["NoRepairBlocks"] = "No damaged blocks ready to repair ({0} on cooldown).",
                ["RaidMeLocked"] = "TC batch upgrade/repair is disabled during active RaidMe combat. Use your hammer!",
                ["Collapse"] = "Hide",
                ["Expand"] = "Batch Menu",
                ["Wood"] = "Wood",
                ["Stone"] = "Stone",
                ["Metal"] = "Metal",
                ["Armored"] = "Armored",
                ["Vanilla"] = "Default",
                ["Locked"] = "Unowned",
                ["ContainerColour"] = "Container color",
                ["RandomColour"] = "Random",
                ["ChooseGrade"] = "Pick a grade first.",
                ["ChooseSkin"] = "Pick a skin first.",
                ["ChooseFirst"] = "Pick a grade and skin first.",
                ["UpgradeButton"] = "Upgrade",
                ["ReskinButton"] = "Free Reskin",
                ["Preview"] = "Upgrade {0} (cost: {1}) | Reskin {2} (free).",
                ["PreparationExpired"] = "Preview expired. Select again.",
                ["Preparing"] = "Scanning base...",
                ["PreparationBusy"] = "Already scanning.",
                ["BuildingChanged"] = "Base changed. Try again.",
                ["BuildingTooLarge"] = "Base is too large to scan.",
                ["NoCost"] = "None",
                ["TooMany"] = "Base has {0} blocks (max {1} per run).",
                ["NotOwned"] = "No blocks owned by you or your team.",
                ["NoAccess"] = "Authorize on this TC and stay within {0}m.",
                ["Busy"] = "A batch job is already running on this base.",
                ["SkinUnavailable"] = "You don't own that building skin.",
                ["NoBlocks"] = "Nothing needs updating.",
                ["Running"] = "Working on {0} blocks — keep TC open.",
                ["Cancelled"] = "Stopped early ({0} blocks done).",
                ["AccessChanged"] = "TC access changed. Stopped after {0} blocks.",
                ["Error"] = "Operation failed. Try again.",
                ["UpgradeDone"] = "Upgraded {0} ({1} missing mats, {2} skipped). Spent: {3}.",
                ["ReskinDone"] = "Reskinned {0} (skipped: {1}).",
                ["WoodItem"] = "Wood",
                ["StoneItem"] = "Stone",
                ["MetalItem"] = "Metal",
                ["HqmItem"] = "HQM"
            };
            lang.RegisterMessages(defaultEn, this, "en");

            defaultZh = new Dictionary<string, string>
            {
                ["Title"] = "领地柜批量维护",
                ["MaintenanceTitle"] = "领地柜批量维护",
                ["ChooseAction"] = "选材质与皮肤看报价，或直接点批量维修。",
                ["RepairButton"] = "批量维修",
                ["RepairQuoteButton"] = "维修报价",
                ["RepairPreview"] = "可修 {0} 块（冷却中 {1} 块），预计耗材：{2}",
                ["RepairDone"] = "维修完成：{0} 块成功（缺料 {1}，冷却 {2}，跳过 {3}），耗材：{4}。",
                ["NoRepairBlocks"] = "没有可修的受损建筑块（冷却中 {0} 块）。",
                ["RaidMeLocked"] = "RaidMe 交战期间禁用领地柜批量施工，请拿锤子亲手抢修！",
                ["Collapse"] = "收起",
                ["Expand"] = "建筑批量",
                ["Wood"] = "木头",
                ["Stone"] = "石头",
                ["Metal"] = "铁皮",
                ["Armored"] = "装甲",
                ["Vanilla"] = "原版",
                ["Locked"] = "未拥有",
                ["ContainerColour"] = "集装箱配色",
                ["RandomColour"] = "随机配色",
                ["ChooseGrade"] = "先选目标材质。",
                ["ChooseSkin"] = "先选目标皮肤。",
                ["ChooseFirst"] = "先选材质和皮肤。",
                ["UpgradeButton"] = "批量升级",
                ["ReskinButton"] = "免费换皮",
                ["Preview"] = "可升级 {0} 块（耗材：{1}）| 可换皮 {2} 块（免费）。",
                ["PreparationExpired"] = "报价已过期，重新点一次。",
                ["Preparing"] = "正在扫描建筑...",
                ["PreparationBusy"] = "正在扫描中，稍等。",
                ["BuildingChanged"] = "建筑刚有变动，再试一次。",
                ["BuildingTooLarge"] = "建筑太大，超出扫描上限。",
                ["NoCost"] = "无",
                ["TooMany"] = "建筑共 {0} 块，超出单次上限 {1} 块。",
                ["NotOwned"] = "没找到属于你或队友的建筑块。",
                ["NoAccess"] = "需要先授权此领地柜并站在 {0} 米内。",
                ["Busy"] = "这栋建筑已有批量任务在跑。",
                ["SkinUnavailable"] = "你没买这款建筑皮肤。",
                ["NoBlocks"] = "没有需要改动的建筑块。",
                ["Running"] = "正在处理 {0} 块，别关领地柜...",
                ["Cancelled"] = "操作中断，已完成 {0} 块。",
                ["AccessChanged"] = "权限或领地柜变动，完成 {0} 块后已停止。",
                ["Error"] = "执行出错，再试一次。",
                ["UpgradeDone"] = "升级完成：{0} 块成功（缺料 {1}，跳过 {2}），耗材：{3}。",
                ["ReskinDone"] = "换皮完成：{0} 块成功（跳过 {1}）。",
                ["WoodItem"] = "木头",
                ["StoneItem"] = "石头",
                ["MetalItem"] = "铁片",
                ["HqmItem"] = "高金"
            };

            lang.RegisterMessages(defaultZh, this, "zh-CN");
            lang.RegisterMessages(defaultZh, this, "zh");

            defaultRu = new Dictionary<string, string>
            {
                ["Title"] = "Улучшение базы",
                ["MaintenanceTitle"] = "Обслуживание базы",
                ["ChooseAction"] = "Выберите материал и скин для расчёта или нажмите «Ремонт».",
                ["RepairButton"] = "Ремонт",
                ["RepairQuoteButton"] = "Стоимость ремонта",
                ["RepairPreview"] = "К ремонту: {0}. Блоков на КД: {1}. Нужно в шкафу: {2}.",
                ["RepairDone"] = "Отремонтировано: {0}. Пропущено блоков: нехватка ресурсов — {1}, КД — {2}, прочее — {3}. Расход: {4}.",
                ["NoRepairBlocks"] = "Пока нечего ремонтировать. Блоков на КД: {0}.",
                ["RaidMeLocked"] = "Пакетное улучшение и ремонт шкафа отключены во время боя RaidMe. Используйте киянку!",
                ["Collapse"] = "Скрыть",
                ["Expand"] = "Меню базы",
                ["Wood"] = "Дерево",
                ["Stone"] = "Камень",
                ["Metal"] = "Металл",
                ["Armored"] = "МВК",
                ["Vanilla"] = "Стандарт",
                ["Locked"] = "Нет скина",
                ["ContainerColour"] = "Цвет контейнера",
                ["RandomColour"] = "Случайный цвет",
                ["ChooseGrade"] = "Сначала выберите материал.",
                ["ChooseSkin"] = "Сначала выберите скин.",
                ["ChooseFirst"] = "Сначала выберите материал и скин.",
                ["UpgradeButton"] = "Улучшить",
                ["ReskinButton"] = "Сменить скин бесплатно",
                ["Preview"] = "К улучшению: {0}. Нужно в шкафу: {1}. Бесплатная смена скина: {2}.",
                ["PreparationExpired"] = "Расчёт устарел. Повторите выбор.",
                ["Preparing"] = "Проверяем постройку…",
                ["PreparationBusy"] = "Дождитесь окончания проверки.",
                ["BuildingChanged"] = "База изменилась. Попробуйте снова.",
                ["BuildingTooLarge"] = "Постройка слишком велика для проверки.",
                ["NoCost"] = "нет",
                ["TooMany"] = "Блоков в постройке: {0}. Лимит за раз: {1}.",
                ["NotOwned"] = "Не найдено блоков, принадлежащих вам или вашей команде.",
                ["NoAccess"] = "Авторизуйтесь в шкафу и подойдите к нему на расстояние до {0} м.",
                ["Busy"] = "Дождитесь завершения работ на этой базе.",
                ["SkinUnavailable"] = "У вас нет этого строительного скина.",
                ["NoBlocks"] = "Нет блоков, которые нужно изменить.",
                ["Running"] = "Блоков в работе: {0}. Не закрывайте шкаф.",
                ["Cancelled"] = "Работа прервана. Обработано блоков: {0}.",
                ["AccessChanged"] = "Изменился доступ или сам шкаф. Работа прервана. Обработано блоков: {0}.",
                ["Error"] = "Ошибка операции. Попробуйте снова.",
                ["UpgradeDone"] = "Улучшено: {0}. Пропущено блоков: нехватка ресурсов — {1}, прочее — {2}. Расход: {3}.",
                ["ReskinDone"] = "Скин изменён. Обработано блоков: {0}. Пропущено: {1}.",
                ["WoodItem"] = "Дерево",
                ["StoneItem"] = "Камни",
                ["MetalItem"] = "Фрагменты металла",
                ["HqmItem"] = "МВК"
            };
            lang.RegisterMessages(defaultRu, this, "ru");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string code = PlayerLanguage(player);
            string format = lang.GetMessageByLanguage(key, this, code);
            if (string.IsNullOrEmpty(format)) return key;
            if (args == null || args.Length == 0) return format;

            try
            {
                return string.Format(CultureInfo.InvariantCulture, format, args);
            }
            catch (FormatException)
            {
                Dictionary<string, string> fallbackMap = code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                    ? defaultZh
                    : (code == "ru" ? defaultRu : defaultEn);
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

        private string PlayerLanguage(BasePlayer player)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            return code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code;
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
            commandCooldowns.Clear();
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
            uiStates.Remove(player.userID);
            commandCooldowns.Remove(player.userID);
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

        private bool IsThrottled(BasePlayer player)
        {
            if (player == null) return true;
            float now = Time.realtimeSinceStartup;
            if (commandCooldowns.TryGetValue(player.userID, out float nextAllowed) && now < nextAllowed)
            {
                return true;
            }
            commandCooldowns[player.userID] = now + CommandCooldownSeconds;
            return false;
        }

        [ConsoleCommand("tcbatchupgrade.grade")]
        private void CmdGrade(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (IsThrottled(player)) return;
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
            if (IsThrottled(player)) return;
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
            if (IsThrottled(player)) return;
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
            if (player == null || !arg.HasArgs(1) || IsThrottled(player)) return;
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
                if (!IsBlockEligibleOwner(block, building, team)) continue;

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
                if (!IsBlockEligibleOwner(block, building, team)) continue;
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

            if (kind != JobKind.Reskin && tc?.net != null && CatRaidMe != null && CatRaidMe.IsLoaded)
            {
                if (CatRaidMe.Call("IsTcInActiveRaid", tc.net.ID.Value) is bool raidActive && raidActive)
                {
                    state.Notice = Msg(player, "RaidMeLocked");
                    RenderPanel(player, state);
                    return;
                }
            }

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
                if (!IsBlockEligibleOwner(block, building, team)) continue;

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

                if (!IsBlockEligibleOwner(block, building, team))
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
                if (colour != 0U) block.SetColorId(colour);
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

            uint colour = job.TargetSkin == ContainerSkinId ? PickContainerColour(job.TargetColour, block.colorId) : 0U;
            block.ChangeGradeAndSkin(job.TargetGrade, job.TargetSkin, false, true);
            if (job.TargetSkin == ContainerSkinId)
            {
                block.SetColorId(colour);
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

        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string UiBg = "0.114 0.125 0.129 0.99";
        private const string UiHeader = "0.090 0.094 0.098 1";
        private const string UiCard = "0.157 0.157 0.157 1";
        private const string UiWell = "0.090 0.094 0.098 1";
        private const string UiLine = "0.314 0.286 0.271 1";
        private const string UiGreen = "0.259 0.302 0.102 1";
        private const string UiGreenText = "0.722 0.733 0.149 1";
        private const string UiBlue = "0.133 0.227 0.235 1";
        private const string UiBlueText = "0.557 0.753 0.486 1";
        private const string UiGold = "0.290 0.220 0.090 1";
        private const string UiGoldBar = "0.980 0.741 0.184 1";
        private const string UiGoldText = "0.980 0.741 0.184 1";
        private const string UiBtn = "0.196 0.188 0.184 1";
        private const string UiBtnMuted = "0.145 0.141 0.137 0.95";
        private const string UiTitle = "0.922 0.859 0.698 1";
        private const string UiText = "0.835 0.769 0.631 1";
        private const string UiMuted = "0.659 0.600 0.518 1";

        private void RenderPanel(BasePlayer player, PlayerUiState state)
        {
            if (player == null || !player.IsConnected || state == null) return;
            CuiHelper.DestroyUi(player, PanelName);

            var container = new CuiElementContainer();

            if (state.Collapsed)
            {
                container.Add(new CuiPanel
                {
                    Image = { Color = UiHeader },
                    RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "18 -60", OffsetMax = "194 -24" }
                }, "Overlay", PanelName);
                AddTcBox(container, PanelName, UiGoldBar, 0, 0, 3, 36);
                AddTcBox(container, PanelName, UiLine, 3, 0, 173, 1);
                AddTcBox(container, PanelName, UiLine, 3, 35, 173, 1);
                AddTcBox(container, PanelName, UiLine, 175, 0, 1, 36);
                container.Add(new CuiButton
                {
                    Button = { Color = "0 0 0 0", Command = "tcbatchupgrade.toggle" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" },
                    Text = { Text = Msg(player, "Expand"), FontSize = 13, Align = TextAnchor.MiddleCenter, Color = UiTitle }
                }, PanelName);
                CuiHelper.AddUi(player, container);
                return;
            }

            bool containerGrade = state.SelectedGrade == 3;
            bool showColours = containerGrade && state.HasSelection && state.SelectedSkin == ContainerSkinId;
            string language = PlayerLanguage(player);
            bool zh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = language == "ru";

            var skinList = new List<SkinOption> { new SkinOption { Id = 0UL, Name = Msg(player, "Vanilla"), NameZh = Msg(player, "Vanilla") } };
            if (settings.Skins.TryGetValue(state.SelectedGrade.ToString(CultureInfo.InvariantCulture), out List<SkinOption> cfgSkins) && cfgSkins != null)
            {
                skinList.AddRange(cfgSkins);
            }

            int skinRows = skinList.Count > 4 ? 2 : 1;
            int y = 0;
            int headerH = 42;
            y += headerH + 10; // grades start at 52
            int gradeY = y;
            y += 34 + 10; // skins start at 96
            int skinY = y;
            int skinH = 40;
            y += skinRows * (skinH + 6) + 4;
            int colourY = y;
            if (showColours)
            {
                y += 24 + 4 * 28 + 10;
            }
            int noticeY = y;
            int noticeH = ru ? 58 : 38;
            y += noticeH + 10;
            int action1Y = y;
            y += 36 + 8;
            int action2Y = y;
            y += 34 + 14;
            int totalH = y;

            container.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"18 -{22 + totalH}", OffsetMax = "394 -22" },
                CursorEnabled = true
            }, "Overlay", PanelName);

            // Gruvbox 1px sharp frame
            AddTcBox(container, PanelName, UiLine, 0, 0, 1, totalH);
            AddTcBox(container, PanelName, UiLine, 375, 0, 1, totalH);
            AddTcBox(container, PanelName, UiLine, 0, totalH - 1, 376, 1);

            // Header bar (376x42)
            AddTcBox(container, PanelName, UiHeader, 0, 0, 376, headerH);
            AddTcBox(container, PanelName, UiGoldBar, 0, 0, 376, 2);
            AddTcBox(container, PanelName, UiLine, 0, headerH, 376, 1);
            AddTcText(container, PanelName, Msg(player, "MaintenanceTitle"), 14, 14, 6, 276, 30, TextAnchor.MiddleLeft, UiTitle);
            AddTcBtn(container, PanelName, Msg(player, "Collapse"), "tcbatchupgrade.toggle", 302, 8, 62, 26, UiBtn, UiText, 11);

            // 4 Grade tabs
            string[] gradeKeys = { "Wood", "Stone", "Metal", "Armored" };
            for (int g = 1; g <= 4; g++)
            {
                int gx = 12 + (g - 1) * 89;
                bool active = state.SelectedGrade == g;
                AddTcBtn(container, PanelName, Msg(player, gradeKeys[g - 1]), "tcbatchupgrade.grade " + g,
                    gx, gradeY, 84, 34, active ? UiGreen : UiCard, active ? UiGreenText : UiText, 13);
                if (active)
                {
                    AddTcBox(container, PanelName, "0.46 0.62 0.24 1", gx, gradeY + 32, 84, 2);
                }
            }

            // Skin selector grid (4 cols x 1-2 rows)
            for (int i = 0; i < skinList.Count && i < 8; i++)
            {
                SkinOption opt = skinList[i];
                int row = i / 4;
                int col = i % 4;
                int sx = 12 + col * 89;
                int sy = skinY + row * (skinH + 6);

                bool owned = PlayerOwnsSkin(player, opt.Id);
                bool selected = state.HasSelection && state.SelectedSkin == opt.Id;
                string bg = selected ? UiGold : (owned ? UiBtn : UiBtnMuted);
                string fg = selected ? UiGoldText : (owned ? UiTitle : UiMuted);
                string label = zh && !string.IsNullOrEmpty(opt.NameZh) ? opt.NameZh
                    : (ru && !string.IsNullOrWhiteSpace(opt.NameRu) ? opt.NameRu : opt.Name);
                if (!owned) label += "\n(" + Msg(player, "Locked") + ")";

                AddTcBtn(container, PanelName, label, $"tcbatchupgrade.select {state.SelectedGrade} {opt.Id}", sx, sy, 84, skinH, bg, fg, 11);
                if (selected)
                {
                    AddTcBox(container, PanelName, UiGoldBar, sx, sy + skinH - 2, 84, 2);
                }
            }

            // Shipping Container 16-colour picker
            if (showColours)
            {
                AddTcText(container, PanelName, Msg(player, "ContainerColour"), 11, 12, colourY, 170, 20, TextAnchor.MiddleLeft, UiMuted);
                bool randActive = state.SelectedColour == 0U;
                AddTcBtn(container, PanelName, Msg(player, "RandomColour"), "tcbatchupgrade.colour 0",
                    190, colourY - 1, 174, 22, randActive ? UiGreen : UiBtn, randActive ? UiGreenText : UiText, 11);

                for (int i = 0; i < ContainerColours.Length; i++)
                {
                    ColourInfo c = ContainerColours[i];
                    int row = i / 4;
                    int col = i % 4;
                    int cx = 12 + col * 89;
                    int cy = colourY + 26 + row * 28;
                    string label = (state.SelectedColour == c.Id ? "✓ " : string.Empty) + (zh ? c.Zh : (ru ? c.Ru : c.En));
                    AddTcBtn(container, PanelName, label, "tcbatchupgrade.colour " + c.Id,
                        cx, cy, 84, 24, c.Rgba, c.LightText ? "1 1 1 1" : "0.08 0.08 0.08 1", 10);
                }
            }

            // Status / notice well
            AddTcBox(container, PanelName, UiWell, 12, noticeY, 352, noticeH);
            AddTcBox(container, PanelName, UiGoldBar, 12, noticeY, 2, noticeH);
            AddTcText(container, PanelName, state.Notice ?? Msg(player, "ChooseAction"), 11, 20, noticeY + 2, 336, noticeH - 4, TextAnchor.MiddleLeft, UiGoldText);

            // Primary action buttons
            AddTcBtn(container, PanelName, Msg(player, "UpgradeButton"), "tcbatchupgrade.run upgrade", 12, action1Y, 172, 36, UiGreen, UiGreenText, 12);
            AddTcBtn(container, PanelName, Msg(player, "ReskinButton"), "tcbatchupgrade.run skin", 192, action1Y, 172, 36, UiBlue, UiBlueText, 12);

            // Repair buttons
            AddTcBtn(container, PanelName, Msg(player, "RepairButton"), "tcbatchupgrade.run repair", 12, action2Y, 244, 34, UiGold, UiGoldText, 11);
            AddTcBtn(container, PanelName, Msg(player, "RepairQuoteButton"), "tcbatchupgrade.run repairquote", 264, action2Y, 100, 34, UiBtn, UiText, 11);

            CuiHelper.AddUi(player, container);
        }

        private static void AddTcBox(CuiElementContainer ui, string parent, string color, int x, int y, int w, int h)
        {
            ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private static void AddTcText(CuiElementContainer ui, string parent, string text, int size, int x, int y, int w, int h, TextAnchor align, string color)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = align, Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private static void AddTcBtn(CuiElementContainer ui, string parent, string text, string command, int x, int y, int w, int h, string bg, string fg, int size)
        {
            ui.Add(new CuiButton
            {
                Button = { Color = bg, Command = command },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" },
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter, Color = fg }
            }, parent);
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
                var culture = PlayerLanguage(player) == "ru" ? CultureInfo.GetCultureInfo("ru-RU") : CultureInfo.InvariantCulture;
                SendReply(player, Msg(player, "NoAccess", settings.MaxDistanceFromCupboard.ToString("0.##", culture)));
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

        private static bool IsBlockEligibleOwner(BuildingBlock block, BuildingManager.Building building, HashSet<ulong> allowedOwners)
        {
            if (block == null || block.IsDestroyed || block.OwnerID == 0UL || !allowedOwners.Contains(block.OwnerID)) return false;
            return building != null && block.buildingID == building.ID;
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
                return colour == 0U || block.colorId != colour;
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
