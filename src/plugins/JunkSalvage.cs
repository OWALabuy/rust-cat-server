using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("JunkSalvage", "OWALabuy", "1.0.0")]
    [Description("Pure event-driven roadside junkpile salvage: break car wrecks and appliances with any tool or gun to spawn an in-place invisible native [E] loot cache.")]
    public sealed class JunkSalvage : RustPlugin
    {
        private const string HudUi = "JunkSalvage.HealthBar";
        private const string DefaultCachePrefab = "assets/prefabs/misc/item drop/item_drop.prefab";
        private const string DefaultHitFx = "assets/bundled/prefabs/fx/impacts/blunt/metal/metal1.prefab";
        private const string DefaultBreakFx = "assets/bundled/prefabs/fx/building/metal_sheet_gib.prefab";

        private static readonly HashSet<string> VehiclePileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "junkpile_a",
            "junkpile_g",
            "junkpile_h",
            "junkpile_i",
            "junkpile_j"
        };

        private PluginConfig settings;
        private Timer maintenanceTimer;
        private bool ready;
        private bool cachePrefabReady;
        private long totalOpened;

        private readonly Dictionary<ulong, PileState> damagedPiles = new Dictionary<ulong, PileState>();
        private readonly HashSet<ulong> openedPiles = new HashSet<ulong>();
        private readonly Dictionary<ulong, ActiveCache> activeCaches = new Dictionary<ulong, ActiveCache>();
        private readonly Dictionary<ulong, HudState> activeHuds = new Dictionary<ulong, HudState>();
        private readonly Dictionary<ulong, float> noticeCooldown = new Dictionary<ulong, float>();

        #region Config & Runtime Models

        private sealed class LootEntry
        {
            public string Shortname = string.Empty;
            public int MinAmount = 1;
            public int MaxAmount = 1;
            public int Weight = 10;
        }

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public bool IncludeWaterJunkPiles = false;
            public float SmallPileHealth = 150f;
            public float VehiclePileHealth = 200f;
            public float MeleeDamageMultiplier = 1.0f;
            public float RangedDamageMultiplier = 0.6f;
            public float MinMeleeDamage = 15f;
            public float MinHitDamage = 5f;
            public float MaxHitDamage = 100f;
            public float MaxMeleeDistance = 4.5f;
            public float MaxRangedDistance = 25f;
            public float HudHideDelaySeconds = 4.0f;
            public float OwnerProtectSeconds = 60f;
            public float CacheDespawnSeconds = 180f;
            public float PullTowardPlayerMeters = 0.45f;
            public float CacheVerticalOffset = 0.15f;
            public bool ShowOpenedNotice = false;
            public string CachePrefab = DefaultCachePrefab;
            public string HitEffectPrefab = DefaultHitFx;
            public string BreakEffectPrefab = DefaultBreakFx;
            public int ScrapMin = 20;
            public int ScrapMax = 30;
            public int ComponentRollsMin = 3;
            public int ComponentRollsMax = 5;
            public bool AllowDuplicateComponents = false;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<LootEntry> ComponentPool = DefaultComponentPool();
        }

        private sealed class PileState
        {
            public ulong PileId;
            public string ShortName;
            public float Health;
            public float MaxHealth;
            public float LastHitAt;
        }

        private sealed class ActiveCache
        {
            public ulong CrateNetId;
            public ulong PileId;
            public BaseEntity Entity;
            public ulong OwnerId;
            public float ProtectUntil;
            public float ExpiresAt;
        }

        private sealed class HudState
        {
            public ulong PileId;
            public float ExpiresAt;
        }

        private static List<LootEntry> DefaultComponentPool() => new List<LootEntry>
        {
            new LootEntry { Shortname = "gears", MinAmount = 1, MaxAmount = 2, Weight = 10 },
            new LootEntry { Shortname = "metalblade", MinAmount = 1, MaxAmount = 3, Weight = 14 },
            new LootEntry { Shortname = "metalpipe", MinAmount = 1, MaxAmount = 3, Weight = 14 },
            new LootEntry { Shortname = "metalspring", MinAmount = 1, MaxAmount = 2, Weight = 10 },
            new LootEntry { Shortname = "roadsigns", MinAmount = 1, MaxAmount = 2, Weight = 12 },
            new LootEntry { Shortname = "rope", MinAmount = 2, MaxAmount = 4, Weight = 16 },
            new LootEntry { Shortname = "sewingkit", MinAmount = 1, MaxAmount = 3, Weight = 14 },
            new LootEntry { Shortname = "sheetmetal", MinAmount = 1, MaxAmount = 2, Weight = 10 },
            new LootEntry { Shortname = "tarp", MinAmount = 1, MaxAmount = 2, Weight = 14 },
            new LootEntry { Shortname = "propanetank", MinAmount = 1, MaxAmount = 2, Weight = 14 },
            new LootEntry { Shortname = "fuse", MinAmount = 1, MaxAmount = 2, Weight = 10 },
            new LootEntry { Shortname = "semibody", MinAmount = 1, MaxAmount = 1, Weight = 5 }
        };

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
                PrintError("Failed to read JunkSalvage config; plugin disabled: " + ex.Message);
                settings = new PluginConfig { Enabled = false };
            }
            NormalizeConfig(settings);
        }

        private static void NormalizeConfig(PluginConfig cfg)
        {
            cfg.SmallPileHealth = Mathf.Clamp(cfg.SmallPileHealth, 20f, 2000f);
            cfg.VehiclePileHealth = Mathf.Clamp(cfg.VehiclePileHealth, 20f, 2000f);
            cfg.MeleeDamageMultiplier = Mathf.Clamp(cfg.MeleeDamageMultiplier, 0.1f, 10f);
            cfg.RangedDamageMultiplier = Mathf.Clamp(cfg.RangedDamageMultiplier, 0.1f, 10f);
            cfg.MinMeleeDamage = Mathf.Clamp(cfg.MinMeleeDamage, 1f, 200f);
            cfg.MinHitDamage = Mathf.Clamp(cfg.MinHitDamage, 1f, 200f);
            cfg.MaxHitDamage = Mathf.Max(cfg.MinHitDamage, Mathf.Clamp(cfg.MaxHitDamage, 10f, 500f));
            cfg.MaxMeleeDistance = Mathf.Clamp(cfg.MaxMeleeDistance, 2f, 10f);
            cfg.MaxRangedDistance = Mathf.Clamp(cfg.MaxRangedDistance, 5f, 80f);
            cfg.HudHideDelaySeconds = Mathf.Clamp(cfg.HudHideDelaySeconds, 1.5f, 15f);
            cfg.OwnerProtectSeconds = Mathf.Clamp(cfg.OwnerProtectSeconds, 0f, 600f);
            cfg.CacheDespawnSeconds = Mathf.Clamp(cfg.CacheDespawnSeconds, 30f, 900f);
            cfg.PullTowardPlayerMeters = Mathf.Clamp(cfg.PullTowardPlayerMeters, 0f, 1.5f);
            cfg.CacheVerticalOffset = Mathf.Clamp(cfg.CacheVerticalOffset, -1.5f, 1.5f);
            if (string.IsNullOrWhiteSpace(cfg.CachePrefab)) cfg.CachePrefab = DefaultCachePrefab;
            if (string.IsNullOrWhiteSpace(cfg.HitEffectPrefab)) cfg.HitEffectPrefab = DefaultHitFx;
            if (string.IsNullOrWhiteSpace(cfg.BreakEffectPrefab)) cfg.BreakEffectPrefab = DefaultBreakFx;
            cfg.ScrapMin = Math.Max(0, cfg.ScrapMin);
            cfg.ScrapMax = Math.Max(cfg.ScrapMin, cfg.ScrapMax);
            cfg.ComponentRollsMin = Mathf.Clamp(cfg.ComponentRollsMin, 0, 12);
            cfg.ComponentRollsMax = Mathf.Clamp(cfg.ComponentRollsMax, cfg.ComponentRollsMin, 12);
            if (cfg.ComponentPool == null || cfg.ComponentPool.Count == 0)
            {
                cfg.ComponentPool = DefaultComponentPool();
            }
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Prop.junkpile_a"] = "Wrecked Sedan",
                ["Prop.junkpile_b"] = "Scrap Tire Pile",
                ["Prop.junkpile_c"] = "Industrial Scrap",
                ["Prop.junkpile_d"] = "Broken Washing Machine",
                ["Prop.junkpile_e"] = "Rusted Tool Cabinet",
                ["Prop.junkpile_f"] = "Salvage Boxes",
                ["Prop.junkpile_g"] = "Wrecked Truck",
                ["Prop.junkpile_h"] = "Wrecked Pickup",
                ["Prop.junkpile_i"] = "Wrecked Compact Car",
                ["Prop.junkpile_j"] = "Wrecked Van",
                ["Prop.water"] = "Floating Salvage",
                ["Prop.default"] = "Roadside Salvage",
                ["LootProtected"] = "This salvage cache belongs to another player ({0}s left).",
                ["CacheOpened"] = "Salvage cracked open — press E to loot."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Prop.junkpile_a"] = "报废轿车残骸",
                ["Prop.junkpile_b"] = "废弃轮胎堆",
                ["Prop.junkpile_c"] = "工业废件",
                ["Prop.junkpile_d"] = "废弃洗衣机",
                ["Prop.junkpile_e"] = "生锈大工具柜",
                ["Prop.junkpile_f"] = "废纸箱堆",
                ["Prop.junkpile_g"] = "报废卡车残骸",
                ["Prop.junkpile_h"] = "报废皮卡残骸",
                ["Prop.junkpile_i"] = "报废小车残骸",
                ["Prop.junkpile_j"] = "报废面包车残骸",
                ["Prop.water"] = "海上漂浮残骸",
                ["Prop.default"] = "路边废铁残骸",
                ["LootProtected"] = "该拾荒战利品归撬开者队伍保护（剩余 {0} 秒）。",
                ["CacheOpened"] = "残骸已撬开，按 E 拾取战利品。"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Prop.junkpile_a"] = "Разбитый седан",
                ["Prop.junkpile_b"] = "Куча старых шин",
                ["Prop.junkpile_c"] = "Промышленный лом",
                ["Prop.junkpile_d"] = "Сломанная стиральная машина",
                ["Prop.junkpile_e"] = "Ржавый шкаф инструментов",
                ["Prop.junkpile_f"] = "Старые коробки",
                ["Prop.junkpile_g"] = "Остов грузовика",
                ["Prop.junkpile_h"] = "Разбитый пикап",
                ["Prop.junkpile_i"] = "Разбитая легковушка",
                ["Prop.junkpile_j"] = "Разбитый фургон",
                ["Prop.water"] = "Плавающий хлам",
                ["Prop.default"] = "Придорожный лом",
                ["LootProtected"] = "Этот тайник закреплён за другим игроком (осталось {0} с).",
                ["CacheOpened"] = "Тайник вскрыт — нажмите E, чтобы забрать добычу."
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            string fmt = lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
            return args == null || args.Length == 0 ? fmt : string.Format(CultureInfo.InvariantCulture, fmt, args);
        }

        private string GetPropLabel(BasePlayer player, string shortName)
        {
            if (!string.IsNullOrEmpty(shortName))
            {
                if (shortName.StartsWith("junkpile_water", StringComparison.OrdinalIgnoreCase))
                    return Msg(player, "Prop.water");
                string key = "Prop." + shortName.ToLowerInvariant();
                string label = Msg(player, key);
                if (!string.IsNullOrEmpty(label) && label != key) return label;
            }
            return Msg(player, "Prop.default");
        }

        #endregion

        #region Lifecycle

        private void OnServerInitialized()
        {
            GameObject prefab = GameManager.server.FindPrefab(settings.CachePrefab);
            cachePrefabReady = prefab != null
                && (prefab.GetComponent<LootContainer>() != null || prefab.GetComponent<DroppedItemContainer>() != null);
            if (!cachePrefabReady)
            {
                PrintWarning($"CachePrefab not found or not a LootContainer/DroppedItemContainer: {settings.CachePrefab}");
            }

            maintenanceTimer = timer.Every(1f, TickMaintenance);
            ready = true;
            Puts($"JunkSalvage v1.0.0 ready: enabled={settings.Enabled}, cachePrefabReady={cachePrefabReady}, prefab={settings.CachePrefab}, smallHp={settings.SmallPileHealth}, vehicleHp={settings.VehiclePileHealth}");
        }

        private void OnNewSave(string filename)
        {
            CleanupAllRuntime();
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            activeHuds.Remove(player.userID);
            noticeCooldown.Remove(player.userID);
            CuiHelper.DestroyUi(player, HudUi);
        }

        private void Unload()
        {
            ready = false;
            maintenanceTimer?.Destroy();
            maintenanceTimer = null;
            CleanupAllRuntime();
        }

        private void CleanupAllRuntime()
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null) CuiHelper.DestroyUi(p, HudUi);
            }
            activeHuds.Clear();
            noticeCooldown.Clear();

            foreach (ActiveCache cache in new List<ActiveCache>(activeCaches.Values))
            {
                if (cache.Entity != null && !cache.Entity.IsDestroyed)
                {
                    cache.Entity.Kill();
                }
            }
            activeCaches.Clear();
            damagedPiles.Clear();
            openedPiles.Clear();
        }

        private void TickMaintenance()
        {
            if (activeHuds.Count == 0 && activeCaches.Count == 0 && damagedPiles.Count == 0) return;

            float now = Time.realtimeSinceStartup;

            if (activeHuds.Count > 0)
            {
                var expiredHuds = new List<ulong>();
                foreach (KeyValuePair<ulong, HudState> kv in activeHuds)
                {
                    if (now >= kv.Value.ExpiresAt) expiredHuds.Add(kv.Key);
                }
                for (int i = 0; i < expiredHuds.Count; i++)
                {
                    ulong uid = expiredHuds[i];
                    activeHuds.Remove(uid);
                    BasePlayer p = BasePlayer.FindByID(uid);
                    if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, HudUi);
                }
            }

            if (activeCaches.Count > 0)
            {
                var expiredCaches = new List<ActiveCache>();
                foreach (ActiveCache cache in activeCaches.Values)
                {
                    if (cache.Entity == null || cache.Entity.IsDestroyed)
                    {
                        expiredCaches.Add(cache);
                        continue;
                    }
                    if (now >= cache.ExpiresAt)
                    {
                        if (cache.Entity.IsOpen() && now < cache.ExpiresAt + 120f)
                        {
                            if (cache.Entity is DroppedItemContainer openBag)
                            {
                                openBag.ResetRemovalTime(Mathf.Min(15f, (cache.ExpiresAt + 120f) - now + 1f));
                            }
                            continue;
                        }
                        expiredCaches.Add(cache);
                    }
                }
                for (int i = 0; i < expiredCaches.Count; i++)
                {
                    ActiveCache cache = expiredCaches[i];
                    activeCaches.Remove(cache.CrateNetId);
                    if (cache.Entity != null && !cache.Entity.IsDestroyed)
                    {
                        cache.Entity.Kill();
                    }
                }
            }

            // Prune stale partially-damaged entries whose JunkPile already despawned or went cold for 10 min.
            if (damagedPiles.Count > 0)
            {
                var stale = new List<ulong>();
                foreach (KeyValuePair<ulong, PileState> kv in damagedPiles)
                {
                    if (now - kv.Value.LastHitAt > 600f) stale.Add(kv.Key);
                }
                for (int i = 0; i < stale.Count; i++) damagedPiles.Remove(stale[i]);
            }
        }

        #endregion

        #region Core Event-Driven Salvage (Zero Polling, O(1) Fast Exit)

        private void OnPlayerAttack(BasePlayer attacker, HitInfo info)
        {
            if (!ready || !settings.Enabled || !cachePrefabReady) return;
            if (attacker == null || attacker.IsNpc || !attacker.IsConnected || attacker.IsDead()) return;
            if (!(info?.HitEntity is JunkPile jp) || jp.IsDestroyed || jp.net == null) return;

            string shortName = jp.ShortPrefabName ?? string.Empty;
            if (!IsEligibleJunkPile(shortName)) return;

            ulong pileId = jp.net.ID.Value;
            if (openedPiles.Contains(pileId)) return;

            bool isMelee = info.Weapon is BaseMelee;
            bool isProjectile = info.Weapon is BaseProjectile;
            if (!isMelee && !isProjectile) return;

            Vector3 hitPos = info.HitPositionWorld != Vector3.zero ? info.HitPositionWorld : jp.transform.position + Vector3.up * 0.8f;
            float maxDist = isMelee ? settings.MaxMeleeDistance : settings.MaxRangedDistance;
            if ((attacker.eyes.position - hitPos).sqrMagnitude > maxDist * maxDist) return;

            float raw = info.damageTypes != null ? info.damageTypes.Total() : 0f;
            float damage = isMelee
                ? Math.Max(settings.MinMeleeDamage, raw) * settings.MeleeDamageMultiplier
                : raw * settings.RangedDamageMultiplier;
            damage = Mathf.Clamp(damage, settings.MinHitDamage, settings.MaxHitDamage);

            float now = Time.realtimeSinceStartup;
            if (!damagedPiles.TryGetValue(pileId, out PileState state))
            {
                float maxHp = VehiclePileNames.Contains(shortName) ? settings.VehiclePileHealth : settings.SmallPileHealth;
                state = new PileState
                {
                    PileId = pileId,
                    ShortName = shortName,
                    Health = maxHp,
                    MaxHealth = maxHp,
                    LastHitAt = now
                };
                damagedPiles[pileId] = state;
            }

            state.Health = Mathf.Max(0f, state.Health - damage);
            state.LastHitAt = now;

            Vector3 hitNormal = info.HitNormalWorld != Vector3.zero ? info.HitNormalWorld : Vector3.up;
            if (!string.IsNullOrEmpty(settings.HitEffectPrefab))
            {
                Effect.server.Run(settings.HitEffectPrefab, hitPos, hitNormal);
            }

            if (state.Health > 0f)
            {
                ShowHealthHud(attacker, state, now);
                return;
            }

            // Cracked open!
            damagedPiles.Remove(pileId);
            openedPiles.Add(pileId);
            ClearHudsForPile(pileId);

            if (!string.IsNullOrEmpty(settings.BreakEffectPrefab))
            {
                Effect.server.Run(settings.BreakEffectPrefab, hitPos, Vector3.up);
            }

            SpawnSalvageCache(attacker, jp, hitPos);
        }

        private bool IsEligibleJunkPile(string shortName)
        {
            if (string.IsNullOrEmpty(shortName)) return false;
            if (!shortName.StartsWith("junkpile_", StringComparison.OrdinalIgnoreCase)) return false;
            if (!settings.IncludeWaterJunkPiles && shortName.StartsWith("junkpile_water", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
        }

        private void SpawnSalvageCache(BasePlayer attacker, JunkPile jp, Vector3 hitPos)
        {
            Vector3 toPlayer = attacker.eyes.position - hitPos;
            toPlayer.y = 0f;
            Vector3 pullDir = toPlayer.sqrMagnitude > 0.001f ? toPlayer.normalized : Vector3.zero;
            Vector3 spawnPos = hitPos + pullDir * settings.PullTowardPlayerMeters + Vector3.up * settings.CacheVerticalOffset;

            // Clamp so the container never spawns below terrain or base ground level.
            float minY = Math.Max(TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(spawnPos) + 0.05f : spawnPos.y,
                jp.transform.position.y - 0.1f);
            if (spawnPos.y < minY) spawnPos.y = minY;

            Quaternion spawnRot = pullDir.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(pullDir, Vector3.up)
                : Quaternion.identity;

            BaseEntity entity = GameManager.server.CreateEntity(settings.CachePrefab, spawnPos, spawnRot);
            if (entity == null)
            {
                PrintWarning("Failed to spawn JunkSalvage cache entity: " + settings.CachePrefab);
                return;
            }

            if (entity is DroppedItemContainer bag)
            {
                bag.OwnerID = 0;
                bag.enableSaving = false;
                bag.playerName = GetPropLabel(attacker, jp.ShortPrefabName);
                bag.Spawn();

                if (bag.inventory == null)
                {
                    bag.inventory = new ItemContainer();
                    bag.inventory.ServerInitialize(null, 12);
                    bag.inventory.GiveUID();
                }
                else if (bag.inventory.capacity < 12)
                {
                    bag.inventory.capacity = 12;
                }

                PopulateSalvageLoot(bag.inventory);
                bag.inventory.SetFlag(ItemContainer.Flag.NoItemInput, true);
                bag.ResetRemovalTime(settings.CacheDespawnSeconds);
                bag.SendNetworkUpdate();
            }
            else if (entity is LootContainer crate)
            {
                crate.OwnerID = 0;
                crate.enableSaving = false;
                crate.initialLootSpawn = false;
                crate.minSecondsBetweenRefresh = 0f;
                crate.maxSecondsBetweenRefresh = 0f;
                crate.destroyOnEmpty = true;
                crate.isLootable = true;
                crate.Spawn();

                PopulateSalvageLoot(crate.inventory);
                crate.inventory?.SetFlag(ItemContainer.Flag.NoItemInput, true);
            }
            else
            {
                entity.Kill();
                PrintWarning("Unsupported CachePrefab type: " + entity.GetType().Name);
                return;
            }

            float now = Time.realtimeSinceStartup;
            ulong entityId = entity.net.ID.Value;
            activeCaches[entityId] = new ActiveCache
            {
                CrateNetId = entityId,
                PileId = jp.net.ID.Value,
                Entity = entity,
                OwnerId = attacker.userID,
                ProtectUntil = now + settings.OwnerProtectSeconds,
                ExpiresAt = now + settings.CacheDespawnSeconds
            };
            totalOpened++;

            if (settings.ShowOpenedNotice)
            {
                SendReply(attacker, Msg(attacker, "CacheOpened"));
            }
        }

        private void PopulateSalvageLoot(ItemContainer inv)
        {
            if (inv == null) return;
            for (int i = inv.itemList.Count - 1; i >= 0; i--)
            {
                Item existing = inv.itemList[i];
                if (existing == null) continue;
                existing.RemoveFromContainer();
                existing.Remove();
            }

            int scrapAmt = UnityEngine.Random.Range(settings.ScrapMin, settings.ScrapMax + 1);
            if (scrapAmt > 0)
            {
                InsertLootItem(inv, "scrap", scrapAmt);
            }

            int rolls = UnityEngine.Random.Range(settings.ComponentRollsMin, settings.ComponentRollsMax + 1);
            if (rolls > 0 && settings.ComponentPool.Count > 0)
            {
                var available = new List<LootEntry>(settings.ComponentPool.Count);
                for (int i = 0; i < settings.ComponentPool.Count; i++)
                {
                    LootEntry e = settings.ComponentPool[i];
                    if (e != null && !string.IsNullOrWhiteSpace(e.Shortname) && e.Weight > 0 && e.MaxAmount > 0)
                    {
                        available.Add(e);
                    }
                }

                for (int r = 0; r < rolls && available.Count > 0; r++)
                {
                    LootEntry picked = PickWeighted(available);
                    if (picked == null) break;

                    int minAmt = Math.Max(1, picked.MinAmount);
                    int maxAmt = Math.Max(minAmt, picked.MaxAmount);
                    int amt = UnityEngine.Random.Range(minAmt, maxAmt + 1);
                    InsertLootItem(inv, picked.Shortname, amt);

                    if (!settings.AllowDuplicateComponents)
                    {
                        available.Remove(picked);
                    }
                }
            }

            inv.MarkDirty();
        }

        private static LootEntry PickWeighted(List<LootEntry> entries)
        {
            int totalWeight = 0;
            for (int i = 0; i < entries.Count; i++) totalWeight += entries[i].Weight;
            if (totalWeight <= 0) return null;

            int roll = UnityEngine.Random.Range(0, totalWeight);
            int acc = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                acc += entries[i].Weight;
                if (roll < acc) return entries[i];
            }
            return entries[entries.Count - 1];
        }

        private static void InsertLootItem(ItemContainer inv, string shortname, int amount)
        {
            Item item = ItemManager.CreateByName(shortname, amount);
            if (item == null) return;
            if (inv.itemList.Count >= inv.capacity && inv.capacity < 36) inv.capacity++;
            if (!item.MoveToContainer(inv, -1, false))
            {
                item.Remove();
            }
        }

        #endregion

        #region Protection & Entity Cleanup Hooks (O(1) Fast Exit)

        private object CanLootEntity(BasePlayer player, StorageContainer container)
        {
            return CheckCacheLoot(player, container);
        }

        private object CanLootEntity(BasePlayer player, DroppedItemContainer container)
        {
            return CheckCacheLoot(player, container);
        }

        private object CheckCacheLoot(BasePlayer player, BaseEntity entity)
        {
            if (activeCaches.Count == 0 || player == null || entity?.net == null) return null;
            if (!activeCaches.TryGetValue(entity.net.ID.Value, out ActiveCache cache)) return null;

            float remaining = cache.ProtectUntil - Time.realtimeSinceStartup;
            if (remaining <= 0f || IsOwnerOrTeammate(player.userID, cache.OwnerId)) return null;

            NotifyRateLimited(player, Msg(player, "LootProtected", Mathf.CeilToInt(remaining)));
            return false;
        }

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (activeCaches.Count == 0 || entity?.net == null) return null;
            if (!activeCaches.ContainsKey(entity.net.ID.Value)) return null;

            if (info != null)
            {
                info.damageTypes.Clear();
                info.DidHit = false;
                info.DoHitEffects = false;
            }
            return true;
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (activeCaches.Count == 0 && damagedPiles.Count == 0 && openedPiles.Count == 0) return;
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            if (activeCaches.Remove(id)) return;
            if (damagedPiles.Remove(id)) ClearHudsForPile(id);
            openedPiles.Remove(id);
        }

        private static bool IsOwnerOrTeammate(ulong playerId, ulong ownerId)
        {
            if (playerId == ownerId) return true;
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            return team?.members != null && team.members.Contains(playerId);
        }

        private void NotifyRateLimited(BasePlayer player, string text)
        {
            float now = Time.realtimeSinceStartup;
            if (noticeCooldown.TryGetValue(player.userID, out float last) && now - last < 2.5f) return;
            noticeCooldown[player.userID] = now;
            SendReply(player, text);
        }

        #endregion

        #region Minimal Vanilla-Style White Health Bar CUI

        private void ShowHealthHud(BasePlayer player, PileState state, float now)
        {
            activeHuds[player.userID] = new HudState
            {
                PileId = state.PileId,
                ExpiresAt = now + settings.HudHideDelaySeconds
            };

            float ratio = state.MaxHealth > 0f ? Mathf.Clamp01(state.Health / state.MaxHealth) : 0f;
            int hpInt = Mathf.CeilToInt(state.Health);
            int maxInt = Mathf.CeilToInt(state.MaxHealth);
            string title = GetPropLabel(player, state.ShortName);

            var ui = new CuiElementContainer();
            // Gruvbox After Dark compact progress bar above crosshair
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.314 0.286 0.271 1" },
                RectTransform = { AnchorMin = "0.5 0.56", AnchorMax = "0.5 0.56", OffsetMin = "-92 -15", OffsetMax = "92 15" }
            }, "Hud", HudUi);

            string body = HudUi + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.090 0.094 0.098 0.92" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, HudUi, body);

            ui.Add(new CuiLabel
            {
                Text = { Text = $"{title}  {hpInt}/{maxInt}", FontSize = 11, Align = TextAnchor.MiddleCenter, Color = "0.922 0.859 0.698 1" },
                RectTransform = { AnchorMin = "0 0.42", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "-4 0" }
            }, body);

            // Track
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.157 0.157 0.157 1" },
                RectTransform = { AnchorMin = "0.04 0.14", AnchorMax = "0.96 0.38" }
            }, body, HudUi + ".Track");

            // Gruvbox gold progress fill
            if (ratio > 0.001f)
            {
                ui.Add(new CuiPanel
                {
                    Image = { Color = "0.980 0.741 0.184 1" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = $"{ratio:F4} 1" }
                }, HudUi + ".Track");
            }

            CuiHelper.DestroyUi(player, HudUi);
            CuiHelper.AddUi(player, ui);
        }

        private void ClearHudsForPile(ulong pileId)
        {
            if (activeHuds.Count == 0) return;
            var toRemove = new List<ulong>();
            foreach (KeyValuePair<ulong, HudState> kv in activeHuds)
            {
                if (kv.Value.PileId == pileId) toRemove.Add(kv.Key);
            }
            for (int i = 0; i < toRemove.Count; i++)
            {
                ulong uid = toRemove[i];
                activeHuds.Remove(uid);
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, HudUi);
            }
        }

        #endregion

        #region Admin Commands

        [ConsoleCommand("junksalvage.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            var summary = new
            {
                ready,
                enabled = settings?.Enabled ?? false,
                cachePrefabReady,
                includeWater = settings?.IncludeWaterJunkPiles ?? false,
                smallHp = settings?.SmallPileHealth ?? 0f,
                vehicleHp = settings?.VehiclePileHealth ?? 0f,
                scrapRange = $"{settings?.ScrapMin}-{settings?.ScrapMax}",
                componentRolls = $"{settings?.ComponentRollsMin}-{settings?.ComponentRollsMax}",
                componentPoolCount = settings?.ComponentPool?.Count ?? 0,
                damagedPiles = damagedPiles.Count,
                openedPiles = openedPiles.Count,
                activeCaches = activeCaches.Count,
                activeHuds = activeHuds.Count,
                totalOpened
            };
            arg.ReplyWith(JsonConvert.SerializeObject(summary));
        }

        #endregion
    }
}
