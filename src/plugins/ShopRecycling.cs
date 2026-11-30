using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Shop Recycling", "OWALabuy", "0.3.9")]
    [Description("Configurable main-inventory combat cleanup using authorized GUIShop prices.")]
    public class ShopRecycling : RustPlugin
    {
        [PluginReference] private Plugin GUIShop, Economics;
        private Settings settings;
        private Ledger ledger;
        private bool healthy, ready;
        private string ledgerPath;
        private readonly HashSet<ulong> busy = new HashSet<ulong>();
        private readonly Dictionary<ulong, Preview> previews = new Dictionary<ulong, Preview>();
        private const string Panel = "ShopRecycling.Preview";
        private const string InventoryPanel = "ShopRecycling.InventoryButton";
        private readonly Dictionary<ulong, string> inventoryButtons = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> queuedInventoryRefresh = new HashSet<ulong>();
        private class InventoryButtonSettings
        {
            public bool Enabled = true;
            public float RefreshSeconds = 1f;
            public string AnchorMin = "1 1", AnchorMax = "1 1";
            public string OffsetMin = "-190 -100", OffsetMax = "-30 -65";
            public string Color = "0.18 0.45 0.26 0.95";
            public int FontSize = 16;
        }
        private class Settings
        {
            public InventoryButtonSettings InventoryButton = new InventoryButtonSettings();
            public bool Enabled = false;
            public string Permission = "guishop.use";
            public string ChatCommand = "clearbag";
            public bool ScalePriceByCondition = true;
            public bool AllowNamedOrSkinnedCleanup = false;
            public int PreviewSeconds = 60;
            public List<string> DefaultSellShortnames = new List<string>();
        }
        private class Ledger
        {
            public string Map, Scope, Process, Epoch;
            public long Sequence;
            public List<Transaction> Transactions = new List<Transaction>();
        }
        private class Transaction
        {
            public string Id, Player, Phase;
            public double Amount, Before, After;
            public List<Line> Lines = new List<Line>();
            public Escrow Escrow;
            [JsonIgnore] public long RuntimeRevision;
        }
        private sealed class Escrow
        {
            public int Version = 1;
            public string Manifest, Fault;
            public bool ReturningWhole, SaveObserved, Complete, PlanComplete, ColdReview;
            public int ReservedBytes;
            public List<EscrowSource> Sources = new List<EscrowSource>();
            public List<EscrowReturn> Returns = new List<EscrowReturn>();
        }
        private sealed class EscrowSource
        {
            public ulong Uid;
            public string Payload, Body, Container;
            public int Slot, Amount;
            public bool Applied;
            public List<EscrowAmmo> Ammo = new List<EscrowAmmo>();
            public string ObservedPayload, ObservedBody;
            public int ObservedAmount;
            public List<EscrowAmmo> ObservedAmmo;
        }
        private sealed class EscrowAmmo
        {
            public ulong Uid;
            public ulong EntityUid;
            public uint Prefab;
            public string Kind, Payload, Body;
            public int Type, Count;
        }
        private sealed class EscrowReturn
        {
            public ulong Uid, Source;
            public string Kind, Payload, Target;
            public int Amount, Slot = -1;
            public bool Delivered;
        }
        private class Line
        {
            public ulong Uid, Skin;
            public string Shortname, Name, Category, Key, CustomName;
            public int OriginalAmount, Amount;
            public float Condition;
            public double Unit;
            [JsonIgnore] public Item Item;
        }
        private class Preview
        {
            public string Token, Fingerprint;
            public DateTime Expires;
            public List<Line> Lines;
            public int Skipped;
            public double Total;
        }
        protected override void LoadDefaultConfig() { settings = new Settings(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>();
                if (settings == null || settings.DefaultSellShortnames == null || settings.PreviewSeconds < 1
                    || settings.InventoryButton == null || float.IsNaN(settings.InventoryButton.RefreshSeconds)
                    || float.IsInfinity(settings.InventoryButton.RefreshSeconds) || settings.InventoryButton.RefreshSeconds < 0.25f
                    || settings.InventoryButton.FontSize < 1
                    || string.IsNullOrWhiteSpace(settings.Permission) || string.IsNullOrWhiteSpace(settings.ChatCommand))
                    throw new Exception("Invalid recycling configuration");
            }
            catch (Exception e) { settings = new Settings(); PrintError("Recycling disabled: " + e.Message); }
        }
        protected override void SaveConfig() { Config.WriteObject(settings, true); }
        private string Msg(string key, BasePlayer player, params object[] args)
        {
            string format = lang.GetMessage(key, this, player?.UserIDString);
            return args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);
        }
        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["InventoryButton"] = "Clear loot",
                ["Unavailable"] = "Your main inventory is unavailable.",
                ["ServiceUnavailable"] = "Recycling is unavailable. Please try again later.",
                ["NoPermission"] = "You do not have permission to recycle items.",
                ["Busy"] = "Processing. Please try again shortly.",
                ["Pending"] = "Your previous sale needs review. Contact an admin; do not repeat the sale.",
                ["Recovering"] = "Recycling is processing. Try again shortly.",
                ["Empty"] = "No recyclable items, or the total is below 0.01 Cat Coins.",
                ["SpaceSkipped"] = "Equipped guns were kept because your main inventory has insufficient space.",
                ["PreviewTitle"] = "Combat loot recycling: main inventory only",
                ["PreviewLine"] = "{0} ×{1}   {2} Cat Coins",
                ["PreviewTotal"] = "Total: {0} Cat Coins",
                ["PreviewSkipped"] = "{0} equipped guns kept due to insufficient space",
                ["Confirm"] = "Recycle for {0} Cat Coins",
                ["Cancel"] = "Cancel",
                ["QuoteFailed"] = "Could not preview recycling. Your items were not changed.",
                ["UnsupportedItem"] = "These items cannot be recycled now. Contact an admin.",
                ["Expired"] = "The preview expired. Open recycling again.",
                ["Changed"] = "Items or prices changed. Review the updated preview.",
                ["Success"] = "Recycling complete: received {0} Cat Coins.",
                ["PositiveQuantity"] = "The sale quantity must be positive.",
                ["InventoryRules"] = "Recycling is unavailable. Try again later.",
                ["NotEnough"] = "Not enough eligible items. Reduce the sale quantity.",
                ["SpaceRequired"] = "Your main inventory needs space to keep attachments and loaded ammunition. Free space or use loot recycling.",
                ["CreditSuccess"] = "Received {0} Cat Coins from recycling.",
                ["InvalidAmount"] = "Recycling is unavailable. Items were kept; contact an admin.",
                ["BelowCent"] = "The total is below 0.01 Cat Coins. Increase the sale quantity.",
                ["BalanceUnavailable"] = "Your balance could not be checked. Items were kept; try again later.",
                ["BalanceOverflow"] = "Your balance cannot accept this amount. Your items were not changed.",
                ["BalanceCap"] = "Your balance limit would be exceeded. Your items were not changed.",
                ["DepositFailed"] = "Payment failed. All your items were kept.",
                ["CreditReview"] = "Payment needs review. Recycling items are held; contact an admin.",
                ["TransactionReview"] = "Recycling paused and recorded for review. Contact an admin; do not repeat the sale.",
            }, this, "en");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["InventoryButton"] = "一键清包",
                ["Unavailable"] = "主背包暂时不可用。",
                ["ServiceUnavailable"] = "回收暂时不可用，请稍后再试。",
                ["NoPermission"] = "你没有商店回收权限。",
                ["Busy"] = "回收正在处理，请稍后再试。",
                ["Pending"] = "上一笔回收结果待核对，请联系管理员，勿重复出售。",
                ["Recovering"] = "回收处理中，请稍后再试。",
                ["Empty"] = "没有可回收物，或合计不足0.01猫币。",
                ["SpaceSkipped"] = "带配件的枪因主背包空间不足已保留。",
                ["PreviewTitle"] = "战后一键清包：仅主背包",
                ["PreviewLine"] = "{0} ×{1}   {2} 猫币",
                ["PreviewTotal"] = "合计 {0} 猫币",
                ["PreviewSkipped"] = "{0}把带配件的枪因空间不足保留",
                ["Confirm"] = "确认回收 {0} 猫币",
                ["Cancel"] = "取消",
                ["QuoteFailed"] = "回收预览失败，物品未处理。",
                ["UnsupportedItem"] = "这些物品暂不能回收，请联系管理员。",
                ["Expired"] = "预览已失效，请重新打开清包。",
                ["Changed"] = "物品或价格发生变化，请核对新的清包预览。",
                ["Success"] = "回收成功，到账 {0} 猫币。",
                ["PositiveQuantity"] = "出售数量必须为正数。",
                ["InventoryRules"] = "回收暂不可用，请稍后重试。",
                ["NotEnough"] = "可出售数量不足，请减少出售数量。",
                ["SpaceRequired"] = "主背包没有足够空间保留枪内配件和弹药，请腾出空间或使用清包。",
                ["CreditSuccess"] = "回收到账 {0} 猫币。",
                ["InvalidAmount"] = "回收暂不可用，物品未处理，请联系管理员。",
                ["BelowCent"] = "合计不足0.01猫币，请增加出售数量。",
                ["BalanceUnavailable"] = "余额暂时无法查询，物品未处理，请稍后重试。",
                ["BalanceOverflow"] = "余额无法容纳本次金额，物品未处理。",
                ["BalanceCap"] = "余额达到上限，物品未处理。",
                ["DepositFailed"] = "入账失败，物品完整保留。",
                ["CreditReview"] = "入账结果待核，回收物品暂存，请联系管理员。",
                ["TransactionReview"] = "回收未完成，交易已记录待核，请联系管理员；请勿重复出售。",
            }, this, "zh-CN");
        }
        private void Init()
        {
            AppDomain.CurrentDomain.SetData(EscrowLeaseKey, escrowLease);
            cmd.AddChatCommand(settings.ChatCommand, this, nameof(OpenChat));
            ledgerPath = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
        }
        private readonly Dictionary<string, Transaction> transactionsById = new Dictionary<string, Transaction>();
        private readonly Dictionary<string, int> transactionPositions = new Dictionary<string, int>();
        private readonly Dictionary<string, HashSet<string>> pendingPlayers = new Dictionary<string, HashSet<string>>();
        private readonly Dictionary<string, LinkedList<string>> paidPlayers = new Dictionary<string, LinkedList<string>>();
        private readonly Dictionary<string, LinkedListNode<string>> paidPositions = new Dictionary<string, LinkedListNode<string>>();
        private readonly Dictionary<ulong, HashSet<string>> lockedItems = new Dictionary<ulong, HashSet<string>>();
        private readonly Dictionary<ulong, ulong> lockedItemPlayers = new Dictionary<ulong, ulong>();
        private bool rebuildingTransactions;
        private readonly Dictionary<string, List<ulong>> indexedItems = new Dictionary<string, List<ulong>>();
        private readonly HashSet<string> completedTransactions = new HashSet<string>();
        private RecordJournal transactionJournal;
        private static bool Completed(Transaction tx) => tx.Phase == "Done" || tx.Phase == "SavedInProcess" || tx.Phase == "Cancelled";
        private void UnindexTransaction(Transaction tx)
        {
            if (pendingPlayers.TryGetValue(tx.Player, out var pending)) { pending.Remove(tx.Id); if (pending.Count == 0) pendingPlayers.Remove(tx.Player); }
            bool wasPaid = paidPositions.TryGetValue(tx.Id, out var paidNode);
            if (wasPaid)
            {
                var paid = paidNode.List; paid.Remove(paidNode); paidPositions.Remove(tx.Id);
                if (paid.Count == 0) paidPlayers.Remove(tx.Player);
            }
            if (indexedItems.TryGetValue(tx.Id, out var items)) foreach (ulong uid in items)
            {
                if (lockedItems.TryGetValue(uid, out var references) && references.Remove(tx.Id) && references.Count == 0)
                { lockedItems.Remove(uid); lockedItemPlayers.Remove(uid); }
            }
            indexedItems.Remove(tx.Id); completedTransactions.Remove(tx.Id);
        }
        private void IndexTransaction(Transaction tx)
        {
            // Validate before removing any existing locks. A rejected operator
            // transition must not leave a partially reindexed shared UID chain.
            if (!Completed(tx))
            {
                var unique = new HashSet<ulong>();
                foreach (var line in tx.Lines)
                {
                    if (!unique.Add(line.Uid)) throw new Exception("Duplicate item UID within a transaction.");
                    if (!lockedItems.TryGetValue(line.Uid, out var refs)) continue;
                    var others = refs.Where(x => x != tx.Id).Select(x => transactionsById[x]).ToList();
                    if (others.Count == 0) continue;
                    others.Add(tx);
                    if (others.Any(x => x.Player != tx.Player || x.Phase != "Paid" || x.Lines.Count != 1))
                        throw new Exception("Shared recovery UID requires confirmed paid single-item transactions.");
                    others.Sort((a, b) => b.Lines[0].OriginalAmount.CompareTo(a.Lines[0].OriginalAmount));
                    for (int i = 1; i < others.Count; i++)
                        if (!SameRecoveryIdentity(others[0].Lines[0], others[i].Lines[0]) ||
                            others[i - 1].Lines[0].OriginalAmount - others[i - 1].Lines[0].Amount != others[i].Lines[0].OriginalAmount)
                            throw new Exception("Ambiguous shared recovery quantity/identity chain.");
                }
            }
            bool wasIndexed = indexedItems.ContainsKey(tx.Id), wasPaid = paidPositions.ContainsKey(tx.Id);
            UnindexTransaction(tx);
            transactionsById[tx.Id] = tx;
            IndexEscrow(tx);
            if (Completed(tx)) { completedTransactions.Add(tx.Id); return; }
            if (!pendingPlayers.TryGetValue(tx.Player, out var pending)) pendingPlayers.Add(tx.Player, pending = new HashSet<string>());
            pending.Add(tx.Id);
            if (tx.Phase == "Paid")
            { if (!paidPlayers.TryGetValue(tx.Player, out var paid)) paidPlayers.Add(tx.Player, paid = new LinkedList<string>()); paidPositions.Add(tx.Id, paid.AddLast(tx.Id)); }
            var items = new List<ulong>();
            foreach (var line in tx.Lines)
            {
                ulong player = ulong.Parse(tx.Player, CultureInfo.InvariantCulture);
                if (lockedItemPlayers.TryGetValue(line.Uid, out ulong owner) && owner != player) throw new Exception("Shared recovery item has different owners.");
                if (!lockedItems.TryGetValue(line.Uid, out var references))
                { lockedItems.Add(line.Uid, references = new HashSet<string>()); lockedItemPlayers.Add(line.Uid, player); }
                if (!references.Add(tx.Id)) throw new Exception("Duplicate item UID within a transaction.");
                items.Add(line.Uid);
                if (!rebuildingTransactions && references.Count > 1)
                {
                    if (!wasIndexed || !wasPaid || tx.Phase != "Paid") RecoveryChain(line.Uid);
                    if (tx.Phase == "Paid" && !wasPaid) OrderPaidPlayer(tx.Player);
                }
            }
            indexedItems[tx.Id] = items;
        }
        private void RebuildTransactions()
        {
            transactionsById.Clear(); transactionPositions.Clear(); pendingPlayers.Clear(); paidPlayers.Clear(); paidPositions.Clear(); lockedItems.Clear(); lockedItemPlayers.Clear(); indexedItems.Clear(); completedTransactions.Clear(); escrowSizes.Clear(); escrowBytes = 0;
            rebuildingTransactions = true;
            try
            {
            foreach (var tx in ledger.Transactions)
            {
                if (tx == null || string.IsNullOrEmpty(tx.Id) || transactionsById.ContainsKey(tx.Id) || !ulong.TryParse(tx.Player, out ulong player) || player == 0 ||
                    tx.Lines == null || tx.Lines.Where(x => x != null).Select(x => x.Uid).Distinct().Count() != tx.Lines.Count || tx.Lines.Any(x => x == null || x.Uid == 0 || x.Amount <= 0 || x.OriginalAmount < x.Amount || string.IsNullOrEmpty(x.Shortname)) ||
                    !new[] { "Prepared", "Crediting", "Paid", "Done", "SavedInProcess", "Review", "Returning", "Cancelled" }.Contains(tx.Phase) ||
                    double.IsNaN(tx.Amount) || double.IsInfinity(tx.Amount) || tx.Amount <= 0 || double.IsNaN(tx.Before) || double.IsInfinity(tx.Before) || double.IsNaN(tx.After) || double.IsInfinity(tx.After))
                    throw new Exception("Invalid transaction ledger identity or value.");
                ValidateEscrow(tx);
                transactionPositions.Add(tx.Id, transactionPositions.Count); IndexTransaction(tx);
            }
            }
            finally { rebuildingTransactions = false; }
            var ordered = new HashSet<string>();
            foreach (var pair in lockedItems) if (pair.Value.Count > 1)
            { var chain = RecoveryChain(pair.Key); ordered.Add(chain[0].Key.Player); }
            foreach (string player in ordered) OrderPaidPlayer(player);
        }
        private static bool SameRecoveryIdentity(Line a, Line b) => a.Shortname == b.Shortname && a.Skin == b.Skin && (a.CustomName ?? "") == (b.CustomName ?? "");
        private List<KeyValuePair<Transaction, Line>> RecoveryChain(ulong uid)
        {
            var chain = new List<KeyValuePair<Transaction, Line>>();
            foreach (string id in lockedItems[uid])
            {
                var tx = transactionsById[id];
                if (tx.Phase != "Paid" || tx.Lines.Count != 1) throw new Exception("Shared recovery UID requires confirmed paid single-item transactions; operator review needed.");
                chain.Add(new KeyValuePair<Transaction, Line>(tx, tx.Lines[0]));
            }
            chain.Sort((a, b) => b.Value.OriginalAmount.CompareTo(a.Value.OriginalAmount));
            for (int i = 1; i < chain.Count; i++)
                if (chain[i].Key.Player != chain[0].Key.Player || !SameRecoveryIdentity(chain[0].Value, chain[i].Value) ||
                    chain[i - 1].Value.OriginalAmount - chain[i - 1].Value.Amount != chain[i].Value.OriginalAmount)
                    throw new Exception("Ambiguous shared recovery quantity/identity chain; original ledger retained.");
            return chain;
        }
        private void OrderPaidPlayer(string player)
        {
            if (!paidPlayers.TryGetValue(player, out var paid) || paid.Count < 2) return;
            var ordered = paid.ToList();
            ordered.Sort((a, b) =>
            {
                var x = transactionsById[a]; var y = transactionsById[b];
                ulong u = x.Lines.Count == 1 ? x.Lines[0].Uid : 0, v = y.Lines.Count == 1 ? y.Lines[0].Uid : 0;
                int order = u.CompareTo(v);
                return order != 0 ? order : u != 0 ? y.Lines[0].OriginalAmount.CompareTo(x.Lines[0].OriginalAmount) : transactionPositions[a].CompareTo(transactionPositions[b]);
            });
            paid.Clear(); foreach (string id in ordered) paidPositions[id] = paid.AddLast(id);
        }
        private void RemoveTransactionMemory(string id)
        {
            if (!transactionPositions.TryGetValue(id, out int index)) return;
            var tx = ledger.Transactions[index]; UnindexTransaction(tx); transactionsById.Remove(id); transactionPositions.Remove(id);
            if (escrowSizes.TryGetValue(id, out int size)) { escrowSizes.Remove(id); escrowBytes -= size; }
            int last = ledger.Transactions.Count - 1;
            if (index != last) { var moved = ledger.Transactions[last]; ledger.Transactions[index] = moved; transactionPositions[moved.Id] = index; }
            ledger.Transactions.RemoveAt(last);
        }
        private void ReplayTransaction(string key, Newtonsoft.Json.Linq.JToken value)
        {
            if (!key.StartsWith("t:", StringComparison.Ordinal)) throw new Exception("Unknown recycling journal key.");
            string id = key.Substring(2);
            if (value == null || value.Type == Newtonsoft.Json.Linq.JTokenType.Null) { RemoveTransactionMemory(id); return; }
            var tx = value.ToObject<Transaction>();
            if (tx == null || tx.Id != id) throw new Exception("Invalid recycling journal identity.");
            if (transactionPositions.TryGetValue(id, out int index)) ledger.Transactions[index] = tx;
            else { transactionPositions.Add(id, ledger.Transactions.Count); ledger.Transactions.Add(tx); }
        }
        private void OnServerInitialized()
        {
            StopRecoveries();
            ready = healthy = false;
            try
            {
                string map = SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
                if (SaveRestore.SaveCreatedTime == default(DateTime)) throw new Exception("World identity unavailable");
                string scope = LedgerWorld();
                if (scope == null) throw new Exception("World identity unavailable");
                string journalPath = Path.ChangeExtension(ledgerPath, ".journal");
                ledger = File.Exists(ledgerPath) ? JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(ledgerPath)) : new Ledger();
                if (ledger == null || ledger.Transactions == null) throw new Exception("Invalid transaction ledger");
                RebuildTransactions();
                if (string.IsNullOrEmpty(ledger.Epoch))
                {
                    if (ledger.Sequence != 0 || File.Exists(journalPath) && new FileInfo(journalPath).Length > 0) throw new Exception("Unbound recycling journal.");
                    ledger.Epoch = Guid.NewGuid().ToString("N"); WriteTransactionSnapshot(0);
                }
                if (!Guid.TryParseExact(ledger.Epoch, "N", out _)) throw new Exception("Invalid recycling epoch.");
                transactionJournal = new RecordJournal(journalPath, ledger.Epoch, ledger.Sequence, ReplayTransaction);
                RebuildTransactions();
                bool sameWorld = ledger.Scope == null ? ledger.Map == map :
                    ledger.Map != null && ledger.Scope.Contains(":" + ledger.Map + ":") && MapIdentity.SameSave(ledger.Scope, scope);
                if (!sameWorld && ledger.Transactions.Any(x => x.Phase == "Crediting" || x.Phase == "Review" || HasEscrow(x)))
                    throw new Exception("Unresolved previous-world credit; operator review required");
                if (!sameWorld)
                {
                    if (ledger.Map != null) File.WriteAllText(ledgerPath + ".previous-world", JsonConvert.SerializeObject(ledger));
                    ledger = new Ledger { Map = map, Scope = scope, Epoch = Guid.NewGuid().ToString("N") };
                    // Publish the new epoch before old frames can be ignored during replay.
                    WriteTransactionSnapshot(0);
                    transactionJournal = new RecordJournal(journalPath, ledger.Epoch, 0, ReplayTransaction);
                }
                // Bind fractional native startup time to its persisted whole-second form only here.
                // Legacy ledgers require an exact timestamp; ambiguous legacy data stays closed for review.
                ledger.Map = map; ledger.Scope = scope;
                bool restarted = ledger.Process != System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().ToString("o");
                foreach (var tx in ledger.Transactions)
                    if (tx.Phase == "Done" || restarted && tx.Phase == "SavedInProcess") tx.Phase = restarted ? "Paid" : "SavedInProcess";
                ledger.Process = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().ToString("o");
                ledger.Transactions.RemoveAll(x => x.Phase == "Prepared" && !HasEscrow(x));
                RebuildTransactions(); transactionJournal.Checkpoint(WriteTransactionSnapshot, true);
                healthy = ready = true;
                StartBankObserver();
                BeginColdRecoveries();
                foreach (var player in BasePlayer.activePlayerList) RefreshInventoryButton(player);
                if (settings.InventoryButton.Enabled) timer.Every(settings.InventoryButton.RefreshSeconds, RefreshInventoryButtons);
            }
            catch (Exception e) { StopRecoveries(); healthy = false; PrintError("Recycling closed: " + e.Message); }
        }
        private void WriteTransactionSnapshot(long sequence)
        {
            ledger.Sequence = sequence;
            string temporary = ledgerPath + ".tmp";
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(ledger, Formatting.Indented));
                file.Write(bytes, 0, bytes.Length); file.Flush(true);
            }
            if (File.Exists(ledgerPath)) File.Replace(temporary, ledgerPath, ledgerPath + ".bak"); else File.Move(temporary, ledgerPath);
        }
        private void SaveLedger(Transaction tx)
        {
            if (!healthy || transactionJournal == null) throw new IOException("Recycling storage closed.");
            bankGeneration++; tx.RuntimeRevision++;
            try
            {
                if (!transactionPositions.ContainsKey(tx.Id)) transactionPositions.Add(tx.Id, ledger.Transactions.Count - 1);
                // A completed receipt releases its item locks only after the durable result.
                if (Completed(tx)) { transactionJournal.Append("t:" + tx.Id, tx); IndexTransaction(tx); }
                else { IndexTransaction(tx); transactionJournal.Append("t:" + tx.Id, tx); }
            }
            catch { healthy = false; throw; }
        }
        private void RemoveTransaction(Transaction tx)
        {
            if (!healthy) throw new IOException("Recycling storage closed.");
            try { bankGeneration++; transactionJournal.Append("t:" + tx.Id, null); RemoveTransactionMemory(tx.Id); }
            catch { healthy = false; throw; }
        }
        private void OnPlayerConnected(BasePlayer player) { NextTick(() => { Recover(player); RefreshInventoryButton(player); }); }
        private void OnItemAddedToContainer(ItemContainer container, Item item) { QueueInventoryRefresh(container); }
        private void OnItemRemovedFromContainer(ItemContainer container, Item item) { QueueInventoryRefresh(container); }
        private void QueueInventoryRefresh(ItemContainer container)
        {
            var player = container?.playerOwner;
            if (player == null || container != player.inventory?.containerMain || !queuedInventoryRefresh.Add(player.userID)) return;
            NextTick(() => { queuedInventoryRefresh.Remove(player.userID); RefreshInventoryButton(player); });
        }
        private void RefreshInventoryButtons()
        {
            if (!ready) return;
            foreach (var player in BasePlayer.activePlayerList) RefreshInventoryButton(player);
        }
        private void HideInventoryButton(BasePlayer player)
        {
            if (player != null && inventoryButtons.Remove(player.userID)) CuiHelper.DestroyUi(player, InventoryPanel);
        }
        private void RefreshInventoryButton(BasePlayer player)
        {
            if (player == null) return;
            try
            {
                if (!settings.InventoryButton.Enabled || CheckPlayer(player) != null) { HideInventoryButton(player); return; }
                int skipped;
                var lines = FindCleanupLines(player, out skipped);
                if (lines.Count == 0 || Payable(lines.Sum(x => x.Amount * x.Unit)) <= 0) { HideInventoryButton(player); return; }
                string text = Msg("InventoryButton", player), old;
                if (inventoryButtons.TryGetValue(player.userID, out old) && old == text) return;
                HideInventoryButton(player);
                var ui = new CuiElementContainer(); var options = settings.InventoryButton;
                // Client Inventory layer supplies visibility and cursor; never add a gameplay overlay or trap input.
                ui.Add(new CuiButton
                {
                    Button = { Command = "shop.recycle", Color = options.Color },
                    Text = { Text = text, FontSize = options.FontSize, Align = TextAnchor.MiddleCenter },
                    RectTransform = { AnchorMin = options.AnchorMin, AnchorMax = options.AnchorMax,
                        OffsetMin = options.OffsetMin, OffsetMax = options.OffsetMax }
                }, "Inventory", InventoryPanel);
                CuiHelper.AddUi(player, ui); inventoryButtons[player.userID] = text;
            }
            catch (Exception e) { HideInventoryButton(player); PrintError("Inventory button refresh failed: " + e.Message); }
        }
        // Independent local integration of the same native SaveBuffer/final-bank
        // observation used by ZaoPills. Never starts, delays or suppresses a save.
        private const string BankObserverOwner = "owalabuy.shoprecycling.bank-proof";
        private const int MaximumBankReceipts = 4096, MaximumBankEntities = 2000000;
        private const long MaximumNativeBankBytes = 2L * 1024 * 1024 * 1024;
        private Harmony bankObserver;
        private static ShopRecycling currentBankObserver;
        private static object currentBankIterator;
        private static readonly FieldInfo NativeSaveBuffer = AccessTools.Field(typeof(SaveRestore), "SaveBuffer");
        private long bankGeneration, bankBytesHashed, retiredReceipts;
        private double maximumBankHashMs;
        private int bankRetirementGeneration;
        private sealed class BankObservation
        {
            public object Iterator;
            public BinaryWriter Writer;
            public string World, Epoch, Path, Hash;
            public long Generation, Bytes;
            public int Entities;
            public Dictionary<string, long> Receipts;
        }
        private BankObservation bankObservation;
        private Queue<KeyValuePair<string, long>> bankRetirements;
        private string bankRetirementWorld, bankRetirementEpoch;
        private static string BankWorld() => SaveRestore.SaveCreatedTime == default(DateTime) || string.IsNullOrEmpty(SaveRestore.WipeId) ? null :
            SaveRestore.WipeId + ":" + SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) + ":" + World.Seed + ":" + World.Size;
        private static string NativeBankFingerprint(MethodBase method)
        {
            // Resolve operands instead of hashing metadata-token bytes: Carbon's
            // IPlayer injection shifts field tokens without changing this body.
            var code = PatchProcessor.GetOriginalInstructions(method).ToList();
            var labels = new Dictionary<System.Reflection.Emit.Label, int>();
            for (int i = 0; i < code.Count; i++) foreach (var label in code[i].labels) labels.Add(label, i);
            Func<Type, string> type = t => t?.FullName ?? "-";
            Func<object, string> operand = value =>
            {
                if (value == null) return "-";
                if (value is System.Reflection.Emit.Label label) return "branch:" + labels[label];
                if (value is System.Reflection.Emit.Label[] targets) return "switch:" + string.Join(",", targets.Select(x => labels[x]));
                if (value is FieldInfo field) return "field:" + type(field.DeclaringType) + ":" + field.Name + ":" + type(field.FieldType);
                if (value is MethodBase call) return "method:" + type(call.DeclaringType) + ":" + call.Name + ":" +
                    (call is MethodInfo info ? type(info.ReturnType) : "ctor") + ":" + string.Join(",", call.GetParameters().Select(x => type(x.ParameterType))) + ":" +
                    (call.IsGenericMethod ? string.Join(",", call.GetGenericArguments().Select(type)) : "-");
                if (value is Type target) return "type:" + type(target);
                if (value is LocalVariableInfo local) return "local:" + local.LocalIndex + ":" + type(local.LocalType);
                if (value is ParameterInfo parameter) return "arg:" + parameter.Position + ":" + type(parameter.ParameterType);
                return value.GetType().FullName + ":" + Convert.ToString(value, CultureInfo.InvariantCulture);
            };
            var text = new StringBuilder();
            foreach (var instruction in code)
            {
                text.Append(instruction.opcode.Name).Append('|').Append(operand(instruction.operand)).Append('|');
                foreach (var block in instruction.blocks) text.Append(block.blockType).Append(':').Append(type(block.catchType)).Append(',');
                text.Append('\n');
            }
            return Digest(Encoding.UTF8.GetBytes(text.ToString()));
        }
        private static bool NativeBankModuleAllowed(string module)
            // Each reviewed module still requires its exact iterator and three fingerprints below.
            => module == "616082a0-36f4-4680-a1ab-efc5766796cc" || module == "ee42652c-a91d-4d5d-b107-b9e8ee60adc3" || module == "1e62a074-0b72-46e8-bf05-a71e227d554d";
        private static bool NativeBankPatchesAllowed(MethodBase target)
        {
            if (target == null) return false;
            var patches = Harmony.GetPatchInfo(target);
            if (patches == null) return true;
            Func<Patch, string, bool> allowed = (patch, kind) =>
            {
                var method = patch.PatchMethod;
                if (patch.owner == BankObserverOwner && method?.DeclaringType == typeof(ShopRecycling))
                    return target.Name == "MoveNext" && (kind == "prefix" && method.Name == nameof(BankMovePrefix) ||
                        kind == "postfix" && method.Name == nameof(BankMovePostfix) || kind == "finalizer" && method.Name == nameof(BankMoveFinalizer)) ||
                        target.Name == "WriteHeader" && kind == "prefix" && method.Name == nameof(BankHeaderPrefix) ||
                        target.Name == "WriteEntities" && (kind == "prefix" && method.Name == nameof(BankEntitiesPrefix) || kind == "postfix" && method.Name == nameof(BankEntitiesPostfix));
                // These audited Zao versions share the unchanged shutdown observer;
                // it does not change the buffer/count. Unknown wrappers retain receipts.
                return kind == "postfix" && target.Name == "WriteEntities" && target.DeclaringType == typeof(SaveRestore) &&
                    patch.owner == "kitty.zaopills.respawn-shutdown" && method != null && method.IsStatic && method.ReturnType == typeof(void) &&
                    method.DeclaringType?.FullName == "Oxide.Plugins.ZaoPills" && method.Name == "RespawnShutdownBankWritten" &&
                    method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == typeof(BinaryWriter) &&
                    method.DeclaringType.GetCustomAttributesData().Any(attribute => attribute.AttributeType.Name == "InfoAttribute" &&
                        attribute.ConstructorArguments.Count == 3 && (Equals(attribute.ConstructorArguments[2].Value, "0.5.12") ||
                        Equals(attribute.ConstructorArguments[2].Value, "0.5.13") || Equals(attribute.ConstructorArguments[2].Value, "0.5.14") ||
                        Equals(attribute.ConstructorArguments[2].Value, "0.5.15")));
            };
            return patches.Prefixes.All(patch => allowed(patch, "prefix")) && patches.Postfixes.All(patch => allowed(patch, "postfix")) &&
                patches.Finalizers.All(patch => allowed(patch, "finalizer")) && patches.Transpilers.Count == 0;
        }
        private static bool NativeBankChainsAllowed()
        {
            var save = AccessTools.Method(typeof(SaveRestore), "Save", new[] { typeof(string), typeof(bool) });
            var iterator = save?.GetCustomAttribute<System.Runtime.CompilerServices.IteratorStateMachineAttribute>()?.StateMachineType;
            return iterator != null && NativeBankPatchesAllowed(AccessTools.Method(iterator, "MoveNext")) &&
                NativeBankPatchesAllowed(AccessTools.Method(typeof(SaveRestore), "WriteHeader", new[] { typeof(BinaryWriter) })) &&
                NativeBankPatchesAllowed(AccessTools.Method(typeof(SaveRestore), "WriteEntities", new[] { typeof(BinaryWriter) }));
        }
        private static string NativeBankChainDescription()
        {
            var save = AccessTools.Method(typeof(SaveRestore), "Save", new[] { typeof(string), typeof(bool) });
            var iterator = save?.GetCustomAttribute<System.Runtime.CompilerServices.IteratorStateMachineAttribute>()?.StateMachineType;
            var methods = new[] { iterator == null ? null : AccessTools.Method(iterator, "MoveNext"),
                AccessTools.Method(typeof(SaveRestore), "WriteHeader", new[] { typeof(BinaryWriter) }),
                AccessTools.Method(typeof(SaveRestore), "WriteEntities", new[] { typeof(BinaryWriter) }) };
            return string.Join(";", methods.Select(method =>
            {
                if (method == null) return "missing-target";
                var patches = Harmony.GetPatchInfo(method);
                return method.Name + ":" + (patches == null ? "none" : string.Join(",", patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Transpilers).Concat(patches.Finalizers)
                    .Select(patch => patch.owner + "/" + patch.PatchMethod?.DeclaringType?.FullName + "." + patch.PatchMethod?.Name)));
            }));
        }
        // Carbon's reviewed Harmony build counts HasBlock(bool) instead of all
        // markers at a shared IL offset. Save's nested try/fault needs exact counts.
        // Keep the correction on this thread only during our synchronous rebuild,
        // then remove both helpers; the native save/proof logic is unchanged.
        private const string BankFaultRewriteOwner = "owalabuy.shoprecycling.bank-fault-boundaries";
        [ThreadStatic] private static int bankPatchRewriteDepth;
        private void WithBankPatchRewrite(Action operation)
        {
            if (bankPatchRewriteDepth > 0) { operation(); return; }
            var fault = typeof(Harmony).Assembly.GetType("HarmonyLib.FaultBlockRewriter");
            if (fault == null) { operation(); return; }
            // November Harmony retains identical resolved bodies for both scoped boundary matchers.
            if (typeof(Harmony).Module.ModuleVersionId.ToString() != "b9e6cf65-9433-482b-8860-83cff28d0128" &&
                typeof(Harmony).Module.ModuleVersionId.ToString() != "d1169573-e7a6-4e79-b0bd-5ac5e113d774")
                throw new InvalidOperationException("Native bank Harmony fault layout has not been reviewed.");
            var guard = new Harmony(BankFaultRewriteOwner);
            try
            {
                bankPatchRewriteDepth++;
                guard.Patch(AccessTools.Method(fault, "FindMatchingBeginException"), prefix: new HarmonyMethod(typeof(ShopRecycling), nameof(BankFaultBegin)));
                guard.Patch(AccessTools.Method(fault, "FindMatchingEndException"), prefix: new HarmonyMethod(typeof(ShopRecycling), nameof(BankFaultEnd)));
                operation();
            }
            finally { bankPatchRewriteDepth--; guard.UnpatchAll(BankFaultRewriteOwner); }
        }
        private static bool BankFaultBegin(List<CodeInstruction> __0, ref int __result)
        {
            if (bankPatchRewriteDepth == 0) return true;
            int depth = 0; __result = -1;
            for (int i = __0.Count - 1; i >= 0; i--)
                for (int b = __0[i].blocks.Count - 1; b >= 0; b--)
                {
                    var kind = __0[i].blocks[b].blockType;
                    if (kind == ExceptionBlockType.EndExceptionBlock) depth++;
                    if (kind == ExceptionBlockType.BeginExceptionBlock)
                    { if (depth == 0) { __result = i; return false; } depth--; }
                }
            return false;
        }
        private static bool BankFaultEnd(List<CodeInstruction> __0, int __1, ref int __result)
        {
            if (bankPatchRewriteDepth == 0) return true;
            int depth = 0; __result = -1;
            for (int i = __1; i < __0.Count; i++)
                foreach (var block in __0[i].blocks)
                {
                    if (block.blockType == ExceptionBlockType.BeginExceptionBlock) depth++;
                    if (block.blockType == ExceptionBlockType.EndExceptionBlock)
                    { if (depth == 0) { __result = i; return false; } depth--; }
                }
            return false;
        }
        private void StartBankObserver()
        {
            StopBankObserver();
            try
            {
                WithBankPatchRewrite(() =>
                {
                    // Remove any wrapper left by an older compiled plugin instance.
                    new Harmony(BankObserverOwner).UnpatchAll(BankObserverOwner);
                    // Version-specific observation is optional: mismatch retains receipts.
                    var module = typeof(SaveRestore).Module.ModuleVersionId.ToString();
                    bool november = module == "1e62a074-0b72-46e8-bf05-a71e227d554d";
                    if (!NativeBankModuleAllowed(module))
                        throw new Exception("Native bank version does not match the audited layout.");
                    var save = AccessTools.Method(typeof(SaveRestore), "Save", new[] { typeof(string), typeof(bool) });
                    var iterator = save?.GetCustomAttribute<System.Runtime.CompilerServices.IteratorStateMachineAttribute>()?.StateMachineType;
                    if (iterator == null || iterator.Name != (november ? "<Save>d__26" : "<Save>d__24") || AccessTools.Field(iterator, "strFilename")?.FieldType != typeof(string) || NativeSaveBuffer == null)
                        throw new Exception("Native bank iterator does not match the audited layout.");
                    var move = AccessTools.Method(iterator, "MoveNext");
                    var header = AccessTools.Method(typeof(SaveRestore), "WriteHeader", new[] { typeof(BinaryWriter) });
                    var entities = AccessTools.Method(typeof(SaveRestore), "WriteEntities", new[] { typeof(BinaryWriter) });
                    bool fingerprintsMatch = november
                        ? NativeBankFingerprint(move) == "oR6uFDQturoxQHo/eUvQIeRbNpToO7UR/wdPaMHEN+o=" && NativeBankFingerprint(header) == "Lh/2dM0mabqVWdJn3RRACdVewr6zP7vKUjhE1u50dlE=" && NativeBankFingerprint(entities) == "jgkWd2szQaXyNKXqy9w/OJm6cpp5Kdpg8IPLue+qmYo="
                        : NativeBankFingerprint(move) == "NyjvCRRVB2dG5Em6xa4y9U5po8dPZzBksksa8HOwj9c=" && NativeBankFingerprint(header) == "ldtjkzDLzk0khSqA2TMUU7TEOnItZMUn4BU/Tji+P+s=" && NativeBankFingerprint(entities) == "IvWFL5046Nr0TDotrLPbjImRKngSYp6w5MHJo06Jo3k=";
                    if (!fingerprintsMatch)
                        throw new Exception("Native complete-bank control flow differs from the audited layout.");
                    if (!NativeBankChainsAllowed()) throw new Exception("Native bank has an unreviewed observer or behavior patch: " + NativeBankChainDescription());
                    bankObserver = new Harmony(BankObserverOwner); currentBankObserver = this;
                    bankObserver.Patch(move,
                        prefix: new HarmonyMethod(typeof(ShopRecycling), nameof(BankMovePrefix)),
                        postfix: new HarmonyMethod(typeof(ShopRecycling), nameof(BankMovePostfix)),
                        finalizer: new HarmonyMethod(typeof(ShopRecycling), nameof(BankMoveFinalizer)));
                    bankObserver.Patch(header,
                        prefix: new HarmonyMethod(typeof(ShopRecycling), nameof(BankHeaderPrefix)));
                    bankObserver.Patch(entities,
                        prefix: new HarmonyMethod(typeof(ShopRecycling), nameof(BankEntitiesPrefix)),
                        postfix: new HarmonyMethod(typeof(ShopRecycling), nameof(BankEntitiesPostfix)));
                });
            }
            catch (Exception error)
            { StopBankObserver(); PrintWarning("Native recycling receipt retirement unavailable; retained evidence is bounded: " + error.Message); }
        }
        private void StopBankObserver()
        {
            bankRetirementGeneration++; bankObservation = null; bankRetirements = null;
            if (ReferenceEquals(currentBankObserver, this)) { currentBankObserver = null; currentBankIterator = null; }
            try { if (bankObserver != null) WithBankPatchRewrite(() => bankObserver.UnpatchAll(BankObserverOwner)); }
            catch (Exception error) { PrintError("Native bank observer unpatch failed; callbacks are disabled: " + error.Message); }
            finally { bankObserver = null; }
        }
        private static void BankMovePrefix(object __instance, out object[] __state)
        {
            var owner = currentBankObserver;
            __state = new object[] { currentBankIterator, owner };
            currentBankIterator = __instance;
        }
        private static void BankMovePostfix(object __instance, bool __result, object[] __state)
        {
            var owner = __state?[1] as ShopRecycling;
            if (!__result && owner != null && ReferenceEquals(owner, currentBankObserver) && owner.EscrowCurrent()) owner.CompleteBank(__instance);
        }
        private static Exception BankMoveFinalizer(object __instance, Exception __exception, object[] __state)
        {
            var owner = __state?[1] as ShopRecycling;
            if (__exception != null && owner != null) owner.bankObservation = null;
            if (ReferenceEquals(currentBankIterator, __instance)) currentBankIterator = __state?[0];
            return __exception;
        }
        private static void BankHeaderPrefix(BinaryWriter __0) => currentBankObserver?.BeginBank(currentBankIterator, __0);
        private static void BankEntitiesPrefix(BinaryWriter __0) => currentBankObserver?.BeginBankEntities(__0);
        private static void BankEntitiesPostfix(BinaryWriter __0, int __result) => currentBankObserver?.EndBankEntities(__0, __result);
        private void BeginBank(object iterator, BinaryWriter writer)
        {
            bankObservation = null;
            if (!ready || !healthy || !EscrowCurrent() || iterator == null || completedTransactions.Count == 0 || bankRetirements != null) return;
            try
            {
                string world = BankWorld();
                if (world == null || !RecoveryWorldMatches() || !NativeBankChainsAllowed() || !ReferenceEquals(writer.BaseStream, NativeSaveBuffer.GetValue(null))) return;
                string path = Path.GetFullPath((string)AccessTools.Field(iterator.GetType(), "strFilename").GetValue(iterator));
                if (path != Path.GetFullPath(Path.Combine(ConVar.Server.rootFolder, World.SaveFileName))) return;
                var ids = new Dictionary<string, long>();
                Func<string, bool> capture = id =>
                {
                    if (ids.ContainsKey(id) || !transactionsById.TryGetValue(id, out var tx) || !Completed(tx) ||
                        HasEscrow(tx) && !tx.Escrow.Complete || EscrowStore().ContainsKey(id)) return false;
                    ids.Add(id, tx.RuntimeRevision); return ids.Count == MaximumBankReceipts;
                };
                // Release the bounded asset obligations first, even beside a large
                // retained receipt history. Never scan that history to find escrow.
                foreach (string id in escrowSizes.Keys) if (capture(id)) break;
                if (ids.Count < MaximumBankReceipts)
                    foreach (string id in completedTransactions) if (capture(id)) break;
                if (ids.Count == 0) return;
                bankObservation = new BankObservation { Iterator = iterator, Writer = writer, World = world, Epoch = ledger.Epoch,
                    Path = path, Generation = bankGeneration, Receipts = ids, Entities = -1 };
            }
            catch (Exception error) { bankObservation = null; PrintWarning("Recycling bank observation rejected: " + error.Message); }
        }
        private bool CurrentBank(BankObservation value) => value != null && ready && healthy && EscrowCurrent() && RecoveryWorldMatches() &&
            value.World == BankWorld() && value.Epoch == ledger.Epoch && value.Generation == bankGeneration && NativeBankChainsAllowed();
        private void BeginBankEntities(BinaryWriter writer)
        {
            try
            {
                var value = bankObservation;
                if (!CurrentBank(value) || !ReferenceEquals(value.Writer, writer)) { bankObservation = null; return; }
                int count = BaseEntity.saveList.Count;
                if (count > MaximumBankEntities) { bankObservation = null; return; }
                value.Entities = count;
            }
            catch (Exception error) { bankObservation = null; PrintWarning("Recycling entity-count observation rejected: " + error.Message); }
        }
        private static string BankHash(Stream stream)
        {
            if (!stream.CanSeek || stream.Length <= 0 || stream.Length > MaximumNativeBankBytes) throw new Exception("Native bank stream exceeds observation bounds.");
            long position = stream.Position;
            try { stream.Position = 0; using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(stream)); }
            finally { stream.Position = position; }
        }
        private void EndBankEntities(BinaryWriter writer, int written)
        {
            var value = bankObservation;
            try
            {
                if (!CurrentBank(value) || !ReferenceEquals(value.Writer, writer) || value.Entities < 0 || written != value.Entities ||
                    !ReferenceEquals(writer.BaseStream, NativeSaveBuffer.GetValue(null))) { bankObservation = null; return; }
                var clock = System.Diagnostics.Stopwatch.StartNew(); writer.Flush();
                value.Hash = BankHash(writer.BaseStream); value.Bytes = writer.BaseStream.Length; bankBytesHashed += value.Bytes;
                maximumBankHashMs = Math.Max(maximumBankHashMs, clock.Elapsed.TotalMilliseconds);
                if (!CurrentBank(value)) bankObservation = null;
            }
            catch (Exception error) { bankObservation = null; PrintWarning("Recycling bank buffer proof rejected: " + error.Message); }
        }
        private void CompleteBank(object iterator)
        {
            var value = bankObservation; bankObservation = null;
            try
            {
                if (!CurrentBank(value) || !ReferenceEquals(value.Iterator, iterator) || value.Hash == null) return;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                using (var file = new FileStream(value.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    file.Flush(true);
                    if (file.Length != value.Bytes || BankHash(file) != value.Hash) throw new Exception("Final native bank differs from this complete save buffer.");
                    bankBytesHashed += file.Length;
                }
                maximumBankHashMs = Math.Max(maximumBankHashMs, clock.Elapsed.TotalMilliseconds);
                if (!CurrentBank(value)) return;
                bankRetirements = new Queue<KeyValuePair<string, long>>(value.Receipts); bankRetirementWorld = value.World; bankRetirementEpoch = value.Epoch;
                ScheduleBankRetirement(bankRetirementGeneration);
            }
            catch (Exception error) { PrintWarning("Recycling receipts retained: " + error.Message); }
        }
        private void ScheduleBankRetirement(int generation) => timer.Once(.02f, () => RetireBankReceipts(generation));
        private void RetireBankReceipts(int generation)
        {
            if (generation != bankRetirementGeneration || bankRetirements == null) return;
            if (!ready || !healthy || !EscrowCurrent() || !RecoveryWorldMatches() || bankRetirementWorld != BankWorld() || bankRetirementEpoch != ledger.Epoch)
            { bankRetirements = null; return; }
            if (SaveRestore.IsSaving || !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleBankRetirement(generation); return; }
            var selected = new List<string>(); var updates = new Dictionary<string, object>();
            foreach (var pair in bankRetirements.Take(MaximumReceiptBatch))
                if (transactionsById.TryGetValue(pair.Key, out var tx) && Completed(tx) && tx.RuntimeRevision == pair.Value && !EscrowStore().ContainsKey(pair.Key))
                { selected.Add(pair.Key); updates.Add("t:" + pair.Key, null); }
            try
            {
                if (updates.Count != 0) transactionJournal.Append(updates);
                foreach (string id in selected) { RemoveTransactionMemory(id); retiredReceipts++; }
                for (int i = 0, count = Math.Min(MaximumReceiptBatch, bankRetirements.Count); i < count; i++) bankRetirements.Dequeue();
                if (bankRetirements.Count == 0) bankRetirements = null; else ScheduleBankRetirement(generation);
            }
            catch (Exception error) { healthy = false; bankRetirements = null; PrintError("Native-bank receipt retirement stopped; evidence retained: " + error.Message); }
        }
        private void OnServerSave()
        {
            // Observe, never block, native saves. This Carbon hook targets automated
            // saves, not every public SaveToStream entry; return payload retirement
            // therefore remains conservative and bounded.
            foreach (var entry in EscrowStore().Values) if (entry[9] != null) entry[8] = true;
            // Retirement is authorized only by the native complete-bank observer.
            if (!ready || !healthy || transactionJournal == null || transactionJournal.Bytes < 4L * 1024 * 1024) return;
            try { transactionJournal.Checkpoint(WriteTransactionSnapshot); }
            catch (Exception error) { healthy = false; PrintError("Recycling checkpoint failed; original evidence retained: " + error.Message); }
        }
        private void RetireSaved(HashSet<string> captured)
        {
            // Old timer/caller arguments are not evidence of a durable world save.
        }
        private void Unload()
        {
            StopBankObserver();
            foreach (var entry in EscrowStore().Values) if (Equals(entry[0], ledger?.Map) && Equals(entry[1], ledger?.Epoch)) entry[8] = true;
            if (EscrowCurrent()) AppDomain.CurrentDomain.SetData(EscrowLeaseKey, null);
            StopRecoveries();
            ready = false;
            if (healthy) try { transactionJournal?.Checkpoint(WriteTransactionSnapshot); } catch (Exception e) { healthy = false; PrintError(e.Message); }
            foreach (var player in BasePlayer.activePlayerList)
            { CuiHelper.DestroyUi(player, Panel); HideInventoryButton(player); }
            queuedInventoryRefresh.Clear();
            // Paid/Done receipts survive hot reload. Never re-credit during recovery.
        }
        private Plugin reviewedBank;
        private bool bankFailed;
        private long largestBankSnapshot;
        private bool BankReady()
        {
            if (Economics == null || !Economics.IsLoaded) return false;
            if (!ReferenceEquals(reviewedBank, Economics)) { reviewedBank = Economics; bankFailed = false; }
            return !bankFailed;
        }
        private string CheckPlayer(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsDead() || player.inventory?.containerMain == null) return Msg("Unavailable", player);
            if (!settings.Enabled || !ready || !healthy || GUIShop == null || !GUIShop.IsLoaded || !BankReady())
                return Msg("ServiceUnavailable", player);
            if (!permission.UserHasPermission(player.UserIDString, settings.Permission)) return Msg("NoPermission", player);
            if (SaveRestore.IsSaving || busy.Contains(player.userID)) return Msg("Busy", player);
            if (pendingPlayers.TryGetValue(player.UserIDString, out var pending))
                return Msg(missingRecoveryCounts.TryGetValue(player.UserIDString, out int missing) && missing == pending.Count ? "Recovering" : "Pending", player);
            return GUIShop.Call<string>("CheckRecyclingAccess", player);
        }
        private static double Payable(double value) { return Math.Floor(value * 100d + 0.00000001d) / 100d; }
        private static double ConditionFactor(Item item)
        {
            if (!item.hasCondition) return 1;
            float maximum = item.info.condition.max;
            return maximum > 0 ? Math.Max(0d, Math.Min(1d, item.condition / maximum)) : 0;
        }
        private Line QuoteItem(BasePlayer player, Item item, int amount, string key = null, string category = null)
        {
            if (item == null || amount <= 0 || amount > item.amount) return null;
            var offer = GUIShop.Call("GetRecyclingOffer", player, item, key, category) as Dictionary<string, object>;
            if (offer == null) return null;
            if (item.contents != null && item.contents.itemList.Count > 0 && !(item.GetHeldEntity() is BaseProjectile)) return null;
            double price = Convert.ToDouble(offer["price"]);
            double factor = settings.ScalePriceByCondition ? ConditionFactor(item) : 1d;
            object providedFactor;
            if (offer.TryGetValue("conditionFactor", out providedFactor))
            {
                if (!(providedFactor is double value) || double.IsNaN(value) || double.IsInfinity(value) || value <= 0 || value > 1) return null;
                factor = value; // A provider's remaining charges always apply, independently of ordinary durability settings.
            }
            double unit = price * factor;
            if (double.IsNaN(unit) || double.IsInfinity(unit) || unit <= 0) return null;
            return new Line { Uid = item.uid.Value, Skin = item.skin, Shortname = item.info.shortname, Name = (string)offer["name"],
                Category = (string)offer["category"], Key = (string)offer["key"], OriginalAmount = item.amount,
                Amount = amount, Condition = item.condition, CustomName = item.name, Unit = unit, Item = item };
        }
        private int PreservationSlots(Line line) { return PreservationSlotsForItem(line.Item); }
        private int PreservationSlotsForItem(Item item)
        {
            var magazine = (item.GetHeldEntity() as BaseProjectile)?.primaryMagazine;
            int ammoSlots = magazine?.contents > 0 ? (int)(((long)magazine.contents + Math.Max(1, magazine.ammoType?.stackable ?? 1) - 1) / Math.Max(1, magazine.ammoType?.stackable ?? 1)) : 0;
            return (item.contents?.itemList.Count ?? 0) + ammoSlots;
        }
        private void FitPreservation(BasePlayer player, List<Line> lines, out int skipped)
        {
            skipped = 0;
            var main = player.inventory.containerMain;
            // Conservative: reserve one fresh main slot per attachment and ammo stack; never drop overflow.
            while (lines.Sum(PreservationSlots) > main.capacity - main.itemList.Count
                + lines.Count(x => x.Item.parent == main && x.Amount == x.OriginalAmount))
            {
                var last = lines.LastOrDefault(x => PreservationSlots(x) > 0);
                if (last == null) break;
                lines.Remove(last); skipped++;
            }
        }
        private List<Line> FindCleanupLines(BasePlayer player, out int skipped)
        {
            var allow = new HashSet<string>(settings.DefaultSellShortnames, StringComparer.Ordinal);
            var lines = new List<Line>();
            foreach (var item in player.inventory.containerMain.itemList.ToArray())
            {
                // Skin acceptance is authorized per product by GUIShop; named special items remain protected.
                if (!allow.Contains(item.info.shortname) && !allow.Contains(item.info.isRedirectOf?.shortname ?? "")
                    || !settings.AllowNamedOrSkinnedCleanup && !string.IsNullOrEmpty(item.name)) continue;
                var line = QuoteItem(player, item, item.amount);
                if (line != null) lines.Add(line);
            }
            FitPreservation(player, lines, out skipped);
            return lines;
        }
        private Preview BuildPreview(BasePlayer player)
        {
            int skipped; var lines = FindCleanupLines(player, out skipped);
            return new Preview { Lines = lines, Skipped = skipped, Total = Payable(lines.Sum(x => x.Amount * x.Unit)),
                Token = Guid.NewGuid().ToString("N"), Expires = DateTime.UtcNow.AddSeconds(settings.PreviewSeconds),
                Fingerprint = Fingerprint(player, lines) };
        }
        private string Fingerprint(BasePlayer player, List<Line> lines)
        {
            var data = new StringBuilder();
            data.Append(player.inventory.containerMain.capacity);
            foreach (var item in player.inventory.containerMain.itemList.OrderBy(x => x.uid.Value))
                data.Append('|').Append(item.uid.Value).Append(':').Append(item.amount).Append(':').Append(item.position);
            foreach (var line in lines)
            {
                var item = line.Item; var gun = item.GetHeldEntity() as BaseProjectile;
                data.Append('|').Append(line.Uid).Append(':').Append(line.Shortname).Append(':').Append(line.Amount).Append(':').Append(line.Unit.ToString("R", CultureInfo.InvariantCulture))
                    .Append(':').Append(item.skin).Append(':').Append(item.condition).Append(':').Append(item.name)
                    .Append(':').Append(gun?.primaryMagazine?.contents ?? 0).Append(':').Append(gun?.primaryMagazine?.ammoType?.shortname);
                if (item.contents != null) foreach (var child in item.contents.itemList.OrderBy(x => x.uid.Value))
                    data.Append('/').Append(child.uid.Value).Append(':').Append(child.amount).Append(':').Append(child.info.shortname);
            }
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(data.ToString())));
        }
        private void OpenChat(BasePlayer player, string command, string[] args) { ShowPreview(player); }
        [ConsoleCommand("shop.recycle")]
        private void OpenConsole(ConsoleSystem.Arg arg) { if (arg.Player() != null) ShowPreview(arg.Player()); }
        private void ShowPreview(BasePlayer player)
        {
            string error = CheckPlayer(player); if (error != null) { SendReply(player, error); return; }
            try
            {
                var quote = BuildPreview(player); previews[player.userID] = quote;
                if (quote.Lines.Count == 0 || quote.Total <= 0)
                { SendReply(player, Msg("Empty", player) + (quote.Skipped > 0 ? "\n" + Msg("SpaceSkipped", player) : "")); return; }
                CuiHelper.DestroyUi(player, Panel);
                var ui = new CuiElementContainer();
                ui.Add(new CuiPanel { Image = { Color = "0.08 0.10 0.13 0.98" }, RectTransform = { AnchorMin = "0.22 0.16", AnchorMax = "0.78 0.87" }, CursorEnabled = true }, "Overlay", Panel);
                string list = string.Join("\n", quote.Lines.Select(x => Msg("PreviewLine", player, x.Name, x.Amount, (x.Amount * x.Unit).ToString("0.####"))).ToArray());
                ui.Add(new CuiLabel { Text = { Text = Msg("PreviewTitle", player) + "\n\n" + list + "\n\n" + Msg("PreviewTotal", player, quote.Total.ToString("0.00")) + (quote.Skipped > 0 ? "\n" + Msg("PreviewSkipped", player, quote.Skipped) : ""), FontSize = quote.Lines.Count > 18 ? 12 : 15, Align = TextAnchor.UpperLeft }, RectTransform = { AnchorMin = "0.04 0.15", AnchorMax = "0.96 0.96" } }, Panel);
                ui.Add(new CuiButton { Button = { Command = "shop.recycle.confirm " + quote.Token, Color = "0.18 0.5 0.25 1" }, Text = { Text = Msg("Confirm", player, quote.Total.ToString("0.00")), FontSize = 16, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0.1 0.03", AnchorMax = "0.63 0.11" } }, Panel);
                ui.Add(new CuiButton { Button = { Command = "shop.recycle.cancel", Close = Panel, Color = "0.4 0.2 0.2 1" }, Text = { Text = Msg("Cancel", player), FontSize = 16, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0.68 0.03", AnchorMax = "0.9 0.11" } }, Panel);
                CuiHelper.AddUi(player, ui);
            }
            catch (Exception e) { PrintError("Quote failed: " + e.Message); SendReply(player, Msg("QuoteFailed", player) ); }
        }
        [ConsoleCommand("shop.recycle.cancel")]
        private void Cancel(ConsoleSystem.Arg arg)
        {
            var player = arg.Player(); if (player == null) return;
            previews.Remove(player.userID); CuiHelper.DestroyUi(player, Panel);
        }
        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player != null) { previews.Remove(player.userID); CuiHelper.DestroyUi(player, Panel); HideInventoryButton(player); queuedInventoryRefresh.Remove(player.userID); }
        }
        [ConsoleCommand("shop.recycle.confirm")]
        private void Confirm(ConsoleSystem.Arg arg)
        {
            var player = arg.Player(); if (player == null) return;
            string error = CheckPlayer(player); if (error != null) { SendReply(player, error); return; }
            Preview old;
            if (!previews.TryGetValue(player.userID, out old) || old.Token != arg.GetString(0) || old.Expires < DateTime.UtcNow)
            { SendReply(player, Msg("Expired", player) ); return; }
            var current = BuildPreview(player);
            if (old.Fingerprint != current.Fingerprint || old.Total != current.Total)
            { SendReply(player, Msg("Changed", player) ); ShowPreview(player); return; }
            previews.Remove(player.userID); CuiHelper.DestroyUi(player, Panel);
            error = Execute(player, current.Lines);
            SendReply(player, error ?? Msg("Success", player, current.Total.ToString("0.00")) );
        }
        private int CountSellable(BasePlayer player, string key)
        {
            if (CheckPlayer(player) != null) return 0;
            var containers = GUIShop.Call("GetRecyclingContainers", player) as List<ItemContainer>;
            if (containers == null) return 0;
            long count = 0;
            foreach (var container in containers) foreach (var item in container.itemList)
                if (QuoteItem(player, item, item.amount, key) != null) count += item.amount;
            return (int)Math.Min(int.MaxValue, count);
        }
        // GUIShop routes ordinary approved single-product sales through the same safe engine.
        private string SellSingle(BasePlayer player, string category, string key, int amount)
        {
            string error = CheckPlayer(player); if (error != null) return error;
            if (amount <= 0) return Msg("PositiveQuantity", player);
            var containers = GUIShop.Call("GetRecyclingContainers", player) as List<ItemContainer>;
            if (containers == null) return Msg("InventoryRules", player);
            var lines = new List<Line>(); int remaining = amount;
            foreach (var container in containers) foreach (var item in container.itemList.ToArray())
            {
                if (remaining <= 0) break;
                var line = QuoteItem(player, item, Math.Min(item.amount, remaining), key, category);
                if (line == null) continue;
                lines.Add(line); remaining -= line.Amount;
            }
            if (remaining != 0) return Msg("NotEnough", player);
            int skipped; FitPreservation(player, lines, out skipped);
            if (skipped != 0) return Msg("SpaceRequired", player);
            error = Execute(player, lines);
            if (error == null) SendReply(player, Msg("CreditSuccess", player, Payable(lines.Sum(x => x.Amount * x.Unit)).ToString("0.00")) );
            return error;
        }
        // Detached Items are not in a native save. The journal owns their complete
        // native payload before detachment; only exact same-process references may
        // resume automatically. A negative scene lookup never authorizes Item.Load.
        private const string EscrowStoreKey = "RustPve.ShopRecycling.Escrow.v1";
        private const string EscrowLeaseKey = "RustPve.ShopRecycling.Lease.v1";
        private const int MaximumEscrowTransactions = 256, MaximumEscrowBytes = 16 * 1024 * 1024;
        private const int MaximumEscrowTransactionBytes = 256 * 1024, MaximumEscrowTreeItems = 128;
        private readonly object escrowLease = new object();
        private readonly Dictionary<string, int> escrowSizes = new Dictionary<string, int>();
        private long escrowBytes;
        // Entry: map, epoch, owner, immutable source manifest, source refs, return refs,
        // native action receipts, current pure-data plan, save observed, in-flight lease,
        // private owner-preserving container (never published in the player's inventories).
        private Dictionary<string, object[]> EscrowStore()
        {
            var store = AppDomain.CurrentDomain.GetData(EscrowStoreKey) as Dictionary<string, object[]>;
            if (store == null) { store = new Dictionary<string, object[]>(); AppDomain.CurrentDomain.SetData(EscrowStoreKey, store); }
            return store;
        }
        private bool EscrowCurrent() => ReferenceEquals(AppDomain.CurrentDomain.GetData(EscrowLeaseKey), escrowLease);
        private void EnsureEscrowCurrent()
        {
            if (!EscrowCurrent() || !ready || !RecoveryWorldMatches()) throw new InvalidOperationException("Escrow instance or world changed.");
        }
        private static bool HasEscrow(Transaction tx) => tx.Escrow != null && tx.Escrow.Sources.Count != 0;
        private static string Digest(byte[] bytes)
        { using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(bytes)); }
        private static string SourceManifest(Escrow escrow)
            => Digest(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(escrow.Sources.Select(x => new { x.Uid, x.Payload, x.Body, x.Container, x.Slot, x.Amount, x.Ammo }))));
        private static int EscrowSize(Escrow escrow)
            => escrow == null ? 0 : escrow.Sources.Sum(x => (x.Payload?.Length ?? 0) + x.Ammo.Sum(a => a.Payload?.Length ?? 0) +
                (x.ObservedPayload?.Length ?? 0) + (x.ObservedAmmo?.Sum(a => a.Payload?.Length ?? 0) ?? 0)) + escrow.Returns.Sum(x => x.Payload?.Length ?? 0);
        private static void ValidateEscrow(Transaction tx)
        {
            var data = tx.Escrow; if (data == null) return;
            if (data.Version != 1 || data.Sources == null || data.Returns == null || data.Sources.Count > MaximumEscrowTreeItems ||
                data.Returns.Count > MaximumEscrowTreeItems || data.ReservedBytes < 0 || data.ReservedBytes > MaximumEscrowTransactionBytes ||
                EscrowSize(data) > MaximumEscrowTransactionBytes || data.Sources.Count != 0 && EscrowSize(data) > data.ReservedBytes)
                throw new Exception("Invalid recycling escrow size/version.");
            if (data.Sources.Count == 0)
            { if (!data.Complete || data.Returns.Count != 0) throw new Exception("Invalid completed escrow receipt."); return; }
            if (data.Manifest != SourceManifest(data) || data.Sources.Select(x => x.Uid).Distinct().Count() != data.Sources.Count ||
                data.Returns.Select(x => x.Uid).Distinct().Count() != data.Returns.Count)
                throw new Exception("Invalid recycling escrow manifest.");
            foreach (var source in data.Sources)
            {
                if (source.Ammo == null || source.Amount <= 0 || !tx.Lines.Any(x => x.Uid == source.Uid) ||
                    !new[] { "main", "belt", "wear" }.Contains(source.Container) || source.Payload == null || source.Body == null)
                    throw new Exception("Invalid recycling source proof.");
                using (var native = ProtoBuf.Item.Deserialize(Convert.FromBase64String(source.Payload)))
                    if (native.UID.Value != source.Uid || native.amount != source.Amount) throw new Exception("Native source payload identity mismatch.");
                if (source.ObservedPayload != null)
                    using (var native = ProtoBuf.Item.Deserialize(Convert.FromBase64String(source.ObservedPayload)))
                        if (native.UID.Value != source.Uid || native.amount != source.ObservedAmount || source.ObservedBody == null || source.ObservedAmmo == null)
                            throw new Exception("Observed native source payload identity mismatch.");
            }
            foreach (var receipt in data.Returns)
            {
                if (!data.Sources.Any(x => x.Uid == receipt.Source) || !new[] { "original", "remainder", "attachment", "ammo" }.Contains(receipt.Kind) ||
                    !new[] { "main", "belt", "wear" }.Contains(receipt.Target) || receipt.Amount <= 0)
                    throw new Exception("Invalid recycling return proof.");
                using (var native = ProtoBuf.Item.Deserialize(Convert.FromBase64String(receipt.Payload)))
                    if (native.UID.Value != receipt.Uid || native.amount != receipt.Amount) throw new Exception("Native return payload identity mismatch.");
            }
            if (data.Complete && (!data.PlanComplete || data.Returns.Any(x => !x.Delivered) || data.Sources.Any(x => !x.Applied)))
                throw new Exception("Incomplete recycling asset obligations marked complete.");
        }
        private void IndexEscrow(Transaction tx)
        {
            if (escrowSizes.TryGetValue(tx.Id, out int old)) { escrowBytes -= old; escrowSizes.Remove(tx.Id); }
            int size = tx.Escrow == null ? 0 : Math.Max(EscrowSize(tx.Escrow), tx.Escrow.ReservedBytes);
            if (size != 0) { escrowSizes.Add(tx.Id, size); escrowBytes += size; }
        }
        private static void NormalizeBody(ProtoBuf.Item data, bool intrinsic)
        {
            // Native NVG container callbacks turn off only IsOn; battery/condition and all other flags stay exact.
            // Keep the full original flag in Payload, normalize only the comparison copy.
            if (data.itemid == -1518883088) data.flags &= ~(int)Item.Flag.IsOn;
            data.slot = 0; data.worldEntity = default(NetworkableId); data.heldEntity = default(NetworkableId); data.ammoCount = 0;
            // The installed pooled protobuf reader alternates absent/empty string
            // defaults across reuse. Canonicalize equivalent empty values before hashing.
            if (string.IsNullOrEmpty(data.name)) data.name = null;
            if (string.IsNullOrEmpty(data.text)) data.text = null;
            if (string.IsNullOrEmpty(data.streamerName)) data.streamerName = null;
            if (data.ownership != null) foreach (var owner in data.ownership)
            { if (string.IsNullOrEmpty(owner.username)) owner.username = null; if (string.IsNullOrEmpty(owner.reason)) owner.reason = null; }
            if (intrinsic) data.contents = null;
            else if (data.contents?.contents != null) foreach (var child in data.contents.contents) NormalizeBody(child, false);
        }
        private static string NativePayload(Item item, out string body)
        {
            // Item.Save clears dirty on the entire tree. Preserve those flags; this
            // inspection must not suppress normal inventory/client updates.
            var dirty = new List<KeyValuePair<Item, bool>>(); var pending = new Stack<Item>(); pending.Push(item);
            while (pending.Count != 0)
            {
                var current = pending.Pop(); dirty.Add(new KeyValuePair<Item, bool>(current, current.dirty));
                if (dirty.Count > MaximumEscrowTreeItems) throw new Exception("Escrow item tree exceeds its limit.");
                if (current.contents != null) foreach (var child in current.contents.itemList) pending.Push(child);
            }
            try
            {
                using (var data = item.Save(true, false))
                {
                    byte[] payload = data.ToProtoBytes();
                    if (payload.Length > MaximumEscrowTransactionBytes / 2) throw new Exception("Escrow native payload exceeds its limit.");
                    // Normalize a deserialized copy: never unlink pooled children or
                    // instance data which still belongs to the native save result.
                    using (var copy = ProtoBuf.Item.Deserialize(payload))
                    {
                        var children = copy.contents;
                        try { NormalizeBody(copy, true); body = Digest(copy.ToProtoBytes()); }
                        finally { copy.contents = children; }
                    }
                    return Convert.ToBase64String(payload);
                }
            }
            finally { foreach (var pair in dirty) pair.Key.dirty = pair.Value; }
        }
        private static string ContainerName(BasePlayer player, ItemContainer container)
            => container == player.inventory.containerMain ? "main" : container == player.inventory.containerBelt ? "belt" : container == player.inventory.containerWear ? "wear" : null;
        private static ItemContainer ReturnContainer(BasePlayer player, string name)
            => name == "belt" ? player.inventory.containerBelt : name == "wear" ? player.inventory.containerWear : name == "main" ? player.inventory.containerMain : null;
        private static string HeldPayload(BaseEntity entity, out string body)
        {
            using (var message = new ProtoBuf.Entity())
            {
                entity.Save(new BaseNetworkable.SaveInfo { forDisk = true, msg = message });
                byte[] bytes = message.ToProtoBytes();
                if (bytes.Length > MaximumEscrowTransactionBytes / 2) throw new Exception("Held payload exceeds its limit.");
                using (var copy = ProtoBuf.Entity.Deserialize(bytes))
                    body = HeldBody(copy);
                return Convert.ToBase64String(bytes);
            }
        }
        private static string HeldBody(ProtoBuf.Entity copy)
        {
            var network = copy.baseNetworkable; var transform = copy.baseEntity; var parent = copy.parent;
            try { copy.baseNetworkable = null; copy.baseEntity = null; copy.parent = null; return Digest(copy.ToProtoBytes()); }
            finally { copy.baseNetworkable = network; copy.baseEntity = transform; copy.parent = parent; }
        }
        private static bool SupportedParentCallback(ItemMod mod)
        {
            if (mod == null || mod.GetType().Assembly != typeof(ItemMod).Assembly) return false;
            var method = mod.GetType().GetMethod("OnParentChanged", new[] { typeof(Item) });
            if (method == null) return false;
            var owner = method.DeclaringType;
            if (owner == typeof(ItemMod) || owner == typeof(ItemModEntity) || owner == typeof(ItemModSound)) return true;
            // Native food callbacks only refresh refrigeration at the same player's location.
            if (mod.GetType() == typeof(ItemModFoodSpoiling) && owner == typeof(ItemModFoodSpoiling)) return true;
            // NVG container changes may only turn their native IsOn flag off. Other action graphs stay blocked.
            if (mod.GetType() != typeof(ItemModActionContainerChange) || owner != typeof(ItemModActionContainerChange)) return false;
            var actions = ((ItemModActionContainerChange)mod).actions;
            return actions != null && actions.Length > 0 && actions.Length <= 8 && actions.All(action =>
                action != null && action.GetType() == typeof(ItemModSwitchFlag) && !((ItemModSwitchFlag)action).state &&
                ((ItemModSwitchFlag)action).flag == Item.Flag.IsOn);
        }
        private static void InspectEscrowTree(Item item, HashSet<ulong> ids, List<EscrowAmmo> ammo, int depth = 0)
        {
            if (item == null || !item.IsValid() || item.IsRemoved() || item.uid.Value == 0 || !ids.Add(item.uid.Value) ||
                ids.Count > MaximumEscrowTreeItems || depth > 16 || item.GetWorldEntity() != null)
                throw new Exception("Unsupported or ambiguous escrow item tree.");
            // Nontrivial parent callbacks can move/create associated assets. Do not
            // enter a paid transaction for a tree whose detachment is unproven.
            foreach (var mod in item.info.itemMods ?? new ItemMod[0])
            {
                if (!SupportedParentCallback(mod))
                    throw new Exception("Unsupported escrow parent callback: " + mod.GetType().FullName);
            }
            var held = item.GetHeldEntity();
            // The native building planner is a transient placement tool for doors/deployables.
            // Its absence in a backpack does not hide item-owned ammunition or equipment state.
            if (held == null && item.info.itemMods != null && item.info.itemMods.OfType<ItemModEntity>().Any(mod =>
                mod.playerOnlyEntity && mod.entityPrefab?.resourcePath != "assets/prefabs/tools/planner/building_planner.entity.prefab" &&
                !(item.info.shortname == "syringe.medical" && mod.entityPrefab?.resourcePath == "assets/prefabs/tools/medical syringe/syringe_medical.entity.prefab")))
                throw new Exception("Player equipment has not completed native held initialization.");
            EscrowAmmo saved = null;
            if (held is BaseProjectile gun)
            {
                if (gun.primaryMagazine == null || gun.primaryMagazine.contents < 0 || gun.primaryMagazine.contents > 10000 ||
                    gun.primaryMagazine.contents > 0 && gun.primaryMagazine.ammoType == null)
                    throw new Exception("Unsupported magazine state.");
                saved = new EscrowAmmo { Uid = item.uid.Value, Kind = "projectile", Type = gun.primaryMagazine.ammoType?.itemid ?? 0, Count = gun.primaryMagazine.contents };
            }
            else if (held is FlameThrower flame) saved = new EscrowAmmo { Uid = item.uid.Value, Kind = "flame", Count = flame.ammo };
            else if (held is Chainsaw saw) saved = new EscrowAmmo { Uid = item.uid.Value, Kind = "chainsaw", Count = saw.ammo };
            else if (held != null) saved = new EscrowAmmo { Uid = item.uid.Value, Kind = "native" };
            if (saved != null)
            {
                if (held.GetType().Assembly != typeof(BaseEntity).Assembly || held.IsDestroyed || held.net == null) throw new Exception("Unsupported or retired held entity.");
                saved.EntityUid = held.net.ID.Value; saved.Prefab = held.prefabID;
                saved.Payload = HeldPayload(held, out string body); saved.Body = body; ammo.Add(saved);
            }
            if (item.contents != null) foreach (var child in item.contents.itemList)
            { if (child.parent != item.contents) throw new Exception("Escrow child parent changed."); InspectEscrowTree(child, ids, ammo, depth + 1); }
        }
        private Escrow CaptureEscrow(BasePlayer player, Transaction tx, Dictionary<ulong, Item> items, bool historical = false)
        {
            var result = new Escrow(); var all = new HashSet<ulong>();
            foreach (var line in tx.Lines)
            {
                if (!items.TryGetValue(line.Uid, out var item)) continue;
                if (item.uid.Value != line.Uid || item.info.shortname != line.Shortname || item.skin != line.Skin || (item.name ?? "") != (line.CustomName ?? ""))
                    throw new Exception("Escrow item identity changed.");
                var source = new EscrowSource { Uid = line.Uid, Amount = item.amount, Container = ContainerName(player, item.parent), Slot = item.position };
                // Historical paid items can have moved to another container before
                // recovery. Fault isolation returns their property to this owner.
                if (source.Container == null)
                { if (!historical) throw new Exception("Recycling source left its owner's inventory."); source.Container = "main"; }
                InspectEscrowTree(item, all, source.Ammo);
                if (line.Amount < line.OriginalAmount && ((item.contents?.itemList.Count ?? 0) != 0 || source.Ammo.Any(x => x.Kind != "native")))
                    throw new Exception("Partial escrow requires an ordinary stack.");
                source.Payload = NativePayload(item, out string body); source.Body = body; result.Sources.Add(source);
            }
            if (result.Sources.Count == 0) throw new Exception("No exact source items for escrow.");
            result.Manifest = SourceManifest(result);
            // Reserve the full before-image plus the worst-case return before the
            // first detach/payment; preservation trees never grow during settlement.
            int slots = items.Values.Sum(PreservationSlotsForItem);
            int reserved = checked(EscrowSize(result) * 4 + slots * 2048 + tx.Lines.Count * 4096);
            if (slots > MaximumEscrowTreeItems || reserved > MaximumEscrowTransactionBytes || escrowSizes.Count >= MaximumEscrowTransactions || EscrowStore().Count >= MaximumEscrowTransactions || escrowBytes + reserved > MaximumEscrowBytes)
                throw new Exception("Recycling escrow capacity reached; operator reconciliation required.");
            result.ReservedBytes = reserved;
            return result;
        }
        private object[] NewCarrier(BasePlayer player, Transaction tx, Dictionary<ulong, Item> items)
        {
            var container = new ItemContainer(); container.ServerInitialize(null, MaximumEscrowTreeItems * 2); container.playerOwner = player;
            var held = new Dictionary<ulong, BaseEntity>(); var pending = new Stack<Item>(items.Values); int count = 0;
            while (pending.Count > 0)
            {
                var item = pending.Pop(); if (++count > MaximumEscrowTreeItems) throw new Exception("Escrow native reference tree exceeds its bound.");
                var entity = item.GetHeldEntity(); if (entity != null) held.Add(item.uid.Value, entity);
                if (item.contents != null) foreach (var child in item.contents.itemList) pending.Push(child);
            }
            var entry = new object[] { ledger.Map, ledger.Epoch, tx.Player, tx.Escrow.Manifest, items,
                new Dictionary<ulong, Item>(), new HashSet<string>(), JsonConvert.SerializeObject(tx.Escrow), false, null, container, held };
            EscrowStore().Add(tx.Id, entry); return entry;
        }
        private object[] Carrier(Transaction tx)
        {
            if (!EscrowStore().TryGetValue(tx.Id, out var entry)) return null;
            if (entry.Length != 12 || !Equals(entry[0], ledger.Map) || !Equals(entry[1], ledger.Epoch) || !Equals(entry[2], tx.Player) || !Equals(entry[3], tx.Escrow.Manifest))
                throw new Exception("Escrow carrier identity changed.");
            return entry;
        }
        private void SyncCarrier(Transaction tx, object[] entry)
        { EnsureEscrowCurrent(); tx.Escrow.SaveObserved |= (bool)entry[8]; entry[7] = JsonConvert.SerializeObject(tx.Escrow); }
        private void SaveEscrow(Transaction tx, object[] entry)
        { SyncCarrier(tx, entry); SaveLedger(tx); EnsureEscrowCurrent(); }
        private static void CheckReference(Item item, ulong uid)
        { if (item == null || item.uid.Value != uid || !item.IsValid() || item.IsRemoved()) throw new Exception("Escrow native identity retired."); }
        private static string TreeBody(string payload)
        {
            using (var data = ProtoBuf.Item.Deserialize(Convert.FromBase64String(payload)))
            { NormalizeBody(data, false); return Digest(data.ToProtoBytes()); }
        }
        private static void ValidateSource(Item item, EscrowSource source, object[] entry)
        {
            string current = NativePayload(item, out string body);
            if (body != (source.ObservedBody ?? source.Body) || TreeBody(current) != TreeBody(source.ObservedPayload ?? source.Payload))
                throw new Exception("Escrow item tree changed.");
            ValidateHeld(item, source, entry);
        }
        private void DetachEscrow(BasePlayer player, Transaction tx, object[] entry)
        {
            var roots = (Dictionary<ulong, Item>)entry[4]; var container = (ItemContainer)entry[10];
            foreach (var source in tx.Escrow.Sources)
            {
                EnsureEscrowCurrent(); if (!roots.TryGetValue(source.Uid, out var item)) continue; CheckReference(item, source.Uid);
                var previous = item.parent;
                ValidateHeld(item, source, entry); EnsureEscrowCurrent();
                DeactivateEscrowTree(player, item, source, entry);
                CheckReference(item, source.Uid);
                if (item.parent != previous) throw new Exception("Escrow source moved during deactivation.");
                if (item.parent != container) item.SetParent(container, player);
                EnsureEscrowCurrent(); CheckReference(item, source.Uid);
                if (item.parent != container || !container.itemList.Contains(item) || item.GetWorldEntity() != null || ReferenceEquals(player.GetActiveItem(), item)) throw new Exception("Escrow source was not isolated.");
                ValidateSource(item, source, entry);
                EnsureEscrowCurrent(); CheckReference(item, source.Uid);
                if (item.parent != container || !container.itemList.Contains(item)) throw new Exception("Escrow source moved during validation.");
            }
        }
        private static void ValidateHeld(Item item, EscrowSource source, object[] entry)
        {
            var pending = new Stack<Item>(); pending.Push(item);
            while (pending.Count != 0)
            {
                var current = pending.Pop(); var saved = (source.ObservedAmmo ?? source.Ammo).FirstOrDefault(x => x.Uid == current.uid.Value);
                if (saved != null)
                {
                    var held = ExactHeld(current, saved, entry);
                    if (saved.Kind == "projectile" && held is BaseProjectile gun)
                    {
                        if (gun.primaryMagazine == null || (gun.primaryMagazine.ammoType?.itemid ?? 0) != saved.Type || gun.primaryMagazine.contents != saved.Count)
                            throw new Exception("Original magazine changed.");
                    }
                    else if (saved.Kind == "flame" && held is FlameThrower flame) { if (flame.ammo != saved.Count) throw new Exception("Original fuel changed."); }
                    else if (saved.Kind == "chainsaw" && held is Chainsaw saw) { if (saw.ammo != saved.Count) throw new Exception("Original fuel changed."); }
                    else if (saved.Kind != "native") throw new Exception("Original held entity is unavailable.");
                    if (held == null) throw new Exception("Original held entity disappeared.");
                    HeldPayload(held, out string body); if (body != saved.Body) throw new Exception("Native held state changed.");
                    if (!ReferenceEquals(ExactHeld(current, saved, entry), held)) throw new Exception("Held identity changed during native save.");
                }
                else if (current.GetHeldEntity() != null) throw new Exception("Unexpected held entity appeared after source capture.");
                if (current.contents != null) foreach (var child in current.contents.itemList) pending.Push(child);
            }
        }
        private static BaseEntity ExactHeld(Item item, EscrowAmmo saved, object[] entry)
        {
            CheckReference(item, saved.Uid); var held = item.GetHeldEntity();
            if (held == null || held.IsDestroyed || held.net == null || held.net.ID.Value != saved.EntityUid || held.prefabID != saved.Prefab ||
                !((Dictionary<ulong, BaseEntity>)entry[11]).TryGetValue(saved.Uid, out var original) || !ReferenceEquals(held, original))
                throw new Exception("Original held native identity changed.");
            return held;
        }
        private static BaseEntity ExactRootHeld(Item item, EscrowSource source, object[] entry)
        {
            var saved = (source.ObservedAmmo ?? source.Ammo).FirstOrDefault(x => x.Uid == item.uid.Value);
            if (saved != null) return ExactHeld(item, saved, entry);
            if (item.GetHeldEntity() != null) throw new Exception("Unexpected held entity appeared after source capture.");
            return null;
        }
        private void DeactivateEscrowTree(BasePlayer player, Item root, EscrowSource source, object[] entry)
        {
            var pending = new Stack<Tuple<Item, ulong, ItemContainer>>(); pending.Push(Tuple.Create(root, root.uid.Value, root.parent)); int count = 0;
            while (pending.Count != 0)
            {
                var row = pending.Pop(); var item = row.Item1;
                if (++count > MaximumEscrowTreeItems) throw new Exception("Escrow deactivation tree exceeds its bound.");
                EnsureEscrowCurrent(); CheckReference(item, row.Item2);
                if (item.parent != row.Item3) throw new Exception("Escrow child moved during deactivation.");
                if (item.contents != null) foreach (var child in item.contents.itemList) pending.Push(Tuple.Create(child, child.uid.Value, item.contents));
                if (ReferenceEquals(player.GetActiveItem(), item)) { player.UpdateActiveItem(default(ItemId)); EnsureEscrowCurrent(); }
                if (ExactRootHeld(item, source, entry) is HeldEntity held) { held.SetHeld(false); EnsureEscrowCurrent(); }
                CheckReference(item, row.Item2); ExactRootHeld(item, source, entry);
                if (item.parent != row.Item3) throw new Exception("Escrow child moved during deactivation.");
            }
        }
        private void PlanEscrowReturns(Transaction tx, object[] entry)
        {
            if (tx.Escrow.PlanComplete) return;
            var roots = (Dictionary<ulong, Item>)entry[4]; var returns = (Dictionary<ulong, Item>)entry[5]; var container = (ItemContainer)entry[10];
            if (returns.Keys.Any(uid => !tx.Escrow.Returns.Any(x => x.Uid == uid)))
                throw new Exception("An unfrozen native preservation result is held for manual recovery; no second item allocated.");
            foreach (var source in tx.Escrow.Sources)
            {
                var item = roots[source.Uid]; CheckReference(item, source.Uid);
                var line = tx.Lines.First(x => x.Uid == source.Uid);
                if (tx.Escrow.ReturningWhole || line.Amount < line.OriginalAmount)
                {
                    int amount = tx.Escrow.ReturningWhole ? source.ObservedAmount > 0 ? source.ObservedAmount : source.Amount : line.OriginalAmount - line.Amount;
                    if (tx.Escrow.Returns.Any(x => x.Uid == source.Uid)) continue;
                    using (var data = ProtoBuf.Item.Deserialize(Convert.FromBase64String(source.ObservedPayload ?? source.Payload)))
                    {
                        data.amount = amount;
                        tx.Escrow.Returns.Add(new EscrowReturn { Uid = source.Uid, Source = source.Uid, Kind = tx.Escrow.ReturningWhole ? "original" : "remainder",
                            Payload = Convert.ToBase64String(data.ToProtoBytes()), Amount = amount, Target = source.Container, Slot = source.Slot });
                    }
                    returns[source.Uid] = item;
                }
                else
                {
                    if (item.contents != null) foreach (var child in item.contents.itemList.ToArray())
                    {
                        if (tx.Escrow.Returns.Any(x => x.Uid == child.uid.Value)) continue;
                        string payload = NativePayload(child, out _);
                        tx.Escrow.Returns.Add(new EscrowReturn { Uid = child.uid.Value, Source = source.Uid, Kind = "attachment", Payload = payload, Amount = child.amount, Target = "main" });
                        returns.Add(child.uid.Value, child);
                    }
                    var ammunition = source.Ammo.FirstOrDefault(x => x.Uid == source.Uid && x.Kind == "projectile");
                    if (ammunition?.Count > 0)
                    {
                        var definition = ItemManager.FindItemDefinition(ammunition.Type);
                        if (definition == null) throw new Exception("Original ammunition definition missing.");
                        for (int remaining = ammunition.Count - tx.Escrow.Returns.Where(x => x.Source == source.Uid && x.Kind == "ammo").Sum(x => x.Amount); remaining > 0;)
                        {
                            if (tx.Escrow.Returns.Count >= MaximumEscrowTreeItems) throw new Exception("Escrow return item limit reached.");
                            int chunk = Math.Min(remaining, Math.Max(1, definition.stackable));
                            var ammo = ItemManager.Create(definition, chunk);
                            if (ammo == null) throw new Exception("Ammunition preservation failed.");
                            returns.Add(ammo.uid.Value, ammo);
                            CheckReference(ammo, ammo.uid.Value);
                            if (ammo.info != definition || ammo.amount != chunk) throw new Exception("Native ammunition result changed.");
                            tx.Escrow.Returns.Add(new EscrowReturn { Uid = ammo.uid.Value, Source = source.Uid, Kind = "ammo", Payload = NativePayload(ammo, out _), Amount = chunk, Target = "main" });
                            // Claim the exact native result before checking for reload:
                            // the old call stack may be returning from a plugin hook.
                            if (ReferenceEquals(entry[9], escrowLease)) entry[7] = JsonConvert.SerializeObject(tx.Escrow);
                            EnsureEscrowCurrent();
                            if (ammo.parent != null || ammo.GetWorldEntity() != null) throw new Exception("New preservation ammunition left escrow.");
                            ammo.SetParent(container, null); EnsureEscrowCurrent();
                            SyncCarrier(tx, entry); remaining -= chunk;
                        }
                    }
                }
            }
            if (tx.Escrow.Returns.Count > MaximumEscrowTreeItems || EscrowSize(tx.Escrow) > tx.Escrow.ReservedBytes) throw new Exception("Escrow return plan exceeds its reservation.");
            tx.Escrow.PlanComplete = true; SaveEscrow(tx, entry);
        }
        private void ConsumeEscrow(Transaction tx, object[] entry)
        {
            var roots = (Dictionary<ulong, Item>)entry[4]; var returns = (Dictionary<ulong, Item>)entry[5]; var actions = (HashSet<string>)entry[6]; var container = (ItemContainer)entry[10];
            foreach (var source in tx.Escrow.Sources)
            {
                if (source.Applied || actions.Contains("applied:" + source.Uid)) { source.Applied = true; continue; }
                EnsureEscrowCurrent(); var item = roots[source.Uid]; CheckReference(item, source.Uid);
                if (item.parent != container || item.amount != (source.ObservedAmount > 0 ? source.ObservedAmount : source.Amount)) throw new Exception("Escrow source changed before consumption.");
                ValidateSource(item, source, entry); EnsureEscrowCurrent();
                var line = tx.Lines.First(x => x.Uid == source.Uid);
                if (!tx.Escrow.ReturningWhole && source.Amount != line.OriginalAmount) throw new Exception("Escrow quantity requires operator review.");
                if (!tx.Escrow.ReturningWhole && line.Amount == line.OriginalAmount)
                {
                    foreach (var receipt in tx.Escrow.Returns.Where(x => x.Source == source.Uid && x.Kind == "attachment"))
                    {
                        var child = returns[receipt.Uid]; CheckReference(child, receipt.Uid); child.SetParent(container, null); EnsureEscrowCurrent();
                        if (child.parent != container) throw new Exception("Attachment did not enter return escrow.");
                    }
                    if ((item.contents?.itemList.Count ?? 0) != 0) throw new Exception("Unplanned escrow child remains.");
                    ValidateHeld(item, source, entry); EnsureEscrowCurrent();
                    // The source stays inaccessible throughout preservation and removal.
                    // Its native ammo is represented by the already-durable return plan.
                    if (item.GetHeldEntity() is BaseProjectile gun) gun.primaryMagazine.contents = 0;
                    actions.Add("consume:" + source.Uid); item.Remove(); EnsureEscrowCurrent();
                    if (item.uid.Value == source.Uid && !item.IsRemoved()) throw new Exception("Escrow source removal failed.");
                }
                else if (!tx.Escrow.ReturningWhole)
                {
                    actions.Add("consume:" + source.Uid); item.amount -= line.Amount; item.MarkDirty(); EnsureEscrowCurrent();
                    if (item.uid.Value != source.Uid || item.amount != source.Amount - line.Amount) throw new Exception("Escrow deduction changed during callback.");
                }
                actions.Add("applied:" + source.Uid); source.Applied = true; SyncCarrier(tx, entry);
            }
            SaveEscrow(tx, entry);
        }
        private void DeliverEscrow(BasePlayer player, Transaction tx, object[] entry)
        {
            var returns = (Dictionary<ulong, Item>)entry[5]; var actions = (HashSet<string>)entry[6];
            foreach (var receipt in tx.Escrow.Returns)
            {
                if (receipt.Delivered || actions.Contains("delivered:" + receipt.Uid)) { receipt.Delivered = true; continue; }
                EnsureEscrowCurrent(); var item = returns[receipt.Uid]; CheckReference(item, receipt.Uid);
                if (actions.Contains("return:" + receipt.Uid))
                {
                    if (ContainerName(player, item.parent) == null) throw new Exception("Previous native return is uncertain; no duplicate delivery.");
                }
                else
                {
                    if (item.parent != (ItemContainer)entry[10] || item.amount != receipt.Amount) throw new Exception("Return item left escrow before delivery.");
                    string payload = NativePayload(item, out _);
                    if (TreeBody(payload) != TreeBody(receipt.Payload)) throw new Exception("Return item changed before delivery.");
                    var target = ReturnContainer(player, receipt.Target);
                    if (target == null) throw new Exception("Return inventory unavailable.");
                    int slot = receipt.Slot;
                    if (slot < 0 || slot >= target.capacity || target.itemList.Any(x => x.position == slot))
                    { slot = 0; while (slot < target.capacity && target.itemList.Any(x => x.position == slot)) slot++; }
                    if (slot >= target.capacity || !item.CanMoveTo(player, target, slot)) throw new Exception("Return inventory is full or changed.");
                    EnsureEscrowCurrent();
                    if (receipt.Kind != "ammo") ValidateHeld(item, tx.Escrow.Sources.First(x => x.Uid == receipt.Source), entry);
                    // Durable plan precedes the native handoff; mark the in-flight
                    // operation before callbacks can unload/reload this instance.
                    SaveEscrow(tx, entry); actions.Add("return:" + receipt.Uid);
                    item.position = slot; item.SetParent(target, player);
                    EnsureEscrowCurrent(); CheckReference(item, receipt.Uid);
                    if (item.parent != target || !target.itemList.Contains(item)) throw new Exception("Native return did not retain its original item.");
                }
                actions.Add("delivered:" + receipt.Uid); receipt.Delivered = true; SaveEscrow(tx, entry);
            }
        }
        private void FinishEscrow(BasePlayer player, Transaction tx, object[] entry)
        {
            bool nested = ReferenceEquals(entry[9], escrowLease);
            if (entry[9] != null && !nested) throw new Exception("Escrow native operation still in flight.");
            entry[9] = escrowLease;
            try
            {
                EnsureEscrowCurrent();
                if (tx.Escrow.ColdReview || !tx.Escrow.ReturningWhole && tx.Escrow.Sources.Any(x => x.ObservedPayload != null))
                    throw new Exception("Changed/cold escrow requires explicit item reconciliation; no automatic debit or return.");
                foreach (var source in tx.Escrow.Sources.Where(x => !x.Applied && !((HashSet<string>)entry[6]).Contains("applied:" + x.Uid)))
                {
                    var item = ((Dictionary<ulong, Item>)entry[4])[source.Uid]; CheckReference(item, source.Uid);
                    if (item.parent != (ItemContainer)entry[10]) throw new Exception("Escrow source left isolation before settlement.");
                    ValidateSource(item, source, entry); EnsureEscrowCurrent();
                }
                PlanEscrowReturns(tx, entry); ConsumeEscrow(tx, entry); DeliverEscrow(player, tx, entry);
                tx.Escrow.Complete = true; tx.Escrow.Fault = null;
                tx.Phase = tx.Escrow.ReturningWhole ? "Cancelled" : "Done";
                SaveEscrow(tx, entry);
                // No remaining item entitlement for a paid, full disposal without
                // returns. Keep its small UID/amount receipt for existing replay.
                if (!tx.Escrow.ReturningWhole && tx.Escrow.Returns.Count == 0)
                { tx.Escrow.Sources.Clear(); tx.Escrow.Manifest = null; tx.Escrow.ReservedBytes = 0; SaveLedger(tx); }
                EscrowStore().Remove(tx.Id);
            }
            finally { if (!nested && ReferenceEquals(entry[9], escrowLease)) entry[9] = null; }
        }
        private void PauseEscrow(Transaction tx, object[] entry, Exception error)
        {
            if (!EscrowCurrent()) return;
            if (!RecoveryWorldMatches())
            { ready = healthy = false; PrintError("Escrow world changed; old evidence retained without further native or journal operations: " + tx.Id); return; }
            if (entry != null)
            {
                // A synchronous plugin callback may have moved the still-unsettled
                // source. Do not expose already-paid goods after detecting it.
                var roots = (Dictionary<ulong, Item>)entry[4]; var container = (ItemContainer)entry[10];
                foreach (var source in tx.Escrow.Sources)
                    if (!source.Applied && roots.TryGetValue(source.Uid, out var item) && item != null && item.uid.Value == source.Uid && item.IsValid() && !item.IsRemoved() && item.parent != container)
                    {
                        try
                        {
                            var line = tx.Lines.First(x => x.Uid == source.Uid);
                            if (item.info.shortname != line.Shortname || item.skin != line.Skin || (item.name ?? "") != (line.CustomName ?? "")) continue;
                            var owner = container.playerOwner;
                            ExactRootHeld(item, source, entry);
                            if (owner != null && ReferenceEquals(owner.GetActiveItem(), item)) owner.UpdateActiveItem(default(ItemId));
                            EnsureEscrowCurrent(); if (ExactRootHeld(item, source, entry) is HeldEntity held) held.SetHeld(false);
                            EnsureEscrowCurrent(); ExactRootHeld(item, source, entry);
                            EnsureEscrowCurrent(); CheckReference(item, source.Uid); item.SetParent(container, owner);
                            EnsureEscrowCurrent(); CheckReference(item, source.Uid);
                            if (item.parent != container) throw new Exception("Fault source isolation failed.");
                        }
                        catch (Exception isolation) { PrintError("Escrow stop-loss requires operator intervention " + tx.Id + ": " + isolation.Message); }
                    }
            }
            tx.Escrow.Fault = error.Message;
            if (tx.Phase != "Paid") tx.Phase = "Review";
            try { if (entry != null) SyncCarrier(tx, entry); if (healthy) SaveLedger(tx); } catch { }
            PrintError("Escrow held for review " + tx.Id + ": " + error.Message);
        }
        private readonly HashSet<ulong> deferredEscrows = new HashSet<ulong>();
        private bool QuarantineReviews(BasePlayer player)
        {
            if (!pendingPlayers.TryGetValue(player.UserIDString, out var pending)) return true;
            var reviews = pending.Select(id => transactionsById[id]).Where(tx => (tx.Phase == "Review" || tx.Phase == "Crediting") && !HasEscrow(tx)).ToList();
            if (reviews.Count == 0) return true;
            var items = new Dictionary<ulong, Item>(); var missing = new HashSet<ulong>();
            foreach (var tx in reviews) foreach (var line in tx.Lines)
            { var item = InventoryRecoveryItem(player, line.Uid); if (item == null) missing.Add(line.Uid); else items[line.Uid] = item; }
            FindWorldRecoveryItems(missing, items);
            foreach (var tx in reviews)
            {
                IsolateRecoveryFailure(player, tx, items, new Exception("Historical payment/consumption requires operator reconciliation."));
                if (!healthy) break;
            }
            return false;
        }
        private void DeferEscrows(BasePlayer player)
        {
            if (!deferredEscrows.Add(player.userID)) return;
            NextTick(() => { deferredEscrows.Remove(player.userID); if (EscrowCurrent() && ready && healthy) Recover(player); });
        }
        private bool ResumeEscrows(BasePlayer player, Dictionary<ulong, Item> observed = null, string only = null)
        {
            if (!pendingPlayers.TryGetValue(player.UserIDString, out var pending)) return true;
            // Bounded independently of historical receipts: at most 256 retained escrows.
            var ids = escrowSizes.Keys.Where(id => pending.Contains(id) && (only != null ? id == only : transactionsById[id].Phase != "Paid")).OrderBy(id => transactionsById[id].Lines[0].Uid)
                .ThenByDescending(id => transactionsById[id].Lines[0].OriginalAmount).ToArray();
            if (observed == null && ids.Any(id => Carrier(transactionsById[id]) == null))
            {
                observed = new Dictionary<ulong, Item>(); var missing = new HashSet<ulong>();
                foreach (string id in ids) foreach (var source in transactionsById[id].Escrow.Sources)
                { var item = InventoryRecoveryItem(player, source.Uid); if (item == null) missing.Add(source.Uid); else observed[source.Uid] = item; }
                FindWorldRecoveryItems(missing, observed);
            }
            foreach (string id in ids)
            {
                if (!pending.Contains(id)) continue;
                var tx = transactionsById[id]; if (!HasEscrow(tx)) continue;
                object[] entry = null;
                try
                {
                    entry = Carrier(tx);
                    if (entry != null && entry[9] != null) { DeferEscrows(player); return false; }
                    if (entry == null)
                    {
                        tx.Escrow.ColdReview = true;
                        // Never instantiate a missing UID from a durable payload.
                        // An unresolved cold escrow needs operator reconciliation.
                        var items = new Dictionary<ulong, Item>();
                        foreach (var source in tx.Escrow.Sources)
                        {
                            var item = InventoryRecoveryItem(player, source.Uid);
                            if (item == null && observed != null && observed.TryGetValue(source.Uid, out var cached) && RecoveryItemPresent(cached, source.Uid)) item = cached;
                            if (item != null) items[source.Uid] = item;
                        }
                        // Completed ordinary partial stacks keep the original
                        // restart quantity-chain semantics. No new asset is loaded.
                        if (tx.Escrow.Complete && !tx.Escrow.ReturningWhole && tx.Escrow.Sources.All(source =>
                            source.Ammo.Count == 0 && tx.Lines.First(x => x.Uid == source.Uid).Amount < source.Amount) &&
                            items.Values.All(item => (item.contents?.itemList.Count ?? 0) == 0))
                        {
                            var satisfied = new HashSet<ulong>();
                            foreach (var pair in items)
                            {
                                if (!lockedItems.TryGetValue(pair.Key, out var refs) || refs.Count < 2) continue;
                                var chain = RecoveryChain(pair.Key); int current = chain.FindIndex(x => x.Key.Id == tx.Id);
                                int applied = chain.FindIndex(x => x.Value.OriginalAmount - x.Value.Amount == pair.Value.amount);
                                if (applied >= current && current >= 0) satisfied.Add(pair.Key);
                            }
                            try { Finish(player, tx, items, satisfied); tx.Escrow.ColdReview = false; tx.Phase = "Done"; SaveLedger(tx); continue; }
                            catch (Exception error)
                            {
                                // The retained source before-image remains immutable;
                                // isolate the exact current quantity, never guess debit.
                                foreach (var source in tx.Escrow.Sources)
                                    if (items.TryGetValue(source.Uid, out var current))
                                    {
                                        source.ObservedAmmo = new List<EscrowAmmo>(); InspectEscrowTree(current, new HashSet<ulong>(), source.ObservedAmmo);
                                        source.ObservedPayload = NativePayload(current, out string body); source.ObservedBody = body; source.ObservedAmount = current.amount;
                                    }
                                entry = NewCarrier(player, tx, items); entry[9] = escrowLease;
                                try { SaveLedger(tx); } catch (Exception storage) { PrintError("Cold escrow payload storage failed; exact runtime items remain held: " + storage.Message); }
                                try { DetachEscrow(player, tx, entry); } finally { entry[9] = null; }
                                throw new Exception("Cold partial quantity needs operator review: " + error.Message);
                            }
                        }
                        bool unsettled = false;
                        foreach (var source in tx.Escrow.Sources)
                        {
                            if (!items.TryGetValue(source.Uid, out var item)) continue;
                            var line = tx.Lines.First(x => x.Uid == source.Uid);
                            if (item.info.shortname != line.Shortname || item.skin != line.Skin || (item.name ?? "") != (line.CustomName ?? ""))
                                throw new Exception("Cold escrow UID identity conflicts; original payload retained.");
                            if (line.Amount < line.OriginalAmount && item.amount == line.OriginalAmount - line.Amount) { items.Remove(source.Uid); continue; }
                            source.ObservedAmmo = new List<EscrowAmmo>(); InspectEscrowTree(item, new HashSet<ulong>(), source.ObservedAmmo);
                            source.ObservedPayload = NativePayload(item, out string body); source.ObservedBody = body; source.ObservedAmount = item.amount;
                            unsettled = true;
                        }
                        if (!unsettled && tx.Escrow.Complete)
                        { tx.Escrow.ColdReview = false; tx.Phase = tx.Escrow.ReturningWhole ? "Cancelled" : "Done"; SaveLedger(tx); continue; }
                        if (items.Count != 0)
                        {
                            // No unproven cold return or debit: retain both before-images.
                            tx.Escrow.Fault = "Cold escrow requires operator reconciliation.";
                            entry = NewCarrier(player, tx, items); entry[9] = escrowLease;
                            try { SaveLedger(tx); } catch (Exception storage) { PrintError("Cold escrow payload storage failed; exact runtime items remain held: " + storage.Message); }
                            try { DetachEscrow(player, tx, entry); } finally { entry[9] = null; }
                        }
                        throw new Exception("Cold escrow requires operator reconciliation; missing items were not recreated.");
                    }
                    var progress = JsonConvert.DeserializeObject<Escrow>((string)entry[7]);
                    if (progress == null || progress.Manifest != tx.Escrow.Manifest || SourceManifest(progress) != tx.Escrow.Manifest)
                        throw new Exception("Escrow handover manifest mismatch.");
                    var durable = tx.Escrow; tx.Escrow = progress;
                    try { ValidateEscrow(tx); } catch { tx.Escrow = durable; throw; }
                    if (tx.Escrow.Fault != null || tx.Phase == "Crediting" || tx.Phase == "Review") return false;
                    if (tx.Phase == "Prepared") { tx.Escrow.ReturningWhole = true; tx.Phase = "Returning"; SaveEscrow(tx, entry); }
                    if (tx.Phase == "Paid" || tx.Phase == "Returning") { SaveEscrow(tx, entry); FinishEscrow(player, tx, entry); }
                }
                catch (Exception error) { PauseEscrow(tx, entry, error); return false; }
            }
            return true;
        }
        private void IsolateRecoveryFailure(BasePlayer player, Transaction tx, Dictionary<ulong, Item> items, Exception error)
        {
            object[] entry = null;
            try
            {
                var exact = items.Where(x => RecoveryItemPresent(x.Value, x.Key) && tx.Lines.Any(l => l.Uid == x.Key &&
                    l.Shortname == x.Value.info.shortname && l.Skin == x.Value.skin && (l.CustomName ?? "") == (x.Value.name ?? "")))
                    .ToDictionary(x => x.Key, x => x.Value);
                if (exact.Count == 0) throw new Exception("No provable current item to isolate.");
                tx.Escrow = CaptureEscrow(player, tx, exact, true);
                entry = NewCarrier(player, tx, exact); entry[9] = escrowLease;
                try { SaveLedger(tx); } catch (Exception storage) { PrintError("Recovery payload storage failed; exact runtime items remain held: " + storage.Message); }
                DetachEscrow(player, tx, entry);
            }
            catch (Exception isolation) { PrintError("Recovery isolation " + tx.Id + ": " + isolation.Message); }
            finally { if (entry != null) entry[9] = null; }
            if (HasEscrow(tx)) PauseEscrow(tx, entry, error);
            else { tx.Phase = "Review"; try { SaveLedger(tx); } catch { } PrintError("Recovery requires review " + tx.Id + ": " + error.Message); }
        }
        private string Execute(BasePlayer player, List<Line> lines)
        {
            double amount = Payable(lines.Sum(x => x.Amount * x.Unit));
            if (double.IsNaN(amount) || double.IsInfinity(amount)) return Msg("InvalidAmount", player);
            if (lines.Count == 0 || amount <= 0) return Msg("BelowCent", player);
            if (SaveRestore.IsSaving || !EscrowCurrent()) return Msg("Busy", player);
            busy.Add(player.userID);
            Transaction tx = null;
            object[] carrier = null;
            try
            {
                if (!BankReady()) return Msg("ServiceUnavailable", player);
                if (!AccountSnapshot.TryNumber(Economics.Call("Balance", player.UserIDString), out decimal before) ||
                    !AccountSnapshot.TryNumber(amount, out decimal credit)) return Msg("BalanceUnavailable", player);
                EnsureEscrowCurrent();
                decimal expected;
                try { expected = checked(before + credit); } catch { return Msg("BalanceOverflow", player); }
                if (credit <= 0 || !AccountSnapshot.TryNumber((double)expected, out decimal represented) || represented != expected)
                    return Msg("BalanceOverflow", player);
                if (!GUIShop.Call<bool>("CanRecyclingCredit", player, amount)) return Msg("BalanceCap", player);
                EnsureEscrowCurrent();
                if (lines.Any(x => x.Item == null || x.Item.uid.Value != x.Uid || x.Item.amount != x.OriginalAmount)) return Msg("Changed", player);
                tx = new Transaction { Id = Guid.NewGuid().ToString("N"), Player = player.UserIDString, Phase = "Prepared", Amount = amount,
                    Before = (double)before, After = (double)expected, Lines = lines };
                try { tx.Escrow = CaptureEscrow(player, tx, lines.ToDictionary(x => x.Uid, x => x.Item)); }
                catch (Exception ex) { PrintWarning("Recycling item retained before payment: " + ex.Message); tx = null; return Msg("UnsupportedItem", player); }
                EnsureEscrowCurrent();
                ValidateEscrow(tx);
                if (lines.Any(x => x.Item.uid.Value != x.Uid || x.Item.amount != x.OriginalAmount || ContainerName(player, x.Item.parent) == null))
                    throw new Exception("Recycling source changed during inspection.");
                ledger.Transactions.Add(tx); SaveLedger(tx);
                carrier = NewCarrier(player, tx, lines.ToDictionary(x => x.Uid, x => x.Item)); carrier[9] = escrowLease;
                DetachEscrow(player, tx, carrier);
                tx.Phase = "Crediting"; SaveEscrow(tx, carrier);
                object deposited = Economics.Call("Deposit", player.UserIDString, amount);
                EnsureEscrowCurrent();
                bool known = AccountSnapshot.TryNumber(Economics.Call("Balance", player.UserIDString), out decimal after);
                EnsureEscrowCurrent();
                if (!Equals(deposited, true) || !known || after != expected)
                {
                    if (Equals(deposited, false) && known && after == before)
                    {
                        tx.Escrow.ReturningWhole = true; tx.Phase = "Returning"; SaveEscrow(tx, carrier);
                        FinishEscrow(player, tx, carrier); return Msg("DepositFailed", player);
                    }
                    bankFailed = true; PrintError("Recycling credit needs review: " + tx.Id); return Msg("CreditReview", player);
                }
                Economics.Call("OnServerSave");
                EnsureEscrowCurrent();
                if (!AccountSnapshot.Matches(Path.Combine(Interface.Oxide.DataDirectory, "Economics.json"),
                    new Dictionary<string, decimal> { [tx.Player] = expected }, out long bytes))
                    throw new Exception("Economics durable credit could not be verified");
                largestBankSnapshot = Math.Max(largestBankSnapshot, bytes);
                tx.Phase = "Paid"; SaveEscrow(tx, carrier);
                FinishEscrow(player, tx, carrier);
                foreach (var line in lines) GUIShop.Call("RecordRecyclingSale", player, line.Shortname, line.Unit, line.Amount);
                return null;
            }
            catch (Exception e)
            {
                if (tx?.Phase == "Crediting") bankFailed = true;
                if (tx?.Escrow != null && carrier != null) PauseEscrow(tx, carrier, e);
                PrintError("Recycling transaction paused " + (tx?.Id ?? "before preparation") + ": " + e.Message);
                return Msg("TransactionReview", player);
            }
            finally
            {
                if (carrier != null && ReferenceEquals(carrier[9], escrowLease)) carrier[9] = null;
                busy.Remove(player.userID); if (EscrowCurrent()) RefreshInventoryButton(player);
            }
        }
        private void Finish(BasePlayer player, Transaction tx, Dictionary<ulong, Item> restored = null, HashSet<ulong> absent = null)
        {
            var main = player.inventory.containerMain;
            var found = new List<KeyValuePair<Line, Item>>();
            foreach (var line in tx.Lines)
            {
                if (absent != null && absent.Contains(line.Uid)) continue;
                var item = new[] { main, player.inventory.containerBelt, player.inventory.containerWear }
                    .Where(x => x != null).SelectMany(x => x.itemList).FirstOrDefault(x => x != null && x.uid.Value == line.Uid && x.IsValid());
                if (item == null && restored != null) restored.TryGetValue(line.Uid, out item);
                if (item == null) continue; // Already consumed. Never recreate or re-credit.
                if (item.uid.Value != line.Uid || !item.IsValid()) throw new Exception("Recovery item reference retired");
                if (item.info.shortname != line.Shortname || item.skin != line.Skin || (item.name ?? "") != (line.CustomName ?? "")) throw new Exception("Recovery identity mismatch");
                if (item.amount == line.OriginalAmount - line.Amount && line.Amount < line.OriginalAmount) continue;
                if (item.amount != line.OriginalAmount) throw new Exception("Recovery quantity changed");
                found.Add(new KeyValuePair<Line, Item>(line, item));
            }
            int required = found.Sum(x => PreservationSlotsForItem(x.Value));
            if (required > main.capacity - main.itemList.Count + found.Count(x => x.Value.parent == main && x.Key.Amount == x.Key.OriginalAmount))
                throw new Exception("Recovery needs free main inventory space");
            var detached = new List<Tuple<Item, ItemContainer, int>>();
            var moved = new List<Tuple<Item, ItemContainer>>();
            var ammunition = new List<Tuple<BaseProjectile, int, Item>>();
            try
            {
                foreach (var pair in found) if (pair.Key.Amount == pair.Key.OriginalAmount)
                {
                    detached.Add(Tuple.Create(pair.Value, pair.Value.parent, pair.Value.position));
                    pair.Value.RemoveFromContainer();
                }
                // Nothing is destroyed until every attachment/ammo transfer succeeds.
                foreach (var pair in found)
                {
                    var item = pair.Value;
                    if (pair.Key.Amount != pair.Key.OriginalAmount) continue;
                    if (item.contents != null) foreach (var child in item.contents.itemList.ToArray())
                    {
                        var source = child.parent;
                        if (!child.MoveToContainer(main, -1, false)) throw new Exception("Attachment preservation failed");
                        moved.Add(Tuple.Create(child, source));
                    }
                    var gun = item.GetHeldEntity() as BaseProjectile;
                    if (gun?.primaryMagazine?.contents > 0)
                    {
                        int count = gun.primaryMagazine.contents;
                        if (gun.primaryMagazine.ammoType == null) throw new Exception("Unknown magazine ammunition");
                        int remaining = count, maximum = Math.Max(1, gun.primaryMagazine.ammoType.stackable);
                        while (remaining > 0)
                        {
                            int chunk = Math.Min(remaining, maximum);
                            var ammo = ItemManager.Create(gun.primaryMagazine.ammoType, chunk);
                            if (ammo == null) throw new Exception("Ammo preservation failed");
                            if (!ammo.MoveToContainer(main, -1, false)) { ammo.Remove(); throw new Exception("Ammo space changed"); }
                            ammunition.Add(Tuple.Create(gun, count, ammo)); remaining -= chunk;
                        }
                        gun.primaryMagazine.contents = 0; gun.SendNetworkUpdateImmediate();
                    }
                }
            }
            catch
            {
                foreach (var ammo in ammunition) { ammo.Item3.Remove(); ammo.Item1.primaryMagazine.contents = ammo.Item2; ammo.Item1.SendNetworkUpdateImmediate(); }
                foreach (var child in moved.AsEnumerable().Reverse())
                    if (!child.Item1.MoveToContainer(child.Item2, -1, false)) { healthy = false; PrintError("Attachment rollback requires operator recovery"); }
                foreach (var root in detached)
                    if (root.Item2 == null || !root.Item1.MoveToContainer(root.Item2, root.Item3, false)) { healthy = false; PrintError("Inventory rollback requires operator recovery"); }
                throw;
            }
            foreach (var pair in found)
            {
                if (pair.Key.Amount < pair.Key.OriginalAmount) { pair.Value.amount -= pair.Key.Amount; pair.Value.MarkDirty(); }
                else pair.Value.Remove();
            }
            main.MarkDirty();
        }
        // The frame queue contains only owners/receipts proven to have no currently discoverable items.
        // Actual item recovery remains synchronous: CanMoveItem is not a lock on native item consumption.
        private const int MaximumRecoveryPlayers = 256;
        private sealed class RecoveryObservation
        {
            public readonly Dictionary<ulong, Item> Items = new Dictionary<ulong, Item>();
            public readonly Dictionary<string, HashSet<ulong>> Satisfied = new Dictionary<string, HashSet<ulong>>();
            public readonly HashSet<string> Live = new HashSet<string>();
        }
        private readonly Queue<string> recoveryQueue = new Queue<string>();
        private readonly HashSet<string> recoveryPlayers = new HashSet<string>();
        private readonly HashSet<string> missingRecovery = new HashSet<string>();
        private readonly Dictionary<string, int> missingRecoveryCounts = new Dictionary<string, int>();
        private const int MaximumReceiptBatch = 32, ReceiptBatchBytes = 64 * 1024;
        private int largestRecoveryBatch, oversizedRecoveryBatches;
        private long largestRecoveryBytes;
        private double maximumRecoveryPrepareMs;
        private bool recoveryScheduled;
        private int recoveryGeneration, recoveryOverflows;
        private long recoveryWorldScans, recoveryItemVisits, recoveredTransactions, synchronousRecovered;
        private double maximumRecoveryMs, maximumNativeRecoveryMs;
        private void StopRecoveries()
        {
            recoveryGeneration++; recoveryScheduled = false;
            recoveryQueue.Clear(); recoveryPlayers.Clear(); missingRecovery.Clear(); missingRecoveryCounts.Clear();
        }
        private void FreezeMissing(Transaction tx)
        {
            if (!missingRecovery.Add(tx.Id)) return;
            missingRecoveryCounts.TryGetValue(tx.Player, out int count); missingRecoveryCounts[tx.Player] = count + 1;
        }
        private void RetireMissing(Transaction tx)
        {
            if (!missingRecovery.Remove(tx.Id)) return;
            int count = missingRecoveryCounts[tx.Player];
            if (count == 1) missingRecoveryCounts.Remove(tx.Player); else missingRecoveryCounts[tx.Player] = count - 1;
        }
        private static string LedgerWorld() => SaveRestore.SaveCreatedTime == default(DateTime) || string.IsNullOrEmpty(SaveRestore.WipeId) || World.Size == 0 ? null :
            MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
        private bool RecoveryWorldMatches() => ledger != null && SaveRestore.SaveCreatedTime != default(DateTime) &&
            ledger.Map == SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) && ledger.Scope == LedgerWorld();
        private void QueueRecovery(string player)
        {
            if (!ready || !healthy || !paidPlayers.TryGetValue(player, out var paid) || paid.Count == 0 ||
                !missingRecoveryCounts.TryGetValue(player, out int frozen) || frozen != paid.Count || recoveryPlayers.Contains(player)) return;
            if (recoveryPlayers.Count >= MaximumRecoveryPlayers)
            {
                recoveryOverflows++;
                foreach (string id in paid) RetireMissing(transactionsById[id]);
                if (recoveryOverflows == 1) PrintWarning("Recovery queue full; paid receipts remain locked and retry on next connection/operator request.");
                return;
            }
            recoveryPlayers.Add(player); recoveryQueue.Enqueue(player);
        }
        private static Item InventoryRecoveryItem(BasePlayer player, ulong uid)
        {
            foreach (var container in new[] { player.inventory.containerMain, player.inventory.containerBelt, player.inventory.containerWear })
                if (container != null) foreach (var item in container.itemList)
                    if (item != null && item.uid.Value == uid && item.IsValid()) return item;
            return null;
        }
        private static bool RecoveryItemPresent(Item item, ulong uid)
        {
            if (item == null || item.uid.Value != uid || !item.IsValid()) return false;
            if (item.parent != null && item.parent.itemList.Contains(item)) return true;
            var dropped = item.GetWorldEntity(); return dropped != null && !dropped.IsDestroyed;
        }
        private void FindWorldRecoveryItems(HashSet<ulong> missing, Dictionary<ulong, Item> found)
        {
            if (missing.Count == 0) return;
            recoveryWorldScans++;
            // Native MoveNext may itself walk many empty entities. This is a synchronous scene lookup,
            // not a frame-bounded scan. Only its completed observation can establish exact absence.
            foreach (var item in ItemManager.GetAllItems())
            {
                recoveryItemVisits++;
                if (item == null || !item.IsValid() || !missing.Remove(item.uid.Value)) continue;
                found[item.uid.Value] = item;
                if (missing.Count == 0) break;
            }
        }
        private RecoveryObservation PrepareRecoveryItems(IEnumerable<BasePlayer> players)
        {
            var missing = new HashSet<ulong>(); var observation = new RecoveryObservation(); var observed = new List<Transaction>();
            foreach (var player in players)
                foreach (string id in paidPlayers[player.UserIDString])
                {
                    if (missingRecovery.Contains(id)) continue;
                    var tx = transactionsById[id]; observed.Add(tx);
                    foreach (var line in tx.Lines)
                    {
                        var item = InventoryRecoveryItem(player, line.Uid);
                        if (item != null) observation.Items[line.Uid] = item; else missing.Add(line.Uid);
                    }
                }
            FindWorldRecoveryItems(missing, observation.Items);
            foreach (var tx in observed)
            {
                var satisfied = new HashSet<ulong>();
                foreach (var line in tx.Lines)
                    if (missing.Contains(line.Uid)) satisfied.Add(line.Uid); else observation.Live.Add(tx.Id);
                observation.Satisfied.Add(tx.Id, satisfied);
            }
            foreach (var pair in observation.Items)
            {
                if (!lockedItems.TryGetValue(pair.Key, out var references) || references.Count < 2) continue;
                var chain = RecoveryChain(pair.Key); var item = pair.Value;
                if (!RecoveryItemPresent(item, pair.Key) || item.info.shortname != chain[0].Value.Shortname || item.skin != chain[0].Value.Skin || (item.name ?? "") != (chain[0].Value.CustomName ?? "")) continue;
                int applied = 0;
                for (int i = 0; i < chain.Count; i++) if (item.amount == chain[i].Value.OriginalAmount - chain[i].Value.Amount) { applied = i + 1; break; }
                for (int i = 0; i < applied; i++) if (observation.Satisfied.TryGetValue(chain[i].Key.Id, out var satisfied)) satisfied.Add(pair.Key);
            }
            return observation;
        }
        private void RecoverLive(BasePlayer player, RecoveryObservation observation)
        {
            if (player?.inventory?.containerMain == null || !paidPlayers.TryGetValue(player.UserIDString, out var paid)) return;
            busy.Add(player.userID);
            try
            {
                var node = paid.First;
                while (node != null && healthy)
                {
                    string id = node.Value; node = node.Next;
                    if (HasEscrow(transactionsById[id]))
                    { if (!ResumeEscrows(player, observation.Items, id)) break; continue; }
                    if (!observation.Satisfied.TryGetValue(id, out var satisfied)) continue;
                    if (!observation.Live.Contains(id)) { FreezeMissing(transactionsById[id]); continue; }
                    var tx = transactionsById[id]; var clock = System.Diagnostics.Stopwatch.StartNew();
                    var restored = new Dictionary<ulong, Item>();
                    try
                    {
                        if (!RecoveryWorldMatches()) throw new Exception("Recovery world identity changed.");
                        var missing = new HashSet<ulong>();
                        foreach (var line in tx.Lines)
                        {
                            if (satisfied.Contains(line.Uid)) continue;
                            var item = InventoryRecoveryItem(player, line.Uid);
                            if (item == null && observation.Items.TryGetValue(line.Uid, out var cached) && RecoveryItemPresent(cached, line.Uid)) item = cached;
                            if (item == null) missing.Add(line.Uid); else restored[line.Uid] = item;
                        }
                        FindWorldRecoveryItems(missing, restored);
                        foreach (ulong uid in missing) satisfied.Add(uid);
                        foreach (var pair in restored) observation.Items[pair.Key] = pair.Value;
                        Finish(player, tx, restored, satisfied); tx.Phase = "Done"; SaveLedger(tx);
                        recoveredTransactions++; synchronousRecovered++;
                    }
                    catch (Exception e)
                    { IsolateRecoveryFailure(player, tx, restored, e); break; }
                    finally { maximumNativeRecoveryMs = Math.Max(maximumNativeRecoveryMs, clock.Elapsed.TotalMilliseconds); }
                }
            }
            finally { busy.Remove(player.userID); }
        }
        private void BeginColdRecoveries()
        {
            var seen = new HashSet<ulong>(); var players = new List<BasePlayer>();
            foreach (var player in BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList))
                if (player?.inventory?.containerMain != null && seen.Add(player.userID) && pendingPlayers.ContainsKey(player.UserIDString)) players.Add(player);
            if (players.Count == 0) return;
            if (!RecoveryWorldMatches()) throw new Exception("Recovery world identity changed.");
            players = players.Where(player => QuarantineReviews(player)).ToList();
            foreach (var player in players.Where(player => !paidPlayers.ContainsKey(player.UserIDString)).ToArray()) ResumeEscrows(player);
            players = players.Where(player => paidPlayers.ContainsKey(player.UserIDString)).ToList(); if (players.Count == 0) return;
            var observation = PrepareRecoveryItems(players);
            players = players.Where(player => ResumeEscrows(player, observation.Items)).ToList();
            foreach (var player in players) { RecoverLive(player, observation); if (!healthy) break; }
            if (!healthy) { StopRecoveries(); return; }
            foreach (var player in players) QueueRecovery(player.UserIDString);
            ScheduleRecovery(); // observation and all Item references leave scope before any frame callback.
        }
        private void Recover(BasePlayer player)
        {
            if (!ready || !healthy || !RecoveryWorldMatches() || player?.inventory?.containerMain == null || busy.Contains(player.userID)) return;
            try
            {
                if (!QuarantineReviews(player)) return;
                if (!paidPlayers.ContainsKey(player.UserIDString)) { ResumeEscrows(player); return; }
                var observation = PrepareRecoveryItems(new[] { player });
                if (!ResumeEscrows(player, observation.Items)) return;
                RecoverLive(player, observation);
                if (!healthy) { StopRecoveries(); return; }
                QueueRecovery(player.UserIDString); ScheduleRecovery();
            }
            catch (Exception e) { StopRecoveries(); healthy = false; PrintError("Recovery closed: " + e.Message); }
        }
        private void ScheduleRecovery()
        {
            if (!ready || !healthy || recoveryQueue.Count == 0 || recoveryScheduled) return;
            recoveryScheduled = true; int generation = recoveryGeneration;
            timer.Once(.02f, () => ContinueRecovery(generation));
        }
        private void ContinueRecovery(int generation)
        {
            if (generation != recoveryGeneration) return;
            recoveryScheduled = false;
            if (!ready || !healthy) { StopRecoveries(); return; }
            if (!RecoveryWorldMatches())
            { StopRecoveries(); ready = healthy = false; PrintError("Recovery stopped: world identity changed; reload after save initialization."); return; }
            if (SaveRestore.IsSaving || !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleRecovery(); return; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var order = new Queue<string>(recoveryQueue); // At most 256 owners; do not change the live queue before commit.
            var cursors = new Dictionary<string, LinkedListNode<string>>();
            var selected = new List<Transaction>(); var values = new Dictionary<string, object>();
            int bytes = 512, skips = 0;
            try
            {
                while (order.Count > 0 && selected.Count < MaximumReceiptBatch && skips < 16)
                {
                    string player = order.Peek();
                    if (!cursors.TryGetValue(player, out var node)) node = paidPlayers.TryGetValue(player, out var paid) ? paid.First : null;
                    if (node == null) { order.Dequeue(); skips++; continue; }
                    string id = node.Value;
                    if (!missingRecovery.Contains(id)) throw new Exception("Unobserved recovery receipt; synchronous validation required.");
                    var tx = transactionsById[id];
                    if (tx.Phase != "Paid") throw new Exception("Recovery receipt phase changed.");
                    var token = Newtonsoft.Json.Linq.JObject.FromObject(tx); token["Phase"] = "Done";
                    string key = "t:" + id;
                    int size = Encoding.UTF8.GetByteCount(token.ToString(Formatting.None)) + Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(key)) + 2;
                    if (selected.Count > 0 && bytes + size > ReceiptBatchBytes) break;
                    // An already-valid single receipt above the normal byte target runs alone, under
                    // RecordJournal's existing 1 MiB frame limit, rather than starving forever.
                    selected.Add(tx); values.Add(key, token); bytes += size;
                    order.Dequeue(); cursors[player] = node.Next;
                    if (node.Next != null) order.Enqueue(player);
                    if (bytes >= ReceiptBatchBytes || clock.Elapsed.TotalMilliseconds >= 1d) break;
                }
                maximumRecoveryPrepareMs = Math.Max(maximumRecoveryPrepareMs, clock.Elapsed.TotalMilliseconds);
                if (!RecoveryWorldMatches()) throw new Exception("Recovery world identity changed before commit.");
                if (SaveRestore.IsSaving) { ScheduleRecovery(); return; }
                if (selected.Count > 0)
                {
                    long before = transactionJournal.Bytes;
                    bankGeneration++;
                    transactionJournal.Append(values); // One ordered fsync; original phases and locks still Paid on failure.
                    largestRecoveryBytes = Math.Max(largestRecoveryBytes, transactionJournal.Bytes - before);
                    largestRecoveryBatch = Math.Max(largestRecoveryBatch, selected.Count);
                    if (bytes > ReceiptBatchBytes) oversizedRecoveryBatches++;
                    foreach (var tx in selected)
                    { tx.Phase = "Done"; tx.RuntimeRevision++; IndexTransaction(tx); RetireMissing(tx); recoveredTransactions++; }
                }
                recoveryQueue.Clear(); foreach (string player in order) recoveryQueue.Enqueue(player);
                recoveryPlayers.IntersectWith(order);
            }
            catch (Exception e) { healthy = false; StopRecoveries(); PrintError("Recovery receipts paused: " + e.Message); }
            finally { maximumRecoveryMs = Math.Max(maximumRecoveryMs, clock.Elapsed.TotalMilliseconds); }
            ScheduleRecovery(); // Pure receipt commit only; never inspect, move or consume an Item here.
        }
        private object CanMoveItem(Item item, PlayerInventory inventory, ItemContainerId target, int slot, int amount)
        {
            if (!ready || item == null || inventory == null) return null;
            if (lockedItemPlayers.TryGetValue(item.uid.Value, out ulong owner) && !busy.Contains(owner)) return false;
            return null;
        }
        [ConsoleCommand("recycling.catalogcheck")]
        private void CatalogCheck(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            arg.ReplyWith(GUIShop?.Call<string>("CheckRecyclingCatalog") ?? "GUIShop unavailable");
        }

        [ConsoleCommand("recycling.resolve")]
        private void Resolve(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            if (!healthy || ledger == null) { arg.ReplyWith("Ledger unhealthy; restore storage first."); return; }
            var tx = transactionsById.TryGetValue(arg.GetString(0), out var found) ? found : null;
            if (tx == null || (tx.Phase != "Crediting" && tx.Phase != "Review" && tx.Phase != "Returning" && !(tx.Phase == "Paid" && tx.Escrow?.Fault != null)))
            { arg.ReplyWith("No reviewable transaction."); return; }
            string action = arg.GetString(1);
            var player = BasePlayer.FindByID(ulong.Parse(tx.Player)) ?? BasePlayer.FindSleeping(ulong.Parse(tx.Player));
            if (HasEscrow(tx))
            {
                object[] carrier;
                try { carrier = Carrier(tx); }
                catch (Exception error) { arg.ReplyWith(error.Message); return; }
                if (player?.inventory?.containerMain == null || carrier == null || carrier[9] != null)
                { arg.ReplyWith("Exact same-process escrow unavailable or in flight; original payload retained. No item recreated."); return; }
                try
                {
                    if (action == "paid" && tx.Phase != "Returning" && !tx.Escrow.ReturningWhole)
                    {
                        // Operator confirmation does not deposit or recreate an item.
                        tx.Escrow.Fault = null; tx.Phase = "Paid"; SaveEscrow(tx, carrier); FinishEscrow(player, tx, carrier);
                    }
                    else if (action == "cancel" && tx.Phase != "Paid" && !tx.Escrow.Sources.Any(x => x.Applied) &&
                        tx.Escrow.Returns.Count == 0 && Math.Abs(Economics.Call<double>("Balance", tx.Player) - tx.Before) < .000001d)
                    {
                        EnsureEscrowCurrent(); tx.Escrow.Fault = null; tx.Escrow.ReturningWhole = true;
                        tx.Phase = "Returning"; SaveEscrow(tx, carrier); FinishEscrow(player, tx, carrier);
                    }
                    else if (action == "retry" && (tx.Phase == "Returning" || tx.Phase == "Paid" || tx.Phase == "Review" && tx.Escrow.ReturningWhole))
                    { tx.Escrow.Fault = null; if (tx.Escrow.ReturningWhole) tx.Phase = "Returning"; SaveEscrow(tx, carrier); FinishEscrow(player, tx, carrier); }
                    else { arg.ReplyWith("Use paid|cancel after checking the bank, or retry for an already-confirmed settlement."); return; }
                    arg.ReplyWith("Exact escrow reconciled. No currency added.");
                }
                catch (Exception error) { PauseEscrow(tx, carrier, error); arg.ReplyWith("Escrow remains held: " + error.Message); }
                return;
            }
            if (action == "paid")
            {
                tx.Phase = "Paid"; SaveLedger(tx); if (player != null) Recover(player);
                arg.ReplyWith("Recorded operator-confirmed paid credit. No currency added.");
            }
            else if (action == "cancel" && Math.Abs(Economics.Call<double>("Balance", tx.Player) - tx.Before) < .000001d)
            {
                if (player == null || tx.Lines.Any(x => !new[] { player.inventory.containerMain, player.inventory.containerBelt, player.inventory.containerWear }
                    .Where(y => y != null).SelectMany(y => y.itemList).Any(y => y.uid.Value == x.Uid && y.amount == x.OriginalAmount && y.info.shortname == x.Shortname)))
                { arg.ReplyWith("Cannot cancel: original inventory not intact."); return; }
                RemoveTransaction(tx); arg.ReplyWith("Cancelled operator-reviewed unchanged credit/inventory.");
            }
            else { arg.ReplyWith("Use recycling.resolve <transaction> paid|cancel after checking Economics logs."); return; }
            PrintWarning("Operator reconciled recycling transaction " + tx.Id + " as " + action);
        }

        [ConsoleCommand("recycling.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            arg.ReplyWith("Recycling enabled=" + settings.Enabled + " ready=" + ready + " healthy=" + healthy
                + " default_access=" + permission.GroupHasPermission("default", settings.Permission)
                + " inventory_button=" + settings.InventoryButton.Enabled + " button_viewers=" + inventoryButtons.Count
                + " recoveryPlayers=" + recoveryPlayers.Count + " recoveryOverflows=" + recoveryOverflows + " recoveryWorldScans=" + recoveryWorldScans + " recoveryItemVisits=" + recoveryItemVisits + " recovered=" + recoveredTransactions + " largestRecoveryBatch=" + largestRecoveryBatch + " largestRecoveryBytes=" + largestRecoveryBytes + " oversizedRecoveryBatches=" + oversizedRecoveryBatches + " maximumRecoveryPrepareMs=" + maximumRecoveryPrepareMs.ToString("F2", CultureInfo.InvariantCulture) + " synchronousRecovered=" + synchronousRecovered + " maximumNativeRecoveryMs=" + maximumNativeRecoveryMs.ToString("F2", CultureInfo.InvariantCulture) + " maximumRecoveryMs=" + maximumRecoveryMs.ToString("F2", CultureInfo.InvariantCulture)
                + " bankHeld=" + bankFailed + " largestBankSnapshot=" + largestBankSnapshot + " escrowReceipts=" + escrowSizes.Count + " escrowReservedBytes=" + escrowBytes
                + " bankObserver=" + (bankObserver != null) + " bankProtocol=" + (bankObserver != null && NativeBankChainsAllowed())
                + " bankPatches=" + (bankObserver == null ? "observer-off" : !NativeBankChainsAllowed() ? NativeBankChainDescription() : "reviewed") + " bankBytesHashed=" + bankBytesHashed + " maximumBankHashMs=" + maximumBankHashMs.ToString("F2", CultureInfo.InvariantCulture)
                + " retiredReceipts=" + retiredReceipts + " retirementPending=" + (bankRetirements?.Count ?? 0)
                + " defaults=" + settings.DefaultSellShortnames.Count + " pending=" + pendingPlayers.Sum(x => x.Value.Count));
        }
// BEGIN LOCAL RECORD JOURNAL (generated; edit src/shared/RecordJournal.cs)
// Independently implemented local record journal. Embedded by tools/sync-record-journal.py.
// Only plain record values cross this boundary; no game objects or background threads.
private sealed class RecordJournal
{
    private const int MaximumRecordBytes = 1024 * 1024;
    private const long MaximumJournalBytes = 64L * 1024 * 1024;
    private readonly string path, scope;
    private bool dirty, faulted, incompleteTail;
    public long Sequence { get; private set; }
    public long Bytes { get; private set; }
    private sealed class Frame
    {
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public int Version = 1;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public string Scope;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public long Sequence;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken> Values;
    }
    // Keep encoded decimal digits without sacrificing very small/large game floats.
    // The default JToken reader also interprets ISO-looking player/item names as dates.
    private sealed class RecordReader : Newtonsoft.Json.JsonTextReader
    {
        private readonly string json;
        private int line = 1, lineStart;
        public RecordReader(string value) : base(new System.IO.StringReader(value))
        { json = value; DateParseHandling = Newtonsoft.Json.DateParseHandling.None; CloseInput = true; }
        private static bool NumberCharacter(char value)
        { return value >= '0' && value <= '9' || value == '+' || value == '-' || value == '.' || value == 'e' || value == 'E'; }
        public override bool Read()
        {
            bool result = base.Read();
            if (!result || TokenType != Newtonsoft.Json.JsonToken.Float || !(Value is double)) return result;
            while (line < LineNumber && lineStart < json.Length)
            {
                while (lineStart < json.Length && json[lineStart] != '\r' && json[lineStart] != '\n') lineStart++;
                if (lineStart < json.Length && json[lineStart++] == '\r' && lineStart < json.Length && json[lineStart] == '\n') lineStart++;
                line++;
            }
            int end = lineStart + LinePosition, start = end;
            if (end > json.Length) return result;
            while (start > lineStart && NumberCharacter(json[start - 1])) start--;
            if (start < end && decimal.TryParse(json.Substring(start, end - start), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out decimal exact) && exact != 0 && (double)exact == (double)Value)
                SetToken(Newtonsoft.Json.JsonToken.Float, exact, false);
            return result;
        }
    }
    public RecordJournal(string file, string identity, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply)
    {
        if (string.IsNullOrEmpty(identity) || checkpoint < 0) throw new System.IO.InvalidDataException("Invalid journal identity/checkpoint.");
        path = file; scope = identity; Sequence = checkpoint;
        if (!System.IO.File.Exists(path)) return;
        using (var stream = System.IO.File.OpenRead(path))
        using (var reader = new System.IO.BinaryReader(stream))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            Bytes = stream.Length;
            if (Bytes > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal size limit exceeded.");
            dirty = Bytes > 0;
            while (stream.Position < stream.Length)
            {
                // Only an incomplete last frame may be a torn append. Complete corruption fails closed.
                if (stream.Length - stream.Position < 8) { incompleteTail = true; break; }
                int length = reader.ReadInt32(), complement = reader.ReadInt32();
                if (length < 1 || length > MaximumRecordBytes || complement != ~length) throw new System.IO.InvalidDataException("Invalid journal length.");
                if (stream.Length - stream.Position < length + 32) { incompleteTail = true; break; }
                byte[] payload = reader.ReadBytes(length), checksum = reader.ReadBytes(32), actual = hash.ComputeHash(payload);
                for (int i = 0; i < actual.Length; i++) if (actual[i] != checksum[i]) throw new System.IO.InvalidDataException("Journal checksum mismatch.");
                Frame frame;
                using (var json = new RecordReader(System.Text.Encoding.UTF8.GetString(payload)))
                    frame = Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings
                    { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Frame>(json);
                if (frame == null || frame.Version != 1 || string.IsNullOrEmpty(frame.Scope) || frame.Sequence < 1 ||
                    frame.Values == null || frame.Values.Count < 1 || frame.Values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal frame.");
                foreach (var entry in frame.Values) if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Invalid journal key.");
                if (frame.Scope != scope || frame.Sequence <= checkpoint) continue;
                if (Sequence == long.MaxValue || frame.Sequence != Sequence + 1) throw new System.IO.InvalidDataException("Journal sequence gap.");
                foreach (var entry in frame.Values) apply(entry.Key, entry.Value);
                Sequence = frame.Sequence;
            }
        }
    }
    public void Append(string key, object value)
    { Append(new System.Collections.Generic.Dictionary<string, object> { [key] = value }); }
    public void Append(System.Collections.Generic.Dictionary<string, object> values)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; reload required.");
        if (incompleteTail) throw new System.IO.IOException("Checkpoint incomplete journal tail before appending.");
        try
        {
            if (values == null || values.Count < 1 || values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal batch.");
            var frame = new Frame { Scope = scope, Sequence = checked(Sequence + 1), Values = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken>() };
            foreach (var entry in values)
            {
                if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Empty journal key.");
                frame.Values.Add(entry.Key, entry.Value == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : Newtonsoft.Json.Linq.JToken.FromObject(entry.Value));
            }
            byte[] payload = System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(frame, Newtonsoft.Json.Formatting.None));
            if (payload.Length > MaximumRecordBytes || Bytes + payload.Length + 40 > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal capacity exceeded; checkpoint required.");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Append, System.IO.FileAccess.Write, System.IO.FileShare.Read))
            using (var writer = new System.IO.BinaryWriter(stream))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                writer.Write(payload.Length); writer.Write(~payload.Length); writer.Write(payload); writer.Write(hash.ComputeHash(payload));
                writer.Flush(); stream.Flush(true);
            }
            Bytes += payload.Length + 40; Sequence = frame.Sequence; dirty = true;
        }
        catch { faulted = true; throw; }
    }
    public void Checkpoint(System.Action<long> writeSnapshot, bool force = false)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; uncertain writes cannot be checkpointed.");
        if (!dirty && !force) return;
        try
        {
            // Snapshot atomically commits Sequence before truncation. Retained old frames cannot regress it.
            writeSnapshot(Sequence);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.Read)) stream.Flush(true);
            Bytes = 0; dirty = false; incompleteTail = false;
        }
        catch { faulted = true; throw; }
    }
}
// END LOCAL RECORD JOURNAL
// BEGIN LOCAL ACCOUNT SNAPSHOT (generated; edit src/shared/AccountSnapshot.cs)
// Local account-file confirmation, independently implemented for standard Economics snapshots.
// Call the account owner's save API first. This helper syncs/reads bytes; it never edits balances.
private static class AccountSnapshot
{
    public static bool TryNumber(object value, out decimal number)
    {
        number = 0;
        if (!(value is double) && !(value is float) && !(value is decimal) && !(value is long) && !(value is int)) return false;
        try
        {
            double raw = System.Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            if (double.IsNaN(raw) || double.IsInfinity(raw)) return false;
            if (!decimal.TryParse(raw.ToString("R", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number)) return false;
            number = decimal.Round(number, 2); return true;
        }
        catch { return false; }
    }
    public static bool Matches(string path, System.Collections.Generic.IDictionary<string, decimal> expected, out long bytes)
    {
        bytes = 0;
        if (expected == null || expected.Count == 0 || expected.Count > 32) return false;
        return Read(path, expected, out bytes);
    }
    public static bool HasBalances(string path, out long bytes)
    {
        return Read(path, null, out bytes);
    }
    private static bool Read(string path, System.Collections.Generic.IDictionary<string, decimal> expected, out long bytes)
    {
        bytes = 0;
        var found = new System.Collections.Generic.HashSet<string>();
        using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.Read))
        {
            stream.Flush(true); bytes = stream.Length;
            using (var text = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8))
            using (var reader = new Newtonsoft.Json.JsonTextReader(text))
            {
                bool balances = false, complete = false;
                if (!reader.Read() || reader.TokenType != Newtonsoft.Json.JsonToken.StartObject) return false;
                while (reader.Read())
                {
                    if (reader.TokenType == Newtonsoft.Json.JsonToken.EndObject && reader.Depth == 0) { complete = true; break; }
                    if (reader.TokenType != Newtonsoft.Json.JsonToken.PropertyName || reader.Depth != 1) return false;
                    string property = (string)reader.Value;
                    if (!reader.Read()) return false;
                    if (property != "Balances") { reader.Skip(); continue; }
                    if (balances || reader.TokenType != Newtonsoft.Json.JsonToken.StartObject) return false;
                    balances = true;
                    while (reader.Read() && !(reader.TokenType == Newtonsoft.Json.JsonToken.EndObject && reader.Depth == 1))
                    {
                        if (reader.TokenType != Newtonsoft.Json.JsonToken.PropertyName || reader.Depth != 2) return false;
                        string account = (string)reader.Value;
                        if (!reader.Read() || reader.TokenType != Newtonsoft.Json.JsonToken.Integer && reader.TokenType != Newtonsoft.Json.JsonToken.Float) return false;
                        if (expected != null && expected.TryGetValue(account, out decimal wanted))
                        {
                            if (!found.Add(account) || !TryNumber(reader.Value, out decimal actual) || actual != wanted) return false;
                        }
                    }
                    if (reader.TokenType != Newtonsoft.Json.JsonToken.EndObject || reader.Depth != 1) return false;
                }
                return complete && balances && (expected == null || found.Count == expected.Count) && !reader.Read();
            }
        }
    }
}
// END LOCAL ACCOUNT SNAPSHOT
// BEGIN SHARED REWARD FRAME BUDGET (generated; edit src/shared/RewardFrameBudget.cs)
// Main-thread-only slot shared by independently compiled challenge plugins.
// Only primitive data is shared, so plugin reloads cannot retain old game/plugin objects.
private static class RewardFrameBudget
{
    private const int Ordinary = 0, HeliReward = 1, LastGranted = 2;
    private const uint WaitLeaseFrames = 8;
    private static int[] slot;
    private static long[] turns;

    public static bool TryTake(int frame) => TryTake(frame, Ordinary);
    public static bool TryTakeHeliReward(int frame) => TryTake(frame, HeliReward);

    public static void CancelHeliRewardWait()
    {
        if (turns != null) turns[HeliReward] = -1;
    }

    private static bool TryTake(int frame, int lane)
    {
        if (slot == null)
        {
            // Keep the original slot during rolling upgrades so old consumers
            // still share the same one-grant-per-frame ceiling.
            const string key = "owalabuy.rustserver.reward-frame-budget.v1";
            slot = System.AppDomain.CurrentDomain.GetData(key) as int[];
            if (slot == null || slot.Length != 1)
            {
                slot = new[] { int.MinValue };
                System.AppDomain.CurrentDomain.SetData(key, slot);
            }
        }
        if (turns == null)
        {
            const string key = "owalabuy.rustserver.reward-frame-turns.v1";
            turns = System.AppDomain.CurrentDomain.GetData(key) as long[];
            if (turns == null)
            {
                turns = new long[] { -1, -1, -1 };
                System.AppDomain.CurrentDomain.SetData(key, turns);
            }
        }
        long otherWait = turns[1 - lane];
        bool otherWaiting = otherWait >= 0 && unchecked((uint)(frame - (int)otherWait)) <= WaitLeaseFrames;
        // A denied group gets the next turn after the previous winner. A short
        // lease releases the turn if its queue stops calling back.
        if (slot[0] == frame || (turns[LastGranted] == lane && otherWaiting))
        {
            turns[lane] = unchecked((uint)frame);
            return false;
        }
        slot[0] = frame;
        turns[LastGranted] = lane;
        turns[lane] = -1;
        return true;
    }
}
// END SHARED REWARD FRAME BUDGET
// BEGIN LOCAL MAP IDENTITY (generated; edit src/shared/MapIdentity.cs)
// Local save/scene identity and durable quarantine. No entity lookup is allowed before binding.
private static class MapIdentity
{
    public static string Current(System.DateTime created, int seed, int size, string wipe)
    {
        if (created == default(System.DateTime) || size <= 0 || string.IsNullOrEmpty(wipe))
            throw new System.InvalidOperationException("Current save identity unavailable");
        return wipe + ":" + created.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture) + ":" +
            seed.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + size.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    // Startup binding only: Rust saves its birth time as Epoch integer seconds.
    // Keep Current raw precision for live work/cleanup fences; never use this for a running plan.
    public static bool SameSave(string left, string right)
    {
        return Parse(left, out var leftWipe, out var leftCreated, out var leftSeed, out var leftSize) &&
            Parse(right, out var rightWipe, out var rightCreated, out var rightSeed, out var rightSize) &&
            string.Equals(leftWipe, rightWipe, System.StringComparison.Ordinal) && leftSeed == rightSeed && leftSize == rightSize &&
            leftCreated.Ticks / System.TimeSpan.TicksPerSecond == rightCreated.Ticks / System.TimeSpan.TicksPerSecond;
    }
    private static bool Parse(string value, out string wipe, out System.DateTime created, out int seed, out int size)
    {
        wipe = null; created = default(System.DateTime); seed = size = 0;
        if (string.IsNullOrEmpty(value) || value != value.Trim()) return false;
        int first = value.IndexOf(':'), last = value.LastIndexOf(':');
        if (first <= 0 || last <= first) return false;
        int beforeSize = value.LastIndexOf(':', last - 1);
        if (beforeSize <= first) return false;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        string birth = value.Substring(first + 1, beforeSize - first - 1);
        string rawSeed = value.Substring(beforeSize + 1, last - beforeSize - 1), rawSize = value.Substring(last + 1);
        if (!System.DateTime.TryParseExact(birth, "o", culture, System.Globalization.DateTimeStyles.RoundtripKind, out created) ||
            created == default(System.DateTime) || created.Kind != System.DateTimeKind.Utc || created.ToString("o", culture) != birth ||
            !int.TryParse(rawSeed, System.Globalization.NumberStyles.Integer, culture, out seed) || seed.ToString(culture) != rawSeed ||
            !int.TryParse(rawSize, System.Globalization.NumberStyles.Integer, culture, out size) || size <= 0 || size.ToString(culture) != rawSize) return false;
        wipe = value.Substring(0, first);
        return true;
    }
    public static void Archive(string statePath, object state)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(statePath));
        string path = statePath + ".map-review-" + System.Guid.NewGuid().ToString("N") + ".json";
        using (var stream = new System.IO.FileStream(path, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
        using (var writer = new System.IO.StreamWriter(stream))
        {
            writer.Write(Newtonsoft.Json.JsonConvert.SerializeObject(state)); writer.Flush(); stream.Flush(true);
        }
    }
}
// END LOCAL MAP IDENTITY
    }
}
