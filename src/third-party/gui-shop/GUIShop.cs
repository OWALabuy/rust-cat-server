using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Rust;
using Oxide.Core.Configuration;
using Oxide.Core.Libraries;
using Oxide.Core.Libraries.Covalence;
using Steamworks;
using WebSocketSharp;
using Physics = UnityEngine.Physics;

/********************************************************
 *  Follow the status on https://trello.com/b/BCm6PUwK/guishop   __φ(．．)

 *  Credits to Nogrod and Reneb for the original plugin. <Versions up to 1.4.6
 *  Thanks! to Default for maintaining and adding in feature updates over the years.  <versions 1.4.65 to 1.5.9

 *  Current Maintainer: 8/14/2020 Khan#8615 discord ID.  1.6.0  to Present.
 *  Imported Auto Config Updater by WhiteThunder! ◝(⁰▿⁰)◜
 *  Thanks to Baz/Hockeygel/Whispers/Mr.Blue
 * -----------------------------------------------------------

 *  TODO:
 * Add Theme Switcher
 * Add BLuePrint Generation option
 * Add TC or Backpack option to store custom currency (seeking alternative)..
 * Update all Language Translations
 * Add support for Prerequisite item
 * Add Vending Machine Support
 *******************************************************/

/*****
* This release Update 2.1.0
 * Added NPC Checks
 * Updated to latest kits support but hook reversed back to default so was pointless
 * Added missing message response
 * Added Discord Embed Logging for Buy & Sell + Error logging
 *
 * This Update 2.2.0
 * Added SkinID support to custom currency
 * Added Custom Name support to custom currency
 * Added Shop Permissions
 * Slight Load Balance tweak to fix possible reload issues
 * Added Per shop currency options/else uses global defaults.
 * Updated German Lang file (Delete only the old Germ Lang file optional)
 * Added GetCurrency Hook
 * Updated OpenShop Hook
 *
 * This Update 2.2.1
 * Added Per Shop color options for both Display Name and Shop Descriptions
 * Added GUIShop Display Button on Left side. (Feature Request)
 * Added Button Permission
 * Right side config setting option
 * "Offsets Min": "185 18",
 * "Offsets Max": "245 78",
 *
 * This Update 2.2.2
 * Converted GUIShop Button to RGBA format Hex is glitched..
 *
 * This Update 2.2.3
 * Fixed Custom Items with Skin ID issues not being able to be sold.
 *
 * This Update 2.2.31
 * Fixed Custom Commands Issues
 * Added Null checks for custom shop currency id's being blank or null to prevent item/money loss!
 *
 * This update 2.2.40
 * Fully repaired ImageLibrary bugs
 * SkinId support is working properly now for Imagelibrary
 * Added Blueprint support for buy only! Cannot sell.
 * Added manual update command to update the Image URL links accordingly.
 * Update Command Requires Admin permission. is in game command only. 
 * Updated All Lang files to fix the Coal item name typo..
 *
 * This update 2.2.41
 * Added null check for items that cannot be made a blueprint.
 *
 * This update 2.2.42
 * This update fixes ImageLibrary Error on server reboot.
 *
 * This update 2.2.43
 * Patches multi command 
 * Slightly changed discord embed messages to fix multi command issues
 * Added discord Logging feature update to show the spawn cords
 * Added Old config option back {1, 10, 100, 1000} now is a global default setting if none of the others are set.
 * Now supports decimal numbers for economics. 0.33 etc
 * Added Command and Custom Item Buy support as the same item with a true/false toggle.
 * Added Toggle for creating the custom items as there DisplayNames
 *
 * This update 2.2.44 beta update
 * Added a cooldown setting to prevent players from being able to shop right away until x time has passed after each server wipe occurs.
 * Separated buy/sell all buttons into individual config toggle options.
 *
 * This update 2.2.45 beta update
 * Added Limiter Feature for Buy/Sell
 * Both will be enabled by default so set to false if you don't want them on!
 * If you set a cooldown on the item and a limit the cooldown will run each time -
 - they buy an item same for the sell-side they are both separate
 
 * This update 2.2.47 released.
 * Added a cooldown setting to prevent players from being able to shop right away until x time has passed after each server wipe occurs.
 * Separated buy/sell all buttons into individual config toggle options.
 * Added Limiter Feature for Buy/Sell
 * Both will be enabled by default so set to false if you don't want them on!
 * If you set a cooldown on the item and a limit the cooldown will run each time -
 - they buy an item same for the sell-side they are both separate
 * Added Buy/Sell Limit Reset CoolDown options
 * Fixed BUY All button problem caused from update 2.0.10 ( 7 months ago ).
 * Added limits.clear Console Command Requires Admin permission ( for guishop ).
 * clears entire data file for limits ( includes coodlown timers )
 * Added transactions.clear Console Command Requires Admin permission ( for guishop ).
 * clears entire data file for buy/sell cooldowns
 
 * This update 2.2.48
 * Fixed Sell All button issues relating to custom items with skinid's
 * Added Support for multiple npc's to be assigned to shops.
 *
 * This update 2.3.0 / Major HotFix Update!
 * Fixed item leak when taking items from players
 * Fixed Reloading issues where ram usage would keep being taken up from Image Library calls.
 * No longer uses //requires ( due to issues with it )
 * Updated Currency Systems
 * Created Whole new Item Creation methods
 * Created Whole new Item Give methods
 * Updated/re-wrote Get and Take Methods to include new feature support + fix old feature support checks
 * Fixed issues with buying commands when inventory was full
 * Fixed issues with buying items when command strings were not null but empty
 * Fixed Custom Item names not being applied to items bought correctly
 * Updated permission name error response to catch other plugins that improperly code..
 * Preparations for the new HumanNPC plugin in development finished
 * Preparations for the Nomad Shop Plugin NPC done
 * Added Requested Hooks
 * Added Condition Level Support - Condition levels that default to 0 are not supported.
 * Added Allow Or Not Allow selling of used Items
 * All items that are broken are no longer counted for selling in guishop! 
 * All items are preset to max default condition values. ( changing these to 0 will result in items being bought as broken items )
 * Updated Updater Command please run it in-game and make sure you have the guishop.admin perm! /update
 * ( Updater command now only checks for any item condition set to 0 and will auto add the correct value for it if it supports conditions )
 * Added a /resetconditions command for those that need to reset only item config conditions back to defaults.
 * Added Missing Sunglasses to item generation list
 * Adding pooling for UI creation for better performance and faster page switching
 * Added LangAPI translation support for all 30 langs!
 * Added Russian support
 * Updated/fixed all 10 language translations
 * Fixed All Button Error Response issues / limit triggers
 * Added Full genetics support fer buyin' plants & seeds.
 * Added missing lang responses
 * Fixed GUIShop permission issues
 *
 * Update 2.3.1
 * Fixed Player Message Response not showing relating to npcs and shop permissions.
 * Fixed Transparency changer buttons when using NPC shops
 *
 * Update 2.3.2
 * Added New config option and increased Library check count to 15.
 * Fixed players currency money not showing correctly specific to custom currencies per shop.
 * performance update on get method /
 * Fixed message response for custom currencies
 *

 * From version 2.3.2 to 2.3.15, The following issues have been fixed.

Note: If you have not yet updated to 2.3.1 or higher you need to run the /update
* command in-game so that your configs get updated with the latest feature additions/requests.
* Fixed Button Feature update. ( Was missing a page sometimes )
* Substantially reduced Image Library load order times.
* Added a new page switching feature the forward/back buttons will only show 
if there is more than 1 page and if you are not on the last page.

* Fixed Economics bug when trying to use 0.01 as a currency amount for selling.
* Fixed an issue when buying if a player's inventory is full 
it would send the message response saying your inventory is full, not enough space.
But it would still take the money and not give them anything.
* Resolves Custom Stack Size issues
* when using Stack Size Controller ( would end up with more )
* when using stack modifier ( would end up with less sometimes ) etc
* Fixed Another Possible Item Leak problem / ( if an item was not null but failed )
* Fixed shops set to use "custom" and a player attempts to buy something 
with 0 scrap outputting wrong msg response.

* Updated /shop-specific command checks, in regards to permission-based shops.
* Code Cleanup.
* Fixed an issue that occurs specifically with odd server stack sizes.
* Relating to buying items in bulk, players would end up with 1 or two extra sometimes.
( IDK how this didn't get reported months ago as an issue )
* Fixed selling for items with 100% condition and only = 1
Complete list from 2.2.48 to latest release of changes/repairs can be found here
https://umod.org/community/gui-shop/40000-2248-to-2315-update-notes

 * This Update 2.3.16
 * Updated to ignore 3rd party plugin npcs trying to access the shops.
 *
 * Update 2.3.17
 * Added auto wipe for data files on new map saves. ( default is true )
 * Added Experimental Economics support for beta update pending.
 *
 * Update 2.3.18
 * Updated TryGiveChecks work around for fixing snowmobiles not spawning via commands
 *
 * update 2.3.191
 * Fixed limit count starting wrong
 * Fixed A Currency Bug
 * Fixed msg
 *
 * update 2.3.192
 * Fixed selling items that had condition values below 80% not being able to be sold when enabled true.
 *
 * Update 2.3.193
 * Fixed items with custom skin ids not updating / showing correctly inside the UI!
 *
 * Update 2.4.0
 * Now Using Native Facepunch logic for fetching default images + skins for shop items
 * Only using ImageLibrary for very limited things
 * Massive performance boost!
 * Fixed Shop Color Changing / Transparency Changing Bugs not remembering your last Shop TAB
 * Fixed Some Images Not updating in very special use cases
 * Fixed Image Library not loading the order properly after a server restarts
 * Improved Message response outputs in console when / if image library is being waited on/for.
 * Huge performance improvements for when you first load onto a server && when reloading the plugin
 * No longer causes performance/lag spikes on high pop servers when re-loading
 *
 * Update 2.4.2
 * Added /updateold ( in game chat command requires guishop.admin)
for really old configs that did not follow the old update notes from like 11months back??

 * Fixed Default shop to open not being displayed correctly, and just opening the first shop in the list to show player.
 *
 * Update 2.4.3
 * Updated UI Display for Limit Counts so players can see the counter values change now
 * Updated Config support scenarios to expand deeper scenario settings
 * Updated Limits code to support new features
 * Updated UI Systems for showing players by caching as much as possible
 * UI System no longer constantly free's up the pooling resulting in the pool having to be re-created each time increasing garbage collections etc.
 * Higher Pop server should notice some more performance gains the most.
 *
 * Update 2.4.4
 * Added New Experimental Config Options SwapLimitToQuantityBuyLimit & SwapLimitToQuantitySoldLimit
 * Toggling True results in buy quantities subtracting from the total Limit Count instead of subtracting 1
 * Updated all cooldown logic & limits again
 * Added Emergency Hotfix for F1 Commands exploit!
 *
 * Update 2.4.41
 * Now Double Checks Data file systems on Load & Unload
 * Now Properly Checks NPC Ranges for F1 commands on shops with only NPCs setup on them
 * Now Properly Handles F1 Commands and respects shop categories settings + shop item settings
 * F1 Buy / Sell All Functions are now blocked
 * F1 transaction amount support can be specified by the player & respects the currency values
 * F1 Transactions should properly reset cooldowns on items as well without having to open the UI
 * If all global shops are disabled & players have GUIShop.Button perm it will no longer show
 *
 * update 2.4.42
 * fixed /shop command erroring in console if all shop categories have been disabled.
 * Added New config toggle [JsonProperty("Shop - GUIShop Enable Background Image")]
public bool BackgroundImage = true;
 * Added up to 16 shop tabs in a single row now & supports 2 rows now totalling 32 shops
 *
 * Update 2.4.43
 * Fixed an issue with 2 config toggle settings relating to SR & E
 * Updated UI System to support 2 more shop fields & cleaned up generation code a bit
 * Added up to 17 shop tabs in a single row now & supports 2 rows now totalling 34! shops
 * Couple minor bug fixes where for the shop was null in a weird use case.
 * Fixed a msg response saying bought 0 even though you got the items & it took the money properly.
 *
 * Update 2.4.44
 * Fixed GUIShop button & updated some text.
 *
 * Update 2.4.45
 * Performance Update
 * Fixed /shop NRE
 * Other Tweaks / Fixes in regards to giving out currency specifically
 * Updated for Staging changes
 *
 * Update 2.4.46
 * permission guishop.blockbypass is now only for global /shop's ( to shop while at monuments etc )
 * Fixed NPC shops from not being excluded in CanBuild Checks.
 * Removed redundant checks in console commands.
 * Lets noescape handle blocking if installed.
 *
 * Update 2.4.47
 * Updated method name facepunch changed from FindItemsByItemName to FindItemByItemName.
*/

namespace Oxide.Plugins
{
    [Info("GUIShop", "Khan", "2.4.51")]
    [Description("GUI Shop Supports all known Currency, with NPC support - Re-Write Edition 2")]
    public class GUIShop : RustPlugin
    {
        #region References

        [PluginReference] Plugin Economics, Kits, ImageLibrary, ServerRewards, LangAPI, HeliChallenge, TankChallenge, ShopRecycling, OilRigWaves, ServerItemIcons;

        #endregion

        #region Fields

        private bool _isRestart = true;
        private bool _isShopReady;
        private bool _isLangAPIReady;
        private bool _isEconomicsLimits;
        private bool _isEconomicsDebt;
        private KeyValuePair<int, int> _balanceLimits;
        private Dictionary<string, string> _imageListGUIShop;
        private List<KeyValuePair<string, ulong>> _guishopItemIcons;

        private const string GUIShopOverlayName = "GUIShopOverlay";
        private const string GUIShopContentName = "GUIShopContent";
        private const string GUIShopDescOverlay = "GUIShopDescOverlay";
        private const string GUIShopColorPicker = "GUIShopColorPicker";
        private const string BlockAllow = "guishop.blockbypass";
        private const string Use = "guishop.use";
        private const string Admin = "guishop.admin";
        //private const string Vip = "guishop.vip";
        private const string Color = "guishop.color";
        private const string Button = "guishop.button";

        private int _imageLibraryCheck = 0;
        private Hash<ulong, int> _shopPage = new Hash<ulong, int>();
        private Dictionary<ulong, Dictionary<string, double>> _sellCoolDownData;
        private Dictionary<ulong, Dictionary<string, double>> _buyCooldownData;
        private Dictionary<ulong, Dictionary<string, double>> _buyLimitResetCoolDownData;
        private Dictionary<ulong, Dictionary<string, double>> _sellLimitResetCoolDownData;
        private Dictionary<string, ulong> _boughtData;
        private Dictionary<string, ulong> _soldData;
        private Dictionary<ulong, ItemLimit> _limitsData;
        readonly Dictionary<string, string> _headers = new Dictionary<string, string> {{"Content-Type", "application/json"}};
        private List<MonumentInfo> _monuments = new List<MonumentInfo>();
        private bool _configChanged;
        private int playersMask = LayerMask.GetMask("Player (Server)");

        //Caching Shop Images.
        private const string GUIShopWelcomeImage = "GUIShopWelcome";
        private const string GUIShopBackgroundImage = "GUIShopBackground";
        private const string GUIShopAmount1Image = "GUIShopAmount1";
        private const string GUIShopAmount2Image = "GUIShopAmount2";
        private const string GUIShopBuyImage = "GUIShopBuy";
        private const string GUIShopSellImage = "GUIShopSell";
        private const string GUIShopBackArrowImage = "GUIShopBackArrow";
        private const string GUIShopForwardArrowImage = "GUIShopForwardArrow";
        private const string GUIShopCloseImage = "GUIShopClose";
        private const string GUIShopShopButton = "GUIShopButton";

        //Auto Close
        private HashSet<string> playerGUIShopUIOpen = new HashSet<string>();

        private Dictionary<string, PlayerUISetting> _playerUIData;
        private string _uiSettingChange = "Text";
        private bool _imageChanger;
        private double Transparency = 0.95;
        private PluginConfig _config;
        private static GUIShop _instance;

        //Shop Button
        private HashSet<string> _playerDisabledButtonData;

        private readonly Dictionary<string, string> _corrections = new Dictionary<string, string>
        {
            {"sunglasses02black", "Sunglasses Style 2"},
            {"sunglasses02camo", "Sunglasses Camo"},
            {"sunglasses02red", "Sunglasses Red"},
            {"sunglasses03black", "Sunglasses Style 3"},
            {"sunglasses03chrome", "Sunglasses Chrome"},
            {"sunglasses03gold", "Sunglasses Gold"},
            {"twitchsunglasses", "Sunglasses Purple"},
            {"innertube", "Inner Tube"},
            {"innertube.horse", "Inner Tube Horse"},
            {"innertube.unicorn", "Inner Tube Unicorn"},
        };

        #endregion

        #region Config

        private readonly HashSet<string> _exclude = new HashSet<string>
        {
            "vehicle.chassis",
            "vehicle.module"
        };

        internal class PluginConfig : SerializableConfiguration
        {
            [JsonProperty("Safe recycling item keys")]
            public List<string> SafeRecyclingItems = new List<string>();

            [JsonProperty("Carefully Edit This")]
            public CarefullyEdit Time = new CarefullyEdit();
            
            [JsonProperty("Wipe GUIShop Data files on Map Changes / Server Wipes & if server save file is deleted")]
            public bool AutoWipe = true;

            [JsonProperty("Sets the ImageLibrary Counter Check ( Set higher if needed for server restarts )")]
            public int ImageLibraryCounter = 15;

            [JsonProperty("Enable Discord Buy Transaction Logging")]
            public bool EnableDiscordLogging;

            [JsonProperty("Enable Discord Sell Transaction Logging")]
            public bool EnableDiscordSellLogging;

            [JsonProperty("Discord Webhook URL")]
            public string DiscordWebHookURL = "";

            [JsonProperty("Discord Embed Color")]
            public string DiscordColor = "#483D8B";

            [JsonProperty("Discord Author Image")]
            public string DiscordAuthorImage = "https://assets.umod.org/images/icons/plugin/5f80fe12851f5.png";

            [JsonProperty("Discord Embed Icon")] 
            public string DiscordAuthorName = "GUIShop";

            [JsonProperty("Set Default Global Shop to open")]
            public string DefaultShop = "Commands";

            [JsonProperty("Sets shop command")] 
            public string shopcommand = "shop";

            [JsonProperty("Sets Vehicle Spawn Distance")]
            public float SpawnDistance = 15f;

            [JsonProperty("Switches to Economics as default curency")]
            public bool Economics = true;

            [JsonProperty("Switches to ServerRewards as default curency")]
            public bool ServerRewards = false;

            [JsonProperty("Switches to Custom as default curency")]
            public bool CustomCurrency = false;

            [JsonProperty("Allow Custom Currency Sell Of Used Items")]
            public bool CustomCurrencyAllowSellOfUsedItems;

            [JsonProperty("Custom Currency Item ID")]
            public int CustomCurrencyID = -932201673;

            [JsonProperty("Custom Currency Skin ID")]
            public ulong CustomCurrencySkinID = 0;

            [JsonProperty("Custom Currency Name")]
            public string CustomCurrencyName = "";

            [JsonProperty("Allows you to specify which containers you can sell items from")]
            public InventoryTypes AllowedSellContainers = InventoryTypes.ContainerAll;

            [JsonProperty("Enable Shop Buy All Button")]
            public bool BuyAllButton = true;

            [JsonProperty("Enable Shop Sell All Button")]
            public bool SellAllButton = true;

             [JsonProperty("Sets the buy/Sell button amounts + how many buttons")]
             public int[] steps = { 1, 10, 100, 1000 };

            [JsonProperty("Player UI display")] 
            public bool PersonalUI = false;

            [JsonProperty("Block Monuments")] 
            public bool BlockMonuments = false;

            [JsonProperty("If true = Images, If False = Text Labels")]
            public bool UIImageOption = false;

            [JsonProperty("NPC Distance Check")] 
            public float NPCDistanceCheck = 2.5f;

            [JsonProperty("Enable NPC Auto Open")] 
            public bool NPCAutoOpen = false;

            [JsonProperty("Enable GUIShop NPC Msg's")]
            public bool NPCLeaveResponse = false;

            [JsonProperty("GUI Shop - Welcome MSG")]
            public string WelcomeMsg = "WELCOME TO GUISHOP ◝(⁰▿⁰)◜";

            [JsonProperty("Shop - Buy Price Label")]
            public string BuyLabel = "Buy Price";

            [JsonProperty("Shop - Amount1 Label1")]
            public string AmountLabel = "Amount";

            [JsonProperty("Shop - Sell $ Label")] 
            public string SellLabel = "Sell $";

            [JsonProperty("Shop - Amount2 Label2")]
            public string AmountLabel2 = "Amount";

            [JsonProperty("Shop - Back Button Text")]
            public string BackButtonText = "<<";

            [JsonProperty("Shop - Forward Button Text")]
            public string ForwardButtonText = ">>";

            [JsonProperty("Shop - Close Label")] 
            public string CloseButtonlabel = "CLOSE";

            [JsonProperty("Shop - GUIShop Welcome Url")]
            public string GuiShopWelcomeUrl = "https://i.imgur.com/RcLdEly.png";
            
            [JsonProperty("Shop - GUIShop Enable Background Image")]
            public bool BackgroundImage = true;

            [JsonProperty("Shop - GUIShop Background Image Url")]
            public string BackgroundUrl = "https://i.imgur.com/Jej3cwR.png";

            [JsonProperty("Shop - Sets any shop items to this image if image link does not exist.")]
            public string IconUrl = "https://imgur.com/BPM9UR4.png";

            [JsonProperty("Shop - Shop Buy Icon Url")]
            public string BuyIconUrl = "https://imgur.com/oeVUwCy.png";

            [JsonProperty("Shop - Shop Amount Left Url")]
            public string AmountUrl = "https://imgur.com/EKtvylU.png";

            [JsonProperty("Shop - Shop Amount Right Url")]
            public string AmountUrl2 = "https://imgur.com/EKtvylU.png";

            [JsonProperty("Shop - Shop Sell Icon Url")]
            public string SellIconUrl = "https://imgur.com/jV3hEHy.png";

            [JsonProperty("Shop - Shop Back Arrow Url")]
            public string BackButtonUrl = "https://imgur.com/zNKprM1.png";

            [JsonProperty("Shop - Shop Forward Arrow Url")]
            public string ForwardButtonUrl = "https://imgur.com/qx9syT5.png";

            [JsonProperty("Shop - Close Image Url")]
            public string CloseButton = "https://imgur.com/IK5yVrW.png";

            [JsonProperty("Shop GUI Button")]
            public GUIButton GUI = new GUIButton();

            [JsonProperty("GUIShop Configurable UI colors (First 8 Colors!)")]
            public HashSet<string> ColorsUI = new HashSet<string>();

            [JsonProperty("Set Default Shop Buy Color")]
            public string BuyColor = "#FFFFFF";

            [JsonProperty("Set Default Shop Sell Color")]
            public string SellColor = "#FFFFFF";

            [JsonProperty("Set Default Shop Text Color")]
            public string TextColor = "#FFFFFF";

            [JsonProperty("Was Saved Don't Touch!")]
            public bool WasSaved;

            [JsonProperty("Shop - Shop Categories")]
            public Dictionary<string, ShopCategory> ShopCategories = new Dictionary<string, ShopCategory>();

            [JsonProperty("Shop - Shop List")] 
            public Dictionary<string, ShopItem> ShopItems = new Dictionary<string, ShopItem>();

            public string ToJson() => JsonConvert.SerializeObject(this);
            public Dictionary<string, object> ToDictionary() => JsonConvert.DeserializeObject<Dictionary<string, object>>(ToJson());
        }

        public class ShopItem
        {
            public string DisplayName;
            public bool CraftAsDisplayName = false;
            public bool AllowCosmeticSkins = false;
            // Exact definition and skin for products whose native carrier is also used by other plugins.
            public bool RequireExactIdentity = false;
            public bool AllowNativeFoodMetadata = false;
            public bool AllowNativeFrequencyMetadata = false;
            public string ItemProvider = "";
            public bool UseProviderConditionFactor = false;
            public string Shortname;
            public int ItemId;
            public bool MakeBlueprint = false;
            public bool AllowSellOfUsedItems = false;
            public float Condition;
            public bool EnableBuy = true;
            public bool EnableSell = true;
            public string Image = "";
            public double SellPrice;
            public double BuyPrice;
            public int BuyCooldown;
            public int SellCooldown;
            public int[] BuyQuantity = {};
            public int[] SellQuantity = {};

            //public string Prerequisite;
            public int BuyLimit = 0;
            public int BuyLimitResetCoolDown = 0;
            public bool SwapLimitToQuantityBuyLimit;
            public int SellLimit = 0;
            public int SellLimitResetCoolDown = 0;
            public bool SwapLimitToQuantitySoldLimit;
            public string KitName = "";
            public List<string> Command = new List<string>();
            public bool RunCommandAndCustomShopItem = false;
            public List<char> GeneTypes = new List<char>();
            public ulong SkinId;

            public double GetSellPrice(string playerId="")
            {
                var hook = Interface.CallHook("GUIShopSellPrice", JObject.FromObject(this), (string)playerId);
                return hook != null ? (double)hook : SellPrice;
            }

            public double GetBuyPrice(string playerId="")
            {
                var hook = Interface.CallHook("GUIShopBuyPrice", JObject.FromObject(this), (string)playerId);
                return hook != null ? (double)hook : BuyPrice;
            }
        }

        public class ShopCategory
        {
            public string DisplayName;
            public string DisplayNameColor = null;
            public string Description;
            public string DescriptionColor = null;
            public string Permission = "";
            [JsonIgnore]
            public string PrefixPermission => "guishop." + Permission;
            public string Currency = "";
            public bool CustomCurrencyAllowSellOfUsedItems;
            public string CustomCurrencyNames = "";
            public int CustomCurrencyIDs = -0;
            public ulong CustomCurrencySkinIDs = 0;
            public bool EnabledCategory;

            //public bool BluePrints;
            public bool EnableNPC;
            public string NPCId = "";
            public List<string> NpcIds = new List<string>();
            public HashSet<string> Items = new HashSet<string>();
            [JsonIgnore] public Dictionary<string, ShopItem> ShopItems;
        }

        public class ItemLimit
        {
            public Dictionary<string, int> BLimit = new Dictionary<string, int>();
            public Dictionary<string, int> SLimit = new Dictionary<string, int>();
            public bool CheckSellLimit(string item, int amount)
            {
                if (!SLimit.ContainsKey(item))
                {
                    SLimit[item] = 0;
                }

                return SLimit[item] >= amount;
            }
            public void IncrementSell(string item, int amount, bool toggle)
            {
                if (!toggle)
                    SLimit[item]++;
                else
                    SLimit[item] += amount;
            }

            public bool CheckBuyLimit(string item, int amount)
            {
                if (!BLimit.ContainsKey(item))
                {
                    BLimit[item] = 0;
                }

                return BLimit[item] >= amount;
            }
            public void IncrementBuy(string item, int amount, bool toggle)
            {
                if (!toggle)
                    BLimit[item]++;
                else
                    BLimit[item] += amount;
            }
        }

        private class PlayerUISetting
        {
            public double Transparency;
            public string SellBoxColors;
            public string BuyBoxColors;
            public string UITextColor;
            public double RangeValue;
            public bool ImageOrText;
            public string ShopKey;
        }

        public class GUIButton
        {
            [JsonProperty(PropertyName = "Image")]
            public string Image = "https://i.imgur.com/hc0qPet.png";

            [JsonProperty(PropertyName = "Background color (RGBA format)")]
            public string Color = "1 0.96 0.88 0.15";

            [JsonProperty(PropertyName = "GUI Button Position")]
            public Position GUIButtonPosition = new Position();
            public class Position
            {
                [JsonProperty(PropertyName = "Anchors Min")]
                public string AnchorsMin = "0.5 0.0";

                [JsonProperty(PropertyName = "Anchors Max")]
                public string AnchorsMax = "0.5 0.0";

                [JsonProperty(PropertyName = "Offsets Min")]
                public string OffsetsMin = "-265 18";

                [JsonProperty(PropertyName = "Offsets Max")]
                public string OffsetsMax = "-205 78";
            }
        }

        public class CarefullyEdit
        {
            public string WipeTime = DateTime.Now.ToString("u");
            public string LastWipe = DateTime.Now.ToString("u");
            [JsonProperty("Sets time before shops can be used after the server wipes")]
            public float CanShopIn = 300f;
        }

        private void CheckConfig()
        {
            if (!_config.ShopCategories.ContainsKey("Commands"))
            {
                _config.ShopCategories.Add("Commands", new ShopCategory
                {
                    DisplayName = "Commands",
                    DisplayNameColor = null,
                    Description = "You currently have {0} coins to spend in the commands shop",
                    DescriptionColor = null,
                    Permission = "",
                    Currency = "",
                    CustomCurrencyNames = "",
                    CustomCurrencyIDs = -0,
                    CustomCurrencySkinIDs = 0,
                    EnabledCategory = true,
                    //BluePrints = false
                });
                //_configChanged = true;
            }

            if (_config.ShopCategories.ContainsKey("Commands") && !_config.ShopItems.ContainsKey("Minicopter") &&
                !_config.ShopItems.ContainsKey("Sedan") && !_config.ShopItems.ContainsKey("Airdrop Call"))
            {
                _config.ShopItems.Add("Minicopter", new ShopItem
                {
                    DisplayName = "Minicopter",
                    Shortname = "minicopter",
                    CraftAsDisplayName = false,
                    MakeBlueprint = false,
                    EnableBuy = true,
                    EnableSell = false,
                    Image = "https://i.imgur.com/vI6LwCZ.png",
                    Condition = 0,
                    BuyPrice = 1.0,
                    SellPrice = 1.0,
                    BuyCooldown = 0,
                    SellCooldown = 0,
                    BuyQuantity = {},
                    SellQuantity = {},
                    BuyLimit = 0,
                    BuyLimitResetCoolDown = 0,
                    SellLimit = 0,
                    SellLimitResetCoolDown = 0,
                    KitName = "",
                    Command = new List<string> {"spawn minicopter \"$player.x $player.y $player.z\""},
                    RunCommandAndCustomShopItem = false,
                    SkinId = 0,
                });

                _config.ShopItems.Add("Sedan", new ShopItem
                {
                    DisplayName = "Sedan",
                    Shortname = "sedan",
                    CraftAsDisplayName = false,
                    MakeBlueprint = false,
                    EnableBuy = true,
                    EnableSell = false,
                    Image = "",
                    Condition = 0,
                    BuyPrice = 1.0,
                    SellPrice = 1.0,
                    BuyCooldown = 0,
                    SellCooldown = 0,
                    BuyQuantity = {},
                    SellQuantity = {},
                    BuyLimit = 0,
                    BuyLimitResetCoolDown = 0,
                    SellLimit = 0,
                    SellLimitResetCoolDown = 0,
                    KitName = "",
                    Command = new List<string> {"spawn sedan \"$player.x $player.y $player.z\""},
                    RunCommandAndCustomShopItem = false,
                    SkinId = 0,
                });

                _config.ShopItems.Add("Airdrop Call", new ShopItem
                {
                    DisplayName = "Airdrop Call",
                    Shortname = "airdrop.call",
                    ItemId = 1397052267,
                    CraftAsDisplayName = false,
                    MakeBlueprint = false,
                    EnableBuy = true,
                    EnableSell = false,
                    Image = "",
                    Condition = 0,
                    BuyPrice = 1.0,
                    SellPrice = 1.0,
                    BuyCooldown = 0,
                    SellCooldown = 0,
                    BuyQuantity = {},
                    SellQuantity = {},
                    BuyLimit = 0,
                    BuyLimitResetCoolDown = 0,
                    SellLimit = 0,
                    SellLimitResetCoolDown = 0,
                    KitName = "",
                    Command = new List<string> {"inventory.giveto $player.id supply.signal"},
                    RunCommandAndCustomShopItem = false,
                    SkinId = 0,
                });

                _config.ShopCategories["Commands"].Items.Add("Minicopter");
                _config.ShopCategories["Commands"].Items.Add("Sedan");
                _config.ShopCategories["Commands"].Items.Add("Airdrop Call");
            }

            foreach (var item in _config.ShopItems.Values)
            {
                if (item.ItemId == 0 && !string.IsNullOrEmpty(item.Shortname) && ItemManager.FindItemDefinition(item.Shortname) != null)
                {
                    item.ItemId = ItemManager.FindItemDefinition(item.Shortname).itemid;
                    _configChanged = true;
                }
            }

            foreach (ItemDefinition item in ItemManager.itemList)
            {
                string categoryName = item.category.ToString();

                ShopCategory shopCategory;

                if (!_config.ShopCategories.TryGetValue(categoryName, out shopCategory))
                {
                    _config.ShopCategories[categoryName] = shopCategory = new ShopCategory
                    {
                        DisplayName = item.category.ToString(),
                        DisplayNameColor = null,
                        Description = "You currently have {0} coins to spend in the " + item.category + " shop",
                        DescriptionColor = null,
                        Permission = "",
                        Currency = "",
                        CustomCurrencyAllowSellOfUsedItems = false,
                        CustomCurrencyNames = "",
                        CustomCurrencyIDs = -0,
                        CustomCurrencySkinIDs = 0,
                        EnabledCategory = true,
                        //BluePrints = false
                    };

                    //_configChanged = true;
                }

                string displayname = _corrections.ContainsKey(item.shortname) ? _corrections[item.shortname] : item.displayName.english;

                if (_exclude.Contains(item.shortname)) continue;

                if (!shopCategory.Items.Contains(displayname) && !_config.WasSaved)
                {
                    shopCategory.Items.Add(displayname);

                    _configChanged = true;
                }

                if (_config.ShopItems.ContainsKey(displayname) && _config.ShopItems[displayname].ItemId == 0)
                {
                    _config.ShopItems[displayname].ItemId = item.itemid;
                    _configChanged = true;
                }

                if (!_config.ShopItems.ContainsKey(displayname))
                {
                    _config.ShopItems.Add(displayname, new ShopItem
                    {
                        DisplayName = displayname,
                        CraftAsDisplayName = false,
                        Shortname = item.shortname,
                        MakeBlueprint = false,
                        AllowSellOfUsedItems = false,
                        Condition = item.condition.max,
                        EnableBuy = true,
                        EnableSell = true,
                        Image = "",
                        BuyPrice = 1.0,
                        SellPrice = 1.0,
                        BuyCooldown = 0,
                        SellCooldown = 0,
                        BuyQuantity = {},
                        SellQuantity = {},
                        BuyLimit = 0,
                        BuyLimitResetCoolDown = 0,
                        SellLimit = 0,
                        SellLimitResetCoolDown = 0,
                        KitName = "",
                        Command = new List<string>(),
                        RunCommandAndCustomShopItem = false,
                        SkinId = 0,
                        // Image = "https://rustlabs.com/img/items180/" + item.shortname + ".png"
                    });
                    _configChanged = true;
                }
            }

            if (_config.ColorsUI.Count <= 0)
            {
                _config.ColorsUI = new HashSet<string> {"#A569BD", "#2ECC71", "#E67E22", "#3498DB", "#E74C3C", "#F1C40F", "#F4F6F7", "#00FFFF"};
            }

            foreach (var key in _config.ShopCategories.Values)
            {
                if (!string.IsNullOrEmpty(key.NPCId))
                {
                    if (!key.NpcIds.Contains(key.NPCId))
                        key.NpcIds.Add(key.NPCId);

                    PrintWarning($"Auto Moved, Warning! This config option is being removed soon do not use! NPCId");
                    key.NPCId = String.Empty;
                    _configChanged = true;
                }
            }

            if (_configChanged)
            {
                _config.WasSaved = true;
                SaveConfig();
            }
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();

            try
            {
                _config = Config.ReadObject<PluginConfig>();

                if (_config == null)
                {
                    PrintToConsole($"Generating Config File for GUIShop");
                    throw new JsonException();
                }

                if (MaybeUpdateConfig(_config))
                {
                    PrintWarning("Configuration appears to be outdated; updating and saving");
                    SaveConfig();
                }
            }
            catch (Exception ex)
            {
                PrintWarning("Failed to load config file (is the config file corrupt?) (" + ex.Message + ")");
            }
        }

        protected override void LoadDefaultConfig() => _config = new PluginConfig();

        protected override void SaveConfig()
        {
            PrintToConsole($"Configuration changes saved to {Name}.json");
            Config.WriteObject(_config, true);
        }

        #region Updater

        internal class SerializableConfiguration
        {
            public string ToJson() => JsonConvert.SerializeObject(this);

            public Dictionary<string, object> ToDictionary() => JsonHelper.Deserialize(ToJson()) as Dictionary<string, object>;
        }

        private static class JsonHelper
        {
            public static object Deserialize(string json) => ToObject(JToken.Parse(json));

            private static object ToObject(JToken token)
            {
                switch (token.Type)
                {
                    case JTokenType.Object:
                        return token.Children<JProperty>().ToDictionary(prop => prop.Name, prop => ToObject(prop.Value));
                    case JTokenType.Array:
                        return token.Select(ToObject).ToList();

                    default:
                        return ((JValue) token).Value;
                }
            }
        }

        private bool MaybeUpdateConfig(SerializableConfiguration config)
        {
            var currentWithDefaults = config.ToDictionary();
            var currentRaw = Config.ToDictionary(x => x.Key, x => x.Value);
            return MaybeUpdateConfigDict(currentWithDefaults, currentRaw);
        }

        private bool MaybeUpdateConfigDict(Dictionary<string, object> currentWithDefaults, Dictionary<string, object> currentRaw)
        {
            bool changed = false;

            foreach (var key in currentWithDefaults.Keys)
            {
                object currentRawValue;
                if (currentRaw.TryGetValue(key, out currentRawValue))
                {
                    var defaultDictValue = currentWithDefaults[key] as Dictionary<string, object>;
                    var currentDictValue = currentRawValue as Dictionary<string, object>;

                    if (defaultDictValue != null)
                    {
                        if (currentDictValue == null)
                        {
                            currentRaw[key] = currentWithDefaults[key];
                            changed = true;
                        }
                        else if (MaybeUpdateConfigDict(defaultDictValue, currentDictValue))
                            changed = true;
                    }
                }
                else
                {
                    currentRaw[key] = currentWithDefaults[key];
                    changed = true;
                }
            }

            return changed;
        }

        #endregion

        #endregion

        #region Storage

        private bool _dataLoadFailed;

        private T LoadSingleDataFile<T>(string dataPath, DynamicConfigFile file) where T : class, new()
        {
            if (file == null || !Interface.Oxide.DataFileSystem.ExistsDatafile(dataPath))
            {
                return new T();
            }

            try
            {
                T loaded = file.ReadObject<T>();
                if (loaded == null)
                {
                    _dataLoadFailed = true;
                    PrintError($"GUIShop data file '{dataPath}' exists but deserialized to null; locking SaveData to protect original files.");
                    return new T();
                }

                return loaded;
            }
            catch (Exception ex)
            {
                _dataLoadFailed = true;
                PrintError($"GUIShop failed reading data file '{dataPath}'; locking SaveData to protect original files: {ex.Message}");
                return new T();
            }
        }

        private void LoadData()
        {
            _dataLoadFailed = false;
            _buyCooldownData = LoadSingleDataFile<Dictionary<ulong, Dictionary<string, double>>>(nameof(GUIShop) + "/BuyCooldowns", _buyCoolDowns);
            _sellCoolDownData = LoadSingleDataFile<Dictionary<ulong, Dictionary<string, double>>>(nameof(GUIShop) + "/SellCooldowns", _sellCoolDowns);
            _buyLimitResetCoolDownData = LoadSingleDataFile<Dictionary<ulong, Dictionary<string, double>>>(nameof(GUIShop) + "/BuyLimitResetCoolDowns", _buyLimitResetCoolDowns);
            _sellLimitResetCoolDownData = LoadSingleDataFile<Dictionary<ulong, Dictionary<string, double>>>(nameof(GUIShop) + "/SellLimitResetCoolDowns", _sellLimitResetCoolDowns);
            _boughtData = LoadSingleDataFile<Dictionary<string, ulong>>(nameof(GUIShop) + "/Purchases", _bought);
            _soldData = LoadSingleDataFile<Dictionary<string, ulong>>(nameof(GUIShop) + "/Sales", _sold);
            _limitsData = LoadSingleDataFile<Dictionary<ulong, ItemLimit>>(nameof(GUIShop) + "/Limits", _limits);
            _playerUIData = LoadSingleDataFile<Dictionary<string, PlayerUISetting>>(nameof(GUIShop) + "/GUIShopPlayerConfigs", _playerData);
            _playerDisabledButtonData = LoadSingleDataFile<HashSet<string>>(nameof(GUIShop) + "/GUIShopButtonSettings", _buttonData);
        }

        private void SaveData()
        {
            if (_dataLoadFailed)
            {
                return;
            }

            try
            {
                _buyCoolDowns.WriteObject(_buyCooldownData);
                _sellCoolDowns.WriteObject(_sellCoolDownData);
                _buyLimitResetCoolDowns.WriteObject(_buyLimitResetCoolDownData);
                _sellLimitResetCoolDowns.WriteObject(_sellLimitResetCoolDownData);
                _bought.WriteObject(_boughtData);
                _sold.WriteObject(_soldData);
                _limits.WriteObject(_limitsData);
                _playerData.WriteObject(_playerUIData);
                _buttonData.WriteObject(_playerDisabledButtonData);
            }
            catch (Exception ex)
            {
                PrintError("GUIShop SaveData failed: " + ex.Message);
            }
        }

        #endregion

        #region Lang File Messages

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"PlayerShopUnavailable", "Shop unavailable. Contact staff."},
                {"RecyclingButton", "Quick-Sell"},
                {"RecyclingShopUnavailable", "Quick-Sell unavailable."},
                {"ItemProviderUnavailable", "This item is temporarily unavailable."},
                {"ItemProviderDeliveryFailed", "Couldn't deliver {0} item(s). Purchase price refunded."},
                {"RecyclingUnavailable", "Quick-Sell unavailable. Try again later."},
                {"NoSellableItems", "No sellable items found in your main inventory."},
                {"RecyclingVeto", "You can't use the shop right now."},

                {"UI.Welcome", "CatServer PVE · Facility Shop"},
                {"UI.BuyLabel", "Buy"},
                {"UI.SellLabel", "Sell"},
                {"UI.AmountLabel", "Qty"},
                {"UI.AmountLabel2", "Qty"},
                {"UI.BackButton", "Prev"},
                {"UI.ForwardButton", "Next"},
                {"UI.CloseButton", "Close"},
                {"UI.All", "All"},
                {"UI.Settings", "Personal UI Settings"},
                {"UI.TextColor", "Set Text Color"},
                {"UI.Toggle", "Toggle"},
                {"UI.SellColor", "Sell Color"},
                {"UI.BuyColor", "Buy Color"},
                {"UI.BuyCooldown", "Buy cooldown: {0}"},
                {"UI.SellCooldown", "Sell cooldown: {0}"},
                {"UI.BuyLimit", "Can buy: {0}"},
                {"UI.SellLimit", "Can sell: {0}"},
                {"UI.BuyReset", "Buy limit resets in {0}"},
                {"UI.SellReset", "Sell limit resets in {0}"},
                {"BuyLimitReached", "Buy limit reached for {1} ({0} max)."},
                {"SellLimitReached", "Sell limit reached for {1} ({0} max)."},
                {"HeliUnavailable", "The helicopter challenge is unavailable. No Cat Coins were charged."},
                {"TankUnavailable", "The Bradley challenge is unavailable. No Cat Coins were charged."},
                {"SignalFailed", "Couldn't issue a challenge signal. Cat Coins refunded."},
                {"SignalPartial", "Inventory full. Undelivered challenge signals refunded."},
                {"TryGiveFailed Contact Developer", "Delivery failed. Payment refunded."},
                {"ButtonDisabled", "Shop button hidden."},
                {"ButtonEnabled", "Shop button shown."},
                {"ConfigUpdated", "{0} has manually updated the GUIShop config."},
                {"ConditionsReset", "{0} has manually reset item conditions for the GUIShop config."},
                {"Currency.Coins", "Cat Coins"},
                {"Currency.Rewards", "Reward points"},
                {"UI.Balance", "Balance: {0} Cat Coins"},

                {"战利品收购", "Loot Buyback"},
                {"基础补缺", "Essentials"},
                {"经营补给", "Home & Gear"},
                {"挑战补给", "Boss Signals"},
                {"药品", "Zao Pills"},
                {"农业收购", "Farm & Food"},
                {"原版茶回收", "Vanilla Teas"},
                {"枪械回收", "Weapons"},
                {"组件回收", "Components"},
                {"枪配回收", "Attachments"},
                {"装备设施回收", "Armor & Gear"},
                {"卡及蓝图", "Cards & Blueprints"},
                {"油井卡回收", "Event Tickets"},
                {"园区地产", "Luxury Sites"},

                {"CatDesc.战利品收购", "Balance: {0} Cat Coins | No sell caps, scaled by durability. Use Quick-Sell for main bag."},
                {"CatDesc.基础补缺", "Balance: {0} Cat Coins | Emergency raw mats and basic supplies."},
                {"CatDesc.经营补给", "Balance: {0} Cat Coins | Personal recyclers, seeds, ladders, lights & decor (kept by Quick-Sell)."},
                {"CatDesc.挑战补给", "Balance: {0} Cat Coins | 4-tier Heli & Bradley signals. Use /buyraid for raid bases."},
                {"CatDesc.药品", "Balance: {0} Cat Coins | Zao Pills stock (kept by Quick-Sell). Cigs pay per puff left."},
                {"CatDesc.农业收购", "Balance: {0} Cat Coins | Sell crops, meat & baked goods manually (kept by Quick-Sell)."},
                {"CatDesc.原版茶回收", "Balance: {0} Cat Coins | Unmodified vanilla teas only; sell Chemical Bliss pills in the Zao Pills tab."},
                {"CatDesc.枪械回收", "Balance: {0} Cat Coins | Scaled by durability; attachments & ammo return safely. No forged M249s."},
                {"CatDesc.组件回收", "Balance: {0} Cat Coins | Scrap and crafting components, no sell limits."},
                {"CatDesc.枪配回收", "Balance: {0} Cat Coins | Optics and weapon attachments buyback."},
                {"CatDesc.装备设施回收", "Balance: {0} Cat Coins | Armor, tools, doors, and base gear buyback."},
                {"CatDesc.卡及蓝图", "Balance: {0} Cat Coins | Vanilla keycards and tech-tree blueprints."},
                {"CatDesc.油井卡回收", "Balance: {0} Cat Coins | Buyback for Oil Rig cards; buy or sell RaidMe T1-T4 flares (kept by Quick-Sell)."},
                {"CatDesc.园区地产", "Balance: {0} Cat Coins | Single-wipe floating islands, sea rigs & rock bunkers (1 active site/player; /site reclaim while empty)."},

                {"ShopInvalid", "Invalid shop <color=#32CD32>{0}</color>. Available:\n{1}"},
                {"Economics", "Economy unavailable. Try again shortly."},
                {"EconomicsMaxDebt", "Transaction declined: max debt reached."},
                {"EconomicsExceedsDebt", "Transaction declined: exceeds debt limit ({0})."},
                {"CustomInvalidID", "Transactions unavailable. Contact staff."},
                {"MaxEconomicsBalance", "Wallet cap reached. Spend some Cat Coins first."},
                {"EconomicsExceedsLimit", "Transaction declined: exceeds wallet cap ({0})."},
                {"ServerRewards", "Economy unavailable. Try again shortly."},
                {"TakeCurrency", "Payment failed ({0})."},
                {"Bought", "Bought {0}x {1}."},
                {"Sold", "Sold {0}x {1}."},
                {"Cooldown", "Wait {0} before trying again."},
                {"InventoryFull", "Inventory full. Free up space and retry."},
                {"ShopsOpen", "All shops are open for business!"},
                {"BuyAllUnavailable", "Nothing could be bought. Check your balance, purchase limit and free inventory space."},
                {"InventorySlots", "Free up at least {0} inventory slot(s)."},
                {"ErrorShop", "Shop error. Contact staff."},
                {"GlobalShopsDisabled", "Global shop is disabled; use NPC vendors."},
                {"DeniedActionInShop", "Action not allowed in this tab ({0})."},
                {"ShopItemItemInvalid", "This item can't be sold here."},
                {"ItemNotValidbuy", "This item can't be bought right now."},
                {"ItemNotValidsell", "This item can't be sold here."},
                {"RedeemKitFail", "Failed to deliver kit. Contact staff."},
                {"NotKit", "Invalid kit: {0}."},
                {"BuyCmd", "Buy one at a time."},
                {"SellCmd", "Sell one at a time."},
                {"BuyPriceFail", "This item is not for sale."},
                {"SellPriceFail", "This item can't be sold."},
                {"NotEnoughMoney", "Need {0} Cat Coins for {1}x {2}."},
                {"NotEnoughMoneyCustom", "Need {0} currency for {1}x {2}."},
                {"CustomCurrencyFail", "Transactions unavailable. Contact staff."},
                {"NotEnoughSell", "Not enough items to sell."},
                {"NotNothingShopFail", "Quantity must be at least 1."},
                {"ItemNoExist", "Item not found. Contact staff."},
                {"ItemNoExistTake", "This item can't be sold here."},
                {"ItemIsNotBlueprintable", "{0} cannot be issued as a blueprint."},
                {"BuildingBlocked", "Can't use the shop while building blocked."},
                {"BlockedMonuments", "Can't use the shop near a monument."},
                {"ItemNotEnabled", "This item is currently disabled."},
                {"ItemNotFound", "Item not found."},
                {"CantSellCommands", "Commands can't be sold."},
                {"CantSellKits", "Kits can't be sold."},
                //{"CannotSellWhileEquiped", "You can not sell the item if you have it Equipt."},
                {"GUIShopResponse", "Shop is still loading. Try again in a moment."},
                {"NPCResponseClose", "Thanks for visiting {0}."},
                {"NPCResponseOpen", "Welcome to {0}. Press E to trade."},
                {"NoPerm", "You don't have access to {0}."},
                {"WipeReady", "Shops unlock {1} min after wipe."},
                {"ImageLibraryFailure", "Shop icons failed to load. Contact staff."},
                {"NoPermUse", "You don't have permission to use the shop."},
                {"Commands", "Commands"},
                {"Attire", "Attire"},
                {"Misc", "Misc"},
                {"Items", "Items"},
                {"Ammunition", "Ammunition"},
                {"Construction", "Construction"},
                {"Component", "Component"},
                {"Traps", "Traps"},
                {"Electrical", "Electrical"},
                {"Fun", "Fun"},
                {"Food", "Food"},
                {"Resources", "Resources"},
                {"Tool", "Tool"},
                {"Weapon", "Weapon"},
                {"Medical", "Medical"},
                {"Minicopter", "Minicopter"},
                {"Sedan", "Sedan"},
                {"Airdrop Call", "Airdrop Call"},
            }, this); //en

            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"Economics", "GUIShop n'a pas reçu de réponse du plugin Economics. Veuillez vous assurer que le plugin Economics est correctement installé."},
                {"EconomicsMaxDebt", "Transaction refusée, vous avez déjà une dette économique maximale"},
                {"EconomicsExceedsDebt", "Transaction refusée, cela dépasserait la limite d'endettement économique maximale de {0}"},
                {"CustomInvalidID", "L'ID de devise personnalisé n'est pas valide, la configuration nécessite une mise à jour pour cette boutique {0}"},
                {"MaxEconomicsBalance", "Transaction refusée, vous avez déjà atteint la limite économique maximale"},
                {"EconomicsExceedsLimit", "Transaction refusée, cela dépasserait la limite économique maximale de {0}"},
                {"ServerRewards", "GUIShop n'a pas reçu de réponse du plugin ServerRewards. Veuillez vous assurer que le plugin ServerRewards est correctement installé."},
                {"TakeCurrency", "GUIShop n'a pas réussi à prendre cette devise lors de l'achat {0}"},
                {"Bought", "Vous avez acheté {0} x {1} avec succès."},
                {"Sold", "Vous avez vendu {0} x {1} avec succès."},
                {"Cooldown", "Vous ne pouvez acheter cet article que toutes les {0} secondes."},
                {"InventoryFull", "Votre inventaire est plein."},
                {"InventorySlots", "Vous avez besoin d'au moins {0} emplacements d'inventaire gratuits."},
                {"ErrorShop", "Il y a un problème avec cette boutique. Veuillez contacter un administrateur."},
                {"GlobalShopsDisabled", "Les boutiques globales sont désactivées. Ce serveur utilise des vendeurs de PNJ!"},
                {"DeniedActionInShop", "Vous n'êtes pas autorisé à {0} dans cette boutique"},
                {"ShopItemItemInvalid", "AVERTISSEMENT: il semble que cet article que vous possédez n'est pas un article valide! Veuillez contacter un administrateur!"},
                {"ItemNotValidbuy", "AVERTISSEMENT: Il semble que ce ne soit pas un article valide à acheter, veuillez contacter un administrateur!"},
                {"ItemNotValidsell", "AVERTISSEMENT: Il semble que ce ne soit pas un article valide à vendre, veuillez contacter un administrateur!"},
                {"RedeemKitFail", "AVERTISSEMENT: Une erreur s'est produite lors de la remise de ce kit, veuillez contacter un administrateur!"},
                {"NotKit", "Ce n'est pas un nom de kit valide attribué à cet article de la boutique {0}"},
                {"BuyCmd", "Impossible d'acheter plusieurs exemplaires de cet article!"},
                {"BuyPriceFail", "AVERTISSEMENT: aucun prix d'achat n'a été donné par l'administrateur, vous ne pouvez pas acheter cet article"},
                {"SellPriceFail", "AVERTISSEMENT: aucun prix de vente n'a été donné par l'administrateur, vous ne pouvez pas vendre cet article"},
                {"NotEnoughMoney", "Vous avez besoin de {0} pièces pour acheter {1} sur {2}"},
                {"NotEnoughMoneyCustom", "Vous avez besoin de {0} devise pour acheter {1} x {2}"},
                {"CustomCurrencyFail", "L'administrateur WANRING a défini cette boutique appelée {0} comme devise personnalisée mais n'a pas défini d'ID de devise valide {1}"},
                {"NotEnoughSell", "Vous n'avez pas assez de cet article."},
                {"NotNothingShopFail", "Vous ne pouvez pas acheter Zero de cet article."},
                {"ItemNoExist", "AVERTISSEMENT: l'article que vous essayez d'acheter ne semble pas exister! Veuillez contacter un administrateur!"},
                {"ItemNoExistTake", "L'article que vous essayez de vendre n'est pas vendable pour le moment."},
                {"ItemIsNotBlueprintable", "Cet article de la boutique {0} ne peut pas être défini comme plan !"},
                {"BuildingBlocked", "Vous ne pouvez pas faire vos achats dans une zone de bâtiment bloquée."},
                {"BlockedMonuments", "Vous ne pouvez pas utiliser la boutique à proximité d'un monument!"},
                {"ItemNotEnabled", "Le commerçant a désactivé cet article."},
                {"ItemNotFound", "L'élément n'a pas été trouvé"},
                {"CantSellCommands", "Vous ne pouvez pas revendre les commandes à la boutique."},
                {"CantSellKits", "Vous ne pouvez pas revendre les kits à la boutique."},
                //{"CannotSellWhileEquiped", "Vous ne pouvez pas vendre l'objet si vous l'avez équipé."},
                {"GUIShopResponse", "GUIShop attend la fin des téléchargements d'ImageLibrary & LangAPI, veuillez patienter."},
                {"NPCResponseClose", "Merci pour vos achats chez {0} revenez bientôt!"},
                {"NPCResponseOpen", "Bienvenue dans le {0} que souhaitez-vous acheter? Appuyez sur E pour commencer vos achats!"},
                {"NoPerm", "Vous n'êtes pas autorisé à faire des achats chez {0}"},
                {"WipeReady", "Chère {0}, tous les magasins sont fermés pour \n {1} minutes"},
                {"ImageLibraryFailure", "ImageLibrary semble être manquant ou occupé par d'autres ordres de chargement de plugins. GUIShop est inutilisable. \n Rechargez GUIShop et augmentez la limite de vérification du compteur de configuration à plus de {0}"},
                {"NoPermUse", "Tu n'as pas la permission {0}"},
                {"Commands", "Commandes"},
                {"Attire", "Tenue"},
                {"Misc", "Divers"},
                {"Items", "Articles"},
                {"Ammunition", "Munition"},
                {"Construction", "Construction"},
                {"Component", "Composant"},
                {"Traps", "Pièges"},
                {"Electrical", "Électrique"},
                {"Fun", "Amusement"},
                {"Food", "Nourriture"},
                {"Resources", "Ressources"},
                {"Tool", "Outil"},
                {"Weapon", "Arme"},
                {"Medical", "Médical"},
                {"Minicopter", "Minicopter"},
                {"Sedan", "Sedan"},
                {"Airdrop Call", "Fumigène de dètresse"},
            }, this, "fr"); //French

            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"Economics", "GUIShop fick inte svar från pluginet Economics. Se till att plugin för ekonomi är korrekt installerad." },
                {"EconomicsMaxDebt", "Transaktionen avvisad du är redan på max ekonomiskuld"},
                {"EconomicsExceedsDebt", "Transaktionen avvisades detta skulle överskrida den högsta ekonomiska skuldgränsen på {0}"},
                {"CustomInvalidID", "Anpassat valuta-ID är inte giltigt konfiguration kräver uppdatering för denna butik {0}"},
                {"MaxEconomicsBalance", "Transaktionen avvisad, du har redan nått den högsta ekonomiska gränsen"},
                {"EconomicsExceedsLimit", "Transaktionen avvisades detta skulle överskrida den högsta möjliga ekonomigränsen på {0}"},
                {"ServerRewards", "GUIShop fick inte svar från ServerRewards-plugin. Se till att ServerRewards-tillägget är korrekt installerat." },
                {"TakeCurrency", "GUIshop har misslyckats med att ta denna valuta vid köp {0}"},
                {"Bought", "Du har köpt {0} x {1}."},
                {"Sold", "Du har sålt {0} x {1}."},
                {"Cooldown", "Du kan bara köpa den här varan var {0} sekund."},
                {"InventoryFull", "Ditt lager är fullt."},
                {"InventorySlots", "Du behöver minst {0} lediga lagerplatser."},
                {"ErrorShop", "Det är något fel med denna butik. Kontakta en administratör."},
                {"GlobalShopsDisabled", "Globala butiker är inaktiverade. Denna server använder NPC-leverantörer!"},
                {"DeniedActionInShop", "Du får inte {0} i den här butiken"},
                {"ShopItemItemInvalid", "VARNING: Det verkar som att detta säljföremål du har inte är ett giltigt objekt! Vänligen kontakta en administratör!" },
                {"ItemNotValidbuy", "VARNING: Det verkar som om det inte är ett giltigt objekt att köpa. Kontakta en administratör!" },
                {"ItemNotValidsell", "VARNING: Det verkar som om det inte är ett giltigt objekt att sälja. Kontakta en administratör!" },
                {"RedeemKitFail", "VARNING: Det uppstod ett fel när du gav dig detta kit. Kontakta en administratör!"},
                {"NotKit", "Detta är inte ett giltigt kitnamn som har tilldelats denna butiksvara {0}"},
                {"BuyCmd", "Kan inte köpa flera av denna artikel!"},
                {"BuyPriceFail", "VARNING: Inget köppris gavs av administratören, du kan inte köpa denna artikel"},
                {"SellPriceFail", "VARNING: Inget försäljningspris gavs av administratören, du kan inte sälja denna artikel"},
                {"NotEnoughMoney", "Du behöver {0} mynt för att köpa {1} av {2}"},
                {"NotEnoughMoneyCustom", "Du behöver {0} valuta för att köpa {1} x {2}"},
                {"CustomCurrencyFail", "WANRING Admin har angett denna butik som heter {0} som anpassad valuta men har inte angett ett giltigt valuta-ID {1}"},
                {"NotEnoughSell", "Du har inte tillräckligt med det här objektet."},
                {"NotNothingShopFail", "Du kan inte köpa noll av denna artikel."},
                {"ItemNoExist", "VARNING: Varan du försöker köpa verkar inte existera! Vänligen kontakta en administratör!"},
                {"ItemNoExistTake", "Föremålet du försöker sälja kan inte säljas just nu."},
                {"ItemIsNotBlueprintable", "Denna butiksartikel {0} kan inte ställas in som en Blueprint! Kontakta Admin"},
                {"BuildingBlocked", "Du kan inte handla när du är i ett byggnadsspärrat område."},
                {"BlockedMonuments", "Du får inte använda butiken i närheten av ett monument!"},
                {"ItemNotEnabled", "Butiksinnehavaren har inaktiverat detta föremål."},
                {"ItemNotFound", "Objektet hittades inte"},
                {"CantSellCommands", "Du kan inte sälja kommandon tillbaka till butiken."},
                {"CantSellKits", "Du kan inte sälja kit tillbaka till butiken."},
                //{"CannotSellWhileEquiped", "Du kan inte sälja föremålet om du har det."},
                {"GUIShopResponse", "GUIShop väntar på att ImageLibrary & LangAPI-nedladdningar ska slutföras. Vänta."},
                {"NPCResponseClose", "Tack för att du handlar på {0} kom igen snart!"},
                {"NPCResponseOpen", "Välkommen till {0} vad vill du köpa? Tryck på E för att börja handla!"},
                {"NoPerm", "Du har inte behörighet att handla på {0}"},
                {"WipeReady", "{0}, alla butiker är stängda för \n {1} minuter"},
                {"ImageLibraryFailure", "ImageLibrary verkar saknas eller upptas av andra insticksladdningsorder. GUIshop är oanvändbart. \n Ladda om GUIshop och öka kontrollgränsen för konfigurationsräknaren till högre än {0}"},
                {"NoPermUse", "Du har inte tillåtelse {0}"},
                {"Commands", "Kommandon"},
                {"Attire", "Klädsel"},
                {"Misc", "Övrigt"},
                {"Items", "Objekt"},
                {"Ammunition", "Ammunition"},
                {"Construction", "Konstruktion"},
                {"Component", "Komponent"},
                {"Traps", "Fällor"},
                {"Electrical", "Elektrisk"},
                {"Fun", "Roligt"},
                {"Food", "Mat"},
                {"Resources", "Resurser"},
                {"Tool", "Verktyg"},
                {"Weapon", "Vapen"},
                {"Medical", "Medicinsk"},
                {"Minicopter", "Minikopter"},
                {"Sedan", "Sedan"},
                {"Airdrop Call", "Airdrop Call"},
            }, this, "sv-SE"); //Swedish

            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"Economics", "GUIShop heeft geen reactie ontvangen van de Economics-plug-in. Zorg ervoor dat de Economics-plug-in correct is geïnstalleerd."},
                {"EconomicsMaxDebt", "Transactie geweigerd, u heeft al een maximale economische schuld"},
                {"EconomicsExceedsDebt", "Transactie geweigerd, dit zou de maximale economische schuldlimiet van {0} overschrijden"},
                {"CustomInvalidID", "Aangepaste valuta-ID is niet geldig configuratie vereist update voor deze winkel {0}"},
                {"MaxEconomicsBalance", "Transactie geweigerd, u zit al op de maximale economische limiet"},
                {"EconomicsExceedsLimit", "Transactie geweigerd, dit zou de max. verdienbare economische limiet van {0} overschrijden"},
                {"ServerRewards", "GUIShop heeft geen antwoord ontvangen van de ServerRewards-plug-in. Zorg ervoor dat de ServerRewards-plug-in correct is geïnstalleerd."},
                {"TakeCurrency", "GUIShop heeft deze valuta niet ontvangen bij aankoop {0}"},
                {"Bought", "U heeft met succes {0} x {1} gekocht."},
                {"Sold", "U heeft met succes {0} x {1} verkocht."},
                {"Cooldown", "U kunt dit item slechts elke {0} seconden kopen."},
                {"InventoryFull", "Uw inventaris is vol."},
                {"InventorySlots", "U heeft minimaal {0} gratis voorraadvakken nodig."},
                {"ErrorShop", "Er is iets mis met deze winkel. Neem contact op met een admin."},
                {"GlobalShopsDisabled", "Global Shops zijn uitgeschakeld. Deze server gebruikt NPC-leveranciers!"},
                {"DeniedActionInShop", "Je mag niet {0} in deze winkel komen"},
                {"ShopItemItemInvalid", "WAARSCHUWING: het lijkt erop dat dit verkoopartikel dat u heeft geen geldig item is! Neem contact op met een beheerder!"},
                {"ItemNotValidbuy", "WAARSCHUWING: Het lijkt erop dat het geen geldig item is om te kopen. Neem contact op met een beheerder!"},
                {"ItemNotValidsell", "WAARSCHUWING: Het lijkt erop dat het geen geldig item is om te verkopen. Neem contact op met een beheerder!"},
                {"RedeemKitFail", "WAARSCHUWING: Er is een fout opgetreden bij het overhandigen van deze kit. Neem contact op met een beheerder!"},
                {"NotKit", "Dit is geen geldige kitnaam die is toegewezen aan dit winkelitem {0}"},
                {"BuyCmd", "Kan niet meerdere van dit item kopen!"},
                {"BuyPriceFail", "WAARSCHUWING: Er is geen koopprijs gegeven door de admin, u kunt dit item niet kopen"},
                {"SellPriceFail", "WAARSCHUWING: Er is geen verkoopprijs opgegeven door de beheerder, u kunt dit item niet verkopen"},
                {"NotEnoughMoney", "U heeft {0} munten nodig om {1} van {2} te kopen"},
                {"NotEnoughMoneyCustom", "U heeft {0} valuta nodig om {1} x {2} te kopen"},
                {"CustomCurrencyFail", "WANRING Beheerder heeft deze winkel met de naam {0} ingesteld als aangepaste valuta, maar heeft geen geldige valuta-ID ingesteld {1}"},
                {"NotEnoughSell", "Je hebt niet genoeg van dit item."},
                {"NotNothingShopFail", "U kunt geen nul van dit artikel kopen."},
                {"ItemNoExist", "WAARSCHUWING: Het artikel dat u probeert te kopen, lijkt niet te bestaan! Neem contact op met een beheerder!"},
                {"ItemNoExistTake", "Het item dat u probeert te verkopen, is op dit moment niet verkoopbaar."},
                {"ItemIsNotBlueprintable", "Dit winkelitem {0} kan niet worden ingesteld als blauwdruk! Neem contact op met beheerder"},
                {"BuildingBlocked", "U kunt niet winkelen in een gebied dat geblokkeerd is door gebouwen."},
                {"BlockedMonuments", "Je mag de winkel niet gebruiken in de buurt van een monument!"},
                {"ItemNotEnabled", "De winkelier heeft dit item uitgeschakeld."},
                {"ItemNotFound", "Item is niet gevonden"},
                {"CantSellCommands", "Je kunt geen commando's terug verkopen aan de winkel."},
                {"CantSellKits", "U kunt kits niet terug verkopen aan de winkel."},
                //{"CannotSellWhileEquiped", "Je kunt het item niet verkopen als je het hebt Equipt."},
                {"GUIShopResponse", "GUIShop wacht tot het downloaden van ImageLibrary & LangAPI is voltooid, even geduld."},
                {"NPCResponseClose", "Bedankt voor het winkelen bij {0}, kom snel weer!"},
                {"NPCResponseOpen", "Welkom bij de {0} wat wilt u kopen? Druk op E om te beginnen met winkelen!"},
                {"NoPerm", "U heeft geen toestemming om te winkelen bij {0}"},
                {"WipeReady", "{0}, alle winkels zijn gesloten voor \n {1} minuten"},
                {"ImageLibraryFailure", "ImageLibrary lijkt te ontbreken of wordt bezet door andere laadopdrachten voor plug-ins. GUIShop is onbruikbaar. \n Herlaad GUIShop en verhoog de controlelimiet van de configuratieteller naar hoger dan {0}"},
                {"NoPermUse", "Je hebt geen toestemming {0}"},
                {"Commands", "Commando's"},
                {"Attire", "Kleding"},
                {"Misc", "Diversen"},
                {"Items", "Artikelen"},
                {"Ammunition", "Munitie"},
                {"Construction", "Bouw"},
                {"Component", "Component"},
                {"Traps", "Vallen"},
                {"Electrical", "Elektrisch"},
                {"Fun", "Pret"},
                {"Food", "Voedsel"},
                {"Resources", "Middelen"},
                {"Tool", "Tool"},
                {"Weapon", "Wapen"},
                {"Medical", "Medisch"},
                {"Minicopter", "Minikopter"},
                {"Sedan", "Sinds"},
                {"Airdrop Call", "Airdrop-oproep"},
            }, this, "nl"); //Dutch

            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"Economics", "GUIShop이 Economics 플러그인에서 응답을받지 못했습니다. Economics 플러그인이 올바르게 설치되었는지 확인하십시오."},
                {"EconomicsMaxDebt", "거래가 거부되었습니다. 이미 최대 경제 부채에 도달했습니다."},
                {"EconomicsExceedsDebt", "거래가 거부되면 최대 경제 부채 한도인 {0}을(를) 초과합니다."},
                {"CustomInvalidID", "사용자 정의 통화 ID가 올바르지 않습니다. 이 상점 {0}에 대한 업데이트가 필요합니다."},
                {"MaxEconomicsBalance", "거래가 거부되었습니다. 이미 최대 경제 한도에 도달했습니다."},
                {"EconomicsExceedsLimit", "거래가 거부되면 최대 수익 가능 한도인 {0}을(를) 초과합니다."},
                {"ServerRewards", "GUIShop이 ServerRewards 플러그인에서 응답을받지 못했습니다. ServerRewards 플러그인이 올바르게 설치되었는지 확인하십시오."},
                {"TakeCurrency", "GUIShop은 구매 시 이 통화 {0}을(를) 사용하지 못했습니다."},
                {"Bought", "{0} x {1}을 (를) 성공적으로 구입했습니다."},
                {"Sold", "{0} x {1}을 (를) 성공적으로 판매했습니다."},
                {"Cooldown", "이 아이템은 {0} 초마다 구매할 수 있습니다."},
                {"InventoryFull", "재고가 가득 찼습니다."},
                {"InventorySlots", "최소 {0} 개의 인벤토리 자리가 필요합니다."},
                {"ErrorShop", "이 가게에 문제가 있습니다. 관리자에게 문의하십시오."},
                {"GlobalShopsDisabled", "글로벌 상점이 비활성화되었습니다. 이 서버는 NPC 상인을 사용합니다!"},
                {"DeniedActionInShop", "이 상점에서 {0} 할 수 없습니다."},
                {"ShopItemItemInvalid", "경고: 보유한 판매 항목이 유효한 항목이 아닌 것 같습니다! 관리자에게 문의하십시오!"},
                {"ItemNotValidbuy", "경고 : 구매할 수있는 유효한 항목이 아닌 것 같습니다. 관리자에게 문의하십시오!"},
                {"ItemNotValidsell", "경고 : 판매 할 수있는 유효한 항목이 아닌 것 같습니다. 관리자에게 문의하십시오!"},
                {"RedeemKitFail", "경고: 이 키트를 제공하는 동안 오류가 발생했습니다. 관리자에게 문의하십시오!"},
                {"NotKit", "이 상점 항목 {0}에 할당된 유효한 키트 이름이 아닙니다."},
                {"BuyCmd", "이 항목을 여러 개 구매할 수 없습니다!"},
                {"BuyPriceFail", "경고: 관리자가 제공 한 구매 가격이 없으므로이 항목을 구매할 수 없습니다."},
                {"SellPriceFail", "경고: 관리자가 제공 한 판매 가격이 없으므로이 항목을 판매 할 수 없습니다."},
                {"NotEnoughMoney", "{2} 개 중 {1} 개를 구매하려면 {0} 코인이 필요합니다."},
                {"NotEnoughMoneyCustom", "{1} x {2}을 (를) 구매하려면 {0} 통화가 필요합니다."},
                {"CustomCurrencyFail", "WANRING 관리자는 {0}이라는 상점을 맞춤 통화로 설정했지만 유효한 통화 ID {1}를 설정하지 않았습니다."},
                {"NotEnoughSell", "이 항목이 충분하지 않습니다."},
                {"NotNothingShopFail", "이 항목의 0을 구매할 수 없습니다."},
                {"ItemNoExist", "WARNING : 구매하려는 항목이 존재하지 않는 것 같습니다! 관리자에게 문의하십시오!"},
                {"ItemNoExistTake", "판매하려는 아이템은 현재 판매 할 수 없습니다."},
                {"ItemIsNotBlueprintable", "이 상점 항목 {0}은(는) 청사진으로 설정할 수 없습니다! 관리자에게 문의"},
                {"BuildingBlocked", "건물이 차단 된 구역에서는 쇼핑을 할 수 없습니다."},
                {"BlockedMonuments", "기념비 근처에서는 상점을 사용할 수 없습니다!"},
                {"ItemNotEnabled", "상점 주인이 항목을 비활성화했습니다."},
                {"ItemNotFound", "항목을 찾을 수 없습니다."},
                {"CantSellCommands", "명령어는 상점에 다시 판매 할 수 없습니다."},
                {"CantSellKits", "킷은 상점에 반납 할 수 없습니다."},
                {"GUIShopResponse", "GUIShop은 ImageLibrary & LangAPI 다운로드가 완료되기를 기다리고 있습니다. 잠시 기다려주세요."},
                {"NPCResponseClose", "{0}에서 쇼핑 해 주셔서 감사합니다. 곧 다시 오세요!"},
                {"NPCResponseOpen", "무엇을 구매 하시겠습니까? {0}에 오신 것을 환영합니다. 쇼핑을 시작하려면 E를 누르세요!"},
                {"NoPerm", "에서 쇼핑할 권한이 없습니다. {0}"},
                {"WipeReady", "{0} 모든 매장이 {1}분 동안 문을 닫습니다."},
                {"ImageLibraryFailure", "ImageLibrary가 누락되었거나 다른 플러그인 로드 순서에 의해 점유된 것 같습니다. GUIShop을 사용할 수 없습니다. \n 을 다시 GUIShop 로드하고 구성 카운터 확인 제한을 보다 높게 늘립니다 {0}"},
                {"NoPermUse", "당신은 권한이 없습니다 {0}"},
                {"Commands", "명령"},
                {"Attire", "복장"},
                {"Misc", "기타"},
                {"Items", "아이템"},
                {"Ammunition", "탄약"},
                {"Construction", "구성"},
                {"Component", "구성 요소"},
                {"Traps", "트랩"},
                {"Electrical", "전기 같은"},
                {"Fun", "장난"},
                {"Food", "음식"},
                {"Resources", "자원"},
                {"Tool", "수단"},
                {"Weapon", "무기"},
                {"Medical", "의료"},
                {"Minicopter", "미니 콥터"},
                {"Sedan", "이후"},
                {"Airdrop Call", "에어 드랍 콜"},
            }, this, "ko"); //Korean

            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"Economics", "GUIShop no va rebre cap resposta del connector Economics. Assegureu-vos que el connector d'Economia està instal·lat correctament." },
                {"EconomicsMaxDebt", "S'ha rebutjat la transacció, ja teniu el deute econòmic màxim"},
                {"EconomicsExceedsDebt", "La transacció ha rebutjat, això superaria el límit màxim de deute econòmic de {0}"},
                {"CustomInvalidID", "L'identificador de moneda personalitzat no és vàlid. La configuració requereix actualització per a aquesta botiga {0}"},
                {"MaxEconomicsBalance", "La transacció s'ha rebutjat, ja esteu al límit econòmic màxim"},
                {"EconomicsExceedsLimit", "La transacció ha rebutjat, això supera el límit econòmic màxim que es pot guanyar de {0}"},
                {"ServerRewards", "GUIShop no ha rebut cap resposta del connector ServerRewards. Assegureu-vos que el connector ServerRewards està instal·lat correctament." },
                {"TakeCurrency", "GUIShop no ha pogut acceptar aquesta moneda {0} en comprar-la"},
                {"Bought", "Heu comprat {0} x {1} correctament."},
                {"Sold", "Heu venut correctament {0} x {1}."},
                {"Cooldown", "Només podeu comprar aquest article cada {0} segons."},
                {"InventoryFull", "El vostre inventari està ple."},
                {"InventorySlots", "Necessiteu almenys {0} ranures d'inventari gratuïtes."},
                {"ErrorShop", "Hi ha algun problema amb aquesta botiga. Poseu-vos en contacte amb un administrador."},
                {"GlobalShopsDisabled", "Les botigues globals estan desactivades. Aquest servidor utilitza proveïdors de NPC."},
                {"DeniedActionInShop", "No podeu {0} en aquesta botiga"},
                {"ShopItemItemInvalid", "ADVERTÈNCIA: Sembla que aquest article de venda que teniu no és un article vàlid. Poseu-vos en contacte amb un administrador." },
                {"ItemNotValidbuy", "ADVERTÈNCIA: Sembla que no és un article vàlid per comprar, poseu-vos en contacte amb un administrador." },
                {"ItemNotValidsell", "ADVERTÈNCIA: Sembla que no és un article vàlid per vendre, poseu-vos en contacte amb un administrador." },
                {"RedeemKitFail", "ADVERTÈNCIA: S'ha produït un error en donar-vos aquest kit. Poseu-vos en contacte amb un administrador." },
                {"NotKit", "Aquest no és un nom de kit vàlid assignat a aquest article de botiga {0}"},
                {"BuyCmd", "No es poden comprar diversos elements."},
                {"BuyPriceFail", "AVÍS: l'administrador no va donar cap preu de compra, no podeu comprar aquest article"},
                {"SellPriceFail", "ADVERTÈNCIA: l'administrador no ha donat cap preu de venda, no es pot vendre aquest article"},
                {"NotEnoughMoney", "Necessiteu {0} monedes per comprar {1} de {2}"},
                {"NotEnoughMoneyCustom", "Necessiteu {0} moneda per comprar {1} x {2}"},
                {"CustomCurrencyFail", "WANRING L'administrador té aquesta botiga anomenada {0} establerta com a moneda personalitzada, però no ha establert un identificador de moneda vàlid {1}"},
                {"NotEnoughSell", "No en teniu prou amb aquest element."},
                {"NotNothingShopFail", "No podeu comprar zero d'aquest article."},
                {"ItemNoExist", "ADVERTÈNCIA: sembla que no existeix l'article que intenteu comprar. Poseu-vos en contacte amb un administrador." },
                {"ItemNoExistTake", "L'element que intenteu vendre no es pot vendre en aquest moment."},
                {"ItemIsNotBlueprintable", "Aquest article de la botiga {0} no es pot definir com a pla. Contacta amb l'administrador"},
                {"BuildingBlocked", "No es pot comprar mentre es troba en una zona bloquejada."},
                {"BlockedMonuments", "No podeu fer servir la botiga a prop d'un monument."},
                {"ItemNotEnabled", "El botiguer ha desactivat aquest article."},
                {"ItemNotFound", "No s'ha trobat l'element"},
                {"CantSellCommands", "No podeu vendre comandes a la botiga."},
                {"CantSellKits", "No es poden vendre els kits a la botiga."},
                //{"CannotSellWhileEquiped", "No podeu vendre l'article si el teniu equipat."},
                {"GUIShopResponse", "GUIShop espera que finalitzin les baixades de ImageLibrary & LangAPI, espereu."},
                {"NPCResponseClose", "Gràcies per comprar a {0} torna aviat."},
                {"NPCResponseOpen", "Us donem la benvinguda a {0} què voleu comprar? Premeu E per començar a comprar."},
                {"NoPerm", "No tens permís per comprar a {0}"},
                {"WipeReady", "Benvolgut {0}, totes les botigues estan tancades durant \n {1} minuts"},
                {"ImageLibraryFailure", "Sembla que la ImageLibrary falta o està ocupada per altres ordres de càrrega de connectors. GUIShop no es pot utilitzar. \n Torneu a carregar GUIShop i augmenteu el límit de comprovació del comptador de configuració a més de {0}"},
                {"NoPermUse", "No tens permís {0}"},
                {"Commands", "Ordres"},
                {"Attire", "Vestimenta"},
                {"Misc", "Misc"},
                {"Items", "Articles"},
                {"Ammunition", "Munició"},
                {"Construction", "Construcció"},
                {"Component", "Component"},
                {"Traps", "Paranys"},
                {"Electrical", "Elèctric"},
                {"Fun", "Diversió"},
                {"Food", "Menjar"},
                {"Resources", "Recursos"},
                {"Tool", "Eina"},
                {"Weapon", "Arma"},
                {"Medical", "Mèdic"},
                {"Minicopter", "Minicòpter"},
                {"Sedan", "Des de"},
                {"Airdrop Call", "Trucada Airdrop"},
            }, this, "ca"); // Catalan

            var zhMessages = new Dictionary<string, string>
            {
                {"PlayerShopUnavailable", "商店暂不可用，请联系管理员。"},
                {"RecyclingButton", "一键清包"},
                {"RecyclingShopUnavailable", "一键清包暂不可用。"},
                {"ItemProviderUnavailable", "此物品暂时停售。"},
                {"ItemProviderDeliveryFailed", "有 {0} 件未能交付，已原额退还猫币。"},
                {"RecyclingUnavailable", "回收暂不可用，稍后再试。"},
                {"NoSellableItems", "主背包里没有可回收的战利品。"},
                {"RecyclingVeto", "当前状态下不能打开商店。"},

                {"UI.Welcome", "小猫咪园区商店"},
                {"UI.BuyLabel", "买入"},
                {"UI.SellLabel", "卖出"},
                {"UI.AmountLabel", "数量"},
                {"UI.AmountLabel2", "数量"},
                {"UI.BackButton", "上一页"},
                {"UI.ForwardButton", "下一页"},
                {"UI.CloseButton", "关闭"},
                {"UI.All", "全部"},
                {"UI.Settings", "界面设置"},
                {"UI.TextColor", "文字颜色"},
                {"UI.Toggle", "切换"},
                {"UI.SellColor", "卖出颜色"},
                {"UI.BuyColor", "买入颜色"},
                {"UI.BuyCooldown", "购买冷却 {0}"},
                {"UI.SellCooldown", "出售冷却 {0}"},
                {"UI.BuyLimit", "还可购买 {0}"},
                {"UI.SellLimit", "还可卖出 {0}"},
                {"UI.BuyReset", "购买额度将在 {0} 后恢复"},
                {"UI.SellReset", "出售额度将在 {0} 后恢复"},
                {"BuyLimitReached", "{1} 的购买上限为 {0}。"},
                {"SellLimitReached", "{1} 的出售上限为 {0}。"},
                {"HeliUnavailable", "武直挑战暂不可用，没有扣除猫币。"},
                {"TankUnavailable", "坦克挑战暂不可用，没有扣除猫币。"},
                {"SignalFailed", "挑战烟生成失败，已退回猫币。"},
                {"SignalPartial", "背包空间不足，未交付的挑战烟已退回猫币。"},
                {"TryGiveFailed Contact Developer", "发放失败，已退款。"},
                {"ButtonDisabled", "已隐藏商店按钮。"},
                {"ButtonEnabled", "已显示商店按钮。"},
                {"ConfigUpdated", "{0} 已手动更新 GUIShop 配置。"},
                {"ConditionsReset", "{0} 已重置 GUIShop 配置中的物品耐久度。"},
                {"Currency.Coins", "猫币"},
                {"Currency.Rewards", "奖励点数"},
                {"UI.Balance", "余额 {0} 猫币"},

                {"战利品收购", "战利品收购"},
                {"基础补缺", "基础补缺"},
                {"经营补给", "经营补给"},
                {"挑战补给", "挑战补给"},
                {"药品", "吃枣药丸"},
                {"农业收购", "农业收购"},
                {"原版茶回收", "原版茶回收"},
                {"枪械回收", "枪械回收"},
                {"组件回收", "组件回收"},
                {"枪配回收", "枪配回收"},
                {"装备设施回收", "装备设施回收"},
                {"卡及蓝图", "卡及蓝图"},
                {"油井卡回收", "活动门票"},
                {"园区地产", "园区地产"},

                {"CatDesc.战利品收购", "余额 {0} 猫币｜卖货不限额，装备按耐久折价；可点一键清包。"},
                {"CatDesc.基础补缺", "余额 {0} 猫币｜救急原材料与常规物资。"},
                {"CatDesc.经营补给", "余额 {0} 猫币｜个人分解机、照明与家园摆件（清包保留）。"},
                {"CatDesc.挑战补给", "余额 {0} 猫币｜四档武直烟与坦克烟；买突袭基地请用 /buyraid。"},
                {"CatDesc.药品", "余额 {0} 猫币｜吃枣药丸成品药（清包保留）；华子按剩余口数折价。"},
                {"CatDesc.农业收购", "余额 {0} 猫币｜农牧产物与烘焙食品手动出售（清包保留）。"},
                {"CatDesc.原版茶回收", "余额 {0} 猫币｜仅收无皮肤原版茶，插件药请去“吃枣药丸”分类。"},
                {"CatDesc.枪械回收", "余额 {0} 猫币｜按耐久折价，卖出前自动退回配件与子弹；升级大菠萝禁售。"},
                {"CatDesc.组件回收", "余额 {0} 猫币｜废料与机械零件回收，不限额。"},
                {"CatDesc.枪配回收", "余额 {0} 猫币｜瞄具与枪口配件回收。"},
                {"CatDesc.装备设施回收", "余额 {0} 猫币｜护甲、工具、门与防御设施回收。"},
                {"CatDesc.卡及蓝图", "余额 {0} 猫币｜原生绿/蓝/红卡与三档科技树蓝图买卖。"},
                {"CatDesc.油井卡回收", "余额 {0} 猫币｜油井卡仅回收；RaidMe 四档信号弹支持按需购买与回收（清包保留）。"},
                {"CatDesc.园区地产", "余额 {0} 猫币｜单档专属空岛、海岛与掩体地堡信标（清档重置，每人限占 1 座；未建基前可 /site reclaim 收回）。"},

                {"ShopInvalid", "未找到商店 <color=#32CD32>{0}</color>。可用商店：\n{1}"},
                {"Economics", "经济服务暂不可用，稍后再试。"},
                {"EconomicsMaxDebt", "交易拒绝：已达负债上限。"},
                {"EconomicsExceedsDebt", "交易拒绝：将超出负债上限 {0}。"},
                {"CustomInvalidID", "交易暂不可用，请联系管理员。"},
                {"MaxEconomicsBalance", "猫币已达上限，花掉一点再来卖。"},
                {"EconomicsExceedsLimit", "交易拒绝：将超出余额上限 {0}。"},
                {"ServerRewards", "经济服务暂不可用，稍后再试。"},
                {"TakeCurrency", "扣款失败（{0}）。"},
                {"Bought", "已买入 {0} × {1}。"},
                {"Sold", "已卖出 {0} × {1}。"},
                {"Cooldown", "冷却中，请等待 {0} 后重试。"},
                {"InventoryFull", "背包满了，腾出空位再试。"},
                {"ShopsOpen", "所有商店已开门营业！"},
                {"BuyAllUnavailable", "当前可购买数量为 0，请检查余额、限购额度和背包空位。"},
                {"InventorySlots", "背包满了，先腾出 {0} 格空位。"},
                {"ErrorShop", "商店加载异常，请联系管理员。"},
                {"GlobalShopsDisabled", "全局商店已关闭，请找 NPC 交易。"},
                {"DeniedActionInShop", "当前分类不支持 {0}。"},
                {"ShopItemItemInvalid", "这件物品不能在这儿卖（请确认非升级枪或特制道具）。"},
                {"ItemNotValidbuy", "这件物品当前无法购买。"},
                {"ItemNotValidsell", "这件物品不能在这儿卖。"},
                {"RedeemKitFail", "礼包发放失败，请联系管理员。"},
                {"NotKit", "无效礼包：{0}。"},
                {"BuyCmd", "此商品一次只能买 1 件。"},
                {"SellCmd", "此商品一次只能卖 1 件。"},
                {"BuyPriceFail", "该商品仅回收，不出售。"},
                {"SellPriceFail", "该商品仅出售，不回收。"},
                {"NotEnoughMoney", "猫币不够，买 {1} × {2} 需要 {0} 猫币。"},
                {"NotEnoughMoneyCustom", "买 {1} × {2} 需要 {0}。"},
                {"CustomCurrencyFail", "交易暂不可用，请联系管理员。"},
                {"NotEnoughSell", "背包里数量不够，调小出售数量试试。"},
                {"NotNothingShopFail", "数量至少为 1。"},
                {"ItemNoExist", "商品不存在，请联系管理员。"},
                {"ItemNoExistTake", "这件物品不能在这儿卖。"},
                {"ItemIsNotBlueprintable", "{0} 无法作为蓝图发放。"},
                {"BuildingBlocked", "在建筑禁止区内不能用商店。"},
                {"BlockedMonuments", "在纪念碑附近不能用商店。"},
                {"ItemNotEnabled", "该商品已下架。"},
                {"ItemNotFound", "找不到该商品。"},
                {"CantSellCommands", "指令类商品不可回收。"},
                {"CantSellKits", "礼包不可回收。"},
                //{"CannotSellWhileEquiped", "如果拥有此设备，则无法出售。"},
                {"GUIShopResponse", "商店正在初始化，稍等片刻再打开。"},
                {"NPCResponseClose", "欢迎下次再来 {0}。"},
                {"NPCResponseOpen", "欢迎来到 {0}，按 E 打开商店。"},
                {"NoPerm", "没有权限访问 {0}。"},
                {"WipeReady", "{0}，开档保护期商店将关闭 {1} 分钟。"},
                {"ImageLibraryFailure", "商店图标未就绪（{0}），请联系管理员。"},
                {"NoPermUse", "你没有使用商店的权限。"},
                {"Commands", "指令"},
                {"Attire", "服装"},
                {"Misc", "杂项"},
                {"Items", "物品"},
                {"Ammunition", "弹药"},
                {"Construction", "建筑"},
                {"Component", "零件"},
                {"Traps", "陷阱"},
                {"Electrical", "电器"},
                {"Fun", "娱乐"},
                {"Food", "饮食"},
                {"Resources", "资源"},
                {"Tool", "工具"},
                {"Weapon", "武器"},
                {"Medical", "医疗"},
                {"Minicopter", "小飞机"},
                {"Sedan", "轿车"},
                {"Airdrop Call", "呼叫空投"},
            };
            lang.RegisterMessages(zhMessages, this, "zh-CN");
            lang.RegisterMessages(zhMessages, this, "zh"); //Simplified Chinese

            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"Economics", "O GUIShop não recebeu resposta do plugin Economics. Certifique-se de que o plugin Economics está instalado corretamente. " },
                {"EconomicsMaxDebt", "Transação recusada, você já está com dívida econômica máxima"},
                {"EconomicsExceedsDebt", "A transação foi recusada. Isso excederia o limite máximo de dívida econômica de {0}"},
                {"CustomInvalidID", "O ID de moeda personalizado não é válido A configuração requer atualização para esta loja {0}"},
                {"MaxEconomicsBalance", "Transação recusada, você já está no limite máximo de economia"},
                {"EconomicsExceedsLimit", "A transação foi recusada. Isso excederia o limite máximo de economia de ganhos de {0}"},
                {"ServerRewards", "GUIShop não recebeu uma resposta do plugin ServerRewards. Certifique-se de que o plugin ServerRewards esteja instalado corretamente. " },
                {"TakeCurrency", "GUIShop não conseguiu usar esta moeda {0} na compra"},
                {"Bought", "Você comprou com sucesso {0} {1}."},
                {"Sold", "Você vendeu com sucesso {0} {1}. "},
                {"Cooldown", "Você só pode comprar este item a cada {0} segundos."},
                {"InventoryFull", "Seu inventário está cheio."},
                {"InventorySlots", "Você precisa de pelo menos {0} slots de inventário gratuitos."},
                {"ErrorShop", "Há algo errado com esta loja. Entre em contato com um administrador."},
                {"GlobalShopsDisabled", "Lojas globais estão desativadas. Este servidor usa fornecedores NPC!"},
                {"DeniedActionInShop", "Você não tem permissão para {0} nesta loja"},
                {"ShopItemItemInvalid", "AVISO: Parece que este item de venda que você tem não é um item válido! Entre em contato com um administrador!" },
                {"ItemNotValidbuy", "AVISO: parece que não é um item válido para comprar, entre em contato com um administrador!"},
                {"ItemNotValidsell", "AVISO: parece que não é um item válido para vender, entre em contato com um administrador!"},
                {"RedeemKitFail", "AVISO: Ocorreu um erro ao fornecer este kit a você, entre em contato com um administrador!"},
                {"NotKit", "Este não é um nome de kit válido atribuído a este item da loja {0}"},
                {"BuyCmd", "Não é possível comprar vários deste item!"},
                {"BuyPriceFail", "AVISO: Nenhum preço de compra foi fornecido pelo administrador, você não pode comprar este item"},
                {"SellPriceFail", "AVISO: Nenhum preço de venda foi fornecido pelo administrador, você não pode vender este item"},
                {"NotEnoughMoney", "Você precisa de {0} moedas para comprar {1}x {2}"},
                {"NotEnoughMoneyCustom", "Você precisa de {0} moeda para comprar {1}x {2}"},
                {"CustomCurrencyFail", "O administrador do WANRING tem esta loja chamada {0} definida como moeda personalizada, mas não definiu um ID de moeda válido {1}"},
                {"NotEnoughSell", "Você não tem o suficiente deste item."},
                {"NotNothingShopFail", "Você não pode comprar Zero deste item."},
                {"ItemNoExist", "AVISO: o item que você está tentando comprar parece não existir! Entre em contato com um administrador!" },
                {"ItemNoExistTake", "O item que você está tentando vender não pode ser vendido no momento."},
                {"ItemIsNotBlueprintable", "Este item da loja {0} não pode ser definido como um projeto! Administrador de contato"},
                {"BuildingBlocked", "Você não pode fazer compras enquanto estiver em uma área de construção bloqueada. "},
                {"BlockedMonuments", "Você não pode usar a loja perto de um Monumento!"},
                {"ItemNotEnabled", "O lojista desativou este item."},
                {"ItemNotFound", "Item não encontrado"},
                {"CantSellCommands", "Você não pode vender comandos de volta para a loja."},
                {"CantSellKits", "Você não pode vender Kits de volta para a loja."},
                //{"CannotSellWhileEquiped", "Você não pode vender o item se o tiver equipado."},
                {"GUIShopResponse", "GUIShop está esperando o download da ImageLibrary & LangAPI terminar, por favor aguarde."},
                {"NPCResponseClose", "Obrigado por comprar em {0} volte em breve!"},
                {"NPCResponseOpen", "Bem-vindo ao {0} o que você gostaria de comprar? Pressione E para começar a comprar!"},
                {"NoPerm", "Você não tem permissão para comprar em {0}"},
                {"WipeReady", "Caro {0}, todas as lojas estão fechadas por \n {1} minutos"},
                {"ImageLibraryFailure", "ImageLibrary parece estar ausente ou ocupado por outros pedidos de carregamento de plug-ins. GUIShop está inutilizável. \n Recarregue o GUIShop e aumente o limite de verificação do contador de configuração para mais de {0}"},
                {"NoPermUse", "Você não tem permissão {0}"},
                {"Commands", "Comandos"},
                {"Attire", "Vestuário"},
                {"Misc", "Misc"},
                {"Items", "Items"},
                {"Ammunition", "Munição"},
                {"Construction", "Construção"},
                {"Component", "Componente"},
                {"Traps", "Traps"},
                {"Electrical", "Elétrico"},
                {"Fun", "Diversão"},
                {"Food", "Comida"},
                {"Resources", "Resources"},
                {"Tool", "Ferramenta"},
                {"Weapon", "Arma"},
                {"Medical", "Médico"},
                {"Minicopter", "Minicóptero"},
                {"Sedan", "Desde a"},
                {"Airdrop Call", "Airdrop Call"},
            }, this, "pt-BR"); //Portuguese Brazil

            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"Economics", "GUIShop hat keine Antwort vom Economics-Plugin erhalten. Bitte stellen Sie sicher, dass das Economics-Plugin korrekt installiert ist."},
                {"EconomicsMaxDebt", "Transaktion abgelehnt, Sie haben bereits die maximale wirtschaftliche Verschuldung erreicht"},
                {"EconomicsExceedsDebt", "Transaktion abgelehnt, dies würde das maximale Wirtschaftsschuldenlimit von {0} überschreiten"},
                {"CustomInvalidID", "Benutzerdefinierte Währungs-ID ist ungültig Konfiguration muss für diesen Shop aktualisiert werden {0}"},
                {"MaxEconomicsBalance", "Transaktion abgelehnt, Sie haben bereits das maximale Wirtschaftslimit erreicht"},
                {"EconomicsExceedsLimit", "Transaktion abgelehnt, dies würde das maximal erzielbare Wirtschaftslimit von {0} überschreiten"},
                {"ServerRewards", "GUIShop hat keine Antwort vom ServerRewards-Plugin erhalten. Bitte stellen Sie sicher, dass das ServerRewards-Plugin korrekt installiert ist."},
                {"TakeCurrency", "GUIShop hat es versäumt zu nehmen Währung beim Kauf {0}"},
                {"Bought", "Sie haben {0} x {1} erfolgreich gekauft."},
                {"Sold", "Sie haben {0} x {1} erfolgreich verkauft."},
                {"Cooldown", "Sie können diesen Artikel nur alle {0} Sekunden kaufen."},
                {"InventoryFull", "Ihr Inventar ist voll."},
                {"InventorySlots", "Sie benötigen mindestens {0} freie Inventarplätze."},
                {"ErrorShop", "Mit diesem Shop stimmt etwas nicht. Bitte wenden Sie sich an einen Administrator."},
                {"GlobalShopsDisabled", "Globale Shops sind deaktiviert. Dieser Server verwendet NPC-Anbieter!"},
                {"DeniedActionInShop", "Sie dürfen in diesem Shop nicht {0}"},
                {"ShopItemItemInvalid", "WARNUNG: Es scheint, dass dieser Verkaufsartikel, den Sie haben, kein gültiger Artikel ist! Bitte wenden Sie sich an einen Administrator!"},
                {"ItemNotValidbuy", "WARNUNG: Es scheint, als wäre es kein gültiger Artikel zum Kaufen. Bitte wenden Sie sich an einen Administrator!"},
                {"ItemNotValidsell", "WARNUNG: Es scheint, dass es sich nicht um einen gültigen Artikel handelt. Bitte wenden Sie sich an einen Administrator."},
                {"RedeemKitFail", "WARNUNG: Bei der Bereitstellung dieses Kits ist ein Fehler aufgetreten. Bitte wenden Sie sich an einen Administrator."},
                {"NotKit", "Dies ist kein gültiger Kit-Name, der diesem Shop-Artikel {0} zugewiesen ist."},
                {"BuyCmd", "Mehrere Artikel können nicht gekauft werden!"},
                {"BuyPriceFail", "WARNUNG: Der Administrator hat keinen Kaufpreis angegeben. Sie können diesen Artikel nicht kaufen"},
                {"SellPriceFail", "WARNUNG: Der Administrator hat keinen Verkaufspreis angegeben. Sie können diesen Artikel nicht verkaufen"},
                {"NotEnoughMoney", "Sie benötigen {0} Münzen, um {1} von {2} zu kaufen."},
                {"NotEnoughMoneyCustom", "Sie benötigen {0} Währung, um {1} x {2} zu kaufen."},
                {"CustomCurrencyFail", "WARNUNG Administrator; dieser Shop {0} ist auf eine benutzerdefinierte Währung eingestellt, hat aber keine gültige Währungs-ID {1}"},
                {"NotEnoughSell", "Sie haben nicht genug von diesem Artikel."},
                {"NotNothingShopFail", "Sie können Zero von diesem Artikel nicht kaufen."},
                {"ItemNoExist", "WARNUNG: Der Artikel, den Sie kaufen möchten, scheint nicht zu existieren! Bitte wenden Sie sich an einen Administrator!"},
                {"ItemNoExistTake", "Der Artikel, den Sie verkaufen möchten, ist derzeit nicht verfügbar."},
                {"ItemIsNotBlueprintable", "Dieser Shop-Artikel {0} kann nicht als Blaupause festgelegt werden!"},
                {"BuildingBlocked", "Sie können nicht in einem blockierten Bereich einkaufen."},
                {"BlockedMonuments", "Sie dürfen den Shop nicht in der Nähe eines Denkmals benutzen!"},
                {"ItemNotEnabled", "Der Ladenbesitzer hat diesen Artikel deaktiviert."},
                {"ItemNotFound", "Element wurde nicht gefunden"},
                {"CantSellCommands", "Sie können keine Befehle an den Shop zurückverkaufen."},
                {"CantSellKits", "Sie können Kits nicht an den Shop zurückverkaufen."},
                //{"CannotSellWhileEquiped", "Sie können den Artikel nicht verkaufen, wenn Sie über Equipt verfügen."},
                {"GUIShopResponse", "GUIShop wartet auf den Abschluss der ImageLibrary & LangAPI-Downloads. Bitte warten Sie."},
                {"NPCResponseClose", "Vielen Dank für Ihren Einkauf bei {0}. Kommen Sie bald wieder!"},
                {"NPCResponseOpen", "Willkommen bei der {0}, was möchten Sie kaufen? Drücken Sie E, um mit dem Einkaufen zu beginnen!"},
                {"NoPerm", "Sie sind nicht berechtigt, bei  einzukaufen {0}"},
                {"WipeReady", "Liebling {0}, alle Geschäfte sind geschlossen für \n {1} Minuten"},
                {"ImageLibraryFailure", "ImageLibrary scheint zu fehlen oder von anderen Plugin-Ladeaufträgen belegt zu sein. GUIShop ist unbrauchbar. \n Laden Sie GUIShop neu und erhöhen Sie das Prüflimit für den Konfigurationszähler auf mehr als {0}"},
                {"NoPermUse", "Sie haben keine Berechtigung {0}"},
                {"Commands", "Befehle"},
                {"Attire", "Kleidung"},
                {"Misc", "Sonstiges"},
                {"Items", "Artikel"},
                {"Ammunition", "Munition"},
                {"Construction", "Konstruktion"},
                {"Component", "Komponenten"},
                {"Traps", "Fallen"},
                {"Electrical", "Elektrik"},
                {"Fun", "Spaß"},
                {"Food", "Essen"},
                {"Resources", "Ressourcen"},
                {"Tool", "Werkzeuge"},
                {"Weapon", "Waffen"},
                {"Medical", "Medizin"},
                {"Minicopter", "Minikopter"},
                {"Sedan", "Limousine"},
                {"Airdrop Call", "Airdrop rufen"},
            }, this, "de"); // German

            lang.RegisterMessages(new Dictionary<string, string>
            {
                {"PlayerShopUnavailable", "Магазин недоступен. Сообщите администрации."},
                {"RecyclingButton", "Быстрая продажа"},
                {"RecyclingShopUnavailable", "Быстрая продажа недоступна."},
                {"ItemProviderUnavailable", "Этот товар временно недоступен."},
                {"ItemProviderDeliveryFailed", "Не выдано предметов: {0}. Проверьте, вернулась ли оплата на счёт."},
                {"RecyclingUnavailable", "Продажа временно недоступна. Попробуйте позже."},
                {"NoSellableItems", "В инвентаре нет подходящих предметов для продажи."},
                {"RecyclingVeto", "Сейчас торговать нельзя."},

                {"UI.Welcome", "Магазин комплекса"},
                {"UI.BuyLabel", "Купить"},
                {"UI.SellLabel", "Продать"},
                {"UI.AmountLabel", "Кол-во"},
                {"UI.AmountLabel2", "Кол-во"},
                {"UI.BackButton", "Назад"},
                {"UI.ForwardButton", "Далее"},
                {"UI.CloseButton", "Закрыть"},
                {"UI.All", "Всё"},
                {"UI.Settings", "Настройки окна"},
                {"UI.TextColor", "Текст"},
                {"UI.Toggle", "Вид"},
                {"UI.SellColor", "Продажа"},
                {"UI.BuyColor", "Покупка"},
                {"UI.BuyCooldown", "КД покупки: {0}"},
                {"UI.SellCooldown", "КД продажи: {0}"},
                {"UI.BuyLimit", "Можно купить: {0}"},
                {"UI.SellLimit", "Можно продать: {0}"},
                {"UI.BuyReset", "Лимит покупок обновится через {0}"},
                {"UI.SellReset", "Лимит продаж обновится через {0}"},
                {"BuyLimitReached", "Лимит покупок «{1}»: {0}."},
                {"SellLimitReached", "Лимит продаж «{1}»: {0}."},
                {"HeliUnavailable", "Вызов вертолёта временно недоступен. Котокоины не списаны."},
                {"TankUnavailable", "Вызов Брэдли временно недоступен. Котокоины не списаны."},
                {"SignalFailed", "Не удалось выдать сигнал вызова. Проверьте, вернулись ли Котокоины на счёт."},
                {"SignalPartial", "Инвентарь полон. Проверьте, вернулась ли оплата за невыданные сигналы."},
                {"TryGiveFailed Contact Developer", "Не удалось выдать покупку. Проверьте баланс и обратитесь к администрации."},
                {"ButtonDisabled", "Кнопка магазина скрыта."},
                {"ButtonEnabled", "Кнопка магазина показана."},
                {"ConfigUpdated", "{0}, настройки магазина обновлены."},
                {"ConditionsReset", "{0}, прочность товаров в настройках магазина восстановлена до максимума."},
                {"Currency.Coins", "Котокоины"},
                {"Currency.Rewards", "Бонусные баллы"},
                {"UI.Balance", "Котокоины: {0}"},

                {"战利品收购", "Трофеи"},
                {"基础补缺", "Ресурсы"},
                {"经营补给", "Для дома"},
                {"挑战补给", "Сигналы"},
                {"药品", "Аптека"},
                {"农业收购", "Ферма"},
                {"原版茶回收", "Чай"},
                {"枪械回收", "Оружие"},
                {"组件回收", "Детали"},
                {"枪配回收", "Обвесы"},
                {"装备设施回收", "Снаряга"},
                {"卡及蓝图", "Карты и чертежи"},
                {"油井卡回收", "Билеты событий"},
                {"园区地产", "Участки"},

                {"CatDesc.战利品收购", "Котокоины: {0} | Продажа без лимита. Цена зависит от прочности. «Быстрая продажа» — только из основного инвентаря."},
                {"CatDesc.基础补缺", "Котокоины: {0} | Основные ресурсы и припасы на случай нехватки."},
                {"CatDesc.经营补给", "Котокоины: {0} | Личный переработчик, светильники и декор. Быстрая продажа их не затрагивает."},
                {"CatDesc.挑战补给", "Котокоины: {0} | Сигналы вызова вертолёта и Брэдли четырёх уровней. Для рейда на базу NPC введите /buyraid."},
                {"CatDesc.药品", "Котокоины: {0} | Препараты «Аптеки». Быстрая продажа не действует. «Хуацзы» — по числу оставшихся затяжек."},
                {"CatDesc.农业收购", "Котокоины: {0} | Продукцию фермы, мясо и выпечку можно продать только вручную."},
                {"CatDesc.原版茶回收", "Котокоины: {0} | Принимаем чаи всех уровней без скинов. Препараты ищите в разделе «Аптека»."},
                {"CatDesc.枪械回收", "Котокоины: {0} | Цена зависит от прочности. Обвесы и патроны вернутся. Улучшенные M249 не принимаем."},
                {"CatDesc.组件回收", "Котокоины: {0} | Принимаем металлолом и компоненты без ограничений."},
                {"CatDesc.枪配回收", "Котокоины: {0} | Скупка прицелов и других оружейных модулей."},
                {"CatDesc.装备设施回收", "Котокоины: {0} | Скупка брони, инструментов, дверей и средств защиты базы."},
                {"CatDesc.卡及蓝图", "Котокоины: {0} | Покупка и продажа зелёных, синих и красных карт доступа и чертежей трёх уровней."},
                {"CatDesc.油井卡回收", "Котокоины: {0} | Скупка карт нефтевышки; покупка и продажа шашек RaidMe (T1–T4)."},
                {"CatDesc.园区地产", "Котокоины: {0} | Острова, морские платформы и бункеры на один вайп (макс. 1 участок; /site reclaim пока пуст)."},

                {"ShopInvalid", "Магазин <color=#32CD32>{0}</color> не найден. Доступны:\n{1}"},
                {"Economics", "Счёт временно недоступен. Попробуйте позже."},
                {"EconomicsMaxDebt", "Сделка отклонена. Достигнут лимит долга."},
                {"EconomicsExceedsDebt", "Сделка отклонена. Будет превышен лимит долга ({0})."},
                {"CustomInvalidID", "Расчёты недоступны. Сообщите администрации."},
                {"MaxEconomicsBalance", "Достигнут лимит баланса. Сначала потратьте часть Котокоинов."},
                {"EconomicsExceedsLimit", "Сделка отклонена. Будет превышен лимит баланса ({0})."},
                {"ServerRewards", "Счёт временно недоступен. Попробуйте позже."},
                {"TakeCurrency", "Не удалось списать оплату ({0})."},
                {"Bought", "Куплено: {1} ×{0}."},
                {"Sold", "Продано: {1} ×{0}."},
                {"Cooldown", "Повторите попытку через {0}."},
                {"InventoryFull", "Инвентарь полон. Освободите место и попробуйте снова."},
                {"ShopsOpen", "Все магазины открыты!"},
                {"BuyAllUnavailable", "Не удалось купить ни одной единицы. Проверьте баланс, лимит покупки и место в инвентаре."},
                {"InventorySlots", "Не хватает места. Требуется свободных слотов: {0}."},
                {"ErrorShop", "Не удалось открыть магазин. Сообщите администрации."},
                {"GlobalShopsDisabled", "Общий магазин закрыт. Обратитесь к торговцам NPC."},
                {"DeniedActionInShop", "В этом разделе недоступно действие «{0}»."},
                {"ShopItemItemInvalid", "Этот предмет здесь не принимают."},
                {"ItemNotValidbuy", "Сейчас этот предмет купить нельзя."},
                {"ItemNotValidsell", "Этот предмет здесь продать нельзя."},
                {"RedeemKitFail", "Не удалось выдать набор. Сообщите администрации."},
                {"NotKit", "Набор «{0}» не найден."},
                {"BuyCmd", "Покупайте по одному."},
                {"SellCmd", "Продавайте по одному."},
                {"BuyPriceFail", "Этот товар можно только продать."},
                {"SellPriceFail", "Этот товар можно только купить."},
                {"NotEnoughMoney", "Не хватает Котокоинов. За «{2}» ×{1} нужно заплатить {0}."},
                {"NotEnoughMoneyCustom", "Не хватает средств. За «{2}» ×{1} нужно заплатить {0}."},
                {"CustomCurrencyFail", "Расчёты недоступны. Сообщите администрации."},
                {"NotEnoughSell", "Не хватает предметов для продажи. Уменьшите количество."},
                {"NotNothingShopFail", "Укажите количество не меньше 1."},
                {"ItemNoExist", "Товар не найден. Сообщите администрации."},
                {"ItemNoExistTake", "Этот товар здесь не принимают."},
                {"ItemIsNotBlueprintable", "Нельзя выдать чертёж предмета «{0}»."},
                {"BuildingBlocked", "На территории, где вам запрещено строить, магазин недоступен."},
                {"BlockedMonuments", "Отойдите от монумента, чтобы открыть магазин."},
                {"ItemNotEnabled", "Эта операция с товаром недоступна."},
                {"ItemNotFound", "Товар не найден."},
                {"CantSellCommands", "Команды нельзя продать."},
                {"CantSellKits", "Наборы нельзя продать."},
                {"GUIShopResponse", "Магазин ещё загружается. Попробуйте чуть позже."},
                {"NPCResponseClose", "Спасибо, что заглянули в «{0}»!"},
                {"NPCResponseOpen", "Добро пожаловать в «{0}»! Нажмите E, чтобы торговать."},
                {"NoPerm", "У вас нет доступа к разделу «{0}»."},
                {"WipeReady", "{0}, после вайпа магазины временно закрыты.\nСрок ожидания: {1} мин."},
                {"ImageLibraryFailure", "Не удалось загрузить значки магазина.\nЧисло попыток: {0}."},
                {"NoPermUse", "У вас нет доступа к магазину."},
                {"Commands", "Команды"},
                {"Attire", "Одежда"},
                {"Misc", "Разное"},
                {"Items", "Предметы"},
                {"Ammunition", "Боеприпасы"},
                {"Construction", "Стройка"},
                {"Component", "Компоненты"},
                {"Traps", "Ловушки"},
                {"Electrical", "Электрика"},
                {"Fun", "Развлечения"},
                {"Food", "Еда"},
                {"Resources", "Ресурсы"},
                {"Tool", "Инструменты"},
                {"Weapon", "Оружие"},
                {"Medical", "Медицина"},
                {"Minicopter", "Миникоптер"},
                {"Sedan", "Седан"},
                {"Airdrop Call", "Вызов аирдропа"},
            }, this, "ru"); // Russian
        }
        private string EffectiveLanguage(string id)
        {
            if (string.IsNullOrEmpty(id)) return "en";
            string code = lang.GetLanguage(id) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return code == "zh" ? "zh" : "zh-CN";
            return "en";
        }

        private static readonly CultureInfo RuCulture = CultureInfo.GetCultureInfo("ru-RU");

        private CultureInfo DisplayCulture(string id) =>
            EffectiveLanguage(id) == "ru" ? RuCulture : CultureInfo.InvariantCulture;

        private string Lang(string key, string id = null) =>
            lang.GetMessageByLanguage(key, this, EffectiveLanguage(id));

        private string Lang(string key, string id, params object[] args) =>
            string.Format(DisplayCulture(id), Lang(key, id), args);

        private string LangOrFallback(string key, string fallback, string id = null)
        {
            string value = Lang(key, id);
            return !string.IsNullOrEmpty(value) && value != key ? value : fallback;
        }

        private string CategoryName(string name, string id) => Lang(name, id);

        #endregion

        #region Queue

        RequestQueue _requestQueue;

        private void Enqueue(Action action) => _requestQueue.Enqueue(action);

        private class RequestQueue
        {
            readonly Queue<Action> _actions;
            readonly Timer _timer;

            public RequestQueue(float interval = 2f)
            {
                _actions = new Queue<Action>();

                _timer = _instance.timer.Every(interval, Check);
            }

            public void Enqueue(Action action)
            {
                if (action != null)
                {
                    _actions.Enqueue(action);
                }
            }

            public void Destroy()
            {
                _timer?.Destroy();
                _actions.Clear();
            }

            public void Check()
            {
                if (_actions.Count <= 0)
                {
                    return;
                }

                _actions.Dequeue()?.Invoke();
            }
        }

        #endregion

        #region Request

        private class Request
        {
            public Dictionary<string, string> Headers;
            public Message Message;
            public Plugin Plugin;
            public string Webhook;
            public int Retries;

            public Request()
            {
                //
            }

            public Request(string webhook, Message message, Plugin plugin, Dictionary<string, string> headers = null)
            {
                Webhook = webhook;
                Message = message;
                Plugin = plugin;
                Headers = headers;
            }

            public void SendRequest()
            {
                if (_instance._config.DiscordWebHookURL.IsNullOrEmpty()) return;
                _instance.webrequest.Enqueue(Webhook, Message.ToJson(), RequestCallback, Plugin, RequestMethod.POST,
                    Headers);
            }

            public void RequestCallback(int code, string message)
            {
                Response response = new Response
                {
                    Code = code,
                    Message = message,
                };

                if (Retries >= 3)
                {
                    return;
                }

                if (!response.IsLimited && response.IsOk)
                {
                    return;
                }

                Retries++;

                _instance.Enqueue(SendRequest);

                _instance.Puts($"Error sending message, {code}");
            }
        }

        private class Response
        {
            public int Code;
            public string Message;
            public bool IsLimited => Code == 429;
            public bool IsOk => Code == 200 || Code == 204;
        }

        #endregion

        #region Discord

        private class Message
        {
            [JsonProperty("content")] public string Content;

            [JsonProperty("embeds")] public List<Embed> Embeds;

            public Message()
            {
                Embeds = new List<Embed>();
            }

            public Message(string content)
            {
                Embeds = new List<Embed>();
                Content = content;
            }

            public Message AddContent(string content)
            {
                Content = content;

                return this;
            }

            public Message AddEmbed(Embed embed)
            {
                Embeds.Add(embed);

                return this;
            }

            public string ToJson() => JsonConvert.SerializeObject(this);
        }

        private class Author
        {
            [JsonProperty("icon_url")] public string IconUrl;

            [JsonProperty("name")] public string Name;

            [JsonProperty("url")] public string Url;
        }

        private class Embed
        {
            [JsonProperty("author")] public Author Author;

            [JsonProperty("title")] public string Title;

            [JsonProperty("description")] public string Description;

            [JsonProperty("color")] public int Color;

            [JsonProperty("fields")] public List<Field> Fields = new List<Field>();

            public Embed AddTitle(string title)
            {
                Title = title;

                return this;
            }

            public Embed AddDescription(string description)
            {
                Description = description;

                return this;
            }

            public Embed AddColor(string color)
            {
                Color = int.Parse(color.TrimStart('#'), NumberStyles.AllowHexSpecifier);

                return this;
            }

            public Embed AddField(string name, string value, bool inline = false)
            {
                Fields.Add(new Field(name, value, inline));

                return this;
            }

            public Embed AddAuthor(string name, string url, string iconUrl)
            {
                Author = new Author
                {
                    Name = name,
                    Url = url,
                    IconUrl = iconUrl
                };

                return this;
            }
        }

        private class Field
        {
            public Field(string name, string value, bool inline)
            {
                Name = name;
                Value = value;
                Inline = inline;
            }

            [JsonProperty("name")] public string Name;

            [JsonProperty("value")] public string Value;

            [JsonProperty("inline")] public bool Inline;
        }

        private void SendToDiscord(List<Embed> embeds)
        {
            if (_config.EnableDiscordLogging)
            {
                Message message = new Message();
                message.Embeds = embeds;
                _requestQueue.Enqueue(new Request(_config.DiscordWebHookURL, message, this, _headers).SendRequest);
            }
        }

        private Embed BuildMessage(BasePlayer player)
        {
            Embed embed = new Embed();
            embed.AddAuthor(nameof(GUIShop), "https://umod.org/plugins/gui-shop", _config.DiscordAuthorImage);
            embed.AddColor(_config.DiscordColor);
            embed.AddField("Steam ID", player.UserIDString, true);
            embed.AddField("Display Name", player.displayName.EscapeRichText(), true);
            return embed;
        }

        #endregion

        #region Oxide

        private bool _wipeReady = true;
        private void OnNewSave(string filename)
        {
            _wipeReady = false;
            if (_config.AutoWipe && !_dataLoadFailed)
            {
                _sellCoolDowns.Clear();
                _sellCoolDownData.Clear();
                _sellLimitResetCoolDowns.Clear();
                _sellLimitResetCoolDownData.Clear();
                _buyCoolDowns.Clear();
                _buyCooldownData.Clear();
                _buyLimitResetCoolDowns.Clear();
                _buyLimitResetCoolDownData.Clear();

                _bought.Clear();
                _boughtData.Clear();
                _sold.Clear();
                _soldData.Clear();
                _limits.Clear();
                _limitsData.Clear();
            }

            _config.Time.LastWipe = _config.Time.WipeTime;
            _config.Time.WipeTime = DateTime.Now.ToString("u");
            SaveConfig();
            timer.Once(_config.Time.CanShopIn, () =>
            {
                foreach (var player in BasePlayer.activePlayerList)
                {
                    if (player != null && player.IsConnected)
                        SendReply(player, Lang("ShopsOpen", player.UserIDString));
                }
                _wipeReady = true;
            });
        }

        readonly Dictionary<ulong, string> _customSpawnables = new Dictionary<ulong, string>
        {
            {
                2255658925, "assets/prefabs/deployable/woodenbox/woodbox_deployed.prefab"
            }
        };

        private void OnUserConnected(IPlayer player) => GetPlayerData(player.Object as BasePlayer);

        private void OnEntityBuilt(Planner plan, GameObject go)
        {
            BaseEntity entity = go.ToBaseEntity();
            if (entity == null || entity.skinID == 0UL)  //Fixed typo 
            {
                return;
            }

            if (_customSpawnables.ContainsKey(entity.skinID))
            {
                SpawnReplacementItem(entity, _customSpawnables[entity.skinID]);

                NextTick(() => entity.Kill());
            }
        }
        private void SpawnReplacementItem(BaseEntity entity, string prefabPath)
        {
            BaseEntity newEntity = GameManager.server.CreateEntity(prefabPath, entity.ServerPosition, entity.ServerRotation);
            if (newEntity == null) return;
            newEntity.Spawn();
        }

        private void OnEntityTakeDamage(BasePlayer player, HitInfo info) //Auto close feature
        {
            if (info == null)
                return;

            if (playerGUIShopUIOpen.Contains(player.UserIDString) && (info.IsProjectile() || 
                                                                      info.damageTypes.Has(DamageType.Bite) ||
                                                                      info.damageTypes.Has(DamageType.Blunt) ||
                                                                      info.damageTypes.Has(DamageType.Drowned) ||
                                                                      info.damageTypes.Has(DamageType.Explosion) ||
                                                                      info.damageTypes.Has(DamageType.Stab) ||
                                                                      info.damageTypes.Has(DamageType.Slash) ||
                                                                      info.damageTypes.Has(DamageType.Fun_Water)))
            {
                DestroyUi(player, true);
            }
        }

        private string Currency = String.Empty;
        private Dictionary<int, string[]> _categoryRects = new Dictionary<int, string[]>();
        private Dictionary<int, float[]> _itemRects = new Dictionary<int, float[]>();

        // button width is 0.05 , 0.525 0.05 0.525
        // 16 buttons max
        // gap ratio 0.006
        //_categoryRects[i] = new string[] { $"{(0.052 + (i * 0.056))} 0.78", $"{(0.1 + (i * 0.056))} 0.82" };
        private void CacheRects()
        {
            for (int i = 0; i < 7; i++)
            {
                float pos = 0.85f - 0.125f * i;

                _itemRects[i] = new float[] {pos + 0.125f, pos};
            }

            int count = 0;

            for (int i = 0; i < _config.ShopCategories.Count; i++)
            {
                if (i <= 16)
                    _categoryRects[i] = new string[] { $"{(0.024 + (i * 0.056))} 0.82", $"{(0.074 + (i * 0.056))} 0.86" };
                else
                {
                    _categoryRects[i] = new string[] { $"{(0.024 + (count * 0.056))} 0.765", $"{(0.074 + (count * 0.056))} 0.805" };
                    count++;
                }
            }
        }

        private void OnServerInitialized()
        {
            _monuments = UnityEngine.Object.FindObjectsOfType<MonumentInfo>().ToList();
            CheckConfig();

            /*if (_config.ShopCategories.ContainsKey(_config.DefaultShop) && _config.ShopCategories[_config.DefaultShop].EnabledCategory == false)
            {
                PrintError($"The Default Set Shop to open <{_config.DefaultShop}> has been manually set to false on the EnabledCategory Field.\nThis will result in an error, plugin is self unloading, correct config manually.\n If you want to disable all shops, set the default shop to open to be a blank string as stated in the docs!");
                Server.Command("o.unload GUIShop");
                return;
            }*/

            CacheRects();
            permission.RegisterPermission(BlockAllow, this);
            permission.RegisterPermission(Use, this);
            permission.RegisterPermission(Admin, this);
            //permission.RegisterPermission(Vip, this);
            permission.RegisterPermission(Color, this);
            permission.RegisterPermission(Button, this);

            if (_config.Economics)
                Currency = "Economics";
            else if (_config.ServerRewards)
                Currency = "ServerRewards";
            else if (_config.CustomCurrency)
                Currency = "Custom";

            if (Economics != null && Economics.IsLoaded && Economics.Call("BalanceLimits") != null)
            {
                _balanceLimits = Economics.Call<KeyValuePair<int, int>>("BalanceLimits");

                if (_balanceLimits.Value != 0)
                    _isEconomicsLimits = true;

                if (_balanceLimits.Key != -1)
                    _isEconomicsDebt = true;
            }

            LibraryCheck();
            
            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || player.IsNpc || !player.userID.IsSteamId()) continue;
                GetPlayerLimit(player);
                GetPlayerData(player).ShopKey = String.Empty;
            }

            SaveData();

            if (LangAPI != null && LangAPI.IsLoaded)
                _isLangAPIReady = LangAPI.Call<bool>("IsReady");
        }

        private DynamicConfigFile _buyCoolDowns;
        private DynamicConfigFile _sellCoolDowns;
        private DynamicConfigFile _buyLimitResetCoolDowns;
        private DynamicConfigFile _sellLimitResetCoolDowns;
        private DynamicConfigFile _bought;
        private DynamicConfigFile _sold;
        private DynamicConfigFile _limits;
        private DynamicConfigFile _playerData;
        private DynamicConfigFile _buttonData;

        private void Loaded()
        {
            _instance = this;
            _requestQueue = new RequestQueue();

            cmd.AddChatCommand(_config.shopcommand, this, CmdGUIShop);
            _buyCoolDowns = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/BuyCooldowns");
            _sellCoolDowns = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/SellCooldowns");
            _buyLimitResetCoolDowns = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/BuyLimitResetCoolDowns");
            _sellLimitResetCoolDowns = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/SellLimitResetCoolDowns");
            _bought = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/Purchases");
            _sold = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/Sales");
            _limits = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/Limits");
            _playerData = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/GUIShopPlayerConfigs");
            _buttonData = Interface.Oxide.DataFileSystem.GetFile(nameof(GUIShop) + "/GUIShopButtonSettings");
            LoadData();

            foreach (var category in _config.ShopCategories.Values)
            {
                if (category.Permission.IsNullOrEmpty() || permission.PermissionExists(category.PrefixPermission, this)) continue;

                permission.RegisterPermission(category.PrefixPermission, this);
            }
        }

        private void Unload()
        {
            try
            {
                foreach (BasePlayer player in BasePlayer.activePlayerList)
                {
                    DestroyUi(player, true);
                    DestroyGUIShopButton(player);
                    GetPlayerData(player).ShopKey = String.Empty;
                }
            }
            finally
            {
                try
                {
                    SaveData();
                }
                finally
                {
                    _itemRects = null;
                    _guishopItemIcons = null;
                    _imageListGUIShop = null;
                    _instance = null;
                }
            }
        }

        private void OnGroupPermissionGranted(string group, string perm)
        {
            if (perm.Equals(Button))
            {
                foreach (IPlayer player in covalence.Players.Connected.Where(p => permission.UserHasGroup(p.Id, group)))
                {
                    CreateGUIShopButton(player.Object as BasePlayer);
                }
            }
        }

        private void OnGroupPermissionRevoked(string group, string perm)
        {
            if (perm.Equals(Button))
            {
                foreach (IPlayer player in covalence.Players.Connected.Where(p => permission.UserHasGroup(p.Id, group)))
                {
                    DestroyGUIShopButton(player.Object as BasePlayer);
                }
            }
        }

        private void OnUserPermissionGranted(string id, string permName)
        {
            UserData userData = permission.GetUserData(id);
            if (userData != null && permission.GroupsHavePermission(userData.Groups, permName))
            {
                Puts($"This user {id} is already in a group that has {permName} please remove duplication");
            }
            if (permName.Equals(Button))
                CreateGUIShopButton(BasePlayer.Find(id));
        }

        private void OnUserPermissionRevoked(string userId, string perm)
        {
            if (perm.Equals(Button))
                DestroyGUIShopButton(BasePlayer.Find(userId));
        }

        private void OnPlayerSleepEnded(BasePlayer player)
        {
            if (!player.userID.IsSteamId()) return;
            CreateGUIShopButton(player);
            GetPlayerLimit(player);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            GetPlayerLimit(player);
        }

        private void OnPluginLoaded(Plugin name)
        {
            if (ImageLibrary != null && name.Name == ImageLibrary.Name && !_isRestart && ImageLibrary.Call<bool>("IsReady"))
            {
                PrintWarning("ImageLibrary has been detected and GUIShop Images are now being Processed");
                _imageLibraryCheck = 0;
                LibraryCheck();
            }

            if (Economics != null && name.Name == Economics.Name && Economics.Call("BalanceLimits") != null)
            {
                _balanceLimits = Economics.Call<KeyValuePair<int, int>>("BalanceLimits");
                if (_balanceLimits.Value != 0)
                    _isEconomicsLimits = true;

                if (_balanceLimits.Key != 0)
                    _isEconomicsDebt = true;
            }
        }

        private void OnServerSave()
        {
            SaveData();
        }

        #endregion

        #region ImageLibrary

        private void LibraryCheck()
        {
            if (ImageLibrary == null || !ImageLibrary.IsLoaded)
            {
                _imageLibraryCheck++;

                if (_imageLibraryCheck >= _config.ImageLibraryCounter)
                {
                    _isRestart = false;
                    PrintWarning(Lang("ImageLibraryFailure", null, _config.ImageLibraryCounter));
                    return;
                }

                timer.In(60, LibraryCheck);
                if (ImageLibrary == null)
                {
                    PrintWarning("ImageLibrary is not LOADED! please install");
                }
                else
                    PrintWarning("ImageLibrary appears to be occupied will check again in 1 minute");
                return;
            }

            LoadImages();
        }

        private void LoadImages()
        {
            _isRestart = false;
            _guishopItemIcons = new List<KeyValuePair<string, ulong>>();
            _imageListGUIShop = new Dictionary<string, string>();
            _imageListGUIShop.Add(GUIShopBackgroundImage, _config.BackgroundUrl);
            _imageListGUIShop.Add(GUIShopWelcomeImage, _config.GuiShopWelcomeUrl);
            _imageListGUIShop.Add(GUIShopAmount1Image, _config.AmountUrl);
            _imageListGUIShop.Add(GUIShopAmount2Image, _config.AmountUrl2);
            _imageListGUIShop.Add(GUIShopBuyImage, _config.BuyIconUrl);
            _imageListGUIShop.Add(GUIShopSellImage, _config.SellIconUrl);
            _imageListGUIShop.Add(GUIShopBackArrowImage, _config.BackButtonUrl);
            _imageListGUIShop.Add(GUIShopForwardArrowImage, _config.ForwardButtonUrl);
            _imageListGUIShop.Add(GUIShopCloseImage, _config.CloseButton);
            _imageListGUIShop.Add(GUIShopShopButton, _config.GUI.Image);
            _imageListGUIShop.Add(_config.IconUrl, _config.IconUrl);
   
            foreach (ShopItem shopItem in _config.ShopItems.Values)
            {
                if (!shopItem.Image.IsNullOrEmpty() && !_imageListGUIShop.ContainsKey(shopItem.Image))
                {
                    _imageListGUIShop.Add(shopItem.Image, shopItem.Image);
                }
            }

            ImageLibrary?.Call("ImportImageList", Name, _imageListGUIShop, 0UL, true, new Action(ShopReady));
            // Kitty V1: transactions do not depend on external image downloads.
            // Keep /shop usable if ImageLibrary is delayed or a legacy URL fails.
            _isShopReady = true;
        }
        private void ShopReady()
        {
            // Kitty V1: ImageLibrary may finish a prior import after hot reload.
            if (_config == null || _guishopItemIcons == null || _imageListGUIShop == null) return;
            _isShopReady = true;
            _guishopItemIcons.Clear();
            _imageListGUIShop.Clear();
            _imageLibraryCheck = 0;

            int AnyShops = 0;
            foreach (var enabled in _config.ShopCategories.Values.Select(x => x.EnabledCategory))
                if (enabled)
                    AnyShops++;

            if (AnyShops > 0)
                foreach (var player in BasePlayer.activePlayerList) CreateGUIShopButton(player);
        }

        private void OnLangAPIFinished()
        {
            _isLangAPIReady = true;
        }

        #endregion

        #region Main GUIShop UI

        private CuiElementContainer CreateGUIShopOverlay(BasePlayer player, bool toggle)
        {
            CuiElementContainer container = new CuiElementContainer();
            
            container.Add(new CuiElement
            {
                DestroyUi = "ButtonBack",
            });

            string material = _config.BackgroundImage ? "" : "RobotoCondensed-Bold.ttf";

            container.Add(new CuiPanel //This is the background transparency slider!
                {
                    Image =
                    {
                        Color = $"0 0 0 {GetUITransparency(player)}",
                        Material = material
                    },
                    RectTransform =
                    {
                        AnchorMin = "0 0", 
                        AnchorMax = "1 1"
                    },
                    CursorEnabled = true
                },
                "Overlay", GUIShopOverlayName);

            if (_config.BackgroundImage)
                container.Add(new CuiElement //Background image fix
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopBackgroundImage) //updated 2.0.7
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0 0",
                            AnchorMax = "1 1"
                        }
                    }
                });

            if (toggle)
            {
                container.Add(new CuiElement // GUIShop Welcome MSG
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopWelcomeImage)
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.3 0.85",
                            AnchorMax = "0.7 0.95"
                        }
                    }
                });

                /*
                container.Add(new CuiElement // Limit Icon
                {
                    Parent = ShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Url = GetText("", "image", player) // // Adjust position/size
                            // Png = ImageLibrary?.Call<string>("GetImage", LimitUrl)
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.28 0.6",
                            AnchorMax = "0.33 0.65"
                        }
                    }
                });
                */

                container.Add(new CuiElement // Amount Icon
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopAmount1Image) //2.0.7
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.53 0.6", 
                            AnchorMax = "0.58 0.65"
                        }
                    }
                });

                container.Add(new CuiElement // Buy Icon
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopBuyImage) //2.0.7
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.435 0.6", 
                            AnchorMax = "0.465 0.65"
                        }
                    }
                });

                container.Add(new CuiElement // Sell Icon
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopSellImage) //2.0.7
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.685 0.6", //Second digit = Hight Done. First Digit = Position on screen from left to right.
                            AnchorMax = "0.745 0.65" //Left to right size for msg
                        }
                    }
                });

                container.Add(new CuiElement // Amount Icon
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopAmount2Image) //2.0.7
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.8 0.6", 
                            AnchorMax = "0.85 0.65"
                        }
                    }
                });

                container.Add(new CuiElement //close button image
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopCloseImage) //2.0.7
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.45 0.14", 
                            AnchorMax = "0.55 0.19"
                        }
                    }
                });
            }

            container.Add(new CuiLabel //Welcome Msg
                {
                    Text =
                    {
                        Text = GetText(LangOrFallback("UI.Welcome", _config.WelcomeMsg, player.UserIDString), "label", player), //Updated to config output. https://i.imgur.com/Y9n5KgO.png
                        FontSize = 30,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.3 0.85", 
                        AnchorMax = "0.7 0.95"
                    }
                },
                GUIShopOverlayName);

            container.Add(new CuiLabel
                {
                    Text =
                    {
                        Text = GetText("", "label", player), //added Config output
                        FontSize = 20,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.2 0.6",
                        AnchorMax = "0.5 0.65" //"0.23 0.65" rebranded to Limit
                    }
                },
                GUIShopOverlayName);

            /*container.Add(new CuiLabel  //Adding missing Lable for limit function TODO
                {
                    Text = {
                        Text = "Limits",
                        FontSize = 20,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter,
                    },
                    RectTransform = {
                        AnchorMin = "0.18 0.6", //"0.2 0.6", Buy
                        AnchorMax = "0.5 0.65" //"0.7 0.65"  Buy
                    }
                },
                ShopOverlayName);  */

            container.Add(new CuiLabel // Amount Label
                {
                    Text =
                    {
                        Text = GetText(LangOrFallback("UI.AmountLabel", _config.AmountLabel, player.UserIDString), "label", player),
                        FontSize = 20,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleLeft
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.535 0.6", 
                        AnchorMax = "0.7 0.65"
                    }
                },
                GUIShopOverlayName);

            container.Add(new CuiLabel // Buy Price Label,
                {
                    Text =
                    {
                        Text = GetText(LangOrFallback("UI.BuyLabel", _config.BuyLabel, player.UserIDString), "label", player), //Updated
                        FontSize = 20,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.4 0.6", 
                        AnchorMax = "0.5 0.65"
                    }
                },
                GUIShopOverlayName);

            container.Add(new CuiLabel // Sell label
                {
                    Text =
                    {
                        Text = GetText(LangOrFallback("UI.SellLabel", _config.SellLabel, player.UserIDString), "label", player), //Sell $
                        FontSize = 20,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.54 0.6", //Second digit = Hight Done.
                        AnchorMax = "0.89 0.65" //Left to right size for msg
                    }
                },
                GUIShopOverlayName);

            container.Add(new CuiLabel //Amount Label
                {
                    Text =
                    {
                        Text = GetText(LangOrFallback("UI.AmountLabel2", _config.AmountLabel2, player.UserIDString), "label", player),
                        FontSize = 20,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.75 0.6", 
                        AnchorMax = "0.9 0.65"
                    }
                },
                GUIShopOverlayName);

            container.Add(new CuiButton //close button Label
                {
                    Button =
                    {
                        Close = GUIShopOverlayName,
                        Color = "0 0 0 0.40" //"1.4 1.4 1.4 0.14"  new
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.45 0.14", 
                        AnchorMax = "0.55 0.19"
                    },
                    Text =
                    {
                        Text = GetText(LangOrFallback("UI.CloseButton", _config.CloseButtonlabel, player.UserIDString), "label", player),
                        FontSize = 20,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    }
                },
                GUIShopOverlayName);

            if (ShopRecycling != null && ShopRecycling.IsLoaded)
                container.Add(new CuiButton
                {
                    Button = { Command = "shop.recycle", Color = "0.18 0.45 0.26 0.95" },
                    RectTransform = { AnchorMin = "0.66 0.14", AnchorMax = "0.795 0.19" },
                    Text = { Text = Lang("RecyclingButton", player.UserIDString), FontSize = 15, Align = TextAnchor.MiddleCenter }
                }, GUIShopOverlayName);
            return container;
        }

        private readonly CuiLabel _guishopDescription = new CuiLabel
        {
            Text =
            {
                Text = "{shopdescription}",
                FontSize = 15,
                Align = TextAnchor.MiddleCenter
            },
            RectTransform =
            {
                AnchorMin = "0.2 0.7", 
                AnchorMax = "0.8 0.75"
            }
        };

        private CuiElementContainer CreateGUIShopItemEntry(string itemKey, ShopItem shopItem, float ymax, float ymin,
            string shopKey, string color, bool pricebuttons, bool cooldown, BasePlayer player)
        {
            CuiElementContainer container = new CuiElementContainer();

            container.Add(new CuiLabel
                {
                    Text =
                    {
                        Text = (pricebuttons ? shopItem.GetSellPrice(player.UserIDString) : shopItem.GetBuyPrice(player.UserIDString))
                            .ToString(DisplayCulture(player.UserIDString)),
                        FontSize = 15,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    },
                    RectTransform =
                    {
                        AnchorMin = $"{(pricebuttons ? 0.675 : 0.4)} {ymin}",
                        AnchorMax = $"{(pricebuttons ? 0.755 : 0.5)} {ymax}"
                    }
                },
                GUIShopContentName);

            bool isKitOrCommand = !shopItem.Command.IsNullOrEmpty() || !string.IsNullOrEmpty(shopItem.KitName);

            // TODO finish feature integrations
            //bool isPrerequisite = !shopItem.Prerequisite.IsNullOrEmpty();
            // itemCount % 7 == 0 ? itemCount / 7 - 1: itemCount / 7;
           // finish autofix function > for experimental feature int[] autoFix = pricebuttons ? shopItem.SwapLimitToQuantitySoldLimit && shopItem.SellQuantity.Length == 1 && shopItem.SellLimit > 0 && shopItem.SellLimit % shopItem.SellQuantity.FirstOrDefault() == 0 ? shopItem.SellQuantity :  : shopItem.SwapLimitToQuantityBuyLimit && shopItem.BuyQuantity.Length > 0 ? : ;
            int[] maxSteps = pricebuttons ? shopItem.SellLimit == 0 && shopItem.SellQuantity.Length == 0 ? _config.steps : shopItem.SellLimit == 0 ? shopItem.SellQuantity :  shopItem.SellQuantity.Length == 0 ? new[] {1} : shopItem.SellQuantity : shopItem.BuyLimit == 0 && shopItem.BuyQuantity.Length == 0 ? _config.steps : shopItem.BuyLimit == 0 ? shopItem.BuyQuantity :  shopItem.BuyQuantity.Length == 0 ? new[] {1} : shopItem.BuyQuantity;

            if (isKitOrCommand)
            {
                maxSteps = new[] {1};
            }

            if (cooldown)
            {
                return container;
            }

            for (var i = 0; i < maxSteps.Length; i++)
            {
                container.Add(new CuiButton
                {
                    Button =
                    {
                        Command = $"shop.{(pricebuttons ? "Sell" : "buy")} {shopKey.Replace(" ", "_")} {itemKey.Replace(" ", "_")} {maxSteps[i]}",
                        Color = color
                    },
                    RectTransform =
                    {
                        AnchorMin = $"{(pricebuttons ? 0.775 : 0.5) + i * 0.03 + 0.001} {ymin}",
                        AnchorMax = $"{(pricebuttons ? 0.805 : 0.53) + i * 0.03 - 0.001} {ymax}"
                    },
                    Text =
                    {
                        Text = maxSteps[i].ToString(),
                        FontSize = maxSteps[i] >= 10000 ? 10 : maxSteps[i] >= 1000 ? 12 : 15,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    }
                }, GUIShopContentName);
            }

            if (!isKitOrCommand && !(!pricebuttons && shopItem.BuyCooldown > 0 || pricebuttons && shopItem.SellCooldown > 0) && !(!pricebuttons && shopItem.BuyLimitResetCoolDown > 0 || pricebuttons && shopItem.SellLimitResetCoolDown > 0))
            {
                container.Add(new CuiButton
                {
                    Button =
                    {
                        Command = $"shop.{(pricebuttons ? "Sell" : "buy")} {shopKey.Replace(" ", "_")} {itemKey.Replace(" ", "_")} all",
                        Color = color
                    },
                    RectTransform =
                    {
                        AnchorMin = $"{(pricebuttons ? _config.SellAllButton ? 0.775 : 0 : _config.BuyAllButton ? 0.5 : 0) + maxSteps.Length * 0.03 + 0.001} {ymin}",
                        AnchorMax = $"{(pricebuttons ? _config.SellAllButton ? 0.805 : 0 : _config.BuyAllButton ? 0.53 : 0) + maxSteps.Length * 0.03 - 0.001} {ymax}"
                    },
                    Text =
                    {
                        Text = Lang("UI.All", player.UserIDString),
                        FontSize = 15,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    }
                }, GUIShopContentName);
            }

            return container;
        }

        private void CreateGUIShopItemIcon(ref CuiElementContainer container, string item, float ymax, float ymin, ShopItem data, BasePlayer player)
        {
            var label = new CuiLabel
            {
                Text =
                {
                    Text = item,
                    FontSize = 15,
                    Color = GetUITextColor(player, _config.TextColor),
                    Align = TextAnchor.MiddleLeft
                },
                RectTransform =
                {
                    AnchorMin = $"0.05 {ymin}", 
                    AnchorMax = $"0.34 {ymax}"
                } // 0.1 0.3
            };

            container.Add(label, GUIShopContentName);

            if (!string.IsNullOrEmpty(data.Image))
            {
                string image = null;

                if ((bool)(ImageLibrary?.Call("HasImage", data.Image, 0UL) ?? false))
                    image = (string)ImageLibrary?.Call("GetImage", data.Image, 0UL, false);
                else
                    image = (string) ImageLibrary?.Call("GetImage", _config.IconUrl);

                container.Add(new CuiElement
                {
                    Parent = GUIShopContentName,
                    Components =
                    {
                        new CuiRawImageComponent { Png = image },
                        new CuiRectTransformComponent { AnchorMin = $"0.01 {ymin}", AnchorMax = $"0.04 {ymax}" } // 0.05 0.08
                    }
                });
            }
            else
            {
                string customPng = data.SkinId != 0UL && ServerItemIcons?.IsLoaded == true
                    ? ServerItemIcons.Call<string>("GetIcon", data.Shortname, data.SkinId)
                    : null;
                if (!string.IsNullOrEmpty(customPng))
                {
                    container.Add(new CuiElement
                    {
                        Parent = GUIShopContentName,
                        Components =
                        {
                            new CuiRawImageComponent { Png = customPng },
                            new CuiRectTransformComponent { AnchorMin = $"0.01 {ymin}", AnchorMax = $"0.04 {ymax}" }
                        }
                    });
                }
                else
                {
                    container.Add(new CuiElement
                    {
                        Parent = GUIShopContentName,
                        Components =
                        {
                            new CuiImageComponent
                            {
                                ItemId = data.ItemId,
                                SkinId = data.SkinId,
                            },
                            new CuiRectTransformComponent { AnchorMin = $"0.01 {ymin}", AnchorMax = $"0.04 {ymax}" } // 0.05 0.08
                        }
                    });
                }
            }

        }

        private void CreateGUIShopColorChanger(ref CuiElementContainer container, string shopKey, BasePlayer player, bool toggle)
        {
            container.Add(new CuiLabel
                {
                    Text =
                    {
                        Text = Lang("UI.Settings", player.UserIDString),
                        FontSize = 15,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.18 0.11", 
                        AnchorMax = "0.33 0.15"
                    }
                },
                GUIShopOverlayName, "DisplayTag");

            container.Add(new CuiButton //set button 1 + color
                {
                    Button =
                    {
                        Command = $"shop.colorsetting Text {shopKey.Replace(" ", "_")}",
                        Close = GUIShopOverlayName,
                        Color = GetSettingTypeToChange("Text")
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.10 0.09", 
                        AnchorMax = "0.17 0.12"
                    },
                    Text =
                    {
                        Text = Lang("UI.TextColor", player.UserIDString),
                        FontSize = 15,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter,
                        Font = "robotocondensed-regular.ttf"
                    }
                },
                GUIShopOverlayName,
                "SetTextColor");

            container.Add(new CuiButton //Toggle Botton (Has enable/disable config option)
                {
                    Button =
                    {
                        Command = $"shop.imageortext {shopKey.Replace(" ", "_")}",
                        Close = GUIShopOverlayName,
                        Color = "0 0 0 0"
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.06 0.09", 
                        AnchorMax = "0.10 0.12"
                    },
                    Text =
                    {
                        Text = Lang("UI.Toggle", player.UserIDString),
                        FontSize = 15,
                        Color = GetUITextColor(player, _config.TextColor),
                        Align = TextAnchor.MiddleCenter,
                        Font = "robotocondensed-regular.ttf"
                    }
                },
                GUIShopOverlayName,
                "Toggle");

            container.Add(new CuiButton //set button 3
                {
                    Button =
                    {
                        Command = $"shop.colorsetting Sell {shopKey.Replace(" ", "_")}",
                        Close = GUIShopOverlayName,
                        Color = GetSettingTypeToChange("Sell")
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.10 0.05", 
                        AnchorMax = "0.17 0.08"
                    },
                    Text =
                    {
                        Text = Lang("UI.SellColor", player.UserIDString),
                        FontSize = 15,
                        Align = TextAnchor.MiddleCenter,
                        Color = GetUITextColor(player, _config.TextColor),
                        Font = "robotocondensed-regular.ttf"
                    }
                },
                GUIShopOverlayName,
                "SellChanger");

            container.Add(new CuiButton //set button 2
                {
                    Button =
                    {
                        Command = $"shop.colorsetting Buy {shopKey.Replace(" ", "_")}",
                        Close = GUIShopOverlayName,
                        Color = GetSettingTypeToChange("Buy")
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.10 0.02", 
                        AnchorMax = "0.17 0.05"
                    },
                    Text =
                    {
                        Text = Lang("UI.BuyColor", player.UserIDString),
                        FontSize = 15,
                        Align = TextAnchor.MiddleCenter,
                        Color = GetUITextColor(player, _config.TextColor),
                        Font = "robotocondensed-regular.ttf"
                    }
                },
                GUIShopOverlayName,
                "BuyChanger");

            container.Add(new CuiLabel //Display Bar
                {
                    Text =
                    {
                        Text = "ⅢⅢⅢⅢⅢⅢⅢⅢ",
                        Color = GetUITextColor(player, _config.TextColor),
                        FontSize = 20,
                        Align = TextAnchor.MiddleCenter
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.80 0.19", 
                        AnchorMax = $"{0.80 + AnchorBarMath(player)} 0.24"
                    }
                },
                GUIShopOverlayName, "ProgressBar");

            if (toggle)
            {
                container.Add(new CuiElement
                {
                    Parent = GUIShopOverlayName, Name = "toggled",
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopForwardArrowImage)
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.85 0.14",
                            AnchorMax = "0.90 0.19"
                        }
                    }
                });
                container.Add(new CuiElement
                {
                    Parent = GUIShopOverlayName, Name = "toggled2",
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopBackArrowImage)
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.80 0.14",
                            AnchorMax = "0.85 0.19"
                        }
                    }
                });
            }

            container.Add(new CuiButton
                {
                    Button =
                    {
                        Command = $"shop.transparency increase {shopKey.Replace(" ", "_")}",
                        Close = GUIShopOverlayName,
                        Color = "0 0 0 0.40"
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.85 0.14", 
                        AnchorMax = "0.90 0.19"
                    },
                    Text =
                    {
                        Text = GetText("+", "label", player), //_config.ForwardButtonText
                        Color = GetUITextColor(player, _config.TextColor),
                        FontSize = 30, Align = TextAnchor.MiddleCenter,
                        Font = "robotocondensed-regular.ttf"
                    }
                },
                GUIShopOverlayName, "MoreTP");

            container.Add(new CuiButton
                {
                    Button =
                    {
                        Command = $"shop.transparency decrease {shopKey.Replace(" ", "_")}",
                        Close = GUIShopOverlayName,
                        Color = "0 0 0 0.40"
                    },
                    RectTransform =
                    {
                        AnchorMin = "0.80 0.14", 
                        AnchorMax = "0.85 0.19"
                    },
                    Text =
                    {
                        Text = GetText("-", "label", player),
                        Color = GetUITextColor(player, _config.TextColor),
                        FontSize = 30, Align = TextAnchor.MiddleCenter,
                        Font = "robotocondensed-regular.ttf"
                    }
                },
                GUIShopOverlayName, "LessTP");

            container.Add(new CuiPanel
            {
                Image =
                {
                    Color = $"0 0 0 0"
                },
                RectTransform =
                {
                    AnchorMin = "0.18 0.01", 
                    AnchorMax = "0.33 0.12"
                }
            }, GUIShopOverlayName, GUIShopColorPicker);

            int itemPos = 0;

            foreach (string color in _config.ColorsUI)
            {
                int numberPerRow = 4;

                float padding = 0.03f; // Space between each 
                float margin = (0.01f + padding); //left to right alignment adjuster

                //Puts("{0}", padding * (numberPerRow + 1) / numberPerRow);
                float width = ((0.975f - (padding * (numberPerRow + 1))) / numberPerRow);
                //Puts("{0}", width * 1.75f);
                float height = (width * 1.975f);

                int row = (int) Math.Floor((float) itemPos / numberPerRow);
                int col = (itemPos - (row * numberPerRow));
                container.Add(new CuiButton
                {
                    Button =
                    {
                        Command = $"shop.uicolor {HexToColor(color)} {shopKey.Replace(" ", "_")}",
                        Close = GUIShopOverlayName,
                        Color = $"{HexToColor(color)} 0.9"
                    },
                    RectTransform =
                    {
                        AnchorMin = $"{margin + (width * col) + (padding * col)} {(0.975f - padding) - ((row + 1) * height) - (padding * row)}",
                        AnchorMax = $"{margin + (width * (col + 1)) + (padding * col)} {(0.93f - padding) - (row * height) - (padding * row)}"
                    },
                    Text =
                    {
                        Text = "",
                    }
                }, GUIShopColorPicker, $"ColorPicker_{color}");
                itemPos++;
            }
        }

        private void CreateGUIShopChangePage(ref CuiElementContainer container, string shopKey, int minus, int plus, BasePlayer player, bool toggle)
        {
            if (toggle)
            {
                container.Add(new CuiElement
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopBackArrowImage)
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.345 0.14",
                            AnchorMax = "0.445 0.19"
                        }
                    }
                });
                container.Add(new CuiElement
                {
                    Parent = GUIShopOverlayName,
                    Components =
                    {
                        new CuiRawImageComponent
                        {
                            Png = ImageLibrary?.Call<string>("GetImage", GUIShopForwardArrowImage)
                        },
                        new CuiRectTransformComponent
                        {
                            AnchorMin = "0.555 0.14",
                            AnchorMax = "0.655 0.19"
                        }
                    }
                });
            }

            if (_shopPage[player.userID] != minus)
            {
                container.Add(new CuiButton
                    {
                        Button =
                        {
                            Command = $"shop.show {shopKey.Replace(" ", "_")} {minus}",
                            Color = "0 0 0 0.40"
                        },
                        RectTransform =
                        {
                            AnchorMin = "0.345 0.14", 
                            AnchorMax = "0.445 0.19"
                        },
                        Text =
                        {
                            Text = GetText(LangOrFallback("UI.BackButton", _config.BackButtonText, player.UserIDString), "label", player),
                            Color = GetUITextColor(player, _config.TextColor),
                            FontSize = 20,
                            Align = TextAnchor.MiddleCenter,
                            Font = "robotocondensed-regular.ttf"
                        }
                    },
                    GUIShopOverlayName,
                    "ButtonBack");
            }

            if (_shopPage[player.userID] != plus)
            {
                container.Add(new CuiButton
                    {
                        Button =
                        {
                            Command = $"shop.show {shopKey.Replace(" ", "_")} {plus}",
                            Color = "0 0 0 0.40"
                        },
                        RectTransform =
                        {
                            AnchorMin = "0.555 0.14",
                            AnchorMax = "0.655 0.19"
                        },
                        Text =
                        {
                            Text = GetText(LangOrFallback("UI.ForwardButton", _config.ForwardButtonText, player.UserIDString), "label", player),
                            Color = GetUITextColor(player, _config.TextColor),
                            FontSize = 20,
                            Align = TextAnchor.MiddleCenter,
                            Font = "robotocondensed-regular.ttf"
                        }
                    },
                    GUIShopOverlayName,
                    "ButtonForward");
            }
        }

        private void CreateShopButton(ref CuiElementContainer container, ShopCategory shopCategory, int minus, int rowPos, BasePlayer player) 
        {
            container.Add(new CuiButton
            {
                Button =
                {
                    Command = $"shop.show {shopCategory.DisplayName.Replace(" ", "_")} {minus}",
                    Color = "0.5 0.5 0.5 0.5" //"1.2 1.2 1.2 0.24" new
                },
                RectTransform =
                {
                    AnchorMin = _categoryRects[rowPos][0], // $"{(0.09 + (rowPos * 0.056))} 0.78", // * 0.056 = Margin for more buttons... less is better
                    AnchorMax = _categoryRects[rowPos][1] //$"{(0.14 + (rowPos * 0.056))} 0.82"
                },
                Text =
                {
                    Text = CategoryName(shopCategory.DisplayName, player.UserIDString),
                    Align = TextAnchor.MiddleCenter,
                    Color = GetUITextColor(player, shopCategory.DisplayNameColor ?? _config.TextColor),
                    Font = "robotocondensed-regular.ttf",
                    FontSize = 12
                }
            }, GUIShopOverlayName, shopCategory.DisplayName);
        }

        private void DestroyUi(BasePlayer player, bool full = false)
        {
            CuiHelper.DestroyUi(player, GUIShopContentName);
            CuiHelper.DestroyUi(player, "ButtonForward");
            CuiHelper.DestroyUi(player, "ButtonBack");
            if (!full) return;
            CuiHelper.DestroyUi(player, GUIShopDescOverlay);
            CuiHelper.DestroyUi(player, GUIShopOverlayName);
        }

        #endregion

        #region GUIShop Overlay Button

        private void CreateGUIShopButton(BasePlayer player)
        {
            if (player == null || !player.userID.IsSteamId() || !player.IsAlive()) return;

            if (!permission.UserHasPermission(player.UserIDString, Button)) return;

            if (_playerDisabledButtonData.Contains(player.UserIDString))
            {
                DestroyGUIShopButton(player); 
                return;
            }

            CuiHelper.DestroyUi(player, Button);
            var elements = new CuiElementContainer();
            var shopButton = elements.Add(new CuiPanel
            {
                Image = { Color = _instance._config.GUI.Color }, //$"{HexToColor(_instance._config.GUI.Color)} 0.15" },
                RectTransform = {
                    AnchorMin = _config.GUI.GUIButtonPosition.AnchorsMin,
                    AnchorMax = _config.GUI.GUIButtonPosition.AnchorsMax,
                    OffsetMin = _config.GUI.GUIButtonPosition.OffsetsMin,
                    OffsetMax = _config.GUI.GUIButtonPosition.OffsetsMax
                },
                CursorEnabled = false
            }, "Overlay", Button);

            elements.Add(new CuiElement
            {
                Parent = Button,
                Components = {
                    new CuiRawImageComponent { Png = ImageLibrary?.Call<string>("GetImage", GUIShopShopButton) },
                    new CuiRectTransformComponent { AnchorMin = "0 0", AnchorMax = "1 1" }
                }
            });

            elements.Add(new CuiButton
            {
                Button =
                {
                    Command = "shop.button", 
                    Color = "0 0 0 0"
                },
                RectTransform =
                {
                    AnchorMin = "0 0", 
                    AnchorMax = "1 1"
                },
                Text =
                {
                    Text = ""
                }
            }, shopButton);

            CuiHelper.AddUi(player, elements);
        }

        private void DestroyGUIShopButton(BasePlayer player)
        {
            CuiHelper.DestroyUi(player, Button);
        }

        #endregion

        #region Currency

        [Flags]
        public enum InventoryTypes
        {
            ContainerMain,
            ContainerBelt,
            ContainerWear,
            ContainerAll = ContainerMain | ContainerBelt | ContainerWear
        }

        private int GetAmount(PlayerInventory inventory, InventoryTypes type, int itemid, string display, bool used, ulong skinId = 0UL)
        {
            if (itemid == 0)
                return 0;
            int num = 0;
            if (inventory.containerMain != null && type.HasFlag(InventoryTypes.ContainerMain))
                num += GetAmount(inventory.containerMain, itemid, display, used, skinId);
            if (inventory.containerBelt != null && type.HasFlag(InventoryTypes.ContainerBelt))
                num += GetAmount(inventory.containerBelt, itemid, display, used, skinId);
            if (inventory.containerWear != null && type.HasFlag(InventoryTypes.ContainerWear))
                num += GetAmount(inventory.containerWear, itemid, display, used, skinId);
            return num;
        }

        private int GetAmount(ItemContainer container, int itemid, string display, bool used, ulong skinId)
        {
            int num = 0;
            foreach (Item obj in container.itemList)
            {
                if (obj.isBroken || obj.hasCondition && !used && obj.amount == 1 && obj.condition < obj.info.condition.max) continue;

                if (!string.IsNullOrEmpty(display) ? 
                        obj.name == display && obj.info.itemid == itemid && obj.skin == skinId && (!obj.hasCondition || used && obj.hasCondition || obj.hasCondition && obj.condition == obj.info.condition.max || obj.hasCondition && !used && obj.amount != 1 && obj.condition < obj.info.condition.max) : 
                        string.IsNullOrEmpty(display) && obj.info.itemid == itemid && obj.skin == skinId && (!obj.hasCondition || used && obj.hasCondition || obj.hasCondition && obj.condition == obj.info.condition.max || obj.hasCondition && !used && obj.amount != 1 && obj.condition < obj.info.condition.max))
                {
                    if (!obj.hasCondition || used && obj.hasCondition || obj.hasCondition && obj.condition == obj.info.condition.max)
                        num += obj.amount;
                    else
                        num += obj.amount - 1;
                }
            }
            return num;
        }

        private double GetCurrency(ShopCategory shop, BasePlayer player)
        {
            if (shop?.Currency.Contains("custom") == true)
            {
                return GetAmount(player.inventory, _config.AllowedSellContainers, shop.CustomCurrencyIDs, shop.CustomCurrencyNames, shop.CustomCurrencyAllowSellOfUsedItems, shop.CustomCurrencySkinIDs);
            }

            if (Economics != null && (_config.Economics || shop?.Currency.Contains("economics") == true))
            {
                return (double) Economics.Call("Balance", player.UserIDString);
            }

            if (ServerRewards != null && (_config.ServerRewards || shop?.Currency.Contains("serverrewards") == true))
            {
                return (int)ServerRewards.Call("CheckPoints", player.UserIDString);
            }

            if (_config.CustomCurrency)
            {
                return GetAmount(player.inventory, _config.AllowedSellContainers, _config.CustomCurrencyID, _config.CustomCurrencyName, _config.CustomCurrencyAllowSellOfUsedItems, _config.CustomCurrencySkinID);
            }

            return 0;
        }

        private int Take(PlayerInventory inventory, InventoryTypes type, List<Item> collect, int itemid, int amount, bool used, string display, ulong skinId = 0UL)
        {
            int num1 = 0;
            if (inventory.containerMain != null && type.HasFlag(InventoryTypes.ContainerMain))
            {
                int num2 = Take(inventory.containerMain, collect, itemid, amount, used, display, skinId);
                num1 += num2;
                amount -= num2;
            }

            if (amount <= 0)
                return num1;
            if (inventory.containerBelt != null && type.HasFlag(InventoryTypes.ContainerBelt))
            {
                int num2 = Take(inventory.containerBelt, collect, itemid, amount, used, display, skinId);
                num1 += num2;
                amount -= num2;
            }

            if (amount <= 0 || inventory.containerWear == null && type.HasFlag(InventoryTypes.ContainerWear))
                return num1;
            int num3 = Take(inventory.containerWear, collect, itemid, amount, used, display, skinId);
            num1 += num3;
            amount -= num3;
            return num1;
        }

        private int Take(ItemContainer container, List<Item> collect, int itemid, int iAmount, bool used, string display, ulong skinId)
        {
            int num1 = 0;
            if (iAmount == 0) return num1;
            List<Item> list = Facepunch.Pool.Get<List<Item>>();
            foreach (Item obj in container.itemList)
            {
                if (obj.isBroken || obj.hasCondition && used == false && obj.amount == 1 && obj.condition < obj.info.condition.max) continue;
                if (obj.info.itemid == itemid && obj.skin == skinId && (display.IsNullOrEmpty() ? used ? !obj.hasCondition || obj.hasCondition : !obj.hasCondition || obj.hasCondition && obj.condition == obj.maxCondition :
                        obj.name.IsNullOrEmpty() || !obj.name.IsNullOrEmpty() && obj.name == display && used ? !obj.hasCondition || obj.hasCondition : !obj.hasCondition || obj.hasCondition && obj.condition == obj.maxCondition))
                {
                    int num2 = iAmount - num1;
                    if (num2 > 0)
                    {
                        if (obj.amount > num2)
                        {
                            obj.MarkDirty();
                            obj.amount -= num2;
                            num1 += num2;
                            Item byItemId = ItemManager.CreateByItemID(itemid, num2, obj.skin);
                            byItemId.name = obj.name;
                            byItemId.amount = num2;
                            byItemId.CollectedForCrafting(container.playerOwner);
                            if (collect != null)
                            {
                                collect.Add(byItemId);
                                break;
                            }

                            byItemId.Remove();

                            break;
                        }

                        if (obj.amount <= num2)
                        {
                            num1 += obj.amount;
                            list.Add(obj);
                            collect?.Add(obj);
                        }

                        if (num1 == iAmount)
                            break;
                    }
                }
            }

            foreach (Item obj in list)
            {
                obj.RemoveFromContainer();
                obj.Remove();
            }
            Facepunch.Pool.FreeUnmanaged<Item>(ref list);
            return num1;
        }

        private int GetAmountPrice(double amount)
        {
            if (amount <= 0.5)
            {
                return (int)Math.Ceiling(amount);
            }
        
            return (int)Math.Round(amount);
        }

        private bool TakeCurrency(ShopCategory shop, BasePlayer player, double amount)
        {
            if (shop?.Currency.Contains("custom") == true && GetAmount(player.inventory, _config.AllowedSellContainers, shop.CustomCurrencyIDs, shop.CustomCurrencyNames, shop.CustomCurrencyAllowSellOfUsedItems, shop.CustomCurrencySkinIDs) >= GetAmountPrice(amount))
            {
                if (string.IsNullOrEmpty(shop.CustomCurrencyNames) == false)
                {
                    Take(player.inventory, _config.AllowedSellContainers, null, shop.CustomCurrencyIDs, GetAmountPrice(amount), shop.CustomCurrencyAllowSellOfUsedItems, shop.CustomCurrencyNames, shop.CustomCurrencySkinIDs);
                    return true;
                }
                Take(player.inventory, _config.AllowedSellContainers, null, shop.CustomCurrencyIDs, GetAmountPrice(amount), shop.CustomCurrencyAllowSellOfUsedItems, null, shop.CustomCurrencySkinIDs);
                return true;
            }

            if (_config.Economics && Economics != null || Economics != null && shop?.Currency.Contains("economics") == true)
            {
                return Economics.Call<bool>("Withdraw", player.UserIDString, amount);
            }

            if (_config.ServerRewards && ServerRewards != null || ServerRewards != null && shop?.Currency.Contains("serverrewards") == true)
            {
                return ServerRewards.Call<object>("TakePoints", player.userID, GetAmountPrice(amount)) != null;
            }

            if (_config.CustomCurrency && GetAmount(player.inventory, _config.AllowedSellContainers, _config.CustomCurrencyID, _config.CustomCurrencyName, _config.CustomCurrencyAllowSellOfUsedItems, _config.CustomCurrencySkinID) >= GetAmountPrice(amount))
            {
                if (_config.CustomCurrencyName.IsNullOrEmpty() == false)
                {
                    Take(player.inventory, _config.AllowedSellContainers, null, _config.CustomCurrencyID, GetAmountPrice(amount), _config.CustomCurrencyAllowSellOfUsedItems, _config.CustomCurrencyName, _config.CustomCurrencySkinID);
                    return true;
                }
                Take(player.inventory, _config.AllowedSellContainers, null, _config.CustomCurrencyID, GetAmountPrice(amount), _config.CustomCurrencyAllowSellOfUsedItems, null, _config.CustomCurrencySkinID);
                return true;
            }

            return false;
        }

        private void AddCurrency(ShopCategory shop, BasePlayer player, double amount, string item) // Updated 2.2.49 Fixed Currency item not including names?
        {
            if (shop?.Currency.Contains("custom") == true)
            {
                Item currency = ItemManager.CreateByItemID(shop.CustomCurrencyIDs, GetAmountPrice(amount), shop.CustomCurrencySkinIDs);
                if (!shop.CustomCurrencyNames.IsNullOrEmpty())
                {
                    currency.name = shop.CustomCurrencyNames;
                    //currency.MarkDirty();
                }
                player.GiveItem(currency);
                return;
            }

            if (_config.Economics && Economics != null || Economics != null && shop?.Currency.Contains("economics") == true || Economics != null && item.Contains("economics") && _isEconomicsDebt)
            {
                Economics?.Call("Deposit", player.UserIDString, amount);
                return;
            }

            if (_config.ServerRewards && ServerRewards != null || ServerRewards != null && shop?.Currency.Contains("serverrewards") == true)
            {
                ServerRewards?.Call("AddPoints", player.UserIDString, GetAmountPrice(amount));
                return;
            }

            if (_config.CustomCurrency)
            {
                Item currency = ItemManager.CreateByItemID(_config.CustomCurrencyID, GetAmountPrice(amount), _config.CustomCurrencySkinID);
                if (!_config.CustomCurrencyName.IsNullOrEmpty())
                {
                    currency.name = _config.CustomCurrencyName;
                    //currency.MarkDirty();
                }

                player.GiveItem(currency);
            }
        }

        #endregion

        #region Shop

        private void ShowGUIShops(BasePlayer player, string shopKey, int from = 0, bool fullPaint = true, bool refreshFunds = false)
        {
            bool toggle = GetPlayerData(player).ImageOrText;
            _shopPage[player.userID] = from;

            ShopCategory shop;
            if (!_config.ShopCategories.TryGetValue(shopKey, out shop))
            {
                SendReply(player, Lang("ErrorShop", player.UserIDString));
                return;
            }

            if (_config.BlockMonuments && !shop.EnableNPC && IsNearMonument(player))
            {
                SendReply(player, Lang("BlockedMonuments", player.UserIDString));
                return;
            }

            ItemLimit itemLimit = GetPlayerLimit(player);
            double playerCoins = GetCurrency(shop, player);

            CuiElementContainer container;

            string descTemplate = LangOrFallback("CatDesc." + shop.DisplayName, shop.Description, player.UserIDString);
            _guishopDescription.Text.Text = string.Format(DisplayCulture(player.UserIDString), descTemplate, playerCoins);
            _guishopDescription.Text.Color = GetUITextColor(player, shop.DescriptionColor ?? _config.TextColor);

            if (fullPaint)
            {
                CuiHelper.DestroyUi(player, GUIShopOverlayName);

                container = CreateGUIShopOverlay(player, toggle);

                container.Add(_guishopDescription, GUIShopOverlayName, GUIShopDescOverlay);

                if (permission.UserHasPermission(player.UserIDString, Color) || _config.PersonalUI)
                {
                    CreateGUIShopColorChanger(ref container, shopKey, player, toggle); //2.0.7 updating UI
                }

                int rowPos = 0;

                string vendor = String.Empty;
                foreach (string id in shop.NpcIds)
                {
                    if (NearNpc(id ,player))
                    {
                        vendor = id;
                    }
                }

                if (shop.EnableNPC && !string.IsNullOrEmpty(vendor))
                {
                    foreach (ShopCategory cat in _config.ShopCategories.Values.Where(i => i.EnableNPC && i.NpcIds.Contains(vendor)))
                    {
                        if (!string.IsNullOrEmpty(cat.Permission) && !permission.UserHasPermission(player.UserIDString, cat.PrefixPermission)) continue;
                        CreateShopButton(ref container, cat, from, rowPos, player);
                        rowPos++;
                    }
                }
                else
                {
                    foreach (ShopCategory cat in _config.ShopCategories.Values.Where(i => i.EnabledCategory))
                    {
                        if (!string.IsNullOrEmpty(cat.Permission) && !permission.UserHasPermission(player.UserIDString, cat.PrefixPermission)) continue;
                        CreateShopButton(ref container, cat, from, rowPos, player);
                        rowPos++;
                    }
                }
            }
            else
            {
                container = new CuiElementContainer();
            }

            CuiHelper.DestroyUi(player, GUIShopContentName);
            CuiHelper.DestroyUi(player, "ButtonBack");
            CuiHelper.DestroyUi(player, "ButtonForward");

            container.Add(new CuiPanel
            {
                Image =
                {
                    Color = "0 0 0 0"  //was 0 0 0 1
                },
                RectTransform =
                {
                    AnchorMin = "0 0.2", 
                    AnchorMax = "1 0.6"
                }
            }, GUIShopOverlayName, GUIShopContentName);

            if (refreshFunds)
            {
                CuiHelper.DestroyUi(player, GUIShopDescOverlay);
                container.Add(_guishopDescription, GUIShopOverlayName, GUIShopDescOverlay);
            }

            int itemIndex = 0;

            GetCategoryItems(shop);

            foreach (var entry in shop.ShopItems.Skip(from * 7).Take(7))
            {
                ShopItem data = entry.Value;
                float cachedRect = _itemRects[itemIndex][0];
                float cachedRect2 = _itemRects[itemIndex][1];

                itemLimit.CheckBuyLimit(data.Shortname, data.BuyLimit);
                itemLimit.CheckSellLimit(data.Shortname, data.SellLimit);

                int B = 0;
                int S = 0;

                if (data.BuyLimit > 0)
                {
                    B = itemLimit.BLimit[data.Shortname] == 0 ? data.BuyLimit : data.BuyLimit - itemLimit.BLimit[data.Shortname];
                }

                if (data.SellLimit > 0)
                {
                    S = itemLimit.SLimit[data.Shortname] == 0 ? data.SellLimit : data.SellLimit - itemLimit.SLimit[data.Shortname];
                }

                string cooldowndescription = string.Empty;
                string limitdescription = string.Empty;

                double sellCooldown;
                double buyCooldown;
                double buylimitcooldown;
                double selllimitcooldown;

                bool hasSellCooldown =
                    data.SellLimitResetCoolDown > 0 && HasSellLimitCoolDown(player.userID, entry.Key, out selllimitcooldown) ||
                    data.SellCooldown > 0 && HasSellCooldown(player.userID, entry.Key, out sellCooldown);

                bool hasBuyCooldown =
                    data.BuyLimitResetCoolDown > 0 && HasBuyLimitCoolDown(player.userID, entry.Key, out buylimitcooldown) ||
                    data.BuyCooldown > 0 && HasBuyCooldown(player.userID, entry.Key, out buyCooldown);

                bool cooldown = data.BuyCooldown > 0 || data.SellCooldown > 0 || data.BuyLimit > 0 || data.SellLimit > 0;

                if (data.BuyCooldown > 0)
                {
                    cooldowndescription += " (" + Lang("UI.BuyCooldown", player.UserIDString, FormatTime(data.BuyCooldown)) + ")";
                }

                if (data.SellCooldown > 0)
                {
                    cooldowndescription += " (" + Lang("UI.SellCooldown", player.UserIDString, FormatTime(data.SellCooldown)) + ")";
                }

                if (data.BuyLimit > 0)
                {
                    if (data.BuyLimitResetCoolDown > 0 && HasBuyLimitCoolDown(player.userID, entry.Key, out buylimitcooldown))
                    {
                        limitdescription += " (" + Lang("UI.BuyReset", player.UserIDString, FormatTime((long)(buylimitcooldown - CurrentTime()))) + ")";
                    }
                    else
                    {
                        limitdescription += " (" + Lang("UI.BuyLimit", player.UserIDString, B) + ")";
                    }
                }

                if (data.SellLimit > 0)
                {
                    if (data.SellLimitResetCoolDown > 0 && HasSellLimitCoolDown(player.userID, entry.Key, out selllimitcooldown))
                    {
                        limitdescription += " (" + Lang("UI.SellReset", player.UserIDString, FormatTime((long)(selllimitcooldown - CurrentTime()))) + ")";
                    }
                    else
                    {
                        limitdescription += " (" + Lang("UI.SellLimit", player.UserIDString, S) + ")";
                    }
                }

                string name = GetItemDisplayName(data, player.UserIDString);
                if (cooldown)
                {
                    name += "<size=11>\n" + cooldowndescription + limitdescription + "</size>";
                }

                CreateGUIShopItemIcon(ref container, name, cachedRect, cachedRect2, data, player);

                if (data.EnableBuy)
                    container.AddRange(CreateGUIShopItemEntry(entry.Key, data, cachedRect, cachedRect2,
                        shopKey, GetUIBuyBoxColor(player), false, hasBuyCooldown, player));

                if (data.EnableSell)
                    container.AddRange(CreateGUIShopItemEntry(entry.Key, data, cachedRect, cachedRect2,
                        shopKey, GetUISellBoxColor(player), true, hasSellCooldown, player));

                itemIndex++;
            }

            int itemCount = shop.ShopItems.Count;
            int totalPages = itemCount == 7 ? 0 : itemCount % 7 == 0 ? itemCount / 7 - 1: itemCount / 7;

            int minfrom = from <= 0 ? 0 : from - 1;
            int maxfrom = itemIndex != 7 || totalPages == 0 || totalPages == from ? from : from + 1;

            CreateGUIShopChangePage(ref container, shopKey, minfrom, maxfrom, player, toggle);

            CuiHelper.AddUi(player, container);
        }

        private void GetCategoryItems(ShopCategory category)
        {
            if (category.ShopItems != null) return;

            // DisplayName may be translated; only the configured key identifies a shop command.
            category.ShopItems = new Dictionary<string, ShopItem>();
            foreach (string key in category.Items)
            {
                if (_config.ShopItems.TryGetValue(key, out ShopItem item))
                    category.ShopItems.Add(key, item);
            }
        }

        private string CheckAction(BasePlayer player, string shopKey, string item, string ttype)
        {
            if (!_config.ShopCategories.ContainsKey(shopKey) || !_config.ShopCategories[shopKey].EnabledCategory && !_config.ShopCategories[shopKey].EnableNPC || !string.IsNullOrEmpty(_config.ShopCategories[shopKey].Permission) && !permission.UserHasPermission(player.UserIDString, _config.ShopCategories[shopKey].PrefixPermission))
            {
                string action = Lang(ttype == "buy" ? "UI.BuyLabel" : "UI.SellLabel", player.UserIDString);
                return Lang("DeniedActionInShop", player.UserIDString, action);
            }

            if (!_config.ShopItems.ContainsKey(item) || !_config.ShopCategories[shopKey].Items.Contains(item))
            {
                return Lang("ItemNotFound", player.UserIDString);
            }

            if (!_config.ShopCategories[shopKey].EnabledCategory && _config.ShopCategories[shopKey].EnableNPC && _config.ShopCategories[shopKey].NpcIds.Count > 0)
            {
                string vendor = String.Empty;
                foreach (string id in _config.ShopCategories[shopKey].NpcIds)
                {
                    if (NearNpc(id ,player))
                    {
                        vendor = id;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(vendor))
                    return Lang("NoPerm", player.UserIDString, CategoryName(shopKey, player.UserIDString));
            }

            if (!_config.ShopItems[item].EnableBuy && ttype == "buy")
            {
                return Lang("ItemNotEnabled", player.UserIDString, ttype);
            }

            if (!_config.ShopItems[item].EnableSell && ttype == "Sell")
            {
                return Lang("ItemNotEnabled", player.UserIDString, ttype);
            }

            return null;
        }

        private string IsShop(BasePlayer player, string shopKey)
        {
            if (!_config.ShopCategories.ContainsKey(shopKey))
                return Lang("ErrorShop", player.UserIDString);

            return null;
        }

        #endregion

        #region Buy

        // Updated to support LangAPI + Fixes message responses to be more accurate when failing to take currencies.

        private int newamounts = 0;
        private string TryShopBuy(BasePlayer player, string shopKey, string item, int amount, bool isAll)
        {
            var slots = FreeSlots(player);
            if (isAll && _isEconomicsDebt)
            {
                ShopCategory shopCategory = _config.ShopCategories[shopKey];
                if (shopCategory != null && (shopCategory.Currency.Equals("economics") || string.IsNullOrEmpty(shopCategory.Currency) && _config.Economics))
                {
                    double balance = Economics.Call<double>("Balance", player.UserIDString);
                    int max = _balanceLimits.Key;
                    ShopItem datas = _config.ShopItems[item];
                    double price = datas.GetBuyPrice(player.UserIDString);
                    int newamount = 0;

                    if (balance.Equals(max))
                    {
                        return Lang("EconomicsMaxDebt", player.UserIDString);
                    }

                    //Puts($"{balance > max} {max < balance}");
                    while (balance > max)
                    {
                        balance -= price;
                        newamount++;
                    }

                    //Puts($"current {balance}, max {max}, new amount {newamount}, new balance{balance}");
                    amount = newamount;
                    newamounts = newamount;
                }
            }
            else if (amount <= 0)
            {
                return Lang("NotNothingShopFail", player.UserIDString);
            }

            string success = IsShop(player, shopKey);
            if (success != null)
            {
                return success;
            }

            success = CheckAction(player, shopKey, item, "buy");
            if (success != null)
            {
                return success;
            }

            success = CanBuy(player, _config.ShopCategories[shopKey], item, amount, isAll);
            if (success != null)
            {
                return success;
            }

            if (slots == 0)
            {
                //Puts("called here");
                return Lang("InventoryFull", player.UserIDString);
            }

            ShopItem data = _config.ShopItems[item];

            if (data.Shortname == "supply.signal" && data.SkinId >= 78802410101UL && data.SkinId <= 78802410104UL &&
                (HeliChallenge == null || !HeliChallenge.IsLoaded))
                return Lang("HeliUnavailable", player.UserIDString);

            if (data.Shortname == "supply.signal" && data.SkinId >= 78802410201UL && data.SkinId <= 78802410204UL &&
                !(TankChallenge?.Call("IsRewardReady") is bool ready && ready))
                return Lang("TankUnavailable", player.UserIDString);

            var purchase = data.GetBuyPrice(player.UserIDString) * amount;

            if (!TakeCurrency(_config.ShopCategories[shopKey], player, purchase))
            {
                ItemDefinition itemDef = ItemManager.FindItemDefinition(_config.ShopCategories[shopKey].CustomCurrencyIDs);
                string type = _config.ShopCategories[shopKey].Currency;
                if (string.IsNullOrEmpty(type)) type = Currency;
                if (string.Equals(type, "custom", StringComparison.OrdinalIgnoreCase) && itemDef != null)
                    type = GetItemDisplayName(itemDef.shortname, itemDef.displayName.english, player.UserIDString);
                else if (string.Equals(type, "economics", StringComparison.OrdinalIgnoreCase))
                    type = Lang("Currency.Coins", player.UserIDString);
                else if (string.Equals(type, "serverrewards", StringComparison.OrdinalIgnoreCase))
                    type = Lang("Currency.Rewards", player.UserIDString);
                return Lang("TakeCurrency", player.UserIDString, type);
            }

            success = TryGive(player, _config.ShopCategories[shopKey], item, amount, purchase);
            if (success != null)
            {
                return success;
            }

            /*if (success is bool && (bool)success == false)
            {
                AddCurrency(_config.ShopCategories[shopKey], player, purchase, "economics");
                return Lang("TryGiveFailed Contact Developer", player.UserIDString);
            }*/

            //Puts($"{shop == null} {amount * data.BuyPrice}");

            Interface.Call("OnGUIShopBuy", player.UserIDString, data.GetBuyPrice(player.UserIDString), amount, data.Shortname);

            if (data.BuyCooldown > 0)
            {
                Dictionary<string, double> itemCooldowns;

                if (!_buyCooldownData.TryGetValue(player.userID, out itemCooldowns))
                    _buyCooldownData[player.userID] = itemCooldowns = new Dictionary<string, double>();
                
                itemCooldowns[item] = CurrentTime() + data.BuyCooldown /* *amount */;
            }

            if (!string.IsNullOrEmpty(data.Shortname))
            {
                ulong count;

                _boughtData.TryGetValue(data.Shortname, out count);

                _boughtData[data.Shortname] = count + (ulong) amount;
            }
            return null;
        }

        private string CanBuy(BasePlayer player, ShopCategory shopCategory, string item, int amount, bool isAll)
        {
            if (ServerRewards == null && (_config.ServerRewards && string.IsNullOrEmpty(shopCategory?.Currency) || shopCategory?.Currency.Contains("serverrewards") == true))
            {
                return Lang("ServerRewards", player.UserIDString);
            }

            if (Economics == null && (_config.Economics && string.IsNullOrEmpty(shopCategory?.Currency) || shopCategory?.Currency.Contains("economics") == true))
            {
                return Lang("Economics", player.UserIDString);
            }

            if (!_config.ShopItems.ContainsKey(item))
            {
                return Lang("ItemNotValidbuy", player.UserIDString);
            }

            var data = _config.ShopItems[item];
            // Kitty V1: reject invalid quantities before currency or inventory changes.
            if (amount <= 0) return Lang("NotNothingShopFail", player.UserIDString);
            if (!string.IsNullOrEmpty(data.ItemProvider) && !ProviderBuyReady(data))
                return Lang("ItemProviderUnavailable", player.UserIDString);
            if (data.GetBuyPrice(player.UserIDString) < 0)
            {
                return Lang("BuyPriceFail", player.UserIDString);
            }

            if (!data.Command.IsNullOrEmpty() && amount > 1)
            {
                return Lang("BuyCmd", player.UserIDString);
            }

            if ((_config.CustomCurrency && string.IsNullOrEmpty(shopCategory.Currency) && ItemManager.FindItemDefinition(_config.CustomCurrencyID) == null || shopCategory.Currency.Equals("custom")) && ItemManager.FindItemDefinition(shopCategory.CustomCurrencyIDs) == null)
            {
                return Lang("CustomInvalidID", player.UserIDString, shopCategory.DisplayName);
                //$"\n CustomCurrencyIDs was null or not a correct rust item ID for {shopKey} shop, config requires updating"
            }

            double buyprice = data.GetBuyPrice(player.UserIDString);

            //Puts($"buyprice {buyprice}, getcurrency {GetCurrency(shopCategory, player)}, less than {GetCurrency(shopCategory, player) < buyprice * amount}");

            if (_isEconomicsDebt)
            {
                if (shopCategory.Currency.Equals("economics") || string.IsNullOrEmpty(shopCategory.Currency) && _config.Economics)
                {
                    double balance = Economics.Call<double>("Balance", player.UserIDString);
                    int max = _balanceLimits.Key;
                    
                    if (balance.Equals(max))
                    {
                        return Lang("EconomicsMaxDebt", player.UserIDString);
                    }

                    if (!isAll)
                    {
                        if (balance - (buyprice * amount) > -max)
                        {
                            return Lang("EconomicsExceedsDebt", player.UserIDString, max);
                        }
                    }
                }
            }

            if (GetCurrency(shopCategory, player) < buyprice * amount) // Fixed Custom Currency Issues in regards to message responses
            {
                if (shopCategory?.Currency.Contains("custom") == true)
                {
                    ItemDefinition currency = ItemManager.FindItemDefinition(shopCategory.CustomCurrencyIDs);
                    if (currency == null)
                    {
                        return Lang("CustomCurrencyFail", player.UserIDString, shopCategory.DisplayName, shopCategory.CustomCurrencyIDs);
                    }
                    
                    if (GetCurrency(shopCategory, player) == 0)
                        return Lang("NotEnoughMoneyCustom", player.UserIDString, buyprice * amount, amount, GetItemDisplayName(data, player.UserIDString));
                }
                else if (_config.CustomCurrency)
                {
                    return Lang("NotEnoughMoneyCustom", player.UserIDString, buyprice * amount, amount, GetItemDisplayName(data, player.UserIDString));
                }

                if (_isEconomicsDebt)
                {
                    if (shopCategory.Currency.Equals("economics") || string.IsNullOrEmpty(shopCategory.Currency) && _config.Economics)
                    {
                        double balance = Economics.Call<double>("Balance", player.UserIDString);
                        int max = _balanceLimits.Key;
                    
                        if (balance.Equals(max))
                        {
                            return Lang("EconomicsMaxDebt", player.UserIDString);
                        }

                        if (!isAll)
                        {
                            if (balance - (buyprice * amount) > -max)
                            {
                                return Lang("EconomicsExceedsDebt", player.UserIDString, max);
                            }
                        }
                    }
                }
                else
                    return Lang("NotEnoughMoney", player.UserIDString, buyprice * amount, amount, GetItemDisplayName(data, player.UserIDString));
            }

            if (data.BuyCooldown > 0)
            {
                Dictionary<string, double> itemCooldowns;
                double itemCooldown;

                if (_buyCooldownData.TryGetValue(player.userID, out itemCooldowns) && itemCooldowns.TryGetValue(item, out itemCooldown) && itemCooldown > CurrentTime())
                {
                    return Lang("Cooldown", player.UserIDString, FormatTime((long) (itemCooldown - CurrentTime())));
                }
            }

            ItemLimit itemLimit = GetPlayerLimit(player);
            // Kitty V1: a cooldown remains active after the counter resets at its cap.
            double buyLimitRemaining;
            if (data.BuyLimitResetCoolDown > 0 && HasBuyLimitCoolDown(player.userID, item, out buyLimitRemaining))
                return Lang("UI.BuyReset", player.UserIDString, FormatTime((long)(buyLimitRemaining - CurrentTime())));
            if (data.BuyLimit > 0 && itemLimit.BLimit[data.Shortname] > data.BuyLimit - amount)
            {
               // Puts($"{data.DisplayName}, {player.displayName}, {itemLimit.CheckBuyLimit(data.Shortname, amount)}");
               if (data.BuyLimitResetCoolDown > 0)
               {
                   Dictionary<string, double> itemCooldowns;
                   double itemCooldown;
                   if (_buyLimitResetCoolDownData.TryGetValue(player.userID, out itemCooldowns) && itemCooldowns.TryGetValue(item, out itemCooldown) && itemCooldown > CurrentTime())
                   {
                       return Lang("BuyLimitReached", player.UserIDString, data.BuyLimit, GetItemDisplayName(data, player.UserIDString))
                           + "\n" + Lang("UI.BuyReset", player.UserIDString, FormatTime((long)(itemCooldown - CurrentTime())));
                   }
               }
               else
                   return Lang("BuyLimitReached", player.UserIDString, data.BuyLimit, GetItemDisplayName(data, player.UserIDString));
            }

            return null;
        }

        private int GetAmountBuy(BasePlayer player, ShopCategory shopCategory, string item)
        {
            ShopItem data = _config.ShopItems[item];
            ItemDefinition definition = ItemManager.FindItemDefinition(data.Shortname);
            if (definition == null) return 0;
            int count = CalculateBuyQuantity(GetCurrency(shopCategory, player), data.GetBuyPrice(player.UserIDString),
                FreeSlots(player), definition.stackable);
            if (data.BuyLimit > 0)
            {
                int used;
                GetPlayerLimit(player).BLimit.TryGetValue(data.Shortname, out used);
                count = Math.Min(count, Math.Max(0, data.BuyLimit - used));
            }
            return count;
        }

        private static int CalculateBuyQuantity(double balance, double unitPrice, int freeSlots, int stackSize)
        {
            if (double.IsNaN(balance) || double.IsInfinity(balance) || balance <= 0
                || double.IsNaN(unitPrice) || double.IsInfinity(unitPrice) || unitPrice <= 0
                || freeSlots <= 0 || stackSize <= 0) return 0;
            double affordable = Math.Min(int.MaxValue, Math.Floor(balance / unitPrice + 0.000000001d));
            long capacity = (long)freeSlots * stackSize;
            return (int)Math.Min(affordable, Math.Min(int.MaxValue, capacity));
        }

        private string TryGive(BasePlayer player, ShopCategory shopCategory, string item, int amount, double purchase)
        {
            ShopItem data = _config.ShopItems[item];
            //var slots = FreeSlots(player);
            //Puts($"{data.RunCommandAndCustomShopItem == false} / { (!(data.Command?.Any() ?? false))}");

            bool passed = false;

            if (data.RunCommandAndCustomShopItem && !data.Command.IsNullOrEmpty())
            {
                /*if (slots == 0)
                {
                    return Lang("InventoryFull", player.UserIDString);
                }*/

                List<Embed> embeds = new List<Embed>();

                Vector3 pos = GetLookPoint(player);

                Embed embed = BuildMessage(player);

                embed.AddTitle("Command & Item Bought 1 of 2");

                foreach (var command in data.Command)
                {
                    var c = command
                            .Replace("$player.id", player.UserIDString)
                            .Replace("$player.name", player.displayName)
                            .Replace("$player.x", pos.x.ToString())
                            .Replace("$player.y", pos.y.ToString())
                            .Replace("$player.z", pos.z.ToString());
                        
                        if (c.StartsWith("shop.show close", StringComparison.OrdinalIgnoreCase))
                            NextTick(() => ConsoleSystem.Run(ConsoleSystem.Option.Server, c));
                        else
                            ConsoleSystem.Run(ConsoleSystem.Option.Server, c);
                }

                var d = string.Join("\n", data.Command);
                embed.AddField("Command Name", d);
                embed.AddField("Cost", $"{amount * data.GetBuyPrice(player.UserIDString)}", true)
                    .AddField("Remaining Balance", $"{GetCurrency(shopCategory, player) - amount * data.GetBuyPrice(player.UserIDString)}", true);
                embeds.Add(embed);

                Embed embed2 = BuildMessage(player);

                if (!string.IsNullOrEmpty(data.Shortname))
                {
                    //bool space = player.inventory.containerMain.capacity + player.inventory.containerBelt.capacity - player.inventory.containerMain.itemList.Count + player.inventory.containerBelt.itemList.Count < 1 && targetItem.stackable <= Amount;
                    if (player.inventory.containerMain.IsFull() && player.inventory.containerBelt.IsFull())
                    {
                        //Puts($"called here");
                        return Lang("InventoryFull", player.UserIDString);
                    }

                    string success = GiveItem(player, data, amount, shopCategory);

                    if (success != null)
                    {
                        return success;
                    }
                }

                embed2.AddTitle("Item Given 2 of 2").AddField("Item Name", data.Shortname).AddField("amount", $"{amount}", true);
                    //.AddField("Cost", $"{amount * data.BuyPrice}", true)
                    //.AddField("Balance", $"{GetCurrency(shopCategory, player) - amount * data.BuyPrice}", true);

                    embeds.Add(embed2);
                    SendToDiscord(embeds);

                    passed = true;
            }

            if (!data.RunCommandAndCustomShopItem && !data.Command.IsNullOrEmpty()) //updated/patched sorta 5/13/2021
            {
                /*if (slots == 0)
                {
                    return Lang("InventoryFull", player.UserIDString);
                }*/

                Vector3 pos = GetLookPoint(player);

                Embed embed = BuildMessage(player);

                embed.AddTitle("Command Bought");
                
                foreach (var command in data.Command)
                {
                    //embed.AddTitle("Command Bought");
                    var c = command
                        .Replace("$player.id", player.UserIDString)
                        .Replace("$player.name", player.displayName)
                        .Replace("$player.x", pos.x.ToString())
                        .Replace("$player.y", pos.y.ToString())
                        .Replace("$player.z", pos.z.ToString());

                    if (c.StartsWith("shop.show close", StringComparison.OrdinalIgnoreCase))
                        NextTick(() => ConsoleSystem.Run(ConsoleSystem.Option.Server, c));
                    else
                        ConsoleSystem.Run(ConsoleSystem.Option.Server, c);
                }

                var d = string.Join("\n", data.Command);
                embed.AddField("Command Name", d);
                embed.AddField("Cost", $"{amount * data.GetBuyPrice(player.UserIDString)}", true)
                    .AddField("Remaining Balance", $"{GetCurrency(shopCategory, player) - amount * data.GetBuyPrice(player.UserIDString)}", true);
                SendToDiscord(new List<Embed>{embed});

                passed = true;
            }

            if (!string.IsNullOrEmpty(data.KitName))
            {
                object isKit = Kits?.Call<bool>("isKit", data.KitName);

                Embed embed = BuildMessage(player);

                if (!(isKit is bool) || !(bool) isKit)
                {

                    embed.AddTitle("Kit Purchase Failed").AddField("Kit Name", data.KitName)
                        .AddDescription($"WARNING: This is not a valid kit name assigned to this shop item: {data.Shortname}");
                    SendToDiscord(new List<Embed> {embed});
                    return Lang("NotKit", player.UserIDString, GetItemDisplayName(data, player.UserIDString));
                }

                object successkit = Kits.Call<object>("GiveKit", player, data.KitName);

                if (!(successkit is bool && (bool) successkit || successkit == null))
                {
                    embed.AddTitle("Kit Purchase Failed").AddField("Kit Name", data.KitName)
                        .AddDescription($"WARNING: There was an error while giving this player this kit {data.Shortname}");
                    SendToDiscord(new List<Embed> {embed});
                    return Lang("RedeemKitFail", player.UserIDString);
                }

                embed.AddTitle("Kit Bought").AddField("Kit Name", data.KitName)
                    .AddField("Cost", $"{amount * data.GetBuyPrice(player.UserIDString)}", true)
                    .AddField("Balance", $"{GetCurrency(shopCategory, player) - amount * data.GetBuyPrice(player.UserIDString)}", true);
                SendToDiscord(new List<Embed> {embed});

                passed = true;
            }

            if (!string.IsNullOrEmpty(data.Shortname) && data.Command.IsNullOrEmpty())
            {
                Embed embed = BuildMessage(player);
                /*if (slots == 0)
                {
                    return Lang("InventoryFull", player.UserIDString);
                }*/
                
                string success = GiveItem(player, data, amount, shopCategory);

                if (success != null)
                {
                    return success;
                }

                embed.AddTitle("Item Bought").AddField("Item Name", data.Shortname).AddField("amount", $"{amount}", true)
                    .AddField("Cost", $"{amount * data.GetBuyPrice(player.UserIDString)}", true)
                    .AddField("Balance", $"{GetCurrency(shopCategory, player) - amount * data.GetBuyPrice(player.UserIDString)}", true);
                SendToDiscord(new List<Embed> {embed});

                passed = true;
            }

            if (!passed)
            {
                AddCurrency(_config.ShopCategories[shopCategory.DisplayName], player, purchase, "economics");
                return Lang("TryGiveFailed Contact Developer", player.UserIDString);
            }

            return null;
        }

        private string GiveItem(BasePlayer player, ShopItem data, int amount, ShopCategory shopCategory)
        {
            if (amount <= 0)
            {
                return Lang("NotNothingShopFail", player.UserIDString);
            }

            if (data.Shortname == "supply.signal" && ((data.SkinId >= 78802410101UL && data.SkinId <= 78802410104UL) ||
                (data.SkinId >= 78802410201UL && data.SkinId <= 78802410204UL)))
            {
                bool tankSignal = data.SkinId >= 78802410201UL;
                Plugin signalPlugin = tankSignal ? TankChallenge : HeliChallenge;
                string[] tiers = { "easy", "medium", "hard", "elite" };
                string tier = tiers[(int)(data.SkinId - (tankSignal ? 78802410201UL : 78802410101UL))];
                var created = new List<Item>();
                for (int i = 0; i < amount; i++)
                {
                    Item signal = null;
                    try { signal = signalPlugin?.Call("CreateSignal", tier) as Item; }
                    catch (Exception ex) { PrintError("Challenge signal creation failed: " + ex); }
                    if (signal == null || signal.info?.shortname != "supply.signal" || signal.skin != data.SkinId || signal.amount != 1)
                    {
                        signal?.Remove();
                        foreach (var unused in created) unused.Remove();
                        AddCurrency(shopCategory, player, data.GetBuyPrice(player.UserIDString) * amount, "economics");
                        return Lang("SignalFailed", player.UserIDString);
                    }
                    created.Add(signal);
                }
                int moved = 0;
                int bannerItemId = 0;
                string bannerName = string.Empty;
                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                foreach (var signal in created)
                {
                    if (bannerItemId == 0 && signal.info != null)
                    {
                        bannerItemId = signal.info.itemid;
                        bannerName = signal.name ?? string.Empty;
                    }
                    if (!signal.MoveToContainer(player.inventory.containerMain) &&
                        !signal.MoveToContainer(player.inventory.containerBelt) &&
                        (wearBackpack == null || !signal.MoveToContainer(wearBackpack))) break;
                    moved++;
                }
                if (moved > 0 && bannerItemId != 0 && player.IsConnected)
                {
                    player.Command("note.inv", bannerItemId, moved, BannerName(data, player.UserIDString, bannerName), (int)BaseEntity.GiveItemReason.PickedUp);
                }
                for (int i = moved; i < created.Count; i++) created[i].Remove();
                if (moved < amount)
                {
                    AddCurrency(shopCategory, player, data.GetBuyPrice(player.UserIDString) * (amount - moved), "economics");
                    RecordPartialPurchase(player, data, moved);
                    return Lang("SignalPartial", player.UserIDString);
                }
                return null;
            }

            if (!string.IsNullOrEmpty(data.ItemProvider))
                return GiveProvidedItems(player, data, amount, shopCategory);

            return GiveNativeItems(player, data, amount, shopCategory);
        }

        private string GiveNativeItems(BasePlayer player, ShopItem data, int amount, ShopCategory shopCategory)
        {
            ItemDefinition definition = ItemManager.FindItemDefinition(data.Shortname);
            if (definition == null)
            {
                AddCurrency(shopCategory, player, data.GetBuyPrice(player.UserIDString) * amount, "economics");
                return Lang("ItemNoExist", player.UserIDString);
            }

            var stack = GetStacks(definition, amount);
            var stacks = stack.Count;

            if (!data.MakeBlueprint && data.Condition != 0 && definition.condition.enabled && data.Condition < definition.condition.max)
            {
                //Puts("true");
                stacks = amount;
            }

            var slots = FreeSlots(player, definition.GetComponent<ItemModBackpack>() == null);
            if (slots < stacks)
            {
                AddCurrency(shopCategory, player, data.GetBuyPrice(player.UserIDString) * amount, "economics");
                return Lang("InventorySlots", player.UserIDString, stacks);
            }

            string name = string.Empty;
            if (data.CraftAsDisplayName)
            {
                name = data.DisplayName;
            }

            var results = Enumerable.Repeat(definition.stackable, amount / definition.stackable)
                .Concat(Enumerable.Repeat(amount % definition.stackable, 1))
                .Where(x => x > 0);

            int undelivered = 0;
            int deliveredSoFar = 0;
            int bannerItemId = 0;
            string bannerName = string.Empty;
            foreach (var value in results)
            {
                var item = CreateByName(data.MakeBlueprint ? "blueprintbase" : data.Shortname, value, name, data.Condition, data.SkinId);
                if (item == null)
                {
                    AddCurrency(shopCategory, player, data.GetBuyPrice(player.UserIDString) * value, "economics");
                    undelivered += value;
                    continue;
                }
                if (data.GeneTypes.Count == 6 && item.GetHeldEntity() is Planner)
                {
                    for (int slot = 0; slot < 6; slot++)
                    {
                        Genes.Genes[slot].Set(CharToGeneType(data.GeneTypes[slot]), true);
                    }
                    EncodeGenesToItem(Genes, item);
                }

                item.MarkDirty();

                if (data.MakeBlueprint)
                {
                    if (ItemManager.FindBlueprint(definition) == null)
                    {
                        item.Remove();
                        int remainingToRefund = amount - undelivered - deliveredSoFar;
                        if (remainingToRefund > 0)
                        {
                            AddCurrency(shopCategory, player, data.GetBuyPrice(player.UserIDString) * remainingToRefund, "economics");
                        }
                        if (deliveredSoFar > 0)
                        {
                            RecordPartialPurchase(player, data, deliveredSoFar);
                        }
                        return Lang("ItemIsNotBlueprintable", player.UserIDString, GetItemDisplayName(data, player.UserIDString));
                    }

                    if (item.instanceData == null)
                    {
                        item.instanceData = new ProtoBuf.Item.InstanceData();
                    }

                    item.instanceData.ShouldPool = false;
                    item.instanceData.blueprintAmount = 1;
                    item.instanceData.blueprintTarget = definition.itemid;
                    item.MarkDirty();
                }

                if (bannerItemId == 0 && item.info != null)
                {
                    bannerItemId = item.info.itemid;
                    bannerName = item.name ?? string.Empty;
                }

                if (!GiveItem(player, item))
                {
                    item.Remove();
                    // Remove() handles scheduled item cleanup on this Rust build.
                    AddCurrency(shopCategory, player, (data.GetBuyPrice(player.UserIDString) * value), "economics");
                    undelivered += value;
                }
                else
                {
                    deliveredSoFar += value;
                }
            }

            int deliveredTotal = amount - undelivered;
            if (deliveredTotal > 0 && bannerItemId != 0 && player.IsConnected)
            {
                player.Command("note.inv", bannerItemId, deliveredTotal,
                    BannerName(data, player.UserIDString, bannerName), (int)BaseEntity.GiveItemReason.PickedUp);
            }

            if (undelivered > 0) RecordPartialPurchase(player, data, deliveredTotal);
            return undelivered == 0 ? null : Lang("ItemProviderDeliveryFailed", player.UserIDString, undelivered);
        }

        // A partial delivery returns an error to the UI, which skips its normal successful-buy accounting.
        // Record only delivered units here so refunding the rest cannot bypass the configured quota/cooldown.
        private void RecordPartialPurchase(BasePlayer player, ShopItem data, int delivered)
        {
            if (delivered <= 0) return;
            var entry = _config.ShopItems.FirstOrDefault(x => ReferenceEquals(x.Value, data));
            if (entry.Key == null) return;
            if (data.BuyLimit > 0)
            {
                var limit = GetPlayerLimit(player);
                limit.CheckBuyLimit(data.Shortname, data.BuyLimit);
                limit.IncrementBuy(data.Shortname, delivered, data.SwapLimitToQuantityBuyLimit);
                if (data.BuyLimitResetCoolDown > 0 && limit.BLimit[data.Shortname] >= data.BuyLimit)
                {
                    Dictionary<string, double> resetTimes;
                    if (!_buyLimitResetCoolDownData.TryGetValue(player.userID, out resetTimes))
                        _buyLimitResetCoolDownData[player.userID] = resetTimes = new Dictionary<string, double>();
                    resetTimes[entry.Key] = CurrentTime() + data.BuyLimitResetCoolDown;
                    limit.BLimit[data.Shortname] = 0;
                }
            }
            if (data.BuyCooldown > 0)
            {
                Dictionary<string, double> cooldowns;
                if (!_buyCooldownData.TryGetValue(player.userID, out cooldowns))
                    _buyCooldownData[player.userID] = cooldowns = new Dictionary<string, double>();
                cooldowns[entry.Key] = CurrentTime() + data.BuyCooldown;
            }
            ulong count;
            _boughtData.TryGetValue(data.Shortname, out count);
            _boughtData[data.Shortname] = count + (ulong)delivered;
            Interface.Call("OnGUIShopBuy", player.UserIDString, data.GetBuyPrice(player.UserIDString), delivered, data.Shortname);
        }

        #region Creation_Checks

        public GrowableGenes Genes = new GrowableGenes();
        
        GrowableGenetics.GeneType CharToGeneType(char h)
        {
            switch (h)
            {
                case 'g': return GrowableGenetics.GeneType.GrowthSpeed;
                case 'y': return GrowableGenetics.GeneType.Yield;
                case 'h': return GrowableGenetics.GeneType.Hardiness;
                case 'x': return GrowableGenetics.GeneType.Empty;
                case 'w': return GrowableGenetics.GeneType.WaterRequirement;
                default: return GrowableGenetics.GeneType.Empty;
            }
        }

        public void EncodeGenesToItem(GrowableGenes sourceGrowable, Item targetItem)
        {
            GrowableGeneEncoding.EncodeGenesToItem(GrowableGeneEncoding.EncodeGenesToInt(sourceGrowable), targetItem);
        }

        private static Item CreateByName(string strName, int iAmount, string name, float con, ulong skin = 0)
        {
            ItemDefinition itemDefinition = ItemManager.itemList.Find(x => x.shortname == strName);
            return itemDefinition == null ? (Item) null : CreateByItemID(itemDefinition.itemid, iAmount, name, con, skin);
        }

        private static Item CreateByItemID(int itemID, int iAmount, string name, float con, ulong skin = 0)
        {
            ItemDefinition itemDefinition = ItemManager.FindItemDefinition(itemID);
            return itemDefinition == null ? (Item) null : Create(itemDefinition, iAmount, name, con, skin);
        }

        private static Item Create(ItemDefinition template, int iAmount, string name, float con, ulong skin = 0)
        {
            TrySkinChangeItem(ref template, ref skin);
            if (template == null)
            {
                Debug.LogWarning( "Creating invalid/missing item!");
                return null;
            }
            Item obj = new Item();
            obj.isServer = true;
            if (iAmount <= 0)
            {
                Debug.LogError( "Creating item with less than 1 amount! (" + template.displayName.english + ")");
                return null;
            }
            obj.info = template;
            obj.amount = iAmount;
            obj.skin = skin;
            if (!name.IsNullOrEmpty())
            {
                obj.name = name;
            }
            obj.uid = new ItemId(Network.Net.sv.TakeUID());
            if (obj.hasCondition)
            {
                obj.maxCondition = obj.info.condition.max;
                obj.condition = con > 0 ? Mathf.Min(con, obj.maxCondition) : obj.maxCondition;
            }
            obj.OnItemCreated();
            return obj;
        }

        private static void TrySkinChangeItem(ref ItemDefinition template, ref ulong skinId)
        {
            if (skinId == 0UL) return;
            ItemSkinDirectory.Skin inventoryDefinitionId = ItemSkinDirectory.FindByInventoryDefinitionId((int) skinId);
            if (inventoryDefinitionId.id == 0) return;
            ItemSkin invItem = inventoryDefinitionId.invItem as ItemSkin;
            if (invItem == null || invItem.Redirect == null) return;
            template = invItem.Redirect;
            skinId = 0UL;
        }

        #endregion

        #region Give_Checks

        private static bool GiveItem(BasePlayer player, Item item, ItemContainer container = null)
        {
            if (item == null)
                return false;
            int position = -1;
            GetIdealPickupContainer(player, item, ref container, ref position);
            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
            return container != null && item.MoveToContainer(container, position) ||
                   item.MoveToContainer(player.inventory.containerMain) ||
                   item.MoveToContainer(player.inventory.containerBelt) ||
                   (wearBackpack != null && item.MoveToContainer(wearBackpack));
        }

        protected static void GetIdealPickupContainer(BasePlayer player, Item item, ref ItemContainer container, ref int position)
        {
            if (item.info.stackable > 1)
            {
                if (player.inventory.containerBelt != null && player.inventory.containerBelt.FindItemByItemID(item.info.itemid) != null)
                {
                    container = player.inventory.containerBelt;
                    return;
                }
                if (player.inventory.containerMain != null && player.inventory.containerMain.FindItemByItemID(item.info.itemid) != null)
                {
                    container = player.inventory.containerMain;
                    return;
                }
            }
            if (!item.info.isUsable || item.info.HasFlag(ItemDefinition.Flag.NotStraightToBelt)) return;
            container = player.inventory.containerBelt;
        }
        
        private int FreeSlots(BasePlayer player, bool includeWearableBackpack = true)
        {
            var slots = player.inventory.containerMain.capacity + player.inventory.containerBelt.capacity;
            var taken = player.inventory.containerMain.itemList.Count + player.inventory.containerBelt.itemList.Count;
            if (includeWearableBackpack)
            {
                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                if (wearBackpack != null)
                {
                    slots += wearBackpack.capacity;
                    taken += wearBackpack.itemList.Count;
                }
            }
            return slots - taken;
        }

        private List<int> GetStacks(ItemDefinition items, int amount)
        {
            var list = new List<int>();
            var maxStack = items.stackable;

            while (amount > maxStack)
            {
                amount -= maxStack;
                list.Add(maxStack);
            }

            list.Add(amount);

            return list;
        }

        #endregion

        #endregion

        private bool ProviderBuyReady(ShopItem product)
        {
            try
            {
                var provider = plugins.Find(product.ItemProvider);
                if (provider?.IsLoaded != true) return false;
                object result = provider.Call("CanShopBuy", product.Shortname, product.SkinId);
                return result == null || result is bool valid && valid;
            }
            catch (Exception ex) { PrintError("Shop provider readiness check failed: " + ex); return false; }
        }
        private double? ProviderConditionFactor(Item actual, ShopItem product)
        {
            if (!product.UseProviderConditionFactor) return null;
            try
            {
                var provider = plugins.Find(product.ItemProvider);
                object result = provider?.IsLoaded == true ? provider.Call("GetShopConditionFactor", actual, product.Shortname, product.SkinId) : null;
                if (result is double factor && !double.IsNaN(factor) && !double.IsInfinity(factor) && factor > 0 && factor <= 1) return factor;
            }
            catch (Exception ex) { PrintError("Shop provider value check failed: " + ex); }
            return null;
        }
        private bool ProviderMatches(Item actual, ShopItem product)
        {
            if (actual == null || actual.info?.shortname != product.Shortname || actual.skin != product.SkinId
                || actual.blueprintTarget != 0 || actual.instanceData != null || string.IsNullOrEmpty(product.ItemProvider)) return false;
            try
            {
                var provider = plugins.Find(product.ItemProvider);
                return provider?.IsLoaded == true && provider.Call("IsShopItem", actual, product.Shortname, product.SkinId) is bool valid && valid;
            }
            catch (Exception ex) { PrintError("Shop item identity check failed: " + ex); return false; }
        }

        // Create first, validate every identity, then deliver; refund all unfulfilled units at the purchase price.
        private string GiveProvidedItems(BasePlayer player, ShopItem data, int amount, ShopCategory category)
        {
            var created = new List<Item>();
            var provider = plugins.Find(data.ItemProvider);
            bool valid = provider?.IsLoaded == true;
            for (int i = 0; valid && i < amount; i++)
            {
                Item item = null;
                try { item = provider.Call("CreateShopItem", data.Shortname, data.SkinId) as Item; }
                catch (Exception ex) { PrintError("Shop item creation failed: " + ex); }
                valid = item != null && item.amount == 1 && ProviderMatches(item, data);
                if (valid) created.Add(item); else item?.Remove();
            }
            int delivered = 0;
            int bannerItemId = 0;
            string bannerName = string.Empty;
            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
            if (valid)
            {
                foreach (var item in created)
                {
                    if (bannerItemId == 0 && item.info != null)
                    {
                        bannerItemId = item.info.itemid;
                        bannerName = item.name ?? string.Empty;
                    }
                    if (!item.MoveToContainer(player.inventory.containerMain) &&
                        !item.MoveToContainer(player.inventory.containerBelt) &&
                        (wearBackpack == null || !item.MoveToContainer(wearBackpack))) break;
                    delivered++;
                }
            }
            if (delivered > 0 && bannerItemId != 0 && player.IsConnected)
            {
                player.Command("note.inv", bannerItemId, delivered, BannerName(data, player.UserIDString, bannerName), (int)BaseEntity.GiveItemReason.PickedUp);
            }
            for (int i = delivered; i < created.Count; i++) created[i].Remove();
            if (delivered == amount) return null;
            AddCurrency(category, player, data.GetBuyPrice(player.UserIDString) * (amount - delivered), "economics");
            RecordPartialPurchase(player, data, delivered);
            return Lang("ItemProviderDeliveryFailed", player.UserIDString, amount - delivered);
        }

        // Only explicitly configured ordinary products accept cosmetic skins; nonzero product skins always stay exact.
        private static bool RecyclingSkinMatches(Item actual, ulong productSkin, bool allowCosmeticSkins = false)
        {
            return productSkin == actual.skin || productSkin == 0 && allowCosmeticSkins;
        }

        // Allow only explicitly configured native metadata profiles; tea/plugin data stays blocked.
        private static bool RecyclingMetadataMatches(Item actual, ShopItem product)
        {
            if (product.AllowNativeFrequencyMetadata)
            {
                if (!product.RequireExactIdentity || product.AllowNativeFoodMetadata
                    || !string.IsNullOrEmpty(product.ItemProvider)
                    || actual.info.GetComponent<ItemModSetFrequency>() == null) return false;
                var frequency = actual.instanceData as ProtoBuf.Item.InstanceData;
                // The native command parses any Int32 frequency; all other serialized fields must be empty.
                return frequency != null && frequency.blueprintTarget == 0 && frequency.blueprintAmount == 0
                    && frequency.subEntity.Value == 0 && frequency.dataFloat == 0 && frequency.refrigeratedSeconds == 0;
            }
            if (!product.AllowNativeFoodMetadata) return actual.instanceData == null;
            if (!product.RequireExactIdentity || !string.IsNullOrEmpty(product.ItemProvider)) return false;
            var expiry = actual.info.GetComponent<ItemModFoodSpoiling>();
            var data = actual.instanceData as ProtoBuf.Item.InstanceData;
            if (expiry == null || data == null || data.dataInt != 0 || data.blueprintTarget != 0
                || data.blueprintAmount != 0 || data.subEntity.Value != 0) return false;
            double maximum = expiry.TotalSpoilTimeHours * 3600d;
            return !double.IsNaN(maximum) && !double.IsInfinity(maximum) && maximum > 0
                && !float.IsNaN(data.dataFloat) && !float.IsInfinity(data.dataFloat)
                && data.dataFloat > 0 && data.dataFloat <= maximum + 0.01d
                && !float.IsNaN(data.refrigeratedSeconds) && !float.IsInfinity(data.refrigeratedSeconds)
                && data.refrigeratedSeconds >= 0;
        }

        // Exact products must never fall back to the upstream sale path if the safe list is misconfigured.
        private bool RequiresSafeRecycling(string key)
        {
            return _config.SafeRecyclingItems.Contains(key)
                || _config.ShopItems.TryGetValue(key, out var product) && product.RequireExactIdentity;
        }

        // Local recycling adapter: authorization and live price are shared with /shop.
        private Dictionary<string, object> GetRecyclingOffer(BasePlayer player, Item actual, string requestedKey = null, string requestedCategory = null)
        {
            if (player == null || actual == null || actual.info == null || !_wipeReady || !_config.Economics || Economics == null
                || !permission.UserHasPermission(player.UserIDString, Use)
                || actual.blueprintTarget != 0) return null;
            foreach (string key in _config.SafeRecyclingItems)
            {
                if (requestedKey != null && key != requestedKey) continue;
                ShopItem product;
                if (!_config.ShopItems.TryGetValue(key, out product) || !product.EnableSell
                    || product.Shortname != actual.info.shortname && !(product.SkinId == 0 && product.AllowCosmeticSkins
                        && actual.info.isRedirectOf?.shortname == product.Shortname)
                    || product.RequireExactIdentity && (actual.info.itemid != product.ItemId
                        || actual.info.shortname != product.Shortname || actual.skin != product.SkinId)
                    || !RecyclingMetadataMatches(actual, product)
                    || !RecyclingSkinMatches(actual, product.SkinId, product.AllowCosmeticSkins)
                    || product.MakeBlueprint || !string.IsNullOrEmpty(product.KitName)
                    || !product.Command.IsNullOrEmpty() || product.SellLimit > 0 || product.SellCooldown > 0
                    || product.SellLimitResetCoolDown > 0 || actual.hasCondition && !product.AllowSellOfUsedItems && actual.condition < actual.info.condition.max) continue;
                bool dedicatedCard = product.Shortname == "keycard_red" && product.SkinId != 0 && product.CraftAsDisplayName
                    && actual.name == product.DisplayName && OilRigWaves?.Call("IdentifyCard", actual) is string;
                bool providedItem = ProviderMatches(actual, product);
                if (!string.IsNullOrEmpty(product.ItemProvider) && !providedItem) continue;
                if (!dedicatedCard && !providedItem && (!string.IsNullOrEmpty(actual.name) || !string.IsNullOrEmpty(actual.text) || product.CraftAsDisplayName)) continue;
                double? conditionFactor = ProviderConditionFactor(actual, product);
                if (product.UseProviderConditionFactor && (!providedItem || conditionFactor == null)) continue;
                foreach (var category in _config.ShopCategories)
                {
                    if (requestedCategory != null && category.Key != requestedCategory) continue;
                    if (!category.Value.EnabledCategory || !string.IsNullOrEmpty(category.Value.Currency)
                        || IsShop(player, category.Key) != null || CheckAction(player, category.Key, key, "Sell") != null) continue;
                    double price = product.GetSellPrice(player.UserIDString);
                    if (double.IsNaN(price) || double.IsInfinity(price) || price <= 0) return null;
                    var offer = new Dictionary<string, object> { ["key"] = key, ["category"] = category.Key,
                        ["shortname"] = product.Shortname, ["price"] = price,
                        ["name"] = GetItemDisplayName(product, player.UserIDString) };
                    if (conditionFactor != null) offer["conditionFactor"] = conditionFactor.Value;
                    return offer;
                }
            }
            return null;
        }

        private List<ItemContainer> GetRecyclingContainers(BasePlayer player)
        {
            var result = new List<ItemContainer>();
            var type = _config.AllowedSellContainers;
            if (type == InventoryTypes.ContainerMain || type == InventoryTypes.ContainerAll) result.Add(player.inventory.containerMain);
            if (type == InventoryTypes.ContainerBelt || type == InventoryTypes.ContainerAll) result.Add(player.inventory.containerBelt);
            if (type == InventoryTypes.ContainerWear || type == InventoryTypes.ContainerAll) result.Add(player.inventory.containerWear);
            return result.Where(x => x != null).ToList();
        }

        private string CheckRecyclingAccess(BasePlayer player)
        {
            if (player == null || !_wipeReady || !_config.Economics || Economics == null || !permission.UserHasPermission(player.UserIDString, Use)) return Lang("RecyclingShopUnavailable", player?.UserIDString);
            if (_config.BlockMonuments && IsNearMonument(player)) return Lang("BlockedMonuments", player.UserIDString);
            object veto = Interface.Oxide.CallHook("canShop", player);
            return veto == null ? null : veto as string ?? Lang("RecyclingVeto", player.UserIDString);
        }

        private string CheckRecyclingCatalog()
        {
            int count = 0, nativeSales = 0; var errors = new List<string>();
            foreach (var key in _config.SafeRecyclingItems)
            {
                ShopItem row;
                if (!_config.ShopItems.TryGetValue(key, out row)) { errors.Add("Missing " + key); continue; }
                var definition = ItemManager.FindItemDefinition(row.Shortname);
                if (definition == null || definition.itemid != row.ItemId) errors.Add("Definition " + key);
                if (!row.EnableSell || row.SellPrice <= 0 || double.IsNaN(row.SellPrice) || double.IsInfinity(row.SellPrice)) errors.Add("Price " + key);
                if (!_config.ShopCategories.Values.Any(x => x.EnabledCategory && x.Items.Contains(key))) errors.Add("Invisible " + key);
                if (row.SellLimit != 0 || row.SellLimitResetCoolDown != 0) errors.Add("Quota " + key);
                if (string.IsNullOrEmpty(row.ItemProvider) && !row.CraftAsDisplayName)
                {
                    nativeSales++;
                    Item probe = null;
                    try
                    {
                        probe = ItemManager.CreateByName(row.Shortname, 1, row.SkinId);
                        if (probe?.info == null || probe.info.itemid != row.ItemId || probe.info.shortname != row.Shortname
                            || probe.skin != row.SkinId || probe.blueprintTarget != 0 || !string.IsNullOrEmpty(probe.name)
                            || !RecyclingMetadataMatches(probe, row)
                            || probe.hasCondition && (probe.condition <= 0 || probe.info.condition.max <= 0)
                            || probe.contents?.itemList.Count > 0 && !(probe.GetHeldEntity() is BaseProjectile)) errors.Add("Native identity " + key);
                    }
                    catch (Exception) { errors.Add("Native identity exception " + key); }
                    finally { probe?.Remove(); }
                }
                if (!string.IsNullOrEmpty(row.ItemProvider))
                {
                    Item probe = null;
                    try
                    {
                        var provider = plugins.Find(row.ItemProvider);
                        if (provider?.IsLoaded == true) probe = provider.Call("CreateShopItem", row.Shortname, row.SkinId) as Item;
                        if (probe == null || probe.amount != 1 || !ProviderMatches(probe, row)) errors.Add("Item provider " + key);
                        if (row.UseProviderConditionFactor && ProviderConditionFactor(probe, row) != 1d) errors.Add("Item provider value " + key);
                    }
                    catch (Exception) { errors.Add("Item provider exception " + key); }
                    finally { probe?.Remove(); }
                }
                if (row.Shortname == "keycard_red" && row.SkinId != 0)
                {
                    if (row.EnableBuy) errors.Add("Oil card buy enabled " + key);
                    var probe = ItemManager.CreateByName(row.Shortname, 1, row.SkinId);
                    if (probe == null) errors.Add("Oil card create " + key);
                    else
                    {
                        try { if (!(OilRigWaves?.Call("IdentifyCard", probe) is string)) errors.Add("Oil card identity " + key); }
                        finally { probe.Remove(); }
                    }
                }
                count++;
            }
            int providerPurchases = 0;
            foreach (var entry in _config.ShopItems.Where(x => x.Value.EnableBuy && !string.IsNullOrEmpty(x.Value.ItemProvider)
                && !_config.SafeRecyclingItems.Contains(x.Key)))
            {
                providerPurchases++;
                var row = entry.Value;
                if (!ProviderBuyReady(row)) errors.Add("Purchase provider unavailable " + entry.Key);
                Item probe = null;
                try
                {
                    probe = plugins.Find(row.ItemProvider)?.Call("CreateShopItem", row.Shortname, row.SkinId) as Item;
                    if (probe == null || probe.amount != 1 || !ProviderMatches(probe, row)) errors.Add("Purchase provider identity " + entry.Key);
                    if (row.UseProviderConditionFactor && ProviderConditionFactor(probe, row) != 1d) errors.Add("Purchase provider value " + entry.Key);
                }
                catch (Exception) { errors.Add("Purchase provider exception " + entry.Key); }
                finally { probe?.Remove(); }
            }

            var visible = new HashSet<string>(_config.ShopCategories.Values.Where(x => x.EnabledCategory || x.EnableNPC)
                .SelectMany(x => x.Items));
            int storefront = 0, purchases = 0, sales = 0, nativePurchases = 0, signals = 0;
            foreach (string key in visible)
            {
                ShopItem row;
                if (!_config.ShopItems.TryGetValue(key, out row)) { errors.Add("Storefront missing " + key); continue; }
                if (!row.EnableBuy && !row.EnableSell) continue;
                storefront++;
                var definition = ItemManager.FindItemDefinition(row.Shortname);
                if (definition == null || definition.itemid != row.ItemId || definition.stackable <= 0) errors.Add("Storefront definition " + key);
                if (row.EnableBuy)
                {
                    purchases++;
                    if (row.BuyPrice <= 0 || double.IsNaN(row.BuyPrice) || double.IsInfinity(row.BuyPrice)
                        || row.BuyQuantity == null || (row.BuyQuantity.Length == 0 ? _config.steps : row.BuyQuantity).Any(x => x <= 0)) errors.Add("Purchase settings " + key);
                }
                if (row.EnableSell)
                {
                    sales++;
                    if (row.SellPrice <= 0 || double.IsNaN(row.SellPrice) || double.IsInfinity(row.SellPrice)
                        || row.SellQuantity == null || (row.SellQuantity.Length == 0 ? _config.steps : row.SellQuantity).Any(x => x <= 0)) errors.Add("Sale settings " + key);
                }
                if (!row.Command.IsNullOrEmpty() || !string.IsNullOrEmpty(row.KitName))
                {
                    errors.Add("Unverified command/kit " + key);
                    continue;
                }
                if (row.MakeBlueprint)
                {
                    if (definition == null || ItemManager.FindBlueprint(definition) == null || ItemManager.FindItemDefinition("blueprintbase") == null)
                    {
                        errors.Add("Invalid blueprint " + key);
                    }
                    else if (row.EnableSell)
                    {
                        errors.Add("Unverified blueprint sale " + key);
                    }
                    continue;
                }
                if (!string.IsNullOrEmpty(row.ItemProvider))
                {
                    if (row.EnableBuy && !ProviderBuyReady(row)) errors.Add("Storefront provider unavailable " + key);
                    continue;
                }
                bool heliSignal = row.Shortname == "supply.signal" && row.SkinId >= 78802410101UL && row.SkinId <= 78802410104UL;
                bool tankSignal = row.Shortname == "supply.signal" && row.SkinId >= 78802410201UL && row.SkinId <= 78802410204UL;
                if (heliSignal || tankSignal)
                {
                    signals++;
                    Item probe = null;
                    try
                    {
                        string[] tiers = { "easy", "medium", "hard", "elite" };
                        probe = (tankSignal ? TankChallenge : HeliChallenge)?.Call("CreateSignal",
                            tiers[(int)(row.SkinId - (tankSignal ? 78802410201UL : 78802410101UL))]) as Item;
                        if (probe?.info == null || probe.info.itemid != row.ItemId || probe.skin != row.SkinId
                            || probe.amount != 1 || probe.instanceData != null || probe.blueprintTarget != 0) errors.Add("Signal identity " + key);
                        else if (row.EnableSell)
                        {
                            var sample = new ItemContainer(); sample.itemList.Add(probe);
                            if (GetAmount(sample, row.ItemId, row.CraftAsDisplayName ? row.DisplayName : "", row.AllowSellOfUsedItems, row.SkinId) != 1)
                                errors.Add("Signal sale count " + key);
                            probe.skin++;
                            if (GetAmount(sample, row.ItemId, row.CraftAsDisplayName ? row.DisplayName : "", row.AllowSellOfUsedItems, row.SkinId) != 0)
                                errors.Add("Signal tier isolation " + key);
                            probe.skin--; sample.itemList.Clear();
                        }
                    }
                    catch (Exception) { errors.Add("Signal probe exception " + key); }
                    finally { probe?.Remove(); }
                }
                else if (row.EnableBuy)
                {
                    nativePurchases++;
                    Item probe = null;
                    try
                    {
                        probe = CreateByName(row.Shortname, 1, row.CraftAsDisplayName ? row.DisplayName : "", row.Condition, row.SkinId);
                        if (probe?.info == null || probe.info.itemid != row.ItemId || probe.skin != row.SkinId || probe.amount != 1
                            || probe.hasCondition && (probe.condition <= 0 || probe.maxCondition <= 0)) errors.Add("Native purchase identity/condition " + key);
                    }
                    catch (Exception) { errors.Add("Native purchase exception " + key); }
                    finally { probe?.Remove(); }
                }
                if (row.EnableSell && !_config.SafeRecyclingItems.Contains(key) && !heliSignal && !tankSignal)
                    errors.Add("Unverified legacy sale " + key);
            }
            return "shop_ready=" + _wipeReady + " catalog=" + count + " errors=" + errors.Count
                + " provider_purchases=" + providerPurchases + " storefront=" + storefront + " purchases=" + purchases
                + " sales=" + sales + " native_sales=" + nativeSales + " native_purchases=" + nativePurchases
                + " signals=" + signals + " " + string.Join("; ", errors);
        }

        private bool CanRecyclingCredit(BasePlayer player, double amount)
        {
            if (Economics == null || player == null || amount <= 0) return false;
            if (!_isEconomicsLimits) return true;
            return Economics.Call<double>("Balance", player.UserIDString) + amount <= _balanceLimits.Value;
        }

        private void RecordRecyclingSale(BasePlayer player, string shortname, double unitPrice, int amount)
        {
            ulong count;
            _soldData.TryGetValue(shortname, out count);
            _soldData[shortname] = count + (ulong)amount;
            Interface.CallHook("OnGUIShopSell", player.UserIDString, unitPrice, amount, shortname);
        }

        #region Sell

        private string TryShopSell(BasePlayer player, string shopKey, string item, int amount)
        {
            if (RequiresSafeRecycling(item))
            {
                if (ShopRecycling == null || !ShopRecycling.IsLoaded) return Lang("RecyclingUnavailable", player.UserIDString);
                return ShopRecycling.Call<string>("SellSingle", player, shopKey, item, amount);
            }

            string success = IsShop(player, shopKey);
            if (success != null)
            {
                return success;
            }

            success = CheckAction(player, shopKey, item, "Sell");
            if (success != null)
            {
                return success;
            }

            success = CanSell(player, item, amount);
            if (success != null)
            {
                return success;
            }

            // Puts($"tryshopsell amount is {amount}");
            success = TrySell(player, shopKey, item, amount);
            if (success != null)
            {
                return success;
            }

            ShopItem data = _config.ShopItems[item];
            double cooldown = Convert.ToDouble(data.SellCooldown);

            if (cooldown > 0)
            {
                Dictionary<string, double> itemCooldowns;

                if (!_sellCoolDownData.TryGetValue(player.userID, out itemCooldowns))
                {
                    _sellCoolDownData[player.userID] = itemCooldowns = new Dictionary<string, double>();
                }

                itemCooldowns[item] = CurrentTime() + cooldown;
            }

            AddCurrency(_config.ShopCategories[shopKey], player, (data.GetSellPrice(player.UserIDString) * amount), item);

            Interface.Call("OnGUIShopSell", player.UserIDString, data.GetSellPrice(player.UserIDString), amount, data.Shortname);

            if (!string.IsNullOrEmpty(data.Shortname))
            {
                ulong count;

                _soldData.TryGetValue(data.Shortname, out count);

                _soldData[data.Shortname] = count + (ulong)amount;
            }

            return null;
        }

        private string TrySell(BasePlayer player, string shopKey, string item, int amount)
        {
            Embed embed = BuildMessage(player);
            ShopItem data = _config.ShopItems[item];

            if (_isEconomicsLimits)
            {
                if (_config.Economics && string.IsNullOrEmpty(_config.ShopCategories[shopKey]?.Currency) || _config.ShopCategories[shopKey]?.Currency.Contains("economics") == true)
                {
                    double balance = Economics.Call<double>("Balance", player.UserIDString);
                    int max = _balanceLimits.Value;

                    if (balance.Equals(max))
                    {
                        return Lang("MaxEconomicsBalance", player.UserIDString);
                    }

                    if (balance + (data.GetSellPrice(player.UserIDString) * amount) > max)
                    {
                        return Lang("EconomicsExceedsLimit", player.UserIDString, max);
                    }
                }
            }

            if (string.IsNullOrEmpty(data.Shortname))
            {
                return Lang("ShopItemItemInvalid", player.UserIDString);
            }

            if (!data.Command.IsNullOrEmpty())
            {
                return Lang("CantSellCommands", player.UserIDString);
            }

            object iskit = Kits?.CallHook("isKit", data.Shortname);

            if (iskit is bool && (bool) iskit)
            {
                return Lang("CantSellKits", player.UserIDString);
            }

            // Puts($"trysell amount is {amount}");
            string success = TakeItem(player, _config.ShopItems[item], _config.ShopCategories[shopKey], amount);
            if (success != null)
            {
                return success;
            }

            if (_config.EnableDiscordSellLogging)
            {
                embed.AddTitle("Item Sold").AddField("Item Name", data.Shortname).AddField("amount", $"{amount}", true)
                    .AddField("Receive", $"{amount * data.GetSellPrice(player.UserIDString)}", true)
                    .AddField("Balance", $"{GetCurrency(_config.ShopCategories[shopKey], player) + amount * data.GetSellPrice(player.UserIDString)}", true);
                SendToDiscord(new List<Embed>{embed});
            }

            return null;
        }

        private int GetAmountSell(BasePlayer player, string item)
        {
            if (RequiresSafeRecycling(item))
                return ShopRecycling?.Call<int>("CountSellable", player, item) ?? 0;
            ShopItem data = _config.ShopItems[item];
            ItemDefinition definition = ItemManager.FindItemDefinition(data.Shortname);

            if (definition == null)
            {
                return 0;
            }
            
            string name = String.Empty;
            if (data.CraftAsDisplayName)
            {
                name = data.DisplayName;
            }

            return GetAmount(player.inventory, _config.AllowedSellContainers, definition.itemid, name, data.AllowSellOfUsedItems, data.SkinId);
        }

        private string TakeItem(BasePlayer player, ShopItem data, ShopCategory shopCategory, int amount)
        {
            if (amount <= 0)
            {
                return Lang("NotEnoughSell", player.UserIDString);
            }

            ItemDefinition definition = ItemManager.FindItemDefinition(data.Shortname);

            if (definition == null)
            {
                return Lang("ItemNoExistTake", player.UserIDString);
            }

            string name = String.Empty;
            if (data.CraftAsDisplayName)
            {
                //Puts($"{data.DisplayName}");
                name = data.DisplayName;
            }
            int pamount = GetAmount(player.inventory, _config.AllowedSellContainers, definition.itemid, name, data.AllowSellOfUsedItems, data.SkinId);

            if (pamount < amount)
            {
                //Puts($"TakeItem pamount < amount true ? {pamount}, {amount}");
                return Lang("NotEnoughSell", player.UserIDString);
            }

            if (shopCategory?.Currency.Contains("custom") == true)
            {
                Item currency = ItemManager.CreateByItemID(shopCategory.CustomCurrencyIDs, amount, shopCategory.CustomCurrencySkinIDs);
                if (currency == null)
                {
                    return Lang("CustomCurrencyFail", player.UserIDString, shopCategory.DisplayName, shopCategory.CustomCurrencyIDs);
                }
                currency.Remove();
                // Remove() schedules normal cleanup; DoRemove is internal in this server build.
            }

            //Puts($"{data.CraftAsDisplayName} {data.DisplayName.IsNullOrEmpty()} hmm?");
            if (data.CraftAsDisplayName && !string.IsNullOrEmpty(data.DisplayName))
            {
                Take(player.inventory, _config.AllowedSellContainers, null, definition.itemid, amount, data.AllowSellOfUsedItems, data.DisplayName, data.SkinId);
                return null;
            }

            Take(player.inventory, _config.AllowedSellContainers, null, definition.itemid, amount, data.AllowSellOfUsedItems, null, data.SkinId);
            return null;
        }

        private string CanSell(BasePlayer player, string item, int amount)
        {
            if (!_config.ShopItems.ContainsKey(item))
            {
                return Lang("ItemNotValidsell", player.UserIDString);
            }

            ShopItem itemdata = _config.ShopItems[item];
            // Kitty V1: reject invalid quantities before taking items or paying currency.
            if (amount <= 0) return Lang("NotNothingShopFail", player.UserIDString);

            if (itemdata.Command.IsNullOrEmpty() && player.inventory.containerMain.FindItemByItemName(itemdata.Shortname) == null && player.inventory.containerBelt.FindItemByItemName(itemdata.Shortname) == null) //fixed..
            {
                //Puts($"Is inside CanSell dunno why.. {itemdata.Shortname}, {amount}"); //Fixed
                return Lang("NotEnoughSell", player.UserIDString);
            }

            if (itemdata.GetSellPrice(player.UserIDString) < 0)
            {
                return Lang("SellPriceFail", player.UserIDString);
            }

            if (itemdata.SellCooldown > 0)
            {
                Dictionary<string, double> itemCooldowns;

                double itemCooldown;

                if (_sellCoolDownData.TryGetValue(player.userID, out itemCooldowns) && itemCooldowns.TryGetValue(item, out itemCooldown) && itemCooldown > CurrentTime())
                {
                    return Lang("Cooldown", player.UserIDString, FormatTime((long) (itemCooldown - CurrentTime())));
                }
            }

            ItemLimit itemLimit = GetPlayerLimit(player);
            // Kitty V1: enforce the entire sale amount and the active reset cooldown.
            double sellLimitRemaining;
            if (itemdata.SellLimitResetCoolDown > 0 && HasSellLimitCoolDown(player.userID, item, out sellLimitRemaining))
                return Lang("UI.SellReset", player.UserIDString, FormatTime((long)(sellLimitRemaining - CurrentTime())));
            if (itemdata.SellLimit > 0 && itemLimit.SLimit[itemdata.Shortname] > itemdata.SellLimit - amount)
            {
                //Puts($"{itemdata.DisplayName}, {player.displayName}, {itemLimit.CheckSellLimit(itemdata.Shortname, amount)}");
                if (itemdata.SellLimitResetCoolDown > 0)
                {
                    Dictionary<string, double> itemCooldowns;
                    double itemCooldown;
                    if (_sellLimitResetCoolDownData.TryGetValue(player.userID, out itemCooldowns) && itemCooldowns.TryGetValue(item, out itemCooldown) && itemCooldown > CurrentTime())
                    {
                        return Lang("SellLimitReached", player.UserIDString, itemdata.SellLimit, GetItemDisplayName(itemdata, player.UserIDString))
                            + "\n" + Lang("UI.SellReset", player.UserIDString, FormatTime((long)(itemCooldown - CurrentTime())));
                    }
                }
                else
                    return Lang("SellLimitReached", player.UserIDString, itemdata.SellLimit, GetItemDisplayName(itemdata, player.UserIDString));
            }

            return null;
        }

        #endregion

        #region Chat

        public string StripTags(string input) => Regex.Replace(input, "<.*?>", String.Empty);
        private void CmdGUIShop(BasePlayer player, string command, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, Use))
            {
                SendReply(player, Lang("NoPermUse", player.UserIDString, Use));
                return;
            }

            if (_imageLibraryCheck >= _config.ImageLibraryCounter)
            {
                SendReply(player, Lang("PlayerShopUnavailable", player.UserIDString));
                return;
            }

            if (!_isShopReady || LangAPI != null && !_isLangAPIReady)
            {
                SendReply(player, Lang("GUIShopResponse", player.UserIDString));
                return;
            }

            if (_wipeReady == false)
            {
                float timeresult = _config.Time.CanShopIn / 60;
                SendReply(player, Lang("WipeReady", player.UserIDString, player.displayName, Math.Round(timeresult)));
                return;
            }

            if (!_config.ShopCategories.ContainsKey(_config.DefaultShop) && !string.IsNullOrWhiteSpace(_config.DefaultShop))
            {
                StringBuilder sb = new StringBuilder();
                StringBuilder localized = new StringBuilder();
                foreach (var name in _config.ShopCategories)
                {
                    if (name.Key == name.Value.DisplayName)
                    {
                        sb.Append($"<color=#32CD32>{name.Key}</color>\n");
                        localized.Append($"<color=#32CD32>{CategoryName(name.Key, player.UserIDString)}</color>\n");
                    }
                }
                PrintError($"This is not a shop {_config.DefaultShop} update default shop setting!\nAvailable Shops are:\n{StripTags(sb.ToString())}");
                player.ChatMessage(Lang("ShopInvalid", player.UserIDString, CategoryName(_config.DefaultShop, player.UserIDString), localized));
                return;
            }

            ShopCategory shop = null;
            _config.ShopCategories.TryGetValue(_config.DefaultShop, out shop);

            string shopKey = shop?.DisplayName;
            ShopCategory category;
            bool isNpc = false;
            if (GetNearestVendor(player, out category))
            {
                isNpc = true;
                shopKey = category.DisplayName;
            }
            if (category == null && String.IsNullOrEmpty(_config.DefaultShop))
            {
                SendReply(player, Lang("GlobalShopsDisabled", player.UserIDString));
                return;
            }

            if (category == null && shop.EnabledCategory == false || !string.IsNullOrEmpty(shop.Permission) && !permission.UserHasPermission(player.UserIDString, shop.PrefixPermission))
            {
                shopKey = _config.ShopCategories.Select(x => x.Value).FirstOrDefault(i => i.EnabledCategory && (string.IsNullOrEmpty(i.Permission) || !string.IsNullOrEmpty(i.Permission) && permission.UserHasPermission(player.UserIDString, i.PrefixPermission)))?.DisplayName;
            }

            if (shopKey != null && !string.IsNullOrEmpty(_config.ShopCategories[shopKey].Permission) && !permission.UserHasPermission(player.UserIDString, _config.ShopCategories[shopKey].PrefixPermission))
            {
                SendReply(player, Lang("NoPerm", player.UserIDString, CategoryName(shopKey, player.UserIDString)));
                return;
            }

            if (category == null && (string.IsNullOrEmpty(shopKey) || !_config.ShopCategories[shopKey].EnabledCategory))
            {
                SendReply(player, Lang("GlobalShopsDisabled", player.UserIDString));
                return;
            }

            if (!player.CanBuild() && !isNpc)
            {
                if (permission.UserHasPermission(player.UserIDString, BlockAllow)) //Overrides being blocked.
                    ShowGUIShops(player, shopKey);
                else
                    SendReply(player, Lang("BuildingBlocked", player.UserIDString));

                return;
            }

            GetPlayerData(player).ShopKey = shopKey;

            _imageChanger = _config.UIImageOption;
            playerGUIShopUIOpen.Add(player.UserIDString);
            ShowGUIShops(player, shopKey);
        }

        [ChatCommand("cleardata")]
        private void CmdGUIShopClearData(BasePlayer player, string command, string[] args)
        {
            if (permission.UserHasPermission(player.UserIDString, Admin))
            {
                _playerUIData.Clear();
                Puts($"{player.userID} has cleared the data in the GUI Shop file");
            }
        }

        [ChatCommand("shopgui")]
        private void CmdGUIShopToggleBackpackGUI(BasePlayer player, string cmd, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, Button))
                return;

            if (!_playerDisabledButtonData.Remove(player.UserIDString))
            {
                _playerDisabledButtonData.Add(player.UserIDString);
            }
            CreateGUIShopButton(player);

            string messageKey = _playerDisabledButtonData.Contains(player.UserIDString) ? "ButtonDisabled" : "ButtonEnabled";
            SendReply(player, Lang(messageKey, player.UserIDString));
            SaveData();
        }

        [ChatCommand("update")]
        private void CmdGUIShopUpdate(BasePlayer player, string cmd, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, Admin))
            {
                return;
            }
            
            if (_imageLibraryCheck >= _config.ImageLibraryCounter)
            {
                SendReply(player, Lang("PlayerShopUnavailable", player.UserIDString));
                return;
            }

            if (!_isShopReady || LangAPI != null && !_isLangAPIReady)
            {
                SendReply(player, Lang("GUIShopResponse", player.UserIDString));
                return;
            }

            foreach (var item in _config.ShopItems.Values)
            {
                if (item.Condition == 0 && item.Shortname != null)
                {
                    ItemDefinition update = ItemManager.FindItemDefinition(item.Shortname);
                    if (update != null && update.condition.enabled) 
                        item.Condition = update.condition.max;
                }
            }

            SaveConfig();
            SendReply(player, Lang("ConfigUpdated", player.UserIDString, player.displayName));
            Server.Command("o.reload GUIShop");
            Puts($"Command update was manually ran by {player.UserIDString}, {player.displayName}");
        }

        [ChatCommand("updateold")]
        private void Update(BasePlayer player, string cmd, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, Admin))
            {
                return;
            }

            foreach (var item in _config.ShopItems.Values)
            {
                if (!item.Image.IsNullOrEmpty() && item.Image.Equals("https://rustlabs.com/img/items180/" + item.Shortname + ".png"))
                {
                    item.Image = String.Empty;
                }
            }

            SaveConfig();
            SendReply(player, Lang("ConfigUpdated", player.UserIDString, player.displayName));
            Server.Command("o.reload GUIShop");
            Puts($"Command update was manually ran by {player.UserIDString}");
        }

        [ChatCommand("resetconditions")]
        private void CmdGUIShopResetConditions(BasePlayer player, string cmd, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, Admin))
            {
                return;
            }
            
            if (_imageLibraryCheck >= _config.ImageLibraryCounter)
            {
                SendReply(player, Lang("PlayerShopUnavailable", player.UserIDString));
                return;
            }
            
            if (!_isShopReady || LangAPI != null && !_isLangAPIReady)
            {
                SendReply(player, Lang("GUIShopResponse", player.UserIDString));
                return;
            }

            foreach (var item in _config.ShopItems.Values)
            {
                ItemDefinition update = ItemManager.FindItemDefinition(item.Shortname);
                if (update != null && update.condition.enabled) 
                    item.Condition = update.condition.max;
            }

            SaveConfig();
            SendReply(player, Lang("ConditionsReset", player.UserIDString, player.displayName));
            Server.Command("o.reload GUIShop");
            Puts($"Command resetconditions was manually ran by {player.UserIDString}, {player.displayName}");
        }

        #endregion

        #region Console

        [ConsoleCommand("limits.clear")]
        private void ConsoleGUIShopClearLimit(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !permission.UserHasPermission(player.UserIDString, Admin)) return;
            _limitsData.Clear();
            _buyLimitResetCoolDownData.Clear();
            _sellLimitResetCoolDownData.Clear();
        }

        [ConsoleCommand("transactions.clear")]
        private void ConsoleGUIShopClearTransactions(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !permission.UserHasPermission(player.UserIDString, Admin)) return;
            _buyCooldownData.Clear();
            _sellCoolDownData.Clear();
        }

        [ConsoleCommand("shop.button")]
        private void ConsoleGUIShopButton(ConsoleSystem.Arg arg)
        {
            BasePlayer user = arg.Player();
            /*if (_wipeReady == false)
            {
                float timeresult = _config.Time.CanShopIn / 60;
                SendReply(user, Lang("WipeReady", user.UserIDString, user.displayName, Math.Round(timeresult)));
                return;
            }*/
            CmdGUIShop(user, null, null);
        }

        [ConsoleCommand("shop.show")] //updated to fix spacing issues in name again.
        private void ConsoleGUIShopShow(ConsoleSystem.Arg arg)
        {
            if (!arg.HasArgs(2))
            {
                return;
            }

            BasePlayer player = arg.Player();

            string shopid = arg.GetString(0).Replace("_", " ");

            if (shopid.Equals("close", StringComparison.OrdinalIgnoreCase))
            {
                BasePlayer targetPlayer = arg.GetPlayerOrSleeper(1);

                DestroyUi(targetPlayer, true);

                GetPlayerData(targetPlayer).ShopKey = String.Empty;

                _shopPage.Remove(targetPlayer.userID);
            }
            else
            {
                if (player == null || !permission.UserHasPermission(player.UserIDString, Use))
                {
                    return;
                }

                GetPlayerData(player).ShopKey = shopid;

                ShowGUIShops(player, shopid, arg.GetInt(1), false, true);   
            }
        }

        [ConsoleCommand("shop.buy")]
        private void ConsoleGUIShopBuy(ConsoleSystem.Arg arg, ShopCategory shopCategory)
        {
            BasePlayer user = arg.Player();
            if (_wipeReady == false && user != null)
            {
                float timeresult = _config.Time.CanShopIn / 60;
                SendReply(user, Lang("WipeReady", user.UserIDString, user.displayName, Math.Round(timeresult)));
                return;
            }
            /*if (!user.CanBuild() && )
            {
                if (!permission.UserHasPermission(user.UserIDString, BlockAllow)) //Override.
                {
                    SendReply(user, Lang("BuildingBlocked", user.UserIDString));
                    return;
                }
            }*/

            if (!arg.HasArgs(3))
            {
                return;
            }

            BasePlayer player = arg.Player();

            if (player == null || !permission.UserHasPermission(player.UserIDString, Use))
            {
                return;
            }

            object UmodNoEscape = Interface.Oxide.CallHook("canShop", player);

            // TODO: re-code
            if (UmodNoEscape != null)
            {
                string message = Lang("RecyclingVeto", player.UserIDString);
                if (UmodNoEscape is string)
                {
                    message = (string) UmodNoEscape;
                }

                SendReply(player, message);
                return;
            }

            string shopName = arg.GetString(0).Replace("_", " ");
            string item = arg.GetString(1).Replace("_", " ");
            if (!_config.ShopItems.TryGetValue(item, out ShopItem shopitem)) return;
            bool isAll = arg.GetString(2).Equals("all") && !string.IsNullOrEmpty(GetPlayerData(player).ShopKey);
            int amount = arg.GetString(2).Equals("all")
                ? (!string.IsNullOrEmpty(GetPlayerData(player).ShopKey) && _config.ShopCategories.TryGetValue(shopName, out ShopCategory buyCat)
                    ? GetAmountBuy(player, buyCat, item) : 0)
                : arg.GetInt(2);
            if (amount == 0)
            {
                if (!string.IsNullOrEmpty(GetPlayerData(player).ShopKey))
                    SendReply(player, Lang(isAll ? "BuyAllUnavailable" : "NotNothingShopFail", player.UserIDString));
                else
                    SendReply(player, Lang("BuyCmd", player.UserIDString));
                return;
            }

            ItemLimit itemLimit = GetPlayerLimit(player);
            itemLimit.CheckBuyLimit(shopitem.Shortname, shopitem.BuyLimit);

            double limitcooldown = Convert.ToDouble(shopitem.BuyLimitResetCoolDown);
            if (shopitem.BuyLimitResetCoolDown > 0 && itemLimit.BLimit[shopitem.Shortname] >= shopitem.BuyLimit)
            {
                Dictionary<string, double> itemCooldowns;
                if (!_buyLimitResetCoolDownData.TryGetValue(player.userID, out itemCooldowns))
                    _buyLimitResetCoolDownData[player.userID] = itemCooldowns = new Dictionary<string, double>();
                itemCooldowns[item] = CurrentTime() + limitcooldown;
                itemLimit.BLimit[shopitem.Shortname] = 0;
            }

            string success = TryShopBuy(player, shopName, item, amount, isAll);

            //Puts($"inside buy command {TryShopBuy(player, shopName, item, amount)}");

            //Puts($"{success}");
            /*
            if (success is bool && (bool)success == false)
            {
                SendReply(player, Lang("InventoryFull", player.UserIDString));
                return;
            }
            */

            if (success != null)
            {
                SendReply(player, (string) success);
                return;
            }

            if (isAll && newamounts != 0)
            {
                amount = newamounts;
            }

            if (shopitem.BuyLimit > 0)
            {
                itemLimit.IncrementBuy(shopitem.Shortname, amount, shopitem.SwapLimitToQuantityBuyLimit);
                // Kitty V1: begin the refill timer at the successful transaction that uses the quota.
                if (shopitem.BuyLimitResetCoolDown > 0 && itemLimit.BLimit[shopitem.Shortname] >= shopitem.BuyLimit)
                {
                    Dictionary<string, double> resetTimes;
                    if (!_buyLimitResetCoolDownData.TryGetValue(player.userID, out resetTimes))
                        _buyLimitResetCoolDownData[player.userID] = resetTimes = new Dictionary<string, double>();
                    resetTimes[item] = CurrentTime() + shopitem.BuyLimitResetCoolDown;
                    itemLimit.BLimit[shopitem.Shortname] = 0;
                }
            }

            if (string.IsNullOrEmpty(GetPlayerData(player).ShopKey) || !string.IsNullOrEmpty(shopitem.KitName) || (shopitem.Command?.Count ?? 0) > 0)
                SendReply(player, Lang("Bought", player.UserIDString, amount, GetItemDisplayName(shopitem, player.UserIDString)));

            if (!string.IsNullOrEmpty(GetPlayerData(player).ShopKey))
                ShowGUIShops(player, shopName, _shopPage[player.userID], false, true);

            newamounts = 0;
        }

        // Localized captions never replace catalog keys, item identities or quota keys.
        private string GetProviderDisplayName(ShopItem item, string userId)
        {
            if (string.IsNullOrEmpty(item?.ItemProvider)) return null;
            Plugin provider = plugins.Find(item.ItemProvider);
            if (provider?.IsLoaded == true &&
                provider.Call("GetShopDisplayName", item.Shortname, item.SkinId, userId) is string name &&
                !string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
            return null;
        }

        private readonly Dictionary<string, string> _nativeNameCache = new Dictionary<string, string>(StringComparer.Ordinal);

        private string ResolveRustLanguage(string userId)
        {
            string code = string.IsNullOrEmpty(userId) ? "en" : (lang.GetLanguage(userId) ?? "en");
            if (code.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) || code.Equals("zh-HK", StringComparison.OrdinalIgnoreCase))
                return "zh-TW";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return "zh-CN";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                return "ru";
            return Translate.ValidateServerLanguage(code);
        }

        private string GetNativeRustItemName(string shortname, string userId)
        {
            if (string.IsNullOrEmpty(shortname)) return null;
            string rustLang = ResolveRustLanguage(userId);
            string cacheKey = rustLang + ":" + shortname;
            if (_nativeNameCache.TryGetValue(cacheKey, out string cached))
                return string.IsNullOrEmpty(cached) ? null : cached;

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
            _nativeNameCache[cacheKey] = resolved;
            return string.IsNullOrEmpty(resolved) ? null : resolved;
        }

        private string GetItemDisplayName(ShopItem item, string userId)
        {
            string provided = GetProviderDisplayName(item, userId);
            if (provided != null) return provided;

            if (item != null && string.IsNullOrEmpty(item.ItemProvider) && string.IsNullOrEmpty(item.KitName) &&
                (item.Command == null || item.Command.Count == 0) && item.SkinId == 0 && !item.CraftAsDisplayName)
            {
                string native = GetNativeRustItemName(item.Shortname, userId);
                if (!string.IsNullOrEmpty(native)) return native;
            }
            return GetItemDisplayName(item.Shortname, item.DisplayName, userId);
        }

        private string GetItemDisplayName(string shortname, string displayName, string userId)
        {
            if (LangAPI != null && LangAPI.Call<bool>("IsDefaultDisplayName", displayName))
            {
                return LangAPI.Call<string>("GetItemDisplayName", shortname, displayName, userId) ?? displayName;
            }
            string native = GetNativeRustItemName(shortname, userId);
            return !string.IsNullOrEmpty(native) ? native : displayName;
        }

        private string BannerName(ShopItem item, string userId, string fallback) =>
            GetItemDisplayName(item, userId) ?? fallback;

        [ConsoleCommand("shop.sell")]
        private void ConsoleGUIShopSell(ConsoleSystem.Arg arg)
        {
            BasePlayer user = arg.Player();
            if (_wipeReady == false && user != null)
            {
                float timeresult = _config.Time.CanShopIn / 60;
                SendReply(user, Lang("WipeReady", user.UserIDString, user.displayName, Math.Round(timeresult)));
                return;
            }
            /*if (!user.CanBuild())
            {
                if (!permission.UserHasPermission(user.UserIDString, BlockAllow)) //Override.
                {
                    SendReply(user, Lang("BuildingBlocked", user.UserIDString));
                    return;
                }
            }*/

            if (!arg.HasArgs(3))
            {
                return;
            }

            BasePlayer player = arg.Player();

            if (player == null || !permission.UserHasPermission(player.UserIDString, Use))
            {
                return;
            }

            object UmodNoEscape = Interface.Oxide.CallHook("canShop", player);

            if (UmodNoEscape != null)
            {
                string message = Lang("RecyclingVeto", player.UserIDString);
                if (UmodNoEscape is string)
                {
                    message = (string) UmodNoEscape;
                }

                SendReply(player, message);
                return;
            }

            string shopName = arg.GetString(0).Replace("_", " ");
            string item = arg.GetString(1).Replace("_", " ");
            if (!_config.ShopItems.TryGetValue(item, out ShopItem shopitem)) return;
            int amount = arg.GetString(2).Equals("all") ? !string.IsNullOrEmpty(GetPlayerData(player).ShopKey) ? GetAmountSell(player, item) : -1 : arg.GetInt(2);

            if (amount == -1)
            {
                SendReply(player, Lang("SellCmd", player.UserIDString));
                return;
            }

            if (arg.GetString(2).Equals("all") && amount == 0)
            {
                SendReply(player, Lang("NoSellableItems", player.UserIDString));
                return;
            }

            ItemLimit itemLimit = GetPlayerLimit(player);
            itemLimit.CheckSellLimit(shopitem.Shortname, shopitem.SellLimit);
            double limitcooldown2 = Convert.ToDouble(shopitem.SellLimitResetCoolDown);
            if (shopitem.SellLimitResetCoolDown > 0 && itemLimit.SLimit[shopitem.Shortname] >= shopitem.SellLimit)
            {
                Dictionary<string, double> itemCooldowns2;
                if (!_sellLimitResetCoolDownData.TryGetValue(player.userID, out itemCooldowns2))
                    _sellLimitResetCoolDownData[player.userID] = itemCooldowns2 = new Dictionary<string, double>();
                itemCooldowns2[item] = CurrentTime() + limitcooldown2;
                itemLimit.SLimit[shopitem.Shortname] = 0;
            }

            string success = TryShopSell(player, shopName, item, amount);

            if (success != null)
            {
                SendReply(player, (string) success);
                return;
            }

            if (shopitem.SellLimit > 0)
            {
                itemLimit.IncrementSell(shopitem.Shortname, amount, shopitem.SwapLimitToQuantitySoldLimit);
                // Kitty V1: begin the refill timer at the successful transaction that uses the quota.
                if (shopitem.SellLimitResetCoolDown > 0 && itemLimit.SLimit[shopitem.Shortname] >= shopitem.SellLimit)
                {
                    Dictionary<string, double> resetTimes;
                    if (!_sellLimitResetCoolDownData.TryGetValue(player.userID, out resetTimes))
                        _sellLimitResetCoolDownData[player.userID] = resetTimes = new Dictionary<string, double>();
                    resetTimes[item] = CurrentTime() + shopitem.SellLimitResetCoolDown;
                    itemLimit.SLimit[shopitem.Shortname] = 0;
                }
            }
            //string broadcast = $"<size=10><color=orange>{player.displayName}</color> sold {amount}x {shopitem.DisplayName} for {(int)(shopitem.SellPrice * amount)} RP!</size>";
            //Server.Broadcast(broadcast);
            if (string.IsNullOrEmpty(GetPlayerData(player).ShopKey) && !RequiresSafeRecycling(item))
                SendReply(player, Lang("Sold", player.UserIDString, amount, GetItemDisplayName(shopitem, player.UserIDString)));

            if (!string.IsNullOrEmpty(GetPlayerData(player).ShopKey))
                ShowGUIShops(player, shopName, _shopPage[player.userID], false, true);
        }

        // Fixed ShopID issues when using inside NPC shops ( current bug with global shops ) requires re-implementation Fixed Since 2.4.4x
        [ConsoleCommand("shop.transparency")]
        private void ConsoleGUIShopTransparency(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();

            if (!permission.UserHasPermission(player.UserIDString, Use))
            {
                return;
            }

            PlayerTransparencyChange(player, arg.GetString(0));

            string cat = GetPlayerData(player).ShopKey;

            /*if (!player.CanBuild())
            {
                if (permission.UserHasPermission(player.UserIDString, BlockAllow)) //Override.
                    ShowGUIShops(player, cat);
                else
                    SendReply(player, Lang("BuildingBlocked", player.UserIDString));
                return;
            }*/

            ShowGUIShops(player, cat);
        }

        [ConsoleCommand("shop.uicolor")]
        private void ConsoleGUIShopUIColor(ConsoleSystem.Arg arg)
        {
            if (arg.GetString(0) == "" || arg.GetString(1) == "")
            {
                return;
            }

            PlayerColorTextChange(arg.Player(), arg.GetString(0), arg.GetString(1), arg.GetString(2), _uiSettingChange);
            if (!permission.UserHasPermission(arg.Player().UserIDString, Use)) //added vip option.
            {
                return;
            }

            string cat = GetPlayerData(arg.Player()).ShopKey; // arg.GetString(3).Replace("_", " ")

            /*if (!arg.Player().CanBuild())
            {
                if (permission.UserHasPermission(arg.Player().UserIDString, BlockAllow)) //Overrides being blocked.
                    ShowGUIShops(arg.Player(),cat);
                else
                    SendReply(arg.Player(), Lang("BuildingBlocked", arg.Player().UserIDString));
                return;
            }*/

            ShowGUIShops(arg.Player(), cat);
        }

        [ConsoleCommand("shop.colorsetting")]
        private void ConsoleGUIShopUIColorSetting(ConsoleSystem.Arg arg)
        {
            //Puts("{0}", arg.GetString(1));
            if (!arg.HasArgs(2))
                return;

            _uiSettingChange = arg.GetString(0);
            if (!permission.UserHasPermission(arg.Player().UserIDString, Use)) //added vip
                return;

            string cat = GetPlayerData(arg.Player()).ShopKey; //arg.GetString(1).Replace("_", " ")

            /*if (!arg.Player().CanBuild())
            {
                if (permission.UserHasPermission(arg.Player().UserIDString, BlockAllow)) //Overrides being blocked.
                    ShowGUIShops(arg.Player(), cat);
                else
                    SendReply(arg.Player(), Lang("BuildingBlocked", arg.Player().UserIDString));
                return;
            }*/

            GetSettingTypeToChange(_uiSettingChange);
            
            ShowGUIShops(arg.Player(), cat);
        }

        [ConsoleCommand("shop.imageortext")]
        private void ConsoleGUIShopUIImageOrText(ConsoleSystem.Arg arg)
        {
            if (!arg.HasArgs())
            {
                return;
            }
            
            string cat = GetPlayerData(arg.Player()).ShopKey; //arg.GetSTring(0).Replace("_", " ")

            if (_config.PersonalUI && !permission.UserHasPermission(arg.Player().UserIDString, Color))
            {
                ShowGUIShops(arg.Player(), cat);
                return;
            }

            SetImageOrText(arg.Player());

            /*if (!arg.Player().CanBuild())
            {
                if (permission.UserHasPermission(arg.Player().UserIDString, BlockAllow)) //Overrides being blocked.
                    ShowGUIShops(arg.Player(), _config.DefaultShop);
                else
                    SendReply(arg.Player(), Lang("BuildingBlocked", arg.Player().UserIDString));
                return;
            }*/

            ShowGUIShops(arg.Player(), cat);
        }

        [ConsoleCommand(("guishop.reset"))] /* Added to permanently assure zero config resets! */
        private void ConsoleGUIShopReset(ConsoleSystem.Arg arg)
        {
            if (!(arg.IsRcon || arg.IsAdmin)) return;
            PrintWarning("Loading GUIShop Defaults");
            LoadDefaultConfig();
            CheckConfig();
            SaveConfig();
            LibraryCheck();
        }

        #endregion

        #region CoolDowns

        private int CurrentTime() => Facepunch.Math.Epoch.Current;

        private bool HasBuyCooldown(ulong userID, string item, out double itemCooldown)
        {
            Dictionary<string, double> itemCooldowns;

            itemCooldown = 0.0;

            return _buyCooldownData.TryGetValue(userID, out itemCooldowns) && itemCooldowns.TryGetValue(item, out itemCooldown) && itemCooldown > CurrentTime();
        }

        private bool HasSellCooldown(ulong userID, string item, out double itemCooldown)
        {
            Dictionary<string, double> itemCooldowns;

            itemCooldown = 0.0;

            return _sellCoolDownData.TryGetValue(userID, out itemCooldowns) && itemCooldowns.TryGetValue(item, out itemCooldown) && itemCooldown > CurrentTime();
        }

        private bool HasBuyLimitCoolDown(ulong userID, string item, out double itemCooldown)
        {
            Dictionary<string, double> itemCooldowns;

            itemCooldown = 0.0;

            return _buyLimitResetCoolDownData.TryGetValue(userID, out itemCooldowns) && itemCooldowns.TryGetValue(item, out itemCooldown) && itemCooldown > CurrentTime();
        }
        
        private bool HasSellLimitCoolDown(ulong userID, string item, out double itemCooldown)
        {
            Dictionary<string, double> itemCooldowns;

            itemCooldown = 0.0;

            return _sellLimitResetCoolDownData.TryGetValue(userID, out itemCooldowns) && itemCooldowns.TryGetValue(item, out itemCooldown) && itemCooldown > CurrentTime();
        }

        private string FormatTime(long seconds)
        {
            TimeSpan timespan = TimeSpan.FromSeconds(seconds);

            return string.Format(timespan.TotalHours >= 1 ? "{2:00}:{0:00}:{1:00}" : "{0:00}:{1:00}", timespan.Minutes, timespan.Seconds,
                Math.Floor(timespan.TotalHours));
        }

        #endregion

        #region UI Colors

        private string GetSettingTypeToChange(string type)
        {
            return type == _uiSettingChange ? $"{HexToColor("#FFFFFF")} 0.2" : $"{HexToColor("#CCD1D1")} 0";
        }

        private void SetImageOrText(BasePlayer player)
        {
            PlayerUISetting playerUISetting = GetPlayerData(player);

            if (permission.UserHasPermission(player.UserIDString, Color))
            {
                playerUISetting.ImageOrText = !playerUISetting.ImageOrText;
                return;
            }

            if (_config.PersonalUI)
            {
                playerUISetting.ImageOrText = !playerUISetting.ImageOrText;
            }
        }

        private bool GetImageOrText(BasePlayer player)
        {
            PlayerUISetting playerUISetting = GetPlayerData(player);
            if (!_config.PersonalUI && !permission.UserHasPermission(player.UserIDString, Color))
            {
                playerUISetting.ImageOrText = false;
            }

            if (_config.UIImageOption && !permission.UserHasPermission(player.UserIDString, Color))
            {
                //Puts("UI Image option + no Color perm");
                playerUISetting.ImageOrText = true;
            }

            if (_config.PersonalUI && _config.UIImageOption && !permission.UserHasPermission(player.UserIDString, Color))
            {
                //Puts("personal UI + UI Image Option + Color permission");
                playerUISetting.ImageOrText = true;
            }

            _imageChanger = playerUISetting.ImageOrText;
            return _imageChanger;
        }

        private string GetText(string text, string type, BasePlayer player)
        {
            if (GetImageOrText(player))
            {
                switch (type)
                {
                    case "label":
                        return "";
                    case "image":
                        return text;
                }
            }
            else
            {
                switch (type)
                {
                    case "label":
                        return text;
                    case "image":
                        return "https://i.imgur.com/fL7N8Zf.png";
                }
            }

            return "";
        }

        private double AnchorBarMath(BasePlayer uiPlayer) => (GetUITransparency(uiPlayer) / 10 - (GetUITransparency(uiPlayer) / 10 - GetPlayerData(uiPlayer).RangeValue / 1000)) * 10;

        private PlayerUISetting GetPlayerData(BasePlayer player)
        {
            PlayerUISetting playerUISetting;

            if (!_playerUIData.TryGetValue(player.UserIDString, out playerUISetting))
            {
                _playerUIData[player.UserIDString] = playerUISetting = new PlayerUISetting
                {
                    Transparency = Transparency,
                    
                    SellBoxColors = $"{HexToColor(_config.SellColor)} 0.15",
                    BuyBoxColors = $"{HexToColor(_config.BuyColor)} 0.15",
                    RangeValue = (Transparency - 0.9) * 100,
                    ImageOrText = _config.UIImageOption,
                };
            }

            return playerUISetting;
        }

        private void PlayerTransparencyChange(BasePlayer uiPlayer, string action)
        {
            PlayerUISetting playerUISetting = GetPlayerData(uiPlayer);

            switch (action)
            {
                case "increase":
                    if (Math.Abs(playerUISetting.Transparency - 1) >= 1)
                    {
                        break;
                    }

                    playerUISetting.Transparency = playerUISetting.Transparency + 0.01;
                    playerUISetting.RangeValue = playerUISetting.RangeValue + 1;
                    break;
                case "decrease":
                    if (Math.Abs(playerUISetting.Transparency - 0.01) <= 0.9)
                    {
                        break;
                    }

                    playerUISetting.Transparency = playerUISetting.Transparency - 0.01;
                    playerUISetting.RangeValue = playerUISetting.RangeValue - 1;
                    break;
            }
        }

        private double GetUITransparency(BasePlayer uiPlayer) => GetPlayerData(uiPlayer).Transparency;

        private void PlayerColorTextChange(BasePlayer uiPlayer, string textColorRed, string textColorGreen, string textColorBlue, string uiSettingToChange)
        {
            PlayerUISetting playerUISetting = GetPlayerData(uiPlayer);

            switch (uiSettingToChange)
            {
                case "Text":
                    playerUISetting.UITextColor = $"{textColorRed} {textColorGreen} {textColorBlue} 1";
                    break;
                case "Buy":
                    playerUISetting.BuyBoxColors = $"{textColorRed} {textColorGreen} {textColorBlue} {GetUITransparency(uiPlayer) - 0.75}";
                    break;
                case "Sell":
                    playerUISetting.SellBoxColors = $"{textColorRed} {textColorGreen} {textColorBlue} {GetUITransparency(uiPlayer) - 0.75}";
                    break;
            }
        }

        private string GetUITextColor(BasePlayer uiPlayer, string defaultHex) => GetPlayerData(uiPlayer).UITextColor ?? $"{HexToColor(defaultHex)} 1";

        private string GetUISellBoxColor(BasePlayer uiPlayer) => GetPlayerData(uiPlayer).SellBoxColors;

        private string GetUIBuyBoxColor(BasePlayer uiPlayer) => GetPlayerData(uiPlayer).BuyBoxColors;

        private string HexToColor(string hexString)
        {
            if (hexString.IndexOf('#') != -1) hexString = hexString.Replace("#", "");

            int b = 0;
            int r = 0;
            int g = 0;

            if (hexString.Length == 6)
            {
                r = int.Parse(hexString.Substring(0, 2), NumberStyles.AllowHexSpecifier);
                g = int.Parse(hexString.Substring(2, 2), NumberStyles.AllowHexSpecifier);
                b = int.Parse(hexString.Substring(4, 2), NumberStyles.AllowHexSpecifier);
            }

            return $"{(double) r / 255} {(double) g / 255} {(double) b / 255}";
        }

        #endregion

        #region Limits

        private ItemLimit GetPlayerLimit(BasePlayer player)
        {
            if (!player.userID.IsSteamId()) 
                return null;
            
            ItemLimit itemdata;

            if (!_limitsData.TryGetValue(player.userID, out itemdata))
                _limitsData[player.userID] = itemdata = new ItemLimit();

            return itemdata;
        }

        #endregion

        #region NPC

        private bool NearNpc(string npcId, BasePlayer player)
        {
            BasePlayer npc = GetNPC(npcId);

            if (npc == null)
            {
                return false;
            }
            object success = Interface.Call("isInTriggerHumanNpc", npc, player);
            if (success is bool) return (bool) success;
            
            return Vector3Ex.Distance2D(npc.ServerPosition, player.transform.position) <= _config.NPCDistanceCheck;
        }
        private BasePlayer GetNPC(string npcId)
        {
            foreach (BasePlayer npcPlayer in BaseNetworkable.serverEntities.OfType<BasePlayer>())
            {
                if (npcPlayer.UserIDString == npcId)
                {
                    return npcPlayer;
                }
            }

            return null;
        }

        bool GetNearestVendor(BasePlayer player, out ShopCategory shopCategory) //NPC helper reverted.
        {
            shopCategory = null;

            Collider[] colliders = Physics.OverlapSphere(player.ServerPosition, _config.NPCDistanceCheck, playersMask);

            if (!colliders.Any()) return false;

            //Puts($"collider count ? {colliders.Length} | collider get baseplayer is null ? {colliders.Select(col => col.GetComponent<BasePlayer>()) == null} | first or default is null ? {colliders.Select(col => col.GetComponent<BasePlayer>())?.FirstOrDefault(x => x != null && x != player && !IsPlayer(x.userID)) ?? null}");

            BasePlayer npc = colliders.Select(col => col.GetComponent<BasePlayer>()).FirstOrDefault(x => x != null && x != player && !IsPlayer(x.userID)) ?? null;

            if (npc == null) return false;

            shopCategory = _config.ShopCategories.Select(x => x.Value).FirstOrDefault(i => i.EnableNPC && i.NpcIds.Contains(npc.UserIDString) && (!string.IsNullOrEmpty(i.Permission) && permission.UserHasPermission(player.UserIDString, i.PrefixPermission) || string.IsNullOrEmpty(i.Permission)));

            if (shopCategory == null) return false;

            return true;
        }

        bool IsPlayer(ulong userID) => userID.IsSteamId();

        private void OnUseNPC(BasePlayer npc, BasePlayer player) //added 1.8.7 //updated 2.2.48
        {
            if (player == null) return;

            if (!permission.UserHasPermission(player.UserIDString, Use))
            {
                SendReply(player, Lang("NoPermUse", player.UserIDString, Use));
                return;
            }

            if (_imageLibraryCheck >= _config.ImageLibraryCounter)
            {
                SendReply(player, Lang("PlayerShopUnavailable", player.UserIDString));
                return;
            }

            if (!_isShopReady || LangAPI != null && !_isLangAPIReady)
            {
                SendReply(player, Lang("GUIShopResponse", player.UserIDString));
                return;
            }

            if (_wipeReady == false)
            {
                float timeresult = _config.Time.CanShopIn / 60;
                SendReply(player, Lang("WipeReady", player.UserIDString, player.displayName, Math.Round(timeresult)));
                return;
            }

            float distance = Vector3.Distance(npc.ServerPosition, player.ServerPosition);
            if (distance > _config.NPCDistanceCheck) return;

            ShopCategory category = _config.ShopCategories.Select(x => x.Value).FirstOrDefault(i => i.EnableNPC && i.NpcIds.Contains(npc.UserIDString) && (!string.IsNullOrEmpty(i.Permission) && permission.UserHasPermission(player.UserIDString, i.PrefixPermission) || string.IsNullOrEmpty(i.Permission)));

            if (category == null)
            {
                category =  _config.ShopCategories.Select(x => x.Value).FirstOrDefault(i => i.EnableNPC && i.NpcIds.Contains(npc.UserIDString) && !string.IsNullOrEmpty(i.Permission) && !permission.UserHasPermission(player.UserIDString, i.PrefixPermission));
                if (category == null)
                    return;
                SendReply(player, Lang("NoPerm", player.UserIDString, CategoryName(category.DisplayName, player.UserIDString)));
                return;
            }

            GetPlayerData(player).ShopKey = category.DisplayName;
            ShowGUIShops(player, category.DisplayName);
        }

        private void OnEnterNPC(BasePlayer npc, BasePlayer player) //added 2.0.0
        {
            //Puts($"npc id is {npc.UserIDString}, {player.UserIDString}");
            if (player == null || !player.userID.IsSteamId() || _config.NPCAutoOpen == false) return;

            if (!permission.UserHasPermission(player.UserIDString, Use))
            {
                SendReply(player, Lang("NoPermUse", player.UserIDString, Use));
                return;
            }

            if (_imageLibraryCheck >= _config.ImageLibraryCounter)
            {
                SendReply(player, Lang("PlayerShopUnavailable", player.UserIDString));
                return;
            }

            if (!_isShopReady || LangAPI != null && !_isLangAPIReady)
            {
                SendReply(player, Lang("GUIShopResponse", player.UserIDString));
                return;
            }

            if (_wipeReady == false)
            {
                float timeresult = _config.Time.CanShopIn / 60;
                SendReply(player,Lang("WipeReady", player.UserIDString, player.displayName, Math.Round(timeresult)));
                return;
            }

            float distance = Vector3.Distance(npc.ServerPosition, player.ServerPosition);
            if (distance > _config.NPCDistanceCheck) return;
            ShopCategory category = _config.ShopCategories.Select(x => x.Value).FirstOrDefault(i => i.EnableNPC && i.NpcIds.Contains(npc.UserIDString) && (!string.IsNullOrEmpty(i.Permission) && permission.UserHasPermission(player.UserIDString, i.PrefixPermission) || string.IsNullOrEmpty(i.Permission)));

            if (category == null)
            {
                category =  _config.ShopCategories.Select(x => x.Value).FirstOrDefault(i => i.EnableNPC && i.NpcIds.Contains(npc.UserIDString) && !string.IsNullOrEmpty(i.Permission) && !permission.UserHasPermission(player.UserIDString, i.PrefixPermission));
                if (category == null)
                    return;
                SendReply(player, Lang("NoPerm", player.UserIDString, CategoryName(category.DisplayName, player.UserIDString)));
                return;
            }

            //Puts($"on enter npc cat is {category.DisplayName}, ");
            if (_config.NPCLeaveResponse) //added 2.0.0
            {
                SendReply(player, Lang("NPCResponseOpen", player.UserIDString, CategoryName(category.DisplayName, player.UserIDString)));
            }

            GetPlayerData(player).ShopKey = category.DisplayName;
            ShowGUIShops(player, category.DisplayName);
        }

        private void OnLeaveNPC(BasePlayer npc, BasePlayer player) //added 1.8.7
        {
            if (player == null || !player.userID.IsSteamId() || !permission.UserHasPermission(player.UserIDString, Use)) return;

            float distance = Vector3.Distance(npc.ServerPosition, player.ServerPosition);
            if (distance <= _config.NPCDistanceCheck) return;

            ShopCategory category = _config.ShopCategories.Select(x => x.Value).FirstOrDefault(i => i.EnableNPC && i.NpcIds.Contains(npc.UserIDString) && (!string.IsNullOrEmpty(i.Permission) && permission.UserHasPermission(player.UserIDString, i.PrefixPermission) || string.IsNullOrEmpty(i.Permission)));
            if (category == null) return;

            CloseShop(player);
            GetPlayerData(player).ShopKey = String.Empty;

            if (_config.NPCLeaveResponse) //added 1.8.8
            {
                SendReply(player, Lang("NPCResponseClose", player.UserIDString, CategoryName(category.DisplayName, player.UserIDString)));
            }
        }

        #endregion

        #region Helpers

        private Vector3 GetLookPoint(BasePlayer player)
        {
            RaycastHit raycastHit;
            if (!Physics.Raycast(new Ray(player.eyes.position, Quaternion.Euler(player.serverInput.current.aimAngles) * Vector3.forward), out raycastHit, _config.SpawnDistance))
            {
                return player.ServerPosition;
            }

            return raycastHit.point;
        }

        private bool IsNearMonument(BasePlayer player)
        {
            if (SteamServer.MapName == "Procedural Map")
            {
                return TerrainMeta.TopologyMap.GetTopology(player.transform.position, TerrainTopology.MONUMENT);
            }

            foreach (var monumentInfo in _monuments)
            {
                float distance = Vector3Ex.Distance2D(monumentInfo.transform.position, player.ServerPosition);

                if (monumentInfo.name.Contains("sphere") && distance < 30f)
                {
                    return true;
                }

                if (monumentInfo.name.Contains("launch") && distance < 30f)
                {
                    return true;
                }

                if (!monumentInfo.IsInBounds(player.ServerPosition)) continue;

                return true;
            }

            return false;
        }

        #endregion

        #region API Hooks

        private double GetCurrency(BasePlayer player, string shopKey)
        {
            ShopCategory shop;
            if (!_config.ShopCategories.TryGetValue(shopKey, out shop))
            {
                return 0;
            }

            return GetCurrency(shop, player);
        }

        private void OpenShop(BasePlayer player, string shopKey, string npcID)
        {
            ShopCategory shop;
            if (!_config.ShopCategories.TryGetValue(shopKey, out shop) || !shop.EnableNPC || !shop.NpcIds.Contains(npcID))
            {
                return;
            }

            GetPlayerData(player).ShopKey = shopKey;
            ShowGUIShops(player, shopKey);
        }

        private void CloseShop(BasePlayer player)
        {
            if (player == null)
            {
                return;
            }

            GetPlayerData(player).ShopKey = String.Empty;
            CuiHelper.DestroyUi(player, GUIShopOverlayName);
        }

        #endregion

    }
}
