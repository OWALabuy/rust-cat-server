using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("CatBulletin", "OWALabuy", "1.0.0")]
    [Description("Gruvbox After Dark facility bulletin, update news feed with versioned read-state, modular tri-lingual handbook, and welcome message (/info, /news, /guide)")]
    public class CatBulletin : RustPlugin
    {
        private const string PermAdmin = "catbulletin.admin";
        private const string DataSeenFile = "CatBulletin/player_seen";
        private const string UiRoot = "CatBulletin.Root";
        private const string UiMain = "CatBulletin.Main";
        private const string UiCmdPrefix = "catbulletin.ui";

        [PluginReference] private Plugin ServerItemIcons;

        // Gruvbox After Dark palette (matching owalabuy.tech)
        private const string ColOverlay = "0.078 0.082 0.086 0.86";  // #141516 86%
        private const string ColBg = "0.114 0.125 0.129 0.99";       // #1d2021
        private const string ColInk = "0.090 0.094 0.098 1.0";       // #171819
        private const string ColCard = "0.157 0.157 0.157 1.0";      // #282828
        private const string ColRaised = "0.196 0.188 0.184 1.0";    // #32302f
        private const string ColLine = "0.314 0.286 0.271 1.0";      // #504945
        private const string ColLineSoft = "0.235 0.220 0.212 1.0";  // #3c3836
        private const string ColFg = "0.922 0.859 0.698 1.0";        // #ebdbb2
        private const string ColFgSoft = "0.835 0.769 0.631 1.0";    // #d5c4a1
        private const string ColMuted = "0.659 0.600 0.518 1.0";     // #a89984
        private const string ColYellow = "0.980 0.741 0.184 1.0";    // #fabd2f
        private const string ColOrange = "0.996 0.502 0.098 1.0";    // #fe8019
        private const string ColRed = "0.984 0.286 0.204 1.0";       // #fb4934
        private const string ColRedDark = "0.800 0.141 0.114 1.0";   // #cc241d
        private const string ColGreen = "0.722 0.733 0.149 1.0";     // #b8bb26
        private const string ColAqua = "0.557 0.753 0.486 1.0";      // #8ec07c
        private const string ColClear = "0 0 0 0";

        private const string FontBold = "robotocondensed-bold.ttf";
        private const string FontRegular = "robotocondensed-regular.ttf";
        private const string FontMono = "droidsansmono.ttf";

        private PluginConfig _config;
        private SeenDatabase _seenDb;
        private bool _configLoadFailed;
        private bool _dataLoadFailed;
        private bool _dataDirty;
        private Timer _saveTimer;

        private readonly List<BulletinEntry> _newsEntries = new List<BulletinEntry>();
        private readonly List<GuideCategory> _categories = new List<GuideCategory>();
        private readonly Dictionary<string, GuideCategory> _categoryById = new Dictionary<string, GuideCategory>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, ViewState> _openViews = new Dictionary<ulong, ViewState>();
        private readonly Dictionary<ulong, float> _lastClickTime = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> _welcomedThisSession = new HashSet<ulong>();
        private readonly Dictionary<ulong, Timer> _loginPopupTimers = new Dictionary<ulong, Timer>();
        private readonly HashSet<string> _allowedCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        #region Config & Data Models

        [JsonConverter(typeof(LocTextConverter))]
        public sealed class LocText
        {
            public string Zh = string.Empty;
            public string En = string.Empty;
            public string Ru = string.Empty;

            public LocText() { }

            public LocText(string zh, string en, string ru)
            {
                Zh = zh ?? string.Empty;
                En = en ?? string.Empty;
                Ru = ru ?? string.Empty;
            }

            public string Get(string langCode)
            {
                if (langCode == "zh" && !string.IsNullOrEmpty(Zh)) return Zh;
                if (langCode == "ru" && !string.IsNullOrEmpty(Ru)) return Ru;
                if (!string.IsNullOrEmpty(En)) return En;
                return !string.IsNullOrEmpty(Zh) ? Zh : (Ru ?? string.Empty);
            }

            public bool IsEmpty() => string.IsNullOrWhiteSpace(Zh) && string.IsNullOrWhiteSpace(En) && string.IsNullOrWhiteSpace(Ru);
        }

        private sealed class LocTextConverter : JsonConverter
        {
            public override bool CanConvert(Type objectType) => objectType == typeof(LocText);

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null) return new LocText();
                if (reader.TokenType == JsonToken.String)
                {
                    string s = Convert.ToString(reader.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                    return new LocText(s, s, s);
                }
                if (reader.TokenType == JsonToken.StartObject)
                {
                    var obj = Newtonsoft.Json.Linq.JObject.Load(reader);
                    return new LocText(
                        (string)obj["Zh"] ?? (string)obj["zh"] ?? string.Empty,
                        (string)obj["En"] ?? (string)obj["en"] ?? string.Empty,
                        (string)obj["Ru"] ?? (string)obj["ru"] ?? string.Empty
                    );
                }
                return new LocText();
            }

            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                var lt = value as LocText ?? new LocText();
                writer.WriteStartObject();
                writer.WritePropertyName("Zh"); writer.WriteValue(lt.Zh ?? string.Empty);
                writer.WritePropertyName("En"); writer.WriteValue(lt.En ?? string.Empty);
                writer.WritePropertyName("Ru"); writer.WriteValue(lt.Ru ?? string.Empty);
                writer.WriteEndObject();
            }
        }

        public sealed class ActionButtonDef
        {
            public LocText Label = new LocText();
            public string Command = string.Empty;
            public string TargetSection = string.Empty;
            public string TargetItemId = string.Empty;
            public string Style = "ghost"; // "primary", "accent", "ghost"
        }

        public sealed class DetailBlock
        {
            public LocText Heading = new LocText();
            public LocText Body = new LocText();
        }

        public sealed class BulletinEntry
        {
            public string Id = string.Empty;
            public LocText Badge = new LocText();
            public string Date = string.Empty;
            public bool Featured;
            public string IconShortname = string.Empty;
            public ulong IconSkin;
            public LocText Title = new LocText();
            public LocText Summary = new LocText();
            public LocText CommandHint = new LocText();
            public LocText FooterTag = new LocText();
            public string LinkSection = string.Empty;
            public string LinkItemId = string.Empty;
            public List<DetailBlock> DetailBlocks = new List<DetailBlock>();
            public List<ActionButtonDef> Actions = new List<ActionButtonDef>();
        }

        public sealed class GuideCategory
        {
            public string Id = string.Empty;
            public LocText Eyebrow = new LocText();
            public LocText Title = new LocText();
            public LocText Subtitle = new LocText();
            public List<BulletinEntry> Items = new List<BulletinEntry>();
        }

        private sealed class PluginConfig
        {
            [JsonProperty("NoticeVersion")]
            public string NoticeVersion = "2026.12.31";

            [JsonProperty("AutoPopupNewPlayers")]
            public bool AutoPopupNewPlayers = true;

            [JsonProperty("NewPlayerDefaultSection")]
            public string NewPlayerDefaultSection = "start";

            [JsonProperty("AutoPopupOnVersionUpdate")]
            public bool AutoPopupOnVersionUpdate = true;

            [JsonProperty("LoginPopupDelaySeconds")]
            public float LoginPopupDelaySeconds = 2.5f;

            [JsonProperty("SendWelcomeMessage")]
            public bool SendWelcomeMessage = true;

            [JsonProperty("BrandMark")]
            public string BrandMark = "CAT";

            [JsonProperty("BrandRest")]
            public string BrandRest = "SERVER";

            [JsonProperty("BrandSubtitle")]
            public LocText BrandSubtitle = new LocText(
                "小猫咪 PVE · 公告与玩法指南",
                "CatServer PVE · Updates & Guide",
                "CatServer PvE · Новости и гайд"
            );

            [JsonProperty("SidebarFooterTitle")]
            public LocText SidebarFooterTitle = new LocText(
                "常用入口",
                "QUICK INFO",
                "СПРАВКА"
            );

            [JsonProperty("SidebarFooterBody")]
            public LocText SidebarFooterBody = new LocText(
                "QQ 群 957294766\n/menu 总菜单 · /info 指南\n/news 公告 · Linux / Proton",
                "QQ Group 957294766\n/menu Menu · /info Guide\n/news Updates · Linux / Proton",
                "QQ 957294766\n/menu Меню · /info Гайд\n/news Новости · Linux / Proton"
            );

            [JsonProperty("SidebarCredit")]
            public string SidebarCredit = "CatServer PVE";

            [JsonProperty("WelcomeMessage")]
            public LocText WelcomeMessage = new LocText(
                "<color=#fabd2f>【真理部】</color> 欢迎 <color=#ebdbb2>{name}</color>，大猫正在看着你。\n<color=#b8bb26>/info</color> 公告与指南  |  <color=#b8bb26>/menu</color> 总菜单  |  <color=#b8bb26>/kit</color> 礼包",
                "<color=#fabd2f>[Ministry of Truth]</color> Welcome, <color=#ebdbb2>{name}</color>. Big Cat is watching you.\n<color=#b8bb26>/info</color> Guide & News  |  <color=#b8bb26>/menu</color> Menu  |  <color=#b8bb26>/kit</color> Kits",
                "<color=#fabd2f>[Министерство правды]</color> С возвращением, <color=#ebdbb2>{name}</color>. Большой Кот следит за тобой.\n<color=#b8bb26>/info</color> Гайд и новости  |  <color=#b8bb26>/menu</color> Меню  |  <color=#b8bb26>/kit</color> Наборы"
            );

            [JsonProperty("UnreadNoticeHint")]
            public LocText UnreadNoticeHint = new LocText(
                "<color=#fe8019>[更新 {version}]</color> 公告已更新，输入 <color=#b8bb26>/news</color> 查看。",
                "<color=#fe8019>[Update {version}]</color> New server changes are live. Type <color=#b8bb26>/news</color> to read.",
                "<color=#fe8019>[Обновление {version}]</color> Вышли изменения на сервере. Введите <color=#b8bb26>/news</color>."
            );

            [JsonProperty("NewsDataPath")]
            public string NewsDataPath = "CatBulletin/news.json";

            [JsonProperty("GuidesDirectory")]
            public string GuidesDirectory = "CatBulletin/guides";

            [JsonProperty("SaveIntervalSeconds")]
            public float SaveIntervalSeconds = 60f;

            [JsonProperty("AllowedActionCommands", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> AllowedActionCommands = new List<string>
            {
                "shop", "vip", "order", "daily", "kit", "st", "xp", "stats",
                "plink", "mini", "menu", "site list", "buyraid", "vt", "clearbag",
                "vp", "backpack", "outpost", "bandit"
            };
        }

        private sealed class SeenDatabase
        {
            public Dictionary<ulong, string> SeenVersions = new Dictionary<ulong, string>();
        }

        private sealed class ViewState
        {
            public string SectionId = "news"; // "news" or category Id
            public int Page;
            public string DetailItemId = string.Empty;
            public int DetailPage;
            public string ReturnSectionId = string.Empty;
            public int ReturnPage;
            public string LangCode = "zh";
        }

        #endregion

        #region Config & Data Persistence (3-State Safe)

        protected override void LoadDefaultConfig()
        {
            _configLoadFailed = false;
            _config = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            _configLoadFailed = false;
            try
            {
                _config = Config.ReadObject<PluginConfig>();
                if (_config == null)
                {
                    _configLoadFailed = true;
                    PrintError("CatBulletin config deserialized to null; using in-memory defaults without overwriting disk config.");
                    _config = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                _configLoadFailed = true;
                PrintError($"Invalid CatBulletin config ({ex.Message}); using in-memory defaults without overwriting disk config.");
                _config = new PluginConfig();
            }

            if (string.IsNullOrWhiteSpace(_config.NoticeVersion)) _config.NoticeVersion = "2026.12.31";
            if (_config.BrandSubtitle == null) _config.BrandSubtitle = new PluginConfig().BrandSubtitle;
            if (_config.SidebarFooterTitle == null) _config.SidebarFooterTitle = new PluginConfig().SidebarFooterTitle;
            if (_config.SidebarFooterBody == null) _config.SidebarFooterBody = new PluginConfig().SidebarFooterBody;
            if (_config.WelcomeMessage == null) _config.WelcomeMessage = new PluginConfig().WelcomeMessage;
            if (_config.UnreadNoticeHint == null) _config.UnreadNoticeHint = new PluginConfig().UnreadNoticeHint;
            if (string.IsNullOrWhiteSpace(_config.NewsDataPath)) _config.NewsDataPath = "CatBulletin/news.json";
            if (string.IsNullOrWhiteSpace(_config.GuidesDirectory)) _config.GuidesDirectory = "CatBulletin/guides";
            if (_config.AllowedActionCommands == null) _config.AllowedActionCommands = new PluginConfig().AllowedActionCommands;

            _config.LoginPopupDelaySeconds = Mathf.Clamp(_config.LoginPopupDelaySeconds, 0.5f, 15f);
            _config.SaveIntervalSeconds = Mathf.Max(20f, _config.SaveIntervalSeconds);

            RebuildAllowedCommands();
            if (!_configLoadFailed) SaveConfig();
        }

        protected override void SaveConfig()
        {
            if (_configLoadFailed) return;
            Config.WriteObject(_config, true);
        }

        private void RebuildAllowedCommands()
        {
            _allowedCommands.Clear();
            if (_config?.AllowedActionCommands == null) return;
            foreach (string raw in _config.AllowedActionCommands)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                _allowedCommands.Add(raw.Trim().TrimStart('/'));
            }
        }

        private void LoadSeenDatabase()
        {
            _dataLoadFailed = false;
            _seenDb = null;

            if (Interface.Oxide.DataFileSystem.ExistsDatafile(DataSeenFile))
            {
                try
                {
                    _seenDb = Interface.Oxide.DataFileSystem.ReadObject<SeenDatabase>(DataSeenFile);
                    if (_seenDb == null)
                    {
                        _dataLoadFailed = true;
                        PrintError($"{DataSeenFile}.json exists but deserialized to null; writes locked to protect existing data.");
                        _seenDb = new SeenDatabase();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _dataLoadFailed = true;
                    PrintError($"Failed reading existing {DataSeenFile}.json ({ex.Message}); writes locked to protect existing data.");
                    _seenDb = new SeenDatabase();
                    return;
                }
            }
            else
            {
                _seenDb = new SeenDatabase();
            }

            if (_seenDb.SeenVersions == null) _seenDb.SeenVersions = new Dictionary<ulong, string>();
        }

        private void SaveSeenDatabase()
        {
            if (_dataLoadFailed || _seenDb == null) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(DataSeenFile, _seenDb);
                _dataDirty = false;
            }
            catch (Exception ex)
            {
                PrintError($"Failed writing {DataSeenFile}.json: {ex.Message}");
            }
        }

        #endregion

        #region Content Loading

        private void LoadAllContent()
        {
            _newsEntries.Clear();
            _categories.Clear();
            _categoryById.Clear();

            string dataRoot = Interface.Oxide.DataDirectory;
            string newsPath = Path.Combine(dataRoot, _config.NewsDataPath);
            string guidesDir = Path.Combine(dataRoot, _config.GuidesDirectory);

            string newsDir = Path.GetDirectoryName(newsPath);
            if (!string.IsNullOrEmpty(newsDir) && !Directory.Exists(newsDir))
                Directory.CreateDirectory(newsDir);
            if (!Directory.Exists(guidesDir))
                Directory.CreateDirectory(guidesDir);

            if (!File.Exists(newsPath))
            {
                var defaultNews = BuildFallbackNews();
                try
                {
                    File.WriteAllText(newsPath, JsonConvert.SerializeObject(defaultNews, Formatting.Indented));
                }
                catch (Exception ex)
                {
                    PrintError($"Failed writing default news.json: {ex.Message}");
                }
            }

            try
            {
                var loadedNews = JsonConvert.DeserializeObject<List<BulletinEntry>>(File.ReadAllText(newsPath));
                if (loadedNews != null)
                {
                    foreach (var entry in loadedNews)
                    {
                        if (entry == null || string.IsNullOrWhiteSpace(entry.Id)) continue;
                        NormalizeEntry(entry);
                        _newsEntries.Add(entry);
                    }
                }
            }
            catch (Exception ex)
            {
                PrintError($"Failed loading {newsPath}: {ex.Message}");
            }

            string[] guideFiles = Directory.GetFiles(guidesDir, "*.json");
            Array.Sort(guideFiles, StringComparer.OrdinalIgnoreCase);

            if (guideFiles.Length == 0)
            {
                var fallback = BuildFallbackCategory();
                string seedFile = Path.Combine(guidesDir, "01_start.json");
                try
                {
                    File.WriteAllText(seedFile, JsonConvert.SerializeObject(fallback, Formatting.Indented));
                    guideFiles = new[] { seedFile };
                }
                catch (Exception ex)
                {
                    PrintError($"Failed writing fallback guide: {ex.Message}");
                }
            }

            foreach (string file in guideFiles)
            {
                try
                {
                    var cat = JsonConvert.DeserializeObject<GuideCategory>(File.ReadAllText(file));
                    if (cat == null || string.IsNullOrWhiteSpace(cat.Id)) continue;
                    if (cat.Eyebrow == null) cat.Eyebrow = new LocText();
                    if (cat.Title == null) cat.Title = new LocText(cat.Id, cat.Id, cat.Id);
                    if (cat.Subtitle == null) cat.Subtitle = new LocText();
                    if (cat.Items == null) cat.Items = new List<BulletinEntry>();
                    foreach (var item in cat.Items) NormalizeEntry(item);
                    _categories.Add(cat);
                    _categoryById[cat.Id] = cat;
                }
                catch (Exception ex)
                {
                    PrintError($"Failed loading guide file {file}: {ex.Message}");
                }
            }

            Puts($"Loaded {_newsEntries.Count} bulletin news item(s) and {_categories.Count} guide category file(s) (version {_config.NoticeVersion}).");
        }

        private static void NormalizeEntry(BulletinEntry entry)
        {
            if (entry == null) return;
            if (entry.Badge == null) entry.Badge = new LocText();
            if (entry.Title == null) entry.Title = new LocText();
            if (entry.Summary == null) entry.Summary = new LocText();
            if (entry.CommandHint == null) entry.CommandHint = new LocText();
            if (entry.FooterTag == null) entry.FooterTag = new LocText();
            if (entry.DetailBlocks == null) entry.DetailBlocks = new List<DetailBlock>();
            if (entry.Actions == null) entry.Actions = new List<ActionButtonDef>();
        }

        private static List<BulletinEntry> BuildFallbackNews()
        {
            return new List<BulletinEntry>
            {
                new BulletinEntry
                {
                    Id = "welcome_bulletin",
                    Badge = new LocText("置顶", "NEW", "НОВОЕ"),
                    Date = "2026.12.31",
                    Featured = true,
                    IconShortname = "water.barrel",
                    Title = new LocText("园区公告与指南", "Facility Updates & Guide", "Новости и гайд"),
                    Summary = new LocText(
                        "这里汇集近期更新内容和常用玩法说明。",
                        "Recent server changes and short how-to guides live here.",
                        "Здесь собраны последние изменения и короткие гайды."
                    ),
                    CommandHint = new LocText("/info  ·  /news  ·  /menu", "/info  ·  /news  ·  /menu", "/info  ·  /news  ·  /menu"),
                    FooterTag = new LocText("小猫咪 PVE", "CatServer PVE", "CatServer PvE")
                }
            };
        }

        private static GuideCategory BuildFallbackCategory()
        {
            return new GuideCategory
            {
                Id = "start",
                Eyebrow = new LocText("02 / 新手开局", "02 / START HERE", "02 / СТАРТ"),
                Title = new LocText("新手开局", "Start Here", "Старт"),
                Subtitle = new LocText("死亡不掉装备 · 建家 3 折维护", "Keep loot on death · 30% upkeep", "Лут не выпадает · 30% содержание"),
                Items = new List<BulletinEntry>
                {
                    new BulletinEntry
                    {
                        Id = "start_basics",
                        Badge = new LocText("第 1 步", "STEP 1", "ШАГ 1"),
                        IconShortname = "bow.hunting",
                        Title = new LocText("领新手包与随身小飞机", "Starter Kits & Portable Mini", "Стартовые наборы и миникоптер"),
                        Summary = new LocText(
                            "输入 /kit 领新手包与建家包，输入 /mini 随时召唤个人小飞机。",
                            "Use /kit for starter & base kits, and /mini to summon a personal minicopter.",
                            "Возьмите наборы через /kit и вызывайте личный миникоптер командой /mini."
                        ),
                        CommandHint = new LocText("/kit  ·  /mini  ·  /menu", "/kit  ·  /mini  ·  /menu", "/kit  ·  /mini  ·  /menu"),
                        FooterTag = new LocText("新手起步", "Starter", "Старт"),
                        Actions = new List<ActionButtonDef>
                        {
                            new ActionButtonDef { Label = new LocText("领礼包 /kit", "Open /kit", "Наборы /kit"), Command = "kit", Style = "primary" },
                            new ActionButtonDef { Label = new LocText("总菜单 /menu", "Menu /menu", "Меню /menu"), Command = "menu", Style = "ghost" }
                        }
                    }
                }
            };
        }

        #endregion

        #region Lifecycle

        private void Init()
        {
            permission.RegisterPermission(PermAdmin, this);
        }

        private void OnServerInitialized()
        {
            LoadSeenDatabase();
            LoadAllContent();

            _saveTimer = timer.Every(_config.SaveIntervalSeconds, () =>
            {
                if (_dataDirty) SaveSeenDatabase();
            });
        }

        private void OnServerSave()
        {
            if (_dataDirty) SaveSeenDatabase();
        }

        private void Unload()
        {
            try
            {
                _saveTimer?.Destroy();
                _saveTimer = null;

                foreach (var t in _loginPopupTimers.Values)
                    t?.Destroy();
                _loginPopupTimers.Clear();

                foreach (var player in BasePlayer.activePlayerList)
                {
                    if (player != null)
                        CuiHelper.DestroyUi(player, UiRoot);
                }

                try
                {
                    if (_dataDirty) SaveSeenDatabase();
                }
                catch (Exception ex)
                {
                    PrintError($"Failed saving seen state on Unload: {ex.Message}");
                }
            }
            finally
            {
                _openViews.Clear();
                _lastClickTime.Clear();
                _welcomedThisSession.Clear();
                _newsEntries.Clear();
                _categories.Clear();
                _categoryById.Clear();
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc) return;
            ScheduleLoginExperience(player);
        }

        private void OnPlayerSleepEnded(BasePlayer player)
        {
            if (player == null || player.IsNpc || !player.IsConnected) return;
            if (!_welcomedThisSession.Contains(player.userID))
                ScheduleLoginExperience(player);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            ulong uid = player.userID;
            if (_loginPopupTimers.TryGetValue(uid, out var t))
            {
                t?.Destroy();
                _loginPopupTimers.Remove(uid);
            }
            _openViews.Remove(uid);
            _lastClickTime.Remove(uid);
            _welcomedThisSession.Remove(uid);
            CuiHelper.DestroyUi(player, UiRoot);
        }

        private void ScheduleLoginExperience(BasePlayer player)
        {
            ulong uid = player.userID;
            if (_loginPopupTimers.TryGetValue(uid, out var old))
            {
                old?.Destroy();
                _loginPopupTimers.Remove(uid);
            }

            _loginPopupTimers[uid] = timer.Once(_config.LoginPopupDelaySeconds, () =>
            {
                _loginPopupTimers.Remove(uid);
                if (player == null || !player.IsConnected || player.IsSleeping())
                    return;

                bool firstTimeEver = !_seenDb.SeenVersions.ContainsKey(uid);
                bool hasUnread = HasUnreadNotice(uid);

                if (_config.SendWelcomeMessage && _welcomedThisSession.Add(uid))
                {
                    string langCode = ResolvePlayerLang(player);
                    string welcome = _config.WelcomeMessage.Get(langCode).Replace("{name}", player.displayName);
                    if (!string.IsNullOrWhiteSpace(welcome))
                        player.ChatMessage(welcome);

                    if (!firstTimeEver && hasUnread)
                    {
                        string hint = _config.UnreadNoticeHint.Get(langCode).Replace("{version}", _config.NoticeVersion);
                        if (!string.IsNullOrWhiteSpace(hint))
                            player.ChatMessage(hint);
                    }
                }

                if (firstTimeEver && _config.AutoPopupNewPlayers)
                {
                    string target = !string.IsNullOrEmpty(_config.NewPlayerDefaultSection) && _categoryById.ContainsKey(_config.NewPlayerDefaultSection)
                        ? _config.NewPlayerDefaultSection
                        : "news";
                    OpenBulletin(player, target);
                }
                else if (!firstTimeEver && hasUnread && _config.AutoPopupOnVersionUpdate)
                {
                    OpenBulletin(player, "news");
                }
            });
        }

        #endregion

        #region Language & Read-State Helpers

        private string ResolvePlayerLang(BasePlayer player)
        {
            if (player == null) return "en";
            string code = lang.GetLanguage(player.UserIDString) ?? "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            return "en";
        }

        private static bool IsSupportedLang(string code) => code == "zh" || code == "en" || code == "ru";

        private bool HasUnreadNotice(ulong userId)
        {
            if (_seenDb == null || string.IsNullOrEmpty(_config?.NoticeVersion)) return false;
            return !_seenDb.SeenVersions.TryGetValue(userId, out string seen) || !string.Equals(seen, _config.NoticeVersion, StringComparison.Ordinal);
        }

        private void MarkNoticeSeen(ulong userId)
        {
            if (_dataLoadFailed || _seenDb == null || string.IsNullOrEmpty(_config?.NoticeVersion)) return;
            if (!_seenDb.SeenVersions.TryGetValue(userId, out string cur) || !string.Equals(cur, _config.NoticeVersion, StringComparison.Ordinal))
            {
                _seenDb.SeenVersions[userId] = _config.NoticeVersion;
                _dataDirty = true;
            }
        }

        private static string UiText(string langCode, string zh, string en, string ru)
        {
            if (langCode == "zh") return zh;
            if (langCode == "ru") return ru;
            return en;
        }

        #endregion

        #region Chat & Console Commands

        [ChatCommand("info")]
        private void CmdInfo(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            string section = args != null && args.Length > 0 && _categoryById.ContainsKey(args[0]) ? args[0] : "news";
            OpenBulletin(player, section);
        }

        [ChatCommand("news")]
        private void CmdNews(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            OpenBulletin(player, "news");
        }

        [ChatCommand("guide")]
        private void CmdGuide(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            string section = args != null && args.Length > 0 && _categoryById.ContainsKey(args[0])
                ? args[0]
                : (_categories.Count > 0 ? _categories[0].Id : "news");
            OpenBulletin(player, section);
        }

        [ConsoleCommand("bulletin.reload")]
        private void CmdConsoleReload(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAdmin(arg.Player())) return;
            LoadConfig();
            LoadAllContent();
            foreach (var kv in _openViews.ToArray())
            {
                var p = BasePlayer.FindByID(kv.Key);
                if (p != null && p.IsConnected)
                    RenderUi(p, kv.Value);
            }
            arg.ReplyWith($"CatBulletin reloaded: version={_config.NoticeVersion} news={_newsEntries.Count} categories={_categories.Count}");
        }

        [ConsoleCommand("bulletin.status")]
        private void CmdConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAdmin(arg.Player())) return;
            arg.ReplyWith(
                $"version={_config.NoticeVersion} news={_newsEntries.Count} categories={_categories.Count} " +
                $"seen_players={_seenDb?.SeenVersions?.Count ?? 0} open_ui={_openViews.Count} data_locked={_dataLoadFailed}"
            );
        }

        [ConsoleCommand("bulletin.resetseen")]
        private void CmdConsoleResetSeen(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAdmin(arg.Player())) return;
            if (_dataLoadFailed) { arg.ReplyWith("Data write-locked."); return; }
            string target = arg.GetString(0, "");
            if (string.IsNullOrEmpty(target))
            {
                _seenDb.SeenVersions.Clear();
                _dataDirty = true;
                SaveSeenDatabase();
                arg.ReplyWith("Cleared seen version for all players.");
                return;
            }
            var pl = BasePlayer.Find(target) ?? BasePlayer.FindSleeping(target);
            if (pl == null) { arg.ReplyWith($"Player not found: {target}"); return; }
            _seenDb.SeenVersions.Remove(pl.userID);
            _dataDirty = true;
            SaveSeenDatabase();
            arg.ReplyWith($"Reset seen version for {pl.displayName} ({pl.UserIDString}).");
        }

        private bool IsAdmin(BasePlayer player) =>
            player != null && (player.IsAdmin || permission.UserHasPermission(player.UserIDString, PermAdmin));

        #endregion

        #region UI Interaction Router

        private void OpenBulletin(BasePlayer player, string sectionId)
        {
            if (player == null || !player.IsConnected) return;
            var state = new ViewState
            {
                SectionId = string.IsNullOrEmpty(sectionId) ? "news" : sectionId,
                Page = 0,
                DetailItemId = string.Empty,
                DetailPage = 0,
                LangCode = ResolvePlayerLang(player)
            };
            _openViews[player.userID] = state;
            RenderUi(player, state);
        }

        private void CloseBulletin(BasePlayer player, bool markSeen = true)
        {
            if (player == null) return;
            if (markSeen) MarkNoticeSeen(player.userID);
            _openViews.Remove(player.userID);
            CuiHelper.DestroyUi(player, UiRoot);
        }

        [ConsoleCommand(UiCmdPrefix)]
        private void CmdUiAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsConnected) return;

            float now = Time.realtimeSinceStartup;
            if (_lastClickTime.TryGetValue(player.userID, out float last) && now - last < 0.15f)
                return;
            _lastClickTime[player.userID] = now;

            string action = arg.GetString(0, "");
            if (action == "close")
            {
                CloseBulletin(player, markSeen: true);
                return;
            }

            if (action == "ack")
            {
                MarkNoticeSeen(player.userID);
                CloseBulletin(player, markSeen: true);
                return;
            }

            if (!_openViews.TryGetValue(player.userID, out var state))
            {
                state = new ViewState { LangCode = ResolvePlayerLang(player) };
                _openViews[player.userID] = state;
            }

            switch (action)
            {
                case "sec":
                {
                    string secId = arg.GetString(1, "news");
                    if (secId != "news" && !_categoryById.ContainsKey(secId)) secId = "news";
                    state.SectionId = secId;
                    state.Page = 0;
                    state.DetailItemId = string.Empty;
                    state.DetailPage = 0;
                    if (secId == "news") MarkNoticeSeen(player.userID);
                    RenderUi(player, state);
                    return;
                }

                case "page":
                {
                    int delta = arg.GetInt(1, 0);
                    state.Page = Mathf.Max(0, state.Page + delta);
                    RenderUi(player, state);
                    return;
                }

                case "detail":
                {
                    string secId = arg.GetString(1, state.SectionId);
                    string itemId = arg.GetString(2, "");
                    if (FindEntry(secId, itemId) == null) return;
                    state.ReturnSectionId = state.SectionId;
                    state.ReturnPage = state.Page;
                    state.SectionId = secId;
                    state.DetailItemId = itemId;
                    state.DetailPage = 0;
                    RenderUi(player, state);
                    return;
                }

                case "dpage":
                {
                    int delta = arg.GetInt(1, 0);
                    state.DetailPage = Mathf.Max(0, state.DetailPage + delta);
                    RenderUi(player, state);
                    return;
                }

                case "back":
                {
                    if (!string.IsNullOrEmpty(state.ReturnSectionId))
                    {
                        state.SectionId = state.ReturnSectionId;
                        state.Page = state.ReturnPage;
                    }
                    state.DetailItemId = string.Empty;
                    state.DetailPage = 0;
                    state.ReturnSectionId = string.Empty;
                    RenderUi(player, state);
                    return;
                }

                case "lang":
                {
                    string code = arg.GetString(1, "zh");
                    if (!IsSupportedLang(code)) return;
                    state.LangCode = code;
                    RenderUi(player, state);
                    return;
                }

                case "cmd":
                {
                    string rawCmd = arg.GetString(1, "").Trim().TrimStart('/');
                    if (string.IsNullOrEmpty(rawCmd) || !_allowedCommands.Contains(rawCmd))
                        return;
                    CloseBulletin(player, markSeen: true);
                    NextTick(() =>
                    {
                        if (player != null && player.IsConnected)
                            player.SendConsoleCommand("chat.say", "/" + rawCmd);
                    });
                    return;
                }
            }
        }

        private BulletinEntry FindEntry(string sectionId, string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            if (sectionId == "news")
                return _newsEntries.FirstOrDefault(e => string.Equals(e.Id, itemId, StringComparison.OrdinalIgnoreCase));
            if (_categoryById.TryGetValue(sectionId, out var cat))
                return cat.Items.FirstOrDefault(e => string.Equals(e.Id, itemId, StringComparison.OrdinalIgnoreCase));
            return null;
        }

        #endregion

        #region Gruvbox CUI Renderer

        private void RenderUi(BasePlayer player, ViewState state)
        {
            CuiHelper.DestroyUi(player, UiRoot);
            var ui = new CuiElementContainer();
            string L = state.LangCode;
            bool unread = HasUnreadNotice(player.userID);

            // Fullscreen dimmed backdrop (click outside to close)
            ui.Add(new CuiPanel
            {
                Image = { Color = ColOverlay, Material = "assets/content/ui/uibackgroundblur-ingamemenu.mat" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, "Overlay", UiRoot);

            ui.Add(new CuiButton
            {
                Button = { Color = ColClear, Command = $"{UiCmdPrefix} close" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = "" }
            }, UiRoot);

            // Main outer 1px bordered Gruvbox frame (4:3 & 16:9 safe margins)
            string shell = AddFramedBox(ui, UiRoot, UiMain, "0.065 0.075", "0.935 0.925", ColBg, ColLine);

            // === TOP BAR (height 8.5%) ===
            string topBar = ui.Add(new CuiPanel
            {
                Image = { Color = ColInk },
                RectTransform = { AnchorMin = "0 0.915", AnchorMax = "1 1" }
            }, shell, "CatBulletin.TopBar");

            // 1px bottom divider under topbar
            ui.Add(new CuiPanel
            {
                Image = { Color = ColLine },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 1" }
            }, topBar);

            // Brand Mark [CAT] (Gruvbox yellow badge + bold ink text, echoing owalabuy.tech OW mark)
            ui.Add(new CuiPanel
            {
                Image = { Color = ColYellow },
                RectTransform = { AnchorMin = "0.014 0.22", AnchorMax = "0.056 0.78" }
            }, topBar, "CatBulletin.LogoMark");

            ui.Add(new CuiLabel
            {
                Text = { Text = _config.BrandMark, Font = FontBold, FontSize = 15, Color = ColInk, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, "CatBulletin.LogoMark");

            ui.Add(new CuiLabel
            {
                Text = { Text = _config.BrandRest, Font = FontBold, FontSize = 16, Color = ColFg, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.061 0.15", AnchorMax = "0.175 0.85" }
            }, topBar);

            // Subtle vertical divider + Subtitle
            ui.Add(new CuiPanel
            {
                Image = { Color = ColLine },
                RectTransform = { AnchorMin = "0.18 0.28", AnchorMax = "0.18 0.72", OffsetMin = "0 0", OffsetMax = "1 0" }
            }, topBar);

            ui.Add(new CuiLabel
            {
                Text = { Text = _config.BrandSubtitle.Get(L), Font = FontRegular, FontSize = 13, Color = ColMuted, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.193 0.15", AnchorMax = "0.56 0.85" }
            }, topBar);

            // Version pill
            string verPill = AddFramedBox(ui, topBar, "CatBulletin.VerPill", "0.575 0.24", "0.715 0.76", ColCard, unread ? ColOrange : ColLine);
            ui.Add(new CuiLabel
            {
                Text =
                {
                    Text = unread
                        ? UiText(L, $"● 新版 {_config.NoticeVersion}", $"● NEW {_config.NoticeVersion}", $"● НОВ. {_config.NoticeVersion}")
                        : $"● v{_config.NoticeVersion}",
                    Font = unread ? FontBold : FontRegular,
                    FontSize = 10,
                    Color = unread ? ColOrange : ColGreen,
                    Align = TextAnchor.MiddleCenter
                },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, verPill);

            // Language buttons [中] [EN] [RU]
            AddLangButton(ui, topBar, "zh", "中文", "0.745 0.24", "0.798 0.76", L == "zh");
            AddLangButton(ui, topBar, "en", "EN", "0.803 0.24", "0.852 0.76", L == "en");
            AddLangButton(ui, topBar, "ru", "RU", "0.857 0.24", "0.906 0.76", L == "ru");

            // Close button [×]
            ui.Add(new CuiButton
            {
                Button = { Color = ColRedDark, Command = $"{UiCmdPrefix} close" },
                RectTransform = { AnchorMin = "0.922 0.22", AnchorMax = "0.986 0.78" },
                Text = { Text = "✕", Font = FontBold, FontSize = 14, Color = ColFg, Align = TextAnchor.MiddleCenter }
            }, topBar);

            // === LEFT SIDEBAR (width 21.5%) ===
            string side = ui.Add(new CuiPanel
            {
                Image = { Color = ColInk },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0.215 0.915" }
            }, shell, "CatBulletin.Sidebar");

            ui.Add(new CuiPanel
            {
                Image = { Color = ColLine },
                RectTransform = { AnchorMin = "1 0", AnchorMax = "1 1", OffsetMin = "-1 0", OffsetMax = "0 0" }
            }, side);

            ui.Add(new CuiLabel
            {
                Text = { Text = UiText(L, "目录", "SECTIONS", "РАЗДЕЛЫ"), Font = FontBold, FontSize = 10, Color = ColMuted, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.08 0.935", AnchorMax = "0.92 0.98" }
            }, side);

            // Build nav list: 01 News + dynamic guide categories
            var navItems = new List<(string id, string num, string title, bool showNew)>();
            navItems.Add(("news", "01", UiText(L, "园区公告", "Updates", "Новости"), unread));
            for (int i = 0; i < _categories.Count && navItems.Count < 8; i++)
            {
                var c = _categories[i];
                navItems.Add((c.Id, (i + 2).ToString("D2", CultureInfo.InvariantCulture), c.Title.Get(L), false));
            }

            float navTop = 0.918f;
            float navStep = 0.086f;
            float navHeight = 0.074f;
            for (int i = 0; i < navItems.Count; i++)
            {
                var item = navItems[i];
                float yMax = navTop - i * navStep;
                float yMin = yMax - navHeight;
                bool active = string.Equals(state.SectionId, item.id, StringComparison.OrdinalIgnoreCase);

                string btnBg = active ? ColCard : ColClear;
                string btnName = $"CatBulletin.Nav.{i}";
                ui.Add(new CuiPanel
                {
                    Image = { Color = btnBg },
                    RectTransform = { AnchorMin = $"0.04 {yMin:0.###}", AnchorMax = $"0.96 {yMax:0.###}" }
                }, side, btnName);

                if (active)
                {
                    ui.Add(new CuiPanel
                    {
                        Image = { Color = ColYellow },
                        RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
                    }, btnName);
                    ui.Add(new CuiPanel
                    {
                        Image = { Color = ColLineSoft },
                        RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "3 0", OffsetMax = "0 1" }
                    }, btnName);
                    ui.Add(new CuiPanel
                    {
                        Image = { Color = ColLineSoft },
                        RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "3 -1", OffsetMax = "0 0" }
                    }, btnName);
                }

                ui.Add(new CuiLabel
                {
                    Text = { Text = item.num, Font = FontMono, FontSize = 11, Color = active ? ColOrange : ColRed, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.08 0", AnchorMax = "0.24 1" }
                }, btnName);

                ui.Add(new CuiLabel
                {
                    Text = { Text = item.title, Font = active ? FontBold : FontRegular, FontSize = 13, Color = active ? ColYellow : ColFgSoft, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.24 0", AnchorMax = item.showNew ? "0.73 1" : "0.95 1" }
                }, btnName);

                if (item.showNew)
                {
                    ui.Add(new CuiPanel
                    {
                        Image = { Color = ColOrange },
                        RectTransform = { AnchorMin = "0.74 0.28", AnchorMax = "0.94 0.72" }
                    }, btnName, btnName + ".New");
                    ui.Add(new CuiLabel
                    {
                        Text = { Text = UiText(L, "新", "NEW", "НОВ"), Font = FontBold, FontSize = 9, Color = ColInk, Align = TextAnchor.MiddleCenter },
                        RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
                    }, btnName + ".New");
                }

                ui.Add(new CuiButton
                {
                    Button = { Color = ColClear, Command = $"{UiCmdPrefix} sec {item.id}" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                    Text = { Text = "" }
                }, btnName);
            }

            // Sidebar bottom availability-style info card
            string footCard = AddFramedBox(ui, side, "CatBulletin.FootCard", "0.06 0.03", "0.94 0.235", ColCard, ColLine);
            ui.Add(new CuiLabel
            {
                Text = { Text = _config.SidebarFooterTitle.Get(L), Font = FontBold, FontSize = 11, Color = ColYellow, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.08 0.74", AnchorMax = "0.92 0.94" }
            }, footCard);

            ui.Add(new CuiLabel
            {
                Text = { Text = _config.SidebarFooterBody.Get(L), Font = FontRegular, FontSize = 11, Color = ColFgSoft, Align = TextAnchor.UpperLeft },
                RectTransform = { AnchorMin = "0.08 0.24", AnchorMax = "0.92 0.74" }
            }, footCard);

            if (unread)
            {
                ui.Add(new CuiButton
                {
                    Button = { Color = ColYellow, Command = $"{UiCmdPrefix} ack" },
                    RectTransform = { AnchorMin = "0.08 0.06", AnchorMax = "0.92 0.23" },
                    Text = { Text = UiText(L, "标记已读", "Mark Read", "Прочитано"), Font = FontBold, FontSize = 11, Color = ColInk, Align = TextAnchor.MiddleCenter }
                }, footCard);
            }
            else
            {
                ui.Add(new CuiLabel
                {
                    Text = { Text = _config.SidebarCredit, Font = FontMono, FontSize = 9, Color = ColMuted, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.08 0.04", AnchorMax = "0.92 0.22" }
                }, footCard);
            }

            // === RIGHT CONTENT CANVAS (width 78.5%) ===
            string content = ui.Add(new CuiPanel
            {
                Image = { Color = ColBg },
                RectTransform = { AnchorMin = "0.215 0", AnchorMax = "1 0.915" }
            }, shell, "CatBulletin.Content");

            if (!string.IsNullOrEmpty(state.DetailItemId))
            {
                var detailEntry = FindEntry(state.SectionId, state.DetailItemId);
                if (detailEntry != null)
                {
                    RenderDetailView(ui, content, state, detailEntry);
                }
                else
                {
                    state.DetailItemId = string.Empty;
                    RenderListView(ui, content, state);
                }
            }
            else
            {
                RenderListView(ui, content, state);
            }

            CuiHelper.AddUi(player, ui);
        }

        private void RenderListView(CuiElementContainer ui, string content, ViewState state)
        {
            string L = state.LangCode;
            bool isNews = state.SectionId == "news";

            if (isNews)
            {
                RenderNewsView(ui, content, state, L);
                return;
            }

            if (!_categoryById.TryGetValue(state.SectionId, out var cat))
            {
                RenderNewsView(ui, content, state, L);
                return;
            }

            // Section Header
            string eyebrow = cat.Eyebrow != null && !cat.Eyebrow.IsEmpty() ? cat.Eyebrow.Get(L) : cat.Title.Get(L);
            ui.Add(new CuiLabel
            {
                Text = { Text = eyebrow, Font = FontBold, FontSize = 11, Color = ColYellow, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.03 0.925", AnchorMax = "0.97 0.975" }
            }, content);

            ui.Add(new CuiLabel
            {
                Text = { Text = cat.Title.Get(L), Font = FontBold, FontSize = 22, Color = ColFg, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.03 0.855", AnchorMax = "0.60 0.925" }
            }, content);

            ui.Add(new CuiLabel
            {
                Text = { Text = cat.Subtitle.Get(L), Font = FontRegular, FontSize = 12, Color = ColMuted, Align = TextAnchor.MiddleRight },
                RectTransform = { AnchorMin = "0.45 0.855", AnchorMax = "0.97 0.925" }
            }, content);

            ui.Add(new CuiPanel
            {
                Image = { Color = ColLineSoft },
                RectTransform = { AnchorMin = "0.03 0.842", AnchorMax = "0.97 0.842", OffsetMin = "0 0", OffsetMax = "0 1" }
            }, content);

            // 2x2 Grid of high-breathing-room cards (4 per page)
            const int perPage = 4;
            int total = cat.Items.Count;
            int totalPages = Mathf.Max(1, Mathf.CeilToInt(total / (float)perPage));
            state.Page = Mathf.Clamp(state.Page, 0, totalPages - 1);

            int startIdx = state.Page * perPage;
            float[] xMins = { 0.03f, 0.51f };
            float[] xMaxs = { 0.49f, 0.97f };
            float[] yMins = { 0.465f, 0.095f };
            float[] yMaxs = { 0.818f, 0.448f };

            for (int slot = 0; slot < perPage; slot++)
            {
                int idx = startIdx + slot;
                if (idx >= total) break;
                int col = slot % 2;
                int row = slot / 2;
                string cardName = $"CatBulletin.Card.{slot}";
                RenderGuideCard(
                    ui, content, cardName,
                    $"{xMins[col]:0.###} {yMins[row]:0.###}",
                    $"{xMaxs[col]:0.###} {yMaxs[row]:0.###}",
                    cat.Id, cat.Items[idx], idx + 1, L
                );
            }

            RenderPaginationBar(ui, content, state.Page, totalPages, L, isDetail: false);
        }

        private void RenderNewsView(CuiElementContainer ui, string content, ViewState state, string L)
        {
            // Separate optional featured item on page 0 + regular cards
            BulletinEntry featured = _newsEntries.FirstOrDefault(x => x.Featured);
            var others = featured != null
                ? _newsEntries.Where(x => x != featured).ToList()
                : _newsEntries.ToList();

            // Page 0: Featured (1) + 4 cards below (2x2). Page 1+: 4 cards per page (2x2).
            int totalPages = featured != null
                ? Mathf.Max(1, 1 + Mathf.CeilToInt(Mathf.Max(0, others.Count - 4) / 4f))
                : Mathf.Max(1, Mathf.CeilToInt(others.Count / 4f));
            state.Page = Mathf.Clamp(state.Page, 0, totalPages - 1);

            if (state.Page == 0 && featured != null)
            {
                // Compact top eyebrow
                ui.Add(new CuiLabel
                {
                    Text = { Text = UiText(L, $"01 / 园区公告 · {_config.NoticeVersion}", $"01 / UPDATES · {_config.NoticeVersion}", $"01 / НОВОСТИ · {_config.NoticeVersion}"), Font = FontBold, FontSize = 11, Color = ColYellow, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.03 0.935", AnchorMax = "0.65 0.98" }
                }, content);

                ui.Add(new CuiLabel
                {
                    Text = { Text = UiText(L, "近期改动与玩法说明", "Recent updates & guides", "Последние изменения и гайды"), Font = FontRegular, FontSize = 11, Color = ColMuted, Align = TextAnchor.MiddleRight },
                    RectTransform = { AnchorMin = "0.55 0.935", AnchorMax = "0.97 0.98" }
                }, content);

                // Featured hero card (top 36% of canvas)
                RenderFeaturedCard(ui, content, "CatBulletin.Featured", "0.03 0.56", "0.97 0.925", featured, L);

                // 2x2 recent cards below
                float[] xMins = { 0.03f, 0.51f };
                float[] xMaxs = { 0.49f, 0.97f };
                float[] yMins = { 0.332f, 0.095f };
                float[] yMaxs = { 0.538f, 0.312f };

                for (int slot = 0; slot < 4 && slot < others.Count; slot++)
                {
                    int col = slot % 2;
                    int row = slot / 2;
                    RenderCompactNewsCard(
                        ui, content, $"CatBulletin.News.{slot}",
                        $"{xMins[col]:0.###} {yMins[row]:0.###}",
                        $"{xMaxs[col]:0.###} {yMaxs[row]:0.###}",
                        others[slot], slot + 2, L
                    );
                }
            }
            else
            {
                ui.Add(new CuiLabel
                {
                    Text = { Text = UiText(L, "01 / 往期公告", "01 / ARCHIVE", "01 / АРХИВ"), Font = FontBold, FontSize = 11, Color = ColYellow, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.03 0.92", AnchorMax = "0.97 0.97" }
                }, content);

                int offset = featured != null ? 4 + (state.Page - 1) * 4 : state.Page * 4;
                float[] xMins = { 0.03f, 0.51f };
                float[] xMaxs = { 0.49f, 0.97f };
                float[] yMins = { 0.49f, 0.095f };
                float[] yMaxs = { 0.89f, 0.47f };

                for (int slot = 0; slot < 4; slot++)
                {
                    int idx = offset + slot;
                    if (idx >= others.Count) break;
                    int col = slot % 2;
                    int row = slot / 2;
                    RenderGuideCard(
                        ui, content, $"CatBulletin.NewsArc.{slot}",
                        $"{xMins[col]:0.###} {yMins[row]:0.###}",
                        $"{xMaxs[col]:0.###} {yMaxs[row]:0.###}",
                        "news", others[idx], idx + (featured != null ? 2 : 1), L
                    );
                }
            }

            RenderPaginationBar(ui, content, state.Page, totalPages, L, isDetail: false);
        }

        private void RenderFeaturedCard(CuiElementContainer ui, string parent, string name, string min, string max, BulletinEntry entry, string L)
        {
            string card = AddFramedBox(ui, parent, name, min, max, ColRaised, ColOrange);

            // Top accent strip
            ui.Add(new CuiPanel
            {
                Image = { Color = ColOrange },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -2", OffsetMax = "0 0" }
            }, card);

            // Badge + Date row
            string badgeText = entry.Badge != null && !entry.Badge.IsEmpty()
                ? entry.Badge.Get(L)
                : UiText(L, "置顶", "NEW", "НОВОЕ");
            ui.Add(new CuiPanel
            {
                Image = { Color = ColOrange },
                RectTransform = { AnchorMin = "0.025 0.80", AnchorMax = "0.145 0.91" }
            }, card, name + ".Badge");
            ui.Add(new CuiLabel
            {
                Text = { Text = badgeText, Font = FontBold, FontSize = 10, Color = ColInk, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, name + ".Badge");

            if (!string.IsNullOrEmpty(entry.Date))
            {
                ui.Add(new CuiLabel
                {
                    Text = { Text = entry.Date, Font = FontMono, FontSize = 11, Color = ColAqua, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.16 0.80", AnchorMax = "0.45 0.91" }
                }, card);
            }

            // Title & Summary (left 72%)
            ui.Add(new CuiLabel
            {
                Text = { Text = entry.Title.Get(L), Font = FontBold, FontSize = 20, Color = ColFg, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.025 0.58", AnchorMax = "0.73 0.78" }
            }, card);

            ui.Add(new CuiLabel
            {
                Text = { Text = entry.Summary.Get(L), Font = FontRegular, FontSize = 13, Color = ColFgSoft, Align = TextAnchor.UpperLeft },
                RectTransform = { AnchorMin = "0.025 0.28", AnchorMax = "0.73 0.58" }
            }, card);

            // Command code bar if present
            string featCmd = entry.CommandHint != null ? entry.CommandHint.Get(L) : string.Empty;
            if (!string.IsNullOrEmpty(featCmd))
            {
                string codeBox = AddFramedBox(ui, card, name + ".Code", "0.025 0.08", "0.46 0.23", ColInk, ColLineSoft);
                ui.Add(new CuiLabel
                {
                    Text = { Text = featCmd, Font = FontRegular, FontSize = 11, Color = ColGreen, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.04 0", AnchorMax = "0.96 1" }
                }, codeBox);
            }

            // Right icon showcase box (echoing ark-panel preview)
            string iconFrame = AddFramedBox(ui, card, name + ".IconBox", "0.755 0.26", "0.975 0.90", ColInk, ColLine);
            AddCardIcon(ui, iconFrame, entry.IconShortname, entry.IconSkin, "0.24 0.22", "0.76 0.88");
            ui.Add(new CuiLabel
            {
                Text = { Text = entry.FooterTag.Get(L), Font = FontRegular, FontSize = 10, Color = ColMuted, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.04 0.03", AnchorMax = "0.96 0.20" }
            }, iconFrame);

            // Action buttons (bottom-right)
            RenderCardActions(ui, card, name, "news", entry, L, 0.48f, 0.975f, 0.075f, 0.23f);
        }

        private void RenderCompactNewsCard(CuiElementContainer ui, string parent, string name, string min, string max, BulletinEntry entry, int indexNum, string L)
        {
            string card = AddFramedBox(ui, parent, name, min, max, ColCard, ColLine);

            // Number + Date + Icon
            ui.Add(new CuiLabel
            {
                Text = { Text = indexNum.ToString("D2", CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(entry.Date) ? "" : " · " + entry.Date), Font = FontRegular, FontSize = 10, Color = ColRed, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.04 0.78", AnchorMax = "0.76 0.94" }
            }, card);

            bool hasIcon = !string.IsNullOrEmpty(entry.IconShortname);
            if (hasIcon)
            {
                string iconBox = AddFramedBox(ui, card, name + ".Icon", "0.83 0.46", "0.96 0.91", ColInk, ColLineSoft);
                AddCardIcon(ui, iconBox, entry.IconShortname, entry.IconSkin, "0.08 0.08", "0.92 0.92");
            }

            ui.Add(new CuiLabel
            {
                Text = { Text = entry.Title.Get(L), Font = FontBold, FontSize = 14, Color = ColFg, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.04 0.56", AnchorMax = hasIcon ? "0.79 0.78" : "0.96 0.78" }
            }, card);

            ui.Add(new CuiLabel
            {
                Text = { Text = entry.Summary.Get(L), Font = FontRegular, FontSize = 11, Color = ColMuted, Align = TextAnchor.UpperLeft },
                RectTransform = { AnchorMin = "0.04 0.23", AnchorMax = hasIcon ? "0.79 0.56" : "0.96 0.56" }
            }, card);

            // Footer tag + button
            ui.Add(new CuiLabel
            {
                Text = { Text = entry.FooterTag.Get(L), Font = FontRegular, FontSize = 10, Color = ColAqua, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.04 0.04", AnchorMax = "0.56 0.21" }
            }, card);

            RenderCardActions(ui, card, name, "news", entry, L, 0.56f, 0.96f, 0.05f, 0.22f, maxButtons: 1);
        }

        private void RenderGuideCard(CuiElementContainer ui, string parent, string name, string min, string max, string sectionId, BulletinEntry entry, int indexNum, string L)
        {
            string card = AddFramedBox(ui, parent, name, min, max, ColCard, ColLine);

            // Header row: Number + Badge
            string numText = indexNum.ToString("D2", CultureInfo.InvariantCulture);
            string badgeLabel = entry.Badge != null ? entry.Badge.Get(L) : string.Empty;
            if (!string.IsNullOrEmpty(badgeLabel))
                numText += " · " + badgeLabel;
            ui.Add(new CuiLabel
            {
                Text = { Text = numText, Font = FontBold, FontSize = 10, Color = ColRed, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.045 0.84", AnchorMax = "0.75 0.95" }
            }, card);

            bool hasIcon = !string.IsNullOrEmpty(entry.IconShortname);
            if (hasIcon)
            {
                string iconBox = AddFramedBox(ui, card, name + ".Icon", "0.79 0.62", "0.955 0.93", ColInk, ColLineSoft);
                AddCardIcon(ui, iconBox, entry.IconShortname, entry.IconSkin, "0.10 0.10", "0.90 0.90");
            }

            // Title
            ui.Add(new CuiLabel
            {
                Text = { Text = entry.Title.Get(L), Font = FontBold, FontSize = 16, Color = ColFg, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.045 0.67", AnchorMax = hasIcon ? "0.77 0.84" : "0.955 0.84" }
            }, card);

            // Summary body
            string cmdHint = entry.CommandHint != null ? entry.CommandHint.Get(L) : string.Empty;
            bool hasCmd = !string.IsNullOrEmpty(cmdHint);
            float bodyMinY = hasCmd ? 0.34f : 0.22f;
            ui.Add(new CuiLabel
            {
                Text = { Text = entry.Summary.Get(L), Font = FontRegular, FontSize = 12, Color = ColFgSoft, Align = TextAnchor.UpperLeft },
                RectTransform = { AnchorMin = $"0.045 {bodyMinY:0.###}", AnchorMax = "0.955 0.65" }
            }, card);

            // Command hint code strip
            if (hasCmd)
            {
                string codeBox = AddFramedBox(ui, card, name + ".Code", "0.045 0.21", "0.955 0.32", ColInk, ColLineSoft);
                ui.Add(new CuiLabel
                {
                    Text = { Text = cmdHint, Font = FontRegular, FontSize = 10, Color = ColGreen, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.03 0", AnchorMax = "0.97 1" }
                }, codeBox);
            }

            // Footer tag + action buttons
            ui.Add(new CuiLabel
            {
                Text = { Text = entry.FooterTag.Get(L), Font = FontRegular, FontSize = 10, Color = ColAqua, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.045 0.04", AnchorMax = "0.48 0.17" }
            }, card);

            RenderCardActions(ui, card, name, sectionId, entry, L, 0.48f, 0.955f, 0.045f, 0.175f, maxButtons: 2);
        }

        private void RenderCardActions(CuiElementContainer ui, string card, string prefix, string sectionId, BulletinEntry entry, string L, float xMin, float xMax, float yMin, float yMax, int maxButtons = 2)
        {
            var buttons = new List<(string label, string cmd, string style)>();

            // Priority 1: explicit LinkSection/LinkItemId jump or own DetailBlocks
            if (!string.IsNullOrEmpty(entry.LinkSection) && !string.IsNullOrEmpty(entry.LinkItemId))
            {
                buttons.Add((UiText(L, "看说明", "Guide", "Гайд"), $"{UiCmdPrefix} detail {entry.LinkSection} {entry.LinkItemId}", "primary"));
            }
            else if (!string.IsNullOrEmpty(entry.LinkSection))
            {
                buttons.Add((UiText(L, "进入栏目", "Open", "Открыть"), $"{UiCmdPrefix} sec {entry.LinkSection}", "primary"));
            }
            else if (entry.DetailBlocks != null && entry.DetailBlocks.Count > 0)
            {
                buttons.Add((UiText(L, "看详情", "Details", "Подробнее"), $"{UiCmdPrefix} detail {sectionId} {entry.Id}", "accent"));
            }

            // Priority 2: explicit ActionButtonDefs
            if (entry.Actions != null)
            {
                foreach (var act in entry.Actions)
                {
                    if (buttons.Count >= maxButtons) break;
                    string label = act.Label?.Get(L);
                    if (string.IsNullOrWhiteSpace(label)) continue;

                    if (!string.IsNullOrEmpty(act.TargetSection) && !string.IsNullOrEmpty(act.TargetItemId))
                    {
                        buttons.Add((label, $"{UiCmdPrefix} detail {act.TargetSection} {act.TargetItemId}", act.Style));
                    }
                    else if (!string.IsNullOrEmpty(act.TargetSection))
                    {
                        buttons.Add((label, $"{UiCmdPrefix} sec {act.TargetSection}", act.Style));
                    }
                    else if (!string.IsNullOrEmpty(act.Command))
                    {
                        string clean = act.Command.Trim().TrimStart('/');
                        if (_allowedCommands.Contains(clean))
                            buttons.Add((label, $"{UiCmdPrefix} cmd \"{clean}\"", act.Style));
                    }
                }
            }

            if (buttons.Count == 0) return;

            int count = Mathf.Min(buttons.Count, maxButtons);
            float gap = 0.018f;
            float totalW = xMax - xMin;
            float btnW = (totalW - gap * (count - 1)) / count;

            for (int i = 0; i < count; i++)
            {
                float bxMin = xMin + i * (btnW + gap);
                float bxMax = bxMin + btnW;
                var b = buttons[i];
                AddStyledButton(ui, card, $"{prefix}.Btn.{i}", $"{bxMin:0.###} {yMin:0.###}", $"{bxMax:0.###} {yMax:0.###}", b.label, b.cmd, b.style, 10);
            }
        }

        private void RenderDetailView(CuiElementContainer ui, string content, ViewState state, BulletinEntry entry)
        {
            string L = state.LangCode;

            // Breadcrumb Back button
            AddStyledButton(ui, content, "CatBulletin.Back", "0.03 0.905", "0.175 0.965", UiText(L, "← 返回", "← Back", "← Назад"), $"{UiCmdPrefix} back", "ghost", 11);

            string badge = entry.Badge != null && !entry.Badge.IsEmpty()
                ? entry.Badge.Get(L)
                : UiText(L, "说明", "GUIDE", "ГАЙД");
            ui.Add(new CuiLabel
            {
                Text = { Text = badge + (string.IsNullOrEmpty(entry.Date) ? "" : " · " + entry.Date), Font = FontBold, FontSize = 11, Color = ColOrange, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.195 0.915", AnchorMax = "0.78 0.965" }
            }, content);

            // Title header card with icon
            string hero = AddFramedBox(ui, content, "CatBulletin.DetailHero", "0.03 0.725", "0.97 0.89", ColRaised, ColLine);
            bool hasIcon = !string.IsNullOrEmpty(entry.IconShortname);
            if (hasIcon)
            {
                string iconBox = AddFramedBox(ui, hero, "CatBulletin.DetailIcon", "0.018 0.12", "0.102 0.88", ColInk, ColLineSoft);
                AddCardIcon(ui, iconBox, entry.IconShortname, entry.IconSkin, "0.08 0.08", "0.92 0.92");
            }

            float textLeft = hasIcon ? 0.12f : 0.03f;
            ui.Add(new CuiLabel
            {
                Text = { Text = entry.Title.Get(L), Font = FontBold, FontSize = 20, Color = ColYellow, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = $"{textLeft:0.###} 0.56", AnchorMax = "0.97 0.92" }
            }, hero);

            ui.Add(new CuiLabel
            {
                Text = { Text = entry.Summary.Get(L), Font = FontRegular, FontSize = 12, Color = ColFgSoft, Align = TextAnchor.UpperLeft },
                RectTransform = { AnchorMin = $"{textLeft:0.###} 0.10", AnchorMax = "0.97 0.56" }
            }, hero);

            // Detail blocks: 2 per page (stacked wide cards) or 4 per page (2x2)
            var blocks = entry.DetailBlocks ?? new List<DetailBlock>();
            int perPage = blocks.Count <= 2 ? 2 : 4;
            int totalPages = Mathf.Max(1, Mathf.CeilToInt(blocks.Count / (float)perPage));
            state.DetailPage = Mathf.Clamp(state.DetailPage, 0, totalPages - 1);
            int startIdx = state.DetailPage * perPage;

            if (perPage == 2)
            {
                float[] yMins = { 0.43f, 0.145f };
                float[] yMaxs = { 0.70f, 0.415f };
                for (int slot = 0; slot < 2 && startIdx + slot < blocks.Count; slot++)
                {
                    var blk = blocks[startIdx + slot];
                    string bCard = AddFramedBox(ui, content, $"CatBulletin.DBlk.{slot}", $"0.03 {yMins[slot]:0.###}", $"0.97 {yMaxs[slot]:0.###}", ColCard, ColLine);
                    ui.Add(new CuiPanel
                    {
                        Image = { Color = ColYellow },
                        RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
                    }, bCard);
                    ui.Add(new CuiLabel
                    {
                        Text = { Text = blk.Heading.Get(L), Font = FontBold, FontSize = 14, Color = ColYellow, Align = TextAnchor.MiddleLeft },
                        RectTransform = { AnchorMin = "0.025 0.74", AnchorMax = "0.97 0.94" }
                    }, bCard);
                    ui.Add(new CuiLabel
                    {
                        Text = { Text = blk.Body.Get(L), Font = FontRegular, FontSize = 12, Color = ColFg, Align = TextAnchor.UpperLeft },
                        RectTransform = { AnchorMin = "0.025 0.08", AnchorMax = "0.97 0.72" }
                    }, bCard);
                }
            }
            else
            {
                float[] xMins = { 0.03f, 0.51f };
                float[] xMaxs = { 0.49f, 0.97f };
                float[] yMins = { 0.43f, 0.145f };
                float[] yMaxs = { 0.70f, 0.415f };
                for (int slot = 0; slot < 4 && startIdx + slot < blocks.Count; slot++)
                {
                    var blk = blocks[startIdx + slot];
                    int col = slot % 2;
                    int row = slot / 2;
                    string bCard = AddFramedBox(ui, content, $"CatBulletin.DBlk.{slot}", $"{xMins[col]:0.###} {yMins[row]:0.###}", $"{xMaxs[col]:0.###} {yMaxs[row]:0.###}", ColCard, ColLine);
                    ui.Add(new CuiPanel
                    {
                        Image = { Color = ColAqua },
                        RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
                    }, bCard);
                    ui.Add(new CuiLabel
                    {
                        Text = { Text = blk.Heading.Get(L), Font = FontBold, FontSize = 13, Color = ColYellow, Align = TextAnchor.MiddleLeft },
                        RectTransform = { AnchorMin = "0.045 0.74", AnchorMax = "0.96 0.94" }
                    }, bCard);
                    ui.Add(new CuiLabel
                    {
                        Text = { Text = blk.Body.Get(L), Font = FontRegular, FontSize = 11, Color = ColFg, Align = TextAnchor.UpperLeft },
                        RectTransform = { AnchorMin = "0.045 0.08", AnchorMax = "0.96 0.72" }
                    }, bCard);
                }
            }

            // Bottom command bar & action buttons
            string detailCmd = entry.CommandHint != null ? entry.CommandHint.Get(L) : string.Empty;
            if (!string.IsNullOrEmpty(detailCmd))
            {
                string codeBox = AddFramedBox(ui, content, "CatBulletin.DetailCode", "0.03 0.03", "0.48 0.115", ColInk, ColLineSoft);
                ui.Add(new CuiLabel
                {
                    Text = { Text = detailCmd, Font = FontRegular, FontSize = 11, Color = ColGreen, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0.04 0", AnchorMax = "0.96 1" }
                }, codeBox);
            }

            if (totalPages > 1)
            {
                RenderPaginationBar(ui, content, state.DetailPage, totalPages, L, isDetail: true);
            }
            else if (entry.Actions != null && entry.Actions.Count > 0)
            {
                var actionOnly = new BulletinEntry { Actions = entry.Actions };
                RenderCardActions(ui, content, "CatBulletin.DetailAct", state.SectionId, actionOnly, L, 0.52f, 0.97f, 0.03f, 0.115f, maxButtons: 2);
            }
        }

        private void RenderPaginationBar(CuiElementContainer ui, string content, int currentPage, int totalPages, string L, bool isDetail)
        {
            string cmd = isDetail ? "dpage" : "page";
            float xStart = isDetail ? 0.52f : 0.03f;

            if (totalPages <= 1)
            {
                if (!isDetail)
                {
                    ui.Add(new CuiLabel
                    {
                        Text = { Text = UiText(L, "/info 指南  ·  /news 公告  ·  /menu 总菜单", "/info Guide  ·  /news Updates  ·  /menu Menu", "/info Гайд  ·  /news Новости  ·  /menu Меню"), Font = FontRegular, FontSize = 10, Color = ColMuted, Align = TextAnchor.MiddleLeft },
                        RectTransform = { AnchorMin = "0.03 0.02", AnchorMax = "0.97 0.075" }
                    }, content);
                }
                return;
            }

            if (currentPage > 0)
                AddStyledButton(ui, content, "CatBulletin.Prev", $"{xStart:0.###} 0.025", $"{xStart + 0.14f:0.###} 0.08", UiText(L, "‹ 上一页", "‹ Prev", "‹ Назад"), $"{UiCmdPrefix} {cmd} -1", "ghost", 11);

            ui.Add(new CuiLabel
            {
                Text = { Text = UiText(L, $"第 {currentPage + 1} / {totalPages} 页", $"Page {currentPage + 1} / {totalPages}", $"Стр. {currentPage + 1} / {totalPages}"), Font = FontRegular, FontSize = 11, Color = ColMuted, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = $"{xStart + 0.15f:0.###} 0.025", AnchorMax = "0.82 0.08" }
            }, content);

            if (currentPage < totalPages - 1)
                AddStyledButton(ui, content, "CatBulletin.Next", "0.83 0.025", "0.97 0.08", UiText(L, "下一页 ›", "Next ›", "Далее ›"), $"{UiCmdPrefix} {cmd} 1", "primary", 11);
        }

        private void AddLangButton(CuiElementContainer ui, string parent, string code, string label, string min, string max, bool active)
        {
            string box = AddFramedBox(ui, parent, "CatBulletin.Lang." + code, min, max, active ? ColYellow : ColCard, active ? ColYellow : ColLine);
            ui.Add(new CuiButton
            {
                Button = { Color = ColClear, Command = $"{UiCmdPrefix} lang {code}" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = label, Font = FontBold, FontSize = 11, Color = active ? ColInk : ColFgSoft, Align = TextAnchor.MiddleCenter }
            }, box);
        }

        private static string AddFramedBox(CuiElementContainer ui, string parent, string name, string min, string max, string fillColor, string borderColor)
        {
            ui.Add(new CuiPanel
            {
                Image = { Color = borderColor },
                RectTransform = { AnchorMin = min, AnchorMax = max }
            }, parent, name);

            string innerName = name + ".In";
            ui.Add(new CuiPanel
            {
                Image = { Color = fillColor },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, name, innerName);

            return innerName;
        }

        private static void AddStyledButton(CuiElementContainer ui, string parent, string name, string min, string max, string text, string command, string style, int fontSize)
        {
            string bg, border, fg;
            if (style == "primary")
            {
                bg = ColYellow;
                border = ColYellow;
                fg = ColInk;
            }
            else if (style == "accent")
            {
                bg = ColRaised;
                border = ColAqua;
                fg = ColAqua;
            }
            else
            {
                bg = ColInk;
                border = ColLine;
                fg = ColFgSoft;
            }

            string box = AddFramedBox(ui, parent, name, min, max, bg, border);
            ui.Add(new CuiButton
            {
                Button = { Color = ColClear, Command = command },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = text, Font = FontBold, FontSize = fontSize, Color = fg, Align = TextAnchor.MiddleCenter }
            }, box);
        }

        private void AddCardIcon(CuiElementContainer ui, string parent, string shortname, ulong skin, string min, string max)
        {
            if (string.IsNullOrWhiteSpace(shortname)) return;

            if (skin != 0UL && ServerItemIcons?.IsLoaded == true)
            {
                string png = ServerItemIcons.Call<string>("GetIcon", shortname, skin);
                if (!string.IsNullOrEmpty(png))
                {
                    ui.Add(new CuiElement
                    {
                        Parent = parent,
                        Components =
                        {
                            new CuiRawImageComponent { Png = png },
                            new CuiRectTransformComponent { AnchorMin = min, AnchorMax = max }
                        }
                    });
                    return;
                }
            }

            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null) return;

            ui.Add(new CuiElement
            {
                Parent = parent,
                Components =
                {
                    new CuiImageComponent { ItemId = def.itemid, SkinId = skin },
                    new CuiRectTransformComponent { AnchorMin = min, AnchorMax = max }
                }
            });
        }

        #endregion
    }
}
