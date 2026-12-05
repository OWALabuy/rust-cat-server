using System;
using System.Collections.Generic;
using System.Globalization;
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
    [Info("DomeEvent", "OWALabuy", "0.2.9")]
    [Description("Opt-in, layout-gated Dome PVE event. Offline first implementation; disabled by default.")]
    public sealed class DomeEvent : RustPlugin
    {
        [PluginReference] private Plugin ZoneManager, TruePVE, PreventLooting, HeliChallenge, OilRigWaves;
        private Plugin OilRigCards => OilRigWaves;
        private const string PatchId = "local.rustserver.domeevent.v1";
        private const string UiName = "DomeEvent.Status";
        private const string DataName = "DomeEvent/state";
        private const string HeliPrefab = "assets/prefabs/npc/patrol helicopter/patrolhelicopter.prefab";
        private static DomeEvent instance;
        private static PatrolHelicopter rocketEmitter;
        private static Claim fireEmitter;
        private Harmony harmony;
        private Settings settings;
        private Ledger ledger;
        private RecordJournal domeJournal;
        private readonly Dictionary<ulong, Claim> dirtyClaims = new Dictionary<ulong, Claim>();
        private string DomePath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, DataName + ".json");
        private bool storageHealthy, patchesReady, unloading, cleaning, spawningRewards, generatingNpcs;
        private static readonly FieldInfo MonumentsField = typeof(TerrainPath).GetField("Monuments", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private MonumentInfo monument;
        private Vector3 center;
        private string layoutBindingStatus = "not initialized", boundSave;
        private double nextLayoutBind;
        // Local reuse of ConvoyEvent's exact container-owner index; no global movement scans.
        private readonly Dictionary<ItemContainer, BaseEntity> containerOwners = new Dictionary<ItemContainer, BaseEntity>();
        private readonly Dictionary<BaseEntity, HashSet<ItemContainer>> entityContainers = new Dictionary<BaseEntity, HashSet<ItemContainer>>();
        private readonly Dictionary<BaseEntity, Claim> pending = new Dictionary<BaseEntity, Claim>();
        private readonly HashSet<ulong> uiPlayers = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> uiTexts = new Dictionary<ulong, string>();
                private readonly Dictionary<ulong, BaseEntity> live = new Dictionary<ulong, BaseEntity>();
                private readonly Dictionary<ulong, double> boundarySince = new Dictionary<ulong, double>();
        private double Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private Session Current => ledger?.Current;

        // BEGIN DOME PURE RULES -- extracted verbatim by tools/test-dome-event.py.
        public enum Phase { Waiting, Helicopter, Scientists, Settling, Looting, Ended, Cancelled }
        public sealed class Session
        {
            public string Id;
            public Phase Phase;
            public List<ulong> Members = new List<ulong>();
            public double OpenUntil, AbsentUntil, LootUntil;
            public ulong InsideBox, TopBox, Heli;
            public List<ulong> Npcs = new List<ulong>();
            public List<ulong> HeliBoxes = new List<ulong>();
            public List<ulong> DefeatedNpcs = new List<ulong>();
            public bool CardsFinalized, LootWarningSent, CleanupPending;
        }
        public static class Rules
        {
            public const double IdleSeconds = 3000, LootSeconds = 1200, MinIntervalSeconds = 1800, MaxIntervalSeconds = 3600;
            public const int ScientistCount = 4;
            public static double NextOpening(double endedAt, double sample)
                => endedAt + MinIntervalSeconds + Math.Max(0, Math.Min(1, sample)) * (MaxIntervalSeconds - MinIntervalSeconds);
            // Flight targets use an inner horizontal disk and a roof clearance band.
            // Keep the existing 3D event boundary for player protection.
            public static float[] FlightOffset(float x, float y, float z, float radius, float roof)
            {
                float horizontal = Math.Min(90f, radius * 0.6f);
                float low = roof + 20f, high = Math.Max(low, Math.Min(80f, radius * 0.55f));
                if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z))
                    return new[] { 0f, low, 0f };
                double length = Math.Sqrt((double)x * x + (double)z * z);
                if (length > horizontal) { x = (float)(x / length * horizontal); z = (float)(z / length * horizontal); }
                return new[] { x, Math.Max(low, Math.Min(high, y)), z };
            }
            public static bool LayoutPermitted(bool verified, bool testing) => verified || testing;
            public static bool ValidScientistLayout(int groundNormal, int groundHeavy, int topNormal, int topHeavy)
                => groundNormal == 0 && groundHeavy == 0 && topNormal == 2 && topHeavy == 2;
            public static bool NeedsRewardDependencies(Phase p) => p != Phase.Looting;
            public static bool MayFight(bool member, bool connected, bool alive, bool sleeping, bool inside) => member && connected && alive && !sleeping && inside;
            public static bool Active(Phase p) => p == Phase.Helicopter || p == Phase.Scientists;
            public static bool Terminal(Phase p) => p == Phase.Ended || p == Phase.Cancelled;
            public static bool Claim(Session s, double now, IEnumerable<ulong> members)
            {
                if (s == null || s.Phase != Phase.Waiting || now >= s.OpenUntil) return false;
                var fixedMembers = members.Where(x => x != 0).Distinct().ToList();
                if (fixedMembers.Count == 0) return false;
                s.Members = fixedMembers; s.Phase = Phase.Helicopter;
                s.OpenUntil = 0; s.AbsentUntil = 0; return true;
            }
            public static bool Expired(Session s, double now, bool hasLivingMember)
            {
                if (s.Phase == Phase.Waiting) return now >= s.OpenUntil;
                if (s.Phase == Phase.Looting) return now >= s.LootUntil;
                if (!Active(s.Phase)) return false;
                if (hasLivingMember) { s.AbsentUntil = 0; return false; }
                if (s.AbsentUntil == 0) s.AbsentUntil = now + IdleSeconds;
                return now >= s.AbsentUntil;
            }
            public static bool HeliComplete(Session s, int crates)
            {
                if (s.Phase != Phase.Helicopter || crates != 4) return false;
                s.Phase = Phase.Scientists; return true;
            }
            public static bool BeginSettlement(Session s)
            {
                if (s.Phase != Phase.Scientists || s.Npcs.Count != ScientistCount || s.DefeatedNpcs.Distinct().Count() != ScientistCount) return false;
                s.Phase = Phase.Settling; return true;
            }
            public static bool CommitSettlement(Session s, double now)
            {
                if (s.Phase != Phase.Settling || s.TopBox == 0 || !s.CardsFinalized) return false;
                s.Phase = Phase.Looting; s.LootUntil = now + LootSeconds; return true;
            }
            public static bool CanEndEmpty(Session s, bool insideEmpty, bool topEmpty, int emptyHeliBoxes)
                => s.Phase == Phase.Looting && s.HeliBoxes.Count == 4 && insideEmpty && topEmpty && emptyHeliBoxes == 4;
            public static bool CancelUnfinished(Session s)
            {
                if (s == null || Terminal(s.Phase) || s.Phase == Phase.Looting) return false;
                s.Phase = Phase.Cancelled; return true;
            }
            public static bool SameIdentity(string savedMap, string actualMap, string savedPrefab, string actualPrefab, ulong token, ulong owner)
                => !string.IsNullOrEmpty(savedMap) && savedMap == actualMap && savedPrefab == actualPrefab && token != 0 && token == owner;
            public static bool BoundaryExpired(double now, double started) => now - started >= 30;
            public static bool MayOpenNext(bool online, double now, double next, Session s)
                => online && now >= next && (s == null || Terminal(s.Phase) && !s.CleanupPending);
        }
        // END DOME PURE RULES

        private sealed class Point
        {
            public float X, Y, Z;
            public Vector3 Vector => new Vector3(X, Y, Z);
        }
        private sealed class Layout
        {
            public bool Verified;
            public string MonumentName = "";
            public Point CenterOffset = new Point();
            public float Radius;
            public Point InsideBox = new Point(), TopBox = new Point(), Helicopter = new Point();
            public List<Point> GroundNormal = new List<Point>(), GroundHeavy = new List<Point>();
            public List<Point> TopNormal = new List<Point>(), TopHeavy = new List<Point>();
        }
        private sealed class Settings
        {
            public bool Enabled = false;
            public bool AllowUnverifiedTesting = false;
            public Layout Layout = new Layout();
            public string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
            public string NormalScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
            public string HeavyScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
            public string MarkerPrefab = "assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab";
            public string MarkerName = "大铁球活动";
            public string HelicopterLootTier = "easy";
        }
        private enum Kind { InsideBox, TopBox, HeliBox, Heli, Npc, Corpse, Debris, Projectile, Fire, Marker }
        private sealed class Claim
        {
            [JsonIgnore] public DomeContext SpawnContext;
            public ulong Id, Token;
            public string EventId, Prefab;
            public Kind Kind;
            public List<ulong> Members = new List<ulong>();
            public bool Empty, Ready, Killed, Populated, Quarantined;
        }
        private sealed class Ledger
        {
            public string Epoch;
            public long Sequence;
            public int Version = 1;
            public string SaveIdentity;
            public Session Current;
            public double NextOpen;
            public int ScheduleVersion;
            public Dictionary<ulong, Claim> Entities = new Dictionary<ulong, Claim>();
        }
        private sealed class SessionState
        {
            [JsonProperty(Required = Required.Always)] public string SaveIdentity;
            [JsonProperty(Required = Required.AllowNull)] public Session Current;
            [JsonProperty(Required = Required.Always)] public double NextOpen;
            [JsonProperty(Required = Required.Always)] public int ScheduleVersion;
        }
        protected override void LoadDefaultConfig() { settings = new Settings(); Config.WriteObject(settings, true); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try { settings = Config.ReadObject<Settings>(); if (settings?.Layout == null) throw new Exception("Missing layout"); }
            catch (Exception ex) { settings = new Settings(); PrintError("Invalid config; closed: " + ex.Message); }
        }
        private void Init()
        {
            instance = this;
            try
            {
                ledger = System.IO.File.Exists(DomePath) ? JsonConvert.DeserializeObject<Ledger>(System.IO.File.ReadAllText(DomePath)) : new Ledger();
                OpenDomeJournal(); RebuildDomeIndexes();
                storageHealthy = true;
            }
            catch (Exception ex) { ledger = new Ledger(); storageHealthy = false; PrintError("Unreadable ledger; closed without overwrite: " + ex.Message); }
        }
        private static string CurrentSaveIdentity() => MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
        // BEGIN DOME MAP CONTEXT
        private bool mapBound, bindingMap, domeRetired;
        private long domeBirth;
        private int domeSeed, domeSize;
        private string domeWipe, domeIdentity;
        private sealed class DomeContext { public Session Run; public string World, Epoch; }
        private bool DomeWorldMatches() => ReferenceEquals(instance, this) && !domeRetired && mapBound && ledger != null && ledger.SaveIdentity == domeIdentity &&
            SaveRestore.SaveCreatedTime != default(DateTime) && SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks == domeBirth &&
            unchecked((int)World.Seed) == domeSeed && (int)World.Size == domeSize && SaveRestore.WipeId == domeWipe;
        private DomeContext CaptureDomeContext()
        {
            if (!DomeWorldMatches()) throw new InvalidOperationException("Dome world is not bound");
            return new DomeContext { Run = Current, World = domeIdentity, Epoch = ledger.Epoch };
        }
        private bool DomeContextMatches(DomeContext context, bool ending = false) => context != null && DomeWorldMatches() &&
            ReferenceEquals(instance, this) && ReferenceEquals(Current, context.Run) && ledger.Epoch == context.Epoch && domeIdentity == context.World &&
            (ending || !unloading && Current != null && !Rules.Terminal(Current.Phase));
        private void RequireDomeContext(DomeContext context, bool ending = false)
        { if (!DomeContextMatches(context, ending)) throw new InvalidOperationException("Dome context changed during native work"); }
        private void QueueDome(Action action)
        {
            if (!DomeWorldMatches() || Current == null) return;
            QueueDome(CaptureDomeContext(), action);
        }
        private void QueueDome(DomeContext context, Action action)
        {
            if (!DomeContextMatches(context)) return;
            if (domeRecovering) { timer.Once(.1f, () => QueueDome(context, action)); return; }
            NextTick(() => { if (DomeContextMatches(context)) action(); });
        }
        private bool domeStarted, domeStarting, domeIdentityRetryPending;
        private int domeIdentityRetryGeneration;
        private double domeIdentityDiagnosticAfter;
        private bool TryStartDomeIdentity()
        {
            if (!storageHealthy || domeStarted || domeStarting || domeRetired || unloading || !ReferenceEquals(instance, this)) return false;
            if (SaveRestore.SaveCreatedTime == default(DateTime) || string.IsNullOrEmpty(SaveRestore.WipeId) || World.Size == 0)
            {
                if (!domeIdentityRetryPending)
                {
                    domeIdentityRetryPending = true; int generation = domeIdentityRetryGeneration;
                    if (Now >= domeIdentityDiagnosticAfter) { PrintWarning("Dome world identity is not ready; retrying initialization."); domeIdentityDiagnosticAfter = Now + 30; }
                    timer.Once(5f, () =>
                    {
                        if (generation != domeIdentityRetryGeneration || domeRetired || unloading || !ReferenceEquals(instance, this)) return;
                        domeIdentityRetryPending = false; OnServerInitialized();
                    });
                }
                return false;
            }
            domeIdentityRetryGeneration++; domeIdentityRetryPending = false; domeStarting = true; return true;
        }
        private void CancelDomeIdentityRetry()
        { domeIdentityRetryGeneration++; domeIdentityRetryPending = false; }
        private void BindDomeMap()
        {
            mapBound = false;
            string current = CurrentSaveIdentity();
            bindingMap = true;
            try
            {
                if (MapIdentity.SameSave(ledger.SaveIdentity, current))
                {
                    if (ledger.SaveIdentity != current)
                    { ledger.SaveIdentity = current; if (!CheckpointDome(true)) throw new System.IO.IOException("Cannot commit normalized Dome identity"); }
                }
                else
                {
                    bool strong = MapIdentity.SameSave(ledger.SaveIdentity, ledger.SaveIdentity);
                    if (!strong && (ledger.Entities.Count != 0 || Current != null && (!Rules.Terminal(Current.Phase) || Current.CleanupPending) || dirtyClaims.Count != 0 || pending.Count != 0 || scientistDeployment != null))
                        throw new InvalidOperationException("Unbound legacy Dome obligations retained for review");
                    // An empty legacy state is retired, not treated as proof of this world.
                    if (!string.IsNullOrEmpty(ledger.SaveIdentity)) MapIdentity.Archive(DomePath, ledger);
                    ledger = new Ledger { SaveIdentity = current, NextOpen = Now, ScheduleVersion = 1, Epoch = ledger.Epoch, Sequence = domeJournal.Sequence };
                    // The isolated old ledger must not leave runtime references that
                    // become authoritative again when this instance binds a new world.
                    StopScientistDeployment(); domeCleanup = null; cleaning = false; live.Clear(); pending.Clear();
                    sourceHistory.Clear(); sourceRemovalAfter.Clear(); sourceDeadlines.Clear(); sourceDeadlineByEntity.Clear(); boundarySince.Clear();
                    containerOwners.Clear(); entityContainers.Clear();
                    dirtyClaims.Clear(); RebuildDomeIndexes();
                    if (!CheckpointDome(true)) throw new System.IO.IOException("Cannot commit current Dome identity");
                }
                domeIdentity = current; domeBirth = SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks;
                domeSeed = unchecked((int)World.Seed); domeSize = (int)World.Size; domeWipe = SaveRestore.WipeId;
                mapBound = true;
            }
            finally { bindingMap = false; }
        }
        // END DOME MAP CONTEXT
        // BEGIN DOME NATIVE REWARD WORK
        private sealed class DomeNativeWork { public DomeContext Context; public Action Action; }
        private readonly Queue<DomeNativeWork> domeNativeWork = new Queue<DomeNativeWork>();
        private bool domeNativeScheduled;
        private int domeNativeFrame = -1;
        private void QueueDomeNative(DomeContext context, Action action)
        {
            if (!DomeContextMatches(context)) return;
            if (domeNativeWork.Count >= 64) throw new InvalidOperationException("Dome native reward queue limit exceeded");
            domeNativeWork.Enqueue(new DomeNativeWork { Context = context, Action = action }); ScheduleDomeNative();
        }
        private void ScheduleDomeNative()
        {
            if (domeNativeScheduled || unloading || domeNativeWork.Count == 0) return;
            domeNativeScheduled = true; timer.Once(.01f, ContinueDomeNative);
        }
        private void ContinueDomeNative()
        {
            domeNativeScheduled = false;
            if (unloading || !ReferenceEquals(instance, this)) return;
            if (!storageHealthy) { domeNativeWork.Clear(); return; }
            if (domeNativeFrame == Time.frameCount || !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleDomeNative(); return; }
            domeNativeFrame = Time.frameCount;
            if (domeNativeWork.Count > 0)
            {
                var work = domeNativeWork.Dequeue();
                if (DomeContextMatches(work.Context))
                    try { work.Action(); }
                    catch (Exception ex) { PrintError("Dome native reward work failed: " + ex.Message); if (DomeContextMatches(work.Context)) Finish(false, "武直奖励准备失败"); }
            }
            ScheduleDomeNative();
        }
        // END DOME NATIVE REWARD WORK
        private void OnServerInitialized()
        {
            if (!TryStartDomeIdentity()) return;
            try
            {
            try { BindDomeMap(); }
            catch (Exception ex) { storageHealthy = false; PrintError("Map binding closed before entity recovery: " + ex.Message); return; }
            if (ledger.ScheduleVersion < 1)
            {
                // One-time migration of an idle old two-hour schedule. Active rewards keep their deadline.
                if ((Current == null || Rules.Terminal(Current.Phase)) && ledger.NextOpen > Now)
                    ledger.NextOpen = Rules.NextOpening(Now, UnityEngine.Random.value);
                ledger.ScheduleVersion = 1;
                if (!Save()) return;
            }
            patchesReady = InstallPatches();
            if (!patchesReady) return;
            domeRecovering = true; ContinueDomeRecovery(CaptureDomeContext());
            }
            finally { if (!domeRecovering) domeStarting = false; }
        }
        private void CompleteDomeStartup()
        {
            try
            {
            if (!CheckpointDome(true)) return;
            ResolveLayout();
            if (settings.Enabled && settings.AllowUnverifiedTesting && !settings.Layout.Verified)
                PrintWarning("Unverified Dome layout test enabled; flight and NPC positions require in-game acceptance.");
            if (Current != null && !Rules.Terminal(Current.Phase) && Current.Phase != Phase.Looting)
                Finish(false, "重载/重启：未完成活动已取消");
            ResumeTerminalDomeCleanup();
            if (Current?.Phase == Phase.Looting)
            {
                // No Register/Finalize calls for restored boxes: their contents are final.
                if (!patchesReady || !MakeZone()) Finish(true, "保护依赖不可用，已结算活动安全结束");
                else RefreshMarkers();
            }
            domeStarted = true;
            timer.Every(1f, Tick);
            }
            finally { domeStarting = false; }
        }
        private void Unload()
        {
            CancelDomeIdentityRetry();
            var context = DomeWorldMatches() ? CaptureDomeContext() : null;
            unloading = true; StopScientistDeployment();
            try
            {
                if (!DomeContextMatches(context, true)) return;
                if (storageHealthy && Current != null && !Rules.Terminal(Current.Phase) && Current.Phase != Phase.Looting)
                    Finish(false, "插件卸载：未完成活动取消");
                if (Current?.CleanupPending == true)
                { ResumeDomeCleanup(); DrainDomeCleanup(); }
                if (!DomeContextMatches(context, true)) return;
                foreach (var id in uiPlayers.ToArray())
                { if (!DomeContextMatches(context, true)) return; HideUi(BasePlayer.FindByID(id)); }
                if (Current != null) RemoveZone();
                if (!DomeContextMatches(context, true)) return;
                QuarantineRetained();
                if (!DomeContextMatches(context, true)) return;
                CheckpointDome(true); KillMarkers();
                if (DomeContextMatches(context, true)) CheckpointDome();
            }
            finally
            {
                domeRetired = true; mapBound = false; domeCleanup = null;
                cleanupClaims.Clear(); cleanupNodes.Clear(); cleaning = false;
                try { harmony?.UnpatchAll(PatchId); }
                finally { containerOwners.Clear(); entityContainers.Clear(); eventClaimIds.Clear(); eventMarkerIds.Clear(); uiTexts.Clear(); if (ReferenceEquals(instance, this)) instance = null; }
            }
        }
        private SessionState DomeMetadata() { return new SessionState { SaveIdentity = ledger.SaveIdentity, Current = Current, NextOpen = ledger.NextOpen, ScheduleVersion = ledger.ScheduleVersion }; }
        private bool Save()
        {
            if (!storageHealthy || !DomeWorldMatches()) return false;
            try
            {
                var state = DomeMetadata();
                ValidateSessionState(state);
                string stateJson = JsonConvert.SerializeObject(state);
                if (dirtyClaims.Count == 0 && committedDomeState == stateJson) return true;
                var values = new Dictionary<string, object> { ["state"] = state };
                foreach (var pair in dirtyClaims)
                {
                    if (pair.Value != null)
                    {
                        ValidateClaim(pair.Key, pair.Value);
                        if (!ledger.Entities.TryGetValue(pair.Key, out var current) || !ReferenceEquals(current, pair.Value)) throw new Exception("Replaced Dome claim");
                    }
                    else if (ledger.Entities.ContainsKey(pair.Key)) throw new Exception("Dome tombstone still has a live claim");
                    values.Add(pair.Key.ToString(CultureInfo.InvariantCulture), pair.Value);
                }
                domeJournal.Append(values); committedDomeState = stateJson; dirtyClaims.Clear(); return true;
            }
            catch (Exception ex) { storageHealthy = false; PrintError("Ledger write failed; fail closed: " + ex.Message); return false; }
        }
        private void MarkClaim(Claim claim)
        {
            if (DomeWorldMatches() && claim != null && claim.Id != 0 && ledger.Entities.TryGetValue(claim.Id, out var current) && ReferenceEquals(current, claim))
            { dirtyClaims[claim.Id] = claim; IndexDomeCleanup(claim); }
        }
        private void RemoveClaim(ulong id, Claim expected)
        {
            if (!DomeWorldMatches() || !ledger.Entities.TryGetValue(id, out var current) || !ReferenceEquals(current, expected)) return;
            UnindexDomeClaim(current);
            ledger.Entities.Remove(id); dirtyClaims[id] = null;
        }
        // BEGIN DOME EVENT INDEXES -- local reuse of MobileEventCombat's exact event view.
        private string committedDomeState;
        private readonly Dictionary<string, HashSet<ulong>> eventClaimIds = new Dictionary<string, HashSet<ulong>>();
        private readonly Dictionary<string, HashSet<ulong>> eventMarkerIds = new Dictionary<string, HashSet<ulong>>();
        // Cleanup obligations only; dead boxes stay until terminal cleanup because active
        // settlement still needs their empty-box receipts. Retained corpses/debris never enter.
        // Linked nodes allow O(1) removal during native Kill callbacks and late-source insertion.
        private readonly Dictionary<string, LinkedList<Claim>> cleanupClaims = new Dictionary<string, LinkedList<Claim>>();
        private readonly Dictionary<ulong, LinkedListNode<Claim>> cleanupNodes = new Dictionary<ulong, LinkedListNode<Claim>>();
        private void UnindexDomeCleanup(Claim claim)
        {
            if (!cleanupNodes.TryGetValue(claim.Id, out var node) || !ReferenceEquals(node.Value, claim)) return;
            var list = node.List; list.Remove(node); cleanupNodes.Remove(claim.Id);
            if (list.Count == 0) cleanupClaims.Remove(claim.EventId);
        }
        private void IndexDomeCleanup(Claim claim)
        {
            if (cleanupNodes.TryGetValue(claim.Id, out var existing))
            {
                if (ReferenceEquals(existing.Value, claim) && (!claim.Killed || IsBox(claim.Kind)) && claim.Kind != Kind.Corpse && claim.Kind != Kind.Debris) return;
                UnindexDomeCleanup(existing.Value);
            }
            if (claim.Killed && !IsBox(claim.Kind) || claim.Kind == Kind.Corpse || claim.Kind == Kind.Debris) return;
            if (!cleanupClaims.TryGetValue(claim.EventId, out var list)) cleanupClaims[claim.EventId] = list = new LinkedList<Claim>();
            cleanupNodes[claim.Id] = list.AddLast(claim);
        }
        private int DomeCleanupCount(string eventId) => eventId != null && cleanupClaims.TryGetValue(eventId, out var list) ? list.Count : 0;
        private static void AddDomeIndex(Dictionary<string, HashSet<ulong>> index, string eventId, ulong id)
        { if (!index.TryGetValue(eventId, out var ids)) index[eventId] = ids = new HashSet<ulong>(); ids.Add(id); }
        private static void RemoveDomeIndex(Dictionary<string, HashSet<ulong>> index, string eventId, ulong id)
        { if (!index.TryGetValue(eventId, out var ids)) return; ids.Remove(id); if (ids.Count == 0) index.Remove(eventId); }
        private void UnindexDomeClaim(Claim claim)
        { RemoveDomeIndex(eventClaimIds, claim.EventId, claim.Id); RemoveDomeIndex(eventMarkerIds, claim.EventId, claim.Id); UnindexDomeCleanup(claim); }
        private void IndexDomeClaim(Claim claim)
        { AddDomeIndex(eventClaimIds, claim.EventId, claim.Id); if (claim.Kind == Kind.Marker) AddDomeIndex(eventMarkerIds, claim.EventId, claim.Id); IndexDomeCleanup(claim); }
        private void TrackDomeClaim(Claim claim)
        {
            if (ledger.Entities.TryGetValue(claim.Id, out var old)) UnindexDomeClaim(old);
            ledger.Entities[claim.Id] = claim; IndexDomeClaim(claim); MarkClaim(claim);
        }
        private bool domeRecovering;
        private readonly Queue<Claim> domeRecoveryClaims = new Queue<Claim>();
        private void RebuildDomeIndexes()
        { eventClaimIds.Clear(); eventMarkerIds.Clear(); cleanupClaims.Clear(); cleanupNodes.Clear(); domeRecoveryClaims.Clear(); foreach (var claim in ledger.Entities.Values) { IndexDomeClaim(claim); domeRecoveryClaims.Enqueue(claim); } }
        private IEnumerable<Claim> DomeClaims(string eventId, bool markersOnly = false)
        {
            if (eventId == null || !(markersOnly ? eventMarkerIds : eventClaimIds).TryGetValue(eventId, out var ids)) yield break;
            foreach (ulong id in ids)
                if (ledger.Entities.TryGetValue(id, out var claim) && claim.EventId == eventId && (!markersOnly || claim.Kind == Kind.Marker)) yield return claim;
        }
        // END DOME EVENT INDEXES
        private static bool FiniteTime(double value) => value >= 0 && !double.IsNaN(value) && !double.IsInfinity(value);
        private static void ValidateSessionState(SessionState state)
        {
            if (state == null || !FiniteTime(state.NextOpen) || state.ScheduleVersion < 0) throw new Exception("Invalid Dome schedule");
            var s = state.Current;
            if (s != null && (string.IsNullOrEmpty(s.Id) || !Enum.IsDefined(typeof(Phase), s.Phase) || s.Members == null || s.Npcs == null || s.HeliBoxes == null ||
                s.DefeatedNpcs == null || !FiniteTime(s.OpenUntil) || !FiniteTime(s.AbsentUntil) || !FiniteTime(s.LootUntil))) throw new Exception("Invalid Dome session");
        }
        private static void ValidateClaim(ulong id, Claim claim)
        {
            if (id == 0 || claim == null || claim.Id != id || claim.Token == 0 || string.IsNullOrEmpty(claim.EventId) || string.IsNullOrEmpty(claim.Prefab) ||
                claim.Members == null || !Enum.IsDefined(typeof(Kind), claim.Kind)) throw new Exception("Invalid Dome claim");
        }
        private void ValidateDomeLedger()
        {
            if (ledger == null || ledger.Version != 1 || ledger.Sequence < 0 || ledger.Entities == null) throw new Exception("Invalid Dome ledger");
            ValidateSessionState(new SessionState { SaveIdentity = ledger.SaveIdentity, Current = Current, NextOpen = ledger.NextOpen, ScheduleVersion = ledger.ScheduleVersion });
            foreach (var pair in ledger.Entities) ValidateClaim(pair.Key, pair.Value);
        }
        private void OpenDomeJournal()
        {
            ValidateDomeLedger(); string path = System.IO.Path.ChangeExtension(DomePath, ".journal");
            if (string.IsNullOrEmpty(ledger.Epoch))
            {
                if (ledger.Sequence != 0 || System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 0) throw new Exception("Dome journal identity snapshot missing");
                ledger.Epoch = Guid.NewGuid().ToString("N"); WriteDomeSnapshot(0);
            }
            if (!Guid.TryParseExact(ledger.Epoch, "N", out _)) throw new Exception("Invalid Dome journal identity");
            domeJournal = new RecordJournal(path, ledger.Epoch, ledger.Sequence, (key, value) =>
            {
                if (key == "state")
                {
                    var state = value.ToObject<SessionState>(); ValidateSessionState(state);
                    ledger.SaveIdentity = state.SaveIdentity; ledger.Current = state.Current; ledger.NextOpen = state.NextOpen; ledger.ScheduleVersion = state.ScheduleVersion; return;
                }
                if (!ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) || id == 0) throw new Exception("Invalid Dome claim identity");
                if (value.Type == Newtonsoft.Json.Linq.JTokenType.Null) { ledger.Entities.Remove(id); return; }
                var claim = value.ToObject<Claim>(); ValidateClaim(id, claim); ledger.Entities[id] = claim;
            });
            ValidateDomeLedger(); domeJournal.Checkpoint(WriteDomeSnapshot); committedDomeState = ledger.SaveIdentity == null ? null : JsonConvert.SerializeObject(DomeMetadata());
        }
        private void WriteDomeSnapshot(long sequence)
        {
            ledger.Sequence = sequence;
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DomePath));
            string temporary = DomePath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(ledger));
                using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                if (System.IO.File.Exists(DomePath)) System.IO.File.Replace(temporary, DomePath, null); else System.IO.File.Move(temporary, DomePath);
            }
            finally { if (System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary); }
        }
        private bool CheckpointDome(bool force = false)
        {
            if (!storageHealthy || !bindingMap && !DomeWorldMatches()) return false;
            try { if (!force) { if ((dirtyClaims.Count > 0) && !Save()) return false; if (domeJournal.Bytes < 4L * 1024 * 1024) return true; } domeJournal.Checkpoint(WriteDomeSnapshot, force); committedDomeState = JsonConvert.SerializeObject(DomeMetadata()); dirtyClaims.Clear(); return true; }
            catch (Exception ex) { storageHealthy = false; PrintError("Ledger checkpoint failed; fail closed: " + ex.Message); return false; }
        }
        private void OnServerSave() { if (Save()) CheckpointDome(); }
        private void RestoreOneDomeClaim(Claim claim)
        {
            if (!ledger.Entities.TryGetValue(claim.Id, out var current) || !ReferenceEquals(current, claim)) return;
            var e = BaseNetworkable.serverEntities.Find(new NetworkableId(claim.Id)) as BaseEntity;
            if (e == null || e.IsDestroyed || !Rules.SameIdentity(ledger.SaveIdentity, CurrentSaveIdentity(), claim.Prefab, e.PrefabName, claim.Token, e.OwnerID))
            { RemoveClaim(claim.Id, claim); return; }
            live[claim.Id] = e; IndexContainers(e);
            if (Current != null && Rules.Terminal(Current.Phase) && claim.EventId == Current.Id && claim.Killed && claim.Kind != Kind.Corpse && claim.Kind != Kind.Debris)
            { claim.Killed = false; MarkClaim(claim); }
            if (claim.Kind == Kind.Debris || claim.Kind == Kind.Fire || claim.Kind == Kind.Projectile) sourceHistory[e] = claim;
        }
        // Synchronous maintenance entry point retained for explicit cold-reconciliation tests.
        private void RestoreClaims()
        { while (domeRecoveryClaims.Count > 0) RestoreOneDomeClaim(domeRecoveryClaims.Dequeue()); }
        private int domeRecoveryFrame = -1;
        private void ContinueDomeRecovery(DomeContext context)
        {
            if (!domeRecovering || unloading || !DomeContextMatches(context, true)) return;
            try
            {
                if (domeRecoveryFrame != Time.frameCount && RewardFrameBudget.TryTake(Time.frameCount))
                {
                    domeRecoveryFrame = Time.frameCount; var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (int count = 0; count < 128 && domeRecoveryClaims.Count > 0; count++)
                    {
                        RequireDomeContext(context, true); var claim = domeRecoveryClaims.Dequeue(); RestoreOneDomeClaim(claim); RequireDomeContext(context, true);
                        if (claim.Quarantined) { RestoreOneDomeQuarantine(claim); RequireDomeContext(context, true); break; }
                        if (clock.Elapsed.TotalMilliseconds >= 1) break;
                    }
                    if (dirtyClaims.Count > 0 && !Save()) { domeRecovering = false; domeStarting = false; return; }
                }
                if (domeRecoveryClaims.Count > 0) { timer.Once(.01f, () => ContinueDomeRecovery(context)); return; }
                domeRecovering = false; CompleteDomeStartup();
            }
            catch (Exception ex) { domeRecovering = false; domeStarting = false; storageHealthy = false; PrintError("Dome recovery closed: " + ex.Message); }
        }
        private IEnumerable<MonumentInfo> Monuments() => TerrainMeta.Path == null ? null : MonumentsField?.GetValue(TerrainMeta.Path) as IEnumerable<MonumentInfo>;
        // BEGIN DOME MAP BINDING -- local geometry follows the current native monument transform.
        private bool ResolveLayout()
        {
            if (!DomeWorldMatches()) return false;
            var l = settings.Layout;
            if (l.CenterOffset == null || !Finite(l.CenterOffset.Vector) || l.GroundNormal == null || l.GroundHeavy == null || l.TopNormal == null || l.TopHeavy == null ||
                !Rules.LayoutPermitted(l.Verified, settings.AllowUnverifiedTesting) ||
                l.MonumentName != "assets/bundled/prefabs/autospawn/monument/small/sphere_tank.prefab" ||
                (float.IsNaN(l.Radius) || float.IsInfinity(l.Radius)) || l.Radius < 60 || l.Radius > 500 ||
                !Rules.ValidScientistLayout(l.GroundNormal.Count, l.GroundHeavy.Count, l.TopNormal.Count, l.TopHeavy.Count))
            { monument = null; layoutBindingStatus = "incomplete or unapproved local template"; return false; }
            string save = CurrentSaveIdentity();
            if (monument != null && boundSave == save) return true;
            monument = null;
            if (Now < nextLayoutBind) return false;
            nextLayoutBind = Now + 5;
            var matches = Monuments()?.Where(m => m != null && m.name == l.MonumentName).Take(2).ToArray();
            if (matches == null || matches.Length != 1)
            { layoutBindingStatus = "expected exactly one current Dome monument"; return false; }
            monument = matches[0];
            center = Pos(l.CenterOffset);
            if (!Finite(center)) { monument = null; layoutBindingStatus = "invalid current monument transform"; return false; }
            var positions = l.GroundNormal.Concat(l.GroundHeavy).Concat(l.TopNormal).Concat(l.TopHeavy)
                .Concat(new[] { l.InsideBox, l.TopBox, l.Helicopter });
            if (positions.Any(p => p == null || !Finite(p.Vector) || !Finite(Pos(p)) || Vector3.Distance(Pos(p), center) > l.Radius - 10f))
            { monument = null; layoutBindingStatus = "invalid local point or boundary"; return false; }
            var flight = Rules.FlightOffset(l.Radius, float.MaxValue, 0f, l.Radius, Pos(l.TopBox).y - center.y);
            if (new Vector3(flight[0], flight[1], flight[2]).magnitude > l.Radius - 10f)
            { monument = null; layoutBindingStatus = "flight outside boundary"; return false; }
            // Rebinding does not grant manual verification.
            boundSave = save; layoutBindingStatus = "bound to unique current native Dome";
            return true;
        }
        // END DOME MAP BINDING
        private static bool Finite(Vector3 p) => !float.IsNaN(p.x) && !float.IsNaN(p.y) && !float.IsNaN(p.z) &&
            !float.IsInfinity(p.x) && !float.IsInfinity(p.y) && !float.IsInfinity(p.z);
        private Vector3 Pos(Point p) => monument.transform.TransformPoint(p.Vector);
        private bool DependenciesReady(bool requireRewards = true)
        {
            return storageHealthy && patchesReady && ZoneManager != null && TruePVE != null && PreventLooting != null && (!requireRewards || (
                OilRigCards != null && OilRigCards.Call("IsReady") is bool c && c && HeliChallenge != null &&
                HeliChallenge.Call("EventIntegrationVersion") is int v && v >= 1 &&
                HeliChallenge.Call("EventLootUsesVanilla", settings.HelicopterLootTier) is bool vanilla && vanilla));
        }
        private bool MakeZone()
        {
            if (!DomeWorldMatches() || monument == null || Current == null || ZoneManager == null) return false;
            var context = CaptureDomeContext();
            object result = ZoneManager.Call("CreateOrUpdateTemporaryZone", this, ZoneId(),
                new[] { "name", "DomeEvent", "radius", settings.Layout.Radius.ToString(CultureInfo.InvariantCulture) }, center);
            return DomeContextMatches(context) && result is bool b && b;
        }
        private string ZoneId() => "DomeEvent:" + Current.Id;
        private void RemoveZone() { if (DomeWorldMatches() && Current != null && ZoneManager != null) ZoneManager.Call("EraseTemporaryZone", this, ZoneId()); }
        private bool Inside(BasePlayer p) => p != null && Current != null && ZoneManager != null &&
            ZoneManager.Call("IsPlayerInZone", ZoneId(), p) is bool b && b;
        private bool Member(BasePlayer p) => p != null && Current != null && Current.Members.Contains(p.userID);
        private bool Fighter(BasePlayer p) => !domeRecovering && p != null && Member(p) && p.IsConnected && !p.IsDead() && !p.IsSleeping() && Inside(p);

        private bool HasPresentFighter()
        {
            var run = Current; if (run == null) return false;
            // Native FindByID uses activePlayerLookup.TryGetValue, not an online-player scan.
            // Freeze only this encounter's confirmed members across external zone queries.
            foreach (ulong id in run.Members.ToArray())
            {
                if (!ReferenceEquals(Current, run)) return false;
                var player = BasePlayer.FindByID(id);
                if (player != null && Fighter(player) && ReferenceEquals(Current, run)) return true;
            }
            return false;
        }
        private bool Within(Vector3 p) => monument != null && Vector3.Distance(center, p) <= settings.Layout.Radius;
        private static bool IsBox(Kind k) => k == Kind.InsideBox || k == Kind.TopBox || k == Kind.HeliBox;
        private Claim Find(BaseEntity e)
        {
            if (!DomeWorldMatches() || e == null) return null;
            if (pending.TryGetValue(e, out var pre)) return pre;
            if (e.net == null || ledger == null || !ledger.Entities.TryGetValue(e.net.ID.Value, out var c)) return null;
            return c.Prefab == e.PrefabName && c.Token == e.OwnerID ? c : null;
        }
        private BaseEntity Entity(ulong id) => DomeWorldMatches() && live.TryGetValue(id, out var e) && e != null && !e.IsDestroyed ? e : null;
        private Claim Prepare(BaseEntity e, Kind kind)
        {
            if (!DomeWorldMatches() || e == null || Current == null) throw new Exception("Invalid entity registration");
            var c = new Claim { EventId = Current.Id, Kind = kind, Prefab = e.PrefabName, Members = Current.Members.ToList(), SpawnContext = CaptureDomeContext() };
            pending.Add(e, c); e.enableSaving = kind != Kind.Marker;
            c.Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63); e.OwnerID = c.Token;
            return c;
        }
        private void Attach(BaseEntity e, Claim c)
        {
            if (c.SpawnContext != null) RequireDomeContext(c.SpawnContext);
            if (!DomeWorldMatches() || e.net == null || e.IsDestroyed) throw new Exception("Entity has no live network identity");
            if (c.Token == 0) c.Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63);
            e.OwnerID = c.Token; c.Id = e.net.ID.Value; TrackDomeClaim(c); live[c.Id] = e; pending.Remove(e); IndexContainers(e);
            if (c.SpawnContext != null) RequireDomeContext(c.SpawnContext);
            if (!Save()) throw new Exception("Cannot persist entity registration");
        }
        private BaseEntity Spawn(string prefab, Vector3 pos, Kind kind, bool cardCrate = false)
        {
            var context = CaptureDomeContext(); RequireDomeContext(context);
            BaseEntity e = null; Claim c = null;
            try
            {
                e = GameManager.server.CreateEntity(prefab, pos, Quaternion.identity);
                RequireDomeContext(context);
                if (e == null) throw new Exception("Prefab unavailable: " + prefab);
                c = Prepare(e, kind);
                if (cardCrate)
                {
                    if (!(e is LootContainer box)) throw new Exception("Card crate has wrong type");
                    object registered = OilRigCards.Call("RegisterEventCrate", box, context.Run.Id, "dome", null);
                    RequireDomeContext(context);
                    if (!CardOk(registered)) throw new Exception("Card registration rejected");
                }
                if (e is LootContainer lc) { lc.minSecondsBetweenRefresh = 0; lc.maxSecondsBetweenRefresh = 0; }
                if (e is HackableLockedCrate h) { h.shouldDecay = false; h.shouldParent = false; }
                if (e is PatrolHelicopter heli)
                {
                    heli.maxCratesToSpawn = 4;
                    PrepareLocalFlight(heli.GetComponent<PatrolHelicopterAI>(), FlightDestination(center));
                }
                RequireDomeContext(context); e.Spawn();
                RequireDomeContext(context); // Event closed during entity spawn: never register into a replacement scene.
                if (e is PatrolHelicopter && Vector3.Distance(e.transform.position, pos) > 5f)
                    throw new Exception("Helicopter moved during spawn: expected=" + pos + ", actual=" + e.transform.position);
                if (Find(e) != null && Find(e).Id == 0) Attach(e, c);
                RequireDomeContext(context);
                if (Find(e) == null || Find(e).Id == 0 || e.IsDestroyed) throw new Exception("Spawn registration incomplete or identity overwritten");
                if (e is LootContainer loot) loot.CancelInvoke(loot.SpawnLoot);
                if (e is HackableLockedCrate crate) SetCrate(crate, false, false);
                RequireDomeContext(context); c.SpawnContext = null; return e;
            }
            catch
            {
                // A returned exact native object may be cleaned only in its original world.
                // If callbacks changed worlds, leave the evidence; never kill reused IDs.
                if (DomeWorldMatches() && domeIdentity == context.World && ledger.Epoch == context.Epoch && e != null &&
                    e.PrefabName == prefab && (c == null ? e.OwnerID == 0 : e.OwnerID == c.Token))
                {
                    if (cardCrate && c != null && e is LootContainer box) OilRigCards?.Call("CancelEventCrate", box, c.EventId);
                    if (DomeWorldMatches() && domeIdentity == context.World && ledger.Epoch == context.Epoch &&
                        (c == null ? e.OwnerID == 0 : e.OwnerID == c.Token))
                    {
                        if (pending.TryGetValue(e, out var pendingClaim) && ReferenceEquals(c, pendingClaim)) pending.Remove(e);
                        if (c != null) { c.Killed = true; MarkClaim(c); }
                        if (!e.IsDestroyed) e.Kill();
                    }
                }
                throw;
            }
        }
        private static bool CardOk(object value) => value is Dictionary<string, object> d && d.TryGetValue("ok", out var ok) && ok is bool b && b;
        private void SetCrate(HackableLockedCrate c, bool unlocked, bool hacking)
        {
            var context = CaptureDomeContext();
            c.CancelInvoke(c.HackProgress); c.shouldDecay = false; c.RefreshDecay();
            using (var flags = c.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            { flags.Set(BaseEntity.Flags.Reserved1, hacking); flags.Set(BaseEntity.Flags.Reserved3, unlocked); flags.Set(BaseEntity.Flags.Locked, false); }
            RequireDomeContext(context, true);
            c.isLootable = unlocked; c.SendNetworkUpdate(); RequireDomeContext(context, true);
            // Remove only this crate's native marker; independent event markers remain.
            var field = typeof(HackableLockedCrate).GetField("mapMarkerInstance", BindingFlags.NonPublic | BindingFlags.Instance);
            var native = field?.GetValue(c) as BaseEntity;
            if (native != null && !native.IsDestroyed) native.Kill();
            RequireDomeContext(context, true);
            field?.SetValue(c, null);
        }
        private void Tick()
        {
            if (unloading || !DomeWorldMatches()) return;
            var context = CaptureDomeContext();
            try
            {
                PruneSourceHistory();
                if (ResumeTerminalDomeCleanup()) return;
                if (Current != null && !Rules.Terminal(Current.Phase))
                {
                    if (!storageHealthy || !DependenciesReady(Rules.NeedsRewardDependencies(Current.Phase))) { Finish(Current.Phase == Phase.Looting, "保护或奖励依赖不可用，活动结束"); return; }
                    if (Current.Phase == Phase.Looting && !Current.LootWarningSent && Current.LootUntil - Now <= 120 && Current.LootUntil > Now)
                    { Current.LootWarningSent = true; Save(); Say("活动箱将在2分钟内清理，请及时领取；未取物品将损失，残骸保留。"); }
                    RequireDomeContext(context);
                    double previous = Current.AbsentUntil;
                    bool expired = Rules.Expired(Current, Now, HasPresentFighter());
                    RequireDomeContext(context);
                    if (expired)
                    { Finish(Current.Phase == Phase.Looting, "活动时间结束，未领取活动箱物品将清理"); return; }
                    if (previous != Current.AbsentUntil) Save();
                    CheckEnemies();
                    if (Current.Phase == Phase.Looting && Rules.CanEndEmpty(Current, Empty(Current.InsideBox), Empty(Current.TopBox), Current.HeliBoxes.Count(Empty)))
                    { Finish(true, "所有活动箱已取空，活动结束"); return; }
                    RefreshMarkers(); RefreshUi();
                }
                else if (settings.Enabled && DependenciesReady() && ResolveLayout() &&
                    Rules.MayOpenNext(BasePlayer.activePlayerList.Count > 0, Now, ledger.NextOpen, Current)) Open();
            }
            catch (Exception ex) { PrintError("Event fault: " + ex); if (DomeContextMatches(context)) Finish(false, "活动故障，未完成战斗取消"); }
        }
        private void Open()
        {
            if (!DomeWorldMatches() || unloading || cleaning || ResumeTerminalDomeCleanup()) return;
            string world = domeIdentity, epoch = ledger.Epoch; var previous = Current;
            // Defer if ordinary visitors are already using the monument. Never evict them.
            if (BasePlayer.activePlayerList.Any(p => Within(p.transform.position))) return;
            Current?.Members.ForEach(id => HideUi(BasePlayer.FindByID(id)));
            if (!DomeWorldMatches() || domeIdentity != world || ledger.Epoch != epoch || !ReferenceEquals(Current, previous) || ResumeTerminalDomeCleanup()) return;
            // RestoreClaims and exact native destruction maintain existing ownership;
            // normal terminal cleanup already retires dead box receipts. Opening a new
            // session must not enumerate or checkpoint the retained loot history.
            ledger.Current = new Session { Id = Guid.NewGuid().ToString("N"), Phase = Phase.Waiting, OpenUntil = Now + Rules.IdleSeconds };
            var context = CaptureDomeContext();
            if (!Save() || !MakeZone()) { if (DomeContextMatches(context)) Finish(false, "活动区域创建失败"); return; }
            try
            {
                var crate = Spawn(settings.CratePrefab, Pos(settings.Layout.InsideBox), Kind.InsideBox, true) as HackableLockedCrate;
                RequireDomeContext(context);
                if (crate == null) throw new Exception("Inside prefab is not HackableLockedCrate");
                Current.InsideBox = crate.net.ID.Value; Save(); RefreshMarkers();
                PrintToChat("大铁球活动已开放：开始破解球内密码箱免费认领，单人或小队均可。50分钟无人认领则关闭。");
            }
            catch (Exception ex) { PrintError(ex.ToString()); if (DomeContextMatches(context)) Finish(false, "活动创建失败"); }
        }
        private object CanHackCrate(BasePlayer player, HackableLockedCrate crate)
        {
            var c = Find(crate);
            if (c == null || (c.Kind != Kind.InsideBox && c.Kind != Kind.TopBox)) return null;
            var context = Current == null ? null : CaptureDomeContext();
            try { return BeginHack(player, crate); }
            catch (Exception ex) { PrintError("Hack interception failed: " + ex); QueueDome(context, () => Finish(false, "活动启动失败")); return false; }
        }
        private object BeginHack(BasePlayer player, HackableLockedCrate crate)
        {
            var c = Find(crate);
            if (c == null || (c.Kind != Kind.InsideBox && c.Kind != Kind.TopBox)) return null;
            if (Current == null) return false;
            var context = CaptureDomeContext();
            if (!settings.Enabled || !DependenciesReady() || c.EventId != context.Run.Id || c.Kind != Kind.InsideBox ||
                player == null || player.IsDead() || !player.IsConnected || !Inside(player)) return false;
            RequireDomeContext(context);
            if (!Rules.Claim(context.Run, Now, Team(player.userID))) return false;
            foreach (var claim in DomeClaims(Current.Id)) { claim.Members = Current.Members.ToList(); MarkClaim(claim); }
            SetCrate(crate, false, true); RequireDomeContext(context);
            if (!Save()) { Finish(false, "归属保存失败"); return false; }
            try
            {
                var heli = Spawn(HeliPrefab, Pos(settings.Layout.Helicopter), Kind.Heli) as PatrolHelicopter;
                RequireDomeContext(context);
                if (heli == null || heli.GetComponent<PatrolHelicopterAI>() == null) throw new Exception("Helicopter failed initialization");
                Current.Heli = heli.net.ID.Value; heli.InitializeHealth(10000f, 10000f);
                var ai = heli.GetComponent<PatrolHelicopterAI>(); ai.ExitCurrentState(); RequireDomeContext(context); StartLocalPatrol(ai); RequireDomeContext(context);
                PrintWarning("Local helicopter started: position=" + heli.transform.position + ", anchor=" + ai.interestZoneOrigin + ", target=" + ai.destination);
                Save(); Say("已认领大铁球活动：先击落武直，再清理科学家。离场倒计时按本场存活成员判定。");
            }
            catch (Exception ex) { PrintError(ex.ToString()); if (DomeContextMatches(context)) Finish(false, "武直生成失败，活动取消"); }
            return false; // Suppress RPC_Hack before HackingStarted broadcast / original CH47 side effects.
        }
        private IEnumerable<ulong> Team(ulong id)
        {
            yield return id;
            var team = RelationshipManager.ServerInstance.FindPlayersTeam(id);
            if (team != null) foreach (var member in team.members) if (member != id) yield return member;
        }
        private bool Empty(ulong id)
        {
            if (!ledger.Entities.TryGetValue(id, out var c)) return false;
            if (c.Empty) return true;
            var box = Entity(id) as LootContainer;
            if (box == null || box.inventory == null || !c.Ready) return false;
            if (box.inventory.itemList.Count != 0) return false;
            c.Empty = true; MarkClaim(c); Save(); return true;
        }
        private void CheckEnemies()
        {
            var context = CaptureDomeContext(); RequireDomeContext(context);
            if (Current.Phase == Phase.Waiting && Entity(Current.InsideBox) == null) throw new Exception("Opening crate disappeared");
            if (Current.Phase == Phase.Helicopter)
            {
                var h = Entity(Current.Heli) as PatrolHelicopter;
                if (h == null) throw new Exception("Helicopter missing without completed death");
                var ai = h.GetComponent<PatrolHelicopterAI>();
                if (ai == null) throw new Exception("Helicopter brain missing");
                ai._targetList.RemoveAll(t => t.ply == null || !Fighter(t.ply));
                if (ai.strafe_target != null && !Fighter(ai.strafe_target)) { ai.ExitCurrentState(); RequireDomeContext(context); ai.State_Move_Enter(Pos(settings.Layout.Helicopter)); RequireDomeContext(context); }
                if (!Within(h.transform.position))
                {
                    if (!boundarySince.ContainsKey(Current.Heli))
                    {
                        PrintWarning("Helicopter boundary recovery: position=" + h.transform.position + ", target=" + ai.destination + ", state=" + ai._currentState);
                        ai.ExitCurrentState(); RequireDomeContext(context); ai.State_Move_Enter(FlightDestination(Pos(settings.Layout.Helicopter))); RequireDomeContext(context);
                    }
                    if (BoundaryTimedOut(Current.Heli)) throw new Exception("Helicopter could not return within 30 seconds; position=" + h.transform.position + ", target=" + ai.destination + ", state=" + ai._currentState);
                }
                else boundarySince.Remove(Current.Heli);
            }
            if (Current.Phase == Phase.Scientists && !generatingNpcs)
                foreach (var id in Current.Npcs.Where(id => !Current.DefeatedNpcs.Contains(id)))
                {
                    var npc = Entity(id) as ScientistNPC;
                    if (npc == null) throw new Exception("Required scientist missing");
                    if (!Within(npc.transform.position))
                    {
                        npc.Brain?.Navigator?.SetDestination(center, BaseNavigator.NavigationSpeed.Normal);
                        RequireDomeContext(context);
                        if (BoundaryTimedOut(id)) throw new Exception("Scientist could not return to boundary within 30 seconds");
                    }
                    else boundarySince.Remove(id);
                }
        }
        private bool BoundaryTimedOut(ulong id)
        {
            if (!boundarySince.TryGetValue(id, out var since)) { boundarySince[id] = Now; return false; }
            return Rules.BoundaryExpired(Now, since);
        }
        private void SpawnScientists()
        {
            if (!DomeWorldMatches() || Current?.Phase != Phase.Scientists || scientistDeployment != null || Current.Npcs.Count != 0) return;
            try
            {
                var l = settings.Layout;
                if (l.GroundNormal == null || l.GroundHeavy == null || l.TopNormal == null || l.TopHeavy == null ||
                    !Rules.ValidScientistLayout(l.GroundNormal.Count, l.GroundHeavy.Count, l.TopNormal.Count, l.TopHeavy.Count)) throw new Exception("Invalid scientist layout");
                var work = new ScientistDeployment { EventId = Current.Id, Context = CaptureDomeContext() };
                foreach (var group in new[] { Tuple.Create(l.GroundNormal, settings.NormalScientistPrefab), Tuple.Create(l.GroundHeavy, settings.HeavyScientistPrefab),
                    Tuple.Create(l.TopNormal, settings.NormalScientistPrefab), Tuple.Create(l.TopHeavy, settings.HeavyScientistPrefab) })
                    foreach (var point in group.Item1)
                        work.Plans.Add(new ScientistPlan { Prefab = group.Item2, Position = Pos(point) });
                scientistDeployment = work; generatingNpcs = true; ScheduleScientists(work);
            }
            catch { StopScientistDeployment(); throw; }
        }
        // BEGIN DOME SCIENTIST WORK
        private sealed class ScientistPlan { public string Prefab; public Vector3 Position; }
        private sealed class ScientistDeployment
        { public string EventId; public DomeContext Context; public readonly List<ScientistPlan> Plans = new List<ScientistPlan>(); public int Index; public ulong PendingId; public ScientistNPC Pending; }
        private ScientistDeployment scientistDeployment;
        private int scientistFrame = -1;
        private double maxScientistSliceMs;
        private void StopScientistDeployment() { scientistDeployment = null; generatingNpcs = false; }
        private void ScheduleScientists(ScientistDeployment work) => timer.Once(0.01f, () => ContinueScientists(work));
        private void ContinueScientists(ScientistDeployment work)
        {
            if (!ReferenceEquals(scientistDeployment, work)) return;
            if (!DomeContextMatches(work.Context) || Current.Phase != Phase.Scientists) { StopScientistDeployment(); return; }
            if (!DependenciesReady()) { StopScientistDeployment(); Finish(false, "科学家布点或寻路失败，活动取消"); return; }
            if (scientistFrame == Time.frameCount || !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleScientists(work); return; }
            scientistFrame = Time.frameCount;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (work.PendingId == 0)
                {
                    var plan = work.Plans[work.Index];
                    var npc = Spawn(plan.Prefab, plan.Position, Kind.Npc) as ScientistNPC;
                    RequireDomeContext(work.Context);
                    if (npc == null) throw new Exception("Scientist prefab has wrong type");
                    Current.Npcs.Add(npc.net.ID.Value);
                    if (!Save()) throw new Exception("Cannot persist scientist roster");
                    work.Pending = npc; work.PendingId = npc.net.ID.Value;
                }
                else
                {
                    var npc = work.Pending;
                    if (!ledger.Entities.TryGetValue(work.PendingId, out var claim) || claim.Kind != Kind.Npc || claim.EventId != work.EventId) throw new Exception("Scientist identity changed before initialization");
                    // A legitimate member may kill a newly spawned guard before the next frame.
                    if (claim.Killed)
                    { if (!Current.DefeatedNpcs.Contains(work.PendingId)) throw new Exception("Scientist disappeared without an authorized defeat"); }
                    else
                    {
                        if (npc == null || npc.IsDestroyed || !ReferenceEquals(Find(npc), claim) || npc.Brain?.Navigator == null || npc.Brain.Navigator.Agent == null) throw new Exception("Scientist navigator did not initialize");
                        bool navigable = npc.Brain.Navigator.SetDestination(npc.transform.position, BaseNavigator.NavigationSpeed.Normal);
                        RequireDomeContext(work.Context);
                        if (!navigable) throw new Exception("Scientist point has no usable navigation");
                    }
                    work.Pending = null; work.PendingId = 0; work.Index++;
                    if (work.Index == work.Plans.Count)
                    {
                        if (Current.Npcs.Count != Rules.ScientistCount) throw new Exception("Incomplete scientist group");
                        StopScientistDeployment(); Say("武直已击落，科学家增援：顶部2名普通＋2名重装。武直战利品现在可领取。"); return;
                    }
                }
                ScheduleScientists(work);
            }
            catch (Exception ex)
            {
                PrintError(ex.Message);
                if (ReferenceEquals(scientistDeployment, work))
                { StopScientistDeployment(); if (DomeContextMatches(work.Context)) Finish(false, "科学家布点或寻路失败，活动取消"); }
            }
            finally { maxScientistSliceMs = Math.Max(maxScientistSliceMs, clock.Elapsed.TotalMilliseconds); }
        }
        // END DOME SCIENTIST WORK
        private object OnPatrolHelicopterKill(PatrolHelicopter heli, HitInfo hit)
        {
            var c = Find(heli); if (c?.Kind != Kind.Heli) return null;
            if (domeRecovering) return true;
            var attacker = hit?.InitiatorPlayer ?? heliDamagePlayer;
            if (Current?.Phase != Phase.Helicopter || c.EventId != Current.Id || !Fighter(attacker)) return true;
            if (spawningRewards) return true;
            var context = CaptureDomeContext();
            try
            {
                c.Killed = true; MarkClaim(c);
                spawningRewards = true;
                heli.Die(hit);
                RequireDomeContext(context);
                if (!Rules.HeliComplete(Current, Current.HeliBoxes.Count)) throw new Exception("Helicopter did not produce exactly four registered boxes");
                if (!Save()) throw new Exception("Cannot commit helicopter death");
                QueueDome(() => { try { SpawnScientists(); } catch (Exception ex) { PrintError(ex.ToString()); if (DomeContextMatches(context)) Finish(false, "增援生成失败"); } });
            }
            catch (Exception ex) { PrintError(ex.ToString()); if (DomeContextMatches(context)) Finish(false, "武直结算失败"); }
            finally { spawningRewards = false; }
            return true;
        }
        private void OnEntityDeath(ScientistNPC npc, HitInfo hit)
        {
            var c = Find(npc); if (c?.Kind != Kind.Npc || domeRecovering) return;
            if (Current?.Phase != Phase.Scientists || c.EventId != Current.Id || cleaning || c.Killed) return;
            if (!Fighter(hit?.InitiatorPlayer)) { Finish(false, "科学家异常死亡，活动取消"); return; }
            c.Killed = true; MarkClaim(c);
            Current.DefeatedNpcs.Add(c.Id); Save();
            if (Rules.BeginSettlement(Current)) { Save(); QueueDome(Settle); }
        }
        private object OnCorpsePopulate(NPCPlayer npc, NPCPlayerCorpse corpse)
        {
            var c = Find(npc); if (c?.Kind != Kind.Npc || corpse == null) return null;
            var copy = new Claim { EventId = c.EventId, Kind = Kind.Corpse, Prefab = corpse.PrefabName, Members = c.Members.ToList(), Ready = true };
            corpse.OwnerID = c.Members.FirstOrDefault(); pending[corpse] = copy;
            if (corpse.net != null) Attach(corpse, copy);
            return null; // Preserve normal ScientistNPC corpse loot.
        }
        private void Settle()
        {
            if (!DomeWorldMatches() || Current?.Phase != Phase.Settling || unloading) return;
            var context = CaptureDomeContext();
            try
            {
                if (!DependenciesReady()) throw new Exception("Dependency disappeared before settlement");
                RequireDomeContext(context);
                var inside = Entity(Current.InsideBox) as HackableLockedCrate;
                if (inside == null) throw new Exception("Inside reward crate missing");
                var top = Spawn(settings.CratePrefab, Pos(settings.Layout.TopBox), Kind.TopBox, true) as HackableLockedCrate;
                RequireDomeContext(context);
                if (top == null) throw new Exception("Top reward prefab invalid");
                Current.TopBox = top.net.ID.Value; Save();
                var eventId = Current.Id;
                // Let vanilla and installed loot plugin synchronous/next-tick population finish first.
                timer.Once(0.5f, () =>
                {
                    if (!DomeContextMatches(context) || Current.Phase != Phase.Settling) return;
                    try
                    {
                        if (!DependenciesReady() || inside.IsDestroyed || top.IsDestroyed) throw new Exception("Settlement dependency/entity unavailable");
                        RequireDomeContext(context);
                        object insideFinalized = OilRigCards.Call("FinalizeEventCrate", inside);
                        RequireDomeContext(context);
                        if (!CardOk(insideFinalized)) throw new Exception("Inside card finalization rejected");
                        object topFinalized = OilRigCards.Call("FinalizeEventCrate", top);
                        RequireDomeContext(context);
                        if (!CardOk(topFinalized)) throw new Exception("Top card finalization rejected");
                        Current.CardsFinalized = true;
                        if (!Rules.CommitSettlement(Current, Now) || !Save()) throw new Exception("Settlement commit failed");
                        var insideClaim = Find(inside); var topClaim = Find(top);
                        insideClaim.Ready = true; topClaim.Ready = true; MarkClaim(insideClaim); MarkClaim(topClaim);
                        if (!Save()) throw new Exception("Cannot commit reward access");
                        SetCrate(inside, true, false); RequireDomeContext(context); SetCrate(top, true, false); RequireDomeContext(context);
                        Say("大铁球通关！球内和球顶密码箱已开放。20分钟后清理活动箱，未取物品损失。");
                    }
                    catch (Exception ex) { PrintError(ex.ToString()); if (DomeContextMatches(context)) Finish(false, "活动奖励结算失败，不补发重复奖励"); }
                });
            }
            catch (Exception ex) { PrintError(ex.ToString()); if (DomeContextMatches(context)) Finish(false, "活动结算失败"); }
        }
        private static string PlayerEndMessage(string message)
        {
            switch (message)
            {
                case "活动时间结束，未领取活动箱物品将清理": return "大铁球活动时间结束，未取箱内物资将清理。";
                case "所有活动箱已取空，活动结束": return "大铁球活动箱已取空，活动结束。";
                default: return "大铁球活动因故结束，未取活动箱将清理；有奖励疑问请联系管理员。";
            }
        }
        // BEGIN DOME CLEANUP WORK
        private const int MaximumCleanupClaims = 2048, MaximumCleanupTree = 128;
        private sealed class CleanupNode
        {
            public BaseEntity Entity, Parent;
            public Claim Claim;
            public ulong Token, Id;
            public string Prefab, EventId;
            public int ChildCount, ChildIndex;
            public readonly List<BaseEntity> Children = new List<BaseEntity>();
        }
        private sealed class DomeCleanup
        {
            public DomeContext Context;
            public bool Scheduled, Failed, Executing, ZoneRemoved;
            public int MemberIndex, TreeIndex, Restarts, RegisteredDescents;
            public Claim Claim;
            public BaseEntity Entity;
            public ulong Token;
            public string Prefab;
            public readonly List<CleanupNode> Tree = new List<CleanupNode>();
            public readonly HashSet<BaseEntity> Seen = new HashSet<BaseEntity>();
        }
        private DomeCleanup domeCleanup;
        private long cleanupSteps;
        private double maximumCleanupMs;
        private string cleanupStatus = "idle";
        private void Finish(bool completed, string message)
        {
            if (!DomeWorldMatches() || Current == null || cleaning || Rules.Terminal(Current.Phase)) return;
            var context = CaptureDomeContext(); StopScientistDeployment();
            var s = context.Run;
            s.Phase = completed && s.Phase == Phase.Looting ? Phase.Ended : Phase.Cancelled;
            s.CleanupPending = true;
            ledger.NextOpen = Rules.NextOpening(Now, UnityEngine.Random.value);
            // Close loot/combat durably before yielding, and keep that intent through cold load.
            if (!Save() || !DomeContextMatches(context, true)) return;
            Puts("Dome ended: " + message); Say(PlayerEndMessage(message));
            ResumeDomeCleanup();
            if (unloading) DrainDomeCleanup();
        }
        private bool ResumeTerminalDomeCleanup()
        {
            if (Current == null || !Rules.Terminal(Current.Phase) || !Current.CleanupPending && DomeCleanupCount(Current.Id) == 0) return false;
            ResumeDomeCleanup(); return true;
        }
        private void ResumeDomeCleanup()
        {
            if (!storageHealthy || !DomeWorldMatches() || Current == null || !Rules.Terminal(Current.Phase) || domeCleanup != null) return;
            if (!Current.CleanupPending)
            {
                if (DomeCleanupCount(Current.Id) == 0) return;
                // A prior version could commit the terminal phase before its native loop stopped.
                // Only the strong-bound, exactly restored current-event objects authorize resume.
                Current.CleanupPending = true; if (!Save()) return;
            }
            var plan = new DomeCleanup { Context = CaptureDomeContext() };
            domeCleanup = plan; cleaning = true; cleanupStatus = "removing current event";
            ScheduleDomeCleanup(plan);
        }
        private void ScheduleDomeCleanup(DomeCleanup plan)
        {
            if (unloading || plan.Scheduled || plan.Failed || !ReferenceEquals(domeCleanup, plan)) return;
            plan.Scheduled = true;
            timer.Once(.01f, () => { plan.Scheduled = false; ContinueDomeCleanup(plan); });
        }
        private void RequireDomeCleanup(DomeCleanup plan)
        {
            if (!ReferenceEquals(domeCleanup, plan) || !DomeContextMatches(plan.Context, true) || !plan.Context.Run.CleanupPending || !Rules.Terminal(plan.Context.Run.Phase))
                throw new InvalidOperationException("Dome cleanup context changed");
            if (!storageHealthy) throw new System.IO.IOException("Dome cleanup storage unavailable");
        }
        private void PauseDomeCleanup(DomeCleanup plan, Exception error)
        {
            if (!ReferenceEquals(domeCleanup, plan)) return;
            plan.Failed = true; cleanupStatus = error.Message;
            PrintError("Dome cleanup paused; pending intent and ownership retained: " + error.Message);
        }
        private BaseEntity ValidateDomeCleanupItem(DomeCleanup plan)
        {
            RequireDomeCleanup(plan);
            var c = plan.Claim;
            if (!ledger.Entities.TryGetValue(c.Id, out var current))
            {
                if (!ReferenceEquals(plan.Entity, null) && plan.Entity.IsDestroyed) return null;
                throw new InvalidOperationException("Dome cleanup claim missing");
            }
            if (!ReferenceEquals(current, c) || c.EventId != plan.Context.Run.Id || c.Token != plan.Token || c.Prefab != plan.Prefab)
                throw new InvalidOperationException("Dome cleanup claim replaced");
            var entity = Entity(c.Id);
            if (!ReferenceEquals(entity, plan.Entity) && !(entity == null && (plan.Entity == null || plan.Entity.IsDestroyed)))
                throw new InvalidOperationException("Dome cleanup entity replaced");
            if (entity != null && (entity.net == null || entity.net.ID.Value != c.Id || entity.OwnerID != plan.Token || entity.PrefabName != plan.Prefab || entity is BasePlayer player && !player.IsNpc))
                throw new InvalidOperationException("Dome cleanup native identity changed");
            return entity;
        }
        private CleanupNode CaptureDomeCleanupNode(BaseEntity entity)
        {
            var claim = Find(entity);
            return new CleanupNode { Entity = entity, Parent = entity.GetParentEntity(), Claim = claim, Token = entity.OwnerID, Prefab = entity.PrefabName, Id = entity.net == null ? 0 : entity.net.ID.Value, EventId = claim?.EventId,
                ChildCount = entity.children == null ? 0 : entity.children.Count };
        }
        private void RestartDomeCleanupTree(DomeCleanup plan)
        {
            if (++plan.Restarts > 16) throw new InvalidOperationException("Dome cleanup hierarchy keeps changing");
            plan.Tree.Clear(); plan.Seen.Clear(); plan.TreeIndex = 0;
        }
        private bool PrepareDomeCleanupTree(DomeCleanup plan)
        {
            // Discover one direct child per shared slot. Never materialize an unbounded native subtree.
            if (plan.Tree.Count == 0)
            { plan.Tree.Add(CaptureDomeCleanupNode(plan.Entity)); plan.Seen.Add(plan.Entity); return false; }
            if (plan.TreeIndex >= plan.Tree.Count) return true;
            var node = plan.Tree[plan.TreeIndex]; var entity = node.Entity;
            if (entity == null || entity.IsDestroyed || !ReferenceEquals(entity.GetParentEntity(), node.Parent) ||
                (entity.children == null ? 0 : entity.children.Count) != node.ChildCount)
            { RestartDomeCleanupTree(plan); return false; }
            if (node.ChildCount > MaximumCleanupTree) throw new InvalidOperationException("Dome cleanup child limit exceeded");
            if (node.ChildIndex == node.ChildCount) { plan.TreeIndex++; return false; }
            var child = entity.children[node.ChildIndex++]; node.Children.Add(child);
            if (child == null || child.IsDestroyed || !ReferenceEquals(child.GetParentEntity(), entity))
            { RestartDomeCleanupTree(plan); return false; }
            if (child is BasePlayer player && !player.IsNpc) throw new InvalidOperationException("Dome cleanup contains a player; preserved for review");
            var claim = Find(child);
            if (claim?.Kind == Kind.Corpse || claim?.Kind == Kind.Debris)
            {
                // Native parent Kill recursively destroys children. Retain the exact old loot object.
                if (!ledger.Entities.TryGetValue(claim.Id, out var current) || !ReferenceEquals(current, claim)) throw new InvalidOperationException("Retained Dome child replaced");
                child.SetParent(null, true);
                RequireDomeCleanup(plan); ValidateDomeCleanupItem(plan);
                if (child.IsDestroyed || !ReferenceEquals(Find(child), claim) || child.GetParentEntity() != null) throw new InvalidOperationException("Retained Dome child did not detach");
                RestartDomeCleanupTree(plan); return false;
            }
            if (claim != null && claim.EventId != plan.Context.Run.Id) throw new InvalidOperationException("Dome cleanup contains another event's child");
            if (claim != null)
            {
                // A registered child is its own potentially heavy native unit. Move it ahead
                // of the parent instead of allowing one recursive Kill to remove many guards.
                if (claim.Killed) { claim.Killed = false; MarkClaim(claim); }
                if (!cleanupNodes.TryGetValue(claim.Id, out var queued) || !ReferenceEquals(queued.Value, claim)) throw new InvalidOperationException("Dome child cleanup index missing");
                if (++plan.RegisteredDescents > MaximumCleanupTree) throw new InvalidOperationException("Dome registered child hierarchy limit or cycle");
                var list = queued.List; list.Remove(queued); list.AddFirst(queued);
                plan.Claim = null; plan.Entity = null; plan.Tree.Clear(); plan.Seen.Clear(); plan.TreeIndex = 0; plan.Restarts = 0;
                return false;
            }
            // Parentage alone is not ownership: native parenting triggers can pick up a
            // player's dropped item/bag/corpse or another plugin's entity. Keep them intact.
            if (child is BaseCombatEntity || child is LootableCorpse || child is DroppedItemContainer || child is DroppedItem || child is HelicopterDebris ||
                child.OwnerID != 0 && child.OwnerID != plan.Token)
                throw new InvalidOperationException("Unregistered Dome child has gameplay ownership; preserved for review");
            if (plan.Tree.Count == MaximumCleanupTree || !plan.Seen.Add(child)) throw new InvalidOperationException("Dome cleanup tree limit or cycle");
            plan.Tree.Add(CaptureDomeCleanupNode(child)); return false;
        }
        private bool ValidateDomeCleanupTree(DomeCleanup plan)
        {
            // Final synchronous check is bounded to at most 128 objects/127 edges. A same-count
            // replacement across frames must not hide an unseen player or retained corpse.
            foreach (var node in plan.Tree)
            {
                var entity = node.Entity;
                if (entity == null || entity.IsDestroyed || !ReferenceEquals(entity.GetParentEntity(), node.Parent) ||
                    (entity.children == null ? 0 : entity.children.Count) != node.ChildCount) return false;
                if (entity.OwnerID != node.Token || entity.PrefabName != node.Prefab || (entity.net == null ? 0 : entity.net.ID.Value) != node.Id)
                    throw new InvalidOperationException("Dome cleanup child native identity changed");
                if (!ReferenceEquals(Find(entity), node.Claim)) return false;
                if (node.Claim != null && node.Claim.EventId != node.EventId) throw new InvalidOperationException("Dome cleanup child event replaced");
                if (entity is BasePlayer player && !player.IsNpc) throw new InvalidOperationException("Dome cleanup player entered subtree");
                for (int i = 0; i < node.ChildCount; i++) if (!ReferenceEquals(entity.children[i], node.Children[i])) return false;
            }
            return true;
        }
        private void CompleteDomeCleanupItem(DomeCleanup plan)
        {
            RequireDomeCleanup(plan); var c = plan.Claim;
            if (ledger.Entities.TryGetValue(c.Id, out var current))
            {
                if (!ReferenceEquals(current, c)) throw new InvalidOperationException("Dome cleanup receipt replaced");
                // The terminal intent is already durable and the exact native object is
                // destroyed/absent. No active settlement can need this box receipt now.
                c.Killed = true; MarkClaim(c); RemoveClaim(c.Id, c);
            }
            if (live.TryGetValue(c.Id, out var entity) && ReferenceEquals(entity, plan.Entity)) live.Remove(c.Id);
            if (dirtyClaims.Count > 0 && !Save()) throw new System.IO.IOException("Dome cleanup item was not durable");
            plan.Claim = null; plan.Entity = null; plan.Tree.Clear(); plan.Seen.Clear(); plan.TreeIndex = 0; plan.Restarts = 0; plan.RegisteredDescents = 0;
        }
        private void ContinueDomeCleanup(DomeCleanup plan, bool maintenance = false)
        {
            if (!ReferenceEquals(domeCleanup, plan) || plan.Failed || plan.Executing || unloading && !maintenance) return;
            if (!DomeContextMatches(plan.Context, true)) return;
            if (!maintenance && !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleDomeCleanup(plan); return; }
            var watch = System.Diagnostics.Stopwatch.StartNew(); plan.Executing = true;
            try
            {
                RequireDomeCleanup(plan);
                if (DomeCleanupCount(plan.Context.Run.Id) > MaximumCleanupClaims) throw new InvalidOperationException("Dome cleanup active claim limit exceeded");
                if (plan.Claim == null && cleanupClaims.TryGetValue(plan.Context.Run.Id, out var claims) && claims.First != null)
                {
                    plan.Claim = claims.First.Value; plan.Entity = Entity(plan.Claim.Id); plan.Token = plan.Claim.Token; plan.Prefab = plan.Claim.Prefab;
                    var entity = ValidateDomeCleanupItem(plan);
                    if (entity == null) { CompleteDomeCleanupItem(plan); return; }
                    if (entity is PatrolHelicopter heli) heli.maxCratesToSpawn = 0;
                    if (entity is LootContainer box && (plan.Claim.Kind == Kind.InsideBox || plan.Claim.Kind == Kind.TopBox))
                    { OilRigCards?.Call("ReleaseEventCrate", box, plan.Context.Run.Id); ValidateDomeCleanupItem(plan); }
                    return;
                }
                if (plan.Claim != null)
                {
                    var entity = ValidateDomeCleanupItem(plan);
                    if (entity == null) { CompleteDomeCleanupItem(plan); return; }
                    if (!PrepareDomeCleanupTree(plan)) return;
                    if (!ValidateDomeCleanupTree(plan)) { RestartDomeCleanupTree(plan); return; }
                    ValidateDomeCleanupItem(plan);
                    entity.Kill();
                    RequireDomeCleanup(plan);
                    if (!entity.IsDestroyed) throw new InvalidOperationException("Dome native cleanup Kill did not finish");
                    CompleteDomeCleanupItem(plan); return;
                }
                if (!plan.ZoneRemoved)
                { RemoveZone(); RequireDomeCleanup(plan); plan.ZoneRemoved = true; return; }
                if (plan.MemberIndex < plan.Context.Run.Members.Count)
                { HideUi(BasePlayer.FindByID(plan.Context.Run.Members[plan.MemberIndex++])); RequireDomeCleanup(plan); return; }
                plan.Context.Run.CleanupPending = false;
                if (!Save()) { plan.Context.Run.CleanupPending = true; throw new System.IO.IOException("Dome cleanup completion was not durable"); }
                domeCleanup = null; cleaning = false; cleanupStatus = "complete";
            }
            catch (Exception ex) { PauseDomeCleanup(plan, ex); }
            finally
            {
                plan.Executing = false; cleanupSteps++;
                maximumCleanupMs = Math.Max(maximumCleanupMs, watch.Elapsed.TotalMilliseconds);
                if (!maintenance && ReferenceEquals(domeCleanup, plan) && DomeContextMatches(plan.Context, true)) ScheduleDomeCleanup(plan);
            }
        }
        private void DrainDomeCleanup()
        {
            // Plugin unload cannot leave a runnable iterator behind. Maintenance retains the
            // existing synchronous drain; normal activity uses the shared frame slot above.
            var plan = domeCleanup;
            if (plan == null || plan.Executing) return;
            int steps = 0;
            while (ReferenceEquals(domeCleanup, plan) && !plan.Failed && DomeContextMatches(plan.Context, true))
            {
                if (++steps > MaximumCleanupClaims * (MaximumCleanupTree * 3 + 4) + 4096)
                { PauseDomeCleanup(plan, new InvalidOperationException("Dome maintenance cleanup work limit exceeded")); return; }
                ContinueDomeCleanup(plan, true);
            }
        }
        // END DOME CLEANUP WORK
        private readonly Dictionary<BaseEntity, Claim> sourceHistory = new Dictionary<BaseEntity, Claim>();
        private readonly Dictionary<BaseEntity, double> sourceRemovalAfter = new Dictionary<BaseEntity, double>();
        // BEGIN DOME SOURCE DEADLINES
        private sealed class SourceDeadline { public BaseEntity Entity; public double At; public long Order; }
        private long sourceDeadlineOrder;
        private readonly SortedSet<SourceDeadline> sourceDeadlines = new SortedSet<SourceDeadline>(Comparer<SourceDeadline>.Create((a, b) => { int c = a.At.CompareTo(b.At); return c != 0 ? c : a.Order.CompareTo(b.Order); }));
        private readonly Dictionary<BaseEntity, SourceDeadline> sourceDeadlineByEntity = new Dictionary<BaseEntity, SourceDeadline>();
        private void RememberSourceRemoval(BaseEntity entity)
        {
            if (sourceDeadlineByEntity.TryGetValue(entity, out var old)) sourceDeadlines.Remove(old);
            var entry = new SourceDeadline { Entity = entity, At = Now + 60, Order = ++sourceDeadlineOrder };
            sourceRemovalAfter[entity] = entry.At; sourceDeadlineByEntity[entity] = entry; sourceDeadlines.Add(entry);
        }
        private void PruneSourceHistory()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int count = 0; count < 128 && sourceDeadlines.Count > 0 && sourceDeadlines.Min.At <= Now; count++)
            {
                var entry = sourceDeadlines.Min; sourceDeadlines.Remove(entry); sourceDeadlineByEntity.Remove(entry.Entity);
                if (sourceRemovalAfter.TryGetValue(entry.Entity, out var at) && at == entry.At)
                { sourceHistory.Remove(entry.Entity); sourceRemovalAfter.Remove(entry.Entity); }
                if (clock.Elapsed.TotalMilliseconds >= 1) break;
            }
        }
        // END DOME SOURCE DEADLINES
        private Claim Source(HitInfo hit) => SourceEntity(hit?.Initiator);
        private Claim SourceEntity(BaseEntity entity)
        {
            if (!DomeWorldMatches()) return null;
            for (int i = 0; i < 6 && !ReferenceEquals(entity, null); i++)
            {
                if (sourceHistory.TryGetValue(entity, out var known)) return known;
                var c = Find(entity);
                if (c != null && (c.Kind == Kind.Heli || c.Kind == Kind.Npc || c.Kind == Kind.Projectile || c.Kind == Kind.Fire || c.Kind == Kind.Debris)) return c;
                if (entity == null || ReferenceEquals(entity.creatorEntity, entity)) break;
                entity = entity.creatorEntity;
            }
            return null;
        }
        private bool OwnsDamage(HitInfo hit) => Source(hit) != null;
        private bool IsSpawningRewards() => DomeWorldMatches() && spawningRewards;
        private void OnEntitySpawned(BaseEntity e)
        {
            if (e == null || !DomeWorldMatches()) return;
            var context = Current == null ? null : CaptureDomeContext();
            try
            {
                if (pending.TryGetValue(e, out var c)) { if (c.SpawnContext != null && !DomeContextMatches(c.SpawnContext)) return; Attach(e, c); if (c.Kind == Kind.Heli || c.Kind == Kind.Npc) sourceHistory[e] = c; return; }
                if (rocketEmitter != null && Find(rocketEmitter)?.Kind == Kind.Heli && e is TimedExplosive &&
                    (e.ShortPrefabName == "rocket_heli" || e.ShortPrefabName == "rocket_heli_napalm"))
                {
                    e.creatorEntity = rocketEmitter; c = Prepare(e, Kind.Projectile); Attach(e, c); sourceHistory[e] = c; return;
                }
                if (e is FireBall && fireEmitter != null)
                {
                    c = new Claim { EventId = fireEmitter.EventId, Kind = Kind.Fire, Prefab = e.PrefabName, Members = fireEmitter.Members.ToList() };
                    e.creatorEntity = e; Attach(e, c); sourceHistory[e] = c; return;
                }
                if (spawningRewards && Current?.Phase == Phase.Helicopter)
                {
                    Kind? kind = e is HelicopterDebris ? Kind.Debris : e is LootContainer && e.ShortPrefabName.Contains("heli_crate") ? Kind.HeliBox : e is FireBall ? Kind.Fire : (Kind?)null;
                    if (kind.HasValue)
                    {
                        c = Prepare(e, kind.Value); Attach(e, c); sourceHistory[e] = c;
                        if (e is FireBall) e.creatorEntity = e;
                        if (e is LootContainer generatedLoot) { generatedLoot.minSecondsBetweenRefresh = 0; generatedLoot.maxSecondsBetweenRefresh = 0; generatedLoot.CancelInvoke(generatedLoot.SpawnLoot); c.Populated = true; MarkClaim(c); }
                        if (kind == Kind.HeliBox)
                        {
                            Current.HeliBoxes.Add(c.Id); Save();
                            var eventId = Current.Id;
                            QueueDomeNative(context, () =>
                            {
                                if (e == null || e.IsDestroyed || Current?.Id != eventId || Rules.Terminal(Current.Phase)) return;
                                if (e is LockedByEntCrate box)
                                {
                                    var fire = box.lockingEnt; box.SetLockingEnt(null);
                                    if (!DomeContextMatches(context)) return;
                                    if (fire != null && Find(fire)?.EventId == eventId) fire.Kill();
                                    if (!DomeContextMatches(context)) return;
                                    c.Ready = true; MarkClaim(c); if (!Save()) throw new System.IO.IOException("Cannot commit helicopter crate readiness");
                                }
                                else Finish(false, "武直箱类型不支持即时搜刮");
                            });
                        }
                        else if (e is HelicopterDebris debris) QueueDomeNative(context, () => { if (debris != null && !debris.IsDestroyed) debris.OnCooledDown(); });
                        return;
                    }
                }
                var source = SourceEntity(e.creatorEntity);
                if (source != null && (e is FireBall || e is TimedExplosive))
                {
                    c = new Claim { EventId = source.EventId, Kind = e is FireBall ? Kind.Fire : Kind.Projectile, Prefab = e.PrefabName, Members = source.Members.ToList() };
                    Attach(e, c); sourceHistory[e] = c;
                    if (e is FireBall) e.creatorEntity = e;
                }
            }
            catch (Exception ex) { PrintError("Entity registration failed: " + ex.Message); QueueDome(context, () => Finish(false, "来源登记失败，活动取消")); }
        }
        private void OnEntityKill(BaseNetworkable networkable)
        {
            var e = networkable as BaseEntity; ForgetContainers(e); var c = Find(e); if (c == null || c.Id == 0) return;
            if (IsBox(c.Kind))
            {
                if (e is LootContainer box && c.Ready && box.inventory != null && box.inventory.itemList.Count == 0) c.Empty = true;
                if (!cleaning && !c.Empty && Current?.Id == c.EventId && !Rules.Terminal(Current.Phase))
                    QueueDome(() => Finish(false, "活动箱异常消失，活动取消"));
            }
            else if ((c.Kind == Kind.Heli || c.Kind == Kind.Npc) && !c.Killed && !cleaning && Current?.Id == c.EventId)
                QueueDome(() => Finish(false, "活动敌人异常消失，活动取消"));
            c.Killed = true; MarkClaim(c); live.Remove(c.Id);
            if (sourceHistory.ContainsKey(e)) RememberSourceRemoval(e);
            if (c.Kind == Kind.Debris || c.Kind == Kind.Corpse || c.Kind == Kind.Fire || c.Kind == Kind.Projectile || c.Kind == Kind.Marker)
                RemoveClaim(c.Id, c);
            Save();
        }
        private bool? DamageDecision(BaseEntity victim, HitInfo hit)
        {
            if (victim == null || hit == null) return null;
            var target = Find(victim);
            if (target != null)
            {
                if (target.Kind == Kind.Heli || target.Kind == Kind.Npc)
                {
                    var player = hit.InitiatorPlayer ?? (ReferenceEquals(victim, heliDamageScope) ? heliDamagePlayer : null);
                    return storageHealthy && Current?.Id == target.EventId && Rules.Active(Current.Phase) && !target.Killed && Fighter(player);
                }
                if (target.Kind == Kind.Debris) return storageHealthy && hit.InitiatorPlayer != null && target.Members.Contains(hit.InitiatorPlayer.userID);
                if (IsBox(target.Kind) || target.Kind == Kind.Corpse || target.Kind == Kind.Marker) return false;
            }
            var source = Source(hit); if (source == null) return null;
            if (!storageHealthy || Current?.Id != source.EventId || !Rules.Active(Current.Phase)) return false;
            if (victim is BasePlayer playerVictim) return Fighter(playerVictim);
            // Only positively owned participant vehicles are vulnerable; no blanket DecayEntity exception.
            if (victim is BaseVehicle) return victim.OwnerID != 0 && source.Members.Contains(victim.OwnerID) && Within(victim.transform.position);
            return false;
        }
        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit) => DamageDecision(victim, hit);
        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (DamageDecision(victim, hit) != false) return null;
            hit.damageTypes.Clear(); hit.DidHit = false; hit.DoHitEffects = false; return true;
        }
        private object CanHelicopterTarget(PatrolHelicopterAI ai, BasePlayer player)
            => ai != null && Find(ai.helicopterBase)?.Kind == Kind.Heli && !Fighter(player) ? (object)false : null;
        private object CanHelicopterStrafeTarget(PatrolHelicopterAI ai, BasePlayer player) => CanHelicopterTarget(ai, player);
        private object OnHelicopterTarget(HelicopterTurret turret, BasePlayer player)
        {
            var heli = Entity(Current?.Heli ?? 0) as PatrolHelicopter;
            var ai = heli?.GetComponent<PatrolHelicopterAI>();
            if (ai != null && (ReferenceEquals(ai.leftGun, turret) || ReferenceEquals(ai.rightGun, turret)) && !Fighter(player)) return true;
            return null;
        }
        private object OnNpcTarget(BaseEntity npc, BaseEntity target)
            => Find(npc)?.Kind == Kind.Npc && !Fighter(target as BasePlayer) ? (object)true : null;
        private object LootDecision(BasePlayer player, BaseEntity entity)
        {
            var c = Find(entity); if (c == null) return null;
            if (domeRecovering || !storageHealthy || !patchesReady || player == null || !c.Members.Contains(player.userID)) return false;
            if (c.Kind == Kind.InsideBox || c.Kind == Kind.TopBox)
                return Current?.Id == c.EventId && Current.Phase == Phase.Looting && Now < Current.LootUntil && c.Ready ? null : (object)false;
            if (c.Kind == Kind.HeliBox) return c.Ready && Current?.Id == c.EventId && !Rules.Terminal(Current.Phase) ? null : (object)false;
            return c.Kind == Kind.Corpse || c.Kind == Kind.Debris ? null : (object)false;
        }
        private object CanLootEntity(BasePlayer player, StorageContainer box) => LootDecision(player, box);
        private object CanLootEntity(BasePlayer player, LootableCorpse corpse) => LootDecision(player, corpse);
        private object CanLootEntity(BasePlayer player, DroppedItemContainer box) => LootDecision(player, box);
        private bool OwnsIndexedContainer(BaseEntity owner, ItemContainer container)
        {
            if (owner == null || owner.IsDestroyed || Find(owner) == null) return false;
            if (owner is LootContainer box && ReferenceEquals(box.inventory, container)) return true;
            return owner is LootableCorpse corpse && corpse.containers != null && Array.IndexOf(corpse.containers, container) >= 0;
        }
        private void ForgetContainers(BaseEntity owner)
        {
            if (ReferenceEquals(owner, null) || !entityContainers.TryGetValue(owner, out var containers)) return;
            foreach (var container in containers)
                if (containerOwners.TryGetValue(container, out var registered) && ReferenceEquals(registered, owner)) containerOwners.Remove(container);
            entityContainers.Remove(owner);
        }
        private void IndexContainers(BaseEntity owner)
        {
            ForgetContainers(owner);
            if (owner == null || owner.IsDestroyed || Find(owner) == null) return;
            var containers = new HashSet<ItemContainer>();
            if (owner is LootContainer box && box.inventory != null) containers.Add(box.inventory);
            if (owner is LootableCorpse corpse && corpse.containers != null)
                foreach (var container in corpse.containers) if (container != null) containers.Add(container);
            if (containers.Count == 0) return;
            entityContainers[owner] = containers;
            foreach (var container in containers) containerOwners[container] = owner;
        }
        private BaseEntity ContainerEntity(ItemContainer container)
        {
            if (container == null) return null;
            if (container.entityOwner != null) return container.entityOwner;
            if (!containerOwners.TryGetValue(container, out var owner)) return null;
            if (OwnsIndexedContainer(owner, container)) return owner;
            IndexContainers(owner);
            return containerOwners.TryGetValue(container, out owner) && OwnsIndexedContainer(owner, container) ? owner : null;
        }
        private bool CanTransfer(Item item, ItemContainer destination)
        {
            var source = ContainerEntity(item?.parent);
            if (domeRecovering && source == null && item?.parent != null && item.parent.playerOwner == null) return false;
            var c = Find(source);
            if (c == null || (!IsBox(c.Kind) && c.Kind != Kind.Corpse)) return true;
            if (ReferenceEquals(item.parent, destination)) return true;
            // QuickSort looting into a claimant's inventory remains possible; unknown automation fails closed.
            var player = destination?.playerOwner;
            return player != null && LootDecision(player, source) == null;
        }

        private static PatrolHelicopter heliDamageScope;
        private static BasePlayer heliDamagePlayer;
        private sealed class DamageScope { public PatrolHelicopter Heli; public BasePlayer Player; }
        private bool InstallPatches()
        {
            try
            {
                if (PreventLooting == null) throw new Exception("PreventLooting absent");
                harmony = new Harmony(PatchId);
                Patch(AccessTools.Method(PreventLooting.GetType(), "xCanLootEntity", new[] { typeof(BasePlayer), typeof(BaseEntity) }), nameof(PreventLootPrefix));
                Patch(AccessTools.Method(PreventLooting.GetType(), "CanLootEntity", new[] { typeof(BasePlayer), typeof(LootableCorpse) }), nameof(PreventLootPrefix));
                Patch(AccessTools.Method(typeof(PatrolHelicopterAI), "FireRocket", new[] { typeof(Vector3) }), nameof(RocketPrefix), nameof(RocketFinalizer));
                Patch(AccessTools.Method(typeof(FlameExplosive), "FlameExplode", new[] { typeof(Vector3) }), nameof(FirePrefix), nameof(FireFinalizer));
                Patch(AccessTools.Method(typeof(FireBall), "TryToSpread", Type.EmptyTypes), nameof(FirePrefix), nameof(FireFinalizer));
                Patch(AccessTools.Method(typeof(PatrolHelicopter), "Hurt", new[] { typeof(HitInfo) }), nameof(HeliHurtPrefix), nameof(HeliHurtFinalizer));
                Patch(AccessTools.Method(typeof(PatrolHelicopterAI), "State_Patrol_Enter", Type.EmptyTypes), nameof(HeliPatrolPrefix));
                Patch(AccessTools.Method(typeof(PatrolHelicopterAI), "SetTargetDestination", new[] { typeof(Vector3), typeof(float), typeof(float) }), nameof(HeliDestinationPrefix));
                Patch(AccessTools.Method(typeof(BaseNavigator), "SetDestination", new[] { typeof(Vector3), typeof(float), typeof(float), typeof(float) }), nameof(NpcDestinationPrefix));
                var moves = typeof(Item).GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == "MoveToContainer").ToArray();
                if (moves.Length != 1) throw new Exception("Ambiguous Item.MoveToContainer signature");
                Patch(moves[0], nameof(MoveItemPrefix));
                Patch(AccessTools.Method(typeof(LootContainer), "SpawnLoot", Type.EmptyTypes), nameof(LootSpawnPrefix));
                return true;
            }
            catch (Exception ex) { harmony?.UnpatchAll(PatchId); PrintError("Protection patch failure; closed: " + ex); return false; }
        }
        private void Patch(MethodInfo method, string prefix, string finalizer = null)
        {
            if (method == null) throw new MissingMethodException(prefix);
            harmony.Patch(method, new HarmonyMethod(typeof(DomeEvent), prefix), finalizer: finalizer == null ? null : new HarmonyMethod(typeof(DomeEvent), finalizer));
        }
        private static bool PreventLootPrefix(BasePlayer __0, BaseEntity __1, ref object __result)
        {
            if (instance?.Find(__1) == null) return true;
            __result = instance.LootDecision(__0, __1); return false;
        }
        private static bool LootSpawnPrefix(LootContainer __instance)
        {
            var c = instance?.Find(__instance);
            if (c == null || !IsBox(c.Kind)) return true;
            if (c.Populated) return false;
            c.Populated = true; instance.MarkClaim(c); return true;
        }
        private static bool MoveItemPrefix(Item __instance, ItemContainer __0, ref bool __result)
        {
            if (instance == null || instance.CanTransfer(__instance, __0)) return true;
            __result = false; return false;
        }
        private static void FirePrefix(BaseEntity __instance, out Claim __state)
        { __state = fireEmitter; fireEmitter = instance?.SourceEntity(__instance); }
        private static void FireFinalizer(Claim __state) { fireEmitter = __state; }
        private static void RocketPrefix(PatrolHelicopterAI __instance, out PatrolHelicopter __state)
        { __state = rocketEmitter; rocketEmitter = instance?.Find(__instance?.helicopterBase)?.Kind == Kind.Heli ? __instance.helicopterBase : null; }
        private static void RocketFinalizer(PatrolHelicopter __state) { rocketEmitter = __state; }
        private static bool HeliHurtPrefix(PatrolHelicopter __instance, HitInfo __0, out DamageScope __state)
        {
            __state = new DamageScope { Heli = heliDamageScope, Player = heliDamagePlayer };
            if (instance?.Find(__instance)?.Kind != Kind.Heli) return true;
            var player = __0?.InitiatorPlayer ?? (ReferenceEquals(heliDamageScope, __instance) ? heliDamagePlayer : null);
            if (!instance.Fighter(player) || instance.Current?.Phase != Phase.Helicopter) return false;
            heliDamageScope = __instance; heliDamagePlayer = player; return true;
        }
        private static void HeliHurtFinalizer(DamageScope __state)
        { if (__state != null) { heliDamageScope = __state.Heli; heliDamagePlayer = __state.Player; } }
        private static void HeliDestinationPrefix(PatrolHelicopterAI __instance, ref Vector3 __0)
        {
            if (instance?.Find(__instance.helicopterBase)?.Kind != Kind.Heli) return;
            if (__instance._currentState != PatrolHelicopterAI.aiState.DEATH) __0 = instance.FlightDestination(__0);
        }
        private static bool HeliPatrolPrefix(PatrolHelicopterAI __instance)
        {
            if (instance?.Find(__instance.helicopterBase)?.Kind != Kind.Heli) return true;
            instance.StartLocalPatrol(__instance); return false;
        }
        // BEGIN LOCAL FLIGHT INITIALIZATION
        private static void PrepareLocalFlight(PatrolHelicopterAI ai, Vector3 anchor)
        {
            if (ai == null) throw new Exception("Helicopter brain unavailable before Spawn");
            ai.hasInterestZone = true;
            ai.interestZoneOrigin = anchor;
        }
        // END LOCAL FLIGHT INITIALIZATION
        private void StartLocalPatrol(PatrolHelicopterAI ai)
        {
            ai.hasInterestZone = true;
            ai.interestZoneOrigin = FlightDestination(center);
            ai.State_Orbit_Enter(Math.Min(80f, settings.Layout.Radius * 0.5f));
        }
        private Vector3 FlightDestination(Vector3 destination)
        {
            var delta = destination - center;
            var offset = Rules.FlightOffset(delta.x, delta.y, delta.z, settings.Layout.Radius, Pos(settings.Layout.TopBox).y - center.y);
            return center + new Vector3(offset[0], offset[1], offset[2]);
        }
        private static void NpcDestinationPrefix(BaseNavigator __instance, ref Vector3 __0)
        {
            if (instance?.Find(__instance.BaseEntity)?.Kind != Kind.Npc) return;
            __0 = instance.ClampDestination(__0);
        }
        private Vector3 ClampDestination(Vector3 destination)
        {
            var delta = destination - center; float max = settings.Layout.Radius - 15f;
            return delta.sqrMagnitude <= max * max ? destination : center + delta.normalized * max;
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin == PreventLooting) patchesReady = false;
            if (plugin == PreventLooting || plugin == ZoneManager || plugin == TruePVE)
                Finish(Current?.Phase == Phase.Looting, "保护依赖已卸载，活动安全结束");
            else if ((plugin == HeliChallenge || plugin == OilRigCards) && Current?.Phase != Phase.Looting)
                Finish(false, "活动奖励依赖已卸载，未完成活动取消");
        }
        private void QuarantineRetained()
        {
            if (!DomeWorldMatches()) return;
            var context = CaptureDomeContext();
            foreach (var c in ledger.Entities.Values.Where(c => IsBox(c.Kind) || c.Kind == Kind.Debris).ToArray())
            {
                if (!DomeContextMatches(context, true)) return;
                var e = Entity(c.Id); if (e == null) continue;
                c.Quarantined = true; MarkClaim(c);
                if (e is HackableLockedCrate h)
                {
                    SetCrate(h, false, true);
                    if (!DomeContextMatches(context, true)) return;
                    using (var flags = h.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate)) flags.Set(BaseEntity.Flags.Locked, true);
                }
                else if (e is LockedByEntCrate box) { box.CancelInvoke(box.Think); box.SetLocked(true); }
                if (e is HelicopterDebris debris)
                {
                    debris.CancelInvoke(debris.OnCooledDown);
                    using (var flags = debris.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate)) flags.Set(BaseEntity.Flags.OnFire, true);
                }
            }
        }
        private void RestoreOneDomeQuarantine(Claim c)
        {
            if (!DomeWorldMatches() || !c.Quarantined || !ledger.Entities.TryGetValue(c.Id, out var current) || !ReferenceEquals(c, current)) return;
            var context = CaptureDomeContext(); var e = Entity(c.Id); if (e == null) return;
            if (e is HelicopterDebris debris) debris.OnCooledDown();
            if (!DomeContextMatches(context, true)) return;
            if (c.Ready && Current?.Id == c.EventId && Current.Phase == Phase.Looting)
            {
                if (e is HackableLockedCrate h) SetCrate(h, true, false);
                if (!DomeContextMatches(context, true)) return;
                if (e is LockedByEntCrate box) box.SetLockingEnt(null);
                if (!DomeContextMatches(context, true)) return;
            }
            c.Quarantined = false; MarkClaim(c);
        }
        private void RestoreQuarantine()
        {
            if (!DomeWorldMatches()) return;
            var context = CaptureDomeContext();
            foreach (var c in ledger.Entities.Values.Where(c => c.Quarantined).ToArray())
            { RestoreOneDomeQuarantine(c); if (!DomeContextMatches(context, true)) return; }
            CheckpointDome();
        }
        private void RefreshMarkers()
        {
            if (Current == null || Rules.Terminal(Current.Phase)) return;
            var claims = DomeClaims(Current.Id, true).ToArray();
            var vending = claims.Select(c => Entity(c.Id)).OfType<VendingMachineMapMarker>().FirstOrDefault();
            var radius = claims.Select(c => Entity(c.Id)).OfType<MapMarkerGenericRadius>().FirstOrDefault();
            if (vending == null)
            {
                vending = Spawn(settings.MarkerPrefab, center, Kind.Marker) as VendingMachineMapMarker;
                if (vending == null) throw new Exception("Vending marker prefab invalid");
            }
            if (radius == null)
            {
                radius = Spawn("assets/prefabs/tools/map/genericradiusmarker.prefab", center, Kind.Marker) as MapMarkerGenericRadius;
                if (radius == null) throw new Exception("Radius marker prefab invalid");
                radius.radius = settings.Layout.Radius / 150f; radius.color1 = Color.yellow;
                radius.color2 = Color.black; radius.alpha = 0.35f; radius.SendUpdate();
            }
            string name = settings.MarkerName + " | " + Status();
            if (vending.markerShopName != name) { vending.markerShopName = name; vending.SendNetworkUpdate(); }
        }
        private string Status()
        {
            if (Current == null) return "未开放";
            switch (Current.Phase)
            {
                case Phase.Waiting: return "等待破解 " + TimeText(Current.OpenUntil - Now);
                case Phase.Helicopter: return "武直阶段 · 剩余1" + AbsenceText();
                case Phase.Scientists: return "科学家阶段 · 剩余" + (Rules.ScientistCount - Current.DefeatedNpcs.Count) + AbsenceText();
                case Phase.Settling: return "结算中";
                case Phase.Looting: return "搜刮剩余 " + TimeText(Current.LootUntil - Now);
                default: return "已结束";
            }
        }
        private string AbsenceText() => Current.AbsentUntil > 0 ? " · 无人倒计时 " + TimeText(Current.AbsentUntil - Now) : " · 无人计时暂停";
        private static string TimeText(double seconds) { int s = Math.Max(0, (int)Math.Ceiling(seconds)); return (s / 60) + ":" + (s % 60).ToString("00"); }
        private void RefreshUi()
        {
            if (Current == null) return;
            string text = "大铁球 | " + Status();
            foreach (var p in BasePlayer.activePlayerList)
            {
                if (!Member(p)) { if (uiPlayers.Contains(p.userID)) HideUi(p); continue; }
                if (uiTexts.TryGetValue(p.userID, out var prior) && prior == text) continue;
                uiTexts.Remove(p.userID); uiPlayers.Remove(p.userID);
                CuiHelper.DestroyUi(p, UiName);
                var ui = new CuiElementContainer();
                ui.Add(new CuiPanel { Image = { Color = "0.04 0.06 0.09 0.85" }, RectTransform = { AnchorMin = "0.35 0.93", AnchorMax = "0.65 0.975" }, CursorEnabled = false }, "Hud", UiName);
                ui.Add(new CuiLabel { Text = { Text = text, FontSize = 13, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" } }, UiName);
                if (CuiHelper.AddUi(p, ui)) { uiPlayers.Add(p.userID); uiTexts[p.userID] = text; }
            }
        }
        private void HideUi(BasePlayer p) { if (p == null) return; CuiHelper.DestroyUi(p, UiName); uiPlayers.Remove(p.userID); uiTexts.Remove(p.userID); }
        private void OnPlayerDisconnected(BasePlayer p, string reason) { HideUi(p); }
        private void KillMarkers()
        {
            if (!DomeWorldMatches()) return;
            var context = CaptureDomeContext();
            foreach (ulong id in eventMarkerIds.Values.SelectMany(ids => ids).ToArray())
            { if (!DomeContextMatches(context, true)) return; Entity(id)?.Kill(); }
        }
        private void Say(string message)
        {
            if (Current == null) return;
            foreach (var id in Current.Members) { var p = BasePlayer.FindByID(id); if (p != null && p.IsConnected) SendReply(p, message); }
        }
        [ConsoleCommand("dome.testopen")]
        private void TestOpen(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null) return; // Server console/RCON only; no player reward bypass.
            if (!settings.Enabled || !settings.AllowUnverifiedTesting || !DependenciesReady() || !ResolveLayout() ||
                (Current != null && (!Rules.Terminal(Current.Phase) || Current.CleanupPending)))
            { arg.ReplyWith("Test opening refused: require enabled test mode, valid dependencies/layout, and no active event."); return; }
            ledger.NextOpen = Now;
            arg.ReplyWith(Save() ? "Test opening scheduled; waits for an online player and empty event area. Normal claim and combat required." : "Ledger save failed; closed.");
        }
        [ConsoleCommand("dome.inspect")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player != null && !player.IsAdmin) return;
            var lines = new List<string>();
            lines.Add("Read-only. Enabled=" + settings.Enabled + ", testing=" + settings.AllowUnverifiedTesting + ", verified=" + settings.Layout.Verified + ", dependencies=" + DependenciesReady() + ", layout=" + (monument != null) + ", protection=" + patchesReady + ", ledger=" + storageHealthy + ", status=" + Status());
            lines.Add("Map binding: " + layoutBindingStatus + "; prefab=" + monument?.name + "; currentOrigin=" + monument?.transform.position + "; currentYaw=" + monument?.transform.eulerAngles.y);
            lines.Add("Opening gates: online=" + BasePlayer.activePlayerList.Count + ", nearby=" + BasePlayer.activePlayerList.Count(p => Within(p.transform.position)) + ", nextInSeconds=" + Math.Max(0, (ledger?.NextOpen ?? Now) - Now));
            lines.Add("Cleanup pending=" + (Current?.CleanupPending == true) + ", remaining=" + DomeCleanupCount(Current?.Id) + ", status=" + cleanupStatus + ", steps=" + cleanupSteps + ", maxSliceMs=" + maximumCleanupMs.ToString("F3", CultureInfo.InvariantCulture));
            lines.Add("Scientist steps remaining=" + (scientistDeployment == null ? 0 : (scientistDeployment.Plans.Count - scientistDeployment.Index) * 2 - (scientistDeployment.PendingId == 0 ? 0 : 1)) + ", maxSliceMs=" + maxScientistSliceMs.ToString("F3", CultureInfo.InvariantCulture));
            var eventHeli = Current == null ? null : Entity(Current.Heli) as PatrolHelicopter;
            if (eventHeli != null)
            {
                var ai = eventHeli.GetComponent<PatrolHelicopterAI>();
                lines.Add("Helicopter position=" + eventHeli.transform.position + ", distance=" + Vector3.Distance(eventHeli.transform.position, center) + ", state=" + ai?._currentState + ", target=" + ai?.destination);
            }
            if (player != null)
            {
                var near = Monuments()?.OrderBy(m => Vector3.Distance(m.transform.position, player.transform.position)).FirstOrDefault();
                if (near != null)
                {
                    var offset = near.transform.InverseTransformPoint(player.transform.position);
                    lines.Add("No spawning/config changes. Monument=" + near.name + "; world=" + near.transform.position.ToString("F2") +
                        "; local point=" + offset.ToString("F2") + "; seed=" + World.Seed + "; size=" + World.Size);
                }
            }
            arg.ReplyWith(string.Join("\n", lines));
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
