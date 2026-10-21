using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Wipe Titles", "OWALabuy", "0.1.2")]
    [Description("Per-wipe PVE statistics, localized champion titles and a personal panel.")]
    public class WipeTitles : RustPlugin
    {
        [PluginReference] private Plugin BetterChat;
        private const string Panel = "WipeTitles.Panel";
        private const string ExcludePermission = "wipetitles.exclude";
        private const long MaxScore = 9000000000000000L;
        private static readonly string[] Ids = { "boar", "bear", "wolf", "scientist", "barrel", "wood", "stones", "metal", "sulfur", "hemp", "berry", "pumpkin" };

        #region Domain
        // Pure state and ranking rules, also exercised by tools/test-wipe-titles.py.
        private sealed class Score
        {
            public long Value;
            public long Order;
        }

        private sealed class PlayerData
        {
            public string Name = "";
            public string Language = "";
            public string Wearing = "";
            public Dictionary<string, Score> Scores = new Dictionary<string, Score>();
        }

        private sealed class Champion
        {
            public ulong PlayerId;
            public string Name = "";
            public long Value;
        }

        private sealed class Archive
        {
            public string Wipe = "";
            public string EndedUtc = "";
            public Dictionary<string, Champion> Champions = new Dictionary<string, Champion>();
        }

        private sealed class SavedData
        {
            public int Version = 1;
            public string Wipe = "";
            public long Sequence;
            public Dictionary<ulong, PlayerData> Players = new Dictionary<ulong, PlayerData>();
            public List<Archive> History = new List<Archive>();
            public HashSet<ulong> ExcludedEntities = new HashSet<ulong>();
        }

        private sealed class Ledger
        {
            public readonly SavedData Data;
            public readonly Dictionary<string, long> Minimums;
            public readonly Dictionary<string, ulong> Leaders = new Dictionary<string, ulong>();

            private readonly struct RankingRow
            {
                public readonly ulong Player;
                public readonly long Value, Order;
                public RankingRow(ulong player, long value, long order) { Player = player; Value = value; Order = order; }
            }
            private static readonly IComparer<RankingRow> RankingOrder = Comparer<RankingRow>.Create((a, b) =>
            {
                int value = b.Value.CompareTo(a.Value); if (value != 0) return value;
                int order = a.Order.CompareTo(b.Order); return order != 0 ? order : a.Player.CompareTo(b.Player);
            });
            private readonly Dictionary<string, SortedSet<RankingRow>> rankings = new Dictionary<string, SortedSet<RankingRow>>(StringComparer.Ordinal);

            public Ledger(SavedData data, Dictionary<string, long> minimums)
            {
                Validate(data);
                Data = data;
                Minimums = minimums;
                foreach (string id in Ids) rankings.Add(id, new SortedSet<RankingRow>(RankingOrder));
                foreach (var player in Data.Players)
                    foreach (var score in player.Value.Scores)
                        rankings[score.Key].Add(new RankingRow(player.Key, score.Value.Value, score.Value.Order));
                foreach (string id in Ids)
                {
                    ulong winner = rankings[id].Count == 0 ? 0 : rankings[id].Min.Player;
                    if (winner != 0 && Value(winner, id) >= Minimums[id]) Leaders[id] = winner;
                }
                foreach (var pair in Data.Players)
                    if (!Owns(pair.Key, pair.Value.Wearing)) pair.Value.Wearing = "";
            }

            public static void Validate(SavedData data)
            {
                if (data == null || data.Version != 1 || data.Wipe == null || data.Sequence < 0 ||
                    data.Players == null || data.History == null || data.ExcludedEntities == null)
                    throw new InvalidDataException("Invalid WipeTitles state/version.");
                foreach (var pair in data.Players)
                {
                    PlayerData player = pair.Value;
                    if (pair.Key == 0 || player == null || player.Name == null || player.Language == null ||
                        player.Wearing == null || player.Scores == null ||
                        (player.Language != "" && player.Language != "en" && player.Language != "zh-CN"))
                        throw new InvalidDataException("Invalid player record.");
                    foreach (var score in player.Scores)
                        if (!Ids.Contains(score.Key) || score.Value == null || score.Value.Value < 1 || score.Value.Value > MaxScore ||
                            score.Value.Order < 1 || score.Value.Order > data.Sequence)
                            throw new InvalidDataException("Invalid score record.");
                }
                if (data.Wipe == "" && (data.Sequence != 0 || data.History.Count != 0 || data.Players.Values.Any(p => p.Scores.Count != 0)))
                    throw new InvalidDataException("Scores exist without a wipe identity.");
                var wipes = new HashSet<string>();
                foreach (Archive old in data.History)
                {
                    if (old == null || string.IsNullOrEmpty(old.Wipe) || old.Wipe == data.Wipe ||
                        !wipes.Add(old.Wipe) || old.EndedUtc == null || old.Champions == null)
                        throw new InvalidDataException("Invalid archive.");
                    foreach (var entry in old.Champions)
                        if (!Ids.Contains(entry.Key) || entry.Value == null || entry.Value.PlayerId == 0 ||
                            entry.Value.Name == null || entry.Value.Value < 1 || entry.Value.Value > MaxScore)
                            throw new InvalidDataException("Invalid champion record.");
                }
            }

            public PlayerData Player(ulong playerId)
            {
                PlayerData player;
                if (!Data.Players.TryGetValue(playerId, out player))
                    Data.Players[playerId] = player = new PlayerData();
                return player;
            }

            public long Value(ulong playerId, string id)
            {
                PlayerData player;
                Score score;
                return Data.Players.TryGetValue(playerId, out player) && player.Scores.TryGetValue(id, out score) ? score.Value : 0;
            }

            public List<ulong> Ranked(string id, int limit = int.MaxValue)
            {
                return rankings.TryGetValue(id, out var ranking) ? ranking.Take(Math.Max(0, limit)).Select(row => row.Player).ToList() : new List<ulong>();
            }

            public int RankOf(ulong playerId, string id)
            {
                if (!rankings.TryGetValue(id, out var ranking) || !Data.Players.TryGetValue(playerId, out var player) || !player.Scores.TryGetValue(id, out var score)) return 0;
                var row = new RankingRow(playerId, score.Value, score.Order);
                return ranking.GetViewBetween(new RankingRow(0, long.MaxValue, 0), row).Count;
            }

            public bool Owns(ulong playerId, string id)
            {
                ulong leader;
                return !string.IsNullOrEmpty(id) && Leaders.TryGetValue(id, out leader) && leader == playerId;
            }

            public bool Wear(ulong playerId, string id)
            {
                if (id != "" && !Owns(playerId, id)) return false;
                Player(playerId).Wearing = id;
                return true;
            }

            public bool Add(ulong playerId, string name, string id, long amount)
            {
                if (playerId == 0 || !Minimums.ContainsKey(id) || !rankings.ContainsKey(id) || amount <= 0 || Data.Sequence == long.MaxValue) return false;
                PlayerData player = Player(playerId);
                Score score;
                if (!player.Scores.TryGetValue(id, out score)) score = new Score();
                long next = score.Value + Math.Min(amount, MaxScore - score.Value);
                if (next == score.Value) return false;
                rankings[id].Remove(new RankingRow(playerId, score.Value, score.Order));
                player.Name = name ?? "";
                score.Value = next;
                score.Order = ++Data.Sequence;
                player.Scores[id] = score;
                rankings[id].Add(new RankingRow(playerId, score.Value, score.Order));
                ulong old;
                Leaders.TryGetValue(id, out old);
                if (next >= Minimums[id] && (old == 0 || next > Value(old, id)))
                {
                    Leaders[id] = playerId;
                    if (old != 0 && old != playerId && Data.Players[old].Wearing == id)
                        Data.Players[old].Wearing = "";
                }
                return true;
            }

            private static bool SameWipe(string previous, string next)
            {
                if (previous == next) return true;
                DateTimeOffset previousDate, nextDate;
                // SaveCreatedTime loses fractional seconds when restored from a Rust save.
                // Preserve the stored identifier and all progress for the same UTC second.
                return DateTimeOffset.TryParse(previous, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out previousDate) &&
                    DateTimeOffset.TryParse(next, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out nextDate) &&
                    previousDate.UtcDateTime.Ticks / TimeSpan.TicksPerSecond == nextDate.UtcDateTime.Ticks / TimeSpan.TicksPerSecond;
            }

            public bool Rotate(string wipe, string endedUtc, int keep)
            {
                if (string.IsNullOrEmpty(wipe)) throw new InvalidDataException("Missing wipe identity.");
                if (SameWipe(Data.Wipe, wipe)) return false;
                // Loading an old server save is not a new season. Require an operator to investigate.
                DateTime previousDate, nextDate;
                if (DateTime.TryParse(Data.Wipe, out previousDate) && DateTime.TryParse(wipe, out nextDate) && nextDate < previousDate)
                    throw new InvalidDataException("Older server save restored.");
                if (Data.History.Any(h => SameWipe(h.Wipe, wipe))) throw new InvalidDataException("Previously archived save restored.");
                if (Data.Wipe != "")
                {
                    var archive = new Archive { Wipe = Data.Wipe, EndedUtc = endedUtc };
                    foreach (var leader in Leaders)
                        archive.Champions[leader.Key] = new Champion { PlayerId = leader.Value,
                            Name = Data.Players[leader.Value].Name, Value = Value(leader.Value, leader.Key) };
                    Data.History.Insert(0, archive);
                }
                if (Data.History.Count > keep) Data.History.RemoveRange(keep, Data.History.Count - keep);
                foreach (PlayerData player in Data.Players.Values)
                {
                    player.Scores.Clear();
                    player.Wearing = "";
                }
                Leaders.Clear();
                foreach (var ranking in rankings.Values) ranking.Clear();
                Data.ExcludedEntities.Clear();
                Data.Sequence = 0;
                Data.Wipe = wipe;
                return true;
            }
        }
        private static SavedData ReadState(string path)
        {
            if (!File.Exists(path))
            {
                if (File.Exists(path + ".bak") || File.Exists(path + ".tmp"))
                    throw new InvalidDataException("Main data file missing while recovery files exist.");
                return new SavedData();
            }
            JObject json;
            // Keep ISO wipe identifiers as exact strings; JObject's default date parsing can rewrite them.
            using (var reader = new JsonTextReader(new StringReader(File.ReadAllText(path))) { DateParseHandling = DateParseHandling.None })
                json = JObject.Load(reader);
            foreach (string key in new[] { "Version", "Wipe", "Sequence", "Players", "History", "ExcludedEntities" })
                if (json[key] == null) throw new InvalidDataException("Missing data field: " + key);
            var data = json.ToObject<SavedData>();
            Ledger.Validate(data);
            return data;
        }

        private static void WriteState(string path, SavedData data)
        {
            Ledger.Validate(data);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string json = JsonConvert.SerializeObject(data, Formatting.Indented);
            using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(path + ".tmp", path, path + ".bak");
            else File.Move(path + ".tmp", path);
        }
        #endregion

        private sealed class Settings
        {
            public bool Enabled = true;
            public bool ExcludeAdmins = true;
            public int SaveSeconds = 60;
            public int HistoryLimit = 12;
            public string TitleColor = "#E5BD68";
            public List<string> OrdinaryLabels = new List<string> { "[玩家]", "[Player]" };
            public Dictionary<string, long> Minimums = new Dictionary<string, long>
            {
                ["boar"] = 10, ["bear"] = 10, ["wolf"] = 10, ["scientist"] = 25, ["barrel"] = 50,
                ["wood"] = 10000, ["stones"] = 10000, ["metal"] = 5000, ["sulfur"] = 5000,
                ["hemp"] = 1000, ["berry"] = 500, ["pumpkin"] = 100
            };
            public Dictionary<string, string> KillPrefabs = new Dictionary<string, string>
            {
                ["boar"] = "boar", ["bear"] = "bear", ["polarbear"] = "bear", ["wolf"] = "wolf", ["wolf2"] = "wolf",
                ["scientistnpc_roam"] = "scientist", ["scientistnpc_roamtethered"] = "scientist",
                ["scientistnpc_cargo"] = "scientist", ["scientistnpc_cargo_turret_any"] = "scientist",
                ["scientistnpc_cargo_turret_lr300"] = "scientist", ["scientistnpc_ch47_gunner"] = "scientist",
                ["scientistnpc_full_any"] = "scientist", ["scientistnpc_full_lr300"] = "scientist",
                ["scientistnpc_full_mp5"] = "scientist", ["scientistnpc_full_pistol"] = "scientist",
                ["scientistnpc_full_shotgun"] = "scientist", ["scientistnpc_heavy"] = "scientist",
                ["scientistnpc_oilrig"] = "scientist", ["scientistnpc_patrol"] = "scientist",
                ["loot-barrel-1"] = "barrel", ["loot-barrel-2"] = "barrel",
                ["loot_barrel_1"] = "barrel", ["loot_barrel_2"] = "barrel", ["oil_barrel"] = "barrel"
            };
        }

        private Settings settings;
        private Ledger ledger;
        private bool ready;
        private string dataPath;
        private readonly HashSet<ulong> countedDeaths = new HashSet<ulong>();
        private readonly Dictionary<ulong, View> views = new Dictionary<ulong, View>();
        private readonly Dictionary<ulong, float> nextRequest = new Dictionary<ulong, float>();
        private sealed class View { public string Tab = "stats"; public string Metric = "boar"; public int History; }

        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>();
                if (settings == null || settings.SaveSeconds < 10 || settings.SaveSeconds > 600 ||
                    settings.HistoryLimit < 1 || settings.HistoryLimit > 100 || settings.Minimums == null ||
                    settings.Minimums.Count != Ids.Length || Ids.Any(id => !settings.Minimums.ContainsKey(id) ||
                        settings.Minimums[id] < 1 || settings.Minimums[id] > MaxScore) ||
                    settings.TitleColor == null || !Regex.IsMatch(settings.TitleColor, "^#[0-9A-Fa-f]{6}$") ||
                    settings.OrdinaryLabels == null || settings.OrdinaryLabels.Any(s => string.IsNullOrEmpty(s)) ||
                    settings.KillPrefabs == null || settings.KillPrefabs.Any(p => string.IsNullOrWhiteSpace(p.Key) ||
                        !new[] { "boar", "bear", "wolf", "scientist", "barrel" }.Contains(p.Value)))
                    throw new InvalidDataException("Invalid settings.");
            }
            catch (Exception ex)
            {
                settings = new Settings { Enabled = false };
                PrintError("WipeTitles config rejected; disabled without overwriting it: " + ex.Message);
            }
        }

        private void Init()
        {
            permission.RegisterPermission(ExcludePermission, this);
            dataPath = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
        }

        private void OnServerInitialized()
        {
            if (!settings.Enabled) return;
            try
            {
                SavedData data = ReadState(dataPath);
                ledger = new Ledger(data, settings.Minimums);
                ledger.Rotate(CurrentWipe(), DateTime.UtcNow.ToString("o"), settings.HistoryLimit);
                InstallGatherObserver();
                ready = true;
                if (!SaveData()) return;
                RegisterChat();
                timer.Every(settings.SaveSeconds, () => SaveData());
            }
            catch (Exception ex) { FailClosed(ex); }
        }

        private static string CurrentWipe()
        {
            if (SaveRestore.SaveCreatedTime == default(DateTime)) throw new InvalidDataException("Server save time unavailable.");
            return SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }

        private void FailClosed(Exception ex)
        {
            ready = false;
            foreach (BasePlayer player in BasePlayer.activePlayerList) CuiHelper.DestroyUi(player, Panel);
            views.Clear();
            PrintError("WipeTitles stopped; data retained for operator recovery: " + ex.Message);
        }

        private bool SaveData()
        {
            if (!ready || ledger == null) return false;
            try
            {
                WriteState(dataPath, ledger.Data);
                return true;
            }
            catch (Exception ex) { FailClosed(ex); return false; }
        }

        private void OnServerSave() => SaveData();
        private void OnNewSave(string filename)
        {
            // At boot, OnServerInitialized reads the final save identity. Do not rotate twice.
            if (!ready) return;
            NextTick(() =>
            {
                if (!ready) return;
                try { if (ledger.Rotate(CurrentWipe(), DateTime.UtcNow.ToString("o"), settings.HistoryLimit)) SaveData(); }
                catch (Exception ex) { FailClosed(ex); }
                countedDeaths.Clear();
                foreach (BasePlayer player in BasePlayer.activePlayerList) CuiHelper.DestroyUi(player, Panel);
                views.Clear();
            });
        }
        private void Unload()
        {
            SaveData();
            ready = false;
            gatherPatch?.UnpatchAll("local.WipeTitles.gather");
            instance = null;
            foreach (BasePlayer player in BasePlayer.activePlayerList) CuiHelper.DestroyUi(player, Panel);
        }
        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            views.Remove(player.userID);
            nextRequest.Remove(player.userID);
            CuiHelper.DestroyUi(player, Panel);
        }

        private bool Eligible(BasePlayer player)
        {
            return ready && player != null && !player.IsNpc && player.userID.IsSteamId() && player.IsConnected &&
                (!settings.ExcludeAdmins || (!player.IsAdmin && player.net?.connection?.authLevel == 0)) &&
                !permission.UserHasPermission(player.UserIDString, ExcludePermission);
        }

        private void Record(BasePlayer player, string id, long amount)
        {
            if (!Eligible(player)) return;
            ulong old;
            ledger.Leaders.TryGetValue(id, out old);
            if (!ledger.Add(player.userID, Plain(player.displayName), id, amount)) return;
            ulong current;
            ledger.Leaders.TryGetValue(id, out current);
            if (current == old) return;
            Notify(current, "Gained", id);
            if (old != 0) Notify(old, "Lost", id);
        }

        private void Notify(ulong playerId, string message, string id)
        {
            BasePlayer player = BasePlayer.FindByID(playerId);
            if (player != null && player.IsConnected) SendReply(player, Text(player, message, Text(player, "Title." + id)));
        }

        // Persisted per-wipe exclusion for admin/test/third-party spawners. Call before making the entity available.
        private bool API_ExcludeEntity(BaseEntity entity)
        {
            if (!ready || entity?.net == null) return false;
            ledger.Data.ExcludedEntities.Add(entity.net.ID.Value);
            return SaveData();
        }

        private bool CountEntity(BaseEntity entity)
        {
            return ready && entity != null && entity.net != null && entity.OwnerID == 0 &&
                !ledger.Data.ExcludedEntities.Contains(entity.net.ID.Value) &&
                !Equals(Interface.CallHook("CanWipeTitlesCountEntity", entity), false);
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (!CountEntity(entity)) return;
            string metric;
            if (!settings.KillPrefabs.TryGetValue(entity.ShortPrefabName, out metric)) return;
            // Whitelisted names alone must never turn real-player deaths into NPC kills.
            BasePlayer victim = entity as BasePlayer;
            if (victim != null && !victim.IsNpc) return;
            BasePlayer killer = info?.InitiatorPlayer;
            if (!Eligible(killer) || !countedDeaths.Add(entity.net.ID.Value)) return;
            Record(killer, metric, 1);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong entityId = entity.net.ID.Value;
            if (!countedDeaths.Contains(entityId) && (!ready || !ledger.Data.ExcludedEntities.Contains(entityId))) return;
            // Retain for the rest of this frame, so nested death callbacks cannot score twice.
            NextTick(() => { countedDeaths.Remove(entityId); if (ready) ledger.Data.ExcludedEntities.Remove(entityId); });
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

        // No inventory-transfer hook is registered.
        // Observe the game's amount at its source-aware gather event, before stack splitting / merging.
        // A single event covers manual harvest and PlantAura.PickFruit, including existing yield modifiers.
        // Ordinary inventory transfers, shops and reward grants never invoke this source event.
        private HarmonyLib.Harmony gatherPatch;
        private static WipeTitles instance;
        private void InstallGatherObserver()
        {
            var target = HarmonyLib.AccessTools.Method(typeof(Facepunch.Rust.Analytics.Azure), "OnGatherItem",
                new[] { typeof(string), typeof(int), typeof(BaseEntity), typeof(BasePlayer), typeof(AttackEntity) });
            if (target == null) throw new MissingMethodException("Source-aware OnGatherItem signature changed; refusing partial statistics.");
            instance = this;
            gatherPatch = new HarmonyLib.Harmony("local.WipeTitles.gather");
            gatherPatch.Patch(target, prefix: new HarmonyLib.HarmonyMethod(typeof(WipeTitles), nameof(GatherObserved)));
        }

        private static void GatherObserved(string __0, int __1, BaseEntity __2, BasePlayer __3)
        {
            if (instance == null || !instance.ready) return;
            try { instance.ObserveGather(__0, __1, __2, __3); }
            catch (Exception ex) { instance.FailClosed(ex); }
        }

        private void ObserveGather(string shortname, int amount, BaseEntity source, BasePlayer player)
        {
            if (!Eligible(player) || source == null || source.net == null || amount <= 0 ||
                ledger.Data.ExcludedEntities.Contains(source.net.ID.Value) ||
                Equals(Interface.CallHook("CanWipeTitlesCountEntity", source), false)) return;
            GrowableEntity crop = source as GrowableEntity;
            if (crop != null)
            {
                if (crop.OwnerID == 0 && !(crop.GetParentEntity() is PlanterBox)) return;
                string metric = CropMetric(shortname);
                if (metric != null) Record(player, metric, amount);
                return;
            }
            if (source.OwnerID != 0 || !(source is TreeEntity || source is OreResourceEntity || source is CollectibleEntity)) return;
            string resource = ResourceMetric(shortname);
            if (resource != null) Record(player, resource, amount);
        }

        private static string CropMetric(string shortname)
        {
            switch (shortname)
            {
                case "cloth": return "hemp";
                case "pumpkin": return "pumpkin";
                case "black.berry": case "blue.berry": case "green.berry":
                case "red.berry": case "white.berry": case "yellow.berry": return "berry";
                default: return null;
            }
        }

        private void RegisterChat()
        {
            if (ready && BetterChat != null)
                BetterChat.Call("API_RegisterThirdPartyTitle", this, new Func<IPlayer, string>(ChatTitle));
        }
        private void OnPluginLoaded(Plugin plugin) { if (plugin.Name == "BetterChat") NextTick(RegisterChat); }
        private string ChatTitle(IPlayer player)
        {
            if (!ready || player == null) return "";
            ulong userId;
            PlayerData record;
            if (!ulong.TryParse(player.Id, out userId) || !ledger.Data.Players.TryGetValue(userId, out record) ||
                !ledger.Owns(userId, record.Wearing)) return "";
            string language = Language(userId, player.Id);
            return "[" + settings.TitleColor + "][" + Message("Title." + record.Wearing, language) + "][/#]";
        }
        private object OnBetterChat(Dictionary<string, object> message)
        {
            if (!ready || message == null) return null;
            object value;
            var player = message.TryGetValue("Player", out value) ? value as IPlayer : null;
            if (player == null || player.IsAdmin || string.IsNullOrEmpty(ChatTitle(player))) return null;
            var titles = message.TryGetValue("Titles", out value) ? value as List<string> : null;
            if (titles == null) return null;
            titles.RemoveAll(t => settings.OrdinaryLabels.Contains(StripChatFormatting(t)));
            return message;
        }
        private static string StripChatFormatting(string value)
        {
            return Regex.Replace(value ?? "", @"\[(?:\#[0-9A-Fa-f]{6}|\+\d+|/\+|/\#)\]|<[^>]*>", "");
        }

        private string Language(ulong userId, string userIdString)
        {
            PlayerData record;
            if (ledger != null && ledger.Data.Players.TryGetValue(userId, out record) && record.Language != "") return record.Language;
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
            string result = Regex.Replace(value ?? "", @"<[^>]*>|\[[^\]]*\]|[\p{Cc}\p{Cf}]", "");
            return result.Length > 24 ? result.Substring(0, 24) : result;
        }
        private static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Heading"] = "Wipe Statistics & Titles", ["stats"] = "My statistics", ["titles"] = "My titles",
                ["ranking"] = "Leaderboard", ["history"] = "Past champions", ["Close"] = "Close", ["Refresh"] = "Refresh",
                ["Unavailable"] = "Statistics are currently unavailable.", ["NoHistory"] = "No archived wipes yet.",
                ["Rules"] = "Titles require the minimum. Ties: first to reach the score wins. One title can be worn.",
                ["Excluded"] = "This identity is excluded from new scores (admin / test account).",
                ["Score"] = "Score", ["Rank"] = "Rank", ["Leader"] = "Champion", ["Gap"] = "Needed",
                ["NoLeader"] = "Unclaimed", ["GapThreshold"] = "{0} to minimum", ["GapLeader"] = "{0} to overtake",
                ["Leading"] = "Champion", ["Wear"] = "Wear", ["Wearing"] = "Wearing", ["Locked"] = "Contending",
                ["Hide"] = "Hide title", ["Rejected"] = "You no longer hold that title. The panel has been refreshed.",
                ["Gained"] = "You are now [{0}]! Open /stats to wear your title.",
                ["Lost"] = "You have been overtaken for [{0}]. Any equipped copy has been removed.",
                ["Wipe"] = "Wipe started (UTC): {0}", ["Minimum"] = "Minimum: {0}",
                ["MyRank"] = "Your score: {0}   Rank: {1}", ["HistoryPage"] = "Archive {0}/{1} · up to {2} wipes retained",
                ["Prev"] = "Previous", ["Next"] = "Next", ["Ended"] = "Ended (UTC): {0}",
                ["Title.boar"] = "Boar King", ["Title.bear"] = "Bear Slayer", ["Title.wolf"] = "Wolfbane",
                ["Title.scientist"] = "Scientist Slayer", ["Title.barrel"] = "Barrel King",
                ["Title.wood"] = "Lumberjack King", ["Title.stones"] = "Stone King", ["Title.metal"] = "Iron Magnate",
                ["Title.sulfur"] = "Sulfur Magnate", ["Title.hemp"] = "Hemp Baron", ["Title.berry"] = "Berry Baron",
                ["Title.pumpkin"] = "Pumpkin King",
                ["Unit.boar"] = "boars", ["Unit.bear"] = "bears", ["Unit.wolf"] = "wolves", ["Unit.scientist"] = "scientists",
                ["Unit.barrel"] = "barrels", ["Unit.wood"] = "wood", ["Unit.stones"] = "stones",
                ["Unit.metal"] = "metal ore", ["Unit.sulfur"] = "sulfur ore", ["Unit.hemp"] = "cloth",
                ["Unit.berry"] = "berries", ["Unit.pumpkin"] = "pumpkins",
                ["Scope.boar"] = "Final blow on wild boars", ["Scope.bear"] = "Final blow on bears / polar bears",
                ["Scope.wolf"] = "Final blow on wild wolves", ["Scope.scientist"] = "Final blow on eligible hostile scientists",
                ["Scope.barrel"] = "World loot barrels destroyed", ["Scope.wood"] = "Manual wood gathering incl. pickups",
                ["Scope.stones"] = "Manual stone gathering incl. pickups", ["Scope.metal"] = "Manual metal ore incl. pickups",
                ["Scope.sulfur"] = "Manual sulfur ore incl. pickups", ["Scope.hemp"] = "Cultivated hemp yield, incl. aura",
                ["Scope.berry"] = "Cultivated berries, all colors, incl. aura", ["Scope.pumpkin"] = "Cultivated pumpkins, incl. aura"
            }, this, "en");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Heading"] = "本档统计与称号", ["stats"] = "我的统计", ["titles"] = "我的称号",
                ["ranking"] = "本档排行", ["history"] = "历届荣誉", ["Close"] = "关闭", ["Refresh"] = "刷新",
                ["Unavailable"] = "统计系统暂时不可用。", ["NoHistory"] = "暂时没有历史档期。",
                ["Rules"] = "达到门槛的榜首获得称号；同分先到者优先；同时只能佩戴一个。",
                ["Excluded"] = "当前身份不计入新增分数（管理员或测试账户）。",
                ["Score"] = "数量", ["Rank"] = "排名", ["Leader"] = "当前冠军", ["Gap"] = "还需",
                ["NoLeader"] = "虚位以待", ["GapThreshold"] = "距门槛 {0}", ["GapLeader"] = "超越需 {0}",
                ["Leading"] = "当前冠军", ["Wear"] = "佩戴", ["Wearing"] = "佩戴中", ["Locked"] = "争夺中",
                ["Hide"] = "隐藏称号", ["Rejected"] = "你已不再持有该称号，面板已刷新。",
                ["Gained"] = "你获得了 [{0}]！输入 /stats 选择佩戴。",
                ["Lost"] = "你的 [{0}] 已被超越；若正在佩戴，现已取消。",
                ["Wipe"] = "本档开始（UTC）：{0}", ["Minimum"] = "起榜门槛：{0}",
                ["MyRank"] = "我的数量：{0}   排名：{1}", ["HistoryPage"] = "历史 {0}/{1} · 最多保留 {2} 档",
                ["Prev"] = "上一档", ["Next"] = "下一档", ["Ended"] = "结束（UTC）：{0}",
                ["Title.boar"] = "野猪之王", ["Title.bear"] = "猎熊霸主", ["Title.wolf"] = "狼群克星",
                ["Title.scientist"] = "科学家克星", ["Title.barrel"] = "刨桶之王",
                ["Title.wood"] = "伐木之王", ["Title.stones"] = "采石之王", ["Title.metal"] = "铁矿大亨",
                ["Title.sulfur"] = "硫磺大亨", ["Title.hemp"] = "大麻大亨", ["Title.berry"] = "浆果大王",
                ["Title.pumpkin"] = "南瓜大王",
                ["Unit.boar"] = "头野猪", ["Unit.bear"] = "头熊", ["Unit.wolf"] = "头狼", ["Unit.scientist"] = "名科学家",
                ["Unit.barrel"] = "个桶", ["Unit.wood"] = "木材", ["Unit.stones"] = "石头",
                ["Unit.metal"] = "金属矿石", ["Unit.sulfur"] = "硫磺矿石", ["Unit.hemp"] = "布",
                ["Unit.berry"] = "浆果", ["Unit.pumpkin"] = "南瓜",
                ["Scope.boar"] = "对野生野猪的致死一击", ["Scope.bear"] = "对熊、北极熊的致死一击",
                ["Scope.wolf"] = "对野生狼的致死一击", ["Scope.scientist"] = "对符合规则的敌对科学家的致死一击",
                ["Scope.barrel"] = "打碎世界战利品桶", ["Scope.wood"] = "手动伐木与地面木材拾取",
                ["Scope.stones"] = "手动采石与地面石头拾取", ["Scope.metal"] = "手动采铁与地面矿石拾取",
                ["Scope.sulfur"] = "手动采硫与地面矿石拾取", ["Scope.hemp"] = "栽培大麻收获布，包含光环",
                ["Scope.berry"] = "栽培浆果各色成品合计，包含光环", ["Scope.pumpkin"] = "栽培南瓜收获成品，包含光环"
            }, this, "zh-CN");
        }

        [ChatCommand("stats")]
        private void StatsCommand(BasePlayer player, string command, string[] args)
        {
            if (!ready) { SendReply(player, Text(player, "Unavailable")); return; }
            if (!AllowRequest(player)) return;
            View view;
            if (!views.TryGetValue(player.userID, out view)) views[player.userID] = view = new View();
            Show(player, view);
        }

        private bool AllowRequest(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc) return false;
            float next;
            float now = Time.realtimeSinceStartup;
            if (nextRequest.TryGetValue(player.userID, out next) && now < next) return false;
            nextRequest[player.userID] = now + 0.35f;
            return true;
        }

        [ConsoleCommand("wipetitles.ui")]
        private void UiCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || arg.Args == null || arg.Args.Length < 1 || arg.Args.Length > 2) return;
            string action = arg.Args[0].ToString();
            if (action == "close") { CuiHelper.DestroyUi(player, Panel); views.Remove(player.userID); return; }
            View view;
            if (!ready || !views.TryGetValue(player.userID, out view) || !AllowRequest(player)) return;
            string value = arg.Args.Length == 2 ? arg.Args[1].ToString() : "";
            switch (action)
            {
                case "tab":
                    if (!new[] { "stats", "titles", "ranking", "history" }.Contains(value)) return;
                    view.Tab = value;
                    break;
                case "metric":
                    if (!Ids.Contains(value)) return;
                    view.Metric = value;
                    break;
                case "language":
                    if (value != "zh-CN" && value != "en") return;
                    ledger.Player(player.userID).Language = value;
                    if (!SaveData()) return;
                    break;
                case "wear":
                    if (value == "none") value = "";
                    if (!ledger.Wear(player.userID, value)) SendReply(player, Text(player, "Rejected"));
                    else if (!SaveData()) return;
                    break;
                case "history":
                    int page;
                    if (!int.TryParse(value, out page) || page < 0 || page >= ledger.Data.History.Count) return;
                    view.History = page;
                    break;
                case "refresh": break;
                default: return;
            }
            Show(player, view);
        }

        private void Show(BasePlayer player, View view)
        {
            PlayerData record = ledger.Player(player.userID);
            record.Name = Plain(player.displayName);
            var ui = new CuiElementContainer();
            CuiHelper.DestroyUi(player, Panel);
            ui.Add(new CuiPanel { Image = { Color = "0.065 0.08 0.10 0.98" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-500 -310", OffsetMax = "500 310" },
                CursorEnabled = true }, "Overlay", Panel);
            Label(ui, Text(player, "Heading"), 23, 25, 561, 590, 39, "0.93 0.78 0.48 1");
            Button(ui, "中文", "language zh-CN", 700, 565, 65, 30);
            Button(ui, "EN", "language en", 773, 565, 55, 30);
            Button(ui, Text(player, "Close"), "close", 890, 565, 85, 30);
            int tabIndex = 0;
            foreach (string tab in new[] { "stats", "titles", "ranking", "history" })
                Button(ui, Text(player, tab), "tab " + tab, 25 + 242 * tabIndex++, 512, 228, 36, view.Tab == tab);
            Label(ui, Text(player, "Wipe", DateLabel(ledger.Data.Wipe)), 12, 25, 477, 650, 25);
            Button(ui, Text(player, "Refresh"), "refresh", 880, 477, 95, 27);
            if (view.Tab == "stats") DrawStats(ui, player);
            else if (view.Tab == "titles") DrawTitles(ui, player);
            else if (view.Tab == "ranking") DrawRanking(ui, player, view);
            else DrawHistory(ui, player, view);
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
                long score = ledger.Value(player.userID, id);
                int rank = ledger.RankOf(player.userID, id);
                ulong leader;
                ledger.Leaders.TryGetValue(id, out leader);
                Label(ui, Text(player, "Title." + id), 13, 25, y, 180, 28);
                Label(ui, Number(score) + " " + Text(player, "Unit." + id), 12, 205, y, 200, 28);
                Label(ui, rank == 0 ? "—" : rank.ToString(), 13, 410, y, 70, 28);
                Label(ui, leader == 0 ? Text(player, "NoLeader") : Plain(ledger.Data.Players[leader].Name), 12, 490, y, 240, 28);
                string gap = leader == player.userID ? Text(player, "Leading") : leader == 0 ?
                    Text(player, "GapThreshold", Number(Math.Max(0, settings.Minimums[id] - score))) :
                    Text(player, "GapLeader", Number(ledger.Value(leader, id) - score + 1));
                Label(ui, gap, 12, 735, y, 240, 28);
            }
        }

        private void DrawTitles(CuiElementContainer ui, BasePlayer player)
        {
            Button(ui, Text(player, "Hide"), "wear none", 790, 440, 185, 28);
            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                int x = 25 + (i % 2) * 480, y = 377 - (i / 2) * 63;
                bool owns = ledger.Owns(player.userID, id);
                bool wearing = ledger.Player(player.userID).Wearing == id;
                Label(ui, Text(player, "Title." + id), 15, x, y + 22, 280, 28, owns ? "0.93 0.78 0.48 1" : "0.64 0.71 0.77 1");
                Label(ui, Text(player, "Scope." + id), 11, x, y, 355, 24);
                if (owns) Button(ui, Text(player, wearing ? "Wearing" : "Wear"), "wear " + id, x + 350, y + 17, 105, 29, wearing);
                else Label(ui, Text(player, "Locked"), 12, x + 355, y + 17, 100, 29);
            }
        }

        private void DrawRanking(CuiElementContainer ui, BasePlayer player, View view)
        {
            for (int i = 0; i < Ids.Length; i++)
                Button(ui, Text(player, "Title." + Ids[i]), "metric " + Ids[i], 25, 430 - i * 31, 190, 27, view.Metric == Ids[i]);
            string id = view.Metric;
            Label(ui, Text(player, "Title." + id), 20, 240, 428, 380, 33, "0.93 0.78 0.48 1");
            Label(ui, Text(player, "Minimum", Number(settings.Minimums[id])), 12, 670, 428, 300, 33);
            Label(ui, Text(player, "Scope." + id), 12, 240, 397, 700, 25);
            var ranking = ledger.Ranked(id, 10);
            for (int i = 0; i < Math.Min(10, ranking.Count); i++)
            {
                ulong user = ranking[i];
                Label(ui, (i + 1).ToString(), 14, 240, 362 - i * 28, 50, 27);
                Label(ui, Plain(ledger.Data.Players[user].Name), 14, 295, 362 - i * 28, 375, 27);
                Label(ui, Number(ledger.Value(user, id)) + " " + Text(player, "Unit." + id), 13, 685, 362 - i * 28, 290, 27);
            }
            int rank = ledger.RankOf(player.userID, id);
            Label(ui, Text(player, "MyRank", Number(ledger.Value(player.userID, id)), rank == 0 ? "—" : rank.ToString()), 14, 240, 54, 730, 28);
        }

        private void DrawHistory(CuiElementContainer ui, BasePlayer player, View view)
        {
            if (ledger.Data.History.Count == 0) { Label(ui, Text(player, "NoHistory"), 18, 25, 350, 950, 50); return; }
            view.History = Math.Min(view.History, ledger.Data.History.Count - 1);
            Archive old = ledger.Data.History[view.History];
            Label(ui, Text(player, "HistoryPage", view.History + 1, ledger.Data.History.Count, settings.HistoryLimit), 14, 25, 438, 570, 30);
            if (view.History > 0) Button(ui, Text(player, "Prev"), "history " + (view.History - 1), 690, 438, 130, 28);
            if (view.History + 1 < ledger.Data.History.Count) Button(ui, Text(player, "Next"), "history " + (view.History + 1), 840, 438, 130, 28);
            Label(ui, Text(player, "Wipe", DateLabel(old.Wipe)) + "    " + Text(player, "Ended", DateLabel(old.EndedUtc)), 12, 25, 406, 950, 27);
            for (int i = 0; i < Ids.Length; i++)
            {
                string id = Ids[i];
                Champion champion;
                old.Champions.TryGetValue(id, out champion);
                Label(ui, Text(player, "Title." + id), 13, 25, 374 - i * 28, 265, 27);
                Label(ui, champion == null ? Text(player, "NoLeader") : Plain(champion.Name), 13, 315, 374 - i * 28, 390, 27);
                Label(ui, champion == null ? "—" : Number(champion.Value), 13, 730, 374 - i * 28, 245, 27);
            }
        }
        private static string DateLabel(string iso)
        {
            DateTime date;
            return DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date)
                ? date.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "—";
        }
        private static void Label(CuiElementContainer ui, string text, int size, int x, int y, int width, int height, string color = "0.9 0.93 0.96 1")
        {
            ui.Add(new CuiLabel { Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleLeft, Color = color },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = x + " " + y, OffsetMax = (x + width) + " " + (y + height) } }, Panel);
        }
        private static void Button(CuiElementContainer ui, string text, string action, int x, int y, int width, int height, bool selected = false)
        {
            ui.Add(new CuiButton { Button = { Command = "wipetitles.ui " + action, Color = selected ? "0.36 0.28 0.14 1" : "0.15 0.19 0.24 1" },
                Text = { Text = text, FontSize = 13, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = x + " " + y, OffsetMax = (x + width) + " " + (y + height) } }, Panel);
        }

        [ConsoleCommand("wipetitles.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            arg.ReplyWith("ready=" + ready + " players=" + (ledger?.Data.Players.Count ?? 0) +
                " archives=" + (ledger?.Data.History.Count ?? 0) + " betterchat=" + (BetterChat != null) +
                " storedWipe=" + (ledger?.Data.Wipe ?? "unavailable") + " serverWipe=" + CurrentWipe());
        }
    }
}
