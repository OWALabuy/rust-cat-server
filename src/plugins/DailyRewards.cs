using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Daily Rewards", "OWALabuy", "0.6.1")]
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
            [JsonProperty("id")] public string Id;
            [JsonProperty("enabled")] public bool Enabled = true;
            [JsonProperty("order")] public int Order = 100;
            [JsonProperty("schedule")] public EventSchedule Schedule = new EventSchedule();
            [JsonProperty("claimPolicy")] public EventPolicy Policy = new EventPolicy();
            [JsonProperty("theme")] public EventTheme Theme = new EventTheme();
            [JsonProperty("copy")] public EventCopy Copy = new EventCopy();
            [JsonProperty("rewards")] public EventRewards Rewards = new EventRewards();
        }

        private sealed class EventSchedule
        {
            [JsonProperty("startUtc")] public string StartUtc = "";
            [JsonProperty("endUtc")] public string EndUtc = "";
            [JsonProperty("wipeScope")] public string WipeScope = "openingWipeOnly";
        }

        private sealed class EventPolicy
        {
            [JsonProperty("mode")] public string Mode = "perWipe";
            [JsonProperty("max")] public int Max = 1;
        }

        private sealed class EventTheme
        {
            [JsonProperty("style")] public string Style = "celebration";
            [JsonProperty("background")] public string Background = "0.30 0.055 0.07 0.98";
            [JsonProperty("accent")] public string Accent = "0.91 0.68 0.25 1";
            [JsonProperty("cardImage")] public string CardImage = "";
        }

        private sealed class EventCopy
        {
            [JsonProperty("zh")] public EventWords Zh = new EventWords();
            [JsonProperty("en")] public EventWords En = new EventWords();
        }

        private sealed class EventWords
        {
            [JsonProperty("title")] public string Title;
            [JsonProperty("summary")] public string Summary;
            [JsonProperty("body")] public string Body;
            [JsonProperty("claim")] public string Claim;
        }

        private sealed class EventRewards
        {
            [JsonProperty("catCoins")] public int CatCoins;
            [JsonProperty("items")] public List<Reward> Items = new List<Reward>();
            [JsonProperty("drawGrants")] public List<DrawGrant> DrawGrants = new List<DrawGrant>();
        }

        private sealed class DrawGrant
        {
            [JsonProperty("poolId")] public string PoolId = "daily";
            [JsonProperty("count")] public int Count;
            [JsonProperty("lifetimeResetCycles")] public int LifetimeResetCycles = 7;
        }

        private sealed class EventSession
        {
            public int Token;
            public int Page;
            public string SelectedId;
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
            public string PoolId = "daily";
            public int LifetimeResetCycles;
            public bool PendingActivation;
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
            public string Epoch;
            public long Sequence;
            public long NextTicketId = 1;
            public long NextClaimId = 1;
            public Dictionary<ulong, PlayerRecord> Players = new Dictionary<ulong, PlayerRecord>();
            public List<Ticket> Tickets = new List<Ticket>();
            public List<Claim> Claims = new List<Claim>();
            public Dictionary<string, string> EventWipes = new Dictionary<string, string>();
            public HashSet<string> EventClaims = new HashSet<string>();
        }

        // BEGIN DAILY LIVE INDEXES
        private sealed class ClaimCounts { public int Pending, Review; }
        private readonly Dictionary<long, Claim> claimsById = new Dictionary<long, Claim>();
        private readonly Dictionary<ulong, SortedSet<Claim>> unpaidByPlayer = new Dictionary<ulong, SortedSet<Claim>>();
        private readonly Dictionary<ulong, SortedSet<Claim>> pendingDelivery = new Dictionary<ulong, SortedSet<Claim>>();
        private readonly Dictionary<ulong, ClaimCounts> claimCounts = new Dictionary<ulong, ClaimCounts>();
        private readonly Dictionary<ulong, Dictionary<string, List<Claim>>> claimsBySource = new Dictionary<ulong, Dictionary<string, List<Claim>>>();
        private readonly Dictionary<string, List<Claim>> eventClaimsIndex = new Dictionary<string, List<Claim>>();
        private readonly Dictionary<string, HashSet<Ticket>> pendingEventTickets = new Dictionary<string, HashSet<Ticket>>();
        private readonly Dictionary<ulong, Claim> latestDrawIndex = new Dictionary<ulong, Claim>();
        private readonly Dictionary<long, Ticket> ticketsById = new Dictionary<long, Ticket>();
        private readonly Dictionary<ulong, SortedSet<Ticket>> availableByPlayer = new Dictionary<ulong, SortedSet<Ticket>>(), pendingByPlayer = new Dictionary<ulong, SortedSet<Ticket>>();
        private readonly SortedSet<Ticket> ticketExpiry = new SortedSet<Ticket>(Comparer<Ticket>.Create((a, b) => { int compared = a.ExpiresUtc.CompareTo(b.ExpiresUtc); return compared != 0 ? compared : a.Id.CompareTo(b.Id); }));
        private DateTime ticketIndexUtc = DateTime.MinValue;
        // END DAILY LIVE INDEXES
        private static string EventSourceKey(string source)
        {
            if (source == null || !source.StartsWith("event-", StringComparison.Ordinal)) return null;
            int end = source.EndsWith("-coins", StringComparison.Ordinal) ? source.Length - 6 : Math.Max(source.LastIndexOf("-item-", StringComparison.Ordinal), source.LastIndexOf("-ticket-", StringComparison.Ordinal));
            return end > 6 ? source.Substring(6, end - 6) : null;
        }
        private void IndexNewClaim(Claim claim)
        {
            if (claim == null || claim.Id < 1 || claim.PlayerId == 0 || claim.Amount < 1 || claim.Shortname == null ||
                claim.State != "pending" && claim.State != "delivering" && claim.State != "paid" || claimsById.ContainsKey(claim.Id)) throw new Exception("Invalid/duplicate claim identity or state.");
            claimsById.Add(claim.Id, claim);
            if (!claimCounts.ContainsKey(claim.PlayerId)) claimCounts.Add(claim.PlayerId, new ClaimCounts());
            if (claim.Source != null)
            {
                if (!claimsBySource.TryGetValue(claim.PlayerId, out var sources)) claimsBySource.Add(claim.PlayerId, sources = new Dictionary<string, List<Claim>>());
                if (!sources.TryGetValue(claim.Source, out var matches)) sources.Add(claim.Source, matches = new List<Claim>());
                matches.Add(claim);
                if (claim.Source.StartsWith("draw-", StringComparison.Ordinal)) latestDrawIndex[claim.PlayerId] = claim;
                string eventKey = EventSourceKey(claim.Source);
                if (eventKey != null)
                {
                    if (!eventClaimsIndex.TryGetValue(eventKey, out var claims)) eventClaimsIndex.Add(eventKey, claims = new List<Claim>());
                    claims.Add(claim);
                }
            }
            AddUnpaidClaim(claim);
        }
        private void AddUnpaidClaim(Claim claim)
        {
            if (claim.State == "paid") return;
            if (!unpaidByPlayer.TryGetValue(claim.PlayerId, out var pending)) unpaidByPlayer.Add(claim.PlayerId, pending = new SortedSet<Claim>(Comparer<Claim>.Create((a, b) => b.Id.CompareTo(a.Id))));
            pending.Add(claim);
            if (claim.State == "pending")
            {
                claimCounts[claim.PlayerId].Pending++;
                if (!pendingDelivery.TryGetValue(claim.PlayerId, out var deliveries)) pendingDelivery.Add(claim.PlayerId, deliveries = new SortedSet<Claim>(Comparer<Claim>.Create((a, b) => a.Id.CompareTo(b.Id))));
                deliveries.Add(claim);
            }
            else claimCounts[claim.PlayerId].Review++;
        }
        private void SetClaimState(Claim claim, string state)
        {
            if (claim.State == state) return;
            var counts = claimCounts[claim.PlayerId];
            if (claim.State == "pending") counts.Pending--; else if (claim.State == "delivering") counts.Review--;
            if (unpaidByPlayer.TryGetValue(claim.PlayerId, out var pending))
            { pending.Remove(claim); if (pending.Count == 0) unpaidByPlayer.Remove(claim.PlayerId); }
            if (pendingDelivery.TryGetValue(claim.PlayerId, out var deliveries))
            { deliveries.Remove(claim); if (deliveries.Count == 0) pendingDelivery.Remove(claim.PlayerId); }
            claim.State = state; AddUnpaidClaim(claim); DirtyClaim(claim);
        }
        private IEnumerable<Claim> UnpaidClaims(ulong player, bool oldestFirst = false)
        {
            if (!unpaidByPlayer.TryGetValue(player, out var pending)) return Array.Empty<Claim>();
            return oldestFirst ? pending.Reverse() : pending;
        }
        private IEnumerable<Claim> EventClaims(string key)
        { return eventClaimsIndex.TryGetValue(key, out var claims) ? claims : (IEnumerable<Claim>)Array.Empty<Claim>(); }
        private void IndexTicket(Ticket ticket)
        {
            ticketsById[ticket.Id] = ticket;
            if (availableByPlayer.TryGetValue(ticket.PlayerId, out var available)) available.Remove(ticket);
            if (pendingByPlayer.TryGetValue(ticket.PlayerId, out var pending)) pending.Remove(ticket);
            ticketExpiry.Remove(ticket);
            string eventKey = EventSourceKey(ticket.Source);
            if (eventKey != null)
            {
                if (pendingEventTickets.TryGetValue(eventKey, out var events))
                { events.Remove(ticket); if (events.Count == 0) pendingEventTickets.Remove(eventKey); }
                if (ticket.DrawClaimId == 0 && ticket.PendingActivation)
                {
                    if (!pendingEventTickets.TryGetValue(eventKey, out events)) pendingEventTickets.Add(eventKey, events = new HashSet<Ticket>());
                    events.Add(ticket);
                }
            }
            if (ticket.DrawClaimId != 0) { TrimTicketSets(ticket.PlayerId); return; }
            if (ticket.PendingActivation)
            {
                if (pending == null) pendingByPlayer.Add(ticket.PlayerId, pending = new SortedSet<Ticket>(Comparer<Ticket>.Create((a, b) => a.Id.CompareTo(b.Id))));
                pending.Add(ticket);
            }
            else if (ticket.ExpiresUtc > ticketIndexUtc)
            {
                if (available == null) availableByPlayer.Add(ticket.PlayerId, available = new SortedSet<Ticket>(ticketExpiry.Comparer));
                available.Add(ticket); ticketExpiry.Add(ticket);
            }
            TrimTicketSets(ticket.PlayerId);
        }
        private void TrimTicketSets(ulong player)
        {
            if (availableByPlayer.TryGetValue(player, out var available) && available.Count == 0) availableByPlayer.Remove(player);
            if (pendingByPlayer.TryGetValue(player, out var pending) && pending.Count == 0) pendingByPlayer.Remove(player);
        }
        private void RebuildTicketIndexes(DateTime now)
        {
            availableByPlayer.Clear(); pendingByPlayer.Clear(); ticketExpiry.Clear(); ticketsById.Clear(); ticketPositions.Clear(); pendingEventTickets.Clear(); ticketIndexUtc = now;
            foreach (var ticket in data.Tickets)
            {
                if (ticket == null || ticket.Id < 1 || ticket.PlayerId == 0 || ticketsById.ContainsKey(ticket.Id)) throw new Exception("Invalid/duplicate ticket identity.");
                ticketPositions.Add(ticket.Id, ticketPositions.Count); IndexTicket(ticket);
            }
            if (ticketsById.Count > 0 && data.NextTicketId <= ticketsById.Keys.Max()) throw new Exception("Ticket counter overlaps existing IDs.");
        }
        private void RefreshTicketClock(DateTime now)
        {
            // A backwards UTC correction rebuilds once to preserve the original expiry rules.
            if (now < ticketIndexUtc) RebuildTicketIndexes(now);
            ticketIndexUtc = now;
        }
        private SortedSet<Ticket> AvailableTicketSet(ulong player, DateTime now)
        {
            RefreshTicketClock(now);
            if (!availableByPlayer.TryGetValue(player, out var available)) return null;
            while (available.Count > 0 && available.Min.ExpiresUtc <= now)
            { var expired = available.Min; available.Remove(expired); ticketExpiry.Remove(expired); }
            TrimTicketSets(player); return available;
        }
        private void PruneTicketIndex(DateTime now)
        {
            RefreshTicketClock(now);
            for (int i = 0; i < 128 && ticketExpiry.Count > 0 && ticketExpiry.Min.ExpiresUtc <= now; i++)
            {
                var expired = ticketExpiry.Min; ticketExpiry.Remove(expired);
                if (availableByPlayer.TryGetValue(expired.PlayerId, out var available)) available.Remove(expired);
                TrimTicketSets(expired.PlayerId);
            }
        }
        private void RebuildDailyIndexes(DateTime now)
        {
            claimsById.Clear(); unpaidByPlayer.Clear(); pendingDelivery.Clear(); claimCounts.Clear(); claimsBySource.Clear(); eventClaimsIndex.Clear(); latestDrawIndex.Clear();
            claimPositions.Clear();
            foreach (var claim in data.Claims) { claimPositions.Add(claim.Id, claimPositions.Count); IndexNewClaim(claim); }
            if (claimsById.Count > 0 && data.NextClaimId <= claimsById.Keys.Max()) throw new Exception("Claim counter overlaps existing IDs.");
            RebuildTicketIndexes(now);
        }
        // BEGIN DAILY JOURNAL STATE
        private RecordJournal dailyJournal;
        private bool dailyStorageFailed, dailyFlushScheduled;
        private const int MaximumDirtyActors = 4096;
        private readonly HashSet<ulong> dirtyActors = new HashSet<ulong>(), dirtyRecords = new HashSet<ulong>();
        private readonly Dictionary<ulong, HashSet<long>> dirtyClaims = new Dictionary<ulong, HashSet<long>>(), dirtyTickets = new Dictionary<ulong, HashSet<long>>();
        private readonly Dictionary<ulong, HashSet<string>> dirtyEventClaims = new Dictionary<ulong, HashSet<string>>();
        private readonly HashSet<string> dirtyEventWipes = new HashSet<string>();
        private readonly Dictionary<long, int> claimPositions = new Dictionary<long, int>(), ticketPositions = new Dictionary<long, int>();
        // END DAILY JOURNAL STATE
        private sealed class DailyDelta
        {
            public PlayerRecord Record;
            public List<Claim> Claims = new List<Claim>();
            public List<Ticket> Tickets = new List<Ticket>();
            public List<string> EventClaims = new List<string>();
        }
        private sealed class DailyMeta
        {
            public long NextClaimId, NextTicketId;
            public Dictionary<string, string> EventWipes = new Dictionary<string, string>();
        }
        private void FailDailyStorage(Exception ex)
        { ready = false; dailyStorageFailed = true; dailyFlushScheduled = false; ClearDailyDeliveries(); PrintError("Daily storage closed; original files preserved: " + ex); }
        private bool DirtyActor(ulong actor)
        {
            if (dailyStorageFailed) return false;
            if (actor == 0 || !dirtyActors.Contains(actor) && dirtyActors.Count >= MaximumDirtyActors)
            { FailDailyStorage(new Exception("Dirty player capacity exceeded.")); return false; }
            dirtyActors.Add(actor); return true;
        }
        private void DirtyRecord(ulong actor)
        { if (DirtyActor(actor)) dirtyRecords.Add(actor); }
        private void DirtyClaim(Claim claim)
        {
            if (!DirtyActor(claim.PlayerId)) return;
            if (!dirtyClaims.TryGetValue(claim.PlayerId, out var ids)) dirtyClaims.Add(claim.PlayerId, ids = new HashSet<long>());
            ids.Add(claim.Id);
        }
        private void DirtyTicket(Ticket ticket)
        {
            if (!DirtyActor(ticket.PlayerId)) return;
            if (!dirtyTickets.TryGetValue(ticket.PlayerId, out var ids)) dirtyTickets.Add(ticket.PlayerId, ids = new HashSet<long>());
            ids.Add(ticket.Id);
        }
        private void DirtyEventClaim(ulong actor, string key)
        {
            if (!DirtyActor(actor)) return;
            if (!dirtyEventClaims.TryGetValue(actor, out var keys)) dirtyEventClaims.Add(actor, keys = new HashSet<string>());
            keys.Add(key);
        }
        private DailyDelta PlayerDelta(ulong actor)
        {
            var delta = new DailyDelta();
            if (dirtyRecords.Contains(actor)) delta.Record = data.Players[actor];
            if (dirtyClaims.TryGetValue(actor, out var claims)) foreach (long id in claims.OrderBy(id => id)) delta.Claims.Add(claimsById[id]);
            if (dirtyTickets.TryGetValue(actor, out var tickets)) foreach (long id in tickets.OrderBy(id => id)) delta.Tickets.Add(ticketsById[id]);
            if (dirtyEventClaims.TryGetValue(actor, out var keys)) delta.EventClaims.AddRange(keys);
            return delta;
        }
        private void ClearActorDirty(ulong actor)
        { dirtyActors.Remove(actor); dirtyRecords.Remove(actor); dirtyClaims.Remove(actor); dirtyTickets.Remove(actor); dirtyEventClaims.Remove(actor); }
        private void ReplayDailyRecord(string key, JToken value)
        {
            if (key == "meta")
            {
                var meta = value.ToObject<DailyMeta>();
                if (meta == null || meta.EventWipes == null || meta.NextClaimId < data.NextClaimId || meta.NextTicketId < data.NextTicketId) throw new Exception("Invalid daily journal counters.");
                data.NextClaimId = meta.NextClaimId; data.NextTicketId = meta.NextTicketId;
                foreach (var wipe in meta.EventWipes)
                { if (string.IsNullOrEmpty(wipe.Key) || string.IsNullOrEmpty(wipe.Value)) throw new Exception("Invalid event binding."); data.EventWipes[wipe.Key] = wipe.Value; }
                return;
            }
            if (!key.StartsWith("p:", StringComparison.Ordinal) || !ulong.TryParse(key.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out ulong actor) || actor == 0 || key != "p:" + actor.ToString(CultureInfo.InvariantCulture)) throw new Exception("Invalid daily journal player.");
            var delta = value.ToObject<DailyDelta>();
            if (delta == null || delta.Claims == null || delta.Tickets == null || delta.EventClaims == null) throw new Exception("Missing daily journal records.");
            if (delta.Record != null) data.Players[actor] = delta.Record;
            foreach (var claim in delta.Claims)
            {
                if (claim == null || claim.Id < 1 || claim.PlayerId != actor) throw new Exception("Daily claim/player mismatch.");
                if (claimPositions.TryGetValue(claim.Id, out int position))
                { if (data.Claims[position].PlayerId != actor) throw new Exception("Claim owner changed in journal."); data.Claims[position] = claim; }
                else { claimPositions.Add(claim.Id, data.Claims.Count); data.Claims.Add(claim); }
            }
            foreach (var ticket in delta.Tickets)
            {
                if (ticket == null || ticket.Id < 1 || ticket.PlayerId != actor) throw new Exception("Daily ticket/player mismatch.");
                if (ticketPositions.TryGetValue(ticket.Id, out int position))
                { if (data.Tickets[position].PlayerId != actor) throw new Exception("Ticket owner changed in journal."); data.Tickets[position] = ticket; }
                else { ticketPositions.Add(ticket.Id, data.Tickets.Count); data.Tickets.Add(ticket); }
            }
            foreach (string eventClaim in delta.EventClaims)
            {
                if (string.IsNullOrEmpty(eventClaim) || !eventClaim.EndsWith("|" + actor.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)) throw new Exception("Daily event/player mismatch.");
                data.EventClaims.Add(eventClaim);
            }
        }
        private void ValidateDailyData()
        {
            if (data == null || data.Players == null || data.Tickets == null || data.Claims == null || data.EventWipes == null || data.EventClaims == null ||
                data.Sequence < 0 || data.NextClaimId < 1 || data.NextTicketId < 1) throw new Exception("Invalid daily ledger.");
            foreach (var pair in data.Players)
            {
                var record = pair.Value;
                if (pair.Key == 0 || record == null || record.CycleNumber < 1 || record.CycleProgress < 0 || record.CycleProgress > 7 ||
                    record.LastCycleDay < 0 || record.LastCycleDay > 8 || double.IsNaN(record.Seconds) || double.IsInfinity(record.Seconds) || record.Seconds < 0)
                    throw new Exception("Invalid daily player progress.");
            }
        }
        private void WriteDailySnapshot(long sequence)
        {
            data.Sequence = sequence;
            string path = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json"), temporary = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data, Formatting.Indented));
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        private void OpenDailyJournal()
        {
            ValidateDailyData(); RebuildDailyIndexes(DateTime.UtcNow);
            string journalPath = Path.Combine(Interface.Oxide.DataDirectory, Name + ".journal");
            if (string.IsNullOrEmpty(data.Epoch))
            {
                if (File.Exists(journalPath) && new FileInfo(journalPath).Length > 0) throw new Exception("Unbound daily journal.");
                data.Epoch = Guid.NewGuid().ToString("N"); WriteDailySnapshot(0);
            }
            if (!Guid.TryParseExact(data.Epoch, "N", out _)) throw new Exception("Invalid daily ledger epoch.");
            dailyJournal = new RecordJournal(journalPath, data.Epoch, data.Sequence, ReplayDailyRecord);
            ValidateDailyData(); RebuildDailyIndexes(DateTime.UtcNow);
            dailyJournal.Checkpoint(WriteDailySnapshot);
        }
        private bool CommitDailyActors(ulong[] actors)
        {
            if (dailyStorageFailed || dailyJournal == null || data == null) return false;
            try
            {
                var values = new Dictionary<string, object>();
                foreach (ulong actor in actors) if (dirtyActors.Contains(actor)) values.Add("p:" + actor.ToString(CultureInfo.InvariantCulture), PlayerDelta(actor));
                if (values.Count == 0 && dirtyEventWipes.Count == 0) return true;
                var meta = new DailyMeta { NextClaimId = data.NextClaimId, NextTicketId = data.NextTicketId };
                foreach (string key in dirtyEventWipes) meta.EventWipes.Add(key, data.EventWipes[key]);
                values.Add("meta", meta);
                dailyJournal.Append(values);
                foreach (ulong actor in actors) ClearActorDirty(actor);
                dirtyEventWipes.Clear(); return true;
            }
            catch (Exception ex) { FailDailyStorage(ex); return false; }
        }
        private bool SaveData(ulong actor) { return CommitDailyActors(new[] { actor }); }
        private bool SaveDailyMeta() { return CommitDailyActors(Array.Empty<ulong>()); }
        private void ScheduleDailyFlush()
        {
            if (!ready || dailyStorageFailed || dailyFlushScheduled || dirtyActors.Count == 0) return;
            dailyFlushScheduled = true; timer.Once(.02f, ContinueDailyFlush);
        }
        private void ContinueDailyFlush()
        {
            dailyFlushScheduled = false;
            if (!ready || dailyStorageFailed || dirtyActors.Count == 0) return;
            if (!RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleDailyFlush(); return; }
            // Passive playtime progress only. Reward/currency operations synchronously commit their own player first.
            if (!CommitDailyActors(dirtyActors.Take(32).ToArray())) return;
            ScheduleDailyFlush();
        }
        private void ClearDailyDirty()
        {
            dirtyActors.Clear(); dirtyRecords.Clear(); dirtyClaims.Clear(); dirtyTickets.Clear(); dirtyEventClaims.Clear(); dirtyEventWipes.Clear();
        }
        private void CheckpointDaily(bool force = false)
        {
            if (dailyStorageFailed || dailyJournal == null || data == null) return;
            try
            {
                // Preserve the original save boundary. Large bursts retain one atomic
                // snapshot instead of synchronously issuing up to 128 fsync batches.
                if (force || dirtyActors.Count > 128 || dailyJournal.Bytes >= 4L * 1024 * 1024)
                { dailyJournal.Checkpoint(WriteDailySnapshot, true); ClearDailyDirty(); return; }
                while (dirtyActors.Count > 0)
                {
                    if (!CommitDailyActors(dirtyActors.Take(32).ToArray())) return;
                    if (dailyJournal.Bytes >= 4L * 1024 * 1024)
                    { dailyJournal.Checkpoint(WriteDailySnapshot, true); ClearDailyDirty(); return; }
                }
                if (!SaveDailyMeta()) return;
                if (dailyJournal.Bytes >= 4L * 1024 * 1024) dailyJournal.Checkpoint(WriteDailySnapshot, true);
            }
            catch (Exception ex) { FailDailyStorage(ex); }
        }
        private Settings settings;
        private SavedData data;
        private bool ready;
        private readonly Dictionary<ulong, DateTime> lastActivity = new Dictionary<ulong, DateTime>();
        private readonly Dictionary<ulong, DateTime> lastSample = new Dictionary<ulong, DateTime>();
        private readonly HashSet<ulong> openPanels = new HashSet<ulong>();
        private readonly Dictionary<ulong, EventSession> eventSessions = new Dictionary<ulong, EventSession>();
        private readonly HashSet<ulong> pendingViews = new HashSet<ulong>();
        private readonly HashSet<ulong> cycleViews = new HashSet<ulong>();
        private readonly HashSet<ulong> dailyFromEvent = new HashSet<ulong>();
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
                Copy = new EventCopy {
                    Zh = new EventWords { Title = "胃来可期 · 历史遗留问题清理补偿", Summary = "猫猫岛系统纪念礼包", Claim = "领取清理补偿",
                        Body = "【猫猫岛系统公告】\n检测到一项长期占用服主后台资源的亲缘服务，近日因胃部及食道节点故障，进入自动下线流程。\n经核查，该服务早已停止履行维护义务。服主无需参与抢修，也不必继续为它预留资源。\n有人胃来可期，有人未来可期。为庆祝这项历史遗留问题即将清理，现向全体猫猫发放纪念礼包！\n祝大家身体健康，吃嘛嘛香，自己的服务端稳定运行。" },
                    En = new EventWords { Title = "Gut News · Legacy Cleanup Payout", Summary = "A Cat Island system payout", Claim = "Claim Cleanup Payout",
                        Body = "[ CAT ISLAND SYSTEM NOTICE ]\nA legacy family service has spent years eating up the owner's backend resources. Failures in its stomach and esophagus modules have now put it on an automatic shutdown schedule.\nMaintenance audit: this service stopped supporting its dependents long ago. The owner owes it no emergency patch, spare bandwidth, or further uptime.\nSome futures look bright. Some guts don't. To mark this long overdue cleanup, every cat gets a commemorative payout.\nStay healthy, eat well, and may your own servers stay online." }
                },
                Rewards = new EventRewards { CatCoins = 200, Items = DefaultCycleBase(),
                    DrawGrants = new List<DrawGrant> { new DrawGrant { PoolId = "daily", Count = 1, LifetimeResetCycles = 7 } } }
            }
        };

        private static EventGift MigrateLegacyGift(JObject old)
        {
            string zh = (string)old["TitleZh"] ?? "";
            string en = (string)old["TitleEn"] ?? "";
            int tickets = (int?)old["DrawTickets"] ?? 0;
            return new EventGift {
                Id = (string)old["Id"], Enabled = (bool?)old["Enabled"] ?? true,
                Schedule = new EventSchedule { StartUtc = (string)old["StartUtc"] ?? "", EndUtc = (string)old["EndUtc"] ?? "",
                    WipeScope = ((bool?)old["EndAfterCurrentWipe"] ?? true) ? "openingWipeOnly" : "acrossWipes" },
                Theme = new EventTheme { Background = (string)old["Background"] ?? "0.30 0.055 0.07 0.98",
                    Accent = (string)old["Accent"] ?? "0.91 0.68 0.25 1" },
                Copy = new EventCopy { Zh = new EventWords { Title = zh, Summary = zh, Body = (string)old["BodyZh"], Claim = (string)old["ButtonZh"] },
                    En = new EventWords { Title = en, Summary = en, Body = (string)old["BodyEn"], Claim = (string)old["ButtonEn"] } },
                Rewards = new EventRewards { CatCoins = (int?)old["CatCoins"] ?? 0,
                    Items = old["Items"] == null ? new List<Reward>() : old["Items"].ToObject<List<Reward>>(),
                    DrawGrants = tickets == 0 ? new List<DrawGrant>() : new List<DrawGrant> { new DrawGrant { Count = tickets } } }
            };
        }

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
                var raw = Config.ReadObject<JObject>();
                bool migrated = false;
                var entries = raw?["Limited event gifts"] as JArray;
                if (entries != null)
                    for (int i = 0; i < entries.Count; i++)
                        if (entries[i] is JObject && ((JObject)entries[i])["schedule"] == null)
                        { entries[i] = JObject.FromObject(MigrateLegacyGift((JObject)entries[i])); migrated = true; }
                settings = raw == null ? new Settings() : raw.ToObject<Settings>();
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
                if (settings.EventGifts.Count > 24) throw new Exception("Too many event gifts.");
                var eventIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var gift in settings.EventGifts)
                {
                    if (gift == null || string.IsNullOrEmpty(gift.Id) || gift.Id.Length > 48 ||
                        gift.Id.IndexOf('|') >= 0 || gift.Id.IndexOfAny(new[] { '\n', '\r', ' ' }) >= 0 ||
                        !eventIds.Add(gift.Id) || gift.Schedule == null || gift.Policy == null ||
                        gift.Theme == null || gift.Copy == null || gift.Copy.Zh == null || gift.Copy.En == null ||
                        gift.Rewards == null || gift.Rewards.Items == null || gift.Rewards.DrawGrants == null ||
                        gift.Rewards.CatCoins < 0 || gift.Rewards.CatCoins > 1000 || gift.Rewards.Items.Count > 8 ||
                        gift.Order < -10000 || gift.Order > 10000 || gift.Policy.Max != 1 ||
                        (gift.Policy.Mode != "perWipe" && gift.Policy.Mode != "oncePerEvent") ||
                        (gift.Schedule.WipeScope != "openingWipeOnly" && gift.Schedule.WipeScope != "acrossWipes") ||
                        !ValidWords(gift.Copy.Zh) || !ValidWords(gift.Copy.En) ||
                        !ValidUiColor(gift.Theme.Background) || !ValidUiColor(gift.Theme.Accent) ||
                        !string.IsNullOrEmpty(gift.Theme.CardImage)) throw new Exception("Invalid event gift.");
                    DateTime parsed;
                    if ((!string.IsNullOrEmpty(gift.Schedule.StartUtc) && !DateTime.TryParse(gift.Schedule.StartUtc, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed)) ||
                        (!string.IsNullOrEmpty(gift.Schedule.EndUtc) && !DateTime.TryParse(gift.Schedule.EndUtc, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed)) ||
                        EventTime(gift.Schedule.StartUtc, DateTime.MinValue) >= EventTime(gift.Schedule.EndUtc, DateTime.MaxValue))
                        throw new Exception("Invalid event gift time.");
                    foreach (var reward in gift.Rewards.Items) ValidateCycleItem(reward);
                    int grantCount = 0;
                    foreach (var grant in gift.Rewards.DrawGrants)
                    {
                        if (grant == null || grant.PoolId != "daily" || grant.Count < 1 || grant.Count > 3 ||
                            grant.LifetimeResetCycles < 1 || grant.LifetimeResetCycles > 30)
                            throw new Exception("Invalid event draw grant; only daily pool is currently supported.");
                        grantCount += grant.Count;
                    }
                    if (grantCount > 3) throw new Exception("Too many event draw grants.");
                }
                if (migrated) SaveConfig();
            }
            catch (Exception ex)
            {
                PrintError("Invalid DailyRewards config; disabled: " + ex.Message);
                settings = new Settings { Enabled = false, DrawPool = DefaultPool() };
            }
        }

        private static bool ValidWords(EventWords words) => words != null &&
            !string.IsNullOrWhiteSpace(words.Title) && !string.IsNullOrWhiteSpace(words.Summary) &&
            !string.IsNullOrWhiteSpace(words.Body) && !string.IsNullOrWhiteSpace(words.Claim);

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
            try { string path = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json"); data = File.Exists(path) ? JsonConvert.DeserializeObject<SavedData>(File.ReadAllText(path)) : new SavedData(); }
            catch (Exception ex) { data = null; FailDailyStorage(ex); return; }
            if (data == null || data.Players == null || data.Tickets == null || data.Claims == null)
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
            if (data != null)
                try { OpenDailyJournal(); }
                catch (Exception ex) { FailDailyStorage(ex); data = null; }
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
                if (gift.Enabled && gift.Schedule.WipeScope == "openingWipeOnly" &&
                    DateTime.UtcNow >= EventTime(gift.Schedule.StartUtc, DateTime.MinValue) &&
                    DateTime.UtcNow < EventTime(gift.Schedule.EndUtc, DateTime.MaxValue) &&
                    !data.EventWipes.ContainsKey(gift.Id))
                { data.EventWipes[gift.Id] = wipe; dirtyEventWipes.Add(gift.Id); bound = true; }
            if (bound && !SaveDailyMeta()) return;
            ready = true;
            foreach (var player in BasePlayer.activePlayerList) TrackPlayer(player);
            timer.Every(10f, Tick);
            int interrupted = 0;
            foreach (var counts in claimCounts.Values) interrupted += counts.Review;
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
                foreach (var reward in gift.Rewards.Items) yield return reward;
        }

        private void Unload()
        {
            foreach (var player in BasePlayer.activePlayerList) if (player != null)
            { CuiHelper.DestroyUi(player, Panel); CuiHelper.DestroyUi(player, EventPanel); }
            CheckpointDaily(true);
            ready = false; dailyFlushScheduled = false; ClearDailyDeliveries(); checkedEconomics = null;
        }

        private void OnServerSave() => CheckpointDaily();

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
                foreach (var claim in UnpaidClaims(player.userID))
                    if (claim.State == "pending") { due = true; break; }
            if (!due)
            {
                if (ActivateTickets(player.userID, now) && !SaveData(player.userID)) return;
                var ticket = OldestTicket(player.userID, now);
                due = ticket != null && (ticket.ExpiresUtc - now).TotalHours <= 24;
            }
            if (!due) return;
            record.ReminderDay = record.Day; DirtyRecord(player.userID);
            if (SaveData(player.userID)) SendReply(player, Msg("Reminder", player));
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            Sample(player, DateTime.UtcNow, true);
            if (ready) SaveData(player.userID);
            lastActivity.Remove(player.userID);
            lastSample.Remove(player.userID);
            openPanels.Remove(player.userID);
            eventSessions.Remove(player.userID);
            dailyFromEvent.Remove(player.userID);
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
            PruneTicketIndex(now);
            bool bound = false;
            foreach (var gift in settings.EventGifts)
                if (gift.Enabled && gift.Schedule.WipeScope == "openingWipeOnly" &&
                    now >= EventTime(gift.Schedule.StartUtc, DateTime.MinValue) &&
                    now < EventTime(gift.Schedule.EndUtc, DateTime.MaxValue) &&
                    !data.EventWipes.ContainsKey(gift.Id))
                { data.EventWipes[gift.Id] = SaveRestore.WipeId; dirtyEventWipes.Add(gift.Id); bound = true; }
            if (bound && !SaveDailyMeta()) return;
            foreach (var player in BasePlayer.activePlayerList) Sample(player, now);
            ticks++;
            if (ticks % 6 == 0) ScheduleDailyFlush();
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
            record.Seconds += elapsed; if (elapsed > 0d) DirtyRecord(player.userID);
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
            if (changed) { DirtyRecord(player.userID); SaveData(player.userID); }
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
            { record = new PlayerRecord(); data.Players[id] = record; DirtyRecord(id); }
            string day = DayKey(now);
            if (record.Day != day)
            {
                record.Day = day;
                record.Seconds = 0;
                record.Signed = false;
                record.LoginCounted = false;
                record.Milestones = 0; DirtyRecord(id);
            }
            return record;
        }

        private void AddTicket(ulong id, string source, DateTime now)
        {
            if (AvailableTickets(id, now) >= settings.MaxTickets) return;
            var ticket = new Ticket { Id = data.NextTicketId++, PlayerId = id,
                Source = source, PoolId = "daily", EarnedUtc = now,
                ExpiresUtc = NextResetUtc(now).AddDays(settings.TicketDays - 1) };
            data.Tickets.Add(ticket); IndexTicket(ticket); DirtyTicket(ticket);
        }

        private void GrantEventTicket(ulong id, string source, DrawGrant grant, DateTime now)
        {
            var ticket = new Ticket { Id = data.NextTicketId++, PlayerId = id, Source = source,
                PoolId = grant.PoolId, EarnedUtc = now, LifetimeResetCycles = grant.LifetimeResetCycles,
                PendingActivation = true };
            data.Tickets.Add(ticket); IndexTicket(ticket); DirtyTicket(ticket);
            ActivateTickets(id, now);
        }

        private bool ActivateTickets(ulong id, DateTime now)
        {
            int slots = settings.MaxTickets - AvailableTickets(id, now);
            bool changed = false;
            if (slots <= 0) return false;
            if (!pendingByPlayer.TryGetValue(id, out var pending)) return false;
            foreach (var ticket in pending.Take(slots).ToArray())
            {
                ticket.PendingActivation = false;
                ticket.ExpiresUtc = NextResetUtc(now).AddDays(ticket.LifetimeResetCycles - 1);
                IndexTicket(ticket); DirtyTicket(ticket);
                changed = true;
                slots--;
            }
            return changed;
        }

        private int PendingTickets(ulong id)
        { return pendingByPlayer.TryGetValue(id, out var pending) ? pending.Count : 0; }
        private int AvailableTickets(ulong id, DateTime now)
        { return AvailableTicketSet(id, now)?.Count ?? 0; }
        private Ticket OldestTicket(ulong id, DateTime now)
        {
            var available = AvailableTicketSet(id, now);
            if (available != null) foreach (var ticket in available)
                if (ticket.PoolId == null || ticket.PoolId == "daily") return ticket;
            return null;
        }

        private Claim CreateClaim(ulong id, string source, Reward reward, DateTime now)
        {
            var claim = new Claim { Id = data.NextClaimId++, PlayerId = id, Source = source,
                Shortname = reward.Shortname, Amount = reward.Amount, NameZh = reward.NameZh,
                NameEn = reward.NameEn, HeliTier = reward.HeliTier,
                State = "pending", CreatedUtc = now };
            data.Claims.Add(claim); IndexNewClaim(claim); DirtyClaim(claim);
            return claim;
        }

        private Reward DrawReward()
        {
            int roll = UnityEngine.Random.Range(0, 1000);
            foreach (var reward in settings.DrawPool)
            { roll -= reward.Weight; if (roll < 0) return reward; }
            return settings.DrawPool[settings.DrawPool.Count - 1];
        }

        private bool IsServerMenuAvailable() => ready && settings != null && settings.Enabled;

        private static DateTime EventTime(string value, DateTime fallback) => string.IsNullOrEmpty(value) ? fallback :
            DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        private bool EventOpen(EventGift gift, DateTime now)
        {
            if (!gift.Enabled || now < EventTime(gift.Schedule.StartUtc, DateTime.MinValue) ||
                now >= EventTime(gift.Schedule.EndUtc, DateTime.MaxValue)) return false;
            string bound;
            return gift.Schedule.WipeScope != "openingWipeOnly" ||
                (data.EventWipes.TryGetValue(gift.Id, out bound) && bound == SaveRestore.WipeId);
        }

        private bool EventVisible(EventGift gift, DateTime now)
        {
            if (!ready || !gift.Enabled || now >= EventTime(gift.Schedule.EndUtc, DateTime.MaxValue)) return false;
            string bound;
            if (gift.Schedule.WipeScope == "openingWipeOnly" &&
                data.EventWipes.TryGetValue(gift.Id, out bound) && bound != SaveRestore.WipeId) return false;
            return true;
        }

        private List<EventGift> VisibleEvents(ulong playerId, DateTime now)
        {
            var list = new List<EventGift>();
            if (!ready || settings == null || data == null) return list;
            foreach (var gift in settings.EventGifts)
            {
                if (EventVisible(gift, now)) list.Add(gift);
                else if (data.EventClaims.Contains(EventKey(gift, playerId)) && EventPendingCount(gift, playerId) > 0)
                    list.Add(gift);
            }
            list.Sort((a, b) => {
                int rank = EventRank(a, playerId, now).CompareTo(EventRank(b, playerId, now));
                return rank != 0 ? rank : a.Order.CompareTo(b.Order);
            });
            return list;
        }

        private int EventRank(EventGift gift, ulong id, DateTime now)
        {
            bool claimed = data.EventClaims.Contains(EventKey(gift, id));
            if (EventOpen(gift, now) && !claimed) return 0;
            if (claimed && EventPendingCount(gift, id) > 0) return 1;
            if (claimed) return 2;
            return 3;
        }

        private EventGift FindEvent(string id)
        {
            foreach (var gift in settings.EventGifts) if (gift.Id == id) return gift;
            return null;
        }

        private EventGift ActiveEvent(DateTime now)
        {
            if (!ready || settings == null || data == null) return null;
            foreach (var gift in settings.EventGifts) if (EventOpen(gift, now)) return gift;
            return null;
        }

        private bool IsEventGiftAvailable() => ready && VisibleEvents(0, DateTime.UtcNow).Count > 0;

        private int GetEventGiftCount(BasePlayer player)
        {
            if (player == null || !ready) return 0;
            int count = 0;
            foreach (var gift in VisibleEvents(player.userID, DateTime.UtcNow))
                if (EventOpen(gift, DateTime.UtcNow) && !data.EventClaims.Contains(EventKey(gift, player.userID))) count++;
            return count;
        }

        private void OpenEventGift(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc || player.IsDead() || player.IsSleeping() ||
                !ready || VisibleEvents(player.userID, DateTime.UtcNow).Count == 0) return;
            openPanels.Remove(player.userID);
            CuiHelper.DestroyUi(player, Panel);
            eventSessions[player.userID] = new EventSession();
            ShowEventPanel(player);
        }

        private static string EventKey(EventGift gift, ulong playerId) => gift.Policy.Mode == "oncePerEvent" ?
            gift.Id + "|once|" + playerId.ToString(CultureInfo.InvariantCulture) :
            gift.Id + "|" + SaveRestore.WipeId + "|" + playerId.ToString(CultureInfo.InvariantCulture);

        private int EventPendingCount(EventGift gift, ulong playerId)
        {
            int count = 0;
            foreach (var claim in EventClaims(EventKey(gift, playerId)))
                if (claim.State != "paid") count++;
            if (pendingEventTickets.TryGetValue(EventKey(gift, playerId), out var pending)) count += pending.Count;
            return count;
        }

        [ConsoleCommand("dailyrewards.event")]
        private void EventAction(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null || !player.IsConnected || player.IsNpc || player.IsDead() || player.IsSleeping() ||
                arg.Args == null || arg.Args.Length != 2 || !ready) return;
            EventSession session;
            int token;
            if (!eventSessions.TryGetValue(player.userID, out session) ||
                !int.TryParse(arg.Args[0].ToString(), out token) || token != session.Token) return;
            string action = arg.Args[1].ToString();
            if (action == "close") { eventSessions.Remove(player.userID); CuiHelper.DestroyUi(player, EventPanel); return; }
            var list = VisibleEvents(player.userID, DateTime.UtcNow);
            if (action == "back") session.SelectedId = null;
            else if (action == "prev") { session.Page = Math.Max(0, session.Page - 1); session.SelectedId = null; }
            else if (action == "next") { session.Page++; session.SelectedId = null; }
            else if (action.StartsWith("select", StringComparison.Ordinal))
            {
                int index;
                if (!int.TryParse(action.Substring(6), out index) || index < 0 || index >= list.Count) return;
                session.SelectedId = list[index].Id;
            }
            else if (action == "claim")
            {
                var selected = FindEvent(session.SelectedId);
                if (selected == null) return;
                ClaimEvent(player, selected);
            }
            else if (action == "collect") Collect(player);
            else if (action == "daily")
            {
                if (FindEvent(session.SelectedId) == null) return;
                eventSessions.Remove(player.userID); CuiHelper.DestroyUi(player, EventPanel);
                dailyFromEvent.Add(player.userID);
                openPanels.Add(player.userID); ShowPanel(player); return;
            }
            else if (action != "refresh") return;
            ShowEventPanel(player);
        }

        private void ClaimEvent(BasePlayer player, EventGift gift)
        {
            var now = DateTime.UtcNow;
            if (!EventOpen(gift, now)) { notices[player.userID] = English(player) ? "This event is not open." : "活动尚未开放或已经结束。"; return; }
            string key = EventKey(gift, player.userID);
            if (data.EventClaims.Contains(key)) { notices[player.userID] = English(player) ? "Already claimed." : "已经领取。"; return; }
            var claims = new List<Claim>();
            string source = "event-" + key;
            if (gift.Rewards.CatCoins > 0) claims.Add(CreateClaim(player.userID, source + "-coins", new Reward
            { Shortname = "", Amount = gift.Rewards.CatCoins, NameZh = "猫币", NameEn = "cat coins" }, now));
            for (int i = 0; i < gift.Rewards.Items.Count; i++)
                claims.Add(CreateClaim(player.userID, source + "-item-" + i, gift.Rewards.Items[i], now));
            int grantIndex = 0;
            foreach (var grant in gift.Rewards.DrawGrants)
                for (int i = 0; i < grant.Count; i++) GrantEventTicket(player.userID, source + "-ticket-" + grantIndex++, grant, now);
            data.EventClaims.Add(key); DirtyEventClaim(player.userID, key);
            if (!SaveData(player.userID)) { notices[player.userID] = Msg("Unavailable", player); return; }
            QueueDailyClaims(player, claims);
            if (ready && !notices.ContainsKey(player.userID))
                notices[player.userID] = English(player) ? "Claim recorded. Pending rewards remain available." : "领取已登记，待发奖励可继续领取。";
        }

        private void ShowEventPanel(BasePlayer player)
        {
            EventSession session;
            if (player == null || !player.IsConnected || !eventSessions.TryGetValue(player.userID, out session)) return;
            CuiHelper.DestroyUi(player, EventPanel);
            var now = DateTime.UtcNow;
            if (ActivateTickets(player.userID, now)) SaveData(player.userID);
            var list = VisibleEvents(player.userID, now);
            bool english = English(player);
            session.Token = UnityEngine.Random.Range(100000, 999999999);
            string cmd = "dailyrewards.event " + session.Token + " ";
            var ui = new CuiElementContainer();
            var root = ui.Add(new CuiPanel { Image = { Color = "0.12 0.16 0.20 0.98" }, CursorEnabled = true,
                RectTransform = { AnchorMin = "0.16 0.12", AnchorMax = "0.84 0.88" } }, "Overlay", EventPanel);
            Button(ui, root, "X", cmd + "close", "0.90 0.92", "0.97 0.98", "0.46 0.13 0.12 1");
            EventGift gift = session.SelectedId == null ? null : FindEvent(session.SelectedId);
            if (gift != null && !list.Contains(gift)) { gift = null; session.SelectedId = null; }
            if (gift == null)
            {
                Label(ui, root, english ? "Events" : "限时活动", 23, "0.05 0.90", "0.85 0.98");
                int pages = Math.Max(1, (list.Count + 3) / 4);
                session.Page = Math.Min(session.Page, pages - 1);
                for (int row = 0; row < 4 && session.Page * 4 + row < list.Count; row++)
                {
                    int index = session.Page * 4 + row;
                    var item = list[index];
                    var words = english ? item.Copy.En : item.Copy.Zh;
                    float top = 0.88f - row * 0.19f;
                    float bottom = top - 0.17f;
                    string status = EventRank(item, player.userID, now) == 0 ? (english ? "Ready to claim" : "可领取") :
                        EventRank(item, player.userID, now) == 1 ? (english ? "Pending rewards" : "有待发奖励") :
                        EventRank(item, player.userID, now) == 2 ? (english ? "Claimed" : "已领取") :
                        (english ? "Coming soon" : "即将开放");
                    string deadline = EventDeadline(item, english);
                    string label = words.Title + "\n" + status + " · " + deadline;
                    Button(ui, root, label, cmd + "select" + index,
                        "0.05 " + bottom.ToString("0.000", CultureInfo.InvariantCulture),
                        "0.95 " + top.ToString("0.000", CultureInfo.InvariantCulture), item.Theme.Background);
                }
                if (session.Page > 0) Button(ui, root, english ? "Previous" : "上一页", cmd + "prev", "0.05 0.04", "0.25 0.11", "0.28 0.34 0.42 1");
                Label(ui, root, (session.Page + 1) + " / " + pages, 13, "0.47 0.04", "0.55 0.11");
                if (session.Page + 1 < pages) Button(ui, root, english ? "Next" : "下一页", cmd + "next", "0.75 0.04", "0.95 0.11", "0.28 0.34 0.42 1");
            }
            else
            {
                var words = english ? gift.Copy.En : gift.Copy.Zh;
                ui.Add(new CuiPanel { Image = { Color = gift.Theme.Accent }, RectTransform = {
                    AnchorMin = "0.02 0.985", AnchorMax = "0.98 0.995" } }, root);
                Button(ui, root, english ? "← Events" : "← 活动列表", cmd + "back", "0.04 0.92", "0.25 0.98", "0.28 0.34 0.42 1");
                Label(ui, root, words.Title, 21, "0.05 0.84", "0.94 0.91");
                Label(ui, root, words.Body, 13, "0.06 0.44", "0.94 0.83");
                string deadline = EventDeadline(gift, english);
                Label(ui, root, deadline + " · " + (english ? "Rewards: " : "奖励：") + RewardSummary(gift, player), 12, "0.06 0.33", "0.94 0.44");
                Label(ui, root, EventDeliverySummary(gift, player), 11, "0.06 0.23", "0.94 0.33");
                bool claimed = data.EventClaims.Contains(EventKey(gift, player.userID));
                int pending = EventPendingCount(gift, player.userID);
                string policy = gift.Policy.Mode == "perWipe" ? (english ? "Once per wipe" : "每档一次") : (english ? "Once per event" : "活动期间一次");
                string status = claimed ? (english ? "Claimed" : "已领取") : EventOpen(gift, now) ? (english ? "Ready to claim" : "可领取") : (english ? "Not open" : "尚未开放或已结束");
                Label(ui, root, policy + " · " + status + " · " + (english ? "Pending: " : "待发：") + pending,
                    13, "0.06 0.18", "0.94 0.23");
                if (!claimed && EventOpen(gift, now)) Button(ui, root, words.Claim, cmd + "claim", "0.06 0.10", "0.50 0.19", gift.Theme.Accent);
                if (pending > 0) Button(ui, root, english ? "Collect pending" : "领取待发", cmd + "collect", "0.52 0.10", "0.73 0.19", "0.48 0.24 0.19 1");
                if (gift.Rewards.DrawGrants.Count > 0) Button(ui, root, english ? "Daily draw" : "每日抽奖", cmd + "daily", "0.76 0.10", "0.94 0.19", "0.28 0.34 0.42 1");
                string notice;
                if (notices.TryGetValue(player.userID, out notice)) Label(ui, root, notice, 12, "0.06 0.02", "0.94 0.10");
            }
            CuiHelper.AddUi(player, ui);
        }

        private static string EventDeadline(EventGift gift, bool english)
        {
            if (string.IsNullOrEmpty(gift.Schedule.EndUtc)) return english ? "Ends with this wipe" : "本档结束时关闭";
            DateTime end = EventTime(gift.Schedule.EndUtc, DateTime.MaxValue);
            end = end > DateTime.MaxValue.AddHours(-ShanghaiOffsetHours) ? DateTime.MaxValue : end.AddHours(ShanghaiOffsetHours);
            return (english ? "Ends: " : "截止：") + end.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) + (english ? " UTC+8" : " 北京时间");
        }

        private string EventDeliverySummary(EventGift gift, BasePlayer player)
        {
            bool english = English(player);
            var parts = new List<string>();
            foreach (var claim in EventClaims(EventKey(gift, player.userID)))
            {
                string state = claim.State == "paid" ? (english ? "delivered" : "已到账") :
                    claim.State == "delivering" ? (english ? "review" : "需核对") : (english ? "pending" : "待发");
                parts.Add(RewardName(claim, player) + ": " + state);
            }
            if (parts.Count == 0) return "";
            return string.Join("  ·  ", parts.ToArray());
        }

        private string RewardSummary(EventGift gift, BasePlayer player)
        {
            bool english = English(player);
            string summary = gift.Rewards.CatCoins + (english ? " cat coins" : " 猫币");
            foreach (var item in gift.Rewards.Items) summary += " · " + item.Amount + " " + RewardName(item, player);
            foreach (var grant in gift.Rewards.DrawGrants) summary += " · " + grant.Count + (english ? " daily draw" : " 次每日抽奖");
            return summary;
        }

        [ChatCommand("daily")]
        private void DailyCommand(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsNpc) return;
            if (!ready) { SendReply(player, Msg("Unavailable", player)); return; }
            if (args != null && args.Length > 0) { SendReply(player, Msg("OpenOnly", player)); return; }
            Sample(player, DateTime.UtcNow);
            eventSessions.Remove(player.userID);
            dailyFromEvent.Remove(player.userID);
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
            { openPanels.Remove(player.userID); dailyFromEvent.Remove(player.userID); pendingViews.Remove(player.userID); cycleViews.Remove(player.userID); CuiHelper.DestroyUi(player, Panel); return; }
            if (action == "events" && dailyFromEvent.Contains(player.userID))
            { openPanels.Remove(player.userID); dailyFromEvent.Remove(player.userID); CuiHelper.DestroyUi(player, Panel); OpenEventGift(player); return; }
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
            DirtyRecord(player.userID);
            if (!SaveData(player.userID)) { notices[player.userID] = Msg("Unavailable", player); return; }
            QueueDailyClaims(player, claims);
        }

        private void Draw(BasePlayer player, DateTime now)
        {
            if (lastDrawRequest.TryGetValue(player.userID, out var last) && (now - last).TotalSeconds < 2)
            { notices[player.userID] = Msg("DrawBusy", player); return; }
            lastDrawRequest[player.userID] = now;
            if (ActivateTickets(player.userID, now) && !SaveData(player.userID)) return;
            var ticket = OldestTicket(player.userID, now);
            if (ticket == null) { notices[player.userID] = Msg("NoTickets", player); return; }
            var prize = DrawReward();
            var claim = CreateClaim(player.userID, "draw-" + ticket.Id, prize, now);
            ticket.DrawClaimId = claim.Id; IndexTicket(ticket); DirtyTicket(ticket);
            ActivateTickets(player.userID, now);
            if (!SaveData(player.userID)) { notices[player.userID] = Msg("Unavailable", player); return; }
            QueueDailyClaims(player, new[] { claim });
            results[player.userID] = DrawResultText(claim, player);
        }

        private const int MaximumCollectors = 256, MaximumDeliveryQueue = 4096;
        private sealed class DailyCollection
        {
            public ulong PlayerId;
            public BasePlayer Player;
            public readonly Queue<Claim> Claims = new Queue<Claim>();
            public readonly HashSet<long> Seen = new HashSet<long>();
            public bool FullNotified, BankNotified;
        }
        private readonly Queue<DailyCollection> deliveries = new Queue<DailyCollection>();
        private readonly Dictionary<ulong, DailyCollection> collectors = new Dictionary<ulong, DailyCollection>();
        private int queuedDeliveries, deliveryAttempts;
        private bool deliveryScheduled;
        private double maximumDeliveryMs;
        private void Collect(BasePlayer player)
        {
            notices.Remove(player.userID);
            if (collectors.ContainsKey(player.userID)) return;
            if (pendingDelivery.TryGetValue(player.userID, out var pending) && pending.Count > 0)
                QueueDailyClaims(player, pending.Take(MaximumDeliveryQueue + 1));
            else if (claimCounts.TryGetValue(player.userID, out var counts) && counts.Review > 0) DeliveryNotice(player, "NeedsReview");
            else notices[player.userID] = Msg("NothingToCollect", player);
        }
        private void QueueDailyClaims(BasePlayer player, IEnumerable<Claim> claims)
        {
            if (!ready || dailyStorageFailed || player == null || player.userID == 0 || !player.IsConnected || player.IsNpc) return;
            bool fresh = !collectors.TryGetValue(player.userID, out var work);
            if (fresh) work = new DailyCollection { PlayerId = player.userID, Player = player };
            foreach (var claim in claims.Take(MaximumDeliveryQueue + 1))
            {
                if (claim == null || claim.PlayerId != work.PlayerId || claim.State != "pending" || work.Seen.Contains(claim.Id)) continue;
                if (queuedDeliveries >= MaximumDeliveryQueue || fresh && collectors.Count >= MaximumCollectors)
                { DeliveryNotice(player, "CollectBusy"); break; }
                if (fresh) { collectors.Add(player.userID, work); deliveries.Enqueue(work); fresh = false; }
                work.Seen.Add(claim.Id); work.Claims.Enqueue(claim); queuedDeliveries++;
            }
            ScheduleDelivery();
        }
        private void ClearDailyDeliveries()
        { deliveries.Clear(); collectors.Clear(); queuedDeliveries = 0; deliveryScheduled = false; }
        private void ScheduleDelivery()
        {
            if (deliveryScheduled || !ready || dailyStorageFailed || deliveries.Count == 0) return;
            deliveryScheduled = true; timer.Once(.02f, ContinueDelivery);
        }
        private string DrawResultText(Claim claim, BasePlayer player)
        {
            return string.Format(Msg("DrawResult", player), claim.Amount, RewardName(claim, player)) +
                (claim.State == "paid" && ready ? "" : "\n" + Msg(claim.State == "delivering" || !ready ? "NeedsReview" : "DrawPending", player));
        }
        private void ContinueDelivery()
        {
            deliveryScheduled = false;
            if (!ready || dailyStorageFailed || deliveries.Count == 0) return;
            if (!RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleDelivery(); return; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var work = deliveries.Dequeue();
            var player = work.Player;
            try
            {
                if (player != null && player.IsConnected && !player.IsDead() && !player.IsSleeping())
                {
                    CheckCoinProvider();
                    for (int skipped = 0; skipped < 32 && work.Claims.Count > 0; skipped++)
                    {
                        var claim = work.Claims.Dequeue(); queuedDeliveries--; work.Seen.Remove(claim.Id);
                        if (!claimsById.TryGetValue(claim.Id, out var current) || !ReferenceEquals(current, claim) || claim.PlayerId != work.PlayerId || claim.State != "pending") continue;
                        var main = player.inventory?.containerMain;
                        if (claim.Shortname.Length > 0 && (main == null || main.capacity <= main.itemList.Count))
                        { if (!work.FullNotified) { DeliveryNotice(player, "InventoryFull"); work.FullNotified = true; } continue; }
                        if (claim.Shortname.Length == 0 && (Economics == null || !Economics.IsLoaded || coinStorageFailed))
                        { if (!work.BankNotified) { DeliveryNotice(player, "EconomicsMissing"); work.BankNotified = true; } continue; }
                        deliveryAttempts++; TryDeliver(player, claim);
                        if (results.ContainsKey(work.PlayerId) && ReferenceEquals(LatestDrawClaim(work.PlayerId), claim))
                        { results[work.PlayerId] = DrawResultText(claim, player); if (openPanels.Contains(work.PlayerId) && work.Claims.Count > 0) ShowPanel(player); }
                        break; // One complete native/inventory/bank operation shares the global frame slot.
                    }
                }
                if (!ready || dailyStorageFailed) { ClearDailyDeliveries(); return; }
                if (player != null && player.IsConnected && !player.IsDead() && !player.IsSleeping() && work.Claims.Count > 0) deliveries.Enqueue(work);
                else
                {
                    queuedDeliveries -= work.Claims.Count; work.Claims.Clear(); collectors.Remove(work.PlayerId);
                    if (player != null && player.IsConnected)
                    {
                        if (claimCounts.TryGetValue(work.PlayerId, out var counts) && counts.Review > 0) DeliveryNotice(player, "NeedsReview");
                        if (openPanels.Contains(work.PlayerId)) ShowPanel(player);
                        if (eventSessions.ContainsKey(work.PlayerId)) ShowEventPanel(player);
                    }
                }
            }
            catch (Exception ex)
            {
                if (ready && !dailyStorageFailed)
                { queuedDeliveries -= work.Claims.Count; collectors.Remove(work.PlayerId); }
                else ClearDailyDeliveries();
                PrintError("Daily collection stopped for current player: " + ex);
            }
            finally { maximumDeliveryMs = Math.Max(maximumDeliveryMs, clock.Elapsed.TotalMilliseconds); ScheduleDelivery(); }
        }

        private Plugin checkedEconomics;
        private bool coinStorageFailed;
        private decimal? coinBalanceLimit;
        private long largestCoinSnapshot;
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (!ReferenceEquals(checkedEconomics, plugin)) return;
            checkedEconomics = null; coinStorageFailed = true; coinBalanceLimit = null;
        }
        private void CheckCoinProvider()
        {
            if (ReferenceEquals(checkedEconomics, Economics)) return;
            checkedEconomics = Economics; coinStorageFailed = false; coinBalanceLimit = null;
        }
        private static bool CoinNumber(object value, out decimal number)
        { return AccountSnapshot.TryNumber(value, out number); }
        private bool CoinBalance(ulong actor, out decimal balance)
        {
            balance = 0;
            try { return Economics != null && Economics.IsLoaded && CoinNumber(Economics.Call("Balance", actor.ToString(CultureInfo.InvariantCulture)), out balance); }
            catch { return false; }
        }
        private bool PrepareCoinPayment(BasePlayer player, Claim claim, out decimal before, out decimal expected)
        {
            before = expected = 0; CheckCoinProvider();
            if (coinStorageFailed || !CoinBalance(player.userID, out before)) { DeliveryNotice(player, "EconomicsMissing"); return false; }
            try
            {
                expected = checked(before + claim.Amount);
                // The provider rounds binary floating-point balances; verify it can represent the full owed amount.
                if (!CoinNumber(Math.Round((double)before + claim.Amount, 2), out decimal represented) || represented != expected)
                { DeliveryNotice(player, "EconomicsMissing"); return false; }
            }
            catch (OverflowException) { DeliveryNotice(player, "EconomicsMissing"); return false; }
            try
            {
                if (!coinBalanceLimit.HasValue)
                {
                    var config = JObject.Parse(File.ReadAllText(Path.Combine(Interface.Oxide.ConfigDirectory, "Economics.json")));
                    var value = config["Balance limit for accounts (0 to disable)"] ?? config["Maximum balance for accounts (0 to disable)"];
                    if (value == null) throw new Exception("Unknown Economics balance policy.");
                    decimal configured = value.Value<decimal>();
                    if (configured < 0) throw new Exception("Invalid Economics balance policy.");
                    coinBalanceLimit = configured;
                }
                decimal limit = coinBalanceLimit.Value;
                if (limit > 0 && expected > limit) { DeliveryNotice(player, "CoinLimit"); return false; }
                return true;
            }
            catch (Exception ex) { coinStorageFailed = true; DeliveryNotice(player, "EconomicsMissing"); PrintWarning("Cannot prepare daily currency payment: " + ex.Message); return false; }
        }
        private bool CoinSnapshotMatches(ulong actor, decimal expected)
        {
            bool matches = AccountSnapshot.Matches(Path.Combine(Interface.Oxide.DataDirectory, "Economics.json"),
                new Dictionary<string, decimal> { [actor.ToString(CultureInfo.InvariantCulture)] = expected }, out long bytes);
            largestCoinSnapshot = Math.Max(largestCoinSnapshot, bytes); return matches;
        }
        private bool ConfirmCoinPayment(ulong actor, decimal expected)
        {
            try
            {
                if (!CoinBalance(actor, out decimal actual) || actual != expected) throw new Exception("Currency provider did not credit the complete reward.");
                Economics.Call("OnServerSave");
                if (!CoinSnapshotMatches(actor, expected)) throw new Exception("Currency snapshot does not confirm the credit.");
                return true;
            }
            catch (Exception ex)
            { coinStorageFailed = true; PrintError("Daily currency delivery requires review; later currency claims held: " + ex.Message); return false; }
        }
        private void TryDeliver(BasePlayer player, Claim claim)
        {
            if (!ready || player == null || claim == null || claim.PlayerId != player.userID || !player.IsConnected || player.IsNpc || claim.State != "pending") return;
            if (claim.Shortname.Length == 0)
            {
                if (!PrepareCoinPayment(player, claim, out decimal before, out decimal expected)) return;
                SetClaimState(claim, "delivering");
                if (!SaveData(player.userID)) return;
                object result = null;
                try { result = Economics.Call("Deposit", player.UserIDString, (double)claim.Amount); }
                catch (Exception ex) { PrintError("Economics deposit claim " + claim.Id + ": " + ex); }
                if (Equals(result, true) && ConfirmCoinPayment(player.userID, expected)) SetClaimState(claim, "paid");
                else if (Equals(result, false) && CoinBalance(player.userID, out decimal unchanged) && unchanged == before) SetClaimState(claim, "pending");
                if (!SaveData(player.userID)) return;
                if (claim.State == "pending") DeliveryNotice(player, "DeliveryUnavailable");
                if (claim.State == "delivering")
                { coinStorageFailed = true; DeliveryNotice(player, "NeedsReview"); PrintWarning("Unconfirmed Economics result for claim " + claim.Id); }
                return;
            }

            var definition = ItemManager.FindItemDefinition(claim.Shortname);
            if (definition == null) { DeliveryNotice(player, "DeliveryUnavailable"); PrintError("Unknown claim item " + claim.Shortname + " for " + claim.Id); return; }
            if (claim.Shortname == "supply.signal" && claim.HeliTier != "easy")
            { DeliveryNotice(player, "DeliveryUnavailable"); PrintError("Signal claim " + claim.Id + " has no valid HeliChallenge tier; kept pending."); return; }
            if (!string.IsNullOrEmpty(claim.HeliTier) && HeliChallenge == null)
            { DeliveryNotice(player, "HeliMissing"); return; }
            var main = player.inventory?.containerMain;
            int stackSize = Math.Max(1, definition.stackable);
            int needed = (int)(((long)claim.Amount + stackSize - 1) / stackSize);
            if (main == null || main.capacity - main.itemList.Count < needed)
            { DeliveryNotice(player, "InventoryFull"); return; }

            if (needed > 64) { DeliveryNotice(player, "DeliveryUnavailable"); PrintWarning("Claim " + claim.Id + " exceeds the per-delivery stack budget; retained pending."); return; }
            var items = new List<Item>();
            try
            {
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
                        DeliveryNotice(player, "DeliveryUnavailable");
                        PrintError("Unable to create item for claim " + claim.Id);
                        return;
                    }
                    items.Add(item);
                    left -= amount;
                }
                SetClaimState(claim, "delivering");
                if (!SaveData(player.userID)) { foreach (var item in items) item.Remove(); return; }
                int moved = 0;
                foreach (var item in items)
                { if (!item.MoveToContainer(main)) break; moved++; }
                for (int i = moved; i < items.Count; i++) items[i].Remove();
                if (moved == 0) SetClaimState(claim, "pending");
                else if (moved == items.Count) SetClaimState(claim, "paid");
                if (!SaveData(player.userID)) return;
                if (claim.State == "pending") DeliveryNotice(player, "InventoryFull");
                if (claim.State == "delivering")
                { DeliveryNotice(player, "NeedsReview"); PrintWarning("Partial item delivery for claim " + claim.Id); }
            }
            catch (Exception ex)
            {
                foreach (var item in items) if (item != null && item.parent == null) item.Remove();
                PrintError("Daily claim " + claim.Id + " native delivery interrupted: " + ex);
                DeliveryNotice(player, claim.State == "delivering" ? "NeedsReview" : "DeliveryUnavailable");
            }
        }

        private void DeliveryNotice(BasePlayer player, string key)
        {
            string current;
            if (!notices.TryGetValue(player.userID, out current) || current != Msg("NeedsReview", player))
                notices[player.userID] = Msg(key, player);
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
            if (dailyFromEvent.Contains(player.userID))
                Button(ui, root, English(player) ? "Events" : "活动", "dailyrewards.action events", "0.38 0.93", "0.51 0.99", "0.28 0.34 0.42 1");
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
            Label(ui, root, string.Format(Msg("Tickets", player), AvailableTickets(player.userID, now), expiry) +
                (PendingTickets(player.userID) > 0 ? (English(player) ? " · queued: " : " · 待激活：") + PendingTickets(player.userID) : ""), 13,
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
            claimCounts.TryGetValue(player.userID, out var counts);
            int pending = counts?.Pending ?? 0, review = counts?.Review ?? 0;
            Label(ui, root, string.Format(Msg("Claims", player), pending, review), 11, "0.04 0.03", "0.96 0.09");
            string message = "";
            if (!pendingView && !cycleView && !results.ContainsKey(player.userID))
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
            foreach (var claim in UnpaidClaims(player.userID).Take(8))
            {
                float top = 0.74f - shown * 0.07f;
                string state = Msg(claim.State == "pending" ? "Pending" : "Review", player);
                string line = RewardName(claim, player) + " × " + claim.Amount + "    " + state;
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
        { return latestDrawIndex.TryGetValue(id, out var claim) ? claim : null; }
        private string FixedClaimState(ulong id, string day, int minute, BasePlayer player)
        {
            string source = "playtime-" + minute + "-" + day;
            if (claimsBySource.TryGetValue(id, out var sources) && sources.TryGetValue(source, out var claims) && claims.Count > 0)
                return Msg(claims[0].State == "paid" ? "Paid" : claims[0].State == "pending" ? "Pending" : "Review", player);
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
                " eventVisible=" + (ready ? VisibleEvents(0, DateTime.UtcNow).Count : 0) +
                " eventClaims=" + (data?.EventClaims.Count ?? 0) + " coinStorageFailed=" + coinStorageFailed + " largestCoinSnapshot=" + largestCoinSnapshot + " queuedDeliveries=" + queuedDeliveries + " deliveryAttempts=" + deliveryAttempts + " maximumDeliveryMs=" + maximumDeliveryMs.ToString("F2", CultureInfo.InvariantCulture));
        }

        [ConsoleCommand("dailyrewards.claims")]
        private void ClaimsCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null || data == null) return;
            int count = 0;
            foreach (var pending in unpaidByPlayer.Values) foreach (var claim in pending)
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
            if (claimsById.TryGetValue(id, out var claim) && claim.State == "delivering")
            {
                string old = claim.State;
                SetClaimState(claim, arg.Args[1].ToString() == "paid" ? "paid" : "pending");
                if (!SaveData(claim.PlayerId)) { SetClaimState(claim, old); arg.ReplyWith("Save failed; no delivery attempted."); return; }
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
                ["CollectBusy"] = "Reward collection is busy. Try Collect again shortly.",
                ["PendingButton"] = "Pending", ["BackButton"] = "Back", ["PendingTitle"] = "Rewards waiting for delivery",
                ["LatestEight"] = "Showing the latest eight; Collect processes all pending rewards.",
                ["Claims"] = "Pending rewards: {0}     Needs staff review: {1}",
                ["Unavailable"] = "Daily rewards are unavailable. Contact an admin to check pending rewards.",
                ["OpenOnly"] = "Type /daily to open the panel; use its buttons for rewards.",
                ["AlreadySigned"] = "Already signed in today.", ["NotYet"] = "More active playtime is needed.",
                ["Signed"] = "Signed in. Your draw was added.", ["NoTickets"] = "No free draws available.",
                ["DrawResult"] = "{1} × {0}",
                ["LatestDraw"] = "Latest draw: {0} × {1}.", ["DrawBusy"] = "Draw is processing; check the result before drawing again.",
                ["ResultTitle"] = "Draw result", ["Acknowledge"] = "OK",
                ["NothingToCollect"] = "No pending rewards.", ["Collected"] = "Available rewards processed; see pending count.",
                ["DrawPending"] = "Reward pending. Open Pending to collect.",
                ["DeliveryUnavailable"] = "Reward delivery failed. Contact an admin; the reward remains pending.",
                ["EconomicsMissing"] = "Coins could not be delivered. They remain pending; try again later.",
                ["CoinLimit"] = "Coin balance limit would be exceeded. Spend some coins, then collect again.",
                ["HeliMissing"] = "The heli signal remains pending. Try collecting it later.",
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
                ["CollectBusy"] = "领奖繁忙，请稍后再点领取。",
                ["PendingButton"] = "待领", ["BackButton"] = "返回", ["PendingTitle"] = "待发放的奖励",
                ["LatestEight"] = "仅显示最近八笔；领取按钮会处理全部待领奖励。",
                ["Claims"] = "待领取：{0}    待管理员核对：{1}",
                ["Unavailable"] = "每日奖励暂不可用，请联系管理员核对待领奖励。",
                ["OpenOnly"] = "输入 /daily 打开面板，然后使用面板按钮。",
                ["AlreadySigned"] = "今天已经签到了。", ["NotYet"] = "有效在线时间还不够。",
                ["Signed"] = "签到成功，已增加抽奖次数。", ["NoTickets"] = "目前没有可用的免费抽奖次数。",
                ["DrawResult"] = "{1} × {0}",
                ["LatestDraw"] = "最近一次抽奖：{0} × {1}。", ["DrawBusy"] = "抽奖正在处理，请先查看结果。",
                ["ResultTitle"] = "抽奖结果", ["Acknowledge"] = "知道了",
                ["NothingToCollect"] = "没有待领奖励。", ["Collected"] = "已处理可领奖励，请查看待领数量。",
                ["DrawPending"] = "奖励待领，请到待领页领取。",
                ["DeliveryUnavailable"] = "奖励暂时无法发放，仍保留待领，请联系管理员。",
                ["EconomicsMissing"] = "猫币暂时无法发放，奖励保留待领，请稍后领取。",
                ["CoinLimit"] = "猫币余额将超上限，消费后再领取。",
                ["HeliMissing"] = "武直烟暂时无法发放，奖励保留待领，请稍后领取。",
                ["InventoryFull"] = "主物品栏空间不足，奖励保留待领。",
                ["NeedsReview"] = "发奖中断，须由管理员核对。",
                ["Reminder"] = "有可领的每日奖励，或抽奖次数即将到期。输入 /daily 查看面板。"
            };
            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");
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
    }
}
