using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Cat Orders", "OWALabuy", "1.1.0")]
    [Description("Ministry of Plenty agricultural combo orders with native Rust item names/icons, daily milestone raffle, and 1-coin canteen leftover blind box.")]
    public sealed class CatOrders : RustPlugin
    {
        private const string PermAdmin = "catorders.admin";
        private const string PanelName = "CatOrders.Panel";
        private const string UiActionCmd = "catorders.ui";

        // Native Rust UI palette matching ServerMenu & CatPrivileges
        private const string BlurBackdrop = "assets/content/ui/uibackgroundblur-ingamemenu.mat";
        private const string BlurPanel = "assets/content/ui/uibackgroundblur.mat";

        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string ColorBackdrop = "0.078 0.082 0.086 0.84";
        private const string ColorBg = "0.114 0.125 0.129 0.99";
        private const string ColorHeader = "0.090 0.094 0.098 1";
        private const string ColorCard = "0.157 0.157 0.157 1";
        private const string ColorWell = "0.090 0.094 0.098 1";
        private const string ColorLine = "0.314 0.286 0.271 1";

        private const string ColorGreen = "0.259 0.302 0.102 1";
        private const string ColorGreenText = "0.722 0.733 0.149 1";
        private const string ColorBlue = "0.133 0.227 0.235 1";
        private const string ColorBlueText = "0.557 0.753 0.486 1";
        private const string ColorGold = "0.290 0.220 0.090 1";
        private const string ColorGoldBar = "0.980 0.741 0.184 1";
        private const string ColorGoldText = "0.980 0.741 0.184 1";
        private const string ColorCrimson = "0.800 0.141 0.114 1";
        private const string ColorCrimsonText = "0.922 0.859 0.698 1";
        private const string ColorBtn = "0.196 0.188 0.184 1";
        private const string ColorBtnDisabled = "0.145 0.141 0.137 0.95";

        private const string ColorTitle = "0.922 0.859 0.698 1";
        private const string ColorText = "0.835 0.769 0.631 1";
        private const string ColorMuted = "0.659 0.600 0.518 1";
        private const string ColorNotice = "0.996 0.502 0.098 1";

        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin ZaoPills;
        [PluginReference] private Plugin HeliChallenge;
        [PluginReference] private Plugin TankChallenge;

        private PluginConfig settings;
        private StoreData store;
        private bool dataDirty;
        private bool dataLoadFailed;
        private bool configLoadFailed;
        private Timer saveTimer;
        private Timer debounceSaveTimer;

        private readonly Dictionary<string, CatalogItemConfig> catalogByShortname = new Dictionary<string, CatalogItemConfig>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> officialNameCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, OrderFlavorConfig> flavorById = new Dictionary<string, OrderFlavorConfig>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, UiSession> sessions = new Dictionary<ulong, UiSession>();
        private readonly Dictionary<ulong, float> actionCooldown = new Dictionary<ulong, float>();

        #region Config & Data Models

        private sealed class PluginConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Daily shared order limit across all 3 tiers")]
            public int DailyOrderLimit = 20;

            [JsonProperty("Daily free rerolls")]
            public int DailyFreeRerolls = 5;

            [JsonProperty("Paid reroll cost in CatCoins after free rerolls")]
            public double PaidRerollCost = 1.0;

            [JsonProperty("Daily reset UTC offset hours")]
            public int ResetUtcOffsetHours = 8;

            [JsonProperty("Daily reset local hour (0-23)")]
            public int ResetLocalHour = 5;

            [JsonProperty("Leftover blind box price in CatCoins")]
            public double LeftoverPrice = 1.0;

            [JsonProperty("Leftover blind box daily limit")]
            public int LeftoverDailyLimit = 1;

            [JsonProperty("Heartburn hydration penalty amount")]
            public float HeartburnHydrationLoss = 25f;

            [JsonProperty("Heartburn minimum remaining hydration")]
            public float HeartburnMinHydration = 10f;

            [JsonProperty("Order tier definitions (starter, standard, special)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<OrderTierConfig> Tiers = DefaultTiers();

            [JsonProperty("Daily milestone raffle thresholds (orders completed)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<int> MilestoneThresholds = new List<int> { 5, 10, 15, 20 };

            [JsonProperty("Standard milestone raffle pool (5 / 10 / 15 orders)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<BonusEntryConfig> MilestonePool = DefaultMilestonePool();

            [JsonProperty("Full-attendance milestone raffle pool (final threshold, e.g. 20 orders)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<BonusEntryConfig> FinalMilestonePool = DefaultFinalMilestonePool();

            [JsonProperty("Leftover blind box reward pool", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<LeftoverEntryConfig> LeftoverPool = DefaultLeftoverPool();

            [JsonProperty("Agricultural item catalog (base sell prices & quantity ranges)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<CatalogItemConfig> Catalog = DefaultCatalog();

            [JsonProperty("Foreman acceptance quips (zh / en / ru)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<LocalizedQuip> ForemanQuips = DefaultForemanQuips();

            [JsonProperty("Order flavor titles by category (zh / en / ru)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<OrderFlavorConfig> OrderFlavors = DefaultOrderFlavors();
        }

        private sealed class OrderFlavorConfig
        {
            public string Id = string.Empty;
            public string Category = "crop"; // flower, crop, meat, ranch, pie, tea
            public string Zh = string.Empty;
            public string En = string.Empty;
            public string Ru = string.Empty;
        }

        private sealed class CatalogItemConfig
        {
            public string Shortname = string.Empty;
            public string Category = "crop"; // crop, flower, ranch, meat, pie, tea
            public double BaseSellPrice;
            public int StarterMin;
            public int StarterMax;
            public int StandardMin;
            public int StandardMax;
            public int SpecialMin;
            public int SpecialMax;
            public bool AllowStarterSolo = true;
            public string NameZh = string.Empty;
            public string NameEn = string.Empty;
            public string NameRu = string.Empty;
        }

        private sealed class OrderTierConfig
        {
            public string Key = string.Empty; // starter, standard, special
            public int MinRequirements = 2;
            public int MaxRequirements = 2;
            public double PriceMultiplier = 2.0;
            public double FlatCoinBonus = 5.0;
            public int XpReward = 25;
            public double SurpriseChance = 0.20;
            public List<string> AllowedCategories = new List<string>();
            public List<string> RequiredFirstCategories = new List<string>();
            public List<BonusEntryConfig> SurprisePool = new List<BonusEntryConfig>();
        }

        private sealed class RewardItemSpec
        {
            public string Kind = "vanilla"; // vanilla, zao, heli_signal, tank_signal
            public string Shortname = string.Empty;
            public string ZaoItemId = string.Empty;
            public List<string> RandomZaoItemIds = new List<string>();
            public string TierKey = string.Empty;
            public int Amount = 1;
        }

        private sealed class BonusEntryConfig
        {
            public string Id = string.Empty;
            public int Weight = 10;
            public double Coins;
            public List<RewardItemSpec> Items = new List<RewardItemSpec>();
            public string NameZh = string.Empty;
            public string NameEn = string.Empty;
            public string NameRu = string.Empty;
        }

        private sealed class LeftoverEntryConfig
        {
            public string Id = string.Empty;
            public string Tier = "normal"; // normal, generous, heartburn, jackpot
            public int Weight = 10;
            public bool Heartburn;
            public List<RewardItemSpec> Items = new List<RewardItemSpec>();
            public string NameZh = string.Empty;
            public string NameEn = string.Empty;
            public string NameRu = string.Empty;
        }

        private sealed class LocalizedQuip
        {
            public string Zh = string.Empty;
            public string En = string.Empty;
            public string Ru = string.Empty;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<ulong, PlayerOrderState> Players = new Dictionary<ulong, PlayerOrderState>();
        }

        private sealed class PlayerOrderState
        {
            public string DayKey = string.Empty;
            public int CompletedToday;
            public int FreeRerollsUsed;
            public int LeftoversBoughtToday;
            public List<int> ClaimedMilestones = new List<int>();
            public List<ActiveOrder> ActiveOrders = new List<ActiveOrder>();
            public List<PendingItem> PendingItems = new List<PendingItem>();
            public int LifetimeCompleted;
        }

        private sealed class ActiveOrder
        {
            public string TierKey = string.Empty;
            public string FlavorId = string.Empty;
            public List<OrderLine> Lines = new List<OrderLine>();
            public double CoinReward;
            public int XpReward;
        }

        private sealed class OrderLine
        {
            public string Shortname = string.Empty;
            public int Amount;
        }

        private sealed class PendingItem
        {
            public string Kind = "vanilla";
            public string Id = string.Empty;
            public int Amount = 1;
        }

        private sealed class UiSession
        {
            public int Token;
            public string Notice = string.Empty;
        }

        #endregion

        #region Default Config Builders

        private static List<CatalogItemConfig> DefaultCatalog()
        {
            return new List<CatalogItemConfig>
            {
                // Crops (pumpkin marked AllowStarterSolo = false to avoid /kit ration abuse)
                new CatalogItemConfig { Shortname = "corn", Category = "crop", BaseSellPrice = 0.08, StarterMin = 30, StarterMax = 55, StandardMin = 45, StandardMax = 80, SpecialMin = 40, SpecialMax = 70, NameZh = "玉米", NameEn = "Corn", NameRu = "Кукуруза" },
                new CatalogItemConfig { Shortname = "potato", Category = "crop", BaseSellPrice = 0.05, StarterMin = 35, StarterMax = 65, StandardMin = 50, StandardMax = 90, SpecialMin = 45, SpecialMax = 80, NameZh = "土豆", NameEn = "Potato", NameRu = "Картофель" },
                new CatalogItemConfig { Shortname = "wheat", Category = "crop", BaseSellPrice = 0.10, StarterMin = 25, StarterMax = 50, StandardMin = 40, StandardMax = 70, SpecialMin = 35, SpecialMax = 65, NameZh = "小麦", NameEn = "Wheat", NameRu = "Пшеница" },
                new CatalogItemConfig { Shortname = "pumpkin", Category = "crop", BaseSellPrice = 0.15, StarterMin = 20, StarterMax = 35, StandardMin = 30, StandardMax = 55, SpecialMin = 30, SpecialMax = 50, AllowStarterSolo = false, NameZh = "南瓜", NameEn = "Pumpkin", NameRu = "Тыква" },
                new CatalogItemConfig { Shortname = "mushroom", Category = "crop", BaseSellPrice = 0.10, StarterMin = 15, StarterMax = 30, StandardMin = 20, StandardMax = 40, SpecialMin = 0, SpecialMax = 0, NameZh = "蘑菇", NameEn = "Mushroom", NameRu = "Гриб" },
                new CatalogItemConfig { Shortname = "red.berry", Category = "crop", BaseSellPrice = 0.15, StarterMin = 15, StarterMax = 30, StandardMin = 25, StandardMax = 45, SpecialMin = 20, SpecialMax = 40, NameZh = "红浆果", NameEn = "Red Berry", NameRu = "Красная ягода" },
                new CatalogItemConfig { Shortname = "yellow.berry", Category = "crop", BaseSellPrice = 0.15, StarterMin = 15, StarterMax = 30, StandardMin = 25, StandardMax = 45, SpecialMin = 20, SpecialMax = 40, NameZh = "黄浆果", NameEn = "Yellow Berry", NameRu = "Желтая ягода" },
                new CatalogItemConfig { Shortname = "blue.berry", Category = "crop", BaseSellPrice = 0.15, StarterMin = 15, StarterMax = 30, StandardMin = 25, StandardMax = 45, SpecialMin = 20, SpecialMax = 40, NameZh = "蓝浆果", NameEn = "Blue Berry", NameRu = "Синяя ягода" },
                new CatalogItemConfig { Shortname = "green.berry", Category = "crop", BaseSellPrice = 0.15, StarterMin = 15, StarterMax = 30, StandardMin = 25, StandardMax = 45, SpecialMin = 20, SpecialMax = 40, NameZh = "绿浆果", NameEn = "Green Berry", NameRu = "Зеленая ягода" },
                new CatalogItemConfig { Shortname = "white.berry", Category = "crop", BaseSellPrice = 0.15, StarterMin = 15, StarterMax = 30, StandardMin = 25, StandardMax = 45, SpecialMin = 20, SpecialMax = 40, NameZh = "白浆果", NameEn = "White Berry", NameRu = "Белая ягода" },
                new CatalogItemConfig { Shortname = "black.berry", Category = "crop", BaseSellPrice = 0.15, StarterMin = 15, StarterMax = 30, StandardMin = 25, StandardMax = 45, SpecialMin = 20, SpecialMax = 40, NameZh = "黑浆果", NameEn = "Black Berry", NameRu = "Черная ягода" },

                // Flowers (also pairs with Victory Plaza flower offering loop)
                new CatalogItemConfig { Shortname = "rose", Category = "flower", BaseSellPrice = 0.04, StarterMin = 10, StarterMax = 25, StandardMin = 20, StandardMax = 40, SpecialMin = 30, SpecialMax = 60, NameZh = "玫瑰", NameEn = "Rose", NameRu = "Роза" },
                new CatalogItemConfig { Shortname = "sunflower", Category = "flower", BaseSellPrice = 0.04, StarterMin = 10, StarterMax = 25, StandardMin = 20, StandardMax = 40, SpecialMin = 30, SpecialMax = 60, NameZh = "向日葵", NameEn = "Sunflower", NameRu = "Подсолнух" },
                new CatalogItemConfig { Shortname = "orchid", Category = "flower", BaseSellPrice = 0.05, StarterMin = 10, StarterMax = 25, StandardMin = 20, StandardMax = 40, SpecialMin = 30, SpecialMax = 60, NameZh = "兰花", NameEn = "Orchid", NameRu = "Орхидея" },

                // Ranch & Dairy
                new CatalogItemConfig { Shortname = "egg", Category = "ranch", BaseSellPrice = 0.50, StandardMin = 6, StandardMax = 14, SpecialMin = 8, SpecialMax = 16, NameZh = "鸡蛋", NameEn = "Egg", NameRu = "Яйцо" },
                new CatalogItemConfig { Shortname = "honey", Category = "ranch", BaseSellPrice = 0.50, StandardMin = 6, StandardMax = 14, SpecialMin = 8, SpecialMax = 16, NameZh = "蜂蜜罐", NameEn = "Jar of Honey", NameRu = "Банка меда" },
                new CatalogItemConfig { Shortname = "honeycomb", Category = "ranch", BaseSellPrice = 0.40, StandardMin = 8, StandardMax = 16, SpecialMin = 8, SpecialMax = 18, NameZh = "蜂巢", NameEn = "Honeycomb", NameRu = "Соты" },
                new CatalogItemConfig { Shortname = "milk", Category = "ranch", BaseSellPrice = 1.00, StandardMin = 3, StandardMax = 8, SpecialMin = 4, SpecialMax = 10, NameZh = "牛奶", NameEn = "Milk", NameRu = "Молоко" },
                new CatalogItemConfig { Shortname = "cream", Category = "ranch", BaseSellPrice = 1.25, StandardMin = 3, StandardMax = 6, SpecialMin = 4, SpecialMax = 8, NameZh = "奶油", NameEn = "Cream", NameRu = "Сливки" },
                new CatalogItemConfig { Shortname = "wool", Category = "ranch", BaseSellPrice = 0.10, StandardMin = 20, StandardMax = 40, SpecialMin = 0, SpecialMax = 0, NameZh = "羊毛", NameEn = "Wool", NameRu = "Шерсть" },

                // Common Cooked Meats (no crocodile / snake / bigcat / human)
                new CatalogItemConfig { Shortname = "meat.pork.cooked", Category = "meat", BaseSellPrice = 0.25, StarterMin = 10, StarterMax = 20, StandardMin = 15, StandardMax = 30, NameZh = "烤熟的猪肉", NameEn = "Cooked Pork", NameRu = "Жареная свинина" },
                new CatalogItemConfig { Shortname = "deermeat.cooked", Category = "meat", BaseSellPrice = 0.25, StarterMin = 10, StarterMax = 20, StandardMin = 15, StandardMax = 30, NameZh = "烤熟的鹿肉", NameEn = "Cooked Deer Meat", NameRu = "Приготовленная оленина" },
                new CatalogItemConfig { Shortname = "chicken.cooked", Category = "meat", BaseSellPrice = 0.25, StarterMin = 10, StarterMax = 20, StandardMin = 15, StandardMax = 30, NameZh = "烤熟的鸡肉", NameEn = "Cooked Chicken", NameRu = "Жареное куриное мясо" },
                new CatalogItemConfig { Shortname = "fish.cooked", Category = "meat", BaseSellPrice = 0.25, StarterMin = 10, StarterMax = 20, StandardMin = 15, StandardMax = 30, NameZh = "烤熟的鱼", NameEn = "Cooked Fish", NameRu = "Приготовленная рыба" },
                new CatalogItemConfig { Shortname = "beefmeat.cooked", Category = "meat", BaseSellPrice = 0.25, StarterMin = 8, StarterMax = 16, StandardMin = 12, StandardMax = 24, NameZh = "烤熟的牛肉", NameEn = "Cooked Beef", NameRu = "Жареная говядина" },
                new CatalogItemConfig { Shortname = "muttonmeat.cooked", Category = "meat", BaseSellPrice = 0.25, StarterMin = 8, StarterMax = 16, StandardMin = 12, StandardMax = 24, NameZh = "烤熟的羊肉", NameEn = "Cooked Mutton", NameRu = "Жареная баранина" },
                new CatalogItemConfig { Shortname = "bearmeat.cooked", Category = "meat", BaseSellPrice = 0.25, StarterMin = 8, StarterMax = 16, StandardMin = 12, StandardMax = 24, NameZh = "烤熟的熊肉", NameEn = "Cooked Bear Meat", NameRu = "Приготовленная медвежатина" },
                new CatalogItemConfig { Shortname = "wolfmeat.cooked", Category = "meat", BaseSellPrice = 0.25, StarterMin = 8, StarterMax = 16, StandardMin = 12, StandardMax = 24, NameZh = "烤熟的狼肉", NameEn = "Cooked Wolf Meat", NameRu = "Приготовленное волчье мясо" },

                // Baked Bread & Pies (Special tier centerpiece)
                new CatalogItemConfig { Shortname = "bread.loaf", Category = "pie", BaseSellPrice = 0.60, SpecialMin = 6, SpecialMax = 12, NameZh = "面包条", NameEn = "Bread Loaf", NameRu = "Хлеб" },
                new CatalogItemConfig { Shortname = "pie.pumpkin", Category = "pie", BaseSellPrice = 2.30, SpecialMin = 3, SpecialMax = 6, NameZh = "南瓜派", NameEn = "Pumpkin Pie", NameRu = "Тыквенный пирог" },
                new CatalogItemConfig { Shortname = "pie.apple", Category = "pie", BaseSellPrice = 2.20, SpecialMin = 3, SpecialMax = 6, NameZh = "苹果派", NameEn = "Apple Pie", NameRu = "Яблочный пирог" },
                new CatalogItemConfig { Shortname = "pie.pork", Category = "pie", BaseSellPrice = 2.80, SpecialMin = 3, SpecialMax = 5, NameZh = "猪肉派", NameEn = "Pork Pie", NameRu = "Пирог со свининой" },
                new CatalogItemConfig { Shortname = "pie.chicken", Category = "pie", BaseSellPrice = 3.30, SpecialMin = 2, SpecialMax = 5, NameZh = "鸡肉派", NameEn = "Chicken Pie", NameRu = "Куриный пирог" },
                new CatalogItemConfig { Shortname = "pie.beef", Category = "pie", BaseSellPrice = 3.10, SpecialMin = 2, SpecialMax = 5, NameZh = "牛肉派", NameEn = "Beef Pie", NameRu = "Пирог с говядиной" },
                new CatalogItemConfig { Shortname = "pie.fish", Category = "pie", BaseSellPrice = 2.70, SpecialMin = 3, SpecialMax = 5, NameZh = "鱼肉派", NameEn = "Fish Pie", NameRu = "Рыбный пирог" },
                new CatalogItemConfig { Shortname = "pie.bear", Category = "pie", BaseSellPrice = 2.70, SpecialMin = 3, SpecialMax = 5, NameZh = "熊肉派", NameEn = "Bear Pie", NameRu = "Пирог с медвежатиной" },
                new CatalogItemConfig { Shortname = "pie.hunters", Category = "pie", BaseSellPrice = 3.00, SpecialMin = 2, SpecialMax = 5, NameZh = "猎人派", NameEn = "Hunters Pie", NameRu = "Охотничий пирог" },

                // Vanilla Teas (skin=0 strictly enforced!)
                new CatalogItemConfig { Shortname = "woodtea.advanced", Category = "tea", BaseSellPrice = 2.88, SpecialMin = 2, SpecialMax = 5, NameZh = "上等木茶", NameEn = "Advanced Wood Tea", NameRu = "Продвинутый чай на древесину" },
                new CatalogItemConfig { Shortname = "oretea.advanced", Category = "tea", BaseSellPrice = 2.88, SpecialMin = 2, SpecialMax = 5, NameZh = "上等矿茶", NameEn = "Advanced Ore Tea", NameRu = "Продвинутый чай на руду" },
                new CatalogItemConfig { Shortname = "scraptea.advanced", Category = "tea", BaseSellPrice = 2.88, SpecialMin = 2, SpecialMax = 5, NameZh = "上等废料茶", NameEn = "Advanced Scrap Tea", NameRu = "Продвинутый чай на металлолом" },
                new CatalogItemConfig { Shortname = "maxhealthtea.advanced", Category = "tea", BaseSellPrice = 2.88, SpecialMin = 2, SpecialMax = 5, NameZh = "上等高药茶", NameEn = "Advanced Max Health Tea", NameRu = "Продвинутый чай на макс. здоровье" },
                new CatalogItemConfig { Shortname = "healingtea.advanced", Category = "tea", BaseSellPrice = 2.88, SpecialMin = 2, SpecialMax = 5, NameZh = "上等药茶", NameEn = "Advanced Healing Tea", NameRu = "Продвинутый целебный чай" },
                new CatalogItemConfig { Shortname = "advanceharvestingtea", Category = "tea", BaseSellPrice = 2.88, SpecialMin = 2, SpecialMax = 5, NameZh = "上等收获茶", NameEn = "Advanced Harvesting Tea", NameRu = "Продвинутый чай на разделку" }
            };
        }

        private static List<OrderTierConfig> DefaultTiers()
        {
            return new List<OrderTierConfig>
            {
                new OrderTierConfig
                {
                    Key = "starter",
                    MinRequirements = 2,
                    MaxRequirements = 2,
                    PriceMultiplier = 2.0,
                    FlatCoinBonus = 5.0,
                    XpReward = 25,
                    SurpriseChance = 0.20,
                    AllowedCategories = new List<string> { "crop", "flower", "meat" },
                    RequiredFirstCategories = new List<string> { "crop", "flower" },
                    SurprisePool = new List<BonusEntryConfig>
                    {
                        new BonusEntryConfig
                        {
                            Id = "s_basic_pill",
                            Weight = 55,
                            Items = new List<RewardItemSpec>
                            {
                                new RewardItemSpec
                                {
                                    Kind = "zao",
                                    RandomZaoItemIds = new List<string> { "night_vision.q1", "night_vision.q2", "blue_small.q1", "blue_small.q2", "sleep_bag.q1", "huazi.q1" },
                                    Amount = 1
                                }
                            },
                            NameZh = "基础吃枣药丸 x1",
                            NameEn = "Basic Alchemy Pill x1",
                            NameRu = "Базовая пилюля Цзао x1"
                        },
                        new BonusEntryConfig
                        {
                            Id = "s_scrap",
                            Weight = 25,
                            Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "scrap", Amount = 150 } },
                            NameZh = "废料 x150",
                            NameEn = "Scrap x150",
                            NameRu = "Металлолом x150"
                        },
                        new BonusEntryConfig
                        {
                            Id = "s_syringe",
                            Weight = 20,
                            Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "syringe.medical", Amount = 6 } },
                            NameZh = "医疗针 x6",
                            NameEn = "Medical Syringe x6",
                            NameRu = "Медшприц x6"
                        }
                    }
                },
                new OrderTierConfig
                {
                    Key = "standard",
                    MinRequirements = 2,
                    MaxRequirements = 3,
                    PriceMultiplier = 2.2,
                    FlatCoinBonus = 8.0,
                    XpReward = 45,
                    SurpriseChance = 0.30,
                    AllowedCategories = new List<string> { "crop", "flower", "ranch", "meat" },
                    RequiredFirstCategories = new List<string> { "ranch", "meat", "flower" },
                    SurprisePool = new List<BonusEntryConfig>
                    {
                        new BonusEntryConfig
                        {
                            Id = "m_mid_pill",
                            Weight = 60,
                            Items = new List<RewardItemSpec>
                            {
                                new RewardItemSpec
                                {
                                    Kind = "zao",
                                    RandomZaoItemIds = new List<string> { "blue_mid.q1", "blue_mid.q2", "durability.q1", "durability.q2", "huazi.q2", "night_vision.q3" },
                                    Amount = 1
                                }
                            },
                            NameZh = "中阶吃枣药丸 x1",
                            NameEn = "Mid-Tier Alchemy Pill x1",
                            NameRu = "Средняя пилюля Цзао x1"
                        },
                        new BonusEntryConfig
                        {
                            Id = "m_scrap",
                            Weight = 20,
                            Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "scrap", Amount = 300 } },
                            NameZh = "废料 x300",
                            NameEn = "Scrap x300",
                            NameRu = "Металлолом x300"
                        },
                        new BonusEntryConfig
                        {
                            Id = "m_hqm",
                            Weight = 20,
                            Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "metal.refined", Amount = 30 } },
                            NameZh = "高品质金属 x30",
                            NameEn = "HQM x30",
                            NameRu = "МВК x30"
                        }
                    }
                },
                new OrderTierConfig
                {
                    Key = "special",
                    MinRequirements = 2,
                    MaxRequirements = 3,
                    PriceMultiplier = 2.5,
                    FlatCoinBonus = 12.0,
                    XpReward = 75,
                    SurpriseChance = 0.45,
                    AllowedCategories = new List<string> { "pie", "tea", "ranch", "flower", "crop" },
                    RequiredFirstCategories = new List<string> { "pie", "tea" },
                    SurprisePool = new List<BonusEntryConfig>
                    {
                        new BonusEntryConfig
                        {
                            Id = "sp_high_pill",
                            Weight = 55,
                            Items = new List<RewardItemSpec>
                            {
                                new RewardItemSpec
                                {
                                    Kind = "zao",
                                    RandomZaoItemIds = new List<string> { "blue_large.q1", "blue_mid.q3", "durability.q2", "durability.q3", "huazi.q2", "huazi.q3" },
                                    Amount = 1
                                }
                            },
                            NameZh = "高阶吃枣药丸 x1",
                            NameEn = "High-Tier Alchemy Pill x1",
                            NameRu = "Высшая пилюля Цзао x1"
                        },
                        new BonusEntryConfig
                        {
                            Id = "sp_catalyst",
                            Weight = 35,
                            Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "zao", ZaoItemId = "neural_catalyst", Amount = 1 } },
                            NameZh = "神经催化剂 x1",
                            NameEn = "Neural Catalyst x1",
                            NameRu = "Нейрокатализатор x1"
                        },
                        new BonusEntryConfig
                        {
                            Id = "sp_easy_heli",
                            Weight = 5,
                            Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "heli_signal", TierKey = "easy", Amount = 1 } },
                            NameZh = "简单武直信号烟 x1",
                            NameEn = "Easy Heli Signal x1",
                            NameRu = "Сигнал вертолета (Легкий) x1"
                        },
                        new BonusEntryConfig
                        {
                            Id = "sp_easy_tank",
                            Weight = 5,
                            Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "tank_signal", TierKey = "easy", Amount = 1 } },
                            NameZh = "简单坦克信号烟 x1",
                            NameEn = "Easy Tank Signal x1",
                            NameRu = "Сигнал танка (Легкий) x1"
                        }
                    }
                }
            };
        }

        private static List<BonusEntryConfig> DefaultMilestonePool()
        {
            return new List<BonusEntryConfig>
            {
                new BonusEntryConfig { Id = "ms_coins_40", Weight = 25, Coins = 40.0, NameZh = "40 猫币", NameEn = "40 Cat Coins", NameRu = "40 Котокоинов" },
                new BonusEntryConfig
                {
                    Id = "ms_mid_pill",
                    Weight = 28,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec
                        {
                            Kind = "zao",
                            RandomZaoItemIds = new List<string> { "blue_mid.q2", "blue_mid.q3", "durability.q2", "huazi.q2", "night_vision.q3" },
                            Amount = 1
                        }
                    },
                    NameZh = "中阶吃枣药丸 x1",
                    NameEn = "Mid-Tier Alchemy Pill x1",
                    NameRu = "Средняя пилюля Цзао x1"
                },
                new BonusEntryConfig
                {
                    Id = "ms_catalyst",
                    Weight = 20,
                    Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "zao", ZaoItemId = "neural_catalyst", Amount = 1 } },
                    NameZh = "神经催化剂 x1",
                    NameEn = "Neural Catalyst x1",
                    NameRu = "Нейрокатализатор x1"
                },
                new BonusEntryConfig
                {
                    Id = "ms_redcard",
                    Weight = 12,
                    Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "keycard_red", Amount = 1 } },
                    NameZh = "红卡 x1",
                    NameEn = "Red Keycard x1",
                    NameRu = "Красная карта x1"
                },
                new BonusEntryConfig
                {
                    Id = "ms_hqm",
                    Weight = 9,
                    Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "metal.refined", Amount = 50 } },
                    NameZh = "高品质金属 x50",
                    NameEn = "HQM x50",
                    NameRu = "МВК x50"
                },
                new BonusEntryConfig
                {
                    Id = "ms_easy_signal",
                    Weight = 6,
                    Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "heli_signal", TierKey = "easy", Amount = 1 } },
                    NameZh = "简单武直信号烟 x1",
                    NameEn = "Easy Heli Signal x1",
                    NameRu = "Сигнал вертолета (Легкий) x1"
                }
            };
        }

        private static List<BonusEntryConfig> DefaultFinalMilestonePool()
        {
            return new List<BonusEntryConfig>
            {
                new BonusEntryConfig { Id = "fm_coins_100", Weight = 25, Coins = 100.0, NameZh = "100 猫币", NameEn = "100 Cat Coins", NameRu = "100 Котокоинов" },
                new BonusEntryConfig
                {
                    Id = "fm_high_pill",
                    Weight = 30,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec
                        {
                            Kind = "zao",
                            RandomZaoItemIds = new List<string> { "blue_large.q1", "blue_large.q2", "durability.q3", "huazi.q3" },
                            Amount = 1
                        }
                    },
                    NameZh = "高阶吃枣药丸 x1",
                    NameEn = "High-Tier Alchemy Pill x1",
                    NameRu = "Высшая пилюля Цзао x1"
                },
                new BonusEntryConfig
                {
                    Id = "fm_catalyst_2",
                    Weight = 22,
                    Coins = 30.0,
                    Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "zao", ZaoItemId = "neural_catalyst", Amount = 2 } },
                    NameZh = "神经催化剂 x2 + 30 猫币",
                    NameEn = "Neural Catalyst x2 + 30 Cat Coins",
                    NameRu = "Нейрокатализатор x2 + 30 Котокоинов"
                },
                new BonusEntryConfig
                {
                    Id = "fm_med_heli",
                    Weight = 10,
                    Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "heli_signal", TierKey = "medium", Amount = 1 } },
                    NameZh = "中等武直信号烟 x1",
                    NameEn = "Medium Heli Signal x1",
                    NameRu = "Сигнал вертолета (Средний) x1"
                },
                new BonusEntryConfig
                {
                    Id = "fm_med_tank",
                    Weight = 10,
                    Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "tank_signal", TierKey = "medium", Amount = 1 } },
                    NameZh = "中等坦克信号烟 x1",
                    NameEn = "Medium Tank Signal x1",
                    NameRu = "Сигнал танка (Средний) x1"
                },
                new BonusEntryConfig
                {
                    Id = "fm_hard_heli",
                    Weight = 3,
                    Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "heli_signal", TierKey = "hard", Amount = 1 } },
                    NameZh = "困难武直信号烟 x1",
                    NameEn = "Hard Heli Signal x1",
                    NameRu = "Сигнал вертолета (Сложный) x1"
                }
            };
        }

        private static List<LeftoverEntryConfig> DefaultLeftoverPool()
        {
            return new List<LeftoverEntryConfig>
            {
                // 60% Normal filling meals
                new LeftoverEntryConfig { Id = "lb_chicken", Tier = "normal", Weight = 15, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "chicken.cooked", Amount = 4 } }, NameZh = "食堂剩烤鸡肉 x4", NameEn = "Leftover Roast Chicken x4", NameRu = "Остатки жареной курицы x4" },
                new LeftoverEntryConfig { Id = "lb_beef", Tier = "normal", Weight = 15, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "beefmeat.cooked", Amount = 4 } }, NameZh = "食堂剩烤牛肉 x4", NameEn = "Leftover Roast Beef x4", NameRu = "Остатки жареной говядины x4" },
                new LeftoverEntryConfig { Id = "lb_bread", Tier = "normal", Weight = 15, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "bread.loaf", Amount = 2 }, new RewardItemSpec { Kind = "vanilla", Shortname = "apple", Amount = 3 } }, NameZh = "打烊面包 x2 + 苹果 x3", NameEn = "Day-Old Bread x2 + Apples x3", NameRu = "Хлеб x2 + Яблоки x3" },
                new LeftoverEntryConfig { Id = "lb_cans", Tier = "normal", Weight = 15, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "can.tuna", Amount = 2 }, new RewardItemSpec { Kind = "vanilla", Shortname = "can.beans", Amount = 2 } }, NameZh = "临期金枪鱼罐头 x2 + 豆罐头 x2", NameEn = "Canned Tuna x2 + Beans x2", NameRu = "Консервы тунец x2 + фасоль x2" },

                // 22% Generous cafeteria lady
                new LeftoverEntryConfig { Id = "lb_pie_pumpkin", Tier = "generous", Weight = 8, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "pie.pumpkin", Amount = 1 } }, NameZh = "阿姨多给的南瓜派 x1", NameEn = "Extra Pumpkin Pie x1", NameRu = "Лишний тыквенный пирог x1" },
                new LeftoverEntryConfig { Id = "lb_pie_chicken", Tier = "generous", Weight = 7, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "pie.chicken", Amount = 1 } }, NameZh = "阿姨多给的鸡肉派 x1", NameEn = "Extra Chicken Pie x1", NameRu = "Лишний куриный пирог x1" },
                new LeftoverEntryConfig { Id = "lb_tea_hp", Tier = "generous", Weight = 7, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "maxhealthtea", Amount = 1 } }, NameZh = "食堂保温壶生命茶 x1", NameEn = "Basic Max Health Tea x1", NameRu = "Базовый чай здоровья x1" },

                // 10% Heartburn comedy box
                new LeftoverEntryConfig { Id = "lb_heartburn_meat", Tier = "heartburn", Weight = 6, Heartburn = true, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "meat.pork.burned", Amount = 2 } }, NameZh = "略烧心隔夜烤肉盒饭 x2", NameEn = "Suspicious Overnight Roast Box x2", NameRu = "Подозрительный вчерашний ужин x2" },
                new LeftoverEntryConfig { Id = "lb_heartburn_pickle", Tier = "heartburn", Weight = 4, Heartburn = true, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "jar.pickle", Amount = 2 } }, NameZh = "齁咸隔夜腌黄瓜盒饭 x2", NameEn = "Brine-Soaked Overnight Pickles x2", NameRu = "Пересоленные вчерашние огурцы x2" },

                // 8% Chef's private stash jackpot
                new LeftoverEntryConfig { Id = "lb_rich_pie", Tier = "jackpot", Weight = 3, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "pie.hunters.rich", Amount = 1 } }, NameZh = "厨师长私藏豪华猎人派 x1", NameEn = "Chef's Rich Hunter's Pie x1", NameRu = "Фирменный сытный охотничий пирог x1" },
                new LeftoverEntryConfig { Id = "lb_pure_tea", Tier = "jackpot", Weight = 3, Items = new List<RewardItemSpec> { new RewardItemSpec { Kind = "vanilla", Shortname = "maxhealthtea.pure", Amount = 1 } }, NameZh = "厨师长私藏纯净生命茶 x1", NameEn = "Chef's Pure Max Health Tea x1", NameRu = "Чистый чай здоровья от шефа x1" },
                new LeftoverEntryConfig
                {
                    Id = "lb_mystery_pill",
                    Tier = "jackpot",
                    Weight = 2,
                    Items = new List<RewardItemSpec>
                    {
                        new RewardItemSpec { Kind = "vanilla", Shortname = "pie.apple", Amount = 1 },
                        new RewardItemSpec
                        {
                            Kind = "zao",
                            RandomZaoItemIds = new List<string> { "blue_small.q2", "night_vision.q2", "huazi.q1", "sleep_bag.q2" },
                            Amount = 1
                        }
                    },
                    NameZh = "苹果派 x1 + 饭盒底压着的神秘药丸 x1",
                    NameEn = "Apple Pie x1 + Mystery Pill Under the Tray x1",
                    NameRu = "Яблочный пирог x1 + Загадочная пилюля со дна подноса x1"
                }
            };
        }

        private static List<LocalizedQuip> DefaultForemanQuips()
        {
            return new List<LocalizedQuip>
            {
                new LocalizedQuip
                {
                    Zh = "监控显示你在菜地发了三分钟呆，但看在品相还算圆润的份上，先给你结账了。",
                    En = "Cameras caught you daydreaming by the planters for 3 minutes, but the produce looks decent—paid.",
                    Ru = "Камеры заметили, что вы три минуты смотрели в небо у грядок, но урожай сносный — оплачено."
                },
                new LocalizedQuip
                {
                    Zh = "这批货已入富裕部冷库。大猫批示：干得不错，明天指标再加一成（开玩笑的）。",
                    En = "Stock logged into Ministry cold storage. Big Cat approves—quota raised 10% tomorrow (kidding).",
                    Ru = "Партия принята на склад Минизоб. Большой Кот доволен — завтра план +10% (шутка)."
                },
                new LocalizedQuip
                {
                    Zh = "验收通过！比隔壁那位拿焦肉糊弄质检员的同志强多了。",
                    En = "Passed inspection! Vastly better than the comrade who tried submitting burnt meat.",
                    Ru = "Приемка пройдена! Гораздо лучше товарища, который пытался сдать горелое мясо."
                },
                new LocalizedQuip
                {
                    Zh = "猫币已到账。请继续保持高产，富裕部报表全靠你撑着了。",
                    En = "Cat Coins wired. Keep the harvests rolling—our quarterly propaganda charts depend on you.",
                    Ru = "Котокоины зачислены. Продолжайте в том же духе — квартальный отчет держится на вас."
                },
                new LocalizedQuip
                {
                    Zh = "好货！食堂阿姨已经把大锅烧热了，这波全园区居民都有口福。",
                    En = "Prime batch! The cafeteria kettles are already boiling.",
                    Ru = "Отличный товар! В столовой уже ставят котлы на огонь."
                }
            };
        }

        private static List<OrderFlavorConfig> DefaultOrderFlavors()
        {
            return new List<OrderFlavorConfig>
            {
                // Flower orders
                new OrderFlavorConfig
                {
                    Id = "fl_gf_bigcat",
                    Category = "flower",
                    Zh = "给“女朋友”（其实是大猫）的花花收购",
                    En = "Flowers for \"my girlfriend\" (actually Big Cat)",
                    Ru = "Цветы для «девушки» (на самом деле Большого Кота)"
                },
                new OrderFlavorConfig
                {
                    Id = "fl_plaza_restock",
                    Category = "flower",
                    Zh = "胜利广场暗访组紧急补花单",
                    En = "Victory Plaza undercover floral restock",
                    Ru = "Срочный подвоз цветов для комиссии Площади Победы"
                },
                new OrderFlavorConfig
                {
                    Id = "fl_exec_apology",
                    Category = "flower",
                    Zh = "某高管道歉用束花（禁止过问原因）",
                    En = "Executive apology bouquet (do not ask why)",
                    Ru = "Извинительный букет для начальства (без вопросов)"
                },
                new OrderFlavorConfig
                {
                    Id = "fl_minitrue_romance",
                    Category = "flower",
                    Zh = "真理部“居民自发浪漫”摆拍道具",
                    En = "Minitrue \"spontaneous romance\" photo-op props",
                    Ru = "Реквизит Минправды для «стихийной романтики»"
                },

                // Crop orders
                new OrderFlavorConfig
                {
                    Id = "cr_canteen_sprint",
                    Category = "crop",
                    Zh = "食堂阿姨的素菜冲刺指标",
                    En = "Lunch lady's veggie quota sprint",
                    Ru = "Овощной план столовой горит — выручай"
                },
                new OrderFlavorConfig
                {
                    Id = "cr_bigcat_diet",
                    Category = "crop",
                    Zh = "大猫御膳房清淡减脂餐（绝非挑食）",
                    En = "Big Cat's light diet menu (definitely not picky)",
                    Ru = "Диетическое меню Большого Кота (не каприз!)"
                },
                new OrderFlavorConfig
                {
                    Id = "cr_no_hunger_shoot",
                    Category = "crop",
                    Zh = "富裕部“今年绝不饿肚子”摄影道具",
                    En = "Miniplenty \"zero hunger\" propaganda photoshoot",
                    Ru = "Фотосессия Минизоб «В этом вайпе никто не голодает»"
                },
                new OrderFlavorConfig
                {
                    Id = "cr_model_farm",
                    Category = "crop",
                    Zh = "农科所样板田验收（禁止拿烂菜充数）",
                    En = "Model-farm inspection (no wilted greens)",
                    Ru = "Приемка образцовых грядок (вялое не сдавать)"
                },

                // Meat orders
                new OrderFlavorConfig
                {
                    Id = "mt_oilrig_bbq",
                    Category = "meat",
                    Zh = "和平部油井安保团建烧烤采购",
                    En = "Minipax Oil Rig guard squad BBQ",
                    Ru = "Шашлыки для корпоратива охраны Нефтевышки"
                },
                new OrderFlavorConfig
                {
                    Id = "mt_midnight_snack",
                    Category = "meat",
                    Zh = "大猫深夜加餐（监控已主动回避）",
                    En = "Big Cat midnight snack (CCTV politely looked away)",
                    Ru = "Ночной дожор Большого Кота (камеры отвернулись)"
                },
                new OrderFlavorConfig
                {
                    Id = "mt_stats_support",
                    Category = "meat",
                    Zh = "富裕部肉蛋奶报表急需真实肉支撑",
                    En = "Miniplenty meat charts urgently need actual meat",
                    Ru = "Отчетам Минизоб срочно нужно настоящее мясо"
                },
                new OrderFlavorConfig
                {
                    Id = "mt_mystery_stew",
                    Category = "meat",
                    Zh = "食堂神秘铁锅炖原料（别问肉源）",
                    En = "Canteen mystery stew (don't ask what's in it)",
                    Ru = "Секретное рагу столовой (происхождение не уточнять)"
                },

                // Ranch & dairy orders
                new OrderFlavorConfig
                {
                    Id = "rn_cat_bowl_milk",
                    Category = "ranch",
                    Zh = "大猫猫碗紧急补奶令（禁止掺水）",
                    En = "Urgent Big Cat milk-bowl refill (no watering down)",
                    Ru = "Срочно долить молока в миску Большого Кота"
                },
                new OrderFlavorConfig
                {
                    Id = "rn_miniluv_milk",
                    Category = "ranch",
                    Zh = "友爱部早安热牛奶（喝完更好配合谈话）",
                    En = "Miniluv warm morning milk (for smoother interviews)",
                    Ru = "Теплое молоко Минлюба для душевных бесед"
                },
                new OrderFlavorConfig
                {
                    Id = "rn_honey_tasting",
                    Category = "ranch",
                    Zh = "食堂蜂蜜小点心试吃会采购",
                    En = "Canteen honey-pastry tasting event",
                    Ru = "Закупка меда на дегустацию в столовой"
                },
                new OrderFlavorConfig
                {
                    Id = "rn_inspector_eggs",
                    Category = "ranch",
                    Zh = "质检员私藏鸡蛋补账单",
                    En = "Inspector's missing-egg audit backfill",
                    Ru = "Закрытие недостачи яиц у инспектора"
                },

                // Bakery & pie orders
                new OrderFlavorConfig
                {
                    Id = "pi_afternoon_tea",
                    Category = "pie",
                    Zh = "大猫下午茶绝密派单（含糖量不得上报）",
                    En = "Big Cat secret tea-time pie (do not log sugar)",
                    Ru = "Секретный пирог к чаю Большого Кота (сахар не писать)"
                },
                new OrderFlavorConfig
                {
                    Id = "pi_chief_taster",
                    Category = "pie",
                    Zh = "园区首席甜品鉴赏官（猫）突发嘴馋",
                    En = "Chief Dessert Critic (cat) has sudden cravings",
                    Ru = "У главного дегустатора комплекса (кота) разыгрался аппетит"
                },
                new OrderFlavorConfig
                {
                    Id = "pi_overtime_snacks",
                    Category = "pie",
                    Zh = "真理部慰问自愿加班员工专供点心",
                    En = "Minitrue snacks for \"voluntary\" overtime staff",
                    Ru = "Выпечка Минправды для добровольных переработок"
                },
                new OrderFlavorConfig
                {
                    Id = "pi_miniplenty_gala",
                    Category = "pie",
                    Zh = "富裕部茶话会特供烘焙",
                    En = "Miniplenty tea-party signature bakery order",
                    Ru = "Спецвыпечка к чаепитию Министерства изобилия"
                },

                // Advanced tea orders
                new OrderFlavorConfig
                {
                    Id = "te_night_cctv",
                    Category = "tea",
                    Zh = "大猫熬夜盯监控续命茶（绝非摸鱼）",
                    En = "Big Cat late-night CCTV life-support tea",
                    Ru = "Чай Большому Коту для ночной вахты у камер"
                },
                new OrderFlavorConfig
                {
                    Id = "te_one_more_hour",
                    Category = "tea",
                    Zh = "富裕部“再干一小时就下班”提神专供",
                    En = "Miniplenty \"just one more hour\" booster brew",
                    Ru = "Бодрящий чай «еще часик и домой» от Минизоб"
                },
                new OrderFlavorConfig
                {
                    Id = "te_model_miner",
                    Category = "tea",
                    Zh = "矿区劳模自愿加班配套热饮",
                    En = "Model miners' \"voluntary\" night-shift brew",
                    Ru = "Горячий чай ударникам добровольной ночной смены"
                },
                new OrderFlavorConfig
                {
                    Id = "te_anti_balding",
                    Category = "tea",
                    Zh = "科研组抗辐射与防掉发特调茶单",
                    En = "Lab crew's anti-rad & hair-loss rescue tea",
                    Ru = "Спецчай ученых от радиации и выпадения шерсти"
                }
            };
        }

        #endregion

        #region Lifecycle & Config Loading

        protected override void LoadDefaultConfig()
        {
            configLoadFailed = false;
            settings = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            configLoadFailed = false;
            try
            {
                settings = Config.ReadObject<PluginConfig>();
                if (settings == null)
                {
                    configLoadFailed = true;
                    PrintError("CatOrders config deserialized to null; using in-memory defaults without overwriting disk config.");
                    settings = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                configLoadFailed = true;
                PrintError("CatOrders config invalid; using in-memory defaults without overwriting disk config: " + ex.Message);
                settings = new PluginConfig();
            }

            NormalizeConfig();
            SaveConfig();
        }

        protected override void SaveConfig()
        {
            if (configLoadFailed) return;
            Config.WriteObject(settings, true);
        }

        private void NormalizeConfig()
        {
            if (settings == null) settings = new PluginConfig();
            settings.DailyOrderLimit = Mathf.Clamp(settings.DailyOrderLimit, 1, 100);
            settings.DailyFreeRerolls = Mathf.Clamp(settings.DailyFreeRerolls, 0, 50);
            if (settings.PaidRerollCost < 0.0) settings.PaidRerollCost = 0.0;
            settings.ResetUtcOffsetHours = Mathf.Clamp(settings.ResetUtcOffsetHours, -12, 14);
            settings.ResetLocalHour = Mathf.Clamp(settings.ResetLocalHour, 0, 23);
            if (settings.LeftoverPrice < 0.0) settings.LeftoverPrice = 1.0;
            settings.LeftoverDailyLimit = Mathf.Clamp(settings.LeftoverDailyLimit, 1, 10);
            settings.HeartburnHydrationLoss = Mathf.Clamp(settings.HeartburnHydrationLoss, 0f, 150f);
            settings.HeartburnMinHydration = Mathf.Clamp(settings.HeartburnMinHydration, 5f, 100f);

            if (settings.Catalog == null || settings.Catalog.Count == 0) settings.Catalog = DefaultCatalog();
            if (settings.Tiers == null || settings.Tiers.Count == 0) settings.Tiers = DefaultTiers();
            if (settings.MilestoneThresholds == null || settings.MilestoneThresholds.Count == 0)
            {
                settings.MilestoneThresholds = new List<int> { 5, 10, 15, 20 };
            }
            settings.MilestoneThresholds = settings.MilestoneThresholds.Where(x => x > 0).Distinct().OrderBy(x => x).ToList();

            if (settings.MilestonePool == null || settings.MilestonePool.Count == 0) settings.MilestonePool = DefaultMilestonePool();
            if (settings.FinalMilestonePool == null || settings.FinalMilestonePool.Count == 0) settings.FinalMilestonePool = DefaultFinalMilestonePool();
            if (settings.LeftoverPool == null || settings.LeftoverPool.Count == 0) settings.LeftoverPool = DefaultLeftoverPool();
            if (settings.ForemanQuips == null || settings.ForemanQuips.Count == 0) settings.ForemanQuips = DefaultForemanQuips();
            if (settings.OrderFlavors == null || settings.OrderFlavors.Count == 0) settings.OrderFlavors = DefaultOrderFlavors();

            catalogByShortname.Clear();
            foreach (CatalogItemConfig c in settings.Catalog)
            {
                if (c != null && !string.IsNullOrWhiteSpace(c.Shortname))
                {
                    catalogByShortname[c.Shortname] = c;
                }
            }

            flavorById.Clear();
            foreach (OrderFlavorConfig f in settings.OrderFlavors)
            {
                if (f != null && !string.IsNullOrWhiteSpace(f.Id))
                {
                    flavorById[f.Id] = f;
                }
            }
        }

        protected override void LoadDefaultMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["Title"] = "MINISTRY OF PLENTY  ·  AGRICULTURAL ORDERS & CANTEEN",
                ["ProgressFmt"] = "Today: {0} / {1} orders",
                ["RerollFree"] = "Reroll All (Free {0})",
                ["RerollPaid"] = "Reroll All ({0}c)",
                ["Tier.starter"] = "STARTER RUSH ORDER",
                ["Tier.standard"] = "FACILITY STANDARD ORDER",
                ["Tier.special"] = "MINISTRY SPECIAL ORDER",
                ["RewardLine"] = "Pay: {0} Cat Coins  ·  +{1} XP",
                ["SurpriseLine"] = "Bonus chance: {0}% (Alchemy Pills / Supplies)",
                ["BtnDeliver"] = "DELIVER ORDER",
                ["BtnNeedItems"] = "MISSING ITEMS",
                ["BtnDailyFull"] = "DAILY LIMIT REACHED",
                ["MilestoneTitle"] = "DAILY PROGRESS RAFFLE  (CLAIM FREE BONUS AT EACH MILESTONE)",
                ["MsLocked"] = "{0} Orders",
                ["MsReady"] = "DRAW {0}-ORDER PRIZE!",
                ["MsFinalReady"] = "DRAW {0}-ORDER GRAND PRIZE!",
                ["MsClaimed"] = "{0} Claimed",
                ["LeftoverTitle"] = "CANTEEN CLOSING LEFTOVER BOX  (1/DAY)",
                ["LeftoverSub"] = "Random hot meal, pie, pure tea—or questionable overnight leftovers.",
                ["BtnBuyLeftover"] = "BUY BOX ({0}c)",
                ["BtnLeftoverDone"] = "SOLD OUT TODAY",
                ["BtnClaimPending"] = "CLAIM QUEUED ({0})",
                ["FooterDefault"] = "Click outside to close  ·  Resets daily at {0:00}:00  ·  Standard teas only (alchemy pills are safe)",
                ["MsgDelivered"] = "<color=#E4B852>[Ministry of Plenty]</color> Order settled: <color=#F7E8B6>+{0} Cat Coins</color>{1}. {2}",
                ["MsgSurprise"] = "<color=#9EE06F>[Bonus]</color> Extra surprise tucked into your crate: <color=#F7E8B6>{0}</color>!",
                ["MsgMilestoneWin"] = "<color=#E4B852>[Ministry of Plenty]</color> {0}-order milestone raffle won: <color=#F7E8B6>{1}</color>!",
                ["MsgLeftoverNormal"] = "<color=#E4B852>[Canteen]</color> Closing box opened: <color=#F7E8B6>{0}</color>.",
                ["MsgLeftoverGenerous"] = "<color=#9EE06F>[Canteen]</color> The lunch lady slipped in a little extra: <color=#F7E8B6>{0}</color>!",
                ["MsgLeftoverJackpot"] = "<color=#F5C97A>[Canteen Jackpot]</color> You scored the chef's private stash: <color=#F7E8B6>{0}</color>!",
                ["MsgLeftoverHeartburn"] = "<color=#E25A5A>[Canteen]</color> You got <color=#F7E8B6>{0}</color>—mild overnight heartburn (hydration -{1}). At {2}c, what did you expect?",
                ["MsgNotEnoughCoins"] = "Not enough Cat Coins.",
                ["MsgRerolled"] = "Orders refreshed.",
                ["MsgPendingAdded"] = "Inventory full—{0} item(s) saved to your Claim Queue inside /order.",
                ["MsgPendingClaimed"] = "Claimed {0} queued item(s). Remaining: {1}.",
                ["MsgPendingStillFull"] = "Inventory still full—free a slot and click Claim again.",
                ["MsgNoPermission"] = "No permission.",
                ["NoticeLimitReached"] = "Daily limit ({0}) reached. Resets at {1:00}:00.",
                ["NoticeMissingItems"] = "Missing required items in your inventory or hotbar.",
                ["NoticeEconomyDown"] = "Economy service unavailable. Items kept.",
                ["NoticeDelivered"] = "+{0} Cat Coins{1}  ·  {2}",
                ["NoticeDeliveredSurprise"] = "+{0} Cat Coins{1}  ·  + {2}!"
            };

            var zh = new Dictionary<string, string>
            {
                ["Title"] = "富裕部  ·  园区农牧收购与打烊食堂",
                ["ProgressFmt"] = "今日已完成：{0} / {1} 单",
                ["RerollFree"] = "换一批（免费剩 {0}）",
                ["RerollPaid"] = "换一批（{0} 猫币）",
                ["Tier.starter"] = "开荒急单",
                ["Tier.standard"] = "园区标准单",
                ["Tier.special"] = "富裕部特供单",
                ["RewardLine"] = "报酬：{0} 猫币  ·  +{1} 经验",
                ["SurpriseLine"] = "交单惊喜率：{0}%（成品吃枣药丸/物资）",
                ["BtnDeliver"] = "整单交付",
                ["BtnNeedItems"] = "食材不足",
                ["BtnDailyFull"] = "今日已满额",
                ["MilestoneTitle"] = "每日进度里程碑抽奖（达标免费抽，满勤 20 单享特等大奖）",
                ["MsLocked"] = "满 {0} 单",
                ["MsReady"] = "抽 {0} 单里程碑奖！",
                ["MsFinalReady"] = "抽 {0} 单满勤大奖！",
                ["MsClaimed"] = "{0} 单已领",
                ["LeftoverTitle"] = "食堂打烊剩菜盲盒（每日限购 1 份）",
                ["LeftoverSub"] = "管饱盒饭、阿姨加餐派/茶、厨师长私藏——偶出略烧心隔夜饭。",
                ["BtnBuyLeftover"] = "抢盲盒（{0} 猫币）",
                ["BtnLeftoverDone"] = "今日已打烊",
                ["BtnClaimPending"] = "补领待领物品（{0}）",
                ["FooterDefault"] = "点击窗外空白处关闭  ·  每日 {0:00}:00 重置  ·  原版茶仅收无皮肤成品（不误收吃枣药丸）",
                ["MsgDelivered"] = "<color=#E4B852>[富裕部]</color> 订单结算：<color=#F7E8B6>+{0} 猫币</color>{1}。{2}",
                ["MsgSurprise"] = "<color=#9EE06F>[交单惊喜]</color> 验收员顺手塞进额外奖励：<color=#F7E8B6>{0}</color>！",
                ["MsgMilestoneWin"] = "<color=#E4B852>[富裕部里程碑]</color> 满 {0} 单进度抽奖获得：<color=#F7E8B6>{1}</color>！",
                ["MsgLeftoverNormal"] = "<color=#E4B852>[富裕部食堂]</color> 打开打烊盲盒，获得：<color=#F7E8B6>{0}</color>。",
                ["MsgLeftoverGenerous"] = "<color=#9EE06F>[富裕部食堂]</color> 食堂阿姨手一抖多盛了份好菜：<color=#F7E8B6>{0}</color>！",
                ["MsgLeftoverJackpot"] = "<color=#F5C97A>[食堂欧皇]</color> 你翻出了厨师长私藏加餐：<color=#F7E8B6>{0}</color>！",
                ["MsgLeftoverHeartburn"] = "<color=#E25A5A>[富裕部食堂]</color> 开出 <color=#F7E8B6>{0}</color>，吃完隐隐烧心（水分 -{1}）——才 {2} 猫币，还要什么自行车？",
                ["MsgNotEnoughCoins"] = "猫币不足。",
                ["MsgRerolled"] = "三张农牧订单已刷新。",
                ["MsgPendingAdded"] = "背包空间不足，{0} 件奖励已暂存 /order 待领队列，清出格子后一键补领。",
                ["MsgPendingClaimed"] = "已补领 {0} 件物品，队列剩余 {1} 件。",
                ["MsgPendingStillFull"] = "背包仍无空位，请清出格子后再点补领。",
                ["MsgNoPermission"] = "没有权限执行此命令。",
                ["NoticeLimitReached"] = "今日 {0} 单已全部完成，每日 {1:00}:00 重置。",
                ["NoticeMissingItems"] = "背包与快捷栏内食材数量不足。",
                ["NoticeEconomyDown"] = "猫币服务暂不可用，食材未扣除。",
                ["NoticeDelivered"] = "+{0} 猫币{1}  ·  {2}",
                ["NoticeDeliveredSurprise"] = "+{0} 猫币{1}  ·  + {2}！"
            };

            var ru = new Dictionary<string, string>
            {
                ["Title"] = "МИНИЗОБ  ·  СЕЛЬХОЗЗАКАЗЫ И СТОЛОВАЯ",
                ["ProgressFmt"] = "Сегодня: {0} / {1} заказов",
                ["RerollFree"] = "Обновить (беспл.: {0})",
                ["RerollPaid"] = "Обновить ({0} КК)",
                ["Tier.starter"] = "СРОЧНЫЙ ЗАКАЗ",
                ["Tier.standard"] = "СТАНДАРТНЫЙ ЗАКАЗ",
                ["Tier.special"] = "ОСОБЫЙ ЗАКАЗ МИНИЗОБ",
                ["RewardLine"] = "Оплата: {0} КК  ·  +{1} XP",
                ["SurpriseLine"] = "Шанс сюрприза: {0}% (пилюли Цзао / припасы)",
                ["BtnDeliver"] = "СДАТЬ ЗАКАЗ",
                ["BtnNeedItems"] = "НЕ ХВАТАЕТ ТОВАРА",
                ["BtnDailyFull"] = "ДНЕВНОЙ ЛИМИТ",
                ["MilestoneTitle"] = "РОЗЫГРЫШ ЗА ДНЕВНОЙ ПРОГРЕСС (БЕСПЛАТНЫЙ ПРИЗ НА КАЖДОМ ЭТАПЕ)",
                ["MsLocked"] = "{0} заказов",
                ["MsReady"] = "ПРИЗ ЗА {0} ЗАКАЗОВ!",
                ["MsFinalReady"] = "ГЛАВНЫЙ ПРИЗ ({0})!",
                ["MsClaimed"] = "{0}: получено",
                ["LeftoverTitle"] = "ВЕЧЕРНИЙ ЛАНЧБОКС СТОЛОВОЙ (1 РАЗ В ДЕНЬ)",
                ["LeftoverSub"] = "Сытный ужин, пирог, чистый чай — или легкая изжога.",
                ["BtnBuyLeftover"] = "КУПИТЬ ({0} КК)",
                ["BtnLeftoverDone"] = "НА СЕГОДНЯ ВСЕ",
                ["BtnClaimPending"] = "ЗАБРАТЬ ИЗ ОЧЕРЕДИ ({0})",
                ["FooterDefault"] = "Щелкните вне окна для закрытия  ·  Сброс в {0:00}:00  ·  Принимается только обычный чай (skin=0)",
                ["MsgDelivered"] = "<color=#E4B852>[Минизоб]</color> Заказ оплачен: <color=#F7E8B6>+{0} Котокоинов</color>{1}. {2}",
                ["MsgSurprise"] = "<color=#9EE06F>[Сюрприз]</color> Приемщик добавил бонус: <color=#F7E8B6>{0}</color>!",
                ["MsgMilestoneWin"] = "<color=#E4B852>[Минизоб]</color> Приз за этап ({0} заказов): <color=#F7E8B6>{1}</color>!",
                ["MsgLeftoverNormal"] = "<color=#E4B852>[Столовая]</color> Вы открыли вечерний ланчбокс: <color=#F7E8B6>{0}</color>.",
                ["MsgLeftoverGenerous"] = "<color=#9EE06F>[Столовая]</color> Повариха щедро доложила: <color=#F7E8B6>{0}</color>!",
                ["MsgLeftoverJackpot"] = "<color=#F5C97A>[Джекпот столовой]</color> Заначка шеф-повара: <color=#F7E8B6>{0}</color>!",
                ["MsgLeftoverHeartburn"] = "<color=#E25A5A>[Столовая]</color> Попалось: <color=#F7E8B6>{0}</color> — легкая изжога (вода -{1}). А чего вы ждали за {2} Котокоин?",
                ["MsgNotEnoughCoins"] = "Недостаточно Котокоинов.",
                ["MsgRerolled"] = "Заказы обновлены.",
                ["MsgPendingAdded"] = "Инвентарь полон — {0} предм. сохранены в очереди /order.",
                ["MsgPendingClaimed"] = "Получено из очереди: {0}. Осталось: {1}.",
                ["MsgPendingStillFull"] = "В инвентаре по-прежнему нет места.",
                ["MsgNoPermission"] = "Нет прав на эту команду.",
                ["NoticeLimitReached"] = "Дневной лимит ({0}) исчерпан. Сброс в {1:00}:00.",
                ["NoticeMissingItems"] = "Недостаточно нужных продуктов в инвентаре.",
                ["NoticeEconomyDown"] = "Служба экономики недоступна. Продукты сохранены.",
                ["NoticeDelivered"] = "+{0} Котокоинов{1}  ·  {2}",
                ["NoticeDeliveredSurprise"] = "+{0} Котокоинов{1}  ·  + {2}!"
            };

            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(ru, this, "ru");
        }

        private void Init()
        {
            permission.RegisterPermission(PermAdmin, this);
            LoadData();
        }

        private void OnServerInitialized()
        {
            if (dataLoadFailed)
            {
                PrintError("CatOrders paused because existing data file failed to load. Fix or restore the data file and reload; original file will NOT be overwritten.");
                return;
            }
            VerifyWipeIdentity();
            saveTimer = timer.Every(120f, SaveDataIfDirty);
        }

        private void OnServerSave()
        {
            SaveDataIfDirty();
        }

        private void Unload()
        {
            saveTimer?.Destroy();
            saveTimer = null;
            debounceSaveTimer?.Destroy();
            debounceSaveTimer = null;
            try
            {
                SaveDataIfDirty();
            }
            finally
            {
                foreach (ulong uid in sessions.Keys.ToArray())
                {
                    BasePlayer p = BasePlayer.FindByID(uid);
                    if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, PanelName);
                }
                sessions.Clear();
                actionCooldown.Clear();
                officialNameCache.Clear();
            }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player != null)
            {
                sessions.Remove(player.userID);
                actionCooldown.Remove(player.userID);
            }
        }

        private void LoadData()
        {
            dataLoadFailed = false;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                try
                {
                    StoreData loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                    if (loaded == null)
                    {
                        dataLoadFailed = true;
                        PrintError("CatOrders data file exists but deserialized to null; write-back locked to protect original save.");
                        store = new StoreData();
                    }
                    else
                    {
                        store = loaded;
                    }
                }
                catch (Exception ex)
                {
                    dataLoadFailed = true;
                    PrintError("Failed reading existing CatOrders data; write-back locked to protect original save: " + ex.Message);
                    store = new StoreData();
                }
            }
            else
            {
                store = new StoreData();
            }
            if (store.Players == null) store.Players = new Dictionary<ulong, PlayerOrderState>();
        }

        private void VerifyWipeIdentity()
        {
            if (dataLoadFailed || store == null) return;
            string wipeId = SaveRestore.WipeId ?? string.Empty;
            uint seed = World.Seed;
            uint size = World.Size;
            if (store.WipeId != wipeId || store.Seed != seed || store.WorldSize != size)
            {
                store = new StoreData
                {
                    WipeId = wipeId,
                    Seed = seed,
                    WorldSize = size
                };
                dataDirty = true;
                SaveData();
            }
        }

        private void ScheduleDebouncedSave()
        {
            dataDirty = true;
            if (dataLoadFailed || debounceSaveTimer != null) return;
            debounceSaveTimer = timer.Once(5f, () =>
            {
                debounceSaveTimer = null;
                SaveDataIfDirty();
            });
        }

        private void SaveDataIfDirty()
        {
            if (dataDirty) SaveData();
        }

        private void SaveData()
        {
            if (dataLoadFailed || store == null) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, store);
                dataDirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed saving CatOrders data: " + ex.Message);
            }
        }

        #endregion

        #region Public API for ServerMenu

        [HookMethod("OpenOrderPanel")]
        public void OpenOrderPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || !settings.Enabled) return;
            OpenPanel(player);
        }

        #endregion

        #region Order Generation & State Management

        private string GetCurrentDayKey()
        {
            DateTime localNow = DateTime.UtcNow.AddHours(settings.ResetUtcOffsetHours);
            if (localNow.Hour < settings.ResetLocalHour) localNow = localNow.AddDays(-1);
            return localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private PlayerOrderState GetOrResetPlayerState(ulong userId)
        {
            string today = GetCurrentDayKey();
            if (!store.Players.TryGetValue(userId, out PlayerOrderState ps) || ps == null)
            {
                ps = new PlayerOrderState { DayKey = today };
                store.Players[userId] = ps;
                dataDirty = true;
            }

            if (ps.ClaimedMilestones == null) ps.ClaimedMilestones = new List<int>();
            if (ps.ActiveOrders == null) ps.ActiveOrders = new List<ActiveOrder>();
            if (ps.PendingItems == null) ps.PendingItems = new List<PendingItem>();

            if (ps.DayKey != today)
            {
                ps.DayKey = today;
                ps.CompletedToday = 0;
                ps.FreeRerollsUsed = 0;
                ps.LeftoversBoughtToday = 0;
                ps.ClaimedMilestones.Clear();
                ps.ActiveOrders.Clear();
                dataDirty = true;
            }

            EnsureThreeActiveOrders(ps);
            return ps;
        }

        private void EnsureThreeActiveOrders(PlayerOrderState ps)
        {
            bool changed = false;
            foreach (OrderTierConfig tier in settings.Tiers)
            {
                if (tier == null) continue;
                ActiveOrder existing = ps.ActiveOrders.FirstOrDefault(o => o != null && o.TierKey == tier.Key);
                if (existing == null || existing.Lines == null || existing.Lines.Count == 0 ||
                    existing.Lines.Any(l => !catalogByShortname.ContainsKey(l.Shortname)))
                {
                    ps.ActiveOrders.RemoveAll(o => o == null || o.TierKey == tier.Key);
                    ActiveOrder generated = GenerateOrderForTier(tier);
                    if (generated != null) ps.ActiveOrders.Add(generated);
                    changed = true;
                }
                else if (string.IsNullOrEmpty(existing.FlavorId) || !flavorById.ContainsKey(existing.FlavorId))
                {
                    existing.FlavorId = PickOrderFlavorId(existing);
                    changed = true;
                }
            }

            // Keep canonical tier order
            if (changed)
            {
                var ordered = new List<ActiveOrder>();
                foreach (OrderTierConfig t in settings.Tiers)
                {
                    ActiveOrder match = ps.ActiveOrders.FirstOrDefault(o => o.TierKey == t.Key);
                    if (match != null) ordered.Add(match);
                }
                ps.ActiveOrders = ordered;
                dataDirty = true;
            }
        }

        private ActiveOrder GenerateOrderForTier(OrderTierConfig tier)
        {
            int count = UnityEngine.Random.Range(tier.MinRequirements, tier.MaxRequirements + 1);
            count = Mathf.Clamp(count, 2, 3);

            var allowedSet = new HashSet<string>(tier.AllowedCategories ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var firstSet = new HashSet<string>(tier.RequiredFirstCategories ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

            List<CatalogItemConfig> poolAll = settings.Catalog
                .Where(c => c != null && allowedSet.Contains(c.Category) && GetRangeForTier(c, tier.Key).max > 0)
                .ToList();

            if (poolAll.Count < 2) return null;

            List<CatalogItemConfig> poolFirst = poolAll
                .Where(c => (firstSet.Count == 0 || firstSet.Contains(c.Category)) && (tier.Key != "starter" || c.AllowStarterSolo))
                .ToList();
            if (poolFirst.Count == 0) poolFirst = poolAll;

            var chosen = new List<CatalogItemConfig>();
            var usedShortnames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            CatalogItemConfig first = poolFirst[UnityEngine.Random.Range(0, poolFirst.Count)];
            chosen.Add(first);
            usedShortnames.Add(first.Shortname);

            for (int i = 1; i < count; i++)
            {
                // Prefer mixing categories for more interesting combo orders
                var candidates = poolAll.Where(c => !usedShortnames.Contains(c.Shortname)).ToList();
                if (candidates.Count == 0) break;

                var diffCat = candidates.Where(c => chosen.All(x => !string.Equals(x.Category, c.Category, StringComparison.OrdinalIgnoreCase))).ToList();
                List<CatalogItemConfig> pickPool = (diffCat.Count > 0 && UnityEngine.Random.value < 0.75f) ? diffCat : candidates;

                CatalogItemConfig next = pickPool[UnityEngine.Random.Range(0, pickPool.Count)];
                chosen.Add(next);
                usedShortnames.Add(next.Shortname);
            }

            var order = new ActiveOrder
            {
                TierKey = tier.Key,
                XpReward = tier.XpReward
            };

            double baseTotal = 0.0;
            foreach (CatalogItemConfig c in chosen)
            {
                (int minQ, int maxQ) = GetRangeForTier(c, tier.Key);
                int qty = UnityEngine.Random.Range(minQ, maxQ + 1);
                // Round larger crop quantities to clean multiples of 5 for neat UX
                if (qty >= 15) qty = ((qty + 2) / 5) * 5;
                if (qty < 1) qty = 1;

                order.Lines.Add(new OrderLine { Shortname = c.Shortname, Amount = qty });
                baseTotal += c.BaseSellPrice * qty;
            }

            double rawCoins = baseTotal * tier.PriceMultiplier + tier.FlatCoinBonus;
            order.CoinReward = Math.Round(rawCoins, 1, MidpointRounding.AwayFromZero);
            order.FlavorId = PickOrderFlavorId(order);
            return order;
        }

        private string PickOrderFlavorId(ActiveOrder order)
        {
            if (settings?.OrderFlavors == null || settings.OrderFlavors.Count == 0) return string.Empty;

            string primaryCat = DeterminePrimaryOrderCategory(order);
            List<OrderFlavorConfig> matching = settings.OrderFlavors
                .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Id) &&
                            string.Equals(f.Category, primaryCat, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matching.Count == 0) matching = settings.OrderFlavors.Where(f => f != null && !string.IsNullOrWhiteSpace(f.Id)).ToList();
            if (matching.Count == 0) return string.Empty;
            return matching[UnityEngine.Random.Range(0, matching.Count)].Id;
        }

        private string DeterminePrimaryOrderCategory(ActiveOrder order)
        {
            if (order?.Lines == null || order.Lines.Count == 0) return "crop";

            var cats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (OrderLine line in order.Lines)
            {
                if (line != null && catalogByShortname.TryGetValue(line.Shortname, out CatalogItemConfig cat) && !string.IsNullOrEmpty(cat.Category))
                {
                    cats.Add(cat.Category);
                }
            }

            // Priority highlights signature theme items (flower always gets floral flavor!)
            string[] priority = { "flower", "tea", "pie", "ranch", "meat", "crop" };
            foreach (string p in priority)
            {
                if (cats.Contains(p)) return p;
            }
            return "crop";
        }

        private string GetOrderFlavorText(BasePlayer player, ActiveOrder order)
        {
            if (order == null || string.IsNullOrEmpty(order.FlavorId) || !flavorById.TryGetValue(order.FlavorId, out OrderFlavorConfig f))
            {
                return string.Empty;
            }
            return LocalizeTriple(player, f.Zh, f.En, f.Ru);
        }

        private static (int min, int max) GetRangeForTier(CatalogItemConfig c, string tierKey)
        {
            switch (tierKey)
            {
                case "starter": return (c.StarterMin, c.StarterMax);
                case "standard": return (c.StandardMin, c.StandardMax);
                case "special": return (c.SpecialMin, c.SpecialMax);
                default: return (c.StandardMin, c.StandardMax);
            }
        }

        #endregion

        #region Inventory Validation (Strict Vanilla skin=0) & Delivery

        private static int CountVanillaItem(BasePlayer player, string shortname)
        {
            if (player?.inventory == null || string.IsNullOrEmpty(shortname)) return 0;
            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null) return 0;

            int total = 0;
            CountInContainer(player.inventory.containerMain, def.itemid, ref total);
            CountInContainer(player.inventory.containerBelt, def.itemid, ref total);
            return total;
        }

        private static void CountInContainer(ItemContainer container, int itemId, ref int total)
        {
            if (container?.itemList == null) return;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (IsEligibleVanillaItem(item, itemId))
                {
                    total += item.amount;
                }
            }
        }

        private static bool IsEligibleVanillaItem(Item item, int itemId)
        {
            if (item == null || !item.IsValid() || item.info == null) return false;
            if (item.info.itemid != itemId) return false;
            if (item.skin != 0UL) return false; // Never take ZaoPills or custom skinned items!
            if (item.blueprintTarget != 0) return false;
            if (!string.IsNullOrEmpty(item.name)) return false;
            return true;
        }

        private static bool TryTakeVanillaItemsAtomic(BasePlayer player, List<OrderLine> lines, out List<(string shortname, int amount)> takenBackup)
        {
            takenBackup = new List<(string shortname, int amount)>();
            if (player?.inventory == null || lines == null || lines.Count == 0) return false;

            // Pre-verify every line
            foreach (OrderLine line in lines)
            {
                if (CountVanillaItem(player, line.Shortname) < line.Amount) return false;
            }

            // Deduct line by line strictly matching IsEligibleVanillaItem
            foreach (OrderLine line in lines)
            {
                int need = line.Amount;
                ItemDefinition def = ItemManager.FindItemDefinition(line.Shortname);
                if (def == null)
                {
                    RefundBackup(player, takenBackup);
                    takenBackup.Clear();
                    return false;
                }

                int took = TakeFromContainer(player.inventory.containerMain, def.itemid, need);
                if (took < need)
                {
                    took += TakeFromContainer(player.inventory.containerBelt, def.itemid, need - took);
                }

                if (took > 0) takenBackup.Add((line.Shortname, took));
                if (took < need)
                {
                    RefundBackup(player, takenBackup);
                    takenBackup.Clear();
                    return false;
                }
            }

            return true;
        }

        private static int TakeFromContainer(ItemContainer container, int itemId, int needed)
        {
            if (container?.itemList == null || needed <= 0) return 0;
            int taken = 0;

            for (int i = container.itemList.Count - 1; i >= 0 && taken < needed; i--)
            {
                Item item = container.itemList[i];
                if (!IsEligibleVanillaItem(item, itemId)) continue;

                int takeNow = Mathf.Min(item.amount, needed - taken);
                if (takeNow <= 0) continue;

                if (takeNow >= item.amount)
                {
                    item.RemoveFromContainer();
                    item.Remove();
                }
                else
                {
                    item.UseItem(takeNow);
                }
                taken += takeNow;
            }
            return taken;
        }

        private static void RefundBackup(BasePlayer player, List<(string shortname, int amount)> taken)
        {
            foreach (var pair in taken)
            {
                Item item = ItemManager.CreateByName(pair.shortname, pair.amount);
                if (item == null) continue;
                if (!TryGiveStrict(player, item))
                {
                    item.Drop(player.GetDropPosition(), player.GetDropVelocity());
                }
            }
        }

        private void HandleDeliverOrder(BasePlayer player, UiSession session, string tierKey)
        {
            PlayerOrderState ps = GetOrResetPlayerState(player.userID);
            if (ps.CompletedToday >= settings.DailyOrderLimit)
            {
                session.Notice = Msg(player, "NoticeLimitReached", settings.DailyOrderLimit, settings.ResetLocalHour);
                RenderPanel(player, session);
                return;
            }

            OrderTierConfig tier = settings.Tiers.FirstOrDefault(t => t.Key == tierKey);
            ActiveOrder order = ps.ActiveOrders.FirstOrDefault(o => o.TierKey == tierKey);
            if (tier == null || order == null)
            {
                RenderPanel(player, session);
                return;
            }

            if (Economics == null || !Economics.IsLoaded)
            {
                session.Notice = Msg(player, "NoticeEconomyDown");
                RenderPanel(player, session);
                return;
            }

            if (!TryTakeVanillaItemsAtomic(player, order.Lines, out List<(string shortname, int amount)> takenBackup))
            {
                session.Notice = Msg(player, "NoticeMissingItems");
                RenderPanel(player, session);
                return;
            }

            // Pay coins atomically; refund taken items if deposit fails
            double coins = order.CoinReward;
            if (coins > 0.0)
            {
                bool paid = Convert.ToBoolean(Economics.Call("Deposit", player.userID, (double)coins) ?? false);
                if (!paid)
                {
                    RefundBackup(player, takenBackup);
                    session.Notice = Msg(player, "NoticeEconomyDown");
                    RenderPanel(player, session);
                    return;
                }
            }
            int xpGranted = GrantExperience(player, order.XpReward, "cat_orders_" + tierKey);

            ps.CompletedToday++;
            ps.LifetimeCompleted++;

            // Replace delivered order with a fresh order of the same tier
            int idx = ps.ActiveOrders.IndexOf(order);
            ActiveOrder nextOrder = GenerateOrderForTier(tier);
            if (idx >= 0 && nextOrder != null) ps.ActiveOrders[idx] = nextOrder;
            dataDirty = true;

            string xpStr = xpGranted > 0 ? $" (+{xpGranted} XP)" : string.Empty;
            string quip = PickForemanQuip(player);
            string deliveryMsg = Msg(player, "MsgDelivered", FormatCoins(order.CoinReward), xpStr, quip);
            player.ChatMessage(deliveryMsg);

            // Roll surprise bonus
            int queuedTotal = 0;
            string surpriseSummary = string.Empty;
            if (tier.SurprisePool != null && tier.SurprisePool.Count > 0 && UnityEngine.Random.value <= (float)tier.SurpriseChance)
            {
                BonusEntryConfig bonus = RollWeightedBonus(tier.SurprisePool);
                if (bonus != null)
                {
                    queuedTotal += GrantBonusEntry(player, ps, bonus, out string bonusName);
                    surpriseSummary = bonusName;
                    player.ChatMessage(Msg(player, "MsgSurprise", bonusName));
                }
            }

            if (queuedTotal > 0)
            {
                player.ChatMessage(Msg(player, "MsgPendingAdded", queuedTotal));
            }

            ScheduleDebouncedSave();

            session.Notice = string.IsNullOrEmpty(surpriseSummary)
                ? Msg(player, "NoticeDelivered", FormatCoins(order.CoinReward), xpStr, quip)
                : Msg(player, "NoticeDeliveredSurprise", FormatCoins(order.CoinReward), xpStr, surpriseSummary);
            RenderPanel(player, session);
        }

        private void HandleRerollOrders(BasePlayer player, UiSession session)
        {
            PlayerOrderState ps = GetOrResetPlayerState(player.userID);
            bool isFree = ps.FreeRerollsUsed < settings.DailyFreeRerolls;

            if (!isFree && settings.PaidRerollCost > 0.0)
            {
                if (!TryWithdrawCoins(player, settings.PaidRerollCost))
                {
                    session.Notice = Msg(player, "MsgNotEnoughCoins");
                    RenderPanel(player, session);
                    return;
                }
            }
            else if (isFree)
            {
                ps.FreeRerollsUsed++;
            }

            ps.ActiveOrders.Clear();
            EnsureThreeActiveOrders(ps);
            ScheduleDebouncedSave();

            session.Notice = Msg(player, "MsgRerolled");
            RenderPanel(player, session);
        }

        private void HandleMilestoneRaffle(BasePlayer player, UiSession session, int threshold)
        {
            if (!settings.MilestoneThresholds.Contains(threshold)) return;

            PlayerOrderState ps = GetOrResetPlayerState(player.userID);
            if (ps.CompletedToday < threshold || ps.ClaimedMilestones.Contains(threshold))
            {
                RenderPanel(player, session);
                return;
            }

            bool isFinal = threshold == settings.MilestoneThresholds[settings.MilestoneThresholds.Count - 1];
            List<BonusEntryConfig> pool = isFinal ? settings.FinalMilestonePool : settings.MilestonePool;
            BonusEntryConfig prize = RollWeightedBonus(pool);
            if (prize == null) return;

            ps.ClaimedMilestones.Add(threshold);
            dataDirty = true;

            int queued = GrantBonusEntry(player, ps, prize, out string prizeName);
            ScheduleDebouncedSave();

            string msg = Msg(player, "MsgMilestoneWin", threshold, prizeName);
            player.ChatMessage(msg);
            if (queued > 0) player.ChatMessage(Msg(player, "MsgPendingAdded", queued));

            session.Notice = StripRichTags(msg);
            RenderPanel(player, session);
        }

        private void HandleBuyLeftover(BasePlayer player, UiSession session)
        {
            PlayerOrderState ps = GetOrResetPlayerState(player.userID);
            if (ps.LeftoversBoughtToday >= settings.LeftoverDailyLimit)
            {
                RenderPanel(player, session);
                return;
            }

            if (settings.LeftoverPrice > 0.0 && !TryWithdrawCoins(player, settings.LeftoverPrice))
            {
                session.Notice = Msg(player, "MsgNotEnoughCoins");
                RenderPanel(player, session);
                return;
            }

            LeftoverEntryConfig picked = RollWeightedLeftover(settings.LeftoverPool);
            if (picked == null) return;

            ps.LeftoversBoughtToday++;
            dataDirty = true;

            int queued = GrantItemSpecs(player, ps, picked.Items, out string resolvedName);
            string displayName = !string.IsNullOrEmpty(resolvedName) ? resolvedName : LocalizeTriple(player, picked.NameZh, picked.NameEn, picked.NameRu);

            string chatMsg;
            if (picked.Heartburn)
            {
                ApplyHeartburn(player);
                chatMsg = Msg(player, "MsgLeftoverHeartburn", displayName, Mathf.RoundToInt(settings.HeartburnHydrationLoss), FormatCoins(settings.LeftoverPrice));
            }
            else if (picked.Tier == "jackpot")
            {
                chatMsg = Msg(player, "MsgLeftoverJackpot", displayName);
            }
            else if (picked.Tier == "generous")
            {
                chatMsg = Msg(player, "MsgLeftoverGenerous", displayName);
            }
            else
            {
                chatMsg = Msg(player, "MsgLeftoverNormal", displayName);
            }

            ScheduleDebouncedSave();
            player.ChatMessage(chatMsg);
            if (queued > 0) player.ChatMessage(Msg(player, "MsgPendingAdded", queued));

            session.Notice = StripRichTags(chatMsg);
            RenderPanel(player, session);
        }

        private void ApplyHeartburn(BasePlayer player)
        {
            if (player?.metabolism?.hydration == null || settings.HeartburnHydrationLoss <= 0f) return;
            float cur = player.metabolism.hydration.value;
            float next = Mathf.Max(settings.HeartburnMinHydration, cur - settings.HeartburnHydrationLoss);
            if (next < cur)
            {
                player.metabolism.hydration.value = next;
                player.metabolism.SendChangesToClient();
            }
        }

        private void HandleClaimPending(BasePlayer player, UiSession session)
        {
            PlayerOrderState ps = GetOrResetPlayerState(player.userID);
            if (ps.PendingItems.Count == 0)
            {
                RenderPanel(player, session);
                return;
            }

            int claimed = 0;
            for (int i = ps.PendingItems.Count - 1; i >= 0; i--)
            {
                PendingItem p = ps.PendingItems[i];
                if (p == null || p.Amount <= 0)
                {
                    ps.PendingItems.RemoveAt(i);
                    dataDirty = true;
                    continue;
                }

                int remaining = DeliverRewardAmount(player, p.Kind, p.Id, p.Amount);
                if (remaining <= 0)
                {
                    ps.PendingItems.RemoveAt(i);
                    claimed++;
                    dataDirty = true;
                }
                else if (remaining < p.Amount)
                {
                    p.Amount = remaining;
                    claimed++;
                    dataDirty = true;
                }
            }

            if (claimed > 0)
            {
                ScheduleDebouncedSave();
                string msg = Msg(player, "MsgPendingClaimed", claimed, ps.PendingItems.Count);
                player.ChatMessage(msg);
                session.Notice = msg;
            }
            else
            {
                session.Notice = Msg(player, "MsgPendingStillFull");
            }

            RenderPanel(player, session);
        }

        #endregion

        #region Reward Delivery Helpers

        private int GrantBonusEntry(BasePlayer player, PlayerOrderState ps, BonusEntryConfig bonus, out string displayName)
        {
            displayName = LocalizeTriple(player, bonus.NameZh, bonus.NameEn, bonus.NameRu);
            if (bonus.Coins > 0.0 && Economics != null && Economics.IsLoaded)
            {
                Economics.Call("Deposit", player.userID, bonus.Coins);
            }

            int queued = GrantItemSpecs(player, ps, bonus.Items, out string dynamicPillNames);
            if (!string.IsNullOrEmpty(dynamicPillNames) && bonus.Coins <= 0.0)
            {
                displayName = dynamicPillNames;
            }
            return queued;
        }

        private int GrantItemSpecs(BasePlayer player, PlayerOrderState ps, List<RewardItemSpec> specs, out string dynamicNames)
        {
            dynamicNames = string.Empty;
            if (specs == null || specs.Count == 0) return 0;

            int queued = 0;
            var pickedZaoNames = new List<string>();
            bool hasRandomZao = false;

            foreach (RewardItemSpec spec in specs)
            {
                if (spec == null || spec.Amount <= 0) continue;
                string id = ResolveSpecId(spec, out bool wasRandomZao);
                if (string.IsNullOrWhiteSpace(id)) continue;

                if (wasRandomZao)
                {
                    hasRandomZao = true;
                    string pillName = ZaoPills?.Call("ZaoPills_GetDisplayName", id, player.UserIDString) as string;
                    if (!string.IsNullOrEmpty(pillName))
                    {
                        pickedZaoNames.Add(spec.Amount > 1 ? $"{pillName} x{spec.Amount}" : pillName);
                    }
                }

                int remaining = DeliverRewardAmount(player, spec.Kind, id, spec.Amount);
                if (remaining > 0)
                {
                    ps.PendingItems.Add(new PendingItem
                    {
                        Kind = spec.Kind ?? "vanilla",
                        Id = id,
                        Amount = remaining
                    });
                    dataDirty = true;
                    queued++;
                }
            }

            if (hasRandomZao && pickedZaoNames.Count > 0 && specs.Count == 1)
            {
                dynamicNames = string.Join(" + ", pickedZaoNames);
            }

            return queued;
        }

        private int DeliverRewardAmount(BasePlayer player, string kind, string id, int totalAmount)
        {
            if (string.IsNullOrWhiteSpace(id) || totalAmount <= 0) return 0;
            if (player?.inventory == null) return totalAmount;

            string normKind = (kind ?? "vanilla").ToLowerInvariant();
            bool isSignal = normKind == "heli_signal" || normKind == "tank_signal";
            int chunkMax = totalAmount;
            if (isSignal)
            {
                chunkMax = 1;
            }
            else if (normKind == "vanilla")
            {
                ItemDefinition def = ItemManager.FindItemDefinition(id);
                if (def == null) return totalAmount;
                chunkMax = Math.Max(1, def.stackable);
            }

            int left = totalAmount;
            while (left > 0)
            {
                int req = Math.Min(left, chunkMax);
                Item item = CreateRewardItem(normKind, id, req, player);
                if (item == null && normKind == "zao" && req > 1)
                {
                    chunkMax = 1;
                    req = 1;
                    item = CreateRewardItem(normKind, id, 1, player);
                }
                if (item == null)
                {
                    break;
                }

                int before = item.amount;
                if (before <= 0)
                {
                    item.Remove();
                    break;
                }

                if (TryGiveStrict(player, item))
                {
                    left -= Math.Min(left, before);
                }
                else
                {
                    int rem = Mathf.Clamp(item.amount, 0, before);
                    item.Remove();
                    int accepted = before - rem;
                    if (accepted > 0)
                    {
                        left -= Math.Min(left, accepted);
                    }
                    break;
                }
            }

            return left;
        }

        private static string ResolveSpecId(RewardItemSpec spec, out bool wasRandomZao)
        {
            wasRandomZao = false;
            switch ((spec.Kind ?? "vanilla").ToLowerInvariant())
            {
                case "zao":
                    if (spec.RandomZaoItemIds != null && spec.RandomZaoItemIds.Count > 0)
                    {
                        wasRandomZao = true;
                        return spec.RandomZaoItemIds[UnityEngine.Random.Range(0, spec.RandomZaoItemIds.Count)];
                    }
                    return spec.ZaoItemId;
                case "heli_signal":
                case "tank_signal":
                    return spec.TierKey;
                default:
                    return spec.Shortname;
            }
        }

        private Item CreateRewardItem(string kind, string id, int amount, BasePlayer owner)
        {
            if (string.IsNullOrWhiteSpace(id) || amount <= 0) return null;
            switch ((kind ?? "vanilla").ToLowerInvariant())
            {
                case "zao":
                    if (ZaoPills == null || !ZaoPills.IsLoaded) return null;
                    return ZaoPills.Call("ZaoPills_CreateItem", id, amount, owner) as Item;
                case "heli_signal":
                    if (HeliChallenge == null || !HeliChallenge.IsLoaded) return null;
                    return HeliChallenge.Call("CreateSignal", id) as Item;
                case "tank_signal":
                    if (TankChallenge == null || !TankChallenge.IsLoaded) return null;
                    return TankChallenge.Call("CreateSignal", id) as Item;
                default:
                    return ItemManager.CreateByName(id, amount);
            }
        }

        private static bool TryGiveStrict(BasePlayer player, Item item)
        {
            if (player?.inventory == null || item == null) return false;
            if (item.MoveToContainer(player.inventory.containerMain)) return true;
            if (item.MoveToContainer(player.inventory.containerBelt)) return true;
            return false;
        }

        private bool TryWithdrawCoins(BasePlayer player, double amount)
        {
            if (amount <= 0.0) return true;
            if (Economics == null || !Economics.IsLoaded) return false;
            object balObj = Economics.Call("Balance", player.userID);
            double bal = balObj is double d ? d : 0.0;
            if (bal < amount) return false;
            object ok = Economics.Call("Withdraw", player.userID, amount);
            return ok is bool b && b;
        }

        private int GrantExperience(BasePlayer player, int amount, string source)
        {
            if (amount <= 0 || CatExperience == null || !CatExperience.IsLoaded) return 0;
            object res = CatExperience.Call("AddXp", player.userID, (double)amount, source);
            return res is int n ? n : amount;
        }

        private static BonusEntryConfig RollWeightedBonus(List<BonusEntryConfig> pool)
        {
            if (pool == null || pool.Count == 0) return null;
            int total = 0;
            foreach (BonusEntryConfig e in pool) if (e != null && e.Weight > 0) total += e.Weight;
            if (total <= 0) return pool[0];
            int roll = UnityEngine.Random.Range(0, total);
            int acc = 0;
            foreach (BonusEntryConfig e in pool)
            {
                if (e == null || e.Weight <= 0) continue;
                acc += e.Weight;
                if (roll < acc) return e;
            }
            return pool[pool.Count - 1];
        }

        private static LeftoverEntryConfig RollWeightedLeftover(List<LeftoverEntryConfig> pool)
        {
            if (pool == null || pool.Count == 0) return null;
            int total = 0;
            foreach (LeftoverEntryConfig e in pool) if (e != null && e.Weight > 0) total += e.Weight;
            if (total <= 0) return pool[0];
            int roll = UnityEngine.Random.Range(0, total);
            int acc = 0;
            foreach (LeftoverEntryConfig e in pool)
            {
                if (e == null || e.Weight <= 0) continue;
                acc += e.Weight;
                if (roll < acc) return e;
            }
            return pool[pool.Count - 1];
        }

        #endregion

        #region CUI Rendering (900x570 Centered Modal)

        private void OpenPanel(BasePlayer player)
        {
            if (dataLoadFailed || player == null) return;
            if (!sessions.TryGetValue(player.userID, out UiSession session))
            {
                session = new UiSession { Token = UnityEngine.Random.Range(100000, 999999) };
                sessions[player.userID] = session;
            }
            RenderPanel(player, session);
        }

        private void ClosePanel(BasePlayer player)
        {
            if (player == null) return;
            sessions.Remove(player.userID);
            CuiHelper.DestroyUi(player, PanelName);
        }

        private void RenderPanel(BasePlayer player, UiSession session)
        {
            if (player == null || !player.IsConnected) return;

            PlayerOrderState ps = GetOrResetPlayerState(player.userID);
            string cmd = $"{UiActionCmd} {session.Token} ";

            CuiHelper.DestroyUi(player, PanelName);
            var ui = new CuiElementContainer();

            // Click-outside-to-close backdrop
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

            const string Frame = PanelName + ".Frame";
            const string Win = PanelName + ".Win";
            const float W = 900f;
            const float H = 592f;
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = $"-{W / 2f + 1f} -{H / 2f + 1f}", OffsetMax = $"{W / 2f + 1f} {H / 2f + 1f}" }
            }, PanelName, Frame);

            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, Frame, Win);

            // Header bar (54px)
            AddBox(ui, Win, ColorHeader, 0, 0, W, 54, H);
            AddBox(ui, Win, ColorGoldBar, 0, 0, W, 2, H);
            AddBox(ui, Win, ColorLine, 0, 54, W, 1, H);
            AddText(ui, Win, Msg(player, "Title"), 16, 20, 10, 440, 34, H, TextAnchor.MiddleLeft, ColorTitle);

            // Progress badge + Reroll button + Close
            AddText(ui, Win, Msg(player, "ProgressFmt", ps.CompletedToday, settings.DailyOrderLimit), 13, 470, 12, 185, 30, H, TextAnchor.MiddleRight, ColorGoldText);

            int freeLeft = Mathf.Max(0, settings.DailyFreeRerolls - ps.FreeRerollsUsed);
            string rerollText = freeLeft > 0
                ? Msg(player, "RerollFree", freeLeft)
                : Msg(player, "RerollPaid", FormatCoins(settings.PaidRerollCost));
            AddBtn(ui, Win, rerollText, cmd + "reroll", 670, 12, 174, 30, freeLeft > 0 ? ColorBlue : ColorBtn, freeLeft > 0 ? ColorBlueText : ColorText, 11, H);
            AddBtn(ui, Win, "×", cmd + "close", 854, 12, 30, 30, ColorCrimson, ColorCrimsonText, 16, H);

            // Row 1: Three Order Cards (y=68, h=268, w=278 each, gap=13)
            float[] cardX = { 20f, 311f, 602f };
            string[] accentColors = { ColorGreen, ColorBlue, ColorGoldBar };
            string[] btnColors = { ColorGreen, ColorBlue, ColorGold };
            string[] btnTextColors = { ColorGreenText, ColorBlueText, ColorGoldText };

            bool dailyFull = ps.CompletedToday >= settings.DailyOrderLimit;

            for (int i = 0; i < settings.Tiers.Count && i < 3; i++)
            {
                OrderTierConfig tier = settings.Tiers[i];
                ActiveOrder order = ps.ActiveOrders.FirstOrDefault(o => o.TierKey == tier.Key);
                float x = cardX[i];

                AddBox(ui, Win, ColorCard, x, 68, 278, 268, H);
                AddBox(ui, Win, accentColors[i], x, 68, 278, 3, H);
                AddText(ui, Win, Msg(player, "Tier." + tier.Key), 13, x + 14, 75, 250, 22, H, TextAnchor.MiddleLeft, ColorTitle);
                string flavorText = GetOrderFlavorText(player, order);
                if (!string.IsNullOrEmpty(flavorText))
                {
                    AddText(ui, Win, flavorText, 10, x + 14, 97, 250, 30, H, TextAnchor.MiddleLeft, ColorNotice);
                }
                AddBox(ui, Win, ColorLine, x + 14, 130, 250, 1, H);

                bool allSatisfied = order != null && order.Lines.Count > 0;
                if (order != null)
                {
                    float lineY = 138f;
                    foreach (OrderLine line in order.Lines)
                    {
                        int have = CountVanillaItem(player, line.Shortname);
                        bool ok = have >= line.Amount;
                        if (!ok) allSatisfied = false;

                        string itemName = GetCatalogItemName(player, line.Shortname);
                        string qtyColor = ok ? "#A6E26A" : "#E58075";
                        AddBox(ui, Win, ColorWell, x + 14, lineY, 250, 28, H);
                        AddItemIcon(ui, Win, line.Shortname, x + 18, lineY + 2, 24, 24, H);
                        AddText(ui, Win, itemName, 11, x + 46, lineY, 136, 28, H, TextAnchor.MiddleLeft, ColorText);
                        AddText(ui, Win, $"<color={qtyColor}>{have} / {line.Amount}</color>", 11, x + 182, lineY, 76, 28, H, TextAnchor.MiddleRight, ColorTitle);
                        lineY += 32f;
                    }

                    // Reward & surprise preview
                    AddText(ui, Win, Msg(player, "RewardLine", FormatCoins(order.CoinReward), order.XpReward), 12, x + 14, 236, 250, 22, H, TextAnchor.MiddleLeft, ColorGoldText);
                    AddText(ui, Win, Msg(player, "SurpriseLine", Mathf.RoundToInt((float)(tier.SurpriseChance * 100.0))), 11, x + 14, 258, 250, 18, H, TextAnchor.MiddleLeft, ColorMuted);
                }

                string deliverText;
                string deliverCmd;
                string dBg;
                string dFg;
                if (dailyFull)
                {
                    deliverText = Msg(player, "BtnDailyFull");
                    deliverCmd = string.Empty;
                    dBg = ColorBtnDisabled;
                    dFg = ColorMuted;
                }
                else if (allSatisfied)
                {
                    deliverText = Msg(player, "BtnDeliver");
                    deliverCmd = cmd + "deliver " + tier.Key;
                    dBg = btnColors[i];
                    dFg = btnTextColors[i];
                }
                else
                {
                    deliverText = Msg(player, "BtnNeedItems");
                    deliverCmd = string.Empty;
                    dBg = ColorBtnDisabled;
                    dFg = ColorMuted;
                }

                AddBtn(ui, Win, deliverText, deliverCmd, x + 14, 284, 250, 40, dBg, dFg, 13, H);
            }

            // Row 2: Daily Progress Milestone Raffle Strip (y=350, h=92)
            AddBox(ui, Win, ColorCard, 20, 350, 860, 92, H);
            AddBox(ui, Win, ColorGoldBar, 20, 350, 3, 92, H);
            AddText(ui, Win, Msg(player, "MilestoneTitle"), 12, 34, 358, 620, 22, H, TextAnchor.MiddleLeft, ColorGoldText);

            // Progress bar track on right of title
            float barX = 668f;
            float barW = 196f;
            float fillRatio = Mathf.Clamp01((float)ps.CompletedToday / Mathf.Max(1, settings.DailyOrderLimit));
            AddBox(ui, Win, ColorWell, barX, 364, barW, 10, H);
            if (fillRatio > 0f) AddBox(ui, Win, ColorGoldBar, barX, 364, barW * fillRatio, 10, H);

            // Milestone buttons (up to 4)
            int msCount = Mathf.Min(4, settings.MilestoneThresholds.Count);
            if (msCount > 0)
            {
                float gap = 12f;
                float totalW = 832f;
                float btnW = (totalW - gap * (msCount - 1)) / msCount;
                int finalThreshold = settings.MilestoneThresholds[settings.MilestoneThresholds.Count - 1];

                for (int m = 0; m < msCount; m++)
                {
                    int th = settings.MilestoneThresholds[m];
                    bool claimed = ps.ClaimedMilestones.Contains(th);
                    bool unlocked = ps.CompletedToday >= th;
                    bool isFinal = th == finalThreshold;
                    float bx = 34f + m * (btnW + gap);

                    string label;
                    string bCmd;
                    string bg;
                    string fg;
                    if (claimed)
                    {
                        label = Msg(player, "MsClaimed", th);
                        bCmd = string.Empty;
                        bg = ColorWell;
                        fg = ColorMuted;
                    }
                    else if (unlocked)
                    {
                        label = Msg(player, isFinal ? "MsFinalReady" : "MsReady", th);
                        bCmd = cmd + "milestone " + th;
                        bg = isFinal ? ColorCrimson : ColorGold;
                        fg = isFinal ? ColorCrimsonText : ColorGoldText;
                    }
                    else
                    {
                        label = $"{Msg(player, "MsLocked", th)} ({ps.CompletedToday}/{th})";
                        bCmd = string.Empty;
                        bg = ColorBtnDisabled;
                        fg = ColorMuted;
                    }

                    AddBtn(ui, Win, label, bCmd, bx, 388, btnW, 42, bg, fg, 12, H);
                }
            }

            // Row 3: Canteen Closing Leftover Blind Box + Pending Claim Queue (y=456, h=88)
            bool hasPending = ps.PendingItems.Count > 0;
            float leftW = hasPending ? 640f : 860f;
            AddBox(ui, Win, ColorCard, 20, 456, leftW, 88, H);
            AddBox(ui, Win, ColorCrimson, 20, 456, 3, 88, H);
            AddText(ui, Win, Msg(player, "LeftoverTitle"), 13, 34, 466, leftW - 220f, 24, H, TextAnchor.MiddleLeft, ColorTitle);
            AddText(ui, Win, Msg(player, "LeftoverSub"), 11, 34, 492, leftW - 220f, 40, H, TextAnchor.UpperLeft, ColorMuted);

            bool canBuyLeftover = ps.LeftoversBoughtToday < settings.LeftoverDailyLimit;
            AddBtn(ui, Win,
                canBuyLeftover ? Msg(player, "BtnBuyLeftover", FormatCoins(settings.LeftoverPrice)) : Msg(player, "BtnLeftoverDone"),
                canBuyLeftover ? cmd + "leftover" : string.Empty,
                20f + leftW - 186f, 478, 170, 44,
                canBuyLeftover ? ColorCrimson : ColorBtnDisabled,
                canBuyLeftover ? ColorCrimsonText : ColorMuted,
                12, H);

            if (hasPending)
            {
                AddBox(ui, Win, ColorCard, 672, 456, 208, 88, H);
                AddBox(ui, Win, ColorGreen, 672, 456, 3, 88, H);
                AddBtn(ui, Win, Msg(player, "BtnClaimPending", ps.PendingItems.Count), cmd + "claim",
                    686, 478, 180, 44, ColorGreen, ColorGreenText, 12, H);
            }

            // Footer notice bar (y=558, h=34)
            AddBox(ui, Win, ColorWell, 0, 558, W, 34, H);
            AddBox(ui, Win, ColorLine, 0, 557, W, 1, H);
            bool hasNotice = !string.IsNullOrEmpty(session.Notice);
            string footText = hasNotice ? session.Notice : Msg(player, "FooterDefault", settings.ResetLocalHour);
            AddText(ui, Win, footText, 11, 20, 563, 860, 24, H, TextAnchor.MiddleLeft, hasNotice ? ColorNotice : ColorMuted);

            CuiHelper.AddUi(player, ui);
        }

        private static void AddBox(CuiElementContainer ui, string parent, string color, float x, float y, float w, float h, float winH)
        {
            float bottom = winH - (y + h);
            ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = $"{x} {bottom}", OffsetMax = $"{x + w} {bottom + h}" }
            }, parent);
        }

        private static void AddText(CuiElementContainer ui, string parent, string text, int fontSize, float x, float y, float w, float h, float winH, TextAnchor align, string color)
        {
            float bottom = winH - (y + h);
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = fontSize, Align = align, Color = color },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = $"{x} {bottom}", OffsetMax = $"{x + w} {bottom + h}" }
            }, parent);
        }

        private static void AddItemIcon(CuiElementContainer ui, string parent, string shortname, float x, float y, float w, float h, float winH)
        {
            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def == null) return;
            float bottom = winH - (y + h);
            ui.Add(new CuiElement
            {
                Parent = parent,
                Components =
                {
                    new CuiImageComponent { ItemId = def.itemid, Color = "1 1 1 1" },
                    new CuiRectTransformComponent
                    {
                        AnchorMin = "0 0",
                        AnchorMax = "0 0",
                        OffsetMin = $"{x} {bottom}",
                        OffsetMax = $"{x + w} {bottom + h}"
                    }
                }
            });
        }

        private static void AddBtn(CuiElementContainer ui, string parent, string text, string command, float x, float y, float w, float h, string bg, string fg, int fontSize, float winH)
        {
            float bottom = winH - (y + h);
            ui.Add(new CuiButton
            {
                Button = { Color = bg, Command = command ?? string.Empty },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 0", OffsetMin = $"{x} {bottom}", OffsetMax = $"{x + w} {bottom + h}" },
                Text = { Text = text, FontSize = fontSize, Align = TextAnchor.MiddleCenter, Color = fg }
            }, parent);
        }

        #endregion

        #region Chat & Console Commands

        [ChatCommand("order")]
        private void CmdChatOrder(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || !settings.Enabled) return;
            OpenPanel(player);
        }

        [ConsoleCommand(UiActionCmd)]
        private void CmdUiAction(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !player.IsConnected || !settings.Enabled) return;
            if (!sessions.TryGetValue(player.userID, out UiSession session)) return;

            int token = arg.GetInt(0, 0);
            if (token != session.Token) return;

            float now = Time.realtimeSinceStartup;
            if (actionCooldown.TryGetValue(player.userID, out float last) && now - last < 0.3f) return;
            actionCooldown[player.userID] = now;

            string action = arg.GetString(1, string.Empty).ToLowerInvariant();
            switch (action)
            {
                case "close":
                    ClosePanel(player);
                    break;
                case "deliver":
                    HandleDeliverOrder(player, session, arg.GetString(2, string.Empty).ToLowerInvariant());
                    break;
                case "reroll":
                    HandleRerollOrders(player, session);
                    break;
                case "milestone":
                    HandleMilestoneRaffle(player, session, arg.GetInt(2, 0));
                    break;
                case "leftover":
                    HandleBuyLeftover(player, session);
                    break;
                case "claim":
                    HandleClaimPending(player, session);
                    break;
            }
        }

        [ConsoleCommand("catorders.status")]
        private void CmdConsoleStatus(ConsoleSystem.Arg arg)
        {
            BasePlayer p = arg?.Player();
            if (p != null && !p.IsAdmin && !permission.UserHasPermission(p.UserIDString, PermAdmin)) return;

            if (arg.Args != null && arg.Args.Length > 0 && string.Equals(arg.GetString(0), "names", StringComparison.OrdinalIgnoreCase))
            {
                var sb = new System.Text.StringBuilder();
                foreach (CatalogItemConfig c in settings.Catalog)
                {
                    if (c == null || string.IsNullOrEmpty(c.Shortname)) continue;
                    string zh = ResolveOfficialItemName(c.Shortname, "zh-CN");
                    string en = ResolveOfficialItemName(c.Shortname, "en");
                    string ru = ResolveOfficialItemName(c.Shortname, "ru");
                    sb.AppendLine($"{c.Shortname} | zh={zh} | en={en} | ru={ru}");
                }
                arg.ReplyWith(sb.ToString());
                return;
            }

            int totalCompletedToday = 0;
            string today = GetCurrentDayKey();
            foreach (PlayerOrderState ps in store.Players.Values)
            {
                if (ps != null && ps.DayKey == today) totalCompletedToday += ps.CompletedToday;
            }
            arg.ReplyWith($"CatOrders enabled={settings.Enabled}, day={today}, catalog={settings.Catalog.Count}, trackedPlayers={store.Players.Count}, completedToday={totalCompletedToday}");
        }

        #endregion

        #region Localization & Formatting Helpers

        private string ResolveRustServerLanguage(BasePlayer player)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            if (string.IsNullOrWhiteSpace(code)) return "en";
            if (code.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) || code.Equals("zh-HK", StringComparison.OrdinalIgnoreCase))
                return "zh-TW";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return "zh-CN";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                return "ru";
            return Translate.ValidateServerLanguage(code);
        }

        private string ResolveOfficialItemName(string shortname, string rustLang)
        {
            if (string.IsNullOrEmpty(shortname)) return string.Empty;
            string cacheKey = rustLang + ":" + shortname;
            if (officialNameCache.TryGetValue(cacheKey, out string cached))
                return cached;

            string resolved = string.Empty;
            ItemDefinition def = ItemManager.FindItemDefinition(shortname);
            if (def != null)
            {
                string token = def.displayName?.token;
                if (!string.IsNullOrEmpty(token))
                {
                    string translated = Translate.GetServerTranslation(token, rustLang);
                    if (!string.IsNullOrEmpty(translated))
                        resolved = translated;
                }
                if (string.IsNullOrEmpty(resolved) && rustLang == "en" && !string.IsNullOrEmpty(def.displayName?.english))
                    resolved = def.displayName.english;
            }

            officialNameCache[cacheKey] = resolved;
            return resolved;
        }

        private string GetCatalogItemName(BasePlayer player, string shortname)
        {
            string rustLang = ResolveRustServerLanguage(player);
            string official = ResolveOfficialItemName(shortname, rustLang);
            if (!string.IsNullOrEmpty(official))
                return official;

            if (catalogByShortname.TryGetValue(shortname, out CatalogItemConfig c))
            {
                return LocalizeTriple(player, c.NameZh, c.NameEn, c.NameRu);
            }
            return shortname;
        }

        private string PickForemanQuip(BasePlayer player)
        {
            if (settings.ForemanQuips == null || settings.ForemanQuips.Count == 0) return string.Empty;
            LocalizedQuip q = settings.ForemanQuips[UnityEngine.Random.Range(0, settings.ForemanQuips.Count)];
            return LocalizeTriple(player, q.Zh, q.En, q.Ru);
        }

        private string LocalizeTriple(BasePlayer player, string zh, string en, string ru)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(zh)) return zh;
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(ru)) return ru;
            if (!string.IsNullOrEmpty(en)) return en;
            return zh ?? string.Empty;
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string template = lang.GetMessage(key, this, player?.UserIDString);
            if (args == null || args.Length == 0) return template;
            return string.Format(CultureInfo.InvariantCulture, template, args);
        }

        private static string FormatCoins(double amount)
        {
            double rounded = Math.Round(amount, 2);
            return rounded == Math.Floor(rounded)
                ? ((long)rounded).ToString(CultureInfo.InvariantCulture)
                : rounded.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static string StripRichTags(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var chars = new char[s.Length];
            int idx = 0;
            bool inside = false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '<') { inside = true; continue; }
                if (ch == '>') { inside = false; continue; }
                if (!inside) chars[idx++] = ch;
            }
            return new string(chars, 0, idx);
        }

        #endregion
    }
}
