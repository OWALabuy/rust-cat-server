using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("EventCore", "OWALabuy", "1.1.0")]
    [Description("Shared lightweight PVE event core: loot ownership, entity/combat registry, map markers, fire/rocket attribution, and escort heli hooks.")]
    public sealed class EventCore : RustPlugin
    {
        private const string PatchId = "owalabuy.eventcore";
        private const string VendingMarkerPrefab = "assets/prefabs/tools/map/genericradiusmarker.prefab";
        private const string LabelMarkerPrefab = "assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab";

        private static EventCore instance;

        private PluginConfig settings;
        private StoreData data;
        private Harmony harmony;
        private Timer sweepTimer;
        private Timer saveTimer;
        private bool dirty;
        private bool dataLoadFailed;

        // Live runtime state (O(1) hot-path lookups)
        private readonly Dictionary<ulong, LootClaim> lootClaims = new Dictionary<ulong, LootClaim>();
        private readonly Dictionary<ulong, EventEntityRecord> entities = new Dictionary<ulong, EventEntityRecord>();
        private readonly Dictionary<string, MarkerPair> markers = new Dictionary<string, MarkerPair>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> rewardSpawnDepth = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, float> deniedNotifyCooldown = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> trackedHelis = new HashSet<ulong>();
        private readonly Dictionary<ulong, bool> escortHelis = new Dictionary<ulong, bool>();
        private readonly Dictionary<string, float> eventFireLifetimes = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<ulong>> eventFireIds = new Dictionary<string, HashSet<ulong>>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, string> fireIdToEvent = new Dictionary<ulong, string>();

        // Synchronous attribution scopes (main thread only)
        private PatrolHelicopter firingHeli;
        private BaseEntity fireAttributionSource;
        private string fireAttributionEventTag;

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
            public bool HasLabel;
            public bool HasRadius;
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
                ["LootProtected"] = "<color=#E87A90>[Ministry of Love]</color> Surveillance confirms this loot belongs to another team. Keep paws off ({0} left).",
                ["LootPreparing"] = "Loot still spawning. Hold on.",
                ["TimeSeconds"] = "{0}s",
                ["TimeMinutes"] = "{0} min",
                ["TimeMinutesSeconds"] = "{0}m {1}s"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["LootProtected"] = "<color=#E87A90>[友爱部]</color> 监控显示此箱非本队配给，请管好爪子（{0} 后解锁）。",
                ["LootPreparing"] = "战利品正在装箱，稍等。",
                ["TimeSeconds"] = "{0} 秒",
                ["TimeMinutes"] = "{0} 分",
                ["TimeMinutesSeconds"] = "{0} 分 {1} 秒"
            };

            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["LootProtected"] = "<color=#E87A90>[Министерство любви]</color> По данным наблюдения, добыча закреплена за другой командой. Просьба держать лапы при себе ещё {0}.",
                ["LootPreparing"] = "Добычу ещё упаковывают. Подождите.",
                ["TimeSeconds"] = "{0} с",
                ["TimeMinutes"] = "{0} мин",
                ["TimeMinutesSeconds"] = "{0} мин {1} с"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            string format = lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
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
            escortHelis.Clear();
            eventFireLifetimes.Clear();
            eventFireIds.Clear();
            fireIdToEvent.Clear();
            RemoveAllMarkers();

            if (dataLoadFailed) return;

            data = CreateFreshStore();
            dirty = true;
            SaveStore(true);
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || markers.Count == 0) return;
            timer.Once(2f, () =>
            {
                if (markers.Count == 0) return;
                foreach (MarkerPair pair in markers.Values)
                {
                    if (pair.Radius != null && !pair.Radius.IsDestroyed)
                    {
                        pair.Radius.SendUpdate();
                    }
                }
            });
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player != null)
            {
                deniedNotifyCooldown.Remove(player.userID);
            }
        }

        private void Unload()
        {
            sweepTimer?.Destroy();
            sweepTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                SaveStore(false);
            }
            catch (Exception ex)
            {
                PrintError("Failed to save EventCore data during Unload: " + ex.Message);
            }
            finally
            {
                if (harmony != null)
                {
                    harmony.UnpatchAll(PatchId);
                    harmony = null;
                }

                firingHeli = null;
                fireAttributionSource = null;
                fireAttributionEventTag = null;
                RemoveAllMarkers();

                lootClaims.Clear();
                entities.Clear();
                trackedHelis.Clear();
                escortHelis.Clear();
                eventFireLifetimes.Clear();
                eventFireIds.Clear();
                fireIdToEvent.Clear();
                rewardSpawnDepth.Clear();
                deniedNotifyCooldown.Clear();
                instance = null;
            }
        }

        private void LoadStore()
        {
            dataLoadFailed = false;
            string wipeId = SaveRestore.WipeId ?? string.Empty;

            if (!Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                data = CreateFreshStore();
                dirty = true;
                return;
            }

            StoreData loaded;
            try
            {
                loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
            }
            catch (Exception ex)
            {
                dataLoadFailed = true;
                PrintError("Failed reading existing EventCore data; write-back locked to protect original save: " + ex.Message);
                data = CreateFreshStore();
                return;
            }

            if (loaded == null)
            {
                dataLoadFailed = true;
                PrintError("EventCore data file exists but deserialized to null; write-back locked to protect original save.");
                data = CreateFreshStore();
                return;
            }

            bool sameWipe = !string.IsNullOrEmpty(wipeId)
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
            if (dataLoadFailed || data == null || (!dirty && !force)) return;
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
                    escortHelis.Remove(id);
                }
            }
        }

        #endregion

        #region Native Hooks (O(1) Early Exit)

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (entity == null) return;

            if (firingHeli != null && entity.creatorEntity == null)
            {
                string prefab = entity.ShortPrefabName;
                if (prefab != null && prefab.IndexOf("rocket_heli", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    entity.creatorEntity = firingHeli;
                    if (entity.net != null && entities.TryGetValue(firingHeli.net.ID.Value, out EventEntityRecord heliRec))
                    {
                        TrackEventFireEntity(heliRec.EventTag, entity.net.ID.Value);
                    }
                    return;
                }
            }

            if (fireAttributionSource != null && entity is FireBall fireBall)
            {
                if (fireBall.creatorEntity == null)
                {
                    fireBall.creatorEntity = fireAttributionSource;
                }

                string tag = fireAttributionEventTag;
                if (!string.IsNullOrEmpty(tag))
                {
                    if (eventFireLifetimes.TryGetValue(tag, out float lifetime) && lifetime > 0f)
                    {
                        fireBall.lifeTimeMin = lifetime;
                        fireBall.lifeTimeMax = lifetime;
                        fireBall.canMerge = false;
                        fireBall.ignoreNPC = true;
                        fireBall.CancelInvoke(fireBall.Extinguish);
                        fireBall.Invoke(fireBall.Extinguish, lifetime);
                    }
                    if (fireBall.net != null)
                    {
                        TrackEventFireEntity(tag, fireBall.net.ID.Value);
                    }
                }
            }
        }

        private void OnFireBallSpread(FireBall parent, BaseEntity spread)
        {
            if (eventFireIds.Count == 0 || parent?.net == null || spread == null) return;
            if (!fireIdToEvent.TryGetValue(parent.net.ID.Value, out string eventId)) return;

            if (parent.creatorEntity != null)
            {
                spread.creatorEntity = parent.creatorEntity;
            }

            if (spread is FireBall childFire && eventFireLifetimes.TryGetValue(eventId, out float lifetime) && lifetime > 0f)
            {
                childFire.lifeTimeMin = lifetime;
                childFire.lifeTimeMax = lifetime;
                childFire.canMerge = false;
                childFire.ignoreNPC = true;
                childFire.CancelInvoke(childFire.Extinguish);
                childFire.Invoke(childFire.Extinguish, lifetime);
            }

            if (spread.net != null)
            {
                TrackEventFireEntity(eventId, spread.net.ID.Value);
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
            escortHelis.Remove(id);

            if (fireIdToEvent.TryGetValue(id, out string fireTag))
            {
                fireIdToEvent.Remove(id);
                if (eventFireIds.TryGetValue(fireTag, out HashSet<ulong> set))
                {
                    set.Remove(id);
                    if (set.Count == 0) eventFireIds.Remove(fireTag);
                }
            }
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

        private ItemContainer.CanAcceptResult? CanAcceptItem(ItemContainer container, Item item, int targetPos)
        {
            if (lootClaims.Count == 0 || container?.entityOwner?.net == null) return null;
            if (!lootClaims.TryGetValue(container.entityOwner.net.ID.Value, out LootClaim claim)) return null;

            if (IsEventSpawningRewards(claim.EventTag)) return null;
            if (item?.parent == container) return null;

            return ItemContainer.CanAcceptResult.CannotAccept;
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
            return true;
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
            NotifyDenied(player, "LootProtected", remaining);
            return false;
        }

        private bool IsAllowedByClaim(BasePlayer player, LootClaim claim)
        {
            if (player == null) return false;
            if (settings.AllowAdminBypassLootProtection && player.IsAdmin) return true;
            return claim.AllowedPlayers != null && claim.AllowedPlayers.Contains(player.userID);
        }

        private void NotifyDenied(BasePlayer player, string key, long? remaining)
        {
            if (player == null || !player.IsConnected) return;
            float now = Time.realtimeSinceStartup;
            if (deniedNotifyCooldown.TryGetValue(player.userID, out float last)
                && now - last < settings.DeniedMessageCooldownSeconds)
            {
                return;
            }
            deniedNotifyCooldown[player.userID] = now;
            SendReply(player, remaining.HasValue
                ? Msg(player, key, FormatDuration(player, remaining.Value))
                : Msg(player, key));
        }

        #endregion

        #region Consolidated Event Harmony Hooks (O(1) Guarded)

        private void InstallRocketPatch()
        {
            harmony = new Harmony(PatchId);
            try
            {
                PatchMethod(
                    AccessTools.Method(typeof(PatrolHelicopterAI), "FireRocket", new[] { typeof(Vector3) }),
                    nameof(FireRocketPrefix),
                    nameof(FireRocketFinalizer));

                PatchMethod(
                    AccessTools.Method(typeof(PatrolHelicopterAI), "GetCloseMonument", new[] { typeof(float) }),
                    nameof(GetCloseMonumentPrefix),
                    null);

                PatchMethod(
                    AccessTools.Method(typeof(PatrolHelicopterAI), "State_Orbit_Think", new[] { typeof(float) }),
                    nameof(StateOrbitThinkPrefix),
                    null);

                PatchMethod(
                    AccessTools.Method(typeof(FlameExplosive), "FlameExplode", new[] { typeof(Vector3) }),
                    nameof(FlameExplodePrefix),
                    nameof(FireScopeFinalizer));

                PatchMethod(
                    AccessTools.Method(typeof(FlameThrower), "FlameTick", Type.EmptyTypes),
                    nameof(FlameThrowerTickPrefix),
                    nameof(FireScopeFinalizer));
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(PatchId);
                harmony = null;
                PrintError("Failed to install EventCore Harmony patches: " + ex.Message);
            }
        }

        private void PatchMethod(System.Reflection.MethodInfo target, string prefixName, string finalizerName)
        {
            if (target == null)
            {
                PrintWarning("EventCore could not locate target method for " + (prefixName ?? finalizerName));
                return;
            }
            HarmonyMethod prefix = prefixName != null ? new HarmonyMethod(AccessTools.Method(typeof(EventCore), prefixName)) : null;
            HarmonyMethod finalizer = finalizerName != null ? new HarmonyMethod(AccessTools.Method(typeof(EventCore), finalizerName)) : null;
            harmony.Patch(target, prefix: prefix, finalizer: finalizer);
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

        private static bool GetCloseMonumentPrefix(PatrolHelicopterAI __instance, ref MonumentInfo __result)
        {
            EventCore core = instance;
            if (core == null || core.escortHelis.Count == 0) return true;

            PatrolHelicopter heli = __instance?.helicopterBase;
            if (heli?.net != null && core.escortHelis.ContainsKey(heli.net.ID.Value))
            {
                __result = null;
                return false;
            }
            return true;
        }

        private static bool StateOrbitThinkPrefix(PatrolHelicopterAI __instance)
        {
            EventCore core = instance;
            if (core == null || core.escortHelis.Count == 0) return true;

            PatrolHelicopter heli = __instance?.helicopterBase;
            if (heli?.net != null && core.escortHelis.TryGetValue(heli.net.ID.Value, out bool orbiting) && orbiting)
            {
                return false;
            }
            return true;
        }

        private static void FlameExplodePrefix(FlameExplosive __instance)
        {
            EventCore core = instance;
            if (core == null || core.eventFireLifetimes.Count == 0 || __instance == null) return;

            EventEntityRecord rec = core.ResolveRecord(__instance);
            if (rec != null)
            {
                core.fireAttributionSource = rec.Entity ?? __instance.creatorEntity ?? __instance;
                core.fireAttributionEventTag = rec.EventTag;
            }
        }

        private static void FlameThrowerTickPrefix(FlameThrower __instance)
        {
            EventCore core = instance;
            if (core == null || core.eventFireLifetimes.Count == 0) return;

            BasePlayer owner = __instance?.GetOwnerPlayer();
            if (owner == null || !owner.IsNpc || owner.net == null || !core.entities.TryGetValue(owner.net.ID.Value, out EventEntityRecord rec)) return;

            core.fireAttributionSource = owner;
            core.fireAttributionEventTag = rec.EventTag;
        }

        private static void FireScopeFinalizer()
        {
            EventCore core = instance;
            if (core != null)
            {
                core.fireAttributionSource = null;
                core.fireAttributionEventTag = null;
            }
        }

        private void TrackEventFireEntity(string eventTag, ulong netId)
        {
            if (string.IsNullOrEmpty(eventTag) || netId == 0) return;
            if (!eventFireIds.TryGetValue(eventTag, out HashSet<ulong> set))
            {
                set = new HashSet<ulong>();
                eventFireIds[eventTag] = set;
            }
            set.Add(netId);
            fireIdToEvent[netId] = eventTag;
        }

        #endregion

        #region Public API: Loot Protection

        [HookMethod("ProtectLoot")]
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

        [HookMethod("SetLootReady")]
        public bool SetLootReady(BaseEntity entity)
        {
            if (entity?.net == null || !lootClaims.TryGetValue(entity.net.ID.Value, out LootClaim claim)) return false;
            if (!claim.LockedPending) return true;
            claim.LockedPending = false;
            dirty = true;
            return true;
        }

        [HookMethod("UnprotectLoot")]
        public bool UnprotectLoot(BaseEntity entity)
        {
            if (entity?.net == null) return false;
            if (!lootClaims.Remove(entity.net.ID.Value)) return false;
            dirty = true;
            return true;
        }

        [HookMethod("IsLootProtected")]
        public bool IsLootProtected(BaseEntity entity)
        {
            if (entity?.net == null) return false;
            return lootClaims.TryGetValue(entity.net.ID.Value, out LootClaim claim) && claim.ExpiresUnix > NowUnix();
        }

        [HookMethod("CanPlayerLoot")]
        public bool CanPlayerLoot(BasePlayer player, BaseEntity entity)
        {
            if (entity?.net == null || !lootClaims.TryGetValue(entity.net.ID.Value, out LootClaim claim)) return true;
            if (!claim.LockedPending && claim.ExpiresUnix <= NowUnix()) return true;
            if (claim.LockedPending) return false;
            return IsAllowedByClaim(player, claim);
        }

        [HookMethod("GetLootInfo")]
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

        [HookMethod("GetLootIdsByEvent")]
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

        [HookMethod("ExtendLootProtection")]
        public int ExtendLootProtection(string eventTag, float durationSeconds, bool requireNonEmpty = true)
        {
            if (string.IsNullOrEmpty(eventTag) || durationSeconds <= 0f || lootClaims.Count == 0) return 0;

            long now = NowUnix();
            long target = now + (long)Math.Ceiling(durationSeconds);
            int extended = 0;

            foreach (KeyValuePair<ulong, LootClaim> pair in lootClaims)
            {
                LootClaim claim = pair.Value;
                if (claim.EventTag != eventTag || (!claim.LockedPending && claim.ExpiresUnix <= now)) continue;

                BaseEntity live = BaseNetworkable.serverEntities.Find(new NetworkableId(pair.Key)) as BaseEntity;
                if (live == null || live.IsDestroyed) continue;

                if (requireNonEmpty && live is StorageContainer container)
                {
                    if (container.inventory == null || container.inventory.itemList == null || container.inventory.itemList.Count == 0)
                    {
                        continue;
                    }
                }

                if (claim.ExpiresUnix < target)
                {
                    claim.ExpiresUnix = target;
                    dirty = true;
                    extended++;
                }
            }

            return extended;
        }

        #endregion

        #region Public API: Entity & Combat Ownership

        [HookMethod("RegisterEntity")]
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

        [HookMethod("UnregisterEntity")]
        public void UnregisterEntity(BaseEntity entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            entities.Remove(id);
            trackedHelis.Remove(id);
            escortHelis.Remove(id);
        }

        [HookMethod("SetHeliEscortMode")]
        public void SetHeliEscortMode(PatrolHelicopter heli, bool orbiting)
        {
            if (heli == null || heli.IsDestroyed || heli.net == null) return;
            ulong id = heli.net.ID.Value;
            trackedHelis.Add(id);
            escortHelis[id] = orbiting;
        }

        [HookMethod("SetEventFireLifetime")]
        public void SetEventFireLifetime(string eventTag, float seconds)
        {
            if (string.IsNullOrEmpty(eventTag)) return;
            if (seconds <= 0f)
            {
                eventFireLifetimes.Remove(eventTag);
            }
            else
            {
                eventFireLifetimes[eventTag] = seconds;
            }
        }

        [HookMethod("ClearEventFire")]
        public int ClearEventFire(string eventTag)
        {
            if (string.IsNullOrEmpty(eventTag) || !eventFireIds.TryGetValue(eventTag, out HashSet<ulong> set)) return 0;

            var ids = new List<ulong>(set);
            eventFireIds.Remove(eventTag);

            int killed = 0;
            foreach (ulong id in ids)
            {
                fireIdToEvent.Remove(id);
                BaseEntity entity = BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as BaseEntity;
                if (entity != null && !entity.IsDestroyed)
                {
                    entity.Kill();
                    killed++;
                }
            }
            return killed;
        }

        [HookMethod("IsEventEntity")]
        public bool IsEventEntity(BaseEntity entity)
        {
            return ResolveRecord(entity) != null;
        }

        [HookMethod("GetEntityEventTag")]
        public string GetEntityEventTag(BaseEntity entity)
        {
            return ResolveRecord(entity)?.EventTag;
        }

        [HookMethod("GetDamageEventTag")]
        public string GetDamageEventTag(HitInfo hit)
        {
            if (hit == null || entities.Count == 0) return null;

            EventEntityRecord rec = ResolveRecord(hit.Initiator)
                ?? ResolveRecord(hit.WeaponPrefab)
                ?? ResolveRecord(hit.Weapon);
            return rec?.EventTag;
        }

        [HookMethod("IsDamageOwnedByOtherEvent")]
        public bool IsDamageOwnedByOtherEvent(HitInfo hit, string myEventTag)
        {
            string tag = GetDamageEventTag(hit);
            return tag != null && tag != myEventTag;
        }

        [HookMethod("BeginRewardSpawn")]
        public void BeginRewardSpawn(string eventTag)
        {
            if (string.IsNullOrEmpty(eventTag)) return;
            rewardSpawnDepth.TryGetValue(eventTag, out int depth);
            rewardSpawnDepth[eventTag] = depth + 1;
        }

        [HookMethod("EndRewardSpawn")]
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

        [HookMethod("IsEventSpawningRewards")]
        public bool IsEventSpawningRewards(string eventTag)
        {
            return !string.IsNullOrEmpty(eventTag)
                && rewardSpawnDepth.TryGetValue(eventTag, out int depth)
                && depth > 0;
        }

        [HookMethod("IsOtherEventSpawningRewards")]
        public bool IsOtherEventSpawningRewards(string myEventTag)
        {
            if (rewardSpawnDepth.Count == 0) return false;
            foreach (KeyValuePair<string, int> pair in rewardSpawnDepth)
            {
                if (pair.Value > 0 && pair.Key != myEventTag) return true;
            }
            return false;
        }

        [HookMethod("CleanupEvent")]
        public int CleanupEvent(string eventTag, bool removeLootClaims = false)
        {
            if (string.IsNullOrEmpty(eventTag)) return 0;

            int killed = ClearEventFire(eventTag);
            var toRemove = new List<EventEntityRecord>();
            foreach (EventEntityRecord rec in entities.Values)
            {
                if (rec.EventTag == eventTag) toRemove.Add(rec);
            }

            foreach (EventEntityRecord rec in toRemove)
            {
                entities.Remove(rec.NetId);
                trackedHelis.Remove(rec.NetId);
                escortHelis.Remove(rec.NetId);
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

        [HookMethod("CreateMarker")]
        public string CreateMarker(string eventTag, Vector3 position, string label, float radius = 0f,
            string colorHex = "#FF4444", float alpha = 0.35f, string outlineHex = null)
        {
            string id = Guid.NewGuid().ToString("N");
            var pair = new MarkerPair
            {
                Id = id,
                EventTag = eventTag ?? string.Empty,
                HasLabel = !string.IsNullOrEmpty(label),
                HasRadius = radius > 0f
            };

            if (pair.HasLabel)
            {
                var vm = GameManager.server.CreateEntity(LabelMarkerPrefab, position) as VendingMachineMapMarker;
                if (vm != null)
                {
                    vm.enabled = false;
                    vm.enableSaving = false;
                    vm.Spawn();
                    vm.markerShopName = label;
                    vm.SendNetworkUpdate();
                    pair.Label = vm;
                }
            }

            if (pair.HasRadius)
            {
                float safeRadius = radius;
                if (safeRadius > 3f)
                {
                    PrintWarning($"CreateMarker({pair.EventTag}) received oversized radius {safeRadius:0.##} (MapMarkerGenericRadius uses map-grid units, ~1.0 = 150m); clamping to 3.0.");
                    safeRadius = 3f;
                }

                var rad = GameManager.server.CreateEntity(VendingMarkerPrefab, position) as MapMarkerGenericRadius;
                if (rad != null)
                {
                    rad.radius = Mathf.Clamp(safeRadius, 0.01f, 3f);
                    rad.alpha = Mathf.Clamp01(alpha);
                    if (ColorUtility.TryParseHtmlString(colorHex, out Color parsed))
                    {
                        rad.color1 = parsed;
                        rad.color2 = !string.IsNullOrEmpty(outlineHex) && ColorUtility.TryParseHtmlString(outlineHex, out Color outline)
                            ? outline
                            : parsed;
                    }
                    rad.enableSaving = false;
                    rad.Spawn();
                    rad.SendUpdate();
                    rad.SendNetworkUpdate();
                    pair.Radius = rad;
                }
            }

            markers[id] = pair;
            return id;
        }

        [HookMethod("UpdateMarker")]
        public bool UpdateMarker(string markerId, Vector3 position, string label = null)
        {
            if (string.IsNullOrEmpty(markerId) || !markers.TryGetValue(markerId, out MarkerPair pair)) return false;

            if ((pair.HasLabel && (pair.Label == null || pair.Label.IsDestroyed))
                || (pair.HasRadius && (pair.Radius == null || pair.Radius.IsDestroyed)))
            {
                RemoveMarker(markerId);
                return false;
            }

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
                pair.Radius.SendNetworkUpdate();
            }

            return true;
        }

        [HookMethod("RemoveMarker")]
        public void RemoveMarker(string markerId)
        {
            if (string.IsNullOrEmpty(markerId) || !markers.TryGetValue(markerId, out MarkerPair pair)) return;
            markers.Remove(markerId);
            KillMarkerPair(pair);
        }

        [HookMethod("RemoveMarkersByEvent")]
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

        [HookMethod("GetCurrentTeamMembers")]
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

        [HookMethod("IsCurrentTeamMember")]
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

        private string FormatDuration(BasePlayer player, long seconds)
        {
            if (seconds < 60) return Msg(player, "TimeSeconds", seconds);
            long mins = seconds / 60;
            long secs = seconds % 60;
            return secs == 0
                ? Msg(player, "TimeMinutes", mins)
                : Msg(player, "TimeMinutesSeconds", mins, secs);
        }

        #endregion
    }
}
