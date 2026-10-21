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
    [Info("TankChallengeLoot", "OWALabuy", "1.0.3")]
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
        private sealed class Claim { public ulong Id, Token; public string Prefab; public List<ulong> Members; public bool Filled; }
        private string DataPath => Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
        private static bool Tagged(BaseEntity e) => e != null && (e.OwnerID >> 48) == 0x7A11;
        private static bool EnemyTag(BaseEntity e)=>e!=null&&(e.OwnerID>>48)==0x7A12;
        private bool Orphan(BaseEntity e)=>EnemyTag(e)&&!(TankChallenge?.Call("OwnsEntity",e) is bool owned&&owned);
        private object OnNpcTarget(BaseEntity npc,BaseEntity target)=>Orphan(npc)?(object)true:null;
        private bool IsReady() => healthy && patched && PreventLooting != null && PreventLooting.IsLoaded;
        private void Init() { instance = this; }
        private void OnServerInitialized()
        {
            try
            {
                if (File.Exists(DataPath)) claims = JsonConvert.DeserializeObject<Dictionary<ulong, Claim>>(File.ReadAllText(DataPath));
                if (claims == null || claims.Values.Any(c => c.Members == null || c.Prefab == null)) throw new Exception("Invalid reward ledger");
                healthy = true;
                foreach (var claim in claims.Values) IndexContainers(Resolve(claim));
                Install();
                timer.Every(60, Sweep);
                NextTick(()=>{foreach(var corpse in claims.Values.Select(Resolve).OfType<NPCPlayerCorpse>().ToArray())ConvertCorpseToBag(corpse);});
            }
            catch (Exception ex) { healthy = false; PrintError("Reward protection closed: " + ex.Message); }
        }
        private bool Save()
        {
            try
            {
                string temp = DataPath + ".new";
                using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file)) { writer.Write(JsonConvert.SerializeObject(claims)); writer.Flush(); file.Flush(true); }
                if (File.Exists(DataPath)) File.Replace(temp, DataPath, null); else File.Move(temp, DataPath);
                return true;
            }
            catch (Exception ex) { healthy = false; PrintError("Cannot persist reward ownership: " + ex.Message); return false; }
        }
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
            return Save();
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
            var c = Find(e); if (c != null) { c.Filled = true; Save(); }
            if(e is NPCPlayerCorpse corpse)NextTick(()=>ConvertCorpseToBag(corpse));
        }
        private void ConvertCorpseToBag(NPCPlayerCorpse corpse)
        {
            if(!IsReady()||corpse==null||corpse.IsDestroyed||corpse.containers==null)return;
            var claim=Find(corpse);if(claim==null||!claim.Filled)return;
            if(corpse.IsOpen()){timer.Once(1f,()=>ConvertCorpseToBag(corpse));return;}
            var items=corpse.containers.SelectMany(c=>c.itemList).ToArray();
            if(items.Length==0)return;
            var amounts=items.Select(i=>i.amount).ToArray();
            // Move the already rolled loot through Rust's existing corpse-to-bag chain.
            // The scoped transfer hook registers the bag with the exact same members.
            corpse.DropItems();
            bool complete=items.Select((item,index)=>new{item,index}).All(x=>
                x.item.amount==amounts[x.index]&&ContainerEntity(x.item.parent) is DroppedItemContainer bag&&
                Find(bag) is Claim target&&target.Filled&&target.Members.SequenceEqual(claim.Members));
            if(!complete){PrintError("Corpse bag transfer incomplete; preserving source, no loot reroll: "+corpse.net.ID);return;}
            corpse.blockBagDrop=true;corpse.Kill();
            Puts("Scientist loot moved to visible bag: "+items.Length+" original item stacks; ownership preserved.");
        }
        private bool OwnsEntity(BaseEntity e) => Find(e) != null || Tagged(e);
        private object LootDecision(BasePlayer player, BaseEntity entity)
        {
            var c = Find(entity); if (c == null && !Tagged(entity)) return null;
            return IsReady() && c != null && c.Filled && player != null && !player.IsNpc && c.Members.Contains(player.userID) ? null : (object)false;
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
            if (!OwnsEntity(from) && !OwnsEntity(to)) return true;
            if (ReferenceEquals(item?.parent, destination)) return actor == null || LootDecision(actor, from) == null;
            // Native corpse-to-bag movement is synchronous and scoped to the exact source claim.
            if (actor == null && source != null && ReferenceEquals(source, bagScope) && target != null &&
                source.Members.SequenceEqual(target.Members) && creating.Contains(to)) return true;
            if (OwnsEntity(to)) return actor == null && creating.Contains(to) && (item?.parent == null || item.parent.playerOwner is NPCPlayer);
            var player = destination?.playerOwner;
            return player != null && (actor == null || actor == player) && LootDecision(player, from) == null;
        }
        private void OnEntitySpawned(BaseEntity e)
        {
            if (e == null) return;
            if (pending.TryGetValue(e, out var c)) Register(e, c.Members.ToArray(), creating.Contains(e));
            else if (bagScope != null && e is DroppedItemContainer)
                if (!Register(e, bagScope.Members.ToArray(), true)) PrintError("Bag ownership could not be persisted; access stays closed");
        }
        private void OnCorpsePopulate(BaseEntity npc, LootableCorpse corpse)
        { if (Find(corpse) != null) IndexContainers(corpse); }
        private void OnEntityKill(BaseNetworkable entity) { ForgetContainers(entity as BaseEntity); }
        private void Sweep()
        {
            if (!healthy) return;
            bool changed = false;
            foreach (var c in claims.Values.ToArray()) if (Resolve(c) == null) { claims.Remove(c.Id); changed = true; }
            if (changed) Save();
        }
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
            if(instance?.TankChallenge?.Call("ReserveSignal",__instance.GetOwnerPlayer(),item) is bool ready&&ready)return true;
            __instance.GetOwnerPlayer()?.ChatMessage("坦克挑战暂不可用，坦克烟未消耗。");return false;
        }
        private static bool OrphanPrefix(BradleyAPC __instance)=>instance?.Orphan(__instance)!=true;
        private static bool PreventPrefix(BasePlayer __0, BaseEntity __1, ref object __result)
        { if (instance?.OwnsEntity(__1) != true) return true; __result = instance.LootDecision(__0, __1); return false; }
        private static bool MovePrefix(Item __instance, ItemContainer __0, BasePlayer __4, ref bool __result)
        { if(__4!=null&&instance?.TankChallenge?.Call("IsReservedItem",__instance) is bool reserved&&reserved){__result=false;return false;}
          if (instance == null || instance.Transfer(__instance, __0, __4)) return true; __result = false; return false; }
        private static bool DebrisPrefix(HelicopterDebris __instance, HitInfo __0)
        { return instance?.OwnsEntity(__instance) != true || instance.CanEntityTakeDamage(__instance, __0) is bool ok && ok; }
        private static bool FillPrefix(LootContainer __instance) => instance?.Find(__instance)?.Filled != true;
        private static void BagPrefix(LootableCorpse __instance, out Claim __state)
        { __state = bagScope; bagScope = instance?.Find(__instance); }
        private static void BagFinalizer(Claim __state)
        {
            if (instance != null && bagScope != null)
                foreach (var e in instance.creating.Where(e => e is DroppedItemContainer).ToArray()) instance.FinishNative(e);
            bagScope = __state;
        }
        private void CleanupTestRewards()
        {foreach(var c in claims.Values.Where(c=>c.Members.SequenceEqual(new ulong[]{1})).ToArray()){var e=Resolve(c);if(e!=null)e.Kill();claims.Remove(c.Id);}Save();}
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
        private void Unload() { if (healthy) Save(); harmony?.UnpatchAll(PatchId); containerOwners.Clear(); entityContainers.Clear(); instance = null; }
    }
}
