// Server Info by FastBurst, GPL-3.0. Local guide rewrite by OWALabuy.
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
    [Info("Server Info", "FastBurst", "1.0.0")]
    [Description("Bilingual PvE player handbook UI (/info)")]
    public sealed class ServerInfo : RustPlugin
    {
        private GuideConfig _config;
        private readonly Dictionary<ulong, PlayerGuideState> _states = new Dictionary<ulong, PlayerGuideState>();
        private readonly HashSet<ulong> _shownOnLogin = new HashSet<ulong>();
        private static readonly Permission Perm = Interface.GetMod().GetLibrary<Permission>();

        #region Config Models

        public sealed class GuideText
        {
            public string Zh = string.Empty;
            public string En = string.Empty;

            public string Get(bool chinese)
            {
                if (chinese && !string.IsNullOrEmpty(Zh))
                {
                    return Zh;
                }

                return !string.IsNullOrEmpty(En) ? En : (Zh ?? string.Empty);
            }
        }

        public sealed class GuidePosition
        {
            public float MinX = 0.1f;
            public float MaxX = 0.9f;
            public float MinY = 0.1f;
            public float MaxY = 0.9f;

            public string AnchorMin() => string.Format(CultureInfo.InvariantCulture, "{0:0.###} {1:0.###}", MinX, MinY);
            public string AnchorMax() => string.Format(CultureInfo.InvariantCulture, "{0:0.###} {1:0.###}", MaxX, MaxY);
        }

        public sealed class GuideBlock
        {
            public GuideText Heading = new GuideText();
            public GuideText Body = new GuideText();
        }

        public sealed class GuidePage
        {
            public string Id = string.Empty;
            public string RequiredPlugin = string.Empty;
            public string OxideGroup = string.Empty;
            public bool Visible = true;
            public GuideText Title = new GuideText();
            public GuideText Summary = new GuideText();
            public List<GuideBlock> Blocks = new List<GuideBlock>();
        }

        public sealed class GuideSection
        {
            public string Id = string.Empty;
            public string OxideGroup = string.Empty;
            public bool Visible = true;
            public GuideText Title = new GuideText();
            public List<GuidePage> Pages = new List<GuidePage>();
        }

        public sealed class GuideConfig
        {
            public bool ShowInfoOnPlayerInit;
            public bool ShowInfoOnlyOncePerRuntime = true;
            public GuidePosition Position = new GuidePosition();
            public string BrandTitle = "CatServer";
            public GuideText BrandSubtitle = new GuideText
            {
                Zh = "小猫咪 PVE · 访客手册",
                En = "PvE Facility · Handbook"
            };
            public GuideText SidebarFooter = new GuideText
            {
                Zh = "无 EAC · Linux / Proton 通道\nQQ 群 957294766",
                En = "EAC-Free · Linux / Proton Ready\nQQ Group 957294766"
            };
            public GuideText BottomHint = new GuideText
            {
                Zh = "/menu 园区终端    ·    /info 访客手册",
                En = "/menu Terminal    ·    /info Handbook"
            };
            public GuideText WelcomeMessage = new GuideText
            {
                Zh = "<color=#F5C97A>欢迎访客 {name} 进入小猫咪 PVE 园区</color>\n<color=#F5C97A>/info</color> 查阅访客手册 · <color=#F5C97A>/menu</color> 打开园区终端 · <color=#F5C97A>/kit</color> 领入门物资",
                En = "<color=#F5C97A>Welcome, {name}, to CatServer PvE Facility</color>\n<color=#F5C97A>/info</color> handbook · <color=#F5C97A>/menu</color> terminal · <color=#F5C97A>/kit</color> starter supplies"
            };
            public List<GuideSection> GuideSections = new List<GuideSection>();
        }

        private sealed class PlayerGuideState
        {
            public bool Chinese;
            public bool LanguageSet;
            public bool WelcomeSent;
            public string SectionId = string.Empty;
            public string PageId = string.Empty;
            public string PanelName = string.Empty;
            public string Token = string.Empty;
            public float LastActionTime = -100f;
        }

        #endregion

        #region Lifecycle

        protected override void LoadDefaultConfig()
        {
            _config = new GuideConfig();
            Config.WriteObject(_config, true);
        }

        private void Init()
        {
            LoadGuideConfig();
        }

        private void OnServerInitialized()
        {
            if (_config == null)
            {
                LoadGuideConfig();
            }
        }

        private void Unload()
        {
            foreach (var pair in _states)
            {
                if (string.IsNullOrEmpty(pair.Value.PanelName))
                {
                    continue;
                }

                var player = BasePlayer.FindByID(pair.Key);
                if (player != null && player.IsConnected)
                {
                    CuiHelper.DestroyUi(player, pair.Value.PanelName);
                }
            }

            _states.Clear();
            _shownOnLogin.Clear();
        }

        private void LoadGuideConfig()
        {
            try
            {
                var raw = Config.ReadObject<Dictionary<string, object>>();
                if (raw != null && raw.TryGetValue("settings", out var nested) && nested != null)
                {
                    _config = JsonConvert.DeserializeObject<GuideConfig>(JsonConvert.SerializeObject(nested));
                }
                else
                {
                    _config = Config.ReadObject<GuideConfig>();
                }
            }
            catch (Exception ex)
            {
                PrintError($"Failed to load ServerInfo config: {ex.Message}");
                _config = new GuideConfig();
                return;
            }

            if (_config == null)
            {
                _config = new GuideConfig();
            }

            _config.Position ??= new GuidePosition();
            _config.BrandSubtitle ??= new GuideText();
            _config.SidebarFooter ??= new GuideText();
            _config.BottomHint ??= new GuideText();
            _config.WelcomeMessage ??= new GuideText();
            _config.GuideSections ??= new List<GuideSection>();

            var validationError = ValidateGuide(_config.GuideSections);
            if (validationError != null)
            {
                PrintError($"ServerInfo guide config rejected: {validationError}");
                _config.GuideSections = new List<GuideSection>();
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || !player.IsConnected || _config == null)
            {
                return;
            }

            if (player.HasPlayerFlag(BasePlayer.PlayerFlags.ReceivingSnapshot))
            {
                timer.Once(2f, () => OnPlayerConnected(player));
                return;
            }

            var state = GetOrCreateState(player);
            if (state.WelcomeSent)
            {
                return;
            }

            state.WelcomeSent = true;
            var chinese = IsChineseClient(player);
            var welcome = _config.WelcomeMessage?.Get(chinese);
            if (!string.IsNullOrWhiteSpace(welcome))
            {
                SendReply(player, welcome.Replace("{name}", player.displayName));
            }

            if (!_config.ShowInfoOnPlayerInit)
            {
                return;
            }

            var uid = player.userID.Get();
            if (_config.ShowInfoOnlyOncePerRuntime && _shownOnLogin.Contains(uid))
            {
                return;
            }

            OpenGuide(player);
            if (_config.ShowInfoOnlyOncePerRuntime)
            {
                _shownOnLogin.Add(uid);
            }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null)
            {
                return;
            }

            var uid = player.userID.Get();
            if (_states.TryGetValue(uid, out var state))
            {
                CloseGuide(player, state);
                _states.Remove(uid);
            }

            _shownOnLogin.Remove(uid);
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player == null)
            {
                return;
            }

            if (_states.TryGetValue(player.userID.Get(), out var state) && !string.IsNullOrEmpty(state.PanelName))
            {
                CloseGuide(player, state);
            }
        }

        private void OnPluginLoaded(Oxide.Core.Plugins.Plugin plugin) => RefreshOpenGuides();
        private void OnPluginUnloaded(Oxide.Core.Plugins.Plugin plugin) => RefreshOpenGuides();

        #endregion

        #region Commands

        [ChatCommand("info")]
        private void CmdInfoChat(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected)
            {
                return;
            }

            OpenGuide(player);
        }

        [ConsoleCommand("info")]
        private void CmdInfoConsole(ConsoleSystem.Arg arg)
        {
            var player = arg?.Player();
            if (player == null || !player.IsConnected)
            {
                return;
            }

            if (_states.TryGetValue(player.userID.Get(), out var state) && !string.IsNullOrEmpty(state.PanelName))
            {
                return;
            }

            OpenGuide(player);
        }

        [ConsoleCommand("serverinfo.guide")]
        private void CmdGuideAction(ConsoleSystem.Arg arg)
        {
            var player = arg?.Player();
            if (player == null || !player.IsConnected || player.IsNpc || !GuideEnabled)
            {
                return;
            }

            if (!_states.TryGetValue(player.userID.Get(), out var state) || string.IsNullOrEmpty(state.PanelName))
            {
                return;
            }

            if (player.IsDead())
            {
                CloseGuide(player, state);
                return;
            }

            var args = arg.Args?.Select(a => a.ToString()).ToArray();
            if (args == null || args.Length < 2 || string.IsNullOrEmpty(state.Token) || args[0] != state.Token)
            {
                return;
            }

            var action = args[1];
            if (action == "close" && args.Length == 2)
            {
                CloseGuide(player, state);
                return;
            }

            if (UnityEngine.Time.realtimeSinceStartup - state.LastActionTime < 0.12f)
            {
                return;
            }

            if (args.Length != 3)
            {
                return;
            }

            var sections = VisibleSections(player);
            var currentSection = sections.FirstOrDefault(s => s.Id == state.SectionId) ?? sections.FirstOrDefault();
            var pages = currentSection != null ? VisiblePages(player, currentSection) : new List<GuidePage>();

            switch (action)
            {
                case "language":
                    if (args[2] != "zh" && args[2] != "en")
                    {
                        return;
                    }
                    state.Chinese = args[2] == "zh";
                    state.LanguageSet = true;
                    break;

                case "section":
                    if (!sections.Any(s => s.Id == args[2]))
                    {
                        return;
                    }
                    state.SectionId = args[2];
                    state.PageId = string.Empty;
                    break;

                case "page":
                    if (!pages.Any(p => p.Id == args[2]))
                    {
                        return;
                    }
                    state.PageId = args[2];
                    break;

                default:
                    return;
            }

            state.LastActionTime = UnityEngine.Time.realtimeSinceStartup;
            DrawGuide(player, state);
        }

        [ConsoleCommand("serverinfo.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2)
            {
                return;
            }

            var sections = _config?.GuideSections?.Count ?? 0;
            var pages = _config?.GuideSections?.Sum(s => s?.Pages?.Count ?? 0) ?? 0;
            var openCount = _states.Values.Count(s => !string.IsNullOrEmpty(s.PanelName));
            arg.ReplyWith($"ServerInfo 1.0.0 enabled={GuideEnabled} sections={sections} pages={pages} open={openCount}");
        }

        #endregion

        #region Guide UI

        private bool GuideEnabled => _config?.GuideSections != null && _config.GuideSections.Count > 0;

        private PlayerGuideState GetOrCreateState(BasePlayer player)
        {
            var uid = player.userID.Get();
            if (!_states.TryGetValue(uid, out var state))
            {
                state = new PlayerGuideState();
                _states[uid] = state;
            }

            return state;
        }

        private bool IsChineseClient(BasePlayer player)
        {
            var language = lang.GetLanguage(player.UserIDString);
            return !string.IsNullOrEmpty(language) && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        private void OpenGuide(BasePlayer player)
        {
            if (!GuideEnabled || player == null || !player.IsConnected)
            {
                return;
            }

            var state = GetOrCreateState(player);
            if (!state.LanguageSet)
            {
                state.Chinese = IsChineseClient(player);
                state.LanguageSet = true;
            }

            DrawGuide(player, state);
        }

        private void CloseGuide(BasePlayer player, PlayerGuideState state)
        {
            if (!string.IsNullOrEmpty(state.PanelName))
            {
                CuiHelper.DestroyUi(player, state.PanelName);
            }

            state.PanelName = string.Empty;
            state.Token = string.Empty;
        }

        private void RefreshOpenGuides()
        {
            if (!GuideEnabled || _states.Count == 0)
            {
                return;
            }

            var hasOpen = false;
            foreach (var state in _states.Values)
            {
                if (!string.IsNullOrEmpty(state.PanelName))
                {
                    hasOpen = true;
                    break;
                }
            }

            if (!hasOpen)
            {
                return;
            }

            NextTick(() =>
            {
                foreach (var player in BasePlayer.activePlayerList)
                {
                    if (_states.TryGetValue(player.userID.Get(), out var state) && !string.IsNullOrEmpty(state.PanelName))
                    {
                        DrawGuide(player, state);
                    }
                }
            });
        }

        private void DrawGuide(BasePlayer player, PlayerGuideState state)
        {
            if (!player.IsConnected || player.IsDead())
            {
                CloseGuide(player, state);
                return;
            }

            var sections = VisibleSections(player);
            if (sections.Count == 0)
            {
                CloseGuide(player, state);
                return;
            }

            var section = sections.FirstOrDefault(s => s.Id == state.SectionId) ?? sections[0];
            var pages = VisiblePages(player, section);
            if (pages.Count == 0)
            {
                CloseGuide(player, state);
                return;
            }

            var page = pages.FirstOrDefault(p => p.Id == state.PageId) ?? pages[0];
            state.SectionId = section.Id;
            state.PageId = page.Id;

            CloseGuide(player, state);
            state.Token = Guid.NewGuid().ToString("N");
            state.PanelName = "CatServer.Guide." + player.UserIDString;

            var zh = state.Chinese;
            var ui = new CuiElementContainer();
            var root = state.PanelName;

            ui.Add(new CuiPanel
            {
                Image = { Color = "0.035 0.045 0.055 0.98" },
                CursorEnabled = true,
                RectTransform =
                {
                    AnchorMin = _config.Position.AnchorMin(),
                    AnchorMax = _config.Position.AnchorMax()
                }
            }, "Overlay", root);

            // Left sidebar
            AddPanel(ui, root, "0.055 0.07 0.085 1", 0f, 0f, 0.215f, 1f);
            AddPanel(ui, root, "0.13 0.16 0.19 1", 0.215f, 0.025f, 0.216f, 0.975f);
            AddLabel(ui, root, _config.BrandTitle ?? "CatServer", 25, 0.025f, 0.90f, 0.205f, 0.963f, "0.96 0.79 0.48 1");
            AddLabel(ui, root, _config.BrandSubtitle.Get(zh), 13, 0.025f, 0.854f, 0.205f, 0.905f, "0.62 0.67 0.72 1");

            for (var i = 0; i < sections.Count; i++)
            {
                var top = 0.80f - i * 0.085f;
                var active = sections[i].Id == section.Id;
                AddButton(ui, root, sections[i].Title.Get(zh), "section " + sections[i].Id, state,
                    0.025f, top - 0.064f, 0.19f, top, active, 15);
            }

            var footer = _config.SidebarFooter.Get(zh);
            if (!string.IsNullOrEmpty(footer))
            {
                AddLabel(ui, root, footer, 12, 0.025f, 0.035f, 0.205f, 0.145f, "0.55 0.61 0.67 1");
            }

            // Header bar
            AddLabel(ui, root, section.Title.Get(zh), 13, 0.245f, 0.918f, 0.60f, 0.965f, "0.62 0.67 0.72 1");
            AddButton(ui, root, "中文", "language zh", state, 0.755f, 0.923f, 0.83f, 0.975f, zh, 13);
            AddButton(ui, root, "EN", "language en", state, 0.835f, 0.923f, 0.905f, 0.975f, !zh, 13);
            AddButton(ui, root, "×", "close", state, 0.924f, 0.923f, 0.972f, 0.975f, false, 18);

            // Page title and summary
            AddLabel(ui, root, page.Title.Get(zh), 24, 0.245f, 0.840f, 0.97f, 0.910f, "0.96 0.97 0.98 1");
            AddLabel(ui, root, page.Summary.Get(zh), 14, 0.245f, 0.786f, 0.97f, 0.840f, "0.70 0.75 0.80 1");

            // Sub-page buttons
            var subRows = pages.Count <= 1 ? 0 : (pages.Count <= 4 ? 1 : 2);
            if (pages.Count > 1)
            {
                for (var i = 0; i < pages.Count; i++)
                {
                    var col = i % 4;
                    var row = i / 4;
                    var x = 0.245f + col * 0.183f;
                    var top = 0.773f - row * 0.060f;
                    AddButton(ui, root, pages[i].Title.Get(zh), "page " + pages[i].Id, state,
                        x, top - 0.048f, x + 0.172f, top, page.Id == pages[i].Id, 13);
                }
            }

            // Content cards (2x2 grid, adapts height cleanly to 0/1/2 sub-page rows)
            float cardHeight;
            float rowStep;
            float topRowY;
            if (subRows == 0)
            {
                cardHeight = 0.315f;
                rowStep = 0.345f;
                topRowY = 0.435f;
            }
            else if (subRows == 1)
            {
                cardHeight = 0.285f;
                rowStep = 0.312f;
                topRowY = 0.405f;
            }
            else
            {
                cardHeight = 0.258f;
                rowStep = 0.284f;
                topRowY = 0.375f;
            }

            for (var i = 0; i < page.Blocks.Count; i++)
            {
                var col = i % 2;
                var row = i / 2;
                var x = 0.245f + col * 0.367f;
                var y = topRowY - row * rowStep;
                var card = AddPanel(ui, root, "0.075 0.09 0.11 1", x, y, x + 0.352f, y + cardHeight);
                AddPanel(ui, card, "0.60 0.40 0.22 1", 0f, 0.14f, 0.006f, 0.86f);
                AddLabel(ui, card, page.Blocks[i].Heading.Get(zh), 16, 0.055f, 0.75f, 0.945f, 0.93f, "0.96 0.79 0.48 1");
                AddLabel(ui, card, page.Blocks[i].Body.Get(zh), 13, 0.055f, 0.06f, 0.945f, 0.72f, "0.84 0.88 0.91 1");
            }

            var bottomHint = _config.BottomHint.Get(zh);
            if (!string.IsNullOrEmpty(bottomHint))
            {
                AddLabel(ui, root, bottomHint, 12, 0.245f, 0.025f, 0.975f, 0.070f, "0.50 0.56 0.62 1");
            }

            CuiHelper.AddUi(player, ui);
        }

        private bool MatchesGroup(BasePlayer player, string group)
        {
            if (string.IsNullOrEmpty(group))
            {
                return true;
            }

            return group.Split(',').Any(g => Perm.UserHasGroup(player.UserIDString, g.Trim()));
        }

        private bool IsPageVisible(BasePlayer player, GuidePage page)
        {
            if (page == null || !page.Visible || !MatchesGroup(player, page.OxideGroup))
            {
                return false;
            }

            return string.IsNullOrEmpty(page.RequiredPlugin) || plugins.Find(page.RequiredPlugin)?.IsLoaded == true;
        }

        private List<GuideSection> VisibleSections(BasePlayer player)
        {
            return _config.GuideSections
                .Where(s => s != null && s.Visible && MatchesGroup(player, s.OxideGroup) &&
                            s.Pages != null && s.Pages.Any(p => IsPageVisible(player, p)))
                .ToList();
        }

        private List<GuidePage> VisiblePages(BasePlayer player, GuideSection section)
        {
            return section.Pages.Where(p => IsPageVisible(player, p)).ToList();
        }

        #endregion

        #region Validation & CUI Helpers

        private static string ValidateGuide(List<GuideSection> sections)
        {
            if (sections == null || sections.Count == 0)
            {
                return null;
            }

            if (sections.Count > 7)
            {
                return "at most 7 sections fit this layout";
            }

            var sectionIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in sections)
            {
                if (section == null || !ValidId(section.Id) || !sectionIds.Add(section.Id) || !ValidText(section.Title, 40))
                {
                    return $"invalid section '{section?.Id}'";
                }

                if (section.Pages == null || section.Pages.Count < 1 || section.Pages.Count > 8)
                {
                    return $"section '{section.Id}' needs 1 to 8 pages";
                }

                var pageIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var page in section.Pages)
                {
                    if (page == null || !ValidId(page.Id) || !pageIds.Add(page.Id) ||
                        !ValidText(page.Title, 44) || !ValidText(page.Summary, 160))
                    {
                        return $"invalid page '{section.Id}/{page?.Id}'";
                    }

                    if (page.Blocks == null || page.Blocks.Count < 1 || page.Blocks.Count > 4)
                    {
                        return $"page '{section.Id}/{page.Id}' needs 1 to 4 blocks";
                    }

                    for (var i = 0; i < page.Blocks.Count; i++)
                    {
                        var block = page.Blocks[i];
                        if (block == null || !ValidText(block.Heading, 48) || !ValidText(block.Body, 360))
                        {
                            return $"invalid block #{i + 1} in '{section.Id}/{page.Id}'";
                        }
                    }
                }
            }

            return null;
        }

        private static bool ValidId(string value)
        {
            return !string.IsNullOrEmpty(value) && value.Length <= 32 &&
                   value.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-');
        }

        private static bool ValidText(GuideText text, int limit)
        {
            return text != null &&
                   !string.IsNullOrWhiteSpace(text.Zh) &&
                   !string.IsNullOrWhiteSpace(text.En) &&
                   text.Zh.Length <= limit &&
                   text.En.Length <= limit;
        }

        private static string Anchor(float x, float y) =>
            string.Format(CultureInfo.InvariantCulture, "{0:0.###} {1:0.###}", x, y);

        private static string AddPanel(CuiElementContainer ui, string parent, string color, float x1, float y1, float x2, float y2)
        {
            return ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = Anchor(x1, y1), AnchorMax = Anchor(x2, y2) }
            }, parent);
        }

        private static void AddLabel(CuiElementContainer ui, string parent, string text, int size,
            float x1, float y1, float x2, float y2, string color)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = TextAnchor.UpperLeft, Color = color },
                RectTransform = { AnchorMin = Anchor(x1, y1), AnchorMax = Anchor(x2, y2) }
            }, parent);
        }

        private static void AddButton(CuiElementContainer ui, string parent, string text, string action,
            PlayerGuideState state, float x1, float y1, float x2, float y2, bool active, int size)
        {
            ui.Add(new CuiButton
            {
                Button =
                {
                    Color = active ? "0.31 0.23 0.145 1" : "0.11 0.135 0.16 1",
                    Command = "serverinfo.guide " + state.Token + " " + action
                },
                Text =
                {
                    Text = text,
                    FontSize = size,
                    Align = TextAnchor.MiddleCenter,
                    Color = active ? "0.96 0.79 0.48 1" : "0.77 0.82 0.86 1"
                },
                RectTransform = { AnchorMin = Anchor(x1, y1), AnchorMax = Anchor(x2, y2) }
            }, parent);
        }

        #endregion
    }
}
