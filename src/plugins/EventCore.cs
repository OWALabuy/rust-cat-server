using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Oxide.Core;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("EventCore", "OWALabuy", "1.0.0")]
    [Description("Shared lightweight PVE event core: loot ownership, entity/combat registry, map markers, and rocket attribution.")]
    public sealed class EventCore : RustPlugin
    {
        private const string PatchId = "owalabuy.eventcore.firerocket";
        private const string VendingMarkerPrefab = "assets/prefabs/tools/map/genericradiusmarker.prefab";
        private const string LabelMarkerPrefab = "assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab";

        private static EventCore instance;

        private PluginConfig settings;
        private StoreData data;
        private Harmony harmony;
        private Timer sweepTimer;
        private Timer saveTimer;
        private bool dirty;

        // Live runtime state (O(1) hot-path lookups)
        private readonly Dictionary<ulong, LootClaim> lootClaims = new Dictionary<ulong, LootClaim>();
        private readonly Dictionary<ulong, EventEntityRecord> entities = new Dictionary<ulong, EventEntityRecord>();
        private readonly Dictionary<string, MarkerPair> markers = new Dictionary<string, MarkerPair>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> rewardSpawnDepth = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, float> deniedNotifyCooldown = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> trackedHelis = new HashSet<ulong>();

        // Synchronous FireRocket attribution scope (main thread only)
        private PatrolHelicopter firingHeli;

        #region Config & Data Models

        private sealed class PluginConfig
        {
            public float DefaultLootProtectSeconds = 1800f;
            public float SweepIntervalSeconds = 10f;
            public float DirtySaveIntervalSeconds = 30f;
            public float DeniedMessageCooldownSeconds = 2f;
            public bool AllowAdminBypassLootProtection = false;
        }

        private sealed class LootClaim
        {
            public ulong NetId;
            public string EventTag = string.Empty;
            public string SourceId = string.Empty;
            public ulong PrimaryOwner;
            public HashSet<ulong> AllowedPlayers = new HashSet<ulong>();
            public long ExpiresUnix;
            public bool LockedPending;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public List<LootClaim> LootClaims = new List<LootClaim>();
        }

        private sealed class EventEntityRecord
        {
            public ulong NetId;
            public string EventTag;
            public string SourceId;
            public ulong PrimaryOwner;
            public HashSet<ulong> AllowedPlayers;
            public BaseEntity Entity;
        }

        private sealed class MarkerPair
        {
            public string Id;
            public string EventTag;
            public VendingMachineMapMarker Label;
            public MapMarkerGenericRadius Radius;
        }

        protected override void LoadDefaultConfig()
        {
            settings = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<PluginConfig>() ?? new PluginConfig();
            }
            catch (Exception ex)
            {
                PrintWarning("Invalid EventCore config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }

            if (settings.DefaultLootProtectSeconds < 30f) settings.DefaultLootProtectSeconds = 1800f;
            if (settings.SweepIntervalSeconds < 2f) settings.SweepIntervalSeconds = 10f;
            if (settings.DirtySaveIntervalSeconds < 5f) settings.DirtySaveIntervalSeconds = 30f;
            if (settings.DeniedMessageCooldownSeconds < 0f) settings.DeniedMessageCooldownSeconds = 2f;
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["LootProtected"] = "This event loot belongs to another team. Unlocks in {0}.",
                ["LootPreparing"] = "Event loot is still being prepared. Please wait a moment."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["LootProtected"] = "该活动战利品归其他队伍所有，剩余保护时间 {0}。",
                ["LootPreparing"] = "活动战利品正在生成中，请稍候。"
            };

            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string format = lang.GetMessage(key, this, player?.UserIDString);
            return args == null || args.Length == 0
                ? format
                : string.Format(CultureInfo.InvariantCulture, format, args);
        }

        #endregion

        #region Lifecycle & Persistence

        private void OnServerInitialized()
        {
            instance = this;
            LoadStore();
            InstallRocketPatch();

            sweepTimer = timer.Every(settings.SweepIntervalSeconds, SweepExpired);
            saveTimer = timer.Every(settings.DirtySaveIntervalSeconds, () => SaveStore(false));
        }

        private void OnNewSave(string filename)
        {
            lootClaims.Clear();
            entities.Clear();
            trackedHelis.Clear();
            RemoveAllMarkers();

            data = CreateFreshStore();
            dirty = true;
            SaveStore(true);
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void Unload()
        {
            sweepTimer?.Destroy();
            sweepTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            if (harmony != null)
            {
                harmony.UnpatchAll(PatchId);
                harmony = null;
            }

            firingHeli = null;
            RemoveAllMarkers();
            SaveStore(false);

            lootClaims.Clear();
            entities.Clear();
            trackedHelis.Clear();
            rewardSpawnDepth.Clear();
            deniedNotifyCooldown.Clear();
            instance = null;
        }

        private void LoadStore()
        {
            string wipeId = SaveRestore.WipeId ?? string.Empty;
            StoreData loaded = null;

            try
            {
                if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
                {
                    loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                }
            }
            catch (Exception ex)
            {
                PrintWarning("Could not load EventCore data; starting fresh: " + ex.Message);
            }

            bool sameWipe = loaded != null
                && !string.IsNullOrEmpty(wipeId)
                && loaded.WipeId == wipeId
                && loaded.Seed == World.Seed
                && loaded.WorldSize == World.Size;

            if (!sameWipe)
            {
                data = CreateFreshStore();
                dirty = true;
                return;
            }

            data = loaded;
            long now = NowUnix();
            lootClaims.Clear();

            if (data.LootClaims != null)
            {
                foreach (LootClaim claim in data.LootClaims)
                {
                    if (claim == null || claim.NetId == 0 || claim.ExpiresUnix <= now) continue;
                    BaseEntity live = BaseNetworkable.serverEntities.Find(new NetworkableId(claim.NetId)) as BaseEntity;
                    if (live == null || live.IsDestroyed) continue;

                    claim.LockedPending = false;
                    if (claim.AllowedPlayers == null)
                    {
                        claim.AllowedPlayers = new HashSet<ulong>();
                    }
                    lootClaims[claim.NetId] = claim;
                }
            }

            if (data.LootClaims == null || lootClaims.Count != data.LootClaims.Count)
            {
                dirty = true;
            }
        }

        private static StoreData CreateFreshStore()
        {
            return new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size,
                LootClaims = new List<LootClaim>()
            };
        }

        private void SaveStore(bool force)
        {
            if (data == null || (!dirty && !force)) return;
            try
            {
                data.LootClaims = new List<LootClaim>(lootClaims.Values);
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save EventCore data: " + ex.Message);
            }
        }

        private void SweepExpired()
        {
            if (lootClaims.Count == 0 && entities.Count == 0) return;

            long now = NowUnix();
            if (lootClaims.Count > 0)
            {
                var expired = new List<ulong>();
                foreach (KeyValuePair<ulong, LootClaim> pair in lootClaims)
                {
                    if (pair.Value.ExpiresUnix <= now)
                    {
                        expired.Add(pair.Key);
                        continue;
                    }
                    BaseEntity live = BaseNetworkable.serverEntities.Find(new NetworkableId(pair.Key)) as BaseEntity;
                    if (live == null || live.IsDestroyed)
                    {
                        expired.Add(pair.Key);
                    }
                }
                if (expired.Count > 0)
                {
                    foreach (ulong id in expired) lootClaims.Remove(id);
                    dirty = true;
                }
            }

            if (entities.Count > 0)
            {
                var dead = new List<ulong>();
                foreach (KeyValuePair<ulong, EventEntityRecord> pair in entities)
                {
                    if (pair.Value.Entity == null || pair.Value.Entity.IsDestroyed)
                    {
                        dead.Add(pair.Key);
                    }
                }
                foreach (ulong id in dead)
                {
                    entities.Remove(id);
                    trackedHelis.Remove(id);
                }
            }
        }

        #endregion

        #region Native Hooks (O(1) Early Exit)

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (firingHeli == null || entity == null) return;
            if (entity.creatorEntity != null) return;

            string prefab = entity.ShortPrefabName;
            if (prefab != null && prefab.IndexOf("rocket_heli", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                entity.creatorEntity = firingHeli;
            }
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            if (lootClaims.Remove(id))
            {
                dirty = true;
            }

            entities.Remove(id);
            trackedHelis.Remove(id);
        }

        private object CanLootEntity(BasePlayer player, StorageContainer container)
        {
            if (lootClaims.Count == 0 || container?.net == null) return null;
            return CheckLootAccess(player, container.net.ID.Value);
        }

        private object CanLootEntity(BasePlayer player, LootableCorpse corpse)
        {
            if (lootClaims.Count == 0 || corpse?.net == null) return null;
            return CheckLootAccess(player, corpse.net.ID.Value);
        }

        private object CanLootEntity(BasePlayer player, DroppedItemContainer container)
        {
            if (lootClaims.Count == 0 || container?.net == null) return null;
            return CheckLootAccess(player, container.net.ID.Value);
        }

        private object CanMoveItem(Item item, PlayerInventory playerLoot, ItemContainerId targetContainerId, int targetSlot, int amount)
        {
            if (lootClaims.Count == 0) return null;
            BaseEntity ownerEntity = item?.parent?.entityOwner;
            if (ownerEntity?.net == null) return null;
            if (!lootClaims.ContainsKey(ownerEntity.net.ID.Value)) return null;

            BasePlayer player = playerLoot?.containerMain?.playerOwner ?? playerLoot?.containerBelt?.playerOwner;
            return CheckLootAccess(player, ownerEntity.net.ID.Value);
        }

        private object OnLootSpawn(LootContainer container)
        {
            if (lootClaims.Count == 0 || container?.net == null) return null;
            if (lootClaims.TryGetValue(container.net.ID.Value, out LootClaim claim) && !claim.LockedPending)
            {
                return true;
            }
            return null;
        }

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit)
        {
            if (lootClaims.Count == 0 || victim?.net == null) return null;
            if (!(victim is HelicopterDebris) && !(victim is LootContainer)) return null;
            if (!lootClaims.TryGetValue(victim.net.ID.Value, out LootClaim claim)) return null;

            if (claim.ExpiresUnix <= NowUnix())
            {
                lootClaims.Remove(victim.net.ID.Value);
                dirty = true;
                return null;
            }

            BasePlayer attacker = hit?.InitiatorPlayer;
            if (attacker != null && IsAllowedByClaim(attacker, claim)) return null;
            return false;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (lootClaims.Count == 0 || victim?.net == null) return null;
            if (!lootClaims.TryGetValue(victim.net.ID.Value, out LootClaim claim)) return null;

            // Protect claimed HelicopterDebris / reward containers from non-owners harvesting or damaging them.
            if (!(victim is HelicopterDebris) && !(victim is LootContainer)) return null;

            if (claim.ExpiresUnix <= NowUnix())
            {
                lootClaims.Remove(victim.net.ID.Value);
                dirty = true;
                return null;
            }

            BasePlayer attacker = hit?.InitiatorPlayer;
            if (attacker != null && IsAllowedByClaim(attacker, claim)) return null;

            if (hit != null)
            {
                hit.damageTypes.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
            }
            return false;
        }

        private object CheckLootAccess(BasePlayer player, ulong netId)
        {
            if (!lootClaims.TryGetValue(netId, out LootClaim claim)) return null;

            long now = NowUnix();
            if (!claim.LockedPending && claim.ExpiresUnix <= now)
            {
                lootClaims.Remove(netId);
                dirty = true;
                return null;
            }

            if (claim.LockedPending)
            {
                NotifyDenied(player, "LootPreparing", null);
                return false;
            }

            if (player != null && IsAllowedByClaim(player, claim))
            {
                return null;
            }

            long remaining = Math.Max(1L, claim.ExpiresUnix - now);
            NotifyDenied(player, "LootProtected", FormatDuration(remaining));
            return false;
        }

        private bool IsAllowedByClaim(BasePlayer player, LootClaim claim)
        {
            if (player == null) return false;
            if (settings.AllowAdminBypassLootProtection && player.IsAdmin) return true;
            return claim.AllowedPlayers != null && claim.AllowedPlayers.Contains(player.userID);
        }

        private void NotifyDenied(BasePlayer player, string key, string arg0)
        {
            if (player == null || !player.IsConnected) return;
            float now = Time.realtimeSinceStartup;
            if (deniedNotifyCooldown.TryGetValue(player.userID, out float last)
                && now - last < settings.DeniedMessageCooldownSeconds)
            {
                return;
            }
            deniedNotifyCooldown[player.userID] = now;
            SendReply(player, arg0 == null ? Msg(player, key) : Msg(player, key, arg0));
        }

        #endregion

        #region Single Consolidated PatrolHelicopter FireRocket Attribution

        private void InstallRocketPatch()
        {
            harmony = new Harmony(PatchId);
            var target = AccessTools.Method(typeof(PatrolHelicopterAI), "FireRocket", new[] { typeof(Vector3) });
            var prefix = AccessTools.Method(typeof(EventCore), nameof(FireRocketPrefix));
            var finalizer = AccessTools.Method(typeof(EventCore), nameof(FireRocketFinalizer));
            if (target != null && prefix != null && finalizer != null)
            {
                harmony.Patch(target, prefix: new HarmonyMethod(prefix), finalizer: new HarmonyMethod(finalizer));
            }
            else
            {
                PrintWarning("Could not patch PatrolHelicopterAI.FireRocket; event helicopter rocket attribution unavailable.");
            }
        }

        private static void FireRocketPrefix(PatrolHelicopterAI __instance)
        {
            EventCore core = instance;
            if (core == null || core.trackedHelis.Count == 0) return;

            PatrolHelicopter heli = __instance?.helicopterBase;
            if (heli?.net != null && core.trackedHelis.Contains(heli.net.ID.Value))
            {
                core.firingHeli = heli;
            }
        }

        private static void FireRocketFinalizer()
        {
            if (instance != null)
            {
                instance.firingHeli = null;
            }
        }

        #endregion

        #region Public API: Loot Protection

        public bool ProtectLoot(BaseEntity entity, IEnumerable<ulong> allowedSteamIds, float durationSeconds,
            string eventTag, string sourceId = null, ulong primaryOwner = 0, bool lockedPending = false)
        {
            if (entity == null || entity.IsDestroyed || entity.net == null) return false;

            float seconds = durationSeconds > 0f ? durationSeconds : settings.DefaultLootProtectSeconds;
            var allowed = new HashSet<ulong>();
            if (allowedSteamIds != null)
            {
                foreach (ulong id in allowedSteamIds)
                {
                    if (id != 0) allowed.Add(id);
                }
            }
            if (primaryOwner != 0) allowed.Add(primaryOwner);

            var claim = new LootClaim
            {
                NetId = entity.net.ID.Value,
                EventTag = eventTag ?? string.Empty,
                SourceId = sourceId ?? string.Empty,
                PrimaryOwner = primaryOwner,
                AllowedPlayers = allowed,
                ExpiresUnix = NowUnix() + (long)Math.Ceiling(seconds),
                LockedPending = lockedPending
            };

            lootClaims[claim.NetId] = claim;
            dirty = true;
            return true;
        }

        public bool SetLootReady(BaseEntity entity)
        {
            if (entity?.net == null || !lootClaims.TryGetValue(entity.net.ID.Value, out LootClaim claim)) return false;
            if (!claim.LockedPending) return true;
            claim.LockedPending = false;
            dirty = true;
            return true;
        }

        public bool UnprotectLoot(BaseEntity entity)
        {
            if (entity?.net == null) return false;
            if (!lootClaims.Remove(entity.net.ID.Value)) return false;
            dirty = true;
            return true;
        }

        public bool IsLootProtected(BaseEntity entity)
        {
            if (entity?.net == null) return false;
            return lootClaims.TryGetValue(entity.net.ID.Value, out LootClaim claim) && claim.ExpiresUnix > NowUnix();
        }

        public bool CanPlayerLoot(BasePlayer player, BaseEntity entity)
        {
            if (entity?.net == null || !lootClaims.TryGetValue(entity.net.ID.Value, out LootClaim claim)) return true;
            if (!claim.LockedPending && claim.ExpiresUnix <= NowUnix()) return true;
            if (claim.LockedPending) return false;
            return IsAllowedByClaim(player, claim);
        }

        public Dictionary<string, object> GetLootInfo(BaseEntity entity)
        {
            if (entity?.net == null || !lootClaims.TryGetValue(entity.net.ID.Value, out LootClaim claim)) return null;
            if (!claim.LockedPending && claim.ExpiresUnix <= NowUnix()) return null;

            return new Dictionary<string, object>
            {
                ["eventTag"] = claim.EventTag,
                ["sourceId"] = claim.SourceId,
                ["primaryOwner"] = claim.PrimaryOwner,
                ["looterCount"] = claim.AllowedPlayers?.Count ?? 0,
                ["pending"] = claim.LockedPending,
                ["expiresUnix"] = claim.ExpiresUnix
            };
        }

        public List<ulong> GetLootIdsByEvent(string eventTag)
        {
            var result = new List<ulong>();
            if (string.IsNullOrEmpty(eventTag)) return result;

            long now = NowUnix();
            foreach (KeyValuePair<ulong, LootClaim> pair in lootClaims)
            {
                if (pair.Value.EventTag == eventTag && (pair.Value.LockedPending || pair.Value.ExpiresUnix > now))
                {
                    result.Add(pair.Key);
                }
            }
            return result;
        }

        #endregion

        #region Public API: Entity & Combat Ownership

        public bool RegisterEntity(BaseEntity entity, string eventTag, ulong primaryOwner = 0,
            IEnumerable<ulong> allowedSteamIds = null, string sourceId = null)
        {
            if (entity == null || entity.IsDestroyed || entity.net == null || string.IsNullOrEmpty(eventTag)) return false;

            HashSet<ulong> allowed = null;
            if (allowedSteamIds != null)
            {
                allowed = new HashSet<ulong>(allowedSteamIds);
                if (primaryOwner != 0) allowed.Add(primaryOwner);
            }

            ulong id = entity.net.ID.Value;
            entities[id] = new EventEntityRecord
            {
                NetId = id,
                EventTag = eventTag,
                SourceId = sourceId ?? string.Empty,
                PrimaryOwner = primaryOwner,
                AllowedPlayers = allowed,
                Entity = entity
            };

            if (entity is PatrolHelicopter)
            {
                trackedHelis.Add(id);
            }
            return true;
        }

        public void UnregisterEntity(BaseEntity entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            entities.Remove(id);
            trackedHelis.Remove(id);
        }

        public bool IsEventEntity(BaseEntity entity)
        {
            return ResolveRecord(entity) != null;
        }

        public string GetEntityEventTag(BaseEntity entity)
        {
            return ResolveRecord(entity)?.EventTag;
        }

        public string GetDamageEventTag(HitInfo hit)
        {
            if (hit == null || entities.Count == 0) return null;

            EventEntityRecord rec = ResolveRecord(hit.Initiator)
                ?? ResolveRecord(hit.WeaponPrefab)
                ?? ResolveRecord(hit.Weapon);
            return rec?.EventTag;
        }

        public bool IsDamageOwnedByOtherEvent(HitInfo hit, string myEventTag)
        {
            string tag = GetDamageEventTag(hit);
            return tag != null && tag != myEventTag;
        }

        public void BeginRewardSpawn(string eventTag)
        {
            if (string.IsNullOrEmpty(eventTag)) return;
            rewardSpawnDepth.TryGetValue(eventTag, out int depth);
            rewardSpawnDepth[eventTag] = depth + 1;
        }

        public void EndRewardSpawn(string eventTag)
        {
            if (string.IsNullOrEmpty(eventTag)) return;
            if (!rewardSpawnDepth.TryGetValue(eventTag, out int depth) || depth <= 1)
            {
                rewardSpawnDepth.Remove(eventTag);
            }
            else
            {
                rewardSpawnDepth[eventTag] = depth - 1;
            }
        }

        public bool IsOtherEventSpawningRewards(string myEventTag)
        {
            if (rewardSpawnDepth.Count == 0) return false;
            foreach (KeyValuePair<string, int> pair in rewardSpawnDepth)
            {
                if (pair.Value > 0 && pair.Key != myEventTag) return true;
            }
            return false;
        }

        public int CleanupEvent(string eventTag, bool removeLootClaims = false)
        {
            if (string.IsNullOrEmpty(eventTag)) return 0;

            int killed = 0;
            var toRemove = new List<EventEntityRecord>();
            foreach (EventEntityRecord rec in entities.Values)
            {
                if (rec.EventTag == eventTag) toRemove.Add(rec);
            }

            foreach (EventEntityRecord rec in toRemove)
            {
                entities.Remove(rec.NetId);
                trackedHelis.Remove(rec.NetId);
                if (rec.Entity == null || rec.Entity.IsDestroyed) continue;

                if (rec.Entity is PatrolHelicopter heli) heli.maxCratesToSpawn = 0;
                if (rec.Entity is BradleyAPC bradley) bradley.maxCratesToSpawn = 0;

                rec.Entity.Kill();
                killed++;
            }

            if (removeLootClaims)
            {
                var claimIds = new List<ulong>();
                foreach (KeyValuePair<ulong, LootClaim> pair in lootClaims)
                {
                    if (pair.Value.EventTag == eventTag) claimIds.Add(pair.Key);
                }
                if (claimIds.Count > 0)
                {
                    foreach (ulong id in claimIds) lootClaims.Remove(id);
                    dirty = true;
                }
            }

            RemoveMarkersByEvent(eventTag);
            return killed;
        }

        private EventEntityRecord ResolveRecord(BaseEntity entity)
        {
            if (entity == null || entities.Count == 0) return null;

            BaseEntity current = entity;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null && entities.TryGetValue(current.net.ID.Value, out EventEntityRecord rec))
                {
                    return rec;
                }
                BaseEntity next = current.creatorEntity ?? current.GetParentEntity();
                if (ReferenceEquals(next, current)) break;
                current = next;
            }
            return null;
        }

        #endregion

        #region Public API: Map Markers & Team Helpers

        public string CreateMarker(string eventTag, Vector3 position, string label, float radius = 0f,
            string colorHex = "#FF4444", float alpha = 0.35f)
        {
            string id = Guid.NewGuid().ToString("N");
            var pair = new MarkerPair { Id = id, EventTag = eventTag ?? string.Empty };

            if (!string.IsNullOrEmpty(label))
            {
                var vm = GameManager.server.CreateEntity(LabelMarkerPrefab, position) as VendingMachineMapMarker;
                if (vm != null)
                {
                    vm.markerShopName = label;
                    vm.enableSaving = false;
                    vm.Spawn();
                    pair.Label = vm;
                }
            }

            if (radius > 0f)
            {
                var rad = GameManager.server.CreateEntity(VendingMarkerPrefab, position) as MapMarkerGenericRadius;
                if (rad != null)
                {
                    rad.radius = radius;
                    rad.alpha = Mathf.Clamp01(alpha);
                    if (ColorUtility.TryParseHtmlString(colorHex, out Color parsed))
                    {
                        rad.color1 = parsed;
                        rad.color2 = parsed;
                    }
                    rad.enableSaving = false;
                    rad.Spawn();
                    rad.SendUpdate();
                    pair.Radius = rad;
                }
            }

            markers[id] = pair;
            return id;
        }

        public bool UpdateMarker(string markerId, Vector3 position, string label = null)
        {
            if (string.IsNullOrEmpty(markerId) || !markers.TryGetValue(markerId, out MarkerPair pair)) return false;

            if (pair.Label != null && !pair.Label.IsDestroyed)
            {
                pair.Label.transform.position = position;
                if (label != null) pair.Label.markerShopName = label;
                pair.Label.SendNetworkUpdate();
            }

            if (pair.Radius != null && !pair.Radius.IsDestroyed)
            {
                pair.Radius.transform.position = position;
                pair.Radius.SendUpdate();
            }

            return true;
        }

        public void RemoveMarker(string markerId)
        {
            if (string.IsNullOrEmpty(markerId) || !markers.TryGetValue(markerId, out MarkerPair pair)) return;
            markers.Remove(markerId);
            KillMarkerPair(pair);
        }

        public void RemoveMarkersByEvent(string eventTag)
        {
            if (string.IsNullOrEmpty(eventTag) || markers.Count == 0) return;
            var ids = new List<string>();
            foreach (KeyValuePair<string, MarkerPair> pair in markers)
            {
                if (pair.Value.EventTag == eventTag) ids.Add(pair.Key);
            }
            foreach (string id in ids) RemoveMarker(id);
        }

        private void RemoveAllMarkers()
        {
            foreach (MarkerPair pair in markers.Values)
            {
                KillMarkerPair(pair);
            }
            markers.Clear();
        }

        private static void KillMarkerPair(MarkerPair pair)
        {
            if (pair.Label != null && !pair.Label.IsDestroyed) pair.Label.Kill();
            if (pair.Radius != null && !pair.Radius.IsDestroyed) pair.Radius.Kill();
        }

        public HashSet<ulong> GetCurrentTeamMembers(ulong ownerId)
        {
            var members = new HashSet<ulong>();
            if (ownerId == 0) return members;
            members.Add(ownerId);

            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            if (team?.members != null)
            {
                foreach (ulong id in team.members)
                {
                    if (id != 0) members.Add(id);
                }
            }
            return members;
        }

        public bool IsCurrentTeamMember(ulong ownerId, ulong playerId)
        {
            if (ownerId == 0 || playerId == 0) return false;
            if (ownerId == playerId) return true;

            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            return team?.members != null && team.members.Contains(ownerId) && team.members.Contains(playerId);
        }

        #endregion

        #region Console Commands & Utilities

        [ConsoleCommand("eventcore.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) return;
            arg.ReplyWith(
                $"wipe={data?.WipeId} " +
                $"loot_claims={lootClaims.Count} " +
                $"entities={entities.Count} " +
                $"tracked_helis={trackedHelis.Count} " +
                $"markers={markers.Count} " +
                $"dirty={dirty}");
        }

        private static long NowUnix()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        private static string FormatDuration(long seconds)
        {
            if (seconds < 60) return seconds + "s";
            long mins = seconds / 60;
            long secs = seconds % 60;
            return secs == 0 ? mins + "m" : mins + "m" + secs + "s";
        }

        #endregion
    }
}
