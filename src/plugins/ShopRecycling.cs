using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("ShopRecycling", "OWALabuy", "1.0.0")]
    [Description("Main-inventory combat loot recycling and safe GUIShop single-item selling.")]
    public sealed class ShopRecycling : RustPlugin
    {
        private const string ButtonUi = "ShopRecycling.InventoryButton";
        private const string PreviewUi = "ShopRecycling.Preview";

        [PluginReference]
        private Plugin GUIShop;

        [PluginReference]
        private Plugin Economics;

        private PluginConfig settings;
        private readonly HashSet<string> defaultSellSet = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, PreviewState> previews = new Dictionary<ulong, PreviewState>();
        private readonly Dictionary<ulong, string> buttonViewers = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> pendingRefreshes = new HashSet<ulong>();
        private readonly HashSet<ulong> busyPlayers = new HashSet<ulong>();
        private Timer refreshTimer;
        private bool unloading;

        #region Config & Models

        private sealed class ButtonConfig
        {
            public bool Enabled = true;
            public float RefreshSeconds = 1.0f;
            public string AnchorMin = "1 1";
            public string AnchorMax = "1 1";
            public string OffsetMin = "-190 -100";
            public string OffsetMax = "-30 -65";
            public string Color = "0.090 0.094 0.098 0.98";
            public int FontSize = 16;
        }

        private sealed class PluginConfig
        {
            public bool Enabled;
            public string Permission = "guishop.use";
            public string ChatCommand = "clearbag";
            public bool ScalePriceByCondition = true;
            public bool AllowNamedOrSkinnedCleanup = false;
            public int PreviewSeconds = 60;
            public List<string> DefaultSellShortnames = new List<string>();
            public ButtonConfig InventoryButton = new ButtonConfig();
        }

        private sealed class SaleLine
        {
            public Item Item;
            public ItemContainer SourceContainer;
            public int OriginalPosition;
            public int OriginalAmount;
            public int Amount;
            public string Shortname;
            public string DisplayName;
            public double UnitPrice;
            public int PreservationSlots;
            public bool FullConsume => Amount == OriginalAmount;
        }

        private sealed class PreviewState
        {
            public string Token;
            public string Fingerprint;
            public double Total;
            public DateTime ExpiresUtc;
        }

        private sealed class DetachedItemRecord
        {
            public Item Item;
            public ItemContainer SourceContainer;
            public int Position;
        }

        protected override void LoadDefaultConfig()
        {
            settings = new PluginConfig();
            Config.WriteObject(settings, true);
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<PluginConfig>();
                if (!ValidateConfig(settings))
                {
                    PrintError("Invalid ShopRecycling configuration; recycling disabled.");
                    settings = new PluginConfig { Enabled = false };
                }
            }
            catch (Exception ex)
            {
                PrintError("Failed to read ShopRecycling configuration; recycling disabled: " + ex.Message);
                settings = new PluginConfig { Enabled = false };
            }

            defaultSellSet.Clear();
            foreach (string shortname in settings.DefaultSellShortnames)
            {
                if (!string.IsNullOrWhiteSpace(shortname))
                {
                    defaultSellSet.Add(shortname.Trim());
                }
            }
        }

        private static bool ValidateConfig(PluginConfig cfg)
        {
            if (cfg == null || cfg.DefaultSellShortnames == null || cfg.InventoryButton == null)
            {
                return false;
            }
            if (string.IsNullOrWhiteSpace(cfg.Permission) || string.IsNullOrWhiteSpace(cfg.ChatCommand))
            {
                return false;
            }
            if (cfg.PreviewSeconds < 1 || cfg.InventoryButton.FontSize < 1)
            {
                return false;
            }
            float refresh = cfg.InventoryButton.RefreshSeconds;
            if (float.IsNaN(refresh) || float.IsInfinity(refresh) || refresh < 0.25f)
            {
                return false;
            }
            return true;
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["InventoryButton"] = "Quick-Sell",
                ["Unavailable"] = "Main inventory unavailable.",
                ["ServiceUnavailable"] = "Quick-Sell unavailable. Try again shortly.",
                ["NoPermission"] = "No permission to use Quick-Sell.",
                ["Busy"] = "Processing sale — please wait.",
                ["Empty"] = "No sellable loot in your main inventory (minimum 0.01 Cat Coins).",
                ["SpaceSkipped"] = "Modded guns were skipped — free up main inventory slots for their attachments and ammo.",
                ["PreviewTitle"] = "Quick-Sell Preview (Main Inventory Only)",
                ["PreviewLine"] = "{0} x{1}   {2} Cat Coins",
                ["PreviewTotal"] = "Total: {0} Cat Coins",
                ["PreviewSkipped"] = "{0} modded gun(s) skipped — free inventory space for attachments/ammo",
                ["Confirm"] = "Sell for {0} Cat Coins",
                ["Cancel"] = "Cancel",
                ["QuoteFailed"] = "Preview failed. Nothing was sold.",
                ["Expired"] = "Preview expired. Open Quick-Sell again.",
                ["Changed"] = "Inventory or prices changed. Check the updated preview.",
                ["Success"] = "Cashed out for {0} Cat Coins.",
                ["PositiveQuantity"] = "Enter a quantity of at least 1.",
                ["InventoryRules"] = "Quick-Sell unavailable. Try again shortly.",
                ["NotEnough"] = "Not enough eligible items to sell.",
                ["SpaceRequired"] = "Free up main inventory space for weapon attachments and ammo first.",
                ["CreditSuccess"] = "Sold for {0} Cat Coins.",
                ["InvalidAmount"] = "Sale cancelled (items kept). Contact staff.",
                ["BelowCent"] = "Total must be at least 0.01 Cat Coins. Sell a larger stack.",
                ["BalanceUnavailable"] = "Wallet unavailable. Items kept.",
                ["BalanceOverflow"] = "Wallet cap reached. Items kept.",
                ["BalanceCap"] = "Wallet cap reached. Items kept.",
                ["DepositFailed"] = "Payout failed. All items kept.",
                ["UnsupportedItem"] = "These items can't be sold here."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["InventoryButton"] = "一键清包",
                ["Unavailable"] = "主背包暂不可用。",
                ["ServiceUnavailable"] = "一键清包暂不可用，稍后再试。",
                ["NoPermission"] = "你没有使用一键清包的权限。",
                ["Busy"] = "正在结算，稍等。",
                ["Empty"] = "主背包里没有可卖战利品（或总价不足 0.01 猫币）。",
                ["SpaceSkipped"] = "带配件的枪因主背包空间不足已保留。",
                ["PreviewTitle"] = "一键清包预览（仅主背包）",
                ["PreviewLine"] = "{0} ×{1}   {2} 猫币",
                ["PreviewTotal"] = "合计 {0} 猫币",
                ["PreviewSkipped"] = "{0} 把带配件的枪因缺空格保留",
                ["Confirm"] = "确认变现 {0} 猫币",
                ["Cancel"] = "取消",
                ["QuoteFailed"] = "预览失败，物品未动。",
                ["Expired"] = "预览已过期，重新点一次。",
                ["Changed"] = "背包或报价刚变动，请看新预览。",
                ["Success"] = "清包完成，入账 {0} 猫币。",
                ["PositiveQuantity"] = "数量必须大于 0。",
                ["InventoryRules"] = "回收暂不可用，稍后再试。",
                ["NotEnough"] = "可卖数量不够。",
                ["SpaceRequired"] = "主背包没空位装拆下的配件和子弹，先腾几格。",
                ["CreditSuccess"] = "卖出入账 {0} 猫币。",
                ["InvalidAmount"] = "回收异常，物品未动，请联系管理员。",
                ["BelowCent"] = "总价不足 0.01 猫币，多卖点吧。",
                ["BalanceUnavailable"] = "查不到余额，物品未动。",
                ["BalanceOverflow"] = "猫币已达上限，物品未动。",
                ["BalanceCap"] = "猫币已达上限，物品未动。",
                ["DepositFailed"] = "入账失败，物品已退回。",
                ["UnsupportedItem"] = "这件物品不能在这儿回收。"
            };

            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["InventoryButton"] = "Быстрая продажа",
                ["Unavailable"] = "Основной инвентарь недоступен.",
                ["ServiceUnavailable"] = "Продажа временно недоступна. Попробуйте позже.",
                ["NoPermission"] = "Нет прав на быструю продажу.",
                ["Busy"] = "Идёт расчёт. Подождите.",
                ["Empty"] = "В основном инвентаре нечего продать или сумма меньше 0,01 Котокоина.",
                ["SpaceSkipped"] = "Оружие осталось у вас. Освободите место в основном инвентаре для обвесов и патронов.",
                ["PreviewTitle"] = "Быстрая продажа · Только основной инвентарь",
                ["PreviewLine"] = "{0} ×{1}   Котокоины: {2}",
                ["PreviewTotal"] = "Итого в Котокоинах: {0}",
                ["PreviewSkipped"] = "Пропущено единиц оружия: {0}. Освободите место для обвесов и патронов.",
                ["Confirm"] = "Продать за {0}",
                ["Cancel"] = "Отмена",
                ["QuoteFailed"] = "Ошибка при продаже. Проверьте инвентарь и баланс. Если что-то не так, обратитесь к администрации.",
                ["Expired"] = "Расчёт устарел. Откройте быструю продажу заново.",
                ["Changed"] = "Инвентарь или цены изменились. Проверьте новый расчёт.",
                ["Success"] = "Быстрая продажа завершена. Зачислено Котокоинов: {0}.",
                ["PositiveQuantity"] = "Количество должно быть больше нуля.",
                ["InventoryRules"] = "Продажа временно недоступна. Попробуйте позже.",
                ["NotEnough"] = "Недостаточно подходящих предметов для продажи.",
                ["SpaceRequired"] = "Освободите место в основном инвентаре для обвесов и патронов.",
                ["CreditSuccess"] = "Продано. Зачислено Котокоинов: {0}.",
                ["InvalidAmount"] = "Продажа отменена (предметы сохранены). Обратитесь к администрации.",
                ["BelowCent"] = "Сумма меньше 0,01 Котокоина. Продайте больше за один раз.",
                ["BalanceUnavailable"] = "Не удалось проверить баланс. Предметы остались у вас.",
                ["BalanceOverflow"] = "Сумма слишком велика для зачисления. Предметы остались у вас.",
                ["BalanceCap"] = "Будет превышен лимит баланса. Сначала потратьте часть Котокоинов.",
                ["DepositFailed"] = "Не удалось зачислить Котокоины. Предметы возвращены.",
                ["UnsupportedItem"] = "Эти предметы здесь продать нельзя."
            };

            lang.RegisterMessages(ru, this, "ru");
        }

        private string PlayerLanguage(BasePlayer player)
        {
            string code = player == null ? "en" : lang.GetLanguage(player.UserIDString) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return code == "zh" ? "zh" : "zh-CN";
            return code;
        }

        private CultureInfo DisplayCulture(BasePlayer player) =>
            PlayerLanguage(player) == "ru" ? CultureInfo.GetCultureInfo("ru-RU") : CultureInfo.InvariantCulture;

        private string Msg(string key, BasePlayer player, params object[] args)
        {
            string format = lang.GetMessageByLanguage(key, this, PlayerLanguage(player));
            if (args == null || args.Length == 0)
            {
                return format;
            }
            return string.Format(CultureInfo.InvariantCulture, format, args);
        }

        #endregion

        #region Lifecycle & Hooks

        private void Init()
        {
            unloading = false;
            if (!string.IsNullOrWhiteSpace(settings?.ChatCommand))
            {
                cmd.AddChatCommand(settings.ChatCommand, this, nameof(CmdClearBag));
            }
        }

        private void OnServerInitialized()
        {
            RefreshAllButtons();
        }

        private void Unload()
        {
            unloading = true;
            refreshTimer?.Destroy();
            refreshTimer = null;
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null) continue;
                CuiHelper.DestroyUi(player, PreviewUi);
                CuiHelper.DestroyUi(player, ButtonUi);
            }
            previews.Clear();
            buttonViewers.Clear();
            pendingRefreshes.Clear();
            busyPlayers.Clear();
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc) return;
            QueueButtonRefresh(player.userID);
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            previews.Remove(player.userID);
            buttonViewers.Remove(player.userID);
            pendingRefreshes.Remove(player.userID);
            busyPlayers.Remove(player.userID);
            CuiHelper.DestroyUi(player, PreviewUi);
            CuiHelper.DestroyUi(player, ButtonUi);
        }

        private void OnItemAddedToContainer(ItemContainer container, Item item)
        {
            BasePlayer owner = container?.playerOwner;
            if (owner == null || owner.IsNpc || container != owner.inventory?.containerMain) return;
            QueueButtonRefresh(owner.userID);
        }

        private void OnItemRemovedFromContainer(ItemContainer container, Item item)
        {
            BasePlayer owner = container?.playerOwner;
            if (owner == null || owner.IsNpc || container != owner.inventory?.containerMain) return;
            QueueButtonRefresh(owner.userID);
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin == null) return;
            if (plugin.Name == "GUIShop" || plugin.Name == "Economics")
            {
                NextTick(RefreshAllButtons);
            }
        }

        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin == null) return;
            if (plugin.Name == "GUIShop" || plugin.Name == "Economics")
            {
                HideAllButtons();
            }
        }

        private void OnUserPermissionGranted(string id, string perm)
        {
            if (perm == settings?.Permission && ulong.TryParse(id, out ulong userId))
            {
                QueueButtonRefresh(userId);
            }
        }

        private void OnUserPermissionRevoked(string id, string perm)
        {
            if (perm == settings?.Permission && ulong.TryParse(id, out ulong userId))
            {
                QueueButtonRefresh(userId);
            }
        }

        private void OnGroupPermissionGranted(string group, string perm)
        {
            if (perm == settings?.Permission) NextTick(RefreshAllButtons);
        }

        private void OnGroupPermissionRevoked(string group, string perm)
        {
            if (perm == settings?.Permission) NextTick(RefreshAllButtons);
        }

        #endregion

        #region Public API (GUIShop Integration)

        // Called by GUIShop for items in SafeRecyclingItems / RequireExactIdentity.
        [HookMethod("SellSingle")]
        private string SellSingle(BasePlayer player, string shopKey, string itemKey, int amount)
        {
            string accessError = CheckPlayer(player);
            if (accessError != null) return accessError;
            if (amount <= 0) return Msg("PositiveQuantity", player);

            var containers = GUIShop.Call("GetRecyclingContainers", player) as List<ItemContainer>;
            if (containers == null || containers.Count == 0)
            {
                return Msg("InventoryRules", player);
            }

            var lines = new List<SaleLine>();
            int remaining = amount;

            foreach (ItemContainer container in containers)
            {
                if (container?.itemList == null) continue;
                foreach (Item item in container.itemList)
                {
                    if (remaining <= 0) break;
                    if (item == null || item.amount <= 0) continue;

                    int take = Math.Min(item.amount, remaining);
                    SaleLine line = QuoteItem(player, item, take, itemKey, shopKey);
                    if (line == null) continue;

                    lines.Add(line);
                    remaining -= take;
                }
                if (remaining <= 0) break;
            }

            if (remaining > 0)
            {
                return Msg("NotEnough", player);
            }

            FitPreservation(player.inventory.containerMain, lines, out int skipped);
            if (skipped > 0)
            {
                return Msg("SpaceRequired", player);
            }

            double paid;
            string error = ExecuteSale(player, lines, out paid);
            if (error != null) return error;

            SendReply(player, Msg("CreditSuccess", player, paid.ToString("0.00", DisplayCulture(player))));
            return null;
        }

        // Called by GUIShop to show sellable count in the shop UI.
        [HookMethod("CountSellable")]
        private int CountSellable(BasePlayer player, string itemKey)
        {
            if (CheckPlayer(player) != null) return 0;

            var containers = GUIShop.Call("GetRecyclingContainers", player) as List<ItemContainer>;
            if (containers == null || containers.Count == 0) return 0;

            long total = 0;
            foreach (ItemContainer container in containers)
            {
                if (container?.itemList == null) continue;
                foreach (Item item in container.itemList)
                {
                    if (item == null || item.amount <= 0) continue;
                    if (QuoteItem(player, item, item.amount, itemKey, null) != null)
                    {
                        total += item.amount;
                        if (total >= int.MaxValue) return int.MaxValue;
                    }
                }
            }
            return (int)total;
        }

        #endregion

        #region Commands

        private void CmdClearBag(BasePlayer player, string command, string[] args)
        {
            ShowPreview(player);
        }

        [ConsoleCommand("shop.recycle")]
        private void CmdRecycleOpen(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            ShowPreview(player);
        }

        [ConsoleCommand("shop.recycle.cancel")]
        private void CmdRecycleCancel(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            previews.Remove(player.userID);
            CuiHelper.DestroyUi(player, PreviewUi);
        }

        [ConsoleCommand("shop.recycle.confirm")]
        private void CmdRecycleConfirm(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;

            string token = arg.GetString(0);
            if (!previews.TryGetValue(player.userID, out PreviewState preview) || preview.Token != token)
            {
                CuiHelper.DestroyUi(player, PreviewUi);
                SendReply(player, Msg("Expired", player));
                return;
            }

            if (DateTime.UtcNow > preview.ExpiresUtc)
            {
                previews.Remove(player.userID);
                CuiHelper.DestroyUi(player, PreviewUi);
                SendReply(player, Msg("Expired", player));
                return;
            }

            string accessError = CheckPlayer(player);
            if (accessError != null)
            {
                previews.Remove(player.userID);
                CuiHelper.DestroyUi(player, PreviewUi);
                SendReply(player, accessError);
                return;
            }

            List<SaleLine> lines = BuildCleanupLines(player, out int skipped);
            double total = SumPayable(lines);
            if (lines.Count == 0 || total <= 0d)
            {
                previews.Remove(player.userID);
                CuiHelper.DestroyUi(player, PreviewUi);
                SendReply(player, Msg(skipped > 0 ? "SpaceSkipped" : "Empty", player));
                return;
            }

            string fingerprint = BuildFingerprint(player.inventory.containerMain, lines);
            if (fingerprint != preview.Fingerprint || Math.Abs(total - preview.Total) > 0.0001d)
            {
                SendReply(player, Msg("Changed", player));
                ShowPreview(player);
                return;
            }

            previews.Remove(player.userID);
            CuiHelper.DestroyUi(player, PreviewUi);

            string error = ExecuteSale(player, lines, out double paid);
            if (error != null)
            {
                SendReply(player, error);
                return;
            }

            SendReply(player, Msg("Success", player, paid.ToString("0.00", DisplayCulture(player))));
        }

        [ConsoleCommand("recycling.catalogcheck")]
        private void CmdCatalogCheck(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            string reply = GUIShop != null && GUIShop.IsLoaded
                ? GUIShop.Call<string>("CheckRecyclingCatalog") ?? "No response from GUIShop."
                : "GUIShop unavailable";
            arg.ReplyWith(reply);
        }

        [ConsoleCommand("recycling.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            arg.ReplyWith(
                $"enabled={settings?.Enabled ?? false} " +
                $"ready={IsReady()} " +
                $"default_access={settings?.Permission} " +
                $"inventory_button={settings?.InventoryButton?.Enabled ?? false} " +
                $"button_viewers={buttonViewers.Count} " +
                $"defaults={defaultSellSet.Count}");
        }

        #endregion

        #region Core Quoting & Sale Execution

        private bool IsReady()
        {
            return !unloading
                && settings != null
                && settings.Enabled
                && GUIShop != null && GUIShop.IsLoaded
                && Economics != null && Economics.IsLoaded;
        }

        private string CheckPlayer(BasePlayer player)
        {
            if (player == null || player.IsNpc || !player.IsConnected || player.IsDead() || player.IsSleeping()
                || player.inventory?.containerMain == null)
            {
                return Msg("Unavailable", player);
            }
            if (!IsReady())
            {
                return Msg("ServiceUnavailable", player);
            }
            if (!permission.UserHasPermission(player.UserIDString, settings.Permission))
            {
                return Msg("NoPermission", player);
            }
            if (busyPlayers.Contains(player.userID))
            {
                return Msg("Busy", player);
            }

            string shopAccess = GUIShop.Call<string>("CheckRecyclingAccess", player);
            if (!string.IsNullOrEmpty(shopAccess))
            {
                return shopAccess;
            }
            return null;
        }

        private bool IsDefaultSellItem(Item item)
        {
            if (item?.info == null) return false;
            if (defaultSellSet.Contains(item.info.shortname)) return true;
            ItemDefinition redirect = item.info.isRedirectOf;
            return redirect != null && defaultSellSet.Contains(redirect.shortname);
        }

        private SaleLine QuoteItem(BasePlayer player, Item item, int amount, string requestedKey, string requestedCategory)
        {
            if (item?.info == null || item.amount < 1 || amount < 1 || amount > item.amount)
            {
                return null;
            }
            if (item.blueprintTarget != 0)
            {
                return null;
            }
            if (item.contents?.itemList != null && item.contents.itemList.Count > 0 && !(item.GetHeldEntity() is BaseProjectile))
            {
                return null;
            }

            var offer = GUIShop.Call("GetRecyclingOffer", player, item, requestedKey, requestedCategory) as Dictionary<string, object>;
            if (offer == null) return null;

            if (!offer.TryGetValue("price", out object rawPrice) || !TryFiniteDouble(rawPrice, out double price) || price <= 0d)
            {
                return null;
            }

            double factor;
            if (offer.TryGetValue("conditionFactor", out object rawFactor) && rawFactor != null)
            {
                if (!TryFiniteDouble(rawFactor, out factor) || factor <= 0d || factor > 1d)
                {
                    return null;
                }
            }
            else
            {
                factor = settings.ScalePriceByCondition ? GetConditionFactor(item) : 1d;
            }

            double unitPrice = price * factor;
            if (double.IsNaN(unitPrice) || double.IsInfinity(unitPrice) || unitPrice <= 0d)
            {
                return null;
            }

            string shortname = offer.TryGetValue("shortname", out object sn) && sn is string s && !string.IsNullOrEmpty(s)
                ? s
                : item.info.shortname;
            string displayName = offer.TryGetValue("name", out object nm) && nm is string n && !string.IsNullOrEmpty(n)
                ? n
                : ResolveOfficialItemName(player, item.info);

            return new SaleLine
            {
                Item = item,
                SourceContainer = item.parent,
                OriginalPosition = item.position,
                OriginalAmount = item.amount,
                Amount = amount,
                Shortname = shortname,
                DisplayName = displayName,
                UnitPrice = unitPrice,
                PreservationSlots = amount == item.amount ? CountPreservationSlots(item) : 0
            };
        }

        private List<SaleLine> BuildCleanupLines(BasePlayer player, out int skipped)
        {
            var lines = new List<SaleLine>();
            skipped = 0;

            ItemContainer main = player.inventory?.containerMain;
            if (main?.itemList == null) return lines;

            foreach (Item item in main.itemList)
            {
                if (item == null || item.amount <= 0) continue;
                if (!IsDefaultSellItem(item)) continue;
                if (!settings.AllowNamedOrSkinnedCleanup && (!string.IsNullOrEmpty(item.name) || item.skin != 0UL)) continue;

                SaleLine line = QuoteItem(player, item, item.amount, null, null);
                if (line != null)
                {
                    lines.Add(line);
                }
            }

            FitPreservation(main, lines, out skipped);
            return lines;
        }

        private bool HasRecyclableLoot(BasePlayer player)
        {
            ItemContainer main = player.inventory?.containerMain;
            if (main?.itemList == null || main.itemList.Count == 0) return false;

            int freeSlots = Math.Max(0, main.capacity - main.itemList.Count);
            var singleLine = new List<SaleLine>(1);

            foreach (Item item in main.itemList)
            {
                if (item == null || item.amount <= 0) continue;
                if (!IsDefaultSellItem(item)) continue;
                if (!settings.AllowNamedOrSkinnedCleanup && (!string.IsNullOrEmpty(item.name) || item.skin != 0UL)) continue;

                SaleLine line = QuoteItem(player, item, item.amount, null, null);
                if (line == null || Payable(line.Amount * line.UnitPrice) <= 0d) continue;

                if (line.PreservationSlots <= 1)
                {
                    return true;
                }

                singleLine.Clear();
                singleLine.Add(line);
                if (ComputePreservationSlotsNeeded(main, null, singleLine) <= freeSlots + 1)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryGetLoadedWeaponAmmo(Item item, out ItemDefinition ammoDef, out int ammoCount)
        {
            ammoDef = null;
            ammoCount = 0;
            BaseEntity held = item?.GetHeldEntity();
            if (held == null) return false;

            if (held is BaseProjectile gun && gun.primaryMagazine != null
                && gun.primaryMagazine.contents > 0 && gun.primaryMagazine.ammoType != null)
            {
                ammoDef = gun.primaryMagazine.ammoType;
                ammoCount = gun.primaryMagazine.contents;
                return true;
            }

            if (held is FlameThrower ft && ft.ammo > 0)
            {
                ammoDef = ft.fuelType ?? ItemManager.FindItemDefinition("lowgradefuel");
                ammoCount = ft.ammo;
                return ammoDef != null;
            }

            if (held is Chainsaw cs && cs.ammo > 0)
            {
                ammoDef = cs.fuelType ?? ItemManager.FindItemDefinition("lowgradefuel");
                ammoCount = cs.ammo;
                return ammoDef != null;
            }

            return false;
        }

        private static int CountPreservationSlots(Item item)
        {
            int slots = item.contents?.itemList?.Count ?? 0;
            if (TryGetLoadedWeaponAmmo(item, out ItemDefinition ammoDef, out int ammoCount))
            {
                int stackSize = Math.Max(1, ammoDef.stackable);
                slots += (ammoCount + stackSize - 1) / stackSize;
            }
            return slots;
        }

        private sealed class VirtualStack
        {
            public Item Sample;
            public int Remaining;
        }

        private static int ComputePreservationSlotsNeeded(ItemContainer main, ItemContainer wearBackpack, IList<SaleLine> lines)
        {
            var soldFull = new HashSet<Item>();
            var gunItems = new List<Item>();
            for (int i = 0; i < lines.Count; i++)
            {
                SaleLine line = lines[i];
                if (!line.FullConsume || line.Item == null) continue;
                soldFull.Add(line.Item);
                if (line.PreservationSlots > 0)
                {
                    gunItems.Add(line.Item);
                }
            }
            return ComputeExtrasSlotsNeeded(main, wearBackpack, gunItems, soldFull);
        }

        private static int ComputeExtrasSlotsNeeded(ItemContainer main, ItemContainer wearBackpack, IList<Item> gunItems, HashSet<Item> excludedExisting)
        {
            if (gunItems == null || gunItems.Count == 0) return 0;

            var modStacks = new List<VirtualStack>();
            var ammoRoom = new Dictionary<int, int>();

            void SeedContainer(ItemContainer container)
            {
                if (container?.itemList == null) return;
                for (int i = 0; i < container.itemList.Count; i++)
                {
                    Item existing = container.itemList[i];
                    if (existing?.info == null || !existing.IsValid()) continue;
                    if (excludedExisting != null && excludedExisting.Contains(existing)) continue;

                    int maxStack = existing.MaxStackable();
                    int room = maxStack - existing.amount;
                    if (maxStack <= 1 || room <= 0) continue;

                    modStacks.Add(new VirtualStack { Sample = existing, Remaining = room });

                    if (existing.skin == 0 && string.IsNullOrEmpty(existing.name) && existing.iconImageId == 0
                        && existing.blueprintTarget == 0 && !existing.hasCondition)
                    {
                        ammoRoom.TryGetValue(existing.info.itemid, out int cur);
                        ammoRoom[existing.info.itemid] = cur + room;
                    }
                }
            }

            SeedContainer(main);
            SeedContainer(wearBackpack);

            int newSlots = 0;
            var ammoTotals = new Dictionary<ItemDefinition, int>();

            for (int i = 0; i < gunItems.Count; i++)
            {
                Item gunItem = gunItems[i];
                if (gunItem == null) continue;

                if (gunItem.contents?.itemList != null)
                {
                    for (int j = 0; j < gunItem.contents.itemList.Count; j++)
                    {
                        Item mod = gunItem.contents.itemList[j];
                        if (mod?.info == null || mod.amount <= 0) continue;

                        int maxStack = mod.MaxStackable();
                        bool stackable = maxStack > 1 && mod.info.stackable > 1
                            && (!mod.hasCondition || mod.condition == mod.info.condition.max);
                        if (!stackable)
                        {
                            newSlots++;
                            continue;
                        }

                        int remaining = mod.amount;
                        for (int k = 0; k < modStacks.Count && remaining > 0; k++)
                        {
                            VirtualStack stack = modStacks[k];
                            if (stack.Remaining <= 0 || !stack.Sample.CanStack(mod)) continue;
                            int fit = Math.Min(remaining, stack.Remaining);
                            stack.Remaining -= fit;
                            remaining -= fit;
                        }

                        while (remaining > 0)
                        {
                            newSlots++;
                            int put = Math.Min(remaining, maxStack);
                            remaining -= put;
                            if (maxStack - put > 0)
                            {
                                modStacks.Add(new VirtualStack { Sample = mod, Remaining = maxStack - put });
                            }
                        }
                    }
                }

                if (TryGetLoadedWeaponAmmo(gunItem, out ItemDefinition ammoDef, out int ammoCount))
                {
                    ammoTotals.TryGetValue(ammoDef, out int cur);
                    ammoTotals[ammoDef] = cur + ammoCount;
                }
            }

            foreach (KeyValuePair<ItemDefinition, int> kv in ammoTotals)
            {
                int remaining = kv.Value;
                if (ammoRoom.TryGetValue(kv.Key.itemid, out int room) && room > 0)
                {
                    remaining -= Math.Min(remaining, room);
                }
                if (remaining > 0)
                {
                    int stackSize = Math.Max(1, kv.Key.stackable);
                    newSlots += (remaining + stackSize - 1) / stackSize;
                }
            }

            return newSlots;
        }

        private static void FitPreservation(ItemContainer main, List<SaleLine> lines, out int skipped)
        {
            skipped = 0;
            if (main == null || lines.Count == 0) return;

            int baseFree = Math.Max(0, main.capacity - main.itemList.Count);
            int freedMain = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].FullConsume && lines[i].SourceContainer == main)
                {
                    freedMain++;
                }
            }

            if (ComputePreservationSlotsNeeded(main, null, lines) <= baseFree + freedMain) return;

            for (int i = lines.Count - 1; i >= 0; i--)
            {
                SaleLine line = lines[i];
                int slotRelief = line.PreservationSlots - (line.FullConsume && line.SourceContainer == main ? 1 : 0);
                if (slotRelief <= 0) continue;

                if (line.FullConsume && line.SourceContainer == main)
                {
                    freedMain--;
                }
                lines.RemoveAt(i);
                skipped++;

                if (ComputePreservationSlotsNeeded(main, null, lines) <= baseFree + freedMain) break;
            }
        }

        private string ExecuteSale(BasePlayer player, List<SaleLine> lines, out double paid)
        {
            paid = 0d;
            if (lines == null || lines.Count == 0)
            {
                return Msg("Empty", player);
            }

            double total = SumPayable(lines);
            if (double.IsNaN(total) || double.IsInfinity(total))
            {
                return Msg("InvalidAmount", player);
            }
            if (total <= 0d)
            {
                return Msg("BelowCent", player);
            }

            if (!busyPlayers.Add(player.userID))
            {
                return Msg("Busy", player);
            }

            var detached = new List<DetachedItemRecord>();
            ItemContainer main = player.inventory.containerMain;

            try
            {
                object canCredit = GUIShop.Call("CanRecyclingCredit", player, total);
                if (canCredit is bool allowed && !allowed)
                {
                    return Msg("BalanceCap", player);
                }

                object rawBalance = Economics.Call("Balance", player.UserIDString);
                if (!TryFiniteDouble(rawBalance, out double before))
                {
                    return Msg("BalanceUnavailable", player);
                }
                double expected = before + total;
                if (double.IsInfinity(expected) || double.IsNaN(expected) || expected - before <= 0d)
                {
                    return Msg("BalanceOverflow", player);
                }

                // Step 1: Detach fully-consumed items first so their main slots are available for attachments/ammo.
                foreach (SaleLine line in lines)
                {
                    if (!line.FullConsume) continue;
                    Item item = line.Item;
                    if (item == null || item.parent != line.SourceContainer || item.amount != line.OriginalAmount)
                    {
                        RollbackDetached(detached);
                        return Msg("Changed", player);
                    }

                    item.RemoveFromContainer();
                    detached.Add(new DetachedItemRecord
                    {
                        Item = item,
                        SourceContainer = line.SourceContainer,
                        Position = line.OriginalPosition
                    });
                }

                // Step 2: Verify space for weapon attachments and loaded magazine ammo before crediting.
                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                var detachedGuns = new List<Item>(detached.Count);
                for (int i = 0; i < detached.Count; i++)
                {
                    detachedGuns.Add(detached[i].Item);
                }
                int availableSlots = Math.Max(0, main.capacity - main.itemList.Count)
                    + (wearBackpack != null ? Math.Max(0, wearBackpack.capacity - wearBackpack.itemList.Count) : 0);
                if (ComputeExtrasSlotsNeeded(main, wearBackpack, detachedGuns, null) > availableSlots)
                {
                    RollbackDetached(detached);
                    return Msg("SpaceRequired", player);
                }

                // Step 3: Deposit Cat Coins via Economics. If deposit fails, restore untouched items cleanly.
                object deposited = Economics.Call("Deposit", player.UserIDString, total);
                if (!(deposited is bool ok && ok))
                {
                    RollbackDetached(detached);
                    return Msg("DepositFailed", player);
                }

                // Step 4: Committed — return weapon attachments & aggregated magazine ammo with auto-stacking, then remove sold items.
                DeliverWeaponExtras(player, detached, main, wearBackpack);
                foreach (DetachedItemRecord record in detached)
                {
                    record.Item.Remove();
                }
                foreach (SaleLine line in lines)
                {
                    if (line.FullConsume) continue;
                    line.Item.amount -= line.Amount;
                    line.Item.MarkDirty();
                }

                main.MarkDirty();
                wearBackpack?.MarkDirty();
                ItemManager.DoRemoves();

                // Step 5: Record sales in GUIShop analytics/hooks.
                foreach (SaleLine line in lines)
                {
                    try
                    {
                        GUIShop.Call("RecordRecyclingSale", player, line.Shortname, line.UnitPrice, line.Amount);
                    }
                    catch (Exception ex)
                    {
                        PrintWarning("GUIShop.RecordRecyclingSale failed: " + ex.Message);
                    }
                }

                paid = total;
                return null;
            }
            catch (Exception ex)
            {
                RollbackDetached(detached);
                PrintError("ShopRecycling.ExecuteSale failed: " + ex);
                return Msg("QuoteFailed", player);
            }
            finally
            {
                busyPlayers.Remove(player.userID);
                QueueButtonRefresh(player.userID);
            }
        }

        private static void DeliverWeaponExtras(BasePlayer player, List<DetachedItemRecord> detached, ItemContainer main, ItemContainer wearBackpack)
        {
            var ammoTotals = new Dictionary<ItemDefinition, int>();

            for (int i = 0; i < detached.Count; i++)
            {
                Item item = detached[i].Item;
                if (item == null) continue;

                if (item.contents?.itemList != null && item.contents.itemList.Count > 0)
                {
                    Item[] attachments = item.contents.itemList.ToArray();
                    for (int j = 0; j < attachments.Length; j++)
                    {
                        Item mod = attachments[j];
                        if (mod == null) continue;
                        if (mod.IsOn()) mod.SetFlag(Item.Flag.IsOn, false);
                        MoveWithAutoStack(mod, main, wearBackpack, player);
                    }
                }

                if (TryGetLoadedWeaponAmmo(item, out ItemDefinition ammoDef, out int ammoCount))
                {
                    ammoTotals.TryGetValue(ammoDef, out int cur);
                    ammoTotals[ammoDef] = cur + ammoCount;

                    BaseEntity held = item.GetHeldEntity();
                    if (held is BaseProjectile gun && gun.primaryMagazine != null)
                    {
                        gun.primaryMagazine.contents = 0;
                        gun.SendNetworkUpdateImmediate();
                    }
                    else if (held is FlameThrower ft)
                    {
                        ft.ammo = 0;
                        ft.SendNetworkUpdateImmediate();
                    }
                    else if (held is Chainsaw cs)
                    {
                        cs.ammo = 0;
                        cs.SendNetworkUpdateImmediate();
                    }
                }
            }

            foreach (KeyValuePair<ItemDefinition, int> kv in ammoTotals)
            {
                int remaining = kv.Value;
                int stackSize = Math.Max(1, kv.Key.stackable);
                while (remaining > 0)
                {
                    int chunk = Math.Min(remaining, stackSize);
                    remaining -= chunk;
                    Item ammo = ItemManager.Create(kv.Key, chunk);
                    if (ammo != null)
                    {
                        MoveWithAutoStack(ammo, main, wearBackpack, player);
                    }
                }
            }
        }

        private static void MoveWithAutoStack(Item item, ItemContainer main, ItemContainer wearBackpack, BasePlayer player)
        {
            if (TryMoveStackedInto(item, main, player)) return;
            if (TryMoveStackedInto(item, wearBackpack, player)) return;
            if (TryMoveStackedInto(item, player?.inventory?.containerBelt, player)) return;
            if (item != null && item.IsValid() && item.amount > 0 && player != null)
            {
                item.Drop(player.GetDropPosition(), Vector3.zero);
            }
        }

        private static bool TryMoveStackedInto(Item item, ItemContainer container, BasePlayer player)
        {
            if (item == null || !item.IsValid() || item.amount <= 0) return true;
            if (container == null) return false;

            while (item.IsValid() && item.amount > 0)
            {
                int before = item.amount;
                if (item.MoveToContainer(container, -1, allowStack: true, ignoreStackLimit: false, sourcePlayer: player, allowSwap: false))
                {
                    return true;
                }
                if (!item.IsValid() || item.amount <= 0)
                {
                    return true;
                }
                if (item.amount >= before)
                {
                    return false;
                }
            }
            return true;
        }

        private static void RollbackDetached(List<DetachedItemRecord> detached)
        {
            for (int i = detached.Count - 1; i >= 0; i--)
            {
                DetachedItemRecord record = detached[i];
                if (record.Item != null && record.SourceContainer != null)
                {
                    if (!record.Item.MoveToContainer(record.SourceContainer, record.Position, false))
                    {
                        record.Item.MoveToContainer(record.SourceContainer, -1, false);
                    }
                }
            }
        }

        #endregion

        #region UI (Inventory Button & Preview Modal)

        private const string BlurBackdrop = "assets/content/ui/uibackgroundblur-ingamemenu.mat";
        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string UiBackdrop = "0.078 0.082 0.086 0.84";
        private const string UiBg = "0.114 0.125 0.129 0.99";
        private const string UiHeader = "0.090 0.094 0.098 1";
        private const string UiRowA = "0.157 0.157 0.157 1";
        private const string UiRowB = "0.133 0.137 0.137 1";
        private const string UiWell = "0.090 0.094 0.098 1";
        private const string UiLine = "0.314 0.286 0.271 1";
        private const string UiGreen = "0.259 0.302 0.102 1";
        private const string UiGreenBar = "0.722 0.733 0.149 1";
        private const string UiGreenText = "0.722 0.733 0.149 1";
        private const string UiGoldText = "0.980 0.741 0.184 1";
        private const string UiBtn = "0.196 0.188 0.184 1";
        private const string UiRedSoft = "0.800 0.141 0.114 1";
        private const string UiRedText = "0.922 0.859 0.698 1";
        private const string UiTitle = "0.922 0.859 0.698 1";
        private const string UiText = "0.835 0.769 0.631 1";
        private const string UiMuted = "0.659 0.600 0.518 1";

        private void ShowPreview(BasePlayer player)
        {
            string accessError = CheckPlayer(player);
            if (accessError != null)
            {
                SendReply(player, accessError);
                return;
            }

            List<SaleLine> lines = BuildCleanupLines(player, out int skipped);
            double total = SumPayable(lines);
            if (lines.Count == 0 || total <= 0d)
            {
                SendReply(player, Msg(skipped > 0 ? "SpaceSkipped" : "Empty", player));
                return;
            }

            string token = Guid.NewGuid().ToString("N");
            string fingerprint = BuildFingerprint(player.inventory.containerMain, lines);
            previews[player.userID] = new PreviewState
            {
                Token = token,
                Fingerprint = fingerprint,
                Total = total,
                ExpiresUtc = DateTime.UtcNow.AddSeconds(settings.PreviewSeconds)
            };

            var ui = new CuiElementContainer();

            // Full-screen frosted blur backdrop (click outside cancels)
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, "Overlay", PreviewUi);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "shop.recycle.cancel", Close = PreviewUi },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, PreviewUi);

            // Centered 680x540 Gruvbox Window with 1px sharp frame
            const string Frame = PreviewUi + ".Frame";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-341 -271", OffsetMax = "341 271" }
            }, PreviewUi, Frame);

            const string Win = PreviewUi + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, Frame, Win);

            // Header bar (52px)
            AddRecycleBox(ui, Win, UiHeader, 0, 0, 680, 52);
            AddRecycleBox(ui, Win, UiGreenBar, 0, 0, 680, 2);
            AddRecycleBox(ui, Win, UiLine, 0, 52, 680, 1);
            AddRecycleText(ui, Win, Msg("PreviewTitle", player), 17, 20, 9, 560, 34, TextAnchor.MiddleLeft, UiTitle);
            ui.Add(new CuiButton
            {
                Button = { Command = "shop.recycle.cancel", Close = PreviewUi, Color = UiRedSoft },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "632 -40", OffsetMax = "664 -12" },
                Text = { Text = "×", FontSize = 16, Align = TextAnchor.MiddleCenter, Color = UiRedText }
            }, Win);

            // Scrollable zebra-striped item manifest (y=66, h=338)
            const int rowH = 38;
            int contentH = Math.Max(336, lines.Count * rowH);
            string scroll = PreviewUi + ".Scroll";
            ui.Add(new CuiElement
            {
                Name = scroll,
                Parent = Win,
                Components =
                {
                    new CuiImageComponent { Color = UiWell },
                    new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "20 -404", OffsetMax = "660 -66" },
                    new CuiScrollViewComponent
                    {
                        Vertical = true,
                        Horizontal = false,
                        MovementType = UnityEngine.UI.ScrollRect.MovementType.Clamped,
                        Elasticity = 0f,
                        Inertia = true,
                        DecelerationRate = 0.15f,
                        ScrollSensitivity = 24f,
                        VerticalNormalizedPosition = 1f,
                        ContentTransform = new CuiRectTransform { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -" + contentH, OffsetMax = "-10 0", Pivot = "0.5 1" },
                        VerticalScrollbar = new CuiScrollbar { AutoHide = true, Size = 7, HandleColor = "0.46 0.62 0.24 0.85", TrackColor = "0.06 0.06 0.06 0.8" }
                    }
                }
            });

            CultureInfo culture = DisplayCulture(player);
            for (int i = 0; i < lines.Count; i++)
            {
                SaleLine line = lines[i];
                int ry = i * rowH;
                string lineTotal = (line.Amount * line.UnitPrice).ToString("0.####", culture);

                AddRecycleBox(ui, scroll, i % 2 == 0 ? UiRowA : UiRowB, 0, ry, 630, rowH - 2);
                ItemDefinition def = ItemManager.FindItemDefinition(line.Shortname);
                if (def != null)
                {
                    ui.Add(new CuiElement
                    {
                        Name = CuiHelper.GetGuid(),
                        Parent = scroll,
                        Components =
                        {
                            new CuiImageComponent { ItemId = def.itemid, SkinId = line.Item != null ? line.Item.skin : 0UL },
                            new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"10 {-(ry + 32)}", OffsetMax = $"38 {-(ry + 4)}" }
                        }
                    });
                }
                AddRecycleText(ui, scroll, line.DisplayName, 13, 48, ry, 340, rowH - 2, TextAnchor.MiddleLeft, UiTitle);
                AddRecycleText(ui, scroll, "×" + line.Amount.ToString("N0", culture), 12, 394, ry, 96, rowH - 2, TextAnchor.MiddleRight, UiMuted);
                AddRecycleText(ui, scroll, "+" + lineTotal, 13, 498, ry, 118, rowH - 2, TextAnchor.MiddleRight, UiGoldText);
            }

            // Summary well (y=414, h=48)
            AddRecycleBox(ui, Win, UiWell, 20, 414, 640, 48);
            AddRecycleBox(ui, Win, UiGreenBar, 20, 414, 3, 48);
            AddRecycleText(ui, Win, Msg("PreviewTotal", player, total.ToString("0.00", culture)),
                15, 34, 416, 400, 26, TextAnchor.MiddleLeft, UiGoldText);
            if (skipped > 0)
            {
                AddRecycleText(ui, Win, Msg("PreviewSkipped", player, skipped), 11, 34, 440, 610, 20, TextAnchor.MiddleLeft, UiMuted);
            }

            // Footer action buttons (y=474, h=46)
            ui.Add(new CuiButton
            {
                Button = { Command = "shop.recycle.confirm " + token, Color = UiGreen },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "20 -520", OffsetMax = "456 -474" },
                Text = { Text = Msg("Confirm", player, total.ToString("0.00", culture)), FontSize = 15, Align = TextAnchor.MiddleCenter, Color = UiGreenText }
            }, Win);

            ui.Add(new CuiButton
            {
                Button = { Command = "shop.recycle.cancel", Close = PreviewUi, Color = UiBtn },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = "468 -520", OffsetMax = "660 -474" },
                Text = { Text = Msg("Cancel", player), FontSize = 14, Align = TextAnchor.MiddleCenter, Color = UiText }
            }, Win);

            CuiHelper.DestroyUi(player, PreviewUi);
            CuiHelper.AddUi(player, ui);
        }

        private static void AddRecycleBox(CuiElementContainer ui, string parent, string color, int x, int y, int w, int h)
        {
            ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private static void AddRecycleText(CuiElementContainer ui, string parent, string text, int size, int x, int y, int w, int h, TextAnchor align, string color)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = align, Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private void QueueButtonRefresh(ulong userId)
        {
            if (unloading || settings?.InventoryButton == null || !settings.InventoryButton.Enabled) return;
            pendingRefreshes.Add(userId);
            if (refreshTimer != null) return;

            float delay = Mathf.Max(0.25f, settings.InventoryButton.RefreshSeconds);
            refreshTimer = timer.Once(delay, FlushButtonRefreshes);
        }

        private void FlushButtonRefreshes()
        {
            refreshTimer = null;
            if (unloading || pendingRefreshes.Count == 0) return;

            var ids = new List<ulong>(pendingRefreshes);
            pendingRefreshes.Clear();

            foreach (ulong id in ids)
            {
                BasePlayer player = BasePlayer.FindByID(id);
                if (player != null && player.IsConnected)
                {
                    RefreshInventoryButton(player);
                }
                else
                {
                    buttonViewers.Remove(id);
                }
            }
        }

        private void RefreshAllButtons()
        {
            if (unloading) return;
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player != null && !player.IsNpc && player.IsConnected)
                {
                    RefreshInventoryButton(player);
                }
            }
        }

        private void HideAllButtons()
        {
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player != null && buttonViewers.Remove(player.userID))
                {
                    CuiHelper.DestroyUi(player, ButtonUi);
                }
            }
            buttonViewers.Clear();
        }

        private void RefreshInventoryButton(BasePlayer player)
        {
            bool shouldShow = settings?.InventoryButton != null
                && settings.InventoryButton.Enabled
                && CheckPlayer(player) == null
                && HasRecyclableLoot(player);

            if (!shouldShow)
            {
                if (buttonViewers.Remove(player.userID))
                {
                    CuiHelper.DestroyUi(player, ButtonUi);
                }
                return;
            }

            ButtonConfig btn = settings.InventoryButton;
            string bgColor = !string.IsNullOrWhiteSpace(btn.Color) ? btn.Color.Trim() : UiHeader;
            string label = Msg("InventoryButton", player);
            string stateKey = label + "|" + bgColor;
            if (buttonViewers.TryGetValue(player.userID, out string shown) && shown == stateKey)
            {
                return;
            }

            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform =
                {
                    AnchorMin = btn.AnchorMin,
                    AnchorMax = btn.AnchorMax,
                    OffsetMin = btn.OffsetMin,
                    OffsetMax = btn.OffsetMax
                }
            }, "Inventory", ButtonUi);
            string btnInner = ButtonUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = bgColor },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, ButtonUi, btnInner);
            ui.Add(new CuiPanel { Image = { Color = UiGreenBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" } }, btnInner);
            ui.Add(new CuiButton
            {
                Button = { Command = "shop.recycle", Color = "0 0 0 0" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" },
                Text = { Text = label, FontSize = btn.FontSize, Align = TextAnchor.MiddleCenter, Color = UiGreenText }
            }, btnInner);

            CuiHelper.DestroyUi(player, ButtonUi);
            CuiHelper.AddUi(player, ui);
            buttonViewers[player.userID] = stateKey;
        }

        #endregion

        #region Helpers

        private static double GetConditionFactor(Item item)
        {
            if (!item.hasCondition) return 1d;
            float max = item.info.condition.max;
            if (max <= 0f) return 0d;
            return Math.Max(0d, Math.Min(1d, item.condition / max));
        }

        private static double SumPayable(List<SaleLine> lines)
        {
            double sum = 0d;
            foreach (SaleLine line in lines)
            {
                sum += line.Amount * line.UnitPrice;
            }
            return Payable(sum);
        }

        private static double Payable(double sum)
        {
            if (double.IsNaN(sum) || double.IsInfinity(sum) || sum <= 0d) return 0d;
            return Math.Floor(sum * 100d + 0.00000001d) / 100d;
        }

        private static bool TryFiniteDouble(object value, out double result)
        {
            result = 0d;
            if (value == null) return false;
            try
            {
                result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            catch
            {
                return false;
            }
        }

        private static string BuildFingerprint(ItemContainer main, List<SaleLine> lines)
        {
            var sb = new StringBuilder(512);
            sb.Append(main.capacity).Append('|');

            var allItems = new List<Item>(main.itemList);
            allItems.Sort((a, b) => a.uid.Value.CompareTo(b.uid.Value));
            foreach (Item item in allItems)
            {
                sb.Append(item.uid.Value).Append(':')
                  .Append(item.amount).Append(':')
                  .Append(item.position).Append(';');
            }

            sb.Append('|');
            foreach (SaleLine line in lines)
            {
                Item item = line.Item;
                sb.Append(item.uid.Value).Append(':')
                  .Append(line.Shortname).Append(':')
                  .Append(line.Amount).Append(':')
                  .Append(line.UnitPrice.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                  .Append(item.skin).Append(':')
                  .Append(item.condition.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                  .Append(item.name ?? string.Empty).Append(':');

                if (TryGetLoadedWeaponAmmo(item, out ItemDefinition ammoDef, out int ammoCount))
                {
                    sb.Append(ammoCount).Append(':')
                      .Append(ammoDef.shortname ?? string.Empty);
                }

                if (item.contents?.itemList != null && item.contents.itemList.Count > 0)
                {
                    var mods = new List<Item>(item.contents.itemList);
                    mods.Sort((a, b) => a.uid.Value.CompareTo(b.uid.Value));
                    foreach (Item mod in mods)
                    {
                        sb.Append(',').Append(mod.uid.Value).Append(':').Append(mod.amount).Append(':').Append(mod.info?.shortname);
                    }
                }
                sb.Append(';');
            }

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                return BitConverter.ToString(hash).Replace("-", string.Empty);
            }
        }

        private string ResolveOfficialItemName(BasePlayer player, ItemDefinition def)
        {
            if (def == null) return string.Empty;
            string code = player != null ? (lang.GetLanguage(player.UserIDString) ?? "en") : "en";
            string rustLang;
            if (code.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) || code.Equals("zh-HK", StringComparison.OrdinalIgnoreCase))
                rustLang = "zh-TW";
            else if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                rustLang = "zh-CN";
            else if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                rustLang = "ru";
            else
                rustLang = Translate.ValidateServerLanguage(code);

            string token = def.displayName?.token;
            if (!string.IsNullOrEmpty(token))
            {
                string translated = Translate.GetServerTranslation(token, rustLang);
                if (!string.IsNullOrEmpty(translated)) return translated;
            }
            return !string.IsNullOrEmpty(def.displayName?.english) ? def.displayName.english : def.shortname;
        }

        #endregion
    }
}
