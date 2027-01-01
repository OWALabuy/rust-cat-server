// SPDX-License-Identifier: GPL-3.0-or-later
// Kitty Raid Extensions — private paid raids and public auto-refill raids over RaidableBases Kitty bridge v6.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Kitty Raid Extensions", "OWALabuy", "1.0.0")]
    [Description("Private paid raids, public raid refill scheduling, and clean territory/loot protection over RaidableBases bridge v6.")]
    public sealed class KittyRaidExtensions : RustPlugin
    {
        private const int RequiredBridgeVersion = 6;
        private const string PermUse = "kittyraidextensions.use";
        private const string PermAdmin = "kittyraidextensions.admin";
        private const string PermBypass = "kittyraidextensions.bypass";
        private const ulong SteamIdMin = 76561197960265728UL;

        private static readonly Regex SafeIdRegex = new Regex("^[a-z0-9_-]+$", RegexOptions.Compiled);
        private static readonly Regex SafeNameRegex = new Regex("^[a-zA-Z0-9_-]+$", RegexOptions.Compiled);
        private static readonly Regex HexColorRegex = new Regex("^#?[0-9a-fA-F]{6}$", RegexOptions.Compiled);

        [PluginReference] private Plugin RaidableBases;
        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin CatRaidMe;

        private PluginConfig settings;
        private StoreData store;
        private bool ready;
        private bool dirty;
        private bool dataLoadFailed;
        private bool unloading;

        private Timer pollTimer;
        private Timer zoneTimer;
        private Timer saveTimer;

        // Live runtime state
        private readonly Dictionary<string, RaidZone> activeZones = new Dictionary<string, RaidZone>(StringComparer.Ordinal);
        private readonly Dictionary<string, RaidRecord> purchasesById = new Dictionary<string, RaidRecord>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, string> protectedDrops = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, Vector3> lastOutside = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, float> deniedNoticeAt = new Dictionary<ulong, float>();
        private readonly HashSet<string> settledXpRaids = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<ulong> busyPlayers = new HashSet<ulong>();

        #region Config & Data Models

        private sealed class PoolConfig
        {
            public string DisplayName = "简单";
            public double Price = 100;
            public float Radius = 50f;
            public string LootTable = "easy";
            public string MarkerColor = "00AA00";
            public List<string> Templates = new List<string>();
        }

        private sealed class PublicConfig
        {
            public bool Enabled = true;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, int> Counts = new Dictionary<string, int>
            {
                ["easy"] = 1,
                ["normal"] = 1,
                ["hard"] = 1,
                ["expert"] = 1,
                ["nightmare"] = 1
            };
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, float> LootScales = new Dictionary<string, float>
            {
                ["easy"] = 1.0f,
                ["normal"] = 0.90f,
                ["hard"] = 0.75f,
                ["expert"] = 0.65f,
                ["nightmare"] = 0.60f
            };
            public int RefillMinSeconds = 300;
            public int RefillMaxSeconds = 600;
            public int UnclaimedMinutes = 45;
            public int ClaimedMinutes = 60;
            public bool PauseWhenEmpty = true;
        }

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public bool IncludeTeamAtPurchase = true;
            public int MaxConcurrent = 3;
            public int CooldownSeconds = 900;
            public int SpawnTimeoutSeconds = 300;
            public int MaxRaidMinutes = 60;
            public float ZoneCheckSeconds = 0.25f;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, PoolConfig> Pools = DefaultPools();
            public PublicConfig Public = new PublicConfig();
        }

        private sealed class RaidRecord
        {
            public string Id = string.Empty;
            public bool Public;
            public int Slot;
            public ulong Owner;
            public List<ulong> Members = new List<ulong>();
            public string Pool = string.Empty;
            public string Template = string.Empty;
            public double Price;
            public string State = "queued"; // queued | active | review | refund_due | closed | refunded
            public long Created;
            public long Delivered;
            public long Claimed;
            public string Note = string.Empty;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<string, long> PublicNext = new Dictionary<string, long>(StringComparer.Ordinal);
            public List<RaidRecord> Purchases = new List<RaidRecord>();
            public Dictionary<ulong, long> Cooldowns = new Dictionary<ulong, long>();
        }

        private sealed class RaidZone
        {
            public string RaidId;
            public Vector3 Center;
            public float Radius;
        }

        private sealed class BridgeStatus
        {
            public string State = "missing";
            public float X;
            public float Y;
            public float Z;
            public float Radius;
            public bool HasLocation;
            public bool Delivered;
        }

        private static Dictionary<string, PoolConfig> DefaultPools()
        {
            return new Dictionary<string, PoolConfig>
            {
                ["easy"] = new PoolConfig { DisplayName = "简单", Price = 50, Radius = 50f, LootTable = "easy", MarkerColor = "00AA00", Templates = new List<string> { "kitty_easy_01", "kitty_easy_03", "kitty_easy_04", "kitty_easy_05" } },
                ["normal"] = new PoolConfig { DisplayName = "普通", Price = 150, Radius = 60f, LootTable = "normal", MarkerColor = "FFD700", Templates = new List<string> { "kitty_medium_01", "kitty_normal_02", "kitty_normal_03", "kitty_normal_04" } },
                ["hard"] = new PoolConfig { DisplayName = "困难", Price = 350, Radius = 75f, LootTable = "hard", MarkerColor = "D62828", Templates = new List<string> { "kitty_expert_01", "kitty_expert_02", "kitty_hard_03", "kitty_hard_04", "kitty_hard_05" } },
                ["expert"] = new PoolConfig { DisplayName = "专家", Price = 650, Radius = 85f, LootTable = "expert", MarkerColor = "9B59B6", Templates = new List<string> { "kitty_nightmare_01", "kitty_nightmare_02", "kitty_expert_03", "kitty_expert_04", "kitty_expert_05" } },
                ["nightmare"] = new PoolConfig { DisplayName = "噩梦", Price = 1000, Radius = 95f, LootTable = "nightmare", MarkerColor = "7B1113", Templates = new List<string> { "kitty_nightmare_v2_01", "kitty_nightmare_v2_02", "kitty_nightmare_v2_03", "kitty_nightmare_v2_04", "kitty_nightmare_v2_05" } }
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
                PrintWarning("Invalid KittyRaidExtensions config; using defaults: " + ex.Message);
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
            settings.MaxConcurrent = Math.Max(1, settings.MaxConcurrent);
            settings.CooldownSeconds = Math.Max(0, settings.CooldownSeconds);
            settings.SpawnTimeoutSeconds = Math.Max(30, settings.SpawnTimeoutSeconds);
            settings.MaxRaidMinutes = Math.Max(1, settings.MaxRaidMinutes);
            settings.ZoneCheckSeconds = Mathf.Clamp(settings.ZoneCheckSeconds, 0.1f, 2f);
            if (settings.Pools == null) settings.Pools = DefaultPools();
            if (settings.Public == null) settings.Public = new PublicConfig();
            if (settings.Public.Counts == null) settings.Public.Counts = new Dictionary<string, int>();
            if (settings.Public.LootScales == null)
            {
                settings.Public.LootScales = new Dictionary<string, float>
                {
                    ["easy"] = 1.0f,
                    ["normal"] = 0.90f,
                    ["hard"] = 0.75f,
                    ["expert"] = 0.65f,
                    ["nightmare"] = 0.60f
                };
            }
            foreach (string key in new List<string>(settings.Public.LootScales.Keys))
            {
                settings.Public.LootScales[key] = Mathf.Clamp(settings.Public.LootScales[key], 0.1f, 1.0f);
            }
            settings.Public.RefillMinSeconds = Math.Max(30, settings.Public.RefillMinSeconds);
            settings.Public.RefillMaxSeconds = Mathf.Clamp(settings.Public.RefillMaxSeconds, settings.Public.RefillMinSeconds, 86400);
            settings.Public.UnclaimedMinutes = Math.Max(1, settings.Public.UnclaimedMinutes);
            settings.Public.ClaimedMinutes = Math.Max(1, settings.Public.ClaimedMinutes);

            foreach (KeyValuePair<string, PoolConfig> pair in new List<KeyValuePair<string, PoolConfig>>(settings.Pools))
            {
                PoolConfig p = pair.Value;
                if (p == null || !SafeIdRegex.IsMatch(pair.Key) || string.IsNullOrWhiteSpace(p.DisplayName)
                    || string.IsNullOrEmpty(p.LootTable) || !SafeNameRegex.IsMatch(p.LootTable)
                    || string.IsNullOrEmpty(p.MarkerColor) || !HexColorRegex.IsMatch(p.MarkerColor))
                {
                    settings.Pools.Remove(pair.Key);
                    continue;
                }
                p.Price = Math.Max(0, Math.Round(p.Price, 2));
                p.Radius = Mathf.Clamp(p.Radius, 25f, 150f);
                if (p.Templates == null) p.Templates = new List<string>();
                p.Templates.RemoveAll(t => string.IsNullOrEmpty(t) || !SafeNameRegex.IsMatch(t));
            }
        }

        #endregion

        #region Lifecycle & Persistence

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#F28C52>[Ministry of Peace]</color> ",
                ["NoPerm"] = "You don't have permission to buy raid bases.",
                ["AdminUsage"] = "/kittyraid check (validate templates); /kittyraid spawn easy (free test base).",
                ["BuyUsageHeader"] = "Usage: /buyraid <tier> (private base locked to your current team):",
                ["BuyUsageRow"] = "  /buyraid {0} — {1} ({2} Cat Coins)",
                ["NotReady"] = "Raid bases aren't ready yet. Try again shortly.",
                ["UnknownPool"] = "Unknown difficulty or no templates configured.",
                ["Busy"] = "Request already processing. Hold on.",
                ["PendingReview"] = "You have an unresolved raid refund; contact staff before buying another.",
                ["ServerCap"] = "Server private raid cap reached ({0}). Try again shortly.",
                ["Cooldown"] = "Buy cooldown: {0} left.",
                ["AlreadyActive"] = "You or a teammate already have an active raid. Finish it first.",
                ["TemplateInvalid"] = "Unable to prepare raid base: {0}.",
                ["EconomyDown"] = "Balance service temporarily unavailable. No coins charged.",
                ["NotEnoughCoins"] = "Not enough Cat Coins (need {0}, have {1}).",
                ["ChargeFailed"] = "Payment failed. Try again shortly.",
                ["SpawnFailed"] = "Failed to spawn raid base: {0}{1}",
                ["RefundPendingSuffix"] = " (refund pending, contact staff)",
                ["BasePreparing"] = "the raid system is starting, try again shortly",
                ["NoLocation"] = "no suitable location, try again later",
                ["RequestFailed"] = "the request could not be queued, try again later",
                ["BaseUnavailable"] = "this base is unavailable, contact staff",
                ["Queued"] = "Spawning your {0} private raid base—hang tight.",
                ["PrivateReady"] = "{0} insurgent compound marked on your map ({1}). Cordon locked to your team.",
                ["Refunded"] = "Raid didn't spawn ({0}). Refunded {1} Cat Coins.",
                ["PublicClaimed"] = "Pacification rights claimed for this insurgent compound; locked to your team.",
                ["DeniedOutside"] = "Compound assigned to another team—Ministry of Love has politely removed you from the cordon.",
                ["ClaimFirst"] = "Damage a wall, door, or guard first to claim this public base before looting.",
                ["LootLocked"] = "Surveillance confirms these spoils belong to another team. Keep paws off.",
                ["BaseLocked"] = "Another team's assigned combat zone—interference prohibited.",
                ["Tier.easy"] = "Easy",
                ["Tier.normal"] = "Normal",
                ["Tier.hard"] = "Hard",
                ["Tier.expert"] = "Expert",
                ["Tier.nightmare"] = "Nightmare",
                ["RefundReasonIncomplete"] = "spawn incomplete or server restart",
                ["RefundReasonTimeout"] = "spawn timed out",
                ["RefundReasonUnload"] = "event cancelled"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#F28C52>[和平部]</color> ",
                ["NoPerm"] = "你没有购买突袭基地的权限。",
                ["AdminUsage"] = "/kittyraid check 检查模板；/kittyraid spawn easy 免费生成测试基地。",
                ["BuyUsageHeader"] = "用法：/buyraid <难度>（私人基地，锁定当前队友）：",
                ["BuyUsageRow"] = "  {0} — {1}，{2} 猫币",
                ["NotReady"] = "突袭系统暂未就绪，稍后再试。",
                ["UnknownPool"] = "找不到该难度或暂无基地模板。",
                ["Busy"] = "正在处理中，稍等。",
                ["PendingReview"] = "你有未结清的突袭退款记录，先找管理员处理。",
                ["ServerCap"] = "全服私人突袭已达上限（{0} 座），稍后再买。",
                ["Cooldown"] = "购买冷却中，还剩 {0}。",
                ["AlreadyActive"] = "你或队友已有进行中的突袭，打完再开下一座。",
                ["TemplateInvalid"] = "无法生成基地：{0}。",
                ["EconomyDown"] = "余额系统暂不可用，请稍后再试。",
                ["NotEnoughCoins"] = "猫币不够（需要 {0}，当前 {1}）。",
                ["ChargeFailed"] = "扣款失败，稍后再试。",
                ["SpawnFailed"] = "生成突袭基地失败：{0}{1}",
                ["RefundPendingSuffix"] = "（退款待处理，请联系管理员）",
                ["BasePreparing"] = "突袭系统正在启动，请稍后再试",
                ["NoLocation"] = "暂无合适的地点，请稍后再试",
                ["RequestFailed"] = "未能排队，请稍后再试",
                ["BaseUnavailable"] = "基地配置异常，请联系管理员",
                ["Queued"] = "正在生成{0}私人突袭基地，稍等...",
                ["PrivateReady"] = "{0}叛军据点已标定于地图 {1}，战区仅向本队开放。",
                ["Refunded"] = "基地未能生成（{0}），已退还 {1} 猫币。",
                ["PublicClaimed"] = "已接管这座叛军据点的清剿权，战区仅向本队开放。",
                ["DeniedOutside"] = "此叛军据点归属他队，友爱部已将您礼貌移出戒严圈。",
                ["ClaimFirst"] = "先打一枪建筑、门或守卫完成认领，再舔箱子。",
                ["LootLocked"] = "监控显示此战利品归属他队，请管好爪子。",
                ["BaseLocked"] = "此据点归属他队战区，禁止跨区开火。",
                ["Tier.easy"] = "简单",
                ["Tier.normal"] = "普通",
                ["Tier.hard"] = "困难",
                ["Tier.expert"] = "专家",
                ["Tier.nightmare"] = "噩梦",
                ["RefundReasonIncomplete"] = "生成未完成或服务器重启",
                ["RefundReasonTimeout"] = "生成超时",
                ["RefundReasonUnload"] = "活动已中止"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#F28C52>[Министерство мира]</color> ",
                ["NoPerm"] = "Покупка частных рейдов вам недоступна.",
                ["AdminUsage"] = "/kittyraid check — проверить шаблоны. /kittyraid spawn easy — создать бесплатную тестовую базу.",
                ["BuyUsageHeader"] = "/buyraid <уровень> — купить рейд для текущего состава команды.",
                ["BuyUsageRow"] = "  {0} — {1} · Цена в Котокоинах: {2}",
                ["NotReady"] = "Рейды временно недоступны. Попробуйте чуть позже.",
                ["UnknownPool"] = "Нет доступных баз этого уровня. Выберите другой уровень.",
                ["Busy"] = "Запрос уже обрабатывается. Подождите.",
                ["PendingReview"] = "Возврат за прошлый рейд ещё не завершён. Перед новой покупкой обратитесь к администрации.",
                ["ServerCap"] = "Достигнут лимит частных рейдов на сервере ({0}). Попробуйте чуть позже.",
                ["Cooldown"] = "Следующий рейд можно купить через {0}.",
                ["AlreadyActive"] = "У вас или у товарища по команде уже идёт рейд. Сначала завершите его.",
                ["TemplateInvalid"] = "Сбой при подготовке рейда: {0}.",
                ["EconomyDown"] = "Платежи временно недоступны. Котокоины не списаны.",
                ["NotEnoughCoins"] = "Недостаточно Котокоинов (нужно {0}, есть {1}).",
                ["ChargeFailed"] = "Ошибка оплаты. Попробуйте чуть позже.",
                ["SpawnFailed"] = "Не удалось начать рейд: {0}{1}.",
                ["RefundPendingSuffix"] = " (возврат ещё не выполнен, обратитесь к администрации)",
                ["BasePreparing"] = "идёт подготовка рейдов, попробуйте чуть позже",
                ["NoLocation"] = "нет подходящего места, попробуйте позже",
                ["RequestFailed"] = "не удалось принять заявку, попробуйте позже",
                ["BaseUnavailable"] = "база недоступна, обратитесь к администрации",
                ["Queued"] = "Готовим базу для частного рейда [{0}]. Подождите.",
                ["PrivateReady"] = "База повстанцев [{0}] отмечена на карте ({1}). Вход разрешён только вашей команде.",
                ["Refunded"] = "База не появилась ({0}). Возвращено Котокоинов: {1}.",
                ["PublicClaimed"] = "Исключительное право на умиротворение этой базы повстанцев предоставлено вашей команде.",
                ["DeniedOutside"] = "База закреплена за другой командой. Министерство любви вежливо вывело вас за периметр.",
                ["ClaimFirst"] = "Сначала нанесите урон постройке, двери или охраннику. Тогда база и добыча закрепятся за вашей командой.",
                ["LootLocked"] = "Наблюдение подтверждает: эти трофеи принадлежат другой команде. Лапы прочь.",
                ["BaseLocked"] = "Боевая зона закреплена за другой командой — вмешательство запрещено.",
                ["Tier.easy"] = "Лёгкий",
                ["Tier.normal"] = "Обычный",
                ["Tier.hard"] = "Сложный",
                ["Tier.expert"] = "Эксперт",
                ["Tier.nightmare"] = "Кошмар",
                ["RefundReasonIncomplete"] = "подготовка прервалась или сервер перезапустился",
                ["RefundReasonTimeout"] = "истекло время ожидания",
                ["RefundReasonUnload"] = "событие прервано"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string PlayerLanguage(string userId)
        {
            string code = lang.GetLanguage(userId) ?? "en";
            return code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code;
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string fmt = lang.GetMessageByLanguage(key, this, PlayerLanguage(player?.UserIDString));
            return args == null || args.Length == 0 ? fmt : string.Format(CultureInfo.InvariantCulture, fmt, args);
        }

        private string FormatCoins(BasePlayer player, double amount)
        {
            string value = amount.ToString("0.##", CultureInfo.InvariantCulture);
            return PlayerLanguage(player?.UserIDString) == "ru" ? value.Replace('.', ',') : value;
        }

        private string PoolLabel(BasePlayer player, string poolKey, PoolConfig pool)
        {
            string key = "Tier." + poolKey;
            string localized = Msg(player, key);
            if (!string.IsNullOrEmpty(localized) && localized != key) return localized;
            if (PlayerLanguage(player?.UserIDString) == "ru") return poolKey;
            return pool != null && !string.IsNullOrWhiteSpace(pool.DisplayName) ? pool.DisplayName : EnglishDifficulty(poolKey);
        }

        private string RaidMarkerName(string poolKey, bool isPublic)
        {
            string label = (isPublic ? "Public PVE | " : "Private PVE | ") + EnglishDifficulty(poolKey);
            string tier = lang.GetMessageByLanguage("Tier." + poolKey, this, "ru");
            string shared = label + (isPublic ? " / Публичный рейд" : " / Частный рейд") + " [" + tier + "]";
            // KittySpawn rejects labels over 64 characters. A custom tier must never block creation.
            return shared.Length <= 64 && tier != "Tier." + poolKey ? shared : label;
        }

        // The bridge uses RaidableBases' Normal profile for every Kitty difficulty.
        [HookMethod("GetKittyRaidLabel")]
        private string GetKittyRaidLabel(string requestId, string userId)
        {
            RaidRecord raid = FindPurchaseById(requestId);
            if (raid == null) return null;
            string key = "Tier." + raid.Pool;
            string label = lang.GetMessageByLanguage(key, this, PlayerLanguage(userId));
            return label == key ? null : label;
        }

        private string RaidFailureReason(BasePlayer player, string note)
        {
            // The bridge returns diagnostics in Chinese, sometimes including technical paths.
            // Keep those for /kittyraid check and the ledger, not for customer-facing messages.
            switch (note)
            {
                case "RefundReasonIncomplete":
                case "生成未完成或服务器重启":
                    return Msg(player, "RefundReasonIncomplete");
                case "RefundReasonTimeout":
                case "生成超时":
                    return Msg(player, "RefundReasonTimeout");
                case "RefundReasonUnload":
                case "扩展卸载或重载":
                    return Msg(player, "RefundReasonUnload");
                case "基地生成器正在初始化":
                    return Msg(player, "BasePreparing");
                case "没有可用的生成点":
                    return Msg(player, "NoLocation");
                case "重复请求":
                case "入队失败":
                    return Msg(player, "RequestFailed");
                default:
                    return Msg(player, "BaseUnavailable");
            }
        }

        private void Init()
        {
            permission.RegisterPermission(PermUse, this);
            permission.RegisterPermission(PermAdmin, this);
            permission.RegisterPermission(PermBypass, this);
        }

        private void OnServerInitialized()
        {
            unloading = false;
            LoadStore();
            if (dataLoadFailed)
            {
                ready = false;
                return;
            }

            pollTimer = timer.Every(1f, TickPollAndPublicRefill);
            zoneTimer = timer.Every(settings.ZoneCheckSeconds, EnforceZones);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
        }

        private void OnNewSave(string filename)
        {
            if (dataLoadFailed) return;
            CleanupAllOpenRaids(false);
            store = CreateFreshStore();
            RebuildPurchaseIndex();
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

            pollTimer?.Destroy();
            pollTimer = null;
            zoneTimer?.Destroy();
            zoneTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                CleanupAllOpenRaids(true);
            }
            catch (Exception ex)
            {
                PrintError("Error cleaning open raids during Unload: " + ex.Message);
            }
            finally
            {
                try
                {
                    KillAllProtectedDrops();
                }
                catch (Exception ex)
                {
                    PrintError("Error cleaning protected drops during Unload: " + ex.Message);
                }
                finally
                {
                    try
                    {
                        SaveStore(false);
                    }
                    finally
                    {
                        activeZones.Clear();
                        purchasesById.Clear();
                        protectedDrops.Clear();
                        lastOutside.Clear();
                        deniedNoticeAt.Clear();
                        busyPlayers.Clear();
                    }
                }
            }
        }

        private void LoadStore()
        {
            dataLoadFailed = false;
            string wipeId = SaveRestore.WipeId ?? string.Empty;
            StoreData loaded = null;

            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                try
                {
                    loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                }
                catch (Exception ex)
                {
                    dataLoadFailed = true;
                    store = CreateFreshStore();
                    RebuildPurchaseIndex();
                    PrintError("Failed to read existing KittyRaidExtensions data; write-back locked to protect original save: " + ex.Message);
                    return;
                }

                if (loaded == null)
                {
                    dataLoadFailed = true;
                    store = CreateFreshStore();
                    RebuildPurchaseIndex();
                    PrintError("Existing KittyRaidExtensions data deserialized to null; write-back locked to protect original save.");
                    return;
                }
            }

            bool sameWipe = loaded != null
                && !string.IsNullOrEmpty(wipeId)
                && loaded.WipeId == wipeId
                && loaded.Seed == World.Seed
                && loaded.WorldSize == World.Size;

            if (!sameWipe)
            {
                store = CreateFreshStore();
                // Keep any unresolved review/refund_due private purchases across wipes
                if (loaded?.Purchases != null)
                {
                    foreach (RaidRecord r in loaded.Purchases)
                    {
                        if (r != null && !r.Public && (r.State == "review" || r.State == "refund_due"))
                        {
                            store.Purchases.Add(r);
                        }
                    }
                }
                RebuildPurchaseIndex();
                dirty = true;
                return;
            }

            store = loaded;
            if (store.PublicNext == null) store.PublicNext = new Dictionary<string, long>(StringComparer.Ordinal);
            if (store.Purchases == null) store.Purchases = new List<RaidRecord>();
            if (store.Cooldowns == null) store.Cooldowns = new Dictionary<ulong, long>();

            // Prune closed/refunded history and expired cooldowns so JSON stays tiny
            long now = NowUnix();
            int before = store.Purchases.Count;
            store.Purchases.RemoveAll(r => r == null || r.State == "closed" || r.State == "refunded");
            foreach (ulong uid in new List<ulong>(store.Cooldowns.Keys))
            {
                if (store.Cooldowns[uid] <= now) store.Cooldowns.Remove(uid);
            }
            if (store.Purchases.Count != before) dirty = true;
            RebuildPurchaseIndex();
        }

        private void RebuildPurchaseIndex()
        {
            purchasesById.Clear();
            if (store?.Purchases == null) return;
            for (int i = 0; i < store.Purchases.Count; i++)
            {
                RaidRecord r = store.Purchases[i];
                if (r != null && !string.IsNullOrEmpty(r.Id))
                {
                    purchasesById[r.Id] = r;
                }
            }
        }

        private void AddPurchase(RaidRecord rec)
        {
            if (rec == null || store?.Purchases == null) return;
            store.Purchases.Add(rec);
            if (!string.IsNullOrEmpty(rec.Id))
            {
                purchasesById[rec.Id] = rec;
            }
        }

        private void RemovePurchase(RaidRecord rec)
        {
            if (rec == null) return;
            store?.Purchases?.Remove(rec);
            if (!string.IsNullOrEmpty(rec.Id))
            {
                purchasesById.Remove(rec.Id);
            }
        }

        private RaidRecord FindPurchaseById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return purchasesById.TryGetValue(id, out RaidRecord rec) ? rec : null;
        }

        private static StoreData CreateFreshStore()
        {
            return new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size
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
                PrintError("Failed to save KittyRaidExtensions data: " + ex.Message);
            }
        }

        #endregion

        #region Chat & Console Commands

        [ChatCommand("buyraid")]
        private void CmdBuyRaid(BasePlayer player, string cmd, string[] args)
        {
            if (player == null || player.IsNpc || !player.IsConnected) return;
            if (!permission.UserHasPermission(player.UserIDString, PermUse))
            {
                Tell(player, Msg(player, "NoPerm"));
                return;
            }
            if (args == null || args.Length != 1)
            {
                ShowPools(player);
                return;
            }

            string poolKey = args[0].ToLowerInvariant();
            if (!settings.Pools.ContainsKey(poolKey))
            {
                ShowPools(player);
                return;
            }

            TryStartPrivateRaid(player, poolKey, false);
        }

        [ChatCommand("kittyraid")]
        private void CmdKittyRaid(BasePlayer player, string cmd, string[] args)
        {
            if (player == null || (!player.IsAdmin && !permission.UserHasPermission(player.UserIDString, PermAdmin))) return;
            if (args == null || args.Length == 0)
            {
                Tell(player, Msg(player, "AdminUsage"));
                return;
            }

            string sub = args[0].ToLowerInvariant();
            if (sub == "check")
            {
                Tell(player, CheckPools());
                return;
            }
            if (sub == "spawn" && args.Length >= 2)
            {
                TryStartPrivateRaid(player, args[1].ToLowerInvariant(), true);
                return;
            }

            Tell(player, Msg(player, "AdminUsage"));
        }

        [ConsoleCommand("kittyraid.check")]
        private void CmdConsoleCheck(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            arg.ReplyWith(CheckPools());
        }

        [ConsoleCommand("kittyraid.ledger")]
        private void CmdConsoleLedger(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            var lines = new List<string>();
            foreach (RaidRecord r in store.Purchases)
            {
                if (r.State != "closed" && r.State != "refunded")
                {
                    lines.Add($"{r.Id} {r.Owner} {r.Pool}/{r.Template} {r.Price:0.##} {r.State} {r.Note}");
                }
            }
            arg.ReplyWith(lines.Count == 0 ? "No open purchases." : string.Join("\n", lines));
        }

        [ConsoleCommand("kittyraid.resolve")]
        private void CmdConsoleResolve(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            if (dataLoadFailed)
            {
                arg.ReplyWith("KittyRaidExtensions data load failed; writes are locked.");
                return;
            }
            string id = arg.GetString(0, string.Empty);
            string action = arg.GetString(1, string.Empty).ToLowerInvariant();
            if (string.IsNullOrEmpty(id) || (action != "refund" && action != "close"))
            {
                arg.ReplyWith("Usage: kittyraid.resolve <id> refund|close");
                return;
            }

            RaidRecord rec = FindPurchaseById(id);
            if (rec == null || rec.State != "review")
            {
                arg.ReplyWith("No review purchase found for id=" + id);
                return;
            }

            if (action == "refund")
            {
                rec.State = "refund_due";
                TryRefund(rec);
                arg.ReplyWith($"Purchase {id} -> {rec.State}.");
            }
            else
            {
                rec.State = "closed";
                RemovePurchase(rec);
                dirty = true;
                SaveStore(true);
                arg.ReplyWith($"Purchase {id} closed.");
            }
        }

        [ConsoleCommand("kittyraid.public")]
        private void CmdConsolePublic(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            var lines = new List<string>
            {
                $"PublicEnabled={settings.Public.Enabled} BridgeReady={IsBridgeReady()} Zones={activeZones.Count}"
            };

            foreach (KeyValuePair<string, int> pair in settings.Public.Counts)
            {
                int activeCount = 0;
                int queuedCount = 0;
                foreach (RaidRecord r in store.Purchases)
                {
                    if (!r.Public || r.Pool != pair.Key) continue;
                    if (r.State == "active") activeCount++;
                    else if (r.State == "queued") queuedCount++;
                }
                lines.Add($"  {pair.Key}: {activeCount} active, {queuedCount} queued / {pair.Value}");
            }
            arg.ReplyWith(string.Join("\n", lines));
        }

        private void ShowPools(BasePlayer player)
        {
            var lines = new List<string> { Msg(player, "BuyUsageHeader") };
            foreach (KeyValuePair<string, PoolConfig> pair in settings.Pools)
            {
                lines.Add(Msg(player, "BuyUsageRow", pair.Key, PoolLabel(player, pair.Key, pair.Value), FormatCoins(player, pair.Value.Price)));
            }
            Tell(player, string.Join("\n", lines));
        }

        private string CheckPools()
        {
            if (!IsBridgeReady()) return "RaidableBases bridge v6 not ready.";

            var lines = new List<string> { "RaidableBases bridge v6 OK" };
            foreach (KeyValuePair<string, PoolConfig> pair in settings.Pools)
            {
                PoolConfig p = pair.Value;
                string lootErr = RaidableBases.Call("KittyValidateLoot", p.LootTable) as string;
                lines.Add($"[{pair.Key}] loot={p.LootTable}: {(string.IsNullOrEmpty(lootErr) ? "OK" : lootErr)}");
                foreach (string tpl in p.Templates)
                {
                    string tplErr = RaidableBases.Call("KittyValidate", tpl, p.LootTable) as string;
                    lines.Add($"  template={tpl}: {(string.IsNullOrEmpty(tplErr) ? "OK" : tplErr)}");
                }
            }
            return string.Join("\n", lines);
        }

        #endregion

        #region Private & Public Raid Lifecycle

        private bool IsBridgeReady()
        {
            return RaidableBases != null && RaidableBases.IsLoaded
                && RaidableBases.Call("KittyApiVersion") is int v && v == RequiredBridgeVersion;
        }

        private void TryStartPrivateRaid(BasePlayer player, string poolKey, bool free)
        {
            if (!ready || !settings.Enabled || !IsBridgeReady())
            {
                Tell(player, Msg(player, "NotReady"));
                return;
            }
            if (!settings.Pools.TryGetValue(poolKey, out PoolConfig pool) || pool.Templates.Count == 0)
            {
                Tell(player, Msg(player, "UnknownPool"));
                return;
            }
            if (!busyPlayers.Add(player.userID))
            {
                Tell(player, Msg(player, "Busy"));
                return;
            }

            try
            {
                if (store.Purchases.Exists(r => !r.Public && r.Owner == player.userID && (r.State == "review" || r.State == "refund_due")))
                {
                    Tell(player, Msg(player, "PendingReview"));
                    return;
                }

                int openPrivate = 0;
                foreach (RaidRecord r in store.Purchases)
                {
                    if (!r.Public && (r.State == "queued" || r.State == "active")) openPrivate++;
                }
                if (openPrivate >= settings.MaxConcurrent)
                {
                    Tell(player, Msg(player, "ServerCap", settings.MaxConcurrent));
                    return;
                }

                long now = NowUnix();
                if (!free && store.Cooldowns.TryGetValue(player.userID, out long cdUntil) && cdUntil > now)
                {
                    Tell(player, Msg(player, "Cooldown", FormatDuration(player, cdUntil - now)));
                    return;
                }

                List<ulong> members = CollectTeamSnapshot(player.userID);
                foreach (ulong m in members)
                {
                    if (FindOpenRaidForMember(m) != null)
                    {
                        Tell(player, Msg(player, "AlreadyActive"));
                        return;
                    }
                }

                string template = pool.Templates[UnityEngine.Random.Range(0, pool.Templates.Count)];
                string validateErr = RaidableBases.Call("KittyValidate", template, pool.LootTable) as string;
                if (!string.IsNullOrEmpty(validateErr))
                {
                    Tell(player, Msg(player, "TemplateInvalid", RaidFailureReason(player, validateErr)));
                    return;
                }

                double price = free ? 0.0 : pool.Price;
                if (price > 0.0)
                {
                    if (Economics == null || !Economics.IsLoaded)
                    {
                        Tell(player, Msg(player, "EconomyDown"));
                        return;
                    }
                    double bal = GetBalance(player.UserIDString);
                    if (bal < price)
                    {
                        Tell(player, Msg(player, "NotEnoughCoins", FormatCoins(player, price), FormatCoins(player, bal)));
                        return;
                    }
                    if (!(Economics.Call("Withdraw", player.UserIDString, price) is bool paid && paid))
                    {
                        Tell(player, Msg(player, "ChargeFailed"));
                        return;
                    }
                }

                var rec = new RaidRecord
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Public = false,
                    Owner = player.userID,
                    Members = members,
                    Pool = poolKey,
                    Template = template,
                    Price = price,
                    State = "queued",
                    Created = now
                };
                AddPurchase(rec);
                dirty = true;

                string markerName = RaidMarkerName(poolKey, false);
                string spawnErr = RaidableBases.Call(
                    "KittySpawn",
                    rec.Id,
                    template,
                    player,
                    pool.Radius,
                    pool.LootTable,
                    new List<ulong>(members),
                    markerName,
                    pool.MarkerColor) as string;

                if (!string.IsNullOrEmpty(spawnErr))
                {
                    CancelAndRefund(rec, spawnErr);
                    // TryRefund already sent the reason and the exact amount after a successful deposit.
                    if (rec.State == "refunded") return;
                    string refund = price > 0 ? Msg(player, "RefundPendingSuffix") : string.Empty;
                    Tell(player, Msg(player, "SpawnFailed", RaidFailureReason(player, spawnErr), refund));
                    return;
                }

                SaveStore(false);
                Tell(player, Msg(player, "Queued", PoolLabel(player, poolKey, pool)));
            }
            finally
            {
                busyPlayers.Remove(player.userID);
            }
        }

        private void TickPollAndPublicRefill()
        {
            if (!ready || unloading || !IsBridgeReady()) return;

            long now = NowUnix();
            int queuedCount = 0;

            foreach (RaidRecord rec in new List<RaidRecord>(store.Purchases))
            {
                if (rec.State == "refund_due")
                {
                    TryRefund(rec);
                    continue;
                }
                if (rec.State != "queued" && rec.State != "active") continue;

                BridgeStatus status = QueryStatus(rec.Id);
                bool gone = status == null || status.State == "missing" || status.State == "ended" || status.State == "cancelled";

                if (!gone && status.HasLocation)
                {
                    activeZones[rec.Id] = new RaidZone
                    {
                        RaidId = rec.Id,
                        Center = new Vector3(status.X, status.Y, status.Z),
                        Radius = status.Radius > 0f ? status.Radius : GetPoolRadius(rec.Pool)
                    };
                }

                if (rec.State == "queued")
                {
                    if (gone)
                    {
                        if (rec.Public) CloseRaid(rec, "生成取消");
                        else CancelAndRefund(rec, "RefundReasonIncomplete");
                        continue;
                    }
                    if (status.Delivered)
                    {
                        rec.State = "active";
                        rec.Delivered = now;
                        dirty = true;

                        long deadline = rec.Public
                            ? now + settings.Public.UnclaimedMinutes * 60L
                            : now + settings.MaxRaidMinutes * 60L;
                        RaidableBases.Call("KittySetDeadline", rec.Id, deadline);

                        if (rec.Public)
                        {
                            Puts($"Public raid ready: {rec.Pool}/{rec.Slot} {rec.Template}");
                        }
                        else
                        {
                            if (settings.CooldownSeconds > 0 && rec.Price > 0)
                            {
                                store.Cooldowns[rec.Owner] = now + settings.CooldownSeconds;
                            }
                            BasePlayer owner = BasePlayer.FindByID(rec.Owner);
                            if (owner != null && owner.IsConnected)
                            {
                                settings.Pools.TryGetValue(rec.Pool, out PoolConfig pcfg);
                                Tell(owner, Msg(owner, "PrivateReady", PoolLabel(owner, rec.Pool, pcfg), PositionToGrid(new Vector3(status.X, 0f, status.Z))));
                            }
                        }
                        continue;
                    }

                    if (now - rec.Created >= settings.SpawnTimeoutSeconds)
                    {
                        if (rec.Public)
                        {
                            RaidableBases.Call("KittyCancel", rec.Id);
                            CloseRaid(rec, "公共生成超时");
                        }
                        else
                        {
                            CancelAndRefund(rec, "RefundReasonTimeout");
                        }
                        continue;
                    }

                    queuedCount++;
                }
                else if (rec.State == "active")
                {
                    long limitSeconds = rec.Public
                        ? (rec.Owner == 0 ? settings.Public.UnclaimedMinutes * 60L : settings.Public.ClaimedMinutes * 60L)
                        : settings.MaxRaidMinutes * 60L;
                    long baseTime = rec.Public && rec.Owner != 0 && rec.Claimed > 0 ? rec.Claimed : rec.Delivered;
                    bool expired = baseTime > 0 && (now - baseTime >= limitSeconds);

                    if (gone || expired)
                    {
                        if (expired && !gone) RaidableBases.Call("KittyCancel", rec.Id);
                        CloseRaid(rec, expired ? "超时结束" : "已结束");
                    }
                }
            }

            // Serial public raid refill (only when nothing is currently queued)
            if (queuedCount == 0 && settings.Enabled && settings.Public.Enabled)
            {
                if (!settings.Public.PauseWhenEmpty || BasePlayer.activePlayerList.Count > 0)
                {
                    TrySpawnNextPublicRaid(now);
                }
            }
        }

        private void TrySpawnNextPublicRaid(long now)
        {
            foreach (KeyValuePair<string, int> pair in settings.Public.Counts)
            {
                string poolKey = pair.Key;
                int quota = Mathf.Clamp(pair.Value, 0, 10);
                if (quota <= 0 || !settings.Pools.TryGetValue(poolKey, out PoolConfig pool) || pool.Templates.Count == 0) continue;

                for (int slot = 0; slot < quota; slot++)
                {
                    string slotKey = poolKey + "/" + slot;
                    if (store.Purchases.Exists(r => r.Public && r.Pool == poolKey && r.Slot == slot && (r.State == "queued" || r.State == "active")))
                    {
                        continue;
                    }
                    if (store.PublicNext.TryGetValue(slotKey, out long nextAt) && nextAt > now)
                    {
                        continue;
                    }

                    string template = pool.Templates[UnityEngine.Random.Range(0, pool.Templates.Count)];
                    string valErr = RaidableBases.Call("KittyValidate", template, pool.LootTable) as string;
                    if (!string.IsNullOrEmpty(valErr))
                    {
                        store.PublicNext[slotKey] = now + 60;
                        dirty = true;
                        continue;
                    }

                    var rec = new RaidRecord
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Public = true,
                        Slot = slot,
                        Owner = 0UL,
                        Pool = poolKey,
                        Template = template,
                        State = "queued",
                        Created = now
                    };
                    AddPurchase(rec);
                    dirty = true;

                    string markerName = RaidMarkerName(poolKey, true);
                    float lootScale = GetPublicLootScale(poolKey);
                    string err = lootScale < 0.999f
                        ? RaidableBases.Call(
                            "KittySpawnPublicScaled",
                            rec.Id,
                            template,
                            pool.Radius,
                            pool.LootTable,
                            markerName,
                            pool.MarkerColor,
                            lootScale) as string
                        : RaidableBases.Call(
                            "KittySpawnPublic",
                            rec.Id,
                            template,
                            pool.Radius,
                            pool.LootTable,
                            markerName,
                            pool.MarkerColor) as string;

                    if (!string.IsNullOrEmpty(err))
                    {
                        RemovePurchase(rec);
                        store.PublicNext[slotKey] = now + 60;
                        dirty = true;
                    }
                    return; // Spawn at most 1 public raid per tick
                }
            }
        }

        private float GetPublicLootScale(string poolKey)
        {
            if (settings?.Public?.LootScales != null && !string.IsNullOrEmpty(poolKey) &&
                settings.Public.LootScales.TryGetValue(poolKey, out float scale))
            {
                return Mathf.Clamp(scale, 0.1f, 1.0f);
            }
            return 1.0f;
        }

        private void CancelAndRefund(RaidRecord rec, string reason)
        {
            RaidableBases?.Call("KittyCancel", rec.Id);
            RaidableBases?.Call("KittyForget", rec.Id);
            activeZones.Remove(rec.Id);

            rec.Note = reason;
            if (rec.Price <= 0)
            {
                rec.State = "closed";
                RemovePurchase(rec);
                dirty = true;
                return;
            }

            rec.State = "refund_due";
            dirty = true;
            TryRefund(rec);
        }

        private void TryRefund(RaidRecord rec)
        {
            if (rec == null || rec.Price <= 0 || Economics == null || !Economics.IsLoaded) return;

            try
            {
                if (Economics.Call("Deposit", rec.Owner.ToString(CultureInfo.InvariantCulture), rec.Price) is bool ok && ok)
                {
                    rec.State = "refunded";
                    RemovePurchase(rec);
                    dirty = true;
                    SaveStore(false);
                    BasePlayer owner = BasePlayer.FindByID(rec.Owner);
                    if (owner != null && owner.IsConnected)
                    {
                        Tell(owner, Msg(owner, "Refunded", RaidFailureReason(owner, rec.Note), FormatCoins(owner, rec.Price)));
                    }
                    return;
                }
            }
            catch (Exception ex)
            {
                PrintError("KittyRaidExtensions refund error: " + ex);
            }

            rec.State = "review";
            dirty = true;
            SaveStore(true);
        }

        private void CloseRaid(RaidRecord rec, string note)
        {
            if (rec == null) return;
            activeZones.Remove(rec.Id);
            RaidableBases?.Call("KittyForget", rec.Id);

            if (rec.Public)
            {
                string slotKey = rec.Pool + "/" + rec.Slot;
                int refill = UnityEngine.Random.Range(settings.Public.RefillMinSeconds, settings.Public.RefillMaxSeconds + 1);
                store.PublicNext[slotKey] = NowUnix() + refill;

                if (rec.Owner == 0UL)
                {
                    KillProtectedDropsForRaid(rec.Id);
                }
            }

            rec.State = "closed";
            rec.Note = note;
            RemovePurchase(rec);
            dirty = true;
        }

        private void CleanupAllOpenRaids(bool refundQueuedPrivate)
        {
            if (store?.Purchases == null) return;
            foreach (RaidRecord rec in new List<RaidRecord>(store.Purchases))
            {
                if (rec.State != "queued" && rec.State != "active") continue;
                BridgeStatus status = IsBridgeReady() ? QueryStatus(rec.Id) : null;
                RaidableBases?.Call("KittyCancel", rec.Id);
                RaidableBases?.Call("KittyForget", rec.Id);

                if (refundQueuedPrivate && !rec.Public && rec.State == "queued" && (status == null || !status.Delivered))
                {
                    CancelAndRefund(rec, "RefundReasonUnload");
                }
                else
                {
                    CloseRaid(rec, "卸载清理");
                }
            }
        }

        #endregion

        #region RaidableBases Bridge Hooks & Zone/Loot/Damage Protection

        private void OnKittyRaidLocation(string requestId, Vector3 position, float radius)
        {
            if (string.IsNullOrEmpty(requestId)) return;
            activeZones[requestId] = new RaidZone { RaidId = requestId, Center = position, Radius = radius };
            EnforceZones();
        }

        private object OnKittyRaidClaim(string requestId, BasePlayer player)
        {
            if (string.IsNullOrEmpty(requestId) || player == null || player.IsNpc) return false;
            RaidRecord raid = FindPurchaseById(requestId);
            if (raid == null || !raid.Public || (raid.State != "active" && raid.State != "queued")) return false;

            if (raid.Owner != 0UL)
            {
                return raid.Owner == player.userID ? (object)new List<ulong>(raid.Members) : false;
            }

            List<ulong> members = CollectTeamSnapshot(player.userID);
            foreach (ulong m in members)
            {
                RaidRecord existing = FindOpenRaidForMember(m);
                if (existing != null && existing.Id != raid.Id)
                {
                    Tell(player, Msg(player, "AlreadyActive"));
                    return false;
                }
            }

            long now = NowUnix();
            raid.Owner = player.userID;
            raid.Members = members;
            raid.Claimed = now;
            dirty = true;
            SaveStore(false);

            NextTick(() =>
            {
                RaidableBases?.Call("KittySetDeadline", raid.Id, now + settings.Public.ClaimedMinutes * 60L);
                EnforceZones();
            });

            Tell(player, Msg(player, "PublicClaimed"));
            return new List<ulong>(members);
        }

        private void OnPlayerEnteredRaidableBase(BasePlayer player, Vector3 position)
        {
            CheckSinglePlayerZone(player);
        }

        private void OnRaidableBaseCompleted(
            Vector3 location, int mode, bool allowPvP, string id, float spawnTime, float loadTime, float loadTime2,
            ulong ownerId, BasePlayer owner, List<BasePlayer> raiders, List<BasePlayer> intruders, List<BaseEntity> entities,
            string baseName, DateTime spawnDateTime, DateTime despawnDateTime, float protectionRadius, int lootRemaining)
        {
            if (!ready || store?.Purchases == null) return;

            RaidZone zone = FindZoneAt(location);
            if (zone == null) return;

            RaidRecord raid = FindPurchaseById(zone.RaidId);
            if (raid == null) return;

            // Exclude free admin test spawns (/kittyraid spawn)
            if (!raid.Public && raid.Price <= 0) return;

            if (settledXpRaids.Count > 1024) settledXpRaids.Clear();
            if (!settledXpRaids.Add(raid.Id)) return;

            var recipients = new HashSet<ulong>();
            if (raiders != null)
            {
                for (int i = 0; i < raiders.Count; i++)
                {
                    BasePlayer rp = raiders[i];
                    if (rp != null && !rp.IsNpc && rp.userID.IsSteamId() && IsRaidOwnerOrMember(raid, rp.userID))
                    {
                        recipients.Add(rp.userID);
                    }
                }
            }
            if (recipients.Count == 0 && raid.Owner.IsSteamId())
            {
                recipients.Add(raid.Owner);
            }
            if (recipients.Count == 0) return;

            string key = (raid.Public ? "raid.public." : "raid.") + raid.Pool;
            if (CatExperience != null && CatExperience.IsLoaded)
            {
                CatExperience.Call("AwardEventXp", key, recipients, !raid.Public);
            }
            if (CatRaidMe != null && CatRaidMe.IsLoaded)
            {
                CatRaidMe.Call("TryDeliverEventDrop", recipients, key);
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player != null && !player.IsNpc) timer.Once(1f, () => CheckSinglePlayerZone(player));
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            lastOutside.Remove(player.userID);
            deniedNoticeAt.Remove(player.userID);
            busyPlayers.Remove(player.userID);
        }

        private void OnPlayerRespawned(BasePlayer player)
        {
            CheckSinglePlayerZone(player);
        }

        private void EnforceZones()
        {
            if (activeZones.Count == 0) return;
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                CheckSinglePlayerZone(p);
            }
        }

        private void CheckSinglePlayerZone(BasePlayer player)
        {
            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead()) return;

            RaidZone deniedZone = FindDeniedZoneForPlayer(player, player.transform.position);
            if (deniedZone == null)
            {
                lastOutside[player.userID] = player.transform.position;
                return;
            }

            EjectPlayer(player, deniedZone);
        }

        private void EjectPlayer(BasePlayer player, RaidZone zone)
        {
            Vector3 safe = FindSafeEjectPosition(player, zone);
            player.GetMounted()?.DismountPlayer(player, true);
            player.SetParent(null, true);
            player.EndLooting();
            player.Teleport(safe);
            NotifyDenied(player, Msg(player, "DeniedOutside"));
        }

        private Vector3 FindSafeEjectPosition(BasePlayer player, RaidZone zone)
        {
            if (lastOutside.TryGetValue(player.userID, out Vector3 prev) && IsSafeEjectSpot(player, prev))
            {
                return prev;
            }

            float[] rings = { zone.Radius + 12f, zone.Radius + 27f, zone.Radius + 45f, zone.Radius + 75f };
            for (int r = 0; r < rings.Length; r++)
            {
                for (int a = 0; a < 16; a++)
                {
                    float rad = a * (Mathf.PI * 2f / 16f);
                    Vector3 candidate = zone.Center + new Vector3(Mathf.Cos(rad) * rings[r], 0f, Mathf.Sin(rad) * rings[r]);
                    if (TryGroundSafeSpot(player, candidate, out Vector3 grounded)) return grounded;
                }
            }

            // Fallback: push outward along terrain (never kick the player!)
            Vector3 away = player.transform.position - zone.Center;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            Vector3 fallback = zone.Center + away.normalized * (zone.Radius + 20f);
            float y = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(fallback) : player.transform.position.y;
            return new Vector3(fallback.x, y + 0.5f, fallback.z);
        }

        private bool TryGroundSafeSpot(BasePlayer player, Vector3 xz, out Vector3 spot)
        {
            spot = xz;
            float terrainY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(xz) : xz.y;
            Vector3 origin = new Vector3(xz.x, terrainY + 6f, xz.z);
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 14f,
                LayerMask.GetMask("Terrain", "World", "Construction", "Deployed"), QueryTriggerInteraction.Ignore))
            {
                return false;
            }
            if (hit.normal.y < 0.65f) return false;
            Vector3 pos = hit.point + Vector3.up * 0.2f;
            if (!IsSafeEjectSpot(player, pos)) return false;
            spot = pos;
            return true;
        }

        private bool IsSafeEjectSpot(BasePlayer player, Vector3 pos)
        {
            if (FindDeniedZoneForPlayer(player, pos) != null) return false;
            if (WaterLevel.Test(pos + Vector3.up * 0.25f, true, true, player)) return false;
            return !Physics.CheckCapsule(pos + Vector3.up * 0.5f, pos + Vector3.up * 1.5f, 0.4f,
                LayerMask.GetMask("Construction", "World", "Deployed"));
        }

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (activeZones.Count == 0 || entity == null) return;
            if (!(entity is DroppedItemContainer) && !(entity is LootableCorpse) && !(entity is DroppedItem)) return;

            Vector3 spawnPos = entity.transform.position;
            if (spawnPos != Vector3.zero && !IsNearAnyZone(spawnPos, 15f)) return;

            NextTick(() =>
            {
                if (entity == null || entity.IsDestroyed || entity.net == null || activeZones.Count == 0) return;
                if (IsPlayerBelonging(entity)) return;

                RaidZone zone = FindZoneAt(entity.transform.position);
                if (zone == null) return;
                RaidRecord raid = FindPurchaseById(zone.RaidId);
                if (raid != null && raid.Public)
                {
                    protectedDrops[entity.net.ID.Value] = raid.Id;
                }
            });
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (protectedDrops.Count == 0) return;
            if (entity?.net == null) return;
            protectedDrops.Remove(entity.net.ID.Value);
        }

        private object CanLootEntity(BasePlayer player, BaseEntity entity) => CheckInteraction(player, entity);
        private object OnItemPickup(Item item, BasePlayer player) => CheckInteraction(player, item?.GetWorldEntity());
        private object CanPickupEntity(BasePlayer player, BaseEntity entity) => CheckInteraction(player, entity);
        private object CanUseLockedEntity(BasePlayer player, BaseLock baseLock) => CheckInteraction(player, baseLock?.GetParentEntity() ?? baseLock);

        private object CheckInteraction(BasePlayer player, BaseEntity entity)
        {
            if (activeZones.Count == 0 && protectedDrops.Count == 0) return null;
            if (player == null || player.IsNpc) return null;

            if (entity?.net != null && protectedDrops.TryGetValue(entity.net.ID.Value, out string dropRaidId))
            {
                RaidRecord raid = FindPurchaseById(dropRaidId);
                if (raid != null)
                {
                    if (raid.Owner == 0UL)
                    {
                        NotifyDenied(player, Msg(player, "ClaimFirst"));
                        return false;
                    }
                    if (!IsRaidOwnerOrMember(raid, player.userID))
                    {
                        NotifyDenied(player, Msg(player, "LootLocked"));
                        return false;
                    }
                }
            }

            if (entity != null)
            {
                RaidZone entZone = FindZoneAt(entity.transform.position);
                if (entZone != null)
                {
                    RaidRecord raid = FindPurchaseById(entZone.RaidId);
                    if (raid != null)
                    {
                        if (raid.Public && raid.Owner == 0UL)
                        {
                            NotifyDenied(player, Msg(player, "ClaimFirst"));
                            return false;
                        }
                        if (!CanPlayerAccessRaid(raid, player))
                        {
                            NotifyDenied(player, Msg(player, "LootLocked"));
                            return false;
                        }
                    }
                }
            }

            if (FindDeniedZoneForPlayer(player, player.transform.position) != null)
            {
                NotifyDenied(player, Msg(player, "LootLocked"));
                return false;
            }

            return null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (activeZones.Count == 0 || victim == null || hit == null) return null;

            BasePlayer attacker = hit.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId()) return null;

            if (!HasRestrictedZoneAt(attacker.userID, victim.transform.position)
                && !HasRestrictedZoneAt(attacker.userID, attacker.transform.position))
            {
                return null;
            }

            if (permission.UserHasPermission(attacker.UserIDString, PermBypass)) return null;

            hit.damageTypes.Clear();
            hit.DidHit = false;
            hit.DoHitEffects = false;
            NotifyDenied(attacker, Msg(attacker, "BaseLocked"));
            return true;
        }

        #endregion

        #region Helpers

        private BridgeStatus QueryStatus(string requestId)
        {
            string raw = RaidableBases?.Call("KittyStatus", requestId) as string;
            if (string.IsNullOrEmpty(raw)) return null;
            try
            {
                return JsonConvert.DeserializeObject<BridgeStatus>(raw);
            }
            catch
            {
                return null;
            }
        }

        private RaidZone FindZoneAt(Vector3 pos)
        {
            foreach (RaidZone z in activeZones.Values)
            {
                if (FlatDistanceSqr(pos, z.Center) <= z.Radius * z.Radius) return z;
            }
            return null;
        }

        private bool IsNearAnyZone(Vector3 pos, float margin)
        {
            foreach (RaidZone z in activeZones.Values)
            {
                float limit = z.Radius + margin;
                if (FlatDistanceSqr(pos, z.Center) <= limit * limit) return true;
            }
            return false;
        }

        private bool HasRestrictedZoneAt(ulong userId, Vector3 pos)
        {
            foreach (RaidZone z in activeZones.Values)
            {
                if (FlatDistanceSqr(pos, z.Center) > z.Radius * z.Radius) continue;
                RaidRecord raid = FindPurchaseById(z.RaidId);
                if (raid != null && !IsPublicUnclaimedOrMember(raid, userId)) return true;
            }
            return false;
        }

        private RaidZone FindDeniedZoneForPlayer(BasePlayer player, Vector3 pos)
        {
            foreach (RaidZone z in activeZones.Values)
            {
                if (FlatDistanceSqr(pos, z.Center) > z.Radius * z.Radius) continue;
                RaidRecord raid = FindPurchaseById(z.RaidId);
                if (raid != null && !CanPlayerAccessRaid(raid, player)) return z;
            }
            return null;
        }

        private static bool IsPublicUnclaimedOrMember(RaidRecord raid, ulong userId)
        {
            if (raid == null) return true;
            if (raid.Public && raid.Owner == 0UL) return true;
            return IsRaidOwnerOrMember(raid, userId);
        }

        private bool CanPlayerAccessRaid(RaidRecord raid, BasePlayer player)
        {
            if (raid == null || player == null) return true;
            if (IsPublicUnclaimedOrMember(raid, player.userID)) return true;
            return permission.UserHasPermission(player.UserIDString, PermBypass);
        }

        private static bool IsRaidOwnerOrMember(RaidRecord raid, ulong userId)
        {
            return raid.Owner == userId || (raid.Members != null && raid.Members.Contains(userId));
        }

        private RaidRecord FindOpenRaidForMember(ulong userId)
        {
            foreach (RaidRecord r in store.Purchases)
            {
                if (r.State != "queued" && r.State != "active") continue;
                if (IsRaidOwnerOrMember(r, userId)) return r;
            }
            return null;
        }

        private List<ulong> CollectTeamSnapshot(ulong ownerId)
        {
            var members = new HashSet<ulong> { ownerId };
            if (settings.IncludeTeamAtPurchase)
            {
                RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
                if (team?.members != null)
                {
                    foreach (ulong id in team.members) if (id != 0UL) members.Add(id);
                }
            }
            return new List<ulong>(members);
        }

        private float GetPoolRadius(string poolKey)
        {
            return settings.Pools.TryGetValue(poolKey, out PoolConfig p) ? p.Radius : 60f;
        }

        private static bool IsPlayerBelonging(BaseEntity entity)
        {
            if (entity is DroppedItem di && di.DroppedBy != 0UL) return true;
            if (entity is DroppedItemContainer dic && dic.playerSteamID >= SteamIdMin) return true;
            if (entity is PlayerCorpse pc && pc.playerSteamID >= SteamIdMin) return true;
            return false;
        }

        private void KillProtectedDropsForRaid(string raidId)
        {
            foreach (KeyValuePair<ulong, string> pair in new List<KeyValuePair<ulong, string>>(protectedDrops))
            {
                if (pair.Value != raidId) continue;
                protectedDrops.Remove(pair.Key);
                BaseEntity ent = BaseNetworkable.serverEntities.Find(new NetworkableId(pair.Key)) as BaseEntity;
                if (ent != null && !ent.IsDestroyed) ent.Kill();
            }
        }

        private void KillAllProtectedDrops()
        {
            foreach (ulong id in new List<ulong>(protectedDrops.Keys))
            {
                BaseEntity ent = BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity;
                if (ent != null && !ent.IsDestroyed) ent.Kill();
            }
            protectedDrops.Clear();
        }

        private void Tell(BasePlayer player, string message)
        {
            if (player != null && player.IsConnected) SendReply(player, Msg(player, "Prefix") + message);
        }

        private void NotifyDenied(BasePlayer player, string message)
        {
            if (player == null || !player.IsConnected) return;
            float now = Time.realtimeSinceStartup;
            if (deniedNoticeAt.TryGetValue(player.userID, out float last) && now - last < 5f) return;
            deniedNoticeAt[player.userID] = now;
            Tell(player, message);
        }

        private double GetBalance(string userId)
        {
            object res = Economics?.Call("Balance", userId);
            return res != null ? Convert.ToDouble(res, CultureInfo.InvariantCulture) : 0.0;
        }

        private string FormatDuration(BasePlayer player, long seconds)
        {
            if (seconds < 1) seconds = 1;
            string code = PlayerLanguage(player?.UserIDString);
            long mins = seconds / 60;
            long secs = seconds % 60;
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                if (mins <= 0) return $"{seconds} 秒";
                return secs == 0 ? $"{mins} 分钟" : $"{mins} 分 {secs} 秒";
            }
            if (code == "ru")
            {
                if (mins <= 0) return $"{seconds} с";
                return secs == 0 ? $"{mins} мин" : $"{mins} мин {secs} с";
            }
            if (mins <= 0) return $"{seconds}s";
            return secs == 0 ? $"{mins} min" : $"{mins}m {secs}s";
        }

        private static string PositionToGrid(Vector3 pos)
        {
            const float cellSize = 146.3f;
            float half = World.Size * 0.5f;
            int col = Mathf.Max(0, Mathf.FloorToInt((pos.x + half) / cellSize));
            int row = Mathf.Max(0, Mathf.FloorToInt((half - pos.z) / cellSize));
            string letters = string.Empty;
            int n = col;
            do
            {
                letters = (char)('A' + (n % 26)) + letters;
                n = n / 26 - 1;
            } while (n >= 0);
            return letters + row;
        }

        private static string EnglishDifficulty(string poolKey)
        {
            switch (poolKey)
            {
                case "easy": return "Easy";
                case "normal": return "Normal";
                case "hard": return "Hard";
                case "expert": return "Expert";
                case "nightmare": return "Nightmare";
                default: return poolKey;
            }
        }

        private static float FlatDistanceSqr(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        private static long NowUnix()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        #endregion
    }
}
