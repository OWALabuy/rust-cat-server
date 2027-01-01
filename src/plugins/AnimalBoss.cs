// AnimalBoss — Persistent ranged-friendly roaming animal boss ("小老虎") with
// EventCore territory/backpack protection, zero-heal HP persistence, 4 telegraphed
// flame skills (Breath, Charge, Anti-Cheese Lava Fireball, <35% Enrage Heatwave),
// and distinct ZaoPills / OilRigWaves / M249Forge loot table.

using System;
using System.Collections.Generic;
using System.Globalization;
using Facepunch;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using Rust.Ai.Gen2;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("AnimalBoss", "OWALabuy", "1.2.2")]
    [Description("Persistent roaming tiger boss (小老虎) with NavMesh-native skills, anti-flee/anti-warp AI, always-on flame beacon, and EventCore protection.")]
    public sealed class AnimalBoss : RustPlugin
    {
        #region Constants & Plugin References

        private const string EventTag = "AnimalBoss";
        private const string DataFileName = "AnimalBoss";
        private const string HudName = "AnimalBoss.Hud";
        private const string AdminPerm = "animalboss.admin";

        private const string TigerPrefab = "assets/rust.ai/agents/tiger/tiger.prefab";
        private const string LootBagPrefab = "assets/prefabs/misc/item drop/item_drop_backpack.prefab";
        private const string FirePatchPrefab = "assets/bundled/prefabs/fireball_small_molotov.prefab";
        private const string FxFireExplosion = "assets/bundled/prefabs/fx/fire_explosion.prefab";
        private const string FxGasExplosion = "assets/bundled/prefabs/fx/gas_explosion_small.prefab";
        private const string FxFlameAura = "assets/content/effects/fire/fire arrow flame.prefab";

        [PluginReference] private Plugin EventCore;
        [PluginReference] private Plugin ZaoPills;
        [PluginReference] private Plugin OilRigWaves;
        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin RoamingBoss;
        [PluginReference] private Plugin CatRaidMe;

        #endregion

        #region Config & Persistence Models

        private sealed class WeaponDropEntry
        {
            public string Shortname = "lmg.m249";
            public int Weight = 40;
        }

        private sealed class TerritoryConfig
        {
            public float PatrolRadius = 22f;
            public float CombatRadius = 90f;
            public float DeaggroSeconds = 6f;
            public float ClaimReleaseSeconds = 300f;
            public float MinRespawnMinutes = 30f;
            public float MaxRespawnMinutes = 45f;
            public float MinElevation = 22f;
            public float MaxSlope = 32f;
            public float MinBuildingDistance = 100f;
            public float MinMonumentDistance = 140f;
            public float MinOtherBossDistance = 400f;
            public float MarkerRadius = 0.25f;
            public string MarkerColorHex = "#FF6F00";
            public string MarkerOutlineHex = "#000000";
            public float MarkerAlpha = 0.72f;
        }

        private sealed class SkillConfig
        {
            public float BasicBiteDamage = 55f;
            public float PounceCooldown = 4.0f;
            public float GlobalSkillGap = 5.5f;

            // 1. Flame Breath (cone)
            public float BreathCooldown = 16f;
            public float BreathTriggerRange = 10f;
            public float BreathWindup = 1.5f;
            public float BreathDuration = 2.0f;
            public float BreathRange = 9.5f;
            public float BreathHalfAngleDeg = 55f;
            public float BreathTickDamage = 45f;

            // 2. Blazing Charge (dash + fire patches)
            public float ChargeCooldown = 20f;
            public float ChargeMinRange = 6f;
            public float ChargeMaxRange = 22f;
            public float ChargeWindup = 1.2f;
            public float ChargeDistance = 14f;
            public float ChargeHitRadius = 3.2f;
            public float ChargeImpactDamage = 95f;

            // 3. Anti-Cheese Lava Fireball (elevated or ranged target)
            public float FireballCooldown = 12f;
            public float FireballMinRange = 14f;
            public float FireballElevationDiff = 2.2f;
            public float FireballWindup = 1.2f;
            public float FireballRadius = 4.5f;
            public float FireballDamage = 110f;

            // Fire patch burn & <35% Enrage Heatwave
            public float FirePatchDuration = 4.0f;
            public float FirePatchRadius = 3.0f;
            public float FirePatchDps = 25f;

            public float EnrageHpRatio = 0.35f;
            public float EnrageCooldownScale = 0.75f;
            public float HeatwaveRadius = 9.0f;
            public float HeatwaveDamage = 85f;
        }

        private sealed class LootConfig
        {
            public float BackpackProtectSeconds = 1800f;
            public string CatalystZaoId = "neural_catalyst";
            public int CatalystAmount = 4;
            public string HeartZaoId = "strong_heart";
            public int HeartAmount = 4;
            public string GuaranteedHeartRescueZaoId = "heart_rescue.q4";
            public int GuaranteedHeartRescueAmount = 2;
            public string GuaranteedProzacZaoId = "prozac.q4";
            public int GuaranteedProzacAmount = 1;
            public int GuaranteedM249Amount = 1;
            public double TeamCatCoins = 600.0;
            public string ExperienceEventKey = "animal_boss_tiger";
            public int FallbackXpPerPlayer = 800;
            public int C4Min = 6;
            public int C4Max = 10;
            public int RocketMin = 8;
            public int RocketMax = 14;
            public int HqmMin = 150;
            public int HqmMax = 250;
            public int ScrapMin = 500;
            public int ScrapMax = 800;
            public float OilCardChance = 1.0f;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> OilCardTiers = new List<string> { "hard", "elite" };
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<WeaponDropEntry> GuaranteedWeapons = new List<WeaponDropEntry>
            {
                new WeaponDropEntry { Shortname = "lmg.m249", Weight = 35 },
                new WeaponDropEntry { Shortname = "rifle.l96", Weight = 25 },
                new WeaponDropEntry { Shortname = "rifle.m16a2", Weight = 20 },
                new WeaponDropEntry { Shortname = "minigun", Weight = 20 }
            };
        }

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public string BossNameZh = "小老虎";
            public string BossNameEn = "Little Tiger";
            public string BossNameRu = "Тигрёнок";
            public float MaxHealth = 250000f;
            public bool AllowExplosives = true;
            public TerritoryConfig Territory = new TerritoryConfig();
            public SkillConfig Skills = new SkillConfig();
            public LootConfig Loot = new LootConfig();
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public bool HasTerritory;
            public float HomeX;
            public float HomeY;
            public float HomeZ;
            public bool BossAlive;
            public float SavedHealth;
            public bool Enraged;
            public long RespawnAtUnix;
            public Dictionary<ulong, float> DamageByPlayer = new Dictionary<ulong, float>();
        }

        private sealed class FireHazard
        {
            public Vector3 Position;
            public float ExpiresAt;
            public FireBall Visual;
        }

        #endregion

        #region Runtime State

        private PluginConfig settings;
        private StoreData data;
        private bool dirty;
        private bool dataLoadFailed;
        private bool ready;
        private bool isTestSpawn;

        private struct HudRenderState : IEquatable<HudRenderState>
        {
            public int HpDisplay;
            public bool Enraged;
            public string SkillState;
            public string Lang;

            public bool Equals(HudRenderState other)
            {
                return HpDisplay == other.HpDisplay
                    && Enraged == other.Enraged
                    && string.Equals(SkillState, other.SkillState, StringComparison.Ordinal)
                    && string.Equals(Lang, other.Lang, StringComparison.Ordinal);
            }
        }

        private Tiger bossEntity;
        private TigerFSM bossFsm;
        private RustNavMeshAgent bossAgent;
        private Vector3 territoryPos;
        private float nextReturnMoveAt;
        private float trackedHp;
        private bool enraged;
        private bool inCombat;
        private bool applyingSkillDamage;

        private ulong claimOwner;
        private readonly HashSet<ulong> claimMembers = new HashSet<ulong>();
        private float lastCombatAt;
        private ulong pendingAttackerId;
        private float pendingHpBefore;

        private string markerId;
        private Vector3 lastMarkerPos;
        private string lastMarkerLabel;
        private float nextMarkerUpdate;
        private float nextHudUpdate;
        private readonly HashSet<ulong> hudViewers = new HashSet<ulong>();
        private readonly Dictionary<ulong, HudRenderState> lastHudStates = new Dictionary<ulong, HudRenderState>();
        private readonly Dictionary<ulong, float> rejectNoticeAt = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> testDamageByPlayer = new Dictionary<ulong, float>();
        private readonly List<Vector3> cachedMonumentPositions = new List<Vector3>();

        // Skill timers & active telegraph state
        private float nextAnySkillAt;
        private float nextBreathAt;
        private float nextChargeAt;
        private float nextFireballAt;
        private float nextAuraFxAt;
        private float lastPounceAt;
        private float lastRetreatNoticeAt;

        private string castingSkill; // "breath" | "charge" | "fireball" | null
        private float castFinishAt;
        private Vector3 lockedDir;
        private Vector3 lockedPoint;

        // Smooth segmented charge state (zero instant teleport)
        private Timer chargeStepTimer;
        private int chargeStepIndex;
        private Vector3 chargeDir;
        private readonly HashSet<ulong> chargeHitPlayers = new HashSet<ulong>();

        // Active Flame Breath ticks
        private float breathActiveUntil;
        private float nextBreathTickAt;
        private Vector3 breathDir;

        // Active burning ground hazards
        private readonly List<FireHazard> activeHazards = new List<FireHazard>();
        private float nextHazardDamageTickAt;

        private Timer aiTimer;
        private Timer saveTimer;

        #endregion

        #region Config & Localization

        protected override void LoadDefaultConfig()
        {
            settings = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            bool shouldSave = true;
            try
            {
                settings = Config.ReadObject<PluginConfig>();
                if (settings == null)
                {
                    PrintWarning("AnimalBoss config empty or invalid; using defaults in memory without overwriting file.");
                    settings = new PluginConfig();
                    shouldSave = false;
                }
            }
            catch (Exception ex)
            {
                PrintWarning("AnimalBoss config invalid; using defaults in memory without overwriting file: " + ex.Message);
                settings = new PluginConfig();
                shouldSave = false;
            }
            SanitizeConfig();
            if (shouldSave) SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void SanitizeConfig()
        {
            if (settings.Territory == null) settings.Territory = new TerritoryConfig();
            if (settings.Skills == null) settings.Skills = new SkillConfig();
            if (settings.Loot == null) settings.Loot = new LootConfig();
            settings.MaxHealth = Mathf.Clamp(settings.MaxHealth, 1000f, 5000000f);
            settings.Territory.MinRespawnMinutes = Mathf.Clamp(settings.Territory.MinRespawnMinutes, 1f, 360f);
            settings.Territory.MaxRespawnMinutes = Mathf.Clamp(settings.Territory.MaxRespawnMinutes, settings.Territory.MinRespawnMinutes, 720f);
            settings.Territory.PatrolRadius = Mathf.Clamp(settings.Territory.PatrolRadius, 10f, 80f);
            settings.Territory.CombatRadius = Mathf.Clamp(settings.Territory.CombatRadius, settings.Territory.PatrolRadius + 15f, 180f);
            settings.Skills.EnrageHpRatio = Mathf.Clamp(settings.Skills.EnrageHpRatio, 0.05f, 0.85f);
            settings.Skills.EnrageCooldownScale = Mathf.Clamp(settings.Skills.EnrageCooldownScale, 0.35f, 1f);
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Spawned"] = "[{0}] ({1} HP) is prowling the highlands ({2})! Guns, explosives, and melee all work—watch out for fire!",
                ["Defeated"] = "[{0}] has been defeated by {1}! Protected loot bag dropped on site; next spawn in {2} min.",
                ["Claimed"] = "[{0}] territory claimed by {1}.",
                ["ClaimReleased"] = "[{0}] territory is open again.",
                ["ClaimedByOther"] = "[{0}] is currently claimed by another team.",
                ["TurretBlocked"] = "[{0}] is immune to turrets and traps—fight it yourself!",
                ["Enrage"] = "[{0}] has gone ENRAGED (<35% HP)! Charges now unleash a molten heatwave!",
                ["SkillBreath"] = "[{0}] inhales fiercely—FLAME BREATH incoming! Sidestep!",
                ["SkillCharge"] = "[{0}] crouches low—BLAZING CHARGE incoming! Move sideways!",
                ["SkillFireball"] = "[{0}] locks onto your position—LAVA FIREBALL incoming! Keep moving!",
                ["Retreat"] = "[{0}] couldn't reach its target and leaped back to its lair!",
                ["CoinAward"] = "[{0}] Defeat reward: +{1} Cat Coins ({2}% damage share).",
                ["HudSubtitle"] = "Guns / Explosives / Melee · Watch For Fire",
                ["HudSubtitleEnrage"] = "ENRAGED · Faster Skills & Heatwave",
                ["HudCastBreath"] = "FLAME BREATH — SIDESTEP!",
                ["HudCastCharge"] = "BLAZING CHARGE — DODGE!",
                ["HudCastFireball"] = "LAVA FIREBALL — MOVE!"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Spawned"] = "【{0}】（{1} 血）已现身山地领地（{2}）！枪械、爆炸物与近战均可攻击，小心喷火与火球！",
                ["Defeated"] = "【{0}】已被 {1} 击杀！专属战利品包已掉落保护，约 {2} 分钟后刷新下一只。",
                ["Claimed"] = "【{0}】当前归属 {1} 挑战中。",
                ["ClaimReleased"] = "【{0}】已脱离归属，其他玩家可前往挑战。",
                ["ClaimedByOther"] = "【{0}】当前已由其他队伍认领，请勿干扰。",
                ["TurretBlocked"] = "【{0}】免疫炮塔与陷阱伤害，请亲自迎战！",
                ["Enrage"] = "【{0}】血量跌破 35%，彻底红温狂暴！冲锋附带熔岩热浪，技能频率加快！",
                ["SkillBreath"] = "【{0}】深吸一口气——火焰吐息即将喷出，快侧身躲开！",
                ["SkillCharge"] = "【{0}】压低身子——烈焰冲锋即将发动，横向闪避！",
                ["SkillFireball"] = "【{0}】盯紧了你的站位——熔岩火球即将砸落，快移动换位！",
                ["Retreat"] = "【{0}】够不到目标，纵身跳回了巢穴！",
                ["CoinAward"] = "【{0}】击杀奖励：+{1} 猫币（伤害占比 {2}%）。",
                ["HudSubtitle"] = "远程 / 爆炸 / 近战全开放 · 留神火焰技能",
                ["HudSubtitleEnrage"] = "狂暴阶段 · 技能加速 · 冲锋接热浪",
                ["HudCastBreath"] = "⚠ 火焰吐息预警！快侧身躲开！",
                ["HudCastCharge"] = "⚠ 烈焰冲锋预警！横向闪避！",
                ["HudCastFireball"] = "⚠ 熔岩火球锁定！快移动换位！"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Spawned"] = "[{0}] ({1} HP) вышел на охоту в горах ({2})! Огнестрел, взрывчатка и ближний бой работают — берегитесь огня!",
                ["Defeated"] = "[{0}] повержен игроком {1}! Защищённый лут на месте; следующее появление через {2} мин.",
                ["Claimed"] = "Территория [{0}] занята игроком {1}.",
                ["ClaimReleased"] = "Территория [{0}] снова открыта для боя.",
                ["ClaimedByOther"] = "[{0}] уже занят другой командой.",
                ["TurretBlocked"] = "[{0}] не получает урона от турелей и ловушек — сражайтесь сами!",
                ["Enrage"] = "[{0}] впал в ЯРОСТЬ (<35% HP)! Рывки вызывают огненную волну!",
                ["SkillBreath"] = "[{0}] набирает воздух — ОГНЕННОЕ ДЫХАНИЕ! Уйдите с линии!",
                ["SkillCharge"] = "[{0}] прижался к земле — ОГНЕННЫЙ РЫВОК! Уклоняйтесь в сторону!",
                ["SkillFireball"] = "[{0}] прицелился — ЛАВОВЫЙ ШАР! Не стойте на месте!",
                ["Retreat"] = "[{0}] не смог добраться до цели и вернулся в логово!",
                ["CoinAward"] = "[{0}] Награда: +{1} монет (вклад {2}%).",
                ["HudSubtitle"] = "Оружие / Взрывчатка / Ближний бой · Берегитесь огня",
                ["HudSubtitleEnrage"] = "ЯРОСТЬ · Ускоренные навыки и волна жара",
                ["HudCastBreath"] = "ОГНЕННОЕ ДЫХАНИЕ — В СТОРОНУ!",
                ["HudCastCharge"] = "ОГНЕННЫЙ РЫВОК — УКЛОНЯЙТЕСЬ!",
                ["HudCastFireball"] = "ЛАВОВЫЙ ШАР — ДВИГАЙТЕСЬ!"
            }, this, "ru");
        }

        private string PlayerLang(BasePlayer player)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            return "en";
        }

        private string L(BasePlayer player, string key, params object[] args)
        {
            string tpl = lang.GetMessageByLanguage(key, this, PlayerLang(player));
            return args == null || args.Length == 0 ? tpl : string.Format(CultureInfo.InvariantCulture, tpl, args);
        }

        private string BossDisplayName(BasePlayer player)
        {
            string l = PlayerLang(player);
            if (l == "zh-CN") return settings.BossNameZh;
            if (l == "ru") return settings.BossNameRu;
            return settings.BossNameEn;
        }

        private string BossEntityDisplayName() => $"{settings.BossNameZh} / {settings.BossNameEn}";

        private void Tell(BasePlayer player, string key, params object[] args)
        {
            if (player == null || !player.IsConnected) return;
            player.ChatMessage(L(player, key, args));
        }

        private void Broadcast(string key, Func<BasePlayer, object[]> argsFactory)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected) continue;
                p.ChatMessage(L(p, key, argsFactory(p)));
            }
        }

        private void TellNearby(string key, Func<BasePlayer, object[]> argsFactory)
        {
            float rSq = (settings.Territory.CombatRadius + 20f) * (settings.Territory.CombatRadius + 20f);
            Vector3 center = bossEntity != null && !bossEntity.IsDestroyed ? bossEntity.transform.position : territoryPos;
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected) continue;
                if ((p.transform.position - center).sqrMagnitude <= rSq)
                    p.ChatMessage(L(p, key, argsFactory(p)));
            }
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            permission.RegisterPermission(AdminPerm, this);
        }

        private void OnServerInitialized()
        {
            CacheMonumentPositions();
            LoadData();
            ReconcileWipeData();
            ready = true;

            if (settings.Enabled)
            {
                if (data.BossAlive || data.RespawnAtUnix <= NowUnix())
                {
                    EnsureBossSpawned(forceNewSite: !data.HasTerritory, silent: data.BossAlive);
                }
                else
                {
                    long remMin = Math.Max(1L, (data.RespawnAtUnix - NowUnix()) / 60L);
                    Puts($"{settings.BossNameZh} is resting; next auto-spawn in ~{remMin}m.");
                }
            }

            aiTimer = timer.Every(0.25f, TickBoss);
            saveTimer = timer.Every(60f, () => { if (dirty) SaveData(); });
        }

        private void OnNewSave(string filename)
        {
            CleanupLiveEntities(keepPersistence: false);
            if (dataLoadFailed) return;
            ResetStoreData();
            SaveData();
        }

        private void OnServerSave()
        {
            SyncLiveHpToData();
            if (dirty) SaveData();
        }

        private void Unload()
        {
            ready = false;
            aiTimer?.Destroy();
            aiTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;
            StopChargeDash();

            try
            {
                SyncLiveHpToData();
                SaveData();
            }
            catch (Exception ex)
            {
                PrintError("Failed saving AnimalBoss state during Unload: " + ex.Message);
            }
            finally
            {
                CleanupLiveEntities(keepPersistence: true);
                DestroyAllHuds();
                ClearHazards();
            }
        }

        private void LoadData()
        {
            dataLoadFailed = false;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(DataFileName))
            {
                try
                {
                    StoreData loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(DataFileName);
                    if (loaded == null)
                    {
                        dataLoadFailed = true;
                        PrintError("AnimalBoss data file exists but deserialized to null; write-back locked to protect original save.");
                        data = new StoreData();
                    }
                    else
                    {
                        data = loaded;
                    }
                }
                catch (Exception ex)
                {
                    dataLoadFailed = true;
                    PrintError("Failed reading existing AnimalBoss data; write-back locked to protect original save: " + ex.Message);
                    data = new StoreData();
                }
            }
            else
            {
                data = new StoreData();
            }
            if (data.DamageByPlayer == null)
                data.DamageByPlayer = new Dictionary<ulong, float>();
        }

        private void SaveData()
        {
            if (dataLoadFailed || data == null) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(DataFileName, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed saving AnimalBoss data: " + ex.Message);
            }
        }

        private void ReconcileWipeData()
        {
            if (dataLoadFailed || data == null) return;
            string wipeId = SaveRestore.WipeId ?? string.Empty;
            if (data.WipeId != wipeId || data.Seed != World.Seed || data.WorldSize != World.Size)
            {
                ResetStoreData();
                SaveData();
            }
        }

        private void ResetStoreData()
        {
            data = new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size,
                HasTerritory = false,
                BossAlive = false,
                SavedHealth = settings.MaxHealth,
                Enraged = false,
                RespawnAtUnix = 0,
                DamageByPlayer = new Dictionary<ulong, float>()
            };
            dirty = true;
        }

        private void SyncLiveHpToData()
        {
            if (isTestSpawn) return;
            if (bossEntity != null && !bossEntity.IsDestroyed && !bossEntity.IsDead())
            {
                SettlePendingDamage(isDeath: false);
                data.BossAlive = true;
                data.SavedHealth = Mathf.Clamp(trackedHp, 1f, settings.MaxHealth);
                data.Enraged = enraged;
                dirty = true;
            }
        }

        private static long NowUnix() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        #endregion

        #region Territory Discovery & Spawning

        private void CacheMonumentPositions()
        {
            cachedMonumentPositions.Clear();
            MonumentInfo[] monuments = UnityEngine.Object.FindObjectsByType<MonumentInfo>(FindObjectsSortMode.None);
            if (monuments == null) return;
            for (int i = 0; i < monuments.Length; i++)
            {
                if (monuments[i] != null)
                    cachedMonumentPositions.Add(monuments[i].transform.position);
            }
        }

        private bool IsNearMonument(Vector3 pos, float minDist)
        {
            float sq = minDist * minDist;
            for (int i = 0; i < cachedMonumentPositions.Count; i++)
            {
                Vector3 d = cachedMonumentPositions[i] - pos;
                d.y = 0f;
                if (d.sqrMagnitude < sq) return true;
            }
            return false;
        }

        private bool IsNearPlayerBuilding(Vector3 pos, float minDist)
        {
            var list = Pool.Get<List<BuildingPrivlidge>>();
            try
            {
                Vis.Entities(pos, minDist, list);
                return list.Count > 0;
            }
            finally
            {
                Pool.FreeUnmanaged(ref list);
            }
        }

        private Vector3? FindOtherRoamingBossPos()
        {
            if (RoamingBoss != null && RoamingBoss.IsLoaded && RoamingBoss.Call("GetBossPosition") is Vector3 pos)
            {
                return pos;
            }
            return null;
        }

        private static bool SampleGroundPoint(Vector3 probe, out Vector3 ground)
        {
            ground = probe;
            if (TerrainMeta.HeightMap == null) return false;
            float h = TerrainMeta.HeightMap.GetHeight(probe);
            Vector3 top = new Vector3(probe.x, h + 12f, probe.z);
            if (Physics.Raycast(top, Vector3.down, out RaycastHit hit, 24f, LayerMask.GetMask("Terrain", "World", "Default")))
                ground = hit.point;
            else
                ground = new Vector3(probe.x, h, probe.z);

            return !WaterLevel.Test(ground + Vector3.up * 0.3f, true, false);
        }

        private bool IsValidBossSite(float x, float z, Vector3? otherBossPos, out Vector3 result, bool relaxed = false)
        {
            result = Vector3.zero;
            if (TerrainMeta.HeightMap == null) return false;

            Vector3 probe = new Vector3(x, 0f, z);
            float h = TerrainMeta.HeightMap.GetHeight(probe);
            float w = TerrainMeta.WaterMap != null ? TerrainMeta.WaterMap.GetHeight(probe) : 0f;
            if (h <= w + 2.5f) return false;

            float elev = h - w;
            if (elev < (relaxed ? 4f : settings.Territory.MinElevation)) return false;

            probe.y = h;
            float slope = Vector3.Angle(TerrainMeta.HeightMap.GetNormal(probe), Vector3.up);
            if (slope > (relaxed ? 40f : settings.Territory.MaxSlope)) return false;

            if (TerrainMeta.TopologyMap != null)
            {
                int topo = TerrainMeta.TopologyMap.GetTopology(probe);
                const int alwaysForbidden =
                    (int)TerrainTopology.Enum.Ocean |
                    (int)TerrainTopology.Enum.River |
                    (int)TerrainTopology.Enum.Lake |
                    (int)TerrainTopology.Enum.Road |
                    (int)TerrainTopology.Enum.Roadside |
                    (int)TerrainTopology.Enum.Rail |
                    (int)TerrainTopology.Enum.Railside |
                    (int)TerrainTopology.Enum.Monument |
                    (int)TerrainTopology.Enum.Building;
                // Avoid dense forest/jungle bushes so Little Tiger stays clearly visible on open highlands
                const int coverForbidden =
                    (int)TerrainTopology.Enum.Forest |
                    (int)TerrainTopology.Enum.Forestside;
                if ((topo & alwaysForbidden) != 0) return false;
                if (!relaxed && (topo & coverForbidden) != 0) return false;
            }
            if (!relaxed && TerrainMeta.BiomeMap != null && TerrainMeta.BiomeMap.GetBiome(probe, TerrainBiome.JUNGLE) > 0.3f)
                return false;

            if (otherBossPos.HasValue)
            {
                Vector3 d = probe - otherBossPos.Value;
                d.y = 0f;
                float minOther = relaxed ? 200f : settings.Territory.MinOtherBossDistance;
                if (d.sqrMagnitude < minOther * minOther) return false;
            }

            if (IsNearMonument(probe, settings.Territory.MinMonumentDistance)) return false;
            if (IsNearPlayerBuilding(probe, settings.Territory.MinBuildingDistance)) return false;
            if (!SampleGroundPoint(probe, out Vector3 ground)) return false;
            if (Mathf.Abs(ground.y - h) > 3.5f) return false;

            result = ground;
            return true;
        }

        private bool FindMountainTerritory(out Vector3 pos)
        {
            float half = Mathf.Max(300f, World.Size * 0.44f);
            bool hasPrev = data.HasTerritory;
            Vector3 prev = new Vector3(data.HomeX, data.HomeY, data.HomeZ);
            Vector3? otherBossPos = FindOtherRoamingBossPos();
            const float minRelocateSq = 450f * 450f;

            var far = new List<Vector3>();
            var all = new List<Vector3>();
            for (int i = 0; i < 280; i++)
            {
                float x = UnityEngine.Random.Range(-half, half);
                float z = UnityEngine.Random.Range(-half, half);
                if (!IsValidBossSite(x, z, otherBossPos, out Vector3 c, relaxed: false)) continue;
                all.Add(c);
                if (!hasPrev)
                {
                    far.Add(c);
                }
                else
                {
                    Vector3 d = c - prev;
                    d.y = 0f;
                    if (d.sqrMagnitude >= minRelocateSq) far.Add(c);
                }
            }

            if (far.Count > 0)
            {
                pos = far[UnityEngine.Random.Range(0, far.Count)];
                return true;
            }
            if (all.Count > 0)
            {
                pos = all[UnityEngine.Random.Range(0, all.Count)];
                return true;
            }

            for (int i = 0; i < 140; i++)
            {
                float x = UnityEngine.Random.Range(-half, half);
                float z = UnityEngine.Random.Range(-half, half);
                if (IsValidBossSite(x, z, otherBossPos, out Vector3 c, relaxed: true))
                {
                    pos = c;
                    return true;
                }
            }

            pos = Vector3.zero;
            return false;
        }

        private bool EnsureBossSpawned(bool forceNewSite, bool silent, Vector3? explicitPos = null, bool testSpawn = false)
        {
            if (bossEntity != null && !bossEntity.IsDestroyed && !bossEntity.IsDead())
                return true;

            CleanupLiveEntities(keepPersistence: true);

            Vector3 spawnPos;
            if (explicitPos.HasValue)
            {
                spawnPos = explicitPos.Value;
                if (SampleGroundPoint(spawnPos, out Vector3 g)) spawnPos = g;
            }
            else if (!forceNewSite && data.HasTerritory)
            {
                spawnPos = new Vector3(data.HomeX, data.HomeY, data.HomeZ);
                if (IsNearPlayerBuilding(spawnPos, settings.Territory.MinBuildingDistance * 0.7f))
                {
                    if (!FindMountainTerritory(out spawnPos))
                    {
                        PrintWarning("AnimalBoss: failed to relocate away from player building.");
                        return false;
                    }
                }
                else if (SampleGroundPoint(spawnPos, out Vector3 g))
                {
                    spawnPos = g;
                }
            }
            else if (!FindMountainTerritory(out spawnPos))
            {
                PrintWarning("AnimalBoss: failed to find valid highland territory.");
                return false;
            }

            Tiger tiger = GameManager.server.CreateEntity(TigerPrefab, spawnPos, Quaternion.identity) as Tiger;
            if (tiger == null)
            {
                PrintError("AnimalBoss: failed to instantiate tiger prefab.");
                return false;
            }

            float hp = (!testSpawn && !explicitPos.HasValue && !forceNewSite && data.BossAlive && data.SavedHealth > 0f)
                ? Mathf.Clamp(data.SavedHealth, 1f, settings.MaxHealth)
                : settings.MaxHealth;

            tiger.enableSaving = false;
            tiger.startHealth = settings.MaxHealth;
            tiger.Spawn();
            tiger.InitializeHealth(hp, settings.MaxHealth);
            tiger.SendNetworkUpdateImmediate();

            isTestSpawn = testSpawn;
            testDamageByPlayer.Clear();
            bossEntity = tiger;
            bossFsm = tiger.GetComponent<TigerFSM>();
            bossAgent = tiger.GetComponent<RustNavMeshAgent>();
            territoryPos = spawnPos;
            nextReturnMoveAt = 0f;
            lastPounceAt = -999f;
            trackedHp = hp;
            pendingAttackerId = 0UL;
            pendingHpBefore = hp;
            enraged = (!testSpawn && !explicitPos.HasValue && data.Enraged) || (hp / settings.MaxHealth <= settings.Skills.EnrageHpRatio);
            inCombat = false;
            castingSkill = null;
            breathActiveUntil = 0f;
            StopChargeDash();

            float now = Time.realtimeSinceStartup;
            nextAnySkillAt = now + 4f;
            nextBreathAt = now + 8f;
            nextChargeAt = now + 12f;
            nextFireballAt = now + 6f;

            if (!testSpawn)
            {
                if (!explicitPos.HasValue)
                {
                    data.HasTerritory = true;
                    data.HomeX = spawnPos.x;
                    data.HomeY = spawnPos.y;
                    data.HomeZ = spawnPos.z;
                }
                data.BossAlive = true;
                data.SavedHealth = hp;
                data.Enraged = enraged;
                data.RespawnAtUnix = 0;
                if (forceNewSite || explicitPos.HasValue) data.DamageByPlayer.Clear();
                dirty = true;
                SaveData();
            }

            EventCore?.Call("RegisterEntity", tiger, EventTag, 0UL, null, "little_tiger");
            RefreshMapMarker(force: true);

            string grid = PositionToGrid(spawnPos);
            Puts($"Spawned {settings.BossNameZh} (test={testSpawn}, {hp:0}/{settings.MaxHealth:0} HP) at {spawnPos} ({grid}).");
            if (!silent)
            {
                Broadcast("Spawned", p => new object[] { BossDisplayName(p), Mathf.CeilToInt(settings.MaxHealth).ToString("N0"), grid });
            }
            return true;
        }

        private void CleanupLiveEntities(bool keepPersistence)
        {
            RemoveMapMarker();
            ClearHazards();
            DestroyAllHuds();
            ReleaseClaim(silent: true);

            castingSkill = null;
            breathActiveUntil = 0f;
            StopChargeDash();
            inCombat = false;
            testDamageByPlayer.Clear();
            bool wasTest = isTestSpawn;
            isTestSpawn = false;

            if (bossEntity != null && !bossEntity.IsDestroyed)
            {
                EventCore?.Call("UnregisterEntity", bossEntity);
                bossEntity.Kill();
            }
            bossEntity = null;
            bossFsm = null;
            bossAgent = null;

            if (!keepPersistence && !wasTest && data != null)
            {
                data.BossAlive = false;
                dirty = true;
            }
        }

        #endregion

        #region Combat AI, Skills & Hazards

        private void TickBoss()
        {
            if (!ready || !settings.Enabled) return;
            float now = Time.realtimeSinceStartup;

            TickHazards(now);

            // Respawn scheduler when boss is dead
            if (bossEntity == null || bossEntity.IsDestroyed || bossEntity.IsDead())
            {
                if (bossEntity != null && bossEntity.IsDestroyed)
                    bossEntity = null;
                if (data.RespawnAtUnix > 0 && NowUnix() >= data.RespawnAtUnix)
                {
                    EnsureBossSpawned(forceNewSite: true, silent: false);
                }
                return;
            }

            // Keep boss synced with tracked HP and settle any pending post-multiplier hit
            SettlePendingDamage(isDeath: false);

            // Suppress vanilla Tiger flee/hide/sneak/sleep/warp-teleport states and enforce fair pounce cooldown!
            SuppressAntiBossFsmStates(now);

            // Release stale claim
            if (claimOwner != 0UL && now - lastCombatAt > settings.Territory.ClaimReleaseSeconds)
            {
                ReleaseClaim(silent: false);
            }

            // Always-on flame beacon aura (slower when idle, intense in combat) so Little Tiger is easy to spot day or night
            Vector3 bossPos = bossEntity.transform.position;
            if (now >= nextAuraFxAt)
            {
                nextAuraFxAt = now + (inCombat ? 0.7f : 1.4f);
                Effect.server.Run(FxFlameAura, bossPos + Vector3.up * 1.1f);
            }

            // Leash check: smoothly sprint back via NavMesh if outside CombatRadius; only hard-Place on extreme out-of-bounds failsafe
            Vector3 offset = bossPos - territoryPos;
            offset.y = 0f;
            float distSq = offset.sqrMagnitude;
            float emergencyRadius = settings.Territory.CombatRadius + 70f;
            if (distSq > emergencyRadius * emergencyRadius)
            {
                ReturnToLair(notify: true, hardPlace: true);
                return;
            }
            if (distSq > settings.Territory.CombatRadius * settings.Territory.CombatRadius)
            {
                ReturnToLair(notify: true, hardPlace: false);
                RefreshMapMarker(force: false);
                return;
            }

            // Pick active target inside combat radius
            BasePlayer target = FindCombatTarget(bossPos);
            if (target == null)
            {
                if (inCombat && now - lastCombatAt >= settings.Territory.DeaggroSeconds)
                {
                    inCombat = false;
                    castingSkill = null;
                    breathActiveUntil = 0f;
                    StopChargeDash();
                    DestroyAllHuds();
                }

                // Smoothly jog back inside PatrolRadius while idle (never blink!)
                if (!inCombat && distSq > settings.Territory.PatrolRadius * settings.Territory.PatrolRadius)
                {
                    GuideBackToLair(RustNavMeshAgent.Speeds.Jog, now);
                }
                RefreshMapMarker(force: false);
                return;
            }

            inCombat = true;
            lastCombatAt = now;

            // Keep Gen2 Tiger senses locked onto combat target
            bossEntity.Senses?.TrySetTarget(target, true);

            // Execute active flame breath ticks
            if (breathActiveUntil > 0f)
            {
                if (now >= breathActiveUntil)
                {
                    breathActiveUntil = 0f;
                }
                else if (now >= nextBreathTickAt)
                {
                    nextBreathTickAt = now + 0.5f;
                    ApplyFlameBreathTick();
                }
            }

            // Wait while smooth charge dash is executing
            if (chargeStepTimer != null)
            {
                UpdateCombatHuds(now);
                RefreshMapMarker(force: false);
                return;
            }

            // Complete telegraphed skill windup
            if (castingSkill != null)
            {
                if (now >= castFinishAt)
                {
                    FinishCastingSkill(now);
                }
                UpdateCombatHuds(now);
                RefreshMapMarker(force: false);
                return;
            }

            float heightDiff = target.transform.position.y - bossPos.y;
            float dist = Vector3.Distance(bossPos, target.transform.position);

            // Try casting a skill (no annoying high-perch teleport-back; Lava Fireball handles elevated/ranged targets!)
            if (castingSkill == null && breathActiveUntil <= 0f && now >= nextAnySkillAt)
            {
                TryStartSkill(target, dist, heightDiff, now);
            }

            UpdateCombatHuds(now);
            RefreshMapMarker(force: false);
        }

        private BasePlayer FindCombatTarget(Vector3 bossPos)
        {
            SyncClaimTeam();
            float maxSq = settings.Territory.CombatRadius * settings.Territory.CombatRadius;
            BasePlayer best = null;
            float bestSq = float.MaxValue;

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected || p.IsDead() || p.IsSleeping() || p.InSafeZone())
                    continue;
                if (claimOwner != 0UL && claimMembers.Count > 0 && !claimMembers.Contains(p.userID))
                    continue;
                float terrSq = (p.transform.position - territoryPos).sqrMagnitude;
                if (terrSq > maxSq) continue;

                float dSq = (p.transform.position - bossPos).sqrMagnitude;
                if (claimMembers.Contains(p.userID) || dSq <= settings.Territory.PatrolRadius * settings.Territory.PatrolRadius)
                {
                    if (dSq < bestSq)
                    {
                        bestSq = dSq;
                        best = p;
                    }
                }
            }
            return best;
        }

        private float CdScale => enraged ? settings.Skills.EnrageCooldownScale : 1f;

        private void TryStartSkill(BasePlayer target, float dist, float heightDiff, float now)
        {
            SkillConfig sk = settings.Skills;

            // Priority 1: Anti-Cheese Lava Fireball when player is elevated or far
            if (now >= nextFireballAt && (heightDiff >= sk.FireballElevationDiff || dist >= sk.FireballMinRange))
            {
                StartFireballCast(target, now);
                return;
            }

            // Priority 2: Flame Breath at close range (HUD telegraph only — zero chat spam!)
            if (now >= nextBreathAt && dist <= sk.BreathTriggerRange)
            {
                castingSkill = "breath";
                castFinishAt = now + sk.BreathWindup;
                Vector3 dir = target.transform.position - bossEntity.transform.position;
                dir.y = 0f;
                lockedDir = dir.sqrMagnitude > 0.01f ? dir.normalized : bossEntity.transform.forward;
                Effect.server.Run(FxGasExplosion, bossEntity.transform.position + Vector3.up * 1.1f);
                UpdateCombatHuds(now, force: true);
                return;
            }

            // Priority 3: Blazing Charge at mid range (HUD telegraph only — zero chat spam!)
            if (now >= nextChargeAt && dist >= sk.ChargeMinRange && dist <= sk.ChargeMaxRange)
            {
                castingSkill = "charge";
                castFinishAt = now + sk.ChargeWindup;
                Vector3 dir = target.transform.position - bossEntity.transform.position;
                dir.y = 0f;
                lockedDir = dir.sqrMagnitude > 0.01f ? dir.normalized : bossEntity.transform.forward;
                Effect.server.Run(FxGasExplosion, bossEntity.transform.position + Vector3.up * 0.6f);
                UpdateCombatHuds(now, force: true);
            }
        }

        private void StartFireballCast(BasePlayer target, float now)
        {
            castingSkill = "fireball";
            castFinishAt = now + settings.Skills.FireballWindup;
            lockedPoint = target.transform.position;
            Effect.server.Run(FxGasExplosion, bossEntity.transform.position + Vector3.up * 1.2f);
            UpdateCombatHuds(now, force: true);
        }

        private void FinishCastingSkill(float now)
        {
            string skill = castingSkill;
            castingSkill = null;
            SkillConfig sk = settings.Skills;

            if (bossEntity == null || bossEntity.IsDestroyed || bossEntity.IsDead())
                return;

            if (skill == "breath")
            {
                breathDir = lockedDir;
                breathActiveUntil = now + sk.BreathDuration;
                nextBreathTickAt = now;
                nextBreathAt = now + sk.BreathCooldown * CdScale;
                nextAnySkillAt = now + sk.GlobalSkillGap * CdScale;
                ApplyFlameBreathTick();
            }
            else if (skill == "charge")
            {
                ExecuteBlazingCharge(now);
                nextChargeAt = now + sk.ChargeCooldown * CdScale;
                nextAnySkillAt = now + sk.GlobalSkillGap * CdScale;
            }
            else if (skill == "fireball")
            {
                ExecuteLavaFireball(now);
                nextFireballAt = now + sk.FireballCooldown * CdScale;
                nextAnySkillAt = now + sk.GlobalSkillGap * CdScale;
            }

            UpdateCombatHuds(now, force: true);
        }

        private void ApplyFlameBreathTick()
        {
            if (bossEntity == null || bossEntity.IsDestroyed) return;
            SkillConfig sk = settings.Skills;
            Vector3 origin = bossEntity.transform.position;

            // Visual flame burst along the cone
            Effect.server.Run(FxGasExplosion, origin + breathDir * 3.5f + Vector3.up * 0.9f);
            Effect.server.Run(FxGasExplosion, origin + breathDir * 7.0f + Vector3.up * 0.9f);

            float cosThreshold = Mathf.Cos(sk.BreathHalfAngleDeg * Mathf.Deg2Rad);
            float rangeSq = sk.BreathRange * sk.BreathRange;
            if (claimOwner != 0UL) SyncClaimTeam();

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected || p.IsDead() || p.InSafeZone()) continue;
                if (claimOwner != 0UL && claimMembers.Count > 0 && !claimMembers.Contains(p.userID)) continue;
                Vector3 toPlayer = p.transform.position - origin;
                if (Mathf.Abs(toPlayer.y) > 4f) continue;
                toPlayer.y = 0f;
                float sq = toPlayer.sqrMagnitude;
                if (sq > rangeSq) continue;
                if (sq < 2.25f || Vector3.Dot(toPlayer.normalized, breathDir) >= cosThreshold)
                {
                    DealBossSkillDamage(p, sk.BreathTickDamage, DamageType.Heat);
                }
            }
        }

        private void StopChargeDash()
        {
            chargeStepTimer?.Destroy();
            chargeStepTimer = null;
            chargeStepIndex = 0;
            chargeHitPlayers.Clear();
        }

        private void SuppressAntiBossFsmStates(float now)
        {
            if (bossFsm == null) return;
            FSMStateBase cur = bossFsm.CurrentState;
            if (cur == null) return;

            // Track vanilla pounce (State_DeadlyAttack) so Little Tiger cannot chain-pounce every 0.5s
            if (cur == bossFsm.attack)
            {
                lastPounceAt = now;
                return;
            }

            bool isBlockedState =
                cur == bossFsm.attackUnreachable ||
                cur == bossFsm.flee ||
                cur == bossFsm.permaFlee ||
                cur == bossFsm.fastSneak ||
                cur == bossFsm.sleep;

            if (isBlockedState)
            {
                // In combat, circle/stalk visibly via approach (NOT charge, which immediately loops back into DeadlyAttack pounce!)
                FSMStateBase replacement = inCombat
                    ? ((FSMStateBase)bossFsm.approach ?? bossFsm.comboCircle)
                    : bossFsm.roam;
                if (replacement != null)
                {
                    bossFsm.SetState(replacement);
                }
                return;
            }

            // Enforce post-pounce breathing window so Little Tiger circles instead of immediately charging into another pounce
            if (inCombat && chargeStepTimer == null && cur == bossFsm.charge &&
                settings.Skills.PounceCooldown > 0f && now - lastPounceAt < settings.Skills.PounceCooldown)
            {
                FSMStateBase circle = (FSMStateBase)bossFsm.comboCircle ?? bossFsm.approach;
                if (circle != null)
                {
                    bossFsm.SetState(circle);
                }
            }
        }

        private void GuideBackToLair(RustNavMeshAgent.Speeds gait, float now)
        {
            if (bossAgent == null || now < nextReturnMoveAt) return;
            nextReturnMoveAt = now + 1.5f;
            bossAgent.SetDestinationWithParams(territoryPos, autoBraking: true, gait: gait);
        }

        private void ExecuteBlazingCharge(float now)
        {
            StopChargeDash();
            chargeDir = lockedDir.sqrMagnitude > 0.01f ? lockedDir.normalized : bossEntity.transform.forward;
            chargeStepIndex = 0;
            chargeHitPlayers.Clear();

            // Use NavMesh-native FullSprint instead of raw transform.position edits so RustNavMeshAgent never rubberbands/blinks!
            Vector3 startPos = bossEntity.transform.position;
            Vector3 desiredEnd = startPos + chargeDir * settings.Skills.ChargeDistance;
            if (SampleGroundPoint(desiredEnd, out Vector3 groundEnd) && Mathf.Abs(groundEnd.y - startPos.y) <= 6f)
                desiredEnd = groundEnd;

            if (bossAgent != null)
            {
                bossAgent.SetDestinationWithParams(desiredEnd, autoBraking: false, gait: RustNavMeshAgent.Speeds.FullSprint);
            }

            const int totalSteps = 8;
            float hitSq = settings.Skills.ChargeHitRadius * settings.Skills.ChargeHitRadius;

            chargeStepTimer = timer.Repeat(0.15f, totalSteps, () =>
            {
                if (!ready || bossEntity == null || bossEntity.IsDestroyed || bossEntity.IsDead())
                {
                    StopChargeDash();
                    return;
                }

                chargeStepIndex++;
                SkillConfig sk = settings.Skills;
                float stepNow = Time.realtimeSinceStartup;
                Vector3 curPos = bossEntity.transform.position;

                if (bossAgent != null && chargeStepIndex < totalSteps)
                {
                    bossAgent.SetDestinationWithParams(desiredEnd, autoBraking: false, gait: RustNavMeshAgent.Speeds.FullSprint);
                }

                Effect.server.Run(FxFlameAura, curPos + Vector3.up * 0.8f);
                if (claimOwner != 0UL) SyncClaimTeam();

                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p == null || p.IsNpc || !p.IsConnected || p.IsDead() || p.InSafeZone()) continue;
                    if (claimOwner != 0UL && claimMembers.Count > 0 && !claimMembers.Contains(p.userID)) continue;
                    if (chargeHitPlayers.Contains(p.userID)) continue;
                    if ((p.transform.position - curPos).sqrMagnitude <= hitSq)
                    {
                        chargeHitPlayers.Add(p.userID);
                        DealBossSkillDamage(p, sk.ChargeImpactDamage);
                    }
                }

                // Drop 3 fire patches evenly along Little Tiger's real NavMesh path (steps 2, 5, 8)
                if (chargeStepIndex == 2 || chargeStepIndex == 5 || chargeStepIndex == totalSteps)
                {
                    SpawnFireHazard(curPos, sk.FirePatchDuration, stepNow);
                }

                bool reached = (curPos - desiredEnd).sqrMagnitude <= 4f;
                if (reached || chargeStepIndex >= totalSteps)
                {
                    Vector3 endPos = bossEntity.transform.position;
                    StopChargeDash();
                    Effect.server.Run(FxFireExplosion, endPos + Vector3.up * 0.5f);

                    // Enrage (<35% HP): unleash molten heatwave at end of charge!
                    if (enraged)
                    {
                        Effect.server.Run(FxFireExplosion, endPos + Vector3.up * 1.2f);
                        float hwSq = sk.HeatwaveRadius * sk.HeatwaveRadius;
                        foreach (BasePlayer p in BasePlayer.activePlayerList)
                        {
                            if (p == null || p.IsNpc || !p.IsConnected || p.IsDead() || p.InSafeZone()) continue;
                            if (claimOwner != 0UL && claimMembers.Count > 0 && !claimMembers.Contains(p.userID)) continue;
                            if ((p.transform.position - endPos).sqrMagnitude <= hwSq)
                                DealBossSkillDamage(p, sk.HeatwaveDamage, DamageType.Heat);
                        }
                    }
                }
            });
        }

        private void ExecuteLavaFireball(float now)
        {
            SkillConfig sk = settings.Skills;
            Vector3 impact = lockedPoint;
            if (SampleGroundPoint(impact, out Vector3 ground) && Mathf.Abs(ground.y - impact.y) < 3.5f)
                impact = ground;

            Effect.server.Run(FxFireExplosion, impact + Vector3.up * 0.4f);
            SpawnFireHazard(impact, sk.FirePatchDuration, now);

            float rSq = sk.FireballRadius * sk.FireballRadius;
            if (claimOwner != 0UL) SyncClaimTeam();
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected || p.IsDead() || p.InSafeZone()) continue;
                if (claimOwner != 0UL && claimMembers.Count > 0 && !claimMembers.Contains(p.userID)) continue;
                if ((p.transform.position - impact).sqrMagnitude <= rSq)
                    DealBossSkillDamage(p, sk.FireballDamage, DamageType.Heat);
            }
        }

        private void SpawnFireHazard(Vector3 pos, float duration, float now)
        {
            FireBall fb = GameManager.server.CreateEntity(FirePatchPrefab, pos + Vector3.up * 0.1f, Quaternion.identity) as FireBall;
            if (fb != null)
            {
                fb.enableSaving = false;
                fb.lifeTimeMin = duration;
                fb.lifeTimeMax = duration;
                fb.damagePerSecond = 0f; // TruePVE blocks FireBall dmg; we apply controlled burn damage below
                fb.canMerge = false;
                fb.Spawn();
            }
            activeHazards.Add(new FireHazard
            {
                Position = pos,
                ExpiresAt = now + duration,
                Visual = fb
            });
        }

        private void TickHazards(float now)
        {
            if (activeHazards.Count == 0) return;

            for (int i = activeHazards.Count - 1; i >= 0; i--)
            {
                FireHazard hz = activeHazards[i];
                if (now >= hz.ExpiresAt)
                {
                    if (hz.Visual != null && !hz.Visual.IsDestroyed)
                        hz.Visual.Extinguish();
                    activeHazards.RemoveAt(i);
                }
            }

            if (activeHazards.Count == 0 || now < nextHazardDamageTickAt) return;
            nextHazardDamageTickAt = now + 0.5f;

            float rSq = settings.Skills.FirePatchRadius * settings.Skills.FirePatchRadius;
            float tickDmg = settings.Skills.FirePatchDps * 0.5f;
            if (tickDmg <= 0f) return;
            if (claimOwner != 0UL) SyncClaimTeam();

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected || p.IsDead() || p.InSafeZone()) continue;
                if (claimOwner != 0UL && claimMembers.Count > 0 && !claimMembers.Contains(p.userID)) continue;
                Vector3 pos = p.transform.position;
                for (int i = 0; i < activeHazards.Count; i++)
                {
                    if ((pos - activeHazards[i].Position).sqrMagnitude <= rSq)
                    {
                        DealBossSkillDamage(p, tickDmg, DamageType.Heat);
                        break;
                    }
                }
            }
        }

        private void ClearHazards()
        {
            for (int i = 0; i < activeHazards.Count; i++)
            {
                FireBall fb = activeHazards[i].Visual;
                if (fb != null && !fb.IsDestroyed)
                    fb.Extinguish();
            }
            activeHazards.Clear();
        }

        private void DealBossSkillDamage(BasePlayer target, float amount, DamageType type = DamageType.Bite)
        {
            if (target == null || target.IsDead() || amount <= 0f || bossEntity == null || bossEntity.IsDestroyed)
                return;
            if (claimOwner != 0UL && claimMembers.Count > 0 && !IsClaimAllowedPlayer(target.userID))
                return;
            applyingSkillDamage = true;
            try
            {
                // TruePVE permits BaseNPC2 -> BasePlayer damage for both Bite (charge) and Heat (flame skills -> countered by Asbestos Armor Inserts!)
                target.Hurt(amount, type, bossEntity, true);
            }
            finally
            {
                applyingSkillDamage = false;
            }
        }

        private void ReturnToLair(bool notify, bool hardPlace)
        {
            if (bossEntity == null || bossEntity.IsDestroyed) return;
            StopChargeDash();
            bossEntity.Senses?.ClearTarget(false);
            castingSkill = null;
            breathActiveUntil = 0f;
            float now = Time.realtimeSinceStartup;

            if (hardPlace)
            {
                if (bossAgent != null)
                    bossAgent.Place(territoryPos, Quaternion.identity);
                else
                    bossEntity.transform.position = territoryPos;
                bossEntity.SendNetworkUpdateImmediate();
            }
            else
            {
                GuideBackToLair(RustNavMeshAgent.Speeds.Sprint, now);
            }

            if (notify && now - lastRetreatNoticeAt >= 30f)
            {
                lastRetreatNoticeAt = now;
                TellNearby("Retreat", p => new object[] { BossDisplayName(p) });
            }
        }

        #endregion

        #region Oxide Hooks (O(1) Fast Exit)

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit)
        {
            if (bossEntity == null || victim == null || hit == null) return null;

            if (hit.Initiator == bossEntity)
            {
                if (!(victim is BasePlayer targetPlayer) || targetPlayer.IsNpc) return false;
                if (claimOwner != 0UL && claimMembers.Count > 0 && !IsClaimAllowedPlayer(targetPlayer.userID)) return false;
                return true;
            }

            if (victim != bossEntity) return null;

            if (hit.Initiator is AutoTurret ||
                hit.Initiator is GunTrap ||
                hit.Initiator is FlameTurret ||
                hit.Initiator is SamSite ||
                hit.Initiator is BaseTrap ||
                hit.Initiator is FireBall)
            {
                return false;
            }

            BasePlayer attacker = hit.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId()) return false;
            if (claimOwner != 0UL && !IsClaimAllowedPlayer(attacker.userID)) return false;
            return true;
        }

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo hit)
        {
            if (bossEntity == null || entity == null || hit == null) return null;

            // Boss attacking player: block unrelated PVE bystanders and enforce configured melee bite floor
            if (!applyingSkillDamage && hit.Initiator == bossEntity && entity is BasePlayer victim && !victim.IsNpc)
            {
                if (claimOwner != 0UL && claimMembers.Count > 0 && !IsClaimAllowedPlayer(victim.userID))
                {
                    hit.damageTypes?.Clear();
                    hit.DidHit = false;
                    hit.DoHitEffects = false;
                    return true;
                }
                if (settings.Skills.BasicBiteDamage > 0f && hit.damageTypes != null && hit.damageTypes.Total() > 0f)
                {
                    hit.damageTypes.Clear();
                    hit.damageTypes.Set(DamageType.Bite, settings.Skills.BasicBiteDamage);
                }
                return null;
            }

            if (entity != bossEntity) return null;

            // Block self-damage, fire, traps, and turrets
            if (hit.Initiator == bossEntity ||
                hit.Initiator is AutoTurret ||
                hit.Initiator is GunTrap ||
                hit.Initiator is FlameTurret ||
                hit.Initiator is SamSite ||
                hit.Initiator is BaseTrap ||
                hit.Initiator is FireBall)
            {
                hit.damageTypes?.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                return true;
            }

            BasePlayer attacker = hit.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId())
            {
                hit.damageTypes?.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                return true;
            }

            if (claimOwner != 0UL && !IsClaimAllowedPlayer(attacker.userID))
            {
                hit.damageTypes?.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                ThrottledRejectNotice(attacker, "ClaimedByOther");
                return true;
            }

            if (!settings.AllowExplosives && hit.damageTypes != null && hit.damageTypes.Has(DamageType.Explosion))
            {
                hit.damageTypes.Scale(DamageType.Explosion, 0f);
                if (hit.damageTypes.Total() <= 0f) return true;
            }

            float dmg = hit.damageTypes?.Total() ?? 0f;
            if (dmg <= 0f) return null;

            // Settle previous bullet's exact post-multiplier damage (works with M249Forge 10x/20x!)
            SettlePendingDamage(isDeath: false);

            RegisterClaim(attacker);
            inCombat = true;
            lastCombatAt = Time.realtimeSinceStartup;
            bossEntity.Senses?.NoteAttacker(attacker);

            pendingAttackerId = attacker.userID;
            pendingHpBefore = bossEntity.health;
            return null;
        }

        private void ThrottledRejectNotice(BasePlayer player, string key)
        {
            if (player == null || !player.IsConnected) return;
            float now = Time.realtimeSinceStartup;
            if (rejectNoticeAt.TryGetValue(player.userID, out float last) && now - last < 3f) return;
            rejectNoticeAt[player.userID] = now;
            Tell(player, key, BossDisplayName(player));
        }

        private void SettlePendingDamage(bool isDeath)
        {
            if (bossEntity == null || bossEntity.IsDestroyed) return;
            float currentHp = isDeath ? 0f : Mathf.Clamp(bossEntity.health, 0f, settings.MaxHealth);
            if (!isDeath && trackedHp > 0f && currentHp > trackedHp + 0.01f)
            {
                // Enforce zero-heal persistence: revert vanilla Gen2 State_Roam.Reset()
                // (HealsWhenUndisturbed after 120s) or State_EatFood full heals.
                bossEntity.SetHealth(trackedHp);
                currentHp = trackedHp;
            }
            if (pendingAttackerId != 0UL)
            {
                float dealt = Mathf.Max(0f, pendingHpBefore - currentHp);
                if (dealt > 0f)
                {
                    if (isTestSpawn)
                    {
                        testDamageByPlayer.TryGetValue(pendingAttackerId, out float prevTest);
                        testDamageByPlayer[pendingAttackerId] = prevTest + dealt;
                    }
                    else
                    {
                        if (!data.DamageByPlayer.TryGetValue(pendingAttackerId, out float prev)) prev = 0f;
                        data.DamageByPlayer[pendingAttackerId] = prev + dealt;
                        dirty = true;
                    }
                }
                pendingAttackerId = 0UL;
            }
            trackedHp = isDeath ? 0f : (trackedHp > 0f ? Mathf.Min(trackedHp, currentHp) : currentHp);
            if (!isDeath && !enraged && trackedHp > 0f && trackedHp / settings.MaxHealth <= settings.Skills.EnrageHpRatio)
            {
                enraged = true;
                if (!isTestSpawn)
                {
                    data.Enraged = true;
                    dirty = true;
                }
                Effect.server.Run(FxFireExplosion, bossEntity.transform.position + Vector3.up * 1.0f);
                TellNearby("Enrage", p => new object[] { BossDisplayName(p) });
                UpdateCombatHuds(Time.realtimeSinceStartup, force: true);
            }
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (bossEntity == null || entity != bossEntity) return;

            SettlePendingDamage(isDeath: true);
            Vector3 deathPos = bossEntity.transform.position;
            BasePlayer killer = info?.InitiatorPlayer;
            EventCore?.Call("UnregisterEntity", bossEntity);
            bossEntity = null;

            HandleBossDefeated(deathPos, killer);
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            lastHudStates.Remove(player.userID);
            rejectNoticeAt.Remove(player.userID);
            if (hudViewers.Remove(player.userID))
                CuiHelper.DestroyUi(player, HudName);
        }

        #endregion

        #region Claim, Defeat & Loot

        private void SyncClaimTeam()
        {
            if (claimOwner == 0UL) return;
            claimMembers.Add(claimOwner);
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(claimOwner);
            if (team?.members != null && team.members.Contains(claimOwner))
            {
                bool added = false;
                for (int i = 0; i < team.members.Count; i++)
                {
                    ulong m = team.members[i];
                    if (m != 0UL && claimMembers.Add(m))
                    {
                        added = true;
                    }
                }
                if (added && bossEntity != null && !bossEntity.IsDestroyed)
                {
                    EventCore?.Call("RegisterEntity", bossEntity, EventTag, claimOwner, claimMembers, "little_tiger");
                }
            }
        }

        private bool IsClaimAllowedPlayer(ulong userId)
        {
            if (userId == 0UL) return false;
            if (claimOwner == 0UL) return true;
            if (claimMembers.Contains(userId)) return true;
            SyncClaimTeam();
            return claimMembers.Contains(userId);
        }

        private void RegisterClaim(BasePlayer attacker)
        {
            if (attacker == null) return;
            if (claimOwner == 0UL)
            {
                claimOwner = attacker.userID;
                RefreshClaimMembers(attacker);
                EventCore?.Call("RegisterEntity", bossEntity, EventTag, claimOwner, claimMembers, "little_tiger");
                TellNearby("Claimed", p => new object[] { BossDisplayName(p), attacker.displayName });
            }
            else
            {
                SyncClaimTeam();
            }
        }

        private void RefreshClaimMembers(BasePlayer owner)
        {
            claimMembers.Clear();
            claimMembers.Add(owner.userID);
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(owner.userID);
            if (team?.members != null && team.members.Contains(owner.userID))
            {
                foreach (ulong m in team.members)
                {
                    if (m != 0UL) claimMembers.Add(m);
                }
            }
        }

        private void ReleaseClaim(bool silent)
        {
            if (claimOwner == 0UL) return;
            claimOwner = 0UL;
            claimMembers.Clear();
            if (bossEntity != null && !bossEntity.IsDestroyed)
                EventCore?.Call("RegisterEntity", bossEntity, EventTag, 0UL, null, "little_tiger");
            if (!silent)
                TellNearby("ClaimReleased", p => new object[] { BossDisplayName(p) });
        }

        private void HandleBossDefeated(Vector3 deathPos, BasePlayer killer)
        {
            bool wasTestSpawn = isTestSpawn;
            isTestSpawn = false;

            RemoveMapMarker();
            ClearHazards();
            DestroyAllHuds();

            castingSkill = null;
            breathActiveUntil = 0f;
            StopChargeDash();
            inCombat = false;

            if (wasTestSpawn)
            {
                string testVictor = ResolveVictorName(testDamageByPlayer, killer);
                float totalTestDmg = 0f;
                foreach (float v in testDamageByPlayer.Values) totalTestDmg += v;
                int contributors = testDamageByPlayer.Count;
                var notifySet = new HashSet<ulong>(claimMembers);
                if (killer != null && killer.userID.IsSteamId()) notifySet.Add(killer.userID);
                testDamageByPlayer.Clear();
                ReleaseClaim(silent: true);

                string summary = $"[AnimalBoss Test] '{settings.BossNameZh}' defeated by {testVictor} (contributors={contributors}, totalDamage={totalTestDmg:F0}). Economy payouts & loot drops skipped (pass --live to enable).";
                Puts(summary);
                foreach (ulong uid in notifySet)
                {
                    BasePlayer p = BasePlayer.FindByID(uid);
                    if (p != null && p.IsConnected && (p.IsAdmin || permission.UserHasPermission(p.UserIDString, AdminPerm)))
                    {
                        p.ChatMessage(summary);
                    }
                }
                return;
            }

            var snapshot = new Dictionary<ulong, float>(data.DamageByPlayer);
            var looters = BuildAuthorizedLooters(snapshot, killer);
            SpawnProtectedLootBag(deathPos, looters);
            AwardCoinsAndXp(snapshot);

            string victorName = ResolveVictorName(snapshot, killer);
            float waitMin = UnityEngine.Random.Range(settings.Territory.MinRespawnMinutes, settings.Territory.MaxRespawnMinutes);
            int waitRounded = Mathf.Max(1, Mathf.RoundToInt(waitMin));

            data.BossAlive = false;
            data.SavedHealth = settings.MaxHealth;
            data.Enraged = false;
            data.RespawnAtUnix = NowUnix() + waitRounded * 60L;
            data.DamageByPlayer.Clear();
            dirty = true;
            SaveData();

            ReleaseClaim(silent: true);

            Broadcast("Defeated", p => new object[] { BossDisplayName(p), victorName, waitRounded });
            Puts($"{settings.BossNameZh} defeated by {victorName}; next auto-spawn in {waitRounded}m.");
        }

        private List<ulong> BuildAuthorizedLooters(Dictionary<ulong, float> damageByPlayer, BasePlayer killer)
        {
            var set = new HashSet<ulong>();
            foreach (ulong id in claimMembers) set.Add(id);
            foreach (var kv in damageByPlayer)
                if (kv.Key.IsSteamId() && kv.Value > 0f) set.Add(kv.Key);
            if (killer != null && killer.userID.IsSteamId()) set.Add(killer.userID);

            var expanded = new HashSet<ulong>(set);
            foreach (ulong id in set)
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (p != null && p.currentTeam != 0UL)
                {
                    var team = RelationshipManager.ServerInstance?.FindTeam(p.currentTeam);
                    if (team != null)
                        foreach (ulong m in team.members) expanded.Add(m);
                }
            }
            return new List<ulong>(expanded);
        }

        private static string ResolveVictorName(Dictionary<ulong, float> damageByPlayer, BasePlayer killer)
        {
            ulong topId = 0UL;
            float topDmg = 0f;
            foreach (var kv in damageByPlayer)
            {
                if (kv.Value > topDmg)
                {
                    topDmg = kv.Value;
                    topId = kv.Key;
                }
            }
            BasePlayer top = topId != 0UL ? BasePlayer.FindByID(topId) : killer;
            return top != null && !string.IsNullOrEmpty(top.displayName)
                ? top.displayName
                : (killer?.displayName ?? "Survivors");
        }

        private void SpawnProtectedLootBag(Vector3 pos, List<ulong> looters)
        {
            if (SampleGroundPoint(pos, out Vector3 g)) pos = g;
            DroppedItemContainer bag = GameManager.server.CreateEntity(LootBagPrefab, pos + Vector3.up * 0.2f, Quaternion.identity) as DroppedItemContainer;
            if (bag == null) return;

            bag.lootPanelName = "generic_resizable";
            bag._playerName = BossEntityDisplayName();
            bag.playerSteamID = 0UL;
            bag.OwnerID = 0UL;
            bag.ItemBasedDespawn = false;
            bag.Spawn();

            if (bag.inventory == null)
            {
                bag.inventory = new ItemContainer();
                bag.inventory.ServerInitialize(null, 24);
                bag.inventory.GiveUID();
            }
            else if (bag.inventory.capacity < 24)
            {
                bag.inventory.capacity = 24;
            }

            PopulateBossLoot(bag.inventory);
            bag.ResetRemovalTime(Mathf.Max(600f, settings.Loot.BackpackProtectSeconds));
            bag.SendNetworkUpdate();

            EventCore?.Call("ProtectLoot", bag, looters, settings.Loot.BackpackProtectSeconds, EventTag, "tiger_drop",
                looters.Count > 0 ? looters[0] : 0UL, false);
        }

        private void PopulateBossLoot(ItemContainer inv)
        {
            if (inv == null) return;
            LootConfig lc = settings.Loot;

            if (!string.IsNullOrEmpty(lc.CatalystZaoId) && lc.CatalystAmount > 0)
                TryAddZaoItem(inv, lc.CatalystZaoId, lc.CatalystAmount);
            if (!string.IsNullOrEmpty(lc.HeartZaoId) && lc.HeartAmount > 0)
                TryAddZaoItem(inv, lc.HeartZaoId, lc.HeartAmount);
            if (!string.IsNullOrEmpty(lc.GuaranteedHeartRescueZaoId) && lc.GuaranteedHeartRescueAmount > 0)
                TryAddZaoItem(inv, lc.GuaranteedHeartRescueZaoId, lc.GuaranteedHeartRescueAmount);
            if (!string.IsNullOrEmpty(lc.GuaranteedProzacZaoId) && lc.GuaranteedProzacAmount > 0)
                TryAddZaoItem(inv, lc.GuaranteedProzacZaoId, lc.GuaranteedProzacAmount);

            for (int i = 0; i < Math.Max(0, lc.GuaranteedM249Amount); i++)
                AddVanillaItem(inv, "lmg.m249", 1);

            string wepShort = PickWeightedWeapon(lc.GuaranteedWeapons);
            if (!string.IsNullOrEmpty(wepShort))
                AddVanillaItem(inv, wepShort, 1);

            int c4 = UnityEngine.Random.Range(lc.C4Min, lc.C4Max + 1);
            if (c4 > 0) AddVanillaItem(inv, "explosive.timed", c4);

            int rockets = UnityEngine.Random.Range(lc.RocketMin, lc.RocketMax + 1);
            if (rockets > 0) AddVanillaItem(inv, "ammo.rocket.basic", rockets);

            int hqm = UnityEngine.Random.Range(lc.HqmMin, lc.HqmMax + 1);
            if (hqm > 0) AddVanillaItem(inv, "metal.refined", hqm);

            int scrap = UnityEngine.Random.Range(lc.ScrapMin, lc.ScrapMax + 1);
            if (scrap > 0) AddVanillaItem(inv, "scrap", scrap);

            if (lc.OilCardChance > 0f && lc.OilCardTiers != null && lc.OilCardTiers.Count > 0 &&
                UnityEngine.Random.value <= lc.OilCardChance && OilRigWaves != null && OilRigWaves.IsLoaded)
            {
                string tier = lc.OilCardTiers[UnityEngine.Random.Range(0, lc.OilCardTiers.Count)];
                if (OilRigWaves.Call("CreateCard", tier) is Item card && !card.MoveToContainer(inv))
                    card.Remove();
            }

            if (CatRaidMe != null && CatRaidMe.IsLoaded)
            {
                CatRaidMe.Call("TryInjectEventDrop", inv, "animal_boss");
            }
        }

        private void TryAddZaoItem(ItemContainer inv, string zaoId, int amount)
        {
            if (ZaoPills == null || !ZaoPills.IsLoaded || string.IsNullOrEmpty(zaoId)) return;
            if (ZaoPills.Call("ZaoPills_CreateItem", zaoId, amount, null) is Item item)
            {
                if (!item.MoveToContainer(inv)) item.Remove();
            }
        }

        private static void AddVanillaItem(ItemContainer inv, string shortname, int amount)
        {
            Item item = ItemManager.CreateByName(shortname, amount);
            if (item != null && !item.MoveToContainer(inv))
                item.Remove();
        }

        private static string PickWeightedWeapon(List<WeaponDropEntry> pool)
        {
            if (pool == null || pool.Count == 0) return null;
            int total = 0;
            for (int i = 0; i < pool.Count; i++)
                if (pool[i] != null && pool[i].Weight > 0) total += pool[i].Weight;
            if (total <= 0) return pool[0]?.Shortname;

            int roll = UnityEngine.Random.Range(0, total);
            int acc = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i] == null || pool[i].Weight <= 0) continue;
                acc += pool[i].Weight;
                if (roll < acc) return pool[i].Shortname;
            }
            return pool[pool.Count - 1]?.Shortname;
        }

        private void AwardCoinsAndXp(Dictionary<ulong, float> damageByPlayer)
        {
            if (damageByPlayer == null || damageByPlayer.Count == 0) return;

            float totalDamage = 0f;
            var contributors = new Dictionary<ulong, float>();
            foreach (var kv in damageByPlayer)
            {
                if (!kv.Key.IsSteamId() || kv.Value <= 0f || float.IsNaN(kv.Value) || float.IsInfinity(kv.Value))
                    continue;
                contributors[kv.Key] = kv.Value;
                totalDamage += kv.Value;
            }
            if (contributors.Count == 0 || totalDamage <= 0f) return;

            if (settings.Loot.TeamCatCoins > 0.0 && Economics != null && Economics.IsLoaded)
            {
                foreach (var kv in contributors)
                {
                    float ratio = kv.Value / totalDamage;
                    double payout = Math.Floor(settings.Loot.TeamCatCoins * ratio * 100.0) / 100.0;
                    if (payout <= 0.0) continue;

                    Economics.Call("Deposit", kv.Key, payout);
                    BasePlayer p = BasePlayer.FindByID(kv.Key);
                    if (p != null && p.IsConnected)
                    {
                        int pct = Mathf.Max(1, Mathf.RoundToInt(ratio * 100f));
                        Tell(p, "CoinAward", BossDisplayName(p), payout.ToString("0.##", CultureInfo.InvariantCulture), pct);
                    }
                }
            }

            if (CatExperience != null && CatExperience.IsLoaded)
            {
                if (!string.IsNullOrEmpty(settings.Loot.ExperienceEventKey))
                {
                    CatExperience.Call("AwardWeightedEventXp", settings.Loot.ExperienceEventKey, contributors, false);
                }
                else if (settings.Loot.FallbackXpPerPlayer > 0)
                {
                    foreach (var kv in contributors)
                    {
                        float ratio = kv.Value / totalDamage;
                        int xp = Mathf.Max(1, Mathf.RoundToInt(settings.Loot.FallbackXpPerPlayer * ratio));
                        CatExperience.Call("AddXp", kv.Key, (double)xp, "AnimalBoss");
                    }
                }
            }
        }

        #endregion

        #region Map Marker & Combat HUD

        private void RefreshMapMarker(bool force)
        {
            if (bossEntity == null || bossEntity.IsDestroyed || EventCore == null || !EventCore.IsLoaded) return;
            float now = Time.realtimeSinceStartup;
            if (!force && now < nextMarkerUpdate) return;
            nextMarkerUpdate = now + 2.5f;

            Vector3 pos = bossEntity.transform.position;
            string label = $"{settings.BossNameZh} / {settings.BossNameEn} / {settings.BossNameRu} ({Mathf.CeilToInt(trackedHp):N0}/{Mathf.CeilToInt(settings.MaxHealth):N0} HP)";
            if (string.IsNullOrEmpty(markerId))
            {
                markerId = EventCore.Call("CreateMarker", EventTag, pos, label,
                    settings.Territory.MarkerRadius, settings.Territory.MarkerColorHex,
                    settings.Territory.MarkerAlpha, settings.Territory.MarkerOutlineHex) as string;
                if (!string.IsNullOrEmpty(markerId))
                {
                    lastMarkerPos = pos;
                    lastMarkerLabel = label;
                }
            }
            else
            {
                if (!force && label == lastMarkerLabel && (pos - lastMarkerPos).sqrMagnitude <= 2.25f)
                {
                    return;
                }
                bool ok = EventCore.Call("UpdateMarker", markerId, pos, label) is bool b && b;
                if (ok)
                {
                    lastMarkerPos = pos;
                    lastMarkerLabel = label;
                }
                else
                {
                    markerId = EventCore.Call("CreateMarker", EventTag, pos, label,
                        settings.Territory.MarkerRadius, settings.Territory.MarkerColorHex,
                        settings.Territory.MarkerAlpha, settings.Territory.MarkerOutlineHex) as string;
                    if (!string.IsNullOrEmpty(markerId))
                    {
                        lastMarkerPos = pos;
                        lastMarkerLabel = label;
                    }
                }
            }
        }

        private void RemoveMapMarker()
        {
            if (!string.IsNullOrEmpty(markerId))
            {
                EventCore?.Call("RemoveMarker", markerId);
                markerId = null;
            }
            lastMarkerLabel = null;
            lastMarkerPos = Vector3.zero;
            EventCore?.Call("RemoveMarkersByEvent", EventTag);
        }

        private void UpdateCombatHuds(float now, bool force = false)
        {
            if (!force && now < nextHudUpdate) return;
            nextHudUpdate = now + 0.5f;

            if (bossEntity == null || bossEntity.IsDestroyed || !inCombat)
            {
                DestroyAllHuds();
                return;
            }

            if (claimOwner != 0UL) SyncClaimTeam();
            float rSq = (settings.Territory.CombatRadius + 15f) * (settings.Territory.CombatRadius + 15f);
            var currentViewers = Pool.Get<HashSet<ulong>>();
            try
            {
                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p == null || !p.IsConnected || p.IsDead()) continue;
                    if (claimOwner != 0UL && claimMembers.Count > 0 && !claimMembers.Contains(p.userID)) continue;
                    if ((p.transform.position - territoryPos).sqrMagnitude > rSq) continue;
                    currentViewers.Add(p.userID);
                    RenderBossHud(p);
                }

                var toRemove = Pool.Get<List<ulong>>();
                foreach (ulong id in hudViewers)
                    if (!currentViewers.Contains(id)) toRemove.Add(id);
                for (int i = 0; i < toRemove.Count; i++)
                {
                    hudViewers.Remove(toRemove[i]);
                    lastHudStates.Remove(toRemove[i]);
                    BasePlayer p = BasePlayer.FindByID(toRemove[i]);
                    if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, HudName);
                }
                Pool.FreeUnmanaged(ref toRemove);

                foreach (ulong id in currentViewers) hudViewers.Add(id);
            }
            finally
            {
                Pool.FreeUnmanaged(ref currentViewers);
            }
        }

        private void RenderBossHud(BasePlayer player)
        {
            int hpDisplay = Mathf.CeilToInt(trackedHp);
            var renderState = new HudRenderState
            {
                HpDisplay = hpDisplay,
                Enraged = enraged,
                SkillState = castingSkill ?? string.Empty,
                Lang = PlayerLang(player)
            };
            if (hudViewers.Contains(player.userID)
                && lastHudStates.TryGetValue(player.userID, out HudRenderState prevState)
                && prevState.Equals(renderState))
            {
                return;
            }
            lastHudStates[player.userID] = renderState;

            CuiHelper.DestroyUi(player, HudName);
            float frac = Mathf.Clamp01(trackedHp / Mathf.Max(1f, settings.MaxHealth));
            bool isCasting = castingSkill != null;

            // Gruvbox After Dark boss HUD
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = isCasting ? "0.984 0.286 0.204 1" : "0.314 0.286 0.271 1" },
                RectTransform = { AnchorMin = "0.5 1", AnchorMax = "0.5 1", OffsetMin = "-185 -78", OffsetMax = "185 -18" },
                CursorEnabled = false
            }, "Hud", HudName);
            string body = HudName + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = isCasting ? "0.260 0.110 0.100 0.96" : "0.090 0.094 0.098 0.96" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, HudName, body);

            string title = $"{BossDisplayName(player)}   {hpDisplay:N0} / {Mathf.CeilToInt(settings.MaxHealth):N0}";
            ui.Add(new CuiLabel
            {
                Text = { Text = title, FontSize = 14, Align = TextAnchor.MiddleCenter, Color = enraged ? "0.996 0.502 0.098 1" : "0.980 0.741 0.184 1" },
                RectTransform = { AnchorMin = "0 0.56", AnchorMax = "1 0.98" }
            }, body);

            ui.Add(new CuiPanel
            {
                Image = { Color = "0.157 0.157 0.157 1" },
                RectTransform = { AnchorMin = "0.04 0.34", AnchorMax = "0.96 0.54" }
            }, body);
            if (frac > 0.001f)
            {
                float fillMax = 0.04f + 0.92f * frac;
                ui.Add(new CuiPanel
                {
                    Image = { Color = isCasting ? "0.984 0.286 0.204 1" : (enraged ? "0.800 0.141 0.114 1" : "0.996 0.502 0.098 1") },
                    RectTransform = { AnchorMin = "0.04 0.34", AnchorMax = $"{fillMax:F4} 0.54" }
                }, body);
            }

            string subKey = isCasting
                ? (castingSkill == "breath" ? "HudCastBreath" : (castingSkill == "charge" ? "HudCastCharge" : "HudCastFireball"))
                : (enraged ? "HudSubtitleEnrage" : "HudSubtitle");
            ui.Add(new CuiLabel
            {
                Text = { Text = L(player, subKey), FontSize = 11, Align = TextAnchor.MiddleCenter, Color = isCasting ? "0.980 0.741 0.184 1" : "0.835 0.769 0.631 1" },
                RectTransform = { AnchorMin = "0.02 0.02", AnchorMax = "0.98 0.32" }
            }, body);

            CuiHelper.AddUi(player, ui);
        }

        private void DestroyAllHuds()
        {
            if (hudViewers.Count == 0)
            {
                lastHudStates.Clear();
                return;
            }
            foreach (ulong id in hudViewers)
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, HudName);
            }
            hudViewers.Clear();
            lastHudStates.Clear();
        }

        private static string PositionToGrid(Vector3 pos)
        {
            const float cell = 146.3f;
            float half = World.Size * 0.5f;
            int col = Mathf.Clamp(Mathf.FloorToInt((pos.x + half) / cell), 0, 51);
            int row = Mathf.Clamp(Mathf.FloorToInt((half - pos.z) / cell), 0, 51);
            string letters = col < 26
                ? ((char)('A' + col)).ToString()
                : $"{(char)('A' + (col / 26 - 1))}{(char)('A' + (col % 26))}";
            return $"{letters}{row}";
        }

        #endregion

        #region Admin Commands

        private bool IsAuthorized(ConsoleSystem.Arg arg)
        {
            BasePlayer p = arg.Player();
            return p == null || p.IsAdmin || permission.UserHasPermission(p.UserIDString, AdminPerm);
        }

        [ConsoleCommand("animalboss.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (!IsAuthorized(arg)) return;
            bool alive = bossEntity != null && !bossEntity.IsDestroyed && !bossEntity.IsDead();
            long rem = Math.Max(0L, data.RespawnAtUnix - NowUnix());
            string posStr = alive ? $"{bossEntity.transform.position} ({PositionToGrid(bossEntity.transform.position)})" : "none";
            arg.ReplyWith($"AnimalBoss v{Version} name={settings.BossNameZh} alive={alive} hp={trackedHp:0}/{settings.MaxHealth:0} enraged={enraged} combat={inCombat} claim={claimOwner}({claimMembers.Count}) pos={posStr} marker={!string.IsNullOrEmpty(markerId)} hazards={activeHazards.Count} nextRespawnSec={rem}");
        }

        [ConsoleCommand("animalboss.respawn")]
        private void CmdRespawn(ConsoleSystem.Arg arg)
        {
            if (!IsAuthorized(arg)) return;
            CleanupLiveEntities(keepPersistence: false);
            bool ok = EnsureBossSpawned(forceNewSite: true, silent: false);
            arg.ReplyWith(ok
                ? $"Respawned {settings.BossNameZh} at {territoryPos} ({PositionToGrid(territoryPos)})."
                : "Failed to respawn AnimalBoss.");
        }

        [ConsoleCommand("animalboss.spawn_here")]
        private void CmdSpawnHere(ConsoleSystem.Arg arg)
        {
            if (!IsAuthorized(arg)) return;
            BasePlayer p = arg.Player();
            if (p == null)
            {
                arg.ReplyWith("animalboss.spawn_here must be run by an in-game admin.");
                return;
            }
            bool isLive = arg.HasArgs(1) && string.Equals(arg.GetString(0), "--live", StringComparison.OrdinalIgnoreCase);
            SyncLiveHpToData();
            if (dirty) SaveData();
            CleanupLiveEntities(keepPersistence: true);
            Vector3 targetPos = p.transform.position + p.eyes.HeadForward() * 8f;
            bool ok = EnsureBossSpawned(forceNewSite: false, silent: !isLive, explicitPos: targetPos, testSpawn: !isLive);
            arg.ReplyWith(ok
                ? $"Spawned {settings.BossNameZh} near you at {territoryPos} (testSpawn={!isLive})."
                : "Failed to spawn AnimalBoss.");
        }

        [ConsoleCommand("animalboss.kill")]
        private void CmdKill(ConsoleSystem.Arg arg)
        {
            if (!IsAuthorized(arg)) return;
            CleanupLiveEntities(keepPersistence: false);
            data.RespawnAtUnix = NowUnix() + (long)Mathf.RoundToInt(settings.Territory.MinRespawnMinutes * 60f);
            dirty = true;
            SaveData();
            arg.ReplyWith($"Removed {settings.BossNameZh}; next auto-spawn in {settings.Territory.MinRespawnMinutes:F0}m.");
        }

        [ConsoleCommand("animalboss.grant_pill")]
        private void CmdGrantPill(ConsoleSystem.Arg arg)
        {
            if (!IsAuthorized(arg)) return;
            ulong uid = arg.GetULong(0, 0UL);
            string zaoId = arg.GetString(1, "");
            int qty = Mathf.Clamp(arg.GetInt(2, 1), 1, 20);
            BasePlayer target = BasePlayer.FindByID(uid);
            if (target == null || !target.IsConnected || string.IsNullOrEmpty(zaoId))
            {
                arg.ReplyWith("Usage: animalboss.grant_pill <steamid> <zao_id> [qty]");
                return;
            }
            if (ZaoPills == null || !ZaoPills.IsLoaded || !(ZaoPills.Call("ZaoPills_CreateItem", zaoId, qty, target) is Item item))
            {
                arg.ReplyWith($"Failed to create ZaoPills item {zaoId}.");
                return;
            }
            target.GiveItem(item);
            arg.ReplyWith($"Granted {qty}x {zaoId} to {target.displayName}.");
        }

        [ConsoleCommand("animalboss.grant_card")]
        private void CmdGrantCard(ConsoleSystem.Arg arg)
        {
            if (!IsAuthorized(arg)) return;
            ulong uid = arg.GetULong(0, 0UL);
            string tier = arg.GetString(1, "elite");
            BasePlayer target = BasePlayer.FindByID(uid);
            if (target == null || !target.IsConnected)
            {
                arg.ReplyWith("Usage: animalboss.grant_card <steamid> <tier>");
                return;
            }
            if (OilRigWaves == null || !OilRigWaves.IsLoaded || !(OilRigWaves.Call("CreateCard", tier) is Item card))
            {
                arg.ReplyWith($"Failed to create OilRigWaves card {tier}.");
                return;
            }
            target.GiveItem(card);
            arg.ReplyWith($"Granted 1x {tier} oil rig card to {target.displayName}.");
        }

        #endregion
    }
}
