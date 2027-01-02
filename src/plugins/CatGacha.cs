using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Cat Gacha", "OWALabuy", "1.0.0")]
    [Description("Ministry of Plenty coin gacha machine with 3 tiers, 10-pull discount, daily soft limits, pity guarantees, and server-wide progressive jackpot.")]
    public sealed class CatGacha : RustPlugin
    {
        private const string PermissionAdmin = "catgacha.admin";
        private const string PanelName = "CatGacha.Panel";
        private const string FontRegular = "robotocondensed-regular.ttf";
        private const string FontBold = "robotocondensed-bold.ttf";

        // Gruvbox After Dark palette (matching ServerMenu / CatBulletin / CatRaidMe)
        private const string ColorBackdrop = "0.078 0.082 0.086 0.84";
        private const string ColorBg = "0.114 0.125 0.129 0.99";
        private const string ColorHeader = "0.090 0.094 0.098 1";
        private const string ColorCard = "0.157 0.157 0.157 1";
        private const string ColorCardActive = "0.212 0.196 0.180 1";
        private const string ColorWell = "0.090 0.094 0.098 1";
        private const string ColorLine = "0.314 0.286 0.271 1";
        private const string ColorBtn = "0.196 0.188 0.184 1";
        private const string ColorBtnMuted = "0.145 0.141 0.137 0.95";

        private const string ColorTitle = "0.922 0.859 0.698 1";
        private const string ColorText = "0.835 0.769 0.631 1";
        private const string ColorMuted = "0.659 0.600 0.518 1";
        private const string ColorNotice = "0.996 0.502 0.098 1";

        private const string ColorGreen = "0.259 0.302 0.102 1";
        private const string ColorGreenText = "0.722 0.733 0.149 1";
        private const string ColorBlue = "0.133 0.227 0.235 1";
        private const string ColorBlueText = "0.514 0.647 0.596 1";
        private const string ColorPurple = "0.278 0.165 0.227 1";
        private const string ColorPurpleText = "0.827 0.525 0.608 1";
        private const string ColorGold = "0.310 0.224 0.078 1";
        private const string ColorGoldBright = "0.980 0.741 0.184 1";
        private const string ColorRed = "0.350 0.118 0.102 1";
        private const string ColorRedText = "0.984 0.286 0.204 1";

        private const string ColorRarityCommon = "0.659 0.600 0.518 1";
        private const string ColorRarityCommonBg = "0.145 0.141 0.137 1";
        private const string ColorRarityRare = "0.514 0.647 0.596 1";
        private const string ColorRarityRareBg = "0.125 0.184 0.192 1";
        private const string ColorRarityEpic = "0.827 0.525 0.608 1";
        private const string ColorRarityEpicBg = "0.216 0.137 0.176 1";
        private const string ColorRarityLegend = "0.980 0.741 0.184 1";
        private const string ColorRarityLegendBg = "0.255 0.192 0.078 1";

        private const int RarityCommon = 0;
        private const int RarityRare = 1;
        private const int RarityEpic = 2;
        private const int RarityLegendary = 3;

        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin ZaoPills;
        [PluginReference] private Plugin OilRigWaves;
        [PluginReference] private Plugin HeliChallenge;
        [PluginReference] private Plugin TankChallenge;
        [PluginReference] private Plugin CatRaidMe;
        [PluginReference] private Plugin ExtendedRecycler;
        [PluginReference] private Plugin CatIndustrialRecycler;
        [PluginReference] private Plugin CatInfiniteWaterBarrel;
        [PluginReference] private Plugin CatBuildSites;
        [PluginReference] private Plugin ServerItemIcons;

        private PluginConfig config;
        private StoreData data;
        private bool configValid;
        private bool dataLoadFailed;
        private bool dirty;

        private Timer saveTimer;
        private Timer debounceSaveTimer;

        private readonly Dictionary<ulong, UiSession> sessions = new Dictionary<ulong, UiSession>();
        private readonly Dictionary<ulong, float> drawThrottle = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> activeDrawLocks = new HashSet<ulong>();
        private readonly Dictionary<string, ResolvedIcon> iconCache = new Dictionary<string, ResolvedIcon>(StringComparer.OrdinalIgnoreCase);

        private sealed class ResolvedIcon
        {
            public string Png = string.Empty;
            public int ItemId;
            public ulong SkinId;
            public bool Valid => !string.IsNullOrEmpty(Png) || ItemId != 0;
        }

        #region Config & Data Models

        private sealed class LocalizedText
        {
            public string Zh = string.Empty;
            public string En = string.Empty;
            public string Ru = string.Empty;

            public LocalizedText() { }

            public LocalizedText(string zh, string en, string ru)
            {
                Zh = zh;
                En = en;
                Ru = ru;
            }

            public string Get(string langCode)
            {
                if (langCode == "zh" && !string.IsNullOrEmpty(Zh)) return Zh;
                if (langCode == "ru" && !string.IsNullOrEmpty(Ru)) return Ru;
                if (!string.IsNullOrEmpty(En)) return En;
                if (!string.IsNullOrEmpty(Zh)) return Zh;
                return Ru ?? string.Empty;
            }
        }

        private sealed class RewardGrantConfig
        {
            // Kind: "item", "coins", "xp", "zao", "oilrig", "heli", "tank", "raidme", "ext_recycler", "ind_recycler", "inf_barrel", "buildsite"
            public string Kind = "item";
            public string Target = string.Empty;
            public ulong SkinId;
            public int Amount = 1;
            public double DoubleAmount;
            public LocalizedText Label;
        }

        private sealed class PoolEntryConfig
        {
            public string Id = string.Empty;
            public int Rarity; // 0=Common, 1=Rare, 2=Epic, 3=Legendary
            public double Weight = 1.0;
            public bool Broadcast;
            public LocalizedText Name = new LocalizedText();

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<RewardGrantConfig> Grants = new List<RewardGrantConfig>();
        }

        private sealed class TierConfig
        {
            public string Id = string.Empty;
            public LocalizedText Name = new LocalizedText();
            public LocalizedText Tagline = new LocalizedText();
            public double SinglePrice = 50.0;
            public double TenPullDiscount = 0.90;
            public int DailySoftLimit = 50;
            public double OverSoftLimitPriceMultiplier = 1.25;
            public int DailyHardLimit = 100;
            public int TenPullMinRarity = RarityRare;
            public int PityThreshold = 50;
            public int PityMinRarity = RarityEpic;
            public double JackpotContributionRate = 0.10;
            public double JackpotChance = 0.0004;
            public double JackpotPayoutRatio = 0.30;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<PoolEntryConfig> Pool = new List<PoolEntryConfig>();
        }

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public int DailyResetUtcOffsetHours = 8;
            public int DailyResetHour = 5;
            public float DrawCooldownSeconds = 0.6f;
            public float SaveIntervalSeconds = 60.0f;
            public double JackpotSeed = 500.0;
            public double JackpotHardCap = 100000.0;
            public double JackpotMaxPayoutCap = 50000.0;
            public bool ResetJackpotOnWipe = true;
            public int MaxHistoryRecords = 24;
            public int MaxPendingPerPlayer = 200;
            public string CoinIconShortname = "easter.goldegg";
            public string XpIconShortname = "blueprintbase";

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<TierConfig> Tiers = new List<TierConfig>();
        }

        private sealed class PendingReward
        {
            public string Uid = string.Empty;
            public string TierId = string.Empty;
            public int Rarity;
            public LocalizedText Label = new LocalizedText();
            public RewardGrantConfig Grant = new RewardGrantConfig();
            public long CreatedUtcUnix;
        }

        private sealed class PlayerRecord
        {
            public string LastName = string.Empty;
            public string DailyKey = string.Empty;
            public Dictionary<string, int> DailyCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, int> PityCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public List<PendingReward> Pending = new List<PendingReward>();

            // Wipe stats
            public int WipeDraws;
            public double WipeSpent;
            public double WipeCoinsWon;
            public int WipeLegendaries;
            public int WipeJackpots;

            // Career cross-wipe stats
            public int LifetimeDraws;
            public double LifetimeSpent;
            public double LifetimeCoinsWon;
            public int LifetimeLegendaries;
            public int LifetimeJackpots;
        }

        private sealed class HistoryEntry
        {
            public long TimestampUtc;
            public ulong PlayerId;
            public string PlayerName = string.Empty;
            public string TierId = string.Empty;
            public string EntryId = string.Empty;
            public int Rarity;
            public bool IsJackpot;
            public double JackpotAmount;
            public LocalizedText RewardName = new LocalizedText();
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint WorldSeed;
            public uint WorldSize;
            public double JackpotPool = 500.0;
            public string LastJackpotWinner = string.Empty;
            public double LastJackpotAmount;
            public long LastJackpotUtc;
            public Dictionary<ulong, PlayerRecord> Players = new Dictionary<ulong, PlayerRecord>();
            public List<HistoryEntry> RecentWinners = new List<HistoryEntry>();
        }

        private sealed class DrawOutcome
        {
            public string EntryId = string.Empty;
            public int Rarity;
            public LocalizedText Name = new LocalizedText();
            public RewardGrantConfig PrimaryGrant;
            public bool StoredPending;
            public bool HitPity;
            public bool HitTenGuarantee;
        }

        private sealed class UiSession
        {
            public string SelectedTierId = "t1";
            public string ActiveTab = "draw"; // draw, odds, pending, history
            public int OddsPage;
            public int PendingPage;
            public string NoticeText = string.Empty;
            public bool NoticeIsError;
            public string FlavorLine = string.Empty;
            public double LastCostPaid;
            public double LastJackpotWon;
            public string LastDrawTierId = string.Empty;
            public List<DrawOutcome> LastResults = new List<DrawOutcome>();
        }

        #endregion

        #region Config Loading & Defaults

        protected override void LoadDefaultConfig()
        {
            config = CreateDefaultConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                config = Config.ReadObject<PluginConfig>();
                if (config == null || config.Tiers == null || config.Tiers.Count == 0)
                {
                    PrintError("CatGacha.json is empty or has no tiers; refusing to overwrite disk config. Fix config and reload.");
                    configValid = false;
                    return;
                }
                SanitizeConfig();
                configValid = true;
            }
            catch (Exception ex)
            {
                PrintError($"Failed to parse CatGacha.json (disk file preserved, gacha paused): {ex.Message}");
                configValid = false;
            }
        }

        protected override void SaveConfig()
        {
            if (config != null)
            {
                Config.WriteObject(config, true);
            }
        }

        private void SanitizeConfig()
        {
            if (config.DrawCooldownSeconds < 0.2f) config.DrawCooldownSeconds = 0.2f;
            if (config.SaveIntervalSeconds < 15f) config.SaveIntervalSeconds = 15f;
            if (config.JackpotSeed < 0.0) config.JackpotSeed = 0.0;
            if (config.JackpotHardCap < config.JackpotSeed) config.JackpotHardCap = Math.Max(10000.0, config.JackpotSeed);
            if (config.JackpotMaxPayoutCap <= 0.0) config.JackpotMaxPayoutCap = config.JackpotHardCap;
            if (config.MaxHistoryRecords < 5) config.MaxHistoryRecords = 5;
            if (config.MaxPendingPerPlayer < 20) config.MaxPendingPerPlayer = 20;
            if (string.IsNullOrWhiteSpace(config.CoinIconShortname)) config.CoinIconShortname = "easter.goldegg";
            if (string.IsNullOrWhiteSpace(config.XpIconShortname)) config.XpIconShortname = "blueprintbase";

            foreach (var tier in config.Tiers)
            {
                if (tier.SinglePrice < 1.0) tier.SinglePrice = 1.0;
                if (tier.TenPullDiscount <= 0.1 || tier.TenPullDiscount > 1.0) tier.TenPullDiscount = 0.90;
                if (tier.DailySoftLimit < 1) tier.DailySoftLimit = 1;
                if (tier.DailyHardLimit < tier.DailySoftLimit) tier.DailyHardLimit = tier.DailySoftLimit;
                if (tier.OverSoftLimitPriceMultiplier < 1.0) tier.OverSoftLimitPriceMultiplier = 1.0;
                if (tier.PityThreshold < 1) tier.PityThreshold = 1;
                if (tier.JackpotContributionRate < 0.0 || tier.JackpotContributionRate > 0.5) tier.JackpotContributionRate = 0.10;
                if (tier.JackpotChance < 0.0 || tier.JackpotChance > 0.25) tier.JackpotChance = 0.0;
                if (tier.JackpotPayoutRatio < 0.05 || tier.JackpotPayoutRatio > 1.0) tier.JackpotPayoutRatio = 0.30;
                if (tier.Pool == null) tier.Pool = new List<PoolEntryConfig>();
            }
        }

        private static RewardGrantConfig MakeGrant(string kind, string target, int amount = 1, ulong skin = 0UL, double doubleAmt = 0.0, LocalizedText label = null)
        {
            return new RewardGrantConfig
            {
                Kind = kind,
                Target = target,
                Amount = amount,
                SkinId = skin,
                DoubleAmount = doubleAmt,
                Label = label
            };
        }

        private static PoolEntryConfig MakeEntry(string id, int rarity, double weight, bool broadcast,
            string zh, string en, string ru, params RewardGrantConfig[] grants)
        {
            return new PoolEntryConfig
            {
                Id = id,
                Rarity = rarity,
                Weight = weight,
                Broadcast = broadcast,
                Name = new LocalizedText(zh, en, ru),
                Grants = new List<RewardGrantConfig>(grants)
            };
        }

        private static PluginConfig CreateDefaultConfig()
        {
            var cfg = new PluginConfig
            {
                Enabled = true,
                DailyResetUtcOffsetHours = 8,
                DailyResetHour = 5,
                DrawCooldownSeconds = 0.6f,
                SaveIntervalSeconds = 60.0f,
                JackpotSeed = 500.0,
                JackpotHardCap = 100000.0,
                JackpotMaxPayoutCap = 50000.0,
                ResetJackpotOnWipe = true,
                MaxHistoryRecords = 24,
                MaxPendingPerPlayer = 200,
                Tiers = new List<TierConfig>
                {
                    new TierConfig
                    {
                        Id = "t1",
                        Name = new LocalizedText("街头刮刮乐", "Street Scratch", "Уличный билет"),
                        Tagline = new LocalizedText("补给、药丸与入门门票 · 暴击拿30%大池", "Supplies, pills & entry tickets · 30% Jackpot", "Припасы, пилюли и билеты · 30% джекпота"),
                        SinglePrice = 50.0,
                        TenPullDiscount = 0.90,
                        DailySoftLimit = 50,
                        OverSoftLimitPriceMultiplier = 1.25,
                        DailyHardLimit = 100,
                        TenPullMinRarity = RarityRare,
                        PityThreshold = 50,
                        PityMinRarity = RarityEpic,
                        JackpotContributionRate = 0.10,
                        JackpotChance = 0.0004,
                        JackpotPayoutRatio = 0.30,
                        Pool = new List<PoolEntryConfig>
                        {
                            // Common (62)
                            MakeEntry("t1_scrap", RarityCommon, 16.0, false, "废料 ×600", "Scrap ×600", "Металлолом ×600", MakeGrant("item", "scrap", 600)),
                            MakeEntry("t1_syringe", RarityCommon, 12.0, false, "医疗针 ×8", "Medical Syringe ×8", "Шприц ×8", MakeGrant("item", "syringe.medical", 8)),
                            MakeEntry("t1_lgf", RarityCommon, 10.0, false, "低级燃料 ×500", "Low Grade Fuel ×500", "Топливо ×500", MakeGrant("item", "lowgradefuel", 500)),
                            MakeEntry("t1_556", RarityCommon, 10.0, false, "5.56 步枪弹 ×256", "5.56 Rifle Ammo ×256", "Патроны 5.56 ×256", MakeGrant("item", "ammo.rifle", 256)),
                            MakeEntry("t1_cash25", RarityCommon, 8.0, false, "返现 25 猫币", "25 Cat Coins", "25 монет", MakeGrant("coins", "", 1, 0UL, 25.0)),
                            MakeEntry("t1_pumpkin", RarityCommon, 6.0, false, "富裕部关怀南瓜 ×15 + 10 猫币", "Plenty Pumpkin ×15 + 10 Coins", "Тыква Изобилия ×15 + 10 монет",
                                MakeGrant("item", "pumpkin", 15, 0UL, 0.0, new LocalizedText("富裕部关怀南瓜 ×15", "Plenty Pumpkin ×15", "Тыква Изобилия ×15")),
                                MakeGrant("coins", "", 1, 0UL, 10.0, new LocalizedText("10 猫币", "10 Cat Coins", "10 монет"))),

                            // Rare (26)
                            MakeEntry("t1_rockets", RarityRare, 7.0, false, "普通火箭弹 ×5", "Rocket ×5", "Ракета ×5", MakeGrant("item", "ammo.rocket.basic", 5)),
                            MakeEntry("t1_c4", RarityRare, 6.0, false, "定时炸药 C4 ×3", "Timed Explosive C4 ×3", "Заряд C4 ×3", MakeGrant("item", "explosive.timed", 3)),
                            MakeEntry("t1_catalyst", RarityRare, 5.0, false, "神经催化剂 ×4", "Neural Catalyst ×4", "Нейрокатализатор ×4", MakeGrant("zao", "neural_catalyst", 4)),
                            MakeEntry("t1_bluemid", RarityRare, 4.0, false, "标准蓝色中药丸 ×2", "Std Blue Mid Pill ×2", "Средняя синяя пилюля ×2", MakeGrant("zao", "blue_mid.q2", 2)),
                            MakeEntry("t1_oil_easy", RarityRare, 4.0, false, "简单油井卡 ×1", "Easy Oil Rig Card ×1", "Карта вышки (Лёгк.) ×1", MakeGrant("oilrig", "easy", 1)),

                            // Epic (10)
                            MakeEntry("t1_heli_easy", RarityEpic, 3.0, false, "简单武直烟 ×1", "Easy Heli Signal ×1", "Сигнал вертолёта (Лёгк.) ×1", MakeGrant("heli", "easy", 1)),
                            MakeEntry("t1_tank_easy", RarityEpic, 2.5, false, "简单坦克烟 ×1", "Easy Bradley Signal ×1", "Сигнал танка (Лёгк.) ×1", MakeGrant("tank", "easy", 1)),
                            MakeEntry("t1_oil_med", RarityEpic, 2.0, false, "中级油井卡 ×1", "Medium Oil Rig Card ×1", "Карта вышки (Средн.) ×1", MakeGrant("oilrig", "medium", 1)),
                            MakeEntry("t1_overtime", RarityEpic, 1.5, false, "加班特饮 ×1", "Overtime Brew ×1", "Напиток переработки ×1", MakeGrant("zao", "overtime_brew", 1)),
                            MakeEntry("t1_cash150", RarityEpic, 1.0, false, "小暴击 150 猫币", "150 Cat Coins", "150 монет", MakeGrant("coins", "", 1, 0UL, 150.0)),

                            // Legendary (2)
                            MakeEntry("t1_m249", RarityLegendary, 0.70, true, "M249 轻机枪 ×1", "M249 LMG ×1", "Пулемёт M249 ×1", MakeGrant("item", "lmg.m249", 1)),
                            MakeEntry("t1_oil_hard", RarityLegendary, 0.50, true, "困难油井卡 ×1", "Hard Oil Rig Card ×1", "Карта вышки (Сложн.) ×1", MakeGrant("oilrig", "hard", 1)),
                            MakeEntry("t1_ext_rec", RarityLegendary, 0.35, true, "个人分解机 ×1", "Personal Recycler ×1", "Личный переработчик ×1", MakeGrant("ext_recycler", "box.repair.bench", 1, 1594245394UL)),
                            MakeEntry("t1_raid_t1", RarityLegendary, 0.25, true, "T1 RaidMe 信号弹 ×1", "T1 RaidMe Flare ×1", "Шашка RaidMe T1 ×1", MakeGrant("raidme", "t1", 1)),
                            MakeEntry("t1_blue_giant", RarityLegendary, 0.20, true, "巨型蓝色药丸 ×1", "Giant Blue Pill ×1", "Гигантская синяя пилюля ×1", MakeGrant("zao", "blue_giant", 1))
                        }
                    },
                    new TierConfig
                    {
                        Id = "t2",
                        Name = new LocalizedText("园区甄选箱", "Park Select", "Отборный ящик"),
                        Tagline = new LocalizedText("高阶药丸、工业设施与海岛信标 · 暴击拿65%大池", "High-tier pills, industrial gear & sea isle · 65% Jackpot", "Редкие пилюли, станки и остров · 65% джекпота"),
                        SinglePrice = 300.0,
                        TenPullDiscount = 0.90,
                        DailySoftLimit = 30,
                        OverSoftLimitPriceMultiplier = 1.25,
                        DailyHardLimit = 60,
                        TenPullMinRarity = RarityEpic,
                        PityThreshold = 40,
                        PityMinRarity = RarityLegendary,
                        JackpotContributionRate = 0.10,
                        JackpotChance = 0.0020,
                        JackpotPayoutRatio = 0.65,
                        Pool = new List<PoolEntryConfig>
                        {
                            // Common (58)
                            MakeEntry("t2_rockets", RarityCommon, 15.0, false, "普通火箭弹 ×25", "Rocket ×25", "Ракета ×25", MakeGrant("item", "ammo.rocket.basic", 25)),
                            MakeEntry("t2_c4", RarityCommon, 13.0, false, "定时炸药 C4 ×15", "Timed Explosive C4 ×15", "Заряд C4 ×15", MakeGrant("item", "explosive.timed", 15)),
                            MakeEntry("t2_catalyst", RarityCommon, 11.0, false, "神经催化剂 ×15", "Neural Catalyst ×15", "Нейрокатализатор ×15", MakeGrant("zao", "neural_catalyst", 15)),
                            MakeEntry("t2_cash140", RarityCommon, 10.0, false, "返现 140 猫币", "140 Cat Coins", "140 монет", MakeGrant("coins", "", 1, 0UL, 140.0)),
                            MakeEntry("t2_bluelarge", RarityCommon, 9.0, false, "精制蓝色大药丸 ×2", "Refined Blue Large Pill ×2", "Большая синяя пилюля ×2", MakeGrant("zao", "blue_large.q3", 2)),

                            // Rare (29)
                            MakeEntry("t2_heli_med", RarityRare, 7.0, false, "普通武直烟 ×1", "Medium Heli Signal ×1", "Сигнал вертолёта (Средн.) ×1", MakeGrant("heli", "medium", 1)),
                            MakeEntry("t2_tank_med", RarityRare, 7.0, false, "普通坦克烟 ×1", "Medium Bradley Signal ×1", "Сигнал танка (Средн.) ×1", MakeGrant("tank", "medium", 1)),
                            MakeEntry("t2_oil_hard", RarityRare, 6.0, false, "困难油井卡 ×1", "Hard Oil Rig Card ×1", "Карта вышки (Сложн.) ×1", MakeGrant("oilrig", "hard", 1)),
                            MakeEntry("t2_502", RarityRare, 5.0, false, "至纯 502 胶水 ×2", "Pure 502 Glue ×2", "Чистый клей 502 ×2", MakeGrant("zao", "durability.q4", 2)),
                            MakeEntry("t2_heavy", RarityRare, 4.0, false, "重型防爆三件套", "Heavy Plate Armor Set", "Комплект тяжёлой брони",
                                MakeGrant("item", "heavy.plate.helmet", 1, 0UL, 0.0, new LocalizedText("重型防爆头盔 ×1", "Heavy Plate Helmet ×1", "Тяжёлый шлем ×1")),
                                MakeGrant("item", "heavy.plate.jacket", 1, 0UL, 0.0, new LocalizedText("重型防爆胸甲 ×1", "Heavy Plate Jacket ×1", "Тяжёлая кираса ×1")),
                                MakeGrant("item", "heavy.plate.pants", 1, 0UL, 0.0, new LocalizedText("重型防爆护腿 ×1", "Heavy Plate Pants ×1", "Тяжёлые поножи ×1"))),

                            // Epic (11)
                            MakeEntry("t2_heli_hard", RarityEpic, 3.0, false, "困难武直烟 ×1", "Hard Heli Signal ×1", "Сигнал вертолёта (Сложн.) ×1", MakeGrant("heli", "hard", 1)),
                            MakeEntry("t2_tank_hard", RarityEpic, 2.5, false, "困难坦克烟 ×1", "Hard Bradley Signal ×1", "Сигнал танка (Сложн.) ×1", MakeGrant("tank", "hard", 1)),
                            MakeEntry("t2_oil_elite", RarityEpic, 2.5, false, "精英油井卡 ×1", "Elite Oil Rig Card ×1", "Элитная карта вышки ×1", MakeGrant("oilrig", "elite", 1)),
                            MakeEntry("t2_blue_giant", RarityEpic, 1.5, false, "巨型蓝色药丸 ×1", "Giant Blue Pill ×1", "Гигантская синяя пилюля ×1", MakeGrant("zao", "blue_giant", 1)),
                            MakeEntry("t2_raid_t1", RarityEpic, 1.5, false, "T1 RaidMe 信号弹 ×1", "T1 RaidMe Flare ×1", "Шашка RaidMe T1 ×1", MakeGrant("raidme", "t1", 1)),

                            // Legendary (2)
                            MakeEntry("t2_ind_rec", RarityLegendary, 0.65, true, "工业分解机 ×1", "Industrial Recycler ×1", "Пром. переработчик ×1", MakeGrant("ind_recycler", "box.repair.bench", 1, 910261201UL)),
                            MakeEntry("t2_raid_t2", RarityLegendary, 0.55, true, "T2 RaidMe 信号弹 ×1", "T2 RaidMe Flare ×1", "Шашка RaidMe T2 ×1", MakeGrant("raidme", "t2", 1)),
                            MakeEntry("t2_inf_barrel", RarityLegendary, 0.50, true, "无限储水桶 ×1", "Infinite Water Barrel ×1", "Бесконечная бочка воды ×1", MakeGrant("inf_barrel", "water.barrel", 1, 910261202UL)),
                            MakeEntry("t2_cash1200", RarityLegendary, 0.25, true, "猫币大暴击 1,200 猫币", "1,200 Cat Coins", "1 200 монет", MakeGrant("coins", "", 1, 0UL, 1200.0)),
                            MakeEntry("t2_site_reef", RarityLegendary, 0.05, true, "独狼海上礁台信标 (5×6)", "Solo Ocean Reef Beacon (5×6)", "Маяк морского атолла (5×6)", MakeGrant("buildsite", "flare", 1, 9200000000000000007UL))
                        }
                    },
                    new TierConfig
                    {
                        Id = "t3",
                        Name = new LocalizedText("富裕部金库", "Plenty Vault", "Сейф Изобилия"),
                        Tagline = new LocalizedText("高阶 RaidMe、空岛航母信标 · 暴击端走100%大池", "Top RaidMe, Sky Islands & Airship · 100% Jackpot", "Топ RaidMe, острова и дирижабль · 100% джекпота"),
                        SinglePrice = 1500.0,
                        TenPullDiscount = 0.90,
                        DailySoftLimit = 15,
                        OverSoftLimitPriceMultiplier = 1.25,
                        DailyHardLimit = 30,
                        TenPullMinRarity = RarityEpic,
                        PityThreshold = 40,
                        PityMinRarity = RarityLegendary,
                        JackpotContributionRate = 0.10,
                        JackpotChance = 0.0085,
                        JackpotPayoutRatio = 1.00,
                        Pool = new List<PoolEntryConfig>
                        {
                            // Common (58)
                            MakeEntry("t3_cash650", RarityCommon, 16.0, false, "返现 650 猫币", "650 Cat Coins", "650 монет", MakeGrant("coins", "", 1, 0UL, 650.0)),
                            MakeEntry("t3_heli_elite2", RarityCommon, 12.0, false, "精英武直烟 ×2", "Elite Heli Signal ×2", "Элит. сигнал вертолёта ×2", MakeGrant("heli", "elite", 2)),
                            MakeEntry("t3_tank_elite2", RarityCommon, 11.0, false, "精英坦克烟 ×2", "Elite Bradley Signal ×2", "Элит. сигнал танка ×2", MakeGrant("tank", "elite", 2)),
                            MakeEntry("t3_raid_t1", RarityCommon, 10.0, false, "T1 RaidMe 信号弹 ×1", "T1 RaidMe Flare ×1", "Шашка RaidMe T1 ×1", MakeGrant("raidme", "t1", 1)),
                            MakeEntry("t3_pill_pack", RarityCommon, 9.0, false, "巨型蓝丸 ×1 + 催化剂 ×15", "Giant Blue Pill + Catalyst ×15", "Гигантская синяя + Катализатор ×15",
                                MakeGrant("zao", "blue_giant", 1, 0UL, 0.0, new LocalizedText("巨型蓝色药丸 ×1", "Giant Blue Pill ×1", "Гигантская синяя пилюля ×1")),
                                MakeGrant("zao", "neural_catalyst", 15, 0UL, 0.0, new LocalizedText("神经催化剂 ×15", "Neural Catalyst ×15", "Нейрокатализатор ×15"))),

                            // Rare (29)
                            MakeEntry("t3_raid_t2", RarityRare, 8.0, false, "T2 RaidMe 信号弹 ×1", "T2 RaidMe Flare ×1", "Шашка RaidMe T2 ×1", MakeGrant("raidme", "t2", 1)),
                            MakeEntry("t3_oil_elite2", RarityRare, 8.0, false, "精英油井卡 ×2", "Elite Oil Rig Card ×2", "Элитная карта вышки ×2", MakeGrant("oilrig", "elite", 2)),
                            MakeEntry("t3_xp_pack", RarityRare, 7.0, false, "1,500 跨档经验 + 催化剂 ×20", "1,500 XP + Catalyst ×20", "1 500 опыта + Катализатор ×20",
                                MakeGrant("xp", "", 1, 0UL, 1500.0, new LocalizedText("1,500 跨档经验", "1,500 XP", "1 500 опыта")),
                                MakeGrant("zao", "neural_catalyst", 20, 0UL, 0.0, new LocalizedText("神经催化剂 ×20", "Neural Catalyst ×20", "Нейрокатализатор ×20"))),
                            MakeEntry("t3_giant2", RarityRare, 6.0, false, "巨型蓝色药丸 ×2", "Giant Blue Pill ×2", "Гигантская синяя пилюля ×2", MakeGrant("zao", "blue_giant", 2)),

                            // Epic (10.5)
                            MakeEntry("t3_raid_t3", RarityEpic, 3.5, false, "T3 RaidMe 信号弹 ×1", "T3 RaidMe Flare ×1", "Шашка RaidMe T3 ×1", MakeGrant("raidme", "t3", 1)),
                            MakeEntry("t3_cash2200", RarityEpic, 3.0, false, "猫币暴击 2,200 猫币", "2,200 Cat Coins", "2 200 монет", MakeGrant("coins", "", 1, 0UL, 2200.0)),
                            MakeEntry("t3_ind_rec", RarityEpic, 2.0, false, "工业分解机 ×1", "Industrial Recycler ×1", "Пром. переработчик ×1", MakeGrant("ind_recycler", "box.repair.bench", 1, 910261201UL)),
                            MakeEntry("t3_inf_barrel", RarityEpic, 2.0, false, "无限储水桶 ×1", "Infinite Water Barrel ×1", "Бесконечная бочка воды ×1", MakeGrant("inf_barrel", "water.barrel", 1, 910261202UL)),

                            // Legendary (2.5)
                            MakeEntry("t3_raid_t4", RarityLegendary, 1.00, true, "T4 RaidMe 信号弹 ×1", "T4 RaidMe Flare ×1", "Шашка RaidMe T4 ×1", MakeGrant("raidme", "t4", 1)),
                            MakeEntry("t3_cash5500", RarityLegendary, 0.70, true, "超暴击 5,500 猫币", "5,500 Cat Coins", "5 500 монет", MakeGrant("coins", "", 1, 0UL, 5500.0)),
                            MakeEntry("t3_ind_bundle", RarityLegendary, 0.45, true, "工业全家桶 (分解机+无限水桶)", "Industrial Bundle (Recycler + Barrel)", "Промнабор (Станок + Бочка)",
                                MakeGrant("ind_recycler", "box.repair.bench", 1, 910261201UL, 0.0, new LocalizedText("工业分解机 ×1", "Industrial Recycler ×1", "Пром. переработчик ×1")),
                                MakeGrant("inf_barrel", "water.barrel", 1, 910261202UL, 0.0, new LocalizedText("无限储水桶 ×1", "Infinite Water Barrel ×1", "Бесконечная бочка воды ×1"))),
                            MakeEntry("t3_site_sky_s", RarityLegendary, 0.16, true, "独狼精致浮空岛信标 (5×6)", "Solo Sky Island Beacon (5×6)", "Маяк малого небесного острова (5×6)", MakeGrant("buildsite", "flare", 1, 9200000000000000004UL)),
                            MakeEntry("t3_site_bunker", RarityLegendary, 0.10, true, "巨岩掩体地堡信标 (10×6)", "Rock Bunker Beacon (10×6)", "Маяк скального бункера (10×6)", MakeGrant("buildsite", "flare", 1, 9200000000000000008UL)),
                            MakeEntry("t3_site_rig", RarityLegendary, 0.05, true, "海上风电钻井台信标 (10×6)", "Sea Wind Rig Beacon (10×6)", "Маяк морской платформы (10×6)", MakeGrant("buildsite", "flare", 1, 9200000000000000006UL)),
                            MakeEntry("t3_site_airship", RarityLegendary, 0.04, true, "天空航母飞艇信标 (10×6)", "Sky Carrier Airship Beacon (10×6)", "Маяк небесного дирижабля (10×6)", MakeGrant("buildsite", "flare", 1, 9200000000000000002UL))
                        }
                    }
                }
            };
            return cfg;
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "PLENTY WELFARE GACHA",
                ["Subtitle"] = "Every Cat Coin invested serves facility redistribution.",
                ["BalanceFmt"] = "Balance: {0:0.##} Coins",
                ["JackpotLabel"] = "SERVER JACKPOT",
                ["JackpotPoolFmt"] = "{0:N0} Coins",
                ["JackpotLastFmt"] = "Last winner: {0} (+{1:N0})",
                ["JackpotNoWinner"] = "Waiting for the first lucky winner",
                ["Close"] = "CLOSE",

                ["TabDraw"] = "Draw",
                ["TabOdds"] = "Pool & Odds",
                ["TabPending"] = "Mailbox ({0})",
                ["TabHistory"] = "Hall of Luck",

                ["Rarity0"] = "COMMON",
                ["Rarity1"] = "RARE",
                ["Rarity2"] = "EPIC",
                ["Rarity3"] = "LEGENDARY",

                ["TierPriceFmt"] = "1× {0:0.##}  |  10× {1:0.##} (-10%)",
                ["TierQuotaNormal"] = "Daily normal: {0}/{1}",
                ["TierQuotaTax"] = "Tax +{0}%: {1}/{2} left",
                ["TierQuotaCap"] = "Daily cap reached (05:00 reset)",
                ["TierPityFmt"] = "Pity: {0}/{1} -> {2}+",

                ["BtnDraw1"] = "Draw 1×  ·  {0:0.##} Coins",
                ["BtnDraw1Tax"] = "Draw 1× (Tax)  ·  {0:0.##}",
                ["BtnDraw10"] = "Draw 10× (-10%)  ·  {0:0.##}",
                ["BtnDraw10Tax"] = "Draw 10× (Tax)  ·  {0:0.##}",
                ["BtnDraw10Need10"] = "Need 10 daily draws left",
                ["BtnCapReached"] = "Daily Limit Reached",

                ["DrawOverviewHead"] = "FEATURED REWARDS & RULES",
                ["RuleTenPull"] = "10× pulls guarantee at least 1 {0}+ item; normal quota enjoys 10% off.",
                ["RuleSoftCap"] = "Normal daily quota: {0} pulls. Beyond that: +{1}% Ministry tax (no 10× discount) up to {2} pulls/day.",
                ["RuleJackpot"] = "{0:0}% of every coin spent feeds the Server Jackpot. This tier wins {1:0}% of the pool ({2:0.##}% chance/pull)!",
                ["RulePity"] = "Pity guaranteed at {0} pulls ({1}+). Unfit items are held safely in Mailbox.",
                ["ResultHeadFmt"] = "DRAW RESULTS  ·  Paid {0:0.##} Coins",
                ["BtnRules"] = "Rules",
                ["ResultPendingTag"] = "[Mailbox]",
                ["ResultPityTag"] = "[Pity]",
                ["ResultGuaranteeTag"] = "[10×]",
                ["JackpotBannerFmt"] = "JACKPOT HIT! +{0:N0} Cat Coins credited!",

                ["OddsHeadFmt"] = "{0}  ·  Drop Rates (Page {1}/{2})",
                ["PrevPage"] = "< Prev",
                ["NextPage"] = "Next >",

                ["PendingHeadFmt"] = "UNCLAIMED MAILBOX ({0})",
                ["PendingEmpty"] = "No pending items. Inventory overflow from draws is kept safe here.",
                ["BtnClaimAll"] = "Claim All",
                ["BtnClaimOne"] = "Claim",
                ["ClaimResultFmt"] = "Claimed {0} reward(s); {1} still waiting (free up bag slots).",
                ["ClaimNoneSpace"] = "Not enough bag space to claim.",

                ["HistoryHead"] = "RECENT LEGENDARY & JACKPOT WINNERS",
                ["HistoryEmpty"] = "No legendary pulls yet this wipe.",
                ["MyStatsHead"] = "YOUR GACHA STATS (THIS WIPE / LIFETIME)",
                ["MyStatsBodyFmt"] = "Draws: {0} / {1}   |   Spent: {2:N0} / {3:N0}   |   Coins Won: {4:N0} / {5:N0}   |   Gold: {6} / {7}   |   Jackpot: {8} / {9}",

                ["ErrDisabled"] = "Plenty Gacha is currently closed.",
                ["ErrDataLocked"] = "Gacha data is locked to protect records. Please contact an admin.",
                ["ErrEconomy"] = "Economy plugin is unavailable.",
                ["ErrCooldown"] = "Slow down, the drum is still spinning.",
                ["ErrNoBalance"] = "Not enough Cat Coins. Need {0:0.##}, you have {1:0.##}.",
                ["ErrHardLimit"] = "Daily limit reached for this tier ({0}/{0}). Resets at 05:00.",
                ["ErrNeedTenLeft"] = "Only {0} daily pull(s) left in this tier; use 1× draw.",
                ["ErrPoolEmpty"] = "No available rewards in this tier right now.",
                ["ErrWithdrawFailed"] = "Payment failed. No coins were spent.",
                ["NoticePendingHint"] = "Inventory full: {0} item(s) saved to Mailbox tab.",

                ["FlavorCommon1"] = "Ministry Auditor: Contribution logged. Keep funding the collective.",
                ["FlavorCommon2"] = "Statistical regression in action. Better luck next ticket.",
                ["FlavorRare1"] = "Respectable yield. The Ministry approves your initiative.",
                ["FlavorEpic1"] = "Purple flash! Your prosperity index just jumped.",
                ["FlavorLegend1"] = "GOLDEN JACKPOT VIBES! Someone check the odds auditor!",
                ["FlavorJackpot1"] = "VAULT BREACHED! The entire server is staring at your balance.",

                ["BroadcastPrefix"] = "<color=#FABD2F>[Ministry of Plenty]</color>",
                ["BroadcastLegendFmt"] = "{0} <color=#EBDBB2>{1}</color> pulled <color=#FABD2F>{2}</color> from <color=#D3869B>{3}</color> (/gacha)!",
                ["BroadcastJackpotFmt"] = "{0} <color=#FABD2F>★ JACKPOT ★</color> <color=#EBDBB2>{1}</color> won <color=#FABD2F>{2:N0} Cat Coins</color> from <color=#D3869B>{3}</color> (/gacha)!"
            }, this, "en");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "富裕部福利抽奖机",
                ["Subtitle"] = "每一枚投入的猫币，都在为园区再分配做出贡献。",
                ["BalanceFmt"] = "余额：{0:0.##} 猫币",
                ["JackpotLabel"] = "全服累积大头奖",
                ["JackpotPoolFmt"] = "{0:N0} 猫币",
                ["JackpotLastFmt"] = "上任锦鲤：{0} (+{1:N0})",
                ["JackpotNoWinner"] = "虚位以待，谁来端走第一桶金",
                ["Close"] = "关闭",

                ["TabDraw"] = "开始抽奖",
                ["TabOdds"] = "奖池概率",
                ["TabPending"] = "待领箱 ({0})",
                ["TabHistory"] = "全服金榜",

                ["Rarity0"] = "普通",
                ["Rarity1"] = "稀有",
                ["Rarity2"] = "史诗",
                ["Rarity3"] = "传说",

                ["TierPriceFmt"] = "单抽 {0:0.##}  |  十连 {1:0.##} (9折)",
                ["TierQuotaNormal"] = "今日正常额度：{0}/{1}",
                ["TierQuotaTax"] = "调节税+{0}% · 剩余 {1}/{2}",
                ["TierQuotaCap"] = "今日已达上限（05:00 重置）",
                ["TierPityFmt"] = "大保底：{0}/{1} 必出{2}+",

                ["BtnDraw1"] = "单抽  ·  {0:0.##} 币",
                ["BtnDraw1Tax"] = "单抽(调节税)  ·  {0:0.##} 币",
                ["BtnDraw10"] = "十连 9 折  ·  {0:0.##} 币",
                ["BtnDraw10Tax"] = "十连(含税)  ·  {0:0.##} 币",
                ["BtnDraw10Need10"] = "今日余量不足 10 抽",
                ["BtnCapReached"] = "今日次数已满",

                ["DrawOverviewHead"] = "本档头奖亮点与规则",
                ["RuleTenPull"] = "十连保底必出至少 1 件「{0}」以上；正常额度内享十连 9 折。",
                ["RuleSoftCap"] = "每日正常额度 {0} 抽；超出后加收 {1}% 富裕部调节税（不享 9 折），每日封顶 {2} 抽。",
                ["RuleJackpot"] = "每次消费的 {0:0}% 自动滚入全服大头奖；本档中奖可拿走 {1:0}% 奖池（单发 {2:0.##}% 概率）！",
                ["RulePity"] = "单档累计满 {0} 抽必触发「{1}+」大保底；背包满自动存入待领箱不丢地。",
                ["ResultHeadFmt"] = "开奖结果  ·  实付 {0:0.##} 猫币",
                ["BtnRules"] = "查看规则",
                ["ResultPendingTag"] = "[已存待领]",
                ["ResultPityTag"] = "[大保底]",
                ["ResultGuaranteeTag"] = "[十连保]",
                ["JackpotBannerFmt"] = "全服大头奖命中！额外赢得 {0:N0} 猫币！",

                ["OddsHeadFmt"] = "{0}  ·  公示概率（第 {1}/{2} 页）",
                ["PrevPage"] = "< 上一页",
                ["NextPage"] = "下一页 >",

                ["PendingHeadFmt"] = "满包暂存待领箱（共 {0} 件）",
                ["PendingEmpty"] = "暂无待领物品。背包满时抽到的实物都会安全存在这里。",
                ["BtnClaimAll"] = "一键全部领取",
                ["BtnClaimOne"] = "领取",
                ["ClaimResultFmt"] = "成功领取 {0} 件；仍有 {1} 件待领（请腾出背包空位）。",
                ["ClaimNoneSpace"] = "背包空间不足，请先清理几格再领。",

                ["HistoryHead"] = "本档全服欧皇金榜（传说 / 大头奖）",
                ["HistoryEmpty"] = "本档尚无传说中奖记录，快来当第一个欧皇。",
                ["MyStatsHead"] = "个人统计（本档 / 生涯累计）",
                ["MyStatsBodyFmt"] = "抽数：{0} / {1}   |   投入：{2:N0} / {3:N0}   |   获币：{4:N0} / {5:N0}   |   出金：{6} / {7}   |   头奖：{8} / {9}",

                ["ErrDisabled"] = "富裕部抽奖机暂未开放。",
                ["ErrDataLocked"] = "存档保护锁已触发，暂停抽奖，请联系服主核查。",
                ["ErrEconomy"] = "经济插件暂不可用。",
                ["ErrCooldown"] = "转盘还在转呢，稍等半秒再点。",
                ["ErrNoBalance"] = "猫币不足：需要 {0:0.##}，当前仅有 {1:0.##}。",
                ["ErrHardLimit"] = "该档今日已达上限（{0}/{0}），明日 05:00 重置。",
                ["ErrNeedTenLeft"] = "该档今日仅剩 {0} 抽，请使用单抽。",
                ["ErrPoolEmpty"] = "该档当前没有可用的奖品项。",
                ["ErrWithdrawFailed"] = "扣款失败，未扣除任何猫币。",
                ["NoticePendingHint"] = "背包已满：{0} 件物品已安全存入「待领箱」。",

                ["FlavorCommon1"] = "富裕部审计员：感谢你为园区财政做出的朴素贡献。",
                ["FlavorCommon2"] = "均值回归正在生效，下一发一定改命。",
                ["FlavorRare1"] = "手气还行，富裕部批准你小赚一口。",
                ["FlavorEpic1"] = "紫气东来！你的幸福指数正在明显攀升。",
                ["FlavorLegend1"] = "出金了！富裕部统计局已紧急派人核查你的成分！",
                ["FlavorJackpot1"] = "端锅了！全服都在盯着你的钱包流口水！",

                ["BroadcastPrefix"] = "<color=#FABD2F>[富裕部]</color>",
                ["BroadcastLegendFmt"] = "{0} <color=#EBDBB2>{1}</color> 在 <color=#D3869B>{3}</color> 抽中传说大奖 <color=#FABD2F>{2}</color>（/gacha）！",
                ["BroadcastJackpotFmt"] = "{0} <color=#FABD2F>★ 全服头奖 ★</color> <color=#EBDBB2>{1}</color> 在 <color=#D3869B>{3}</color> 端走 <color=#FABD2F>{2:N0} 猫币</color>（/gacha）！"
            }, this, "zh-CN");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "ЛОТЕРЕЯ ИЗОБИЛИЯ",
                ["Subtitle"] = "Каждая монета служит перераспределению благ.",
                ["BalanceFmt"] = "Баланс: {0:0.##} монет",
                ["JackpotLabel"] = "ОБЩИЙ ДЖЕКПОТ",
                ["JackpotPoolFmt"] = "{0:N0} монет",
                ["JackpotLastFmt"] = "Прошлый счастливчик: {0} (+{1:N0})",
                ["JackpotNoWinner"] = "Ждёт первого счастливчика",
                ["Close"] = "ЗАКРЫТЬ",

                ["TabDraw"] = "Крутить",
                ["TabOdds"] = "Шансы",
                ["TabPending"] = "Почта ({0})",
                ["TabHistory"] = "Зал удачи",

                ["Rarity0"] = "ОБЫЧН.",
                ["Rarity1"] = "РЕДКИЙ",
                ["Rarity2"] = "ЭПИК",
                ["Rarity3"] = "ЛЕГЕНДА",

                ["TierPriceFmt"] = "1× {0:0.##}  |  10× {1:0.##} (-10%)",
                ["TierQuotaNormal"] = "Норма дня: {0}/{1}",
                ["TierQuotaTax"] = "Налог +{0}%: ост. {1}/{2}",
                ["TierQuotaCap"] = "Лимит на сегодня (сброс 05:00)",
                ["TierPityFmt"] = "Гарант: {0}/{1} -> {2}+",

                ["BtnDraw1"] = "1×  ·  {0:0.##} монет",
                ["BtnDraw1Tax"] = "1× (Налог)  ·  {0:0.##}",
                ["BtnDraw10"] = "10× (-10%)  ·  {0:0.##}",
                ["BtnDraw10Tax"] = "10× (Налог)  ·  {0:0.##}",
                ["BtnDraw10Need10"] = "Нужно 10 попыток в остатке",
                ["BtnCapReached"] = "Дневной лимит исчерпан",

                ["DrawOverviewHead"] = "ГЛАВНЫЕ ПРИЗЫ И ПРАВИЛА",
                ["RuleTenPull"] = "10× гарантирует минимум 1 предмет {0}+; в пределах нормы скидка 10%.",
                ["RuleSoftCap"] = "Дневная норма: {0}. Сверх нормы налог +{1}% (без скидки 10%), максимум {2}/день.",
                ["RuleJackpot"] = "{0:0}% от трат идёт в общий джекпот; этот тир забирает {1:0}% банка (шанс {2:0.##}%)!",
                ["RulePity"] = "Гарант на {0} крутке ({1}+). Если инвентарь полон — призы сохранятся в Почте.",
                ["ResultHeadFmt"] = "РЕЗУЛЬТАТ  ·  Оплачено {0:0.##}",
                ["BtnRules"] = "Правила",
                ["ResultPendingTag"] = "[В почту]",
                ["ResultPityTag"] = "[Гарант]",
                ["ResultGuaranteeTag"] = "[10×]",
                ["JackpotBannerFmt"] = "ДЖЕКПОТ! Вы выиграли +{0:N0} монет!",

                ["OddsHeadFmt"] = "{0}  ·  Шансы (Стр. {1}/{2})",
                ["PrevPage"] = "< Назад",
                ["NextPage"] = "Далее >",

                ["PendingHeadFmt"] = "ОЖИДАЮТ ПОЛУЧЕНИЯ ({0})",
                ["PendingEmpty"] = "Почта пуста. Сюда попадают призы, если рюкзак полон.",
                ["BtnClaimAll"] = "Забрать всё",
                ["BtnClaimOne"] = "Забрать",
                ["ClaimResultFmt"] = "Получено: {0}; осталось: {1} (освободите место).",
                ["ClaimNoneSpace"] = "Недостаточно места в инвентаре.",

                ["HistoryHead"] = "ПОСЛЕДНИЕ ЛЕГЕНДЫ И ДЖЕКПОТЫ",
                ["HistoryEmpty"] = "В этом вайпе легенд ещё не было.",
                ["MyStatsHead"] = "ВАША СТАТИСТИКА (ВАЙП / ВСЕГО)",
                ["MyStatsBodyFmt"] = "Круток: {0}/{1}  |  Потрачено: {2:N0}/{3:N0}  |  Монет: {4:N0}/{5:N0}  |  Легенд: {6}/{7}  |  Джекпот: {8}/{9}",

                ["ErrDisabled"] = "Лотерея временно закрыта.",
                ["ErrDataLocked"] = "Данные защищены от перезаписи. Обратитесь к админу.",
                ["ErrEconomy"] = "Плагин экономики недоступен.",
                ["ErrCooldown"] = "Подождите полсекунды перед следующей круткой.",
                ["ErrNoBalance"] = "Не хватает монет: нужно {0:0.##}, у вас {1:0.##}.",
                ["ErrHardLimit"] = "Дневной лимит для этого тира достигнут ({0}/{0}). Сброс в 05:00.",
                ["ErrNeedTenLeft"] = "Осталось только {0} попыток; используйте 1×.",
                ["ErrPoolEmpty"] = "В этом тире сейчас нет доступных наград.",
                ["ErrWithdrawFailed"] = "Ошибка списания. Монеты не потрачены.",
                ["NoticePendingHint"] = "Инвентарь полон: {0} приз(ов) сохранены в Почте.",

                ["FlavorCommon1"] = "Аудитор Изобилия: взнос учтён. Продолжайте финансировать коллектив.",
                ["FlavorCommon2"] = "Статистика неумолима. Повезёт в следующий раз.",
                ["FlavorRare1"] = "Неплохой улов. Министерство одобряет.",
                ["FlavorEpic1"] = "Фиолетовая вспышка! Индекс благосостояния растёт.",
                ["FlavorLegend1"] = "ЗОЛОТО! Аудиторы уже проверяют ваш билет!",
                ["FlavorJackpot1"] = "БАНК СОРВАН! Весь сервер смотрит на ваш баланс!",

                ["BroadcastPrefix"] = "<color=#FABD2F>[Министерство изобилия]</color>",
                ["BroadcastLegendFmt"] = "{0} <color=#EBDBB2>{1}</color> выбил легенду <color=#FABD2F>{2}</color> в <color=#D3869B>{3}</color> (/gacha)!",
                ["BroadcastJackpotFmt"] = "{0} <color=#FABD2F>★ ДЖЕКПОТ ★</color> <color=#EBDBB2>{1}</color> сорвал <color=#FABD2F>{2:N0} монет</color> в <color=#D3869B>{3}</color> (/gacha)!"
            }, this, "ru");
        }

        private string ResolveLang(BasePlayer player)
        {
            if (player == null) return "en";
            string code = lang.GetLanguage(player.UserIDString);
            if (string.IsNullOrEmpty(code)) return "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            return "en";
        }

        private string ResolveLangCodeForApi(BasePlayer player)
        {
            string l = ResolveLang(player);
            if (l == "zh") return "zh-CN";
            return l;
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string l = ResolveLangCodeForApi(player);
            string raw = lang.GetMessageByLanguage(key, this, l);
            if (string.IsNullOrEmpty(raw)) raw = lang.GetMessageByLanguage(key, this, "en");
            if (string.IsNullOrEmpty(raw)) return key;
            return args == null || args.Length == 0 ? raw : string.Format(CultureInfo.InvariantCulture, raw, args);
        }

        #endregion

        #region Lifecycle & Persistence (Three-State Lock)

        private void Init()
        {
            permission.RegisterPermission(PermissionAdmin, this);
            LoadDataThreeState();
        }

        private void OnServerInitialized()
        {
            if (configValid && !dataLoadFailed)
            {
                CheckWipeTransition();
                saveTimer = timer.Every(config.SaveIntervalSeconds, () =>
                {
                    if (dirty) SaveData();
                });
            }
        }

        private void OnServerSave()
        {
            if (dirty) SaveData();
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin == null) return;
            string n = plugin.Name;
            if (n == "ServerItemIcons" || n == "ZaoPills" || n == "OilRigWaves" || n == "HeliChallenge"
                || n == "TankChallenge" || n == "CatRaidMe" || n == "ExtendedRecycler"
                || n == "CatIndustrialRecycler" || n == "CatInfiniteWaterBarrel" || n == "CatBuildSites")
            {
                iconCache.Clear();
            }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            sessions.Remove(player.userID);
            drawThrottle.Remove(player.userID);
            activeDrawLocks.Remove(player.userID);
        }

        private void Unload()
        {
            try
            {
                saveTimer?.Destroy();
                debounceSaveTimer?.Destroy();
                if (dirty) SaveData();
            }
            catch (Exception ex)
            {
                PrintError($"CatGacha save error on Unload: {ex.Message}");
            }
            finally
            {
                foreach (var player in BasePlayer.activePlayerList)
                {
                    if (player != null && player.IsConnected)
                    {
                        CuiHelper.DestroyUi(player, PanelName);
                    }
                }
                sessions.Clear();
                drawThrottle.Clear();
                activeDrawLocks.Clear();
                iconCache.Clear();
            }
        }

        private void LoadDataThreeState()
        {
            if (!Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                data = CreateFreshStoreData();
                dataLoadFailed = false;
                dirty = true;
                SaveData();
                return;
            }

            try
            {
                StoreData loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                if (loaded == null)
                {
                    dataLoadFailed = true;
                    PrintError("CatGacha data file returned null; write lock enabled to preserve disk data.");
                    return;
                }

                if (loaded.Players == null) loaded.Players = new Dictionary<ulong, PlayerRecord>();
                if (loaded.RecentWinners == null) loaded.RecentWinners = new List<HistoryEntry>();
                foreach (var kv in loaded.Players)
                {
                    if (kv.Value == null) continue;
                    if (kv.Value.DailyCounts == null) kv.Value.DailyCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    if (kv.Value.PityCounts == null) kv.Value.PityCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    if (kv.Value.Pending == null) kv.Value.Pending = new List<PendingReward>();
                }

                data = loaded;
                dataLoadFailed = false;
            }
            catch (Exception ex)
            {
                dataLoadFailed = true;
                PrintError($"Failed to read CatGacha data file (write lock enabled, disk preserved): {ex.Message}");
            }
        }

        private StoreData CreateFreshStoreData()
        {
            double seed = config != null ? config.JackpotSeed : 500.0;
            return new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                WorldSeed = World.Seed,
                WorldSize = World.Size,
                JackpotPool = seed,
                Players = new Dictionary<ulong, PlayerRecord>(),
                RecentWinners = new List<HistoryEntry>()
            };
        }

        private void CheckWipeTransition()
        {
            if (data == null || dataLoadFailed) return;
            string currentWipe = SaveRestore.WipeId ?? string.Empty;
            bool changed = (!string.IsNullOrEmpty(currentWipe) && !string.IsNullOrEmpty(data.WipeId) && data.WipeId != currentWipe)
                || (data.WorldSeed != 0 && World.Seed != 0 && data.WorldSeed != World.Seed);

            if (string.IsNullOrEmpty(data.WipeId))
            {
                data.WipeId = currentWipe;
                data.WorldSeed = World.Seed;
                data.WorldSize = World.Size;
                MarkDirty();
                return;
            }

            if (!changed) return;

            Puts($"CatGacha detected new wipe ({data.WipeId} -> {currentWipe}); resetting per-wipe pity, pending items, and recent winners while preserving lifetime stats.");
            data.WipeId = currentWipe;
            data.WorldSeed = World.Seed;
            data.WorldSize = World.Size;
            if (config.ResetJackpotOnWipe)
            {
                data.JackpotPool = config.JackpotSeed;
                data.LastJackpotWinner = string.Empty;
                data.LastJackpotAmount = 0.0;
                data.LastJackpotUtc = 0;
            }
            data.RecentWinners.Clear();
            foreach (var rec in data.Players.Values)
            {
                if (rec == null) continue;
                rec.DailyCounts.Clear();
                rec.PityCounts.Clear();
                rec.Pending.Clear();
                rec.WipeDraws = 0;
                rec.WipeSpent = 0.0;
                rec.WipeCoinsWon = 0.0;
                rec.WipeLegendaries = 0;
                rec.WipeJackpots = 0;
            }
            MarkDirty(immediate: true);
        }

        private void MarkDirty(bool immediate = false)
        {
            if (dataLoadFailed || data == null) return;
            dirty = true;
            if (immediate)
            {
                SaveData();
                return;
            }

            debounceSaveTimer?.Destroy();
            debounceSaveTimer = timer.Once(3.0f, () =>
            {
                if (dirty) SaveData();
            });
        }

        private void SaveData()
        {
            if (dataLoadFailed || data == null) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError($"CatGacha SaveData failed (dirty flag kept for retry): {ex.Message}");
            }
        }

        #endregion

        #region Public API & Commands

        [HookMethod("OpenPanel")]
        public void OpenPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            OpenGachaUi(player);
        }

        [ChatCommand("gacha")]
        private void CmdGacha(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected) return;
            OpenGachaUi(player);
        }

        [ConsoleCommand("catgacha.ui")]
        private void CmdUi(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsConnected) return;

            string action = arg.GetString(0, string.Empty);
            if (action == "close")
            {
                CloseGachaUi(player);
                return;
            }

            if (!configValid || config == null || !config.Enabled)
            {
                SendReply(player, Msg(player, "ErrDisabled"));
                CloseGachaUi(player);
                return;
            }

            if (dataLoadFailed || data == null)
            {
                SendReply(player, Msg(player, "ErrDataLocked"));
                CloseGachaUi(player);
                return;
            }

            UiSession session = GetOrCreateSession(player.userID);

            switch (action)
            {
                case "tier":
                {
                    string tierId = arg.GetString(1, "t1");
                    if (FindTier(tierId) != null)
                    {
                        session.SelectedTierId = tierId;
                        session.OddsPage = 0;
                        session.NoticeText = string.Empty;
                    }
                    RenderPanel(player, session);
                    break;
                }
                case "tab":
                {
                    string tab = arg.GetString(1, "draw");
                    if (tab == "draw" || tab == "odds" || tab == "pending" || tab == "history")
                    {
                        session.ActiveTab = tab;
                        session.NoticeText = string.Empty;
                    }
                    RenderPanel(player, session);
                    break;
                }
                case "oddspage":
                {
                    session.OddsPage = Math.Max(0, arg.GetInt(1, 0));
                    RenderPanel(player, session);
                    break;
                }
                case "pendingpage":
                {
                    session.PendingPage = Math.Max(0, arg.GetInt(1, 0));
                    RenderPanel(player, session);
                    break;
                }
                case "clearresult":
                {
                    session.LastResults.Clear();
                    session.LastJackpotWon = 0.0;
                    session.FlavorLine = string.Empty;
                    session.NoticeText = string.Empty;
                    RenderPanel(player, session);
                    break;
                }
                case "draw":
                {
                    string tierId = arg.GetString(1, session.SelectedTierId);
                    int count = arg.GetInt(2, 1) == 10 ? 10 : 1;
                    ExecuteDraw(player, session, tierId, count);
                    RenderPanel(player, session);
                    break;
                }
                case "claimall":
                {
                    ClaimPending(player, session, null);
                    RenderPanel(player, session);
                    break;
                }
                case "claimone":
                {
                    string uid = arg.GetString(1, string.Empty);
                    ClaimPending(player, session, uid);
                    RenderPanel(player, session);
                    break;
                }
            }
        }

        [ConsoleCommand("gacha.status")]
        private void CmdAdminStatus(ConsoleSystem.Arg arg)
        {
            if (!IsAdminArg(arg)) return;
            int totalPending = data?.Players?.Values.Sum(p => p?.Pending?.Count ?? 0) ?? 0;
            int players = data?.Players?.Count ?? 0;
            arg.ReplyWith(
                $"CatGacha v{Version} enabled={config?.Enabled} configValid={configValid} dataLocked={dataLoadFailed} " +
                $"tiers={config?.Tiers?.Count ?? 0} jackpot={data?.JackpotPool ?? 0:0.##} players={players} pending={totalPending} " +
                $"dayKey={GetCurrentDailyKey()} wipe={data?.WipeId}");
        }

        [ConsoleCommand("gacha.resetdaily")]
        private void CmdAdminResetDaily(ConsoleSystem.Arg arg)
        {
            if (!IsAdminArg(arg)) return;
            if (dataLoadFailed || data == null)
            {
                arg.ReplyWith("CatGacha data is locked.");
                return;
            }
            string target = arg.GetString(0, string.Empty);
            if (string.Equals(target, "all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var rec in data.Players.Values)
                {
                    rec?.DailyCounts?.Clear();
                }
                MarkDirty(true);
                arg.ReplyWith("Reset daily gacha counts for all players.");
                return;
            }
            if (ulong.TryParse(target, out ulong uid) && data.Players.TryGetValue(uid, out PlayerRecord r) && r != null)
            {
                r.DailyCounts.Clear();
                MarkDirty(true);
                arg.ReplyWith($"Reset daily gacha counts for {uid}.");
                return;
            }
            arg.ReplyWith("Usage: gacha.resetdaily <steamId|all>");
        }

        [ConsoleCommand("gacha.setjackpot")]
        private void CmdAdminSetJackpot(ConsoleSystem.Arg arg)
        {
            if (!IsAdminArg(arg)) return;
            if (dataLoadFailed || data == null || !configValid)
            {
                arg.ReplyWith("CatGacha is not ready.");
                return;
            }
            string rawAmt = arg.GetString(0, string.Empty);
            if (!double.TryParse(rawAmt, NumberStyles.Float, CultureInfo.InvariantCulture, out double amt) || amt < 0.0 || amt > config.JackpotHardCap)
            {
                arg.ReplyWith($"Usage: gacha.setjackpot <0..{config.JackpotHardCap:0}>");
                return;
            }
            data.JackpotPool = Math.Round(amt, 2);
            MarkDirty(true);
            arg.ReplyWith($"CatGacha Jackpot pool set to {data.JackpotPool:0.##}.");
        }

        private bool IsAdminArg(ConsoleSystem.Arg arg)
        {
            if (arg.IsAdmin || arg.Connection == null) return true;
            BasePlayer p = arg.Player();
            return p != null && permission.UserHasPermission(p.UserIDString, PermissionAdmin);
        }

        #endregion

        #region Pricing, Quota & Daily Reset

        private string GetCurrentDailyKey()
        {
            int offset = config != null ? config.DailyResetUtcOffsetHours : 8;
            int resetHour = config != null ? config.DailyResetHour : 5;
            DateTime localNow = DateTime.UtcNow.AddHours(offset);
            DateTime logicalDay = localNow.AddHours(-resetHour);
            return logicalDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private PlayerRecord GetOrCreateRecord(BasePlayer player)
        {
            if (!data.Players.TryGetValue(player.userID, out PlayerRecord rec) || rec == null)
            {
                rec = new PlayerRecord
                {
                    LastName = player.displayName ?? player.UserIDString,
                    DailyKey = GetCurrentDailyKey()
                };
                data.Players[player.userID] = rec;
            }

            string today = GetCurrentDailyKey();
            if (rec.DailyKey != today)
            {
                rec.DailyKey = today;
                rec.DailyCounts.Clear();
            }

            if (!string.IsNullOrEmpty(player.displayName))
            {
                rec.LastName = player.displayName;
            }
            return rec;
        }

        private int GetDailyUsed(PlayerRecord rec, string tierId)
        {
            return rec.DailyCounts.TryGetValue(tierId, out int used) ? Math.Max(0, used) : 0;
        }

        private int GetPityCount(PlayerRecord rec, string tierId)
        {
            return rec.PityCounts.TryGetValue(tierId, out int p) ? Math.Max(0, p) : 0;
        }

        private double CalculateDrawCost(TierConfig tier, int usedToday, int count, out bool hasTax, out bool hasDiscount)
        {
            int normalRemaining = Math.Max(0, tier.DailySoftLimit - usedToday);
            int normalCount = Math.Min(count, normalRemaining);
            int taxCount = count - normalCount;

            hasTax = taxCount > 0;
            hasDiscount = count == 10 && taxCount == 0 && tier.TenPullDiscount < 0.9999;

            double raw;
            if (hasDiscount)
            {
                raw = tier.SinglePrice * count * tier.TenPullDiscount;
            }
            else
            {
                raw = normalCount * tier.SinglePrice + taxCount * tier.SinglePrice * tier.OverSoftLimitPriceMultiplier;
            }

            return Math.Round(raw, 2);
        }

        private TierConfig FindTier(string tierId)
        {
            if (config?.Tiers == null) return null;
            for (int i = 0; i < config.Tiers.Count; i++)
            {
                if (string.Equals(config.Tiers[i].Id, tierId, StringComparison.OrdinalIgnoreCase))
                {
                    return config.Tiers[i];
                }
            }
            return config.Tiers.Count > 0 ? config.Tiers[0] : null;
        }

        private double GetPlayerBalance(ulong userId)
        {
            if (Economics == null || !Economics.IsLoaded) return 0.0;
            object res = Economics.Call("Balance", userId);
            if (res is double d) return d;
            if (res is float f) return f;
            if (res is decimal m) return (double)m;
            if (res is int i) return i;
            return 0.0;
        }

        private bool TryWithdraw(ulong userId, double amount)
        {
            if (Economics == null || !Economics.IsLoaded || amount <= 0.0) return false;
            object res = Economics.Call("Withdraw", userId, amount);
            return res is bool b && b;
        }

        private bool TryDeposit(ulong userId, double amount)
        {
            if (Economics == null || !Economics.IsLoaded || amount <= 0.0) return false;
            object res = Economics.Call("Deposit", userId, amount);
            return res is bool b && b;
        }

        #endregion

        #region Core Draw Execution & Reward Delivery

        private void ExecuteDraw(BasePlayer player, UiSession session, string tierId, int count)
        {
            session.NoticeText = string.Empty;
            session.NoticeIsError = false;

            if (Economics == null || !Economics.IsLoaded)
            {
                session.NoticeText = Msg(player, "ErrEconomy");
                session.NoticeIsError = true;
                return;
            }

            if (activeDrawLocks.Contains(player.userID))
            {
                session.NoticeText = Msg(player, "ErrCooldown");
                session.NoticeIsError = true;
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (drawThrottle.TryGetValue(player.userID, out float lastAt) && now - lastAt < config.DrawCooldownSeconds)
            {
                session.NoticeText = Msg(player, "ErrCooldown");
                session.NoticeIsError = true;
                return;
            }

            TierConfig tier = FindTier(tierId);
            if (tier == null)
            {
                session.NoticeText = Msg(player, "ErrPoolEmpty");
                session.NoticeIsError = true;
                return;
            }

            List<PoolEntryConfig> activePool = GetAvailableEntries(tier);
            if (activePool.Count == 0)
            {
                session.NoticeText = Msg(player, "ErrPoolEmpty");
                session.NoticeIsError = true;
                return;
            }

            PlayerRecord rec = GetOrCreateRecord(player);
            int used = GetDailyUsed(rec, tier.Id);
            int remainingHard = Math.Max(0, tier.DailyHardLimit - used);
            if (remainingHard <= 0)
            {
                session.NoticeText = Msg(player, "ErrHardLimit", tier.DailyHardLimit);
                session.NoticeIsError = true;
                return;
            }
            if (count > remainingHard)
            {
                session.NoticeText = Msg(player, "ErrNeedTenLeft", remainingHard);
                session.NoticeIsError = true;
                return;
            }

            double cost = CalculateDrawCost(tier, used, count, out _, out _);
            double bal = GetPlayerBalance(player.userID);
            if (bal + 0.0001 < cost)
            {
                session.NoticeText = Msg(player, "ErrNoBalance", cost, bal);
                session.NoticeIsError = true;
                return;
            }

            activeDrawLocks.Add(player.userID);
            try
            {
                if (!TryWithdraw(player.userID, cost))
                {
                    session.NoticeText = Msg(player, "ErrWithdrawFailed");
                    session.NoticeIsError = true;
                    return;
                }

                drawThrottle[player.userID] = now;

                // Contribute to server Jackpot
                double jpAdd = Math.Round(cost * tier.JackpotContributionRate, 2);
                data.JackpotPool = Math.Min(config.JackpotHardCap, Math.Round(data.JackpotPool + jpAdd, 2));

                rec.DailyCounts[tier.Id] = used + count;
                rec.WipeDraws += count;
                rec.WipeSpent = Math.Round(rec.WipeSpent + cost, 2);
                rec.LifetimeDraws += count;
                rec.LifetimeSpent = Math.Round(rec.LifetimeSpent + cost, 2);

                int pity = GetPityCount(rec, tier.Id);
                bool tenHitMin = false;
                int pendingAdded = 0;
                int highestRarity = RarityCommon;
                double totalJackpotWon = 0.0;

                List<DrawOutcome> outcomes = new List<DrawOutcome>(count);
                List<PoolEntryConfig> legendBroadcasts = new List<PoolEntryConfig>();

                for (int i = 0; i < count; i++)
                {
                    pity++;
                    bool triggerPity = pity >= tier.PityThreshold;
                    bool triggerTenGuarantee = !triggerPity && count == 10 && i == 9 && !tenHitMin;

                    PoolEntryConfig picked;
                    if (triggerPity)
                    {
                        picked = PickWeighted(activePool, tier.PityMinRarity);
                    }
                    else if (triggerTenGuarantee)
                    {
                        picked = PickWeighted(activePool, tier.TenPullMinRarity);
                    }
                    else
                    {
                        picked = PickWeighted(activePool, RarityCommon);
                    }

                    if (picked == null) picked = activePool[0];

                    if (picked.Rarity >= tier.TenPullMinRarity) tenHitMin = true;
                    if (picked.Rarity >= tier.PityMinRarity) pity = 0;
                    if (picked.Rarity > highestRarity) highestRarity = picked.Rarity;

                    int storedCount = DeliverEntry(player, rec, tier, picked);
                    pendingAdded += storedCount;

                    if (picked.Rarity >= RarityLegendary)
                    {
                        rec.WipeLegendaries++;
                        rec.LifetimeLegendaries++;
                        RecordHistory(player, tier, picked.Id, picked.Rarity, false, 0.0, picked.Name);
                        if (picked.Broadcast)
                        {
                            legendBroadcasts.Add(picked);
                        }
                    }

                    outcomes.Add(new DrawOutcome
                    {
                        EntryId = picked.Id,
                        Rarity = picked.Rarity,
                        Name = picked.Name,
                        PrimaryGrant = picked.Grants != null && picked.Grants.Count > 0 ? picked.Grants[0] : null,
                        StoredPending = storedCount > 0,
                        HitPity = triggerPity,
                        HitTenGuarantee = triggerTenGuarantee
                    });

                    // Independent Jackpot roll per pull
                    if (tier.JackpotChance > 0.0 && data.JackpotPool > 0.0 && UnityEngine.Random.value < (float)tier.JackpotChance)
                    {
                        double winAmt = Math.Min(config.JackpotMaxPayoutCap, Math.Round(data.JackpotPool * tier.JackpotPayoutRatio, 2));
                        if (winAmt >= 1.0)
                        {
                            data.JackpotPool = Math.Max(0.0, Math.Round(data.JackpotPool - winAmt, 2));
                            if (data.JackpotPool < config.JackpotSeed)
                            {
                                data.JackpotPool = config.JackpotSeed;
                            }
                            data.LastJackpotWinner = player.displayName ?? player.UserIDString;
                            data.LastJackpotAmount = winAmt;
                            data.LastJackpotUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                            totalJackpotWon = Math.Round(totalJackpotWon + winAmt, 2);
                            rec.WipeJackpots++;
                            rec.LifetimeJackpots++;
                            rec.WipeCoinsWon = Math.Round(rec.WipeCoinsWon + winAmt, 2);
                            rec.LifetimeCoinsWon = Math.Round(rec.LifetimeCoinsWon + winAmt, 2);

                            if (!TryDeposit(player.userID, winAmt))
                            {
                                EnqueuePending(rec, tier.Id, RarityLegendary,
                                    new LocalizedText($"全服大头奖 {winAmt:N0} 猫币", $"Jackpot {winAmt:N0} Coins", $"Джекпот {winAmt:N0} монет"),
                                    MakeGrant("coins", "", 1, 0UL, winAmt));
                                pendingAdded++;
                            }

                            RecordHistory(player, tier, "jackpot", RarityLegendary, true, winAmt,
                                new LocalizedText($"全服大头奖 {winAmt:N0} 币", $"Jackpot {winAmt:N0} Coins", $"Джекпот {winAmt:N0}"));
                        }
                    }
                }

                rec.PityCounts[tier.Id] = pity;

                session.SelectedTierId = tier.Id;
                session.ActiveTab = "draw";
                session.LastDrawTierId = tier.Id;
                session.LastCostPaid = cost;
                session.LastJackpotWon = totalJackpotWon;
                session.LastResults = outcomes;
                session.FlavorLine = PickFlavorLine(player, highestRarity, totalJackpotWon > 0.0);

                if (pendingAdded > 0)
                {
                    session.NoticeText = Msg(player, "NoticePendingHint", pendingAdded);
                    session.NoticeIsError = false;
                }

                MarkDirty();

                // Broadcasts
                if (totalJackpotWon > 0.0)
                {
                    BroadcastJackpot(player, tier, totalJackpotWon);
                }
                if (legendBroadcasts.Count > 0)
                {
                    BroadcastLegendaries(player, tier, legendBroadcasts);
                }
            }
            finally
            {
                activeDrawLocks.Remove(player.userID);
            }
        }

        private List<PoolEntryConfig> GetAvailableEntries(TierConfig tier)
        {
            var result = new List<PoolEntryConfig>();
            if (tier?.Pool == null) return result;
            for (int i = 0; i < tier.Pool.Count; i++)
            {
                PoolEntryConfig entry = tier.Pool[i];
                if (entry == null || entry.Weight <= 0.0 || entry.Grants == null || entry.Grants.Count == 0) continue;
                if (AreGrantsAvailable(entry.Grants))
                {
                    result.Add(entry);
                }
            }
            return result;
        }

        private bool AreGrantsAvailable(List<RewardGrantConfig> grants)
        {
            for (int i = 0; i < grants.Count; i++)
            {
                RewardGrantConfig g = grants[i];
                if (g == null) return false;
                switch (g.Kind)
                {
                    case "item":
                        if (string.IsNullOrEmpty(g.Target) || ItemManager.FindItemDefinition(g.Target) == null) return false;
                        break;
                    case "coins":
                        if (Economics == null || !Economics.IsLoaded || g.DoubleAmount <= 0.0) return false;
                        break;
                    case "xp":
                        if (CatExperience == null || !CatExperience.IsLoaded || g.DoubleAmount <= 0.0) return false;
                        break;
                    case "zao":
                        if (ZaoPills == null || !ZaoPills.IsLoaded) return false;
                        break;
                    case "oilrig":
                        if (OilRigWaves == null || !OilRigWaves.IsLoaded) return false;
                        break;
                    case "heli":
                        if (HeliChallenge == null || !HeliChallenge.IsLoaded) return false;
                        break;
                    case "tank":
                        if (TankChallenge == null || !TankChallenge.IsLoaded) return false;
                        break;
                    case "raidme":
                        if (CatRaidMe == null || !CatRaidMe.IsLoaded) return false;
                        break;
                    case "ext_recycler":
                        if (ExtendedRecycler == null || !ExtendedRecycler.IsLoaded) return false;
                        break;
                    case "ind_recycler":
                        if (CatIndustrialRecycler == null || !CatIndustrialRecycler.IsLoaded) return false;
                        break;
                    case "inf_barrel":
                        if (CatInfiniteWaterBarrel == null || !CatInfiniteWaterBarrel.IsLoaded) return false;
                        break;
                    case "buildsite":
                        if (CatBuildSites == null || !CatBuildSites.IsLoaded) return false;
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        private PoolEntryConfig PickWeighted(List<PoolEntryConfig> pool, int minRarity)
        {
            double totalWeight = 0.0;
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i].Rarity >= minRarity)
                {
                    totalWeight += pool[i].Weight;
                }
            }

            if (totalWeight <= 0.0)
            {
                // Fallback to whole pool if minRarity subset is empty
                minRarity = RarityCommon;
                for (int i = 0; i < pool.Count; i++) totalWeight += pool[i].Weight;
            }

            if (totalWeight <= 0.0) return pool.Count > 0 ? pool[0] : null;

            double roll = UnityEngine.Random.value * totalWeight;
            double acc = 0.0;
            PoolEntryConfig lastMatch = null;
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i].Rarity < minRarity) continue;
                lastMatch = pool[i];
                acc += pool[i].Weight;
                if (roll <= acc) return pool[i];
            }
            return lastMatch ?? pool[0];
        }

        private int DeliverEntry(BasePlayer player, PlayerRecord rec, TierConfig tier, PoolEntryConfig entry)
        {
            int storedPending = 0;
            for (int i = 0; i < entry.Grants.Count; i++)
            {
                RewardGrantConfig grant = entry.Grants[i];
                if (!TryDeliverGrant(player, rec, grant))
                {
                    LocalizedText label = grant.Label != null && !string.IsNullOrEmpty(grant.Label.Zh) ? grant.Label : entry.Name;
                    EnqueuePending(rec, tier.Id, entry.Rarity, label, CloneGrant(grant));
                    storedPending++;
                }
            }
            return storedPending;
        }

        private bool TryDeliverGrant(BasePlayer player, PlayerRecord rec, RewardGrantConfig grant)
        {
            if (player == null || !player.IsConnected || grant == null) return false;

            if (grant.Kind == "coins")
            {
                double amt = Math.Round(grant.DoubleAmount, 2);
                if (amt <= 0.0) return true;
                if (TryDeposit(player.userID, amt))
                {
                    if (rec != null)
                    {
                        rec.WipeCoinsWon = Math.Round(rec.WipeCoinsWon + amt, 2);
                        rec.LifetimeCoinsWon = Math.Round(rec.LifetimeCoinsWon + amt, 2);
                    }
                    return true;
                }
                return false;
            }

            if (grant.Kind == "xp")
            {
                if (CatExperience == null || !CatExperience.IsLoaded) return false;
                CatExperience.Call("AddXp", player.userID, grant.DoubleAmount, "gacha");
                return true;
            }

            List<Item> created = CreateGrantItems(player, grant);
            if (created == null || created.Count == 0) return false;

            // Verify all created items can fit before partially committing
            int needed = created.Count;
            if (CountAvailableSlots(player) < needed)
            {
                for (int i = 0; i < created.Count; i++) created[i]?.Remove();
                return false;
            }

            for (int i = 0; i < created.Count; i++)
            {
                Item item = created[i];
                if (item == null) continue;
                bool moved = item.MoveToContainer(player.inventory.containerMain)
                    || item.MoveToContainer(player.inventory.containerBelt);
                if (!moved)
                {
                    item.Remove();
                    // Clean up remaining items and fail cleanly
                    for (int j = i + 1; j < created.Count; j++) created[j]?.Remove();
                    return false;
                }
            }

            return true;
        }

        private int CountAvailableSlots(BasePlayer player)
        {
            if (player?.inventory == null) return 0;
            int free = 0;
            if (player.inventory.containerMain != null)
            {
                free += Math.Max(0, player.inventory.containerMain.capacity - player.inventory.containerMain.itemList.Count);
            }
            if (player.inventory.containerBelt != null)
            {
                free += Math.Max(0, player.inventory.containerBelt.capacity - player.inventory.containerBelt.itemList.Count);
            }
            return free;
        }

        private List<Item> CreateGrantItems(BasePlayer player, RewardGrantConfig grant)
        {
            var items = new List<Item>();
            int amt = Math.Max(1, grant.Amount);

            switch (grant.Kind)
            {
                case "item":
                {
                    Item item = ItemManager.CreateByName(grant.Target, amt, grant.SkinId);
                    if (item != null) items.Add(item);
                    break;
                }
                case "zao":
                {
                    if (ZaoPills == null || !ZaoPills.IsLoaded) break;
                    object obj = ZaoPills.Call("ZaoPills_CreateItem", grant.Target, amt, player);
                    if (obj is Item it) items.Add(it);
                    else
                    {
                        // Fallback for stack-1 items requested in multiples
                        for (int i = 0; i < amt; i++)
                        {
                            if (ZaoPills.Call("ZaoPills_CreateItem", grant.Target, 1, player) is Item one) items.Add(one);
                        }
                    }
                    break;
                }
                case "oilrig":
                {
                    if (OilRigWaves == null || !OilRigWaves.IsLoaded) break;
                    for (int i = 0; i < amt; i++)
                    {
                        if (OilRigWaves.Call("CreateCard", grant.Target) is Item card) items.Add(card);
                    }
                    break;
                }
                case "heli":
                {
                    if (HeliChallenge == null || !HeliChallenge.IsLoaded) break;
                    for (int i = 0; i < amt; i++)
                    {
                        if (HeliChallenge.Call("CreateSignal", grant.Target) is Item sig) items.Add(sig);
                    }
                    break;
                }
                case "tank":
                {
                    if (TankChallenge == null || !TankChallenge.IsLoaded) break;
                    for (int i = 0; i < amt; i++)
                    {
                        if (TankChallenge.Call("CreateSignal", grant.Target) is Item sig) items.Add(sig);
                    }
                    break;
                }
                case "raidme":
                {
                    if (CatRaidMe == null || !CatRaidMe.IsLoaded) break;
                    for (int i = 0; i < amt; i++)
                    {
                        if (CatRaidMe.Call("CreateFlare", grant.Target, 1, player) is Item fl) items.Add(fl);
                    }
                    break;
                }
                case "ext_recycler":
                {
                    if (ExtendedRecycler == null || !ExtendedRecycler.IsLoaded) break;
                    for (int i = 0; i < amt; i++)
                    {
                        if (ExtendedRecycler.Call("CreateShopItem", grant.Target, grant.SkinId) is Item rec) items.Add(rec);
                    }
                    break;
                }
                case "ind_recycler":
                {
                    if (CatIndustrialRecycler == null || !CatIndustrialRecycler.IsLoaded) break;
                    for (int i = 0; i < amt; i++)
                    {
                        if (CatIndustrialRecycler.Call("CreateShopItem", grant.Target, grant.SkinId) is Item rec) items.Add(rec);
                    }
                    break;
                }
                case "inf_barrel":
                {
                    if (CatInfiniteWaterBarrel == null || !CatInfiniteWaterBarrel.IsLoaded) break;
                    for (int i = 0; i < amt; i++)
                    {
                        if (CatInfiniteWaterBarrel.Call("CreateShopItem", grant.Target, grant.SkinId) is Item b) items.Add(b);
                    }
                    break;
                }
                case "buildsite":
                {
                    if (CatBuildSites == null || !CatBuildSites.IsLoaded) break;
                    for (int i = 0; i < amt; i++)
                    {
                        if (CatBuildSites.Call("CreateShopItem", grant.Target, grant.SkinId) is Item bs) items.Add(bs);
                    }
                    break;
                }
            }

            if (items.Count == 0) return items;
            // Ensure multi-item calls created all requested pieces (except stackable item/zao)
            if (grant.Kind != "item" && grant.Kind != "zao" && items.Count < amt)
            {
                for (int i = 0; i < items.Count; i++) items[i]?.Remove();
                items.Clear();
            }
            return items;
        }

        private void EnqueuePending(PlayerRecord rec, string tierId, int rarity, LocalizedText label, RewardGrantConfig grant)
        {
            if (rec.Pending.Count >= config.MaxPendingPerPlayer)
            {
                // Drop oldest only if hard safety ceiling exceeded
                rec.Pending.RemoveAt(0);
            }
            rec.Pending.Add(new PendingReward
            {
                Uid = Guid.NewGuid().ToString("N").Substring(0, 10),
                TierId = tierId,
                Rarity = rarity,
                Label = new LocalizedText(label.Zh, label.En, label.Ru),
                Grant = grant,
                CreatedUtcUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            });
        }

        private static RewardGrantConfig CloneGrant(RewardGrantConfig src)
        {
            return new RewardGrantConfig
            {
                Kind = src.Kind,
                Target = src.Target,
                SkinId = src.SkinId,
                Amount = src.Amount,
                DoubleAmount = src.DoubleAmount
            };
        }

        private void ClaimPending(BasePlayer player, UiSession session, string onlyUid)
        {
            PlayerRecord rec = GetOrCreateRecord(player);
            if (rec.Pending.Count == 0)
            {
                session.NoticeText = Msg(player, "PendingEmpty");
                session.NoticeIsError = false;
                return;
            }

            int claimed = 0;
            for (int i = rec.Pending.Count - 1; i >= 0; i--)
            {
                PendingReward p = rec.Pending[i];
                if (!string.IsNullOrEmpty(onlyUid) && p.Uid != onlyUid) continue;
                if (TryDeliverGrant(player, rec, p.Grant))
                {
                    rec.Pending.RemoveAt(i);
                    claimed++;
                    if (!string.IsNullOrEmpty(onlyUid)) break;
                }
            }

            if (claimed > 0)
            {
                MarkDirty();
                session.NoticeText = Msg(player, "ClaimResultFmt", claimed, rec.Pending.Count);
                session.NoticeIsError = false;
            }
            else
            {
                session.NoticeText = Msg(player, "ClaimNoneSpace");
                session.NoticeIsError = true;
            }
        }

        private void RecordHistory(BasePlayer player, TierConfig tier, string entryId, int rarity, bool isJackpot, double jpAmt, LocalizedText rewardName)
        {
            data.RecentWinners.Insert(0, new HistoryEntry
            {
                TimestampUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                PlayerId = player.userID,
                PlayerName = player.displayName ?? player.UserIDString,
                TierId = tier.Id,
                EntryId = entryId ?? string.Empty,
                Rarity = rarity,
                IsJackpot = isJackpot,
                JackpotAmount = jpAmt,
                RewardName = new LocalizedText(rewardName.Zh, rewardName.En, rewardName.Ru)
            });

            while (data.RecentWinners.Count > config.MaxHistoryRecords)
            {
                data.RecentWinners.RemoveAt(data.RecentWinners.Count - 1);
            }
        }

        private string PickFlavorLine(BasePlayer player, int highestRarity, bool hitJackpot)
        {
            if (hitJackpot) return Msg(player, "FlavorJackpot1");
            if (highestRarity >= RarityLegendary) return Msg(player, "FlavorLegend1");
            if (highestRarity >= RarityEpic) return Msg(player, "FlavorEpic1");
            if (highestRarity >= RarityRare) return Msg(player, "FlavorRare1");
            return UnityEngine.Random.value < 0.5f ? Msg(player, "FlavorCommon1") : Msg(player, "FlavorCommon2");
        }

        private void BroadcastLegendaries(BasePlayer winner, TierConfig tier, List<PoolEntryConfig> entries)
        {
            string playerName = winner.displayName ?? winner.UserIDString;
            foreach (var target in BasePlayer.activePlayerList)
            {
                if (target == null || !target.IsConnected) continue;
                string l = ResolveLang(target);
                string tierName = tier.Name.Get(l);
                string joined = string.Join(", ", entries.Select(e => e.Name.Get(l)));
                string prefix = Msg(target, "BroadcastPrefix");
                SendReply(target, Msg(target, "BroadcastLegendFmt", prefix, playerName, joined, tierName));
            }
        }

        private void BroadcastJackpot(BasePlayer winner, TierConfig tier, double amount)
        {
            string playerName = winner.displayName ?? winner.UserIDString;
            foreach (var target in BasePlayer.activePlayerList)
            {
                if (target == null || !target.IsConnected) continue;
                string l = ResolveLang(target);
                string tierName = tier.Name.Get(l);
                string prefix = Msg(target, "BroadcastPrefix");
                SendReply(target, Msg(target, "BroadcastJackpotFmt", prefix, playerName, amount, tierName));
            }
        }

        #endregion

        #region CUI Rendering (Gruvbox After Dark, 4:3 Safe 860x540)

        private UiSession GetOrCreateSession(ulong userId)
        {
            if (!sessions.TryGetValue(userId, out UiSession session) || session == null)
            {
                string defaultTier = config?.Tiers != null && config.Tiers.Count > 0 ? config.Tiers[0].Id : "t1";
                session = new UiSession { SelectedTierId = defaultTier };
                sessions[userId] = session;
            }
            return session;
        }

        private void OpenGachaUi(BasePlayer player)
        {
            if (!configValid || config == null || !config.Enabled)
            {
                SendReply(player, Msg(player, "ErrDisabled"));
                return;
            }
            if (dataLoadFailed || data == null)
            {
                SendReply(player, Msg(player, "ErrDataLocked"));
                return;
            }
            UiSession session = GetOrCreateSession(player.userID);
            RenderPanel(player, session);
        }

        private void CloseGachaUi(BasePlayer player)
        {
            if (player == null) return;
            CuiHelper.DestroyUi(player, PanelName);
            sessions.Remove(player.userID);
        }

        private void RenderPanel(BasePlayer player, UiSession session)
        {
            if (player == null || !player.IsConnected) return;

            PlayerRecord rec = GetOrCreateRecord(player);
            TierConfig activeTier = FindTier(session.SelectedTierId) ?? config.Tiers[0];
            session.SelectedTierId = activeTier.Id;
            string l = ResolveLang(player);
            double balance = GetPlayerBalance(player.userID);

            const int W = 860;
            const int H = 540;

            var ui = new CuiElementContainer();

            // Fullscreen dimmed backdrop
            ui.Add(new CuiPanel
            {
                CursorEnabled = true,
                Image = { Color = ColorBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, "Overlay", PanelName);

            // Click outside to close
            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "catgacha.ui close" },
                Text = { Text = "" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, PanelName);

            // Main centered 860x540 window
            string win = PanelName + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBg },
                RectTransform =
                {
                    AnchorMin = "0.5 0.5",
                    AnchorMax = "0.5 0.5",
                    OffsetMin = $"{-W / 2} {-H / 2}",
                    OffsetMax = $"{W / 2} {H / 2}"
                }
            }, PanelName, win);

            // Outer 1px Gruvbox frame
            AddBox(ui, win, ColorLine, 0, 0, W, 1);
            AddBox(ui, win, ColorLine, 0, H - 1, W, 1);
            AddBox(ui, win, ColorLine, 0, 0, 1, H);
            AddBox(ui, win, ColorLine, W - 1, 0, 1, H);

            // Top Header (h=66)
            AddBox(ui, win, ColorHeader, 1, 1, W - 2, 66);
            AddBox(ui, win, ColorGoldBright, 1, 1, W - 2, 2);
            AddBox(ui, win, ColorLine, 1, 67, W - 2, 1);

            AddText(ui, win, Msg(player, "Title"), 17, 18, 10, 260, 26, TextAnchor.MiddleLeft, ColorGoldBright, FontBold);
            AddText(ui, win, Msg(player, "Subtitle"), 10, 18, 38, 310, 18, TextAnchor.MiddleLeft, ColorMuted);

            // Server Jackpot Banner inside header (x=336..626)
            AddBox(ui, win, ColorGold, 336, 10, 290, 48);
            AddBox(ui, win, ColorGoldBright, 336, 10, 3, 48);
            AddText(ui, win, Msg(player, "JackpotLabel"), 10, 348, 13, 120, 16, TextAnchor.MiddleLeft, ColorTitle, FontBold);
            AddText(ui, win, Msg(player, "JackpotPoolFmt", data.JackpotPool), 16, 466, 11, 152, 22, TextAnchor.MiddleRight, ColorGoldBright, FontBold);
            string lastJpText = !string.IsNullOrEmpty(data.LastJackpotWinner) && data.LastJackpotAmount > 0
                ? Msg(player, "JackpotLastFmt", Truncate(data.LastJackpotWinner, 14), data.LastJackpotAmount)
                : Msg(player, "JackpotNoWinner");
            AddText(ui, win, lastJpText, 10, 348, 34, 270, 18, TextAnchor.MiddleLeft, ColorText);

            // Balance + Close button (x=638..846)
            AddBox(ui, win, ColorWell, 638, 14, 134, 38);
            AddText(ui, win, Msg(player, "BalanceFmt", balance), 11, 644, 14, 122, 38, TextAnchor.MiddleCenter, ColorGreenText, FontBold);
            AddBtn(ui, win, Msg(player, "Close"), "catgacha.ui close", 780, 14, 66, 38, ColorRed, ColorRedText, 11, FontBold);

            // Left Sidebar (x=14, y=78, w=232, h=448)
            RenderLeftSidebar(ui, win, player, session, rec, activeTier, l);

            // Right Main Panel (x=258, y=78, w=588, h=448)
            AddBox(ui, win, ColorWell, 258, 78, 588, 448);
            AddBox(ui, win, ColorLine, 258, 78, 588, 1);

            switch (session.ActiveTab)
            {
                case "odds":
                    RenderOddsTab(ui, win, player, session, activeTier, l);
                    break;
                case "pending":
                    RenderPendingTab(ui, win, player, session, rec, l);
                    break;
                case "history":
                    RenderHistoryTab(ui, win, player, rec, l);
                    break;
                default:
                    RenderDrawTab(ui, win, player, session, rec, activeTier, l);
                    break;
            }

            CuiHelper.DestroyUi(player, PanelName);
            CuiHelper.AddUi(player, ui);
        }

        private void RenderLeftSidebar(CuiElementContainer ui, string win, BasePlayer player, UiSession session, PlayerRecord rec, TierConfig activeTier, string l)
        {
            int x = 14;
            int y = 78;
            int w = 232;

            // 3 Tier Cards
            for (int i = 0; i < config.Tiers.Count && i < 3; i++)
            {
                TierConfig tier = config.Tiers[i];
                bool selected = tier.Id == activeTier.Id;
                int cardH = 98;
                int cy = y + i * (cardH + 8);

                string bg = selected ? ColorCardActive : ColorCard;
                string accent = i == 0 ? ColorBlueText : (i == 1 ? ColorPurpleText : ColorGoldBright);

                AddBox(ui, win, bg, x, cy, w, cardH);
                AddBox(ui, win, selected ? accent : ColorLine, x, cy, 4, cardH);

                AddText(ui, win, tier.Name.Get(l), 13, x + 12, cy + 7, w - 20, 20, TextAnchor.MiddleLeft, selected ? ColorGoldBright : ColorTitle, FontBold);
                double tenPrice = Math.Round(tier.SinglePrice * 10 * tier.TenPullDiscount, 2);
                AddText(ui, win, Msg(player, "TierPriceFmt", tier.SinglePrice, tenPrice), 10, x + 12, cy + 29, w - 20, 16, TextAnchor.MiddleLeft, ColorGreenText);

                int used = GetDailyUsed(rec, tier.Id);
                string quotaText;
                string quotaColor;
                if (used >= tier.DailyHardLimit)
                {
                    quotaText = Msg(player, "TierQuotaCap");
                    quotaColor = ColorRedText;
                }
                else if (used >= tier.DailySoftLimit)
                {
                    int taxPct = Mathf.RoundToInt((float)((tier.OverSoftLimitPriceMultiplier - 1.0) * 100.0));
                    int left = tier.DailyHardLimit - used;
                    quotaText = Msg(player, "TierQuotaTax", taxPct, left, tier.DailyHardLimit - tier.DailySoftLimit);
                    quotaColor = ColorNotice;
                }
                else
                {
                    quotaText = Msg(player, "TierQuotaNormal", tier.DailySoftLimit - used, tier.DailySoftLimit);
                    quotaColor = ColorText;
                }
                AddText(ui, win, quotaText, 10, x + 12, cy + 48, w - 20, 16, TextAnchor.MiddleLeft, quotaColor);

                int pity = GetPityCount(rec, tier.Id);
                string pityRarityName = RarityLabel(player, tier.PityMinRarity);
                AddText(ui, win, Msg(player, "TierPityFmt", pity, tier.PityThreshold, pityRarityName), 10, x + 12, cy + 66, w - 20, 16, TextAnchor.MiddleLeft, ColorMuted);

                // Pity progress bar
                float ratio = Mathf.Clamp01((float)pity / Math.Max(1, tier.PityThreshold));
                AddBox(ui, win, ColorWell, x + 12, cy + 85, w - 24, 5);
                if (ratio > 0.01f)
                {
                    AddBox(ui, win, accent, x + 12, cy + 85, Math.Max(4, Mathf.RoundToInt((w - 24) * ratio)), 5);
                }

                // Invisible full-card button to select tier
                AddBtn(ui, win, "", $"catgacha.ui tier {tier.Id}", x, cy, w, cardH, "0 0 0 0", "0 0 0 0", 1);
            }

            // Navigation Tabs at bottom left (y=396..526, 2x2 grid)
            int tabY = 398;
            int tabW = 112;
            int tabH = 56;
            int pendingCount = rec.Pending.Count;

            AddTabBtn(ui, win, Msg(player, "TabDraw"), "catgacha.ui tab draw", session.ActiveTab == "draw", x, tabY, tabW, tabH);
            AddTabBtn(ui, win, Msg(player, "TabOdds"), "catgacha.ui tab odds", session.ActiveTab == "odds", x + tabW + 8, tabY, tabW, tabH);
            AddTabBtn(ui, win, Msg(player, "TabPending", pendingCount), "catgacha.ui tab pending", session.ActiveTab == "pending", x, tabY + tabH + 8, tabW, tabH, pendingCount > 0);
            AddTabBtn(ui, win, Msg(player, "TabHistory"), "catgacha.ui tab history", session.ActiveTab == "history", x + tabW + 8, tabY + tabH + 8, tabW, tabH);
        }

        private void AddTabBtn(CuiElementContainer ui, string parent, string label, string cmd, bool active, int x, int y, int w, int h, bool highlight = false)
        {
            string bg = active ? ColorGold : (highlight ? ColorGreen : ColorBtn);
            string fg = active ? ColorGoldBright : (highlight ? ColorGreenText : ColorTitle);
            AddBtn(ui, parent, label, cmd, x, y, w, h, bg, fg, 12, active ? FontBold : FontRegular);
        }

        private void RenderDrawTab(CuiElementContainer ui, string win, BasePlayer player, UiSession session, PlayerRecord rec, TierConfig tier, string l)
        {
            int rx = 270;
            int rw = 564;

            // Tier title + tagline bar
            AddText(ui, win, tier.Name.Get(l), 15, rx, 86, 220, 24, TextAnchor.MiddleLeft, ColorGoldBright, FontBold);
            AddText(ui, win, tier.Tagline.Get(l), 10, rx + 220, 88, rw - 220, 20, TextAnchor.MiddleRight, ColorMuted);
            AddBox(ui, win, ColorLine, rx, 114, rw, 1);

            bool showResults = session.LastResults != null && session.LastResults.Count > 0 && session.LastDrawTierId == tier.Id;

            if (showResults)
            {
                // Jackpot win banner or Result heading
                if (session.LastJackpotWon > 0.0)
                {
                    AddBox(ui, win, ColorGold, rx, 122, rw, 28);
                    AddText(ui, win, Msg(player, "JackpotBannerFmt", session.LastJackpotWon), 12, rx + 8, 122, rw - 16, 28, TextAnchor.MiddleCenter, ColorGoldBright, FontBold);
                }
                else
                {
                    AddText(ui, win, Msg(player, "ResultHeadFmt", session.LastCostPaid), 11, rx, 124, rw - 88, 22, TextAnchor.MiddleLeft, ColorTitle, FontBold);
                    AddBtn(ui, win, Msg(player, "BtnRules"), "catgacha.ui clearresult", rx + rw - 82, 122, 82, 24, ColorBtn, ColorMuted, 10);
                }

                if (session.LastResults.Count == 1)
                {
                    DrawOutcome o = session.LastResults[0];
                    RenderSingleResultCard(ui, win, player, o, rx + 82, 156, 400, 222, l);
                }
                else
                {
                    // 2 rows x 5 cols grid
                    int cols = 5;
                    int gap = 6;
                    int cw = (rw - gap * (cols - 1)) / cols;
                    int ch = 110;
                    int startY = 150;
                    for (int i = 0; i < session.LastResults.Count && i < 10; i++)
                    {
                        int col = i % cols;
                        int row = i / cols;
                        int cx = rx + col * (cw + gap);
                        int cy = startY + row * (ch + 6);
                        RenderGridResultCard(ui, win, player, session.LastResults[i], cx, cy, cw, ch, l);
                    }
                }
            }
            else
            {
                // Featured Rewards Showcase + Transparent Rules
                AddText(ui, win, Msg(player, "DrawOverviewHead"), 11, rx, 120, rw, 20, TextAnchor.MiddleLeft, ColorTitle, FontBold);

                // Top 4 legendary/epic preview cards
                var featured = tier.Pool
                    .Where(e => e.Rarity >= RarityEpic)
                    .OrderByDescending(e => e.Rarity)
                    .ThenBy(e => e.Weight)
                    .Take(4)
                    .ToList();

                int fGap = 8;
                int fw = (rw - fGap * 3) / 4;
                int fy = 144;
                int fh = 112;
                for (int i = 0; i < featured.Count; i++)
                {
                    PoolEntryConfig e = featured[i];
                    int fx = rx + i * (fw + fGap);
                    string rCol = RarityColor(e.Rarity);
                    string rBg = RarityBgColor(e.Rarity);
                    AddBox(ui, win, rBg, fx, fy, fw, fh);
                    AddBox(ui, win, rCol, fx, fy, fw, 3);
                    AddText(ui, win, RarityLabel(player, e.Rarity), 9, fx + 4, fy + 5, fw - 8, 14, TextAnchor.MiddleCenter, rCol, FontBold);

                    int iconFrameX = fx + (fw - 46) / 2;
                    AddBox(ui, win, ColorWell, iconFrameX, fy + 22, 46, 46);
                    if (e.Grants != null && e.Grants.Count > 0)
                    {
                        AddGrantIcon(ui, win, e.Grants[0], iconFrameX + 3, fy + 25, 40, 40);
                    }

                    AddText(ui, win, e.Name.Get(l), 10, fx + 5, fy + 70, fw - 10, 38, TextAnchor.MiddleCenter, ColorTitle);
                }

                // Rules box
                AddBox(ui, win, ColorCard, rx, 264, rw, 118);
                AddBox(ui, win, ColorLine, rx, 264, 3, 118);
                int taxPct = Mathf.RoundToInt((float)((tier.OverSoftLimitPriceMultiplier - 1.0) * 100.0));
                AddText(ui, win, "• " + Msg(player, "RuleTenPull", RarityLabel(player, tier.TenPullMinRarity)), 11, rx + 12, 270, rw - 24, 24, TextAnchor.MiddleLeft, ColorText);
                AddText(ui, win, "• " + Msg(player, "RuleSoftCap", tier.DailySoftLimit, taxPct, tier.DailyHardLimit), 11, rx + 12, 297, rw - 24, 24, TextAnchor.MiddleLeft, ColorText);
                AddText(ui, win, "• " + Msg(player, "RuleJackpot", tier.JackpotContributionRate * 100.0, tier.JackpotPayoutRatio * 100.0, tier.JackpotChance * 100.0), 11, rx + 12, 324, rw - 24, 26, TextAnchor.MiddleLeft, ColorGoldBright);
                AddText(ui, win, "• " + Msg(player, "RulePity", tier.PityThreshold, RarityLabel(player, tier.PityMinRarity)), 11, rx + 12, 353, rw - 24, 24, TextAnchor.MiddleLeft, ColorMuted);
            }

            // Flavor or Notice Strip (y=390..418)
            string stripText = !string.IsNullOrEmpty(session.NoticeText) ? session.NoticeText : session.FlavorLine;
            string stripColor = session.NoticeIsError ? ColorRedText : (!string.IsNullOrEmpty(session.NoticeText) ? ColorNotice : ColorMuted);
            if (!string.IsNullOrEmpty(stripText))
            {
                AddBox(ui, win, ColorCard, rx, 390, rw, 28);
                AddText(ui, win, stripText, 11, rx + 10, 390, rw - 20, 28, TextAnchor.MiddleCenter, stripColor);
            }

            // Bottom Draw Buttons (y=430..510)
            int used = GetDailyUsed(rec, tier.Id);
            int remaining = Math.Max(0, tier.DailyHardLimit - used);

            int btnW = (rw - 14) / 2;
            int btnY = 432;
            int btnH = 76;

            if (remaining <= 0)
            {
                AddBtn(ui, win, Msg(player, "BtnCapReached"), "", rx, btnY, btnW, btnH, ColorBtnMuted, ColorMuted, 13, FontBold);
                AddBtn(ui, win, Msg(player, "BtnCapReached"), "", rx + btnW + 14, btnY, btnW, btnH, ColorBtnMuted, ColorMuted, 13, FontBold);
            }
            else
            {
                double cost1 = CalculateDrawCost(tier, used, 1, out bool tax1, out _);
                string lbl1 = tax1 ? Msg(player, "BtnDraw1Tax", cost1) : Msg(player, "BtnDraw1", cost1);
                AddBtn(ui, win, lbl1, $"catgacha.ui draw {tier.Id} 1", rx, btnY, btnW, btnH,
                    tax1 ? ColorPurple : ColorBlue, tax1 ? ColorNotice : ColorBlueText, 14, FontBold);

                if (remaining < 10)
                {
                    AddBtn(ui, win, Msg(player, "BtnDraw10Need10"), "", rx + btnW + 14, btnY, btnW, btnH, ColorBtnMuted, ColorMuted, 12, FontBold);
                }
                else
                {
                    double cost10 = CalculateDrawCost(tier, used, 10, out bool tax10, out _);
                    string lbl10 = tax10 ? Msg(player, "BtnDraw10Tax", cost10) : Msg(player, "BtnDraw10", cost10);
                    AddBtn(ui, win, lbl10, $"catgacha.ui draw {tier.Id} 10", rx + btnW + 14, btnY, btnW, btnH,
                        tax10 ? ColorPurple : ColorGold, tax10 ? ColorNotice : ColorGoldBright, 14, FontBold);
                }
            }
        }

        private void RenderSingleResultCard(CuiElementContainer ui, string win, BasePlayer player, DrawOutcome o, int x, int y, int w, int h, string l)
        {
            string rCol = RarityColor(o.Rarity);
            string rBg = RarityBgColor(o.Rarity);
            AddBox(ui, win, rBg, x, y, w, h);
            AddBox(ui, win, rCol, x, y, w, 4);
            AddBox(ui, win, rCol, x, y + h - 2, w, 2);

            AddText(ui, win, RarityLabel(player, o.Rarity), 13, x + 12, y + 12, w - 24, 22, TextAnchor.MiddleCenter, rCol, FontBold);

            int frameSize = 84;
            int fx = x + (w - frameSize) / 2;
            int fy = y + 40;
            AddBox(ui, win, rCol, fx, fy, frameSize, frameSize);
            AddBox(ui, win, ColorWell, fx + 2, fy + 2, frameSize - 4, frameSize - 4);
            if (o.PrimaryGrant != null)
            {
                AddGrantIcon(ui, win, o.PrimaryGrant, fx + 6, fy + 6, frameSize - 12, frameSize - 12);
            }

            AddText(ui, win, o.Name.Get(l), 16, x + 16, y + 132, w - 32, 48, TextAnchor.MiddleCenter, ColorTitle, FontBold);

            string tags = BuildOutcomeTags(player, o);
            if (!string.IsNullOrEmpty(tags))
            {
                AddText(ui, win, tags, 11, x + 12, y + 184, w - 24, 24, TextAnchor.MiddleCenter, ColorNotice);
            }
        }

        private void RenderGridResultCard(CuiElementContainer ui, string win, BasePlayer player, DrawOutcome o, int x, int y, int w, int h, string l)
        {
            string rCol = RarityColor(o.Rarity);
            string rBg = RarityBgColor(o.Rarity);
            AddBox(ui, win, rBg, x, y, w, h);
            AddBox(ui, win, rCol, x, y, w, 3);

            AddText(ui, win, RarityLabel(player, o.Rarity), 8, x + 4, y + 4, w - 8, 13, TextAnchor.MiddleCenter, rCol, FontBold);

            int frameSize = 44;
            int fx = x + (w - frameSize) / 2;
            int fy = y + 19;
            AddBox(ui, win, ColorWell, fx, fy, frameSize, frameSize);
            if (o.PrimaryGrant != null)
            {
                AddGrantIcon(ui, win, o.PrimaryGrant, fx + 3, fy + 3, frameSize - 6, frameSize - 6);
            }

            AddText(ui, win, o.Name.Get(l), 9, x + 4, y + 64, w - 8, 30, TextAnchor.MiddleCenter, ColorTitle);

            string tags = BuildOutcomeTags(player, o);
            if (!string.IsNullOrEmpty(tags))
            {
                AddText(ui, win, tags, 8, x + 4, y + 93, w - 8, 14, TextAnchor.MiddleCenter, ColorNotice);
            }
        }

        private string BuildOutcomeTags(BasePlayer player, DrawOutcome o)
        {
            var list = new List<string>();
            if (o.HitPity) list.Add(Msg(player, "ResultPityTag"));
            if (o.HitTenGuarantee) list.Add(Msg(player, "ResultGuaranteeTag"));
            if (o.StoredPending) list.Add(Msg(player, "ResultPendingTag"));
            return string.Join(" ", list);
        }

        private void RenderOddsTab(CuiElementContainer ui, string win, BasePlayer player, UiSession session, TierConfig tier, string l)
        {
            int rx = 270;
            int rw = 564;

            List<PoolEntryConfig> activePool = GetAvailableEntries(tier)
                .OrderByDescending(e => e.Rarity)
                .ThenBy(e => e.Weight)
                .ToList();
            double totalWeight = activePool.Sum(e => e.Weight);

            const int perPage = 9;
            int totalPages = Math.Max(1, (activePool.Count + perPage - 1) / perPage);
            int page = Mathf.Clamp(session.OddsPage, 0, totalPages - 1);
            session.OddsPage = page;

            AddText(ui, win, Msg(player, "OddsHeadFmt", tier.Name.Get(l), page + 1, totalPages), 14, rx, 88, rw, 24, TextAnchor.MiddleLeft, ColorGoldBright, FontBold);
            AddBox(ui, win, ColorLine, rx, 116, rw, 1);

            int start = page * perPage;
            int rowH = 34;
            for (int i = 0; i < perPage && start + i < activePool.Count; i++)
            {
                PoolEntryConfig e = activePool[start + i];
                int ry = 124 + i * (rowH + 4);
                string rCol = RarityColor(e.Rarity);
                string rBg = RarityBgColor(e.Rarity);
                double pct = totalWeight > 0 ? (e.Weight / totalWeight) * 100.0 : 0.0;

                AddBox(ui, win, i % 2 == 0 ? ColorCard : ColorHeader, rx, ry, rw, rowH);
                AddBox(ui, win, rCol, rx, ry, 4, rowH);
                AddBox(ui, win, rBg, rx + 10, ry + 6, 64, rowH - 12);
                AddText(ui, win, RarityLabel(player, e.Rarity), 10, rx + 10, ry + 6, 64, rowH - 12, TextAnchor.MiddleCenter, rCol, FontBold);
                AddBox(ui, win, ColorWell, rx + 80, ry + 3, 28, 28);
                if (e.Grants != null && e.Grants.Count > 0)
                {
                    AddGrantIcon(ui, win, e.Grants[0], rx + 82, ry + 5, 24, 24);
                }
                AddText(ui, win, e.Name.Get(l), 12, rx + 116, ry, rw - 202, rowH, TextAnchor.MiddleLeft, ColorTitle);
                AddText(ui, win, $"{pct:0.##}%", 12, rx + rw - 82, ry, 72, rowH, TextAnchor.MiddleRight, rCol, FontBold);
            }

            // Pagination
            int py = 476;
            if (page > 0)
            {
                AddBtn(ui, win, Msg(player, "PrevPage"), $"catgacha.ui oddspage {page - 1}", rx, py, 110, 34, ColorBtn, ColorTitle, 11);
            }
            if (page < totalPages - 1)
            {
                AddBtn(ui, win, Msg(player, "NextPage"), $"catgacha.ui oddspage {page + 1}", rx + rw - 110, py, 110, 34, ColorBtn, ColorTitle, 11);
            }
        }

        private void RenderPendingTab(CuiElementContainer ui, string win, BasePlayer player, UiSession session, PlayerRecord rec, string l)
        {
            int rx = 270;
            int rw = 564;

            AddText(ui, win, Msg(player, "PendingHeadFmt", rec.Pending.Count), 14, rx, 88, 380, 24, TextAnchor.MiddleLeft, ColorGoldBright, FontBold);
            if (rec.Pending.Count > 0)
            {
                AddBtn(ui, win, Msg(player, "BtnClaimAll"), "catgacha.ui claimall", rx + rw - 140, 84, 140, 30, ColorGreen, ColorGreenText, 11, FontBold);
            }
            AddBox(ui, win, ColorLine, rx, 118, rw, 1);

            if (!string.IsNullOrEmpty(session.NoticeText))
            {
                AddBox(ui, win, ColorCard, rx, 124, rw, 24);
                AddText(ui, win, session.NoticeText, 10, rx + 8, 124, rw - 16, 24, TextAnchor.MiddleCenter, session.NoticeIsError ? ColorRedText : ColorGreenText);
            }

            if (rec.Pending.Count == 0)
            {
                AddText(ui, win, Msg(player, "PendingEmpty"), 12, rx + 20, 230, rw - 40, 40, TextAnchor.MiddleCenter, ColorMuted);
                return;
            }

            const int perPage = 8;
            int totalPages = Math.Max(1, (rec.Pending.Count + perPage - 1) / perPage);
            int page = Mathf.Clamp(session.PendingPage, 0, totalPages - 1);
            session.PendingPage = page;

            int startY = string.IsNullOrEmpty(session.NoticeText) ? 126 : 154;
            int start = page * perPage;
            int rowH = 34;
            for (int i = 0; i < perPage && start + i < rec.Pending.Count; i++)
            {
                PendingReward item = rec.Pending[start + i];
                int ry = startY + i * (rowH + 4);
                string rCol = RarityColor(item.Rarity);
                AddBox(ui, win, ColorCard, rx, ry, rw, rowH);
                AddBox(ui, win, rCol, rx, ry, 4, rowH);
                AddBox(ui, win, ColorWell, rx + 10, ry + 3, 28, 28);
                if (item.Grant != null)
                {
                    AddGrantIcon(ui, win, item.Grant, rx + 12, ry + 5, 24, 24);
                }
                AddText(ui, win, RarityLabel(player, item.Rarity), 10, rx + 44, ry, 62, rowH, TextAnchor.MiddleLeft, rCol, FontBold);
                AddText(ui, win, item.Label.Get(l), 11, rx + 110, ry, rw - 202, rowH, TextAnchor.MiddleLeft, ColorTitle);
                AddBtn(ui, win, Msg(player, "BtnClaimOne"), $"catgacha.ui claimone {item.Uid}", rx + rw - 84, ry + 4, 76, rowH - 8, ColorGreen, ColorGreenText, 10, FontBold);
            }

            int py = 476;
            if (page > 0)
            {
                AddBtn(ui, win, Msg(player, "PrevPage"), $"catgacha.ui pendingpage {page - 1}", rx, py, 110, 34, ColorBtn, ColorTitle, 11);
            }
            if (page < totalPages - 1)
            {
                AddBtn(ui, win, Msg(player, "NextPage"), $"catgacha.ui pendingpage {page + 1}", rx + rw - 110, py, 110, 34, ColorBtn, ColorTitle, 11);
            }
        }

        private void RenderHistoryTab(CuiElementContainer ui, string win, BasePlayer player, PlayerRecord rec, string l)
        {
            int rx = 270;
            int rw = 564;

            AddText(ui, win, Msg(player, "HistoryHead"), 14, rx, 88, rw, 24, TextAnchor.MiddleLeft, ColorGoldBright, FontBold);
            AddBox(ui, win, ColorLine, rx, 116, rw, 1);

            if (data.RecentWinners.Count == 0)
            {
                AddText(ui, win, Msg(player, "HistoryEmpty"), 12, rx + 20, 220, rw - 40, 40, TextAnchor.MiddleCenter, ColorMuted);
            }
            else
            {
                int maxRows = 10;
                int rowH = 30;
                for (int i = 0; i < data.RecentWinners.Count && i < maxRows; i++)
                {
                    HistoryEntry h = data.RecentWinners[i];
                    int ry = 124 + i * (rowH + 3);
                    string col = h.IsJackpot ? ColorGoldBright : ColorRarityLegend;
                    TierConfig t = FindTier(h.TierId);
                    string tName = t != null ? t.Name.Get(l) : h.TierId;

                    AddBox(ui, win, h.IsJackpot ? ColorGold : (i % 2 == 0 ? ColorCard : ColorHeader), rx, ry, rw, rowH);
                    AddBox(ui, win, col, rx, ry, 3, rowH);

                    AddBox(ui, win, ColorWell, rx + 8, ry + 3, 24, 24);
                    RewardGrantConfig hGrant = ResolveHistoryGrant(h, t);
                    if (hGrant != null)
                    {
                        AddGrantIcon(ui, win, hGrant, rx + 10, ry + 5, 20, 20);
                    }

                    AddText(ui, win, Truncate(h.PlayerName, 15), 11, rx + 38, ry, 118, rowH, TextAnchor.MiddleLeft, ColorTitle, FontBold);
                    AddText(ui, win, tName, 10, rx + 160, ry, 100, rowH, TextAnchor.MiddleLeft, ColorPurpleText);
                    AddText(ui, win, h.RewardName.Get(l), 11, rx + 264, ry, rw - 274, rowH, TextAnchor.MiddleRight, col, h.IsJackpot ? FontBold : FontRegular);
                }
            }

            // Personal Stats Footer Box (y=460..514)
            AddBox(ui, win, ColorCard, rx, 460, rw, 54);
            AddBox(ui, win, ColorGreenText, rx, 460, 3, 54);
            AddText(ui, win, Msg(player, "MyStatsHead"), 10, rx + 12, 464, rw - 24, 18, TextAnchor.MiddleLeft, ColorGreenText, FontBold);
            AddText(ui, win, Msg(player, "MyStatsBodyFmt",
                rec.WipeDraws, rec.LifetimeDraws,
                rec.WipeSpent, rec.LifetimeSpent,
                rec.WipeCoinsWon, rec.LifetimeCoinsWon,
                rec.WipeLegendaries, rec.LifetimeLegendaries,
                rec.WipeJackpots, rec.LifetimeJackpots),
                10, rx + 12, 486, rw - 24, 22, TextAnchor.MiddleLeft, ColorText);
        }

        private string RarityLabel(BasePlayer player, int rarity)
        {
            switch (rarity)
            {
                case RarityRare: return Msg(player, "Rarity1");
                case RarityEpic: return Msg(player, "Rarity2");
                case RarityLegendary: return Msg(player, "Rarity3");
                default: return Msg(player, "Rarity0");
            }
        }

        private static string RarityColor(int rarity)
        {
            switch (rarity)
            {
                case RarityRare: return ColorRarityRare;
                case RarityEpic: return ColorRarityEpic;
                case RarityLegendary: return ColorRarityLegend;
                default: return ColorRarityCommon;
            }
        }

        private static string RarityBgColor(int rarity)
        {
            switch (rarity)
            {
                case RarityRare: return ColorRarityRareBg;
                case RarityEpic: return ColorRarityEpicBg;
                case RarityLegendary: return ColorRarityLegendBg;
                default: return ColorRarityCommonBg;
            }
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? string.Empty;
            return s.Substring(0, max - 1) + "…";
        }

        private RewardGrantConfig ResolveHistoryGrant(HistoryEntry h, TierConfig tier)
        {
            if (h == null) return null;
            if (h.IsJackpot) return MakeGrant("coins", "", 1, 0UL, h.JackpotAmount);
            if (tier?.Pool != null && !string.IsNullOrEmpty(h.EntryId))
            {
                for (int i = 0; i < tier.Pool.Count; i++)
                {
                    if (string.Equals(tier.Pool[i].Id, h.EntryId, StringComparison.OrdinalIgnoreCase)
                        && tier.Pool[i].Grants != null && tier.Pool[i].Grants.Count > 0)
                    {
                        return tier.Pool[i].Grants[0];
                    }
                }
            }
            return MakeGrant("coins", "", 1, 0UL, 1.0);
        }

        private ResolvedIcon ResolveGrantIcon(RewardGrantConfig grant)
        {
            if (grant == null) return null;
            string cacheKey = $"{grant.Kind}|{grant.Target}|{grant.SkinId}";
            if (iconCache.TryGetValue(cacheKey, out ResolvedIcon cached) && cached != null)
            {
                return cached;
            }

            ResolvedIcon icon = null;
            bool shouldCache = true;

            if (grant.Kind == "coins")
            {
                ItemDefinition def = ItemManager.FindItemDefinition(config.CoinIconShortname) ?? ItemManager.FindItemDefinition("scrap");
                if (def != null) icon = new ResolvedIcon { ItemId = def.itemid, SkinId = 0UL };
            }
            else if (grant.Kind == "xp")
            {
                ItemDefinition def = ItemManager.FindItemDefinition(config.XpIconShortname) ?? ItemManager.FindItemDefinition("researchpaper");
                if (def != null) icon = new ResolvedIcon { ItemId = def.itemid, SkinId = 0UL };
            }
            else if (grant.Kind == "item")
            {
                ItemDefinition def = ItemManager.FindItemDefinition(grant.Target);
                if (def != null)
                {
                    string png = grant.SkinId != 0UL && ServerItemIcons?.IsLoaded == true
                        ? ServerItemIcons.Call<string>("GetIcon", grant.Target, grant.SkinId)
                        : null;
                    icon = new ResolvedIcon { Png = png ?? string.Empty, ItemId = def.itemid, SkinId = grant.SkinId };
                }
            }
            else
            {
                Item sample = CreateSingleItemForIcon(grant);
                if (sample != null)
                {
                    try
                    {
                        string png = string.Empty;
                        if (sample.iconImageId != 0)
                        {
                            png = sample.iconImageId.ToString(CultureInfo.InvariantCulture);
                        }
                        else if (sample.skin != 0UL && sample.info != null && ServerItemIcons?.IsLoaded == true)
                        {
                            png = ServerItemIcons.Call<string>("GetIcon", sample.info.shortname, sample.skin) ?? string.Empty;
                        }

                        // Only preserve SkinId on fallback CuiImageComponent for real Steam Workshop skins (e.g. ExtendedRecycler)
                        ulong fallbackSkin = grant.Kind == "ext_recycler" ? sample.skin : 0UL;
                        icon = new ResolvedIcon
                        {
                            Png = png,
                            ItemId = sample.info != null ? sample.info.itemid : 0,
                            SkinId = fallbackSkin
                        };

                        // If ServerItemIcons is loaded but still importing PNGs asynchronously, retry next render until ready
                        if (string.IsNullOrEmpty(png) && sample.skin != 0UL
                            && (grant.Kind == "oilrig" || grant.Kind == "heli" || grant.Kind == "tank"
                                || grant.Kind == "ind_recycler" || grant.Kind == "buildsite"))
                        {
                            shouldCache = false;
                        }
                    }
                    finally
                    {
                        sample.Remove();
                    }
                }
                else
                {
                    shouldCache = false;
                }
            }

            if (icon != null && icon.Valid && shouldCache)
            {
                iconCache[cacheKey] = icon;
            }
            return icon;
        }

        private Item CreateSingleItemForIcon(RewardGrantConfig grant)
        {
            if (grant == null) return null;
            switch (grant.Kind)
            {
                case "zao":
                    return ZaoPills?.IsLoaded == true ? ZaoPills.Call("ZaoPills_CreateItem", grant.Target, 1, null) as Item : null;
                case "oilrig":
                    return OilRigWaves?.IsLoaded == true ? OilRigWaves.Call("CreateCard", grant.Target) as Item : null;
                case "heli":
                    return HeliChallenge?.IsLoaded == true ? HeliChallenge.Call("CreateSignal", grant.Target) as Item : null;
                case "tank":
                    return TankChallenge?.IsLoaded == true ? TankChallenge.Call("CreateSignal", grant.Target) as Item : null;
                case "raidme":
                    return CatRaidMe?.IsLoaded == true ? CatRaidMe.Call("CreateFlare", grant.Target, 1, null) as Item : null;
                case "ext_recycler":
                    return ExtendedRecycler?.IsLoaded == true ? ExtendedRecycler.Call("CreateShopItem", grant.Target, grant.SkinId) as Item : null;
                case "ind_recycler":
                    return CatIndustrialRecycler?.IsLoaded == true ? CatIndustrialRecycler.Call("CreateShopItem", grant.Target, grant.SkinId) as Item : null;
                case "inf_barrel":
                    return CatInfiniteWaterBarrel?.IsLoaded == true ? CatInfiniteWaterBarrel.Call("CreateShopItem", grant.Target, grant.SkinId) as Item : null;
                case "buildsite":
                    return CatBuildSites?.IsLoaded == true ? CatBuildSites.Call("CreateShopItem", grant.Target, grant.SkinId) as Item : null;
                default:
                    return null;
            }
        }

        private void AddGrantIcon(CuiElementContainer ui, string parent, RewardGrantConfig grant, int x, int y, int w, int h)
        {
            ResolvedIcon icon = ResolveGrantIcon(grant);
            if (icon == null || !icon.Valid) return;

            CalcAnchors(x, y, w, h, 860, 540, out string min, out string max);
            if (!string.IsNullOrEmpty(icon.Png))
            {
                ui.Add(new CuiElement
                {
                    Parent = parent,
                    Components =
                    {
                        new CuiRawImageComponent { Png = icon.Png, Color = "1 1 1 1" },
                        new CuiRectTransformComponent { AnchorMin = min, AnchorMax = max }
                    }
                });
            }
            else if (icon.ItemId != 0)
            {
                ui.Add(new CuiElement
                {
                    Parent = parent,
                    Components =
                    {
                        new CuiImageComponent { ItemId = icon.ItemId, SkinId = icon.SkinId, Color = "1 1 1 1" },
                        new CuiRectTransformComponent { AnchorMin = min, AnchorMax = max }
                    }
                });
            }
        }

        private static void CalcAnchors(int x, int y, int w, int h, int parentW, int parentH, out string min, out string max)
        {
            float xMin = (float)x / parentW;
            float xMax = (float)(x + w) / parentW;
            float yMax = 1f - (float)y / parentH;
            float yMin = 1f - (float)(y + h) / parentH;
            min = $"{xMin:0.####} {yMin:0.####}";
            max = $"{xMax:0.####} {yMax:0.####}";
        }

        private static void AddBox(CuiElementContainer ui, string parent, string color, int x, int y, int w, int h)
        {
            CalcAnchors(x, y, w, h, 860, 540, out string min, out string max);
            ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = min, AnchorMax = max }
            }, parent);
        }

        private static void AddText(CuiElementContainer ui, string parent, string text, int size, int x, int y, int w, int h,
            TextAnchor align, string color, string font = FontRegular)
        {
            CalcAnchors(x, y, w, h, 860, 540, out string min, out string max);
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = align, Color = color, Font = font },
                RectTransform = { AnchorMin = min, AnchorMax = max }
            }, parent);
        }

        private static void AddBtn(CuiElementContainer ui, string parent, string text, string cmd, int x, int y, int w, int h,
            string bg, string fg, int size, string font = FontRegular)
        {
            CalcAnchors(x, y, w, h, 860, 540, out string min, out string max);
            ui.Add(new CuiButton
            {
                Button = { Color = bg, Command = cmd },
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter, Color = fg, Font = font },
                RectTransform = { AnchorMin = min, AnchorMax = max }
            }, parent);
        }

        #endregion
    }
}
