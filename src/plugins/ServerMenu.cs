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
    [Info("Server Menu", "OWALabuy", "0.4.4")]
    [Description("A bilingual player menu connecting existing server features.")]
    public class ServerMenu : RustPlugin
    {
        [PluginReference] private Plugin Economics, GUIShop, PortableMini, DailyRewards, Kits, ServerInfo;
        private const string Root = "ServerMenu.Panel", Entry = "ServerMenu.Entry", Clock = "ServerMenu.Clock";
        private const string Gold = "0.65 0.47 0.25 1", ButtonColor = "0.20 0.25 0.29 1";
        private const decimal MaxCurrency = 9999999999.99m;
        private sealed class Settings
        {
            public bool Enabled = true;
            public bool ShowEntryButton = true;
            public bool ShowClock = true;
            public string ClockAnchor = "1 1";
            public string ClockOffsetMin = "-126 -24";
            public string ClockOffsetMax = "-6 -4";
            public string EntryAnchor = "1 1";
            public string EntryOffsetMin = "-126 -54";
            public string EntryOffsetMax = "-6 -26";
            public bool Shop = true, Mini = true, Daily = true, Kits = true, Guide = true, Balance = true, EventGift = true;
            public bool Transfer = true;
        }
        private sealed class Session
        {
            public string Token = Guid.NewGuid().ToString("N");
            public string Page = "home", Draft = "", Notice = "";
            public bool Chinese;
            public List<ulong> Recipients = new List<ulong>();
            public int RecipientPage;
            public ulong Recipient;
            public string AmountDraft = "", TransferId = "";
            public decimal TransferAmount;
            public float LastAction = -100;
        }
        private Settings settings;
        private readonly Dictionary<ulong, Session> sessions = new Dictionary<ulong, Session>();
        private readonly Dictionary<ulong, bool> languages = new Dictionary<ulong, bool>();
        private sealed class TransferRecord
        {
            public string Id, State;
            public ulong Sender, Recipient;
            public decimal Amount, SenderBefore, RecipientBefore;
            public DateTime CreatedUtc;
        }
        private sealed class MenuData
        {
            public string Epoch = "";
            public long Sequence;
            public HashSet<ulong> HiddenEntries = new HashSet<ulong>();
            public HashSet<ulong> HiddenClocks = new HashSet<ulong>();
            public List<TransferRecord> Transfers = new List<TransferRecord>();
        }
        private MenuData saved = new MenuData();
        private bool dataReady;
        private readonly Dictionary<ulong, string> clockTexts = new Dictionary<ulong, string>();
        private HashSet<ulong> hiddenEntry => saved.HiddenEntries;
        private string DataPath => Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
        private sealed class MenuPreference { [JsonProperty(Required = Required.Always)] public bool EntryHidden, ClockHidden; }
        private RecordJournal menuJournal;
        private readonly Dictionary<string, int> replayPositions = new Dictionary<string, int>();
        private readonly Dictionary<string, TransferRecord> transferById = new Dictionary<string, TransferRecord>();
        private readonly HashSet<string> pendingTransfers = new HashSet<string>();
        private readonly Dictionary<ulong, int> pendingAccounts = new Dictionary<ulong, int>();
        private void PendingDelta(ulong id, int change)
        {
            pendingAccounts.TryGetValue(id, out int count); count += change;
            if (count == 0) pendingAccounts.Remove(id); else pendingAccounts[id] = count;
        }
        private void IndexTransfer(TransferRecord record)
        {
            if (pendingTransfers.Remove(record.Id))
            {
                var old = transferById[record.Id]; PendingDelta(old.Sender, -1); PendingDelta(old.Recipient, -1);
            }
            transferById[record.Id] = record;
            if (record.State == "processing" || record.State == "review")
            { pendingTransfers.Add(record.Id); PendingDelta(record.Sender, 1); PendingDelta(record.Recipient, 1); }
        }
        private void RebuildTransferIndexes()
        {
            transferById.Clear(); pendingTransfers.Clear(); pendingAccounts.Clear();
            foreach (var record in saved.Transfers) IndexTransfer(record);
        }
        private void SetTransferState(TransferRecord record, string state)
        { record.State = state; IndexTransfer(record); }
        private void ValidateMenuData()
        {
            if (saved == null || saved.HiddenEntries == null || saved.HiddenClocks == null || saved.Transfers == null || saved.Sequence < 0 ||
                saved.HiddenEntries.Contains(0) || saved.HiddenClocks.Contains(0)) throw new InvalidDataException("Invalid menu data.");
            var ids = new HashSet<string>();
            foreach (var r in saved.Transfers)
            {
                Guid id;
                if (r == null || !Guid.TryParseExact(r.Id, "N", out id) || !ids.Add(r.Id) || r.Sender == 0 || r.Recipient == 0 || r.Sender == r.Recipient ||
                    r.Amount <= 0 || r.Amount > MaxCurrency || decimal.Round(r.Amount, 2) != r.Amount ||
                    (r.State != "processing" && r.State != "review" && r.State != "complete" && r.State != "cancelled" && r.State != "settled"))
                    throw new InvalidDataException("Invalid transfer record; data retained for review.");
            }
        }
        private void ReplayMenuRecord(string key, JToken value)
        {
            if (key.StartsWith("p:", StringComparison.Ordinal))
            {
                if (!ulong.TryParse(key.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) || id == 0 || value == null || value.Type != JTokenType.Object)
                    throw new InvalidDataException("Invalid menu preference delta.");
                var preference = value.ToObject<MenuPreference>();
                if (preference.EntryHidden) saved.HiddenEntries.Add(id); else saved.HiddenEntries.Remove(id);
                if (preference.ClockHidden) saved.HiddenClocks.Add(id); else saved.HiddenClocks.Remove(id);
            }
            else if (key.StartsWith("t:", StringComparison.Ordinal))
            {
                var record = value == null || value.Type != JTokenType.Object ? null : value.ToObject<TransferRecord>();
                if (record == null || record.Id != key.Substring(2)) throw new InvalidDataException("Invalid menu transfer delta.");
                if (replayPositions.TryGetValue(record.Id, out int position)) saved.Transfers[position] = record;
                else { replayPositions.Add(record.Id, saved.Transfers.Count); saved.Transfers.Add(record); }
                IndexTransfer(record);
            }
            else throw new InvalidDataException("Unknown menu delta.");
        }
        private void Init()
        {
            permission.RegisterPermission("servermenu.transfer", this); dataReady = false;
            try
            {
                saved = File.Exists(DataPath) ? JsonConvert.DeserializeObject<MenuData>(File.ReadAllText(DataPath)) : new MenuData();
                ValidateMenuData(); RebuildTransferIndexes(); replayPositions.Clear();
                for (int i = 0; i < saved.Transfers.Count; i++) replayPositions.Add(saved.Transfers[i].Id, i);
                string path = Path.ChangeExtension(DataPath, ".journal");
                if (string.IsNullOrEmpty(saved.Epoch))
                {
                    if (saved.Sequence != 0 || File.Exists(path) && new FileInfo(path).Length != 0) throw new InvalidDataException("Unbound menu journal.");
                    saved.Epoch = Guid.NewGuid().ToString("N"); WriteMenuSnapshot(0);
                }
                if (!Guid.TryParseExact(saved.Epoch, "N", out _)) throw new InvalidDataException("Invalid menu epoch.");
                menuJournal = new RecordJournal(path, saved.Epoch, saved.Sequence, ReplayMenuRecord);
                ValidateMenuData(); RebuildTransferIndexes(); replayPositions.Clear(); menuJournal.Checkpoint(WriteMenuSnapshot);
                dataReady = true;
            }
            catch (Exception e) { PrintError("Menu data unavailable; preferences and transfers disabled: " + e.Message); }
        }
        private void WriteMenuSnapshot(long sequence)
        {
            saved.Sequence = sequence;
            string temporary = DataPath + ".tmp";
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(saved, Formatting.Indented));
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(DataPath)) File.Replace(temporary, DataPath, null);
            else File.Move(temporary, DataPath);
        }
        private bool SaveMenuData(ulong playerId = 0, TransferRecord record = null)
        {
            if (!dataReady || menuJournal == null) return false;
            try
            {
                if (record != null) menuJournal.Append("t:" + record.Id, record);
                else if (playerId != 0) menuJournal.Append("p:" + playerId.ToString(CultureInfo.InvariantCulture),
                    new MenuPreference { EntryHidden = hiddenEntry.Contains(playerId), ClockHidden = saved.HiddenClocks.Contains(playerId) });
                else menuJournal.Checkpoint(WriteMenuSnapshot);
                return true;
            }
            catch (Exception e) { dataReady = false; PrintError("Menu storage locked; original files retained: " + e.Message); return false; }
        }
        private void OnServerSave() => CheckpointMenu();
        private void CheckpointMenu(bool force = false)
        {
            if (!dataReady || menuJournal == null || menuJournal.Bytes == 0) return;
            if (!force && menuJournal.Bytes < 4L * 1024 * 1024) return;
            TrimTransfers(); SaveMenuData();
        }
        private bool ToggleEntry(ulong id)
        {
            if (!dataReady) return false;
            bool wasHidden = hiddenEntry.Contains(id);
            if (wasHidden) hiddenEntry.Remove(id); else hiddenEntry.Add(id);
            if (SaveMenuData(id)) return true;
            if (wasHidden) hiddenEntry.Add(id); else hiddenEntry.Remove(id);
            return false;
        }
        private bool ToggleClock(ulong id)
        {
            if (!dataReady || !settings.ShowClock) return false;
            bool wasHidden = saved.HiddenClocks.Contains(id);
            if (wasHidden) saved.HiddenClocks.Remove(id); else saved.HiddenClocks.Add(id);
            if (SaveMenuData(id)) return true;
            if (wasHidden) saved.HiddenClocks.Add(id); else saved.HiddenClocks.Remove(id);
            return false;
        }
        private readonly Dictionary<ulong, float> lastOpen = new Dictionary<ulong, float>();
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>() ?? new Settings();
                if (!VectorText(settings.EntryAnchor) || !VectorText(settings.EntryOffsetMin) || !VectorText(settings.EntryOffsetMax) ||
                    !VectorText(settings.ClockAnchor) || !VectorText(settings.ClockOffsetMin) || !VectorText(settings.ClockOffsetMax))
                    throw new Exception("HUD coordinates must be two finite numbers.");
            }
            catch (Exception e) { PrintError("Invalid menu config: " + e.Message); settings = new Settings { Enabled = false }; }
        }
        private static bool VectorText(string value)
        {
            if (value == null) return false;
            string[] parts = value.Split(' ');
            float a, b;
            return parts.Length == 2 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out b) &&
                !float.IsNaN(a) && !float.IsInfinity(a) && !float.IsNaN(b) && !float.IsInfinity(b);
        }
        private static bool Eligible(BasePlayer p) => p != null && p.IsConnected && !p.IsNpc && !p.IsDead() && !p.IsSleeping();
        private bool Chinese(BasePlayer p)
        {
            bool value;
            return languages.TryGetValue(p.userID, out value) ? value : lang.GetLanguage(p.UserIDString).StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }
        private static string T(Session s, string zh, string en) => s.Chinese ? zh : en;
        private static bool Loaded(Plugin p) => p != null && p.IsLoaded;
        private Dictionary<string, object> MiniState(BasePlayer p) => Loaded(PortableMini) ? PortableMini.Call("GetServerMenuState", p) as Dictionary<string, object> : null;
        private bool Available(BasePlayer p, string action)
        {
            switch (action)
            {
                case "shop": return settings.Shop && Loaded(GUIShop) && permission.UserHasPermission(p.UserIDString, "guishop.use");
                case "mini": case "settings": return settings.Mini && MiniState(p) != null;
                case "daily": return settings.Daily && Loaded(DailyRewards) && Equals(DailyRewards.Call("IsServerMenuAvailable"), true);
                case "event": return settings.EventGift && Loaded(DailyRewards) && Equals(DailyRewards.Call("IsEventGiftAvailable"), true);
                case "kits": return settings.Kits && Loaded(Kits);
                case "guide": return settings.Guide && Loaded(ServerInfo);
                case "transfer": return settings.Transfer && dataReady && Loaded(Economics) && permission.UserHasPermission(p.UserIDString, "servermenu.transfer");
                default: return false;
            }
        }
        private void OnServerInitialized()
        {
            StartAccountRefresh();
            timer.Every(30f, StartAccountRefresh);
            foreach (var p in BasePlayer.activePlayerList) { ShowEntry(p); ShowClock(p); }
            // One shared tick; only changed minute/visibility sends UI, no per-player timers.
            if (settings.Enabled && settings.ShowClock) timer.Every(2f, UpdateClocks);
        }
        private void OnPlayerSleepEnded(BasePlayer p) { ShowEntry(p); ShowClock(p); }
        private void OnPlayerConnected(BasePlayer p)
        {
            if (p != null && !p.IsNpc && HumanAccount(p.userID))
            { knownAccounts.Add(p.userID); refreshingAccounts?.Add(p.userID); }
            timer.Once(5f, () =>
            {
                if (p == null || !p.IsConnected || !settings.Enabled) return;
                SendReply(p, Chinese(p) ? "输入 /menu 打开服务器操作菜单。" : "Type /menu to open the server menu.");
                ShowEntry(p); ShowClock(p);
            });
        }
        private void OnPlayerDeath(BasePlayer p, HitInfo info) { Close(p, false); CuiHelper.DestroyUi(p, Entry); RemoveClock(p); }
        private void OnPlayerDisconnected(BasePlayer p, string reason)
        {
            Close(p, false); CuiHelper.DestroyUi(p, Entry); RemoveClock(p);
            languages.Remove(p.userID); lastOpen.Remove(p.userID);
        }
        private void Unload()
        {
            StopAccountRefresh();
            foreach (var p in BasePlayer.activePlayerList) { Close(p, false); CuiHelper.DestroyUi(p, Entry); RemoveClock(p); }
            CheckpointMenu(true);
            sessions.Clear(); languages.Clear(); lastOpen.Clear(); clockTexts.Clear();
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin == this) return;
            // Invalidate pending confirmations without touching any other plugin's UI.
            foreach (var p in BasePlayer.activePlayerList)
                if (sessions.ContainsKey(p.userID)) Close(p);
        }
        [ChatCommand("menu")]
        private void Menu(BasePlayer p, string command, string[] args)
        {
            if (p == null || !p.IsConnected) return;
            if (args != null && args.Length == 1 && args[0] == "button")
            {
                bool success = ToggleEntry(p.userID);
                SendReply(p, Chinese(p) ? (success ? (hiddenEntry.Contains(p.userID) ? "菜单按钮已隐藏。" : "菜单按钮已显示。") : "偏好保存失败，原设置保留。") : (success ? "Menu shortcut preference saved." : "Preference save failed; previous setting retained."));
                ShowEntry(p); return;
            }
            if (args != null && args.Length == 1 && args[0] == "clock")
            {
                bool success = ToggleClock(p.userID);
                if (!success) SendReply(p, Chinese(p) ? "时间显示设置未能保存，请稍后重试。" : "Could not save the clock setting. Try again later.");
                ShowClock(p); return;
            }
            if (args != null && args.Length != 0) { SendReply(p, " /menu | /menu button | /menu clock"); return; }
            Open(p);
        }
        [ConsoleCommand("menu")]
        private void MenuConsole(ConsoleSystem.Arg arg) { if (arg.Args == null || arg.Args.Length == 0) Open(arg.Player()); }
        private void Open(BasePlayer p)
        {
            if (!settings.Enabled || !Eligible(p)) return;
            if (sessions.ContainsKey(p.userID)) { Close(p); return; }
            float previous;
            if (lastOpen.TryGetValue(p.userID, out previous) && Time.realtimeSinceStartup - previous < 0.35f) return;
            lastOpen[p.userID] = Time.realtimeSinceStartup;
            var s = new Session { Chinese = Chinese(p) };
            sessions[p.userID] = s; CuiHelper.DestroyUi(p, Entry); Draw(p, s);
        }
        private void Close(BasePlayer p, bool entry = true)
        {
            if (p == null) return;
            sessions.Remove(p.userID); CuiHelper.DestroyUi(p, Root);
            if (entry) ShowEntry(p);
        }
        private void ShowEntry(BasePlayer p)
        {
            if (p == null) return;
            CuiHelper.DestroyUi(p, Entry);
            if (!dataReady || !settings.Enabled || !settings.ShowEntryButton || !Eligible(p) || hiddenEntry.Contains(p.userID) || sessions.ContainsKey(p.userID)) return;
            var ui = new CuiElementContainer();
            ui.Add(new CuiButton
            {
                Button = { Color = "0.12 0.16 0.20 0.90", Command = "menu" },
                Text = { Text = Chinese(p) ? "服务器菜单" : "Server menu", FontSize = 14, Color = "0.94 0.86 0.70 1", Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = settings.EntryAnchor, AnchorMax = settings.EntryAnchor, OffsetMin = settings.EntryOffsetMin, OffsetMax = settings.EntryOffsetMax }
            }, "Overlay", Entry);
            CuiHelper.AddUi(p, ui);
        }
        private static string GameTime(float hour)
        {
            if (float.IsNaN(hour) || float.IsInfinity(hour)) return "--:--";
            int minutes = (int)Math.Floor(((hour % 24f + 24f) % 24f) * 60d);
            return (minutes / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture);
        }
        private string ClockText()
        {
            var sky = TOD_Sky.Instance;
            return sky == null ? "--:--" : GameTime(sky.Cycle.Hour);
        }
        private void RemoveClock(BasePlayer p)
        {
            if (p == null) return;
            CuiHelper.DestroyUi(p, Clock); clockTexts.Remove(p.userID);
        }
        private void UpdateClocks()
        {
            foreach (var p in BasePlayer.activePlayerList) ShowClock(p);
        }
        private void ShowClock(BasePlayer p)
        {
            if (p == null) return;
            if (!dataReady || !settings.Enabled || !settings.ShowClock || !Eligible(p) || saved.HiddenClocks.Contains(p.userID))
            {
                if (clockTexts.ContainsKey(p.userID)) RemoveClock(p);
                return;
            }
            string text = ClockText(), previous;
            if (clockTexts.TryGetValue(p.userID, out previous) && previous == text) return;
            RemoveClock(p);
            var ui = new CuiElementContainer();
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = 12, Color = "0.94 0.86 0.70 0.90", Align = TextAnchor.MiddleRight },
                RectTransform = { AnchorMin = settings.ClockAnchor, AnchorMax = settings.ClockAnchor, OffsetMin = settings.ClockOffsetMin, OffsetMax = settings.ClockOffsetMax }
            }, "Hud", Clock);
            CuiHelper.AddUi(p, ui); clockTexts[p.userID] = text;
        }
        private static bool ValidSeconds(string value, out int seconds) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds >= 1 && seconds <= 3600;
        private static bool AllowedOnPage(string page, string action)
        {
            if (action == "close" || action == "language" || action == "home") return true;
            if (page == "transferList") return action == "choose" || action == "previous" || action == "next" || action == "transferRefresh";
            if (page == "transferAmount") return action == "amount" || action == "review" || action == "transfer";
            if (page == "transferConfirm") return action == "pay" || action == "edit";
            if (page == "confirm") return action == "confirm";
            if (page == "settings") return action == "input" || action == "save" || action == "reset";
            return page == "home" && (action == "clock" || action == "refresh" || action == "shop" || action == "mini" || action == "settings" || action == "daily" || action == "kits" || action == "event" || action == "guide" || action == "transfer");
        }
        [ConsoleCommand("servermenu.action")]
        private void Action(ConsoleSystem.Arg arg)
        {
            var p = arg.Player(); Session s;
            if (p == null || !sessions.TryGetValue(p.userID, out s) || arg.Args == null || arg.Args.Length < 2) return;
            string token = arg.Args[0].ToString(), action = arg.Args[1].ToString();
            if (token != s.Token || !AllowedOnPage(s.Page, action)) return;
            if (action == "close") { Close(p); return; }
            if (!settings.Enabled || !Eligible(p)) { Close(p, false); return; }
            if (action == "choose")
            {
                int index;
                if (arg.Args.Length != 3 || !int.TryParse(arg.Args[2].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out index) || index < 0 || index >= s.Recipients.Count) return;
                var target = OnlineRecipient(p, s.Recipients[index]);
                if (!Available(p, "transfer") || target == null) s.Notice = T(s, "对方已离线或转账暂不可用。", "Recipient offline or transfers unavailable.");
                else { s.Recipient = target.userID; s.Page = "transferAmount"; s.AmountDraft = ""; }
                Draw(p, s); return;
            }
            if (action == "amount")
            {
                s.AmountDraft = arg.Args.Length == 3 && arg.Args[2].Length <= 15 ? arg.Args[2].ToString() : "";
                return;
            }
            if (action == "input")
            {
                // Empty or malformed input replaces the draft so Save cannot reuse an old value.
                s.Draft = arg.Args.Length == 3 && arg.Args[2].Length <= 4 ? arg.Args[2].ToString() : "";
                return;
            }
            if (arg.Args.Length != 2 || Time.realtimeSinceStartup - s.LastAction < 0.25f) return;
            s.LastAction = Time.realtimeSinceStartup; s.Notice = "";
            if (action == "language") { s.Chinese = !s.Chinese; languages[p.userID] = s.Chinese; ShowClock(p); }
            else if (action == "home") { s.Page = "home"; s.Draft = ""; }
            else if (action == "clock")
            {
                bool success = ToggleClock(p.userID);
                s.Notice = success ? "" : T(s, "时间显示设置未能保存，请稍后重试。", "Could not save the clock setting. Try again later.");
                ShowClock(p);
            }
            else if (action == "refresh") { }
            else if (action == "transfer" || action == "transferRefresh")
            {
                if (!Available(p, "transfer")) s.Notice = T(s, "转账暂不可用或没有权限。", "Transfers unavailable or permission denied.");
                else { s.Page = "transferList"; s.RecipientPage = 0; RefreshRecipients(p, s); }
            }
            else if (action == "previous" || action == "next")
                s.RecipientPage = Math.Max(0, Math.Min((s.Recipients.Count - 1) / 6, s.RecipientPage + (action == "next" ? 1 : -1)));
            else if (action == "edit") { s.Page = "transferAmount"; s.TransferId = ""; }
            else if (action == "review")
            {
                decimal amount;
                if (!Available(p, "transfer") || OnlineRecipient(p, s.Recipient) == null) s.Notice = T(s, "对方已离线或转账暂不可用。", "Recipient offline or transfers unavailable.");
                else if (!ValidAmount(s.AmountDraft, out amount)) s.Notice = T(s, "请输入大于零、最多两位小数的金额。", "Enter a positive amount with at most two decimals.");
                else { s.TransferAmount = amount; s.TransferId = Guid.NewGuid().ToString("N"); s.Page = "transferConfirm"; }
            }
            else if (action == "pay")
            {
                // Consume confirmation BEFORE invoking the economy, including reentrant hooks.
                s.Token = Guid.NewGuid().ToString("N"); s.Page = "transferResult";
                s.Notice = ExecuteTransfer(p, s);
            }
            else if (action == "mini" || action == "settings")
            {
                if (!Available(p, action)) s.Notice = T(s, "功能暂不可用。", "This feature is unavailable.");
                else { s.Page = action == "mini" ? "confirm" : "settings"; s.Draft = ""; }
            }
            else if (action == "event")
            {
                if (!Available(p, "event")) s.Notice = T(s, "限时活动暂不可用。", "Events unavailable.");
                else { Close(p); DailyRewards.Call("OpenEventGift", p); return; }
            }
            else if (action == "save" || action == "reset")
            {
                int seconds;
                if (!Available(p, "settings")) s.Notice = T(s, "个人飞机暂不可用。", "Personal mini is unavailable.");
                else if (action == "save" && !ValidSeconds(s.Draft, out seconds)) s.Notice = T(s, "请输入 1～3600 的整数秒数，再点保存。", "Enter an integer from 1 to 3600 seconds, then save.");
                else
                {
                    var saved = PortableMini.Call("SetServerMenuStowTime", p, action == "reset" ? "reset" : s.Draft);
                    s.Notice = saved is bool && (bool)saved ? T(s, "设置已保存。", "Settings saved.") : T(s, "保存失败，原设置保留。", "Save failed; previous settings retained.");
                    s.Draft = "";
                }
            }
            else
            {
                string target = action == "confirm" ? "mini" : action;
                if (!Available(p, target)) s.Notice = T(s, "功能维护中或没有权限。", "Feature unavailable or permission denied.");
                else
                {
                    string command = PlayerCommand(target);
                    if (command == null) return;
                    Close(p);
                    // Client executes chat.say as this player; never run a server/RCON command.
                    p.SendConsoleCommand("chat.say", "/" + command);
                    return;
                }
            }
            Draw(p, s);
        }
        private static string PlayerCommand(string action)
        {
            switch (action)
            {
                case "shop": return "shop";
                case "mini": return "mini";
                case "daily": return "daily";
                case "kits": return "kit";
                case "guide": return "info";
                default: return null;
            }
        }
        private static string Cmd(Session s, string action) => "servermenu.action " + s.Token + " " + action;
        private void Draw(BasePlayer p, Session s)
        {
            if (!sessions.ContainsKey(p.userID)) return;
            s.Token = Guid.NewGuid().ToString("N");
            CuiHelper.DestroyUi(p, Root);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = "0.075 0.10 0.13 0.98" }, CursorEnabled = true,
                RectTransform = { AnchorMin = "0.15 0.175", AnchorMax = "0.85 0.825" } }, "Overlay", Root);
            Label(ui, T(s, "小猫咪 PVE · 服务器菜单", "CatServer PVE · Server menu"), 22, "0.04 0.86", "0.70 0.96", "0.94 0.86 0.70 1");
            Button(ui, s, "中文 / EN", "language", "0.73 0.87", "0.87 0.95");
            Button(ui, s, T(s, "关闭", "Close"), "close", "0.89 0.87", "0.97 0.95");
            if (s.Page == "home") DrawHome(ui, p, s);
            else if (s.Page == "confirm")
            {
                Label(ui, T(s, "召唤/取回个人飞机", "Summon / recall personal mini"), 20, "0.07 0.64", "0.93 0.78");
                Label(ui, T(s, "没有飞机时召唤；已有飞机时取回原机。\n所有乘坐者会在原处离座，高空可能坠落受伤。\n需要空地，燃料正常消耗。", "Summons your mini, or recalls the existing aircraft.\nAll riders dismount at its original location and may fall.\nClear space is required; fuel is consumed normally."), 16, "0.07 0.30", "0.93 0.63");
                Button(ui, s, T(s, "召唤/取回飞机", "Summon / recall"), "confirm", "0.20 0.16", "0.48 0.27", Gold);
                Button(ui, s, T(s, "取消", "Cancel"), "home", "0.52 0.16", "0.80 0.27");
            }
            else if (s.Page.StartsWith("transfer", StringComparison.Ordinal)) DrawTransfer(ui, p, s);
            else DrawSettings(ui, p, s);
            Label(ui, s.Page == "transferResult" ? T(s, "返回首页继续操作", "Return home to continue") : s.Notice.Length == 0 ? "" : s.Notice, 13, "0.04 0.025", "0.96 0.095", "0.88 0.80 0.65 1");
            CuiHelper.AddUi(p, ui);
        }
        private void DrawHome(CuiElementContainer ui, BasePlayer p, Session s)
        {
            string balance = T(s, "暂不可查询", "Unavailable");
            if (settings.Balance && Loaded(Economics))
            {
                try
                {
                    object result = Economics.Call("Balance", p.UserIDString);
                    if (result != null) balance = Convert.ToDouble(result, CultureInfo.InvariantCulture).ToString("N2", CultureInfo.InvariantCulture);
                }
                catch { balance = T(s, "暂不可查询", "Unavailable"); }
            }
            if (settings.Balance) Label(ui, T(s, "猫币：", "Coins: ") + balance, 17, "0.04 0.785", "0.60 0.85");
            if (Available(p, "transfer")) Button(ui, s, T(s, "转账", "Transfer"), "transfer", "0.62 0.79", "0.78 0.85");
            Button(ui, s, T(s, "刷新", "Refresh"), "refresh", "0.80 0.79", "0.96 0.85");
            Label(ui, PlayerCountText(s), 14, "0.04 0.735", "0.96 0.785");
            Panel(ui, "0.035 0.32", "0.48 0.73"); Panel(ui, "0.50 0.32", "0.965 0.73");
            Label(ui, T(s, "商店与奖励", "Shop & rewards"), 18, "0.055 0.63", "0.46 0.71", "0.94 0.86 0.70 1");
            Label(ui, T(s, "个人出行", "Personal travel"), 18, "0.52 0.63", "0.945 0.71", "0.94 0.86 0.70 1");
            if (Available(p, "shop")) Button(ui, s, T(s, "打开商店", "Open shop"), "shop", "0.055 0.55", "0.46 0.62", Gold);
            Label(ui, T(s, "购买补给、出售物资", "Buy supplies and sell items"), 12, "0.055 0.505", "0.46 0.545");
            if (Available(p, "daily")) Button(ui, s, T(s, "每日奖励", "Daily rewards"), "daily", "0.055 0.435", "0.255 0.50");
            if (Available(p, "kits")) Button(ui, s, T(s, "礼包", "Kits"), "kits", "0.27 0.435", "0.46 0.50");
            if (Available(p, "event"))
            {
                var count = DailyRewards.Call("GetEventGiftCount", p);
                string label = T(s, "限时活动", "Events");
                if (count is int && (int)count > 0) label += " (" + count + ")";
                Button(ui, s, label, "event", "0.055 0.345", "0.46 0.42", "0.57 0.16 0.15 1");
            }
            if (Available(p, "mini")) Button(ui, s, T(s, "召唤/取回个人飞机", "Summon / recall mini"), "mini", "0.52 0.50", "0.945 0.61", Gold);
            Label(ui, T(s, "需要空地，燃料正常消耗", "Needs clear space; uses fuel"), 13, "0.52 0.43", "0.945 0.50");
            if (Available(p, "settings")) Button(ui, s, T(s, "飞机设置", "Mini settings"), "settings", "0.52 0.345", "0.945 0.43");
            Panel(ui, "0.035 0.12", "0.965 0.29");
            if (Available(p, "guide")) Button(ui, s, T(s, "玩家指南", "Player guide"), "guide", "0.055 0.155", "0.30 0.255");
            Label(ui, ClockText(), 14, "0.32 0.155", "0.64 0.255");
            if (settings.ShowClock && dataReady) Button(ui, s, T(s, "时间显示：", "Clock: ") + (saved.HiddenClocks.Contains(p.userID) ? T(s, "关", "Off") : T(s, "开", "On")), "clock", "0.66 0.155", "0.94 0.255");
        }
        private void DrawSettings(CuiElementContainer ui, BasePlayer p, Session s)
        {
            Label(ui, T(s, "个人飞机设置", "Personal mini settings"), 20, "0.06 0.67", "0.94 0.80");
            var state = MiniState(p);
            string current = state == null ? T(s, "暂不可查询", "Unavailable") : Convert.ToSingle(state["Seconds"]).ToString("0.##", CultureInfo.InvariantCulture) +
                T(s, " 秒", " seconds") + ((bool)state["UsesDefault"] ? T(s, "（跟随服务器默认）", " (server default)") : "");
            Label(ui, T(s, "当前：", "Current: ") + current, 16, "0.06 0.57", "0.94 0.67");
            Label(ui, T(s, "最后一人下机后收起 · 输入 1～3600 整数秒", "Stow after the last rider exits · enter 1–3600 seconds"), 15, "0.06 0.45", "0.94 0.55");
            Panel(ui, "0.06 0.33", "0.48 0.43");
            ui.Add(new CuiElement { Parent = Root, Name = "ServerMenu.Input", Components = {
                new CuiInputFieldComponent { Text = s.Draft, FontSize = 18, Align = TextAnchor.MiddleLeft, Color = "1 1 1 1", CharsLimit = 4,
                    Command = Cmd(s, "input") + " ", NeedsKeyboard = true },
                new CuiRectTransformComponent { AnchorMin = "0.08 0.34", AnchorMax = "0.46 0.42" } } });
            Button(ui, s, T(s, "保存", "Save"), "save", "0.52 0.33", "0.94 0.43", Gold);
            Button(ui, s, T(s, "恢复服务器默认", "Use server default"), "reset", "0.06 0.18", "0.60 0.28");
            Button(ui, s, T(s, "返回", "Back"), "home", "0.65 0.18", "0.94 0.28");
        }
        // Carbon's registry includes bodyless and permission-only accounts. Its All projection is
        // lazy over a mutable dictionary: do not materialize it or look up each account on a UI click.
        private const int AccountSliceLimit = 256;
        private HashSet<ulong> knownAccounts = new HashSet<ulong>();
        private HashSet<ulong> refreshingAccounts;
        private IEnumerator<Oxide.Core.Libraries.Covalence.IPlayer> accountEnumerator;
        private readonly HashSet<ulong> countConnected = new HashSet<ulong>(), countExtra = new HashSet<ulong>();
        private int accountRefreshGeneration;
        private bool accountRefreshReady;
        private string accountRefreshError = "";
        private void StopAccountRefresh()
        {
            accountRefreshGeneration++;
            accountEnumerator?.Dispose(); accountEnumerator = null; refreshingAccounts = null;
        }
        private void StartAccountRefresh()
        {
            if (accountEnumerator != null) return;
            try
            {
                var all = covalence.Players.All;
                refreshingAccounts = new HashSet<ulong>();
                if (all == null)
                {
                    knownAccounts = refreshingAccounts; refreshingAccounts = null;
                    accountRefreshReady = true; accountRefreshError = ""; return;
                }
                accountEnumerator = all.GetEnumerator();
                ContinueAccountRefresh(++accountRefreshGeneration);
            }
            catch (Exception e) { FailAccountRefresh(e); }
        }
        private void FailAccountRefresh(Exception error)
        {
            StopAccountRefresh();
            accountRefreshError = error.Message;
            // A mutation invalidates the native dictionary iterator. Retain the last complete view;
            // the single periodic refresh retries without adding jobs on repeated menu requests.
            PrintWarning("Player count refresh deferred: " + error.Message);
        }
        private void ContinueAccountRefresh(int generation)
        {
            if (generation != accountRefreshGeneration || accountEnumerator == null) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                for (int i = 0; i < AccountSliceLimit; i++)
                {
                    if (!accountEnumerator.MoveNext())
                    {
                        knownAccounts = refreshingAccounts;
                        accountRefreshReady = true; accountRefreshError = "";
                        StopAccountRefresh(); return;
                    }
                    var player = accountEnumerator.Current;
                    if (player != null && ulong.TryParse(player.Id, out ulong id) && HumanAccount(id)) refreshingAccounts.Add(id);
                    if (clock.Elapsed.TotalMilliseconds >= 1d) break;
                }
                NextTick(() => ContinueAccountRefresh(generation));
            }
            catch (Exception e) { FailAccountRefresh(e); }
        }
        private string PlayerCountText(Session session)
        {
            int online, offline; PlayerCounts(out online, out offline);
            string offlineText = accountRefreshReady ? offline.ToString(CultureInfo.InvariantCulture) : T(session, "统计中", "Counting");
            return T(session, "在线：", "Online: ") + online + T(session, "   离线：", "   Offline: ") + offlineText;
        }
        private void PlayerCounts(out int online, out int offline)
        {
            countConnected.Clear(); countExtra.Clear();
            foreach (var p in BasePlayer.activePlayerList)
                if (p != null && !p.IsNpc && p.IsConnected) countConnected.Add(p.userID);
            offline = knownAccounts.Count;
            foreach (ulong id in countConnected) if (knownAccounts.Contains(id)) offline--;
            foreach (var p in BasePlayer.sleepingPlayerList)
                if (p != null && !p.IsNpc && !knownAccounts.Contains(p.userID) && !countConnected.Contains(p.userID)) countExtra.Add(p.userID);
            online = countConnected.Count; offline += countExtra.Count;
        }
        private static bool HumanAccount(ulong id) => id >= 76561197960265728UL && id <= 76561202255233023UL;
        private static BasePlayer OnlineRecipient(BasePlayer sender, ulong id)
        {
            var target = BasePlayer.FindByID(id);
            return target != null && target.IsConnected && !target.IsNpc && target.userID != sender.userID ? target : null;
        }
        private void RefreshRecipients(BasePlayer p, Session s)
        {
            s.Recipients.Clear(); s.Recipient = 0; s.AmountDraft = ""; s.TransferId = "";
            var players = new List<BasePlayer>();
            foreach (var target in BasePlayer.activePlayerList)
                if (target != null && target.IsConnected && !target.IsNpc && target.userID != p.userID) players.Add(target);
            players.Sort((a, b) => { int order = string.Compare(a.displayName, b.displayName, StringComparison.OrdinalIgnoreCase); return order != 0 ? order : ((ulong)a.userID).CompareTo((ulong)b.userID); });
            foreach (var target in players) if (!s.Recipients.Contains(target.userID)) s.Recipients.Add(target.userID);
        }
        private static bool ValidAmount(string value, out decimal amount)
        {
            amount = 0;
            if (string.IsNullOrEmpty(value) || value.Length > 15 || value[0] == '.' || value[value.Length - 1] == '.') return false;
            int point = -1;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '.' && point == -1) point = i;
                else if (value[i] < '0' || value[i] > '9') return false;
            }
            if ((point == -1 ? value.Length : point) > 12 || (point != -1 && value.Length - point - 1 > 2)) return false;
            return decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount) && amount > 0 && amount <= MaxCurrency;
        }
        private bool CurrencyBalance(ulong id, out decimal balance)
        {
            balance = 0;
            try
            {
                if (!Loaded(Economics)) return false;
                object value = Economics.Call("Balance", id.ToString(CultureInfo.InvariantCulture));
                if (value == null) return false;
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(number) || double.IsInfinity(number) || number < 0 || number > (double)MaxCurrency) return false;
                balance = decimal.Round((decimal)number, 2); return true;
            }
            catch { return false; }
        }
        private bool PendingAccount(ulong id) => pendingAccounts.ContainsKey(id);
        private bool RecipientLimit(decimal after)
        {
            if (after > MaxCurrency) return false;
            try
            {
                var config = JObject.Parse(File.ReadAllText(Path.Combine(Interface.Oxide.ConfigDirectory, "Economics.json")));
                if (!AccountSnapshot.HasBalances(Path.Combine(Interface.Oxide.DataDirectory, "Economics.json"), out _)) return false;
                var token = config["Balance limit for accounts (0 to disable)"];
                if (token == null) return false;
                decimal limit = token.Value<decimal>();
                return limit == 0 || (limit > 0 && after <= limit);
            }
            catch { return false; }
        }
        private bool DurableTransfer(TransferRecord r)
        {
            // Read the economy's persisted snapshot, never mutate or version its account file.
            try
            {
                decimal sender, recipient;
                if (!CurrencyBalance(r.Sender, out sender) || !CurrencyBalance(r.Recipient, out recipient) ||
                    sender != r.SenderBefore - r.Amount || recipient != r.RecipientBefore + r.Amount) return false;
                return AccountSnapshot.Matches(Path.Combine(Interface.Oxide.DataDirectory, "Economics.json"),
                    new Dictionary<string, decimal> {
                        { r.Sender.ToString(CultureInfo.InvariantCulture), sender },
                        { r.Recipient.ToString(CultureInfo.InvariantCulture), recipient }
                    }, out _);
            }
            catch { return false; }
        }
        private string ExecuteTransfer(BasePlayer p, Session s)
        {
            if (!Available(p, "transfer") || !Eligible(p)) return T(s, "转账暂不可用或没有权限。", "Transfers unavailable or permission denied.");
            var target = OnlineRecipient(p, s.Recipient);
            if (target == null) return T(s, "对方已离线，未扣款。", "Recipient is offline; nothing charged.");
            if (s.TransferAmount <= 0 || s.TransferAmount > MaxCurrency || decimal.Round(s.TransferAmount, 2) != s.TransferAmount || string.IsNullOrEmpty(s.TransferId)) return T(s, "无效的转账确认。", "Invalid transfer confirmation.");
            if (transferById.ContainsKey(s.TransferId)) return T(s, "该转账已处理或待核对，未重复执行。", "Transfer already handled or under review; not repeated.");
            if (PendingAccount(p.userID) || PendingAccount(target.userID)) return T(s, "账户有待核对的转账，请联系管理员。", "An account has a transfer under review. Contact an admin.");
            decimal before, targetBefore;
            if (!CurrencyBalance(p.userID, out before) || !CurrencyBalance(target.userID, out targetBefore)) return T(s, "余额暂不可查询，未扣款。", "Balance unavailable; nothing charged.");
            if (before < s.TransferAmount) return T(s, "猫币余额不足，未扣款。", "Insufficient coins; nothing charged.");
            if (!RecipientLimit(targetBefore + s.TransferAmount)) return T(s, "对方余额上限或经济配置不允许本次转账，未扣款。", "Recipient balance limit or economy config prevents transfer; nothing charged.");
            var record = new TransferRecord { Id = s.TransferId, State = "processing", Sender = p.userID, Recipient = target.userID,
                Amount = s.TransferAmount, SenderBefore = before, RecipientBefore = targetBefore, CreatedUtc = DateTime.UtcNow };
            saved.Transfers.Add(record); IndexTransfer(record);
            if (!SaveMenuData(record: record))
            {
                saved.Transfers.RemoveAt(saved.Transfers.Count - 1); pendingTransfers.Remove(record.Id);
                PendingDelta(record.Sender, -1); PendingDelta(record.Recipient, -1); transferById.Remove(record.Id);
                return T(s, "转账记录保存失败，未扣款。", "Cannot save transfer record; nothing charged.");
            }
            try
            {
                object result = Economics.Call("Transfer", p.UserIDString, target.UserIDString, (double)record.Amount);
                if (Equals(result, true))
                {
                    // Economics normally defers saving. Flush BOTH balances before reporting success.
                    if (Loaded(Economics)) Economics.Call("OnServerSave");
                    if (DurableTransfer(record))
                    {
                        SetTransferState(record, "complete");
                        if (SaveMenuData(record: record))
                        {
                            return T(s, "转账成功：", "Transferred ") + record.Amount.ToString("0.00", CultureInfo.InvariantCulture) + T(s, " 猫币给 ", " coins to ") + SafeName(target.displayName) + ".";
                        }
                        SetTransferState(record, "review");
                        return T(s, "猫币已到账，但记录保存失败；请联系管理员核对，勿重复转账。", "Coins delivered, but receipt save failed. Contact an admin; do not repeat.");
                    }
                }
                else if (Equals(result, false))
                {
                    decimal now, targetNow;
                    if (CurrencyBalance(p.userID, out now) && CurrencyBalance(target.userID, out targetNow) && now == before && targetNow == targetBefore)
                    {
                        SetTransferState(record, "cancelled");
                        if (SaveMenuData(record: record)) return T(s, "转账被拒绝，双方余额未变。", "Transfer rejected; balances unchanged.");
                    }
                }
            }
            catch (Exception e) { PrintError("Transfer " + record.Id + " needs review: " + e.Message); }
            SetTransferState(record, "review"); SaveMenuData(record: record);
            PrintWarning("Transfer " + record.Id + " requires manual review; no automatic retry or refund.");
            return T(s, "转账结果待管理员核对，请勿重复操作。编号：", "Transfer needs admin review; do not repeat. ID: ") + record.Id.Substring(0, 8);
        }
        private void TrimTransfers()
        {
            // Checkpoint-only retirement keeps ordinary operations independent of history size.
            if (saved.Transfers.Count <= 500 || saved.Transfers.Count == pendingTransfers.Count) return;
            int retire = saved.Transfers.Count - 500;
            var next = new List<TransferRecord>();
            foreach (var r in saved.Transfers)
                if (retire > 0 && r.State != "processing" && r.State != "review") { retire--; transferById.Remove(r.Id); }
                else next.Add(r);
            saved.Transfers = next;
        }
        private static string SafeName(string value)
        {
            string result = (value ?? "Player").Replace('<', '‹').Replace('>', '›').Replace('\n', ' ').Replace('\r', ' ');
            return result.Length > 32 ? result.Substring(0, 32) + "…" : result;
        }
        private void DrawTransfer(CuiElementContainer ui, BasePlayer p, Session s)
        {
            decimal balance;
            string current = CurrencyBalance(p.userID, out balance) ? balance.ToString("0.00", CultureInfo.InvariantCulture) : T(s, "暂不可查询", "Unavailable");
            Label(ui, T(s, "猫币转账 · 本人余额：", "Coin transfer · Your balance: ") + current, 20, "0.06 0.72", "0.94 0.83");
            if (s.Page == "transferList")
            {
                Label(ui, T(s, "选择在线玩家 · 不收手续费", "Choose an online player · no fee"), 15, "0.06 0.65", "0.94 0.73");
                if (s.Recipients.Count == 0) Label(ui, T(s, "没有其他在线玩家。", "No other players online."), 16, "0.06 0.40", "0.94 0.60");
                for (int i = s.RecipientPage * 6; i < Math.Min(s.Recipients.Count, s.RecipientPage * 6 + 6); i++)
                {
                    int row = (i - s.RecipientPage * 6) / 2, column = (i - s.RecipientPage * 6) % 2;
                    float left = column == 0 ? 0.06f : 0.52f, top = 0.62f - row * 0.11f;
                    var target = OnlineRecipient(p, s.Recipients[i]);
                    string name = target == null ? T(s, "已离线（刷新列表）", "Offline (refresh list)") : SafeName(target.displayName);
                    Button(ui, s, (i + 1) + ". " + name, "choose " + i, F(left) + " " + F(top - 0.085f), F(left + 0.42f) + " " + F(top));
                }
                Button(ui, s, T(s, "上一页", "Previous"), "previous", "0.06 0.22", "0.28 0.31");
                Button(ui, s, T(s, "下一页", "Next"), "next", "0.31 0.22", "0.53 0.31");
                Button(ui, s, T(s, "刷新玩家", "Refresh players"), "transferRefresh", "0.56 0.22", "0.94 0.31");
            }
            else if (s.Page == "transferResult")
                Label(ui, s.Notice, 16, "0.06 0.29", "0.94 0.68");
            else
            {
                var target = OnlineRecipient(p, s.Recipient);
                Label(ui, T(s, "收款人：", "Recipient: ") + (target == null ? T(s, "已离线", "Offline") : SafeName(target.displayName)), 17, "0.06 0.58", "0.94 0.70");
                if (s.Page == "transferAmount")
                {
                    Label(ui, T(s, "输入金额（最多两位小数）后确认", "Enter an amount (up to 2 decimals), then review"), 15, "0.06 0.46", "0.94 0.57");
                    Panel(ui, "0.06 0.33", "0.48 0.43");
                    ui.Add(new CuiElement { Parent = Root, Name = "ServerMenu.Amount", Components = {
                        new CuiInputFieldComponent { Text = s.AmountDraft, FontSize = 18, Align = TextAnchor.MiddleLeft, Color = "1 1 1 1", CharsLimit = 15,
                            Command = Cmd(s, "amount") + " ", NeedsKeyboard = true },
                        new CuiRectTransformComponent { AnchorMin = "0.08 0.34", AnchorMax = "0.46 0.42" } } });
                    Button(ui, s, T(s, "核对转账", "Review transfer"), "review", "0.52 0.33", "0.94 0.43", Gold);
                    Button(ui, s, T(s, "重新选人", "Choose another"), "transfer", "0.06 0.22", "0.94 0.31");
                }
                else
                {
                    Label(ui, T(s, "金额：", "Amount: ") + s.TransferAmount.ToString("0.00", CultureInfo.InvariantCulture) + T(s, " 猫币\n手续费：0 · 确认后从本人余额扣除", " coins\nFee: 0 · deducted from your own balance"), 18, "0.06 0.37", "0.94 0.57");
                    Button(ui, s, T(s, "确认转账", "Confirm transfer"), "pay", "0.06 0.22", "0.48 0.33", Gold);
                    Button(ui, s, T(s, "修改金额", "Edit amount"), "edit", "0.52 0.22", "0.94 0.33");
                }
            }
            Button(ui, s, T(s, "返回首页", "Home"), "home", "0.06 0.115", "0.94 0.195");
        }
        private static string F(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        [ConsoleCommand("servermenu.transfers")]
        private void TransferReviews(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            if (!dataReady) { arg.ReplyWith("Menu data unavailable; inspect original runtime data before resolving."); return; }
            foreach (var r in saved.Transfers)
                if (r.State == "processing" || r.State == "review") arg.ReplyWith(r.Id + " " + r.State + " sender=" + r.Sender + " recipient=" + r.Recipient + " amount=" + r.Amount);
        }
        [ConsoleCommand("servermenu.transferresolve")]
        private void ResolveTransfer(ConsoleSystem.Arg arg)
        {
            if (!dataReady || arg.Connection != null || arg.Args == null || arg.Args.Length != 2) return;
            string id = arg.Args[0].ToString(), result = arg.Args[1].ToString();
            if (result != "settled" && result != "cancelled") return;
            if (transferById.TryGetValue(id, out var r) && (r.State == "processing" || r.State == "review"))
            {
                string old = r.State; SetTransferState(r, result);
                if (!SaveMenuData(record: r)) { SetTransferState(r, old); arg.ReplyWith("Save failed; review retained."); return; }
                arg.ReplyWith("Review closed; no balances modified. Confirm actual Economics outcome before resolving.");
            }
        }

        private static void Panel(CuiElementContainer ui, string min, string max) => ui.Add(new CuiPanel
        { Image = { Color = "0.12 0.16 0.20 1" }, RectTransform = { AnchorMin = min, AnchorMax = max } }, Root);
        private static void Label(CuiElementContainer ui, string text, int size, string min, string max, string color = "0.88 0.90 0.92 1") => ui.Add(new CuiLabel
        { Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleLeft, Color = color }, RectTransform = { AnchorMin = min, AnchorMax = max } }, Root);
        private static void Button(CuiElementContainer ui, Session s, string text, string action, string min, string max, string color = ButtonColor) => ui.Add(new CuiButton
        { Button = { Color = color, Command = Cmd(s, action) }, Text = { Text = text, FontSize = 16, Align = TextAnchor.MiddleCenter, Color = "0.97 0.97 0.97 1" },
            RectTransform = { AnchorMin = min, AnchorMax = max } }, Root);
        [ConsoleCommand("servermenu.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            int online, offline; PlayerCounts(out online, out offline);
            arg.ReplyWith("enabled=" + settings.Enabled + " open=" + sessions.Count + " economy=" + Loaded(Economics) +
                " clock=" + settings.ShowClock + " clockPlayers=" + clockTexts.Count + " gameTime=" + ClockText() + " transfer=" + settings.Transfer + " dataReady=" + dataReady + " online=" + online + " offline=" + offline + " knownPlayers=" + (online + offline) + " accountRefreshReady=" + accountRefreshReady + " accountRefreshBusy=" + (accountEnumerator != null) + " accountRefreshError=" + accountRefreshError + " shop=" + Loaded(GUIShop) + " mini=" + Loaded(PortableMini) + " daily=" + Loaded(DailyRewards) + " event=" + (Loaded(DailyRewards) && Equals(DailyRewards.Call("IsEventGiftAvailable"), true)) + " kits=" + Loaded(Kits) + " guide=" + Loaded(ServerInfo));
        }
// BEGIN LOCAL ACCOUNT SNAPSHOT (generated; edit src/shared/AccountSnapshot.cs)
// Local account-file confirmation, independently implemented for standard Economics snapshots.
// Call the account owner's save API first. This helper syncs/reads bytes; it never edits balances.
private static class AccountSnapshot
{
    public static bool TryNumber(object value, out decimal number)
    {
        number = 0;
        if (!(value is double) && !(value is float) && !(value is decimal) && !(value is long) && !(value is int)) return false;
        try
        {
            double raw = System.Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            if (double.IsNaN(raw) || double.IsInfinity(raw)) return false;
            if (!decimal.TryParse(raw.ToString("R", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number)) return false;
            number = decimal.Round(number, 2); return true;
        }
        catch { return false; }
    }
    public static bool Matches(string path, System.Collections.Generic.IDictionary<string, decimal> expected, out long bytes)
    {
        bytes = 0;
        if (expected == null || expected.Count == 0 || expected.Count > 32) return false;
        return Read(path, expected, out bytes);
    }
    public static bool HasBalances(string path, out long bytes)
    {
        return Read(path, null, out bytes);
    }
    private static bool Read(string path, System.Collections.Generic.IDictionary<string, decimal> expected, out long bytes)
    {
        bytes = 0;
        var found = new System.Collections.Generic.HashSet<string>();
        using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.Read))
        {
            stream.Flush(true); bytes = stream.Length;
            using (var text = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8))
            using (var reader = new Newtonsoft.Json.JsonTextReader(text))
            {
                bool balances = false, complete = false;
                if (!reader.Read() || reader.TokenType != Newtonsoft.Json.JsonToken.StartObject) return false;
                while (reader.Read())
                {
                    if (reader.TokenType == Newtonsoft.Json.JsonToken.EndObject && reader.Depth == 0) { complete = true; break; }
                    if (reader.TokenType != Newtonsoft.Json.JsonToken.PropertyName || reader.Depth != 1) return false;
                    string property = (string)reader.Value;
                    if (!reader.Read()) return false;
                    if (property != "Balances") { reader.Skip(); continue; }
                    if (balances || reader.TokenType != Newtonsoft.Json.JsonToken.StartObject) return false;
                    balances = true;
                    while (reader.Read() && !(reader.TokenType == Newtonsoft.Json.JsonToken.EndObject && reader.Depth == 1))
                    {
                        if (reader.TokenType != Newtonsoft.Json.JsonToken.PropertyName || reader.Depth != 2) return false;
                        string account = (string)reader.Value;
                        if (!reader.Read() || reader.TokenType != Newtonsoft.Json.JsonToken.Integer && reader.TokenType != Newtonsoft.Json.JsonToken.Float) return false;
                        if (expected != null && expected.TryGetValue(account, out decimal wanted))
                        {
                            if (!found.Add(account) || !TryNumber(reader.Value, out decimal actual) || actual != wanted) return false;
                        }
                    }
                    if (reader.TokenType != Newtonsoft.Json.JsonToken.EndObject || reader.Depth != 1) return false;
                }
                return complete && balances && (expected == null || found.Count == expected.Count) && !reader.Read();
            }
        }
    }
}
// END LOCAL ACCOUNT SNAPSHOT
// BEGIN LOCAL RECORD JOURNAL (generated; edit src/shared/RecordJournal.cs)
// Independently implemented local record journal. Embedded by tools/sync-record-journal.py.
// Only plain record values cross this boundary; no game objects or background threads.
private sealed class RecordJournal
{
    private const int MaximumRecordBytes = 1024 * 1024;
    private const long MaximumJournalBytes = 64L * 1024 * 1024;
    private readonly string path, scope;
    private bool dirty, faulted, incompleteTail;
    public long Sequence { get; private set; }
    public long Bytes { get; private set; }
    private sealed class Frame
    {
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public int Version = 1;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public string Scope;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public long Sequence;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken> Values;
    }
    // Keep encoded decimal digits without sacrificing very small/large game floats.
    // The default JToken reader also interprets ISO-looking player/item names as dates.
    private sealed class RecordReader : Newtonsoft.Json.JsonTextReader
    {
        private readonly string json;
        private int line = 1, lineStart;
        public RecordReader(string value) : base(new System.IO.StringReader(value))
        { json = value; DateParseHandling = Newtonsoft.Json.DateParseHandling.None; CloseInput = true; }
        private static bool NumberCharacter(char value)
        { return value >= '0' && value <= '9' || value == '+' || value == '-' || value == '.' || value == 'e' || value == 'E'; }
        public override bool Read()
        {
            bool result = base.Read();
            if (!result || TokenType != Newtonsoft.Json.JsonToken.Float || !(Value is double)) return result;
            while (line < LineNumber && lineStart < json.Length)
            {
                while (lineStart < json.Length && json[lineStart] != '\r' && json[lineStart] != '\n') lineStart++;
                if (lineStart < json.Length && json[lineStart++] == '\r' && lineStart < json.Length && json[lineStart] == '\n') lineStart++;
                line++;
            }
            int end = lineStart + LinePosition, start = end;
            if (end > json.Length) return result;
            while (start > lineStart && NumberCharacter(json[start - 1])) start--;
            if (start < end && decimal.TryParse(json.Substring(start, end - start), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out decimal exact) && exact != 0 && (double)exact == (double)Value)
                SetToken(Newtonsoft.Json.JsonToken.Float, exact, false);
            return result;
        }
    }
    public RecordJournal(string file, string identity, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply)
    {
        if (string.IsNullOrEmpty(identity) || checkpoint < 0) throw new System.IO.InvalidDataException("Invalid journal identity/checkpoint.");
        path = file; scope = identity; Sequence = checkpoint;
        if (!System.IO.File.Exists(path)) return;
        using (var stream = System.IO.File.OpenRead(path))
        using (var reader = new System.IO.BinaryReader(stream))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            Bytes = stream.Length;
            if (Bytes > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal size limit exceeded.");
            dirty = Bytes > 0;
            while (stream.Position < stream.Length)
            {
                // Only an incomplete last frame may be a torn append. Complete corruption fails closed.
                if (stream.Length - stream.Position < 8) { incompleteTail = true; break; }
                int length = reader.ReadInt32(), complement = reader.ReadInt32();
                if (length < 1 || length > MaximumRecordBytes || complement != ~length) throw new System.IO.InvalidDataException("Invalid journal length.");
                if (stream.Length - stream.Position < length + 32) { incompleteTail = true; break; }
                byte[] payload = reader.ReadBytes(length), checksum = reader.ReadBytes(32), actual = hash.ComputeHash(payload);
                for (int i = 0; i < actual.Length; i++) if (actual[i] != checksum[i]) throw new System.IO.InvalidDataException("Journal checksum mismatch.");
                Frame frame;
                using (var json = new RecordReader(System.Text.Encoding.UTF8.GetString(payload)))
                    frame = Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings
                    { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Frame>(json);
                if (frame == null || frame.Version != 1 || string.IsNullOrEmpty(frame.Scope) || frame.Sequence < 1 ||
                    frame.Values == null || frame.Values.Count < 1 || frame.Values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal frame.");
                foreach (var entry in frame.Values) if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Invalid journal key.");
                if (frame.Scope != scope || frame.Sequence <= checkpoint) continue;
                if (Sequence == long.MaxValue || frame.Sequence != Sequence + 1) throw new System.IO.InvalidDataException("Journal sequence gap.");
                foreach (var entry in frame.Values) apply(entry.Key, entry.Value);
                Sequence = frame.Sequence;
            }
        }
    }
    public void Append(string key, object value)
    { Append(new System.Collections.Generic.Dictionary<string, object> { [key] = value }); }
    public void Append(System.Collections.Generic.Dictionary<string, object> values)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; reload required.");
        if (incompleteTail) throw new System.IO.IOException("Checkpoint incomplete journal tail before appending.");
        try
        {
            if (values == null || values.Count < 1 || values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal batch.");
            var frame = new Frame { Scope = scope, Sequence = checked(Sequence + 1), Values = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken>() };
            foreach (var entry in values)
            {
                if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Empty journal key.");
                frame.Values.Add(entry.Key, entry.Value == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : Newtonsoft.Json.Linq.JToken.FromObject(entry.Value));
            }
            byte[] payload = System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(frame, Newtonsoft.Json.Formatting.None));
            if (payload.Length > MaximumRecordBytes || Bytes + payload.Length + 40 > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal capacity exceeded; checkpoint required.");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Append, System.IO.FileAccess.Write, System.IO.FileShare.Read))
            using (var writer = new System.IO.BinaryWriter(stream))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                writer.Write(payload.Length); writer.Write(~payload.Length); writer.Write(payload); writer.Write(hash.ComputeHash(payload));
                writer.Flush(); stream.Flush(true);
            }
            Bytes += payload.Length + 40; Sequence = frame.Sequence; dirty = true;
        }
        catch { faulted = true; throw; }
    }
    public void Checkpoint(System.Action<long> writeSnapshot, bool force = false)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; uncertain writes cannot be checkpointed.");
        if (!dirty && !force) return;
        try
        {
            // Snapshot atomically commits Sequence before truncation. Retained old frames cannot regress it.
            writeSnapshot(Sequence);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.Read)) stream.Flush(true);
            Bytes = 0; dirty = false; incompleteTail = false;
        }
        catch { faulted = true; throw; }
    }
}
// END LOCAL RECORD JOURNAL
    }
}
