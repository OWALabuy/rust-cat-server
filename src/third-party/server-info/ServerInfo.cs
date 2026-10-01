// Server Info by FastBurst, GPL-3.0. Local guide adaptation by OWALabuy, 2026-10-01.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Server Info", "FastBurst", "0.6.0")]
    [Description("UI customizable server info with multiple tabs")]
    public sealed class ServerInfo : RustPlugin
    {
        private static Settings _settings;
        private static readonly Dictionary<ulong, PlayerInfoState> PlayerActiveTabs = new Dictionary<ulong, PlayerInfoState>();
        private static readonly Permission Permission = Interface.GetMod().GetLibrary<Permission>();

        protected override void LoadDefaultConfig()
        {
            Config.Set("settings", Settings.CreateDefault());
        }

        private void OnServerInitialized()
        {
            LoadConfig();
            var configFileName = Manager.ConfigPath + "/server_info_text.json";

            _settings = null;
            try
            {
                var settingsDict = Config.Get("settings") as Dictionary<string, object>;
                _settings = JsonConvert.DeserializeObject<Settings>(JsonConvert.SerializeObject(settingsDict));
            }
            catch (Exception)
            {
                Puts("ServerInfo: Failed to load config");
                return;
            }

            _settings = _settings ?? Settings.CreateDefault();
            string guideError = ValidateGuide(_settings.GuideSections);
            if (guideError != null)
            {
                PrintError("Guide catalogue rejected: " + guideError + ". Legacy tabs retained.");
                _settings.GuideSections = new List<GuideSection>();
            }

            if (!_settings.UpgradedConfig && Config.Exists(configFileName))
            {
                try
                {
                    Puts("ServerInfo: Upgrading settings from server_info_text.json");
                    _settings = Config.ReadObject<Settings>(configFileName);
                    _settings.UpgradedConfig = true;
                    Puts("ServerInfo: Successfully upgraded config");
                }
                catch (Exception)
                {
                    Puts("ServerInfo: Failed to upgrade config. Manual editing is required.");
                    Puts("ServerInfo: Copy your settings by parts to new config in ServerInfo.json");
                }
            }


            foreach (var player in BasePlayer.activePlayerList)
                AddHelpButton(player);

            Config.Set("settings", _settings);
            SaveConfig();
        }

        void Unload()
        {
            foreach (var playerActiveTab in PlayerActiveTabs)
            {
                var player = BasePlayer.activePlayerList.FirstOrDefault(f => f.userID == playerActiveTab.Key);
                if (player == null)
                    continue;

                CuiHelper.DestroyUi(player, playerActiveTab.Value.MainPanelName);
                CuiHelper.DestroyUi(player, playerActiveTab.Value.ChatHelpButtonName);
            }

            PlayerActiveTabs.Clear();
        }

        [ConsoleCommand("changetab")]
        private void ChangeTab(ConsoleSystem.Arg arg)
        {
            if (arg.Connection == null || arg.Connection.player == null || !arg.HasArgs(1) || _settings == null || GuideEnabled)
                return;

            var player = arg.Connection.player as BasePlayer;
            if (player == null)
                return;

            ShowInfo(player, string.Empty, new[] { arg.GetString(0) });
        }

        [ConsoleCommand("changepage")]
        private void ChangePage(ConsoleSystem.Arg arg)
        {
            if (arg.Connection == null || arg.Connection.player == null || !arg.HasArgs(2) || _settings == null || GuideEnabled)
                return;

            var player = arg.Connection.player as BasePlayer;
            if (player == null)
                return;

            if (!PlayerActiveTabs.ContainsKey(player.userID.Get()))
                return;

            var playerInfoState = PlayerActiveTabs[player.userID.Get()];
            if (playerInfoState.ActiveTabIndex < 0 || playerInfoState.ActiveTabIndex >= _settings.Tabs.Count) return;
            var currentTab = _settings.Tabs[playerInfoState.ActiveTabIndex];
            var currentPageIndex = playerInfoState.PageIndex;

            var pageToChangeTo = arg.GetInt(0, 65535);
            var currentTabContentPanelName = playerInfoState.ActiveTabContentPanelName;
            var mainPanelName = arg.GetString(1);

            if (mainPanelName != playerInfoState.MainPanelName || pageToChangeTo < 0 || pageToChangeTo >= currentTab.Pages.Count) return;

            if (pageToChangeTo == currentPageIndex)
                return;

            CuiHelper.DestroyUi(player, currentTabContentPanelName);

            playerInfoState.PageIndex = pageToChangeTo;

            var container = new CuiElementContainer();
            var tabContentPanelName = CreateTabContent(currentTab, container, mainPanelName, pageToChangeTo);
            PlayerActiveTabs[player.userID.Get()].ActiveTabContentPanelName = tabContentPanelName;

            SendUI(player, container);
        }

        [ConsoleCommand("infoclose")]
        private void CloseInfo(ConsoleSystem.Arg arg)
        {
            if (arg.Connection == null || arg.Connection.player == null || !arg.HasArgs() || _settings == null || GuideEnabled)
                return;

            var player = arg.Connection.player as BasePlayer;
            if (player == null)
                return;

            if (!PlayerActiveTabs.ContainsKey(player.userID.Get()))
                return;

            const string defaultName = "defaultString";
            var mainPanelName = arg.GetString(0, defaultName);

            if (mainPanelName.Equals(defaultName, StringComparison.OrdinalIgnoreCase))
                return;

            PlayerInfoState state;
            PlayerActiveTabs.TryGetValue(player.userID.Get(), out state);
            if (state == null)
                return;

            CuiHelper.DestroyUi(player, mainPanelName);

            state.ActiveTabIndex = _settings.TabToOpenByDefault;
            state.MainPanelName = string.Empty;
            state.PageIndex = 0;
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || !player.IsConnected || _settings == null)
                return;

            if (player.HasPlayerFlag(BasePlayer.PlayerFlags.ReceivingSnapshot))
            {
                timer.Once(2, () => OnPlayerConnected(player));
                return;
            }

            PlayerInfoState state;
            PlayerActiveTabs.TryGetValue(player.userID.Get(), out state);

            if (state == null)
            {
                state = new PlayerInfoState(_settings);
                PlayerActiveTabs.Add(player.userID.Get(), state);
            }

            AddHelpButton(player);
            if (state.WelcomeSent) return;
            state.WelcomeSent = true;

            var chinese = IsChinese(player);
            SendReply(player, chinese
                ? $"<color=#F5C97A>欢迎 {player.displayName} 来到 CatServer 小猫咪 PVE</color>\n输入 <color=#F5C97A>/info</color> 查看玩法与服务器规则。"
                : $"<color=#F5C97A>Welcome {player.displayName} to CatServer PVE</color>\nType <color=#F5C97A>/info</color> to explore gameplay and server rules.");

            if (!state.InfoShownOnLogin)
                return;
            if (state.InfoShownOnLoginOnce && checkedPlayers.Contains(player.userID.Get()))
                return;
            ShowInfo(player, string.Empty, new string[0]);
            if (state.InfoShownOnLoginOnce)
                checkedPlayers.Add(player.userID.Get());
        }

        List<ulong> checkedPlayers = new List<ulong>();

        private bool IsChinese(BasePlayer player)
        {
            var language = lang.GetLanguage(player.UserIDString);
            return !string.IsNullOrEmpty(language) && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null || _settings == null)
                return;

            PlayerInfoState state;
            PlayerActiveTabs.TryGetValue(player.userID.Get(), out state);

            if (state == null)
                return;

            CuiHelper.DestroyUi(player, state.MainPanelName);

            CuiHelper.DestroyUi(player, state.ChatHelpButtonName);
            PlayerActiveTabs.Remove(player.userID.Get());
            checkedPlayers.Remove(player.userID.Get());
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            PlayerInfoState state;
            if (player != null && PlayerActiveTabs.TryGetValue(player.userID.Get(), out state)) CloseGuide(player, state);
        }

        private static void AddHelpButton(BasePlayer player)
        {
            if (_settings == null || !_settings.HelpButton.IsEnabled)
                return;

            var container = new CuiElementContainer();
            var helpChatButton = CreateHelpButton();
            var helpButtonName = container.Add(helpChatButton);
            if (!PlayerActiveTabs.ContainsKey(player.userID.Get()))
                PlayerActiveTabs[player.userID.Get()] = new PlayerInfoState(_settings);

            PlayerActiveTabs[player.userID.Get()].ChatHelpButtonName = helpButtonName;
            CuiHelper.AddUi(player, container);
        }

        [ConsoleCommand("info")]
        private void ShowConsoleInfo(ConsoleSystem.Arg arg)
        {
            if (arg == null || arg.Connection == null || arg.Connection.player == null || _settings == null)
                return;

            var player = arg.Connection.player as BasePlayer;
            if (player == null)
                return;
            if (!PlayerActiveTabs.ContainsKey(player.userID.Get()) || string.IsNullOrEmpty(PlayerActiveTabs[player.userID.Get()].MainPanelName))
                ShowInfo(player, string.Empty, null);
        }

        [ChatCommand("info")]
        private void ShowInfo(BasePlayer player, string command, string[] args)
        {
            if (player == null || _settings == null)
                return;

            if (!PlayerActiveTabs.ContainsKey(player.userID.Get()))
                PlayerActiveTabs.Add(player.userID.Get(), new PlayerInfoState(_settings));

            if (GuideEnabled)
            {
                var guideState = PlayerActiveTabs[player.userID.Get()];
                if (!guideState.GuideLanguageSet) { guideState.Chinese = IsChinese(player); guideState.GuideLanguageSet = true; }
                DrawGuide(player, guideState);
                return;
            }

            var oldPanelName = PlayerActiveTabs[player.userID.Get()].MainPanelName;
            if (!string.IsNullOrEmpty(oldPanelName))
                CuiHelper.DestroyUi(player, oldPanelName);

            var allowedTabs = _settings.Tabs
                .Where((tab, tabIndex) => string.IsNullOrEmpty(tab.OxideGroup) ||
                    tab.OxideGroup.Split(',')
                        .Any(group => Permission.UserHasGroup(player.userID.ToString(), group)))
                .ToList();
            if (allowedTabs.Count <= 0)
            {
                SendReply(player, "[GUI Help] You don't have permissions to see info.");
                return;
            }

            var tabToSelectIndex = IsChinese(player) ? 0 : Math.Min(1, allowedTabs.Count - 1);
            int requestedTab;
            if (args != null && args.Length == 1 && int.TryParse(args[0], out requestedTab)
                && requestedTab >= 0 && requestedTab < allowedTabs.Count)
                tabToSelectIndex = requestedTab;

            var container = new CuiElementContainer();
            var mainPanelName = AddMainPanel(container);
            var state = PlayerActiveTabs[player.userID.Get()];
            state.MainPanelName = mainPanelName;
            state.ActiveTabIndex = _settings.Tabs.IndexOf(allowedTabs[tabToSelectIndex]);
            state.PageIndex = 0;

            var activeAllowedTab = allowedTabs[tabToSelectIndex];
            var tabContentPanelName = CreateTabContent(activeAllowedTab, container, mainPanelName);
            var activeTabButtonName = AddActiveButton(tabToSelectIndex, activeAllowedTab, container, mainPanelName);


            for (int tabIndex = 0; tabIndex < allowedTabs.Count; tabIndex++)
            {
                if (tabIndex == tabToSelectIndex)
                    continue;

                AddNonActiveButton(tabIndex, container, allowedTabs[tabIndex], mainPanelName, activeTabButtonName);
            }
            PlayerActiveTabs[player.userID.Get()].ActiveTabContentPanelName = tabContentPanelName;
            SendUI(player, container);
        }


        // Locally adapted guide UI. Existing ServerInfo identity and /info command are retained.
        private bool GuideEnabled => _settings?.GuideSections != null && _settings.GuideSections.Count > 0;

        public sealed class GuideText
        {
            public string Zh = "", En = "";
            public string Get(bool chinese) => chinese && !string.IsNullOrEmpty(Zh) ? Zh : En ?? "";
        }
        public sealed class GuideBlock
        {
            public GuideText Heading = new GuideText(), Body = new GuideText();
        }
        public sealed class GuidePage
        {
            public string Id = "", RequiredPlugin = "", OxideGroup = "";
            public bool Visible = true;
            public GuideText Title = new GuideText(), Summary = new GuideText();
            public List<GuideBlock> Blocks = new List<GuideBlock>();
        }
        public sealed class GuideSection
        {
            public string Id = "", OxideGroup = "";
            public bool Visible = true;
            public GuideText Title = new GuideText();
            public List<GuidePage> Pages = new List<GuidePage>();
        }

        private static string ValidateGuide(List<GuideSection> sections)
        {
            if (sections == null || sections.Count == 0) return null;
            if (sections.Count > 7) return "at most seven sections fit this layout";
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in sections)
            {
                if (section == null || !GuideId(section.Id) || !ids.Add(section.Id) || !GuideTextValid(section.Title, 32)) return "invalid section";
                if (section.Pages == null || section.Pages.Count < 1 || section.Pages.Count > 8) return "a section needs one to eight pages";
                var pages = new HashSet<string>(StringComparer.Ordinal);
                foreach (var page in section.Pages)
                {
                    if (page == null || !GuideId(page.Id) || !pages.Add(page.Id) || !GuideTextValid(page.Title, 40) || !GuideTextValid(page.Summary, 130)) return "invalid page";
                    if (page.Blocks == null || page.Blocks.Count < 1 || page.Blocks.Count > 4) return "a page needs one to four blocks";
                    foreach (var block in page.Blocks)
                        if (block == null || !GuideTextValid(block.Heading, 40) || !GuideTextValid(block.Body, 240)) return "invalid content block";
                }
            }
            return null;
        }
        private static bool GuideId(string value) => !string.IsNullOrEmpty(value) && value.Length <= 32 &&
            value.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-');
        private static bool GuideTextValid(GuideText text, int limit) => text != null &&
            !string.IsNullOrWhiteSpace(text.Zh) && !string.IsNullOrWhiteSpace(text.En) && text.Zh.Length <= limit && text.En.Length <= limit;

        private bool GuideGroup(BasePlayer player, string group) => string.IsNullOrEmpty(group) ||
            group.Split(',').Any(g => Permission.UserHasGroup(player.UserIDString, g.Trim()));
        private bool GuidePageVisible(BasePlayer player, GuidePage page) => page != null && page.Visible &&
            GuideGroup(player, page.OxideGroup) && (string.IsNullOrEmpty(page.RequiredPlugin) || plugins.Find(page.RequiredPlugin)?.IsLoaded == true);
        private List<GuideSection> GuideSections(BasePlayer player) => _settings.GuideSections.Where(s => s != null && s.Visible &&
            GuideGroup(player, s.OxideGroup) && s.Pages != null && s.Pages.Any(p => GuidePageVisible(player, p))).ToList();
        private List<GuidePage> GuidePages(BasePlayer player, GuideSection section) => section.Pages.Where(p => GuidePageVisible(player, p)).ToList();

        // Pure action policy: also exercised by the offline behavioral test.
        private static bool ValidGuideAction(string[] args, string token, string[] sections, string[] pages)
        {
            if (args == null || args.Length < 2 || string.IsNullOrEmpty(token) || args[0] != token) return false;
            switch (args[1])
            {
                case "close": return args.Length == 2;
                case "language": return args.Length == 3 && (args[2] == "zh" || args[2] == "en");
                case "section": return args.Length == 3 && sections.Contains(args[2]);
                case "page": return args.Length == 3 && pages.Contains(args[2]);
                default: return false;
            }
        }

        [ConsoleCommand("serverinfo.guide")]
        private void GuideAction(ConsoleSystem.Arg arg)
        {
            var player = arg?.Player();
            PlayerInfoState state;
            if (player == null || !player.IsConnected || player.IsNpc || !GuideEnabled ||
                !PlayerActiveTabs.TryGetValue(player.userID.Get(), out state) || string.IsNullOrEmpty(state.MainPanelName)) return;
            if (player.IsDead()) { CloseGuide(player, state); return; }
            var sections = GuideSections(player);
            var section = sections.FirstOrDefault(s => s.Id == state.GuideSectionId);
            var pages = section == null ? new List<GuidePage>() : GuidePages(player, section);
            var args = arg.Args?.Select(a => a.ToString()).ToArray();
            if (!ValidGuideAction(args, state.GuideToken, sections.Select(s => s.Id).ToArray(), pages.Select(p => p.Id).ToArray())) return;
            if (args[1] == "close") { CloseGuide(player, state); return; }
            if (UnityEngine.Time.realtimeSinceStartup - state.LastGuideAction < 0.12f) return;
            state.LastGuideAction = UnityEngine.Time.realtimeSinceStartup;
            switch (args[1])
            {
                case "language": state.Chinese = args[2] == "zh"; break;
                case "section": state.GuideSectionId = args[2]; state.GuidePageId = ""; break;
                case "page": state.GuidePageId = args[2]; break;
            }
            DrawGuide(player, state);
        }

        private void CloseGuide(BasePlayer player, PlayerInfoState state)
        {
            if (!string.IsNullOrEmpty(state.MainPanelName)) CuiHelper.DestroyUi(player, state.MainPanelName);
            state.MainPanelName = "";
            state.GuideToken = "";
        }
        private void OnPluginLoaded(Oxide.Core.Plugins.Plugin plugin) => RefreshGuides();
        private void OnPluginUnloaded(Oxide.Core.Plugins.Plugin plugin) => RefreshGuides();
        private void RefreshGuides()
        {
            if (!GuideEnabled) return;
            NextTick(() => {
                foreach (var player in BasePlayer.activePlayerList)
                {
                    PlayerInfoState state;
                    if (PlayerActiveTabs.TryGetValue(player.userID.Get(), out state) && !string.IsNullOrEmpty(state.MainPanelName)) DrawGuide(player, state);
                }
            });
        }

        private void DrawGuide(BasePlayer player, PlayerInfoState state)
        {
            if (!player.IsConnected || player.IsDead()) { CloseGuide(player, state); return; }
            var sections = GuideSections(player);
            if (sections.Count == 0) { CloseGuide(player, state); return; }
            var section = sections.FirstOrDefault(s => s.Id == state.GuideSectionId) ?? sections[0];
            var pages = GuidePages(player, section);
            var page = pages.FirstOrDefault(p => p.Id == state.GuidePageId) ?? pages[0];
            state.GuideSectionId = section.Id;
            state.GuidePageId = page.Id;
            CloseGuide(player, state);
            state.GuideToken = Guid.NewGuid().ToString("N");
            state.MainPanelName = "CatServer.Guide." + player.UserIDString;
            bool zh = state.Chinese;
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel {
                Image = { Color = "0.035 0.045 0.055 0.98" }, CursorEnabled = true,
                RectTransform = { AnchorMin = _settings.Position.GetRectTransformAnchorMin(), AnchorMax = _settings.Position.GetRectTransformAnchorMax() }
            }, "Overlay", state.MainPanelName);
            string root = state.MainPanelName;
            GuidePanel(ui, root, "0.055 0.07 0.085 1", 0, 0, 0.215f, 1);
            GuidePanel(ui, root, "0.13 0.16 0.19 1", 0.215f, 0.025f, 0.216f, 0.975f);
            GuideLabel(ui, root, "CatServer", 25, 0.025f, 0.90f, 0.205f, 0.963f, "0.96 0.79 0.48 1");
            GuideLabel(ui, root, zh ? "小猫咪 · 玩家指南" : "PvE · Player Guide", 13, 0.025f, 0.854f, 0.205f, 0.905f, "0.62 0.67 0.72 1");
            for (int i = 0; i < sections.Count; i++)
            {
                float top = 0.80f - i * 0.085f;
                bool active = sections[i].Id == section.Id;
                GuideButton(ui, root, sections[i].Title.Get(zh), "section " + sections[i].Id, state, 0.025f, top - 0.064f, 0.19f, top, active, 16);
            }
            GuideLabel(ui, root, "PVE  /  Linux\n中文  /  English", 12, 0.025f, 0.035f, 0.205f, 0.13f, "0.53 0.58 0.64 1");
            GuideLabel(ui, root, section.Title.Get(zh), 13, 0.245f, 0.914f, 0.60f, 0.965f, "0.62 0.67 0.72 1");
            GuideButton(ui, root, "中文", "language zh", state, 0.755f, 0.923f, 0.83f, 0.975f, zh, 13);
            GuideButton(ui, root, "EN", "language en", state, 0.835f, 0.923f, 0.905f, 0.975f, !zh, 13);
            GuideButton(ui, root, "×", "close", state, 0.924f, 0.923f, 0.972f, 0.975f, false, 18);
            GuideLabel(ui, root, page.Title.Get(zh), 24, 0.245f, 0.835f, 0.97f, 0.908f, "0.96 0.97 0.98 1");
            GuideLabel(ui, root, page.Summary.Get(zh), 14, 0.245f, 0.782f, 0.97f, 0.836f, "0.67 0.72 0.77 1");
            if (pages.Count > 1)
                for (int i = 0; i < pages.Count; i++)
                {
                    int col = i % 4, row = i / 4;
                    float x = 0.245f + col * 0.183f, top = 0.773f - row * 0.061f;
                    GuideButton(ui, root, pages[i].Title.Get(zh), "page " + pages[i].Id, state, x, top - 0.049f, x + 0.172f, top, page.Id == pages[i].Id, 13);
                }
            for (int i = 0; i < page.Blocks.Count; i++)
            {
                int col = i % 2, row = i / 2;
                bool overview = pages.Count == 1;
                float x = 0.245f + col * 0.367f, y = (overview ? 0.435f : 0.375f) - row * (overview ? 0.345f : 0.285f);
                string card = GuidePanel(ui, root, "0.075 0.09 0.11 1", x, y, x + 0.352f, y + (overview ? 0.315f : 0.259f));
                GuidePanel(ui, card, "0.60 0.40 0.22 1", 0, 0.15f, 0.006f, 0.85f);
                GuideLabel(ui, card, page.Blocks[i].Heading.Get(zh), 16, 0.055f, 0.73f, 0.945f, 0.92f, "0.96 0.79 0.48 1");
                GuideLabel(ui, card, page.Blocks[i].Body.Get(zh), 14, 0.055f, 0.06f, 0.945f, 0.69f, "0.82 0.86 0.89 1");
            }
            GuideLabel(ui, root, zh ? "/menu 操作菜单    ·    /info 玩家指南" : "/menu Server Menu    ·    /info Player Guide", 12, 0.245f, 0.025f, 0.975f, 0.072f, "0.50 0.56 0.62 1");
            CuiHelper.AddUi(player, ui);
        }

        private static string GuideAnchor(float x, float y) => x.ToString("0.###", CultureInfo.InvariantCulture) + " " + y.ToString("0.###", CultureInfo.InvariantCulture);
        private static string GuidePanel(CuiElementContainer ui, string parent, string color, float x1, float y1, float x2, float y2)
        {
            return ui.Add(new CuiPanel { Image = { Color = color }, RectTransform = { AnchorMin = GuideAnchor(x1, y1), AnchorMax = GuideAnchor(x2, y2) } }, parent);
        }
        private static void GuideLabel(CuiElementContainer ui, string parent, string text, int size, float x1, float y1, float x2, float y2, string color)
        {
            ui.Add(new CuiLabel { Text = { Text = text, FontSize = size, Align = TextAnchor.UpperLeft, Color = color },
                RectTransform = { AnchorMin = GuideAnchor(x1, y1), AnchorMax = GuideAnchor(x2, y2) } }, parent);
        }
        private static void GuideButton(CuiElementContainer ui, string parent, string text, string action, PlayerInfoState state,
            float x1, float y1, float x2, float y2, bool active, int size)
        {
            ui.Add(new CuiButton { Button = { Color = active ? "0.31 0.23 0.145 1" : "0.11 0.135 0.16 1", Command = "serverinfo.guide " + state.GuideToken + " " + action },
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter, Color = active ? "0.96 0.79 0.48 1" : "0.77 0.82 0.86 1" },
                RectTransform = { AnchorMin = GuideAnchor(x1, y1), AnchorMax = GuideAnchor(x2, y2) } }, parent);
        }

        [ConsoleCommand("serverinfo.status")]
        private void GuideStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            arg.ReplyWith("ServerInfo 0.6.0 guide=" + GuideEnabled + " sections=" + (_settings?.GuideSections?.Count ?? 0) +
                " pages=" + (_settings?.GuideSections?.Sum(s => s.Pages?.Count ?? 0) ?? 0) +
                " open=" + PlayerActiveTabs.Values.Count(s => !string.IsNullOrEmpty(s.MainPanelName)));
        }

        private static void SendUI(BasePlayer player, CuiElementContainer container)
        {
            var json = JsonConvert.SerializeObject(container, Formatting.None, new JsonSerializerSettings
            {
                StringEscapeHandling = StringEscapeHandling.Default,
                DefaultValueHandling = DefaultValueHandling.Ignore,
                Formatting = Formatting.Indented
            });
            json = json.Replace(@"\t", "\t");
            json = json.Replace(@"\n", "\n");

            CuiHelper.AddUi(player, container);
        }

        private static string AddMainPanel(CuiElementContainer container)
        {
            Color backgroundColor;
            ColorExtensions.TryParseHexString(_settings.BackgroundColor, out backgroundColor);
            var mainPanel = new CuiPanel
            {
                Image =
                {
                    Color = ColorExtensions.ToRustFormatString(backgroundColor)
                },
                CursorEnabled = true,
                RectTransform =
                {
                    AnchorMin = _settings.Position.GetRectTransformAnchorMin(),
                    AnchorMax = _settings.Position.GetRectTransformAnchorMax()
                }
            };

            var tabContentPanelName = container.Add(mainPanel);
            if (!_settings.BackgroundImage.Enabled)
                return tabContentPanelName;

            var backgroundImage = CreateImage(tabContentPanelName, _settings.BackgroundImage);

            container.Add(backgroundImage);

            return tabContentPanelName;
        }

        private static CuiElement CreateImage(string panelName, ImageSettings settings)
        {
            var element = new CuiElement();
            var image = new CuiRawImageComponent
            {
                Url = settings.Url,
                Color = string.Format("1 1 1 {0:F1}", (settings.TransparencyInPercent / 100.0f))
            };

            var position = settings.Position;
            var rectTransform = new CuiRectTransformComponent
            {
                AnchorMin = position.GetRectTransformAnchorMin(),
                AnchorMax = position.GetRectTransformAnchorMax()
            };
            element.Components.Add(image);
            element.Components.Add(rectTransform);
            element.Name = CuiHelper.GetGuid();
            element.Parent = panelName;

            return element;
        }

        private string CreateTabContent(HelpTab helpTab, CuiElementContainer container, string mainPanelName, int pageIndex = 0)
        {
            var tabPanelName = CreateTab(helpTab, container, mainPanelName, pageIndex);
            var closeButton = CreateCloseButton(mainPanelName, _settings.CloseButtonColor);
            container.Add(closeButton, tabPanelName);
            return tabPanelName;
        }

        private static string CreateTab(HelpTab helpTab, CuiElementContainer container, string mainPanelName, int pageIndex)
        {
            var tabPanelName = CreateTabPanel(container, mainPanelName, "#00000000");

            var currentPage = helpTab.Pages.ElementAtOrDefault(pageIndex);
            if (currentPage == null)
                return tabPanelName;

            foreach (var imageSettings in currentPage.ImageSettings)
            {
                var imageObject = CreateImage(tabPanelName, imageSettings);
                container.Add(imageObject);
            }

            var cuiLabel = CreateHeaderLabel(helpTab);
            container.Add(cuiLabel, tabPanelName);

            var bodyLabel = new CuiLabel
            {
                RectTransform =
                {
                    AnchorMin = "0.01 0.12",
                    AnchorMax = "0.85 0.83"
                },
                Text =
                {
                    Align = TextAnchor.UpperLeft,
                    FontSize = helpTab.TextFontSize,
                    Color = "1 1 1 1",
                    Text = string.Join("\n", currentPage.TextLines)
                }
            };
            container.Add(bodyLabel, tabPanelName);

            if (pageIndex > 0)
            {
                var prevPageButton = CreatePrevPageButton(mainPanelName, pageIndex, _settings.PrevPageButtonColor);
                container.Add(prevPageButton, tabPanelName);
            }

            if (helpTab.Pages.Count - 1 == pageIndex)
                return tabPanelName;

            var nextPageButton = CreateNextPageButton(mainPanelName, pageIndex, _settings.NextPageButtonColor);
            container.Add(nextPageButton, tabPanelName);

            return tabPanelName;
        }

        private static string CreateTabPanel(CuiElementContainer container, string mainPanelName, string hexColor)
        {
            Color backgroundColor;
            ColorExtensions.TryParseHexString(hexColor, out backgroundColor);

            return container.Add(new CuiPanel
            {
                CursorEnabled = false,
                Image =
                {
                    Color = ColorExtensions.ToRustFormatString(backgroundColor),
                },
                RectTransform =
                {
                    AnchorMin = "0.22 0.01",
                    AnchorMax = "0.99 0.98"
                }
            }, mainPanelName);
        }

        private static string CreateTabContentPanel(CuiElementContainer container, string mainPanelName, string hexColor)
        {
            Color backgroundColor;
            ColorExtensions.TryParseHexString(hexColor, out backgroundColor);

            return container.Add(new CuiPanel
            {
                CursorEnabled = false,
                Image =
                {
                    Color = ColorExtensions.ToRustFormatString(backgroundColor),
                },
                RectTransform =
                {
                    AnchorMin = "0 0",
                    AnchorMax = "0.86 1"
                }
            }, mainPanelName);
        }

        private static CuiLabel CreateHeaderLabel(HelpTab helpTab)
        {
            return new CuiLabel
            {
                RectTransform =
                {
                    AnchorMin = "0.01 0.85",
                    AnchorMax = "1.0 0.98"
                },
                Text =
                {
                    Align = helpTab.HeaderAnchor,
                    FontSize = helpTab.HeaderFontSize,
                    Color = "1 1 1 1",
                    Text = helpTab.HeaderText
                }
            };
        }

        private static CuiButton CreateCloseButton(string mainPanelName, string hexColor)
        {
            Color color;
            ColorExtensions.TryParseHexString(hexColor, out color);
            return new CuiButton
            {
                Button =
                {
                    Command = string.Format("infoclose {0}", mainPanelName),
                    Close = mainPanelName,
                    Color = ColorExtensions.ToRustFormatString(color)
                },
                RectTransform =
                {
                    AnchorMin = "0.86 0.93",
                    AnchorMax = "0.97 0.99"
                },
                Text =
                {
                    Text = _settings.CloseButtonText,
                    FontSize = 18,
                    Align = TextAnchor.MiddleCenter
                }
            };
        }

        private static CuiButton CreateHelpButton()
        {
            Color color;
            ColorExtensions.TryParseHexString(_settings.HelpButton.Color, out color);
            return new CuiButton
            {
                Button =
                {
                    Command = "info",
                    Color = ColorExtensions.ToRustFormatString(color)
                },
                RectTransform =
                {
                    AnchorMin = _settings.HelpButton.Position.GetRectTransformAnchorMin(),
                    AnchorMax = _settings.HelpButton.Position.GetRectTransformAnchorMax()
                },
                Text =
                {
                    Text = _settings.HelpButton.Text,
                    FontSize = _settings.HelpButton.FontSize,
                    Align = TextAnchor.MiddleCenter
                }
            };
        }

        private static CuiButton CreatePrevPageButton(string mainPanelName, int pageIndex, string hexColor)
        {
            Color color;
            ColorExtensions.TryParseHexString(hexColor, out color);
            return new CuiButton
            {
                Button =
                {
                    Command = string.Format("changepage {0} {1}", pageIndex - 1, mainPanelName),
                    Color = ColorExtensions.ToRustFormatString(color)
                },
                RectTransform =
                {
                    AnchorMin = "0.86 0.01",
                    AnchorMax = "0.97 0.07"
                },
                Text =
                {
                    Text = _settings.PrevPageText,
                    FontSize = 18,
                    Align = TextAnchor.MiddleCenter
                }
            };
        }

        private static CuiButton CreateNextPageButton(string mainPanelName, int pageIndex, string hexColor)
        {
            Color color;
            ColorExtensions.TryParseHexString(hexColor, out color);
            return new CuiButton
            {
                Button =
                {
                    Command = string.Format("changepage {0} {1}", pageIndex + 1, mainPanelName),
                    Color = ColorExtensions.ToRustFormatString(color)
                },
                RectTransform =
                {
                    AnchorMin = "0.86 0.08",
                    AnchorMax = "0.97 0.15"
                },
                Text =
                {
                    Text = _settings.NextPageText,
                    FontSize = 18,
                    Align = TextAnchor.MiddleCenter
                }
            };
        }

        private static void AddNonActiveButton(
             int tabIndex,
             CuiElementContainer container,
             HelpTab helpTab,
             string mainPanelName,
             string activeTabButtonName)
        {
            Color nonActiveButtonColor;
            ColorExtensions.TryParseHexString(_settings.InactiveButtonColor, out nonActiveButtonColor);

            CuiButton helpTabButton = CreateTabButton(tabIndex, helpTab, nonActiveButtonColor);
            helpTabButton.Button.Command = string.Format(CultureInfo.InvariantCulture, "changetab {0}", tabIndex);
            container.Add(helpTabButton, mainPanelName);
        }

        private static string AddActiveButton(
            int activeTabIndex,
            HelpTab activeTab,
            CuiElementContainer container,
            string mainPanelName)
        {
            Color activeButtonColor;
            ColorExtensions.TryParseHexString(_settings.ActiveButtonColor, out activeButtonColor);

            var activeHelpTabButton = CreateTabButton(activeTabIndex, activeTab, activeButtonColor);
            var activeTabButtonName = container.Add(activeHelpTabButton, mainPanelName);
            return activeTabButtonName;
        }

        private static CuiButton CreateTabButton(int tabIndex, HelpTab helpTab, Color color)
        {
            const float verticalMargin = 0.03f;
            const float buttonHeight = 0.06f;

            return new CuiButton
            {
                Button =
                {
                    Color = ColorExtensions.ToRustFormatString(color)
                },
                RectTransform =
                {
                    AnchorMin = string.Format(CultureInfo.InvariantCulture, "0.01 {0}", 1 - ((verticalMargin + buttonHeight) * (tabIndex + 1))),
                    AnchorMax = string.Format(CultureInfo.InvariantCulture, "0.20 {0}", 1 - ((verticalMargin * (tabIndex + 1)) + (tabIndex * buttonHeight)))
                },
                Text =
                {
                    Text = helpTab.ButtonText,
                    FontSize = helpTab.TabButtonFontSize,
                    Align = helpTab.TabButtonAnchor
                }
            };
        }

        [JsonObject]
        public sealed class Settings
        {
            public Settings()
            {
                Tabs = new List<HelpTab>();
                ShowInfoOnPlayerInit = true;
                ShowInfoOnlyOncePerRuntime = true;
                TabToOpenByDefault = 0;
                Position = new Position();

                //ActiveButtonColor = "#" + Color.cyan.ToHexStringRGBA();
                //InactiveButtonColor = "#" + Color.gray.ToHexStringRGBA();
                //CloseButtonColor = "#" + Color.gray.ToHexStringRGBA();
                //PrevPageButtonColor = "#" + Color.gray.ToHexStringRGBA();
                //NextPageButtonColor = "#" + Color.gray.ToHexStringRGBA();
                //BackgroundColor = "#" + new Color(0f, 0f, 0f, 1.0f).ToHexStringRGBA();

                ActiveButtonColor = "#" + ColorExtensions.ToHexStringRGBA(Color.cyan);
                InactiveButtonColor = "#" + ColorExtensions.ToHexStringRGBA(Color.gray);
                CloseButtonColor = "#" + ColorExtensions.ToHexStringRGBA(Color.gray);
                PrevPageButtonColor = "#" + ColorExtensions.ToHexStringRGBA(Color.gray);
                NextPageButtonColor = "#" + ColorExtensions.ToHexStringRGBA(Color.gray);
                BackgroundColor = "#" + ColorExtensions.ToHexStringRGBA(new Color(0f, 0f, 0f, 1.0f));
                NextPageText = "Next Page";
                PrevPageText = "Prev Page";
                CloseButtonText = "Close";

                HelpButton = new HelpButtonSettings();

                BackgroundImage = new BackgroundImageSettings();
            }

            public List<HelpTab> Tabs { get; set; }
            public List<GuideSection> GuideSections { get; set; } = new List<GuideSection>();
            public bool ShowInfoOnPlayerInit { get; set; }
            public bool ShowInfoOnlyOncePerRuntime { get; set; }

            public int TabToOpenByDefault { get; set; }

            public Position Position { get; set; }
            public BackgroundImageSettings BackgroundImage { get; set; }

            public string ActiveButtonColor { get; set; }
            public string InactiveButtonColor { get; set; }
            public string CloseButtonColor { get; set; }
            public string CloseButtonText { get; set; }
            public string NextPageButtonColor { get; set; }
            public string NextPageText { get; set; }
            public string PrevPageButtonColor { get; set; }
            public string PrevPageText { get; set; }
            public string BackgroundColor { get; set; }

            public HelpButtonSettings HelpButton { get; set; }

            public bool UpgradedConfig { get; set; }

            public static Settings CreateDefault()
            {
                var settings = new Settings();
                var firstTab = new HelpTab
                {
                    ButtonText = "First Tab",
                    HeaderText = "First Tab",
                    Pages =
                    {
                        new HelpTabPage
                        {
                            TextLines =
                            {
                                "This is first tab, first page.",
                                "Add some text here by adding more lines.",
                                "You should replace all default text lines with whatever you feel up to",
                                "type <color=red> /info </color> to open this window",
                                "Press next page to check second page.",
                                "You may add more pages in config file."
                            },
                            ImageSettings =
                            {
                                new ImageSettings
                                {
                                    Position = new Position
                                    {
                                        MinX = 0,
                                        MaxX = 0.5f,
                                        MinY = 0,
                                        MaxY = 0.5f
                                    },
                                    Url = "http://th04.deviantart.net/fs70/PRE/f/2012/223/4/4/rust_logo_by_furrypigdog-d5aqi3r.png"
                                },
                                new ImageSettings
                                {
                                    Position = new Position
                                    {
                                        MinX = 0.5f,
                                        MaxX = 1f,
                                        MinY = 0,
                                        MaxY = 0.5f
                                    },
                                    Url = "http://files.enjin.com/176331/IMGS/LOGO_RUST1.fw.png"
                                },
                                new ImageSettings
                                {
                                    Position = new Position
                                    {
                                        MinX = 0,
                                        MaxX = 0.5f,
                                        MinY = 0.5f,
                                        MaxY = 1f
                                    },
                                    Url = "http://files.enjin.com/176331/IMGS/LOGO_RUST1.fw.png"
                                },
                                new ImageSettings
                                {
                                    Position = new Position
                                    {
                                        MinX = 0.5f,
                                        MaxX = 1f,
                                        MinY = 0.5f,
                                        MaxY = 1f
                                    },
                                    Url = "http://th04.deviantart.net/fs70/PRE/f/2012/223/4/4/rust_logo_by_furrypigdog-d5aqi3r.png"
                                },
                            }
                        },
                        new HelpTabPage
                        {
                            TextLines =
                            {
                                "This is first tab, second page",
                                "Add some text here by adding more lines.",
                                "You should replace all default text lines with whatever you feel up to",
                                "type <color=red> /info </color> to open this window",
                                "Press next page to check third page.",
                                "Press prev page to go back to first page.",
                                "You may add more pages in config file."
                            }
                        }
                        ,
                        new HelpTabPage
                        {
                            TextLines =
                            {
                                "This is first tab, third page",
                                "Add some text here by adding more lines.",
                                "You should replace all default text lines with whatever you feel up to",
                                "type <color=red> /info </color> to open this window",
                                "Press prev page to go back to second page.",
                            }
                        }
                    }
                };
                var secondTab = new HelpTab
                {
                    ButtonText = "Second Tab",
                    HeaderText = "Second Tab",
                    Pages =
                    {
                        new HelpTabPage
                        {
                            TextLines =
                            {
                                "This is second tab, first page.",
                                "Add some text here by adding more lines.",
                                "You should replace all default text lines with whatever you feel up to",
                                "type <color=red> /info </color> to open this window",
                                "You may add more pages in config file."
                            }
                        }
                    }
                };
                var thirdTab = new HelpTab
                {
                    ButtonText = "Third Tab",
                    HeaderText = "Third Tab",
                    Pages =
                    {
                        new HelpTabPage
                        {
                            TextLines =
                            {
                                "This is third tab, first page.",
                                "Add some text here by adding more lines.",
                                "You should replace all default text lines with whatever you feel up to",
                                "type <color=red> /info </color> to open this window",
                                "You may add more pages in config file."
                            }
                        }
                    }
                };

                settings.Tabs.Add(firstTab);
                settings.Tabs.Add(secondTab);
                settings.Tabs.Add(thirdTab);

                return settings;
            }
        }

        public sealed class Position
        {
            public Position()
            {
                MinX = 0.15f;
                MaxX = 0.9f;
                MinY = 0.2f;
                MaxY = 0.9f;
            }

            public float MinX { get; set; }
            public float MaxX { get; set; }
            public float MinY { get; set; }
            public float MaxY { get; set; }

            public string GetRectTransformAnchorMin()
            {
                return string.Format(CultureInfo.InvariantCulture, "{0} {1}", MinX, MinY);
            }

            public string GetRectTransformAnchorMax()
            {
                return string.Format(CultureInfo.InvariantCulture, "{0} {1}", MaxX, MaxY);
            }
        }

        public sealed class HelpTab
        {
            private string _headerText;
            private string _buttonText;

            public HelpTab()
            {
                ButtonText = "Default ServerInfo Help Tab";
                HeaderText = "Default ServerInfo Help";
                Pages = new List<HelpTabPage>();
                TextFontSize = 16;
                HeaderFontSize = 32;
                TabButtonFontSize = 16;
                TextAnchor = TextAnchor.MiddleLeft;
                HeaderAnchor = TextAnchor.UpperLeft;
                TabButtonAnchor = TextAnchor.MiddleCenter;
                OxideGroup = string.Empty;
            }

            public string ButtonText
            {
                get { return string.IsNullOrEmpty(_buttonText) ? _headerText : _buttonText; }
                set { _buttonText = value; }
            }

            public string HeaderText
            {
                get
                {
                    return string.IsNullOrEmpty(_headerText) ? _buttonText : _headerText;
                }
                set { _headerText = value; }
            }

            public List<HelpTabPage> Pages { get; set; }

            public TextAnchor TabButtonAnchor { get; set; }
            public int TabButtonFontSize { get; set; }

            public TextAnchor HeaderAnchor { get; set; }
            public int HeaderFontSize { get; set; }

            public int TextFontSize { get; set; }
            public TextAnchor TextAnchor { get; set; }

            public string OxideGroup { get; set; }
        }

        public sealed class HelpTabPage
        {
            public List<string> TextLines { get; set; }
            public List<ImageSettings> ImageSettings { get; set; }

            public HelpTabPage()
            {
                TextLines = new List<string>();
                ImageSettings = new List<ImageSettings>();
            }
        }

        public class ImageSettings
        {
            public Position Position { get; set; }
            public string Url { get; set; }
            public int TransparencyInPercent { get; set; }

            public ImageSettings()
            {
                Position = new Position
                {
                    MaxX = 1.0f,
                    MaxY = 1.0f,
                    MinY = 0.0f,
                    MinX = 0.0f
                };
                Url = "http://7-themes.com/data_images/out/35/6889756-black-backgrounds.jpg";
                TransparencyInPercent = 100;
            }
        }

        public sealed class BackgroundImageSettings : ImageSettings
        {
            public bool Enabled { get; set; }

            public BackgroundImageSettings()
            {
                Enabled = false;
            }
        }

        public sealed class HelpButtonSettings
        {
            public bool IsEnabled { get; set; }
            public string Text { get; set; }
            public Position Position { get; set; }
            public string Color { get; set; }
            public int FontSize { get; set; }

            public HelpButtonSettings()
            {
                IsEnabled = false;
                Text = "Help";
                Color = "#" + ColorExtensions.ToHexStringRGBA(UnityEngine.Color.gray);

                FontSize = 18;

                Position = new Position { MinX = 0.00f, MaxX = 0.05f, MinY = 0.10f, MaxY = 0.14f };
            }
        }

        public sealed class PlayerInfoState
        {
            public PlayerInfoState(Settings settings)
            {
                if (settings == null) throw new ArgumentNullException("settings");

                ActiveTabIndex = settings.TabToOpenByDefault;
                PageIndex = 0;
                InfoShownOnLogin = settings.ShowInfoOnPlayerInit;
                InfoShownOnLoginOnce = settings.ShowInfoOnlyOncePerRuntime;
                ActiveTabContentPanelName = string.Empty;
                ChatHelpButtonName = string.Empty;
                MainPanelName = string.Empty;
            }

            public bool Chinese, GuideLanguageSet, WelcomeSent;
            public string GuideSectionId = "home", GuidePageId = "", GuideToken = "";
            public float LastGuideAction = -100f;
            public int ActiveTabIndex { get; set; }
            public int PageIndex { get; set; }
            public bool InfoShownOnLogin { get; set; }
            public bool InfoShownOnLoginOnce { get; set; }
            public string ActiveTabContentPanelName { get; set; }
            public string ChatHelpButtonName { get; set; }
            public string MainPanelName { get; set; }
        }

        public static class ColorExtensions
        {
            public static string ToRustFormatString(Color color)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0:F2} {1:F2} {2:F2} {3:F2}", color.r, color.g, color.b, color.a);
            }

            //
            // UnityEngine 5.1 Color extensions which were removed in 5.2
            //

            public static string ToHexStringRGB(Color col)
            {
                Color32 color = col;
                return string.Format("{0}{1}{2}", color.r, color.g, color.b);
            }

            public static string ToHexStringRGBA(Color col)
            {
                Color32 color = col;
                return string.Format("{0}{1}{2}{3}", color.r, color.g, color.b, color.a);
            }

            public static bool TryParseHexString(string hexString, out Color color)
            {
                try
                {
                    color = FromHexString(hexString);
                    return true;
                }
                catch
                {
                    color = Color.white;
                    return false;
                }
            }

            private static Color FromHexString(string hexString)
            {
                if (string.IsNullOrEmpty(hexString))
                {
                    throw new InvalidOperationException("Cannot convert an empty/null string.");
                }
                var trimChars = new[] { '#' };
                var str = hexString.Trim(trimChars);
                switch (str.Length)
                {
                    case 3:
                        {
                            var chArray2 = new[] { str[0], str[0], str[1], str[1], str[2], str[2], 'F', 'F' };
                            str = new string(chArray2);
                            break;
                        }
                    case 4:
                        {
                            var chArray3 = new[] { str[0], str[0], str[1], str[1], str[2], str[2], str[3], str[3] };
                            str = new string(chArray3);
                            break;
                        }
                    default:
                        if (str.Length < 6)
                        {
                            str = str.PadRight(6, '0');
                        }
                        if (str.Length < 8)
                        {
                            str = str.PadRight(8, 'F');
                        }
                        break;
                }
                var r = byte.Parse(str.Substring(0, 2), NumberStyles.HexNumber);
                var g = byte.Parse(str.Substring(2, 2), NumberStyles.HexNumber);
                var b = byte.Parse(str.Substring(4, 2), NumberStyles.HexNumber);
                var a = byte.Parse(str.Substring(6, 2), NumberStyles.HexNumber);

                return new Color32(r, g, b, a);
            }
        }
    }
}
