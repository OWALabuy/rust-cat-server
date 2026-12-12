using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Daily Rewards", "OWALabuy", "1.0.0")]
    [Description("Daily playtime milestones, 8-day sign-in cycle, draw tickets, and limited event gifts without OnPlayerInput or WAL bloat.")]
    public sealed class DailyRewards : RustPlugin
    {
        private const string MainPanel = "DailyRewards.Panel";
        private const string EventPanel = "DailyRewards.EventPanel";
        private const string MainOverlay = "Overlay";

        [PluginReference]
        private Plugin Economics;

        [PluginReference]
        private Plugin HeliChallenge;

        private PluginConfig settings;
        private StoreData data;
        private bool ready;
        private bool dirty;

        private Timer sampleTimer;
        private Timer saveTimer;
        private int tickCount;

        // Runtime-only player tracking (zero OnPlayerInput!)
        private readonly Dictionary<ulong, ActivitySample> activity = new Dictionary<ulong, ActivitySample>();
        private readonly Dictionary<ulong, DateTime> drawCooldowns = new Dictionary<ulong, DateTime>();
        private readonly Dictionary<ulong, MainUiSession> mainSessions = new Dictionary<ulong, MainUiSession>();
        private readonly Dictionary<ulong, EventUiSession> eventSessions = new Dictionary<ulong, EventUiSession>();

        #region Config & Data Models

        private sealed class RewardDef
        {
            [JsonProperty("Item shortname (empty for Economics)")] public string Shortname = string.Empty;
            [JsonProperty("Amount")] public int Amount = 1;
            [JsonProperty("Chinese name")] public string NameZh = string.Empty;
            [JsonProperty("English name")] public string NameEn = string.Empty;
            [JsonProperty("Weight out of 1000 (draw only)")] public int Weight;
            [JsonProperty("HeliChallenge tier (empty for ordinary item)")] public string HeliTier = string.Empty;
        }

        private sealed class CycleDayDef
        {
            [JsonProperty("Cat coins")] public int CatCoins;
            [JsonProperty("Extra items")] public List<RewardDef> Extra = new List<RewardDef>();
        }

        private sealed class EventScheduleDef
        {
            [JsonProperty("startUtc")] public string StartUtc = string.Empty;
            [JsonProperty("endUtc")] public string EndUtc = string.Empty;
            [JsonProperty("wipeScope")] public string WipeScope = "any";
        }

        private sealed class EventClaimPolicyDef
        {
            [JsonProperty("mode")] public string Mode = "perWipe";
            [JsonProperty("max")] public int Max = 1;
        }

        private sealed class EventThemeDef
        {
            [JsonProperty("style")] public string Style = string.Empty;
            [JsonProperty("background")] public string Background = "0.18 0.22 0.27 0.96";
            [JsonProperty("accent")] public string Accent = "0.65 0.47 0.25 1";
            [JsonProperty("cardImage")] public string CardImage = string.Empty;
        }

        private sealed class EventCopyLocale
        {
            [JsonProperty("title")] public string Title = string.Empty;
            [JsonProperty("summary")] public string Summary = string.Empty;
            [JsonProperty("body")] public string Body = string.Empty;
            [JsonProperty("claim")] public string Claim = string.Empty;
        }

        private sealed class EventCopyDef
        {
            [JsonProperty("zh")] public EventCopyLocale Zh = new EventCopyLocale();
            [JsonProperty("en")] public EventCopyLocale En = new EventCopyLocale();
        }

        private sealed class EventDrawGrantDef
        {
            [JsonProperty("poolId")] public string PoolId = "daily";
            [JsonProperty("count")] public int Count;
            [JsonProperty("lifetimeResetCycles")] public int LifetimeResetCycles = 7;
        }

        private sealed class EventRewardsDef
        {
            [JsonProperty("catCoins")] public int CatCoins;
            [JsonProperty("items")] public List<RewardDef> Items = new List<RewardDef>();
            [JsonProperty("drawGrants")] public List<EventDrawGrantDef> DrawGrants = new List<EventDrawGrantDef>();
        }

        private sealed class EventGiftDef
        {
            [JsonProperty("id")] public string Id = string.Empty;
            [JsonProperty("enabled")] public bool Enabled;
            [JsonProperty("order")] public int Order;
            [JsonProperty("schedule")] public EventScheduleDef Schedule = new EventScheduleDef();
            [JsonProperty("claimPolicy")] public EventClaimPolicyDef ClaimPolicy = new EventClaimPolicyDef();
            [JsonProperty("theme")] public EventThemeDef Theme = new EventThemeDef();
            [JsonProperty("copy")] public EventCopyDef Copy = new EventCopyDef();
            [JsonProperty("rewards")] public EventRewardsDef Rewards = new EventRewardsDef();
        }

        private sealed class PluginConfig
        {
            [JsonProperty("Enabled")] public bool Enabled = false;
            [JsonProperty("Shanghai reset hour")] public int ResetHour = 5;
            [JsonProperty("Minutes until sign-in")] public int SignInMinutes = 5;
            [JsonProperty("Minutes before inactivity pauses time")] public int IdleMinutes = 10;
            [JsonProperty("Ticket lifetime in daily reset cycles")] public int TicketDays = 7;
            [JsonProperty("Maximum unused tickets")] public int MaxTickets = 21;
            [JsonProperty("Thirty-minute item")] public RewardDef Thirty = new RewardDef { Shortname = "scrap", Amount = 500, NameZh = "废料", NameEn = "scrap" };
            [JsonProperty("Sixty-minute item")] public RewardDef Sixty = new RewardDef { Shortname = "charcoal", Amount = 10000, NameZh = "木炭", NameEn = "charcoal" };
            [JsonProperty("Ninety-minute item")] public RewardDef Ninety = new RewardDef { Shortname = "supply.signal", Amount = 1, NameZh = "简单武直烟", NameEn = "easy heli signal", HeliTier = "easy" };
            [JsonProperty("Draw pool", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<RewardDef> DrawPool = DefaultDrawPool();
            [JsonProperty("Eight-day base items", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<RewardDef> CycleBase = DefaultCycleBase();
            [JsonProperty("Eight-day sign-in rewards", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<CycleDayDef> CycleDays = DefaultCycleDays();
            [JsonProperty("Limited event gifts", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<EventGiftDef> EventGifts = new List<EventGiftDef>();
        }

        private sealed class PlayerRecord
        {
            public string Day = string.Empty;
            public double Seconds;
            public bool Signed;
            public bool LoginCounted;
            public int LifetimeLoginDays;
            public int Milestones;
            public string ReminderDay = string.Empty;
            public int CycleNumber = 1;
            public int CycleProgress;
            public int LastCycleDay;
        }

        private sealed class TicketRecord
        {
            public long Id;
            public ulong PlayerId;
            public string Source = string.Empty;
            public DateTime EarnedUtc;
            public DateTime ExpiresUtc;
            public long DrawClaimId;
            public string PoolId = "daily";
            public int LifetimeResetCycles = 7;
            public bool PendingActivation;
        }

        private sealed class ClaimRecord
        {
            public long Id;
            public ulong PlayerId;
            public string Source = string.Empty;
            public string Shortname = string.Empty;
            public int Amount;
            public string NameZh = string.Empty;
            public string NameEn = string.Empty;
            public string HeliTier = string.Empty;
            public string State = "pending";
            public DateTime CreatedUtc;
        }

        private sealed class StoreData
        {
            public long NextTicketId = 1;
            public long NextClaimId = 1;
            public Dictionary<ulong, PlayerRecord> Players = new Dictionary<ulong, PlayerRecord>();
            public List<TicketRecord> Tickets = new List<TicketRecord>();
            public List<ClaimRecord> Claims = new List<ClaimRecord>();
            public HashSet<string> EventClaims = new HashSet<string>(StringComparer.Ordinal);
            public Dictionary<string, string> EventWipes = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class ActivitySample
        {
            public Vector3 LastPos;
            public Quaternion LastRot;
            public DateTime LastActiveUtc;
            public DateTime LastSampleUtc;
        }

        private sealed class MainUiSession
        {
            public string View = "main";
            public string Notice;
            public string DrawResultText;
            public bool FromEvent;
        }

        private sealed class EventUiSession
        {
            public int Token;
            public int Page;
            public string SelectedId;
            public string Notice;
        }

        private static List<RewardDef> DefaultDrawPool()
        {
            return new List<RewardDef>
            {
                new RewardDef { Shortname = "cloth", Amount = 500, NameZh = "布", NameEn = "cloth", Weight = 350 },
                new RewardDef { Shortname = "lowgradefuel", Amount = 300, NameZh = "低级燃料", NameEn = "low grade fuel", Weight = 250 },
                new RewardDef { Shortname = "metal.fragments", Amount = 1500, NameZh = "金属碎片", NameEn = "metal fragments", Weight = 200 },
                new RewardDef { Shortname = "scrap", Amount = 1000, NameZh = "废料", NameEn = "scrap", Weight = 120 },
                new RewardDef { Shortname = "syringe.medical", Amount = 10, NameZh = "医疗针", NameEn = "medical syringes", Weight = 70 },
                new RewardDef { Shortname = "", Amount = 150, NameZh = "猫币", NameEn = "cat coins", Weight = 10 }
            };
        }

        private static List<RewardDef> DefaultCycleBase()
        {
            return new List<RewardDef>
            {
                new RewardDef { Shortname = "wood", Amount = 5000, NameZh = "木头", NameEn = "wood" },
                new RewardDef { Shortname = "stones", Amount = 5000, NameZh = "石头", NameEn = "stones" },
                new RewardDef { Shortname = "metal.fragments", Amount = 3000, NameZh = "金属碎片", NameEn = "metal fragments" }
            };
        }

        private static List<CycleDayDef> DefaultCycleDays()
        {
            return new List<CycleDayDef>
            {
                new CycleDayDef { CatCoins = 20, Extra = new List<RewardDef> { new RewardDef { Shortname = "scrap", Amount = 300, NameZh = "废料", NameEn = "scrap" }, new RewardDef { Shortname = "cloth", Amount = 500, NameZh = "布", NameEn = "cloth" } } },
                new CycleDayDef { CatCoins = 25, Extra = new List<RewardDef> { new RewardDef { Shortname = "lowgradefuel", Amount = 300, NameZh = "低级燃料", NameEn = "low grade fuel" }, new RewardDef { Shortname = "syringe.medical", Amount = 5, NameZh = "医疗针", NameEn = "medical syringes" }, new RewardDef { Shortname = "metal.refined", Amount = 50, NameZh = "高金", NameEn = "HQM" } } },
                new CycleDayDef { CatCoins = 30, Extra = new List<RewardDef> { new RewardDef { Shortname = "explosive.satchel", Amount = 15, NameZh = "豆罐炸药", NameEn = "satchel charges" }, new RewardDef { Shortname = "sulfur", Amount = 1000, NameZh = "硫磺", NameEn = "sulfur" } } },
                new CycleDayDef { CatCoins = 35, Extra = new List<RewardDef> { new RewardDef { Shortname = "rocket.launcher", Amount = 1, NameZh = "火箭发射器", NameEn = "rocket launcher" }, new RewardDef { Shortname = "ammo.rocket.basic", Amount = 4, NameZh = "普通火箭弹", NameEn = "rockets" }, new RewardDef { Shortname = "scrap", Amount = 400, NameZh = "废料", NameEn = "scrap" } } },
                new CycleDayDef { CatCoins = 40, Extra = new List<RewardDef> { new RewardDef { Shortname = "charcoal", Amount = 5000, NameZh = "木炭", NameEn = "charcoal" }, new RewardDef { Shortname = "ammo.rifle", Amount = 240, NameZh = "5.56 子弹", NameEn = "5.56 ammo" }, new RewardDef { Shortname = "syringe.medical", Amount = 10, NameZh = "医疗针", NameEn = "medical syringes" }, new RewardDef { Shortname = "metal.refined", Amount = 100, NameZh = "高金", NameEn = "HQM" } } },
                new CycleDayDef { CatCoins = 45, Extra = new List<RewardDef> { new RewardDef { Shortname = "ammo.rocket.hv", Amount = 10, NameZh = "高速火箭弹", NameEn = "HV rockets" }, new RewardDef { Shortname = "ammo.rocket.basic", Amount = 4, NameZh = "普通火箭弹", NameEn = "rockets" }, new RewardDef { Shortname = "lowgradefuel", Amount = 300, NameZh = "低级燃料", NameEn = "low grade fuel" } } },
                new CycleDayDef { CatCoins = 50, Extra = new List<RewardDef> { new RewardDef { Shortname = "ammo.rifle.explosive", Amount = 128, NameZh = "爆炸子弹", NameEn = "explosive ammo" }, new RewardDef { Shortname = "sulfur", Amount = 1500, NameZh = "硫磺", NameEn = "sulfur" }, new RewardDef { Shortname = "scrap", Amount = 500, NameZh = "废料", NameEn = "scrap" } } },
                new CycleDayDef { CatCoins = 75, Extra = new List<RewardDef> { new RewardDef { Shortname = "explosive.timed", Amount = 4, NameZh = "C4", NameEn = "C4" }, new RewardDef { Shortname = "ammo.rocket.basic", Amount = 4, NameZh = "普通火箭弹", NameEn = "rockets" }, new RewardDef { Shortname = "metal.refined", Amount = 150, NameZh = "高金", NameEn = "HQM" } } }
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
                PrintWarning("Invalid DailyRewards config; disabling: " + ex.Message);
                settings = new PluginConfig { Enabled = false };
            }

            settings.ResetHour = Mathf.Clamp(settings.ResetHour, 0, 23);
            settings.SignInMinutes = Mathf.Clamp(settings.SignInMinutes, 1, 30);
            settings.IdleMinutes = Mathf.Clamp(settings.IdleMinutes, 1, 60);
            settings.TicketDays = Mathf.Clamp(settings.TicketDays, 1, 30);
            settings.MaxTickets = Mathf.Clamp(settings.MaxTickets, settings.TicketDays * 3, 100);
            if (settings.DrawPool == null || settings.DrawPool.Count == 0) settings.DrawPool = DefaultDrawPool();
            if (settings.CycleBase == null) settings.CycleBase = DefaultCycleBase();
            if (settings.CycleDays == null || settings.CycleDays.Count != 8) settings.CycleDays = DefaultCycleDays();
            if (settings.EventGifts == null) settings.EventGifts = new List<EventGiftDef>();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "Facility Daily Check-In",
                ["Status"] = "Active today: {0}/90m | Login days: {1} | Resets {2}",
                ["SignedState"] = "Checked in today",
                ["CanSign"] = "Check-in ready",
                ["SignProgress"] = "Play {0} active min to check in ({1}/{0})",
                ["SignButton"] = "Check In",
                ["CycleButton"] = "8-Day Loop",
                ["CycleBadge"] = "Cycle {0} · Day {1}/8",
                ["CycleStage"] = "8-Day Loop · Cycle {0} ({1}/8 done)",
                ["CycleLegacy"] = "Missed days never reset",
                ["CycleBase"] = "Every check-in: {0}",
                ["CycleDayLine"] = "Day {0}: {1}",
                ["CycleSigned"] = "Claimed",
                ["Locked"] = "Locked",
                ["Paid"] = "Claimed",
                ["Pending"] = "Pending",
                ["Review"] = "Staff Check",
                ["Ticket"] = "1 draw ticket",
                ["Tickets"] = "Draw tickets: {0}/{1}",
                ["DrawButton"] = "Draw (1 Ticket)",
                ["CollectButton"] = "Collect Pending",
                ["CollectBusy"] = "Collecting...",
                ["PendingButton"] = "Pending ({0})",
                ["BackButton"] = "Back",
                ["PendingTitle"] = "Pending Rewards",
                ["LatestEight"] = "Showing latest 8 pending entries.",
                ["Claims"] = "Pending: {0} | Staff check: {1}",
                ["Unavailable"] = "Daily check-in unavailable.",
                ["OpenOnly"] = "Type /daily to open the check-in panel.",
                ["AlreadySigned"] = "Already checked in today.",
                ["NotYet"] = "Play {0} active minutes to unlock check-in.",
                ["Signed"] = "Checked in! Rewards sent (overflow saved under Pending).",
                ["NoTickets"] = "No draw tickets left. Earn more via check-in or 60/90m playtime.",
                ["DrawResult"] = "Won {0} x{1}!",
                ["LatestDraw"] = "Last draw: {0} x{1}",
                ["DrawBusy"] = "Wait 2 seconds between draws.",
                ["ResultTitle"] = "Draw Result",
                ["Acknowledge"] = "OK",
                ["NothingToCollect"] = "No pending rewards.",
                ["Collected"] = "Collected {0} reward(s).",
                ["DrawPending"] = "Won {0} x{1} — saved under Pending.",
                ["DeliveryUnavailable"] = "Reward delivery unavailable. Try again later.",
                ["EconomicsMissing"] = "Economy offline; coins saved under Pending.",
                ["CoinLimit"] = "Wallet cap reached; coins saved under Pending.",
                ["HeliMissing"] = "Heli service offline; signal saved under Pending.",
                ["InventoryFull"] = "Need {0} free bag slot(s); saved under Pending.",
                ["NeedsReview"] = "Delivery interrupted. Contact staff to verify.",
                ["Reminder"] = "Daily rewards ready or a draw ticket is expiring — run /daily."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Title"] = "园区每日打卡",
                ["Status"] = "今日活跃：{0}/90 分 | 累计登录：{1} 天 | 重置：{2}",
                ["SignedState"] = "今日已打卡",
                ["CanSign"] = "可以打卡",
                ["SignProgress"] = "活跃满 {0} 分钟解锁打卡（{1}/{0}）",
                ["SignButton"] = "立即打卡",
                ["CycleButton"] = "八日循环",
                ["CycleBadge"] = "第 {0} 轮 · 第 {1}/8 天",
                ["CycleStage"] = "八日打卡 · 第 {0} 轮（已完成 {1}/8 天）",
                ["CycleLegacy"] = "断签不清零",
                ["CycleBase"] = "每日基础：{0}",
                ["CycleDayLine"] = "第 {0} 天：{1}",
                ["CycleSigned"] = "已领",
                ["Locked"] = "未解锁",
                ["Paid"] = "已领",
                ["Pending"] = "待领",
                ["Review"] = "待核对",
                ["Ticket"] = "抽奖券 x1",
                ["Tickets"] = "抽奖券：{0}/{1}",
                ["DrawButton"] = "抽一次（1 券）",
                ["CollectButton"] = "一键领待领",
                ["CollectBusy"] = "领取中...",
                ["PendingButton"] = "待领 ({0})",
                ["BackButton"] = "返回",
                ["PendingTitle"] = "待领奖品",
                ["LatestEight"] = "仅列最近 8 笔，点一键领会全部发放。",
                ["Claims"] = "待领：{0} | 待核对：{1}",
                ["Unavailable"] = "每日打卡暂不可用。",
                ["OpenOnly"] = "输入 /daily 打开每日打卡面板。",
                ["AlreadySigned"] = "今天已经打过卡了。",
                ["NotYet"] = "再活跃满 {0} 分钟才能打卡。",
                ["Signed"] = "打卡成功！奖励已入包，包满的暂存在“待领”。",
                ["NoTickets"] = "抽奖券用光了，打卡或在线满 60/90 分钟再领。",
                ["DrawResult"] = "抽中 {0} x{1}！",
                ["LatestDraw"] = "上次抽中：{0} x{1}",
                ["DrawBusy"] = "慢点抽，隔 2 秒再来。",
                ["ResultTitle"] = "抽奖结果",
                ["Acknowledge"] = "知道了",
                ["NothingToCollect"] = "没有待领的奖品。",
                ["Collected"] = "已领取 {0} 项奖品。",
                ["DrawPending"] = "抽中 {0} x{1}，已暂存待领。",
                ["DeliveryUnavailable"] = "发奖暂不可用，稍后再试。",
                ["EconomicsMissing"] = "经济服务未就绪，猫币暂存待领。",
                ["CoinLimit"] = "猫币已达上限，花掉一点再来领。",
                ["HeliMissing"] = "武直服务未就绪，信号烟暂存待领。",
                ["InventoryFull"] = "主背包需要 {0} 个空位，已暂存待领。",
                ["NeedsReview"] = "有发放中断记录，请联系管理员核对。",
                ["Reminder"] = "有可领的每日打卡/在线补贴，或抽奖券快过期了——输入 /daily 查收。"
            };

            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string format = lang.GetMessage(key, this, player?.UserIDString);
            if (string.IsNullOrEmpty(format)) return key;
            return args == null || args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);
        }

        private bool IsChinese(BasePlayer player)
        {
            string code = player != null ? lang.GetLanguage(player.UserIDString) : "zh-CN";
            return string.IsNullOrEmpty(code) || code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Lifecycle & Persistence

        private void OnServerInitialized()
        {
            LoadStore();
            ready = true;

            DateTime now = DateTime.UtcNow;
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc) InitActivitySample(p, now);
            }

            sampleTimer = timer.Every(10f, TickActivityAndUi);
            saveTimer = timer.Every(30f, () => SaveStore(false));
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void Unload()
        {
            ready = false;
            sampleTimer?.Destroy();
            sampleTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            foreach (ulong uid in new List<ulong>(mainSessions.Keys))
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, MainPanel);
            }
            foreach (ulong uid in new List<ulong>(eventSessions.Keys))
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, EventPanel);
            }
            mainSessions.Clear();
            eventSessions.Clear();
            activity.Clear();
            drawCooldowns.Clear();

            SaveStore(false);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc || !ready) return;
            InitActivitySample(player, DateTime.UtcNow);

            timer.Once(3f, () =>
            {
                if (player == null || !player.IsConnected || !ready || !settings.Enabled) return;
                DateTime now = DateTime.UtcNow;
                string day = DayKey(now);
                PlayerRecord rec = GetOrCreatePlayer(player.userID, day);
                if (rec.ReminderDay == day) return;

                bool canSign = !rec.Signed && rec.Seconds >= settings.SignInMinutes * 60;
                bool hasPending = CountPlayerClaims(player.userID, "pending") > 0;
                bool expiringTicket = HasExpiringTicket(player.userID, now);
                if (canSign || hasPending || expiringTicket)
                {
                    rec.ReminderDay = day;
                    dirty = true;
                    SendReply(player, Msg(player, "Reminder"));
                }
            });
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            activity.Remove(player.userID);
            if (mainSessions.Remove(player.userID)) CuiHelper.DestroyUi(player, MainPanel);
            if (eventSessions.Remove(player.userID)) CuiHelper.DestroyUi(player, EventPanel);
        }

        // Low-frequency activity hooks (NO OnPlayerInput!)
        private void OnPlayerChat(BasePlayer player) => MarkActive(player);
        private void OnLootEntity(BasePlayer player, BaseEntity entity) => MarkActive(player);
        private void OnDispenserGather(ResourceDispenser dispenser, BaseEntity entity, Item item) => MarkActive(entity as BasePlayer);
        private void OnCollectiblePickup(CollectibleEntity collectible, BasePlayer player) => MarkActive(player);
        private void OnEntityBuilt(Planner plan, GameObject go) => MarkActive(plan?.GetOwnerPlayer());

        private void MarkActive(BasePlayer player)
        {
            if (player == null || player.IsNpc) return;
            DateTime now = DateTime.UtcNow;
            if (activity.TryGetValue(player.userID, out ActivitySample sample))
            {
                sample.LastActiveUtc = now;
            }
            else
            {
                InitActivitySample(player, now);
            }
        }

        private void InitActivitySample(BasePlayer player, DateTime now)
        {
            activity[player.userID] = new ActivitySample
            {
                LastPos = player.transform.position,
                LastRot = player.eyes != null ? player.eyes.rotation : Quaternion.identity,
                LastActiveUtc = now,
                LastSampleUtc = now
            };
        }

        private void LoadStore()
        {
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
                PrintWarning("Could not load DailyRewards data; starting fresh: " + ex.Message);
            }

            data = loaded ?? new StoreData();
            if (data.Players == null) data.Players = new Dictionary<ulong, PlayerRecord>();
            if (data.Tickets == null) data.Tickets = new List<TicketRecord>();
            if (data.Claims == null) data.Claims = new List<ClaimRecord>();
            if (data.EventClaims == null) data.EventClaims = new HashSet<string>(StringComparer.Ordinal);
            if (data.EventWipes == null) data.EventWipes = new Dictionary<string, string>(StringComparer.Ordinal);

            PruneOldRecords();
        }

        private void PruneOldRecords()
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-14);
            int beforeClaims = data.Claims.Count;
            int beforeTickets = data.Tickets.Count;

            long maxClaim = 0;
            for (int i = data.Claims.Count - 1; i >= 0; i--)
            {
                ClaimRecord c = data.Claims[i];
                if (c == null) { data.Claims.RemoveAt(i); continue; }
                if (c.Id > maxClaim) maxClaim = c.Id;
                if (c.State == "paid" && c.CreatedUtc != default(DateTime) && c.CreatedUtc < cutoff)
                {
                    data.Claims.RemoveAt(i);
                }
            }
            if (data.NextClaimId <= maxClaim) data.NextClaimId = maxClaim + 1;

            long maxTicket = 0;
            DateTime now = DateTime.UtcNow;
            for (int i = data.Tickets.Count - 1; i >= 0; i--)
            {
                TicketRecord t = data.Tickets[i];
                if (t == null) { data.Tickets.RemoveAt(i); continue; }
                if (t.Id > maxTicket) maxTicket = t.Id;
                if (t.DrawClaimId != 0 || (!t.PendingActivation && t.ExpiresUtc < now.AddDays(-7)))
                {
                    data.Tickets.RemoveAt(i);
                }
            }
            if (data.NextTicketId <= maxTicket) data.NextTicketId = maxTicket + 1;

            if (data.Claims.Count != beforeClaims || data.Tickets.Count != beforeTickets)
            {
                dirty = true;
            }
        }

        private void SaveStore(bool force)
        {
            if (data == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save DailyRewards data: " + ex.Message);
            }
        }

        #endregion

        #region Public Interop APIs (Called by ServerMenu)

        [HookMethod("IsServerMenuAvailable")]
        public bool IsServerMenuAvailable()
        {
            return ready && settings != null && settings.Enabled;
        }

        [HookMethod("IsEventGiftAvailable")]
        public bool IsEventGiftAvailable()
        {
            return ready && settings != null && settings.Enabled && GetVisibleEvents(0UL, DateTime.UtcNow).Count > 0;
        }

        [HookMethod("GetEventGiftCount")]
        public int GetEventGiftCount(BasePlayer player)
        {
            if (!ready || settings == null || !settings.Enabled || player == null || player.IsNpc) return 0;
            DateTime now = DateTime.UtcNow;
            int count = 0;
            foreach (EventGiftDef g in GetVisibleEvents(player.userID, now))
            {
                if (IsEventOpen(g, now) && !HasClaimedEvent(g, player.userID))
                {
                    count++;
                }
            }
            return count;
        }

        [HookMethod("OpenEventGift")]
        public void OpenEventGift(BasePlayer player)
        {
            if (!ready || settings == null || !settings.Enabled || player == null || player.IsNpc || !player.IsConnected) return;
            if (mainSessions.Remove(player.userID)) CuiHelper.DestroyUi(player, MainPanel);

            eventSessions[player.userID] = new EventUiSession
            {
                Token = UnityEngine.Random.Range(100000, 999999)
            };
            RenderEventPanel(player);
        }

        #endregion

        #region Playtime Tick, Sign-in, Draw & Event Logic

        private void TickActivityAndUi()
        {
            if (!ready || !settings.Enabled) return;

            tickCount++;
            DateTime now = DateTime.UtcNow;
            string day = DayKey(now);

            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || player.IsNpc || !player.IsConnected) continue;
                SamplePlayerPlaytime(player, now, day);
            }

            if (tickCount % 3 == 0 && mainSessions.Count > 0)
            {
                foreach (ulong uid in new List<ulong>(mainSessions.Keys))
                {
                    BasePlayer p = BasePlayer.FindByID(uid);
                    if (p != null && p.IsConnected) RenderMainPanel(p);
                }
            }
        }

        private void SamplePlayerPlaytime(BasePlayer player, DateTime now, string day)
        {
            if (!activity.TryGetValue(player.userID, out ActivitySample sample))
            {
                InitActivitySample(player, now);
                return;
            }

            Vector3 curPos = player.transform.position;
            Quaternion curRot = player.eyes != null ? player.eyes.rotation : Quaternion.identity;
            if ((curPos - sample.LastPos).sqrMagnitude > 0.01f || Quaternion.Angle(curRot, sample.LastRot) > 1.0f)
            {
                sample.LastPos = curPos;
                sample.LastRot = curRot;
                sample.LastActiveUtc = now;
            }

            double elapsed = Math.Min(15.0, Math.Max(0.0, (now - sample.LastSampleUtc).TotalSeconds));
            sample.LastSampleUtc = now;

            if (player.IsSleeping() || player.IsDead() || player.IsFlying) return;
            if ((now - sample.LastActiveUtc).TotalMinutes >= settings.IdleMinutes) return;

            PlayerRecord rec = GetOrCreatePlayer(player.userID, day);
            if (elapsed <= 0.0) return;

            rec.Seconds += elapsed;
            dirty = true;

            if (!rec.LoginCounted && rec.Seconds >= settings.SignInMinutes * 60)
            {
                rec.LoginCounted = true;
                rec.LifetimeLoginDays++;
            }

            // 30m / 60m / 90m milestones
            if ((rec.Milestones & 1) == 0 && rec.Seconds >= 1800)
            {
                rec.Milestones |= 1;
                CreateRewardClaim(player.userID, "playtime-30-" + day, settings.Thirty, now);
            }
            if ((rec.Milestones & 2) == 0 && rec.Seconds >= 3600)
            {
                rec.Milestones |= 2;
                CreateRewardClaim(player.userID, "playtime-60-" + day, settings.Sixty, now);
                GrantDrawTicket(player.userID, "playtime-60-" + day, "daily", settings.TicketDays, now, false);
            }
            if ((rec.Milestones & 4) == 0 && rec.Seconds >= 5400)
            {
                rec.Milestones |= 4;
                CreateRewardClaim(player.userID, "playtime-90-" + day, settings.Ninety, now);
                GrantDrawTicket(player.userID, "playtime-90-" + day, "daily", settings.TicketDays, now, false);
            }
        }

        private PlayerRecord GetOrCreatePlayer(ulong userId, string day)
        {
            if (!data.Players.TryGetValue(userId, out PlayerRecord rec))
            {
                rec = new PlayerRecord { Day = day, CycleNumber = 1 };
                data.Players[userId] = rec;
                dirty = true;
                return rec;
            }
            if (rec.Day != day)
            {
                rec.Day = day;
                rec.Seconds = 0;
                rec.Signed = false;
                rec.LoginCounted = false;
                rec.Milestones = 0;
                dirty = true;
            }
            if (rec.CycleNumber < 1) rec.CycleNumber = 1;
            return rec;
        }

        private void PerformSignIn(BasePlayer player, MainUiSession session)
        {
            DateTime now = DateTime.UtcNow;
            string day = DayKey(now);
            PlayerRecord rec = GetOrCreatePlayer(player.userID, day);

            if (rec.Signed)
            {
                session.Notice = Msg(player, "AlreadySigned");
                return;
            }
            if (rec.Seconds < settings.SignInMinutes * 60)
            {
                session.Notice = Msg(player, "NotYet", settings.SignInMinutes);
                return;
            }

            int cycleDay = rec.CycleProgress + 1;
            if (cycleDay < 1 || cycleDay > 8) cycleDay = 1;

            rec.Signed = true;
            rec.LastCycleDay = cycleDay;
            if (cycleDay >= 8)
            {
                rec.CycleProgress = 0;
                rec.CycleNumber++;
            }
            else
            {
                rec.CycleProgress = cycleDay;
            }

            CycleDayDef dayDef = settings.CycleDays[cycleDay - 1];
            string src = "sign-" + day;
            var created = new List<ClaimRecord>();

            if (dayDef.CatCoins > 0)
            {
                created.Add(CreateCoinClaim(player.userID, src, dayDef.CatCoins, now));
            }
            foreach (RewardDef item in settings.CycleBase)
            {
                created.Add(CreateRewardClaim(player.userID, src, item, now));
            }
            foreach (RewardDef item in dayDef.Extra)
            {
                created.Add(CreateRewardClaim(player.userID, src, item, now));
            }

            GrantDrawTicket(player.userID, src, "daily", settings.TicketDays, now, false);
            dirty = true;

            DeliverClaims(player, created, out _, out string lastErr);
            SaveStore(false);
            session.Notice = string.IsNullOrEmpty(lastErr) ? Msg(player, "Signed") : lastErr;
        }

        private void PerformDraw(BasePlayer player, MainUiSession session)
        {
            DateTime now = DateTime.UtcNow;
            if (drawCooldowns.TryGetValue(player.userID, out DateTime prev) && (now - prev).TotalSeconds < 2.0)
            {
                session.Notice = Msg(player, "DrawBusy");
                return;
            }
            drawCooldowns[player.userID] = now;

            ActivatePendingTickets(player.userID, now);

            TicketRecord ticket = FindOldestActiveTicket(player.userID, now);
            if (ticket == null)
            {
                session.Notice = Msg(player, "NoTickets");
                return;
            }

            RewardDef rolled = RollDrawPrize();
            ClaimRecord claim = CreateRewardClaim(player.userID, "draw-" + ticket.Id, rolled, now);
            ticket.DrawClaimId = claim.Id;
            dirty = true;

            DeliverClaims(player, new List<ClaimRecord> { claim }, out int delivered, out string err);
            SaveStore(false);

            string itemName = LocalizedRewardName(player, claim);
            session.DrawResultText = Msg(player, "DrawResult", itemName, claim.Amount);
            session.Notice = delivered > 0
                ? Msg(player, "LatestDraw", itemName, claim.Amount)
                : (!string.IsNullOrEmpty(err) ? err : Msg(player, "DrawPending", itemName, claim.Amount));
        }

        private void PerformCollectPending(BasePlayer player, out string notice)
        {
            var pending = new List<ClaimRecord>();
            foreach (ClaimRecord c in data.Claims)
            {
                if (c.PlayerId == player.userID && c.State == "pending") pending.Add(c);
            }
            if (pending.Count == 0)
            {
                notice = Msg(player, "NothingToCollect");
                return;
            }

            DeliverClaims(player, pending, out int delivered, out string lastErr);
            SaveStore(false);
            notice = delivered > 0 && string.IsNullOrEmpty(lastErr)
                ? Msg(player, "Collected", delivered)
                : (delivered > 0 ? Msg(player, "Collected", delivered) + " " + lastErr : lastErr);
        }

        private void DeliverClaims(BasePlayer player, List<ClaimRecord> claims, out int deliveredCount, out string lastError)
        {
            deliveredCount = 0;
            lastError = null;
            if (player == null || !player.IsConnected || player.IsDead())
            {
                lastError = Msg(player, "DeliveryUnavailable");
                return;
            }

            foreach (ClaimRecord c in claims)
            {
                if (c == null || c.State != "pending") continue;
                if (TryDeliverSingleClaim(player, c, out string err))
                {
                    deliveredCount++;
                }
                else if (!string.IsNullOrEmpty(err))
                {
                    lastError = err;
                }
            }
        }

        private bool TryDeliverSingleClaim(BasePlayer player, ClaimRecord claim, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(claim.Shortname))
            {
                // Cat coins via Economics (clean, zero Economics.OnServerSave / AccountSnapshot!)
                if (Economics == null || !Economics.IsLoaded)
                {
                    error = Msg(player, "EconomicsMissing");
                    return false;
                }

                double limit = ReadEconomicsBalanceLimit();
                double before = GetEconomicsBalance(player.UserIDString);
                if (limit > 0 && before + claim.Amount > limit)
                {
                    error = Msg(player, "CoinLimit");
                    return false;
                }

                try
                {
                    bool ok = Economics.Call("Deposit", player.UserIDString, (double)claim.Amount) is bool b && b;
                    if (ok)
                    {
                        claim.State = "paid";
                        dirty = true;
                        return true;
                    }
                    double after = GetEconomicsBalance(player.UserIDString);
                    if (Math.Abs(after - before) < 0.001)
                    {
                        error = Msg(player, "DeliveryUnavailable");
                        return false;
                    }
                    claim.State = "delivering";
                    dirty = true;
                    error = Msg(player, "NeedsReview");
                    return false;
                }
                catch (Exception ex)
                {
                    PrintError("DailyRewards coin delivery error: " + ex);
                    claim.State = "delivering";
                    dirty = true;
                    error = Msg(player, "NeedsReview");
                    return false;
                }
            }

            // Item or HeliChallenge signal
            ItemContainer main = player.inventory?.containerMain;
            if (main == null)
            {
                error = Msg(player, "DeliveryUnavailable");
                return false;
            }

            if (claim.Shortname == "supply.signal" && !string.IsNullOrEmpty(claim.HeliTier))
            {
                if (HeliChallenge == null || !HeliChallenge.IsLoaded)
                {
                    error = Msg(player, "HeliMissing");
                    return false;
                }
                if (main.capacity - main.itemList.Count < claim.Amount)
                {
                    error = Msg(player, "InventoryFull", claim.Amount);
                    return false;
                }

                int moved = 0;
                try
                {
                    for (int i = 0; i < claim.Amount; i++)
                    {
                        Item sig = HeliChallenge.Call("CreateSignal", claim.HeliTier) as Item;
                        if (sig == null || sig.info.shortname != "supply.signal" || sig.skin == 0 || !sig.MoveToContainer(main))
                        {
                            sig?.Remove();
                            break;
                        }
                        moved++;
                    }
                }
                catch (Exception ex)
                {
                    PrintError("DailyRewards signal delivery error: " + ex);
                }

                if (moved == claim.Amount)
                {
                    claim.State = "paid";
                    dirty = true;
                    return true;
                }
                if (moved > 0)
                {
                    claim.State = "delivering";
                    dirty = true;
                    error = Msg(player, "NeedsReview");
                }
                else
                {
                    error = Msg(player, "HeliMissing");
                }
                return false;
            }

            ItemDefinition def = ItemManager.FindItemDefinition(claim.Shortname);
            if (def == null)
            {
                error = Msg(player, "DeliveryUnavailable");
                return false;
            }

            int stack = Math.Max(1, def.stackable);
            int slots = (claim.Amount + stack - 1) / stack;
            if (main.capacity - main.itemList.Count < slots)
            {
                error = Msg(player, "InventoryFull", slots);
                return false;
            }

            int rem = claim.Amount;
            int done = 0;
            try
            {
                while (rem > 0)
                {
                    int chunk = Math.Min(rem, stack);
                    Item item = ItemManager.Create(def, chunk);
                    if (item == null || !item.MoveToContainer(main))
                    {
                        item?.Remove();
                        break;
                    }
                    rem -= chunk;
                    done += chunk;
                }
            }
            catch (Exception ex)
            {
                PrintError("DailyRewards item delivery error: " + ex);
            }

            if (rem == 0)
            {
                claim.State = "paid";
                dirty = true;
                return true;
            }
            if (done > 0)
            {
                claim.State = "delivering";
                dirty = true;
                error = Msg(player, "NeedsReview");
            }
            return false;
        }

        private RewardDef RollDrawPrize()
        {
            int total = 0;
            foreach (RewardDef r in settings.DrawPool) total += Math.Max(0, r.Weight);
            int roll = UnityEngine.Random.Range(0, Math.Max(1, total));
            int acc = 0;
            foreach (RewardDef r in settings.DrawPool)
            {
                acc += Math.Max(0, r.Weight);
                if (roll < acc) return r;
            }
            return settings.DrawPool[settings.DrawPool.Count - 1];
        }

        private ClaimRecord CreateCoinClaim(ulong userId, string source, int amount, DateTime now)
        {
            var c = new ClaimRecord
            {
                Id = data.NextClaimId++,
                PlayerId = userId,
                Source = source,
                Shortname = string.Empty,
                Amount = amount,
                NameZh = "猫币",
                NameEn = "cat coins",
                State = "pending",
                CreatedUtc = now
            };
            data.Claims.Add(c);
            dirty = true;
            return c;
        }

        private ClaimRecord CreateRewardClaim(ulong userId, string source, RewardDef r, DateTime now)
        {
            var c = new ClaimRecord
            {
                Id = data.NextClaimId++,
                PlayerId = userId,
                Source = source,
                Shortname = r.Shortname ?? string.Empty,
                Amount = r.Amount,
                NameZh = r.NameZh ?? string.Empty,
                NameEn = r.NameEn ?? string.Empty,
                HeliTier = r.HeliTier ?? string.Empty,
                State = "pending",
                CreatedUtc = now
            };
            data.Claims.Add(c);
            dirty = true;
            return c;
        }

        private void GrantDrawTicket(ulong userId, string source, string poolId, int lifetimeCycles, DateTime now, bool queueIfFull)
        {
            int activeCount = CountActiveTickets(userId, now);
            bool pending = activeCount >= settings.MaxTickets;
            if (pending && !queueIfFull) return;

            var t = new TicketRecord
            {
                Id = data.NextTicketId++,
                PlayerId = userId,
                Source = source,
                EarnedUtc = now,
                ExpiresUtc = pending ? DateTime.MaxValue : NextResetUtc(now).AddDays(Math.Max(0, lifetimeCycles - 1)),
                PoolId = string.IsNullOrEmpty(poolId) ? "daily" : poolId,
                LifetimeResetCycles = Math.Max(1, lifetimeCycles),
                PendingActivation = pending
            };
            data.Tickets.Add(t);
            dirty = true;
        }

        private void ActivatePendingTickets(ulong userId, DateTime now)
        {
            int activeCount = CountActiveTickets(userId, now);
            if (activeCount >= settings.MaxTickets) return;

            foreach (TicketRecord t in data.Tickets)
            {
                if (activeCount >= settings.MaxTickets) break;
                if (t.PlayerId != userId || !t.PendingActivation || t.DrawClaimId != 0) continue;

                t.PendingActivation = false;
                t.ExpiresUtc = NextResetUtc(now).AddDays(Math.Max(0, t.LifetimeResetCycles - 1));
                activeCount++;
                dirty = true;
            }
        }

        #endregion

        #region Limited Event Gifts

        private static bool TryResolveSchedule(EventScheduleDef schedule, out DateTime start, out DateTime end)
        {
            start = DateTime.MinValue;
            end = DateTime.MaxValue;
            if (schedule == null) return true;

            if (!string.IsNullOrWhiteSpace(schedule.StartUtc) && !TryParseUtc(schedule.StartUtc, out start)) return false;
            if (!string.IsNullOrWhiteSpace(schedule.EndUtc) && !TryParseUtc(schedule.EndUtc, out end)) return false;
            return start < end;
        }

        private List<EventGiftDef> GetVisibleEvents(ulong userId, DateTime now)
        {
            var result = new List<EventGiftDef>();
            if (settings.EventGifts == null) return result;

            foreach (EventGiftDef g in settings.EventGifts)
            {
                if (g == null || !g.Enabled || string.IsNullOrEmpty(g.Id)) continue;
                if (!TryResolveSchedule(g.Schedule, out DateTime start, out DateTime end)) continue;

                bool wipeOk = CheckEventWipeScope(g, start, end, now);
                bool claimed = userId != 0UL && HasClaimedEvent(g, userId);

                if (wipeOk && now < end)
                {
                    result.Add(g);
                }
                else if (claimed && HasPendingEventItems(g.Id, userId))
                {
                    result.Add(g);
                }
            }

            result.Sort((a, b) =>
            {
                int ra = EventSortRank(a, userId, now);
                int rb = EventSortRank(b, userId, now);
                return ra != rb ? ra.CompareTo(rb) : a.Order.CompareTo(b.Order);
            });
            return result;
        }

        private int EventSortRank(EventGiftDef g, ulong userId, DateTime now)
        {
            bool claimed = userId != 0UL && HasClaimedEvent(g, userId);
            if (!claimed && IsEventOpen(g, now)) return 0;
            if (claimed && HasPendingEventItems(g.Id, userId)) return 1;
            if (claimed) return 2;
            return 3;
        }

        private bool CheckEventWipeScope(EventGiftDef g, DateTime start, DateTime end, DateTime now)
        {
            if (!string.Equals(g.Schedule?.WipeScope, "openingWipeOnly", StringComparison.OrdinalIgnoreCase)) return true;

            string wipe = SaveRestore.WipeId ?? string.Empty;
            if (string.IsNullOrEmpty(wipe)) return false;

            if (data.EventWipes.TryGetValue(g.Id, out string bound))
            {
                return string.Equals(bound, wipe, StringComparison.Ordinal);
            }
            if (now >= start && now < end)
            {
                data.EventWipes[g.Id] = wipe;
                dirty = true;
                return true;
            }
            return now < start;
        }

        private bool IsEventOpen(EventGiftDef g, DateTime now)
        {
            if (g == null || !g.Enabled) return false;
            if (!TryResolveSchedule(g.Schedule, out DateTime start, out DateTime end)) return false;
            return now >= start && now < end && CheckEventWipeScope(g, start, end, now);
        }

        private string EventClaimKey(EventGiftDef g, ulong userId)
        {
            bool once = string.Equals(g.ClaimPolicy?.Mode, "once", StringComparison.OrdinalIgnoreCase);
            string scope = once ? "once" : (SaveRestore.WipeId ?? "wipe");
            return $"{g.Id}|{scope}|{userId}";
        }

        private bool HasClaimedEvent(EventGiftDef g, ulong userId)
        {
            return data.EventClaims.Contains(EventClaimKey(g, userId));
        }

        private bool HasPendingEventItems(string eventId, ulong userId)
        {
            string prefix = "event-" + eventId;
            foreach (ClaimRecord c in data.Claims)
            {
                if (c.PlayerId == userId && c.State == "pending" && c.Source.StartsWith(prefix, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private void ClaimEventGift(BasePlayer player, EventGiftDef g, EventUiSession session)
        {
            DateTime now = DateTime.UtcNow;
            if (!IsEventOpen(g, now))
            {
                session.Notice = IsChinese(player) ? "该活动当前未开放领取。" : "This event gift is not open.";
                return;
            }
            string key = EventClaimKey(g, player.userID);
            if (data.EventClaims.Contains(key))
            {
                session.Notice = IsChinese(player) ? "你已领取过该活动礼包。" : "You already claimed this event gift.";
                return;
            }

            data.EventClaims.Add(key);
            string src = "event-" + g.Id;
            var created = new List<ClaimRecord>();

            if (g.Rewards != null)
            {
                if (g.Rewards.CatCoins > 0)
                {
                    created.Add(CreateCoinClaim(player.userID, src, g.Rewards.CatCoins, now));
                }
                if (g.Rewards.Items != null)
                {
                    foreach (RewardDef item in g.Rewards.Items)
                    {
                        created.Add(CreateRewardClaim(player.userID, src, item, now));
                    }
                }
                if (g.Rewards.DrawGrants != null)
                {
                    foreach (EventDrawGrantDef grant in g.Rewards.DrawGrants)
                    {
                        for (int i = 0; i < grant.Count; i++)
                        {
                            GrantDrawTicket(player.userID, src, grant.PoolId, grant.LifetimeResetCycles, now, true);
                        }
                    }
                }
            }

            dirty = true;
            DeliverClaims(player, created, out int delivered, out string err);
            SaveStore(false);
            session.Notice = string.IsNullOrEmpty(err)
                ? (IsChinese(player) ? $"领取成功！已发放 {delivered} 项奖励。" : $"Claimed! Delivered {delivered} reward(s).")
                : err;
        }

        #endregion

        #region Commands

        [ChatCommand("daily")]
        private void CmdDaily(BasePlayer player, string cmd, string[] args)
        {
            if (player == null || player.IsNpc || !player.IsConnected) return;
            if (!ready || !settings.Enabled)
            {
                SendReply(player, Msg(player, "Unavailable"));
                return;
            }
            if (args != null && args.Length > 0)
            {
                SendReply(player, Msg(player, "OpenOnly"));
                return;
            }

            if (eventSessions.Remove(player.userID)) CuiHelper.DestroyUi(player, EventPanel);
            MarkActive(player);

            mainSessions[player.userID] = new MainUiSession { View = "main" };
            RenderMainPanel(player);
        }

        [ConsoleCommand("dailyrewards.action")]
        private void CmdAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsConnected || !ready || !settings.Enabled) return;
            if (!mainSessions.TryGetValue(player.userID, out MainUiSession session)) return;

            string action = arg.GetString(0, string.Empty).ToLowerInvariant();
            if (!string.IsNullOrEmpty(session.DrawResultText)
                && action != "ack" && action != "refresh" && action != "close" && action != "events")
            {
                return;
            }

            switch (action)
            {
                case "close":
                    mainSessions.Remove(player.userID);
                    CuiHelper.DestroyUi(player, MainPanel);
                    return;
                case "events":
                    mainSessions.Remove(player.userID);
                    CuiHelper.DestroyUi(player, MainPanel);
                    OpenEventGift(player);
                    return;
                case "ack":
                    session.DrawResultText = null;
                    break;
                case "main":
                case "claims":
                case "cycle":
                    session.View = action;
                    break;
                case "sign":
                    PerformSignIn(player, session);
                    break;
                case "draw":
                    PerformDraw(player, session);
                    break;
                case "collect":
                    PerformCollectPending(player, out string notice);
                    session.Notice = notice;
                    break;
                case "refresh":
                    break;
            }

            RenderMainPanel(player);
        }

        [ConsoleCommand("dailyrewards.event")]
        private void CmdEventAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsConnected || player.IsDead() || player.IsSleeping() || !ready || !settings.Enabled) return;
            if (!eventSessions.TryGetValue(player.userID, out EventUiSession session)) return;

            int token = arg.GetInt(0, 0);
            if (token != session.Token) return;

            string action = arg.GetString(1, string.Empty).ToLowerInvariant();
            DateTime now = DateTime.UtcNow;
            List<EventGiftDef> visible = GetVisibleEvents(player.userID, now);

            if (action == "close")
            {
                eventSessions.Remove(player.userID);
                CuiHelper.DestroyUi(player, EventPanel);
                return;
            }
            if (action == "daily")
            {
                eventSessions.Remove(player.userID);
                CuiHelper.DestroyUi(player, EventPanel);
                mainSessions[player.userID] = new MainUiSession { View = "main", FromEvent = true };
                RenderMainPanel(player);
                return;
            }
            if (action == "back")
            {
                session.SelectedId = null;
                session.Notice = null;
            }
            else if (action == "prev")
            {
                session.Page = Math.Max(0, session.Page - 1);
            }
            else if (action == "next")
            {
                int pages = Math.Max(1, (visible.Count + 3) / 4);
                session.Page = Math.Min(pages - 1, session.Page + 1);
            }
            else if (action.StartsWith("select", StringComparison.Ordinal) && int.TryParse(action.Substring(6), out int idx))
            {
                if (idx >= 0 && idx < visible.Count)
                {
                    session.SelectedId = visible[idx].Id;
                    session.Notice = null;
                }
            }
            else if (action == "claim" && !string.IsNullOrEmpty(session.SelectedId))
            {
                EventGiftDef gift = visible.Find(g => g.Id == session.SelectedId);
                if (gift != null) ClaimEventGift(player, gift, session);
            }
            else if (action == "collect")
            {
                PerformCollectPending(player, out string notice);
                session.Notice = notice;
            }

            RenderEventPanel(player);
        }

        [ConsoleCommand("dailyrewards.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            DateTime now = DateTime.UtcNow;
            arg.ReplyWith(
                $"enabled={settings?.Enabled == true} ready={ready} players={data?.Players?.Count ?? 0} " +
                $"tickets={data?.Tickets?.Count ?? 0} claims={data?.Claims?.Count ?? 0} " +
                $"eventVisible={GetVisibleEvents(0UL, now).Count} eventClaims={data?.EventClaims?.Count ?? 0}");
        }

        [ConsoleCommand("dailyrewards.claims")]
        private void CmdClaims(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            var lines = new List<string>();
            foreach (ClaimRecord c in data.Claims)
            {
                if (c.State == "delivering")
                {
                    lines.Add($"id={c.Id} player={c.PlayerId} reward={(string.IsNullOrEmpty(c.Shortname) ? "coins" : c.Shortname)} amount={c.Amount}");
                }
            }
            arg.ReplyWith(lines.Count == 0 ? "No interrupted daily claims." : string.Join("\n", lines));
        }

        [ConsoleCommand("dailyrewards.resolve")]
        private void CmdResolve(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            long id = arg.GetLong(0, 0L);
            string action = arg.GetString(1, string.Empty).ToLowerInvariant();
            if (id <= 0 || (action != "paid" && action != "retry"))
            {
                arg.ReplyWith("Usage: dailyrewards.resolve <claim-id> paid|retry");
                return;
            }

            ClaimRecord c = data.Claims.Find(x => x.Id == id);
            if (c == null || c.State != "delivering")
            {
                arg.ReplyWith("No delivering claim found for id=" + id);
                return;
            }

            c.State = action == "paid" ? "paid" : "pending";
            dirty = true;
            SaveStore(true);
            arg.ReplyWith($"Resolved daily claim {id} -> {c.State}.");
        }

        #endregion

        #region CUI Rendering

        private void RenderMainPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || !mainSessions.TryGetValue(player.userID, out MainUiSession session)) return;

            DateTime now = DateTime.UtcNow;
            string day = DayKey(now);
            PlayerRecord rec = GetOrCreatePlayer(player.userID, day);
            ActivatePendingTickets(player.userID, now);

            int pendingCount = CountPlayerClaims(player.userID, "pending");
            int reviewCount = CountPlayerClaims(player.userID, "delivering");
            int activeTickets = CountActiveTickets(player.userID, now);
            int queuedTickets = CountQueuedTickets(player.userID);

            CuiHelper.DestroyUi(player, MainPanel);
            var ui = new CuiElementContainer();

            ui.Add(new CuiPanel
            {
                Image = { Color = "0.06 0.09 0.12 0.97" },
                RectTransform = { AnchorMin = "0.22 0.12", AnchorMax = "0.78 0.88" },
                CursorEnabled = true
            }, MainOverlay, MainPanel);

            // Header
            ui.Add(new CuiLabel
            {
                Text = { Text = Msg(player, "Title"), FontSize = 19, Align = TextAnchor.MiddleLeft, Color = "0.96 0.90 0.72 1" },
                RectTransform = { AnchorMin = "0.04 0.92", AnchorMax = "0.37 0.99" }
            }, MainPanel);

            if (session.FromEvent)
            {
                AddButton(ui, MainPanel, "0.38 0.93", "0.51 0.99", "0.28 0.34 0.42 1", "dailyrewards.action events", IsChinese(player) ? "活动" : "Events", 12);
            }

            AddButton(ui, MainPanel, "0.52 0.93", "0.65 0.99", "0.38 0.31 0.18 1",
                session.View == "cycle" ? "dailyrewards.action main" : "dailyrewards.action cycle",
                session.View == "cycle" ? Msg(player, "BackButton") : Msg(player, "CycleButton"), 12);

            AddButton(ui, MainPanel, "0.66 0.93", "0.84 0.99", "0.20 0.41 0.50 1",
                session.View == "claims" ? "dailyrewards.action main" : "dailyrewards.action claims",
                session.View == "claims" ? Msg(player, "BackButton") : Msg(player, "PendingButton", pendingCount), 12);

            AddButton(ui, MainPanel, "0.86 0.93", "0.96 0.99", "0.44 0.19 0.18 1", "dailyrewards.action close", "X", 14);

            // Status bar
            int mins = (int)(rec.Seconds / 60.0);
            string resetCst = NextResetUtc(now).AddHours(8).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
            AddLabel(ui, MainPanel, "0.04 0.85", "0.96 0.91", Msg(player, "Status", mins, rec.LifetimeLoginDays, resetCst), 12, TextAnchor.MiddleLeft, "0.85 0.88 0.90 1");

            if (session.View == "main")
            {
                bool canSign = !rec.Signed && rec.Seconds >= settings.SignInMinutes * 60;
                int displayDay = rec.Signed ? Math.Max(1, rec.LastCycleDay) : (rec.CycleProgress + 1);
                string signText = Msg(player, "CycleBadge", rec.CycleNumber, displayDay) + " · "
                    + (rec.Signed ? Msg(player, "SignedState") : (canSign ? Msg(player, "CanSign") : Msg(player, "SignProgress", settings.SignInMinutes, mins)));
                AddLabel(ui, MainPanel, "0.04 0.77", "0.72 0.84", signText, 13, TextAnchor.MiddleLeft, "1 1 1 1");
                AddButton(ui, MainPanel, "0.73 0.77", "0.96 0.84", canSign ? "0.20 0.48 0.34 1" : "0.27 0.29 0.31 1",
                    "dailyrewards.action sign", Msg(player, "SignButton"), 13);

                // 3 playtime milestone rows
                var milestones = new[]
                {
                    new { Mins = 30, Bit = 1, Reward = settings.Thirty, ExtraTicket = false },
                    new { Mins = 60, Bit = 2, Reward = settings.Sixty, ExtraTicket = true },
                    new { Mins = 90, Bit = 4, Reward = settings.Ninety, ExtraTicket = true }
                };
                for (int i = 0; i < milestones.Length; i++)
                {
                    var m = milestones[i];
                    float top = 0.74f - i * 0.075f;
                    bool unlocked = (rec.Milestones & m.Bit) != 0;
                    string rName = LocalizedRewardName(player, m.Reward);
                    string line = $"{m.Mins} min: {rName} x{m.Reward.Amount}" + (m.ExtraTicket ? " + " + Msg(player, "Ticket") : string.Empty)
                        + "  [" + (unlocked ? Msg(player, "Paid") : Msg(player, "Locked")) + "]";
                    AddLabel(ui, MainPanel, $"0.04 {top - 0.068f:0.###}", $"0.96 {top:0.###}", line, 12, TextAnchor.MiddleLeft, unlocked ? "0.60 0.90 0.65 1" : "0.80 0.82 0.85 1");
                }

                string ticketLine = Msg(player, "Tickets", activeTickets, settings.MaxTickets)
                    + (queuedTickets > 0 ? $" (+{queuedTickets})" : string.Empty);
                AddLabel(ui, MainPanel, "0.04 0.43", "0.96 0.49", ticketLine, 13, TextAnchor.MiddleLeft, "0.96 0.85 0.55 1");

                // Draw pool 2-column grid
                for (int i = 0; i < settings.DrawPool.Count && i < 8; i++)
                {
                    RewardDef r = settings.DrawPool[i];
                    int row = i / 2;
                    int col = i % 2;
                    float left = col == 0 ? 0.04f : 0.51f;
                    float top = 0.42f - row * 0.055f;
                    string text = $"{LocalizedRewardName(player, r)} x{r.Amount} ({r.Weight / 10f:0.#}%)";
                    AddLabel(ui, MainPanel, $"{left:0.###} {top - 0.05f:0.###}", $"{left + 0.45f:0.###} {top:0.###}", text, 11, TextAnchor.MiddleLeft, "0.85 0.88 0.90 1");
                }
            }
            else if (session.View == "cycle")
            {
                AddLabel(ui, MainPanel, "0.04 0.77", "0.96 0.84", Msg(player, "CycleStage", rec.CycleNumber, rec.CycleProgress) + " · " + Msg(player, "CycleLegacy"), 13, TextAnchor.MiddleLeft, "0.96 0.90 0.72 1");
                var baseParts = new List<string>();
                foreach (RewardDef b in settings.CycleBase) baseParts.Add($"{LocalizedRewardName(player, b)} x{b.Amount}");
                AddLabel(ui, MainPanel, "0.04 0.69", "0.96 0.76", Msg(player, "CycleBase", string.Join(", ", baseParts)), 11, TextAnchor.MiddleLeft, "0.82 0.86 0.90 1");

                for (int d = 0; d < 8; d++)
                {
                    CycleDayDef def = settings.CycleDays[d];
                    int row = d / 2;
                    int col = d % 2;
                    float left = col == 0 ? 0.04f : 0.51f;
                    float top = 0.68f - row * 0.12f;

                    var items = new List<string>();
                    if (def.CatCoins > 0) items.Add((IsChinese(player) ? "猫币" : "Coins") + " x" + def.CatCoins);
                    foreach (RewardDef ex in def.Extra) items.Add($"{LocalizedRewardName(player, ex)} x{ex.Amount}");
                    bool done = d < rec.CycleProgress;
                    string txt = Msg(player, "CycleDayLine", d + 1, string.Join(", ", items)) + (done ? " [" + Msg(player, "CycleSigned") + "]" : string.Empty);
                    AddLabel(ui, MainPanel, $"{left:0.###} {top - 0.11f:0.###}", $"{left + 0.45f:0.###} {top:0.###}", txt, 11, TextAnchor.MiddleLeft, done ? "0.60 0.90 0.65 1" : "0.90 0.90 0.92 1");
                }
            }
            else if (session.View == "claims")
            {
                AddLabel(ui, MainPanel, "0.04 0.76", "0.96 0.83", Msg(player, "PendingTitle"), 14, TextAnchor.MiddleLeft, "0.96 0.90 0.72 1");
                var open = new List<ClaimRecord>();
                for (int i = data.Claims.Count - 1; i >= 0 && open.Count < 8; i--)
                {
                    ClaimRecord c = data.Claims[i];
                    if (c.PlayerId == player.userID && (c.State == "pending" || c.State == "delivering")) open.Add(c);
                }

                for (int i = 0; i < open.Count; i++)
                {
                    ClaimRecord c = open[i];
                    float top = 0.74f - i * 0.07f;
                    string status = c.State == "pending" ? Msg(player, "Pending") : Msg(player, "Review");
                    string txt = $"{LocalizedRewardName(player, c)} x{c.Amount}  [{status}]";
                    AddLabel(ui, MainPanel, $"0.04 {top - 0.06f:0.###}", $"0.96 {top:0.###}", txt, 12, TextAnchor.MiddleLeft, "0.92 0.92 0.92 1");
                }
                if (open.Count == 8)
                {
                    AddLabel(ui, MainPanel, "0.04 0.24", "0.96 0.29", Msg(player, "LatestEight"), 11, TextAnchor.MiddleLeft, "0.75 0.78 0.80 1");
                }
            }

            // Footer
            if (!string.IsNullOrEmpty(session.Notice))
            {
                AddLabel(ui, MainPanel, "0.04 0.19", "0.96 0.24", session.Notice, 12, TextAnchor.MiddleLeft, "0.95 0.85 0.60 1");
            }

            if (session.View == "cycle")
            {
                bool canSign = !rec.Signed && rec.Seconds >= settings.SignInMinutes * 60;
                AddButton(ui, MainPanel, "0.04 0.10", "0.34 0.18", canSign ? "0.20 0.48 0.34 1" : "0.27 0.29 0.31 1",
                    "dailyrewards.action sign", Msg(player, "SignButton"), 13);
            }
            else
            {
                AddButton(ui, MainPanel, "0.04 0.10", "0.34 0.18", activeTickets > 0 ? "0.47 0.34 0.17 1" : "0.27 0.29 0.31 1",
                    "dailyrewards.action draw", Msg(player, "DrawButton"), 13);
            }

            AddButton(ui, MainPanel, "0.36 0.10", "0.76 0.18", pendingCount > 0 ? "0.20 0.41 0.50 1" : "0.27 0.29 0.31 1",
                "dailyrewards.action collect", Msg(player, "CollectButton"), 13);

            AddButton(ui, MainPanel, "0.80 0.10", "0.96 0.18", "0.27 0.29 0.31 1", "dailyrewards.action refresh", "↻", 16);

            AddLabel(ui, MainPanel, "0.04 0.03", "0.96 0.09", Msg(player, "Claims", pendingCount, reviewCount), 12, TextAnchor.MiddleLeft, "0.78 0.82 0.86 1");

            // Draw result modal
            if (!string.IsNullOrEmpty(session.DrawResultText))
            {
                string modal = MainPanel + ".Modal";
                ui.Add(new CuiPanel
                {
                    Image = { Color = "0.16 0.22 0.27 0.99" },
                    RectTransform = { AnchorMin = "0.13 0.31", AnchorMax = "0.87 0.64" }
                }, MainPanel, modal);
                AddLabel(ui, modal, "0.06 0.68", "0.94 0.94", Msg(player, "ResultTitle"), 17, TextAnchor.MiddleCenter, "0.96 0.88 0.62 1");
                AddLabel(ui, modal, "0.06 0.30", "0.94 0.66", session.DrawResultText, 16, TextAnchor.MiddleCenter, "1 1 1 1");
                AddButton(ui, modal, "0.28 0.06", "0.72 0.25", "0.20 0.48 0.34 1", "dailyrewards.action ack", Msg(player, "Acknowledge"), 14);
            }

            CuiHelper.AddUi(player, ui);
        }

        private void RenderEventPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || !eventSessions.TryGetValue(player.userID, out EventUiSession session)) return;

            DateTime now = DateTime.UtcNow;
            List<EventGiftDef> visible = GetVisibleEvents(player.userID, now);
            bool zh = IsChinese(player);
            string cmdPrefix = $"dailyrewards.event {session.Token} ";

            CuiHelper.DestroyUi(player, EventPanel);
            var ui = new CuiElementContainer();

            ui.Add(new CuiPanel
            {
                Image = { Color = "0.12 0.16 0.20 0.98" },
                RectTransform = { AnchorMin = "0.16 0.12", AnchorMax = "0.84 0.88" },
                CursorEnabled = true
            }, MainOverlay, EventPanel);

            AddButton(ui, EventPanel, "0.90 0.92", "0.97 0.98", "0.46 0.13 0.12 1", cmdPrefix + "close", "X", 14);

            EventGiftDef selected = !string.IsNullOrEmpty(session.SelectedId) ? visible.Find(g => g.Id == session.SelectedId) : null;
            if (selected == null)
            {
                AddLabel(ui, EventPanel, "0.05 0.91", "0.88 0.98", zh ? "园区活动礼包" : "Facility Event Gifts", 18, TextAnchor.MiddleLeft, "0.96 0.90 0.72 1");

                int pages = Math.Max(1, (visible.Count + 3) / 4);
                session.Page = Mathf.Clamp(session.Page, 0, pages - 1);
                int start = session.Page * 4;

                for (int row = 0; row < 4 && start + row < visible.Count; row++)
                {
                    int idx = start + row;
                    EventGiftDef g = visible[idx];
                    EventCopyLocale copy = zh ? g.Copy?.Zh : g.Copy?.En;
                    float top = 0.88f - row * 0.19f;
                    string bg = string.IsNullOrEmpty(g.Theme?.Background) ? "0.18 0.22 0.27 0.96" : g.Theme.Background;
                    string statusTag = HasClaimedEvent(g, player.userID)
                        ? (zh ? "[已领取]" : "[Claimed]")
                        : (IsEventOpen(g, now) ? (zh ? "[可领取]" : "[Ready]") : (zh ? "[敬请期待]" : "[Soon]"));

                    string text = $"{copy?.Title ?? g.Id}  {statusTag}\n{copy?.Summary ?? string.Empty}";
                    AddButton(ui, EventPanel, $"0.05 {top - 0.17f:0.###}", $"0.95 {top:0.###}", bg, cmdPrefix + "select" + idx, text, 13);
                }

                AddButton(ui, EventPanel, "0.05 0.04", "0.25 0.11", "0.24 0.30 0.36 1", cmdPrefix + "prev", zh ? "上一页" : "Prev", 12);
                AddLabel(ui, EventPanel, "0.27 0.04", "0.73 0.11", $"{session.Page + 1} / {pages}", 13, TextAnchor.MiddleCenter, "0.9 0.9 0.9 1");
                AddButton(ui, EventPanel, "0.75 0.04", "0.95 0.11", "0.24 0.30 0.36 1", cmdPrefix + "next", zh ? "下一页" : "Next", 12);
            }
            else
            {
                EventCopyLocale copy = zh ? selected.Copy?.Zh : selected.Copy?.En;
                string accent = string.IsNullOrEmpty(selected.Theme?.Accent) ? "0.65 0.47 0.25 1" : selected.Theme.Accent;

                ui.Add(new CuiPanel
                {
                    Image = { Color = accent },
                    RectTransform = { AnchorMin = "0.02 0.985", AnchorMax = "0.98 0.995" }
                }, EventPanel);

                AddButton(ui, EventPanel, "0.04 0.92", "0.25 0.98", "0.24 0.30 0.36 1", cmdPrefix + "back", zh ? "← 返回活动" : "← Events", 12);
                AddLabel(ui, EventPanel, "0.05 0.84", "0.95 0.91", copy?.Title ?? selected.Id, 18, TextAnchor.MiddleLeft, "0.96 0.90 0.72 1");
                AddLabel(ui, EventPanel, "0.05 0.44", "0.95 0.83", copy?.Body ?? string.Empty, 13, TextAnchor.UpperLeft, "0.90 0.92 0.94 1");

                string rewardLine = BuildEventRewardSummary(player, selected);
                AddLabel(ui, EventPanel, "0.05 0.28", "0.95 0.43", rewardLine, 12, TextAnchor.MiddleLeft, "0.95 0.88 0.68 1");

                bool canClaim = IsEventOpen(selected, now) && !HasClaimedEvent(selected, player.userID);
                string claimLabel = !string.IsNullOrEmpty(copy?.Claim) ? copy.Claim : (zh ? "领取礼包" : "Claim Gift");
                AddButton(ui, EventPanel, "0.06 0.10", "0.50 0.19", canClaim ? accent : "0.27 0.29 0.31 1", cmdPrefix + "claim", claimLabel, 14);
                AddButton(ui, EventPanel, "0.52 0.10", "0.73 0.19", "0.48 0.24 0.19 1", cmdPrefix + "collect", zh ? "领取待领" : "Collect", 12);
                AddButton(ui, EventPanel, "0.76 0.10", "0.94 0.19", "0.28 0.34 0.42 1", cmdPrefix + "daily", zh ? "每日抽奖" : "Daily Draw", 12);

                if (!string.IsNullOrEmpty(session.Notice))
                {
                    AddLabel(ui, EventPanel, "0.05 0.02", "0.95 0.09", session.Notice, 12, TextAnchor.MiddleLeft, "0.95 0.85 0.60 1");
                }
            }

            CuiHelper.AddUi(player, ui);
        }

        private string BuildEventRewardSummary(BasePlayer player, EventGiftDef g)
        {
            var parts = new List<string>();
            if (g.Rewards != null)
            {
                if (g.Rewards.CatCoins > 0) parts.Add((IsChinese(player) ? "猫币" : "Coins") + " x" + g.Rewards.CatCoins);
                if (g.Rewards.Items != null)
                {
                    foreach (RewardDef item in g.Rewards.Items) parts.Add($"{LocalizedRewardName(player, item)} x{item.Amount}");
                }
                if (g.Rewards.DrawGrants != null)
                {
                    foreach (EventDrawGrantDef dg in g.Rewards.DrawGrants)
                    {
                        if (dg.Count > 0) parts.Add((IsChinese(player) ? "抽奖券" : "Draw Tickets") + " x" + dg.Count);
                    }
                }
            }
            return (IsChinese(player) ? "礼包内容：" : "Rewards: ") + string.Join(", ", parts);
        }

        private static void AddLabel(CuiElementContainer ui, string parent, string min, string max, string text, int size, TextAnchor align, string color)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = align, Color = color },
                RectTransform = { AnchorMin = min, AnchorMax = max }
            }, parent);
        }

        private static void AddButton(CuiElementContainer ui, string parent, string min, string max, string color, string cmd, string text, int size)
        {
            ui.Add(new CuiButton
            {
                Button = { Color = color, Command = cmd },
                RectTransform = { AnchorMin = min, AnchorMax = max },
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter, Color = "1 1 1 1" }
            }, parent);
        }

        #endregion

        #region Helpers

        private string DayKey(DateTime utc)
        {
            return utc.AddHours(8 - settings.ResetHour).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        private DateTime NextResetUtc(DateTime utc)
        {
            DateTime cst = utc.AddHours(8);
            DateTime todayReset = new DateTime(cst.Year, cst.Month, cst.Day, settings.ResetHour, 0, 0, DateTimeKind.Unspecified);
            if (cst >= todayReset) todayReset = todayReset.AddDays(1);
            return DateTime.SpecifyKind(todayReset.AddHours(-8), DateTimeKind.Utc);
        }

        private static bool TryParseUtc(string raw, out DateTime utc)
        {
            return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
        }

        private int CountPlayerClaims(ulong userId, string state)
        {
            int count = 0;
            for (int i = 0; i < data.Claims.Count; i++)
            {
                ClaimRecord c = data.Claims[i];
                if (c.PlayerId == userId && c.State == state) count++;
            }
            return count;
        }

        private int CountActiveTickets(ulong userId, DateTime now)
        {
            int count = 0;
            for (int i = 0; i < data.Tickets.Count; i++)
            {
                TicketRecord t = data.Tickets[i];
                if (t.PlayerId == userId && t.DrawClaimId == 0 && !t.PendingActivation && t.ExpiresUtc > now) count++;
            }
            return count;
        }

        private int CountQueuedTickets(ulong userId)
        {
            int count = 0;
            for (int i = 0; i < data.Tickets.Count; i++)
            {
                TicketRecord t = data.Tickets[i];
                if (t.PlayerId == userId && t.DrawClaimId == 0 && t.PendingActivation) count++;
            }
            return count;
        }

        private TicketRecord FindOldestActiveTicket(ulong userId, DateTime now)
        {
            TicketRecord best = null;
            for (int i = 0; i < data.Tickets.Count; i++)
            {
                TicketRecord t = data.Tickets[i];
                if (t.PlayerId != userId || t.DrawClaimId != 0 || t.PendingActivation || t.ExpiresUtc <= now) continue;
                if (best == null || t.ExpiresUtc < best.ExpiresUtc || (t.ExpiresUtc == best.ExpiresUtc && t.Id < best.Id))
                {
                    best = t;
                }
            }
            return best;
        }

        private bool HasExpiringTicket(ulong userId, DateTime now)
        {
            DateTime soon = now.AddHours(24);
            for (int i = 0; i < data.Tickets.Count; i++)
            {
                TicketRecord t = data.Tickets[i];
                if (t.PlayerId == userId && t.DrawClaimId == 0 && !t.PendingActivation && t.ExpiresUtc > now && t.ExpiresUtc <= soon)
                {
                    return true;
                }
            }
            return false;
        }

        private string LocalizedRewardName(BasePlayer player, RewardDef r)
        {
            return IsChinese(player) ? (string.IsNullOrEmpty(r.NameZh) ? r.NameEn : r.NameZh) : (string.IsNullOrEmpty(r.NameEn) ? r.NameZh : r.NameEn);
        }

        private string LocalizedRewardName(BasePlayer player, ClaimRecord c)
        {
            return IsChinese(player) ? (string.IsNullOrEmpty(c.NameZh) ? c.NameEn : c.NameZh) : (string.IsNullOrEmpty(c.NameEn) ? c.NameZh : c.NameEn);
        }

        private double GetEconomicsBalance(string userId)
        {
            object res = Economics?.Call("Balance", userId);
            return res != null ? Convert.ToDouble(res, CultureInfo.InvariantCulture) : 0.0;
        }

        private double ReadEconomicsBalanceLimit()
        {
            try
            {
                string cfgPath = Path.Combine(Interface.Oxide.ConfigDirectory, "Economics.json");
                if (!File.Exists(cfgPath)) return 0.0;
                JObject obj = JObject.Parse(File.ReadAllText(cfgPath));
                JToken tok = obj["Balance limit for accounts (0 to disable)"] ?? obj["Maximum balance for accounts (0 to disable)"];
                return tok != null ? tok.Value<double>() : 0.0;
            }
            catch
            {
                return 0.0;
            }
        }

        #endregion
    }
}
