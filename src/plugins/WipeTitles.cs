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
        private static readonly string[] Tabs = { "stats", "titles", "ranking", "history" };
        private static readonly HashSet<string> ValidTabs = new HashSet<string>(Tabs, StringComparer.Ordinal);

        private static readonly Regex HexColorRegex = new Regex("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);
        private static readonly Regex ChatFormatRegex = new Regex(@"\[(?:\#[0-9A-Fa-f]{6}|\+\d+|/\+|/\#)\]|<[^>]*>", RegexOptions.Compiled);
        private static readonly Regex PlainNameRegex = new Regex(@"<[^>]*>|\[[^\]]*\]|[\p{Cc}\p{Cf}]", RegexOptions.Compiled);

        private static WipeTitles instance;

        #region Models

        private sealed class Settings
        {
            public bool Enabled = true;
            public bool ExcludeAdmins = true;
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
            public int History;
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
                ["Heading"] = "Wipe Statistics & Titles",
                ["stats"] = "My statistics",
                ["titles"] = "My titles",
                ["ranking"] = "Leaderboard",
                ["history"] = "Past champions",
                ["Close"] = "Close",
                ["Refresh"] = "Refresh",
                ["Unavailable"] = "Statistics are currently unavailable.",
                ["NoHistory"] = "No archived wipes yet.",
                ["Rules"] = "Titles require the minimum. Ties: first to reach the score wins. One title can be worn.",
                ["Excluded"] = "This identity is excluded from new scores (admin / test account).",
                ["Score"] = "Score",
                ["Rank"] = "Rank",
                ["Leader"] = "Champion",
                ["Gap"] = "Needed",
                ["NoLeader"] = "Unclaimed",
                ["GapThreshold"] = "{0} to minimum",
                ["GapLeader"] = "{0} to overtake",
                ["Leading"] = "Champion",
                ["Wear"] = "Wear",
                ["Wearing"] = "Wearing",
                ["Locked"] = "Contending",
                ["Hide"] = "Hide title",
                ["Rejected"] = "You no longer hold that title. The panel has been refreshed.",
                ["Gained"] = "You are now [{0}]! Open /stats to wear your title.",
                ["Lost"] = "You have been overtaken for [{0}]. Any equipped copy has been removed.",
                ["Wipe"] = "Wipe started (UTC): {0}",
                ["Minimum"] = "Minimum: {0}",
                ["MyRank"] = "Your score: {0}   Rank: {1}",
                ["HistoryPage"] = "Archive {0}/{1} · up to {2} wipes retained",
                ["Prev"] = "Previous",
                ["Next"] = "Next",
                ["Ended"] = "Ended (UTC): {0}",
                ["Title.boar"] = "Boar King",
                ["Title.bear"] = "Bear Slayer",
                ["Title.wolf"] = "Wolfbane",
                ["Title.scientist"] = "Scientist Slayer",
                ["Title.barrel"] = "Barrel King",
                ["Title.wood"] = "Lumberjack King",
                ["Title.stones"] = "Stone King",
                ["Title.metal"] = "Iron Magnate",
                ["Title.sulfur"] = "Sulfur Magnate",
                ["Title.hemp"] = "Hemp Baron",
                ["Title.berry"] = "Berry Baron",
                ["Title.pumpkin"] = "Pumpkin King",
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
                ["Scope.boar"] = "Final blow on wild boars",
                ["Scope.bear"] = "Final blow on bears / polar bears",
                ["Scope.wolf"] = "Final blow on wild wolves",
                ["Scope.scientist"] = "Final blow on eligible hostile scientists",
                ["Scope.barrel"] = "World loot barrels destroyed",
                ["Scope.wood"] = "Manual wood gathering incl. pickups",
                ["Scope.stones"] = "Manual stone gathering incl. pickups",
                ["Scope.metal"] = "Manual metal ore incl. pickups",
                ["Scope.sulfur"] = "Manual sulfur ore incl. pickups",
                ["Scope.hemp"] = "Cultivated hemp yield, incl. aura",
                ["Scope.berry"] = "Cultivated berries, all colors, incl. aura",
                ["Scope.pumpkin"] = "Cultivated pumpkins, incl. aura"
            }, this, "en");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Heading"] = "本档统计与称号",
                ["stats"] = "我的统计",
                ["titles"] = "我的称号",
                ["ranking"] = "本档排行",
                ["history"] = "历届荣誉",
                ["Close"] = "关闭",
                ["Refresh"] = "刷新",
                ["Unavailable"] = "统计系统暂时不可用。",
                ["NoHistory"] = "暂时没有历史档期。",
                ["Rules"] = "达到门槛的榜首获得称号；同分先到者优先；同时只能佩戴一个。",
                ["Excluded"] = "当前身份不计入新增分数（管理员或测试账户）。",
                ["Score"] = "数量",
                ["Rank"] = "排名",
                ["Leader"] = "当前冠军",
                ["Gap"] = "还需",
                ["NoLeader"] = "虚位以待",
                ["GapThreshold"] = "距门槛 {0}",
                ["GapLeader"] = "超越需 {0}",
                ["Leading"] = "当前冠军",
                ["Wear"] = "佩戴",
                ["Wearing"] = "佩戴中",
                ["Locked"] = "争夺中",
                ["Hide"] = "隐藏称号",
                ["Rejected"] = "你已不再持有该称号，面板已刷新。",
                ["Gained"] = "你获得了 [{0}]！输入 /stats 选择佩戴。",
                ["Lost"] = "你的 [{0}] 已被超越；若正在佩戴，现已取消。",
                ["Wipe"] = "本档开始（UTC）：{0}",
                ["Minimum"] = "起榜门槛：{0}",
                ["MyRank"] = "我的数量：{0}   排名：{1}",
                ["HistoryPage"] = "历史 {0}/{1} · 最多保留 {2} 档",
                ["Prev"] = "上一档",
                ["Next"] = "下一档",
                ["Ended"] = "结束（UTC）：{0}",
                ["Title.boar"] = "野猪之王",
                ["Title.bear"] = "猎熊霸主",
                ["Title.wolf"] = "狼群克星",
                ["Title.scientist"] = "科学家克星",
                ["Title.barrel"] = "刨桶之王",
                ["Title.wood"] = "伐木之王",
                ["Title.stones"] = "采石之王",
                ["Title.metal"] = "铁矿大亨",
                ["Title.sulfur"] = "硫磺大亨",
                ["Title.hemp"] = "大麻大亨",
                ["Title.berry"] = "浆果大王",
                ["Title.pumpkin"] = "南瓜大王",
                ["Unit.boar"] = "头野猪",
                ["Unit.bear"] = "头熊",
                ["Unit.wolf"] = "头狼",
                ["Unit.scientist"] = "名科学家",
                ["Unit.barrel"] = "个桶",
                ["Unit.wood"] = "木材",
                ["Unit.stones"] = "石头",
                ["Unit.metal"] = "金属矿石",
                ["Unit.sulfur"] = "硫磺矿石",
                ["Unit.hemp"] = "布",
                ["Unit.berry"] = "浆果",
                ["Unit.pumpkin"] = "南瓜",
                ["Scope.boar"] = "对野生野猪的致死一击",
                ["Scope.bear"] = "对熊、北极熊的致死一击",
                ["Scope.wolf"] = "对野生狼的致死一击",
                ["Scope.scientist"] = "对符合规则的敌对科学家的致死一击",
                ["Scope.barrel"] = "打碎世界战利品桶",
                ["Scope.wood"] = "手动伐木与地面木材拾取",
                ["Scope.stones"] = "手动采石与地面石头拾取",
                ["Scope.metal"] = "手动采铁与地面矿石拾取",
                ["Scope.sulfur"] = "手动采硫与地面矿石拾取",
                ["Scope.hemp"] = "栽培大麻收获布，包含光环",
                ["Scope.berry"] = "栽培浆果各色成品合计，包含光环",
                ["Scope.pumpkin"] = "栽培南瓜收获成品，包含光环"
            }, this, "zh-CN");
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
                FlushIfDirty();
                RegisterChat();
                saveTimer = timer.Every(settings.SaveSeconds, FlushIfDirty);
            }
            catch (Exception ex)
            {
                FailClosed(ex);
            }
        }

        private void OnServerSave() => FlushIfDirty();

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
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null)
            {
                return;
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
                    (player.Language != string.Empty && player.Language != "en" && player.Language != "zh-CN"))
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
                    if (value != "zh-CN" && value != "en")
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

        private void Show(BasePlayer player, View view)
        {
            RenamePlayer(player.userID, Plain(player.displayName));

            var ui = new CuiElementContainer();
            CuiHelper.DestroyUi(player, Panel);

            ui.Add(new CuiPanel
            {
                Image = { Color = "0.065 0.08 0.10 0.98" },
                RectTransform =
                {
                    AnchorMin = "0.5 0.5",
                    AnchorMax = "0.5 0.5",
                    OffsetMin = "-500 -310",
                    OffsetMax = "500 310"
                },
                CursorEnabled = true
            }, "Overlay", Panel);

            Label(ui, Text(player, "Heading"), 23, 25, 561, 590, 39, "0.93 0.78 0.48 1");
            Button(ui, "中文", "language zh-CN", 700, 565, 65, 30);
            Button(ui, "EN", "language en", 773, 565, 55, 30);
            Button(ui, Text(player, "Close"), "close", 890, 565, 85, 30);

            for (int i = 0; i < Tabs.Length; i++)
            {
                string tab = Tabs[i];
                Button(ui, Text(player, tab), "tab " + tab, 25 + 242 * i, 512, 228, 36, view.Tab == tab);
            }

            Label(ui, Text(player, "Wipe", DateLabel(data.Wipe)), 12, 25, 477, 650, 25);
            Button(ui, Text(player, "Refresh"), "refresh", 880, 477, 95, 27);

            if (view.Tab == "stats")
            {
                DrawStats(ui, player);
            }
            else if (view.Tab == "titles")
            {
                DrawTitles(ui, player);
            }
            else if (view.Tab == "ranking")
            {
                DrawRanking(ui, player, view);
            }
            else
            {
                DrawHistory(ui, player, view);
            }

            Label(ui, Text(player, Eligible(player) ? "Rules" : "Excluded"), 12, 25, 12, 950, 28, "0.64 0.71 0.77 1");
            CuiHelper.AddUi(player, ui);
        }

        private void DrawStats(CuiElementContainer ui, BasePlayer player)
        {
            Label(ui, Text(player, "titles"), 13, 25, 442, 180, 26);
            Label(ui, Text(player, "Score"), 13, 205, 442, 195, 26);
            Label(ui, Text(player, "Rank"), 13, 410, 442, 70, 26);
            Label(ui, Text(player, "Leader"), 13, 490, 442, 240, 26);
            Label(ui, Text(player, "Gap"), 13, 735, 442, 240, 26);

            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                int y = 410 - 30 * i;
                long score = GetScore(player.userID, id);
                int rank = GetRank(player.userID, id);
                ulong leader;
                leaders.TryGetValue(id, out leader);

                Label(ui, Text(player, "Title." + id), 13, 25, y, 180, 28);
                Label(ui, Number(score) + " " + Text(player, "Unit." + id), 12, 205, y, 200, 28);
                Label(ui, rank == 0 ? "—" : rank.ToString(CultureInfo.InvariantCulture), 13, 410, y, 70, 28);
                Label(ui, leader == 0 ? Text(player, "NoLeader") : Plain(data.Players[leader].Name), 12, 490, y, 240, 28);

                string gap = leader == player.userID
                    ? Text(player, "Leading")
                    : leader == 0
                        ? Text(player, "GapThreshold", Number(Math.Max(0L, settings.Minimums[id] - score)))
                        : Text(player, "GapLeader", Number(GetScore(leader, id) - score + 1));

                Label(ui, gap, 12, 735, y, 240, 28);
            }
        }

        private void DrawTitles(CuiElementContainer ui, BasePlayer player)
        {
            Button(ui, Text(player, "Hide"), "wear none", 790, 440, 185, 28);
            PlayerData record = GetOrCreatePlayer(player.userID);

            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                int x = 25 + (i % 2) * 480;
                int y = 377 - (i / 2) * 63;
                bool owns = Owns(player.userID, id);
                bool wearing = record.Wearing == id;

                Label(ui, Text(player, "Title." + id), 15, x, y + 22, 280, 28,
                    owns ? "0.93 0.78 0.48 1" : "0.64 0.71 0.77 1");
                Label(ui, Text(player, "Scope." + id), 11, x, y, 355, 24);

                if (owns)
                {
                    Button(ui, Text(player, wearing ? "Wearing" : "Wear"), "wear " + id, x + 350, y + 17, 105, 29, wearing);
                }
                else
                {
                    Label(ui, Text(player, "Locked"), 12, x + 355, y + 17, 100, 29);
                }
            }
        }

        private void DrawRanking(CuiElementContainer ui, BasePlayer player, View view)
        {
            for (int i = 0; i < Ids.Length; i++)
            {
                Button(ui, Text(player, "Title." + Ids[i]), "metric " + Ids[i], 25, 430 - i * 31, 190, 27, view.Metric == Ids[i]);
            }

            string id = view.Metric;
            Label(ui, Text(player, "Title." + id), 20, 240, 428, 380, 33, "0.93 0.78 0.48 1");
            Label(ui, Text(player, "Minimum", Number(settings.Minimums[id])), 12, 670, 428, 300, 33);
            Label(ui, Text(player, "Scope." + id), 12, 240, 397, 700, 25);

            List<ulong> top = GetTopRanked(id, 10);
            for (int i = 0; i < top.Count; i++)
            {
                ulong userId = top[i];
                int y = 362 - i * 28;
                Label(ui, (i + 1).ToString(CultureInfo.InvariantCulture), 14, 240, y, 50, 27);
                Label(ui, Plain(data.Players[userId].Name), 14, 295, y, 375, 27);
                Label(ui, Number(GetScore(userId, id)) + " " + Text(player, "Unit." + id), 13, 685, y, 290, 27);
            }

            int rank = GetRank(player.userID, id);
            Label(ui, Text(player, "MyRank", Number(GetScore(player.userID, id)),
                rank == 0 ? "—" : rank.ToString(CultureInfo.InvariantCulture)), 14, 240, 54, 730, 28);
        }

        private void DrawHistory(CuiElementContainer ui, BasePlayer player, View view)
        {
            if (data.History.Count == 0)
            {
                Label(ui, Text(player, "NoHistory"), 18, 25, 350, 950, 50);
                return;
            }

            view.History = Math.Min(view.History, data.History.Count - 1);
            Archive old = data.History[view.History];

            Label(ui, Text(player, "HistoryPage", view.History + 1, data.History.Count, settings.HistoryLimit), 14, 25, 438, 570, 30);
            if (view.History > 0)
            {
                Button(ui, Text(player, "Prev"), "history " + (view.History - 1), 690, 438, 130, 28);
            }
            if (view.History + 1 < data.History.Count)
            {
                Button(ui, Text(player, "Next"), "history " + (view.History + 1), 840, 438, 130, 28);
            }

            Label(ui, Text(player, "Wipe", DateLabel(old.Wipe)) + "    " + Text(player, "Ended", DateLabel(old.EndedUtc)),
                12, 25, 406, 950, 27);

            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                int y = 374 - i * 28;
                Champion champion;
                old.Champions.TryGetValue(id, out champion);

                Label(ui, Text(player, "Title." + id), 13, 25, y, 265, 27);
                Label(ui, champion == null ? Text(player, "NoLeader") : Plain(champion.Name), 13, 315, y, 390, 27);
                Label(ui, champion == null ? "—" : Number(champion.Value), 13, 730, y, 245, 27);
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
            return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en";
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

        private static void Label(CuiElementContainer ui, string text, int size, int x, int y, int width, int height, string color = "0.9 0.93 0.96 1")
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleLeft, Color = color },
                RectTransform =
                {
                    AnchorMin = "0 0",
                    AnchorMax = "0 0",
                    OffsetMin = x + " " + y,
                    OffsetMax = (x + width) + " " + (y + height)
                }
            }, Panel);
        }

        private static void Button(CuiElementContainer ui, string text, string action, int x, int y, int width, int height, bool selected = false)
        {
            ui.Add(new CuiButton
            {
                Button =
                {
                    Command = "wipetitles.ui " + action,
                    Color = selected ? "0.36 0.28 0.14 1" : "0.15 0.19 0.24 1"
                },
                Text = { Text = text, FontSize = 13, Align = TextAnchor.MiddleCenter },
                RectTransform =
                {
                    AnchorMin = "0 0",
                    AnchorMax = "0 0",
                    OffsetMin = x + " " + y,
                    OffsetMax = (x + width) + " " + (y + height)
                }
            }, Panel);
        }

        #endregion
    }
}
