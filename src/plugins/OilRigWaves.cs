using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("OilRigWaves", "OWALabuy", "0.3.9")]
    [Description("Opt-in oil rig card events with fixed membership and bounded CH47 waves; disabled until layout verification.")]
    public class OilRigWaves : RustPlugin
    {
        [PluginReference] private Plugin OilRigCards, ZoneManager, TruePVE, PreventLooting, BetterLoot;
        private const string PatchId = "OWALabuy.OilRigWaves.OwnedEntities";
        private const string UiName = "OilRigWaves.Status";
        private const string DataName = "OilRigWaves/state";
        private static OilRigWaves instance;
        private Harmony patches;
        private bool patchReady, initialized, unloading, ioFailed;
        private Settings settings;
        private State data;
        private Run spawningPassengers;
        private sealed class CorpseDropContext
        {
            public NPCPlayerCorpse Corpse;
            public Run Run;
            public DroppedItemContainer Bag;
            public HashSet<Item> Items;
        }
        private static CorpseDropContext corpseDrop;
        private sealed class OwnedEntity { public Run Run; public EntityRecord Record; public ulong Id; public LinkedListNode<OwnedEntity> SweepNode; }
        private readonly Dictionary<ulong, OwnedEntity> owned = new Dictionary<ulong, OwnedEntity>();
        // BEGIN RIG OWNERSHIP SWEEP FIELDS -- one runtime node per existing ownership claim.
        private readonly LinkedList<OwnedEntity> ownedSweep = new LinkedList<OwnedEntity>();
        private readonly System.Diagnostics.Stopwatch ownedSweepClock = new System.Diagnostics.Stopwatch();
        private long ownedSweepVisits, ownedSweepRetired;
        private double ownedSweepMaxMs, nextOwnedSweepWarning;
        private int ownedSweepLastVisits;
        private bool ownedSweeping;
        // END RIG OWNERSHIP SWEEP FIELDS
        private readonly HashSet<string> startingSites = new HashSet<string>();
        private readonly Dictionary<string, Run> sites = new Dictionary<string, Run>();
        private readonly HashSet<ulong> displayed = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> displayedText = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, double> noticeAt = new Dictionary<ulong, double>();
        private static readonly MethodInfo CancelLootTimer = typeof(LootContainer).GetMethod("CancelLootRefreshCountdown", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo StartLootTimer = typeof(LootContainer).GetMethod("StartLootRefreshCountdown", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo LootTimerLength = typeof(LootContainer).GetField("currentLootCountdownLength", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo LootTimerStart = typeof(LootContainer).GetField("timeAtLootCountdownStarted", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo MonumentsField = typeof(TerrainPath).GetField("Monuments", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private IEnumerable<MonumentInfo> Monuments => MonumentsField?.GetValue(TerrainMeta.Path) as IEnumerable<MonumentInfo> ?? Enumerable.Empty<MonumentInfo>();
        private static readonly MethodInfo AutoPassengers = typeof(CH47HelicopterAIController).GetMethod("CheckSpawnScientists", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        private static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        // BEGIN PURE EVENT RULES -- compiled directly by the offline behavioral harness.
        public enum Phase { Prepared, Flying, Fighting, Intermission, Settling, Looting, Cancelled, Finished, Review, AwaitingActivation, AwaitingLoot }
        public enum RefundStatus { None, Pending, Prepared, Delivered, Review }
        public sealed class Delivery
        {
            public int Number;
            public ulong PlaneId;
            public double Deadline;
            public float HoldX, HoldY, HoldZ;
            public HashSet<ulong> Expected = new HashSet<ulong>();
            public HashSet<ulong> Landed = new HashSet<ulong>();
            public bool Arrived(int count) => Expected.Count == count && Landed.Count == count;
        }
        public sealed class Progress
        {
            public Phase Phase = Phase.Prepared;
            public int Wave, Waves, PerWave;
            public double Started, EmptySince, NextWaveAt, FlightUntil, LootUntil, ActivationUntil;
            public bool Consumed, SettlementCommitted, TimedSurvival;
            // Existing fields remain readable for completed records from the earlier kill-gated schema.
            public HashSet<ulong> Expected = new HashSet<ulong>();
            public HashSet<ulong> Landed = new HashSet<ulong>();
            public HashSet<ulong> Killed = new HashSet<ulong>();
            public List<Delivery> Deliveries = new List<Delivery>();
            public bool IsBattle => Phase == Phase.Prepared || Phase == Phase.Flying || Phase == Phase.Fighting || Phase == Phase.Intermission;
            public bool IsUnfinished => IsBattle || Phase == Phase.AwaitingActivation;
            public bool CombatOpen => IsBattle || TimedSurvival && (Phase == Phase.Settling || Phase == Phase.AwaitingLoot || Phase == Phase.Looting || Phase == Phase.Finished || Phase == Phase.Review && SettlementCommitted);
            public bool Activate(double now)
            {
                if (Phase != Phase.AwaitingActivation || !Consumed || now >= ActivationUntil) return false;
                Started = now; EmptySince = 0; NextWaveAt = now + 60; TimedSurvival = true; Phase = Phase.Prepared; return true;
            }
            public bool Dispatch(double now, double limit)
            {
                if (!TimedSurvival || !IsBattle || now < NextWaveAt || Wave >= Waves) return false;
                Wave++; Phase = Phase.Flying; FlightUntil = now + limit;
                Deliveries.Add(new Delivery { Number = Wave, Deadline = FlightUntil });
                // A delayed server tick cannot create a burst of multiple aircraft at once.
                NextWaveAt = now + 60; return true;
            }
            public bool Register(ulong id)
            {
                var delivery = Deliveries.LastOrDefault();
                if (!IsBattle || delivery == null || delivery.Expected.Count >= PerWave || Expected.Contains(id)) return false;
                delivery.Expected.Add(id); Expected.Add(id); return true;
            }
            public bool Land(ulong id)
            {
                if (!CombatOpen || !Expected.Contains(id)) return false;
                var delivery = Deliveries.FirstOrDefault(x => x.Expected.Contains(id));
                if (delivery == null || !Landed.Add(id)) return false;
                delivery.Landed.Add(id); return true;
            }
            public bool CompleteArrivals()
            {
                if (!IsBattle || !TimedSurvival || Wave != Waves || Deliveries.Count != Waves || Deliveries.Any(x => !x.Arrived(PerWave))) return false;
                Phase = Phase.Settling; SettlementCommitted = true; return true;
            }
            public bool Death(ulong id, bool credited, double now)
            {
                // Death is only a population statistic. It never dispatches or unlocks rewards.
                return CombatOpen && Expected.Contains(id) && Landed.Contains(id) && Killed.Add(id);
            }
            public string Tick(double now, bool present)
            {
                if (Phase == Phase.AwaitingActivation) return now >= ActivationUntil ? "activation deadline" : null;
                if (!IsBattle && Phase != Phase.AwaitingLoot) return null;
                if (IsBattle && now - Started >= 7200) return "combat deadline";
                if (present) EmptySince = 0;
                else if (EmptySince == 0) EmptySince = now;
                if (EmptySince > 0 && now - EmptySince >= 1200) return "absence deadline";
                if (IsBattle && Deliveries.Any(x => !x.Arrived(PerWave) && now >= x.Deadline)) return "delivery fault";
                return null;
            }
            public bool CommitLoot(double now)
            {
                if (Phase != Phase.Settling || !SettlementCommitted) return false;
                Phase = Phase.AwaitingLoot; LootUntil = 0; return true;
            }
            public bool StartLoot(double now, int durationSeconds)
            {
                if (Phase != Phase.AwaitingLoot || !SettlementCommitted || LootUntil != 0 || durationSeconds < 1800 || durationSeconds > 3000) return false;
                Phase = Phase.Looting; LootUntil = now + durationSeconds; return true;
            }
            public bool Cancel(bool fault)
            {
                if (!IsUnfinished) return false;
                Phase = Phase.Cancelled;
                return fault && Consumed && !SettlementCommitted;
            }
        }
        public static class Rules
        {
            public static bool EndAwaitingLootOnRecovery(Progress p, bool nativeResetObserved, bool originalMainPresent, double now)
                => p.Phase == Phase.AwaitingLoot && (nativeResetObserved || !originalMainPresent || p.EmptySince > 0 && now - p.EmptySince >= 1200);
            public static bool CanDescend(Delivery current, IEnumerable<Delivery> deliveries, int perWave, Func<ulong, bool> planeCleared)
                => current != null && deliveries.Where(x => x.Number < current.Number).All(x => x.Arrived(perWave) && planeCleared(x.PlaneId));
            public static int TierIndex(string tier) => Array.IndexOf(new[] { "easy", "medium", "hard", "elite" }, tier);
            public static int LootSeconds(bool large, int tier)
            {
                if (tier < 0 || tier > 3) throw new ArgumentOutOfRangeException(nameof(tier));
                return (30 + tier * 5 + (large ? 5 : 0)) * 60;
            }
            public static bool AllRewardCratesEmpty(IEnumerable<int?> counts)
            {
                var values = counts.ToArray();
                return values.Length > 0 && values.All(count => count.HasValue && count.Value == 0);
            }
            public static int Waves(bool large, int tier) => (large ? 4 : 3) + tier;
            public static int Crates(bool large, int tier) => (large ? 4 : 2) + tier * 2;
            public static bool SameMap(string saved, string current) => !string.IsNullOrEmpty(saved) && saved == current;
            public static bool CanRefund(Progress p, RefundStatus status) => p.Consumed && !p.SettlementCommitted && p.Phase == Phase.Cancelled && status == RefundStatus.Pending;
            public static bool CanFightEnemy(bool transport, bool mounted, bool victimInside, bool memberInside) => !transport && !mounted && victimInside && memberInside;
            public static bool CanRestoreNative(bool sameMap, bool matchingEntity, bool committed) => sameMap && matchingEntity && !committed;
            public static bool Reserve(HashSet<string> busy, string site) => busy.Add(site);
        }
        // END PURE EVENT RULES

        private sealed class Point
        {
            public float X, Y, Z;
            public Point() { }
            public Point(Vector3 v) { X = v.x; Y = v.y; Z = v.z; }
            [JsonIgnore] public Vector3 Vector => new Vector3(X, Y, Z);
        }
        private sealed class Layout
        {
            public string Id = "", MapId = "", MonumentPrefab = "";
            public bool Verified = false, Large = false;
            [JsonIgnore] public bool RuntimeBound;
            [JsonIgnore] public string BindingError;
            public Point MonumentPosition = new Point(), Reader = new Point(), MainCrate = new Point(), Door = new Point();
            public Point ZoneCenter = new Point(), ZoneSize = new Point();
            public Point Landing = new Point(), Approach = new Point();
            public List<Point> Crates = new List<Point>();
            public string NativeMainPrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_oilrig.prefab";
            public string CratePrefab = "", Ch47Prefab = "", HeavyPassengerPrefab = "";
            public float MatchTolerance = 1f;
            public float LandingClearance = 8f;
            public int ValidatedSeats;
        }
        private sealed class Settings
        {
            public bool Enabled = false;
            public int MaxConcurrent = 2, MaxLivingNpcs = 140;
            public int DeliveryTimeoutSeconds = 300;
            public int LootWarningSeconds = 60;
            public bool ProtectionAndLootIntegrationVerified = false;
            public bool AllowUnverifiedTesting = false;
            public List<Layout> Layouts = new List<Layout>();
        }
        private sealed class EntityRecord
        {
            public ulong Id;
            public string Prefab, Kind;
            public bool EmptyOnRemoval; // Proven inventory state at the owned entity's destruction, never inferred from absence.
            public Point Position;
            [JsonIgnore] public LinkedListNode<EntityRecord> LiveNode;
        }
        private sealed class Run
        {
            public string Id, SiteId, MapId, Tier, ZoneId;
            public ulong Owner, Token, MainId, PlaneId;
            public List<ulong> Members = new List<ulong>();
            public Layout Layout;
            public Point Origin;
            public float Yaw;
            public Progress Progress = new Progress();
            public List<EntityRecord> Entities = new List<EntityRecord>();
            public float NativeRefreshMin, NativeRefreshMax, NativeRefreshRemaining;
            public bool NativeHacking, NativeHacked, NativeLootable, NativeDecay, NativeRegistered, NativeReleased, RewardsApplied;
            public Dictionary<ulong, Point> NpcHomes = new Dictionary<ulong, Point>();
            public Dictionary<ulong, double> OutsideSince = new Dictionary<ulong, double>();
            public bool Warned, Closing, LootSuspended, RadiationCleaned, RadiationCleanupPending, NativeResetObserved;
            public double EndedAt;
            public string Reason;
            public ulong CardUid, RefundUid;
            public bool CleanupPending, CleanupSuccess, ActivationPending, SettlementPending;
            [JsonIgnore] public LinkedList<EntityRecord> LiveEntities = new LinkedList<EntityRecord>();
            [JsonIgnore] public List<EntityRecord> RewardRecords = new List<EntityRecord>(), NpcRecords = new List<EntityRecord>();
            public int BeforeAmount;
            public RefundStatus Refund;
        }
        private sealed class State
        {
            public string MapId, Epoch;
            public long Sequence;
            // Exact source defaults are a fallback identity list, not proof of this server's configured skins.
            public Dictionary<ulong, string> KnownCardSkins = new Dictionary<ulong, string>
            { [910260901UL] = "easy", [910260902UL] = "medium", [910260903UL] = "hard", [910260904UL] = "elite" };
            public List<Run> Runs = new List<Run>();
        }

        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>();
                if (settings == null || settings.Layouts == null || settings.MaxConcurrent < 1 || settings.MaxConcurrent > 8 || settings.MaxLivingNpcs < 10 || settings.MaxLivingNpcs > 560 || settings.DeliveryTimeoutSeconds < 30 || settings.DeliveryTimeoutSeconds > 900 || settings.LootWarningSeconds < 1 || settings.LootWarningSeconds >= 1200) throw new Exception("Invalid configuration limits");
            }
            catch (Exception e) { settings = new Settings(); PrintError("Disabled: " + e.Message); }
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        // BEGIN RIG NATIVE CANDIDATES
        private readonly HashSet<HackableLockedCrate> nativeCrates = new HashSet<HackableLockedCrate>();
        private readonly HashSet<HumanNPC> nativeNpcs = new HashSet<HumanNPC>();
        private readonly HashSet<BaseVehicle> nativeVehicles = new HashSet<BaseVehicle>();
        private readonly HashSet<CardReader> nativeReaders = new HashSet<CardReader>();
        private readonly HashSet<Door> nativeDoors = new HashSet<Door>();
        private bool nativeCandidatesReady;
        // END RIG NATIVE CANDIDATES
        private bool ChangeNativeCandidate(BaseNetworkable entity, bool add)
        {
            try
            {
                if (add && entity is BaseEntity existing && existing.IsDestroyed) return true;
                if (entity is HackableLockedCrate crate) { if (add) nativeCrates.Add(crate); else nativeCrates.Remove(crate); }
                if (entity is HumanNPC npc) { if (add) nativeNpcs.Add(npc); else nativeNpcs.Remove(npc); }
                if (entity is BaseVehicle vehicle) { if (add) nativeVehicles.Add(vehicle); else nativeVehicles.Remove(vehicle); }
                if (entity is CardReader reader) { if (add) nativeReaders.Add(reader); else nativeReaders.Remove(reader); }
                if (entity is Door door) { if (add) nativeDoors.Add(door); else nativeDoors.Remove(door); }
                return true;
            }
            catch (Exception error) { nativeCandidatesReady = false; PrintError("Rig candidate index unavailable; new activities blocked: " + error.Message); return false; }
        }
        private void ClearNativeCandidates()
        {
            nativeCandidatesReady = false; nativeCrates.Clear(); nativeNpcs.Clear(); nativeVehicles.Clear(); nativeReaders.Clear(); nativeDoors.Clear();
        }
        private void RebuildNativeCandidates()
        {
            ClearNativeCandidates();
            try
            {
                foreach (var entity in BaseNetworkable.serverEntities) if (!ChangeNativeCandidate(entity, true)) return;
                nativeCandidatesReady = true;
            }
            catch (Exception error) { PrintError("Rig candidate scan failed; new activities blocked: " + error.Message); }
        }
        private IEnumerable<T> NativeCandidates<T>() where T : BaseEntity
        {
            if (typeof(T) == typeof(Door)) return nativeDoors.Cast<T>();
            if (typeof(T) == typeof(CardReader)) return nativeReaders.Cast<T>();
            throw new InvalidOperationException("Unindexed rig candidate type: " + typeof(T).Name);
        }
        // BEGIN RIG LIVE VIEWS
        private readonly Dictionary<string, Run> activeRuns = new Dictionary<string, Run>(), retainedRuns = new Dictionary<string, Run>(), pendingCleanup = new Dictionary<string, Run>(), suspendedFinished = new Dictionary<string, Run>(), releasedNative = new Dictionary<string, Run>(), terminalCleanup = new Dictionary<string, Run>();
        private readonly Dictionary<ulong, HashSet<string>> memberRuns = new Dictionary<ulong, HashSet<string>>();
        private readonly Dictionary<ulong, LinkedList<string>> refundRuns = new Dictionary<ulong, LinkedList<string>>();
        private readonly Dictionary<string, LinkedListNode<string>> refundNodes = new Dictionary<string, LinkedListNode<string>>();
        private readonly Dictionary<string, List<ulong>> indexedMembers = new Dictionary<string, List<ulong>>();
        private readonly Dictionary<string, ulong> indexedRefundOwners = new Dictionary<string, ulong>();
        private readonly LinkedList<Run> nativeReservationSweep = new LinkedList<Run>();
        private readonly Dictionary<string, LinkedListNode<Run>> nativeReservationNodes = new Dictionary<string, LinkedListNode<Run>>();
        private double nextNativeReservation;
        // END RIG LIVE VIEWS
        private void SetRunView(Dictionary<string, Run> view, Run r, bool include)
        { if (include) view[r.Id] = r; else view.Remove(r.Id); }
        private void IndexRunViews(Run r)
        {
            bool current = Rules.SameMap(r.MapId, SaveRestore.WipeId), active = current && IsActive(r);
            SetRunView(activeRuns, r, active);
            SetRunView(retainedRuns, r, current && r.Progress.TimedSurvival && (!r.RadiationCleaned || r.Progress.Phase == Phase.AwaitingLoot));
            SetRunView(pendingCleanup, r, current && r.RadiationCleanupPending);
            SetRunView(terminalCleanup, r, current && r.CleanupPending);
            SetRunView(suspendedFinished, r, current && r.Progress.Phase == Phase.Finished && r.LootSuspended);
            bool reservation = current && r.NativeRegistered && r.NativeReleased;
            SetRunView(releasedNative, r, reservation);
            if (nativeReservationNodes.TryGetValue(r.Id, out var reservationNode) && (!reservation || !ReferenceEquals(reservationNode.Value, r)))
            { nativeReservationSweep.Remove(reservationNode); nativeReservationNodes.Remove(r.Id); }
            if (reservation && !nativeReservationNodes.ContainsKey(r.Id)) nativeReservationNodes.Add(r.Id, nativeReservationSweep.AddLast(r));
            if (indexedMembers.TryGetValue(r.Id, out var members))
            {
                foreach (ulong member in members) if (memberRuns.TryGetValue(member, out var runs)) { runs.Remove(r.Id); if (runs.Count == 0) memberRuns.Remove(member); }
                indexedMembers.Remove(r.Id);
            }
            if (active)
            {
                members = r.Members.Distinct().ToList(); indexedMembers[r.Id] = members;
                foreach (ulong member in members)
                { if (!memberRuns.TryGetValue(member, out var runs)) memberRuns.Add(member, runs = new HashSet<string>()); runs.Add(r.Id); }
            }
            if (indexedRefundOwners.TryGetValue(r.Id, out ulong owner) && refundRuns.TryGetValue(owner, out var refunds))
            { if (refundNodes.TryGetValue(r.Id, out var node)) refunds.Remove(node); refundNodes.Remove(r.Id); if (refunds.Count == 0) refundRuns.Remove(owner); }
            indexedRefundOwners.Remove(r.Id);
            if (current && (r.Refund == RefundStatus.Pending || r.Refund == RefundStatus.Prepared))
            {
                if (!refundRuns.TryGetValue(r.Owner, out refunds)) refundRuns.Add(r.Owner, refunds = new LinkedList<string>());
                refundNodes[r.Id] = refunds.AddLast(r.Id); indexedRefundOwners[r.Id] = r.Owner;
            }
        }
        private void RebuildRunViews()
        {
            nativeReservationSweep.Clear(); nativeReservationNodes.Clear();
            activeRuns.Clear(); retainedRuns.Clear(); pendingCleanup.Clear(); terminalCleanup.Clear(); suspendedFinished.Clear(); releasedNative.Clear(); memberRuns.Clear(); refundRuns.Clear(); refundNodes.Clear(); indexedMembers.Clear(); indexedRefundOwners.Clear();
            foreach (var r in data.Runs) IndexRunViews(r);
        }
        private IEnumerable<Run> PlayerRefunds(ulong owner)
        {
            if (!refundRuns.TryGetValue(owner, out var ids)) return Enumerable.Empty<Run>();
            return ids.Select(id => data.Runs[runPositions[id]]);
        }
        private Run LatestMemberRun(ulong player)
        {
            if (!memberRuns.TryGetValue(player, out var ids)) return null;
            Run latest = null; int position = -1;
            foreach (string id in ids) if (runPositions[id] > position) { position = runPositions[id]; latest = data.Runs[position]; }
            return latest;
        }
        private readonly Dictionary<string, int> runPositions = new Dictionary<string, int>();
        private RecordJournal runJournal;
        private string statePath;
        // BEGIN RIG SAVE BOUNDARY
        private const long RunCheckpointBytes = 4L * 1024 * 1024;
        private const int MaximumDeferredRuns = 256;
        private readonly HashSet<Run> deferredRuns = new HashSet<Run>();
        private bool deferredOverflow, recoveringRunState;
        private void DeferRunSave(Run r)
        {
            if (r == null || ioFailed || !Rules.SameMap(r.MapId, SaveRestore.WipeId)) return;
            if (deferredRuns.Count < MaximumDeferredRuns || deferredRuns.Contains(r)) deferredRuns.Add(r);
            else deferredOverflow = true; // Preserve all changes with the existing full-save boundary.
        }
        private string TickProgress(Run r, double now, bool present)
        {
            double before = r.Progress.EmptySince;
            string result = r.Progress.Tick(now, present);
            if (before != r.Progress.EmptySince) DeferRunSave(r);
            return result;
        }
        private bool SaveDeferredRuns()
        {
            if (ioFailed || runJournal == null || !DispatchPersistenceWorldValid()) return false;
            if (recoveringRunState || deferredOverflow || runJournal.Bytes >= RunCheckpointBytes) return Save(null, true);
            // Bounded to 256 exact references; no history traversal or native lookup.
            foreach (var r in deferredRuns.ToArray())
            {
                if (!runPositions.TryGetValue(r.Id, out var index) || index < 0 || index >= data.Runs.Count || !ReferenceEquals(data.Runs[index], r))
                { deferredRuns.Remove(r); continue; }
                if (!Save(r)) return false;
                if (runJournal.Bytes >= RunCheckpointBytes) return Save(null, true);
            }
            return true;
        }
        private void SaveServerBoundary()
        {
            if (!SaveDeferredRuns()) return;
            // Every acknowledged record already passed Append/Flush(true). Compact only at
            // a bounded journal threshold, retaining snapshot-before-truncation ordering.
            if (runJournal.Bytes >= RunCheckpointBytes) Save(null, true);
        }
        // END RIG SAVE BOUNDARY
        private void ValidateState()
        {
            if (data == null || data.Runs == null || data.KnownCardSkins == null || data.Sequence < 0) throw new InvalidDataException("Invalid rig state.");
            runPositions.Clear();
            foreach (var r in data.Runs)
            {
                if (r == null || string.IsNullOrEmpty(r.Id) || runPositions.ContainsKey(r.Id) || string.IsNullOrEmpty(r.MapId) || r.Owner == 0 ||
                    r.Progress == null || !Enum.IsDefined(typeof(Phase), r.Progress.Phase) || !Enum.IsDefined(typeof(RefundStatus), r.Refund) ||
                    r.Members == null || r.Entities == null || r.Layout == null || r.Origin == null || r.Progress.Expected == null || r.Progress.Landed == null ||
                    r.Progress.Killed == null || r.Progress.Deliveries == null || r.NpcHomes == null || r.OutsideSince == null ||
                    r.Entities.Any(x => x == null || x.Id == 0 || string.IsNullOrEmpty(x.Prefab) || string.IsNullOrEmpty(x.Kind) || x.Position == null) ||
                    r.Progress.Deliveries.Any(x => x == null || x.Expected == null || x.Landed == null) || r.NpcHomes.Values.Any(x => x == null))
                    throw new InvalidDataException("Invalid/duplicate rig run.");
                runPositions.Add(r.Id, runPositions.Count);
            }
            if (data.KnownCardSkins.Any(x => x.Key == 0 || Rules.TierIndex(x.Value) < 0)) throw new InvalidDataException("Invalid saved card identity.");
        }
        private void ReplayRun(string key, Newtonsoft.Json.Linq.JToken value)
        {
            if (key == "cards") { data.KnownCardSkins = value.ToObject<Dictionary<ulong, string>>(); return; }
            if (!key.StartsWith("r:", StringComparison.Ordinal)) throw new InvalidDataException("Unknown rig journal key.");
            var r = value.ToObject<Run>();
            if (r == null || key != "r:" + r.Id) throw new InvalidDataException("Invalid rig journal identity.");
            if (runPositions.TryGetValue(r.Id, out int index)) data.Runs[index] = r;
            else { runPositions.Add(r.Id, data.Runs.Count); data.Runs.Add(r); }
        }
        private void WriteStateSnapshot(long sequence)
        {
            data.Sequence = sequence;
            Directory.CreateDirectory(Path.GetDirectoryName(statePath));
            string temporary = statePath + ".tmp";
            byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data, Formatting.Indented));
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(statePath)) File.Replace(temporary, statePath, statePath + ".bak"); else File.Move(temporary, statePath);
        }
        private void OpenRunJournal()
        {
            ValidateState();
            string path = Path.ChangeExtension(statePath, ".journal");
            if (string.IsNullOrEmpty(data.Epoch))
            {
                if (data.Sequence != 0 || File.Exists(path) && new FileInfo(path).Length > 0) throw new InvalidDataException("Unbound rig journal.");
                data.Epoch = Guid.NewGuid().ToString("N"); WriteStateSnapshot(0);
            }
            if (!Guid.TryParseExact(data.Epoch, "N", out _)) throw new InvalidDataException("Invalid rig epoch.");
            runJournal = new RecordJournal(path, data.Epoch, data.Sequence, ReplayRun);
            ValidateState(); runJournal.Checkpoint(WriteStateSnapshot);
        }
        private void Init()
        {
            instance = this;
            try
            {
                statePath = Path.Combine(Interface.Oxide.DataDirectory, DataName + ".json");
                data = File.Exists(statePath) ? JsonConvert.DeserializeObject<State>(File.ReadAllText(statePath)) : new State();
                OpenRunJournal();
            }
            catch (Exception e) { ioFailed = true; data = new State(); PrintError("State unreadable; disabled, no automatic compensation: " + e.Message); }
        }
        private void OnServerInitialized()
        {
            initialized = true;
            if (ioFailed) return;
            RebuildNativeCandidates();
            if (data.MapId == null) data.MapId = SaveRestore.WipeId;
            if (!Rules.SameMap(data.MapId, SaveRestore.WipeId))
            {
                // Never apply old net IDs or refund old-wipe tickets into a new economy.
                foreach (var r in data.Runs) { r.Progress.Phase = Phase.Review; r.Refund = RefundStatus.Review; r.Reason = "different map; retained for review"; }
                data.MapId = SaveRestore.WipeId;
                Save(null, true);
            }
            RebuildRunViews();
            if (nativeCandidatesReady) BindCurrentMap();
            CacheCardSkins();
            InstallAdapters();
            Recover();
            foreach (var player in BasePlayer.activePlayerList) if (player != null && player.IsConnected && !player.IsNpc) QueueRefunds(player.userID);
            timer.Every(1f, Tick);
        }
        // BEGIN AUTOMATIC MAP BINDING
        // Reuse configured local geometry; never infer new reward positions or delete conflicting entities.
        private static Door LinkedReaderDoor(CardReader reader, MonumentInfo monument)
        {
            var visited = new HashSet<IOEntity>();
            var pending = new Queue<IOEntity>();
            var doors = new HashSet<Door>();
            pending.Enqueue(reader);
            while (pending.Count > 0)
            {
                var current = pending.Dequeue();
                if (current == null || current.IsDestroyed || !visited.Add(current)) continue;
                if (visited.Count > 128 || Vector3.Distance(current.transform.position, monument.transform.position) > 160f)
                    throw new Exception("Reader circuit exceeds oil-rig boundary");
                var manipulator = current as DoorManipulator;
                if (manipulator != null)
                {
                    var field = typeof(DoorManipulator).GetField("targetDoor", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    var door = field?.GetValue(manipulator) as Door;
                    if (door == null || door.IsDestroyed) throw new Exception("Reader door link unavailable");
                    doors.Add(door);
                }
                if (current.outputs != null)
                    foreach (var output in current.outputs)
                        if (output != null) pending.Enqueue(output.connectedTo.Get());
            }
            if (doors.Count != 1) throw new Exception("Reader must link to exactly one door");
            return doors.Single();
        }
        private double nextMapBind;
        private void BindCurrentMap()
        {
            nextMapBind = Now + 30;
            var previous = settings.Layouts.ToArray();
            var monuments = Monuments.ToArray();
            bool changed = false;
            foreach (var original in settings.Layouts.Where(l => l != null && !l.RuntimeBound).ToArray())
            {
                original.RuntimeBound = false;
                try
                {
                    if (settings.Layouts.Count(l => l != null && l.Id == original.Id) != 1)
                        throw new Exception("Duplicate layout ID");
                    var expectedPrefab = "assets/bundled/prefabs/autospawn/monument/offshore/" + (original.Large ? "oilrig_1.prefab" : "oilrig_2.prefab");
                    if (original.MonumentPrefab != expectedPrefab) throw new Exception("Unsupported oil-rig prefab");
                    var matches = monuments.Where(m => m != null && m.name == expectedPrefab).ToArray();
                    if (matches.Length != 1) throw new Exception("Expected exactly one matching oil rig");
                    var monument = matches[0];
                    var candidate = JsonConvert.DeserializeObject<Layout>(JsonConvert.SerializeObject(original));
                    ValidateLayout(candidate, candidate.Large ? 10 : 6, Rules.Crates(candidate.Large, 3));
                    var reader = NearEntity<CardReader>(monument.transform.TransformPoint(candidate.Reader.Vector), candidate.MatchTolerance);
                    if (reader == null || reader.accessLevel != 3) throw new Exception("Unique red reader does not match local geometry");
                    var door = LinkedReaderDoor(reader, monument);
                    if (Vector3.Distance(door.transform.position, monument.transform.TransformPoint(candidate.Door.Vector)) > candidate.MatchTolerance)
                        throw new Exception("Linked door does not match local geometry");
                    var landing = CH47LandingZone.GetClosest(monument.transform.TransformPoint(candidate.Landing.Vector));
                    if (landing == null || Vector3.Distance(landing.transform.position, monument.transform.TransformPoint(candidate.Landing.Vector)) > candidate.MatchTolerance)
                        throw new Exception("Landing zone does not match local geometry");
                    var mains = nativeCrates
                        .Where(c => !c.IsDestroyed && c.PrefabName == candidate.NativeMainPrefab && HasMapSpawnLink(c, monument, monuments)).ToArray();
                    if (mains.Length > 1) throw new Exception("Ambiguous native main crates");
                    // The native crate may be absent while awaiting respawn; entry still requires it at swipe time.
                    if (mains.Length == 1)
                    {
                        if (Vector3.Distance(mains[0].transform.position, monument.transform.TransformPoint(candidate.MainCrate.Vector)) > candidate.MatchTolerance)
                            throw new Exception("Native main crate does not match local geometry");
                        candidate.MainCrate = new Point(monument.transform.InverseTransformPoint(mains[0].transform.position));
                    }
                    bool newMap = original.MapId != SaveRestore.WipeId;
                    candidate.MapId = SaveRestore.WipeId;
                    candidate.MonumentPosition = new Point(monument.transform.position);
                    candidate.Reader = new Point(monument.transform.InverseTransformPoint(reader.transform.position));
                    candidate.Door = new Point(monument.transform.InverseTransformPoint(door.transform.position));
                    // Verification belongs to the exact prefab/local template and passenger prefab.
                    // All current-map anchors above must match before retaining it; never auto-approve.
                    changed |= JsonConvert.SerializeObject(original) != JsonConvert.SerializeObject(candidate);
                    candidate.RuntimeBound = true; candidate.BindingError = null;
                    settings.Layouts[settings.Layouts.IndexOf(original)] = candidate;
                    Puts("Bound oil-rig layout " + candidate.Id + " to current map" + (newMap ? "; local template retained after native-anchor validation." : "."));
                }
                catch (Exception e)
                {
                    if (original.BindingError != e.Message) PrintWarning("Oil-rig layout " + original.Id + " unavailable: " + e.Message + "; no card will be consumed.");
                    original.BindingError = e.Message;
                }
            }
            if (changed)
            {
                try { SaveConfig(); }
                catch (Exception e)
                {
                    settings.Layouts = previous.ToList();
                    foreach (var layout in settings.Layouts.Where(l => l != null)) { layout.RuntimeBound = false; layout.BindingError = "Map binding save failed: " + e.Message; }
                    PrintError("Map binding could not be saved; entries disabled: " + e.Message);
                }
            }
        }
        // END AUTOMATIC MAP BINDING
        private bool Save(Run r = null, bool force = false)
        {
            if (ioFailed || runJournal == null || !DispatchPersistenceWorldValid()) return false;
            try
            {
                if (r == null)
                {
                    long bytes = runJournal.Bytes;
                    runJournal.Checkpoint(WriteStateSnapshot, force);
                    if (force || bytes > 0 && runJournal.Bytes == 0) { deferredRuns.Clear(); deferredOverflow = false; }
                }
                else
                {
                    if (!runPositions.TryGetValue(r.Id, out int index))
                    {
                        if (data.Runs.Count == 0 || !ReferenceEquals(data.Runs[data.Runs.Count - 1], r)) throw new InvalidDataException("Unregistered rig run.");
                        runPositions.Add(r.Id, data.Runs.Count - 1);
                    }
                    else if (!ReferenceEquals(data.Runs[index], r)) throw new InvalidDataException("Replaced rig run identity.");
                    IndexRunViews(r); runJournal.Append("r:" + r.Id, r); deferredRuns.Remove(r);
                }
                return true;
            }
            catch (Exception e) { ioFailed = true; PrintError("Persistence unavailable, new activity blocked: " + e.Message); return false; }
        }
        private bool ProtectionDependencies() => initialized && !unloading && patchReady && ZoneManager != null && ZoneManager.IsLoaded && TruePVE != null && TruePVE.IsLoaded && PreventLooting != null && PreventLooting.IsLoaded;
        private bool Dependencies()
        {
            return !ioFailed && nativeCandidatesReady && initialized && !unloading && patchReady && AutoPassengers != null && MonumentsField != null && SpawnInstanceEntity != null && SpawnInstanceUser != null && SpawnInstancePoint != null && CancelLootTimer != null && StartLootTimer != null && LootTimerLength != null && LootTimerStart != null && ZoneManager != null && ZoneManager.IsLoaded && TruePVE != null && TruePVE.IsLoaded && PreventLooting != null && PreventLooting.IsLoaded && BetterLoot != null && BetterLoot.IsLoaded && OilRigCards != null && OilRigCards.IsLoaded && OilRigCards.Call("IsReady") is bool cardsReady && cardsReady;
        }
        private void CacheCardSkins()
        {
            var skins = OilRigCards?.Call("GetCardSkins") as Dictionary<string, ulong>;
            if (skins == null || skins.Count != 4 || skins.Any(x => Rules.TierIndex(x.Key) < 0 || x.Value == 0) || skins.Values.Distinct().Count() != 4) return;
            bool changed = false;
            foreach (var pair in skins)
                if (!data.KnownCardSkins.TryGetValue(pair.Value, out string known) || known != pair.Key) { data.KnownCardSkins[pair.Value] = pair.Key; changed = true; }
            if (changed && !ioFailed) try { runJournal.Append("cards", data.KnownCardSkins); }
                catch (Exception e) { ioFailed = true; PrintError("Card identity persistence failed: " + e.Message); }
        }
        private void OnPluginLoaded(Plugin plugin)
        {
            if (!initialized || unloading) return;
            if (plugin.Name == "PreventLooting") timer.Once(0.1f, InstallAdapters);
            if (plugin.Name == "OilRigCards") timer.Once(1f, () => { CacheCardSkins(); ReconcileNativeReservations(); });
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin == null || !(new[] { "OilRigCards", "ZoneManager", "TruePVE", "PreventLooting", "BetterLoot" }).Contains(plugin.Name)) return;
            if (plugin.Name == "PreventLooting") patchReady = false;
            foreach (var r in activeRuns.Values.Where(x => x.Progress.IsUnfinished).ToArray()) Cancel(r, true, "dependency unloaded: " + plugin.Name);
        }
        private void InstallAdapters()
        {
            patchReady = false;
            try
            {
                patches?.UnpatchAll(PatchId);
                if (PreventLooting == null || !PreventLooting.IsLoaded) return;
                patches = new Harmony(PatchId);
                var t = PreventLooting.GetType();
                var storage = t.GetMethod("xCanLootEntity", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(BasePlayer), typeof(BaseEntity) }, null);
                var corpse = t.GetMethod("CanLootEntity", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(BasePlayer), typeof(LootableCorpse) }, null);
                if (storage == null || corpse == null || storage.ReturnType != typeof(object) || corpse.ReturnType != typeof(object)) throw new Exception("PreventLooting method signatures changed");
                patches.Patch(storage, prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(PreventStorage)));
                patches.Patch(corpse, prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(PreventCorpse)));
                patches.Patch(typeof(LootableCorpse).GetMethod(nameof(LootableCorpse.DropItems)),
                    prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(BeforeCorpseDrop)),
                    finalizer: new HarmonyMethod(typeof(OilRigWaves), nameof(AfterCorpseDrop)));
                patches.Patch(typeof(DroppedItemContainer).GetMethod(nameof(DroppedItemContainer.TakeFrom)),
                    prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(BeforeCorpseBagTakeFrom)));
                // Scoped guard also covers plugins calling StartHacking directly, outside CanHackCrate.
                patches.Patch(typeof(HackableLockedCrate).GetMethod(nameof(HackableLockedCrate.StartHacking)), prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(PreventNativeHack)));
                patches.Patch(typeof(CH47AIBrain.LandState).GetMethod(nameof(CH47AIBrain.LandState.StateThink)), prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(BeforeTransportLanding)));
                patches.Patch(typeof(GameManager).GetMethod(nameof(GameManager.CreateEntity), new[] { typeof(string), typeof(Vector3), typeof(Quaternion), typeof(bool) }),
                    prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(BeforeDispatchCreation)) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(OilRigWaves), nameof(CaptureDispatchCreation)),
                    finalizer: new HarmonyMethod(typeof(OilRigWaves), nameof(AfterDispatchCreation)));
                patches.Patch(typeof(PuzzleReset).GetMethod(nameof(PuzzleReset.DoReset)), prefix: new HarmonyMethod(typeof(OilRigWaves), nameof(BeforeNativeReset)));
                patchReady = true;
            }
            catch (Exception e) { patches?.UnpatchAll(PatchId); PrintError("Protection adapter unavailable: " + e.Message); }
        }
        private static bool PreventStorage(BaseEntity entity, ref object __result)
        {
            if (instance == null || instance.Claim(entity) == null) return true;
            __result = null; return false;
        }
        private static bool PreventCorpse(LootableCorpse corpse, ref object __result)
        {
            if (instance == null || instance.Claim(corpse) == null) return true;
            __result = null; return false;
        }
        private static bool PreventNativeHack(HackableLockedCrate __instance) => instance == null || instance.Claim(__instance) == null;

        private static bool BeforeTransportLanding(BaseEntity entity, ref StateStatus __result)
        {
            var plugin = instance;
            var heli = entity as CH47HelicopterAIController;
            if (plugin == null || heli == null) return true;
            var r = plugin.Claim(heli);
            var launch = plugin.launchingDispatch;
            if (r == null && launch != null && ReferenceEquals(launch.Plane, heli) && plugin.DispatchCurrent(launch)) r = launch.Run;
            if (r == null || !r.Progress.TimedSurvival) return true;
            var delivery = r.Progress.Deliveries.FirstOrDefault(x => x.PlaneId == heli.net.ID.Value);
            if (delivery == null) return true;
            bool boarding = plugin.dispatches.TryGetValue(r.Id, out var work) && ReferenceEquals(work.Run, r) && ReferenceEquals(work.Delivery, delivery) && !work.ManifestReady;
            bool mayDescend = !boarding && Rules.CanDescend(delivery, r.Progress.Deliveries, r.Progress.PerWave, id =>
            {
                var record = plugin.OwnedRecord(r, id, "plane");
                var earlier = record == null ? null : plugin.Matching(r, record);
                return earlier == null || Vector3.Distance(earlier.transform.position, plugin.World(r, r.Layout.Landing)) >= 40f;
            });
            if (mayDescend) return true;
            // Native CH47 has no pad queue. Keep later owned aircraft in separated holding areas.
            // This does not change landingTarget, fake arrival, or bypass their bounded delivery deadline.
            heli.SetMoveTarget(new Vector3(delivery.HoldX, delivery.HoldY, delivery.HoldZ));
            heli.EnableFacingOverride(false); heli.SetAltitudeProtection(true);
            __result = StateStatus.Running; return false;
        }
        private static void BeforeNativeReset(PuzzleReset __instance)
        {
            // Never suppress, force, or change the native puzzle/radiation reset.
            try { instance?.NativeRadiationCleanup(__instance); }
            catch (Exception e) { instance?.PrintError("Native reset cleanup failed: " + e.Message); }
        }
        private readonly Dictionary<string, List<PuzzleReset>> rigResets = new Dictionary<string, List<PuzzleReset>>();
        private double nextResetIndex;
        private bool ResetBelongsTo(PuzzleReset reset, Run r)
        {
            if (reset == null || !Rules.SameMap(r.MapId, SaveRestore.WipeId)) return false;
            if (rigResets.TryGetValue(r.SiteId, out var resets)) return resets.Contains(reset);
            // Actual native reset can precede the first index job. This low-frequency
            // fallback checks the current monument; it is never used by the second tick.
            var monument = Monuments.Take(MaxDispatchVehicles + 1).FirstOrDefault(m => m.name == r.Layout.MonumentPrefab && Vector3.Distance(m.transform.position, r.Origin.Vector) < 1f);
            return monument != null && (reset.transform.IsChildOf(monument.transform) || reset.GetSpawnGroups().Any(g => g != null && g.Monument == monument));
        }
        private void PollNativeRadiation()
        {
            if (retainedRuns.Count == 0) return;
            if (Now >= nextResetIndex)
            {
                nextResetIndex = Now + 30;
                foreach (var r in retainedRuns.Values)
                    if (!rigResets.TryGetValue(r.SiteId, out var indexed) || indexed.Any(reset => reset == null)) QueueScene(r, SceneKind.ResetIndex);
            }
            foreach (var r in retainedRuns.Values.ToArray())
                if (rigResets.TryGetValue(r.SiteId, out var resets))
                    foreach (var reset in resets)
                        if (reset != null && reset.lastNormalizedRadiation > 0f) { RequestNativeRadiationCleanup(r); break; }
        }
        private void NativeRadiationCleanup(PuzzleReset reset)
        {
            if (data == null || unloading || dispatchMapFault) return;
            if (!ioFailed && nativeCandidatesReady && Now >= nextMapBind && settings.Layouts.Any(l => l != null && !l.RuntimeBound)) BindCurrentMap();
            foreach (var r in retainedRuns.Values.Where(r => ResetBelongsTo(reset, r)).ToArray()) RequestNativeRadiationCleanup(r);
        }
        private void RequestNativeRadiationCleanup(Run r)
        {
            if (!r.NativeResetObserved || !r.RadiationCleanupPending && !r.RadiationCleaned)
            { r.NativeResetObserved = true; r.RadiationCleanupPending = !r.RadiationCleaned; if (!Save(r)) return; }
            CleanupRetainedEnemies(r, "原生油井刷新（辐射开始或实际重置），残留活动科学家已清理。");
        }
        // BEGIN RETAINED ENEMY CLEANUP -- production cleanup exercised by effect-recording tests.
        private void CleanupRetainedEnemies(Run r, string notice)
        {
            if (!DispatchRunWorldValid(r)) return;
            if (r.NativeResetObserved && r.Progress.Phase == Phase.AwaitingLoot) Finish(r);
            if (r.RadiationCleaned)
            { if (r.RadiationCleanupPending) { r.RadiationCleanupPending = false; Save(r); } return; }
            if (r.Progress.IsUnfinished) Cancel(r, true, "native radiation/reset interrupted scheduled deliveries");
            if (!r.RadiationCleanupPending)
            { r.RadiationCleanupPending = true; if (!Save(r)) return; }
            QueueScene(r, SceneKind.Cleanup, notice: notice);
        }
        // END RETAINED ENEMY CLEANUP
        private bool IsActive(Run r) => r.Progress.IsUnfinished || r.Progress.Phase == Phase.Settling || r.Progress.Phase == Phase.AwaitingLoot || r.Progress.Phase == Phase.Looting;
        private Vector3 World(Run r, Point p) => r.Origin.Vector + Quaternion.Euler(0, r.Yaw, 0) * p.Vector;
        private BaseEntity Find(ulong id) => id == 0 ? null : BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity;
        private BaseEntity Matching(Run r, EntityRecord record)
        {
            if (record == null || !Rules.SameMap(r.MapId, SaveRestore.WipeId)) return null;
            var e = Find(record.Id);
            if (e == null || e.IsDestroyed || e.PrefabName != record.Prefab) return null;
            if (record.Kind == "main") return !r.NativeReleased && Vector3.Distance(e.transform.position, record.Position.Vector) <= 1f ? e : null;
            return e.OwnerID == r.Token ? e : null;
        }
        private Run Claim(BaseEntity e)
        {
            if (e == null || e.net == null || !owned.TryGetValue(e.net.ID.Value, out var owner)) return null;
            return Matching(owner.Run, owner.Record) == e ? owner.Run : null;
        }
        private EntityRecord OwnedRecord(Run r, ulong id, string kind = null)
        { return owned.TryGetValue(id, out var owner) && ReferenceEquals(owner.Run, r) && (kind == null || owner.Record.Kind == kind) ? owner.Record : null; }
        private void RememberOwned(Run r, EntityRecord record)
        {
            if (owned.TryGetValue(record.Id, out var previous))
            {
                if (ReferenceEquals(previous.Run, r) && ReferenceEquals(previous.Record, record)) return;
                ownedSweep.Remove(previous.SweepNode);
                if (previous.Record.LiveNode?.List != null) previous.Record.LiveNode.List.Remove(previous.Record.LiveNode);
            }
            var owner = new OwnedEntity { Run = r, Record = record, Id = record.Id };
            owner.SweepNode = ownedSweep.AddLast(owner); owned[record.Id] = owner;
            record.LiveNode = r.LiveEntities.AddLast(record);
            SceneRecordAdded(r);
        }
        private void ForgetOwned(Run r, ulong id)
        {
            if (!owned.TryGetValue(id, out var owner) || !ReferenceEquals(owner.Run, r)) return;
            owned.Remove(id); ownedSweep.Remove(owner.SweepNode);
            if (owner.Record.LiveNode?.List != null) owner.Record.LiveNode.List.Remove(owner.Record.LiveNode); owner.Record.LiveNode = null;
        }
        // BEGIN RIG OWNERSHIP SWEEP -- pure runtime retirement; durable claims are preserved.
        private void PruneOwned()
        {
            if (ownedSweeping) return;
            ownedSweepLastVisits = 0;
            if (unloading || data == null || !ReferenceEquals(instance, this) || !Rules.SameMap(data.MapId, SaveRestore.WipeId)) return;
            var state = data; string epoch = data.Epoch, map = SaveRestore.WipeId;
            DateTime created = SaveRestore.SaveCreatedTime; var seed = global::World.Seed; var size = global::World.Size;
            int remaining = Math.Min(128, ownedSweep.Count);
            ownedSweeping = true;
            var watch = ownedSweepClock; watch.Restart();
            try
            {
                while (remaining-- > 0 && ownedSweep.First != null)
                {
                    // Advance before native lookup: deletion, replacement or failure cannot starve later claims.
                    var node = ownedSweep.First; var owner = node.Value;
                    ownedSweep.RemoveFirst(); ownedSweep.AddLast(node);
                    ownedSweepLastVisits++; ownedSweepVisits++;
                    ulong id = owner.Id;
                    var entity = Find(id);
                    // A native boundary may unload, change worlds or replace this exact ownership.
                    if (unloading || !ReferenceEquals(instance, this) || !ReferenceEquals(data, state) || data.Epoch != epoch ||
                        SaveRestore.WipeId != map || SaveRestore.SaveCreatedTime != created || global::World.Seed != seed || global::World.Size != size) return;
                    if (entity == null && owned.TryGetValue(id, out var current) && ReferenceEquals(current, owner))
                    { ForgetOwned(owner.Run, id); ownedSweepRetired++; }
                    if (watch.Elapsed.TotalMilliseconds >= 2) break;
                }
            }
            catch (Exception error)
            {
                if (Now >= nextOwnedSweepWarning)
                { nextOwnedSweepWarning = Now + 30; PrintWarning("Oil-rig ownership sweep paused; claims preserved: " + error.Message); }
            }
            finally { watch.Stop(); ownedSweepMaxMs = Math.Max(ownedSweepMaxMs, watch.Elapsed.TotalMilliseconds); ownedSweeping = false; }
        }
        // END RIG OWNERSHIP SWEEP
        private void ClearOwnedClaims()
        {
            foreach (var owner in owned.Values) { owner.Run.LiveEntities.Clear(); owner.Record.LiveNode = null; }
            owned.Clear(); ownedSweep.Clear();
        }
        private void RestoreOwnedRecords()
        {
            ClearOwnedClaims();
            foreach (var r in data.Runs)
                if (Rules.SameMap(r.MapId, SaveRestore.WipeId))
                {
                    r.LiveEntities.Clear(); r.RewardRecords.Clear(); r.NpcRecords.Clear();
                    foreach (var record in r.Entities)
                    {
                        IndexSceneRecord(r, record);
                        if (Matching(r, record) != null) RememberOwned(r, record);
                    }
                }
        }
        private EntityRecord Record(Run r, BaseEntity e, string kind)
        {
            if (e == null || e.net == null) throw new Exception("Spawn did not establish network identity");
            var registered = OwnedRecord(r, e.net.ID.Value);
            if (registered != null) return registered;
            var existing = r.Entities.FirstOrDefault(x => x.Id == e.net.ID.Value);
            if (existing != null) return existing;
            if (kind != "main") e.OwnerID = r.Token;
            var rec = new EntityRecord { Id = e.net.ID.Value, Prefab = e.PrefabName, Kind = kind, Position = new Point(e.transform.position) };
            r.Entities.Add(rec); IndexSceneRecord(r, rec); RememberOwned(r, rec); DeferRunSave(r); return rec;
        }
        private void IndexSceneRecord(Run r, EntityRecord record)
        {
            if (record.Kind == "main" || record.Kind == "crate") r.RewardRecords.Add(record);
            else if (record.Kind == "npc") r.NpcRecords.Add(record);
        }
        private bool PositionIn(Run r, Vector3 position)
        {
            if (ZoneManager == null || !ZoneManager.IsLoaded) return false;
            return ZoneManager.Call("IsPositionInZone", r.ZoneId, position) is bool b && b;
        }
        private bool MemberIn(Run r, BasePlayer p) => p != null && !p.IsNpc && p.IsConnected && !p.IsDead() && r.Members.Contains(p.userID) && PositionIn(r, p.transform.position);
        private bool CreateZone(Run r)
        {
            var size = r.Layout.ZoneSize.Vector;
            var args = new[] { "name", "油井活动", "size", string.Format(CultureInfo.InvariantCulture, "{0} {1} {2}", size.x, size.y, size.z), "rotation", r.Yaw.ToString(CultureInfo.InvariantCulture) };
            return ZoneManager != null && ZoneManager.Call("CreateOrUpdateTemporaryZone", this, r.ZoneId, args, World(r, r.Layout.ZoneCenter)) is bool ok && ok;
        }
        private void EraseZone(Run r) { if (ZoneManager != null && ZoneManager.IsLoaded) ZoneManager.Call("EraseTemporaryZone", this, r.ZoneId); }
        private bool BoxContains(Run r, Vector3 position)
        {
            var local = Quaternion.Inverse(Quaternion.Euler(0, r.Yaw, 0)) * (position - World(r, r.Layout.ZoneCenter));
            var half = r.Layout.ZoneSize.Vector * 0.5f;
            return Math.Abs(local.x) <= half.x && Math.Abs(local.y) <= half.y && Math.Abs(local.z) <= half.z;
        }
        private bool CardsOk(object result) => result is Dictionary<string, object> d && d.TryGetValue("ok", out var ok) && ok is bool b && b;
        private string TierName(string tier) => new[] { "简单", "中等", "困难", "精英" }[Math.Max(0, Rules.TierIndex(tier))];
        private void Tell(Run r, string message)
        {
            foreach (var uid in r.Members) { var p = BasePlayer.FindByID(uid); if (p != null && p.IsConnected) SendReply(p, "[油井] " + message); }
        }
        private void Notice(BasePlayer p, string text)
        {
            if (p == null) return;
            double next; if (noticeAt.TryGetValue(p.userID, out next) && next > Now) return;
            noticeAt[p.userID] = Now + 3; SendReply(p, text);
        }

        private object OnCardSwipe(CardReader reader, Keycard keycard, BasePlayer player)
        {
            var item = keycard?.GetItem();
            var tier = OilRigCards?.Call("IdentifyCard", item) as string;
            if (tier == null)
            {
                if (item?.info?.shortname == "keycard_red" && data.KnownCardSkins.ContainsKey(item.skin))
                { Notice(player, "油井活动暂不可用，卡未消耗，请联系管理员。"); return false; }
                return null; // Do not confiscate arbitrary skinned red cards when the card module is absent.
            }
            if (!settings.Enabled || (!settings.ProtectionAndLootIntegrationVerified && !settings.AllowUnverifiedTesting) || !Dependencies()) { Notice(player, "油井活动暂不可用，活动卡未消耗。"); return false; }
            try { Start(reader, keycard, player, item, tier); }
            catch (Exception e) { PrintError("Start rejected: " + e.Message); Notice(player, "开场未完成，请输入 /oilrig 查看状态；结果不明时联系管理员。"); }
            return false; // Event cards never fall through to vanilla durability consumption.
        }
        private void Start(CardReader reader, Keycard keycard, BasePlayer player, Item item, string tier)
        {
            if (player == null || player.IsDead() || item == null || item.amount < 1 || item.parent == null || item.parent.playerOwner != player || item.conditionNormalized <= 0 || keycard.accessLevel != 3 || reader == null || reader.accessLevel != 3 || !reader.IsPowered() || reader.IsOn() || reader.IsInvoking(reader.GrantCard) || reader.IsInvoking(reader.FailCard) || Vector3.Distance(player.transform.position, reader.transform.position) > 3f) throw new Exception("Invalid card ownership or reader prerequisites");
            int tierIndex = Rules.TierIndex(tier); if (tierIndex < 0) throw new Exception("Unknown tier");
            Layout layout = null; MonumentInfo monument = null;
            foreach (var candidate in settings.Layouts.Where(x => x != null && x.RuntimeBound && (x.Verified || settings.AllowUnverifiedTesting) && x.MapId == SaveRestore.WipeId))
            {
                var m = Monuments.FirstOrDefault(x => x.name == candidate.MonumentPrefab && Vector3.Distance(x.transform.position, candidate.MonumentPosition.Vector) < 1f);
                if (m != null && Vector3.Distance(reader.transform.position, m.transform.TransformPoint(candidate.Reader.Vector)) <= candidate.MatchTolerance)
                { if (layout != null) throw new Exception("Ambiguous reader layout"); layout = candidate; monument = m; }
            }
            if (layout == null) { Notice(player, "此入口暂不能开启活动，卡未消耗，请联系管理员。"); return; }
            if (sites.ContainsKey(layout.Id)) { Notice(player, "这座油井已有活动，卡未消耗，请等待活动结束。"); return; }
            if (activeRuns.Count >= settings.MaxConcurrent) { Notice(player, "全服油井活动已满，卡未消耗，请稍后再试。"); return; }
            int perWave = layout.Large ? 10 : 6, crates = Rules.Crates(layout.Large, tierIndex);
            ValidateLayout(layout, perWave, crates);
            // Reserve the entire finite payload before debit; dispatch never silently omits a wave.
            int planned = Rules.Waves(layout.Large, tierIndex) * perWave;
            if (ReservedNpcCapacity() + planned > settings.MaxLivingNpcs) { Notice(player, "全服油井活动已满，卡未消耗，请稍后再试。"); return; }
            var r = new Run { Id = Guid.NewGuid().ToString("N"), SiteId = layout.Id, MapId = SaveRestore.WipeId, Tier = tier, Owner = player.userID,
                Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0), Origin = new Point(monument.transform.position), Yaw = monument.transform.eulerAngles.y,
                Layout = JsonConvert.DeserializeObject<Layout>(JsonConvert.SerializeObject(layout)), CardUid = item.uid.Value, BeforeAmount = item.amount,
                Progress = new Progress { Waves = Rules.Waves(layout.Large, tierIndex), PerWave = perWave, Phase = Phase.AwaitingActivation, ActivationUntil = Now + 1200 } };
            r.ZoneId = "OilRigWaves:" + r.MapId + ":" + r.Id;
            var team = RelationshipManager.ServerInstance.FindPlayersTeam(player.userID);
            r.Members = team == null ? new List<ulong> { player.userID } : team.members.ToList();
            if (!r.Members.Contains(player.userID)) r.Members.Add(player.userID);
            if (BasePlayer.activePlayerList.Any(p => !p.IsNpc && !r.Members.Contains(p.userID) && BoxContains(r, p.transform.position))) { Notice(player, "油井上还有其他玩家，卡未消耗；请等他们离开后再试。"); return; }
            var boxes = nativeCrates.Where(c => !c.IsDestroyed && c.PrefabName == layout.NativeMainPrefab).ToArray();
            var mapMonuments = Monuments.ToArray();
            var main = FindNativeMain(boxes, monument, mapMonuments, layout.NativeMainPrefab, World(r, layout.MainCrate), layout.MatchTolerance);
            if (main == null)
            { Notice(player, "主密码箱尚未就绪，卡未消耗；请等待油井刷新，仍无法开启时联系管理员。"); return; }
            if (HasExtraCrate(boxes, main, layout.NativeMainPrefab, c => BoxContains(r, c.transform.position) || HasMapSpawnLink(c, monument, mapMonuments)))
            { Notice(player, "油井箱子状态异常，卡未消耗，请联系管理员。"); return; }
            var door = NearEntity<Door>(World(r, layout.Door), layout.MatchTolerance);
            if (main == null || main.IsBeingHacked() || main.IsFullyHacked() || main.HasBeenLooted() || main.inventory == null || door == null || door.IsOpen()) { Notice(player, "主箱或红卡房尚未就绪，卡未消耗，请等待油井刷新。"); return; }
            if (nativeNpcs.Any(n => !n.IsDestroyed && !n.IsDead() && n.PrefabName == layout.HeavyPassengerPrefab && BoxContains(r, n.transform.position))) { Notice(player, "油井上还有重装科学家，卡未消耗，请清理后再试。"); return; }
            if (CH47HelicopterAIController.activeScientistCH47s.Any(h => h != null && !h.IsDestroyed && (Vector3.Distance(h.landingTarget, World(r, layout.Landing)) < 100 || BoxContains(r, h.transform.position)))) { Notice(player, "已有运输机正在增援，卡未消耗，请等待增援结束。"); return; }
            // All reversible reservations precede card consumption. No main-crate loot population here.
            if (!Rules.Reserve(startingSites, r.SiteId)) { Notice(player, "油井正在开场，卡未消耗，请稍后查看 /oilrig。"); return; }
            try
            {
            if (!CreateZone(r)) throw new Exception("ZoneManager refused temporary zone");
            if (!CardsOk(OilRigCards.Call("RegisterEventCrate", main, r.Id, "oilrig", tier))) { EraseZone(r); throw new Exception("Native crate card source cannot be safely converted"); }
            r.NativeRegistered = true; r.MainId = main.net.ID.Value;
            r.NativeRefreshMin = main.minSecondsBetweenRefresh; r.NativeRefreshMax = main.maxSecondsBetweenRefresh;
            r.NativeRefreshRemaining = Math.Max(1f, (float)LootTimerLength.GetValue(main) - (Time.time - (float)LootTimerStart.GetValue(main)));
            r.NativeHacking = main.IsBeingHacked(); r.NativeHacked = main.IsFullyHacked(); r.NativeLootable = main.isLootable; r.NativeDecay = main.shouldDecay;
            Record(r, main, "main");
            sites[r.SiteId] = r; data.Runs.Add(r);
            if (!Save(r)) { Cancel(r, false, "pre-consume persistence fault"); return; }
            try
            {
                item.UseItem(1);
                if (item.amount != Math.Max(0, r.BeforeAmount - 1)) throw new Exception("Card debit amount cannot be proven");
                r.Progress.Consumed = true;
                if (!Save(r)) throw new Exception("Card debit persistence fault");
                LockCrate(main);
                reader.GrantCard();
                if (!Save(r)) throw new Exception("Scene persistence fault");
                Tell(r, TierName(tier) + "活动卡已消耗，固定队伍预留20分钟。队员开始破解主箱才开战；预留到期放弃不退卡。");
                Display(r);
            }
            catch (Exception e) { Cancel(r, true, "start fault: " + e.Message); }
            }
            finally
            {
                startingSites.Remove(r.SiteId);
                if (!runPositions.ContainsKey(r.Id))
                {
                    if (r.NativeRegistered) OilRigCards?.Call("CancelEventCrate", main, r.Id);
                    EraseZone(r);
                }
            }
        }
        // BEGIN NATIVE CRATE SELECTION -- production provenance/filtering exercised with offline entity doubles.
        private static readonly FieldInfo SpawnInstanceEntity = typeof(SpawnPointInstance).GetField("Entity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo SpawnInstanceUser = typeof(SpawnPointInstance).GetField("parentSpawnPointUser", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo SpawnInstancePoint = typeof(SpawnPointInstance).GetField("parentSpawnPoint", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        // Locally adapted from OilRigCards.HasMapSpawnLink; additionally require this exact oil rig.
        private static bool HasMapSpawnLink(LootContainer crate, MonumentInfo expected, IEnumerable<MonumentInfo> monuments)
        {
            if (crate == null || expected == null || monuments == null || !monuments.Contains(expected) || SpawnInstanceEntity == null || SpawnInstanceUser == null || SpawnInstancePoint == null) return false;
            var instance = crate.GetComponent<SpawnPointInstance>();
            if (instance == null || !ReferenceEquals(SpawnInstanceEntity.GetValue(instance), crate)) return false;
            var group = SpawnInstanceUser.GetValue(instance) as SpawnGroup;
            var point = SpawnInstancePoint.GetValue(instance) as BaseSpawnPoint;
            return group != null && point != null && group.Monument == expected &&
                group.transform.IsChildOf(expected.transform) && point.transform.IsChildOf(group.transform) && group.SpawnInstances.Contains(instance);
        }
        private static HackableLockedCrate FindNativeMain(IEnumerable<HackableLockedCrate> candidates, MonumentInfo monument, IEnumerable<MonumentInfo> monuments, string prefab, Vector3 point, float tolerance)
        {
            var found = candidates.Where(c => c != null && !c.IsDestroyed && c.PrefabName == prefab &&
                Vector3.Distance(c.transform.position, point) <= tolerance && HasMapSpawnLink(c, monument, monuments)).Take(2).ToArray();
            return found.Length == 1 ? found[0] : null;
        }
        private static bool HasExtraCrate(IEnumerable<HackableLockedCrate> candidates, HackableLockedCrate main, string prefab, Func<HackableLockedCrate, bool> belongsToPlatform)
        {
            return candidates.Any(c => c != null && !c.IsDestroyed && c != main && c.PrefabName == prefab && belongsToPlatform(c));
        }
        // END NATIVE CRATE SELECTION

        private T NearEntity<T>(Vector3 point, float tolerance) where T : BaseEntity
        {
            var found = NativeCandidates<T>().Where(e => !e.IsDestroyed && Vector3.Distance(e.transform.position, point) <= tolerance).Take(2).ToArray();
            return found.Length == 1 ? found[0] : null;
        }
        private static bool FinitePoint(Point p) => p != null && !float.IsNaN(p.X) && !float.IsNaN(p.Y) && !float.IsNaN(p.Z) &&
            !float.IsInfinity(p.X) && !float.IsInfinity(p.Y) && !float.IsInfinity(p.Z);
        private void ValidateLayout(Layout l, int people, int crates)
        {
            if (string.IsNullOrWhiteSpace(l.Id) || l.MatchTolerance <= 0 || l.MatchTolerance > 3 || l.ZoneSize == null || l.ZoneSize.X < 10 || l.ZoneSize.Y < 10 || l.ZoneSize.Z < 10 || l.Crates == null || l.Crates.Count < crates || (l.ValidatedSeats < people && !settings.AllowUnverifiedTesting) || string.IsNullOrWhiteSpace(l.NativeMainPrefab) || string.IsNullOrWhiteSpace(l.CratePrefab) || string.IsNullOrWhiteSpace(l.Ch47Prefab) || string.IsNullOrWhiteSpace(l.HeavyPassengerPrefab)) throw new Exception("Unverified or incomplete map layout");
            if (float.IsNaN(l.MatchTolerance) || float.IsInfinity(l.MatchTolerance) ||
                float.IsNaN(l.LandingClearance) || float.IsInfinity(l.LandingClearance) || l.LandingClearance <= 0 ||
                new[] { l.Reader, l.MainCrate, l.Door, l.ZoneCenter, l.ZoneSize, l.Landing, l.Approach }.Any(p => !FinitePoint(p)) ||
                l.Crates.Any(p => !FinitePoint(p))) throw new Exception("Nonfinite or missing local map point");
            var plane = GameManager.server.FindPrefab(l.Ch47Prefab)?.GetComponent<CH47HelicopterAIController>();
            var crate = GameManager.server.FindPrefab(l.CratePrefab)?.GetComponent<HackableLockedCrate>();
            if (GameManager.server.FindPrefab(l.NativeMainPrefab)?.GetComponent<HackableLockedCrate>() == null || plane == null || crate == null || !crate.initialLootSpawn || plane.dismountablePrefab.resourcePath != l.HeavyPassengerPrefab || !(plane.dismountablePrefab.GetEntity() is HumanNPC) || plane.mountPoints.Count < people) throw new Exception("Prefab, supported NPC brain, or passenger capacity mismatch");
            // HumanNPC is the verified target-hook path. Other NPC generations require an explicit adapter.
        }
        private void SceneNativeBoundary() { if (sceneExecuting != null) RequireScene(sceneExecuting); }
        private void PauseOrdinaryRefresh(HackableLockedCrate c)
        {
            CancelLootTimer.Invoke(c, null); SceneNativeBoundary(); c.minSecondsBetweenRefresh = 0; c.maxSecondsBetweenRefresh = 0;
        }
        private void ResumeOrdinaryRefresh(Run r, HackableLockedCrate c)
        {
            c.minSecondsBetweenRefresh = r.NativeRefreshMin; c.maxSecondsBetweenRefresh = r.NativeRefreshMax;
            if (c.shouldRefreshContents) { StartLootTimer.Invoke(c, new object[] { (float?)r.NativeRefreshRemaining }); SceneNativeBoundary(); }
        }
        private void LockCrate(HackableLockedCrate c)
        {
            PauseOrdinaryRefresh(c);
            c.CancelInvoke(c.HackProgress); SceneNativeBoundary(); c.shouldDecay = false; c.CancelInvoke(c.DelayedDestroy); SceneNativeBoundary();
            using (var flags = c.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate)) { flags.Set(HackableLockedCrate.Flag_Hacking, false); flags.Set(HackableLockedCrate.Flag_FullyHacked, false); }
            SceneNativeBoundary(); c.isLootable = false;
        }
        private void UnlockCrate(HackableLockedCrate c)
        {
            PauseOrdinaryRefresh(c);
            c.CancelInvoke(c.HackProgress); SceneNativeBoundary();
            using (var flags = c.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate)) { flags.Set(HackableLockedCrate.Flag_Hacking, false); flags.Set(HackableLockedCrate.Flag_FullyHacked, true); }
            SceneNativeBoundary(); c.isLootable = true; c.SendNetworkUpdate(); SceneNativeBoundary();
        }
        private int ReservedNpcCapacity()
        {
            long reserved = 0;
            foreach (var r in activeRuns.Values)
                if (r.Progress.IsUnfinished) reserved += Math.Max(0L, (long)r.Progress.Waves * r.Progress.PerWave);
            foreach (var r in retainedRuns.Values)
            {
                if (r.Progress.IsUnfinished || r.RadiationCleaned) continue;
                foreach (var record in r.NpcRecords)
                {
                    var npc = Matching(r, record) as HumanNPC;
                    if (npc != null && !npc.IsDead()) reserved++;
                }
            }
            return (int)Math.Min(int.MaxValue, reserved);
        }
        private bool CombatEnabled(Run r) => !r.RadiationCleaned && !r.LootSuspended && ProtectionDependencies() && r.Progress.CombatOpen;
        // BEGIN RIG DISPATCH WORK -- main-thread queue; native units and fsync are not preemptible.
        private const int MaxDispatches = 8, MaxDispatchVehicles = 4096;
        private sealed class DispatchWork
        {
            public State State; public Run Run; public Progress Progress; public Phase Phase;
            public string Map, Epoch, World, PlanePrefab, PassengerPrefab; public ulong Token;
            public int PerWave, Waves; public long Deadline;
            public Delivery Delivery; public BaseEntity CreatedPlane, CreatedPassenger; public CH47HelicopterAIController Plane; public HumanNPC Passenger, CapturedPassenger; public int CapturedCount;
            public bool ManifestReady, InStep, CreationClaimed; public IEnumerator<int> Steps;
        }
        private readonly Dictionary<string, DispatchWork> dispatches = new Dictionary<string, DispatchWork>();
        private readonly Queue<DispatchWork> dispatchQueue = new Queue<DispatchWork>();
        private readonly Dictionary<CH47HelicopterAIController, DispatchWork> boardingPlanes = new Dictionary<CH47HelicopterAIController, DispatchWork>();
        private DispatchWork launchingDispatch, boardingDispatch, dispatchExecuting;
        private static DispatchWork dispatchCreationScope;
        private static int dispatchCreationDepth;
        private struct DispatchCreationState { public DispatchWork Work; public int PreviousDepth; public bool Direct; }
        private static void BeforeDispatchCreation(out DispatchCreationState __state)
        {
            __state = default(DispatchCreationState);
            var work = dispatchCreationScope;
            if (work == null) return; // Global CreateEntity: no lookup/reflection outside native boarding.
            __state.Work = work; __state.PreviousDepth = dispatchCreationDepth++;
            __state.Direct = __state.PreviousDepth == 0 && !work.CreationClaimed;
            if (__state.Direct) work.CreationClaimed = true;
        }
        private static void CaptureDispatchCreation(BaseEntity __result, DispatchCreationState __state)
        {
            if (!__state.Direct || __state.Work == null) return;
            var work = __state.Work; work.CreatedPassenger = __result;
            if (__result is HumanNPC npc && npc.PrefabName == work.PassengerPrefab)
            { work.CapturedPassenger = npc; work.CapturedCount++; }
        }
        private static void AfterDispatchCreation(DispatchCreationState __state)
        { if (__state.Work != null) dispatchCreationDepth = __state.PreviousDepth; }
        private bool dispatchScheduled, dispatchMapFault;
        private int dispatchGeneration, dispatchTicket, dispatchFrame = -1, dispatchCompleted, dispatchSlices;
        private long dispatchVehicleVisits;
        private double dispatchMaxMs, dispatchPreparationMaxMs;
        private static string DispatchWorld() => SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) + ":" + global::World.Seed + ":" + global::World.Size + ":" + SaveRestore.WipeId;
        private bool DispatchCurrent(DispatchWork work) => work != null && !unloading && ReferenceEquals(instance, this) &&
            ReferenceEquals(data, work.State) && data.Epoch == work.Epoch && dispatches.TryGetValue(work.Run.Id, out var current) && ReferenceEquals(current, work) &&
            runPositions.TryGetValue(work.Run.Id, out int index) && index >= 0 && index < data.Runs.Count && ReferenceEquals(data.Runs[index], work.Run) &&
            ReferenceEquals(work.Run.Progress, work.Progress) && work.Run.Progress.Phase == work.Phase && !work.Run.Closing;
        private bool DispatchSameWorld(DispatchWork work) => ReferenceEquals(data, work.State) && data.Epoch == work.Epoch &&
            data.MapId == work.Map && work.Run.MapId == work.Map && Rules.SameMap(work.Map, SaveRestore.WipeId) && work.World == DispatchWorld();
        private bool DispatchWorldValid(DispatchWork work)
        {
            if (DispatchSameWorld(work)) return true;
            if (ReferenceEquals(instance, this) && ReferenceEquals(data, work.State))
            {
                if (!dispatchMapFault) PrintError("Rig dispatch world changed: " + work.Run.Id + "; expected=" + work.World + "; current=" + DispatchWorld() + "; old identities retained for review");
                dispatchMapFault = ioFailed = true;
            }
            return false;
        }
        private bool DispatchPersistenceWorldValid()
        {
            if (dispatchMapFault) return false;
            if (!ScenePersistenceWorldValid()) return false;
            var work = boardingDispatch ?? launchingDispatch;
            if (work == null && dispatches.Count != 0) work = dispatches.Values.First();
            return work == null || DispatchWorldValid(work);
        }
        private bool DispatchRunWorldValid(Run r)
        {
            if (dispatchMapFault) return false;
            if (sceneExecuting != null && ReferenceEquals(sceneExecuting.Run, r) && !SceneIdentity(sceneExecuting, false))
            { if (!SceneSameWorld(sceneExecuting)) dispatchMapFault = ioFailed = true; return false; }
            return !dispatches.TryGetValue(r.Id, out var work) || !ReferenceEquals(work.Run, r) || DispatchWorldValid(work);
        }
        private void EnsureDispatch(DispatchWork work)
        {
            if (!DispatchWorldValid(work)) throw new OperationCanceledException("Rig dispatch world changed");
            if (!DispatchCurrent(work)) throw new OperationCanceledException("Retired rig dispatch");
            if (work.Run.Token != work.Token || work.Progress.PerWave != work.PerWave || work.Progress.Waves != work.Waves ||
                work.Run.Layout.Ch47Prefab != work.PlanePrefab || work.Run.Layout.HeavyPassengerPrefab != work.PassengerPrefab)
            { ioFailed = true; throw new OperationCanceledException("Rig dispatch identity changed; retained for review"); }
            if (ioFailed) throw new Exception("Dispatch storage unavailable");
        }
        private object CanMountEntity(BasePlayer player, BaseMountable seat)
        {
            if (player == null || player.IsNpc || seat == null) return null;
            var plane = seat as CH47HelicopterAIController ?? seat.VehicleParent() as CH47HelicopterAIController;
            if (plane == null || !boardingPlanes.TryGetValue(plane, out var work) || !ReferenceEquals(work.Plane, plane) ||
                work.ManifestReady || plane.OwnerID != work.Token || !DispatchCurrent(work) || !DispatchSameWorld(work)) return null;
            return false;
        }
        private void StopDispatch(Run r)
        {
            if (r != null && dispatches.TryGetValue(r.Id, out var work) && ReferenceEquals(work.Run, r))
                StopDispatch(work);
        }
        private void StopDispatch(DispatchWork work)
        {
            if (dispatches.TryGetValue(work.Run.Id, out var current) && ReferenceEquals(current, work))
            {
                dispatches.Remove(work.Run.Id);
                if (!ReferenceEquals(work.Plane, null) && boardingPlanes.TryGetValue(work.Plane, out var boarding) && ReferenceEquals(boarding, work)) boardingPlanes.Remove(work.Plane);
                if (!work.InStep) work.Steps?.Dispose();
            }
        }
        private void StopDispatches()
        {
            dispatchGeneration++; dispatchScheduled = false;
            foreach (var work in dispatches.Values) if (!work.InStep) work.Steps?.Dispose();
            dispatches.Clear(); dispatchQueue.Clear(); boardingPlanes.Clear();
        }
        private void Dispatch(Run r)
        {
            if (unloading || dispatchMapFault || r == null || dispatches.ContainsKey(r.Id) || !r.Progress.IsBattle || Now < r.Progress.NextWaveAt || r.Progress.Wave >= r.Progress.Waves) return;
            if (dispatches.Count >= MaxDispatches) { Cancel(r, true, "dispatch queue capacity exceeded"); return; }
            var work = new DispatchWork { State = data, Run = r, Progress = r.Progress, Phase = r.Progress.Phase, Map = r.MapId,
                Epoch = data.Epoch, World = DispatchWorld(), Token = r.Token, PlanePrefab = r.Layout.Ch47Prefab, PassengerPrefab = r.Layout.HeavyPassengerPrefab,
                PerWave = r.Progress.PerWave, Waves = r.Progress.Waves,
                Deadline = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(settings.DeliveryTimeoutSeconds * (double)System.Diagnostics.Stopwatch.Frequency) };
            work.Steps = DispatchSteps(work).GetEnumerator(); dispatches.Add(r.Id, work); dispatchQueue.Enqueue(work); ScheduleDispatches();
        }
        private void ScheduleDispatches()
        {
            if (unloading || dispatchMapFault || dispatchScheduled || dispatchQueue.Count == 0) return;
            dispatchScheduled = true; int generation = dispatchGeneration, ticket = ++dispatchTicket;
            timer.Once(0.02f, () => ContinueDispatches(generation, ticket));
        }
        private void ContinueDispatches(int generation, int ticket)
        {
            if (unloading || generation != dispatchGeneration || ticket != dispatchTicket || !dispatchScheduled) return;
            dispatchScheduled = false;
            if (dispatchMapFault) { StopDispatches(); return; }
            if (dispatchFrame == Time.frameCount) { ScheduleDispatches(); return; }
            dispatchFrame = Time.frameCount;
            for (int skipped = 0; dispatchQueue.Count > 0 && skipped < MaxDispatches; skipped++)
            {
                var work = dispatchQueue.Peek();
                if (!DispatchWorldValid(work)) { StopDispatches(); break; }
                if (!DispatchCurrent(work)) { dispatchQueue.Dequeue(); StopDispatch(work); continue; }
                if (!RewardFrameBudget.TryTake(Time.frameCount)) break;
                dispatchQueue.Dequeue(); dispatchSlices++; var clock = System.Diagnostics.Stopwatch.StartNew(); dispatchExecuting = work;
                try
                {
                    EnsureDispatch(work);
                    if (!Dependencies()) throw new Exception("Dependencies unavailable during dispatch");
                    EnsureDispatch(work);
                    if (System.Diagnostics.Stopwatch.GetTimestamp() >= work.Deadline) throw new Exception("Dispatch exceeded delivery time budget");
                    double before = work.Progress.EmptySince;
                    string expiry = TickProgress(work.Run, Now, work.Run.Members.Any(id => MemberIn(work.Run, BasePlayer.FindByID(id))));
                    EnsureDispatch(work);
                    if (expiry != null) { Cancel(work.Run, expiry == "delivery fault", expiry); continue; }
                    if (before != work.Progress.EmptySince && !Save(work.Run)) throw new Exception("Cannot persist dispatch absence state");
                    EnsureDispatch(work);
                    bool more;
                    work.InStep = true;
                    try { more = work.Steps.MoveNext(); }
                    finally { work.InStep = false; }
                    EnsureDispatch(work);
                    if (more) dispatchQueue.Enqueue(work);
                    else { dispatchCompleted++; StopDispatch(work); }
                }
                catch (OperationCanceledException error)
                {
                    if (ioFailed && !dispatchMapFault) PrintError(error.Message);
                    StopDispatch(work); RetireDispatchTail(work);
                }
                catch (Exception error)
                {
                    bool sameWorld = DispatchWorldValid(work);
                    bool current = DispatchCurrent(work) && sameWorld;
                    if (current)
                    {
                        try { Cancel(work.Run, true, "delivery fault: " + error.Message); }
                        catch (Exception cleanup) { PrintError("Dispatch cancellation needs review: " + cleanup.Message); }
                    }
                    StopDispatch(work); RetireDispatchTail(work);
                }
                finally
                {
                    if (!dispatches.TryGetValue(work.Run.Id, out var current) || !ReferenceEquals(current, work)) work.Steps?.Dispose();
                    dispatchMaxMs = Math.Max(dispatchMaxMs, clock.Elapsed.TotalMilliseconds);
                    dispatchExecuting = null;
                    if (unloadDeferred) { unloadDeferred = false; CompleteUnload(); }
                }
                break; // One complete native/persistence unit per shared frame, across every rig.
            }
            if (dispatchMapFault) StopDispatches(); else ScheduleDispatches();
        }
        private void RetireDispatchTail(DispatchWork work)
        {
            // A synchronous hook can cancel before OnEntitySpawned records a native return.
            // Only these exact returned objects in the same frozen world may be retired.
            if (!DispatchWorldValid(work)) return;
            foreach (var entity in new BaseEntity[] { work.CreatedPassenger, work.CapturedPassenger, work.Passenger, work.CreatedPlane, work.Plane })
            {
                if (entity == null || entity.IsDestroyed || entity.OwnerID != 0 && entity.OwnerID != work.Token ||
                    entity.PrefabName != (ReferenceEquals(entity, work.CreatedPlane) || ReferenceEquals(entity, work.Plane) ? work.PlanePrefab : work.PassengerPrefab) ||
                    entity.net != null && OwnedRecord(work.Run, entity.net.ID.Value) != null) continue;
                try
                {
                    if (entity is CH47HelicopterAIController plane)
                    {
                        var automatic = (Action)Delegate.CreateDelegate(typeof(Action), plane, AutoPassengers);
                        plane.CancelInvoke(automatic); plane.CancelInvoke(plane.SpawnScientists);
                    }
                    if (!DispatchWorldValid(work) || !runPositions.TryGetValue(work.Run.Id, out int runIndex) || !ReferenceEquals(data.Runs[runIndex], work.Run)) return;
                    if (entity.net != null)
                    {
                        entity.OwnerID = work.Token;
                        Record(work.Run, entity, entity is CH47HelicopterAIController ? "plane" : "npc");
                        work.Run.CleanupPending = true; work.Run.CleanupSuccess = false;
                        if (Save(work.Run)) QueueScene(work.Run, SceneKind.Cleanup);
                    }
                    else
                    {
                        // A not-yet-spawned exact return has no durable net identity. Only
                        // a leaf can be retired here; never recursively kill unknown children.
                        if (entity.children != null && entity.children.Count != 0) throw new Exception("Unspawned dispatch object has children; retained for review");
                        entity.Kill();
                        if (!DispatchWorldValid(work)) return;
                        if (!entity.IsDestroyed) throw new Exception("Native Kill did not retire exact object");
                    }
                }
                catch (Exception error)
                {
                    ioFailed = true;
                    PrintError("Late dispatch object retained for review: run=" + work.Run.Id + "; map=" + work.World + "; id=" + entity.net?.ID.Value + "; prefab=" + entity.PrefabName + "; token=" + entity.OwnerID + "; " + error.Message);
                }
            }
        }
        private IEnumerable<int> DispatchSteps(DispatchWork work)
        {
            var r = work.Run; EnsureDispatch(work);
            var preparation = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // Exact live landing rule is atomic with this dispatch decision. Cap its
                // indexed candidates; do not reuse positions collected in earlier frames.
                if (nativeVehicles.Count > MaxDispatchVehicles) throw new Exception("Landing vehicle candidate capacity exceeded");
                foreach (var vehicle in nativeVehicles)
                {
                    dispatchVehicleVisits++;
                    if (!vehicle.IsDestroyed && Claim(vehicle) != r && Vector3.Distance(vehicle.transform.position, World(r, r.Layout.Landing)) < r.Layout.LandingClearance) throw new Exception("Landing pad occupied by unrelated vehicle");
                }
                var zone = CH47LandingZone.GetClosest(World(r, r.Layout.Landing));
                EnsureDispatch(work);
                if (zone == null || Vector3.Distance(zone.transform.position, World(r, r.Layout.Landing)) > r.Layout.MatchTolerance) throw new Exception("Landing zone no longer matches layout");
                if (!r.Progress.Dispatch(Now, settings.DeliveryTimeoutSeconds)) yield break;
                work.Phase = r.Progress.Phase; work.Delivery = r.Progress.Deliveries.Last();
                if (!Save(r)) throw new Exception("Wave state could not be persisted");
            }
            finally { dispatchPreparationMaxMs = Math.Max(dispatchPreparationMaxMs, preparation.Elapsed.TotalMilliseconds); }
            yield return 1;
            EnsureDispatch(work);
            var delivery = work.Delivery;
            // Distinct holding positions and the original front/rear boarding distribution.
            var approach = r.Layout.Approach.Vector - r.Layout.Landing.Vector;
            var horizontal = new Vector3(approach.x, 0, approach.z);
            if (horizontal.sqrMagnitude < 1f) horizontal = Vector3.forward;
            horizontal = Quaternion.Euler(0, 360f * (delivery.Number - 1) / work.Waves, 0) * horizontal.normalized * Math.Max(180f, horizontal.magnitude);
            var holding = World(r, new Point(r.Layout.Landing.Vector + horizontal + Vector3.up * Math.Max(70f, approach.y)));
            delivery.HoldX = holding.x; delivery.HoldY = holding.y; delivery.HoldZ = holding.z;
            // Recheck current occupancy immediately before Create; the prior intent was a different frame.
            if (nativeVehicles.Count > MaxDispatchVehicles) throw new Exception("Landing vehicle candidate capacity exceeded");
            foreach (var vehicle in nativeVehicles)
            {
                dispatchVehicleVisits++;
                if (!vehicle.IsDestroyed && Claim(vehicle) != r && Vector3.Distance(vehicle.transform.position, World(r, r.Layout.Landing)) < r.Layout.LandingClearance) throw new Exception("Landing pad occupied by unrelated vehicle");
            }
            var currentZone = CH47LandingZone.GetClosest(World(r, r.Layout.Landing)); EnsureDispatch(work);
            if (currentZone == null || Vector3.Distance(currentZone.transform.position, World(r, r.Layout.Landing)) > r.Layout.MatchTolerance) throw new Exception("Landing zone no longer matches layout");
            work.CreatedPlane = GameManager.server.CreateEntity(work.PlanePrefab, holding, Quaternion.Euler(0, r.Yaw, 0));
            var heli = work.CreatedPlane as CH47HelicopterAIController;
            work.Plane = heli; EnsureDispatch(work);
            if (heli == null) throw new Exception("CH47 creation failed");
            heli.OwnerID = work.Token; boardingPlanes[heli] = work;
            heli.SetLandingTarget(currentZone.transform.position); EnsureDispatch(work);
            var previousLaunch = launchingDispatch; launchingDispatch = work;
            try { heli.Spawn(); }
            finally { launchingDispatch = previousLaunch; }
            EnsureDispatch(work);
            Record(r, heli, "plane"); delivery.PlaneId = heli.net.ID.Value; r.PlaneId = delivery.PlaneId;
            var automatic = (Action)Delegate.CreateDelegate(typeof(Action), heli, AutoPassengers);
            heli.CancelInvoke(automatic); heli.CancelInvoke(heli.SpawnScientists);
            if (heli.mountPoints.Count < work.PerWave || heli.dismountablePrefab.resourcePath != work.PassengerPrefab) throw new Exception("Aircraft seats or payload changed");
            if (!Save(r)) throw new Exception("Aircraft identity could not be persisted");
            yield return 1;
            for (int i = 0; i < work.PerWave; i++)
            {
                EnsureDispatch(work);
                if (Matching(r, OwnedRecord(r, delivery.PlaneId, "plane")) != heli || r.Progress.Deliveries.Last() != delivery) throw new Exception("Aircraft or delivery changed while boarding");
                int before = delivery.Expected.Count; work.Passenger = null; work.CreatedPassenger = null; work.CapturedPassenger = null; work.CapturedCount = 0; work.CreationClaimed = false;
                var previousPassengers = spawningPassengers; var previousBoarding = boardingDispatch; var previousCreation = dispatchCreationScope; int previousDepth = dispatchCreationDepth;
                spawningPassengers = r; boardingDispatch = work; dispatchCreationScope = work; dispatchCreationDepth = 0;
                try
                {
                    // BEGIN PASSENGER BOARDING -- original native front/rear arguments.
                    float entryDistance = i == r.Progress.PerWave - 1 ? -15f : 10f;
                    heli.SpawnPassenger(heli.transform.position + heli.transform.forward * entryDistance);
                    // END PASSENGER BOARDING
                }
                finally { spawningPassengers = previousPassengers; boardingDispatch = previousBoarding; dispatchCreationScope = previousCreation; dispatchCreationDepth = previousDepth; }
                EnsureDispatch(work);
                var npc = work.Passenger;
                if (npc == null || work.CapturedCount != 1 || !ReferenceEquals(work.CapturedPassenger, npc) || delivery.Expected.Count != before + 1 || !delivery.Expected.Contains(npc.net.ID.Value) ||
                    Matching(r, OwnedRecord(r, npc.net.ID.Value, "npc")) != npc || npc.GetMountedVehicle() != heli) throw new Exception("Passenger did not board; no teleport fallback");
                if (!Save(r)) throw new Exception("Passenger identity could not be persisted");
                yield return 1;
            }
            EnsureDispatch(work);
            if (delivery.Expected.Count != work.PerWave) throw new Exception("Passenger count differs from requested wave");
            foreach (var id in delivery.Expected)
            {
                var npc = Find(id) as HumanNPC;
                if (npc == null || Matching(r, OwnedRecord(r, id, "npc")) != npc || npc.GetMountedVehicle() != heli) throw new Exception("Passenger did not board; no teleport fallback");
            }
            if (!Save(r)) throw new Exception("Passenger identities could not be persisted");
            EnsureDispatch(work); work.ManifestReady = true;
            Tell(r, "第 " + r.Progress.Wave + "/" + r.Progress.Waves + " 波运输机已派出。" + (r.Progress.Wave < r.Progress.Waves ? "60秒后继续增援，无需清完本波。" : "全部波次到场后解锁密码箱。"));
        }
        // END RIG DISPATCH WORK
        private void OnEntitySpawned(BaseNetworkable entity)
        {
            ChangeNativeCandidate(entity, true);
            if (corpseDrop != null && entity is DroppedItemContainer bag && ReferenceEquals(bag, corpseDrop.Bag))
            {
                // Bags use the same loot/cleanup lifecycle as their source corpses.
                Record(corpseDrop.Run, bag, "corpse");
                if (!Save(corpseDrop.Run)) corpseDrop.Run.LootSuspended = true;
                return;
            }
            var npc = entity as HumanNPC;
            var launch = launchingDispatch;
            if (launch != null && ReferenceEquals(entity, launch.Plane))
            {
                EnsureDispatch(launch); Record(launch.Run, launch.Plane, "plane");
                launch.Delivery.PlaneId = launch.Plane.net.ID.Value; launch.Run.PlaneId = launch.Delivery.PlaneId;
                return;
            }
            var r = spawningPassengers;
            if (r == null || npc == null || npc.PrefabName != r.Layout.HeavyPassengerPrefab) return;
            var work = boardingDispatch;
            if (work == null || !ReferenceEquals(work.Run, r)) throw new Exception("Passenger spawned outside active dispatch");
            if (!ReferenceEquals(work.CapturedPassenger, npc)) return; // Nested third-party creations are not our passenger.
            work.Passenger = npc; EnsureDispatch(work);
            if (r.Progress.Expected.Contains(npc.net.ID.Value))
            {
                if (Matching(r, OwnedRecord(r, npc.net.ID.Value, "npc")) != npc) throw new Exception("Passenger identity reused");
                return;
            }
            Record(r, npc, "npc");
            if (!r.Progress.Register(npc.net.ID.Value)) throw new Exception("Unexpected extra passenger");
        }
        private void OnCorpsePopulate(BaseEntity npc, LootableCorpse corpse)
        {
            if (npc?.net == null || corpse == null) return;
            if (!owned.TryGetValue(npc.net.ID.Value, out var owner) || !Rules.SameMap(owner.Run.MapId, SaveRestore.WipeId) || owner.Record.Kind != "npc") return;
            var r = owner.Run;
            if (!DispatchRunWorldValid(r)) return;
            Record(r, corpse, "corpse"); Save(r);
            // Preserve ordinary scientist population (including BetterLoot); no manual inventory copy.
        }
        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            var r = Claim(entity);
            if (r == null || r.Closing || !CombatEnabled(r) || !r.Progress.Expected.Contains(entity.net.ID.Value)) return;
            var npc = entity as HumanNPC;
            if (npc != null && npc.GetMounted() == null && npc.GetParentEntity() == null && PositionIn(r, npc.transform.position) && r.Progress.Land(entity.net.ID.Value)) DeferRunSave(r);
            if (r.Progress.Death(entity.net.ID.Value, MemberIn(r, info?.InitiatorPlayer), Now)) Save(r);
        }
        // BEGIN REWARD REMOVAL -- native empty-container destruction participates in settlement.
        private void OnEntityKill(BaseNetworkable entity)
        {
            ChangeNativeCandidate(entity, false);
            var e = entity as BaseEntity;
            var r = Claim(e);
            if (r == null || r.Closing) return;
            var id = e.net.ID.Value;
            var reward = OwnedRecord(r, id);
            if (reward != null && reward.Kind != "crate" && reward.Kind != "main") reward = null;
            if (reward != null && r.RewardsApplied && (r.Progress.Phase == Phase.Looting || r.Progress.Phase == Phase.AwaitingLoot))
            {
                reward.EmptyOnRemoval = (e as StorageContainer)?.inventory?.itemList?.Count == 0;
                if (!Save(r)) reward.EmptyOnRemoval = false; // Unknown durable state must not prove depletion after recovery.
            }
            if (!r.Progress.IsUnfinished) return;
            // Once delivery is proven, missing or wandering soldiers cannot hold rewards hostage.
            if (r.Progress.Expected.Contains(id) && !r.Progress.Landed.Contains(id)) Cancel(r, true, "Passenger disappeared before verified delivery");
            else if (r.Progress.Deliveries.Any(x => x.PlaneId == id && !x.Arrived(r.Progress.PerWave))) Cancel(r, true, "Transport disappeared before all passengers landed");
            else if (reward != null) Cancel(r, true, "Locked reward crate disappeared");
        }
        private int? RemainingRewardItems(Run r, EntityRecord record)
        {
            var live = Matching(r, record) as StorageContainer;
            if (live != null) return live.inventory?.itemList?.Count;
            return record.EmptyOnRemoval ? (int?)0 : null;
        }
        private bool FinishLootIfReady(Run r)
        {
            if (r.Progress.Phase != Phase.Looting) return false;
            bool empty = Rules.AllRewardCratesEmpty(r.RewardRecords.Select(x => RemainingRewardItems(r, x)));
            if (!empty && Now < r.Progress.LootUntil) return false;
            Finish(r, empty ? "all reward crates emptied" : "loot deadline");
            return true;
        }
        // END REWARD REMOVAL
        private void ObservePassengers(Run r)
        {
            QueueScene(r, SceneKind.Observe);
        }
        private void ObservePassenger(Run r, EntityRecord record)
        {
            ulong id = record.Id;
            if (r.Progress.Killed.Contains(id)) return;
            var npc = Matching(r, record) as HumanNPC; SceneNativeBoundary();
            if (npc == null || npc.IsDestroyed || npc.IsDead())
            {
                if (!r.Progress.Landed.Contains(id)) throw new Exception("Undelivered passenger identity unavailable");
                if (r.Progress.Killed.Add(id)) DeferRunSave(r);
                return;
            }
            if (npc.GetMounted() != null || npc.GetParentEntity() != null) return;
            if (!PositionIn(r, npc.transform.position))
            {
                Point home;
                if (r.NpcHomes.TryGetValue(id, out home) && npc.Brain?.Navigator != null) npc.Brain.Navigator.SetDestination(home.Vector, BaseNavigator.NavigationSpeed.Fast);
                return;
            }
            if (r.Progress.Land(id) || !r.NpcHomes.ContainsKey(id))
            { r.NpcHomes[id] = new Point(npc.transform.position); DeferRunSave(r); }
        }
        private void Tick()
        {
            if (data == null || unloading || dispatchMapFault) return;
            foreach (var r in pendingCleanup.Values.ToArray())
                CleanupRetainedEnemies(r, "原生油井刷新后的活动科学家清理已完成。");
            PollNativeRadiation();
            if (Now >= nextNativeReservation) { nextNativeReservation = Now + 30; ReconcileNativeReservations(); }
            foreach (var r in terminalCleanup.Values.ToArray()) QueueScene(r, SceneKind.Cleanup);
            foreach (var r in activeRuns.Values.ToArray())
            {
                if (!Rules.SameMap(r.MapId, SaveRestore.WipeId)) continue;
                if (!((r.Progress.Phase == Phase.Looting || r.Progress.Phase == Phase.AwaitingLoot) ? ProtectionDependencies() : Dependencies()))
                {
                    if (r.Progress.IsUnfinished) Cancel(r, true, "required integration unavailable");
                    else if (r.Progress.Phase == Phase.Looting || r.Progress.Phase == Phase.AwaitingLoot)
                    {
                        if (!r.LootSuspended)
                        {
                            r.LootSuspended = true; DeferRunSave(r);
                            Tell(r, "活动维护中，箱子暂停领取；搜刮截止时间不延长。"); Save(r);
                        }
                        QueueScene(r, SceneKind.SuspendLoot);
                        if (r.Progress.Phase == Phase.Looting && Now >= r.Progress.LootUntil) Finish(r);
                        else if (r.Progress.Phase == Phase.AwaitingLoot)
                        {
                            double before = r.Progress.EmptySince;
                            if (TickProgress(r, Now, r.Members.Any(id => MemberIn(r, BasePlayer.FindByID(id)))) != null) Finish(r);
                            else if (before != r.Progress.EmptySince) Save(r);
                        }
                    }
                    continue;
                }
                if (r.LootSuspended && (r.Progress.Phase == Phase.Looting || r.Progress.Phase == Phase.AwaitingLoot))
                {
                    QueueScene(r, SceneKind.ResumeLoot);
                }
                try
                {
                    if (r.Progress.IsUnfinished)
                    {
                        if (r.Progress.IsBattle) ObservePassengers(r);
                        string expiry = TickProgress(r, Now, r.Members.Any(id => MemberIn(r, BasePlayer.FindByID(id))));
                        if (expiry != null) { Cancel(r, expiry == "delivery fault", expiry); continue; }
                        if (r.Progress.IsBattle)
                        {
                            if (r.Progress.CompleteArrivals()) Settle(r);
                            else if (!r.ActivationPending && r.Progress.Wave < r.Progress.Waves && Now >= r.Progress.NextWaveAt) Dispatch(r);
                        }
                    }
                    if (r.Progress.Phase == Phase.AwaitingLoot)
                    {
                        double before = r.Progress.EmptySince;
                        if (TickProgress(r, Now, r.Members.Any(id => MemberIn(r, BasePlayer.FindByID(id)))) != null) Finish(r);
                        else if (before != r.Progress.EmptySince) Save(r);
                    }
                    if (r.Progress.Phase == Phase.Looting)
                    {
                        if (!r.Warned && r.Progress.LootUntil - Now <= settings.LootWarningSeconds) { r.Warned = true; DeferRunSave(r); Tell(r, "搜刮即将结束，活动新增箱及未取物品到时清理；原生主箱保留。"); Save(r); }
                        FinishLootIfReady(r);
                    }
                    if (IsActive(r)) Display(r);
                }
                catch (Exception e) { Cancel(r, true, "tick fault: " + e.Message); }
            }
            if (ProtectionDependencies())
            {
                foreach (var r in suspendedFinished.Values.ToArray()) QueueScene(r, SceneKind.ResumeLoot);
            }
            foreach (var uid in displayed.ToArray())
                if (!memberRuns.ContainsKey(uid)) { var p = BasePlayer.FindByID(uid); if (p != null) CuiHelper.DestroyUi(p, UiName); displayed.Remove(uid); displayedText.Remove(uid); }
            // Tombstones and corpse claims survive scene end until entities disappear naturally.
            PruneOwned();
        }
        private void Settle(Run r)
        {
            if (r.Progress.Phase != Phase.Settling || !r.Progress.SettlementCommitted) return;
            QueueScene(r, SceneKind.Settle);
        }
        private void ReconcileNativeReservations()
        {
            if (OilRigCards == null || !OilRigCards.IsLoaded) return;
            int count = Math.Min(8, nativeReservationSweep.Count);
            while (count-- > 0 && nativeReservationSweep.First != null)
            {
                var node = nativeReservationSweep.First; nativeReservationSweep.RemoveFirst(); nativeReservationSweep.AddLast(node);
                QueueScene(node.Value, SceneKind.NativeReservation);
            }
        }
        private void RestoreMain(Run r)
        {
            DeferRunSave(r);
            var record = r.RewardRecords.FirstOrDefault(x => x.Kind == "main");
            var c = record == null ? null : Matching(r, record) as HackableLockedCrate;
            if (!Rules.CanRestoreNative(Rules.SameMap(r.MapId, SaveRestore.WipeId), c != null, r.Progress.SettlementCommitted)) return;
            if (r.NativeRegistered && OilRigCards != null && OilRigCards.IsLoaded)
            {
                if (CardsOk(OilRigCards.Call("CancelEventCrate", c, r.Id))) { r.NativeRegistered = false; DeferRunSave(r); }
                else { r.Reason += "; native card reservation restoration needs review"; DeferRunSave(r); PrintError(r.Id + " " + r.Reason); }
            }
            if (!DispatchRunWorldValid(r)) return;
            c.CancelInvoke(c.HackProgress); SceneNativeBoundary();
            using (var flags = c.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate)) { flags.Set(HackableLockedCrate.Flag_Hacking, r.NativeHacking); flags.Set(HackableLockedCrate.Flag_FullyHacked, r.NativeHacked); }
            c.isLootable = r.NativeLootable; c.shouldDecay = r.NativeDecay; c.RefreshDecay(); SceneNativeBoundary(); ResumeOrdinaryRefresh(r, c);
            // Startup accepted only an untouched crate: never re-broadcast HackingStarted on restore.
            r.NativeReleased = true; DeferRunSave(r); ForgetOwned(r, c.net.ID.Value);
        }
        private void Cancel(Run r, bool fault, string reason)
        {
            if (!DispatchRunWorldValid(r)) { StopDispatch(r); return; }
            if (r.Closing || !r.Progress.IsUnfinished) return;
            // Keep the frozen work reachable through synchronous rollback callbacks.
            // Retirement follows cleanup; InStep prevents disposal of a native scope in flight.
            try
            {
                bool refund = r.Progress.Cancel(fault);
                r.Reason = reason; r.EndedAt = Now;
                if (refund) r.Refund = ioFailed ? RefundStatus.Review : RefundStatus.Pending;
                // If the debit write was ambiguous, do not claim a provable refund.
                if (!r.Progress.Consumed && r.CardUid != 0 && fault) r.Refund = RefundStatus.Review;
                r.CleanupPending = true; r.CleanupSuccess = false;
                if (Save(r)) Cleanup(r, false);
                Tell(r, fault ? "活动因技术问题取消。可核验的门票将退还一次；背包满可稍后 /oilrig claim。" : "活动已结束：超过预留、战斗或离场时限，正常使用的活动卡不退还。");
                if (refund && !ioFailed)
                { if (unloading) TryRefund(r, BasePlayer.FindByID(r.Owner)); else QueueRefunds(r.Owner); }
            }
            finally { StopDispatch(r); }
        }
        private void Finish(Run r, string reason = "reward scene ended")
        {
            if (!DispatchRunWorldValid(r)) return;
            if (r.Progress.Phase != Phase.Looting && r.Progress.Phase != Phase.AwaitingLoot) return;
            r.Progress.Phase = Phase.Finished; r.EndedAt = Now; r.Reason = reason; r.CleanupPending = true; r.CleanupSuccess = true;
            if (Save(r)) Cleanup(r, true); Tell(r, "搜刮已结束。");
        }
        private void Cleanup(Run r, bool success)
        {
            if (!DispatchRunWorldValid(r)) return;
            if (!r.CleanupPending || r.CleanupSuccess != success)
            { r.CleanupPending = true; r.CleanupSuccess = success; if (!Save(r)) return; }
            QueueScene(r, SceneKind.Cleanup);
        }
        private IEnumerable<int> ResetIndexSteps(SceneWork work)
        {
            RequireScene(work);
            var monuments = Monuments.Take(MaxDispatchVehicles + 1).ToArray();
            if (monuments.Length > MaxDispatchVehicles || PuzzleReset.AllResets.Count > MaxDispatchVehicles) throw new InvalidOperationException("Oil-rig native reset index limit exceeded");
            var r = work.Run;
            var monument = monuments.FirstOrDefault(m => m.name == r.Layout.MonumentPrefab && Vector3.Distance(m.transform.position, r.Origin.Vector) < 1f);
            var candidates = PuzzleReset.AllResets.ToArray(); // Explicitly capped before allocation.
            yield return 1;
            if (monument == null) yield break;
            var result = new List<PuzzleReset>();
            foreach (var reset in candidates)
            {
                RequireScene(work);
                if (reset != null && (reset.transform.IsChildOf(monument.transform) || reset.GetSpawnGroups().Any(g => g != null && g.Monument == monument))) result.Add(reset);
                RequireScene(work); yield return 1;
            }
            RequireScene(work); rigResets[r.SiteId] = result;
        }
        private IEnumerable<int> NativeReservationSteps(SceneWork work)
        {
            RequireScene(work);
            var r = work.Run;
            if (!r.NativeRegistered || !r.NativeReleased || OilRigCards == null || !OilRigCards.IsLoaded) yield break;
            var record = r.RewardRecords.FirstOrDefault(x => x.Kind == "main");
            var crate = Find(r.MainId) as HackableLockedCrate; RequireScene(work);
            if (record == null || crate == null || crate.PrefabName != record.Prefab || Vector3.Distance(crate.transform.position, record.Position.Vector) > 1f) yield break;
            bool released = CardsOk(OilRigCards.Call("CancelEventCrate", crate, r.Id)); RequireScene(work);
            if (Find(r.MainId) != crate || crate.PrefabName != record.Prefab || Vector3.Distance(crate.transform.position, record.Position.Vector) > 1f) throw new InvalidOperationException("Native crate changed during reservation release");
            if (released) { r.NativeRegistered = false; if (!Save(r)) throw new IOException("Native reservation release persistence fault"); }
        }
        // BEGIN RIG SCENE WORK -- one shared slot per bounded preparation/native/persistence unit.
        // Child-tree lifecycle adapted from this server's DomeEvent/ArmoredTrainEvent cleanup;
        // oil survival retains its own corpse, native-main, card and refund policies.
        private enum SceneKind { Observe, NativeReservation, ResetIndex, SuspendLoot, ResumeLoot, Activate, Settle, Cleanup }
        private const int MaxSceneWork = 32, MaxSceneClaims = 2048, MaxSceneTree = 128;
        private sealed class SceneNode
        {
            public BaseEntity Entity, Parent;
            public EntityRecord Record;
            public Run Owner;
            public ulong Id, Token;
            public string Prefab;
            public int ChildCount, ChildIndex;
            public readonly List<BaseEntity> Children = new List<BaseEntity>();
        }
        private sealed class SceneWork
        {
            public Run Run; public State State; public Progress Progress; public Layout Layout;
            public string Epoch, Map, World, Notice, CratePrefab; public ulong Token;
            public float Yaw, OriginX, OriginY, OriginZ; public int Waves, PerWave; public long Seed, Size; public DateTime Created; public Phase Phase;
            public SceneKind Kind; public BasePlayer Player; public HackableLockedCrate Main;
            public BaseEntity Entity, Transient; public EntityRecord Record;
            public IEnumerator<int> Steps; public LinkedListNode<SceneWork> Node;
            public int Remaining, TreeIndex, Restarts, Descents;
            public bool Executing, Failed, Maintaining;
            public readonly List<SceneNode> Tree = new List<SceneNode>();
            public readonly HashSet<BaseEntity> Seen = new HashSet<BaseEntity>();
        }
        private readonly Dictionary<string, SceneWork> scenes = new Dictionary<string, SceneWork>();
        private readonly LinkedList<SceneWork> sceneQueue = new LinkedList<SceneWork>();
        private SceneWork sceneExecuting;
        private bool sceneScheduled, unloadDeferred;
        private int sceneTicket, sceneFrame = -1, sceneSlices, sceneCompleted, sceneFaults;
        private double sceneMaxMs, scenePreparationMaxMs, nextSceneWarning;
        private bool SceneSameWorld(SceneWork work)
            => work.Created == SaveRestore.SaveCreatedTime && work.Seed == global::World.Seed && work.Size == global::World.Size && work.Map == SaveRestore.WipeId;
        private bool SceneIdentity(SceneWork work, bool phase = true)
            => work != null && ReferenceEquals(instance, this) && ReferenceEquals(data, work.State) && data.Epoch == work.Epoch &&
                data.MapId == work.Map && work.Run.MapId == work.Map && SceneSameWorld(work) &&
                work.Run.Token == work.Token && ReferenceEquals(work.Run.Progress, work.Progress) && ReferenceEquals(work.Run.Layout, work.Layout) &&
                work.Run.Yaw == work.Yaw && work.Run.Origin != null && work.Run.Origin.X == work.OriginX && work.Run.Origin.Y == work.OriginY && work.Run.Origin.Z == work.OriginZ &&
                work.Progress.Waves == work.Waves && work.Progress.PerWave == work.PerWave && work.Layout.CratePrefab == work.CratePrefab &&
                (!phase || work.Kind != SceneKind.Activate && work.Kind != SceneKind.Settle || work.Progress.Phase == work.Phase) &&
                runPositions.TryGetValue(work.Run.Id, out int index) && index >= 0 && index < data.Runs.Count && ReferenceEquals(data.Runs[index], work.Run);
        private bool ScenePersistenceWorldValid()
        {
            var work = sceneExecuting;
            if (work == null && scenes.Count > 0) work = scenes.Values.First();
            if (work == null || SceneSameWorld(work) && ReferenceEquals(data, work.State) && data.Epoch == work.Epoch && data.MapId == work.Map) return true;
            dispatchMapFault = ioFailed = true; return false;
        }
        private void RequireScene(SceneWork work)
        {
            if (!SceneIdentity(work))
            {
                if (ReferenceEquals(instance, this) && ReferenceEquals(data, work.State) && !SceneSameWorld(work)) dispatchMapFault = ioFailed = true;
                throw new OperationCanceledException("Oil-rig scene context changed");
            }
            if (!scenes.TryGetValue(work.Run.Id, out var current) || !ReferenceEquals(current, work) || unloading && !work.Maintaining)
                throw new OperationCanceledException("Oil-rig scene work retired");
            if (ioFailed && !work.Maintaining) throw new IOException("Oil-rig scene storage unavailable");
        }
        private void SceneRecordAdded(Run r)
        {
            if (scenes.TryGetValue(r.Id, out var work) && ReferenceEquals(work.Run, r) && work.Kind == SceneKind.Cleanup && work.Remaining > 0) work.Remaining++;
        }
        private void RemoveScene(SceneWork work)
        {
            if (scenes.TryGetValue(work.Run.Id, out var current) && ReferenceEquals(current, work)) scenes.Remove(work.Run.Id);
            if (work.Node?.List != null) work.Node.List.Remove(work.Node);
            work.Node = null;
            if (!work.Executing) work.Steps?.Dispose();
        }
        private void QueueScene(Run r, SceneKind kind, BasePlayer player = null, HackableLockedCrate main = null, string notice = null)
        {
            if (data == null || dispatchMapFault || !DispatchRunWorldValid(r) || !Rules.SameMap(r.MapId, SaveRestore.WipeId)) return;
            if (scenes.TryGetValue(r.Id, out var previous))
            {
                if (!ReferenceEquals(previous.Run, r)) return;
                if (previous.Kind == kind || previous.Kind > kind && !(kind == SceneKind.SuspendLoot && previous.Kind == SceneKind.ResumeLoot)) return;
                RemoveScene(previous);
            }
            if (scenes.Count >= MaxSceneWork)
            {
                if (Now >= nextSceneWarning) { nextSceneWarning = Now + 30; PrintWarning("Oil-rig scene queue full; durable cleanup remains pending."); }
                return;
            }
            var work = new SceneWork { Run = r, State = data, Progress = r.Progress, Layout = r.Layout, Epoch = data.Epoch,
                Map = data.MapId, World = DispatchWorld(), Created = SaveRestore.SaveCreatedTime, Seed = global::World.Seed, Size = global::World.Size, Token = r.Token, Kind = kind, Player = player, Main = main, Notice = notice,
                Yaw = r.Yaw, OriginX = r.Origin.X, OriginY = r.Origin.Y, OriginZ = r.Origin.Z, Waves = r.Progress.Waves, PerWave = r.Progress.PerWave, Phase = r.Progress.Phase, CratePrefab = r.Layout.CratePrefab };
            if (kind == SceneKind.Activate) r.ActivationPending = true;
            work.Steps = SceneSteps(work).GetEnumerator(); scenes.Add(r.Id, work); work.Node = sceneQueue.AddLast(work); ScheduleScenes();
        }
        private void ScheduleScenes()
        {
            if (unloading || sceneScheduled || sceneQueue.Count == 0 || dispatchMapFault) return;
            sceneScheduled = true; int ticket = ++sceneTicket;
            timer.Once(.02f, () => ContinueScenes(ticket));
        }
        private void ContinueScenes(int ticket)
        {
            if (!sceneScheduled || ticket != sceneTicket || unloading) return;
            sceneScheduled = false;
            if (sceneFrame == Time.frameCount) { ScheduleScenes(); return; }
            sceneFrame = Time.frameCount;
            var work = sceneQueue.First?.Value;
            if (work == null) return;
            if (!SceneIdentity(work))
            {
                if (ReferenceEquals(instance, this) && ReferenceEquals(data, work.State) && !SceneSameWorld(work)) dispatchMapFault = ioFailed = true;
                RemoveScene(work); ScheduleScenes(); return;
            }
            if (!RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleScenes(); return; }
            sceneQueue.Remove(work.Node); sceneQueue.AddLast(work.Node);
            StepScene(work, false);
            ScheduleScenes();
        }
        private void StepScene(SceneWork work, bool maintenance)
        {
            if (work.Executing || work.Failed) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool oldClosing = work.Run.Closing;
            work.Executing = true; work.Maintaining = maintenance; sceneExecuting = work;
            if (work.Kind == SceneKind.Cleanup) work.Run.Closing = true;
            try
            {
                RequireScene(work); sceneSlices++;
                bool more = work.Steps.MoveNext(); RequireScene(work);
                if (!more) { sceneCompleted++; RemoveScene(work); }
            }
            catch (OperationCanceledException) { RemoveScene(work); }
            catch (Exception error)
            {
                sceneFaults++;
                if (SceneIdentity(work))
                {
                    if (work.Kind == SceneKind.Activate)
                    { RemoveScene(work); work.Run.ActivationPending = false; Cancel(work.Run, true, "activation fault: " + error.Message); }
                    else if (work.Kind == SceneKind.Settle)
                    {
                        RemoveScene(work); work.Run.SettlementPending = false; work.Run.Progress.Phase = Phase.Review;
                        work.Run.Reason = "Settlement review: " + error.Message; Save(work.Run);
                        Tell(work.Run, "战斗已完成，奖励结果待核对，请联系管理员，勿重复领取。");
                    }
                    else if (work.Kind == SceneKind.Observe)
                    { RemoveScene(work); Cancel(work.Run, true, "tick fault: " + error.Message); }
                    else if (work.Kind == SceneKind.ResetIndex || work.Kind == SceneKind.NativeReservation || work.Kind == SceneKind.SuspendLoot || work.Kind == SceneKind.ResumeLoot) RemoveScene(work);
                    else { work.Failed = true; RemoveScene(work); }
                    PrintError("Oil-rig scene work paused; durable intent retained: " + error.Message);
                }
                else RemoveScene(work);
            }
            finally
            {
                work.Run.Closing = oldClosing; if (work.Kind == SceneKind.Cleanup) DeferRunSave(work.Run);
                work.Executing = false; sceneExecuting = null;
                if (!scenes.TryGetValue(work.Run.Id, out var current) || !ReferenceEquals(current, work))
                {
                    work.Steps?.Dispose();
                    try { RetireSceneTransient(work); }
                    catch (Exception tail) { ioFailed = true; PrintError("Uncommitted activation native return retained for review: " + tail.Message); }
                }
                sceneMaxMs = Math.Max(sceneMaxMs, clock.Elapsed.TotalMilliseconds);
                if (unloadDeferred) { unloadDeferred = false; CompleteUnload(); }
            }
        }
        private void RetireSceneTransient(SceneWork work)
        {
            var entity = work.Transient;
            if (ReferenceEquals(entity, null) || entity.IsDestroyed || !SceneIdentity(work, false)) return;
            // Only this exact native return is ours. An in-flight unload is completed after
            // this stack returns, so its durable cleanup can see a late spawned identity.
            if (entity.net != null)
            {
                if (entity.OwnerID != work.Token) return;
                Record(work.Run, entity, entity is VendingMachineMapMarker ? "marker" : "crate");
                if (ioFailed)
                {
                    // This exact newly spawned return has not crossed its identity append.
                    // No later frame/reload can rediscover it safely. Retire only a verified
                    // leaf now; an unexpected hierarchy stays protected for manual review.
                    if (entity.children != null && entity.children.Count != 0)
                    { PrintError("Uncommitted activation entity has children; exact RAM claim retained for review."); return; }
                    if (entity is HackableLockedCrate && OilRigCards != null && OilRigCards.IsLoaded)
                    { OilRigCards.Call("ReleaseEventCrate", entity, work.Run.Id); if (!SceneIdentity(work, false)) return; }
                    ulong id = entity.net.ID.Value;
                    if (entity.OwnerID != work.Token || Matching(work.Run, OwnedRecord(work.Run, id)) != entity) return;
                    entity.Kill(); if (!SceneIdentity(work, false)) return;
                    if (entity.IsDestroyed) ForgetOwned(work.Run, id);
                    work.Transient = null; return;
                }
                work.Run.CleanupPending = true; work.Run.CleanupSuccess = false;
                if (Save(work.Run)) QueueScene(work.Run, SceneKind.Cleanup);
            }
            else if (entity.OwnerID == work.Token)
            {
                if (entity is HackableLockedCrate && OilRigCards != null && OilRigCards.IsLoaded)
                { OilRigCards.Call("ReleaseEventCrate", entity, work.Run.Id); if (!SceneIdentity(work, false)) return; }
                entity.Kill();
            }
            work.Transient = null;
        }
        private IEnumerable<int> SceneSteps(SceneWork work)
        {
            if (work.Kind == SceneKind.NativeReservation) return NativeReservationSteps(work);
            if (work.Kind == SceneKind.ResetIndex) return ResetIndexSteps(work);
            if (work.Kind == SceneKind.SuspendLoot || work.Kind == SceneKind.ResumeLoot) return LootProtectionSteps(work);
            if (work.Kind == SceneKind.Activate) return ActivationSteps(work);
            if (work.Kind == SceneKind.Settle) return SettlementSteps(work);
            if (work.Kind == SceneKind.Cleanup) return CleanupSteps(work);
            return ObservationSteps(work);
        }
        private IEnumerable<int> LootProtectionSteps(SceneWork work)
        {
            var r = work.Run; bool resume = work.Kind == SceneKind.ResumeLoot; RequireScene(work);
            if (resume && r.Progress.Phase == Phase.Finished && r.Progress.TimedSurvival && !r.RadiationCleaned)
            {
                if (!ProtectionDependencies() || !CreateZone(r)) yield break;
                RequireScene(work); sites[r.SiteId] = r; yield return 1;
            }
            foreach (var record in r.RewardRecords)
            {
                RequireScene(work);
                if (resume && !ProtectionDependencies()) yield break;
                var crate = Matching(r, record) as HackableLockedCrate;
                if (crate != null)
                {
                    if (resume) { UnlockCrate(crate); RequireScene(work); if (r.Progress.Phase == Phase.Finished) ResumeOrdinaryRefresh(r, crate); }
                    else LockCrate(crate);
                    RequireScene(work);
                    if (Matching(r, record) != crate) throw new InvalidOperationException("Reward protection crate changed");
                }
                yield return 1;
            }
            if (resume)
            {
                RequireScene(work); if (!ProtectionDependencies()) yield break;
                bool settling = r.SettlementPending; r.LootSuspended = false; r.SettlementPending = false;
                if (!Save(r)) { r.LootSuspended = true; r.SettlementPending = settling; throw new IOException("Reward protection resume persistence fault"); }
            }
        }
        private IEnumerable<int> ObservationSteps(SceneWork work)
        {
            // The roster is bounded to seven waves of ten. No corpse/history enumeration.
            int index = 0;
            while (index < work.Run.NpcRecords.Count)
            {
                RequireScene(work);
                if (!work.Progress.IsBattle || work.Run.CleanupPending) yield break;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int count = 0; index < work.Run.NpcRecords.Count && count < 8; count++)
                {
                    ObservePassenger(work.Run, work.Run.NpcRecords[index++]); RequireScene(work);
                    if (watch.Elapsed.TotalMilliseconds >= 2) break;
                }
                yield return 1;
            }
        }
        private void ValidateSceneTransient(SceneWork work, BaseEntity entity, string prefab)
        {
            RequireScene(work);
            if (!ReferenceEquals(work.Transient, entity) || entity == null || entity.IsDestroyed || entity.OwnerID != work.Token || entity.PrefabName != prefab)
                throw new InvalidOperationException("Activation exact native return changed");
        }
        private IEnumerable<int> ActivationSteps(SceneWork work)
        {
            var r = work.Run;
            RequireScene(work);
            if (work.Progress.Phase != Phase.AwaitingActivation || !MemberIn(r, work.Player) || Matching(r, OwnedRecord(r, r.MainId, "main")) != work.Main)
                throw new Exception("Activation member or native main changed");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try { ValidateActivation(r, work.Main); RequireScene(work); }
            finally { scenePreparationMaxMs = Math.Max(scenePreparationMaxMs, watch.Elapsed.TotalMilliseconds); }
            if (!work.Progress.Activate(Now)) throw new Exception("Activation expired while queued");
            work.Phase = work.Progress.Phase;
            if (!Save(r)) throw new IOException("Activation persistence fault");
            yield return 1;
            int count = Rules.Crates(r.Layout.Large, Rules.TierIndex(r.Tier));
            for (int i = 0; i <= count; i++)
            {
                RequireScene(work);
                if (!Dependencies()) throw new Exception("Activation dependencies unavailable");
                bool marker = i == count;
                work.Transient = GameManager.server.CreateEntity(marker ? "assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab" : r.Layout.CratePrefab,
                    World(r, marker ? r.Layout.ZoneCenter : r.Layout.Crates[i]), Quaternion.Euler(0, r.Yaw, 0));
                if (SceneIdentity(work, false) && work.Transient != null && (work.Transient.OwnerID == 0 || work.Transient.OwnerID == work.Token)) work.Transient.OwnerID = work.Token;
                RequireScene(work);
                var entity = work.Transient;
                if (entity == null || marker && !(entity is VendingMachineMapMarker) || !marker && !(entity is HackableLockedCrate)) throw new Exception("Activation prefab unavailable");
                string prefab = marker ? "assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab" : work.CratePrefab;
                ValidateSceneTransient(work, entity, prefab);
                if (marker) ((VendingMachineMapMarker)entity).markerShopName = "油井活动 · " + TierName(r.Tier);
                else { var c = (HackableLockedCrate)entity; c.shouldDecay = false; c.minSecondsBetweenRefresh = 0; c.maxSecondsBetweenRefresh = 0; }
                yield return 1;
                RequireScene(work); ValidateSceneTransient(work, entity, prefab);
                if (!marker)
                {
                    bool registered = CardsOk(OilRigCards.Call("RegisterEventCrate", entity, r.Id, "oilrig", r.Tier)); RequireScene(work); ValidateSceneTransient(work, entity, prefab);
                    if (!registered) throw new Exception("Card reservation rejected");
                    yield return 1;
                }
                RequireScene(work); ValidateSceneTransient(work, entity, prefab); entity.Spawn(); RequireScene(work); ValidateSceneTransient(work, entity, prefab);
                Record(r, entity, marker ? "marker" : "crate");
                if (!Save(r)) throw new IOException("Activation entity identity persistence fault");
                work.Transient = null;
                yield return 1;
                RequireScene(work);
                if (Matching(r, OwnedRecord(r, entity.net.ID.Value)) != entity) throw new Exception("Activation entity replaced");
                if (marker) entity.SendNetworkUpdate(); else LockCrate((HackableLockedCrate)entity);
                RequireScene(work);
                yield return 1;
            }
            RequireScene(work); r.ActivationPending = false;
            if (!Save(r)) throw new IOException("Activation completion persistence fault");
            Tell(r, "主箱破解已触发活动。60秒准备后派出首波，之后每60秒增援；全部波次到场即解锁，无需清完科学家。全员离场宽限20分钟。"); RequireScene(work);
        }
        private IEnumerable<int> SettlementSteps(SceneWork work)
        {
            var r = work.Run; RequireScene(work);
            if (work.Progress.Phase != Phase.Settling || !work.Progress.SettlementCommitted) yield break;
            r.SettlementPending = true;
            if (!Save(r)) throw new IOException("Settlement intent persistence fault");
            yield return 1;
            foreach (var record in r.RewardRecords)
            {
                RequireScene(work);
                if (!Dependencies()) throw new Exception("Settlement dependencies unavailable");
                var crate = Matching(r, record) as HackableLockedCrate;
                if (crate == null || crate.inventory == null) throw new Exception("Settlement crate identity missing");
                bool finalized = CardsOk(OilRigCards.Call("FinalizeEventCrate", crate)); RequireScene(work);
                if (!finalized || Matching(r, record) != crate) throw new Exception("Card overlay settlement refused or crate replaced");
                yield return 1;
            }
            RequireScene(work); r.RewardsApplied = true;
            if (!work.Progress.CommitLoot(Now)) throw new IOException("Settlement phase changed");
            work.Phase = work.Progress.Phase;
            if (!Save(r)) throw new IOException("Settlement commit persistence fault");
            yield return 1;
            foreach (var record in r.RewardRecords)
            {
                RequireScene(work);
                var crate = Matching(r, record) as HackableLockedCrate;
                if (crate == null) throw new Exception("Settled crate identity missing");
                UnlockCrate(crate); RequireScene(work);
                if (Matching(r, record) != crate) throw new Exception("Settled crate replaced during unlock");
                yield return 1;
            }
            RequireScene(work); r.SettlementPending = false;
            if (!Save(r)) throw new IOException("Settlement opening persistence fault");
            Tell(r, $"最后一波增援已到场！密码箱已解锁，首次实际打开任一奖励箱才开始全场{Rules.LootSeconds(r.Layout.Large, Rules.TierIndex(r.Tier)) / 60}分钟搜刮；科学家仍会战斗。无人留场超过20分钟或原生刷新将结束待领取。"); RequireScene(work);
        }
        private bool KeepSceneRecord(SceneWork work, EntityRecord record)
        {
            var r = work.Run;
            if (record.Kind == "main") return true;
            if (!r.CleanupPending) return record.Kind != "npc" && record.Kind != "plane" && record.Kind != "seat" && !(work.Maintaining && !r.Progress.TimedSurvival && record.Kind == "corpse");
            return r.CleanupSuccess && r.Progress.TimedSurvival &&
                (record.Kind == "corpse" || !r.RadiationCleaned && !r.RadiationCleanupPending && (record.Kind == "npc" || record.Kind == "plane" || record.Kind == "seat"));
        }
        private SceneNode CaptureSceneNode(BaseEntity entity)
        {
            owned.TryGetValue(entity.net == null ? 0 : entity.net.ID.Value, out var owner);
            if (owner != null && Matching(owner.Run, owner.Record) != entity) owner = null;
            return new SceneNode { Entity = entity, Parent = entity.GetParentEntity(), Record = owner?.Record, Owner = owner?.Run,
                Token = entity.OwnerID, Prefab = entity.PrefabName, Id = entity.net == null ? 0 : entity.net.ID.Value,
                ChildCount = entity.children == null ? 0 : entity.children.Count };
        }
        private BaseEntity ValidateSceneItem(SceneWork work)
        {
            RequireScene(work);
            var record = work.Record;
            if (record == null || !ReferenceEquals(OwnedRecord(work.Run, record.Id), record))
            {
                if (work.Entity == null || work.Entity.IsDestroyed) return null;
                throw new InvalidOperationException("Cleanup ownership replaced");
            }
            var entity = Matching(work.Run, record); RequireScene(work);
            if (!ReferenceEquals(entity, work.Entity) && !(entity == null && (work.Entity == null || work.Entity.IsDestroyed))) throw new InvalidOperationException("Cleanup exact entity changed");
            return entity;
        }
        private void ResetSceneTree(SceneWork work)
        {
            if (++work.Restarts > 32) throw new InvalidOperationException("Cleanup hierarchy keeps changing");
            work.Tree.Clear(); work.Seen.Clear(); work.TreeIndex = 0;
        }
        private void ResetSceneItem(SceneWork work)
        { work.Record = null; work.Entity = null; work.Tree.Clear(); work.Seen.Clear(); work.TreeIndex = work.Restarts = 0; }
        private bool PrepareSceneMounted(SceneWork work)
        {
            var mount = work.Entity as BaseMountable;
            if (mount == null) return true;
            var passenger = mount.GetMounted(); RequireScene(work); ValidateSceneItem(work);
            if (passenger == null) return true;
            var owner = passenger.net == null ? null : OwnedRecord(work.Run, passenger.net.ID.Value, "npc");
            if (owner != null && Matching(work.Run, owner) == passenger)
            {
                if (++work.Descents > MaxSceneTree) throw new InvalidOperationException("Cleanup mounted-passenger cycle");
                var queued = owner.LiveNode;
                if (queued?.List != work.Run.LiveEntities) throw new InvalidOperationException("Mounted passenger cleanup index missing");
                queued.List.Remove(queued); work.Run.LiveEntities.AddFirst(queued); ResetSceneItem(work); return false;
            }
            // Native seats can hold a rider whose hierarchy differs from the seat. Lite
            // dismount preserves the exact real/foreign passenger and avoids reposition/Hurt.
            mount.DismountPlayer(passenger, true); RequireScene(work); ValidateSceneItem(work);
            if (passenger.IsDestroyed || mount.GetMounted() == passenger) throw new InvalidOperationException("Cleanup passenger did not detach");
            ResetSceneTree(work); return false;
        }
        private bool PrepareSceneTree(SceneWork work)
        {
            if (work.Tree.Count == 0) { work.Tree.Add(CaptureSceneNode(work.Entity)); work.Seen.Add(work.Entity); return false; }
            if (work.TreeIndex >= work.Tree.Count) return true;
            var node = work.Tree[work.TreeIndex]; var entity = node.Entity;
            if (entity == null || entity.IsDestroyed || !ReferenceEquals(entity.GetParentEntity(), node.Parent) || (entity.children == null ? 0 : entity.children.Count) != node.ChildCount)
            { ResetSceneTree(work); return false; }
            if (node.ChildCount > MaxSceneTree) throw new InvalidOperationException("Cleanup child limit exceeded");
            if (node.ChildIndex == node.ChildCount) { work.TreeIndex++; return false; }
            var child = entity.children[node.ChildIndex++]; node.Children.Add(child);
            if (child == null || child.IsDestroyed || !ReferenceEquals(child.GetParentEntity(), entity)) { ResetSceneTree(work); return false; }
            owned.TryGetValue(child.net == null ? 0 : child.net.ID.Value, out var owner);
            if (owner != null && Matching(owner.Run, owner.Record) != child) owner = null;
            if (child is BasePlayer player && !player.IsNpc)
            {
                var seat = player.GetMounted();
                if (seat != null) { seat.DismountPlayer(player, true); RequireScene(work); ValidateSceneItem(work); }
                if (player.isMounted || player.IsDestroyed || player.GetParentEntity() != null && !ReferenceEquals(player.GetParentEntity(), entity)) throw new InvalidOperationException("Cleanup rider could not dismount");
                player.SetParent(null, true, true); RequireScene(work); ValidateSceneItem(work);
                player.SendNetworkUpdateImmediate(); RequireScene(work); ValidateSceneItem(work);
                if (player.IsDestroyed || player.isMounted || player.GetParentEntity() != null) throw new InvalidOperationException("Cleanup rider did not detach");
                ResetSceneTree(work); return false;
            }
            if (owner != null && (!ReferenceEquals(owner.Run, work.Run) || KeepSceneRecord(work, owner.Record)) ||
                owner == null && (child is LootableCorpse || child is DroppedItemContainer || child is DroppedItem || child is StorageContainer || child.OwnerID != 0 && child.OwnerID != work.Token))
            {
                child.SetParent(null, true, true); RequireScene(work); ValidateSceneItem(work);
                if (child.IsDestroyed || child.GetParentEntity() != null || owner != null && !ReferenceEquals(OwnedRecord(owner.Run, owner.Record.Id), owner.Record)) throw new InvalidOperationException("Retained cleanup child changed");
                ResetSceneTree(work); return false;
            }
            if (owner == null && child is BaseMountable nativeSeat && work.Entity is CH47HelicopterAIController plane &&
                plane.mountPoints.Count <= MaxSceneTree && nativeSeat.VehicleParent() == plane && plane.IsVehicleMountPoint(nativeSeat))
            {
                RequireScene(work); ValidateSceneItem(work);
                if (work.Run.LiveEntities.Count >= MaxSceneClaims) throw new InvalidOperationException("Native seat cleanup claim limit exceeded");
                // Installed BaseVehicle.SpawnMountPoint creates these network children.
                // The durable parent cleanup intent authorizes rediscovery after a crash;
                // no reward/debit step depends on the child receipt. Register before yielding
                // so it and any mounted passengers get individual shared units, never one
                // aircraft Kill with a hidden all-seat/all-passenger batch.
                var record = Record(work.Run, nativeSeat, "seat");
                var queued = record.LiveNode;
                if (queued?.List != work.Run.LiveEntities) throw new InvalidOperationException("Native seat cleanup index missing");
                queued.List.Remove(queued); work.Run.LiveEntities.AddFirst(queued); ResetSceneItem(work); return false;
            }
            if (owner != null)
            {
                if (++work.Descents > MaxSceneTree) throw new InvalidOperationException("Cleanup registered hierarchy limit or cycle");
                var queued = owner.Record.LiveNode;
                if (queued?.List != work.Run.LiveEntities) throw new InvalidOperationException("Cleanup child index missing");
                queued.List.Remove(queued); work.Run.LiveEntities.AddFirst(queued); ResetSceneItem(work); return false;
            }
            if (child is BaseCombatEntity) throw new InvalidOperationException("Unregistered combat child retained for review");
            if (work.Tree.Count >= MaxSceneTree || !work.Seen.Add(child)) throw new InvalidOperationException("Cleanup tree limit or cycle");
            work.Tree.Add(CaptureSceneNode(child)); return false;
        }
        private bool ValidateSceneTree(SceneWork work)
        {
            // Bounded final atomic check before the engine's recursive Kill. A same-count
            // replacement between frames cannot smuggle a player or retained loot below it.
            foreach (var node in work.Tree)
            {
                var entity = node.Entity;
                if (entity == null || entity.IsDestroyed || !ReferenceEquals(entity.GetParentEntity(), node.Parent) || (entity.children == null ? 0 : entity.children.Count) != node.ChildCount) return false;
                if (entity.OwnerID != node.Token || entity.PrefabName != node.Prefab || (entity.net == null ? 0 : entity.net.ID.Value) != node.Id) throw new InvalidOperationException("Cleanup native child identity changed");
                if (node.Record != null && (!ReferenceEquals(OwnedRecord(node.Owner, node.Id), node.Record) || Matching(node.Owner, node.Record) != entity)) return false;
                if (node.Record == null && Claim(entity) != null) return false;
                if (entity is BasePlayer player && !player.IsNpc) return false;
                for (int i = 0; i < node.ChildCount; i++) if (!ReferenceEquals(entity.children[i], node.Children[i])) return false;
            }
            return true;
        }
        private IEnumerable<int> CleanupSteps(SceneWork work)
        {
            var r = work.Run; RequireScene(work);
            if (!r.CleanupPending && !r.RadiationCleanupPending) yield break;
            if (r.LiveEntities.Count > MaxSceneClaims) throw new InvalidOperationException("Cleanup active claim limit exceeded");
            // Native identity/protection is established before every unit. Never clone Entities.
            work.Remaining = r.LiveEntities.Count;
            yield return 1;
            if (r.CleanupPending && !r.CleanupSuccess)
            { RestoreMain(r); RequireScene(work); yield return 1; }
            while (work.Remaining > 0 && r.LiveEntities.First != null)
            {
                RequireScene(work);
                if (r.LiveEntities.Count > MaxSceneClaims) throw new InvalidOperationException("Cleanup active claim limit exceeded");
                if (work.Record == null)
                {
                    var node = r.LiveEntities.First; var record = node.Value;
                    if (KeepSceneRecord(work, record))
                    {
                        r.LiveEntities.Remove(node); r.LiveEntities.AddLast(node); work.Remaining--;
                        if (record.Kind == "main" && r.CleanupPending && r.CleanupSuccess)
                        {
                            var main = Matching(r, record) as HackableLockedCrate;
                            if (main != null)
                            {
                                main.shouldDecay = r.NativeDecay; main.RefreshDecay(); RequireScene(work); ResumeOrdinaryRefresh(r, main); RequireScene(work);
                                if (OilRigCards != null && OilRigCards.IsLoaded) { OilRigCards.Call("ReleaseEventCrate", main, r.Id); RequireScene(work); }
                            }
                        }
                        yield return 1; continue;
                    }
                    work.Record = record; work.Entity = Matching(r, record); ValidateSceneItem(work);
                    if (record.Kind == "crate" && work.Entity != null && OilRigCards != null && OilRigCards.IsLoaded)
                    { OilRigCards.Call("ReleaseEventCrate", work.Entity, r.Id); RequireScene(work); ValidateSceneItem(work); }
                    yield return 1;
                }
                if (work.Record == null) continue;
                var entity = ValidateSceneItem(work);
                if (entity != null)
                {
                    if (!PrepareSceneMounted(work)) { yield return 1; continue; }
                    if (!PrepareSceneTree(work)) { yield return 1; continue; }
                    if (!ValidateSceneTree(work)) { ResetSceneTree(work); yield return 1; continue; }
                    ValidateSceneItem(work); entity.Kill(); RequireScene(work);
                    if (!entity.IsDestroyed || Matching(r, work.Record) != null) throw new InvalidOperationException("Owned entity survived cleanup");
                    yield return 1;
                }
                RequireScene(work); ForgetOwned(r, work.Record.Id); work.Remaining--; ResetSceneItem(work); work.Descents = 0;
                yield return 1;
            }
            RequireScene(work);
            if (r.RadiationCleanupPending && (r.Progress.Phase == Phase.Finished || r.Progress.Phase == Phase.Cancelled) ||
                r.CleanupPending && (!r.CleanupSuccess || !r.Progress.TimedSurvival || r.RadiationCleaned))
            { EraseZone(r); RequireScene(work); if (sites.TryGetValue(r.SiteId, out var site) && ReferenceEquals(site, r)) sites.Remove(r.SiteId); yield return 1; }
            if (r.CleanupPending)
                foreach (ulong id in r.Members)
                {
                    RequireScene(work); var player = BasePlayer.FindByID(id); if (player != null) { CuiHelper.DestroyUi(player, UiName); RequireScene(work); }
                    displayed.Remove(id); displayedText.Remove(id); yield return 1;
                }
            RequireScene(work);
            bool cleanup = r.CleanupPending, radiation = r.RadiationCleanupPending;
            r.CleanupPending = false; r.ActivationPending = false; r.SettlementPending = false;
            if (radiation) { r.RadiationCleaned = true; r.RadiationCleanupPending = false; }
            if (!Save(r))
            {
                r.CleanupPending = cleanup; r.RadiationCleanupPending = radiation;
                if (radiation) r.RadiationCleaned = false;
                throw new IOException("Cleanup completion persistence fault");
            }
            if (work.Notice != null) { Tell(r, work.Notice); RequireScene(work); }
        }
        private void DrainScenes()
        {
            // Shutdown has no future frame callbacks. It takes over this same verified
            // state machine synchronously, with finite claim/tree/step bounds.
            sceneScheduled = false; sceneTicket++;
            foreach (var work in scenes.Values.ToArray())
            {
                if (work.Kind != SceneKind.Cleanup) { RemoveScene(work); RetireSceneTransient(work); continue; }
                int remaining = MaxSceneClaims * (MaxSceneTree * 4 + 16) + 4096;
                while (scenes.TryGetValue(work.Run.Id, out var current) && ReferenceEquals(current, work) && !work.Failed && SceneIdentity(work) && remaining-- > 0)
                    StepScene(work, true);
                if (remaining <= 0) { work.Failed = true; RemoveScene(work); PrintError("Oil-rig maintenance work limit exceeded; durable pending retained."); }
            }
        }
        // END RIG SCENE WORK
        private bool TerminalCleanupRequired(Run r)
        {
            if (r.Progress.Phase != Phase.Cancelled && r.Progress.Phase != Phase.Finished) return false;
            // Older terminal records can predate the durable cleanup flag. Only current,
            // exactly restored live identities authorize adding a pending obligation.
            foreach (var record in r.LiveEntities)
            {
                if (record.Kind == "main") continue;
                if (r.Progress.Phase == Phase.Cancelled || !r.Progress.TimedSurvival) return true;
                if (record.Kind != "corpse" && (record.Kind != "npc" && record.Kind != "plane" && record.Kind != "seat" || r.RadiationCleaned)) return true;
            }
            return false;
        }
        private void Recover()
        {
            bool completed = false;
            deferredOverflow = true; recoveringRunState = true;
            try
            {
            ReconcileNativeReservations();
            RestoreOwnedRecords();
            foreach (var r in data.Runs.ToArray())
            {
                if (!Rules.SameMap(r.MapId, SaveRestore.WipeId)) continue;
                r.Closing = false; r.ActivationPending = false;
                if (!r.CleanupPending && TerminalCleanupRequired(r))
                { r.CleanupPending = true; r.CleanupSuccess = r.Progress.Phase == Phase.Finished; if (!Save(r)) continue; }
                if (r.CleanupPending || r.RadiationCleanupPending) QueueScene(r, SceneKind.Cleanup);
                if (r.Progress.IsUnfinished)
                {
                    if (!r.Progress.Consumed) { r.Progress.Phase = Phase.Cancelled; r.Refund = RefundStatus.Review; r.Reason = "Interrupted debit requires review"; r.CleanupPending = true; r.CleanupSuccess = false; if (Save(r)) Cleanup(r, false); }
                    else Cancel(r, true, "reload/restart cancels unfinished battle");
                }
                else if ((r.Progress.Phase == Phase.Looting || r.Progress.Phase == Phase.AwaitingLoot) && r.RewardsApplied)
                {
                    // No new loot timer on reload; preserve awaiting/opened state and existing absence/deadlines.
                    var mainRecord = r.RewardRecords.FirstOrDefault(x => x.Kind == "main");
                    bool originalMainPresent = mainRecord != null && Matching(r, mainRecord) is HackableLockedCrate;
                    if (r.Progress.Phase == Phase.Looting && Now >= r.Progress.LootUntil || Rules.EndAwaitingLootOnRecovery(r.Progress, r.NativeResetObserved, originalMainPresent, Now)) Finish(r);
                    else if (ProtectionDependencies() && CreateZone(r))
                    {
                        sites[r.SiteId] = r;
                        r.LootSuspended = true;
                        if (Save(r)) QueueScene(r, SceneKind.ResumeLoot);
                    }
                    else { r.Progress.Phase = Phase.Review; r.Reason = "Settled crates require dependency/zone recovery"; }
                }
                else if (r.Progress.Phase == Phase.Finished && r.RewardsApplied)
                {
                    bool zoneReady = !r.Progress.TimedSurvival || r.RadiationCleaned || ProtectionDependencies() && CreateZone(r);
                    if (r.Progress.TimedSurvival && !r.RadiationCleaned) sites[r.SiteId] = r;
                    var rec = r.RewardRecords.FirstOrDefault(x => x.Kind == "main");
                    var c = rec == null ? null : Matching(r, rec) as HackableLockedCrate;
                    if (c != null && zoneReady && ProtectionDependencies()) { r.LootSuspended = true; if (Save(r)) QueueScene(r, SceneKind.ResumeLoot); }
                    else r.LootSuspended = true;
                }
                else if (r.Progress.Phase == Phase.Settling)
                { r.SettlementPending = false; r.Progress.Phase = Phase.Review; r.Reason = "Interrupted reward overlay: inspect existing crates, never refill"; }
            }
            RebuildRunViews(); PollNativeRadiation(); completed = Save(null, true);
            }
            finally { recoveringRunState = false; if (!completed) deferredOverflow = true; }
        }
        // BEGIN RIG REFUND WORK
        private sealed class RefundWork { public ulong Owner; public int Remaining; }
        private readonly Queue<RefundWork> refundQueue = new Queue<RefundWork>();
        private readonly Dictionary<ulong, RefundWork> refundQueuedOwners = new Dictionary<ulong, RefundWork>();
        private bool refundScheduled;
        private int refundFrame = -1, refundsCompleted;
        private double refundMaxMs;
        private readonly System.Diagnostics.Stopwatch refundClock = new System.Diagnostics.Stopwatch();
        private bool QueueRefunds(ulong owner)
        {
            if (unloading || ioFailed || owner == 0) return false;
            if (!refundRuns.TryGetValue(owner, out var refunds) || refunds.Count == 0) return true;
            if (refundQueuedOwners.TryGetValue(owner, out var pending)) pending.Remaining = Math.Max(pending.Remaining, refunds.Count);
            else
            {
                if (refundQueuedOwners.Count >= 256) return false;
                var work = new RefundWork { Owner = owner, Remaining = refunds.Count };
                refundQueuedOwners.Add(owner, work); refundQueue.Enqueue(work);
            }
            ScheduleRefunds(); return true;
        }
        private void ScheduleRefunds()
        {
            if (unloading || ioFailed || refundScheduled || refundQueue.Count == 0) return;
            refundScheduled = true; timer.Once(0.02f, ContinueRefunds);
        }
        private void ContinueRefunds()
        {
            refundScheduled = false;
            if (unloading || ioFailed) { refundQueue.Clear(); refundQueuedOwners.Clear(); return; }
            if (refundFrame == Time.frameCount) { ScheduleRefunds(); return; }
            refundFrame = Time.frameCount;
            var watch = refundClock; watch.Restart();
            try
            {
                int skipped = 0;
                while (refundQueue.Count > 0 && skipped < 32 && watch.Elapsed.TotalMilliseconds < 2)
                {
                    var work = refundQueue.Peek(); var player = BasePlayer.FindByID(work.Owner);
                    if (player == null || !player.IsConnected || work.Remaining <= 0 || !refundRuns.TryGetValue(work.Owner, out var refunds) || refunds.Count == 0)
                    { refundQueue.Dequeue(); refundQueuedOwners.Remove(work.Owner); skipped++; continue; }
                    if (!RewardFrameBudget.TryTake(Time.frameCount)) break;
                    refundQueue.Dequeue(); work.Remaining--;
                    // Dispose the live-list iterator before persistence updates its membership.
                    var r = PlayerRefunds(work.Owner).First(); var node = refundNodes[r.Id];
                    refunds.Remove(node); refunds.AddLast(node);
                    TryRefund(r, player);
                    if (r.Refund == RefundStatus.Delivered) refundsCompleted++;
                    if (!ioFailed && r.Refund != RefundStatus.Pending && work.Remaining > 0 && refundRuns.TryGetValue(work.Owner, out refunds) && refunds.Count > 0)
                        refundQueue.Enqueue(work);
                    else refundQueuedOwners.Remove(work.Owner);
                    break; // A native card attempt, verification and synchronous saves share one frame slot.
                }
            }
            catch (Exception e) { ioFailed = true; PrintError("Refund work closed for review: " + e.Message); }
            finally { watch.Stop(); refundMaxMs = Math.Max(refundMaxMs, watch.Elapsed.TotalMilliseconds); }
            if (ioFailed) { refundQueue.Clear(); refundQueuedOwners.Clear(); }
            ScheduleRefunds();
        }
        // END RIG REFUND WORK
        private void TryRefund(Run r, BasePlayer player)
        {
            if (!Rules.SameMap(r.MapId, SaveRestore.WipeId) || player == null || !player.IsConnected || player.userID != r.Owner || OilRigCards == null || !(OilRigCards.Call("IsReady") is bool ready) || !ready || ioFailed) return;
            if (r.Refund == RefundStatus.Prepared)
            {
                var held = new List<Item>(); player.inventory.GetAllItems(held);
                if (held.Any(x => x.uid.Value == r.RefundUid)) r.Refund = RefundStatus.Delivered;
                else { r.Refund = RefundStatus.Review; r.Reason += "; refund delivery uncertain, no second card"; }
                Save(r); return;
            }
            if (!Rules.CanRefund(r.Progress, r.Refund)) return;
            var item = OilRigCards.Call("CreateCard", r.Tier) as Item;
            if (item == null) return;
            r.RefundUid = item.uid.Value; r.Refund = RefundStatus.Prepared;
            if (!Save(r)) { item.Remove(); r.Refund = RefundStatus.Review; return; }
            if (!item.MoveToContainer(player.inventory.containerMain))
            {
                item.Remove(); r.RefundUid = 0; r.Refund = RefundStatus.Pending; Save(r); Notice(player, "背包空间不足，门票仍待领取。"); return;
            }
            r.Refund = RefundStatus.Delivered;
            if (!Save(r)) { r.Refund = RefundStatus.Review; return; }
            SendReply(player, "已退还一张" + TierName(r.Tier) + "油井活动卡。");
        }

        private Run Source(HitInfo hit)
        {
            if (hit == null) return null;
            var e = hit.Initiator;
            for (int depth = 0; e != null && depth < 5; depth++)
            {
                var claim = Claim(e); if (claim != null) return claim;
                e = e.creatorEntity != null ? e.creatorEntity : e.GetParentEntity();
            }
            return Claim(hit.WeaponPrefab);
        }
        // BEGIN CORPSE FIRE -- production methods exercised by the offline harness.
        private bool CanBurnCorpse(Run r, BaseCombatEntity victim, HitInfo hit)
        {
            if (!(victim is NPCPlayerCorpse) || hit == null || ioFailed || r.Closing || !CombatEnabled(r) || !PositionIn(r, victim.transform.position)) return false;
            float heat = hit.damageTypes.Get(Rust.DamageType.Heat);
            if (heat <= 0 || hit.damageTypes.Total() != heat) return false;
            var player = hit.InitiatorPlayer;
            if (player == null && hit.Initiator is FireBall fire)
                player = fire.creatorEntity as BasePlayer ?? BasePlayer.FindByID(fire.OwnerID);
            return MemberIn(r, player) && LootRule(player, victim) == null;
        }
        private static void BeforeCorpseDrop(LootableCorpse __instance, out CorpseDropContext __state)
        {
            __state = corpseDrop;
            corpseDrop = null;
            var plugin = instance;
            var corpse = __instance as NPCPlayerCorpse;
            // Native destruction can already mark the corpse destroyed; verify its recorded identity directly.
            if (plugin == null || corpse?.net == null || !plugin.owned.TryGetValue(corpse.net.ID.Value, out var owner)) return;
            var r = owner.Run; var record = owner.Record;
            if (!Rules.SameMap(r.MapId, SaveRestore.WipeId) || corpse.OwnerID != r.Token || record.Kind != "corpse" || record.Prefab != corpse.PrefabName) return;
            corpseDrop = new CorpseDropContext { Corpse = corpse, Run = r,
                Items = new HashSet<Item>((corpse.containers ?? new ItemContainer[0]).Where(c => c != null).SelectMany(c => c.itemList)) };
        }
        private static void AfterCorpseDrop(CorpseDropContext __state) { corpseDrop = __state; }
        private static void BeforeCorpseBagTakeFrom(DroppedItemContainer __instance, ItemContainer[] __0, float __1)
        {
            // ItemContainer.Drop fills the bag BEFORE Spawn; bind the exact native destination now.
            if (corpseDrop != null && corpseDrop.Bag == null && __1 == 0f &&
                ReferenceEquals(__0, corpseDrop.Corpse.containers)) corpseDrop.Bag = __instance;
        }
        private bool NativeCorpseBagTransfer(ItemContainer destination, Item item, BasePlayer player)
        {
            var scope = corpseDrop;
            return player == null && scope != null && item != null && scope.Items.Contains(item) &&
                scope.Bag != null && destination != null && destination == scope.Bag.inventory;
        }
        // END CORPSE FIRE
        private bool Enemy(Run r, BaseEntity e)
        { var record = e?.net == null ? null : OwnedRecord(r, e.net.ID.Value); return record != null && (record.Kind == "npc" || record.Kind == "plane"); }
        private static object Block(HitInfo hit) { hit.damageTypes.ScaleAll(0); hit.HitMaterial = 0; hit.DoHitEffects = false; return true; }
        private object DamageRule(BaseCombatEntity victim, HitInfo hit, bool truePve)
        {
            if (victim == null || hit == null) return null;
            var target = Claim(victim);
            if (target != null)
            {
                if (Enemy(target, victim))
                {
                    var record = OwnedRecord(target, victim.net.ID.Value);
                    if (record.Kind == "plane") { Block(hit); return truePve ? (object)false : true; } // transport is not a combat target
                    var n = victim as HumanNPC;
                    if (n == null || n.GetMounted() != null || n.GetParentEntity() != null) { Block(hit); return truePve ? (object)false : true; }
                    if (PositionIn(target, n.transform.position) && target.Progress.Land(n.net.ID.Value)) DeferRunSave(target);
                    var player = hit.InitiatorPlayer;
                    if (!CombatEnabled(target) || !Rules.CanFightEnemy(false, false, PositionIn(target, victim.transform.position), MemberIn(target, player)))
                    { if (player != null) Notice(player, "仅本场固定成员在活动区内可攻击活动敌人。"); Block(hit); return truePve ? (object)false : true; }
                    return truePve ? (object)true : null;
                }
                if (CanBurnCorpse(target, victim, hit)) return truePve ? (object)true : null;
                // Crates/corpses are loot, not combat targets; avoids physics destruction/loot scattering.
                Block(hit); return truePve ? (object)false : true;
            }
            var source = Source(hit);
            if (source == null) return null;
            bool allow = false;
            var attacker = hit.Initiator;
            if (attacker is HumanNPC npcSource && npcSource.GetMounted() == null && !PositionIn(source, attacker.transform.position))
            { Block(hit); return truePve ? (object)false : true; }
            var p = victim as BasePlayer;
            if (CombatEnabled(source) && p != null && !p.IsNpc) allow = MemberIn(source, p);
            else if (CombatEnabled(source) && victim is BaseVehicle)
                allow = victim.OwnerID != 0 && source.Members.Contains(victim.OwnerID) && PositionIn(source, victim.transform.position);
            if (allow) return truePve ? (object)true : null;
            Block(hit); return truePve ? (object)false : true;
        }
        private object CanEntityTakeDamage(BaseCombatEntity entity, HitInfo hit) => DamageRule(entity, hit, true);
        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo hit) => DamageRule(entity, hit, false);
        private object OnNpcTarget(BaseEntity npc, BaseEntity target)
        {
            var r = Claim(npc); if (r == null || !Enemy(r, npc)) return null;
            return CombatEnabled(r) && (npc.GetParentEntity() != null || PositionIn(r, npc.transform.position)) && MemberIn(r, target as BasePlayer) ? null : (object)false;
        }
        private object OnNpcTargetSense(BaseEntity npc, BaseEntity target, AIBrainSenses senses) => OnNpcTarget(npc, target);
        // BEGIN ACTIVATION HANDLER -- executed directly with effect-recording doubles by offline tests.
        private object CanHackCrate(BasePlayer player, HackableLockedCrate crate)
        {
            var r = Claim(crate);
            if (r == null) return null;
            if (r.Closing || r.CleanupPending || r.ActivationPending || r.Progress.Phase != Phase.AwaitingActivation) return false;
            if (Now >= r.Progress.ActivationUntil) { Cancel(r, false, "activation deadline"); return false; }
            if (crate.net.ID.Value != r.MainId || !MemberIn(r, player)) return false;
            QueueScene(r, SceneKind.Activate, player, crate);
            // Always suppress vanilla StartHacking / HackingStarted for our reserved main crate.
            return false;
        }
        // END ACTIVATION HANDLER
        private void ValidateActivation(Run r, HackableLockedCrate crate)
        {
            if (!settings.Enabled || (!settings.ProtectionAndLootIntegrationVerified && !settings.AllowUnverifiedTesting) || !Dependencies() || !Rules.SameMap(r.MapId, SaveRestore.WipeId)) throw new Exception("Activation dependencies unavailable");
            // The red-room door may close normally after admission; it is not an activation prerequisite.
            if (crate.IsBeingHacked() || crate.IsFullyHacked() || crate.HasBeenLooted() || crate.inventory == null) throw new Exception("Native crate changed during reservation");
            if (nativeCrates.Count > MaxDispatchVehicles || nativeNpcs.Count > MaxDispatchVehicles || CH47HelicopterAIController.activeScientistCH47s.Count > MaxDispatchVehicles) throw new Exception("Activation candidate limit exceeded");
            var monuments = Monuments.Take(MaxDispatchVehicles + 1).ToArray();
            if (monuments.Length > MaxDispatchVehicles) throw new Exception("Activation monument limit exceeded");
            var monument = monuments.FirstOrDefault(m => m.name == r.Layout.MonumentPrefab && Vector3.Distance(m.transform.position, r.Origin.Vector) < 1f);
            var boxes = nativeCrates.ToArray();
            if (FindNativeMain(boxes, monument, monuments, r.Layout.NativeMainPrefab, World(r, r.Layout.MainCrate), r.Layout.MatchTolerance) != crate ||
                HasExtraCrate(boxes, crate, r.Layout.NativeMainPrefab, c => BoxContains(r, c.transform.position) || HasMapSpawnLink(c, monument, monuments))) throw new Exception("Native main or extra-crate conflict changed during reservation");
            if (nativeNpcs.Any(n => !n.IsDestroyed && !n.IsDead() && n.PrefabName == r.Layout.HeavyPassengerPrefab && BoxContains(r, n.transform.position)) ||
                CH47HelicopterAIController.activeScientistCH47s.Any(h => h != null && !h.IsDestroyed && (Vector3.Distance(h.landingTarget, World(r, r.Layout.Landing)) < 100 || BoxContains(r, h.transform.position)))) throw new Exception("Native reinforcement conflict during reservation");
        }
        private object LootRule(BasePlayer player, BaseEntity entity)
        {
            var r = Claim(entity); if (r == null) return null;
            if (player == null || !r.Members.Contains(player.userID) || r.LootSuspended || r.SettlementPending || r.CleanupPending || r.Progress.Phase == Phase.Review) return false;
            var rec = OwnedRecord(r, entity.net.ID.Value);
            if ((rec.Kind == "crate" || rec.Kind == "main") && (!r.RewardsApplied || (r.Progress.Phase != Phase.AwaitingLoot && r.Progress.Phase != Phase.Looting && r.Progress.Phase != Phase.Finished))) return false;
            if (rec.Kind == "npc" || rec.Kind == "plane" || rec.Kind == "seat" || rec.Kind == "marker") return false;
            return null;
        }
        // BEGIN ACTUAL LOOT OPEN -- exercised by a deferred-hook production harness.
        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            var r = Claim(entity);
            if (r == null || r.Progress.Phase != Phase.AwaitingLoot) return;
            // StartLootingEntity may call this before the container is attached to PlayerLoot.
            NextTick(() => StartActualLoot(player, entity));
        }
        private void StartActualLoot(BasePlayer player, BaseEntity entity)
        {
            var r = Claim(entity);
            if (r == null || r.Closing || r.Progress.Phase != Phase.AwaitingLoot || !r.RewardsApplied || !ProtectionDependencies() || !MemberIn(r, player) || LootRule(player, entity) != null) return;
            var record = OwnedRecord(r, entity.net.ID.Value);
            if (record == null || (record.Kind != "main" && record.Kind != "crate")) return;
            var storage = entity as StorageContainer;
            var loot = player.inventory?.loot;
            if (storage?.inventory == null || loot == null || loot.entitySource != entity || !loot.containers.Contains(storage.inventory)) return;
            if (!r.Progress.StartLoot(Now, Rules.LootSeconds(r.Layout.Large, Rules.TierIndex(r.Tier)))) return;
            if (!Save(r))
            {
                r.LootSuspended = true; r.Progress.Phase = Phase.Review; r.Reason = "First loot-open persistence requires review";
                foreach (var rec in r.RewardRecords)
                { var box = Matching(r, rec) as HackableLockedCrate; if (box != null) LockCrate(box); }
                player.EndLooting();
                Tell(r, "领取已暂停，请联系管理员核对搜刮时间。"); return;
            }
            Tell(r, $"队员已首次打开奖励箱，全场共享{Rules.LootSeconds(r.Layout.Large, Rules.TierIndex(r.Tier)) / 60}分钟搜刮计时现在开始。"); Display(r);
        }
        private bool TransferAllowed(BasePlayer player, BaseEntity entity)
        {
            if (LootRule(player, entity) != null) return false;
            var r = Claim(entity);
            if (r == null || r.Progress.Phase != Phase.AwaitingLoot) return true;
            // A missed/delayed open notification must not strand an attached, authorized loot UI.
            // This runs the same guarded, durable transition; probes without actual attachment still do nothing.
            StartActualLoot(player, entity);
            if (LootRule(player, entity) != null) return false;
            var record = OwnedRecord(r, entity.net.ID.Value);
            return r.Progress.Phase != Phase.AwaitingLoot || record == null || record.Kind != "main" && record.Kind != "crate";
        }
        // END ACTUAL LOOT OPEN
        private object CanLootEntity(BasePlayer player, StorageContainer entity) => LootRule(player, entity);
        private object CanLootEntity(BasePlayer player, LootableCorpse entity) => LootRule(player, entity);
        private object CanLootEntity(BasePlayer player, DroppedItemContainer entity) => LootRule(player, entity);
        private object QuickSortExcluded(BasePlayer player, BaseEntity entity) => Claim(entity) != null && !TransferAllowed(player, entity) ? (object)true : null;
        private object CanMoveItem(Item item, PlayerInventory inventory, ItemContainerId target, int slot, int amount, ItemMoveModifier modifiers)
        {
            var sourceEntity = item?.parent?.entityOwner;
            if (sourceEntity == null) return null;
            var r = Claim(sourceEntity);
            if (r == null) return null;
            // Server-side transfers with no player cannot bypass the activity owner list.
            return inventory?.GetCastedEntity() == null || !TransferAllowed(inventory.GetCastedEntity(), sourceEntity) ? (object)false : null;
        }
        private object CanAcceptItem(ItemContainer destination, Item item, int targetPos, BasePlayer player)
        {
            if (NativeCorpseBagTransfer(destination, item, player)) return null;
            var source = item?.parent?.entityOwner;
            if (source == null || Claim(source) == null || destination == item.parent) return null;
            // Covers direct server-side MoveToContainer calls as well as player inventory RPC.
            var receiver = destination?.playerOwner;
            return receiver != null && TransferAllowed(receiver, source) ? null : (object)ItemContainer.CanAcceptResult.CannotAccept;
        }
        private object CanPickupEntity(BasePlayer player, BaseEntity entity) => Claim(entity) == null ? null : (object)false;
        private void Display(Run r)
        {
            var remaining = Math.Max(0, r.Progress.Expected.Count - r.Progress.Killed.Count);
            int arrived = r.Progress.Deliveries.Count(x => x.Arrived(r.Progress.PerWave));
            string times = r.Progress.Phase == Phase.AwaitingActivation ? "预留 " + Duration(r.Progress.ActivationUntil - Now) : r.Progress.Phase == Phase.AwaitingLoot
                ? $"已解锁，首次开箱后计时{Rules.LootSeconds(r.Layout.Large, Rules.TierIndex(r.Tier)) / 60}分钟 · 离场宽限 " + (r.Progress.EmptySince == 0 ? "暂停 20:00" : Duration(1200 - (Now - r.Progress.EmptySince)))
                : r.Progress.Phase == Phase.Looting
                ? "搜刮 " + Duration(r.Progress.LootUntil - Now) + " · 活动科学家仍在场"
                : r.Progress.Wave < r.Progress.Waves ? "下波增援 " + Duration(r.Progress.NextWaveAt - Now) + " · 全部到场即解锁"
                : "等待运输完成 · 全部到场即解锁";
            string stage = r.Progress.Phase == Phase.AwaitingActivation ? "待队员开始破解主箱" : r.Progress.Phase == Phase.AwaitingLoot ? "待首次开箱" : r.Progress.Wave == 0 ? "准备中" : "到场 " + arrived + "/" + r.Progress.Waves + " · 存活约 " + remaining;
            string text = "油井 · " + TierName(r.Tier) + "  波次 " + r.Progress.Wave + "/" + r.Progress.Waves + " · " + stage + "\n" + times;
            foreach (var id in r.Members)
            {
                var player = BasePlayer.FindByID(id); if (player == null || !player.IsConnected) continue;
                if (displayedText.TryGetValue(id, out var previous) && previous == text && displayed.Contains(id)) continue;
                CuiHelper.DestroyUi(player, UiName);
                var ui = new CuiElementContainer();
                ui.Add(new CuiPanel { Image = { Color = "0.08 0.12 0.16 0.85" }, RectTransform = { AnchorMin = "0.32 0.93", AnchorMax = "0.68 0.985" }, CursorEnabled = false }, "Hud", UiName);
                ui.Add(new CuiLabel { Text = { Text = text, FontSize = 13, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" } }, UiName);
                CuiHelper.AddUi(player, ui); displayed.Add(id); displayedText[id] = text;
            }
        }
        private string Duration(double seconds) { int s = Math.Max(0, (int)seconds); return (s / 60) + ":" + (s % 60).ToString("00"); }
        private static string PlayerPhase(Phase phase)
        {
            switch (phase)
            {
                case Phase.AwaitingActivation: return "等待队员破解主箱";
                case Phase.Prepared: case Phase.Flying: case Phase.Fighting: case Phase.Intermission: return "增援中";
                case Phase.Settling: return "奖励准备中";
                case Phase.AwaitingLoot: return "箱子已解锁，首次开箱开始搜刮计时";
                case Phase.Looting: return "搜刮中";
                case Phase.Review: return "奖励待核对，请联系管理员";
                default: return "已结束";
            }
        }
        [ChatCommand("oilrig")]
        private void Command(BasePlayer player, string command, string[] args)
        {
            if (args.Length > 0 && args[0] == "claim")
            {
                if (!QueueRefunds(player.userID)) Notice(player, ioFailed ? "退票暂不可用，请联系管理员。" : "操作繁忙，请稍后重试。");
                return;
            }
            var run = LatestMemberRun(player.userID);
            if (run != null) { SendReply(player, "油井 " + TierName(run.Tier) + " · " + PlayerPhase(run.Progress.Phase) + " · 波次 " + run.Progress.Wave + "/" + run.Progress.Waves); return; }
            SendReply(player, "持活动卡到油井红卡房刷卡开场，再由队员开始破解主箱。卡在开场时消耗；待退卡用 /oilrig claim 领取。");
        }
        private object[] EntryDiagnostics()
        {
            var monuments = Monuments.ToArray();
            var boxes = nativeCrates.Where(c => !c.IsDestroyed).ToArray();
            return settings.Layouts.Where(l => l != null).Select(l => {
                var matches = monuments.Where(m => m.name == l.MonumentPrefab && Vector3.Distance(m.transform.position, l.MonumentPosition.Vector) < 1f).ToArray();
                var monument = matches.Length == 1 ? matches[0] : null;
                var reader = monument == null ? null : NearEntity<CardReader>(monument.transform.TransformPoint(l.Reader.Vector), l.MatchTolerance);
                var door = monument == null ? null : NearEntity<Door>(monument.transform.TransformPoint(l.Door.Vector), l.MatchTolerance);
                var main = monument == null ? null : FindNativeMain(boxes, monument, monuments, l.NativeMainPrefab, monument.transform.TransformPoint(l.MainCrate.Vector), l.MatchTolerance);
                var probe = monument == null ? null : new Run { Origin = new Point(monument.transform.position), Yaw = monument.transform.eulerAngles.y, Layout = l };
                int extras = monument == null ? 0 : boxes.Count(c => c != main && c.PrefabName == l.NativeMainPrefab &&
                    (HasMapSpawnLink(c, monument, monuments) || BoxContains(probe, c.transform.position)));
                return (object)new { site = l.Id, bound = l.RuntimeBound, bindingError = l.BindingError, mapMatches = l.MapId == SaveRestore.WipeId,
                    readerPresent = reader != null, readerPowered = reader != null && reader.IsPowered(),
                    doorClosed = door != null && !door.IsOpen(), nativeMainPresent = main != null,
                    nativeMainReady = main != null && !main.IsBeingHacked() && !main.IsFullyHacked() && !main.HasBeenLooted(),
                    extraNativeCrates = extras, siteOccupied = sites.ContainsKey(l.Id) };
            }).ToArray();
        }
        [ConsoleCommand("oilrig.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            SendReply(arg, JsonConvert.SerializeObject(new
            {
                enabled = settings != null && settings.Enabled,
                unverifiedTesting = settings != null && settings.AllowUnverifiedTesting,
                dependencies = Dependencies(),
                integration = new {
                    autoPassengers = AutoPassengers != null, monuments = MonumentsField != null,
                    spawnEntity = SpawnInstanceEntity != null, spawnGroup = SpawnInstanceUser != null, spawnPoint = SpawnInstancePoint != null,
                    cancelLootTimer = CancelLootTimer != null, startLootTimer = StartLootTimer != null,
                    lootTimerLength = LootTimerLength != null, lootTimerStart = LootTimerStart != null,
                    betterLoot = BetterLoot != null && BetterLoot.IsLoaded,
                    cardsLoaded = OilRigCards != null && OilRigCards.IsLoaded,
                    cardsReady = OilRigCards != null && OilRigCards.IsLoaded && OilRigCards.Call("IsReady") is bool ready && ready
                },
                protectionDependencies = ProtectionDependencies(),
                patchReady,
                initialized,
                persistenceFault = ioFailed,
                deferredRunSaves = deferredRuns.Count, deferredOverflow, recoveringRunState,
                journalBytes = runJournal?.Bytes ?? 0, checkpointThresholdBytes = RunCheckpointBytes,
                nativeCandidatesReady,
                indexedCrates = nativeCrates.Count, indexedNpcs = nativeNpcs.Count, indexedVehicles = nativeVehicles.Count,
                configuredLayouts = settings?.Layouts?.Count ?? 0,
                boundLayouts = settings?.Layouts?.Count(l => l != null && l.RuntimeBound) ?? 0,
                entries = EntryDiagnostics(),
                verifiedLayouts = settings?.Layouts?.Count(l => l != null && l.Verified && l.MapId == SaveRestore.WipeId) ?? 0,
                activeEvents = data?.Runs?.Count(IsActive) ?? 0,
                firstWaveDelaySeconds = 60,
                waveIntervalSeconds = 60,
                unlockRule = "all scheduled waves arrived; kills not required",
                lootTimerRule = "small: 30/35/40/45 minutes; large: 35/40/45/50 minutes after first actual reward-crate open; all reward crates empty ends early",
                awaitingFirstOpen = data?.Runs?.Count(r => r.Progress.Phase == Phase.AwaitingLoot) ?? 0,
                lootScenes = data?.Runs?.Where(r => Rules.SameMap(r.MapId, SaveRestore.WipeId) && r.Progress.Phase == Phase.Looting)
                    .Select(r => new { site = r.SiteId, tier = r.Tier, secondsRemaining = Math.Max(0, r.Progress.LootUntil - Now),
                        crates = r.RewardRecords.Select(x => new { kind = x.Kind, emptyOnRemoval = x.EmptyOnRemoval, remainingItems = RemainingRewardItems(r, x) }).ToArray() }).ToArray(),
                retainedEnemyScenes = data?.Runs?.Count(r => r.Progress.TimedSurvival && !r.RadiationCleaned && r.Progress.Phase == Phase.Finished) ?? 0,
                pendingEnemyCleanup = data?.Runs?.Count(r => r.RadiationCleanupPending) ?? 0,
                ownershipClaims = owned.Count, ownershipSweepQueued = ownedSweep.Count, ownedSweepLastVisits, ownedSweepVisits,
                ownedSweepRetired, ownershipSweepMaxSliceMs = ownedSweepMaxMs,
                refundQueuedOwners = refundQueuedOwners.Count, refundsCompleted, refundMaxSliceMs = refundMaxMs,
                pendingSceneWork = scenes.Count, sceneSlices, sceneCompleted, sceneMaxMs, scenePreparationMaxMs, sceneFaults,
                pendingDispatches = dispatches.Count, dispatchCompleted, dispatchSlices, dispatchVehicleVisits, dispatchMapFault,
                dispatchMaxSliceMs = dispatchMaxMs, dispatchPreparationMaxSliceMs = dispatchPreparationMaxMs
            }));
        }

        [ConsoleCommand("oilrig.layout.inspect")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            var p = arg.Player(); if (p == null || !p.IsAdmin) return;
            var m = Monuments.OrderBy(x => Vector3.Distance(x.transform.position, p.transform.position)).FirstOrDefault();
            if (m == null) return;
            var point = m.transform.InverseTransformPoint(p.transform.position);
            // Read-only coordinate aid: no config writes, no validation flags, no test items.
            SendReply(arg, "Map=" + SaveRestore.WipeId + " Monument=" + m.name + " Origin=" + m.transform.position + " Local=" + point + " Yaw=" + m.transform.eulerAngles.y + ". This command does not verify a layout.");
        }
        private void OnPlayerDisconnected(BasePlayer player, string reason) { CuiHelper.DestroyUi(player, UiName); displayed.Remove(player.userID); displayedText.Remove(player.userID); noticeAt.Remove(player.userID); }
        private void OnPlayerConnected(BasePlayer player)
        {
            timer.Once(2f, () => { if (player == null || !player.IsConnected) return; QueueRefunds(player.userID); });
        }
        private void OnServerSave() => SaveServerBoundary();
        private void Unload()
        {
            unloading = true;
            if (sceneExecuting != null || dispatchExecuting != null) { unloadDeferred = true; return; }
            CompleteUnload();
        }
        private void CompleteUnload()
        {
            unloading = true; refundScheduled = false; refundQueue.Clear(); refundQueuedOwners.Clear();
            foreach (var work in dispatches.Values.ToArray()) DispatchWorldValid(work);
            try
            {
                if (data != null && !dispatchMapFault)
                {
                    foreach (var r in activeRuns.Values.Where(x => x.Progress.IsUnfinished).ToArray()) Cancel(r, true, "plugin unload");
                    // Settled scenes retain their existing loot and deadline; recovery never repopulates them.
                    foreach (var r in retainedRuns.Values.Concat(activeRuns.Values).Distinct().Where(x => x.Progress.Phase == Phase.AwaitingLoot || x.Progress.Phase == Phase.Looting || x.Progress.Phase == Phase.Review || (x.Progress.Phase == Phase.Finished && x.RewardsApplied)).ToArray())
                    {
                        r.LootSuspended = true; DeferRunSave(r);
                        foreach (var record in r.RewardRecords)
                        {
                            var e = Matching(r, record);
                            if (e is HackableLockedCrate c) LockCrate(c);

                        }
                        EraseZone(r);
                    }
                    // Maintenance is an explicit exception: never leave hostile NPCs after our PVE hooks disappear.
                    foreach (var r in retainedRuns.Values.Where(x => !x.RadiationCleaned).ToArray())
                    {
                        r.RadiationCleanupPending = true; Save(r);
                        CleanupRetainedEnemies(r, "活动插件维护，残留活动科学家已安全清理；已结算箱子不重复生成。");
                    }
                    foreach (var r in terminalCleanup.Values.ToArray()) QueueScene(r, SceneKind.Cleanup);
                    DrainScenes();
                    Save(null, true);
                }
                foreach (var p in BasePlayer.activePlayerList) CuiHelper.DestroyUi(p, UiName);
            }
            finally
            {
                foreach (var work in scenes.Values.ToArray()) RemoveScene(work);
                rigResets.Clear();
                StopDispatches(); ClearNativeCandidates();
                try { patches?.UnpatchAll(PatchId); }
                finally { patches = null; patchReady = false; instance = null; ClearOwnedClaims(); }
            }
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
    private static int[] slot;
    public static bool TryTake(int frame)
    {
        if (slot == null)
        {
            const string key = "owalabuy.rustserver.reward-frame-budget.v1";
            slot = System.AppDomain.CurrentDomain.GetData(key) as int[];
            if (slot == null || slot.Length != 1)
            {
                slot = new[] { int.MinValue };
                System.AppDomain.CurrentDomain.SetData(key, slot);
            }
        }
        if (slot[0] == frame) return false;
        slot[0] = frame;
        return true;
    }
}
// END SHARED REWARD FRAME BUDGET
    }
}
