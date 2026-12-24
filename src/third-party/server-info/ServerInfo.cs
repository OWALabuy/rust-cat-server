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
    [Description("PVE player handbook in Chinese, English and Russian (/info)")]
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
            public string Ru = string.Empty;

            public string Get(string langCode)
            {
                if (langCode == "zh" && !string.IsNullOrEmpty(Zh))
                {
                    return Zh;
                }

                if (langCode == "ru" && !string.IsNullOrWhiteSpace(Ru))
                {
                    return Ru;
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

        public sealed class GuideLink
        {
            public GuideText Label = new GuideText();
            public string TargetSection = string.Empty;
            public string TargetPage = string.Empty;
        }

        public sealed class GuideBlock
        {
            public GuideText Heading = new GuideText();
            public GuideText Body = new GuideText();
            public string TargetSection = string.Empty;
            public string TargetPage = string.Empty;
        }

        public sealed class GuidePage
        {
            public string Id = string.Empty;
            public string Layout = string.Empty;
            public string ParentPage = string.Empty;
            public string RequiredPlugin = string.Empty;
            public string OxideGroup = string.Empty;
            public bool Visible = true;
            public GuideText Title = new GuideText();
            public GuideText Summary = new GuideText();
            public GuideText QuickBar = new GuideText();
            public List<GuideBlock> Blocks = new List<GuideBlock>();
            public List<GuideLink> Links = new List<GuideLink>();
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
                Zh = "小猫咪 PVE 园区手册",
                En = "CatServer PVE Handbook",
                Ru = "Справочник CatServer PvE"
            };
            public GuideText SidebarFooter = new GuideText
            {
                Zh = "支持 Linux / Proton\nQQ 群 957294766",
                En = "Linux / Proton Ready\nQQ Group 957294766",
                Ru = "Linux / Proton без EAC\nГруппа QQ 957294766"
            };
            public GuideText BottomHint = new GuideText
            {
                Zh = "/menu 打开总菜单   |   /info 打开手册",
                En = "/menu Main Terminal   |   /info Handbook   |   Language toggle: top-right",
                Ru = "/menu Терминал   |   /info Справочник"
            };
            public GuideText WelcomeMessage = new GuideText
            {
                Zh = "<color=#7EC8E3>[真理部]</color> 欢迎 {name} 来到小猫咪 PVE，大猫正在看着你。\n<color=#F5C97A>/info</color> 查看手册  |  <color=#F5C97A>/menu</color> 总菜单  |  <color=#F5C97A>/kit</color> 领新手包",
                En = "<color=#7EC8E3>[Ministry of Truth]</color> Welcome to CatServer PVE, {name}. Big Cat is watching you.\n<color=#F5C97A>/info</color> Handbook  |  <color=#F5C97A>/menu</color> Terminal  |  <color=#F5C97A>/kit</color> Starter Kits",
                Ru = "<color=#7EC8E3>[Министерство правды]</color> С возвращением, {name}. Большой Кот следит за тобой.\n<color=#F5C97A>/info</color> Справочник  |  <color=#F5C97A>/menu</color> Терминал  |  <color=#F5C97A>/kit</color> Наборы"
            };
            public List<GuideSection> GuideSections = new List<GuideSection>();
        }

        private sealed class PlayerGuideState
        {
            public string ManualLanguage;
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
            var clientLang = DetectClientLanguage(player);
            var welcome = _config.WelcomeMessage?.Get(clientLang);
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

            if (args.Length < 3 || args.Length > 4)
            {
                return;
            }

            var sections = VisibleSections(player);
            var currentSection = sections.FirstOrDefault(s => s.Id == state.SectionId) ?? sections.FirstOrDefault();
            var pages = currentSection != null ? VisiblePages(player, currentSection) : new List<GuidePage>();

            switch (action)
            {
                case "language":
                    if (args.Length != 3 || (args[2] != "zh" && args[2] != "en" && args[2] != "ru"))
                    {
                        return;
                    }
                    state.ManualLanguage = args[2];
                    break;

                case "section":
                    if (args.Length != 3 || !sections.Any(s => s.Id == args[2]))
                    {
                        return;
                    }
                    state.SectionId = args[2];
                    state.PageId = string.Empty;
                    break;

                case "page":
                    if (args.Length != 3 || !pages.Any(p => p.Id == args[2]))
                    {
                        return;
                    }
                    state.PageId = args[2];
                    break;

                case "goto":
                {
                    var targetSectionId = args[2];
                    var targetSection = sections.FirstOrDefault(s => s.Id == targetSectionId);
                    if (targetSection == null)
                    {
                        return;
                    }
                    var targetPages = VisiblePages(player, targetSection);
                    if (targetPages.Count == 0)
                    {
                        return;
                    }
                    state.SectionId = targetSection.Id;
                    if (args.Length == 4 && targetPages.Any(p => p.Id == args[3]))
                    {
                        state.PageId = args[3];
                    }
                    else
                    {
                        state.PageId = targetPages[0].Id;
                    }
                    break;
                }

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

        private string DetectClientLanguage(BasePlayer player)
        {
            var language = lang.GetLanguage(player.UserIDString);
            if (!string.IsNullOrEmpty(language))
            {
                if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh";
                if (language.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            }
            return "en";
        }

        private void OpenGuide(BasePlayer player)
        {
            if (!GuideEnabled || player == null || !player.IsConnected)
            {
                return;
            }

            DrawGuide(player, GetOrCreateState(player));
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

            var lc = state.ManualLanguage ?? DetectClientLanguage(player);
            var ui = new CuiElementContainer();
            var root = state.PanelName;

            // Full-screen frosted blur backdrop (click outside to close)
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.06 0.06 0.055 0.72", Material = "assets/content/ui/uibackgroundblur-ingamemenu.mat" },
                CursorEnabled = true,
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, "Overlay", root);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "serverinfo.guide " + state.Token + " close" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, root);

            // Centered 1000x620 Native Rust Window
            var win = root + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.115 0.115 0.108 0.96", Material = "assets/content/ui/uibackgroundblur.mat" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-500 -310", OffsetMax = "500 310" }
            }, root, win);

            // Top 2px Rust-amber hairline
            AddPanel(ui, win, "0.80 0.60 0.26 1", 0f, 0.996f, 1f, 1f);

            // Left sidebar (Native Rust recessed charcoal)
            AddPanel(ui, win, "0.082 0.082 0.077 0.98", 0f, 0f, 0.215f, 0.996f);
            AddPanel(ui, win, "0.28 0.28 0.26 0.45", 0.215f, 0f, 0.2165f, 0.996f);
            AddLabel(ui, win, _config.BrandTitle ?? "CatServer", 23, 0.022f, 0.90f, 0.205f, 0.963f, "0.95 0.84 0.56 1");
            AddLabel(ui, win, _config.BrandSubtitle.Get(lc), 12, 0.022f, 0.848f, 0.205f, 0.902f, "0.58 0.58 0.55 1");
            AddPanel(ui, win, "0.28 0.28 0.26 0.45", 0.022f, 0.842f, 0.193f, 0.844f);

            for (var i = 0; i < sections.Count; i++)
            {
                var top = 0.818f - i * 0.082f;
                var active = sections[i].Id == section.Id;
                AddButton(ui, win, sections[i].Title.Get(lc), "section " + sections[i].Id, state,
                    0.022f, top - 0.064f, 0.193f, top, active, 14);
                if (active)
                {
                    AddPanel(ui, win, "0.80 0.60 0.26 1", 0.022f, top - 0.064f, 0.026f, top);
                }
            }

            var footer = _config.SidebarFooter.Get(lc);
            if (!string.IsNullOrEmpty(footer))
            {
                AddPanel(ui, win, "0.28 0.28 0.26 0.45", 0.022f, 0.155f, 0.193f, 0.157f);
                AddLabel(ui, win, footer, 11, 0.022f, 0.030f, 0.205f, 0.142f, "0.58 0.58 0.55 1");
            }

            var isProgressive = pages.Count > 1 && string.Equals(pages[0].Layout, "index", StringComparison.OrdinalIgnoreCase);
            var backTargetPageId = !string.IsNullOrEmpty(page.ParentPage)
                ? page.ParentPage
                : (isProgressive && page.Id != pages[0].Id ? pages[0].Id : string.Empty);

            // Header bar (right content pane)
            AddPanel(ui, win, "0.085 0.085 0.080 0.95", 0.2165f, 0.910f, 1f, 0.996f);
            AddPanel(ui, win, "0.28 0.28 0.26 0.45", 0.2165f, 0.908f, 1f, 0.910f);
            if (!string.IsNullOrEmpty(backTargetPageId) && pages.Any(p => p.Id == backTargetPageId))
            {
                var backLabel = lc == "zh" ? "← 返回目录" : (lc == "ru" ? "← Назад" : "← Back");
                AddButton(ui, win, backLabel, "page " + backTargetPageId, state, 0.242f, 0.928f, 0.372f, 0.976f, false, 12);
                AddLabel(ui, win, section.Title.Get(lc), 13, 0.390f, 0.928f, 0.700f, 0.972f, "0.58 0.58 0.55 1");
            }
            else
            {
                AddLabel(ui, win, section.Title.Get(lc), 13, 0.242f, 0.928f, 0.66f, 0.972f, "0.58 0.58 0.55 1");
            }
            AddButton(ui, win, "中文", "language zh", state, 0.720f, 0.928f, 0.778f, 0.976f, lc == "zh", 12);
            AddButton(ui, win, "EN", "language en", state, 0.783f, 0.928f, 0.836f, 0.976f, lc == "en", 12);
            AddButton(ui, win, "RU", "language ru", state, 0.841f, 0.928f, 0.894f, 0.976f, lc == "ru", 12);
            AddCloseButton(ui, win, state, 0.935f, 0.928f, 0.975f, 0.976f);

            // Page title and summary
            AddLabel(ui, win, page.Title.Get(lc), 22, 0.242f, 0.836f, 0.975f, 0.898f, "0.95 0.94 0.90 1");
            AddLabel(ui, win, page.Summary.Get(lc), 13, 0.242f, 0.785f, 0.975f, 0.836f, "0.68 0.67 0.64 1");

            var layout = (page.Layout ?? string.Empty).Trim().ToLowerInvariant();
            if (layout == "index")
            {
                DrawIndexBlocks(ui, win, section, page, state, lc);
            }
            else if (layout == "detail")
            {
                DrawDetailBlocks(ui, win, section, pages, page, state, lc, !isProgressive && pages.Count > 1);
            }
            else
            {
                DrawGridBlocks(ui, win, pages, page, state, lc, !isProgressive && pages.Count > 1);
            }

            // Bottom hint strip
            AddPanel(ui, win, "0.085 0.085 0.080 0.95", 0.2165f, 0f, 1f, 0.058f);
            AddPanel(ui, win, "0.28 0.28 0.26 0.45", 0.2165f, 0.058f, 1f, 0.060f);
            var bottomHint = _config.BottomHint.Get(lc);
            if (!string.IsNullOrEmpty(bottomHint))
            {
                AddLabel(ui, win, bottomHint, 11, 0.242f, 0.008f, 0.975f, 0.048f, "0.58 0.58 0.55 1");
            }

            CuiHelper.AddUi(player, ui);
        }

        private void DrawIndexBlocks(CuiElementContainer ui, string win, GuideSection section, GuidePage page,
            PlayerGuideState state, string lc)
        {
            var count = page.Blocks.Count;
            if (count == 0)
            {
                return;
            }

            const float topY = 0.768f;
            const float bottomY = 0.084f;
            const float gap = 0.016f;
            var avail = topY - bottomY - (count - 1) * gap;
            var rowH = Math.Min(0.132f, avail / count);
            var openLabel = lc == "zh" ? "查看 >" : (lc == "ru" ? "Открыть >" : "Open >");
            var bodySize = lc == "ru" ? 12 : 13;

            for (var i = 0; i < count; i++)
            {
                var block = page.Blocks[i];
                var yMax = topY - i * (rowH + gap);
                var yMin = yMax - rowH;
                var card = AddPanel(ui, win, "0.155 0.155 0.145 0.94", 0.242f, yMin, 0.975f, yMax);
                AddPanel(ui, card, "0.80 0.60 0.26 1", 0f, 0f, 0.006f, 1f);

                var hasTarget = !string.IsNullOrEmpty(block.TargetPage) || !string.IsNullOrEmpty(block.TargetSection);
                var textRight = hasTarget ? 0.825f : 0.970f;
                AddLabel(ui, card, block.Heading.Get(lc), 15, 0.028f, 0.50f, textRight, 0.90f, "0.95 0.84 0.56 1");
                AddLabel(ui, card, block.Body.Get(lc), bodySize, 0.028f, 0.08f, textRight, 0.49f, "0.84 0.83 0.80 1");

                if (hasTarget)
                {
                    var targetSec = string.IsNullOrEmpty(block.TargetSection) ? section.Id : block.TargetSection;
                    var action = string.IsNullOrEmpty(block.TargetPage)
                        ? "goto " + targetSec
                        : "goto " + targetSec + " " + block.TargetPage;
                    AddButton(ui, card, openLabel, action, state, 0.845f, 0.24f, 0.975f, 0.76f, false, 12);
                    ui.Add(new CuiButton
                    {
                        Button = { Color = "0 0 0 0", Command = "serverinfo.guide " + state.Token + " " + action },
                        RectTransform = { AnchorMin = "0 0", AnchorMax = "0.845 1" },
                        Text = { Text = string.Empty }
                    }, card);
                }
            }
        }

        private void DrawDetailBlocks(CuiElementContainer ui, string win, GuideSection section, List<GuidePage> pages,
            GuidePage page, PlayerGuideState state, string lc, bool showTabs)
        {
            var topY = 0.772f;
            if (showTabs)
            {
                var tabCount = Math.Min(pages.Count, 4);
                var tabWidth = (0.733f - (tabCount - 1) * 0.012f) / tabCount;
                for (var i = 0; i < tabCount; i++)
                {
                    var x = 0.242f + i * (tabWidth + 0.012f);
                    var active = page.Id == pages[i].Id;
                    AddButton(ui, win, pages[i].Title.Get(lc), "page " + pages[i].Id, state,
                        x, topY - 0.048f, x + tabWidth, topY, active, 12);
                    if (active)
                    {
                        AddPanel(ui, win, "0.80 0.60 0.26 1", x, topY - 0.048f, x + tabWidth, topY - 0.044f);
                    }
                }
                topY -= 0.066f;
            }

            var quickText = page.QuickBar?.Get(lc);
            if (!string.IsNullOrWhiteSpace(quickText))
            {
                var barH = 0.064f;
                var bar = AddPanel(ui, win, "0.22 0.18 0.11 0.94", 0.242f, topY - barH, 0.975f, topY);
                AddPanel(ui, bar, "0.80 0.60 0.26 1", 0f, 0f, 0.006f, 1f);
                AddLabelMiddle(ui, bar, quickText, lc == "ru" ? 12 : 13, 0.025f, 0.05f, 0.975f, 0.95f, "0.96 0.88 0.68 1");
                topY -= barH + 0.018f;
            }

            var hasLinks = page.Links != null && page.Links.Count > 0;
            var bottomY = hasLinks ? 0.156f : 0.084f;

            var count = page.Blocks.Count;
            if (count > 0)
            {
                const float gap = 0.018f;
                var avail = topY - bottomY - (count - 1) * gap;
                var cardH = Math.Min(0.215f, avail / count);
                var bodySize = lc == "ru" ? 12 : 13;

                for (var i = 0; i < count; i++)
                {
                    var yMax = topY - i * (cardH + gap);
                    var yMin = yMax - cardH;
                    var card = AddPanel(ui, win, "0.155 0.155 0.145 0.94", 0.242f, yMin, 0.975f, yMax);
                    AddPanel(ui, card, "0.80 0.60 0.26 1", 0f, 0f, 0.006f, 1f);
                    AddLabel(ui, card, page.Blocks[i].Heading.Get(lc), 15, 0.028f, 0.68f, 0.972f, 0.93f, "0.95 0.84 0.56 1");
                    AddLabel(ui, card, page.Blocks[i].Body.Get(lc), bodySize, 0.028f, 0.08f, 0.972f, 0.65f, "0.84 0.83 0.80 1");
                }
            }

            if (hasLinks)
            {
                var linkCount = Math.Min(page.Links.Count, 4);
                const float linkGap = 0.014f;
                var linkW = (0.733f - (linkCount - 1) * linkGap) / linkCount;
                for (var i = 0; i < linkCount; i++)
                {
                    var link = page.Links[i];
                    var targetSec = string.IsNullOrEmpty(link.TargetSection) ? section.Id : link.TargetSection;
                    var action = string.IsNullOrEmpty(link.TargetPage)
                        ? "goto " + targetSec
                        : "goto " + targetSec + " " + link.TargetPage;
                    var x = 0.242f + i * (linkW + linkGap);
                    AddButton(ui, win, link.Label.Get(lc), action, state, x, 0.084f, x + linkW, 0.140f, false, 13);
                }
            }
        }

        private void DrawGridBlocks(CuiElementContainer ui, string win, List<GuidePage> pages, GuidePage page,
            PlayerGuideState state, string lc, bool showTabs)
        {
            var subRows = !showTabs ? 0 : (pages.Count <= 4 ? 1 : 2);
            if (showTabs)
            {
                for (var i = 0; i < pages.Count; i++)
                {
                    var col = i % 4;
                    var row = i / 4;
                    var x = 0.242f + col * 0.184f;
                    var top = 0.772f - row * 0.058f;
                    var active = page.Id == pages[i].Id;
                    AddButton(ui, win, pages[i].Title.Get(lc), "page " + pages[i].Id, state,
                        x, top - 0.046f, x + 0.174f, top, active, 12);
                    if (active)
                    {
                        AddPanel(ui, win, "0.80 0.60 0.26 1", x, top - 0.046f, x + 0.174f, top - 0.042f);
                    }
                }
            }

            float cardHeight;
            float rowStep;
            float topRowY;
            if (subRows == 0)
            {
                cardHeight = 0.315f;
                rowStep = 0.342f;
                topRowY = 0.435f;
            }
            else if (subRows == 1)
            {
                cardHeight = 0.285f;
                rowStep = 0.310f;
                topRowY = 0.405f;
            }
            else
            {
                cardHeight = 0.256f;
                rowStep = 0.280f;
                topRowY = 0.376f;
            }

            var bodySize = lc == "ru" ? 12 : 13;
            for (var i = 0; i < page.Blocks.Count; i++)
            {
                var col = i % 2;
                var row = i / 2;
                var x = 0.242f + col * 0.369f;
                var y = topRowY - row * rowStep;
                var card = AddPanel(ui, win, "0.155 0.155 0.145 0.94", x, y, x + 0.355f, y + cardHeight);
                AddPanel(ui, card, "0.80 0.60 0.26 1", 0f, 0f, 0.009f, 1f);
                AddLabel(ui, card, page.Blocks[i].Heading.Get(lc), 15, 0.052f, 0.75f, 0.948f, 0.93f, "0.95 0.84 0.56 1");
                AddLabel(ui, card, page.Blocks[i].Body.Get(lc), bodySize, 0.052f, 0.06f, 0.948f, 0.72f, "0.84 0.83 0.80 1");
            }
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

                if (section.Pages == null || section.Pages.Count < 1 || section.Pages.Count > 12)
                {
                    return $"section '{section.Id}' needs 1 to 12 pages";
                }

                var pageIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var page in section.Pages)
                {
                    if (page == null || !ValidId(page.Id) || !pageIds.Add(page.Id) ||
                        !ValidText(page.Title, 48) || !ValidText(page.Summary, 180))
                    {
                        return $"invalid page '{section.Id}/{page?.Id}'";
                    }

                    var isIndex = string.Equals(page.Layout, "index", StringComparison.OrdinalIgnoreCase);
                    var maxBlocks = isIndex ? 6 : 4;
                    if (page.Blocks == null || page.Blocks.Count < 1 || page.Blocks.Count > maxBlocks)
                    {
                        return $"page '{section.Id}/{page.Id}' needs 1 to {maxBlocks} blocks";
                    }

                    if (page.QuickBar != null &&
                        (!string.IsNullOrWhiteSpace(page.QuickBar.Zh) || !string.IsNullOrWhiteSpace(page.QuickBar.En) || !string.IsNullOrWhiteSpace(page.QuickBar.Ru)) &&
                        !ValidText(page.QuickBar, 180))
                    {
                        return $"invalid quick bar in '{section.Id}/{page.Id}'";
                    }

                    for (var i = 0; i < page.Blocks.Count; i++)
                    {
                        var block = page.Blocks[i];
                        if (block == null || !ValidText(block.Heading, 56) || !ValidText(block.Body, 420))
                        {
                            return $"invalid block #{i + 1} in '{section.Id}/{page.Id}'";
                        }
                    }

                    if (page.Links != null)
                    {
                        if (page.Links.Count > 4)
                        {
                            return $"page '{section.Id}/{page.Id}' supports at most 4 links";
                        }

                        for (var i = 0; i < page.Links.Count; i++)
                        {
                            var link = page.Links[i];
                            if (link == null || !ValidText(link.Label, 36))
                            {
                                return $"invalid link #{i + 1} in '{section.Id}/{page.Id}'";
                            }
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
                   text.En.Length <= limit &&
                   (string.IsNullOrEmpty(text.Ru) || text.Ru.Length <= limit);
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

        private static void AddLabelMiddle(CuiElementContainer ui, string parent, string text, int size,
            float x1, float y1, float x2, float y2, string color)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleLeft, Color = color },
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
                    Color = active ? "0.34 0.27 0.14 0.96" : "0.18 0.18 0.17 0.92",
                    Command = "serverinfo.guide " + state.Token + " " + action
                },
                Text =
                {
                    Text = text,
                    FontSize = size,
                    Align = TextAnchor.MiddleCenter,
                    Color = active ? "0.95 0.84 0.56 1" : "0.84 0.83 0.80 1"
                },
                RectTransform = { AnchorMin = Anchor(x1, y1), AnchorMax = Anchor(x2, y2) }
            }, parent);
        }

        private static void AddCloseButton(CuiElementContainer ui, string parent, PlayerGuideState state,
            float x1, float y1, float x2, float y2)
        {
            ui.Add(new CuiButton
            {
                Button =
                {
                    Color = "0.33 0.15 0.13 0.94",
                    Command = "serverinfo.guide " + state.Token + " close"
                },
                Text =
                {
                    Text = "×",
                    FontSize = 17,
                    Align = TextAnchor.MiddleCenter,
                    Color = "0.98 0.84 0.80 1"
                },
                RectTransform = { AnchorMin = Anchor(x1, y1), AnchorMax = Anchor(x2, y2) }
            }, parent);
        }

        #endregion
    }
}
