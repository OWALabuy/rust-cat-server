using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Server Menu", "OWALabuy", "1.0.0")]
    [Description("Server menu HUD, in-game clock, quick actions, and Economics player transfer without WAL or cross-frame enumerators.")]
    public sealed class ServerMenu : RustPlugin
    {
        private const string PermissionTransfer = "servermenu.transfer";
        private const string PermissionShop = "guishop.use";

        private const string PanelName = "ServerMenu.Panel";
        private const string EntryName = "ServerMenu.Entry";
        private const string ClockName = "ServerMenu.Clock";

        private const string ColorBg = "0.075 0.10 0.13 0.98";
        private const string ColorSub = "0.12 0.16 0.20 1";
        private const string ColorGold = "0.65 0.47 0.25 1";
        private const string ColorBtn = "0.20 0.25 0.29 1";
        private const string ColorRed = "0.57 0.16 0.15 1";
        private const string ColorTitle = "0.94 0.86 0.70 1";
        private const string ColorText = "0.88 0.90 0.92 1";
        private const string ColorNotice = "0.88 0.80 0.65 1";

        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin GUIShop;
        [PluginReference] private Plugin PortableMini;
        [PluginReference] private Plugin DailyRewards;
        [PluginReference] private Plugin Kits;
        [PluginReference] private Plugin ServerInfo;

        private PluginConfig settings;
        private StoreData data;
        private bool ready;
        private bool dirty;

        private Timer clockTimer;
        private Timer saveTimer;

        // Cached known SteamIDs (populated once on init + incrementally on connect; zero cross-frame enumerators!)
        private readonly HashSet<ulong> knownAccounts = new HashSet<ulong>();
        private readonly Dictionary<ulong, MenuSession> sessions = new Dictionary<ulong, MenuSession>();
        private readonly Dictionary<ulong, bool> langZhOverride = new Dictionary<ulong, bool>();
        private readonly Dictionary<ulong, string> lastClockText = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, float> actionThrottle = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> connectedHinted = new HashSet<ulong>();

        #region Config & Data Models

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public bool ShowEntryButton = true;
            public string EntryAnchor = "1 1";
            public string EntryOffsetMin = "-126 -54";
            public string EntryOffsetMax = "-6 -26";
            public bool Shop = true;
            public bool Mini = true;
            public bool Daily = true;
            public bool Kits = true;
            public bool Guide = true;
            public bool Balance = true;
            public bool Transfer = true;
            public bool ShowClock = true;
            public string ClockAnchor = "1 1";
            public string ClockOffsetMin = "-126 -24";
            public string ClockOffsetMax = "-6 -4";
            public bool EventGift = true;
        }

        private sealed class TransferRecord
        {
            public string Id = string.Empty;
            public string State = "complete";
            public ulong Sender;
            public ulong Recipient;
            public decimal Amount;
            public double SenderBefore;
            public double RecipientBefore;
            public DateTime CreatedUtc;
        }

        private sealed class StoreData
        {
            public HashSet<ulong> HiddenEntries = new HashSet<ulong>();
            public HashSet<ulong> HiddenClocks = new HashSet<ulong>();
            public List<TransferRecord> Transfers = new List<TransferRecord>();
        }

        private sealed class MenuSession
        {
            public int Token;
            public string Page = "home";
            public string Notice = string.Empty;
            public string MiniInput = string.Empty;
            public int TransferPage;
            public ulong TransferTargetId;
            public string TransferTargetName = string.Empty;
            public string TransferAmountInput = string.Empty;
            public decimal TransferAmount;
            public List<KeyValuePair<ulong, string>> TransferCandidates = new List<KeyValuePair<ulong, string>>();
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
                PrintWarning("Invalid ServerMenu config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            permission.RegisterPermission(PermissionTransfer, this);
        }

        private void OnServerInitialized()
        {
            LoadStore();
            SnapshotKnownAccounts();
            ready = true;

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected) continue;
                knownAccounts.Add(p.userID);
                if (!p.IsDead() && !p.IsSleeping())
                {
                    RefreshEntryButton(p);
                    RefreshClockHud(p, FormatGameClock());
                }
            }

            clockTimer = timer.Every(2f, TickClocks);
            saveTimer = timer.Every(30f, () => SaveStore(false));
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void Unload()
        {
            ready = false;
            clockTimer?.Destroy();
            clockTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected) continue;
                CuiHelper.DestroyUi(p, PanelName);
                CuiHelper.DestroyUi(p, EntryName);
                CuiHelper.DestroyUi(p, ClockName);
            }

            SaveStore(false);
            sessions.Clear();
            langZhOverride.Clear();
            lastClockText.Clear();
            actionThrottle.Clear();
            connectedHinted.Clear();
            knownAccounts.Clear();
        }

        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin == null || sessions.Count == 0) return;
            foreach (ulong uid in new List<ulong>(sessions.Keys))
            {
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null) CloseMenu(p);
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc) return;
            knownAccounts.Add(player.userID);

            timer.Once(5f, () =>
            {
                if (player == null || !player.IsConnected || !ready || !settings.Enabled) return;
                if (connectedHinted.Add(player.userID))
                {
                    SendReply(player, IsZh(player)
                        ? "按 /menu 打开园区终端（F1 可绑定：bind f6 menu）。"
                        : "Type /menu for the facility terminal (F1: bind f6 menu).");
                }
                if (!player.IsDead() && !player.IsSleeping())
                {
                    RefreshEntryButton(player);
                    RefreshClockHud(player, FormatGameClock());
                }
            });
        }

        private void OnPlayerSleepEnded(BasePlayer player)
        {
            if (player == null || player.IsNpc || !ready || !settings.Enabled) return;
            RefreshEntryButton(player);
            RefreshClockHud(player, FormatGameClock());
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player == null || player.IsNpc) return;
            CloseMenu(player);
            CuiHelper.DestroyUi(player, EntryName);
            CuiHelper.DestroyUi(player, ClockName);
            lastClockText.Remove(player.userID);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            sessions.Remove(player.userID);
            langZhOverride.Remove(player.userID);
            lastClockText.Remove(player.userID);
            actionThrottle.Remove(player.userID);
            connectedHinted.Remove(player.userID);
            CuiHelper.DestroyUi(player, PanelName);
            CuiHelper.DestroyUi(player, EntryName);
            CuiHelper.DestroyUi(player, ClockName);
        }

        private void SnapshotKnownAccounts()
        {
            knownAccounts.Clear();
            foreach (BasePlayer p in BasePlayer.activePlayerList) if (p != null && !p.IsNpc) knownAccounts.Add(p.userID);
            foreach (BasePlayer p in BasePlayer.sleepingPlayerList) if (p != null && !p.IsNpc) knownAccounts.Add(p.userID);

            try
            {
                foreach (IPlayer ip in covalence.Players.All)
                {
                    if (ip != null && ulong.TryParse(ip.Id, out ulong uid) && uid.IsSteamId())
                    {
                        knownAccounts.Add(uid);
                    }
                }
            }
            catch { }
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
                PrintWarning("Could not load ServerMenu data; starting fresh: " + ex.Message);
            }

            data = loaded ?? new StoreData();
            if (data.HiddenEntries == null) data.HiddenEntries = new HashSet<ulong>();
            if (data.HiddenClocks == null) data.HiddenClocks = new HashSet<ulong>();
            if (data.Transfers == null) data.Transfers = new List<TransferRecord>();
            TrimFinishedTransfers();
        }

        private void TrimFinishedTransfers()
        {
            int finished = 0;
            for (int i = 0; i < data.Transfers.Count; i++)
            {
                if (IsFinishedTransfer(data.Transfers[i])) finished++;
            }
            if (finished <= 500) return;

            int toDrop = finished - 500;
            for (int i = 0; i < data.Transfers.Count && toDrop > 0; )
            {
                if (IsFinishedTransfer(data.Transfers[i]))
                {
                    data.Transfers.RemoveAt(i);
                    toDrop--;
                    dirty = true;
                }
                else i++;
            }
        }

        private static bool IsFinishedTransfer(TransferRecord r)
        {
            return r != null && r.State != "processing" && r.State != "review";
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
                PrintError("Failed to save ServerMenu data: " + ex.Message);
            }
        }

        #endregion

        #region Persistent HUD (Clock & Entry Button)

        private void TickClocks()
        {
            if (!ready || !settings.Enabled || !settings.ShowClock) return;
            string timeText = FormatGameClock();

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected || p.IsDead() || p.IsSleeping()) continue;
                RefreshClockHud(p, timeText);
            }
        }

        private void RefreshClockHud(BasePlayer player, string timeText)
        {
            if (player == null || !player.IsConnected) return;
            if (!settings.Enabled || !settings.ShowClock || data.HiddenClocks.Contains(player.userID))
            {
                if (lastClockText.Remove(player.userID)) CuiHelper.DestroyUi(player, ClockName);
                return;
            }

            if (lastClockText.TryGetValue(player.userID, out string prev) && prev == timeText) return;
            lastClockText[player.userID] = timeText;

            CuiHelper.DestroyUi(player, ClockName);
            var ui = new CuiElementContainer();
            ui.Add(new CuiLabel
            {
                Text = { Text = timeText, FontSize = 12, Align = TextAnchor.MiddleRight, Color = "0.94 0.86 0.70 0.90" },
                RectTransform =
                {
                    AnchorMin = settings.ClockAnchor,
                    AnchorMax = settings.ClockAnchor,
                    OffsetMin = settings.ClockOffsetMin,
                    OffsetMax = settings.ClockOffsetMax
                }
            }, "Hud", ClockName);
            CuiHelper.AddUi(player, ui);
        }

        private void RefreshEntryButton(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            CuiHelper.DestroyUi(player, EntryName);

            if (!settings.Enabled || !settings.ShowEntryButton || data.HiddenEntries.Contains(player.userID)) return;
            if (player.IsDead() || player.IsSleeping() || sessions.ContainsKey(player.userID)) return;

            var ui = new CuiElementContainer();
            ui.Add(new CuiButton
            {
                Button = { Color = "0.12 0.16 0.20 0.90", Command = "servermenu.open" },
                RectTransform =
                {
                    AnchorMin = settings.EntryAnchor,
                    AnchorMax = settings.EntryAnchor,
                    OffsetMin = settings.EntryOffsetMin,
                    OffsetMax = settings.EntryOffsetMax
                },
                Text = { Text = IsZh(player) ? "园区终端" : "Menu", FontSize = 14, Align = TextAnchor.MiddleCenter, Color = ColorTitle }
            }, "Overlay", EntryName);
            CuiHelper.AddUi(player, ui);
        }

        private static string FormatGameClock()
        {
            TOD_Sky sky = TOD_Sky.Instance;
            if (sky == null || float.IsNaN(sky.Cycle.Hour)) return "--:--";
            float h = Mathf.Repeat(sky.Cycle.Hour, 24f);
            int hours = Mathf.FloorToInt(h);
            int mins = Mathf.FloorToInt((h - hours) * 60f);
            return $"{hours:00}:{mins:00}";
        }

        #endregion

        #region Commands

        [ChatCommand("menu")]
        private void CmdChatMenu(BasePlayer player, string cmd, string[] args)
        {
            if (player == null || player.IsNpc || !player.IsConnected || !ready || !settings.Enabled) return;

            if (args == null || args.Length == 0)
            {
                ToggleMenu(player);
                return;
            }

            string sub = args[0].ToLowerInvariant();
            if (sub == "button")
            {
                if (data.HiddenEntries.Contains(player.userID)) data.HiddenEntries.Remove(player.userID);
                else data.HiddenEntries.Add(player.userID);
                dirty = true;
                RefreshEntryButton(player);
                SendReply(player, IsZh(player)
                    ? $"终端按钮：{(data.HiddenEntries.Contains(player.userID) ? "已隐藏" : "已显示")}。"
                    : $"Menu button: {(data.HiddenEntries.Contains(player.userID) ? "Hidden" : "Visible")}.");
                return;
            }

            if (sub == "clock")
            {
                TogglePlayerClock(player);
                SendReply(player, IsZh(player)
                    ? $"右上角时钟：{(data.HiddenClocks.Contains(player.userID) ? "已关闭" : "已开启")}。"
                    : $"Clock HUD: {(data.HiddenClocks.Contains(player.userID) ? "Off" : "On")}.");
                return;
            }

            SendReply(player, "/menu | /menu button | /menu clock");
        }

        [ConsoleCommand("servermenu.open")]
        private void CmdConsoleMenuOpen(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || player.IsNpc || !player.IsConnected || !ready || !settings.Enabled) return;
            ToggleMenu(player);
        }

        [ConsoleCommand("menu")]
        private void CmdConsoleMenu(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || player.IsNpc || !player.IsConnected || !ready || !settings.Enabled) return;
            if (arg.HasArgs(1)) return;
            ToggleMenu(player);
        }

        [ConsoleCommand("global.menu")]
        private void CmdConsoleGlobalMenu(ConsoleSystem.Arg arg)
        {
            CmdConsoleMenu(arg);
        }

        [ConsoleCommand("servermenu.action")]
        private void CmdMenuAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsConnected || !ready || !settings.Enabled) return;
            if (!sessions.TryGetValue(player.userID, out MenuSession session)) return;

            int token = arg.GetInt(0, 0);
            if (token != session.Token) return;

            string action = arg.GetString(1, string.Empty).ToLowerInvariant();
            bool isInput = action == "miniinput" || action == "amountinput";

            if (!isInput)
            {
                float now = Time.realtimeSinceStartup;
                if (actionThrottle.TryGetValue(player.userID, out float last) && now - last < 0.25f) return;
                actionThrottle[player.userID] = now;
            }

            switch (action)
            {
                case "close":
                    CloseMenu(player);
                    return;
                case "lang":
                    langZhOverride[player.userID] = !IsZh(player);
                    RefreshEntryButton(player);
                    break;
                case "home":
                case "refresh":
                    session.Page = "home";
                    session.Notice = string.Empty;
                    break;
                case "shop":
                    if (settings.Shop && GUIShop != null && GUIShop.IsLoaded && permission.UserHasPermission(player.UserIDString, PermissionShop))
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/shop");
                        return;
                    }
                    session.Notice = IsZh(player) ? "商店暂不可用。" : "Shop unavailable.";
                    break;
                case "daily":
                    if (settings.Daily && DailyRewards != null && DailyRewards.IsLoaded && DailyRewards.Call("IsServerMenuAvailable") is bool ok && ok)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/daily");
                        return;
                    }
                    session.Notice = IsZh(player) ? "每日打卡暂不可用。" : "Daily check-in unavailable.";
                    break;
                case "events":
                    if (settings.EventGift && DailyRewards != null && DailyRewards.IsLoaded && DailyRewards.Call("IsEventGiftAvailable") is bool evOk && evOk)
                    {
                        CloseMenu(player);
                        DailyRewards.Call("OpenEventGift", player);
                        return;
                    }
                    session.Notice = IsZh(player) ? "当前没有开放中的活动礼包。" : "No active event gifts.";
                    break;
                case "kits":
                    if (settings.Kits && Kits != null && Kits.IsLoaded)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/kit");
                        return;
                    }
                    session.Notice = IsZh(player) ? "礼包系统暂不可用。" : "Kits unavailable.";
                    break;
                case "guide":
                    if (settings.Guide && ServerInfo != null && ServerInfo.IsLoaded)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/info");
                        return;
                    }
                    session.Notice = IsZh(player) ? "访客手册暂不可用。" : "Handbook unavailable.";
                    break;
                case "clock":
                    TogglePlayerClock(player);
                    break;
                case "miniconfirm":
                    if (settings.Mini && PortableMini != null && PortableMini.IsLoaded)
                    {
                        session.Page = "confirm";
                        session.Notice = string.Empty;
                    }
                    break;
                case "minirun":
                    if (settings.Mini && PortableMini != null && PortableMini.IsLoaded)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/mini");
                        return;
                    }
                    break;
                case "minisettings":
                    if (settings.Mini && PortableMini != null && PortableMini.IsLoaded)
                    {
                        session.Page = "settings";
                        session.MiniInput = string.Empty;
                        session.Notice = string.Empty;
                    }
                    break;
                case "miniinput":
                    session.MiniInput = arg.GetString(2, string.Empty).Trim();
                    return;
                case "minisave":
                    HandleMiniSetting(player, session, session.MiniInput);
                    break;
                case "minireset":
                    HandleMiniSetting(player, session, "reset");
                    break;
                case "transfer":
                case "transferrefresh":
                    if (!CanUseTransfer(player))
                    {
                        session.Notice = IsZh(player) ? "转账功能暂不可用。" : "Transfers unavailable.";
                        break;
                    }
                    BuildTransferCandidates(player, session);
                    session.Page = "transferList";
                    session.TransferPage = 0;
                    session.Notice = string.Empty;
                    break;
                case "transferprev":
                    session.TransferPage = Math.Max(0, session.TransferPage - 1);
                    break;
                case "transfernext":
                    int pages = Math.Max(1, (session.TransferCandidates.Count + 5) / 6);
                    session.TransferPage = Math.Min(pages - 1, session.TransferPage + 1);
                    break;
                case "transferpick":
                    int idx = arg.GetInt(2, -1);
                    if (idx >= 0 && idx < session.TransferCandidates.Count)
                    {
                        session.TransferTargetId = session.TransferCandidates[idx].Key;
                        session.TransferTargetName = session.TransferCandidates[idx].Value;
                        session.TransferAmountInput = string.Empty;
                        session.Page = "transferAmount";
                        session.Notice = string.Empty;
                    }
                    break;
                case "amountinput":
                    session.TransferAmountInput = arg.GetString(2, string.Empty).Trim();
                    return;
                case "transferreview":
                    if (TryParseTransferAmount(session.TransferAmountInput, out decimal amount))
                    {
                        session.TransferAmount = amount;
                        session.Page = "transferConfirm";
                        session.Notice = string.Empty;
                    }
                    else
                    {
                        session.Notice = IsZh(player) ? "请输入大于 0 的金额（最多两位小数）。" : "Enter a positive amount (up to 2 decimals).";
                    }
                    break;
                case "transferedit":
                    session.Page = "transferAmount";
                    session.Notice = string.Empty;
                    break;
                case "transferexecute":
                    ExecuteTransfer(player, session);
                    break;
            }

            RenderMenu(player, session);
        }

        [ConsoleCommand("servermenu.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            int online = CountOnlinePlayers();
            int offline = Math.Max(0, knownAccounts.Count - online);
            arg.ReplyWith(
                $"enabled={settings.Enabled} open={sessions.Count} clockPlayers={lastClockText.Count} " +
                $"gameTime={FormatGameClock()} online={online} offline={offline} " +
                $"deps: Econ={Economics?.IsLoaded == true} Shop={GUIShop?.IsLoaded == true} Mini={PortableMini?.IsLoaded == true} Daily={DailyRewards?.IsLoaded == true}");
        }

        [ConsoleCommand("servermenu.transfers")]
        private void CmdTransfers(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            var lines = new List<string>();
            foreach (TransferRecord r in data.Transfers)
            {
                if (r.State == "processing" || r.State == "review")
                {
                    lines.Add($"id={r.Id} state={r.State} sender={r.Sender} recipient={r.Recipient} amount={r.Amount:0.##}");
                }
            }
            arg.ReplyWith(lines.Count == 0 ? "No open transfers." : string.Join("\n", lines));
        }

        [ConsoleCommand("servermenu.transferresolve")]
        private void CmdTransferResolve(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            string id = arg.GetString(0, string.Empty);
            string state = arg.GetString(1, string.Empty).ToLowerInvariant();
            if (string.IsNullOrEmpty(id) || (state != "settled" && state != "cancelled"))
            {
                arg.ReplyWith("Usage: servermenu.transferresolve <id> settled|cancelled");
                return;
            }
            TransferRecord rec = data.Transfers.Find(t => t.Id == id);
            if (rec == null || (rec.State != "processing" && rec.State != "review"))
            {
                arg.ReplyWith("No open transfer found for id=" + id);
                return;
            }
            rec.State = state;
            dirty = true;
            SaveStore(true);
            arg.ReplyWith($"Transfer {id} marked {state}.");
        }

        #endregion

        #region Transfer & Mini Settings Logic

        private void HandleMiniSetting(BasePlayer player, MenuSession session, string value)
        {
            if (PortableMini == null || !PortableMini.IsLoaded)
            {
                session.Notice = IsZh(player) ? "随身飞机暂不可用。" : "Minicopter service unavailable.";
                return;
            }
            bool ok = PortableMini.Call("SetServerMenuStowTime", player, value) is bool b && b;
            session.Notice = ok
                ? (IsZh(player) ? "自动收回时长已更新。" : "Auto-stow timer updated.")
                : (IsZh(player) ? "请输入 1-3600 的整数秒数。" : "Enter a whole number between 1 and 3600.");
        }

        private void BuildTransferCandidates(BasePlayer player, MenuSession session)
        {
            session.TransferCandidates.Clear();
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected || p.userID == player.userID) continue;
                session.TransferCandidates.Add(new KeyValuePair<ulong, string>(p.userID, p.displayName ?? p.UserIDString));
            }
            session.TransferCandidates.Sort((a, b) => string.Compare(a.Value, b.Value, StringComparison.OrdinalIgnoreCase));
        }

        private void ExecuteTransfer(BasePlayer player, MenuSession session)
        {
            // Rotate token immediately to prevent double-submit/reentrancy
            session.Token = UnityEngine.Random.Range(100000, 999999);
            session.Page = "transferResult";

            bool zh = IsZh(player);
            if (!CanUseTransfer(player) || Economics == null || !Economics.IsLoaded)
            {
                session.Notice = zh ? "经济服务暂不可用，未扣款。" : "Economy unavailable. No coins charged.";
                return;
            }

            if (HasUnresolvedTransfer(player.userID) || HasUnresolvedTransfer(session.TransferTargetId))
            {
                session.Notice = zh ? "存在未结清转账，请先联系管理员。" : "Pending transfer audit; contact staff first.";
                return;
            }

            BasePlayer target = BasePlayer.FindByID(session.TransferTargetId);
            if (target == null || !target.IsConnected)
            {
                session.Notice = zh ? "对方刚离线，转账取消。" : "Recipient went offline. Transfer cancelled.";
                return;
            }

            double amountD = (double)session.TransferAmount;
            double senderBefore = GetBalance(player.UserIDString);
            double recipientBefore = GetBalance(target.UserIDString);

            if (senderBefore < amountD)
            {
                session.Notice = zh ? "钱包空了，猫币不够。" : "Not enough Cat Coins.";
                return;
            }

            double limit = ReadEconomicsBalanceLimit();
            if (limit > 0 && recipientBefore + amountD > limit)
            {
                session.Notice = zh ? "对方钱包装不下了，转账取消。" : "Recipient wallet would exceed cap.";
                return;
            }

            var rec = new TransferRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                State = "processing",
                Sender = player.userID,
                Recipient = target.userID,
                Amount = session.TransferAmount,
                SenderBefore = senderBefore,
                RecipientBefore = recipientBefore,
                CreatedUtc = DateTime.UtcNow
            };
            data.Transfers.Add(rec);
            dirty = true;

            try
            {
                bool ok = Economics.Call("Transfer", player.UserIDString, target.UserIDString, amountD) is bool b && b;
                if (ok)
                {
                    rec.State = "complete";
                    TrimFinishedTransfers();
                    SaveStore(false);
                    session.Notice = zh
                        ? $"已向 {session.TransferTargetName} 转出 {session.TransferAmount:0.##} 猫币（0 手续费）。"
                        : $"Sent {session.TransferAmount:0.##} Cat Coins to {session.TransferTargetName} (0 fee).";
                    SendReply(target, IsZh(target)
                        ? $"收到 {player.displayName} 转来的 {session.TransferAmount:0.##} 猫币。"
                        : $"Received {session.TransferAmount:0.##} Cat Coins from {player.displayName}.");
                    return;
                }

                double senderAfter = GetBalance(player.UserIDString);
                double recipientAfter = GetBalance(target.UserIDString);
                if (Math.Abs(senderAfter - senderBefore) < 0.001 && Math.Abs(recipientAfter - recipientBefore) < 0.001)
                {
                    rec.State = "cancelled";
                    SaveStore(false);
                    session.Notice = zh ? "转账未通过，余额未变动。" : "Transfer declined. Balances unchanged.";
                }
                else
                {
                    rec.State = "review";
                    SaveStore(true);
                    session.Notice = zh ? "转账结果待核实，请勿重复提交并联系管理员。" : "Transfer status unclear. Do not retry; contact staff.";
                }
            }
            catch (Exception ex)
            {
                PrintError("ServerMenu transfer error: " + ex);
                rec.State = "review";
                SaveStore(true);
                session.Notice = zh ? "转账异常，已记录待核对。" : "Transfer error logged for staff review.";
            }
        }

        private bool HasUnresolvedTransfer(ulong userId)
        {
            for (int i = 0; i < data.Transfers.Count; i++)
            {
                TransferRecord r = data.Transfers[i];
                if ((r.Sender == userId || r.Recipient == userId) && (r.State == "processing" || r.State == "review"))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryParseTransferAmount(string raw, out decimal amount)
        {
            amount = 0m;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out amount)) return false;
            if (amount <= 0m || amount > 9999999999.99m) return false;
            return decimal.Round(amount, 2) == amount;
        }

        #endregion

        #region Menu CUI Rendering

        private void ToggleMenu(BasePlayer player)
        {
            if (sessions.ContainsKey(player.userID))
            {
                CloseMenu(player);
                return;
            }
            var session = new MenuSession
            {
                Token = UnityEngine.Random.Range(100000, 999999),
                Page = "home"
            };
            sessions[player.userID] = session;
            CuiHelper.DestroyUi(player, EntryName);
            RenderMenu(player, session);
        }

        private void CloseMenu(BasePlayer player)
        {
            if (player == null) return;
            sessions.Remove(player.userID);
            CuiHelper.DestroyUi(player, PanelName);
            if (player.IsConnected && !player.IsDead() && !player.IsSleeping())
            {
                RefreshEntryButton(player);
            }
        }

        private void TogglePlayerClock(BasePlayer player)
        {
            if (data.HiddenClocks.Contains(player.userID)) data.HiddenClocks.Remove(player.userID);
            else data.HiddenClocks.Add(player.userID);
            dirty = true;
            RefreshClockHud(player, FormatGameClock());
        }

        private void RenderMenu(BasePlayer player, MenuSession session)
        {
            if (player == null || !player.IsConnected) return;

            bool zh = IsZh(player);
            string cmd = $"servermenu.action {session.Token} ";

            CuiHelper.DestroyUi(player, PanelName);
            var ui = new CuiElementContainer();

            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBg },
                RectTransform = { AnchorMin = "0.15 0.175", AnchorMax = "0.85 0.825" },
                CursorEnabled = true
            }, "Overlay", PanelName);

            // Top bar
            AddLabel(ui, PanelName, "0.04 0.86", "0.70 0.96", zh ? "小猫咪 PVE · 园区终端" : "CatServer PvE · Terminal", 22, TextAnchor.MiddleLeft, ColorTitle);
            AddButton(ui, PanelName, "0.73 0.87", "0.87 0.95", ColorBtn, cmd + "lang", zh ? "EN" : "中文", 13);
            AddButton(ui, PanelName, "0.89 0.87", "0.97 0.95", ColorRed, cmd + "close", zh ? "关闭" : "Close", 13);

            if (session.Page == "home")
            {
                RenderHomePage(ui, player, cmd, zh);
            }
            else if (session.Page == "confirm")
            {
                RenderMiniConfirmPage(ui, cmd, zh);
            }
            else if (session.Page == "settings")
            {
                RenderMiniSettingsPage(ui, player, session, cmd, zh);
            }
            else if (session.Page == "transferList")
            {
                RenderTransferListPage(ui, session, cmd, zh);
            }
            else if (session.Page == "transferAmount")
            {
                RenderTransferAmountPage(ui, session, cmd, zh);
            }
            else if (session.Page == "transferConfirm")
            {
                RenderTransferConfirmPage(ui, session, cmd, zh);
            }
            else if (session.Page == "transferResult")
            {
                AddLabel(ui, PanelName, "0.08 0.45", "0.92 0.65", session.Notice, 16, TextAnchor.MiddleCenter, ColorTitle);
                AddButton(ui, PanelName, "0.38 0.25", "0.62 0.36", ColorGold, cmd + "home", zh ? "返回首页" : "Home", 14);
            }

            if (!string.IsNullOrEmpty(session.Notice) && session.Page != "transferResult")
            {
                AddLabel(ui, PanelName, "0.04 0.025", "0.96 0.095", session.Notice, 13, TextAnchor.MiddleLeft, ColorNotice);
            }

            CuiHelper.AddUi(player, ui);
        }

        private void RenderHomePage(CuiElementContainer ui, BasePlayer player, string cmd, bool zh)
        {
            // Balance + Transfer + Refresh
            string balText = settings.Balance && Economics != null && Economics.IsLoaded
                ? (zh ? $"猫币余额：{GetBalance(player.UserIDString):0.##}" : $"Cat Coins: {GetBalance(player.UserIDString):0.##}")
                : (zh ? "余额：暂不可用" : "Balance: unavailable");
            AddLabel(ui, PanelName, "0.04 0.785", "0.60 0.85", balText, 17, TextAnchor.MiddleLeft, ColorTitle);

            if (CanUseTransfer(player))
            {
                AddButton(ui, PanelName, "0.62 0.79", "0.78 0.85", ColorGold, cmd + "transfer", zh ? "转账" : "Transfer", 13);
            }
            AddButton(ui, PanelName, "0.80 0.79", "0.96 0.85", ColorBtn, cmd + "refresh", zh ? "刷新" : "Refresh", 13);

            int online = CountOnlinePlayers();
            int offline = Math.Max(0, knownAccounts.Count - online);
            string popText = zh ? $"在线：{online}  |  离线：{offline}" : $"Online: {online}  |  Offline: {offline}";
            AddLabel(ui, PanelName, "0.04 0.735", "0.96 0.785", popText, 14, TextAnchor.MiddleLeft, ColorText);

            // Left panel: Shop & Rewards
            ui.Add(new CuiPanel { Image = { Color = ColorSub }, RectTransform = { AnchorMin = "0.035 0.32", AnchorMax = "0.48 0.73" } }, PanelName);
            AddLabel(ui, PanelName, "0.055 0.64", "0.46 0.71", zh ? "商店与补贴" : "Shop & Perks", 16, TextAnchor.MiddleLeft, ColorTitle);
            AddButton(ui, PanelName, "0.055 0.55", "0.46 0.62", ColorGold, cmd + "shop", zh ? "园区商店" : "Open Shop", 14);
            AddButton(ui, PanelName, "0.055 0.435", "0.255 0.50", ColorBtn, cmd + "daily", zh ? "每日打卡" : "Daily Check-In", 13);
            AddButton(ui, PanelName, "0.27 0.435", "0.46 0.50", ColorBtn, cmd + "kits", zh ? "入门礼包" : "Kits", 13);

            int giftCount = settings.EventGift && DailyRewards != null && DailyRewards.IsLoaded && DailyRewards.Call("GetEventGiftCount", player) is int gc ? gc : 0;
            string evLabel = zh ? (giftCount > 0 ? $"活动礼包 ({giftCount})" : "活动礼包") : (giftCount > 0 ? $"Event Gifts ({giftCount})" : "Event Gifts");
            AddButton(ui, PanelName, "0.055 0.345", "0.46 0.42", giftCount > 0 ? ColorRed : ColorBtn, cmd + "events", evLabel, 13);

            // Right panel: Personal Travel
            ui.Add(new CuiPanel { Image = { Color = ColorSub }, RectTransform = { AnchorMin = "0.50 0.32", AnchorMax = "0.965 0.73" } }, PanelName);
            AddLabel(ui, PanelName, "0.52 0.64", "0.945 0.71", zh ? "个人出行" : "Personal Flight", 16, TextAnchor.MiddleLeft, ColorTitle);
            AddButton(ui, PanelName, "0.52 0.50", "0.945 0.61", ColorGold, cmd + "miniconfirm", zh ? "唤出 / 召回个人飞机" : "Summon / Recall Mini", 14);
            AddButton(ui, PanelName, "0.52 0.345", "0.945 0.43", ColorBtn, cmd + "minisettings", zh ? "自动收回时长设置" : "Auto-Stow Timer", 13);

            // Bottom panel: Guide & Clock
            ui.Add(new CuiPanel { Image = { Color = ColorSub }, RectTransform = { AnchorMin = "0.035 0.12", AnchorMax = "0.965 0.29" } }, PanelName);
            AddButton(ui, PanelName, "0.055 0.155", "0.30 0.255", ColorBtn, cmd + "guide", zh ? "访客手册 /info" : "Handbook /info", 14);
            AddLabel(ui, PanelName, "0.32 0.155", "0.64 0.255", (zh ? "园区时间：" : "Time: ") + FormatGameClock(), 14, TextAnchor.MiddleCenter, ColorText);
            bool clockOn = settings.ShowClock && !data.HiddenClocks.Contains(player.userID);
            AddButton(ui, PanelName, "0.66 0.155", "0.94 0.255", ColorBtn, cmd + "clock",
                zh ? $"右上角时钟：{(clockOn ? "开" : "关")}" : $"HUD Clock: {(clockOn ? "On" : "Off")}", 13);
        }

        private void RenderMiniConfirmPage(CuiElementContainer ui, string cmd, bool zh)
        {
            string body = zh
                ? "确认唤出或召回个人飞机？\n若原机正在空中，机上乘客将就地体验自由落体。"
                : "Summon or recall your personal mini?\nAnyone aboard mid-air will experience immediate gravity.";
            AddLabel(ui, PanelName, "0.10 0.40", "0.90 0.72", body, 16, TextAnchor.MiddleCenter, ColorText);
            AddButton(ui, PanelName, "0.20 0.16", "0.48 0.27", ColorGold, cmd + "minirun", zh ? "确认 /mini" : "Confirm /mini", 15);
            AddButton(ui, PanelName, "0.52 0.16", "0.80 0.27", ColorBtn, cmd + "home", zh ? "取消" : "Cancel", 15);
        }

        private void RenderMiniSettingsPage(CuiElementContainer ui, BasePlayer player, MenuSession session, string cmd, bool zh)
        {
            string current = "?";
            bool isDef = true;
            if (PortableMini?.Call("GetServerMenuState", player) is Dictionary<string, object> state)
            {
                if (state.TryGetValue("Seconds", out object s)) current = Convert.ToSingle(s, CultureInfo.InvariantCulture).ToString("0", CultureInfo.InvariantCulture);
                if (state.TryGetValue("UsesDefault", out object d) && d is bool b) isDef = b;
            }

            AddLabel(ui, PanelName, "0.10 0.66", "0.90 0.76",
                zh ? $"当前离机自动收回时间：{current} 秒{(isDef ? "（默认）" : string.Empty)}" : $"Current auto-stow: {current}s{(isDef ? " (default)" : string.Empty)}",
                16, TextAnchor.MiddleLeft, ColorTitle);

            ui.Add(new CuiPanel { Image = { Color = ColorSub }, RectTransform = { AnchorMin = "0.10 0.50", AnchorMax = "0.50 0.60" } }, PanelName, "ServerMenu.InputBox");
            ui.Add(new CuiElement
            {
                Name = "ServerMenu.Input",
                Parent = "ServerMenu.InputBox",
                Components =
                {
                    new CuiInputFieldComponent { Text = session.MiniInput, CharsLimit = 4, FontSize = 15, Align = TextAnchor.MiddleLeft, Color = "1 1 1 1", Command = cmd + "miniinput " },
                    new CuiRectTransformComponent { AnchorMin = "0.05 0.05", AnchorMax = "0.95 0.95" }
                }
            });

            AddButton(ui, PanelName, "0.54 0.50", "0.72 0.60", ColorGold, cmd + "minisave", zh ? "保存" : "Save", 14);
            AddButton(ui, PanelName, "0.74 0.50", "0.92 0.60", ColorBtn, cmd + "minireset", zh ? "恢复默认" : "Default", 13);
            AddButton(ui, PanelName, "0.10 0.20", "0.30 0.30", ColorBtn, cmd + "home", zh ? "返回" : "Back", 14);
        }

        private void RenderTransferListPage(CuiElementContainer ui, MenuSession session, string cmd, bool zh)
        {
            AddLabel(ui, PanelName, "0.04 0.76", "0.70 0.84", zh ? "选择在线收款玩家（0 手续费）" : "Select online recipient (0 fee)", 16, TextAnchor.MiddleLeft, ColorTitle);
            AddButton(ui, PanelName, "0.74 0.76", "0.96 0.84", ColorBtn, cmd + "transferrefresh", zh ? "刷新名单" : "Refresh", 13);

            int pages = Math.Max(1, (session.TransferCandidates.Count + 5) / 6);
            session.TransferPage = Mathf.Clamp(session.TransferPage, 0, pages - 1);
            int start = session.TransferPage * 6;

            if (session.TransferCandidates.Count == 0)
            {
                AddLabel(ui, PanelName, "0.10 0.45", "0.90 0.60", zh ? "当前没有其他在线玩家。" : "No other online players.", 15, TextAnchor.MiddleCenter, ColorText);
            }
            else
            {
                for (int i = 0; i < 6 && start + i < session.TransferCandidates.Count; i++)
                {
                    int idx = start + i;
                    int row = i / 2;
                    int col = i % 2;
                    float left = col == 0 ? 0.06f : 0.52f;
                    float top = 0.70f - row * 0.14f;
                    AddButton(ui, PanelName, $"{left:0.###} {top - 0.11f:0.###}", $"{left + 0.42f:0.###} {top:0.###}", ColorSub, cmd + "transferpick " + idx, session.TransferCandidates[idx].Value, 14);
                }
            }

            AddButton(ui, PanelName, "0.06 0.14", "0.24 0.23", ColorBtn, cmd + "transferprev", zh ? "上一页" : "Prev", 13);
            AddLabel(ui, PanelName, "0.26 0.14", "0.52 0.23", $"{session.TransferPage + 1} / {pages}", 13, TextAnchor.MiddleCenter, ColorText);
            AddButton(ui, PanelName, "0.54 0.14", "0.72 0.23", ColorBtn, cmd + "transfernext", zh ? "下一页" : "Next", 13);
            AddButton(ui, PanelName, "0.76 0.14", "0.94 0.23", ColorBtn, cmd + "home", zh ? "返回" : "Home", 13);
        }

        private void RenderTransferAmountPage(CuiElementContainer ui, MenuSession session, string cmd, bool zh)
        {
            AddLabel(ui, PanelName, "0.10 0.66", "0.90 0.76", (zh ? "收款人：" : "Recipient: ") + session.TransferTargetName, 17, TextAnchor.MiddleLeft, ColorTitle);

            ui.Add(new CuiPanel { Image = { Color = ColorSub }, RectTransform = { AnchorMin = "0.10 0.50", AnchorMax = "0.56 0.60" } }, PanelName, "ServerMenu.AmountBox");
            ui.Add(new CuiElement
            {
                Name = "ServerMenu.Amount",
                Parent = "ServerMenu.AmountBox",
                Components =
                {
                    new CuiInputFieldComponent { Text = session.TransferAmountInput, CharsLimit = 15, FontSize = 15, Align = TextAnchor.MiddleLeft, Color = "1 1 1 1", Command = cmd + "amountinput " },
                    new CuiRectTransformComponent { AnchorMin = "0.05 0.05", AnchorMax = "0.95 0.95" }
                }
            });

            AddButton(ui, PanelName, "0.60 0.50", "0.90 0.60", ColorGold, cmd + "transferreview", zh ? "核对转账" : "Review transfer", 14);
            AddButton(ui, PanelName, "0.10 0.20", "0.34 0.30", ColorBtn, cmd + "transfer", zh ? "换其他人" : "Choose another", 13);
            AddButton(ui, PanelName, "0.38 0.20", "0.58 0.30", ColorBtn, cmd + "home", zh ? "返回首页" : "Home", 13);
        }

        private void RenderTransferConfirmPage(CuiElementContainer ui, MenuSession session, string cmd, bool zh)
        {
            string summary = zh
                ? $"确认向 {session.TransferTargetName} 转出 {session.TransferAmount:0.##} 猫币？（0 手续费）"
                : $"Send {session.TransferAmount:0.##} Cat Coins to {session.TransferTargetName}? (0 fee)";
            AddLabel(ui, PanelName, "0.10 0.45", "0.90 0.72", summary, 17, TextAnchor.MiddleCenter, ColorTitle);
            AddButton(ui, PanelName, "0.16 0.20", "0.46 0.32", ColorGold, cmd + "transferexecute", zh ? "确认转账" : "Confirm transfer", 15);
            AddButton(ui, PanelName, "0.50 0.20", "0.70 0.32", ColorBtn, cmd + "transferedit", zh ? "修改金额" : "Edit amount", 14);
            AddButton(ui, PanelName, "0.74 0.20", "0.90 0.32", ColorBtn, cmd + "home", zh ? "取消" : "Home", 14);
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
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter, Color = "0.97 0.97 0.97 1" }
            }, parent);
        }

        #endregion

        #region Helpers

        private bool IsZh(BasePlayer player)
        {
            if (player == null) return true;
            if (langZhOverride.TryGetValue(player.userID, out bool ov)) return ov;
            string code = lang.GetLanguage(player.UserIDString);
            return string.IsNullOrEmpty(code) || code.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        private bool CanUseTransfer(BasePlayer player)
        {
            return settings.Transfer
                && Economics != null && Economics.IsLoaded
                && player != null && permission.UserHasPermission(player.UserIDString, PermissionTransfer);
        }

        private double GetBalance(string userId)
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

        private static int CountOnlinePlayers()
        {
            int count = 0;
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc && p.IsConnected) count++;
            }
            return count;
        }

        #endregion
    }
}
