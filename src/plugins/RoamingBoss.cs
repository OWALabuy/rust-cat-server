// SPDX-License-Identifier: GPL-3.0-or-later
// RoamingBoss — Persistent melee roaming boss ("坤") with EventCore territory/backpack protection,
// zero-heal HP persistence, 5 telegraphed skills, half-HP minions, and ZaoPills giant blue pill drop.

using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("RoamingBoss", "OWALabuy", "1.0.0")]
    [Description("Persistent roaming melee boss (坤) with telegraphed skills, zero-heal persistence, and protected corpse backpack loot.")]
    public sealed class RoamingBoss : RustPlugin
    {
        private const string EventTag = "RoamingBoss";
        private const string PermAdmin = "roamingboss.admin";
        private const string ScarecrowPrefab = "assets/prefabs/npc/scarecrow/scarecrow.prefab";
        private const string SmokeGrenadePrefab = "assets/prefabs/tools/smoke grenade/grenade.smoke.deployed.prefab";
        private const string BackpackPrefab = "assets/prefabs/misc/item drop/item_drop_backpack.prefab";
        private const string ShockFxPrefab = "assets/prefabs/locks/keypad/effects/lock.code.shock.prefab";
        private const string ExplosionFxPrefab = "assets/prefabs/npc/patrol helicopter/effects/rocket_fireball_explosion.prefab";
        private const string BlinkFxPrefab = "assets/bundled/prefabs/fx/impacts/blunt/concrete/concrete1.prefab";
        private const string RadSoundPrefab = "assets/bundled/prefabs/fx/radiation/geiger_counter_high.prefab";
        private const string HudName = "RoamingBoss.Hud";

        [PluginReference] private Plugin EventCore;
        [PluginReference] private Plugin ZaoPills;
        [PluginReference] private Plugin OilRigWaves;
        [PluginReference] private Plugin Economics;
        [PluginReference] private Plugin CatExperience;
        [PluginReference] private Plugin CatRaidMe;

        private PluginConfig settings;
        private StoreData data;
        private bool ready;
        private bool dirty;
        private bool dataLoadFailed;
        private bool unloading;
        private bool isTestSpawn;
        private bool testMinionsSpawned;

        private Timer tickTimer;
        private Timer saveTimer;

        // Runtime active boss state
        private ScarecrowNPC bossEntity;
        private ulong bossNetId;
        private float trackedHp;
        private Vector3 territoryPos;
        private string markerId;
        private Vector3 lastMarkerPos;
        private string lastMarkerLabel;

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

        private readonly Dictionary<ulong, ScarecrowNPC> minions = new Dictionary<ulong, ScarecrowNPC>();
        private readonly Dictionary<ulong, float> minionNextAttack = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> activeEntityIds = new HashSet<ulong>();
        private readonly HashSet<ulong> pendingCorpseBossIds = new HashSet<ulong>();
        private readonly HashSet<ulong> pendingCorpseMinionIds = new HashSet<ulong>();
        private readonly HashSet<ulong> hudViewers = new HashSet<ulong>();
        private readonly Dictionary<ulong, HudRenderState> lastHudStates = new Dictionary<ulong, HudRenderState>();
        private readonly Dictionary<ulong, float> testDamageByPlayer = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> rejectNoticeAt = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> losLostSince = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> lastHitByPlayer = new Dictionary<ulong, float>();
        private readonly List<Vector3> cachedMonumentPositions = new List<Vector3>();

        // Combat & claim state
        private ulong claimOwner;
        private readonly HashSet<ulong> claimMembers = new HashSet<ulong>();
        private bool inCombat;
        private float combatStartTime;
        private float teamAbsentSince;
        private float nextMarkerUpdate;
        private float nextHudUpdate;
        private float nextPatrolStep;
        private float nextBasicAttackAllowed;
        private float nextAnySkillAllowed;
        private float nextBlinkAllowed;
        private float nextShockAllowed;
        private float nextSmokeAllowed;
        private float nextRadAllowed;
        private float smokeUntil;
        private float postRecoveryUntil;

        // Pending telegraphed skill cast
        private string castingSkill; // "shock" | "rad" | null
        private float castFinishTime;
        private ulong castTargetId;
        private Vector3 castOrigin;

        // Guard flag when boss applies direct skill damage
        private bool applyingSkillDamage;

        #region Config & Data

        private sealed class WeaponDropEntry
        {
            public string Shortname = "lmg.m249";
            public int Weight = 35;
        }

        private sealed class LootConfig
        {
            public float BackpackProtectSeconds = 1800f;
            public string GiantPillZaoId = "blue_giant";
            public int GiantPillAmount = 1;
            public string CatalystZaoId = "neural_catalyst";
            public int CatalystAmount = 2;
            public string HeartZaoId = "strong_heart";
            public int HeartAmount = 2;
            public double TeamCatCoins = 250.0;
            public string ExperienceEventKey = "roaming_boss_kun";
            public int FallbackXpPerPlayer = 500;
            public int C4Min = 3;
            public int C4Max = 6;
            public int RocketMin = 4;
            public int RocketMax = 8;
            public int HqmMin = 60;
            public int HqmMax = 100;
            public float OilCardChance = 0.35f;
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

        private sealed class PlayerDamageConfig
        {
            public float DefaultMeleeDamage = 40f;
            public float HeadshotMultiplier = 1.25f;
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, float> WeaponDamageOverrides = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
            {
                ["jackhammer"] = 10f,
                ["chainsaw"] = 10f,
                ["rock"] = 15f,
                ["knife.bone"] = 30f,
                ["knife.combat"] = 40f,
                ["knife.butcher"] = 40f,
                ["knife.skinning"] = 40f,
                ["spear.wooden"] = 35f,
                ["spear.stone"] = 40f,
                ["paddle"] = 35f,
                ["pitchfork"] = 45f,
                ["sickle"] = 45f,
                ["boomerang"] = 45f,
                ["machete"] = 50f,
                ["salvaged.sword"] = 55f,
                ["mace"] = 60f,
                ["longsword"] = 65f,
                ["salvaged.cleaver"] = 65f
            };
        }

        private sealed class SkillConfig
        {
            public float BasicSlashDamage = 35f;
            public float BasicSlashMinInterval = 2.5f;
            public float GlobalSkillGap = 6.0f;

            public float BlinkCooldown = 18f;
            public float BlinkFirstEarliest = 8f;
            public float BlinkMinDist = 3f;
            public float BlinkMaxDist = 5f;
            public float BlinkPostBuffer = 0.8f;

            public float ShockCooldown = 24f;
            public float ShockFirstEarliest = 14f;
            public float ShockTriggerRange = 6.5f;
            public float ShockRadius = 4.2f;
            public float ShockDamage = 90f;
            public float ShockWindup = 1.5f;
            public float ShockRecovery = 2.0f;

            public float SmokeCooldown = 60f;
            public float SmokeFirstEarliest = 45f;
            public float SmokeDuration = 6.0f;

            public float RadCooldown = 30f;
            public float RadFirstEarliest = 20f;
            public float RadRange = 24f;
            public float RadWindup = 1.2f;
            public float RadAdd = 25f;
            public float RadCap = 65f;

            public float HealOnPlayerKill = 300f;

            public float MinionHpThreshold = 0.50f;
            public int MinionCount = 2;
            public float MinionHealth = 120f;
            public float MinionSlashDamage = 12f;
            public float MinionSlashMinInterval = 3.0f;
        }

        private sealed class TerritoryConfig
        {
            public float PatrolRadius = 35f;
            public float CombatRadius = 70f;
            public float DeaggroDistance = 25f;
            public float DeaggroSeconds = 3.0f;
            public float ClaimReleaseSeconds = 300f;
            public float MinRespawnMinutes = 30f;
            public float MaxRespawnMinutes = 45f;
            public float MinElevation = 18f;
            public float MaxSlope = 32f;
            public float MinBuildingDistance = 100f;
            public float MinMonumentDistance = 140f;
            public float MarkerRadius = 0.45f;
            public string MarkerColorHex = "#E53935";
            public string MarkerOutlineHex = "#000000";
            public float MarkerAlpha = 0.65f;
        }

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public string BossNameZh = "坤";
            public string BossNameEn = "Kun";
            public string BossNameRu = "Кун";
            public string MinionNameZh = "小黑子";
            public string MinionNameEn = "Hater Minion";
            public string MinionNameRu = "Приспешник";
            public float MaxHealth = 10000f;
            public string BossWeaponShortname = "machete";
            public string MinionWeaponShortname = "machete";
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> BossAttire = new List<string> { "chicken.costume", "attire.nesthat" };
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> MinionAttire = new List<string> { "hoodie", "pants", "shoes.boots" };
            public TerritoryConfig Territory = new TerritoryConfig();
            public PlayerDamageConfig PlayerDamage = new PlayerDamageConfig();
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
            public bool MinionsSpawned;
            public long RespawnAtUnix;
            public Dictionary<ulong, float> DamageByPlayer = new Dictionary<ulong, float>();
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
                PrintWarning("Invalid RoamingBoss config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }
            SanitizeConfig();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        private void SanitizeConfig()
        {
            if (settings.Territory == null) settings.Territory = new TerritoryConfig();
            if (settings.PlayerDamage == null) settings.PlayerDamage = new PlayerDamageConfig();
            if (settings.PlayerDamage.WeaponDamageOverrides == null)
                settings.PlayerDamage.WeaponDamageOverrides = new PlayerDamageConfig().WeaponDamageOverrides;
            if (settings.Skills == null) settings.Skills = new SkillConfig();
            if (settings.Loot == null) settings.Loot = new LootConfig();
            settings.MaxHealth = Mathf.Clamp(settings.MaxHealth, 500f, 200000f);
            settings.PlayerDamage.DefaultMeleeDamage = Mathf.Clamp(settings.PlayerDamage.DefaultMeleeDamage, 1f, 5000f);
            settings.PlayerDamage.HeadshotMultiplier = Mathf.Clamp(settings.PlayerDamage.HeadshotMultiplier, 1f, 3f);
            settings.Territory.PatrolRadius = Mathf.Clamp(settings.Territory.PatrolRadius, 10f, 120f);
            settings.Territory.CombatRadius = Mathf.Clamp(settings.Territory.CombatRadius, settings.Territory.PatrolRadius, 150f);
            settings.Territory.MinRespawnMinutes = Mathf.Clamp(settings.Territory.MinRespawnMinutes, 1f, 360f);
            settings.Territory.MaxRespawnMinutes = Mathf.Clamp(settings.Territory.MaxRespawnMinutes, settings.Territory.MinRespawnMinutes, 720f);
            settings.Skills.BasicSlashDamage = Mathf.Clamp(settings.Skills.BasicSlashDamage, 5f, 2000f);
            settings.Skills.ShockDamage = Mathf.Clamp(settings.Skills.ShockDamage, 10f, 5000f);
            settings.Skills.MinionSlashDamage = Mathf.Clamp(settings.Skills.MinionSlashDamage, 5f, 1000f);
            settings.Skills.HealOnPlayerKill = Mathf.Clamp(settings.Skills.HealOnPlayerKill, 0f, settings.MaxHealth);
            settings.Skills.RadCap = Mathf.Clamp(settings.Skills.RadCap, 10f, 95f);
            if (settings.BossAttire == null) settings.BossAttire = new List<string> { "chicken.costume", "attire.nesthat" };
            if (settings.MinionAttire == null) settings.MinionAttire = new List<string> { "hoodie", "pants", "shoes.boots" };
            if (settings.Loot.GuaranteedWeapons == null || settings.Loot.GuaranteedWeapons.Count == 0)
            {
                settings.Loot.GuaranteedWeapons = new List<WeaponDropEntry>
                {
                    new WeaponDropEntry { Shortname = "lmg.m249", Weight = 35 },
                    new WeaponDropEntry { Shortname = "rifle.l96", Weight = 25 },
                    new WeaponDropEntry { Shortname = "rifle.m16a2", Weight = 20 },
                    new WeaponDropEntry { Shortname = "minigun", Weight = 20 }
                };
            }
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#F39C12>[Roaming Boss]</color> ",
                ["Spawned"] = "{0} has appeared in the highlands ({1}). Melee & thrown blades only—guns and bows deal zero damage!",
                ["Claimed"] = "{0} challenged {1} in melee! Claim locked to their team (5 min away forfeits claim).",
                ["Released"] = "{0} broke free ({1}/{2} HP left). Any team may now claim and finish the fight!",
                ["MeleeOnly"] = "{0} only takes melee & thrown blade damage—firearms, bows, and explosives have no effect!",
                ["OtherTeam"] = "{0} is currently claimed by another team.",
                ["SkillMinions"] = "{0}: \"Flock of haters, peck 'em down!\" (2 minions spawned—guns work on them!)",
                ["BossHealOnKill"] = "{0} cackles over {1}'s fall and heals +{2} HP ({3} HP left)!",
                ["Killed"] = "{0} was slain by {1}! Protected loot backpack dropped (Giant Blue Pill + top-tier loot, 30 min lock).",
                ["CoinAward"] = "Boss bounty credited: +{0} Cat Coins ({1}% damage share).",
                ["HudCastShock"] = "CASTING: SHOULDER SLAM — BACK OFF!",
                ["HudCastRad"] = "CASTING: RADIATION PULSE",
                ["HudMeleeHint"] = "Melee / Thrown Blades Only · Kills Heal Boss"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#F39C12>[野外首领]</color> ",
                ["Spawned"] = "野外近战首领【{0}】已现身于山地（{1}）！仅吃近战与投掷冷兵器，枪械弓弩无效。",
                ["Claimed"] = "{0} 向【{1}】发起近战对决，领地归属已锁定当前队伍（全队离开或离线满 5 分钟释放残血）。",
                ["Released"] = "【{0}】已恢复自由身（剩余血量 {1}/{2}），任何队伍均可接手！",
                ["MeleeOnly"] = "【{0}】只吃近战与投掷冷兵器，枪械、弓弩、爆炸物与炮塔均无效！",
                ["OtherTeam"] = "【{0}】当前已由其他队伍认领，请勿干扰。",
                ["SkillMinions"] = "【{0}】：“小黑子们，露出鸡脚了吧！”（已召唤 2 名随从，随从可用枪清理！）",
                ["BossHealOnKill"] = "【{0}】踩着 {1} 的倒地身影桀桀大笑，吸回了 +{2} 血（当前 {3} HP）！",
                ["Killed"] = "【{0}】已被 {1} 击杀！专属尸体包已掉落（必出巨型蓝色药丸与顶级战利品，保护 30 分钟）。",
                ["CoinAward"] = "击杀首领赏金已到账：+{0} 猫币（伤害贡献 {1}%）。",
                ["HudCastShock"] = "蓄力中：铁山靠（电击震荡）— 快后撤！",
                ["HudCastRad"] = "蓄力中：定向高能辐射",
                ["HudMeleeHint"] = "仅吃近战与投掷冷兵器 · 击杀玩家回血"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#F39C12>[Полевой босс]</color> ",
                ["Spawned"] = "Полевой босс [{0}] появился в горах ({1})! Урон только в ближнем бою и метательными клинками.",
                ["Claimed"] = "{0} вступил в бой с [{1}]! Территория закреплена за командой (сброс через 5 мин отсутствия).",
                ["Released"] = "[{0}] снова свободен (осталось {1}/{2} HP). Любая команда может добить босса!",
                ["MeleeOnly"] = "[{0}] получает урон только от ближнего боя и метательных клинков — огнестрел и луки бесполезны!",
                ["OtherTeam"] = "[{0}] уже занят другой командой.",
                ["SkillMinions"] = "[{0}]: «Хейтеры, в атаку!» (Призваны 2 приспешника — по ним можно стрелять!)",
                ["BossHealOnKill"] = "[{0}] хохочет над падением {1} и восстанавливает +{2} HP (осталось {3} HP)!",
                ["Killed"] = "[{0}] повержен командой {1}! Выпал защищённый рюкзак с Гигантской синей пилюлей (защита 30 мин).",
                ["CoinAward"] = "Награда за босса: +{0} котомонет (вклад по урону: {1}%).",
                ["HudCastShock"] = "ЗАРЯД: УДАР ГОРОЙ — ОТОЙДИТЕ!",
                ["HudCastRad"] = "ЗАРЯД: РАДИАЦИОННЫЙ ИМПУЛЬС",
                ["HudMeleeHint"] = "Только ближний бой · Убийства лечат босса"
            }, this, "ru");
        }

        private string GetLangCode(BasePlayer player)
        {
            if (player == null) return "en";
            string code = lang.GetLanguage(player.UserIDString);
            if (string.IsNullOrEmpty(code)) return "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            return "en";
        }

        private static string JoinDisplayNames(params string[] parts)
        {
            var list = new List<string>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(parts[i])) list.Add(parts[i].Trim());
            }
            return string.Join(" / ", list);
        }

        private string BossEntityDisplayName() => JoinDisplayNames(settings.BossNameEn, settings.BossNameZh, settings.BossNameRu);

        private string MinionEntityDisplayName() => JoinDisplayNames(settings.MinionNameEn, settings.MinionNameZh, settings.MinionNameRu);

        private string BossDisplayName(BasePlayer player = null)
        {
            string code = GetLangCode(player);
            if (code == "zh-CN") return settings.BossNameZh;
            if (code == "ru") return settings.BossNameRu;
            return settings.BossNameEn;
        }

        private string L(BasePlayer player, string key, params object[] args)
        {
            string raw = lang.GetMessageByLanguage(key, this, GetLangCode(player));
            return args == null || args.Length == 0 ? raw : string.Format(CultureInfo.InvariantCulture, raw, args);
        }

        private void Tell(BasePlayer player, string key, params object[] args)
        {
            if (player == null || !player.IsConnected) return;
            player.ChatMessage(L(player, "Prefix") + L(player, key, args));
        }

        private void BroadcastAll(string key, Func<BasePlayer, object[]> argsFactory)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected) continue;
                Tell(p, key, argsFactory(p));
            }
        }

        private void TellNearby(string key, Func<BasePlayer, object[]> argsFactory)
        {
            Vector3 center = bossEntity != null && !bossEntity.IsDestroyed ? bossEntity.transform.position : territoryPos;
            float rangeSq = settings.Territory.CombatRadius * settings.Territory.CombatRadius;
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected) continue;
                if ((p.transform.position - center).sqrMagnitude <= rangeSq)
                    Tell(p, key, argsFactory(p));
            }
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            permission.RegisterPermission(PermAdmin, this);
            if (ScarecrowNPC.NextBeanCanAllowedTime > Time.time + 3600f)
            {
                ScarecrowNPC.NextBeanCanAllowedTime = Time.time;
            }
            LoadData();
        }

        private void OnServerInitialized()
        {
            unloading = false;
            if (ScarecrowNPC.NextBeanCanAllowedTime > Time.time + 3600f)
            {
                ScarecrowNPC.NextBeanCanAllowedTime = Time.time;
            }
            EnsureMapIdentity();
            CacheMonumentPositions();
            ready = settings.Enabled;
            if (!ready) return;

            tickTimer = timer.Every(0.25f, BossTick);
            saveTimer = timer.Every(60f, SaveDataIfDirty);

            if (data.BossAlive || data.RespawnAtUnix <= NowUnix())
            {
                timer.Once(3f, () =>
                {
                    if (!unloading && ready && (bossEntity == null || bossEntity.IsDestroyed))
                        EnsureBossSpawned(forceNewSite: false, silent: data.BossAlive);
                });
            }
        }

        private void OnNewSave(string filename)
        {
            CleanupLiveEntities(keepPersistence: false);
            if (dataLoadFailed) return;

            data = new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size,
                HasTerritory = false,
                BossAlive = false,
                SavedHealth = settings.MaxHealth,
                MinionsSpawned = false,
                RespawnAtUnix = 0,
                DamageByPlayer = new Dictionary<ulong, float>()
            };
            dirty = true;
            SaveData();
        }

        private void OnServerSave()
        {
            SyncLiveHpToData();
            SaveDataIfDirty();
        }

        private void Unload()
        {
            unloading = true;
            ready = false;

            tickTimer?.Destroy();
            tickTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                SyncLiveHpToData();
                SaveDataIfDirty();
            }
            catch (Exception ex)
            {
                PrintError("Failed saving RoamingBoss state during Unload: " + ex.Message);
            }
            finally
            {
                DestroyAllHuds();
                CleanupLiveEntities(keepPersistence: true);
            }
        }

        private void LoadData()
        {
            dataLoadFailed = false;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                try
                {
                    StoreData loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                    if (loaded == null)
                    {
                        dataLoadFailed = true;
                        PrintError("RoamingBoss data file exists but deserialized to null; write-back locked to protect original save.");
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
                    PrintError("Failed reading existing RoamingBoss data; write-back locked to protect original save: " + ex.Message);
                    data = new StoreData();
                }
            }
            else
            {
                data = new StoreData();
            }

            if (data.DamageByPlayer == null)
            {
                data.DamageByPlayer = new Dictionary<ulong, float>();
            }
        }

        private void SaveData()
        {
            if (dataLoadFailed || data == null) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to write RoamingBoss data: " + ex.Message);
            }
        }

        private void SaveDataIfDirty()
        {
            if (dirty) SaveData();
        }

        private void EnsureMapIdentity()
        {
            if (dataLoadFailed || data == null) return;
            string wipeId = SaveRestore.WipeId ?? string.Empty;
            uint seed = World.Seed;
            uint size = World.Size;
            if (data.DamageByPlayer == null)
                data.DamageByPlayer = new Dictionary<ulong, float>();
            if (data.WipeId != wipeId || data.Seed != seed || data.WorldSize != size)
            {
                data = new StoreData
                {
                    WipeId = wipeId,
                    Seed = seed,
                    WorldSize = size,
                    HasTerritory = false,
                    BossAlive = false,
                    SavedHealth = settings.MaxHealth,
                    MinionsSpawned = false,
                    RespawnAtUnix = 0,
                    DamageByPlayer = new Dictionary<ulong, float>()
                };
                dirty = true;
                SaveData();
            }
        }

        private void SyncLiveHpToData()
        {
            if (isTestSpawn) return;
            if (bossEntity != null && !bossEntity.IsDestroyed && !bossEntity.IsDead())
            {
                data.BossAlive = true;
                data.SavedHealth = Mathf.Clamp(trackedHp, 1f, settings.MaxHealth);
                dirty = true;
            }
        }

        [HookMethod("GetBossPosition")]
        private object GetBossPosition() => bossEntity != null && !bossEntity.IsDestroyed ? (object)bossEntity.transform.position : null;

        private static long NowUnix() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        #endregion

        #region Territory Selection & Spawning

        private bool FindMountainTerritory(out Vector3 pos)
        {
            float half = Mathf.Max(300f, World.Size * 0.44f);
            bool hasPrev = data.HasTerritory;
            Vector3 prev = new Vector3(data.HomeX, data.HomeY, data.HomeZ);
            const float minRelocateDistSq = 500f * 500f;

            var farCandidates = new List<Vector3>();
            var allCandidates = new List<Vector3>();

            for (int attempt = 0; attempt < 260; attempt++)
            {
                float x = UnityEngine.Random.Range(-half, half);
                float z = UnityEngine.Random.Range(-half, half);
                if (!IsValidBossSite(x, z, out Vector3 candidate, out _))
                    continue;

                allCandidates.Add(candidate);
                if (!hasPrev)
                {
                    farCandidates.Add(candidate);
                }
                else
                {
                    Vector3 d = candidate - prev;
                    d.y = 0f;
                    if (d.sqrMagnitude >= minRelocateDistSq)
                        farCandidates.Add(candidate);
                }
            }

            if (farCandidates.Count > 0)
            {
                pos = farCandidates[UnityEngine.Random.Range(0, farCandidates.Count)];
                return true;
            }

            if (allCandidates.Count > 0)
            {
                pos = allCandidates[UnityEngine.Random.Range(0, allCandidates.Count)];
                return true;
            }

            // Relaxed fallback: any dry inland point clear of buildings & monuments
            for (int attempt = 0; attempt < 120; attempt++)
            {
                float x = UnityEngine.Random.Range(-half, half);
                float z = UnityEngine.Random.Range(-half, half);
                if (IsValidBossSite(x, z, out Vector3 candidate, out _, relaxed: true))
                {
                    pos = candidate;
                    return true;
                }
            }

            pos = Vector3.zero;
            return false;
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

            if (WaterLevel.Test(ground + Vector3.up * 0.3f, true, false))
                return false;
            return true;
        }

        private bool IsValidBossSite(float x, float z, out Vector3 result, out float elevation, bool relaxed = false)
        {
            result = Vector3.zero;
            elevation = 0f;
            if (TerrainMeta.HeightMap == null) return false;

            Vector3 probe = new Vector3(x, 0f, z);
            float h = TerrainMeta.HeightMap.GetHeight(probe);
            float w = TerrainMeta.WaterMap != null ? TerrainMeta.WaterMap.GetHeight(probe) : 0f;
            if (h <= w + 2.5f) return false;

            elevation = h - w;
            float minElev = relaxed ? 4f : settings.Territory.MinElevation;
            if (elevation < minElev) return false;

            probe.y = h;
            float slope = Vector3.Angle(TerrainMeta.HeightMap.GetNormal(probe), Vector3.up);
            if (slope > (relaxed ? 40f : settings.Territory.MaxSlope))
                return false;

            if (TerrainMeta.TopologyMap != null)
            {
                int topo = TerrainMeta.TopologyMap.GetTopology(probe);
                const int forbidden =
                    (int)TerrainTopology.Enum.Ocean |
                    (int)TerrainTopology.Enum.River |
                    (int)TerrainTopology.Enum.Lake |
                    (int)TerrainTopology.Enum.Road |
                    (int)TerrainTopology.Enum.Roadside |
                    (int)TerrainTopology.Enum.Rail |
                    (int)TerrainTopology.Enum.Railside |
                    (int)TerrainTopology.Enum.Monument |
                    (int)TerrainTopology.Enum.Building;
                if ((topo & forbidden) != 0) return false;
            }

            if (IsNearMonument(probe, settings.Territory.MinMonumentDistance)) return false;
            if (IsNearPlayerBuilding(probe, settings.Territory.MinBuildingDistance)) return false;

            if (!SampleGroundPoint(probe, out Vector3 ground)) return false;
            // Avoid spawning on steep rock overhang far above terrain
            if (Mathf.Abs(ground.y - h) > 3.5f) return false;

            result = ground;
            return true;
        }

        private void CacheMonumentPositions()
        {
            cachedMonumentPositions.Clear();
            MonumentInfo[] monuments = UnityEngine.Object.FindObjectsOfType<MonumentInfo>();
            if (monuments == null) return;
            for (int i = 0; i < monuments.Length; i++)
            {
                if (monuments[i] != null)
                    cachedMonumentPositions.Add(monuments[i].transform.position);
            }
        }

        private bool IsNearMonument(Vector3 pos, float minDist)
        {
            if (cachedMonumentPositions.Count == 0) return false;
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
            var list = Facepunch.Pool.Get<List<BuildingPrivlidge>>();
            try
            {
                Vis.Entities(pos, minDist, list);
                return list.Count > 0;
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref list);
            }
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
                if (SampleGroundPoint(spawnPos, out Vector3 g))
                    spawnPos = g;
            }
            else if (!forceNewSite && data.HasTerritory)
            {
                spawnPos = new Vector3(data.HomeX, data.HomeY, data.HomeZ);
                if (IsNearPlayerBuilding(spawnPos, settings.Territory.MinBuildingDistance * 0.7f))
                {
                    if (!FindMountainTerritory(out spawnPos))
                    {
                        PrintWarning("RoamingBoss: failed to relocate away from player building.");
                        return false;
                    }
                }
            }
            else
            {
                if (!FindMountainTerritory(out spawnPos))
                {
                    PrintWarning("RoamingBoss: failed to find a suitable mountain territory.");
                    return false;
                }
            }

            territoryPos = spawnPos;
            float hp;
            if (testSpawn)
            {
                hp = settings.MaxHealth;
                testMinionsSpawned = false;
                testDamageByPlayer.Clear();
            }
            else
            {
                if (!explicitPos.HasValue)
                {
                    data.HasTerritory = true;
                    data.HomeX = spawnPos.x;
                    data.HomeY = spawnPos.y;
                    data.HomeZ = spawnPos.z;
                }

                hp = (!explicitPos.HasValue && data.BossAlive && data.SavedHealth > 1f && data.SavedHealth <= settings.MaxHealth)
                    ? data.SavedHealth
                    : settings.MaxHealth;
                if (explicitPos.HasValue || !data.BossAlive)
                {
                    data.MinionsSpawned = false;
                    data.DamageByPlayer?.Clear();
                    hp = settings.MaxHealth;
                }
            }

            var npc = GameManager.server.CreateEntity(ScarecrowPrefab, spawnPos, Quaternion.identity) as ScarecrowNPC;
            if (npc == null)
            {
                PrintWarning("RoamingBoss: failed to instantiate ScarecrowNPC.");
                return false;
            }

            npc.enableSaving = false;
            npc.Spawn();

            isTestSpawn = testSpawn;
            ConfigureNpcAsBoss(npc, hp);
            bossEntity = npc;
            bossNetId = npc.net.ID.Value;
            activeEntityIds.Add(bossNetId);
            trackedHp = hp;

            if (!testSpawn)
            {
                data.BossAlive = true;
                data.SavedHealth = hp;
                data.RespawnAtUnix = 0;
                dirty = true;
                SaveData();
            }

            ResetCombatState();
            EventCore?.Call("RegisterEntity", npc, EventTag, 0UL, null, "kun");
            CreateOrUpdateMarker();

            if (!silent)
            {
                string grid = PositionToGrid(spawnPos);
                BroadcastAll("Spawned", p => new object[] { BossDisplayName(p), grid });
            }

            Puts($"Spawned RoamingBoss '{settings.BossNameZh}' (test={testSpawn}) at {spawnPos} ({PositionToGrid(spawnPos)}) HP={hp:F0}/{settings.MaxHealth:F0}");
            return true;
        }

        private void ConfigureNpcAsBoss(ScarecrowNPC npc, float hp)
        {
            npc.displayName = BossEntityDisplayName();
            npc.startHealth = settings.MaxHealth;
            npc.InitializeHealth(hp, settings.MaxHealth);
            npc.BlockClothingOnCorpse = true;
            npc.RoamAroundHomePoint = true;
            npc.LootSpawnSlots = Array.Empty<LootContainer.LootSpawnSlot>();
            npc.bonusLootSlots = Array.Empty<LootContainer.LootSpawnSlot>();
            npc.BaseAttackRate = Mathf.Max(1.5f, settings.Skills.BasicSlashMinInterval);

            EquipNpcLoadout(npc, settings.BossAttire, settings.BossWeaponShortname);
            npc.SendNetworkUpdate();
        }

        private void EquipNpcLoadout(ScarecrowNPC npc, List<string> attire, string weaponShortname)
        {
            if (npc?.inventory == null) return;
            npc.inventory.Strip();

            if (attire != null)
            {
                foreach (string shortname in attire)
                {
                    if (string.IsNullOrWhiteSpace(shortname)) continue;
                    Item piece = ItemManager.CreateByName(shortname.Trim(), 1);
                    if (piece != null && !piece.MoveToContainer(npc.inventory.containerWear))
                        piece.Remove();
                }
            }

            if (!string.IsNullOrWhiteSpace(weaponShortname))
            {
                Item wep = ItemManager.CreateByName(weaponShortname.Trim(), 1);
                if (wep != null)
                {
                    if (!wep.MoveToContainer(npc.inventory.containerBelt, 0))
                        wep.Remove();
                }
            }

            npc.EquipWeapon(true);
        }

        private void SpawnMinions()
        {
            if (bossEntity == null || bossEntity.IsDestroyed) return;
            if (isTestSpawn)
            {
                testMinionsSpawned = true;
            }
            else
            {
                data.MinionsSpawned = true;
                dirty = true;
            }

            Vector3 origin = bossEntity.transform.position;
            int count = Mathf.Clamp(settings.Skills.MinionCount, 1, 6);
            for (int i = 0; i < count; i++)
            {
                float angle = (360f / count) * i + UnityEngine.Random.Range(-25f, 25f);
                Vector3 offset = Quaternion.Euler(0f, angle, 0f) * Vector3.forward * 3.2f;
                Vector3 pos = origin + offset;
                if (SampleGroundPoint(pos, out Vector3 gPos))
                    pos = gPos;
                else
                    pos = origin;

                var m = GameManager.server.CreateEntity(ScarecrowPrefab, pos, Quaternion.identity) as ScarecrowNPC;
                if (m == null) continue;
                m.enableSaving = false;
                m.Spawn();
                m.displayName = MinionEntityDisplayName();
                m.startHealth = settings.Skills.MinionHealth;
                m.InitializeHealth(settings.Skills.MinionHealth, settings.Skills.MinionHealth);
                m.BlockClothingOnCorpse = true;
                m.LootSpawnSlots = Array.Empty<LootContainer.LootSpawnSlot>();
                m.bonusLootSlots = Array.Empty<LootContainer.LootSpawnSlot>();
                m.BaseAttackRate = Mathf.Max(2.0f, settings.Skills.MinionSlashMinInterval);
                EquipNpcLoadout(m, settings.MinionAttire, settings.MinionWeaponShortname);
                m.SendNetworkUpdate();

                ulong id = m.net.ID.Value;
                minions[id] = m;
                activeEntityIds.Add(id);
                EventCore?.Call("RegisterEntity", m, EventTag, claimOwner, claimMembers, "kun_minion");
            }

            TellNearby("SkillMinions", p => new object[] { BossDisplayName(p) });
        }

        private void CleanupLiveEntities(bool keepPersistence)
        {
            RemoveMarker();

            foreach (var kv in new List<KeyValuePair<ulong, ScarecrowNPC>>(minions))
            {
                var m = kv.Value;
                if (m != null && !m.IsDestroyed)
                {
                    EventCore?.Call("UnregisterEntity", m);
                    m.Kill();
                }
            }
            minions.Clear();
            minionNextAttack.Clear();

            if (bossEntity != null && !bossEntity.IsDestroyed)
            {
                EventCore?.Call("UnregisterEntity", bossEntity);
                bossEntity.Kill();
            }
            bossEntity = null;
            bossNetId = 0UL;
            trackedHp = 0f;
            activeEntityIds.Clear();
            pendingCorpseBossIds.Clear();
            pendingCorpseMinionIds.Clear();
            testDamageByPlayer.Clear();
            testMinionsSpawned = false;
            bool wasTest = isTestSpawn;
            isTestSpawn = false;

            ResetCombatState();
            if (!keepPersistence && !wasTest)
            {
                data.BossAlive = false;
                data.SavedHealth = settings.MaxHealth;
                data.MinionsSpawned = false;
                dirty = true;
            }
        }

        private void ResetCombatState()
        {
            claimOwner = 0UL;
            claimMembers.Clear();
            inCombat = false;
            teamAbsentSince = 0f;
            castingSkill = null;
            castTargetId = 0UL;
            smokeUntil = 0f;
            postRecoveryUntil = 0f;
            losLostSince.Clear();
            lastHitByPlayer.Clear();
            DestroyAllHuds();
        }

        #endregion

        #region Combat AI, Skills & Claim Rules

        private void BossTick()
        {
            if (unloading || !ready) return;

            // Respawn scheduler when boss is dead
            if (bossEntity == null || bossEntity.IsDestroyed || bossEntity.IsDead())
            {
                if (data.RespawnAtUnix > 0 && NowUnix() >= data.RespawnAtUnix)
                {
                    EnsureBossSpawned(forceNewSite: true, silent: false);
                }
                return;
            }

            float now = Time.realtimeSinceStartup;

            // Strictly enforce zero HP regeneration
            if (bossEntity.health > trackedHp + 0.01f)
            {
                bossEntity.health = trackedHp;
                bossEntity.SendNetworkUpdate();
            }
            else if (bossEntity.health < trackedHp)
            {
                trackedHp = bossEntity.health;
                if (!isTestSpawn)
                {
                    data.SavedHealth = trackedHp;
                    dirty = true;
                }
            }

            // Clean up dead minion refs
            if (minions.Count > 0)
            {
                var deadIds = Facepunch.Pool.Get<List<ulong>>();
                foreach (var kv in minions)
                {
                    if (kv.Value == null || kv.Value.IsDestroyed || kv.Value.IsDead())
                        deadIds.Add(kv.Key);
                }
                for (int i = 0; i < deadIds.Count; i++)
                {
                    minions.Remove(deadIds[i]);
                    minionNextAttack.Remove(deadIds[i]);
                    activeEntityIds.Remove(deadIds[i]);
                }
                Facepunch.Pool.FreeUnmanaged(ref deadIds);
            }

            // Periodic map marker sync (every 5s)
            if (now >= nextMarkerUpdate)
            {
                nextMarkerUpdate = now + 5f;
                CreateOrUpdateMarker();
            }

            // Claim release & combat target evaluation
            if (claimOwner != 0UL)
            {
                bool anyInZone = HasAnyClaimMemberInZone();
                if (!anyInZone)
                {
                    if (teamAbsentSince <= 0f) teamAbsentSince = now;
                    else if (now - teamAbsentSince >= settings.Territory.ClaimReleaseSeconds)
                    {
                        ReleaseClaim();
                        return;
                    }
                }
                else
                {
                    teamAbsentSince = 0f;
                }
            }

            // Finish pending telegraphed cast if active
            if (castingSkill != null)
            {
                if (now >= castFinishTime)
                    ExecutePendingCast(now);
                else
                    UpdateCombatHuds(now);
                return;
            }

            // Post-skill recovery pause
            if (now < postRecoveryUntil)
            {
                UpdateCombatHuds(now);
                return;
            }

            // Find valid combat target among claiming team
            BasePlayer target = inCombat ? FindBestEngagedTarget(now) : null;
            if (target == null)
            {
                // Return / patrol gently around territory center (zero heal)
                if (now >= nextPatrolStep)
                {
                    nextPatrolStep = now + 5f;
                    Vector3 bossPos = bossEntity.transform.position;
                    float distHome = Vector3.Distance(bossPos, territoryPos);
                    if (distHome > settings.Territory.PatrolRadius)
                        MoveNpcToward(bossEntity, territoryPos, BaseNavigator.NavigationSpeed.Normal);
                    else
                    {
                        Vector2 rnd = UnityEngine.Random.insideUnitCircle * (settings.Territory.PatrolRadius * 0.6f);
                        Vector3 roam = territoryPos + new Vector3(rnd.x, 0f, rnd.y);
                        if (SampleGroundPoint(roam, out Vector3 gRoam))
                            MoveNpcToward(bossEntity, gRoam, BaseNavigator.NavigationSpeed.Slow);
                    }
                }

                // Clear combat HUDs when no one is actively engaged in zone
                if (claimOwner == 0UL || !HasAnyClaimMemberInZone())
                    DestroyAllHuds();
                else
                    UpdateCombatHuds(now);
                return;
            }

            // Keep boss tethered inside combat radius
            if (Vector3.Distance(bossEntity.transform.position, territoryPos) > settings.Territory.CombatRadius + 6f)
            {
                MoveNpcToward(bossEntity, territoryPos, BaseNavigator.NavigationSpeed.Fast);
                UpdateCombatHuds(now);
                return;
            }

            // Chase target smoothly & drive minions
            MoveNpcToward(bossEntity, target.transform.position, BaseNavigator.NavigationSpeed.Fast);
            foreach (var m in minions.Values)
            {
                if (m != null && !m.IsDestroyed && !m.IsDead())
                    MoveNpcToward(m, target.transform.position, BaseNavigator.NavigationSpeed.Fast);
            }

            // Evaluate special skill rotation
            TryCastSkill(target, now);
            UpdateCombatHuds(now);
        }

        private void MoveNpcToward(ScarecrowNPC npc, Vector3 dest, BaseNavigator.NavigationSpeed speed)
        {
            if (npc == null || npc.IsDestroyed) return;
            BaseNavigator nav = npc.GetComponent<BaseNavigator>();
            if (nav != null)
            {
                nav.SetDestination(dest, speed, 0.2f);
            }
        }

        private bool HasAnyClaimMemberInZone()
        {
            if (claimMembers.Count == 0) return false;
            float rSq = settings.Territory.CombatRadius * settings.Territory.CombatRadius;
            foreach (ulong id in claimMembers)
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (p == null || !p.IsConnected || p.IsDead() || p.IsSleeping()) continue;
                if ((p.transform.position - territoryPos).sqrMagnitude <= rSq)
                    return true;
            }
            return false;
        }

        private BasePlayer FindBestEngagedTarget(float now)
        {
            if (bossEntity == null || bossEntity.IsDestroyed || claimMembers.Count == 0) return null;
            Vector3 bossPos = bossEntity.transform.position;
            float zoneSq = settings.Territory.CombatRadius * settings.Territory.CombatRadius;
            float deaggroDist = settings.Territory.DeaggroDistance;
            float deaggroSec = settings.Territory.DeaggroSeconds;

            BasePlayer best = null;
            float bestDistSq = float.MaxValue;

            foreach (ulong id in claimMembers)
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (p == null || !p.IsConnected || p.IsDead() || p.IsSleeping() || p.IsWounded())
                {
                    losLostSince.Remove(id);
                    continue;
                }

                if ((p.transform.position - territoryPos).sqrMagnitude > zoneSq)
                {
                    losLostSince.Remove(id);
                    continue;
                }

                float dist = Vector3.Distance(bossPos, p.transform.position);
                lastHitByPlayer.TryGetValue(id, out float lastHit);
                bool farAndIdle = dist >= deaggroDist && (now - lastHit) >= deaggroSec;
                if (farAndIdle) continue;

                bool canSee = bossEntity.CanSeeTarget(p);
                if (!canSee)
                {
                    if (!losLostSince.TryGetValue(id, out float lostAt))
                        losLostSince[id] = now;
                    else if (now - lostAt >= deaggroSec)
                        continue;
                }
                else
                {
                    losLostSince.Remove(id);
                }

                float dSq = dist * dist;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = p;
                }
            }

            return best;
        }

        private void TryCastSkill(BasePlayer target, float now)
        {
            if (target == null || now < nextAnySkillAllowed) return;
            float dist = Vector3.Distance(bossEntity.transform.position, target.transform.position);
            bool inSmoke = now < smokeUntil;

            // Priority 1: Smoke Vanish (60s CD, earliest 45s) — also blinks and consumes blink CD
            if (now >= nextSmokeAllowed && dist <= 20f)
            {
                CastSmokeVanish(target, now);
                return;
            }

            // Priority 2: Close-Range Electric Shock ("Iron Mountain Slam") — suppressed during smoke
            if (!inSmoke && now >= nextShockAllowed && dist <= settings.Skills.ShockTriggerRange)
            {
                BeginShockWindup(target, now);
                return;
            }

            // Priority 3: Directed Radiation Pulse — suppressed during smoke
            if (!inSmoke && now >= nextRadAllowed && dist <= settings.Skills.RadRange)
            {
                BeginRadiationWindup(target, now);
                return;
            }

            // Priority 4: Random Blink behind/side of target
            if (now >= nextBlinkAllowed && dist <= 22f)
            {
                CastBlink(target, now, announce: true);
            }
        }

        private bool FindBlinkPosition(BasePlayer target, out Vector3 dest)
        {
            Vector3 tPos = target.transform.position;
            Vector3 back = -target.eyes.HeadForward();
            back.y = 0f;
            if (back.sqrMagnitude < 0.01f) back = Vector3.forward;
            back.Normalize();

            float[] angles = { 0f, 45f, -45f, 90f, -90f, 135f, -135f };
            for (int i = 0; i < angles.Length; i++)
            {
                float d = UnityEngine.Random.Range(settings.Skills.BlinkMinDist, settings.Skills.BlinkMaxDist);
                Vector3 dir = Quaternion.Euler(0f, angles[i], 0f) * back;
                Vector3 probe = tPos + dir * d;
                if (!SampleGroundPoint(probe, out Vector3 ground))
                    continue;
                if ((ground - territoryPos).sqrMagnitude > settings.Territory.CombatRadius * settings.Territory.CombatRadius)
                    continue;
                dest = ground;
                return true;
            }

            dest = Vector3.zero;
            return false;
        }

        private void CastBlink(BasePlayer target, float now, bool announce)
        {
            if (!FindBlinkPosition(target, out Vector3 dest)) return;

            Effect.server.Run(BlinkFxPrefab, bossEntity.transform.position + Vector3.up);
            bossEntity.Teleport(dest);
            BaseNavigator nav = bossEntity.GetComponent<BaseNavigator>();
            nav?.PlaceOnNavMesh(0f);
            Effect.server.Run(BlinkFxPrefab, dest + Vector3.up);

            nextBlinkAllowed = now + settings.Skills.BlinkCooldown;
            nextAnySkillAllowed = now + settings.Skills.GlobalSkillGap;
            nextBasicAttackAllowed = Math.Max(nextBasicAttackAllowed, now + settings.Skills.BlinkPostBuffer);
        }

        private void CastSmokeVanish(BasePlayer target, float now)
        {
            Vector3 smokePos = bossEntity.transform.position + Vector3.up * 0.4f;
            var grenade = GameManager.server.CreateEntity(SmokeGrenadePrefab, smokePos, Quaternion.identity) as SmokeGrenade;
            if (grenade != null)
            {
                grenade.enableSaving = false;
                grenade.smokeDuration = settings.Skills.SmokeDuration;
                grenade.Spawn();
                grenade.Explode();
            }

            smokeUntil = now + settings.Skills.SmokeDuration;
            nextSmokeAllowed = now + settings.Skills.SmokeCooldown;
            CastBlink(target, now, announce: false);
        }

        private void BeginShockWindup(BasePlayer target, float now)
        {
            castingSkill = "shock";
            castFinishTime = now + settings.Skills.ShockWindup;
            castTargetId = target.userID;
            castOrigin = bossEntity.transform.position;

            BaseNavigator nav = bossEntity.GetComponent<BaseNavigator>();
            nav?.Stop();
            Effect.server.Run(ShockFxPrefab, bossEntity.transform.position + Vector3.up * 1.2f);
            UpdateCombatHuds(now, force: true);
        }

        private void BeginRadiationWindup(BasePlayer target, float now)
        {
            castingSkill = "rad";
            castFinishTime = now + settings.Skills.RadWindup;
            castTargetId = target.userID;
            castOrigin = bossEntity.transform.position;

            BaseNavigator nav = bossEntity.GetComponent<BaseNavigator>();
            nav?.Stop();
            Effect.server.Run(RadSoundPrefab, target.transform.position + Vector3.up);
            UpdateCombatHuds(now, force: true);
        }

        private void ExecutePendingCast(float now)
        {
            string skill = castingSkill;
            castingSkill = null;
            if (bossEntity == null || bossEntity.IsDestroyed || bossEntity.IsDead()) return;

            if (skill == "shock")
            {
                Vector3 center = bossEntity.transform.position;
                Effect.server.Run(ShockFxPrefab, center + Vector3.up);
                Effect.server.Run(ExplosionFxPrefab, center + Vector3.up * 0.5f);

                float rSq = settings.Skills.ShockRadius * settings.Skills.ShockRadius;
                applyingSkillDamage = true;
                try
                {
                    foreach (ulong id in claimMembers)
                    {
                        BasePlayer p = BasePlayer.FindByID(id);
                        if (p == null || !p.IsConnected || p.IsDead() || p.IsSleeping()) continue;
                        if ((p.transform.position - center).sqrMagnitude <= rSq)
                        {
                            var hit = new HitInfo(bossEntity, p, DamageType.Generic, settings.Skills.ShockDamage, center);
                            hit.UseProtection = false;
                            p.Hurt(hit);
                        }
                    }
                }
                finally
                {
                    applyingSkillDamage = false;
                }

                nextShockAllowed = now + settings.Skills.ShockCooldown;
                nextAnySkillAllowed = now + settings.Skills.GlobalSkillGap;
                postRecoveryUntil = now + settings.Skills.ShockRecovery;
                nextBasicAttackAllowed = Math.Max(nextBasicAttackAllowed, postRecoveryUntil);
            }
            else if (skill == "rad")
            {
                BasePlayer target = BasePlayer.FindByID(castTargetId);
                if (target != null && target.IsConnected && !target.IsDead() && !target.IsSleeping() &&
                    Vector3.Distance(bossEntity.transform.position, target.transform.position) <= settings.Skills.RadRange + 4f)
                {
                    if (target.metabolism?.radiation_poison != null)
                    {
                        float cur = target.metabolism.radiation_poison.value;
                        if (cur < settings.Skills.RadCap)
                            target.metabolism.radiation_poison.value = Mathf.Min(settings.Skills.RadCap, cur + settings.Skills.RadAdd);
                        target.metabolism.SendChangesToClient();
                    }
                    Effect.server.Run(RadSoundPrefab, target.transform.position + Vector3.up);
                }

                nextRadAllowed = now + settings.Skills.RadCooldown;
                nextAnySkillAllowed = now + settings.Skills.GlobalSkillGap;
            }

            UpdateCombatHuds(now, force: true);
        }

        private void ClaimBoss(BasePlayer attacker)
        {
            claimOwner = attacker.userID;
            claimMembers.Clear();
            claimMembers.Add(attacker.userID);
            if (attacker.Team?.members != null)
            {
                foreach (ulong m in attacker.Team.members)
                {
                    if (m != 0UL) claimMembers.Add(m);
                }
            }

            float now = Time.realtimeSinceStartup;
            inCombat = true;
            combatStartTime = now;
            teamAbsentSince = 0f;
            nextAnySkillAllowed = now + 2f;
            nextBlinkAllowed = now + settings.Skills.BlinkFirstEarliest;
            nextShockAllowed = now + settings.Skills.ShockFirstEarliest;
            nextSmokeAllowed = now + settings.Skills.SmokeFirstEarliest;
            nextRadAllowed = now + settings.Skills.RadFirstEarliest;

            EventCore?.Call("RegisterEntity", bossEntity, EventTag, claimOwner, claimMembers, "kun");
            foreach (ScarecrowNPC m in minions.Values)
            {
                if (m != null && !m.IsDestroyed)
                    EventCore?.Call("RegisterEntity", m, EventTag, claimOwner, claimMembers, "kun_minion");
            }
            BroadcastAll("Claimed", p => new object[] { attacker.displayName, BossDisplayName(p) });
        }

        private void ReleaseClaim()
        {
            claimOwner = 0UL;
            claimMembers.Clear();
            inCombat = false;
            teamAbsentSince = 0f;
            castingSkill = null;
            losLostSince.Clear();
            lastHitByPlayer.Clear();
            testDamageByPlayer.Clear();
            if (!isTestSpawn && data?.DamageByPlayer != null && data.DamageByPlayer.Count > 0)
            {
                data.DamageByPlayer.Clear();
                dirty = true;
            }
            DestroyAllHuds();

            if (bossEntity != null && !bossEntity.IsDestroyed)
                EventCore?.Call("RegisterEntity", bossEntity, EventTag, 0UL, null, "kun");
            foreach (ScarecrowNPC m in minions.Values)
            {
                if (m != null && !m.IsDestroyed)
                    EventCore?.Call("RegisterEntity", m, EventTag, 0UL, null, "kun_minion");
            }

            int hp = Mathf.CeilToInt(trackedHp);
            int maxHp = Mathf.CeilToInt(settings.MaxHealth);
            BroadcastAll("Released", p => new object[] { BossDisplayName(p), hp, maxHp });
        }

        #endregion

        #region Damage, Targeting & Death Hooks

        private object OnNpcTarget(ScarecrowNPC npc, BaseEntity target)
        {
            if (npc == null || npc.net == null || activeEntityIds.Count == 0) return null;
            ulong id = npc.net.ID.Value;
            if (!activeEntityIds.Contains(id)) return null;

            // Passive until claimed by valid melee hit; only engage claimed team members in zone
            if (!inCombat || claimMembers.Count == 0) return true;
            var player = target as BasePlayer;
            if (player == null || player.IsNpc || !claimMembers.Contains(player.userID)) return true;
            if ((player.transform.position - territoryPos).sqrMagnitude > settings.Territory.CombatRadius * settings.Territory.CombatRadius)
                return true;
            return null;
        }

        private static bool IsValidMeleeOrThrownBladeHit(HitInfo info)
        {
            if (info == null) return false;

            // Explicit rejection of explosives, fire, turrets, projectiles from guns/bows/crossbows/blowpipes
            DamageType major = info.damageTypes.GetMajorityDamageType();
            if (major == DamageType.Explosion || major == DamageType.Heat || major == DamageType.Radiation ||
                major == DamageType.ElectricShock || major == DamageType.Fall || major == DamageType.Drowned ||
                major == DamageType.Decay)
                return false;

            if (info.Weapon is BaseMelee) return true;
            if (info.Weapon is BaseProjectile) return false;

            string prefab = (info.WeaponPrefab?.ShortPrefabName ?? string.Empty).ToLowerInvariant();
            if (prefab == "rock.entity" || prefab == "rock" ||
                prefab.Contains("knife") || prefab.Contains("cleaver") || prefab.Contains("machete") ||
                prefab.Contains("hatchet") || prefab.Contains("axe") || prefab.Contains("sword") ||
                prefab.Contains("spear") || prefab.Contains("paddle") || prefab.Contains("boomerang") ||
                prefab.Contains("bone_club") || prefab.Contains("salvaged_hammer") || prefab.Contains("pickaxe") ||
                prefab.Contains("mace") || prefab.Contains("pitchfork") || prefab.Contains("sickle"))
            {
                return true;
            }

            return false;
        }

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo info)
        {
            if (victim == null || info == null || activeEntityIds.Count == 0) return null;

            ulong victimId = victim.net?.ID.Value ?? 0UL;
            ulong initId = info.Initiator?.net?.ID.Value ?? 0UL;

            // Case 1: Boss or minion attacking player/entity
            if (initId != 0UL && activeEntityIds.Contains(initId))
            {
                var targetPlayer = victim as BasePlayer;
                if (targetPlayer == null || targetPlayer.IsNpc) return false;
                if (!inCombat || !claimMembers.Contains(targetPlayer.userID)) return false;
                return true;
            }

            // Case 2: Boss or minion being attacked
            if (victimId != 0UL && activeEntityIds.Contains(victimId))
            {
                bool isBoss = victimId == bossNetId;
                BasePlayer attacker = info.InitiatorPlayer;

                if (isBoss)
                {
                    if (attacker == null || attacker.IsNpc || info.Initiator is AutoTurret || info.Initiator is FlameTurret || info.Initiator is GunTrap)
                        return false;
                    if (!IsValidMeleeOrThrownBladeHit(info))
                        return false;
                    if (claimOwner != 0UL && !claimMembers.Contains(attacker.userID))
                        return false;
                    return true;
                }
                else
                {
                    // Minions allow guns & claiming team turrets
                    if (attacker != null && !attacker.IsNpc)
                    {
                        if (claimOwner != 0UL && !claimMembers.Contains(attacker.userID)) return false;
                        return true;
                    }
                    if (info.Initiator is AutoTurret turret && claimMembers.Contains(turret.OwnerID))
                        return true;
                    return false;
                }
            }

            return null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo info)
        {
            if (victim == null || info == null || activeEntityIds.Count == 0) return null;

            ulong victimId = victim.net?.ID.Value ?? 0UL;
            ulong initId = info.Initiator?.net?.ID.Value ?? 0UL;

            // Case 1: Boss or minion dealing damage
            if (initId != 0UL && activeEntityIds.Contains(initId))
            {
                if (applyingSkillDamage) return null;

                var targetPlayer = victim as BasePlayer;
                if (targetPlayer == null || targetPlayer.IsNpc || !inCombat || !claimMembers.Contains(targetPlayer.userID))
                {
                    CancelHit(info);
                    return true;
                }

                float now = Time.realtimeSinceStartup;
                if (initId == bossNetId)
                {
                    if (castingSkill != null || now < postRecoveryUntil || now < nextBasicAttackAllowed)
                    {
                        CancelHit(info);
                        return true;
                    }
                    nextBasicAttackAllowed = now + settings.Skills.BasicSlashMinInterval;
                    info.damageTypes.Clear();
                    info.damageTypes.Set(DamageType.Generic, settings.Skills.BasicSlashDamage);
                    info.UseProtection = false;
                    return null;
                }
                else
                {
                    if (minionNextAttack.TryGetValue(initId, out float nextAt) && now < nextAt)
                    {
                        CancelHit(info);
                        return true;
                    }
                    minionNextAttack[initId] = now + settings.Skills.MinionSlashMinInterval;
                    info.damageTypes.Clear();
                    info.damageTypes.Set(DamageType.Generic, settings.Skills.MinionSlashDamage);
                    info.UseProtection = false;
                    return null;
                }
            }

            // Case 2: Boss or minion taking damage
            if (victimId == 0UL || !activeEntityIds.Contains(victimId)) return null;

            bool isBoss = victimId == bossNetId;
            BasePlayer attacker = info.InitiatorPlayer;

            if (isBoss)
            {
                if (attacker == null || attacker.IsNpc || info.Initiator is AutoTurret || info.Initiator is FlameTurret || info.Initiator is GunTrap)
                {
                    CancelHit(info);
                    return true;
                }

                if (!IsValidMeleeOrThrownBladeHit(info))
                {
                    CancelHit(info);
                    ThrottledRejectNotice(attacker, "MeleeOnly");
                    return true;
                }

                if (claimOwner != 0UL && !claimMembers.Contains(attacker.userID))
                {
                    CancelHit(info);
                    ThrottledRejectNotice(attacker, "OtherTeam");
                    return true;
                }

                if (claimOwner == 0UL)
                    ClaimBoss(attacker);

                float dmg = ResolvePlayerWeaponDamage(info);
                info.damageTypes.Clear();
                info.damageTypes.Set(DamageType.Generic, dmg);
                info.UseProtection = false;

                RecordPlayerDamage(attacker.userID, Mathf.Min(dmg, Mathf.Max(0f, bossEntity.health)));

                float now = Time.realtimeSinceStartup;
                lastHitByPlayer[attacker.userID] = now;
                losLostSince.Remove(attacker.userID);

                // Track post-hit HP & half-HP minion spawn next tick
                NextTick(() =>
                {
                    if (bossEntity == null || bossEntity.IsDestroyed || bossEntity.IsDead()) return;
                    if (bossEntity.health < trackedHp)
                    {
                        trackedHp = bossEntity.health;
                        if (!isTestSpawn)
                        {
                            data.SavedHealth = trackedHp;
                            dirty = true;
                        }
                    }
                    bool minionsAlreadySpawned = isTestSpawn ? testMinionsSpawned : data.MinionsSpawned;
                    if (!minionsAlreadySpawned && trackedHp <= settings.MaxHealth * settings.Skills.MinionHpThreshold)
                        SpawnMinions();
                });

                return null;
            }
            else
            {
                // Minion taking damage: allow claiming team weapons & turrets
                if (attacker != null && !attacker.IsNpc)
                {
                    if (claimOwner != 0UL && !claimMembers.Contains(attacker.userID))
                    {
                        CancelHit(info);
                        ThrottledRejectNotice(attacker, "OtherTeam");
                        return true;
                    }
                    RecordPlayerDamage(attacker.userID, Mathf.Min(info.damageTypes.Total(), Mathf.Max(0f, victim.health)));
                    return null;
                }
                if (info.Initiator is AutoTurret turret && claimMembers.Contains(turret.OwnerID))
                {
                    RecordPlayerDamage(turret.OwnerID, Mathf.Min(info.damageTypes.Total(), Mathf.Max(0f, victim.health)));
                    return null;
                }

                CancelHit(info);
                return true;
            }
        }

        private void RecordPlayerDamage(ulong userId, float damage)
        {
            if (!userId.IsSteamId() || damage <= 0f || float.IsNaN(damage) || float.IsInfinity(damage))
                return;
            if (isTestSpawn)
            {
                testDamageByPlayer.TryGetValue(userId, out float testPrev);
                testDamageByPlayer[userId] = testPrev + damage;
                return;
            }
            if (data.DamageByPlayer == null)
                data.DamageByPlayer = new Dictionary<ulong, float>();
            data.DamageByPlayer.TryGetValue(userId, out float prev);
            data.DamageByPlayer[userId] = prev + damage;
            dirty = true;
        }

        private float ResolvePlayerWeaponDamage(HitInfo info)
        {
            float baseDmg = settings.PlayerDamage.DefaultMeleeDamage;
            string shortname = info?.Weapon?.GetItem()?.info?.shortname;
            if (!string.IsNullOrEmpty(shortname) &&
                settings.PlayerDamage.WeaponDamageOverrides.TryGetValue(shortname, out float exact))
            {
                baseDmg = exact;
            }
            else if (string.IsNullOrEmpty(shortname))
            {
                string prefab = (info?.WeaponPrefab?.ShortPrefabName ?? string.Empty).ToLowerInvariant();
                if (!string.IsNullOrEmpty(prefab))
                {
                    foreach (var kv in settings.PlayerDamage.WeaponDamageOverrides)
                    {
                        string token = kv.Key.Replace('.', '_').ToLowerInvariant();
                        if (prefab.Contains(token))
                        {
                            baseDmg = kv.Value;
                            break;
                        }
                    }
                }
            }

            if (info != null && info.isHeadshot)
                baseDmg *= settings.PlayerDamage.HeadshotMultiplier;
            return Mathf.Max(1f, baseDmg);
        }

        private void OnPlayerDeath(BasePlayer victim, HitInfo info)
        {
            if (victim == null || victim.IsNpc || !inCombat || bossEntity == null || bossEntity.IsDestroyed || bossEntity.IsDead())
                return;
            if (!claimMembers.Contains(victim.userID))
                return;

            ulong killerId = info?.Initiator?.net?.ID.Value ?? 0UL;
            if (killerId == 0UL || !activeEntityIds.Contains(killerId))
                return;

            float heal = settings.Skills.HealOnPlayerKill;
            if (heal <= 0f) return;

            float before = bossEntity.health;
            float after = Mathf.Min(settings.MaxHealth, before + heal);
            if (after <= before + 0.5f) return;

            bossEntity.health = after;
            trackedHp = after;
            if (!isTestSpawn)
            {
                data.SavedHealth = after;
                dirty = true;
            }
            TellNearby("BossHealOnKill", p => new object[]
            {
                BossDisplayName(p),
                victim.displayName,
                Mathf.RoundToInt(after - before),
                Mathf.CeilToInt(after)
            });
            UpdateCombatHuds(Time.realtimeSinceStartup, force: true);
        }

        private static void CancelHit(HitInfo info)
        {
            info.damageTypes.Clear();
            info.DidHit = false;
            info.DoHitEffects = false;
        }

        private void ThrottledRejectNotice(BasePlayer player, string key)
        {
            if (player == null || !player.IsConnected) return;
            float now = Time.realtimeSinceStartup;
            if (rejectNoticeAt.TryGetValue(player.userID, out float last) && now - last < 3f) return;
            rejectNoticeAt[player.userID] = now;
            Tell(player, key, BossDisplayName(player));
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null || entity.net == null || activeEntityIds.Count == 0) return;
            ulong id = entity.net.ID.Value;
            if (!activeEntityIds.Contains(id)) return;

            activeEntityIds.Remove(id);
            EventCore?.Call("UnregisterEntity", entity);

            if (id != bossNetId)
            {
                pendingCorpseMinionIds.Add(id);
                minions.Remove(id);
                minionNextAttack.Remove(id);
                return;
            }

            pendingCorpseBossIds.Add(id);
            bool wasTestSpawn = isTestSpawn;
            isTestSpawn = false;
            testMinionsSpawned = false;

            // Boss killed!
            Vector3 deathPos = entity.transform.position;
            BasePlayer killer = info?.InitiatorPlayer;
            var looters = new List<ulong>(claimMembers);
            if (killer != null && !killer.IsNpc && !looters.Contains(killer.userID))
                looters.Add(killer.userID);
            string killerName = killer != null ? killer.displayName : (claimOwner != 0UL ? BasePlayer.FindAwakeOrSleeping(claimOwner.ToString())?.displayName ?? "Team" : "Unknown");

            bossEntity = null;
            bossNetId = 0UL;
            trackedHp = 0f;

            // Despawn remaining minions cleanly
            foreach (var m in new List<ScarecrowNPC>(minions.Values))
            {
                if (m != null && !m.IsDestroyed)
                {
                    EventCore?.Call("UnregisterEntity", m);
                    m.Kill();
                }
            }
            minions.Clear();
            minionNextAttack.Clear();
            activeEntityIds.Clear();

            RemoveMarker();
            DestroyAllHuds();

            if (wasTestSpawn)
            {
                float totalTestDmg = 0f;
                foreach (float v in testDamageByPlayer.Values) totalTestDmg += v;
                int contributors = testDamageByPlayer.Count;
                testDamageByPlayer.Clear();
                string summary = $"[RoamingBoss Test] '{settings.BossNameZh}' defeated by {killerName} (contributors={contributors}, totalDamage={totalTestDmg:F0}). Economy payouts & loot drops skipped (pass --live to enable).";
                Puts(summary);
                for (int i = 0; i < looters.Count; i++)
                {
                    BasePlayer p = BasePlayer.FindByID(looters[i]);
                    if (p != null && p.IsConnected && (p.IsAdmin || permission.UserHasPermission(p.UserIDString, PermAdmin)))
                    {
                        p.ChatMessage(summary);
                    }
                }
                ResetCombatState();
                return;
            }

            // Snapshot damage contribution before resetting persisted state
            var damageSnapshot = new Dictionary<ulong, float>();
            if (data.DamageByPlayer != null)
            {
                foreach (var kv in data.DamageByPlayer)
                {
                    if (kv.Key.IsSteamId() && kv.Value > 0f)
                        damageSnapshot[kv.Key] = kv.Value;
                }
            }
            if (damageSnapshot.Count == 0 && killer != null && !killer.IsNpc && killer.userID.IsSteamId())
                damageSnapshot[killer.userID] = 1f;

            // Ensure every actual damage contributor can also loot the backpack
            foreach (ulong contributorId in damageSnapshot.Keys)
            {
                if (!looters.Contains(contributorId))
                    looters.Add(contributorId);
            }

            // Schedule next respawn (30–45 min)
            float waitMin = UnityEngine.Random.Range(settings.Territory.MinRespawnMinutes, settings.Territory.MaxRespawnMinutes);
            data.BossAlive = false;
            data.SavedHealth = settings.MaxHealth;
            data.MinionsSpawned = false;
            data.DamageByPlayer?.Clear();
            data.RespawnAtUnix = NowUnix() + (long)Mathf.RoundToInt(waitMin * 60f);
            dirty = true;
            SaveData();

            // Drop protected corpse backpack & grant coins/XP by actual damage share only
            SpawnBossCorpseBackpack(deathPos, looters);
            AwardCoinsAndXp(damageSnapshot);

            ResetCombatState();
            BroadcastAll("Killed", p => new object[] { BossDisplayName(p), killerName });
            Puts($"RoamingBoss '{settings.BossNameZh}' killed by {killerName} at {deathPos}. Next respawn in {waitMin:F1}m.");
        }

        private object OnCorpsePopulate(BasePlayer npcPlayer, NPCPlayerCorpse corpse)
        {
            if (pendingCorpseBossIds.Count == 0 && pendingCorpseMinionIds.Count == 0 && activeEntityIds.Count == 0)
                return null;
            if (npcPlayer?.net == null || corpse == null) return null;

            ulong id = npcPlayer.net.ID.Value;
            bool isOurs = pendingCorpseBossIds.Remove(id)
                || pendingCorpseMinionIds.Remove(id)
                || activeEntityIds.Contains(id);
            if (!isOurs) return null;

            NextTick(() =>
            {
                if (corpse != null && !corpse.IsDestroyed)
                {
                    if (corpse.containers != null)
                    {
                        for (int i = 0; i < corpse.containers.Length; i++)
                            corpse.containers[i]?.Clear();
                    }
                    corpse.Kill();
                }
            });
            return corpse;
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (pendingCorpseBossIds.Count == 0 && pendingCorpseMinionIds.Count == 0) return;
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            pendingCorpseBossIds.Remove(id);
            pendingCorpseMinionIds.Remove(id);
        }

        private void SpawnBossCorpseBackpack(Vector3 pos, List<ulong> looters)
        {
            Vector3 dropPos = pos + Vector3.up * 0.35f;
            var bag = GameManager.server.CreateEntity(BackpackPrefab, dropPos, Quaternion.identity) as DroppedItemContainer;
            if (bag == null)
            {
                PrintWarning("RoamingBoss: failed to spawn DroppedItemContainer backpack.");
                return;
            }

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

            EventCore?.Call("ProtectLoot", bag, looters, settings.Loot.BackpackProtectSeconds, EventTag, "kun_drop",
                looters.Count > 0 ? looters[0] : 0UL, false);
        }

        private void PopulateBossLoot(ItemContainer inv)
        {
            if (inv == null) return;
            LootConfig lc = settings.Loot;

            // 1. Guaranteed Giant Blue Pill (10,000 HP) from ZaoPills
            if (!string.IsNullOrEmpty(lc.GiantPillZaoId) && lc.GiantPillAmount > 0)
                TryAddZaoItem(inv, lc.GiantPillZaoId, lc.GiantPillAmount);

            // 2. Neural Catalyst & Strong Hearts
            if (!string.IsNullOrEmpty(lc.CatalystZaoId) && lc.CatalystAmount > 0)
                TryAddZaoItem(inv, lc.CatalystZaoId, lc.CatalystAmount);
            if (!string.IsNullOrEmpty(lc.HeartZaoId) && lc.HeartAmount > 0)
                TryAddZaoItem(inv, lc.HeartZaoId, lc.HeartAmount);

            // 3. Guaranteed top-tier military weapon
            string wepShort = PickWeightedWeapon(lc.GuaranteedWeapons);
            if (!string.IsNullOrEmpty(wepShort))
                AddVanillaItem(inv, wepShort, 1);

            // 4. Explosives & HQM
            int c4 = UnityEngine.Random.Range(lc.C4Min, lc.C4Max + 1);
            if (c4 > 0) AddVanillaItem(inv, "explosive.timed", c4);

            int rockets = UnityEngine.Random.Range(lc.RocketMin, lc.RocketMax + 1);
            if (rockets > 0) AddVanillaItem(inv, "ammo.rocket.basic", rockets);

            int hqm = UnityEngine.Random.Range(lc.HqmMin, lc.HqmMax + 1);
            if (hqm > 0) AddVanillaItem(inv, "metal.refined", hqm);

            // 5. Optional Oil Rig Event Card
            if (lc.OilCardChance > 0f && lc.OilCardTiers != null && lc.OilCardTiers.Count > 0 &&
                UnityEngine.Random.value <= lc.OilCardChance && OilRigWaves != null && OilRigWaves.IsLoaded)
            {
                string tier = lc.OilCardTiers[UnityEngine.Random.Range(0, lc.OilCardTiers.Count)];
                if (OilRigWaves.Call("CreateCard", tier) is Item card && !card.MoveToContainer(inv))
                    card.Remove();
            }

            if (CatRaidMe != null && CatRaidMe.IsLoaded)
            {
                CatRaidMe.Call("TryInjectEventDrop", inv, "roaming_boss");
            }
        }

        private void TryAddZaoItem(ItemContainer inv, string zaoId, int amount)
        {
            if (ZaoPills == null || !ZaoPills.IsLoaded) return;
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
                        Tell(p, "CoinAward", payout.ToString("0.##", CultureInfo.InvariantCulture), pct);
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
                        int xp = Math.Max(1, Mathf.RoundToInt(settings.Loot.FallbackXpPerPlayer * (kv.Value / totalDamage)));
                        CatExperience.Call("AddXp", kv.Key, (double)xp, "RoamingBoss");
                    }
                }
            }
        }

        #endregion

        #region Map Marker & Combat HUD

        private void CreateOrUpdateMarker()
        {
            if (bossEntity == null || bossEntity.IsDestroyed || EventCore == null || !EventCore.IsLoaded) return;
            Vector3 pos = bossEntity.transform.position;
            string label = $"{settings.BossNameZh} / {settings.BossNameEn} / {settings.BossNameRu} ({Mathf.CeilToInt(trackedHp)}/{Mathf.CeilToInt(settings.MaxHealth)} HP)";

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
                if (label == lastMarkerLabel && (pos - lastMarkerPos).sqrMagnitude <= 2.25f)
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

        private void RemoveMarker()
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

            float rSq = settings.Territory.CombatRadius * settings.Territory.CombatRadius;
            var currentViewers = Facepunch.Pool.Get<HashSet<ulong>>();
            try
            {
                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p == null || !p.IsConnected || p.IsDead()) continue;
                    if (!claimMembers.Contains(p.userID)) continue;
                    if ((p.transform.position - territoryPos).sqrMagnitude > rSq) continue;
                    currentViewers.Add(p.userID);
                    RenderBossHud(p);
                }

                var toRemove = Facepunch.Pool.Get<List<ulong>>();
                foreach (ulong id in hudViewers)
                    if (!currentViewers.Contains(id)) toRemove.Add(id);
                for (int i = 0; i < toRemove.Count; i++)
                {
                    hudViewers.Remove(toRemove[i]);
                    lastHudStates.Remove(toRemove[i]);
                    BasePlayer p = BasePlayer.FindByID(toRemove[i]);
                    if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, HudName);
                }
                Facepunch.Pool.FreeUnmanaged(ref toRemove);

                foreach (ulong id in currentViewers) hudViewers.Add(id);
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref currentViewers);
            }
        }

        private void RenderBossHud(BasePlayer player)
        {
            int hpDisplay = Mathf.CeilToInt(trackedHp);
            var renderState = new HudRenderState
            {
                HpDisplay = hpDisplay,
                Enraged = false,
                SkillState = castingSkill ?? string.Empty,
                Lang = GetLangCode(player)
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
                RectTransform = { AnchorMin = "0.5 1", AnchorMax = "0.5 1", OffsetMin = "-175 -78", OffsetMax = "175 -18" },
                CursorEnabled = false
            }, "Hud", HudName);
            string body = HudName + ".Body";
            ui.Add(new CuiPanel
            {
                Image = { Color = isCasting ? "0.260 0.110 0.100 0.96" : "0.090 0.094 0.098 0.96" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, HudName, body);

            // Title + HP
            string title = $"{BossDisplayName(player)}   {hpDisplay:N0} / {Mathf.CeilToInt(settings.MaxHealth):N0}";
            ui.Add(new CuiLabel
            {
                Text = { Text = title, FontSize = 14, Align = TextAnchor.MiddleCenter, Color = "0.980 0.741 0.184 1" },
                RectTransform = { AnchorMin = "0 0.56", AnchorMax = "1 0.98" }
            }, body);

            // Bar background & fill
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
                    Image = { Color = isCasting ? "0.984 0.286 0.204 1" : "0.996 0.502 0.098 1" },
                    RectTransform = { AnchorMin = "0.04 0.34", AnchorMax = $"{fillMax:F4} 0.54" }
                }, body);
            }

            // Subtitle: warning during skill windup, otherwise melee hint
            string sub = isCasting
                ? L(player, castingSkill == "shock" ? "HudCastShock" : "HudCastRad")
                : L(player, "HudMeleeHint");
            ui.Add(new CuiLabel
            {
                Text = { Text = sub, FontSize = 11, Align = TextAnchor.MiddleCenter, Color = isCasting ? "0.980 0.741 0.184 1" : "0.835 0.769 0.631 1" },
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

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            hudViewers.Remove(player.userID);
            lastHudStates.Remove(player.userID);
            rejectNoticeAt.Remove(player.userID);
            CuiHelper.DestroyUi(player, HudName);
        }

        private static string PositionToGrid(Vector3 pos)
        {
            const float cellSize = 146.3f;
            float half = World.Size * 0.5f;
            int col = Mathf.Max(0, Mathf.FloorToInt((pos.x + half) / cellSize));
            int row = Mathf.Max(0, Mathf.FloorToInt((half - pos.z) / cellSize));
            string letters = string.Empty;
            int n = col;
            do
            {
                letters = (char)('A' + (n % 26)) + letters;
                n = n / 26 - 1;
            } while (n >= 0);
            return letters + row;
        }

        #endregion

        #region Console Admin Commands

        private bool IsAdmin(ConsoleSystem.Arg arg)
        {
            if (arg == null) return false;
            BasePlayer p = arg.Player();
            return p == null || p.IsAdmin || permission.UserHasPermission(p.UserIDString, PermAdmin);
        }

        [ConsoleCommand("boss.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg)) return;
            bool alive = bossEntity != null && !bossEntity.IsDestroyed && !bossEntity.IsDead();
            long rem = Math.Max(0L, data.RespawnAtUnix - NowUnix());
            string posStr = alive ? $"{bossEntity.transform.position} ({PositionToGrid(bossEntity.transform.position)})" : "none";
            arg.ReplyWith(
                $"RoamingBoss v1.0.0 enabled={settings.Enabled} name={settings.BossNameZh} alive={alive} " +
                $"hp={trackedHp:F0}/{settings.MaxHealth:F0} minions={minions.Count} minionsSpawned={data.MinionsSpawned} " +
                $"inCombat={inCombat} claimOwner={claimOwner} members={claimMembers.Count} pos={posStr} respawnIn={rem}s");
        }

        [ConsoleCommand("boss.spawn")]
        private void CmdSpawn(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg)) return;
            bool ok = EnsureBossSpawned(forceNewSite: false, silent: false);
            arg.ReplyWith(ok ? $"Spawned {settings.BossNameZh} at {territoryPos} ({PositionToGrid(territoryPos)})." : "Failed to spawn boss.");
        }

        [ConsoleCommand("boss.respawn")]
        private void CmdRespawn(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg)) return;
            CleanupLiveEntities(keepPersistence: false);
            bool ok = EnsureBossSpawned(forceNewSite: true, silent: false);
            arg.ReplyWith(ok ? $"Respawned {settings.BossNameZh} at new mountain site {territoryPos} ({PositionToGrid(territoryPos)})." : "Failed to respawn boss.");
        }

        [ConsoleCommand("boss.spawnnear")]
        private void CmdSpawnNear(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg)) return;
            bool isLive = false;
            string targetArg = null;
            int argCount = arg.Args != null ? arg.Args.Length : 0;
            for (int i = 0; i < argCount; i++)
            {
                string a = arg.GetString(i);
                if (string.Equals(a, "--live", StringComparison.OrdinalIgnoreCase))
                {
                    isLive = true;
                }
                else if (targetArg == null)
                {
                    targetArg = a;
                }
            }

            BasePlayer target = !string.IsNullOrEmpty(targetArg) ? BasePlayer.Find(targetArg) : arg.Player();
            if (target == null)
            {
                arg.ReplyWith("Usage: boss.spawnnear [steamIdOrName] [--live]");
                return;
            }

            Vector3 probe = target.transform.position + target.eyes.HeadForward() * 16f;
            probe.y = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(probe) : target.transform.position.y;
            SyncLiveHpToData();
            SaveDataIfDirty();
            CleanupLiveEntities(keepPersistence: true);
            bool ok = EnsureBossSpawned(forceNewSite: false, silent: !isLive, explicitPos: probe, testSpawn: !isLive);
            arg.ReplyWith(ok
                ? $"Spawned {settings.BossNameZh} near {target.displayName} at {territoryPos} (testSpawn={!isLive})."
                : "Failed to spawn near target.");
        }

        [ConsoleCommand("boss.kill")]
        private void CmdKill(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg)) return;
            CleanupLiveEntities(keepPersistence: false);
            data.RespawnAtUnix = NowUnix() + (long)Mathf.RoundToInt(settings.Territory.MinRespawnMinutes * 60f);
            dirty = true;
            SaveData();
            arg.ReplyWith($"Removed {settings.BossNameZh}; next auto respawn in {settings.Territory.MinRespawnMinutes:F0}m.");
        }

        [ConsoleCommand("boss.reset")]
        private void CmdReset(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg)) return;
            CleanupLiveEntities(keepPersistence: false);
            data.HasTerritory = false;
            data.RespawnAtUnix = 0;
            dirty = true;
            SaveData();
            bool ok = EnsureBossSpawned(forceNewSite: true, silent: false);
            arg.ReplyWith(ok ? $"Reset territory and spawned {settings.BossNameZh} at {territoryPos} ({PositionToGrid(territoryPos)})." : "Reset complete, spawn failed.");
        }

        #endregion
    }
}
