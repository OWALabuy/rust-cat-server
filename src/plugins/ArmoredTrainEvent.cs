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
    [Info("ArmoredTrainEvent", "Rust PVE", "0.3.5")]
    [Description("Independent surface railway encounter with fixed-team ownership and retained combat progress.")]
    public class ArmoredTrainEvent : RustPlugin
    {
        [PluginReference] private Plugin TruePVE, PreventLooting, BetterLoot, MobileEventCombat, MobileEventRewards;
        private const string PatchId = "rustpve.armoredtrain";
        private const string DataFile = "ArmoredTrainEvent/state";
        private static ArmoredTrainEvent instance;
        private Harmony harmony;
        private Settings settings;
        private Ledger ledger;
        private RecordJournal trainJournal;
        private bool trainStorageFailed;
        private readonly Dictionary<ulong, Claim> dirtyClaims = new Dictionary<ulong, Claim>();
        private readonly HashSet<string> dirtyEvents = new HashSet<string>();
        private string TrainPath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, DataFile + ".json");
        private bool healthy, patched, cleaning, spawning;
        private Plugin maintenanceComponent, lootComponent;
        private bool maintenanceSupported;
        private FieldInfo lootInitializedField;
        private double lastTick, lastMarker, lastSnapshot, nextMarkerWarning;
        private MapMarkerGenericRadius radiusMarker;
        private VendingMachineMapMarker nameMarker;
        // Local reuse of ConvoyEvent's exact container-owner index; no global movement scans.
        private readonly Dictionary<ItemContainer, BaseEntity> containerOwners = new Dictionary<ItemContainer, BaseEntity>();
        private readonly Dictionary<BaseEntity, HashSet<ItemContainer>> entityContainers = new Dictionary<BaseEntity, HashSet<ItemContainer>>();
        private readonly Dictionary<ulong, BaseEntity> live = new Dictionary<ulong, BaseEntity>();
        private readonly Dictionary<BaseEntity, Claim> pending = new Dictionary<BaseEntity, Claim>();
        private static Claim corpseScope, npcDeathScope;
        private sealed class NpcCorpseContext
        {
            public Claim Record;
            public NPCPlayer Npc;
            public ItemContainer Main,Wear,Belt;
            public NPCPlayerCorpse Corpse;
        }
        private static NpcCorpseContext npcCorpseContext;
        private static NPCPlayerCorpse npcTransferCorpse;

        private BaseEntity spawningEntity;
        private TrainCar spawnCouplingPartner;
        private static readonly FieldInfo SenseListenRange = AccessTools.Field(typeof(AIBrainSenses), "listenRange");
        private readonly Dictionary<ulong, double> nextDeckCombatState = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, BasePlayer> deckCombatTargets = new Dictionary<ulong, BasePlayer>();
        private readonly Dictionary<ulong, Vector3> deckTargets = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, double> deckNextMove = new Dictionary<ulong, double>();
        private readonly HashSet<ItemContainer> supplyContainers = new HashSet<ItemContainer>();
        private Session Current => ledger?.Current;
        private static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
        private enum Kind { Engine, Wagon, Npc, Turret, Crate, Corpse, Bag }
        private sealed class Settings
        {
            public bool AutomaticScheduling = false;
            [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
            public Dictionary<string,int> AutomaticTierWeights = Rules.DefaultTierWeights();
            public bool DeckLayoutValidated = false;
            public float SpeedMetresPerSecond = 6;
            public string EnginePrefab = "assets/content/vehicles/trains/locomotive/locomotive.entity.prefab";
            public string WagonPrefab = "assets/content/vehicles/trains/wagons/trainwagona.entity.prefab";
            public string ScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
            public string TurretPrefab = "assets/prefabs/npc/autoturret/autoturret_deployed.prefab";
            public string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
            public List<string> ValidatedTiers = new List<string>();
            public string HeavyScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
            public string TankWagonPrefab = "assets/content/vehicles/trains/wagons/trainwagona.entity.prefab";
            public Vector3 TankLocalPosition = new Vector3(0,1.8f,0);
            public float DeckMovementSpeed = .8f;
            public float DeckHalfWidth = 1.9f;
            public float DeckHalfLength = 6;
            // Candidate layouts. Each role remains gated until boarding, floor and fire arcs are checked in game.
            public Vector3[] GuardNpcPositions = {
                new Vector3(-1.45f,1.8f,-4),new Vector3(1.45f,1.8f,-4),
                new Vector3(-1.45f,1.8f,-1),new Vector3(1.45f,1.8f,-1),
                new Vector3(-1.45f,1.8f,2),new Vector3(1.45f,1.8f,2) };
            public Vector3[] CargoNpcPositions = {
                new Vector3(-1.55f,1.8f,-4),new Vector3(1.55f,1.8f,-4),
                new Vector3(-1.55f,1.8f,-1),new Vector3(1.55f,1.8f,-1),
                new Vector3(-1.55f,1.8f,2),new Vector3(1.55f,1.8f,2) };
            public Vector3 TurretLocalPosition = new Vector3(0,1.8f,5.2f);
            public Vector3[] CargoCratePositions = { new Vector3(0,1.8f,-3),new Vector3(0,1.8f,0),new Vector3(0,1.8f,3) };
        }
        // BEGIN TRAIN PURE RULES
        private enum Phase { Forming, Patrol, Combat, Looting, Closed, Settling }
        private sealed class Session
        {
            public string Id = Guid.NewGuid().ToString("N");
            public string Tier = "normal";
            public bool RewardGranted, BossLootExtended, CleanupPending;
            public List<ulong> Bosses = new List<ulong>();
            public HashSet<ulong> DefeatedBosses = new HashSet<ulong>();
            public Phase Phase = Phase.Forming;
            public List<ulong> Members = new List<ulong>();
            public List<ulong> Cars = new List<ulong>();
            public List<ulong> Enemies = new List<ulong>();
            public HashSet<ulong> Defeated = new HashSet<ulong>();
            public List<ulong> Crates = new List<ulong>();
            public HashSet<ulong> EmptyCrates = new HashSet<ulong>();
            public double PatrolSeconds, AbsentSince, LootUntil, BlockedSince;
            public float X, Y, Z;
        }
        private sealed class TierSpec
        {
            public string Key, Name;
            public string[] Roles;
            public int[] Normal, Heavy, Turrets, Crates;
            public int Tanks, Helis;
            public int NpcCount => Normal.Sum()+Heavy.Sum();
            public int EnemyCount => NpcCount+Turrets.Sum();
            public int BossCount => Tanks+Helis;
            public int BoxCount => Crates.Sum();
        }
        private static class Rules
        {
            public static TierSpec Spec(string key)
            {
                switch (key)
                {
                    case "normal": return new TierSpec { Key=key,Name="普通",Roles=new[]{"guard","cargo"},Normal=new[]{4,2},Heavy=new[]{0,0},Turrets=new[]{1,1},Crates=new[]{0,2} };
                    case "elite": return new TierSpec { Key=key,Name="精英",Roles=new[]{"guard","cargo","cargo"},Normal=new[]{2,3,3},Heavy=new[]{4,0,0},Turrets=new[]{1,0,1},Crates=new[]{0,2,1} };
                    case "heavy": return new TierSpec { Key=key,Name="重装",Roles=new[]{"tank","guard","cargo","cargo"},Normal=new[]{0,2,4,4},Heavy=new[]{0,4,2,2},Turrets=new[]{0,1,0,1},Crates=new[]{0,0,2,2},Tanks=1,Helis=1 };
                    case "hell": return new TierSpec { Key=key,Name="地狱",Roles=new[]{"tank","guard","cargo","tank","guard","cargo"},Normal=new[]{0,2,4,0,2,4},Heavy=new[]{0,4,2,0,4,2},Turrets=new[]{0,1,1,0,1,1},Crates=new[]{0,0,3,0,0,3},Tanks=2,Helis=2 };
                    default: return null;
                }
            }
            public static bool Dependencies(bool core, bool rewards, bool opening) => core && (!opening || rewards);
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
            public static string SelectTier(float roll) => roll < 50 ? "normal" : roll < 80 ? "elite" : roll < 95 ? "heavy" : "hell";
            public static float DeckCoordinate(float desired,float anchor,float roam,float limit) => Math.Max(-limit,Math.Min(limit,Math.Max(anchor-roam,Math.Min(anchor+roam,desired))));
            public static string HeavyWeapon(int index) => index%4 < 2 ? "lmg.m249" : index%4 == 2 ? "flamethrower" : "shotgun.spas12";
            public static bool CombatRoster(Session s)
            {
                var t=Spec(s?.Tier); return t!=null && s.Enemies.Count==t.EnemyCount && s.Enemies.Distinct().Count()==t.EnemyCount &&
                    s.Bosses.Count==t.BossCount && s.Bosses.Distinct().Count()==t.BossCount;
            }
            public static bool AllDefeated(Session s) => CombatRoster(s) && s.Enemies.All(s.Defeated.Contains) && s.Bosses.All(s.DefeatedBosses.Contains);
            public static bool Claim(Session s, IEnumerable<ulong> members)
            {
                if (s == null || s.Phase != Phase.Patrol || s.PatrolSeconds >= 3600 || !CombatRoster(s) || AllDefeated(s)) return false;
                var copy = members.Where(x => x != 0).Distinct().ToList();
                if (copy.Count == 0) return false;
                s.Members = copy; s.Phase = Phase.Combat; s.AbsentSince = 0; return true;
            }
            public static bool ReturnToPatrol(Session s, double now, bool present, bool pendingBossDeath = false)
            {
                if (s == null || s.Phase != Phase.Combat || AllDefeated(s) || pendingBossDeath) return false;
                if (present) { s.AbsentSince = 0; return false; }
                if (s.AbsentSince == 0) { s.AbsentSince = now; return false; }
                if (now - s.AbsentSince < 300) return false;
                s.Members.Clear(); s.AbsentSince = 0; s.Phase = Phase.Patrol; return true;
            }
            public static bool BeginSettlement(Session s, bool bossesComplete)
            {
                var t=Spec(s?.Tier);
                if (s==null || s.Phase!=Phase.Combat || !bossesComplete || !AllDefeated(s) ||
                    s.Crates.Count!=t.BoxCount || s.Crates.Distinct().Count()!=t.BoxCount) return false;
                s.Phase=Phase.Settling; return true;
            }
            public static bool Win(Session s, double now)
            {
                if (s==null || s.Phase!=Phase.Settling || !s.RewardGranted || !s.BossLootExtended) return false;
                s.Phase=Phase.Looting; s.LootUntil=now+1200; return true;
            }
            public static bool Transfer(bool sourceEvent, bool destinationEvent, bool same, bool corpseTransfer, bool serverCreation, bool authorizedPlayerDestination)
            {
                if (same || corpseTransfer) return true;
                if (destinationEvent) return !sourceEvent && serverCreation;
                return !sourceEvent || authorizedPlayerDestination;
            }
            // CompleteTrain's internal speed is inverted for a car whose coupling order is backwards.
            public static float CinematicTarget(float forwardSpeed, bool engineCoupledBackwards)
                => engineCoupledBackwards ? -Math.Abs(forwardSpeed) : Math.Abs(forwardSpeed);
            public static bool ExpectedCouplingOverlap(Phase phase, bool spawnScope, string eventId, string partnerEventId,
                ulong expectedPrevious, ulong actualPrevious, bool blockersOnlyPartner, float gap, float angle, bool playerNearby)
                => phase == Phase.Forming && spawnScope && !string.IsNullOrEmpty(eventId) && eventId == partnerEventId &&
                    expectedPrevious != 0 && expectedPrevious == actualPrevious && blockersOnlyPartner && gap <= 1.5f && angle <= 10 && !playerNearby;
            public static bool FormationCorridor(float length, float rearClearance)
                => length >= rearClearance + 40;
            public static bool PlayerBlocksFormation(float x, float y, float z, float ex, float ey, float ez)
                => Math.Abs(x) <= ex + .6f && Math.Abs(y) <= ey + 1.8f && Math.Abs(z) <= ez + .6f;
            public static bool SurfacePath(bool knownPathName, bool identityTransform, int vertexCount, bool allVerticesMatch)
                => knownPathName && identityTransform && vertexCount >= 2 && allVerticesMatch;
            public static double Announce(double now, double planned) => Math.Max(planned, now + 300);
            public static bool Identity(string save, string currentSave, string prefab, string actualPrefab, ulong token, ulong actualToken)
                => save == currentSave && token != 0 && token == actualToken && prefab == actualPrefab;
            public static bool Fighter(bool member, bool online, bool alive, bool sleeping, float distance)
                => member && online && alive && !sleeping && distance <= 150;
        }
        // END TRAIN PURE RULES
        private sealed class Claim
        {
            public ulong Id, Token;
            public string EventId, Prefab;
            public Kind Kind;
            public List<ulong> Members = new List<ulong>();
            public bool Dead, Filled, LootAttempted;
            public ulong Parent;
            [JsonConverter(typeof(TrainLocalJson))] public Vector3 Local;
        }
        private sealed class Ledger
        {
            public int Version = 1;
            public string Epoch;
            public long Sequence;
            public string Save;
            public string LastEndReason;
            public string NextTier;
            public HashSet<string> EventIds = new HashSet<string>();
            public Session Current;
            public double NextSpawn;
            public bool Announced;
            public Dictionary<ulong, Claim> Entities = new Dictionary<ulong, Claim>();
        }
        private sealed class TrainState
        {
            [JsonProperty(Required = Required.Always)] public string Save;
            [JsonProperty(Required = Required.AllowNull)] public string LastEndReason, NextTier;
            [JsonProperty(Required = Required.AllowNull)] public Session Current;
            [JsonProperty(Required = Required.Always)] public double NextSpawn;
            [JsonProperty(Required = Required.Always)] public bool Announced;
        }
        // Local reuse of MeteorShower's finite xyz persistence, matching installed Carbon's vector format.
        private sealed class TrainLocalJson : JsonConverter
        {
            public override bool CanConvert(Type type) => type == typeof(Vector3);
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                var v = (Vector3)value; writer.WriteStartObject();
                writer.WritePropertyName("x"); writer.WriteValue(v.x); writer.WritePropertyName("y"); writer.WriteValue(v.y);
                writer.WritePropertyName("z"); writer.WriteValue(v.z); writer.WriteEndObject();
            }
            public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer)
            {
                var obj = Newtonsoft.Json.Linq.JObject.Load(reader);
                var v = new Vector3((float)obj["x"], (float)obj["y"], (float)obj["z"]);
                if (!FiniteTrain(v.x) || !FiniteTrain(v.y) || !FiniteTrain(v.z)) throw new JsonSerializationException("Invalid train local coordinate");
                return v;
            }
        }
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig(); settings = Config.ReadObject<Settings>() ?? new Settings();
            Rules.ValidateTierWeights(settings.AutomaticTierWeights);
            if (settings.SpeedMetresPerSecond <= 0 || settings.SpeedMetresPerSecond > 8 || (settings.GuardNpcPositions?.Length ?? 0) < 6 || (settings.CargoNpcPositions?.Length ?? 0) < 6 || (settings.CargoCratePositions?.Length ?? 0) < 3 || settings.ValidatedTiers==null || settings.DeckMovementSpeed <= 0 || settings.DeckMovementSpeed > 2 || settings.DeckHalfWidth <= 0 || settings.DeckHalfLength <= 0)
                throw new Exception("Invalid train configuration");
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private void Init() { instance = this; }
        private string SaveIdentity() => SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + ":" + World.Seed + ":" + World.Size;
        private void OnServerInitialized()
        {
            bool ownershipValidated = false;
            try
            {
                ledger = System.IO.File.Exists(TrainPath) ? JsonConvert.DeserializeObject<Ledger>(System.IO.File.ReadAllText(TrainPath)) : new Ledger();
                OpenTrainJournal(); RebuildTrainViews(); ownershipValidated = true;
                if (SaveRestore.SaveCreatedTime == default(DateTime)) throw new Exception("World identity unavailable");
                healthy = true;
                if (ledger.Save != SaveIdentity())
                {
                    ledger = new Ledger { Save = SaveIdentity(), Epoch = ledger.Epoch, Sequence = trainJournal.Sequence };
                    dirtyClaims.Clear(); dirtyEvents.Clear(); RebuildTrainViews(); if (!CheckpointTrain(true)) return;
                }
                foreach (var c in ledger.Entities.Values)
                {
                    var e = BaseNetworkable.serverEntities.Find(new NetworkableId(c.Id)) as BaseEntity;
                    if (e != null && Rules.Identity(ledger.Save, SaveIdentity(), c.Prefab, e.PrefabName, c.Token, e.OwnerID)) { live[c.Id] = e; IndexContainers(e); }
                }
                patched = InstallPatches();
                if(Current!=null) RememberTrainEvent(Current.Id);
                if (Current != null && Current.Phase != Phase.Closed)
                {
                    // Combat companion deliberately does not resurrect old Bosses. Never recreate a partial four-tier run.
                    Finish("插件启动发现中断场次，安全撤离；不补敌人与奖励");
                }
                if (Current?.Phase == Phase.Closed) CleanupOwned(Current.Id);
                if (ledger.NextSpawn == 0 && Current?.CleanupPending != true) Schedule();
                RefreshScheduledTier();
                if (!Save()) return; lastTick = Now; timer.Every(1, Tick); timer.Every(.2f, DeckTick);
            }
            catch (Exception ex) { healthy = false; trainStorageFailed = true; if (!ownershipValidated) ledger = null; PrintError("Fail closed: " + ex); }
        }
        private bool Ready() => Rules.Dependencies(CoreReady(), MobileEventRewards != null && MobileEventRewards.Call("IsReady") is bool rewardsReady && rewardsReady, true);
        private bool CoreReady() => healthy && patched && MobileEventCombat != null && MobileEventCombat.Call("IsReady") is bool combatReady && combatReady &&
            MaintenanceReady() && TruePVE != null && PreventLooting != null && LootReady();
        private bool MaintenanceReady()
        {
            if (!ReferenceEquals(maintenanceComponent, MobileEventCombat))
            {
                maintenanceComponent = MobileEventCombat;
                maintenanceSupported = MobileEventCombat?.Call("MaintenanceIndexVersion") is int version && version >= 1;
            }
            return maintenanceSupported;
        }
        private bool LootReady()
        {
            if (BetterLoot == null || !BetterLoot.IsLoaded) return false;
            if (!ReferenceEquals(lootComponent, BetterLoot))
            { lootComponent = BetterLoot; lootInitializedField = AccessTools.Field(BetterLoot.GetType(), "Initialized"); }
            return lootInitializedField != null && lootInitializedField.IsStatic && lootInitializedField.GetValue(null) is bool initialized && initialized;
        }
        private bool Save()
        {
            if (!healthy || trainStorageFailed || trainJournal == null) return false;
            try
            {
                var state = TrainMetadata(); ValidateTrainState(state);
                string stateJson = JsonConvert.SerializeObject(state);
                if (dirtyClaims.Count == 0 && dirtyEvents.Count == 0 && committedTrainState == stateJson) return true;
                var values = new Dictionary<string, object> { ["state"] = state };
                foreach (var pair in dirtyClaims)
                {
                    if (pair.Value != null)
                    {
                        ValidateTrainClaim(pair.Key, pair.Value);
                        if (!ledger.Entities.TryGetValue(pair.Key, out var current) || !ReferenceEquals(current, pair.Value)) throw new Exception("Replaced train claim");
                    }
                    else if (ledger.Entities.ContainsKey(pair.Key)) throw new Exception("Train tombstone still has current claim");
                    values.Add(pair.Key.ToString(CultureInfo.InvariantCulture), pair.Value);
                }
                foreach (string id in dirtyEvents) values.Add("e:" + id, true);
                trainJournal.Append(values); committedTrainState = stateJson; dirtyClaims.Clear(); dirtyEvents.Clear(); return true;
            }
            catch (Exception ex) { FailTrainStorage(ex); return false; }
        }
        private void FailTrainStorage(Exception ex)
        {
            trainStorageFailed = true; healthy = false; PrintError("Train state locked: " + ex.Message);
            try { StopTrain(); } catch (Exception stop) { PrintError("Train stop also failed: " + stop.Message); }
        }
        private void MarkTrainClaim(Claim claim)
        { if (claim != null && claim.Id != 0 && ledger.Entities.TryGetValue(claim.Id, out var current) && ReferenceEquals(current, claim)) dirtyClaims[claim.Id] = claim; }
        private void RemoveTrainClaim(ulong id, Claim expected)
        { if (ledger.Entities.TryGetValue(id, out var current) && ReferenceEquals(current, expected)) { UnindexTrainClaim(current); ledger.Entities.Remove(id); dirtyClaims[id] = null; } }
        // BEGIN TRAIN EVENT VIEWS -- local reuse of DomeEvent/MobileEventCombat's exact event view.
        private string committedTrainState;
        private readonly Dictionary<string, HashSet<ulong>> trainEventClaims = new Dictionary<string, HashSet<ulong>>();
        private readonly HashSet<ulong> trainBodies = new HashSet<ulong>();
        private readonly Dictionary<string, LinkedList<Claim>> trainCleanupClaims = new Dictionary<string, LinkedList<Claim>>();
        private readonly Dictionary<ulong, LinkedListNode<Claim>> trainCleanupNodes = new Dictionary<ulong, LinkedListNode<Claim>>();
        private void UnindexTrainClaim(Claim claim)
        {
            if (trainEventClaims.TryGetValue(claim.EventId, out var ids)) { ids.Remove(claim.Id); if (ids.Count == 0) trainEventClaims.Remove(claim.EventId); }
            trainBodies.Remove(claim.Id);
            if (trainCleanupNodes.TryGetValue(claim.Id, out var node) && ReferenceEquals(node.Value, claim))
            { var list = node.List; list.Remove(node); trainCleanupNodes.Remove(claim.Id); if (list.Count == 0) trainCleanupClaims.Remove(claim.EventId); }
        }
        private void IndexTrainClaim(Claim claim)
        {
            if (!trainEventClaims.TryGetValue(claim.EventId, out var ids)) trainEventClaims[claim.EventId] = ids = new HashSet<ulong>(); ids.Add(claim.Id);
            if (claim.Kind == Kind.Corpse || claim.Kind == Kind.Bag) trainBodies.Add(claim.Id);
            else
            {
                if (!trainCleanupClaims.TryGetValue(claim.EventId, out var claims)) trainCleanupClaims.Add(claim.EventId, claims = new LinkedList<Claim>());
                trainCleanupNodes[claim.Id] = claims.AddLast(claim);
            }
        }
        private void TrackTrainClaim(Claim claim)
        {
            if (ledger.Entities.TryGetValue(claim.Id, out var previous)) UnindexTrainClaim(previous);
            ledger.Entities[claim.Id] = claim; IndexTrainClaim(claim); MarkTrainClaim(claim);
        }
        private void RebuildTrainViews()
        { trainEventClaims.Clear(); trainBodies.Clear(); trainCleanupClaims.Clear(); trainCleanupNodes.Clear(); foreach (var claim in ledger.Entities.Values) IndexTrainClaim(claim); }
        private IEnumerable<Claim> TrainClaims(string eventId)
        {
            if (eventId == null || !trainEventClaims.TryGetValue(eventId, out var ids)) yield break;
            foreach (ulong id in ids) if (ledger.Entities.TryGetValue(id, out var claim) && claim.EventId == eventId) yield return claim;
        }
        private string[] TrainMaintenanceEvents()
        {
            if (MobileEventCombat == null || !MobileEventCombat.IsLoaded) return new string[0];
            var ownedIds = MobileEventCombat?.Call("GetOwnedEventIds") as string[];
            if (ownedIds != null) return ownedIds.Where(id => id != null && (ledger.EventIds.Contains(id) || trainEventClaims.ContainsKey(id) || Current?.Id == id)).Distinct().ToArray();
            // Compatibility for an older component during upgrade: preserve its original maintenance scope.
            return ledger.EventIds.Concat(trainEventClaims.Keys).Distinct().ToArray();
        }
        // END TRAIN EVENT VIEWS
        private void RememberTrainEvent(string id)
        { if (string.IsNullOrEmpty(id)) throw new Exception("Missing train event identity"); if (ledger.EventIds.Add(id)) dirtyEvents.Add(id); }
        private TrainState TrainMetadata()
        {
            return new TrainState { Save = ledger.Save, LastEndReason = ledger.LastEndReason, NextTier = ledger.NextTier,
                Current = Current, NextSpawn = ledger.NextSpawn, Announced = ledger.Announced };
        }
        private static bool FiniteTrain(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static void ValidateTrainState(TrainState state)
        {
            if (state == null || !FiniteTrain(state.NextSpawn) || state.NextSpawn < 0 || state.NextTier != null && Rules.Spec(state.NextTier) == null) throw new Exception("Invalid train schedule");
            var s = state.Current;
            if (s != null && (string.IsNullOrEmpty(s.Id) || Rules.Spec(s.Tier) == null || !Enum.IsDefined(typeof(Phase), s.Phase) || s.Bosses == null || s.DefeatedBosses == null ||
                s.Members == null || s.Cars == null || s.Enemies == null || s.Defeated == null || s.Crates == null || s.EmptyCrates == null ||
                !FiniteTrain(s.PatrolSeconds) || !FiniteTrain(s.AbsentSince) || !FiniteTrain(s.LootUntil) || !FiniteTrain(s.BlockedSince) ||
                !FiniteTrain(s.X) || !FiniteTrain(s.Y) || !FiniteTrain(s.Z))) throw new Exception("Invalid train session");
        }
        private static void ValidateTrainClaim(ulong id, Claim claim)
        {
            if (id == 0 || claim == null || claim.Id != id || claim.Token == 0 || string.IsNullOrEmpty(claim.EventId) || string.IsNullOrEmpty(claim.Prefab) ||
                claim.Members == null || !Enum.IsDefined(typeof(Kind), claim.Kind) || !FiniteTrain(claim.Local.x) || !FiniteTrain(claim.Local.y) || !FiniteTrain(claim.Local.z)) throw new Exception("Invalid train claim");
        }
        private void ValidateTrainLedger()
        {
            if (ledger == null || ledger.Version != 1 || ledger.Sequence < 0 || ledger.Entities == null || ledger.EventIds == null || ledger.EventIds.Any(string.IsNullOrEmpty)) throw new Exception("Invalid train ledger");
            ValidateTrainState(TrainMetadata()); foreach (var pair in ledger.Entities) ValidateTrainClaim(pair.Key, pair.Value);
        }
        private void OpenTrainJournal()
        {
            ValidateTrainLedger(); string path = System.IO.Path.ChangeExtension(TrainPath, ".journal");
            if (string.IsNullOrEmpty(ledger.Epoch))
            {
                if (ledger.Sequence != 0 || System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 0) throw new Exception("Train journal identity snapshot missing");
                ledger.Epoch = Guid.NewGuid().ToString("N"); WriteTrainSnapshot(0);
            }
            if (!Guid.TryParseExact(ledger.Epoch, "N", out _)) throw new Exception("Invalid train journal identity");
            trainJournal = new RecordJournal(path, ledger.Epoch, ledger.Sequence, (key, value) =>
            {
                if (key == "state")
                {
                    var state = value.ToObject<TrainState>(); ValidateTrainState(state);
                    ledger.Save = state.Save; ledger.LastEndReason = state.LastEndReason; ledger.NextTier = state.NextTier; ledger.Current = state.Current; ledger.NextSpawn = state.NextSpawn; ledger.Announced = state.Announced; return;
                }
                if (key.StartsWith("e:", StringComparison.Ordinal))
                { if (key.Length <= 2 || value.Type != Newtonsoft.Json.Linq.JTokenType.Boolean || !(bool)value) throw new Exception("Invalid train event delta"); ledger.EventIds.Add(key.Substring(2)); return; }
                if (!ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) || id == 0) throw new Exception("Invalid train claim identity");
                if (value.Type == Newtonsoft.Json.Linq.JTokenType.Null) { ledger.Entities.Remove(id); return; }
                var claim = value.ToObject<Claim>(); ValidateTrainClaim(id, claim); ledger.Entities[id] = claim;
            });
            ValidateTrainLedger(); trainJournal.Checkpoint(WriteTrainSnapshot); committedTrainState = ledger.Save == null ? null : JsonConvert.SerializeObject(TrainMetadata());
        }
        private void WriteTrainSnapshot(long sequence)
        {
            ledger.Sequence = sequence; System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(TrainPath));
            string temporary = TrainPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(ledger));
                using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                if (System.IO.File.Exists(TrainPath)) System.IO.File.Replace(temporary, TrainPath, null); else System.IO.File.Move(temporary, TrainPath);
            }
            finally { if (System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary); }
        }
        private bool CheckpointTrain(bool force = false)
        {
            if (!healthy || trainStorageFailed || trainJournal == null) return false;
            try { if (!force) { if ((dirtyClaims.Count > 0 || dirtyEvents.Count > 0) && !Save()) return false; if (trainJournal.Bytes < 4L * 1024 * 1024) return true; } trainJournal.Checkpoint(WriteTrainSnapshot, force); committedTrainState = JsonConvert.SerializeObject(TrainMetadata()); dirtyClaims.Clear(); dirtyEvents.Clear(); return true; }
            catch (Exception ex) { FailTrainStorage(ex); return false; }
        }
        private void OnServerSave() { if (Save()) CheckpointTrain(); }
        private void RefreshScheduledTier()
        {
            if (ledger == null || Rules.TierEnabled(settings.AutomaticTierWeights,ledger.NextTier)) return;
            ledger.NextTier = Rules.WeightedTier(settings.AutomaticTierWeights,UnityEngine.Random.value);
            // Keep the existing deadline. If already announced, announce the replacement
            // through the normal scheduler (which preserves a full five-minute notice).
            ledger.Announced = false; Save();
        }
        [ConsoleCommand("armoredtrain.reloadweights")]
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
        private void Schedule() { ledger.NextSpawn = Now + UnityEngine.Random.Range(3600f, 5400f); ledger.Announced = false; ledger.NextTier = Rules.WeightedTier(settings.AutomaticTierWeights,UnityEngine.Random.value); }
        [ConsoleCommand("armoredtrain.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            arg.ReplyWith($"Ready={Ready()} MaintenanceIndex={MaintenanceReady()} Auto={settings.AutomaticScheduling} NextTier={ledger?.NextTier} Tier={Current?.Tier ?? ledger?.NextTier} Phase={Current?.Phase.ToString() ?? "none"} Bosses={Current?.Bosses.Count(x => !Current.DefeatedBosses.Contains(x)) ?? 0} Remaining={Current?.Enemies.Count(x => !Current.Defeated.Contains(x)) ?? 0} TurretRepairs={turretCandidateRepairs} TurretRevocations={turretCandidateRemovals} CleanupPending={Current?.CleanupPending == true} CleanupRemaining={TrainCleanupCount(Current?.Id)} CleanupSteps={cleanupSteps} CleanupState={cleanupStatus} CleanupMaxMs={maximumCleanupMilliseconds:F2} DeploymentActive={trainDeployment != null} DeploymentSteps={trainDeployment?.Steps ?? 0} DeploymentPrepareMs={deploymentPreparationMilliseconds:F2} DeploymentMaxMs={maxDeploymentMilliseconds:F2} DeploymentNativeScanMs={deploymentNativeScanMilliseconds:F2} Next={ledger?.NextSpawn} LastEnd={ledger?.LastEndReason}");
        }
        [ConsoleCommand("armoredtrain.inspect")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (Current == null) { arg.ReplyWith("No event."); return; }
            var player = arg.Player(); var lines = new List<string>();
            foreach (var id in Current.Cars)
            {
                var car = Entity(id) as TrainCar; if (car == null) continue;
                lines.Add(car.PrefabName + " world=" + car.transform.position + " speed=" + car.GetTrackSpeed() +
                    " couplingBackwards=" + car.IsCoupledBackwards() + " forward=" + car.transform.forward +
                    (player == null ? "" : " your-local-position=" + car.transform.InverseTransformPoint(player.transform.position)));
            }
            arg.ReplyWith(string.Join("\n",lines));
        }
        [ConsoleCommand("armoredtrain.start")]
        private void StartCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (!Ready() || Current != null && Current.Phase != Phase.Closed) { arg.ReplyWith("Protection unavailable or event already active."); return; }
            var words=arg.Args?.Select(x=>x.ToString()).ToArray() ?? new string[0];
            bool staging = words.Contains("staging");
            string tier = words.FirstOrDefault(x => Rules.Spec(x)!=null) ?? ledger.NextTier ?? "normal";
            if ((!settings.DeckLayoutValidated || !settings.ValidatedTiers.Contains(tier)) && !staging) { arg.ReplyWith("Deck layout not validated. On an isolated staging server only, use armoredtrain.start staging to inspect and validate boarding, the selected tier deck positions, Boss loads and fire arcs."); return; }
            StartEvent(tier); arg.ReplyWith("Train spawn attempted; inspect status. This is a real event with normal loot; use staging for testing.");
        }
        [ConsoleCommand("armoredtrain.stop")]
        private void StopCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            Finish("管理员结束装甲列车活动");
        }
        private BaseEntity Entity(ulong id) => live.TryGetValue(id, out var e) && e != null && !e.IsDestroyed ? e : null;
        private Claim Find(BaseEntity e)
        {
            if (e == null) return null;
            if (pending.TryGetValue(e, out var p)) return p;
            if (e.net == null || ledger == null || !ledger.Entities.TryGetValue(e.net.ID.Value, out var c)) return null;
            return e.OwnerID == c.Token && e.PrefabName == c.Prefab ? c : null;
        }
        private bool SharedEntity(BaseEntity e) => e!=null && MobileEventCombat?.Call("OwnsEntity",e) is bool owned && owned;
        private Claim Source(BaseEntity e)
        {
            for (int n = 0; e != null && n < 6; n++, e = e.GetParentEntity())
            {
                // Standing on a wagon never makes a player's inventory an event container.
                if (e is BasePlayer player && !player.IsNpc) return null;
                if (SharedEntity(e)) return null;
                var c = Find(e);
                if (c != null) return c;
            }
            return null;
        }
        private Claim Prepare(BaseEntity e, Kind kind)
        {
            var c = new Claim { Kind = kind, EventId = Current.Id, Prefab = e.PrefabName, Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) };
            e.OwnerID = c.Token; e.enableSaving = true; pending[e] = c; return c;
        }
        private void Attach(BaseEntity e, Claim c)
        {
            if (e.net == null || e.IsDestroyed) throw new Exception("Entity spawn incomplete");
            e.OwnerID = c.Token; c.Id = e.net.ID.Value; TrackTrainClaim(c); live[c.Id] = e; pending.Remove(e); IndexContainers(e);
            if (!Save()) throw new Exception("Cannot persist entity");
        }
        private BaseEntity Spawn(string prefab, Vector3 position, Quaternion rotation, Kind kind, TrainCar parent = null, Vector3 local = default(Vector3), TrainDeployment deployment = null)
        {
            var e = GameManager.server.CreateEntity(prefab, position, rotation);
            if (e == null) throw new Exception("Unavailable prefab: " + prefab);
            Claim c = null;
            try
            {
                if (deployment != null) EnsureTrainDeployment(deployment);
                if (e is TrainCarUnloadable) { e.Kill(); throw new Exception("Unloadable cargo wagons are not supported: unexpected native resources"); }
                c = Prepare(e, kind);
                if (e is HackableLockedCrate crate) { crate.shouldDecay = false; crate.shouldParent = false; }
                if (e is LootContainer lc) { lc.minSecondsBetweenRefresh = 0; lc.maxSecondsBetweenRefresh = 0; }
                var oldSpawning = spawningEntity; spawningEntity = e;
                try { e.Spawn(); } finally { spawningEntity = oldSpawning; }
                if (deployment != null) EnsureTrainDeployment(deployment);
                if (c.Id == 0) Attach(e, c);
                if (deployment != null) EnsureTrainDeployment(deployment);
                if (e is TrainCar debugCar && Current?.Phase == Phase.Forming)
                    Puts("Formation spawned " + kind + " pos=" + debugCar.transform.position + " frontWheel=" + debugCar.FrontWheelSplineDist +
                        " frontToFrontCoupling=" + debugCar.DistFrontWheelToFrontCoupling + " frontToRearCoupling=" + debugCar.DistFrontWheelToBackCoupling +
                        " pendingNativeKill=" + debugCar.IsInvoking(debugCar.KillMessage));
                if (parent != null)
                {
                    if(kind==Kind.Crate && e is HackableLockedCrate cargo) BindTrainCargo(cargo,parent,local);
                    else { e.SetParent(parent,true,true); if (deployment != null) EnsureTrainDeployment(deployment); e.transform.localPosition=local; e.SendNetworkUpdateImmediate(); }
                    if (deployment != null) EnsureTrainDeployment(deployment);
                    c.Parent=parent.net.ID.Value;c.Local=local; MarkTrainClaim(c);
                }
                if (e is LootContainer loot) loot.CancelInvoke(loot.SpawnLoot);
                if (e is HackableLockedCrate h) { if (h.inventory == null || h.inventory.itemList.Count == 0) throw new Exception("Crate initial loot empty; refusing reward refill"); h.inventory.capacity = Math.Max(h.inventory.capacity,h.inventory.itemList.Count+2); c.Filled = true; MarkTrainClaim(c); LockCrate(h, false); }
                if (deployment != null) EnsureTrainDeployment(deployment);
                if (!Save()) throw new Exception("Cannot persist train attachment and loot state");
                if (deployment != null) EnsureTrainDeployment(deployment); return e;
            }
            catch
            {
                if (deployment != null && !TrainDeploymentWorldMatches(deployment))
                {
                    LockTrainDeploymentWorld(deployment);
                    PrintError("Train native spawn returned across worlds; no removal: event=" + deployment.Run.Id + "; prefab=" + prefab + "; id=" + (e?.net?.ID.Value ?? 0) + "; token=" + (c?.Token ?? 0));
                }
                else { pending.Remove(e); if (e != null && !e.IsDestroyed) e.Kill(); }
                throw;
            }
        }
        private void BindTrainCargo(HackableLockedCrate box,TrainCar parent,Vector3 local)
        {
            if(box==null || parent==null || Find(box)?.Kind!=Kind.Crate)throw new InvalidOperationException("Only registered train cargo may be attached");
            var body=box.GetComponent<Rigidbody>();
            if(body!=null)
            {
                if(!body.isKinematic){body.linearVelocity=Vector3.zero;body.angularVelocity=Vector3.zero;}
                body.useGravity=false;body.isKinematic=true;
            }
            box.SetParent(parent,true,true);box.transform.localPosition=local;box.transform.localRotation=Quaternion.identity;
            if(body!=null){body.position=box.transform.position;body.rotation=box.transform.rotation;}
            box.syncPosition=true;box.SendNetworkUpdateImmediate();
        }
        private void OnEntitySpawned(BaseNetworkable n)
        {
            var e = n as BaseEntity; if (e == null) return;
            if (pending.TryGetValue(e, out var c))
            {
                if (deploymentWorldFailed) return;
                var plan = trainDeployment;
                if (plan != null && c.EventId == plan.Run.Id && !TrainDeploymentWorldMatches(plan)) { LockTrainDeploymentWorld(plan); return; }
                if (c.Kind != Kind.Corpse && c.Kind != Kind.Bag && (Current?.Id != c.EventId || Current.Phase != Phase.Forming || unloading))
                { pending.Remove(e); if (!e.IsDestroyed) e.Kill(); return; }
                Attach(e, c); return;
            }
            if (corpseScope != null && e is DroppedItemContainer)
            {
                var copy = Prepare(e, Kind.Bag); copy.EventId = corpseScope.EventId; copy.Members = corpseScope.Members.ToList(); Attach(e, copy);
            }
        }
        private sealed class RailStart { public Vector3 Position, Tangent; }
        private HashSet<TrainTrackSpline> SurfaceTracks()
        {
            // GenerateRailMeshes builds these world-space paths, raising every point by exactly .41m.
            // aboveGroundSpawn only marks hierarchy-2 sidings; it is not a surface/underground classifier.
            // CollateTrainTracks can split a path into components on the same GameObject with subsets of these points.
            var paths = new Dictionary<string,HashSet<Vector3>>();
            var rails = TerrainMeta.Path == null ? null : AccessTools.Field(typeof(TerrainPath),"Rails")?.GetValue(TerrainMeta.Path) as List<PathList>;
            if (rails != null) foreach (var rail in rails)
            {
                if (!paths.TryGetValue(rail.Name,out var points)) paths[rail.Name] = points = new HashSet<Vector3>();
                foreach (var point in rail.Path.Points) points.Add(point + Vector3.up*.41f);
            }
            var result = new HashSet<TrainTrackSpline>();
            foreach (var spline in UnityEngine.Object.FindObjectsOfType<TrainTrackSpline>())
            {
                bool known = paths.TryGetValue(spline.gameObject.name,out var points);
                bool identityTransform = spline.transform.position.sqrMagnitude <= .0001f && spline.transform.rotation == Quaternion.identity;
                bool geometry = known && spline.points != null && spline.points.All(points.Contains);
                if (Rules.SurfacePath(known,identityTransform,spline.points?.Length ?? 0,geometry)) result.Add(spline);
            }
            return result;
        }
        private bool TryRailStart(TrainTrackSpline seed, HashSet<TrainTrackSpline> surfaceTracks, TrainCar[] obstacles, int rearClearance, out RailStart start, out string reason)
        {
            start = null; reason = "not-surface";
            if (seed == null || !surfaceTracks.Contains(seed) || seed.GetLength() <= 1) return false;
            // Native coupling only accepts equal or directly connected front-wheel splines.
            // Keep the entire empty formation on one spline; short graph fragments are not safe spawn corridors.
            if (!Rules.FormationCorridor(seed.GetLength(),rearClearance)) { reason="short-single-spline"; return false; }
            // One atomic validation captures positions once. Samples later compare only
            // nearby plain positions; the last check still runs in the Spawn frame.
            var cars = new List<Vector3>(); var players = new List<Vector3>();
            foreach (var car in obstacles) if (car != null && !car.IsDestroyed) cars.Add(car.transform.position);
            foreach (var player in BasePlayer.activePlayerList) if (player != null && !player.IsNpc) players.Add(player.transform.position);
            var nearbyCars = new List<Vector3>(); var nearbyPlayers = new List<Vector3>();
            float along; Vector3 tangent, pos;
            // Segment size is an implementation detail. Rust traverses its connected spline graph for this corridor.
            // Require every traversed segment to match the generated surface-path geometry; never infer safety from world Y alone.
            for (int direction = 0; direction < 2; direction++)
            {
                along = direction == 0 ? rearClearance + 5 : seed.GetLength() - rearClearance - 5;
                pos = seed.GetPositionAndTangent(along,Vector3.forward,out tangent);
                var forward = direction == 0 ? tangent : -tangent;
                // Every sample is within its travelled rail distance of this origin.
                // +1m keeps the broad phase conservative at floating point boundaries.
                float reach = Math.Max(rearClearance, 30); nearbyCars.Clear(); nearbyPlayers.Clear();
                foreach (var car in cars) if (Vector3.Distance(car, pos) <= reach + 26) nearbyCars.Add(car);
                foreach (var player in players) if (Vector3.Distance(player, pos) <= reach + 101) nearbyPlayers.Add(player);
                bool surface = true, occupied = false, reached = true, nearPlayer = false;
                bool curved = false;
                Vector3 lastTangent = Vector3.zero;
                for (int offset = -rearClearance; offset <= 30; offset += 5)
                {
                    var point = seed.MoveAlongSpline(along,forward,offset,default(TrainTrackSpline.TrackRequest),
                        (result,request,part,length) => { surface &= surfaceTracks.Contains(part); return result; });
                    if (point.spline == null || point.atEndOfLine || point.totalDistMoved + .1f < Math.Abs(offset)) { reached = false; break; }
                    if (point.spline != seed) { reached=false; break; }
                    Vector3 sampleTangent;
                    var world = point.spline.GetPositionAndTangent(point.distAlongSpline,forward,out sampleTangent);
                    if (lastTangent != Vector3.zero && Vector3.Angle(lastTangent,sampleTangent)>2) { curved=true; break; }
                    lastTangent=sampleTangent;
                    occupied |= nearbyCars.Any(car => Vector3.Distance(car,world) < 25);
                    if (nearbyPlayers.Any(p => Vector3.Distance(p,world) < 100)) nearPlayer = true;
                    if (!surface || occupied || nearPlayer) break;
                }
                reason = curved ? "curved-formation-corridor" : !surface ? "non-surface-connection" : occupied ? "occupied-track" : !reached ? "short-connected-route" : nearPlayer ? "player-within-100m" : "clear";
                if (reason != "clear") continue;
                start = new RailStart { Position = pos + Vector3.up*.5f, Tangent = forward }; return true;
            }
            return false;
        }
        [ConsoleCommand("armoredtrain.tracks")]
        private void TrackDiagnostics(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            var all = UnityEngine.Object.FindObjectsOfType<TrainTrackSpline>();
            var confirmed = SurfaceTracks();
            var obstacles = UnityEngine.Object.FindObjectsOfType<TrainCar>();
            var surface = confirmed.ToArray();
            var lengths = surface.Select(s => s.GetLength()).ToArray();
            var summary = "Rail splines=" + all.Length + "; spawn-flag=" + all.Count(s => s.aboveGroundSpawn) + "; surface-path-confirmed=" + surface.Length + "; single-segment-over-80m=" + lengths.Count(x => x>80) +
                (lengths.Length == 0 ? "" : "; surface-length-min/max=" + lengths.Min().ToString("0.0") + "/" + lengths.Max().ToString("0.0"));
            var counts = new Dictionary<string,int>();
            foreach (var candidate in surface.Take(128))
            {
                TryRailStart(candidate,confirmed,obstacles,20*(Rules.Spec(ledger?.NextTier ?? "normal").Roles.Length+1)+10,out var unused,out var reason);
                counts[reason] = counts.TryGetValue(reason,out var count) ? count+1 : 1;
            }
            arg.ReplyWith(summary + "\nSingle-spline formation diagnostics (up to128 seed splines, both directions, tier-sized rear/front30m): " + string.Join(", ",counts.Select(x => x.Key+"="+x.Value)));
        }
        private sealed class TrainDeployment
        {
            public Session Run;
            public string Save, Wipe;
            public long SaveBirth;
            public uint Seed, Size;
            public TierSpec Tier;
            public Plugin Combat;
            public IEnumerator<int> Work;
            public bool Scheduled, Running;
            public double Deadline, ResumeAfter;
            public int Steps;
        }
        private TrainDeployment trainDeployment;
        private bool unloading, deploymentWorldFailed;
        private int lastDeploymentFrame = -1;
        private double deploymentPreparationMilliseconds, maxDeploymentMilliseconds, deploymentNativeScanMilliseconds;
        private void StartEvent(string tier = null)
        {
            if (unloading || spawning || trainDeployment != null || cleaning || ResumeTerminalTrainCleanup() || !Ready() || Current != null && Current.Phase != Phase.Closed) return;
            var spec = Rules.Spec(tier ?? ledger.NextTier ?? "normal"); if (spec == null) return;
            try
            {
                string save = SaveIdentity(), wipe = SaveRestore.WipeId;
                if (ledger.Save != save || SaveRestore.SaveCreatedTime == default(DateTime) || string.IsNullOrEmpty(wipe)) { LockTrainDeploymentWorld(null); return; }
                // Layouts are fixed by Rules.Spec: at most 7 cars, 24 NPCs, 4 turrets,
                // 6 crates and 4 companion bosses. No entity-sized Action queue is built.
                ledger.Current = new Session { Tier = spec.Key }; RememberTrainEvent(Current.Id);
                if (!Save()) throw new Exception("Cannot begin event journal");
                var plan = new TrainDeployment { Run = Current, Save = save, Wipe = wipe, SaveBirth = SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks, Seed = World.Seed, Size = World.Size, Tier = spec, Combat = MobileEventCombat, Deadline = Time.realtimeSinceStartupAsDouble + 180 };
                trainDeployment = plan; plan.Work = DeployTrain(plan).GetEnumerator();
                deploymentPreparationMilliseconds = maxDeploymentMilliseconds = deploymentNativeScanMilliseconds = 0;
                ContinueTrainDeployment(plan);
            }
            catch (Exception ex) { PrintError(ex.ToString()); Finish("装甲列车无法生成，本轮取消"); }
        }
        private bool TrainDeploymentWorldMatches(TrainDeployment plan)
            => plan != null && !deploymentWorldFailed && ledger != null && ledger.Save == plan.Save &&
                SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks == plan.SaveBirth && World.Seed == plan.Seed && World.Size == plan.Size &&
                !string.IsNullOrEmpty(plan.Wipe) && SaveRestore.WipeId == plan.Wipe;
        private void LockTrainDeploymentWorld(TrainDeployment plan)
        {
            bool report = !deploymentWorldFailed;
            deploymentWorldFailed = true; healthy = false; trainStorageFailed = true; CancelTrainDeployment();
            if (report) PrintError("Train deployment world changed; event=" + (plan?.Run?.Id ?? Current?.Id) +
                "; expected=" + plan?.Save + ":" + plan?.Wipe + "; current=" + SaveIdentity() + ":" + SaveRestore.WipeId +
                "; queue locked without entity cleanup or further writes; retain ledger for review");
        }
        private bool TrainDeploymentWorldSafeToEnd()
        {
            if (deploymentWorldFailed) return false;
            var plan = trainDeployment;
            if (plan == null || TrainDeploymentWorldMatches(plan)) return true;
            LockTrainDeploymentWorld(plan); return false;
        }
        private void EnsureTrainDeployment(TrainDeployment plan, bool dependencies = true, Phase phase = Phase.Forming)
        {
            if (!TrainDeploymentWorldMatches(plan)) { LockTrainDeploymentWorld(plan); throw new InvalidOperationException("Train deployment world unavailable"); }
            bool ready = !dependencies || CoreReady(); // A plugin call can synchronously cancel this plan.
            if (!TrainDeploymentWorldMatches(plan)) { LockTrainDeploymentWorld(plan); throw new InvalidOperationException("Train deployment world unavailable"); }
            if (!ready || unloading || cleaning || !ReferenceEquals(trainDeployment, plan) || !ReferenceEquals(Current, plan.Run) ||
                Current.Phase != phase || !ReferenceEquals(MobileEventCombat, plan.Combat))
                throw new InvalidOperationException("Train deployment context unavailable");
        }
        private void ScheduleTrainDeployment(TrainDeployment plan)
        {
            if (plan.Scheduled || !ReferenceEquals(trainDeployment, plan)) return;
            plan.Scheduled = true;
            float delay = (float)Math.Max(.01, Math.Min(2, plan.ResumeAfter - Time.realtimeSinceStartupAsDouble));
            timer.Once(delay, () => { plan.Scheduled = false; ContinueTrainDeployment(plan); });
        }
        private void ContinueTrainDeployment(TrainDeployment plan)
        {
            if (!ReferenceEquals(trainDeployment, plan) || plan.Running) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                EnsureTrainDeployment(plan);
                if (Time.realtimeSinceStartupAsDouble >= plan.Deadline) throw new Exception("Train deployment timed out");
                int frame = Time.frameCount;
                if (Time.realtimeSinceStartupAsDouble < plan.ResumeAfter || lastDeploymentFrame == frame || !RewardFrameBudget.TryTake(frame))
                { ScheduleTrainDeployment(plan); return; }
                lastDeploymentFrame = frame; plan.Running = true; spawning = true;
                // Pure preparation shares the same slot: 128 elements or 1ms. A native
                // spawn/claim+Flush/attachment, coupling pair or AI setup ends the slot.
                for (int i = 0; i < 128; i++)
                {
                    EnsureTrainDeployment(plan, false);
                    bool more = plan.Work.MoveNext();
                    if (!ReferenceEquals(trainDeployment, plan)) return;
                    if (!more) { trainDeployment = null; return; }
                    EnsureTrainDeployment(plan, false); plan.Steps++;
                    if (plan.Work.Current != 0 || watch.Elapsed.TotalMilliseconds >= 1) break;
                }
                ScheduleTrainDeployment(plan);
            }
            catch (Exception ex)
            {
                // A native call can switch worlds and throw before its return fence.
                // Keep the captured context until this check has latched the map lock.
                if (!TrainDeploymentWorldMatches(plan)) LockTrainDeploymentWorld(plan);
                if (ReferenceEquals(trainDeployment, plan)) trainDeployment = null;
                PrintError("Train deployment stopped: " + ex.Message);
                if (!deploymentWorldFailed && ReferenceEquals(Current, plan.Run) && Current.Phase != Phase.Closed) Finish("编组或守军创建失败，活动取消");
            }
            finally
            {
                plan.Running = false; spawning = false;
                maxDeploymentMilliseconds = Math.Max(maxDeploymentMilliseconds, watch.Elapsed.TotalMilliseconds);
                if (!ReferenceEquals(trainDeployment, plan)) { plan.Work?.Dispose(); plan.Work = null; }
            }
        }
        private void CancelTrainDeployment()
        {
            var plan = trainDeployment; trainDeployment = null;
            if (plan != null && !plan.Running) { plan.Work?.Dispose(); plan.Work = null; }
        }
        private sealed class RailPreparation
        {
            public readonly HashSet<TrainTrackSpline> Surface = new HashSet<TrainTrackSpline>();
            public readonly List<TrainTrackSpline> Candidates = new List<TrainTrackSpline>();
            public readonly List<float> Keys = new List<float>();
            public RailStart Start;
        }
        private IEnumerable<int> PrepareTrainRail(TrainDeployment plan, RailPreparation result)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            // Terrain paths are immutable after map generation. Do not hold an iterator
            // over active players, entities or another plugin's mutable collection.
            var paths = new Dictionary<string, HashSet<Vector3>>();
            var rails = TerrainMeta.Path == null ? null : AccessTools.Field(typeof(TerrainPath), "Rails")?.GetValue(TerrainMeta.Path) as List<PathList>;
            if (rails != null) for (int r = 0; r < rails.Count; r++)
            {
                var rail = rails[r];
                if (!paths.TryGetValue(rail.Name, out var points)) paths[rail.Name] = points = new HashSet<Vector3>();
                for (int p = 0; p < rail.Path.Points.Length; p++) { points.Add(rail.Path.Points[p] + Vector3.up * .41f); yield return 0; }
            }
            var scan = System.Diagnostics.Stopwatch.StartNew();
            var splines = UnityEngine.Object.FindObjectsOfType<TrainTrackSpline>();
            deploymentNativeScanMilliseconds = Math.Max(deploymentNativeScanMilliseconds, scan.Elapsed.TotalMilliseconds);
            yield return 1;
            foreach (var spline in splines)
            {
                if (spline == null) { yield return 0; continue; }
                bool known = paths.TryGetValue(spline.gameObject.name, out var points);
                bool identity = spline.transform.position.sqrMagnitude <= .0001f && spline.transform.rotation == Quaternion.identity;
                bool geometry = known && spline.points != null;
                if (geometry) foreach (var point in spline.points) { if (!points.Contains(point)) geometry = false; yield return 0; }
                if (Rules.SurfacePath(known, identity, spline.points?.Length ?? 0, geometry))
                {
                    result.Surface.Add(spline);
                    if (spline.GetLength() > 1)
                    {
                        // Same uniformly random top-128 sample as OrderBy(Random.value),
                        // without sorting/materializing all map splines before yielding.
                        float key = UnityEngine.Random.value; int at = result.Keys.BinarySearch(key); if (at < 0) at = ~at; else while (at < result.Keys.Count && result.Keys[at] == key) at++;
                        if (at < 128) { result.Keys.Insert(at, key); result.Candidates.Insert(at, spline); if (result.Keys.Count > 128) { result.Keys.RemoveAt(128); result.Candidates.RemoveAt(128); } }
                    }
                }
                yield return 0;
            }
            // Candidate geometry is unchanged. Each bounded candidate has at most 74
            // native rail samples; its occupancy checks use current native collections.
            // FindObjectsOfType and one candidate's native calls cannot be preempted.
            scan.Restart(); var obstacles = UnityEngine.Object.FindObjectsOfType<TrainCar>();
            deploymentNativeScanMilliseconds = Math.Max(deploymentNativeScanMilliseconds, scan.Elapsed.TotalMilliseconds);
            yield return 1;
            var rejected = new Dictionary<string, int>();
            foreach (var candidate in result.Candidates)
            {
                if (TryRailStart(candidate, result.Surface, obstacles, 20 * (plan.Tier.Roles.Length + 1) + 10, out var rail, out var reason)) result.Start = rail;
                yield return 1;
                if (result.Start != null)
                {
                    // Recheck after the yield; players and trains can move/spawn while
                    // preparing. Engine creation immediately follows the fresh check.
                    scan.Restart(); obstacles = UnityEngine.Object.FindObjectsOfType<TrainCar>();
                    deploymentNativeScanMilliseconds = Math.Max(deploymentNativeScanMilliseconds, scan.Elapsed.TotalMilliseconds);
                    if (TryRailStart(candidate, result.Surface, obstacles, 20 * (plan.Tier.Roles.Length + 1) + 10, out rail, out reason))
                    { result.Start = rail; deploymentPreparationMilliseconds = watch.Elapsed.TotalMilliseconds; yield break; }
                    result.Start = null; yield return 1;
                }
                rejected[reason] = rejected.TryGetValue(reason, out var count) ? count + 1 : 1;
            }
            throw new Exception("No clear connected surface corridor among " + result.Candidates.Count + " sampled spawn splines: " + string.Join(", ", rejected.Select(x => x.Key + "=" + x.Value)) + ". Use armoredtrain.tracks for diagnostics.");
        }
        private IEnumerable<int> DeployTrain(TrainDeployment plan)
        {
            var spec = plan.Tier; var rail = new RailPreparation();
            foreach (int step in PrepareTrainRail(plan, rail)) yield return step;
            EnsureTrainDeployment(plan);
            var engine = Spawn(settings.EnginePrefab, rail.Start.Position, Quaternion.LookRotation(rail.Start.Tangent), Kind.Engine, deployment: plan) as TrainEngine;
            EnsureTrainDeployment(plan);
            if (engine == null || engine.FrontTrackSection == null) throw new Exception("Engine failed track placement");
            plan.Run.Cars.Add(engine.net.ID.Value); StopTrain(); if (!Save()) throw new Exception("Cannot persist formation engine");
            yield return 1;
            TrainCar previous = engine;
            for (int i = 0; i < spec.Roles.Length; i++)
            {
                string wagonPrefab = spec.Roles[i] == "tank" ? settings.TankWagonPrefab : settings.WagonPrefab;
                var prefab = GameManager.server.FindPrefab(wagonPrefab)?.GetComponent<TrainCar>();
                var offsetField = AccessTools.Field(typeof(TrainCar), "frontBogieLocalOffset");
                if (prefab == null || offsetField == null || !(offsetField.GetValue(prefab) is Vector3 frontOffset)) throw new Exception("Wagon wheel/coupling geometry unavailable");
                // Position the bogie before native Spawn; overlap rejection queues KillMessage.
                float separation = previous.DistFrontWheelToBackCoupling + prefab.DistFrontWheelToFrontCoupling + .25f;
                var back = previous.FrontTrackSection.MoveAlongSpline(previous.FrontWheelSplineDist, previous.transform.forward, -separation);
                if (back.atEndOfLine || back.spline == null || !rail.Surface.Contains(back.spline)) throw new Exception("Wagon placement left validated surface railway");
                Vector3 tangent; var wheelPos = back.spline.GetPositionAndTangent(back.distAlongSpline, previous.transform.forward, out tangent);
                var rotation = Quaternion.LookRotation(tangent); var position = wheelPos - rotation * frontOffset;
                TrainCar wagon; spawnCouplingPartner = previous;
                try { wagon = Spawn(wagonPrefab, position, rotation, Kind.Wagon, deployment: plan) as TrainCar; }
                finally { spawnCouplingPartner = null; }
                EnsureTrainDeployment(plan);
                if (wagon == null || wagon.FrontTrackSection == null) throw new Exception("Wagon failed track placement");
                plan.Run.Cars.Add(wagon.net.ID.Value);
                AlignFormationCoupling(previous, wagon, rail.Surface, () => EnsureTrainDeployment(plan)); EnsureTrainDeployment(plan);
                StopTrain(); previous.coupling.TryCouple(wagon, TriggerTrainCollisions.Location.Rear); EnsureTrainDeployment(plan);
                if (!Save()) throw new Exception("Cannot persist formation wagon");
                previous = wagon; yield return 1;
            }
            if (!(CallTrainDeployment(plan, "RegisterEvent", plan.Run.Id, this, plan.Run.Tier, TrainCenter()) is bool registered) || !registered) throw new Exception("Combat companion registration failed");
            EnsureTrainDeployment(plan); plan.ResumeAfter = Time.realtimeSinceStartupAsDouble + 2; yield return 1;
            for (int pair = 1; pair < plan.Run.Cars.Count; pair++)
            {
                for (int attempts = 8; ; attempts--)
                {
                    StopTrain(); var a = Entity(plan.Run.Cars[pair - 1]) as TrainCar; var b = Entity(plan.Run.Cars[pair]) as TrainCar;
                    if (a == null || b == null) throw new Exception("Formation car missing");
                    bool coupled = a.coupling.IsCoupledTo(b) || a.coupling.TryCouple(b, TriggerTrainCollisions.Location.Rear);
                    EnsureTrainDeployment(plan);
                    if (!coupled && attempts <= 0) throw new Exception("Native coupling rejected after bounded retry: pair=" + pair);
                    if (!coupled) plan.ResumeAfter = Time.realtimeSinceStartupAsDouble + .25;
                    yield return 1;
                    if (coupled) break;
                }
            }
            // Recheck the entire seven-car composition before creating any enemy/loot.
            if (!FormationCoupled(plan)) throw new Exception("Native coupling lost before combat deployment");
            foreach (int step in FormTrain(plan)) yield return step;
            if (!ValidateEntities()) throw new Exception("Incomplete or cancelled train");
            plan.ResumeAfter = Time.realtimeSinceStartupAsDouble + .25; yield return 1;
            double aiDeadline = Time.realtimeSinceStartupAsDouble + 10;
            for (int attempts = 40; ; attempts--)
            {
                bool waiting = false;
                foreach (var id in plan.Run.Enemies)
                {
                    if (!(Entity(id) is ScientistNPC npc)) continue;
                    bool ready = npc.Brain?.Senses != null && npc.Brain.Events != null && npc.Brain.Navigator != null && DeckAttackContainer(npc.Brain) != null;
                    waiting |= !ready; yield return 0;
                }
                if (!waiting) break;
                if (Time.realtimeSinceStartupAsDouble >= aiDeadline || attempts <= 0) throw new InvalidOperationException("Deck AI initialization timeout");
                plan.ResumeAfter = Time.realtimeSinceStartupAsDouble + .25; yield return 1;
            }
            foreach (var id in plan.Run.Enemies)
            {
                if (!(Entity(id) is ScientistNPC npc)) continue;
                ConfigureDeckSenses(npc); EnsureTrainDeployment(plan);
                if (npc.Brain.Navigator.Agent != null) npc.Brain.Navigator.Agent.enabled = false;
                yield return 1;
            }
            if (!ValidateEntities() || !FormationCoupled(plan)) throw new Exception("Formation lost during AI initialization");
            EnsureTrainDeployment(plan);
            plan.Run.Phase = Phase.Patrol; lastTick = Now;
            if (!Save() || !SyncCombat()) throw new Exception("Initial train combat state not durable");
            // SyncCombat may reenter Finish, switch worlds or unload the owning plugin.
            if (!TrainDeploymentWorldMatches(plan)) { LockTrainDeploymentWorld(plan); yield break; }
            if (unloading || !ReferenceEquals(trainDeployment, plan) || !ReferenceEquals(Current, plan.Run) || Current.Phase != Phase.Patrol) yield break;
            UpdateMarkers(() => ValidateTrainMarkers(plan));
            if (!TrainDeploymentWorldMatches(plan)) { LockTrainDeploymentWorld(plan); yield break; }
            if (!ReferenceEquals(trainDeployment, plan) || !ReferenceEquals(Current, plan.Run) || Current.Phase != Phase.Patrol) yield break;
            EnsureTrainDeployment(plan, phase: Phase.Patrol);
            Puts("Formation AI ready: " + spec.NpcCount + " guards; event=" + plan.Run.Id);
            PrintToChat("[" + spec.Name + "]装甲列车开始地表巡逻：清除全部守军、炮塔与陆空护卫后开放" + spec.BoxCount + "个主箱。");
        }
        private void ValidateTrainMarkers(TrainDeployment plan)
        {
            try { EnsureTrainDeployment(plan, phase: Phase.Patrol); }
            catch { if (TrainDeploymentWorldMatches(plan)) RemoveMarkers(); throw; }
        }
        private bool FormationCoupled(TrainDeployment plan)
        {
            if (plan.Run.Cars.Count != plan.Tier.Roles.Length + 1) return false;
            for (int i = 1; i < plan.Run.Cars.Count; i++)
            {
                var a = Entity(plan.Run.Cars[i - 1]) as TrainCar; var b = Entity(plan.Run.Cars[i]) as TrainCar;
                if (a == null || b == null || !a.coupling.IsCoupledTo(b)) return false;
            }
            return true;
        }
        private void AlignFormationCoupling(TrainCar previous, TrainCar wagon, HashSet<TrainTrackSpline> surfaceTracks, Action validate = null)
        {
            // Native Spawn rotates the body using BOTH bogies; its final coupler can differ
            // from the tangent-based estimate. Correct only this empty, same-event wagon.
            for (int step = 0; step < 12; step++)
            {
                validate?.Invoke();
                if (previous.coupling.IsCoupledTo(wagon)) return;
                var delta = previous.rearCoupling.position - wagon.frontCoupling.position;
                if (delta.sqrMagnitude <= .25f) return;
                if (delta.sqrMagnitude > 4f || Vector3.Angle(previous.transform.forward,wagon.transform.forward) > 25f)
                    throw new Exception("Coupling geometry outside bounded correction");
                float shift = Mathf.Clamp(Vector3.Dot(delta,wagon.transform.forward),-.15f,.15f);
                if (Mathf.Abs(shift) < .005f) throw new Exception("Coupling lateral/vertical mismatch cannot be corrected along rail");
                var next = wagon.FrontTrackSection.MoveAlongSpline(wagon.FrontWheelSplineDist,wagon.transform.forward,shift);
                validate?.Invoke();
                if (next.atEndOfLine || next.spline == null || !surfaceTracks.Contains(next.spline))
                    throw new Exception("Coupling correction left validated surface rail");
                wagon.OtherTrainCarTick(wagon.FrontTrackSection,wagon.FrontWheelSplineDist,shift);
                validate?.Invoke();
                if (!surfaceTracks.Contains(wagon.FrontTrackSection) || !surfaceTracks.Contains(wagon.RearTrackSection))
                    throw new Exception("Coupling correction bogie left surface rail");
            }
            if (Vector3.SqrMagnitude(previous.rearCoupling.position-wagon.frontCoupling.position) > .25f)
                throw new Exception("Coupling correction exhausted");
        }
        private object CallTrainDeployment(TrainDeployment plan, string method, params object[] args)
        {
            var result = plan.Combat.Call(method, args);
            try { EnsureTrainDeployment(plan); }
            catch
            {
                // The companion can finish this event from a native Spawn hook and
                // then complete its own stack. End the exact old event again so late
                // registrations cannot outlive the cancelled owner or touch a new run.
                if (TrainDeploymentWorldMatches(plan)) plan.Combat.Call("EndEvent", plan.Run.Id, true); throw;
            }
            return result;
        }
        private IEnumerable<int> FormTrain(TrainDeployment plan)
        {
            var spec = plan.Tier; int heavyIndex = 0;
            for (int wagonIndex = 0; wagonIndex < spec.Roles.Length; wagonIndex++)
            {
                var wagon = Entity(plan.Run.Cars[wagonIndex + 1]) as TrainCar;
                if (wagon == null) throw new Exception("Formation wagon missing");
                string role = spec.Roles[wagonIndex];
                if (role == "tank")
                {
                    var tank = CallTrainDeployment(plan, "SpawnTank", plan.Run.Id, wagon.transform.TransformPoint(settings.TankLocalPosition), wagon.transform.rotation, (BaseEntity)wagon) as BaseEntity;
                    if (tank?.net == null) throw new Exception("Tank cargo creation failed");
                    plan.Run.Bosses.Add(tank.net.ID.Value); if (!Save()) throw new Exception("Cannot persist tank cargo");
                    yield return 1; continue;
                }
                var slots = role == "guard" ? settings.GuardNpcPositions : settings.CargoNpcPositions;
                int count = spec.Normal[wagonIndex] + spec.Heavy[wagonIndex];
                for (int slot = 0; slot < count; slot++)
                {
                    bool heavy = slot >= spec.Normal[wagonIndex]; string weapon = heavy ? Rules.HeavyWeapon(heavyIndex++) : "rifle.ak";
                    var local = slots[slot];
                    var npc = Spawn(heavy ? settings.HeavyScientistPrefab : settings.ScientistPrefab, wagon.transform.TransformPoint(local), wagon.transform.rotation, Kind.Npc, wagon, local, plan) as ScientistNPC;
                    EnsureTrainDeployment(plan); if (npc == null) throw new Exception("Invalid scientist prefab");
                    npc.startHealth = heavy ? 300 : 150; npc.InitializeHealth(npc.startHealth, npc.startHealth); npc.inventory.containerBelt.Clear();
                    var gun = Supply(npc.inventory.containerBelt, weapon, 1, plan); EnsureTrainDeployment(plan);
                    if (gun == null) throw new Exception("NPC weapon failed: " + weapon);
                    npc.UpdateActiveItem(gun.uid); npc.EquipWeapon(); EnsureTrainDeployment(plan);
                    plan.Run.Enemies.Add(npc.net.ID.Value);
                    if (!(CallTrainDeployment(plan, "RegisterNpc", plan.Run.Id, npc) is bool npcRegistered) || !npcRegistered) throw new Exception("NPC fire/mounted compatibility registration failed");
                    if (npc.Brain?.Navigator?.Agent != null) npc.Brain.Navigator.Agent.enabled = false;
                    if (!Save()) throw new Exception("Cannot persist train NPC roster");
                    yield return 1;
                }
                for (int turretIndex = 0; turretIndex < spec.Turrets[wagonIndex]; turretIndex++)
                {
                    var turret = Spawn(settings.TurretPrefab, wagon.transform.TransformPoint(settings.TurretLocalPosition), wagon.transform.rotation, Kind.Turret, wagon, settings.TurretLocalPosition, plan) as AutoTurret;
                    EnsureTrainDeployment(plan); if (turret == null) throw new Exception("Invalid turret prefab");
                    turret.InitializeHealth(1000, 1000); turret.inventory.Clear();
                    var gun = Supply(turret.inventory, "rifle.ak", 1, plan); EnsureTrainDeployment(plan);
                    if (gun == null) throw new Exception("Turret AK insertion failed");
                    turret.UpdateAttachedWeapon(); EnsureTrainDeployment(plan);
                    if (turret.GetAttachedWeapon() == null) throw new Exception("Turret AK entity attachment failed");
                    var ammo = Supply(turret.inventory, "ammo.rifle", 128, plan); EnsureTrainDeployment(plan);
                    if (ammo == null) throw new Exception("Turret ammunition insertion failed after attachment");
                    turret.EnsureReloaded(); turret.SetIsOnline(false); EnsureTrainDeployment(plan);
                    plan.Run.Enemies.Add(turret.net.ID.Value); if (!Save()) throw new Exception("Cannot persist train turret roster");
                    yield return 1;
                }
                for (int boxIndex = 0; boxIndex < spec.Crates[wagonIndex]; boxIndex++)
                {
                    var local = settings.CargoCratePositions[boxIndex];
                    var box = Spawn(settings.CratePrefab, wagon.transform.TransformPoint(local), wagon.transform.rotation, Kind.Crate, wagon, local, plan) as HackableLockedCrate;
                    EnsureTrainDeployment(plan); if (box == null) throw new Exception("Invalid crate prefab");
                    plan.Run.Crates.Add(box.net.ID.Value); if (!Save()) throw new Exception("Cannot persist train cargo roster");
                    yield return 1;
                }
            }
            for (int h = 0; h < spec.Helis; h++)
            {
                var heli = CallTrainDeployment(plan, "SpawnHeli", plan.Run.Id, TrainCenter() + new Vector3(h == 0 ? -45 : 45, 45, 0)) as BaseEntity;
                if (heli?.net == null) throw new Exception("Escort helicopter creation failed");
                plan.Run.Bosses.Add(heli.net.ID.Value); if (!Save()) throw new Exception("Cannot persist escort roster");
                yield return 1;
            }
        }
        private bool ValidateEntities()
        {
            var spec=Rules.Spec(Current?.Tier);
            if(spec==null || Current.Cars.Count!=spec.Roles.Length+1 || !Rules.CombatRoster(Current) || Current.Crates.Count!=spec.BoxCount) return false;
            if(Current.Cars.Any(id=>!(Entity(id) is TrainCar)) || Current.Crates.Any(id=>!Current.EmptyCrates.Contains(id) && !(Entity(id) is HackableLockedCrate))) return false;
            if(Current.Enemies.Any(id=>!Current.Defeated.Contains(id) && Entity(id)==null)) return false;
            if(Current.Bosses.Any(id=>!Current.DefeatedBosses.Contains(id) && !(BaseNetworkable.serverEntities.Find(new NetworkableId(id)) is BaseEntity boss && SharedEntity(boss)))) return false;
            var head=Entity(Current.Cars[0]) as TrainCar;
            return head?.completeTrain!=null && head.completeTrain.NumTrainCars==spec.Roles.Length+1 && Current.Cars.Skip(1).All(id=>((TrainCar)Entity(id)).completeTrain==head.completeTrain);
        }
        private Vector3 Center => Current == null ? Vector3.zero : new Vector3(Current.X, Current.Y, Current.Z);
        private Vector3 TrainCenter() => Current.Cars.Select(Entity).Where(e => e != null).Select(e => e.transform.position).Aggregate(Vector3.zero, (a,b) => a+b) / Current.Cars.Count;
        private bool Fighter(BasePlayer p) => p != null && !p.IsNpc && Current != null && Rules.Fighter(Current.Members.Contains(p.userID), p.IsConnected, !p.IsDead(), p.IsSleeping(), Vector3.Distance(p.transform.position, Center));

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
        private bool ClaimAttack(BasePlayer p, BaseEntity target, HitInfo hit)
        {
            if (Current?.Phase == Phase.Patrol && Current.PatrolSeconds + Math.Max(0,Now-lastTick) >= 3600) return false;
            if (!CoreReady() || p == null || p.IsNpc || p.IsDead() || !p.IsConnected || p.IsSleeping() || hit == null || hit.Initiator != p || target == null || hit.damageTypes.Total() <= 0 || Vector3.Distance(p.transform.position, target.transform.position) > 100 || Vector3.Distance(p.transform.position,TrainCenter())>150) return false;
            var team = p.currentTeam == 0 ? null : RelationshipManager.ServerInstance.FindTeam(p.currentTeam);
            if (!Rules.Claim(Current, team == null ? new ulong[] { p.userID } : team.members.Concat(new ulong[] { p.userID }))) return false;
            Current.PatrolSeconds += Math.Max(0,Now-lastTick); lastTick = Now;
            StopTrain(); var center = TrainCenter(); Current.X = center.x; Current.Y = center.y; Current.Z = center.z;
            foreach (var c in TrainClaims(Current.Id).Where(c => c.Kind != Kind.Corpse && c.Kind != Kind.Bag && !c.Dead)) { c.Members = Current.Members.ToList(); MarkTrainClaim(c); }
            if (!Save()) { Finish("归属保存失败，活动结束"); return false; }
            if(!SyncCombat()) return false; UpdateDefences(); UpdateMarkers(); PrintToChat("装甲列车已被队伍认领；其他玩家可围观。离场5分钟后将保留战斗进度重新巡逻。"); return true;
        }
        private bool SyncCombat()
        {
            if(Current==null || Current.Phase==Phase.Closed) return false;
            if(Current.Phase==Phase.Looting && Current.BossLootExtended) return true;
            bool fighting=Current.Phase==Phase.Combat;
            var center=fighting || Current.Phase==Phase.Settling || Current.Phase==Phase.Looting ? Center : TrainCenter();
            if(MobileEventCombat?.Call("UpdateEvent",Current.Id,center,fighting,Current.Members.ToArray()) is bool ok && ok) return true;
            Finish("陆空火力归属同步失败，安全撤离"); return false;
        }
        private bool TryClaimMobileEvent(string eventId, BasePlayer attacker, BaseEntity target, HitInfo hit)
        {
            if(Current?.Id!=eventId) return false;
            if(Current.Phase==Phase.Combat) return Fighter(attacker);
            return ClaimAttack(attacker,target,hit);
        }
        private void OnMobileBossDefeated(string eventId, ulong entityId)
        {
            if(Current?.Id!=eventId || Current.Phase!=Phase.Combat || !Current.Bosses.Contains(entityId) || !Current.DefeatedBosses.Add(entityId)) return;
            if(!Save()) { Finish("Boss战斗进度保存失败"); return; }
            TrySettlement();
        }
        private void OnMobileCombatFailure(string eventId, string reason)
        {
            if(Current?.Id==eventId && Current.Phase!=Phase.Closed) Finish("陆空火力组件异常："+reason);
        }
        private void TrySettlement()
        {
            if(Current==null || Current.Phase!=Phase.Combat && Current.Phase!=Phase.Settling) return;
            if(Current.Phase==Phase.Combat)
            {
                bool bossesDone=MobileEventCombat?.Call("CanComplete",Current.Id) is bool done && done;
                if(!Rules.BeginSettlement(Current,bossesDone)) return;
                if(!Save()) { Finish("无法保存结算预约"); return; }
                StopTrain(); UpdateDefences(); if(!SyncCombat()) return;
            }
            if(!Current.RewardGranted)
            {
                var boxes=Current.Crates.Select(id=>Entity(id) as LootContainer).ToArray();
                if(boxes.Length!=Rules.Spec(Current.Tier).BoxCount || boxes.Any(x=>x==null || x.IsDestroyed)) { Finish("主箱缺失，结算中断"); return; }
                // Companion is idempotent by event ID. False keeps all main crates locked; no replacement rolls/items.
                if(!(MobileEventRewards?.Call("GrantCompletion",Current.Id,Current.Tier,boxes) is bool granted) || !granted) return;
                Current.RewardGranted=true; if(!Save()) { Finish("无法保存稀有奖励结算状态"); return; }
            }
            if(!Current.BossLootExtended)
            {
                if(!(MobileEventCombat?.Call("CompleteEvent",Current.Id) is bool extended) || !extended) return;
                Current.BossLootExtended=true; if(!Save()) { Finish("无法保存提前掉落延长状态"); return; }
            }
            if(!Rules.Win(Current,Now)) return;
            if(!Save()) { Finish("胜利保存失败"); return; }
            StopTrain(); UnlockCrates(); UpdateMarkers();
            PrintToChat("["+Rules.Spec(Current.Tier).Name+"]装甲列车全部敌人已清除！归属队伍可立即搜刮"+Current.Crates.Count+"个主箱，20分钟后撤离。");
        }
        private bool DeckFloor(TrainCar wagon, Vector3 local, out Vector3 grounded)
        {
            grounded=local;
            if(Math.Abs(local.x)>settings.DeckHalfWidth || Math.Abs(local.z)>settings.DeckHalfLength) return false;
            var origin=wagon.transform.TransformPoint(local)+wagon.transform.up*2;
            foreach(var hit in Physics.RaycastAll(origin,-wagon.transform.up,4,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore).OrderBy(h=>h.distance))
            {
                var entity=hit.collider.ToBaseEntity();
                if(entity!=wagon || Vector3.Dot(hit.normal,wagon.transform.up)<.65f) continue;
                grounded=wagon.transform.InverseTransformPoint(hit.point)+Vector3.up*.05f; return true;
            }
            return false;
        }
        private static AIStateContainer DeckAttackContainer(BaseAIBrain brain)
        {
            var container=brain?.AIDesign?.GetFirstStateContainerOfType(AIState.Combat);
            return container?.Events != null && container.Events.Any(e=>e.EventType==AIEventType.AttackTick) ? container : null;
        }
        private static void ConfigureDeckSenses(ScientistNPC npc)
        {
            if(npc?.Brain?.Senses==null || SenseListenRange==null || DeckAttackContainer(npc.Brain)==null)
                throw new InvalidOperationException("Deck NPC native attack design/senses unavailable");
            // Per-instance only: Senses cached this value during initialization.
            npc.Brain.ListenRange=10f;
            SenseListenRange.SetValue(npc.Brain.Senses,10f);
        }
        private static void DeckTargetMemory(BaseAIBrain brain,AIStateContainer container,BasePlayer target)
        {
            if(brain?.Events?.Memory==null || container==null) return;
            if(brain.Events.CurrentInputMemorySlot>=0 && brain.Events.CurrentInputMemorySlot!=4) brain.Events.Memory.Entity.Set(target,brain.Events.CurrentInputMemorySlot);
            if(container.InputMemorySlot>=0) brain.Events.Memory.Entity.Set(target,container.InputMemorySlot);
            foreach(var attack in container.Events.Where(e=>e.EventType==AIEventType.AttackTick && e.InputEntityMemorySlot>=0))
                brain.Events.Memory.Entity.Set(target,attack.InputEntityMemorySlot);
        }
        private BasePlayer UpdateDeckCombat(ScientistNPC npc,Claim claim)
        {
            var brain=npc.Brain; var container=DeckAttackContainer(brain);
            if(brain?.Senses==null || brain.Events==null || brain.Navigator==null || container==null) return null;
            // Native detection/LOS remains authoritative; never grant sight through the deck or walls.
            var target=Current?.Phase==Phase.Combat && EnemyInZone(claim)
                ? brain.Senses.Players.OfType<BasePlayer>().Where(Fighter)
                    .Where(p=>Vector3.Distance(p.transform.position,npc.transform.position)<=brain.SenseRange && npc.CanSeeTarget(p))
                    .OrderBy(p=>(p.transform.position-npc.transform.position).sqrMagnitude).FirstOrDefault() : null;
            if(deckCombatTargets.TryGetValue(claim.Id,out var previous) && previous!=target)
                brain.Senses.Memory.SetLOS(previous,false);
            if(target==null)
            {
                deckCombatTargets.Remove(claim.Id); DeckTargetMemory(brain,container,null);
                brain.Navigator.ClearFacingDirectionOverride(); return null;
            }
            deckCombatTargets[claim.Id]=target;
            brain.Senses.Memory.SetKnown(target,npc,brain.Senses);
            brain.Senses.Memory.SetLOS(target,true); // Fresh CanSeeTarget above, not guessed visibility.
            DeckTargetMemory(brain,container,target);
            brain.Navigator.SetFacingDirectionEntity(target);
            brain.Navigator.ApplyFacingDirectionOverride(); // Native eye aim, independent of disabled Agent.
            // Failed cover has no StateError edge in either actual prefab design. Re-enter a real
            // attack-bearing container, at most once every two seconds; do not enable ground NavMesh.
            if(brain.CurrentState?.StateType!=container.State &&
                (!nextDeckCombatState.TryGetValue(claim.Id,out var next) || Now>=next))
            {
                nextDeckCombatState[claim.Id]=Now+2;
                if(brain.SwitchToState(container.State,container.ID)) DeckTargetMemory(brain,container,target);
            }
            return target;
        }
        private sealed class DeckWork { public Session Run; public string Save, Wipe; public DateTime Birth; public uint Seed, Size; public int Index; public bool Scheduled; }
        private DeckWork deckWork;
        private int deckFrame = -1;
        private readonly Dictionary<ulong, float> deckUpdatedAt = new Dictionary<ulong, float>();
        private void DeckTick()
        {
            if (!healthy || !patched || Current == null || ledger.Save != SaveIdentity() || Current.Phase != Phase.Patrol && Current.Phase != Phase.Combat || deckWork != null) return;
            var work = new DeckWork { Run = Current, Save = ledger.Save, Wipe = SaveRestore.WipeId, Birth = SaveRestore.SaveCreatedTime, Seed = World.Seed, Size = World.Size };
            deckWork = work; ContinueDeckWork(work);
        }
        private bool CurrentDeckWork(DeckWork work) => !unloading && healthy && patched && ReferenceEquals(deckWork, work) && ReferenceEquals(Current, work.Run) &&
            ledger.Save == work.Save && SaveRestore.WipeId == work.Wipe && SaveRestore.SaveCreatedTime == work.Birth && World.Seed == work.Seed && World.Size == work.Size &&
            (Current.Phase == Phase.Patrol || Current.Phase == Phase.Combat);
        private void ContinueDeckWork(DeckWork work)
        {
            work.Scheduled = false;
            if (!CurrentDeckWork(work)) { if (ReferenceEquals(deckWork, work)) deckWork = null; return; }
            try
            {
                if (deckFrame != Time.frameCount && RewardFrameBudget.TryTake(Time.frameCount))
                {
                    deckFrame = Time.frameCount; var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (int count = 0; count < 4 && work.Index < work.Run.Enemies.Count; count++)
                    {
                        if (!CurrentDeckWork(work)) break;
                        ulong id = work.Run.Enemies[work.Index++];
                        if (!work.Run.Defeated.Contains(id)) UpdateOneDeckGuard(work, id);
                        if (clock.Elapsed.TotalMilliseconds >= 1) break;
                    }
                }
                if (!CurrentDeckWork(work) || work.Index >= work.Run.Enemies.Count) { if (ReferenceEquals(deckWork, work)) deckWork = null; return; }
                work.Scheduled = true; timer.Once(.01f, () => ContinueDeckWork(work));
            }
            catch (Exception ex) { if (ReferenceEquals(deckWork, work)) deckWork = null; PrintError(ex.ToString()); if (ReferenceEquals(Current, work.Run)) Finish("甲板移动控制异常，活动结束"); }
        }
        private void UpdateOneDeckGuard(DeckWork work, ulong id)
        {
            float now = Time.realtimeSinceStartup;
            float elapsed = deckUpdatedAt.TryGetValue(id, out var previous) ? Mathf.Clamp(now - previous, 0, 1f) : .2f;
            deckUpdatedAt[id] = now;
            var npc=Entity(id) as ScientistNPC; if(npc==null) return;
            var claim=Find(npc); var wagon=Entity(claim.Parent) as TrainCar;
            if(wagon==null) { Finish("驻车守军失去所属车厢"); return; }
            RequireDeckGuard(work,npc,claim,wagon);
            if(npc.GetParentEntity()!=wagon) npc.SetParent(wagon,true,true);
            RequireDeckGuard(work,npc,claim,wagon);
            if(npc.Brain?.Navigator?.Agent!=null) npc.Brain.Navigator.Agent.enabled=false;
            var visibleEnemy=UpdateDeckCombat(npc,claim); RequireDeckGuard(work,npc,claim,wagon);
            Vector3 target=claim.Local;
            if(Current.Phase==Phase.Combat)
            {
                if(!deckTargets.TryGetValue(id,out target) || !deckNextMove.TryGetValue(id,out var next) || Now>=next)
                {
                    var enemy=visibleEnemy;
                    var desired=enemy==null ? claim.Local : wagon.transform.InverseTransformPoint(enemy.transform.position);
                    target=new Vector3(Rules.DeckCoordinate(desired.x,claim.Local.x,.4f,settings.DeckHalfWidth),claim.Local.y,
                        Rules.DeckCoordinate(desired.z,claim.Local.z,.7f,settings.DeckHalfLength));
                    target.x=Mathf.Clamp(target.x,-settings.DeckHalfWidth,settings.DeckHalfWidth);
                    target.z=Mathf.Clamp(target.z,-settings.DeckHalfLength,settings.DeckHalfLength);
                    deckTargets[id]=target; deckNextMove[id]=Now+UnityEngine.Random.Range(2f,4f);
                }
            }
            else { deckTargets.Remove(id); deckNextMove.Remove(id); }
            var local=npc.transform.localPosition;
            var step=Vector3.MoveTowards(local,target,settings.DeckMovementSpeed*elapsed);
            if(!DeckFloor(wagon,step,out var grounded)) return; // Never move off an unverified deck or onto track navmesh.
            var delta=wagon.transform.TransformPoint(grounded)-npc.transform.position;
            bool blocked=delta.sqrMagnitude>.0001f && Physics.CapsuleCastAll(npc.transform.position+wagon.transform.up*.35f,
                npc.transform.position+wagon.transform.up*1.5f,.28f,delta.normalized,delta.magnitude,
                Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore).Any(h=>
                {
                    var e=h.collider.ToBaseEntity(); return e!=null && e!=npc && e!=wagon && e.GetParentEntity()!=npc;
                });
            RequireDeckGuard(work,npc,claim,wagon);
            if(blocked) return;
            npc.transform.localPosition=grounded; npc.SendNetworkUpdate();
        }
        private void RequireDeckGuard(DeckWork work, ScientistNPC npc, Claim claim, TrainCar wagon)
        {
            if (!CurrentDeckWork(work) || npc == null || npc.IsDestroyed || claim == null || !ReferenceEquals(Find(npc), claim) ||
                claim.EventId != work.Run.Id || !ReferenceEquals(Entity(claim.Parent), wagon) || !ReferenceEquals(Entity(claim.Id), npc))
                throw new InvalidOperationException("Deck guard context changed");
        }
        private void StopTrain(Action validate = null)
        {
            if (validate == null && cleaning && trainCleanup != null)
            {
                var context = trainCleanup;
                // Storage-error handling also stops the train. Its world/session fence must
                // survive the already-latched IO failure and protect each native return.
                validate = () => RequireTrainCleanup(context, false);
            }
            validate?.Invoke(); var run = Current;
            if (run == null) return;
            foreach (var id in run.Cars)
            {
                validate?.Invoke();
                if (!(Entity(id) is TrainCar car) || car.completeTrain == null) continue;
                var train = car.completeTrain;
                train.SetTrackSpeedCinematic(0, 1000000); validate?.Invoke();
                if (validate != null && (!ReferenceEquals(Current, run) || !ReferenceEquals(Entity(id), car) || !ReferenceEquals(car.completeTrain, train))) throw new InvalidOperationException("Train stop ownership or coupling changed");
                train.CinematicBrake(1000000); validate?.Invoke();
            }
        }
        private void Tick()
        {
            if (deploymentWorldFailed || ResumeTerminalTrainCleanup()) return;
            double now = Now, elapsed = Math.Max(0, now-lastTick); lastTick = now;
            if (!healthy) { StopTrain(); return; }
            try
            {
                if (Current == null || Current.Phase == Phase.Closed)
                {
                    if (!settings.AutomaticScheduling || !settings.DeckLayoutValidated || !settings.ValidatedTiers.Contains(ledger.NextTier ?? "normal") || !Ready()) return;
                    if (!ledger.Announced && now >= ledger.NextSpawn-300) { ledger.NextSpawn = Rules.Announce(now,ledger.NextSpawn); ledger.Announced = true; Save(); PrintToChat("["+Rules.Spec(ledger.NextTier).Name+"]装甲列车将在5分钟后开始巡逻。"); }
                    if (now >= ledger.NextSpawn) StartEvent(); return;
                }
                if (!Rules.Dependencies(CoreReady(), false, false)) { Finish("保护依赖不可用，列车活动结束"); return; }
                if (Current.Phase == Phase.Forming) return;
                if (now-lastMarker >= 5) UpdateMarkers();
                if (!ValidateEntities()) { Finish("列车实体或编组丢失，活动结束"); return; }
                foreach (var id in Current.Enemies.Where(id => !Current.Defeated.Contains(id)))
                {
                    if (Entity(id) is ScientistNPC npc)
                    {
                        if (npc.Brain?.Navigator?.Agent != null) npc.Brain.Navigator.Agent.enabled = false;
                    }
                    if (Entity(id) is AutoTurret t && Current.Phase == Phase.Combat && t.GetTotalAmmo() < 30)
                        Supply(t.inventory,"ammo.rifle",128);
                }
                if (Current.Phase == Phase.Patrol)
                {
                    Current.PatrolSeconds += elapsed;
                    if (Current.PatrolSeconds >= 3600) { Finish("列车无人认领巡逻累计1小时，撤离"); return; }
                    var engine = (TrainCar)Entity(Current.Cars[0]);
                    bool hazard = engine.FrontTrackSection.HasValidHazardWithin(engine, engine.FrontWheelSplineDist, 0, 60, TrainTrackSpline.TrackSelection.Default, Math.Max(1, engine.GetTrackSpeed()), engine.RearTrackSection, null);
                    hazard |= BasePlayer.activePlayerList.Any(p => !p.IsNpc && Vector3.Distance(p.transform.position, engine.GetFrontOfTrainPos()) < 15 && Vector3.Dot(p.transform.position-engine.transform.position,engine.transform.forward) > 0);
                    if (hazard || engine.FrontAtEndOfLine)
                    {
                        StopTrain(); if (Current.BlockedSince == 0) Current.BlockedSince = now;
                        if (now-Current.BlockedSince >= 60) { Finish("前方阻塞，列车安全撤离"); return; }
                    }
                    else
                    {
                        Current.BlockedSince = 0;
                        // Collision/end-of-line/player checks above all use the locomotive's FRONT.
                        // Re-evaluate coupling orientation every tick (also after restore), so motion uses that same end.
                        if (engine.GetTrackSpeed() < -.05f) StopTrain();
                        else engine.completeTrain.SetTrackSpeedCinematic(Rules.CinematicTarget(settings.SpeedMetresPerSecond,engine.IsCoupledBackwards()),100000);
                    }
                }
                else if (Current.Phase == Phase.Combat)
                {
                    StopTrain(); TrySettlement();
                    if (Rules.ReturnToPatrol(Current, now, HasPresentFighter(), MobileEventCombat?.Call("HasPendingBossDeath",Current.Id) is bool pendingDeath && pendingDeath))
                    {
                        foreach (var c in TrainClaims(Current.Id).Where(c => c.Kind != Kind.Corpse && c.Kind != Kind.Bag && !c.Dead)) { c.Members.Clear(); MarkTrainClaim(c); }
                        Save(); if(!SyncCombat()) return; UpdateDefences(); UpdateMarkers(); PrintToChat("装甲列车解除归属并重新巡逻，剩余守军与炮塔不重生、不回血。");
                    }
                }
                else if(Current.Phase==Phase.Settling) { StopTrain(); TrySettlement(); }
                else if (Current.Phase == Phase.Looting && now >= Current.LootUntil) { Finish("装甲列车20分钟搜刮结束"); return; }
                if(Current!=null && Current.Phase!=Phase.Closed && !SyncCombat()) return;
                if (now-lastSnapshot >= 5) { Save(); lastSnapshot = now; }
            }
            catch (Exception ex) { PrintError(ex.ToString()); Finish("列车控制异常，活动安全结束"); }
        }
        private void UpdateDefences()
        {
            if (Current == null) return;
            foreach (var id in Current.Enemies) if (Entity(id) is AutoTurret t) { t.SetTarget(null); t.SetIsOnline(Current.Phase == Phase.Combat); }
        }
        private void LockCrate(HackableLockedCrate c, bool open)
        {
            c.CancelInvoke(c.HackProgress); c.CancelInvoke(c.SpawnLoot); c.shouldDecay = false;
            using (var flags = c.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            { flags.Set(BaseEntity.Flags.Reserved1,false); flags.Set(BaseEntity.Flags.Reserved3,open); flags.Set(BaseEntity.Flags.Locked,false); }
            c.isLootable = open; c.SendNetworkUpdate();
            var f = AccessTools.Field(typeof(HackableLockedCrate), "mapMarkerInstance");
            var marker = f?.GetValue(c) as BaseEntity; if (marker != null && !marker.IsDestroyed) marker.Kill(); f?.SetValue(c,null);
        }
        private void UnlockCrates() { if (Current != null) foreach (var id in Current.Crates) if (Entity(id) is HackableLockedCrate c) LockCrate(c, Current.Phase == Phase.Looting); }
        private void OnEntityDeath(BaseCombatEntity entity, HitInfo hit)
        {
            var c = Find(entity); if (c == null || c.Dead || cleaning || (c.Kind != Kind.Npc && c.Kind != Kind.Turret)) return;
            if (!DefenderAttack(entity,c,hit)) { Finish("守军异常死亡，活动取消"); return; }
            c.Dead = true; c.Members = Current.Members.ToList(); Current.Defeated.Add(c.Id);
            MarkTrainClaim(c);
            if (entity is AutoTurret turret) turret.inventory.Clear();
            if (!Save()) { Finish("战斗进度保存失败"); return; }
            TrySettlement();
        }
        private void OnEntityKill(BaseNetworkable n)
        {
            var e = n as BaseEntity; ForgetContainers(e); var c = Find(e); if (c == null) return;
            if (c.Kind == Kind.Corpse || c.Kind == Kind.Bag) { QueueTrainBodyRetirement(c); return; }
            if (cleaning) return;
            if (c.Kind == Kind.Crate && Current?.Id == c.EventId && Current.Phase == Phase.Looting && e is StorageContainer box && box.inventory != null && box.inventory.itemList.Count == 0)
            { Current.EmptyCrates.Add(c.Id); c.Dead = true; MarkTrainClaim(c); Save(); return; }
            if (!c.Dead && !spawning && Current?.Id == c.EventId && Current.Phase != Phase.Closed)
            {
                string eventId = c.EventId;
                string reason = "必需实体被移除，活动取消: " + c.Kind + " " + c.Prefab + " phase=" + Current.Phase;
                Puts(reason);
                NextTick(() => { if (Current?.Id == eventId && Current.Phase != Phase.Closed) Finish(reason); });
            }
        }
        // BEGIN TRAIN BODY RETIREMENT WORK
        private readonly Queue<Claim> bodyRetirements = new Queue<Claim>();
        private readonly HashSet<Claim> bodyRetirementSet = new HashSet<Claim>();
        private bool bodyRetirementScheduled;
        private int bodyRetirementFrame = -1;
        private void QueueTrainBodyRetirement(Claim claim)
        {
            if (unloading || ledger == null || ledger.Save != SaveIdentity() || !bodyRetirementSet.Add(claim)) return;
            if (bodyRetirements.Count >= 4096) { bodyRetirementSet.Remove(claim); FailTrainStorage(new InvalidOperationException("Body retirement queue limit exceeded; ownership retained")); return; }
            bodyRetirements.Enqueue(claim);
            if (bodyRetirementScheduled) return;
            bodyRetirementScheduled = true;
            var state = ledger; string epoch = ledger.Epoch, wipe = SaveRestore.WipeId, save = ledger.Save;
            DateTime birth = SaveRestore.SaveCreatedTime; var seed = World.Seed; var size = World.Size;
            timer.Once(.01f, () => DrainTrainBodyRetirements(state, epoch, wipe, save, birth, seed, size));
        }
        private void DrainTrainBodyRetirements(Ledger state, string epoch, string wipe, string save, DateTime birth, uint seed, uint size)
        {
            bodyRetirementScheduled = false;
            if (unloading || !healthy || !ReferenceEquals(instance, this) || !ReferenceEquals(ledger, state) || ledger.Epoch != epoch || ledger.Save != save || SaveIdentity() != save ||
                SaveRestore.WipeId != wipe || SaveRestore.SaveCreatedTime != birth || World.Seed != seed || World.Size != size) return;
            if (bodyRetirementFrame != Time.frameCount && RewardFrameBudget.TryTake(Time.frameCount))
            {
                bodyRetirementFrame = Time.frameCount; var clock = System.Diagnostics.Stopwatch.StartNew(); bool changed = false;
                for (int count = 0; count < 128 && bodyRetirements.Count > 0; count++)
                {
                    var claim = bodyRetirements.Dequeue(); bodyRetirementSet.Remove(claim);
                    if (ledger.Entities.TryGetValue(claim.Id, out var current) && ReferenceEquals(current, claim))
                    { RemoveTrainClaim(claim.Id, claim); if (!ledger.Entities.ContainsKey(claim.Id)) live.Remove(claim.Id); changed = true; }
                    if (clock.Elapsed.TotalMilliseconds >= 1) break;
                }
                if (changed && !Save()) return; // One real durable append for this bounded batch.
            }
            if (bodyRetirements.Count == 0) return;
            bodyRetirementScheduled = true; timer.Once(.01f, () => DrainTrainBodyRetirements(state, epoch, wipe, save, birth, seed, size));
        }
        // END TRAIN BODY RETIREMENT WORK
        private object OnCorpsePopulate(NPCPlayer npc, NPCPlayerCorpse corpse)
        {
            var c = Find(npc); if (c?.Kind != Kind.Npc || corpse == null) return null;
            var copy = Prepare(corpse,Kind.Corpse); copy.EventId = c.EventId; copy.Members = c.Members.ToList(); IndexContainers(corpse);
            if (corpse.net != null) Attach(corpse,copy); return null;
        }
        private bool EnemyInZone(Claim claim)
        {
            var entity=claim==null ? null : Entity(claim.Id);
            return entity!=null && !entity.IsDestroyed && Vector3.Distance(entity.transform.position,Center)<=150;
        }
        private bool TeamTurret(AutoTurret turret)
        {
            return CoreReady() && Current?.Phase==Phase.Combat && turret!=null && !turret.IsDestroyed &&
                !(turret is NPCAutoTurret) && turret.OwnerID!=0 && Current.Members.Contains(turret.OwnerID) && Find(turret)==null;
        }
        private bool DefenderAttack(BaseEntity victim,Claim record,HitInfo hit)
        {
            if(hit==null || victim==null || record==null || (record.Kind!=Kind.Npc && record.Kind!=Kind.Turret) || record.Dead ||
                !CoreReady() || Current==null || Current.Id!=record.EventId || Current.Phase!=Phase.Combat || !EnemyInZone(record))return false;
            // Only scientists accept team-owned automatic turrets. Activity turrets and Bosses still require a real participant.
            return Fighter(hit.InitiatorPlayer) && ReferenceEquals(hit.Initiator,hit.InitiatorPlayer) ||
                record.Kind==Kind.Npc && TeamTurret(hit.Initiator as AutoTurret);
        }
        private bool? DamageDecision(BaseEntity victim, HitInfo hit)
        {
            if (victim == null || hit == null) return null;
            if(SharedEntity(victim) || MobileEventCombat?.Call("OwnsDamage",hit) is bool sharedDamage && sharedDamage) return null;
            var target = Source(victim);
            if (target != null)
            {
                if (hit.InitiatorPlayer != null && !hit.InitiatorPlayer.IsNpc && Current?.Id == target.EventId && Current.Phase == Phase.Patrol && (target.Kind == Kind.Engine || target.Kind == Kind.Wagon || target.Kind == Kind.Npc || target.Kind == Kind.Turret)) ClaimAttack(hit.InitiatorPlayer,victim,hit);
                if (target.Kind == Kind.Npc || target.Kind == Kind.Turret) return DefenderAttack(victim,target,hit);
                return false;
            }
            var source = Source(hit.Initiator) ?? Source(hit.WeaponPrefab) ?? Source(hit.Weapon);
            if (source == null) return null;
            if (!CoreReady() || Current?.Id != source.EventId || Current.Phase != Phase.Combat || (source.Kind != Kind.Npc && source.Kind != Kind.Turret) || !EnemyInZone(source)) return false;
            if (victim is BasePlayer player) return Fighter(player);
            return victim is BaseVehicle && victim.OwnerID != 0 && Current.Members.Contains(victim.OwnerID) && Vector3.Distance(victim.transform.position,Center) <= 150;
        }
        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit) => DamageDecision(victim,hit);
        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (DamageDecision(victim,hit) != false) return null;
            hit.damageTypes.Clear(); hit.DidHit = false; hit.DoHitEffects = false; return true;
        }
        private object OnNpcTarget(BaseEntity npc, BaseEntity target) => Find(npc)?.Kind == Kind.Npc && (Current?.Phase != Phase.Combat || !EnemyInZone(Find(npc)) || !Fighter(target as BasePlayer)) ? (object)true : null;
        private object CanEntityBeTargeted(BaseEntity target,BaseEntity attacker)
        {
            var record=Find(target);
            if(record?.Kind==Kind.Npc && attacker is AutoTurret turret)
                return Current?.Id==record.EventId && !record.Dead && EnemyInZone(record) && TeamTurret(turret);
            return Find(attacker)?.Kind==Kind.Turret ? (object)(Current?.Phase==Phase.Combat && EnemyInZone(Find(attacker)) && Fighter(target as BasePlayer)) : null;
        }
        private static readonly MethodInfo TurretEnterMethod = AccessTools.Method(typeof(TriggerBase), "OnEntityEnter", new[] { typeof(BaseEntity) });
        private int turretCandidateRepairs, turretCandidateRemovals;
        private double nextTurretRepairWarning;
        private void RefreshTurretCandidates(AutoTurret turret)
        {
            var trigger = turret?.targetTrigger;
            if (Current == null || turret == null || turret.IsDestroyed || trigger == null || !trigger.enabled || trigger.contents == null) return;
            if (turret.target is ScientistNPC current && Find(current)?.Kind == Kind.Npc &&
                CanEntityBeTargeted(current, turret) is bool currentAllowed && !currentAllowed) turret.SetTarget(null);
            // Most native turrets are unrelated. Only a team turret or one retaining our candidates needs work.
            if (!TeamTurret(turret) && (trigger.entityContents == null || !trigger.entityContents.Any(e => Find(e)?.Kind == Kind.Npc))) return;
            // Physical entrants are already recorded here even if TruePVE rejected their candidate registration.
            // Use native scan cadence and its existing local list; never search the map or force a target.
            foreach (var obj in trigger.contents.ToArray())
            {
                var npc = obj == null ? null : obj.ToBaseEntity() as ScientistNPC;
                if (npc == null || Find(npc)?.Kind != Kind.Npc) continue;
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
                if (Now < instance.nextTurretRepairWarning) return;
                instance.nextTurretRepairWarning = Now + 30;
                instance.PrintWarning("Turret candidate refresh failed; native scan continues: " + ex.GetBaseException().Message);
            }
        }
        private object OnTurretTarget(AutoTurret turret,BaseCombatEntity target)
        { return CanEntityBeTargeted(target,turret) is bool allowed && !allowed ? (object)false : null; }
        private object CanMountEntity(BasePlayer player, BaseMountable mount) => Source(mount) != null ? (object)false : null;
        private object CanPickupEntity(BasePlayer player, BaseEntity entity) => Source(entity) != null ? (object)false : null;
        private object OnTurretAuthorize(AutoTurret turret, BasePlayer player) => Find(turret) != null ? (object)false : null;
        private object OnTurretClearList(AutoTurret turret, BasePlayer player) => Find(turret) != null ? (object)false : null;
        private object CanHackCrate(BasePlayer player, HackableLockedCrate crate) => Find(crate) != null ? (object)false : null;
        private object LootDecision(BasePlayer p, BaseEntity e)
        {
            var c = Source(e); if (c == null) return null;
            if (!healthy || !patched || p == null || !c.Members.Contains(p.userID)) return false;
            if (c.Kind == Kind.Corpse || c.Kind == Kind.Bag) return null;
            return c.Kind == Kind.Crate && Current?.Id == c.EventId && Current.Phase == Phase.Looting && Now < Current.LootUntil ? null : (object)false;
        }
        private object CanLootEntity(BasePlayer p, StorageContainer e) => LootDecision(p,e);
        private object CanLootEntity(BasePlayer p, LootableCorpse e) => LootDecision(p,e);
        private object CanLootEntity(BasePlayer p, DroppedItemContainer e) => LootDecision(p,e);
        private object ShouldBLPopulate_Container(ulong id) => ledger != null && ledger.Entities.TryGetValue(id,out var c) && c.Kind == Kind.Crate && c.Filled ? (object)false : null;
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
            if (container.playerOwner != null) return container.playerOwner;
            if (!containerOwners.TryGetValue(container, out var owner)) return null;
            if (OwnsIndexedContainer(owner, container)) return owner;
            IndexContainers(owner);
            return containerOwners.TryGetValue(container, out owner) && OwnsIndexedContainer(owner, container) ? owner : null;
        }
        private bool CanTransfer(Item item, ItemContainer dest, BasePlayer sourcePlayer)
        {
            if(NativeNpcCorpseTransfer(item,dest,sourcePlayer))return true;
            var e = ContainerEntity(item?.parent); var c = Source(e);
            var destination = ContainerEntity(dest); var d = Source(destination);
            bool same = item != null && ReferenceEquals(item.parent,dest);
            bool corpseTransfer = c != null && corpseScope == c && d?.Kind == Kind.Bag && d.EventId == c.EventId && d.Members.SequenceEqual(c.Members);
            bool serverCreation = sourcePlayer == null && ((MobileEventRewards?.Call("CanInsertReward",item,dest) is bool rewardInsert && rewardInsert) || supplyContainers.Contains(dest) || destination != null && ReferenceEquals(destination,spawningEntity) ||
                d?.Kind == Kind.Corpse && npcDeathScope != null && ReferenceEquals(destination,npcCorpseContext?.Corpse) ||
                d?.Kind == Kind.Bag && corpseScope != null && d.EventId == corpseScope.EventId);
            if (d != null && sourcePlayer != null) return false;
            return Rules.Transfer(c != null, d != null, same, corpseTransfer, serverCreation,
                dest?.playerOwner != null && LootDecision(dest.playerOwner,e) == null);
        }
        private Item Supply(ItemContainer container, string name, int count, TrainDeployment deployment = null)
        {
            var item = ItemManager.CreateByName(name,count); if (item == null) return null;
            supplyContainers.Add(container);
            try
            {
                if (deployment != null) EnsureTrainDeployment(deployment);
                if (!item.MoveToContainer(container)) { item.Remove(); return null; }
                if (deployment != null) EnsureTrainDeployment(deployment);
                return item;
            }
            catch
            {
                if (deployment == null || TrainDeploymentWorldMatches(deployment)) item.Remove();
                else { LockTrainDeploymentWorld(deployment); PrintError("Train supply crossed worlds; no removal: event=" + deployment.Run.Id + "; item=" + name + "; uid=" + item.uid); }
                throw;
            }
            finally { supplyContainers.Remove(container); }
        }
        private bool InstallPatches()
        {
            try
            {
                harmony?.UnpatchAll(PatchId);
                if (PreventLooting == null) throw new Exception("PreventLooting missing");
                harmony = new Harmony(PatchId);
                Patch(AccessTools.Method(PreventLooting.GetType(),"xCanLootEntity",new[] {typeof(BasePlayer),typeof(BaseEntity)}),nameof(PreventLootPrefix));
                Patch(AccessTools.Method(PreventLooting.GetType(),"CanLootEntity",new[] {typeof(BasePlayer),typeof(LootableCorpse)}),nameof(PreventLootPrefix));
                if (TurretEnterMethod == null) throw new MissingMethodException("TriggerBase.OnEntityEnter");
                Patch(AccessTools.Method(typeof(AutoTurret), "TargetScan", Type.EmptyTypes), nameof(TurretScanPrefix));
                Patch(typeof(Item).GetMethods().Single(x => x.Name == "MoveToContainer"),nameof(MovePrefix));
                Patch(AccessTools.Method(typeof(LootContainer),"SpawnLoot",Type.EmptyTypes),nameof(LootPrefix));
                Patch(AccessTools.Method(typeof(LootableCorpse),"DropItems",Type.EmptyTypes),nameof(CorpsePrefix),nameof(CorpseFinalizer));
                Patch(AccessTools.Method(typeof(NPCPlayer),"CreateCorpse"),nameof(NpcCorpsePrefix),nameof(NpcCorpseFinalizer));
                Patch(AccessTools.Method(typeof(LootableCorpse),"TakeFrom",new[]{typeof(BaseEntity),typeof(ItemContainer),typeof(ItemContainer),typeof(ItemContainer)}),nameof(NpcTakeFromPrefix),nameof(NpcTakeFromFinalizer));
                Patch(AccessTools.Method(typeof(TrainCar),"DecayTick",Type.EmptyTypes),nameof(TrainDecayPrefix));
                Patch(AccessTools.Method(typeof(TrainCar),"RPC_WantsUncouple"),nameof(TrainRpcPrefix));
                var clear = AccessTools.Method(typeof(TrainCar),"SpaceIsClear",Type.EmptyTypes);
                if (clear == null) throw new MissingMethodException("TrainCar.SpaceIsClear");
                harmony.Patch(clear,postfix: new HarmonyMethod(typeof(ArmoredTrainEvent),nameof(SpawnClearPostfix)));
                Patch(AccessTools.Method(typeof(TrainCouplingController),"TryCouple"),nameof(CouplingPrefix));
                Patch(AccessTools.Method(typeof(AutoTurret),"InitializeControl"),nameof(TurretControlPrefix));
                Patch(AccessTools.Method(typeof(BaseNavigator),"SetDestination",new[] {typeof(Vector3),typeof(float),typeof(float),typeof(float)}),nameof(NavigationPrefix));
                return true;
            }
            catch (Exception ex) { PrintError("Protection patch failed: " + ex); harmony?.UnpatchAll(PatchId); return false; }
        }
        private void Patch(MethodInfo method, string prefix, string finalizer = null)
        {
            if (method == null) throw new MissingMethodException(prefix);
            harmony.Patch(method,new HarmonyMethod(typeof(ArmoredTrainEvent),prefix),finalizer: finalizer == null ? null : new HarmonyMethod(typeof(ArmoredTrainEvent),finalizer));
        }
        private static bool PreventLootPrefix(BasePlayer __0, BaseEntity __1, ref object __result)
        { if (instance?.Source(__1) == null) return true; __result = instance.LootDecision(__0,__1); return false; }
        private static bool MovePrefix(Item __instance, ItemContainer __0, BasePlayer __4, ref bool __result)
        { if (instance == null || instance.CanTransfer(__instance,__0,__4)) return true; __result = false; return false; }
        private static bool LootPrefix(LootContainer __instance)
        {
            var c = instance?.Find(__instance); if (c?.Kind != Kind.Crate) return true;
            if (c.LootAttempted || c.Filled) return false; c.LootAttempted = true; instance.MarkTrainClaim(c); return true;
        }
        private static void NpcCorpsePrefix(NPCPlayer __instance,out NpcCorpseContext __state)
        {
            __state=npcCorpseContext;
            var r=instance?.Find(__instance);
            npcCorpseContext=r?.Kind == Kind.Npc && __instance.inventory!=null ? new NpcCorpseContext{Record=r,Npc=__instance,Main=__instance.inventory.containerMain,Wear=__instance.inventory.containerWear,Belt=__instance.inventory.containerBelt} : null;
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

        private static void CorpsePrefix(LootableCorpse __instance, out Claim __state) { __state = corpseScope; corpseScope = instance?.Find(__instance); }
        private static void CorpseFinalizer(Claim __state) { corpseScope = __state; }
        private static void SpawnClearPostfix(TrainCar __instance, ref bool __result)
        {
            if (__result || instance?.Find(__instance) == null || instance.Current?.Phase != Phase.Forming) return;
            var colliders = new List<Collider>();
            GamePhysics.OverlapOBB(__instance.WorldSpaceBounds(),colliders,32768);
            var blockers = colliders.Where(c => !__instance.ColliderIsPartOfTrain(c)).ToArray();
            var partner = instance.spawnCouplingPartner;
            var own = instance.Find(__instance); var partnerClaim = instance.Find(partner);
            bool expectedPartner = ReferenceEquals(instance.spawningEntity,__instance) && own?.Kind == Kind.Wagon && partner != null &&
                partnerClaim != null && partnerClaim.EventId == own.EventId && instance.Current.Cars.LastOrDefault() == partnerClaim.Id;
            float gap = expectedPartner ? Vector3.Distance(partner.rearCoupling.position,__instance.frontCoupling.position) : float.MaxValue;
            float angle = expectedPartner ? Vector3.Angle(partner.transform.forward,__instance.transform.forward) : float.MaxValue;
            bool onlyPartner = expectedPartner && blockers.Length > 0 && blockers.All(c =>
            {
                var entity = c.ToBaseEntity(); return entity == partner || entity != null && entity.GetParentEntity() == partner;
            });
            // A spectator near the train is not occupying the spawn volume. Keep a
            // conservative player-sized margin around the oriented local wagon bounds.
            bool playerNearby = BasePlayer.activePlayerList.Any(p =>
            {
                if (p.IsNpc) return false;
                var delta = __instance.transform.InverseTransformPoint(p.transform.position) - __instance.bounds.center;
                var ext = __instance.bounds.extents;
                return Rules.PlayerBlocksFormation(delta.x,delta.y,delta.z,ext.x,ext.y,ext.z);
            });
            if (Rules.ExpectedCouplingOverlap(instance.Current.Phase,expectedPartner,own?.EventId,partnerClaim?.EventId,
                instance.Current.Cars.LastOrDefault(),partnerClaim?.Id ?? 0,onlyPartner,gap,angle,playerNearby))
            {
                __result = true;
                instance.Puts("Formation accepted expected same-event coupling overlap; gap=" + gap + "; heading=" + angle + "; blockers=" + blockers.Length);
                return;
            }
            var details = blockers.Take(12).Select(c =>
            {
                var entity = c.ToBaseEntity(); var claim = instance.Find(entity);
                return c.name + "/" + (entity == null ? "world" : entity.ShortPrefabName) + "@" + c.transform.position +
                    " registered=" + (claim == null ? "no" : claim.Kind.ToString());
            });
            instance.Puts("Formation SpaceIsClear=false car=" + __instance.ShortPrefabName + " pos=" + __instance.transform.position +
                " bounds=" + __instance.bounds + "; expectedPartner="+expectedPartner+"; onlyPartner="+onlyPartner+"; gap="+gap+"; angle="+angle+"; playerInSpawnVolume="+playerNearby+"; blockers=" + string.Join(" | ",details));
        }
        private static bool CouplingPrefix(TrainCouplingController __instance, TrainCar __0, ref bool __result)
        {
            var owner = AccessTools.Field(typeof(TrainCouplingController),"owner")?.GetValue(__instance) as TrainCar;
            var a = instance?.Find(owner); var b = instance?.Find(__0);
            if (a == null && b == null || a != null && b != null && a.EventId == b.EventId) return true;
            __result = false; return false;
        }
        private static bool TrainDecayPrefix(TrainCar __instance)
        {
            var claim=instance?.Find(__instance);
            return claim == null || (claim.Kind != Kind.Engine && claim.Kind != Kind.Wagon) ||
                instance.Current == null || instance.Current.Phase == Phase.Closed || claim.EventId != instance.Current.Id;
        }
        private static bool TrainRpcPrefix(TrainCar __instance) => instance?.Find(__instance) == null;
        private static bool TurretControlPrefix(AutoTurret __instance, ref bool __result) { if (instance?.Find(__instance) == null) return true; __result = false; return false; }
        private static bool NavigationPrefix(BaseNavigator __instance, ref bool __result) { if (instance?.Find(__instance.BaseEntity)?.Kind != Kind.Npc) return true; __result = false; return false; }
        private void UpdateMarkers(Action validate = null)
        {
            // UI failure must not cancel a valid battle or erase its cargo. Retry on the next map interval.
            lastMarker = Now;
            try { UpdateMarkerEntities(validate); }
            catch (Exception ex)
            {
                if(Now >= nextMarkerWarning) { nextMarkerWarning=Now+30; PrintWarning("列车地图标记暂不可用，将重试："+ex.Message); }
            }
        }
        private void UpdateMarkerEntities(Action validate = null)
        {
            validate?.Invoke();
            if (Current == null || Current.Phase == Phase.Closed || Current.Cars.Count == 0) return;
            var pos = Current.Phase == Phase.Patrol || Current.Phase == Phase.Forming ? TrainCenter() : Center;
            if (radiusMarker == null || radiusMarker.IsDestroyed || radiusMarker.net == null)
            {
                if(radiusMarker!=null && !radiusMarker.IsDestroyed) radiusMarker.Kill();
                validate?.Invoke();
                radiusMarker = GameManager.server.CreateEntity("assets/prefabs/tools/map/genericradiusmarker.prefab",pos) as MapMarkerGenericRadius;
                validate?.Invoke();
                if (radiusMarker == null) throw new Exception("Map radius prefab missing");
                radiusMarker.enableSaving = false; radiusMarker.alpha = .65f; radiusMarker.radius = .25f;
                radiusMarker.color1 = new Color(.9f,.45f,.05f); radiusMarker.color2 = Color.black; radiusMarker.Spawn();
                validate?.Invoke();
                if(radiusMarker.net==null || radiusMarker.IsDestroyed) throw new Exception("Map radius spawn failed");
            }
            if (nameMarker == null || nameMarker.IsDestroyed || nameMarker.net == null)
            {
                if(nameMarker!=null && !nameMarker.IsDestroyed) nameMarker.Kill();
                validate?.Invoke();
                nameMarker = GameManager.server.CreateEntity("assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab",pos) as VendingMachineMapMarker;
                validate?.Invoke();
                if (nameMarker == null) throw new Exception("Map name prefab missing");
                nameMarker.enableSaving = false; nameMarker.enabled = false; nameMarker.Spawn();
                validate?.Invoke();
                if(nameMarker.net==null || nameMarker.IsDestroyed) throw new Exception("Map name spawn failed");
            }
            string label = Current.Phase == Phase.Patrol ? "巡逻·可认领" : Current.Phase == Phase.Looting ? "搜刮 " + Math.Ceiling(Math.Max(0,Current.LootUntil-Now)/60) + "分钟" : Current.Phase==Phase.Settling ? "结算中·主箱锁定" : "已认领交战";
            nameMarker.markerShopName = "["+Rules.Spec(Current.Tier).Name+"]装甲列车 | " + label + " | 战区150米";
            radiusMarker.transform.position = pos; radiusMarker.SendUpdate(); radiusMarker.SendNetworkUpdate();
            validate?.Invoke();
            nameMarker.transform.position = pos; nameMarker.SendNetworkUpdate(); lastMarker = Now; validate?.Invoke();
        }
        private void RemoveMarkers(Action validate = null)
        {
            validate?.Invoke();
            if (radiusMarker != null && !radiusMarker.IsDestroyed) { radiusMarker.Kill(); validate?.Invoke(); }
            if (nameMarker != null && !nameMarker.IsDestroyed) { nameMarker.Kill(); validate?.Invoke(); }
            radiusMarker = null; nameMarker = null;
        }
        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin?.Name == "MobileEventCombat") { maintenanceComponent = null; maintenanceSupported = false; }
            if (plugin?.Name == "BetterLoot") { lootComponent = null; lootInitializedField = null; }
            if (plugin?.Name != "PreventLooting") return;
            NextTick(() =>
            {
                if (instance != this || ledger == null) return;
                patched = InstallPatches();
            });
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin == maintenanceComponent) { maintenanceComponent = null; maintenanceSupported = false; }
            if (plugin == lootComponent) { lootComponent = null; lootInitializedField = null; }
            if (plugin == TruePVE || plugin == PreventLooting || plugin == BetterLoot || plugin == MobileEventCombat) Finish("保护或奖池依赖卸载，活动结束");
            if (plugin == PreventLooting) patched = false;
        }
        private static string PlayerEndMessage(string reason)
        {
            switch (reason)
            {
                case "列车无人认领巡逻累计1小时，撤离": return "装甲列车无人认领，已撤离。";
                case "前方阻塞，列车安全撤离": return "装甲列车路线受阻，已撤离；未取主箱物资已清理。";
                case "装甲列车20分钟搜刮结束": return "装甲列车搜刮结束，未取主箱物资已清理。";
                default: return "装甲列车因故结束，未取主箱物资已清理；有奖励疑问请联系管理员。";
            }
        }
        // BEGIN TRAIN CLEANUP WORK -- local reuse of DomeEvent's bounded subtree cleanup.
        private const int MaximumTrainCleanupClaims = 2048, MaximumTrainCleanupTree = 128;
        private sealed class TrainCleanupNode
        {
            public BaseEntity Entity, Parent;
            public Claim Claim;
            public ulong Token, Id;
            public string Prefab, EventId;
            public int ChildCount, ChildIndex;
            public readonly List<BaseEntity> Children = new List<BaseEntity>();
        }
        private sealed class TrainCleanup
        {
            public Ledger Ledger; public Session Run; public Plugin Combat;
            public string Save, Wipe, Epoch; public long Birth; public uint Seed, Size;
            public bool Scheduled, Failed, Executing, CombatRequested, CombatComplete, MaintenanceRequested, Maintaining, MarkersRemoved;
            public double NextRecoveryCheck;
            public BaseEntity Radius, Name;
            public int TreeIndex, Restarts, Descents, Stage, Ticket;
            public Claim Claim; public BaseEntity Entity; public ulong Id, Token; public string Prefab;
            public readonly List<TrainCleanupNode> Tree = new List<TrainCleanupNode>();
            public readonly HashSet<BaseEntity> Seen = new HashSet<BaseEntity>();
        }
        private TrainCleanup trainCleanup;
        private long cleanupSteps;
        private double maximumCleanupMilliseconds;
        private string cleanupStatus = "idle";
        private bool unloadFinalizing, cleanupDraining;
        private int TrainCleanupCount(string eventId) => eventId != null && trainCleanupClaims.TryGetValue(eventId, out var claims) ? claims.Count : 0;
        private TrainCleanup CaptureTrainCleanup() => ledger == null ? null : new TrainCleanup { Ledger = ledger, Run = Current, Combat = MobileEventCombat, Save = ledger.Save, Epoch = ledger.Epoch,
            Wipe = SaveRestore.WipeId, Birth = SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks, Seed = World.Seed, Size = World.Size, Radius = radiusMarker, Name = nameMarker };
        private bool TrainCleanupWorldMatches(TrainCleanup plan) => plan != null && ReferenceEquals(ledger, plan.Ledger) && ledger.Epoch == plan.Epoch && ledger.Save == plan.Save &&
            SaveIdentity() == plan.Save && !string.IsNullOrEmpty(plan.Wipe) && SaveRestore.WipeId == plan.Wipe && SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks == plan.Birth && World.Seed == plan.Seed && World.Size == plan.Size;
        private void RequireTrainCleanup(TrainCleanup plan, bool requireStorage = true)
        {
            if (!ReferenceEquals(instance, this) || !ReferenceEquals(trainCleanup, plan) || !ReferenceEquals(Current, plan.Run) || Current.Phase != Phase.Closed || !Current.CleanupPending || !TrainCleanupWorldMatches(plan))
                throw new InvalidOperationException("Train cleanup context changed");
            if (requireStorage && (!healthy || trainStorageFailed) && !plan.Maintaining) throw new System.IO.IOException("Train cleanup storage unavailable");
        }
        private void PauseTrainCleanup(TrainCleanup plan, Exception error)
        {
            if (!ReferenceEquals(trainCleanup, plan)) return;
            plan.Failed = true; plan.NextRecoveryCheck = Now + 10; cleanupStatus = error.Message;
            PrintError("Train cleanup paused; pending intent and exact ownership retained: " + error.Message);
        }
        private bool ResumeTerminalTrainCleanup()
        {
            if (Current?.Phase != Phase.Closed || !Current.CleanupPending && TrainCleanupCount(Current.Id) == 0) return false;
            var plan = trainCleanup;
            // A vanished old target no longer has a subtree to protect. Retry only that
            // exact claim, with healthy storage and the original world/session identity.
            // Live unknown children and storage/identity failures remain paused.
            if (plan != null && plan.Failed && !plan.Executing && healthy && !trainStorageFailed && Now >= plan.NextRecoveryCheck)
            {
                plan.NextRecoveryCheck = Now + 10;
                if (plan.Claim != null && (plan.Entity == null || plan.Entity.IsDestroyed))
                {
                    try
                    {
                        if (ValidateTrainCleanupItem(plan) == null)
                        {
                            plan.Failed = false; cleanupStatus = "resuming vanished cleanup item";
                            ScheduleTrainCleanup(plan);
                        }
                    }
                    catch { /* Keep the original failure and ownership evidence. */ }
                }
            }
            CleanupOwned(Current.Id); return true;
        }
        private void Finish(string reason, bool maintenance = false)
        {
            if (!TrainDeploymentWorldSafeToEnd() || trainCleanup != null && !TrainCleanupWorldMatches(trainCleanup)) return;
            CancelTrainDeployment();
            if (ledger == null || Current == null) return;
            if (Current.Phase != Phase.Closed)
            {
                if (trainCleanup != null) return;
                var plan = CaptureTrainCleanup(); trainCleanup = plan; cleaning = true;
                Current.Phase = Phase.Closed; Current.CleanupPending = true; ledger.LastEndReason = reason;
                nextDeckCombatState.Clear(); deckCombatTargets.Clear(); deckUpdatedAt.Clear(); deckWork = null;
                try
                {
                    if (!TrainCleanupWorldMatches(plan)) throw new InvalidOperationException("Train cleanup world unavailable");
                    if (plan.Run.Cars.Count > 8 || plan.Run.Enemies.Count > 64 || plan.Run.Crates.Count > 16 || plan.Run.Bosses.Count > 8) throw new InvalidOperationException("Train cleanup roster capacity exceeded");
                    // At most seven confirmed cars: stop motion before yielding. Damage and loot
                    // hooks reject Closed immediately; all entity cleanup starts after durable intent.
                    StopTrain(() => RequireTrainCleanup(plan)); RequireTrainCleanup(plan);
                    if (!Save()) throw new System.IO.IOException("Train cleanup intent was not durable");
                    Puts("Train cleanup requested: " + reason);
                    ScheduleTrainCleanup(plan);
                }
                catch (Exception ex) { PauseTrainCleanup(plan, ex); }
            }
            else if (Current.CleanupPending || TrainCleanupCount(Current.Id) != 0) CleanupOwned(Current.Id);
            if (maintenance || unloading) DrainTrainCleanup();
        }
        private void CleanupOwned(string eventId)
        {
            if (!healthy || trainStorageFailed || Current?.Phase != Phase.Closed || Current.Id != eventId || trainCleanup != null) return;
            if (!Current.CleanupPending)
            {
                if (TrainCleanupCount(eventId) == 0) return;
                Current.CleanupPending = true; if (!Save()) return;
            }
            var plan = CaptureTrainCleanup(); trainCleanup = plan; cleaning = true; cleanupStatus = "closing combat";
            ScheduleTrainCleanup(plan);
        }
        private void ScheduleTrainCleanup(TrainCleanup plan)
        {
            if (unloading || plan.Scheduled || plan.Failed || !ReferenceEquals(trainCleanup, plan)) return;
            plan.Scheduled = true; int ticket = ++plan.Ticket;
            timer.Once(.01f, () =>
            {
                if (!ReferenceEquals(trainCleanup, plan) || plan.Ticket != ticket || !plan.Scheduled) return;
                plan.Scheduled = false; ContinueTrainCleanup(plan);
            });
        }
        private BaseEntity ValidateTrainCleanupItem(TrainCleanup plan)
        {
            RequireTrainCleanup(plan); var c = plan.Claim;
            if (!ledger.Entities.TryGetValue(plan.Id, out var current) || !ReferenceEquals(current, c) || c.Id != plan.Id || c.EventId != plan.Run.Id || c.Token != plan.Token || c.Prefab != plan.Prefab || c.Kind == Kind.Corpse || c.Kind == Kind.Bag)
                throw new InvalidOperationException("Train cleanup claim replaced");
            var entity = Entity(plan.Id);
            // The local index can be empty after native removal. Never interpret an ID
            // now occupied by another native object as permission to retire its claim.
            if (entity == null && BaseNetworkable.serverEntities.Find(new NetworkableId(plan.Id)) is BaseEntity replacement && !replacement.IsDestroyed)
                throw new InvalidOperationException("Train cleanup absent target ID is occupied; retained");
            if (!ReferenceEquals(entity, plan.Entity) && !(entity == null && (plan.Entity == null || plan.Entity.IsDestroyed))) throw new InvalidOperationException("Train cleanup native object replaced");
            if (entity != null && (entity.net == null || entity.net.ID.Value != plan.Id || entity.OwnerID != plan.Token || entity.PrefabName != plan.Prefab || entity is BasePlayer real && !real.IsNpc))
                throw new InvalidOperationException("Train cleanup native identity changed");
            return entity;
        }
        private TrainCleanupNode CaptureTrainCleanupNode(BaseEntity entity)
        {
            var claim = Find(entity);
            return new TrainCleanupNode { Entity = entity, Parent = entity.GetParentEntity(), Claim = claim, Token = entity.OwnerID, Prefab = entity.PrefabName,
                Id = entity.net == null ? 0 : entity.net.ID.Value, EventId = claim?.EventId, ChildCount = entity.children == null ? 0 : entity.children.Count };
        }
        private void RestartTrainCleanupTree(TrainCleanup plan)
        {
            if (++plan.Restarts > 32) throw new InvalidOperationException("Train cleanup hierarchy keeps changing");
            plan.Tree.Clear(); plan.Seen.Clear(); plan.TreeIndex = 0;
        }
        private void ResetTrainCleanupItem(TrainCleanup plan)
        { plan.Claim = null; plan.Entity = null; plan.Tree.Clear(); plan.Seen.Clear(); plan.TreeIndex = 0; plan.Restarts = 0; plan.Stage = 0; }
        private bool PrepareTrainCleanupTree(TrainCleanup plan)
        {
            if (plan.Tree.Count == 0) { plan.Tree.Add(CaptureTrainCleanupNode(plan.Entity)); plan.Seen.Add(plan.Entity); return false; }
            if (plan.TreeIndex >= plan.Tree.Count) return true;
            var node = plan.Tree[plan.TreeIndex]; var entity = node.Entity;
            if (entity == null || entity.IsDestroyed || !ReferenceEquals(entity.GetParentEntity(), node.Parent) || (entity.children == null ? 0 : entity.children.Count) != node.ChildCount)
            { RestartTrainCleanupTree(plan); return false; }
            if (node.ChildCount > MaximumTrainCleanupTree) throw new InvalidOperationException("Train cleanup child limit exceeded");
            if (node.ChildIndex == node.ChildCount) { plan.TreeIndex++; return false; }
            var child = entity.children[node.ChildIndex++]; node.Children.Add(child);
            if (child == null || child.IsDestroyed || !ReferenceEquals(child.GetParentEntity(), entity)) { RestartTrainCleanupTree(plan); return false; }
            var claim = Find(child);
            if (child is BasePlayer player && !player.IsNpc)
            {
                player.GetMounted()?.DismountPlayer(player, true); RequireTrainCleanup(plan); ValidateTrainCleanupItem(plan);
                if (player.isMounted) throw new InvalidOperationException("Train cleanup rider could not dismount");
                if (player.IsDestroyed || player.GetParentEntity() != null && !ReferenceEquals(player.GetParentEntity(), entity)) throw new InvalidOperationException("Train cleanup rider moved to another parent");
                player.SetParent(null, true, true); RequireTrainCleanup(plan); ValidateTrainCleanupItem(plan);
                player.SendNetworkUpdateImmediate(); RequireTrainCleanup(plan); ValidateTrainCleanupItem(plan);
                if (player.IsDestroyed || player.isMounted || player.GetParentEntity() != null) throw new InvalidOperationException("Train cleanup rider did not detach");
                RestartTrainCleanupTree(plan); return false;
            }
            // Keep the exact old loot object and its existing ownership even when an engine
            // parenting trigger picked it up below an unregistered intermediate child.
            if (claim?.Kind == Kind.Corpse || claim?.Kind == Kind.Bag || claim == null && (child is LootableCorpse || child is DroppedItemContainer || child is DroppedItem || child is StorageContainer || child.OwnerID != 0 && child.OwnerID != plan.Token))
            {
                if (claim != null && (!ledger.Entities.TryGetValue(claim.Id, out var current) || !ReferenceEquals(current, claim))) throw new InvalidOperationException("Retained train child claim changed");
                child.SetParent(null, true, true); RequireTrainCleanup(plan); ValidateTrainCleanupItem(plan);
                if (child.IsDestroyed || child.GetParentEntity() != null || !ReferenceEquals(Find(child), claim)) throw new InvalidOperationException("Retained train child did not detach");
                RestartTrainCleanupTree(plan); return false;
            }
            if (claim != null)
            {
                if (claim.EventId != plan.Run.Id) throw new InvalidOperationException("Train cleanup contains another event's child");
                if (!trainCleanupNodes.TryGetValue(claim.Id, out var queued) || !ReferenceEquals(queued.Value, claim)) throw new InvalidOperationException("Train child cleanup index missing");
                if (++plan.Descents > MaximumTrainCleanupTree) throw new InvalidOperationException("Train registered child hierarchy limit or cycle");
                var list = queued.List; list.Remove(queued); list.AddFirst(queued); ResetTrainCleanupItem(plan); return false;
            }
            if (child is BaseCombatEntity && !NativeTrainCleanupSeat(entity, child))
                throw new InvalidOperationException("Unregistered train child has gameplay ownership; retained: " + child.PrefabName);
            if (plan.Tree.Count == MaximumTrainCleanupTree || !plan.Seen.Add(child)) throw new InvalidOperationException("Train cleanup tree limit or cycle");
            plan.Tree.Add(CaptureTrainCleanupNode(child)); return false;
        }
        private static bool NativeTrainCleanupSeat(BaseEntity parent, BaseEntity child) =>
            parent is TrainCar && parent.PrefabName == "assets/content/vehicles/trains/locomotive/locomotive.entity.prefab" &&
            child is BaseVehicleSeat && child.OwnerID == 0 &&
            child.PrefabName == "assets/prefabs/vehicle/seats/locomotivedriver.prefab";
        private bool ValidateTrainCleanupTree(TrainCleanup plan)
        {
            // One final bounded check rejects same-count child replacement before native
            // recursive Kill. At most 128 native objects/127 edges are inspected here.
            foreach (var node in plan.Tree)
            {
                var entity = node.Entity;
                if (entity == null || entity.IsDestroyed || !ReferenceEquals(entity.GetParentEntity(), node.Parent) || (entity.children == null ? 0 : entity.children.Count) != node.ChildCount) return false;
                if (entity.OwnerID != node.Token || entity.PrefabName != node.Prefab || (entity.net == null ? 0 : entity.net.ID.Value) != node.Id) throw new InvalidOperationException("Train child native identity changed");
                if (!ReferenceEquals(Find(entity), node.Claim)) return false;
                if (node.Claim != null && node.Claim.EventId != node.EventId) throw new InvalidOperationException("Train child event identity changed");
                if (entity is BasePlayer player && !player.IsNpc) return false;
                for (int i = 0; i < node.ChildCount; i++) if (!ReferenceEquals(entity.children[i], node.Children[i])) return false;
            }
            return true;
        }
        private void CompleteTrainCleanupItem(TrainCleanup plan)
        {
            RequireTrainCleanup(plan); var c = plan.Claim;
            if (!ledger.Entities.TryGetValue(plan.Id, out var current) || !ReferenceEquals(current, c)) throw new InvalidOperationException("Train cleanup completion claim changed");
            ForgetContainers(plan.Entity); RemoveTrainClaim(plan.Id, c);
            if (live.TryGetValue(plan.Id, out var entity) && ReferenceEquals(entity, plan.Entity)) live.Remove(plan.Id);
            if (!Save() && !plan.Maintaining) throw new System.IO.IOException("Train cleanup item retirement was not durable");
            ResetTrainCleanupItem(plan); plan.Descents = 0;
        }
        private void ContinueTrainCleanup(TrainCleanup plan, bool maintenance = false)
        {
            if (!ReferenceEquals(trainCleanup, plan) || plan.Executing || plan.Failed || unloading && !maintenance) return;
            if (!TrainCleanupWorldMatches(plan) || !ReferenceEquals(instance, this) || !ReferenceEquals(Current, plan.Run)) return;
            if (!maintenance && SaveRestore.IsSaving) { ScheduleTrainCleanup(plan); return; }
            // Waiting must not reserve the work slot needed by the companion's own queue.
            if (plan.MarkersRemoved && !maintenance && !ReferenceEquals(MobileEventCombat, plan.Combat)) { PauseTrainCleanup(plan, new InvalidOperationException("Train cleanup combat component replaced")); return; }
            if (plan.MarkersRemoved && plan.CombatRequested && !plan.CombatComplete && !maintenance)
            {
                object result;
                try { result = plan.Combat?.Call("EventCleanupStatus", plan.Run.Id); }
                catch (Exception ex) { PauseTrainCleanup(plan, ex); return; }
                if (!TrainCleanupWorldMatches(plan) || !ReferenceEquals(Current, plan.Run) || !ReferenceEquals(instance, this)) return;
                if (!(result is int status) || status < 0) { PauseTrainCleanup(plan, new InvalidOperationException("Train combat cleanup failed or unavailable")); return; }
                if (status > 0) { cleanupStatus = "waiting for combat cleanup"; ScheduleTrainCleanup(plan); return; }
                plan.CombatComplete = true;
            }
            if (!maintenance && !RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleTrainCleanup(plan); return; }
            var watch = System.Diagnostics.Stopwatch.StartNew(); plan.Executing = true;
            try
            {
                RequireTrainCleanup(plan); cleanupSteps++;
                // Ended events must disappear from the map even if companion or native
                // entity cleanup later pauses. Each marker uses its own shared work slot.
                if (!plan.MarkersRemoved)
                {
                    if (radiusMarker != null && !ReferenceEquals(radiusMarker, plan.Radius) || nameMarker != null && !ReferenceEquals(nameMarker, plan.Name)) throw new InvalidOperationException("Train cleanup marker replaced");
                    if (plan.Radius != null && !plan.Radius.IsDestroyed)
                    { var marker = plan.Radius; marker.Kill(); RequireTrainCleanup(plan); if (!marker.IsDestroyed) throw new InvalidOperationException("Train radius marker cleanup failed"); if (ReferenceEquals(radiusMarker, marker)) radiusMarker = null; return; }
                    if (plan.Name != null && !plan.Name.IsDestroyed)
                    { var marker = plan.Name; marker.Kill(); RequireTrainCleanup(plan); if (!marker.IsDestroyed) throw new InvalidOperationException("Train name marker cleanup failed"); if (ReferenceEquals(nameMarker, marker)) nameMarker = null; return; }
                    plan.MarkersRemoved = true;
                }
                if (!maintenance && !ReferenceEquals(MobileEventCombat, plan.Combat)) throw new InvalidOperationException("Train cleanup combat component replaced");
                if (TrainCleanupCount(plan.Run.Id) > MaximumTrainCleanupClaims) throw new InvalidOperationException("Train cleanup active claim limit exceeded");
                if (!plan.CombatRequested)
                {
                    if (maintenance) plan.Combat?.Call("EndEvent", plan.Run.Id, true);
                    else if (!(plan.Combat?.Call("QueueEventCleanup", plan.Run.Id, false) is bool accepted && accepted)) throw new InvalidOperationException("Train combat cleanup was not accepted");
                    RequireTrainCleanup(plan); plan.CombatRequested = true; cleanupStatus = "removing current event"; return;
                }
                if (plan.Claim == null && trainCleanupClaims.TryGetValue(plan.Run.Id, out var claims) && claims.First != null)
                {
                    plan.Claim = claims.First.Value; plan.Id = plan.Claim.Id; plan.Entity = Entity(plan.Id); plan.Token = plan.Claim.Token; plan.Prefab = plan.Claim.Prefab;
                    if (ValidateTrainCleanupItem(plan) == null) CompleteTrainCleanupItem(plan);
                    return;
                }
                if (plan.Claim != null)
                {
                    var entity = ValidateTrainCleanupItem(plan);
                    if (entity == null) { CompleteTrainCleanupItem(plan); return; }
                    if (plan.Stage == 0)
                    {
                        // A native container clear can itself be expensive or reenter hooks.
                        // It is its own shared unit, followed by a fresh subtree examination.
                        if (entity is AutoTurret turret) { turret.SetTarget(null); RequireTrainCleanup(plan); ValidateTrainCleanupItem(plan); turret.SetIsOnline(false); RequireTrainCleanup(plan); ValidateTrainCleanupItem(plan); }
                        if (entity is StorageContainer storage) { storage.inventory?.Clear(); RequireTrainCleanup(plan); ValidateTrainCleanupItem(plan); }
                        plan.Stage = 1; return;
                    }
                    if (!PrepareTrainCleanupTree(plan)) return;
                    if (!ValidateTrainCleanupTree(plan)) { RestartTrainCleanupTree(plan); return; }
                    ValidateTrainCleanupItem(plan); entity.Kill(); RequireTrainCleanup(plan);
                    if (!entity.IsDestroyed) throw new InvalidOperationException("Train native cleanup Kill did not complete");
                    CompleteTrainCleanupItem(plan); return;
                }
                if (radiusMarker != null || nameMarker != null) throw new InvalidOperationException("Train cleanup marker appeared after terminal removal; retained");
                double next = ledger.NextSpawn; string tier = ledger.NextTier; bool announced = ledger.Announced;
                plan.Run.CleanupPending = false; Schedule();
                if (!Save())
                {
                    if (ReferenceEquals(Current, plan.Run) && TrainCleanupWorldMatches(plan))
                    { plan.Run.CleanupPending = true; ledger.NextSpawn = next; ledger.NextTier = tier; ledger.Announced = announced; }
                    throw new System.IO.IOException("Train cleanup completion was not durable");
                }
                trainCleanup = null; cleaning = false; cleanupStatus = "complete";
                if (!maintenance) PrintToChat(PlayerEndMessage(ledger.LastEndReason));
            }
            catch (Exception ex) { PauseTrainCleanup(plan, ex); }
            finally
            {
                plan.Executing = false; maximumCleanupMilliseconds = Math.Max(maximumCleanupMilliseconds, watch.Elapsed.TotalMilliseconds);
                if (unloading && plan.MaintenanceRequested && !cleanupDraining && ReferenceEquals(instance, this)) { DrainTrainCleanup(); FinalizeTrainUnload(); }
                else if (!maintenance && ReferenceEquals(trainCleanup, plan)) ScheduleTrainCleanup(plan);
            }
        }
        private void DrainTrainCleanup()
        {
            var plan = trainCleanup; if (plan == null || cleanupDraining) return;
            if (plan.Executing) { plan.MaintenanceRequested = true; return; }
            if (!TrainCleanupWorldMatches(plan) || !ReferenceEquals(Current, plan.Run) || !ReferenceEquals(instance, this)) return;
            cleanupDraining = true; plan.Maintaining = true; plan.Failed = false;
            try
            {
                // Maintenance retains the existing synchronous exception: remove hostile objects
                // before protection hooks disappear. Do not wait on a stopped companion queue.
                if (plan.CombatRequested)
                {
                    plan.Executing = true;
                    try { plan.Combat?.Call("EndEvent", plan.Run.Id, true); }
                    finally { plan.Executing = false; }
                    if (!TrainCleanupWorldMatches(plan) || !ReferenceEquals(Current, plan.Run) || !ReferenceEquals(instance, this)) return;
                }
                int work = 0;
                while (ReferenceEquals(trainCleanup, plan) && !plan.Failed && ReferenceEquals(Current, plan.Run) && ReferenceEquals(instance, this) && TrainCleanupWorldMatches(plan))
                {
                    if (++work > MaximumTrainCleanupClaims * (MaximumTrainCleanupTree * 3 + 8) + 4096)
                    { PauseTrainCleanup(plan, new InvalidOperationException("Train maintenance cleanup work limit exceeded")); return; }
                    ContinueTrainCleanup(plan, true);
                }
            }
            catch (Exception ex) { PauseTrainCleanup(plan, ex); }
            finally { cleanupDraining = false; }
        }
        // END TRAIN CLEANUP WORK
        private void Unload()
        {
            if (unloadFinalizing) return;
            unloading = true;
            if (!TrainDeploymentWorldSafeToEnd() || trainCleanup != null && !TrainCleanupWorldMatches(trainCleanup)) { if (ReferenceEquals(instance, this)) { harmony?.UnpatchAll(PatchId); instance = null; } return; }
            CancelTrainDeployment();
            Finish("装甲列车插件维护：本场撤离，未取活动物资清除", true);
            if (trainCleanup?.Executing == true) { trainCleanup.MaintenanceRequested = true; return; }
            DrainTrainCleanup(); FinalizeTrainUnload();
        }
        private void FinalizeTrainUnload()
        {
            if (unloadFinalizing || !ReferenceEquals(instance, this)) return;
            unloadFinalizing = true;
            containerOwners.Clear(); entityContainers.Clear();
            cleaning = true;
            try
            {
                if (trainCleanup != null && !TrainCleanupWorldMatches(trainCleanup)) return;
                var context = trainCleanup ?? CaptureTrainCleanup();
                Action validate = () => { if (!ReferenceEquals(instance, this) || context != null && (!TrainCleanupWorldMatches(context) || !ReferenceEquals(Current, context.Run))) throw new InvalidOperationException("Train maintenance context changed"); };
                RemoveMarkers(validate);
                if (ledger != null) foreach (var eventId in TrainMaintenanceEvents()) { MobileEventCombat?.Call("EndEvent", eventId, true); validate(); }
                // Owner-approved existing maintenance policy removes remaining NPC corpse loot.
                if (ledger != null) foreach (var c in trainBodies.Select(id => ledger.Entities.TryGetValue(id, out var claim) ? claim : null).Where(c => c != null && (c.Kind == Kind.Corpse || c.Kind == Kind.Bag)).ToArray())
                {
                    validate(); var e = Entity(c.Id); if (e == null || Find(e) != c) continue;
                    if (e is LootableCorpse corpse) { corpse.blockBagDrop = true; if (corpse.containers != null) foreach (var container in corpse.containers) { container?.Clear(); validate(); } }
                    if (e is DroppedItemContainer bag) { bag.inventory?.Clear(); validate(); }
                    if (!ReferenceEquals(Find(e), c)) throw new InvalidOperationException("Train maintenance body identity changed");
                    e.Kill(); validate(); RemoveTrainClaim(c.Id, c); if (!ledger.Entities.ContainsKey(c.Id)) live.Remove(c.Id);
                }
                CheckpointTrain(true);
            }
            catch (Exception ex) { PrintError("Train maintenance cleanup retained unfinished ownership: " + ex.Message); }
            finally
            {
                cleaning = false; if (ReferenceEquals(instance, this)) harmony?.UnpatchAll(PatchId); trainEventClaims.Clear(); trainBodies.Clear(); trainCleanupClaims.Clear(); trainCleanupNodes.Clear();
                if (ReferenceEquals(instance, this)) instance = null;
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
    }
}
