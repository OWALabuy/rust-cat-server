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
        private bool storeLoadFailed;

        private Timer sampleTimer;
        private Timer saveTimer;
        private Timer debounceSaveTimer;
        private double cachedEconomicsBalanceLimit;
        private int tickCount;

        // Runtime-only player tracking (zero OnPlayerInput!)
        private readonly Dictionary<ulong, DateTime> lastSampleUtc = new Dictionary<ulong, DateTime>();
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
            [JsonProperty("Russian name")] public string NameRu = string.Empty;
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
            [JsonProperty("ru")] public EventCopyLocale Ru = new EventCopyLocale();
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
            [JsonProperty("Ticket lifetime in daily reset cycles")] public int TicketDays = 7;
            [JsonProperty("Maximum unused tickets")] public int MaxTickets = 21;
            [JsonProperty("Thirty-minute item")] public RewardDef Thirty = new RewardDef { Shortname = "scrap", Amount = 500, NameZh = "废料", NameEn = "Scrap", NameRu = "Металлолом" };
            [JsonProperty("Sixty-minute item")] public RewardDef Sixty = new RewardDef { Shortname = "charcoal", Amount = 10000, NameZh = "木炭", NameEn = "Charcoal", NameRu = "Древесный уголь" };
            [JsonProperty("Ninety-minute item")] public RewardDef Ninety = new RewardDef { Shortname = "supply.signal", Amount = 1, NameZh = "简单武直烟", NameEn = "Easy Heli Signal", NameRu = "Сигнал вертолёта [Лёгкий]", HeliTier = "easy" };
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
            public string NameRu = string.Empty;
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
                new RewardDef { Shortname = "cloth", Amount = 500, NameZh = "布", NameEn = "Cloth", NameRu = "Ткань", Weight = 350 },
                new RewardDef { Shortname = "lowgradefuel", Amount = 300, NameZh = "低级燃料", NameEn = "Low Grade Fuel", NameRu = "Топливо (ТНК)", Weight = 250 },
                new RewardDef { Shortname = "metal.fragments", Amount = 1500, NameZh = "金属碎片", NameEn = "Metal Fragments", NameRu = "Фрагменты металла", Weight = 200 },
                new RewardDef { Shortname = "scrap", Amount = 1000, NameZh = "废料", NameEn = "Scrap", NameRu = "Металлолом", Weight = 120 },
                new RewardDef { Shortname = "syringe.medical", Amount = 10, NameZh = "医疗针", NameEn = "Medical Syringes", NameRu = "Мед. шприц", Weight = 70 },
                new RewardDef { Shortname = "", Amount = 150, NameZh = "猫币", NameEn = "Cat Coins", NameRu = "Котокоины", Weight = 10 }
            };
        }

        private static List<RewardDef> DefaultCycleBase()
        {
            return new List<RewardDef>
            {
                new RewardDef { Shortname = "wood", Amount = 5000, NameZh = "木头", NameEn = "Wood", NameRu = "Дерево" },
                new RewardDef { Shortname = "stones", Amount = 5000, NameZh = "石头", NameEn = "Stones", NameRu = "Камни" },
                new RewardDef { Shortname = "metal.fragments", Amount = 3000, NameZh = "金属碎片", NameEn = "Metal Fragments", NameRu = "Фрагменты металла" }
            };
        }

        private static List<CycleDayDef> DefaultCycleDays()
        {
            return new List<CycleDayDef>
            {
                new CycleDayDef { CatCoins = 20, Extra = new List<RewardDef> { new RewardDef { Shortname = "scrap", Amount = 300, NameZh = "废料", NameEn = "Scrap", NameRu = "Металлолом" }, new RewardDef { Shortname = "cloth", Amount = 500, NameZh = "布", NameEn = "Cloth", NameRu = "Ткань" } } },
                new CycleDayDef { CatCoins = 25, Extra = new List<RewardDef> { new RewardDef { Shortname = "lowgradefuel", Amount = 300, NameZh = "低级燃料", NameEn = "Low Grade Fuel", NameRu = "Топливо (ТНК)" }, new RewardDef { Shortname = "syringe.medical", Amount = 5, NameZh = "医疗针", NameEn = "Medical Syringes", NameRu = "Мед. шприц" }, new RewardDef { Shortname = "metal.refined", Amount = 50, NameZh = "高金", NameEn = "High Quality Metal", NameRu = "МВК" } } },
                new CycleDayDef { CatCoins = 30, Extra = new List<RewardDef> { new RewardDef { Shortname = "explosive.satchel", Amount = 15, NameZh = "豆罐炸药", NameEn = "Satchel Charges", NameRu = "Связка бобовых гранат" }, new RewardDef { Shortname = "sulfur", Amount = 1000, NameZh = "硫磺", NameEn = "Sulfur", NameRu = "Сера" } } },
                new CycleDayDef { CatCoins = 35, Extra = new List<RewardDef> { new RewardDef { Shortname = "rocket.launcher", Amount = 1, NameZh = "火箭发射器", NameEn = "Rocket Launcher", NameRu = "Ракетница" }, new RewardDef { Shortname = "ammo.rocket.basic", Amount = 4, NameZh = "普通火箭弹", NameEn = "Rockets", NameRu = "Ракета" }, new RewardDef { Shortname = "scrap", Amount = 400, NameZh = "废料", NameEn = "Scrap", NameRu = "Металлолом" } } },
                new CycleDayDef { CatCoins = 40, Extra = new List<RewardDef> { new RewardDef { Shortname = "charcoal", Amount = 5000, NameZh = "木炭", NameEn = "Charcoal", NameRu = "Древесный уголь" }, new RewardDef { Shortname = "ammo.rifle", Amount = 240, NameZh = "5.56 子弹", NameEn = "5.56 Ammo", NameRu = "Патроны 5,56 мм" }, new RewardDef { Shortname = "syringe.medical", Amount = 10, NameZh = "医疗针", NameEn = "Medical Syringes", NameRu = "Мед. шприц" }, new RewardDef { Shortname = "metal.refined", Amount = 100, NameZh = "高金", NameEn = "High Quality Metal", NameRu = "МВК" } } },
                new CycleDayDef { CatCoins = 45, Extra = new List<RewardDef> { new RewardDef { Shortname = "ammo.rocket.hv", Amount = 10, NameZh = "高速火箭弹", NameEn = "High Velocity Rockets", NameRu = "Скоростная ракета" }, new RewardDef { Shortname = "ammo.rocket.basic", Amount = 4, NameZh = "普通火箭弹", NameEn = "Rockets", NameRu = "Ракета" }, new RewardDef { Shortname = "lowgradefuel", Amount = 300, NameZh = "低级燃料", NameEn = "Low Grade Fuel", NameRu = "Топливо (ТНК)" } } },
                new CycleDayDef { CatCoins = 50, Extra = new List<RewardDef> { new RewardDef { Shortname = "ammo.rifle.explosive", Amount = 128, NameZh = "爆炸子弹", NameEn = "Explosive 5.56 Ammo", NameRu = "Разрывные 5,56 мм" }, new RewardDef { Shortname = "sulfur", Amount = 1500, NameZh = "硫磺", NameEn = "Sulfur", NameRu = "Сера" }, new RewardDef { Shortname = "scrap", Amount = 500, NameZh = "废料", NameEn = "Scrap", NameRu = "Металлолом" } } },
                new CycleDayDef { CatCoins = 75, Extra = new List<RewardDef> { new RewardDef { Shortname = "explosive.timed", Amount = 4, NameZh = "C4", NameEn = "C4", NameRu = "C4" }, new RewardDef { Shortname = "ammo.rocket.basic", Amount = 4, NameZh = "普通火箭弹", NameEn = "Rockets", NameRu = "Ракета" }, new RewardDef { Shortname = "metal.refined", Amount = 150, NameZh = "高金", NameEn = "High Quality Metal", NameRu = "МВК" } } }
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
                ["Title"] = "Ministry of Plenty · Daily Rations",
                ["Status"] = "Online today: {0}/90m | Total days: {1} | Resets {2} (UTC+8)",
                ["SignedState"] = "Checked in today",
                ["CanSign"] = "Check-in ready",
                ["SignProgress"] = "Stay online {0} min to check in ({1}/{0})",
                ["SignButton"] = "Check In",
                ["CycleButton"] = "8-Day Loop",
                ["CycleBadge"] = "Cycle {0} · Day {1}/8",
                ["CycleStage"] = "8-Day Loop · Cycle {0} ({1}/8 done)",
                ["CycleLegacy"] = "Progress never resets on missed days",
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
                ["LatestEight"] = "Showing latest 8 entries (Collect Pending claims all).",
                ["Claims"] = "Pending: {0} | Review: {1}",
                ["Unavailable"] = "Daily check-in unavailable.",
                ["OpenOnly"] = "Type /daily to open the check-in panel.",
                ["AlreadySigned"] = "Already checked in today.",
                ["NotYet"] = "Stay online {0} minutes to unlock check-in.",
                ["Signed"] = "<color=#F5C97A>[Ministry of Plenty]</color> Check-in recorded! Rations delivered (overflow saved under Pending).",
                ["NoTickets"] = "No draw tickets left. Earn more via check-in or 60/90m playtime.",
                ["DrawResult"] = "<color=#F5C97A>[Ministry of Plenty]</color> Devotion verified—issued {0} x{1}!",
                ["LatestDraw"] = "Last draw: {0} x{1}",
                ["DrawBusy"] = "Wait 2 seconds between draws.",
                ["ResultTitle"] = "Draw Result",
                ["Acknowledge"] = "OK",
                ["NothingToCollect"] = "No pending rewards.",
                ["Collected"] = "Collected {0} reward(s).",
                ["DrawPending"] = "<color=#F5C97A>[Ministry of Plenty]</color> Devotion verified—{0} x{1} saved under Pending.",
                ["DeliveryUnavailable"] = "Reward delivery unavailable. Try again later.",
                ["EconomicsMissing"] = "Balance system temporarily unavailable; coins saved under Pending.",
                ["CoinLimit"] = "Wallet cap reached; coins saved under Pending.",
                ["HeliMissing"] = "Heli summon temporarily unavailable; signal saved under Pending.",
                ["InventoryFull"] = "Need {0} free inventory slot(s); saved under Pending.",
                ["NeedsReview"] = "Delivery interrupted. Contact staff to verify.",
                ["Reminder"] = "<color=#F5C97A>[Ministry of Plenty]</color> Daily rations ready or a ticket is expiring—run /daily to collect.",
                ["EventNavBtn"] = "Events",
                ["EventTitle"] = "FACILITY EVENT GIFTS",
                ["EventEmpty"] = "No active event gifts right now.",
                ["EventNotOpen"] = "This event gift is not open.",
                ["EventAlreadyClaimed"] = "You already claimed this event gift.",
                ["EventClaimed"] = "Claimed! Delivered {0} reward(s).",
                ["EventClaimedTag"] = "Claimed",
                ["EventReadyTag"] = "Ready",
                ["EventSoonTag"] = "Soon",
                ["Prev"] = "Prev",
                ["Next"] = "Next",
                ["EventBack"] = "← Events",
                ["EventContents"] = "GIFT CONTENTS",
                ["EventCoins"] = "Coins",
                ["EventTickets"] = "Tickets",
                ["EventClaimedWipe"] = "Claimed This Wipe",
                ["EventClaimBtn"] = "Claim Gift",
                ["EventCollectBtn"] = "Collect Pending",
                ["EventDailyBtn"] = "Daily Check-In",
                ["EventCloseHint"] = "Click outside to close",
                ["MilestoneTime"] = "{0} min",
                ["DrawPool"] = "DAILY DRAW POOL",
                ["CycleDay"] = "DAY {0}",
                ["Refresh"] = "Refresh"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Title"] = "富裕部 · 每日配给",
                ["Status"] = "今日在线：{0}/90 分 | 累计登录：{1} 天 | 重置：{2}",
                ["SignedState"] = "今日已打卡",
                ["CanSign"] = "可以打卡",
                ["SignProgress"] = "在线满 {0} 分钟解锁打卡（{1}/{0}）",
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
                ["NotYet"] = "再在线满 {0} 分钟才能打卡。",
                ["Signed"] = "<color=#F5C97A>[富裕部]</color> 打卡签收成功！配给已入包，包满部分暂存“待领”。",
                ["NoTickets"] = "抽奖券用光了，打卡或在线满 60/90 分钟再领。",
                ["DrawResult"] = "<color=#F5C97A>[富裕部]</color> 经思想纯度核验，配发 {0} x{1}！",
                ["LatestDraw"] = "上次抽中：{0} x{1}",
                ["DrawBusy"] = "慢点抽，隔 2 秒再来。",
                ["ResultTitle"] = "抽奖结果",
                ["Acknowledge"] = "知道了",
                ["NothingToCollect"] = "没有待领的奖品。",
                ["Collected"] = "已领取 {0} 项奖品。",
                ["DrawPending"] = "<color=#F5C97A>[富裕部]</color> 经思想纯度核验，配发 {0} x{1}（已暂存待领）。",
                ["DeliveryUnavailable"] = "发奖暂不可用，稍后再试。",
                ["EconomicsMissing"] = "余额系统暂不可用，请稍后再试（猫币已暂存待领）。",
                ["CoinLimit"] = "猫币已达上限，花掉一点再来领。",
                ["HeliMissing"] = "召唤系统暂不可用，请稍后再试（信号烟已暂存待领）。",
                ["InventoryFull"] = "主背包需要 {0} 个空位，已暂存待领。",
                ["NeedsReview"] = "有发放中断记录，请联系管理员核对。",
                ["Reminder"] = "<color=#F5C97A>[富裕部]</color> 今日配给或出勤津贴已备妥（或抽奖券快过期），请输 /daily 按时签收。",
                ["EventNavBtn"] = "活动礼包",
                ["EventTitle"] = "园区活动礼包",
                ["EventEmpty"] = "当前没有开放中的活动礼包。",
                ["EventNotOpen"] = "该活动当前未开放领取。",
                ["EventAlreadyClaimed"] = "你已领取过该活动礼包。",
                ["EventClaimed"] = "领取成功！已发放 {0} 项奖励。",
                ["EventClaimedTag"] = "已领取",
                ["EventReadyTag"] = "可领取",
                ["EventSoonTag"] = "敬请期待",
                ["Prev"] = "上一页",
                ["Next"] = "下一页",
                ["EventBack"] = "← 返回活动",
                ["EventContents"] = "礼包内容",
                ["EventCoins"] = "猫币",
                ["EventTickets"] = "抽奖券",
                ["EventClaimedWipe"] = "本档已领取",
                ["EventClaimBtn"] = "领取礼包",
                ["EventCollectBtn"] = "领取待领物品",
                ["EventDailyBtn"] = "去每日打卡",
                ["EventCloseHint"] = "点击窗口外空白处关闭",
                ["MilestoneTime"] = "{0} 分钟",
                ["DrawPool"] = "每日奖池概率一览",
                ["CycleDay"] = "第 {0} 天",
                ["Refresh"] = "刷新"
            };

            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Title"] = "Министерство изобилия · Паёк",
                ["Status"] = "Сегодня в игре: {0} мин | Награды до 90 мин | Дней в игре: {1} | Сброс: {2} (UTC+8)",
                ["SignedState"] = "Отметка принята",
                ["CanSign"] = "Можно отметиться",
                ["SignProgress"] = "Для отметки нужно {0} мин в игре ({1}/{0})",
                ["SignButton"] = "Отметиться",
                ["CycleButton"] = "Цикл на 8 дней",
                ["CycleBadge"] = "Цикл {0} · День {1}/8",
                ["CycleStage"] = "Цикл № {0} · Отметок: {1}/8",
                ["CycleLegacy"] = "Пропуски не сбрасывают прогресс",
                ["CycleBase"] = "За каждую отметку: {0}",
                ["CycleDayLine"] = "День {0}: {1}",
                ["CycleSigned"] = "Получено",
                ["Locked"] = "Закрыто",
                ["Paid"] = "Открыто",
                ["Pending"] = "К выдаче",
                ["Review"] = "На проверке",
                ["Ticket"] = "1 лотерейный билет",
                ["Tickets"] = "Лотерейные билеты: {0}/{1}",
                ["DrawButton"] = "Испытать удачу (1 билет)",
                ["CollectButton"] = "Забрать всё",
                ["CollectBusy"] = "Выдача…",
                ["PendingButton"] = "К выдаче ({0})",
                ["BackButton"] = "Назад",
                ["PendingTitle"] = "Награды к выдаче",
                ["LatestEight"] = "В списке последние 8 наград. Кнопка «Забрать всё» выдаёт и остальные.",
                ["Claims"] = "К выдаче: {0} | На проверке: {1}",
                ["Unavailable"] = "Ежедневные отметки недоступны.",
                ["OpenOnly"] = "Введите /daily, чтобы открыть меню.",
                ["AlreadySigned"] = "Вы уже отметились сегодня.",
                ["NotYet"] = "Для отметки нужно провести в игре {0} мин за день.",
                ["Signed"] = "<color=#F5C97A>[Министерство изобилия]</color> Отметка принята! Что не поместилось в инвентаре, ждёт в разделе «К выдаче».",
                ["NoTickets"] = "Билеты закончились. Их дают за отметку и за 60 и 90 мин в игре.",
                ["DrawResult"] = "<color=#F5C97A>[Министерство изобилия]</color> Чистота помыслов подтверждена. Вам полагается: {0} ×{1}!",
                ["LatestDraw"] = "Последний приз: {0} ×{1}",
                ["DrawBusy"] = "Подождите 2 секунды между попытками.",
                ["ResultTitle"] = "Результат розыгрыша",
                ["Acknowledge"] = "Понятно",
                ["NothingToCollect"] = "Наград к выдаче нет.",
                ["Collected"] = "Получено наград: {0}.",
                ["DrawPending"] = "<color=#F5C97A>[Министерство изобилия]</color> Чистота помыслов подтверждена. В разделе «К выдаче»: {0} ×{1}.",
                ["DeliveryUnavailable"] = "Выдача временно недоступна. Попробуйте позже.",
                ["EconomicsMissing"] = "Переводы временно недоступны. Котокоины сохранены в разделе «К выдаче».",
                ["CoinLimit"] = "Кошелёк полон. Потратьте часть Котокоинов и заберите награду.",
                ["HeliMissing"] = "Сигнал вертолёта пока недоступен. Заберите его позже в разделе «К выдаче».",
                ["InventoryFull"] = "Недостаточно места. Нужно свободных ячеек: {0}. Награда в разделе «К выдаче».",
                ["NeedsReview"] = "Выдача прервалась. Обратитесь к администратору для проверки.",
                ["Reminder"] = "<color=#F5C97A>[Министерство изобилия]</color> Вам положен паёк или истекает срок действия билета. Явитесь за довольствием: /daily.",
                ["EventNavBtn"] = "Подарки",
                ["EventTitle"] = "ПОДАРКИ КОМПЛЕКСА",
                ["EventEmpty"] = "Сейчас подарков нет.",
                ["EventNotOpen"] = "Сейчас этот подарок недоступен.",
                ["EventAlreadyClaimed"] = "Вы уже забрали этот подарок.",
                ["EventClaimed"] = "Подарок получен. Выдано наград: {0}.",
                ["EventClaimedTag"] = "Получено",
                ["EventReadyTag"] = "Доступно",
                ["EventSoonTag"] = "Скоро",
                ["Prev"] = "Назад",
                ["Next"] = "Далее",
                ["EventBack"] = "← События",
                ["EventContents"] = "В ПОДАРКЕ",
                ["EventCoins"] = "Котокоины",
                ["EventTickets"] = "Билеты",
                ["EventClaimedWipe"] = "Получено в этом вайпе",
                ["EventClaimBtn"] = "Забрать подарок",
                ["EventCollectBtn"] = "Забрать всё к выдаче",
                ["EventDailyBtn"] = "Ежедневная отметка",
                ["EventCloseHint"] = "Чтобы закрыть окно, нажмите за его пределами",
                ["MilestoneTime"] = "{0} мин",
                ["DrawPool"] = "ПРИЗЫ И ШАНСЫ",
                ["CycleDay"] = "День {0}",
                ["Refresh"] = "Обновить"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string format = lang.GetMessageByLanguage(key, this, PlayerLanguage(player));
            if (string.IsNullOrEmpty(format)) return key;
            return args == null || args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);
        }

        private string PlayerLanguage(BasePlayer player)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return code == "zh" ? "zh" : "zh-CN";
            return "en";
        }

        #endregion

        #region Lifecycle & Persistence

        private void OnServerInitialized()
        {
            LoadStore();
            if (storeLoadFailed)
            {
                PrintError("DailyRewards paused because existing data file failed to load. Fix or restore the data file and reload; original file will NOT be overwritten.");
                return;
            }
            RefreshEconomicsBalanceLimit();
            ready = true;

            DateTime now = DateTime.UtcNow;
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc) lastSampleUtc[p.userID] = now;
            }

            sampleTimer = timer.Every(10f, TickActivityAndUi);
            saveTimer = timer.Every(30f, () => SaveStore(false));
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin != null && plugin.Name == "Economics")
            {
                RefreshEconomicsBalanceLimit();
            }
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void Unload()
        {
            if (ready && settings != null && settings.Enabled)
            {
                DateTime now = DateTime.UtcNow;
                string day = DayKey(now);
                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p != null && !p.IsNpc && p.IsConnected) SamplePlayerPlaytime(p, now, day);
                }
            }

            ready = false;
            sampleTimer?.Destroy();
            sampleTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;
            debounceSaveTimer?.Destroy();
            debounceSaveTimer = null;

            try
            {
                SaveStore(false);
            }
            finally
            {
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
                lastSampleUtc.Clear();
                drawCooldowns.Clear();
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc || !ready) return;
            lastSampleUtc[player.userID] = DateTime.UtcNow;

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
            if (ready && settings != null && settings.Enabled && !player.IsNpc)
            {
                DateTime now = DateTime.UtcNow;
                SamplePlayerPlaytime(player, now, DayKey(now));
            }
            lastSampleUtc.Remove(player.userID);
            if (mainSessions.Remove(player.userID)) CuiHelper.DestroyUi(player, MainPanel);
            if (eventSessions.Remove(player.userID)) CuiHelper.DestroyUi(player, EventPanel);
        }

        private void LoadStore()
        {
            storeLoadFailed = false;
            StoreData loaded = null;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                try
                {
                    loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                    if (loaded == null)
                    {
                        storeLoadFailed = true;
                        PrintError("DailyRewards data file exists but deserialized to null; write-back locked to protect original save.");
                    }
                }
                catch (Exception ex)
                {
                    storeLoadFailed = true;
                    PrintError("Failed reading existing DailyRewards data; write-back locked to protect original save: " + ex.Message);
                }
            }

            data = loaded ?? new StoreData();
            if (data.Players == null) data.Players = new Dictionary<ulong, PlayerRecord>();
            if (data.Tickets == null) data.Tickets = new List<TicketRecord>();
            if (data.Claims == null) data.Claims = new List<ClaimRecord>();
            if (data.EventClaims == null) data.EventClaims = new HashSet<string>(StringComparer.Ordinal);
            if (data.EventWipes == null) data.EventWipes = new Dictionary<string, string>(StringComparer.Ordinal);

            if (!storeLoadFailed) PruneOldRecords();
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

        private void ScheduleDebouncedSave()
        {
            dirty = true;
            if (storeLoadFailed || debounceSaveTimer != null) return;
            debounceSaveTimer = timer.Once(2f, () =>
            {
                debounceSaveTimer = null;
                SaveStore(false);
            });
        }

        private void SaveStore(bool force)
        {
            if (storeLoadFailed || data == null || (!dirty && !force)) return;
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
            if (!lastSampleUtc.TryGetValue(player.userID, out DateTime prev))
            {
                lastSampleUtc[player.userID] = now;
                return;
            }

            double elapsed = Math.Min(15.0, Math.Max(0.0, (now - prev).TotalSeconds));
            lastSampleUtc[player.userID] = now;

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
            ScheduleDebouncedSave();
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
            ScheduleDebouncedSave();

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
            ScheduleDebouncedSave();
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

                double limit = cachedEconomicsBalanceLimit;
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

            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;

            if (claim.Shortname == "supply.signal" && !string.IsNullOrEmpty(claim.HeliTier))
            {
                if (HeliChallenge == null || !HeliChallenge.IsLoaded)
                {
                    error = Msg(player, "HeliMissing");
                    return false;
                }
                int freeSlots = (main.capacity - main.itemList.Count)
                    + (wearBackpack != null ? (wearBackpack.capacity - wearBackpack.itemList.Count) : 0);
                if (freeSlots < claim.Amount)
                {
                    error = Msg(player, "InventoryFull", claim.Amount);
                    return false;
                }

                int moved = 0;
                int bannerItemId = 0;
                string bannerName = string.Empty;
                try
                {
                    for (int i = 0; i < claim.Amount; i++)
                    {
                        Item sig = HeliChallenge.Call("CreateSignal", claim.HeliTier) as Item;
                        if (sig == null || sig.info.shortname != "supply.signal" || sig.skin == 0)
                        {
                            sig?.Remove();
                            break;
                        }
                        if (bannerItemId == 0)
                        {
                            bannerItemId = sig.info.itemid;
                            bannerName = LocalizedRewardName(player, claim);
                        }
                        if (!sig.MoveToContainer(main) && (wearBackpack == null || !sig.MoveToContainer(wearBackpack)))
                        {
                            sig.Remove();
                            break;
                        }
                        moved++;
                    }
                }
                catch (Exception ex)
                {
                    PrintError("DailyRewards signal delivery error: " + ex);
                }

                if (moved > 0 && bannerItemId != 0 && player.IsConnected)
                {
                    player.Command("note.inv", bannerItemId, moved, bannerName, (int)BaseEntity.GiveItemReason.PickedUp);
                }

                if (moved == claim.Amount)
                {
                    claim.State = "paid";
                    dirty = true;
                    return true;
                }
                if (moved > 0)
                {
                    claim.Amount -= moved;
                    claim.State = "pending";
                    dirty = true;
                    error = Msg(player, "InventoryFull", claim.Amount);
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

            bool canUseWearBackpack = wearBackpack != null && def.GetComponent<ItemModBackpack>() == null;
            int stack = Math.Max(1, def.stackable);
            int slots = (claim.Amount + stack - 1) / stack;
            int availSlots = (main.capacity - main.itemList.Count)
                + (canUseWearBackpack ? (wearBackpack.capacity - wearBackpack.itemList.Count) : 0);
            if (availSlots < slots)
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
                    if (item == null)
                    {
                        break;
                    }
                    if (!item.MoveToContainer(main) && (!canUseWearBackpack || !item.MoveToContainer(wearBackpack)))
                    {
                        int leftInItem = Mathf.Clamp(item.amount, 0, chunk);
                        item.Remove();
                        int partialAccepted = chunk - leftInItem;
                        if (partialAccepted > 0)
                        {
                            rem -= partialAccepted;
                            done += partialAccepted;
                        }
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

            if (done > 0 && player.IsConnected)
            {
                player.Command("note.inv", def.itemid, done, string.Empty, (int)BaseEntity.GiveItemReason.PickedUp);
            }

            if (rem == 0)
            {
                claim.State = "paid";
                dirty = true;
                return true;
            }
            if (done > 0)
            {
                claim.Amount = rem;
                claim.State = "pending";
                dirty = true;
                int remSlots = (rem + stack - 1) / stack;
                error = Msg(player, "InventoryFull", remSlots);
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
                NameEn = "Cat Coins",
                NameRu = "Котокоины",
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
                NameRu = r.NameRu ?? string.Empty,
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
                session.Notice = Msg(player, "EventNotOpen");
                return;
            }
            string key = EventClaimKey(g, player.userID);
            if (data.EventClaims.Contains(key))
            {
                session.Notice = Msg(player, "EventAlreadyClaimed");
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
            ScheduleDebouncedSave();
            session.Notice = string.IsNullOrEmpty(err)
                ? Msg(player, "EventClaimed", delivered)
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

        private const string BlurBackdrop = "assets/content/ui/uibackgroundblur-ingamemenu.mat";

        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string UiBackdrop = "0.078 0.082 0.086 0.84";
        private const string UiBg = "0.114 0.125 0.129 0.99";
        private const string UiHeader = "0.090 0.094 0.098 1";
        private const string UiCard = "0.157 0.157 0.157 1";
        private const string UiSlot = "0.090 0.094 0.098 1";
        private const string UiRowA = "0.157 0.157 0.157 1";
        private const string UiRowB = "0.133 0.137 0.137 1";
        private const string UiWell = "0.090 0.094 0.098 1";
        private const string UiLine = "0.314 0.286 0.271 1";

        private const string UiGreen = "0.259 0.302 0.102 1";
        private const string UiGreenBar = "0.722 0.733 0.149 1";
        private const string UiGreenText = "0.722 0.733 0.149 1";
        private const string UiGold = "0.290 0.220 0.090 1";
        private const string UiGoldBar = "0.980 0.741 0.184 1";
        private const string UiGoldText = "0.980 0.741 0.184 1";
        private const string UiBlue = "0.133 0.227 0.235 1";
        private const string UiBlueText = "0.557 0.753 0.486 1";
        private const string UiBtn = "0.196 0.188 0.184 1";
        private const string UiBtnMuted = "0.145 0.141 0.137 0.95";
        private const string UiRedSoft = "0.800 0.141 0.114 1";
        private const string UiRedText = "0.922 0.859 0.698 1";

        private const string UiTitle = "0.922 0.859 0.698 1";
        private const string UiText = "0.835 0.769 0.631 1";
        private const string UiMuted = "0.659 0.600 0.518 1";
        private const string UiNotice = "0.996 0.502 0.098 1";

        private const string CoinIconShortname = "easter.goldegg";

        private static int ResolveIconItemId(string shortname)
        {
            string lookup = string.IsNullOrEmpty(shortname) ? CoinIconShortname : shortname;
            ItemDefinition def = ItemManager.FindItemDefinition(lookup);
            if (def == null) def = ItemManager.FindItemDefinition(CoinIconShortname) ?? ItemManager.FindItemDefinition("scrap");
            return def != null ? def.itemid : 0;
        }

        private void RenderMainPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || !mainSessions.TryGetValue(player.userID, out MainUiSession session)) return;

            DateTime now = DateTime.UtcNow;
            string day = DayKey(now);
            PlayerRecord rec = GetOrCreatePlayer(player.userID, day);
            ActivatePendingTickets(player.userID, now);

            bool ru = PlayerLanguage(player) == "ru";
            int pendingCount = CountPlayerClaims(player.userID, "pending");
            int reviewCount = CountPlayerClaims(player.userID, "delivering");
            int activeTickets = CountActiveTickets(player.userID, now);
            int queuedTickets = CountQueuedTickets(player.userID);

            CuiHelper.DestroyUi(player, MainPanel);
            var ui = new CuiElementContainer();

            // Full-screen frosted blur backdrop (click outside to close)
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, MainOverlay, MainPanel);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "dailyrewards.action close" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, MainPanel);

            // Centered 840x580 Gruvbox Window with 1px sharp frame
            const string Frame = MainPanel + ".Frame";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-421 -291", OffsetMax = "421 291" }
            }, MainPanel, Frame);

            const string Win = MainPanel + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, Frame, Win);

            // Header bar (54px)
            AddBox(ui, Win, UiHeader, 0, 0, 840, 54);
            AddBox(ui, Win, UiGoldBar, 0, 0, 840, 2);
            AddBox(ui, Win, UiLine, 0, 54, 840, 1);

            AddText(ui, Win, Msg(player, "Title"), 18, 22, 10, 400, 34, TextAnchor.MiddleLeft, UiTitle);

            // Header navigation tabs
            int navX = 790;
            AddBtn(ui, Win, "×", "dailyrewards.action close", navX, 13, 32, 28, UiRedSoft, UiRedText, 16);

            bool claimsActive = session.View == "claims";
            navX -= 136;
            AddBtn(ui, Win, claimsActive ? Msg(player, "BackButton") : Msg(player, "PendingButton", pendingCount),
                claimsActive ? "dailyrewards.action main" : "dailyrewards.action claims",
                navX, 13, 128, 28, claimsActive ? UiGold : (pendingCount > 0 ? UiBlue : UiBtn),
                claimsActive ? UiGoldText : (pendingCount > 0 ? UiBlueText : UiText), 12);

            bool cycleActive = session.View == "cycle";
            navX -= 114;
            AddBtn(ui, Win, cycleActive ? Msg(player, "BackButton") : Msg(player, "CycleButton"),
                cycleActive ? "dailyrewards.action main" : "dailyrewards.action cycle",
                navX, 13, 106, 28, cycleActive ? UiGold : UiBtn, cycleActive ? UiGoldText : UiText, 12);

            if (session.FromEvent)
            {
                navX -= 92;
                AddBtn(ui, Win, Msg(player, "EventNavBtn"), "dailyrewards.action events", navX, 13, 84, 28, UiBtn, UiGoldText, 12);
            }

            // Status strip (y=62, h=28)
            int mins = (int)(rec.Seconds / 60.0);
            string resetCst = NextResetUtc(now).AddHours(8).ToString(ru ? "dd.MM HH:mm" : "MM-dd HH:mm", CultureInfo.InvariantCulture);
            AddBox(ui, Win, UiWell, 20, 64, 800, 28);
            AddText(ui, Win, Msg(player, "Status", mins, rec.LifetimeLoginDays, resetCst), 11, 32, 64, 776, 28, TextAnchor.MiddleLeft, UiMuted);

            if (session.View == "main")
            {
                // Top Card: Daily Sign-in & Playtime Milestones (y=102, h=172)
                AddBox(ui, Win, UiCard, 20, 102, 800, 172);
                AddBox(ui, Win, UiGreenBar, 20, 102, 3, 172);

                bool canSign = !rec.Signed && rec.Seconds >= settings.SignInMinutes * 60;
                int displayDay = rec.Signed ? Math.Max(1, rec.LastCycleDay) : (rec.CycleProgress + 1);
                string signText = Msg(player, "CycleBadge", rec.CycleNumber, displayDay) + "   ·   "
                    + (rec.Signed ? Msg(player, "SignedState") : (canSign ? Msg(player, "CanSign") : Msg(player, "SignProgress", settings.SignInMinutes, mins)));
                AddText(ui, Win, signText, 14, 36, 112, 580, 28, TextAnchor.MiddleLeft, UiTitle);

                AddBtn(ui, Win, rec.Signed ? Msg(player, "SignedState") : Msg(player, "SignButton"), "dailyrewards.action sign",
                    640, 110, 166, 34, canSign ? UiGreen : UiBtnMuted, canSign ? UiGreenText : UiMuted, 13);

                // Visual 90-minute playtime progress bar
                float ratio = Mathf.Clamp01((float)(rec.Seconds / (90.0 * 60.0)));
                AddBox(ui, Win, UiWell, 36, 152, 770, 10);
                int fillW = Mathf.RoundToInt(770f * ratio);
                if (fillW > 0)
                {
                    AddBox(ui, Win, UiGreenBar, 36, 152, fillW, 10);
                }

                // 3 Playtime Milestone Cards side-by-side (y=172, h=88)
                var milestones = new[]
                {
                    new { Mins = 30, Bit = 1, Reward = settings.Thirty, ExtraTicket = false },
                    new { Mins = 60, Bit = 2, Reward = settings.Sixty, ExtraTicket = true },
                    new { Mins = 90, Bit = 4, Reward = settings.Ninety, ExtraTicket = true }
                };
                for (int i = 0; i < milestones.Length; i++)
                {
                    var m = milestones[i];
                    int mx = 36 + i * 260;
                    bool unlocked = (rec.Milestones & m.Bit) != 0;
                    AddBox(ui, Win, UiWell, mx, 172, 250, 88);
                    AddBox(ui, Win, unlocked ? UiGreenBar : UiLine, mx, 172, 250, 2);

                    // Item icon slot (52x52)
                    AddBox(ui, Win, UiSlot, mx + 10, 190, 54, 54);
                    AddItemIcon(ui, Win, ResolveIconItemId(m.Reward.Shortname), mx + 14, 194, 46, 46);

                    AddText(ui, Win, Msg(player, "MilestoneTime", m.Mins), 11, mx + 74, 180, 80, 18, TextAnchor.MiddleLeft, UiMuted);
                    AddBox(ui, Win, unlocked ? UiGreen : UiBtnMuted, mx + 170, 180, 70, 18);
                    AddText(ui, Win, unlocked ? Msg(player, "Paid") : Msg(player, "Locked"), 10, mx + 170, 180, 70, 18,
                        TextAnchor.MiddleCenter, unlocked ? UiGreenText : UiMuted);

                    string rName = LocalizedRewardName(player, m.Reward);
                    AddText(ui, Win, $"{rName} ×{m.Reward.Amount}", ru ? 11 : 13, mx + 74, 202, 168, 22, TextAnchor.MiddleLeft,
                        unlocked ? UiGreenText : UiTitle);
                    if (m.ExtraTicket)
                    {
                        AddText(ui, Win, "+ " + Msg(player, "Ticket"), 11, mx + 74, 226, 168, 20, TextAnchor.MiddleLeft, UiGoldText);
                    }
                }

                // Bottom Card: Draw Pool (y=286, h=198)
                AddBox(ui, Win, UiCard, 20, 286, 800, 198);
                AddBox(ui, Win, UiGoldBar, 20, 286, 3, 198);

                string ticketLine = Msg(player, "Tickets", activeTickets, settings.MaxTickets)
                    + (queuedTickets > 0 ? $"  (+{queuedTickets})" : string.Empty);
                AddText(ui, Win, ticketLine, 14, 36, 296, 560, 26, TextAnchor.MiddleLeft, UiGoldText);
                AddText(ui, Win, Msg(player, "DrawPool"), 11, 610, 296, 196, 26, TextAnchor.MiddleRight, UiMuted);

                // 4-column x 2-row item icon tiles
                for (int i = 0; i < settings.DrawPool.Count && i < 8; i++)
                {
                    RewardDef r = settings.DrawPool[i];
                    int row = i / 4;
                    int col = i % 4;
                    int tx = 36 + col * 195;
                    int ty = 330 + row * 74;

                    AddBox(ui, Win, UiWell, tx, ty, 185, 66);
                    AddBox(ui, Win, UiSlot, tx + 8, ty + 9, 48, 48);
                    AddItemIcon(ui, Win, ResolveIconItemId(r.Shortname), tx + 11, ty + 12, 42, 42);

                    AddText(ui, Win, LocalizedRewardName(player, r), ru ? 11 : 12, tx + 64, ty + 8, 114, 20, TextAnchor.MiddleLeft, UiTitle);
                    AddText(ui, Win, $"×{r.Amount}", 12, tx + 64, ty + 28, 114, 18, TextAnchor.MiddleLeft, UiGoldText);
                    AddText(ui, Win, $"{r.Weight / 10f:0.#}%", 10, tx + 64, ty + 45, 114, 16, TextAnchor.MiddleLeft, UiMuted);
                }
            }
            else if (session.View == "cycle")
            {
                // 8-Day Sign-in Cycle Grid (y=102, h=382)
                AddBox(ui, Win, UiCard, 20, 102, 800, 62);
                AddBox(ui, Win, UiGoldBar, 20, 102, 3, 62);
                AddText(ui, Win, Msg(player, "CycleStage", rec.CycleNumber, rec.CycleProgress) + "   ·   " + Msg(player, "CycleLegacy"),
                    14, 36, 108, 768, 24, TextAnchor.MiddleLeft, UiGoldText);
                var baseParts = new List<string>();
                foreach (RewardDef b in settings.CycleBase) baseParts.Add($"{LocalizedRewardName(player, b)} ×{b.Amount}");
                AddText(ui, Win, Msg(player, "CycleBase", string.Join(" · ", baseParts)), 11, 36, 134, 768, 22, TextAnchor.MiddleLeft, UiText);

                for (int d = 0; d < 8 && d < settings.CycleDays.Count; d++)
                {
                    CycleDayDef def = settings.CycleDays[d];
                    int row = d / 4;
                    int col = d % 4;
                    int dx = 20 + col * 203;
                    int dy = 176 + row * 156;
                    bool done = d < rec.CycleProgress;
                    bool isNext = !rec.Signed && d == rec.CycleProgress;

                    AddBox(ui, Win, done ? UiWell : UiCard, dx, dy, 191, 144);
                    AddBox(ui, Win, done ? UiGreenBar : (isNext ? UiGoldBar : UiLine), dx, dy, 191, 3);

                    AddText(ui, Win, Msg(player, "CycleDay", d + 1), 13, dx + 12, dy + 10, 90, 22, TextAnchor.MiddleLeft,
                        done ? UiGreenText : (isNext ? UiGoldText : UiTitle));

                    if (done)
                    {
                        AddBox(ui, Win, UiGreen, dx + 122, dy + 12, 58, 18);
                        AddText(ui, Win, Msg(player, "CycleSigned"), 10, dx + 122, dy + 12, 58, 18, TextAnchor.MiddleCenter, UiGreenText);
                    }

                    // Icon for primary reward of the day
                    string iconShort = def.Extra.Count > 0 && !string.IsNullOrEmpty(def.Extra[0].Shortname)
                        ? def.Extra[0].Shortname : CoinIconShortname;
                    AddBox(ui, Win, UiSlot, dx + 12, dy + 40, 44, 44);
                    AddItemIcon(ui, Win, ResolveIconItemId(iconShort), dx + 15, dy + 43, 38, 38);

                    var items = new List<string>();
                    if (def.CatCoins > 0) items.Add(Msg(player, "EventCoins") + $" ×{def.CatCoins}");
                    foreach (RewardDef ex in def.Extra) items.Add($"{LocalizedRewardName(player, ex)} ×{ex.Amount}");
                    AddText(ui, Win, string.Join("\n", items), 11, dx + 64, dy + 40, 118, 94, TextAnchor.UpperLeft, done ? UiMuted : UiText);
                }
            }
            else if (session.View == "claims")
            {
                AddBox(ui, Win, UiCard, 20, 102, 800, 382);
                AddBox(ui, Win, UiBlue, 20, 102, 3, 382);
                AddText(ui, Win, Msg(player, "PendingTitle"), 14, 36, 112, 500, 24, TextAnchor.MiddleLeft, UiGoldText);

                var open = new List<ClaimRecord>();
                for (int i = data.Claims.Count - 1; i >= 0 && open.Count < 8; i--)
                {
                    ClaimRecord c = data.Claims[i];
                    if (c.PlayerId == player.userID && (c.State == "pending" || c.State == "delivering")) open.Add(c);
                }

                if (open.Count == 0)
                {
                    AddText(ui, Win, Msg(player, "NothingToCollect"), 14, 36, 250, 768, 40, TextAnchor.MiddleCenter, UiMuted);
                }
                else
                {
                    for (int i = 0; i < open.Count; i++)
                    {
                        ClaimRecord c = open[i];
                        int cy = 146 + i * 38;
                        bool isPending = c.State == "pending";
                        AddBox(ui, Win, i % 2 == 0 ? UiRowA : UiRowB, 36, cy, 768, 34);
                        AddItemIcon(ui, Win, ResolveIconItemId(c.Shortname), 44, cy + 3, 28, 28);
                        AddText(ui, Win, $"{LocalizedRewardName(player, c)}  ×{c.Amount}", 13, 82, cy, 520, 34, TextAnchor.MiddleLeft, UiTitle);

                        AddBox(ui, Win, isPending ? UiBlue : UiGold, 684, cy + 7, 108, 20);
                        AddText(ui, Win, isPending ? Msg(player, "Pending") : Msg(player, "Review"), 11, 684, cy + 7, 108, 20,
                            TextAnchor.MiddleCenter, isPending ? UiBlueText : UiGoldText);
                    }
                    if (open.Count == 8)
                    {
                        AddText(ui, Win, Msg(player, "LatestEight"), 11, 36, 456, 768, 20, TextAnchor.MiddleLeft, UiMuted);
                    }
                }
            }

            // Action Bar (y=496, h=42)
            if (session.View == "cycle")
            {
                bool canSign = !rec.Signed && rec.Seconds >= settings.SignInMinutes * 60;
                AddBtn(ui, Win, Msg(player, "SignButton"), "dailyrewards.action sign",
                    20, 496, 260, 40, canSign ? UiGreen : UiBtnMuted, canSign ? UiGreenText : UiMuted, 13);
            }
            else
            {
                AddBtn(ui, Win, Msg(player, "DrawButton"), "dailyrewards.action draw",
                    20, 496, 260, 40, activeTickets > 0 ? UiGold : UiBtnMuted, activeTickets > 0 ? UiGoldText : UiMuted, 13);
            }

            AddBtn(ui, Win, Msg(player, "CollectButton") + (pendingCount > 0 ? $" ({pendingCount})" : string.Empty),
                "dailyrewards.action collect", 292, 496, 420, 40,
                pendingCount > 0 ? UiBlue : UiBtnMuted, pendingCount > 0 ? UiBlueText : UiMuted, 13);

            AddBtn(ui, Win, Msg(player, "Refresh"), "dailyrewards.action refresh", 724, 496, 96, 40, UiBtn, UiText, 12);

            // Footer strip (y=546, h=34)
            AddBox(ui, Win, UiWell, 0, 546, 840, 34);
            AddBox(ui, Win, UiLine, 0, 545, 840, 1);
            string footerText = !string.IsNullOrEmpty(session.Notice)
                ? session.Notice
                : Msg(player, "Claims", pendingCount, reviewCount);
            AddText(ui, Win, footerText, 11, 22, 551, 796, 24, TextAnchor.MiddleLeft,
                !string.IsNullOrEmpty(session.Notice) ? UiNotice : UiMuted);

            // Draw result modal overlay
            if (!string.IsNullOrEmpty(session.DrawResultText))
            {
                string dimmer = MainPanel + ".Dim";
                ui.Add(new CuiPanel
                {
                    Image = { Color = "0.04 0.04 0.04 0.78" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
                }, Win, dimmer);

                string modal = MainPanel + ".Modal";
                AddBox(ui, dimmer, UiBg, 190, 175, 460, 220, modal);
                AddBox(ui, modal, UiGoldBar, 0, 0, 460, 3);
                AddBox(ui, modal, UiLine, 0, 219, 460, 1);
                AddText(ui, modal, Msg(player, "ResultTitle"), 17, 24, 22, 412, 32, TextAnchor.MiddleCenter, UiGoldText);
                AddText(ui, modal, session.DrawResultText, 16, 24, 68, 412, 74, TextAnchor.MiddleCenter, UiTitle);
                AddBtn(ui, modal, Msg(player, "Acknowledge"), "dailyrewards.action ack", 130, 158, 200, 40, UiGreen, UiGreenText, 14);
            }

            CuiHelper.AddUi(player, ui);
        }

        private void RenderEventPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || !eventSessions.TryGetValue(player.userID, out EventUiSession session)) return;

            DateTime now = DateTime.UtcNow;
            List<EventGiftDef> visible = GetVisibleEvents(player.userID, now);
            string language = PlayerLanguage(player);
            string cmdPrefix = $"dailyrewards.event {session.Token} ";

            CuiHelper.DestroyUi(player, EventPanel);
            var ui = new CuiElementContainer();

            // Full-screen frosted blur backdrop (click outside to close)
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, MainOverlay, EventPanel);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = cmdPrefix + "close" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, EventPanel);

            // Centered 800x540 Gruvbox Window with 1px sharp frame
            const string Frame = EventPanel + ".Frame";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-401 -271", OffsetMax = "401 271" }
            }, EventPanel, Frame);

            const string Win = EventPanel + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, Frame, Win);

            EventGiftDef selected = !string.IsNullOrEmpty(session.SelectedId) ? visible.Find(g => g.Id == session.SelectedId) : null;
            string topAccent = selected != null && !string.IsNullOrEmpty(selected.Theme?.Accent) ? selected.Theme.Accent : UiGoldBar;

            // Header bar (54px)
            AddBox(ui, Win, UiHeader, 0, 0, 800, 54);
            AddBox(ui, Win, topAccent, 0, 0, 800, 2);
            AddBox(ui, Win, UiLine, 0, 54, 800, 1);
            AddBtn(ui, Win, "×", cmdPrefix + "close", 750, 13, 32, 28, UiRedSoft, UiRedText, 16);

            if (selected == null)
            {
                AddText(ui, Win, Msg(player, "EventTitle"), 18, 22, 10, 680, 34, TextAnchor.MiddleLeft, UiTitle);

                int pages = Math.Max(1, (visible.Count + 3) / 4);
                session.Page = Mathf.Clamp(session.Page, 0, pages - 1);
                int start = session.Page * 4;

                if (visible.Count == 0)
                {
                    AddText(ui, Win, Msg(player, "EventEmpty"), 15, 24, 220, 752, 40, TextAnchor.MiddleCenter, UiMuted);
                }
                else
                {
                    for (int row = 0; row < 4 && start + row < visible.Count; row++)
                    {
                        int idx = start + row;
                        EventGiftDef g = visible[idx];
                        EventCopyLocale copy = GiftCopy(g.Copy, language);
                        int cy = 72 + row * 98;
                        string accent = string.IsNullOrEmpty(g.Theme?.Accent) ? UiGoldBar : g.Theme.Accent;
                        bool claimed = HasClaimedEvent(g, player.userID);
                        bool open = IsEventOpen(g, now);

                        string card = EventPanel + ".Card." + row;
                        AddBox(ui, Win, UiCard, 24, cy, 752, 86, card);
                        AddBox(ui, card, accent, 0, 0, 4, 86);

                        AddText(ui, card, copy?.Title ?? Msg(player, "EventTitle"), 16, 20, 12, 620, 26, TextAnchor.MiddleLeft, UiGoldText);
                        AddText(ui, card, copy?.Summary ?? string.Empty, 12, 20, 42, 620, 34, TextAnchor.UpperLeft, UiText);

                        string tagBg = claimed ? UiBtnMuted : (open ? UiGreen : UiBlue);
                        string tagFg = claimed ? UiMuted : (open ? UiGreenText : UiBlueText);
                        string tagText = claimed ? Msg(player, "EventClaimedTag") : (open ? Msg(player, "EventReadyTag") : Msg(player, "EventSoonTag"));
                        AddBox(ui, card, tagBg, 650, 29, 86, 28);
                        AddText(ui, card, tagText, 12, 650, 29, 86, 28, TextAnchor.MiddleCenter, tagFg);

                        // Transparent click overlay over the whole card
                        ui.Add(new CuiButton
                        {
                            Button = { Color = "0 0 0 0", Command = cmdPrefix + "select" + idx },
                            RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                            Text = { Text = string.Empty }
                        }, card);
                    }
                }

                // Pager bar
                AddBox(ui, Win, UiWell, 0, 488, 800, 52);
                AddBox(ui, Win, UiLine, 0, 487, 800, 1);
                AddBtn(ui, Win, Msg(player, "Prev"), cmdPrefix + "prev", 24, 498, 120, 32, UiBtn, UiText, 12);
                AddText(ui, Win, $"{session.Page + 1} / {pages}", 13, 160, 498, 480, 32, TextAnchor.MiddleCenter, UiMuted);
                AddBtn(ui, Win, Msg(player, "Next"), cmdPrefix + "next", 656, 498, 120, 32, UiBtn, UiText, 12);
            }
            else
            {
                EventCopyLocale copy = GiftCopy(selected.Copy, language);

                AddBtn(ui, Win, Msg(player, "EventBack"), cmdPrefix + "back", 18, 13, 108, 28, UiBtn, UiText, 12);
                AddText(ui, Win, copy?.Title ?? Msg(player, "EventTitle"), 17, 140, 10, 580, 34, TextAnchor.MiddleLeft, UiGoldText);

                // Letter / story body card
                AddBox(ui, Win, UiCard, 24, 70, 752, 246);
                AddBox(ui, Win, topAccent, 24, 70, 3, 246);
                AddText(ui, Win, copy?.Body ?? string.Empty, 13, 44, 86, 712, 214, TextAnchor.UpperLeft, UiText);

                // Rewards bundle card with real Rust item icons
                AddBox(ui, Win, UiWell, 24, 328, 752, 98);
                AddText(ui, Win, Msg(player, "EventContents"), 11, 38, 336, 200, 18, TextAnchor.MiddleLeft, UiMuted);

                var rewardTiles = new List<KeyValuePair<int, string>>();
                if (selected.Rewards != null)
                {
                    if (selected.Rewards.CatCoins > 0)
                        rewardTiles.Add(new KeyValuePair<int, string>(ResolveIconItemId(CoinIconShortname), Msg(player, "EventCoins") + $" ×{selected.Rewards.CatCoins}"));
                    if (selected.Rewards.Items != null)
                    {
                        foreach (RewardDef item in selected.Rewards.Items)
                            rewardTiles.Add(new KeyValuePair<int, string>(ResolveIconItemId(item.Shortname), $"{LocalizedRewardName(player, item)} ×{item.Amount}"));
                    }
                    if (selected.Rewards.DrawGrants != null)
                    {
                        foreach (EventDrawGrantDef dg in selected.Rewards.DrawGrants)
                        {
                            if (dg.Count > 0)
                                rewardTiles.Add(new KeyValuePair<int, string>(ResolveIconItemId("paper"), Msg(player, "EventTickets") + $" ×{dg.Count}"));
                        }
                    }
                }

                // A gift can contain coins, three items and tickets. Keep all five visible.
                int tileCount = Math.Min(5, rewardTiles.Count);
                int step = tileCount == 5 ? 146 : 184;
                int tileFont = tileCount == 5 ? (language == "ru" ? 10 : 11) : 12;
                for (int i = 0; i < tileCount; i++)
                {
                    int tx = 38 + i * step;
                    AddBox(ui, Win, UiCard, tx, 360, step - 10, 54);
                    AddBox(ui, Win, UiSlot, tx + 6, 366, 42, 42);
                    AddItemIcon(ui, Win, rewardTiles[i].Key, tx + 9, 369, 36, 36);
                    AddText(ui, Win, rewardTiles[i].Value, tileFont, tx + 51, 362, step - 64, 50, TextAnchor.MiddleLeft, UiGoldText);
                }

                // Action buttons row
                bool canClaim = IsEventOpen(selected, now) && !HasClaimedEvent(selected, player.userID);
                bool claimed = HasClaimedEvent(selected, player.userID);
                bool once = string.Equals(selected.ClaimPolicy?.Mode, "once", StringComparison.OrdinalIgnoreCase);
                string claimLabel = claimed
                    ? Msg(player, once ? "EventClaimedTag" : "EventClaimedWipe")
                    : (!string.IsNullOrEmpty(copy?.Claim) ? copy.Claim : Msg(player, "EventClaimBtn"));
                AddBtn(ui, Win, claimLabel, cmdPrefix + "claim", 24, 442, 364, 44,
                    canClaim ? UiGreen : UiBtnMuted, canClaim ? UiGreenText : UiMuted, 14);
                AddBtn(ui, Win, Msg(player, "EventCollectBtn"), cmdPrefix + "collect", 400, 442, 182, 44, UiBlue, UiBlueText, 12);
                AddBtn(ui, Win, Msg(player, "EventDailyBtn"), cmdPrefix + "daily", 594, 442, 182, 44, UiBtn, UiText, 12);

                // Footer strip
                AddBox(ui, Win, UiWell, 0, 504, 800, 36);
                AddBox(ui, Win, UiLine, 0, 503, 800, 1);
                AddText(ui, Win, !string.IsNullOrEmpty(session.Notice) ? session.Notice : Msg(player, "EventCloseHint"),
                    11, 24, 510, 752, 24, TextAnchor.MiddleLeft, !string.IsNullOrEmpty(session.Notice) ? UiNotice : UiMuted);
            }

            CuiHelper.AddUi(player, ui);
        }

        private static string AddBox(CuiElementContainer ui, string parent, string color, int x, int y, int w, int h, string name = null)
        {
            return ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent, name);
        }

        private static void AddText(CuiElementContainer ui, string parent, string text, int size, int x, int y, int w, int h, TextAnchor align, string color)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = align, Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private static void AddBtn(CuiElementContainer ui, string parent, string text, string command, int x, int y, int w, int h, string bgColor, string textColor, int size)
        {
            ui.Add(new CuiButton
            {
                Button = { Color = bgColor, Command = command },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" },
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter, Color = textColor }
            }, parent);
        }

        private static void AddItemIcon(CuiElementContainer ui, string parent, int itemId, int x, int y, int w, int h)
        {
            if (itemId == 0) return;
            ui.Add(new CuiElement
            {
                Name = CuiHelper.GetGuid(),
                Parent = parent,
                Components =
                {
                    new CuiImageComponent { ItemId = itemId, SkinId = 0 },
                    new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
                }
            });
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

        private static EventCopyLocale GiftCopy(EventCopyDef copy, string language)
        {
            if (copy == null) return null;
            if (language == "zh" || language == "zh-CN") return copy.Zh ?? copy.En;
            if (language != "ru" || copy.Ru == null) return copy.En;
            // Older and partially translated gifts keep their English text per field.
            return new EventCopyLocale
            {
                Title = string.IsNullOrWhiteSpace(copy.Ru.Title) ? copy.En?.Title : copy.Ru.Title,
                Summary = string.IsNullOrWhiteSpace(copy.Ru.Summary) ? copy.En?.Summary : copy.Ru.Summary,
                Body = string.IsNullOrWhiteSpace(copy.Ru.Body) ? copy.En?.Body : copy.Ru.Body,
                Claim = string.IsNullOrWhiteSpace(copy.Ru.Claim) ? copy.En?.Claim : copy.Ru.Claim
            };
        }

        private string ResolveNativeItemName(BasePlayer player, string shortname, string heliTier)
        {
            if (string.IsNullOrEmpty(shortname) || !string.IsNullOrEmpty(heliTier))
                return null;

            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null) return null;

            string code = PlayerLanguage(player);
            string rustLang = code == "zh" || code == "zh-CN" ? "zh-CN" : (code == "ru" ? "ru" : Translate.ValidateServerLanguage(code));
            string token = def.displayName?.token;
            if (!string.IsNullOrEmpty(token))
            {
                string translated = Translate.GetServerTranslation(token, rustLang);
                if (!string.IsNullOrEmpty(translated)) return translated;
            }
            return !string.IsNullOrEmpty(def.displayName?.english) ? def.displayName.english : null;
        }

        private string LocalizedRewardName(BasePlayer player, RewardDef r) =>
            ResolveNativeItemName(player, r?.Shortname, r?.HeliTier) ?? RewardName(PlayerLanguage(player), r.NameZh, r.NameEn, r.NameRu);

        private string LocalizedRewardName(BasePlayer player, ClaimRecord c) =>
            ResolveNativeItemName(player, c?.Shortname, c?.HeliTier) ?? RewardName(PlayerLanguage(player), c.NameZh, c.NameEn, c.NameRu);

        private static string RewardName(string language, string zh, string en, string ru)
        {
            if (language == "zh" || language == "zh-CN") return string.IsNullOrEmpty(zh) ? en : zh;
            if (language == "ru" && !string.IsNullOrWhiteSpace(ru)) return ru;
            return string.IsNullOrEmpty(en) ? zh : en;
        }

        private double GetEconomicsBalance(string userId)
        {
            object res = Economics?.Call("Balance", userId);
            return res != null ? Convert.ToDouble(res, CultureInfo.InvariantCulture) : 0.0;
        }

        private void RefreshEconomicsBalanceLimit()
        {
            cachedEconomicsBalanceLimit = ReadEconomicsBalanceLimit();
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
