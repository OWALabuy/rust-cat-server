using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("TankChallenge", "OWALabuy", "2.0.0")]
    [Description("Four-tier smoke-summoned PVE Bradley tank challenges powered by EventCore.")]
    public sealed class TankChallenge : RustPlugin
    {
        private const string EventTag = "TankChallenge";
        private const string SignalShortname = "supply.signal";
        private const string PlanePrefab = "assets/prefabs/npc/cargo plane/cargo_plane.prefab";
        private const string TankPrefab = "assets/prefabs/npc/m2bradley/bradleyapc.prefab";
        private const string CratePrefab = "assets/prefabs/npc/m2bradley/bradley_crate.prefab";
        private const string NormalScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_bradley.prefab";
        private const string HeavyScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_bradley_heavy.prefab";
        private static readonly string[] TierOrder = { "easy", "medium", "hard", "elite" };

        // Cached reflection fields (used only once at CargoPlane spawn and for BradleyAPC.mainGunTarget).
        private const BindingFlags InstanceFieldFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo PlaneDroppedField = typeof(CargoPlane).GetField("dropped", InstanceFieldFlags);
        private static readonly FieldInfo PlaneStartField = typeof(CargoPlane).GetField("startPos", InstanceFieldFlags);
        private static readonly FieldInfo PlaneEndField = typeof(CargoPlane).GetField("endPos", InstanceFieldFlags);
        private static readonly FieldInfo PlaneDurationField = typeof(CargoPlane).GetField("secondsToTake", InstanceFieldFlags);
        private static readonly FieldInfo PlaneTakenField = typeof(CargoPlane).GetField("secondsTaken", InstanceFieldFlags);
        private static readonly FieldInfo MainGunTargetField = typeof(BradleyAPC).GetField("mainGunTarget", InstanceFieldFlags);

        [PluginReference]
        private Plugin EventCore;

        [PluginReference]
        private Plugin OilRigWaves;

        [PluginReference]
        private Plugin ZaoPills;

        [PluginReference]
        private Plugin CatExperience;

        private PluginConfig settings;
        private StoreData data;
        private Timer battleTimer;
        private Timer saveTimer;
        private bool ready;
        private bool dirty;
        private bool dataLoadFailed;

        private readonly Dictionary<ulong, string> skinToTier = new Dictionary<ulong, string>();
        private readonly Dictionary<string, Battle> battles = new Dictionary<string, Battle>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, Battle> ownerToBattle = new Dictionary<ulong, Battle>();
        private readonly Dictionary<ulong, Battle> tankToBattle = new Dictionary<ulong, Battle>();
        private readonly Dictionary<ulong, Battle> npcToBattle = new Dictionary<ulong, Battle>();
        private readonly Dictionary<ulong, Battle> auxEntityToBattle = new Dictionary<ulong, Battle>();
        private readonly Dictionary<ulong, HashSet<ulong>> npcLoadoutUids = new Dictionary<ulong, HashSet<ulong>>();
        private readonly Dictionary<ulong, Battle> openCatalystCrates = new Dictionary<ulong, Battle>();
        private readonly HashSet<ulong> queuedSignals = new HashSet<ulong>();

        private Battle settlingBattle;
        private Battle convertingCorpseBattle;

        #region Config & Data Models

        private sealed class TierConfig
        {
            public string Name = string.Empty;
            public ulong Skin;
            public float TankHealth = 1000f;
            public int NormalScientists = 6;
            public int HeavyScientists = 2;
        }

        private sealed class PluginConfig
        {
            [JsonProperty("Allow player tank signals")]
            public bool Enabled;

            [JsonProperty("Maximum simultaneous challenges")]
            public int MaxActive = 4;

            [JsonProperty("Cooldown seconds per player per tier")]
            public int CooldownSeconds = 900;

            [JsonProperty("Challenge lifetime seconds")]
            public int LifetimeSeconds = 3600;

            [JsonProperty("Seconds without team in area")]
            public int AbsenceSeconds = 300;

            [JsonProperty("Tank crates per difficulty", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, int> CrateCounts = DefaultCrateCounts();

            [JsonProperty("Arena radius in meters")]
            public float ArenaRadius = 100f;

            [JsonProperty("Minimum spacing between challenges in meters")]
            public float MinChallengeSpacing = 200f;

            [JsonProperty("Loot protection seconds")]
            public float LootProtectSeconds = 1800f;

            [JsonProperty("Plane drop delay seconds")]
            public float PlaneDropDelaySeconds = 20f;

            [JsonProperty("Descent timeout seconds")]
            public float DescentTimeoutSeconds = 180f;

            [JsonProperty("Stuck timeout seconds")]
            public float StuckTimeoutSeconds = 45f;

            [JsonProperty("Tiers", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, TierConfig> Tiers = DefaultTiers();
        }

        private sealed class ActiveRefundRecord
        {
            public ulong Owner;
            public string TierKey = string.Empty;
            public long CooldownStamp;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<ulong, Dictionary<string, long>> Cooldowns = new Dictionary<ulong, Dictionary<string, long>>();
            public Dictionary<ulong, List<string>> PendingRefunds = new Dictionary<ulong, List<string>>();
            public Dictionary<string, ActiveRefundRecord> ActiveRefunds = new Dictionary<string, ActiveRefundRecord>(StringComparer.Ordinal);
        }

        private sealed class Battle
        {
            public string Id;
            public ulong Owner;
            public string TierKey;
            public TierConfig Tier;
            public int CrateCount;
            public bool IsTest;
            public string Phase; // delivery | descending | tank | settling | scientists
            public Vector3 Center;
            public Vector3 Landing;
            public Vector3 DeathPos;
            public List<Vector3> PatrolWaypoints;
            public int PatrolIndex;
            public HashSet<ulong> Looters;
            public readonly HashSet<ulong> XpParticipants = new HashSet<ulong>();
            public long StartedUnix;
            public long CooldownStamp;
            public float PhaseStartedAt;
            public float LastTeamSeenAt;
            public float LastProgressAt;
            public Vector3 LastProgressPos;
            public float GroundedSeconds;
            public float NextObstacleCheckAt;
            public float ReverseUntil;
            public float ReverseTurnDir = 1f;
            public float LastRecoveryAt;
            public CargoPlane Plane;
            public BradleyAPC Tank;
            public WheelCollider[] Wheels;
            public RigidbodyConstraints GroundConstraints;
            public readonly List<ScientistNPC> Scientists = new List<ScientistNPC>();
            public readonly List<LootContainer> PendingCrates = new List<LootContainer>();
            public readonly List<HelicopterDebris> PendingDebris = new List<HelicopterDebris>();
            public Timer DropTimer;
            public bool Ended;
        }

        private static Dictionary<string, int> DefaultCrateCounts()
        {
            return new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["easy"] = 4,
                ["medium"] = 7,
                ["hard"] = 10,
                ["elite"] = 13
            };
        }

        private static Dictionary<string, TierConfig> DefaultTiers()
        {
            return new Dictionary<string, TierConfig>(StringComparer.Ordinal)
            {
                ["easy"] = new TierConfig { Name = "Easy", Skin = 78802410201UL, TankHealth = 1000f, NormalScientists = 6, HeavyScientists = 2 },
                ["medium"] = new TierConfig { Name = "Medium", Skin = 78802410202UL, TankHealth = 2000f, NormalScientists = 7, HeavyScientists = 3 },
                ["hard"] = new TierConfig { Name = "Hard", Skin = 78802410203UL, TankHealth = 3000f, NormalScientists = 8, HeavyScientists = 4 },
                ["elite"] = new TierConfig { Name = "Elite", Skin = 78802410204UL, TankHealth = 4000f, NormalScientists = 10, HeavyScientists = 6 }
            };
        }

        protected override void LoadDefaultConfig()
        {
            settings = new PluginConfig { Enabled = false };
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<PluginConfig>() ?? new PluginConfig { Enabled = false };
            }
            catch (Exception ex)
            {
                PrintError("Failed to read TankChallenge config; plugin disabled: " + ex.Message);
                settings = new PluginConfig { Enabled = false };
            }

            NormalizeConfig(settings);
            skinToTier.Clear();
            foreach (string key in TierOrder)
            {
                TierConfig tier = settings.Tiers[key];
                if (tier.Skin != 0) skinToTier[tier.Skin] = key;
            }
        }

        private static void NormalizeConfig(PluginConfig cfg)
        {
            cfg.MaxActive = Mathf.Clamp(cfg.MaxActive, 1, 16);
            cfg.CooldownSeconds = Math.Max(1, cfg.CooldownSeconds);
            cfg.LifetimeSeconds = Math.Max(60, cfg.LifetimeSeconds);
            cfg.AbsenceSeconds = Math.Max(30, cfg.AbsenceSeconds);
            if (cfg.ArenaRadius < 40f || float.IsNaN(cfg.ArenaRadius)) cfg.ArenaRadius = 100f;
            if (cfg.MinChallengeSpacing < 80f || float.IsNaN(cfg.MinChallengeSpacing)) cfg.MinChallengeSpacing = 200f;
            if (cfg.LootProtectSeconds <= 0f || float.IsNaN(cfg.LootProtectSeconds)) cfg.LootProtectSeconds = 1800f;
            if (cfg.PlaneDropDelaySeconds < 5f || float.IsNaN(cfg.PlaneDropDelaySeconds)) cfg.PlaneDropDelaySeconds = 20f;
            if (cfg.DescentTimeoutSeconds < 30f || float.IsNaN(cfg.DescentTimeoutSeconds)) cfg.DescentTimeoutSeconds = 180f;
            if (cfg.StuckTimeoutSeconds < 15f || float.IsNaN(cfg.StuckTimeoutSeconds)) cfg.StuckTimeoutSeconds = 45f;

            Dictionary<string, int> defCrates = DefaultCrateCounts();
            if (cfg.CrateCounts == null) cfg.CrateCounts = defCrates;
            foreach (string key in TierOrder)
            {
                if (!cfg.CrateCounts.TryGetValue(key, out int count) || count < 1 || count > 64)
                {
                    cfg.CrateCounts[key] = defCrates[key];
                }
            }

            Dictionary<string, TierConfig> defTiers = DefaultTiers();
            if (cfg.Tiers == null) cfg.Tiers = defTiers;
            foreach (string key in TierOrder)
            {
                if (!cfg.Tiers.TryGetValue(key, out TierConfig tier) || tier == null)
                {
                    cfg.Tiers[key] = defTiers[key];
                    continue;
                }
                if (string.IsNullOrWhiteSpace(tier.Name)) tier.Name = defTiers[key].Name;
                if (tier.Skin == 0) tier.Skin = defTiers[key].Skin;
                if (tier.TankHealth < 100f) tier.TankHealth = defTiers[key].TankHealth;
                if (tier.NormalScientists < 0) tier.NormalScientists = defTiers[key].NormalScientists;
                if (tier.HeavyScientists < 0) tier.HeavyScientists = defTiers[key].HeavyScientists;
            }
        }

        #endregion

        #region Lifecycle & Persistence

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Tier.easy"] = "Easy",
                ["Tier.medium"] = "Medium",
                ["Tier.hard"] = "Hard",
                ["Tier.elite"] = "Elite",
                ["SignalBanner"] = "Bradley Signal - {0}",
                ["PendingLogin"] = "You have {0} refunded Bradley signal(s) waiting. Run /tank refund.",
                ["NoActive"] = "No active Bradley challenge to leave.",
                ["StatusReady"] = "ready",
                ["StatusCooldown"] = "{0} min CD",
                ["StatusSep"] = ", ",
                ["StatusPending"] = " | Pending refunds: {0} (/tank refund)",
                ["StatusLine"] = "Bradley ({0}/{1} active) | {2} | /tank leave to tap out{3}",
                ["SummonRejected"] = "Couldn't drop Bradley (signal returned): {0}.",
                ["ErrClosed"] = "event is currently closed",
                ["ErrPlayerState"] = "must be alive and ready",
                ["ErrSafeZone"] = "cannot summon in a safe zone",
                ["ErrAlreadyActive"] = "you already have an active Bradley fight",
                ["ErrServerCap"] = "server Bradley cap reached ({0})",
                ["ErrCooldown"] = "tier on cooldown (~{0} min left)",
                ["ErrTooClose"] = "too close to another Bradley fight (need {0}m spacing)",
                ["ErrTerrain"] = "ground too rough for an airdrop — move to flat terrain",
                ["PlaneFailed"] = "Transport plane failed to spawn. Signal returned.",
                ["PlaneInbound"] = "<color=#F28C52>[Ministry of Peace]</color> {0} cargo plane inbound—Bradley drops in ~{1}s ({2} crates).",
                ["TankLanded"] = "<color=#F28C52>[Ministry of Peace]</color> {0} Bradley has landed. Live-fire pacification begins.",
                ["TankDestroyed"] = "<color=#F28C52>[Ministry of Peace]</color> Bradley reduced to peaceful scrap! Crates unlocked—{0} surviving guards closing in.",
                ["RefundNote"] = " (signal returned, cooldown cleared)",
                ["BattleEnded"] = "<color=#F28C52>[Ministry of Peace]</color> {0} Bradley exercise closed: {1}{2}.",
                ["EndWipe"] = "map wipe",
                ["EndReload"] = "server reload",
                ["EndLeave"] = "voluntary surrender",
                ["EndAdmin"] = "cleared by staff",
                ["EndSpawnFailed"] = "Bradley failed to spawn",
                ["EndTimeout"] = "1-hour limit reached",
                ["EndAbandoned"] = "team left the zone for 5 min",
                ["EndDropTimeout"] = "airdrop timed out",
                ["EndDropLost"] = "Bradley lost during airdrop",
                ["EndLandingTimeout"] = "landing timed out",
                ["EndLost"] = "Bradley lost unexpectedly",
                ["EndOutOfBounds"] = "Bradley flipped or left bounds",
                ["EndStuck"] = "Bradley got stuck",
                ["EndComplete"] = "all enemies cleared",
                ["EndNoGuards"] = "Bradley destroyed (no guard reinforcements)",
                ["RefundNone"] = "No refunded Bradley signals waiting.",
                ["RefundBagFull"] = "Inventory full. Free a slot, then run /tank refund.",
                ["RefundPartial"] = "Claimed {0} signal(s); {1} still stored (inventory full).",
                ["RefundAll"] = "Claimed all {0} refunded Bradley signal(s)."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Tier.easy"] = "简单",
                ["Tier.medium"] = "中等",
                ["Tier.hard"] = "困难",
                ["Tier.elite"] = "精英",
                ["SignalBanner"] = "坦克烟 - {0}",
                ["PendingLogin"] = "你有 {0} 枚退还的坦克烟待领，输 /tank refund 领取。",
                ["NoActive"] = "你当前没有进行中的坦克挑战。",
                ["StatusReady"] = "可叫",
                ["StatusCooldown"] = "冷却 {0} 分",
                ["StatusSep"] = "，",
                ["StatusPending"] = " | 待领退烟：{0} 枚（/tank refund）",
                ["StatusLine"] = "坦克挑战（{0}/{1} 进行中）| {2} | /tank leave 认栽{3}",
                ["SummonRejected"] = "无法空投坦克，烟已退回：{0}。",
                ["ErrClosed"] = "活动暂未开放",
                ["ErrPlayerState"] = "当前状态无法召唤",
                ["ErrSafeZone"] = "不能在安全区召唤",
                ["ErrAlreadyActive"] = "你已经有一场坦克在进行中",
                ["ErrServerCap"] = "全服坦克已达上限（{0} 场）",
                ["ErrCooldown"] = "该档位冷却中（剩约 {0} 分钟）",
                ["ErrTooClose"] = "离别人家坦克太近了（至少间隔 {0} 米）",
                ["ErrTerrain"] = "这儿地形太坑，换块平地再扔",
                ["PlaneFailed"] = "运输机生成失败，烟已退回。",
                ["PlaneInbound"] = "<color=#F28C52>[和平部]</color> {0} 重装标靶专机已起飞，约 {1} 秒后空投坦克至附近平地，击毁配发 {2} 箱。",
                ["TankLanded"] = "<color=#F28C52>[和平部]</color> {0} 演习坦克已着陆，实弹维和特训即刻开始。",
                ["TankDestroyed"] = "<color=#F28C52>[和平部]</color> 目标坦克已化为和平废铁！配给箱即时解锁，{0} 名残余守军正在反扑。",
                ["RefundNote"] = "（烟已退回，冷却已清）",
                ["BattleEnded"] = "<color=#F28C52>[和平部]</color> {0} 坦克特训归档：{1}{2}。",
                ["EndWipe"] = "新档重置",
                ["EndReload"] = "插件重载",
                ["EndLeave"] = "主动认栽",
                ["EndAdmin"] = "管理员清理",
                ["EndSpawnFailed"] = "坦克生成失败",
                ["EndTimeout"] = "超时 1 小时",
                ["EndAbandoned"] = "全队离场超 5 分钟",
                ["EndDropTimeout"] = "空投超时",
                ["EndDropLost"] = "空投阶段异常消失",
                ["EndLandingTimeout"] = "着陆超时",
                ["EndLost"] = "坦克异常消失",
                ["EndOutOfBounds"] = "坦克越界或翻车",
                ["EndStuck"] = "坦克卡死",
                ["EndComplete"] = "全员清场",
                ["EndNoGuards"] = "坦克已毁，无增援",
                ["RefundNone"] = "没有待领的退还坦克烟。",
                ["RefundBagFull"] = "背包满了，腾出空位后再输 /tank refund。",
                ["RefundPartial"] = "已领 {0} 枚退还坦克烟，还有 {1} 枚因包满暂存。",
                ["RefundAll"] = "已领回全部 {0} 枚退还坦克烟。"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Tier.easy"] = "Лёгкий",
                ["Tier.medium"] = "Средний",
                ["Tier.hard"] = "Сложный",
                ["Tier.elite"] = "Элитный",
                ["SignalBanner"] = "Сигнал Брэдли [{0}]",
                ["PendingLogin"] = "Сигналов Брэдли к возврату: {0}. Для получения введите /tank refund.",
                ["NoActive"] = "У вас сейчас нет боя с Брэдли.",
                ["StatusReady"] = "без КД",
                ["StatusCooldown"] = "КД {0} мин",
                ["StatusSep"] = ", ",
                ["StatusPending"] = " | Сигналов к возврату: {0} (/tank refund)",
                ["StatusLine"] = "Брэдли (боёв: {0}/{1}) | {2} | /tank leave — признать поражение без возврата сигнала{3}",
                ["SummonRejected"] = "Брэдли не вызван: {0}. Возврат сигнала оформлен. Если сигнала нет в инвентаре, введите /tank refund.",
                ["ErrClosed"] = "учения временно приостановлены",
                ["ErrPlayerState"] = "сначала проснитесь или возродитесь",
                ["ErrSafeZone"] = "выйдите из безопасной зоны",
                ["ErrAlreadyActive"] = "у вас уже идёт бой с Брэдли",
                ["ErrServerCap"] = "достигнут лимит Брэдли на сервере ({0})",
                ["ErrCooldown"] = "повторите вызов на этом уровне примерно через {0} мин",
                ["ErrTooClose"] = "слишком близко к другому бою с Брэдли (нужно минимум {0} м)",
                ["ErrTerrain"] = "здесь некуда сбросить Брэдли — найдите ровную площадку",
                ["PlaneFailed"] = "Транспортный самолёт не вылетел. Возврат сигнала оформлен. Если сигнала нет в инвентаре, введите /tank refund.",
                ["PlaneInbound"] = "<color=#F28C52>[Министерство мира]</color> Борт с учебной мишенью в пути! Брэдли [{0}] сбросят поблизости примерно через {1} с. За уничтожение положено ящиков: {2}.",
                ["TankLanded"] = "<color=#F28C52>[Министерство мира]</color> Брэдли [{0}] приземлился. Миротворческие учения с боевой стрельбой начинаются.",
                ["TankDestroyed"] = "<color=#F28C52>[Министерство мира]</color> Брэдли умиротворён до состояния металлолома! Ящики разблокированы. Охрана контратакует. Численность — {0}.",
                ["RefundNote"] = " (КД сброшен. Если сигнала нет в инвентаре, введите /tank refund)",
                ["BattleEnded"] = "<color=#F28C52>[Министерство мира]</color> Отчёт об учениях с Брэдли [{0}] сдан в архив: {1}{2}.",
                ["EndWipe"] = "вайп карты",
                ["EndReload"] = "перезапуск события",
                ["EndLeave"] = "поражение признано добровольно",
                ["EndAdmin"] = "учения прекращены администрацией",
                ["EndSpawnFailed"] = "не удалось создать Брэдли",
                ["EndTimeout"] = "истёк отведённый на бой час",
                ["EndAbandoned"] = "вся команда находилась вне зоны боя более 5 мин",
                ["EndDropTimeout"] = "превышено время сброса",
                ["EndDropLost"] = "Брэдли потерян во время сброса",
                ["EndLandingTimeout"] = "превышено время приземления",
                ["EndLost"] = "Брэдли неожиданно исчез",
                ["EndOutOfBounds"] = "Брэдли перевернулся или покинул зону",
                ["EndStuck"] = "Брэдли застрял",
                ["EndComplete"] = "все враги уничтожены",
                ["EndNoGuards"] = "Брэдли уничтожен, подкрепление не прибыло",
                ["RefundNone"] = "Нет сигналов Брэдли к возврату.",
                ["RefundBagFull"] = "Инвентарь полон. Освободите слот и введите /tank refund.",
                ["RefundPartial"] = "Получено сигналов: {0}. В запасе: {1}. Освободите место и снова введите /tank refund.",
                ["RefundAll"] = "Все сигналы Брэдли возвращены. Получено: {0}."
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

        private string TierLabel(BasePlayer player, string tierKey) => Msg(player, "Tier." + tierKey);

        private bool activeHooksSubscribed = true;

        private static readonly string[] ActiveHookNames =
        {
            nameof(OnBradleyApcPatrol),
            nameof(OnBradleyApcHunt),
            nameof(CanBradleyApcTarget),
            nameof(OnBradleyApcThink),
            nameof(OnEntityDeath),
            nameof(OnCorpsePopulate),
            nameof(OnEntitySpawned),
            nameof(OnFireBallSpread),
            nameof(OnNpcTarget),
            nameof(CanEntityTakeDamage),
            nameof(OnEntityTakeDamage)
        };

        private void SetActiveHooks(bool enabled)
        {
            if (activeHooksSubscribed == enabled) return;
            activeHooksSubscribed = enabled;
            for (int i = 0; i < ActiveHookNames.Length; i++)
            {
                if (enabled) Subscribe(ActiveHookNames[i]);
                else Unsubscribe(ActiveHookNames[i]);
            }
        }

        private void SyncActiveHooks()
        {
            bool needed = battles.Count > 0 || settlingBattle != null || convertingCorpseBattle != null;
            SetActiveHooks(needed);
        }

        private void OnServerInitialized()
        {
            SyncActiveHooks();
            if (!LoadStore() || dataLoadFailed)
            {
                ready = false;
                return;
            }
            RecoverCrashActiveRefunds();
            battleTimer = timer.Every(1f, TickBattles);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
            SaveStore(false);
        }

        private void OnNewSave(string filename)
        {
            if (dataLoadFailed) return;
            foreach (Battle b in new List<Battle>(battles.Values))
            {
                EndBattle(b, false, "EndWipe");
            }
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
            ready = false;
            battleTimer?.Destroy();
            battleTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                foreach (Battle b in new List<Battle>(battles.Values))
                {
                    if (b == null) continue;
                    bool refundable = !b.IsTest && (b.Phase == "delivery" || b.Phase == "descending" || b.Phase == "tank");
                    try
                    {
                        EndBattle(b, refundable, "EndReload");
                    }
                    catch (Exception ex)
                    {
                        PrintWarning("TankChallenge unload EndBattle warning: " + ex.Message);
                        if (!dataLoadFailed && data != null)
                        {
                            data.ActiveRefunds?.Remove(b.Id);
                            if (refundable)
                            {
                                QueuePendingRefund(b.Owner, b.TierKey);
                            }
                        }
                    }
                }

                try
                {
                    EventCore?.Call("CleanupEvent", EventTag, false);
                }
                catch (Exception ex)
                {
                    PrintWarning("TankChallenge EventCore cleanup warning: " + ex.Message);
                }
            }
            finally
            {
                battles.Clear();
                ownerToBattle.Clear();
                tankToBattle.Clear();
                npcToBattle.Clear();
                auxEntityToBattle.Clear();
                npcLoadoutUids.Clear();
                openCatalystCrates.Clear();
                queuedSignals.Clear();
                settlingBattle = null;
                convertingCorpseBattle = null;

                SaveStore(false);
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc || dataLoadFailed || data == null) return;
            if (data.PendingRefunds.TryGetValue(player.userID, out List<string> pending) && pending.Count > 0)
            {
                timer.Once(3f, () =>
                {
                    if (player != null && player.IsConnected)
                    {
                        SendReply(player, Msg(player, "PendingLogin", pending.Count));
                    }
                });
            }
        }

        private bool LoadStore()
        {
            dataLoadFailed = false;
            string wipeId = SaveRestore.WipeId ?? string.Empty;

            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                StoreData loaded;
                try
                {
                    loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                }
                catch (Exception ex)
                {
                    dataLoadFailed = true;
                    ready = false;
                    PrintError("Failed to read existing TankChallenge data (write-lock active, plugin disabled): " + ex.Message);
                    return false;
                }

                if (loaded == null)
                {
                    dataLoadFailed = true;
                    ready = false;
                    PrintError("Existing TankChallenge data deserialized to null (write-lock active, plugin disabled).");
                    return false;
                }

                bool sameWipe = !string.IsNullOrEmpty(wipeId)
                    && loaded.WipeId == wipeId
                    && loaded.Seed == World.Seed
                    && loaded.WorldSize == World.Size;

                data = sameWipe ? loaded : CreateFreshStore();
                if (!sameWipe) dirty = true;
            }
            else
            {
                data = CreateFreshStore();
                dirty = true;
            }

            if (data.Cooldowns == null) data.Cooldowns = new Dictionary<ulong, Dictionary<string, long>>();
            if (data.PendingRefunds == null) data.PendingRefunds = new Dictionary<ulong, List<string>>();
            if (data.ActiveRefunds == null) data.ActiveRefunds = new Dictionary<string, ActiveRefundRecord>(StringComparer.Ordinal);

            PruneExpiredCooldowns();
            return true;
        }

        private void RecoverCrashActiveRefunds()
        {
            if (dataLoadFailed || data?.ActiveRefunds == null || data.ActiveRefunds.Count == 0) return;

            int recovered = 0;
            foreach (KeyValuePair<string, ActiveRefundRecord> entry in data.ActiveRefunds)
            {
                ActiveRefundRecord rec = entry.Value;
                if (rec == null || rec.Owner == 0UL || string.IsNullOrEmpty(rec.TierKey)) continue;
                if (!settings.Tiers.ContainsKey(rec.TierKey)) continue;

                if (rec.CooldownStamp > 0L && GetCooldownUntil(rec.Owner, rec.TierKey) == rec.CooldownStamp)
                {
                    SetCooldownUntil(rec.Owner, rec.TierKey, 0L);
                }
                QueuePendingRefund(rec.Owner, rec.TierKey);
                recovered++;
            }

            data.ActiveRefunds.Clear();
            dirty = true;
            if (recovered > 0)
            {
                Puts($"Recovered {recovered} active tank signal(s) into PendingRefunds after unclean shutdown.");
            }
        }

        private static StoreData CreateFreshStore()
        {
            return new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size
            };
        }

        private void SaveStore(bool force)
        {
            if (dataLoadFailed || data == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save TankChallenge data: " + ex.Message);
            }
        }

        #endregion

        #region Public Cross-Plugin API (Preserved Contracts)

        [HookMethod("IsRewardReady")]
        public bool IsRewardReady()
        {
            return ready && settings != null && settings.Enabled && EventCore != null && EventCore.IsLoaded;
        }

        private static string TierEnglishName(string tierKey)
        {
            switch (tierKey)
            {
                case "easy": return "Easy";
                case "medium": return "Medium";
                case "hard": return "Hard";
                case "elite": return "Elite";
                default: return tierKey ?? string.Empty;
            }
        }

        [HookMethod("CreateSignal")]
        public Item CreateSignal(string tierKey)
        {
            if (string.IsNullOrEmpty(tierKey) || settings?.Tiers == null) return null;
            if (!settings.Tiers.TryGetValue(tierKey, out TierConfig tier) || tier == null || tier.Skin == 0) return null;

            Item item = ItemManager.CreateByName(SignalShortname, 1, tier.Skin);
            if (item == null) return null;
            item.name = "Bradley Signal - " + TierEnglishName(tierKey);
            item.MarkDirty();
            return item;
        }

        [HookMethod("CanShopBuy")]
        private bool CanShopBuy(string shortname, ulong skinId)
        {
            return shortname == SignalShortname && skinId != 0 && skinToTier.ContainsKey(skinId);
        }

        [HookMethod("CreateShopItem")]
        private Item CreateShopItem(string shortname, ulong skinId)
        {
            if (shortname != SignalShortname || skinId == 0 || !skinToTier.TryGetValue(skinId, out string tierKey))
            {
                return null;
            }
            return CreateSignal(tierKey);
        }

        [HookMethod("IsShopItem")]
        private bool IsShopItem(Item item, string shortname, ulong skinId)
        {
            return item != null
                && item.IsValid()
                && shortname == SignalShortname
                && item.info?.shortname == shortname
                && skinId != 0
                && item.skin == skinId
                && item.blueprintTarget == 0
                && item.instanceData == null
                && skinToTier.ContainsKey(skinId);
        }

        [HookMethod("GetShopDisplayName")]
        private string GetShopDisplayName(string shortname, ulong skinId, string userId)
        {
            if (shortname != SignalShortname || skinId == 0 || !skinToTier.TryGetValue(skinId, out string tierKey))
            {
                return null;
            }

            string code = lang.GetLanguage(userId) ?? "en";
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                switch (tierKey)
                {
                    case "easy": return "坦克烟 - 简单";
                    case "medium": return "坦克烟 - 中等";
                    case "hard": return "坦克烟 - 困难";
                    case "elite": return "坦克烟 - 精英";
                }
            }
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
            {
                switch (tierKey)
                {
                    case "easy": return "Сигнал Брэдли — Лёгкий";
                    case "medium": return "Сигнал Брэдли — Средний";
                    case "hard": return "Сигнал Брэдли — Сложный";
                    case "elite": return "Сигнал Брэдли — Элитный";
                }
            }
            return "Bradley Signal - " + TierEnglishName(tierKey);
        }

        [HookMethod("IsSpawningRewards")]
        public bool IsSpawningRewards()
        {
            return settlingBattle != null;
        }

        [HookMethod("OwnsEntity")]
        public bool OwnsEntity(BaseEntity entity)
        {
            if (entity?.net == null) return false;
            ulong id = entity.net.ID.Value;
            if (tankToBattle.ContainsKey(id) || npcToBattle.ContainsKey(id) || auxEntityToBattle.ContainsKey(id))
            {
                return true;
            }
            if (EventCore?.Call("GetEntityEventTag", entity) as string == EventTag) return true;

            var lootInfo = EventCore?.Call("GetLootInfo", entity) as Dictionary<string, object>;
            return lootInfo != null && lootInfo.TryGetValue("eventTag", out object tag) && tag as string == EventTag;
        }

        [HookMethod("OwnsDamage")]
        public bool OwnsDamage(HitInfo hit)
        {
            return ResolveSourceBattle(hit) != null;
        }

        [HookMethod("CatalystRewardSource")]
        public string CatalystRewardSource(LootContainer crate)
        {
            if (!ready || crate == null || crate.IsDestroyed || crate.net == null || crate.PrefabName != CratePrefab)
            {
                return null;
            }
            if (!openCatalystCrates.TryGetValue(crate.net.ID.Value, out Battle battle) || battle == null || battle.IsTest)
            {
                return null;
            }
            return battle.Id;
        }

        private bool IsChallengeSignalItem(Item item)
        {
            return item?.info != null
                && item.skin != 0
                && item.info.shortname == SignalShortname
                && skinToTier.ContainsKey(item.skin);
        }

        private object CanRecycle(Recycler recycler, Item item)
        {
            return IsChallengeSignalItem(item) ? (object)false : null;
        }

        private object CanBeRecycled(Item item, Recycler recycler)
        {
            return IsChallengeSignalItem(item) ? (object)false : null;
        }

        private object OnItemRecycle(Item item, Recycler recycler)
        {
            return IsChallengeSignalItem(item) ? (object)false : null;
        }

        private object OnItemSkinChange(int skinId, Item item, RepairBench bench, BasePlayer player)
        {
            if (IsChallengeSignalItem(item)) return false;
            if (item?.info?.shortname == SignalShortname && skinId != 0 && skinToTier.ContainsKey((ulong)skinId))
                return false;
            return null;
        }

        #endregion

        #region Commands

        [ChatCommand("tank")]
        private void CmdTank(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            string sub = args != null && args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;

            if (sub == "refund")
            {
                if (dataLoadFailed || data == null)
                {
                    SendReply(player, Msg(player, "ErrClosed"));
                    return;
                }
                ClaimPendingRefunds(player);
                return;
            }

            if (sub == "leave")
            {
                if (!ownerToBattle.TryGetValue(player.userID, out Battle active))
                {
                    SendReply(player, Msg(player, "NoActive"));
                    return;
                }
                EndBattle(active, false, "EndLeave");
                return;
            }

            long now = NowUnix();
            var parts = new List<string>(TierOrder.Length);
            foreach (string key in TierOrder)
            {
                long until = GetCooldownUntil(player.userID, key);
                string status = until > now
                    ? Msg(player, "StatusCooldown", Math.Ceiling((until - now) / 60d).ToString(CultureInfo.InvariantCulture))
                    : Msg(player, "StatusReady");
                parts.Add($"{TierLabel(player, key)}: {status}");
            }

            int pendingCount = data?.PendingRefunds != null && data.PendingRefunds.TryGetValue(player.userID, out List<string> list) ? list.Count : 0;
            string extra = pendingCount > 0 ? Msg(player, "StatusPending", pendingCount) : string.Empty;
            string sep = Msg(player, "StatusSep");
            SendReply(player, Msg(player, "StatusLine", battles.Count, settings.MaxActive, string.Join(sep, parts), extra));
        }

        [ConsoleCommand("tankchallenge.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            var lootIds = EventCore?.Call("GetLootIdsByEvent", EventTag) as List<ulong>;
            int pendingTotal = 0;
            if (data?.PendingRefunds != null)
            {
                foreach (List<string> list in data.PendingRefunds.Values) pendingTotal += list.Count;
            }

            arg.ReplyWith(
                $"ready={ready} enabled={settings?.Enabled ?? false} " +
                $"eventCore={EventCore != null && EventCore.IsLoaded} " +
                $"active={battles.Count}/{settings?.MaxActive ?? 0} " +
                $"pendingRefunds={pendingTotal} trackedLoot={lootIds?.Count ?? 0}");
        }

        [ConsoleCommand("tankchallenge.maintenance")]
        private void CmdMaintenance(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            if (arg.Args == null || arg.Args.Length == 0 || !bool.TryParse(arg.GetString(0), out bool paused))
            {
                arg.ReplyWith($"Usage: tankchallenge.maintenance true|false (currently paused={!settings.Enabled})");
                return;
            }
            settings.Enabled = !paused;
            SaveConfig();
            arg.ReplyWith($"TankChallenge maintenance paused={paused} (Enabled={settings.Enabled}). Active battles={battles.Count}.");
        }

        [ConsoleCommand("tankchallenge.give")]
        private void CmdGive(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            ulong steamId = arg.GetUInt64(0);
            string tierKey = arg.GetString(1).ToLowerInvariant();
            int count = arg.GetInt(2, 1);

            BasePlayer target = BasePlayer.FindByID(steamId);
            if (target == null || !target.IsConnected || !settings.Tiers.ContainsKey(tierKey) || count < 1 || count > 20)
            {
                arg.ReplyWith("Usage: tankchallenge.give <onlineSteamId> <easy|medium|hard|elite> <1-20>");
                return;
            }

            int given = 0;
            for (int i = 0; i < count; i++)
            {
                Item item = CreateSignal(tierKey);
                if (item == null) break;
                if (!TryGiveSignalToPlayer(target, item))
                {
                    item.Drop(target.transform.position + Vector3.up * 0.25f, Vector3.up * 0.5f);
                }
                given++;
            }
            arg.ReplyWith($"Granted {given}/{count} {tierKey} tank signals to {target.displayName}.");
        }

        [ConsoleCommand("tankchallenge.cleanup")]
        private void CmdCleanup(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            int count = battles.Count;
            foreach (Battle b in new List<Battle>(battles.Values))
            {
                bool refundable = !b.IsTest && (b.Phase == "delivery" || b.Phase == "descending" || b.Phase == "tank");
                EndBattle(b, refundable, "EndAdmin");
            }
            arg.ReplyWith($"Ended {count} active tank challenges.");
        }

        #endregion

        #region Summoning & Terrain Validation

        private void OnExplosiveThrown(BasePlayer player, BaseEntity entity)
        {
            HandleSignalEntity(player, entity);
        }

        private void OnExplosiveDropped(BasePlayer player, BaseEntity entity)
        {
            HandleSignalEntity(player, entity);
        }

        private void HandleSignalEntity(BasePlayer player, BaseEntity entity)
        {
            if (player == null || entity == null) return;
            SupplySignal signal = entity as SupplySignal;
            if (signal == null || signal.IsDestroyed || signal.net == null || !skinToTier.TryGetValue(signal.skinID, out string tierKey))
                return;

            // Cancel vanilla supply drop immediately, then validate/refund on NextTick after Rust consumes the thrown item.
            signal.CancelInvoke();
            ulong signalId = signal.net.ID.Value;
            if (!queuedSignals.Add(signalId)) return;
            Vector3 throwPos = player.transform.position;

            NextTick(() =>
            {
                queuedSignals.Remove(signalId);
                if (signal != null && !signal.IsDestroyed)
                {
                    signal.CancelInvoke();
                    signal.Kill();
                }

                string error = ValidateSummon(player, tierKey, throwPos, out Vector3 landing, out List<Vector3> patrol);
                if (error != null)
                {
                    Puts($"坦克召唤被拒绝：player={player.displayName}({player.userID}) tier={tierKey} pos={throwPos} reason={error}");
                    RefundSignalImmediateOrQueue(player.userID, tierKey);
                    SendReply(player, Msg(player, "SummonRejected", error));
                    return;
                }

                Puts($"坦克召唤已接受：player={player.displayName}({player.userID}) tier={tierKey} landing={landing} waypoints={patrol.Count}");
                StartBattle(player, tierKey, throwPos, landing, patrol, false);
            });
        }

        private string ValidateSummon(BasePlayer player, string tierKey, Vector3 center, out Vector3 landing, out List<Vector3> patrol)
        {
            landing = Vector3.zero;
            patrol = null;

            if (!ready || !settings.Enabled || EventCore == null || !EventCore.IsLoaded)
            {
                return Msg(player, "ErrClosed");
            }
            if (!player.IsConnected || player.IsDead() || player.IsSleeping() || player.IsNpc)
            {
                return Msg(player, "ErrPlayerState");
            }
            if (player.InSafeZone())
            {
                return Msg(player, "ErrSafeZone");
            }
            if (ownerToBattle.ContainsKey(player.userID))
            {
                return Msg(player, "ErrAlreadyActive");
            }
            if (battles.Count >= settings.MaxActive)
            {
                return Msg(player, "ErrServerCap", settings.MaxActive);
            }

            long until = GetCooldownUntil(player.userID, tierKey);
            long now = NowUnix();
            if (until > now)
            {
                int mins = (int)Math.Ceiling((until - now) / 60d);
                return Msg(player, "ErrCooldown", mins);
            }

            foreach (Battle other in battles.Values)
            {
                if (FlatDistance(center, other.Center) < settings.MinChallengeSpacing)
                {
                    return Msg(player, "ErrTooClose", settings.MinChallengeSpacing.ToString("0", CultureInfo.InvariantCulture));
                }
            }

            if (!FindLandingAndPatrol(center, out landing, out patrol))
            {
                return Msg(player, "ErrTerrain");
            }

            return null;
        }

        private bool FindLandingAndPatrol(Vector3 center, out Vector3 landing, out List<Vector3> patrol)
        {
            landing = Vector3.zero;
            patrol = null;

            const int angleSamples = 24;
            float[] radii = { 25f, 35f, 45f, 55f, 18f, 65f };

            for (int rIdx = 0; rIdx < radii.Length; rIdx++)
            {
                float radius = radii[rIdx];
                float startAngle = UnityEngine.Random.Range(0f, 360f);

                for (int i = 0; i < angleSamples; i++)
                {
                    float rad = (startAngle + i * (360f / angleSamples)) * Mathf.Deg2Rad;
                    Vector3 candidate = new Vector3(center.x + Mathf.Cos(rad) * radius, center.y, center.z + Mathf.Sin(rad) * radius);
                    if (!IsValidTankPoint(candidate, out Vector3 ground)) continue;

                    List<Vector3> loop = BuildPatrolLoop(center, ground);
                    if (loop != null && loop.Count >= 2)
                    {
                        landing = ground;
                        patrol = loop;
                        return true;
                    }
                }
            }

            return false;
        }

        private List<Vector3> BuildPatrolLoop(Vector3 center, Vector3 landing)
        {
            var points = new List<Vector3> { landing };
            float maxDist = settings.ArenaRadius - 10f;

            Vector3 toCenter = new Vector3(center.x - landing.x, 0f, center.z - landing.z);
            float baseAngle = toCenter.sqrMagnitude > 1f
                ? Mathf.Atan2(toCenter.z, toCenter.x)
                : 0f;

            // Sample 8 radial directions around landing at 22m and 16m so clearings of any shape work.
            float[] distances = { 24f, 16f };
            for (int dIdx = 0; dIdx < distances.Length && points.Count < 4; dIdx++)
            {
                float dist = distances[dIdx];
                for (int i = 0; i < 8 && points.Count < 4; i++)
                {
                    float angle = baseAngle + i * (Mathf.PI * 0.25f);
                    Vector3 candidate = new Vector3(
                        landing.x + Mathf.Cos(angle) * dist,
                        landing.y,
                        landing.z + Mathf.Sin(angle) * dist);
                    if (FlatDistance(candidate, center) > maxDist) continue;
                    if (!IsValidTankPoint(candidate, out Vector3 ground)) continue;

                    Vector3 prev = points[points.Count - 1];
                    if (FlatDistance(prev, ground) < 10f) continue;
                    if (!IsSegmentClear(prev, ground)) continue;

                    points.Add(ground);
                }
            }

            return points.Count >= 2 ? points : null;
        }

        private static bool IsSegmentClear(Vector3 a, Vector3 b)
        {
            float dist = FlatDistance(a, b);
            int steps = Math.Max(2, Mathf.CeilToInt(dist / 5f));
            for (int i = 1; i < steps; i++)
            {
                Vector3 p = Vector3.Lerp(a, b, i / (float)steps);
                if (!IsValidTankPoint(p, out _)) return false;
            }
            return true;
        }

        private static bool IsValidTankPoint(Vector3 pos, out Vector3 ground)
        {
            ground = pos;
            if (TerrainMeta.HeightMap == null) return false;

            float halfMap = World.Size * 0.5f - 25f;
            if (Mathf.Abs(pos.x) > halfMap || Mathf.Abs(pos.z) > halfMap) return false;

            float y = TerrainMeta.HeightMap.GetHeight(pos);
            ground = new Vector3(pos.x, y, pos.z);

            if (TerrainMeta.WaterMap != null && TerrainMeta.WaterMap.GetHeight(ground) > ground.y - 0.3f)
                return false;
            if (WaterLevel.Test(ground + Vector3.up * 0.25f, true, false))
                return false;

            Vector3 normal = TerrainMeta.HeightMap.GetNormal(ground);
            if (Vector3.Angle(normal, Vector3.up) > 25f) return false;

            // Ignore trigger colliders (monument/road/TC triggers) and align box to terrain normal so slopes don't clip.
            int blockMask = LayerMask.GetMask("Construction", "Deployed", "Tree", "World", "Vehicle World");
            Quaternion orient = Quaternion.FromToRotation(Vector3.up, normal);
            if (Physics.CheckBox(ground + normal * 2.3f, new Vector3(2.8f, 1.4f, 3.4f), orient, blockMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }
            return true;
        }

        #endregion

        #region Battle Lifecycle (Airdrop -> Descent -> Combat -> Scientists)

        private void StartBattle(BasePlayer player, string tierKey, Vector3 center, Vector3 landing, List<Vector3> patrol, bool isTest)
        {
            TierConfig tier = settings.Tiers[tierKey];
            long now = NowUnix();
            long cooldownStamp = isTest ? 0L : now + settings.CooldownSeconds;

            var battle = new Battle
            {
                Id = Guid.NewGuid().ToString("N"),
                Owner = player.userID,
                TierKey = tierKey,
                Tier = tier,
                CrateCount = settings.CrateCounts[tierKey],
                IsTest = isTest,
                Phase = "delivery",
                Center = center,
                Landing = landing,
                PatrolWaypoints = patrol,
                Looters = GetCurrentTeam(player.userID),
                StartedUnix = now,
                CooldownStamp = cooldownStamp,
                PhaseStartedAt = Time.realtimeSinceStartup,
                LastTeamSeenAt = Time.realtimeSinceStartup,
                LastProgressAt = Time.realtimeSinceStartup,
                LastProgressPos = landing
            };

            SetActiveHooks(true);
            if (!SpawnCargoPlane(battle))
            {
                SyncActiveHooks();
                if (!isTest) RefundSignalImmediateOrQueue(player.userID, tierKey);
                SendReply(player, Msg(player, "PlaneFailed"));
                return;
            }

            battles[battle.Id] = battle;
            ownerToBattle[battle.Owner] = battle;
            if (!isTest)
            {
                SetCooldownUntil(player.userID, tierKey, cooldownStamp);
                if (!dataLoadFailed && data != null)
                {
                    data.ActiveRefunds[battle.Id] = new ActiveRefundRecord
                    {
                        Owner = battle.Owner,
                        TierKey = tierKey,
                        CooldownStamp = cooldownStamp
                    };
                    dirty = true;
                    SaveStore(false);
                }
            }

            battle.DropTimer = timer.Once(settings.PlaneDropDelaySeconds, () => ReleaseTank(battle));
            SendReply(player, Msg(player, "PlaneInbound", TierLabel(player, tierKey), settings.PlaneDropDelaySeconds.ToString("0", CultureInfo.InvariantCulture), battle.CrateCount));
        }

        private bool SpawnCargoPlane(Battle battle)
        {
            Vector3 heading = new Vector3(UnityEngine.Random.Range(-1f, 1f), 0f, UnityEngine.Random.Range(-1f, 1f));
            if (heading.sqrMagnitude < 0.01f) heading = Vector3.forward;
            heading.Normalize();

            float dropY = Mathf.Max(battle.Landing.y + 120f, TerrainMeta.HeightMap.GetHeight(battle.Landing) + 80f);
            Vector3 dropPoint = new Vector3(battle.Landing.x, dropY, battle.Landing.z);
            Vector3 startPos = dropPoint - heading * 1000f;
            Vector3 endPos = dropPoint + heading * 1000f;

            CargoPlane plane = GameManager.server.CreateEntity(PlanePrefab, startPos, Quaternion.LookRotation(heading)) as CargoPlane;
            if (plane == null) return false;

            plane.enableSaving = false;
            plane.InitDropPosition(dropPoint);
            plane.Spawn();

            // CargoPlane.ServerInit -> UpdateDropPosition randomizes start/end/rotation; override all of them together.
            PlaneDroppedField?.SetValue(plane, true);
            PlaneStartField?.SetValue(plane, startPos);
            PlaneEndField?.SetValue(plane, endPos);
            PlaneDurationField?.SetValue(plane, settings.PlaneDropDelaySeconds * 2f);
            PlaneTakenField?.SetValue(plane, 0f);
            plane.transform.position = startPos;
            plane.transform.rotation = Quaternion.LookRotation(heading);
            plane.transform.hasChanged = true;
            plane.SendNetworkUpdateImmediate();

            battle.Plane = plane;
            auxEntityToBattle[plane.net.ID.Value] = battle;
            EventCore?.Call("RegisterEntity", plane, EventTag, battle.Owner, battle.Looters, battle.Id);
            return true;
        }

        private void ReleaseTank(Battle battle)
        {
            if (battle == null || battle.Ended || battle.Phase != "delivery") return;

            float dropY = battle.Plane != null && !battle.Plane.IsDestroyed
                ? battle.Plane.transform.position.y - 8f
                : battle.Landing.y + 90f;
            Vector3 spawnPos = new Vector3(battle.Landing.x, dropY, battle.Landing.z);

            BradleyAPC tank = GameManager.server.CreateEntity(TankPrefab, spawnPos, Quaternion.identity) as BradleyAPC;
            if (tank == null)
            {
                EndBattle(battle, !battle.IsTest, "EndSpawnFailed");
                return;
            }

            // Keep DoAI = true so BradleyAPC.DoSimpleAI invokes OnBradleyApcThink (which replaces native AI cleanly).
            tank.DoAI = true;
            tank.ScientistSpawnCount = 0;
            tank.ScientistSpawns = new List<BradleyAPC.ScientistSpawnGroup>();
            tank.maxCratesToSpawn = battle.CrateCount;
            tank.enableSaving = false;

            DisableTriggers(tank);
            tank.Spawn();
            tank.CancelInvoke(tank.BuildingCheck);
            tank.CancelInvoke(tank.UpdateTargetList);
            tank.CancelInvoke(tank.UpdateTargetVisibilities);
            tank.StopAllCoroutines();
            tank.targetList.Clear();
            DisableTriggers(tank);

            tank.InitializeHealth(battle.Tier.TankHealth, battle.Tier.TankHealth);
            tank.stoppingDist = 2f;

            if (tank.myRigidBody != null)
            {
                battle.GroundConstraints = tank.myRigidBody.constraints;
                tank.myRigidBody.isKinematic = false;
                tank.myRigidBody.constraints = RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezePositionZ | RigidbodyConstraints.FreezeRotation;
            }

            battle.Tank = tank;
            battle.Wheels = tank.GetComponentsInChildren<WheelCollider>();
            battle.Phase = "descending";
            battle.PhaseStartedAt = Time.realtimeSinceStartup;
            battle.GroundedSeconds = 0f;

            tankToBattle[tank.net.ID.Value] = battle;
            EventCore?.Call("RegisterEntity", tank, EventTag, battle.Owner, battle.Looters, battle.Id);
        }

        private void TickBattles()
        {
            if (battles.Count == 0) return;

            long now = NowUnix();
            float rtNow = Time.realtimeSinceStartup;

            foreach (Battle battle in new List<Battle>(battles.Values))
            {
                if (battle.Ended) continue;

                // 1. Overall 1-hour lifetime check (no refund).
                if (now - battle.StartedUnix >= settings.LifetimeSeconds)
                {
                    EndBattle(battle, false, "EndTimeout");
                    continue;
                }

                // 2. Team presence within arena radius (5-minute absence timeout, no refund).
                bool teamPresent = RefreshParticipantsAndTargets(battle);
                if (teamPresent)
                {
                    battle.LastTeamSeenAt = rtNow;
                }
                else if (rtNow - battle.LastTeamSeenAt >= settings.AbsenceSeconds)
                {
                    EndBattle(battle, false, "EndAbandoned");
                    continue;
                }

                // 3. Phase-specific health checks.
                if (battle.Phase == "delivery")
                {
                    if (rtNow - battle.PhaseStartedAt > settings.PlaneDropDelaySeconds + 40f)
                    {
                        EndBattle(battle, !battle.IsTest, "EndDropTimeout");
                    }
                    continue;
                }

                if (battle.Phase == "descending")
                {
                    if (battle.Tank == null || battle.Tank.IsDestroyed)
                    {
                        EndBattle(battle, !battle.IsTest, "EndDropLost");
                        continue;
                    }
                    if (rtNow - battle.PhaseStartedAt > settings.DescentTimeoutSeconds)
                    {
                        EndBattle(battle, !battle.IsTest, "EndLandingTimeout");
                    }
                    continue;
                }

                if (battle.Phase == "tank")
                {
                    if (battle.Tank == null || battle.Tank.IsDestroyed)
                    {
                        EndBattle(battle, !battle.IsTest, "EndLost");
                        continue;
                    }

                    Vector3 pos = battle.Tank.transform.position;
                    float tilt = Vector3.Angle(battle.Tank.transform.up, Vector3.up);
                    if (tilt > 40f || FlatDistance(pos, battle.Center) > settings.ArenaRadius + 15f)
                    {
                        EndBattle(battle, !battle.IsTest, "EndOutOfBounds");
                        continue;
                    }

                    if (FlatDistance(pos, battle.LastProgressPos) >= 2f)
                    {
                        battle.LastProgressPos = pos;
                        battle.LastProgressAt = rtNow;
                    }
                    else if (rtNow - battle.LastProgressAt > settings.StuckTimeoutSeconds)
                    {
                        EndBattle(battle, !battle.IsTest, "EndStuck");
                    }
                    continue;
                }

                if (battle.Phase == "scientists")
                {
                    int alive = 0;
                    for (int i = battle.Scientists.Count - 1; i >= 0; i--)
                    {
                        ScientistNPC npc = battle.Scientists[i];
                        if (npc == null || npc.IsDestroyed || npc.IsDead())
                        {
                            battle.Scientists.RemoveAt(i);
                            continue;
                        }
                        alive++;
                        if (FlatDistance(npc.transform.position, battle.Center) > settings.ArenaRadius - 5f)
                        {
                            npc.Brain?.Navigator?.SetDestination(battle.DeathPos, BaseNavigator.NavigationSpeed.Normal);
                        }
                    }

                    if (alive == 0)
                    {
                        if (!battle.IsTest)
                        {
                            if (battle.XpParticipants.Count == 0 && battle.Owner != 0UL)
                            {
                                battle.XpParticipants.Add(battle.Owner);
                            }
                            CatExperience?.Call("AwardEventXp", "tank." + battle.TierKey, battle.XpParticipants, true);
                        }
                        EndBattle(battle, false, "EndComplete");
                    }
                }
            }
        }

        private bool RefreshParticipantsAndTargets(Battle battle)
        {
            HashSet<ulong> team = GetCurrentTeam(battle.Owner);
            bool anyInArena = false;
            BasePlayer first = null;
            BasePlayer second = null;
            float firstDist = float.MaxValue;
            float secondDist = float.MaxValue;

            bool needTankTargets = battle.Phase == "tank" && battle.Tank != null && !battle.Tank.IsDestroyed;
            Vector3 tankPos = needTankTargets ? battle.Tank.transform.position : battle.Center;

            foreach (ulong memberId in team)
            {
                BasePlayer p = BasePlayer.FindByID(memberId);
                if (p == null || !p.IsConnected || p.IsDead() || p.IsSleeping()) continue;

                if (FlatDistance(p.transform.position, battle.Center) <= settings.ArenaRadius)
                {
                    anyInArena = true;
                    if (battle.Phase == "tank" || battle.Phase == "scientists")
                    {
                        battle.XpParticipants.Add(memberId);
                    }
                    if (needTankTargets && battle.Tank.VisibilityTest(p))
                    {
                        float d = Vector3.Distance(tankPos, p.transform.position);
                        if (d < firstDist)
                        {
                            second = first;
                            secondDist = firstDist;
                            first = p;
                            firstDist = d;
                        }
                        else if (d < secondDist)
                        {
                            second = p;
                            secondDist = d;
                        }
                    }
                }
            }

            if (needTankTargets)
            {
                battle.Tank.targetList.Clear();
                if (first != null)
                {
                    var info = new BradleyAPC.TargetInfo();
                    info.Setup(first, Time.time);
                    battle.Tank.targetList.Add(info);
                }
                if (second != null)
                {
                    var info = new BradleyAPC.TargetInfo();
                    info.Setup(second, Time.time);
                    battle.Tank.targetList.Add(info);
                }
            }

            return anyInArena;
        }

        #endregion

        #region Native BradleyAPC Control (Zero Harmony!)

        private object OnBradleyApcPatrol(BradleyAPC apc)
        {
            return apc?.net != null && tankToBattle.ContainsKey(apc.net.ID.Value) ? (object)true : null;
        }

        private object OnBradleyApcHunt(BradleyAPC apc)
        {
            return apc?.net != null && tankToBattle.ContainsKey(apc.net.ID.Value) ? (object)true : null;
        }

        private object CanBradleyApcTarget(BradleyAPC apc, BaseEntity target)
        {
            if (tankToBattle.Count == 0 || apc?.net == null) return null;
            if (!tankToBattle.TryGetValue(apc.net.ID.Value, out Battle battle)) return null;

            BasePlayer player = target as BasePlayer;
            if (battle.Phase != "tank" || player == null || !IsCurrentTeamFighter(battle, player))
            {
                return false;
            }
            return null;
        }

        private object OnBradleyApcThink(BradleyAPC apc)
        {
            if (tankToBattle.Count == 0 || apc?.net == null) return null;
            if (!tankToBattle.TryGetValue(apc.net.ID.Value, out Battle battle)) return null;
            if (battle.Ended) return true;

            if (battle.Phase == "descending")
            {
                StepDescent(battle, apc);
                return true;
            }

            if (battle.Phase == "tank")
            {
                StepTankCombatAndDrive(battle, apc);
                return true;
            }

            return true;
        }

        private void StepDescent(Battle battle, BradleyAPC tank)
        {
            tank.throttle = 0f;
            tank.turning = 0f;
            MainGunTargetField?.SetValue(tank, null);
            tank.targetList.Clear();

            Rigidbody body = tank.myRigidBody;
            if (body == null) return;

            float groundY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(tank.transform.position) : battle.Landing.y;
            float heightAbove = tank.transform.position.y - groundY;
            float targetDownSpeed = heightAbove <= 6f ? -2f : -5f;

            Vector3 vel = body.linearVelocity;
            if (vel.y < targetDownSpeed)
            {
                body.linearVelocity = new Vector3(0f, targetDownSpeed, 0f);
            }

            int grounded = 0;
            if (battle.Wheels != null)
            {
                for (int i = 0; i < battle.Wheels.Length; i++)
                {
                    if (battle.Wheels[i] != null && battle.Wheels[i].isGrounded) grounded++;
                }
            }

            float tilt = Vector3.Angle(tank.transform.up, Vector3.up);
            if (grounded >= 4 && tilt < 30f && Mathf.Abs(body.linearVelocity.y) < 0.5f)
            {
                battle.GroundedSeconds += Time.fixedDeltaTime;
                if (battle.GroundedSeconds >= 0.6f)
                {
                    body.constraints = battle.GroundConstraints;
                    battle.Phase = "tank";
                    float rtNow = Time.realtimeSinceStartup;
                    battle.PhaseStartedAt = rtNow;
                    battle.LastProgressAt = rtNow;
                    battle.LastRecoveryAt = rtNow;
                    battle.LastProgressPos = tank.transform.position;

                    // Populate BradleyAPC.currentPath so native DoPhysicsMove does not treat PathComplete() as true
                    // and lock ApplyBrakes(1f) on every FixedUpdate tick.
                    if (battle.PatrolWaypoints != null && battle.PatrolWaypoints.Count >= 2)
                    {
                        tank.currentPath = new List<Vector3>(battle.PatrolWaypoints);
                        tank.pathLooping = true;
                        tank.stoppingDist = 3f;
                        tank.currentPathIndex = Math.Max(0, battle.PatrolIndex % tank.currentPath.Count);
                    }

                    Puts($"坦克已着陆开战：id={battle.Id} owner={battle.Owner} tier={battle.TierKey} pos={tank.transform.position:F1} waypoints={battle.PatrolWaypoints?.Count ?? 0}");

                    BasePlayer owner = BasePlayer.FindByID(battle.Owner);
                    if (owner != null && owner.IsConnected)
                    {
                        SendReply(owner, Msg(owner, "TankLanded", TierLabel(owner, battle.TierKey)));
                    }
                }
            }
            else
            {
                battle.GroundedSeconds = 0f;
            }
        }

        private void StepTankCombatAndDrive(Battle battle, BradleyAPC tank)
        {
            Rigidbody body = tank.myRigidBody;
            if (body == null) return;

            float now = Time.realtimeSinceStartup;
            Vector3 pos = tank.transform.position;

            // Advance waypoint loop cleanly and keep BradleyAPC.currentPath synced so DoPhysicsMove releases brakes.
            if (battle.PatrolWaypoints != null && battle.PatrolWaypoints.Count > 0)
            {
                if (battle.PatrolWaypoints.Count >= 2 &&
                    (tank.currentPath == null || tank.currentPath.Count != battle.PatrolWaypoints.Count))
                {
                    tank.currentPath = new List<Vector3>(battle.PatrolWaypoints);
                    tank.pathLooping = true;
                    tank.stoppingDist = 3f;
                }

                Vector3 wp = battle.PatrolWaypoints[battle.PatrolIndex];
                if (FlatDistance(pos, wp) < 6f)
                {
                    battle.PatrolIndex = (battle.PatrolIndex + 1) % battle.PatrolWaypoints.Count;
                    wp = battle.PatrolWaypoints[battle.PatrolIndex];
                }

                // Active anti-stuck recovery if wheels snag below raycast height before StuckTimeoutSeconds expires.
                if (now >= battle.ReverseUntil && now - battle.LastProgressAt >= 10f && now - battle.LastRecoveryAt >= 8f)
                {
                    battle.LastRecoveryAt = now;
                    battle.ReverseTurnDir = -battle.ReverseTurnDir;
                    battle.ReverseUntil = now + 2.0f;
                    battle.PatrolIndex = (battle.PatrolIndex + 1) % battle.PatrolWaypoints.Count;
                    wp = battle.PatrolWaypoints[battle.PatrolIndex];
                }

                // Lightweight 2 Hz obstacle probe ahead of tank (only when driving forward, never loop-extending reverse).
                if (now >= battle.ReverseUntil && now >= battle.NextObstacleCheckAt)
                {
                    battle.NextObstacleCheckAt = now + 0.5f;
                    int mask = LayerMask.GetMask("Construction", "Deployed", "Tree", "World");
                    if (Physics.Raycast(pos + Vector3.up * 1.5f, tank.transform.forward, 6f, mask, QueryTriggerInteraction.Ignore))
                    {
                        battle.LastRecoveryAt = now;
                        battle.ReverseTurnDir = -battle.ReverseTurnDir;
                        battle.ReverseUntil = now + 1.5f;
                        battle.PatrolIndex = (battle.PatrolIndex + 1) % battle.PatrolWaypoints.Count;
                        wp = battle.PatrolWaypoints[battle.PatrolIndex];
                    }
                }

                if (tank.currentPath != null && tank.currentPath.Count > 0)
                {
                    tank.currentPathIndex = battle.PatrolIndex % tank.currentPath.Count;
                }

                if (now < battle.ReverseUntil)
                {
                    tank.throttle = -0.45f;
                    tank.turning = 0.65f * battle.ReverseTurnDir;
                }
                else
                {
                    Vector3 toTarget = new Vector3(wp.x - pos.x, 0f, wp.z - pos.z);
                    Vector3 fwd = new Vector3(tank.transform.forward.x, 0f, tank.transform.forward.z);
                    float angle = Vector3.SignedAngle(fwd, toTarget, Vector3.up);
                    tank.turning = Mathf.Clamp(angle / 35f, -1f, 1f);

                    float speed = body.linearVelocity.magnitude;
                    float speedLimit = Mathf.Abs(angle) > 35f ? 2.0f : 4.5f;
                    tank.throttle = Mathf.Abs(angle) > 55f || speed > speedLimit ? 0f : 0.45f;
                }

                if (tank.impactDamager != null) tank.impactDamager.damageEnabled = false;
            }

            // Aim at live team targets; BradleyAPC.FixedUpdate executes DoPhysicsMove() and DoWeapons() right after DoSimpleAI().
            if (battle.IsTest)
            {
                MainGunTargetField?.SetValue(tank, null);
                tank.targetList.Clear();
                return;
            }
            BaseCombatEntity target = tank.targetList.Count > 0 ? tank.targetList[0].entity as BaseCombatEntity : null;
            MainGunTargetField?.SetValue(tank, target);
            tank.DoWeaponAiming();
        }

        private static void DisableTriggers(BradleyAPC tank)
        {
            foreach (TriggerHurtEx trigger in tank.GetComponentsInChildren<TriggerHurtEx>(true))
            {
                trigger.damageEnabled = false;
                trigger.enabled = false;
                trigger.CancelInvoke();
                foreach (Collider col in trigger.GetComponents<Collider>())
                {
                    if (col.isTrigger) col.enabled = false;
                }
            }
            foreach (TriggerHurtNotChild trigger in tank.GetComponentsInChildren<TriggerHurtNotChild>(true))
            {
                trigger.enabled = false;
                trigger.CancelInvoke();
                if (trigger.triggerCollider != null) trigger.triggerCollider.enabled = false;
            }
        }

        #endregion

        #region Tank Death, Rewards & Scientists

        private void OnEntityDeath(BradleyAPC tank, HitInfo info)
        {
            if (tank?.net == null || !tankToBattle.TryGetValue(tank.net.ID.Value, out Battle battle)) return;
            if (battle.Ended) return;

            if (!dataLoadFailed && data?.ActiveRefunds != null && data.ActiveRefunds.Remove(battle.Id))
            {
                dirty = true;
            }

            battle.Phase = "settling";
            battle.DeathPos = tank.transform.position;
            settlingBattle = battle;
            EventCore?.Call("BeginRewardSpawn", EventTag);
        }

        private void OnEntityDeath(ScientistNPC npc, HitInfo info)
        {
            if (npc?.net == null || !npcToBattle.TryGetValue(npc.net.ID.Value, out Battle battle)) return;

            // Record combat loadout UIDs so OnCorpsePopulate strips combat gear while keeping vanilla LootSpawnSlots!
            var uids = new HashSet<ulong>();
            if (npc.inventory != null)
            {
                CollectItemUids(npc.inventory.containerMain, uids);
                CollectItemUids(npc.inventory.containerBelt, uids);
                CollectItemUids(npc.inventory.containerWear, uids);

                // Clear active belt weapon so it never drops onto the ground.
                if (npc.inventory.containerBelt?.itemList != null)
                {
                    for (int i = npc.inventory.containerBelt.itemList.Count - 1; i >= 0; i--)
                    {
                        npc.inventory.containerBelt.itemList[i]?.Remove();
                    }
                    ItemManager.DoRemoves();
                }
            }
            npcLoadoutUids[npc.net.ID.Value] = uids;
        }

        private void OnCorpsePopulate(BaseEntity entity, LootableCorpse corpse)
        {
            if (entity?.net == null || corpse == null) return;
            if (!npcToBattle.TryGetValue(entity.net.ID.Value, out Battle battle)) return;

            npcLoadoutUids.TryGetValue(entity.net.ID.Value, out HashSet<ulong> combatUids);
            npcLoadoutUids.Remove(entity.net.ID.Value);

            if (corpse is NPCPlayerCorpse npcCorpse && npcCorpse.containers != null)
            {
                // Keep only containers[0] native death loot; remove combat loadout UIDs and clear wear/belt.
                if (npcCorpse.containers.Length > 0 && npcCorpse.containers[0]?.itemList != null && combatUids != null)
                {
                    for (int i = npcCorpse.containers[0].itemList.Count - 1; i >= 0; i--)
                    {
                        Item item = npcCorpse.containers[0].itemList[i];
                        if (item != null && combatUids.Contains(item.uid.Value))
                        {
                            item.Remove();
                        }
                    }
                }
                for (int c = 1; c < npcCorpse.containers.Length; c++)
                {
                    npcCorpse.containers[c]?.Clear();
                }
                ItemManager.DoRemoves();
            }

            // Protect corpse in EventCore, then convert to visible DroppedItemContainer backpack on NextTick.
            EventCore?.Call("ProtectLoot", corpse, battle.Looters, settings.LootProtectSeconds, EventTag, battle.Id, 0UL, false);

            NextTick(() =>
            {
                if (corpse == null || corpse.IsDestroyed) return;
                convertingCorpseBattle = battle;
                try
                {
                    corpse.DropItems();
                }
                finally
                {
                    convertingCorpseBattle = null;
                }

                if (!corpse.IsDestroyed)
                {
                    corpse.Kill();
                }
            });
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;

            auxEntityToBattle.Remove(id);
            openCatalystCrates.Remove(id);

            if (npcToBattle.TryGetValue(id, out Battle npcBattle))
            {
                npcToBattle.Remove(id);
                npcLoadoutUids.Remove(id);
                if (entity is ScientistNPC npc) npcBattle.Scientists.Remove(npc);
                return;
            }

            if (tankToBattle.TryGetValue(id, out Battle battle))
            {
                tankToBattle.Remove(id);
                if (settlingBattle == battle)
                {
                    settlingBattle = null;
                    EventCore?.Call("EndRewardSpawn", EventTag);
                    timer.Once(0.15f, () => FinalizeTankRewardsAndSpawnScientists(battle));
                }
            }
        }

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (entity == null) return;

            // 1. Corpse-to-backpack conversion capture.
            if (convertingCorpseBattle != null && entity is DroppedItemContainer bag)
            {
                bag.OwnerID = 0;
                EventCore?.Call("ProtectLoot", bag, convertingCorpseBattle.Looters, settings.LootProtectSeconds,
                    EventTag, convertingCorpseBattle.Id, 0UL, false);
                return;
            }

            // 2. BradleyAPC.OnDied reward capture window (strictly scoped within 35m of tank DeathPos).
            if (settlingBattle != null && (entity.transform.position - settlingBattle.DeathPos).sqrMagnitude <= 35f * 35f)
            {
                if (entity is FireBall || entity is MapMarker)
                {
                    entity.Kill();
                    return;
                }

                if (entity is LootContainer crate && crate.PrefabName == CratePrefab)
                {
                    crate.OwnerID = 0;
                    settlingBattle.PendingCrates.Add(crate);
                    openCatalystCrates[crate.net.ID.Value] = settlingBattle;
                    EventCore?.Call("ProtectLoot", crate, settlingBattle.Looters, settings.LootProtectSeconds,
                        EventTag, settlingBattle.Id, 0UL, true);
                    return;
                }

                if (entity is HelicopterDebris debris)
                {
                    debris.OwnerID = 0;
                    settlingBattle.PendingDebris.Add(debris);
                    EventCore?.Call("ProtectLoot", debris, settlingBattle.Looters, settings.LootProtectSeconds,
                        EventTag, settlingBattle.Id, 0UL, false);
                    return;
                }
            }

            // 3. Fast O(1) exit when no active battles.
            if (battles.Count == 0) return;

            // Track Bradley cannon shells / scientist fireballs for PVE damage attribution.
            if (entity is TimedExplosive || entity is FireBall)
            {
                Battle ownerBattle = ResolveEntityBattle(entity.creatorEntity);
                if (ownerBattle != null && entity.net != null)
                {
                    auxEntityToBattle[entity.net.ID.Value] = ownerBattle;
                    EventCore?.Call("RegisterEntity", entity, EventTag, ownerBattle.Owner, ownerBattle.Looters, ownerBattle.Id);
                    if (entity is FireBall fb)
                    {
                        fb.canMerge = false;
                        fb.ignoreNPC = true;
                    }
                }
            }
        }

        private void OnFireBallSpread(FireBall fire, BaseEntity spread)
        {
            if (battles.Count == 0 || fire?.net == null || spread?.net == null) return;
            if (!auxEntityToBattle.TryGetValue(fire.net.ID.Value, out Battle battle)) return;

            auxEntityToBattle[spread.net.ID.Value] = battle;
            EventCore?.Call("RegisterEntity", spread, EventTag, battle.Owner, battle.Looters, battle.Id);
            if (spread is FireBall childFire)
            {
                childFire.canMerge = false;
                childFire.ignoreNPC = true;
            }
        }

        private void FinalizeTankRewardsAndSpawnScientists(Battle battle)
        {
            if (battle == null || battle.Ended) return;

            // Cool all debris immediately.
            foreach (HelicopterDebris debris in battle.PendingDebris)
            {
                if (debris != null && !debris.IsDestroyed)
                {
                    debris.OnCooledDown();
                }
            }
            battle.PendingDebris.Clear();

            // Unlock crates, run ZaoPills catalyst (while openCatalystCrates allows it), then seal & apply OilRigCards.
            foreach (LootContainer crate in battle.PendingCrates)
            {
                if (crate == null || crate.IsDestroyed) continue;

                UnlockCrate(crate);

                if (!battle.IsTest)
                {
                    try
                    {
                        ZaoPills?.Call("ApplyBossCatalyst", crate, "tank", battle.Id);
                    }
                    catch (Exception ex)
                    {
                        PrintWarning("ZaoPills.ApplyBossCatalyst failed: " + ex.Message);
                    }
                }

                openCatalystCrates.Remove(crate.net.ID.Value);
                EventCore?.Call("SetLootReady", crate);

                if (!battle.IsTest)
                {
                    try
                    {
                        OilRigWaves?.Call("ApplyBossCardTier", crate, "boss_tank", battle.TierKey);
                    }
                    catch (Exception ex)
                    {
                        PrintWarning("OilRigWaves.ApplyBossCard failed: " + ex.Message);
                    }
                }
            }
            battle.PendingCrates.Clear();

            // Spawn Normal + Heavy scientists around tank death point.
            int totalToSpawn = battle.Tier.NormalScientists + battle.Tier.HeavyScientists;
            List<Vector3> spots = FindScientistSpawnPoints(battle, totalToSpawn);
            if (spots.Count == 0)
            {
                EndBattle(battle, false, "EndNoGuards");
                return;
            }

            battle.Phase = "scientists";
            battle.PhaseStartedAt = Time.realtimeSinceStartup;

            int spawned = 0;
            for (int i = 0; i < spots.Count; i++)
            {
                bool heavy = i < battle.Tier.HeavyScientists;
                ScientistNPC npc = SpawnScientist(battle, spots[i], heavy);
                if (npc != null) spawned++;
            }

            if (spawned == 0)
            {
                EndBattle(battle, false, "EndNoGuards");
                return;
            }

            BasePlayer owner = BasePlayer.FindByID(battle.Owner);
            if (owner != null && owner.IsConnected)
            {
                SendReply(owner, Msg(owner, "TankDestroyed", spawned));
            }
        }

        private List<Vector3> FindScientistSpawnPoints(Battle battle, int count)
        {
            var points = new List<Vector3>(count);
            float maxArena = settings.ArenaRadius - 8f;

            for (int attempt = 0; attempt < count * 12 && points.Count < count; attempt++)
            {
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                float dist = UnityEngine.Random.Range(7f, 22f);
                Vector3 raw = new Vector3(
                    battle.DeathPos.x + Mathf.Cos(angle) * dist,
                    battle.DeathPos.y + 2f,
                    battle.DeathPos.z + Mathf.Sin(angle) * dist);

                if (FlatDistance(raw, battle.Center) > maxArena) continue;
                if (!NavMesh.SamplePosition(raw, out NavMeshHit hit, 5f, NavMesh.AllAreas)) continue;

                Vector3 p = hit.position;
                if (WaterLevel.Test(p + Vector3.up * 0.25f, true, false)) continue;
                if (TerrainMeta.HeightMap != null && Vector3.Angle(TerrainMeta.HeightMap.GetNormal(p), Vector3.up) > 35f) continue;

                bool tooClose = false;
                for (int i = 0; i < points.Count; i++)
                {
                    if (Vector3.Distance(points[i], p) < 2f) { tooClose = true; break; }
                }
                if (tooClose) continue;

                points.Add(p);
            }

            return points;
        }

        private ScientistNPC SpawnScientist(Battle battle, Vector3 pos, bool heavy)
        {
            string prefab = heavy ? HeavyScientistPrefab : NormalScientistPrefab;
            ScientistNPC npc = GameManager.server.CreateEntity(prefab, pos, Quaternion.identity) as ScientistNPC;
            if (npc == null) return null;

            npc.enableSaving = false;
            npc.Spawn();

            float hp = heavy ? 300f : 150f;
            npc.InitializeHealth(hp, hp);

            battle.Scientists.Add(npc);
            npcToBattle[npc.net.ID.Value] = battle;
            EventCore?.Call("RegisterEntity", npc, EventTag, battle.Owner, battle.Looters, battle.Id);

            NextTick(() => InitializeScientistBrain(battle, npc, pos));
            return npc;
        }

        private void InitializeScientistBrain(Battle battle, ScientistNPC npc, Vector3 home)
        {
            if (battle == null || battle.Ended || npc == null || npc.IsDestroyed || npc.Brain == null) return;

            try
            {
                // Clone index 0 design (NEVER mutate shared cache; index 1 lacks Chase state).
                if (npc.Brain.InstanceSpecificDesign == null && npc.Brain.LoadAIDesignAtIndex(0))
                {
                    ProtoBuf.AIDesign design = npc.Brain.AIDesign.ToProto(0);
                    StripUnsafeScientistStates(design);
                    npc.Brain.InstanceSpecificDesign = design;
                }

                npc.Brain.LoadAIDesignAtIndex(0);
                npc.Brain.Navigator?.PlaceOnNavMesh(2f);
                if (npc.Brain.Navigator != null)
                {
                    npc.Brain.Navigator.CanPathFindToChaseTargetIfNoMovePoint = true;
                }

                if (npc.Brain.Events?.Memory?.Position != null)
                {
                    npc.Brain.Events.Memory.Position.Set(home, 4);
                    npc.Brain.Events.Memory.Position.Set(home, 7);
                }

                BasePlayer target = FindNearestTeamFighter(battle, home);
                if (target != null)
                {
                    npc.Brain.Senses?.Memory?.SetKnown(target, npc, null);
                    npc.Brain.Events?.Memory?.Entity?.Set(target, 0);
                    AIStateContainer chase = npc.Brain.AIDesign?.GetFirstStateContainerOfType(AIState.Chase);
                    if (chase != null)
                    {
                        npc.Brain.SwitchToState(AIState.Chase, chase.ID);
                    }
                }
            }
            catch (Exception ex)
            {
                PrintWarning("Scientist brain setup warning: " + ex.Message);
            }
        }

        private static void StripUnsafeScientistStates(ProtoBuf.AIDesign design)
        {
            if (design?.stateContainers == null) return;

            ProtoBuf.AIStateContainer idle = null;
            var retired = new HashSet<int>();
            foreach (ProtoBuf.AIStateContainer c in design.stateContainers)
            {
                AIState state = (AIState)c.state;
                if (state == AIState.Idle && idle == null) idle = c;
                if (state == AIState.KillSelf || state == AIState.MountAPC) retired.Add(c.id);
            }
            if (idle == null || retired.Count == 0) return;

            foreach (ProtoBuf.AIStateContainer c in design.stateContainers)
            {
                if (c.events == null) continue;
                foreach (ProtoBuf.AIEventData ev in c.events)
                {
                    if (retired.Contains(ev.triggerStateContainer))
                    {
                        ev.triggerStateContainer = idle.id;
                    }
                }
            }

            if (retired.Contains(design.defaultStateContainer))
            {
                design.defaultStateContainer = idle.id;
            }
            design.stateContainers.RemoveAll(c => retired.Contains(c.id));
        }

        private static void UnlockCrate(LootContainer crate)
        {
            if (crate is LockedByEntCrate locked)
            {
                locked.SetLockingEnt(null);
            }
            if (crate.children != null)
            {
                for (int i = crate.children.Count - 1; i >= 0; i--)
                {
                    if (crate.children[i] is FireBall fire && !fire.IsDestroyed)
                    {
                        fire.Kill();
                    }
                }
            }
            crate.SendNetworkUpdateImmediate();
        }

        #endregion

        #region PVE Combat Boundaries (O(1) Early Exit)

        private object OnNpcTarget(NPCPlayer npc, BaseEntity target)
        {
            if (npcToBattle.Count == 0 || npc?.net == null) return null;
            if (!npcToBattle.TryGetValue(npc.net.ID.Value, out Battle battle)) return null;

            BasePlayer player = target as BasePlayer;
            return player != null && IsCurrentTeamFighter(battle, player) ? (object)null : true;
        }

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit)
        {
            if (battles.Count == 0 || victim == null || hit == null) return null;
            bool? decision = EvaluateCombatDamage(victim, hit);
            return decision.HasValue ? (object)decision.Value : null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (battles.Count == 0 || victim == null || hit == null) return null;
            bool? decision = EvaluateCombatDamage(victim, hit);
            if (decision.HasValue && !decision.Value)
            {
                hit.damageTypes.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                return true;
            }
            return null;
        }

        private bool? EvaluateCombatDamage(BaseEntity victim, HitInfo hit)
        {
            // 1. Damage TO our Bradley tank: live team players in arena only (no AutoTurrets, no airborne damage).
            if (victim is BradleyAPC && victim.net != null && tankToBattle.TryGetValue(victim.net.ID.Value, out Battle tankBattle))
            {
                if (tankBattle.Phase != "tank") return false;
                BasePlayer attacker = hit.Initiator as BasePlayer;
                return attacker != null && attacker == hit.InitiatorPlayer && IsCurrentTeamFighter(tankBattle, attacker);
            }

            // 2. Damage TO our Scientists: live team players in arena OR live team's AutoTurret.
            if (victim is ScientistNPC && victim.net != null && npcToBattle.TryGetValue(victim.net.ID.Value, out Battle npcBattle))
            {
                if (hit.Initiator is AutoTurret turret)
                {
                    return turret.OwnerID != 0 && IsCurrentMember(npcBattle.Owner, turret.OwnerID);
                }
                BasePlayer attacker = hit.InitiatorPlayer;
                return attacker != null && IsCurrentTeamFighter(npcBattle, attacker);
            }

            // 3. Damage FROM our Tank / Scientists / Projectiles / Fireballs.
            Battle source = ResolveSourceBattle(hit);
            if (source == null) return null;

            if (victim is BasePlayer targetPlayer)
            {
                return IsCurrentTeamFighter(source, targetPlayer);
            }

            if (!(victim is BaseCombatEntity combatVictim)) return false;

            // Never damage challenge units, loot crates, backpacks, or corpses.
            if (combatVictim is BradleyAPC || combatVictim is ScientistNPC || combatVictim is NPCPlayer
                || combatVictim is BaseNpc || combatVictim is BaseAnimalNPC
                || combatVictim is LootContainer || combatVictim is DroppedItemContainer
                || combatVictim is LootableCorpse || OwnsEntity(combatVictim))
            {
                return false;
            }

            if (FlatDistance(combatVictim.transform.position, source.Center) > settings.ArenaRadius + 15f)
            {
                return false;
            }

            bool fromTank = hit.Initiator is BradleyAPC
                || hit.Initiator?.creatorEntity is BradleyAPC
                || (hit.Initiator is TimedExplosive && !(hit.Initiator is FireBall));

            if (combatVictim is BuildingBlock block)
            {
                if (!fromTank) return false;
                if (block.OwnerID != 0UL && IsCurrentMember(source.Owner, block.OwnerID)) return true;
                return IsTcAuthedForTeam(block.GetBuildingPrivilege(), source.Owner);
            }

            // Vehicles & vehicle modules inside the active arena (team-owned, unowned, or carrying a team fighter).
            BaseVehicle vehicle = combatVictim as BaseVehicle ?? (combatVictim as BaseVehicleModule)?.Vehicle;
            if (vehicle != null)
            {
                if (vehicle.OwnerID != 0UL)
                {
                    if (IsCurrentMember(source.Owner, vehicle.OwnerID)) return true;
                    if (HasMountedTeamFighter(source, vehicle)) return true;
                    return IsTcAuthedForTeam(vehicle.GetBuildingPrivilege(), source.Owner);
                }
                if (HasMountedTeamFighter(source, vehicle)) return true;
                BuildingPrivlidge vehicleTc = vehicle.GetBuildingPrivilege();
                return vehicleTc == null || IsTcAuthedForTeam(vehicleTc, source.Owner);
            }

            // Arena barricades, doors, external walls, deployables, and mounts (e.g. RidableHorse).
            if (combatVictim is BaseMountable mount && HasMountedTeamFighterOnMount(source, mount))
            {
                return true;
            }

            if (combatVictim.OwnerID != 0UL)
            {
                if (IsCurrentMember(source.Owner, combatVictim.OwnerID)) return true;
                return IsTcAuthedForTeam(combatVictim.GetBuildingPrivilege(), source.Owner);
            }

            if (EventCore != null && EventCore.IsLoaded
                && EventCore.Call("IsEventEntity", combatVictim) is bool otherEvent && otherEvent)
            {
                return false;
            }

            BuildingPrivlidge deployableTc = combatVictim.GetBuildingPrivilege();
            return deployableTc == null || IsTcAuthedForTeam(deployableTc, source.Owner);
        }

        private static bool IsTcAuthedForTeam(BuildingPrivlidge tc, ulong ownerId)
        {
            if (tc == null || ownerId == 0UL) return false;
            if (tc.IsAuthed(ownerId)) return true;
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            if (team?.members != null)
            {
                for (int i = 0; i < team.members.Count; i++)
                {
                    ulong id = team.members[i];
                    if (id != 0UL && tc.IsAuthed(id)) return true;
                }
            }
            return false;
        }

        private bool HasMountedTeamFighter(Battle battle, BaseVehicle vehicle)
        {
            if (battle == null || vehicle == null) return false;
            BasePlayer owner = BasePlayer.FindByID(battle.Owner);
            if (IsCurrentTeamFighter(battle, owner) && owner.GetMountedVehicle() == vehicle) return true;

            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(battle.Owner);
            if (team?.members != null)
            {
                for (int i = 0; i < team.members.Count; i++)
                {
                    ulong id = team.members[i];
                    if (id == 0UL || id == battle.Owner) continue;
                    BasePlayer p = BasePlayer.FindByID(id);
                    if (IsCurrentTeamFighter(battle, p) && p.GetMountedVehicle() == vehicle) return true;
                }
            }
            return false;
        }

        private bool HasMountedTeamFighterOnMount(Battle battle, BaseMountable mount)
        {
            if (battle == null || mount == null) return false;
            BasePlayer owner = BasePlayer.FindByID(battle.Owner);
            if (IsCurrentTeamFighter(battle, owner) && owner.GetMounted() == mount) return true;

            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(battle.Owner);
            if (team?.members != null)
            {
                for (int i = 0; i < team.members.Count; i++)
                {
                    ulong id = team.members[i];
                    if (id == 0UL || id == battle.Owner) continue;
                    BasePlayer p = BasePlayer.FindByID(id);
                    if (IsCurrentTeamFighter(battle, p) && p.GetMounted() == mount) return true;
                }
            }
            return false;
        }

        #endregion

        #region End Battle & Refunds

        private void EndBattle(Battle battle, bool refund, string reason)
        {
            if (battle == null || battle.Ended) return;
            battle.Ended = true;
            string phaseBeforeEnd = battle.Phase ?? string.Empty;
            long elapsedSec = Math.Max(0L, NowUnix() - battle.StartedUnix);
            string tankDiag;
            if (battle.Tank != null && !battle.Tank.IsDestroyed)
            {
                Vector3 tPos = battle.Tank.transform.position;
                float tTilt = Vector3.Angle(battle.Tank.transform.up, Vector3.up);
                tankDiag = $"pos={tPos:F1} tilt={tTilt:F1} hp={battle.Tank.Health():F0}/{battle.Tank.MaxHealth():F0} moved={FlatDistance(tPos, battle.LastProgressPos):F1}m";
            }
            else
            {
                tankDiag = $"landing={battle.Landing:F1} tank=none";
            }
            battle.DropTimer?.Destroy();
            battle.DropTimer = null;

            if (settlingBattle == battle)
            {
                settlingBattle = null;
                EventCore?.Call("EndRewardSpawn", EventTag);
            }
            if (convertingCorpseBattle == battle)
            {
                convertingCorpseBattle = null;
            }

            battles.Remove(battle.Id);
            if (ownerToBattle.TryGetValue(battle.Owner, out Battle mapped) && mapped == battle)
            {
                ownerToBattle.Remove(battle.Owner);
            }

            if (!dataLoadFailed && data?.ActiveRefunds != null && data.ActiveRefunds.Remove(battle.Id))
            {
                dirty = true;
            }

            if (battle.Plane != null && !battle.Plane.IsDestroyed)
            {
                auxEntityToBattle.Remove(battle.Plane.net.ID.Value);
                EventCore?.Call("UnregisterEntity", battle.Plane);
                battle.Plane.Kill();
            }

            if (battle.Tank != null && !battle.Tank.IsDestroyed)
            {
                tankToBattle.Remove(battle.Tank.net.ID.Value);
                EventCore?.Call("UnregisterEntity", battle.Tank);
                battle.Tank.maxCratesToSpawn = 0;
                battle.Tank.Kill();
            }

            foreach (ScientistNPC npc in new List<ScientistNPC>(battle.Scientists))
            {
                if (npc == null) continue;
                if (npc.net != null)
                {
                    npcToBattle.Remove(npc.net.ID.Value);
                    npcLoadoutUids.Remove(npc.net.ID.Value);
                    EventCore?.Call("UnregisterEntity", npc);
                }
                if (!npc.IsDestroyed) npc.Kill();
            }
            battle.Scientists.Clear();

            // Seal any pending crates left mid-settlement so loot is never permanently stuck.
            foreach (LootContainer crate in battle.PendingCrates)
            {
                if (crate == null || crate.IsDestroyed) continue;
                openCatalystCrates.Remove(crate.net.ID.Value);
                UnlockCrate(crate);
                EventCore?.Call("SetLootReady", crate);
            }
            battle.PendingCrates.Clear();

            bool didRefund = refund && !battle.IsTest;
            string refundOutcome = "none";
            if (didRefund)
            {
                // Revoke ONLY this tier's cooldown if it matches this battle's stamp.
                if (GetCooldownUntil(battle.Owner, battle.TierKey) == battle.CooldownStamp)
                {
                    SetCooldownUntil(battle.Owner, battle.TierKey, 0L);
                }
                refundOutcome = RefundSignalImmediateOrQueue(battle.Owner, battle.TierKey);
            }

            BasePlayer owner = BasePlayer.FindByID(battle.Owner);
            string ownerName = owner != null ? owner.displayName : "offline";
            Puts($"坦克演习结束：id={battle.Id} owner={ownerName}({battle.Owner}) tier={battle.TierKey} phase={phaseBeforeEnd} reason={reason} refund={didRefund}({refundOutcome}) test={battle.IsTest} elapsed={elapsedSec}s {tankDiag}");
            if (owner != null && owner.IsConnected)
            {
                string reasonText = Msg(owner, reason);
                string refundText = didRefund ? Msg(owner, "RefundNote") : string.Empty;
                SendReply(owner, Msg(owner, "BattleEnded", TierLabel(owner, battle.TierKey), reasonText, refundText));
            }
            SyncActiveHooks();
        }

        private void QueuePendingRefund(ulong userId, string tierKey)
        {
            if (dataLoadFailed || data == null || userId == 0UL || string.IsNullOrEmpty(tierKey)) return;
            if (!data.PendingRefunds.TryGetValue(userId, out List<string> queue))
            {
                queue = new List<string>();
                data.PendingRefunds[userId] = queue;
            }
            queue.Add(tierKey);
            dirty = true;
        }

        private string RefundSignalImmediateOrQueue(ulong userId, string tierKey)
        {
            BasePlayer player = BasePlayer.FindByID(userId);
            if (player != null && player.IsConnected && !player.IsDead() && HasFreeSlot(player))
            {
                Item item = CreateSignal(tierKey);
                if (item != null && TryGiveSignalToPlayer(player, item, out string destination))
                {
                    return destination;
                }
                item?.Remove();
            }

            QueuePendingRefund(userId, tierKey);
            return "pending_queue";
        }

        private void ClaimPendingRefunds(BasePlayer player)
        {
            if (!data.PendingRefunds.TryGetValue(player.userID, out List<string> queue) || queue.Count == 0)
            {
                SendReply(player, Msg(player, "RefundNone"));
                return;
            }

            int delivered = 0;
            while (queue.Count > 0 && HasFreeSlot(player))
            {
                string tierKey = queue[0];
                Item item = CreateSignal(tierKey);
                if (item == null) break;
                if (!TryGiveSignalToPlayer(player, item))
                {
                    item.Remove();
                    break;
                }
                queue.RemoveAt(0);
                delivered++;
            }

            if (queue.Count == 0)
            {
                data.PendingRefunds.Remove(player.userID);
            }
            if (delivered > 0) dirty = true;

            if (delivered == 0)
            {
                SendReply(player, Msg(player, "RefundBagFull"));
            }
            else if (queue.Count > 0)
            {
                SendReply(player, Msg(player, "RefundPartial", delivered, queue.Count));
            }
            else
            {
                SendReply(player, Msg(player, "RefundAll", delivered));
            }
        }

        #endregion

        #region Helpers

        private Battle ResolveSourceBattle(HitInfo hit)
        {
            if (hit == null || battles.Count == 0) return null;
            return ResolveEntityBattle(hit.Initiator)
                ?? ResolveEntityBattle(hit.WeaponPrefab)
                ?? ResolveEntityBattle(hit.Weapon);
        }

        private Battle ResolveEntityBattle(BaseEntity entity)
        {
            if (entity == null || battles.Count == 0) return null;
            BaseEntity current = entity;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null)
                {
                    ulong id = current.net.ID.Value;
                    if (tankToBattle.TryGetValue(id, out Battle tb)) return tb;
                    if (npcToBattle.TryGetValue(id, out Battle nb)) return nb;
                    if (auxEntityToBattle.TryGetValue(id, out Battle ab)) return ab;
                }
                BaseEntity next = current.creatorEntity ?? current.GetParentEntity();
                if (ReferenceEquals(next, current)) break;
                current = next;
            }
            return null;
        }

        private bool IsCurrentTeamFighter(Battle battle, BasePlayer player)
        {
            if (battle == null || player == null || player.IsNpc || !player.IsConnected || player.IsDead() || player.IsSleeping())
            {
                return false;
            }
            return IsCurrentMember(battle.Owner, player.userID)
                && FlatDistance(player.transform.position, battle.Center) <= settings.ArenaRadius;
        }

        private BasePlayer FindNearestTeamFighter(Battle battle, Vector3 origin)
        {
            BasePlayer best = null;
            float bestDist = float.MaxValue;
            foreach (ulong id in GetCurrentTeam(battle.Owner))
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (!IsCurrentTeamFighter(battle, p)) continue;
                float d = Vector3.Distance(origin, p.transform.position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = p;
                }
            }
            return best;
        }

        private static bool IsCurrentMember(ulong ownerId, ulong playerId)
        {
            if (ownerId == 0 || playerId == 0) return false;
            if (ownerId == playerId) return true;
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            return team?.members != null && team.members.Contains(playerId);
        }

        private static HashSet<ulong> GetCurrentTeam(ulong ownerId)
        {
            var members = new HashSet<ulong> { ownerId };
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            if (team?.members != null)
            {
                for (int i = 0; i < team.members.Count; i++)
                {
                    ulong id = team.members[i];
                    if (id != 0UL) members.Add(id);
                }
            }
            return members;
        }

        private static bool HasFreeSlot(BasePlayer player)
        {
            if (player?.inventory == null) return false;
            ItemContainer main = player.inventory.containerMain;
            ItemContainer belt = player.inventory.containerBelt;
            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
            return (main != null && main.itemList.Count < main.capacity)
                || (belt != null && belt.itemList.Count < belt.capacity)
                || (wearBackpack != null && wearBackpack.itemList.Count < wearBackpack.capacity);
        }

        private bool TryGiveSignalToPlayer(BasePlayer player, Item item)
        {
            return TryGiveSignalToPlayer(player, item, out _);
        }

        private bool TryGiveSignalToPlayer(BasePlayer player, Item item, out string destination)
        {
            destination = "none";
            if (player?.inventory == null || item == null) return false;
            int itemId = item.info?.itemid ?? 0;
            int amt = item.amount;
            // Do not rename the actual signal: the shop matches the original item.
            string name = skinToTier.TryGetValue(item.skin, out string key)
                ? Msg(player, "SignalBanner", TierLabel(player, key))
                : item.name ?? string.Empty;

            bool stored = player.inventory.GiveItem(item);
            if (stored)
            {
                destination = "inventory";
            }
            else if (!item.IsRemoved() && item.amount > 0)
            {
                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                if (wearBackpack != null)
                {
                    stored = item.MoveToContainer(wearBackpack);
                    if (stored) destination = "wear_backpack";
                }
            }

            if (stored && itemId != 0 && player.IsConnected)
            {
                player.Command("note.inv", itemId, amt, name, (int)BaseEntity.GiveItemReason.PickedUp);
            }
            return stored;
        }

        private static void CollectItemUids(ItemContainer container, HashSet<ulong> uids)
        {
            if (container?.itemList == null) return;
            foreach (Item item in container.itemList)
            {
                if (item != null) uids.Add(item.uid.Value);
            }
        }

        private long GetCooldownUntil(ulong userId, string tierKey)
        {
            if (data?.Cooldowns != null
                && data.Cooldowns.TryGetValue(userId, out Dictionary<string, long> map)
                && map.TryGetValue(tierKey, out long until))
            {
                return until;
            }
            return 0L;
        }

        private void SetCooldownUntil(ulong userId, string tierKey, long until)
        {
            if (data == null) return;
            if (until <= NowUnix())
            {
                if (data.Cooldowns.TryGetValue(userId, out Dictionary<string, long> existing))
                {
                    existing.Remove(tierKey);
                    if (existing.Count == 0) data.Cooldowns.Remove(userId);
                    dirty = true;
                }
                return;
            }

            if (!data.Cooldowns.TryGetValue(userId, out Dictionary<string, long> map))
            {
                map = new Dictionary<string, long>(StringComparer.Ordinal);
                data.Cooldowns[userId] = map;
            }
            map[tierKey] = until;
            dirty = true;
        }

        private void PruneExpiredCooldowns()
        {
            long now = NowUnix();
            var emptyPlayers = new List<ulong>();
            foreach (KeyValuePair<ulong, Dictionary<string, long>> entry in data.Cooldowns)
            {
                var expired = new List<string>();
                foreach (KeyValuePair<string, long> t in entry.Value)
                {
                    if (t.Value <= now) expired.Add(t.Key);
                }
                foreach (string t in expired)
                {
                    entry.Value.Remove(t);
                    dirty = true;
                }
                if (entry.Value.Count == 0) emptyPlayers.Add(entry.Key);
            }
            foreach (ulong id in emptyPlayers) data.Cooldowns.Remove(id);
        }

        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static long NowUnix()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        #endregion
    }
}
