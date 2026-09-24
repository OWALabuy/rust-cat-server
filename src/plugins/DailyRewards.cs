using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Daily Rewards", "OWALabuy", "0.1.0")]
    [Description("Daily sign-in, playtime rewards and a free draw in one panel.")]
    public class DailyRewards : RustPlugin
    {
        [PluginReference] private Plugin Economics, HeliChallenge;

        private const string Panel = "DailyRewards.Panel";
        private const int ShanghaiOffsetHours = 8;

        private sealed class Reward
        {
            [JsonProperty("Item shortname (empty for Economics)")] public string Shortname;
            [JsonProperty("Amount")] public int Amount;
            [JsonProperty("Chinese name")] public string NameZh;
            [JsonProperty("English name")] public string NameEn;
            [JsonProperty("Weight out of 1000 (draw only)")] public int Weight;
            [JsonProperty("HeliChallenge tier (empty for ordinary item)")] public string HeliTier = "";
        }

        private sealed class Settings
        {
            [JsonProperty("Enabled")] public bool Enabled = true;
            [JsonProperty("Allow non-paying test draws")] public bool AllowTestDraws = false;
            [JsonProperty("Shanghai reset hour")] public int ResetHour = 5;
            [JsonProperty("Minutes until sign-in")] public int SignInMinutes = 5;
            [JsonProperty("Minutes before inactivity pauses time")] public int IdleMinutes = 10;
            [JsonProperty("Ticket lifetime in daily reset cycles")] public int TicketDays = 7;
            [JsonProperty("Maximum unused tickets")] public int MaxTickets = 21;
            [JsonProperty("Thirty-minute item")] public Reward Thirty = new Reward { Shortname = "scrap", Amount = 500, NameZh = "废料", NameEn = "scrap" };
            [JsonProperty("Sixty-minute item")] public Reward Sixty = new Reward { Shortname = "charcoal", Amount = 10000, NameZh = "木炭", NameEn = "charcoal" };
            [JsonProperty("Ninety-minute item")] public Reward Ninety = new Reward { Shortname = "supply.signal", Amount = 1, NameZh = "简单武直烟", NameEn = "easy heli signal", HeliTier = "easy" };
            [JsonProperty("Draw pool")] public List<Reward> DrawPool;
        }

        private sealed class PlayerRecord
        {
            public string Day = "";
            public double Seconds;
            public bool Signed;
            public bool LoginCounted;
            public int LifetimeLoginDays;
            public int Milestones;
            public string ReminderDay = "";
        }

        private sealed class Ticket
        {
            public long Id;
            public ulong PlayerId;
            public string Source;
            public DateTime EarnedUtc;
            public DateTime ExpiresUtc;
            public long DrawClaimId;
        }

        private sealed class Claim
        {
            public long Id;
            public ulong PlayerId;
            public string Source;
            public string Shortname;
            public int Amount;
            public string NameZh;
            public string NameEn;
            public string HeliTier;
            // pending -> delivering -> paid. Delivering is never retried automatically.
            public string State;
            public DateTime CreatedUtc;
        }

        private sealed class TestDrawRecord
        {
            public long Id;
            public ulong PlayerId;
            public string Shortname;
            public int Amount;
            public string NameZh;
            public string NameEn;
            public DateTime DrawnUtc;
        }

        private sealed class SavedData
        {
            public long NextTicketId = 1;
            public long NextClaimId = 1;
            public long NextTestDrawId = 1;
            public Dictionary<ulong, PlayerRecord> Players = new Dictionary<ulong, PlayerRecord>();
            public List<Ticket> Tickets = new List<Ticket>();
            public List<Claim> Claims = new List<Claim>();
            public Dictionary<ulong, int> TestTickets = new Dictionary<ulong, int>();
            public List<TestDrawRecord> TestDraws = new List<TestDrawRecord>();
        }

        private Settings settings;
        private SavedData data;
        private bool ready;
        private readonly Dictionary<ulong, DateTime> lastActivity = new Dictionary<ulong, DateTime>();
        private readonly Dictionary<ulong, DateTime> lastSample = new Dictionary<ulong, DateTime>();
        private readonly HashSet<ulong> openPanels = new HashSet<ulong>();
        private readonly HashSet<ulong> pendingViews = new HashSet<ulong>();
        private readonly HashSet<ulong> testViews = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> notices = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, string> results = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, DateTime> lastDrawRequest = new Dictionary<ulong, DateTime>();
        private int ticks;

        private static List<Reward> DefaultPool() => new List<Reward>
        {
            new Reward { Shortname = "cloth", Amount = 500, Weight = 350, NameZh = "布", NameEn = "cloth" },
            new Reward { Shortname = "lowgradefuel", Amount = 300, Weight = 250, NameZh = "低级燃料", NameEn = "low grade fuel" },
            new Reward { Shortname = "metal.fragments", Amount = 1500, Weight = 200, NameZh = "金属碎片", NameEn = "metal fragments" },
            new Reward { Shortname = "scrap", Amount = 1000, Weight = 120, NameZh = "废料", NameEn = "scrap" },
            new Reward { Shortname = "syringe.medical", Amount = 10, Weight = 70, NameZh = "医疗针", NameEn = "medical syringes" },
            new Reward { Shortname = "", Amount = 150, Weight = 10, NameZh = "猫币", NameEn = "cat coins" }
        };

        protected override void LoadDefaultConfig()
        {
            settings = new Settings { DrawPool = DefaultPool() };
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>() ?? new Settings();
                if (settings.ResetHour < 0 || settings.ResetHour > 23 || settings.SignInMinutes < 1 ||
                    settings.SignInMinutes > 30 || settings.IdleMinutes < 1 || settings.IdleMinutes > 60 ||
                    settings.TicketDays < 1 || settings.TicketDays > 30 || settings.MaxTickets < 1 ||
                    settings.MaxTickets > 100 || settings.MaxTickets < settings.TicketDays * 3 ||
                    settings.DrawPool == null || settings.DrawPool.Count == 0 || settings.DrawPool.Count > 8)
                    throw new Exception("Invalid time, capacity or draw pool.");
                ValidateReward(settings.Thirty);
                ValidateReward(settings.Sixty);
                ValidateReward(settings.Ninety);
                int weight = 0;
                foreach (var reward in settings.DrawPool)
                {
                    ValidateReward(reward);
                    if (reward.Weight < 1) throw new Exception("Draw weights must be positive.");
                    weight += reward.Weight;
                }
                if (weight != 1000) throw new Exception("Draw weights must total 1000.");
            }
            catch (Exception ex)
            {
                PrintError("Invalid DailyRewards config; disabled: " + ex.Message);
                settings = new Settings { Enabled = false, DrawPool = DefaultPool() };
            }
        }

        private static void ValidateReward(Reward reward)
        {
            if (reward == null || reward.Amount < 1 || reward.Amount > 100000 ||
                reward.Shortname == null || string.IsNullOrWhiteSpace(reward.NameZh) ||
                string.IsNullOrWhiteSpace(reward.NameEn) || reward.HeliTier == null ||
                (reward.Shortname == "supply.signal" && reward.HeliTier != "easy") ||
                (reward.HeliTier.Length > 0 && (reward.Shortname != "supply.signal" || reward.Amount != 1 ||
                    reward.HeliTier != "easy")))
                throw new Exception("Every reward needs an item (or empty currency name), amount and bilingual names.");
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void Init()
        {
            RegisterMessages();
            try { data = Interface.Oxide.DataFileSystem.ReadObject<SavedData>(Name) ?? new SavedData(); }
            catch (Exception ex) { PrintError("Daily data unreadable; disabled to protect rewards: " + ex); return; }
            if (data.Players == null || data.Tickets == null || data.Claims == null)
            { PrintError("Daily data is incomplete; disabled to protect rewards."); data = null; return; }
            if (data.TestTickets == null) data.TestTickets = new Dictionary<ulong, int>();
            if (data.TestDraws == null) data.TestDraws = new List<TestDrawRecord>();
            if (data.NextTicketId < 1 || data.NextClaimId < 1)
            { PrintError("Daily reward IDs are invalid; disabled to protect rewards."); data = null; }
            if (data != null && data.NextTestDrawId < 1)
            { PrintError("Test draw IDs are invalid; disabled to protect the test ledger."); data = null; }
        }

        private void OnServerInitialized()
        {
            if (data == null || !settings.Enabled) return;
            foreach (var reward in AllRewards())
                if (reward.Shortname.Length > 0 && ItemManager.FindItemDefinition(reward.Shortname) == null)
                { PrintError("Unknown reward item " + reward.Shortname + "; DailyRewards disabled."); return; }
            ready = true;
            foreach (var player in BasePlayer.activePlayerList) TrackPlayer(player);
            timer.Every(10f, Tick);
            int interrupted = 0;
            foreach (var claim in data.Claims) if (claim.State == "delivering") interrupted++;
            if (interrupted > 0) PrintWarning(interrupted + " daily claim(s) require dailyrewards.claims and dailyrewards.resolve.");
        }

        private IEnumerable<Reward> AllRewards()
        {
            yield return settings.Thirty;
            yield return settings.Sixty;
            yield return settings.Ninety;
            foreach (var reward in settings.DrawPool) yield return reward;
        }

        private void Unload()
        {
            foreach (var player in BasePlayer.activePlayerList) if (player != null) CuiHelper.DestroyUi(player, Panel);
            SaveData();
        }

        private void OnServerSave() => SaveData();

        private void OnPlayerConnected(BasePlayer player)
        {
            TrackPlayer(player);
            timer.Once(3f, () => NotifyIfDue(player));
        }

        private void NotifyIfDue(BasePlayer player)
        {
            if (!ready || player == null || !player.IsConnected || player.IsNpc) return;
            var now = DateTime.UtcNow;
            var record = Record(player.userID, now);
            if (record.ReminderDay == record.Day) return;
            bool due = !record.Signed && record.Seconds >= settings.SignInMinutes * 60;
            if (!due)
                foreach (var claim in data.Claims)
                    if (claim.PlayerId == player.userID && claim.State == "pending") { due = true; break; }
            if (!due)
            {
                var ticket = OldestTicket(player.userID, now);
                due = ticket != null && (ticket.ExpiresUtc - now).TotalHours <= 24;
            }
            if (!due) return;
            record.ReminderDay = record.Day;
            if (SaveData()) SendReply(player, Msg("Reminder", player));
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            Sample(player, DateTime.UtcNow, true);
            if (ready) SaveData();
            lastActivity.Remove(player.userID);
            lastSample.Remove(player.userID);
            openPanels.Remove(player.userID);
            pendingViews.Remove(player.userID);
            testViews.Remove(player.userID);
            notices.Remove(player.userID);
            results.Remove(player.userID);
            lastDrawRequest.Remove(player.userID);
            CuiHelper.DestroyUi(player, Panel);
        }

        private void TrackPlayer(BasePlayer player)
        {
            if (!ready || player == null || player.IsNpc || !player.IsConnected) return;
            var now = DateTime.UtcNow;
            lastActivity[player.userID] = now;
            lastSample[player.userID] = now;
        }

        private void OnPlayerInput(BasePlayer player, InputState input)
        {
            if (!ready || player == null || player.IsNpc || input == null) return;
            if (input.IsDown(BUTTON.FORWARD) || input.IsDown(BUTTON.BACKWARD) ||
                input.IsDown(BUTTON.LEFT) || input.IsDown(BUTTON.RIGHT) ||
                input.IsDown(BUTTON.FIRE_PRIMARY) || input.IsDown(BUTTON.USE))
                lastActivity[player.userID] = DateTime.UtcNow;
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        { if (player != null && !player.IsNpc) lastActivity[player.userID] = DateTime.UtcNow; }

        private void Tick()
        {
            if (!ready) return;
            var now = DateTime.UtcNow;
            foreach (var player in BasePlayer.activePlayerList) Sample(player, now);
            ticks++;
            if (ticks % 6 == 0) SaveData();
            if (ticks % 3 == 0)
                foreach (var player in BasePlayer.activePlayerList)
                    if (player != null && openPanels.Contains(player.userID)) ShowPanel(player);
        }

        private void Sample(BasePlayer player, DateTime now, bool disconnecting = false)
        {
            if (!ready || player == null || player.IsNpc || (!player.IsConnected && !disconnecting)) return;
            var record = Record(player.userID, now);
            if (!lastSample.TryGetValue(player.userID, out var previous)) { TrackPlayer(player); return; }
            lastSample[player.userID] = now;
            double elapsed = Math.Min(15d, Math.Max(0d, (now - previous).TotalSeconds));
            if (DayKey(previous) != DayKey(now)) return;
            if (player.IsSleeping() || player.IsDead() || player.IsFlying) return;
            if (!lastActivity.TryGetValue(player.userID, out var active) ||
                (now - active).TotalMinutes >= settings.IdleMinutes) return;
            record.Seconds += elapsed;
            bool changed = false;
            if (!record.LoginCounted && record.Seconds >= settings.SignInMinutes * 60)
            { record.LoginCounted = true; record.LifetimeLoginDays++; changed = true; }
            int[] thresholds = { 30, 60, 90 };
            Reward[] rewards = { settings.Thirty, settings.Sixty, settings.Ninety };
            for (int i = 0; i < thresholds.Length; i++)
            {
                int bit = 1 << i;
                if ((record.Milestones & bit) != 0 || record.Seconds < thresholds[i] * 60) continue;
                record.Milestones |= bit;
                CreateClaim(player.userID, "playtime-" + thresholds[i] + "-" + record.Day, rewards[i], now);
                if (i > 0) AddTicket(player.userID, "playtime-" + thresholds[i] + "-" + record.Day, now);
                changed = true;
            }
            if (changed) SaveData();
        }

        private string DayKey(DateTime utc) => utc.AddHours(ShanghaiOffsetHours - settings.ResetHour).ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        private DateTime NextResetUtc(DateTime utc)
        {
            var local = utc.AddHours(ShanghaiOffsetHours);
            var next = local.Date.AddHours(settings.ResetHour);
            if (local >= next) next = next.AddDays(1);
            return next.AddHours(-ShanghaiOffsetHours);
        }

        private PlayerRecord Record(ulong id, DateTime now)
        {
            if (!data.Players.TryGetValue(id, out var record))
            { record = new PlayerRecord(); data.Players[id] = record; }
            string day = DayKey(now);
            if (record.Day != day)
            {
                record.Day = day;
                record.Seconds = 0;
                record.Signed = false;
                record.LoginCounted = false;
                record.Milestones = 0;
            }
            return record;
        }

        private void AddTicket(ulong id, string source, DateTime now)
        {
            if (AvailableTickets(id, now) >= settings.MaxTickets) return;
            data.Tickets.Add(new Ticket { Id = data.NextTicketId++, PlayerId = id,
                Source = source, EarnedUtc = now,
                ExpiresUtc = NextResetUtc(now).AddDays(settings.TicketDays - 1) });
        }

        private int AvailableTickets(ulong id, DateTime now)
        {
            int count = 0;
            foreach (var ticket in data.Tickets)
                if (ticket.PlayerId == id && ticket.DrawClaimId == 0 && ticket.ExpiresUtc > now) count++;
            return count;
        }

        private Ticket OldestTicket(ulong id, DateTime now)
        {
            Ticket oldest = null;
            foreach (var ticket in data.Tickets)
                if (ticket.PlayerId == id && ticket.DrawClaimId == 0 && ticket.ExpiresUtc > now &&
                    (oldest == null || ticket.ExpiresUtc < oldest.ExpiresUtc)) oldest = ticket;
            return oldest;
        }

        private Claim CreateClaim(ulong id, string source, Reward reward, DateTime now)
        {
            var claim = new Claim { Id = data.NextClaimId++, PlayerId = id, Source = source,
                Shortname = reward.Shortname, Amount = reward.Amount, NameZh = reward.NameZh,
                NameEn = reward.NameEn, HeliTier = reward.HeliTier,
                State = "pending", CreatedUtc = now };
            data.Claims.Add(claim);
            return claim;
        }

        private Reward DrawReward()
        {
            int roll = UnityEngine.Random.Range(0, 1000);
            foreach (var reward in settings.DrawPool)
            { roll -= reward.Weight; if (roll < 0) return reward; }
            return settings.DrawPool[settings.DrawPool.Count - 1];
        }

        private bool SaveData()
        {
            if (data == null) return false;
            try { Interface.Oxide.DataFileSystem.WriteObject(Name, data); return true; }
            catch (Exception ex)
            {
                ready = false;
                PrintError("Unable to save DailyRewards data; disabled until repaired: " + ex);
                return false;
            }
        }

        [ChatCommand("daily")]
        private void DailyCommand(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsNpc) return;
            if (!ready) { SendReply(player, Msg("Unavailable", player)); return; }
            if (args != null && args.Length > 0) { SendReply(player, Msg("OpenOnly", player)); return; }
            Sample(player, DateTime.UtcNow);
            openPanels.Add(player.userID);
            pendingViews.Remove(player.userID);
            testViews.Remove(player.userID);
            ShowPanel(player);
        }

        [ConsoleCommand("dailyrewards.action")]
        private void Action(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null || player.IsNpc || !player.IsConnected || !openPanels.Contains(player.userID)) return;
            if (arg.Args == null || arg.Args.Length != 1) return;
            string action = arg.Args[0].ToString();
            if (action == "close")
            { openPanels.Remove(player.userID); pendingViews.Remove(player.userID); testViews.Remove(player.userID); CuiHelper.DestroyUi(player, Panel); return; }
            if (results.ContainsKey(player.userID) && action != "ack" && action != "refresh") return;
            if (!ready) { notices[player.userID] = Msg("Unavailable", player); ShowPanel(player); return; }
            var now = DateTime.UtcNow;
            Sample(player, now);
            if (action != "refresh") notices.Remove(player.userID);
            if (action == "claims") { pendingViews.Add(player.userID); testViews.Remove(player.userID); }
            else if (action == "test" && settings.AllowTestDraws && TestTicketCount(player.userID) > 0)
            { testViews.Add(player.userID); pendingViews.Remove(player.userID); }
            else if (action == "main") { pendingViews.Remove(player.userID); testViews.Remove(player.userID); }
            else if (action == "ack") results.Remove(player.userID);
            else if (action == "sign") SignIn(player, now);
            else if (action == "draw") Draw(player, now);
            else if (action == "testdraw" && testViews.Contains(player.userID)) TestDraw(player, now);
            else if (action == "collect") Collect(player);
            else if (action != "refresh") return;
            ShowPanel(player);
        }

        private void SignIn(BasePlayer player, DateTime now)
        {
            var record = Record(player.userID, now);
            if (record.Signed) { notices[player.userID] = Msg("AlreadySigned", player); return; }
            if (record.Seconds < settings.SignInMinutes * 60)
            { notices[player.userID] = Msg("NotYet", player); return; }
            record.Signed = true;
            AddTicket(player.userID, "sign-" + record.Day, now);
            if (SaveData()) notices[player.userID] = Msg("Signed", player);
        }

        private void Draw(BasePlayer player, DateTime now)
        {
            if (lastDrawRequest.TryGetValue(player.userID, out var last) && (now - last).TotalSeconds < 2)
            { notices[player.userID] = Msg("DrawBusy", player); return; }
            lastDrawRequest[player.userID] = now;
            var ticket = OldestTicket(player.userID, now);
            if (ticket == null) { notices[player.userID] = Msg("NoTickets", player); return; }
            var prize = DrawReward();
            var claim = CreateClaim(player.userID, "draw-" + ticket.Id, prize, now);
            ticket.DrawClaimId = claim.Id;
            if (!SaveData()) { notices[player.userID] = Msg("Unavailable", player); return; }
            results[player.userID] = string.Format(Msg("DrawResult", player), claim.Amount, RewardName(claim, player));
            TryDeliver(player, claim);
        }

        private int TestTicketCount(ulong id) => data.TestTickets.TryGetValue(id, out var count) ? count : 0;

        private void TestDraw(BasePlayer player, DateTime now)
        {
            if (!settings.AllowTestDraws) return;
            if (lastDrawRequest.TryGetValue(player.userID, out var last) && (now - last).TotalSeconds < 2)
            { notices[player.userID] = Msg("DrawBusy", player); return; }
            lastDrawRequest[player.userID] = now;
            int available = TestTicketCount(player.userID);
            if (available < 1) { notices[player.userID] = Msg("NoTestTickets", player); return; }
            var prize = DrawReward();
            var draw = new TestDrawRecord { Id = data.NextTestDrawId++, PlayerId = player.userID,
                Shortname = prize.Shortname, Amount = prize.Amount, NameZh = prize.NameZh,
                NameEn = prize.NameEn, DrawnUtc = now };
            data.TestTickets[player.userID] = available - 1;
            data.TestDraws.Add(draw);
            if (!SaveData()) { notices[player.userID] = Msg("Unavailable", player); return; }
            results[player.userID] = string.Format(Msg("TestDrawResult", player), draw.Amount, RewardName(draw, player));
        }

        private void Collect(BasePlayer player)
        {
            int pending = 0;
            foreach (var claim in data.Claims)
            {
                if (claim.PlayerId != player.userID || claim.State != "pending") continue;
                pending++;
                TryDeliver(player, claim);
                if (!ready) break;
            }
            if (pending == 0) notices[player.userID] = Msg("NothingToCollect", player);
            else if (ready) notices[player.userID] = Msg("Collected", player);
        }

        private void TryDeliver(BasePlayer player, Claim claim)
        {
            if (!ready || claim.State != "pending") return;
            if (claim.Shortname.Length == 0)
            {
                if (Economics == null) { notices[player.userID] = Msg("EconomicsMissing", player); return; }
                claim.State = "delivering";
                if (!SaveData()) return;
                object result = null;
                try { result = Economics.Call("Deposit", player.UserIDString, (double)claim.Amount); }
                catch (Exception ex) { PrintError("Economics deposit claim " + claim.Id + ": " + ex); }
                if (Equals(result, true)) claim.State = "paid";
                else if (Equals(result, false)) claim.State = "pending";
                if (!SaveData()) return;
                if (claim.State == "delivering")
                { notices[player.userID] = Msg("NeedsReview", player); PrintWarning("Unknown Economics result for claim " + claim.Id); }
                return;
            }

            var definition = ItemManager.FindItemDefinition(claim.Shortname);
            if (definition == null) { PrintError("Unknown claim item " + claim.Shortname + " for " + claim.Id); return; }
            if (claim.Shortname == "supply.signal" && claim.HeliTier != "easy")
            { PrintError("Signal claim " + claim.Id + " has no valid HeliChallenge tier; kept pending."); return; }
            if (!string.IsNullOrEmpty(claim.HeliTier) && HeliChallenge == null)
            { notices[player.userID] = Msg("HeliMissing", player); return; }
            var main = player.inventory?.containerMain;
            int stackSize = Math.Max(1, definition.stackable);
            int needed = (claim.Amount + stackSize - 1) / stackSize;
            if (main == null || main.capacity - main.itemList.Count < needed)
            { notices[player.userID] = Msg("InventoryFull", player); return; }

            var items = new List<Item>();
            int left = claim.Amount;
            while (left > 0)
            {
                int amount = Math.Min(left, stackSize);
                Item item = null;
                if (!string.IsNullOrEmpty(claim.HeliTier))
                {
                    try { item = HeliChallenge.Call("CreateSignal", claim.HeliTier) as Item; }
                    catch (Exception ex) { PrintError("Heli signal claim " + claim.Id + ": " + ex); }
                }
                else item = ItemManager.CreateByName(claim.Shortname, amount);
                if (item != null && (item.info == null || item.info.shortname != claim.Shortname ||
                    item.amount != amount || (!string.IsNullOrEmpty(claim.HeliTier) && item.skin == 0)))
                { item.Remove(); item = null; }
                if (item == null)
                {
                    foreach (var created in items) created.Remove();
                    PrintError("Unable to create item for claim " + claim.Id);
                    return;
                }
                items.Add(item);
                left -= amount;
            }
            claim.State = "delivering";
            if (!SaveData()) { foreach (var item in items) item.Remove(); return; }
            int moved = 0;
            foreach (var item in items)
            { if (!item.MoveToContainer(main)) break; moved++; }
            for (int i = moved; i < items.Count; i++) items[i].Remove();
            if (moved == 0) claim.State = "pending";
            else if (moved == items.Count) claim.State = "paid";
            if (!SaveData()) return;
            if (claim.State == "delivering")
            { notices[player.userID] = Msg("NeedsReview", player); PrintWarning("Partial item delivery for claim " + claim.Id); }
        }

        private bool English(BasePlayer player) => lang.GetLanguage(player.UserIDString).StartsWith("en", StringComparison.OrdinalIgnoreCase);
        private string Msg(string key, BasePlayer player) => lang.GetMessage(key, this, player.UserIDString);
        private string RewardName(Claim claim, BasePlayer player) => English(player) ? claim.NameEn : claim.NameZh;
        private string RewardName(Reward reward, BasePlayer player) => English(player) ? reward.NameEn : reward.NameZh;
        private string RewardName(TestDrawRecord draw, BasePlayer player) => English(player) ? draw.NameEn : draw.NameZh;

        private void ShowPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || !openPanels.Contains(player.userID)) return;
            CuiHelper.DestroyUi(player, Panel);
            var ui = new CuiElementContainer();
            var root = ui.Add(new CuiPanel
            {
                Image = { Color = "0.06 0.09 0.12 0.97" },
                RectTransform = { AnchorMin = "0.22 0.12", AnchorMax = "0.78 0.88" },
                CursorEnabled = true
            }, "Overlay", Panel);
            Label(ui, root, Msg("Title", player), 20, "0.04 0.92", "0.53 0.99");
            bool pendingView = pendingViews.Contains(player.userID);
            bool testView = testViews.Contains(player.userID);
            if (settings.AllowTestDraws && (TestTicketCount(player.userID) > 0 || testView))
                Button(ui, root, Msg(testView ? "BackButton" : "TestButton", player),
                    testView ? "dailyrewards.action main" : "dailyrewards.action test",
                    "0.54 0.93", "0.65 0.99", "0.44 0.34 0.16 1");
            Button(ui, root, Msg(pendingView ? "BackButton" : "PendingButton", player),
                pendingView ? "dailyrewards.action main" : "dailyrewards.action claims",
                "0.66 0.93", "0.84 0.99", "0.20 0.41 0.50 1");
            Button(ui, root, "X", "dailyrewards.action close", "0.86 0.93", "0.96 0.99", "0.44 0.19 0.18 1");
            if (!ready)
            { Label(ui, root, Msg("Unavailable", player), 15, "0.05 0.4", "0.95 0.6"); CuiHelper.AddUi(player, ui); return; }
            var now = DateTime.UtcNow;
            var record = Record(player.userID, now);
            var reset = NextResetUtc(now).AddHours(ShanghaiOffsetHours);
            Label(ui, root, string.Format(Msg("Status", player), Math.Min(90, (int)(record.Seconds / 60)),
                record.LifetimeLoginDays, reset.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)), 12,
                "0.04 0.85", "0.96 0.91");
            var oldest = OldestTicket(player.userID, now);
            if (testView) ShowTest(ui, root, player);
            else if (pendingView) ShowPending(ui, root, player);
            else
            {
            string signState = record.Signed ? Msg("SignedState", player) :
                record.Seconds >= settings.SignInMinutes * 60 ? Msg("CanSign", player) :
                string.Format(Msg("SignProgress", player), settings.SignInMinutes);
            Label(ui, root, signState, 13, "0.04 0.77", "0.72 0.84");
            Button(ui, root, Msg("SignButton", player), "dailyrewards.action sign", "0.73 0.77", "0.96 0.84",
                record.Signed || record.Seconds < settings.SignInMinutes * 60 ? "0.27 0.29 0.31 1" : "0.20 0.48 0.34 1");
            int[] minutes = { 30, 60, 90 };
            Reward[] fixedRewards = { settings.Thirty, settings.Sixty, settings.Ninety };
            for (int i = 0; i < 3; i++)
            {
                float top = 0.74f - i * 0.075f;
                string state = (record.Milestones & (1 << i)) == 0 ? Msg("Locked", player) :
                    FixedClaimState(player.userID, record.Day, minutes[i], player);
                string line = minutes[i] + "m  " + fixedRewards[i].Amount + " × " + RewardName(fixedRewards[i], player) +
                    (i > 0 ? "  +1 " + Msg("Ticket", player) : "") + "    " + state;
                Label(ui, root, line, 12, "0.04 " + F(top - 0.068f), "0.96 " + F(top));
            }
            string expiry = oldest == null ? "—" : oldest.ExpiresUtc.AddHours(ShanghaiOffsetHours).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
            Label(ui, root, string.Format(Msg("Tickets", player), AvailableTickets(player.userID, now), expiry), 13,
                "0.04 0.43", "0.96 0.49");
            for (int i = 0; i < settings.DrawPool.Count && i < 8; i++)
            {
                var reward = settings.DrawPool[i];
                string line = reward.Amount + " × " + RewardName(reward, player) + "   " +
                    (reward.Weight / 10f).ToString("0.#", CultureInfo.InvariantCulture) + "%";
                int column = i % 2;
                int row = i / 2;
                float left = column == 0 ? 0.04f : 0.51f;
                float top = 0.42f - row * 0.055f;
                Label(ui, root, line, 11, F(left) + " " + F(top - 0.05f), F(left + 0.44f) + " " + F(top));
            }
            }
            if (testView)
                Button(ui, root, Msg("TestDrawButton", player), "dailyrewards.action testdraw", "0.04 0.10", "0.34 0.18",
                    TestTicketCount(player.userID) < 1 ? "0.27 0.29 0.31 1" : "0.44 0.34 0.16 1");
            else if (!pendingView)
                Button(ui, root, Msg("DrawButton", player), "dailyrewards.action draw", "0.04 0.10", "0.34 0.18",
                    oldest == null ? "0.27 0.29 0.31 1" : "0.47 0.34 0.17 1");
            Button(ui, root, Msg("CollectButton", player), "dailyrewards.action collect", "0.36 0.10", "0.76 0.18", "0.20 0.41 0.50 1");
            Button(ui, root, "↻", "dailyrewards.action refresh", "0.80 0.10", "0.96 0.18", "0.27 0.29 0.31 1");
            int pending = 0, review = 0;
            foreach (var claim in data.Claims)
            {
                if (claim.PlayerId != player.userID) continue;
                if (claim.State == "pending") pending++;
                if (claim.State == "delivering") review++;
            }
            Label(ui, root, string.Format(Msg("Claims", player), pending, review), 11, "0.04 0.03", "0.96 0.09");
            string message = "";
            if (!pendingView && !testView)
            {
                var latest = LatestDrawClaim(player.userID);
                if (latest != null && (now - latest.CreatedUtc).TotalMinutes < 30)
                    message = string.Format(Msg("LatestDraw", player), latest.Amount, RewardName(latest, player));
            }
            if (notices.TryGetValue(player.userID, out var notice)) message += " " + notice;
            if (message.Length > 0) Label(ui, root, message, 12, "0.04 0.19", "0.96 0.24");
            if (results.TryGetValue(player.userID, out var result))
            {
                string modal = ui.Add(new CuiPanel
                {
                    Image = { Color = "0.16 0.22 0.27 0.99" },
                    RectTransform = { AnchorMin = "0.13 0.31", AnchorMax = "0.87 0.64" }
                }, root);
                Label(ui, modal, Msg("ResultTitle", player), 19, "0.06 0.73", "0.94 0.94");
                Label(ui, modal, result, 15, "0.06 0.29", "0.94 0.70");
                Button(ui, modal, Msg("Acknowledge", player), "dailyrewards.action ack",
                    "0.28 0.06", "0.72 0.25", "0.20 0.48 0.34 1");
            }
            CuiHelper.AddUi(player, ui);
        }

        private void ShowPending(CuiElementContainer ui, string root, BasePlayer player)
        {
            Label(ui, root, Msg("PendingTitle", player), 14, "0.04 0.76", "0.96 0.83");
            int shown = 0;
            for (int i = data.Claims.Count - 1; i >= 0 && shown < 8; i--)
            {
                var claim = data.Claims[i];
                if (claim.PlayerId != player.userID || claim.State == "paid") continue;
                float top = 0.74f - shown * 0.07f;
                string state = Msg(claim.State == "pending" ? "Pending" : "Review", player);
                string line = "#" + claim.Id + "   " + claim.Amount + " × " + RewardName(claim, player) + "    " + state;
                Label(ui, root, line, 12, "0.04 " + F(top - 0.06f), "0.96 " + F(top));
                shown++;
            }
            if (shown == 0) Label(ui, root, Msg("NothingToCollect", player), 13, "0.04 0.60", "0.96 0.70");
            if (shown == 8) Label(ui, root, Msg("LatestEight", player), 11, "0.04 0.16", "0.96 0.22");
        }

        private void ShowTest(CuiElementContainer ui, string root, BasePlayer player)
        {
            Label(ui, root, Msg("TestTitle", player), 16, "0.04 0.75", "0.96 0.83");
            Label(ui, root, string.Format(Msg("TestTickets", player), TestTicketCount(player.userID)),
                14, "0.04 0.66", "0.96 0.74");
            Label(ui, root, Msg("TestDisclaimer", player), 13, "0.04 0.57", "0.96 0.65");
            int shown = 0;
            for (int i = data.TestDraws.Count - 1; i >= 0 && shown < 6; i--)
            {
                var draw = data.TestDraws[i];
                if (draw.PlayerId != player.userID) continue;
                float top = 0.55f - shown * 0.065f;
                string line = "#" + draw.Id + "   " + draw.Amount + " × " + RewardName(draw, player);
                Label(ui, root, line, 12, "0.04 " + F(top - 0.06f), "0.96 " + F(top));
                shown++;
            }
        }

        private Claim LatestDrawClaim(ulong id)
        {
            for (int i = data.Claims.Count - 1; i >= 0; i--)
            {
                var claim = data.Claims[i];
                if (claim.PlayerId == id && claim.Source != null && claim.Source.StartsWith("draw-", StringComparison.Ordinal))
                    return claim;
            }
            return null;
        }

        private string FixedClaimState(ulong id, string day, int minute, BasePlayer player)
        {
            string source = "playtime-" + minute + "-" + day;
            foreach (var claim in data.Claims)
                if (claim.PlayerId == id && claim.Source == source)
                    return Msg(claim.State == "paid" ? "Paid" : claim.State == "pending" ? "Pending" : "Review", player);
            return Msg("Review", player);
        }

        private static string F(float number) => number.ToString("0.###", CultureInfo.InvariantCulture);

        private static void Label(CuiElementContainer ui, string parent, string text, int size, string min, string max)
        {
            ui.Add(new CuiLabel { Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleLeft,
                Color = "0.94 0.95 0.96 1" }, RectTransform = { AnchorMin = min, AnchorMax = max } }, parent);
        }

        private static void Button(CuiElementContainer ui, string parent, string text, string command,
            string min, string max, string color)
        {
            ui.Add(new CuiButton { Button = { Command = command, Color = color },
                RectTransform = { AnchorMin = min, AnchorMax = max },
                Text = { Text = text, FontSize = 12, Align = TextAnchor.MiddleCenter } }, parent);
        }

        [ConsoleCommand("dailyrewards.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            arg.ReplyWith("enabled=" + settings.Enabled + " ready=" + ready +
                " players=" + (data?.Players.Count ?? 0) +
                " tickets=" + (data?.Tickets.Count ?? 0) +
                " claims=" + (data?.Claims.Count ?? 0) +
                " test_enabled=" + settings.AllowTestDraws +
                " test_draws=" + (data?.TestDraws.Count ?? 0));
        }

        [ConsoleCommand("dailyrewards.testgrant")]
        private void TestGrantCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            if (!ready || !settings.AllowTestDraws)
            { arg.ReplyWith("Test draws are disabled or DailyRewards is unavailable."); return; }
            if (arg.Args == null || arg.Args.Length != 2 || arg.Args[0].ToString() != "online" ||
                !int.TryParse(arg.Args[1].ToString(), out var count) || count < 1 || count > 20)
            { arg.ReplyWith("Usage: dailyrewards.testgrant online <1-20>"); return; }
            int recipients = 0;
            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || player.IsNpc || !player.IsConnected) continue;
                data.TestTickets[player.userID] = Math.Min(100, TestTicketCount(player.userID) + count);
                recipients++;
            }
            if (recipients == 0) { arg.ReplyWith("No online players; no test tickets added."); return; }
            if (!SaveData()) { arg.ReplyWith("Save failed; test draws are unavailable."); return; }
            foreach (var player in BasePlayer.activePlayerList)
                if (player != null && player.IsConnected && !player.IsNpc && openPanels.Contains(player.userID)) ShowPanel(player);
            arg.ReplyWith("Granted up to " + count + " non-paying test draws to " + recipients + " online players (100 maximum each).");
        }

        [ConsoleCommand("dailyrewards.teststats")]
        private void TestStatsCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null || data == null) return;
            var counts = new Dictionary<string, int>();
            foreach (var draw in data.TestDraws)
            {
                string key = (draw.Shortname.Length == 0 ? "Economics" : draw.Shortname) + " x" + draw.Amount;
                counts[key] = counts.TryGetValue(key, out var previous) ? previous + 1 : 1;
            }
            arg.ReplyWith("Non-paying test draws=" + data.TestDraws.Count);
            foreach (var pair in counts) arg.ReplyWith(pair.Key + "=" + pair.Value);
        }

        [ConsoleCommand("dailyrewards.claims")]
        private void ClaimsCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null || data == null) return;
            int count = 0;
            foreach (var claim in data.Claims)
            {
                if (claim.State != "delivering") continue;
                arg.ReplyWith("id=" + claim.Id + " player=" + claim.PlayerId + " reward=" +
                    (claim.Shortname.Length == 0 ? "Economics" : claim.Shortname) + " amount=" + claim.Amount);
                count++;
            }
            if (count == 0) arg.ReplyWith("No interrupted daily claims.");
        }

        [ConsoleCommand("dailyrewards.resolve")]
        private void ResolveCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null || data == null) return;
            if (arg.Args == null || arg.Args.Length != 2 || !long.TryParse(arg.Args[0].ToString(), out var id) ||
                (arg.Args[1].ToString() != "paid" && arg.Args[1].ToString() != "retry"))
            { arg.ReplyWith("Usage: dailyrewards.resolve <claim-id> paid|retry (verify inventory or Economics first)"); return; }
            foreach (var claim in data.Claims)
            {
                if (claim.Id != id || claim.State != "delivering") continue;
                string old = claim.State;
                claim.State = arg.Args[1].ToString() == "paid" ? "paid" : "pending";
                if (!SaveData()) { claim.State = old; arg.ReplyWith("Save failed; no delivery attempted."); return; }
                arg.ReplyWith("Claim " + id + " set to " + claim.State + ".");
                return;
            }
            arg.ReplyWith("No interrupted claim with that ID.");
        }

        private void RegisterMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["Title"] = "Daily rewards & free draw", ["Status"] = "Today: {0}/90 min     Login days: {1}     Reset: {2} CST",
                ["SignedState"] = "Signed in today (+1 draw)", ["CanSign"] = "Sign-in ready (+1 draw)",
                ["SignProgress"] = "Sign-in unlocks after {0} active minutes", ["SignButton"] = "Sign in",
                ["Locked"] = "Locked", ["Paid"] = "Received", ["Pending"] = "Ready to collect",
                ["Review"] = "Staff review", ["Ticket"] = "draw", ["Tickets"] = "Draws: {0}     Earliest expiry: {1} CST",
                ["DrawButton"] = "Draw once", ["CollectButton"] = "Collect available rewards",
                ["TestButton"] = "Test", ["TestTitle"] = "Test draws (same prize pool)",
                ["TestTickets"] = "Test draws left: {0}",
                ["TestDisclaimer"] = "Results only. No items or cat coins are awarded.",
                ["TestDrawButton"] = "Test draw", ["NoTestTickets"] = "No test draws left.",
                ["TestDrawResult"] = "TEST result: {0} × {1}. No reward is issued.",
                ["PendingButton"] = "Pending", ["BackButton"] = "Back", ["PendingTitle"] = "Rewards waiting for delivery",
                ["LatestEight"] = "Showing the latest eight; Collect processes all pending rewards.",
                ["Claims"] = "Pending rewards: {0}     Needs staff review: {1}",
                ["Unavailable"] = "Daily rewards are temporarily unavailable. No reward was issued.",
                ["OpenOnly"] = "Type /daily to open the panel; use its buttons for rewards.",
                ["AlreadySigned"] = "Already signed in today.", ["NotYet"] = "More active playtime is needed.",
                ["Signed"] = "Signed in. Your draw was added.", ["NoTickets"] = "No free draws available.",
                ["DrawResult"] = "Draw result: {0} × {1}. Check pending rewards below if delivery is delayed.",
                ["LatestDraw"] = "Latest draw: {0} × {1}.", ["DrawBusy"] = "Draw is processing; check the result before drawing again.",
                ["ResultTitle"] = "Draw result", ["Acknowledge"] = "OK",
                ["NothingToCollect"] = "No pending rewards.", ["Collected"] = "Available rewards processed; see pending count.",
                ["EconomicsMissing"] = "Cat coin delivery is waiting for Economics.",
                ["HeliMissing"] = "Easy heli signal delivery is waiting for HeliChallenge.",
                ["InventoryFull"] = "Main inventory is full. Reward remains pending.",
                ["NeedsReview"] = "Delivery was interrupted. Staff must check this reward.",
                ["Reminder"] = "Daily rewards are ready or a draw is expiring. Type /daily to open your panel."
            };
            var zh = new Dictionary<string, string>
            {
                ["Title"] = "每日奖励与免费抽奖", ["Status"] = "今日有效在线：{0}/90 分钟    累计登录：{1} 天    刷新：{2} 北京时间",
                ["SignedState"] = "今日已签到（+1 抽）", ["CanSign"] = "可以签到（+1 抽）",
                ["SignProgress"] = "有效在线满 {0} 分钟后可签到", ["SignButton"] = "签到",
                ["Locked"] = "未解锁", ["Paid"] = "已领取", ["Pending"] = "待领取",
                ["Review"] = "待管理员核对", ["Ticket"] = "抽", ["Tickets"] = "抽奖次数：{0}    最近到期：{1} 北京时间",
                ["DrawButton"] = "抽一次", ["CollectButton"] = "领取可领的奖励",
                ["TestButton"] = "测试", ["TestTitle"] = "测试抽奖（与正式抽奖同奖池）",
                ["TestTickets"] = "剩余测试次数：{0}",
                ["TestDisclaimer"] = "仅记录结果，不发放物品或猫币。",
                ["TestDrawButton"] = "测试抽一次", ["NoTestTickets"] = "测试次数已用完。",
                ["TestDrawResult"] = "测试结果：{0} × {1}。不会发放奖励。",
                ["PendingButton"] = "待领", ["BackButton"] = "返回", ["PendingTitle"] = "待发放的奖励",
                ["LatestEight"] = "仅显示最近八笔；领取按钮会处理全部待领奖励。",
                ["Claims"] = "待领取：{0}    待管理员核对：{1}",
                ["Unavailable"] = "每日奖励暂不可用，没有发出奖励。",
                ["OpenOnly"] = "输入 /daily 打开面板，然后使用面板按钮。",
                ["AlreadySigned"] = "今天已经签到了。", ["NotYet"] = "有效在线时间还不够。",
                ["Signed"] = "签到成功，已增加抽奖次数。", ["NoTickets"] = "目前没有可用的免费抽奖次数。",
                ["DrawResult"] = "抽奖结果：{0} × {1}。如暂未发放，请查看待领奖励。",
                ["LatestDraw"] = "最近一次抽奖：{0} × {1}。", ["DrawBusy"] = "抽奖正在处理，请先查看结果。",
                ["ResultTitle"] = "抽奖结果", ["Acknowledge"] = "知道了",
                ["NothingToCollect"] = "没有待领奖励。", ["Collected"] = "已处理可领奖励，请查看待领数量。",
                ["EconomicsMissing"] = "猫币奖励正在等待 Economics 恢复。",
                ["HeliMissing"] = "简单武直烟正在等待 HeliChallenge 恢复。",
                ["InventoryFull"] = "主物品栏空间不足，奖励保留待领。",
                ["NeedsReview"] = "发奖中断，须由管理员核对。",
                ["Reminder"] = "有可领的每日奖励，或抽奖次数即将到期。输入 /daily 查看面板。"
            };
            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");
        }
    }
}
