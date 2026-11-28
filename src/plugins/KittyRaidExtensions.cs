// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 KittyRaidExtensions contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Kitty Raid Extensions", "KittyRaid contributors", "0.4.4")]
    [Description("Difficulty pools, private raid territories and Economics purchases for the GPL free RaidableBases.")]
    public class KittyRaidExtensions : RustPlugin
    {
        [PluginReference] private Plugin RaidableBases, Economics;
        private const string UsePermission = "kittyraidextensions.use";
        private const string AdminPermission = "kittyraidextensions.admin";
        private const string BypassPermission = "kittyraidextensions.bypass";
        private Settings settings;
        private Ledger ledger;
        private bool initialized;
        private bool stopping;
        private readonly Dictionary<BaseEntity, Purchase> protectedDrops = new Dictionary<BaseEntity, Purchase>();
        private readonly Dictionary<string, Zone> zones = new Dictionary<string, Zone>();
        private readonly Dictionary<ulong, Vector3> lastOutside = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, float> messages = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> busyPlayers = new HashSet<ulong>();

        public class PoolConfig
        {
            public string DisplayName = "简单";
            public double Price = 100;
            public float Radius = 50;
            public string LootTable = "";
            public string MarkerColor = "00AA00";
            public List<string> Templates = new List<string>();
        }

        public class PublicConfig
        {
            public bool Enabled = false;
            public Dictionary<string, int> Counts = new Dictionary<string, int> { ["easy"] = 1, ["normal"] = 1, ["hard"] = 1 };
            public int RefillMinSeconds = 300, RefillMaxSeconds = 600;
            public int UnclaimedMinutes = 45, ClaimedMinutes = 60;
            public bool PauseWhenEmpty = true;
        }

        public class Settings
        {
            public PublicConfig Public = new PublicConfig();
            public bool Enabled = true;
            public bool IncludeTeamAtPurchase = true;
            public int MaxConcurrent = 3;
            public int CooldownSeconds = 300;
            public int SpawnTimeoutSeconds = 300;
            public int MaxRaidMinutes = 60;
            public float ZoneCheckSeconds = 0.25f;
            public Dictionary<string, PoolConfig> Pools = new Dictionary<string, PoolConfig>
            {
                ["easy"] = new PoolConfig { DisplayName = "简单", Price = 100, Radius = 50, LootTable = "easy", MarkerColor = "00AA00" },
                ["normal"] = new PoolConfig { DisplayName = "普通", Price = 300, Radius = 60, LootTable = "normal", MarkerColor = "FFD700" },
                ["hard"] = new PoolConfig { DisplayName = "困难", Price = 800, Radius = 75, LootTable = "hard", MarkerColor = "D62828" }
            };
        }

        public class Purchase
        {
            public bool Public;
            public int Slot;
            public long Claimed;
            public string Id;
            public ulong Owner;
            public List<ulong> Members = new List<ulong>();
            public string Pool;
            public string Template;
            public double Price;
            public string State;
            public long Created;
            public long Delivered;
            public string Note;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string BankOperation;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public decimal? BalanceBefore;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public decimal? BalanceExpected;
        }

        public class Ledger
        {
            public string SaveIdentity;
            public string Epoch;
            public long Sequence;
            public Dictionary<string, long> PublicNext = new Dictionary<string, long>();
            public List<Purchase> Purchases = new List<Purchase>();
            public Dictionary<ulong, long> Cooldowns = new Dictionary<ulong, long>();
        }

        private class Snapshot
        {
            public string State;
            public float X, Y, Z, Radius;
            public bool HasLocation, Delivered;
        }

        private class Zone
        {
            public Purchase Purchase;
            public Vector3 Center;
            public float Radius;
        }

        // Pure policy functions are tested without a running Unity server.
        public static class Policy
        {
            public static bool IsOpen(string state) => state == "queued" || state == "active" || state == "debit_intent";
            public static bool HasAccess(ulong player, ulong owner, List<ulong> members, bool bypass)
                => bypass || player == owner || (members != null && members.Contains(player));
            public static bool Inside(float x, float z, float cx, float cz, float radius)
                => (x - cx) * (x - cx) + (z - cz) * (z - cz) <= radius * radius;
            public static bool ValidPrice(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0;
            public static bool NeedsReview(string state) => state == "debit_intent" || state == "refund_intent";
            public static bool Refundable(string state, bool delivered) => state == "queued" && !delivered;
        }

        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            settings = Config.ReadObject<Settings>();
            if (settings == null || settings.Pools == null) throw new Exception("Invalid KittyRaidExtensions config");
            if (settings.MaxConcurrent < 1 || settings.SpawnTimeoutSeconds < 30 || settings.MaxRaidMinutes < 1 ||
                settings.CooldownSeconds < 0 || settings.ZoneCheckSeconds < 0.1f || settings.ZoneCheckSeconds > 2f ||
                float.IsNaN(settings.ZoneCheckSeconds)) throw new Exception("Invalid timing or concurrency settings");
            var auto = settings.Public;
            if (auto == null || auto.Counts == null || auto.RefillMinSeconds < 30 || auto.RefillMaxSeconds < auto.RefillMinSeconds ||
                auto.RefillMaxSeconds > 86400 || auto.UnclaimedMinutes < 1 || auto.ClaimedMinutes < 1 ||
                auto.Counts.Any(x => !settings.Pools.ContainsKey(x.Key) || x.Value < 0 || x.Value > 10))
                throw new Exception("Invalid public raid settings");
            foreach (var pair in settings.Pools)
            {
                var pool = pair.Value;
                if (!Regex.IsMatch(pair.Key, "^[a-z0-9_-]+$") || pool == null || pool.Templates == null ||
                    !Policy.ValidPrice(pool.Price) || Math.Round(pool.Price, 2) != pool.Price || pool.Radius < 25 || pool.Radius > 150 || float.IsNaN(pool.Radius) ||
                    string.IsNullOrEmpty(pool.LootTable) || !Regex.IsMatch(pool.LootTable, "^[a-zA-Z0-9_-]+$") ||
                    string.IsNullOrWhiteSpace(pool.DisplayName) || pool.DisplayName.Length > 24 ||
                    string.IsNullOrEmpty(pool.MarkerColor) || !Regex.IsMatch(pool.MarkerColor, "^#?[0-9a-fA-F]{6}$") ||
                    pool.Templates.Any(t => t == null || !Regex.IsMatch(t, "^[a-zA-Z0-9_-]+$")))
                    throw new Exception("Invalid pool: " + pair.Key);
            }
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // BEGIN KITTY LIVE INDEXES
        private readonly Dictionary<string, Purchase> purchasesById = new Dictionary<string, Purchase>();
        private readonly Dictionary<string, Purchase> privateOpen = new Dictionary<string, Purchase>(), publicOpen = new Dictionary<string, Purchase>(), refundWork = new Dictionary<string, Purchase>();
        private readonly Dictionary<ulong, HashSet<string>> memberRaids = new Dictionary<ulong, HashSet<string>>(), ownerReviews = new Dictionary<ulong, HashSet<string>>();
        private readonly Dictionary<string, List<ulong>> indexedMembers = new Dictionary<string, List<ulong>>();
        private readonly Dictionary<string, ulong> indexedOwners = new Dictionary<string, ulong>();
        private readonly Dictionary<string, int> purchaseOrder = new Dictionary<string, int>();
        private readonly Dictionary<string, Purchase> publicSlots = new Dictionary<string, Purchase>();
        // END KITTY LIVE INDEXES
        // BEGIN KITTY POLL STATE
        private readonly LinkedList<Purchase> openPoll = new LinkedList<Purchase>(), refundPoll = new LinkedList<Purchase>();
        private readonly Dictionary<string, LinkedListNode<Purchase>> openPollNodes = new Dictionary<string, LinkedListNode<Purchase>>(), refundPollNodes = new Dictionary<string, LinkedListNode<Purchase>>();
        private bool pollScheduled;
        private int pollPhase, openRemaining, refundRemaining, queuedPollCount;
        private IEnumerator<KeyValuePair<string, int>> refillSlots;
        private readonly Dictionary<string, string> indexedStates = new Dictionary<string, string>();
        private double maximumPollMs;
        // END KITTY POLL STATE
        private void IndexPoll(Purchase purchase)
        {
            if (indexedStates.TryGetValue(purchase.Id, out string previous) && previous == "queued") queuedPollCount--;
            indexedStates[purchase.Id] = purchase.State;
            if (purchase.State == "queued") queuedPollCount++;
            bool open = Policy.IsOpen(purchase.State), refund = purchase.State == "refund_due";
            if (open && !openPollNodes.ContainsKey(purchase.Id)) openPollNodes.Add(purchase.Id, openPoll.AddLast(purchase));
            else if (!open && openPollNodes.TryGetValue(purchase.Id, out var node)) { openPoll.Remove(node); openPollNodes.Remove(purchase.Id); }
            if (refund && !refundPollNodes.ContainsKey(purchase.Id)) refundPollNodes.Add(purchase.Id, refundPoll.AddLast(purchase));
            else if (!refund && refundPollNodes.TryGetValue(purchase.Id, out var due)) { refundPoll.Remove(due); refundPollNodes.Remove(purchase.Id); }
        }
        private void RemoveRaidMember(ulong member, string id)
        {
            if (!memberRaids.TryGetValue(member, out var raids)) return;
            raids.Remove(id); if (raids.Count == 0) memberRaids.Remove(member);
        }
        private void IndexPurchase(Purchase purchase)
        {
            if (purchase == null || string.IsNullOrEmpty(purchase.Id) || purchase.Members == null || !Policy.ValidPrice(purchase.Price)) throw new Exception("Invalid purchase record.");
            if (!purchasesById.ContainsKey(purchase.Id)) purchaseOrder.Add(purchase.Id, purchaseOrder.Count);
            purchasesById[purchase.Id] = purchase;
            if (indexedMembers.TryGetValue(purchase.Id, out var members)) foreach (ulong member in members) RemoveRaidMember(member, purchase.Id);
            indexedMembers.Remove(purchase.Id);
            if (indexedOwners.TryGetValue(purchase.Id, out ulong owner) && ownerReviews.TryGetValue(owner, out var reviews))
            { reviews.Remove(purchase.Id); if (reviews.Count == 0) ownerReviews.Remove(owner); }
            indexedOwners[purchase.Id] = purchase.Owner;
            privateOpen.Remove(purchase.Id); publicOpen.Remove(purchase.Id); refundWork.Remove(purchase.Id);
            string slot = purchase.Pool + "/" + purchase.Slot;
            if (publicSlots.TryGetValue(slot, out var existing) && existing.Id == purchase.Id) publicSlots.Remove(slot);
            if (Policy.IsOpen(purchase.State))
            {
                if (purchase.Public)
                {
                    if (publicSlots.TryGetValue(slot, out existing) && existing.Id != purchase.Id) throw new Exception("Duplicate open public slot.");
                    publicSlots[slot] = purchase; publicOpen.Add(purchase.Id, purchase);
                }
                else privateOpen.Add(purchase.Id, purchase);
                members = purchase.Members.Concat(purchase.Owner == 0 ? Array.Empty<ulong>() : new[] { purchase.Owner }).Distinct().ToList();
                indexedMembers.Add(purchase.Id, members);
                foreach (ulong member in members)
                {
                    if (!memberRaids.TryGetValue(member, out var raids)) memberRaids.Add(member, raids = new HashSet<string>());
                    raids.Add(purchase.Id);
                }
            }
            if (purchase.State == "refund_due") refundWork.Add(purchase.Id, purchase);
            if (purchase.State == "review" || Policy.NeedsReview(purchase.State))
            {
                if (!ownerReviews.TryGetValue(purchase.Owner, out reviews)) ownerReviews.Add(purchase.Owner, reviews = new HashSet<string>());
                reviews.Add(purchase.Id);
            }
            IndexPoll(purchase);
        }
        private Purchase FindPurchase(string id)
        { return id != null && purchasesById.TryGetValue(id, out var purchase) ? purchase : null; }
        private bool HasOpenRaid(ulong member, string except = null)
        { return memberRaids.TryGetValue(member, out var raids) && raids.Count > (except != null && raids.Contains(except) ? 1 : 0); }
        private bool HasReview(ulong owner)
        { return ownerReviews.TryGetValue(owner, out var reviews) && reviews.Any(id => purchasesById[id].State == "review"); }
        private Purchase LatestUncertain(ulong owner)
        {
            if (!ownerReviews.TryGetValue(owner, out var reviews)) return null;
            Purchase latest = null;
            foreach (string id in reviews)
            {
                var purchase = purchasesById[id];
                if (Policy.NeedsReview(purchase.State) && (latest == null || purchaseOrder[id] > purchaseOrder[latest.Id])) latest = purchase;
            }
            return latest;
        }
        private void RebuildPurchaseIndexes()
        {
            openPoll.Clear(); refundPoll.Clear(); openPollNodes.Clear(); refundPollNodes.Clear(); indexedStates.Clear(); queuedPollCount = 0;
            purchasesById.Clear(); privateOpen.Clear(); publicOpen.Clear(); refundWork.Clear(); memberRaids.Clear(); ownerReviews.Clear(); indexedMembers.Clear(); indexedOwners.Clear(); purchaseOrder.Clear(); publicSlots.Clear();
            foreach (var purchase in ledger.Purchases)
            {
                if (purchase == null || purchasesById.ContainsKey(purchase.Id)) throw new Exception("Invalid/duplicate purchase identity.");
                IndexPurchase(purchase);
            }
        }
        private RecordJournal purchaseJournal;
        private bool ledgerFailed;
        private readonly Dictionary<string, int> purchasePositions = new Dictionary<string, int>();
        private void ReplayPurchaseRecord(string key, Newtonsoft.Json.Linq.JToken value)
        {
            if (key.StartsWith("p:", StringComparison.Ordinal))
            {
                var purchase = value.ToObject<Purchase>();
                if (purchase == null || key != "p:" + purchase.Id) throw new Exception("Invalid purchase journal identity.");
                if (purchasePositions.TryGetValue(purchase.Id, out int position)) ledger.Purchases[position] = purchase;
                else { purchasePositions.Add(purchase.Id, ledger.Purchases.Count); ledger.Purchases.Add(purchase); }
            }
            else if (key.StartsWith("c:", StringComparison.Ordinal))
            {
                if (!ulong.TryParse(key.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out ulong owner) || owner == 0) throw new Exception("Invalid cooldown owner.");
                ledger.Cooldowns[owner] = value.ToObject<long>();
            }
            else if (key.StartsWith("s:", StringComparison.Ordinal)) ledger.PublicNext[key.Substring(2)] = value.ToObject<long>();
            else throw new Exception("Unknown purchase journal key.");
        }
        private void WritePurchaseSnapshot(long sequence)
        {
            ledger.Sequence = sequence;
            string path = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json"), temporary = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(ledger, Formatting.Indented));
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        private void ValidatePurchaseLedger()
        {
            if (ledger == null || ledger.Sequence < 0 || ledger.Purchases == null || ledger.Cooldowns == null || ledger.PublicNext == null) throw new Exception("Invalid purchase ledger.");
            var ids = new HashSet<string>();
            foreach (var purchase in ledger.Purchases)
                if (purchase == null || string.IsNullOrEmpty(purchase.Id) || !ids.Add(purchase.Id) || purchase.Members == null || !Policy.ValidPrice(purchase.Price) ||
                    !new[] { "debit_intent", "queued", "active", "refund_due", "refund_intent", "refunded", "review", "closed" }.Contains(purchase.State))
                    throw new Exception("Invalid persisted purchase record.");
            if (ledger.Cooldowns.Any(entry => entry.Key == 0 || entry.Value < 0) || ledger.PublicNext.Any(entry => string.IsNullOrEmpty(entry.Key) || entry.Value < 0)) throw new Exception("Invalid cooldown deadline.");
        }
        private void OpenPurchaseJournal()
        {
            ValidatePurchaseLedger(); RebuildPurchaseIndexes(); purchasePositions.Clear();
            for (int i = 0; i < ledger.Purchases.Count; i++) purchasePositions.Add(ledger.Purchases[i].Id, i);
            string path = Path.Combine(Interface.Oxide.DataDirectory, Name + ".journal");
            if (string.IsNullOrEmpty(ledger.Epoch))
            {
                if (File.Exists(path) && new FileInfo(path).Length > 0) throw new Exception("Unbound purchase journal.");
                ledger.Epoch = Guid.NewGuid().ToString("N"); WritePurchaseSnapshot(0);
            }
            if (!Guid.TryParseExact(ledger.Epoch, "N", out _)) throw new Exception("Invalid purchase epoch.");
            purchaseJournal = new RecordJournal(path, ledger.Epoch, ledger.Sequence, ReplayPurchaseRecord);
            ValidatePurchaseLedger(); RebuildPurchaseIndexes();
        }
        private void SaveLedger(Purchase purchase = null)
        {
            if (ledgerFailed || purchaseJournal == null) throw new IOException("Purchase storage unavailable; uncertain memory cannot be saved.");
            try
            {
                if (purchase == null) purchaseJournal.Checkpoint(WritePurchaseSnapshot);
                else
                {
                    var values = new Dictionary<string, object> { ["p:" + purchase.Id] = purchase };
                    if (purchase.Owner != 0 && ledger.Cooldowns.TryGetValue(purchase.Owner, out long cooldown)) values.Add("c:" + purchase.Owner.ToString(CultureInfo.InvariantCulture), cooldown);
                    string slot = purchase.Pool + "/" + purchase.Slot;
                    if (purchase.Public && ledger.PublicNext.TryGetValue(slot, out long due)) values.Add("s:" + slot, due);
                    purchaseJournal.Append(values); IndexPurchase(purchase);
                }
            }
            catch { ledgerFailed = true; initialized = false; throw; } // Existing zones keep enforcing protection.
        }
        private void OnServerSave()
        {
            if (ledgerFailed || purchaseJournal == null || purchaseJournal.Bytes < 4L * 1024 * 1024) return;
            try { SaveLedger(); } catch (Exception ex) { PrintError("Purchase checkpoint failed: " + ex); }
        }

        private void Init()
        {
            permission.RegisterPermission(UsePermission, this);
            permission.RegisterPermission(AdminPermission, this);
            permission.RegisterPermission(BypassPermission, this);
            try
            {
                // Corrupt data must stop loading: resetting a ledger could duplicate charges/refunds.
                string path = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
                ledger = File.Exists(path) ? JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(path)) : new Ledger();
                if (ledger == null) throw new Exception("Null purchase ledger; preserve original file.");
                if (ledger.PublicNext == null) ledger.PublicNext = new Dictionary<string, long>();
                OpenPurchaseJournal();
                foreach (var purchase in ledger.Purchases.Where(p => Policy.NeedsReview(p.State)))
                {
                    purchase.Note = "Interrupted " + purchase.State + ": inspect Economics transaction log before resolving.";
                    purchase.State = "review";
                    PrintWarning("Payment needs review: " + purchase.Id + " " + purchase.Note);
                }
                RebuildPurchaseIndexes();
                // Recovery is a cold checkpoint: persist every reviewed interrupted intent before accepting new requests.
                purchaseJournal.Checkpoint(WritePurchaseSnapshot, true);
            }
            catch { ledgerFailed = true; initialized = false; throw; }
        }

        private void OnServerInitialized()
        {
            if (ledgerFailed || purchaseJournal == null) return;
            try { BindRaidMap(); }
            catch (Exception ex) { ledgerFailed = true; PrintError("Map binding failed before raid recovery: " + ex.Message); return; }
            initialized = true;
            timer.Every(1f, Tick);
            timer.Every(settings.ZoneCheckSeconds, EnforceZones);
            Tick();
        }

        private void BindRaidMap()
        {
            string current = MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
            if (MapIdentity.SameSave(ledger.SaveIdentity, current))
            {
                if (ledger.SaveIdentity != current)
                { ledger.SaveIdentity = current; purchaseJournal.Checkpoint(WritePurchaseSnapshot, true); }
                return;
            }
            if (ledger.Purchases.Count > 0) MapIdentity.Archive(Path.Combine(Interface.Oxide.DataDirectory, Name + ".json"), ledger);
            foreach (var purchase in ledger.Purchases.Where(p => Policy.IsOpen(p.State) || p.State == "refund_due"))
            {
                purchase.State = purchase.Public ? "closed" : "review";
                purchase.Note = "Previous or unbound save: review original-world settlement; do not refund into this save.";
            }
            ledger.SaveIdentity = current; ledger.PublicNext.Clear(); ledger.Cooldowns.Clear();
            zones.Clear(); RebuildPurchaseIndexes();
            purchaseJournal.Checkpoint(WritePurchaseSnapshot, true);
        }
        private bool BridgeReady() => RaidableBases != null && RaidableBases.IsLoaded && Equals(RaidableBases.Call("KittyApiVersion"), 6);
        private Snapshot Status(Purchase purchase)
        {
            var json = RaidableBases.Call("KittyStatus", purchase.Id) as string;
            if (json == null) throw new Exception("KittyStatus returned no response");
            return JsonConvert.DeserializeObject<Snapshot>(json);
        }

        [ChatCommand("buyraid")]
        private void BuyRaid(BasePlayer player, string command, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, UsePermission))
            { Tell(player, "你没有购买突袭的权限。"); return; }
            if (args.Length != 1) { ShowPools(player); return; }
            PurchaseRaid(player, args[0].ToLowerInvariant(), false);
        }

        [ChatCommand("kittyraid")]
        private void KittyRaid(BasePlayer player, string command, string[] args)
        {
            if (!player.IsAdmin && !permission.UserHasPermission(player.UserIDString, AdminPermission)) return;
            if (args.Length == 2 && args[0] == "spawn") { PurchaseRaid(player, args[1].ToLowerInvariant(), true); return; }
            if (args.Length == 1 && args[0] == "check") { Tell(player, CheckPools()); return; }
            Tell(player, "/kittyraid check 检查模板；/kittyraid spawn easy 免费生成自己和队友的测试基地。");
        }

        [ConsoleCommand("kittyraid.check")]
        private void ConsoleCheck(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            arg.ReplyWith(CheckPools());
        }

        [ConsoleCommand("kittyraid.ledger")]
        private void ConsoleLedger(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            arg.ReplyWith(string.Join("\n", ledger.Purchases.Where(p => p.State != "closed" && p.State != "refunded")
                .Select(p => $"{p.Id} {p.Owner} {p.Pool}/{p.Template} {p.Price} {p.State} {p.Note}")));
        }

        [ConsoleCommand("kittyraid.resolve")]
        private void ConsoleResolve(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            if (arg.Args == null || arg.Args.Length != 2) { arg.ReplyWith("kittyraid.resolve <id> refund|close (after inspecting Economics logs)"); return; }
            var purchase = FindPurchase(arg.Args[0].ToString());
            if (purchase == null || purchase.State != "review") { arg.ReplyWith("No review entry found"); return; }
            if (arg.Args[1] == "refund") { purchase.State = "refund_due"; SaveLedger(purchase); Refund(purchase); }
            else if (arg.Args[1] == "close") { purchase.State = "closed"; SaveLedger(purchase); }
            else { arg.ReplyWith("Expected refund or close"); return; }
            arg.ReplyWith(purchase.State);
        }

        private string CheckPools()
        {
            if (!BridgeReady()) return "需要带 Kitty bridge v6 的免费版 RaidableBases。";
            var lines = new List<string>();
            foreach (var entry in settings.Pools)
            {
                var lootError = RaidableBases.Call("KittyValidateLoot", entry.Value.LootTable) as string;
                lines.Add(entry.Key + "/loot: " + (lootError ?? "OK"));
                if (entry.Value.Templates.Count == 0) lines.Add(entry.Key + ": 模板池为空（不会扣钱）");
                foreach (var template in entry.Value.Templates)
                    lines.Add(entry.Key + "/" + template + ": " + (RaidableBases.Call("KittyValidate", template, entry.Value.LootTable) as string ?? "OK"));
            }
            return string.Join("\n", lines);
        }

        private void ShowPools(BasePlayer player)
        {
            Tell(player, "用法：/buyraid <难度>。仅买家及购买时的队友可进入。\n" +
                string.Join("\n", settings.Pools.Select(p => $"{p.Key} — {p.Value.DisplayName}，{p.Value.Price:0.##} 猫币")));
        }

        private void PurchaseRaid(BasePlayer player, string poolKey, bool free)
        {
            if (!busyPlayers.Add(player.userID)) return;
            try { PurchaseInternal(player, poolKey, free); }
            catch (Exception ex)
            {
                var uncertain = LatestUncertain(player.userID);
                if (uncertain != null) { uncertain.State = "review"; uncertain.Note = ex.Message; SaveLedger(uncertain); }
                PrintError(ex.ToString()); Tell(player, "购买结果待核对，请联系管理员，勿重复付款。");
            }
            finally { busyPlayers.Remove(player.userID); }
        }

        private Plugin bankInstance;
        private bool bankFailed;
        private decimal? bankLimit;
        private long largestBankSnapshot;
        private void RefreshBank()
        {
            if (ReferenceEquals(bankInstance, Economics)) return;
            bankInstance = Economics; bankFailed = false; bankLimit = null;
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (!ReferenceEquals(bankInstance, plugin)) return;
            bankInstance = null; bankFailed = true; bankLimit = null;
        }
        private bool BankBalance(ulong owner, out decimal balance)
        {
            balance = 0;
            try { return Economics != null && Economics.IsLoaded && AccountSnapshot.TryNumber(Economics.Call("Balance", owner.ToString(CultureInfo.InvariantCulture)), out balance); }
            catch { return false; }
        }
        private bool PrepareBank(ulong owner, double price, bool credit, out decimal before, out decimal expected)
        {
            before = expected = 0;
            if (price == 0) return true;
            RefreshBank();
            if (bankFailed || !Policy.ValidPrice(price) || Math.Round(price, 2) != price || !AccountSnapshot.TryNumber(price, out decimal amount) || !BankBalance(owner, out before)) return false;
            try
            {
                expected = checked(before + (credit ? amount : -amount));
                if (!AccountSnapshot.TryNumber(Math.Round((double)before + (credit ? price : -price), 2), out decimal represented) || represented != expected) return false;
                if (credit)
                {
                    if (!bankLimit.HasValue)
                    {
                        var config = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(Interface.Oxide.ConfigDirectory, "Economics.json")));
                        var value = config["Balance limit for accounts (0 to disable)"] ?? config["Maximum balance for accounts (0 to disable)"];
                        if (value == null || value.Value<decimal>() < 0) throw new Exception("Unknown Economics balance limit.");
                        bankLimit = value.Value<decimal>();
                    }
                    if (bankLimit > 0 && expected > bankLimit) return false;
                }
                return true;
            }
            catch (OverflowException) { return false; }
            catch (Exception ex) { bankFailed = true; PrintError("Raid payment provider unavailable: " + ex.Message); return false; }
        }
        private object CallBank(string operation, ulong owner, double amount)
        {
            if (amount == 0) return true;
            try { return Economics.Call(operation, owner.ToString(CultureInfo.InvariantCulture), amount); }
            catch (Exception ex) { bankFailed = true; PrintError("Raid payment requires review: " + ex.Message); return null; }
        }
        private bool ConfirmBank(ulong owner, decimal expected)
        {
            try
            {
                if (!BankBalance(owner, out decimal balance) || balance != expected) throw new Exception("Actual balance does not match full payment.");
                Economics.Call("OnServerSave");
                bool matches = AccountSnapshot.Matches(Path.Combine(Interface.Oxide.DataDirectory, "Economics.json"),
                    new Dictionary<string, decimal> { [owner.ToString(CultureInfo.InvariantCulture)] = expected }, out long bytes);
                largestBankSnapshot = Math.Max(largestBankSnapshot, bytes);
                if (!matches) throw new Exception("Persisted balance does not confirm payment.");
                return true;
            }
            catch (Exception ex) { bankFailed = true; PrintError("Raid payment requires persisted balance review: " + ex.Message); return false; }
        }
        private bool BankUnchanged(ulong owner, decimal before)
        { return BankBalance(owner, out decimal balance) && balance == before; }
        private void PurchaseInternal(BasePlayer player, string poolKey, bool free)
        {
            if (!initialized || ledgerFailed || stopping || !settings.Enabled || !BridgeReady()) { Tell(player, "突袭服务未就绪。"); return; }
            if (!settings.Pools.TryGetValue(poolKey, out var pool)) { ShowPools(player); return; }
            if (pool.Templates.Count == 0) { Tell(player, "此难度暂不可用，未扣款，请稍后重试。"); return; }
            if (HasReview(player.userID)) { Tell(player, "你有待核对的付款记录，请联系管理员。"); return; }
            if (privateOpen.Count >= settings.MaxConcurrent) { Tell(player, "当前突袭已满，请稍后再试。"); return; }
            if (HasOpenRaid(player.userID))
            { Tell(player, "你已经参加了一个突袭，请先完成它。"); return; }
            if (!free && ledger.Cooldowns.TryGetValue(player.userID, out var until) && until > Now)
            { Tell(player, $"购买冷却还剩 {until - Now} 秒。"); return; }
            var members = new List<ulong> { player.userID };
            var team = RelationshipManager.ServerInstance.FindPlayersTeam(player.userID);
            if (settings.IncludeTeamAtPurchase && team != null) members.AddRange(team.members);
            members = members.Distinct().ToList();
            if (members.Any(member => HasOpenRaid(member)))
            { Tell(player, "队友正在参加其他突袭，请先完成它。"); return; }
            var template = pool.Templates[UnityEngine.Random.Range(0, pool.Templates.Count)];
            var validation = RaidableBases.Call("KittyValidate", template, pool.LootTable) as string;
            if (validation != null) { PrintWarning("Raid template unavailable: " + validation); Tell(player, "此难度暂不可用，请联系管理员。"); return; }
            double price = free ? 0 : pool.Price;
            if (!PrepareBank(player.userID, price, false, out decimal before, out decimal expected)) { Tell(player, "购买暂不可用，未扣款，请稍后重试。"); return; }
            var purchase = new Purchase { Id = Guid.NewGuid().ToString("N"), Owner = player.userID, Members = members,
                Pool = poolKey, Template = template, Price = price, State = "debit_intent", Created = Now,
                BankOperation = "withdraw", BalanceBefore = before, BalanceExpected = expected };
            ledger.Purchases.Add(purchase);
            SaveLedger(purchase);
            object debit = CallBank("Withdraw", purchase.Owner, price);
            bool paid = Equals(debit, true) && (price == 0 || ConfirmBank(purchase.Owner, expected));
            if (!paid)
            {
                bool rejected = Equals(debit, false) && (price == 0 || BankUnchanged(purchase.Owner, before));
                purchase.State = rejected ? "closed" : "review";
                if (!rejected) bankFailed = true;
                purchase.Note = rejected ? "Withdraw rejected without balance change" : "Withdraw not durably confirmed; inspect Economics log";
                SaveLedger(purchase);
                Tell(player, purchase.State == "closed" ? "扣款被拒绝，请检查余额；余额充足时联系管理员。" : "扣款结果待核对，请联系管理员，勿重复付款。");
                return;
            }
            purchase.State = "queued";
            SaveLedger(purchase);
            var error = RaidableBases.Call("KittySpawn", purchase.Id, template, player, pool.Radius, pool.LootTable,
                members, "Private PVE | " + EnglishDifficulty(poolKey), pool.MarkerColor) as string;
            if (error != null) { CancelAndRefund(purchase, error); PrintWarning("Raid creation failed: " + error); Tell(player, "基地未能生成，请联系管理员核对退款。"); return; }
            Tell(player, $"已提交 {pool.DisplayName} 突袭，费用 {price:0.##} 猫币。正在寻找位置；失败或超时将退款。");
        }

        private void Tick()
        {
            if (!initialized || ledgerFailed || stopping || pollPhase != 0) return;
            openRemaining = openPoll.Count; refundRemaining = Math.Min(8, refundPoll.Count);
            pollPhase = 1; SchedulePoll();
        }
        private void SchedulePoll()
        {
            if (pollScheduled || pollPhase == 0 || !initialized || ledgerFailed || stopping) return;
            pollScheduled = true; timer.Once(.02f, ContinuePoll);
        }
        private void ContinuePoll()
        {
            pollScheduled = false;
            if (!initialized || ledgerFailed || stopping) { pollPhase = 0; return; }
            if (!RewardFrameBudget.TryTake(Time.frameCount)) { SchedulePoll(); return; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (pollPhase == 2)
                { if (RefillPublic()) { refillSlots?.Dispose(); refillSlots = null; pollPhase = 0; } return; }
                for (int i = 0; i < 8 && (i == 0 || clock.Elapsed.TotalMilliseconds < 2d); i++)
                {
                    Purchase purchase;
                    if (openRemaining > 0 && openPoll.First != null)
                    {
                        var node = openPoll.First; openPoll.RemoveFirst(); openPoll.AddLast(node); openRemaining--; purchase = node.Value;
                        string previous = purchase.State;
                        if (purchase.Public) PollPublic(purchase); else PollPrivate(purchase);
                        if (purchase.State != previous) break;
                    }
                    else if (refundRemaining > 0 && refundPoll.First != null)
                    {
                        openRemaining = 0;
                        var node = refundPoll.First; refundPoll.RemoveFirst(); refundPoll.AddLast(node); refundRemaining--; purchase = node.Value;
                        Refund(purchase); break;
                    }
                    else { openRemaining = refundRemaining = 0; break; }
                    if (!initialized || ledgerFailed || stopping) { pollPhase = 0; return; }
                }
                if (openRemaining <= 0 && refundRemaining <= 0 || openPoll.Count == 0 && refundPoll.Count == 0) pollPhase = 2;
            }
            catch (Exception ex) { refillSlots?.Dispose(); refillSlots = null; pollPhase = 0; PrintError("Raid polling stopped for this cycle: " + ex); }
            finally { maximumPollMs = Math.Max(maximumPollMs, clock.Elapsed.TotalMilliseconds); SchedulePoll(); }
        }
        private void PollPrivate(Purchase purchase)
        {
            if (purchase.Public) return;
            if (purchase.State == "refund_due") { Refund(purchase); return; }
            if (purchase.State != "queued" && purchase.State != "active") return;
            if (!BridgeReady()) return; // Preserve cached protection until the core returns.
            var status = Status(purchase);
            if (status.HasLocation && status.State != "ended" && status.State != "cancelled")
                zones[purchase.Id] = new Zone { Purchase = purchase, Center = new Vector3(status.X, status.Y, status.Z), Radius = status.Radius };
            if (purchase.State == "queued" && status.Delivered)
            {
                purchase.State = "active";
                purchase.Delivered = Now;
                RaidableBases.Call("KittySetDeadline", purchase.Id, purchase.Delivered + settings.MaxRaidMinutes * 60L);
                ledger.Cooldowns[purchase.Owner] = Now + settings.CooldownSeconds;
                SaveLedger(purchase);
                Notify(purchase, $"基地已就绪！{purchase.Pool} / {purchase.Template}，坐标 X={status.X:0} Z={status.Z:0}。地图上可查看基地标记。仅购买时的队友可进入。");
            }
            if (status.State == "missing" || status.State == "ended" || status.State == "cancelled")
            {
                if (purchase.State == "queued") CancelAndRefund(purchase, "生成未完成或服务器重启");
                else Close(purchase);
            }
            else if (purchase.State == "queued" && Now - purchase.Created >= settings.SpawnTimeoutSeconds)
                CancelAndRefund(purchase, "生成超时");
            else if (purchase.State == "active" && Now - purchase.Delivered >= settings.MaxRaidMinutes * 60L)
            {
                if (Equals(RaidableBases.Call("KittyCancel", purchase.Id), true)) Close(purchase);
            }
        }


        private static string EnglishDifficulty(string pool) => pool == "normal" ? "Medium" : pool == "easy" ? "Easy" : pool == "hard" ? "Hard" : pool;

        private void PollPublic(Purchase raid)
        {
            if (!BridgeReady()) return;
            var status = Status(raid);
            if (status.HasLocation && status.State != "ended" && status.State != "cancelled")
                zones[raid.Id] = new Zone { Purchase = raid, Center = new Vector3(status.X, status.Y, status.Z), Radius = status.Radius };
            if (status.Delivered && raid.State == "queued")
            {
                raid.State = "active"; raid.Delivered = Now; SaveLedger(raid);
                RaidableBases.Call("KittySetDeadline", raid.Id, raid.Delivered + settings.Public.UnclaimedMinutes * 60L);
                Puts("Public raid ready: " + raid.Pool + "/" + raid.Slot + " " + raid.Template);
            }
            bool gone = status.State == "missing" || status.State == "ended" || status.State == "cancelled";
            bool expired = raid.State == "queued" ? Now - raid.Created >= settings.SpawnTimeoutSeconds :
                Now - (raid.Claimed > 0 ? raid.Claimed : raid.Delivered) >= (raid.Claimed > 0 ? settings.Public.ClaimedMinutes : settings.Public.UnclaimedMinutes) * 60L;
            if ((gone || expired) && Equals(RaidableBases.Call("KittyCancel", raid.Id), true)) Close(raid);
        }


        private IEnumerable<KeyValuePair<string, int>> PublicSlotCandidates()
        {
            foreach (var quota in settings.Public.Counts)
                for (int slot = 0; slot < quota.Value; slot++) yield return new KeyValuePair<string, int>(quota.Key, slot);
        }
        private bool RefillPublic()
        {
            if (!BridgeReady() || !settings.Enabled || !settings.Public.Enabled || settings.Public.PauseWhenEmpty && BasePlayer.activePlayerList.Count == 0 || queuedPollCount > 0) return true;
            if (refillSlots == null) refillSlots = PublicSlotCandidates().GetEnumerator();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int scanned = 0; scanned < 32 && (scanned == 0 || clock.Elapsed.TotalMilliseconds < 2d); scanned++)
            {
                if (!refillSlots.MoveNext()) return true;
                var candidate = refillSlots.Current;
                var pool = settings.Pools[candidate.Key];
                if (pool.Templates.Count == 0) continue;
                string key = candidate.Key + "/" + candidate.Value;
                if (publicSlots.ContainsKey(key) || ledger.PublicNext.TryGetValue(key, out long due) && due > Now) continue;
                var template = pool.Templates[UnityEngine.Random.Range(0, pool.Templates.Count)];
                if (RaidableBases.Call("KittyValidate", template, pool.LootTable) is string) return true;
                var raid = new Purchase { Id = Guid.NewGuid().ToString("N"), Public = true, Slot = candidate.Value, Pool = candidate.Key,
                    Template = template, State = "queued", Created = Now };
                ledger.Purchases.Add(raid); SaveLedger(raid);
                var error = RaidableBases.Call("KittySpawnPublic", raid.Id, template, pool.Radius, pool.LootTable,
                    "Public PVE | " + EnglishDifficulty(candidate.Key), pool.MarkerColor) as string;
                if (error != null) { PrintWarning("Public spawn: " + error); Close(raid); }
                return true;
            }
            return false;
        }

        private object OnKittyRaidClaim(string requestId, BasePlayer player)
        {
            if (ledgerFailed || stopping || player == null || !player.IsConnected) return false;
            var raid = FindPurchase(requestId);
            if (raid == null || !raid.Public || !Policy.IsOpen(raid.State)) return false;
            // The core may retry after the durable ownership frame but before its own SetOwner.
            if (raid.Owner != 0) return raid.Owner == player.userID ? (object)new List<ulong>(raid.Members) : false;
            var members = new List<ulong> { player.userID };
            var team = RelationshipManager.ServerInstance.FindPlayersTeam(player.userID);
            if (team != null) members.AddRange(team.members);
            members = members.Distinct().ToList();
            if (members.Any(member => HasOpenRaid(member, requestId)))
            { Tell(player, "你或队友已有进行中的突袭，完成后再开打下一座。"); return false; }
            ulong previousOwner = raid.Owner; var previousMembers = raid.Members; long previousClaimed = raid.Claimed;
            raid.Owner = player.userID; raid.Members = members; raid.Claimed = Now;
            try { SaveLedger(raid); }
            catch { raid.Owner = previousOwner; raid.Members = previousMembers; raid.Claimed = previousClaimed; throw; }
            // Core SetOwner follows this callback; refresh on the next tick after ownership is installed.
            NextTick(() => RaidableBases?.Call("KittySetDeadline", raid.Id, raid.Claimed + settings.Public.ClaimedMinutes * 60L));
            Tell(player, "已取得本场公共突袭归属，仅你和此刻的队友可进入和领取奖励。");
            NextTick(EnforceZones);
            return members;
        }

        [ConsoleCommand("kittyraid.public")]
        private void PublicStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            arg.ReplyWith("Enabled=" + settings.Public.Enabled + "; pollOpen=" + openPoll.Count + "; refundWork=" + refundPoll.Count + "; maximumPollMs=" + maximumPollMs.ToString("F2", CultureInfo.InvariantCulture) + "; largestBankSnapshot=" + largestBankSnapshot + "\n" + string.Join("\n", settings.Public.Counts.Select(q =>
                q.Key + ": " + publicOpen.Values.Count(p => p.Pool == q.Key && p.State == "active") + " active, " +
                publicOpen.Values.Count(p => p.Pool == q.Key && p.State == "queued") + " queued / " + q.Value)));
        }

        private void Close(Purchase purchase)
        {
            if (purchase.Public && purchase.State != "closed")
                ledger.PublicNext[purchase.Pool + "/" + purchase.Slot] = Now + UnityEngine.Random.Range(settings.Public.RefillMinSeconds, settings.Public.RefillMaxSeconds + 1);
            purchase.State = "closed";
            zones.Remove(purchase.Id);
            RaidableBases?.Call("KittyForget", purchase.Id);
            SaveLedger(purchase);
            if (purchase.Public && purchase.Owner == 0) QueueDropCleanup(purchase);
        }

        // BEGIN KITTY DROP CLEANUP
        // Current native drops only: group nodes are reused for cleanup, not copied into an unbounded job queue.
        private sealed class DropGroup
        {
            public Purchase Purchase; public bool Closing;
            public readonly LinkedList<BaseEntity> Entities = new LinkedList<BaseEntity>();
            public LinkedListNode<DropGroup> Node;
        }
        private readonly Dictionary<string, DropGroup> dropGroups = new Dictionary<string, DropGroup>();
        private readonly Dictionary<BaseEntity, LinkedListNode<BaseEntity>> dropNodes = new Dictionary<BaseEntity, LinkedListNode<BaseEntity>>();
        private readonly LinkedList<DropGroup> dropGroupOrder = new LinkedList<DropGroup>();
        private int closedDropGroups, dropCleanupFrame = -1;
        private bool dropCleanupScheduled;
        private void TrackDrop(BaseEntity entity, Purchase purchase)
        {
            ForgetDrop(entity);
            if (!dropGroups.TryGetValue(purchase.Id, out var group))
            {
                group = new DropGroup { Purchase = purchase }; dropGroups.Add(purchase.Id, group);
                group.Node = dropGroupOrder.AddLast(group);
            }
            protectedDrops.Add(entity, purchase); dropNodes.Add(entity, group.Entities.AddLast(entity));
            if (purchase.State == "closed") QueueDropCleanup(purchase);
        }
        private void ForgetDrop(BaseEntity entity)
        {
            if (!protectedDrops.TryGetValue(entity, out var purchase)) return;
            protectedDrops.Remove(entity);
            if (!dropNodes.TryGetValue(entity, out var node)) return;
            dropNodes.Remove(entity); node.List?.Remove(node);
            if (!dropGroups.TryGetValue(purchase.Id, out var group) || group.Entities.Count != 0) return;
            if (group.Closing) closedDropGroups--;
            dropGroupOrder.Remove(group.Node); dropGroups.Remove(purchase.Id);
        }
        private void QueueDropCleanup(Purchase purchase)
        {
            if (!dropGroups.TryGetValue(purchase.Id, out var group)) return;
            if (!group.Closing) { group.Closing = true; closedDropGroups++; }
            ScheduleDropCleanup();
        }
        private void ScheduleDropCleanup()
        {
            if (stopping || closedDropGroups == 0 || dropCleanupScheduled) return;
            dropCleanupScheduled = true; timer.Once(.02f, ContinueDropCleanup);
        }
        private void ContinueDropCleanup()
        {
            dropCleanupScheduled = false;
            if (stopping || closedDropGroups == 0) return;
            if (dropCleanupFrame == Time.frameCount || !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleDropCleanup(); return; }
            dropCleanupFrame = Time.frameCount;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int visited = 0; visited < 32 && dropGroupOrder.First != null && (visited == 0 || clock.Elapsed.TotalMilliseconds < 1d); visited++)
            {
                var group = dropGroupOrder.First.Value;
                dropGroupOrder.Remove(group.Node); dropGroupOrder.AddLast(group.Node);
                if (!group.Closing) continue;
                var entity = group.Entities.First.Value;
                if (protectedDrops.TryGetValue(entity, out var purchase) && ReferenceEquals(purchase, group.Purchase) && purchase.Public && purchase.Owner == 0 && purchase.State == "closed")
                {
                    try { if (entity != null && !entity.IsDestroyed) entity.Kill(); }
                    catch (Exception error) { PrintError("Public raid drop cleanup retained for retry: " + error.Message); ScheduleDropCleanup(); return; }
                }
                ForgetDrop(entity); break;
            }
            ScheduleDropCleanup();
        }
        // END KITTY DROP CLEANUP

        private void CancelAndRefund(Purchase purchase, string reason)
        {
            // The bridge cancels the actual request, not a matching filename or a future unrelated raid.
            if (!BridgeReady() || !Equals(RaidableBases.Call("KittyCancel", purchase.Id), true)) return;
            zones.Remove(purchase.Id);
            RaidableBases.Call("KittyForget", purchase.Id);
            purchase.State = "refund_due";
            purchase.Note = reason;
            SaveLedger(purchase);
            Refund(purchase);
        }

        private void Refund(Purchase purchase)
        {
            if (purchase.State != "refund_due" || !PrepareBank(purchase.Owner, purchase.Price, true, out decimal before, out decimal expected)) return;
            purchase.State = "refund_intent"; purchase.BankOperation = "deposit";
            purchase.BalanceBefore = before; purchase.BalanceExpected = expected;
            SaveLedger(purchase);
            object result = CallBank("Deposit", purchase.Owner, purchase.Price);
            bool success = Equals(result, true) && (purchase.Price == 0 || ConfirmBank(purchase.Owner, expected));
            bool rejected = Equals(result, false) && BankUnchanged(purchase.Owner, before);
            purchase.State = success ? "refunded" : rejected ? "refund_due" : "review";
            if (!success && !rejected) { bankFailed = true; purchase.Note += "; Refund not durably confirmed; inspect Economics log"; }
            SaveLedger(purchase);
            if (success) Notify(purchase, $"突袭未生成，已退回 {purchase.Price:0.##} 猫币。原因：{purchase.Note}");
        }

        private bool Allowed(BasePlayer player, Zone zone) => player != null && (zone.Purchase.Public && zone.Purchase.Owner == 0 || Policy.HasAccess(player.userID,
            zone.Purchase.Owner, zone.Purchase.Members, permission.UserHasPermission(player.UserIDString, BypassPermission)));
        private static bool Contains(Zone zone, Vector3 position) => Policy.Inside(position.x, position.z, zone.Center.x, zone.Center.z, zone.Radius);
        private Zone DeniedZone(BasePlayer player, Vector3 position) => zones.Values.FirstOrDefault(z => Contains(z, position) && !Allowed(player, z));

        // BEGIN KITTY ZONE SWEEP
        private int zoneSweepRemaining, zoneSweepCursor, zoneSweepFrame = -1;
        private bool zoneSweepScheduled;
        private void EnforceZones()
        {
            if (stopping || zones.Count == 0 || zoneSweepRemaining > 0) return;
            zoneSweepRemaining = BasePlayer.activePlayerList.Count;
            ScheduleZoneSweep();
        }
        private void ScheduleZoneSweep()
        {
            if (stopping || zoneSweepScheduled || zoneSweepRemaining == 0) return;
            zoneSweepScheduled = true; timer.Once(.02f, ContinueZoneSweep);
        }
        private void ContinueZoneSweep()
        {
            zoneSweepScheduled = false;
            if (stopping || zones.Count == 0) { zoneSweepRemaining = 0; return; }
            if (zoneSweepFrame == Time.frameCount || !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleZoneSweep(); return; }
            zoneSweepFrame = Time.frameCount;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int visited = 0; visited < 128 && zoneSweepRemaining > 0 && (visited == 0 || clock.Elapsed.TotalMilliseconds < 1d); visited++)
            {
                int count = BasePlayer.activePlayerList.Count;
                if (count == 0) { zoneSweepRemaining = 0; break; }
                if (zoneSweepCursor >= count) zoneSweepCursor = 0;
                var player = BasePlayer.activePlayerList[zoneSweepCursor++]; zoneSweepRemaining--;
                if (player == null || player.IsDead() || !player.IsConnected) continue;
                var denied = DeniedZone(player, player.transform.position);
                if (denied != null) { Eject(player, denied); break; } // At most one native safe-position search per shared slot.
                lastOutside[player.userID] = player.transform.position;
            }
            ScheduleZoneSweep();
        }
        // END KITTY ZONE SWEEP

        private void OnPlayerEnteredRaidableBase(BasePlayer player, Vector3 position) => EnforcePlayer(player);
        private void OnKittyRaidLocation(string requestId, Vector3 position, float radius)
        {
            var purchase = FindPurchase(requestId);
            if (purchase == null || !Policy.IsOpen(purchase.State)) return;
            zones[requestId] = new Zone { Purchase = purchase, Center = position, Radius = radius };
            EnforceZones();
        }
        private void OnPlayerConnected(BasePlayer player) => NextTick(() => EnforcePlayer(player));
        private void OnPlayerRespawned(BasePlayer player) => NextTick(() => EnforcePlayer(player));
        private void OnPlayerDisconnected(BasePlayer player, string reason) { lastOutside.Remove(player.userID); messages.Remove(player.userID); }
        private void EnforcePlayer(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            var zone = DeniedZone(player, player.transform.position);
            if (zone != null) Eject(player, zone);
        }

        private bool SafePosition(BasePlayer player, Vector3 candidate, out Vector3 result)
        {
            result = candidate;
            if (DeniedZone(player, candidate) != null) return false;
            int mask = LayerMask.GetMask("Terrain", "World", "Construction", "Deployed");
            float y = TerrainMeta.HeightMap.GetHeight(candidate);
            if (!Physics.Raycast(new Vector3(candidate.x, y + 150f, candidate.z), Vector3.down, out var hit, 350f, mask)) return false;
            if (hit.normal.y < 0.65f || hit.point.y < TerrainMeta.WaterMap.GetHeight(hit.point)) return false;
            result = hit.point + Vector3.up * 0.2f;
            return !Physics.CheckCapsule(result + Vector3.up * 0.5f, result + Vector3.up * 1.5f, 0.35f, mask);
        }

        private void Eject(BasePlayer player, Zone zone)
        {
            Vector3 target = Vector3.zero;
            bool found = lastOutside.TryGetValue(player.userID, out var previous) && SafePosition(player, previous, out target);
            for (int i = 0; !found && i < 48; i++)
            {
                float angle = i * Mathf.PI * 2f / 16f;
                float distance = zone.Radius + 12f + (i / 16) * 15f;
                var candidate = zone.Center + new Vector3(Mathf.Cos(angle) * distance, 0, Mathf.Sin(angle) * distance);
                found = SafePosition(player, candidate, out target);
            }
            if (!found)
            {
                // No blind teleport to water, inside foundations, or another private zone.
                player.Kick("你进入了私人突袭区域且没有安全退出点，请联系管理员。");
                return;
            }
            player.EndLooting();
            if (player.isMounted) player.GetMounted()?.DismountPlayer(player, true);
            player.SetParent(null, true, true);
            player.Teleport(target);
            lastOutside[player.userID] = target;
            DeniedMessage(player);
        }

        private object CanLootEntity(BasePlayer player, BaseEntity entity) => BlockInteraction(player, entity);
        private object OnItemPickup(Item item, BasePlayer player) => BlockInteraction(player, item?.GetWorldEntity());
        private void OnEntitySpawned(BaseEntity entity)
        {
            if (!(entity is DroppedItemContainer || entity is LootableCorpse || entity is DroppedItem)) return;
            // Capture player ownership before the raid core can normalize corpse IDs.
            if (entity is DroppedItem initialItem && initialItem.DroppedBy != 0 ||
                entity is DroppedItemContainer initialBag && initialBag.playerSteamID >= 76561197960265728UL ||
                entity is PlayerCorpse initialCorpse && initialCorpse.playerSteamID >= 76561197960265728UL) return;
            NextTick(() =>
            {
                if (entity == null || entity.IsDestroyed) return;
                // Player belongings stay under the server's ordinary death/drop policy.
                if (entity is DroppedItem item && item.DroppedBy != 0 ||
                    entity is DroppedItemContainer bag && bag.playerSteamID >= 76561197960265728UL ||
                    entity is PlayerCorpse corpse && corpse.playerSteamID >= 76561197960265728UL) return;
                var zone = zones.Values.FirstOrDefault(z => z.Purchase.Public && Contains(z, entity.transform.position));
                if (zone != null) TrackDrop(entity, zone.Purchase);
            });
        }
        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity is BaseEntity dropped) ForgetDrop(dropped);
        }
        private object CanPickupEntity(BasePlayer player, BaseCombatEntity entity) => BlockInteraction(player, entity);
        private object CanUseLockedEntity(BasePlayer player, BaseLock entity) => BlockInteraction(player, entity);
        private object BlockInteraction(BasePlayer player, BaseEntity entity)
        {
            if (player != null && entity != null && protectedDrops.TryGetValue(entity, out var raid) &&
                (raid.Owner == 0 || !Policy.HasAccess(player.userID, raid.Owner, raid.Members, false)))
            { DeniedMessage(player); return false; }
            if (player != null && entity != null && zones.Values.Any(z => z.Purchase.Public && z.Purchase.Owner == 0 && Contains(z, entity.transform.position)))
            { Tell(player, "先攻击基地建筑、门或守卫取得本场归属，再搜刮奖励。"); return false; }
            if (player != null && entity != null && (DeniedZone(player, entity.transform.position) != null || DeniedZone(player, player.transform.position) != null))
            { DeniedMessage(player); return false; }
            return null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo hit) => BlockDamage(entity, hit);
        private object CanEntityTakeDamage(BaseCombatEntity entity, HitInfo hit) => BlockDamage(entity, hit);
        private object BlockDamage(BaseCombatEntity entity, HitInfo hit)
        {
            if (entity == null || hit == null || zones.Count == 0) return null;
            var attacker = hit.InitiatorPlayer;
            ulong owner = attacker != null ? attacker.userID : hit.Initiator != null ? hit.Initiator.OwnerID : 0;
            // NPCs have nonzero virtual user IDs; some integrations even assign Steam-shaped IDs.
            // Enforce player ownership only. NPC/environmental policy remains with the raid core/PVE plugins.
            if (attacker != null && attacker.IsNpc || !owner.IsSteamId()) return null;
            bool bypass = permission.UserHasPermission(owner.ToString(), BypassPermission);
            foreach (var zone in zones.Values)
            {
                if (zone.Purchase.Public && zone.Purchase.Owner == 0) continue;
                if (Policy.HasAccess(owner, zone.Purchase.Owner, zone.Purchase.Members, bypass)) continue;
                if (!Contains(zone, entity.transform.position) && (attacker == null || !Contains(zone, attacker.transform.position))) continue;
                hit.damageTypes.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                if (attacker != null) DeniedMessage(attacker);
                return false;
            }
            return null;
        }

        private void DeniedMessage(BasePlayer player)
        {
            if (messages.TryGetValue(player.userID, out var until) && until > Time.realtimeSinceStartup) return;
            messages[player.userID] = Time.realtimeSinceStartup + 5f;
            Tell(player, "这是其他队伍的私人突袭区域，禁止进入和干扰。");
        }
        private void Tell(BasePlayer player, string message) => SendReply(player, "【小猫咪突袭】" + message);
        private void Notify(Purchase purchase, string message)
        {
            var player = BasePlayer.FindByID(purchase.Owner);
            if (player != null && player.IsConnected) Tell(player, message);
            Puts(purchase.Id + " " + message);
        }

        private void Unload()
        {
            stopping = true; pollPhase = 0; pollScheduled = false; refillSlots?.Dispose(); refillSlots = null;
            if (ledger == null) return;
            // Cleanup continues even when storage fails. Refunds require a durable intent; cancellation does not.
            foreach (var purchase in privateOpen.Values.Concat(publicOpen.Values).Where(p => p.State == "queued" || p.State == "active").ToArray())
            {
                try
                {
                    if (!BridgeReady()) continue;
                    var status = Status(purchase);
                    if (!ledgerFailed && !purchase.Public && Policy.Refundable(purchase.State, status.Delivered))
                        CancelAndRefund(purchase, "扩展卸载或重载");
                    else if (Equals(RaidableBases.Call("KittyCancel", purchase.Id), true))
                    {
                        if (!ledgerFailed) Close(purchase);
                        else { zones.Remove(purchase.Id); RaidableBases.Call("KittyForget", purchase.Id); }
                    }
                }
                catch (Exception ex)
                {
                    PrintError("Raid unload cleanup failed for " + purchase.Id + ": " + ex.Message);
                    try { if (BridgeReady()) RaidableBases.Call("KittyCancel", purchase.Id); }
                    catch (Exception cancel) { PrintError("Raid cancellation requires operator cleanup: " + purchase.Id + " " + cancel.Message); }
                }
            }
            foreach (var entity in protectedDrops.Keys.ToArray())
                if (entity != null && !entity.IsDestroyed) entity.Kill();
            protectedDrops.Clear(); dropNodes.Clear(); dropGroups.Clear(); dropGroupOrder.Clear(); closedDropGroups = 0;
            if (!ledgerFailed && purchaseJournal != null) try { SaveLedger(); } catch (Exception ex) { PrintError("Purchase checkpoint failed: " + ex); }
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
