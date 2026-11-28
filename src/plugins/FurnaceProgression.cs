using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("FurnaceProgression", "OWALabuy", "0.2.3")]
    [Description("Configurable per-facility production progression with portable identities.")]
    public sealed class FurnaceProgression : RustPlugin
    {
        [PluginReference] private Plugin Economics, RemoverTool, RestoreUponDeath, Backpacks, RaidableBases;
        private const string Marker = "furnaceprogression:1:", PatchId = "owalabuy.furnaceprogression.v1";
        private const string Panel = "FurnaceProgression.Panel", Entry = "FurnaceProgression.Entry";
        private const int UiWidth = 760, UiHeight = 500, UiRowHeight = 124, UiRowGap = 12;
        private const int MaximumFacilities = 4096, MaximumOperations = 16384, MaximumItems = 64, MaximumUnits = 32;
        private static readonly string[] Routes = { "Speed", "Output", "Charcoal" };
        private static FurnaceProgression host;
        private Settings settings;
        private Store store;
        private Harmony patches;
        private bool ready, stopping, mutating, coldStart, loading;
        private string world;
        private readonly Dictionary<ulong, Live> ovens = new Dictionary<ulong, Live>();
        private readonly Dictionary<string, Item> carriers = new Dictionary<string, Item>();
        private readonly Dictionary<ulong, View> views = new Dictionary<ulong, View>();
        private readonly HashSet<ulong> heldPlayers = new HashSet<ulong>();
        private readonly Dictionary<ulong, Operation> sourceItems = new Dictionary<ulong, Operation>();
        private readonly Queue<Action> commands = new Queue<Action>();
        private IEnumerator<BaseNetworkable> discovery;
        private IEnumerator<State> initialStates;
        private IEnumerator<Operation> initialOperations;
        private LoadJob loadJob;
        private readonly Queue<Item> discoveryItems = new Queue<Item>();
        private readonly Queue<ulong> cooking = new Queue<ulong>();
        private readonly Dictionary<ulong, string> startupEntities = new Dictionary<ulong, string>();
        private readonly Dictionary<string, List<Bank>> pendingBanks = new Dictionary<string, List<Bank>>();
        private readonly Queue<string> bankQueue = new Queue<string>();
        private readonly HashSet<string> pendingDeaths = new HashSet<string>();
        private readonly Queue<string> deathQueue = new Queue<string>();
        private int lastFrame = -1;
        private long cookVisits, lookups, commits, accountBytes, discoveryEntities, discoveryItemVisits, budgetAttempts, budgetGrants, probesCompleted;
        private double maxSliceMs, lastProbeMs;
        private Transfer transfer;
        private readonly Dictionary<MethodBase, RestoreContract> restores = new Dictionary<MethodBase, RestoreContract>();

        private static Dictionary<string, string> EnglishMessages() => new Dictionary<string, string>
        {
            ["Title"] = "Facility Upgrades",
            ["Subtitle"] = "Uses your coins and main-inventory materials.",
            ["Upgrade"] = "Upgrade",
            ["Max"] = "Max",
            ["Speed"] = "Speed",
            ["Output"] = "Product yield",
            ["Charcoal"] = "Charcoal yield",
            ["Multiplier"] = "{0}×",
            ["Coins"] = "{0} Cat Coins",
            ["Unavailable"] = "This facility is temporarily unavailable. Contact an admin.",
            ["NeedsReview"] = "This facility needs an admin check before upgrading.",
            ["QueueBusy"] = "Too many upgrades queued. Try again shortly.",
            ["Consolidate"] = "Merge your material stacks and try again.",
            ["MaterialsMissing"] = "Not enough materials in your main inventory.",
            ["PaymentUnavailable"] = "Not enough coins, or payment is unavailable. Try again later.",
            ["SaveFailed"] = "Could not save. Contact an admin.",
            ["PaymentFailed"] = "Payment failed. Try again later.",
            ["UpgradeReview"] = "This upgrade needs an admin check. Keep your materials for now.",
        };
        private static Dictionary<string, string> ChineseMessages() => new Dictionary<string, string>
        {
            ["Title"] = "设施升级",
            ["Subtitle"] = "使用你的猫币和主背包材料",
            ["Upgrade"] = "升级",
            ["Max"] = "满级",
            ["Speed"] = "速度",
            ["Output"] = "成品得率",
            ["Charcoal"] = "木炭得率",
            ["Multiplier"] = "{0} 倍",
            ["Coins"] = "{0} 猫币",
            ["Unavailable"] = "这台设施暂时无法使用，请联系管理员。",
            ["NeedsReview"] = "这台设施需要管理员处理，暂时无法升级。",
            ["QueueBusy"] = "操作较多，请稍后重试。",
            ["Consolidate"] = "请合并材料堆后重试。",
            ["MaterialsMissing"] = "主背包材料不足。",
            ["PaymentUnavailable"] = "猫币不足或暂时无法支付，请稍后重试。",
            ["SaveFailed"] = "保存失败，请联系管理员。",
            ["PaymentFailed"] = "支付失败，请稍后重试。",
            ["UpgradeReview"] = "升级需要管理员处理，请暂时保留材料。",
        };
        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(EnglishMessages(), this, "en");
            var chinese = ChineseMessages();
            lang.RegisterMessages(chinese, this, "zh");
            lang.RegisterMessages(chinese, this, "zh-CN");
        }
        private string Message(BasePlayer p, string key, params object[] args)
        {
            string format = lang.GetMessage(key, this, p.UserIDString);
            return args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);
        }
        private void Say(BasePlayer p, string key) => SendReply(p, Message(p, key));

        private sealed class Settings
        {
            public bool Enabled;
            public int SchemaVersion = 1;
            public float InteractionDistance = 3f;
            public int MaximumQueuedCommands = 32;
            public Dictionary<string, FacilitySettings> Facilities = new Dictionary<string, FacilitySettings>();
        }
        private sealed class FacilitySettings { public Dictionary<string, List<Level>> Tracks = new Dictionary<string, List<Level>>(); }
        private sealed class Level
        {
            public string Id;
            public decimal Multiplier, Coins;
            public List<Material> Materials = new List<Material>();
        }
        private sealed class Material { public string Shortname, DisplayName; public int Amount; }
        private sealed class Slot
        {
            public ulong Uid, Skin;
            public int Id, Amount, Position;
            public string Text, Name;
            public float Fuel;
            public bool Eligible = true;
            // Native Item owns this timer and Rust saves it as ProtoBuf.Item.cooktime.
            // Exclude transient simulation fields from existing receipt/hash serialization.
            [JsonIgnore] public float CookLeft = float.NaN;
            [JsonIgnore] public bool Cooking, Burning;
        }
        private sealed class Bank
        {
            public string Hash;
            public Dictionary<string, decimal> Fractions = new Dictionary<string, decimal>();
            public Dictionary<string, double> Progress = new Dictionary<string, double>();
            public long FuelOrdinal;
        }
        private sealed class State
        {
            public string Id, Kind, Status = "world", Fingerprint;
            public ulong Entity, Owner, ItemUid, Skin, ContainerUid;
            public float X, Y, Z;
            public long Revision = 1, FuelOrdinal;
            public Dictionary<string, string> Levels = new Dictionary<string, string>();
            public Dictionary<string, decimal> Multipliers = new Dictionary<string, decimal>();
            public Dictionary<string, decimal> Fractions = new Dictionary<string, decimal>();
            public Dictionary<string, double> Progress = new Dictionary<string, double>();
            public List<Bank> Banks = new List<Bank>();
        }
        private sealed class Operation
        {
            public string Id, Facility, Kind, Phase, Detail, Track, Level;
            public ulong Player;
            public decimal Before, Fee;
            public State Target;
            public List<Slot> Sources = new List<Slot>();
            public List<Material> Materials = new List<Material>();
            public string BeforeInventory, AfterInventory;
        }
        private sealed class Snapshot
        {
            public string Epoch, World, Secret;
            public long Sequence;
            public List<State> Facilities = new List<State>();
            public List<Operation> Operations = new List<Operation>();
        }
        private sealed class Store
        {
            public readonly Dictionary<string, State> Facilities = new Dictionary<string, State>();
            public readonly Dictionary<string, Operation> Operations = new Dictionary<string, Operation>();
            public readonly string Path;
            public Snapshot Header;
            public RecordJournal Journal;
            public bool Failed;
            public FrozenJournalCheckpoint.Job Checkpoint;
            private long baseline;
            public Store(string path, string identity)
            {
                Path = path;
                if (!File.Exists(path))
                {
                    if (File.Exists(path + ".journal") || File.Exists(path + ".previous")) throw new InvalidDataException("Missing baseline");
                    var secret = new byte[32]; using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(secret);
                    Header = new Snapshot { World = identity, Epoch = Guid.NewGuid().ToString("N"), Secret = Convert.ToBase64String(secret) };
                    Atomic(path, JsonConvert.SerializeObject(Header));
                }
                else
                {
                    if (new FileInfo(path).Length > 128 * 1024 * 1024) throw new InvalidDataException("Baseline capacity");
                    Header = JsonConvert.DeserializeObject<Snapshot>(File.ReadAllText(path), JsonSettings);
                }
                if (Header == null || (Header.World != identity && !MapIdentity.SameSave(Header.World, identity)) || Header.Epoch?.Length != 32 || Convert.FromBase64String(Header.Secret).Length != 32 || Header.Sequence < 0 || Header.Facilities == null || Header.Operations == null)
                    throw new InvalidDataException("Invalid baseline identity/schema");
                baseline = Header.Sequence;
                foreach (var s in Header.Facilities) Replay("facility:" + s.Id, JToken.FromObject(s, JsonSerializer.Create(JsonSettings)));
                foreach (var o in Header.Operations) Replay("operation:" + o.Id, JToken.FromObject(o, JsonSerializer.Create(JsonSettings)));
                var previous = new RecordJournal(path + ".previous", Header.Epoch, baseline, Replay);
                Journal = new RecordJournal(path + ".journal", Header.Epoch, previous.Sequence, Replay);
                Validate();
                // Never append to a potentially torn tail; merge its acknowledged prefix first.
                if (File.Exists(path + ".previous") || Journal.Bytes > 0) StartCheckpoint();
            }
            public void Replay(string key, JToken value)
            {
                object record = Decode(key, value);
                if (record is State state) Facilities[state.Id] = state;
                else if (record is Operation operation) Operations[operation.Id] = operation;
            }
            private object Decode(string key, JToken value)
            {
                if (value == null || value.Type != JTokenType.Object) throw new InvalidDataException("Invalid record");
                if (key.StartsWith("facility:", StringComparison.Ordinal))
                {
                    var s = value.ToObject<State>(JsonSerializer.Create(JsonSettings)); ValidateState(s);
                    if (key != "facility:" + s.Id) throw new InvalidDataException("Facility key mismatch");
                    return s;
                }
                else if (key.StartsWith("operation:", StringComparison.Ordinal))
                {
                    var o = value.ToObject<Operation>(JsonSerializer.Create(JsonSettings));
                    if (o == null || !Guid.TryParseExact(o.Id, "N", out _) || key != "operation:" + o.Id || o.Facility == null || o.Sources == null || o.Sources.Count > 24 || o.Materials == null || o.Materials.Count > 24 || o.Fee < 0 || o.Before < 0 || o.BeforeInventory?.Length > 1024 || o.AfterInventory?.Length > 1024 || !new[] { "prepared", "applying", "done", "review", "cancelled" }.Contains(o.Phase)) throw new InvalidDataException("Invalid operation");
                    if (o.Target != null) ValidateState(o.Target);
                    return o;
                }
                else throw new InvalidDataException("Unknown record kind");
            }
            public void Validate()
            {
                if (Facilities.Count > MaximumFacilities || Operations.Count > MaximumOperations) throw new InvalidDataException("State capacity exceeded");
                var consumed = new HashSet<ulong>();
                foreach (var o in Operations.Values)
                {
                    if (!Facilities.ContainsKey(o.Facility)) throw new InvalidDataException("Orphan operation");
                    if (o.Phase == "cancelled") continue;
                    foreach (var source in o.Sources) if (source.Uid == 0 || source.Amount < 1 || !consumed.Add(source.Uid)) throw new InvalidDataException("Duplicate/invalid reserved source");
                }
            }
            public bool Write(Dictionary<string, object> values)
            {
                if (Failed || Checkpoint != null && Journal.Bytes > 56 * 1024 * 1024) return false;
                try {
                    var serializer = JsonSerializer.Create(JsonSettings);
                    var frozen = new Dictionary<string, object>();
                    foreach (var p in values) frozen[p.Key] = JToken.FromObject(p.Value, serializer);
                    foreach (var p in frozen) Decode(p.Key, (JToken)p.Value);
                    Journal.Append(frozen); foreach (var p in frozen) Replay(p.Key, (JToken)p.Value); return true;
                }
                catch { Failed = true; return false; }
            }
            public string Token(State state)
            {
                string body = Marker + Header.Epoch + ":" + state.Id + ":" + state.Revision.ToString(CultureInfo.InvariantCulture);
                using (var h = new HMACSHA256(Convert.FromBase64String(Header.Secret))) return body + ":" + Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(body)));
            }
            public bool Identify(string token, out State state)
            {
                state = null;
                if (token == null || token.Length > 192 || !token.StartsWith(Marker, StringComparison.Ordinal)) return false;
                var p = token.Split(':');
                if (p.Length != 6 || p[2] != Header.Epoch || !Facilities.TryGetValue(p[3], out var s)) return false;
                string expected = Token(s); if (expected.Length != token.Length) return false;
                int diff = 0; for (int i = 0; i < expected.Length; i++) diff |= expected[i] ^ token[i];
                if (diff != 0) return false;
                state = s; return true;
            }
            public void StartCheckpoint()
            {
                if (Failed || Checkpoint != null) return;
                var schema = new FrozenJournalCheckpoint.Schema {
                    Arrays = new[] { new FrozenJournalCheckpoint.RowArray("Facilities", "facility:", "Id"), new FrozenJournalCheckpoint.RowArray("Operations", "operation:", "Id") },
                    Metadata = new Dictionary<string, string>(), ExpectedHeaders = new Dictionary<string, string> { { "World", Header.World }, { "Secret", Header.Secret } } };
                Checkpoint = FrozenJournalCheckpoint.Start(Path, Path + ".previous", Path + ".journal", Header.Epoch, baseline, Journal.Sequence, Journal.Bytes, schema);
            }
            public void PollCheckpoint()
            {
                if (Checkpoint == null || !Checkpoint.Completed) return;
                var job = Checkpoint; Checkpoint = null;
                if (job.Cancelled || job.Error != null) throw new IOException(job.Error ?? "Checkpoint cancelled");
                FrozenJournalCheckpoint.PublishSnapshot(job, Path, Path + ".backup");
                FrozenJournalCheckpoint.RemoveCoveredPrevious(Path + ".previous");
                FrozenJournalCheckpoint.RotateActive(Path + ".journal", Path + ".previous");
                baseline = job.Sequence;
                var previous = new RecordJournal(Path + ".previous", Header.Epoch, baseline, (_, __) => { });
                Journal = new RecordJournal(Path + ".journal", Header.Epoch, previous.Sequence, (_, __) => { });
                // The new previous may contain writes made after the frozen worker started.
                if (previous.Sequence > baseline || previous.Bytes > 0) StartCheckpoint();
            }
        }
        private sealed class ExactDecimalConverter : JsonConverter
        {
            public override bool CanConvert(Type type) => type == typeof(decimal);
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer) => writer.WriteValue(((decimal)value).ToString("G29", CultureInfo.InvariantCulture));
            public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer)
            {
                if (reader.TokenType != JsonToken.String && reader.TokenType != JsonToken.Integer && reader.TokenType != JsonToken.Float) throw new JsonSerializationException("Expected exact decimal");
                return decimal.Parse(Convert.ToString(reader.Value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Decimal, Converters = new List<JsonConverter> { new ExactDecimalConverter() } };
        private static T Copy<T>(T value) => JsonConvert.DeserializeObject<T>(JsonConvert.SerializeObject(value, JsonSettings), JsonSettings);
        private static void Atomic(string path, string text)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)); string temp = path + ".tmp." + Guid.NewGuid().ToString("N");
            try { using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) using (var w = new StreamWriter(f)) { w.Write(text); w.Flush(); f.Flush(true); } if (File.Exists(path)) File.Replace(temp, path, path + ".backup"); else File.Move(temp, path); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        private static void ValidateState(State s)
        {
            if (s == null || !Guid.TryParseExact(s.Id, "N", out _) || Kind(s.Kind) == null || s.Revision < 1 || s.Levels == null || s.Multipliers == null || s.Fractions == null || s.Progress == null || s.Banks == null || s.Banks.Count > 2 || s.FuelOrdinal < 0 || !new[] { "world", "packed", "review", "retired" }.Contains(s.Status)) throw new InvalidDataException("Invalid facility");
            foreach (var p in s.Multipliers) if (!Routes.Contains(p.Key) || p.Value < 1 || p.Value > 1000) throw new InvalidDataException("Invalid multiplier");
            if (s.Fractions.Count > 4 || s.Progress.Count > 8) throw new InvalidDataException("Recipe state capacity");
            foreach (var p in s.Fractions) if (p.Value < 0 || p.Value >= 1) throw new InvalidDataException("Invalid fraction");
            foreach (var p in s.Progress) if (double.IsNaN(p.Value) || double.IsInfinity(p.Value) || p.Value < 0 || p.Value > 86400) throw new InvalidDataException("Invalid progress");
        }
        private static void ValidateSettings(Settings s)
        {
            if (s == null || s.SchemaVersion != 1 || s.InteractionDistance < 1 || s.InteractionDistance > 5 || s.MaximumQueuedCommands < 1 || s.MaximumQueuedCommands > 128 || s.Facilities == null || s.Facilities.Count > 3) throw new InvalidDataException("Invalid settings");
            foreach (var f in s.Facilities)
            {
                if (Kind(f.Key) == null || f.Value?.Tracks == null || f.Value.Tracks.Count != 3) throw new InvalidDataException("Invalid facility configuration");
                foreach (string route in Routes)
                {
                    if (!f.Value.Tracks.TryGetValue(route, out var levels) || levels == null || levels.Count > 32) throw new InvalidDataException("Invalid track");
                    var ids = new HashSet<string>(); decimal prior = 1;
                    foreach (var level in levels)
                    {
                        if (level == null || string.IsNullOrWhiteSpace(level.Id) || level.Id.Length > 32 || !ids.Add(level.Id) || level.Multiplier < prior || level.Multiplier <= 1 || decimal.Round(level.Multiplier, 4) != level.Multiplier || level.Multiplier > 1000 || level.Coins < 0 || decimal.Round(level.Coins, 2) != level.Coins || level.Coins > 1000000000 || level.Materials == null || level.Materials.Count > 3 || level.Coins == 0 && level.Materials.Count == 0) throw new InvalidDataException("Invalid level/cost");
                        var names = new HashSet<string>();
                        foreach (var material in level.Materials) if (material == null || string.IsNullOrWhiteSpace(material.Shortname) || !names.Add(material.Shortname) || material.Amount < 1 || material.Amount > 100000000 || material.DisplayName?.Length > 24) throw new InvalidDataException("Invalid material");
                        prior = level.Multiplier;
                    }
                    if (s.Enabled && levels.Count == 0) throw new InvalidDataException("Enabled configuration requires explicit levels");
                }
            }
            if (s.Enabled && s.Facilities.Count != 3) throw new InvalidDataException("Configure all three facility types explicitly");
        }
        private static string Kind(string name)
        {
            if (name == "furnace" || name == "furnace.large" || name == "small.oil.refinery") return name;
            if (name == "furnace_large" || name == "industrial.furnace.large") return "furnace.large";
            if (name == "refinery_small_deployed") return "small.oil.refinery";
            return null;
        }
        private sealed class Live { public BaseOven Oven; public string Id; public float Last; public bool Queued; }
        private sealed class View { public BaseOven Oven; public string Nonce, Quote; public Dictionary<string, string> LevelQuotes = new Dictionary<string, string>(); }
        private sealed class Transfer { public BaseOven Oven; public State Packed; public Operation Operation; public BasePlayer Player; public Item Item; public bool Committed, InRefund; }
        private sealed class RestoreContract { public FieldInfo Text, CountField; public PropertyInfo CountProperty; public bool Argument; }
        private sealed class RestoreContext { public State State; public Operation Operation; }
        protected override void LoadDefaultConfig() { settings = new Settings(); Config.WriteObject(settings, true); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try { settings = Config.ReadObject<Settings>(); ValidateSettings(settings); }
            catch (Exception e) { settings = null; PrintError("Configuration rejected; progression disabled: " + e.Message); }
        }
        private bool Current()
        {
            if (stopping || store == null || store.Failed) return false;
            try { return world == MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), unchecked((int)World.Size), SaveRestore.WipeId); }
            catch { return false; }
        }
        private bool Available() => ready && Current() && settings != null && settings.Enabled;
        private sealed class LoadJob
        {
            public string Path, World, Error;
            public Settings Settings;
            public Store Result;
            public bool Existed;
            public volatile bool Cancelled, Completed;
        }
        private static void LoadPure(object value)
        {
            var job = (LoadJob)value;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(job.Path));
                using (var lease = new FileStream(job.Path + ".load.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    if (job.Cancelled) return;
                    if (File.Exists(job.Path))
                    {
                        if (new FileInfo(job.Path).Length > 128 * 1024 * 1024) throw new InvalidDataException("Baseline capacity");
                        var old = JsonConvert.DeserializeObject<Snapshot>(File.ReadAllText(job.Path), JsonSettings);
                        if (old == null) throw new InvalidDataException("Invalid baseline");
                        if (!MapIdentity.SameSave(old.World, job.World))
                        {
                            string suffix = ".archive." + Guid.NewGuid().ToString("N");
                            foreach (string extra in new[] { "", ".journal", ".previous" }) if (File.Exists(job.Path + extra)) File.Move(job.Path + extra, job.Path + extra + suffix);
                        }
                    }
                    if (job.Cancelled) return;
                    job.Existed = File.Exists(job.Path); job.Result = new Store(job.Path, job.World);
                    if (job.Settings.Enabled)
                        foreach (var state in job.Result.Facilities.Values)
                            foreach (var level in state.Levels)
                                if (!job.Settings.Facilities.TryGetValue(state.Kind, out var facility) || !facility.Tracks.TryGetValue(level.Key, out var levels) || !levels.Any(l => l.Id == level.Value && state.Multipliers.TryGetValue(level.Key, out var gain) && l.Multiplier == gain))
                                    throw new InvalidDataException("Purchased level definition changed; explicit migration required for " + state.Id);
                }
            }
            catch (Exception e) { job.Error = e.ToString(); }
            finally { if (job.Cancelled || job.Error != null) job.Result?.Checkpoint?.Cancel(); job.Completed = true; }
        }
        private void OnServerInitialized()
        {
            host = this;
            if (settings == null) return;
            string path = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
            if (!settings.Enabled && !File.Exists(path)) { PrintWarning("Disabled: configure explicit per-facility levels/costs before enabling."); return; }
            try
            {
                foreach (var f in settings.Facilities.Values) foreach (var list in f.Tracks.Values) foreach (var l in list) foreach (var m in l.Materials)
                    if (ItemManager.FindItemDefinition(m.Shortname) == null) throw new Exception("Unknown material: " + m.Shortname);
                world = MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), unchecked((int)World.Size), SaveRestore.WipeId);
                patches = new Harmony(PatchId); loading = true;
                Patch(typeof(BaseOven), "Cook", new[] { typeof(float) }, nameof(CookPrefix), null);
                loadJob = new LoadJob { Path = path, World = world, Settings = Copy(settings) };
                if (!System.Threading.ThreadPool.QueueUserWorkItem(LoadPure, loadJob)) throw new IOException("Cannot start pure-data load worker");
                timer.Every(.02f, PollLoad);
            }
            catch (Exception e) { PrintError("Startup failed: " + e); stopping = true; patches?.UnpatchAll(PatchId); }
        }
        private void PollLoad()
        {
            if (stopping || loadJob == null || !loadJob.Completed) return;
            var job = loadJob; loadJob = null;
            if (job.Cancelled || job.Error != null) { stopping = true; PrintError("Pure-data load failed: " + job.Error); patches?.UnpatchAll(PatchId); return; }
            try
            {
                store = job.Result;
                const string sessionKey = "owalabuy.furnaceprogression.sessions.v1";
                var seen = AppDomain.CurrentDomain.GetData(sessionKey) as HashSet<string>;
                if (seen == null) { seen = new HashSet<string>(); AppDomain.CurrentDomain.SetData(sessionKey, seen); }
                string session = job.Path + ":" + store.Header.Epoch;
                coldStart = job.Existed && !seen.Contains(session);
                if (seen.Count >= 64) seen.Clear(); seen.Add(session);
                initialStates = store.Facilities.Values.GetEnumerator(); initialOperations = store.Operations.Values.GetEnumerator();
                Patch(typeof(BaseOven), "StartCooking", Type.EmptyTypes, null, nameof(StartCookingPostfix));
                Patch(typeof(BaseOven), "Save", new[] { typeof(BaseNetworkable.SaveInfo) }, null, nameof(SavePostfix));
                Patch(typeof(BaseOven), "CanCompletePickup", new[] { typeof(BasePlayer) }, null, nameof(PickupCheckPostfix));
                Patch(typeof(BaseCombatEntity), "OnPickedUpPreItemMove", new[] { typeof(Item), typeof(BasePlayer) }, nameof(PickupItemPrefix), null);
                Patch(typeof(BaseCombatEntity), "OnPickedUp", new[] { typeof(Item), typeof(BasePlayer) }, null, nameof(PickupDonePostfix));
                patches.Patch(AccessTools.Method(typeof(BaseCombatEntity), "RPC_PickupStart"), finalizer: new HarmonyMethod(typeof(FurnaceProgression), nameof(PickupFinalizer)));
                Patch(typeof(Item), "SplitItem", new[] { typeof(int) }, nameof(SplitPrefix), null);
                Patch(typeof(Item), "MaxStackable", Type.EmptyTypes, null, nameof(MaxStackPostfix));
                PatchRemover(); PatchRestores();
                // A new empty ledger has nothing to recover or bind in the world.
                if (!NeedsDiscovery(store))
                {
                    initialStates.Dispose(); initialStates = null;
                    initialOperations.Dispose(); initialOperations = null;
                    loading = false; ready = true;
                }
                timer.Every(.02f, Work);
            }
            catch (Exception e) { PrintError("Adapter initialization failed: " + e); stopping = true; store?.Checkpoint?.Cancel(); patches?.UnpatchAll(PatchId); }
        }
        private static bool NeedsDiscovery(Store data) => data.Facilities.Count != 0 || data.Operations.Count != 0;
        private void Patch(Type type, string method, Type[] args, string prefix, string postfix)
        {
            var target = AccessTools.Method(type, method, args); if (target == null) throw new MissingMethodException(type.FullName, method);
            patches.Patch(target, prefix: prefix == null ? null : new HarmonyMethod(typeof(FurnaceProgression), prefix), postfix: postfix == null ? null : new HarmonyMethod(typeof(FurnaceProgression), postfix));
        }
        private void PatchRemover()
        {
            if (RemoverTool == null || !RemoverTool.IsLoaded) return;
            var method = AccessTools.Method(RemoverTool.GetType(), "TryRemove");
            var parameters = method?.GetParameters();
            if (parameters == null || parameters.Length != 5 || method.ReturnType != typeof(bool) || parameters[0].ParameterType != typeof(BasePlayer) || parameters[1].ParameterType != typeof(BaseEntity) || !parameters[2].ParameterType.IsEnum || !Enum.GetNames(parameters[2].ParameterType).Contains("Normal") || parameters[3].ParameterType != typeof(bool) || parameters[4].ParameterType != typeof(bool)) throw new Exception("Unsupported RemoverTool TryRemove contract");
            var refund = AccessTools.Method(RemoverTool.GetType(), "GiveRefund");
            var normal = AccessTools.Method(RemoverTool.GetType(), "DoNormalRemove");
            if (refund == null || refund.ReturnType != typeof(void) || refund.GetParameters().Length != 3 || refund.GetParameters()[0].ParameterType != typeof(BasePlayer) || refund.GetParameters()[1].ParameterType != typeof(BaseEntity) || normal == null || !normal.IsStatic || normal.ReturnType != typeof(void) || !normal.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(BasePlayer), typeof(BaseEntity), typeof(bool) })) throw new Exception("Unsupported RemoverTool refund/removal contract");
            patches.Patch(method, prefix: new HarmonyMethod(typeof(FurnaceProgression), nameof(RemovePrefix)), finalizer: new HarmonyMethod(typeof(FurnaceProgression), nameof(RemoveFinalizer)));
            patches.Patch(refund, prefix: new HarmonyMethod(typeof(FurnaceProgression), nameof(RefundPrefix)), finalizer: new HarmonyMethod(typeof(FurnaceProgression), nameof(RefundFinalizer)));
            patches.Patch(normal, prefix: new HarmonyMethod(typeof(FurnaceProgression), nameof(NormalRemovePrefix)));
            Patch(typeof(ItemManager), "CreateByItemID", new[] { typeof(int), typeof(int), typeof(ulong), typeof(ulong) }, null, nameof(RemoveItemPostfix));
        }
        private void PatchRestores()
        {
            foreach (var plugin in new[] { RestoreUponDeath, Backpacks })
            {
                if (plugin == null || !plugin.IsLoaded) continue;
                bool argument = ReferenceEquals(plugin, RestoreUponDeath);
                var data = plugin.GetType().GetNestedType("ItemData", BindingFlags.Public | BindingFlags.NonPublic);
                var owner = argument ? plugin.GetType() : data;
                var methods = owner == null ? new List<MethodInfo>() : AccessTools.GetDeclaredMethods(owner).Where(m => m.Name == (argument ? "CreateItem" : "ToItem") && m.ReturnType == typeof(Item)).ToList();
                var field = data == null ? null : AccessTools.Field(data, argument ? "text" : "Text");
                var countField = argument && data != null ? AccessTools.Field(data, "amount") : null;
                var countProperty = !argument && data != null ? AccessTools.Property(data, "Amount") : null;
                if (methods.Count != 1 || field?.FieldType != typeof(string) || (argument ? countField?.FieldType != typeof(int) : countProperty?.PropertyType != typeof(int)) || !methods[0].GetParameters().Select(p => p.ParameterType).SequenceEqual(argument ? new[] { data } : new[] { typeof(float), typeof(int) })) throw new Exception("Unsupported restoration contract: " + plugin.Name);
                restores[methods[0]] = new RestoreContract { Text = field, CountField = countField, CountProperty = countProperty, Argument = argument };
                patches.Patch(methods[0], prefix: new HarmonyMethod(typeof(FurnaceProgression), nameof(RestorePrefix)), postfix: new HarmonyMethod(typeof(FurnaceProgression), nameof(RestorePostfix)));
            }
        }
        private void OnPluginLoaded(Plugin plugin)
        {
            if (patches == null || stopping) return;
            if (plugin.Name == "RemoverTool" || plugin.Name == "RestoreUponDeath" || plugin.Name == "Backpacks")
                NextTick(() => { if (!stopping) { ready = false; PrintWarning("Dependency changed; reload FurnaceProgression to validate restoration contracts."); } });
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (patches != null && (plugin.Name == "RemoverTool" || plugin.Name == "RestoreUponDeath" || plugin.Name == "Backpacks")) { ready = false; foreach (var v in ovens.Values) v.Oven?.StopCooking(); }
        }
        private void Work()
        {
            if (ready && commands.Count == 0 && cooking.Count == 0 && bankQueue.Count == 0 && deathQueue.Count == 0 && (store?.Checkpoint == null || !store.Checkpoint.Completed)) return;
            if (!Current() || lastFrame == Time.frameCount) return;
            budgetAttempts++; if (!RewardFrameBudget.TryTake(Time.frameCount)) return; budgetGrants++;
            lastFrame = Time.frameCount; var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                store.PollCheckpoint();
                if (store.Checkpoint != null && !ready) return;
                if (initialStates != null || initialOperations != null)
                {
                    int rows = 0;
                    while (rows++ < 32 && clock.Elapsed.TotalMilliseconds < 1.5)
                    {
                        if (initialStates != null)
                        {
                            if (initialStates.MoveNext())
                            {
                                var state = initialStates.Current;
                                if (state.Entity != 0 && state.Status != "packed" && state.Status != "retired")
                                { if (startupEntities.ContainsKey(state.Entity)) throw new InvalidDataException("Duplicate entity binding"); startupEntities[state.Entity] = state.Id; }
                            }
                            else { initialStates.Dispose(); initialStates = null; }
                        }
                        else if (initialOperations != null)
                        {
                            if (initialOperations.MoveNext())
                            {
                                var op = initialOperations.Current; if (op.Phase == "cancelled") continue;
                                foreach (var source in op.Sources) sourceItems[source.Uid] = op;
                                if (op.Phase != "done") heldPlayers.Add(op.Player);
                            }
                            else { initialOperations.Dispose(); initialOperations = null; }
                        }
                        else break;
                    }
                    if (initialStates == null && initialOperations == null)
                    { loading = false; discovery = BaseNetworkable.serverEntities.GetEnumerator(); }
                    return;
                }
                if (discovery != null)
                {
                    int n = 0;
                    while (n++ < 32 && clock.Elapsed.TotalMilliseconds < 1.5)
                    {
                        if (discoveryItems.Count > 0)
                        {
                            var item = discoveryItems.Dequeue(); discoveryItemVisits++; Observe(item);
                            if (item?.contents != null) foreach (var child in item.contents.itemList) QueueDiscovery(child);
                        }
                        else if (discovery.MoveNext())
                        {
                            var e = discovery.Current; discoveryEntities++;
                            if (e is BaseOven oven) Discover(oven);
                            if (e is BasePlayer player) { foreach (var c in new[] { player.inventory.containerMain, player.inventory.containerBelt, player.inventory.containerWear }) foreach (var i in c.itemList) QueueDiscovery(i); }
                            else if (e is StorageContainer box && box.inventory != null) foreach (var i in box.inventory.itemList) QueueDiscovery(i);
                            else if (e is DroppedItem drop) QueueDiscovery(drop.item);
                            else if (e is DroppedItemContainer bag && bag.inventory != null) foreach (var i in bag.inventory.itemList) QueueDiscovery(i);
                        }
                        else { discovery.Dispose(); discovery = null; startupEntities.Clear(); ready = true; break; }
                    }
                }
                else if (deathQueue.Count > 0)
                {
                    string id = deathQueue.Dequeue(); pendingDeaths.Remove(id);
                    if (store.Facilities.TryGetValue(id, out var dead)) Hold(dead, "Facility destroyed; no automatic refund");
                }
                else if (commands.Count > 0) commands.Dequeue()();
                else if (bankQueue.Count > 0)
                {
                    string id = bankQueue.Dequeue(); var banks = pendingBanks[id]; pendingBanks.Remove(id);
                    if (store.Facilities.TryGetValue(id, out var state)) { var merged = Copy(state); merged.Banks = banks; Put(merged); }
                }
                else
                {
                    int limit = Math.Min(8, cooking.Count);
                    for (int i = 0; i < limit && clock.Elapsed.TotalMilliseconds < 1.5; i++)
                    {
                        ulong id = cooking.Dequeue();
                        if (!ovens.TryGetValue(id, out var live) || live.Oven == null || live.Oven.IsDestroyed) continue;
                        live.Queued = false; cookVisits++;
                        if (!live.Oven.IsOn()) { live.Last = Time.realtimeSinceStartup; continue; }
                        live.Queued = true; cooking.Enqueue(id);
                        if (!Available()) { if (live.Oven.IsOn()) live.Oven.StopCooking(); live.Last = Time.realtimeSinceStartup; }
                        else if (live.Oven.IsOn() && Time.realtimeSinceStartup - live.Last >= .5f) Tick(live);
                        else if (!live.Oven.IsOn()) live.Last = Time.realtimeSinceStartup;
                    }
                }
                if (store.Journal.Bytes >= 4 * 1024 * 1024 && store.Checkpoint == null) store.StartCheckpoint();
            }
            catch (Exception e) { store.Failed = true; ready = false; PrintError("Work stopped for review: " + e); }
            finally { maxSliceMs = Math.Max(maxSliceMs, clock.Elapsed.TotalMilliseconds); }
        }
        private void QueueDiscovery(Item item) { if (item == null) return; if (discoveryItems.Count >= 2048) throw new Exception("Startup item queue full"); discoveryItems.Enqueue(item); }
        private State StateOf(BaseOven oven)
        {
            lookups++;
            return oven?.net != null && ovens.TryGetValue(oven.net.ID.Value, out var live) && store.Facilities.TryGetValue(live.Id, out var state) ? state : null;
        }
        private void Discover(BaseOven oven)
        {
            if (oven?.net == null || Kind(oven.ShortPrefabName) == null) return;
            // Startup-only indexed record binding; the runtime hot path never enumerates history.
            if (!startupEntities.TryGetValue(oven.net.ID.Value, out string known)) return;
            startupEntities.Remove(oven.net.ID.Value);
            var s = store.Facilities[known]; var p = oven.transform.position;
            if (s.Kind != Kind(oven.ShortPrefabName) || s.Owner != oven.OwnerID || s.ContainerUid != oven.inventory.uid.Value || Math.Abs(s.X - p.x) > .05f || Math.Abs(s.Y - p.y) > .05f || Math.Abs(s.Z - p.z) > .05f) { Hold(s, "Entity identity mismatch"); return; }
            if (s.Status == "world")
            {
                string hash = InventoryHash(oven);
                if (coldStart || hash != s.Fingerprint)
                {
                    var clocks = CaptureCookTimes(oven.inventory, new Dictionary<string, double>(), oven.fuelSlots, oven.fuelSlots + oven.inputSlots);
                    Put(RecoverInventory(s, hash, clocks));
                }
            }
            if (coldStart && store.Facilities.TryGetValue(s.Id, out var recovered) && recovered.Status == "world")
                RestoreCookTimes(oven.inventory, recovered, oven.fuelSlots, oven.fuelSlots + oven.inputSlots);
            Track(oven, s.Id);
        }
        private static State RecoverInventory(State original, string hash, Dictionary<string, double> currentClocks)
        {
            var updated = Copy(original);
            var banks = original.Banks.Where(b => b.Hash == hash).ToList();
            // A matching save bank can restore progress; inventory differences no longer lock ignition.
            if (banks.Count > 0 && banks.All(b => JsonConvert.SerializeObject(b) == JsonConvert.SerializeObject(banks[0])))
            { updated.Fractions = Copy(banks[0].Fractions); updated.Progress = Copy(banks[0].Progress); updated.FuelOrdinal = banks[0].FuelOrdinal; }
            else updated.Progress = Copy(currentClocks);
            updated.Fingerprint = hash;
            return updated;
        }
        private void Track(BaseOven oven, string id)
        {
            ulong net = oven.net.ID.Value;
            if (ovens.ContainsKey(net)) return;
            var live = new Live { Oven = oven, Id = id, Last = Time.realtimeSinceStartup }; ovens[net] = live;
            if (oven.IsOn()) { live.Queued = true; cooking.Enqueue(net); }
        }
        private bool Put(State s) { bool ok = store.Write(new Dictionary<string, object> { { "facility:" + s.Id, s } }); if (ok) commits++; return ok; }
        private void Hold(State s, string reason)
        {
            if (s == null) return; var copy = Copy(s); copy.Status = "review"; Put(copy); PrintWarning("Facility " + s.Id + " held: " + reason);
        }
        private static string InventoryHash(BaseOven oven)
        {
            var list = Capture(oven.inventory);
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(list))));
        }
        private static List<Slot> Capture(ItemContainer inventory)
        {
            if (inventory == null || inventory.itemList.Count > MaximumItems) throw new InvalidDataException("Inventory capacity");
            var result = new List<Slot>(); int metadata = 0;
            foreach (var i in inventory.itemList)
            {
                metadata = checked(metadata + (i.text?.Length ?? 0) + (i.name?.Length ?? 0));
                if (metadata > 8192) throw new InvalidDataException("Inventory metadata capacity");
                result.Add(new Slot { Uid = i.uid.Value, Id = i.info.itemid, Amount = i.amount, Position = i.position, Fuel = i.fuel, Skin = i.skin, Text = i.text, Name = i.name, Eligible = Plain(i), CookLeft = i.cookTimeLeft });
            }
            result.Sort((a,b) => a.Position.CompareTo(b.Position)); return result;
        }
        private static bool Marked(Item item) => item?.text != null && item.text.StartsWith(Marker, StringComparison.Ordinal);
        private static bool Plain(Item i) => i != null && i.skin == 0 && string.IsNullOrEmpty(i.name) && string.IsNullOrEmpty(i.text) && i.instanceData == null && i.contents == null && !i.hasCondition && i.blueprintTarget == 0;
        private static bool OwnerOrTeammate(BasePlayer p, ulong owner)
        {
            if (p == null || owner == 0) return false;
            if (owner == p.userID) return true;
            var team = RelationshipManager.ServerInstance?.FindPlayersTeam(p.userID);
            return team != null && team.members.Contains(p.userID) && team.members.Contains(owner);
        }
        private bool Access(BasePlayer p, BaseOven oven)
        {
            if (!Available() || p == null || p.IsNpc || !p.IsConnected || p.IsDead() || oven == null || oven.IsDestroyed || oven.net == null || Kind(oven.ShortPrefabName) == null || !OwnerOrTeammate(p, oven.OwnerID) || Vector3.Distance(p.transform.position, oven.transform.position) > settings.InteractionDistance || !p.CanBuild() || heldPlayers.Contains(p.userID)) return false;
            if (RaidableBases != null && RaidableBases.IsLoaded && RaidableBases.Call("EventTerritory", oven.transform.position, 0f) is bool raid && raid) return false;
            return ReferenceEquals(p.inventory.loot?.entitySource, oven) && Interface.CallHook("CanLootEntity", p, oven) == null && Interface.CallHook("OnOvenToggle", oven, p) == null;
        }
        private void Unload()
        {
            stopping = true; ready = false; if (loadJob != null) { loadJob.Cancelled = true; if (loadJob.Completed) loadJob.Result?.Checkpoint?.Cancel(); } initialStates?.Dispose(); initialOperations?.Dispose(); discovery?.Dispose(); store?.Checkpoint?.Cancel(); patches?.UnpatchAll(PatchId);
            foreach (var v in ovens.Values) v.Oven?.StopCooking();
            foreach (var id in views.Keys.ToArray()) { var p = BasePlayer.FindByID(id); if (p != null) Close(p); }
            if (ReferenceEquals(host, this)) host = null;
        }
        private void OnNewSave(string filename) { ready = false; stopping = true; PrintWarning("World changed; reload FurnaceProgression to isolate the new save."); }
        private void OnEntityKill(BaseNetworkable entity)
        {
            if (!(entity is BaseOven oven) || oven.net == null || !ovens.TryGetValue(oven.net.ID.Value, out var live)) return;
            ovens.Remove(oven.net.ID.Value);
            if (store.Facilities.TryGetValue(live.Id, out var s) && s.Status == "world" && pendingDeaths.Add(s.Id)) deathQueue.Enqueue(s.Id);
        }
        private object OnOvenToggle(BaseOven oven, BasePlayer player)
        {
            var state = store == null ? null : StateOf(oven);
            if (state == null || Available() && state.Status == "world") return null;
            if (player != null) Say(player, "Unavailable"); return false;
        }
        private static void StartCookingPostfix(BaseOven __instance)
        {
            var h = host;
            if (h == null || __instance.net == null || !h.ovens.TryGetValue(__instance.net.ID.Value, out var live) || live.Queued || !__instance.IsOn()) return;
            live.Queued = true; live.Last = Time.realtimeSinceStartup; h.cooking.Enqueue(__instance.net.ID.Value);
        }
        private static bool CookPrefix(BaseOven __instance)
        { var h = host; if (h == null) return true; if (h.loading) return Kind(__instance.ShortPrefabName) == null; return h.StateOf(__instance) == null && (__instance.net == null || !h.startupEntities.ContainsKey(__instance.net.ID.Value)); }
        private static void SavePostfix(BaseOven __instance, BaseNetworkable.SaveInfo __0)
        {
            var h = host; if (h == null || !__0.forDisk || !h.Current()) return;
            var s = h.StateOf(__instance); if (s == null || s.Status != "world") return;
            var b = new Bank { Hash = InventoryHash(__instance), Fractions = Copy(s.Fractions), Progress = CaptureCookTimes(__instance.inventory, s.Progress, __instance.fuelSlots, __instance.fuelSlots + __instance.inputSlots), FuelOrdinal = s.FuelOrdinal };
            if (!h.pendingBanks.TryGetValue(s.Id, out var banks))
            {
                if (h.pendingBanks.Count >= MaximumFacilities) { h.store.Failed = true; return; }
                banks = Copy(s.Banks); h.pendingBanks[s.Id] = banks; h.bankQueue.Enqueue(s.Id);
            }
            if (banks.Count == 2) banks.RemoveAt(0); banks.Add(b);
        }
        private sealed class RecipeInput { public int Input, Output, MaxStack; public string Key; public double Seconds; public decimal Amount; }
        private sealed class CookPlan { public State State; public List<Slot> Slots; public bool Exhausted; }
        private static string InputClockKey(ulong uid) => "item:" + uid.ToString(CultureInfo.InvariantCulture);
        private static Dictionary<string, double> CaptureCookTimes(ItemContainer inventory, Dictionary<string, double> previous, int firstInput, int firstOutput)
        {
            var clocks = new Dictionary<string, double>(previous);
            foreach (string key in clocks.Keys.Where(k => k.StartsWith("item:", StringComparison.Ordinal)).ToArray()) clocks.Remove(key);
            foreach (var item in inventory.itemList)
            {
                if (item.position < firstInput || item.position >= firstOutput || !Plain(item)) continue;
                var recipe = item.info.ItemModCookable;
                if (recipe == null || float.IsNaN(item.cookTimeLeft) || float.IsInfinity(item.cookTimeLeft) || item.cookTimeLeft < 0 || item.cookTimeLeft > recipe.cookTime) continue;
                clocks[InputClockKey(item.uid.Value)] = item.cookTimeLeft;
            }
            return clocks;
        }
        private static void RestoreCookTimes(ItemContainer inventory, State state, int firstInput, int firstOutput)
        {
            foreach (var item in inventory.itemList)
            {
                if (item.position < firstInput || item.position >= firstOutput || !Plain(item) || !state.Progress.TryGetValue(InputClockKey(item.uid.Value), out double left)) continue;
                var recipe = item.info.ItemModCookable;
                if (recipe == null || double.IsNaN(left) || double.IsInfinity(left) || left < 0 || left > recipe.cookTime) throw new InvalidDataException("Invalid saved item cook time");
                item.cookTimeLeft = (float)left; item.MarkDirty();
            }
        }
        private static decimal Gain(State s, string route) => s.Multipliers.TryGetValue(route, out var gain) ? gain : 1m;
        private static uint Draw(string id, long ordinal)
        {
            unchecked { uint h = 2166136261; foreach (char c in id) { h ^= c; h *= 16777619; } h ^= (uint)ordinal; h *= 16777619; h ^= (uint)(ordinal >> 32); h *= 16777619; h ^= h >> 16; h *= 0x7feb352d; h ^= h >> 15; h *= 0x846ca68b; return h ^ (h >> 16); }
        }
        private static int Whole(State s, string key, decimal amount)
        {
            decimal total = amount + (s.Fractions.TryGetValue(key, out var prior) ? prior : 0m);
            if (total < 0 || total > int.MaxValue) throw new InvalidDataException("Output overflow");
            int whole = (int)decimal.Floor(total); s.Fractions[key] = total - whole; return whole;
        }
        // Pure, bounded simulation. No inventory or ledger mutation until all outputs fit.
        private static CookPlan PlanCook(State original, List<Slot> source, List<RecipeInput> recipes, int fuelId, double fuelAmount, double burnRate, int charcoalId, int charcoalMax, int charcoalAmount, double byproductChance, int firstInput, int firstOutput, int outputSlots, double elapsed, double nativeSpeed)
        {
            if (source == null || source.Count > MaximumItems || recipes.Count > 3 || elapsed <= 0 || elapsed > 2 || fuelAmount <= 0 || burnRate <= 0 || outputSlots < 1 || outputSlots > MaximumItems) return null;
            var s = Copy(original); var slots = Copy(source);
            foreach (string key in s.Progress.Keys.Where(k => k.StartsWith("item:", StringComparison.Ordinal)).ToArray()) s.Progress.Remove(key);
            for (int i = 0; i < slots.Count; i++) slots[i].CookLeft = source[i].CookLeft;
            int count = 0;
            foreach (var r in recipes) count += slots.Count(x => x.Id == r.Input && x.Amount > 0 && x.Eligible && x.Position >= firstInput && x.Position < firstOutput);
            if (count >= MaximumUnits) return null;
            var fuel = slots.FirstOrDefault(x => x.Id == fuelId && x.Amount > 0 && x.Position < firstInput && x.Eligible);
            if (fuel == null) return new CookPlan { State = s, Slots = slots, Exhausted = true };
            double speed = (double)Gain(s, "Speed");
            double initialFuel = fuel.Fuel > 0 ? fuel.Fuel : fuelAmount;
            double available = initialFuel + (Math.Min(fuel.Amount, MaximumUnits) - 1) * fuelAmount;
            double dt = Math.Min(elapsed, available / (burnRate * speed));
            if (count > 0 && nativeSpeed > 0)
                dt = Math.Min(dt, (MaximumUnits - count) * recipes.Min(r => r.Seconds) / (nativeSpeed * speed));
            double need = dt * burnRate * speed;
            double remainingFuel = initialFuel; int burned = 0, charcoal = 0;
            while (need > 1e-9 && fuel.Amount > 0 && burned < MaximumUnits)
            {
                double use = Math.Min(need, remainingFuel); remainingFuel -= use; need -= use;
                if (remainingFuel <= 1e-7)
                {
                    fuel.Amount--; burned++; s.FuelOrdinal = checked(s.FuelOrdinal + 1);
                    if (charcoalId != 0 && Draw(s.Id, s.FuelOrdinal) / (double)uint.MaxValue > byproductChance)
                        charcoal = checked(charcoal + Whole(s, "charcoal", charcoalAmount * Gain(s, "Charcoal")));
                    remainingFuel = fuelAmount;
                }
            }
            fuel.Fuel = (float)remainingFuel; fuel.Burning = true;
            var outputs = new Dictionary<int, int>(); var stackLimits = new Dictionary<int, int>();
            double perStackTime = count == 0 ? 0 : dt * nativeSpeed * speed / count;
            int work = 0;
            foreach (var r in recipes)
            {
                int stacks = slots.Count(x => x.Id == r.Input && x.Amount > 0 && x.Eligible && x.Position >= firstInput && x.Position < firstOutput);
                if (stacks == 0) continue;
                bool legacy = s.Progress.TryGetValue(r.Key, out var credit);
                // Old releases accumulated paid time by recipe. Split it once, never clone
                // it onto every stack or combine it with their stale pre-upgrade timers.
                double legacyPerStack = legacy ? Math.Min(credit, r.Seconds) / stacks : 0;
                int cooked = 0;
                foreach (var slot in slots)
                {
                    if (slot.Id != r.Input || slot.Amount <= 0 || !slot.Eligible || slot.Position < firstInput || slot.Position >= firstOutput) continue;
                    double left = legacy || float.IsNaN(slot.CookLeft) || float.IsInfinity(slot.CookLeft) || slot.CookLeft < 0
                        ? r.Seconds : Math.Min(slot.CookLeft, r.Seconds);
                    left -= legacyPerStack + perStackTime;
                    int due = left <= 0 ? 1 + (int)Math.Floor(-left / r.Seconds) : 0;
                    int units = Math.Min(slot.Amount, Math.Min(due, MaximumUnits - work));
                    if (units < due && units < slot.Amount) return null;
                    slot.CookLeft = (float)(due == 0 ? left : r.Seconds - (-left % r.Seconds));
                    slot.Cooking = true; slot.Amount -= units; work += units; cooked += units;
                    if (slot.Amount > 0) s.Progress[InputClockKey(slot.Uid)] = slot.CookLeft;
                }
                s.Progress.Remove(r.Key);
                if (cooked < 1) continue;
                int amount = Whole(s, r.Key, cooked * r.Amount * Gain(s, "Output"));
                outputs[r.Output] = checked((outputs.TryGetValue(r.Output, out var old) ? old : 0) + amount); stackLimits[r.Output] = r.MaxStack;
            }
            if (charcoal > 0) { outputs[charcoalId] = charcoal; stackLimits[charcoalId] = charcoalMax; }
            foreach (var output in outputs)
            {
                int left = output.Value, limit = stackLimits[output.Key];
                foreach (var slot in slots)
                    if (slot.Position >= firstOutput && slot.Position < firstOutput + outputSlots && slot.Id == output.Key && slot.Amount > 0 && slot.Eligible && slot.Skin == 0 && string.IsNullOrEmpty(slot.Name) && string.IsNullOrEmpty(slot.Text))
                    { int n = Math.Min(left, Math.Max(0, limit - slot.Amount)); slot.Amount += n; left -= n; }
                for (int pos = firstOutput; left > 0 && pos < firstOutput + outputSlots; pos++)
                {
                    var existing = slots.FirstOrDefault(x => x.Position == pos && x.Amount > 0); if (existing != null) continue;
                    int n = Math.Min(left, limit); slots.Add(new Slot { Id = output.Key, Amount = n, Position = pos }); left -= n;
                }
                if (left > 0) return null;
            }
            slots.RemoveAll(x => x.Amount <= 0);
            return new CookPlan { State = s, Slots = slots, Exhausted = fuel.Amount == 0 };
        }
        private void Tick(Live live)
        {
            var oven = live.Oven; var s = store.Facilities[live.Id];
            if (s.Status != "world") { oven.StopCooking(); return; }
            double elapsed = Math.Min(2, Time.realtimeSinceStartup - live.Last); live.Last = Time.realtimeSinceStartup;
            var fuel = oven.FindBurnable(); if (fuel == null) { oven.StopCooking(); return; }
            if (!Plain(fuel) || fuel.info.shortname != "wood") { oven.StopCooking(); return; }
            var burn = fuel.info.ItemModBurnable; if (burn == null) { oven.StopCooking(); return; }
            var inputs = new List<RecipeInput>();
            foreach (var item in oven.inventory.itemList)
            {
                if (item.position < oven.fuelSlots || item.position >= oven.fuelSlots + oven.inputSlots || !Plain(item)) continue;
                string name = item.info.shortname;
                if (s.Kind == "small.oil.refinery" ? name != "crude.oil" : name != "metal.ore" && name != "sulfur.ore" && name != "hq.metal.ore") continue;
                var recipe = item.info.ItemModCookable;
                if (recipe == null || recipe.becomeOnCooked == null || recipe.cookTime <= 0 || recipe.amountOfBecome <= 0 || inputs.Any(x => x.Input == item.info.itemid)) continue;
                inputs.Add(new RecipeInput { Input = item.info.itemid, Output = recipe.becomeOnCooked.itemid, Key = name, Seconds = recipe.cookTime, Amount = (decimal)recipe.amountOfBecome, MaxStack = recipe.becomeOnCooked.stackable });
            }
            var plan = PlanCook(s, Capture(oven.inventory), inputs, fuel.info.itemid, burn.fuelAmount, oven.inventory.temperature / 200d,
                oven.allowByproductCreation && burn.byproductItem != null ? burn.byproductItem.itemid : 0, burn.byproductItem?.stackable ?? 0, burn.byproductAmount, burn.byproductChance, oven.fuelSlots, (oven.fuelSlots + oven.inputSlots), oven.outputSlots, elapsed, oven.smeltSpeed);
            if (plan == null) { oven.StopCooking(); return; }
            var prepared = Copy(s); prepared.Status = "review"; prepared.Fingerprint = InventoryHash(oven);
            if (!Put(prepared)) { oven.StopCooking(); return; }
            bool applied = false;
            try
            {
                mutating = true;
                ApplySlots(oven.inventory, plan.Slots); applied = true;
                plan.State.Fingerprint = InventoryHash(oven);
                if (!Put(plan.State)) throw new IOException("Cook completion not durable");
                oven.SendNetworkUpdate(); if (plan.Exhausted) oven.StopCooking();
            }
            catch (Exception e) { oven.StopCooking(); PrintError("Cook held " + s.Id + " applied=" + applied + ": " + e.Message); }
            finally { mutating = false; }
        }
        private static void ApplySlots(ItemContainer inventory, List<Slot> desired)
        {
            var items = inventory.itemList.ToArray();
            foreach (var slot in desired)
            {
                var actual = items.FirstOrDefault(x => x.uid.Value == slot.Uid && slot.Uid != 0);
                if (actual == null)
                {
                    actual = ItemManager.CreateByItemID(slot.Id, slot.Amount);
                    if (actual == null) throw new IOException("Output creation failed");
                    if (!actual.MoveToContainer(inventory, slot.Position, false)) { actual.Remove(); throw new IOException("Output rejected"); }
                }
                else
                {
                    actual.amount = slot.Amount; actual.fuel = slot.Fuel;
                    if (slot.Cooking) { actual.cookTimeLeft = slot.CookLeft; actual.SetFlag(Item.Flag.Cooking, true); }
                    if (slot.Burning) actual.SetFlag(Item.Flag.OnFire, true);
                    actual.MarkDirty();
                }
            }
            foreach (var item in items) if (!desired.Any(x => x.Uid == item.uid.Value)) item.Remove();
        }
        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (!(entity is BaseOven oven) || !Access(player, oven)) return;
            views[player.userID] = new View { Oven = oven }; DrawEntry(player);
        }
        private void OnPlayerLootEnd(PlayerLoot loot) { var p = loot?.GetComponent<BasePlayer>(); if (p != null) Close(p); }
        private void OnPlayerDisconnected(BasePlayer p, string reason) { Close(p); }
        private void OnPlayerDeath(BasePlayer p, HitInfo info) { Close(p); }
        private void Close(BasePlayer p) { if (p == null) return; views.Remove(p.userID); CuiHelper.DestroyUi(p, Panel); CuiHelper.DestroyUi(p, Entry); }
        private void DrawEntry(BasePlayer p)
        {
            CuiHelper.DestroyUi(p, Entry); var ui = new CuiElementContainer();
            ui.Add(new CuiButton { Button = { Color = "0.26 0.41 0.25 1", Command = "furnaceprogression.ui open" }, Text = { Text = Message(p, "Upgrade"), FontSize = 16, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "185 -300", OffsetMax = "325 -265" } }, "Overlay", Entry); CuiHelper.AddUi(p, ui);
        }
        private static string Point(float x, float y) => x.ToString("0.###", CultureInfo.InvariantCulture) + " " + y.ToString("0.###", CultureInfo.InvariantCulture);
        private static CuiRectTransformComponent Rect(float x, float y, float width, float height) => new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = Point(x, -y - height), OffsetMax = Point(x + width, -y) };
        private static void UiLabel(CuiElementContainer ui, string parent, string text, float x, float y, float width, float height, int size = 16, TextAnchor align = TextAnchor.MiddleLeft, string color = "0.92 0.93 0.91 1") => ui.Add(new CuiLabel { Text = { Text = text, FontSize = size, Align = align, Color = color }, RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = Point(x, -y - height), OffsetMax = Point(x + width, -y) } }, parent);
        private static void UiBlock(CuiElementContainer ui, string parent, string name, float x, float y, float width, float height, string color) => ui.Add(new CuiPanel { Image = { Color = color }, RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = Point(x, -y - height), OffsetMax = Point(x + width, -y) } }, parent, name);
        private static void UiButton(CuiElementContainer ui, string parent, string text, string command, float x, float y, float width, float height, string color, int size = 16) => ui.Add(new CuiButton { Button = { Color = color, Command = command }, Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = Point(x, -y - height), OffsetMax = Point(x + width, -y) } }, parent);
        private static void MaterialIcon(CuiElementContainer ui, string parent, Material material, int index)
        {
            string tile = parent + ".material" + index;
            UiBlock(ui, parent, tile, 16 + index * 76, 44, 68, 68, "0.22 0.24 0.23 1");
            ui.Add(new CuiElement { Name = CuiHelper.GetGuid(), Parent = tile, Components = { new CuiImageComponent { ItemId = ItemManager.FindItemDefinition(material.Shortname).itemid, SkinId = 0 }, Rect(10, 1, 48, 48) } });
            string number = material.Amount.ToString("N0", CultureInfo.InvariantCulture);
            UiLabel(ui, tile, number, 0, 47, 68, 21, number.Length > 8 ? 11 : 14, TextAnchor.MiddleCenter);
        }
        private Level NextLevel(State state, string kind, string route)
        {
            if (!settings.Facilities.TryGetValue(kind, out var f) || !f.Tracks.TryGetValue(route, out var levels)) return null;
            if (state == null || !state.Levels.TryGetValue(route, out var id)) return levels.FirstOrDefault();
            int index = levels.FindIndex(x => x.Id == id); return index < 0 || index + 1 >= levels.Count ? null : levels[index + 1];
        }
        private static string Quote(Level level) => JsonConvert.SerializeObject(level);
        private Level VisibleLevel(View view, string kind, string route)
        {
            var next = NextLevel(StateOf(view.Oven), kind, route);
            return next != null && view.LevelQuotes.TryGetValue(route, out string shown) && Quote(next) == shown ? next : null;
        }
        private void Draw(BasePlayer p, View view)
        {
            if (!Access(p, view.Oven)) { Close(p); return; }
            var state = StateOf(view.Oven); if (state != null && state.Status != "world") { Say(p, "NeedsReview"); return; }
            view.Nonce = Guid.NewGuid().ToString("N"); view.Quote = JsonConvert.SerializeObject(settings.Facilities[Kind(view.Oven.ShortPrefabName)]); view.LevelQuotes.Clear();
            CuiHelper.DestroyUi(p, Panel); var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = "0.09 0.10 0.10 0.98" }, CursorEnabled = true, RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = Point(-UiWidth / 2f, -UiHeight / 2f), OffsetMax = Point(UiWidth / 2f, UiHeight / 2f) } }, "Overlay", Panel);
            UiLabel(ui, Panel, Message(p, "Title"), 32, 12, 640, 30, 22);
            UiLabel(ui, Panel, Message(p, "Subtitle"), 32, 42, 680, 20, 12, color: "0.66 0.7 0.66 1");
            UiButton(ui, Panel, "×", "furnaceprogression.ui close", 692, 12, 36, 30, "0.16 0.18 0.17 1", 20);
            for (int i = 0; i < Routes.Length; i++)
            {
                string route = Routes[i], row = Panel + ".row" + i;
                var next = NextLevel(state, Kind(view.Oven.ShortPrefabName), route); decimal current = state == null ? 1 : Gain(state, route);
                UiBlock(ui, Panel, row, 32, 72 + i * (UiRowHeight + UiRowGap), 696, UiRowHeight, "0.14 0.16 0.15 1");
                UiLabel(ui, row, Message(p, route), 16, 10, 210, 26);
                string effect = Message(p, "Multiplier", current.ToString("0.####", CultureInfo.InvariantCulture));
                if (next != null) effect += " → " + Message(p, "Multiplier", next.Multiplier.ToString("0.####", CultureInfo.InvariantCulture));
                UiLabel(ui, row, effect, 236, 10, 444, 26, 16, TextAnchor.MiddleRight, "0.72 0.84 0.65 1");
                if (next != null)
                {
                    view.LevelQuotes[route] = Quote(next);
                    for (int m = 0; m < next.Materials.Count; m++) MaterialIcon(ui, row, next.Materials[m], m);
                    UiLabel(ui, row, Message(p, "Coins", next.Coins.ToString("#,0.##", CultureInfo.InvariantCulture)), 268, 44, 256, 68, 16, TextAnchor.MiddleCenter);
                }
                UiButton(ui, row, Message(p, next == null ? "Max" : "Upgrade"), next == null ? "" : "furnaceprogression.ui buy " + view.Nonce + " " + route, 548, 52, 132, 52, next == null ? "0.2 0.22 0.2 1" : "0.28 0.44 0.27 1");
            }
            CuiHelper.AddUi(p, ui);
        }
        [ConsoleCommand("furnaceprogression.ui")]
        private void Ui(ConsoleSystem.Arg arg)
        {
            var p = arg.Player(); if (p == null || !views.TryGetValue(p.userID, out var view)) return;
            string action = arg.GetString(0);
            if (action == "close") { view.Nonce = null; CuiHelper.DestroyUi(p, Panel); return; }
            if (action == "open") { Draw(p, view); return; }
            if (action != "buy" || arg.GetString(1) != view.Nonce || !Routes.Contains(arg.GetString(2)) || !Access(p, view.Oven)) return;
            string route = arg.GetString(2); var level = VisibleLevel(view, Kind(view.Oven.ShortPrefabName), route);
            if (level == null || view.Quote != JsonConvert.SerializeObject(settings.Facilities[Kind(view.Oven.ShortPrefabName)])) { Draw(p, view); return; }
            view.Nonce = null;
            if (commands.Count >= settings.MaximumQueuedCommands) { Say(p, "QueueBusy"); return; }
            string expected = view.LevelQuotes[route]; commands.Enqueue(() => { Upgrade(p, view.Oven, route, expected); if (views.TryGetValue(p.userID, out var current)) Draw(p, current); });
        }
        private State NewState(BaseOven oven)
        {
            var pos = oven.transform.position;
            return new State { Id = Guid.NewGuid().ToString("N"), Kind = Kind(oven.ShortPrefabName), Entity = oven.net.ID.Value, Owner = oven.OwnerID, Skin = oven.skinID, ContainerUid = oven.inventory.uid.Value, X = pos.x, Y = pos.y, Z = pos.z, Fingerprint = InventoryHash(oven) };
        }
        private bool Balance(ulong player, out decimal amount) { amount = 0; return Economics != null && Economics.IsLoaded && AccountSnapshot.TryNumber(Economics.Call("Balance", player.ToString(CultureInfo.InvariantCulture)), out amount); }
        private bool WriteOperation(Operation op, State state)
        {
            var values = new Dictionary<string, object> { { "operation:" + op.Id, op } };
            if (state != null) values["facility:" + state.Id] = state;
            bool ok = store.Write(values); if (ok) commits++; return ok;
        }
        private void Upgrade(BasePlayer p, BaseOven oven, string route, string quote)
        {
            if (!Access(p, oven)) return;
            var state = StateOf(oven); if (state != null && state.Status != "world") return;
            var level = NextLevel(state, Kind(oven.ShortPrefabName), route);
            if (level == null || Quote(level) != quote || store.Operations.Count >= MaximumOperations || state == null && store.Facilities.Count >= MaximumFacilities) return;
            var need = level.Materials.ToDictionary(m => ItemManager.FindItemDefinition(m.Shortname).itemid, m => m.Amount);
            var sources = new List<Slot>();
            foreach (var item in p.inventory.containerMain.itemList)
            {
                if (!Plain(item) || sourceItems.ContainsKey(item.uid.Value) || !need.TryGetValue(item.info.itemid, out int left) || left <= 0) continue;
                sources.Add(new Slot { Uid = item.uid.Value, Id = item.info.itemid, Amount = item.amount, Position = item.position }); need[item.info.itemid] = Math.Max(0, left - item.amount);
            }
            if (sources.Count > 24) { Say(p, "Consolidate"); return; }
            if (need.Values.Any(n => n > 0)) { Say(p, "MaterialsMissing"); return; }
            if (!Balance(p.userID, out decimal before) || before < level.Coins) { Say(p, "PaymentUnavailable"); return; }
            bool fresh = state == null; state = state ?? NewState(oven);
            var target = Copy(state); target.Levels[route] = level.Id; target.Multipliers[route] = level.Multiplier;
            var op = new Operation { Id = Guid.NewGuid().ToString("N"), Facility = state.Id, Kind = "upgrade", Phase = "prepared", Player = p.userID, Track = route, Level = level.Id, Fee = level.Coins, Before = before, Target = target, Sources = sources, Materials = Copy(level.Materials), BeforeInventory = InventoryHash(oven) };
            var held = Copy(state); held.Status = "review";
            if (!WriteOperation(op, held)) { Say(p, "SaveFailed"); return; }
            if (fresh) Track(oven, state.Id);
            heldPlayers.Add(p.userID); foreach (var input in sources) sourceItems[input.Uid] = op;
            try
            {
                if (level.Coins > 0)
                {
                    object result = Economics.Call("Withdraw", p.UserIDString, (double)level.Coins);
                    if (!(result is bool ok && ok))
                    {
                        if (Balance(p.userID, out decimal same) && same == before) { CancelUpgrade(op, state); Say(p, "PaymentFailed"); return; }
                        throw new IOException("Unknown withdrawal outcome");
                    }
                    Economics.Call("OnServerSave");
                    if (!AccountSnapshot.Matches(Path.Combine(Interface.Oxide.DataDirectory, "Economics.json"), new Dictionary<string, decimal> { { p.UserIDString, before - level.Coins } }, out long bytes)) throw new IOException("Withdrawal not durably confirmed");
                    accountBytes += bytes;
                }
                op.Phase = "applying"; if (!WriteOperation(op, null)) throw new IOException("Paid receipt not durable");
                ApplyUpgrade(p, oven, op);
            }
            catch (Exception e) { op.Phase = "review"; op.Detail = e.Message; WriteOperation(op, null); oven.StopCooking(); Say(p, "UpgradeReview"); PrintError("Upgrade " + op.Id + " held: " + e); }
        }
        private void ApplyUpgrade(BasePlayer p, BaseOven oven, Operation op)
        {
            var need = op.Materials.ToDictionary(m => ItemManager.FindItemDefinition(m.Shortname).itemid, m => m.Amount);
            foreach (var source in op.Sources)
            {
                var item = p.inventory.containerMain.itemList.FirstOrDefault(x => x.uid.Value == source.Uid);
                if (item == null || item.amount != source.Amount || item.info.itemid != source.Id || !Plain(item)) throw new IOException("Reserved material changed");
            }
            mutating = true;
            try
            {
                foreach (var source in op.Sources)
                {
                    var item = p.inventory.containerMain.itemList.First(x => x.uid.Value == source.Uid);
                    int consumed = Math.Min(need[source.Id], source.Amount); need[source.Id] -= consumed;
                    item.RemoveFromContainer(); item.Remove();
                    int change = source.Amount - consumed;
                    if (change > 0)
                    {
                        var returned = ItemManager.CreateByItemID(source.Id, change);
                        if (returned == null) throw new IOException("Material change allocation failed");
                        if (!returned.MoveToContainer(p.inventory.containerMain, source.Position, false)) { returned.Drop(p.GetDropPosition(), p.GetDropVelocity()); }
                    }
                }
                var target = Copy(op.Target); target.Fingerprint = InventoryHash(oven); target.Status = "world";
                op.Phase = "done"; op.AfterInventory = target.Fingerprint;
                if (!WriteOperation(op, target)) throw new IOException("Upgrade completion not durable");
                heldPlayers.Remove(p.userID);
            }
            finally { mutating = false; }
        }
        private void CancelUpgrade(Operation op, State before)
        {
            op.Phase = "cancelled";
            if (!WriteOperation(op, before)) return;
            heldPlayers.Remove(op.Player); foreach (var s in op.Sources) sourceItems.Remove(s.Uid);
        }
        private Transfer BeginTransfer(BasePlayer p, BaseOven oven, string kind)
        {
            var current = StateOf(oven);
            if (current == null) return null;
            if (!Available() || current.Status != "world" || transfer != null || (p == null || p.userID == 0) || store.Operations.Count >= MaximumOperations && !store.Operations.ContainsKey(current.Id)) throw new IOException("Facility cannot be moved now");
            var packed = Copy(current); packed.Status = "packed"; packed.Entity = 0; packed.ItemUid = 0; packed.Revision = checked(packed.Revision + 1); packed.Skin = oven.skinID;
            var op = new Operation { Id = current.Id, Facility = current.Id, Kind = kind, Phase = "prepared", Player = p.userID, Target = packed };
            var held = Copy(current); held.Status = "review";
            if (!WriteOperation(op, held)) throw new IOException("Move preparation not durable");
            transfer = new Transfer { Oven = oven, Player = p, Packed = packed, Operation = op }; return transfer;
        }
        private static string CarrierShortname(BaseOven oven) => oven.ShortPrefabName == "industrial.furnace.large" ? "industrial.furnace.large" : Kind(oven.ShortPrefabName);
        private bool Stamp(Transfer move, Item item)
        {
            if (move == null || item == null || move.Item != null || Kind(item.info.shortname) != move.Packed.Kind || move.Oven?.ShortPrefabName == "industrial.furnace.large" && item.info.shortname != "industrial.furnace.large" || item.amount != 1 || !string.IsNullOrEmpty(item.text)) return false;
            move.Packed.ItemUid = item.uid.Value; move.Operation.Target = move.Packed; move.Operation.Phase = "applying";
            if (!WriteOperation(move.Operation, move.Packed)) return false;
            item.text = store.Token(move.Packed); item.skin = move.Packed.Skin; item.MarkDirty(); move.Item = item; carriers[move.Packed.Id] = item; return true;
        }
        private void CompleteTransfer(Transfer move)
        {
            if (move?.Item == null) throw new IOException("Missing portable carrier");
            move.Operation.Phase = "done";
            if (!WriteOperation(move.Operation, null)) throw new IOException("Move completion not durable");
            move.Committed = true;
        }
        private static void PickupCheckPostfix(BaseOven __instance, BasePlayer __0, ref bool __result)
        {
            var h = host; if (!__result || h?.StateOf(__instance) == null) return;
            try { h.BeginTransfer(__0, __instance, "pickup"); }
            catch (Exception e) { __result = false; h.PrintWarning(e.Message); }
        }
        private static void PickupItemPrefix(BaseCombatEntity __instance, Item __0, BasePlayer __1)
        {
            var h = host; if (h?.transfer == null || !ReferenceEquals(h.transfer.Oven, __instance)) return;
            if (!h.Stamp(h.transfer, __0)) { __0?.Remove(); throw new IOException("Portable furnace identity could not be saved"); }
        }
        private static void PickupDonePostfix(BaseCombatEntity __instance)
        {
            var h = host; if (h?.transfer == null || !ReferenceEquals(h.transfer.Oven, __instance)) return;
            try { h.CompleteTransfer(h.transfer); } finally { h.transfer = null; }
        }
        private static bool RemovePrefix(object[] __args, ref bool __result, out Transfer __state)
        {
            __state = null; var h = host;
            if (h == null || __args.Length != 5 || !(__args[1] is BaseOven oven) || h.StateOf(oven) == null) return true;
            if (__args[2].ToString() != "Normal") { __result = false; return false; }
            try { __state = h.BeginTransfer(__args[0] as BasePlayer, oven, "remove"); return true; }
            catch (Exception e) { h.PrintWarning(e.Message); __result = false; return false; }
        }
        private static void RemoveItemPostfix(int __0, ref Item __result)
        {
            var h = host; var t = h?.transfer;
            if (t == null || !t.InRefund || t.Operation.Kind != "remove" || __result == null || Kind(__result.info.shortname) != t.Packed.Kind) return;
            if (t.Item != null || !h.Stamp(t, __result)) { __result.Remove(); __result = null; throw new IOException("Unexpected RemoverTool furnace refund"); }
        }
        private void OnNormalRemovedEntity(BasePlayer player, BaseEntity entity)
        {
            var move = transfer;
            if (move == null || move.Committed || move.Operation.Kind != "remove" || !ReferenceEquals(move.Oven, entity)) return;
            if (move.Item == null)
            {
                Item item;
                move.InRefund = true;
                try { item = ItemManager.CreateByItemID(ItemManager.FindItemDefinition(CarrierShortname(move.Oven)).itemid, 1, move.Packed.Skin); }
                finally { move.InRefund = false; }
                // CreateByItemID postfix stamps this item before GiveItem can merge it.
                if (item == null || move.Item == null) throw new IOException("Missing upgraded furnace refund");
                player.GiveItem(item);
            }
            CompleteTransfer(move);
        }
        private static void RefundPrefix(BaseEntity __1) { var t = host?.transfer; if (t != null && ReferenceEquals(t.Oven, __1)) t.InRefund = true; }
        private static Exception RefundFinalizer(Exception __exception) { if (host?.transfer != null) host.transfer.InRefund = false; return __exception; }
        private static void NormalRemovePrefix(BasePlayer __0, BaseEntity __1) { host?.OnNormalRemovedEntity(__0, __1); }
        private static Exception PickupFinalizer(Exception __exception)
        {
            var h = host; if (h?.transfer != null && h.transfer.Operation.Kind == "pickup")
            { var t = h.transfer; h.transfer = null; h.Hold(h.store.Facilities[t.Packed.Id], "Interrupted pickup; check original entity and portable item"); }
            return __exception;
        }
        private static Exception RemoveFinalizer(Exception __exception, bool __result, Transfer __state)
        {
            var h = host; if (h == null || __state == null) return __exception;
            try
            {
                if (__exception != null || !__result || !__state.Committed)
                {
                    if (__state.Item == null && __state.Oven != null && !__state.Oven.IsDestroyed)
                    {
                        var old = Copy(h.store.Facilities[__state.Packed.Id]); old.Status = "world";
                        // The original entity and revision survive a refused remove.
                        old.Revision = __state.Packed.Revision - 1; __state.Operation.Phase = "cancelled";
                        h.WriteOperation(__state.Operation, old);
                    }
                    else h.Hold(h.store.Facilities[__state.Packed.Id], "Incomplete remove transfer");
                }
            }
            finally { h.transfer = null; }
            return __exception;
        }
        private object CanStackItem(Item a, Item b) => Marked(a) || Marked(b) || sourceItems.ContainsKey(a?.uid.Value ?? 0) || sourceItems.ContainsKey(b?.uid.Value ?? 0) ? (object)false : null;
        private object CanCombineDroppedItem(DroppedItem a, DroppedItem b) => Marked(a?.item) || Marked(b?.item) ? (object)false : null;
        private static bool SplitPrefix(Item __instance, ref Item __result)
        { var h = host; if (Marked(__instance) || h != null && h.sourceItems.ContainsKey(__instance.uid.Value)) { __result = null; return false; } return true; }
        private static void MaxStackPostfix(Item __instance, ref int __result) { if (Marked(__instance)) __result = 1; }
        private object CanMoveItem(Item item, PlayerInventory inventory, ItemContainerId target, int slot, int amount)
        {
            if (mutating) return null;
            if (sourceItems.ContainsKey(item?.uid.Value ?? 0) || inventory?.GetBaseEntity() is BasePlayer p && heldPlayers.Contains(p.userID)) return false;
            return null;
        }
        private object OnItemAction(Item item, string action, BasePlayer p) => Marked(item) && action != "drop" || sourceItems.ContainsKey(item?.uid.Value ?? 0) || p != null && heldPlayers.Contains(p.userID) ? (object)false : null;
        private object CanRecycle(Item item, Recycler recycler) => Marked(item) || sourceItems.ContainsKey(item?.uid.Value ?? 0) ? (object)false : null;
        private object CanBeRecycled(Item item, Recycler recycler) => CanRecycle(item, recycler);
        private object OnItemRecycle(Item item, Recycler recycler) => CanRecycle(item, recycler);
        private object OnItemSkinChange(int inventoryId, Item item, RepairBench bench, BasePlayer player) => Marked(item) ? (object)false : null;
        private void OnItemAddedToContainer(ItemContainer container, Item item) { if (!mutating && ready) Observe(item); }
        private void OnItemDropped(Item item, BaseEntity entity) { if (!mutating && ready) Observe(item); }
        private void Observe(Item item)
        {
            if (!Marked(item) || !Current() || !store.Identify(item.text, out var s) || s.Status != "packed") return;
            if (s.ItemUid != item.uid.Value || carriers.TryGetValue(s.Id, out var prior) && prior != null && prior.amount > 0 && !prior.IsRemoved() && !ReferenceEquals(prior, item)) { Hold(s, "Duplicate/unregistered portable carrier"); return; }
            carriers[s.Id] = item;
        }
        private object CanBuild(Planner planner, Construction prefab, Construction.Target target)
        {
            var item = planner?.GetItem(); if (!Marked(item)) return null;
            if (!Available() || !store.Identify(item.text, out var s) || s.Status != "packed" || s.ItemUid != item.uid.Value || item.amount != 1) return false;
            return null;
        }
        private void OnEntityBuilt(Planner planner, GameObject gameObject)
        {
            var item = planner?.GetItem(); var oven = gameObject?.ToBaseEntity() as BaseOven;
            if (!Marked(item) || oven == null || !Current()) return;
            if (!store.Identify(item.text, out var s) || s.Status != "packed" || s.ItemUid != item.uid.Value || s.Kind != Kind(oven.ShortPrefabName)) { oven.StopCooking(); return; }
            var target = Copy(s); var pos = oven.transform.position;
            target.Status = "world"; target.Entity = oven.net.ID.Value; target.ContainerUid = oven.inventory.uid.Value; target.ItemUid = 0; target.Owner = oven.OwnerID; target.X = pos.x; target.Y = pos.y; target.Z = pos.z; target.Revision = checked(target.Revision + 1); target.Fingerprint = InventoryHash(oven); target.Banks.Clear();
            if (!Put(target)) { oven.StopCooking(); return; }
            carriers.Remove(s.Id); Track(oven, s.Id);
        }
        private static bool RestorePrefix(MethodBase __originalMethod, object __instance, object[] __args, ref Item __result, out RestoreContext __state)
        {
            __state = null; var h = host;
            if (h == null || !h.ready || !h.Current() || !h.restores.TryGetValue(__originalMethod, out var contract)) return true;
            object snapshot = contract.Argument ? __args[0] : __instance;
            string token = contract.Text.GetValue(snapshot) as string;
            if (token == null || !token.StartsWith(Marker, StringComparison.Ordinal)) return true;
            int quantity = contract.Argument ? (int)contract.CountField.GetValue(snapshot) : (int)contract.CountProperty.GetValue(snapshot, null);
            if (!contract.Argument && __args.Length == 2 && (int)__args[1] != -1) quantity = (int)__args[1];
            if (quantity != 1) return true;
            if (!h.store.Identify(token, out var s) || s.Status != "packed" || h.carriers.TryGetValue(s.Id, out var old) && old != null && old.amount > 0 && old.IsValid() && !old.IsRemoved()) return true;
            if (h.store.Operations.Count >= MaximumOperations && !h.store.Operations.ContainsKey(s.Id)) return true;
            var op = new Operation { Id = s.Id, Kind = "restore", Facility = s.Id, Phase = "prepared", Target = Copy(s) };
            var held = Copy(s); held.Status = "review";
            if (!h.WriteOperation(op, held)) return true;
            __state = new RestoreContext { State = s, Operation = op }; return true;
        }
        private static void RestorePostfix(RestoreContext __state, Item __result)
        {
            var h = host; if (__state == null || h == null) return;
            if (__result == null || Kind(__result.info.shortname) != __state.State.Kind || __result.amount != 1) return;
            var next = Copy(__state.State); next.ItemUid = __result.uid.Value; next.Revision = checked(next.Revision + 1);
            __state.Operation.Phase = "done"; __state.Operation.Target = next;
            if (!h.WriteOperation(__state.Operation, next)) return;
            __result.text = h.store.Token(next); __result.MarkDirty(); h.carriers[next.Id] = __result;
        }
        [ConsoleCommand("furnaceprogression.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            if (arg.GetString(0) == "probe")
            {
                if (!Available() || commands.Count >= settings.MaximumQueuedCommands) { arg.ReplyWith("Probe unavailable or command queue full"); return; }
                var clock = System.Diagnostics.Stopwatch.StartNew();
                commands.Enqueue(() => { probesCompleted++; lastProbeMs = clock.Elapsed.TotalMilliseconds; });
                arg.ReplyWith("Shared-budget probe queued; no inventory or account changes"); return;
            }
            arg.ReplyWith("enabled=" + (settings?.Enabled ?? false) + " ready=" + ready + " currentMap=" + Current() + " loading=" + loading + " scanning=" + (discovery != null) + " restoring=" + (initialStates != null || initialOperations != null) + " stopping=" + stopping + " scannedEntities=" + discoveryEntities + " scannedItems=" + discoveryItemVisits + " budgetAttempts=" + budgetAttempts + " budgetGrants=" + budgetGrants + " probesCompleted=" + probesCompleted + " lastProbeMs=" + lastProbeMs.ToString("0.###", CultureInfo.InvariantCulture) + " restorationAdapters=" + restores.Count + " storageFailed=" + (store?.Failed ?? true) + " facilities=" + (store?.Facilities.Count ?? 0) + " operations=" + (store?.Operations.Count ?? 0) + " queued=" + commands.Count + " active=" + cooking.Count + " cookVisits=" + cookVisits + " indexedLookups=" + lookups + " commits=" + commits + " accountBytes=" + accountBytes + " journalBytes=" + (store?.Journal.Bytes ?? 0) + " maxSliceMs=" + maxSliceMs.ToString("0.###", CultureInfo.InvariantCulture));
        }
        [ConsoleCommand("furnaceprogression.inspect")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin || store == null) return;
            string id = arg.GetString(0);
            if (store.Operations.TryGetValue(id, out var op)) arg.ReplyWith(JsonConvert.SerializeObject(op));
            else if (store.Facilities.TryGetValue(id, out var state)) arg.ReplyWith(JsonConvert.SerializeObject(state));
        }
        [ConsoleCommand("furnaceprogression.resolve")]
        private void Resolve(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin || !Current() || !ready) return;
            string id = arg.GetString(0), action = arg.GetString(1);
            if (!store.Facilities.TryGetValue(id, out var state) || state.Status != "review") return;
            // Explicit administrator acknowledgement; never creates items, charges or refunds.
            var live = ovens.Values.FirstOrDefault(v => v.Id == id);
            if (action == "accept-held")
            {
                if (live?.Oven != null && !live.Oven.IsDestroyed || !ulong.TryParse(arg.GetString(2), out ulong owner)) return;
                var player = BasePlayer.FindByID(owner); if (player == null) return;
                var candidates = new List<Item>();
                foreach (var container in new[] { player.inventory.containerMain, player.inventory.containerBelt, player.inventory.containerWear })
                    foreach (var item in container.itemList) if (Marked(item) && item.text == store.Token(state) && item.amount == 1 && Kind(item.info.shortname) == state.Kind) candidates.Add(item);
                var pending = store.Operations.Values.Where(o => o.Facility == id && o.Phase != "done" && o.Phase != "cancelled").Take(9).ToList();
                if (candidates.Count != 1 || pending.Count > 8 || pending.Any(o => o.Kind == "upgrade") || commands.Count >= settings.MaximumQueuedCommands) return;
                var carrier = candidates[0];
                if (carriers.TryGetValue(id, out var other) && other != null && !other.IsRemoved() && !ReferenceEquals(other, carrier)) return;
                commands.Enqueue(() =>
                {
                    if (carrier.IsRemoved() || !store.Identify(carrier.text, out var current) || current.Status != "review") return;
                    var next = Copy(current); next.Status = "packed"; next.Entity = 0; next.ItemUid = carrier.uid.Value; next.Revision = checked(next.Revision + 1);
                    var batch = new Dictionary<string, object> { { "facility:" + id, next } };
                    foreach (var old in pending) { var done = Copy(old); done.Phase = "done"; done.Detail = "Administrator reconciled portable carrier"; batch["operation:" + done.Id] = done; }
                    if (!store.Write(batch)) return;
                    carrier.text = store.Token(next); carrier.MarkDirty(); carriers[id] = carrier;
                    foreach (var old in pending) if (!store.Operations.Values.Any(o => o.Player == old.Player && o.Phase != "done" && o.Phase != "cancelled")) heldPlayers.Remove(old.Player);
                    PrintWarning("Administrator accepted portable carrier for " + id);
                });
                return;
            }
            if (action != "accept-current" || live?.Oven == null || live.Oven.IsDestroyed) { arg.ReplyWith("Use furnaceprogression.inspect, reconcile receipts/items/accounts, then resolve <facility> accept-current or accept-held <player>. No automatic replay/refund."); return; }
            if (commands.Count >= settings.MaximumQueuedCommands) return;
            commands.Enqueue(() => { var copy = Copy(store.Facilities[id]); copy.Status = "world"; copy.Fingerprint = InventoryHash(live.Oven); copy.Progress = CaptureCookTimes(live.Oven.inventory, new Dictionary<string, double>(), live.Oven.fuelSlots, live.Oven.fuelSlots + live.Oven.inputSlots); if (Put(copy)) PrintWarning("Administrator accepted current inventory for " + id); });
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
// BEGIN LOCAL FROZEN CHECKPOINT (generated; edit src/shared/FrozenJournalCheckpoint.cs)
// Pure-file checkpoint for row-array ledgers using RecordJournal's durable frame format.
// Snapshot text is UTF8, with an optional UTF8 BOM; output is UTF8 without BOM.
// Background work receives frozen read handles and immutable schema strings only. It never
// reads plugin instances, game objects, mutable ledgers or a publisher callback.
private static class FrozenJournalCheckpoint
{
    public const int MaximumRecordBytes = 1024 * 1024;
    public const int MaximumSnapshotValueBytes = 128 * MaximumRecordBytes; // Legacy pretty JSON can expand an otherwise legal <=1MiB compact row.
    public const long MaximumSegmentBytes = 64L * 1024 * 1024;
    public const long MaximumSnapshotBytes = 4L * 1024 * 1024 * 1024; // Explicit history capacity, not a native/API limit.
    private static readonly System.Text.Encoding Utf8 = new System.Text.UTF8Encoding(false, true);
    public const long MaximumOverlayBytes = 2L * MaximumSegmentBytes;
    public const int MaximumOverlayKeys = 262144, MaximumSnapshotRows = 1000000;
    public sealed class BusyException : System.IO.IOException
    { public BusyException(System.Exception inner) : base("A frozen checkpoint worker still holds the file lease.", inner) { } }
    public sealed class RowArray
    {
        public readonly string Property, Prefix, IdProperty;
        public RowArray(string property, string prefix, string idProperty)
        { Property = property; Prefix = prefix; IdProperty = idProperty; }
    }
    public sealed class Schema
    {
        public string SequenceProperty = "Sequence", ScopeProperty = "Epoch";
        public RowArray[] Arrays;
        public System.Collections.Generic.Dictionary<string, string> Metadata;
        public System.Collections.Generic.Dictionary<string, string> ExpectedHeaders;
    }
    internal sealed class Input : System.IDisposable
    {
        public System.IO.FileStream Stream;
        public long Length;
        public void Dispose() { Stream?.Dispose(); }
    }
    public sealed class Job
    {
        public readonly string Scope, OutputPath;
        public readonly long BaseSequence, Sequence;
        public volatile bool Cancelled, Completed;
        public string Error;
        public long Rows, JournalBytes, OutputBytes;
        internal long IndexBytes;
        public double Milliseconds;
        internal readonly Schema schema;
        internal readonly Input snapshot, previous, active;
        internal readonly System.IO.FileStream lease;
        internal Job(string scope, string output, long baseline, long sequence, Schema schema, Input snapshot, Input previous, Input active, System.IO.FileStream lease)
        { Scope = scope; OutputPath = output; BaseSequence = baseline; Sequence = sequence; this.schema = schema; this.snapshot = snapshot; this.previous = previous; this.active = active; this.lease = lease; }
        public void Cancel()
        {
            Cancelled = true;
            if (Completed) DeleteOwnOutput();
        }
        internal void DeleteOwnOutput() { try { if (System.IO.File.Exists(OutputPath)) System.IO.File.Delete(OutputPath); } catch { } }
    }
    private sealed class Overlay
    {
        public readonly System.Collections.Generic.Dictionary<string, byte[]> Values = new System.Collections.Generic.Dictionary<string, byte[]>(System.StringComparer.Ordinal);
        public readonly System.Collections.Generic.List<string> Order = new System.Collections.Generic.List<string>();
        public long Bytes;
        public void Put(string key, Newtonsoft.Json.Linq.JToken value)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None));
            if (bytes.Length > MaximumRecordBytes) throw new System.IO.InvalidDataException("Checkpoint record exceeds journal frame capacity.");
            if (Values.TryGetValue(key, out var old)) Bytes -= old.Length;
            else { if (Values.Count >= MaximumOverlayKeys) throw new System.IO.InvalidDataException("Checkpoint overlay key capacity exceeded."); Order.Add(key); }
            if (Bytes + bytes.Length > MaximumOverlayBytes) throw new System.IO.InvalidDataException("Checkpoint overlay byte capacity exceeded.");
            Values[key] = bytes; Bytes += bytes.Length;
        }
    }
    private static Schema FreezeSchema(Schema source)
    {
        if (source == null || source.Arrays == null || source.Arrays.Length == 0 || source.Arrays.Length > 32 || source.Metadata == null || source.ExpectedHeaders == null || source.Metadata.Count > 4096 || source.ExpectedHeaders.Count > 4096 ||
            string.IsNullOrEmpty(source.SequenceProperty) || string.IsNullOrEmpty(source.ScopeProperty)) throw new System.IO.InvalidDataException("Invalid frozen checkpoint schema.");
        var arrays = new RowArray[source.Arrays.Length]; var properties = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        var prefixes = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < arrays.Length; i++)
        {
            var row = source.Arrays[i];
            if (row == null || string.IsNullOrEmpty(row.Property) || string.IsNullOrEmpty(row.Prefix) || string.IsNullOrEmpty(row.IdProperty) || !properties.Add(row.Property) || row.Property == source.SequenceProperty || row.Property == source.ScopeProperty || !prefixes.Add(row.Prefix)) throw new System.IO.InvalidDataException("Invalid checkpoint row-array rule.");
            arrays[i] = new RowArray(row.Property, row.Prefix, row.IdProperty);
        }
        foreach (var pair in source.Metadata) if (string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.Value) || !properties.Add(pair.Value) || pair.Value == source.SequenceProperty || pair.Value == source.ScopeProperty || source.ExpectedHeaders.ContainsKey(pair.Value)) throw new System.IO.InvalidDataException("Invalid checkpoint metadata rule.");
        return new Schema { SequenceProperty = source.SequenceProperty, ScopeProperty = source.ScopeProperty, Arrays = arrays,
            Metadata = new System.Collections.Generic.Dictionary<string, string>(source.Metadata, System.StringComparer.Ordinal),
            ExpectedHeaders = new System.Collections.Generic.Dictionary<string, string>(source.ExpectedHeaders, System.StringComparer.Ordinal) };
    }
    private static Input OpenInput(string path, bool required, long limit = -1)
    {
        if (!System.IO.File.Exists(path))
        { if (required || limit > 0) throw new System.IO.FileNotFoundException("Checkpoint input is missing.", path); return null; }
        var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
            System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete, 65536, System.IO.FileOptions.SequentialScan);
        try
        {
            long length = stream.Length;
            if (limit >= 0 && length != limit) throw new System.IO.InvalidDataException("Journal byte length differs from acknowledged prefix.");
            return new Input { Stream = stream, Length = limit < 0 ? length : limit };
        }
        catch { stream.Dispose(); throw; }
    }
    public static Job Start(string snapshotPath, string previousPath, string activePath, string scope, long baseline, long sequence, long activeBytes, Schema schema)
    {
        if (string.IsNullOrEmpty(scope) || baseline < 0 || sequence < baseline || activeBytes < 0 || activeBytes > MaximumSegmentBytes) throw new System.IO.InvalidDataException("Invalid checkpoint input identity.");
        var frozen = FreezeSchema(schema);
        System.IO.FileStream lease = null; Input snapshot = null, previous = null, active = null;
        try
        {
            // The lease bounds workers across plugin reloads. Appends do not acquire it.
            try { lease = new System.IO.FileStream(snapshotPath + ".checkpoint.lock", System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
            catch (System.IO.IOException error) when ((error.HResult & 65535) == 11 || (error.HResult & 65535) == 32 || (error.HResult & 65535) == 33) { throw new BusyException(error); }
            snapshot = OpenInput(snapshotPath, true);
            if (snapshot.Length > MaximumSnapshotBytes) throw new System.IO.InvalidDataException("Snapshot input history byte capacity exceeded.");
            previous = OpenInput(previousPath, false); active = OpenInput(activePath, false, activeBytes);
            if (previous != null && previous.Length > MaximumSegmentBytes) throw new System.IO.InvalidDataException("Previous journal segment capacity exceeded.");
            var job = new Job(scope, snapshotPath + ".checkpoint." + System.Guid.NewGuid().ToString("N") + ".tmp", baseline, sequence, frozen, snapshot, previous, active, lease);
            if (!System.Threading.ThreadPool.QueueUserWorkItem(_ => Merge(job))) throw new System.IO.IOException("Cannot start checkpoint worker.");
            return job;
        }
        catch { snapshot?.Dispose(); previous?.Dispose(); active?.Dispose(); lease?.Dispose(); throw; }
    }
    public static void PublishSnapshot(Job job, string path, string backup)
    {
        if (job == null || !job.Completed || job.Cancelled || job.Error != null) throw new System.InvalidOperationException("Checkpoint result is unavailable.");
        if (System.IO.File.Exists(path)) System.IO.File.Replace(job.OutputPath, path, backup); else System.IO.File.Move(job.OutputPath, path);
    }
    public static void RemoveCoveredPrevious(string previousPath)
    { if (System.IO.File.Exists(previousPath)) System.IO.File.Delete(previousPath); }
    public static void RotateActive(string activePath, string previousPath)
    {
        if (System.IO.File.Exists(previousPath)) throw new System.IO.InvalidDataException("A third journal segment is forbidden.");
        if (System.IO.File.Exists(activePath)) System.IO.File.Move(activePath, previousPath);
        // Missing new active is a valid crash cut. The next append creates it at M+1.
    }
    private static void Check(Job job) { if (job.Cancelled) throw new System.OperationCanceledException("Frozen checkpoint cancelled."); }
    private static Newtonsoft.Json.Linq.JToken Parse(byte[] bytes)
    {
        using (var reader = new RecordReader(Utf8.GetString(bytes)))
            return Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Newtonsoft.Json.Linq.JToken>(reader);
    }
    private static RowArray RuleFor(Schema schema, string key)
    { foreach (var row in schema.Arrays) if (key.StartsWith(row.Prefix, System.StringComparison.Ordinal)) return row; return null; }
    private static string RowId(Newtonsoft.Json.Linq.JToken value, RowArray rule)
    {
        if (!(value is Newtonsoft.Json.Linq.JObject obj) || obj[rule.IdProperty]?.Type != Newtonsoft.Json.Linq.JTokenType.String) throw new System.IO.InvalidDataException("Invalid checkpoint row identity.");
        string id = (string)obj[rule.IdProperty];
        if (string.IsNullOrEmpty(id)) throw new System.IO.InvalidDataException("Empty checkpoint row identity.");
        return id;
    }
    private static Newtonsoft.Json.Linq.JToken ParseSnapshot(byte[] raw)
    {
        var value = Parse(raw);
        if (System.Text.Encoding.UTF8.GetByteCount(value.ToString(Newtonsoft.Json.Formatting.None)) > MaximumRecordBytes) throw new System.IO.InvalidDataException("Snapshot compact row/metadata exceeds journal frame capacity.");
        return value;
    }
    private static void Merge(Job job)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Check(job); var overlay = new Overlay(); long sequence = job.BaseSequence;
            System.Action<string, Newtonsoft.Json.Linq.JToken> apply = (key, value) =>
            {
                Check(job); var rule = RuleFor(job.schema, key);
                if (value == null || value.Type == Newtonsoft.Json.Linq.JTokenType.Null) throw new System.IO.InvalidDataException("Null checkpoint update is not supported by this schema.");
                if (rule != null) { if (key != rule.Prefix + RowId(value, rule)) throw new System.IO.InvalidDataException("Checkpoint journal key/row mismatch."); }
                else if (!job.schema.Metadata.ContainsKey(key)) throw new System.IO.InvalidDataException("Unknown checkpoint journal key.");
                overlay.Put(key, value);
            };
            if (job.previous != null) { sequence = Replay(job.previous.Stream, job.previous.Length, job.Scope, sequence, apply, false, () => Check(job)); job.JournalBytes += job.previous.Length; }
            if (job.active != null) { sequence = Replay(job.active.Stream, job.active.Length, job.Scope, sequence, apply, false, () => Check(job)); job.JournalBytes += job.active.Length; }
            if (sequence != job.Sequence) throw new System.IO.InvalidDataException("Frozen journal does not reach captured sequence.");
            using (var output = new System.IO.FileStream(job.OutputPath, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None, 65536))
            using (var bounded = new BoundedWriteStream(output))
            using (var text = new System.IO.StreamWriter(bounded, new System.Text.UTF8Encoding(false), 65536))
            using (var writer = new Newtonsoft.Json.JsonTextWriter(text))
            {
                WriteSnapshot(job, overlay, writer); writer.Flush(); text.Flush(); output.Flush(true); job.OutputBytes = output.Length;
            }
            Check(job);
        }
        catch (System.OperationCanceledException) { job.Cancelled = true; }
        catch (System.Exception error) { job.Error = error.ToString(); }
        finally
        {
            job.snapshot.Dispose(); job.previous?.Dispose(); job.active?.Dispose(); job.lease.Dispose();
            job.Milliseconds = watch.Elapsed.TotalMilliseconds;
            job.Completed = true; // Volatile release publishes the immutable result/metrics.
            if (job.Cancelled || job.Error != null) job.DeleteOwnOutput();
        }
    }
    private static void WriteSnapshot(Job job, Overlay overlay, Newtonsoft.Json.JsonTextWriter writer)
    {
        var cursor = new Cursor(job.snapshot.Stream, job.snapshot.Length, () => Check(job)); cursor.Expect('{'); writer.WriteStartObject();
        var properties = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal); bool first = true; long headerBytes = 0;
        while (!cursor.At('}'))
        {
            if (!first) cursor.Expect(','); first = false;
            var nameToken = Parse(cursor.Value(MaximumSnapshotValueBytes));
            if (nameToken?.Type != Newtonsoft.Json.Linq.JTokenType.String) throw new System.IO.InvalidDataException("Invalid snapshot property.");
            string name = (string)nameToken; headerBytes += System.Text.Encoding.UTF8.GetByteCount(name);
            if (headerBytes > MaximumOverlayBytes) throw new System.IO.InvalidDataException("Checkpoint header byte capacity exceeded.");
            if (!properties.Add(name) || properties.Count > 4096) throw new System.IO.InvalidDataException("Duplicate/oversized snapshot root.");
            cursor.Expect(':'); writer.WritePropertyName(name);
            RowArray array = null; foreach (var candidate in job.schema.Arrays) if (candidate.Property == name) { array = candidate; break; }
            if (array != null) { WriteRows(job, overlay, cursor, writer, array); continue; }
            byte[] raw = cursor.Value(MaximumSnapshotValueBytes); var value = ParseSnapshot(raw);
            headerBytes += System.Text.Encoding.UTF8.GetByteCount(value.ToString(Newtonsoft.Json.Formatting.None));
            if (headerBytes > MaximumOverlayBytes) throw new System.IO.InvalidDataException("Checkpoint metadata byte capacity exceeded.");
            if (name == job.schema.SequenceProperty)
            {
                if (value.Type != Newtonsoft.Json.Linq.JTokenType.Integer || (long)value != job.BaseSequence) throw new System.IO.InvalidDataException("Snapshot base sequence changed.");
                writer.WriteValue(job.Sequence); continue;
            }
            if (name == job.schema.ScopeProperty && (value.Type != Newtonsoft.Json.Linq.JTokenType.String || (string)value != job.Scope)) throw new System.IO.InvalidDataException("Snapshot epoch differs from frozen journal.");
            if (job.schema.ExpectedHeaders.TryGetValue(name, out string expected) && (value.Type != Newtonsoft.Json.Linq.JTokenType.String || (string)value != expected)) throw new System.IO.InvalidDataException("Frozen snapshot header changed.");
            foreach (var metadata in job.schema.Metadata)
                if (metadata.Value == name && overlay.Values.TryGetValue(metadata.Key, out var updated)) { raw = updated; overlay.Values.Remove(metadata.Key); break; }
            writer.WriteRawValue(System.Text.Encoding.UTF8.GetString(raw));
        }
        cursor.Expect('}'); cursor.End();
        if (!properties.Contains(job.schema.SequenceProperty) || !properties.Contains(job.schema.ScopeProperty)) throw new System.IO.InvalidDataException("Snapshot identity header missing.");
        foreach (var header in job.schema.ExpectedHeaders) if (!properties.Contains(header.Key)) throw new System.IO.InvalidDataException("Expected snapshot header missing.");
        foreach (var array in job.schema.Arrays) if (!properties.Contains(array.Property)) throw new System.IO.InvalidDataException("Snapshot row array missing.");
        // Older schemas can lack an optional metadata property, but no acknowledged key is lost.
        foreach (var metadata in job.schema.Metadata)
            if (overlay.Values.TryGetValue(metadata.Key, out var raw))
            { writer.WritePropertyName(metadata.Value); writer.WriteRawValue(System.Text.Encoding.UTF8.GetString(raw)); overlay.Values.Remove(metadata.Key); }
        if (overlay.Values.Count != 0) throw new System.IO.InvalidDataException("Unapplied checkpoint journal keys.");
        writer.WriteEndObject();
    }
    private static void WriteRows(Job job, Overlay overlay, Cursor cursor, Newtonsoft.Json.JsonTextWriter writer, RowArray rule)
    {
        cursor.Expect('['); writer.WriteStartArray(); bool first = true;
        var ids = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        while (!cursor.At(']'))
        {
            Check(job); if (!first) cursor.Expect(','); first = false;
            byte[] raw = cursor.Value(MaximumSnapshotValueBytes); string id = SnapshotRowId(raw, rule, out string json);
            if (!ids.Add(id) || !CountRow(job, id)) throw new System.IO.InvalidDataException("Duplicate/oversized checkpoint history.");
            string key = rule.Prefix + id;
            if (overlay.Values.TryGetValue(key, out var updated)) { json = Utf8.GetString(updated); overlay.Values.Remove(key); }
            writer.WriteRawValue(json);
        }
        cursor.Expect(']');
        foreach (string key in overlay.Order)
        {
            Check(job); if (!key.StartsWith(rule.Prefix, System.StringComparison.Ordinal) || !overlay.Values.TryGetValue(key, out var raw)) continue;
            string id = RowId(ParseSnapshot(raw), rule);
            if (!ids.Add(id) || !CountRow(job, id)) throw new System.IO.InvalidDataException("Duplicate/oversized appended checkpoint history.");
            writer.WriteRawValue(System.Text.Encoding.UTF8.GetString(raw)); overlay.Values.Remove(key);
        }
        writer.WriteEndArray();
    }
    private static string SnapshotRowId(byte[] raw, RowArray rule, out string json)
    {
        // Unchanged rows are copied verbatim. Validate JSON and its identifier without
        // materializing/re-serializing a full JToken tree for every historical row.
        int whitespace = 0; bool quoted = false, escaped = false;
        foreach (byte next in raw)
        {
            if (quoted) { if (escaped) escaped = false; else if (next == '\\') escaped = true; else if (next == '"') quoted = false; }
            else if (next == '"') quoted = true;
            else if (next == 32 || next == 9 || next == 10 || next == 13) whitespace++;
        }
        if (raw.Length - whitespace > MaximumRecordBytes) throw new System.IO.InvalidDataException("Snapshot compact row exceeds journal frame capacity.");
        json = Utf8.GetString(raw); string id = null; bool closed = false;
        using (var reader = new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(json)))
        {
            reader.DateParseHandling = Newtonsoft.Json.DateParseHandling.None;
            if (!reader.Read() || reader.TokenType != Newtonsoft.Json.JsonToken.StartObject) throw new System.IO.InvalidDataException("Snapshot row must be an object.");
            while (reader.Read())
            {
                if (reader.TokenType == Newtonsoft.Json.JsonToken.PropertyName && reader.Depth == 1 && (string)reader.Value == rule.IdProperty)
                {
                    if (!reader.Read() || reader.TokenType != Newtonsoft.Json.JsonToken.String || string.IsNullOrEmpty((string)reader.Value)) throw new System.IO.InvalidDataException("Invalid snapshot row identity.");
                    id = (string)reader.Value;
                }
                if (reader.TokenType == Newtonsoft.Json.JsonToken.EndObject && reader.Depth == 0)
                { closed = true; if (reader.Read()) throw new System.IO.InvalidDataException("Additional snapshot row content."); break; }
            }
        }
        if (!closed || id == null) throw new System.IO.InvalidDataException("Snapshot row identity/object incomplete.");
        return id;
    }
    internal sealed class BoundedWriteStream : System.IO.Stream
    {
        private readonly System.IO.Stream inner; private long written;
        internal BoundedWriteStream(System.IO.Stream inner) { this.inner = inner; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => written;
        public override long Position { get => written; set => throw new System.NotSupportedException(); }
        public override void Flush() { inner.Flush(); }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count < 0 || written > MaximumSnapshotBytes - count) throw new System.IO.InvalidDataException("Snapshot output history byte capacity exceeded.");
            inner.Write(buffer, offset, count); written += count;
        }
        public override int Read(byte[] buffer, int offset, int count) { throw new System.NotSupportedException(); }
        public override long Seek(long offset, System.IO.SeekOrigin origin) { throw new System.NotSupportedException(); }
        public override void SetLength(long value) { throw new System.NotSupportedException(); }
        // The outer FileStream owns fsync/disposal; closing the text writer cannot hide it.
    }
    private static bool CountRow(Job job, string id)
    {
        job.IndexBytes += System.Text.Encoding.UTF8.GetByteCount(id);
        return ++job.Rows <= MaximumSnapshotRows && job.IndexBytes <= MaximumOverlayBytes;
    }
    private sealed class Cursor
    {
        private readonly System.IO.Stream stream; private readonly long length; private readonly System.Action check;
        private readonly byte[] buffer = new byte[65536]; private int at, count; private long read;
        public Cursor(System.IO.Stream stream, long length, System.Action check)
        {
            this.stream = stream; this.length = length; this.check = check;
            if (Peek() == 0xef) { Take(); if (Take() != 0xbb || Take() != 0xbf) throw new System.IO.InvalidDataException("Invalid UTF8 snapshot BOM."); }
        }
        private int Peek()
        {
            if (at < count) return buffer[at];
            check(); if (read == length) return -1;
            count = stream.Read(buffer, 0, (int)System.Math.Min(buffer.Length, length - read)); at = 0;
            if (count == 0) throw new System.IO.EndOfStreamException("Frozen snapshot truncated."); read += count; return buffer[0];
        }
        private int Take() { int value = Peek(); if (value >= 0) at++; return value; }
        private void White() { while (Peek() == 32 || Peek() == 9 || Peek() == 10 || Peek() == 13) Take(); }
        public bool At(char value) { White(); return Peek() == value; }
        public void Expect(char value) { White(); if (Take() != value) throw new System.IO.InvalidDataException("Invalid frozen snapshot JSON delimiter."); }
        public void End() { White(); if (Peek() >= 0) throw new System.IO.InvalidDataException("Additional frozen snapshot JSON content."); }
        public byte[] Value(int maximum)
        {
            White(); int first = Peek(); if (first < 0) throw new System.IO.EndOfStreamException("Snapshot value missing.");
            using (var value = new System.IO.MemoryStream())
            {
                bool quoted = false, escaped = false; int depth = 0; bool compound = first == '{' || first == '[';
                while (true)
                {
                    // Copy the ordinary bytes of long JSON strings in buffered chunks.
                    // Escapes/quotes still use the exact state machine below; a large name
                    // or prefab must not cost several virtual stream calls per byte.
                    if (quoted && !escaped && Peek() >= 0)
                    {
                        int end = at;
                        while (end < count && buffer[end] != '"' && buffer[end] != '\\') end++;
                        int chunk = end - at;
                        if (chunk > 0)
                        {
                            if (value.Length + chunk > maximum) throw new System.IO.InvalidDataException("Snapshot row/metadata capacity exceeded.");
                            value.Write(buffer, at, chunk); at = end; continue;
                        }
                    }
                    int next = Peek(); if (next < 0) { if (quoted || depth > 0 || value.Length == 0) throw new System.IO.EndOfStreamException("Snapshot value incomplete."); break; }
                    if (!quoted && !compound && value.Length > 0 && (next == ',' || next == ']' || next == '}' || next == ':' || next == 32 || next == 9 || next == 10 || next == 13)) break;
                    if (value.Length >= maximum) throw new System.IO.InvalidDataException("Snapshot row/metadata exceeds journal frame capacity.");
                    Take(); value.WriteByte((byte)next);
                    if (quoted) { if (escaped) escaped = false; else if (next == '\\') escaped = true; else if (next == '"') { quoted = false; if (!compound) break; } }
                    else if (next == '"') quoted = true;
                    else if (next == '{' || next == '[') depth++;
                    else if (next == '}' || next == ']') { if (--depth == 0 && compound) break; }
                    if (depth > 256) throw new System.IO.InvalidDataException("Snapshot nesting limit exceeded.");
                }
                return value.ToArray();
            }
        }
    }
    public static long ReplayFile(string path, string scope, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply, bool allowIncompleteTail)
    {
        using (var input = OpenInput(path, false))
            return input == null ? checkpoint : Replay(input.Stream, input.Length, scope, checkpoint, apply, allowIncompleteTail, () => { });
    }
    private static long Replay(System.IO.Stream stream, long length, string scope, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply, bool allowIncompleteTail, System.Action check)
    {
        if (length > MaximumSegmentBytes) throw new System.IO.InvalidDataException("Frozen journal segment capacity exceeded.");
        long sequence = checkpoint;
        using (var reader = new System.IO.BinaryReader(stream, System.Text.Encoding.UTF8, true))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            while (stream.Position < length)
            {
                check(); if (length - stream.Position < 8) { if (allowIncompleteTail) break; throw new System.IO.InvalidDataException("Frozen journal header incomplete."); }
                int size = reader.ReadInt32(), complement = reader.ReadInt32();
                if (size < 1 || size > MaximumRecordBytes || complement != ~size) throw new System.IO.InvalidDataException("Invalid frozen journal length.");
                if (length - stream.Position < size + 32) { if (allowIncompleteTail) break; throw new System.IO.InvalidDataException("Frozen journal frame incomplete."); }
                byte[] payload = reader.ReadBytes(size), checksum = reader.ReadBytes(32), actual = hash.ComputeHash(payload);
                if (checksum.Length != 32 || payload.Length != size) throw new System.IO.EndOfStreamException("Frozen journal was truncated.");
                for (int i = 0; i < actual.Length; i++) if (actual[i] != checksum[i]) throw new System.IO.InvalidDataException("Frozen journal checksum mismatch.");
                Frame frame;
                using (var json = new RecordReader(Utf8.GetString(payload)))
                    frame = Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Frame>(json);
                if (frame == null || frame.Version != 1 || frame.Scope != scope || frame.Sequence < 1 || frame.Values == null || frame.Values.Count < 1 || frame.Values.Count > 4096) throw new System.IO.InvalidDataException("Invalid frozen journal epoch/frame.");
                foreach (var entry in frame.Values) if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Empty frozen journal key.");
                if (frame.Sequence <= checkpoint) continue;
                if (sequence == long.MaxValue || frame.Sequence != sequence + 1) throw new System.IO.InvalidDataException("Frozen journal sequence gap.");
                foreach (var entry in frame.Values) apply(entry.Key, entry.Value);
                sequence = frame.Sequence;
            }
        }
        return sequence;
    }
    // Frame schema/RecordReader copied unchanged from src/shared/RecordJournal.cs.
    // Replay adds strict epoch checks and frozen length bounds; the fixture guards reader drift.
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
}
// END LOCAL FROZEN CHECKPOINT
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
        [ConsoleCommand("furnaceprogression.resolveop")]
        private void ResolveOperation(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin || !Current() || !ready) return;
            if (!store.Operations.TryGetValue(arg.GetString(0), out var op) || op.Kind != "upgrade" || op.Phase == "done" || op.Phase == "cancelled") return;
            string action = arg.GetString(1);
            var player = BasePlayer.FindByID(op.Player);
            var live = ovens.Values.FirstOrDefault(v => v.Id == op.Facility);
            if (player == null || live?.Oven == null || live.Oven.IsDestroyed || !Balance(op.Player, out var balance)) { arg.ReplyWith("Account owner and facility must be available for reconciliation."); return; }
            if (commands.Count >= settings.MaximumQueuedCommands) return;
            commands.Enqueue(() =>
            {
                if (!Balance(op.Player, out var current) || current != balance) return;
                int present = 0;
                foreach (var source in op.Sources) if (player.inventory.containerMain.itemList.Any(i => i.uid.Value == source.Uid && i.info.itemid == source.Id && i.amount == source.Amount && Plain(i))) present++;
                if (action == "cancel" && current == op.Before && present == op.Sources.Count)
                {
                    var old = Copy(store.Facilities[op.Facility]); old.Status = "world"; CancelUpgrade(op, old); PrintWarning("Administrator cancelled upgrade " + op.Id); return;
                }
                if (action == "accept-paid" && current == op.Before - op.Fee)
                {
                    if (present == op.Sources.Count && op.Sources.Count > 0) { ApplyUpgrade(player, live.Oven, op); return; }
                    if (present == 0)
                    {
                        var target = Copy(op.Target); target.Status = "world"; target.Fingerprint = InventoryHash(live.Oven);
                        var completed = Copy(op); completed.Phase = "done"; completed.Detail = "Administrator reconciled paid materials/change";
                        if (WriteOperation(completed, target)) heldPlayers.Remove(op.Player);
                        return;
                    }
                }
                PrintWarning("Operation remains held; reconcile account, original materials and change before retrying " + op.Id);
            });
            arg.ReplyWith("Queued explicit reconciliation; no automatic coin refund.");
        }
        // SHARED HELPERS
    }
}
