// Scaling bridge adapted from WhiteThunder's MIT EntityScaleManager 3.0.0.
// See MeteorShowerPrototype.NOTICE.md and ../licenses/MIT-EntityScaleManager.txt.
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
    [Info("MeteorShowerPrototype", "OWALabuy", "0.2.2")]
    [Description("Controlled giant ore bench with optional finite settlement; automatic waves remain disabled.")]
    public sealed class MeteorShowerPrototype : RustPlugin
    {
        private const string PatchId = "local.rustserver.meteorprototype.v1";
        private const string C4Prefab = "assets/prefabs/tools/c4/explosive.timed.deployed.prefab";
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo MonumentsField = typeof(TerrainPath).GetField("Monuments", Members);
        private static readonly FieldInfo HealthField = typeof(ResourceEntity).GetField("health", Members);
        private static readonly FieldInfo CreatorField = typeof(TimedExplosive).GetField("creatorPlayer", Members);
        private static readonly MethodInfo UpdateStageMethod = AccessTools.Method(typeof(StagedResourceEntity), "UpdateNetworkStage", Type.EmptyTypes);
        private static MeteorShowerPrototype instance;
        [PluginReference] private Plugin BetterLoot;
        private Harmony harmony;
        private Settings settings;
        private bool ready, unloading;
        private int serial;
        private readonly Dictionary<int, Node> nodes = new Dictionary<int, Node>();
        private readonly Dictionary<TimedExplosive, Charge> charges = new Dictionary<TimedExplosive, Charge>();
        private readonly Dictionary<LootContainer, float> crates = new Dictionary<LootContainer, float>();
        private readonly HashSet<LootContainer> filledCrates = new HashSet<LootContainer>();
        private readonly Dictionary<ulong, Actor> actors = new Dictionary<ulong, Actor>();
        private Audit audit = new Audit();
        private bool auditReady;

        // BEGIN METEOR PURE RULES -- used verbatim by offline behavior tests.
        public static class Rules
        {
            public const float FullMeshWidth = 4.676335f;
            // Circumscribed horizontal circle includes the native collision mesh, not only visual width.
            public static float Radius(float width) => width * .72f;
            public static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
            public static bool DryGround(float ground, float mapWater, float ocean)
                => Finite(ground) && Finite(mapWater) && Finite(ocean) && ground > Math.Max(mapWater, ocean) + .5f;
            public static bool ValidWidth(float width) => width == 10f || width == 20f || width == 30f;
            public static bool MayManage(bool admin, bool connected, bool enabled, bool ready) => admin && connected && enabled && ready;
            public static bool MaySpawn(bool admin, bool connected, bool alive, bool enabled, bool ready, int count, int limit)
                => MayManage(admin, connected, enabled, ready) && alive && count >= 0 && count < limit;
            public static bool MayMine(float width, string tool)
                => width != 30f && (tool == "pickaxe" || tool == "stone.pickaxe" || tool == "icepick.salvaged" || tool == "jackhammer");
            public static int RequiredC4(float width) => width == 10f ? 5 : width == 20f ? 10 : 15;
            public static float Scale(float width) => width / FullMeshWidth;
            public static bool ValidFraction(float f) => Finite(f) && f >= .01f && f <= 1f;
            public static float EdgeGap(float x, float z, float minX, float maxX, float minZ, float maxZ, float radius)
            {
                float dx = Math.Max(minX - x, Math.Max(0f, x - maxX));
                float dz = Math.Max(minZ - z, Math.Max(0f, z - maxZ));
                return (float)Math.Sqrt((double)dx * dx + (double)dz * dz) - radius;
            }
            public static int Budget(string mineral, float width)
            {
                int tier = width == 10f ? 1 : width == 20f ? 2 : 3;
                switch (mineral)
                {
                    case "stone": case "sulfur": return 200000 * tier;
                    case "metal": return tier == 3 ? 400000 : 135000 * tier;
                    case "hqm": return 2500 * tier;
                    default: return 0;
                }
            }
            public static string ItemName(string mineral)
                => mineral == "stone" ? "stones" : mineral == "metal" ? "metal.ore" : mineral == "sulfur" ? "sulfur.ore" : mineral == "hqm" ? "hq.metal.ore" : null;
            public static int BlastShare(int total, int required)
                => total > 0 && required > 0 ? total / required : 0;
            public static int MiningShare(int total, float delay, float targetSeconds, float efficiency)
                => total <= 0 || !Finite(delay) || delay <= 0 || !Finite(targetSeconds) || targetSeconds <= 0 || !Finite(efficiency) || efficiency <= 0
                    ? 0 : (int)Math.Min(total, Math.Ceiling((double)total * delay * efficiency / targetSeconds));
            public static float Efficiency(string tool, float jackhammer)
                => tool == "jackhammer" ? jackhammer : tool == "stone.pickaxe" ? .75f : tool == "icepick.salvaged" ? 1.25f : 1f;
            public static bool AcceptBlast(ref bool consumed, bool attached, bool ownerBound, ref int blasts, int required)
            {
                if (consumed) return false;
                consumed = true; // even rejected/repeated callbacks cannot become a later successful charge.
                if (!attached || !ownerBound || blasts >= required) return false;
                blasts++; return true;
            }
        }
        // END METEOR PURE RULES

        private sealed class Settings
        {
            [JsonProperty("Enabled")] public bool Enabled = false;
            [JsonProperty("MaxActiveNodes")] public int MaxActiveNodes = 3;
            [JsonProperty("TestLifetimeMinutes")] public float LifetimeMinutes = 15f;
            [JsonProperty("EnableDepletion")] public bool Depletion = false;
            [JsonProperty("EnableRewards")] public bool Rewards = false;
            [JsonProperty("SmallPickSeconds")] public float SmallPickSeconds = 90f;
            [JsonProperty("MediumPickSeconds")] public float MediumPickSeconds = 240f;
            [JsonProperty("JackhammerEfficiency")] public float JackhammerEfficiency = 2f;
        }
        private sealed class Node
        {
            public int Id, PickHits, JackhammerHits, BlockedHits, AttachedC4, Blasts;
            public float Width, ExpireAt;
            public string Mineral, LastTool = "none";
            public Vector3 LastHit;
            public OreResourceEntity Ore;
            public Stock Stock;
            public bool ContainsCrate, Completing, Settling, Faulted;
            public readonly Dictionary<ulong, float> LastMineAt = new Dictionary<ulong, float>();
        }
        private sealed class Charge
        {
            public Node Node;
            public bool Consumed, OwnerBound;
            public ulong Owner;
            public int ReservedAmount;
            public Vector3 LastPosition;
        }
        // One stock shared by all miners and charges. Claimed units are removed BEFORE delivery hooks.
        public sealed class Stock
        {
            public int Total, Remaining, Reserved;
            public Stock(int total) { Total = Remaining = total; }
            public int Available => Math.Max(0, Remaining - Reserved);
            public int Reserve(int share)
            {
                int amount = Math.Min(Available, Math.Max(0, share));
                Reserved += amount; return amount;
            }
            public int Claim(int requested, bool reservation)
            {
                int amount = Math.Min(reservation ? Reserved : Available, Math.Max(0, requested));
                if (reservation) Reserved -= amount;
                Remaining -= amount; return amount;
            }
            public void Release(int amount) { Reserved -= Math.Min(Reserved, Math.Max(0, amount)); }
            public void Restore(int amount) { Remaining += Math.Min(Total - Remaining, Math.Max(0, amount)); }
        }
        private sealed class Actor
        {
            public ulong Id;
            public BasePlayer Player;
            public PlayerCorpse Corpse;
            public Vector3 LastPosition, DeathPosition;
            public bool Dead;
        }
        private sealed class Receipt
        {
            public string Id, Item, State;
            public ulong Actor;
            public int Requested, Delivered;
        }
        private sealed class Audit { public List<Receipt> Receipts = new List<Receipt>(); }
        private struct Delivery { public int Delivered; public bool Uncertain; }
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>();
                if (settings == null || settings.MaxActiveNodes < 1 || settings.MaxActiveNodes > 3 ||
                    !Rules.Finite(settings.LifetimeMinutes) || settings.LifetimeMinutes < 1f || settings.LifetimeMinutes > 30f ||
                    settings.Rewards && !settings.Depletion || !Rules.Finite(settings.SmallPickSeconds) || settings.SmallPickSeconds < 60f || settings.SmallPickSeconds > 120f ||
                    !Rules.Finite(settings.MediumPickSeconds) || settings.MediumPickSeconds < 180f || settings.MediumPickSeconds > 300f ||
                    !Rules.Finite(settings.JackhammerEfficiency) || settings.JackhammerEfficiency <= 1f || settings.JackhammerEfficiency > 5f)
                    throw new Exception("Invalid node limit, lifetime, depletion/rewards gate, mining duration or jackhammer efficiency.");
            }
            catch (Exception ex)
            {
                settings = new Settings();
                PrintError("Invalid prototype config; disabled without overwriting it: " + ex.Message);
            }
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private void OnServerInitialized()
        {
            if (!settings.Enabled) { Puts("Prototype disabled. No entities or patches created."); return; }
            instance = this;
            try
            {
                if (MonumentsField == null || HealthField == null || UpdateStageMethod == null || CreatorField == null)
                    throw new MissingMemberException("Native diagnostic members unavailable.");
                LoadAudit();
                if (settings.Rewards && !auditReady) throw new Exception("Reward audit unavailable or contains uncertain delivery; live settlement closed.");
                harmony = new Harmony(PatchId);
                harmony.UnpatchAll(PatchId); // idempotent installation; never remove another plugin's patches.
                Patch(typeof(OreResourceEntity), "OnAttacked", new[] { typeof(HitInfo) }, nameof(OreAttackPrefix));
                Patch(typeof(TimedExplosive), "DoStick", new[] { typeof(Vector3), typeof(Vector3), typeof(BaseEntity), typeof(Collider) }, nameof(StickPrefix));
                Patch(typeof(TimedExplosive), "Explode", new[] { typeof(Vector3) }, nameof(ExplodePrefix));
                Patch(typeof(HackableLockedCrate), "CreateMapMarker", new[] { typeof(float) }, nameof(MarkerPrefix));
                Patch(typeof(LootContainer), "SpawnLoot", Type.EmptyTypes, nameof(LootRefreshPrefix));
                ready = true;
                timer.Every(5f, Sweep);
                Puts("Giant ore bench ready. Depletion=" + settings.Depletion + "; rewards=" + settings.Rewards + "; automatic waves disabled.");
            }
            catch (Exception ex)
            {
                ready = false; harmony?.UnpatchAll(PatchId); instance = null;
                PrintError("Prototype closed after patch failure: " + ex.Message);
            }
        }
        private void Patch(Type type, string method, Type[] parameters, string prefix)
        {
            var original = AccessTools.Method(type, method, parameters);
            if (original == null) throw new MissingMethodException(type.Name, method);
            harmony.Patch(original, new HarmonyMethod(typeof(MeteorShowerPrototype), prefix));
        }
        private void Unload()
        {
            unloading = true; ready = false;
            // Kill attached test C4 before removing protection. No native explosion/refund/reward on cleanup.
            foreach (var node in nodes.Values.ToArray()) RemoveNode(node);
            foreach (var crate in crates.Keys.ToArray()) RemoveCrate(crate);
            actors.Clear();
            harmony?.UnpatchAll(PatchId);
            if (ReferenceEquals(instance, this)) instance = null;
        }
        private Node Find(BaseEntity entity) => entity == null ? null : nodes.Values.FirstOrDefault(n => ReferenceEquals(n.Ore, entity));
        private void Sweep()
        {
            if (unloading) return;
            foreach (var actor in actors.Values) ObserveActor(actor);
            foreach (var pair in charges.Where(p => p.Key == null || p.Key.IsDestroyed).ToArray()) RetireCharge(pair.Key, pair.Value, false);
            foreach (var crate in crates.ToArray())
                if (crate.Key == null || crate.Key.IsDestroyed || Time.realtimeSinceStartup >= crate.Value || crate.Key.inventory != null && crate.Key.inventory.itemList.Count == 0) RemoveCrate(crate.Key);
            foreach (var id in actors.Keys.Where(id => !charges.Values.Any(c => !c.Consumed && c.Owner == id)).ToArray()) actors.Remove(id);
            foreach (var node in nodes.Values.ToArray())
                if (node.Ore == null || node.Ore.IsDestroyed || Time.realtimeSinceStartup >= node.ExpireAt) RemoveNode(node);
        }
        private void OnEntityKill(BaseNetworkable entity)
        {
            var node = Find(entity as BaseEntity);
            if (node != null) RemoveNode(node, false); // native Kill already owns ore destruction; avoid re-entering it.
            if (entity is TimedExplosive explosive && charges.TryGetValue(explosive, out var charge)) RetireCharge(explosive, charge, false);
            if (entity is LootContainer crate) { crates.Remove(crate); filledCrates.Remove(crate); }
        }
        private void RemoveNode(Node node, bool killOre = true)
        {
            if (!nodes.Remove(node.Id)) return;
            foreach (var pair in charges.Where(p => ReferenceEquals(p.Value.Node, node)).ToArray())
            {
                RetireCharge(pair.Key, pair.Value, settings.Depletion && !pair.Value.Consumed);
                if (pair.Key != null && !pair.Key.IsDestroyed) pair.Key.Kill();
            }
            if (killOre && node.Ore != null && !node.Ore.IsDestroyed) { node.Ore.CleanupBonus(); node.Ore.Kill(); }
        }
        private static bool OreAttackPrefix(OreResourceEntity __instance, HitInfo __0)
        {
            var plugin = instance;
            var node = plugin?.Find(__instance);
            if (node == null) return true;
            // No native dispenser, weak-point bonus, health loss or finish reward in this test bench.
            plugin.RecordHit(node, __0);
            return false;
        }
        private void RecordHit(Node node, HitInfo hit)
        {
            if (hit == null) return;
            var player = hit.InitiatorPlayer;
            string tool = hit.Weapon?.GetItem()?.info?.shortname ?? "unknown";
            node.LastTool = tool; node.LastHit = hit.HitPositionWorld;
            if (player == null || !player.IsConnected || !player.IsAlive() || !Rules.MayMine(node.Width, tool)) { node.BlockedHits++; return; }
            if (tool == "jackhammer") node.JackhammerHits++; else node.PickHits++;
            if (!settings.Depletion || node.Completing || node.Settling || node.Faulted) return;
            var melee = hit.Weapon as BaseMelee;
            if (melee == null || player.IsNpc || !Rules.Finite(melee.repeatDelay) || melee.repeatDelay <= 0f) return;
            float now = Time.realtimeSinceStartup;
            if (node.LastMineAt.TryGetValue(player.userID, out float last) && now - last < melee.repeatDelay * .8f) return;
            node.LastMineAt[player.userID] = now;
            var actor = TrackActor(player);
            int amount = Rules.MiningShare(node.Stock.Total, melee.repeatDelay, node.Width == 10f ? settings.SmallPickSeconds : settings.MediumPickSeconds,
                Rules.Efficiency(tool, settings.JackhammerEfficiency));
            Settle(node, actor, node.Stock.Claim(amount, false));
        }
        private static void StickPrefix(TimedExplosive __instance, BaseEntity __2)
        {
            var plugin = instance;
            if (plugin == null || __instance == null || __instance.PrefabName != C4Prefab) return;
            var node = plugin.Find(__2);
            if (node == null && __2 is TimedExplosive) node = plugin.Find(__2.GetParentEntity());
            if (node == null || plugin.charges.ContainsKey(__instance)) return;
            // Per-instance replacement; never clear prefab/shared lists or touch unrelated explosives.
            __instance.damageTypes = new List<Rust.DamageTypeEntry>();
            __instance.playerDamage = new List<Rust.DamageTypeEntry>();
            __instance.enableSaving = false;
            var creator = CreatorField.GetValue(__instance) as BasePlayer;
            var charge = new Charge { Node = node, OwnerBound = creator != null && creator.userID != 0,
                Owner = creator != null ? (ulong)creator.userID : 0, LastPosition = creator != null ? creator.transform.position : __instance.transform.position };
            plugin.charges.Add(__instance, charge); node.AttachedC4++;
            if (!plugin.settings.Depletion) return;
            if (charge.OwnerBound) plugin.TrackActor(creator);
            int share = Rules.BlastShare(node.Stock.Total, Rules.RequiredC4(node.Width));
            // The final reservation includes integer remainder; miners cannot take reserved units.
            if (node.Stock.Available <= share + Rules.RequiredC4(node.Width)) share = node.Stock.Available;
            if (!node.Completing && !node.Faulted && charge.OwnerBound) charge.ReservedAmount = node.Stock.Reserve(share);
            if (charge.ReservedAmount > 0)
            {
                creator.ChatMessage((plugin.settings.Rewards ? "流星矿：" : "流星矿试运行（不发资源）：") + "本枚 C4 预留 " + charge.ReservedAmount + " " + Rules.ItemName(node.Mineral) + "，剩余可采 " + node.Stock.Available + "。");
                return;
            }
            // DoStick is a prefix: wait until native attachment returns before removing excess C4.
            plugin.NextTick(() =>
            {
                try { plugin.RetireCharge(__instance, charge, true); }
                finally { if (__instance != null && !__instance.IsDestroyed) __instance.Kill(); }
            });
        }
        private static bool ExplodePrefix(TimedExplosive __instance, Vector3 __0)
        {
            var plugin = instance;
            if (plugin == null || !plugin.charges.TryGetValue(__instance, out var charge)) return true;
            var node = charge.Node;
            bool attached = node.Ore != null && !node.Ore.IsDestroyed && ReferenceEquals(__instance.GetParentEntity(), node.Ore);
            bool accepted = false;
            try
            {
                if (!plugin.settings.Depletion)
                    accepted = Rules.AcceptBlast(ref charge.Consumed, attached, charge.OwnerBound, ref node.Blasts, Rules.RequiredC4(node.Width));
                else
                {
                    accepted = !charge.Consumed && attached && charge.OwnerBound && charge.ReservedAmount > 0 && !node.Completing && !node.Faulted;
                    if (!charge.Consumed)
                    {
                        charge.Consumed = true;
                        if (accepted)
                        {
                            int amount = node.Stock.Claim(charge.ReservedAmount, true); charge.ReservedAmount = 0; node.Blasts++;
                            plugin.Settle(node, plugin.ActorFor(charge), amount);
                        }
                        else plugin.ReleaseReservation(charge);
                    }
                }
                if (accepted && __instance.explosionEffect != null && !string.IsNullOrEmpty(__instance.explosionEffect.resourcePath))
                    Effect.server.Run(__instance.explosionEffect.resourcePath, __0, Vector3.up);
            }
            catch (Exception ex)
            {
                if (plugin.settings.Depletion) node.Faulted = true;
                plugin.PrintWarning("C4 processing stopped: " + ex.Message);
            }
            finally { if (__instance != null && !__instance.IsDestroyed) __instance.Kill(); }
            return false;
        }
        private void LoadAudit()
        {
            auditReady = !settings.Rewards;
            if (!settings.Rewards) return;
            try
            {
                audit = Interface.Oxide.DataFileSystem.ReadObject<Audit>(Name + "/settlements") ?? new Audit();
                if (audit.Receipts == null) throw new Exception("Missing receipt list.");
                auditReady = audit.Receipts.All(r => r != null && r.State == "Committed");
            }
            catch (Exception ex) { auditReady = false; PrintError("Cannot read reward audit: " + ex.Message); }
        }
        private bool SaveAudit()
        {
            if (!settings.Rewards) return true;
            try
            {
                // Bound successful history; uncertain/started entries are never silently erased.
                if (audit.Receipts.Count > 2000)
                    audit.Receipts.RemoveRange(0, Math.Max(0, audit.Receipts.TakeWhile(r => r.State == "Committed").Count() - 1000));
                Interface.Oxide.DataFileSystem.WriteObject(Name + "/settlements", audit);
                return true;
            }
            catch (Exception ex) { auditReady = false; PrintError("Reward audit write failed: " + ex.Message); return false; }
        }
        private Actor TrackActor(BasePlayer player)
        {
            ulong id = player.userID;
            if (!actors.TryGetValue(id, out var actor)) actors[id] = actor = new Actor { LastPosition = player.transform.position };
            actor.Id = id; actor.Player = player; ObserveActor(actor); return actor;
        }
        private void ObserveActor(Actor actor)
        {
            var player = actor.Player;
            if (player == null || player.IsDestroyed) return;
            if (player.IsConnected) actor.LastPosition = player.transform.position;
            if (!player.IsAlive() && !actor.Dead) actor.DeathPosition = actor.LastPosition;
            actor.Dead = !player.IsAlive();
        }
        private Actor ActorFor(Charge charge)
        {
            if (!actors.TryGetValue(charge.Owner, out var actor))
            {
                var player = BasePlayer.FindByID(charge.Owner) ?? BasePlayer.FindSleeping(charge.Owner);
                if (player != null) actor = TrackActor(player);
                else actors[charge.Owner] = actor = new Actor { Id = charge.Owner, LastPosition = charge.LastPosition };
            }
            var current = BasePlayer.FindByID(charge.Owner) ?? BasePlayer.FindSleeping(charge.Owner);
            if (current != null) actor.Player = current;
            ObserveActor(actor); return actor;
        }
        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player != null && actors.TryGetValue(player.userID, out var actor)) actor.LastPosition = player.transform.position;
        }
        private void OnPlayerDeath(BasePlayer player, HitInfo hit)
        {
            if (player != null && actors.TryGetValue(player.userID, out var actor))
            { actor.Dead = true; actor.LastPosition = actor.DeathPosition = player.transform.position; actor.Corpse = null; }
        }
        private void OnEntitySpawned(PlayerCorpse corpse)
        {
            if (corpse != null && actors.TryGetValue(corpse.playerSteamID, out var actor) && actor.Dead) actor.Corpse = corpse;
        }
        private Vector3 DeliveryPosition(Actor actor)
        {
            ObserveActor(actor);
            if (actor.Dead)
                return actor.Corpse != null && !actor.Corpse.IsDestroyed ? actor.Corpse.transform.position : actor.DeathPosition;
            return actor.LastPosition;
        }
        private void ReleaseReservation(Charge charge)
        { charge.Node.Stock?.Release(charge.ReservedAmount); charge.ReservedAmount = 0; }
        private void RetireCharge(TimedExplosive explosive, Charge charge, bool refund)
        {
            if (!charges.Remove(explosive)) return;
            ReleaseReservation(charge);
            bool unconsumed = !charge.Consumed; charge.Consumed = true;
            if (!refund || !unconsumed || !charge.OwnerBound || !settings.Depletion) return;
            var actor = ActorFor(charge);
            if (!settings.Rewards)
            { actor.Player?.ChatMessage("流星矿试运行：该枚 C4 已取消，模拟返还 1 枚（测试模式不生成物品）。"); return; }
            DeliverAudited("explosive.timed", 1, charge.Owner, actor);
        }
        private Delivery DeliverAudited(string itemName, int amount, ulong owner, Actor actor)
        {
            if (!auditReady || amount <= 0) return new Delivery();
            var receipt = new Receipt { Id = Guid.NewGuid().ToString("N"), Actor = owner, Item = itemName, Requested = amount, State = "Started" };
            audit.Receipts.Add(receipt);
            if (!SaveAudit()) { audit.Receipts.Remove(receipt); return new Delivery(); }
            Delivery result = DeliverItems(itemName, amount, actor);
            receipt.Delivered = result.Delivered; receipt.State = result.Uncertain ? "Uncertain" : "Committed";
            if (!SaveAudit()) result.Uncertain = true;
            if (result.Uncertain) auditReady = false; // no automatic replay can mint a second reward.
            return result;
        }
        private Delivery DeliverItems(string itemName, int amount, Actor actor)
        {
            var result = new Delivery();
            var items = new List<Item>();
            Item active = null;
            try
            {
                var definition = ItemManager.FindItemDefinition(itemName);
                if (definition == null || definition.stackable <= 0) return result;
                // Prepare all stacks before side effects. Honor runtime definition and container stack caps.
                int limit = definition.stackable;
                var player = actor.Player;
                bool intoBag = player != null && !player.IsDestroyed && player.IsConnected && player.IsAlive();
                if (intoBag)
                {
                    foreach (var container in new[] { player.inventory.containerMain, player.inventory.containerBelt })
                        if (container != null && container.maxStackSize > 0) limit = Math.Min(limit, container.maxStackSize);
                }
                // Refuse pathological configuration before generating thousands of world entities in one attack.
                if ((long)amount > (long)limit * 256) return result;
                for (int left = amount; left > 0; )
                {
                    int part = Math.Min(left, limit);
                    var item = ItemManager.CreateByName(itemName, part);
                    if (item == null) throw new Exception("Item creation failed before delivery.");
                    items.Add(item); left -= part;
                }
                Vector3 position = DeliveryPosition(actor);
                if (!Rules.Finite(position.x) || !Rules.Finite(position.y) || !Rules.Finite(position.z)) return result;
                // Nearby support surface when available; in air/water, retain the player's actual position.
                Vector3 drop = position + Vector3.up * .3f;
                int layers = LayerMask.GetMask("Terrain", "World", "Construction", "Deployed");
                if (Physics.Raycast(position + Vector3.up * 2f, Vector3.down, out RaycastHit ground, 4f, layers, QueryTriggerInteraction.Ignore))
                    drop = ground.point + Vector3.up * .3f;
                if (drop == Vector3.zero) drop += Vector3.up * .3f; // native Item.Drop deletes at zero position.
                foreach (var item in items)
                {
                    active = item; int before = item.amount;
                    if (intoBag)
                    {
                        // GiveItem may partially stack even when false: inspect the residual, not its bool alone.
                        bool given = player.inventory.GiveItem(item);
                        if (given || item.parent != null || item.amount == 0)
                        { result.Delivered += before; active = null; continue; }
                        result.Delivered += before - item.amount;
                    }
                    int rest = item.amount;
                    var world = item.Drop(drop, Vector3.zero, Quaternion.identity) as DroppedItem;
                    if (world == null || world.IsDestroyed || !ReferenceEquals(world.item, item))
                    { item.Remove(); active = null; continue; }
                    world.OwnerID = 0; world.DroppedBy = 0; // ordinary public pickup; no private claim or future copy.
                    result.Delivered += rest; active = null;
                }
            }
            catch (Exception ex)
            {
                // A native/plugin callback may have transferred an item before throwing. Quarantine ambiguity.
                if (active != null) result.Uncertain = true;
                PrintError("Settlement stopped: " + ex.Message);
            }
            finally
            {
                foreach (var item in items)
                    if (!ReferenceEquals(item, active) && item.parent == null && item.GetWorldEntity() == null) item.Remove();
            }
            return result;
        }
        private void Settle(Node node, Actor actor, int amount)
        {
            if (amount <= 0) return;
            node.Settling = true;
            try
            {
                Delivery delivered = settings.Rewards
                    ? DeliverAudited(Rules.ItemName(node.Mineral), amount, actor.Id, actor)
                    : new Delivery { Delivered = amount };
                if (delivered.Uncertain) { node.Faulted = true; PrintError("Node #" + node.Id + " quarantined; uncertain items must not be automatically replayed."); return; }
                node.Stock.Restore(amount - delivered.Delivered);
                if (settings.Rewards && !auditReady) node.Faulted = true;
                actor.Player?.ChatMessage((settings.Rewards ? "流星矿：获得 " : "流星矿试运行：模拟获得 ") + delivered.Delivered + " " + Rules.ItemName(node.Mineral) + "；剩余 " + node.Stock.Remaining + "，已预留 " + node.Stock.Reserved + "。");
                if (node.Stock.Remaining == 0) CompleteNode(node);
                else UpdateWear(node);
            }
            catch (Exception ex) { node.Faulted = true; if (settings.Rewards) auditReady = false; PrintError("Settlement quarantined: " + ex.Message); }
            finally { node.Settling = false; }
        }
        private void UpdateWear(Node node)
        {
            // Match vanilla: resource fraction drives health; native stage data selects visual/collision meshes.
            // Reservations are still inside the rock until their charge actually settles.
            if (node.Ore == null || node.Ore.IsDestroyed || node.Stock == null || node.Stock.Total <= 0 || node.Stock.Remaining <= 0) return;
            ApplyWearFraction(node, (float)node.Stock.Remaining / node.Stock.Total);
        }
        private void ApplyWearFraction(Node node, float fraction)
        {
            int previous = node.Ore.GetStage();
            HealthField.SetValue(node.Ore, node.Ore.MaxHealth() * fraction);
            UpdateStageMethod.Invoke(node.Ore, null); // uses the installed prefab's thresholds, not copied constants.
            if (node.Ore.GetStage() == previous) return;
            SetScale(node.Ore, Rules.Scale(node.Width)); // retain the initial tier's absolute multiplier.
            Physics.SyncTransforms();
            ReattachAfterWear(node);
        }
        private void ReattachAfterWear(Node node)
        {
            // Native DoStick parents C4 to the ore root; stage swaps do not move that root.
            // Project only our still-attached, unconsumed charges onto the new native mesh. Keep fuse and claim.
            foreach (var pair in charges.Where(p => ReferenceEquals(p.Value.Node, node) && !p.Value.Consumed).ToArray())
            {
                var explosive = pair.Key;
                if (explosive == null || explosive.IsDestroyed || !ReferenceEquals(explosive.GetParentEntity(), node.Ore)) continue;
                bool found = false; RaycastHit nearest = default(RaycastHit); float distance = float.MaxValue;
                foreach (var collider in node.Ore.ResourceMeshColliders ?? new MeshCollider[0])
                {
                    if (collider == null || !collider.enabled || collider.isTrigger) continue;
                    Vector3 direction = (collider.bounds.center - explosive.transform.position).normalized;
                    if (direction.sqrMagnitude < .5f) direction = -explosive.transform.forward;
                    float span = collider.bounds.size.magnitude * 2f + 2f;
                    var ray = new Ray(explosive.transform.position - direction * span, direction);
                    if (!collider.Raycast(ray, out RaycastHit hit, span * 2f)) continue;
                    float move = (hit.point - explosive.transform.position).sqrMagnitude;
                    if (move < distance) { distance = move; nearest = hit; found = true; }
                }
                if (!found) { PrintWarning("Node #" + node.Id + " could not project attached C4 onto its worn mesh; claim/fuse unchanged."); continue; }
                explosive.transform.position = nearest.point + nearest.normal * .02f;
                explosive.transform.rotation = Quaternion.LookRotation(nearest.normal, explosive.transform.up);
                explosive.SendNetworkUpdateImmediate();
            }
            Physics.SyncTransforms();
        }
        private void CompleteNode(Node node)
        {
            if (node.Completing || node.Faulted || node.Stock.Remaining != 0 || node.Stock.Reserved != 0) return;
            node.Completing = true;
            Vector3 point = node.Ore.transform.position;
            // Vanilla's dispenser sends FinishBonusAssigned when the last gathered share is paid.
            // Call only the ore's presentation method: never invoke AssignFinishBonus or native gathering.
            // Keep the ore alive until the effect is broadcast, and never replay on cleanup/reload.
            try { node.Ore.FinishBonusAssigned(); }
            catch (Exception ex) { PrintWarning("Node #" + node.Id + " finish effect failed: " + ex.Message); }
            RemoveNode(node);
            if (!node.ContainsCrate) return;
            if (!settings.Rewards)
            { Puts("Test #" + node.Id + " depleted; simulated " + (node.Width == 30f ? "unlocked hackable" : "elite") + " crate. No items/crate spawned."); return; }
            CreateRewardCrate(point, node.Width == 30f);
        }
        private static bool MarkerPrefix(HackableLockedCrate __instance)
            => instance == null || !instance.crates.ContainsKey(__instance);
        private static bool LootRefreshPrefix(LootContainer __instance)
        {
            // Initial native fill happens inside Spawn. Once born, own event boxes never refill.
            return instance == null || !instance.crates.TryGetValue(__instance, out float expires) || expires < 0f && instance.filledCrates.Add(__instance);
        }
        private object ShouldBLPopulate_Container(ulong id)
        {
            // BetterLoot uses this public hook for initial loot, reload refill and hammer refill alike.
            return crates.Any(p => p.Value >= 0f && p.Key != null && !p.Key.IsDestroyed && p.Key.net != null && p.Key.net.ID.Value == id) ? (object)false : null;
        }
        private bool LootReady()
        {
            if (BetterLoot == null) return true;
            if (!BetterLoot.IsLoaded) return false;
            var initialized = BetterLoot.GetType().GetField("Initialized", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return initialized != null && initialized.GetValue(null) is bool value && value;
        }
        private void CreateRewardCrate(Vector3 point, bool hackable)
        {
            LootContainer crate = null;
            try
            {
                if (!LootReady()) throw new Exception("Existing loot provider not ready; no substitute loot or second reward.");
                point.y = TerrainMeta.HeightMap.GetHeight(point);
                string prefab = hackable ? "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab" : "assets/bundled/prefabs/radtown/crate_elite.prefab";
                var created = GameManager.server.CreateEntity(prefab, point + Vector3.up * .2f, Quaternion.identity);
                crate = created as LootContainer;
                if (crate == null) { if (created != null && !created.IsDestroyed) created.Kill(); throw new Exception("Unexpected reward prefab type."); }
                crates.Add(crate, -1f); // register before Spawn so marker/loot hooks recognize precisely this instance.
                crate.enableSaving = false; crate.OwnerID = 0;
                crate.minSecondsBetweenRefresh = crate.maxSecondsBetweenRefresh = 0f;
                crate.Spawn();
                if (crate.IsDestroyed || crate.inventory == null) throw new Exception("Reward crate spawn failed.");
                if (crate is HackableLockedCrate locked)
                {
                    // Local reuse of OilRigWaves.UnlockCrate's per-instance flag/API approach.
                    locked.CancelInvoke(locked.HackProgress); locked.CancelInvoke(locked.DelayedDestroy); locked.shouldDecay = false;
                    using (var flags = locked.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                    { flags.Set(HackableLockedCrate.Flag_Hacking, false); flags.Set(HackableLockedCrate.Flag_FullyHacked, true); }
                    locked.isLootable = true; locked.SendNetworkUpdate();
                }
                // Spawn fills once through vanilla/BetterLoot; do not call SpawnLoot/PopulateLoot a second time.
                crates[crate] = Time.realtimeSinceStartup + 15f * 60f;
            }
            catch (Exception ex)
            {
                if (crate != null) RemoveCrate(crate);
                PrintError("Reward crate creation failed without retry: " + ex.Message);
            }
        }
        private void RemoveCrate(LootContainer crate)
        {
            if (!crates.Remove(crate)) return;
            filledCrates.Remove(crate);
            if (crate != null && !crate.IsDestroyed) crate.Kill();
        }
        private static string Prefab(string mineral)
        {
            switch (mineral)
            {
                case "stone": return "assets/bundled/prefabs/autospawn/resource/ores/stone-ore.prefab";
                case "metal": return "assets/bundled/prefabs/autospawn/resource/ores/metal-ore.prefab";
                case "sulfur": return "assets/bundled/prefabs/autospawn/resource/ores/sulfur-ore.prefab";
                case "hqm": return "assets/bundled/prefabs/autospawn/resource/ore_hqm/hqm-ore.prefab";
                default: return null;
            }
        }
        private bool Manage(ConsoleSystem.Arg arg, out BasePlayer player)
        {
            player = arg.Player();
            if (!Rules.MayManage(player != null && player.IsAdmin, player != null && player.IsConnected, settings.Enabled, ready))
            { arg.ReplyWith("Requires enabled/ready test bench and a connected in-game administrator."); return false; }
            return true;
        }
        private static bool Number(string text, out float value)
            => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && Rules.Finite(value);
        [ConsoleCommand("meteorproto.spawn")]
        private void SpawnCommand(ConsoleSystem.Arg arg)
        {
            if (!Manage(arg, out var player)) return;
            Sweep();
            if (!Rules.MaySpawn(player.IsAdmin, player.IsConnected, player.IsAlive(), settings.Enabled, ready, nodes.Count, settings.MaxActiveNodes))
            { arg.ReplyWith("Must be alive; active test-node cap reached or prototype unavailable."); return; }
            var a = arg.Args?.Select(v => v.ToString()).ToArray();
            if (a == null || a.Length != 4 || Prefab(a[0]) == null || !Number(a[1], out float width) || !Rules.ValidWidth(width) ||
                !Number(a[2], out float x) || !Number(a[3], out float z))
            { arg.ReplyWith("Usage: meteorproto.spawn stone|metal|sulfur|hqm 10|20|30 <world X> <world Z>"); return; }
            SpawnAt(arg, a[0], width, new Vector3(x, 0f, z));
        }
        private void SpawnAt(ConsoleSystem.Arg arg, string mineral, float width, Vector3 point, bool avoidNaturalResources = true)
        {
            try
            {
                string problem = ValidateSite(ref point, width, avoidNaturalResources);
                if (problem != null) { arg.ReplyWith("Rejected: " + problem); return; }
                var created = GameManager.server.CreateEntity(Prefab(mineral), point, Quaternion.identity);
                var ore = created as OreResourceEntity;
                if (ore == null)
                {
                    if (created != null && !created.IsDestroyed) created.Kill();
                    throw new Exception("Native ore prefab unavailable or unexpected entity type.");
                }
                var node = new Node { Id = ++serial, Mineral = mineral, Width = width, Ore = ore,
                    ExpireAt = Time.realtimeSinceStartup + settings.LifetimeMinutes * 60f,
                    Stock = new Stock(Rules.Budget(mineral, width)), ContainsCrate = width != 10f };
                nodes.Add(node.Id, node);
                try
                {
                    ore.enableSaving = false;
                    ore.useHotspotMinigame = false;
                    var dispenser = ore.GetComponent<ResourceDispenser>();
                    if (dispenser == null) throw new Exception("ResourceDispenser missing; refuse unsafe test node.");
                    dispenser.containedItems = new List<ItemAmount>();
                    dispenser.finishBonus = new List<ItemAmount>();
                    ore.Spawn();
                    if (ore.IsDestroyed || ore.net == null) throw new Exception("Native spawn did not survive.");
                    SetScale(ore, Rules.Scale(width)); // absolute scale overwrites native 0.5..0.6 randomization.
                    Physics.SyncTransforms();
                    if (!ore.GetComponentsInChildren<Collider>().Any(c => c != null && c.enabled && !c.isTrigger))
                        throw new Exception("No active physical collider; refuse invisible/non-colliding test.");
                    arg.ReplyWith("Created controlled test #" + node.Id + "; depletion=" + settings.Depletion + "; rewards=" + settings.Rewards + "; weak points disabled. " + Report(node));
                }
                catch { RemoveNode(node); throw; }
            }
            catch (Exception ex) { arg.ReplyWith("No test node retained: " + ex.Message); }
        }
        [ConsoleCommand("meteorproto.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) { arg.ReplyWith("Administrator only."); return; }
            arg.ReplyWith("Enabled=" + settings.Enabled + "; ready=" + ready + "; nodes=" + nodes.Count +
                "; pendingC4=" + charges.Count(p => !p.Value.Consumed && p.Key != null && !p.Key.IsDestroyed) + "; rewards=" + (settings.Rewards ? "live" : "0") + "; depletion=" + settings.Depletion + "; crates=" + crates.Count + "; automaticWaves=false; oceanLevel=" + WaterSystem.OceanLevel +
                (arg.Args != null && arg.Args.Length == 1 && arg.Args[0] == "details" ? "\n" + string.Join("\n", nodes.Values.Where(n => n.Ore != null && !n.Ore.IsDestroyed).Select(Report)) : ""));
        }
        [ConsoleCommand("meteorproto.testpoint")]
        private void PointCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null || !settings.Enabled || !ready || unloading)
            { arg.ReplyWith("Requires server console and enabled/ready test bench."); return; }
            Sweep();
            var players = BasePlayer.activePlayerList.Where(p => p != null && !p.IsNpc && p.IsConnected).ToArray();
            if (players.Length != 1 || !players[0].IsAlive() || nodes.Count >= settings.MaxActiveNodes)
            { arg.ReplyWith("Requires exactly one living connected tester and a free node slot."); return; }
            var a = arg.Args?.Select(v => v.ToString()).ToArray();
            if (a == null || (a.Length != 4 && a.Length != 5) || Prefab(a[0]) == null ||
                !Number(a[1], out float width) || !Rules.ValidWidth(width) || !Number(a[2], out float x) || !Number(a[3], out float z) ||
                (a.Length == 5 && a[4] != "allow-natural"))
            { arg.ReplyWith("Usage: meteorproto.testpoint stone|metal|sulfur|hqm 10|20|30 <X> <Z> [allow-natural]"); return; }
            SpawnAt(arg, a[0], width, new Vector3(x, 0f, z), a.Length != 5);
        }
        [ConsoleCommand("meteorproto.testnear")]
        private void NearCommand(ConsoleSystem.Arg arg)
        {
            // Server console/RCON only. No player identity input or permissions granted to players.
            if (arg.Player() != null || !settings.Enabled || !ready || unloading)
            { arg.ReplyWith("Requires server console and enabled/ready test bench."); return; }
            Sweep();
            var players = BasePlayer.activePlayerList.Where(p => p != null && !p.IsNpc && p.IsConnected).ToArray();
            if (players.Length != 1 || !players[0].IsAlive() || nodes.Count >= settings.MaxActiveNodes)
            { arg.ReplyWith("Requires exactly one living connected player and a free test-node slot."); return; }
            var a = arg.Args?.Select(v => v.ToString()).ToArray();
            float searchLimit = 560f;
            if (a == null || (a.Length < 2 || a.Length > 4) || Prefab(a[0]) == null || !Number(a[1], out float width) || !Rules.ValidWidth(width) ||
                (a.Length >= 3 && (!Number(a[2], out searchLimit) || searchLimit < 160f || searchLimit > 1000f)) || (a.Length == 4 && a[3] != "allow-natural"))
            { arg.ReplyWith("Usage: meteorproto.testnear stone|metal|sulfur|hqm 10|20|30 [search radius 160..1000m] [allow-natural]"); return; }
            bool avoidNatural = a.Length != 4; // visual test exception: existing natural resources stay untouched.
            Vector3 origin = players[0].transform.position;
            string reason = "No nearby candidate.";
            var rejections = new Dictionary<string, int>();
            // Bounded diagnostic search, closest ring first; never relax the site safety checks.
            for (float radius = 160f; radius <= searchLimit; radius += 40f)
            {
                for (int i = 0; i < 24; i++)
                {
                    double angle = i * Math.PI / 12d;
                    var point = origin + new Vector3((float)Math.Sin(angle) * radius, 0, (float)Math.Cos(angle) * radius);
                    reason = ValidateSite(ref point, width, avoidNatural);
                    if (reason != null)
                    {
                        rejections[reason] = rejections.TryGetValue(reason, out int count) ? count + 1 : 1;
                        continue;
                    }
                    SpawnAt(arg, a[0], width, point, avoidNatural);
                    var node = nodes.Values.FirstOrDefault(n => n.Ore != null && !n.Ore.IsDestroyed && n.Ore.transform.position == point);
                    if (node != null)
                    {
                        string[] directions = { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" };
                        int direction = (int)Math.Round(i * 8d / 24d) % 8;
                        arg.ReplyWith("Test #" + node.Id + "; direction=" + directions[direction] + "; horizontal distance=" + radius +
                            "m; center=" + Vec(point) + "; " + Report(node));
                    }
                    return;
                }
            }
            arg.ReplyWith("No safe nearby point within " + searchLimit + " m. Nothing spawned. Rejections: " +
                string.Join("; ", rejections.Select(p => p.Key + "=" + p.Value)));
        }
        private string ValidateSite(ref Vector3 point, float width, bool avoidNaturalResources = true)
        {
            float radius = Rules.Radius(width);
            if (TerrainMeta.HeightMap == null || TerrainMeta.WaterMap == null || TerrainMeta.Path == null) return "Terrain metadata unavailable.";
            Vector3 min = TerrainMeta.Position, max = TerrainMeta.Max;
            if (point.x - radius <= min.x || point.z - radius <= min.z || point.x + radius >= max.x || point.z + radius >= max.z)
                return "Footprint outside map bounds.";
            point.y = TerrainMeta.HeightMap.GetHeight(point);
            // Nine samples over the enclosing square; allowed height variation stays within the scaled mesh burial depth.
            float groundTolerance = Math.Max(4f, width / 6f);
            for (int ix = -1; ix <= 1; ix++) for (int iz = -1; iz <= 1; iz++)
            {
                var sample = point + new Vector3(ix * radius, 0, iz * radius);
                float y = TerrainMeta.HeightMap.GetHeight(sample);
                if (!Rules.Finite(y)) return "Terrain height unavailable.";
                if (!Rules.DryGround(y, TerrainMeta.WaterMap.GetHeight(sample), WaterSystem.OceanLevel)) return "Test footprint intersects water.";
                if (Math.Abs(y - point.y) > groundTolerance) return "Test footprint crosses uneven terrain.";
            }
            var monuments = MonumentsField.GetValue(TerrainMeta.Path) as IEnumerable<MonumentInfo>;
            if (monuments == null) return "Cannot inspect monument bounds.";
            foreach (var monument in monuments)
            {
                if (monument == null) continue;
                Bounds b = TransformedBounds(monument.transform, monument.Bounds);
                if (Gap(point, b, radius) < 200f) return "Less than 200 m from monument boundary.";
            }
            foreach (var entity in BaseNetworkable.serverEntities.OfType<BaseEntity>())
            {
                if (entity == null || entity.IsDestroyed || entity is BasePlayer) continue;
                Bounds occupied = entity.WorldSpaceBounds().ToBounds();
                if ((entity is BuildingBlock || entity.OwnerID != 0) && Gap(point, occupied, radius) < 100f)
                    return "Less than 100 m from building/owned entity boundary.";
                if (avoidNaturalResources && entity is ResourceEntity && Gap(point, occupied, radius) < 5f)
                    return "Test footprint overlaps an existing resource entity.";
            }
            foreach (var player in BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList))
                if (player != null && new Vector2(player.transform.position.x - point.x, player.transform.position.z - point.z).magnitude < radius + 5f)
                    return "Player/sleeper inside test footprint; move everyone outside first.";
            foreach (var node in nodes.Values)
                if (Gap(point, new Bounds(node.Ore.transform.position, Vector3.zero), radius + Rules.Radius(node.Width) + 5f) < 0f)
                    return "Overlapping test node.";
            return null;
        }
        private static Bounds TransformedBounds(Transform transform, Bounds local)
        {
            var result = new Bounds(transform.TransformPoint(local.center), Vector3.zero);
            for (int x = -1; x <= 1; x += 2) for (int y = -1; y <= 1; y += 2) for (int z = -1; z <= 1; z += 2)
                result.Encapsulate(transform.TransformPoint(local.center + Vector3.Scale(local.extents, new Vector3(x, y, z))));
            return result;
        }
        private static float Gap(Vector3 point, Bounds bounds, float radius)
            => Rules.EdgeGap(point.x, point.z, bounds.min.x, bounds.max.x, bounds.min.z, bounds.max.z, radius);
        /* Local adaptation of EntityScaleManager.SetEntityScale; pinned source in NOTICE.
         * MIT License -- Copyright (c) 2021 WhiteThunder
         *
         * Permission is hereby granted, free of charge, to any person obtaining a copy
         * of this software and associated documentation files (the "Software"), to deal
         * in the Software without restriction, including without limitation the rights
         * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
         * copies of the Software, and to permit persons to whom the Software is
         * furnished to do so, subject to the following conditions:
         *
         * The above copyright notice and this permission notice shall be included in all
         * copies or substantial portions of the Software.
         *
         * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
         * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
         * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
         * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
         * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
         * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
         * SOFTWARE.
         */
        private static void SetScale(BaseEntity entity, float scale)
        {
            entity.transform.localScale = Vector3.one * scale;
            entity.networkEntityScale = true;
            entity.SendNetworkUpdateImmediate();
        }
        private bool Select(ConsoleSystem.Arg arg, out Node node)
        {
            node = null;
            if (!Manage(arg, out var player)) return false;
            if (arg.Args == null || arg.Args.Length < 1 || !int.TryParse(arg.Args[0].ToString(), out int id) || !nodes.TryGetValue(id, out node) || node.Ore == null || node.Ore.IsDestroyed)
            { arg.ReplyWith("Unknown live test ID. Use meteorproto.list."); return false; }
            return true;
        }
        private static string Vec(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "({0:F2},{1:F2},{2:F2})", v.x, v.y, v.z);
        private string Report(Node node)
        {
            var ore = node.Ore;
            var colliders = ore.GetComponentsInChildren<Collider>().Where(c => c != null && c.enabled && !c.isTrigger).ToArray();
            var bounds = new Bounds(ore.transform.position, Vector3.zero);
            foreach (var c in colliders) bounds.Encapsulate(c.bounds);
            return "#" + node.Id + " " + node.Mineral + "/" + node.Width.ToString(CultureInfo.InvariantCulture) +
                "m target; stage=" + ore.GetStage() + "; localScale=" + Vec(ore.transform.localScale) +
                "; scalePacket=" + ore.networkEntityScale + "; serverColliderBounds=" + Vec(bounds.size) +
                "; colliders=" + colliders.Length + "; pick=" + node.PickHits + "; jackhammer=" + node.JackhammerHits +
                "; blocked=" + node.BlockedHits + "; C4 attached=" + node.AttachedC4 + "; valid dry blasts=" + node.Blasts +
                "/" + Rules.RequiredC4(node.Width) + "; lastTool=" + node.LastTool + "; lastHit=" + Vec(node.LastHit) +
                "; lifetimeLeft=" + Math.Max(0f, node.ExpireAt - Time.realtimeSinceStartup).ToString("F0", CultureInfo.InvariantCulture) + "s; rewards=" + settings.Rewards + "; stock=" + node.Stock.Remaining + "/" + node.Stock.Total + "; reserved=" + node.Stock.Reserved + "; faulted=" + node.Faulted;
        }
        [ConsoleCommand("meteorproto.list")]
        private void ListCommand(ConsoleSystem.Arg arg)
        {
            if (!Manage(arg, out var player)) return;
            Sweep(); arg.ReplyWith(nodes.Count == 0 ? "No test nodes." : string.Join("\n", nodes.Values.Select(Report)));
        }
        [ConsoleCommand("meteorproto.inspect")]
        private void InspectCommand(ConsoleSystem.Arg arg) { if (Select(arg, out var node)) arg.ReplyWith(Report(node)); }
        [ConsoleCommand("meteorproto.stage")]
        private void StageCommand(ConsoleSystem.Arg arg)
        {
            if (!Select(arg, out var node)) return;
            if (arg.Args.Length != 2 || !Number(arg.Args[1].ToString(), out float fraction) || !Rules.ValidFraction(fraction))
            { arg.ReplyWith("Usage: meteorproto.stage <test ID> <health fraction .01..1>; native stage thresholds apply."); return; }
            ApplyWearFraction(node, fraction);
            arg.ReplyWith(Report(node));
        }
        [ConsoleCommand("meteorproto.probe")]
        private void ProbeCommand(ConsoleSystem.Arg arg)
        {
            if (!Select(arg, out var node)) return;
            var ray = arg.Player().eyes.HeadRay();
            if (!Physics.Raycast(ray, out RaycastHit hit, 200f, ~0, QueryTriggerInteraction.Ignore))
            { arg.ReplyWith("No server collider hit within 200 m."); return; }
            bool same = ReferenceEquals(hit.collider.GetComponentInParent<OreResourceEntity>(), node.Ore);
            arg.ReplyWith("First server ray hit selected ore=" + same + "; distance=" + hit.distance.ToString("F2", CultureInfo.InvariantCulture) + "; point=" + Vec(hit.point));
        }
        [ConsoleCommand("meteorproto.clear")]
        private void ClearCommand(ConsoleSystem.Arg arg)
        {
            if (!Manage(arg, out var player)) return;
            if (arg.Args == null || arg.Args.Length != 1) { arg.ReplyWith("Usage: meteorproto.clear <test ID>|all"); return; }
            if (arg.Args[0] == "all") { foreach (var node in nodes.Values.ToArray()) RemoveNode(node); foreach (var crate in crates.Keys.ToArray()) RemoveCrate(crate); arg.ReplyWith("Owned nodes, attached C4 and reward crates cleared; delivered items untouched."); }
            else if (Select(arg, out var node)) { RemoveNode(node); arg.ReplyWith("Test node and attached C4 cleared; depletion mode cancels pending reservations."); }
        }
    }
}
