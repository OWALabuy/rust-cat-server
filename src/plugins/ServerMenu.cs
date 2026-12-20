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

        // Native Rust UI Palette (Facepunch charcoal + olive green + terracotta + warm brass)
        private const string BlurBackdrop = "assets/content/ui/uibackgroundblur-ingamemenu.mat";
        private const string BlurPanel = "assets/content/ui/uibackgroundblur.mat";

        private const string ColorBackdrop = "0.06 0.06 0.055 0.72";
        private const string ColorBg = "0.115 0.115 0.108 0.96";
        private const string ColorHeader = "0.082 0.082 0.077 0.98";
        private const string ColorCard = "0.155 0.155 0.145 0.94";
        private const string ColorWell = "0.085 0.085 0.080 0.95";
        private const string ColorLine = "0.28 0.28 0.26 0.45";

        private const string ColorGreen = "0.33 0.45 0.19 0.96";
        private const string ColorGreenText = "0.88 0.96 0.74 1";
        private const string ColorBlue = "0.18 0.31 0.41 0.96";
        private const string ColorBlueText = "0.76 0.90 0.99 1";
        private const string ColorGold = "0.34 0.27 0.14 0.96";
        private const string ColorGoldBar = "0.80 0.60 0.26 1";
        private const string ColorGoldText = "0.95 0.84 0.56 1";
        private const string ColorBtn = "0.22 0.22 0.205 0.95";
        private const string ColorBtnMuted = "0.165 0.165 0.155 0.85";
        private const string ColorRed = "0.52 0.19 0.14 0.95";
        private const string ColorRedSoft = "0.33 0.15 0.13 0.94";
        private const string ColorRedText = "0.98 0.84 0.80 1";

        private const string ColorTitle = "0.95 0.94 0.90 1";
        private const string ColorText = "0.83 0.82 0.79 1";
        private const string ColorMuted = "0.58 0.58 0.55 1";
        private const string ColorNotice = "0.92 0.78 0.46 1";

        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin GUIShop;
        [PluginReference] private Plugin PortableMini;
        [PluginReference] private Plugin DailyRewards;
        [PluginReference] private Plugin Kits;
        [PluginReference] private Plugin ServerInfo;
        [PluginReference] private Plugin WipeTitles;
        [PluginReference] private Plugin Backpacks;
        [PluginReference] private Plugin NTeleportation;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin CatSkillTree;
        [PluginReference] private Plugin CatPrivileges;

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
            public bool Stats = true;
            public bool Backpack = true;
            public bool Teleport = true;
            public bool Experience = true;
            public bool SkillTree = true;
            public bool Privileges = true;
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
            public string HomeInput = "home";
            public int TpPage;
            public List<KeyValuePair<ulong, string>> TpCandidates = new List<KeyValuePair<ulong, string>>();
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
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.095 0.095 0.088 0.84", Material = BlurPanel },
                RectTransform =
                {
                    AnchorMin = settings.EntryAnchor,
                    AnchorMax = settings.EntryAnchor,
                    OffsetMin = settings.EntryOffsetMin,
                    OffsetMax = settings.EntryOffsetMax
                }
            }, "Overlay", EntryName);

            // Left Rust-amber indicator bar + subtle bottom hairline
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorGoldBar },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
            }, EntryName);
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 1" }
            }, EntryName);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "servermenu.open" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" },
                Text = { Text = IsZh(player) ? "园区终端" : "MENU", FontSize = 12, Align = TextAnchor.MiddleCenter, Color = ColorTitle }
            }, EntryName);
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
            bool isInput = action == "miniinput" || action == "amountinput" || action == "homeinput";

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
                case "stats":
                    if (settings.Stats && WipeTitles != null && WipeTitles.IsLoaded)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/stats");
                        return;
                    }
                    session.Notice = IsZh(player) ? "统计与称号暂不可用。" : "Stats & Titles unavailable.";
                    break;
                case "xp":
                    if (settings.Experience && CatExperience != null && CatExperience.IsLoaded)
                    {
                        CloseMenu(player);
                        CatExperience.Call("OpenExperiencePanel", player);
                        return;
                    }
                    session.Notice = IsZh(player) ? "经验档案暂不可用。" : "Experience dossier unavailable.";
                    break;
                case "skill":
                    if (settings.SkillTree && CatSkillTree != null && CatSkillTree.IsLoaded)
                    {
                        CloseMenu(player);
                        CatSkillTree.Call("OpenSkillTreePanel", player);
                        return;
                    }
                    session.Notice = IsZh(player) ? "技能树暂不可用。" : "Skill tree unavailable.";
                    break;
                case "vip":
                    if (settings.Privileges && CatPrivileges != null && CatPrivileges.IsLoaded)
                    {
                        CloseMenu(player);
                        CatPrivileges.Call("OpenPanel", player);
                        return;
                    }
                    session.Notice = IsZh(player) ? "特权商店暂不可用。" : "Privilege shop unavailable.";
                    break;
                case "backpack":
                    if (settings.Backpack && Backpacks != null && Backpacks.IsLoaded)
                    {
                        CloseMenu(player);
                        object opened = Backpacks.Call("API_TryOpenBackpack", player, player.userID);
                        if (!(opened is bool b && b))
                        {
                            player.SendConsoleCommand("chat.say", "/backpack");
                        }
                        return;
                    }
                    session.Notice = IsZh(player) ? "背包系统暂不可用。" : "Backpacks unavailable.";
                    break;
                case "teleport":
                case "tprefresh":
                    if (!settings.Teleport || NTeleportation == null || !NTeleportation.IsLoaded)
                    {
                        session.Notice = IsZh(player) ? "传送系统暂不可用。" : "Teleport unavailable.";
                        break;
                    }
                    BuildTeleportCandidates(player, session);
                    session.Page = "teleport";
                    session.TpPage = 0;
                    session.Notice = string.Empty;
                    break;
                case "tpprev":
                    session.TpPage = Math.Max(0, session.TpPage - 1);
                    break;
                case "tpnext":
                    int tpPages = Math.Max(1, (session.TpCandidates.Count + 7) / 8);
                    session.TpPage = Math.Min(tpPages - 1, session.TpPage + 1);
                    break;
                case "homeinput":
                    session.HomeInput = arg.GetString(2, string.Empty).Trim();
                    return;
                case "tphome":
                case "tpsethome":
                case "tpremovehome":
                {
                    string hName = string.IsNullOrWhiteSpace(session.HomeInput) ? "home" : session.HomeInput.Trim();
                    string slash = action == "tphome" ? "/home " : (action == "tpsethome" ? "/sethome " : "/removehome ");
                    CloseMenu(player);
                    player.SendConsoleCommand("chat.say", slash + hName);
                    return;
                }
                case "tplisthomes":
                    CloseMenu(player);
                    player.SendConsoleCommand("chat.say", "/listhomes");
                    return;
                case "tpa":
                    CloseMenu(player);
                    player.SendConsoleCommand("chat.say", "/tpa");
                    return;
                case "tpc":
                    CloseMenu(player);
                    player.SendConsoleCommand("chat.say", "/tpc");
                    return;
                case "tpb":
                    CloseMenu(player);
                    player.SendConsoleCommand("chat.say", "/tpb");
                    return;
                case "tprpick":
                {
                    int tpIdx = arg.GetInt(2, -1);
                    if (tpIdx >= 0 && tpIdx < session.TpCandidates.Count)
                    {
                        string targetName = session.TpCandidates[tpIdx].Value;
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/tpr " + targetName);
                        return;
                    }
                    break;
                }
                case "minipreset":
                {
                    string preset = arg.GetString(2, string.Empty).Trim();
                    if (!string.IsNullOrEmpty(preset))
                    {
                        session.MiniInput = preset;
                        HandleMiniSetting(player, session, preset);
                    }
                    break;
                }
                case "amountpreset":
                {
                    string preset = arg.GetString(2, string.Empty).Trim();
                    if (!string.IsNullOrEmpty(preset))
                    {
                        session.TransferAmountInput = preset;
                        session.Notice = string.Empty;
                    }
                    break;
                }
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

        private void BuildTeleportCandidates(BasePlayer sender, MenuSession session)
        {
            session.TpCandidates.Clear();
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected || p.userID == sender.userID) continue;
                session.TpCandidates.Add(new KeyValuePair<ulong, string>(p.userID, string.IsNullOrWhiteSpace(p.displayName) ? p.UserIDString : p.displayName));
            }
            session.TpCandidates.Sort((a, b) => string.Compare(a.Value, b.Value, StringComparison.OrdinalIgnoreCase));
        }

        private void RenderMenu(BasePlayer player, MenuSession session)
        {
            if (player == null || !player.IsConnected) return;

            bool zh = IsZh(player);
            string cmd = $"servermenu.action {session.Token} ";

            CuiHelper.DestroyUi(player, PanelName);
            var ui = new CuiElementContainer();

            // Full-screen frosted blur backdrop (click outside to close)
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, "Overlay", PanelName);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = cmd + "close" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, PanelName);

            // Fixed 840x520 centered native Rust shell
            const string Win = PanelName + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBg, Material = BlurPanel },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-420 -260", OffsetMax = "420 260" }
            }, PanelName, Win);

            // Top accent line (2px) & header bar (54px)
            AddBox(ui, Win, ColorHeader, 0, 0, 840, 54);
            AddBox(ui, Win, ColorGoldBar, 0, 0, 840, 2);
            AddBox(ui, Win, ColorLine, 0, 54, 840, 1);

            string title = zh ? "小猫咪 PVE  ·  园区终端" : "CATSERVER PVE  ·  TERMINAL";
            AddText(ui, Win, title, 18, 22, 11, 460, 32, TextAnchor.MiddleLeft, ColorTitle);

            // Header controls: Lang toggle + Refresh + Close
            AddBtn(ui, Win, zh ? "EN" : "中文", cmd + "lang", 674, 13, 52, 28, ColorBtn, ColorText, 12);
            AddBtn(ui, Win, zh ? "刷新" : "Sync", cmd + "refresh", 732, 13, 52, 28, ColorBtn, ColorText, 12);
            AddBtn(ui, Win, "×", cmd + "close", 790, 13, 32, 28, ColorRedSoft, ColorRedText, 16);

            if (session.Page == "home")
            {
                RenderHomePage(ui, Win, player, cmd, zh);
            }
            else if (session.Page == "teleport")
            {
                RenderTeleportPage(ui, Win, session, cmd, zh);
            }
            else if (session.Page == "confirm")
            {
                RenderMiniConfirmPage(ui, Win, cmd, zh);
            }
            else if (session.Page == "settings")
            {
                RenderMiniSettingsPage(ui, Win, player, session, cmd, zh);
            }
            else if (session.Page == "transferList")
            {
                RenderTransferListPage(ui, Win, session, cmd, zh);
            }
            else if (session.Page == "transferAmount")
            {
                RenderTransferAmountPage(ui, Win, session, cmd, zh);
            }
            else if (session.Page == "transferConfirm")
            {
                RenderTransferConfirmPage(ui, Win, session, cmd, zh);
            }
            else if (session.Page == "transferResult")
            {
                AddBox(ui, Win, ColorCard, 170, 160, 500, 190);
                AddBox(ui, Win, ColorGoldBar, 170, 160, 500, 2);
                AddText(ui, Win, session.Notice, 15, 194, 188, 452, 82, TextAnchor.MiddleCenter, ColorTitle);
                AddBtn(ui, Win, zh ? "返回首页" : "Back to Home", cmd + "home", 345, 290, 150, 36, ColorGreen, ColorGreenText, 13);
            }

            // Bottom status / notice bar (34px)
            AddBox(ui, Win, ColorWell, 0, 486, 840, 34);
            AddBox(ui, Win, ColorLine, 0, 485, 840, 1);
            string foot = !string.IsNullOrEmpty(session.Notice) && session.Page != "transferResult"
                ? session.Notice
                : (zh ? "点击窗口外空白处关闭  ·  /menu button 可显隐右上角入口" : "Click outside to close  ·  /menu button toggles corner button");
            AddText(ui, Win, foot, 11, 22, 491, 796, 24, TextAnchor.MiddleLeft,
                !string.IsNullOrEmpty(session.Notice) && session.Page != "transferResult" ? ColorNotice : ColorMuted);

            CuiHelper.AddUi(player, ui);
        }

        private void RenderHomePage(CuiElementContainer ui, string win, BasePlayer player, string cmd, bool zh)
        {
            // Row 1: 3 KPI stat cards (y=68, h=62)
            // KPI 1: Balance + Transfer
            AddBox(ui, win, ColorCard, 20, 68, 344, 62);
            AddBox(ui, win, ColorGoldBar, 20, 68, 3, 62);
            AddText(ui, win, zh ? "猫币余额" : "CAT COINS", 10, 34, 75, 160, 16, TextAnchor.MiddleLeft, ColorMuted);
            string balValue = settings.Balance && Economics != null && Economics.IsLoaded
                ? GetBalance(player.UserIDString).ToString("N0", CultureInfo.InvariantCulture)
                : "--";
            AddText(ui, win, balValue, 20, 34, 93, 210, 28, TextAnchor.MiddleLeft, ColorGoldText);
            if (CanUseTransfer(player))
            {
                AddBtn(ui, win, zh ? "转账" : "Send", cmd + "transfer", 268, 82, 82, 34, ColorGold, ColorGoldText, 12);
            }

            // KPI 2: Players Online / Offline
            AddBox(ui, win, ColorCard, 376, 68, 210, 62);
            AddBox(ui, win, ColorGreen, 376, 68, 3, 62);
            int online = CountOnlinePlayers();
            int offline = Math.Max(0, knownAccounts.Count - online);
            AddText(ui, win, zh ? "园区人数" : "POPULATION", 10, 390, 75, 180, 16, TextAnchor.MiddleLeft, ColorMuted);
            AddText(ui, win, zh ? $"在线 {online}   <color=#94948c>离线 {offline}</color>" : $"Online {online}   <color=#94948c>Off {offline}</color>",
                15, 390, 94, 184, 26, TextAnchor.MiddleLeft, ColorTitle);

            // KPI 3: Server Time + Clock HUD Toggle
            AddBox(ui, win, ColorCard, 598, 68, 222, 62);
            AddBox(ui, win, ColorBlue, 598, 68, 3, 62);
            AddText(ui, win, zh ? "园区时间" : "SERVER TIME", 10, 612, 75, 110, 16, TextAnchor.MiddleLeft, ColorMuted);
            AddText(ui, win, FormatGameClock(), 18, 612, 94, 100, 26, TextAnchor.MiddleLeft, ColorTitle);
            bool clockOn = settings.ShowClock && !data.HiddenClocks.Contains(player.userID);
            AddBtn(ui, win, zh ? (clockOn ? "时钟:开" : "时钟:关") : (clockOn ? "HUD:ON" : "HUD:OFF"),
                cmd + "clock", 726, 82, 80, 34, clockOn ? ColorBlue : ColorBtnMuted, clockOn ? ColorBlueText : ColorMuted, 11);

            // Row 2: 3 Equal Action Columns (y=144, h=328, w=258 each, gap=13)
            // Column 1: Shop, Perks & Storage
            int c1 = 20;
            AddBox(ui, win, ColorCard, c1, 144, 258, 328);
            AddBox(ui, win, ColorGreen, c1, 144, 258, 3);
            AddText(ui, win, zh ? "商店与物资" : "SHOP & STORAGE", 12, c1 + 14, 156, 230, 22, TextAnchor.MiddleLeft, ColorTitle);
            AddBox(ui, win, ColorLine, c1 + 14, 182, 230, 1);

            AddBtn(ui, win, zh ? "园区商店  /shop" : "Open Shop  /shop", cmd + "shop", c1 + 14, 196, 230, 44, ColorGreen, ColorGreenText, 14);
            AddBtn(ui, win, zh ? "每日打卡" : "Daily", cmd + "daily", c1 + 14, 250, 111, 40, ColorBtn, ColorTitle, 13);
            AddBtn(ui, win, zh ? "入门礼包" : "Kits", cmd + "kits", c1 + 133, 250, 111, 40, ColorBtn, ColorTitle, 13);

            int giftCount = settings.EventGift && DailyRewards != null && DailyRewards.IsLoaded && DailyRewards.Call("GetEventGiftCount", player) is int gc ? gc : 0;
            string evLabel = zh ? (giftCount > 0 ? $"活动礼包  ({giftCount} 可领)" : "活动礼包") : (giftCount > 0 ? $"Event Gifts  ({giftCount})" : "Event Gifts");
            AddBtn(ui, win, evLabel, cmd + "events", c1 + 14, 300, 230, 40, giftCount > 0 ? ColorRed : ColorBtn, giftCount > 0 ? ColorRedText : ColorTitle, 13);

            bool bpReady = settings.Backpack && Backpacks != null && Backpacks.IsLoaded;
            AddBtn(ui, win, zh ? "随身背包  /backpack" : "Backpack  /backpack", cmd + "backpack", c1 + 14, 350, 230, 44,
                bpReady ? ColorBtn : ColorBtnMuted, bpReady ? ColorTitle : ColorMuted, 13);
            AddText(ui, win, zh ? "死亡保物生效 · 背包跨死亡保留" : "Keep-loot active · Backpack persists on death",
                11, c1 + 14, 410, 230, 44, TextAnchor.MiddleLeft, ColorMuted);

            // Column 2: Teleport & Personal Flight
            int c2 = 291;
            AddBox(ui, win, ColorCard, c2, 144, 258, 328);
            AddBox(ui, win, ColorBlue, c2, 144, 258, 3);
            AddText(ui, win, zh ? "传送与出行" : "TELEPORT & FLIGHT", 12, c2 + 14, 156, 230, 22, TextAnchor.MiddleLeft, ColorTitle);
            AddBox(ui, win, ColorLine, c2 + 14, 182, 230, 1);

            bool tpReady = settings.Teleport && NTeleportation != null && NTeleportation.IsLoaded;
            AddBtn(ui, win, zh ? "传送中心  (家 / 玩家)" : "Teleport Hub  (Home / TPR)", cmd + "teleport", c2 + 14, 196, 230, 44,
                tpReady ? ColorBlue : ColorBtnMuted, tpReady ? ColorBlueText : ColorMuted, 13);
            AddBtn(ui, win, zh ? "接受传送 /tpa" : "Accept /tpa", cmd + "tpa", c2 + 14, 250, 111, 36,
                tpReady ? ColorGreen : ColorBtnMuted, tpReady ? ColorGreenText : ColorMuted, 12);
            AddBtn(ui, win, zh ? "返回原位 /tpb" : "Back /tpb", cmd + "tpb", c2 + 133, 250, 111, 36,
                tpReady ? ColorBtn : ColorBtnMuted, tpReady ? ColorText : ColorMuted, 12);

            AddBox(ui, win, ColorLine, c2 + 14, 300, 230, 1);
            AddBtn(ui, win, zh ? "唤出 / 召回个人飞机" : "Summon / Recall Mini", cmd + "miniconfirm", c2 + 14, 314, 230, 44, ColorGold, ColorGoldText, 13);
            AddBtn(ui, win, zh ? "飞机自动收回设置" : "Auto-Stow Timer", cmd + "minisettings", c2 + 14, 368, 230, 38, ColorBtn, ColorText, 12);
            AddText(ui, win, zh ? "快捷指令：/home · /tpr · /mini" : "Quick chat: /home · /tpr · /mini",
                11, c2 + 14, 418, 230, 36, TextAnchor.MiddleLeft, ColorMuted);

            // Column 3: Profile, Titles & Handbook
            int c3 = 562;
            AddBox(ui, win, ColorCard, c3, 144, 258, 328);
            AddBox(ui, win, ColorGoldBar, c3, 144, 258, 3);
            AddText(ui, win, zh ? "档案与手册" : "PROFILE & GUIDE", 12, c3 + 14, 156, 230, 22, TextAnchor.MiddleLeft, ColorTitle);
            AddBox(ui, win, ColorLine, c3 + 14, 182, 230, 1);

            bool statsReady = settings.Stats && WipeTitles != null && WipeTitles.IsLoaded;
            AddBtn(ui, win, zh ? "统计与称号  /stats" : "Stats & Titles  /stats", cmd + "stats", c3 + 14, 196, 230, 40,
                statsReady ? ColorGold : ColorBtnMuted, statsReady ? ColorGoldText : ColorMuted, 13);
            AddBtn(ui, win, zh ? "访客手册  /info" : "Handbook  /info", cmd + "guide", c3 + 14, 244, 230, 40, ColorBtn, ColorTitle, 13);

            bool xpReady = settings.Experience && CatExperience != null && CatExperience.IsLoaded;
            bool skReady = settings.SkillTree && CatSkillTree != null && CatSkillTree.IsLoaded;
            bool vipReady = settings.Privileges && CatPrivileges != null && CatPrivileges.IsLoaded;
            AddBtn(ui, win, zh ? "经验档案 /xp" : "XP Dossier", cmd + "xp", c3 + 14, 290, 111, 38,
                xpReady ? ColorGreen : ColorBtnMuted, xpReady ? ColorGreenText : ColorMuted, 12);
            AddBtn(ui, win, zh ? "技能树 /st" : "Skills /st", cmd + "skill", c3 + 133, 290, 111, 38,
                skReady ? ColorBlue : ColorBtnMuted, skReady ? ColorBlueText : ColorMuted, 12);
            AddBtn(ui, win, zh ? "特权执照局  /vip" : "Privilege Shop  /vip", cmd + "vip", c3 + 14, 336, 230, 38,
                vipReady ? ColorGold : ColorBtnMuted, vipReady ? ColorGoldText : ColorMuted, 13);

            // Recessed info box filling the lower section cleanly
            AddBox(ui, win, ColorWell, c3 + 14, 382, 230, 74);
            AddText(ui, win, zh ? "园区速查" : "QUICK COMMANDS", 11, c3 + 26, 388, 206, 16, TextAnchor.MiddleLeft, ColorGoldText);
            string tips = zh
                ? "/skip 跳夜 · /plink 种田\n/rec 分解 · /rep 修理 · /light 灯"
                : "/skip day · /plink farm\n/rec recycle · /rep repair · /light";
            AddText(ui, win, tips, 11, c3 + 26, 406, 206, 46, TextAnchor.UpperLeft, ColorText);
        }

        private void RenderTeleportPage(CuiElementContainer ui, string win, MenuSession session, string cmd, bool zh)
        {
            // Sub-header breadcrumb
            AddBtn(ui, win, zh ? "← 返回首页" : "← Home", cmd + "home", 20, 68, 104, 30, ColorBtn, ColorText, 12);
            AddText(ui, win, zh ? "传送中心  ·  回家与玩家互传" : "TELEPORT HUB  ·  HOMES & TPR", 15, 138, 68, 460, 30, TextAnchor.MiddleLeft, ColorTitle);
            AddBtn(ui, win, zh ? "刷新在线" : "Refresh", cmd + "tprefresh", 726, 68, 94, 30, ColorBtn, ColorText, 12);

            // Left panel: Homes & Quick Actions (w=320)
            AddBox(ui, win, ColorCard, 20, 112, 320, 360);
            AddBox(ui, win, ColorBlue, 20, 112, 320, 3);
            AddText(ui, win, zh ? "我的家 (Homes)" : "SAVED HOMES", 13, 36, 126, 288, 22, TextAnchor.MiddleLeft, ColorTitle);
            AddText(ui, win, zh ? "输入家名称（默认 home）：" : "Home name (default: home):", 11, 36, 152, 288, 18, TextAnchor.MiddleLeft, ColorMuted);

            string homeBox = PanelName + ".HomeBox";
            AddBox(ui, win, ColorWell, 36, 176, 288, 36, homeBox);
            AddBox(ui, win, ColorLine, 36, 211, 288, 1);
            ui.Add(new CuiElement
            {
                Name = PanelName + ".HomeInput",
                Parent = homeBox,
                Components =
                {
                    new CuiInputFieldComponent { Text = session.HomeInput, CharsLimit = 24, FontSize = 14, Align = TextAnchor.MiddleLeft, Color = ColorTitle, Command = cmd + "homeinput " },
                    new CuiRectTransformComponent { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "10 2", OffsetMax = "-10 -2" }
                }
            });

            AddBtn(ui, win, zh ? "传送回家  /home" : "Teleport Home", cmd + "tphome", 36, 224, 288, 40, ColorGreen, ColorGreenText, 13);
            AddBtn(ui, win, zh ? "设为家 /sethome" : "Set Home", cmd + "tpsethome", 36, 274, 140, 36, ColorBlue, ColorBlueText, 12);
            AddBtn(ui, win, zh ? "删家 /removehome" : "Remove Home", cmd + "tpremovehome", 184, 274, 140, 36, ColorRedSoft, ColorRedText, 12);
            AddBtn(ui, win, zh ? "查看已设家列表  /listhomes" : "List Saved Homes", cmd + "tplisthomes", 36, 320, 288, 34, ColorBtn, ColorText, 12);

            AddBox(ui, win, ColorLine, 36, 368, 288, 1);
            AddText(ui, win, zh ? "快捷指令" : "QUICK ACTIONS", 11, 36, 378, 288, 18, TextAnchor.MiddleLeft, ColorMuted);
            AddBtn(ui, win, zh ? "接受 /tpa" : "Accept", cmd + "tpa", 36, 402, 92, 36, ColorGreen, ColorGreenText, 12);
            AddBtn(ui, win, zh ? "取消 /tpc" : "Cancel", cmd + "tpc", 134, 402, 92, 36, ColorRedSoft, ColorRedText, 12);
            AddBtn(ui, win, zh ? "返回 /tpb" : "Back", cmd + "tpb", 232, 402, 92, 36, ColorBtn, ColorText, 12);

            // Right panel: Online players TPR (w=468)
            AddBox(ui, win, ColorCard, 352, 112, 468, 360);
            AddBox(ui, win, ColorGoldBar, 352, 112, 468, 3);
            AddText(ui, win, zh ? "请求传送到在线玩家  (/tpr)" : "REQUEST TELEPORT TO PLAYER  (/tpr)", 13, 368, 126, 436, 22, TextAnchor.MiddleLeft, ColorTitle);

            int pages = Math.Max(1, (session.TpCandidates.Count + 7) / 8);
            session.TpPage = Mathf.Clamp(session.TpPage, 0, pages - 1);
            int start = session.TpPage * 8;

            if (session.TpCandidates.Count == 0)
            {
                AddText(ui, win, zh ? "当前没有其他在线玩家。" : "No other online players.", 14, 368, 240, 436, 40, TextAnchor.MiddleCenter, ColorMuted);
            }
            else
            {
                for (int i = 0; i < 8 && start + i < session.TpCandidates.Count; i++)
                {
                    int idx = start + i;
                    int row = i / 2;
                    int col = i % 2;
                    int bx = 368 + col * 222;
                    int by = 160 + row * 62;
                    AddBtn(ui, win, session.TpCandidates[idx].Value, cmd + "tprpick " + idx, bx, by, 212, 50, ColorBtn, ColorTitle, 13);
                }
            }

            AddBtn(ui, win, zh ? "上一页" : "Prev", cmd + "tpprev", 368, 422, 96, 32, ColorBtn, ColorText, 12);
            AddText(ui, win, $"{session.TpPage + 1} / {pages}", 12, 474, 422, 224, 32, TextAnchor.MiddleCenter, ColorMuted);
            AddBtn(ui, win, zh ? "下一页" : "Next", cmd + "tpnext", 708, 422, 96, 32, ColorBtn, ColorText, 12);
        }

        private void RenderMiniConfirmPage(CuiElementContainer ui, string win, string cmd, bool zh)
        {
            AddBox(ui, win, ColorCard, 150, 148, 540, 226);
            AddBox(ui, win, ColorGoldBar, 150, 148, 540, 3);
            AddText(ui, win, zh ? "唤出 / 召回个人飞机" : "SUMMON / RECALL MINI", 16, 174, 168, 492, 28, TextAnchor.MiddleCenter, ColorGoldText);

            string body = zh
                ? "确认唤出或召回个人飞机？\n若原机正在空中，机上乘客将就地体验自由落体。"
                : "Summon or recall your personal mini?\nAnyone aboard mid-air will experience immediate gravity.";
            AddText(ui, win, body, 14, 174, 210, 492, 76, TextAnchor.MiddleCenter, ColorText);
            AddBtn(ui, win, zh ? "确认 /mini" : "Confirm /mini", cmd + "minirun", 230, 308, 175, 42, ColorGreen, ColorGreenText, 14);
            AddBtn(ui, win, zh ? "取消" : "Cancel", cmd + "home", 435, 308, 175, 42, ColorBtn, ColorText, 14);
        }

        private void RenderMiniSettingsPage(CuiElementContainer ui, string win, BasePlayer player, MenuSession session, string cmd, bool zh)
        {
            AddBtn(ui, win, zh ? "← 返回首页" : "← Home", cmd + "home", 20, 68, 104, 30, ColorBtn, ColorText, 12);
            AddText(ui, win, zh ? "个人飞机 · 自动收回时长" : "PERSONAL MINI · AUTO-STOW TIMER", 15, 138, 68, 500, 30, TextAnchor.MiddleLeft, ColorTitle);

            string current = "?";
            bool isDef = true;
            if (PortableMini?.Call("GetServerMenuState", player) is Dictionary<string, object> state)
            {
                if (state.TryGetValue("Seconds", out object s)) current = Convert.ToSingle(s, CultureInfo.InvariantCulture).ToString("0", CultureInfo.InvariantCulture);
                if (state.TryGetValue("UsesDefault", out object d) && d is bool b) isDef = b;
            }

            AddBox(ui, win, ColorCard, 120, 134, 600, 276);
            AddBox(ui, win, ColorBlue, 120, 134, 600, 3);
            AddText(ui, win,
                zh ? $"当前离机自动收回时间：{current} 秒{(isDef ? "（默认）" : string.Empty)}" : $"Current auto-stow: {current}s{(isDef ? " (default)" : string.Empty)}",
                15, 148, 158, 544, 28, TextAnchor.MiddleLeft, ColorGoldText);

            string boxName = PanelName + ".InputBox";
            AddBox(ui, win, ColorWell, 148, 204, 290, 40, boxName);
            AddBox(ui, win, ColorLine, 148, 243, 290, 1);
            ui.Add(new CuiElement
            {
                Name = PanelName + ".Input",
                Parent = boxName,
                Components =
                {
                    new CuiInputFieldComponent { Text = session.MiniInput, CharsLimit = 4, FontSize = 15, Align = TextAnchor.MiddleLeft, Color = ColorTitle, Command = cmd + "miniinput " },
                    new CuiRectTransformComponent { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "12 2", OffsetMax = "-12 -2" }
                }
            });

            AddBtn(ui, win, zh ? "保存" : "Save", cmd + "minisave", 452, 204, 114, 40, ColorGreen, ColorGreenText, 13);
            AddBtn(ui, win, zh ? "恢复默认" : "Default", cmd + "minireset", 576, 204, 114, 40, ColorBtn, ColorText, 13);

            AddText(ui, win, zh ? "快捷预设：" : "Quick presets:", 12, 148, 266, 544, 20, TextAnchor.MiddleLeft, ColorMuted);
            string[] presets = { "60", "180", "300", "600" };
            for (int i = 0; i < presets.Length; i++)
            {
                AddBtn(ui, win, presets[i] + (zh ? " 秒" : "s"), cmd + "minipreset " + presets[i], 148 + i * 138, 294, 126, 36, ColorBtn, ColorTitle, 12);
            }
        }

        private void RenderTransferListPage(CuiElementContainer ui, string win, MenuSession session, string cmd, bool zh)
        {
            AddBtn(ui, win, zh ? "← 返回首页" : "← Home", cmd + "home", 20, 68, 104, 30, ColorBtn, ColorText, 12);
            AddText(ui, win, zh ? "猫币转账  ·  选择在线收款人（0 手续费）" : "TRANSFER CAT COINS  ·  SELECT RECIPIENT (0 FEE)", 15, 138, 68, 560, 30, TextAnchor.MiddleLeft, ColorTitle);
            AddBtn(ui, win, zh ? "刷新名单" : "Refresh", cmd + "transferrefresh", 726, 68, 94, 30, ColorBtn, ColorText, 12);

            AddBox(ui, win, ColorCard, 20, 112, 800, 360);
            AddBox(ui, win, ColorGoldBar, 20, 112, 800, 3);

            int pages = Math.Max(1, (session.TransferCandidates.Count + 5) / 6);
            session.TransferPage = Mathf.Clamp(session.TransferPage, 0, pages - 1);
            int start = session.TransferPage * 6;

            if (session.TransferCandidates.Count == 0)
            {
                AddText(ui, win, zh ? "当前没有其他在线玩家。" : "No other online players.", 15, 40, 240, 760, 40, TextAnchor.MiddleCenter, ColorMuted);
            }
            else
            {
                for (int i = 0; i < 6 && start + i < session.TransferCandidates.Count; i++)
                {
                    int idx = start + i;
                    int row = i / 2;
                    int col = i % 2;
                    int bx = 42 + col * 384;
                    int by = 140 + row * 82;
                    AddBtn(ui, win, session.TransferCandidates[idx].Value, cmd + "transferpick " + idx, bx, by, 372, 64, ColorBtn, ColorTitle, 14);
                }
            }

            AddBtn(ui, win, zh ? "上一页" : "Prev", cmd + "transferprev", 42, 418, 120, 34, ColorBtn, ColorText, 12);
            AddText(ui, win, $"{session.TransferPage + 1} / {pages}", 13, 180, 418, 480, 34, TextAnchor.MiddleCenter, ColorMuted);
            AddBtn(ui, win, zh ? "下一页" : "Next", cmd + "transfernext", 678, 418, 120, 34, ColorBtn, ColorText, 12);
        }

        private void RenderTransferAmountPage(CuiElementContainer ui, string win, MenuSession session, string cmd, bool zh)
        {
            AddBtn(ui, win, zh ? "← 重选收款人" : "← Recipients", cmd + "transfer", 20, 68, 124, 30, ColorBtn, ColorText, 12);
            AddText(ui, win, (zh ? "收款人：" : "Recipient: ") + session.TransferTargetName, 16, 158, 68, 560, 30, TextAnchor.MiddleLeft, ColorGoldText);

            AddBox(ui, win, ColorCard, 120, 134, 600, 276);
            AddBox(ui, win, ColorGoldBar, 120, 134, 600, 3);
            AddText(ui, win, zh ? "输入转账金额（猫币，0 手续费）：" : "Enter transfer amount (Cat Coins, 0 fee):", 13, 148, 158, 544, 24, TextAnchor.MiddleLeft, ColorText);

            string boxName = PanelName + ".AmountBox";
            AddBox(ui, win, ColorWell, 148, 196, 360, 42, boxName);
            AddBox(ui, win, ColorLine, 148, 237, 360, 1);
            ui.Add(new CuiElement
            {
                Name = PanelName + ".Amount",
                Parent = boxName,
                Components =
                {
                    new CuiInputFieldComponent { Text = session.TransferAmountInput, CharsLimit = 15, FontSize = 16, Align = TextAnchor.MiddleLeft, Color = ColorTitle, Command = cmd + "amountinput " },
                    new CuiRectTransformComponent { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "12 2", OffsetMax = "-12 -2" }
                }
            });

            AddBtn(ui, win, zh ? "核对转账" : "Review", cmd + "transferreview", 522, 196, 170, 42, ColorGreen, ColorGreenText, 14);

            AddText(ui, win, zh ? "快捷填入：" : "Quick fill:", 12, 148, 260, 544, 20, TextAnchor.MiddleLeft, ColorMuted);
            string[] presets = { "100", "500", "1000", "5000" };
            for (int i = 0; i < presets.Length; i++)
            {
                AddBtn(ui, win, presets[i], cmd + "amountpreset " + presets[i], 148 + i * 138, 288, 126, 36, ColorBtn, ColorGoldText, 13);
            }

            AddBtn(ui, win, zh ? "返回首页" : "Home", cmd + "home", 148, 352, 140, 36, ColorBtn, ColorText, 12);
        }

        private void RenderTransferConfirmPage(CuiElementContainer ui, string win, MenuSession session, string cmd, bool zh)
        {
            AddBox(ui, win, ColorCard, 140, 142, 560, 236);
            AddBox(ui, win, ColorGoldBar, 140, 142, 560, 3);
            AddText(ui, win, zh ? "确认猫币转账" : "CONFIRM TRANSFER", 16, 168, 164, 504, 28, TextAnchor.MiddleCenter, ColorGoldText);

            string summary = zh
                ? $"向  <color=#f2ece0>{session.TransferTargetName}</color>  转出  <color=#f2d68f>{session.TransferAmount:0.##}</color>  猫币？\n（实时到账 · 0 手续费）"
                : $"Send  <color=#f2d68f>{session.TransferAmount:0.##}</color>  Cat Coins to  <color=#f2ece0>{session.TransferTargetName}</color>?\n(Instant · 0 fee)";
            AddText(ui, win, summary, 15, 168, 206, 504, 76, TextAnchor.MiddleCenter, ColorText);

            AddBtn(ui, win, zh ? "确认转出" : "Confirm Send", cmd + "transferexecute", 184, 306, 180, 42, ColorGreen, ColorGreenText, 14);
            AddBtn(ui, win, zh ? "修改金额" : "Edit Amount", cmd + "transferedit", 380, 306, 130, 42, ColorBtn, ColorText, 13);
            AddBtn(ui, win, zh ? "取消" : "Cancel", cmd + "home", 526, 306, 130, 42, ColorRedSoft, ColorRedText, 13);
        }

        // Top-left pixel coordinate helpers inside the 840x520 window
        private static CuiRectTransformComponent Rect(int x, int y, int w, int h) => new CuiRectTransformComponent
        {
            AnchorMin = "0 1",
            AnchorMax = "0 1",
            OffsetMin = $"{x} {-(y + h)}",
            OffsetMax = $"{x + w} {-y}"
        };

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
