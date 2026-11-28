using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("MobileEventCombat", "OWALabuy", "0.3.2")]
    [Description("Owned mobile-event bosses, fire sources and independently expiring boss rewards.")]
    public class MobileEventCombat : RustPlugin
    {
        [PluginReference] private Plugin TruePVE, PreventLooting, BetterLoot;
        private const string TankPrefab = "assets/prefabs/npc/m2bradley/bradleyapc.prefab";
        private const string HeliPrefab = "assets/prefabs/npc/patrol helicopter/patrolhelicopter.prefab";
        private const string PatchId = "owalabuy.mobileeventcombat";
        private static MobileEventCombat instance;
        private Harmony harmony;
        private bool healthy, cleaning, initialized, patched;
        private Settings settings;
        private Ledger ledger;
        // Local reuse of ConvoyEvent's exact container-owner index; no global movement scans.
        private readonly Dictionary<ItemContainer, BaseEntity> containerOwners = new Dictionary<ItemContainer, BaseEntity>();
        private readonly Dictionary<BaseEntity, HashSet<ItemContainer>> entityContainers = new Dictionary<BaseEntity, HashSet<ItemContainer>>();
        private readonly Dictionary<string, Event> events = new Dictionary<string, Event>();
        private readonly Dictionary<BaseEntity, Record> pending = new Dictionary<BaseEntity, Record>();
        private readonly Dictionary<BaseEntity, Record> history = new Dictionary<BaseEntity, Record>();
        private readonly Dictionary<BaseEntity, NpcSource> npcs = new Dictionary<BaseEntity, NpcSource>();
        private readonly Dictionary<string, HashSet<BaseEntity>> eventNpcs = new Dictionary<string, HashSet<BaseEntity>>();
        private readonly Dictionary<ulong, NpcSource> npcById = new Dictionary<ulong, NpcSource>();
        private readonly Dictionary<ulong, Escort> escorts = new Dictionary<ulong, Escort>();
        private static Record fireScope, rocketScope, deathScope;
        private static PatrolHelicopter hurtHeli;
        private static BasePlayer hurtPlayer;
        private static readonly FieldInfo TankTarget = AccessTools.Field(typeof(BradleyAPC), "mainGunTarget");
        private static readonly FieldInfo HeliSpawnTime = AccessTools.Field(typeof(PatrolHelicopterAI), "spawnTime");
        private static readonly FieldInfo HeliLastPosition = AccessTools.Field(typeof(PatrolHelicopterAI), "_lastPos");
        private static readonly FieldInfo HeliLastMoveDirection = AccessTools.Field(typeof(PatrolHelicopterAI), "_lastMoveDir");
        private static readonly FieldInfo HeliPush = AccessTools.Field(typeof(PatrolHelicopterAI), "pushVec");
        private static readonly MethodInfo HeliRemoveTarget = AccessTools.Method(typeof(PatrolHelicopterAI), "RemoveTargetAt");
        private static readonly MethodInfo HeliClearTargets = AccessTools.Method(typeof(PatrolHelicopterAI), "ClearTargets");

        private sealed class Settings
        {
            [JsonProperty("Enabled (events still require their own explicit enable)")] public bool Enabled = false;
            [JsonProperty("Combat fire lifetime seconds")] public float FireLifetime = 12f;
            [JsonProperty("Escort height metres")] public float EscortHeight = 55f;
        }
        private sealed class Event
        {
            public string Id, Tier;
            public Plugin Owner;
            public Vector3 Center;
            public bool Combat, Failed, Complete, Closing;
            public int FireEpoch;
            public readonly object RuntimeKey = new object();
            public HashSet<ulong> Members = new HashSet<ulong>();
            public HashSet<ulong> Bosses = new HashSet<ulong>();
        }
        private sealed class NpcSource { public string EventId; public ulong Id; public BaseEntity Entity; public Record DamageSource; }
        private sealed class Escort
        {
            public Vector3 Center, Target;
            public float Angle, LastTick, Speed, Rotation, Course, Wind;
            public int Slot;
            public bool Controlled;
        }
        private static void AdvanceEscort(Escort escort, Vector3 center, float height, float now)
        {
            float delta = Mathf.Clamp(now - escort.LastTick, 0f, 1f);
            escort.LastTick = now;
            escort.Center = Vector3.MoveTowards(escort.Center, center, 12f * delta);
            escort.Angle = (escort.Angle + 0.2f * delta) % (2f * Mathf.PI);
            escort.Target = escort.Center + new Vector3(Mathf.Sin(escort.Angle) * 45f, height, Mathf.Cos(escort.Angle) * 45f);
        }
        private static void RestoreEscort(PatrolHelicopterAI ai, Escort escort)
        {
            if (!escort.Controlled) return;
            ai.maxSpeed = escort.Speed; ai.maxRotationSpeed = escort.Rotation;
            ai.courseAdjustLerpTime = escort.Course; ai.windForce = escort.Wind;
            escort.Controlled = false;
        }
        private void TickEscort(Event ev, Record record, PatrolHelicopter heli, PatrolHelicopterAI ai)
        {
            if (ai.IsDead || record.Downed || record.Dead) return;
            if (!escorts.TryGetValue(record.Id, out var escort))
            {
                int index = ev.Bosses.Count(id => ledger.Entities.TryGetValue(id, out var r) && r.Kind == "heli" && id < record.Id);
                escort = new Escort { Center = ev.Center, Angle = index * Mathf.PI, Slot = index, LastTick = Time.realtimeSinceStartup,
                    Speed = ai.maxSpeed, Rotation = ai.maxRotationSpeed, Course = ai.courseAdjustLerpTime, Wind = ai.windForce };
                escorts[record.Id] = escort;
            }
            if (ev.Combat)
            {
                RestoreEscort(ai, escort);
                var horizontal = heli.transform.position - ev.Center; horizontal.y = 0;
                if (horizontal.sqrMagnitude > 200f * 200f)
                {
                    HeliClearTargets.Invoke(ai, null);
                    if (ai._currentState != PatrolHelicopterAI.aiState.MOVE) { ai.ExitCurrentState(); ai.State_Move_Enter(ev.Center + Vector3.up * settings.EscortHeight); }
                    else ai.SetTargetDestination(ev.Center + Vector3.up * settings.EscortHeight);
                }
                return;
            }
            if (!escort.Controlled)
            {
                escort.Center = ev.Center; escort.LastTick = Time.realtimeSinceStartup;
                escort.Controlled = true;
                ai.maxSpeed = Mathf.Min(escort.Speed, 18f); ai.maxRotationSpeed = Mathf.Min(escort.Rotation, 1.5f); // Native rotation uses this as a Lerp rate, not degrees/sec.
                ai.rotationSpeed = Mathf.Min(ai.rotationSpeed, ai.maxRotationSpeed);
                ai.courseAdjustLerpTime = Mathf.Max(escort.Course, 3f); ai.windForce = 0f;
            }
            AdvanceEscort(escort, ev.Center, settings.EscortHeight + (escort.Slot % 2) * 8f, Time.realtimeSinceStartup);
            HeliClearTargets.Invoke(ai, null); ai.ClearAimTarget(); ai.interestZoneOrigin = escort.Center;
            if (ai._currentState != PatrolHelicopterAI.aiState.ORBIT)
            { ai.ExitCurrentState(); ai.State_Orbit_Enter(45f); }
            ai.SetTargetDestination(escort.Target, 2f, 1f);
            ai.targetThrottleSpeed = Mathf.Clamp(Vector3.Distance(heli.transform.position, escort.Target) / 25f, 0.45f, 1f);
        }
        private object GetEscortStatus(string id)
        {
            var ev = Get(id); if (ev == null) return new object[0];
            return ev.Bosses.Where(key => ledger.Entities.TryGetValue(key, out var r) && r.Kind == "heli").Select(key =>
            {
                var entity = Resolve(ledger.Entities[key]); var ai = entity?.GetComponent<PatrolHelicopterAI>(); escorts.TryGetValue(key, out var escort);
                return new Dictionary<string, object> { ["entityId"] = key, ["combat"] = ev.Combat, ["center"] = ev.Center.ToString(),
                    ["orbitCenter"] = escort?.Center.ToString(), ["target"] = escort?.Target.ToString(), ["position"] = entity?.transform.position.ToString(),
                    ["phaseRadians"] = escort?.Angle, ["slot"] = escort?.Slot, ["controlled"] = escort?.Controlled,
                    ["nativeState"] = ai?._currentState.ToString(), ["maxSpeed"] = ai?.maxSpeed, ["nativeSpeed"] = ai?.moveSpeed };
            }).ToArray();
        }
        private sealed class Record
        {
            public ulong Id, Token, SourceId;
            public string EventId, Kind, Prefab;
            public List<ulong> Members = new List<ulong>();
            public double Expires, DownedAt;
            public bool Dead, Downed, Filled;
            [JsonIgnore] public double LastSeen;
            [JsonIgnore] public object RuntimeEventKey;
            [JsonIgnore] public int FireEpoch;
        }
        private sealed class Ledger { public string SaveIdentity; public string Epoch = ""; public long Sequence; public Dictionary<ulong, Record> Entities = new Dictionary<ulong, Record>(); }
        private static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
        private static bool Reward(Record r) => r != null && (r.Kind == "box" || r.Kind == "debris");
        private static bool Boss(Record r) => r != null && (r.Kind == "tank" || r.Kind == "heli");
        private static bool Transient(Record r) => r != null && (r.Kind == "fire" || r.Kind == "projectile" || r.Kind == "marker");
        private static bool Real(BasePlayer p) => p != null && !p.IsNpc && p.userID.IsSteamId() && p.IsConnected && !p.IsDead() && !p.IsSleeping();
        private static bool Within(Vector3 p, Vector3 center, float distance) => Vector3.Distance(p, center) <= distance;
        public static class Rules
        {
            public static bool Member(bool active, bool real, bool listed, float distance) => active && real && listed && distance <= 150f;
            public static bool Claim(bool real, float centerDistance, float targetDistance) => real && centerDistance <= 150f && targetDistance <= 100f;
            public static double ExtendedExpiry(double previous, double now, bool present, bool nonempty) => present && nonempty ? Math.Max(previous, now + 1200d) : previous;
            public static bool KeepOnEnd(bool maintenance, bool reward, double expires, double now) => !maintenance && reward && expires > now;
            public static bool CrashTimedOut(bool downed, bool dead, double downedAt, double now) => downed && !dead && downedAt > 0 && now - downedAt > 60d;
        }
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try { settings = Config.ReadObject<Settings>() ?? new Settings(); }
            catch { settings = new Settings(); }
            settings.FireLifetime = Mathf.Clamp(settings.FireLifetime, 1f, 20f);
            settings.EscortHeight = Mathf.Clamp(settings.EscortHeight, 35f, 80f);
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private void Init() { instance = this; }
        private void OnServerInitialized()
        {
            StopEventCleanups();
            bool ownershipValidated = false;
            try
            {
                ledger = System.IO.File.Exists(CombatPath) ? JsonConvert.DeserializeObject<Ledger>(System.IO.File.ReadAllText(CombatPath)) : new Ledger();
                OpenCombatJournal(); BindCombatMap(); ownershipValidated = true; RebuildCombatIndexes();
                // A reload is maintenance, never a chance to resurrect bosses or reroll loot.
                cleaning = true;
                if (!DrainCombatMaintenance()) throw new InvalidOperationException("Ownership maintenance retained unresolved records");
                cleaning = false;
                healthy = Save(force: true);
                if (!healthy) return;
                initialized = true;
                RestoreProtection();
                timer.Every(0.5f, Tick);
            }
            catch (Exception ex) { cleaning = false; healthy = false; combatStorageFailed = true; if (!ownershipValidated) ledger = null; PrintError("Initialization closed: " + ex); }
        }
        private void BindCombatMap()
        {
            string current = MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
            if (MapIdentity.SameSave(ledger.SaveIdentity, current))
            {
                if (ledger.SaveIdentity != current)
                { ledger.SaveIdentity = current; combatJournal.Checkpoint(WriteCombatSnapshot, true); }
                return;
            }
            if (ledger.Entities.Count > 0) MapIdentity.Archive(CombatPath, ledger);
            ledger = new Ledger { SaveIdentity = current, Epoch = ledger.Epoch, Sequence = combatJournal.Sequence };
            combatJournal.Checkpoint(WriteCombatSnapshot, true);
        }
        private RecordJournal combatJournal;
        private bool combatStorageFailed;
        private string CombatPath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
        private void ValidateCombatRecord(ulong id, Record record)
        {
            if (id == 0 || record == null || record.Id != id || record.Token == 0 || string.IsNullOrEmpty(record.EventId) ||
                string.IsNullOrEmpty(record.Prefab) || record.Members == null || (!Boss(record) && !Reward(record)) ||
                double.IsNaN(record.Expires) || double.IsInfinity(record.Expires) || record.Expires < 0 ||
                double.IsNaN(record.DownedAt) || double.IsInfinity(record.DownedAt) || record.DownedAt < 0)
                throw new System.IO.InvalidDataException("Invalid combat ownership record.");
        }
        private void ValidateCombatLedger()
        {
            if (ledger == null || ledger.Entities == null || ledger.Sequence < 0) throw new System.IO.InvalidDataException("Invalid combat ledger.");
            foreach (var pair in ledger.Entities) ValidateCombatRecord(pair.Key, pair.Value);
        }
        private void OpenCombatJournal()
        {
            ValidateCombatLedger();
            string path = System.IO.Path.ChangeExtension(CombatPath, ".journal");
            if (string.IsNullOrEmpty(ledger.Epoch))
            {
                if (ledger.Sequence != 0 || System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length != 0)
                    throw new System.IO.InvalidDataException("Unbound combat journal.");
                ledger.Epoch = Guid.NewGuid().ToString("N"); WriteCombatSnapshot(0);
            }
            if (!Guid.TryParseExact(ledger.Epoch, "N", out _)) throw new System.IO.InvalidDataException("Invalid combat epoch.");
            combatJournal = new RecordJournal(path, ledger.Epoch, ledger.Sequence, (key, value) =>
            {
                if (!ulong.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ulong id) || id == 0)
                    throw new System.IO.InvalidDataException("Invalid combat delta identity.");
                if (value.Type == Newtonsoft.Json.Linq.JTokenType.Null) { RemoveCombatRecord(id); return; }
                var record = value.ToObject<Record>(); ValidateCombatRecord(id, record); ledger.Entities[id] = record;
            });
            ValidateCombatLedger(); combatJournal.Checkpoint(WriteCombatSnapshot);
        }
        private void WriteCombatSnapshot(long sequence)
        {
            ledger.Sequence = sequence;
            var snapshot = new Ledger { SaveIdentity = ledger.SaveIdentity, Epoch = ledger.Epoch, Sequence = sequence,
                Entities = ledger.Entities.Where(pair => !Transient(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value) };
            string temporary = CombatPath + ".new";
            using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None))
            using (var writer = new System.IO.StreamWriter(stream))
            { writer.Write(JsonConvert.SerializeObject(snapshot)); writer.Flush(); stream.Flush(true); }
            if (System.IO.File.Exists(CombatPath)) System.IO.File.Replace(temporary, CombatPath, null); else System.IO.File.Move(temporary, CombatPath);
        }
        private bool Save(Record record = null, ulong removed = 0, bool force = false)
        {
            if (combatStorageFailed || combatJournal == null) return false;
            try
            {
                if ((record != null || removed == 0) && !FlushCombatRemovals()) return false;
                if (record != null)
                {
                    if (Transient(record)) return true;
                    ValidateCombatRecord(record.Id, record);
                    if (!ledger.Entities.TryGetValue(record.Id, out var current) || !ReferenceEquals(current, record)) throw new System.IO.InvalidDataException("Combat record is no longer current.");
                    IndexEntityDeadline(record);
                    combatJournal.Append(record.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), record);
                }
                else if (removed != 0)
                {
                    string key = removed.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (combatRemovals == null) combatJournal.Append(key, null);
                    else { combatRemovals[key] = null; if (combatRemovals.Count >= 128 && !FlushCombatRemovals()) return false; }
                }
                else if (force || combatJournal.Bytes >= 4L * 1024 * 1024) combatJournal.Checkpoint(WriteCombatSnapshot, force);
                return true;
            }
            catch (Exception ex) { combatStorageFailed = true; healthy = false; PrintError("Combat ledger locked: " + ex.Message); return false; }
        }
        private bool SaveCombatRecords(IEnumerable<Record> records)
        {
            if (combatStorageFailed || combatJournal == null) return false;
            if (!FlushCombatRemovals()) return false;
            try
            {
                var values = new Dictionary<string, object>();
                foreach (var record in records)
                {
                    if (Transient(record)) continue;
                    ValidateCombatRecord(record.Id, record);
                    if (!ledger.Entities.TryGetValue(record.Id, out var current) || !ReferenceEquals(current, record)) throw new System.IO.InvalidDataException("Combat batch is no longer current.");
                    if (values.Count >= 4096) throw new System.IO.InvalidDataException("Combat batch capacity exceeded.");
                    IndexEntityDeadline(record);
                    values[record.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)] = record;
                }
                if (values.Count > 0) combatJournal.Append(values);
                return true;
            }
            catch (Exception ex) { combatStorageFailed = true; healthy = false; PrintError("Combat batch locked: " + ex.Message); return false; }
        }
        private void OnServerSave() { Save(); }
        // BEGIN COMBAT REMOVAL BATCH
        private Dictionary<string, object> combatRemovals;
        private bool BeginCombatRemovals()
        { if (combatRemovals != null) return false; combatRemovals = new Dictionary<string, object>(); return true; }
        private bool FlushCombatRemovals()
        {
            if (combatRemovals == null || combatRemovals.Count == 0) return !combatStorageFailed;
            if (combatStorageFailed || combatJournal == null) return false;
            try
            {
                if (!CleanupMapMatches()) throw new InvalidOperationException("World identity changed before removal commit");
                combatJournal.Append(combatRemovals); combatRemovals.Clear(); return true;
            }
            catch (Exception ex) { combatStorageFailed = true; healthy = false; PrintError("Combat removal batch locked: " + ex.Message); return false; }
        }
        private void EndCombatRemovals(bool owner)
        {
            // A nested EndEvent still commits its completed removals before returning.
            FlushCombatRemovals(); if (owner) combatRemovals = null;
        }
        // END COMBAT REMOVAL BATCH
        // BEGIN COMBAT EVENT INDEXES
        private readonly Dictionary<string, HashSet<ulong>> eventEntityIds = new Dictionary<string, HashSet<ulong>>();
        private readonly Dictionary<string, HashSet<ulong>> eventFireIds = new Dictionary<string, HashSet<ulong>>();
        private static void AddCombatIndex(Dictionary<string, HashSet<ulong>> index, string eventId, ulong id)
        {
            if (!index.TryGetValue(eventId, out var ids)) index[eventId] = ids = new HashSet<ulong>();
            ids.Add(id);
        }
        private static void RemoveCombatIndex(Dictionary<string, HashSet<ulong>> index, string eventId, ulong id)
        {
            if (!index.TryGetValue(eventId, out var ids)) return;
            ids.Remove(id); if (ids.Count == 0) index.Remove(eventId);
        }
        private void UnindexCombatRecord(Record record)
        {
            ForgetFireRecord(record);
            ForgetEntityDeadline(record.Id);
            RemoveCombatIndex(eventEntityIds, record.EventId, record.Id);
            RemoveCombatIndex(eventFireIds, record.EventId, record.Id);
        }
        private void IndexCombatRecord(Record record)
        {
            IndexEntityDeadline(record);
            AddCombatIndex(eventEntityIds, record.EventId, record.Id);
            if (record.Kind == "fire" || record.Kind == "projectile") { AddCombatIndex(eventFireIds, record.EventId, record.Id); IndexFireRecord(record); }
        }
        private void TrackCombatRecord(Record record)
        {
            if (ledger.Entities.TryGetValue(record.Id, out var previous)) UnindexCombatRecord(previous);
            ledger.Entities[record.Id] = record; IndexCombatRecord(record);
            EnrollCleanupRecord(record);
        }
        private bool RemoveCombatRecord(ulong id, Record expected = null)
        {
            if (!ledger.Entities.TryGetValue(id, out var record) || expected != null && !ReferenceEquals(expected, record)) return false;
            UnindexCombatRecord(record); return ledger.Entities.Remove(id);
        }
        private void ClearCombatRecords()
        { ledger.Entities.Clear(); eventEntityIds.Clear(); eventFireIds.Clear(); fireEventLists.Clear(); fireSourceLists.Clear(); fireNodes.Clear(); fireClearQueue.Clear(); fireClearPending.Clear(); entityDeadlines.Clear(); entityDeadlineById.Clear(); }
        private void RebuildCombatIndexes()
        {
            eventEntityIds.Clear(); eventFireIds.Clear(); fireEventLists.Clear(); fireSourceLists.Clear(); fireNodes.Clear(); fireClearQueue.Clear(); fireClearPending.Clear(); entityDeadlines.Clear(); entityDeadlineById.Clear();
            foreach (var record in ledger.Entities.Values) IndexCombatRecord(record);
        }
        private IEnumerable<Record> CombatRecords(string eventId, bool fireOnly = false)
        {
            if (eventId == null || ledger == null || !(fireOnly ? eventFireIds : eventEntityIds).TryGetValue(eventId, out var ids)) yield break;
            foreach (ulong id in ids)
            {
                if (ledger.Entities.TryGetValue(id, out var record) && record.EventId == eventId &&
                    (!fireOnly || record.Kind == "fire" || record.Kind == "projectile")) yield return record;
            }
        }
        // Two intrusive views let death/phase transitions enqueue a bucket in O(1).
        // Native Kill runs once per shared slot; no entity-sized snapshot is built here.
        private sealed class FireNodes { public LinkedListNode<Record> Event, Source; }
        private readonly Dictionary<string, LinkedList<Record>> fireEventLists = new Dictionary<string, LinkedList<Record>>();
        private readonly Dictionary<string, Dictionary<ulong, LinkedList<Record>>> fireSourceLists = new Dictionary<string, Dictionary<ulong, LinkedList<Record>>>();
        private readonly Dictionary<Record, FireNodes> fireNodes = new Dictionary<Record, FireNodes>();
        private sealed class FireClearWork { public LinkedList<Record> Records; public int Remaining; public CleanupRecord Captured; }
        private readonly Queue<FireClearWork> fireClearQueue = new Queue<FireClearWork>();
        private readonly Dictionary<LinkedList<Record>, FireClearWork> fireClearPending = new Dictionary<LinkedList<Record>, FireClearWork>();
        private void IndexFireRecord(Record record)
        {
            if (!fireEventLists.TryGetValue(record.EventId, out var all)) fireEventLists[record.EventId] = all = new LinkedList<Record>();
            if (!fireSourceLists.TryGetValue(record.EventId, out var sources)) fireSourceLists[record.EventId] = sources = new Dictionary<ulong, LinkedList<Record>>();
            if (!sources.TryGetValue(record.SourceId, out var source)) sources[record.SourceId] = source = new LinkedList<Record>();
            fireNodes[record] = new FireNodes { Event = all.AddLast(record), Source = source.AddLast(record) };
        }
        private void ForgetFireRecord(Record record)
        {
            if (!fireNodes.TryGetValue(record, out var nodes)) return;
            var all = nodes.Event.List; var source = nodes.Source.List;
            all.Remove(nodes.Event); source.Remove(nodes.Source); fireNodes.Remove(record);
            if (all.Count == 0) fireEventLists.Remove(record.EventId);
            if (source.Count == 0 && fireSourceLists.TryGetValue(record.EventId, out var sources))
            { sources.Remove(record.SourceId); if (sources.Count == 0) fireSourceLists.Remove(record.EventId); }
        }
        private bool ClearOneFire()
        {
            if (fireClearQueue.Count == 0) return false;
            var work = fireClearQueue.Peek(); var records = work.Records;
            if (records.Count == 0 || work.Remaining <= 0) { fireClearQueue.Dequeue(); fireClearPending.Remove(records); return true; }
            var record = records.First.Value;
            if (!ledger.Entities.TryGetValue(record.Id, out var current) || !ReferenceEquals(current, record)) { ForgetFireRecord(record); return true; }
            if (!CleanupMapMatches()) throw new InvalidOperationException("World changed before fire cleanup");
            // Scan the admission-sized bucket once, rotating live entries instead of
            // assuming generation order survives replay/reindex. Later old entries still run.
            if (LiveEmitter(record)) { var node = records.First; records.RemoveFirst(); records.AddLast(node); work.Remaining--; work.Captured = null; return true; }
            if (work.Captured != null && !ReferenceEquals(work.Captured.Record, record)) work.Captured = null;
            var captured = work.Captured ?? (work.Captured = CaptureCleanupRecord(record)); ValidateCleanupIdentity(captured);
            var entity = ResolveCleanupEntity(captured);
            if (entity != null)
            {
                if (!PrepareCombatCleanupTree(captured, false)) return true;
                if (!CleanupMapMatches() || !ledger.Entities.TryGetValue(record.Id, out current) || !ReferenceEquals(current, record) || !ReferenceEquals(ResolveCleanupEntity(captured), entity)) throw new InvalidOperationException("Fire cleanup context changed");
                ValidateCleanupIdentity(captured); entity.Kill();
                if (!CleanupMapMatches() || !entity.IsDestroyed) throw new InvalidOperationException("Fire cleanup native return changed");
            }
            if (RemoveCombatRecord(record.Id, record)) escorts.Remove(record.Id);
            work.Remaining--; work.Captured = null; return true;
        }
        // END COMBAT EVENT INDEXES
        private int MaintenanceIndexVersion() => 1;
        private string[] GetOwnedEventIds()
        {
            var ids = new HashSet<string>(eventEntityIds.Keys);
            ids.UnionWith(events.Keys); ids.UnionWith(eventNpcs.Keys); ids.UnionWith(cleanupPlans.Keys); return ids.ToArray();
        }
        // BEGIN COMBAT EXPIRY WORK
        private sealed class EntityDeadline { public double At; public ulong Id; public Record Record; public CleanupRecord Cleanup; }
        private sealed class HistoryDeadline { public double At; public long Order; public BaseEntity Entity; public Record Record; }
        private readonly SortedSet<EntityDeadline> entityDeadlines = new SortedSet<EntityDeadline>(Comparer<EntityDeadline>.Create((a, b) => { int order = a.At.CompareTo(b.At); return order != 0 ? order : a.Id.CompareTo(b.Id); }));
        private readonly Dictionary<ulong, EntityDeadline> entityDeadlineById = new Dictionary<ulong, EntityDeadline>();
        private readonly SortedSet<HistoryDeadline> historyDeadlines = new SortedSet<HistoryDeadline>(Comparer<HistoryDeadline>.Create((a, b) => { int order = a.At.CompareTo(b.At); return order != 0 ? order : a.Order.CompareTo(b.Order); }));
        private readonly Dictionary<BaseEntity, HistoryDeadline> historyDeadlineByEntity = new Dictionary<BaseEntity, HistoryDeadline>();
        private readonly Dictionary<Record, BaseEntity> historyEntities = new Dictionary<Record, BaseEntity>();
        private long historyDeadlineOrder;
        private bool expiryScheduled, expiryStopped;
        private int expiryFrame = -1;
        private double expiryMaxMs;
        private readonly System.Diagnostics.Stopwatch expiryClock = new System.Diagnostics.Stopwatch();
        private void ForgetEntityDeadline(ulong id)
        {
            if (!entityDeadlineById.TryGetValue(id, out var deadline)) return;
            entityDeadlines.Remove(deadline); entityDeadlineById.Remove(id);
        }
        private void IndexEntityDeadline(Record record)
        {
            ForgetEntityDeadline(record.Id);
            if (!(record.Expires > 0)) return;
            var deadline = new EntityDeadline { At = record.Expires, Id = record.Id, Record = record };
            entityDeadlineById[record.Id] = deadline; entityDeadlines.Add(deadline);
        }
        private void RememberHistory(BaseEntity entity, Record record)
        {
            ForgetHistoryDeadline(entity);
            if (history.TryGetValue(entity, out var previous)) historyEntities.Remove(previous);
            history[entity] = record; historyEntities[record] = entity;
        }
        private void ForgetHistoryDeadline(BaseEntity entity)
        {
            if (!historyDeadlineByEntity.TryGetValue(entity, out var deadline)) return;
            historyDeadlines.Remove(deadline); historyDeadlineByEntity.Remove(entity);
        }
        private void IndexHistoryDeadline(BaseEntity entity, Record record)
        {
            if (!history.TryGetValue(entity, out var current) || !ReferenceEquals(current, record) || !(record.LastSeen > 0)) return;
            ForgetHistoryDeadline(entity);
            var deadline = new HistoryDeadline { At = record.LastSeen + 90, Order = ++historyDeadlineOrder, Entity = entity, Record = record };
            historyDeadlineByEntity[entity] = deadline; historyDeadlines.Add(deadline);
        }
        private bool HasDueExpiry() => fireClearQueue.Count > 0 || entityDeadlines.Count > 0 && entityDeadlines.Min.At <= Now || historyDeadlines.Count > 0 && historyDeadlines.Min.At < Now;
        private void ScheduleExpiry()
        {
            if (expiryStopped || expiryScheduled || ledger == null || !HasDueExpiry()) return;
            expiryScheduled = true; timer.Once(0.02f, ExpireSlice);
        }
        private bool RemoveOneHistory()
        {
            if (historyDeadlines.Count == 0 || historyDeadlines.Min.At >= Now) return false;
            var deadline = historyDeadlines.Min; ForgetHistoryDeadline(deadline.Entity);
            if (history.TryGetValue(deadline.Entity, out var current) && ReferenceEquals(current, deadline.Record))
            {
                if (current.LastSeen > 0 && Now - current.LastSeen > 90) { history.Remove(deadline.Entity); historyEntities.Remove(current); }
                else IndexHistoryDeadline(deadline.Entity, current);
            }
            return true;
        }
        private void ExpireSlice()
        {
            expiryScheduled = false;
            if (expiryStopped || ledger == null) return;
            if (expiryFrame == Time.frameCount) { ScheduleExpiry(); return; }
            expiryFrame = Time.frameCount; expiryClock.Restart();
            try
            {
                int historyWork = 0;
                while (historyWork < 32 && expiryClock.Elapsed.TotalMilliseconds < 2 && RemoveOneHistory()) historyWork++;
                if (fireClearQueue.Count > 0 && expiryClock.Elapsed.TotalMilliseconds < 2 && RewardFrameBudget.TryTake(Time.frameCount)) ClearOneFire();
                else if (expiryClock.Elapsed.TotalMilliseconds < 2 && entityDeadlines.Count > 0 && entityDeadlines.Min.At <= Now && RewardFrameBudget.TryTake(Time.frameCount))
                {
                    var deadline = entityDeadlines.Min; ForgetEntityDeadline(deadline.Id);
                    if (ledger.Entities.TryGetValue(deadline.Id, out var record) && ReferenceEquals(record, deadline.Record))
                    {
                        if (record.Expires > 0 && record.Expires <= Now)
                        {
                            var captured = deadline.Cleanup ?? (deadline.Cleanup = CaptureCleanupRecord(record)); var entity = ResolveCleanupEntity(captured);
                            if (entity != null && !PrepareCombatCleanupTree(captured, false))
                            { entityDeadlineById[record.Id] = deadline; entityDeadlines.Add(deadline); }
                            else
                            {
                                if (entity != null) { RequireCombatCleanupRoot(captured); entity.Kill(); if (!CleanupMapMatches() || !entity.IsDestroyed) throw new InvalidOperationException("Combat expiry native return changed"); }
                                if (RemoveCombatRecord(record.Id, record) && !Transient(record)) Save(removed: record.Id);
                            }
                        }
                        else IndexEntityDeadline(record);
                    }
                }
                while (historyWork < 128 && expiryClock.Elapsed.TotalMilliseconds < 2 && RemoveOneHistory()) historyWork++;
            }
            catch (Exception ex) { healthy = false; expiryStopped = true; PrintError("Combat expiry stopped: " + ex.Message); }
            finally { expiryClock.Stop(); expiryMaxMs = Math.Max(expiryMaxMs, expiryClock.Elapsed.TotalMilliseconds); }
            ScheduleExpiry();
        }
        [ConsoleCommand("mobilecombat.perf")]
        private void ExpiryPerformance(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            arg.ReplyWith("entities=" + (ledger?.Entities.Count ?? 0) + " deadlines=" + entityDeadlines.Count +
                " retainedHistory=" + historyDeadlines.Count + " scheduled=" + expiryScheduled + " stopped=" + expiryStopped +
                " maxExpirySliceMs=" + expiryMaxMs.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                " cleanupPlans=" + cleanupPlans.Count + " cleanupQueued=" + cleanupOrder.Count + " cleanupSteps=" + cleanupSteps +
                " maxCleanupPrepareMs=" + cleanupPrepareMs.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                " maxCleanupSliceMs=" + cleanupSliceMs.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        }
        // END COMBAT EXPIRY WORK
        private bool IsReady() => healthy && initialized && patched && settings != null && settings.Enabled && harmony != null &&
            TruePVE != null && TruePVE.IsLoaded && PreventLooting != null && PreventLooting.IsLoaded && BetterLootingReady();
        private bool BetterLootingReady()
        { try { return BetterLoot != null && BetterLoot.IsLoaded && AccessTools.Field(BetterLoot.GetType(), "Initialized")?.GetValue(null) is bool b && b; } catch { return false; } }
        private Event Get(string id) => id != null && events.TryGetValue(id, out var e) ? e : null;
        private Event CurrentRecordEvent(Record record)
        {
            if (record == null) return null;
            var ev = Get(record.EventId);
            return ev != null && !ev.Closing && (record.RuntimeEventKey == null || ReferenceEquals(record.RuntimeEventKey, ev.RuntimeKey)) ? ev : null;
        }
        private BaseEntity Resolve(Record r)
        {
            var e = BaseNetworkable.serverEntities.Find(new NetworkableId(r.Id)) as BaseEntity;
            return e != null && e.OwnerID == r.Token && e.PrefabName == r.Prefab ? e : null;
        }
        private Record Find(BaseEntity e)
        {
            if (ReferenceEquals(e, null)) return null;
            if (history.TryGetValue(e, out var h) && (e == null || (e.OwnerID == h.Token && e.PrefabName == h.Prefab))) return h;
            if (e == null) return null;
            if (pending.TryGetValue(e, out var p)) return p;
            if (e.net != null && ledger != null && ledger.Entities.TryGetValue(e.net.ID.Value, out var r) && e.OwnerID == r.Token && e.PrefabName == r.Prefab) return r;
            return null;
        }
        private Record Source(BaseEntity e)
        {
            for (int i = 0; !ReferenceEquals(e, null) && i < 8; i++)
            {
                var r = Find(e); if (r != null) return r;
                if (npcs.TryGetValue(e, out var n)) return n.DamageSource;
                if (e == null || ReferenceEquals(e.creatorEntity, e)) break;
                e = e.creatorEntity;
            }
            return null;
        }
        private Record NewRecord(BaseEntity e, string id, string kind, Record source = null)
        {
            var ev = Get(id);
            var r = new Record { EventId = id, Kind = kind, Prefab = e.PrefabName,
                RuntimeEventKey = source?.RuntimeEventKey ?? ev?.RuntimeKey, FireEpoch = ev?.FireEpoch ?? 0,
                Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63),
                SourceId = source == null ? 0 : (source.SourceId != 0 ? source.SourceId : source.Id),
                Members = source != null && source.Members.Count > 0 ? source.Members.ToList() : ev?.Members.ToList() ?? new List<ulong>() };
            e.OwnerID = r.Token; e.enableSaving = !Transient(r); pending[e] = r;
            return r;
        }
        private void Attach(BaseEntity e, Record r)
        {
            if (e.net == null) throw new Exception("Entity has no network identity");
            r.Id = e.net.ID.Value; e.OwnerID = r.Token; TrackCombatRecord(r);
            RememberHistory(e, r); pending.Remove(e); IndexContainers(e); if (!Transient(r) && !Save(r)) throw new Exception("Entity ledger write failed");
        }
        private bool RegisterEvent(string id, Plugin owner, string tier, Vector3 center)
        {
            if (!IsReady() || string.IsNullOrEmpty(id) || owner == null || !owner.IsLoaded || events.ContainsKey(id) || cleanupPlans.ContainsKey(id)) return false;
            if (owner.Name != "ConvoyEvent" && owner.Name != "ArmoredTrainEvent") return false;
            events[id] = new Event { Id = id, Owner = owner, Tier = tier, Center = center }; return true;
        }
        private bool UpdateEvent(string id, Vector3 center, bool combat, ulong[] members)
        {
            var ev = Get(id); if (!IsReady() || ev == null || ev.Failed || ev.Closing) return false;
            if (ev.Complete) return true;
            var nextMembers = new HashSet<ulong>((members ?? new ulong[0]).Where(x => x.IsSteamId()));
            bool changed = !ev.Members.SetEquals(nextMembers);
            if (ev.Combat && !combat) ClearFire(id);
            if (!ev.Combat || !combat) ev.Center = center;
            ev.Combat = combat; ev.Members = nextMembers;
            if (combat) foreach (var bossId in ev.Bosses)
            {
                if (escorts.TryGetValue(bossId, out var escort) && ledger.Entities.TryGetValue(bossId, out var boss))
                { var ai = Resolve(boss)?.GetComponent<PatrolHelicopterAI>(); if (ai != null && !ai.IsDead) RestoreEscort(ai, escort); }
            }
            if (!changed) return true;
            var changedBosses = CombatRecords(id).Where(x => Boss(x) && !x.Dead && !x.Downed).ToArray();
            foreach (var r in changedBosses) r.Members = ev.Members.ToList();
            return SaveCombatRecords(changedBosses);
        }

        private bool RegisterNpc(string id, BaseEntity npc)
        {
            if (!IsReady() || Get(id) == null || Get(id).Closing || !(npc is ScientistNPC) || npc.net == null || npc.net.ID.Value == 0 || npc.IsDestroyed) return false;
            ForgetNpc(npc);
            if (npcById.TryGetValue(npc.net.ID.Value, out var previous)) ForgetNpc(previous.Entity);
            var source = new NpcSource { EventId = id, Id = npc.net.ID.Value, Entity = npc,
                DamageSource = new Record { EventId = id, Kind = "npc", SourceId = npc.net.ID.Value, Id = npc.net.ID.Value } };
            source.DamageSource.RuntimeEventKey = Get(id).RuntimeKey;
            npcs[npc] = source; npcById[source.Id] = source;
            if (!eventNpcs.TryGetValue(id, out var members)) eventNpcs[id] = members = new HashSet<BaseEntity>();
            members.Add(npc); return true;
        }
        private void ForgetNpc(BaseEntity npc)
        {
            if (ReferenceEquals(npc, null) || !npcs.TryGetValue(npc, out var source)) return;
            npcs.Remove(npc);
            if (eventNpcs.TryGetValue(source.EventId, out var members))
            { members.Remove(npc); if (members.Count == 0) eventNpcs.Remove(source.EventId); }
            if (npcById.TryGetValue(source.Id, out var indexed) && ReferenceEquals(indexed, source)) npcById.Remove(source.Id);
        }
        private BaseEntity SpawnTank(string id, Vector3 pos, Quaternion rot, BaseEntity parent)
        {
            var ev = Get(id); if (!IsReady() || ev == null || ev.Failed || ev.Complete || ev.Closing) return null;
            var tank = GameManager.server.CreateEntity(TankPrefab, pos, rot) as BradleyAPC;
            if (tank == null) return null;
            if (!SpawnEventCurrent(ev, tank)) { RejectUnspawnedEntity(tank); return null; }
            var r = NewRecord(tank, id, "tank");
            try
            {
                tank.ScientistSpawnCount = 0; tank.ScientistSpawns = new List<BradleyAPC.ScientistSpawnGroup>();
                tank.DoAI = false; tank.maxCratesToSpawn = 3;
                tank.Spawn(); if (!SpawnEventCurrent(ev, tank)) throw new InvalidOperationException("Event changed during tank spawn");
                if (r.Id == 0) Attach(tank, r);
                if (!SpawnEventCurrent(ev, tank)) throw new InvalidOperationException("Event changed during tank registration");
                tank.InitializeHealth(1000, 1000); tank.CancelInvoke(tank.BuildingCheck); tank.CancelInvoke(tank.UpdateTargetList);
                tank.CancelInvoke(tank.UpdateTargetVisibilities); tank.StopAllCoroutines();
                tank.myRigidBody.isKinematic = true;
                foreach (var wheel in tank.GetComponentsInChildren<WheelCollider>()) wheel.enabled = false;
                foreach (var trigger in tank.GetComponentsInChildren<TriggerHurtEx>())
                { trigger.damageEnabled = false; trigger.enabled = false; trigger.CancelInvoke(); foreach (var collider in trigger.GetComponents<Collider>()) if (collider.isTrigger) collider.enabled = false; }
                foreach (var trigger in tank.GetComponentsInChildren<TriggerHurtNotChild>())
                { trigger.enabled = false; trigger.CancelInvoke(); if (trigger.triggerCollider != null) trigger.triggerCollider.enabled = false; }
                if (parent != null) tank.SetParent(parent, true, true);
                if (!SpawnEventCurrent(ev, tank)) throw new InvalidOperationException("Event changed during tank initialization");
                ev.Bosses.Add(r.Id); return tank;
            }
            catch (Exception ex)
            {
                CleanupRejectedSpawn(tank, r);
                if (pending.TryGetValue(tank, out var waiting) && ReferenceEquals(waiting, r)) pending.Remove(tank);
                if (ReferenceEquals(Get(id), ev) && !ev.Closing) Fail(id, "Tank creation: " + ex.Message); return null;
            }
        }
        private BaseEntity SpawnHeli(string id, Vector3 pos)
        {
            var ev = Get(id); if (!IsReady() || ev == null || ev.Failed || ev.Complete || ev.Closing) return null;
            var heli = GameManager.server.CreateEntity(HeliPrefab, pos) as PatrolHelicopter;
            if (heli == null) return null;
            if (!SpawnEventCurrent(ev, heli)) { RejectUnspawnedEntity(heli); return null; }
            var r = NewRecord(heli, id, "heli");
            try
            {
                var ai = heli.GetComponent<PatrolHelicopterAI>();
                if (ai == null) throw new Exception("Helicopter AI missing");
                // ServerInit otherwise ignores CreateEntity(pos) and selects a random offshore spawn.
                ai.hasInterestZone = true; ai.interestZoneOrigin = ev.Center;
                heli.maxCratesToSpawn = 4; heli.Spawn(); if (!SpawnEventCurrent(ev, heli)) throw new InvalidOperationException("Event changed during helicopter spawn");
                if (r.Id == 0) Attach(heli, r);
                if (!SpawnEventCurrent(ev, heli)) throw new InvalidOperationException("Event changed during helicopter registration");
                InitializeEscortPosition(ev, r, heli, ai, pos);
                heli.InitializeHealth(10000, 10000);
                if (heli.weakspots == null || heli.weakspots.Length != 2) throw new Exception("Unexpected weakspot layout");
                for (int i = 0; i < heli.weakspots.Length; i++) heli.weakspots[i].health = heli.weakspots[i].maxHealth = i == 0 ? 750 : 375;
                if (!SpawnEventCurrent(ev, heli)) throw new InvalidOperationException("Event changed during helicopter initialization");
                ev.Bosses.Add(r.Id); TickEscort(ev, r, heli, ai); heli.SendNetworkUpdateImmediate();
                if (!SpawnEventCurrent(ev, heli)) throw new InvalidOperationException("Event changed during helicopter escort initialization"); return heli;
            }
            catch (Exception ex)
            {
                CleanupRejectedSpawn(heli, r);
                if (pending.TryGetValue(heli, out var waiting) && ReferenceEquals(waiting, r)) pending.Remove(heli);
                if (ReferenceEquals(Get(id), ev) && !ev.Closing) Fail(id, "Helicopter creation: " + ex.Message); return null;
            }
        }
        private bool SpawnEventCurrent(Event ev, BaseEntity entity) => !entity.IsDestroyed && IsReady() && ReferenceEquals(Get(ev.Id), ev) && !ev.Closing && !ev.Failed && !ev.Complete && CleanupMapMatches();
        private void RejectUnspawnedEntity(BaseEntity entity)
        {
            if (entity == null || entity.IsDestroyed || entity.OwnerID != 0 || !CleanupMapMatches()) return;
            DetachCleanupPlayers(entity);
            if (entity.OwnerID == 0 && CleanupMapMatches()) entity.Kill();
        }
        private void CleanupRejectedSpawn(BaseEntity entity, Record record)
        {
            if (entity == null || entity.IsDestroyed || entity.OwnerID != record.Token || entity.PrefabName != record.Prefab) return;
            DetachKeptRewards(entity, false); DetachCleanupPlayers(entity);
            if (!CleanupMapMatches() || entity.OwnerID != record.Token || entity.PrefabName != record.Prefab) throw new InvalidOperationException("Rejected spawn ownership changed during cleanup");
            entity.Kill();
            if (!entity.IsDestroyed) throw new InvalidOperationException("Rejected native spawn could not be removed");
        }
        private void InitializeEscortPosition(Event ev, Record record, PatrolHelicopter heli, PatrolHelicopterAI ai, Vector3 position)
        {
            // Called only during SpawnHeli, before the first escort tick. Never correct an existing flight.
            if (record.Kind != "heli" || record.EventId != ev.Id || escorts.ContainsKey(record.Id) || ai.IsDead)
                throw new InvalidOperationException("Only a newly registered escort may initialize its position");
            int slot = ev.Bosses.Count(id => ledger.Entities.TryGetValue(id, out var r) && r.Kind == "heli");
            position.y = Mathf.Max(position.y, ev.Center.y + settings.EscortHeight + (slot % 2) * 8f);
            heli.transform.position = position;
            HeliLastPosition.SetValue(ai, position);
            HeliLastMoveDirection.SetValue(ai, Vector3.zero); HeliPush.SetValue(ai, Vector3.zero);
            ai.moveSpeed = ai.throttleSpeed = ai.targetThrottleSpeed = 0f;
            ai.anim?.UpdateLastPosition();
        }
        private bool CanComplete(string id) { var e = Get(id); return IsReady() && e != null && !e.Failed && !e.Closing && e.Bosses.Count == 0; }
        private bool HasPendingBossDeath(string id) => ledger != null && CombatRecords(id).Any(x => x.Downed && !x.Dead);
        private bool CheckCrashTimeout(Record r)
        {
            if (r.Kind != "heli" || !Rules.CrashTimedOut(r.Downed, r.Dead, r.DownedAt, Now)) return false;
            Fail(r.EventId, "Helicopter native crash did not settle within 60 seconds"); return true;
        }
        private bool CompleteEvent(string id)
        {
            var e = Get(id); if (!CanComplete(id)) return false;
            if (e.Complete) return true;
            e.Complete = true; e.Combat = false; ClearFire(id);
            foreach (var r in CombatRecords(id).Where(Reward))
            {
                var entity = Resolve(r); var box = entity as LootContainer;
                r.Expires = Rules.ExtendedExpiry(r.Expires, Now, entity != null, box == null || (box.inventory != null && box.inventory.itemList.Count > 0));
            }
            return SaveCombatRecords(CombatRecords(id).Where(Reward));
        }
        // BEGIN COMBAT CLEANUP WORK
        private const int MaximumCleanupPlans = 64, MaximumCleanupRecords = 8192, MaximumCleanupNpcs = 1024;
        private sealed class CleanupRecord
        {
            public Record Record;
            public ulong Id, Token;
            public string EventId, Kind, Prefab;
            public BaseEntity Entity;
            public List<CombatCleanupNode> Tree;
            public HashSet<BaseEntity> Seen;
            public int TreeIndex, Restarts, Detaches;
        }
        private sealed class CombatCleanupNode
        {
            public BaseEntity Entity, Parent; public ulong Id, Token; public string Prefab;
            public int ChildCount, ChildIndex; public readonly List<BaseEntity> Children = new List<BaseEntity>();
        }
        private sealed class CleanupNpc { public NpcSource Source; public BaseEntity Entity; public ulong Id; public string EventId; }
        private sealed class CleanupPlan
        {
            public string Id;
            public Event Event;
            public bool Maintenance, Failed, Halted;
            public int RecordCursor, NpcCursor;
            public readonly List<CleanupRecord> Records = new List<CleanupRecord>();
            public readonly HashSet<Record> Seen = new HashSet<Record>();
            public readonly List<CleanupNpc> Npcs = new List<CleanupNpc>();
            public LinkedListNode<CleanupPlan> Node;
        }
        private readonly Dictionary<string, CleanupPlan> cleanupPlans = new Dictionary<string, CleanupPlan>();
        private readonly LinkedList<CleanupPlan> cleanupOrder = new LinkedList<CleanupPlan>();
        private int cleanupGeneration;
        private bool cleanupScheduled;
        private long cleanupSteps;
        private double cleanupPrepareMs, cleanupSliceMs;
        private int CleanupApiVersion() => 1;
        private bool CleanupMapMatches() => ledger != null && ledger.SaveIdentity == MapIdentity.Current(SaveRestore.SaveCreatedTime,
            unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
        private int EventCleanupStatus(string id) => id != null && cleanupPlans.TryGetValue(id, out var plan) ? plan.Failed ? -1 : 1 : Get(id)?.Closing == true ? -1 : 0;
        private void StopEventCleanups()
        { cleanupGeneration++; cleanupScheduled = false; cleanupOrder.Clear(); cleanupPlans.Clear(); }
        private void CancelEventCleanup(string id)
        {
            if (id == null || !cleanupPlans.TryGetValue(id, out var plan)) return;
            if (plan.Node != null) cleanupOrder.Remove(plan.Node);
            plan.Node = null; cleanupPlans.Remove(id);
        }
        private bool CurrentCleanup(CleanupPlan plan) => cleanupPlans.TryGetValue(plan.Id, out var current) && ReferenceEquals(plan, current);
        private void FailCleanup(CleanupPlan plan, string reason, bool halt)
        {
            plan.Failed = true; plan.Halted |= halt;
            if (plan.Halted && plan.Node != null) { cleanupOrder.Remove(plan.Node); plan.Node = null; }
            PrintError("Event cleanup " + plan.Id + " retained for maintenance: " + reason);
        }
        private void EnrollCleanupRecord(Record record)
        {
            if (!cleanupPlans.TryGetValue(record.EventId, out var plan) || plan.Halted || !plan.Seen.Add(record)) return;
            if (plan.Records.Count >= MaximumCleanupRecords) { FailCleanup(plan, "Record capacity exceeded", true); return; }
            plan.Records.Add(CaptureCleanupRecord(record));
            if (plan.Node == null) { plan.Node = cleanupOrder.AddLast(plan); ScheduleEventCleanup(); }
        }
        private CleanupRecord CaptureCleanupRecord(Record record)
        {
            if (!historyEntities.TryGetValue(record, out var entity)) entity = Resolve(record);
            return new CleanupRecord { Record = record, Id = record.Id, Token = record.Token, EventId = record.EventId,
                Kind = record.Kind, Prefab = record.Prefab, Entity = entity };
        }
        private static void ValidateCleanupIdentity(CleanupRecord captured)
        {
            var record = captured.Record;
            if (record.Id != captured.Id || record.Token != captured.Token || record.EventId != captured.EventId || record.Kind != captured.Kind || record.Prefab != captured.Prefab)
                throw new InvalidOperationException("Queued ownership identity changed");
        }
        private BaseEntity ResolveCleanupEntity(CleanupRecord captured)
        {
            var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(captured.Id)) as BaseEntity;
            if (entity != null && !entity.IsDestroyed)
            {
                if (!ReferenceEquals(entity, captured.Entity) || entity.OwnerID != captured.Token || entity.PrefabName != captured.Prefab)
                    throw new InvalidOperationException("Native ownership object or proof changed");
                return entity;
            }
            if (!ReferenceEquals(captured.Entity, null) && !captured.Entity.IsDestroyed) throw new InvalidOperationException("Live owned object no longer resolves");
            return null;
        }
        private CombatCleanupNode CaptureCombatCleanupNode(BaseEntity entity) => new CombatCleanupNode { Entity = entity, Parent = entity.GetParentEntity(), Id = entity.net == null ? 0 : entity.net.ID.Value,
            Token = entity.OwnerID, Prefab = entity.PrefabName, ChildCount = entity.children == null ? 0 : entity.children.Count };
        private void RequireCombatCleanupRoot(CleanupRecord captured)
        {
            if (!CleanupMapMatches() || !ledger.Entities.TryGetValue(captured.Id, out var current) || !ReferenceEquals(current, captured.Record)) throw new InvalidOperationException("Combat cleanup context changed");
            ValidateCleanupIdentity(captured); if (!ReferenceEquals(ResolveCleanupEntity(captured), captured.Entity)) throw new InvalidOperationException("Combat cleanup root changed");
        }
        private void RestartCombatCleanupTree(CleanupRecord captured)
        {
            if (++captured.Restarts > 32) throw new InvalidOperationException("Combat cleanup hierarchy keeps changing");
            captured.Tree.Clear(); captured.Seen.Clear(); captured.TreeIndex = 0;
        }
        private bool PrepareCombatCleanupTree(CleanupRecord captured, bool maintenance)
        {
            RequireCombatCleanupRoot(captured); var root = captured.Entity;
            if (captured.Tree == null)
            {
                if (root.children == null || root.children.Count == 0) return true;
                captured.Tree = new List<CombatCleanupNode>(); captured.Seen = new HashSet<BaseEntity>();
            }
            if (captured.Tree.Count == 0) { captured.Tree.Add(CaptureCombatCleanupNode(root)); captured.Seen.Add(root); return false; }
            if (captured.TreeIndex >= captured.Tree.Count)
            {
                // Bounded final comparison prevents same-count replacement before native recursion.
                foreach (var proof in captured.Tree)
                {
                    var e = proof.Entity;
                    if (e == null || e.IsDestroyed || !ReferenceEquals(e.GetParentEntity(), proof.Parent) || (e.children == null ? 0 : e.children.Count) != proof.ChildCount)
                    { RestartCombatCleanupTree(captured); return false; }
                    if (e.OwnerID != proof.Token || e.PrefabName != proof.Prefab || (e.net == null ? 0 : e.net.ID.Value) != proof.Id) throw new InvalidOperationException("Combat child identity changed");
                    for (int i = 0; i < proof.ChildCount; i++) if (!ReferenceEquals(e.children[i], proof.Children[i])) { RestartCombatCleanupTree(captured); return false; }
                }
                return true;
            }
            var node = captured.Tree[captured.TreeIndex]; var parent = node.Entity;
            if (parent == null || parent.IsDestroyed || !ReferenceEquals(parent.GetParentEntity(), node.Parent) || (parent.children == null ? 0 : parent.children.Count) != node.ChildCount)
            { RestartCombatCleanupTree(captured); return false; }
            if (node.ChildCount > 128) throw new InvalidOperationException("Combat native child limit exceeded");
            if (node.ChildIndex == node.ChildCount) { captured.TreeIndex++; return false; }
            var child = parent.children[node.ChildIndex++]; node.Children.Add(child);
            if (child == null || child.IsDestroyed || !ReferenceEquals(child.GetParentEntity(), parent)) { RestartCombatCleanupTree(captured); return false; }
            var claim = Find(child);
            // Registered children settle via their own captured record; detach before parent
            // Kill. Foreign loot/combat objects keep their original ownership and world pose.
            bool retained = claim != null || npcs.ContainsKey(child) || child is BasePlayer || child is LootableCorpse || child is DroppedItemContainer || child is StorageContainer || child is BaseCombatEntity || child.OwnerID != 0 && child.OwnerID != captured.Token;
            if (retained)
            {
                if (++captured.Detaches > 128) throw new InvalidOperationException("Combat retained subtree keeps changing");
                if (claim != null && (!ledger.Entities.TryGetValue(claim.Id, out var current) || !ReferenceEquals(current, claim) || child.net == null || child.net.ID.Value != claim.Id || child.OwnerID != claim.Token || child.PrefabName != claim.Prefab))
                    throw new InvalidOperationException("Combat child ownership changed");
                if (child is BasePlayer player && !player.IsNpc)
                { player.GetMounted()?.DismountPlayer(player, true); RequireCombatCleanupRoot(captured); if (player.isMounted) throw new InvalidOperationException("Combat rider dismount failed"); }
                child.SetParent(null, true); RequireCombatCleanupRoot(captured);
                if (child.IsDestroyed || child.GetParentEntity() != null) throw new InvalidOperationException("Combat retained child did not detach");
                captured.Tree.Clear(); captured.Seen.Clear(); captured.TreeIndex = 0; return false;
            }
            if (captured.Tree.Count >= 128 || !captured.Seen.Add(child)) throw new InvalidOperationException("Combat native subtree limit/cycle");
            captured.Tree.Add(CaptureCombatCleanupNode(child)); return false;
        }
        private static void DetachCleanupPlayers(BaseEntity root)
        {
            foreach (var player in root.GetComponentsInChildren<BasePlayer>(true))
            {
                if (player == null || player.IsNpc) continue;
                var position = player.transform.position; player.GetMounted()?.DismountPlayer(player, true);
                if (player.isMounted) throw new InvalidOperationException("Player dismount failed");
                player.SetParent(null, true);
                if (player.isMounted || player.GetParentEntity() != null) throw new InvalidOperationException("Player detachment failed");
            }
            foreach (var player in root.GetComponentsInChildren<BasePlayer>(true))
                if (player != null && !player.IsNpc) throw new InvalidOperationException("Player entered cleanup subtree during detachment");
        }
        private void DetachKeptRewards(BaseEntity root, bool maintenance)
        {
            foreach (var entity in root.GetComponentsInChildren<BaseEntity>(true))
            {
                if (entity == null || ReferenceEquals(entity, root)) continue;
                var record = Find(entity);
                if (record == null && (entity is LootableCorpse || entity is DroppedItemContainer))
                { entity.SetParent(null, true); if (entity.IsDestroyed || entity.GetParentEntity() != null) throw new InvalidOperationException("Foreign corpse detachment failed"); continue; }
                if (maintenance || record == null || !Rules.KeepOnEnd(false, Reward(record), record.Expires, Now) || entity.net == null || entity.net.ID.Value != record.Id ||
                    entity.OwnerID != record.Token || entity.PrefabName != record.Prefab || !ledger.Entities.TryGetValue(record.Id, out var current) || !ReferenceEquals(current, record)) continue;
                entity.SetParent(null, true);
                if (entity.GetParentEntity() != null) throw new InvalidOperationException("Retained reward detachment failed");
            }
        }
        private bool QueueEventCleanup(string id, bool maintenance)
        {
            if (string.IsNullOrEmpty(id) || ledger == null || !initialized) return false;
            if (cleanupPlans.TryGetValue(id, out var existing))
            {
                if (maintenance && !existing.Maintenance) { existing.Maintenance = true; existing.RecordCursor = 0; }
                return !existing.Halted;
            }
            var ev = Get(id);
            if (ev != null) { ev.Closing = true; ev.Combat = false; }
            if (cleanupPlans.Count >= MaximumCleanupPlans) return false;
            var plan = new CleanupPlan { Id = id, Event = ev, Maintenance = maintenance };
            cleanupPlans.Add(id, plan);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (!CleanupMapMatches()) throw new InvalidOperationException("World identity changed");
                if (eventEntityIds.TryGetValue(id, out var ids) && ids.Count > MaximumCleanupRecords ||
                    eventNpcs.TryGetValue(id, out var npcsForEvent) && npcsForEvent.Count > MaximumCleanupNpcs)
                    throw new InvalidOperationException("Current event metadata capacity exceeded");
                foreach (var record in CombatRecords(id)) { plan.Seen.Add(record); plan.Records.Add(CaptureCleanupRecord(record)); }
                if (eventNpcs.TryGetValue(id, out var members)) foreach (var entity in members)
                    if (npcs.TryGetValue(entity, out var npc) && npc.EventId == id) plan.Npcs.Add(new CleanupNpc { Source = npc, Entity = entity, Id = npc.Id, EventId = npc.EventId });
                plan.Node = cleanupOrder.AddLast(plan); ScheduleEventCleanup(); return true;
            }
            catch (Exception ex) { FailCleanup(plan, ex.Message, true); return false; }
            finally { cleanupPrepareMs = Math.Max(cleanupPrepareMs, clock.Elapsed.TotalMilliseconds); }
        }
        private void ScheduleEventCleanup()
        {
            if (cleanupScheduled || cleanupOrder.Count == 0) return;
            cleanupScheduled = true; int generation = cleanupGeneration;
            timer.Once(.02f, () => EventCleanupSlice(generation));
        }
        private bool ProcessCleanupRecord(CleanupPlan plan, CleanupRecord captured)
        {
            var record = captured.Record;
            if (!ledger.Entities.TryGetValue(captured.Id, out var current) || !ReferenceEquals(record, current)) return true;
            ValidateCleanupIdentity(captured);
            if (Rules.KeepOnEnd(plan.Maintenance, Reward(record), record.Expires, Now)) return true;
            var entity = ResolveCleanupEntity(captured);
            if (entity != null)
            {
                if (!PrepareCombatCleanupTree(captured, plan.Maintenance)) return false;
                if (!CurrentCleanup(plan) || plan.Halted) return true;
                if (!CleanupMapMatches()) throw new InvalidOperationException("World identity changed while detaching players");
                if (!ledger.Entities.TryGetValue(captured.Id, out current) || !ReferenceEquals(record, current)) return true;
                ValidateCleanupIdentity(captured);
                if (!ReferenceEquals(ResolveCleanupEntity(captured), entity)) throw new InvalidOperationException("Native ownership changed while detaching players");
                entity.Kill(); if (!entity.IsDestroyed) throw new InvalidOperationException("Native cleanup did not destroy entity");
                if (!CurrentCleanup(plan)) return true;
                if (!CleanupMapMatches()) throw new InvalidOperationException("World identity changed during native cleanup");
            }
            record.LastSeen = Now;
            if (historyEntities.TryGetValue(record, out var former)) IndexHistoryDeadline(former, record);
            if (RemoveCombatRecord(record.Id, record)) { escorts.Remove(record.Id); if (!Transient(record)) Save(removed: record.Id); }
            return true;
        }
        private void EventCleanupSlice(int generation)
        {
            if (generation != cleanupGeneration) return;
            cleanupScheduled = false;
            if (cleanupOrder.Count == 0) return;
            var plan = cleanupOrder.First.Value;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (!CleanupMapMatches()) { healthy = false; FailCleanup(plan, "World identity changed before cleanup", true); return; }
                if (!RewardFrameBudget.TryTake(Time.frameCount)) return;
                bool wasCleaning = cleaning; bool removalOwner = BeginCombatRemovals(); cleaning = true;
                try
                {
                    cleanupSteps++;
                    if (plan.RecordCursor < plan.Records.Count)
                    {
                        if (ProcessCleanupRecord(plan, plan.Records[plan.RecordCursor])) plan.RecordCursor++;
                    }
                    else if (plan.NpcCursor < plan.Npcs.Count)
                    {
                        var captured = plan.Npcs[plan.NpcCursor++]; var source = captured.Source;
                        if (source.Id != captured.Id || source.Entity != captured.Entity || source.EventId != captured.EventId) throw new InvalidOperationException("Queued NPC identity changed");
                        if (npcs.TryGetValue(captured.Entity, out var current) && ReferenceEquals(source, current)) ForgetNpc(captured.Entity);
                    }
                }
                finally { cleaning = wasCleaning; EndCombatRemovals(removalOwner); }
                if (!CurrentCleanup(plan)) return; // Native hooks may synchronously EndEvent and register a replacement.
                if (combatStorageFailed && !plan.Failed) FailCleanup(plan, "Storage failed; continuing physical stop without overwriting evidence", false);
                if (plan.Halted) return;
                if (plan.RecordCursor >= plan.Records.Count && plan.NpcCursor >= plan.Npcs.Count)
                {
                    if (plan.Node != null) cleanupOrder.Remove(plan.Node); plan.Node = null;
                    if (!plan.Failed)
                    {
                        if (events.TryGetValue(plan.Id, out var ev) && ReferenceEquals(ev, plan.Event)) events.Remove(plan.Id);
                        cleanupPlans.Remove(plan.Id);
                    }
                }
                else if (plan.Node != null) { cleanupOrder.Remove(plan.Node); plan.Node = cleanupOrder.AddLast(plan); }
            }
            catch (Exception ex) { healthy = false; if (CurrentCleanup(plan)) FailCleanup(plan, ex.Message, true); }
            finally { cleanupSliceMs = Math.Max(cleanupSliceMs, clock.Elapsed.TotalMilliseconds); ScheduleEventCleanup(); }
        }
        // END COMBAT CLEANUP WORK
        private bool EndEvent(string id, bool maintenance)
        {
            CancelEventCleanup(id);
            if (ledger == null || !CleanupMapMatches()) return false;
            var ownedNpcs = eventNpcs.TryGetValue(id, out var oldNpcs) ? oldNpcs.Select(n => npcs.TryGetValue(n, out var source) ? source : null).Where(n => n != null).ToArray() : new NpcSource[0];
            events.Remove(id);
            bool removalOwner = BeginCombatRemovals();
            bool wasCleaning = cleaning; cleaning = true;
            try
            {
                foreach (var r in CombatRecords(id).ToArray())
                {
                    if (!ledger.Entities.TryGetValue(r.Id, out var current) || !ReferenceEquals(current, r)) continue;
                    if (Rules.KeepOnEnd(maintenance, Reward(r), r.Expires, Now)) continue;
                    var captured = CaptureCleanupRecord(r); var entity = ResolveCleanupEntity(captured);
                    if (entity != null)
                    {
                        DetachKeptRewards(entity, maintenance); DetachCleanupPlayers(entity); if (!CleanupMapMatches()) return false;
                        if (!ledger.Entities.TryGetValue(captured.Id, out current) || !ReferenceEquals(current, r)) continue;
                        ValidateCleanupIdentity(captured); if (!ReferenceEquals(ResolveCleanupEntity(captured), entity)) return false;
                        entity.Kill(); if (!entity.IsDestroyed || !CleanupMapMatches()) return false;
                    }
                    r.LastSeen = Now; if (historyEntities.TryGetValue(r, out var formerEntity)) IndexHistoryDeadline(formerEntity, r);
                    if (RemoveCombatRecord(r.Id, r)) { escorts.Remove(r.Id); if (!Transient(r)) Save(removed: r.Id); }
                }
                foreach (var source in ownedNpcs) if (npcs.TryGetValue(source.Entity, out var current) && ReferenceEquals(source, current)) ForgetNpc(source.Entity);
            }
            catch (Exception ex) { healthy = false; PrintError("Synchronous cleanup retained " + id + ": " + ex.Message); return false; }
            finally { cleaning = wasCleaning; EndCombatRemovals(removalOwner); }
            return !combatStorageFailed;
        }
        private bool DrainCombatMaintenance()
        {
            bool complete = true;
            foreach (string id in GetOwnedEventIds())
                try { if (!EndEvent(id, true)) complete = false; }
                catch (Exception ex) { complete = false; PrintError("Combat maintenance retained " + id + ": " + ex.Message); }
            return complete && ledger != null && ledger.Entities.Count == 0;
        }
        private bool OwnsEntity(BaseEntity entity) => Find(entity) != null;
        private bool IsSpawningRewards() => deathScope != null;
        private bool OwnsDamage(HitInfo info)
        { var r = Source(info?.Initiator); return r != null && (r.Kind != "npc" || fireScope?.EventId == r.EventId); }
        private bool Fighter(Event ev, BasePlayer p) => ev != null && Rules.Member(IsReady() && ev.Combat && !ev.Failed && !ev.Complete, Real(p), p != null && ev.Members.Contains(p.userID), p == null ? float.MaxValue : Vector3.Distance(p.transform.position, ev.Center));
        private void Fail(string id, string reason)
        {
            var e = Get(id); if (e == null || e.Failed) return;
            e.Failed = true; PrintError(id + ": " + reason);
            e.Owner?.Call("OnMobileCombatFailure", id, reason);
            // Owner failure callbacks may already have requested the shared cleanup plan.
            // Never replace that plan with a synchronous native teardown.
            if (ReferenceEquals(Get(id), e) && !QueueEventCleanup(id, false))
            { healthy = false; PrintError(id + ": failed combat cleanup retained for maintenance"); }
        }
        private void ClearFire(string id, ulong sourceId = 0)
        {
            LinkedList<Record> records = null;
            if (sourceId == 0) { var ev = Get(id); if (ev != null) ev.FireEpoch++; fireEventLists.TryGetValue(id, out records); }
            else if (fireSourceLists.TryGetValue(id, out var sources)) sources.TryGetValue(sourceId, out records);
            if (records != null && records.Count > 0)
            {
                if (records.Count > MaximumCleanupRecords) { healthy = false; PrintError("Fire cleanup bucket exceeds capacity; protection retained"); return; }
                if (fireClearPending.TryGetValue(records, out var existing)) existing.Remaining = Math.Max(existing.Remaining, records.Count);
                else { var work = new FireClearWork { Records = records, Remaining = records.Count }; fireClearPending.Add(records, work); fireClearQueue.Enqueue(work); }
            }
            ScheduleExpiry();
        }
        private bool LiveEmitter(Record source)
        {
            var ev = Get(source.EventId);
            if (ev == null || ev.Closing || source.RuntimeEventKey != null && !ReferenceEquals(source.RuntimeEventKey, ev.RuntimeKey)) return false;
            if (Transient(source) && (source.Expires > 0 && source.Expires <= Now || source.FireEpoch != ev.FireEpoch)) return false;
            ulong id = source.SourceId != 0 ? source.SourceId : source.Id;
            if (ledger.Entities.TryGetValue(id, out var boss) && Boss(boss)) return boss.EventId == source.EventId && !boss.Dead && !boss.Downed && Resolve(boss) != null;
            return ev != null && npcById.TryGetValue(id, out var emitter) && emitter.EventId == source.EventId &&
                emitter.Entity is ScientistNPC npc && !npc.IsDestroyed && npc.net != null && npc.net.ID.Value == id && !npc.IsDead() && Within(npc.transform.position, ev.Center, 150);
        }
        private void Tick()
        {
            if (ledger == null) return;
            foreach (var ev in events.Values.ToArray())
            {
                if (ev.Closing) continue;
                if (!IsReady() || ev.Owner == null || !ev.Owner.IsLoaded) { Fail(ev.Id, "Combat dependency unavailable"); continue; }
                foreach (var id in ev.Bosses.ToArray())
                {
                    if (!ledger.Entities.TryGetValue(id, out var r)) { Fail(ev.Id, "Boss identity absent"); break; }
                    if (CheckCrashTimeout(r)) break;
                    var entity = Resolve(r); if (entity == null) { Fail(ev.Id, "Boss disappeared without defeat"); break; }
                    if (entity is BradleyAPC tank)
                    {
                        tank.targetList.Clear();
                        foreach (var p in ev.Members.Select(BasePlayer.FindByID).Where(x => Fighter(ev, x) && tank.VisibilityTest(x)).OrderBy(x => Vector3.Distance(x.transform.position, tank.transform.position)))
                        { var target = new BradleyAPC.TargetInfo(); target.Setup(p, Time.time); tank.targetList.Add(target); }
                    }
                    else if (entity is PatrolHelicopter heli)
                    {
                        var ai = heli.GetComponent<PatrolHelicopterAI>(); if (ai == null || ai.IsDead) continue;
                        HeliSpawnTime.SetValue(ai, Time.realtimeSinceStartup);
                        for (int i = ai._targetList.Count - 1; i >= 0; i--) if (!Fighter(ev, ai._targetList[i].ply)) HeliRemoveTarget.Invoke(ai, new object[] { i });
                        TickEscort(ev, r, heli, ai);
                    }
                }
            }
            ScheduleExpiry();
        }

        private object Damage(BaseEntity victim, HitInfo hit)
        {
            if (victim == null || hit == null) return null;
            var target = Find(victim);
            if (target != null)
            {
                if (Boss(target))
                {
                    var ev = CurrentRecordEvent(target);
                    if (target.Dead || ev == null || ev.Failed || ev.Closing) return false;
                    var p = hit.InitiatorPlayer ?? (ReferenceEquals(victim, hurtHeli) ? hurtPlayer : null);
                    if (victim is PatrolHelicopter h && h.GetComponent<PatrolHelicopterAI>() != null && h.GetComponent<PatrolHelicopterAI>().IsDead && ReferenceEquals(victim, hurtHeli)) return true;
                    if (ev != null && !ev.Combat && Rules.Claim(Real(p), p == null ? float.MaxValue : Vector3.Distance(p.transform.position, ev.Center), p == null ? float.MaxValue : Vector3.Distance(p.transform.position, victim.transform.position)) && ReferenceEquals(hit.Initiator, p))
                        ev.Owner.Call("TryClaimMobileEvent", ev.Id, p, victim, hit);
                    return Fighter(ev, p) && (ReferenceEquals(hit.Initiator, p) || ReferenceEquals(victim, hurtHeli));
                }
                if (target.Kind == "debris") return IsReady() && target.Expires > Now && Real(hit.InitiatorPlayer) && ReferenceEquals(hit.Initiator, hit.InitiatorPlayer) && hit.WeaponPrefab is BaseMelee && target.Members.Contains(hit.InitiatorPlayer.userID);
                return false;
            }
            var source = Source(hit.Initiator); if (source == null || (source.Kind == "npc" && fireScope?.EventId != source.EventId)) return null;
            if (Reward(source) || source.Kind == "marker") return false;
            if (source.Kind == "npc" && !LiveEmitter(source)) return false;
            if ((source.Kind == "fire" || source.Kind == "projectile") && !LiveEmitter(source)) return false;
            var e = CurrentRecordEvent(source);
            if (victim is BasePlayer player) return Fighter(e, player);
            return e != null && IsReady() && e.Combat && !e.Failed && victim is BaseVehicle && victim.OwnerID != 0 && e.Members.Contains(victim.OwnerID) && Within(victim.transform.position, e.Center, 150);
        }
        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit) => Damage(victim, hit);
        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (!(Damage(victim, hit) is bool result) || result) return null;
            hit.damageTypes.Clear(); hit.DidHit = false; hit.DoHitEffects = false; return true;
        }
        private object CanHelicopterTarget(PatrolHelicopterAI ai, BasePlayer player) => Find(ai?.helicopterBase) is Record r && r.Kind == "heli" && !Fighter(CurrentRecordEvent(r), player) ? (object)false : null;
        private object CanHelicopterStrafeTarget(PatrolHelicopterAI ai, BasePlayer player) => CanHelicopterTarget(ai, player);
        private object OnHelicopterTarget(HelicopterTurret turret, BasePlayer player)
        {
            if (turret == null || ledger == null) return null;
            var ai = turret._heliAI;
            var r = Find(ai?.helicopterBase);
            return r != null && r.Kind == "heli" && ai != null &&
                (ReferenceEquals(ai.leftGun, turret) || ReferenceEquals(ai.rightGun, turret)) && !Fighter(CurrentRecordEvent(r), player) ? (object)true : null;
        }

        private void OnEntityDeath(ScientistNPC npc, HitInfo hit)
        { if (npcs.TryGetValue(npc, out var n) && !cleanupPlans.ContainsKey(n.EventId) && Get(n.EventId)?.Closing != true) ClearFire(n.EventId, n.Id); }
        private void OnEntityKill(BaseNetworkable n)
        {
            var e = n as BaseEntity; ForgetContainers(e); if (e == null) return;
            if (npcs.TryGetValue(e, out var npc)) { if (!cleanupPlans.ContainsKey(npc.EventId) && Get(npc.EventId)?.Closing != true) ClearFire(npc.EventId, npc.Id); ForgetNpc(e); }
            var r = Find(e); if (r == null) return;
            r.LastSeen = Now; IndexHistoryDeadline(e, r); pending.Remove(e); bool wasTracked = RemoveCombatRecord(r.Id, r);
            if (wasTracked) escorts.Remove(r.Id);
            var affected = Get(r.EventId);
            if (wasTracked && !cleaning && Boss(r) && !r.Dead && affected != null && !affected.Closing && (r.RuntimeEventKey == null || ReferenceEquals(r.RuntimeEventKey, affected.RuntimeKey)))
                NextTick(() => { if (ReferenceEquals(Get(r.EventId), affected) && !affected.Closing) Fail(r.EventId, "Boss removed without native death"); });
            if (initialized && wasTracked && !Transient(r)) Save(removed: r.Id);
        }
        private void OnEntitySpawned(BaseEntity entity)
        {
            if (entity == null || ledger == null) return;
            try
            {
                if (pending.TryGetValue(entity, out var p)) { Attach(entity, p); return; }
                if (deathScope != null)
                {
                    string kind = entity is LootContainer ? "box" : entity is HelicopterDebris ? "debris" : entity is FireBall ? "fire" : entity is MapMarker ? "marker" : null;
                    if (kind != null)
                    {
                        var r = NewRecord(entity, deathScope.EventId, kind, deathScope); r.Expires = Now + (kind == "fire" ? 1 : 1200);
                        if (entity is FireBall) entity.creatorEntity = entity;
                        Attach(entity, r);
                        if (entity is LootContainer crate)
                        { crate.minSecondsBetweenRefresh = 0; crate.maxSecondsBetweenRefresh = 0; crate.CancelInvoke(crate.SpawnLoot); r.Filled = crate.inventory != null && crate.inventory.itemList.Count > 0; }
                        return;
                    }
                }
                Record source = entity is FireBall && fireScope != null ? fireScope : entity is TimedExplosive && rocketScope != null ? rocketScope : Source(entity.creatorEntity);
                if (source == null || (!(entity is FireBall) && !(entity is TimedExplosive))) return;
                var generated = NewRecord(entity, source.EventId, entity is FireBall ? "fire" : "projectile", source);
                bool liveSource = LiveEmitter(source);
                generated.Expires = liveSource ? Now + (entity is FireBall ? settings.FireLifetime : 30f) : Now;
                Attach(entity, generated); entity.creatorEntity = entity;
                if (entity is FireBall fire) { fire.canMerge = false; fire.ignoreNPC = true; }
                if ((!liveSource || !LiveEmitter(generated)) && (!cleanupPlans.TryGetValue(generated.EventId, out var cleanup) || cleanup.Halted))
                {
                    generated.Expires = Now; IndexEntityDeadline(generated); ScheduleExpiry();
                }
            }
            catch (Exception ex)
            {
                var origin = deathScope ?? fireScope ?? rocketScope ?? Source(entity.creatorEntity); var affected = CurrentRecordEvent(origin);
                if (affected != null) NextTick(() => { if (ReferenceEquals(CurrentRecordEvent(origin), affected)) Fail(affected.Id, "Spawn registration: " + ex.Message); });
            }
        }
        private void FinalizeDeath(Record r)
        {
            var ev = CurrentRecordEvent(r); if (ev == null || ev.Failed) return;
            ClearFire(r.EventId, r.Id);
            if (!ReferenceEquals(CurrentRecordEvent(r), ev)) return;
            var rewards = CombatRecords(r.EventId).Where(x => x.SourceId == r.Id && Reward(x)).ToArray();
            var boxes = rewards.Where(x => x.Kind == "box").ToArray();
            if (boxes.Length != (r.Kind == "tank" ? 3 : 4) || boxes.Any(x => !x.Filled)) { Fail(r.EventId, "Native boss reward count/fill failed"); return; }
            foreach (var reward in rewards)
            {
                var entity = Resolve(reward);
                if (entity is LockedByEntCrate box) { var fire = box.lockingEnt; box.SetLockingEnt(null); if (fire != null && Find(fire) != null) fire.Kill(); }
                if (entity is HelicopterDebris debris) { debris.CancelInvoke(debris.RemoveMe); debris.OnCooledDown(); }
                if (!ReferenceEquals(CurrentRecordEvent(r), ev)) return;
            }
            ev.Bosses.Remove(r.Id);
            if (!SaveCombatRecords(rewards)) { Fail(r.EventId, "Boss reward ownership could not be committed"); return; }
            ev.Owner.Call("OnMobileBossDefeated", ev.Id, r.Id);
        }
        private object LootDecision(BasePlayer p, BaseEntity e)
        {
            var r = Find(e); if (r == null) return null;
            return r.Kind == "box" && r.Filled && r.Expires > Now && IsReady() && Real(p) && r.Members.Contains(p.userID) ? null : (object)false;
        }
        private object CanLootEntity(BasePlayer p, StorageContainer box) => Find(box) == null ? null : LootDecision(p, box);
        private object CanPickupEntity(BasePlayer p, BaseEntity e) => Find(e) != null ? (object)false : null;
        private object CanMountEntity(BasePlayer p, BaseMountable m) => Find(m?.GetParentEntity()) != null ? (object)false : null;
        private object CanLootSpawn(LootContainer box) => Find(box)?.Filled == true ? (object)false : null;
        private object ShouldBLPopulate_Container(ulong id) => ledger != null && ledger.Entities.TryGetValue(id, out var r) && r.Kind == "box" && r.Filled ? (object)false : null;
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
        private Record Container(ItemContainer container)
        {
            var owner = ContainerEntity(container);
            var record = Find(owner);
            return record != null && record.Kind == "box" && owner is LootContainer box && ReferenceEquals(box.inventory, container) ? record : null;
        }
        private bool Transfer(Item item, ItemContainer destination)
        {
            var source = Container(item?.parent); var target = Container(destination);
            if (source == null && target == null) return true;
            if (target != null) return ReferenceEquals(item?.parent, destination); // Native initial fill precedes registration; no later deposits.
            // Backpack contents are nested below the backpack item and have no direct playerOwner.
            // Rust's owner traversal reaches the wearer while keeping world and other entity containers distinct.
            var player = destination?.GetEntityOwner() as BasePlayer;
            return source != null && IsReady() && Real(player) && source.Expires > Now && source.Members.Contains(player.userID);
        }
        private bool InstallPatches()
        {
            try
            {
                if (PreventLooting == null || TankTarget == null || HeliSpawnTime == null || HeliLastPosition == null || HeliLastMoveDirection == null || HeliPush == null || HeliRemoveTarget == null || HeliClearTargets == null) throw new Exception("Required integration missing");
                harmony = new Harmony(PatchId);
                Patch(AccessTools.Method(PreventLooting.GetType(), "xCanLootEntity", new[] { typeof(BasePlayer), typeof(BaseEntity) }), nameof(LootPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC), "OnAttacked", new[] { typeof(HitInfo) }), nameof(TankAttackPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC), "Hurt", new[] { typeof(HitInfo) }), nameof(TankAttackPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC), "FixedUpdate"), nameof(TankTickPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC), "TrySpawnScientists"), nameof(TankNoSpawn));
                Patch(AccessTools.Method(typeof(BradleyAPC), "BuildingCheck"), nameof(TankNoSpawn));
                Patch(AccessTools.Method(typeof(BradleyAPC), "OnDied", new[] { typeof(HitInfo) }), nameof(DeathPrefix), nameof(DeathFinalizer));
                Patch(AccessTools.Method(typeof(PatrolHelicopter), "OnDied", new[] { typeof(HitInfo) }), nameof(DeathPrefix), nameof(DeathFinalizer));
                Patch(AccessTools.Method(typeof(PatrolHelicopter), "Hurt", new[] { typeof(HitInfo) }), nameof(HeliHurtPrefix), nameof(HeliHurtFinalizer));
                Patch(AccessTools.Method(typeof(PatrolHelicopterAI), "FireRocket", new[] { typeof(Vector3) }), nameof(RocketPrefix), nameof(RocketFinalizer));
                Patch(AccessTools.Method(typeof(PatrolHelicopterAI), "SetTargetDestination", new[] { typeof(Vector3), typeof(float), typeof(float) }), nameof(DestinationPrefix));
                Patch(AccessTools.Method(typeof(PatrolHelicopterAI), "State_Orbit_Think", new[] { typeof(float) }), nameof(EscortOrbitPrefix));
                Patch(AccessTools.Method(typeof(PatrolHelicopterAI), "GetCloseMonument", new[] { typeof(float) }), nameof(CrashMonumentPrefix));
                Patch(AccessTools.Method(typeof(FlameExplosive), "FlameExplode", new[] { typeof(Vector3) }), nameof(FirePrefix), nameof(FireFinalizer));
                Patch(AccessTools.Method(typeof(FireBall), "TryToSpread", Type.EmptyTypes), nameof(FirePrefix), nameof(FireFinalizer));
                Patch(AccessTools.Method(typeof(HumanNPC), "Hurt", new[] { typeof(HitInfo) }), nameof(NpcHurtPrefix));
                Patch(AccessTools.Method(typeof(HelicopterDebris), "OnAttacked", new[] { typeof(HitInfo) }), nameof(DebrisPrefix));
                Patch(AccessTools.Method(typeof(FlameThrower), "FlameTick", Type.EmptyTypes), nameof(FlameTickPrefix), nameof(FireFinalizer));
                Patch(AccessTools.Method(typeof(LootContainer), "SpawnLoot", Type.EmptyTypes), nameof(LootSpawnPrefix));
                var moves = typeof(Item).GetMethods().Where(x => x.Name == "MoveToContainer").ToArray();
                if (moves.Length != 1) throw new Exception("Ambiguous item transfer");
                Patch(moves[0], nameof(MovePrefix)); return true;
            }
            catch (Exception ex) { PrintError("Protection patches unavailable: " + ex); harmony?.UnpatchAll(PatchId); harmony = null; return false; }
        }
        private void Patch(MethodInfo method, string prefix, string finalizer = null)
        {
            if (method == null) throw new MissingMethodException(prefix);
            harmony.Patch(method, new HarmonyMethod(typeof(MobileEventCombat), prefix), finalizer: finalizer == null ? null : new HarmonyMethod(typeof(MobileEventCombat), finalizer));
        }
        private static bool LootPrefix(BasePlayer __0, BaseEntity __1, ref object __result)
        { if (instance?.Find(__1) == null) return true; __result = instance.LootDecision(__0, __1); return false; }
        private static bool MovePrefix(Item __instance, ItemContainer __0, ref bool __result)
        { if (instance == null || instance.Transfer(__instance, __0)) return true; __result = false; return false; }
        private static bool LootSpawnPrefix(LootContainer __instance) => instance?.Find(__instance)?.Filled != true;
        private static bool DebrisPrefix(HelicopterDebris __instance, HitInfo __0)
        { return instance?.Find(__instance) == null || instance.Damage(__instance, __0) is bool allowed && allowed; }
        private static bool TankAttackPrefix(BradleyAPC __instance, HitInfo __0)
        {
            if (instance?.Find(__instance)?.Kind != "tank") return true;
            // Claim before native armour scaling / downstream PVE hooks. A failed owner deployment
            // leaves Combat false, so neither native health loss nor retaliatory target registration runs.
            return instance.IsReady() && instance.Damage(__instance, __0) is bool allowed && allowed;
        }
        private static bool TankNoSpawn(BradleyAPC __instance) => instance?.Find(__instance) == null;
        private static bool TankTickPrefix(BradleyAPC __instance)
        {
            var r = instance?.Find(__instance); if (r == null) return true;
            var ev = instance.Get(r.EventId);
            __instance.targetList.RemoveAll(x => !(x.entity is BasePlayer p) || !instance.Fighter(ev, p));
            TankTarget.SetValue(__instance, __instance.targetList.Count > 0 ? __instance.targetList[0].entity as BaseCombatEntity : null);
            __instance.DoWeaponAiming();
            if (ev != null && ev.Combat && !r.Dead && instance.IsReady()) __instance.DoWeapons();
            return false; // Suppress native pathing, healing, wheel forces and deployment; LateUpdate still aims turrets.
        }
        private sealed class DeathState { public Record Previous, Current; }
        private static bool DeathPrefix(BaseEntity __instance, out DeathState __state)
        {
            __state = new DeathState { Previous = deathScope };
            var r = instance?.Find(__instance); if (!Boss(r)) { deathScope = null; return true; }
            if (r.Dead || instance.cleaning || instance.CurrentRecordEvent(r) == null) return false;
            r.Dead = true;
            if (!instance.Save(r)) { instance.Fail(r.EventId, "Boss death intent could not be committed"); return false; }
            __state.Current = r; deathScope = r; return true;
        }
        private static void DeathFinalizer(DeathState __state, Exception __exception)
        {
            if (__state == null) return; deathScope = __state.Previous;
            if (__state.Current == null || instance == null) return;
            if (instance.CurrentRecordEvent(__state.Current) == null) return;
            if (__exception != null) instance.Fail(__state.Current.EventId, "Native boss settlement exception");
            else instance.FinalizeDeath(__state.Current);
        }
        private sealed class HurtState { public PatrolHelicopter Heli; public BasePlayer Player; }
        private static bool HeliHurtPrefix(PatrolHelicopter __instance, HitInfo __0, out HurtState __state)
        {
            __state = new HurtState { Heli = hurtHeli, Player = hurtPlayer };
            if (instance?.Find(__instance)?.Kind != "heli") return true;
            var p = __0?.InitiatorPlayer ?? (ReferenceEquals(hurtHeli, __instance) ? hurtPlayer : null);
            hurtHeli = __instance; hurtPlayer = p;
            return !(instance.Damage(__instance, __0) is bool allowed) || allowed;
        }
        private static void HeliHurtFinalizer(HurtState __state)
        {
            if (instance != null && hurtHeli != null && hurtHeli.GetComponent<PatrolHelicopterAI>()?.IsDead == true)
            {
                var r = instance.Find(hurtHeli);
                if (r != null && !r.Downed && instance.CurrentRecordEvent(r) != null) { r.Downed = true; r.DownedAt = Now; instance.ClearFire(r.EventId, r.Id); if (!instance.Save(r)) instance.Fail(r.EventId, "Helicopter downing could not be committed"); }
            }
            if (__state != null) { hurtHeli = __state.Heli; hurtPlayer = __state.Player; }
        }
        private static bool RocketPrefix(PatrolHelicopterAI __instance, out Record __state)
        { __state = rocketScope; rocketScope = instance?.Find(__instance.helicopterBase); return rocketScope == null || instance.Get(rocketScope.EventId) is Event ev && !ev.Closing && (rocketScope.RuntimeEventKey == null || ReferenceEquals(rocketScope.RuntimeEventKey, ev.RuntimeKey)); }
        private static void RocketFinalizer(Record __state) { rocketScope = __state; }
        private static bool FirePrefix(BaseEntity __instance, out Record __state)
        { __state = fireScope; fireScope = instance?.Source(__instance); return fireScope == null || instance.Get(fireScope.EventId) is Event ev && !ev.Closing && (fireScope.RuntimeEventKey == null || ReferenceEquals(fireScope.RuntimeEventKey, ev.RuntimeKey)); }
        private static void FireFinalizer(Record __state) { fireScope = __state; }
        private static void DestinationPrefix(PatrolHelicopterAI __instance, ref Vector3 __0)
        {
            var r = instance?.Find(__instance.helicopterBase); var e = r == null ? null : instance.Get(r.EventId); if (e == null) return;
            if (__instance.IsDead || r.Downed) return;
            if (!e.Combat && instance.escorts.TryGetValue(r.Id, out var escort) && escort.Controlled) { __0 = escort.Target; return; }
            var offset = __0 - e.Center; offset.y = 0;
            if (offset.sqrMagnitude > 200 * 200) __0 = e.Center + Vector3.up * instance.settings.EscortHeight;
        }
        private static bool EscortOrbitPrefix(PatrolHelicopterAI __instance)
        {
            var r = instance?.Find(__instance.helicopterBase); var e = r == null ? null : instance.Get(r.EventId);
            return e == null || e.Combat || __instance.IsDead || r.Downed || !instance.escorts.TryGetValue(r.Id, out var escort) || !escort.Controlled;
        }
        private static bool CrashMonumentPrefix(PatrolHelicopterAI __instance, ref MonumentInfo __result)
        {
            if (instance?.Find(__instance.helicopterBase)?.Kind != "heli") return true;
            __result = null; return false; // Only this escort crashes locally; never mutate the global monument_crash setting.
        }
        private static void NpcHurtPrefix(HumanNPC __instance, HitInfo __0)
        { if (instance != null && instance.npcs.ContainsKey(__instance) && __instance.isMounted && __0 != null) __0.damageTypes.ScaleAll(10f); }
        private static bool FlameTickPrefix(FlameThrower __instance, out Record __state)
        {
            __state = fireScope; fireScope = null;
            var npc = __instance.GetOwnerPlayer();
            if (instance == null || npc == null || !instance.npcs.TryGetValue(npc, out var n)) return true;
            var e = instance.Get(n.EventId);
            if (instance.IsReady() && e != null && e.Combat && !e.Failed && !e.Closing && !npc.IsDead() && Within(npc.transform.position, e.Center, 150)) { fireScope = instance.Source(npc); return true; }
            __instance.SetFlameState(false); return false;
        }
        // A missing/reloaded dependency may recover; a storage fault must remain closed.
        private void RestoreProtection()
        {
            if (!initialized || !healthy || TruePVE == null || !TruePVE.IsLoaded ||
                PreventLooting == null || !PreventLooting.IsLoaded || BetterLoot == null || !BetterLoot.IsLoaded) return;
            patched = false;
            harmony?.UnpatchAll(PatchId);
            patched = InstallPatches();
        }
        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin?.Name != "TruePVE" && plugin?.Name != "PreventLooting" && plugin?.Name != "BetterLoot") return;
            NextTick(RestoreProtection);
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            foreach (var e in events.Values.ToArray()) if (plugin == e.Owner) EndEvent(e.Id, true);
            if (plugin == TruePVE || plugin == PreventLooting || plugin == BetterLoot)
            {
                patched = false;
                foreach (var e in events.Values.ToArray())
                {
                    try { e.Owner?.Call("OnMobileCombatFailure", e.Id, "Combat protection dependency unloaded"); } catch (Exception ex) { PrintError(ex.Message); }
                    EndEvent(e.Id, true);
                }
                if (initialized && ledger != null)
                {
                    bool removalOwner = BeginCombatRemovals();
                    try
                    {
                        if (DrainCombatMaintenance() && healthy) Save(force: true);
                    }
                    finally { EndCombatRemovals(removalOwner); }
                }
            }
        }
        private void Unload()
        {
            StopEventCleanups();
            expiryStopped = true; expiryScheduled = false;
            healthy = false; cleaning = true;
            try
            {
                foreach (var e in events.Values.ToArray())
                {
                    try { e.Owner?.Call("OnMobileCombatFailure", e.Id, "Combat component unloaded"); } catch (Exception ex) { PrintError(ex.Message); }
                    EndEvent(e.Id, true);
                }
                if (initialized && ledger != null)
                {
                    bool removalOwner = BeginCombatRemovals();
                    try { if (DrainCombatMaintenance()) Save(force: true); }
                    finally { EndCombatRemovals(removalOwner); }
                }
            }
            finally
            {
                try { harmony?.UnpatchAll(PatchId); }
                finally { npcs.Clear(); npcById.Clear(); eventNpcs.Clear(); history.Clear(); historyEntities.Clear(); historyDeadlines.Clear(); historyDeadlineByEntity.Clear(); pending.Clear(); escorts.Clear(); containerOwners.Clear(); entityContainers.Clear(); instance = null; }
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
