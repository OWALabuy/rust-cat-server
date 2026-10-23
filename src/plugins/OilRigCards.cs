using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Oil Rig Cards", "OWALabuy", "0.2.1")]
    [Description("Explicit-source, at-most-once card overlays for PVE events. Disabled by default.")]
    public class OilRigCards : RustPlugin
    {
        [PluginReference] private Plugin BetterLoot, HeliChallenge, TankChallenge, DomeEvent, MobileEventCombat;
        private const string DataFile = "OilRigCards/ledger";
        private const string TestPermission = "oilrigcards.test";
        private Settings settings;
        private Ledger ledger;
        private RecordJournal cardJournal;
        private string LedgerPath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, DataFile + ".json");
        private string map;
        private bool ready;
        private readonly Dictionary<LootContainer, string> observedNative = new Dictionary<LootContainer, string>();
        private readonly HashSet<LootContainer> queuedNative = new HashSet<LootContainer>();
        private static readonly FieldInfo MapMonuments = typeof(TerrainPath).GetField("Monuments", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo SpawnInstanceEntity = typeof(SpawnPointInstance).GetField("Entity", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpawnInstanceUser = typeof(SpawnPointInstance).GetField("parentSpawnPointUser", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpawnInstancePoint = typeof(SpawnPointInstance).GetField("parentSpawnPoint", BindingFlags.Instance | BindingFlags.NonPublic);
        private readonly Dictionary<LootContainer, Record> pending = new Dictionary<LootContainer, Record>();
        private readonly Dictionary<LootContainer, Record> live = new Dictionary<LootContainer, Record>();

        private sealed class Settings
        {
            public bool Enabled = false;
            public bool EnableNativeAdapter = false;
            public bool EnableBossAdapter = false;
            public bool EnableTestCommand = false;
            // Reserved LOCAL identity tokens, NOT Workshop skins or a promise of custom artwork.
            public Dictionary<string, ulong> Skins = new Dictionary<string, ulong>
            {
                ["easy"] = 910260901UL, ["medium"] = 910260902UL,
                ["hard"] = 910260903UL, ["elite"] = 910260904UL
            };
        }
        private sealed class Ledger
        {
            public int Version = 1;
            public string Map;
            public long Sequence;
            public Dictionary<string, Record> Records = new Dictionary<string, Record>();
        }
        private sealed class Record
        {
            public string Key;
            public string Fingerprint;
            public string Source;
            public string Difficulty;
            public string EventId;
            public double Roll;
            public string State = "reserved"; // reserved -> committed (durable before item mutation) -> delivered/miss/full
            public string ItemUid;
            public Record Previous;
        }

        protected override void LoadDefaultConfig() { settings = new Settings(); Config.WriteObject(settings, true); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try { settings = Config.ReadObject<Settings>(); }
            catch (Exception ex) { PrintError("Invalid configuration; disabled: " + ex.Message); settings = new Settings(); }
        }
        private void Init() { permission.RegisterPermission(TestPermission, this); }
        private void OnServerInitialized()
        {
            try
            {
                if (!ValidCardSkins())
                    throw new InvalidOperationException("Exactly four distinct nonzero skin identities required.");
                if (SaveRestore.SaveCreatedTime == default(DateTime)) throw new InvalidOperationException("Save identity unavailable.");
                map = SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + ":" + World.Seed + ":" + World.Size;
                ledger = System.IO.File.Exists(LedgerPath)
                    ? Newtonsoft.Json.JsonConvert.DeserializeObject<Ledger>(System.IO.File.ReadAllText(LedgerPath)) : new Ledger { Map = map };
                if (ledger == null || ledger.Version != 1 || ledger.Sequence < 0 || ledger.Records == null) throw new InvalidOperationException("Unsupported/corrupt ledger.");
                ValidateCardLedger();
                cardJournal = new RecordJournal(System.IO.Path.Combine(Interface.Oxide.DataDirectory, "OilRigCards/ledger.journal"), ledger.Map, ledger.Sequence, (key, value) =>
                {
                    var record = value.ToObject<Record>();
                    if (record == null || record.Key != key || string.IsNullOrEmpty(record.Fingerprint) ||
                        record.Roll < 0 || record.Roll > 1 || double.IsNaN(record.Roll) ||
                        !(record.State == "reserved" || record.State == "committed" || record.State == "delivered" || record.State == "miss" || record.State == "full" || record.State == "cancelled")) throw new InvalidOperationException("Invalid card delta.");
                    ledger.Records[key] = record;
                });
                // Keep old-map data on disk for inspection; never resolve its net IDs on the new map.
                if (ledger.Map != map)
                {
                    ledger.Sequence = cardJournal.Sequence;
                    Interface.Oxide.DataFileSystem.WriteObject(DataFile + "-previous-map", ledger);
                    ledger = new Ledger { Map = map };
                    cardJournal = new RecordJournal(System.IO.Path.Combine(Interface.Oxide.DataDirectory, "OilRigCards/ledger.journal"), map, 0, (key, value) => { throw new InvalidOperationException("Unexpected new-map delta."); });
                }
                Save(true);
                ready = true;
                if (Enabled)
                {
                    foreach (var entry in observedNative.ToArray()) QueueNativeOverlay(entry.Key, entry.Value);
                    // One startup-only, type-limited query. No server-wide entity or per-tick scan.
                    if (settings.EnableNativeAdapter)
                        foreach (var crate in UnityEngine.Object.FindObjectsByType<LootContainer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                            if (CandidateSource(crate) is string source && HasMapSpawnLink(crate)) QueueNativeOverlay(crate, source);
                    observedNative.Clear();
                }
            }
            catch (Exception ex) { ready = false; PrintError("Card operations locked for review: " + ex.Message); }
        }
        private void ValidateCardLedger()
        {
            if (string.IsNullOrEmpty(ledger.Map)) throw new InvalidOperationException("Invalid card world identity.");
            foreach (var entry in ledger.Records)
            {
                var record = entry.Value;
                if (record == null || record.Key != entry.Key || string.IsNullOrEmpty(record.Fingerprint) || record.Roll < 0 || record.Roll > 1 || double.IsNaN(record.Roll) ||
                    !(record.State == "reserved" || record.State == "committed" || record.State == "delivered" || record.State == "miss" || record.State == "full" || record.State == "cancelled"))
                    throw new InvalidOperationException("Invalid card receipt.");
            }
        }
        private void Save(bool force = false)
        {
            if (cardJournal == null) return;
            cardJournal.Checkpoint(sequence =>
            {
                ledger.Sequence = sequence;
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LedgerPath));
                string temporary = LedgerPath + ".new";
                using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None))
                using (var writer = new System.IO.StreamWriter(stream))
                { writer.Write(Newtonsoft.Json.JsonConvert.SerializeObject(ledger)); writer.Flush(); stream.Flush(true); }
                if (System.IO.File.Exists(LedgerPath)) System.IO.File.Replace(temporary, LedgerPath, null); else System.IO.File.Move(temporary, LedgerPath);
            }, force);
        }
        private bool PersistRecord(Record record)
        {
            try { cardJournal.Append(record.Key, record); return true; }
            catch (Exception ex) { ready = false; PrintError("Ledger write failed; locked: " + ex.Message); return false; }
        }
        private void OnServerSave()
        {
            if (!ready || cardJournal == null || cardJournal.Bytes < 4L * 1024 * 1024) return;
            try { Save(); } catch (Exception ex) { ready = false; PrintError("Card checkpoint failed; locked: " + ex.Message); }
        }
        private bool Enabled => ready && settings.Enabled;
        private bool IsReady() => Enabled;
        private static Dictionary<string, object> Result(bool ok, string error = null)
        {
            return new Dictionary<string, object> { ["ok"] = ok, ["error"] = error ?? "" };
        }
        private static string Key(LootContainer crate) => crate?.net == null || crate.net.ID.Value == 0 ? null : crate.net.ID.Value.ToString(CultureInfo.InvariantCulture);
        private static string Fingerprint(LootContainer crate)
        {
            var p = crate.transform.position;
            return crate.PrefabName + "|" + crate.inventory?.uid.ToString() + "|" +
                p.x.ToString("R", CultureInfo.InvariantCulture) + "," + p.y.ToString("R", CultureInfo.InvariantCulture) + "," + p.z.ToString("R", CultureInfo.InvariantCulture);
        }
        // World position can settle after Spawn. The live object reference and immutable
        // prefab/container identity prove this lifecycle; keep recorded position for diagnostics.
        private static bool MatchesFingerprint(string fingerprint, LootContainer crate)
        {
            if (fingerprint == null || crate == null || crate.inventory == null) return false;
            var identity = crate.PrefabName + "|" + crate.inventory.uid.ToString() + "|";
            return fingerprint.StartsWith(identity, StringComparison.Ordinal);
        }
        private static string CandidateSource(LootContainer crate)
        {
            if (crate == null || crate.IsDestroyed) return null;
            switch (crate.PrefabName)
            {
                case "assets/bundled/prefabs/radtown/crate_normal.prefab":
                case "assets/bundled/prefabs/radtown/underwater_labs/crate_normal.prefab": return "wild_military";
                case "assets/bundled/prefabs/radtown/crate_elite.prefab":
                case "assets/bundled/prefabs/radtown/underwater_labs/crate_elite.prefab": return "wild_elite";
                case "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab":
                case "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_oilrig.prefab":
                case "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_ghostship.prefab": return "wild_locked";
                default: return null;
            }
        }
        private static bool IsNativeBirthMethod(MethodBase method)
        {
            if (method == null) return false;
            var type = method.DeclaringType;
            return (type == typeof(SpawnGroup) && method.Name == "Spawn") ||
                (type == typeof(SpawnHandler) && (method.Name == "Spawn" || method.Name == "SpawnPopulationBase.ISpawnHandler.TrySpawn")) ||
                (type == typeof(CargoShip) && method.Name == "SpawnCrate") ||
                (type == typeof(CH47HelicopterAIController) && method.Name == "DropCrate") ||
                (type == typeof(SaveRestore) && method.Name == "SpawnMapEntities");
        }
        private static bool HasNativeBirthChain(string bossSource = null)
        {
            bool found = false;
            foreach (var frame in new System.Diagnostics.StackTrace(false).GetFrames())
            {
                var method = frame.GetMethod();
                // Current CopyPaste/RaidableBases use direct CreateEntity; also reject plugin-invoked native spawning.
                for (var owner = method?.DeclaringType; owner != null; owner = owner.DeclaringType)
                    if (owner != typeof(OilRigCards) && owner != typeof(RustPlugin) && typeof(RustPlugin).IsAssignableFrom(owner)) return false;
                if (bossSource == null ? IsNativeBirthMethod(method) :
                    method?.Name == "OnDied" && method.DeclaringType == (bossSource == "boss_heli" ? typeof(PatrolHelicopter) : typeof(BradleyAPC))) found = true;
            }
            return found;
        }
        private static bool HasMapSpawnLink(LootContainer crate)
        {
            if (SpawnInstanceEntity == null || SpawnInstanceUser == null || SpawnInstancePoint == null || TerrainMeta.Path == null || MapMonuments == null) return false;
            var monuments = MapMonuments.GetValue(TerrainMeta.Path) as IEnumerable<MonumentInfo>;
            if (monuments == null) return false;
            var instance = crate.GetComponent<SpawnPointInstance>();
            if (instance == null || !ReferenceEquals(SpawnInstanceEntity.GetValue(instance), crate)) return false;
            var group = SpawnInstanceUser.GetValue(instance) as SpawnGroup;
            var point = SpawnInstancePoint.GetValue(instance) as BaseSpawnPoint;
            // A complete live bidirectional link to a group below an actual map monument, not merely a prefab name.
            return group != null && point != null && group.Monument != null && monuments.Contains(group.Monument) &&
                group.transform.IsChildOf(group.Monument.transform) && point.transform.IsChildOf(group.transform) && group.SpawnInstances.Contains(instance);
        }
        private void QueueNativeOverlay(LootContainer crate, string source)
        {
            if (!Enabled || !SourceAdapterEnabled(source) || crate == null || crate.IsDestroyed || pending.ContainsKey(crate) || live.ContainsKey(crate)) return;
            var key = Key(crate);
            if (key == null || ledger.Records.ContainsKey(key) || !queuedNative.Add(crate)) return;
            // The observed birth hook runs inside Spawn. BetterLoot fills synchronously in OnLootSpawn;
            // defer until all creation/loot hooks return, then recheck event registration priority.
            NextTick(() => FinishNativeOverlay(crate, source, 0));
        }
        private bool OrdinaryLootReady()
        {
            if (BetterLoot == null) return true; // Vanilla-only servers have no deferred BetterLoot refill.
            if (!BetterLoot.IsLoaded) return false;
            var initialized = BetterLoot.GetType().GetField("Initialized", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return initialized != null && initialized.GetValue(null) is bool value && value;
        }
        private void FinishNativeOverlay(LootContainer crate, string source, int attempts)
        {
            if (!Enabled || !SourceAdapterEnabled(source) || crate == null || crate.IsDestroyed || pending.ContainsKey(crate) || live.ContainsKey(crate) ||
                Key(crate) == null || ledger.Records.ContainsKey(Key(crate)))
            {
                queuedNative.Remove(crate); observedNative.Remove(crate); return;
            }
            // Current BetterLoot.UpdateInternals has its own deferred full-container refill. Observe its
            // actual readiness flag; an unavailable/changed API does not justify guessing that loot is ready.
            if (!OrdinaryLootReady())
            {
                if (attempts < 60) timer.Once(.5f, () => FinishNativeOverlay(crate, source, attempts + 1));
                else
                {
                    queuedNative.Remove(crate); observedNative.Remove(crate);
                    PrintWarning("Native card overlay skipped: BetterLoot readiness not confirmed after 30 seconds for " + Key(crate));
                }
                return;
            }
            queuedNative.Remove(crate); observedNative.Remove(crate);
            var registration = (Dictionary<string, object>)(IsBoss(source) ? Reserve(crate, null, source, null) : RegisterNativeCrate(crate, source));
            if (!(bool)registration["ok"]) return;
            var result = (Dictionary<string, object>)FinalizeEventCrate(crate);
            if (!(bool)result["ok"]) PrintWarning("Native overlay failed for " + Key(crate) + ": " + result["error"]);
        }
        private static Dictionary<string, object> Finalized(Record record)
        {
            var result = Result(true, record.State == "full" ? "container_full_no_retry" : null);
            result["committed"] = true;
            result["outcome"] = record.State == "full" ? "terminal_no_card" : record.State;
            return result;
        }
        private bool OtherRewardScope()
        {
            foreach (var plugin in new[] { HeliChallenge, TankChallenge, DomeEvent, MobileEventCombat })
            {
                if (plugin == null || !plugin.IsLoaded) continue;
                try { if (plugin.Call("IsSpawningRewards") is bool active && active) return true; }
                catch (Exception ex) { PrintWarning("Boss provenance unavailable: " + ex.Message); return true; }
            }
            return false;
        }
        private static bool IsBoss(string source) => source == "boss_heli" || source == "boss_tank";
        private bool SourceAdapterEnabled(string source) => IsBoss(source) ? settings.EnableBossAdapter : settings.EnableNativeAdapter;
        private static string BossSource(LootContainer crate)
        {
            switch (crate?.PrefabName)
            {
                case "assets/prefabs/npc/patrol helicopter/heli_crate.prefab": return "boss_heli";
                case "assets/prefabs/npc/m2bradley/bradley_crate.prefab": return "boss_tank";
                default: return null;
            }
        }
        // Trusted challenge adapters call only after their ordinary reward fill, never for test/event boxes.
        private object ApplyBossCard(LootContainer crate, string source)
        {
            if (!Enabled || !settings.EnableBossAdapter) return Result(false, "boss_adapter_disabled");
            if (!IsBoss(source) || BossSource(crate) != source) return Result(false, "invalid_boss_source");
            var registration = (Dictionary<string, object>)Reserve(crate, null, source, null);
            return (bool)registration["ok"] ? FinalizeEventCrate(crate) : registration;
        }
        private static bool IsNative(string source) => source == "wild_military" || source == "wild_elite" || source == "wild_locked";
        private static string OutputTier(string source, string difficulty)
        {
            if (source == "wild_military") return "easy";
            if (IsBoss(source) || source == "wild_elite" || source == "wild_locked" || source == "dome") return "medium";
            if (source != "oilrig") return null;
            switch (difficulty) { case "easy": return "medium"; case "medium": return "hard"; case "hard": case "elite": return "elite"; default: return null; }
        }
        private static bool Wins(Record record) => record.Roll < (record.Source == "oilrig" ? .20 : record.Source == "boss_tank" ? .07 : .10);
        private bool ValidCardSkins() => settings?.Skins != null && settings.Skins.Count == 4 &&
            new[] { "easy", "medium", "hard", "elite" }.All(t => settings.Skins.ContainsKey(t) && settings.Skins[t] != 0) && settings.Skins.Values.Distinct().Count() == 4;
        private Dictionary<string, ulong> GetCardSkins() => ValidCardSkins() ? new Dictionary<string, ulong>(settings.Skins) : null;
        private string IdentifyCard(Item item)
        {
            if (!ValidCardSkins() || item?.info?.shortname != "keycard_red") return null;
            foreach (var pair in settings.Skins) if (item.skin == pair.Value) return pair.Key;
            return null;
        }
        private Item CreateCard(string tier)
        {
            if (!Enabled || tier == null || !settings.Skins.ContainsKey(tier)) return null;
            var item = ItemManager.CreateByName("keycard_red", 1, settings.Skins[tier]);
            if (item != null) { item.name = "油井活动卡 · " + TierName(tier); item.MarkDirty(); }
            return item;
        }
        private static string TierName(string tier)
        {
            switch (tier) { case "easy": return "简单"; case "medium": return "中等"; case "hard": return "困难"; case "elite": return "精英"; default: return tier; }
        }
        // A source adapter must prove native creation. No prefab/position-only automatic inference.
        private object RegisterNativeCrate(LootContainer crate, string source)
        {
            if (!Enabled || !settings.EnableNativeAdapter) return Result(false, "native_adapter_disabled");
            if (!IsNative(source)) return Result(false, "invalid_native_source");
            return Reserve(crate, null, source, null);
        }
        // Call before Spawn for new event boxes. No global creation scope: object identity is exact.
        private object RegisterEventCrate(LootContainer crate, string eventId, string source, string difficulty)
        {
            if (!Enabled) return Result(false, "disabled");
            if (string.IsNullOrWhiteSpace(eventId) || eventId.Length > 128 || (source != "oilrig" && source != "dome") || OutputTier(source, difficulty) == null)
                return Result(false, "invalid_event_source");
            return Reserve(crate, eventId, source, difficulty);
        }
        private object Reserve(LootContainer crate, string eventId, string source, string difficulty)
        {
            if (crate == null || crate.IsDestroyed) return Result(false, "invalid_crate");
            Record record;
            if (pending.TryGetValue(crate, out record)) return record.State != "cancelled" && Same(record, eventId, source, difficulty) ? Result(true) : Result(false, "already_reserved");
            var key = Key(crate);
            if (key != null && ledger.Records.TryGetValue(key, out record))
            {
                Record bound;
                // Records from a previous plugin/process instance are tombstones, not entity provenance.
                if (!live.TryGetValue(crate, out bound) || !ReferenceEquals(bound, record) || !MatchesFingerprint(record.Fingerprint, crate))
                    return Result(false, "unverified_lifecycle");
                if (Same(record, eventId, source, difficulty)) return Result(true);
                if (source != "oilrig" || record.Source != "wild_locked" || record.State == "reserved" || record.State == "committed" || record.Previous != null)
                    return Result(false, "source_conflict");
                if (!CanRemovePrevious(crate, record)) return Result(false, "prior_card_missing_or_changed");
                var replacement = new Record { Key = key, Fingerprint = record.Fingerprint, Source = source, Difficulty = difficulty, EventId = eventId, Roll = record.Roll, Previous = record };
                ledger.Records[key] = replacement;
                live[crate] = replacement;
                if (!PersistRecord(replacement)) return Result(false, "write_failed");
                return Result(true);
            }
            record = new Record { Source = source, Difficulty = difficulty, EventId = eventId, Roll = UnityEngine.Random.value };
            if (key == null) { pending[crate] = record; return Result(true); }
            return Bind(crate, record);
        }
        private static bool Same(Record record, string eventId, string source, string difficulty) => record.EventId == eventId && record.Source == source && record.Difficulty == difficulty;
        private object Bind(LootContainer crate, Record record)
        {
            var key = Key(crate);
            if (key == null || crate.inventory == null) return Result(false, "crate_not_spawned");
            if (ledger.Records.ContainsKey(key)) return Result(false, "entity_id_already_recorded");
            record.Key = key; record.Fingerprint = Fingerprint(crate);
            ledger.Records.Add(key, record); live[crate] = record; pending.Remove(crate);
            return PersistRecord(record) ? Result(true) : Result(false, "write_failed");
        }
        private bool CanRemovePrevious(LootContainer crate, Record previous)
        {
            if (previous.State == "committed") return false;
            if (previous.State != "delivered") return true;
            var item = crate.inventory?.itemList.FirstOrDefault(i => i.uid.ToString() == previous.ItemUid);
            return item != null && item.amount == 1 && IdentifyCard(item) == OutputTier(previous.Source, previous.Difficulty);
        }
        // Caller invokes AFTER ordinary loot population has completed. Never clears/refills ordinary rewards.
        private object FinalizeEventCrate(LootContainer crate)
        {
            if (!Enabled) return Result(false, "disabled");
            if (crate == null || crate.IsDestroyed || crate.inventory == null) return Result(false, "invalid_crate");
            Record record;
            if (pending.TryGetValue(crate, out record))
            {
                var bound = (Dictionary<string, object>)Bind(crate, record);
                if (!(bool)bound["ok"]) return bound;
            }
            if (!live.TryGetValue(crate, out record) || !MatchesFingerprint(record.Fingerprint, crate)) return Result(false, "unverified_lifecycle");
            if (record.State != "reserved") return record.State == "committed" ? Result(false, "interrupted_requires_review") : record.State == "cancelled" ? Result(false, "cancelled") : Finalized(record);
            if (record.Previous != null && !CanRemovePrevious(crate, record.Previous)) return Result(false, "prior_card_missing_or_changed");
            // Durable intent precedes removal and insertion: interruption never retries or refunds automatically.
            record.State = "committed";
            if (!PersistRecord(record)) return Result(false, "write_failed");
            if (record.Previous?.State == "delivered")
            {
                var previousItem = crate.inventory.itemList.First(i => i.uid.ToString() == record.Previous.ItemUid);
                previousItem.RemoveFromContainer(); previousItem.Remove();
            }
            if (!Wins(record)) { record.State = "miss"; return PersistRecord(record) ? Finalized(record) : Result(false, "write_failed"); }
            var item = CreateCard(OutputTier(record.Source, record.Difficulty));
            if (item == null) return Result(false, "creation_failed_requires_review");
            // Do not stack: conversion can subsequently target exactly this UID and exactly one card.
            record.ItemUid = item.uid.ToString();
            if (!PersistRecord(record)) { item.Remove(); return Result(false, "write_failed"); }
            // BetterLoot intentionally shrinks capacity to the ordinary item count. Reserve exactly
            // one additional empty slot for this overlay, never remove or replace ordinary loot.
            if (crate.inventory.itemList.Count == crate.inventory.capacity && crate.inventory.capacity < 48)
            {
                crate.inventory.capacity++;
                crate.inventory.MarkDirty();
            }
            if (!item.MoveToContainer(crate.inventory, -1, false))
            {
                item.Remove(); record.State = "full";
                if (!PersistRecord(record)) return Result(false, "write_failed");
                PrintWarning("Card overlay committed without delivery: full container " + record.Key + ". Ordinary loot kept; event may unlock, no retry.");
                return Finalized(record);
            }
            record.State = "delivered";
            return PersistRecord(record) ? Finalized(record) : Result(false, "write_failed");
        }
        private object CancelEventCrate(LootContainer crate, string eventId)
        {
            if (!Enabled || crate == null) return Result(false, "disabled_or_invalid");
            Record record;
            if (pending.TryGetValue(crate, out record))
            {
                if (record.EventId != eventId) return Result(false, "event_mismatch");
                record.State = "cancelled"; record.EventId = null; return Result(true);
            }
            if (!live.TryGetValue(crate, out record) || record.EventId != eventId) return Result(false, "event_mismatch_or_unverified");
            if (record.State != "reserved") return Result(false, "already_committed");
            if (record.Previous != null) { ledger.Records[record.Key] = record.Previous; live[crate] = record.Previous; }
            else { record.State = "cancelled"; record.EventId = null; }
            return PersistRecord(ledger.Records[record.Key]) ? Result(true) : Result(false, "write_failed");
        }
        private object ReleaseEventCrate(LootContainer crate, string eventId)
        {
            if (!Enabled || crate == null) return Result(false, "disabled_or_invalid");
            Record record;
            if (pending.ContainsKey(crate)) return CancelEventCrate(crate, eventId);
            if (!live.TryGetValue(crate, out record) || record.EventId != eventId) return Result(false, "event_mismatch_or_unverified");
            if (record.State == "reserved") return CancelEventCrate(crate, eventId);
            // Retain source, result, UID, and event ID as tombstone for idempotency. Release live object reference only.
            live.Remove(crate); return Result(true);
        }
        private void OnEntitySpawned(LootContainer crate)
        {
            Record record;
            if (crate == null) return;
            if (pending.TryGetValue(crate, out record))
            {
                if (Enabled && crate.inventory != null) Bind(crate, record);
                return;
            }
            if (settings == null || !settings.Enabled || live.ContainsKey(crate)) return;
            var boss = BossSource(crate);
            if (boss != null)
            {
                // Native OnDied only. Plugin-owned challenges explicitly call ApplyBossCard after filling.
                // Dome/mobile/test reward chains are not accepted merely because their prefab matches.
                if (settings.EnableBossAdapter && !OtherRewardScope() && HasNativeBirthChain(boss))
                {
                    if (!ready) observedNative[crate] = boss;
                    else QueueNativeOverlay(crate, boss);
                }
                return;
            }
            if (!settings.EnableNativeAdapter) return;
            var source = CandidateSource(crate);
            if (source == null || (ready && Key(crate) != null && ledger.Records.ContainsKey(Key(crate)))) return;
            if (!HasNativeBirthChain()) return;
            if (!ready) observedNative[crate] = source;
            else QueueNativeOverlay(crate, source);
        }
        private void OnEntityKill(LootContainer crate) { if (crate != null) { pending.Remove(crate); live.Remove(crate); observedNative.Remove(crate); queuedNative.Remove(crate); } }
        private void Unload()
        {
            if (ready) try { Save(); } catch (Exception ex) { ready = false; PrintError("Card checkpoint failed; locked: " + ex.Message); }
            ready = false; pending.Clear(); live.Clear(); observedNative.Clear(); queuedNative.Clear();
        }
        [ChatCommand("oilrigcard.test")]
        private void TestCard(BasePlayer player, string command, string[] args)
        {
            if (player == null || !permission.UserHasPermission(player.UserIDString, TestPermission)) return;
            if (!Enabled || !settings.EnableTestCommand) { SendReply(player, "测试发卡未启用。"); return; }
            if (args.Length != 1) { SendReply(player, "用法 /oilrigcard.test easy|medium|hard|elite；仅限隔离测试服。"); return; }
            var item = CreateCard(args[0]);
            if (item == null) { SendReply(player, "档次无效。"); return; }
            if (!item.MoveToContainer(player.inventory.containerMain, -1, false)) { item.Remove(); SendReply(player, "背包已满，未发卡。"); return; }
            SendReply(player, "测试卡已放入背包；测试产物不得进入正式经济。");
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
    }
}
