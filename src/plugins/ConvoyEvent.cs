using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("ConvoyEvent", "PVE Server", "0.4.4")]
    [Description("Independent road convoy prototype; automatic scheduling defaults off; requires in-game acceptance.")]
    public class ConvoyEvent : RustPlugin
    {
        [PluginReference] private Plugin TruePVE, PreventLooting, BetterLoot, MobileEventCombat, MobileEventRewards;
        private const string DataFile = "ConvoyEvent/ledger", PatchId = "pve.convoyevent";
        private const string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
        private const string MilitaryPrefab = "assets/bundled/prefabs/radtown/crate_normal.prefab";
        private const string HeavyNpcPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
        private const string NpcPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
        private static ConvoyEvent instance;
        private Plugin lootComponent;
        private FieldInfo lootInitializedField;
        private RecordJournal convoyJournal;
        private readonly Dictionary<ulong, Record> dirtyRecords = new Dictionary<ulong, Record>();
        private readonly Dictionary<string, object> dirtyCombatEvents = new Dictionary<string, object>();
        private string ConvoyPath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, DataFile + ".json");
        private static Record corpseDrop, npcDeathScope;
        private sealed class NpcCorpseContext
        {
            public Record Record;
            public NPCPlayer Npc;
            public ItemContainer Main,Wear,Belt;
            public NPCPlayerCorpse Corpse;
        }
        private static NpcCorpseContext npcCorpseContext;
        private static NPCPlayerCorpse npcTransferCorpse;

        private Settings settings;
        private Ledger ledger;
        private Harmony harmony;
        private bool healthy, patched, cleaning, spawning;
        private readonly Dictionary<BaseEntity, Record> pending = new Dictionary<BaseEntity, Record>();
        private readonly Dictionary<ulong, BaseEntity> live = new Dictionary<ulong, BaseEntity>();
        private readonly Dictionary<ItemContainer, BaseEntity> containerOwners = new Dictionary<ItemContainer, BaseEntity>();
        private readonly Dictionary<BaseEntity, HashSet<ItemContainer>> entityContainers = new Dictionary<BaseEntity, HashSet<ItemContainer>>();
        private PathInterpolator road;
        private double lastTick, nextDismountAttempt, nextReturnAttempt;
        private bool boardingRecovery;
        private static readonly FieldInfo FailedCoverStatus = AccessTools.Field(typeof(ScientistBrain.TakeCoverState), "status");
        private readonly Dictionary<ulong, double> nextCoverRecovery = new Dictionary<ulong, double>();
        private double nextCoverScan, nextCoverRecoveryLog;
        private int coverRecoveryCount;
        private string coverRecoveryStatus;
        private GameObject combatZoneRoot;
        private AIInformationZone combatZone;
        private readonly Dictionary<ScientistNPC, float> previousRoamLimits = new Dictionary<ScientistNPC, float>();
        private readonly Dictionary<ScientistNPC, AIInformationZone> previousInfoZones = new Dictionary<ScientistNPC, AIInformationZone>();
        private sealed class GuardPost
        {
            public Vector3 Home, Landing, LastSeenPosition;
            public BasePlayer Target;
            public double SeenAt, NextCorrection, ReturnSince, NextReturnAttempt, NextRecovery;
            public bool Returning, Recovered, SafeHomeException, Visible;
            public float OldListen, OldCachedListen;
        }
        private readonly Dictionary<ScientistNPC, GuardPost> guardPosts = new Dictionary<ScientistNPC, GuardPost>();
        private static readonly FieldInfo DesignContainers = AccessTools.Field(typeof(AIDesign), "stateContainers");
        private static readonly FieldInfo CurrentContainer = AccessTools.Field(typeof(BaseAIBrain), "currentStateContainerID");
        private static readonly FieldInfo CachedListen = AccessTools.Field(typeof(AIBrainSenses), "listenRange");
        private string boardingEvent, boardingStatus;
        private double nextBoardingWarning;
        private string dismountStatus = "not checked";
        private double nextDismountReport;
        private float distance, startDistance;
        private int travelDirection = 1;
        private BaseEntity blockingEntity;
        private Collider blockingCollider;
        private readonly Dictionary<BaseEntity, PushState> pushes = new Dictionary<BaseEntity, PushState>();
        private sealed class PushState { public Vector3 Origin, LastPosition, PulsePosition; public double NextPulse, ProtectedUntil; public int Attempts; public float ObservedTravel; public bool SafetyRejected; }
        private const float SideClearance = 3f;
        private BaseEntity waitingPassTarget;
        private double waitingPassSince;
        private sealed class ObstacleWait { public double Since,LastSeen; public bool Connected; }
        private readonly Dictionary<BaseEntity,ObstacleWait> obstacleWaits=new Dictionary<BaseEntity,ObstacleWait>();
        private void PruneObstacleWaits()
        {
            foreach(var pair in obstacleWaits.ToArray())
                if(pair.Key==null || pair.Key.IsDestroyed || pair.Key is BasePlayer player && (player.IsDead() || player.IsConnected!=pair.Value.Connected) ||
                    Now-pair.Value.LastSeen>2 || Vector3.Distance(pair.Key.transform.position,center)>Math.Max(100,(Current?.Cars.Count??3)*12+30))obstacleWaits.Remove(pair.Key);
        }
        private double ObserveObstacleWait(BaseEntity target)
        {
            PruneObstacleWaits();
            if(!obstacleWaits.TryGetValue(target,out var wait))
            {
                if(obstacleWaits.Count>=16)return 0;
                wait=new ObstacleWait{Since=Now,LastSeen=Now,Connected=target is BasePlayer player && player.IsConnected};obstacleWaits.Add(target,wait);
            }
            wait.LastSeen=Now;return Now-wait.Since;
        }
        private readonly List<PassState> passes = new List<PassState>();
        private readonly Dictionary<string, CollisionPair> collisionPairs = new Dictionary<string, CollisionPair>();
        private sealed class PassState
        {
            public BaseEntity Target;
            public Collider FixedCollider;
            public bool Fixed,Immediate;
            public int RefreshedFrame = -1;
            public float StartDistance;
            public readonly HashSet<BaseEntity> Members = new HashSet<BaseEntity>();
            public readonly HashSet<string> Pairs = new HashSet<string>();
        }
        private sealed class CollisionPair
        {
            public Collider Own, Other;
            public TriggerBase TargetTrigger;
            public bool OriginalIgnored;
            public readonly HashSet<PassState> Users = new HashSet<PassState>();
        }
        private Vector3 center;
        private double blockedSince, nextMarkerUpdate, nextCombatSync;
        private readonly Dictionary<ulong, Vector3> carOrigins = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, Vector3> carObservedPositions = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, float> carTravelled = new Dictionary<ulong, float>();
        private readonly Dictionary<BaseEntity, Record> npcHistory = new Dictionary<BaseEntity, Record>();
        public enum Phase { Preparing, Patrol, Battle, Returning, Settling, Looting }
        public sealed class Run
        {
            public string Id = Guid.NewGuid().ToString("N");
            public string Tier = "normal";
            public int ExpectedNpcs = 8;
            public List<ulong> Bosses = new List<ulong>();
            public HashSet<ulong> DefeatedBosses = new HashSet<ulong>();
            public Dictionary<ulong, ulong> NpcCar = new Dictionary<ulong, ulong>();
            public Dictionary<ulong, int> NpcSlot = new Dictionary<ulong, int>();
            public bool RareGranted;
            public Phase Phase = Phase.Preparing;
            public HashSet<ulong> Members = new HashSet<ulong>();
            public HashSet<ulong> Defeated = new HashSet<ulong>();
            public List<ulong> MilitaryBoxes = new List<ulong>();
            public List<ulong> Npcs = new List<ulong>(), Cars = new List<ulong>(), Boxes = new List<ulong>();
            public double PatrolSeconds, AbsentSince, LootUntil, ReturnUntil, PrepareUntil;
        }
        public static class Rules
        {
            // Rust.Global's native vehicle world-collision query mask excludes logical Prevent Building volumes.
            public const int VehicleObstacleMask = Rust.Layers.Server.VehicleCollision;
            public const int DynamicObstacleMask = VehicleObstacleMask | Rust.Layers.Mask.Player_Server | Rust.Layers.Mask.AI | Rust.Layers.Mask.Vehicle_Detailed;
            public static T PreferExisting<T>(IEnumerable<T> candidates, T preferred) where T : class => candidates.FirstOrDefault(x => ReferenceEquals(x, preferred)) ?? candidates.FirstOrDefault();
            public static Dictionary<string,int> DefaultTierWeights() => new Dictionary<string,int> { {"normal",50},{"elite",30},{"heavy",15},{"hell",5} };
            public static void ValidateTierWeights(IDictionary<string,int> weights)
            {
                var keys = new[] { "normal", "elite", "heavy", "hell" };
                if (weights == null || weights.Any(p => !keys.Contains(p.Key) || p.Value < 0) || !weights.Any(p => p.Value > 0))
                    throw new ArgumentException("AutomaticTierWeights requires known tier keys, nonnegative integer weights and at least one positive weight");
            }
            public static bool TierEnabled(IDictionary<string,int> weights, string tier)
                => tier != null && weights != null && weights.TryGetValue(tier,out var weight) && weight > 0;
            public static string WeightedTier(IDictionary<string,int> weights, double unit)
            {
                ValidateTierWeights(weights);
                if (double.IsNaN(unit) || double.IsInfinity(unit)) throw new ArgumentException("Invalid tier roll");
                double total = weights.Values.Sum(w => (double)w), pick = Math.Max(0,Math.Min(1,unit)) * total;
                string last = null;
                foreach (var key in new[] { "normal", "elite", "heavy", "hell" })
                {
                    if (!TierEnabled(weights,key)) continue;
                    last = key; pick -= weights[key]; if (pick < 0) return key;
                }
                return last;
            }
            public static string DrawTier(int roll) => roll < 50 ? "normal" : roll < 80 ? "elite" : roll < 95 ? "heavy" : "hell";
            public static bool MayPass(Phase phase, bool sameTarget, double elapsed) => phase == Phase.Patrol && sameTarget && elapsed >= 8;
            public static bool MayPush(int attempts, double now, double nextPulse, float displacement) => attempts < 4 && now >= nextPulse && displacement < 3;
            public static float MotionDelta(float delta) => Math.Max(0, Math.Min(0.25f, delta));
            // 0 waits, 1 may board, -1 aborts; the controller never enters Patrol before all eight navigators exist.
            public static float CarDistance(float head, int direction, int index) => head - direction * index * 12;
            public static float Advance(float head, int direction, float speed, float delta) => head + direction * speed * delta;
            public static bool CorridorFits(float length, float head, int direction, int cars = 3) => (direction == 1 || direction == -1) &&
                Math.Min(head - direction * ((cars - 1) * 12), head + direction * 600) >= 10 && Math.Max(head - direction * ((cars - 1) * 12), head + direction * 600) <= length - 10;
            public static IEnumerable<float> CorridorSamples(float head, int direction, int cars = 3)
            { for (int offset = -(cars - 1) * 12; offset <= 600; offset += 8) yield return head + direction * offset; }
            public static bool RoadEnd(float head, int direction, float length) => direction > 0 ? head >= length - 10 : head <= 10;
            public static int Preparation(int living, int navigators, double now, double deadline, int expected = 8) => living != expected || now >= deadline ? -1 : navigators == expected ? 1 : 0;
            public static string HeavyWeapon(int index) => index % 4 < 2 ? "lmg.m249" : index % 4 == 2 ? "flamethrower" : "shotgun.spas12";
            public static IEnumerable<int> DismountOffsets() { foreach (int x in new[] { 4, 6, 8 }) foreach (int sign in new[] { -1, 1 }) foreach (int z in new[] { 0, -3, 3 }) yield return x * sign * 100 + z; }
            public static IEnumerable<int> TeleportOffsets() { foreach (int x in new[] { 12, 18, 24 }) foreach (int sign in new[] { -1, 1 }) foreach (int z in new[] { 0, -6, 6, -12, 12 }) yield return x * sign * 100 + z; }
            public static bool SafeDismount(float zoneDistance, float carDistance, float heightDelta, float groundNormal, bool teleport = false) => zoneDistance <= 140 && carDistance <= (teleport ? 30 : 12) && Math.Abs(heightDelta) <= 1 && groundNormal >= 0.8f;
            public static IEnumerable<int> TacticalOffsets()
            { for (int x = -120; x <= 120; x += 20) for (int z = -120; z <= 120; z += 20) if (x * x + z * z <= 130 * 130) yield return x * 1000 + z; }
            public static bool TacticalPointAllowed(float distance, float slope, float groundDelta, bool water, bool occupied)
                => distance <= 138 && slope >= 0.8f && Math.Abs(groundDelta) <= 1 && !water && !occupied;
            public static bool GuardInZone(float distance) => distance <= 150;
            public static bool SameEvent(string captured, string current, bool cleaning) => !cleaning && captured != null && captured == current;
            public static bool DeploymentComplete(int expected, int planned, int applied) => expected == planned && expected == applied;
            public static bool AllowDeposit(bool sameContainer, bool playerActor, bool nativeCreation) => sameContainer || !playerActor && nativeCreation;
            public static double AnnounceAt(double scheduled, double now) => Math.Max(scheduled, now + 300);
            public static bool CanNavigate(Phase phase) => phase == Phase.Battle || phase == Phase.Returning;
            public static bool Claim(Run r, IEnumerable<ulong> members)
            {
                if (r == null || r.Phase != Phase.Patrol || r.Npcs.Count != r.ExpectedNpcs || r.Defeated.Count >= r.ExpectedNpcs && r.Bosses.All(x => r.DefeatedBosses.Contains(x))) return false;
                r.Members = new HashSet<ulong>(members); if (r.Members.Count == 0) return false;
                r.Phase = Phase.Battle; r.AbsentSince = 0; return true;
            }
            public static bool Defeat(Run r, ulong id, double now)
            {
                if (r == null || r.Phase != Phase.Battle || !r.Npcs.Contains(id) || !r.Defeated.Add(id)) return false;

                return true;
            }
            public static bool BeginSettlement(Run r, bool bossComplete)
            {
                if (r == null || r.Phase != Phase.Battle || r.Npcs.Count != r.ExpectedNpcs || r.Defeated.Count != r.ExpectedNpcs || !bossComplete) return false;
                r.Phase = Phase.Settling; return true;
            }
            public static bool OpenRewards(Run r, double now)
            {
                if (r == null || r.Phase != Phase.Settling || !r.RareGranted) return false;
                r.Phase = Phase.Looting; r.LootUntil = now + 1200; return true;
            }
            public static bool Release(Run r, double now, bool present, bool pendingBossDeath = false)
            {
                if (r == null || r.Phase != Phase.Battle) return false;
                if (present) { r.AbsentSince = 0; return false; }
                if (r.AbsentSince == 0) r.AbsentSince = now;
                if (now - r.AbsentSince < 300 || pendingBossDeath) return false;
                r.Members.Clear(); r.Phase = Phase.Returning; r.ReturnUntil = now + 60; r.AbsentSince = 0; return true;
            }
        }
        public sealed class TierSpec
        {
            public string Key, Name;
            public string[] Vehicles;
            public int[] Regular, Heavy;
            public int Boxes, Tanks, Helis;
            public int Npcs => Regular.Sum() + Heavy.Sum();
        }
        public static readonly TierSpec[] Tiers = {
            new TierSpec { Key="normal", Name="普通", Vehicles=new[]{"bike","bike","transport","escort"}, Regular=new[]{1,1,2,4}, Heavy=new[]{0,0,0,0}, Boxes=2 },
            new TierSpec { Key="elite", Name="精英", Vehicles=new[]{"sidecar","sidecar","vendor","escort","escort"}, Regular=new[]{2,2,2,1,1}, Heavy=new[]{0,0,0,2,2}, Boxes=3 },
            new TierSpec { Key="heavy", Name="重装", Vehicles=new[]{"sidecar","sidecar","transport","tank","vendor","escort","escort"}, Regular=new[]{2,2,2,0,2,1,1}, Heavy=new[]{0,0,2,0,0,3,3}, Boxes=4, Tanks=1, Helis=1 },
            new TierSpec { Key="hell", Name="地狱", Vehicles=new[]{"sidecar","sidecar","transport","tank","vendor","escort","tank","escort","escort"}, Regular=new[]{2,2,3,0,2,1,0,1,1}, Heavy=new[]{0,0,3,0,0,3,0,3,3}, Boxes=6, Tanks=2, Helis=2 }
        };
        private TierSpec CurrentTier => Tiers.First(t => t.Key == Current.Tier);
        public sealed class Record
        {
            public ulong Id, Token;
            public string Event, Prefab, Kind;
            public bool Dead, Populated, Filled;
            public bool HasCargoMount;
            public ulong CargoParent;
            [JsonConverter(typeof(CargoJson))] public Vector3 CargoLocalPosition;
            [JsonConverter(typeof(CargoJson))] public Quaternion CargoLocalRotation;
            public List<ulong> Members = new List<ulong>();
        }
        public sealed class Ledger
        {
            public int Version = 1;
            public string SaveIdentity;
            public string Epoch;
            public long Sequence;
            public Run Current;
            public Dictionary<string, double> CombatEvents = new Dictionary<string, double>();
            public Dictionary<ulong, Record> Entities = new Dictionary<ulong, Record>();
            public double NextStart;
            public string NextTier = "normal";
            public bool Announced;
            public string LastEndReason, LastEndMovement, LastBlockReason;
            public double LastEndTime;
        }
        private sealed class ConvoyState
        {
            [JsonProperty(Required = Required.AllowNull)] public Run Current;
            [JsonProperty(Required = Required.Always)] public double NextStart, LastEndTime;
            [JsonProperty(Required = Required.Always)] public string NextTier;
            [JsonProperty(Required = Required.Always)] public bool Announced;
            [JsonProperty(Required = Required.AllowNull)] public string LastEndReason, LastEndMovement, LastBlockReason;
        }
        // Local reuse of the train/MeteorShower finite-coordinate format; no Unity computed properties.
        private sealed class CargoJson : JsonConverter
        {
            public override bool CanConvert(Type type) => type == typeof(Vector3) || type == typeof(Quaternion);
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                Vector3 v; Quaternion q = default(Quaternion); bool rotation = value is Quaternion;
                if (rotation) { q = (Quaternion)value; v = new Vector3(q.x, q.y, q.z); } else v = (Vector3)value;
                writer.WriteStartObject(); writer.WritePropertyName("x"); writer.WriteValue(v.x); writer.WritePropertyName("y"); writer.WriteValue(v.y);
                writer.WritePropertyName("z"); writer.WriteValue(v.z); if (rotation) { writer.WritePropertyName("w"); writer.WriteValue(q.w); } writer.WriteEndObject();
            }
            public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer)
            {
                var obj = Newtonsoft.Json.Linq.JObject.Load(reader); float x = (float)obj["x"], y = (float)obj["y"], z = (float)obj["z"];
                if (!FiniteConvoy(x) || !FiniteConvoy(y) || !FiniteConvoy(z)) throw new JsonSerializationException("Invalid cargo coordinate");
                if (type == typeof(Vector3)) return new Vector3(x, y, z);
                float w = (float)obj["w"]; if (!FiniteConvoy(w)) throw new JsonSerializationException("Invalid cargo rotation"); return new Quaternion(x, y, z, w);
            }
        }
        public sealed class Settings
        {
            public bool AutomaticScheduling = false;
            [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
            public Dictionary<string,int> AutomaticTierWeights = Rules.DefaultTierWeights();
            public float SpeedMetresPerSecond = 4;
        }
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private double Now => DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1)).TotalSeconds;
        private Run Current => ledger?.Current;
        private void Init()
        {
            instance = this;
            try { settings = Config.ReadObject<Settings>(); if (settings == null || settings.SpeedMetresPerSecond < 1 || settings.SpeedMetresPerSecond > 6) throw new Exception("Invalid config"); Rules.ValidateTierWeights(settings.AutomaticTierWeights); }
            catch (Exception ex) { PrintError(ex.Message); settings = new Settings(); }
            try { ledger = System.IO.File.Exists(ConvoyPath) ? JsonConvert.DeserializeObject<Ledger>(System.IO.File.ReadAllText(ConvoyPath)) : new Ledger(); OpenConvoyJournal(); RebuildConvoyViews(); healthy = true; }
            catch (Exception ex) { ledger = null; healthy = false; PrintError("Ledger unreadable; fail closed: " + ex.Message); }
        }
        private bool Save()
        {
            if (!healthy || convoyJournal == null) return false;
            try
            {
                var state = ConvoyMetadata(); ValidateConvoyState(state);
                string stateJson = JsonConvert.SerializeObject(state);
                if (dirtyRecords.Count == 0 && dirtyCombatEvents.Count == 0 && committedConvoyState == stateJson) return true;
                var values = new Dictionary<string, object> { ["state"] = state };
                foreach (var pair in dirtyRecords)
                {
                    if (pair.Value != null)
                    {
                        ValidateConvoyRecord(pair.Key, pair.Value);
                        if (!ledger.Entities.TryGetValue(pair.Key, out var current) || !ReferenceEquals(current, pair.Value)) throw new Exception("Replaced convoy record");
                    }
                    else if (ledger.Entities.ContainsKey(pair.Key)) throw new Exception("Convoy tombstone still has current record");
                    values.Add(pair.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), pair.Value);
                }
                foreach (var pair in dirtyCombatEvents) values.Add("e:" + pair.Key, pair.Value);
                convoyJournal.Append(values); committedConvoyState = stateJson; dirtyRecords.Clear(); dirtyCombatEvents.Clear(); return true;
            }
            catch (Exception ex) { healthy = false; PrintError("Storage failure: " + ex.Message); return false; }
        }
        private void MarkConvoyRecord(Record record)
        { if (record != null && record.Id != 0 && ledger.Entities.TryGetValue(record.Id, out var current) && ReferenceEquals(current, record)) dirtyRecords[record.Id] = record; }
        private void RemoveConvoyRecord(ulong id, Record expected)
        { if (ledger.Entities.TryGetValue(id, out var current) && ReferenceEquals(current, expected)) { UnindexConvoyRecord(current); ledger.Entities.Remove(id); dirtyRecords[id] = null; } }
        // BEGIN CONVOY EVENT VIEWS -- local reuse of ArmoredTrainEvent/DomeEvent's exact event view.
        private string committedConvoyState;
        private sealed class CombatEventDeadline { public string Id; public double At; }
        private readonly SortedSet<CombatEventDeadline> combatEventDeadlines = new SortedSet<CombatEventDeadline>(Comparer<CombatEventDeadline>.Create((a, b) => { int c = a.At.CompareTo(b.At); return c != 0 ? c : StringComparer.Ordinal.Compare(a.Id, b.Id); }));
        private readonly Dictionary<string, CombatEventDeadline> combatEventDeadlineById = new Dictionary<string, CombatEventDeadline>();
        private void IndexCombatEventDeadline(string id, double? at)
        {
            if (combatEventDeadlineById.TryGetValue(id, out var old)) { combatEventDeadlines.Remove(old); combatEventDeadlineById.Remove(id); }
            if (!at.HasValue) return;
            var entry = new CombatEventDeadline { Id = id, At = at.Value }; combatEventDeadlineById[id] = entry; combatEventDeadlines.Add(entry);
        }
        private readonly Dictionary<string, HashSet<ulong>> convoyEventRecords = new Dictionary<string, HashSet<ulong>>();
        private readonly Dictionary<string, HashSet<ulong>> convoyActiveRecords = new Dictionary<string, HashSet<ulong>>();
        private readonly HashSet<ulong> convoyBodies = new HashSet<ulong>();
        private readonly HashSet<ulong> pendingMarkerUpdates = new HashSet<ulong>();
        private void UnindexConvoyRecord(Record record)
        {
            if (convoyEventRecords.TryGetValue(record.Event, out var ids)) { ids.Remove(record.Id); if (ids.Count == 0) convoyEventRecords.Remove(record.Event); }
            if (convoyActiveRecords.TryGetValue(record.Event, out var active)) { active.Remove(record.Id); if (active.Count == 0) convoyActiveRecords.Remove(record.Event); }
            convoyBodies.Remove(record.Id); pendingMarkerUpdates.Remove(record.Id);
        }
        private void IndexConvoyRecord(Record record)
        {
            if (!convoyEventRecords.TryGetValue(record.Event, out var ids)) convoyEventRecords[record.Event] = ids = new HashSet<ulong>(); ids.Add(record.Id);
            if (record.Kind == "corpse") convoyBodies.Add(record.Id);
            else { if (!convoyActiveRecords.TryGetValue(record.Event, out var active)) convoyActiveRecords[record.Event] = active = new HashSet<ulong>(); active.Add(record.Id); }
        }
        private void TrackConvoyRecord(Record record)
        {
            if (ledger.Entities.TryGetValue(record.Id, out var previous)) UnindexConvoyRecord(previous);
            ledger.Entities[record.Id] = record; IndexConvoyRecord(record); MarkConvoyRecord(record);
        }
        private void RebuildConvoyViews()
        { convoyEventRecords.Clear(); convoyActiveRecords.Clear(); convoyBodies.Clear(); pendingMarkerUpdates.Clear(); foreach (var record in ledger.Entities.Values) IndexConvoyRecord(record); combatEventDeadlines.Clear(); combatEventDeadlineById.Clear(); foreach (var pair in ledger.CombatEvents) IndexCombatEventDeadline(pair.Key, pair.Value); }
        private IEnumerable<KeyValuePair<ulong, Record>> ConvoyRecords(string eventId)
        {
            if (eventId == null || !convoyEventRecords.TryGetValue(eventId, out var ids)) yield break;
            foreach (ulong id in ids) if (ledger.Entities.TryGetValue(id, out var record) && record.Event == eventId) yield return new KeyValuePair<ulong, Record>(id, record);
        }
        private IEnumerable<KeyValuePair<ulong, Record>> ActiveConvoyRecords(string eventId)
        {
            if (eventId == null || !convoyActiveRecords.TryGetValue(eventId, out var ids)) yield break;
            foreach (ulong id in ids) if (ledger.Entities.TryGetValue(id, out var record) && record.Event == eventId && record.Kind != "corpse") yield return new KeyValuePair<ulong, Record>(id, record);
        }
        private IEnumerable<KeyValuePair<ulong, Record>> ConvoyBodyRecords()
        { foreach (ulong id in convoyBodies) if (ledger.Entities.TryGetValue(id, out var record) && record.Kind == "corpse") yield return new KeyValuePair<ulong, Record>(id, record); }
        // END CONVOY EVENT VIEWS
        private void SetCombatEvent(string id, double? time)
        {
            if (!healthy) return;
            if (string.IsNullOrEmpty(id) || time.HasValue && (!FiniteConvoy(time.Value) || time.Value < 0)) throw new Exception("Invalid convoy combat event");
            if (time.HasValue) ledger.CombatEvents[id] = time.Value; else ledger.CombatEvents.Remove(id);
            IndexCombatEventDeadline(id, time);
            dirtyCombatEvents[id] = time.HasValue ? (object)time.Value : null;
            if (dirtyCombatEvents.Count >= 128) Save();
        }
        private ConvoyState ConvoyMetadata()
        {
            return new ConvoyState { Current = Current, NextStart = ledger.NextStart, NextTier = ledger.NextTier, Announced = ledger.Announced,
                LastEndReason = ledger.LastEndReason, LastEndMovement = ledger.LastEndMovement, LastBlockReason = ledger.LastBlockReason, LastEndTime = ledger.LastEndTime };
        }
        private static bool FiniteConvoy(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static bool ConvoyTier(string tier) => tier == "normal" || tier == "elite" || tier == "heavy" || tier == "hell";
        private static void ValidateConvoyState(ConvoyState state)
        {
            if (state == null || !ConvoyTier(state.NextTier) || !FiniteConvoy(state.NextStart) || state.NextStart < 0 || !FiniteConvoy(state.LastEndTime) || state.LastEndTime < 0) throw new Exception("Invalid convoy schedule");
            var r = state.Current;
            if (r != null && (string.IsNullOrEmpty(r.Id) || !ConvoyTier(r.Tier) || !Enum.IsDefined(typeof(Phase), r.Phase) || r.ExpectedNpcs < 0 ||
                r.Bosses == null || r.DefeatedBosses == null || r.NpcCar == null || r.NpcSlot == null || r.Members == null || r.Defeated == null || r.MilitaryBoxes == null ||
                r.Npcs == null || r.Cars == null || r.Boxes == null || !FiniteConvoy(r.PatrolSeconds) || !FiniteConvoy(r.AbsentSince) || !FiniteConvoy(r.LootUntil) ||
                !FiniteConvoy(r.ReturnUntil) || !FiniteConvoy(r.PrepareUntil))) throw new Exception("Invalid convoy run");
        }
        private static void ValidateConvoyRecord(ulong id, Record record)
        {
            if (id == 0 || record == null || record.Id != id || record.Token == 0 || string.IsNullOrEmpty(record.Event) || string.IsNullOrEmpty(record.Prefab) || record.Members == null ||
                record.Kind != "npc" && record.Kind != "car" && record.Kind != "part" && record.Kind != "box" && record.Kind != "corpse" && record.Kind != "marker" ||
                !FiniteConvoy(record.CargoLocalPosition.x) || !FiniteConvoy(record.CargoLocalPosition.y) || !FiniteConvoy(record.CargoLocalPosition.z) ||
                !FiniteConvoy(record.CargoLocalRotation.x) || !FiniteConvoy(record.CargoLocalRotation.y) || !FiniteConvoy(record.CargoLocalRotation.z) || !FiniteConvoy(record.CargoLocalRotation.w)) throw new Exception("Invalid convoy record");
        }
        private void ValidateConvoyLedger()
        {
            if (ledger == null || ledger.Version != 1 || ledger.Sequence < 0 || ledger.Entities == null || ledger.CombatEvents == null ||
                ledger.CombatEvents.Any(pair => string.IsNullOrEmpty(pair.Key) || !FiniteConvoy(pair.Value) || pair.Value < 0)) throw new Exception("Invalid convoy ledger");
            ValidateConvoyState(ConvoyMetadata()); foreach (var pair in ledger.Entities) ValidateConvoyRecord(pair.Key, pair.Value);
        }
        private void OpenConvoyJournal()
        {
            ValidateConvoyLedger(); string path = System.IO.Path.ChangeExtension(ConvoyPath, ".journal");
            if (string.IsNullOrEmpty(ledger.Epoch))
            {
                if (ledger.Sequence != 0 || System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 0) throw new Exception("Convoy journal identity snapshot missing");
                ledger.Epoch = Guid.NewGuid().ToString("N"); WriteConvoySnapshot(0);
            }
            if (!Guid.TryParseExact(ledger.Epoch, "N", out _)) throw new Exception("Invalid convoy journal identity");
            convoyJournal = new RecordJournal(path, ledger.Epoch, ledger.Sequence, (key, value) =>
            {
                if (key == "state")
                {
                    var state = value.ToObject<ConvoyState>(); ValidateConvoyState(state);
                    ledger.Current = state.Current; ledger.NextStart = state.NextStart; ledger.NextTier = state.NextTier; ledger.Announced = state.Announced;
                    ledger.LastEndReason = state.LastEndReason; ledger.LastEndMovement = state.LastEndMovement; ledger.LastBlockReason = state.LastBlockReason; ledger.LastEndTime = state.LastEndTime; return;
                }
                if (key.StartsWith("e:", StringComparison.Ordinal))
                {
                    if (key.Length <= 2) throw new Exception("Invalid convoy event key");
                    if (value.Type == Newtonsoft.Json.Linq.JTokenType.Null) ledger.CombatEvents.Remove(key.Substring(2));
                    else { if (value.Type != Newtonsoft.Json.Linq.JTokenType.Integer && value.Type != Newtonsoft.Json.Linq.JTokenType.Float) throw new Exception("Invalid convoy event time type"); double time = value.ToObject<double>(); if (!FiniteConvoy(time) || time < 0) throw new Exception("Invalid convoy event time"); ledger.CombatEvents[key.Substring(2)] = time; } return;
                }
                if (!ulong.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ulong id) || id == 0) throw new Exception("Invalid convoy record key");
                if (value.Type == Newtonsoft.Json.Linq.JTokenType.Null) { ledger.Entities.Remove(id); return; }
                var record = value.ToObject<Record>(); ValidateConvoyRecord(id, record); ledger.Entities[id] = record;
            });
            ValidateConvoyLedger(); convoyJournal.Checkpoint(WriteConvoySnapshot); committedConvoyState = JsonConvert.SerializeObject(ConvoyMetadata());
        }
        private void WriteConvoySnapshot(long sequence)
        {
            ledger.Sequence = sequence; System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ConvoyPath));
            string temporary = ConvoyPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(ledger));
                using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                if (System.IO.File.Exists(ConvoyPath)) System.IO.File.Replace(temporary, ConvoyPath, null); else System.IO.File.Move(temporary, ConvoyPath);
            }
            finally { if (System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary); }
        }
        private bool CheckpointConvoy(bool force = false)
        {
            if (!healthy || convoyJournal == null) return false;
            try { if (!force) { if ((dirtyRecords.Count > 0 || dirtyCombatEvents.Count > 0) && !Save()) return false; if (convoyJournal.Bytes < 4L * 1024 * 1024) return true; } convoyJournal.Checkpoint(WriteConvoySnapshot, force); committedConvoyState = JsonConvert.SerializeObject(ConvoyMetadata()); dirtyRecords.Clear(); dirtyCombatEvents.Clear(); return true; }
            catch (Exception ex) { healthy = false; PrintError("Convoy snapshot locked: " + ex.Message); return false; }
        }
        private void OnServerInitialized()
        {
            if (!healthy) return;
            try { BindConvoyMap(); }
            catch (Exception ex) { healthy = false; PrintError("Map binding failed before recovery: " + ex.Message); return; }
            foreach (var pair in ledger.Entities.ToArray())
            {
                var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(pair.Key)) as BaseEntity;
                if (entity != null && entity.OwnerID == pair.Value.Token && entity.PrefabName == pair.Value.Prefab) { live[pair.Key] = entity; IndexContainers(entity); }
                else RemoveConvoyRecord(pair.Key, pair.Value);
            }
            if (!CheckpointConvoy(true))
            { if (Current != null) Finish("存储故障，恢复清理中断场次", true); return; }
            // Interrupted runs abort without replacing guards or rerolling cargo. Historical NPC corpses remain protected.
            if (Current != null) Finish("重载后本场安全撤离，不补发奖励", true);
            foreach (var eventId in ConvoyMaintenanceEvents()) MobileEventCombat.Call("EndEvent", eventId, true);
            foreach (string id in ledger.CombatEvents.Keys.ToArray()) SetCombatEvent(id, null);
            if (!Save()) return;
            patched = InstallPatches();
            if (ledger.NextStart <= 0) Schedule();
            RefreshScheduledTier();
            StartPhysicsDriver(); lastTick = Now; timer.Every(0.25f, Tick);
        }
        private bool mapBound;
        private void BindConvoyMap()
        {
            mapBound = false;
            string current = MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
            if (MapIdentity.SameSave(ledger.SaveIdentity, current))
            {
                if (ledger.SaveIdentity != current)
                {
                    ledger.SaveIdentity = current;
                    if (!CheckpointConvoy(true)) throw new System.IO.IOException("Cannot commit rebound convoy save identity");
                }
                mapBound = true; return;
            }
            if (ledger.Entities.Count > 0 || ledger.Current != null || ledger.CombatEvents.Count > 0) MapIdentity.Archive(ConvoyPath, ledger);
            ledger = new Ledger { SaveIdentity = current, Epoch = ledger.Epoch, Sequence = convoyJournal.Sequence };
            dirtyRecords.Clear(); dirtyCombatEvents.Clear(); RebuildConvoyViews();
            if (!CheckpointConvoy(true)) throw new System.IO.IOException("Cannot commit current-map convoy state");
            mapBound = true;
        }
        private bool CoreReady() => mapBound && healthy && patched && TruePVE != null && PreventLooting != null && MobileEventCombat != null && MobileEventCombat.Call("CleanupApiVersion") is int cleanupVersion && cleanupVersion == 1 && MobileEventCombat.Call("IsReady") is bool combatReady && combatReady && LootReady();
        // Local reuse of ArmoredTrainEvent's per-instance field cache; the value stays live.
        private bool LootReady()
        {
            if (BetterLoot == null || !BetterLoot.IsLoaded) return false;
            if (!ReferenceEquals(lootComponent, BetterLoot))
            { lootComponent = BetterLoot; lootInitializedField = AccessTools.Field(BetterLoot.GetType(), "Initialized"); }
            return lootInitializedField != null && lootInitializedField.IsStatic && lootInitializedField.GetValue(null) is bool initialized && initialized;
        }
        private string[] ConvoyMaintenanceEvents()
        {
            if (MobileEventCombat == null || !MobileEventCombat.IsLoaded) return new string[0];
            var ownedIds = MobileEventCombat.Call("GetOwnedEventIds") as string[];
            if (ownedIds != null) return ownedIds.Where(id => id != null && (ledger.CombatEvents.ContainsKey(id) || convoyEventRecords.ContainsKey(id) || Current?.Id == id)).Distinct().ToArray();
            // Older loaded components retain their original maintenance scope during upgrade.
            return ledger.CombatEvents.Keys.ToArray();
        }
        private bool RewardsReady() => MobileEventRewards?.Call("IsReady") is bool b && b;
        private bool Ready() => CoreReady() && RewardsReady();
        private void RefreshScheduledTier()
        {
            if (ledger == null || Rules.TierEnabled(settings.AutomaticTierWeights,ledger.NextTier)) return;
            ledger.NextTier = Rules.WeightedTier(settings.AutomaticTierWeights,UnityEngine.Random.value);
            // Keep the existing deadline. If already announced, announce the replacement
            // through the normal scheduler (which preserves a full five-minute notice).
            ledger.Announced = false; Save();
        }
        [ConsoleCommand("convoyevent.reloadweights")]
        private void ReloadTierWeights(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            try
            {
                Config.Load(); var candidate = Config.ReadObject<Settings>();
                Rules.ValidateTierWeights(candidate?.AutomaticTierWeights);
                settings.AutomaticTierWeights = new Dictionary<string,int>(candidate.AutomaticTierWeights);
                RefreshScheduledTier();
                arg.ReplyWith("Automatic weights="+string.Join(",",settings.AutomaticTierWeights.Select(p=>p.Key+":"+p.Value))+" NextTier="+ledger?.NextTier+"; current event unchanged");
            }
            catch (Exception ex) { arg.ReplyWith("Weights rejected; previous valid weights retained: "+ex.Message); }
        }
        private void Schedule() { ledger.NextTier = Rules.WeightedTier(settings.AutomaticTierWeights,UnityEngine.Random.value); ledger.NextStart = Now + UnityEngine.Random.Range(3600f, 5400f); ledger.Announced = false; Save(); }
        private void Tick()
        {
            double now = Now, delta = Math.Min(1, Math.Max(0, now - lastTick)); lastTick = now;
            if (cleaning) return;
            try
            {
                if (Current == null)
                {
                    if (!settings.AutomaticScheduling || !Ready()) return;
                    if (!ledger.Announced && now >= ledger.NextStart - 300) { PrintToChat(Tiers.First(t => t.Key == ledger.NextTier).Name + "装甲车队将在5分钟后出发。"); ledger.NextStart = Rules.AnnounceAt(ledger.NextStart, now); ledger.Announced = true; Save(); }
                    if (now >= ledger.NextStart) StartRun();
                    return;
                }
                if (!CoreReady()) { Finish("保护、存储或战斗依赖失效"); return; }
                if (convoyDeployment != null) return;
                if (boardingRecovery)
                {
                    if (boardingEvent != Current.Id) { ResetBoarding(); }
                    else
                    {
                        if (now < nextReturnAttempt) return;
                        nextReturnAttempt = now + 2;
                        if (!TryBoard("恢复归车")) return;
                        Current.Phase = Phase.Patrol; Save(); UpdateMarkers();
                        Puts("Boarding recovery completed; same surviving guards resume patrol");
                    }
                }
                if(driveFault!=null){var fault=driveFault;driveFault=null;Finish(fault);return;}
                SampleMotion();
                if (now >= nextMarkerUpdate) { UpdateMarkers(); nextMarkerUpdate = now + 5; }
                if (Current.Phase == Phase.Preparing)
                {
                    int living = 0, navigators = 0;
                    foreach (var id in Current.Npcs)
                    {
                        var npc = Entity(id) as ScientistNPC;
                        if (npc == null || npc.IsDestroyed || npc.IsDead()) continue;
                        living++;
                        if (npc.Brain?.Navigator?.Agent != null) navigators++;
                    }
                    int preparation = Rules.Preparation(living, navigators, now, Current.PrepareUntil, Current.ExpectedNpcs);
                    if (preparation < 0) { Finish("守军导航初始化超时或实体缺失（" + navigators + "/" + Current.ExpectedNpcs + "）"); return; }
                    if (preparation == 0) return;
                    if (!TryBoard("出发登车")) return; Current.Phase = Phase.Patrol; Save(); Move(0); UpdateMarkers();
                    if (Current != null) PrintToChat(CurrentTier.Name + "装甲车队已出发：100米内亲自命中且本人在编队150米内可认领，清完守军与Boss开主箱。");
                }
                else if (Current.Phase == Phase.Patrol)
                {
                    Current.PatrolSeconds += delta;
                    if (Current.PatrolSeconds >= 3600) { Finish("无人认领巡逻累计1小时"); return; }
                    Move((float)delta);
                }
                else if (Current.Phase == Phase.Battle)
                {
                    ScanFailedCoverStates();
                    if (Rules.Release(Current, now, HasPresentFighter(), MobileEventCombat.Call("HasPendingBossDeath", Current.Id) is bool pendingDeath && pendingDeath))
                    {
                        if (!Save() || !SyncCombat(true)) { Finish("无法同步解除归属"); return; } UpdateMarkers(); PrintToChat("装甲车队解除归属，存活守军正在回车；重新巡逻后可认领。");
                    }
                    else foreach (var id in Current.Npcs.Where(x => !Current.Defeated.Contains(x)))
                    {
                        var npc = Entity(id) as ScientistNPC;
                        if (npc == null || npc.IsDestroyed) throw new Exception("Missing living guard");
                        if (Vector3.Distance(npc.transform.position, center) > 140)
                            npc.Brain?.Navigator?.SetDestination(center, BaseNavigator.NavigationSpeed.Fast);
                    }
                }
                else if (Current.Phase == Phase.Returning)
                {
                    if (now >= Current.ReturnUntil)
                    {
                        if (TryBoard("回车60秒超时归原车"))
                        {
                            Current.Phase = Phase.Patrol; Save(); UpdateMarkers();
                            PrintToChat("装甲车队守军已返回原车，保留伤势与战斗进度，重新巡逻。");
                        }
                        return;
                    }
                    if (now < nextReturnAttempt) return;
                    nextReturnAttempt = now + 2;
                    bool assembled = true;
                    foreach (var id in Current.Npcs.Where(x => !Current.Defeated.Contains(x)))
                    {
                        var npc = Entity(id) as ScientistNPC; var car = Entity(Current.NpcCar[id]);
                        if (!TryLanding(npc, car, new List<Vector3>(), out var point)) { assembled = false; continue; }
                        if (Vector3.Distance(npc.transform.position, point) > 6)
                        {
                            assembled = false;
                            npc.Brain.Navigator.SetDestination(point, BaseNavigator.NavigationSpeed.Fast);
                        }
                    }
                    if (assembled) { if (!TryBoard("步行回车")) return; Current.Phase = Phase.Patrol; Save(); UpdateMarkers(); PrintToChat("装甲车队重新巡逻，剩余守军与血量保留，可重新认领。"); }
                }
                else if (Current.Phase == Phase.Settling) CompleteMainRewards();
                else if (now >= Current.LootUntil) Finish("搜刮20分钟结束");
                if (Current != null && !SyncCombat()) Finish("战斗组件状态同步失败");
            }
            catch (Exception ex) { PrintError(ex.ToString()); Finish("技术异常撤离，不判胜"); }
        }
        private bool SelectStart(int cars,bool seamTest=false)
        {
            var main = AccessTools.Field(typeof(TerrainPath), "MainRoads")?.GetValue(TerrainMeta.Path) as List<PathList>;
            var all = AccessTools.Field(typeof(TerrainPath), "Roads")?.GetValue(TerrainMeta.Path) as List<PathList>;
            var preferred = main?.Where(x => x.Path != null && x.Path.Length >= Math.Max(200, (cars - 1) * 12 + 80)).ToList() ?? new List<PathList>();
            var alternatives = all?.Where(x => x.Path != null && x.Path.Length >= Math.Max(200, (cars - 1) * 12 + 80) && !preferred.Contains(x)).ToList() ?? new List<PathList>();
            if (preferred.Count == 0 && alternatives.Count == 0) { ledger.LastBlockReason = "no native road long enough for formation"; return false; }
            int firstDirection = UnityEngine.Random.Range(0, 2) == 0 ? -1 : 1;
            // At most eight candidates; inspect only actual initial vehicle footprints. No forward obstacle scan.
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var options = preferred.Count > 0 && (attempt < 4 || alternatives.Count == 0) ? preferred : alternatives;
                if (options.Count == 0) options = preferred;
                if(seamTest)options=options.Where(x=>IsLoopRoad(x.Path)).ToList();
                if(options.Count==0){ledger.LastBlockReason="no complete native Circular road for seam test";continue;}
                var candidate = options[UnityEngine.Random.Range(0, options.Count)].Path;
                int direction = seamTest ? -1 : attempt % 2 == 0 ? firstDirection : -firstDirection;
                float head = seamTest ? 25f : direction > 0 ? UnityEngine.Random.Range((cars - 1) * 12 + 16f, candidate.Length - 40f) : UnityEngine.Random.Range(40f, candidate.Length - (cars - 1) * 12 - 16f);
                if(!IsLoopRoad(candidate) && (Math.Min(head,head-direction*(cars-1)*12)<10 || Math.Max(head,head-direction*(cars-1)*12)>candidate.Length-10))continue;
                bool safe = true;
                for(int slot=0;slot<cars;slot++)
                {
                    float point=Rules.CarDistance(head,direction,slot);
                    Vector3 pos=RoadPoint(candidate,point),tangent=RoadTangent(candidate,point);
                    if(tangent.sqrMagnitude<.9f || float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z))
                    {ledger.LastBlockReason="invalid native road spawn geometry";safe=false;break;}
                    // Spawn safety only: do not materialize an assembly on a real player. World obstacles do not veto this road.
                    if(BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList).Any(p=>p!=null && !p.IsNpc && Vector3.Distance(p.transform.position,pos)<8))
                    {ledger.LastBlockReason="real player occupies initial vehicle footprint";safe=false;break;}
                }
                if (!safe) continue;
                road = candidate; distance = head; startDistance = head; travelDirection = direction;
                Puts("Selected convoy road spawn: start=" + head.ToString("F1") + " roadLength=" + candidate.Length.ToString("F1") + " direction=" + direction + " spawnFootprintsOnly=true candidate=" + (attempt + 1));
                return true;
            }
            return false;
        }
        private void StartRun(string requestedTier = null,bool seamTest=false)
        {
            if (cleaning || !Ready() || Current != null) return;
            var tier = Tiers.FirstOrDefault(t => t.Key == (requestedTier ?? ledger.NextTier));
            if (tier == null) throw new ArgumentException("Unknown convoy tier");
            if (!SelectStart(tier.Vehicles.Length,seamTest)) { PrintWarning("No valid unoccupied convoy road spawn in bounded candidate search; lastBlock=" + (ledger.LastBlockReason ?? "none")); Schedule(); return; }
            ValidateProjectileContacts(); driveFault=null; StopPatrolDriver();
            ResetBoarding(); ResetCoverRecovery(); nextDismountAttempt = nextReturnAttempt = 0; localDetour=null; nextDetourAttempt=0; blockedSince = 0; waitingPassTarget = null; waitingPassSince = 0; obstacleWaits.Clear(); pushes.Clear(); ledger.LastBlockReason = null; carOrigins.Clear(); carObservedPositions.Clear(); carTravelled.Clear();
            ledger.Current = new Run { Tier = tier.Key, ExpectedNpcs = tier.Npcs, PrepareUntil = Now + 30 }; if (!Save()) return;
            center = RoadPoint(road,distance - travelDirection * (tier.Vehicles.Length - 1) * 6);
            if (!(MobileEventCombat.Call("RegisterEvent", Current.Id, this, tier.Key, center) is bool registered && registered)) { Finish("战斗组件拒绝登记"); return; }
            SetCombatEvent(Current.Id, Now); if (!Save()) { Finish("战斗组件登记保存失败"); return; }
            try { BeginConvoyDeployment(tier); }
            catch (Exception ex) { PrintError(ex.ToString()); Finish("生成失败"); }
        }
        // BEGIN CONVOY DEPLOYMENT -- bounded generation, main thread only.
        private sealed class ConvoyDeployment
        {
            public Run Run;
            public TierSpec Tier;
            public readonly Queue<Action> Steps = new Queue<Action>(), Parts = new Queue<Action>();
            public int Remaining => Steps.Count + Parts.Count;
            public bool Scheduled;
            public double Deadline;
        }
        private ConvoyDeployment convoyDeployment;
        private bool unloading;
        private int lastDeploymentFrame = -1;
        private double maxDeploymentMilliseconds, deploymentPreparationMilliseconds;
        private void BeginConvoyDeployment(TierSpec source)
        {
            var preparationWatch = System.Diagnostics.Stopwatch.StartNew();
            if (convoyDeployment != null || Current?.Phase != Phase.Preparing || unloading) throw new Exception("Convoy deployment already active or unavailable");
            if (source == null || source.Vehicles == null || source.Regular == null || source.Heavy == null || source.Vehicles.Length < 1 || source.Vehicles.Length > 9 ||
                source.Regular.Length != source.Vehicles.Length || source.Heavy.Length != source.Vehicles.Length || source.Regular.Any(n => n < 0 || n > 8) || source.Heavy.Any(n => n < 0 || n > 8) ||
                source.Npcs > 32 || source.Boxes < 1 || source.Boxes > 6 || source.Helis < 0 || source.Helis > 2) throw new Exception("Invalid bounded convoy layout");
            var tier = new TierSpec { Key = source.Key, Name = source.Name, Vehicles = (string[])source.Vehicles.Clone(), Regular = (int[])source.Regular.Clone(), Heavy = (int[])source.Heavy.Clone(), Boxes = source.Boxes, Tanks = source.Tanks, Helis = source.Helis };
            if (tier.Vehicles.Any(k => k != "bike" && k != "sidecar" && k != "vendor" && k != "transport" && k != "escort" && k != "tank") ||
                !tier.Vehicles.Any(k => k == "transport" || k == "vendor") || tier.Npcs != Current.ExpectedNpcs) throw new Exception("Unsupported convoy layout");
            var plan = new ConvoyDeployment { Run = Current, Tier = tier, Deadline = Now + 120 };
            for (int i = 0; i < tier.Vehicles.Length; i++)
            {
                int index = i; string kind = tier.Vehicles[i];
                Vector3 pos = RoadPoint(road, Rules.CarDistance(distance, travelDirection, i)) + Vector3.up * 0.4f;
                Quaternion rotation = Quaternion.LookRotation(RoadTangent(road, Rules.CarDistance(distance, travelDirection, i)) * travelDirection);
                plan.Steps.Enqueue(() => DeployConvoyCar(plan, index, pos, rotation));
                if (kind == "transport" || kind == "escort")
                {
                    plan.Steps.Enqueue(() => DeployConvoyModule(plan, index, "vehicle.1mod.cockpit.armored", 0));
                    plan.Steps.Enqueue(() => DeployConvoyModule(plan, index, kind == "transport" ? "vehicle.2mod.flatbed" : "vehicle.2mod.passengers", 1));
                }
            }
            int heavyIndex = 0;
            for (int i = 0; i < tier.Vehicles.Length; i++)
            for (int slot = 0; slot < tier.Regular[i] + tier.Heavy[i]; slot++)
            {
                int carIndex = i, seat = slot; bool heavy = slot >= tier.Regular[i]; string weapon = heavy ? Rules.HeavyWeapon(heavyIndex++) : "rifle.ak";
                plan.Steps.Enqueue(() => DeployConvoyGuard(plan, carIndex, seat, heavy, weapon));
            }
            for (int i = 0; i < tier.Boxes; i++) { int index = i; plan.Steps.Enqueue(() => DeployConvoyCargo(plan, index)); }
            for (int i = 0; i < tier.Boxes; i++) { int index = i; plan.Steps.Enqueue(() => SpawnMilitaryCargo(tier, index)); }
            plan.Steps.Enqueue(ReserveConvoyRewardSpace);
            for (int i = 0; i < tier.Helis; i++) { int index = i; plan.Steps.Enqueue(() => DeployConvoyHeli(plan, index)); }
            for (int i = 0; i < tier.Vehicles.Length; i++) { int index = i; plan.Steps.Enqueue(() => RegisterChildren(plan, Entity(plan.Run.Cars[index]))); }
            plan.Steps.Enqueue(() => { if (!SyncCombat(true)) throw new Exception("Initial combat sync failed"); });
            plan.Steps.Enqueue(UpdateMarkers);
            if (plan.Steps.Count > 128) throw new Exception("Convoy deployment queue limit exceeded");
            convoyDeployment = plan; deploymentPreparationMilliseconds = preparationWatch.Elapsed.TotalMilliseconds; maxDeploymentMilliseconds = 0; ContinueConvoyDeployment(plan);
        }
        private void EnsureConvoyDeployment(ConvoyDeployment plan)
        {
            if (unloading || cleaning || !ReferenceEquals(convoyDeployment, plan) || !ReferenceEquals(Current, plan.Run) || Current.Phase != Phase.Preparing || !CoreReady())
                throw new Exception("Convoy deployment context unavailable");
        }
        private void ScheduleConvoyDeployment(ConvoyDeployment plan)
        {
            if (plan.Scheduled || !ReferenceEquals(convoyDeployment, plan)) return;
            plan.Scheduled = true;
            timer.Once(0.01f, () => { plan.Scheduled = false; ContinueConvoyDeployment(plan); });
        }
        private void ContinueConvoyDeployment(ConvoyDeployment plan)
        {
            if (!ReferenceEquals(convoyDeployment, plan)) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                EnsureConvoyDeployment(plan);
                if (Now >= plan.Deadline) throw new Exception("Convoy deployment timed out");
                int frame = Time.frameCount;
                if (lastDeploymentFrame == frame || !RewardFrameBudget.TryTake(frame)) { ScheduleConvoyDeployment(plan); return; }
                lastDeploymentFrame = frame;
                spawning = true;
                (plan.Parts.Count > 0 ? plan.Parts.Dequeue() : plan.Steps.Dequeue())(); EnsureConvoyDeployment(plan);
                if (plan.Remaining > 0) { ScheduleConvoyDeployment(plan); return; }
                // Keep the existing full navigator grace period AFTER the final deployment step.
                plan.Run.PrepareUntil = Now + 30;
                if (!Save()) throw new Exception("Convoy deployment final state not durable");
                convoyDeployment = null;
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(convoyDeployment, plan)) convoyDeployment = null;
                plan.Steps.Clear(); plan.Parts.Clear(); PrintError("Convoy deployment stopped: " + ex.Message);
                if (ReferenceEquals(Current, plan.Run)) Finish("生成失败");
            }
            finally { spawning = false; if (Current == null || ReferenceEquals(Current, plan.Run)) maxDeploymentMilliseconds = Math.Max(maxDeploymentMilliseconds, watch.Elapsed.TotalMilliseconds); }
        }
        private void CancelConvoyDeployment()
        { var plan = convoyDeployment; convoyDeployment = null; if (plan != null) { plan.Steps.Clear(); plan.Parts.Clear(); } }
        private void FreezeConvoyVehicle(BaseEntity vehicle)
        { foreach (var body in vehicle.GetComponentsInChildren<Rigidbody>()) body.isKinematic = true; }
        private void DeployConvoyCar(ConvoyDeployment plan, int index, Vector3 position, Quaternion rotation)
        {
            string kind = plan.Tier.Vehicles[index]; BaseEntity vehicle;
            if (kind == "tank")
            {
                vehicle = MobileEventCombat.Call("SpawnTank", plan.Run.Id, position, rotation, null) as BaseEntity;
                EnsureConvoyDeployment(plan);
                if (vehicle == null || vehicle.net == null) throw new Exception("Combat component did not spawn tank");
                plan.Run.Bosses.Add(vehicle.net.ID.Value);
            }
            else
            {
                string prefab = kind == "bike" ? "assets/content/vehicles/bikes/motorbike.prefab" : kind == "sidecar" ? "assets/content/vehicles/bikes/motorbike_sidecar.prefab" :
                    kind == "vendor" ? TravellingVendor.PREFAB_PATH : kind == "transport" ? "assets/content/vehicles/modularcar/4module_car_spawned.entity.prefab" : "assets/content/vehicles/modularcar/3module_car_spawned.entity.prefab";
                vehicle = Spawn(prefab, position, "car", rotation); EnsureConvoyDeployment(plan);
                if (kind == "bike" || kind == "sidecar") { if (!(vehicle is Bike)) throw new Exception("Bike prefab mismatch"); }
                else if (kind == "vendor") { if (!(vehicle is TravellingVendor)) throw new Exception("Vendor prefab mismatch"); DisableVendor((TravellingVendor)vehicle); }
                else { var car = vehicle as ModularCar; if (car == null) throw new Exception("Car prefab mismatch"); PrepareEmptyCar(car); }
            }
            if (plan.Run.Cars.Count != index) throw new Exception("Convoy vehicle order changed");
            plan.Run.Cars.Add(vehicle.net.ID.Value);
            carOrigins[vehicle.net.ID.Value] = vehicle.transform.position; carObservedPositions[vehicle.net.ID.Value] = vehicle.transform.position; carTravelled[vehicle.net.ID.Value] = 0;
            FreezeConvoyVehicle(vehicle);
        }
        private void DeployConvoyModule(ConvoyDeployment plan, int carIndex, string module, int socket)
        {
            var car = Entity(plan.Run.Cars[carIndex]) as ModularCar; if (car == null || car.IsDestroyed) throw new Exception("Convoy chassis unavailable");
            AddModule(car, module, socket); EnsureConvoyDeployment(plan); FreezeConvoyVehicle(car);
        }
        private void DeployConvoyGuard(ConvoyDeployment plan, int carIndex, int seat, bool heavy, string weapon)
        {
            var car = Entity(plan.Run.Cars[carIndex]); if (car == null || car.IsDestroyed) throw new Exception("Guard vehicle unavailable");
            var npc = Spawn(heavy ? HeavyNpcPrefab : NpcPrefab, car.transform.position + Vector3.up, "npc") as ScientistNPC;
            EnsureConvoyDeployment(plan); if (npc == null) throw new Exception("Scientist prefab invalid");
            npc.startHealth = heavy ? 300 : 150; npc.InitializeHealth(npc.startHealth, npc.startHealth);
            foreach (var oldItem in npc.inventory.containerBelt.itemList.ToArray()) { oldItem.RemoveFromContainer(); oldItem.Remove(); }
            var gun = ItemManager.CreateByName(weapon);
            if (gun == null) throw new Exception("NPC weapon unavailable: " + weapon);
            if (!gun.MoveToContainer(npc.inventory.containerBelt)) { gun.Remove(); throw new Exception("NPC weapon insert refused: " + weapon); }
            npc.UpdateActiveItem(gun.uid);
            if (gun.GetHeldEntity() is BaseProjectile projectile) { projectile.primaryMagazine.contents = projectile.primaryMagazine.capacity; projectile.SendNetworkUpdate(); }
            else if (!(gun.GetHeldEntity() is FlameThrower)) throw new Exception("NPC weapon class mismatch");
            plan.Run.Npcs.Add(npc.net.ID.Value); plan.Run.NpcCar[npc.net.ID.Value] = plan.Run.Cars[carIndex]; plan.Run.NpcSlot[npc.net.ID.Value] = seat;
            if (!(MobileEventCombat.Call("RegisterNpc", plan.Run.Id, npc) is bool ok && ok)) throw new Exception("NPC combat registration failed");
        }
        private void DeployConvoyCargo(ConvoyDeployment plan, int index)
        {
            var cars = Enumerable.Range(0, plan.Tier.Vehicles.Length).Where(i => plan.Tier.Vehicles[i] == "transport" || plan.Tier.Vehicles[i] == "vendor").Select(i => plan.Run.Cars[i]).ToArray();
            var box = Spawn(CratePrefab, center + Vector3.up * 2, "box") as HackableLockedCrate;
            EnsureConvoyDeployment(plan); if (box == null) throw new Exception("Cargo prefab invalid");
            plan.Run.Boxes.Add(box.net.ID.Value); int slot = index / cars.Length;
            BindCargo(box, Entity(cars[index % cars.Length]), new Vector3(slot % 2 == 0 ? -0.7f : 0.7f, 1.5f, -1.4f - slot / 2 * 1.5f)); SetCrate(box, false);
        }
        private void ReserveConvoyRewardSpace()
        {
            int free = Current.Boxes.Select(Entity).OfType<LootContainer>().Sum(b => b.inventory.capacity - b.inventory.itemList.Count);
            if (free < 2) { var first = (LootContainer)Entity(Current.Boxes[0]); first.inventory.capacity += 2 - free; first.inventory.MarkDirty(); }
        }
        private void DeployConvoyHeli(ConvoyDeployment plan, int index)
        {
            var heli = MobileEventCombat.Call("SpawnHeli", plan.Run.Id, center + new Vector3(index * 40 - 20, 45, 30)) as BaseEntity;
            EnsureConvoyDeployment(plan); if (heli?.net == null) throw new Exception("Combat component did not spawn helicopter"); plan.Run.Bosses.Add(heli.net.ID.Value);
        }
        // END CONVOY DEPLOYMENT
        private void BindCargo(LootContainer box,BaseEntity vehicle,Vector3 local)
        {
            var record=FindExact(box);
            if(Current==null || box==null || box.IsDestroyed || vehicle==null || vehicle.IsDestroyed || vehicle.net==null ||
                record?.Kind!="box" || record.Event!=Current.Id || !Current.Cars.Contains(vehicle.net.ID.Value) ||
                record.HasCargoMount && (record.CargoParent!=vehicle.net.ID.Value || !(Vector3.Distance(record.CargoLocalPosition,local)<=.01f)))
                throw new Exception("Cargo attachment identity mismatch");
            // SetParent alone does not stop the crate's independent dynamic physics from retaining its old world position.
            // Freeze only this cargo entity's own body; never its carrier or any nested player/vehicle body.
            var body=box.GetComponent<Rigidbody>();
            if(body!=null)
            {
                if(!body.isKinematic){body.linearVelocity=Vector3.zero;body.angularVelocity=Vector3.zero;}
                body.useGravity=false;body.isKinematic=true;
            }
            box.SetParent(vehicle,true,true);box.transform.localPosition=local;box.transform.localRotation=Quaternion.identity;
            if(body!=null){body.position=box.transform.position;body.rotation=box.transform.rotation;}
            box.syncPosition=true;box.SendNetworkUpdateImmediate();
            if(box.GetParentEntity()!=vehicle || Vector3.Distance(box.transform.localPosition,local)>.01f)
                throw new Exception("Cargo parent/local attachment refused");
            if (!record.HasCargoMount)
            {
                record.HasCargoMount=true; record.CargoParent=vehicle.net.ID.Value;
                record.CargoLocalPosition=local; record.CargoLocalRotation=Quaternion.identity;
                MarkConvoyRecord(record);
                if (!Save()) throw new Exception("Cargo mount could not be persisted");
            }
        }
        private sealed class CarrierMotion
        {
            public BaseEntity Entity;
            public Rigidbody Body;
            public int Slot;
            public Vector3 Position;
            public Quaternion Rotation;
        }
        private sealed class CargoMotion
        {
            public LootContainer Box;
            public CarrierMotion Carrier;
            public Rigidbody Body;
            public Vector3 Position, LocalPosition;
            public Quaternion Rotation, LocalRotation;
        }
        private List<CargoMotion> PlanCargoMotion(Dictionary<ulong,CarrierMotion> carriers)
        {
            var result=new List<CargoMotion>();
            foreach (var id in Current.Boxes.Concat(Current.MilitaryBoxes))
            {
                var box=Entity(id) as LootContainer; var record=FindExact(box);
                if (box==null || box.IsDestroyed || record?.Kind!="box" || record.Event!=Current.Id || !record.HasCargoMount ||
                    !carriers.TryGetValue(record.CargoParent,out var carrier) || box.GetParentEntity()!=carrier.Entity)
                    throw new Exception("Cargo motion mount identity unavailable; no replacement permitted");
                var body=box.GetComponent<Rigidbody>();
                if (body!=null && (!body.isKinematic || body.useGravity)) throw new Exception("Cargo motion body became dynamic");
                result.Add(new CargoMotion { Box=box,Body=body,LocalPosition=record.CargoLocalPosition,LocalRotation=record.CargoLocalRotation,
                    Position=carrier.Position+carrier.Rotation*record.CargoLocalPosition,Rotation=carrier.Rotation*record.CargoLocalRotation });
            }
            return result;
        }
        private static void ApplyCargoMotion(CargoMotion[] motion)
        {
            foreach (var plan in motion)
            {
                // Each independent body receives the SAME physics-step target as its carrier.
                // Reading parent.transform here would still read the previous MovePosition pose.
                if (plan.Body!=null) { plan.Body.MovePosition(plan.Position); plan.Body.MoveRotation(plan.Rotation); }
                else { plan.Box.transform.localPosition=plan.LocalPosition; plan.Box.transform.localRotation=plan.LocalRotation; }
            }
        }
        private static readonly string[] MilitaryComponents = { "gears", "metalpipe", "metalspring", "metalblade", "sewingkit", "rope", "roadsigns", "techparts" };
        private static int[] MilitarySelection(Func<int, int, int> draw)
        {
            var pool = Enumerable.Range(0, MilitaryComponents.Length).ToArray();
            for (int i = 0; i < 4; i++) { int selected = draw(i, pool.Length); int old = pool[i]; pool[i] = pool[selected]; pool[selected] = old; }
            return pool.Take(4).ToArray();
        }
        private void FillMilitaryBonus(LootContainer box)
        {
            // Called once during initial spawn only. No timer or completion retry re-enters this augmentation.
            box.inventory.capacity = Math.Max(box.inventory.capacity, box.inventory.itemList.Count + 5);
            foreach (int component in MilitarySelection((min, max) => UnityEngine.Random.Range(min, max)))
            {
                string name = MilitaryComponents[component];
                InsertMilitaryItem(box, name, UnityEngine.Random.Range(name == "techparts" ? 1 : 3, name == "techparts" ? 3 : 7));
            }
            InsertMilitaryItem(box, "lowgradefuel", UnityEngine.Random.Range(60, 101));
            box.inventory.MarkDirty();
        }
        private void InsertMilitaryItem(LootContainer box, string shortname, int amount)
        {
            var item = ItemManager.CreateByName(shortname, amount);
            if (item == null) throw new Exception("Military cargo component unavailable: " + shortname);
            if (item.MoveToContainer(box.inventory)) return;
            item.Remove(); throw new Exception("Military cargo capacity/insert refused: " + shortname);
        }
        private bool MilitaryClearLocal(BaseEntity car, LootContainer box, Vector3 local)
        {
            var candidate = new Bounds(local + box.bounds.center, box.bounds.size + Vector3.one * .16f);
            foreach (ulong id in Current.Boxes.Concat(Current.MilitaryBoxes))
            {
                var existing = Entity(id) as LootContainer;
                if (existing == null || existing == box || existing.GetParentEntity() != car) continue;
                if (candidate.Intersects(new Bounds(existing.transform.localPosition + existing.bounds.center, existing.bounds.size))) return false;
            }
            foreach (var pair in Current.NpcCar)
            {
                if (pair.Value != car.net.ID.Value || Current.Defeated.Contains(pair.Key)) continue;
                int slot = Current.NpcSlot[pair.Key];
                // Reserve the full standing capsule envelope at the exact non-bike Board() seat position before boarding occurs.
                var feet = new Vector3(slot % 2 == 0 ? -.65f : .65f, 1.5f, -1 - slot / 2 * .65f);
                if (candidate.Intersects(new Bounds(feet + Vector3.up * .9f, new Vector3(1, 1.8f, 1)))) return false;
            }
            return true;
        }
        private Vector3 MilitaryRoof(BaseEntity car, LootContainer box)
        {
            var colliders = car.GetComponentsInChildren<Collider>().Where(c => c != null && c.enabled && c.gameObject.activeInHierarchy && !c.isTrigger &&
                c.GetComponentInParent<BasePlayer>() == null && c.GetComponentInParent<LootContainer>() == null &&
                (c.GetComponentInParent<BaseEntity>() == car || c.GetComponentInParent<BaseEntity>()?.GetParentEntity() == car)).ToArray();
            var candidates = new List<Vector3>();
            float halfX = box.bounds.extents.x, halfZ = box.bounds.extents.z;
            // Ray against the actual carrier's colliders, along its up axis, never another crate/NPC or a world AABB roof guess.
            for (float z = -3; z <= 3; z += .5f)
            {
                var heights = new List<float>();
                foreach (var offset in new[] { Vector3.zero, new Vector3(-halfX,0,-halfZ), new Vector3(-halfX,0,halfZ), new Vector3(halfX,0,-halfZ), new Vector3(halfX,0,halfZ) })
                {
                    var ray = new Ray(car.transform.TransformPoint(new Vector3(offset.x, 7, z + offset.z)), -car.transform.up);
                    float top = float.NegativeInfinity;
                    foreach (var collider in colliders)
                        if (collider.Raycast(ray, out var hit, 9) && Vector3.Dot(hit.normal, car.transform.up) >= .94f)
                            top = Math.Max(top, car.transform.InverseTransformPoint(hit.point).y);
                    heights.Add(top);
                }
                if (heights.Any(float.IsNegativeInfinity) || heights.Min() < .7f || heights.Max() > 6 || heights.Max() - heights.Min() > .22f) continue;
                var local = new Vector3(-box.bounds.center.x, heights.Max() - (box.bounds.center.y - box.bounds.extents.y) + .12f, z - box.bounds.center.z);
                if (!MilitaryClearLocal(car, box, local)) continue;
                var worldCenter = car.transform.TransformPoint(local + box.bounds.center);
                bool occupied = Physics.OverlapBox(worldCenter, box.bounds.extents + Vector3.one * .08f, car.transform.rotation,
                    Rules.VehicleObstacleMask | Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore).Any(c =>
                    c != null && c.GetComponentInParent<LootContainer>() != box && !colliders.Contains(c) &&
                    !(c.GetComponentInParent<ScientistNPC>() is ScientistNPC npc && Find(npc)?.Event == Current.Id));
                if (!occupied) candidates.Add(local);
            }
            if (candidates.Count == 0) throw new Exception("no clear supported roof for " + car.ShortPrefabName);
            return candidates.OrderByDescending(p => p.y).ThenBy(p => Math.Abs(p.z)).First();
        }
        private void SpawnMilitaryCargo(TierSpec tier, int i)
        {
            var cars = Enumerable.Range(0, tier.Vehicles.Length).Where(i => tier.Vehicles[i] == "transport" || tier.Vehicles[i] == "vendor" || tier.Vehicles[i] == "escort")
                .OrderBy(i => tier.Vehicles[i] == "escort" ? 0 : tier.Vehicles[i] == "vendor" ? 1 : 2).Select(i => Current.Cars[i]).ToArray();
            if (cars.Length == 0 || tier.Boxes > cars.Length * 2) throw new Exception("Military roof allocation unavailable");
            var box = Spawn(MilitaryPrefab, center + Vector3.up * 3, "box") as LootContainer;
            if (box == null) throw new Exception("Military crate prefab invalid");
            Current.MilitaryBoxes.Add(box.net.ID.Value);
            bool bound = false; var reasons = new List<string>();
            for (int attempt = 0; attempt < cars.Length; attempt++)
            {
                int index = (i + attempt) % cars.Length; var car = Entity(cars[index]);
                try { BindCargo(box, car, MilitaryRoof(car, box)); bound = true; break; }
                catch (Exception ex) { reasons.Add("carSlot=" + Current.Cars.IndexOf(cars[index]) + ":" + ex.Message); }
            }
            if (!bound) throw new Exception("Military crate " + (i + 1) + "/" + tier.Boxes + " cannot attach: " + string.Join("; ", reasons));
            box.isLootable = false; FillMilitaryBonus(box); box.SendNetworkUpdate();
        }
        private void DisableVendor(TravellingVendor vendor)
        {
            vendor.DoAI = false;
            foreach (string name in new[] { "UpdateObstacles", "UpdateMarker", "BuildingCheck", "NightCheck", "CheckForSplineStart" })
            {
                var method = AccessTools.Method(typeof(TravellingVendor), name, Type.EmptyTypes);
                if (method != null) vendor.CancelInvoke((Action)Delegate.CreateDelegate(typeof(Action), vendor, method));
            }
            foreach (string name in new[] { "mapMarkerInstance", "preventBuildingInstance" })
            {
                var field = AccessTools.Field(typeof(TravellingVendor), name); var entity = field?.GetValue(vendor) as BaseEntity;
                if (entity != null && !entity.IsDestroyed) entity.Kill(); field?.SetValue(vendor, null);
            }
            foreach (var machine in vendor.GetComponentsInChildren<NPCVendingMachine>()) { machine.inventory?.Clear(); machine.Kill(); }
            foreach (var force in vendor.GetComponentsInChildren<TriggerPlayerForce>()) if (force.gameObject != vendor.gameObject) force.gameObject.SetActive(false);
            foreach (var force in vendor.GetComponentsInChildren<TriggerVehiclePush>()) if (force.gameObject != vendor.gameObject) force.gameObject.SetActive(false);
        }
        private bool SyncCombat(bool force = false)
        {
            if (Current == null) return false;
            if (Current.Phase == Phase.Looting || !force && Now < nextCombatSync) return true;
            nextCombatSync = Now + 1;
            return MobileEventCombat?.Call("UpdateEvent", Current.Id, center, Current.Phase == Phase.Battle, Current.Members.ToArray()) is bool ok && ok;
        }
        private bool ClaimActor(BasePlayer player, BaseEntity target, HitInfo hit)
        {
            if (cleaning || Current == null || boardingRecovery || Now < nextDismountAttempt || Current.Phase != Phase.Patrol || Current.PatrolSeconds >= 3600 || target == null || !Direct(player, hit) ||
                Vector3.Distance(player.transform.position, target.transform.position) > 100 || Vector3.Distance(player.transform.position, center) > 150) return false;
            nextDismountAttempt = Now + 2;
            if (!PlanDeployment(out var landings)) { if (Now >= nextDismountReport) { nextDismountReport = Now + 30; PrintWarning("Dismount preflight deferred; " + dismountStatus); } player.ChatMessage("当前路段无法让全部守军安全下车，车队继续巡逻；请稍后再攻击认领。"); return false; }
            var members = new HashSet<ulong> { player.userID }; if (player.Team != null) foreach (var id in player.Team.members) members.Add(id);
            if (!Rules.Claim(Current, members)) return false;
            StopPatrolDriver();
            if (!ApplyDeployment(landings)) { player.ChatMessage("守军本次下车未成功，活动保留，请稍后重试。"); return false; }
            ResetPatrolWaits();
            foreach (var record in ConvoyRecords(Current.Id).Select(x => x.Value).Where(x => x.Kind != "corpse")) { record.Members = members.ToList(); MarkConvoyRecord(record); }
            if (!Save() || !SyncCombat(true)) { Finish("无法保存或同步认领"); return false; }
            UpdateMarkers(); PrintToChat(CurrentTier.Name + "装甲车队已被队伍认领，战区150米；守军和Boss全清后开主箱。"); return true;
        }
        private object TryClaimMobileEvent(string eventId, BasePlayer attacker, BaseEntity target, HitInfo hit)
        {
            if (Current?.Id != eventId) return false;
            if (Current.Phase == Phase.Patrol) ClaimActor(attacker, target, hit);
            return Fighter(attacker);
        }
        private void OnMobileBossDefeated(string eventId, ulong entityId)
        {
            if (cleaning || Current?.Id != eventId || !Current.Bosses.Contains(entityId) || !Current.DefeatedBosses.Add(entityId)) return;
            Save(); TryComplete();
        }
        private void OnMobileCombatFailure(string eventId, string reason)
        { if (Current?.Id == eventId && !cleaning) Finish("战斗组件失败：" + reason); }
        private void TryComplete()
        {
            if (cleaning || Current == null || !Rules.BeginSettlement(Current, MobileEventCombat?.Call("CanComplete", Current.Id) is bool done && done)) return;
            Save(); if (!SyncCombat(true)) { Finish("无法同步结算状态"); return; } CompleteMainRewards();
        }
        private double nextSettlementAttempt;
        private string settlementStatus;
        private void CompleteMainRewards()
        {
            if (cleaning || Current?.Phase != Phase.Settling || Now < nextSettlementAttempt) return;
            nextSettlementAttempt = Now + 5;
            if (!RewardsReady()) { settlementStatus = "奖励接口暂不可用，货箱保留锁定"; return; }
            var boxes = Current.Boxes.Select(Entity).OfType<LootContainer>().ToArray();
            if (boxes.Length != CurrentTier.Boxes) { settlementStatus = "主箱丢失，需要维护核对，禁止重建"; return; }
            var military = Current.MilitaryBoxes.Select(Entity).OfType<LootContainer>().ToArray();
            if (military.Length != CurrentTier.Boxes) { settlementStatus = "军事箱丢失，需要维护核对，禁止重建"; return; }
            if (!Current.RareGranted)
            {
                if (!(MobileEventRewards.Call("GrantCompletion", Current.Id, Current.Tier, boxes) is bool granted && granted))
                { settlementStatus = "奖励接口未完成，请检查其receipt日志，保留锁箱且不重抽"; return; }
                Current.RareGranted = true; if (!Save()) return;
            }
            if (!(MobileEventCombat.Call("CompleteEvent", Current.Id) is bool completed && completed))
            { settlementStatus = "战斗掉落延长接口未完成，保留主箱"; return; }
            if (!Rules.OpenRewards(Current, Now) || !Save()) return;
            foreach (var box in boxes.OfType<HackableLockedCrate>()) SetCrate(box, true);
            foreach (var box in military) { box.isLootable = true; box.SendNetworkUpdate(); }
            settlementStatus = null; UpdateMarkers(); PrintToChat(CurrentTier.Name + "装甲车队已全清，主箱与车顶军事箱已解锁，搜刮20分钟。");
        }
        private void PrepareEmptyCar(ModularCar car)
        {
            if (!spawning || FindExact(car)?.Kind != "car" || FindExact(car)?.Event != Current?.Id)
                throw new InvalidOperationException("Only a newly spawned registered convoy car may be prepared");
            // Item.Remove alone is deferred and leaves its parent/socket state behind until the item manager runs.
            foreach (var module in car.Inventory.ModuleContainer.itemList.ToArray()) car.Inventory.RemoveAndDestroy(module);
            if (car.Inventory.ModuleContainer.itemList.Count != 0 || car.NumAttachedModules != 0)
                throw new Exception("New convoy car did not become an empty chassis");
        }
        private void AddModule(ModularCar car, string shortname, int socket)
        {
            var item = ItemManager.CreateByName(shortname);
            if (item == null) throw new Exception("Unknown vehicle module: " + shortname);
            if (car.TryAddModule(item, socket)) return;
            item.RemoveFromContainer(); item.Remove();
            throw new Exception("Could not attach " + shortname + " at socket " + socket);
        }
        private BaseEntity Spawn(string prefab, Vector3 pos, string kind, Quaternion? rotation = null)
        {
            var e = GameManager.server.CreateEntity(prefab, pos, rotation ?? Quaternion.identity);
            if (e == null) throw new Exception(prefab);
            var run = Current;
            var record = new Record { Event = run.Id, Prefab = e.PrefabName, Kind = kind, Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) };
            e.OwnerID = record.Token; e.enableSaving = true; pending[e] = record;
            try
            {
                if (e is TravellingVendor vendor) vendor.DoAI = false;
                if (kind == "car" && e is ModularCar car)
                {
                    // Replace the instance field, never mutate the prefab's shared settings object.
                    // Native ServerInit otherwise installs random modules and schedules admin fuel/component bonuses.
                    var preset = AccessTools.Field(typeof(ModularCar), "spawnSettings");
                    if (preset == null) throw new MissingFieldException("ModularCar.spawnSettings");
                    preset.SetValue(car, new ModularCar.SpawnSettings { useSpawnSettings = false });
                }
                if (e is LootContainer loot) { loot.minSecondsBetweenRefresh = 0; loot.maxSecondsBetweenRefresh = 0; }
                if (e is HackableLockedCrate crate) { crate.shouldDecay = false; crate.shouldParent = false; }
                if (kind == "marker") { e.enableSaving = false; if (e is VendingMachineMapMarker vending) vending.enabled = false; }
                e.Spawn();
                if (!ReferenceEquals(Current, run) || cleaning || unloading || !healthy || e.IsDestroyed) throw new Exception("Convoy spawn context changed");
                if (record.Id == 0 || !ledger.Entities.TryGetValue(record.Id, out var attached) || !ReferenceEquals(attached, record)) Attach(e, record);
                if (e is LootContainer box)
                {
                    box.CancelInvoke(box.SpawnLoot);
                    if (box.inventory == null || box.inventory.itemList.Count == 0) throw new Exception("Reward pool produced empty cargo; attempted=" + record.Populated + "; inventory=" + (box.inventory != null) + "; capacity=" + (box.inventory?.capacity ?? -1) + "; initialLoot=" + box.initialLootSpawn);
                    record.Filled = true; MarkConvoyRecord(record); if (!Save()) throw new Exception("Cargo population state was not committed");
                }
                return e;
            }
            catch { if (!e.IsDestroyed) e.Kill(); throw; }
            finally { pending.Remove(e); }
        }
        private void Attach(BaseEntity e, Record record)
        {
            if (e.net == null) throw new Exception("Missing entity ID");
            record.Id = e.net.ID.Value; e.OwnerID = record.Token;
            TrackConvoyRecord(record); live[record.Id] = e; IndexContainers(e);
            if (record.Kind == "npc") npcHistory[e] = record;
            if (record.Kind == "npc" || record.Kind == "car" || record.Kind == "part" || record.Kind == "box") nextContactRefresh = 0;
            if (!Save()) throw new Exception("Entity registration not durable");
        }
        private void RegisterChildren(ConvoyDeployment plan, BaseEntity car)
        {
            if (car == null || car.IsDestroyed) throw new Exception("Convoy child registration vehicle missing");
            if (IsOurBoss(car)) return;
            if (FindExact(car)?.Event != plan.Run.Id) throw new Exception("Convoy registration carrier ownership changed");
            var children = car.GetComponentsInChildren<BaseEntity>();
            if (children.Length > 128 || plan.Remaining + children.Length > 128) throw new Exception("Convoy child registration queue limit exceeded");
            foreach (var child in children)
            {
                if (child == null || child.net == null || FindExact(child) != null) continue;
                ulong id = child.net.ID.Value; string prefab = child.PrefabName;
                plan.Parts.Enqueue(() => RegisterConvoyChild(plan, car, child, id, prefab));
            }
        }
        private void RegisterConvoyChild(ConvoyDeployment plan, BaseEntity car, BaseEntity child, ulong id, string prefab)
        {
            EnsureConvoyDeployment(plan);
            if (child == null || child.IsDestroyed || child.net == null || child.net.ID.Value != id || child.PrefabName != prefab) throw new Exception("Convoy child identity changed");
            if (car == null || car.IsDestroyed || FindExact(car)?.Event != plan.Run.Id || !child.transform.IsChildOf(car.transform)) throw new Exception("Convoy child detached before registration");
            if (FindExact(child) != null) return;
            var playerParent = child.GetComponentInParent<BasePlayer>();
            if (playerParent != null && !playerParent.IsNpc || child is HeldEntity held && held.GetOwnerPlayer() != null && !held.GetOwnerPlayer().IsNpc) return;
            Attach(child, new Record { Event = plan.Run.Id, Kind = "part", Prefab = prefab, Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) });
        }
        private BaseEntity Entity(ulong id) { if (live.TryGetValue(id, out var e)) return e; return Current?.Bosses.Contains(id) == true ? BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity : null; }
        private bool IsOurBoss(BaseEntity e) => e?.net != null && Current?.Bosses.Contains(e.net.ID.Value) == true;
        private Record FindExact(BaseEntity e)
        {
            if (!mapBound) return null;
            if (ReferenceEquals(e, null)) return null;
            if (pending.TryGetValue(e, out var p)) return p;
            if (npcHistory.TryGetValue(e, out var history)) return history;
            if (e.net != null && ledger != null && ledger.Entities.TryGetValue(e.net.ID.Value, out var r) && e.OwnerID == r.Token) return r;
            return null;
        }
        private Record Find(BaseEntity e)
        {
            for (int i = 0; e != null && i < 8; i++, e = e.GetParentEntity()) { var r = FindExact(e); if (r != null) return r; }
            return null;
        }
        private BaseEntity ObstacleEntity(Collider collider)
        {
            var e = collider.GetComponentInParent<BaseEntity>();
            for (var parent = e; parent != null; parent = parent.GetParentEntity())
                if (parent is BuildingBlock || parent is BasePlayer || parent is BaseVehicle || parent is HotAirBalloon || parent is BradleyAPC) return parent;
            return e;
        }
        private bool Blocked(Vector3 pos, Vector3 tangent, BaseEntity own,bool allowImmediate=false)
        {
            blockingEntity = null;
            var candidates = new List<BaseEntity>();
            // Same 3.4m width / 9m length as the conservative chassis hull; lower vertically to notice crouched/sleeping people.
            foreach (var collider in Physics.OverlapBox(pos + Vector3.up * 1.25f, new Vector3(1.7f, 1.2f, 4.5f), Quaternion.LookRotation(tangent), Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore))
            {
                if(TransitCollider(collider))continue;
                var e = ObstacleEntity(collider);
                if (e == null || (Find(e) != null || IsOurBoss(e)) || IsPassing(e) || !(e is BasePlayer || e is BaseVehicle || e is HotAirBalloon || e is BuildingBlock || e is StorageContainer || ImmediatePassTarget(e))) continue;
                if(allowImmediate && TryImmediatePass(e))continue;
                candidates.Add(SupportedPassTarget(e) ?? e);
            }
            blockingEntity = Rules.PreferExisting(candidates, waitingPassTarget);
            if (blockingEntity == null) return false;
            ledger.LastBlockReason = "dynamic " + DescribeBlocker(blockingEntity, blockingEntity.transform.position, own) + " probe=" + FormatPosition(pos);
            return true;
        }
        private static string FormatPosition(Vector3 p) => "(" + p.x.ToString("F1") + "," + p.y.ToString("F1") + "," + p.z.ToString("F1") + ")";
        private string DescribeBlocker(BaseEntity entity, Vector3 position, BaseEntity car)
        {
            return "entity=" + (entity == null ? "none/static-world" : entity.GetType().Name + ":" + entity.ShortPrefabName) +
                " at=" + FormatPosition(position) + " probeCar=" + (car?.net == null || Current == null ? "spawn" : Current.Cars.IndexOf(car.net.ID.Value).ToString()) + " relative=" + (car == null ? "spawn-probe" : FormatPosition(car.transform.InverseTransformPoint(position)));
        }
        // Per-probe classification of a native generated road mesh, not a global collider exception.
        // Integrate the measured normals between adjacent road samples; smooth curves need not match the spline pitch.
        private static bool RoadSurfaceLink(Vector3 a,Vector3 aNormal,Vector3 b,Vector3 bNormal)
        {
            float slopeX=-(aNormal.x/aNormal.y+bNormal.x/bNormal.y)*.5f;
            float slopeZ=-(aNormal.z/aNormal.y+bNormal.z/bNormal.y)*.5f;
            float expectedRise=slopeX*(b.x-a.x)+slopeZ*(b.z-a.z);
            return Math.Abs((b.y-a.y)-expectedRise)<=.2f;
        }
        private static bool NativeRoadSurface(Collider collider)
        {
            return collider is MeshCollider && collider.gameObject.name=="Road Mesh" && collider.transform.parent!=null &&
                collider.transform.parent.name.StartsWith("Road ",StringComparison.Ordinal) && collider.GetComponentInParent<BaseEntity>()==null;
        }
        private static bool SupportedRoadSurface(Collider collider,Vector3 point,Vector3 tangent,Vector3 extents)
        {
            if(!NativeRoadSurface(collider))return false;
            if(tangent.sqrMagnitude<.9f || Mathf.Abs(tangent.normalized.y)>.25f)return false;
            Vector3 forward=tangent.normalized,side=Vector3.Cross(Vector3.up,forward).normalized;
            var hits=new Vector3[3,5];var normals=new Vector3[3,5];
            for(int x=0;x<3;x++)
            for(int z=0;z<5;z++)
            {
                Vector3 nominal=point+side*((x-1)*extents.x)+forward*((z-2)*extents.z*.5f);
                if(!collider.Raycast(new Ray(nominal+Vector3.up*2,Vector3.down),out var hit,4) || hit.normal.y<.94f ||
                    WaterLevel.Test(hit.point+Vector3.up*.15f,true,true,null))return false;
                // A remote elevated deck cannot qualify. All other samples must form a supported smooth surface linked to this anchor.
                if(x==1 && z==2 && Math.Abs(hit.point.y-point.y)>.5f)return false;
                hits[x,z]=hit.point;normals[x,z]=hit.normal;
                if(z>0 && !RoadSurfaceLink(hits[x,z-1],normals[x,z-1],hit.point,hit.normal))return false;
                if(x>0 && !RoadSurfaceLink(hits[x-1,z],normals[x-1,z],hit.point,hit.normal))return false;
            }
            return true;
        }

        private bool SolidObstacle(BaseEntity car, Vector3 pos, Vector3 tangent,bool allowImmediate=false)
        {
            // Broad hull overlap includes the proposed motion endpoint. At <=6m/s and .25s ticks the hull overlaps the previous hull.
            foreach (var collider in Physics.OverlapBox(pos + Vector3.up * 1.7f, new Vector3(1.7f, 0.85f, 4.5f), Quaternion.LookRotation(tangent), Rules.VehicleObstacleMask, QueryTriggerInteraction.Ignore))
            {
                if (collider is TerrainCollider || TransitCollider(collider) || SupportedRoadSurface(collider,pos,tangent,new Vector3(1.7f,.85f,4.5f))) continue;
                var entity = ObstacleEntity(collider);
                if (entity != null && (Find(entity) != null || IsOurBoss(entity) || IsPassing(entity))) continue;
                if(allowImmediate && TryImmediatePass(entity))continue;
                blockingEntity = entity; blockingCollider=collider;
                ledger.LastBlockReason = "solid collider=" + collider.GetType().Name + " layer=" + LayerMask.LayerToName(collider.gameObject.layer) +
                    " mesh=" + (collider is MeshCollider mesh && mesh.sharedMesh != null ? mesh.sharedMesh.name : "n/a") + " " +
                    DescribeBlocker(entity, collider.bounds.center, car) + " probe=" + FormatPosition(pos);
                return true;
            }
            return false;
        }
        private static HotAirBalloon BalloonParent(BaseEntity entity)
        {
            for(int i=0;entity!=null && i<12;i++,entity=entity.GetParentEntity())
                if(entity is HotAirBalloon balloon)return balloon;
            return null;
        }
        private IEnumerable<BasePlayer> BalloonPassengers(HotAirBalloon balloon)
        {
            // Native balloon riders stand in TriggerParentEnclosed; they have no mount/seat.
            return balloon.GetComponentsInChildren<BasePlayer>(true)
                .Where(p=>p!=null && !p.IsNpc && ReferenceEquals(BalloonParent(p),balloon));
        }
        private IEnumerable<TriggerHurtNotChild> BalloonCrushTriggers(HotAirBalloon balloon)
        {
            return (balloon.crushTriggers ?? new GameObject[0]).Where(g=>g!=null)
                .SelectMany(g=>g.GetComponentsInChildren<TriggerHurtNotChild>(true))
                .Where(t=>t!=null && ReferenceEquals(BalloonParent(t.SourceEntity),balloon));
        }
        private BaseEntity SupportedPassTarget(BaseEntity target)
        {
            if (target is BasePlayer player)
            {
                if (player.IsNpc) return null;
                var balloon = BalloonParent(player); if(balloon!=null)return balloon;
                var mounted = player.GetMountedVehicle();
                if (mounted != null) return mounted is ModularCar || mounted is TrainCar ? mounted : null;
                return player;
            }
            return target is ModularCar || target is TrainCar || target is HotAirBalloon ? target : null;
        }
        private bool IsPassing(BaseEntity entity) => entity != null && !(entity is BuildingBlock) && passes.Any(p => p.Members.Any(member => IsPartOf(entity, member)));
        private void TryPassObstacle(BaseEntity obstacle)
        {
            if(ImmediatePassTarget(obstacle)){TryImmediatePass(obstacle);return;}
            if (Current?.Phase != Phase.Patrol || !healthy || !patched) return;
            var target = SupportedPassTarget(obstacle);
            PruneObstacleWaits();
            if (target == null || Find(target) != null) { waitingPassTarget = null; waitingPassSince = 0; return; }
            var existing = passes.FirstOrDefault(p => ReferenceEquals(p.Target, target));
            if (existing != null) { RefreshPassPairs(existing); return; }
            double observed=ObserveObstacleWait(target);
            waitingPassTarget=target;waitingPassSince=Now-observed;
            if (!Rules.MayPass(Current.Phase, true, observed) || !PassCapacity(false)) return;
            var state = new PassState { Target = target, StartDistance = distance };
            state.Members.Add(target); passes.Add(state); RefreshPassPairs(state);
            if (state.Pairs.Count == 0) { ReleasePass(state); return; }
            Puts("Temporary precise collision pass enabled after 8s for " + target.GetType().Name + " at=" + FormatPosition(target.transform.position) + "; pairCount=" + state.Pairs.Count);
        }
        // Frame-scoped only: a newly rebuilt collider is rediscovered on the next simulation frame.
        private int passColliderFrame = -1;
        private string passColliderEvent;
        private Collider[] passOwnColliders = Array.Empty<Collider>();
        private static bool RelevantPassCollider(Collider collider)
        {
            if(collider==null || !collider.enabled || !collider.gameObject.activeInHierarchy)return false;
            if(!collider.isTrigger)return true;
            // These native volumes only convey logical zone membership, never contact force.
            // Unknown triggers remain covered: do not silently drop force/parent/hurt/rail semantics.
            var trigger=collider.GetComponent<TriggerBase>();
            if(trigger==null)return true;
            for(var type=trigger.GetType();type!=null;type=type.BaseType)
                if(type.Name=="TriggerRadiation" || type.Name=="TriggerSafeZone" || type.Name=="TriggerSafeZoneOverride" ||
                    type.Name=="TriggerBanditZone" || type.Name=="TriggerHostileWarningZone" || type.Name=="TriggerNoRespawnZone")return false;
            return true;
        }
        private Collider[] PassOwnColliders()
        {
            if(Current==null)return Array.Empty<Collider>();
            if(passColliderFrame==Time.frameCount && passColliderEvent==Current.Id)return passOwnColliders;
            passColliderFrame=Time.frameCount;passColliderEvent=Current.Id;
            return passOwnColliders=Current.Cars.Where(id=>!Current.DefeatedBosses.Contains(id)).Select(Entity)
                .Where(e=>e!=null && !e.IsDestroyed).SelectMany(e=>e.GetComponentsInChildren<Collider>(true))
                .Where(c=>RelevantPassCollider(c) && (!(ObstacleEntity(c) is BasePlayer player) ||
                    player.IsNpc && Find(player)?.Kind=="npc" && Find(player)?.Event==Current.Id)).Distinct().ToArray();
        }
        private static void EnsurePassIgnored(CollisionPair pair, bool newlyRegistered = false)
        {
            if(pair.Own==null || pair.Other==null || !pair.Own.enabled || !pair.Other.enabled ||
                !pair.Own.gameObject.activeInHierarchy || !pair.Other.gameObject.activeInHierarchy)return;
            // Unity can reset per-collider ignore state on disable/re-enable. Repair only that transition.
            bool ignored=Physics.GetIgnoreCollision(pair.Own,pair.Other);
            if(ignored && !newlyRegistered)return;
            if(!ignored)Physics.IgnoreCollision(pair.Own,pair.Other,true);
            pair.TargetTrigger?.OnTriggerExit(pair.Own);
        }
        private static bool BeginPassRefresh(PassState state, int frame)
        {
            if(state.RefreshedFrame==frame)return false;
            state.RefreshedFrame=frame;return true;
        }
        private void RefreshPassPairs(PassState state)
        {
            if(!BeginPassRefresh(state,Time.frameCount))return;
            if(state.Fixed){RefreshFixedPassPairs(state);return;}
            if (Current == null || state.Target == null || state.Target.IsDestroyed) return;
            // Only Patrol can expand an exception to newly added colliders/passengers. A parked battle keeps existing overlapping pairs only.
            if (Current.Phase != Phase.Patrol) { MaintainPassPairs(state); return; }
            if (state.Target is BaseVehicle car)
            {
                var passengers = new List<BasePlayer>(); car.GetMountedPlayers(passengers);
                foreach (var passenger in passengers.Where(p => p != null && !p.IsNpc)) state.Members.Add(passenger);
            }
            if(state.Target is HotAirBalloon balloon)
                foreach(var passenger in BalloonPassengers(balloon))state.Members.Add(passenger);
            var ownColliders = PassOwnColliders();
            var triggers = new List<TriggerBase>();
            foreach (var hurt in state.Target.GetComponentsInChildren<TriggerHurtNotChild>(true))
                if (IsPartOf(hurt.SourceEntity, state.Target)) triggers.Add(hurt);
            if(state.Target is HotAirBalloon airBalloon)
                triggers.AddRange(BalloonCrushTriggers(airBalloon));
            if (state.Target is TrainCar train)
            {
                if (train.FrontCollisionTrigger != null) triggers.Add(train.FrontCollisionTrigger);
                if (train.RearCollisionTrigger != null) triggers.Add(train.RearCollisionTrigger);
            }
            var otherColliders = state.Members.Where(e => e != null && !e.IsDestroyed)
                .SelectMany(e => e.GetComponentsInChildren<Collider>(true)).Concat(triggers.Select(TriggerCollider)).Where(RelevantPassCollider).Distinct().ToArray();
            foreach (var own in ownColliders)
            foreach (var other in otherColliders)
            {
                if (ReferenceEquals(own, other)) continue;
                string key = own.GetInstanceID() + ":" + other.GetInstanceID();
                if (!collisionPairs.TryGetValue(key, out var pair))
                {
                    pair = new CollisionPair { Own = own, Other = other, OriginalIgnored = Physics.GetIgnoreCollision(own, other), TargetTrigger = triggers.FirstOrDefault(t => ReferenceEquals(TriggerCollider(t), other)) };
                    collisionPairs[key] = pair;
                    EnsurePassIgnored(pair,true);
                }
                pair.Users.Add(state); state.Pairs.Add(key);
                EnsurePassIgnored(pair);
            }
        }
        private static Collider TriggerCollider(TriggerBase trigger) => trigger is TriggerTrainCollisions train ? train.triggerCollider : trigger is TriggerHurtNotChild hurt ? hurt.triggerCollider : null;
        private void MaintainPassPairs(PassState state)
        {
            foreach (var key in state.Pairs)
                if (collisionPairs.TryGetValue(key, out var pair) && pair.Own != null && pair.Other != null && pair.Own.enabled && pair.Other.enabled && pair.Own.gameObject.activeInHierarchy && pair.Other.gameObject.activeInHierarchy)
                { EnsurePassIgnored(pair); }
        }
        private bool PassOverlaps(PassState state)
        {
            foreach (var key in state.Pairs)
                if (collisionPairs.TryGetValue(key, out var pair) && pair.Own != null && pair.Other != null && pair.Own.enabled && pair.Other.enabled && pair.Own.gameObject.activeInHierarchy && pair.Other.gameObject.activeInHierarchy && pair.Own.bounds.Intersects(pair.Other.bounds)) return true;
            return false;
        }
        private bool PassCapacity(bool fixedPass) { return passes.Count(p=>!p.Immediate && p.Fixed==fixedPass)<(fixedPass ? 64 : 8); }
        private double nextImmediateCapacityWarning;
        private bool ImmediatePassTarget(BaseEntity entity)
        {
            if(entity==null || entity.IsDestroyed || Find(entity)!=null || IsOurBoss(entity))return false;
            if(entity is BasePlayer player)
            {
                if(player.IsDead() || player.GetMounted()!=null || BalloonParent(player)!=null)return false;
                if(!player.IsNpc)return true;
                // Exact native roadside scientist only; owned/event guards and other NPC prefabs remain excluded.
                return player is ScientistNPC && player.OwnerID==0 && player.ShortPrefabName=="scientistnpc_junkpile_pistol";
            }
            // Native, unowned wild animals only; named event NPC/Boss prefabs and all vehicles are excluded.
            return (entity is BaseNpc || entity is Rust.Ai.Gen2.BaseNPC2) && entity.OwnerID==0 &&
                new[]{"boar","bear","polarbear","wolf","stag","chicken"}.Contains(entity.ShortPrefabName);
        }
        private bool TryImmediatePass(BaseEntity entity)
        {
            if(Current?.Phase!=Phase.Patrol || !healthy || !patched || !ImmediatePassTarget(entity))return false;
            var existing=passes.FirstOrDefault(p=>ReferenceEquals(p.Target,entity));
            if(existing!=null){RefreshPassPairs(existing);return existing.Pairs.Count>0;}
            if(passes.Count(p=>p.Immediate)>=256)
            {ledger.LastBlockReason="immediate-pass safety capacity reached (256 distinct actors)";
                if(Now>=nextImmediateCapacityWarning){nextImmediateCapacityWarning=Now+30;Puts(ledger.LastBlockReason+"; exact collision pairs remain bounded, patrol waits for separation");}
                return false;}
            var state=new PassState{Target=entity,Immediate=true,StartDistance=distance};state.Members.Add(entity);
            passes.Add(state);RefreshPassPairs(state);
            if(state.Pairs.Count==0){ReleasePass(state);return false;}
            return true;
        }
        private bool FixedPassActive => passes.Any(p=>p.Fixed);
        private bool FixedColliderPassing(Collider collider) => collider!=null && passes.Any(p=>p.Fixed && ReferenceEquals(p.FixedCollider,collider));
        private bool TryPassFixedObstacle(Collider collider)
        {
            if(Current?.Phase!=Phase.Patrol || !healthy || !patched || !CanTransitCollider(collider))return false;
            var existing=passes.FirstOrDefault(p=>p.Fixed && ReferenceEquals(p.FixedCollider,collider));
            if(existing!=null){RefreshPassPairs(existing);return true;}
            if(!PassCapacity(true))return false;
            // Every car must have real terrain/road beneath it before any fixed exception is installed.
            var extents=DetourExtents();
            for(int i=0;i<Current.Cars.Count;i++)
            {
                if(Current.DefeatedBosses.Contains(Current.Cars[i]))continue;
                float p=Rules.CarDistance(distance,travelDirection,i);
                if(!DetourSupport(RoutePoint(p),RouteTangent(p),extents))return false;
            }
            var state=new PassState{Fixed=true,FixedCollider=collider,StartDistance=distance};
            passes.Add(state);RefreshFixedPassPairs(state);
            if(state.Pairs.Count==0){ReleasePass(state);return false;}
            UpdateMarkers();Puts("Convoy fixed obstacle pass: "+DetourColliderLabel(collider)+"; exact pairs="+state.Pairs.Count);
            return true;
        }
        private void RefreshFixedPassPairs(PassState state)
        {
            if(Current==null || !RelevantPassCollider(state.FixedCollider))return;
            if(Current.Phase!=Phase.Patrol){MaintainPassPairs(state);return;}
            var other=state.FixedCollider;
            foreach(var own in PassOwnColliders())
            {
                if(ReferenceEquals(own,other))continue;
                string key=own.GetInstanceID()+":"+other.GetInstanceID();
                if(!collisionPairs.TryGetValue(key,out var pair))
                {pair=new CollisionPair{Own=own,Other=other,OriginalIgnored=Physics.GetIgnoreCollision(own,other),TargetTrigger=other.GetComponent<TriggerHurtNotChild>() ?? (TriggerBase)other.GetComponent<TriggerTrainCollisions>()};collisionPairs[key]=pair;EnsurePassIgnored(pair,true);}
                pair.Users.Add(state);state.Pairs.Add(key);EnsurePassIgnored(pair);
            }
        }
        private void ReleasePass(PassState state)
        {
            foreach (var key in state.Pairs)
            {
                if (!collisionPairs.TryGetValue(key, out var pair)) continue;
                pair.Users.Remove(state);
                if (pair.Users.Count != 0) continue;
                if (pair.Own != null && pair.Other != null) Physics.IgnoreCollision(pair.Own, pair.Other, pair.OriginalIgnored);
                collisionPairs.Remove(key);
            }
            passes.Remove(state);
        }
        private void UpdatePasses()
        {
            PruneObstacleWaits();
            foreach (var state in passes.ToArray())
            {
                if(state.Fixed)
                {
                    RefreshPassPairs(state);
                    if((state.FixedCollider==null || Current==null || DetourRules.FixedPassCleared(distance,state.StartDistance,travelDirection,Current.Cars.Count)) && !PassOverlaps(state))
                    {ReleasePass(state);UpdateMarkers();}
                    continue;
                }
                if (state.Target == null || state.Target.IsDestroyed) { if (!PassOverlaps(state)) ReleasePass(state); continue; }
                RefreshPassPairs(state);
                bool passed = Current == null || travelDirection * (distance - state.StartDistance) >= (Current?.Cars.Count ?? 3) * 12 + 14 || Vector3.Distance(state.Target.transform.position, center) > Math.Max(80, (Current?.Cars.Count ?? 3) * 12);
                bool stopped = Current == null || Current.Phase != Phase.Patrol;
                if ((passed || stopped) && !PassOverlaps(state))
                { ReleasePass(state); Puts("Restored original collision pairs after full separation for " + state.Target.GetType().Name); }
            }
        }
        private void ReleasePassesAfterOwnedCarsDestroyed()
        {
            // Finish destroys only registered convoy cars before releasing pairs. Their removed colliders cannot fling a still-overlapping target.
            foreach (var state in passes.ToArray()) ReleasePass(state);
            waitingPassTarget = null; waitingPassSince = 0; obstacleWaits.Clear();
        }
        private bool IsPartOf(BaseEntity entity, BaseEntity root)
        {
            for (int i = 0; entity != null && i < 12; i++, entity = entity.GetParentEntity()) if (ReferenceEquals(entity, root)) return true;
            return false;
        }
        private bool SafeGround(Vector3 probe, BaseEntity target, out Vector3 ground)
        {
            ground = Vector3.zero;
            foreach (var hit in Physics.RaycastAll(probe + Vector3.up * 1.5f, Vector3.down, 3f, Rules.VehicleObstacleMask, QueryTriggerInteraction.Ignore).OrderBy(x => x.distance))
            {
                var e = ObstacleEntity(hit.collider); if (e != null && IsPartOf(e, target)) continue;
                if (e != null || hit.normal.y < 0.95f || WaterLevel.Test(hit.point + Vector3.up * 0.05f, true, true, target)) return false;
                ground = hit.point; return true;
            }
            return false;
        }
        private bool SweepClear(BaseEntity target, Vector3 side, bool vehicle)
        {
            Vector3 origin = target.transform.position;
            if (!SafeGround(origin, target, out var initial)) return false;
            if (!vehicle && Math.Abs(initial.y - origin.y) > 0.25f) return false;
            Vector3 forward = target.transform.forward; forward.y = 0; forward.Normalize();
            Vector3 right = target.transform.right; right.y = 0; right.Normalize();
            float halfX = vehicle ? Math.Max(1f, target.bounds.extents.x) : 0.6f;
            float halfZ = vehicle ? Math.Max(2f, target.bounds.extents.z) : 0.6f;
            // Check every half metre and all four footprint corners, not merely the destination.
            for (float step = 0; step <= SideClearance; step += 0.5f)
            foreach (float x in new[] { -halfX, halfX })
            foreach (float z in new[] { -halfZ, halfZ })
            {
                Vector3 probe = origin + side * step + right * x + forward * z;
                if (!SafeGround(probe, target, out var ground) || Math.Abs(ground.y - initial.y) > 0.2f) return false;
            }
            RaycastHit[] sweep; Collider[] startOverlap, destination;
            if (vehicle)
            {
                Vector3 center = target.transform.TransformPoint(target.bounds.center), extents = target.bounds.extents + new Vector3(0.15f, 0.05f, 0.15f);
                // The ground-contact underside is checked separately by the footprint rays.
                center += Vector3.up * 0.2f; extents.y = Math.Max(0.35f, extents.y - 0.2f);
                startOverlap = Physics.OverlapBox(center, extents, target.transform.rotation, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                sweep = Physics.BoxCastAll(center, extents, side, target.transform.rotation, SideClearance, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                destination = Physics.OverlapBox(center + side * SideClearance, extents, target.transform.rotation, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
            }
            else
            {
                var player = target as BasePlayer; float radius = BasePlayer.GetRadius() + 0.05f;
                Vector3 lower = origin + Vector3.up * (radius + 0.1f), upper = origin + Vector3.up * Math.Max(radius + 0.1f, player.GetHeight() - radius);
                startOverlap = Physics.OverlapCapsule(lower, upper, radius, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                sweep = Physics.CapsuleCastAll(lower, upper, radius, side, SideClearance, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                destination = Physics.OverlapCapsule(lower + side * SideClearance, upper + side * SideClearance, radius, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
            }
            return !startOverlap.Any(c => !IsPartOf(ObstacleEntity(c), target)) && !sweep.Any(h => !IsPartOf(ObstacleEntity(h.collider), target)) && !destination.Any(c => !IsPartOf(ObstacleEntity(c), target));
        }
        private void TryYieldObstacle(BaseEntity target, Vector3 tangent)
        {
            if(ImmediatePassTarget(target))return; // Walking/sleeping players and native animals are never nudged.
            if (Current?.Phase != Phase.Patrol || !healthy || !patched || target == null || Find(target) != null) return;
            var player = target as BasePlayer; var car = target as ModularCar;
            if (player != null && (player.IsNpc || !player.IsConnected || player.IsDead() || player.IsSleeping() || !player.IsOnGround() || player.IsWounded() || player.isMounted || player.IsSwimming() || player.GetParentEntity() != null)) return;
            if (car != null && (car.AnyMounted() || car.IsFlipped() || car.TowBody == null || car.TowBody.isKinematic || car.TowBody.linearVelocity.magnitude > 0.2f || car.GetWheels().Any(w => w?.wheelCollider == null || !w.wheelCollider.isGrounded))) return;
            if (player == null && car == null) return; // Railway, boats, buildings and other vehicle classes remain hard obstacles.
            if (!pushes.TryGetValue(target, out var state))
            { state = new PushState { Origin = target.transform.position, LastPosition = target.transform.position }; pushes[target] = state; }
            float observed = Vector3.Distance(state.LastPosition, target.transform.position); state.ObservedTravel += observed; state.LastPosition = target.transform.position;
            if (!Rules.MayPush(state.Attempts, Now, state.NextPulse, Math.Max(state.ObservedTravel, Vector3.Distance(state.Origin, target.transform.position)))) return;
            state.NextPulse = Now + 2; // Bound safety-query cost even when neither side is safe.
            tangent.y = 0; tangent.Normalize(); Vector3 side = Vector3.Cross(Vector3.up, tangent).normalized;
            // Prefer the side on which the obstacle already lies, then test the other side.
            if (Vector3.Dot(target.transform.position - center, side) < 0) side = -side;
            if (!SweepClear(target, side, car != null))
            {
                side = -side;
                if (!SweepClear(target, side, car != null))
                { if (!state.SafetyRejected) Puts("Nudge refused: no continuously supported clear 3m side path for " + target.GetType().Name); state.SafetyRejected = true; return; }
            }
            state.SafetyRejected = false; state.Attempts++; state.NextPulse = Now + 2; state.PulsePosition = target.transform.position;
            if (player != null) player.DoPush(side * 0.75f); // Native client force request, deliberately not a distance/teleport promise.
            else
            {
                state.ProtectedUntil = Now + 2;
                Vector3 velocity = car.TowBody.linearVelocity; Vector3 horizontal = new Vector3(velocity.x, 0, velocity.z);
                Vector3 desired = Vector3.ClampMagnitude(horizontal + side * 0.35f, 0.5f);
                car.TowBody.WakeUp(); car.TowBody.AddForce(desired - horizontal, ForceMode.VelocityChange);
            }
            Puts("Requested safe sideways nudge: type=" + target.GetType().Name + " attempt=" + state.Attempts + " observedTravel=" + state.ObservedTravel.ToString("F2") + "m at=" + FormatPosition(target.transform.position));
        }
        private ModularCar ProtectedPushedCar(BaseEntity entity)
        {
            foreach (var pair in pushes)
                if (pair.Key is ModularCar car && car != null && !car.IsDestroyed && pair.Value.ProtectedUntil > Now &&
                    Vector3.Distance(car.transform.position, pair.Value.PulsePosition) <= 2 && IsPartOf(entity, car)) return car;
            return null;
        }
        private string PushSummary()
        {
            float observed = 0; int attempts = 0;
            foreach (var pair in pushes)
            {
                attempts += pair.Value.Attempts;
                observed += pair.Value.ObservedTravel + (pair.Key == null || pair.Key.IsDestroyed ? 0 : Vector3.Distance(pair.Value.LastPosition, pair.Key.transform.position));
            }
            return "activePassTargets=" + passes.Count + " fixedPassCount="+passes.Count(p=>p.Fixed)+" dynamicPassCount="+passes.Count(p=>!p.Fixed && !p.Immediate)+" immediatePassCount="+passes.Count(p=>p.Immediate)+" fixedRemaining=["+string.Join(" | ",passes.Where(p=>p.Fixed).Take(3).Select(p=>DetourColliderLabel(p.FixedCollider)+" overlap="+PassOverlaps(p)))+"] collisionPairs=" + collisionPairs.Count + " nudgeRequests=" + attempts + " observedTargetTravel=" + observed.ToString("F2") + "m (includes voluntary movement)";
        }
        // BEGIN CONVOY DETOUR RULES
        private static class DetourRules
        {
            public static float Lateral(float progress,float length,float offset)
            { if(progress<=0 || progress>=length)return 0; double sine=Math.Sin(Math.PI*progress/length); return offset*(float)(sine*sine); }
            public static bool EndFits(float start,int direction,float length,float roadLength) => (direction==1 || direction==-1) && start>=10 && start<=roadLength-10 && start+direction*length>=10 && start+direction*length<=roadLength-10;
            public static float BlendedHeight(float original,float sampled,float progress,float length)
            {
                float edge=Math.Max(0,Math.Min(progress,length-progress));
                float t=Math.Min(1,edge/8);t=t*t*(3-2*t);
                return original+(sampled-original)*t;
            }
            public static float LimitStep(float step,float longestMovement,float allowed) => longestMovement<=allowed || longestMovement<=0 ? step : step*allowed/longestMovement;
            public static bool TailPassed(float head,float start,int direction,int count,float length) => (head-start)*direction-(count-1)*12>length+12;
            public static bool FixedPassCleared(float head,float start,int direction,int count) => (head-start)*direction>=count*12+14;
            public static bool Ground(float heightDifference,float normalY,bool wet) => Math.Abs(heightDifference)<=.65f && normalY>=.94f && !wet;
        }
        // END CONVOY DETOUR RULES
        private sealed class LocalDetour
        {
            public float Start,Length; public int Direction;
            public Vector3[] Points; public bool Transit,CollectStatic;
            public HashSet<Collider> StaticColliders=new HashSet<Collider>();
        }
        private LocalDetour localDetour;
        private double nextDetourAttempt,nextDetourDiagnostic;
        private string lastDetourFailure,lastDetourDiagnostic;
        private bool DetourFailed(string reason) {lastDetourFailure=reason;return false;}
        private string DetourColliderLabel(Collider c)
        {
            if(c==null)return "none";
            var e=ObstacleEntity(c);
            return c.GetType().Name+"/"+c.name+" layer="+LayerMask.LayerToName(c.gameObject.layer)+" center="+FormatPosition(c.bounds.center)+" ext="+FormatPosition(c.bounds.extents)+" entity="+(e==null ? "static" : e.ShortPrefabName);
        }
        private void ReportDetourFailures(List<string> failures)
        {
            lastDetourDiagnostic=string.Join(" | ",failures.Take(7));
            if(Now<nextDetourDiagnostic)return;
            nextDetourDiagnostic=Now+30;
            Puts("Convoy detour rejected: head="+distance.ToString("F1")+" direction="+travelDirection+" "+lastDetourDiagnostic);
        }
        private const float DetourLength=64;
        private Vector3 DetourExtents()
        {
            // The root vehicle bounds are native physical dimensions. Minimum includes body overhang/margin.
            Vector3 extents=new Vector3(2.2f,1.6f,5.5f);
            foreach(var id in Current.Cars)
            {
                if(Current.DefeatedBosses.Contains(id))continue;
                var car=Entity(id); if(car==null)continue;
                var b=car.bounds;
                extents.x=Math.Max(extents.x,Math.Abs(b.center.x)+b.extents.x+.25f);
                extents.z=Math.Max(extents.z,Math.Abs(b.center.z)+b.extents.z+.25f);
                extents.y=Math.Max(extents.y,(b.center.y+b.extents.y+.4f)/2);
            }
            return extents;
        }
        private static bool IsLoopRoad(PathInterpolator path) { return path!=null && path.Circular && path.Length>0 && path.MinIndex==path.DefaultMinIndex && path.MaxIndex==path.DefaultMaxIndex; }
        private static float RoadSampleProgress(PathInterpolator path,float progress)
        {
            if(!IsLoopRoad(path))return progress;
            float wrapped=progress%path.Length;return wrapped<0 ? wrapped+path.Length : wrapped;
        }
        private static Vector3 RoadPoint(PathInterpolator path,float progress) { return path.GetPoint(RoadSampleProgress(path,progress)); }
        private static Vector3 RoadTangent(PathInterpolator path,float progress) { return path.GetTangent(RoadSampleProgress(path,progress)); }
        private static bool RoadSegmentFits(PathInterpolator path,float start,int direction,float length)
        {
            return IsLoopRoad(path) ? (direction==1 || direction==-1) && length>=0 && length<path.Length : DetourRules.EndFits(start,direction,length,path.Length);
        }
        private Vector3 RoutePoint(float progress,LocalDetour candidate=null)
        {
            var path=candidate ?? localDetour;
            if(path==null)return RoadPoint(road,progress);
            float offset=(progress-path.Start)*path.Direction;
            if(offset<=0 || offset>=path.Length)return RoadPoint(road,progress);
            int index=Math.Min(path.Points.Length-2,(int)Math.Floor(offset));
            return Vector3.Lerp(path.Points[index],path.Points[index+1],offset-index);
        }
        private Vector3 RouteTangent(float progress,LocalDetour candidate=null)
        { return (RoutePoint(progress+travelDirection*.25f,candidate)-RoutePoint(progress-travelDirection*.25f,candidate)).normalized; }
        private bool DetourColliderIgnored(Collider collider,bool allowPassing)
        {
            if(collider==null || collider.isTrigger || collider is TerrainCollider)return true;
            var entity=ObstacleEntity(collider);
            return entity!=null && (Current!=null && Find(entity)?.Event==Current.Id || IsOurBoss(entity) || allowPassing && IsPassing(entity));
        }
        private bool DetourSweep(Vector3 from,Vector3 to,Vector3 fromForward,Vector3 toForward,Vector3 extents,bool allowPassing=false,LocalDetour plan=null)
        {
            if(fromForward.sqrMagnitude<.9f || toForward.sqrMagnitude<.9f || Mathf.Abs(toForward.y)>.25f)return DetourFailed("sweep slope/tangent at="+FormatPosition(to)+" tangent="+FormatPosition(toForward));
            float angle=Vector3.Angle(fromForward,toForward);
            if(angle>12)return DetourFailed("sweep turn="+angle.ToString("F1")+" at="+FormatPosition(to));
            // Inflate by maximum corner travel during rotation; casting only the unrotated box leaves corner gaps.
            float rotationalMargin=Mathf.Sin(angle*Mathf.Deg2Rad)*new Vector2(extents.x,extents.z).magnitude;
            var inflated=extents+new Vector3(rotationalMargin,0,rotationalMargin);
            Quaternion rotation=Quaternion.LookRotation(fromForward);
            Vector3 lift=Vector3.up*(extents.y+.25f), delta=to-from;
            int mask=Rules.DynamicObstacleMask;
            if(Physics.OverlapBox(from+lift,inflated,rotation,mask,QueryTriggerInteraction.Ignore).Any(c=>RejectDetourCollider(c,allowPassing,plan,from,fromForward,extents)) ||
               Physics.OverlapBox(to+lift,inflated,Quaternion.LookRotation(toForward),mask,QueryTriggerInteraction.Ignore).Any(c=>RejectDetourCollider(c,allowPassing,plan,to,toForward,extents)))return false;
            return delta.sqrMagnitude<.00001f || !Physics.BoxCastAll(from+lift,inflated,delta.normalized,rotation,delta.magnitude,mask,QueryTriggerInteraction.Ignore).Any(h=>RejectDetourCollider(h.collider,allowPassing,plan,Vector3.Lerp(from,to,.5f),(fromForward+toForward).normalized,extents));
        }
        private bool DetourGround(Vector3 nominal,out Vector3 grounded)
        { return DetourGroundSample(nominal,out grounded,out _); }
        private bool DetourGroundSample(Vector3 nominal,out Vector3 grounded,out Vector3 normal)
        {
            normal=Vector3.up;grounded=nominal; string firstRejected="no ray hits"; bool recorded=false;
            foreach(var hit in Physics.RaycastAll(nominal+Vector3.up*2,Vector3.down,4,Rules.VehicleObstacleMask,QueryTriggerInteraction.Ignore)
                .OrderBy(h=>NativeRoadSurface(h.collider)?0:h.collider is TerrainCollider?1:2).ThenBy(h=>h.distance))
            {
                var entity=ObstacleEntity(hit.collider);
                // Fixed props (including rubble with upward normals) remain sweep obstacles, never supporting ground.
                // Prefer the generated road deck to terrain underneath; both still require slope, height and water checks.
                bool forbidden=!(hit.collider is TerrainCollider) && !NativeRoadSurface(hit.collider) ||
                    entity!=null && (entity is BasePlayer || entity is BaseVehicle || entity is BradleyAPC || entity is StorageContainer || entity is BuildingBlock);
                bool wet=WaterLevel.Test(hit.point+Vector3.up*.15f,true,true,null);
                if(forbidden || !DetourRules.Ground(hit.point.y-nominal.y,hit.normal.y,wet))
                {
                    if(!recorded){recorded=true;firstRejected="hit="+FormatPosition(hit.point)+" dy="+(hit.point.y-nominal.y).ToString("F2")+" normalY="+hit.normal.y.ToString("F3")+" wet="+wet+" forbiddenSurface="+forbidden+" "+DetourColliderLabel(hit.collider);}
                    continue;
                }
                grounded=hit.point;normal=hit.normal; return true;
            }
            return DetourFailed("ground at="+FormatPosition(nominal)+" "+firstRejected);
        }
        private bool SupportSurfaceLink(Vector3 a,Vector3 normalA,Vector3 nominalA,Vector3 b,Vector3 normalB,Vector3 nominalB,int depth,ref int budget)
        {
            if(RoadSurfaceLink(a,normalA,b,normalB))return true;
            if(depth>=4 || Vector3.Distance(nominalA,nominalB)<=.25f || budget<=0)
                return DetourFailed("surface link discontinuity depth="+depth+" budget="+budget+" from="+FormatPosition(a)+" to="+FormatPosition(b));
            budget--;
            Vector3 middleNominal=(nominalA+nominalB)*.5f;
            if(!DetourGroundSample(middleNominal,out var middle,out var middleNormal))return false;
            return SupportSurfaceLink(a,normalA,nominalA,middle,middleNormal,middleNominal,depth+1,ref budget) &&
                SupportSurfaceLink(middle,middleNormal,middleNominal,b,normalB,nominalB,depth+1,ref budget);
        }
        private bool DetourSupport(Vector3 point,Vector3 tangent,Vector3 extents)
        {
            // Generated road smoothing may differ from the nominal spline's pitch; reuse the verified road-only footprint test.
            foreach(var hit in Physics.RaycastAll(point+Vector3.up*2,Vector3.down,4,Rules.VehicleObstacleMask,QueryTriggerInteraction.Ignore))
                if(SupportedRoadSurface(hit.collider,point,tangent,extents))return true;
            Vector3 side=Vector3.Cross(Vector3.up,tangent).normalized,forward=tangent.normalized;
            var points=new Vector3[3,5];var normals=new Vector3[3,5];var nominals=new Vector3[3,5];int extraSamples=64;
            for(int x=0;x<3;x++)
            for(int z=0;z<5;z++)
            {
                Vector3 nominal=point+side*((x-1)*extents.x)+forward*((z-2)*extents.z*.5f);
                if(!DetourGroundSample(nominal,out var ground,out var normal))return DetourFailed("support sample="+x+","+z+" "+lastDetourFailure);
                points[x,z]=ground;normals[x,z]=normal;nominals[x,z]=nominal;
                // Road chunks and terrain shoulders may meet inside one vehicle footprint. Compare real adjacent surface slopes, not spline height alone.
                if(z>0 && !SupportSurfaceLink(points[x,z-1],normals[x,z-1],nominals[x,z-1],ground,normal,nominal,0,ref extraSamples) ||
                    x>0 && !SupportSurfaceLink(points[x-1,z],normals[x-1,z],nominals[x-1,z],ground,normal,nominal,0,ref extraSamples))
                    return DetourFailed("support surface discontinuity sample="+x+","+z+" at="+FormatPosition(nominal)+" ground="+FormatPosition(ground)+" normal="+FormatPosition(normal)+" detail="+lastDetourFailure);
            }
            return true;
        }
        private bool TryPlanDetour(bool force=false)
        {
            if(Current?.Phase!=Phase.Patrol || localDetour!=null || FixedPassActive || Now<nextDetourAttempt)return false;
            if(!RoadSegmentFits(road,distance,travelDirection,DetourLength))
            {nextDetourAttempt=Now+5;ReportDetourFailures(new List<string>{"road end: insufficient 64m ahead"});return false;}
            var extents=DetourExtents();
            if(!force)
            {
                // Plan while space to steer still exists, before the bumper reaches an obstacle.
                bool blocked=false;
                for(float ahead=4;ahead<=20;ahead+=4)
                {
                    float p=distance+travelDirection*ahead;
                    if(!DetourSweep(RoadPoint(road,p),RoadPoint(road,p),RoadTangent(road,p)*travelDirection,RoadTangent(road,p)*travelDirection,extents)){blocked=true;break;}
                }
                if(!blocked)return false;
            }
            // Do not throttle on a clear FRONT probe: a rear car may force planning later in this same tick.
            nextDetourAttempt=Now+5;
            var failures=new List<string>();
            foreach(float offset in new[]{3f,-3f,5f,-5f,8f,-8f})
            {
                var candidate=new LocalDetour{Start=distance,Direction=travelDirection,Length=DetourLength,Points=new Vector3[(int)DetourLength+1]};
                bool valid=true; lastDetourFailure=null;
                for(int i=0;i<candidate.Points.Length;i++)
                {
                    float p=distance+travelDirection*i;
                    Vector3 tangent=RoadTangent(road,p).normalized*travelDirection;
                    Vector3 nominal=RoadPoint(road,p)+Vector3.Cross(Vector3.up,tangent).normalized*DetourRules.Lateral(i,DetourLength,offset);
                    if(!DetourGround(nominal,out candidate.Points[i])){valid=false;break;}
                    // Blend the legitimate sampled road elevation over 8m at both joins, rather than teleporting or rejecting normal mesh/spline offsets.
                    var sampled=candidate.Points[i];sampled.y=DetourRules.BlendedHeight(RoadPoint(road,p).y,sampled.y,i,DetourLength);candidate.Points[i]=sampled;
                }
                if(!valid){failures.Add("side="+offset+" "+lastDetourFailure);continue;}
                // Anchor both joins to the original trajectory, never teleport onto a sampled surface.
                candidate.Points[0]=RoadPoint(road,distance);
                candidate.Points[candidate.Points.Length-1]=RoadPoint(road,distance+travelDirection*DetourLength);
                for(int i=0;i<candidate.Points.Length && valid;i++)
                {
                    float p=distance+travelDirection*i;
                    var tangent=RouteTangent(p,candidate);
                    if(!DetourSupport(candidate.Points[i],tangent,extents)){valid=false;break;}
                    if(i>0 && !DetourSweep(candidate.Points[i-1],candidate.Points[i],RouteTangent(p-travelDirection,candidate),tangent,extents))valid=false;
                }
                if(!valid){failures.Add("side="+offset+" "+lastDetourFailure);continue;}
                localDetour=candidate;
                Puts("Convoy validated local detour: side="+offset+"m length="+DetourLength+"m; whole formation follows same path");return true;
            }
            ReportDetourFailures(failures);return false;
        }
        private float DetourStep(float requested)
        {
            if(localDetour==null)return requested;
            float allowed=Math.Abs(requested), longest=allowed;
            for(int i=0;i<Current.Cars.Count;i++)
            {
                float p=Rules.CarDistance(distance,travelDirection,i);
                longest=Math.Max(longest,Vector3.Distance(RoutePoint(p),RoutePoint(p+requested)));
            }
            if(longest<=allowed)return requested;
            // A single chord ratio can still overshoot on changing curvature. Keep only tested-safe progress.
            float low=0,high=Math.Abs(DetourRules.LimitStep(requested,longest,allowed)/requested);
            for(int attempt=0;attempt<12;attempt++)
            {
                float scale=(low+high)*.5f; longest=0;
                for(int i=0;i<Current.Cars.Count;i++)
                {
                    float p=Rules.CarDistance(distance,travelDirection,i);
                    longest=Math.Max(longest,Vector3.Distance(RoutePoint(p),RoutePoint(p+requested*scale)));
                }
                if(longest<=allowed)low=scale;else high=scale;
            }
            return requested*low;
        }
        private bool TryMotionTurnStep(float requested,out float accepted)
        {
            accepted=requested;
            if(localDetour==null && !FixedPassActive)return true;
            string failure=null;
            // Retry a smaller real step, rather than repeating a forever-invalid full-speed corner.
            for(int attempt=0;attempt<8;attempt++,accepted*=.5f)
            {
                bool valid=true;
                for(int i=0;i<Current.Cars.Count;i++)
                {
                    if(Current.DefeatedBosses.Contains(Current.Cars[i]))continue;
                    float p=Rules.CarDistance(distance,travelDirection,i);
                    Vector3 before=RouteTangent(p),after=RouteTangent(p+accepted);
                    float angle=Vector3.Angle(before,after);
                    if(before.sqrMagnitude<.9f || after.sqrMagnitude<.9f || Mathf.Abs(after.y)>.25f || angle>12)
                    {valid=false;failure="motion tangent/turn car="+i+" road="+p.ToString("F2")+" step="+accepted.ToString("F4")+" angle="+angle.ToString("F3")+" tangent="+FormatPosition(after);break;}
                }
                if(valid)return true;
            }
            accepted=0;blockingEntity=null;blockingCollider=null;lastDetourFailure=failure;ledger.LastBlockReason=failure;
            return false;
        }

        private bool ValidateDetourMotion(float next)
        {
            // A failed geometric probe must never inherit a previous player's identity or diagnostic.
            blockingEntity=null;blockingCollider=null;lastDetourFailure=null;
            if(localDetour==null && !FixedPassActive)return true;
            var extents=DetourExtents();
            for(int i=0;i<Current.Cars.Count;i++)
            {
                if(Current.DefeatedBosses.Contains(Current.Cars[i]))continue;
                float current=Rules.CarDistance(distance,travelDirection,i), proposed=Rules.CarDistance(next,travelDirection,i);
                if(!DetourSupport(RoutePoint(proposed),RouteTangent(proposed),extents))
                {
                    blockingEntity=null;blockingCollider=null;
                    ledger.LastBlockReason="motion support car="+i+" road="+proposed.ToString("F2")+" at="+FormatPosition(RoutePoint(proposed))+" "+lastDetourFailure;
                    return false;
                }
                if(!DetourSweep(RoutePoint(current),RoutePoint(proposed),RouteTangent(current),RouteTangent(proposed),extents,true))
                {
                    ledger.LastBlockReason="motion sweep car="+i+" road="+proposed.ToString("F2")+" at="+FormatPosition(RoutePoint(proposed))+" "+(lastDetourFailure??"unknown geometric rejection");
                    return false;
                }
            }
            return true;
        }

        private double nextTransitNotice;
        private bool TransitActive => ClaimBlockingReason()!=null;
        private bool TransitCollider(Collider c) => FixedColliderPassing(c);
        private bool CanTransitCollider(Collider collider)
        {
            if(collider==null || collider.isTrigger || collider is TerrainCollider)return false;
            var entity=ObstacleEntity(collider);
            // Only fixed world geometry and player buildings/deployables. Never waive people or live vehicles/Bosses.
            if(entity is BasePlayer || entity is BaseVehicle || entity is HotAirBalloon || entity is BradleyAPC)return false;
            var body=collider.attachedRigidbody;
            if(body!=null && !body.isKinematic)return false;
            return entity==null || entity is BuildingBlock || entity is DecayEntity;
        }
        private bool RejectDetourCollider(Collider c,bool allowPassing,LocalDetour plan,Vector3 point,Vector3 tangent,Vector3 extents)
        {
            if(DetourColliderIgnored(c,allowPassing) || SupportedRoadSurface(c,point,tangent,extents))return false;
            if(allowPassing && (TransitCollider(c) || TryImmediatePass(ObstacleEntity(c))))return false;
            if(plan!=null && plan.Transit && plan.CollectStatic && CanTransitCollider(c)) {plan.StaticColliders.Add(c);return false;}
            DetourFailed("sweep "+DetourColliderLabel(c));
            if(allowPassing)
            {
                blockingEntity=ObstacleEntity(c);blockingCollider=c;
                ledger.LastBlockReason="detour sweep collider="+(c==null ? "null" : c.name)+" "+DescribeBlocker(blockingEntity,c==null ? center : c.bounds.center,null);
            }
            return true;
        }
        private bool TryBuildTransitGeometry(PathInterpolator road,float distance,int travelDirection,int carCount,Vector3 extents,float span,out LocalDetour plan)
        {
            plan=null;
            float spacing=(carCount-1)*12;
            float start=distance-travelDirection*spacing, obstacleEnd=spacing+span, length=obstacleEnd+spacing+12;
            if(!RoadSegmentFits(road,start,travelDirection,length))return DetourFailed("exit road insufficient length="+length+" start="+start);
            var candidate=new LocalDetour{Transit=true,Start=start,Direction=travelDirection,Length=length,Points=new Vector3[(int)length+1]};
            for(int i=0;i<candidate.Points.Length;i++)candidate.Points[i]=RoadPoint(road,start+travelDirection*i);
            for(int i=0;i<candidate.Points.Length;i++)
            {
                float p=start+travelDirection*i;
                Vector3 tangent=RoadTangent(road,p).normalized*travelDirection;
                if(!DetourSupport(candidate.Points[i],tangent,extents))return DetourFailed("progress="+i+" support "+lastDetourFailure);
                candidate.CollectStatic=i<=obstacleEnd;
                if(!DetourSweep(candidate.Points[Math.Max(0,i-1)],candidate.Points[i],RoadTangent(road,p-travelDirection).normalized*travelDirection,tangent,extents,false,candidate))return DetourFailed("progress="+i+(candidate.CollectStatic ? " obstacle " : " exit-buffer ")+lastDetourFailure);
            }
            if(candidate.StaticColliders.Count==0)return DetourFailed("no eligible static collider within bounded span");
            candidate.CollectStatic=false;plan=candidate;return true;
        }
        private string claimBlockCache,claimBlockEvent;
        private Phase claimBlockPhase;
        private double claimBlockChecked=-1;
        private float claimBlockDistance;
        private static string RoadContactClaimBlock(Collider own,Collider roadCollider)
        {
            if(own==null || roadCollider==null || !own.enabled || !roadCollider.enabled || !own.gameObject.activeInHierarchy || !roadCollider.gameObject.activeInHierarchy || own.isTrigger || own is WheelCollider ||
                own.GetComponentInParent<BasePlayer>()!=null || !own.bounds.Intersects(roadCollider.bounds))return null;
            if(!(own is BoxCollider || own is SphereCollider || own is CapsuleCollider || own is MeshCollider mesh && mesh.convex))
                return "unsupported body collider "+own.GetType().Name+"/"+own.name;
            if(!Physics.ComputePenetration(own,own.transform.position,own.transform.rotation,roadCollider,roadCollider.transform.position,roadCollider.transform.rotation,out var direction,out float depth))return null;
            // Actual shallow upward support is normal road contact. Side walls, ceilings and deeply embedded bodies still block parking.
            return direction.y>=.94f && depth<=.65f ? null : "fixed body penetration normalY="+direction.y.ToString("F3")+" depth="+depth.ToString("F3")+" collider="+own.name;
        }
        private string ClaimBlockingReason(bool force=false) => null; // Patrol collision exceptions do not prohibit claiming; safe deployment still does.
        private void RestoreGuardCollisionPairs()
        {
            // After transactional dismount succeeds, guards must collide with roads/buildings normally even while their vehicles retain exceptions.
            foreach(var entry in collisionPairs.ToArray())
            {
                var pair=entry.Value;var guard=pair.Own==null ? null : pair.Own.GetComponentInParent<ScientistNPC>();
                if(guard==null || Find(guard)?.Kind!="npc")continue;
                if(pair.Other!=null)Physics.IgnoreCollision(pair.Own,pair.Other,pair.OriginalIgnored);
                foreach(var state in pair.Users)state.Pairs.Remove(entry.Key);
                collisionPairs.Remove(entry.Key);
            }
            claimBlockChecked=-1;
        }
        private bool RejectTransitClaim(BasePlayer player)
        {
            if(ClaimBlockingReason(true)==null)return false;
            if(player!=null && !player.IsNpc && Now>=nextTransitNotice)
            {nextTransitNotice=Now+3;player.ChatMessage("车队正在穿越障碍脱困，回到主路安全位置后可攻击认领。");}
            return true;
        }

        private sealed class OwnedContact
        {
            public Collider Collider;
            public BaseEntity Owner;
            public int Exclude, Priority;
        }
        private readonly Dictionary<Collider,OwnedContact> ownedContacts = new Dictionary<Collider,OwnedContact>();
        private int projectileContactMask;
        private string contactEvent, driveEvent, driveFault;
        private bool driveArmed;
        private double nextContactRefresh;
        private long contactRefreshes, motionPlanBuilds;
        private GameObject driveObject;
        private CarrierMotion[] driveCars = Array.Empty<CarrierMotion>();
        private CargoMotion[] driveCargo = Array.Empty<CargoMotion>();
        public sealed class ConvoyPhysicsDriver : MonoBehaviour
        {
            public ConvoyEvent Owner;
            private void FixedUpdate() { Owner?.DrivePatrol(Time.fixedDeltaTime); }
        }
        private void StartPhysicsDriver()
        {
            if(driveObject!=null)return;
            driveObject=new GameObject("ConvoyEvent physics driver");
            driveObject.AddComponent<ConvoyPhysicsDriver>().Owner=this;
        }
        private void StopPatrolDriver()
        { driveArmed=false;driveEvent=null;driveCars=Array.Empty<CarrierMotion>();driveCargo=Array.Empty<CargoMotion>();nextContactRefresh=0; }
        private static readonly string[] ContactProjectilePrefabs = {
            "assets/prefabs/tools/c4/explosive.timed.deployed.prefab", "assets/prefabs/weapons/satchelcharge/explosive.satchel.deployed.prefab",
            "assets/prefabs/weapons/f1 grenade/grenade.f1.deployed.prefab", "assets/prefabs/weapons/beancan grenade/grenade.beancan.deployed.prefab"
        };
        private void ValidateProjectileContacts()
        {
            if(projectileContactMask!=0)return;
            int keep=Rust.Layers.Mask.Physics_Projectile;
            foreach(var path in ContactProjectilePrefabs)
            {
                var prefab=GameManager.server.FindPrefab(path);
                if(prefab==null)throw new Exception("Projectile contact prefab missing: "+path);
                foreach(var collider in prefab.GetComponentsInChildren<Collider>(true))
                {
                    if(collider.isTrigger)continue; // Logical sensor layers are not evidence of required collision/attachment contact.
                    int layer=1<<collider.gameObject.layer;
                    if((layer & ~keep)!=0)PrintWarning("Preserving additional native projectile contact layer "+collider.gameObject.layer+" from "+path+"; other entities sharing it may retain contact, but do not stop route movement");
                    keep|=layer;
                }
            }
            projectileContactMask=keep;
        }
        private bool OwnContactEntity(BaseEntity owner)
        {
            if(owner==null || owner.IsDestroyed || Current==null)return false;
            if(owner is BasePlayer player)return player.IsNpc && IsAssignedBoardedGuard(player as NPCPlayer);
            if(IsOurBoss(owner))return Current.Cars.Contains(owner.net.ID.Value);
            var record=FindExact(owner);
            return record!=null && record.Event==Current.Id && (record.Kind=="car" || record.Kind=="part" || record.Kind=="box");
        }
        private void RefreshOwnedContacts()
        {
            if(Current==null)return;
            ValidateProjectileContacts();contactEvent=Current.Id;
            foreach(var id in Current.Cars)
            {
                var car=Entity(id);if(car==null || car.IsDestroyed)continue;
                foreach(var collider in car.GetComponentsInChildren<Collider>(true))
                {
                    if(collider==null)continue;
                    // The nearest entity must itself be registered: do not inherit permission from a player's parent car.
                    var playerParent=collider.GetComponentInParent<BasePlayer>();
                    if(playerParent!=null && !playerParent.IsNpc)continue;
                    BaseEntity owner=playerParent ?? collider.GetComponentInParent<BaseEntity>();
                    if(owner is HeldEntity held && held.GetOwnerPlayer() is NPCPlayer guard && IsAssignedBoardedGuard(guard))owner=guard;
                    if(!OwnContactEntity(owner))continue;
                    if(!ownedContacts.TryGetValue(collider,out var saved))
                    {
                        saved=new OwnedContact{Collider=collider,Owner=owner,Exclude=collider.excludeLayers,Priority=collider.layerOverridePriority};
                        ownedContacts.Add(collider,saved);
                    }
                    int exclusion=saved.Exclude | ~projectileContactMask;
                    if((int)collider.excludeLayers!=exclusion)collider.excludeLayers=exclusion;
                    if(collider.layerOverridePriority!=int.MaxValue)collider.layerOverridePriority=int.MaxValue;
                }
            }
            foreach(var entry in ownedContacts.ToArray())
                if(entry.Key==null || !OwnContactEntity(entry.Value.Owner))RestoreOwnedContact(entry.Key,entry.Value);
        }
        private void RestoreOwnedContact(Collider key,OwnedContact saved)
        {
            if(saved.Collider!=null){saved.Collider.excludeLayers=saved.Exclude;saved.Collider.layerOverridePriority=saved.Priority;}
            ownedContacts.Remove(key);
        }
        private void RestoreGuardContacts(ScientistNPC npc)
        {
            foreach(var entry in ownedContacts.Where(p=>ReferenceEquals(p.Value.Owner,npc)).ToArray())RestoreOwnedContact(entry.Key,entry.Value);
        }
        private void RestoreOwnedContacts()
        {
            foreach(var entry in ownedContacts.ToArray())RestoreOwnedContact(entry.Key,entry.Value);
            contactEvent=null;
        }
        private void Move(float delta)
        {
            if(!EnsurePatrolBoarding()){StopPatrolDriver();return;}
            if(road==null || road.Length<=0)throw new Exception("Patrol road geometry missing");
            // Stable convoy hierarchy: audit contacts at 5s intervals, not four full scans/sec.
            // Phase transitions and owned entity attachment invalidate this deadline immediately.
            if (contactEvent != Current.Id || Now >= nextContactRefresh)
            {
                RefreshOwnedContacts(); contactRefreshes++; nextContactRefresh = Now + 5;
            }
            // Physics-step checks still reject destroyed bodies and detached cargo immediately.
            // Reuse the same motion objects until parking/reboarding invalidates the driver.
            if (driveArmed && driveEvent == Current.Id) return;
            var carriers=new Dictionary<ulong,CarrierMotion>();
            for(int i=0;i<Current.Cars.Count;i++)
            {
                if(Current.DefeatedBosses.Contains(Current.Cars[i]))continue;
                var car=Entity(Current.Cars[i]);var body=car==null?null:car.GetComponent<Rigidbody>();
                if(car==null || car.IsDestroyed || body==null || !body.isKinematic)throw new Exception("Patrol carrier identity/body unavailable");
                carriers.Add(Current.Cars[i],new CarrierMotion{Entity=car,Body=body,Slot=i,Position=body.position,Rotation=body.rotation});
            }
            var cargo=PlanCargoMotion(carriers);
            foreach(var plan in cargo)
            {
                var record=FindExact(plan.Box);plan.Carrier=carriers[record.CargoParent];
            }
            driveCars=carriers.Values.ToArray();driveCargo=cargo.ToArray();driveEvent=Current.Id;driveArmed=true;motionPlanBuilds++;
            blockedSince=0;waitingPassTarget=null;waitingPassSince=0;obstacleWaits.Clear();localDetour=null;
        }
        private void DrivePatrol(float fixedDelta)
        {
            if(!driveArmed || !healthy || !patched || boardingRecovery || Current?.Phase!=Phase.Patrol || Current.Id!=driveEvent)return;
            try
            {
                float next=distance+travelDirection*settings.SpeedMetresPerSecond*Math.Min(.25f,Math.Max(0,fixedDelta));
                if(road==null || road.Length<=0)throw new Exception("Patrol road geometry missing");
                if(!IsLoopRoad(road) && Rules.RoadEnd(next,travelDirection,road.Length))throw new Exception("非闭环道路终点安全撤离");
                Vector3 sum=Vector3.zero;
                foreach(var plan in driveCars)
                {
                    if(plan.Entity==null || plan.Entity.IsDestroyed || plan.Body==null || !plan.Body.isKinematic)throw new Exception("Cached patrol carrier unavailable");
                    float along=Rules.CarDistance(next,travelDirection,plan.Slot);
                    var tangent=RouteTangent(along);
                    if(tangent.sqrMagnitude<.9f || float.IsNaN(tangent.x) || float.IsNaN(tangent.y) || float.IsNaN(tangent.z))throw new Exception("Road tangent unavailable");
                    plan.Position=RoutePoint(along)+Vector3.up*.4f;plan.Rotation=Quaternion.LookRotation(tangent);sum+=plan.Position;
                }
                foreach(var plan in driveCargo)
                {
                    if(plan.Box==null || plan.Box.IsDestroyed || plan.Carrier.Entity==null || plan.Box.GetParentEntity()!=plan.Carrier.Entity ||
                        plan.Body!=null && (!plan.Body.isKinematic || plan.Body.useGravity))throw new Exception("Cached cargo binding unavailable");
                    plan.Position=plan.Carrier.Position+plan.Carrier.Rotation*plan.LocalPosition;
                    plan.Rotation=plan.Carrier.Rotation*plan.LocalRotation;
                }
                foreach(var plan in driveCars){plan.Body.MovePosition(plan.Position);plan.Body.MoveRotation(plan.Rotation);}
                ApplyCargoMotion(driveCargo);
                distance=next;center=sum/driveCars.Length; // Commit route progress only with this complete, same-step carrier/cargo submission.
            }
            catch(Exception ex){driveFault=ex.Message;StopPatrolDriver();}
        }
        private void PrepareContinuousPatrolPass(Dictionary<ulong,CarrierMotion> carriers)
        {
            if (Current?.Phase != Phase.Patrol || !healthy || !patched) throw new Exception("Patrol protection unavailable");
            var obstacles = new HashSet<Collider>();
            foreach (var plan in carriers.Values)
            {
                // A swept bounding sphere encloses every intermediate translation AND rotation of the actual assembly.
                // Querying its AABB is conservative; every exemption remains a concrete own/other collider pair.
                float radius = 1;
                foreach (var own in plan.Entity.GetComponentsInChildren<Collider>(true))
                {
                    if (own == null || !own.enabled || !own.gameObject.activeInHierarchy || own.isTrigger ||
                        own.GetComponentInParent<BasePlayer>() is BasePlayer player && (!player.IsNpc || Find(player)?.Event != Current.Id)) continue;
                    radius = Math.Max(radius, Vector3.Distance(plan.Entity.transform.position, own.bounds.center) + own.bounds.extents.magnitude);
                }
                var delta = plan.Position - plan.Entity.transform.position;
                var extents = Vector3.one * (radius + .25f) + new Vector3(Math.Abs(delta.x), Math.Abs(delta.y), Math.Abs(delta.z)) * .5f;
                foreach (var collider in Physics.OverlapBox((plan.Position + plan.Entity.transform.position) * .5f, extents, Quaternion.identity,
                    Rules.DynamicObstacleMask, QueryTriggerInteraction.Collide))
                    if (RelevantPassCollider(collider) && !(collider is TerrainCollider) &&
                        Find(collider.GetComponentInParent<BaseEntity>()) == null && !IsOurBoss(collider.GetComponentInParent<BaseEntity>())) obstacles.Add(collider);
            }
            foreach (var collider in obstacles) AuthorizePatrolCollider(collider);
        }
        private void AuthorizePatrolCollider(Collider collider)
        {
            if (Current?.Phase != Phase.Patrol || !healthy || !patched || !RelevantPassCollider(collider) || collider is TerrainCollider) return;
            var entity = ObstacleEntity(collider);
            BaseEntity target = entity;
            if (entity is BasePlayer player) target = (BaseEntity)BalloonParent(player) ?? (BaseEntity)player.GetMountedVehicle() ?? player;
            if (target != null && (Find(target) != null || IsOurBoss(target))) return;
            bool dynamicAssembly = target is BaseVehicle || target is HotAirBalloon || target is BasePlayer;
            var state = dynamicAssembly ? passes.FirstOrDefault(p => !p.Fixed && ReferenceEquals(p.Target,target)) :
                passes.FirstOrDefault(p => p.Fixed && ReferenceEquals(p.FixedCollider,collider));
            if (state == null)
            {
                state = new PassState { Target = dynamicAssembly ? target : null, Fixed = !dynamicAssembly,
                    FixedCollider = dynamicAssembly ? null : collider, Immediate = true, StartDistance = distance };
                if (dynamicAssembly) state.Members.Add(target);
                passes.Add(state);
            }
            RefreshPassPairs(state);
        }
        private static readonly FieldInfo BrainDisabledField = AccessTools.Field(typeof(BaseAIBrain), "disabled");
        private static Vector3 BoardLocal(int slot) => new Vector3(slot % 2 == 0 ? -0.65f : 0.65f, 1.5f, -1 - slot / 2 * 0.65f);
        private bool PatrolBoardingValid(out string reason)
        {
            reason = null;
            if (Current?.Phase != Phase.Patrol) { reason = "not patrol"; return false; }
            foreach (var id in Current.Npcs.Where(x => !Current.Defeated.Contains(x)))
            {
                var npc = Entity(id) as ScientistNPC; var record = FindExact(npc);
                if (npc == null || npc.IsDestroyed || npc.IsDead() || record?.Kind != "npc" || record.Event != Current.Id ||
                    !Current.NpcCar.TryGetValue(id,out var carId) || !Current.NpcSlot.TryGetValue(id,out var slot))
                { reason = "living guard identity/assignment missing"; return false; }
                var car = Entity(carId);
                if (car == null || car.IsDestroyed || !Current.Cars.Contains(carId)) { reason = "assigned vehicle missing"; return false; }
                var navigator = npc.Brain?.Navigator;
                if (navigator?.Agent == null || npc.Brain.enabled || navigator.Agent.enabled ||
                    !(BrainDisabledField?.GetValue(npc.Brain) is bool disabled) || !disabled ||
                    navigator.CurrentNavigationType != BaseNavigator.NavigationType.None)
                { reason = "boarded guard native AI/navigation still active"; return false; }
                if (car is Bike)
                {
                    var seat = npc.GetMounted();
                    if (seat == null || seat.IsDestroyed || seat.GetMounted() != npc ||
                        !car.GetComponentsInChildren<BaseMountable>().Contains(seat) ||
                        !(Vector3.Distance(npc.transform.position,seat.transform.position)<=3))
                    { reason = "guard lost assigned bike seat"; return false; }
                }
                else if (npc.GetMounted()!=null || npc.GetParentEntity()!=car ||
                    !(Vector3.Distance(npc.transform.localPosition,BoardLocal(slot))<=.75f))
                { reason = "guard lost assigned parent/local slot"; return false; }
            }
            return true;
        }
        private bool EnsurePatrolBoarding()
        {
            if (Current?.Phase != Phase.Patrol || boardingRecovery) return false;
            if (PatrolBoardingValid(out var reason)) return true;
            // An exceptional repair reuses the complete original roster and Board's transaction.
            // Do not advance any vehicle until the same living guards have passed a second check.
            if (!TryBoard("巡逻登乘校验: " + reason)) return false;
            if (PatrolBoardingValid(out reason)) return true;
            boardingRecovery = true; boardingEvent = Current.Id; boardingStatus = "登乘修复后仍未满足: " + reason;
            nextReturnAttempt = Now + 2; return false;
        }
        private bool IsAssignedBoardedGuard(NPCPlayer npc)
        {
            if(Current==null || npc==null || npc.IsDestroyed || npc.IsDead() || npc.net==null) return false;
            var id=npc.net.ID.Value; var record=FindExact(npc);
            if(record?.Kind!="npc" || record.Event!=Current.Id || !Current.Npcs.Contains(id) || Current.Defeated.Contains(id) ||
                !Current.NpcCar.TryGetValue(id,out var carId) || !Current.Cars.Contains(carId)) return false;
            var car=Entity(carId);
            return car!=null && !car.IsDestroyed && ReferenceEquals(npc.GetParentEntity(),car);
        }
        private static bool BoardedInheritedVelocityPrefix(NPCPlayer __instance)
        {
            // TriggerPlayerForce invokes this even with Brain/Agent stopped, including its leave-zero call.
            // Native GetNewNavPosWithVelocity raycasts ServerPosition (local when parented) as world-space;
            // a failed raycast's finite zero result moves the rider to the vehicle origin. Boarded guards
            // are carried by their assigned parent; only unparented guards use native ground push movement.
            return instance==null || !instance.IsAssignedBoardedGuard(__instance);
        }
        private sealed class BoardingFault : Exception
        {
            public readonly bool Critical;
            public BoardingFault(string reason, bool critical = false) : base(reason) { Critical = critical; }
        }
        private sealed class BoardingPlan
        {
            public ScientistNPC Npc;
            public BaseEntity Vehicle, PreviousParent;
            public BaseMountable Seat, PreviousSeat;
            public Vector3 PreviousPosition;
            public Quaternion PreviousRotation;
            public bool AgentEnabled, BrainEnabled, BrainDisabled;
            public int Slot;
        }
        private void ResetBoarding()
        { boardingRecovery = false; boardingEvent = boardingStatus = null; nextBoardingWarning = 0; }
        private bool TryBoard(string context)
        {
            try { Board(); ClearCombatZone(); ResetBoarding(); return true; }
            catch (BoardingFault ex) when (ex.Critical) { Finish("归车关键实体失效：" + ex.Message); return false; }
            catch (Exception ex)
            {
                boardingRecovery = true; boardingEvent = Current.Id; boardingStatus = context + ": " + ex.Message;
                nextReturnAttempt = Now + 2;
                if (Now >= nextBoardingWarning) { PrintWarning("Convoy stopped for boarding recovery: " + boardingStatus); nextBoardingWarning = Now + 15; }
                UpdateMarkers(); return false;
            }
        }
        private void Board()
        {
            StopPatrolDriver();
            // Preflight the entire surviving roster before disabling any brain or changing a parent.
            var plans = new List<BoardingPlan>(); var reserved = new HashSet<BaseMountable>();
            foreach (var id in Current.Npcs.Where(x => !Current.Defeated.Contains(x)))
            {
                var npc = Entity(id) as ScientistNPC;
                if (npc == null || npc.IsDestroyed || npc.IsDead() || npc.Brain?.Navigator?.Agent == null || BrainDisabledField == null || FindExact(npc)?.Kind != "npc" || FindExact(npc)?.Event != Current.Id)
                    throw new BoardingFault("Living guard or navigator missing", true);
                if (!Current.NpcCar.TryGetValue(id, out var carId) || !Current.NpcSlot.TryGetValue(id, out var slot))
                    throw new BoardingFault("Guard original vehicle assignment missing", true);
                var vehicle = Entity(carId);
                if (vehicle == null || vehicle.IsDestroyed) throw new BoardingFault("Original guard vehicle missing", true);
                BaseMountable seat = null;
                if (vehicle is Bike bike)
                {
                    var seats = bike.GetComponentsInChildren<BaseMountable>();
                    seat = seats.FirstOrDefault(m => m != null && !m.IsDestroyed && !reserved.Contains(m) && m.GetMounted() == npc)
                        ?? seats.FirstOrDefault(m => m != null && !m.IsDestroyed && !reserved.Contains(m) && m.GetMounted() == null);
                    if (seat == null) throw new BoardingFault("Native bike seats temporarily unavailable");
                    reserved.Add(seat);
                }
                var oldSeat = npc.GetMounted();
                if (oldSeat != null && oldSeat != seat) throw new BoardingFault("Guard still mounted on a different seat");
                plans.Add(new BoardingPlan { Npc = npc, Vehicle = vehicle, Seat = seat, Slot = slot,
                    PreviousSeat = oldSeat, PreviousParent = npc.GetParentEntity(), PreviousPosition = npc.transform.position,
                    PreviousRotation = npc.transform.rotation, AgentEnabled = npc.Brain.Navigator.Agent.enabled, BrainEnabled = npc.Brain.enabled, BrainDisabled = (bool)BrainDisabledField.GetValue(npc.Brain) });
            }
            var touched = new List<BoardingPlan>();
            try
            {
                foreach (var plan in plans)
                {
                    var npc = plan.Npc; touched.Add(plan);
                    npc.Brain.SetEnabled(false); npc.Brain.Navigator.Stop(); npc.Brain.Navigator.ClearFacingDirectionOverride();
                    npc.Brain.enabled = false; npc.Brain.Navigator.Agent.enabled = false;
                    if (plan.Seat != null)
                    {
                        if (plan.Seat.GetMounted() != npc) plan.Seat.MountPlayer(npc);
                        if (npc.GetMounted() != plan.Seat) throw new BoardingFault("Native bike mounting refused");
                    }
                    else
                    {
                        npc.SetParent(plan.Vehicle, true);
                        npc.transform.localPosition = BoardLocal(plan.Slot);
                        if (npc.GetParentEntity() != plan.Vehicle) throw new BoardingFault("Guard parenting refused");
                    }
                    npc.SendNetworkUpdate();
                }
            }
            catch
            {
                foreach (var plan in touched.AsEnumerable().Reverse())
                {
                    try
                    {
                        var npc = plan.Npc;
                        if (npc.GetMounted() != plan.PreviousSeat) npc.GetMounted()?.DismountPlayer(npc, true);
                        npc.SetParent(plan.PreviousParent, true); npc.transform.position = plan.PreviousPosition; npc.transform.rotation = plan.PreviousRotation;
                        if (plan.PreviousSeat != null && npc.GetMounted() == null) plan.PreviousSeat.MountPlayer(npc);
                        var agent = npc.Brain.Navigator.Agent; agent.enabled = plan.AgentEnabled;
                        bool restored = !plan.AgentEnabled || agent.Warp(plan.PreviousPosition) && agent.isOnNavMesh;
                        npc.Brain.enabled = plan.BrainEnabled && restored; npc.Brain.SetEnabled(!plan.BrainDisabled && restored);
                        npc.SendNetworkUpdate();
                    }
                    catch (Exception restore) { PrintWarning("Boarding rollback needs retry: " + restore.Message); }
                }
                throw;
            }
        }
        private bool TacticalPoint(ScientistNPC sampler, Vector3 candidate, out Vector3 point)
        {
            point = Vector3.zero;
            if (!sampler.Brain.Navigator.Agent.SamplePosition(candidate, out var nav, 3f, false)) return false;
            if (!Physics.Raycast(nav.position + Vector3.up * 0.5f, Vector3.down, out var ground, 1.5f, Rules.VehicleObstacleMask, QueryTriggerInteraction.Ignore)) return false;
            bool occupied = Physics.OverlapCapsule(nav.position + Vector3.up * 0.55f, nav.position + Vector3.up * 1.45f, 0.45f,
                Rules.VehicleObstacleMask | Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore).Any(c =>
                c != null && !(c is TerrainCollider) && !(c.GetComponentInParent<ScientistNPC>() is ScientistNPC n && Find(n)?.Event == Current.Id));
            if (!Rules.TacticalPointAllowed(Vector3.Distance(nav.position, center), ground.normal.y, ground.point.y - nav.position.y,
                WaterLevel.Test(nav.position + Vector3.up * 0.1f, true, true, sampler), occupied)) return false;
            point = nav.position; return true;
        }
        private bool TacticalPath(ScientistNPC npc, Vector3 start, Vector3 end, Rust.Ai.Gen2.RustNavMeshPath path)
        {
            var agent = npc?.Brain?.Navigator?.Agent;
            if (agent == null || Vector3.Distance(start, center) > 150 || Vector3.Distance(end, center) > 150) return false;
            // Starts are planned landings, not the disabled agent's stale position on its moving vehicle.
            if (Vector3.Distance(start, end) < 0.01f) return true;
            if (!agent.CalculatePath(agent.WorldToNavSpace(start), agent.WorldToNavSpace(end), path) ||
                path.status != NavMeshPathStatus.PathComplete || path.corners.Count == 0) return false;
            return path.corners.All(corner => Vector3.Distance(agent.NavToWorldSpace(corner), center) <= 150);
        }
        private bool TacticalConnection(ScientistNPC npc, Vector3 anchor, Vector3 point, Rust.Ai.Gen2.RustNavMeshPath path)
            => TacticalPath(npc, anchor, point, path) && TacticalPath(npc, point, anchor, path);
        private bool CommonTacticalAnchor(Dictionary<ScientistNPC, Vector3> landings, ScientistNPC sampler, Vector3 anchor, Rust.Ai.Gen2.RustNavMeshPath path)
        {
            var reference = sampler.Brain.Navigator.Agent;
            foreach (var landing in landings)
            {
                var agent = landing.Key?.Brain?.Navigator?.Agent;
                if (agent == null || agent.agentTypeID != reference.agentTypeID || agent.areaMask != reference.areaMask ||
                    !ReferenceEquals(agent.independantNavmesh, reference.independantNavmesh) ||
                    !TacticalConnection(landing.Key, anchor, landing.Value, path)) return false;
            }
            return true;
        }
        private void CreateCombatZone(Dictionary<ScientistNPC, Vector3> landings)
        {
            ClearCombatZone();
            if (landings.Count == 0) return; // Boss-only takeover needs no guard movement graph.
            var sampler = landings.Keys.First(); var anchor = landings[sampler]; var path = new Rust.Ai.Gen2.RustNavMeshPath();
            if (!CommonTacticalAnchor(landings, sampler, anchor, path))
                throw new Exception("Guard landings have no shared bidirectional tactical route inside the battle zone");
            var points = new List<Vector3>();
            foreach (var landing in landings.Values)
            foreach (var delta in new[] { Vector3.zero, Vector3.right * 6, Vector3.left * 6, Vector3.forward * 6, Vector3.back * 6 })
                if (TacticalPoint(sampler, landing + delta, out var point) && points.All(p => Vector3.Distance(p, point) >= 3) && TacticalConnection(sampler, anchor, point, path)) points.Add(point);
            foreach (int encoded in Rules.TacticalOffsets())
            {
                int x = (int)Math.Round(encoded / 1000.0), z = encoded - x * 1000;
                if (TacticalPoint(sampler, center + new Vector3(x, 0, z), out var point) && points.All(p => Vector3.Distance(p, point) >= 3) && TacticalConnection(sampler, anchor, point, path)) points.Add(point);
            }
            if (points.Count < 4 || landings.Values.Any(p => !points.Any(q => Vector3.Distance(p, q) >= 3 && Vector3.Distance(p, q) <= 18)))
                throw new Exception("Insufficient local tactical navigation points for all guards");
            combatZoneRoot = new GameObject("ConvoyEvent tactical zone"); combatZoneRoot.SetActive(false);
            combatZoneRoot.transform.position = center;
            combatZone = combatZoneRoot.AddComponent<AIInformationZone>();
            combatZone.Virtual = true; combatZone.ShouldSleepAI = false; combatZone.UseCalculatedCoverDistances = false;
            combatZone.bounds = new Bounds(Vector3.zero, new Vector3(280, 280, 280));
            int covers = 0;
            foreach (var point in points)
            {
                var moveObject = new GameObject("Convoy move point"); moveObject.transform.SetParent(combatZoneRoot.transform, true); moveObject.transform.position = point;
                moveObject.AddComponent<AIMovePoint>().radius = 0.5f;
                if (covers >= 64) continue;
                for (int direction = 0; direction < 8; direction++)
                {
                    Vector3 forward = Quaternion.Euler(0, direction * 45, 0) * Vector3.forward;
                    if (!Physics.Raycast(point + Vector3.up, forward, out var obstruction, 2.5f, Rules.VehicleObstacleMask, QueryTriggerInteraction.Ignore)) continue;
                    if (obstruction.collider == null || obstruction.collider.GetComponentInParent<BasePlayer>() != null || obstruction.collider is TerrainCollider) continue;
                    var coverObject = new GameObject("Convoy verified cover point"); coverObject.transform.SetParent(combatZoneRoot.transform, true);
                    coverObject.transform.position = point; coverObject.transform.rotation = Quaternion.LookRotation(forward);
                    coverObject.AddComponent<AICoverPoint>().coverDot = 0.35f; covers++; break;
                }
            }
            combatZoneRoot.SetActive(true); combatZone.Init();
            combatZone.GetMovePointsInRange(center, 150, out int actualPoints);
            if (actualPoints != points.Count) throw new Exception("Native tactical point cache initialization failed");
            Puts("Created private convoy AI zone: moves=" + actualPoints + ", physicalCover=" + covers);
        }
        private void InitializeGuardPost(ScientistNPC npc, Vector3 landing)
        {
            var car = Entity(Current.NpcCar[npc.net.ID.Value]);
            if (car == null || CachedListen == null || DesignContainers == null || CurrentContainer == null) throw new Exception("Guard home/AI policy unavailable");
            guardPosts[npc] = new GuardPost { Home = car.transform.position, Landing = landing,
                OldListen = npc.Brain.ListenRange, OldCachedListen = (float)CachedListen.GetValue(npc.Brain.Senses) };
            var post = guardPosts[npc];
            if (Vector3.Distance(post.Landing, post.Home) > 20)
            {
                var points = combatZone.GetMovePointsInRange(post.Home, 20, out int count);
                var path = new Rust.Ai.Gen2.RustNavMeshPath();
                bool found = false;
                foreach (var point in points.Take(count).Where(p => p != null && Vector3.Distance(p.transform.position, post.Home) <= 18)
                    .OrderBy(p => Vector3.Distance(p.transform.position, post.Home)).Take(8))
                    if (TacticalPoint(npc, point.transform.position, out var safe) && Vector3.Distance(safe, post.Home) <= 20 && TacticalPath(npc, landing, safe, path))
                    { post.Landing = safe; found = true; break; }
                if (!found)
                {
                    post.SafeHomeException = true;
                    PrintWarning("Guard has no validated home within 20m; retaining its original safe dismount point as this deployment's fixed guard post");
                }
            }
            npc.Brain.ListenRange = Math.Max(10, npc.Brain.ListenRange);
            CachedListen.SetValue(npc.Brain.Senses, npc.Brain.ListenRange); // Senses caches this value at native initialization.
            npc.Brain.Navigator.MaxRoamDistanceFromHome = 20;
            npc.Brain.Events.Memory.Position.Set(car.transform.position, 4);
        }
        private void AssignCombatZone(Dictionary<ScientistNPC, Vector3> landings)
        {
            foreach (var landing in landings)
            {
                var npc = landing.Key;
                previousInfoZones[npc] = npc.VirtualInfoZone;
                previousRoamLimits[npc] = npc.Brain.Navigator.MaxRoamDistanceFromHome;
                npc.VirtualInfoZone = combatZone;
                InitializeGuardPost(npc, landing.Value);
                // These guards belong to this moving activity, never to a monument sleep controller left at their spawn.
                foreach (var zone in AIInformationZone.zones.ToArray()) if (zone != null && zone != combatZone) zone.UnregisterSleepableEntity(npc.Brain);
                combatZone.RegisterSleepableEntity(npc.Brain);
                ((IAISleepable)npc.Brain).WakeAI();
            }
        }
        private void ClearGuardPosts()
        {
            foreach (var post in guardPosts)
                if (post.Key != null && !post.Key.IsDestroyed && post.Key.Brain != null)
                {
                    post.Key.Brain.ListenRange = post.Value.OldListen;
                    if (post.Key.Brain.Senses != null) CachedListen?.SetValue(post.Key.Brain.Senses, post.Value.OldCachedListen);
                }
            guardPosts.Clear();
        }
        private void ClearCombatZone()
        {
            foreach (var pair in previousInfoZones)
                if (pair.Key != null && !pair.Key.IsDestroyed && ReferenceEquals(pair.Key.VirtualInfoZone, combatZone))
                {
                    combatZone?.UnregisterSleepableEntity(pair.Key.Brain);
                    pair.Key.VirtualInfoZone = pair.Value;
                    if (previousRoamLimits.TryGetValue(pair.Key, out var previous) && pair.Key.Brain?.Navigator != null) pair.Key.Brain.Navigator.MaxRoamDistanceFromHome = previous;
                }
            ClearGuardPosts();
            previousInfoZones.Clear(); previousRoamLimits.Clear();
            if (combatZoneRoot != null) UnityEngine.Object.Destroy(combatZoneRoot);
            combatZoneRoot = null; combatZone = null;
        }
        private bool ApplyDeployment(Dictionary<ScientistNPC, Vector3> landings)
        {
            try { CreateCombatZone(landings); Deploy(landings); AssignCombatZone(landings); return true; }
            catch (Exception ex)
            {
                ClearCombatZone();
                Current.Phase = Phase.Patrol; Current.Members.Clear(); Current.AbsentSince = 0;
                if (!TryBoard("下车事务回滚") && Current == null) return false;
                Save(); UpdateMarkers(); PrintWarning("Dismount rolled back; activity retained: " + ex.Message);
                return false;
            }
        }
        // RustNavMeshAgent selects Unity or Rust/Recast and transforms independent-navmesh coordinates.
        // Direct Unity NavMesh queries cannot see the Rust backend's road navigation mesh.
        private bool SampleLanding(ScientistNPC npc, Vector3 candidate, out NavMeshHit hit)
            => npc.Brain.Navigator.Agent.SamplePosition(candidate, out hit, 3f, false);
        private bool TryLanding(ScientistNPC npc, BaseEntity car, List<Vector3> reserved, out Vector3 point, bool allowTeleport = false)
        {
            point = Vector3.zero;
            var agent = npc?.Brain?.Navigator?.Agent;
            if (agent == null || car == null || npc.IsDestroyed || npc.IsDead()) return false;
            // Only the initial deployment may widen its search; returning guards still walk to nearby points.
            foreach (bool teleport in allowTeleport ? new[] { false, true } : new[] { false })
            foreach (int encoded in teleport ? Rules.TeleportOffsets() : Rules.DismountOffsets())
            {
                int x = (int)Math.Round(encoded / 100.0); int z = encoded - x * 100;
                var candidate = car.transform.TransformPoint(new Vector3(x, 0, z));
                if (!SampleLanding(npc, candidate, out var nav)) continue;
                if (!Physics.Raycast(nav.position + Vector3.up * 0.5f, Vector3.down, out var ground, 1.5f, Rules.VehicleObstacleMask, QueryTriggerInteraction.Ignore)) continue;
                if (!Rules.SafeDismount(Vector3.Distance(nav.position, center), Vector3.Distance(nav.position, car.transform.position), ground.point.y - nav.position.y, ground.normal.y, teleport) ||
                    WaterLevel.Test(nav.position + Vector3.up * 0.1f, true, true, npc) || reserved.Any(v => Vector3.Distance(v, nav.position) < 1.3f)) continue;
                // Do not use the wider fallback to drop a guard on top of a player.
                if (teleport && BasePlayer.activePlayerList.Any(p => p != null && !p.IsNpc && Vector3.Distance(p.transform.position, nav.position) < 8)) continue;
                var overlaps = Physics.OverlapCapsule(nav.position + Vector3.up * 0.55f, nav.position + Vector3.up * 1.45f, 0.45f,
                    Rules.VehicleObstacleMask | Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                if (overlaps.Any(c => c != null && c.GetComponentInParent<ScientistNPC>() != npc && !(c is TerrainCollider))) continue;
                point = nav.position; return true;
            }
            return false;
        }
        private bool PlanDeployment(out Dictionary<ScientistNPC, Vector3> landings)
        {
            landings = new Dictionary<ScientistNPC, Vector3>(); var reserved = new List<Vector3>();
            foreach (var id in Current.Npcs.Where(x => !Current.Defeated.Contains(x)))
            {
                var npc = Entity(id) as ScientistNPC;
                if (!TryLanding(npc, Entity(Current.NpcCar[id]), reserved, out var point, true))
                {
                    var car = Entity(Current.NpcCar[id]);
                    dismountStatus = "no safe landing after " + landings.Count + " guards; agentType=" + (npc?.Brain?.Navigator?.Agent?.agentTypeID.ToString() ?? "missing") + "; car=" + (car == null ? "missing" : FormatPosition(car.transform.position));
                    return false;
                }
                landings.Add(npc, point); reserved.Add(point);
            }
            dismountStatus = "planned=" + landings.Count + "/" + (Current.ExpectedNpcs - Current.Defeated.Count);
            return Rules.DeploymentComplete(Current.ExpectedNpcs - Current.Defeated.Count, landings.Count, landings.Count);
        }
        private void Deploy(Dictionary<ScientistNPC, Vector3> landings)
        {
            int applied = 0;
            foreach (var pair in landings)
            {
                var npc = pair.Key; var agent = npc.Brain.Navigator.Agent;
                npc.GetMounted()?.DismountPlayer(npc, true); npc.SetParent(null, true); RestoreGuardContacts(npc); NormalizeWalkingGuard(npc); npc.Teleport(pair.Value);
                agent.enabled = true;
                if (!agent.Warp(pair.Value) || !agent.isOnNavMesh) throw new Exception("NPC Warp refused");
                npc.Brain.enabled = true; npc.Brain.SetEnabled(true);
                if (!npc.Brain.Navigator.SetDestination(pair.Value, BaseNavigator.NavigationSpeed.Normal)) throw new Exception("NPC navigation refused");
                npc.SendNetworkUpdate(); applied++;
            }
            if (!Rules.DeploymentComplete(Current.ExpectedNpcs - Current.Defeated.Count, landings.Count, applied)) throw new Exception("Incomplete guard deployment");
        }
        private void ResetPatrolWaits()
        {
            blockedSince = 0; waitingPassTarget = null; waitingPassSince = 0; obstacleWaits.Clear(); nextDetourAttempt = 0;
            foreach (var state in pushes.Values) state.NextPulse = Now + 2;
            // Existing exact collision pairs and short push protections survive until safe separation/expiry.
        }
        private void ResetCoverRecovery()
        { nextCoverRecovery.Clear(); nextCoverScan = nextCoverRecoveryLog = 0; coverRecoveryCount = 0; coverRecoveryStatus = null; }
        private void ScanFailedCoverStates()
        {
            if (Now < nextCoverScan || Current?.Phase != Phase.Battle) return;
            nextCoverScan = Now + 1;
            foreach (var id in Current.Npcs.Where(id => !Current.Defeated.Contains(id)))
            {
                var npc = Entity(id) as ScientistNPC;
                if (PolicyGuard(npc, out var post)) UpdateGuardPolicy(npc, post);
                else RecoverFailedCover(npc);
            }
        }
        // Scoped API for explicit diagnostics. It cannot alter foreign NPCs, patrols, or a successful cover state.
        private bool RecoverFailedCover(BaseEntity entity)
        {
            var npc = entity as ScientistNPC; var record = Find(npc);
            if (Current?.Phase != Phase.Battle || npc == null || npc.IsDestroyed || npc.IsDead() || npc.isMounted ||
                record?.Kind != "npc" || record.Event != Current.Id || !Current.Npcs.Contains(record.Id) || Current.Defeated.Contains(record.Id) ||
                !(npc.Brain?.CurrentState is ScientistBrain.TakeCoverState cover) ||
                !(FailedCoverStatus?.GetValue(cover) is StateStatus stateStatus) || stateStatus != StateStatus.Error || cover.TimeInState < 3 ||
                npc.Brain.Events == null || npc.Brain.AIDesign == null || npc.Brain.Navigator == null) return false;
            if (nextCoverRecovery.TryGetValue(record.Id, out var next) && Now < next) return false;
            nextCoverRecovery[record.Id] = Now + 10;
            var brain = npc.Brain; int oldSlot = brain.Events.CurrentInputMemorySlot;
            var oldTarget = oldSlot >= 0 ? brain.Events.Memory.Entity.Get(oldSlot) as BasePlayer : null;
            if (oldSlot >= 0 && !Fighter(oldTarget))
            {
                brain.Events.Memory.Entity.Set(null, oldSlot);
                brain.Navigator.ClearFacingDirectionOverride();
            }
            BasePlayer target = null;
            if (Rules.GuardInZone(Vector3.Distance(npc.transform.position, center)) && brain.Senses != null)
                target = brain.Senses.Players.OfType<BasePlayer>().Where(p => Fighter(p) && Vector3.Distance(p.transform.position, npc.transform.position) <= brain.SenseRange)
                    .OrderBy(p => ReferenceEquals(p, oldTarget) ? 0 : 1).ThenBy(p => Vector3.Distance(p.transform.position, npc.transform.position)).FirstOrDefault();
            var container = target != null ? PolicyContainer(brain, AIState.Chase) : null;
            if (container == null)
            {
                target = null;
                container = brain.AIDesign.GetFirstStateContainerOfType(AIState.Roam) ?? brain.AIDesign.GetFirstStateContainerOfType(AIState.Idle);
            }
            if (container == null || !brain.HasState(container.State)) { coverRecoveryStatus = "failed cover has no valid native fallback container"; return false; }
            int newSlot = container.InputMemorySlot;
            if (newSlot >= 0) brain.Events.Memory.Entity.Set(target, newSlot);
            float age = cover.TimeInState;
            if (!brain.SwitchToState(container.State, container.ID)) { coverRecoveryStatus = "native fallback transition refused"; return false; }
            // AIEvents.Init reserves slot 4 for the owner; reapply this container's explicit target slot after its native initialization.
            if (newSlot >= 0) brain.Events.Memory.Entity.Set(target, newSlot);
            brain.Events.Memory.AIPoint.Set(null, 4);
            coverRecoveryCount++; coverRecoveryStatus = container.State + "; authorizedTarget=" + (target != null) + "; failedAge=" + age.ToString("F1");
            if (Now >= nextCoverRecoveryLog) { Puts("Recovered failed convoy cover state: " + coverRecoveryStatus + "; count=" + coverRecoveryCount); nextCoverRecoveryLog = Now + 10; }
            return true;
        }
        private bool NormalizeWalkingGuard(HumanNPC npc)
        {
            // Standing LOS eyes use world-up, while native bounds follow the root rotation. A carried roll must not survive dismount.
            if (Current == null || (Current.Phase != Phase.Battle && Current.Phase != Phase.Returning) || npc == null || npc.IsDestroyed || npc.IsDead() ||
                npc.isMounted || npc.GetParentEntity() != null || npc.net == null || !Current.Npcs.Contains(npc.net.ID.Value) || Current.Defeated.Contains(npc.net.ID.Value)) return false;
            var record = FindExact(npc);
            if (record?.Kind != "npc" || record.Event != Current.Id) return false;
            var angles = npc.transform.eulerAngles;
            if (Math.Abs(Mathf.DeltaAngle(0, angles.x)) < .01f && Math.Abs(Mathf.DeltaAngle(0, angles.z)) < .01f) return false;
            npc.transform.rotation = Quaternion.Euler(0, angles.y, 0);
            // PlayerEyes.bodyRotation remains unchanged: the gun may still aim up/down while the standing body stays upright.
            npc.SendNetworkUpdate(); return true;
        }
        private static void WalkingAimPostfix(HumanNPC __instance) => instance?.NormalizeWalkingGuard(__instance);
        private bool PolicyGuard(ScientistNPC npc, out GuardPost post)
        {
            post = null;
            return healthy && patched && Current?.Phase == Phase.Battle && npc != null && !npc.IsDestroyed && !npc.IsDead() &&
                !npc.isMounted && ReferenceEquals(npc.VirtualInfoZone, combatZone) && guardPosts.TryGetValue(npc, out post);
        }
        private AIStateContainer PolicyContainer(BaseAIBrain brain, AIState state)
        {
            var containers = DesignContainers?.GetValue(brain.AIDesign) as Dictionary<int, AIStateContainer>;
            return containers?.Values.Where(c => c.State == state && c.Events != null && c.Events.Count > 0 &&
                (state != AIState.Combat || c.Events.Any(e => e is AttackTickAIEvent))).OrderBy(c => c.ID).FirstOrDefault();
        }
        private bool PolicySwitch(ScientistNPC npc, AIState state, BasePlayer target)
        {
            var brain = npc.Brain; var container = PolicyContainer(brain, state);
            if (container == null || !brain.HasState(state)) return false;
            int oldSlot = brain.Events.CurrentInputMemorySlot;
            if (oldSlot >= 0) brain.Events.Memory.Entity.Set(null, oldSlot);
            if (container.InputMemorySlot >= 0) brain.Events.Memory.Entity.Set(target, container.InputMemorySlot);
            if (!brain.SwitchToState(state, container.ID)) return false;
            if (container.InputMemorySlot >= 0) brain.Events.Memory.Entity.Set(target, container.InputMemorySlot);
            return true;
        }
        private bool PolicyTarget(ScientistNPC npc, GuardPost post)
            => Vector3.Distance(npc.transform.position, center) <= 150 && Fighter(post.Target) && Now - post.SeenAt <= 4 && Vector3.Distance(npc.transform.position, post.LastSeenPosition) <= npc.Brain.TargetLostRange;
        private bool PolicyPoint(ScientistNPC npc, GuardPost post, Vector3 point, float localRange, bool chasing)
            => Vector3.Distance(point, center) <= 145 && Vector3.Distance(point, npc.transform.position) <= localRange &&
                (chasing || Vector3.Distance(point, post.Home) <= 20 || post.SafeHomeException && Vector3.Distance(point, post.Landing) <= 3);
        private AIMovePoint GuardMovePoint(ScientistNPC npc, GuardPost post, BasePlayer target)
        {
            bool chasing = target != null && Fighter(target) && PolicyTarget(npc, post);
            var points = combatZone.GetMovePointsInRange(chasing ? post.LastSeenPosition : post.Home, 20, out int count);
            var desired = chasing ? post.LastSeenPosition : post.Landing;
            var candidates = points.Take(count).OfType<AIMovePoint>().Where(p => p != null && p.gameObject.activeInHierarchy && p.CanBeUsedBy(npc) &&
                PolicyPoint(npc, post, p.transform.position, chasing ? 20 : float.MaxValue, chasing))
                .OrderBy(p => Vector3.Distance(p.transform.position, desired)).Take(8);
            var path = new Rust.Ai.Gen2.RustNavMeshPath();
            foreach (var point in candidates)
                if (TacticalPath(npc, npc.transform.position, point.transform.position, path)) return point;
            return null;
        }
        private void UpdateGuardPolicy(ScientistNPC npc, GuardPost post)
        {
            NormalizeWalkingGuard(npc);
            var brain = npc.Brain;
            if (brain.Events == null || brain.Senses == null || brain.AIDesign == null) return;
            // Nearby real visibility wins over a stale monument target or a far-away cover order.
            var target = brain.Senses.Players.OfType<BasePlayer>().Where(p => Vector3.Distance(npc.transform.position, center) <= 150 && Fighter(p) &&
                Vector3.Distance(p.transform.position, npc.transform.position) <= brain.SenseRange && npc.CanSeeTarget(p))
                .OrderBy(p => Vector3.Distance(p.transform.position, npc.transform.position)).FirstOrDefault();
            bool visible = target != null; post.Visible = visible;
            if (visible)
            {
                post.Target = target; post.SeenAt = Now; post.LastSeenPosition = target.transform.position;
                brain.Senses.Memory.SetKnown(target, npc, brain.Senses);
                brain.Senses.Memory.SetLOS(target, true); // Only after the native visibility ray above succeeded.
            }
            else
            {
                if (post.Target != null) brain.Senses.Memory.SetLOS(post.Target, false);
                if (!PolicyTarget(npc, post)) post.Target = null;
            }
            if (post.Target != null)
            {
                post.Returning = false; post.ReturnSince = 0;
                if (Now < post.NextCorrection) return;
                bool inRange = visible && npc.IsTargetInRange(post.Target, out float ignored);
                var wanted = inRange ? AIState.Combat : AIState.Chase;
                var current = brain.CurrentState;
                var expected = PolicyContainer(brain, wanted);
                bool already = expected != null && CurrentContainer.GetValue(brain) is int containerId && containerId == expected.ID &&
                    (inRange ? current is ScientistBrain.CombatState : current is ScientistBrain.ChaseState);
                var old = brain.Events.CurrentInputMemorySlot >= 0 ? brain.Events.Memory.Entity.Get(brain.Events.CurrentInputMemorySlot) : null;
                // Native Combat retains its own short crouch/strafe cadence; do not reset healthy combat every scan.
                if (!already || !ReferenceEquals(old, post.Target))
                {
                    post.NextCorrection = Now + 3;
                    PolicySwitch(npc, wanted, post.Target);
                }
                return;
            }
            if (!post.Returning)
            {
                post.Returning = true; post.ReturnSince = Now; post.NextReturnAttempt = 0; post.Recovered = false;
                int slot = brain.Events.CurrentInputMemorySlot;
                if (slot >= 0) brain.Events.Memory.Entity.Set(null, slot);
                brain.Navigator.ClearFacingDirectionOverride();
                PolicySwitch(npc, AIState.Idle, null);
            }
            float away = Vector3.Distance(npc.transform.position, post.Landing);
            if (away <= 3)
            {
                brain.Navigator.Stop();
                if (!(brain.CurrentState is BaseAIBrain.BaseIdleState) && Now >= post.NextCorrection)
                { post.NextCorrection = Now + 3; PolicySwitch(npc, AIState.Idle, null); }
                return;
            }
            if (Now < post.NextReturnAttempt) return;
            post.NextReturnAttempt = Now + 5;
            // Idle can be left by design events; correct only while there is genuinely no authorized threat.
            PolicySwitch(npc, AIState.Idle, null);
            var pathHome = new Rust.Ai.Gen2.RustNavMeshPath();
            if (TacticalPath(npc, npc.transform.position, post.Landing, pathHome))
                brain.Navigator.SetDestination(post.Landing, BaseNavigator.NavigationSpeed.Normal);
            if (Now - post.ReturnSince < 30 || post.Recovered || Now < post.NextRecovery) return;
            // At most one same-entity recovery per return cycle, with a separate 60-second cooldown; preserve inventory, health and all defeated guards.
            if (!TacticalPoint(npc, post.Landing, out var safe) || Vector3.Distance(safe, post.Landing) > 1 ||
                BasePlayer.activePlayerList.Any(p => p != null && !p.IsNpc && Vector3.Distance(p.transform.position, safe) < 8)) return;
            post.Recovered = true; post.NextRecovery = Now + 60;
            var agent = brain.Navigator.Agent; agent.enabled = true;
            if (agent.Warp(safe)) { NormalizeWalkingGuard(npc); npc.Teleport(safe); brain.enabled = true; npc.SendNetworkUpdate(); }
            else PrintWarning("Guard home recovery Warp refused; guard remains alive for another walking attempt");
        }
        private static bool GuardRoamPrefix(HumanPathFinder __instance, BaseEntity ___npc, ref AIMovePoint __result)
        {
            var npc = ___npc as ScientistNPC;
            if (instance == null || !instance.PolicyGuard(npc, out var post)) return true;
            __result = instance.GuardMovePoint(npc, post, null); return false;
        }
        private static bool GuardChasePointPrefix(AIInformationZone __instance, BaseEntity __0, BaseEntity __1, ref AIMovePoint __result)
        {
            var npc = __1 as ScientistNPC;
            if (instance == null || __instance != instance.combatZone || !instance.PolicyGuard(npc, out var post)) return true;
            __result = instance.GuardMovePoint(npc, post, __0 as BasePlayer); return false;
        }
        private static bool GuardCoverPrefix(AIInformationZone __instance, Vector3 __0, Vector3 __1, float __2, float __3, BaseEntity __4, ref AICoverPoint __result)
        {
            var npc = __4 as ScientistNPC;
            if (instance == null || __instance != instance.combatZone || !instance.PolicyGuard(npc, out var post)) return true;
            __result = null;
            if (!instance.PolicyTarget(npc, post)) return false;
            var candidates = __instance.GetComponentsInChildren<AICoverPoint>().Where(p => p.CanBeUsedBy(npc) &&
                instance.PolicyPoint(npc, post, p.transform.position, Math.Min(8, __3), true) &&
                Vector3.Distance(__0, p.transform.position) >= __2 &&
                Vector3.Dot(p.transform.forward, (__1 - p.transform.position).normalized) >= 1 - p.coverDot)
                .OrderBy(p => Vector3.Distance(__0, p.transform.position)).Take(4);
            var path = new Rust.Ai.Gen2.RustNavMeshPath();
            foreach (var point in candidates)
                if (instance.TacticalPath(npc, __0, point.transform.position, path)) { __result = point; break; }
            return false;
        }
        private bool Fighter(BasePlayer p) => !cleaning && healthy && Current != null && Current.Phase == Phase.Battle && p != null && !p.IsNpc && p.IsConnected && !p.IsDead() && Current.Members.Contains(p.userID) && Vector3.Distance(p.transform.position, center) <= 150;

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
        // Native ThrownWeapon/BaseLauncher set creatorEntity=player; TimedExplosive passes that player as HitInfo.Initiator.
        // Thus this includes native player rockets/grenades/C4, while rejecting automated/unknown sources without OwnerID guessing.
        private bool Direct(BasePlayer p, HitInfo hit) => p != null && !p.IsNpc && p.IsConnected && !p.IsDead() && ReferenceEquals(hit.Initiator, p) && !(hit.WeaponPrefab is BaseVehicle) && !(hit.WeaponPrefab is HotAirBalloon) && hit.damageTypes.Total() > 0;
        private bool TeamTurret(AutoTurret turret)
        {
            // Native turret bullets carry the actual turret as Initiator. Never infer its owner from creatorEntity.
            return !cleaning && healthy && patched && Current?.Phase==Phase.Battle && turret!=null && !turret.IsDestroyed &&
                !(turret is NPCAutoTurret) && turret.OwnerID!=0 && Current.Members.Contains(turret.OwnerID) && Find(turret)==null;
        }
        private bool GuardAttack(BaseEntity victim,Record record,HitInfo hit)
        {
            if(hit==null || victim==null || record?.Kind!="npc" || record.Dead || !healthy || !patched || Current==null ||
                Current.Id!=record.Event || Current.Phase!=Phase.Battle || Vector3.Distance(victim.transform.position,center)>150)return false;
            // Owner may be offline; the unchanged presence timer still requires a real living teammate in-zone.
            return Fighter(hit.InitiatorPlayer) && Direct(hit.InitiatorPlayer,hit) || TeamTurret(hit.Initiator as AutoTurret);
        }
        private object CanEntityBeTargeted(BaseEntity target,BaseEntity attacker)
        {
            var record=Find(target);if(record?.Kind!="npc" || !(attacker is AutoTurret turret))return null;
            return Current?.Id==record.Event && !record.Dead && Vector3.Distance(target.transform.position,center)<=150 && TeamTurret(turret);
        }
        private static readonly MethodInfo TurretEnterMethod = AccessTools.Method(typeof(TriggerBase), "OnEntityEnter", new[] { typeof(BaseEntity) });
        private int turretCandidateRepairs, turretCandidateRemovals;
        private double nextTurretRepairWarning;
        private void RefreshTurretCandidates(AutoTurret turret)
        {
            var trigger = turret?.targetTrigger;
            if (Current == null || turret == null || turret.IsDestroyed || trigger == null || !trigger.enabled || trigger.contents == null) return;
            if (turret.target is ScientistNPC current && Find(current)?.Kind == "npc" &&
                CanEntityBeTargeted(current, turret) is bool currentAllowed && !currentAllowed) turret.SetTarget(null);
            // Most native turrets are unrelated. Only a team turret or one retaining our candidates needs work.
            if (!TeamTurret(turret) && (trigger.entityContents == null || !trigger.entityContents.Any(e => Find(e)?.Kind == "npc"))) return;
            // Physical entrants are already recorded here even if TruePVE rejected their candidate registration.
            // Use native scan cadence and its existing local list; never search the map or force a target.
            foreach (var obj in trigger.contents.ToArray())
            {
                var npc = obj == null ? null : obj.ToBaseEntity() as ScientistNPC;
                if (npc == null || Find(npc)?.Kind != "npc") continue;
                bool registered = trigger.entityContents != null && trigger.entityContents.Contains(npc);
                bool allowed = !npc.IsDead() && Vector3.Distance(npc.transform.position, turret.transform.position) <= turret.sightRange &&
                    CanEntityBeTargeted(npc, turret) is bool canTarget && canTarget;
                if (registered && !allowed)
                {
                    trigger.entityContents.Remove(npc);
                    trigger.OnEntityLeaveTrigger?.Invoke(npc);
                    if (turret.target == npc) turret.SetTarget(null);
                    turretCandidateRemovals++;
                }
                else if (!registered && allowed)
                {
                    // Replay the native method, including other plugins' entry hooks and the turret's authDirty callback.
                    // Leave physical contents intact so claim/handoff can retry without an exit/re-enter movement.
                    TurretEnterMethod.Invoke(trigger, new object[] { npc });
                    if (trigger.entityContents != null && trigger.entityContents.Contains(npc)) turretCandidateRepairs++;
                }
            }
        }
        private static void TurretScanPrefix(AutoTurret __instance)
        {
            if (instance == null) return;
            try { instance.RefreshTurretCandidates(__instance); }
            catch (Exception ex)
            {
                // A compatibility failure must not interrupt the server's native turret scan queue.
                if (instance.Now < instance.nextTurretRepairWarning) return;
                instance.nextTurretRepairWarning = instance.Now + 30;
                instance.PrintWarning("Turret candidate refresh failed; native scan continues: " + ex.GetBaseException().Message);
            }
        }
        private object OnTurretTarget(AutoTurret turret,BaseCombatEntity target)
        { return CanEntityBeTargeted(target,turret) is bool allowed && !allowed ? (object)false : null; }
        private bool? Damage(BaseEntity victim, HitInfo hit)
        {
            if (hit == null || victim == null) return null;
            var r = Find(victim);
            if (r != null)
            {
                var p = hit.InitiatorPlayer;
                if (p != null && !p.IsNpc && healthy && Current?.Id == r.Event && (r.Kind == "car" || r.Kind == "part" || r.Kind == "npc")) ClaimActor(p, victim, hit);
                return GuardAttack(victim,r,hit);
            }
            var source = Find(hit.Initiator) ?? Find(hit.Initiator?.creatorEntity);
            if (source == null) return null;
            if (cleaning || source.Kind != "npc" || Current?.Id != source.Event || Current.Phase != Phase.Battle || !(Entity(source.Id) is ScientistNPC sourceNpc) || !Rules.GuardInZone(Vector3.Distance(sourceNpc.transform.position, center))) return false;
            if (victim is BasePlayer player) return Fighter(player);
            return victim is BaseVehicle && victim.OwnerID != 0 && Current.Members.Contains(victim.OwnerID) && Vector3.Distance(victim.transform.position, center) <= 150;
        }
        private object CanEntityTakeDamage(BaseEntity e, HitInfo hit) => Damage(e, hit);
        private object OnEntityTakeDamage(BaseCombatEntity e, HitInfo hit)
        {
            if (Damage(e, hit) != false) return null;
            hit.damageTypes.Clear(); hit.DidHit = false; hit.DoHitEffects = false; return true;
        }
        private object OnNpcTarget(BaseEntity npc, BaseEntity target) => Find(npc)?.Kind == "npc" && (!Fighter(target as BasePlayer) || !Rules.GuardInZone(Vector3.Distance(npc.transform.position, center)) || npc is ScientistNPC scientist && !scientist.CanSeeTarget(target)) ? (object)true : null;
        private void OnEntityDeath(ScientistNPC npc, HitInfo hit)
        {
            var r = FindExact(npc); if (r?.Kind != "npc" || cleaning || r.Event != Current?.Id) return;
            if (!GuardAttack(npc,r,hit)) { Finish("守军异常死亡"); return; }
            r.Dead = true; r.Members = Current.Members.ToList();
            MarkConvoyRecord(r);
            if (!Rules.Defeat(Current, r.Id, Now) || !Save()) return;
            TryComplete();
        }
        private object OnCorpsePopulate(NPCPlayer npc, NPCPlayerCorpse corpse)
        {
            var r = FindExact(npc); if (r?.Kind != "npc" || corpse == null || cleaning) return null;
            var copy = new Record { Event = r.Event, Kind = "corpse", Prefab = corpse.PrefabName, Members = r.Members.ToList(), Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) };
            pending[corpse] = copy; corpse.OwnerID = copy.Token; IndexContainers(corpse);
            if (corpse.net != null) { Attach(corpse, copy); pending.Remove(corpse); }
            NextTick(() => { copy.Filled = true; MarkConvoyRecord(copy); Save(); });
            return null;
        }
        private void OnEntitySpawned(BaseEntity e)
        {
            if (pending.TryGetValue(e, out var r) && e.net != null) Attach(e, r);
            if (corpseDrop != null && e is DroppedItemContainer)
            {
                var copy = new Record { Event = corpseDrop.Event, Kind = "corpse", Prefab = e.PrefabName, Members = corpseDrop.Members.ToList(), Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) };
                Attach(e, copy); NextTick(() => { copy.Filled = true; MarkConvoyRecord(copy); Save(); });
            }
        }
        private void OnEntityKill(BaseNetworkable e)
        {
            var entity = e as BaseEntity; var r = FindExact(entity); if (r == null) return;
            ForgetContainers(entity); if (live.TryGetValue(r.Id, out var tracked) && ReferenceEquals(tracked, entity)) live.Remove(r.Id);
            bool emptyCargo = r.Kind == "box" && Current?.Phase == Phase.Looting && entity is LootContainer cargo && cargo.inventory != null && cargo.inventory.itemList.Count == 0;
            if (!cleaning && !spawning && Current?.Id == r.Event && !r.Dead && !emptyCargo && (r.Kind == "npc" || r.Kind == "car" || r.Kind == "box"))
                { string eventId = r.Event; NextTick(() => { if (Rules.SameEvent(eventId, Current?.Id, cleaning)) Finish("活动实体异常消失"); }); }
            // Dead NPC record remains until corpse creation completes.
            if (r.Kind != "npc") RemoveConvoyRecord(r.Id, r);
            if (!cleaning) Save();
        }
        private void SetCrate(HackableLockedCrate box, bool unlocked)
        {
            box.CancelInvoke(box.HackProgress); box.CancelInvoke(box.SpawnLoot); box.shouldDecay = false; box.RefreshDecay();
            box.SetFlag(BaseEntity.Flags.Reserved1, false); box.SetFlag(BaseEntity.Flags.Reserved3, unlocked); box.SetFlag(BaseEntity.Flags.Locked, false);
            box.isLootable = unlocked; box.SendNetworkUpdate();
            var field = AccessTools.Field(typeof(HackableLockedCrate), "mapMarkerInstance");
            var marker = field?.GetValue(box) as BaseEntity;
            if (marker != null && !marker.IsDestroyed) marker.Kill();
            field?.SetValue(box, null);
        }
        private object Loot(BasePlayer p, BaseEntity e)
        {
            var r = Find(e); if (r == null) return null;
            if (!healthy || !patched || p == null || !r.Members.Contains(p.userID) || cleaning && r.Kind != "corpse") return false;
            if (r.Kind == "corpse") return null;
            if (r.Kind == "box" && Current?.Id == r.Event && Current.Phase == Phase.Looting && Now < Current.LootUntil) return null;
            return false;
        }
        private object CanLootEntity(BasePlayer p, StorageContainer e) => Loot(p, e);
        private object CanLootEntity(BasePlayer p, LootableCorpse e) => Loot(p, e);
        private object CanLootEntity(BasePlayer p, DroppedItemContainer e) => Loot(p, e);
        private object ShouldBLPopulate_Container(ulong id)
        { return ledger != null && ledger.Entities.TryGetValue(id, out var r) && r.Kind == "box" && r.Filled ? (object)false : null; }
        private double nextMarkerRecovery, nextMarkerWarning;
        private const string NameMarkerPrefab = "assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab";
        private const string RadiusMarkerPrefab = "assets/prefabs/tools/map/genericradiusmarker.prefab";
        private bool ValidMarker(ulong id, Record r, BaseEntity e)
        {
            return r != null && r.Event == Current?.Id && r.Kind == "marker" && e != null && !e.IsDestroyed &&
                e.net != null && e.net.ID.Value == id && e.OwnerID == r.Token && e.PrefabName == r.Prefab &&
                (r.Prefab == NameMarkerPrefab && e is VendingMachineMapMarker || r.Prefab == RadiusMarkerPrefab && e is MapMarkerGenericRadius);
        }
        private void MarkerWarning(string message)
        {
            if (Now < nextMarkerWarning) return;
            nextMarkerWarning = Now + 30;
            PrintWarning("Map marker retry; combat and cargo retained: " + message);
        }
        private void UpdateMarkers()
        {
            if (Current == null || !healthy) return;
            bool changed = false;
            foreach (var pair in ConvoyRecords(Current.Id).Where(x => x.Value.Kind == "marker").ToArray())
            {
                if (ValidMarker(pair.Key, pair.Value, Entity(pair.Key))) continue;
                // A reused ID or changed owner is not ours to destroy.
                RemoveConvoyRecord(pair.Key, pair.Value); if (!ledger.Entities.ContainsKey(pair.Key)) live.Remove(pair.Key); changed = true;
            }
            if (changed && !Save()) return;
            if (Now >= nextMarkerRecovery)
            {
                nextMarkerRecovery = Now + 5;
                foreach (string prefab in new[] { NameMarkerPrefab, RadiusMarkerPrefab })
                {
                    if (!healthy || Current == null) return;
                    if (ConvoyRecords(Current.Id).Any(x => x.Value.Kind == "marker" && x.Value.Prefab == prefab && ValidMarker(x.Key, x.Value, Entity(x.Key)))) continue;
                    try { Spawn(prefab, center, "marker"); }
                    catch (Exception ex) { MarkerWarning(prefab + ": " + ex.Message); }
                }
            }
            if (!healthy || Current == null) return;
            string state = boardingRecovery ? "停车恢复归车" : Current.Phase == Phase.Settling ? "奖励结算中" : Current.Phase == Phase.Preparing ? "准备出发" : Current.Phase == Phase.Patrol ? "巡逻 · 首击认领" : Current.Phase == Phase.Returning ? "守军回车" : Current.Phase == Phase.Battle ? "队伍交战 · 剩余" + (Current.ExpectedNpcs - Current.Defeated.Count) + "人" : "搜刮 · 剩余" + Math.Ceiling(Math.Max(0, Current.LootUntil - Now) / 60) + "分钟";
            string text = CurrentTier.Name + "装甲车队 | " + state + " | 战区150米";
            foreach (var pair in ConvoyRecords(Current.Id).Where(x => x.Value.Kind == "marker").ToArray())
            {
                var e = Entity(pair.Key); if (!ValidMarker(pair.Key, pair.Value, e)) continue;
                try
                {
                    bool moved = !e.transform.position.Equals(center), needsUpdate = moved || pendingMarkerUpdates.Contains(pair.Key);
                    if (e is VendingMachineMapMarker name) needsUpdate |= !string.Equals(name.markerShopName, text, StringComparison.Ordinal);
                    if (e is MapMarkerGenericRadius radius) needsUpdate |= radius.radius != 0.25f || radius.alpha != 0.65f || !radius.color1.Equals(Color.yellow) || !radius.color2.Equals(Color.black);
                    if (!needsUpdate) continue;
                    pendingMarkerUpdates.Add(pair.Key);
                    if (moved) e.transform.position = center;
                    if (e is VendingMachineMapMarker updateName) updateName.markerShopName = text;
                    if (e is MapMarkerGenericRadius updateRadius) { updateRadius.radius = 0.25f; updateRadius.alpha = 0.65f; updateRadius.color1 = Color.yellow; updateRadius.color2 = Color.black; updateRadius.SendUpdate(); }
                    e.SendNetworkUpdate(); pendingMarkerUpdates.Remove(pair.Key);
                }
                catch (Exception ex) { MarkerWarning("update: " + ex.Message); }
            }
        }
        private object CanHackCrate(BasePlayer p, HackableLockedCrate e) => Find(e) != null ? (object)false : null;
        private object CanMountEntity(BasePlayer p, BaseMountable e) => Find(e) != null && !(p != null && p.IsNpc && Find(p)?.Event == Current?.Id) ? (object)false : null;
        private object CanPickupEntity(BasePlayer p, BaseCombatEntity e) => Find(e) != null ? (object)false : null;
        private static bool OwnsIndexedContainer(BaseEntity owner, ItemContainer container)
        {
            if (owner == null || owner.IsDestroyed || container == null) return false;
            if (owner is LootableCorpse corpse) return corpse.containers != null && corpse.containers.Any(c => ReferenceEquals(c, container));
            return owner is ModularCar car && car.Inventory != null &&
                (ReferenceEquals(car.Inventory.ModuleContainer, container) || ReferenceEquals(car.Inventory.ChassisContainer, container));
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
            if (owner == null || owner.IsDestroyed) return;
            var containers = new HashSet<ItemContainer>();
            if (owner is LootableCorpse corpse && corpse.containers != null)
                foreach (var container in corpse.containers) if (container != null) containers.Add(container);
            if (owner is ModularCar car && car.Inventory != null)
            {
                if (car.Inventory.ModuleContainer != null) containers.Add(car.Inventory.ModuleContainer);
                if (car.Inventory.ChassisContainer != null) containers.Add(car.Inventory.ChassisContainer);
            }
            if (containers.Count == 0) return;
            entityContainers[owner] = containers;
            foreach (var container in containers) containerOwners[container] = owner;
        }
        private BaseEntity ContainerEntity(ItemContainer container)
        {
            if (container == null) return null;
            if (container.entityOwner != null) return container.entityOwner;
            // Ordinary player inventories are not indexed; never search every activity entity on item movement.
            if (!containerOwners.TryGetValue(container, out var owner)) return null;
            if (OwnsIndexedContainer(owner, container)) return owner;
            IndexContainers(owner); // Retire obsolete slots and rebuild only this exact known owner.
            return containerOwners.TryGetValue(container, out owner) && OwnsIndexedContainer(owner, container) ? owner : null;
        }
        private bool Transfer(Item item, ItemContainer dest, BasePlayer actor)
        {
            if(NativeNpcCorpseTransfer(item,dest,actor))return true;
            var destination = Find(ContainerEntity(dest));
            if (destination != null && !ReferenceEquals(item?.parent, dest))
            {
                // Only precise synchronous native creation scopes may insert; an actor-less split/automation is not proof of native loot.
                bool populating = destination.Kind == "corpse" && ((npcDeathScope != null && ReferenceEquals(ContainerEntity(dest),npcCorpseContext?.Corpse)) ||
                    (corpseDrop != null && corpseDrop.Event == destination.Event && corpseDrop.Members.SequenceEqual(destination.Members)));
                if (!Rules.AllowDeposit(false, actor != null, spawning || populating || MobileEventRewards?.Call("CanInsertReward", item, dest) is bool rewardInsertion && rewardInsertion)) return false;
            }
            BaseEntity source = ContainerEntity(item?.parent);
            var r = Find(source); if (r == null) return true;
            if (ReferenceEquals(r, corpseDrop) && destination?.Kind == "corpse" && destination.Event == r.Event) return true;
            if (ReferenceEquals(item.parent, dest)) return true;
            return dest?.playerOwner != null && Loot(dest.playerOwner, source) == null;
        }
        private object CanMoveItem(Item item, PlayerInventory inventory, ItemContainerId target, int slot, int amount)
        {
            var source = ContainerEntity(item?.parent); var destination = ContainerEntity(inventory?.FindContainer(target));
            if (Find(destination) != null && !ReferenceEquals(item?.parent, inventory?.FindContainer(target))) return false;
            if (Find(source) == null) return null;
            var player = inventory?.GetBaseEntity() as BasePlayer;
            return player == null || Loot(player, source) != null ? (object)false : null;
        }
        private bool InstallPatches()
        {
            try
            {
                if (PreventLooting == null) throw new Exception("PreventLooting required");
                harmony = harmony ?? new Harmony(PatchId);
                harmony.UnpatchAll(PatchId); // Every cold-start and dependency-load path installs exactly one owner patch set.
                Patch(AccessTools.Method(PreventLooting.GetType(), "xCanLootEntity", new[] { typeof(BasePlayer), typeof(BaseEntity) }), nameof(LootPrefix));
                Patch(AccessTools.Method(PreventLooting.GetType(), "CanLootEntity", new[] { typeof(BasePlayer), typeof(LootableCorpse) }), nameof(LootPrefix));
                if (TurretEnterMethod == null) throw new MissingMethodException("TriggerBase.OnEntityEnter");
                Patch(AccessTools.Method(typeof(AutoTurret), "TargetScan", Type.EmptyTypes), nameof(TurretScanPrefix));
                Patch(typeof(Item).GetMethods().Single(m => m.Name == "MoveToContainer"), nameof(MovePrefix));
                Patch(AccessTools.Method(typeof(LootContainer), "SpawnLoot", Type.EmptyTypes), nameof(SpawnLootPrefix));
                Patch(AccessTools.Method(typeof(TravellingVendor), "OnAttacked", new[] { typeof(HitInfo) }), nameof(VendorAttackedPrefix));
                Patch(AccessTools.Method(typeof(TravellingVendor), "SV_OpenMenu"), nameof(VendorMenuPrefix));
                Patch(AccessTools.Method(typeof(NPCPlayer),"ApplyInheritedVelocity",new[]{typeof(Vector3)}),nameof(BoardedInheritedVelocityPrefix));
                var npcCorpse = AccessTools.Method(typeof(NPCPlayer), "CreateCorpse");
                if (npcCorpse == null) throw new MissingMethodException("NPCPlayer.CreateCorpse");
                harmony.Patch(npcCorpse, new HarmonyMethod(typeof(ConvoyEvent), nameof(NpcCorpsePrefix)), finalizer: new HarmonyMethod(typeof(ConvoyEvent), nameof(NpcCorpseFinalizer)));
                var takeFrom=AccessTools.Method(typeof(LootableCorpse),"TakeFrom",new[]{typeof(BaseEntity),typeof(ItemContainer),typeof(ItemContainer),typeof(ItemContainer)});
                if(takeFrom==null)throw new MissingMethodException("LootableCorpse.TakeFrom fixed three-container overload");
                harmony.Patch(takeFrom,new HarmonyMethod(typeof(ConvoyEvent),nameof(NpcTakeFromPrefix)),finalizer:new HarmonyMethod(typeof(ConvoyEvent),nameof(NpcTakeFromFinalizer)));
                var drop = AccessTools.Method(typeof(LootableCorpse), "DropItems", Type.EmptyTypes);
                if (drop == null) throw new MissingMethodException("LootableCorpse.DropItems");
                harmony.Patch(drop, new HarmonyMethod(typeof(ConvoyEvent), nameof(CorpseDropPrefix)), finalizer: new HarmonyMethod(typeof(ConvoyEvent), nameof(CorpseDropFinalizer)));
                Patch(AccessTools.Method(typeof(BaseNavigator), "SetDestination", new[] { typeof(Vector3), typeof(float), typeof(float), typeof(float) }), nameof(DestinationPrefix));
                var aim = AccessTools.Method(typeof(HumanNPC), "SetAimDirection", new[] { typeof(Vector3) });
                if (aim == null) throw new MissingMethodException("HumanNPC.SetAimDirection");
                harmony.Patch(aim, postfix: new HarmonyMethod(typeof(ConvoyEvent), nameof(WalkingAimPostfix)));
                Patch(AccessTools.Method(typeof(HumanPathFinder), "GetBestRoamPoint", new[] { typeof(Vector3), typeof(Vector3), typeof(Vector3), typeof(float), typeof(float) }), nameof(GuardRoamPrefix));
                Patch(AccessTools.Method(typeof(AIInformationZone), "GetBestMovePointNear"), nameof(GuardChasePointPrefix));
                Patch(AccessTools.Method(typeof(AIInformationZone), "GetBestCoverPoint"), nameof(GuardCoverPrefix));
                return true;
            }
            catch (Exception ex) { PrintError("Patch failure: " + ex.Message); harmony?.UnpatchAll(PatchId); return false; }
        }
        private void Patch(MethodInfo target, string prefix) { if (target == null) throw new MissingMethodException(prefix); harmony.Patch(target, new HarmonyMethod(typeof(ConvoyEvent), prefix)); }
        private static bool LootPrefix(BasePlayer __0, BaseEntity __1, ref object __result)
        { if (instance?.Find(__1) == null) return true; __result = instance.Loot(__0, __1); return false; }
        private static bool MovePrefix(Item __instance, ItemContainer __0, BasePlayer __4, ref bool __result)
        { if (instance == null || instance.Transfer(__instance, __0, __4)) return true; __result = false; return false; }
        private static void NpcCorpsePrefix(NPCPlayer __instance,out NpcCorpseContext __state)
        {
            __state=npcCorpseContext;
            var r=instance?.FindExact(__instance);
            npcCorpseContext=r?.Kind == "npc" && __instance.inventory!=null ? new NpcCorpseContext{Record=r,Npc=__instance,Main=__instance.inventory.containerMain,Wear=__instance.inventory.containerWear,Belt=__instance.inventory.containerBelt} : null;
            npcDeathScope=npcCorpseContext?.Record;
        }
        private static void NpcCorpseFinalizer(NpcCorpseContext __state)
        { npcCorpseContext=__state;npcDeathScope=__state?.Record; }
        private static void NpcTakeFromPrefix(LootableCorpse __instance,BaseEntity __0,ItemContainer __1,ItemContainer __2,ItemContainer __3,out NPCPlayerCorpse __state)
        {
            __state=npcTransferCorpse;npcTransferCorpse=null;
            var context=npcCorpseContext;
            if(context==null || !ReferenceEquals(__0,context.Npc) || !(__instance is NPCPlayerCorpse corpse) || corpse.containers!=null ||
                !ReferenceEquals(__1,context.Main) || !ReferenceEquals(__2,context.Wear) || !ReferenceEquals(__3,context.Belt) ||
                context.Corpse!=null && !ReferenceEquals(context.Corpse,corpse))return;
            context.Corpse=corpse;npcTransferCorpse=corpse;
        }
        private static void NpcTakeFromFinalizer(NPCPlayerCorpse __state) { npcTransferCorpse=__state; }
        private static bool NativeNpcCorpseTransfer(Item item,ItemContainer destination,BasePlayer actor)
        {
            var context=npcCorpseContext;
            return actor==null && item?.parent!=null && destination!=null && context!=null && npcTransferCorpse!=null &&
                ReferenceEquals(context.Corpse,npcTransferCorpse) && ReferenceEquals(destination.entityOwner,npcTransferCorpse) &&
                (ReferenceEquals(item.parent,context.Main) || ReferenceEquals(item.parent,context.Wear) || ReferenceEquals(item.parent,context.Belt));
        }

        private static void CorpseDropPrefix(LootableCorpse __instance, out Record __state)
        { __state = corpseDrop; corpseDrop = instance?.Find(__instance); }
        private static void CorpseDropFinalizer(Record __state) { corpseDrop = __state; }
        private static bool VendorAttackedPrefix(TravellingVendor __instance, HitInfo __0)
        { if (instance?.Find(__instance) == null) return true; instance.ClaimActor(__0?.InitiatorPlayer, __instance, __0); return false; }
        private static bool VendorMenuPrefix(TravellingVendor __instance) => instance?.Find(__instance) == null;
        private object OnPlayerAttack(BasePlayer player, HitInfo hit)
        { if (hit?.HitEntity is TravellingVendor vendor && Find(vendor) != null) ClaimActor(player, vendor, hit); return null; }
        private static bool PushedHurtTriggerPrefix(TriggerHurtNotChild __instance)
        { return instance == null || instance.ProtectedPushedCar(__instance.SourceEntity) == null; }
        private static bool SpawnLootPrefix(LootContainer __instance)
        { var r = instance?.Find(__instance); if (r?.Kind != "box") return true; if (r.Populated) return false; r.Populated = true; instance.MarkConvoyRecord(r); return true; }
        private static void DestinationPrefix(BaseNavigator __instance, ref Vector3 __0)
        {
            if (instance?.Find(__instance.BaseEntity)?.Kind != "npc") return;
            if (instance.Current == null || !Rules.CanNavigate(instance.Current.Phase)) { __0 = __instance.BaseEntity.transform.position; return; }
            Vector3 offset = __0 - instance.center; if (offset.magnitude > 140) __0 = instance.center + offset.normalized * 140;
            if (instance.PolicyGuard(__instance.BaseEntity as ScientistNPC, out var post))
            {
                var npc = (ScientistNPC)__instance.BaseEntity;
                if (instance.PolicyTarget(npc, post) && !post.Visible) __0 = post.LastSeenPosition;
                if (!instance.PolicyTarget(npc, post) && !instance.PolicyPoint(npc, post, __0, float.MaxValue, false)) __0 = post.Landing;
                var path = new Rust.Ai.Gen2.RustNavMeshPath();
                if (!instance.TacticalPath(npc, npc.transform.position, __0, path)) __0 = npc.transform.position;
            }
        }
        private static string PlayerEndMessage(string reason)
        {
            switch (reason)
            {
                case "无人认领巡逻累计1小时": return "装甲车队无人认领，已撤离。";
                case "搜刮20分钟结束": return "装甲车队搜刮结束，未取主箱与车上物资已清理。";
                default: return "装甲车队因故结束，未取主箱与车上物资已清理；有奖励疑问请联系管理员。";
            }
        }
        private sealed class ConvoyCleanupItem
        {
            public Record Record;
            public BaseEntity Entity, Parent;
            public ulong Id, Token;
            public string Prefab;
            public int Depth, RetainedDetaches, TreeIndex, Restarts;
            public List<ConvoyCleanupNode> Tree;
            public HashSet<BaseEntity> Seen;
        }
        private sealed class ConvoyCleanupNode
        {
            public BaseEntity Entity, Parent; public Record Record; public ulong Id, Token; public string Prefab;
            public int ChildCount, ChildIndex, Priority; public readonly List<BaseEntity> Children = new List<BaseEntity>();
        }
        private sealed class ConvoyCleanup
        {
            public Run Run;
            public string Reason, Map;
            public int Generation;
            public bool Scheduled, Failed, Prepared;
            public int PrepareAt;
            public ConvoyCleanupItem[] Captured;
            public readonly Queue<ConvoyCleanupItem>[] Depths = new Queue<ConvoyCleanupItem>[17];
            public readonly Queue<ConvoyCleanupItem> Items = new Queue<ConvoyCleanupItem>();
        }
        private const int MaximumCleanupRecords = 2048;
        private ConvoyCleanup convoyCleanup;
        private int cleanupGeneration;
        private double cleanupPreparationMs, maximumCleanupMs;
        private long cleanupSteps;
        private string cleanupStatus;
        private bool CleanupWorldMatches(string expected) => mapBound && ledger.SaveIdentity == expected && expected ==
            MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
        private void DetachCleanupPlayers(BaseEntity root = null)
        {
            // A player can step onto a parked carrier between slices. Recheck its current subtree
            // immediately before Kill, in addition to the initial whole-player detach.
            var players = root == null ? BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList).ToArray() : root.GetComponentsInChildren<BasePlayer>(true);
            foreach (var player in players)
            {
                if (player == null || player.IsNpc || root == null && Find(player.GetParentEntity())?.Event != Current?.Id) continue;
                Vector3 pos = player.transform.position;
                player.GetMounted()?.DismountPlayer(player, true);
                if (player.isMounted) throw new Exception("Cleanup rider could not dismount");
                player.SetParent(null, true);
                if (player.isMounted || player.GetParentEntity() != null) throw new Exception("Cleanup rider reattached");
            }
            if (root != null)
                foreach (var player in root.GetComponentsInChildren<BasePlayer>(true))
                    if (player != null && !player.IsNpc) throw new Exception("Cleanup rider entered subtree during detachment");
        }
        private void DetachRetainedCorpses(BaseEntity root)
        {
            var world = ledger.SaveIdentity; var run = Current;
            foreach (var entity in root.GetComponentsInChildren<BaseEntity>(true))
            {
                if (entity == null || entity.IsDestroyed || ReferenceEquals(entity, root) || !(entity is LootableCorpse) && !(entity is DroppedItemContainer)) continue;
                var record = FindExact(entity);
                if (record != null && (record.Kind != "corpse" || entity.net == null || entity.net.ID.Value != record.Id || entity.OwnerID != record.Token || entity.PrefabName != record.Prefab ||
                    !ledger.Entities.TryGetValue(record.Id, out var current) || !ReferenceEquals(record, current))) throw new Exception("Retained corpse proof changed");
                // This includes player and other plugins' bodies. Detaching preserves their
                // original loot rules and inventory; it never creates convoy ownership.
                entity.SetParent(null, true);
                if (!ReferenceEquals(Current, run) || !CleanupWorldMatches(world)) throw new Exception("Corpse detach context changed");
                if (entity.IsDestroyed || entity.GetParentEntity() != null) throw new Exception("Retained corpse reattached");
            }
        }
        private ConvoyCleanupNode CaptureConvoyCleanupNode(BaseEntity entity)
        {
            var record = FindExact(entity);
            bool player = entity is BasePlayer p && !p.IsNpc;
            bool body = entity is LootableCorpse || entity is DroppedItemContainer;
            bool foreign = record == null && (entity is StorageContainer || entity is BaseCombatEntity || entity.OwnerID != 0);
            return new ConvoyCleanupNode { Entity = entity, Parent = entity.GetParentEntity(), Record = record, Id = entity.net == null ? 0 : entity.net.ID.Value,
                Token = entity.OwnerID, Prefab = entity.PrefabName, ChildCount = entity.children == null ? 0 : entity.children.Count,
                Priority = player ? 0 : body ? 1 : foreign ? 2 : -1 };
        }
        private void ResetConvoyCleanupTree(ConvoyCleanupItem item, bool external)
        {
            if (external && ++item.Restarts > 32) throw new Exception("Convoy cleanup hierarchy keeps changing");
            item.Tree.Clear(); item.Seen.Clear(); item.TreeIndex = 0;
        }
        private bool PrepareConvoyCleanupTree(ConvoyCleanup plan, ConvoyCleanupItem item, BaseEntity root)
        {
            EnsureConvoyCleanup(plan); ValidateCleanupEntity(plan, item);
            if (item.Tree == null)
            {
                if (root.children == null || root.children.Count == 0) return true;
                item.Tree = new List<ConvoyCleanupNode>(); item.Seen = new HashSet<BaseEntity>();
            }
            if (item.Tree.Count == 0) { item.Tree.Add(CaptureConvoyCleanupNode(root)); item.Seen.Add(root); return false; }
            if (item.TreeIndex < item.Tree.Count)
            {
                // Discover one immediate edge per shared slot. Never materialize an
                // unbounded native subtree before checking its size.
                var node = item.Tree[item.TreeIndex]; var parent = node.Entity;
                if (parent == null || parent.IsDestroyed || !ReferenceEquals(parent.GetParentEntity(), node.Parent) || (parent.children == null ? 0 : parent.children.Count) != node.ChildCount)
                { ResetConvoyCleanupTree(item, true); return false; }
                if (node.ChildCount > 128) throw new Exception("Convoy native child limit exceeded");
                if (node.ChildIndex == node.ChildCount) { item.TreeIndex++; return false; }
                var child = parent.children[node.ChildIndex++]; node.Children.Add(child);
                if (child == null || child.IsDestroyed || !ReferenceEquals(child.GetParentEntity(), parent)) { ResetConvoyCleanupTree(item, true); return false; }
                if (item.Tree.Count >= 128 || !item.Seen.Add(child)) throw new Exception("Convoy native subtree limit/cycle");
                var proof = CaptureConvoyCleanupNode(child);
                if (proof.Record == null && child.net != null && ledger.Entities.ContainsKey(proof.Id)) throw new Exception("Retained child network proof changed");
                if (proof.Record != null && (proof.Record.Kind != "corpse" || proof.Record.Event == null || !ledger.Entities.TryGetValue(proof.Id, out var claim) || !ReferenceEquals(claim, proof.Record)))
                    throw new Exception("Unplanned registered child retained for review");
                item.Tree.Add(proof); return false;
            }
            // The tree is now bounded to 128 objects/127 edges. Final comparison rejects
            // same-count replacement and native callbacks before parent recursion.
            foreach (var proof in item.Tree)
            {
                var child = proof.Entity;
                if (child == null || child.IsDestroyed || !ReferenceEquals(child.GetParentEntity(), proof.Parent) || (child.children == null ? 0 : child.children.Count) != proof.ChildCount)
                { ResetConvoyCleanupTree(item, true); return false; }
                if (child.OwnerID != proof.Token || child.PrefabName != proof.Prefab || (child.net == null ? 0 : child.net.ID.Value) != proof.Id || !ReferenceEquals(FindExact(child), proof.Record)) throw new Exception("Convoy subtree identity changed");
                if (proof.Record != null && (proof.Record.Id != proof.Id || proof.Record.Token != proof.Token || proof.Record.Prefab != proof.Prefab || !ledger.Entities.TryGetValue(proof.Id, out var current) || !ReferenceEquals(current, proof.Record))) throw new Exception("Convoy subtree claim changed");
                for (int i = 0; i < proof.ChildCount; i++) if (!ReferenceEquals(child.children[i], proof.Children[i])) { ResetConvoyCleanupTree(item, true); return false; }
            }
            // Real players first, then bodies, then other foreign objects, so preserving
            // an intermediate parent never conceals a rider or corpse below it.
            for (int priority = 0; priority <= 2; priority++) foreach (var proof in item.Tree)
            {
                var child = proof.Entity; if (ReferenceEquals(child, root) || proof.Priority != priority) continue;
                if (++item.RetainedDetaches > 128) throw new Exception("Convoy retained subtree keeps changing");
                if (child is BasePlayer rider && !rider.IsNpc)
                {
                    rider.GetMounted()?.DismountPlayer(rider, true); EnsureConvoyCleanup(plan); ValidateCleanupEntity(plan, item);
                    if (rider.isMounted) throw new Exception("Cleanup rider could not dismount");
                }
                child.SetParent(null, true); EnsureConvoyCleanup(plan); ValidateCleanupEntity(plan, item);
                if (child.IsDestroyed || child.GetParentEntity() != null) throw new Exception("Retained child did not detach");
                ResetConvoyCleanupTree(item, false); return false;
            }
            return true;
        }
        private void StopCleanupGuards(Run run)
        {
            foreach (ulong id in run.Npcs)
                if (Entity(id) is ScientistNPC npc && !npc.IsDestroyed && npc.Brain != null)
                {
                    var record = FindExact(npc);
                    if (record?.Kind != "npc" || record.Event != run.Id || npc.net == null || npc.net.ID.Value != id || record.Id != id || npc.OwnerID != record.Token ||
                        npc.PrefabName != record.Prefab || !ledger.Entities.TryGetValue(id, out var current) || !ReferenceEquals(record, current)) continue;
                    npc.Brain.SetEnabled(false); npc.Brain.enabled = false; npc.Brain.Navigator?.Stop();
                }
        }
        private void Finish(string reason, bool maintenance = false)
        {
            CancelConvoyDeployment();
            if (maintenance || unloading)
            {
                cleanupGeneration++; convoyCleanup = null; cleaning = false;
                if (Current != null && !CleanupWorldMatches(ledger.SaveIdentity)) { cleaning = true; PrintError("Convoy synchronous cleanup stopped: world identity changed"); return; }
                FinishImmediately(reason, maintenance); return;
            }
            if (Current == null || cleaning) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var plan = new ConvoyCleanup { Run = Current, Reason = reason, Map = ledger.SaveIdentity, Generation = ++cleanupGeneration };
            convoyCleanup = plan; cleaning = true; StopPatrolDriver();
            try
            {
                if (!CleanupWorldMatches(plan.Map)) throw new Exception("Cleanup world identity changed");
                SampleMotion(); ledger.LastEndReason = reason; ledger.LastEndTime = Now; ledger.LastEndMovement = MovementSummary();
                ClearCombatZone(); ResetBoarding(); ResetCoverRecovery();
                StopCleanupGuards(plan.Run);
                // Riders detach one subtree member per shared slot before its carrier Kill.
                // Revoke combat before yielding; the old synchronous EndEvent remains maintenance-only.
                if (!(MobileEventCombat?.Call("QueueEventCleanup", plan.Run.Id, false) is bool accepted && accepted)) throw new Exception("Combat cleanup was not accepted");
                EnsureConvoyCleanup(plan);
                SetCombatEvent(plan.Run.Id, Now);
                var records = ActiveConvoyRecords(plan.Run.Id).Take(MaximumCleanupRecords + 1).ToArray();
                if (records.Length > MaximumCleanupRecords) throw new Exception("Convoy cleanup record limit exceeded; retained for maintenance");
                var items = new List<ConvoyCleanupItem>(records.Length);
                foreach (var pair in records)
                {
                    var entity = Entity(pair.Key);
                    items.Add(new ConvoyCleanupItem { Record = pair.Value, Entity = entity, Parent = entity == null ? null : entity.GetParentEntity(), Id = pair.Key, Token = pair.Value.Token, Prefab = pair.Value.Prefab });
                }
                // Remove registered leaves before their carrier, avoiding one root Kill recursively
                // consuming the entire registered assembly. An individual native Kill remains synchronous.
                plan.Captured = items.ToArray();
                if (!Save()) throw new Exception("Cleanup start was not durable");
                cleanupStatus = "removing current event"; ScheduleConvoyCleanup(plan);
            }
            catch (Exception ex) { FailConvoyCleanup(plan, ex); }
            finally { cleanupPreparationMs = watch.Elapsed.TotalMilliseconds; }
        }
        private void ScheduleConvoyCleanup(ConvoyCleanup plan)
        {
            if (plan.Scheduled || plan.Failed || unloading || !ReferenceEquals(convoyCleanup, plan)) return;
            plan.Scheduled = true;
            timer.Once(.01f, () => { plan.Scheduled = false; ContinueConvoyCleanup(plan); });
        }
        private void EnsureConvoyCleanup(ConvoyCleanup plan)
        {
            if (unloading || plan.Generation != cleanupGeneration || !ReferenceEquals(convoyCleanup, plan) || !ReferenceEquals(Current, plan.Run) || !CleanupWorldMatches(plan.Map))
                throw new Exception("Cleanup context changed");
        }
        private BaseEntity ValidateCleanupEntity(ConvoyCleanup plan, ConvoyCleanupItem item)
        {
            EnsureConvoyCleanup(plan);
            if (!ledger.Entities.TryGetValue(item.Id, out var record) || !ReferenceEquals(record, item.Record) || record.Event != plan.Run.Id ||
                record.Id != item.Id || record.Token != item.Token || record.Prefab != item.Prefab) throw new Exception("Cleanup record replaced");
            var entity = Entity(item.Id);
            if (!ReferenceEquals(entity, item.Entity) && !(ReferenceEquals(entity, null) && !ReferenceEquals(item.Entity, null) && item.Entity.IsDestroyed))
                throw new Exception("Cleanup entity replaced");
            if (entity != null && !entity.IsDestroyed && (entity.net == null || entity.net.ID.Value != item.Id || entity.OwnerID != item.Token ||
                entity.PrefabName != item.Prefab || entity is BasePlayer real && !real.IsNpc || !ReferenceEquals(entity.GetParentEntity(), item.Parent)))
                throw new Exception("Cleanup entity identity or hierarchy changed");
            return entity;
        }
        private void FailConvoyCleanup(ConvoyCleanup plan, Exception error)
        {
            plan.Failed = true;
            if (!ReferenceEquals(convoyCleanup, plan) || plan.Generation != cleanupGeneration) return;
            cleanupStatus = error.Message;
            PrintError("Convoy cleanup paused; event and remaining ownership retained: " + error.Message);
        }
        private void ContinueConvoyCleanup(ConvoyCleanup plan)
        {
            if (unloading || plan.Failed || plan.Generation != cleanupGeneration || !ReferenceEquals(convoyCleanup, plan) || !ReferenceEquals(Current, plan.Run)) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                EnsureConvoyCleanup(plan);
                if (!healthy) throw new Exception("Cleanup storage unavailable");
                if (SaveRestore.IsSaving) { ScheduleConvoyCleanup(plan); return; }
                // Polling the other component takes no shared work slot: reserving it while waiting
                // would starve that very component's cleanup on every physics frame.
                if (plan.Prepared && plan.Items.Count == 0)
                {
                    object result = MobileEventCombat?.Call("EventCleanupStatus", plan.Run.Id);
                    if (!(result is int status) || status < 0) throw new Exception("Combat cleanup failed or unavailable");
                    if (status > 0) { cleanupStatus = "waiting for combat cleanup"; ScheduleConvoyCleanup(plan); return; }
                }
                if (!RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleConvoyCleanup(plan); return; }
                if (!plan.Prepared)
                {
                    // Admission copied only a bounded active identity set. Native hierarchy
                    // inspection is a separate shared-slot item, never a 2048-root loop.
                    if (plan.PrepareAt < plan.Captured.Length)
                    {
                        var item = plan.Captured[plan.PrepareAt++]; var entity = ValidateCleanupEntity(plan, item); int depth = 0;
                        for (var parent = entity == null ? null : entity.GetParentEntity(); parent != null; parent = parent.GetParentEntity())
                            if (++depth > 16) throw new Exception("Convoy cleanup hierarchy too deep");
                        item.Depth = depth; if (plan.Depths[depth] == null) plan.Depths[depth] = new Queue<ConvoyCleanupItem>(); plan.Depths[depth].Enqueue(item);
                    }
                    else
                    {
                        // Transfer at most one identity per slot; no full-batch sort/copy.
                        for (int depth = 16; depth >= 0; depth--) if (plan.Depths[depth]?.Count > 0) { plan.Items.Enqueue(plan.Depths[depth].Dequeue()); ScheduleConvoyCleanup(plan); return; }
                        plan.Prepared = true; plan.Captured = null;
                    }
                    ScheduleConvoyCleanup(plan); return;
                }
                if (plan.Items.Count > 0)
                {
                    var item = plan.Items.Peek(); var record = item.Record;
                    if (ledger.Entities.TryGetValue(item.Id, out var current))
                    {
                        var entity = ValidateCleanupEntity(plan, item);
                        if (entity != null && !entity.IsDestroyed)
                        {
                            if (!PrepareConvoyCleanupTree(plan, item, entity)) { ScheduleConvoyCleanup(plan); return; }
                            EnsureConvoyCleanup(plan);
                            if (entity is StorageContainer storage) storage.inventory?.Clear();
                            if (entity is ModularCar car) { car.Inventory.ModuleContainer.Clear(); car.Inventory.ChassisContainer.Clear(); }
                            if (entity is LootableCorpse corpse) corpse.blockBagDrop = true;
                            if (entity is DroppedItemContainer bag) bag.inventory?.Clear();
                            // Inventory hooks can attach a new player/body. Reconcile one retained
                            // object in a later shared slot before entering native recursive Kill.
                            if (!PrepareConvoyCleanupTree(plan, item, entity)) { ScheduleConvoyCleanup(plan); return; }
                            ValidateCleanupEntity(plan, item);
                            entity.Kill();
                            EnsureConvoyCleanup(plan);
                            if (!entity.IsDestroyed) throw new Exception("Native cleanup Kill did not complete");
                        }
                        ForgetContainers(entity); RemoveConvoyRecord(record.Id, record);
                        if (!ledger.Entities.ContainsKey(record.Id)) live.Remove(record.Id);
                    }
                    if (!Save()) throw new Exception("Cleanup removal was not durable");
                    plan.Items.Dequeue(); cleanupSteps++;
                    ScheduleConvoyCleanup(plan); return; // Exactly one registered item per shared frame slot.
                }
                if (ActiveConvoyRecords(plan.Run.Id).Any()) throw new Exception("Unplanned convoy records remain");
                RestoreOwnedContacts();
                int retired = 0; var retirementClock = System.Diagnostics.Stopwatch.StartNew();
                while (retired < 128 && combatEventDeadlines.Count > 0 && Now - combatEventDeadlines.Min.At > 86400)
                {
                    var expired = combatEventDeadlines.Min; SetCombatEvent(expired.Id, null); retired++;
                    if (retirementClock.Elapsed.TotalMilliseconds >= 1) break;
                }
                if (retired > 0) { if (!Save()) throw new Exception("Combat history retirement was not durable"); ScheduleConvoyCleanup(plan); return; }
                // Current is released only after both components have finished and the new schedule is durable.
                double previousStart = ledger.NextStart; string previousTier = ledger.NextTier; bool previousAnnounced = ledger.Announced;
                ledger.Current = null;
                Schedule();
                if (!healthy)
                { ledger.Current = plan.Run; ledger.NextStart = previousStart; ledger.NextTier = previousTier; ledger.Announced = previousAnnounced; throw new Exception("Cleanup completion was not durable"); }
                road = null; localDetour = null; npcHistory.Clear();
                var oldPushes = pushes.ToArray();
                timer.Once(2.1f, () => { foreach (var pair in oldPushes) if (pushes.TryGetValue(pair.Key, out var current) && ReferenceEquals(current, pair.Value)) pushes.Remove(pair.Key); });
                convoyCleanup = null; cleaning = false; cleanupStatus = "complete";
                Puts("Finished convoy: " + plan.Reason + "; " + ledger.LastEndMovement); PrintToChat(PlayerEndMessage(plan.Reason));
            }
            catch (Exception ex) { FailConvoyCleanup(plan, ex); }
            finally { maximumCleanupMs = Math.Max(maximumCleanupMs, watch.Elapsed.TotalMilliseconds); }
        }
        private void FinishImmediately(string reason, bool maintenance = false)
        {
            CancelConvoyDeployment();
            if (Current == null || cleaning) return;
            StopPatrolDriver();
            SampleMotion();
            ledger.LastEndReason = reason; ledger.LastEndTime = Now; ledger.LastEndMovement = MovementSummary();
            Save(); Puts("Finished convoy: " + reason + "; " + ledger.LastEndMovement);
            Run run = Current; string id = run.Id; cleaning = true;
            try
            {
                ClearCombatZone(); ResetBoarding(); ResetCoverRecovery(); StopCleanupGuards(run);
                MobileEventCombat?.Call("EndEvent", id, maintenance);
                SetCombatEvent(id, Now);
                while (combatEventDeadlines.Count > 0 && Now - combatEventDeadlines.Min.At > 86400) SetCombatEvent(combatEventDeadlines.Min.Id, null);
                // Player entities may become children while standing on moving vehicles. Never kill them with a parent.
                DetachCleanupPlayers();
                foreach (var pair in ConvoyRecords(id).Where(x => x.Value.Kind != "corpse").ToArray())
                {
                    var e = Entity(pair.Key);
                    if (e != null && !e.IsDestroyed && e.OwnerID == pair.Value.Token && e.PrefabName == pair.Value.Prefab)
                    {
                        DetachCleanupPlayers(e);
                        DetachRetainedCorpses(e);
                        if (!ReferenceEquals(Current, run) || !CleanupWorldMatches(ledger.SaveIdentity)) throw new Exception("Synchronous cleanup context changed");
                        if (e is StorageContainer storage) storage.inventory?.Clear();
                        if (e is ModularCar car) { car.Inventory.ModuleContainer.Clear(); car.Inventory.ChassisContainer.Clear(); }
                        if (e is LootableCorpse corpse) corpse.blockBagDrop = true;
                        if (e is DroppedItemContainer bag) bag.inventory?.Clear();
                        DetachCleanupPlayers(e);
                        if (!ReferenceEquals(Current, run) || !CleanupWorldMatches(ledger.SaveIdentity)) throw new Exception("Synchronous cleanup context changed");
                        e.Kill();
                    }
                    ForgetContainers(e); RemoveConvoyRecord(pair.Key, pair.Value); if (!ledger.Entities.ContainsKey(pair.Key)) live.Remove(pair.Key);
                }
                RestoreOwnedContacts();
                ledger.Current = null; road = null; localDetour=null; npcHistory.Clear();
                var oldPushes = pushes.ToArray();
                timer.Once(2.1f, () => { foreach (var pair in oldPushes) if (pushes.TryGetValue(pair.Key, out var current) && ReferenceEquals(current, pair.Value)) pushes.Remove(pair.Key); });
                Schedule(); PrintToChat(PlayerEndMessage(reason));
            }
            finally { cleaning = ReferenceEquals(Current, run); Save(); }
        }
        private void OnServerSave() { if (Save()) CheckpointConvoy(); }
        private void OnPluginUnloaded(Plugin p) { if (p == lootComponent) { lootComponent = null; lootInitializedField = null; } if (p == PreventLooting || p == TruePVE || p == BetterLoot || p == MobileEventCombat) { patched = false; Finish("依赖卸载"); } }
        // Read-only native scene validation. Explicit dimensions must match the intended whole-formation hull.
        [ConsoleCommand("convoyevent.plantransit")]
        private void PlanTransitCommand(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null && !arg.IsAdmin)return;
            arg.ReplyWith("Retired: convoy follows the native road with owned contact isolation; no obstacle/detour scanning is performed.");
        }
        [ConsoleCommand("convoyevent.start")]
        private void StartCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (!Ready() || Current != null) { arg.ReplyWith("Protection/reward dependencies unavailable or event already active."); return; }
            string key = arg.GetString(0, ledger.NextTier);
            if (!Tiers.Any(t => t.Key == key)) { arg.ReplyWith("Tier must be normal/elite/heavy/hell."); return; }
            string mode=arg.GetString(1,"");
            if(mode!="" && mode!="seam"){arg.ReplyWith("Optional mode is seam: admin Circular road seam validation with normal real event rewards.");return;}
            StartRun(key,mode=="seam"); arg.ReplyWith(Current == null ? "Convoy not started: no valid unoccupied road spawn or initialization failed; lastBlock=" + (ledger.LastBlockReason ?? "none") + "; lastEnd=" + (ledger.LastEndReason ?? "none") : "Convoy deploying in bounded steps, then initializing navigators (up to 30 seconds); real normal rewards; inspect status before acceptance.");
        }
        [ConsoleCommand("convoyevent.stop")]
        private void StopCommand(ConsoleSystem.Arg arg)
        { if (arg.Connection != null && !arg.IsAdmin) return; Finish("管理员停止"); arg.ReplyWith("Cleanup requested; inspect convoyevent.status."); }
        private void SampleMotion()
        {
            if (Current == null) return;
            foreach (var id in Current.Cars)
            {
                var car = Entity(id); if (car == null || car.IsDestroyed) continue;
                Vector3 pos = car.transform.position;
                if (carObservedPositions.TryGetValue(id, out var previous))
                    carTravelled[id] = (carTravelled.TryGetValue(id, out var travelled) ? travelled : 0) + Vector3.Distance(previous, pos);
                carObservedPositions[id] = pos;
            }
        }
        private string MovementSummary()
        {
            if (Current == null) return "No active movement";
            string summary = Current.Tier + " " + Current.Phase + " mainCrates=" + Current.Boxes.Count + " militaryCrates=" + Current.MilitaryBoxes.Count + " guards=" + (Current.ExpectedNpcs - Current.Defeated.Count) +
                " direction=" + travelDirection + " routeStart=" + startDistance.ToString("F1") + " remainingRoad=" + (road == null ? "unavailable" : IsLoopRoad(road) ? "loop" : Math.Max(0, travelDirection > 0 ? road.Length - 10 - distance : distance - 10).ToString("F1")+"m") + " roadCircular="+IsLoopRoad(road)+" distance=" + distance.ToString("F1") + "/" + (road == null ? "unavailable" : road.Length.ToString("F1")) +
                "m blockedSeconds=" + (blockedSince <= 0 ? "0" : Math.Max(0, Now - blockedSince).ToString("F1")) +
                " coverRecoveries=" + coverRecoveryCount + " coverRecovery=" + (coverRecoveryStatus ?? "none") + " aiZoneMoves=" + (combatZone?.movePoints.Count ?? 0) + " aiZoneCover=" + (combatZone?.coverPoints.Count ?? 0) + " boardingRecovery=" + boardingRecovery + " boardingStatus=" + (boardingStatus ?? "none") + " patrolSeconds=" + Current.PatrolSeconds.ToString("F1") + " lastBlock=" + (ledger.LastBlockReason ?? "none") + " drive="+(driveArmed?"fixed-step":"parked")+" ownedContacts="+ownedContacts.Count+" contactAudits="+contactRefreshes+" planBuilds="+motionPlanBuilds+" settlement=" + (settlementStatus ?? "none") + " cleanupRemaining=" + (convoyCleanup?.Items.Count ?? 0) + " cleanupSteps=" + cleanupSteps + " cleanupState=" + (cleanupStatus ?? "none") + " cleanupPrepareMs=" + cleanupPreparationMs.ToString("F2") + " cleanupMaxMs=" + maximumCleanupMs.ToString("F2") + " deploymentRemaining=" + (convoyDeployment?.Remaining ?? 0) + " deploymentPrepareMs=" + deploymentPreparationMilliseconds.ToString("F2") + " deploymentMaxMs=" + maxDeploymentMilliseconds.ToString("F2") + " bossesAlive=" + (Current.Bosses.Count - Current.DefeatedBosses.Count) + " turretRepairs=" + turretCandidateRepairs + " turretRevocations=" + turretCandidateRemovals;
            for (int i = 0; i < Current.Cars.Count; i++)
            {
                ulong id = Current.Cars[i]; var car = Entity(id);
                if (car == null || car.IsDestroyed) { summary += " | car[" + i + "]=missing"; continue; }
                Vector3 p = car.transform.position;
                float displacement = carOrigins.TryGetValue(id, out var origin) ? Vector3.Distance(origin, p) : 0;
                float travel = carTravelled.TryGetValue(id, out var total) ? total : 0;
                summary += " | car[" + i + "] pos=(" + p.x.ToString("F1") + "," + p.y.ToString("F1") + "," + p.z.ToString("F1") +
                    ") displacement=" + displacement.ToString("F1") + "m observedTravel=" + travel.ToString("F1") + "m";
            }
            return summary;
        }
        private string DiagnosticStatus()
        {
            if (Current != null) return MovementSummary();
            string last = ledger == null || ledger.LastEndTime <= 0 ? "none" :
                DateTimeOffset.FromUnixTimeSeconds((long)ledger.LastEndTime).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ") + " " + ledger.LastEndReason;
            return "No active convoy; enabled=" + settings.AutomaticScheduling + "; lastEnd=" + last + "; lastBlock=" + (ledger?.LastBlockReason ?? "none") +
                (string.IsNullOrEmpty(ledger?.LastEndMovement) ? "" : "; " + ledger.LastEndMovement);
        }
        [ConsoleCommand("convoyevent.status")]
        private void Status(ConsoleSystem.Arg arg)
        { if (arg.Connection != null && !arg.IsAdmin) return; arg.ReplyWith("NextTier="+ledger?.NextTier+"; "+DiagnosticStatus()); }
        [ConsoleCommand("convoyevent.inspect")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            bool ready = !cleaning && Current?.Phase == Phase.Patrol && !boardingRecovery && PlanDeployment(out _);
            arg.ReplyWith(DiagnosticStatus() + "; boardingRecovery=" + boardingRecovery + "; DismountReady=" + ready + "; " + dismountStatus);
        }
        private void OnPluginLoaded(Plugin p)
        {
            if (p?.Name != "PreventLooting" && p?.Name != "TruePVE" && p?.Name != "BetterLoot" && p?.Name != "MobileEventCombat") return;
            if (p.Name == "BetterLoot") { lootComponent = null; lootInitializedField = null; }
            NextTick(() => { patched = InstallPatches(); });
        }
        private void Unload()
        {
            unloading = true; CancelConvoyDeployment();
            try
            {
                StopPatrolDriver();
                if(driveObject!=null)UnityEngine.Object.Destroy(driveObject);
                ClearCombatZone();
                if (ledger != null && mapBound && CleanupWorldMatches(ledger.SaveIdentity))
                {
                    Finish("插件卸载", true);
                    foreach (var eventId in ConvoyMaintenanceEvents()) MobileEventCombat.Call("EndEvent", eventId, true);
                    foreach (string id in ledger.CombatEvents.Keys.ToArray()) SetCombatEvent(id, null);
                    // Confirmed maintenance rule: clear registered NPC corpses and derived bags before their protection disappears.
                    cleaning = true;
                    foreach (var pair in ConvoyBodyRecords().ToArray())
                    {
                        var e = Entity(pair.Key);
                        if (e != null && !e.IsDestroyed && e.OwnerID == pair.Value.Token && e.PrefabName == pair.Value.Prefab)
                        {
                            DetachCleanupPlayers(e);
                            DetachRetainedCorpses(e);
                            if (!CleanupWorldMatches(ledger.SaveIdentity)) throw new Exception("Maintenance cleanup world changed");
                            if (e is StorageContainer storage) storage.inventory?.Clear();
                            if (e is ModularCar car) { car.Inventory.ModuleContainer.Clear(); car.Inventory.ChassisContainer.Clear(); }
                            if (e is LootableCorpse corpse) corpse.blockBagDrop = true;
                            if (e is DroppedItemContainer bag) bag.inventory?.Clear();
                            DetachCleanupPlayers(e);
                            if (!CleanupWorldMatches(ledger.SaveIdentity)) throw new Exception("Maintenance cleanup world changed");
                            e.Kill();
                        }
                        RemoveConvoyRecord(pair.Key, pair.Value);
                    }
                    cleaning = false; CheckpointConvoy(true);
                }
            }
            finally
            {
                StopPatrolDriver();
                try { RestoreOwnedContacts(); }
                finally { pushes.Clear(); try { harmony?.UnpatchAll(PatchId); } finally { convoyEventRecords.Clear(); convoyActiveRecords.Clear(); convoyBodies.Clear(); pendingMarkerUpdates.Clear(); instance=null; } }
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
