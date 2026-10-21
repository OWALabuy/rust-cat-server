using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;

namespace Oxide.Plugins
{
    [Info("MobileEventRewards", "Rust PVE", "0.2.0")]
    [Description("At-most-once completion rewards for the independently implemented mobile PVE events.")]
    public class MobileEventRewards : RustPlugin
    {
        [PluginReference] private Plugin OilRigCards, HeliChallenge;
        private const string DataFile = "MobileEventRewards/ledger";
        private Ledger ledger;
        private bool ready, granting, storageFailed;
        private RecordJournal rewardJournal;
        private readonly Dictionary<ulong, string> rewardBindings = new Dictionary<ulong, string>();
        private readonly Dictionary<Item, ItemContainer> insertion = new Dictionary<Item, ItemContainer>();
        private readonly HashSet<string> unresolvedReported = new HashSet<string>();

        // BEGIN MOBILE REWARD RULES
        private sealed class RewardRule
        {
            public string Output;
            public int MainBoxes;
            public double Card, Signal;
        }
        private static RewardRule Rule(string tier)
        {
            switch (tier)
            {
                case "normal": return new RewardRule { Output = "easy", MainBoxes = 2, Card = .20, Signal = .05 };
                case "elite": return new RewardRule { Output = "medium", MainBoxes = 3, Card = .25, Signal = .08 };
                case "heavy": return new RewardRule { Output = "hard", MainBoxes = 4, Card = .30, Signal = .10 };
                case "hell": return new RewardRule { Output = "elite", MainBoxes = 6, Card = .35, Signal = .12 };
                default: return null;
            }
        }
        private sealed class Receipt
        {
            public string Tier, State = "planned";
            public bool Card, Signal;
            public List<ulong> Boxes = new List<ulong>();
            public List<string> Items = new List<string>();
        }
        private static bool Same(Receipt receipt, string tier, IEnumerable<ulong> boxes)
            => receipt != null && receipt.Tier == tier && receipt.Boxes.SequenceEqual(boxes.OrderBy(x => x));
        private static Receipt Plan(string tier, IEnumerable<ulong> boxes, double cardRoll, double signalRoll)
        {
            var rule = Rule(tier);
            if (rule == null || double.IsNaN(cardRoll) || double.IsNaN(signalRoll) ||
                cardRoll < 0 || cardRoll >= 1 || signalRoll < 0 || signalRoll >= 1) return null;
            var ids = boxes.OrderBy(x => x).ToList();
            if (ids.Count != rule.MainBoxes || ids.Contains(0) || ids.Distinct().Count() != ids.Count) return null;
            return new Receipt { Tier = tier, Boxes = ids, Card = cardRoll < rule.Card, Signal = signalRoll < rule.Signal };
        }
        // END MOBILE REWARD RULES

        private sealed class Ledger
        {
            public int Version = 1;
            public long Sequence;
            public string Map;
            public Dictionary<string, Receipt> Events = new Dictionary<string, Receipt>();
        }
        private void ValidateRewardLedger()
        {
            if (ledger == null || ledger.Version != 1 || ledger.Sequence < 0 || string.IsNullOrEmpty(ledger.Map) || ledger.Events == null) throw new Exception("Invalid receipt ledger");
            foreach (var pair in ledger.Events)
            {
                var receipt = pair.Value;
                var rule = receipt == null ? null : Rule(receipt.Tier);
                if (string.IsNullOrWhiteSpace(pair.Key) || rule == null || receipt.Boxes == null || receipt.Items == null ||
                    receipt.Boxes.Count != rule.MainBoxes || receipt.Boxes.Contains(0) || receipt.Boxes.Distinct().Count() != receipt.Boxes.Count ||
                    !new[] { "planned", "committed", "delivered", "failed" }.Contains(receipt.State))
                    throw new Exception("Invalid completion receipt; preserve ledger for review");
            }
        }
        private void RebuildRewardBindings()
        {
            rewardBindings.Clear();
            foreach (var pair in ledger.Events)
                foreach (ulong box in pair.Value.Boxes)
                {
                    if (rewardBindings.ContainsKey(box)) throw new Exception("Duplicate main crate binding; preserve ledger for review");
                    rewardBindings.Add(box, pair.Key);
                }
        }
        private void WriteRewardSnapshot(string name, Ledger value)
        {
            string path = Path.Combine(Interface.Oxide.DataDirectory, name + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, Formatting.Indented));
            string temporary = path + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        private void ReplayRewardRecord(string eventId, Newtonsoft.Json.Linq.JToken value)
        {
            var receipt = value.ToObject<Receipt>();
            if (string.IsNullOrWhiteSpace(eventId) || receipt == null) throw new Exception("Invalid reward journal identity");
            ledger.Events[eventId] = receipt;
        }
        private void OpenRewardJournal()
        {
            rewardJournal = new RecordJournal(Path.Combine(Interface.Oxide.DataDirectory, "MobileEventRewards", "ledger.journal"), ledger.Map, ledger.Sequence, ReplayRewardRecord);
            ValidateRewardLedger(); RebuildRewardBindings();
        }
        private void OnServerInitialized()
        {
            try
            {
                if (SaveRestore.SaveCreatedTime == default(DateTime)) throw new Exception("World identity unavailable");
                string map = SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o") + ":" + World.Seed + ":" + World.Size;
                string path = Path.Combine(Interface.Oxide.DataDirectory, DataFile + ".json");
                if (!File.Exists(path))
                {
                    string journalPath = Path.Combine(Interface.Oxide.DataDirectory, "MobileEventRewards", "ledger.journal");
                    if (File.Exists(journalPath) && new FileInfo(journalPath).Length > 0) throw new Exception("Snapshot missing for existing reward journal");
                }
                ledger = File.Exists(path) ? JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(path)) : new Ledger { Map = map };
                ValidateRewardLedger(); OpenRewardJournal();
                if (ledger.Map != map)
                {
                    // Archive recovered current state, not the migration-time snapshot.
                    WriteRewardSnapshot(DataFile + "-previous-map", ledger);
                    ledger = new Ledger { Map = map }; OpenRewardJournal();
                }
                if (!CheckpointRewards(true)) return;
                ready = true;
            }
            catch (Exception ex) { ready = false; storageFailed = true; PrintError("Completion rewards locked: " + ex.Message); }
        }
        private bool Persist(string eventId)
        {
            if (storageFailed || rewardJournal == null) return false;
            try
            {
                var receipt = ledger.Events[eventId];
                rewardJournal.Append(eventId, receipt);
                foreach (ulong box in receipt.Boxes) rewardBindings[box] = eventId;
                return true;
            }
            catch (Exception ex) { ready = false; storageFailed = true; PrintError("Receipt write failed; rewards locked: " + ex.Message); return false; }
        }
        private bool CheckpointRewards(bool force = false)
        {
            if (storageFailed || rewardJournal == null) return false;
            try { rewardJournal.Checkpoint(sequence => { ledger.Sequence = sequence; WriteRewardSnapshot(DataFile, ledger); }, force); return true; }
            catch (Exception ex) { ready = false; storageFailed = true; PrintError("Reward checkpoint failed; rewards locked: " + ex.Message); return false; }
        }
        private void OnServerSave() { CheckpointRewards(); }
        private bool IsReady() => ready && OilRigCards != null && HeliChallenge != null &&
            OilRigCards.Call("IsReady") is bool cards && cards && HeliChallenge.Call("IsRewardReady") is bool signals && signals;

        // Called by the owning event's container protection patch. This is NOT a general server deposit bypass.
        private bool CanInsertReward(Item item, ItemContainer container)
            => granting && item != null && container != null && insertion.TryGetValue(item, out var target) && ReferenceEquals(target, container);

        private bool GrantCompletion(string eventId, string tier, LootContainer[] mainCrates)
        {
            if (!IsReady() || granting || string.IsNullOrWhiteSpace(eventId) || eventId.Length > 128 || Rule(tier) == null ||
                mainCrates == null || mainCrates.Length != Rule(tier).MainBoxes ||
                mainCrates.Any(c => c == null || c.IsDestroyed || c.net == null || c.inventory == null || !(c is HackableLockedCrate))) return false;
            var boxes = mainCrates.Select(c => c.net.ID.Value).OrderBy(x => x).ToList();
            if (boxes.Contains(0) || boxes.Distinct().Count() != boxes.Count) return false;
            Receipt receipt;
            if (ledger.Events.TryGetValue(eventId, out receipt))
            {
                if (!Same(receipt, tier, boxes)) return false;
                if (receipt.State == "delivered") return true;
                if (receipt.State != "planned")
                {
                    if (unresolvedReported.Add(eventId)) PrintError("Uncertain completion receipt " + eventId + "; locked for review, no reroll or redelivery.");
                    return false;
                }
            }
            else
            {
                // A caller must not turn a takeover or repeated unlock into a new reward opportunity
                // merely by supplying another event ID for an already bound main crate.
                if (boxes.Any(rewardBindings.ContainsKey)) return false;
                // Random.value may return 1; System.Random.NextDouble's half-open range matches Plan.
                var rng = new System.Random(Guid.NewGuid().GetHashCode());
                receipt = Plan(tier, boxes, rng.NextDouble(), rng.NextDouble());
                if (receipt == null) return false;
                ledger.Events.Add(eventId, receipt);
                if (!Persist(eventId)) return false;
            }

            var items = new List<Item>();
            var placements = new List<KeyValuePair<Item, ItemContainer>>();
            bool committed = false;
            try
            {
                var rule = Rule(tier);
                if (receipt.Card)
                {
                    var card = OilRigCards.Call("CreateCard", rule.Output) as Item;
                    if (card == null) return false;
                    items.Add(card);
                }
                if (receipt.Signal)
                {
                    var signal = HeliChallenge.Call("CreateSignal", rule.Output) as Item;
                    if (signal == null) return false;
                    items.Add(signal);
                }
                // Slots must have been reserved by the event before unlocking. Never replace ordinary loot,
                // resize a player's container, or drop a rare item publicly when an inventory is full.
                foreach (var item in items)
                {
                    var destination = mainCrates.Select(c => c.inventory).FirstOrDefault(c =>
                        c.capacity - c.itemList.Count - placements.Count(p => ReferenceEquals(p.Value, c)) > 0);
                    if (destination == null) return false;
                    placements.Add(new KeyValuePair<Item, ItemContainer>(item, destination));
                }
                receipt.Items = items.Select(i => i.uid.ToString()).ToList();
                receipt.State = "committed";
                if (!Persist(eventId)) return false;
                committed = true;
                granting = true;
                foreach (var pair in placements)
                {
                    insertion[pair.Key] = pair.Value;
                    if (!pair.Key.MoveToContainer(pair.Value, -1, false)) throw new Exception("Rare item insertion was rejected");
                    insertion.Remove(pair.Key);
                }
                receipt.State = "delivered";
                if (!Persist(eventId))
                {
                    // Keep the durable committed tombstone. The owner must not unlock ambiguous rewards.
                    receipt.State = "committed";
                    return false;
                }
                items.Clear(); // Ownership transferred to the locked event crates.
                return true;
            }
            catch (Exception ex)
            {
                if (committed) { receipt.State = "failed"; Persist(eventId); }
                PrintError("Completion grant failed for " + eventId + ": " + ex.Message);
                return false;
            }
            finally
            {
                granting = false;
                insertion.Clear();
                foreach (var item in items) item?.Remove();
            }
        }
        private void Unload() { ready = false; insertion.Clear(); CheckpointRewards(); rewardBindings.Clear(); }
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
