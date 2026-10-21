// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 KittyRaidExtensions contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Kitty Raid Extensions", "KittyRaid contributors", "0.2.1")]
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
        }

        public class Ledger
        {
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
                    !Policy.ValidPrice(pool.Price) || pool.Radius < 25 || pool.Radius > 150 || float.IsNaN(pool.Radius) ||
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
            purchasesById.Clear(); privateOpen.Clear(); publicOpen.Clear(); refundWork.Clear(); memberRaids.Clear(); ownerReviews.Clear(); indexedMembers.Clear(); indexedOwners.Clear(); purchaseOrder.Clear(); publicSlots.Clear();
            foreach (var purchase in ledger.Purchases)
            {
                if (purchase == null || purchasesById.ContainsKey(purchase.Id)) throw new Exception("Invalid/duplicate purchase identity.");
                IndexPurchase(purchase);
            }
        }
        private void SaveLedger(Purchase purchase = null)
        {
            if (purchase != null) IndexPurchase(purchase);
            Interface.Oxide.DataFileSystem.WriteObject(Name, ledger);
        }

        private void Init()
        {
            permission.RegisterPermission(UsePermission, this);
            permission.RegisterPermission(AdminPermission, this);
            permission.RegisterPermission(BypassPermission, this);
            // Corrupt data must stop loading: resetting a ledger could duplicate charges/refunds.
            ledger = Interface.Oxide.DataFileSystem.ReadObject<Ledger>(Name) ?? new Ledger();
            if (ledger.Purchases == null || ledger.Cooldowns == null) throw new Exception("Invalid purchase ledger");
            foreach (var purchase in ledger.Purchases.Where(p => Policy.NeedsReview(p.State)))
            {
                purchase.Note = "Interrupted " + purchase.State + ": inspect Economics transaction log before resolving.";
                purchase.State = "review";
                PrintWarning("Payment needs review: " + purchase.Id + " " + purchase.Note);
            }
            if (ledger.PublicNext == null) ledger.PublicNext = new Dictionary<string, long>();
            RebuildPurchaseIndexes(); SaveLedger();
        }

        private void OnServerInitialized()
        {
            initialized = true;
            timer.Every(1f, Tick);
            timer.Every(settings.ZoneCheckSeconds, EnforceZones);
            Tick();
        }

        private bool BridgeReady() => RaidableBases != null && Equals(RaidableBases.Call("KittyApiVersion"), 6);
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

        private void PurchaseInternal(BasePlayer player, string poolKey, bool free)
        {
            if (!initialized || stopping || !settings.Enabled || !BridgeReady()) { Tell(player, "突袭服务未就绪。"); return; }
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
            if (price > 0 && Economics == null) { Tell(player, "购买暂不可用，未扣款，请稍后重试。"); return; }
            var purchase = new Purchase { Id = Guid.NewGuid().ToString("N"), Owner = player.userID, Members = members,
                Pool = poolKey, Template = template, Price = price, State = "debit_intent", Created = Now };
            ledger.Purchases.Add(purchase);
            SaveLedger(purchase);
            object debit = price == 0 ? (object)true : Economics.Call("Withdraw", player.UserIDString, price);
            if (!Equals(debit, true))
            {
                purchase.State = Equals(debit, false) ? "closed" : "review";
                purchase.Note = Equals(debit, false) ? "Withdraw rejected" : "Withdraw result unknown; inspect Economics log";
                SaveLedger(purchase);
                Tell(player, Equals(debit, false) ? "扣款被拒绝，请检查余额；余额充足时联系管理员。" : "扣款结果待核对，请联系管理员，勿重复付款。");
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
            if (!initialized || stopping) return;
            try
            {
                TickPublic();
                foreach (var purchase in privateOpen.Values.Concat(refundWork.Values).ToArray())
                {
                    if (purchase.Public) continue;
                    if (purchase.State == "refund_due") { Refund(purchase); continue; }
                    if (purchase.State != "queued" && purchase.State != "active") continue;
                    if (!BridgeReady()) continue; // Preserve cached protection until the core returns.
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
            }
            catch (Exception ex) { PrintError("Raid tick: " + ex); }
        }

        private static string EnglishDifficulty(string pool) => pool == "normal" ? "Medium" : pool == "easy" ? "Easy" : pool == "hard" ? "Hard" : pool;

        private void TickPublic()
        {
            if (!BridgeReady()) return;
            foreach (var raid in publicOpen.Values.ToArray())
            {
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
            if (!settings.Enabled || !settings.Public.Enabled || settings.Public.PauseWhenEmpty && BasePlayer.activePlayerList.Count == 0) return;
            // One automatic request at a time; queued requests already occupy a slot.
            if (privateOpen.Values.Any(p => p.State == "queued") || publicOpen.Values.Any(p => p.State == "queued")) return;
            foreach (var quota in settings.Public.Counts)
            {
                var pool = settings.Pools[quota.Key];
                if (pool.Templates.Count == 0) continue;
                for (int slot = 0; slot < quota.Value; slot++)
                {
                    if (publicSlots.ContainsKey(quota.Key + "/" + slot)) continue;
                    string key = quota.Key + "/" + slot;
                    if (ledger.PublicNext.TryGetValue(key, out var due) && due > Now) continue;
                    var template = pool.Templates[UnityEngine.Random.Range(0, pool.Templates.Count)];
                    if (RaidableBases.Call("KittyValidate", template, pool.LootTable) is string) return;
                    var raid = new Purchase { Id = Guid.NewGuid().ToString("N"), Public = true, Slot = slot, Pool = quota.Key,
                        Template = template, State = "queued", Created = Now };
                    ledger.Purchases.Add(raid); SaveLedger(raid);
                    var error = RaidableBases.Call("KittySpawnPublic", raid.Id, template, pool.Radius, pool.LootTable,
                        "Public PVE | " + EnglishDifficulty(quota.Key), pool.MarkerColor) as string;
                    if (error != null) { PrintWarning("Public spawn: " + error); Close(raid); }
                    return;
                }
            }
        }

        private object OnKittyRaidClaim(string requestId, BasePlayer player)
        {
            if (stopping || player == null || !player.IsConnected) return false;
            var raid = FindPurchase(requestId);
            if (raid == null || !raid.Public || !Policy.IsOpen(raid.State) || raid.Owner != 0) return false;
            var members = new List<ulong> { player.userID };
            var team = RelationshipManager.ServerInstance.FindPlayersTeam(player.userID);
            if (team != null) members.AddRange(team.members);
            members = members.Distinct().ToList();
            if (members.Any(member => HasOpenRaid(member, requestId)))
            { Tell(player, "你或队友已有进行中的突袭，完成后再开打下一座。"); return false; }
            raid.Owner = player.userID; raid.Members = members; raid.Claimed = Now;
            SaveLedger(raid);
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
            arg.ReplyWith("Enabled=" + settings.Public.Enabled + "\n" + string.Join("\n", settings.Public.Counts.Select(q =>
                q.Key + ": " + publicOpen.Values.Count(p => p.Pool == q.Key && p.State == "active") + " active, " +
                publicOpen.Values.Count(p => p.Pool == q.Key && p.State == "queued") + " queued / " + q.Value)));
        }

        private void Close(Purchase purchase)
        {
            if (purchase.Public && purchase.Owner == 0)
                foreach (var entry in protectedDrops.Where(x => x.Value.Id == purchase.Id).ToArray())
                {
                    protectedDrops.Remove(entry.Key);
                    if (entry.Key != null && !entry.Key.IsDestroyed) entry.Key.Kill();
                }
            if (purchase.Public && purchase.State != "closed")
                ledger.PublicNext[purchase.Pool + "/" + purchase.Slot] = Now + UnityEngine.Random.Range(settings.Public.RefillMinSeconds, settings.Public.RefillMaxSeconds + 1);
            purchase.State = "closed";
            zones.Remove(purchase.Id);
            RaidableBases?.Call("KittyForget", purchase.Id);
            SaveLedger(purchase);
        }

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
            if (purchase.State != "refund_due" || (purchase.Price > 0 && Economics == null)) return;
            purchase.State = "refund_intent";
            SaveLedger(purchase);
            object result;
            try { result = purchase.Price == 0 ? (object)true : Economics.Call("Deposit", purchase.Owner.ToString(), purchase.Price); }
            catch (Exception ex) { result = null; purchase.Note += "; " + ex.Message; }
            bool success = Equals(result, true);
            purchase.State = success ? "refunded" : Equals(result, false) ? "refund_due" : "review";
            if (result == null) purchase.Note += "; Deposit result unknown; inspect Economics log";
            SaveLedger(purchase);
            if (success) Notify(purchase, $"突袭未生成，已退回 {purchase.Price:0.##} 猫币。原因：{purchase.Note}");
        }

        private bool Allowed(BasePlayer player, Zone zone) => player != null && (zone.Purchase.Public && zone.Purchase.Owner == 0 || Policy.HasAccess(player.userID,
            zone.Purchase.Owner, zone.Purchase.Members, permission.UserHasPermission(player.UserIDString, BypassPermission)));
        private static bool Contains(Zone zone, Vector3 position) => Policy.Inside(position.x, position.z, zone.Center.x, zone.Center.z, zone.Radius);
        private Zone DeniedZone(BasePlayer player, Vector3 position) => zones.Values.FirstOrDefault(z => Contains(z, position) && !Allowed(player, z));

        private void EnforceZones()
        {
            if (stopping || zones.Count == 0) return;
            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || player.IsDead() || !player.IsConnected) continue;
                var denied = DeniedZone(player, player.transform.position);
                if (denied != null) Eject(player, denied);
                else lastOutside[player.userID] = player.transform.position;
            }
        }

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
            if (player.isMounted) player.GetMounted()?.DismountPlayer(player);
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
                if (zone != null) protectedDrops[entity] = zone.Purchase;
            });
        }
        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity is BaseEntity dropped) protectedDrops.Remove(dropped);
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
            if (entity == null || hit == null) return null;
            var attacker = hit.InitiatorPlayer;
            ulong owner = attacker != null ? attacker.userID : hit.Initiator != null ? hit.Initiator.OwnerID : 0;
            if (owner == 0) return null; // Preserve NPC/environmental damage.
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
            stopping = true;
            if (ledger == null) return;
            // A protection plugin must not leave unprotected private raids behind on unload.
            foreach (var purchase in privateOpen.Values.Concat(publicOpen.Values).Where(p => p.State == "queued" || p.State == "active").ToArray())
            {
                if (!BridgeReady()) continue;
                var status = Status(purchase);
                if (purchase.Public)
                {
                    if (Equals(RaidableBases.Call("KittyCancel", purchase.Id), true)) Close(purchase);
                    continue;
                }
                if (Policy.Refundable(purchase.State, status.Delivered)) CancelAndRefund(purchase, "扩展卸载或重载");
                else if (Equals(RaidableBases.Call("KittyCancel", purchase.Id), true)) Close(purchase);
            }
            foreach (var entity in protectedDrops.Keys.ToArray())
                if (entity != null && !entity.IsDestroyed) entity.Kill();
            protectedDrops.Clear();
            SaveLedger();
        }
    }
}
