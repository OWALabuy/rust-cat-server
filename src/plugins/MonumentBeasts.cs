// MonumentBeasts — Neutral-until-provoked giant mutant beasts guarding non-safezone monuments.
// Zero Harmony: uses native Gen2 BaseEntity.networkEntityScale, shared neutral NPCTeam,
// RustNavMeshAgent.CanReach anti-rooftop cheese, EventCore loot protection & Cat Claw guard,
// ZaoPills / Economics / CatExperience rewards, and CatFacilityFlavor Four-Ministry broadcasts.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using Rust.Ai.Gen2;
using Rust.Ai.Gen2.Nav;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("MonumentBeasts", "OWALabuy", "1.0.0")]
    [Description("Neutral-until-provoked scaled mutant beasts guarding monuments with anti-cheese AI, themed ZaoPills loot, and Four-Ministry death broadcasts.")]
    public sealed class MonumentBeasts : RustPlugin
    {
        #region Constants & Plugin References

        private const string EventTag = "MonumentBeasts";
        private const string AdminPerm = "monumentbeasts.admin";
        private const string HudName = "MonumentBeasts.Hud";
        private const string LootBagPrefab = "assets/prefabs/misc/item drop/item_drop_backpack.prefab";

        private static readonly FieldInfo SenseTeamField =
            typeof(SenseComponent).GetField("team", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FsmFleeHpField =
            typeof(BasicAnimalFsm).GetField("fleeBelowHealthFraction", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FsmFleeShotField =
            typeof(BasicAnimalFsm).GetField("fleeWhenShotBeyond", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FsmChaseGiveUpField =
            typeof(BasicAnimalFsm).GetField("chaseGiveUpSeconds", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FsmCooldownField =
            typeof(BasicAnimalFsm).GetField("cooldownSeconds", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo LivestockBreedingPausedField =
            typeof(LivestockAnimal).GetField("breedingPaused", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo SheepFleeceField =
            typeof(Sheep).GetField("Fleece", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [PluginReference] private Plugin EventCore = null;
        [PluginReference] private Plugin ZaoPills = null;
        [PluginReference] private Plugin Economics = null;
        [PluginReference] private Plugin CatExperience = null;
        [PluginReference] private Plugin CatRaidMe = null;

        #endregion

        #region Configuration Models

        private sealed class PluginConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("AutoSpawnAtMonuments")]
            public bool AutoSpawnAtMonuments = true;

            [JsonProperty("Combat")]
            public CombatConfig Combat = new CombatConfig();

            [JsonProperty("AntiCheese")]
            public AntiCheeseConfig AntiCheese = new AntiCheeseConfig();

            [JsonProperty("Hud")]
            public HudConfig Hud = new HudConfig();

            [JsonProperty("Loot")]
            public LootSettings Loot = new LootSettings();

            [JsonProperty("ExcludedMonumentKeywords", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ExcludedMonumentKeywords = new List<string>
            {
                "compound",
                "bandit_town",
                "fishing_village",
                "stables",
                "ranch",
                "barn",
                "oilrig",
                "sphere_tank",
                "underwater_lab",
                "train_tunnel",
                "substation",
                "swamp",
                "ice_lake",
                "canyon",
                "oasis",
                "jungle_ziggurat",
                "ruins"
            };

            [JsonProperty("MonumentRules", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<MonumentRule> MonumentRules = CreateDefaultMonumentRules();

            [JsonProperty("Species", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, SpeciesConfig> Species = CreateDefaultSpecies();
        }

        private sealed class CombatConfig
        {
            public float VehicleRamDamageCap = 25f;
            public float AggroMemorySeconds = 45f;
            public float LeashSmallMonument = 65f;
            public float LeashLargeMonument = 100f;
            public float TickIntervalSeconds = 0.5f;
            public float IdlePatrolLeashSlack = 18f;
        }

        private sealed class AntiCheeseConfig
        {
            public bool Enabled = true;
            public float UnreachableGraceSeconds = 4.5f;
            public float LowObstacleHorizontalMax = 4.5f;
            public float LowObstacleHeightDeltaMin = 1.5f;
            public float LowObstacleNoBiteSeconds = 3.0f;
            public float RetreatHealPercentPerSecond = 0.22f;
            public float RetreatWarpTimeoutSeconds = 8.0f;
            public float NoticeCooldownSeconds = 12f;
        }

        private sealed class HudConfig
        {
            public bool Enabled = true;
            public float CombatTimeoutSeconds = 6.0f;
            public string AnchorMin = "0.38 0.905";
            public string AnchorMax = "0.62 0.955";
        }

        private sealed class LootSettings
        {
            public float BackpackProtectSeconds = 600f;
            public float BackpackDespawnSeconds = 900f;
            public bool IncludeTopDamagerTeam = true;
        }

        private sealed class MonumentRule
        {
            public string Keyword;
            public bool LargeMonument;
            public List<string> SpeciesPool = new List<string>();
        }

        private sealed class WeaponSpec
        {
            public string Shortname;
            public string AmmoShortname;
            public int AmmoAmount;
            public int Weight = 10;
        }

        private sealed class SupplySpec
        {
            public string Shortname;
            public int Min;
            public int Max;
        }

        private sealed class DeathLineSpec
        {
            public string Ministry = "truth";
            public string Zh = string.Empty;
            public string En = string.Empty;
            public string Ru = string.Empty;
        }

        private sealed class SpeciesConfig
        {
            public string Tier = "T0";
            public string Prefab = string.Empty;
            public float Scale = 2.0f;
            public float MaxHealth = 250f;
            public float DamageMin = 10f;
            public float DamageMax = 12f;
            public float RespawnMinMinutes = 15f;
            public float RespawnMaxMinutes = 20f;

            public string NameZh = string.Empty;
            public string NameEn = string.Empty;
            public string NameRu = string.Empty;

            public int CoinsMin = 10;
            public int CoinsMax = 15;
            public int Experience = 40;
            public int ScrapMin = 30;
            public int ScrapMax = 50;

            public List<string> SignatureZaoPool = new List<string>();
            public int SignatureZaoPicks = 1;
            public List<string> ExtraGuaranteedZaoIds = new List<string>();
            public string RandomExtraZaoId = string.Empty;
            public float RandomExtraZaoChance = 0f;

            public float WeaponDropChance = 1.0f;
            public List<WeaponSpec> WeaponPool = new List<WeaponSpec>();
            public float HighRollWeaponChance = 0f;
            public List<WeaponSpec> HighRollWeaponPool = new List<WeaponSpec>();

            public List<SupplySpec> GuaranteedSupplies = new List<SupplySpec>();
            public int RandomComponentPicks = 0;
            public List<SupplySpec> ComponentPool = new List<SupplySpec>();

            public int GuaranteedCatalystMin = 0;
            public int GuaranteedCatalystMax = 0;

            public float BonusChance = 0f;
            public List<string> BonusItemIds = new List<string>();

            public List<DeathLineSpec> DeathLines = new List<DeathLineSpec>();
        }

        #endregion

        #region Default Configuration Factory

        private static List<MonumentRule> CreateDefaultMonumentRules()
        {
            return new List<MonumentRule>
            {
                new MonumentRule { Keyword = "supermarket", LargeMonument = false, SpeciesPool = new List<string> { "chicken" } },
                new MonumentRule { Keyword = "gas_station", LargeMonument = false, SpeciesPool = new List<string> { "chicken" } },
                new MonumentRule { Keyword = "warehouse", LargeMonument = false, SpeciesPool = new List<string> { "boar", "sheep" } },
                new MonumentRule { Keyword = "satellite_dish", LargeMonument = false, SpeciesPool = new List<string> { "stag" } },
                new MonumentRule { Keyword = "junkyard", LargeMonument = false, SpeciesPool = new List<string> { "stag" } },
                new MonumentRule { Keyword = "radtown", LargeMonument = false, SpeciesPool = new List<string> { "stag" } },
                new MonumentRule { Keyword = "harbor", LargeMonument = false, SpeciesPool = new List<string> { "bull" } },
                new MonumentRule { Keyword = "lighthouse", LargeMonument = false, SpeciesPool = new List<string> { "bull" } },
                new MonumentRule { Keyword = "ferry_terminal", LargeMonument = false, SpeciesPool = new List<string> { "bull" } },
                new MonumentRule { Keyword = "water_treatment", LargeMonument = true, SpeciesPool = new List<string> { "croc" } },
                new MonumentRule { Keyword = "powerplant", LargeMonument = true, SpeciesPool = new List<string> { "panther" } },
                new MonumentRule { Keyword = "military_tunnel", LargeMonument = true, SpeciesPool = new List<string> { "panther" } },
                new MonumentRule { Keyword = "missile_silo", LargeMonument = true, SpeciesPool = new List<string> { "panther" } },
                new MonumentRule { Keyword = "trainyard", LargeMonument = true, SpeciesPool = new List<string> { "bear" } },
                new MonumentRule { Keyword = "airfield", LargeMonument = true, SpeciesPool = new List<string> { "bear" } },
                new MonumentRule { Keyword = "launch_site", LargeMonument = true, SpeciesPool = new List<string> { "bear" } },
                new MonumentRule { Keyword = "excavator", LargeMonument = true, SpeciesPool = new List<string> { "bear" } },
                new MonumentRule { Keyword = "arctic_research_base", LargeMonument = true, SpeciesPool = new List<string> { "polarbear" } }
            };
        }

        private static List<WeaponSpec> CreateT0Weapons()
        {
            return new List<WeaponSpec>
            {
                new WeaponSpec { Shortname = "pistol.revolver", AmmoShortname = "ammo.pistol", AmmoAmount = 24, Weight = 40 },
                new WeaponSpec { Shortname = "shotgun.double", AmmoShortname = "ammo.handmade.shell", AmmoAmount = 12, Weight = 35 },
                new WeaponSpec { Shortname = "pistol.semiauto", AmmoShortname = "ammo.pistol", AmmoAmount = 24, Weight = 25 }
            };
        }

        private static List<WeaponSpec> CreateT1Weapons()
        {
            return new List<WeaponSpec>
            {
                new WeaponSpec { Shortname = "smg.thompson", AmmoShortname = "ammo.pistol", AmmoAmount = 40, Weight = 30 },
                new WeaponSpec { Shortname = "rifle.semiauto", AmmoShortname = "ammo.rifle", AmmoAmount = 32, Weight = 30 },
                new WeaponSpec { Shortname = "shotgun.pump", AmmoShortname = "ammo.shotgun", AmmoAmount = 16, Weight = 20 },
                new WeaponSpec { Shortname = "pistol.python", AmmoShortname = "ammo.pistol", AmmoAmount = 18, Weight = 20 }
            };
        }

        private static List<WeaponSpec> CreateT2Weapons()
        {
            return new List<WeaponSpec>
            {
                new WeaponSpec { Shortname = "rifle.semiauto", AmmoShortname = "ammo.rifle", AmmoAmount = 40, Weight = 30 },
                new WeaponSpec { Shortname = "smg.mp5", AmmoShortname = "ammo.pistol", AmmoAmount = 45, Weight = 30 },
                new WeaponSpec { Shortname = "shotgun.pump", AmmoShortname = "ammo.shotgun", AmmoAmount = 16, Weight = 20 },
                new WeaponSpec { Shortname = "pistol.m92", AmmoShortname = "ammo.pistol", AmmoAmount = 30, Weight = 20 }
            };
        }

        private static List<WeaponSpec> CreateT2HighRollWeapons()
        {
            return new List<WeaponSpec>
            {
                new WeaponSpec { Shortname = "rifle.lr300", AmmoShortname = "ammo.rifle", AmmoAmount = 45, Weight = 40 },
                new WeaponSpec { Shortname = "rifle.m39", AmmoShortname = "ammo.rifle", AmmoAmount = 30, Weight = 35 },
                new WeaponSpec { Shortname = "shotgun.spas12", AmmoShortname = "ammo.shotgun", AmmoAmount = 16, Weight = 25 }
            };
        }

        private static List<SupplySpec> CreateT1Components()
        {
            return new List<SupplySpec>
            {
                new SupplySpec { Shortname = "gears", Min = 2, Max = 4 },
                new SupplySpec { Shortname = "roadsigns", Min = 2, Max = 4 },
                new SupplySpec { Shortname = "metalspring", Min = 1, Max = 3 },
                new SupplySpec { Shortname = "semibody", Min = 1, Max = 2 },
                new SupplySpec { Shortname = "smgbody", Min = 1, Max = 1 },
                new SupplySpec { Shortname = "metalpipe", Min = 2, Max = 4 }
            };
        }

        private static List<SupplySpec> CreateT2Components()
        {
            return new List<SupplySpec>
            {
                new SupplySpec { Shortname = "riflebody", Min = 1, Max = 2 },
                new SupplySpec { Shortname = "smgbody", Min = 1, Max = 2 },
                new SupplySpec { Shortname = "metalspring", Min = 2, Max = 4 },
                new SupplySpec { Shortname = "techparts", Min = 1, Max = 3 },
                new SupplySpec { Shortname = "gears", Min = 3, Max = 5 }
            };
        }

        private static Dictionary<string, SpeciesConfig> CreateDefaultSpecies()
        {
            return new Dictionary<string, SpeciesConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["chicken"] = new SpeciesConfig
                {
                    Tier = "T0",
                    Prefab = "assets/rust.ai/agents/chicken/chicken.prefab",
                    Scale = 4.0f,
                    MaxHealth = 180f,
                    DamageMin = 8f,
                    DamageMax = 10f,
                    RespawnMinMinutes = 15f,
                    RespawnMaxMinutes = 20f,
                    NameZh = "零添加白羽鸡",
                    NameEn = "Additive-Free Broiler",
                    NameRu = "Бройлер без ГМО",
                    CoinsMin = 10,
                    CoinsMax = 15,
                    Experience = 40,
                    ScrapMin = 30,
                    ScrapMax = 50,
                    SignatureZaoPool = new List<string> { "blue_small.q1", "blue_small.q2" },
                    SignatureZaoPicks = 1,
                    WeaponDropChance = 1.0f,
                    WeaponPool = CreateT0Weapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "chicken.raw", Min = 4, Max = 8 },
                        new SupplySpec { Shortname = "fat.animal", Min = 20, Max = 40 }
                    },
                    BonusChance = 0.20f,
                    BonusItemIds = new List<string> { "keycard_green", "zao:cat_claw" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "truth",
                            Zh = "经测绘，超市门口的「零添加白羽鸡」完全符合禽类尺寸国标；访客 {name} 被啄死纯属自身个头严重缩水。",
                            En = "Surveys confirm the Additive-Free Broiler outside the Supermarket meets all poultry size standards; Resident {name}'s demise is solely due to severe personal shrinkage.",
                            Ru = "Замеры подтвердили: «Бройлер без ГМО» у супермаркета полностью соответствует ГОСТу на птицу. Гибель посетителя {name} вызвана исключительно его собственным маломерием."
                        },
                        new DeathLineSpec
                        {
                            Ministry = "plenty",
                            Zh = "喜讯：本季度特供食材活性再创新高，访客 {name} 在加油站已被「零添加白羽鸡」反向装盘。",
                            En = "Good news: quarterly poultry freshness has hit a new record. Resident {name} was plated by the Additive-Free Broiler at the gas station.",
                            Ru = "Радостная весть! Свежесть спецпродуктов бьёт рекорды: на заправке «Бройлер без ГМО» сам подал посетителя {name} к столу."
                        },
                        new DeathLineSpec
                        {
                            Ministry = "love",
                            Zh = "监控显示访客 {name} 遭一只白羽鸡追杀半条街并最终阵亡。为维护园区体面，本条录像已移入记忆洞。",
                            En = "Surveillance shows Resident {name} was chased half a block by a chicken and lost. To preserve Facility dignity, the footage has been filed into the memory hole.",
                            Ru = "Камеры зафиксировали, как курица гнала посетителя {name} полквартала и победила. Ради сохранения достоинства комплекса запись отправлена в дыру памяти."
                        },
                        new DeathLineSpec
                        {
                            Ministry = "peace",
                            Zh = "访客 {name} 向「零添加白羽鸡」挑起非对称冲突，因火力不足已由家禽礼貌送回睡袋。",
                            En = "Resident {name} initiated an asymmetric engagement with the Additive-Free Broiler and was politely escorted back to their sleeping bag due to insufficient firepower.",
                            Ru = "Посетитель {name} вступил в асимметричный конфликт с «Бройлером без ГМО» и из-за нехватки огневой мощи был вежливо отправлен птицей в спальник."
                        }
                    }
                },
                ["boar"] = new SpeciesConfig
                {
                    Tier = "T0",
                    Prefab = "assets/rust.ai/agents/boar/boar.prefab",
                    Scale = 2.4f,
                    MaxHealth = 250f,
                    DamageMin = 10f,
                    DamageMax = 12f,
                    RespawnMinMinutes = 15f,
                    RespawnMaxMinutes = 20f,
                    NameZh = "高产饲料猪",
                    NameEn = "High-Yield Feed Boar",
                    NameRu = "Высокопродуктивный кабан",
                    CoinsMin = 10,
                    CoinsMax = 15,
                    Experience = 40,
                    ScrapMin = 30,
                    ScrapMax = 50,
                    SignatureZaoPool = new List<string> { "huazi.q1" },
                    SignatureZaoPicks = 1,
                    ExtraGuaranteedZaoIds = new List<string> { "plant_base.q1" },
                    WeaponDropChance = 1.0f,
                    WeaponPool = CreateT0Weapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "meat.boar", Min = 6, Max = 10 },
                        new SupplySpec { Shortname = "fat.animal", Min = 30, Max = 50 },
                        new SupplySpec { Shortname = "leather", Min = 20, Max = 35 }
                    },
                    BonusChance = 0.20f,
                    BonusItemIds = new List<string> { "keycard_green", "zao:cat_claw" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "plenty",
                            Zh = "访客 {name} 试图提前支取本季度猪肉指标，已被「高产饲料猪」就地否决并送回睡袋。",
                            En = "Resident {name} attempted an unauthorized early withdrawal from this quarter's pork quota and was promptly vetoed back to their sleeping bag by the High-Yield Feed Boar.",
                            Ru = "Посетитель {name} попытался досрочно изъять квартальную норму свинины, но «Высокопродуктивный кабан» наложил вето и отправил его в спальник."
                        }
                    }
                },
                ["sheep"] = new SpeciesConfig
                {
                    Tier = "T0",
                    Prefab = "assets/rust.ai/agents/sheep/sheep.prefab",
                    Scale = 2.4f,
                    MaxHealth = 250f,
                    DamageMin = 10f,
                    DamageMax = 12f,
                    RespawnMinMinutes = 15f,
                    RespawnMaxMinutes = 20f,
                    NameZh = "502抗撞羊",
                    NameEn = "502-Reinforced Sheep",
                    NameRu = "Овца на клее 502",
                    CoinsMin = 10,
                    CoinsMax = 15,
                    Experience = 40,
                    ScrapMin = 30,
                    ScrapMax = 50,
                    SignatureZaoPool = new List<string> { "durability.q1" },
                    SignatureZaoPicks = 1,
                    WeaponDropChance = 1.0f,
                    WeaponPool = CreateT0Weapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "cloth", Min = 40, Max = 70 },
                        new SupplySpec { Shortname = "fat.animal", Min = 20, Max = 40 }
                    },
                    BonusChance = 0.20f,
                    BonusItemIds = new List<string> { "keycard_green", "zao:cat_claw" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "love",
                            Zh = "访客 {name} 用额头亲测了「502抗撞羊」的粘合强度，检验结果：头没羊硬。",
                            En = "Resident {name} field-tested the tensile strength of the 502-Reinforced Sheep with their forehead. Verdict: skull lost.",
                            Ru = "Посетитель {name} лбом проверил прочность сцепления «Овцы на клее 502». Заключение: череп уступил."
                        }
                    }
                },
                ["stag"] = new SpeciesConfig
                {
                    Tier = "T1",
                    Prefab = "assets/rust.ai/agents/stag/stag.prefab",
                    Scale = 2.2f,
                    MaxHealth = 450f,
                    DamageMin = 15f,
                    DamageMax = 18f,
                    RespawnMinMinutes = 20f,
                    RespawnMaxMinutes = 30f,
                    NameZh = "致幻大牡鹿",
                    NameEn = "LSD-Enhanced Stag",
                    NameRu = "Олень под ЛСД",
                    CoinsMin = 20,
                    CoinsMax = 35,
                    Experience = 90,
                    ScrapMin = 80,
                    ScrapMax = 120,
                    SignatureZaoPool = new List<string> { "night_vision.q2", "night_vision.q3" },
                    SignatureZaoPicks = 1,
                    WeaponDropChance = 0.50f,
                    WeaponPool = CreateT1Weapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "deermeat.raw", Min = 6, Max = 10 },
                        new SupplySpec { Shortname = "leather", Min = 25, Max = 45 }
                    },
                    RandomComponentPicks = 3,
                    ComponentPool = CreateT1Components(),
                    BonusChance = 0.25f,
                    BonusItemIds = new List<string> { "keycard_blue", "zao:neural_catalyst" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "love",
                            Zh = "访客 {name} 试图与「致幻大牡鹿」核对眼前是不是一片绿，已被鹿角顶回现实世界。",
                            En = "Resident {name} tried to verify with the LSD-Enhanced Stag whether everything really looked green, and was antlered straight back to reality.",
                            Ru = "Посетитель {name} попытался сверить с «Оленем под ЛСД», действительно ли всё вокруг зелёное, и был рогами возвращён в реальность."
                        }
                    }
                },
                ["bull"] = new SpeciesConfig
                {
                    Tier = "T1",
                    Prefab = "assets/rust.ai/agents/bull/bull.prefab",
                    Scale = 2.1f,
                    MaxHealth = 550f,
                    DamageMin = 18f,
                    DamageMax = 22f,
                    RespawnMinMinutes = 20f,
                    RespawnMaxMinutes = 30f,
                    NameZh = "自愿加班牛",
                    NameEn = "Voluntary Overtime Bull",
                    NameRu = "Бык-ударник",
                    CoinsMin = 20,
                    CoinsMax = 35,
                    Experience = 90,
                    ScrapMin = 80,
                    ScrapMax = 120,
                    SignatureZaoPool = new List<string> { "overtime_brew" },
                    SignatureZaoPicks = 1,
                    WeaponDropChance = 0.50f,
                    WeaponPool = CreateT1Weapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "fat.animal", Min = 40, Max = 65 },
                        new SupplySpec { Shortname = "leather", Min = 35, Max = 55 }
                    },
                    RandomComponentPicks = 3,
                    ComponentPool = CreateT1Components(),
                    BonusChance = 0.25f,
                    BonusItemIds = new List<string> { "keycard_blue", "zao:neural_catalyst" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "plenty",
                            Zh = "访客 {name} 在港口劝说「自愿加班牛」早点下班，因涉嫌煽动怠工被该劳模当场顶回睡袋。",
                            En = "Resident {name} urged the Voluntary Overtime Bull at Harbor to clock out early and was gored straight back to their sleeping bag for inciting slacking.",
                            Ru = "В порту посетитель {name} посоветовал «Быку-ударнику» уйти со смены пораньше, за что был немедленно забодан в спальник за подстрекательство к саботажу."
                        }
                    }
                },
                ["croc"] = new SpeciesConfig
                {
                    Tier = "T1",
                    Prefab = "assets/rust.ai/agents/crocodile/crocodile.prefab",
                    Scale = 2.0f,
                    MaxHealth = 650f,
                    DamageMin = 18f,
                    DamageMax = 22f,
                    RespawnMinMinutes = 20f,
                    RespawnMaxMinutes = 30f,
                    NameZh = "达标排放鳄",
                    NameEn = "Compliant-Runoff Croc",
                    NameRu = "Крокодил по нормам СанПиН",
                    CoinsMin = 20,
                    CoinsMax = 35,
                    Experience = 90,
                    ScrapMin = 80,
                    ScrapMax = 120,
                    SignatureZaoPool = new List<string>
                    {
                        "blue_small.q1", "blue_small.q2",
                        "huazi.q1", "huazi.q2",
                        "durability.q1", "durability.q2",
                        "night_vision.q1", "night_vision.q2",
                        "prozac.q1", "prozac.q2",
                        "sleep_bag.q1", "sleep_bag.q2"
                    },
                    SignatureZaoPicks = 2,
                    ExtraGuaranteedZaoIds = new List<string> { "strong_heart" },
                    WeaponDropChance = 0.50f,
                    WeaponPool = CreateT1Weapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "fat.animal", Min = 40, Max = 70 },
                        new SupplySpec { Shortname = "leather", Min = 35, Max = 55 }
                    },
                    RandomComponentPicks = 3,
                    ComponentPool = CreateT1Components(),
                    BonusChance = 0.25f,
                    BonusItemIds = new List<string> { "keycard_blue", "zao:neural_catalyst" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "truth",
                            Zh = "经核实，污水处理厂从未发生废水泄漏；访客 {name} 与「达标排放鳄」的肢体接触纯属生态友好互动。",
                            En = "Records confirm zero wastewater leaks at Water Treatment; Resident {name}'s physical contact with the Compliant-Runoff Croc was strictly an eco-friendly interaction.",
                            Ru = "По данным проверки, утечек сточных вод на очистных никогда не было. Контакт посетителя {name} с «Крокодилом по нормам СанПиН» признан экологически безопасным."
                        }
                    }
                },
                ["panther"] = new SpeciesConfig
                {
                    Tier = "T2",
                    Prefab = "assets/rust.ai/agents/panther/panther.prefab",
                    Scale = 2.3f,
                    MaxHealth = 900f,
                    DamageMin = 24f,
                    DamageMax = 28f,
                    RespawnMinMinutes = 30f,
                    RespawnMaxMinutes = 40f,
                    NameZh = "情绪稳定豹",
                    NameEn = "Emotionally Stable Panther",
                    NameRu = "Эмоционально стабильная пантера",
                    CoinsMin = 40,
                    CoinsMax = 60,
                    Experience = 160,
                    ScrapMin = 150,
                    ScrapMax = 250,
                    SignatureZaoPool = new List<string> { "prozac.q2", "prozac.q3" },
                    SignatureZaoPicks = 1,
                    WeaponDropChance = 1.0f,
                    WeaponPool = CreateT2Weapons(),
                    HighRollWeaponChance = 0.15f,
                    HighRollWeaponPool = CreateT2HighRollWeapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "metal.refined", Min = 15, Max = 30 },
                        new SupplySpec { Shortname = "leather", Min = 40, Max = 60 }
                    },
                    RandomComponentPicks = 3,
                    ComponentPool = CreateT2Components(),
                    GuaranteedCatalystMin = 1,
                    GuaranteedCatalystMax = 2,
                    BonusChance = 0.15f,
                    BonusItemIds = new List<string> { "keycard_red" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "love",
                            Zh = "情绪稳定豹在听证会上哭诉：“经过半年的精神病治疗，我的咬人冲动已经下降了很多，直到访客 {name} 不长眼用枪打断了我的百忧解疗程。”",
                            En = "The Emotionally Stable Panther testified in tears: \"After six months of therapy, my urge to bite had dropped way down—until Resident {name} rudely interrupted my Prozac session with a gun.\"",
                            Ru = "«Эмоционально стабильная пантера» в слезах заявила на слушании: «За полгода терапии моё желание кусаться заметно снизилось — пока посетитель {name} не прервал мой курс Прозака выстрелом»."
                        }
                    }
                },
                ["bear"] = new SpeciesConfig
                {
                    Tier = "T2",
                    Prefab = "assets/rust.ai/agents/bear/bear.prefab",
                    Scale = 2.0f,
                    MaxHealth = 1200f,
                    DamageMin = 28f,
                    DamageMax = 35f,
                    RespawnMinMinutes = 30f,
                    RespawnMaxMinutes = 40f,
                    NameZh = "三期临床熊",
                    NameEn = "Phase-III Trial Bear",
                    NameRu = "Медведь III фазы испытаний",
                    CoinsMin = 40,
                    CoinsMax = 60,
                    Experience = 160,
                    ScrapMin = 150,
                    ScrapMax = 250,
                    SignatureZaoPool = new List<string> { "huazi.q2", "huazi.q3" },
                    SignatureZaoPicks = 1,
                    ExtraGuaranteedZaoIds = new List<string> { "strong_heart" },
                    WeaponDropChance = 1.0f,
                    WeaponPool = CreateT2Weapons(),
                    HighRollWeaponChance = 0.15f,
                    HighRollWeaponPool = CreateT2HighRollWeapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "metal.refined", Min = 15, Max = 30 },
                        new SupplySpec { Shortname = "bearmeat", Min = 8, Max = 14 },
                        new SupplySpec { Shortname = "fat.animal", Min = 60, Max = 90 }
                    },
                    RandomComponentPicks = 3,
                    ComponentPool = CreateT2Components(),
                    GuaranteedCatalystMin = 1,
                    GuaranteedCatalystMax = 2,
                    BonusChance = 0.15f,
                    BonusItemIds = new List<string> { "keycard_red" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "peace",
                            Zh = "访客 {name} 与「三期临床熊」进行了友好且短暂的学术交流，双方最终由熊掌达成共识。",
                            En = "Resident {name} held a brief, cordial academic exchange with the Phase-III Trial Bear; consensus was reached swiftly via paw.",
                            Ru = "Посетитель {name} провёл краткий и содержательный научный диспут с «Медведем III фазы испытаний». Консенсус был достигнут лапой."
                        }
                    }
                },
                ["polarbear"] = new SpeciesConfig
                {
                    Tier = "T2",
                    Prefab = "assets/rust.ai/agents/bear/polarbear.prefab",
                    Scale = 2.1f,
                    MaxHealth = 1500f,
                    DamageMin = 28f,
                    DamageMax = 35f,
                    RespawnMinMinutes = 30f,
                    RespawnMaxMinutes = 40f,
                    NameZh = "断药大白熊",
                    NameEn = "Off-Meds Polar Bear",
                    NameRu = "Белый медведь без таблеток",
                    CoinsMin = 40,
                    CoinsMax = 60,
                    Experience = 160,
                    ScrapMin = 150,
                    ScrapMax = 250,
                    SignatureZaoPool = new List<string> { "blue_large.q1", "blue_large.q2" },
                    SignatureZaoPicks = 1,
                    RandomExtraZaoId = "heart_rescue.q1",
                    RandomExtraZaoChance = 0.25f,
                    WeaponDropChance = 1.0f,
                    WeaponPool = CreateT2Weapons(),
                    HighRollWeaponChance = 0.15f,
                    HighRollWeaponPool = CreateT2HighRollWeapons(),
                    GuaranteedSupplies = new List<SupplySpec>
                    {
                        new SupplySpec { Shortname = "metal.refined", Min = 15, Max = 30 },
                        new SupplySpec { Shortname = "bearmeat", Min = 8, Max = 14 },
                        new SupplySpec { Shortname = "fat.animal", Min = 60, Max = 90 }
                    },
                    RandomComponentPicks = 3,
                    ComponentPool = CreateT2Components(),
                    GuaranteedCatalystMin = 1,
                    GuaranteedCatalystMax = 2,
                    BonusChance = 0.15f,
                    BonusItemIds = new List<string> { "keycard_red" },
                    DeathLines = new List<DeathLineSpec>
                    {
                        new DeathLineSpec
                        {
                            Ministry = "truth",
                            Zh = "极地冷链从未发生破损；访客 {name} 系自愿钻入「断药大白熊」怀中取暖，并主动放弃了呼吸权。",
                            En = "Arctic cold-chain integrity remains 100%; Resident {name} voluntarily climbed into the Off-Meds Polar Bear's arms for warmth and relinquished breathing privileges.",
                            Ru = "Холодовая цепь в Арктике не нарушалась. Посетитель {name} добровольно забрался погреться в объятия «Белого медведя без таблеток» и сам отказался от дыхания."
                        }
                    }
                }
            };
        }

        #endregion

        #region Runtime State

        private sealed class MonumentSlot
        {
            public string MonumentId;
            public string MonumentName;
            public string MonumentPrefab;
            public Vector3 Center;
            public Vector3 SpawnPos;
            public Quaternion SpawnRot;
            public float LeashRadius;
            public List<string> SpeciesPool;
            public ActiveBeast LiveBeast;
            public float NextRespawnAt;
        }

        private sealed class ActiveBeast
        {
            public ulong NetId;
            public BaseCombatEntity Entity;
            public SenseComponent Senses;
            public RustNavMeshAgent NavAgent;
            public FSMComponent Fsm;
            public LivestockAnimal Livestock;
            public MonumentSlot Slot;
            public string SpeciesKey;
            public SpeciesConfig Spec;
            public Vector3 HomePos;
            public float LeashRadius;
            public bool IsAdHoc;

            public readonly Dictionary<ulong, float> AggroUntil = new Dictionary<ulong, float>();
            public readonly Dictionary<ulong, float> DamageByPlayer = new Dictionary<ulong, float>();
            public readonly Dictionary<ulong, float> HudUntil = new Dictionary<ulong, float>();
            public float LastCombatAt;
            public float LastHitPlayerAt;
            public float UnreachableSeconds;
            public bool IsRetreating;
            public float RetreatStartedAt;
        }

        private PluginConfig settings;
        private bool configLoadFailed;
        private NPCTeam sharedNeutralTeam;
        private Timer mainTickTimer;
        private bool serverReady;

        private readonly List<MonumentSlot> monumentSlots = new List<MonumentSlot>();
        private readonly Dictionary<ulong, ActiveBeast> beastsByNetId = new Dictionary<ulong, ActiveBeast>();
        private readonly List<ActiveBeast> beastList = new List<ActiveBeast>();
        private readonly Dictionary<ulong, ulong> playerHudBeast = new Dictionary<ulong, ulong>();
        private readonly Dictionary<ulong, float> playerNoticeCooldown = new Dictionary<ulong, float>();
        private readonly List<ulong> idBuffer = new List<ulong>(16);

        #endregion

        #region Lifecycle & Config

        protected override void LoadDefaultConfig()
        {
            configLoadFailed = false;
            settings = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            configLoadFailed = false;
            try
            {
                settings = Config.ReadObject<PluginConfig>();
                if (settings == null || settings.Species == null || settings.Species.Count == 0)
                {
                    configLoadFailed = true;
                    PrintError("MonumentBeasts config invalid or empty; using in-memory defaults without overwriting disk config.");
                    settings = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                configLoadFailed = true;
                PrintError("Failed to load MonumentBeasts config (" + ex.Message + "); using in-memory defaults without overwriting disk config.");
                settings = new PluginConfig();
            }

            if (settings.Combat == null) settings.Combat = new CombatConfig();
            if (settings.AntiCheese == null) settings.AntiCheese = new AntiCheeseConfig();
            if (settings.Hud == null) settings.Hud = new HudConfig();
            if (settings.Loot == null) settings.Loot = new LootSettings();
            if (settings.ExcludedMonumentKeywords == null) settings.ExcludedMonumentKeywords = new List<string>();
            if (settings.MonumentRules == null) settings.MonumentRules = new List<MonumentRule>();

            var normalizedSpecies = new Dictionary<string, SpeciesConfig>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, SpeciesConfig> kv in settings.Species)
            {
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                {
                    normalizedSpecies[kv.Key] = kv.Value;
                }
            }
            settings.Species = normalizedSpecies;
        }

        protected override void SaveConfig()
        {
            if (configLoadFailed) return;
            Config.WriteObject(settings, true);
        }

        private void Init()
        {
            permission.RegisterPermission(AdminPerm, this);
            EnsureSharedNeutralTeam();
        }

        private void OnServerInitialized()
        {
            serverReady = true;
            if (!settings.Enabled)
            {
                return;
            }

            StartWhenNavMeshReady();
        }

        private void StartWhenNavMeshReady()
        {
            if (!serverReady || !settings.Enabled)
            {
                return;
            }

            if (RustNavigation.Instance == null || !RustNavigation.Instance.IsDefaultNavmeshBuilt())
            {
                timer.Once(5f, StartWhenNavMeshReady);
                return;
            }

            DiscoverMonuments();
            if (settings.AutoSpawnAtMonuments)
            {
                SpawnAllMonumentSlots();
            }

            float interval = Mathf.Clamp(settings.Combat.TickIntervalSeconds, 0.25f, 2.0f);
            mainTickTimer?.Destroy();
            mainTickTimer = timer.Every(interval, TickBeasts);
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (!serverReady || plugin == null || plugin.Name != "EventCore")
            {
                return;
            }

            for (int i = 0; i < beastList.Count; i++)
            {
                ActiveBeast beast = beastList[i];
                if (beast?.Entity != null && !beast.Entity.IsDestroyed && !beast.Entity.IsDead())
                {
                    RegisterBeastWithEventCore(beast.Entity, beast.Slot != null ? beast.Slot.MonumentId : beast.SpeciesKey);
                }
            }
        }

        private void RegisterBeastWithEventCore(BaseCombatEntity combat, string sourceId)
        {
            if (combat == null || combat.IsDestroyed || combat.net == null)
            {
                return;
            }

            if (EventCore == null || !EventCore.IsLoaded)
            {
                return;
            }

            EventCore.Call("RegisterEntity", combat, EventTag, 0UL, null, sourceId ?? string.Empty);
        }

        private void Unload()
        {
            try
            {
                mainTickTimer?.Destroy();
                mainTickTimer = null;

                DestroyAllHuds();
                KillAllActiveBeasts();
                monumentSlots.Clear();
            }
            finally
            {
                if (sharedNeutralTeam != null)
                {
                    UnityEngine.Object.Destroy(sharedNeutralTeam);
                    sharedNeutralTeam = null;
                }
            }
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player == null)
            {
                return;
            }

            DestroyHud(player);
            playerNoticeCooldown.Remove(player.userID);
        }

        private NPCTeam EnsureSharedNeutralTeam()
        {
            if (sharedNeutralTeam == null)
            {
                sharedNeutralTeam = ScriptableObject.CreateInstance<NPCTeam>();
                sharedNeutralTeam.players = NPCStance.Ignore;
                sharedNeutralTeam.attackers = NPCStance.Attack;
                sharedNeutralTeam.attacks = new List<NPCTeam>();
                sharedNeutralTeam.fears = new List<NPCTeam>();
            }
            return sharedNeutralTeam;
        }

        #endregion

        #region Public Cross-Plugin API (CatFacilityFlavor)

        // Called by CatFacilityFlavor when a BaseNPC2 kills a real player to avoid duplicate generic animal broadcasts.
        public Dictionary<string, string> GetCustomDeathBroadcast(BaseEntity initiator)
        {
            if (initiator == null || initiator.net == null || beastsByNetId.Count == 0)
            {
                return null;
            }

            if (!beastsByNetId.TryGetValue(initiator.net.ID.Value, out ActiveBeast beast) || beast.Spec == null)
            {
                return null;
            }

            List<DeathLineSpec> lines = beast.Spec.DeathLines;
            if (lines == null || lines.Count == 0)
            {
                return null;
            }

            DeathLineSpec pick = lines[UnityEngine.Random.Range(0, lines.Count)];
            return new Dictionary<string, string>
            {
                ["ministry"] = pick.Ministry ?? "truth",
                ["zh"] = pick.Zh ?? string.Empty,
                ["en"] = pick.En ?? string.Empty,
                ["ru"] = pick.Ru ?? string.Empty
            };
        }

        public bool IsMonumentBeast(BaseEntity entity)
        {
            return entity != null && entity.net != null && beastsByNetId.ContainsKey(entity.net.ID.Value);
        }

        #endregion

        #region Monument Discovery & Spawning

        private void DiscoverMonuments()
        {
            monumentSlots.Clear();
            MonumentInfo[] monuments = UnityEngine.Object.FindObjectsByType<MonumentInfo>(FindObjectsSortMode.None);
            if (monuments == null || monuments.Length == 0)
            {
                PrintWarning("No MonumentInfo objects found; skipping monument discovery.");
                return;
            }

            int index = 0;
            foreach (MonumentInfo monument in monuments)
            {
                if (monument == null || monument.shouldDisplayOnMap == false && !IsKnownRoadsidePrefab(monument.name))
                {
                    continue;
                }

                string prefabLower = (monument.name ?? string.Empty).ToLowerInvariant();
                if (IsExcludedMonument(prefabLower))
                {
                    continue;
                }

                MonumentRule rule = MatchMonumentRule(prefabLower);
                if (rule == null || rule.SpeciesPool == null || rule.SpeciesPool.Count == 0)
                {
                    continue;
                }

                List<string> pool = BuildEffectivePool(monument, rule);
                if (pool.Count == 0)
                {
                    continue;
                }

                if (!TryFindMonumentSpawnPoint(monument, out Vector3 spawnPos, out Quaternion spawnRot))
                {
                    PrintWarning("Could not find valid NavMesh spawn point for monument: " + monument.name);
                    continue;
                }

                index++;
                string displayName = !string.IsNullOrWhiteSpace(monument.displayPhrase?.english)
                    ? monument.displayPhrase.english
                    : rule.Keyword;

                monumentSlots.Add(new MonumentSlot
                {
                    MonumentId = string.Format(CultureInfo.InvariantCulture, "{0}_{1}", rule.Keyword, index),
                    MonumentName = displayName,
                    MonumentPrefab = monument.name,
                    Center = monument.transform.position,
                    SpawnPos = spawnPos,
                    SpawnRot = spawnRot,
                    LeashRadius = rule.LargeMonument ? settings.Combat.LeashLargeMonument : settings.Combat.LeashSmallMonument,
                    SpeciesPool = pool
                });
            }

            Puts(string.Format(CultureInfo.InvariantCulture, "Discovered {0} monument beast slots.", monumentSlots.Count));
        }

        private static bool IsKnownRoadsidePrefab(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName))
            {
                return false;
            }

            string lower = prefabName.ToLowerInvariant();
            return lower.Contains("supermarket") || lower.Contains("gas_station") || lower.Contains("warehouse");
        }

        private bool IsExcludedMonument(string prefabLower)
        {
            if (string.IsNullOrEmpty(prefabLower) || settings.ExcludedMonumentKeywords == null)
            {
                return true;
            }

            for (int i = 0; i < settings.ExcludedMonumentKeywords.Count; i++)
            {
                string kw = settings.ExcludedMonumentKeywords[i];
                if (!string.IsNullOrEmpty(kw) && prefabLower.Contains(kw.ToLowerInvariant()))
                {
                    return true;
                }
            }
            return false;
        }

        private MonumentRule MatchMonumentRule(string prefabLower)
        {
            if (settings.MonumentRules == null)
            {
                return null;
            }

            for (int i = 0; i < settings.MonumentRules.Count; i++)
            {
                MonumentRule rule = settings.MonumentRules[i];
                if (rule != null && !string.IsNullOrEmpty(rule.Keyword) &&
                    prefabLower.Contains(rule.Keyword.ToLowerInvariant()))
                {
                    return rule;
                }
            }
            return null;
        }

        private List<string> BuildEffectivePool(MonumentInfo monument, MonumentRule rule)
        {
            var valid = new List<string>();
            bool inSnowBiome = TerrainMeta.BiomeMap != null &&
                               TerrainMeta.BiomeMap.GetBiome(monument.transform.position, TerrainBiome.ARCTIC) >= 0.5f;

            for (int i = 0; i < rule.SpeciesPool.Count; i++)
            {
                string key = rule.SpeciesPool[i];
                if (inSnowBiome && string.Equals(key, "bear", StringComparison.OrdinalIgnoreCase) &&
                    settings.Species.ContainsKey("polarbear"))
                {
                    key = "polarbear";
                }

                if (settings.Species.ContainsKey(key) && !valid.Contains(key))
                {
                    valid.Add(key);
                }
            }

            return valid;
        }

        private bool TryFindMonumentSpawnPoint(MonumentInfo monument, out Vector3 spawnPos, out Quaternion spawnRot)
        {
            spawnPos = monument.transform.position;
            spawnRot = Quaternion.identity;

            Vector3 center = monument.transform.position;
            float baseExtent = Mathf.Max(monument.Bounds.extents.x, monument.Bounds.extents.z);
            float minRadius = Mathf.Clamp(baseExtent * 0.45f, 16f, 45f);
            float maxRadius = Mathf.Clamp(baseExtent * 0.92f, 32f, 80f);

            float[] radii = { minRadius, (minRadius + maxRadius) * 0.5f, maxRadius, minRadius * 0.7f };
            int groundMask = LayerMask.GetMask("Terrain", "World", "Default");
            int blockMask = LayerMask.GetMask("Construction", "Deployed", "Prevent Building", "World");

            for (int rIdx = 0; rIdx < radii.Length; rIdx++)
            {
                float radius = radii[rIdx];
                int steps = 24;
                float startAngle = UnityEngine.Random.Range(0f, 360f);

                for (int s = 0; s < steps; s++)
                {
                    float rad = (startAngle + s * (360f / steps)) * Mathf.Deg2Rad;
                    Vector3 candidate = center + new Vector3(Mathf.Cos(rad) * radius, 0f, Mathf.Sin(rad) * radius);
                    float terrainY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(candidate) : center.y;
                    candidate.y = terrainY;

                    if (WaterLevel.GetWaterDepth(candidate, true, false) > 0.35f)
                    {
                        continue;
                    }

                    if (!Physics.Raycast(candidate + Vector3.up * 25f, Vector3.down, out RaycastHit hit, 45f, groundMask))
                    {
                        continue;
                    }

                    // Avoid roofs/bridges significantly higher than terrain
                    if (Mathf.Abs(hit.point.y - terrainY) > 4.5f)
                    {
                        continue;
                    }

                    if (Vector3.Angle(hit.normal, Vector3.up) > 26f)
                    {
                        continue;
                    }

                    if (!RustNavMeshHelpers.SamplePosition(hit.point, out NavMeshHit navHit, 3.0f, RustNavMeshHelpers.AllAreas))
                    {
                        continue;
                    }

                    if (WaterLevel.GetWaterDepth(navHit.position, true, false) > 0.35f)
                    {
                        continue;
                    }

                    // Ensure headroom so giant beasts don't spawn clipped inside low awnings
                    if (Physics.Raycast(navHit.position + Vector3.up * 0.6f, Vector3.up, 4.0f, blockMask))
                    {
                        continue;
                    }

                    spawnPos = navHit.position;
                    Vector3 away = (spawnPos - center);
                    away.y = 0f;
                    spawnRot = away.sqrMagnitude > 0.1f ? Quaternion.LookRotation(away.normalized, Vector3.up) : Quaternion.identity;
                    return true;
                }
            }

            // Last-resort direct Gen2 NavMesh sample near monument center
            if (RustNavMeshHelpers.SamplePosition(center, out NavMeshHit fallback, 30f, RustNavMeshHelpers.AllAreas))
            {
                spawnPos = fallback.position;
                return true;
            }

            return false;
        }

        private void SpawnAllMonumentSlots()
        {
            int spawned = 0;
            for (int i = 0; i < monumentSlots.Count; i++)
            {
                MonumentSlot slot = monumentSlots[i];
                if (slot.LiveBeast != null)
                {
                    continue;
                }

                if (SpawnBeastForSlot(slot))
                {
                    spawned++;
                }
            }

            Puts(string.Format(CultureInfo.InvariantCulture, "Spawned {0}/{1} monument beasts.", spawned, monumentSlots.Count));
        }

        private bool SpawnBeastForSlot(MonumentSlot slot)
        {
            if (slot == null || slot.SpeciesPool == null || slot.SpeciesPool.Count == 0)
            {
                return false;
            }

            string speciesKey = slot.SpeciesPool[UnityEngine.Random.Range(0, slot.SpeciesPool.Count)];
            if (!settings.Species.TryGetValue(speciesKey, out SpeciesConfig spec))
            {
                return false;
            }

            if (SpawnBeastInstance(speciesKey, spec, slot.SpawnPos, slot.SpawnRot, spec.Scale, slot.LeashRadius, slot, false, out ActiveBeast beast, out string err))
            {
                slot.LiveBeast = beast;
                slot.NextRespawnAt = 0f;
                return true;
            }

            PrintWarning("Failed spawning " + speciesKey + " at " + slot.MonumentName + ": " + err);
            slot.NextRespawnAt = Time.realtimeSinceStartup + 120f;
            return false;
        }

        private bool SpawnBeastInstance(
            string speciesKey,
            SpeciesConfig spec,
            Vector3 position,
            Quaternion rotation,
            float scale,
            float leashRadius,
            MonumentSlot slot,
            bool isAdHoc,
            out ActiveBeast beast,
            out string error)
        {
            beast = null;
            error = null;

            BaseEntity raw = GameManager.server.CreateEntity(spec.Prefab, position, rotation);
            if (raw == null)
            {
                error = "CreateEntity returned null for " + spec.Prefab;
                return false;
            }

            BaseCombatEntity combat = raw as BaseCombatEntity;
            if (combat == null)
            {
                raw.Kill();
                error = "Entity is not BaseCombatEntity";
                return false;
            }

            combat.enableSaving = false;
            combat.OwnerID = 0UL;
            combat.networkEntityScale = true;
            combat.transform.localScale = Vector3.one * scale;

            // Configure BasicAnimalFsm BEFORE Spawn() because FSMComponent.InitShared() -> BuildAlive()
            // snapshots fleeBelowHealthFraction & chaseGiveUpSeconds during Spawn().
            BasicAnimalFsm basicFsm = combat.GetComponent<BasicAnimalFsm>();
            if (basicFsm != null)
            {
                FsmFleeHpField?.SetValue(basicFsm, 0f);
                FsmFleeShotField?.SetValue(basicFsm, 0f);
                FsmChaseGiveUpField?.SetValue(basicFsm, 60f);
                FsmCooldownField?.SetValue(basicFsm, 1.5f);
            }

            combat.Spawn();
            combat.InitializeHealth(spec.MaxHealth, spec.MaxHealth);
            combat.SendNetworkUpdateImmediate();

            SenseComponent sense = (combat as BaseNPC2)?.Senses ?? combat.GetComponent<SenseComponent>();
            if (sense != null && SenseTeamField != null)
            {
                SenseTeamField.SetValue(sense, EnsureSharedNeutralTeam());
                sense.ClearTarget();
            }

            // Disable vanilla domesticated livestock behaviors (Lead / Pet / Milk / Shear / Needs / Breeding)
            LivestockAnimal livestock = combat as LivestockAnimal;
            if (livestock != null)
            {
                DisableLivestockFeatures(livestock);
            }

            // Register with EventCore so ZaoPills automatically skips Cat Claw 3/6-hit live instakill
            RegisterBeastWithEventCore(combat, slot != null ? slot.MonumentId : speciesKey);

            ulong netId = combat.net.ID.Value;
            beast = new ActiveBeast
            {
                NetId = netId,
                Entity = combat,
                Senses = sense,
                NavAgent = combat.GetComponent<RustNavMeshAgent>(),
                Fsm = combat.GetComponent<FSMComponent>(),
                Livestock = livestock,
                Slot = slot,
                SpeciesKey = speciesKey,
                Spec = spec,
                HomePos = position,
                LeashRadius = leashRadius,
                IsAdHoc = isAdHoc
            };

            beastsByNetId[netId] = beast;
            beastList.Add(beast);
            return true;
        }

        private static void DisableLivestockFeatures(LivestockAnimal livestock)
        {
            if (livestock == null)
            {
                return;
            }

            livestock.OwnerID = 0UL;
            LivestockAnimal.NeedsQueue?.Remove(livestock);
            LivestockBreedingPausedField?.SetValue(livestock, true);

            // Permanently lock Pet (Reserved19) and disable Cow milking (Reserved9)
            using (var scope = livestock.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                scope.Set(BaseEntity.Flags.Reserved19, true);
                scope.Set(BaseEntity.Flags.Reserved9, false);
            }

            if (livestock.IsLeading())
            {
                livestock.StopLeading();
            }

            // Server-only: clear Sheep.Fleece so WouldShear always returns false while keeping fluffy visuals on client
            if (livestock is Sheep sheep && SheepFleeceField != null)
            {
                SheepFleeceField.SetValue(sheep, null);
            }
        }

        #endregion

        #region Combat, Anti-Cheese & AI Tick

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (beastsByNetId.Count == 0 || entity == null || info == null)
            {
                return null;
            }

            // Case A: Beast attacking something
            if (info.Initiator != null && info.Initiator.net != null &&
                beastsByNetId.TryGetValue(info.Initiator.net.ID.Value, out ActiveBeast attackerBeast))
            {
                return HandleBeastAttack(attackerBeast, entity, info);
            }

            // Case B: Beast taking damage
            if (entity.net != null && beastsByNetId.TryGetValue(entity.net.ID.Value, out ActiveBeast victimBeast))
            {
                return HandleBeastDamaged(victimBeast, info);
            }

            return null;
        }

        private object HandleBeastAttack(ActiveBeast beast, BaseCombatEntity target, HitInfo info)
        {
            BasePlayer victimPlayer = target as BasePlayer;
            if (victimPlayer == null || victimPlayer.IsNpc || !victimPlayer.userID.IsSteamId())
            {
                return true;
            }

            float now = Time.realtimeSinceStartup;
            if (!IsPlayerProvoking(beast, victimPlayer.userID, now))
            {
                // Strict attacker-only guard: never harm bystanders
                if (beast.Senses != null && beast.Senses.FindTarget(out BaseEntity currentTarget) && currentTarget == victimPlayer)
                {
                    beast.Senses.ClearTarget();
                    TryTargetNearestAggressor(beast, now);
                }
                return true;
            }

            // Scale damage into configured [DamageMin, DamageMax]
            float targetDamage = UnityEngine.Random.Range(beast.Spec.DamageMin, beast.Spec.DamageMax);
            float rawTotal = info.damageTypes.Total();
            if (rawTotal > 0.01f)
            {
                info.damageTypes.ScaleAll(targetDamage / rawTotal);
            }
            else
            {
                info.damageTypes.Set(DamageType.Bite, targetDamage);
            }

            beast.LastHitPlayerAt = now;
            beast.LastCombatAt = now;
            beast.HudUntil[victimPlayer.userID] = now + settings.Hud.CombatTimeoutSeconds;
            return null;
        }

        private object HandleBeastDamaged(ActiveBeast beast, HitInfo info)
        {
            // Ignore non-player damage (wild animals, scientists, environmental chip damage)
            BasePlayer attacker = info.InitiatorPlayer;
            if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId())
            {
                if (info.Initiator is BaseVehicle veh)
                {
                    attacker = veh.GetDriver();
                }

                if (attacker == null || attacker.IsNpc || !attacker.userID.IsSteamId())
                {
                    return true;
                }
            }

            float now = Time.realtimeSinceStartup;

            // Layer 3: Out-of-leash sniper immunity
            float distFromHome = Vector3.Distance(attacker.transform.position, beast.HomePos);
            if (distFromHome > beast.LeashRadius)
            {
                SendThrottledNotice(attacker,
                    string.Format("「{0}」在据点警戒范围外拒绝配合演戏，请靠近至 {1:0} 米内交战。", beast.Spec.NameZh, beast.LeashRadius),
                    string.Format("{0} ignores fire from outside monument bounds. Move within {1:0}m to engage.", beast.Spec.NameEn, beast.LeashRadius),
                    string.Format("«{0}» игнорирует огонь из-за пределов объекта. Подойдите ближе {1:0} м.", beast.Spec.NameRu, beast.LeashRadius));
                return true;
            }

            // While retreating from rooftop cheese, block hits from unreachable high ground
            if (beast.IsRetreating && !IsPlayerReachable(beast, attacker, now))
            {
                SendThrottledNotice(attacker,
                    string.Format("「{0}」正在回窝回血，高处白嫖无效；下地正常交战即可重新开打。", beast.Spec.NameZh),
                    string.Format("{0} is resetting from rooftop cheese and ignores unreachable hits. Drop to ground level to re-engage.", beast.Spec.NameEn),
                    string.Format("«{0}» возвращается на точку лечиться и игнорирует выстрелы с крыши. Спуститесь на землю.", beast.Spec.NameRu));
                return true;
            }

            // Vehicle ramming cap
            bool isVehicleRam = info.damageTypes.Has(DamageType.Collision) ||
                                info.Initiator is BaseVehicle ||
                                (attacker.isMounted && info.Weapon == null);
            if (isVehicleRam)
            {
                float cap = Mathf.Max(1f, settings.Combat.VehicleRamDamageCap);
                float total = info.damageTypes.Total();
                if (total > cap)
                {
                    info.damageTypes.ScaleAll(cap / total);
                }
            }

            float applied = info.damageTypes.Total();
            if (applied <= 0f)
            {
                return null;
            }

            // If player re-engages fairly on ground during retreat, resume fight immediately
            if (beast.IsRetreating)
            {
                beast.IsRetreating = false;
                beast.UnreachableSeconds = 0f;
            }

            beast.AggroUntil[attacker.userID] = now + settings.Combat.AggroMemorySeconds;
            beast.HudUntil[attacker.userID] = now + settings.Hud.CombatTimeoutSeconds;
            beast.LastCombatAt = now;
            if (beast.LastHitPlayerAt <= 0f)
            {
                beast.LastHitPlayerAt = now;
            }

            if (beast.DamageByPlayer.TryGetValue(attacker.userID, out float prev))
            {
                beast.DamageByPlayer[attacker.userID] = prev + applied;
            }
            else
            {
                beast.DamageByPlayer[attacker.userID] = applied;
            }

            if (beast.Senses != null)
            {
                beast.Senses.NoteAttacker(attacker);
                if (!beast.Senses.FindTarget(out BaseEntity existingTarget) || !(existingTarget is BasePlayer))
                {
                    beast.Senses.TrySetTarget(attacker, bypassCooldown: true);
                }
            }

            // Refresh HUD cleanly next frame after HP updates
            NextTick(() =>
            {
                if (beast.Entity != null && !beast.Entity.IsDestroyed && !beast.Entity.IsDead())
                {
                    RefreshBeastHuds(beast, Time.realtimeSinceStartup);
                }
            });

            return null;
        }

        private void TickBeasts()
        {
            if (!serverReady || !settings.Enabled)
            {
                return;
            }

            float now = Time.realtimeSinceStartup;
            float dt = Mathf.Clamp(settings.Combat.TickIntervalSeconds, 0.25f, 2.0f);

            // 1. Check pending monument respawns
            if (settings.AutoSpawnAtMonuments)
            {
                for (int i = 0; i < monumentSlots.Count; i++)
                {
                    MonumentSlot slot = monumentSlots[i];
                    if (slot.LiveBeast == null && slot.NextRespawnAt > 0f && now >= slot.NextRespawnAt)
                    {
                        SpawnBeastForSlot(slot);
                    }
                }
            }

            // 2. Maintain active beasts
            for (int i = beastList.Count - 1; i >= 0; i--)
            {
                ActiveBeast beast = beastList[i];
                if (beast.Entity == null || beast.Entity.IsDestroyed || beast.Entity.IsDead())
                {
                    RemoveBeastTracking(beast, scheduleRespawn: !beast.IsAdHoc);
                    continue;
                }

                // Guard livestock features (instant StopLeading + keep Pet/Milk locked)
                if (beast.Livestock != null)
                {
                    MaintainLivestockLocks(beast);
                }

                // Prune expired aggro entries
                PruneExpiredEntries(beast.AggroUntil, now);

                if (beast.IsRetreating)
                {
                    TickRetreatingBeast(beast, now, dt);
                    RefreshBeastHuds(beast, now);
                    continue;
                }

                // Idle beast: keep gently near monument home
                if (beast.AggroUntil.Count == 0)
                {
                    beast.UnreachableSeconds = 0f;
                    if (beast.Senses != null && beast.Senses.HasTarget)
                    {
                        beast.Senses.ClearTarget();
                    }

                    // Slowly regen out of combat if chipped
                    if (beast.Entity.health < beast.Entity.MaxHealth() && now - beast.LastCombatAt > 20f)
                    {
                        beast.Entity.Heal(beast.Entity.MaxHealth() * 0.1f * dt);
                        if (beast.Entity.health >= beast.Entity.MaxHealth() - 0.5f)
                        {
                            beast.DamageByPlayer.Clear();
                        }
                    }

                    float drift = Vector3.Distance(beast.Entity.transform.position, beast.HomePos);
                    if (drift > settings.Combat.IdlePatrolLeashSlack && beast.NavAgent != null)
                    {
                        beast.NavAgent.SetDestination(beast.HomePos);
                    }

                    RefreshBeastHuds(beast, now);
                    continue;
                }

                // Active combat: enforce attacker-only targeting, leash, and anti-rooftop cheese
                BasePlayer target = EnsureValidCombatTarget(beast, now);
                if (target == null)
                {
                    beast.AggroUntil.Clear();
                    beast.UnreachableSeconds = 0f;
                    beast.Senses?.ClearTarget();
                    RefreshBeastHuds(beast, now);
                    continue;
                }

                float beastDistFromHome = Vector3.Distance(beast.Entity.transform.position, beast.HomePos);
                if (beastDistFromHome > beast.LeashRadius)
                {
                    BeginRetreat(beast, null, now);
                    RefreshBeastHuds(beast, now);
                    continue;
                }

                bool reachable = !settings.AntiCheese.Enabled || IsPlayerReachable(beast, target, now);
                if (settings.AntiCheese.Enabled)
                {
                    if (!reachable)
                    {
                        beast.UnreachableSeconds += dt;
                        if (beast.UnreachableSeconds >= settings.AntiCheese.UnreachableGraceSeconds)
                        {
                            BeginRetreat(beast, target, now);
                        }
                    }
                    else
                    {
                        beast.UnreachableSeconds = 0f;
                    }
                }

                // Prevent cowardly vanilla flee / unreachable warp while actively fighting a reachable target
                if (!beast.IsRetreating && reachable)
                {
                    SuppressFleeState(beast);
                }

                RefreshBeastHuds(beast, now);
            }
        }

        private static void SuppressFleeState(ActiveBeast beast)
        {
            if (beast?.Fsm == null || beast.Fsm.CurrentState == null)
            {
                return;
            }

            FSMStateBase cur = beast.Fsm.CurrentState;
            if (beast.Fsm is BasicAnimalFsm basic)
            {
                if (cur == basic.flee || cur == basic.roam || cur == basic.idle)
                {
                    basic.SetState(basic.chase);
                }
            }
            else if (beast.Fsm is LivestockAnimalFSM livestock)
            {
                if (cur == livestock.flee || cur == livestock.turnAndRun || cur == livestock.roam)
                {
                    livestock.SetState(livestock.chargeRun);
                }
            }
            else if (beast.Fsm is TigerFSM tiger)
            {
                if (cur == tiger.flee || cur == tiger.permaFlee || cur == tiger.attackUnreachable || cur == tiger.fastSneak)
                {
                    tiger.SetState(tiger.approach);
                }
            }
            else if (beast.Fsm is CrocodileFSM croc)
            {
                if (cur == croc.flee)
                {
                    croc.SetState(croc.approach);
                }
            }
        }

        private void MaintainLivestockLocks(ActiveBeast beast)
        {
            LivestockAnimal livestock = beast.Livestock;
            if (livestock.IsLeading())
            {
                BasePlayer leader = livestock.LeadingPlayer.Get(true);
                livestock.StopLeading();
                if (leader != null && leader.IsConnected)
                {
                    SendThrottledNotice(leader,
                        string.Format("「{0}」是园区在编变异异兽，拒绝被牵回家。", beast.Spec.NameZh),
                        string.Format("{0} is a registered Facility mutant and refuses to be led home.", beast.Spec.NameEn),
                        string.Format("«{0}» числится на балансе комплекса и на поводке домой не пойдёт.", beast.Spec.NameRu));
                }
            }

            if (!livestock.HasFlag(BaseEntity.Flags.Reserved19) || livestock.HasFlag(BaseEntity.Flags.Reserved9))
            {
                using (var scope = livestock.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                {
                    scope.Set(BaseEntity.Flags.Reserved19, true);
                    scope.Set(BaseEntity.Flags.Reserved9, false);
                }
            }
        }

        private BasePlayer EnsureValidCombatTarget(ActiveBeast beast, float now)
        {
            BasePlayer current = null;
            if (beast.Senses != null && beast.Senses.FindTarget(out BaseEntity rawTarget))
            {
                current = rawTarget as BasePlayer;
            }
            if (current != null && !current.IsDead() && current.IsConnected && !current.IsSleeping() &&
                IsPlayerProvoking(beast, current.userID, now) &&
                Vector3.Distance(current.transform.position, beast.HomePos) <= beast.LeashRadius + 8f)
            {
                return current;
            }

            return TryTargetNearestAggressor(beast, now);
        }

        private BasePlayer TryTargetNearestAggressor(ActiveBeast beast, float now)
        {
            BasePlayer best = null;
            float bestDistSq = float.MaxValue;
            Vector3 myPos = beast.Entity.transform.position;

            foreach (var kv in beast.AggroUntil)
            {
                if (kv.Value < now)
                {
                    continue;
                }

                BasePlayer p = BasePlayer.FindByID(kv.Key);
                if (p == null || !p.IsConnected || p.IsDead() || p.IsSleeping())
                {
                    continue;
                }

                if (Vector3.Distance(p.transform.position, beast.HomePos) > beast.LeashRadius + 8f)
                {
                    continue;
                }

                float dSq = (p.transform.position - myPos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = p;
                }
            }

            if (beast.Senses != null)
            {
                if (best != null)
                {
                    beast.Senses.NoteAttacker(best);
                    beast.Senses.TrySetTarget(best, bypassCooldown: true);
                }
                else
                {
                    beast.Senses.ClearTarget();
                }
            }

            return best;
        }

        private bool IsPlayerReachable(ActiveBeast beast, BasePlayer player, float now)
        {
            if (player == null || beast.Entity == null)
            {
                return false;
            }

            Vector3 pPos = player.transform.position;
            Vector3 bPos = beast.Entity.transform.position;

            // Layer 1: Native Gen2 RustNavMeshAgent reachability (rooftops, containers, minicopters, steep rocks)
            if (beast.NavAgent != null && !beast.NavAgent.CanReach(pPos))
            {
                return false;
            }

            // Layer 2: Low-obstacle cheese fallback (player perched just above reach where NavMesh barely connects)
            float horizDist = Vector3Ex.Distance2D(pPos, bPos);
            float heightDelta = pPos.y - bPos.y;
            if (horizDist < settings.AntiCheese.LowObstacleHorizontalMax &&
                heightDelta > settings.AntiCheese.LowObstacleHeightDeltaMin &&
                now - beast.LastHitPlayerAt >= settings.AntiCheese.LowObstacleNoBiteSeconds)
            {
                return false;
            }

            return true;
        }

        private void BeginRetreat(ActiveBeast beast, BasePlayer cheeser, float now)
        {
            beast.IsRetreating = true;
            beast.RetreatStartedAt = now;
            beast.UnreachableSeconds = 0f;
            beast.AggroUntil.Clear();
            beast.Senses?.ClearTarget();
            beast.NavAgent?.SetDestination(beast.HomePos);

            if (cheeser != null && cheeser.IsConnected)
            {
                SendThrottledNotice(cheeser,
                    string.Format("「{0}」看穿了你在高处白嫖，转身回窝吃饲料回血了。", beast.Spec.NameZh),
                    string.Format("{0} spotted your rooftop cheese and trotted back home to snack and heal.", beast.Spec.NameEn),
                    string.Format("«{0}» раскусил ваш отстрел с крыши и ушёл на точку есть корм и лечиться.", beast.Spec.NameRu));
            }
        }

        private void TickRetreatingBeast(ActiveBeast beast, float now, float dt)
        {
            float healAmount = beast.Entity.MaxHealth() * settings.AntiCheese.RetreatHealPercentPerSecond * dt;
            if (beast.Entity.health < beast.Entity.MaxHealth())
            {
                beast.Entity.Heal(healAmount);
            }

            beast.Senses?.ClearTarget();
            float distHome = Vector3.Distance(beast.Entity.transform.position, beast.HomePos);
            if (distHome > 4f)
            {
                if (now - beast.RetreatStartedAt >= settings.AntiCheese.RetreatWarpTimeoutSeconds)
                {
                    if (beast.NavAgent != null)
                    {
                        beast.NavAgent.Warp(beast.HomePos);
                    }
                    else
                    {
                        beast.Entity.transform.position = beast.HomePos;
                        beast.Entity.SendNetworkUpdateImmediate();
                    }
                }
                else
                {
                    beast.NavAgent?.SetDestination(beast.HomePos);
                }
            }

            bool fullHp = beast.Entity.health >= beast.Entity.MaxHealth() - 0.5f;
            if (fullHp && (distHome <= 6f || now - beast.RetreatStartedAt >= settings.AntiCheese.RetreatWarpTimeoutSeconds + 1f))
            {
                beast.IsRetreating = false;
                beast.DamageByPlayer.Clear();
            }
        }

        private static bool IsPlayerProvoking(ActiveBeast beast, ulong steamId, float now)
        {
            return beast.AggroUntil.TryGetValue(steamId, out float until) && until >= now;
        }

        #endregion

        #region Death, Loot Bag & Rewards

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (beastsByNetId.Count == 0 || entity == null || entity.net == null)
            {
                return;
            }

            if (!beastsByNetId.TryGetValue(entity.net.ID.Value, out ActiveBeast beast))
            {
                return;
            }

            Vector3 deathPos = entity.transform.position;
            BasePlayer killer = info?.InitiatorPlayer;

            if (!beast.IsAdHoc)
            {
                DistributeRewards(beast, deathPos, killer);
            }
            else if (killer != null && killer.IsConnected)
            {
                SendReply(killer, string.Format(CultureInfo.InvariantCulture,
                    "[MonumentBeasts] 测试异兽「{0}」已击杀（临时测试个体不发正式奖励）。", beast.Spec.NameZh));
            }

            RemoveBeastTracking(beast, scheduleRespawn: !beast.IsAdHoc);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (beastsByNetId.Count == 0 || entity == null || entity.net == null)
            {
                return;
            }

            if (beastsByNetId.TryGetValue(entity.net.ID.Value, out ActiveBeast beast))
            {
                RemoveBeastTracking(beast, scheduleRespawn: !beast.IsAdHoc);
            }
        }

        private void RemoveBeastTracking(ActiveBeast beast, bool scheduleRespawn)
        {
            if (beast == null)
            {
                return;
            }

            beastsByNetId.Remove(beast.NetId);
            beastList.Remove(beast);
            if (beast.Entity != null && !beast.Entity.IsDestroyed)
            {
                EventCore?.Call("UnregisterEntity", beast.Entity);
            }
            ClearHudsForBeast(beast);

            if (beast.Slot != null && beast.Slot.LiveBeast == beast)
            {
                beast.Slot.LiveBeast = null;
                if (scheduleRespawn && beast.Spec != null)
                {
                    float mins = UnityEngine.Random.Range(beast.Spec.RespawnMinMinutes, beast.Spec.RespawnMaxMinutes);
                    beast.Slot.NextRespawnAt = Time.realtimeSinceStartup + Mathf.Max(1f, mins) * 60f;
                }
            }
        }

        private void DistributeRewards(ActiveBeast beast, Vector3 deathPos, BasePlayer killer)
        {
            ulong topDamagerId = ResolveTopDamager(beast.DamageByPlayer, killer);
            List<ulong> looters = BuildAuthorizedLooters(topDamagerId);
            SpawnProtectedLootBag(beast, deathPos, looters, topDamagerId);
            AwardCoinsAndXp(beast, killer);
        }

        private static ulong ResolveTopDamager(Dictionary<ulong, float> damageByPlayer, BasePlayer killer)
        {
            ulong topId = 0UL;
            float topDmg = 0f;
            foreach (var kv in damageByPlayer)
            {
                if (kv.Key.IsSteamId() && kv.Value > topDmg)
                {
                    topDmg = kv.Value;
                    topId = kv.Key;
                }
            }

            if (topId != 0UL)
            {
                return topId;
            }

            return killer != null && killer.userID.IsSteamId() ? killer.userID : 0UL;
        }

        private List<ulong> BuildAuthorizedLooters(ulong topDamagerId)
        {
            var set = new HashSet<ulong>();
            if (topDamagerId.IsSteamId())
            {
                set.Add(topDamagerId);
                if (settings.Loot.IncludeTopDamagerTeam)
                {
                    BasePlayer owner = BasePlayer.FindByID(topDamagerId);
                    if (owner != null && owner.currentTeam != 0UL)
                    {
                        var team = RelationshipManager.ServerInstance?.FindTeam(owner.currentTeam);
                        if (team != null)
                        {
                            foreach (ulong m in team.members)
                            {
                                set.Add(m);
                            }
                        }
                    }
                }
            }

            return new List<ulong>(set);
        }

        private void SpawnProtectedLootBag(ActiveBeast beast, Vector3 pos, List<ulong> looters, ulong primaryOwner)
        {
            Vector3 dropPos = SnapToGround(pos) + Vector3.up * 0.25f;
            DroppedItemContainer bag = GameManager.server.CreateEntity(LootBagPrefab, dropPos, Quaternion.identity) as DroppedItemContainer;
            if (bag == null)
            {
                return;
            }

            bag.lootPanelName = "generic_resizable";
            bag._playerName = beast.Spec.NameZh;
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

            PopulateBeastLoot(bag.inventory, beast.Spec);
            bag.ResetRemovalTime(Mathf.Max(300f, settings.Loot.BackpackDespawnSeconds));
            bag.SendNetworkUpdate();

            if (looters.Count > 0)
            {
                EventCore?.Call("ProtectLoot", bag, looters, settings.Loot.BackpackProtectSeconds,
                    EventTag, beast.SpeciesKey, primaryOwner, false);
            }
        }

        private void PopulateBeastLoot(ItemContainer inv, SpeciesConfig spec)
        {
            if (inv == null || spec == null)
            {
                return;
            }

            // 1. Signature ZaoPills ("eat what mutated it, drop that pill")
            if (spec.SignatureZaoPool != null && spec.SignatureZaoPool.Count > 0 && spec.SignatureZaoPicks > 0)
            {
                for (int i = 0; i < spec.SignatureZaoPicks; i++)
                {
                    string zaoId = spec.SignatureZaoPool[UnityEngine.Random.Range(0, spec.SignatureZaoPool.Count)];
                    TryAddZaoItem(inv, zaoId, 1);
                }
            }

            if (spec.ExtraGuaranteedZaoIds != null)
            {
                for (int i = 0; i < spec.ExtraGuaranteedZaoIds.Count; i++)
                {
                    TryAddZaoItem(inv, spec.ExtraGuaranteedZaoIds[i], 1);
                }
            }

            if (!string.IsNullOrEmpty(spec.RandomExtraZaoId) && spec.RandomExtraZaoChance > 0f &&
                UnityEngine.Random.value <= spec.RandomExtraZaoChance)
            {
                TryAddZaoItem(inv, spec.RandomExtraZaoId, 1);
            }

            // 2. Guaranteed Catalysts (T2)
            if (spec.GuaranteedCatalystMax > 0)
            {
                int catAmt = UnityEngine.Random.Range(spec.GuaranteedCatalystMin, spec.GuaranteedCatalystMax + 1);
                if (catAmt > 0)
                {
                    TryAddZaoItem(inv, "neural_catalyst", catAmt);
                }
            }

            // 3. Weapon + Ammo (full condition, zero M249)
            if (spec.WeaponDropChance > 0f && UnityEngine.Random.value <= spec.WeaponDropChance)
            {
                bool highRoll = spec.HighRollWeaponChance > 0f &&
                                spec.HighRollWeaponPool != null &&
                                spec.HighRollWeaponPool.Count > 0 &&
                                UnityEngine.Random.value <= spec.HighRollWeaponChance;

                WeaponSpec weapon = PickWeightedWeapon(highRoll ? spec.HighRollWeaponPool : spec.WeaponPool);
                if (weapon != null && !string.IsNullOrEmpty(weapon.Shortname))
                {
                    AddVanillaItem(inv, weapon.Shortname, 1);
                    if (!string.IsNullOrEmpty(weapon.AmmoShortname) && weapon.AmmoAmount > 0)
                    {
                        AddVanillaItem(inv, weapon.AmmoShortname, weapon.AmmoAmount);
                    }
                }
            }

            // 4. Scrap
            if (spec.ScrapMax > 0)
            {
                int scrap = UnityEngine.Random.Range(spec.ScrapMin, spec.ScrapMax + 1);
                if (scrap > 0)
                {
                    AddVanillaItem(inv, "scrap", scrap);
                }
            }

            // 5. Guaranteed supplies
            if (spec.GuaranteedSupplies != null)
            {
                for (int i = 0; i < spec.GuaranteedSupplies.Count; i++)
                {
                    SupplySpec s = spec.GuaranteedSupplies[i];
                    if (s == null || string.IsNullOrEmpty(s.Shortname) || s.Max <= 0)
                    {
                        continue;
                    }
                    int amt = UnityEngine.Random.Range(s.Min, s.Max + 1);
                    if (amt > 0)
                    {
                        AddVanillaItem(inv, s.Shortname, amt);
                    }
                }
            }

            // 6. Random components
            if (spec.RandomComponentPicks > 0 && spec.ComponentPool != null && spec.ComponentPool.Count > 0)
            {
                for (int i = 0; i < spec.RandomComponentPicks; i++)
                {
                    SupplySpec comp = spec.ComponentPool[UnityEngine.Random.Range(0, spec.ComponentPool.Count)];
                    if (comp != null && !string.IsNullOrEmpty(comp.Shortname) && comp.Max > 0)
                    {
                        int amt = UnityEngine.Random.Range(comp.Min, comp.Max + 1);
                        if (amt > 0)
                        {
                            AddVanillaItem(inv, comp.Shortname, amt);
                        }
                    }
                }
            }

            // 7. Surprise bonus (Keycards / Cat Claw / Catalyst)
            if (spec.BonusChance > 0f && spec.BonusItemIds != null && spec.BonusItemIds.Count > 0 &&
                UnityEngine.Random.value <= spec.BonusChance)
            {
                string pick = spec.BonusItemIds[UnityEngine.Random.Range(0, spec.BonusItemIds.Count)];
                if (!string.IsNullOrEmpty(pick))
                {
                    if (pick.StartsWith("zao:", StringComparison.OrdinalIgnoreCase))
                    {
                        TryAddZaoItem(inv, pick.Substring(4), 1);
                    }
                    else
                    {
                        AddVanillaItem(inv, pick, 1);
                    }
                }
            }

            // 8. Rare RaidMe flare drop (T2 monument beasts only)
            if (string.Equals(spec.Tier, "T2", StringComparison.OrdinalIgnoreCase) && CatRaidMe != null && CatRaidMe.IsLoaded)
            {
                CatRaidMe.Call("TryInjectEventDrop", inv, "monument_beast.t2");
            }
        }

        private void AwardCoinsAndXp(ActiveBeast beast, BasePlayer killer)
        {
            var contributors = new Dictionary<ulong, float>();
            float totalDamage = 0f;

            foreach (var kv in beast.DamageByPlayer)
            {
                if (kv.Key.IsSteamId() && kv.Value > 0f && !float.IsNaN(kv.Value) && !float.IsInfinity(kv.Value))
                {
                    contributors[kv.Key] = kv.Value;
                    totalDamage += kv.Value;
                }
            }

            if (contributors.Count == 0 && killer != null && killer.userID.IsSteamId())
            {
                contributors[killer.userID] = 1f;
                totalDamage = 1f;
            }

            if (contributors.Count == 0 || totalDamage <= 0f)
            {
                return;
            }

            int totalCoins = UnityEngine.Random.Range(beast.Spec.CoinsMin, beast.Spec.CoinsMax + 1);
            int totalXp = Mathf.Max(0, beast.Spec.Experience);

            foreach (var kv in contributors)
            {
                float share = kv.Value / totalDamage;
                double coins = Math.Max(1d, Math.Round(totalCoins * share));
                double xp = Math.Max(1d, Math.Round(totalXp * share));

                if (totalCoins > 0 && Economics != null && Economics.IsLoaded)
                {
                    Economics.Call("Deposit", kv.Key, coins);
                }

                if (totalXp > 0 && CatExperience != null && CatExperience.IsLoaded)
                {
                    CatExperience.Call("AddXp", kv.Key, xp, EventTag);
                }

                BasePlayer p = BasePlayer.FindByID(kv.Key);
                if (p != null && p.IsConnected)
                {
                    string name = GetLocalizedName(p, beast.Spec);
                    string langCode = GetLangCode(p);
                    if (langCode == "zh")
                    {
                        SendReply(p, string.Format(CultureInfo.InvariantCulture,
                            "已击杀 [{0}]「{1}」：+{2:0} 猫币 / +{3:0} 经验，战利品袋已原地掉落。",
                            beast.Spec.Tier, name, coins, xp));
                    }
                    else if (langCode == "ru")
                    {
                        SendReply(p, string.Format(CultureInfo.InvariantCulture,
                            "Убит [{0}] «{1}»: +{2:0} Котокоинов / +{3:0} XP. Мешок с добычей на месте.",
                            beast.Spec.Tier, name, coins, xp));
                    }
                    else
                    {
                        SendReply(p, string.Format(CultureInfo.InvariantCulture,
                            "Defeated [{0}] {1}: +{2:0} Cat Coins / +{3:0} XP. Protected loot bag dropped.",
                            beast.Spec.Tier, name, coins, xp));
                    }
                }
            }
        }

        private void TryAddZaoItem(ItemContainer inv, string zaoId, int amount)
        {
            if (ZaoPills == null || !ZaoPills.IsLoaded || string.IsNullOrEmpty(zaoId) || amount <= 0)
            {
                return;
            }

            if (ZaoPills.Call("ZaoPills_CreateItem", zaoId, amount, null) is Item item)
            {
                if (!item.MoveToContainer(inv))
                {
                    item.Remove();
                }
            }
        }

        private static void AddVanillaItem(ItemContainer inv, string shortname, int amount)
        {
            Item item = ItemManager.CreateByName(shortname, amount);
            if (item == null)
            {
                return;
            }

            if (item.hasCondition)
            {
                item.condition = item.maxCondition;
            }

            if (!item.MoveToContainer(inv))
            {
                item.Remove();
            }
        }

        private static WeaponSpec PickWeightedWeapon(List<WeaponSpec> pool)
        {
            if (pool == null || pool.Count == 0)
            {
                return null;
            }

            int totalWeight = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i] != null && pool[i].Weight > 0)
                {
                    totalWeight += pool[i].Weight;
                }
            }

            if (totalWeight <= 0)
            {
                return pool[0];
            }

            int roll = UnityEngine.Random.Range(0, totalWeight);
            int acc = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i] == null || pool[i].Weight <= 0)
                {
                    continue;
                }

                acc += pool[i].Weight;
                if (roll < acc)
                {
                    return pool[i];
                }
            }

            return pool[pool.Count - 1];
        }

        #endregion

        #region Combat-Only Compact HUD

        private void RefreshBeastHuds(ActiveBeast beast, float now)
        {
            if (!settings.Hud.Enabled || beast == null || beast.HudUntil.Count == 0)
            {
                return;
            }

            idBuffer.Clear();
            foreach (var kv in beast.HudUntil)
            {
                if (kv.Value < now)
                {
                    idBuffer.Add(kv.Key);
                }
            }

            for (int i = 0; i < idBuffer.Count; i++)
            {
                ulong uid = idBuffer[i];
                beast.HudUntil.Remove(uid);
                if (playerHudBeast.TryGetValue(uid, out ulong currentNetId) && currentNetId == beast.NetId)
                {
                    BasePlayer p = BasePlayer.FindByID(uid);
                    if (p != null && p.IsConnected)
                    {
                        DestroyHud(p);
                    }
                    else
                    {
                        playerHudBeast.Remove(uid);
                    }
                }
            }

            if (beast.Entity == null || beast.Entity.IsDestroyed || beast.Entity.IsDead())
            {
                return;
            }

            foreach (var kv in beast.HudUntil)
            {
                BasePlayer p = BasePlayer.FindByID(kv.Key);
                if (p == null || !p.IsConnected || p.IsDead())
                {
                    continue;
                }

                RenderHud(p, beast);
            }
        }

        private void RenderHud(BasePlayer player, ActiveBeast beast)
        {
            CuiHelper.DestroyUi(player, HudName);

            float hp = Mathf.Max(0f, beast.Entity.health);
            float maxHp = Mathf.Max(1f, beast.Entity.MaxHealth());
            float ratio = Mathf.Clamp01(hp / maxHp);

            // Gruvbox After Dark tier colors
            string barColor = beast.Spec.Tier == "T2"
                ? "0.984 0.286 0.204 1"
                : (beast.Spec.Tier == "T1" ? "0.980 0.741 0.184 1" : "0.722 0.733 0.149 1");

            string displayName = GetLocalizedName(player, beast.Spec);
            string title = string.Format(CultureInfo.InvariantCulture, "[{0}] {1}", beast.Spec.Tier, displayName);
            string hpText = string.Format(CultureInfo.InvariantCulture, "{0:0} / {1:0}", hp, maxHp);

            var elements = new CuiElementContainer();
            elements.Add(new CuiPanel
            {
                Image = { Color = "0.314 0.286 0.271 1" },
                RectTransform = { AnchorMin = settings.Hud.AnchorMin, AnchorMax = settings.Hud.AnchorMax },
                CursorEnabled = false
            }, "Hud", HudName);

            string body = HudName + ".Body";
            elements.Add(new CuiPanel
            {
                Image = { Color = "0.090 0.094 0.098 0.95" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, HudName, body);

            elements.Add(new CuiLabel
            {
                Text = { Text = title, FontSize = 12, Align = TextAnchor.MiddleLeft, Color = "0.922 0.859 0.698 1" },
                RectTransform = { AnchorMin = "0.03 0.45", AnchorMax = "0.68 0.95" }
            }, body);

            elements.Add(new CuiLabel
            {
                Text = { Text = hpText, FontSize = 11, Align = TextAnchor.MiddleRight, Color = "0.835 0.769 0.631 1" },
                RectTransform = { AnchorMin = "0.68 0.45", AnchorMax = "0.97 0.95" }
            }, body);

            elements.Add(new CuiPanel
            {
                Image = { Color = "0.157 0.157 0.157 1" },
                RectTransform = { AnchorMin = "0.03 0.14", AnchorMax = "0.97 0.38" }
            }, body, HudName + ".Bg");

            if (ratio > 0.005f)
            {
                elements.Add(new CuiPanel
                {
                    Image = { Color = barColor },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = string.Format(CultureInfo.InvariantCulture, "{0:F3} 1", ratio) }
                }, HudName + ".Bg");
            }

            CuiHelper.AddUi(player, elements);
            playerHudBeast[player.userID] = beast.NetId;
        }

        private void ClearHudsForBeast(ActiveBeast beast)
        {
            idBuffer.Clear();
            foreach (var kv in playerHudBeast)
            {
                if (kv.Value == beast.NetId)
                {
                    idBuffer.Add(kv.Key);
                }
            }

            for (int i = 0; i < idBuffer.Count; i++)
            {
                ulong uid = idBuffer[i];
                playerHudBeast.Remove(uid);
                BasePlayer p = BasePlayer.FindByID(uid);
                if (p != null && p.IsConnected)
                {
                    CuiHelper.DestroyUi(p, HudName);
                }
            }
        }

        private void DestroyHud(BasePlayer player)
        {
            if (player == null)
            {
                return;
            }

            playerHudBeast.Remove(player.userID);
            CuiHelper.DestroyUi(player, HudName);
        }

        private void DestroyAllHuds()
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && p.IsConnected)
                {
                    CuiHelper.DestroyUi(p, HudName);
                }
            }
            playerHudBeast.Clear();
        }

        #endregion

        #region Admin Commands

        [ConsoleCommand("mbeast.status")]
        private void CmdConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAllowed(arg.Player()))
            {
                arg.ReplyWith("No permission.");
                return;
            }

            float now = Time.realtimeSinceStartup;
            var lines = new List<string>
            {
                string.Format(CultureInfo.InvariantCulture,
                    "MonumentBeasts v{0}: slots={1}, live={2}, autoSpawn={3}",
                    Version, monumentSlots.Count, beastList.Count, settings.AutoSpawnAtMonuments)
            };

            for (int i = 0; i < monumentSlots.Count; i++)
            {
                MonumentSlot s = monumentSlots[i];
                if (s.LiveBeast != null && s.LiveBeast.Entity != null && !s.LiveBeast.Entity.IsDestroyed)
                {
                    ActiveBeast b = s.LiveBeast;
                    lines.Add(string.Format(CultureInfo.InvariantCulture,
                        "  [{0}] {1} ({2:F0},{3:F0}) -> ALIVE {4} ({5}) x{6:F1} hp={7:0}/{8:0} aggro={9}",
                        s.MonumentId, s.MonumentName, s.SpawnPos.x, s.SpawnPos.z,
                        b.SpeciesKey, b.Spec.NameZh, b.Spec.Scale,
                        b.Entity.health, b.Entity.MaxHealth(), b.AggroUntil.Count));
                }
                else
                {
                    float wait = Mathf.Max(0f, s.NextRespawnAt - now);
                    lines.Add(string.Format(CultureInfo.InvariantCulture,
                        "  [{0}] {1} -> RESPAWN in {2:0}s (pool={3})",
                        s.MonumentId, s.MonumentName, wait, string.Join("/", s.SpeciesPool)));
                }
            }

            arg.ReplyWith(string.Join("\n", lines));
        }

        [ConsoleCommand("mbeast.respawn")]
        private void CmdConsoleRespawn(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAllowed(arg.Player()))
            {
                arg.ReplyWith("No permission.");
                return;
            }

            string filter = arg.GetString(0, "all");
            int spawned = 0;
            for (int i = 0; i < monumentSlots.Count; i++)
            {
                MonumentSlot s = monumentSlots[i];
                if (!string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase) &&
                    s.MonumentId.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    s.MonumentName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (s.LiveBeast != null && s.LiveBeast.Entity != null && !s.LiveBeast.Entity.IsDestroyed)
                {
                    s.LiveBeast.Entity.Kill();
                }

                if (SpawnBeastForSlot(s))
                {
                    spawned++;
                }
            }

            arg.ReplyWith("Respawned " + spawned + " monument beasts.");
        }

        [ConsoleCommand("mbeast.spawn")]
        private void CmdConsoleSpawn(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAllowed(arg.Player()))
            {
                arg.ReplyWith("No permission.");
                return;
            }

            string targetName = arg.GetString(0, "");
            string speciesKey = arg.GetString(1, "chicken");
            float scale = arg.GetFloat(2, -1f);

            BasePlayer target = ResolveTarget(arg.Player(), targetName);
            if (target == null)
            {
                arg.ReplyWith("Player not found: " + targetName);
                return;
            }

            if (!settings.Species.TryGetValue(speciesKey, out SpeciesConfig spec))
            {
                arg.ReplyWith("Unknown species. Valid: " + string.Join(", ", settings.Species.Keys));
                return;
            }

            if (scale <= 0f)
            {
                scale = spec.Scale;
            }

            Vector3 forward = target.eyes.HeadForward();
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            forward.Normalize();

            Vector3 pos = SnapToGround(target.transform.position + forward * 8f);
            Quaternion rot = Quaternion.LookRotation(-forward, Vector3.up);

            if (SpawnBeastInstance(speciesKey, spec, pos, rot, scale, settings.Combat.LeashSmallMonument, null, true, out ActiveBeast beast, out string err))
            {
                arg.ReplyWith(string.Format(CultureInfo.InvariantCulture,
                    "Spawned test beast {0} ({1}) x{2:F2} netId={3}",
                    speciesKey, spec.NameZh, scale, beast.NetId));
            }
            else
            {
                arg.ReplyWith("Spawn failed: " + err);
            }
        }

        [ConsoleCommand("mbeast.clear")]
        private void CmdConsoleClear(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !IsAllowed(arg.Player()))
            {
                arg.ReplyWith("No permission.");
                return;
            }

            int cleared = ClearAdHocBeasts();
            arg.ReplyWith("Cleared " + cleared + " ad-hoc test beasts.");
        }

        [ChatCommand("mbeast")]
        private void CmdChat(BasePlayer player, string command, string[] args)
        {
            if (!IsAllowed(player))
            {
                string code = GetLangCode(player);
                SendReply(player, code == "zh"
                    ? "无权使用该管理指令。"
                    : (code == "ru"
                        ? "У вас нет прав на использование этой команды."
                        : "You do not have permission to use this command."));
                return;
            }

            if (args == null || args.Length == 0 || args[0].Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                int liveMon = 0;
                for (int i = 0; i < monumentSlots.Count; i++)
                {
                    if (monumentSlots[i].LiveBeast != null) liveMon++;
                }

                SendReply(player, string.Format(CultureInfo.InvariantCulture,
                    "MonumentBeasts v{0}：据点位 {1} 个（当前存活 {2}，临时测试 {3}）。指令：/mbeast spawn <物种> [倍数] | /mbeast clear | /mbeast respawn",
                    Version, monumentSlots.Count, liveMon, beastList.Count - liveMon));
                return;
            }

            string sub = args[0].ToLowerInvariant();
            if (sub == "clear")
            {
                SendReply(player, "已清理 " + ClearAdHocBeasts() + " 只临时测试异兽。");
                return;
            }

            if (sub == "respawn")
            {
                int spawned = 0;
                for (int i = 0; i < monumentSlots.Count; i++)
                {
                    if (monumentSlots[i].LiveBeast == null && SpawnBeastForSlot(monumentSlots[i]))
                    {
                        spawned++;
                    }
                }
                SendReply(player, "已补刷 " + spawned + " 只纪念碑异兽。");
                return;
            }

            if (sub == "spawn" && args.Length >= 2 && settings.Species.TryGetValue(args[1], out SpeciesConfig spec))
            {
                float scale = spec.Scale;
                if (args.Length >= 3 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) && parsed > 0.2f)
                {
                    scale = parsed;
                }

                Vector3 forward = player.eyes.HeadForward();
                forward.y = 0f;
                if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
                forward.Normalize();

                Vector3 pos = SnapToGround(player.transform.position + forward * 8f);
                if (SpawnBeastInstance(args[1], spec, pos, Quaternion.LookRotation(-forward, Vector3.up), scale, settings.Combat.LeashSmallMonument, null, true, out _, out string err))
                {
                    SendReply(player, string.Format(CultureInfo.InvariantCulture,
                        "已刷出测试异兽「{0}」({1:F2}x, {2:0} HP)。", spec.NameZh, scale, spec.MaxHealth));
                }
                else
                {
                    SendReply(player, "刷出失败: " + err);
                }
                return;
            }

            SendReply(player, "可选物种: " + string.Join(", ", settings.Species.Keys));
        }

        private int ClearAdHocBeasts()
        {
            int count = 0;
            for (int i = beastList.Count - 1; i >= 0; i--)
            {
                ActiveBeast b = beastList[i];
                if (!b.IsAdHoc)
                {
                    continue;
                }

                if (b.Entity != null && !b.Entity.IsDestroyed)
                {
                    b.Entity.Kill();
                }
                else
                {
                    RemoveBeastTracking(b, scheduleRespawn: false);
                }
                count++;
            }
            return count;
        }

        private void KillAllActiveBeasts()
        {
            for (int i = beastList.Count - 1; i >= 0; i--)
            {
                ActiveBeast b = beastList[i];
                if (b.Entity != null && !b.Entity.IsDestroyed)
                {
                    b.Entity.Kill();
                }
            }

            beastList.Clear();
            beastsByNetId.Clear();
            for (int i = 0; i < monumentSlots.Count; i++)
            {
                monumentSlots[i].LiveBeast = null;
            }
        }

        #endregion

        #region Helpers

        private void PruneExpiredEntries(Dictionary<ulong, float> dict, float now)
        {
            if (dict.Count == 0)
            {
                return;
            }

            idBuffer.Clear();
            foreach (var kv in dict)
            {
                if (kv.Value < now)
                {
                    idBuffer.Add(kv.Key);
                }
            }

            for (int i = 0; i < idBuffer.Count; i++)
            {
                dict.Remove(idBuffer[i]);
            }
        }

        private void SendThrottledNotice(BasePlayer player, string zh, string en, string ru)
        {
            if (player == null || !player.IsConnected)
            {
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (playerNoticeCooldown.TryGetValue(player.userID, out float until) && now < until)
            {
                return;
            }

            playerNoticeCooldown[player.userID] = now + settings.AntiCheese.NoticeCooldownSeconds;
            string code = GetLangCode(player);
            SendReply(player, code == "zh" ? zh : (code == "ru" ? ru : en));
        }

        private string GetLangCode(BasePlayer player)
        {
            if (player == null)
            {
                return "en";
            }

            string l = lang.GetLanguage(player.UserIDString);
            if (!string.IsNullOrEmpty(l))
            {
                if (l.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh";
                if (l.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            }
            return "en";
        }

        private string GetLocalizedName(BasePlayer player, SpeciesConfig spec)
        {
            string code = GetLangCode(player);
            if (code == "zh") return !string.IsNullOrEmpty(spec.NameZh) ? spec.NameZh : spec.NameEn;
            if (code == "ru") return !string.IsNullOrEmpty(spec.NameRu) ? spec.NameRu : spec.NameEn;
            return !string.IsNullOrEmpty(spec.NameEn) ? spec.NameEn : spec.NameZh;
        }

        private static Vector3 SnapToGround(Vector3 pos)
        {
            if (Physics.Raycast(pos + Vector3.up * 5f, Vector3.down, out RaycastHit hit, 16f,
                LayerMask.GetMask("Terrain", "World", "Construction", "Default")))
            {
                return hit.point;
            }

            pos.y = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(pos) : pos.y;
            return pos;
        }

        private static BasePlayer ResolveTarget(BasePlayer caller, string nameOrId)
        {
            if (string.IsNullOrWhiteSpace(nameOrId))
            {
                return caller;
            }

            if (ulong.TryParse(nameOrId, out ulong steamId))
            {
                BasePlayer exact = BasePlayer.FindByID(steamId);
                if (exact != null) return exact;
            }

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null) continue;
                if (string.Equals(p.displayName, nameOrId, StringComparison.OrdinalIgnoreCase) ||
                    p.displayName.IndexOf(nameOrId, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return p;
                }
            }
            return null;
        }

        private bool IsAllowed(BasePlayer player)
        {
            return player != null && (player.IsAdmin || permission.UserHasPermission(player.UserIDString, AdminPerm));
        }

        #endregion
    }
}
