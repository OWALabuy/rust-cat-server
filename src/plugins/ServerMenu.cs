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
        private const string ColorBtn = "0.196 0.188 0.184 1";
        private const string ColorBtnMuted = "0.145 0.141 0.137 0.95";
        private const string ColorRed = "0.800 0.141 0.114 1";
        private const string ColorRedSoft = "0.320 0.110 0.100 1";
        private const string ColorRedText = "0.984 0.286 0.204 1";

        private const string ColorTitle = "0.922 0.859 0.698 1";
        private const string ColorText = "0.835 0.769 0.631 1";
        private const string ColorMuted = "0.659 0.600 0.518 1";
        private const string ColorNotice = "0.996 0.502 0.098 1";

        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin GUIShop;
        [PluginReference] private Plugin PortableMini;
        [PluginReference] private Plugin DailyRewards;
        [PluginReference] private Plugin Kits;
        [PluginReference] private Plugin CatBulletin;
        [PluginReference] private Plugin WipeTitles;
        [PluginReference] private Plugin Backpacks;
        [PluginReference] private Plugin NTeleportation;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin CatSkillTree;
        [PluginReference] private Plugin CatPrivileges;
        [PluginReference] private Plugin CatOrders;
        [PluginReference] private Plugin CatGacha;

        private PluginConfig settings;
        private StoreData data;
        private bool ready;
        private bool dirty;
        private bool dataLoadFailed;
        private double cachedEconomicsBalanceLimit;

        private Timer clockTimer;
        private Timer saveTimer;
        private Timer debounceSaveTimer;

        // Cached known SteamIDs (populated once on init + incrementally on connect; zero cross-frame enumerators!)
        private readonly HashSet<ulong> knownAccounts = new HashSet<ulong>();
        private readonly Dictionary<ulong, MenuSession> sessions = new Dictionary<ulong, MenuSession>();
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
            public bool Orders = true;
            public bool Gacha = true;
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
            public string NoticeKey = string.Empty;
            public object[] NoticeArgs;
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

            // Keep the key and arguments so language switches also refresh open receipts and errors.
            public void SetNotice(string key = "", params object[] args)
            {
                NoticeKey = key;
                NoticeArgs = args;
            }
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

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["ConnectHint"] = "Type /menu for the facility terminal (F1: bind f6 menu).",
                ["CornerBtn"] = "MENU",
                ["BtnToggled"] = "Menu button: {0}.",
                ["ClockToggled"] = "Clock HUD: {0}.",
                ["Hidden"] = "Hidden",
                ["Visible"] = "Visible",
                ["Off"] = "Off",
                ["On"] = "On",
                ["ErrShop"] = "Shop unavailable.",
                ["ErrDaily"] = "Daily check-in unavailable.",
                ["ErrEvents"] = "No active event gifts.",
                ["ErrKits"] = "Kits unavailable.",
                ["ErrGuide"] = "Handbook unavailable.",
                ["ErrStats"] = "Stats & Titles unavailable.",
                ["ErrXp"] = "Experience dossier unavailable.",
                ["ErrSkill"] = "Skill tree unavailable.",
                ["ErrVip"] = "Privilege shop unavailable.",
                ["ErrOrders"] = "Farm Orders unavailable.",
                ["ErrGacha"] = "Plenty Gacha unavailable.",
                ["ErrBackpack"] = "Backpacks unavailable.",
                ["ErrTeleport"] = "Teleport unavailable.",
                ["ErrTransfer"] = "Transfers unavailable.",
                ["ErrAmount"] = "Enter a positive amount (up to 2 decimals).",
                ["ErrMini"] = "Minicopter service unavailable.",
                ["MiniSaved"] = "Auto-stow timer updated.",
                ["MiniInvalid"] = "Enter a whole number between 1 and 3600.",
                ["TxEconDown"] = "Economy unavailable. No coins charged.",
                ["TxPendingAudit"] = "You have a transfer under review. Contact staff first.",
                ["TxOffline"] = "Recipient went offline. Transfer cancelled.",
                ["TxNoCoins"] = "Not enough Cat Coins.",
                ["TxCap"] = "Transfer cancelled — recipient's wallet is full.",
                ["TxSent"] = "Sent {0} Cat Coins to {1} (no fee).",
                ["TxReceived"] = "Received {0} Cat Coins from {1}.",
                ["TxDeclined"] = "Transfer declined. Balances unchanged.",
                ["TxReview"] = "Transfer couldn't be confirmed. Don't retry — contact staff.",
                ["TxError"] = "Transfer error logged for staff review.",
                ["Title"] = "CATSERVER PVE  ·  TERMINAL",
                ["Sync"] = "Sync",
                ["BackHome"] = "Back to Home",
                ["FooterHint"] = "Click outside to close  ·  /menu button hides corner tab",
                ["KpiCoins"] = "CAT COINS",
                ["Send"] = "Send",
                ["KpiPop"] = "POPULATION",
                ["PopFmt"] = "Online {0}   <color=#94948c>Offline {1}</color>",
                ["KpiTime"] = "SERVER TIME",
                ["HudOn"] = "HUD:ON",
                ["HudOff"] = "HUD:OFF",
                ["ColShop"] = "SHOP & STORAGE",
                ["BtnShop"] = "Open Shop  /shop",
                ["BtnOrders"] = "Orders  /order",
                ["BtnGacha"] = "Gacha  /gacha",
                ["BtnDaily"] = "Daily",
                ["BtnKits"] = "Kits",
                ["BtnEventsCount"] = "Event Gifts  ({0})",
                ["BtnEvents"] = "Event Gifts",
                ["BtnBackpack"] = "Backpack  /backpack",
                ["KeepLootHint"] = "Keep-loot on · Backpack safe on death",
                ["ColTp"] = "TELEPORT & FLIGHT",
                ["BtnTpHub"] = "Teleport Hub  (Home / TPR)",
                ["BtnTpa"] = "Accept /tpa",
                ["BtnTpb"] = "Back /tpb",
                ["BtnMini"] = "Summon / Recall Mini",
                ["BtnMiniSet"] = "Auto-Stow Timer",
                ["QuickTpHint"] = "Quick chat: /home · /tpr · /outpost · /mini",
                ["ColProfile"] = "PROFILE & GUIDE",
                ["BtnStats"] = "Stats & Titles  /stats",
                ["BtnGuide"] = "News & Guide  /info",
                ["BtnXp"] = "XP Dossier  /xp",
                ["BtnSkill"] = "Skills  /st",
                ["BtnVip"] = "Privilege Shop  /vip",
                ["QuickCmdTitle"] = "QUICK COMMANDS",
                ["QuickCmdBody"] = "/vt (skip night) · /plink (farm)\n/rec (recycle) · /rep (repair) · /light",
                ["BackHomeShort"] = "← Home",
                ["TpTitle"] = "TELEPORT HUB  ·  HOMES & TPR",
                ["Refresh"] = "Refresh",
                ["SavedHomes"] = "SAVED HOMES",
                ["HomeNameHint"] = "Home name (default: home):",
                ["BtnTpHome"] = "Teleport Home",
                ["BtnSetHome"] = "Set Home",
                ["BtnRemHome"] = "Remove Home",
                ["BtnListHomes"] = "List Saved Homes",
                ["QuickActions"] = "QUICK ACTIONS",
                ["Accept"] = "Accept /tpa",
                ["Cancel"] = "Cancel",
                ["CancelTeleport"] = "Cancel /tpc",
                ["Back"] = "Back /tpb",
                ["TprHeader"] = "REQUEST TELEPORT TO PLAYER  (/tpr)",
                ["NoOtherPlayers"] = "No other online players.",
                ["Prev"] = "Prev",
                ["Next"] = "Next",
                ["MiniConfirmTitle"] = "SUMMON / RECALL MINI",
                ["MiniConfirmBody"] = "Summon or recall your personal mini?\nAnyone aboard mid-air will experience immediate gravity.",
                ["BtnConfirmMini"] = "Confirm /mini",
                ["MiniSetTitle"] = "PERSONAL MINI · AUTO-STOW TIMER",
                ["MiniCurrent"] = "Current auto-stow: {0}s{1}",
                ["DefaultTag"] = " (default)",
                ["Save"] = "Save",
                ["Default"] = "Default",
                ["QuickPresets"] = "Quick presets:",
                ["SecSuffix"] = "s",
                ["TxListTitle"] = "TRANSFER CAT COINS  ·  SELECT RECIPIENT (NO FEE)",
                ["BackRecipients"] = "← Recipients",
                ["RecipientFmt"] = "Recipient: {0}",
                ["TxAmountHint"] = "Enter transfer amount (Cat Coins, no fee):",
                ["Review"] = "Review",
                ["QuickFill"] = "Quick fill:",
                ["Home"] = "Home",
                ["TxConfirmTitle"] = "CONFIRM TRANSFER",
                ["TxConfirmBody"] = "Send  <color=#f2d68f>{0}</color>  Cat Coins to  <color=#f2ece0>{1}</color>?\n(Instant · no fee)",
                ["ConfirmSend"] = "Confirm Send",
                ["EditAmount"] = "Edit Amount"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["ConnectHint"] = "按 /menu 打开园区终端（F1 可绑定：bind f6 menu）。",
                ["CornerBtn"] = "园区终端",
                ["BtnToggled"] = "终端按钮：{0}。",
                ["ClockToggled"] = "右上角时钟：{0}。",
                ["Hidden"] = "已隐藏",
                ["Visible"] = "已显示",
                ["Off"] = "已关闭",
                ["On"] = "已开启",
                ["ErrShop"] = "商店暂不可用。",
                ["ErrDaily"] = "每日打卡暂不可用。",
                ["ErrEvents"] = "当前没有开放中的活动礼包。",
                ["ErrKits"] = "礼包系统暂不可用。",
                ["ErrGuide"] = "访客手册暂不可用。",
                ["ErrStats"] = "统计与称号暂不可用。",
                ["ErrXp"] = "经验档案暂不可用。",
                ["ErrSkill"] = "技能树暂不可用。",
                ["ErrVip"] = "特权商店暂不可用。",
                ["ErrOrders"] = "农牧收购暂不可用。",
                ["ErrGacha"] = "猫币抽奖机暂不可用。",
                ["ErrBackpack"] = "背包系统暂不可用。",
                ["ErrTeleport"] = "传送系统暂不可用。",
                ["ErrTransfer"] = "转账功能暂不可用。",
                ["ErrAmount"] = "请输入大于 0 的金额（最多两位小数）。",
                ["ErrMini"] = "随身飞机暂不可用。",
                ["MiniSaved"] = "自动收回时长已更新。",
                ["MiniInvalid"] = "请输入 1-3600 的整数秒数。",
                ["TxEconDown"] = "经济服务暂不可用，未扣款。",
                ["TxPendingAudit"] = "存在未结清转账，请先联系管理员。",
                ["TxOffline"] = "对方刚离线，转账取消。",
                ["TxNoCoins"] = "钱包空了，猫币不够。",
                ["TxCap"] = "对方钱包装不下了，转账取消。",
                ["TxSent"] = "已向 {1} 转出 {0} 猫币（0 手续费）。",
                ["TxReceived"] = "收到 {1} 转来的 {0} 猫币。",
                ["TxDeclined"] = "转账未通过，余额未变动。",
                ["TxReview"] = "转账结果待核实，请勿重复提交并联系管理员。",
                ["TxError"] = "转账异常，已记录待核对。",
                ["Title"] = "小猫咪 PVE  ·  园区终端",
                ["Sync"] = "刷新",
                ["BackHome"] = "返回首页",
                ["FooterHint"] = "点击窗口外空白处关闭  ·  /menu button 可显隐右上角入口",
                ["KpiCoins"] = "猫币余额",
                ["Send"] = "转账",
                ["KpiPop"] = "园区人数",
                ["PopFmt"] = "在线 {0}   <color=#94948c>离线 {1}</color>",
                ["KpiTime"] = "园区时间",
                ["HudOn"] = "时钟:开",
                ["HudOff"] = "时钟:关",
                ["ColShop"] = "商店与物资",
                ["BtnShop"] = "园区商店  /shop",
                ["BtnOrders"] = "农牧订单 /order",
                ["BtnGacha"] = "猫币抽奖 /gacha",
                ["BtnDaily"] = "每日打卡",
                ["BtnKits"] = "入门礼包",
                ["BtnEventsCount"] = "活动礼包  ({0} 可领)",
                ["BtnEvents"] = "活动礼包",
                ["BtnBackpack"] = "随身背包  /backpack",
                ["KeepLootHint"] = "死亡保物生效 · 背包跨死亡保留",
                ["ColTp"] = "传送与出行",
                ["BtnTpHub"] = "传送中心  (家 / 玩家)",
                ["BtnTpa"] = "接受传送 /tpa",
                ["BtnTpb"] = "返回原位 /tpb",
                ["BtnMini"] = "唤出 / 召回个人飞机",
                ["BtnMiniSet"] = "飞机自动收回设置",
                ["QuickTpHint"] = "快捷指令：/home · /tpr · /outpost · /mini",
                ["ColProfile"] = "档案与手册",
                ["BtnStats"] = "统计与称号  /stats",
                ["BtnGuide"] = "园区资讯  /info",
                ["BtnXp"] = "经验档案 /xp",
                ["BtnSkill"] = "技能树 /st",
                ["BtnVip"] = "特权执照局  /vip",
                ["QuickCmdTitle"] = "园区速查",
                ["QuickCmdBody"] = "/vt 跳夜 · /plink 种田\n/rec 分解 · /rep 修理 · /light 灯",
                ["BackHomeShort"] = "← 返回首页",
                ["TpTitle"] = "传送中心  ·  回家与玩家互传",
                ["Refresh"] = "刷新在线",
                ["SavedHomes"] = "我的家 (Homes)",
                ["HomeNameHint"] = "输入家名称（默认 home）：",
                ["BtnTpHome"] = "传送回家  /home",
                ["BtnSetHome"] = "设为家 /sethome",
                ["BtnRemHome"] = "删家 /removehome",
                ["BtnListHomes"] = "查看已设家列表  /listhomes",
                ["QuickActions"] = "快捷指令",
                ["Accept"] = "接受 /tpa",
                ["Cancel"] = "取消",
                ["CancelTeleport"] = "取消 /tpc",
                ["Back"] = "返回 /tpb",
                ["TprHeader"] = "请求传送到在线玩家  (/tpr)",
                ["NoOtherPlayers"] = "当前没有其他在线玩家。",
                ["Prev"] = "上一页",
                ["Next"] = "下一页",
                ["MiniConfirmTitle"] = "唤出 / 召回个人飞机",
                ["MiniConfirmBody"] = "确认唤出或召回个人飞机？\n若原机正在空中，机上乘客将就地体验自由落体。",
                ["BtnConfirmMini"] = "确认 /mini",
                ["MiniSetTitle"] = "个人飞机 · 自动收回时长",
                ["MiniCurrent"] = "当前离机自动收回时间：{0} 秒{1}",
                ["DefaultTag"] = "（默认）",
                ["Save"] = "保存",
                ["Default"] = "恢复默认",
                ["QuickPresets"] = "快捷预设：",
                ["SecSuffix"] = " 秒",
                ["TxListTitle"] = "猫币转账  ·  选择在线收款人（0 手续费）",
                ["BackRecipients"] = "← 重选收款人",
                ["RecipientFmt"] = "收款人：{0}",
                ["TxAmountHint"] = "输入转账金额（猫币，0 手续费）：",
                ["Review"] = "核对转账",
                ["QuickFill"] = "快捷填入：",
                ["Home"] = "返回首页",
                ["TxConfirmTitle"] = "确认猫币转账",
                ["TxConfirmBody"] = "向  <color=#f2ece0>{1}</color>  转出  <color=#f2d68f>{0}</color>  猫币？\n（实时到账 · 0 手续费）",
                ["ConfirmSend"] = "确认转出",
                ["EditAmount"] = "修改金额"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["ConnectHint"] = "/menu — терминал комплекса. Чтобы назначить F6, введите в консоли F1: bind f6 menu",
                ["CornerBtn"] = "МЕНЮ",
                ["BtnToggled"] = "Кнопка меню {0}.",
                ["ClockToggled"] = "Часы в углу экрана {0}.",
                ["Hidden"] = "скрыта",
                ["Visible"] = "видна",
                ["Off"] = "выключены",
                ["On"] = "включены",
                ["ErrShop"] = "Магазин недоступен.",
                ["ErrDaily"] = "Ежедневная отметка сейчас недоступна.",
                ["ErrEvents"] = "Сейчас подарков нет.",
                ["ErrKits"] = "Наборы недоступны.",
                ["ErrGuide"] = "Справочник недоступен.",
                ["ErrStats"] = "Статистика и звания недоступны.",
                ["ErrXp"] = "Досье жителя недоступно.",
                ["ErrSkill"] = "Дерево навыков недоступно.",
                ["ErrVip"] = "Магазин привилегий недоступен.",
                ["ErrOrders"] = "Сельхоззаказы недоступны.",
                ["ErrGacha"] = "Лотерея сейчас недоступна.",
                ["ErrBackpack"] = "Рюкзак недоступен.",
                ["ErrTeleport"] = "Телепорт недоступен.",
                ["ErrTransfer"] = "Переводы недоступны.",
                ["ErrAmount"] = "Введите сумму от 0.01 до 9999999999.99 без запятых. После точки — до двух цифр (пример: 1.50).",
                ["ErrMini"] = "Миникоптер временно недоступен.",
                ["MiniSaved"] = "Таймер возврата миникоптера изменён.",
                ["MiniInvalid"] = "Таймер не изменён. Введите целое число от 1 до 3600 с. Если всё верно, попробуйте позже.",
                ["TxEconDown"] = "Переводы временно недоступны. Котокоины не списаны.",
                ["TxPendingAudit"] = "Предыдущий перевод ещё не проверен. Обратитесь к администратору.",
                ["TxOffline"] = "Получатель вышел из сети. Перевод отменён.",
                ["TxNoCoins"] = "Недостаточно Котокоинов.",
                ["TxCap"] = "Перевод отменён. Баланс получателя превысил бы лимит.",
                ["TxSent"] = "Перевод выполнен без комиссии. Сумма в Котокоинах: {0}. Получатель: {1}.",
                ["TxReceived"] = "Получен перевод от {1}. Сумма в Котокоинах: {0}.",
                ["TxDeclined"] = "Перевод отклонён. Баланс не изменился.",
                ["TxReview"] = "Результат перевода нужно проверить. Не отправляйте деньги повторно. Обратитесь к администратору.",
                ["TxError"] = "Ошибка перевода. Не повторяйте перевод. Обратитесь к администратору для проверки.",
                ["Title"] = "CATSERVER PVE  ·  ТЕРМИНАЛ",
                ["Sync"] = "Обновить",
                ["BackHome"] = "На главную",
                ["FooterHint"] = "Щёлкните вне окна, чтобы закрыть меню  ·  /menu button — показать или скрыть кнопку в правом верхнем углу",
                ["KpiCoins"] = "КОТОКОИНЫ",
                ["Send"] = "Перевести",
                ["KpiPop"] = "ИГРОКИ",
                ["PopFmt"] = "Онлайн {0}  <color=#94948c>Офлайн {1}</color>",
                ["KpiTime"] = "ИГРОВОЕ ВРЕМЯ",
                ["HudOn"] = "Часы: вкл.",
                ["HudOff"] = "Часы: выкл.",
                ["ColShop"] = "МАГАЗИН И СКЛАД",
                ["BtnShop"] = "Магазин  /shop",
                ["BtnOrders"] = "Заказы /order",
                ["BtnGacha"] = "Лотерея /gacha",
                ["BtnDaily"] = "Отметка",
                ["BtnKits"] = "Наборы",
                ["BtnEventsCount"] = "Подарки  (доступно: {0})",
                ["BtnEvents"] = "Подарки",
                ["BtnBackpack"] = "Рюкзак  /backpack",
                ["KeepLootHint"] = "После смерти вещи и рюкзак остаются у вас.",
                ["ColTp"] = "ТЕЛЕПОРТ И ПОЛЁТ",
                ["BtnTpHub"] = "Телепорт домой или к игроку",
                ["BtnTpa"] = "Принять /tpa",
                ["BtnTpb"] = "Назад /tpb",
                ["BtnMini"] = "Вызвать / убрать миникоптер",
                ["BtnMiniSet"] = "Таймер возврата миникоптера",
                ["QuickTpHint"] = "Чат: /home · /tpr · /outpost · /mini",
                ["ColProfile"] = "ДОСЬЕ И СПРАВОЧНИК",
                ["BtnStats"] = "Статистика и звания  /stats",
                ["BtnGuide"] = "Вестник и гид  /info",
                ["BtnXp"] = "Опыт /xp",
                ["BtnSkill"] = "Навыки /st",
                ["BtnVip"] = "Привилегии  /vip",
                ["QuickCmdTitle"] = "БЫСТРЫЕ КОМАНДЫ",
                ["QuickCmdBody"] = "/vt утро · /plink грядки\n/rec разбор · /rep ремонт · /light свет",
                ["BackHomeShort"] = "← Главная",
                ["TpTitle"] = "ТЕЛЕПОРТ  ·  ДОМОЙ И К ИГРОКАМ",
                ["Refresh"] = "Обновить",
                ["SavedHomes"] = "МОИ ТОЧКИ ДОМА",
                ["HomeNameHint"] = "Имя точки: a–z, 0–9 (по умолчанию — home)",
                ["BtnTpHome"] = "Телепорт домой  /home",
                ["BtnSetHome"] = "Задать /sethome",
                ["BtnRemHome"] = "Удалить /removehome",
                ["BtnListHomes"] = "Список точек дома  /listhomes",
                ["QuickActions"] = "БЫСТРЫЕ ДЕЙСТВИЯ",
                ["Accept"] = "Принять /tpa",
                ["Cancel"] = "Отмена",
                ["CancelTeleport"] = "Отмена /tpc",
                ["Back"] = "Назад /tpb",
                ["TprHeader"] = "ЗАПРОСИТЬ ТЕЛЕПОРТ К ИГРОКУ  (/tpr)",
                ["NoOtherPlayers"] = "Других игроков онлайн нет.",
                ["Prev"] = "Назад",
                ["Next"] = "Далее",
                ["MiniConfirmTitle"] = "ВЫЗВАТЬ / УБРАТЬ МИНИКОПТЕР",
                ["MiniConfirmBody"] = "Вызвать или убрать личный миникоптер?\nЕсли убрать его в полёте, пассажиры немедленно испытают на себе силу тяжести.",
                ["BtnConfirmMini"] = "Подтвердить /mini",
                ["MiniSetTitle"] = "ЛИЧНЫЙ МИНИКОПТЕР · ТАЙМЕР ВОЗВРАТА",
                ["MiniCurrent"] = "Убирать пустой миникоптер через {0} с{1}",
                ["DefaultTag"] = " (по умолчанию)",
                ["Save"] = "Сохранить",
                ["Default"] = "Сбросить",
                ["QuickPresets"] = "Выберите время:",
                ["SecSuffix"] = " с",
                ["TxListTitle"] = "ПЕРЕВОД КОТОКОИНОВ БЕЗ КОМИССИИ  ·  ВЫБЕРИТЕ ПОЛУЧАТЕЛЯ",
                ["BackRecipients"] = "← К списку",
                ["RecipientFmt"] = "Получатель: {0}",
                ["TxAmountHint"] = "Котокоины · Без комиссии · Дробная часть через точку (1.50)",
                ["Review"] = "Проверить",
                ["QuickFill"] = "Выберите сумму:",
                ["Home"] = "Главная",
                ["TxConfirmTitle"] = "ПОДТВЕРЖДЕНИЕ ПЕРЕВОДА",
                ["TxConfirmBody"] = "Сумма в Котокоинах: <color=#f2d68f>{0}</color> · Получатель: <color=#f2ece0>{1}</color>\nПеревести сейчас без комиссии?",
                ["ConfirmSend"] = "Отправить",
                ["EditAmount"] = "Изменить сумму"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string ResolveLang(BasePlayer player)
        {
            if (player == null) return "en";
            string code = lang.GetLanguage(player.UserIDString);
            if (!string.IsNullOrEmpty(code))
            {
                if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
                if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            }
            return "en";
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string text = lang.GetMessageByLanguage(key, this, ResolveLang(player));
            if (string.IsNullOrWhiteSpace(text))
            {
                text = lang.GetMessageByLanguage(key, this, "en");
            }
            if (string.IsNullOrEmpty(text)) text = key;
            return args == null || args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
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
            if (dataLoadFailed)
            {
                PrintError("ServerMenu data file failed to load; write-back and coin transfers paused to protect original save.");
            }
            RefreshEconomicsBalanceLimit();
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

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin != null && plugin.Name == "Economics")
            {
                RefreshEconomicsBalanceLimit();
            }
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
            debounceSaveTimer?.Destroy();
            debounceSaveTimer = null;

            try
            {
                SaveStore(false);
            }
            finally
            {
                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p == null || p.IsNpc || !p.IsConnected) continue;
                    CuiHelper.DestroyUi(p, PanelName);
                    CuiHelper.DestroyUi(p, EntryName);
                    CuiHelper.DestroyUi(p, ClockName);
                }

                sessions.Clear();
                lastClockText.Clear();
                actionThrottle.Clear();
                connectedHinted.Clear();
                knownAccounts.Clear();
            }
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
                    SendReply(player, Msg(player, "ConnectHint"));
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
            dataLoadFailed = false;
            StoreData loaded = null;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                try
                {
                    loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                    if (loaded == null)
                    {
                        dataLoadFailed = true;
                        PrintError("ServerMenu data file exists but deserialized to null; write-back locked to protect original save.");
                    }
                }
                catch (Exception ex)
                {
                    dataLoadFailed = true;
                    PrintError("Failed reading existing ServerMenu data; write-back locked to protect original save: " + ex.Message);
                }
            }

            data = loaded ?? new StoreData();
            if (data.HiddenEntries == null) data.HiddenEntries = new HashSet<ulong>();
            if (data.HiddenClocks == null) data.HiddenClocks = new HashSet<ulong>();
            if (data.Transfers == null) data.Transfers = new List<TransferRecord>();
            if (!dataLoadFailed)
            {
                TrimFinishedTransfers();
            }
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

        private void ScheduleSave()
        {
            if (dataLoadFailed || data == null) return;
            dirty = true;
            if (debounceSaveTimer != null) return;
            debounceSaveTimer = timer.Once(2f, () =>
            {
                debounceSaveTimer = null;
                SaveStore(false);
            });
        }

        private void SaveStore(bool force)
        {
            debounceSaveTimer?.Destroy();
            debounceSaveTimer = null;
            if (dataLoadFailed || data == null || (!dirty && !force)) return;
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
                Text = { Text = timeText, Font = "droidsansmono.ttf", FontSize = 12, Align = TextAnchor.MiddleRight, Color = "0.922 0.859 0.698 0.92" },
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
                Image = { Color = ColorHeader },
                RectTransform =
                {
                    AnchorMin = settings.EntryAnchor,
                    AnchorMax = settings.EntryAnchor,
                    OffsetMin = settings.EntryOffsetMin,
                    OffsetMax = settings.EntryOffsetMax
                }
            }, "Overlay", EntryName);

            // Gruvbox 1px sharp frame + left yellow indicator bar
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorGoldBar },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
            }, EntryName);
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "3 0", OffsetMax = "0 1" }
            }, EntryName);
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "3 -1", OffsetMax = "0 0" }
            }, EntryName);
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "1 0", AnchorMax = "1 1", OffsetMin = "-1 0", OffsetMax = "0 0" }
            }, EntryName);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "servermenu.open" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" },
                Text = { Text = Msg(player, "CornerBtn"), FontSize = 12, Align = TextAnchor.MiddleCenter, Color = ColorTitle }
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
                SendReply(player, Msg(player, "BtnToggled", Msg(player, data.HiddenEntries.Contains(player.userID) ? "Hidden" : "Visible")));
                return;
            }

            if (sub == "clock")
            {
                TogglePlayerClock(player);
                SendReply(player, Msg(player, "ClockToggled", Msg(player, data.HiddenClocks.Contains(player.userID) ? "Off" : "On")));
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
                case "home":
                case "refresh":
                    session.Page = "home";
                    session.SetNotice();
                    break;
                case "shop":
                    if (settings.Shop && GUIShop != null && GUIShop.IsLoaded && permission.UserHasPermission(player.UserIDString, PermissionShop))
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/shop");
                        return;
                    }
                    session.SetNotice("ErrShop");
                    break;
                case "daily":
                    if (settings.Daily && DailyRewards != null && DailyRewards.IsLoaded && DailyRewards.Call("IsServerMenuAvailable") is bool ok && ok)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/daily");
                        return;
                    }
                    session.SetNotice("ErrDaily");
                    break;
                case "events":
                    if (settings.EventGift && DailyRewards != null && DailyRewards.IsLoaded && DailyRewards.Call("IsEventGiftAvailable") is bool evOk && evOk)
                    {
                        CloseMenu(player);
                        DailyRewards.Call("OpenEventGift", player);
                        return;
                    }
                    session.SetNotice("ErrEvents");
                    break;
                case "kits":
                    if (settings.Kits && Kits != null && Kits.IsLoaded)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/kit");
                        return;
                    }
                    session.SetNotice("ErrKits");
                    break;
                case "guide":
                    if (settings.Guide && CatBulletin != null && CatBulletin.IsLoaded)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/info");
                        return;
                    }
                    session.SetNotice("ErrGuide");
                    break;
                case "stats":
                    if (settings.Stats && WipeTitles != null && WipeTitles.IsLoaded)
                    {
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/stats");
                        return;
                    }
                    session.SetNotice("ErrStats");
                    break;
                case "xp":
                    if (settings.Experience && CatExperience != null && CatExperience.IsLoaded)
                    {
                        CloseMenu(player);
                        CatExperience.Call("OpenExperiencePanel", player);
                        return;
                    }
                    session.SetNotice("ErrXp");
                    break;
                case "skill":
                    if (settings.SkillTree && CatSkillTree != null && CatSkillTree.IsLoaded)
                    {
                        CloseMenu(player);
                        CatSkillTree.Call("OpenSkillTreePanel", player);
                        return;
                    }
                    session.SetNotice("ErrSkill");
                    break;
                case "vip":
                    if (settings.Privileges && CatPrivileges != null && CatPrivileges.IsLoaded)
                    {
                        CloseMenu(player);
                        CatPrivileges.Call("OpenPanel", player);
                        return;
                    }
                    session.SetNotice("ErrVip");
                    break;
                case "orders":
                    if (settings.Orders && CatOrders != null && CatOrders.IsLoaded)
                    {
                        CloseMenu(player);
                        CatOrders.Call("OpenOrderPanel", player);
                        return;
                    }
                    session.SetNotice("ErrOrders");
                    break;
                case "gacha":
                    if (settings.Gacha && CatGacha != null && CatGacha.IsLoaded)
                    {
                        CloseMenu(player);
                        CatGacha.Call("OpenPanel", player);
                        return;
                    }
                    session.SetNotice("ErrGacha");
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
                    session.SetNotice("ErrBackpack");
                    break;
                case "teleport":
                case "tprefresh":
                    if (!settings.Teleport || NTeleportation == null || !NTeleportation.IsLoaded)
                    {
                        session.SetNotice("ErrTeleport");
                        break;
                    }
                    BuildTeleportCandidates(player, session);
                    session.Page = "teleport";
                    session.TpPage = 0;
                    session.SetNotice();
                    break;
                case "tpprev":
                    session.TpPage = Math.Max(0, session.TpPage - 1);
                    break;
                case "tpnext":
                    int tpPages = Math.Max(1, (session.TpCandidates.Count + 7) / 8);
                    session.TpPage = Math.Min(tpPages - 1, session.TpPage + 1);
                    break;
                case "homeinput":
                {
                    string rawHome = arg.Args != null && arg.Args.Length > 2
                        ? string.Join(string.Empty, arg.Args, 2, arg.Args.Length - 2)
                        : arg.GetString(2, string.Empty);
                    session.HomeInput = SanitizeHomeName(rawHome);
                    return;
                }
                case "tphome":
                case "tpsethome":
                case "tpremovehome":
                {
                    string cleanHome = SanitizeHomeName(session.HomeInput);
                    string hName = string.IsNullOrEmpty(cleanHome) ? "home" : cleanHome;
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
                        ulong targetId = session.TpCandidates[tpIdx].Key;
                        CloseMenu(player);
                        player.SendConsoleCommand("chat.say", "/tpr " + targetId.ToString(CultureInfo.InvariantCulture));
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
                        session.SetNotice();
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
                        session.SetNotice();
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
                        session.SetNotice();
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
                        session.SetNotice("ErrTransfer");
                        break;
                    }
                    BuildTransferCandidates(player, session);
                    session.Page = "transferList";
                    session.TransferPage = 0;
                    session.SetNotice();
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
                        session.SetNotice();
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
                        session.SetNotice();
                    }
                    else
                    {
                        session.SetNotice("ErrAmount");
                    }
                    break;
                case "transferedit":
                    session.Page = "transferAmount";
                    session.SetNotice();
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
                session.SetNotice("ErrMini");
                return;
            }
            bool ok = PortableMini.Call("SetServerMenuStowTime", player, value) is bool b && b;
            session.SetNotice(ok ? "MiniSaved" : "MiniInvalid");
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

            if (!CanUseTransfer(player) || Economics == null || !Economics.IsLoaded)
            {
                session.SetNotice("TxEconDown");
                return;
            }

            if (HasUnresolvedTransfer(player.userID) || HasUnresolvedTransfer(session.TransferTargetId))
            {
                session.SetNotice("TxPendingAudit");
                return;
            }

            BasePlayer target = BasePlayer.FindByID(session.TransferTargetId);
            if (target == null || !target.IsConnected)
            {
                session.SetNotice("TxOffline");
                return;
            }

            double amountD = (double)session.TransferAmount;
            double senderBefore = GetBalance(player.UserIDString);
            double recipientBefore = GetBalance(target.UserIDString);

            if (senderBefore < amountD)
            {
                session.SetNotice("TxNoCoins");
                return;
            }

            double limit = cachedEconomicsBalanceLimit;
            if (limit > 0 && recipientBefore + amountD > limit)
            {
                session.SetNotice("TxCap");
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
                    ScheduleSave();
                    string amtStr = session.TransferAmount.ToString("0.##", CultureInfo.InvariantCulture);
                    session.SetNotice("TxSent", amtStr, session.TransferTargetName);
                    SendReply(target, Msg(target, "TxReceived", amtStr, player.displayName));
                    return;
                }

                double senderAfter = GetBalance(player.UserIDString);
                double recipientAfter = GetBalance(target.UserIDString);
                if (Math.Abs(senderAfter - senderBefore) < 0.001 && Math.Abs(recipientAfter - recipientBefore) < 0.001)
                {
                    rec.State = "cancelled";
                    ScheduleSave();
                    session.SetNotice("TxDeclined");
                }
                else
                {
                    rec.State = "review";
                    ScheduleSave();
                    session.SetNotice("TxReview");
                }
            }
            catch (Exception ex)
            {
                PrintError("ServerMenu transfer error: " + ex);
                rec.State = "review";
                ScheduleSave();
                session.SetNotice("TxError");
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
            if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount)) return false;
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

            string langCode = ResolveLang(player);
            string cmd = $"servermenu.action {session.Token} ";
            string notice = string.IsNullOrEmpty(session.NoticeKey)
                ? string.Empty
                : Msg(player, session.NoticeKey, session.NoticeArgs);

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

            // Fixed 840x520 centered Gruvbox shell with 1px sharp frame
            const string Frame = PanelName + ".Frame";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-421 -261", OffsetMax = "421 261" }
            }, PanelName, Frame);

            const string Win = PanelName + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = ColorBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, Frame, Win);

            // Top accent line (2px) & header bar (54px)
            AddBox(ui, Win, ColorHeader, 0, 0, 840, 54);
            AddBox(ui, Win, ColorGoldBar, 0, 0, 840, 2);
            AddBox(ui, Win, ColorLine, 0, 54, 840, 1);

            AddText(ui, Win, Msg(player, "Title"), 18, 22, 11, 640, 32, TextAnchor.MiddleLeft, ColorTitle);

            // Header controls: Refresh + Close
            int syncWidth = langCode == "ru" ? 82 : 52;
            AddBtn(ui, Win, Msg(player, "Sync"), cmd + "refresh", 784 - syncWidth, 13, syncWidth, 28, ColorBtn, ColorText, 12);
            AddBtn(ui, Win, "×", cmd + "close", 790, 13, 32, 28, ColorRedSoft, ColorRedText, 16);

            if (session.Page == "home")
            {
                RenderHomePage(ui, Win, player, cmd);
            }
            else if (session.Page == "teleport")
            {
                RenderTeleportPage(ui, Win, player, session, cmd);
            }
            else if (session.Page == "confirm")
            {
                RenderMiniConfirmPage(ui, Win, player, cmd);
            }
            else if (session.Page == "settings")
            {
                RenderMiniSettingsPage(ui, Win, player, session, cmd);
            }
            else if (session.Page == "transferList")
            {
                RenderTransferListPage(ui, Win, player, session, cmd);
            }
            else if (session.Page == "transferAmount")
            {
                RenderTransferAmountPage(ui, Win, player, session, cmd);
            }
            else if (session.Page == "transferConfirm")
            {
                RenderTransferConfirmPage(ui, Win, player, session, cmd);
            }
            else if (session.Page == "transferResult")
            {
                AddBox(ui, Win, ColorCard, 170, 160, 500, 190);
                AddBox(ui, Win, ColorGoldBar, 170, 160, 500, 2);
                AddText(ui, Win, notice, 15, 186, 188, 468, 82, TextAnchor.MiddleCenter, ColorTitle);
                AddBtn(ui, Win, Msg(player, "BackHome"), cmd + "home", 345, 290, 150, 36, ColorGreen, ColorGreenText, 13);
            }

            // Bottom status / notice bar (34px)
            AddBox(ui, Win, ColorWell, 0, 486, 840, 34);
            AddBox(ui, Win, ColorLine, 0, 485, 840, 1);
            bool showNotice = !string.IsNullOrEmpty(notice) && session.Page != "transferResult";
            string foot = showNotice ? notice : Msg(player, "FooterHint");
            AddText(ui, Win, foot, 11, 22, 491, 796, 24, TextAnchor.MiddleLeft,
                showNotice ? ColorNotice : ColorMuted);

            CuiHelper.AddUi(player, ui);
        }

        private void RenderHomePage(CuiElementContainer ui, string win, BasePlayer player, string cmd)
        {
            // Row 1: 3 KPI stat cards (y=68, h=62)
            // KPI 1: Balance + Transfer
            AddBox(ui, win, ColorCard, 20, 68, 344, 62);
            AddBox(ui, win, ColorGoldBar, 20, 68, 3, 62);
            AddText(ui, win, Msg(player, "KpiCoins"), 10, 34, 75, 160, 16, TextAnchor.MiddleLeft, ColorMuted);
            string balValue = "--";
            if (settings.Balance && Economics != null && Economics.IsLoaded)
            {
                double floored = Math.Floor(GetBalance(player.UserIDString));
                balValue = ResolveLang(player) == "ru"
                    ? floored.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ')
                    : floored.ToString("N0", CultureInfo.InvariantCulture);
            }
            AddText(ui, win, balValue, 20, 34, 93, 210, 28, TextAnchor.MiddleLeft, ColorGoldText);
            if (CanUseTransfer(player))
            {
                AddBtn(ui, win, Msg(player, "Send"), cmd + "transfer", 268, 82, 82, 34, ColorGold, ColorGoldText, 12);
            }

            // KPI 2: Players Online / Offline
            AddBox(ui, win, ColorCard, 376, 68, 210, 62);
            AddBox(ui, win, ColorGreen, 376, 68, 3, 62);
            int online = CountOnlinePlayers();
            int offline = Math.Max(0, knownAccounts.Count - online);
            AddText(ui, win, Msg(player, "KpiPop"), 10, 390, 75, 180, 16, TextAnchor.MiddleLeft, ColorMuted);
            AddText(ui, win, Msg(player, "PopFmt", online, offline),
                ResolveLang(player) == "ru" ? 13 : 15, 390, 94, 184, 26, TextAnchor.MiddleLeft, ColorTitle);

            // KPI 3: Server Time + Clock HUD Toggle
            AddBox(ui, win, ColorCard, 598, 68, 222, 62);
            AddBox(ui, win, ColorBlue, 598, 68, 3, 62);
            AddText(ui, win, Msg(player, "KpiTime"), 10, 612, 75, 110, 16, TextAnchor.MiddleLeft, ColorMuted);
            AddText(ui, win, FormatGameClock(), 18, 612, 94, 100, 26, TextAnchor.MiddleLeft, ColorTitle);
            bool clockOn = settings.ShowClock && !data.HiddenClocks.Contains(player.userID);
            AddBtn(ui, win, Msg(player, clockOn ? "HudOn" : "HudOff"),
                cmd + "clock", 726, 82, 80, 34, clockOn ? ColorBlue : ColorBtnMuted, clockOn ? ColorBlueText : ColorMuted, 11);

            // Row 2: 3 Equal Action Columns (y=144, h=328, w=258 each, gap=13)
            // Column 1: Shop, Perks & Storage
            int c1 = 20;
            AddBox(ui, win, ColorCard, c1, 144, 258, 328);
            AddBox(ui, win, ColorGreen, c1, 144, 258, 3);
            AddText(ui, win, Msg(player, "ColShop"), 12, c1 + 14, 156, 230, 22, TextAnchor.MiddleLeft, ColorTitle);
            AddBox(ui, win, ColorLine, c1 + 14, 182, 230, 1);

            AddBtn(ui, win, Msg(player, "BtnShop"), cmd + "shop", c1 + 14, 196, 230, 38, ColorGreen, ColorGreenText, 13);
            bool ordersReady = settings.Orders && CatOrders != null && CatOrders.IsLoaded;
            bool gachaReady = settings.Gacha && CatGacha != null && CatGacha.IsLoaded;
            AddBtn(ui, win, Msg(player, "BtnOrders"), cmd + "orders", c1 + 14, 242, 111, 38,
                ordersReady ? ColorGold : ColorBtnMuted, ordersReady ? ColorGoldText : ColorMuted, 12);
            AddBtn(ui, win, Msg(player, "BtnGacha"), cmd + "gacha", c1 + 133, 242, 111, 38,
                gachaReady ? ColorGold : ColorBtnMuted, gachaReady ? ColorGoldText : ColorMuted, 12);
            AddBtn(ui, win, Msg(player, "BtnDaily"), cmd + "daily", c1 + 14, 288, 111, 36, ColorBtn, ColorTitle, 13);
            AddBtn(ui, win, Msg(player, "BtnKits"), cmd + "kits", c1 + 133, 288, 111, 36, ColorBtn, ColorTitle, 13);

            int giftCount = settings.EventGift && DailyRewards != null && DailyRewards.IsLoaded && DailyRewards.Call("GetEventGiftCount", player) is int gc ? gc : 0;
            string evLabel = giftCount > 0 ? Msg(player, "BtnEventsCount", giftCount) : Msg(player, "BtnEvents");
            AddBtn(ui, win, evLabel, cmd + "events", c1 + 14, 332, 230, 36, giftCount > 0 ? ColorRed : ColorBtn, giftCount > 0 ? ColorRedText : ColorTitle, 13);

            bool bpReady = settings.Backpack && Backpacks != null && Backpacks.IsLoaded;
            AddBtn(ui, win, Msg(player, "BtnBackpack"), cmd + "backpack", c1 + 14, 376, 230, 38,
                bpReady ? ColorBtn : ColorBtnMuted, bpReady ? ColorTitle : ColorMuted, 13);
            AddText(ui, win, Msg(player, "KeepLootHint"),
                11, c1 + 14, 422, 230, 40, TextAnchor.MiddleLeft, ColorMuted);

            // Column 2: Teleport & Personal Flight
            int c2 = 291;
            AddBox(ui, win, ColorCard, c2, 144, 258, 328);
            AddBox(ui, win, ColorBlue, c2, 144, 258, 3);
            AddText(ui, win, Msg(player, "ColTp"), 12, c2 + 14, 156, 230, 22, TextAnchor.MiddleLeft, ColorTitle);
            AddBox(ui, win, ColorLine, c2 + 14, 182, 230, 1);

            bool tpReady = settings.Teleport && NTeleportation != null && NTeleportation.IsLoaded;
            AddBtn(ui, win, Msg(player, "BtnTpHub"), cmd + "teleport", c2 + 14, 196, 230, 44,
                tpReady ? ColorBlue : ColorBtnMuted, tpReady ? ColorBlueText : ColorMuted, 13);
            AddBtn(ui, win, Msg(player, "BtnTpa"), cmd + "tpa", c2 + 14, 250, 111, 36,
                tpReady ? ColorGreen : ColorBtnMuted, tpReady ? ColorGreenText : ColorMuted, 12);
            AddBtn(ui, win, Msg(player, "BtnTpb"), cmd + "tpb", c2 + 133, 250, 111, 36,
                tpReady ? ColorBtn : ColorBtnMuted, tpReady ? ColorText : ColorMuted, 12);

            AddBox(ui, win, ColorLine, c2 + 14, 300, 230, 1);
            AddBtn(ui, win, Msg(player, "BtnMini"), cmd + "miniconfirm", c2 + 14, 314, 230, 44, ColorGold, ColorGoldText, 13);
            AddBtn(ui, win, Msg(player, "BtnMiniSet"), cmd + "minisettings", c2 + 14, 368, 230, 38, ColorBtn, ColorText, 12);
            AddText(ui, win, Msg(player, "QuickTpHint"),
                11, c2 + 14, 418, 230, 36, TextAnchor.MiddleLeft, ColorMuted);

            // Column 3: Profile, Titles & Handbook
            int c3 = 562;
            AddBox(ui, win, ColorCard, c3, 144, 258, 328);
            AddBox(ui, win, ColorGoldBar, c3, 144, 258, 3);
            AddText(ui, win, Msg(player, "ColProfile"), 12, c3 + 14, 156, 230, 22, TextAnchor.MiddleLeft, ColorTitle);
            AddBox(ui, win, ColorLine, c3 + 14, 182, 230, 1);

            bool statsReady = settings.Stats && WipeTitles != null && WipeTitles.IsLoaded;
            AddBtn(ui, win, Msg(player, "BtnStats"), cmd + "stats", c3 + 14, 196, 230, 40,
                statsReady ? ColorGold : ColorBtnMuted, statsReady ? ColorGoldText : ColorMuted, 13);
            AddBtn(ui, win, Msg(player, "BtnGuide"), cmd + "guide", c3 + 14, 244, 230, 40, ColorBtn, ColorTitle, 13);

            bool xpReady = settings.Experience && CatExperience != null && CatExperience.IsLoaded;
            bool skReady = settings.SkillTree && CatSkillTree != null && CatSkillTree.IsLoaded;
            bool vipReady = settings.Privileges && CatPrivileges != null && CatPrivileges.IsLoaded;
            AddBtn(ui, win, Msg(player, "BtnXp"), cmd + "xp", c3 + 14, 290, 111, 38,
                xpReady ? ColorGreen : ColorBtnMuted, xpReady ? ColorGreenText : ColorMuted, 12);
            AddBtn(ui, win, Msg(player, "BtnSkill"), cmd + "skill", c3 + 133, 290, 111, 38,
                skReady ? ColorBlue : ColorBtnMuted, skReady ? ColorBlueText : ColorMuted, 12);
            AddBtn(ui, win, Msg(player, "BtnVip"), cmd + "vip", c3 + 14, 336, 230, 38,
                vipReady ? ColorGold : ColorBtnMuted, vipReady ? ColorGoldText : ColorMuted, 13);

            // Recessed info box filling the lower section cleanly
            AddBox(ui, win, ColorWell, c3 + 14, 382, 230, 74);
            AddText(ui, win, Msg(player, "QuickCmdTitle"), 11, c3 + 26, 388, 206, 16, TextAnchor.MiddleLeft, ColorGoldText);
            AddText(ui, win, Msg(player, "QuickCmdBody"), 11, c3 + 26, 406, 206, 46, TextAnchor.UpperLeft, ColorText);
        }

        private void RenderTeleportPage(CuiElementContainer ui, string win, BasePlayer player, MenuSession session, string cmd)
        {
            // Sub-header breadcrumb
            AddBtn(ui, win, Msg(player, "BackHomeShort"), cmd + "home", 20, 68, 104, 30, ColorBtn, ColorText, 12);
            AddText(ui, win, Msg(player, "TpTitle"), 15, 138, 68, 460, 30, TextAnchor.MiddleLeft, ColorTitle);
            AddBtn(ui, win, Msg(player, "Refresh"), cmd + "tprefresh", 726, 68, 94, 30, ColorBtn, ColorText, 12);

            // Left panel: Homes & Quick Actions (w=320)
            AddBox(ui, win, ColorCard, 20, 112, 320, 360);
            AddBox(ui, win, ColorBlue, 20, 112, 320, 3);
            AddText(ui, win, Msg(player, "SavedHomes"), 13, 36, 126, 288, 22, TextAnchor.MiddleLeft, ColorTitle);
            AddText(ui, win, Msg(player, "HomeNameHint"), 11, 36, 152, 288, 18, TextAnchor.MiddleLeft, ColorMuted);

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

            AddBtn(ui, win, Msg(player, "BtnTpHome"), cmd + "tphome", 36, 224, 288, 40, ColorGreen, ColorGreenText, 13);
            AddBtn(ui, win, Msg(player, "BtnSetHome"), cmd + "tpsethome", 36, 274, 140, 36, ColorBlue, ColorBlueText, 12);
            AddBtn(ui, win, Msg(player, "BtnRemHome"), cmd + "tpremovehome", 184, 274, 140, 36, ColorRedSoft, ColorRedText, 12);
            AddBtn(ui, win, Msg(player, "BtnListHomes"), cmd + "tplisthomes", 36, 320, 288, 34, ColorBtn, ColorText, 12);

            AddBox(ui, win, ColorLine, 36, 368, 288, 1);
            AddText(ui, win, Msg(player, "QuickActions"), 11, 36, 378, 288, 18, TextAnchor.MiddleLeft, ColorMuted);
            AddBtn(ui, win, Msg(player, "Accept"), cmd + "tpa", 36, 402, 92, 36, ColorGreen, ColorGreenText, 12);
            AddBtn(ui, win, Msg(player, "CancelTeleport"), cmd + "tpc", 134, 402, 92, 36, ColorRedSoft, ColorRedText, 12);
            AddBtn(ui, win, Msg(player, "Back"), cmd + "tpb", 232, 402, 92, 36, ColorBtn, ColorText, 12);

            // Right panel: Online players TPR (w=468)
            AddBox(ui, win, ColorCard, 352, 112, 468, 360);
            AddBox(ui, win, ColorGoldBar, 352, 112, 468, 3);
            AddText(ui, win, Msg(player, "TprHeader"), 13, 368, 126, 436, 22, TextAnchor.MiddleLeft, ColorTitle);

            int pages = Math.Max(1, (session.TpCandidates.Count + 7) / 8);
            session.TpPage = Mathf.Clamp(session.TpPage, 0, pages - 1);
            int start = session.TpPage * 8;

            if (session.TpCandidates.Count == 0)
            {
                AddText(ui, win, Msg(player, "NoOtherPlayers"), 14, 368, 240, 436, 40, TextAnchor.MiddleCenter, ColorMuted);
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

            AddBtn(ui, win, Msg(player, "Prev"), cmd + "tpprev", 368, 422, 96, 32, ColorBtn, ColorText, 12);
            AddText(ui, win, $"{session.TpPage + 1} / {pages}", 12, 474, 422, 224, 32, TextAnchor.MiddleCenter, ColorMuted);
            AddBtn(ui, win, Msg(player, "Next"), cmd + "tpnext", 708, 422, 96, 32, ColorBtn, ColorText, 12);
        }

        private void RenderMiniConfirmPage(CuiElementContainer ui, string win, BasePlayer player, string cmd)
        {
            AddBox(ui, win, ColorCard, 150, 148, 540, 226);
            AddBox(ui, win, ColorGoldBar, 150, 148, 540, 3);
            AddText(ui, win, Msg(player, "MiniConfirmTitle"), 16, 174, 168, 492, 28, TextAnchor.MiddleCenter, ColorGoldText);

            AddText(ui, win, Msg(player, "MiniConfirmBody"), 14, 174, 210, 492, 76, TextAnchor.MiddleCenter, ColorText);
            AddBtn(ui, win, Msg(player, "BtnConfirmMini"), cmd + "minirun", 230, 308, 175, 42, ColorGreen, ColorGreenText, 14);
            AddBtn(ui, win, Msg(player, "Cancel"), cmd + "home", 435, 308, 175, 42, ColorBtn, ColorText, 14);
        }

        private void RenderMiniSettingsPage(CuiElementContainer ui, string win, BasePlayer player, MenuSession session, string cmd)
        {
            AddBtn(ui, win, Msg(player, "BackHomeShort"), cmd + "home", 20, 68, 104, 30, ColorBtn, ColorText, 12);
            AddText(ui, win, Msg(player, "MiniSetTitle"), 15, 138, 68, 500, 30, TextAnchor.MiddleLeft, ColorTitle);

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
                Msg(player, "MiniCurrent", current, isDef ? Msg(player, "DefaultTag") : string.Empty),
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

            AddBtn(ui, win, Msg(player, "Save"), cmd + "minisave", 452, 204, 114, 40, ColorGreen, ColorGreenText, 13);
            AddBtn(ui, win, Msg(player, "Default"), cmd + "minireset", 576, 204, 114, 40, ColorBtn, ColorText, 13);

            AddText(ui, win, Msg(player, "QuickPresets"), 12, 148, 266, 544, 20, TextAnchor.MiddleLeft, ColorMuted);
            string[] presets = { "60", "180", "300", "600" };
            string secSuffix = Msg(player, "SecSuffix");
            for (int i = 0; i < presets.Length; i++)
            {
                AddBtn(ui, win, presets[i] + secSuffix, cmd + "minipreset " + presets[i], 148 + i * 138, 294, 126, 36, ColorBtn, ColorTitle, 12);
            }
        }

        private void RenderTransferListPage(CuiElementContainer ui, string win, BasePlayer player, MenuSession session, string cmd)
        {
            AddBtn(ui, win, Msg(player, "BackHomeShort"), cmd + "home", 20, 68, 104, 30, ColorBtn, ColorText, 12);
            AddText(ui, win, Msg(player, "TxListTitle"), 15, 138, 68, 560, 30, TextAnchor.MiddleLeft, ColorTitle);
            AddBtn(ui, win, Msg(player, "Refresh"), cmd + "transferrefresh", 726, 68, 94, 30, ColorBtn, ColorText, 12);

            AddBox(ui, win, ColorCard, 20, 112, 800, 360);
            AddBox(ui, win, ColorGoldBar, 20, 112, 800, 3);

            int pages = Math.Max(1, (session.TransferCandidates.Count + 5) / 6);
            session.TransferPage = Mathf.Clamp(session.TransferPage, 0, pages - 1);
            int start = session.TransferPage * 6;

            if (session.TransferCandidates.Count == 0)
            {
                AddText(ui, win, Msg(player, "NoOtherPlayers"), 15, 40, 240, 760, 40, TextAnchor.MiddleCenter, ColorMuted);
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

            AddBtn(ui, win, Msg(player, "Prev"), cmd + "transferprev", 42, 418, 120, 34, ColorBtn, ColorText, 12);
            AddText(ui, win, $"{session.TransferPage + 1} / {pages}", 13, 180, 418, 480, 34, TextAnchor.MiddleCenter, ColorMuted);
            AddBtn(ui, win, Msg(player, "Next"), cmd + "transfernext", 678, 418, 120, 34, ColorBtn, ColorText, 12);
        }

        private void RenderTransferAmountPage(CuiElementContainer ui, string win, BasePlayer player, MenuSession session, string cmd)
        {
            AddBtn(ui, win, Msg(player, "BackRecipients"), cmd + "transfer", 20, 68, 124, 30, ColorBtn, ColorText, 12);
            AddText(ui, win, Msg(player, "RecipientFmt", session.TransferTargetName), 16, 158, 68, 662, 30, TextAnchor.MiddleLeft, ColorGoldText);

            AddBox(ui, win, ColorCard, 120, 134, 600, 276);
            AddBox(ui, win, ColorGoldBar, 120, 134, 600, 3);
            AddText(ui, win, Msg(player, "TxAmountHint"), 13, 148, 158, 544, 24, TextAnchor.MiddleLeft, ColorText);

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

            AddBtn(ui, win, Msg(player, "Review"), cmd + "transferreview", 522, 196, 170, 42, ColorGreen, ColorGreenText, 14);

            AddText(ui, win, Msg(player, "QuickFill"), 12, 148, 260, 544, 20, TextAnchor.MiddleLeft, ColorMuted);
            string[] presets = { "100", "500", "1000", "5000" };
            for (int i = 0; i < presets.Length; i++)
            {
                AddBtn(ui, win, presets[i], cmd + "amountpreset " + presets[i], 148 + i * 138, 288, 126, 36, ColorBtn, ColorGoldText, 13);
            }

            AddBtn(ui, win, Msg(player, "Home"), cmd + "home", 148, 352, 140, 36, ColorBtn, ColorText, 12);
        }

        private void RenderTransferConfirmPage(CuiElementContainer ui, string win, BasePlayer player, MenuSession session, string cmd)
        {
            AddBox(ui, win, ColorCard, 140, 142, 560, 236);
            AddBox(ui, win, ColorGoldBar, 140, 142, 560, 3);
            AddText(ui, win, Msg(player, "TxConfirmTitle"), 16, 168, 164, 504, 28, TextAnchor.MiddleCenter, ColorGoldText);

            string summary = Msg(player, "TxConfirmBody",
                session.TransferAmount.ToString("0.##", CultureInfo.InvariantCulture),
                session.TransferTargetName);
            AddText(ui, win, summary, 15, 168, 206, 504, 76, TextAnchor.MiddleCenter, ColorText);

            AddBtn(ui, win, Msg(player, "ConfirmSend"), cmd + "transferexecute", 184, 306, 180, 42, ColorGreen, ColorGreenText, 14);
            AddBtn(ui, win, Msg(player, "EditAmount"), cmd + "transferedit", 380, 306, 130, 42, ColorBtn, ColorText, 13);
            AddBtn(ui, win, Msg(player, "Cancel"), cmd + "home", 526, 306, 130, 42, ColorRedSoft, ColorRedText, 13);
        }

        // Top-left pixel coordinate helpers inside the 840x520 window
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

        private static string SanitizeHomeName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var sb = new System.Text.StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (!char.IsWhiteSpace(c) && !char.IsControl(c))
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private bool CanUseTransfer(BasePlayer player)
        {
            return !dataLoadFailed
                && settings.Transfer
                && Economics != null && Economics.IsLoaded
                && player != null && permission.UserHasPermission(player.UserIDString, PermissionTransfer);
        }

        private double GetBalance(string userId)
        {
            object res = Economics?.Call("Balance", userId);
            return res != null ? Convert.ToDouble(res, CultureInfo.InvariantCulture) : 0.0;
        }

        private void RefreshEconomicsBalanceLimit()
        {
            cachedEconomicsBalanceLimit = ReadEconomicsBalanceLimit();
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
