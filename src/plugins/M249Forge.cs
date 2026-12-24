using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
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
    [Info("M249Forge", "OWALabuy", "0.2.4")]
    [Description("Per-weapon M249 progression at tier-three workbenches.")]
    public class M249Forge : RustPlugin
    {
        [PluginReference] private Plugin Economics, GUIShop, TruePVE, PreventLooting, Backpacks, RestoreUponDeath;
        private const string Panel = "M249Forge.Panel", Entry = "M249Forge.Entry", PatchId = "owalabuy.m249forge.v1";
        private const string Marker = "m249forge:1:";
        private static M249Forge host;
        private Settings settings;
        private ForgeStore store;
        private Harmony patches;
        private readonly Dictionary<string,Harmony> providerPatches = new Dictionary<string,Harmony>();
        private readonly Dictionary<string,Plugin> boundProviders = new Dictionary<string,Plugin>();
        private bool nativeReady, dependenciesReady, dependencyWaiting, dependencyRecoveryQueued;
        private string dependencyIssue;
        private long capturedShots, scaledHits; private int lastScaledMultiplier;
        private bool ready, stopped, mutating;
        private string map;
        private DateTime mapBirth; private int mapSeed, mapSize; private string mapWipe;
        private IEnumerator<BaseNetworkable> startup;
        private readonly Queue<Item> startupItems = new Queue<Item>();
        private readonly Dictionary<ulong, View> views = new Dictionary<ulong, View>();
        private readonly Dictionary<ulong, Workbench> benches = new Dictionary<ulong, Workbench>();
        private sealed class BenchUi { public BasePlayer Player; public Workbench Bench; public string Layer; }
        private readonly Dictionary<ulong,BenchUi> benchUi = new Dictionary<ulong,BenchUi>();
        private readonly HashSet<ulong> entryQueued = new HashSet<ulong>();
        private readonly Dictionary<ulong, Binding> bindings = new Dictionary<ulong, Binding>();
        private readonly Dictionary<string, Binding> liveGuns = new Dictionary<string, Binding>();
        private readonly Dictionary<ulong, string> reserved = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> reviewAccounts = new HashSet<ulong>();
        private readonly Dictionary<ulong,HashSet<string>> reviewByAccount = new Dictionary<ulong,HashSet<string>>();
        private readonly Dictionary<ulong, Job> jobs = new Dictionary<ulong, Job>();
        private readonly Queue<Job> work = new Queue<Job>();
        private Job escrowJob;
        private readonly Dictionary<string,Job> failedEscrows = new Dictionary<string,Job>();
        private sealed class Rescue { public string Transaction; public ulong Player, Container; }
        private readonly Dictionary<ulong,Rescue> rescueBags = new Dictionary<ulong,Rescue>();
        private readonly Dictionary<ShotKey, Shot> shots = new Dictionary<ShotKey, Shot>();
        private readonly Queue<Shot> shotExpiry = new Queue<Shot>();
        private readonly ConditionalWeakTable<HitInfo, DamageStamp> damageStamps = new ConditionalWeakTable<HitInfo, DamageStamp>();
        private int lastWorkFrame = -1;
        private long inputVisits, damageLookups, bankBytes, startupVisits, startupWaits, lootSignals, nativeBenchOpens, entryDraws, techTreeRequests, lootEnds;
        private double maxWorkMs, maxBankMs, maxStartupMs;

        private sealed class Settings { public bool Enabled = false; public float WorkbenchDistance = 3f; }
        private sealed class View { public string Token; public ulong Selected; public int Page; }
        private sealed class Binding { public Item Item; public ulong Uid; public string Token, Id; }
        private struct ShotKey : IEquatable<ShotKey>
        {
            public ulong Player; public int Projectile;
            public ShotKey(ulong player,int projectile){Player=player;Projectile=projectile;}
            public bool Equals(ShotKey other)=>Player==other.Player&&Projectile==other.Projectile;
            public override bool Equals(object other)=>other is ShotKey key&&Equals(key);
            public override int GetHashCode()=>unchecked(Player.GetHashCode()*397)^Projectile;
        }
        private sealed class Shot { public ShotKey Key; public BasePlayer Player; public AttackEntity Weapon; public float Fired, Expires; public int Multiplier; }
        private sealed class DamageStamp { }
        private sealed class SkinState { public string Id, Token, Operation; public Item Before; public ulong Uid; public BasePlayer Player; }
        private sealed class RestoreState { public string Id, Token, Operation; public ulong OldUid; }
        private sealed class RestoreBridge { public FieldInfo Text; public bool Argument; public string Provider; }
        private readonly Dictionary<MethodBase,RestoreBridge> restoreBridges = new Dictionary<MethodBase,RestoreBridge>();
        private sealed class Job
        {
            public BasePlayer Player; public Workbench Bench; public Item Main; public List<Item> Donors;
            public ItemContainer Escrow; public Plan Plan; public int Index; public string Stage = "snapshot";
            public Item Ammo; public bool Paid, PaymentStarted;
        }

        // Pure data and durable state. These members are also executed by the real-file tests.
        private sealed class Recipe
        {
            public readonly int Multiplier, Guns, Coins;
            public Recipe(int m, int g, int c) { Multiplier = m; Guns = g; Coins = c; }
        }
        private Recipe[] Recipes;
        // Numeric CSV only: optional paired quotes, UTF-8 BOM, CRLF and blank rows are accepted.
        // Missing/invalid tables close initialization; gameplay recipes have no code fallback.
        private sealed class RecipeTable
        {
            public static Recipe[] Load(string path)
            {
                var file = new FileInfo(path);
                if (!file.Exists) throw new InvalidDataException("Missing recipe CSV: " + path);
                if (file.Length <= 0 || file.Length > 65536) throw new InvalidDataException("Recipe CSV must be 1 to 65536 bytes");
                return Parse(File.ReadAllText(path, Encoding.UTF8));
            }
            private static string[] Cells(string line, int row)
            {
                var cells = line.Split(',');
                if (cells.Length != 4) throw new InvalidDataException("Recipe CSV row " + row + ": expected 4 columns");
                for (int n = 0; n < cells.Length; n++)
                {
                    string value = cells[n].Trim();
                    if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"') value = value.Substring(1, value.Length - 2);
                    if (value.IndexOf('"') >= 0) throw new InvalidDataException("Recipe CSV row " + row + ": invalid quotes");
                    cells[n] = value;
                }
                return cells;
            }
            public static Recipe[] Parse(string text)
            {
                if (text == null || Encoding.UTF8.GetByteCount(text) > 65536) throw new InvalidDataException("Recipe CSV is missing or too large");
                var rows = new List<Recipe>(); bool header = false; int lineNumber = 0, previous = 1;
                using (var reader = new StringReader(text.TrimStart('\uFEFF')))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        lineNumber++; if (string.IsNullOrWhiteSpace(line)) continue;
                        var cells = Cells(line, lineNumber);
                        if (!header)
                        {
                            if (!cells.SequenceEqual(new[] { "level", "multiplier", "materials", "coins" })) throw new InvalidDataException("Recipe CSV header must be level,multiplier,materials,coins");
                            header = true; continue;
                        }
                        var values = new int[4];
                        for (int n = 0; n < values.Length; n++)
                            if (!int.TryParse(cells[n], NumberStyles.None, CultureInfo.InvariantCulture, out values[n])) throw new InvalidDataException("Recipe CSV row " + lineNumber + ": expected positive integers");
                        // Technical bounds: fixed native 24-slot input and bounded ledger/float amounts.
                        if (rows.Count >= 128 || values[0] != rows.Count + 1 || values[1] <= previous || values[1] > 100000 || values[2] < 1 || values[2] > 23 || values[3] < 1 || values[3] > 100000000)
                            throw new InvalidDataException("Recipe CSV row " + lineNumber + ": invalid level/order, multiplier (2..100000), materials (1..23), or coins (1..100000000)");
                        rows.Add(new Recipe(values[1], values[2], values[3])); previous = values[1];
                    }
                }
                if (rows.Count == 0) throw new InvalidDataException("Recipe CSV needs at least one upgrade");
                return rows.ToArray();
            }
        }
        private sealed class Gun
        {
            public string Id, State = "active"; public int Level = -1, Carrier; public long Revision; public ulong Uid;
        }
        private sealed class Input
        {
            public ulong Uid; public string Payload; public int Position; public bool Belt;
        }
        private sealed class Plan
        {
            public string Id, GunId; public ulong Player, MainUid; public int From, To, Fee;
            public decimal Before; public string MainPayload; public List<Input> Inputs = new List<Input>();
        }
        private sealed class Progress
        {
            public string Phase; public int Index; public string Detail; public bool Paid; public ulong RescueEntity, RescueContainer;
        }
        private sealed class SkinRecord { public string Id, GunId, Phase, Payload; public ulong OldUid, NewUid, Player, Bench; }
        private sealed class Header { public string Map, Epoch, Secret; public long Sequence; public Dictionary<string,JToken> Records = new Dictionary<string,JToken>(); }
        private sealed class ForgeStore
        {
            public readonly Dictionary<string,Gun> Guns = new Dictionary<string,Gun>();
            public readonly Dictionary<string,Plan> Plans = new Dictionary<string,Plan>();
            public readonly Dictionary<string,Progress> Progress = new Dictionary<string,Progress>();
            public readonly Dictionary<string,SkinRecord> Skins = new Dictionary<string,SkinRecord>();
            public readonly Dictionary<ulong,string> Sources = new Dictionary<ulong,string>();
            public readonly Dictionary<ulong,List<string>> MainSources = new Dictionary<ulong,List<string>>();
            public Header Header; public RecordJournal Journal; public bool Failed;
            public bool NeedsStartupScan => Guns.Count != 0 || Plans.Count != 0 || Skins.Count != 0;
            private readonly string path;
            private readonly Recipe[] Recipes;
            public ForgeStore(string file, string world, Recipe[] recipes)
            {
                path = file; Recipes = recipes;
                if (Recipes == null || Recipes.Length == 0) throw new InvalidDataException("Validated recipe table required before ledger load");
                try
                {
                    if (File.Exists(path)) Header = JsonConvert.DeserializeObject<Header>(File.ReadAllText(path), new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
                    else
                    {
                        if (File.Exists(path + ".journal")) throw new InvalidDataException("Missing baseline with existing journal");
                        Header = new Header { Map = world, Epoch = Guid.NewGuid().ToString("N"), Secret = Convert.ToBase64String(RandomBytes()) };
                        Snapshot(0);
                    }
                    if (Header == null || Header.Map != world || Header.Epoch?.Length != 32 || Convert.FromBase64String(Header.Secret).Length != 32 || Header.Records == null)
                        throw new InvalidDataException("Invalid forge baseline/map");
                    foreach (var r in Header.Records) Replay(r.Key, r.Value);
                    Journal = new RecordJournal(path + ".journal", Header.Epoch, Header.Sequence, Replay);
                    Validate();
                    Journal.Checkpoint(Snapshot);
                }
                catch { Failed = true; throw; }
            }
            private static byte[] RandomBytes() { var b = new byte[32]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
            public void Replay(string key, JToken value)
            {
                if (value == null || value.Type != JTokenType.Object) throw new InvalidDataException("Invalid forge record");
                if (key.StartsWith("gun:", StringComparison.Ordinal))
                {
                    var g = value.ToObject<Gun>();
                    if (g != null && g.Level >= Recipes.Length) throw new InvalidDataException("Ledger gun level missing from recipe CSV; restore referenced rows before loading");
                    if (g == null || key != "gun:" + g.Id || g.Id?.Length != 32 || g.Level < 0 || g.Level >= Recipes.Length || g.Revision < 1 || g.Carrier < 0 || g.Uid == 0 || (g.State != "active" && g.State != "pending" && g.State != "review")) throw new InvalidDataException("Invalid gun");
                    Guns[g.Id] = g;
                }
                else if (key.StartsWith("plan:", StringComparison.Ordinal))
                {
                    var p = value.ToObject<Plan>();
                    if (p != null && p.To >= Recipes.Length) throw new InvalidDataException("Ledger order level missing from recipe CSV; restore referenced rows before loading");
                    if (p == null || key != "plan:" + p.Id || p.Id?.Length != 32 || p.GunId?.Length != 32 || p.Player == 0 || p.MainUid == 0 || p.From < -1 || p.To != p.From + 1 || p.To < 0 || p.To >= Recipes.Length || (p.Fee < 1 || p.Fee > 100000000) || p.Before < p.Fee || p.Inputs == null || (p.Inputs.Count < 1 || p.Inputs.Count > 23) || string.IsNullOrEmpty(p.MainPayload)) throw new InvalidDataException("Invalid upgrade plan");
                    var seen = new HashSet<ulong> { p.MainUid };
                    foreach (var i in p.Inputs) if (i == null || i.Uid == 0 || !seen.Add(i.Uid) || string.IsNullOrEmpty(i.Payload)) throw new InvalidDataException("Invalid donor");
                    Plans[p.Id] = p;
                }
                else if (key.StartsWith("step:", StringComparison.Ordinal))
                {
                    var p = value.ToObject<Progress>();
                    if (p == null || !new[] { "prepared", "paid", "applying", "done", "cancelled", "review" }.Contains(p.Phase) || p.Index < 0 || p.Index > 256 || (p.Phase == "paid" || p.Phase == "applying" || p.Phase == "done") && !p.Paid || (p.Phase == "prepared" || p.Phase == "cancelled") && p.Paid) throw new InvalidDataException("Invalid progress");
                    Progress[key.Substring(5)] = p;
                }
                else if (key.StartsWith("skin:", StringComparison.Ordinal))
                {
                    var r = value.ToObject<SkinRecord>();
                    if (r == null || key != "skin:" + r.Id || r.Id?.Length != 32 || r.GunId?.Length != 32 || r.OldUid == 0 || (r.Phase != "prepared" && r.Phase != "done" && r.Phase != "review") || string.IsNullOrEmpty(r.Payload)) throw new InvalidDataException("Invalid skin migration");
                    Skins[r.Id] = r;
                }
                else throw new InvalidDataException("Unknown forge record");
            }
            public void Validate()
            {
                if (Guns.Count > 10000 || Plans.Count > 4000 || Skins.Count > 4000) throw new InvalidDataException("Forge capacity exceeded");
                Sources.Clear(); MainSources.Clear();
                foreach (var pair in Plans)
                {
                    if (!Progress.TryGetValue(pair.Key, out var step)) throw new InvalidDataException("Missing upgrade progress");
                    if (step.Phase == "cancelled") continue;
                    foreach (var i in pair.Value.Inputs) { if (Sources.ContainsKey(i.Uid)) throw new InvalidDataException("Reused donor UID"); Sources[i.Uid] = pair.Key; }
                    if (!MainSources.TryGetValue(pair.Value.MainUid, out var list)) MainSources[pair.Value.MainUid] = list = new List<string>();
                    list.Add(pair.Key);
                }
                foreach (var pair in Progress) if (!Plans.ContainsKey(pair.Key)) throw new InvalidDataException("Orphan progress");
            }
            public bool Write(Dictionary<string,object> values)
            {
                if (Failed || Journal == null) return false;
                try
                {
                    Journal.Append(values);
                    foreach (var v in values) Replay(v.Key, JToken.FromObject(v.Value));
                    return true;
                }
                catch { Failed = true; return false; }
            }
            public bool Step(string id, string phase, int index = 0, string detail = null)
            {
                if (!Plans.ContainsKey(id) || !Progress.TryGetValue(id,out var prior)) return false;
                bool allowed = phase == "review" || phase == "paid" && prior.Phase == "prepared" ||
                    phase == "cancelled" && prior.Phase == "prepared" || phase == "applying" && prior.Phase == "applying";
                if (!allowed) return false;
                bool ok = Write(new Dictionary<string,object> { ["step:" + id] = new Progress { Phase = phase, Index = index, Detail = detail, Paid = prior.Paid || phase == "paid", RescueEntity=prior.RescueEntity,RescueContainer=prior.RescueContainer } });
                if (ok && phase == "cancelled") foreach (var i in Plans[id].Inputs) if (Sources.TryGetValue(i.Uid,out var owner) && owner == id) Sources.Remove(i.Uid);
                return ok;
            }
            public bool Begin(Plan p)
            {
                if (p.To < 0 || p.To >= Recipes.Length || p.Fee != Recipes[p.To].Coins || p.Inputs.Count != Recipes[p.To].Guns) return false;
                if (Plans.ContainsKey(p.Id) || Plans.Count >= 4000 || Guns.Count >= 10000 || Journal.Bytes > 48L * 1024 * 1024 || p.Inputs.Any(i => Sources.ContainsKey(i.Uid))) return false;
                if (Guns.TryGetValue(p.GunId,out var existing) ? existing.State != "active" || existing.Level != p.From || existing.Uid != p.MainUid : p.From != -1) return false;
                if (!Write(new Dictionary<string,object> { ["plan:" + p.Id] = p, ["step:" + p.Id] = new Progress { Phase = "prepared" } })) return false;
                foreach (var i in p.Inputs) Sources[i.Uid] = p.Id;
                if (!MainSources.TryGetValue(p.MainUid, out var list)) MainSources[p.MainUid] = list = new List<string>();
                list.Add(p.Id); return true;
            }
            public bool Activate(Plan p, bool complete)
            {
                if (!Progress.TryGetValue(p.Id,out var progress) || !progress.Paid || (complete ? progress.Phase != "applying" : progress.Phase != "paid")) return false;
                long revision = Guns.TryGetValue(p.GunId, out var old) ? old.Revision + (complete ? 0 : 1) : 1;
                return Write(new Dictionary<string,object> {
                    ["gun:" + p.GunId] = new Gun { Id = p.GunId, Level = p.To, Revision = revision, Carrier = old?.Carrier ?? 0, Uid = p.MainUid, State = complete ? "active" : "pending" },
                    ["step:" + p.Id] = new Progress { Phase = complete ? "done" : "applying", Paid = true } });
            }
            public string Token(string id)
            {
                var gun = Guns[id];
                string body = Marker + Header.Epoch + ":" + id + ":" + gun.Revision.ToString(CultureInfo.InvariantCulture) + ":" + gun.Carrier.ToString(CultureInfo.InvariantCulture);
                using (var h = new HMACSHA256(Convert.FromBase64String(Header.Secret))) return body + ":" + Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(body)));
            }
            public bool Identify(string token, out string id)
            {
                id = null;
                if (token == null || token.Length > 192 || !token.StartsWith(Marker, StringComparison.Ordinal)) return false;
                var parts = token.Split(':');
                if (parts.Length != 7 || parts[2] != Header.Epoch || parts[3].Length != 32 || !Guid.TryParseExact(parts[3], "N", out _) || !Guns.ContainsKey(parts[3])) return false;
                string wanted = Token(parts[3]); if (wanted.Length != token.Length) return false;
                int mismatch = 0; for (int i = 0; i < wanted.Length; i++) mismatch |= wanted[i] ^ token[i];
                if (mismatch != 0 || !Guns.ContainsKey(parts[3])) return false;
                id = parts[3]; return true;
            }
            public bool Rebind(string id,string expected,ulong oldUid,ulong newUid,out string token)
            {
                token = null;
                if (newUid == 0 || !Identify(expected,out var actual) || actual != id) return false;
                var g = Guns[id]; if (g.State != "active" || g.Uid != oldUid || g.Carrier == int.MaxValue) return false;
                if (!Write(new Dictionary<string,object> {{"gun:"+id,new Gun {Id=id,Level=g.Level,Revision=g.Revision,Carrier=g.Carrier+1,Uid=newUid,State=g.State}}})) return false;
                token=Token(id);return true;
            }
            public bool ResumePaid(Plan p)
            {
                if (!Progress.TryGetValue(p.Id,out var progress) || progress.Phase != "review" || !progress.Paid) return false;
                Guns.TryGetValue(p.GunId,out var g);
                if (g != null && !(g.State == "pending" && g.Level == p.To && g.Uid == p.MainUid) && !(g.State == "active" && g.Level == p.From && g.Uid == p.MainUid)) return false;
                if (g == null && p.From != -1) return false;
                long revision = g == null ? 1 : g.Revision + (g.Level == p.From ? 1 : 0);
                return Write(new Dictionary<string,object> {
                    {"gun:"+p.GunId,new Gun{Id=p.GunId,Level=p.To,Uid=p.MainUid,State="pending",Revision=revision,Carrier=g?.Carrier??0}},
                    {"step:"+p.Id,new Progress{Phase="applying",Paid=true,RescueEntity=progress.RescueEntity,RescueContainer=progress.RescueContainer,Detail="operator-resume-intact-inputs"}} });
            }
            private void Snapshot(long sequence)
            {
                var records = new Dictionary<string,JToken>();
                foreach (var p in Guns) records["gun:" + p.Key] = JToken.FromObject(p.Value);
                foreach (var p in Plans) records["plan:" + p.Key] = JToken.FromObject(p.Value);
                foreach (var p in Progress) records["step:" + p.Key] = JToken.FromObject(p.Value);
                foreach (var p in Skins) records["skin:" + p.Key] = JToken.FromObject(p.Value);
                var output = new Header { Map = Header.Map, Epoch = Header.Epoch, Secret = Header.Secret, Sequence = sequence, Records = records };
                Directory.CreateDirectory(Path.GetDirectoryName(path)); string temporary = path + ".new";
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream)) { writer.Write(JsonConvert.SerializeObject(output)); writer.Flush(); stream.Flush(true); }
                if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
                Header.Sequence = sequence;
            }
        }

        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try { settings = Config.ReadObject<Settings>(); if (settings == null || !Finite(settings.WorkbenchDistance) || settings.WorkbenchDistance < 1 || settings.WorkbenchDistance > 3) throw new Exception("WorkbenchDistance must be 1 to 3"); }
            catch (Exception e) { settings = new Settings(); PrintError("Configuration rejected: " + e.Message); }
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
        private static string Digest(byte[] bytes) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private string CurrentMap() => MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
        private bool Current() => !stopped && map != null && mapBirth == SaveRestore.SaveCreatedTime && mapSeed == unchecked((int)World.Seed) && mapSize == (int)World.Size && mapWipe == SaveRestore.WipeId;
        private bool Dependencies() => Economics != null && Economics.IsLoaded && GUIShop != null && GUIShop.IsLoaded && TruePVE != null && TruePVE.IsLoaded && PreventLooting != null && PreventLooting.IsLoaded && Backpacks != null && Backpacks.IsLoaded && RestoreUponDeath != null && RestoreUponDeath.IsLoaded;
        private bool Available() => ready && nativeReady && dependenciesReady && settings.Enabled && Current() && store != null && !store.Failed && Dependencies();
        private static bool IsM2(Item item)
        {
            if (item?.info == null || item.amount != 1 || item.IsBlueprint()) return false;
            var definition = item.info;
            for (int i = 0; i < 4 && definition != null; i++, definition = definition.isRedirectOf) if (definition.shortname == "lmg.m249") return true;
            return false;
        }
        private static bool Marked(Item item) => item?.text != null && item.text.StartsWith(Marker, StringComparison.Ordinal);
        private bool Ordinary(Item item) => IsM2(item) && string.IsNullOrEmpty(item.text) && string.IsNullOrEmpty(item.name) && item.instanceData == null && !reserved.ContainsKey(item.uid.Value) && !store.Sources.ContainsKey(item.uid.Value);
        private bool Owned(BasePlayer p, Item i) => i != null && (ReferenceEquals(i.parent, p.inventory.containerMain) || ReferenceEquals(i.parent, p.inventory.containerBelt));
        private static bool Live(Item i, ulong uid) => i != null && i.IsValid() && !i.IsRemoved() && i.uid.Value == uid;
        private IEnumerable<Item> Inventory(BasePlayer p)
        {
            if (p?.inventory?.containerMain != null) foreach (var i in p.inventory.containerMain.itemList) yield return i;
            if (p?.inventory?.containerBelt != null) foreach (var i in p.inventory.containerBelt.itemList) yield return i;
        }
        private static readonly Dictionary<string, string> DefaultEn = new Dictionary<string, string>
        {
            ["Title"] = "M249 Forge",
            ["MultSuffix"] = "{0}x",
            ["NoGun"] = "No M249 in inventory",
            ["MaxReached"] = "Maxed ({0}x)",
            ["Coins"] = "{0} Cat Coins",
            ["UpgradeButton"] = "Forge",
            ["Forging"] = "Forging...",
            ["NotEnoughGuns"] = "Not enough stock M249s.",
            ["NotEnoughCoins"] = "Not enough Cat Coins.",
            ["EconomyBusy"] = "Economy busy. Try again shortly.",
            ["QueueBusy"] = "Forge busy. Try again shortly.",
            ["NeedReturnSpace"] = "Free up inventory slots for returned attachments and ammo.",
            ["BalanceChanged"] = "Balance changed. Reopen the forge.",
            ["PaymentFailed"] = "Payment didn't go through. Try again.",
            ["NotFinished"] = "Forge didn't finish. Reopen the forge and try again.",
            ["Interrupted"] = "Forge interrupted—your items and Cat Coins are safe. Contact staff."
        };

        private static readonly Dictionary<string, string> DefaultZh = new Dictionary<string, string>
        {
            ["Title"] = "武器合成",
            ["MultSuffix"] = "{0}倍",
            ["NoGun"] = "背包里没有 M249",
            ["MaxReached"] = "已满级（{0}倍）",
            ["Coins"] = "{0} 猫币",
            ["UpgradeButton"] = "锻造升级",
            ["Forging"] = "锻造中…",
            ["NotEnoughGuns"] = "普通 M249 数量不够。",
            ["NotEnoughCoins"] = "猫币不够。",
            ["EconomyBusy"] = "经济服务忙，稍后再试。",
            ["QueueBusy"] = "锻造队列忙，稍后再试。",
            ["NeedReturnSpace"] = "背包先腾出空位，好退还材料枪的配件和子弹。",
            ["BalanceChanged"] = "猫币余额刚变了，重新打开面板再试。",
            ["PaymentFailed"] = "扣款未完成，再试一次。",
            ["NotFinished"] = "锻造未完成，重新打开工作台。",
            ["Interrupted"] = "锻造中断，物品与扣款记录已保住，请联系管理员。"
        };

        private static readonly Dictionary<string, string> DefaultRu = new Dictionary<string, string>
        {
            ["Title"] = "Ковка оружия",
            ["MultSuffix"] = "×{0}",
            ["NoGun"] = "В инвентаре нет M249",
            ["MaxReached"] = "Максимум (×{0})",
            ["Coins"] = "Котокоины: {0}",
            ["UpgradeButton"] = "Улучшить",
            ["Forging"] = "Ковка…",
            ["NotEnoughGuns"] = "Недостаточно обычных M249.",
            ["NotEnoughCoins"] = "Недостаточно Котокоинов.",
            ["EconomyBusy"] = "Оплата временно недоступна. Попробуйте чуть позже.",
            ["QueueBusy"] = "Кузница занята. Попробуйте чуть позже.",
            ["NeedReturnSpace"] = "Освободите место в инвентаре для обвесов и патронов с разбираемых M249.",
            ["BalanceChanged"] = "Баланс изменился. Откройте кузницу заново.",
            ["PaymentFailed"] = "Оплата не прошла. Попробуйте ещё раз.",
            ["NotFinished"] = "Ковка не завершена. Откройте верстак заново.",
            ["Interrupted"] = "Ковка прервана. Предметы и сведения о списании сохранены. Обратитесь к администратору."
        };

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(DefaultEn, this, "en");
            lang.RegisterMessages(DefaultZh, this, "zh-CN");
            lang.RegisterMessages(DefaultZh, this, "zh");
            lang.RegisterMessages(DefaultRu, this, "ru");
        }

        private Dictionary<string, string> DefaultMessagesFor(BasePlayer p)
        {
            string code = p != null && lang != null ? lang.GetLanguage(p.UserIDString) : null;
            if (!string.IsNullOrEmpty(code))
            {
                if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return DefaultZh;
                if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return DefaultRu;
            }
            return DefaultEn;
        }

        private string Msg(BasePlayer p, string key, params object[] args)
        {
            string code = lang?.GetLanguage(p?.UserIDString) ?? "en";
            string fmt = lang?.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
            if (string.IsNullOrEmpty(fmt) || fmt == key)
            {
                DefaultMessagesFor(p).TryGetValue(key, out fmt);
                if (string.IsNullOrEmpty(fmt)) fmt = key;
            }
            return args == null || args.Length == 0 ? fmt : string.Format(CultureInfo.InvariantCulture, fmt, args);
        }

        private void OnServerInitialized()
        {
            stopped = false; host = this;
            try
            {
                Recipes = RecipeTable.Load(Path.Combine(Interface.Oxide.ConfigDirectory, "M249Forge", "recipes.csv"));
                map = CurrentMap(); mapBirth=SaveRestore.SaveCreatedTime;mapSeed=unchecked((int)World.Seed);mapSize=(int)World.Size;mapWipe=SaveRestore.WipeId;
                var birth=SaveRestore.SaveCreatedTime.ToUniversalTime();
                string persistentMap=MapIdentity.Current(new DateTime(birth.Ticks/TimeSpan.TicksPerSecond*TimeSpan.TicksPerSecond,DateTimeKind.Utc),unchecked((int)World.Seed),(int)World.Size,SaveRestore.WipeId);
                string key = Digest(Encoding.UTF8.GetBytes(persistentMap));
                store = new ForgeStore(Path.Combine(Interface.Oxide.DataDirectory, "M249Forge", key + ".json"), persistentMap, Recipes);
                foreach (var p in store.Plans) if (store.Progress[p.Key].Phase != "done" && store.Progress[p.Key].Phase != "cancelled") Review(p.Value, "Unfinished operation on startup", false);
                foreach (var p in store.Progress) if (p.Value.RescueEntity!=0)
                    rescueBags[p.Value.RescueEntity]=new Rescue{Transaction=p.Key,Player=store.Plans[p.Key].Player,Container=p.Value.RescueContainer};
                foreach (var p in store.Skins.Values) if (p.Phase != "done")
                {
                    reviewAccounts.Add(p.Player);reserved[p.OldUid]=p.Id;
                    if(store.Guns.TryGetValue(p.GunId,out var g)) g.State="review"; // Pending migration is the durable quarantine evidence; no startup fsync loop.
                }
                InstallPatches();
                if (!store.NeedsStartupScan) { ready = true; Puts("Forge indexed; empty ledger, no world scan required; enabled=" + settings.Enabled); }
                else { startup = BaseNetworkable.serverEntities.GetEnumerator(); NextTick(ScanStartup); }
                timer.Every(1f, () => { ExpireShots(); CheckViews(); PollDependencies(); });
                foreach(var p in BasePlayer.activePlayerList)if(p.inventory?.loot?.entitySource is Workbench b)AttachWorkbench(p,b);
            }
            catch (Exception e) { ready = false; nativeReady=false; ResetDependencyPatches(); patches?.UnpatchAll(PatchId); PrintError("Forge initialization closed: " + e); }
        }
        private void QueueStartup(Item item)
        {
            if (startupItems.Count >= 2048) throw new InvalidOperationException("Startup item queue exceeded");
            startupItems.Enqueue(item);
        }
        private void ScanStartup()
        {
            if (!Current() || startup == null) return;
            if (lastWorkFrame == Time.frameCount || !RewardFrameBudget.TryTake(Time.frameCount)) { startupWaits++; NextTick(ScanStartup); return; }
            lastWorkFrame = Time.frameCount; var clock = System.Diagnostics.Stopwatch.StartNew(); int count = 0;
            try
            {
                while (count++ < 32 && clock.Elapsed.TotalMilliseconds < 2)
                {
                    startupVisits++;
                    if (startupItems.Count > 0)
                    {
                        var i = startupItems.Dequeue(); Observe(i);
                        if (i?.contents != null) foreach (var child in i.contents.itemList) { if (startupItems.Count >= 2048) throw new Exception("Startup item queue exceeded"); QueueStartup(child); }
                    }
                    else if (startup.MoveNext())
                    {
                        var e = startup.Current;
                        if (e is BasePlayer p) foreach (var i in Inventory(p)) QueueStartup(i);
                        else if (e is StorageContainer c && c.inventory != null) foreach (var i in c.inventory.itemList) QueueStartup(i);
                        else if (e is DroppedItem d && d.item != null) QueueStartup(d.item);
                        else if (e is DroppedItemContainer bag && bag.inventory != null) {ProtectRescue(bag);foreach (var i in bag.inventory.itemList) QueueStartup(i);}
                        else if (e is LootableCorpse corpse && corpse.containers != null) foreach (var c2 in corpse.containers) if (c2 != null) foreach (var i in c2.itemList) QueueStartup(i);
                    }
                    else { startup.Dispose(); startup = null; ready = true; Puts("Forge indexed; enabled=" + settings.Enabled + ", guns=" + store.Guns.Count + ", pendingReview=" + reviewAccounts.Count); return; }
                }
            }
            catch (Exception e) { startup?.Dispose(); startup = null; ready = false; PrintError("Startup indexing closed: " + e); return; }
            finally { maxStartupMs = Math.Max(maxStartupMs, clock.Elapsed.TotalMilliseconds); }
            NextTick(ScanStartup);
        }
        private void Observe(Item item)
        {
            if (!Current() || store == null || item == null || !IsM2(item)) return;
            ulong uid = item.uid.Value;
            if (store.Sources.TryGetValue(uid, out var tx) && store.Progress[tx].Phase != "cancelled" && !jobs.ContainsKey(store.Plans[tx].Player))
            { reserved[uid] = tx; Review(store.Plans[tx], "Previously consumed donor present after restore", true); return; }
            if (store.MainSources.TryGetValue(uid, out var ids) && !Marked(item))
            {
                foreach (var id in ids) if (store.Progress[id].Phase != "cancelled") { reserved[uid] = id; Review(store.Plans[id], "Main gun predates recorded upgrade", true); return; }
            }
            if (Marked(item) && !Bind(item, out _) && store.MainSources.TryGetValue(uid,out var origins))
                foreach (var origin in origins) if (store.Progress[origin].Phase != "cancelled") { Review(store.Plans[origin],"Main identity predates recorded revision",true); break; }
        }
        private static Gun CopyGun(Gun g,string state) => new Gun{Id=g.Id,Level=g.Level,Revision=g.Revision,Carrier=g.Carrier,Uid=g.Uid,State=state};
        private bool Bind(Item item, out Gun gun)
        {
            gun = null;
            if (!IsM2(item) || store == null) return false;
            ulong uid = item.uid.Value;
            if (bindings.TryGetValue(uid,out var cached)&&ReferenceEquals(cached.Item,item)&&cached.Token==item.text&&store.Guns.TryGetValue(cached.Id,out gun)) return gun.State=="active"&&gun.Uid==uid;
            if (!store.Identify(item.text,out var id)||!store.Guns.TryGetValue(id,out gun)) return false;
            if (liveGuns.TryGetValue(id, out var previous) && Live(previous.Item, previous.Uid) && previous.Item.text == previous.Token && !ReferenceEquals(previous.Item, item))
            {
                if (gun.State != "review") store.Write(new Dictionary<string,object> { ["gun:" + id] = CopyGun(gun,"review") });
                PrintError("Duplicate forge identity quarantined: " + id); return false;
            }
            if (gun.Uid != uid) return false;
            var b = new Binding { Id = id, Item = item, Uid = uid, Token = item.text }; bindings[uid] = b; liveGuns[id] = b;
            if (gun.State == "active")
            {
                string name = "M249 · ×" + Recipes[gun.Level].Multiplier;
                if (item.name != name)
                {
                    item.name = name;
                    item.MarkDirty();
                }
            }
            return gun.State == "active";
        }
        private void OnItemAddedToContainer(ItemContainer container, Item item) { if (!mutating) Observe(item); }
        private void OnItemDropped(Item item, BaseEntity entity) { Observe(item); }
        private void OnItemRemove(Item item)
        {
            if (item == null || !bindings.TryGetValue(item.uid.Value, out var b) || !ReferenceEquals(b.Item, item)) return;
            bindings.Remove(b.Uid); if (liveGuns.TryGetValue(b.Id, out var found) && ReferenceEquals(found, b)) liveGuns.Remove(b.Id);
        }
        private void Review(Plan p, string why, bool persist)
        {
            reviewAccounts.Add(p.Player); reserved[p.MainUid] = p.Id; foreach (var i in p.Inputs) reserved[i.Uid] = p.Id;
            if(!reviewByAccount.TryGetValue(p.Player,out var set))reviewByAccount[p.Player]=set=new HashSet<string>();bool added=set.Add(p.Id);
            if (persist && !store.Failed && store.Progress.TryGetValue(p.Id, out var s) && s.Phase != "review") store.Step(p.Id, "review", s.Index, why);
            if(added&&persist)PrintWarning("Upgrade requires review: " + p.Id + "; " + why);
        }
        private bool BenchReach(BasePlayer p, Workbench b)
        {
            return Available() && p != null && p.IsConnected && !p.IsNpc && !p.IsDead() && p.CanInteract() && p.CanBuild() && b != null && !b.IsDestroyed && b.Workbenchlevel == 3 && !b.Static &&
                Vector3.SqrMagnitude(p.transform.position - b.transform.position) <= settings.WorkbenchDistance * settings.WorkbenchDistance;
        }
        private bool BenchAccess(BasePlayer p, Workbench b)
        {
            if(!BenchReach(p,b))return false;
            var source=p.inventory?.loot?.entitySource;
            return ReferenceEquals(source,b) || source==null&&benchUi.TryGetValue(p.userID,out var ui)&&ReferenceEquals(ui.Player,p)&&ReferenceEquals(ui.Bench,b)&&ui.Layer=="TechTree";
        }
        private string UiLayer(BasePlayer p) => benchUi.TryGetValue(p.userID,out var ui)?ui.Layer:"Overlay";
        private void OnLootEntity(BasePlayer p, BaseEntity entity)
        {
            if(entity is Workbench b){lootSignals++;AttachWorkbench(p,b,false);}
            else if(p!=null&&benchUi.ContainsKey(p.userID))Close(p,true);
        }
        private void AttachWorkbench(BasePlayer p, Workbench b, bool techTree=false)
        {
            if(p==null)return;
            if(!BenchReach(p,b)||!techTree&&!ReferenceEquals(p.inventory?.loot?.entitySource,b)){Close(p,true);return;}
            benches[p.userID]=b;
            benchUi[p.userID]=new BenchUi{Player=p,Bench=b,Layer=techTree?"TechTree":"Overlay"};
            // One bounded draw task per player; resolve the latest native view after menu transitions.
            QueueEntry(p);
        }
        private void QueueEntry(BasePlayer p)
        {
            if(entryQueued.Add(p.userID))timer.Once(.25f,()=>CompleteEntry(p));
        }
        private void CompleteEntry(BasePlayer p)
        {
            entryQueued.Remove(p.userID);
            if(!benchUi.TryGetValue(p.userID,out var ui))return;
            if(!ReferenceEquals(ui.Player,p)){QueueEntry(ui.Player);return;}
            if(!BenchAccess(p,ui.Bench)){Close(p,true);return;}
            DrawEntry(p);
        }
        private static void WorkbenchOpenPostfix(Workbench __instance, BasePlayer __0, bool __result)
        {
            var h=host; if(h==null||!__result)return;
            h.nativeBenchOpens++;h.AttachWorkbench(__0,__instance,false);
        }
        private static void WorkbenchTechPostfix(Workbench __instance, BaseEntity.RPCMessage __0)
        {
            var h=host;if(h==null)return;
            h.techTreeRequests++;h.AttachWorkbench(__0.player,__instance,true);
        }
        private void HandleLootEnd(BasePlayer p)
        {
            if(p==null)return;lootEnds++;
            if(benchUi.TryGetValue(p.userID,out var ui)&&ui.Layer=="TechTree"&&BenchReach(p,ui.Bench))return;
            Close(p,true);
        }
        private void OnPlayerLootEnd(PlayerLoot loot) => HandleLootEnd(loot?.GetComponent<BasePlayer>());
        private void OnPlayerDisconnected(BasePlayer p, string reason) { Close(p,true); if (jobs.TryGetValue(p.userID,out var j)) Fail(j,"Player disconnected"); }
        private void OnPlayerDeath(BasePlayer p, HitInfo hit) { if (jobs.TryGetValue(p.userID,out var j)) Fail(j,"Player died"); Close(p,true); }
        private void Close(BasePlayer p, bool all)
        {
            if (p == null) return; views.Remove(p.userID); CuiHelper.DestroyUi(p,Panel);
            if (all) { benches.Remove(p.userID);benchUi.Remove(p.userID); CuiHelper.DestroyUi(p,Entry); }
        }
        private void CheckViews()
        {
            foreach (var pair in benches.ToArray()) { var p = BasePlayer.FindByID(pair.Key); if (p == null || !BenchAccess(p,pair.Value)) { if (p != null) Close(p,true); else {benches.Remove(pair.Key);benchUi.Remove(pair.Key);} } }
        }
        private const string BlurBackdrop = "assets/content/ui/uibackgroundblur-ingamemenu.mat";
        private const string BlurPanel = "assets/content/ui/uibackgroundblur.mat";
        private const string UiBackdrop = "0.06 0.06 0.055 0.72";
        private const string UiBg = "0.115 0.115 0.108 0.96";
        private const string UiHeader = "0.082 0.082 0.077 0.98";
        private const string UiCard = "0.155 0.155 0.145 0.94";
        private const string UiSlot = "0.095 0.095 0.088 0.95";
        private const string UiWell = "0.085 0.085 0.080 0.95";
        private const string UiLine = "0.28 0.28 0.26 0.45";
        private const string UiGreen = "0.33 0.45 0.19 0.96";
        private const string UiGreenBar = "0.46 0.62 0.24 1";
        private const string UiGreenText = "0.88 0.96 0.74 1";
        private const string UiGold = "0.34 0.27 0.14 0.96";
        private const string UiGoldBar = "0.80 0.60 0.26 1";
        private const string UiGoldText = "0.95 0.84 0.56 1";
        private const string UiBtn = "0.22 0.22 0.205 0.95";
        private const string UiBtnMuted = "0.165 0.165 0.155 0.85";
        private const string UiRedSoft = "0.33 0.15 0.13 0.94";
        private const string UiRedText = "0.98 0.84 0.80 1";
        private const string UiTitle = "0.95 0.94 0.90 1";
        private const string UiMuted = "0.58 0.58 0.55 1";

        private void DrawEntry(BasePlayer p)
        {
            entryDraws++;
            CuiHelper.DestroyUi(p, Entry);
            var ui = new CuiElementContainer();
            bool techTree = UiLayer(p) == "TechTree";
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.095 0.095 0.088 0.90", Material = BlurPanel },
                RectTransform =
                {
                    AnchorMin = techTree ? "1 1" : "0.5 0.5",
                    AnchorMax = techTree ? "1 1" : "0.5 0.5",
                    OffsetMin = techTree ? "-250 -105" : "175 -295",
                    OffsetMax = techTree ? "-70 -67" : "355 -258"
                }
            }, UiLayer(p), Entry);
            ui.Add(new CuiPanel { Image = { Color = UiGoldBar }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" } }, Entry);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 1" } }, Entry);
            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "m249forge.ui open" },
                Text = { Text = Msg(p, "Title"), FontSize = 14, Align = TextAnchor.MiddleCenter, Color = UiGoldText },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" }
            }, Entry);
            CuiHelper.AddUi(p, ui);
        }

        private static void Box(CuiElementContainer ui, string parent, string color, int x, int y, int w, int h, string name = null) =>
            ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent, name);

        private static void Label(CuiElementContainer ui, string parent, string text, int x, int y, int w, int h, int size = 15, string color = UiTitle, TextAnchor align = TextAnchor.MiddleCenter) =>
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Color = color, Align = align },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);

        private static void Button(CuiElementContainer ui, string parent, string text, string command, int x, int y, int w, int h, string bg, string fg, int size = 14) =>
            ui.Add(new CuiButton
            {
                Button = { Command = command, Color = bg },
                Text = { Text = text, FontSize = size, Color = fg, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);

        private void IconPx(CuiElementContainer ui, string parent, Item item, int x, int y, int w, int h)
        {
            ui.Add(new CuiElement
            {
                Parent = parent,
                Components =
                {
                    new CuiImageComponent { ItemId = item.info.itemid, SkinId = item.skin },
                    new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
                }
            });
        }

        private void Draw(BasePlayer p, View v)
        {
            if (!benches.TryGetValue(p.userID, out var b) || !BenchAccess(p, b)) { Close(p, true); return; }
            var candidates = Inventory(p).Where(i => IsM2(i) && (Ordinary(i) || Bind(i, out _))).Take(30).ToList();
            var main = candidates.FirstOrDefault(i => i.uid.Value == v.Selected) ?? candidates.FirstOrDefault();
            v.Selected = main?.uid.Value ?? 0;
            v.Page = Math.Max(0, Math.Min(v.Page, Math.Max(0, (candidates.Count - 1) / 6)));
            v.Token = Guid.NewGuid().ToString("N");

            CuiHelper.DestroyUi(p, Panel);
            var ui = new CuiElementContainer();

            // Full-screen frosted blur backdrop (click outside to close)
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, UiLayer(p), Panel);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "m249forge.ui close" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, Panel);

            // Centered 680x400 Native Rust Window
            const string Win = Panel + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg, Material = BlurPanel },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-340 -200", OffsetMax = "340 200" }
            }, Panel, Win);

            // Header bar (50px)
            Box(ui, Win, UiHeader, 0, 0, 680, 50);
            Box(ui, Win, UiGoldBar, 0, 0, 680, 2);
            Box(ui, Win, UiLine, 0, 50, 680, 1);
            Label(ui, Win, Msg(p, "Title"), 20, 8, 420, 34, 18, UiTitle, TextAnchor.MiddleLeft);
            Button(ui, Win, "×", "m249forge.ui close", 632, 11, 32, 28, UiRedSoft, UiRedText, 16);

            // Weapon selector strip (y=64, h=86)
            Box(ui, Win, UiWell, 20, 64, 640, 86);
            if (candidates.Count > 6)
            {
                Button(ui, Win, "‹", "m249forge.ui page " + v.Token + " -1", 26, 72, 24, 70, UiBtn, UiTitle, 16);
                Button(ui, Win, "›", "m249forge.ui page " + v.Token + " 1", 630, 72, 24, 70, UiBtn, UiTitle, 16);
            }
            for (int n = 0; n < 6 && v.Page * 6 + n < candidates.Count; n++)
            {
                var item = candidates[v.Page * 6 + n];
                int tx = 58 + n * 95;
                bool isSelected = item == main;
                string tile = Panel + ".gun" + n;
                Box(ui, Win, isSelected ? UiGold : UiCard, tx, 72, 87, 70, tile);
                if (isSelected) Box(ui, tile, UiGoldBar, 0, 68, 87, 2);
                IconPx(ui, tile, item, 15, 4, 57, 46);
                if (Bind(item, out var g))
                {
                    Label(ui, tile, Msg(p, "MultSuffix", Recipes[g.Level].Multiplier), 0, 48, 87, 19, 11, isSelected ? UiGoldText : UiGreenText);
                }
                ui.Add(new CuiButton { Button = { Command = "m249forge.ui select " + v.Token + " " + item.uid.Value, Color = "0 0 0 0" }, Text = { Text = string.Empty }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" } }, tile);
            }

            if (main == null)
            {
                Box(ui, Win, UiCard, 20, 164, 640, 214);
                Label(ui, Win, Msg(p, "NoGun"), 40, 240, 600, 60, 16, UiMuted);
                CuiHelper.AddUi(p, ui);
                return;
            }

            int level = Bind(main, out var gun) ? gun.Level : -1;
            int mult = level < 0 ? 1 : Recipes[level].Multiplier;

            // Center upgrade showcase card (y=164, h=124)
            Box(ui, Win, UiCard, 20, 164, 640, 124);
            Box(ui, Win, UiGreenBar, 20, 164, 3, 124);
            Box(ui, Win, UiSlot, 40, 178, 120, 96);
            IconPx(ui, Win, main, 50, 184, 100, 84);
            Label(ui, Win, Msg(p, "MultSuffix", mult), 174, 200, 120, 52, 24, UiTitle);

            if (level == Recipes.Length - 1)
            {
                Label(ui, Win, Msg(p, "MaxReached", mult), 310, 196, 330, 60, 20, UiGoldText);
                CuiHelper.AddUi(p, ui);
                return;
            }

            var recipe = Recipes[level + 1];
            Label(ui, Win, "→", 300, 200, 56, 52, 26, UiMuted);
            Label(ui, Win, Msg(p, "MultSuffix", recipe.Multiplier), 368, 196, 260, 48, 28, UiGreenText);
            Box(ui, Win, UiGreenBar, 408, 250, 180, 3);

            // Bottom cost & upgrade action bar (y=302, h=76)
            int donors = Inventory(p).Count(i => i != main && Ordinary(i));
            bool coins = Balance(p.userID, out var balance) && balance >= recipe.Coins;
            bool enoughDonors = donors >= recipe.Guns;

            Box(ui, Win, UiWell, 20, 302, 200, 76);
            Box(ui, Win, enoughDonors ? UiGreenBar : "0.66 0.23 0.16 1", 20, 302, 3, 76);
            Label(ui, Win, "M249 × " + recipe.Guns, 32, 312, 178, 30, 16, enoughDonors ? UiTitle : UiRedText, TextAnchor.MiddleLeft);
            Label(ui, Win, $"{donors} / {recipe.Guns}", 32, 344, 178, 22, 12, enoughDonors ? UiGreenText : UiRedText, TextAnchor.MiddleLeft);

            Box(ui, Win, UiWell, 232, 302, 212, 76);
            Box(ui, Win, coins ? UiGoldBar : "0.66 0.23 0.16 1", 232, 302, 3, 76);
            Label(ui, Win, Msg(p, "Coins", recipe.Coins), 244, 322, 190, 36, 16, coins ? UiGoldText : UiRedText, TextAnchor.MiddleLeft);

            bool can = enoughDonors && coins && !reviewAccounts.Contains(p.userID) && !jobs.ContainsKey(p.userID);
            Button(ui, Win, Msg(p, "UpgradeButton"), can ? "m249forge.ui upgrade " + v.Token : "",
                456, 302, 204, 76, can ? UiGreen : UiBtnMuted, can ? UiGreenText : UiMuted, 16);
            CuiHelper.AddUi(p, ui);
        }

        private void DrawBusy(BasePlayer p)
        {
            CuiHelper.DestroyUi(p, Panel);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBackdrop, Material = BlurBackdrop },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                CursorEnabled = true
            }, UiLayer(p), Panel);
            const string Win = Panel + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg, Material = BlurPanel },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-240 -85", OffsetMax = "240 85" }
            }, Panel, Win);
            Box(ui, Win, UiGoldBar, 0, 0, 480, 2);
            Label(ui, Win, Msg(p, "Forging"), 24, 52, 432, 76, 20, UiGoldText);
            Button(ui, Win, "×", "m249forge.ui close", 436, 12, 32, 28, UiRedSoft, UiRedText, 16);
            CuiHelper.AddUi(p, ui);
        }
        [ConsoleCommand("m249forge.ui")]
        private void Ui(ConsoleSystem.Arg arg)
        {
            var p=arg.Player();if(p==null||arg.Args==null||arg.Args.Length<1)return;
            if(arg.Args.Length>3)return;var args=arg.Args.Select(a=>a.ToString()).ToArray();
            string action=args[0];if(action=="close"){Close(p,false);return;}
            if(!benches.TryGetValue(p.userID,out var b)||!BenchAccess(p,b))return;
            if(action=="open"){var fresh=new View();views[p.userID]=fresh;Draw(p,fresh);return;}
            if(!views.TryGetValue(p.userID,out var v)||args.Length<2||args[1]!=v.Token||jobs.ContainsKey(p.userID))return;
            if(action=="select"&&args.Length==3&&ulong.TryParse(args[2],out var uid)){v.Selected=uid;Draw(p,v);}
            else if(action=="page"&&args.Length==3&&int.TryParse(args[2],out int shift)&&(shift==1||shift==-1)){v.Page+=shift;Draw(p,v);}
            else if(action=="upgrade"&&args.Length==2){v.Token="";StartUpgrade(p,b,v.Selected);}
        }
        private bool Balance(ulong id,out decimal value)
        {
            value=0;
            try { return Economics!=null && Economics.IsLoaded && AccountSnapshot.TryNumber(Economics.Call("Balance",id.ToString(CultureInfo.InvariantCulture)),out value) && value>=0 && value<=9999999999.99m; }
            catch { return false; }
        }
        private bool WalletSnapshotWithinBudget()
        {
            try {var f=new FileInfo(Path.Combine(Interface.Oxide.DataDirectory,"Economics.json"));return f.Exists&&f.Length>0&&f.Length<=4*1024*1024;}
            catch{return false;}
        }
        private static string Payload(Item item)
        {
            var saved=new List<KeyValuePair<Item,bool>>();var queue=new Stack<Item>();queue.Push(item);
            while(queue.Count>0){var i=queue.Pop();if(saved.Count>=64)throw new Exception("Item tree limit");saved.Add(new KeyValuePair<Item,bool>(i,i.dirty));if(i.contents!=null)foreach(var child in i.contents.itemList)queue.Push(child);}
            try { using(var data=item.Save(true,false)){var bytes=data.ToProtoBytes();if(bytes.Length>32768)throw new Exception("Item payload limit");return Convert.ToBase64String(bytes);} }
            finally {foreach(var pair in saved)pair.Key.dirty=pair.Value;}
        }
        private void StartUpgrade(BasePlayer p,Workbench b,ulong uid)
        {
            if(!BenchAccess(p,b)||reviewAccounts.Contains(p.userID)||jobs.ContainsKey(p.userID))return;
            var main=Inventory(p).FirstOrDefault(i=>i.uid.Value==uid);
            if(!IsM2(main)||reserved.ContainsKey(uid))return;
            bool upgraded=Bind(main,out var gun);if(!upgraded&&!Ordinary(main))return;
            int from=upgraded?gun.Level:-1;if(from>=Recipes.Length-1)return;
            var recipe=Recipes[from+1];var donors=Inventory(p).Where(i=>i!=main&&Ordinary(i)).Take(recipe.Guns).ToList();
            if(donors.Count!=recipe.Guns){p.ChatMessage(Msg(p,"NotEnoughGuns"));return;}
            if(!Balance(p.userID,out var before)||before<recipe.Coins){p.ChatMessage(Msg(p,"NotEnoughCoins"));return;}
            if(!WalletSnapshotWithinBudget()){p.ChatMessage(Msg(p,"EconomyBusy"));return;}
            if(work.Count>=8){p.ChatMessage(Msg(p,"QueueBusy"));return;}
            var plan=new Plan{Id=Guid.NewGuid().ToString("N"),GunId=upgraded?gun.Id:Guid.NewGuid().ToString("N"),Player=p.userID,MainUid=uid,From=from,To=from+1,Fee=recipe.Coins,Before=before};
            var j=new Job{Player=p,Bench=b,Main=main,Donors=donors,Plan=plan};jobs[p.userID]=j;reserved[uid]=plan.Id;
            foreach(var i in donors)reserved[i.uid.Value]=plan.Id;
            views[p.userID]=new View{Selected=uid};DrawBusy(p);work.Enqueue(j);ScheduleWork();
        }
        private bool PlanCurrent(Job j,bool bench=true)
        {
            if(!Current()||store==null||store.Failed||!Dependencies()||j.Player==null||j.Player.IsDead()||!j.Player.IsConnected||!Live(j.Main,j.Plan.MainUid)||!Owned(j.Player,j.Main))return false;
            if(bench&&!BenchAccess(j.Player,j.Bench))return false;
            for(int n=0;n<j.Donors.Count;n++)
            {
                if(j.Stage=="finish" || j.Stage=="remove"&&n<j.Index)continue;
                inputVisits++;
                var i=j.Donors[n];ulong uid=n<j.Plan.Inputs.Count?j.Plan.Inputs[n].Uid:i.uid.Value;
                if(!Live(i,uid)||!IsM2(i)||Marked(i)||i.name!=null&&i.name!=""||!Owned(j.Player,i)&&!ReferenceEquals(i.parent,j.Escrow))return false;
            }
            return true;
        }
        private sealed class SimStack {public Item Item;public int Amount;}
        private bool ReturnSpace(Job j)
        {
            var cells=new List<SimStack>();var returns=new List<SimStack>();var probes=new List<Item>();int slots=0,parts=0;
            foreach(var c in new[]{j.Player.inventory.containerMain,j.Player.inventory.containerBelt})
            {
                if(c==null)return false;slots+=c.capacity;
                foreach(var i in c.itemList)if(!j.Donors.Contains(i))cells.Add(new SimStack{Item=i,Amount=i.amount});
            }
            try
            {
                foreach(var donor in j.Donors)
                {
                    if(donor.contents!=null)foreach(var child in donor.contents.itemList){if(++parts>128)return false;returns.Add(new SimStack{Item=child,Amount=child.amount});}
                    var gun=donor.GetHeldEntity() as BaseProjectile;
                    if(gun?.primaryMagazine!=null&&gun.primaryMagazine.contents>0)
                    {
                        var ammo=ItemManager.Create(gun.primaryMagazine.ammoType,1);if(ammo==null)return false;probes.Add(ammo);
                        returns.Add(new SimStack{Item=ammo,Amount=gun.primaryMagazine.contents});if(++parts>128)return false;
                    }
                }
                foreach(var r in returns)
                {
                    int remaining=r.Amount,limit=Math.Max(1,r.Item.MaxStackable());
                    foreach(var cell in cells)
                    {
                        if(cell.Amount>=limit||!cell.Item.CanStack(r.Item))continue;
                        int add=Math.Min(remaining,limit-cell.Amount);cell.Amount+=add;remaining-=add;if(remaining==0)break;
                    }
                    while(remaining>0){if(cells.Count>=slots)return false;int add=Math.Min(remaining,limit);cells.Add(new SimStack{Item=r.Item,Amount=add});remaining-=add;}
                }
                return true;
            }
            finally {foreach(var probe in probes)probe.Remove();}
        }
        private void ScheduleWork() { if(!stopped)NextTick(ContinueWork); }
        private void ContinueWork()
        {
            if(!Current()||work.Count==0)return;
            if(lastWorkFrame==Time.frameCount||!RewardFrameBudget.TryTake(Time.frameCount)){ScheduleWork();return;}
            lastWorkFrame=Time.frameCount;var j=work.Dequeue();var clock=System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if(!jobs.TryGetValue(j.Plan.Player,out var current)||!ReferenceEquals(current,j))return;
                if(!PlanCurrent(j,!j.Paid))throw new Exception("Workbench, inventory or player changed");
                if(j.Stage=="snapshot")
                {
                    if(j.Index==0)j.Plan.MainPayload=Payload(j.Main);
                    else
                    {
                        var item=j.Donors[j.Index-1];j.Plan.Inputs.Add(new Input{Uid=item.uid.Value,Payload=Payload(item),Position=item.position,Belt=ReferenceEquals(item.parent,j.Player.inventory.containerBelt)});
                    }
                    if(++j.Index>j.Donors.Count){j.Index=0;j.Stage="prepare";}
                }
                else if(j.Stage=="prepare")
                {
                    if(!ReturnSpace(j)){CancelBeforePayment(j,Msg(j.Player,"NeedReturnSpace"));return;}
                    if(!Balance(j.Plan.Player,out var actual)||actual!=j.Plan.Before||actual<j.Plan.Fee){CancelBeforePayment(j,Msg(j.Player,"BalanceChanged"));return;}
                    if(!store.Begin(j.Plan))throw new Exception("Cannot persist upgrade intent/capacity exhausted");
                    j.Stage="pay";
                }
                else if(j.Stage=="pay")
                {
                    if(escrowJob!=null&&!ReferenceEquals(escrowJob,j)){work.Enqueue(j);return;}
                    if(!WalletSnapshotWithinBudget())throw new Exception("Wallet snapshot exceeds reviewed single-commit byte bound");
                    if(!ReturnSpace(j)){CancelBeforePayment(j,Msg(j.Player,"NeedReturnSpace"));return;}
                    // Never infer rejection from the return value alone: callbacks can mutate and then throw.
                    j.PaymentStarted=true;object result=null;try{result=Economics.Call("Withdraw",j.Plan.Player.ToString(CultureInfo.InvariantCulture),(double)j.Plan.Fee);}catch{ }
                    if(!Balance(j.Plan.Player,out var after))throw new Exception("Uncertain wallet result");
                    if(!(result is bool ok)||!ok||after!=j.Plan.Before-j.Plan.Fee)
                    {
                        if(after==j.Plan.Before && result is bool rejected && !rejected){if(!store.Step(j.Plan.Id,"cancelled"))throw new Exception("Cannot persist cancellation");Release(j);j.Player.ChatMessage(Msg(j.Player,"PaymentFailed"));return;}
                        throw new Exception("Uncertain wallet result: before="+j.Plan.Before.ToString(CultureInfo.InvariantCulture)+" after="+after.ToString(CultureInfo.InvariantCulture)+" returned="+(result?.ToString()??"null")+"; no automatic refund/retry");
                    }
                    var bankClock=System.Diagnostics.Stopwatch.StartNew();
                    Economics.Call("OnServerSave");
                    if(!AccountSnapshot.Matches(Path.Combine(Interface.Oxide.DataDirectory,"Economics.json"),new Dictionary<string,decimal>{{j.Plan.Player.ToString(CultureInfo.InvariantCulture),after}},out long bytes))throw new Exception("Wallet persistence not confirmed");
                    bankBytes+=bytes;maxBankMs=Math.Max(maxBankMs,bankClock.Elapsed.TotalMilliseconds);
                    if(!PlanCurrent(j)||!jobs.TryGetValue(j.Plan.Player,out var liveJob)||!ReferenceEquals(liveJob,j))throw new Exception("Payment callback changed upgrade context");
                    if(!store.Step(j.Plan.Id,"paid"))throw new Exception("Cannot persist paid receipt");j.Paid=true;
                    if(!store.Activate(j.Plan,false))throw new Exception("Cannot persist pending gun");
                    escrowJob=j;
                    j.Escrow=new ItemContainer();j.Escrow.ServerInitialize(null,24);j.Escrow.GiveUID();j.Stage="detach";j.Index=0;
                }
                else if(j.Stage=="detach")
                {
                    if(!store.Step(j.Plan.Id,"applying",j.Index,"detach"))throw new Exception("Cannot persist detach intent");
                    var item=j.Donors[j.Index];mutating=true;try{if(!item.MoveToContainer(j.Escrow,j.Index,false))throw new Exception("Cannot escrow donor");}finally{mutating=false;}
                    if(++j.Index==j.Donors.Count){j.Index=0;j.Stage="return";}
                }
                else if(j.Stage=="return")
                {
                    var item=j.Donors[j.Index];if(!store.Step(j.Plan.Id,"applying",j.Index,"return"))throw new Exception("Cannot persist return intent");
                    if(item.contents!=null&&item.contents.itemList.Count>0)
                    {
                        var child=item.contents.itemList[0];mutating=true;try{if(!Give(j.Player,child))throw new Exception("Attachment return rejected");}finally{mutating=false;}
                    }
                    else
                    {
                        var weapon=item.GetHeldEntity() as BaseProjectile;int amount=weapon?.primaryMagazine?.contents??0;
                        if(amount>0)
                        {
                            var ammo=ItemManager.Create(weapon.primaryMagazine.ammoType,amount);if(ammo==null)throw new Exception("Cannot create preserved magazine ammunition");
                            j.Ammo=ammo;weapon.primaryMagazine.contents=0;item.MarkDirty();
                            mutating=true;try{if(!Give(j.Player,ammo))throw new Exception("Ammunition return rejected");j.Ammo=null;}finally{mutating=false;}
                        }
                        else if(++j.Index==j.Donors.Count){j.Index=0;j.Stage="remove";}
                    }
                }
                else if(j.Stage=="remove")
                {
                    if(!store.Step(j.Plan.Id,"applying",j.Index,"remove"))throw new Exception("Cannot persist donor removal intent");
                    j.Donors[j.Index].Remove();if(++j.Index==j.Donors.Count){j.Stage="finish";j.Index=0;}
                }
                else if(j.Stage=="finish")
                {
                    // After removal, the plan's input objects no longer exist; Main is still reserved.
                    Finish(j);return;
                }
                work.Enqueue(j);
            }
            catch(Exception e){Fail(j,e.Message);}
            finally{maxWorkMs=Math.Max(maxWorkMs,clock.Elapsed.TotalMilliseconds);if(work.Count>0)ScheduleWork();}
        }
        private bool Give(BasePlayer p,Item item)
        {
            ItemContainer wearBackpack = p?.inventory?.GetBackpackWithInventory()?.contents;
            return item.MoveToContainer(p.inventory.containerMain)
                || item.MoveToContainer(p.inventory.containerBelt)
                || (wearBackpack != null && item.MoveToContainer(wearBackpack));
        }
        private void Finish(Job j)
        {
            if(!Current()||!Live(j.Main,j.Plan.MainUid)||!Owned(j.Player,j.Main))throw new Exception("Finish context changed");
            if(!store.Step(j.Plan.Id,"applying",0,"main"))throw new Exception("Cannot persist main mutation intent");
            j.Main.text = store.Token(j.Plan.GunId);
            j.Main.name = "M249 · ×" + Recipes[j.Plan.To].Multiplier;
            j.Main.maxCondition=j.Main.info.condition.max;j.Main.condition=j.Main.maxCondition;j.Main.MarkDirty();
            if(!store.Activate(j.Plan,true))throw new Exception("Cannot persist completion");
            Bind(j.Main,out _);Release(j);
            if(reviewByAccount.TryGetValue(j.Plan.Player,out var set)){set.Remove(j.Plan.Id);if(set.Count==0){reviewByAccount.Remove(j.Plan.Player);reviewAccounts.Remove(j.Plan.Player);}}
            if(views.ContainsKey(j.Player.userID)&&benches.TryGetValue(j.Player.userID,out var b)&&BenchAccess(j.Player,b)){var v=new View{Selected=j.Main.uid.Value};views[j.Player.userID]=v;Draw(j.Player,v);}
        }
        private void CancelBeforePayment(Job j,string notice)
        {
            if(store.Plans.ContainsKey(j.Plan.Id)&&!store.Step(j.Plan.Id,"cancelled")){Fail(j,"Cancellation write failed");return;}
            Release(j);Close(j.Player,false);if(j.Player!=null&&j.Player.IsConnected)j.Player.ChatMessage(notice);
        }
        private void Release(Job j)
        {
            jobs.Remove(j.Plan.Player);reserved.Remove(j.Plan.MainUid);foreach(var i in j.Plan.Inputs)reserved.Remove(i.Uid);
            if(ReferenceEquals(escrowJob,j))escrowJob=null;
            foreach(var i in j.Donors)if(i!=null)reserved.Remove(i.uid.Value);
            if(store.Progress.TryGetValue(j.Plan.Id,out var s)&&s.Phase=="cancelled")foreach(var i in j.Plan.Inputs)store.Sources.Remove(i.Uid);
            if(j.Escrow!=null&&j.Escrow.itemList.Count==0)
            {
                if(j.Escrow.entityOwner is DroppedItemContainer bag){rescueBags.Remove(bag.net.ID.Value);bag.Kill();}
                else j.Escrow.Kill();
            }
        }
        private void Fail(Job j,string why)
        {
            if(!store.Plans.ContainsKey(j.Plan.Id)){Release(j);if(j.Player!=null&&j.Player.IsConnected)j.Player.ChatMessage(Msg(j.Player,"NotFinished"));return;}
            if(!j.PaymentStarted&&!store.Failed&&store.Step(j.Plan.Id,"cancelled")){Release(j);return;}
            Review(j.Plan,why,true);jobs.Remove(j.Plan.Player);
            Close(j.Player,false);
            PreserveEscrow(j);
            if(ReferenceEquals(escrowJob,j))escrowJob=null;
            if(j.Player!=null&&j.Player.IsConnected)j.Player.ChatMessage(Msg(j.Player,"Interrupted"));
            // Preserve the complete native input payloads and every intermediate receipt.
            // Never auto-refund an uncertain wallet call or auto-mint from an old world bank.
        }
        private void PreserveEscrow(Job j)
        {
            if(j.Escrow==null||j.Escrow.itemList.Count==0&&j.Ammo==null)return;
            // Preserve the actual remaining objects, not another copy of the original payload.
            // This container is native-saveable, owner protected and never timed out by this plugin.
            failedEscrows[j.Plan.Id]=j;
            try
            {
                var bag=j.Escrow.entityOwner as DroppedItemContainer;
                bool spawn=bag==null;
                if(spawn)bag=GameManager.server.CreateEntity("assets/prefabs/misc/item drop/item_drop_backpack.prefab",j.Player.transform.position) as DroppedItemContainer;
                if(bag==null)throw new Exception("Cannot create recovery container");
                j.Escrow.capacity=Math.Max(j.Escrow.capacity,j.Escrow.itemList.Count+1);
                bag.inventory=j.Escrow;j.Escrow.entityOwner=bag;j.Escrow.playerOwner=null;
                bag.OwnerID=j.Plan.Player;bag.playerSteamID=j.Plan.Player;bag.playerName=Msg(j.Player,"Title");
                mutating=true;try{if(j.Ammo!=null&&!j.Ammo.IsRemoved()){if(!j.Ammo.MoveToContainer(j.Escrow,-1,false))throw new Exception("Cannot preserve pending ammunition");j.Ammo=null;}}finally{mutating=false;}
                if(spawn)bag.Spawn();bag.CancelInvoke(bag.RemoveMe);
                ulong entity=bag.net.ID.Value,container=bag.inventory.uid.Value;
                rescueBags[entity]=new Rescue{Transaction=j.Plan.Id,Player=j.Plan.Player,Container=container};
                if(!store.Progress.TryGetValue(j.Plan.Id,out var prior)||!store.Write(new Dictionary<string,object>{{"step:"+j.Plan.Id,new Progress{Phase="review",Paid=prior.Paid,Index=prior.Index,Detail=prior.Detail,RescueEntity=entity,RescueContainer=container}}}))throw new IOException("Cannot persist recovery container identity");
                j.Escrow=null;failedEscrows.Remove(j.Plan.Id);
            }
            catch(Exception error){ready=false;PrintError("Recovery container needs immediate operator attention: "+j.Plan.Id+" "+error);}
        }
        private bool ProtectRescue(DroppedItemContainer bag)
        {
            if(bag?.net==null||bag.inventory==null||!rescueBags.TryGetValue(bag.net.ID.Value,out var r)||bag.OwnerID!=r.Player||bag.inventory.uid.Value!=r.Container)return false;
            bag.CancelInvoke(bag.RemoveMe);return true;
        }
        private object CanLootEntity(BasePlayer p,DroppedItemContainer bag) => ProtectRescue(bag)&&p?.userID!=bag.OwnerID?(object)false:null;
        private object CanEntityTakeDamage(BaseEntity entity,HitInfo hit) => entity is DroppedItemContainer bag&&ProtectRescue(bag)?(object)false:null;
        private bool Locked(Item item)
        {
            for(int n=0;n<8&&item!=null;n++,item=item.parent?.parent)if(reserved.ContainsKey(item.uid.Value))return true;
            return false;
        }
        private object CanMoveItem(Item item,PlayerInventory inventory,ItemContainerId target,int slot,int amount) => !mutating&&Locked(item)?(object)false:null;
        private object CanAcceptItem(ItemContainer container,Item item,int targetPos)
        {
            if(mutating)return null;if(Locked(item)||Locked(container?.parent))return ItemContainer.CanAcceptResult.CannotAccept;
            var p=container?.playerOwner;
            return p!=null&&jobs.TryGetValue(p.userID,out var job)&&job.Paid?(object)ItemContainer.CanAcceptResult.CannotAccept:null;
        }
        private object OnItemAction(Item item,string action,BasePlayer player) => !mutating&&Locked(item)?(object)false:null;
        private object CanAttack(BasePlayer p) => p!=null&&jobs.ContainsKey(p.userID)?(object)false:null;
        private object CanBeRecycled(Item item,Recycler recycler) => Marked(item)||Locked(item)?(object)false:null;
        private object OnItemRecycle(Item item,Recycler recycler) => CanBeRecycled(item,recycler);
        private object CanResearchItem(BasePlayer p,Item item) => Marked(item)||Locked(item)?(object)false:null;
        private object OnItemSkinChange(int inventoryId,Item item,RepairBench bench,BasePlayer p) => Locked(item)?(object)false:null;

        private void InstallPatches()
        {
            patches=new Harmony(PatchId);
            Patch(typeof(Workbench),"PlayerOpenLoot",new[]{typeof(BasePlayer),typeof(string),typeof(bool)},null,nameof(WorkbenchOpenPostfix));
            Patch(typeof(Workbench),"RPC_SendTechTreeMultiplier",new[]{typeof(BaseEntity.RPCMessage)},null,nameof(WorkbenchTechPostfix));
            Patch(typeof(BaseCombatEntity),"OnAttacked",new[]{typeof(HitInfo)},nameof(DamagePrefix),null);
            Patch(typeof(BaseCombatEntity),"Hurt",new[]{typeof(HitInfo)},nameof(DamagePrefix),null);
            Patch(typeof(HitInfo),"Clear",Type.EmptyTypes,nameof(ClearHitPrefix),null);
            Patch(typeof(HitInfo),"CopyFrom",new[]{typeof(HitInfo)},null,nameof(CopyHitPostfix));
            Patch(typeof(BasePlayer),"NoteFiredProjectile",new[]{typeof(int),typeof(Vector3),typeof(Vector3),typeof(AttackEntity),typeof(ItemDefinition),typeof(Guid),typeof(Vector3),typeof(Item)},nameof(FiredPrefix),nameof(FiredPostfix));
            Patch(typeof(BaseProjectile),"AssignInitiator",new[]{typeof(HitInfo)},null,nameof(ServerShotPostfix));
            foreach(string name in new[]{"CLProject","StartReload","Reload"})Patch(typeof(BaseProjectile),name,new[]{typeof(BaseEntity.RPCMessage)},nameof(ReservedWeaponPrefix),null);
            Patch(typeof(RepairBench),"ChangeSkin",new[]{typeof(BaseEntity.RPCMessage)},nameof(SkinPrefix),nameof(SkinPostfix));
            nativeReady=true;
            InstallDependencyPatches();dependenciesReady=true;
        }
        private void InstallDependencyPatches()
        {
            if(!Dependencies())throw new Exception("Forge dependencies not loaded");
            BindDependencyProvider("GUIShop",GUIShop);
            BindDependencyProvider("Backpacks",Backpacks);
            BindDependencyProvider("RestoreUponDeath",RestoreUponDeath);
        }
        private void RemoveDependencyProvider(string name)
        {
            if(providerPatches.TryGetValue(name,out var owner))owner.UnpatchAll(PatchId+".provider."+name);
            providerPatches.Remove(name);boundProviders.Remove(name);
            foreach(var bridge in restoreBridges.ToArray())if(bridge.Value.Provider==name)restoreBridges.Remove(bridge.Key);
        }
        private void BindDependencyProvider(string name,Plugin provider)
        {
            if(name!="GUIShop"&&name!="Backpacks"&&name!="RestoreUponDeath")return;
            if(provider==null)throw new Exception("Missing dependency provider: "+name);
            if(boundProviders.TryGetValue(name,out var bound)&&ReferenceEquals(bound,provider))return;
            RemoveDependencyProvider(name);
            var owner=new Harmony(PatchId+".provider."+name);providerPatches[name]=owner;
            try
            {
                if(name=="GUIShop")
                {
                    var offer=AccessTools.Method(provider.GetType(),"GetRecyclingOffer",new[]{typeof(BasePlayer),typeof(Item),typeof(string),typeof(string)});
                    if(offer==null)throw new Exception("GUIShop offer contract changed");
                    owner.Patch(offer,prefix:new HarmonyMethod(typeof(M249Forge),nameof(OfferPrefix)));
                }
                else if(name=="Backpacks")InstallRestoreBridge(provider,"ItemData","Text","ToItem",false);
                else InstallRestoreBridge(provider,null,"text","CreateItem",true);
                boundProviders[name]=provider;
            }
            catch{RemoveDependencyProvider(name);throw;}
        }
        private static bool ReservedWeaponPrefix(BaseProjectile __instance) => host==null||!host.Locked(__instance.GetItem());
        private void InstallRestoreBridge(Plugin plugin,string nested,string field,string methodName,bool argument)
        {
            if(plugin==null)throw new Exception("Death/backpack restoration dependency missing");
            var carrier=nested==null?plugin.GetType().GetNestedType("ItemData",BindingFlags.Public|BindingFlags.NonPublic):plugin.GetType().GetNestedType(nested,BindingFlags.Public|BindingFlags.NonPublic);
            var owner=argument?plugin.GetType():carrier;
            if(owner==null||carrier==null)throw new Exception("Missing restoration data contract");
            var method=AccessTools.GetDeclaredMethods(owner).SingleOrDefault(m=>m.Name==methodName&&m.ReturnType==typeof(Item));
            var text=AccessTools.Field(carrier,field);
            if(method==null||text==null||text.FieldType!=typeof(string))throw new Exception("Restoration item/text contract changed");
            restoreBridges[method]=new RestoreBridge{Text=text,Argument=argument,Provider=plugin.Name};
            providerPatches[plugin.Name].Patch(method,prefix:new HarmonyMethod(typeof(M249Forge),nameof(RestorePrefix)),postfix:new HarmonyMethod(typeof(M249Forge),nameof(RestorePostfix)));
        }
        private static bool RestorePrefix(MethodBase __originalMethod,object __instance,object[] __args,out RestoreState __state)
        {
            __state=null;var h=host;
            if(h==null||!h.Current()||h.store==null||h.store.Failed||!h.restoreBridges.TryGetValue(__originalMethod,out var bridge))return true;
            var data=bridge.Argument?__args[0]:__instance;string raw=bridge.Text.GetValue(data) as string;
            if(raw==null||!raw.StartsWith(Marker,StringComparison.Ordinal))return true;
            if(!h.store.Identify(raw,out var id)||!h.store.Guns.TryGetValue(id,out var gun)||gun.State!="active")return true;
            if(h.liveGuns.TryGetValue(id,out var live)&&Live(live.Item,live.Uid))return true;
            try
            {
                string payload=JsonConvert.SerializeObject(data);if(payload.Length>65536||h.store.Skins.Count>=4000)return true;
                string op=Guid.NewGuid().ToString("N");var record=new SkinRecord{Id=op,GunId=id,OldUid=gun.Uid,Phase="prepared",Payload=payload};
                if(!h.store.Write(new Dictionary<string,object>{{"skin:"+op,record}}))return true;
                __state=new RestoreState{Id=id,Token=raw,OldUid=gun.Uid,Operation=op};return true;
            }
            catch(Exception error){h.PrintError("Restoration preparation failed: "+error.Message);return true;}
        }
        private static void RestorePostfix(RestoreState __state,Item __result)
        {
            var h=host;if(h==null||__state==null||!h.Current()||!IsM2(__result))return;
            if(!h.store.Rebind(__state.Id,__state.Token,__state.OldUid,__result.uid.Value,out var token))return;
            __result.text=token;__result.MarkDirty();
            var prior=h.store.Skins[__state.Operation];
            var record=new SkinRecord{Id=prior.Id,GunId=prior.GunId,OldUid=prior.OldUid,NewUid=__result.uid.Value,Phase="done",Payload=prior.Payload};
            if(h.store.Write(new Dictionary<string,object>{{"skin:"+record.Id,record}}))h.Bind(__result,out _);
        }
        private void Patch(Type type,string name,Type[] args,string prefix,string postfix)
        {
            var method=AccessTools.Method(type,name,args);if(method==null)throw new Exception("Missing native contract: "+type.Name+"."+name);
            patches.Patch(method,prefix:prefix==null?null:new HarmonyMethod(typeof(M249Forge),prefix),postfix:postfix==null?null:new HarmonyMethod(typeof(M249Forge),postfix));
        }
        private static bool OfferPrefix(Item actual,ref Dictionary<string,object> __result)
        {
            if(host!=null&&(Marked(actual)||host.Locked(actual))){__result=null;return false;}return true;
        }
        private static void ClearHitPrefix(HitInfo __instance)
        {
            host?.damageStamps.Remove(__instance);host?.serverShots.Remove(__instance);
        }
        private static void CopyHitPostfix(HitInfo __instance,HitInfo __0)
        {
            var h=host;if(h==null||__instance==null||__0==null||ReferenceEquals(__instance,__0))return;
            h.damageStamps.Remove(__instance);h.serverShots.Remove(__instance);
            if(h.damageStamps.TryGetValue(__0,out _))h.damageStamps.Add(__instance,new DamageStamp());
            if(h.serverShots.TryGetValue(__0,out var server))h.serverShots.Add(__instance,server);
        }
        private sealed class ServerShot {public AttackEntity Weapon;public BaseEntity Initiator;public int Multiplier;}
        private readonly ConditionalWeakTable<HitInfo,ServerShot> serverShots=new ConditionalWeakTable<HitInfo,ServerShot>();
        private static void FiredPrefix(BasePlayer __instance,int __0,out BasePlayer.FiredProjectile __state)
        {
            __state=null;__instance?.firedProjectiles.TryGetValue(__0,out __state);
        }
        private static void FiredPostfix(BasePlayer __instance,int __0,AttackEntity __3,BasePlayer.FiredProjectile __state)
        {
            var h=host;if(h==null||!h.Available()||__instance==null||__instance.IsNpc||!__instance.firedProjectiles.TryGetValue(__0,out var fired)||ReferenceEquals(fired,__state)||!ReferenceEquals(fired.weaponSource,__3))return;
            if(!h.Bind(__3?.GetItem(),out var g))return;
            h.ExpireShots();if(h.shots.Count>=4096)return;
            var key=new ShotKey(__instance.userID,__0);var s=new Shot{Key=key,Player=__instance,Weapon=__3,Fired=fired.firedTime,Expires=Time.realtimeSinceStartup+12f,Multiplier=h.Recipes[g.Level].Multiplier};
            h.shots[key]=s;h.shotExpiry.Enqueue(s);h.capturedShots++;
        }
        private static void ServerShotPostfix(BaseProjectile __instance,HitInfo __0)
        {
            var h=host;if(h==null||!h.Available()||!(__0?.Initiator is AutoTurret t)||!ReferenceEquals(__instance.GetParentEntity(),t)||!h.Bind(__instance.GetItem(),out var g))return;
            h.serverShots.Remove(__0);h.serverShots.Add(__0,new ServerShot{Weapon=__instance,Initiator=t,Multiplier=h.Recipes[g.Level].Multiplier});
        }
        private void ExpireShots()
        {
            float now=Time.realtimeSinceStartup;
            while(shotExpiry.Count>0&&(shotExpiry.Peek().Expires<=now||shotExpiry.Count>4096))
            {var s=shotExpiry.Dequeue();if(shots.TryGetValue(s.Key,out var current)&&ReferenceEquals(current,s))shots.Remove(s.Key);}
        }
        private static void DamagePrefix(BaseCombatEntity __instance,HitInfo __0)
        {
            var h=host;if(h==null||!h.Available()||__0?.damageTypes==null||__instance==null||!__instance.isServer||(__instance is BasePlayer human&&!human.IsNpc)||h.damageStamps.TryGetValue(__0,out _))return;
            int multiplier=1;h.damageLookups++;
            if(__0.Initiator is BasePlayer player&&!player.IsNpc)
            {
                var key=new ShotKey(player.userID,__0.ProjectileID);
                if(!h.shots.TryGetValue(key,out var shot)||shot.Expires<Time.realtimeSinceStartup||!ReferenceEquals(shot.Player,player)||!ReferenceEquals(shot.Weapon,__0.Weapon)||!player.firedProjectiles.TryGetValue(__0.ProjectileID,out var fired)||fired.firedTime!=shot.Fired)return;
                multiplier=shot.Multiplier;
            }
            else if(h.serverShots.TryGetValue(__0,out var server)&&ReferenceEquals(server.Weapon,__0.Weapon)&&ReferenceEquals(server.Initiator,__0.Initiator))multiplier=server.Multiplier;
            if(multiplier<=1)return;
            h.damageStamps.Add(__0,new DamageStamp());h.scaledHits++;h.lastScaledMultiplier=multiplier;
            __0.damageTypes.Scale(Rust.DamageType.Bullet,multiplier);__0.damageTypes.Scale(Rust.DamageType.Heat,multiplier);
        }
        private static bool SkinPrefix(RepairBench __instance,BaseEntity.RPCMessage __0,out SkinState __state)
        {
            __state=null;var h=host;var item=__instance?.inventory?.GetSlot(0);
            if(h==null||!Marked(item))return true;
            if(!h.Available()||h.Locked(item)||!h.Bind(item,out var g)||h.store.Skins.Count>=4000)return false;
            try
            {
                string op=Guid.NewGuid().ToString("N");var r=new SkinRecord{Id=op,GunId=g.Id,Phase="prepared",OldUid=item.uid.Value,Player=__0.player?.userID??0,Bench=__instance.net?.ID.Value??0,Payload=Payload(item)};
                if(!h.store.Write(new Dictionary<string,object>{{"skin:"+op,r}}))return false;
                __state=new SkinState{Id=g.Id,Token=item.text,Operation=op,Before=item,Uid=item.uid.Value,Player=__0.player};return true;
            }
            catch(Exception e){h.PrintError("Skin preparation closed: "+e.Message);return false;}
        }
        private static void SkinPostfix(RepairBench __instance,SkinState __state)
        {
            var h=host;if(h==null||__state==null||!h.Current())return;
            var item=__instance.inventory.GetSlot(0);var record=h.store.Skins[__state.Operation];
            if(!IsM2(item)||(!ReferenceEquals(item,__state.Before)&&Live(__state.Before,__state.Uid)))
            {var failed=new SkinRecord{Id=record.Id,GunId=record.GunId,OldUid=record.OldUid,Player=record.Player,Bench=record.Bench,Payload=record.Payload,Phase="review"};h.store.Write(new Dictionary<string,object>{{"skin:"+record.Id,failed}});return;}
            if(!ReferenceEquals(item,__state.Before))
            {
                h.OnItemRemove(__state.Before);
                if(!h.store.Rebind(__state.Id,__state.Token,__state.Uid,item.uid.Value,out var token))return;
                item.text=token;item.MarkDirty();
            }
            var completed=new SkinRecord{Id=record.Id,GunId=record.GunId,OldUid=record.OldUid,NewUid=item.uid.Value,Player=record.Player,Bench=record.Bench,Payload=record.Payload,Phase="done"};
            if(!h.store.Write(new Dictionary<string,object>{{"skin:"+record.Id,completed}}))return;
            h.Bind(item,out _);
        }
        private static bool IsDependency(Plugin plugin)
        {
            if(plugin==null)return false;
            switch(plugin.Name)
            {
                case "Economics":case "GUIShop":case "TruePVE":case "PreventLooting":case "Backpacks":case "RestoreUponDeath":return true;
                default:return false;
            }
        }
        private void ResetDependencyPatches()
        {
            dependenciesReady=false;
            foreach(var name in providerPatches.Keys.ToArray())RemoveDependencyProvider(name);
            restoreBridges.Clear();
        }
        private void SuspendDependency(Plugin plugin)
        {
            dependenciesReady=false;RemoveDependencyProvider(plugin.Name);dependencyWaiting=true;dependencyIssue="waiting:"+plugin.Name;
            // Index completion and hard storage/recovery failures are independent of dependency health.
            foreach(var job in jobs.Values.ToArray())Fail(job,"Dependency unloaded: "+plugin.Name);
            foreach(var player in BasePlayer.activePlayerList)Close(player,true);
            PrintWarning("Forge paused until dependency bindings recover: "+plugin.Name);
        }
        private void QueueDependencyRecovery()
        {
            if(dependencyRecoveryQueued||!nativeReady||!Current()||store==null||store.Failed)return;
            dependencyRecoveryQueued=true;
            NextTick(()=>{dependencyRecoveryQueued=false;RecoverDependencies();});
        }
        private void RecoverDependencies()
        {
            if(!nativeReady||!Current()||store==null||store.Failed||dependenciesReady||!Dependencies())return;
            dependencyWaiting=false;
            try
            {
                InstallDependencyPatches();dependenciesReady=true;dependencyIssue=null;
                Puts("Forge dependency bindings restored; indexed="+ready+", available="+Available());
            }
            catch(Exception error)
            {
                dependenciesReady=false;dependencyIssue="contract-error";
                PrintError("Forge dependency recovery closed: "+error.Message+"; reload M249Forge after fixing dependency contract");
            }
        }
        private void PollDependencies()
        {
            if(dependencyWaiting&&!dependenciesReady&&Dependencies())QueueDependencyRecovery();
        }
        private void OnPluginLoaded(Plugin plugin)
        {
            if(!IsDependency(plugin)||!nativeReady||!Current())return;
            if(dependenciesReady)SuspendDependency(plugin);
            // Protect the newly loaded shop / reconstruction methods before deferring reference injection.
            try{BindDependencyProvider(plugin.Name,plugin);}
            catch(Exception error){dependenciesReady=false;dependencyWaiting=false;dependencyIssue="contract-error:"+plugin.Name;PrintError("Forge provider binding failed: "+error.Message);return;}
            dependencyWaiting=true;QueueDependencyRecovery();
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if(IsDependency(plugin)&&nativeReady&&Current())SuspendDependency(plugin);
        }
        private void OnNewSave(string filename) { ready=false;stopped=true;PrintWarning("Map changed; reload forge after native map initialization. Old ledger remains isolated."); }
        private void Unload()
        {
            ready=false;nativeReady=false;stopped=true;startup?.Dispose();startup=null;
            foreach(var j in jobs.Values.ToArray())Fail(j,"Plugin unloading");
            foreach(var j in failedEscrows.Values.ToArray())PreserveEscrow(j);
            foreach(var p in BasePlayer.activePlayerList)Close(p,true);
            try{ResetDependencyPatches();patches?.UnpatchAll(PatchId);}finally{if(ReferenceEquals(host,this))host=null;}
            // An uncertain operation is retained in its append-only record. No automatic refund.
            bindings.Clear();liveGuns.Clear();shots.Clear();shotExpiry.Clear();work.Clear();benchUi.Clear();entryQueued.Clear();
        }
        [ConsoleCommand("m249forge.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&!arg.IsAdmin)return;
            arg.ReplyWith("enabled="+settings.Enabled+" ready="+Available()+" indexed="+ready+" nativeReady="+nativeReady+" adaptersReady="+dependenciesReady+" dependenciesLoaded="+Dependencies()+" dependencyIssue="+(dependencyIssue??"none")+" ledgerHealthy="+(store!=null&&!store.Failed)+" capturedShots="+capturedShots+" scaledHits="+scaledHits+" lastMultiplier="+lastScaledMultiplier+" currentMap="+Current()+" scanning="+(startup!=null)+" startupVisits="+startupVisits+" startupWaits="+startupWaits+" startupQueue="+startupItems.Count+" maxStartupMs="+maxStartupMs.ToString("F2",CultureInfo.InvariantCulture)+" techTreeRequests="+techTreeRequests+" lootEnds="+lootEnds+" pendingEntry="+entryQueued.Count+" lootSignals="+lootSignals+" nativeBenchOpens="+nativeBenchOpens+" entryDraws="+entryDraws+" guns="+(store?.Guns.Count??0)+" operations="+(store?.Plans.Count??0)+" reviews="+reviewAccounts.Count+" jobs="+jobs.Count+" bindings="+bindings.Count+" shotRecords="+shots.Count+" journalBytes="+(store?.Journal?.Bytes??0)+" damageLookups="+damageLookups+" inputVisits="+inputVisits+" bankBytes="+bankBytes+" maxWorkMs="+maxWorkMs.ToString("F2",CultureInfo.InvariantCulture)+" maxBankMs="+maxBankMs.ToString("F2",CultureInfo.InvariantCulture));
        }
        [ConsoleCommand("m249forge.weapons")]
        private void Weapons(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&!arg.IsAdmin)return;
            int count=0;
            foreach(var player in BasePlayer.activePlayerList)
            {
                if(player==null||!player.IsConnected||player.IsNpc)continue;
                foreach(var item in Inventory(player))
                {
                    if(!IsM2(item)||!Marked(item))continue;
                    string id=null;bool identified=store!=null&&store.Identify(item.text,out id);
                    Gun gun=null;if(identified)store.Guns.TryGetValue(id,out gun);
                    bool valid=gun!=null&&gun.State=="active"&&gun.Uid==item.uid.Value;
                    arg.ReplyWith("upgradedM249="+(++count)+" held="+ReferenceEquals(player.GetActiveItem(),item)+" ledger="+valid+" state="+(gun?.State??"unrecognized")+" multiplier="+(valid?Recipes[gun.Level].Multiplier:1)+" forgeAvailable="+Available());
                }
            }
            if(count==0)arg.ReplyWith("No marked M249 in connected players' main/belt inventories.");
        }
        [ConsoleCommand("m249forge.sessions")]
        private void Sessions(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&!arg.IsAdmin)return;
            foreach(var p in BasePlayer.activePlayerList)
            {
                if(p==null||p.IsNpc||!p.IsConnected)continue;
                var loot=p.inventory?.loot?.entitySource; var bench=loot as Workbench;
                float level=p.currentCraftLevel;var cached=p.GetCachedCraftLevelWorkbench();
                arg.ReplyWith("loot="+(loot?.GetType().Name??"none")+" lootTier="+(bench?.Workbenchlevel??0)+" craftTier="+level+" cachedTier="+(cached?.Workbenchlevel??0)+" canBuild="+p.CanBuild()+" canInteract="+p.CanInteract()+" benchStatic="+(bench?.Static??false)+" benchDistance="+(bench==null?"none":Vector3.Distance(p.transform.position,bench.transform.position).ToString("F2",CultureInfo.InvariantCulture))+" eligible="+BenchAccess(p,bench)+" entry="+benches.ContainsKey(p.userID)+" uiLayer="+UiLayer(p));
            }
        }
        [ConsoleCommand("m249forge.review")]
        private void ReviewCommand(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&!arg.IsAdmin)return;
            if(store==null){arg.ReplyWith("Ledger unavailable");return;}
            string id=arg.GetString(0);if(!string.IsNullOrEmpty(id)&&store.Plans.TryGetValue(id,out var p)){arg.ReplyWith(JsonConvert.SerializeObject(new{Plan=p,Progress=store.Progress[id]}));return;}
            arg.ReplyWith(string.Join("\n",store.Plans.Where(p=>store.Progress[p.Key].Phase!="done"&&store.Progress[p.Key].Phase!="cancelled").Take(32).Select(p=>p.Key+" "+store.Progress[p.Key].Phase)));
        }
        private static bool SamePayload(Item item,string expected)
        {
            using(var a=ProtoBuf.Item.Deserialize(Convert.FromBase64String(Payload(item))))
            using(var b=ProtoBuf.Item.Deserialize(Convert.FromBase64String(expected)))
            {
                a.slot=b.slot=0;a.removetime=b.removetime=0;a.heldEntity=b.heldEntity=default(NetworkableId);a.worldEntity=b.worldEntity=default(NetworkableId);
                return a.ToProtoBytes().SequenceEqual(b.ToProtoBytes());
            }
        }
        [ConsoleCommand("m249forge.resume")]
        private void ResumeCommand(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&!arg.IsAdmin)return;
            string id=arg.GetString(0);
            if(!Available()||id==null||!store.Plans.TryGetValue(id,out var plan)||!store.Progress.TryGetValue(id,out var step)||!step.Paid||(step.Phase!="review"&&step.Phase!="paid"&&step.Phase!="applying")||!reviewByAccount.TryGetValue(plan.Player,out var reviews)||!reviews.Contains(id))
            {arg.ReplyWith("Only a durably paid review with intact original inputs can resume; uncertain payments are never charged/refunded here.");return;}
            var player=BasePlayer.FindByID(plan.Player);
            if(player==null||jobs.ContainsKey(plan.Player)||!benches.TryGetValue(plan.Player,out var bench)||!BenchAccess(player,bench)||work.Count>=8)
            {arg.ReplyWith("Player must be online at a tier-three workbench and have no active upgrade.");return;}
            DroppedItemContainer bag=null;
            if(step.RescueEntity!=0){bag=BaseNetworkable.serverEntities.Find(new NetworkableId(step.RescueEntity)) as DroppedItemContainer;if(!ProtectRescue(bag)){arg.ReplyWith("Recovery container identity mismatch; no changes.");return;}}
            try
            {
                var current=Inventory(player).ToList();if(bag?.inventory!=null)current.AddRange(bag.inventory.itemList);
                var main=current.SingleOrDefault(i=>i.uid.Value==plan.MainUid);var donors=new List<Item>();
                if(main==null||!Owned(player,main)||!SamePayload(main,plan.MainPayload))throw new Exception("Main weapon differs from frozen input");
                foreach(var input in plan.Inputs){var item=current.SingleOrDefault(i=>i.uid.Value==input.Uid);if(item==null||!IsM2(item)||!SamePayload(item,input.Payload))throw new Exception("An original donor/attachment/magazine changed or was already consumed");donors.Add(item);}
                var j=new Job{Player=player,Bench=bench,Main=main,Donors=donors,Plan=plan,Stage="detach",Paid=true,PaymentStarted=true,Escrow=bag?.inventory};
                if(!ReturnSpace(j))throw new Exception("Free attachment/ammunition return space first");
                if(escrowJob!=null)throw new Exception("Another paid upgrade is settling");
                if(step.Phase!="review"&&!store.Step(plan.Id,"review",step.Index,"operator-review-intact-inputs"))throw new Exception("Cannot persist operator review");
                if(!store.ResumePaid(plan))throw new Exception("Ledger cannot resume this state");
                if(j.Escrow==null){j.Escrow=new ItemContainer();j.Escrow.ServerInitialize(null,24);j.Escrow.GiveUID();}
                jobs[plan.Player]=j;escrowJob=j;views[plan.Player]=new View{Selected=plan.MainUid};DrawBusy(player);work.Enqueue(j);ScheduleWork();
                arg.ReplyWith("Resuming original paid operation; no additional withdrawal.");
            }
            catch(Exception error){arg.ReplyWith("No recovery applied: "+error.Message);}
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
        // SHARED HELPERS
    }
}
