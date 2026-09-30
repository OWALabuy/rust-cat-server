using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Server Menu", "OWALabuy", "0.1.0")]
    [Description("A bilingual player menu connecting existing server features.")]
    public class ServerMenu : RustPlugin
    {
        [PluginReference] private Plugin Economics, GUIShop, PortableMini, DailyRewards, Kits, ServerInfo;
        private const string Root = "ServerMenu.Panel", Entry = "ServerMenu.Entry";
        private const string Gold = "0.65 0.47 0.25 1", ButtonColor = "0.20 0.25 0.29 1";
        private sealed class Settings
        {
            public bool Enabled = true;
            public bool ShowEntryButton = true;
            public string EntryAnchor = "1 1";
            public string EntryOffsetMin = "-170 -65";
            public string EntryOffsetMax = "-20 -30";
            public bool Shop = true, Mini = true, Daily = true, Kits = true, Guide = true, Balance = true;
        }
        private sealed class Session
        {
            public string Token = Guid.NewGuid().ToString("N");
            public string Page = "home", Draft = "", Notice = "";
            public bool Chinese;
            public float LastAction = -100;
        }
        private Settings settings;
        private readonly Dictionary<ulong, Session> sessions = new Dictionary<ulong, Session>();
        private readonly Dictionary<ulong, bool> languages = new Dictionary<ulong, bool>();
        private readonly HashSet<ulong> hiddenEntry = new HashSet<ulong>();
        private readonly Dictionary<ulong, float> lastOpen = new Dictionary<ulong, float>();
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>() ?? new Settings();
                if (!VectorText(settings.EntryAnchor) || !VectorText(settings.EntryOffsetMin) || !VectorText(settings.EntryOffsetMax))
                    throw new Exception("Entry coordinates must be two finite numbers.");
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
                case "kits": return settings.Kits && Loaded(Kits);
                case "guide": return settings.Guide && Loaded(ServerInfo);
                default: return false;
            }
        }
        private void OnServerInitialized() { foreach (var p in BasePlayer.activePlayerList) ShowEntry(p); }
        private void OnPlayerSleepEnded(BasePlayer p) => ShowEntry(p);
        private void OnPlayerConnected(BasePlayer p)
        {
            timer.Once(5f, () =>
            {
                if (p == null || !p.IsConnected || !settings.Enabled) return;
                SendReply(p, Chinese(p) ? "输入 /menu 打开服务器操作菜单。" : "Type /menu to open the server menu.");
                ShowEntry(p);
            });
        }
        private void OnPlayerDeath(BasePlayer p, HitInfo info) { Close(p, false); CuiHelper.DestroyUi(p, Entry); }
        private void OnPlayerDisconnected(BasePlayer p, string reason)
        {
            Close(p, false); CuiHelper.DestroyUi(p, Entry);
            languages.Remove(p.userID); hiddenEntry.Remove(p.userID); lastOpen.Remove(p.userID);
        }
        private void Unload()
        {
            foreach (var p in BasePlayer.activePlayerList) { Close(p, false); CuiHelper.DestroyUi(p, Entry); }
            sessions.Clear(); languages.Clear(); hiddenEntry.Clear(); lastOpen.Clear();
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
                if (!hiddenEntry.Add(p.userID)) hiddenEntry.Remove(p.userID);
                ShowEntry(p); return;
            }
            if (args != null && args.Length != 0) { SendReply(p, " /menu | /menu button"); return; }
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
            if (!settings.Enabled || !settings.ShowEntryButton || !Eligible(p) || hiddenEntry.Contains(p.userID) || sessions.ContainsKey(p.userID)) return;
            var ui = new CuiElementContainer();
            ui.Add(new CuiButton
            {
                Button = { Color = "0.12 0.16 0.20 0.90", Command = "menu" },
                Text = { Text = Chinese(p) ? "服务器菜单" : "Server menu", FontSize = 14, Color = "0.94 0.86 0.70 1", Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = settings.EntryAnchor, AnchorMax = settings.EntryAnchor, OffsetMin = settings.EntryOffsetMin, OffsetMax = settings.EntryOffsetMax }
            }, "Overlay", Entry);
            CuiHelper.AddUi(p, ui);
        }
        private static bool ValidSeconds(string value, out int seconds) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds >= 1 && seconds <= 3600;
        private static bool AllowedOnPage(string page, string action)
        {
            if (action == "close" || action == "language" || action == "home") return true;
            if (page == "confirm") return action == "confirm";
            if (page == "settings") return action == "input" || action == "save" || action == "reset";
            return page == "home" && (action == "refresh" || action == "shop" || action == "mini" || action == "settings" || action == "daily" || action == "kits" || action == "guide");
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
            if (action == "input")
            {
                // Empty or malformed input replaces the draft so Save cannot reuse an old value.
                s.Draft = arg.Args.Length == 3 && arg.Args[2].Length <= 4 ? arg.Args[2].ToString() : "";
                return;
            }
            if (arg.Args.Length != 2 || Time.realtimeSinceStartup - s.LastAction < 0.25f) return;
            s.LastAction = Time.realtimeSinceStartup; s.Notice = "";
            if (action == "language") { s.Chinese = !s.Chinese; languages[p.userID] = s.Chinese; }
            else if (action == "home") { s.Page = "home"; s.Draft = ""; }
            else if (action == "refresh") { }
            else if (action == "mini" || action == "settings")
            {
                if (!Available(p, action)) s.Notice = T(s, "功能暂不可用。", "This feature is unavailable.");
                else { s.Page = action == "mini" ? "confirm" : "settings"; s.Draft = ""; }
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
                Label(ui, T(s, "召唤／取回个人飞机", "Summon / recall personal mini"), 20, "0.07 0.64", "0.93 0.78");
                Label(ui, T(s, "没有飞机时召唤；已有飞机时取回原机。\n所有乘坐者会在原处离座，高空可能坠落受伤。\n需要空地，燃料正常消耗。", "Summons your mini, or recalls the existing aircraft.\nAll riders dismount at its original location and may fall.\nClear space is required; fuel is consumed normally."), 16, "0.07 0.30", "0.93 0.63");
                Button(ui, s, T(s, "继续", "Continue"), "confirm", "0.20 0.16", "0.48 0.27", Gold);
                Button(ui, s, T(s, "取消", "Cancel"), "home", "0.52 0.16", "0.80 0.27");
            }
            else DrawSettings(ui, p, s);
            Label(ui, s.Notice.Length == 0 ? T(s, "输入 /menu 打开或关闭 · /menu button 隐藏／显示小入口", " /menu opens or closes · /menu button toggles the shortcut") : s.Notice, 13, "0.04 0.025", "0.96 0.095", "0.88 0.80 0.65 1");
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
            if (settings.Balance) Label(ui, T(s, "猫币：", "Coins: ") + balance, 17, "0.04 0.755", "0.62 0.84");
            Button(ui, s, T(s, "刷新", "Refresh"), "refresh", "0.80 0.77", "0.96 0.83");
            Panel(ui, "0.035 0.32", "0.48 0.73"); Panel(ui, "0.50 0.32", "0.965 0.73");
            Label(ui, T(s, "商店与奖励", "Shop & rewards"), 18, "0.055 0.63", "0.46 0.71", "0.94 0.86 0.70 1");
            Label(ui, T(s, "个人出行", "Personal travel"), 18, "0.52 0.63", "0.945 0.71", "0.94 0.86 0.70 1");
            if (Available(p, "shop")) Button(ui, s, T(s, "打开商店", "Open shop"), "shop", "0.055 0.50", "0.46 0.61", Gold);
            Label(ui, T(s, "购买补给、出售物资", "Buy supplies and sell items"), 13, "0.055 0.43", "0.46 0.50");
            if (Available(p, "daily")) Button(ui, s, T(s, "每日奖励", "Daily rewards"), "daily", "0.055 0.345", "0.255 0.43");
            if (Available(p, "kits")) Button(ui, s, T(s, "礼包", "Kits"), "kits", "0.27 0.345", "0.46 0.43");
            if (Available(p, "mini")) Button(ui, s, T(s, "召唤／取回个人飞机", "Summon / recall mini"), "mini", "0.52 0.50", "0.945 0.61", Gold);
            Label(ui, T(s, "需要空地，燃料正常消耗", "Needs clear space; uses fuel"), 13, "0.52 0.43", "0.945 0.50");
            if (Available(p, "settings")) Button(ui, s, T(s, "飞机设置", "Mini settings"), "settings", "0.52 0.345", "0.945 0.43");
            Panel(ui, "0.035 0.12", "0.965 0.29");
            if (Available(p, "guide")) Button(ui, s, T(s, "玩家指南", "Player guide"), "guide", "0.055 0.155", "0.30 0.255");
            Label(ui, T(s, "PVE 规则、建造、种植与活动参与说明", "PVE rules, building, farming and activities"), 14, "0.32 0.155", "0.94 0.255");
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
            arg.ReplyWith("enabled=" + settings.Enabled + " open=" + sessions.Count + " economy=" + Loaded(Economics) +
                " shop=" + Loaded(GUIShop) + " mini=" + Loaded(PortableMini) + " daily=" + Loaded(DailyRewards) + " kits=" + Loaded(Kits) + " guide=" + Loaded(ServerInfo));
        }
    }
}
