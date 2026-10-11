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
    [Info("Daily Rewards", "OWALabuy", "0.3.1")]
    [Description("Daily sign-in, playtime rewards and a free draw in one panel.")]
    public class DailyRewards : RustPlugin
    {
        [PluginReference] private Plugin Economics, HeliChallenge;

        private const string Panel = "DailyRewards.Panel", EventPanel = "DailyRewards.EventPanel";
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
            [JsonProperty("Shanghai reset hour")] public int ResetHour = 5;
            [JsonProperty("Minutes until sign-in")] public int SignInMinutes = 5;
            [JsonProperty("Minutes before inactivity pauses time")] public int IdleMinutes = 10;
            [JsonProperty("Ticket lifetime in daily reset cycles")] public int TicketDays = 7;
            [JsonProperty("Maximum unused tickets")] public int MaxTickets = 21;
            [JsonProperty("Thirty-minute item")] public Reward Thirty = new Reward { Shortname = "scrap", Amount = 500, NameZh = "废料", NameEn = "scrap" };
            [JsonProperty("Sixty-minute item")] public Reward Sixty = new Reward { Shortname = "charcoal", Amount = 10000, NameZh = "木炭", NameEn = "charcoal" };
            [JsonProperty("Ninety-minute item")] public Reward Ninety = new Reward { Shortname = "supply.signal", Amount = 1, NameZh = "简单武直烟", NameEn = "easy heli signal", HeliTier = "easy" };
            [JsonProperty("Draw pool")] public List<Reward> DrawPool;
            [JsonProperty("Eight-day base items")] public List<Reward> CycleBase;
            [JsonProperty("Eight-day sign-in rewards")] public List<SignInDay> CycleDays;
            [JsonProperty("Limited event gifts")] public List<EventGift> EventGifts;
        }

        private sealed class EventGift
        {
            public string Id;
            public bool Enabled = true;
            public string StartUtc = "";
            public string EndUtc = "";
            public bool EndAfterCurrentWipe = true;
            public string TitleZh, TitleEn, BodyZh, BodyEn, ButtonZh, ButtonEn;
            public string Background = "0.30 0.055 0.07 0.98";
            public string Accent = "0.91 0.68 0.25 1";
            public int CatCoins;
            public int DrawTickets;
            public List<Reward> Items;
        }

        private sealed class SignInDay
        {
            [JsonProperty("Cat coins")] public int CatCoins;
            [JsonProperty("Extra items")] public List<Reward> Extra;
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
            public int CycleNumber = 1;
            public int CycleProgress;
            public int LastCycleDay;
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

        private sealed class SavedData
        {
            public long NextTicketId = 1;
            public long NextClaimId = 1;
            public Dictionary<ulong, PlayerRecord> Players = new Dictionary<ulong, PlayerRecord>();
            public List<Ticket> Tickets = new List<Ticket>();
            public List<Claim> Claims = new List<Claim>();
            public Dictionary<string, string> EventWipes = new Dictionary<string, string>();
            public HashSet<string> EventClaims = new HashSet<string>();
        }

        private Settings settings;
        private SavedData data;
        private bool ready;
        private readonly Dictionary<ulong, DateTime> lastActivity = new Dictionary<ulong, DateTime>();
        private readonly Dictionary<ulong, DateTime> lastSample = new Dictionary<ulong, DateTime>();
        private readonly HashSet<ulong> openPanels = new HashSet<ulong>();
        private readonly HashSet<ulong> openEventPanels = new HashSet<ulong>();
        private readonly HashSet<ulong> pendingViews = new HashSet<ulong>();
        private readonly HashSet<ulong> cycleViews = new HashSet<ulong>();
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

        private static Reward ItemReward(string shortname, int amount, string zh, string en) =>
            new Reward { Shortname = shortname, Amount = amount, NameZh = zh, NameEn = en };

        private static List<Reward> DefaultCycleBase() => new List<Reward>
        {
            ItemReward("wood", 5000, "木头", "wood"),
            ItemReward("stones", 5000, "石头", "stones"),
            ItemReward("metal.fragments", 3000, "金属碎片", "metal fragments")
        };

        private static List<SignInDay> DefaultCycleDays() => new List<SignInDay>
        {
            new SignInDay { CatCoins = 20, Extra = new List<Reward> { ItemReward("scrap", 300, "废料", "scrap"), ItemReward("cloth", 500, "布", "cloth") } },
            new SignInDay { CatCoins = 25, Extra = new List<Reward> { ItemReward("lowgradefuel", 300, "低级燃料", "low grade fuel"), ItemReward("syringe.medical", 5, "医疗针", "medical syringes"), ItemReward("metal.refined", 50, "高品质金属", "high quality metal") } },
            new SignInDay { CatCoins = 30, Extra = new List<Reward> { ItemReward("explosive.satchel", 15, "炸药包", "satchel charges"), ItemReward("sulfur", 1000, "硫磺", "sulfur") } },
            new SignInDay { CatCoins = 35, Extra = new List<Reward> { ItemReward("rocket.launcher", 1, "火箭发射器", "rocket launcher"), ItemReward("ammo.rocket.basic", 4, "普通火箭弹", "rockets"), ItemReward("scrap", 400, "废料", "scrap") } },
            new SignInDay { CatCoins = 40, Extra = new List<Reward> { ItemReward("charcoal", 5000, "木炭", "charcoal"), ItemReward("ammo.rifle", 240, "5.56 弹药", "5.56 ammo"), ItemReward("syringe.medical", 10, "医疗针", "medical syringes"), ItemReward("metal.refined", 100, "高品质金属", "high quality metal") } },
            new SignInDay { CatCoins = 45, Extra = new List<Reward> { ItemReward("ammo.rocket.hv", 10, "高速火箭弹", "high velocity rockets"), ItemReward("ammo.rocket.basic", 4, "普通火箭弹", "rockets"), ItemReward("lowgradefuel", 300, "低级燃料", "low grade fuel") } },
            new SignInDay { CatCoins = 50, Extra = new List<Reward> { ItemReward("ammo.rifle.explosive", 128, "爆炸 5.56 弹", "explosive 5.56 ammo"), ItemReward("sulfur", 1500, "硫磺", "sulfur"), ItemReward("scrap", 500, "废料", "scrap") } },
            new SignInDay { CatCoins = 75, Extra = new List<Reward> { ItemReward("explosive.timed", 4, "C4", "C4"), ItemReward("ammo.rocket.basic", 4, "普通火箭弹", "rockets"), ItemReward("metal.refined", 150, "高品质金属", "high quality metal") } }
        };

        private static List<EventGift> DefaultEventGifts() => new List<EventGift>
        {
            new EventGift
            {
                Id = "legacy-cleanup-2026-10",
                TitleZh = "胃来可期 · 历史遗留问题清理补偿",
                TitleEn = "Gut News · Legacy Cleanup Payout",
                BodyZh = "【猫猫岛系统公告】\n检测到一项长期占用服主后台资源的亲缘服务，近日因胃部及食道节点故障，进入自动下线流程。\n经核查，该服务早已停止履行维护义务。服主无需参与抢修，也不必继续为它预留资源。\n有人胃来可期，有人未来可期。为庆祝这项历史遗留问题即将清理，现向全体猫猫发放纪念礼包！\n祝大家身体健康，吃嘛嘛香，自己的服务端稳定运行。",
                BodyEn = "[ CAT ISLAND SYSTEM NOTICE ]\nA legacy family service has spent years eating up the owner's backend resources. Failures in its stomach and esophagus modules have now put it on an automatic shutdown schedule.\nMaintenance audit: this service stopped supporting its dependents long ago. The owner owes it no emergency patch, spare bandwidth, or further uptime.\nSome futures look bright. Some guts don't. To mark this long overdue cleanup, every cat gets a commemorative payout.\nStay healthy, eat well, and may your own servers stay online.",
                ButtonZh = "领取清理补偿", ButtonEn = "Claim Cleanup Payout",
                CatCoins = 200, DrawTickets = 1,
                Items = DefaultCycleBase()
            }
        };

        protected override void LoadDefaultConfig()
        {
            settings = new Settings { DrawPool = DefaultPool(), CycleBase = DefaultCycleBase(), CycleDays = DefaultCycleDays(), EventGifts = DefaultEventGifts() };
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>() ?? new Settings();
                bool migrated = false;
                if (settings.CycleBase == null) { settings.CycleBase = DefaultCycleBase(); migrated = true; }
                if (settings.CycleDays == null) { settings.CycleDays = DefaultCycleDays(); migrated = true; }
                if (settings.EventGifts == null) { settings.EventGifts = DefaultEventGifts(); migrated = true; }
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
                if (settings.CycleBase.Count != 3 || settings.CycleDays.Count != 8)
                    throw new Exception("Eight-day rewards need three base items and eight days.");
                foreach (var reward in settings.CycleBase) ValidateCycleItem(reward);
                foreach (var day in settings.CycleDays)
                {
                    if (day == null || day.CatCoins < 1 || day.CatCoins > 1000 ||
                        day.Extra == null || day.Extra.Count < 1 || day.Extra.Count > 6)
                        throw new Exception("Invalid eight-day reward entry.");
                    foreach (var reward in day.Extra) ValidateCycleItem(reward);
                }
                if (settings.EventGifts.Count > 12) throw new Exception("Too many event gifts.");
                var eventIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var gift in settings.EventGifts)
                {
                    if (gift == null || string.IsNullOrEmpty(gift.Id) || gift.Id.Length > 48 ||
                        gift.Id.IndexOf('|') >= 0 || gift.Id.IndexOfAny(new[] { '\n', '\r', ' ' }) >= 0 ||
                        !eventIds.Add(gift.Id) || gift.CatCoins < 0 || gift.CatCoins > 1000 ||
                        gift.DrawTickets < 0 || gift.DrawTickets > 3 || gift.Items == null ||
                        gift.Items.Count > 8 || string.IsNullOrWhiteSpace(gift.TitleZh) ||
                        string.IsNullOrWhiteSpace(gift.TitleEn) || string.IsNullOrWhiteSpace(gift.BodyZh) ||
                        string.IsNullOrWhiteSpace(gift.BodyEn) || string.IsNullOrWhiteSpace(gift.ButtonZh) ||
                        string.IsNullOrWhiteSpace(gift.ButtonEn) || !ValidUiColor(gift.Background) ||
                        !ValidUiColor(gift.Accent)) throw new Exception("Invalid event gift.");
                    DateTime parsed;
                    if ((!string.IsNullOrEmpty(gift.StartUtc) && !DateTime.TryParse(gift.StartUtc, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed)) ||
                        (!string.IsNullOrEmpty(gift.EndUtc) && !DateTime.TryParse(gift.EndUtc, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed)))
                        throw new Exception("Invalid event gift time.");
                    if (EventTime(gift.StartUtc, DateTime.MinValue) >= EventTime(gift.EndUtc, DateTime.MaxValue))
                        throw new Exception("Event gift end must follow start.");
                    foreach (var reward in gift.Items) ValidateCycleItem(reward);
                }
                if (migrated) SaveConfig();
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

        private static void ValidateCycleItem(Reward reward)
        {
            ValidateReward(reward);
            if (reward.Shortname.Length == 0 || reward.HeliTier.Length > 0)
                throw new Exception("Eight-day items must be ordinary inventory items.");
        }

        private static bool ValidUiColor(string value)
        {
            if (value == null) return false;
            var parts = value.Split(' ');
            if (parts.Length != 4) return false;
            foreach (var part in parts)
            {
                float number;
                if (!float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out number) ||
                    float.IsNaN(number) || number < 0 || number > 1) return false;
            }
            return true;
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void Init()
        {
            RegisterMessages();
            try { data = Interface.Oxide.DataFileSystem.ReadObject<SavedData>(Name) ?? new SavedData(); }
            catch (Exception ex) { PrintError("Daily data unreadable; disabled to protect rewards: " + ex); return; }
            if (data.Players == null || data.Tickets == null || data.Claims == null)
            { PrintError("Daily data is incomplete; disabled to protect rewards."); data = null; return; }
            if (data.EventWipes == null) data.EventWipes = new Dictionary<string, string>();
            if (data.EventClaims == null) data.EventClaims = new HashSet<string>();
            if (data.NextTicketId < 1 || data.NextClaimId < 1)
            { PrintError("Daily reward IDs are invalid; disabled to protect rewards."); data = null; }
            if (data != null)
                foreach (var record in data.Players.Values)
                    if (record == null || record.CycleNumber < 1 || record.CycleProgress < 0 ||
                        record.CycleProgress > 7 || record.LastCycleDay < 0 || record.LastCycleDay > 8)
                    { PrintError("Eight-day progress is invalid; disabled to protect rewards."); data = null; break; }
        }

        private void OnServerInitialized()
        {
            if (data == null || !settings.Enabled) return;
            foreach (var reward in AllRewards())
                if (reward.Shortname.Length > 0 && ItemManager.FindItemDefinition(reward.Shortname) == null)
                { PrintError("Unknown reward item " + reward.Shortname + "; DailyRewards disabled."); return; }
            string wipe = SaveRestore.WipeId;
            if (string.IsNullOrEmpty(wipe)) { PrintError("Wipe identity unavailable; DailyRewards disabled."); return; }
            bool bound = false;
            foreach (var gift in settings.EventGifts)
                if (gift.Enabled && gift.EndAfterCurrentWipe &&
                    DateTime.UtcNow >= EventTime(gift.StartUtc, DateTime.MinValue) &&
                    DateTime.UtcNow < EventTime(gift.EndUtc, DateTime.MaxValue) &&
                    !data.EventWipes.ContainsKey(gift.Id))
                { data.EventWipes[gift.Id] = wipe; bound = true; }
            if (bound && !SaveData()) return;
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
            foreach (var reward in settings.CycleBase) yield return reward;
            foreach (var day in settings.CycleDays)
                foreach (var reward in day.Extra) yield return reward;
            foreach (var gift in settings.EventGifts)
                foreach (var reward in gift.Items) yield return reward;
        }

        private void Unload()
        {
            foreach (var player in BasePlayer.activePlayerList) if (player != null)
            { CuiHelper.DestroyUi(player, Panel); CuiHelper.DestroyUi(player, EventPanel); }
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
            openEventPanels.Remove(player.userID);
            pendingViews.Remove(player.userID);
            cycleViews.Remove(player.userID);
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

        private bool IsServerMenuAvailable() => ready && settings != null && settings.Enabled;

        private static DateTime EventTime(string value, DateTime fallback) => string.IsNullOrEmpty(value) ? fallback :
            DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        private EventGift ActiveEvent(DateTime now)
        {
            if (!ready || settings == null || data == null) return null;
            foreach (var gift in settings.EventGifts)
            {
                if (!gift.Enabled || now < EventTime(gift.StartUtc, DateTime.MinValue) ||
                    now >= EventTime(gift.EndUtc, DateTime.MaxValue)) continue;
                string bound;
                if (gift.EndAfterCurrentWipe && (!data.EventWipes.TryGetValue(gift.Id, out bound) ||
                    bound != SaveRestore.WipeId)) continue;
                return gift;
            }
            return null;
        }

        private bool IsEventGiftAvailable() => ActiveEvent(DateTime.UtcNow) != null;

        private void OpenEventGift(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc || player.IsDead() || player.IsSleeping() ||
                ActiveEvent(DateTime.UtcNow) == null) return;
            openPanels.Remove(player.userID);
            CuiHelper.DestroyUi(player, Panel);
            openEventPanels.Add(player.userID);
            ShowEventPanel(player);
        }

        private static string EventKey(EventGift gift, ulong playerId) =>
            gift.Id + "|" + SaveRestore.WipeId + "|" + playerId.ToString(CultureInfo.InvariantCulture);

        [ConsoleCommand("dailyrewards.event")]
        private void EventAction(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null || !player.IsConnected || player.IsNpc || player.IsDead() || player.IsSleeping() ||
                !openEventPanels.Contains(player.userID) ||
                arg.Args == null || arg.Args.Length != 1) return;
            string action = arg.Args[0].ToString();
            if (action == "close")
            { openEventPanels.Remove(player.userID); CuiHelper.DestroyUi(player, EventPanel); return; }
            if (action != "refresh") notices.Remove(player.userID);
            if (action == "claim") ClaimEvent(player);
            else if (action == "collect") Collect(player);
            else if (action != "refresh") return;
            ShowEventPanel(player);
        }

        private void ClaimEvent(BasePlayer player)
        {
            var gift = ActiveEvent(DateTime.UtcNow);
            if (gift == null) { notices[player.userID] = English(player) ? "This notice has expired." : "活动已结束。"; return; }
            string key = EventKey(gift, player.userID);
            if (data.EventClaims.Contains(key)) { notices[player.userID] = English(player) ? "Cleanup payout already claimed this wipe." : "本档已领取。"; return; }
            if (gift.DrawTickets > 0 && AvailableTickets(player.userID, DateTime.UtcNow) + gift.DrawTickets > settings.MaxTickets)
            { notices[player.userID] = English(player) ? "Draw queue full. Use a ticket, then try again." : "抽奖机会已达上限，请先使用一些再领取。"; return; }
            var now = DateTime.UtcNow;
            var claims = new List<Claim>();
            string source = "event-" + key;
            if (gift.CatCoins > 0) claims.Add(CreateClaim(player.userID, source + "-coins", new Reward
            { Shortname = "", Amount = gift.CatCoins, NameZh = "猫币", NameEn = "cat coins" }, now));
            for (int i = 0; i < gift.Items.Count; i++)
                claims.Add(CreateClaim(player.userID, source + "-item-" + i, gift.Items[i], now));
            for (int i = 0; i < gift.DrawTickets; i++) AddTicket(player.userID, source + "-ticket-" + i, now);
            data.EventClaims.Add(key);
            if (!SaveData()) { notices[player.userID] = Msg("Unavailable", player); return; }
            foreach (var claim in claims) { TryDeliver(player, claim); if (!ready) break; }
            if (ready && !notices.ContainsKey(player.userID))
                notices[player.userID] = English(player) ? "Payout logged. Undelivered items stay in Pending Rewards." : "本档礼包已登记；待发物品可继续领取。";
        }

        private void ShowEventPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || !openEventPanels.Contains(player.userID)) return;
            CuiHelper.DestroyUi(player, EventPanel);
            var gift = ActiveEvent(DateTime.UtcNow);
            if (gift == null) { openEventPanels.Remove(player.userID); return; }
            bool english = English(player);
            var ui = new CuiElementContainer();
            var root = ui.Add(new CuiPanel { Image = { Color = gift.Background }, CursorEnabled = true,
                RectTransform = { AnchorMin = "0.16 0.12", AnchorMax = "0.84 0.88" } }, "Overlay", EventPanel);
            ui.Add(new CuiPanel { Image = { Color = gift.Accent }, RectTransform = {
                AnchorMin = "0.02 0.975", AnchorMax = "0.98 0.988" } }, root);
            Label(ui, root, english ? gift.TitleEn : gift.TitleZh, 22, "0.05 0.89", "0.83 0.96");
            Button(ui, root, "X", "dailyrewards.event close", "0.88 0.90", "0.96 0.96", "0.46 0.13 0.12 1");
            Label(ui, root, english ? gift.BodyEn : gift.BodyZh, 14, "0.06 0.35", "0.94 0.86");
            string rewards = (english ? "Gift: " : "礼包内容：") + gift.CatCoins +
                (english ? " cat coins" : " 猫币");
            foreach (var item in gift.Items)
                rewards += "   " + item.Amount + " " + RewardName(item, player);
            rewards += "   " + gift.DrawTickets + (english ? " draw" : " 次抽奖");
            Label(ui, root, rewards, 13, "0.06 0.25", "0.94 0.35");
            bool claimed = data.EventClaims.Contains(EventKey(gift, player.userID));
            int pending = 0;
            string eventSource = "event-" + EventKey(gift, player.userID);
            foreach (var claim in data.Claims)
                if (claim.PlayerId == player.userID && claim.Source != null &&
                    claim.Source.StartsWith(eventSource, StringComparison.Ordinal) && claim.State != "paid") pending++;
            Label(ui, root, claimed ? (pending > 0 ? (english ? "Pending rewards: " : "待发奖励：") + pending :
                (english ? "Claimed this wipe" : "本档已领取")) :
                (english ? "One claim per player per map wipe" : "每位猫猫本档可领一次"), 13,
                "0.06 0.18", "0.94 0.25");
            Button(ui, root, claimed ? (english ? "Claimed" : "本档已领取") :
                (english ? gift.ButtonEn : gift.ButtonZh), "dailyrewards.event claim", "0.06 0.08", "0.62 0.17",
                claimed ? "0.35 0.26 0.20 1" : gift.Accent);
            Button(ui, root, english ? "Collect pending" : "领取待发奖励", "dailyrewards.event collect",
                "0.65 0.08", "0.94 0.17", "0.48 0.24 0.19 1");
            string notice;
            if (notices.TryGetValue(player.userID, out notice))
                Label(ui, root, notice, 12, "0.06 0.01", "0.94 0.08");
            CuiHelper.AddUi(player, ui);
        }

        [ChatCommand("daily")]
        private void DailyCommand(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsNpc) return;
            if (!ready) { SendReply(player, Msg("Unavailable", player)); return; }
            if (args != null && args.Length > 0) { SendReply(player, Msg("OpenOnly", player)); return; }
            Sample(player, DateTime.UtcNow);
            openEventPanels.Remove(player.userID);
            CuiHelper.DestroyUi(player, EventPanel);
            openPanels.Add(player.userID);
            pendingViews.Remove(player.userID);
            cycleViews.Remove(player.userID);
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
            { openPanels.Remove(player.userID); pendingViews.Remove(player.userID); cycleViews.Remove(player.userID); CuiHelper.DestroyUi(player, Panel); return; }
            if (results.ContainsKey(player.userID) && action != "ack" && action != "refresh") return;
            if (!ready) { notices[player.userID] = Msg("Unavailable", player); ShowPanel(player); return; }
            var now = DateTime.UtcNow;
            Sample(player, now);
            if (action != "refresh") notices.Remove(player.userID);
            if (action == "claims") { pendingViews.Add(player.userID); cycleViews.Remove(player.userID); }
            else if (action == "cycle") { cycleViews.Add(player.userID); pendingViews.Remove(player.userID); }
            else if (action == "main") { pendingViews.Remove(player.userID); cycleViews.Remove(player.userID); }
            else if (action == "ack") results.Remove(player.userID);
            else if (action == "sign") SignIn(player, now);
            else if (action == "draw") Draw(player, now);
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
            int cycleDay = record.CycleProgress + 1;
            string source = "cycle-" + record.CycleNumber + "-day-" + cycleDay + "-" + record.Day;
            var claims = new List<Claim>();
            var day = settings.CycleDays[cycleDay - 1];
            claims.Add(CreateClaim(player.userID, source + "-coins", new Reward {
                Shortname = "", Amount = day.CatCoins, NameZh = "猫币", NameEn = "cat coins" }, now));
            for (int i = 0; i < settings.CycleBase.Count; i++)
                claims.Add(CreateClaim(player.userID, source + "-base-" + i, settings.CycleBase[i], now));
            for (int i = 0; i < day.Extra.Count; i++)
                claims.Add(CreateClaim(player.userID, source + "-extra-" + i, day.Extra[i], now));
            record.Signed = true;
            AddTicket(player.userID, "sign-" + record.Day, now);
            record.LastCycleDay = cycleDay;
            if (cycleDay == 8) { record.CycleProgress = 0; record.CycleNumber++; }
            else record.CycleProgress = cycleDay;
            if (!SaveData()) { notices[player.userID] = Msg("Unavailable", player); return; }
            foreach (var claim in claims) { TryDeliver(player, claim); if (!ready) break; }
            if (ready && !notices.ContainsKey(player.userID))
                notices[player.userID] = string.Format(Msg("CycleSigned", player), cycleDay);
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
            Label(ui, root, Msg("Title", player), 19, "0.04 0.92", "0.51 0.99");
            bool pendingView = pendingViews.Contains(player.userID);
            bool cycleView = cycleViews.Contains(player.userID);
            Button(ui, root, Msg(cycleView ? "BackButton" : "CycleButton", player),
                cycleView ? "dailyrewards.action main" : "dailyrewards.action cycle",
                "0.52 0.93", "0.65 0.99", "0.38 0.31 0.18 1");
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
            if (pendingView) ShowPending(ui, root, player);
            else if (cycleView) ShowCycle(ui, root, player, record);
            else
            {
            string signState = record.Signed ? Msg("SignedState", player) :
                record.Seconds >= settings.SignInMinutes * 60 ? Msg("CanSign", player) :
                string.Format(Msg("SignProgress", player), settings.SignInMinutes);
            string badge = record.Signed && record.LastCycleDay == 0 ? Msg("CycleLegacy", player) :
                string.Format(Msg("CycleBadge", player), record.Signed ? record.LastCycleDay : record.CycleProgress + 1);
            Label(ui, root, badge + "  " + signState, 12, "0.04 0.77", "0.72 0.84");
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
            if (cycleView)
                Button(ui, root, Msg("SignButton", player), "dailyrewards.action sign", "0.04 0.10", "0.34 0.18",
                    record.Signed || record.Seconds < settings.SignInMinutes * 60 ? "0.27 0.29 0.31 1" : "0.20 0.48 0.34 1");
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
            if (!pendingView && !cycleView)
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

        private void ShowCycle(CuiElementContainer ui, string root, BasePlayer player, PlayerRecord record)
        {
            string stage = record.Signed && record.LastCycleDay == 0 ? Msg("CycleLegacy", player) :
                string.Format(Msg("CycleStage", player), record.Signed ? record.LastCycleDay : record.CycleProgress + 1);
            Label(ui, root, stage, 15, "0.04 0.77", "0.96 0.84");
            string baseItems = Msg("CycleBase", player);
            foreach (var reward in settings.CycleBase)
                baseItems += "  " + reward.Amount + " " + RewardName(reward, player);
            Label(ui, root, baseItems, 12, "0.04 0.69", "0.96 0.76");
            for (int i = 0; i < settings.CycleDays.Count; i++)
            {
                var day = settings.CycleDays[i];
                int column = i / 4;
                int row = i % 4;
                float left = column == 0 ? 0.04f : 0.51f;
                float top = 0.68f - row * 0.12f;
                string line = string.Format(Msg("CycleDayLine", player), i + 1, day.CatCoins);
                for (int j = 0; j < day.Extra.Count; j++)
                {
                    if (j > 0) line += " · ";
                    line += day.Extra[j].Amount + " " + RewardName(day.Extra[j], player);
                }
                Label(ui, root, line, 11, F(left) + " " + F(top - 0.11f), F(left + 0.45f) + " " + F(top));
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
                " eventActive=" + (ActiveEvent(DateTime.UtcNow)?.Id ?? "none") +
                " eventClaims=" + (data?.EventClaims.Count ?? 0));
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
                ["Title"] = "Daily rewards & free draw", ["Status"] = "Today's active total: {0}/90 min     Login days: {1}     Reset: {2} CST",
                ["SignedState"] = "Signed in today", ["CanSign"] = "Sign-in ready (+1 draw and rewards)",
                ["SignProgress"] = "Sign-in unlocks after {0} active minutes", ["SignButton"] = "Sign in",
                ["CycleButton"] = "8 days", ["CycleBadge"] = "Day {0}/8", ["CycleStage"] = "Day {0}/8 · missed days do not reset",
                ["CycleLegacy"] = "Signed in before the new cycle; Day 1 starts tomorrow",
                ["CycleBase"] = "Every sign-in: +1 draw and", ["CycleDayLine"] = "Day {0} · {1} cat coins\n",
                ["CycleSigned"] = "Day {0}/8 signed in. Rewards delivered or saved under Pending.",
                ["Locked"] = "Locked", ["Paid"] = "Received", ["Pending"] = "Ready to collect",
                ["Review"] = "Staff review", ["Ticket"] = "draw", ["Tickets"] = "Draws: {0}     Earliest expiry: {1} CST",
                ["DrawButton"] = "Draw once", ["CollectButton"] = "Collect available rewards",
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
                ["Title"] = "每日奖励与免费抽奖", ["Status"] = "今日累计有效在线：{0}/90 分钟    累计登录：{1} 天    刷新：{2} 北京时间",
                ["SignedState"] = "今日已签到", ["CanSign"] = "可以签到（+1 抽及奖励）",
                ["SignProgress"] = "有效在线满 {0} 分钟后可签到", ["SignButton"] = "签到",
                ["CycleButton"] = "八日奖励", ["CycleBadge"] = "第 {0}/8 日", ["CycleStage"] = "第 {0}/8 日 · 中断不回退",
                ["CycleLegacy"] = "今天已按旧规则签到，明天开始第 1 日",
                ["CycleBase"] = "每日签到：+1 抽，并领取", ["CycleDayLine"] = "第 {0} 日 · {1} 猫币\n",
                ["CycleSigned"] = "第 {0}/8 日签到成功；奖励已发放或保存在待领页。",
                ["Locked"] = "未解锁", ["Paid"] = "已领取", ["Pending"] = "待领取",
                ["Review"] = "待管理员核对", ["Ticket"] = "抽", ["Tickets"] = "抽奖次数：{0}    最近到期：{1} 北京时间",
                ["DrawButton"] = "抽一次", ["CollectButton"] = "领取可领的奖励",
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
