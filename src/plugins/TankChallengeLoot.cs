using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("TankChallengeLoot", "OWALabuy", "1.1.3")]
    [Description("Persistent snapshot ownership for summoned tank rewards, independent of active battles.")]
    public class TankChallengeLoot : RustPlugin
    {
        [PluginReference] private Plugin PreventLooting, TankChallenge;
        private const string PatchId = "owalabuy.tankchallengeloot";
        private static TankChallengeLoot instance;
        private Harmony harmony;
        private bool healthy, patched;
        private Dictionary<ulong, Claim> claims = new Dictionary<ulong, Claim>();
        // Local reuse of ConvoyEvent's exact container-owner index; no global movement scans.
        private readonly Dictionary<ItemContainer, BaseEntity> containerOwners = new Dictionary<ItemContainer, BaseEntity>();
        private readonly Dictionary<BaseEntity, HashSet<ItemContainer>> entityContainers = new Dictionary<BaseEntity, HashSet<ItemContainer>>();
        private readonly Dictionary<BaseEntity, Claim> pending = new Dictionary<BaseEntity, Claim>();
        private readonly HashSet<BaseEntity> creating = new HashSet<BaseEntity>();
        private static Claim bagScope;
        private static BagScopeState bagContext;
        private sealed class BagScopeState
        {public BagScopeState Previous;public Claim Claim;public TankChallengeLoot Host;public ClaimStore Store;public RecordJournal Journal;public BaseEntity Source;public readonly List<BaseEntity> Bags=new List<BaseEntity>();public readonly HashSet<Item> Items=new HashSet<Item>();public bool Valid;}
        private bool BagContextCurrent() => bagContext!=null&&bagContext.Valid&&ReferenceEquals(bagContext.Host,this)&&ReferenceEquals(bagContext.Claim,bagScope)&&ClaimContext(bagContext.Store,bagContext.Journal,bagScope,bagContext.Source);
        private sealed class Claim { public ulong Id, Token; public string Prefab; public List<ulong> Members; public bool Filled; }
        private sealed class ClaimStore { public string SaveIdentity; public int Version = 1; public long Sequence; public Dictionary<ulong, Claim> Claims = new Dictionary<ulong, Claim>(); }
        private ClaimStore claimStore;
        private RecordJournal claimJournal;
        private int nativeBatchDepth;
        private readonly LinkedList<Claim> claimSweep = new LinkedList<Claim>();
        private readonly Dictionary<ulong,LinkedListNode<Claim>> claimSweepNodes = new Dictionary<ulong,LinkedListNode<Claim>>();
        private readonly Dictionary<ulong,Claim> retiredClaims = new Dictionary<ulong,Claim>();
        private readonly LinkedList<NPCPlayerCorpse> conversionQueue = new LinkedList<NPCPlayerCorpse>();
        private readonly Dictionary<NPCPlayerCorpse,LinkedListNode<NPCPlayerCorpse>> conversionNodes = new Dictionary<NPCPlayerCorpse,LinkedListNode<NPCPlayerCorpse>>();
        private readonly Dictionary<NPCPlayerCorpse,double> conversionDue = new Dictionary<NPCPlayerCorpse,double>();
        private readonly HashSet<NPCPlayerCorpse> converting = new HashSet<NPCPlayerCorpse>();
        private bool workScheduled, conversionOverflow;
        private int workGeneration, sweepRemaining, workFrame=-1;
        private long claimBirth;
        private uint claimSeed, claimSize;
        private string claimWipe;
        private static double WorkNow => Time.realtimeSinceStartupAsDouble;
        private bool ClaimWorldCurrent() => claimStore!=null&&SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks==claimBirth&&World.Seed==claimSeed&&World.Size==claimSize&&SaveRestore.WipeId==claimWipe;
        private bool ClaimContext(ClaimStore store,RecordJournal journal,Claim claim,BaseEntity entity)
        {return ReferenceEquals(instance,this)&&healthy&&ClaimWorldCurrent()&&ReferenceEquals(store,claimStore)&&ReferenceEquals(journal,claimJournal)&&entity!=null&&!entity.IsDestroyed&&ReferenceEquals(Find(entity),claim)&&ReferenceEquals(Resolve(claim),entity);}
        private void TrackClaim(Claim claim)
        {
            if(claimSweepNodes.TryGetValue(claim.Id,out var old))claimSweep.Remove(old);
            claimSweepNodes[claim.Id]=claimSweep.AddLast(claim);
        }
        private void QueueClaimRetirement(Claim claim)
        {
            if(!claims.TryGetValue(claim.Id,out var current)||!ReferenceEquals(current,claim))
            {if(claimSweepNodes.TryGetValue(claim.Id,out var stale)&&ReferenceEquals(stale.Value,claim)){claimSweep.Remove(stale);claimSweepNodes.Remove(claim.Id);}return;}
            // Keep the original indexed obligation when the bounded queue is full; the next sweep retries it.
            if(retiredClaims.Count>=8192&&!retiredClaims.ContainsKey(claim.Id))return;
            claims.Remove(claim.Id);retiredClaims[claim.Id]=claim;
            if(claimSweepNodes.TryGetValue(claim.Id,out var node)){claimSweep.Remove(node);claimSweepNodes.Remove(claim.Id);}
            ScheduleWork();
        }
        private void QueueCorpseConversion(NPCPlayerCorpse corpse)
        {
            if(corpse==null||corpse.IsDestroyed||conversionNodes.ContainsKey(corpse)||converting.Contains(corpse))return;
            if(conversionNodes.Count>=1024){if(!conversionOverflow){conversionOverflow=true;PrintWarning("Corpse conversion queue full; source loot retained for maintenance retry");}return;}
            conversionNodes[corpse]=conversionQueue.AddLast(corpse);conversionDue[corpse]=WorkNow;ScheduleWork();
        }
        private void ScheduleWork(float delay=0.01f)
        {
            if(workScheduled||!healthy)return;workScheduled=true;int generation=workGeneration;
            timer.Once(delay,()=>{if(generation!=workGeneration)return;workScheduled=false;PumpWork();});
        }
        private void PumpWork()
        {
            if(!healthy||!ReferenceEquals(instance,this)||!ClaimWorldCurrent())return;
            if(workFrame==Time.frameCount||!RewardFrameBudget.TryTake(Time.frameCount)){ScheduleWork();return;}
            workFrame=Time.frameCount;
            if(retiredClaims.Count>0)
            {
                var batch=new Dictionary<string,object>();var ids=new List<ulong>(32);
                foreach(var pair in retiredClaims)
                {
                    ids.Add(pair.Key);
                    if(!claims.ContainsKey(pair.Key))batch[pair.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)]=null;
                    if(ids.Count==32)break;
                }
                try {if(batch.Count>0)claimJournal.Append(batch);foreach(var id in ids)retiredClaims.Remove(id);}
                catch(Exception ex){healthy=false;PrintError("Cannot retire reward ownership: "+ex.Message);return;}
            }
            else if(conversionQueue.First!=null&&conversionDue[conversionQueue.First.Value]<=WorkNow)
            {
                var corpse=conversionQueue.First.Value;conversionQueue.RemoveFirst();conversionNodes.Remove(corpse);conversionDue.Remove(corpse);conversionOverflow=false;
                if(corpse!=null&&!corpse.IsDestroyed&&corpse.IsOpen())
                {QueueCorpseConversion(corpse);conversionDue[corpse]=WorkNow+1;}
                else {converting.Add(corpse);try{ConvertCorpseToBag(corpse);}catch(Exception ex){PrintError("Corpse conversion paused; original loot retained: "+ex.Message);}finally{converting.Remove(corpse);}}
            }
            else if(sweepRemaining>0&&claimSweep.First!=null)
            {
                int remaining=Math.Min(128,sweepRemaining);var watch=System.Diagnostics.Stopwatch.StartNew();
                while(remaining-->0&&sweepRemaining>0&&claimSweep.First!=null)
                {
                    sweepRemaining--;var node=claimSweep.First;claimSweep.RemoveFirst();claimSweep.AddLast(node);
                    var claim=node.Value;var entity=Resolve(claim);
                    if(entity==null)QueueClaimRetirement(claim);
                    else if(entity is NPCPlayerCorpse corpse&&claim.Filled)QueueCorpseConversion(corpse);
                    if(watch.Elapsed.TotalMilliseconds>=2)break;
                }
            }
            if(retiredClaims.Count>0||sweepRemaining>0&&claimSweep.Count>0||conversionQueue.Count>0)
                ScheduleWork(retiredClaims.Count==0&&sweepRemaining==0&&conversionQueue.First!=null&&conversionDue[conversionQueue.First.Value]>WorkNow?1f:0.01f);
        }
        private readonly Dictionary<string, object> nativeBatchRecords = new Dictionary<string, object>();
        private string StatePath => Path.Combine(Interface.Oxide.DataDirectory, Name, "claims.json");
        private string DataPath => Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
        private static bool Tagged(BaseEntity e) => e != null && (e.OwnerID >> 48) == 0x7A11;
        private static bool EnemyTag(BaseEntity e)=>e!=null&&(e.OwnerID>>48)==0x7A12;
        private bool Orphan(BaseEntity e)=>EnemyTag(e)&&!(TankChallenge?.Call("OwnsEntity",e) is bool owned&&owned);
        private object OnNpcTarget(BaseEntity npc,BaseEntity target)=>Orphan(npc)?(object)true:null;
        private bool IsReady() => healthy && patched && PreventLooting != null && PreventLooting.IsLoaded && ClaimWorldCurrent();
        private void Init() { instance = this; }
        private void OnServerInitialized()
        {
            try
            {
                if (File.Exists(StatePath)) claimStore = JsonConvert.DeserializeObject<ClaimStore>(File.ReadAllText(StatePath));
                else claimStore = new ClaimStore { Claims = File.Exists(DataPath) ? JsonConvert.DeserializeObject<Dictionary<ulong, Claim>>(File.ReadAllText(DataPath)) : new Dictionary<ulong, Claim>() };
                if (claimStore == null || claimStore.Version != 1 || claimStore.Sequence < 0 || claimStore.Claims == null) throw new Exception("Invalid reward ledger");
                claims = claimStore.Claims;
                ValidateClaims();
                claimJournal = new RecordJournal(Path.Combine(Interface.Oxide.DataDirectory, Name, "claims.journal"), "TankChallengeLoot/v1", claimStore.Sequence, (key, value) =>
                {
                    ulong id;
                    if (!ulong.TryParse(key, out id) || id == 0) throw new Exception("Invalid claim identity");
                    if(value.Type==Newtonsoft.Json.Linq.JTokenType.Null){claims.Remove(id);return;}
                    var claim = value.ToObject<Claim>();
                    if (claim == null || claim.Id != id || claim.Token == 0 || claim.Members == null || claim.Members.Count == 0 || string.IsNullOrEmpty(claim.Prefab)) throw new Exception("Invalid claim delta");
                    claims[id] = claim;
                });
                ValidateClaims(); BindClaimMap(); healthy = true;
                claimJournal.Checkpoint(WriteClaimSnapshot, true);
                claimBirth=SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks;claimSeed=World.Seed;claimSize=World.Size;claimWipe=SaveRestore.WipeId;
                foreach (var claim in claims.Values){TrackClaim(claim);var entity=Resolve(claim);IndexContainers(entity);if(entity is NPCPlayerCorpse corpse&&claim.Filled)QueueCorpseConversion(corpse);}
                Install();
                timer.Every(60, Sweep);
                Sweep();
            }
            catch (Exception ex) { healthy = false; PrintError("Reward protection closed: " + ex.Message); }
        }
        private void BindClaimMap()
        {
            string current = MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
            if (MapIdentity.SameSave(claimStore.SaveIdentity, current)) { claimStore.SaveIdentity = current; return; }
            if (claims.Count > 0) MapIdentity.Archive(StatePath, claimStore);
            claimStore = new ClaimStore { SaveIdentity = current, Sequence = claimJournal.Sequence };
            claims = claimStore.Claims;
            claimJournal.Checkpoint(WriteClaimSnapshot, true);
        }
        private void ValidateClaims()
        {
            if (claims.Any(entry => entry.Value == null || entry.Value.Id != entry.Key || entry.Value.Id == 0 || entry.Value.Token == 0 || entry.Value.Members == null || entry.Value.Members.Count == 0 || string.IsNullOrEmpty(entry.Value.Prefab))) throw new Exception("Invalid reward claims");
        }
        private void WriteClaimSnapshot(long sequence)
        {
            claimStore.Sequence = sequence;
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
            string temp = StatePath + ".new";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file)) { writer.Write(JsonConvert.SerializeObject(claimStore)); writer.Flush(); file.Flush(true); }
            if (File.Exists(StatePath)) File.Replace(temp, StatePath, null); else File.Move(temp, StatePath);
        }
        private bool Save(bool force = false)
        {
            if (!healthy || claimJournal == null || !ClaimWorldCurrent()) return false;
            try {bool committed=force||claimJournal.Bytes>0;claimJournal.Checkpoint(WriteClaimSnapshot, force);if(committed)retiredClaims.Clear();return true;}
            catch (Exception ex) { healthy = false; PrintError("Cannot checkpoint reward ownership: " + ex.Message); return false; }
        }
        private bool SaveClaim(Claim claim)
        {
            if (!healthy || claimJournal == null || !ClaimWorldCurrent()) return false;
            TrackClaim(claim);retiredClaims.Remove(claim.Id);
            string key = claim.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (nativeBatchDepth > 0)
            {
                if (nativeBatchRecords.Count >= 512 && !nativeBatchRecords.ContainsKey(key)) { healthy = false; PrintError("Native reward batch capacity exceeded"); return false; }
                nativeBatchRecords[key] = claim; return true;
            }
            try { claimJournal.Append(key, claim); return true; }
            catch (Exception ex) { healthy = false; PrintError("Cannot persist reward ownership: " + ex.Message); return false; }
        }
        private int RewardBatchProtocol() => 1;
        private bool BeginNativeRewards()
        { if (!IsReady()) return false; nativeBatchDepth++; return true; }
        private bool BeginNativeCleanup()
        { if (!healthy || claimJournal == null || !ClaimWorldCurrent()) return false; nativeBatchDepth++; return true; }
        private bool EndNativeRewards()
        {
            if (nativeBatchDepth <= 0) return false;
            if (--nativeBatchDepth > 0) return healthy;
            try
            {
                if (!healthy) return false;
                if (nativeBatchRecords.Count > 0) claimJournal.Append(nativeBatchRecords);
                return true;
            }
            catch (Exception ex) { healthy = false; PrintError("Cannot commit native reward ownership: " + ex.Message); return false; }
            finally { nativeBatchRecords.Clear(); }
        }
        private void OnServerSave() { if (nativeBatchDepth==0 && claimJournal != null && claimJournal.Bytes >= 4L * 1024 * 1024) Save(); }
        private Claim Find(BaseEntity e)
        {
            if (ReferenceEquals(e, null)) return null;
            if (pending.TryGetValue(e, out var p)) return p;
            if (e == null || e.net == null) return null;
            return claims.TryGetValue(e.net.ID.Value, out var c) && e.OwnerID == c.Token && e.PrefabName == c.Prefab ? c : null;
        }
        private BaseEntity Resolve(Claim c)
        {
            var e = BaseNetworkable.serverEntities.Find(new NetworkableId(c.Id)) as BaseEntity;
            return e != null && e.OwnerID == c.Token && e.PrefabName == c.Prefab ? e : null;
        }
        private bool Register(BaseEntity e, ulong[] members, bool nativeCreation = false)
        {
            if (!IsReady() || e == null || members == null || members.Length == 0) return false;
            var c = Find(e);
            if (c == null)
            {
                c = new Claim { Token = 0x7A11000000000000UL | (BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) & 0x0000FFFFFFFFFFFFUL),
                    Prefab = e.PrefabName, Members = members.Distinct().ToList() };
                e.OwnerID = c.Token; e.enableSaving = true; pending[e] = c;
            }
            if (nativeCreation) creating.Add(e);
            if (e.net == null) return true;
            c.Id = e.net.ID.Value; claims[c.Id] = c; pending.Remove(e); IndexContainers(e);
            return SaveClaim(c);
        }
        // Read-only proof of the existing native input window; never grants a bypass.
        private bool CanAppendNative(BaseEntity e)
        {
            var claim = Find(e);
            return IsReady() && e != null && !e.IsDestroyed && claim != null && !claim.Filled && creating.Contains(e);
        }
        private void FinishNative(BaseEntity e)
        {
            creating.Remove(e);
            var c = Find(e); if (c != null && !c.Filled) { c.Filled = true; SaveClaim(c); }
            if(e is NPCPlayerCorpse corpse)QueueCorpseConversion(corpse);
        }
        private void ConvertCorpseToBag(NPCPlayerCorpse corpse)
        {
            if(!IsReady()||corpse==null||corpse.IsDestroyed||corpse.containers==null)return;
            var claim=Find(corpse);if(claim==null||!claim.Filled)return;
            if(corpse.IsOpen()){QueueCorpseConversion(corpse);return;}
            var store=claimStore;var journal=claimJournal;
            if(!ClaimContext(store,journal,claim,corpse)||corpse.containers.Length>8||corpse.children!=null&&corpse.children.Count>0)return;
            int count=0;foreach(var container in corpse.containers){if(container==null||container.itemList==null)return;count+=container.itemList.Count;if(count>128){PrintWarning("Corpse item boundary exceeded; source preserved");return;}}
            var items=corpse.containers.SelectMany(c=>c.itemList).ToArray();
            if(items.Length==0)return;
            var amounts=items.Select(i=>i.amount).ToArray();
            // Move the already rolled loot through Rust's existing corpse-to-bag chain.
            // The scoped transfer hook registers the bag with the exact same members.
            if(!BeginNativeCleanup())return;
            bool durable;
            try{corpse.DropItems();}finally{durable=EndNativeRewards();}
            if(!durable||!ClaimContext(store,journal,claim,corpse))return;
            bool complete=items.Select((item,index)=>new{item,index}).All(x=>
                x.item.amount==amounts[x.index]&&ContainerEntity(x.item.parent) is DroppedItemContainer bag&&
                Find(bag) is Claim target&&target.Filled&&target.Members.SequenceEqual(claim.Members));
            if(!complete){PrintError("Corpse bag transfer incomplete; preserving source, no loot reroll: "+corpse.net.ID);return;}
            if(corpse.children!=null&&corpse.children.Count>0||!ClaimContext(store,journal,claim,corpse))return;
            corpse.blockBagDrop=true;corpse.Kill();
            Puts("Scientist loot moved to visible bag: "+items.Length+" original item stacks; ownership preserved.");
        }
        private bool OwnsEntity(BaseEntity e) => Find(e) != null || Tagged(e);
        private object LootDecision(BasePlayer player, BaseEntity entity)
        {
            var c = Find(entity); if (c == null && !Tagged(entity)) return null;
            return IsReady() && c != null && c.Filled && nativeBatchDepth == 0 && player != null && !player.IsNpc && c.Members.Contains(player.userID) ? null : (object)false;
        }
        private object CanLootEntity(BasePlayer p, StorageContainer e) => LootDecision(p, e);
        private object CanLootEntity(BasePlayer p, LootableCorpse e) => LootDecision(p, e);
        private object CanLootEntity(BasePlayer p, DroppedItemContainer e) => LootDecision(p, e);
        private object CanPickupEntity(BasePlayer p, BaseEntity e) => OwnsEntity(e) ? (object)false : null;
        private object CanEntityTakeDamage(BaseEntity e, HitInfo hit)
        {
            if(Orphan(e)||Orphan(hit?.Initiator)||OwnsEntity(hit?.Initiator))return false;
            if (!OwnsEntity(e)) return null;
            return e is HelicopterDebris && hit?.WeaponPrefab is BaseMelee && hit.Initiator == hit.InitiatorPlayer && LootDecision(hit.InitiatorPlayer, e) == null;
        }
        private object OnEntityTakeDamage(BaseCombatEntity e, HitInfo hit)
        {
            if (!(CanEntityTakeDamage(e, hit) is bool ok) || ok) return null;
            hit.damageTypes.Clear(); return true;
        }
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
        private bool Transfer(Item item, ItemContainer destination, BasePlayer actor)
        {
            var from = ContainerEntity(item?.parent); var to = ContainerEntity(destination);
            var source = Find(from); var target = Find(to);
            bool ownedFrom=source!=null||Tagged(from),ownedTo=target!=null||Tagged(to);
            if (!ownedFrom && !ownedTo) return true;
            if (ReferenceEquals(item?.parent, destination)) return actor == null || LootDecision(actor, from) == null;
            // Native corpse-to-bag movement is synchronous and scoped to the exact source claim.
            if (actor == null && source != null && ReferenceEquals(source, bagScope) && BagContextCurrent() && target != null &&
                source.Members.SequenceEqual(target.Members) && creating.Contains(to)) return true;
            if(actor==null&&item?.parent==null&&BagContextCurrent()&&ReferenceEquals(to,bagContext.Source)&&bagContext.Items.Contains(item))return true;
            if (ownedTo) return actor == null && creating.Contains(to) && (item?.parent == null || item.parent.playerOwner is NPCPlayer);
            var player = destination?.playerOwner;
            return player != null && (actor == null || actor == player) && LootDecision(player, from) == null;
        }
        private void OnEntitySpawned(BaseEntity e)
        {
            if (e == null) return;
            if (pending.TryGetValue(e, out var c)) Register(e, c.Members.ToArray(), creating.Contains(e));
            else if (bagScope != null && e is DroppedItemContainer)
            {
                if(!BagContextCurrent()){e.OwnerID=0x7A11000000000001UL;PrintError("Stale corpse transfer produced an unclaimed bag; access stays closed");return;}
                if(bagContext.Bags.Count>=128){e.OwnerID=0x7A11000000000001UL;healthy=false;PrintError("Native bag count limit exceeded; access stays closed");return;}
                bagContext.Bags.Add(e);
                if (!Register(e, bagScope.Members.ToArray(), true)) PrintError("Bag ownership could not be persisted; access stays closed");
            }
        }
        private void OnCorpsePopulate(BaseEntity npc, LootableCorpse corpse)
        { if (Find(corpse) != null) IndexContainers(corpse); }
        private void OnEntityKill(BaseNetworkable entity)
        {
            var owner=entity as BaseEntity;ForgetContainers(owner);
            if(ReferenceEquals(owner,null))return;
            var corpse=owner as NPCPlayerCorpse;
            if(!ReferenceEquals(corpse,null)&&conversionNodes.TryGetValue(corpse,out var node)){conversionQueue.Remove(node);conversionNodes.Remove(corpse);conversionDue.Remove(corpse);}
            var claim=Find(owner);if(claim!=null&&healthy&&ClaimWorldCurrent())QueueClaimRetirement(claim);
            pending.Remove(owner);creating.Remove(owner);
        }
        private void Sweep()
        {if(!healthy)return;if(sweepRemaining==0)sweepRemaining=claimSweep.Count;if(sweepRemaining>0)ScheduleWork();}
        private void Install()
        {
            if (!healthy || PreventLooting == null || !PreventLooting.IsLoaded) return;
            try
            {
                patched = false; harmony?.UnpatchAll(PatchId); harmony = new Harmony(PatchId);
                Patch(AccessTools.Method(PreventLooting.GetType(), "xCanLootEntity", new[] { typeof(BasePlayer), typeof(BaseEntity) }), nameof(PreventPrefix));
                Patch(AccessTools.Method(PreventLooting.GetType(), "CanLootEntity", new[] { typeof(BasePlayer), typeof(LootableCorpse) }), nameof(PreventPrefix));
                Patch(typeof(Item).GetMethods().Single(m => m.Name == "MoveToContainer"), nameof(MovePrefix));
                Patch(AccessTools.Method(typeof(HelicopterDebris), "OnAttacked", new[] { typeof(HitInfo) }), nameof(DebrisPrefix));
                Patch(AccessTools.Method(typeof(LootableCorpse), "DropItems", Type.EmptyTypes), nameof(BagPrefix), nameof(BagFinalizer));
                Patch(AccessTools.Method(typeof(LootContainer), "SpawnLoot", Type.EmptyTypes), nameof(FillPrefix));
                Patch(AccessTools.Method(typeof(BradleyAPC),"FixedUpdate"),nameof(OrphanPrefix));
                Patch(AccessTools.Method(typeof(ThrownWeapon),"DoThrow"),nameof(SignalPrefix));
                Patch(AccessTools.Method(typeof(ThrownWeapon),"DoDrop"),nameof(SignalPrefix));
                patched = true;
            }
            catch (Exception ex) { patched = false; PrintError("Protection patches unavailable: " + ex); }
        }
        private void Patch(MethodInfo method, string prefix, string finalizer = null)
        {
            if (method == null) throw new MissingMethodException(prefix);
            harmony.Patch(method, new HarmonyMethod(typeof(TankChallengeLoot), prefix), finalizer: finalizer == null ? null : new HarmonyMethod(typeof(TankChallengeLoot), finalizer));
        }
        private static bool SignalPrefix(ThrownWeapon __instance)
        {
            var item=__instance.GetItem();if(item?.info?.shortname!="supply.signal"||item.skin<78802410201UL||item.skin>78802410204UL)return true;
            var result=instance?.TankChallenge?.Call("ReserveSignal",__instance.GetOwnerPlayer(),item);
            if(result is bool ready&&ready)return true;
            __instance.GetOwnerPlayer()?.ChatMessage(result as string??"坦克挑战暂不可用，坦克烟未消耗。");return false;
        }
        private static bool OrphanPrefix(BradleyAPC __instance)=>instance?.Orphan(__instance)!=true;
        private static bool PreventPrefix(BasePlayer __0, BaseEntity __1, ref object __result)
        { if (instance?.OwnsEntity(__1) != true) return true; __result = instance.LootDecision(__0, __1); return false; }
        private static bool MovePrefix(Item __instance, ItemContainer __0, BasePlayer __4, ref bool __result)
        { if(__4!=null&&__instance?.info?.shortname=="supply.signal"&&__instance.skin>=78802410201UL&&__instance.skin<=78802410204UL&&instance?.TankChallenge?.Call("IsReservedItem",__instance) is bool reserved&&reserved){__result=false;return false;}
          if (instance == null || instance.Transfer(__instance, __0, __4)) return true; __result = false; return false; }
        private static bool DebrisPrefix(HelicopterDebris __instance, HitInfo __0)
        { return instance?.OwnsEntity(__instance) != true || instance.CanEntityTakeDamage(__instance, __0) is bool ok && ok; }
        private static bool FillPrefix(LootContainer __instance) => instance?.Find(__instance)?.Filled != true;
        private static bool BagPrefix(LootableCorpse __instance, out BagScopeState __state)
        {
            __state=bagContext;var host=instance;
            bagScope=host?.Find(__instance);
            bagContext=new BagScopeState{Previous=__state,Claim=bagScope,Host=host,Store=host?.claimStore,Journal=host?.claimJournal,Source=__instance};
            if(bagScope==null)return true;
            if(__instance.containers==null||__instance.containers.Length>8)return false;
            foreach(var container in __instance.containers)
            {
                if(container?.itemList==null)return false;
                foreach(var item in container.itemList){if(item==null||bagContext.Items.Count>=128)return false;bagContext.Items.Add(item);}
            }
            bagContext.Valid=true;return host.BagContextCurrent();
        }
        private static void BagFinalizer(BagScopeState __state)
        {
            var context=bagContext;
            try
            {
                var host=context?.Host;
                if(host!=null&&host.BagContextCurrent())
                    foreach(var entity in context.Bags)if(host.ClaimContext(context.Store,context.Journal,context.Claim,context.Source))host.FinishNative(entity);
            }
            finally{bagContext=__state;bagScope=__state?.Claim;}
        }
        private void CleanupTestRewards()
        {foreach(var c in claims.Values.Where(c=>c.Members.SequenceEqual(new ulong[]{1})).ToArray()){var e=Resolve(c);if(e!=null)e.Kill();claims.Remove(c.Id);}Save(true);}
        [ConsoleCommand("tankloot.test")]
        private void Test(ConsoleSystem.Arg arg)
        {
            if(arg.Connection!=null&&arg.Connection.authLevel<2)return;
            if(arg.GetString(0)=="audit")
            {arg.ReplyWith(JsonConvert.SerializeObject(claims.Values.Select(Resolve).Where(e=>e is NPCPlayerCorpse||e is DroppedItemContainer).Select(e=>new{kind=e.ShortPrefabName,items=(e as DroppedItemContainer)?.inventory?.itemList.Select(i=>new{uid=i.uid.Value,item=i.info.shortname,amount=i.amount}).ToArray(),test=Find(e).Members.SequenceEqual(new ulong[]{1}),filled=Find(e).Filled}).ToArray()));return;}
            if(arg.GetString(0)=="cleanup"){CleanupTestRewards();arg.ReplyWith("Exact isolated-test rewards removed");return;}
            var test=claims.Values.Where(c=>c.Members.SequenceEqual(new ulong[]{1})).Select(Resolve).Where(e=>e!=null).ToArray();
            if(arg.GetString(0)=="loot")
            {
                BaseEntity box=arg.GetString(1)=="bag"?test.OfType<DroppedItemContainer>().FirstOrDefault(c=>c.inventory?.itemList.Count>0):(BaseEntity)test.OfType<LootContainer>().FirstOrDefault(c=>c.inventory?.itemList.Count>0);
                var inventory=(box as LootContainer)?.inventory??(box as DroppedItemContainer)?.inventory;
                if(box==null){arg.ReplyWith("No isolated test crate");return;}
                var actor=GameManager.server.CreateEntity("assets/prefabs/player/player.prefab") as BasePlayer;
                if(actor==null){arg.ReplyWith("Cannot create nonspawned test actor");return;}
                var destination=new ItemContainer();destination.ServerInitialize(null,6);destination.GiveUID();destination.playerOwner=actor;
                try
                {
                    actor.userID=2;bool denied=LootDecision(actor,box) is bool no&&!no;
                    var item=inventory.itemList[0];bool strangerMove=Transfer(item,destination,actor);
                    actor.userID=1;bool allowed=LootDecision(actor,box)==null;
                    bool ownerMove=Transfer(item,destination,actor);
                    arg.ReplyWith($"snapshot: outsiderDenied={denied} outsiderTransferAllowed={strangerMove} ownerAllowed={allowed} ownerTransferAllowed={ownerMove}");
                }
                finally{destination.Kill();UnityEngine.Object.Destroy(actor.gameObject);}
                return;
            }
            arg.ReplyWith($"ready={IsReady()} testRewards={test.Length} crates={test.OfType<LootContainer>().Count()} corpses={test.OfType<NPCPlayerCorpse>().Count()} bags={test.OfType<DroppedItemContainer>().Count()} emptyCrates={test.OfType<LootContainer>().Count(c=>c.inventory==null||c.inventory.itemList.Count==0)}");
        }
        private void OnPluginLoaded(Plugin p) { if (p.Name == "PreventLooting") NextTick(Install); }
        private void OnPluginUnloaded(Plugin p) { if (p.Name == "PreventLooting") patched = false; }
        private void Unload() {workGeneration++;workScheduled=false;if(healthy)Save(true);harmony?.UnpatchAll(PatchId);containerOwners.Clear();entityContainers.Clear();claimSweep.Clear();claimSweepNodes.Clear();retiredClaims.Clear();conversionQueue.Clear();conversionNodes.Clear();conversionDue.Clear();converting.Clear();instance=null;}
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
    }
}
