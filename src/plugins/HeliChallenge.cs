using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("HeliChallenge", "OWALabuy", "0.2.13")]
    [Description("Player summoned PVE patrol helicopter challenges.")]
    public class HeliChallenge : RustPlugin
    {
        [PluginReference] private Plugin DomeEvent, MobileEventCombat, TankChallenge, OilRigCards, ZaoPills;
        private const string HeliPrefab = "assets/prefabs/npc/patrol helicopter/patrolhelicopter.prefab";
        private const string UsePermission = "helichallenge.use";
        private static readonly FieldInfo WeakspotsField = typeof(PatrolHelicopter).GetField("weakspots", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private sealed class LootEntry
        {
            [JsonProperty("Item shortname")] public string Shortname;
            [JsonProperty("Minimum amount")] public int Minimum = 1;
            [JsonProperty("Maximum amount")] public int Maximum = 1;
            [JsonProperty("Weight")] public int Weight = 1;
        }

        private sealed class TierSettings
        {
            [JsonProperty("Name in Chinese")] public string Chinese;
            [JsonProperty("Name in English")] public string English;
            [JsonProperty("Signal skin ID (not a Workshop skin)")] public ulong Skin;
            [JsonProperty("Body health")] public float Health;
            [JsonProperty("Main rotor health")] public float MainRotor;
            [JsonProperty("Tail rotor health")] public float TailRotor;
            [JsonProperty("Helicopter crates")] public int Crates;
            [JsonProperty("Custom items per crate (0 = vanilla loot)")] public int CustomItemsPerCrate;
            [JsonProperty("Custom crate loot pool")] public List<LootEntry> Loot = new List<LootEntry>();
        }

        private sealed class Settings
        {
            [JsonProperty("Allow player signals")] public bool Enabled = false;
            [JsonProperty("Require helichallenge.use permission")] public bool RequirePermission = true;
            [JsonProperty("Maximum active challenge helicopters")] public int MaxActive = 8;
            [JsonProperty("Cooldown per player per tier in seconds")] public int CooldownSeconds = 60;
            [JsonProperty("Retire unbeaten helicopter after seconds")] public int LifetimeSeconds = 3600;
            [JsonProperty("Approach distance in meters")] public float ApproachDistance = 280f;
            [JsonProperty("Approach height in meters")] public float ApproachHeight = 75f;
            [JsonProperty("Maximum horizontal distance from summoner in meters")] public float MaxOwnerDistance = 200f;
            [JsonProperty("Tiers")] public Dictionary<string, TierSettings> Tiers = new Dictionary<string, TierSettings>();
        }

        private sealed class Flight
        {
            public string Id;
            public string Tier;
            public ulong Owner;
            public ulong HeliId;
            public long Started;
            public bool Retiring;
            public bool Downed;
            public long DownedAt;
            public List<ulong> Looters = new List<ulong>();
        }

        private sealed class LootClaim
        {
            public string FlightId;
            public string Tier;
            public ulong Owner;
            public List<ulong> Looters = new List<ulong>();
            public bool Pending; // Legacy claims default to already available.
        }

        private sealed class StoredState
        {
            public string WipeId;
            public long Sequence;
            public bool CooldownReduced20260929;
            public bool CooldownReduced20261005;
            public Dictionary<ulong, Dictionary<string, long>> Cooldowns = new Dictionary<ulong, Dictionary<string, long>>();
            public List<Flight> Flights = new List<Flight>();
            public Dictionary<ulong, LootClaim> LootEntities = new Dictionary<ulong, LootClaim>();
        }

        private static StoredState NewHeliState(string wipe)
        {
            // A fresh world has no old cooldowns to migrate on the next reload.
            return new StoredState { WipeId = wipe, CooldownReduced20260929 = true, CooldownReduced20261005 = true };
        }

        private sealed class CrashWindow
        {
            public Flight Flight;
            public Vector3 Position;
            public float Expires;
            public int CratesLeft;
        }

        private Settings settings;
        private StoredState state;
        private readonly Dictionary<ulong, PatrolHelicopter> active = new Dictionary<ulong, PatrolHelicopter>();
        private readonly Dictionary<ulong, Vector3> anchors = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, Vector3> returnTargets = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, float> lastRedirects = new Dictionary<ulong, float>();
        private readonly List<CrashWindow> crashes = new List<CrashWindow>();
        private CrashWindow settlingCrash;
        private Harmony rocketHarmony;
        private const string RocketPatchId = "OWALabuy.HeliChallenge.RocketOwnership";
        private static PatrolHelicopter firingRocketOwner;
        private bool ready, stateStorageFailed, rewardsStopped;
        private RecordJournal lootJournal;
        private string StatePath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
        private readonly Dictionary<string, object> nativeLootBatch = new Dictionary<string, object>();

        protected override void LoadDefaultConfig()
        {
            settings = new Settings();
            settings.Tiers["easy"] = Tier("简单", "Easy", 78802410101UL, 10000, 750, 375, 4);
            settings.Tiers["medium"] = Tier("中等", "Medium", 78802410102UL, 20000, 1500, 750, 8);
            settings.Tiers["hard"] = Tier("困难", "Hard", 78802410103UL, 30000, 2250, 1125, 12);
            settings.Tiers["elite"] = Tier("精英", "Elite", 78802410104UL, 40000, 3000, 1500, 16);
            SaveConfig();
        }

        private static TierSettings Tier(string chinese, string english, ulong skin, float hp, float main, float tail, int crates)
        {
            return new TierSettings { Chinese = chinese, English = english, Skin = skin, Health = hp,
                MainRotor = main, TailRotor = tail, Crates = crates };
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>();
                if (settings == null || settings.MaxActive < 1 || settings.MaxActive > 64 ||
                    settings.CooldownSeconds < 0 || settings.LifetimeSeconds < 60 ||
                    settings.ApproachDistance < 100 || settings.ApproachHeight < 25 ||
                    settings.MaxOwnerDistance < 100 || settings.MaxOwnerDistance > 1000 ||
                    settings.Tiers == null || settings.Tiers.Count != 4 ||
                    !new[] { "easy", "medium", "hard", "elite" }.All(settings.Tiers.ContainsKey) ||
                    settings.Tiers.Values.Any(t => t == null || t.Skin == 0 || t.Health < 1 || t.MainRotor < 1 ||
                        t.TailRotor < 1 || t.Crates < 1 || t.Crates > 32 || t.CustomItemsPerCrate < 0 ||
                        t.CustomItemsPerCrate > 12 || t.Loot == null) ||
                    settings.Tiers.Values.Select(t => t.Skin).Distinct().Count() != 4)
                    throw new Exception("Invalid tier, signal, health, crate, lifetime or concurrency settings.");
            }
            catch (Exception ex)
            {
                PrintError("HeliChallenge config rejected; player signals disabled: " + ex.Message);
                settings = new Settings { Enabled = false };
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void Init()
        {
            RegisterMessages();
            permission.RegisterPermission(UsePermission, this);
            try
            {
                state = System.IO.File.Exists(StatePath) ? JsonConvert.DeserializeObject<StoredState>(System.IO.File.ReadAllText(StatePath)) : NewHeliState(null);
                ValidateHeliState();
                if (!string.IsNullOrEmpty(state.WipeId)) OpenLootJournal();
            }
            catch (Exception ex) { state = null; stateStorageFailed = true; PrintError("Challenge state unreadable; signals disabled: " + ex); return; }
            if (!state.CooldownReduced20260929 && settings.CooldownSeconds == 900)
            {
                foreach (var tiers in state.Cooldowns.Values)
                    foreach (var key in tiers.Keys.ToArray()) tiers[key] -= 2700;
                state.CooldownReduced20260929 = true;
                if (lootJournal == null) SaveState(); else CheckpointHeliState(true);
            }
            if (!state.CooldownReduced20261005 && settings.CooldownSeconds == 60)
            {
                foreach (var tiers in state.Cooldowns.Values)
                    foreach (var key in tiers.Keys.ToArray()) tiers[key] -= 840;
                state.CooldownReduced20261005 = true;
                if (lootJournal == null) SaveState(); else CheckpointHeliState(true);
            }
        }

        private void OnServerInitialized()
        {
            if (state == null || stateStorageFailed) return;
            if (state.WipeId != SaveRestore.WipeId)
            {
                state = NewHeliState(SaveRestore.WipeId);
                try { OpenLootJournal(); } catch (Exception ex) { stateStorageFailed = true; PrintError("New wipe state failed: " + ex.Message); return; }
                if (!SaveState()) return;
            }
            // A crash or restart must not leave a hostile helicopter running without its owner rules.
            foreach (var flight in state.Flights.ToArray())
            {
                var heli = BaseNetworkable.serverEntities.Find(new NetworkableId(flight.HeliId)) as PatrolHelicopter;
                if (heli != null && !heli.IsDestroyed)
                {
                    heli.maxCratesToSpawn = 0;
                    if (heli.GetComponent<PatrolHelicopterAI>() != null) heli.GetComponent<PatrolHelicopterAI>().Retire();
                    timer.Once(120f, () => { if (heli != null && !heli.IsDestroyed) heli.Kill(); });
                }
            }
            state.Flights.Clear();
            PruneLootEntities();
            foreach (var id in state.LootEntities.Keys)
                CoolChallengeDebris(BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as HelicopterDebris);
            PruneExpiredCooldowns();
            if (!SaveState() || !SealInterruptedHeliRewards()) return;
            if (!InstallRocketOwnershipPatch()) return;
            ready = true;
            timer.Every(5f, CheckFlights);
        }

        private void Unload()
        {
            ready = false; rewardsStopped = true; heliRewards.Clear(); heliRewardsQueued.Clear();
            RewardFrameBudget.CancelHeliRewardWait();
            rocketHarmony?.UnpatchAll(RocketPatchId);
            rocketHarmony = null;
            firingRocketOwner = null;
            if (state == null) return;
            foreach (var flight in state.Flights.ToArray())
            {
                var heli = BaseNetworkable.serverEntities.Find(new NetworkableId(flight.HeliId)) as PatrolHelicopter;
                if (heli == null || heli.IsDestroyed) continue;
                flight.Retiring = true;
                heli.maxCratesToSpawn = 0;
                heli.Kill(); // Hooks and protection disappear on unload, so no challenge heli may remain.
            }
            state.Flights.Clear();
            if (SaveState()) SealInterruptedHeliRewards();
        }

        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        private void ValidateHeliState()
        {
            if (state == null || state.Sequence < 0 || state.Cooldowns == null || state.Flights == null || state.LootEntities == null || state.Flights.Any(flight => flight == null) ||
                (string.IsNullOrEmpty(state.WipeId) && (state.Flights.Count > 0 || state.Cooldowns.Count > 0 || state.LootEntities.Count > 0)) ||
                state.Flights.Count > 64 || state.Cooldowns.Values.Any(value => value == null || value.Count > 4) || state.LootEntities.Any(pair => pair.Key == 0 || !ValidHeliClaim(pair.Value))) throw new InvalidOperationException("Invalid helicopter state.");
        }
        private bool ValidHeliClaim(LootClaim claim) => claim != null && !string.IsNullOrEmpty(claim.FlightId) && !string.IsNullOrEmpty(claim.Tier) && claim.Owner != 0 && claim.Looters != null && claim.Looters.Count > 0;
        private sealed class HeliCore
        {
            public string WipeId; public bool CooldownReduced20260929, CooldownReduced20261005;
            public List<Flight> Flights = new List<Flight>();
        }
        // BEGIN HELI COOLDOWN INDEX
        private sealed class CooldownDeadline { public ulong Owner; public string Tier; public long At; }
        private readonly SortedSet<CooldownDeadline> cooldownDeadlines = new SortedSet<CooldownDeadline>(Comparer<CooldownDeadline>.Create((a, b) =>
        { int order = a.At.CompareTo(b.At); if (order != 0) return order; order = a.Owner.CompareTo(b.Owner); return order != 0 ? order : StringComparer.Ordinal.Compare(a.Tier, b.Tier); }));
        private readonly Dictionary<ulong, List<CooldownDeadline>> cooldownDeadlineOwners = new Dictionary<ulong, List<CooldownDeadline>>();
        private void IndexHeliCooldown(ulong owner)
        {
            if (cooldownDeadlineOwners.TryGetValue(owner, out var previous)) foreach (var entry in previous) cooldownDeadlines.Remove(entry);
            cooldownDeadlineOwners.Remove(owner);
            if (!state.Cooldowns.TryGetValue(owner, out var tiers) || tiers.Count == 0) return;
            var entries = new List<CooldownDeadline>();
            foreach (var pair in tiers) { var entry = new CooldownDeadline { Owner = owner, Tier = pair.Key, At = pair.Value }; entries.Add(entry); cooldownDeadlines.Add(entry); }
            cooldownDeadlineOwners.Add(owner, entries);
        }
        private void PruneCooldownSlice()
        {
            if (stateStorageFailed || lootJournal == null) return;
            var values = new Dictionary<string, object>(); var owners = new HashSet<ulong>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int visited = 0; visited < 128 && cooldownDeadlines.Count > 0 && (visited == 0 || clock.Elapsed.TotalMilliseconds < 1d); visited++)
            {
                var entry = cooldownDeadlines.Min; if (entry.At > Now) break;
                cooldownDeadlines.Remove(entry); owners.Add(entry.Owner);
                if (state.Cooldowns.TryGetValue(entry.Owner, out var tiers) && tiers.TryGetValue(entry.Tier, out long current) && current == entry.At)
                { tiers.Remove(entry.Tier); if (tiers.Count == 0) state.Cooldowns.Remove(entry.Owner); }
                if (owners.Count == 32) break;
            }
            if (owners.Count == 0) return;
            foreach (ulong owner in owners)
            { IndexHeliCooldown(owner); values.Add("cooldown:" + owner.ToString(CultureInfo.InvariantCulture), state.Cooldowns.TryGetValue(owner, out var tiers) ? (object)tiers : null); }
            try { lootJournal.Append(values); }
            catch (Exception error) { stateStorageFailed = true; ready = false; PrintError("Cooldown expiry save failed: " + error.Message); }
        }
        // END HELI COOLDOWN INDEX
        private void OpenLootJournal()
        {
            lootJournal = new RecordJournal(System.IO.Path.Combine(Interface.Oxide.DataDirectory, Name + "/loot.journal"), state.WipeId, state.Sequence, (key, value) =>
            {
                if (key == "core")
                {
                    var core = value.ToObject<StoredState>();
                    if (core == null || core.WipeId != state.WipeId || core.Cooldowns == null || core.Flights == null || core.Flights.Any(flight => flight == null) || core.Cooldowns.Values.Any(cooldowns => cooldowns == null || cooldowns.Count > 4)) throw new InvalidOperationException("Invalid helicopter core delta.");
                    state.Cooldowns = core.Cooldowns; state.Flights = core.Flights;
                    state.CooldownReduced20260929 = core.CooldownReduced20260929; state.CooldownReduced20261005 = core.CooldownReduced20261005;
                    return;
                }
                if (key == "flight-core")
                {
                    var core = value.ToObject<HeliCore>();
                    if (core == null || core.WipeId != state.WipeId || core.Flights == null || core.Flights.Count > 64 || core.Flights.Any(flight => flight == null)) throw new InvalidOperationException("Invalid helicopter flight delta.");
                    state.Flights = core.Flights; state.CooldownReduced20260929 = core.CooldownReduced20260929; state.CooldownReduced20261005 = core.CooldownReduced20261005; return;
                }
                if (key.StartsWith("cooldown:", StringComparison.Ordinal))
                {
                    if (!ulong.TryParse(key.Substring(9), out ulong owner) || owner == 0) throw new InvalidOperationException("Invalid helicopter cooldown owner.");
                    if (value.Type == Newtonsoft.Json.Linq.JTokenType.Null) state.Cooldowns.Remove(owner);
                    else { var tiers = value.ToObject<Dictionary<string, long>>(); if (tiers == null || tiers.Count > 4) throw new InvalidOperationException("Invalid helicopter cooldown delta."); state.Cooldowns[owner] = tiers; }
                    return;
                }
                ulong id; if (!ulong.TryParse(key, out id) || id == 0) throw new InvalidOperationException("Invalid helicopter claim identity.");
                if (value.Type == Newtonsoft.Json.Linq.JTokenType.Null) { state.LootEntities.Remove(id); return; }
                var claim = value.ToObject<LootClaim>();
                if (!ValidHeliClaim(claim)) throw new InvalidOperationException("Invalid helicopter claim delta.");
                state.LootEntities[id] = claim;
            });
            PruneExpiredCooldowns();
            lootJournal.Checkpoint(WriteHeliSnapshot, true);
        }
        private void WriteHeliSnapshot(long sequence)
        {
            state.Sequence = sequence;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StatePath));
            string temporary = StatePath + ".new";
            using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None))
            using (var writer = new System.IO.StreamWriter(stream))
            { writer.Write(JsonConvert.SerializeObject(state)); writer.Flush(); stream.Flush(true); }
            if (System.IO.File.Exists(StatePath)) System.IO.File.Replace(temporary, StatePath, null); else System.IO.File.Move(temporary, StatePath);
        }
        private void PruneExpiredCooldowns()
        {
            long now = Now; cooldownDeadlines.Clear(); cooldownDeadlineOwners.Clear();
            foreach (var entry in state.Cooldowns.ToArray())
            {
                foreach (string tier in entry.Value.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray()) entry.Value.Remove(tier);
                if (entry.Value.Count == 0) state.Cooldowns.Remove(entry.Key); else IndexHeliCooldown(entry.Key);
            }
        }
        private bool SaveState(ulong actor = 0)
        {
            if (state == null || stateStorageFailed) return false;
            try
            {
                if (lootJournal == null) WriteHeliSnapshot(0);
                else
                {
                    var values = new Dictionary<string, object> { ["flight-core"] = new HeliCore { WipeId = state.WipeId, Flights = state.Flights,
                        CooldownReduced20260929 = state.CooldownReduced20260929, CooldownReduced20261005 = state.CooldownReduced20261005 } };
                    if (actor != 0)
                    {
                        IndexHeliCooldown(actor);
                        values.Add("cooldown:" + actor.ToString(CultureInfo.InvariantCulture), state.Cooldowns.TryGetValue(actor, out var tiers) ? (object)tiers : null);
                    }
                    lootJournal.Append(values);
                }
                return true;
            }
            catch (Exception ex) { stateStorageFailed = true; PrintError("Cannot save challenge state: " + ex); ready = false; return false; }
        }
        private bool SaveHeliClaim(ulong id, LootClaim claim)
        {
            if (stateStorageFailed || lootJournal == null) return false;
            string key = id.ToString(CultureInfo.InvariantCulture);
            if (settlingCrash != null)
            {
                if (nativeLootBatch.Count >= 512 && !nativeLootBatch.ContainsKey(key)) { stateStorageFailed = true; ready = false; PrintError("Helicopter reward batch capacity exceeded."); return false; }
                nativeLootBatch[key] = claim; return true;
            }
            try { lootJournal.Append(key, claim); return true; }
            catch (Exception ex) { stateStorageFailed = true; ready = false; PrintError("Helicopter reward ownership write failed: " + ex.Message); return false; }
        }
        private void CommitHeliLootBatch()
        {
            if (settlingCrash != null || nativeLootBatch.Count == 0) return;
            try { if (!stateStorageFailed) lootJournal.Append(nativeLootBatch); }
            catch (Exception ex) { stateStorageFailed = true; ready = false; PrintError("Helicopter reward batch write failed: " + ex.Message); }
            finally { nativeLootBatch.Clear(); }
        }
        private bool CheckpointHeliState(bool force = false)
        {
            if (state == null || stateStorageFailed || lootJournal == null) return false;
            try { lootJournal.Checkpoint(WriteHeliSnapshot, force); return true; }
            catch (Exception ex) { stateStorageFailed = true; ready = false; PrintError("Helicopter checkpoint failed: " + ex.Message); return false; }
        }
        private bool SealInterruptedHeliRewards()
        {
            var interrupted = state.LootEntities.Where(entry => entry.Value.Pending).ToArray();
            foreach (var entry in interrupted) entry.Value.Pending = false;
            if (!CheckpointHeliState(true)) return false;
            foreach (var entry in interrupted)
            {
                var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(entry.Key)) as BaseEntity;
                if (entity != null && entity.OwnerID == entry.Value.Owner) ExtinguishChallengeCrate(entity);
            }
            return true; // Existing loot only. No custom reroll or optional reward replay.
        }
        private void OnServerSave() { if (lootJournal != null && lootJournal.Bytes >= 4L * 1024 * 1024) CheckpointHeliState(); }
        private void PruneLootEntities()
        {
            foreach (var id in state.LootEntities.Keys.ToArray())
                if (BaseNetworkable.serverEntities.Find(new NetworkableId(id)) == null) state.LootEntities.Remove(id);
        }

        [ChatCommand("heli")]
        private void HeliCommand(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            if (!ready || !settings.Enabled) { Say(player, "Unavailable"); return; }
            var rows = new List<string>();
            foreach (var key in new[] { "easy", "medium", "hard", "elite" })
            {
                var tier = settings.Tiers[key];
                long until = CooldownUntil(player.userID, key);
                rows.Add(TierName(player, tier) + ": " + (until > Now ? string.Format(Text(player, "Cooldown"), until - Now) : Text(player, "Ready")));
            }
            Say(player, "Status", string.Join(" | ", rows), state.Flights.Count, settings.MaxActive);
        }

        [ConsoleCommand("helichallenge.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg)) return;
            arg.ReplyWith($"ready={ready} enabled={settings.Enabled} active={state?.Flights.Count ?? 0}/{settings.MaxActive} trackedLoot={state?.LootEntities.Count ?? 0} queuedLoot={heliRewards.Count} storageFailed={stateStorageFailed} journalSequence={lootJournal?.Sequence ?? 0}");
        }

        [ConsoleCommand("helichallenge.give")]
        private void Give(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg)) return;
            ulong id;
            int count;
            string key = arg.GetString(1, "").ToLowerInvariant();
            if (!ulong.TryParse(arg.GetString(0, ""), out id) || !settings.Tiers.ContainsKey(key) ||
                !int.TryParse(arg.GetString(2, "1"), out count) || count < 1 || count > 20)
            { arg.ReplyWith("Usage: helichallenge.give <online SteamID> <easy|medium|hard|elite> <1-20>"); return; }
            var player = BasePlayer.FindByID(id);
            if (player == null || !player.IsConnected) { arg.ReplyWith("Player must be online."); return; }
            int granted = 0;
            for (int i = 0; i < count; i++) if (GiveSignal(player, key)) granted++;
            arg.ReplyWith("Granted " + granted + "/" + count + " " + key + " signals to " + player.displayName + ".");
        }

        [ChatCommand("heligive")]
        private void GiveChat(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsAdmin) return;
            int count;
            string key = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            if (!settings.Tiers.ContainsKey(key) || args.Length > 1 &&
                (!int.TryParse(args[1], out count) || count < 1 || count > 20) || args.Length > 2)
            {
                Say(player, "GiveUsage");
                return;
            }
            count = args.Length > 1 ? int.Parse(args[1]) : 1;
            int granted = 0;
            for (int i = 0; i < count; i++) if (GiveSignal(player, key)) granted++;
            Say(player, "Given", granted, count, TierName(player, settings.Tiers[key]));
        }

        private static bool IsAdmin(ConsoleSystem.Arg arg) => arg.Connection == null || arg.Connection.authLevel >= 2;

        // Economics and loot work can call this API; neither price nor drop rate is set here.
        private Item CreateSignal(string tierKey)
        {
            TierSettings tier;
            if (settings == null || !settings.Tiers.TryGetValue(tierKey, out tier)) return null;
            var item = ItemManager.CreateByName("supply.signal", 1, tier.Skin);
            if (item != null) item.name = "Heli Signal - " + tier.English;
            return item;
        }

        private bool GiveSignal(BasePlayer player, string tierKey)
        {
            var item = CreateSignal(tierKey);
            if (item == null) { PrintError("Cannot create signal for tier " + tierKey); return false; }
            if (!player.inventory.GiveItem(item)) item.Drop(player.transform.position + Vector3.up, Vector3.zero);
            return true;
        }

        private void OnExplosiveThrown(BasePlayer player, BaseEntity entity) => HandleSignal(player, entity);
        private void OnExplosiveDropped(BasePlayer player, BaseEntity entity) => HandleSignal(player, entity);

        private void HandleSignal(BasePlayer player, BaseEntity entity)
        {
            var signal = entity as SupplySignal;
            if (player == null || signal == null || settings == null) return;
            var pair = settings.Tiers.FirstOrDefault(t => t.Value.Skin == signal.skinID);
            if (pair.Key == null) return; // Vanilla supply signals remain vanilla.
            string key = pair.Key;
            signal.Kill(); // Suppress the ordinary airdrop associated with this signal.
            string reason;
            if (!CanSummon(player, key, out reason))
            {
                GiveSignal(player, key);
                Say(player, "SummonRejected", reason == "ReasonCooldown" ? string.Format(Text(player, "Cooldown"), Math.Max(0, CooldownUntil(player.userID, key) - Now)) : Text(player, reason));
                return;
            }
            if (!Summon(player, key))
            {
                GiveSignal(player, key);
                Say(player, "SpawnFailed");
            }
        }

        private bool CanSummon(BasePlayer player, string key, out string reason)
        {
            reason = null;
            if (!ready || !settings.Enabled) reason = "ReasonClosed";
            else if (settings.RequirePermission && !permission.UserHasPermission(player.UserIDString, UsePermission)) reason = "ReasonPermission";
            else if (!player.IsConnected || player.IsDead()) reason = "ReasonUnavailable";
            else if (state.Flights.Count >= settings.MaxActive) reason = "ReasonServerLimit";
            else if (state.Flights.Any(f => f.Owner == player.userID && f.Tier == key)) reason = "ReasonTierActive";
            else if (CooldownUntil(player.userID, key) > Now) reason = "ReasonCooldown";
            else if (player.InSafeZone()) reason = "ReasonSafeZone";
            return reason == null;
        }

        private long CooldownUntil(ulong owner, string key)
        {
            Dictionary<string, long> tiers;
            long until;
            return state.Cooldowns.TryGetValue(owner, out tiers) && tiers.TryGetValue(key, out until) ? until : 0;
        }

        private bool Summon(BasePlayer player, string key)
        {
            var tier = settings.Tiers[key];
            Vector3 origin = player.transform.position;
            Vector3 direction = new Vector3(1f, 0f, 1f).normalized;
            float approach = Mathf.Min(settings.ApproachDistance, settings.MaxOwnerDistance * 0.9f);
            Vector3 spawn = origin + direction * approach + Vector3.up * settings.ApproachHeight;
            var heli = GameManager.server.CreateEntity(HeliPrefab, spawn, Quaternion.identity, true) as PatrolHelicopter;
            if (heli == null) { PrintError("Patrol heli prefab not found."); return false; }
            try
            {
                heli.OwnerID = player.userID;
                heli.maxCratesToSpawn = tier.Crates;
                heli.Spawn();
                if (heli.IsDestroyed || heli.net == null || heli.GetComponent<PatrolHelicopterAI>() == null) throw new Exception("Helicopter did not initialize.");
                heli.InitializeHealth(tier.Health, tier.Health);
                if (!SetWeakspots(heli, tier)) throw new Exception("Rotor weakspots unavailable.");
                heli.GetComponent<PatrolHelicopterAI>().SetInitialDestination(origin, 60f);
                var members = CurrentTeam(player.userID).ToList();
                var flight = new Flight { Id = Guid.NewGuid().ToString("N"), Owner = player.userID,
                    Tier = key, HeliId = heli.net.ID.Value, Started = Now, Looters = members };
                state.Flights.Add(flight);
                Dictionary<string, long> cooldowns;
                if (!state.Cooldowns.TryGetValue(player.userID, out cooldowns))
                    state.Cooldowns[player.userID] = cooldowns = new Dictionary<string, long>();
                cooldowns[key] = Now + settings.CooldownSeconds;
                if (!SaveState(player.userID)) throw new Exception("State could not be saved.");
                active[flight.HeliId] = heli;
                anchors[flight.HeliId] = origin;
                Say(player, "Summoned", TierName(player, tier), tier.Crates);
                return true;
            }
            catch (Exception ex)
            {
                PrintError("Heli summon rolled back: " + ex);
                heli.maxCratesToSpawn = 0;
                if (!heli.IsDestroyed) heli.Kill();
                state.Flights.RemoveAll(f => f.HeliId == (heli.net == null ? 0UL : heli.net.ID.Value));
                Dictionary<string, long> cooldowns;
                if (state.Cooldowns.TryGetValue(player.userID, out cooldowns)) { cooldowns.Remove(key); if (cooldowns.Count == 0) state.Cooldowns.Remove(player.userID); }
                SaveState(player.userID);
                return false;
            }
        }

        private static bool SetWeakspots(PatrolHelicopter heli, TierSettings tier)
        {
            if (WeakspotsField == null) return false;
            var spots = WeakspotsField.GetValue(heli) as Array;
            if (spots == null || spots.Length < 2) return false;
            for (int i = 0; i < spots.Length; i++)
            {
                var spot = spots.GetValue(i);
                if (spot == null) continue;
                var type = spot.GetType();
                var names = type.GetField("bonenames")?.GetValue(spot) as string[];
                string bones = names == null ? "" : string.Join(" ", names).ToLowerInvariant();
                float value = bones.Contains("tail") ? tier.TailRotor : bones.Contains("main") || i == 0 ? tier.MainRotor : tier.TailRotor;
                type.GetField("maxHealth")?.SetValue(spot, value);
                type.GetField("health")?.SetValue(spot, value);
            }
            return true;
        }

        private static IEnumerable<ulong> CurrentTeam(ulong owner)
        {
            yield return owner;
            var team = RelationshipManager.ServerInstance.FindPlayersTeam(owner);
            if (team == null) yield break;
            foreach (var id in team.members) if (id != owner) yield return id;
        }

        private static bool IsCurrentMember(Flight flight, ulong userId)
        {
            return userId == flight.Owner || CurrentTeam(flight.Owner).Contains(userId);
        }

        private Flight FlightFor(PatrolHelicopter heli)
        {
            if (heli == null || heli.net == null || state == null) return null;
            ulong id = heli.net.ID.Value;
            return state.Flights.FirstOrDefault(f => f.HeliId == id);
        }

        private Flight FlightFor(PatrolHelicopterAI ai) => ai == null ? null : FlightFor(ai.helicopterBase);

        private object CanHelicopterTarget(PatrolHelicopterAI ai, BasePlayer player)
        {
            var flight = FlightFor(ai);
            if (flight == null) return null;
            return !flight.Retiring && player != null && IsCurrentMember(flight, player.userID) ? null : (object)false;
        }

        private object CanHelicopterStrafeTarget(PatrolHelicopterAI ai, BasePlayer player) => CanHelicopterTarget(ai, player);

        private object OnHelicopterTarget(HelicopterTurret turret, BasePlayer player)
        {
            if (turret == null) return null;
            var flight = state.Flights.FirstOrDefault(f =>
            {
                PatrolHelicopter heli;
                return active.TryGetValue(f.HeliId, out heli) && heli != null && heli.GetComponent<PatrolHelicopterAI>() != null &&
                    (heli.GetComponent<PatrolHelicopterAI>().leftGun == turret || heli.GetComponent<PatrolHelicopterAI>().rightGun == turret);
            });
            if (flight == null) return null;
            return !flight.Retiring && player != null && IsCurrentMember(flight, player.userID) ? null : (object)true;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (victim == null || hit == null || state == null) return null;
            var heli = victim as PatrolHelicopter;
            if (heli != null)
            {
                var flight = FlightFor(heli);
                if (flight == null) return null;
                // Once settlement starts, further hits must not produce another death.
                if (flight.Downed) return CancelDamage(hit);
                var attacker = hit.InitiatorPlayer;
                if (!flight.Retiring && attacker != null && IsCurrentMember(flight, attacker.userID)) return null;
                return CancelDamage(hit);
            }
            var claim = ClaimFor(victim);
            if (claim != null)
            {
                var attacker = hit.InitiatorPlayer;
                if (attacker == null || !claim.Looters.Contains(attacker.userID)) return CancelDamage(hit);
            }
            var source = SourceFlight(hit);
            if (source == null)
            {
                // Only the registered monument event may claim its own damage.
                // It remains responsible for the fixed roster, zone and property rules.
                if (DomeEventFlag("OwnsDamage", hit) || MobileEventCombatFlag("OwnsDamage", hit) || TankChallengeFlag("OwnsDamage", hit)) return null;
                if ((victim is BasePlayer || victim is BuildingBlock || victim is DecayEntity) && IsHeliDamage(hit))
                    return CancelDamage(hit); // Unknown heli rocket ownership fails closed.
                return null;
            }
            if (source.Retiring) return CancelDamage(hit);
            var playerVictim = victim as BasePlayer;
            if (playerVictim != null)
                return IsCurrentMember(source, playerVictim.userID) ? null : CancelDamage(hit);
            var block = victim as BuildingBlock;
            if (block != null)
                return MayDamageBlock(source, block) ? null : CancelDamage(hit);
            return CancelDamage(hit); // Doors, storage, vehicles, animals and unrelated property stay protected.
        }

        private static object CancelDamage(HitInfo hit)
        {
            hit.damageTypes.Clear();
            hit.DidHit = false;
            hit.DoHitEffects = false;
            return false;
        }

        private bool TankChallengeFlag(string method, params object[] args)
        {
            if (TankChallenge == null || !TankChallenge.IsLoaded) return false;
            try { return TankChallenge.Call(method, args) is bool result && result; }
            catch { return false; }
        }

        private bool DomeEventFlag(string method, params object[] args)
        {
            if (DomeEvent == null || !DomeEvent.IsLoaded) return false;
            try { return DomeEvent.Call(method, args) is bool result && result; }
            catch { return false; } // An unavailable adapter must not allow unknown damage.
        }

        private bool MobileEventCombatFlag(string method, params object[] args)
        {
            if (MobileEventCombat == null || !MobileEventCombat.IsLoaded) return false;
            try { return MobileEventCombat.Call(method, args) is bool result && result; }
            catch { return false; }
        }

        private bool IsSpawningRewards() => settlingCrash != null;

        private bool IsRewardReady() => ready && settings != null && settings.Enabled && state != null && settings.Tiers != null &&
            new[] { "easy", "medium", "hard", "elite" }.All(key => settings.Tiers.TryGetValue(key, out var tier) && tier != null && tier.Skin != 0);

        private static bool MayDamageBlock(Flight flight, BuildingBlock block)
        {
            if (block.OwnerID == 0 || !IsCurrentMember(flight, block.OwnerID)) return false;
            var tc = block.GetBuildingPrivilege();
            if (tc == null) return false;
            return tc.authorizedPlayers.Contains(block.OwnerID);
        }

        private bool InstallRocketOwnershipPatch()
        {
            try
            {
                var target = AccessTools.Method(typeof(PatrolHelicopterAI), "FireRocket", new[] { typeof(Vector3) });
                if (target == null) throw new MissingMethodException("PatrolHelicopterAI.FireRocket(Vector3)");
                rocketHarmony = new Harmony(RocketPatchId);
                rocketHarmony.Patch(target,
                    prefix: new HarmonyMethod(typeof(HeliChallenge), nameof(BeginRocketOwnership)),
                    finalizer: new HarmonyMethod(typeof(HeliChallenge), nameof(EndRocketOwnership)));
                return true;
            }
            catch (Exception ex)
            {
                rocketHarmony?.UnpatchAll(RocketPatchId);
                rocketHarmony = null;
                PrintError("Rocket ownership patch failed; challenges disabled: " + ex);
                return false;
            }
        }

        // FireRocket spawns its projectile synchronously without a creator. Capture
        // the exact emitter, including nested calls; never infer it from proximity.
        private static void BeginRocketOwnership(PatrolHelicopterAI __instance, out PatrolHelicopter __state)
        {
            __state = firingRocketOwner;
            firingRocketOwner = __instance == null ? null : __instance.helicopterBase;
        }

        private static void EndRocketOwnership(PatrolHelicopter __state)
        {
            firingRocketOwner = __state; // Harmony finalizer also runs on exceptions.
        }

        private void AssignRocketOwner(BaseEntity entity)
        {
            if (!(entity is TimedExplosive) || firingRocketOwner == null) return;
            if (entity.ShortPrefabName != "rocket_heli" && entity.ShortPrefabName != "rocket_heli_napalm") return;
            var flight = FlightFor(firingRocketOwner);
            if (flight == null) return;
            // TimedExplosive uses creatorEntity as the explosion's HitInfo.Initiator.
            entity.creatorEntity = firingRocketOwner;
        }

        private Flight SourceFlight(HitInfo hit)
        {
            BaseEntity source = hit.Initiator;
            for (int depth = 0; depth < 5 && source != null; depth++)
            {
                var heli = source as PatrolHelicopter;
                if (heli != null) return FlightFor(heli);
                if (source.creatorEntity == source) break;
                source = source.creatorEntity;
            }
            return null;
        }

        private static bool IsHeliDamage(HitInfo hit)
        {
            var source = hit.Initiator;
            string name = source == null ? "" : source.ShortPrefabName;
            if (hit.WeaponPrefab != null) name += " " + hit.WeaponPrefab.ShortPrefabName;
            name = name.ToLowerInvariant();
            return name.Contains("rocket_heli") || name.Contains("napalm") ||
                   name.Contains("oilfireballsmall") || name.Contains("heli_bullet") || source is PatrolHelicopter;
        }

        // BEGIN HELI FLIGHT SWEEP
        private Flight[] flightSweep;
        private int flightSweepIndex, flightSweepFrame = -1;
        private bool flightSweepScheduled;
        private void CheckFlights()
        {
            if (!ready || state == null || flightSweep != null) return;
            flightSweep = state.Flights.ToArray(); flightSweepIndex = 0;
            ScheduleFlightSweep();
        }
        private void ScheduleFlightSweep()
        {
            if (!ready || rewardsStopped || flightSweepScheduled || flightSweep == null) return;
            flightSweepScheduled = true; timer.Once(.02f, ContinueFlightSweep);
        }
        private void ContinueFlightSweep()
        {
            flightSweepScheduled = false;
            if (!ready || rewardsStopped || stateStorageFailed) { flightSweep = null; return; }
            if (flightSweepFrame == Time.frameCount || !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleFlightSweep(); return; }
            flightSweepFrame = Time.frameCount;
            if (flightSweepIndex < flightSweep.Length)
            {
                var flight = flightSweep[flightSweepIndex++];
                if (state.Flights.Contains(flight) && !flight.Retiring && !flight.Downed)
                {
                    if (Now - flight.Started >= settings.LifetimeSeconds) { Retire(flight); SaveState(); }
                    else KeepNearOwner(flight);
                }
            }
            else
            {
                PruneCooldownSlice();
                if (!stateStorageFailed && cooldownDeadlines.Count > 0 && cooldownDeadlines.Min.At <= Now) { ScheduleFlightSweep(); return; }
                crashes.RemoveAll(c => Time.realtimeSinceStartup > c.Expires);
                flightSweep = null; return;
            }
            ScheduleFlightSweep();
        }
        // END HELI FLIGHT SWEEP

        private void KeepNearOwner(Flight flight)
        {
            PatrolHelicopter heli;
            if (!active.TryGetValue(flight.HeliId, out heli) || heli == null || heli.IsDestroyed) return;
            var ai = heli.GetComponent<PatrolHelicopterAI>(); if (ai == null) return;
            var owner = BasePlayer.FindByID(flight.Owner);
            Vector3 anchor;
            if (owner != null && owner.IsConnected && !owner.IsDead() && !owner.InSafeZone())
            {
                anchor = owner.transform.position;
                anchors[flight.HeliId] = anchor; // A respawn at another home moves the fight there.
            }
            else if (!anchors.TryGetValue(flight.HeliId, out anchor)) return;

            Vector3 offset = heli.transform.position - anchor;
            offset.y = 0f;
            if (offset.sqrMagnitude <= settings.MaxOwnerDistance * settings.MaxOwnerDistance)
            {
                returnTargets.Remove(flight.HeliId);
                return;
            }
            Vector3 target = anchor + offset.normalized * (settings.MaxOwnerDistance * 0.6f);
            target.y = anchor.y + settings.ApproachHeight;
            Vector3 previous;
            float last;
            if (returnTargets.TryGetValue(flight.HeliId, out previous) &&
                lastRedirects.TryGetValue(flight.HeliId, out last) &&
                Time.realtimeSinceStartup - last < 15f && Vector3.Distance(previous, target) < 40f)
                return;
            ai.ExitCurrentState();
            ai.State_Move_Enter(target);
            returnTargets[flight.HeliId] = target;
            lastRedirects[flight.HeliId] = Time.realtimeSinceStartup;
        }

        private void Retire(Flight flight)
        {
            flight.Retiring = true;
            PatrolHelicopter heli;
            if (!active.TryGetValue(flight.HeliId, out heli) || heli == null || heli.IsDestroyed)
                heli = BaseNetworkable.serverEntities.Find(new NetworkableId(flight.HeliId)) as PatrolHelicopter;
            if (heli == null || heli.IsDestroyed)
            {
                state.Flights.Remove(flight);
                active.Remove(flight.HeliId);
                anchors.Remove(flight.HeliId);
                returnTargets.Remove(flight.HeliId);
                lastRedirects.Remove(flight.HeliId);
                return;
            }
            heli.maxCratesToSpawn = 0;
            if (heli.GetComponent<PatrolHelicopterAI>() != null) heli.GetComponent<PatrolHelicopterAI>().Retire();
            timer.Once(120f, () => { if (heli != null && !heli.IsDestroyed) heli.Kill(); });
        }

        private object OnPatrolHelicopterKill(PatrolHelicopter heli, HitInfo info)
        {
            var flight = FlightFor(heli);
            if (flight == null) return null;
            // This hook runs before vanilla Hurt reaches the usual damage hooks.
            var attacker = info == null ? null : info.InitiatorPlayer;
            if (flight.Retiring || flight.Downed || attacker == null || !IsCurrentMember(flight, attacker.userID))
                return true;

            flight.Downed = true;
            flight.DownedAt = Now;
            RegisterCrash(flight, heli.transform.position);
            if (!SaveState()) { Retire(flight); return true; }
            // Die bypasses Hurt/CriticalDamage and runs vanilla OnDied exactly once:
            // explosion, harvestable gibs, physical crates, then removal of the helicopter.
            // Return non-null so vanilla cannot resume Hurt on the removed entity.
            var crash = crashes.First(c => c.Flight.Id == flight.Id);
            var previous = settlingCrash;
            settlingCrash = crash;
            try
            {
                heli.Die(info);
                int expected = settings.Tiers[flight.Tier].Crates;
                Puts($"Settled {flight.Tier} helicopter challenge: tracked {expected - crash.CratesLeft}/{expected} crates.");
                if (crash.CratesLeft != 0) PrintError("Helicopter crate count mismatch; inspect before issuing compensation.");
            }
            finally { settlingCrash = previous; CommitHeliLootBatch(); }
            return true;
        }

        private void RegisterCrash(Flight flight, Vector3 position)
        {
            if (flight.Retiring || crashes.Any(c => c.Flight.Id == flight.Id)) return;
            crashes.Add(new CrashWindow { Flight = flight, Position = position,
                Expires = Time.realtimeSinceStartup + 30f, CratesLeft = settings.Tiers[flight.Tier].Crates });
        }

        private void OnEntityDeath(PatrolHelicopter heli, HitInfo info)
        {
            var flight = FlightFor(heli);
            if (flight == null) return;
            if (!flight.Retiring) RegisterCrash(flight, heli.transform.position);
            else heli.maxCratesToSpawn = 0;
            state.Flights.Remove(flight);
            active.Remove(flight.HeliId);
            anchors.Remove(flight.HeliId);
            returnTargets.Remove(flight.HeliId);
            lastRedirects.Remove(flight.HeliId);
            SaveState();
        }

        private void OnEntityKill(PatrolHelicopter heli)
        {
            var flight = FlightFor(heli);
            if (flight == null) return;
            if (flight.Downed && !flight.Retiring) RegisterCrash(flight, heli.transform.position);
            state.Flights.Remove(flight);
            active.Remove(flight.HeliId);
            anchors.Remove(flight.HeliId);
            returnTargets.Remove(flight.HeliId);
            lastRedirects.Remove(flight.HeliId);
            SaveState();
        }

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (entity == null || state == null) return;
            AssignRocketOwner(entity);
            if (crashes.Count == 0 || entity.net == null) return;
            bool isCrate = entity is LootContainer && entity.ShortPrefabName.Contains("heli_crate");
            bool isDebris = entity is HelicopterDebris;
            if (!isCrate && !isDebris) return;
            // DomeEvent brackets its synchronous Die/drop creation. Never assign
            // its boxes or gibs to a nearby player-summoned helicopter crash.
            if (TankChallengeFlag("IsSpawningRewards") || TankChallengeFlag("OwnsEntity", entity) || DomeEventFlag("IsSpawningRewards") || MobileEventCombatFlag("IsSpawningRewards") || MobileEventCombatFlag("OwnsEntity", entity)) return;
            var crash = settlingCrash;
            if (crash == null)
            {
                float nearest = float.MaxValue; var position = entity.transform.position;
                foreach (var candidate in crashes)
                {
                    if (candidate.Expires < Time.realtimeSinceStartup || isCrate && candidate.CratesLeft <= 0) continue;
                    float distance = Vector3.SqrMagnitude(candidate.Position - position);
                    if (distance < nearest) { nearest = distance; crash = candidate; }
                }
            }
            if (crash == null || Vector3.Distance(crash.Position, entity.transform.position) > 110f) return;
            if (isCrate && crash.CratesLeft <= 0) return;
            if (isCrate) crash.CratesLeft--;
            var claim = new LootClaim { FlightId = crash.Flight.Id, Tier = crash.Flight.Tier,
                Owner = crash.Flight.Owner, Looters = crash.Flight.Looters.ToList(), Pending = isCrate };
            entity.OwnerID = claim.Owner;
            state.LootEntities[entity.net.ID.Value] = claim;
            if (!SaveHeliClaim(entity.net.ID.Value, claim)) return;
            if (isDebris) NextTick(() => CoolChallengeDebris(entity as HelicopterDebris));
            if (isCrate)
                timer.Once(0.2f, () => QueueHeliReward(entity as LootContainer, claim));
        }
        private sealed class HeliRewardWork { public LootContainer Crate; public LootClaim Claim; }
        private readonly Queue<HeliRewardWork> heliRewards = new Queue<HeliRewardWork>();
        private readonly HashSet<ulong> heliRewardsQueued = new HashSet<ulong>();
        private bool heliRewardScheduled;
        private int heliRewardFrame = -1, heliRewardProcessed, heliRewardBudgetDenials;
        private double heliRewardMaxSliceMs, heliRewardWorkMs, heliRewardLastEndMs, heliRewardMaxWaitMs;
        private readonly System.Diagnostics.Stopwatch heliRewardClock = new System.Diagnostics.Stopwatch();
        private void QueueHeliReward(LootContainer crate, LootClaim claim)
        {
            if (rewardsStopped || stateStorageFailed || crate == null || crate.IsDestroyed || crate.net == null || !claim.Pending || crate.OwnerID != claim.Owner || !ReferenceEquals(ClaimFor(crate), claim)) return;
            if (heliRewardsQueued.Contains(crate.net.ID.Value)) return;
            if (heliRewards.Count >= 512) { stateStorageFailed = true; ready = false; PrintError("Helicopter reward queue capacity exceeded."); return; }
            heliRewardsQueued.Add(crate.net.ID.Value); heliRewards.Enqueue(new HeliRewardWork { Crate = crate, Claim = claim });
            if (!heliRewardScheduled)
            {
                heliRewardScheduled = true;
                heliRewardProcessed = heliRewardBudgetDenials = 0;
                heliRewardMaxSliceMs = heliRewardWorkMs = heliRewardLastEndMs = heliRewardMaxWaitMs = 0;
                heliRewardClock.Restart();
                timer.Once(0.01f, ContinueHeliRewards);
            }
        }
        private void ContinueHeliRewards()
        {
            if (rewardsStopped || stateStorageFailed || !ready)
            {
                heliRewards.Clear(); heliRewardsQueued.Clear(); heliRewardScheduled = false;
                RewardFrameBudget.CancelHeliRewardWait();
                return;
            }
            if (heliRewards.Count == 0) { heliRewardScheduled = false; RewardFrameBudget.CancelHeliRewardWait(); return; }
            int frame = Time.frameCount;
            if (heliRewardFrame == frame) { timer.Once(0.01f, ContinueHeliRewards); return; }
            if (!RewardFrameBudget.TryTakeHeliReward(frame))
            {
                heliRewardBudgetDenials++;
                timer.Once(0.01f, ContinueHeliRewards);
                return;
            }
            heliRewardFrame = frame;
            double started = heliRewardClock.Elapsed.TotalMilliseconds;
            heliRewardMaxWaitMs = Math.Max(heliRewardMaxWaitMs, started - heliRewardLastEndMs);
            var work = heliRewards.Dequeue(); var crate = work.Crate; var claim = work.Claim;
            if (crate != null && crate.net != null) heliRewardsQueued.Remove(crate.net.ID.Value);
            if (crate != null && !crate.IsDestroyed && ReferenceEquals(ClaimFor(crate), claim) && crate.OwnerID == claim.Owner && claim.Pending)
            {
                try
                {
                    FillCustomLoot(crate, claim.Tier);
                    try
                    {
                        var result = OilRigCards?.Call("ApplyBossCard", crate, "boss_heli") as Dictionary<string, object>;
                        if (result != null && result.TryGetValue("ok", out var ok) && ok is bool success && !success)
                            PrintWarning("Helicopter card overlay skipped: " + result["error"]);
                    }
                    catch (Exception ex) { PrintWarning("Helicopter card overlay skipped: " + ex.Message); }
                    try { ZaoPills?.Call("ApplyBossCatalyst", crate, "heli", claim.FlightId); }
                    catch (Exception ex) { PrintWarning("Helicopter catalyst overlay skipped; ordinary loot retained: " + ex.Message); }
                }
                catch (Exception ex) { PrintWarning("Helicopter reward input stopped, no replay: " + ex.Message); }
                claim.Pending = false;
                if (SaveHeliClaim(crate.net.ID.Value, claim)) ExtinguishChallengeCrate(crate);
                heliRewardProcessed++;
            }
            heliRewardLastEndMs = heliRewardClock.Elapsed.TotalMilliseconds;
            double sliceMs = heliRewardLastEndMs - started;
            heliRewardWorkMs += sliceMs;
            heliRewardMaxSliceMs = Math.Max(heliRewardMaxSliceMs, sliceMs);
            if (heliRewards.Count > 0) timer.Once(0.01f, ContinueHeliRewards);
            else
            {
                heliRewardScheduled = false;
                Puts($"Helicopter reward settlement complete: {heliRewardProcessed} crates, max slice {heliRewardMaxSliceMs:F1} ms, elapsed {heliRewardLastEndMs:F0} ms, work {heliRewardWorkMs:F1} ms, max wait {heliRewardMaxWaitMs:F1} ms, budget denials {heliRewardBudgetDenials}.");
            }
        }

        private static void CoolChallengeDebris(HelicopterDebris debris)
        {
            if (debris == null || debris.IsDestroyed) return;
            // Vanilla ServerInit sets the hot flag for 480 seconds independently
            // of crate fires. Clear only that flag; keep the original dispenser.
            debris.OnCooledDown();
        }

        private static void ExtinguishChallengeCrate(BaseEntity entity)
        {
            if (entity == null || entity.IsDestroyed) return;
            var crate = entity as LockedByEntCrate;
            if (crate == null) return;
            crate.SetLockingEnt(null);
            foreach (var fire in crate.GetComponentsInChildren<FireBall>())
                if (fire != null && !fire.IsDestroyed) fire.Kill();
            crate.SendNetworkUpdateImmediate();
        }

        // Read-only event integration: the native death flow fills its own crates once.
        private int EventIntegrationVersion() => 1;

        private bool EventLootUsesVanilla(string key)
        {
            TierSettings tier;
            return key != null && settings != null && settings.Tiers != null &&
                settings.Tiers.TryGetValue(key, out tier) && tier != null && tier.CustomItemsPerCrate == 0;
        }

        private void FillCustomLoot(LootContainer crate, string key)
        {
            TierSettings tier;
            if (crate == null || crate.IsDestroyed || !settings.Tiers.TryGetValue(key, out tier) ||
                tier.CustomItemsPerCrate == 0 || tier.Loot.Count == 0) return;
            var valid = tier.Loot.Where(x => x != null && x.Weight > 0 && x.Minimum > 0 && x.Maximum >= x.Minimum &&
                ItemManager.FindItemDefinition(x.Shortname) != null).ToList();
            if (valid.Count == 0) return;
            var items = new List<Item>();
            for (int i = 0; i < tier.CustomItemsPerCrate; i++)
            {
                int total = valid.Sum(x => x.Weight);
                int roll = UnityEngine.Random.Range(0, total);
                LootEntry picked = valid[0];
                foreach (var entry in valid) { roll -= entry.Weight; if (roll < 0) { picked = entry; break; } }
                var item = ItemManager.CreateByName(picked.Shortname, UnityEngine.Random.Range(picked.Minimum, picked.Maximum + 1));
                if (item != null) items.Add(item);
            }
            if (items.Count == 0) return;
            crate.inventory.Clear();
            foreach (var item in items) if (!item.MoveToContainer(crate.inventory)) item.Remove();
            crate.SendNetworkUpdate();
        }

        private LootClaim ClaimFor(BaseEntity entity)
        {
            LootClaim claim;
            return entity != null && entity.net != null && state.LootEntities.TryGetValue(entity.net.ID.Value, out claim) ? claim : null;
        }

        // Exact registered reward, not a prefab/owner-only claim. Read-only producer proof.
        private string CatalystRewardSource(LootContainer crate)
        {
            if (!ready || crate == null || crate.IsDestroyed || crate.inventory == null ||
                crate.PrefabName != "assets/prefabs/npc/patrol helicopter/heli_crate.prefab") return null;
            var claim = ClaimFor(crate);
            return claim != null && claim.Owner != 0 && crate.OwnerID == claim.Owner &&
                claim.Looters != null && claim.Looters.Count > 0 ? claim.FlightId : null;
        }

        private object CanLootEntity(BasePlayer player, StorageContainer container)
        {
            var claim = ClaimFor(container);
            return claim == null || (!stateStorageFailed && !claim.Pending && container.OwnerID == claim.Owner && player != null && claim.Looters.Contains(player.userID)) ? null : (object)false;
        }

        private void OnEntityKill(LootContainer container)
        {
            if (container == null || container.net == null || state == null) return;
            if (state.LootEntities.Remove(container.net.ID.Value)) SaveHeliClaim(container.net.ID.Value, null);
        }

        private void OnEntityKill(HelicopterDebris debris)
        {
            if (debris == null || debris.net == null || state == null) return;
            if (state.LootEntities.Remove(debris.net.ID.Value)) SaveHeliClaim(debris.net.ID.Value, null);
        }

        private string Text(BasePlayer player, string key) => lang.GetMessage(key, this, player.UserIDString);

        private string TierName(BasePlayer player, TierSettings tier)
        {
            string language = lang.GetLanguage(player.UserIDString);
            return language != null && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? tier.Chinese : tier.English;
        }

        private void Say(BasePlayer player, string key, params object[] args) =>
            SendReply(player, string.Format(Text(player, key), args));

        private void RegisterMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Unavailable"] = "Helicopter challenges are currently closed.",
                ["Status"] = "Helicopters: {0}. Active: {1}/{2}.",
                ["Ready"] = "ready",
                ["Cooldown"] = "{0}s cooldown",
                ["GiveUsage"] = "Usage: /heligive easy|medium|hard|elite [1-20]",
                ["Given"] = "Granted {0}/{1} {2} heli signals. Any that did not fit in your inventory were dropped nearby.",
                ["SummonRejected"] = "Could not summon a helicopter. Your signal was returned: {0}.",
                ["SpawnFailed"] = "Helicopter spawn failed. Your signal was returned.",
                ["Summoned"] = "{0} helicopter incoming. Defeat it for {1} crates. It will leave after one hour.",
                ["ReasonClosed"] = "the event is closed",
                ["ReasonPermission"] = "you do not have permission",
                ["ReasonUnavailable"] = "cannot summon now; try again when alive",
                ["ReasonServerLimit"] = "the server has reached its helicopter limit",
                ["ReasonTierActive"] = "you already have a helicopter of this tier active",
                ["ReasonCooldown"] = "this tier is on cooldown",
                ["ReasonSafeZone"] = "you are in a safe zone"
            }, this, "en");
            var chinese = new Dictionary<string, string>
            {
                ["Unavailable"] = "武直活动暂未开放。",
                ["Status"] = "武直状态：{0}。全服进行中：{1}/{2}。",
                ["Ready"] = "可召唤",
                ["Cooldown"] = "冷却 {0} 秒",
                ["GiveUsage"] = "用法：/heligive easy|medium|hard|elite [1-20]",
                ["Given"] = "已发放 {0}/{1} 枚{2}武直烟；背包放不下的已掉在附近。",
                ["SummonRejected"] = "未能召唤武直，武直烟已退回：{0}。",
                ["SpawnFailed"] = "武直生成失败，武直烟已退回。",
                ["Summoned"] = "{0}武直即将抵达。击落可得 {1} 箱；一小时后未击落将离开。",
                ["ReasonClosed"] = "活动未开放",
                ["ReasonPermission"] = "没有参与权限",
                ["ReasonUnavailable"] = "当前无法召唤，存活后再试",
                ["ReasonServerLimit"] = "全服武直已达上限",
                ["ReasonTierActive"] = "本档武直仍在场",
                ["ReasonCooldown"] = "本档仍在冷却",
                ["ReasonSafeZone"] = "当前处于安全区"
            };
            lang.RegisterMessages(chinese, this, "zh");
            lang.RegisterMessages(chinese, this, "zh-CN");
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
    }
}
