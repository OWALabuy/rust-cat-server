using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Wipe Titles", "OWALabuy", "1.0.0")]
    [Description("Per-wipe PVE statistics, localized champion titles and a personal panel.")]
    public class WipeTitles : RustPlugin
    {
        [PluginReference] private Plugin BetterChat;

        private const string Panel = "WipeTitles.Panel";
        private const string ExcludePermission = "wipetitles.exclude";
        private const string GatherPatchId = "local.WipeTitles.gather";
        private const long MaxScore = 9000000000000000L;

        private static readonly string[] Ids =
        {
            "boar", "bear", "wolf", "scientist", "barrel",
            "wood", "stones", "metal", "sulfur", "hemp", "berry", "pumpkin"
        };

        private static readonly HashSet<string> ValidIds = new HashSet<string>(Ids, StringComparer.Ordinal);
        private static readonly HashSet<string> ValidKillMetrics = new HashSet<string>(StringComparer.Ordinal)
        {
            "boar", "bear", "wolf", "scientist", "barrel"
        };
        private static readonly string[] Tabs = { "stats", "titles", "ranking", "playtime", "history" };
        private static readonly HashSet<string> ValidTabs = new HashSet<string>(Tabs, StringComparer.Ordinal);
        private const int PlaytimePageSize = 10;

        private static readonly Regex HexColorRegex = new Regex("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);
        private static readonly Regex ChatFormatRegex = new Regex(@"\[(?:\#[0-9A-Fa-f]{6}|\+\d+|/\+|/\#)\]|<[^>]*>", RegexOptions.Compiled);
        private static readonly Regex PlainNameRegex = new Regex(@"<[^>]*>|\[[^\]]*\]|[\p{Cc}\p{Cf}]", RegexOptions.Compiled);

        private static WipeTitles instance;

        #region Models

        private sealed class Settings
        {
            public bool Enabled = true;
            public bool ExcludeAdmins = true;
            public bool ShowAdminsInPlaytime = true;
            public int SaveSeconds = 60;
            public int HistoryLimit = 12;
            public string TitleColor = "#E5BD68";

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> OrdinaryLabels = new List<string> { "[玩家]", "[Player]" };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, long> Minimums = new Dictionary<string, long>
            {
                ["boar"] = 10, ["bear"] = 10, ["wolf"] = 10, ["scientist"] = 25, ["barrel"] = 50,
                ["wood"] = 10000, ["stones"] = 10000, ["metal"] = 5000, ["sulfur"] = 5000,
                ["hemp"] = 1000, ["berry"] = 500, ["pumpkin"] = 100
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, string> KillPrefabs = new Dictionary<string, string>
            {
                ["boar"] = "boar",
                ["bear"] = "bear",
                ["polarbear"] = "bear",
                ["wolf"] = "wolf",
                ["wolf2"] = "wolf",
                ["scientistnpc_roam"] = "scientist",
                ["scientistnpc_roamtethered"] = "scientist",
                ["scientistnpc_cargo"] = "scientist",
                ["scientistnpc_cargo_turret_any"] = "scientist",
                ["scientistnpc_cargo_turret_lr300"] = "scientist",
                ["scientistnpc_ch47_gunner"] = "scientist",
                ["scientistnpc_full_any"] = "scientist",
                ["scientistnpc_full_lr300"] = "scientist",
                ["scientistnpc_full_mp5"] = "scientist",
                ["scientistnpc_full_pistol"] = "scientist",
                ["scientistnpc_full_shotgun"] = "scientist",
                ["scientistnpc_heavy"] = "scientist",
                ["scientistnpc_oilrig"] = "scientist",
                ["scientistnpc_patrol"] = "scientist",
                ["loot-barrel-1"] = "barrel",
                ["loot-barrel-2"] = "barrel",
                ["loot_barrel_1"] = "barrel",
                ["loot_barrel_2"] = "barrel",
                ["oil_barrel"] = "barrel"
            };
        }

        private sealed class Score
        {
            public long Value;
            public long Order;
        }

        private sealed class PlayerData
        {
            public string Name = string.Empty;
            public string Language = string.Empty;
            public string Wearing = string.Empty;
            public long WipePlaytimeSeconds;
            public long TotalPlaytimeSeconds;
            public long LastSeenUtc;
            public bool IsAdmin;
            public Dictionary<string, Score> Scores = new Dictionary<string, Score>();
        }

        private sealed class Champion
        {
            public ulong PlayerId;
            public string Name = string.Empty;
            public long Value;
        }

        private sealed class Archive
        {
            public string Wipe = string.Empty;
            public string EndedUtc = string.Empty;
            public Dictionary<string, Champion> Champions = new Dictionary<string, Champion>();
        }

        private sealed class SavedData
        {
            public int Version = 1;
            public string Wipe = string.Empty;
            public long Sequence;
            public Dictionary<ulong, PlayerData> Players = new Dictionary<ulong, PlayerData>();
            public List<Archive> History = new List<Archive>();
            public HashSet<ulong> ExcludedEntities = new HashSet<ulong>();
        }

        private readonly struct RankingRow
        {
            public readonly ulong Player;
            public readonly long Value;
            public readonly long Order;

            public RankingRow(ulong player, long value, long order)
            {
                Player = player;
                Value = value;
                Order = order;
            }
        }

        private sealed class View
        {
            public string Tab = "stats";
            public string Metric = "boar";
            public string PlaytimeScope = "wipe";
            public int PlaytimePage;
            public int History;
        }

        private readonly struct PlaytimeEntry
        {
            public readonly ulong UserId;
            public readonly string Name;
            public readonly long Seconds;
            public readonly long SecondarySeconds;
            public readonly bool Online;
            public readonly bool IsAdmin;
            public readonly long SessionSeconds;
            public readonly long LastSeenUtc;

            public PlaytimeEntry(ulong userId, string name, long seconds, long secondarySeconds,
                bool online, bool isAdmin, long sessionSeconds, long lastSeenUtc)
            {
                UserId = userId;
                Name = name;
                Seconds = seconds;
                SecondarySeconds = secondarySeconds;
                Online = online;
                IsAdmin = isAdmin;
                SessionSeconds = sessionSeconds;
                LastSeenUtc = lastSeenUtc;
            }
        }

        private static readonly IComparer<RankingRow> RankingOrder = Comparer<RankingRow>.Create((a, b) =>
        {
            int cmp = b.Value.CompareTo(a.Value);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.Order.CompareTo(b.Order);
            return cmp != 0 ? cmp : a.Player.CompareTo(b.Player);
        });

        #endregion

        private Settings settings;
        private HashSet<string> ordinaryLabels = new HashSet<string>(StringComparer.Ordinal);
        private SavedData data;
        private bool dataDirty;
        private bool ready;
        private string dataPath;

        private readonly Dictionary<string, SortedSet<RankingRow>> rankings =
            new Dictionary<string, SortedSet<RankingRow>>(StringComparer.Ordinal);
        private readonly Dictionary<string, ulong> leaders =
            new Dictionary<string, ulong>(StringComparer.Ordinal);
        private readonly HashSet<ulong> countedDeaths = new HashSet<ulong>();
        private readonly Dictionary<ulong, View> views = new Dictionary<ulong, View>();
        private readonly Dictionary<ulong, float> nextRequest = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, DateTime> sessionStartUtc = new Dictionary<ulong, DateTime>();
        private readonly Dictionary<ulong, DateTime> lastPlaytimeFlushUtc = new Dictionary<ulong, DateTime>();

        private Harmony gatherPatch;
        private Timer saveTimer;

        #region Config & Lang

        protected override void LoadDefaultConfig()
        {
            settings = new Settings();
            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>();
                if (settings == null ||
                    settings.SaveSeconds < 10 || settings.SaveSeconds > 600 ||
                    settings.HistoryLimit < 1 || settings.HistoryLimit > 100 ||
                    settings.Minimums == null || settings.Minimums.Count != Ids.Length ||
                    settings.TitleColor == null || !HexColorRegex.IsMatch(settings.TitleColor) ||
                    settings.OrdinaryLabels == null || settings.KillPrefabs == null)
                {
                    throw new InvalidDataException("Invalid settings.");
                }

                for (int i = 0; i < Ids.Length; i++)
                {
                    long min;
                    if (!settings.Minimums.TryGetValue(Ids[i], out min) || min < 1 || min > MaxScore)
                    {
                        throw new InvalidDataException("Invalid minimum for " + Ids[i]);
                    }
                }

                ordinaryLabels = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < settings.OrdinaryLabels.Count; i++)
                {
                    string label = settings.OrdinaryLabels[i];
                    if (string.IsNullOrEmpty(label))
                    {
                        throw new InvalidDataException("Empty ordinary label.");
                    }
                    ordinaryLabels.Add(label);
                }

                foreach (var pair in settings.KillPrefabs)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key) || !ValidKillMetrics.Contains(pair.Value))
                    {
                        throw new InvalidDataException("Invalid kill prefab mapping: " + pair.Key);
                    }
                }
            }
            catch (Exception ex)
            {
                settings = new Settings { Enabled = false };
                ordinaryLabels = new HashSet<string>(StringComparer.Ordinal);
                PrintError("WipeTitles config rejected; disabled without overwriting it: " + ex.Message);
            }
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Heading"] = "Ministry of Truth · Titles & Attendance",
                ["stats"] = "My Stats",
                ["titles"] = "My Titles",
                ["ranking"] = "Leaderboard",
                ["playtime"] = "Attendance",
                ["history"] = "Hall of Fame",
                ["Close"] = "Close",
                ["Refresh"] = "Refresh",
                ["Unavailable"] = "Stats service unavailable.",
                ["NoHistory"] = "No archived wipes yet.",
                ["Rules"] = "Reach the threshold in 1st place to earn a Facility title; ties go to first achieved.",
                ["PlaytimeRules"] = "Live attendance tracked in real time; Wipe resets on wipe, All-Time stays on file (display only, no title).",
                ["Excluded"] = "This account is excluded from wipe rankings.",
                ["ScopeWipe"] = "This Wipe",
                ["ScopeTotal"] = "All-Time",
                ["PlaytimeSummary"] = "Online <color=#e0f5bd>{0}</color>  ·  Players <color=#f2d68f>{1}</color>  ·  Total <color=#f2d68f>{2}</color>",
                ["ColPlayer"] = "Player",
                ["ColStatus"] = "Status",
                ["ColPlaytime"] = "Playtime",
                ["ColActivity"] = "Activity",
                ["StatusOnline"] = "Online",
                ["StatusOffline"] = "Offline",
                ["SessionTime"] = "Session {0}",
                ["AgoJustNow"] = "Just now",
                ["AgoMinutes"] = "{0}m ago",
                ["AgoHours"] = "{0}h ago",
                ["AgoDays"] = "{0}d ago",
                ["NoPlaytime"] = "No playtime recorded yet.",
                ["MyPlaytimeWipe"] = "My wipe time: {0}   Rank: {1}",
                ["MyPlaytimeTotal"] = "My all-time: {0}   Rank: {1}",
                ["OtherScopeTotal"] = "All-Time: {0}",
                ["OtherScopeWipe"] = "This Wipe: {0}",
                ["PagePrev"] = "Prev",
                ["PageNext"] = "Next",
                ["Score"] = "Count",
                ["Rank"] = "Rank",
                ["Leader"] = "Leader",
                ["Gap"] = "Gap",
                ["NoLeader"] = "Open",
                ["GapThreshold"] = "{0} to qualify",
                ["GapLeader"] = "{0} to take #1",
                ["Leading"] = "Holding #1",
                ["Wear"] = "Equip",
                ["Wearing"] = "Equipped",
                ["Locked"] = "Locked",
                ["Hide"] = "Unequip",
                ["Rejected"] = "You no longer hold that title. List refreshed.",
                ["Gained"] = "<color=#7EC8E3>[Ministry of Truth]</color> You have been awarded the title [{0}]! Run /stats to equip your badge.",
                ["Lost"] = "<color=#7EC8E3>[Ministry of Truth]</color> Record revision: your [{0}] title has been reassigned to a more diligent resident.",
                ["Wipe"] = "Wipe started (UTC): {0}",
                ["Minimum"] = "Threshold: {0}",
                ["MyRank"] = "Your count: {0}   Rank: {1}",
                ["HistoryPage"] = "Archive {0}/{1} · last {2} wipes",
                ["Prev"] = "Prev",
                ["Next"] = "Next",
                ["Ended"] = "Ended (UTC): {0}",
                ["Title.boar"] = "Boar Pacifier",
                ["Title.bear"] = "Bear Envoy",
                ["Title.wolf"] = "Wolf Inspector",
                ["Title.scientist"] = "Chief Heart Harvester",
                ["Title.barrel"] = "Model Barrel Smasher",
                ["Title.wood"] = "Model Forester",
                ["Title.stones"] = "Concrete Pioneer",
                ["Title.metal"] = "Smelting Vanguard",
                ["Title.sulfur"] = "Ordnance Purveyor",
                ["Title.hemp"] = "Fiber Commissioner",
                ["Title.berry"] = "Berry Quartermaster",
                ["Title.pumpkin"] = "Model Pumpkin Grower",
                ["Unit.boar"] = "boars",
                ["Unit.bear"] = "bears",
                ["Unit.wolf"] = "wolves",
                ["Unit.scientist"] = "scientists",
                ["Unit.barrel"] = "barrels",
                ["Unit.wood"] = "wood",
                ["Unit.stones"] = "stones",
                ["Unit.metal"] = "metal ore",
                ["Unit.sulfur"] = "sulfur ore",
                ["Unit.hemp"] = "cloth",
                ["Unit.berry"] = "berries",
                ["Unit.pumpkin"] = "pumpkins",
                ["Scope.boar"] = "Wild boar kills",
                ["Scope.bear"] = "Bear & polar bear kills",
                ["Scope.wolf"] = "Wild wolf kills",
                ["Scope.scientist"] = "Hostile scientist kills",
                ["Scope.barrel"] = "Road & sea barrels smashed",
                ["Scope.wood"] = "Manual wood & pickups",
                ["Scope.stones"] = "Manual stone & pickups",
                ["Scope.metal"] = "Manual metal ore & pickups",
                ["Scope.sulfur"] = "Manual sulfur ore & pickups",
                ["Scope.hemp"] = "Farmed hemp cloth",
                ["Scope.berry"] = "Farmed berries (all colors)",
                ["Scope.pumpkin"] = "Farmed pumpkins"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Heading"] = "真理部 · 园区编制与考勤",
                ["stats"] = "我的统计",
                ["titles"] = "我的称号",
                ["ranking"] = "本档排行",
                ["playtime"] = "考勤打卡",
                ["history"] = "历届名录",
                ["Close"] = "关闭",
                ["Refresh"] = "刷新",
                ["Unavailable"] = "统计服务暂不可用。",
                ["NoHistory"] = "暂无历届记录。",
                ["Rules"] = "达到门槛且排名第一自动获授编制胸牌，同分先到先得。",
                ["PlaytimeRules"] = "真实在线考勤实时累计；本档清档归零，总榜永久留档（纯荣誉展示，不设胸牌）。",
                ["Excluded"] = "当前身份不参与本档排榜。",
                ["ScopeWipe"] = "本档",
                ["ScopeTotal"] = "总榜",
                ["PlaytimeSummary"] = "当前在线 <color=#e0f5bd>{0}</color> 人  ·  上榜 <color=#f2d68f>{1}</color> 人  ·  累计 <color=#f2d68f>{2}</color>",
                ["ColPlayer"] = "玩家",
                ["ColStatus"] = "状态",
                ["ColPlaytime"] = "在线时长",
                ["ColActivity"] = "最近动态",
                ["StatusOnline"] = "在线",
                ["StatusOffline"] = "离线",
                ["SessionTime"] = "本次 {0}",
                ["AgoJustNow"] = "刚刚",
                ["AgoMinutes"] = "{0}分钟前",
                ["AgoHours"] = "{0}小时前",
                ["AgoDays"] = "{0}天前",
                ["NoPlaytime"] = "暂无在线时长记录。",
                ["MyPlaytimeWipe"] = "我的本档：{0}   排名：{1}",
                ["MyPlaytimeTotal"] = "我的总计：{0}   排名：{1}",
                ["OtherScopeTotal"] = "历史总计：{0}",
                ["OtherScopeWipe"] = "本档时长：{0}",
                ["PagePrev"] = "上一页",
                ["PageNext"] = "下一页",
                ["Score"] = "数量",
                ["Rank"] = "排名",
                ["Leader"] = "榜首",
                ["Gap"] = "差距",
                ["NoLeader"] = "虚位以待",
                ["GapThreshold"] = "距门槛 {0}",
                ["GapLeader"] = "超越需 {0}",
                ["Leading"] = "当前榜首",
                ["Wear"] = "佩戴",
                ["Wearing"] = "佩戴中",
                ["Locked"] = "争夺中",
                ["Hide"] = "卸下称号",
                ["Rejected"] = "称号已被别人抢走，列表已刷新。",
                ["Gained"] = "<color=#7EC8E3>[真理部]</color> 恭喜获授本档编制 [{0}]！输入 /stats 佩戴胸牌。",
                ["Lost"] = "<color=#7EC8E3>[真理部]</color> 档案更正：你的 [{0}] 编制已划转给更努力的居民。",
                ["Wipe"] = "本档开始（UTC）：{0}",
                ["Minimum"] = "上榜门槛：{0}",
                ["MyRank"] = "我的数量：{0}   排名：{1}",
                ["HistoryPage"] = "归档 {0}/{1} · 保留近 {2} 档",
                ["Prev"] = "上一档",
                ["Next"] = "下一档",
                ["Ended"] = "结束（UTC）：{0}",
                ["Title.boar"] = "清猪专员",
                ["Title.bear"] = "驯熊特派",
                ["Title.wolf"] = "驱狼督察",
                ["Title.scientist"] = "首席掏心官",
                ["Title.barrel"] = "拆桶劳模",
                ["Title.wood"] = "林业模范",
                ["Title.stones"] = "基建先驱",
                ["Title.metal"] = "冶金标兵",
                ["Title.sulfur"] = "军工供货商",
                ["Title.hemp"] = "纤维专员",
                ["Title.berry"] = "浆果配给官",
                ["Title.pumpkin"] = "南瓜模范",
                ["Unit.boar"] = "头野猪",
                ["Unit.bear"] = "头熊",
                ["Unit.wolf"] = "头狼",
                ["Unit.scientist"] = "名科学家",
                ["Unit.barrel"] = "个桶",
                ["Unit.wood"] = "木头",
                ["Unit.stones"] = "石头",
                ["Unit.metal"] = "铁矿",
                ["Unit.sulfur"] = "硫磺矿",
                ["Unit.hemp"] = "布",
                ["Unit.berry"] = "浆果",
                ["Unit.pumpkin"] = "南瓜",
                ["Scope.boar"] = "击杀野生野猪",
                ["Scope.bear"] = "击杀熊与北极熊",
                ["Scope.wolf"] = "击杀野生狼",
                ["Scope.scientist"] = "击杀敌对科学家",
                ["Scope.barrel"] = "打碎路边与海上木桶",
                ["Scope.wood"] = "手采与拾取木头",
                ["Scope.stones"] = "手采与拾取石头",
                ["Scope.metal"] = "手采与拾取铁矿",
                ["Scope.sulfur"] = "手采与拾取硫磺矿",
                ["Scope.hemp"] = "种植收获大麻",
                ["Scope.berry"] = "种植收获各色浆果",
                ["Scope.pumpkin"] = "种植收获南瓜"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Heading"] = "Минправды · Титулы и посещаемость",
                ["stats"] = "Статистика",
                ["titles"] = "Титулы",
                ["ranking"] = "Рейтинг",
                ["playtime"] = "Посещаемость",
                ["history"] = "Зал славы",
                ["Close"] = "Закрыть",
                ["Refresh"] = "Обновить",
                ["Unavailable"] = "Служба статистики недоступна.",
                ["NoHistory"] = "Архив прошлых вайпов пока пуст.",
                ["Rules"] = "Достигните порога на 1-м месте, чтобы получить титул комплекса; при равенстве побеждает первый.",
                ["PlaytimeRules"] = "Живой табель онлайна: за вайп сбрасывается, общий хранится постоянно (только статистика, без титула).",
                ["Excluded"] = "Этот аккаунт исключен из рейтинга вайпа.",
                ["ScopeWipe"] = "Вайп",
                ["ScopeTotal"] = "Всего",
                ["PlaytimeSummary"] = "Онлайн <color=#e0f5bd>{0}</color>  ·  Игроков <color=#f2d68f>{1}</color>  ·  Всего <color=#f2d68f>{2}</color>",
                ["ColPlayer"] = "Игрок",
                ["ColStatus"] = "Статус",
                ["ColPlaytime"] = "Время в игре",
                ["ColActivity"] = "Активность",
                ["StatusOnline"] = "Онлайн",
                ["StatusOffline"] = "Офлайн",
                ["SessionTime"] = "Сессия {0}",
                ["AgoJustNow"] = "Только что",
                ["AgoMinutes"] = "{0} мин назад",
                ["AgoHours"] = "{0}ч назад",
                ["AgoDays"] = "{0}д назад",
                ["NoPlaytime"] = "Записей времени в игре пока нет.",
                ["MyPlaytimeWipe"] = "За вайп: {0}   Место: {1}",
                ["MyPlaytimeTotal"] = "Всего: {0}   Место: {1}",
                ["OtherScopeTotal"] = "За все время: {0}",
                ["OtherScopeWipe"] = "За этот вайп: {0}",
                ["PagePrev"] = "Назад",
                ["PageNext"] = "Далее",
                ["Score"] = "Кол-во",
                ["Rank"] = "Место",
                ["Leader"] = "Лидер",
                ["Gap"] = "Отрыв",
                ["NoLeader"] = "Свободно",
                ["GapThreshold"] = "До порога: {0}",
                ["GapLeader"] = "До #1: {0}",
                ["Leading"] = "Лидер #1",
                ["Wear"] = "Надеть",
                ["Wearing"] = "Надет",
                ["Locked"] = "Закрыт",
                ["Hide"] = "Снять титул",
                ["Rejected"] = "Этот титул уже перешел к другому игроку. Список обновлен.",
                ["Gained"] = "<color=#7EC8E3>[Министерство правды]</color> Вам присвоен титул [{0}]! Введите /stats, чтобы надеть значок.",
                ["Lost"] = "<color=#7EC8E3>[Министерство правды]</color> Редакция архива: ваш титул [{0}] передан более усердному резиденту.",
                ["Wipe"] = "Вайп (UTC): {0}",
                ["Minimum"] = "Порог: {0}",
                ["MyRank"] = "Ваш счет: {0}   Место: {1}",
                ["HistoryPage"] = "Архив {0}/{1} · посл. {2} вайпов",
                ["Prev"] = "Назад",
                ["Next"] = "Далее",
                ["Ended"] = "Финал (UTC): {0}",
                ["Title.boar"] = "Усмиритель кабанов",
                ["Title.bear"] = "Посол медведей",
                ["Title.wolf"] = "Инспектор волков",
                ["Title.scientist"] = "Изъятель сердец",
                ["Title.barrel"] = "Ударник по бочкам",
                ["Title.wood"] = "Образцовый лесник",
                ["Title.stones"] = "Пионер бетона",
                ["Title.metal"] = "Авангард плавки",
                ["Title.sulfur"] = "Поставщик пороха",
                ["Title.hemp"] = "Комиссар ткани",
                ["Title.berry"] = "Интендант ягод",
                ["Title.pumpkin"] = "Тыквенный ударник",
                ["Unit.boar"] = "кабанов",
                ["Unit.bear"] = "медведей",
                ["Unit.wolf"] = "волков",
                ["Unit.scientist"] = "ученых",
                ["Unit.barrel"] = "бочек",
                ["Unit.wood"] = "дерева",
                ["Unit.stones"] = "камня",
                ["Unit.metal"] = "железной руды",
                ["Unit.sulfur"] = "серной руды",
                ["Unit.hemp"] = "ткани",
                ["Unit.berry"] = "ягод",
                ["Unit.pumpkin"] = "тыкв",
                ["Scope.boar"] = "Убийство диких кабанов",
                ["Scope.bear"] = "Убийство бурых и белых медведей",
                ["Scope.wolf"] = "Убийство диких волков",
                ["Scope.scientist"] = "Убийство враждебных ученых",
                ["Scope.barrel"] = "Разбитые бочки у дорог и в море",
                ["Scope.wood"] = "Ручная рубка и сбор дерева",
                ["Scope.stones"] = "Ручная добыча и сбор камня",
                ["Scope.metal"] = "Ручная добыча и сбор железной руды",
                ["Scope.sulfur"] = "Ручная добыча и сбор серной руды",
                ["Scope.hemp"] = "Сбор ткани с выращенной конопли",
                ["Scope.berry"] = "Сбор выращенных ягод (всех цветов)",
                ["Scope.pumpkin"] = "Сбор выращенных тыкв"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            permission.RegisterPermission(ExcludePermission, this);
            dataPath = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
        }

        private void OnServerInitialized()
        {
            if (!settings.Enabled)
            {
                return;
            }

            try
            {
                data = ReadState(dataPath);
                RebuildIndexes();
                RotateWipe(CurrentWipe(), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                InstallGatherObserver();
                ready = true;
                DateTime now = DateTime.UtcNow;
                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    StartPlaytimeSession(p, now);
                }
                FlushIfDirty();
                RegisterChat();
                saveTimer = timer.Every(settings.SaveSeconds, SaveTick);
            }
            catch (Exception ex)
            {
                FailClosed(ex);
            }
        }

        private void SaveTick()
        {
            if (!ready)
            {
                return;
            }

            FlushAllOnlinePlaytime(DateTime.UtcNow);
            FlushIfDirty();
        }

        private void OnServerSave()
        {
            if (ready)
            {
                FlushAllOnlinePlaytime(DateTime.UtcNow);
            }
            FlushIfDirty();
        }

        private void OnNewSave(string filename)
        {
            if (!ready)
            {
                return;
            }

            NextTick(() =>
            {
                if (!ready)
                {
                    return;
                }

                try
                {
                    if (RotateWipe(CurrentWipe(), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)))
                    {
                        FlushIfDirty();
                    }
                }
                catch (Exception ex)
                {
                    FailClosed(ex);
                }

                countedDeaths.Clear();
                CloseAllPanels();
            });
        }

        private void Unload()
        {
            saveTimer?.Destroy();
            saveTimer = null;

            if (ready)
            {
                FlushAllOnlinePlaytime(DateTime.UtcNow);
            }
            FlushIfDirty();
            ready = false;

            gatherPatch?.UnpatchAll(GatherPatchId);
            gatherPatch = null;
            if (instance == this)
            {
                instance = null;
            }

            CloseAllPanels();
            nextRequest.Clear();
            countedDeaths.Clear();
            sessionStartUtc.Clear();
            lastPlaytimeFlushUtc.Clear();
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (!ready)
            {
                return;
            }

            StartPlaytimeSession(player, DateTime.UtcNow);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null)
            {
                return;
            }

            if (ready && !player.IsNpc && player.userID.IsSteamId())
            {
                FlushPlayerPlaytime(player.userID, DateTime.UtcNow, true);
            }
            else
            {
                sessionStartUtc.Remove(player.userID);
                lastPlaytimeFlushUtc.Remove(player.userID);
            }

            views.Remove(player.userID);
            nextRequest.Remove(player.userID);
            CuiHelper.DestroyUi(player, Panel);
        }

        private void FailClosed(Exception ex)
        {
            ready = false;
            saveTimer?.Destroy();
            saveTimer = null;
            gatherPatch?.UnpatchAll(GatherPatchId);
            gatherPatch = null;
            CloseAllPanels();
            PrintError("WipeTitles stopped; data retained for operator recovery: " + ex.Message);
        }

        private void CloseAllPanels()
        {
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                CuiHelper.DestroyUi(player, Panel);
            }
            views.Clear();
        }

        private static string CurrentWipe()
        {
            if (SaveRestore.SaveCreatedTime == default(DateTime))
            {
                throw new InvalidDataException("Server save time unavailable.");
            }
            return SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }

        private static SavedData ReadState(string path)
        {
            if (!File.Exists(path))
            {
                return new SavedData();
            }

            // Preserve ISO wipe strings verbatim instead of letting Newtonsoft re-format dates.
            JObject json;
            using (var reader = new JsonTextReader(new StringReader(File.ReadAllText(path))) { DateParseHandling = DateParseHandling.None })
            {
                json = JObject.Load(reader);
            }

            var loaded = json.ToObject<SavedData>();
            ValidateState(loaded);
            return loaded;
        }

        private static void ValidateState(SavedData state)
        {
            if (state == null || state.Version != 1 || state.Wipe == null || state.Sequence < 0 ||
                state.Players == null || state.History == null || state.ExcludedEntities == null)
            {
                throw new InvalidDataException("Invalid WipeTitles state/version.");
            }

            bool hasScores = false;
            foreach (var pair in state.Players)
            {
                PlayerData player = pair.Value;
                if (pair.Key == 0 || player == null || player.Name == null || player.Language == null ||
                    player.Wearing == null || player.Scores == null ||
                    player.WipePlaytimeSeconds < 0 || player.WipePlaytimeSeconds > MaxScore ||
                    player.TotalPlaytimeSeconds < 0 || player.TotalPlaytimeSeconds > MaxScore ||
                    player.LastSeenUtc < 0 ||
                    (player.Language != string.Empty && player.Language != "en" && player.Language != "zh-CN" && player.Language != "ru"))
                {
                    throw new InvalidDataException("Invalid player record.");
                }

                if (player.Scores.Count != 0)
                {
                    hasScores = true;
                }

                foreach (var score in player.Scores)
                {
                    if (!ValidIds.Contains(score.Key) || score.Value == null ||
                        score.Value.Value < 1 || score.Value.Value > MaxScore ||
                        score.Value.Order < 1 || score.Value.Order > state.Sequence)
                    {
                        throw new InvalidDataException("Invalid score record.");
                    }
                }
            }

            if (state.Wipe == string.Empty && (state.Sequence != 0 || state.History.Count != 0 || hasScores))
            {
                throw new InvalidDataException("Scores exist without a wipe identity.");
            }

            var wipes = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < state.History.Count; i++)
            {
                Archive old = state.History[i];
                if (old == null || string.IsNullOrEmpty(old.Wipe) || old.Wipe == state.Wipe ||
                    !wipes.Add(old.Wipe) || old.EndedUtc == null || old.Champions == null)
                {
                    throw new InvalidDataException("Invalid archive.");
                }

                foreach (var entry in old.Champions)
                {
                    if (!ValidIds.Contains(entry.Key) || entry.Value == null || entry.Value.PlayerId == 0 ||
                        entry.Value.Name == null || entry.Value.Value < 1 || entry.Value.Value > MaxScore)
                    {
                        throw new InvalidDataException("Invalid champion record.");
                    }
                }
            }
        }

        private void FlushIfDirty()
        {
            if (!ready || !dataDirty || data == null)
            {
                return;
            }

            try
            {
                string dir = Path.GetDirectoryName(dataPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tmp = dataPath + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(data, Formatting.Indented));
                if (File.Exists(dataPath))
                {
                    File.Replace(tmp, dataPath, null);
                }
                else
                {
                    File.Move(tmp, dataPath);
                }

                dataDirty = false;
            }
            catch (Exception ex)
            {
                PrintError("WipeTitles save failed: " + ex.Message);
            }
        }

        #endregion

        #region Ranking & Wipe Rotation

        private void RebuildIndexes()
        {
            rankings.Clear();
            leaders.Clear();

            for (int i = 0; i < Ids.Length; i++)
            {
                rankings[Ids[i]] = new SortedSet<RankingRow>(RankingOrder);
            }

            foreach (var pair in data.Players)
            {
                foreach (var score in pair.Value.Scores)
                {
                    rankings[score.Key].Add(new RankingRow(pair.Key, score.Value.Value, score.Value.Order));
                }
            }

            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                SortedSet<RankingRow> set = rankings[id];
                if (set.Count > 0)
                {
                    RankingRow top = set.Min;
                    if (top.Value >= settings.Minimums[id])
                    {
                        leaders[id] = top.Player;
                    }
                }
            }

            foreach (var pair in data.Players)
            {
                if (!string.IsNullOrEmpty(pair.Value.Wearing) && !Owns(pair.Key, pair.Value.Wearing))
                {
                    pair.Value.Wearing = string.Empty;
                    dataDirty = true;
                }
            }
        }

        private PlayerData GetOrCreatePlayer(ulong playerId)
        {
            PlayerData record;
            if (!data.Players.TryGetValue(playerId, out record))
            {
                record = new PlayerData();
                data.Players[playerId] = record;
                dataDirty = true;
            }
            return record;
        }

        private void RenamePlayer(ulong playerId, string name)
        {
            PlayerData record = GetOrCreatePlayer(playerId);
            name = name ?? string.Empty;
            if (record.Name != name)
            {
                record.Name = name;
                dataDirty = true;
            }
        }

        private long GetScore(ulong playerId, string id)
        {
            PlayerData record;
            Score score;
            return data.Players.TryGetValue(playerId, out record) && record.Scores.TryGetValue(id, out score)
                ? score.Value
                : 0L;
        }

        private List<ulong> GetTopRanked(string id, int limit)
        {
            var result = new List<ulong>(Math.Min(limit, 16));
            SortedSet<RankingRow> set;
            if (!rankings.TryGetValue(id, out set))
            {
                return result;
            }

            foreach (RankingRow row in set)
            {
                result.Add(row.Player);
                if (result.Count >= limit)
                {
                    break;
                }
            }
            return result;
        }

        private int GetRank(ulong playerId, string id)
        {
            SortedSet<RankingRow> set;
            PlayerData record;
            Score score;
            if (!rankings.TryGetValue(id, out set) ||
                !data.Players.TryGetValue(playerId, out record) ||
                !record.Scores.TryGetValue(id, out score))
            {
                return 0;
            }

            var target = new RankingRow(playerId, score.Value, score.Order);
            return set.GetViewBetween(new RankingRow(0, long.MaxValue, 0), target).Count;
        }

        private bool Owns(ulong playerId, string id)
        {
            ulong leader;
            return !string.IsNullOrEmpty(id) && leaders.TryGetValue(id, out leader) && leader == playerId;
        }

        private bool WearTitle(ulong playerId, string id)
        {
            if (!string.IsNullOrEmpty(id) && !Owns(playerId, id))
            {
                return false;
            }

            PlayerData record = GetOrCreatePlayer(playerId);
            if (record.Wearing != id)
            {
                record.Wearing = id;
                dataDirty = true;
            }
            return true;
        }

        private bool AddScore(ulong playerId, string name, string id, long amount)
        {
            SortedSet<RankingRow> set;
            long minimum;
            if (playerId == 0 || amount <= 0 || data.Sequence == long.MaxValue ||
                !settings.Minimums.TryGetValue(id, out minimum) ||
                !rankings.TryGetValue(id, out set))
            {
                return false;
            }

            PlayerData record = GetOrCreatePlayer(playerId);
            Score score;
            if (record.Scores.TryGetValue(id, out score))
            {
                set.Remove(new RankingRow(playerId, score.Value, score.Order));
            }
            else
            {
                score = new Score();
                record.Scores[id] = score;
            }

            long next = score.Value + Math.Min(amount, MaxScore - score.Value);
            if (next == score.Value)
            {
                set.Add(new RankingRow(playerId, score.Value, score.Order));
                return false;
            }

            record.Name = name ?? string.Empty;
            score.Value = next;
            score.Order = ++data.Sequence;
            set.Add(new RankingRow(playerId, score.Value, score.Order));
            dataDirty = true;

            ulong oldLeader;
            leaders.TryGetValue(id, out oldLeader);
            if (next >= minimum && (oldLeader == 0 || next > GetScore(oldLeader, id)))
            {
                leaders[id] = playerId;
                if (oldLeader != 0 && oldLeader != playerId)
                {
                    PlayerData oldPlayer;
                    if (data.Players.TryGetValue(oldLeader, out oldPlayer) && oldPlayer.Wearing == id)
                    {
                        oldPlayer.Wearing = string.Empty;
                    }
                }
            }

            return true;
        }

        private static bool SameWipe(string previous, string next)
        {
            if (previous == next)
            {
                return true;
            }

            DateTimeOffset previousDate;
            DateTimeOffset nextDate;
            return DateTimeOffset.TryParse(previous, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out previousDate) &&
                   DateTimeOffset.TryParse(next, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out nextDate) &&
                   previousDate.UtcDateTime.Ticks / TimeSpan.TicksPerSecond == nextDate.UtcDateTime.Ticks / TimeSpan.TicksPerSecond;
        }

        private bool RotateWipe(string wipe, string endedUtc)
        {
            if (string.IsNullOrEmpty(wipe))
            {
                throw new InvalidDataException("Missing wipe identity.");
            }

            if (SameWipe(data.Wipe, wipe))
            {
                return false;
            }

            DateTime previousDate;
            DateTime nextDate;
            if (DateTime.TryParse(data.Wipe, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out previousDate) &&
                DateTime.TryParse(wipe, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out nextDate) &&
                nextDate < previousDate)
            {
                throw new InvalidDataException("Older server save restored.");
            }

            for (int i = 0; i < data.History.Count; i++)
            {
                if (SameWipe(data.History[i].Wipe, wipe))
                {
                    throw new InvalidDataException("Previously archived save restored.");
                }
            }

            if (!string.IsNullOrEmpty(data.Wipe))
            {
                var archive = new Archive { Wipe = data.Wipe, EndedUtc = endedUtc };
                foreach (var leader in leaders)
                {
                    archive.Champions[leader.Key] = new Champion
                    {
                        PlayerId = leader.Value,
                        Name = data.Players[leader.Value].Name,
                        Value = GetScore(leader.Value, leader.Key)
                    };
                }
                data.History.Insert(0, archive);
            }

            if (data.History.Count > settings.HistoryLimit)
            {
                data.History.RemoveRange(settings.HistoryLimit, data.History.Count - settings.HistoryLimit);
            }

            foreach (PlayerData record in data.Players.Values)
            {
                record.Scores.Clear();
                record.Wearing = string.Empty;
                record.WipePlaytimeSeconds = 0;
            }

            DateTime resetNow = DateTime.UtcNow;
            var trackedIds = new List<ulong>(lastPlaytimeFlushUtc.Keys);
            for (int i = 0; i < trackedIds.Count; i++)
            {
                lastPlaytimeFlushUtc[trackedIds[i]] = resetNow;
                sessionStartUtc[trackedIds[i]] = resetNow;
            }

            leaders.Clear();
            foreach (var set in rankings.Values)
            {
                set.Clear();
            }

            data.ExcludedEntities.Clear();
            data.Sequence = 0;
            data.Wipe = wipe;
            dataDirty = true;
            return true;
        }

        #endregion

        #region Scoring & Gather Observer

        private bool Eligible(BasePlayer player)
        {
            return ready && player != null && !player.IsNpc && player.userID.IsSteamId() && player.IsConnected &&
                   (!settings.ExcludeAdmins || (!player.IsAdmin && player.net?.connection?.authLevel == 0)) &&
                   !permission.UserHasPermission(player.UserIDString, ExcludePermission);
        }

        private void Record(BasePlayer player, string id, long amount)
        {
            if (!Eligible(player))
            {
                return;
            }

            ulong oldLeader;
            leaders.TryGetValue(id, out oldLeader);
            if (!AddScore(player.userID, Plain(player.displayName), id, amount))
            {
                return;
            }

            ulong currentLeader;
            leaders.TryGetValue(id, out currentLeader);
            if (currentLeader == oldLeader)
            {
                return;
            }

            Notify(currentLeader, "Gained", id);
            if (oldLeader != 0)
            {
                Notify(oldLeader, "Lost", id);
            }
        }

        private void Notify(ulong playerId, string messageKey, string id)
        {
            BasePlayer player = BasePlayer.FindByID(playerId);
            if (player != null && player.IsConnected)
            {
                SendReply(player, Text(player, messageKey, Text(player, "Title." + id)));
            }
        }

        private bool API_ExcludeEntity(BaseEntity entity)
        {
            if (!ready || entity?.net == null || entity.net.ID.Value == 0)
            {
                return false;
            }

            if (data.ExcludedEntities.Add(entity.net.ID.Value))
            {
                dataDirty = true;
            }
            return true;
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (!ready || entity == null || entity.OwnerID != 0 || entity.net == null)
            {
                return;
            }

            string metric;
            if (!settings.KillPrefabs.TryGetValue(entity.ShortPrefabName, out metric))
            {
                return;
            }

            var victim = entity as BasePlayer;
            if (victim != null && !victim.IsNpc)
            {
                return;
            }

            BasePlayer killer = info?.InitiatorPlayer;
            if (!Eligible(killer))
            {
                return;
            }

            ulong entityId = entity.net.ID.Value;
            if (data.ExcludedEntities.Contains(entityId) ||
                Equals(Interface.CallHook("CanWipeTitlesCountEntity", entity), false) ||
                !countedDeaths.Add(entityId))
            {
                return;
            }

            Record(killer, metric, 1);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (countedDeaths.Count == 0 && (!ready || data.ExcludedEntities.Count == 0))
            {
                return;
            }

            if (entity?.net == null)
            {
                return;
            }

            ulong entityId = entity.net.ID.Value;
            if (!countedDeaths.Contains(entityId) && (!ready || !data.ExcludedEntities.Contains(entityId)))
            {
                return;
            }

            NextTick(() =>
            {
                countedDeaths.Remove(entityId);
                if (ready && data.ExcludedEntities.Remove(entityId))
                {
                    dataDirty = true;
                }
            });
        }

        // Single source-aware post-modifier gather callback covering manual harvest, pickups,
        // and PlantLink PickFruit while excluding transfers, shops, and reward grants.
        private void InstallGatherObserver()
        {
            var target = AccessTools.Method(
                typeof(Facepunch.Rust.Analytics.Azure),
                "OnGatherItem",
                new[] { typeof(string), typeof(int), typeof(BaseEntity), typeof(BasePlayer), typeof(AttackEntity) });

            if (target == null)
            {
                throw new MissingMethodException("Source-aware OnGatherItem signature changed; refusing partial statistics.");
            }

            instance = this;
            gatherPatch = new Harmony(GatherPatchId);
            gatherPatch.Patch(target, prefix: new HarmonyMethod(typeof(WipeTitles), nameof(GatherObserved)));
        }

        private static void GatherObserved(string __0, int __1, BaseEntity __2, BasePlayer __3)
        {
            WipeTitles plugin = instance;
            if (plugin == null || !plugin.ready || __1 <= 0 || __2 == null || __3 == null)
            {
                return;
            }

            try
            {
                plugin.ObserveGather(__0, __1, __2, __3);
            }
            catch (Exception ex)
            {
                plugin.FailClosed(ex);
            }
        }

        private void ObserveGather(string shortname, int amount, BaseEntity source, BasePlayer player)
        {
            if (source.net == null)
            {
                return;
            }

            string metric;
            var crop = source as GrowableEntity;
            if (crop != null)
            {
                if (crop.OwnerID == 0 && !(crop.GetParentEntity() is PlanterBox))
                {
                    return;
                }

                metric = CropMetric(shortname);
                if (metric == null)
                {
                    return;
                }
            }
            else
            {
                if (source.OwnerID != 0 || !(source is TreeEntity || source is OreResourceEntity || source is CollectibleEntity))
                {
                    return;
                }

                metric = ResourceMetric(shortname);
                if (metric == null)
                {
                    return;
                }
            }

            if (!Eligible(player) ||
                data.ExcludedEntities.Contains(source.net.ID.Value) ||
                Equals(Interface.CallHook("CanWipeTitlesCountEntity", source), false))
            {
                return;
            }

            Record(player, metric, amount);
        }

        private static string ResourceMetric(string shortname)
        {
            switch (shortname)
            {
                case "wood": return "wood";
                case "stones": return "stones";
                case "metal.ore": return "metal";
                case "sulfur.ore": return "sulfur";
                default: return null;
            }
        }

        private static string CropMetric(string shortname)
        {
            switch (shortname)
            {
                case "cloth": return "hemp";
                case "pumpkin": return "pumpkin";
                case "black.berry":
                case "blue.berry":
                case "green.berry":
                case "red.berry":
                case "white.berry":
                case "yellow.berry": return "berry";
                default: return null;
            }
        }

        #endregion

        #region BetterChat Integration

        private void RegisterChat()
        {
            if (ready && BetterChat != null)
            {
                BetterChat.Call("API_RegisterThirdPartyTitle", this, new Func<IPlayer, string>(ChatTitle));
            }
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin?.Name == "BetterChat")
            {
                NextTick(RegisterChat);
            }
        }

        private bool TryGetWornTitle(IPlayer player, out string metricId)
        {
            metricId = null;
            if (!ready || player == null)
            {
                return false;
            }

            ulong userId;
            PlayerData record;
            if (!ulong.TryParse(player.Id, NumberStyles.None, CultureInfo.InvariantCulture, out userId) ||
                !data.Players.TryGetValue(userId, out record) ||
                !Owns(userId, record.Wearing))
            {
                return false;
            }

            metricId = record.Wearing;
            return true;
        }

        private string ChatTitle(IPlayer player)
        {
            string metricId;
            if (!TryGetWornTitle(player, out metricId))
            {
                return string.Empty;
            }

            ulong userId = ulong.Parse(player.Id, CultureInfo.InvariantCulture);
            string language = Language(userId, player.Id);
            return "[" + settings.TitleColor + "][" + Message("Title." + metricId, language) + "][/#]";
        }

        private object OnBetterChat(Dictionary<string, object> message)
        {
            if (!ready || message == null || ordinaryLabels.Count == 0)
            {
                return null;
            }

            object value;
            var player = message.TryGetValue("Player", out value) ? value as IPlayer : null;
            string worn;
            if (player == null || player.IsAdmin || !TryGetWornTitle(player, out worn))
            {
                return null;
            }

            var titles = message.TryGetValue("Titles", out value) ? value as List<string> : null;
            if (titles == null || titles.Count == 0)
            {
                return null;
            }

            for (int i = titles.Count - 1; i >= 0; i--)
            {
                if (ordinaryLabels.Contains(ChatFormatRegex.Replace(titles[i] ?? string.Empty, string.Empty)))
                {
                    titles.RemoveAt(i);
                }
            }

            return message;
        }

        #endregion

        #region Playtime Tracking

        private static readonly DateTime UtcEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static long ToUnixSeconds(DateTime utc)
        {
            long seconds = (long)(utc - UtcEpoch).TotalSeconds;
            return seconds > 0 ? seconds : 0;
        }

        private static bool IsOnlineAdmin(BasePlayer player)
        {
            return player != null && (player.IsAdmin || (player.net?.connection?.authLevel ?? 0) > 0);
        }

        private bool IsAdminAccount(ulong userId, PlayerData record, BasePlayer onlinePlayer)
        {
            if (onlinePlayer != null)
            {
                return IsOnlineAdmin(onlinePlayer);
            }

            return ServerUsers.Is(userId, ServerUsers.UserGroup.Owner) ||
                   ServerUsers.Is(userId, ServerUsers.UserGroup.Moderator) ||
                   (record != null && record.IsAdmin);
        }

        private bool IsPlaytimeVisible(ulong userId, bool isAdmin)
        {
            if (isAdmin)
            {
                return settings.ShowAdminsInPlaytime;
            }

            return !permission.UserHasPermission(userId.ToString(CultureInfo.InvariantCulture), ExcludePermission);
        }

        private void StartPlaytimeSession(BasePlayer player, DateTime now)
        {
            if (player == null || player.IsNpc || !player.userID.IsSteamId() || !player.IsConnected)
            {
                return;
            }

            PlayerData record = GetOrCreatePlayer(player.userID);
            RenamePlayer(player.userID, Plain(player.displayName));

            bool admin = IsOnlineAdmin(player);
            if (record.IsAdmin != admin)
            {
                record.IsAdmin = admin;
                dataDirty = true;
            }

            long unixNow = ToUnixSeconds(now);
            if (record.LastSeenUtc < unixNow)
            {
                record.LastSeenUtc = unixNow;
                dataDirty = true;
            }

            if (!sessionStartUtc.ContainsKey(player.userID))
            {
                sessionStartUtc[player.userID] = now;
            }

            lastPlaytimeFlushUtc[player.userID] = now;
        }

        private void FlushPlayerPlaytime(ulong userId, DateTime now, bool removeSession)
        {
            DateTime prev;
            if (!lastPlaytimeFlushUtc.TryGetValue(userId, out prev))
            {
                if (removeSession)
                {
                    sessionStartUtc.Remove(userId);
                }
                return;
            }

            long delta = (long)Math.Floor((now - prev).TotalSeconds);
            if (delta > 0 && delta <= 86400)
            {
                PlayerData record = GetOrCreatePlayer(userId);
                record.WipePlaytimeSeconds = Math.Min(MaxScore, record.WipePlaytimeSeconds + delta);
                record.TotalPlaytimeSeconds = Math.Min(MaxScore, record.TotalPlaytimeSeconds + delta);
                record.LastSeenUtc = ToUnixSeconds(now);
                dataDirty = true;
                lastPlaytimeFlushUtc[userId] = prev.AddSeconds(delta);
            }
            else if (delta < 0 || delta > 86400)
            {
                lastPlaytimeFlushUtc[userId] = now;
            }

            if (removeSession)
            {
                lastPlaytimeFlushUtc.Remove(userId);
                sessionStartUtc.Remove(userId);
            }
        }

        private void FlushAllOnlinePlaytime(DateTime now)
        {
            var activeIds = new HashSet<ulong>();
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || player.IsNpc || !player.userID.IsSteamId() || !player.IsConnected)
                {
                    continue;
                }

                activeIds.Add(player.userID);
                if (!lastPlaytimeFlushUtc.ContainsKey(player.userID))
                {
                    StartPlaytimeSession(player, now);
                }
                else
                {
                    PlayerData record = GetOrCreatePlayer(player.userID);
                    bool admin = IsOnlineAdmin(player);
                    if (record.IsAdmin != admin)
                    {
                        record.IsAdmin = admin;
                        dataDirty = true;
                    }
                    FlushPlayerPlaytime(player.userID, now, false);
                }
            }

            if (lastPlaytimeFlushUtc.Count > activeIds.Count)
            {
                var stale = new List<ulong>();
                foreach (ulong userId in lastPlaytimeFlushUtc.Keys)
                {
                    if (!activeIds.Contains(userId))
                    {
                        stale.Add(userId);
                    }
                }
                for (int i = 0; i < stale.Count; i++)
                {
                    FlushPlayerPlaytime(stale[i], now, true);
                }
            }
        }

        private long GetLiveDeltaSeconds(ulong userId, bool isOnline, DateTime now)
        {
            DateTime prev;
            if (!isOnline || !lastPlaytimeFlushUtc.TryGetValue(userId, out prev))
            {
                return 0L;
            }

            long delta = (long)Math.Floor((now - prev).TotalSeconds);
            return delta > 0 && delta <= 86400 ? delta : 0L;
        }

        private long GetLiveSessionSeconds(ulong userId, bool isOnline, DateTime now)
        {
            DateTime started;
            if (!isOnline || !sessionStartUtc.TryGetValue(userId, out started))
            {
                return 0L;
            }

            long seconds = (long)Math.Floor((now - started).TotalSeconds);
            return seconds > 0 ? seconds : 0L;
        }

        private List<PlaytimeEntry> BuildPlaytimeEntries(bool isTotalScope, DateTime now,
            out int onlineVisibleCount, out long sumSeconds)
        {
            var onlineMap = new Dictionary<ulong, BasePlayer>();
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc && p.userID.IsSteamId() && p.IsConnected)
                {
                    onlineMap[p.userID] = p;
                    if (!lastPlaytimeFlushUtc.ContainsKey(p.userID))
                    {
                        StartPlaytimeSession(p, now);
                    }
                }
            }

            var list = new List<PlaytimeEntry>(data.Players.Count);
            onlineVisibleCount = 0;
            sumSeconds = 0L;

            foreach (var pair in data.Players)
            {
                ulong userId = pair.Key;
                PlayerData record = pair.Value;
                BasePlayer onlinePlayer;
                bool isOnline = onlineMap.TryGetValue(userId, out onlinePlayer);
                bool isAdmin = IsAdminAccount(userId, record, onlinePlayer);

                if (!IsPlaytimeVisible(userId, isAdmin))
                {
                    continue;
                }

                long liveDelta = GetLiveDeltaSeconds(userId, isOnline, now);
                long wipeSec = Math.Min(MaxScore, record.WipePlaytimeSeconds + liveDelta);
                long totalSec = Math.Min(MaxScore, record.TotalPlaytimeSeconds + liveDelta);
                long primary = isTotalScope ? totalSec : wipeSec;
                long secondary = isTotalScope ? wipeSec : totalSec;

                if (primary <= 0 && !isOnline)
                {
                    continue;
                }

                string displayName = isOnline ? Plain(onlinePlayer.displayName) : Plain(record.Name);
                if (string.IsNullOrEmpty(displayName))
                {
                    displayName = userId.ToString(CultureInfo.InvariantCulture);
                }

                if (isOnline)
                {
                    onlineVisibleCount++;
                }
                sumSeconds += primary;

                list.Add(new PlaytimeEntry(
                    userId,
                    displayName,
                    primary,
                    secondary,
                    isOnline,
                    isAdmin,
                    GetLiveSessionSeconds(userId, isOnline, now),
                    record.LastSeenUtc));
            }

            list.Sort((a, b) =>
            {
                int cmp = b.Seconds.CompareTo(a.Seconds);
                if (cmp != 0) return cmp;
                cmp = b.Online.CompareTo(a.Online);
                if (cmp != 0) return cmp;
                cmp = b.SecondarySeconds.CompareTo(a.SecondarySeconds);
                if (cmp != 0) return cmp;
                return a.UserId.CompareTo(b.UserId);
            });

            return list;
        }

        private static string FormatDuration(long totalSeconds, string language)
        {
            bool zh = !string.IsNullOrEmpty(language) && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = !string.IsNullOrEmpty(language) && language.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
            if (totalSeconds <= 0)
            {
                return zh ? "0分" : (ru ? "0 мин" : "0m");
            }

            if (totalSeconds < 60)
            {
                return zh ? "< 1分" : (ru ? "< 1 мин" : "< 1m");
            }

            long hours = totalSeconds / 3600;
            long minutes = (totalSeconds % 3600) / 60;
            if (hours == 0)
            {
                return zh
                    ? minutes.ToString(CultureInfo.InvariantCulture) + "分"
                    : (ru
                        ? minutes.ToString(CultureInfo.InvariantCulture) + "м"
                        : minutes.ToString(CultureInfo.InvariantCulture) + "m");
            }

            if (minutes == 0)
            {
                return zh
                    ? hours.ToString("N0", CultureInfo.InvariantCulture) + "小时"
                    : (ru
                        ? hours.ToString("N0", CultureInfo.InvariantCulture) + "ч"
                        : hours.ToString("N0", CultureInfo.InvariantCulture) + "h");
            }

            return zh
                ? hours.ToString("N0", CultureInfo.InvariantCulture) + "小时 " + minutes.ToString(CultureInfo.InvariantCulture) + "分"
                : (ru
                    ? hours.ToString("N0", CultureInfo.InvariantCulture) + "ч " + minutes.ToString(CultureInfo.InvariantCulture) + "м"
                    : hours.ToString("N0", CultureInfo.InvariantCulture) + "h " + minutes.ToString(CultureInfo.InvariantCulture) + "m");
        }

        private string FormatLastSeen(BasePlayer viewer, long lastSeenUtc, long nowUnix)
        {
            if (lastSeenUtc <= 0)
            {
                return "—";
            }

            long diff = Math.Max(0L, nowUnix - lastSeenUtc);
            if (diff < 60)
            {
                return Text(viewer, "AgoJustNow");
            }
            if (diff < 3600)
            {
                return Text(viewer, "AgoMinutes", diff / 60);
            }
            if (diff < 86400)
            {
                return Text(viewer, "AgoHours", diff / 3600);
            }
            return Text(viewer, "AgoDays", diff / 86400);
        }

        #endregion

        #region Commands & CUI

        [ChatCommand("stats")]
        private void StatsCommand(BasePlayer player, string command, string[] args)
        {
            if (!ready)
            {
                SendReply(player, Text(player, "Unavailable"));
                return;
            }

            if (!AllowRequest(player))
            {
                return;
            }

            View view;
            if (!views.TryGetValue(player.userID, out view))
            {
                view = new View();
                views[player.userID] = view;
            }

            Show(player, view);
        }

        [ConsoleCommand("wipetitles.ui")]
        private void UiCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || arg.Args == null || arg.Args.Length < 1 || arg.Args.Length > 2)
            {
                return;
            }

            string action = arg.Args[0].ToString();
            if (action == "close")
            {
                CuiHelper.DestroyUi(player, Panel);
                views.Remove(player.userID);
                return;
            }

            View view;
            if (!ready || !views.TryGetValue(player.userID, out view) || !AllowRequest(player))
            {
                return;
            }

            string value = arg.Args.Length == 2 ? arg.Args[1].ToString() : string.Empty;
            switch (action)
            {
                case "tab":
                    if (!ValidTabs.Contains(value))
                    {
                        return;
                    }
                    view.Tab = value;
                    break;

                case "metric":
                    if (!ValidIds.Contains(value))
                    {
                        return;
                    }
                    view.Metric = value;
                    break;

                case "language":
                    if (value != "zh-CN" && value != "en" && value != "ru")
                    {
                        return;
                    }
                    GetOrCreatePlayer(player.userID).Language = value;
                    dataDirty = true;
                    break;

                case "wear":
                    if (value == "none")
                    {
                        value = string.Empty;
                    }
                    if (!WearTitle(player.userID, value))
                    {
                        SendReply(player, Text(player, "Rejected"));
                    }
                    break;

                case "history":
                    int page;
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out page) ||
                        page < 0 || page >= data.History.Count)
                    {
                        return;
                    }
                    view.History = page;
                    break;

                case "scope":
                    if (value != "wipe" && value != "total")
                    {
                        return;
                    }
                    view.PlaytimeScope = value;
                    view.PlaytimePage = 0;
                    break;

                case "page":
                    int ptPage;
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ptPage) || ptPage < 0)
                    {
                        return;
                    }
                    view.PlaytimePage = ptPage;
                    break;

                case "refresh":
                    break;

                default:
                    return;
            }

            Show(player, view);
        }

        [ConsoleCommand("wipetitles.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null)
            {
                return;
            }

            arg.ReplyWith(
                "ready=" + ready +
                " players=" + (data?.Players.Count ?? 0) +
                " onlineTracked=" + lastPlaytimeFlushUtc.Count +
                " showAdminsInPlaytime=" + settings.ShowAdminsInPlaytime +
                " archives=" + (data?.History.Count ?? 0) +
                " betterchat=" + (BetterChat != null) +
                " storedWipe=" + (data?.Wipe ?? "unavailable") +
                " serverWipe=" + CurrentWipe());
        }

        private bool AllowRequest(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc)
            {
                return false;
            }

            float next;
            float now = Time.realtimeSinceStartup;
            if (nextRequest.TryGetValue(player.userID, out next) && now < next)
            {
                return false;
            }

            nextRequest[player.userID] = now + 0.35f;
            return true;
        }

        private const string BlurBackdrop = "assets/content/ui/uibackgroundblur-ingamemenu.mat";
        private const string BlurPanel = "assets/content/ui/uibackgroundblur.mat";

        private const string UiBackdrop = "0.06 0.06 0.055 0.72";
        private const string UiBg = "0.115 0.115 0.108 0.96";
        private const string UiHeader = "0.082 0.082 0.077 0.98";
        private const string UiCard = "0.155 0.155 0.145 0.94";
        private const string UiRowA = "0.148 0.148 0.138 0.90";
        private const string UiRowB = "0.125 0.125 0.118 0.78";
        private const string UiRowSelf = "0.24 0.21 0.13 0.94";
        private const string UiWell = "0.085 0.085 0.080 0.95";
        private const string UiLine = "0.28 0.28 0.26 0.45";

        private const string UiGreen = "0.33 0.45 0.19 0.96";
        private const string UiGreenText = "0.88 0.96 0.74 1";
        private const string UiGold = "0.34 0.27 0.14 0.96";
        private const string UiGoldBar = "0.80 0.60 0.26 1";
        private const string UiGoldText = "0.95 0.84 0.56 1";
        private const string UiSilverText = "0.82 0.85 0.88 1";
        private const string UiBronzeText = "0.82 0.58 0.40 1";
        private const string UiBlue = "0.18 0.31 0.41 0.96";
        private const string UiBtn = "0.22 0.22 0.205 0.95";
        private const string UiBtnMuted = "0.16 0.16 0.15 0.82";
        private const string UiRedSoft = "0.33 0.15 0.13 0.94";
        private const string UiRedText = "0.98 0.84 0.80 1";

        private const string UiTitle = "0.95 0.94 0.90 1";
        private const string UiText = "0.84 0.83 0.80 1";
        private const string UiMuted = "0.58 0.58 0.55 1";

        private void Show(BasePlayer player, View view)
        {
            RenamePlayer(player.userID, Plain(player.displayName));

            string activeLang = Language(player.userID, player.UserIDString);
            bool zh = activeLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = activeLang.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
            bool en = !zh && !ru;

            var ui = new CuiElementContainer();
            CuiHelper.DestroyUi(player, Panel);

            // Full-screen frosted blur backdrop (click outside to close)
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, "Overlay", Panel);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "wipetitles.ui close" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, Panel);

            // Centered 980x640 Native Rust Window
            const string Win = Panel + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg, Material = BlurPanel },
                RectTransform =
                {
                    AnchorMin = "0.5 0.5",
                    AnchorMax = "0.5 0.5",
                    OffsetMin = "-490 -320",
                    OffsetMax = "490 320"
                }
            }, Panel, Win);

            // Header bar (54px)
            Box(ui, Win, UiHeader, 0, 0, 980, 54);
            Box(ui, Win, UiGoldBar, 0, 0, 980, 2);
            Box(ui, Win, UiLine, 0, 54, 980, 1);

            Label(ui, Win, Text(player, "Heading"), 19, 22, 10, 414, 34, UiTitle);
            Label(ui, Win, Text(player, "Wipe", DateLabel(data.Wipe)), 11, 440, 12, 226, 30, UiMuted, TextAnchor.MiddleRight);

            Btn(ui, Win, "中文", "language zh-CN", 676, 13, 48, 28, zh ? UiGold : UiBtn, zh ? UiGoldText : UiText, 12);
            Btn(ui, Win, "EN", "language en", 728, 13, 42, 28, en ? UiGold : UiBtn, en ? UiGoldText : UiText, 12);
            Btn(ui, Win, "RU", "language ru", 774, 13, 42, 28, ru ? UiGold : UiBtn, ru ? UiGoldText : UiText, 12);
            Btn(ui, Win, Text(player, "Refresh"), "refresh", 824, 13, 96, 28, UiBtn, UiText, 12);
            Btn(ui, Win, "×", "close", 928, 13, 32, 28, UiRedSoft, UiRedText, 16);

            // 5-tab bar (y=62, h=34, 5*180 + 4*10 = 940px)
            int tabW = 180;
            int tabGap = 10;
            for (int i = 0; i < Tabs.Length; i++)
            {
                string tab = Tabs[i];
                int tx = 20 + i * (tabW + tabGap);
                bool active = view.Tab == tab;
                Btn(ui, Win, Text(player, tab), "tab " + tab, tx, 62, tabW, 34, active ? UiGold : UiCard, active ? UiGoldText : UiText, 13);
                if (active)
                {
                    Box(ui, Win, UiGoldBar, tx, 94, tabW, 2);
                }
            }

            if (view.Tab == "stats")
            {
                DrawStats(ui, Win, player);
            }
            else if (view.Tab == "titles")
            {
                DrawTitles(ui, Win, player);
            }
            else if (view.Tab == "ranking")
            {
                DrawRanking(ui, Win, player, view);
            }
            else if (view.Tab == "playtime")
            {
                DrawPlaytime(ui, Win, player, view, activeLang);
            }
            else
            {
                DrawHistory(ui, Win, player, view);
            }

            // Footer bar (34px, y=606..640)
            Box(ui, Win, UiWell, 0, 606, 980, 34);
            Box(ui, Win, UiLine, 0, 605, 980, 1);
            string footerKey = view.Tab == "playtime" ? "PlaytimeRules" : (Eligible(player) ? "Rules" : "Excluded");
            Label(ui, Win, Text(player, footerKey), 11, 22, 611, 936, 24, UiMuted);
            CuiHelper.AddUi(player, ui);
        }

        private void DrawStats(CuiElementContainer ui, string win, BasePlayer player)
        {
            // Table header bar (y=106..134)
            Box(ui, win, UiWell, 20, 106, 940, 28);
            Box(ui, win, UiLine, 20, 134, 940, 1);
            Label(ui, win, Text(player, "titles"), 12, 34, 106, 175, 28, UiMuted);
            Label(ui, win, Text(player, "Score"), 12, 215, 106, 175, 28, UiMuted);
            Label(ui, win, Text(player, "Rank"), 12, 396, 106, 74, 28, UiMuted, TextAnchor.MiddleCenter);
            Label(ui, win, Text(player, "Leader"), 12, 484, 106, 220, 28, UiMuted);
            Label(ui, win, Text(player, "Gap"), 12, 712, 106, 236, 28, UiMuted, TextAnchor.MiddleRight);

            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                int y = 139 + i * 38;
                long score = GetScore(player.userID, id);
                int rank = GetRank(player.userID, id);
                ulong leader;
                leaders.TryGetValue(id, out leader);
                bool isLeader = leader == player.userID && leader != 0;

                string rowBg = isLeader ? UiRowSelf : (i % 2 == 0 ? UiRowA : UiRowB);
                Box(ui, win, rowBg, 20, y, 940, 34);
                if (isLeader)
                {
                    Box(ui, win, UiGoldBar, 20, y, 3, 34);
                }

                Label(ui, win, Text(player, "Title." + id), 13, 34, y, 175, 34, isLeader ? UiGoldText : UiTitle);
                Label(ui, win, Number(score) + " <color=#94948c>" + Text(player, "Unit." + id) + "</color>", 13, 215, y, 175, 34, UiText);

                string rankColor = rank == 1 ? UiGoldText : (rank == 2 ? UiSilverText : (rank == 3 ? UiBronzeText : UiMuted));
                string rankText = rank == 0 ? "—" : ("#" + rank.ToString(CultureInfo.InvariantCulture));
                Label(ui, win, rankText, 13, 396, y, 74, 34, rankColor, TextAnchor.MiddleCenter);

                Label(ui, win, leader == 0 ? Text(player, "NoLeader") : Plain(data.Players[leader].Name), 12, 484, y, 220, 34,
                    leader == 0 ? UiMuted : UiText);

                if (isLeader)
                {
                    Box(ui, win, UiGreen, 838, y + 6, 108, 22);
                    Label(ui, win, Text(player, "Leading"), 11, 838, y + 6, 108, 22, UiGreenText, TextAnchor.MiddleCenter);
                }
                else
                {
                    string gap = leader == 0
                        ? Text(player, "GapThreshold", Number(Math.Max(0L, settings.Minimums[id] - score)))
                        : Text(player, "GapLeader", Number(GetScore(leader, id) - score + 1));
                    Label(ui, win, gap, 12, 712, y, 236, 34, UiMuted, TextAnchor.MiddleRight);
                }
            }
        }

        private void DrawTitles(CuiElementContainer ui, string win, BasePlayer player)
        {
            PlayerData record = GetOrCreatePlayer(player.userID);
            int ownedCount = 0;
            for (int i = 0; i < Ids.Length; i++)
            {
                if (Owns(player.userID, Ids[i])) ownedCount++;
            }

            // Sub-toolbar (y=106..140)
            Box(ui, win, UiWell, 20, 106, 940, 34);
            string wearingLabel = !string.IsNullOrEmpty(record.Wearing) && Owns(player.userID, record.Wearing)
                ? Text(player, "Title." + record.Wearing)
                : "—";
            string activeLang = Language(player.userID, player.UserIDString);
            bool zh = activeLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            bool ru = activeLang.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
            string summary = zh
                ? $"已解锁称号：<color=#f2d68f>{ownedCount} / {Ids.Length}</color>    当前佩戴：<color=#e0f5bd>{wearingLabel}</color>"
                : (ru
                    ? $"Открыто титулов: <color=#f2d68f>{ownedCount} / {Ids.Length}</color>    Надет: <color=#e0f5bd>{wearingLabel}</color>"
                    : $"Unlocked: <color=#f2d68f>{ownedCount} / {Ids.Length}</color>    Active: <color=#e0f5bd>{wearingLabel}</color>");
            Label(ui, win, summary, 12, 34, 106, 700, 34, UiText);
            Btn(ui, win, Text(player, "Hide"), "wear none", 796, 110, 156, 26, UiBtn, UiText, 12);

            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                int col = i % 2;
                int row = i / 2;
                int x = 20 + col * 476;
                int y = 148 + row * 75;
                bool owns = Owns(player.userID, id);
                bool wearing = record.Wearing == id;

                Box(ui, win, owns ? UiCard : UiWell, x, y, 464, 68);
                Box(ui, win, wearing ? UiGreen : (owns ? UiGoldBar : UiLine), x, y, 3, 68);

                Label(ui, win, Text(player, "Title." + id), 15, x + 16, y + 8, 315, 24,
                    wearing ? UiGreenText : (owns ? UiGoldText : UiMuted));
                Label(ui, win, Text(player, "Scope." + id), 11, x + 16, y + 34, 320, 24,
                    owns ? UiText : UiMuted);

                if (owns)
                {
                    Btn(ui, win, Text(player, wearing ? "Wearing" : "Wear"), "wear " + id,
                        x + 346, y + 18, 104, 32, wearing ? UiGreen : UiGold, wearing ? UiGreenText : UiGoldText, 12);
                }
                else
                {
                    Box(ui, win, UiBtnMuted, x + 346, y + 20, 104, 28);
                    Label(ui, win, Text(player, "Locked"), 11, x + 346, y + 20, 104, 28, UiMuted, TextAnchor.MiddleCenter);
                }
            }
        }

        private void DrawRanking(CuiElementContainer ui, string win, BasePlayer player, View view)
        {
            // Left category list (216px wide, y=106..592)
            Box(ui, win, UiWell, 20, 106, 216, 486);
            for (int i = 0; i < Ids.Length; i++)
            {
                int by = 114 + i * 39;
                bool active = view.Metric == Ids[i];
                Btn(ui, win, Text(player, "Title." + Ids[i]), "metric " + Ids[i], 28, by, 200, 34,
                    active ? UiGold : UiCard, active ? UiGoldText : UiText, 12);
                if (active)
                {
                    Box(ui, win, UiGoldBar, 28, by, 3, 34);
                }
            }

            // Right detail card (712px wide, y=106..592)
            int rx = 248;
            Box(ui, win, UiCard, rx, 106, 712, 486);
            Box(ui, win, UiGoldBar, rx, 106, 712, 2);

            string id = view.Metric;
            Box(ui, win, UiWell, rx + 14, 118, 684, 54);
            Label(ui, win, Text(player, "Title." + id), 18, rx + 26, 122, 390, 26, UiGoldText);
            Label(ui, win, Text(player, "Scope." + id), 11, rx + 26, 148, 480, 20, UiMuted);
            Label(ui, win, Text(player, "Minimum", Number(settings.Minimums[id])), 12, rx + 470, 128, 216, 34, UiText, TextAnchor.MiddleRight);

            List<ulong> top = GetTopRanked(id, 10);
            for (int i = 0; i < top.Count; i++)
            {
                ulong userId = top[i];
                int y = 180 + i * 36;
                bool isSelf = userId == player.userID;
                Box(ui, win, isSelf ? UiRowSelf : (i % 2 == 0 ? UiRowA : UiRowB), rx + 14, y, 684, 32);
                if (i == 0) Box(ui, win, UiGoldBar, rx + 14, y, 3, 32);
                else if (isSelf) Box(ui, win, UiGreen, rx + 14, y, 3, 32);

                string rColor = i == 0 ? UiGoldText : (i == 1 ? UiSilverText : (i == 2 ? UiBronzeText : UiMuted));
                Label(ui, win, "#" + (i + 1).ToString(CultureInfo.InvariantCulture), 13, rx + 24, y, 48, 32, rColor, TextAnchor.MiddleLeft);
                Label(ui, win, Plain(data.Players[userId].Name), 13, rx + 76, y, 380, 32, isSelf ? UiGoldText : UiTitle);
                Label(ui, win, Number(GetScore(userId, id)) + " <color=#94948c>" + Text(player, "Unit." + id) + "</color>",
                    13, rx + 462, y, 224, 32, UiText, TextAnchor.MiddleRight);
            }

            // Bottom pinned My Rank strip (y=548..580)
            int rank = GetRank(player.userID, id);
            Box(ui, win, UiWell, rx + 14, 548, 684, 32);
            Box(ui, win, UiBlue, rx + 14, 548, 3, 32);
            Label(ui, win, Text(player, "MyRank", Number(GetScore(player.userID, id)),
                rank == 0 ? "—" : ("#" + rank.ToString(CultureInfo.InvariantCulture))), 13, rx + 28, 548, 658, 32, UiTitle);
        }

        private void DrawPlaytime(CuiElementContainer ui, string win, BasePlayer player, View view, string activeLang)
        {
            DateTime now = DateTime.UtcNow;
            long nowUnix = ToUnixSeconds(now);
            bool isTotalScope = view.PlaytimeScope == "total";

            int onlineCount;
            long sumSeconds;
            List<PlaytimeEntry> entries = BuildPlaytimeEntries(isTotalScope, now, out onlineCount, out sumSeconds);

            int totalPages = Math.Max(1, (entries.Count + PlaytimePageSize - 1) / PlaytimePageSize);
            if (view.PlaytimePage >= totalPages)
            {
                view.PlaytimePage = totalPages - 1;
            }
            if (view.PlaytimePage < 0)
            {
                view.PlaytimePage = 0;
            }

            // Top summary + scope switcher + pagination bar (y=106..150)
            Box(ui, win, UiWell, 20, 106, 940, 44);
            Btn(ui, win, Text(player, "ScopeWipe"), "scope wipe", 30, 114, 78, 28,
                !isTotalScope ? UiGold : UiBtn, !isTotalScope ? UiGoldText : UiText, 12);
            Btn(ui, win, Text(player, "ScopeTotal"), "scope total", 112, 114, 78, 28,
                isTotalScope ? UiGold : UiBtn, isTotalScope ? UiGoldText : UiText, 12);

            Label(ui, win, Text(player, "PlaytimeSummary", onlineCount, entries.Count, FormatDuration(sumSeconds, activeLang)),
                12, 204, 106, 496, 44, UiText);

            if (view.PlaytimePage > 0)
            {
                Btn(ui, win, Text(player, "PagePrev"), "page " + (view.PlaytimePage - 1), 716, 114, 76, 28, UiBtn, UiText, 12);
            }
            else
            {
                Box(ui, win, UiBtnMuted, 716, 114, 76, 28);
                Label(ui, win, Text(player, "PagePrev"), 12, 716, 114, 76, 28, UiMuted, TextAnchor.MiddleCenter);
            }

            Label(ui, win, (view.PlaytimePage + 1).ToString(CultureInfo.InvariantCulture) + " / " + totalPages.ToString(CultureInfo.InvariantCulture),
                12, 796, 114, 72, 28, UiGoldText, TextAnchor.MiddleCenter);

            if (view.PlaytimePage + 1 < totalPages)
            {
                Btn(ui, win, Text(player, "PageNext"), "page " + (view.PlaytimePage + 1), 872, 114, 78, 28, UiBtn, UiText, 12);
            }
            else
            {
                Box(ui, win, UiBtnMuted, 872, 114, 78, 28);
                Label(ui, win, Text(player, "PageNext"), 12, 872, 114, 78, 28, UiMuted, TextAnchor.MiddleCenter);
            }

            // Table column header (y=156..182)
            Box(ui, win, UiWell, 20, 156, 940, 26);
            Box(ui, win, UiLine, 20, 182, 940, 1);
            Label(ui, win, Text(player, "Rank"), 12, 34, 156, 54, 26, UiMuted);
            Label(ui, win, Text(player, "ColPlayer"), 12, 94, 156, 250, 26, UiMuted);
            Label(ui, win, Text(player, "ColStatus"), 12, 350, 156, 76, 26, UiMuted, TextAnchor.MiddleCenter);
            Label(ui, win, Text(player, "ColPlaytime"), 12, 440, 156, 300, 26, UiMuted);
            Label(ui, win, Text(player, "ColActivity"), 12, 750, 156, 196, 26, UiMuted, TextAnchor.MiddleRight);

            if (entries.Count == 0)
            {
                Box(ui, win, UiCard, 20, 188, 940, 356);
                Label(ui, win, Text(player, "NoPlaytime"), 15, 40, 340, 900, 40, UiMuted, TextAnchor.MiddleCenter);
            }
            else
            {
                long leaderSeconds = Math.Max(1L, entries[0].Seconds);
                int startIndex = view.PlaytimePage * PlaytimePageSize;
                int endIndex = Math.Min(entries.Count, startIndex + PlaytimePageSize);

                for (int idx = startIndex; idx < endIndex; idx++)
                {
                    PlaytimeEntry entry = entries[idx];
                    int row = idx - startIndex;
                    int y = 188 + row * 36;
                    bool isSelf = entry.UserId == player.userID;

                    Box(ui, win, isSelf ? UiRowSelf : (row % 2 == 0 ? UiRowA : UiRowB), 20, y, 940, 32);
                    if (idx == 0)
                    {
                        Box(ui, win, UiGoldBar, 20, y, 3, 32);
                    }
                    else if (entry.Online)
                    {
                        Box(ui, win, UiGreen, 20, y, 3, 32);
                    }
                    else if (isSelf)
                    {
                        Box(ui, win, UiBlue, 20, y, 3, 32);
                    }

                    string rankColor = idx == 0 ? UiGoldText : (idx == 1 ? UiSilverText : (idx == 2 ? UiBronzeText : UiMuted));
                    Label(ui, win, "#" + (idx + 1).ToString(CultureInfo.InvariantCulture), 13, 34, y, 54, 32, rankColor);

                    string nameText = entry.IsAdmin
                        ? entry.Name + " <color=#e5bd68>[OP]</color>"
                        : entry.Name;
                    Label(ui, win, nameText, 13, 94, y, 250, 32, isSelf ? UiGoldText : UiTitle);

                    if (entry.Online)
                    {
                        Box(ui, win, UiGreen, 356, y + 6, 64, 20);
                        Label(ui, win, Text(player, "StatusOnline"), 11, 356, y + 6, 64, 20, UiGreenText, TextAnchor.MiddleCenter);
                    }
                    else
                    {
                        Label(ui, win, Text(player, "StatusOffline"), 11, 350, y, 76, 32, UiMuted, TextAnchor.MiddleCenter);
                    }

                    Label(ui, win, FormatDuration(entry.Seconds, activeLang), 13, 440, y, 128, 32, entry.Online ? UiTitle : UiText);

                    // Proportional progress bar relative to #1
                    Box(ui, win, UiWell, 574, y + 11, 164, 10);
                    if (entry.Seconds > 0)
                    {
                        int fillW = Math.Max(4, (int)Math.Round(164.0 * entry.Seconds / leaderSeconds));
                        if (fillW > 164) fillW = 164;
                        Box(ui, win, entry.Online ? UiGreen : UiGoldBar, 574, y + 11, fillW, 10);
                    }

                    string activityText = entry.Online
                        ? "<color=#e0f5bd>" + Text(player, "SessionTime", FormatDuration(entry.SessionSeconds, activeLang)) + "</color>"
                        : FormatLastSeen(player, entry.LastSeenUtc, nowUnix);
                    Label(ui, win, activityText, 12, 750, y, 196, 32, UiMuted, TextAnchor.MiddleRight);
                }
            }

            // Bottom pinned "My Playtime" strip (y=556..592)
            PlayerData selfRec = GetOrCreatePlayer(player.userID);
            long selfDelta = GetLiveDeltaSeconds(player.userID, true, now);
            long selfWipe = Math.Min(MaxScore, selfRec.WipePlaytimeSeconds + selfDelta);
            long selfTotal = Math.Min(MaxScore, selfRec.TotalPlaytimeSeconds + selfDelta);
            int selfRank = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].UserId == player.userID)
                {
                    selfRank = i + 1;
                    break;
                }
            }

            Box(ui, win, UiWell, 20, 556, 940, 36);
            Box(ui, win, UiBlue, 20, 556, 3, 36);
            string rankStr = selfRank == 0 ? "—" : ("#" + selfRank.ToString(CultureInfo.InvariantCulture));
            string leftMine = isTotalScope
                ? Text(player, "MyPlaytimeTotal", FormatDuration(selfTotal, activeLang), rankStr)
                : Text(player, "MyPlaytimeWipe", FormatDuration(selfWipe, activeLang), rankStr);
            string rightOther = isTotalScope
                ? Text(player, "OtherScopeWipe", FormatDuration(selfWipe, activeLang))
                : Text(player, "OtherScopeTotal", FormatDuration(selfTotal, activeLang));
            Label(ui, win, leftMine, 13, 34, 556, 560, 36, UiTitle);
            Label(ui, win, rightOther, 12, 600, 556, 346, 36, UiGoldText, TextAnchor.MiddleRight);
        }

        private void DrawHistory(CuiElementContainer ui, string win, BasePlayer player, View view)
        {
            if (data.History.Count == 0)
            {
                Box(ui, win, UiCard, 20, 106, 940, 486);
                Label(ui, win, Text(player, "NoHistory"), 16, 40, 315, 900, 50, UiMuted, TextAnchor.MiddleCenter);
                return;
            }

            view.History = Math.Min(view.History, data.History.Count - 1);
            Archive old = data.History[view.History];

            // Header bar with wipe info & pager (y=106..150)
            Box(ui, win, UiWell, 20, 106, 940, 44);
            Label(ui, win, Text(player, "HistoryPage", view.History + 1, data.History.Count, settings.HistoryLimit), 13, 34, 108, 300, 22, UiGoldText);
            Label(ui, win, Text(player, "Wipe", DateLabel(old.Wipe)) + "   ·   " + Text(player, "Ended", DateLabel(old.EndedUtc)),
                11, 34, 128, 620, 20, UiMuted);

            if (view.History > 0)
            {
                Btn(ui, win, Text(player, "Prev"), "history " + (view.History - 1), 710, 114, 114, 28, UiBtn, UiText, 12);
            }
            if (view.History + 1 < data.History.Count)
            {
                Btn(ui, win, Text(player, "Next"), "history " + (view.History + 1), 834, 114, 114, 28, UiBtn, UiText, 12);
            }

            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                int y = 156 + i * 36;
                Champion champion;
                old.Champions.TryGetValue(id, out champion);

                Box(ui, win, i % 2 == 0 ? UiRowA : UiRowB, 20, y, 940, 32);
                if (champion != null) Box(ui, win, UiGoldBar, 20, y, 3, 32);

                Label(ui, win, Text(player, "Title." + id), 13, 34, y, 250, 32, UiTitle);
                Label(ui, win, champion == null ? Text(player, "NoLeader") : Plain(champion.Name), 13, 300, y, 390, 32,
                    champion == null ? UiMuted : UiGoldText);
                Label(ui, win, champion == null ? "—" : (Number(champion.Value) + " <color=#94948c>" + Text(player, "Unit." + id) + "</color>"),
                    13, 700, y, 246, 32, UiText, TextAnchor.MiddleRight);
            }
        }

        private string Language(ulong userId, string userIdString)
        {
            PlayerData record;
            if (data != null && data.Players.TryGetValue(userId, out record) && !string.IsNullOrEmpty(record.Language))
            {
                return record.Language;
            }

            string language = lang.GetLanguage(userIdString) ?? "en";
            if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                return "zh-CN";
            }
            if (language.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
            {
                return "ru";
            }
            return "en";
        }

        private string Message(string key, string language)
        {
            string result = lang.GetMessageByLanguage(key, this, language);
            return result == key ? lang.GetMessageByLanguage(key, this, "en") : result;
        }

        private string Text(BasePlayer player, string key, params object[] args)
        {
            string value = Message(key, Language(player.userID, player.UserIDString));
            return args.Length == 0 ? value : string.Format(CultureInfo.InvariantCulture, value, args);
        }

        private static string Plain(string value)
        {
            string result = PlainNameRegex.Replace(value ?? string.Empty, string.Empty);
            return result.Length > 24 ? result.Substring(0, 24) : result;
        }

        private static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

        private static string DateLabel(string iso)
        {
            DateTime date;
            return DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date)
                ? date.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "—";
        }

        private static void Box(CuiElementContainer ui, string parent, string color, int x, int y, int w, int h)
        {
            ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private static void Label(CuiElementContainer ui, string parent, string text, int size, int x, int y, int w, int h,
            string color = UiText, TextAnchor align = TextAnchor.MiddleLeft)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = align, Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private static void Btn(CuiElementContainer ui, string parent, string text, string action, int x, int y, int w, int h,
            string bgColor, string textColor, int size)
        {
            ui.Add(new CuiButton
            {
                Button = { Command = "wipetitles.ui " + action, Color = bgColor },
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter, Color = textColor },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        #endregion
    }
}
