using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("HeliChallenge", "OWALabuy", "1.0.0")]
    [Description("Player-summoned four-tier PVE patrol helicopter challenges powered by EventCore.")]
    public sealed class HeliChallenge : RustPlugin
    {
        private const string EventTag = "HeliChallenge";
        private const string PermissionUse = "helichallenge.use";
        private const string SignalShortname = "supply.signal";
        private const string HeliPrefab = "assets/prefabs/npc/patrol helicopter/patrolhelicopter.prefab";
        private const string HeliCratePrefab = "assets/prefabs/npc/patrol helicopter/heli_crate.prefab";
        private static readonly string[] TierOrder = { "easy", "medium", "hard", "elite" };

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
        private Timer checkTimer;
        private Timer saveTimer;
        private bool ready;
        private bool dirty;
        private bool dataLoadFailed;

        private readonly Dictionary<ulong, string> skinToTier = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, ActiveFlight> flights = new Dictionary<ulong, ActiveFlight>();
        private readonly Dictionary<HelicopterTurret, ActiveFlight> turretToFlight = new Dictionary<HelicopterTurret, ActiveFlight>();
        private readonly Dictionary<ulong, ActiveFlight> auxToFlight = new Dictionary<ulong, ActiveFlight>();
        private readonly List<CrashWindow> crashWindows = new List<CrashWindow>();
        private readonly HashSet<LootContainer> pendingCrates = new HashSet<LootContainer>();
        private readonly HashSet<ulong> queuedSignals = new HashSet<ulong>();
        private CrashWindow settlingCrash;

        #region Config & Data Models

        private sealed class LootEntry
        {
            [JsonProperty("Item shortname")]
            public string Shortname = string.Empty;

            [JsonProperty("Minimum amount")]
            public int MinAmount = 1;

            [JsonProperty("Maximum amount")]
            public int MaxAmount = 1;

            [JsonProperty("Weight")]
            public int Weight = 1;
        }

        private sealed class TierConfig
        {
            [JsonProperty("Name in Chinese")]
            public string Chinese = string.Empty;

            [JsonProperty("Name in English")]
            public string English = string.Empty;

            [JsonProperty("Name in Russian")]
            public string Russian = string.Empty;

            [JsonProperty("Signal skin ID (not a Workshop skin)")]
            public ulong Skin;

            [JsonProperty("Body health")]
            public float Health = 10000f;

            [JsonProperty("Main rotor health")]
            public float MainRotor = 750f;

            [JsonProperty("Tail rotor health")]
            public float TailRotor = 375f;

            [JsonProperty("Helicopter crates")]
            public int Crates = 4;

            [JsonProperty("Custom items per crate (0 = vanilla loot)")]
            public int CustomItemsPerCrate = 0;

            [JsonProperty("Custom crate loot pool", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<LootEntry> Loot = new List<LootEntry>();
        }

        private sealed class PluginConfig
        {
            [JsonProperty("Allow player signals")]
            public bool Enabled;

            [JsonProperty("Require helichallenge.use permission")]
            public bool RequirePermission = true;

            [JsonProperty("Maximum active challenge helicopters")]
            public int MaxActive = 8;

            [JsonProperty("Cooldown per player per tier in seconds")]
            public int CooldownSeconds = 60;

            [JsonProperty("Retire unbeaten helicopter after seconds")]
            public int LifetimeSeconds = 3600;

            [JsonProperty("Approach distance in meters")]
            public float ApproachDistance = 280f;

            [JsonProperty("Approach height in meters")]
            public float ApproachHeight = 75f;

            [JsonProperty("Maximum horizontal distance from summoner in meters")]
            public float MaxOwnerDistance = 200f;

            [JsonProperty("Loot protection seconds")]
            public float LootProtectSeconds = 1800f;

            [JsonProperty("Tiers", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, TierConfig> Tiers = DefaultTiers();
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public Dictionary<ulong, Dictionary<string, long>> Cooldowns = new Dictionary<ulong, Dictionary<string, long>>();
            public List<ulong> ActiveFlightIds = new List<ulong>();
            public Dictionary<ulong, List<string>> PendingRefunds = new Dictionary<ulong, List<string>>();
        }

        private sealed class ActiveFlight
        {
            public string Id;
            public ulong NetId;
            public ulong Owner;
            public string TierKey;
            public TierConfig Tier;
            public PatrolHelicopter Heli;
            public PatrolHelicopterAI Ai;
            public HashSet<ulong> Looters;
            public long StartedUnix;
            public Vector3 Anchor;
            public Vector3 LastReturnTarget;
            public float LastReturnTime;
            public bool Retiring;
            public bool Downed;
            public ulong LastValidAttacker;
            public readonly HashSet<ulong> XpParticipants = new HashSet<ulong>();
        }

        private sealed class CrashWindow
        {
            public string FlightId;
            public string TierKey;
            public TierConfig Tier;
            public ulong Owner;
            public HashSet<ulong> Looters;
            public Vector3 Position;
            public int CratesLeft;
            public float ExpiresAt;
        }

        private static Dictionary<string, TierConfig> DefaultTiers()
        {
            return new Dictionary<string, TierConfig>(StringComparer.Ordinal)
            {
                ["easy"] = new TierConfig
                {
                    Chinese = "简单", English = "Easy", Russian = "Лёгкий",
                    Skin = 78802410101UL, Health = 10000f, MainRotor = 750f, TailRotor = 375f, Crates = 4
                },
                ["medium"] = new TierConfig
                {
                    Chinese = "中等", English = "Medium", Russian = "Средний",
                    Skin = 78802410102UL, Health = 20000f, MainRotor = 1500f, TailRotor = 750f, Crates = 8
                },
                ["hard"] = new TierConfig
                {
                    Chinese = "困难", English = "Hard", Russian = "Сложный",
                    Skin = 78802410103UL, Health = 30000f, MainRotor = 2250f, TailRotor = 1125f, Crates = 12
                },
                ["elite"] = new TierConfig
                {
                    Chinese = "精英", English = "Elite", Russian = "Элитный",
                    Skin = 78802410104UL, Health = 40000f, MainRotor = 3000f, TailRotor = 1500f, Crates = 16
                }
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
                settings = Config.ReadObject<PluginConfig>();
                if (!ValidateConfig(settings, out string error))
                {
                    PrintError("Invalid HeliChallenge config (" + error + "); plugin disabled.");
                    settings = new PluginConfig { Enabled = false };
                }
            }
            catch (Exception ex)
            {
                PrintError("Failed to read HeliChallenge config; plugin disabled: " + ex.Message);
                settings = new PluginConfig { Enabled = false };
            }

            skinToTier.Clear();
            if (settings?.Tiers != null)
            {
                Dictionary<string, TierConfig> defaults = DefaultTiers();
                foreach (string key in TierOrder)
                {
                    if (settings.Tiers.TryGetValue(key, out TierConfig tier) && tier != null && tier.Skin != 0)
                    {
                        // Older configs lack Russian names. Resolve by the stable key, never the editable English label.
                        if (string.IsNullOrWhiteSpace(tier.Russian)) tier.Russian = defaults[key].Russian;
                        skinToTier[tier.Skin] = key;
                    }
                }
            }
        }

        private static bool ValidateConfig(PluginConfig cfg, out string error)
        {
            error = null;
            if (cfg == null || cfg.Tiers == null) { error = "missing root fields"; return false; }
            if (cfg.MaxActive < 1 || cfg.MaxActive > 64) { error = "MaxActive out of range"; return false; }
            if (cfg.CooldownSeconds < 0) { error = "CooldownSeconds negative"; return false; }
            if (cfg.LifetimeSeconds < 60) { error = "LifetimeSeconds < 60"; return false; }
            if (cfg.ApproachDistance < 100f || float.IsNaN(cfg.ApproachDistance)) { error = "ApproachDistance < 100"; return false; }
            if (cfg.ApproachHeight < 25f || float.IsNaN(cfg.ApproachHeight)) { error = "ApproachHeight < 25"; return false; }
            if (cfg.MaxOwnerDistance < 100f || cfg.MaxOwnerDistance > 1000f || float.IsNaN(cfg.MaxOwnerDistance)) { error = "MaxOwnerDistance out of range"; return false; }
            if (cfg.LootProtectSeconds <= 0f || float.IsNaN(cfg.LootProtectSeconds)) cfg.LootProtectSeconds = 1800f;

            var skins = new HashSet<ulong>();
            foreach (string key in TierOrder)
            {
                if (!cfg.Tiers.TryGetValue(key, out TierConfig tier) || tier == null) { error = "missing tier " + key; return false; }
                if (tier.Skin == 0 || !skins.Add(tier.Skin)) { error = "invalid or duplicate skin for " + key; return false; }
                if (tier.Health < 1f || tier.MainRotor < 1f || tier.TailRotor < 1f) { error = "invalid HP for " + key; return false; }
                if (tier.Crates < 1 || tier.Crates > 32) { error = "invalid crates for " + key; return false; }
                if (tier.CustomItemsPerCrate < 0 || tier.CustomItemsPerCrate > 12) { error = "invalid CustomItemsPerCrate for " + key; return false; }
                if (tier.Loot == null) tier.Loot = new List<LootEntry>();
            }
            return true;
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Unavailable"] = "Patrol Heli challenges are currently closed.",
                ["Status"] = "Heli status: {0} | Active: {1}/{2}.",
                ["Ready"] = "ready",
                ["Cooldown"] = "{0} CD",
                ["TimeSeconds"] = "{0}s",
                ["SignalBanner"] = "Heli Signal - {0}",
                ["GiveUsage"] = "Usage: /heligive easy|medium|hard|elite [1-20]",
                ["Given"] = "Issued {0}/{1} {2} heli signal(s) (overflow dropped nearby).",
                ["SummonRejected"] = "Couldn't call heli (signal returned): {0}.",
                ["SpawnFailed"] = "Heli spawn failed. Signal returned.",
                ["Summoned"] = "<color=#F28C52>[Ministry of Peace]</color> {0} Patrol Heli airborne for live-fire exercises! Down it for {1} crates (1h limit).",
                ["ReasonClosed"] = "event is closed",
                ["ReasonPermission"] = "no permission",
                ["ReasonUnavailable"] = "must be alive and ready",
                ["ReasonServerLimit"] = "server heli cap reached",
                ["ReasonTierActive"] = "you already have this tier active",
                ["ReasonCooldown"] = "tier on cooldown",
                ["ReasonSafeZone"] = "cannot summon in a safe zone",
                ["PendingLogin"] = "You have {0} refunded heli signal(s) waiting. Run /heliclaim.",
                ["StatusPending"] = " | Pending refunds: {0} (/heliclaim)",
                ["RefundNone"] = "No refunded heli signals waiting.",
                ["RefundBagFull"] = "Inventory full. Free a slot, then run /heliclaim.",
                ["RefundPartial"] = "Claimed {0} heli signal(s); {1} still stored (inventory full).",
                ["RefundAll"] = "Claimed all {0} refunded heli signal(s)."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Unavailable"] = "武直挑战暂未开放。",
                ["Status"] = "武直状态：{0}｜进行中：{1}/{2}。",
                ["Ready"] = "可叫",
                ["Cooldown"] = "冷却 {0}",
                ["TimeSeconds"] = "{0} 秒",
                ["SignalBanner"] = "武直烟 - {0}",
                ["GiveUsage"] = "用法：/heligive easy|medium|hard|elite [1-20]",
                ["Given"] = "已发放 {0}/{1} 枚{2}武直烟（满包掉脚下）。",
                ["SummonRejected"] = "无法呼叫武直，烟已退回：{0}。",
                ["SpawnFailed"] = "武直生成失败，烟已退回。",
                ["Summoned"] = "<color=#F28C52>[和平部]</color> {0} 实弹演习武直已升空，击落配发 {1} 箱战利品，演习限时 1 小时。",
                ["ReasonClosed"] = "活动未开放",
                ["ReasonPermission"] = "没有权限",
                ["ReasonUnavailable"] = "当前状态无法召唤",
                ["ReasonServerLimit"] = "全服武直已达上限",
                ["ReasonTierActive"] = "该档位武直仍在场",
                ["ReasonCooldown"] = "该档位冷却中",
                ["ReasonSafeZone"] = "不能在安全区召唤",
                ["PendingLogin"] = "你有 {0} 枚退还的武直烟待领，输 /heliclaim 领取。",
                ["StatusPending"] = "｜待领退烟：{0} 枚（/heliclaim）",
                ["RefundNone"] = "没有待领的退还武直烟。",
                ["RefundBagFull"] = "背包满了，腾出空位后再输 /heliclaim。",
                ["RefundPartial"] = "已领 {0} 枚退还武直烟，还有 {1} 枚因包满暂存。",
                ["RefundAll"] = "已领回全部 {0} 枚退还武直烟。"
            };

            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Unavailable"] = "Вызов патрульного вертолёта временно недоступен.",
                ["Status"] = "Вызов вертолёта: {0} | В воздухе: {1}/{2}.",
                ["Ready"] = "без КД",
                ["Cooldown"] = "КД {0}",
                ["TimeSeconds"] = "{0} с",
                ["SignalBanner"] = "Сигнал вертолёта [{0}]",
                ["GiveUsage"] = "Использование: /heligive easy|medium|hard|elite [1-20]",
                ["Given"] = "Выдано сигналов вертолёта [{2}]: {0}/{1}. Всё, что не поместилось, лежит у ваших ног.",
                ["SummonRejected"] = "Вертолёт не вызван: {0}. Сигнал возвращён. Если сигнала нет в инвентаре, введите /heliclaim.",
                ["SpawnFailed"] = "Вертолёт не прибыл. Сигнал возвращён. Если сигнала нет в инвентаре, введите /heliclaim.",
                ["Summoned"] = "<color=#F28C52>[Министерство мира]</color> Патрульный вертолёт [{0}] в воздухе. На учения с боевой стрельбой отводится 1 ч. За сбитый вертолёт положено ящиков: {1}.",
                ["ReasonClosed"] = "учения временно приостановлены",
                ["ReasonPermission"] = "нет прав",
                ["ReasonUnavailable"] = "нужно быть живым и в сети",
                ["ReasonServerLimit"] = "достигнут лимит вертолётов на сервере",
                ["ReasonTierActive"] = "ваш вертолёт этого уровня ещё в воздухе",
                ["ReasonCooldown"] = "повторный вызов на этом уровне пока недоступен",
                ["ReasonSafeZone"] = "выйдите из безопасной зоны",
                ["PendingLogin"] = "Сигналов вертолёта к возврату: {0}. Для получения введите /heliclaim.",
                ["StatusPending"] = " | Сигналов к возврату: {0} (/heliclaim)",
                ["RefundNone"] = "Нет сигналов вертолёта к возврату.",
                ["RefundBagFull"] = "Инвентарь полон. Освободите слот и введите /heliclaim.",
                ["RefundPartial"] = "Получено сигналов: {0}. В запасе: {1}. Освободите место и снова введите /heliclaim.",
                ["RefundAll"] = "Все сигналы вертолёта возвращены. Получено: {0}."
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string FormatCooldown(BasePlayer player, long seconds)
        {
            if (seconds < 1) seconds = 1;
            string code = PlayerLanguage(player?.UserIDString);
            long mins = seconds / 60;
            long secs = seconds % 60;
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                if (mins <= 0) return $"{seconds} 秒";
                return secs == 0 ? $"{mins} 分钟" : $"{mins} 分 {secs} 秒";
            }
            if (code == "ru")
            {
                if (mins <= 0) return $"{seconds} с";
                return secs == 0 ? $"{mins} мин" : $"{mins} мин {secs} с";
            }
            if (mins <= 0) return $"{seconds}s";
            return secs == 0 ? $"{mins} min" : $"{mins}m {secs}s";
        }

        private string PlayerLanguage(string userId)
        {
            string code = lang.GetLanguage(userId) ?? "en";
            return code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code;
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string format = lang.GetMessageByLanguage(key, this, PlayerLanguage(player?.UserIDString));
            return args == null || args.Length == 0
                ? format
                : string.Format(CultureInfo.InvariantCulture, format, args);
        }

        private string TierDisplayName(BasePlayer player, TierConfig tier)
        {
            string userLang = PlayerLanguage(player?.UserIDString);
            if (userLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                return string.IsNullOrEmpty(tier.Chinese) ? tier.English : tier.Chinese;
            }
            if (userLang == "ru" && !string.IsNullOrWhiteSpace(tier.Russian)) return tier.Russian;
            return string.IsNullOrEmpty(tier.English) ? tier.Chinese : tier.English;
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            permission.RegisterPermission(PermissionUse, this);
        }

        private void OnServerInitialized()
        {
            if (!LoadStore() || dataLoadFailed)
            {
                ready = false;
                return;
            }
            RetireCrashLeftoverHelis();
            CoolExistingEventDebris();

            checkTimer = timer.Every(5f, TickFlights);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
            SaveStore(false);
        }

        private void OnNewSave(string filename)
        {
            if (dataLoadFailed) return;
            flights.Clear();
            turretToFlight.Clear();
            auxToFlight.Clear();
            crashWindows.Clear();
            pendingCrates.Clear();
            queuedSignals.Clear();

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
            checkTimer?.Destroy();
            checkTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                foreach (ActiveFlight flight in new List<ActiveFlight>(flights.Values))
                {
                    if (flight == null) continue;
                    flight.Retiring = true;
                    try
                    {
                        if (flight.Heli != null && !flight.Heli.IsDestroyed)
                        {
                            flight.Heli.maxCratesToSpawn = 0;
                            flight.Heli.Kill();
                        }
                    }
                    catch (Exception ex)
                    {
                        PrintWarning("HeliChallenge unload heli kill warning: " + ex.Message);
                    }
                }

                try
                {
                    EventCore?.Call("CleanupEvent", EventTag, false);
                }
                catch (Exception ex)
                {
                    PrintWarning("HeliChallenge EventCore cleanup warning: " + ex.Message);
                }
            }
            finally
            {
                try
                {
                    // Seal any in-flight pending crates immediately without rerolling loot.
                    foreach (LootContainer crate in new List<LootContainer>(pendingCrates))
                    {
                        try
                        {
                            UnlockAndExtinguishCrate(crate);
                            EventCore?.Call("SetLootReady", crate);
                        }
                        catch (Exception ex)
                        {
                            PrintWarning("HeliChallenge pending crate cleanup warning: " + ex.Message);
                        }
                    }
                }
                finally
                {
                    pendingCrates.Clear();
                    queuedSignals.Clear();
                    flights.Clear();
                    turretToFlight.Clear();
                    auxToFlight.Clear();
                    crashWindows.Clear();
                    settlingCrash = null;

                    if (!dataLoadFailed && data != null)
                    {
                        data.ActiveFlightIds.Clear();
                        dirty = true;
                        SaveStore(false);
                    }
                }
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc || dataLoadFailed || data?.PendingRefunds == null) return;
            if (!data.PendingRefunds.TryGetValue(player.userID, out List<string> pending) || pending.Count == 0) return;

            timer.Once(3f, () =>
            {
                if (player == null || !player.IsConnected || dataLoadFailed || data?.PendingRefunds == null) return;
                if (!data.PendingRefunds.TryGetValue(player.userID, out List<string> queue) || queue.Count == 0) return;

                if (!player.IsDead() && !player.IsWounded() && HasFreeSlot(player))
                {
                    ClaimPendingRefunds(player);
                }
                else
                {
                    SendReply(player, Msg(player, "PendingLogin", queue.Count));
                }
            });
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
                    PrintError("Failed to read existing HeliChallenge data (write-lock active, plugin disabled): " + ex.Message);
                    return false;
                }

                if (loaded == null)
                {
                    dataLoadFailed = true;
                    ready = false;
                    PrintError("Existing HeliChallenge data deserialized to null (write-lock active, plugin disabled).");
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
            if (data.ActiveFlightIds == null) data.ActiveFlightIds = new List<ulong>();
            if (data.PendingRefunds == null) data.PendingRefunds = new Dictionary<ulong, List<string>>();

            PruneExpiredCooldowns();
            return true;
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
                data.ActiveFlightIds = new List<ulong>(flights.Keys);
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save HeliChallenge data: " + ex.Message);
            }
        }

        private void RetireCrashLeftoverHelis()
        {
            if (data.ActiveFlightIds.Count == 0) return;

            foreach (ulong netId in data.ActiveFlightIds)
            {
                PatrolHelicopter heli = BaseNetworkable.serverEntities.Find(new NetworkableId(netId)) as PatrolHelicopter;
                if (heli == null || heli.IsDestroyed) continue;

                heli.maxCratesToSpawn = 0;
                heli.Kill();
            }

            data.ActiveFlightIds.Clear();
            dirty = true;
        }

        private void CoolExistingEventDebris()
        {
            var ids = EventCore?.Call("GetLootIdsByEvent", EventTag) as List<ulong>;
            if (ids == null) return;

            foreach (ulong id in ids)
            {
                HelicopterDebris debris = BaseNetworkable.serverEntities.Find(new NetworkableId(id)) as HelicopterDebris;
                if (debris != null && !debris.IsDestroyed)
                {
                    debris.OnCooledDown();
                }
            }
        }

        #endregion

        #region Public Cross-Plugin API (Preserved Contracts)

        [HookMethod("CreateSignal")]
        public Item CreateSignal(string tierKey)
        {
            if (string.IsNullOrEmpty(tierKey) || settings?.Tiers == null) return null;
            if (!settings.Tiers.TryGetValue(tierKey, out TierConfig tier) || tier == null || tier.Skin == 0) return null;

            Item item = ItemManager.CreateByName(SignalShortname, 1, tier.Skin);
            if (item == null) return null;
            item.name = "Heli Signal - " + tier.English;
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

            string code = PlayerLanguage(userId);
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                switch (tierKey)
                {
                    case "easy": return "武直烟 - 简单";
                    case "medium": return "武直烟 - 中等";
                    case "hard": return "武直烟 - 困难";
                    case "elite": return "武直烟 - 精英";
                }
            }
            if (code == "ru")
            {
                switch (tierKey)
                {
                    case "easy": return "Сигнал вертолёта — Лёгкий";
                    case "medium": return "Сигнал вертолёта — Средний";
                    case "hard": return "Сигнал вертолёта — Сложный";
                    case "elite": return "Сигнал вертолёта — Элитный";
                }
            }
            switch (tierKey)
            {
                case "easy": return "Heli Signal - Easy";
                case "medium": return "Heli Signal - Medium";
                case "hard": return "Heli Signal - Hard";
                case "elite": return "Heli Signal - Elite";
                default: return null;
            }
        }

        [HookMethod("IsRewardReady")]
        public bool IsRewardReady()
        {
            return ready && settings != null && settings.Enabled && data != null && skinToTier.Count == TierOrder.Length;
        }

        [HookMethod("IsSpawningRewards")]
        public bool IsSpawningRewards()
        {
            return settlingCrash != null;
        }

        [HookMethod("CatalystRewardSource")]
        public string CatalystRewardSource(LootContainer crate)
        {
            if (!ready || crate == null || crate.IsDestroyed || crate.inventory == null) return null;
            if (crate.PrefabName != HeliCratePrefab) return null;

            var info = EventCore?.Call("GetLootInfo", crate) as Dictionary<string, object>;
            if (info == null) return null;
            if (!info.TryGetValue("eventTag", out object tagObj) || tagObj as string != EventTag) return null;
            if (!info.TryGetValue("sourceId", out object srcObj) || !(srcObj is string sourceId) || string.IsNullOrEmpty(sourceId) || sourceId.Length > 128) return null;
            if (!info.TryGetValue("primaryOwner", out object ownerObj) || !(ownerObj is ulong owner) || owner == 0 || crate.OwnerID != owner) return null;
            if (!info.TryGetValue("looterCount", out object cntObj) || !(cntObj is int count) || count <= 0) return null;

            return sourceId;
        }

        [HookMethod("EventIntegrationVersion")]
        public int EventIntegrationVersion()
        {
            return 1;
        }

        [HookMethod("EventLootUsesVanilla")]
        public bool EventLootUsesVanilla(string tierKey)
        {
            return !string.IsNullOrEmpty(tierKey)
                && settings?.Tiers != null
                && settings.Tiers.TryGetValue(tierKey, out TierConfig tier)
                && tier != null
                && tier.CustomItemsPerCrate == 0;
        }

        public bool OwnsEntity(BaseEntity entity)
        {
            if (entity?.net == null) return false;
            if (flights.ContainsKey(entity.net.ID.Value)) return true;
            if (EventCore?.Call("GetEntityEventTag", entity) as string == EventTag) return true;
            var info = EventCore?.Call("GetLootInfo", entity) as Dictionary<string, object>;
            return info != null && info.TryGetValue("eventTag", out object tag) && tag as string == EventTag;
        }

        public bool OwnsDamage(HitInfo hit)
        {
            return ResolveSourceFlight(hit) != null;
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

        [ChatCommand("heliclaim")]
        private void CmdHeliClaim(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            if (dataLoadFailed || data == null)
            {
                SendReply(player, Msg(player, "Unavailable"));
                return;
            }
            ClaimPendingRefunds(player);
        }

        [ChatCommand("heli")]
        private void CmdHeli(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            if (args != null && args.Length > 0)
            {
                string sub = args[0].ToLowerInvariant();
                if (sub == "claim" || sub == "refund")
                {
                    if (dataLoadFailed || data == null)
                    {
                        SendReply(player, Msg(player, "Unavailable"));
                        return;
                    }
                    ClaimPendingRefunds(player);
                    return;
                }
            }

            if (!ready || !settings.Enabled)
            {
                SendReply(player, Msg(player, "Unavailable"));
                return;
            }

            long now = NowUnix();
            var parts = new List<string>(TierOrder.Length);
            foreach (string key in TierOrder)
            {
                TierConfig tier = settings.Tiers[key];
                long until = GetCooldownUntil(player.userID, key);
                string stateText = until > now
                    ? Msg(player, "Cooldown", FormatCooldown(player, until - now))
                    : Msg(player, "Ready");
                parts.Add(TierDisplayName(player, tier) + ": " + stateText);
            }

            string statusLine = Msg(player, "Status", string.Join(" | ", parts), flights.Count, settings.MaxActive);
            if (data?.PendingRefunds != null && data.PendingRefunds.TryGetValue(player.userID, out List<string> pending) && pending.Count > 0)
            {
                statusLine += Msg(player, "StatusPending", pending.Count);
            }
            SendReply(player, statusLine);
        }

        [ChatCommand("heligive")]
        private void CmdHeliGive(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsAdmin) return;
            if (args == null || args.Length < 1)
            {
                SendReply(player, Msg(player, "GiveUsage"));
                return;
            }

            string tierKey = args[0].ToLowerInvariant();
            if (!settings.Tiers.TryGetValue(tierKey, out TierConfig tier))
            {
                SendReply(player, Msg(player, "GiveUsage"));
                return;
            }

            int count = 1;
            if (args.Length >= 2 && (!int.TryParse(args[1], out count) || count < 1 || count > 20))
            {
                SendReply(player, Msg(player, "GiveUsage"));
                return;
            }

            int given = GiveSignals(player, tierKey, count);
            SendReply(player, Msg(player, "Given", given, count, TierDisplayName(player, tier)));
        }

        [ConsoleCommand("helichallenge.status")]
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
                $"active={flights.Count}/{settings?.MaxActive ?? 0} " +
                $"pendingRefunds={pendingTotal} trackedLoot={lootIds?.Count ?? 0}");
        }

        [ConsoleCommand("helichallenge.give")]
        private void CmdConsoleGive(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            ulong steamId = arg.GetUInt64(0);
            string tierKey = arg.GetString(1).ToLowerInvariant();
            int count = arg.GetInt(2, 1);

            BasePlayer target = BasePlayer.FindByID(steamId);
            if (target == null || !target.IsConnected || !settings.Tiers.ContainsKey(tierKey) || count < 1 || count > 20)
            {
                arg.ReplyWith("Usage: helichallenge.give <onlineSteamId> <easy|medium|hard|elite> <1-20>");
                return;
            }

            int given = GiveSignals(target, tierKey, count);
            arg.ReplyWith($"Granted {given}/{count} {tierKey} heli signals to {target.displayName}.");
        }

        #endregion

        #region Signal Summon & Flight Management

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
            ulong userId = player.userID;

            NextTick(() =>
            {
                queuedSignals.Remove(signalId);
                if (signal != null && !signal.IsDestroyed)
                {
                    signal.CancelInvoke();
                    signal.Kill();
                }

                string rejectReason = ValidateSummon(player, tierKey);
                if (rejectReason != null)
                {
                    Puts($"武直召唤被拒绝：player={player?.displayName}({userId}) tier={tierKey} reason={rejectReason}");
                    RefundSignalImmediateOrQueue(userId, tierKey);
                    if (player != null && player.IsConnected)
                    {
                        SendReply(player, Msg(player, "SummonRejected", rejectReason));
                    }
                    return;
                }

                if (!SummonHelicopter(player, tierKey))
                {
                    RefundSignalImmediateOrQueue(userId, tierKey);
                    if (player != null && player.IsConnected)
                    {
                        SendReply(player, Msg(player, "SpawnFailed"));
                    }
                    return;
                }

                TierConfig tier = settings.Tiers[tierKey];
                SendReply(player, Msg(player, "Summoned", TierDisplayName(player, tier), tier.Crates));
            });
        }

        private string ValidateSummon(BasePlayer player, string tierKey)
        {
            if (!ready || !settings.Enabled || EventCore == null || !EventCore.IsLoaded)
            {
                return Msg(player, "ReasonClosed");
            }
            if (settings.RequirePermission && !permission.UserHasPermission(player.UserIDString, PermissionUse))
            {
                return Msg(player, "ReasonPermission");
            }
            if (!player.IsConnected || player.IsDead())
            {
                return Msg(player, "ReasonUnavailable");
            }
            if (flights.Count >= settings.MaxActive)
            {
                return Msg(player, "ReasonServerLimit");
            }
            foreach (ActiveFlight active in flights.Values)
            {
                if (active.Owner == player.userID && active.TierKey == tierKey)
                {
                    return Msg(player, "ReasonTierActive");
                }
            }
            long until = GetCooldownUntil(player.userID, tierKey);
            if (until > NowUnix())
            {
                return Msg(player, "ReasonCooldown") + " (" + FormatCooldown(player, until - NowUnix()) + ")";
            }
            if (player.InSafeZone())
            {
                return Msg(player, "ReasonSafeZone");
            }
            return null;
        }

        private bool SummonHelicopter(BasePlayer player, string tierKey)
        {
            TierConfig tier = settings.Tiers[tierKey];
            PatrolHelicopter heli = null;
            long prevCooldown = GetCooldownUntil(player.userID, tierKey);

            try
            {
                Vector3 origin = player.transform.position;
                Vector3 direction = new Vector3(1f, 0f, 1f).normalized;
                float approach = Mathf.Min(settings.ApproachDistance, settings.MaxOwnerDistance * 0.9f);
                Vector3 spawnPos = origin + direction * approach + Vector3.up * settings.ApproachHeight;

                heli = GameManager.server.CreateEntity(HeliPrefab, spawnPos) as PatrolHelicopter;
                if (heli == null) return false;

                heli.OwnerID = player.userID;
                heli.maxCratesToSpawn = tier.Crates;
                heli.Spawn();

                heli.InitializeHealth(tier.Health, tier.Health);
                ApplyWeakspots(heli, tier);

                PatrolHelicopterAI ai = heli.GetComponent<PatrolHelicopterAI>();
                if (ai == null)
                {
                    heli.maxCratesToSpawn = 0;
                    heli.Kill();
                    return false;
                }
                ai.SetInitialDestination(origin, 60f);

                HashSet<ulong> looters = GetCurrentTeam(player.userID);
                var flight = new ActiveFlight
                {
                    Id = Guid.NewGuid().ToString("N"),
                    NetId = heli.net.ID.Value,
                    Owner = player.userID,
                    TierKey = tierKey,
                    Tier = tier,
                    Heli = heli,
                    Ai = ai,
                    Looters = looters,
                    StartedUnix = NowUnix(),
                    Anchor = origin
                };

                flights[flight.NetId] = flight;
                if (ai.leftGun != null) turretToFlight[ai.leftGun] = flight;
                if (ai.rightGun != null) turretToFlight[ai.rightGun] = flight;

                EventCore.Call("RegisterEntity", heli, EventTag, player.userID, looters, flight.Id);
                SetCooldownUntil(player.userID, tierKey, NowUnix() + settings.CooldownSeconds);
                dirty = true;
                return true;
            }
            catch (Exception ex)
            {
                PrintError("HeliChallenge summon failed: " + ex);
                if (heli != null && !heli.IsDestroyed)
                {
                    if (heli.net != null)
                    {
                        flights.Remove(heli.net.ID.Value);
                        EventCore?.Call("UnregisterEntity", heli);
                    }
                    PatrolHelicopterAI ai = heli.GetComponent<PatrolHelicopterAI>();
                    if (ai != null)
                    {
                        if (ai.leftGun != null) turretToFlight.Remove(ai.leftGun);
                        if (ai.rightGun != null) turretToFlight.Remove(ai.rightGun);
                    }
                    heli.maxCratesToSpawn = 0;
                    heli.Kill();
                }
                SetCooldownUntil(player.userID, tierKey, prevCooldown);
                return false;
            }
        }

        private static void ApplyWeakspots(PatrolHelicopter heli, TierConfig tier)
        {
            PatrolHelicopter.weakspot[] spots = heli.weakspots;
            if (spots == null) return;

            for (int i = 0; i < spots.Length; i++)
            {
                PatrolHelicopter.weakspot spot = spots[i];
                if (spot == null) continue;

                bool isTail = false;
                bool isMain = false;
                if (spot.bonenames != null)
                {
                    foreach (string bone in spot.bonenames)
                    {
                        if (string.IsNullOrEmpty(bone)) continue;
                        if (bone.IndexOf("tail", StringComparison.OrdinalIgnoreCase) >= 0) isTail = true;
                        if (bone.IndexOf("main", StringComparison.OrdinalIgnoreCase) >= 0) isMain = true;
                    }
                }

                float hp = isTail ? tier.TailRotor : (isMain || i == 0 ? tier.MainRotor : tier.TailRotor);
                spot.maxHealth = hp;
                spot.health = hp;
            }
        }

        private void TickFlights()
        {
            if (crashWindows.Count > 0)
            {
                float nowTime = Time.realtimeSinceStartup;
                for (int i = crashWindows.Count - 1; i >= 0; i--)
                {
                    if (crashWindows[i].ExpiresAt <= nowTime)
                    {
                        crashWindows.RemoveAt(i);
                    }
                }
            }

            if (flights.Count == 0) return;

            long now = NowUnix();
            float rtNow = Time.realtimeSinceStartup;

            foreach (ActiveFlight flight in new List<ActiveFlight>(flights.Values))
            {
                if (flight.Heli == null || flight.Heli.IsDestroyed)
                {
                    RemoveFlight(flight);
                    continue;
                }

                if (flight.Downed || flight.Retiring) continue;

                if (now - flight.StartedUnix >= settings.LifetimeSeconds)
                {
                    RetireFlight(flight);
                    continue;
                }

                KeepNearOwner(flight, rtNow);
            }
        }

        private void RetireFlight(ActiveFlight flight)
        {
            flight.Retiring = true;
            flight.Heli.maxCratesToSpawn = 0;
            flight.Ai?.Retire();

            PatrolHelicopter heli = flight.Heli;
            timer.Once(120f, () =>
            {
                if (heli != null && !heli.IsDestroyed)
                {
                    heli.maxCratesToSpawn = 0;
                    heli.Kill();
                }
            });
        }

        private void KeepNearOwner(ActiveFlight flight, float rtNow)
        {
            BasePlayer owner = BasePlayer.FindByID(flight.Owner);
            if (owner != null && owner.IsConnected && !owner.IsDead() && !owner.InSafeZone())
            {
                flight.Anchor = owner.transform.position;
            }

            Vector3 heliPos = flight.Heli.transform.position;
            Vector3 offset = new Vector3(heliPos.x - flight.Anchor.x, 0f, heliPos.z - flight.Anchor.z);
            if (offset.magnitude <= settings.MaxOwnerDistance) return;

            Vector3 target = flight.Anchor + offset.normalized * (settings.MaxOwnerDistance * 0.6f);
            target.y = flight.Anchor.y + settings.ApproachHeight;

            if (rtNow - flight.LastReturnTime < 15f && Vector3.Distance(target, flight.LastReturnTarget) < 40f)
            {
                return;
            }

            flight.LastReturnTime = rtNow;
            flight.LastReturnTarget = target;
            flight.Ai.ExitCurrentState();
            flight.Ai.State_Move_Enter(target);
        }

        private void RemoveFlight(ActiveFlight flight)
        {
            if (flight == null) return;
            flights.Remove(flight.NetId);
            if (flight.Ai != null)
            {
                if (flight.Ai.leftGun != null) turretToFlight.Remove(flight.Ai.leftGun);
                if (flight.Ai.rightGun != null) turretToFlight.Remove(flight.Ai.rightGun);
            }
            if (auxToFlight.Count > 0)
            {
                if (flights.Count == 0)
                {
                    auxToFlight.Clear();
                }
                else
                {
                    var toRemove = new List<ulong>();
                    foreach (KeyValuePair<ulong, ActiveFlight> kv in auxToFlight)
                    {
                        if (ReferenceEquals(kv.Value, flight)) toRemove.Add(kv.Key);
                    }
                    for (int i = 0; i < toRemove.Count; i++) auxToFlight.Remove(toRemove[i]);
                }
            }
            if (flight.Heli != null)
            {
                EventCore?.Call("UnregisterEntity", flight.Heli);
            }
            dirty = true;
        }

        #endregion

        #region Targeting, Combat PVE & Death Settlement

        private object CanHelicopterTarget(PatrolHelicopterAI ai, BasePlayer player)
        {
            if (flights.Count == 0 || ai?.helicopterBase?.net == null) return null;
            if (!flights.TryGetValue(ai.helicopterBase.net.ID.Value, out ActiveFlight flight)) return null;

            return !flight.Retiring && !flight.Downed && !ai.IsDead && player != null && IsCurrentMember(flight, player.userID)
                ? (object)null
                : false;
        }

        private object CanHelicopterStrafeTarget(PatrolHelicopterAI ai, BasePlayer player)
        {
            return CanHelicopterTarget(ai, player);
        }

        private object OnHelicopterTarget(HelicopterTurret turret, BasePlayer player)
        {
            if (turretToFlight.Count == 0 || turret == null) return null;
            if (!turretToFlight.TryGetValue(turret, out ActiveFlight flight)) return null;

            return !flight.Retiring && !flight.Downed && (turret._heliAI == null || !turret._heliAI.IsDead)
                && player != null && IsCurrentMember(flight, player.userID)
                ? (object)null
                : true;
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (flights.Count == 0) return null;
            if (victim == null || hit == null) return null;

            // 1. Damage TO a challenge helicopter.
            if (victim is PatrolHelicopter && victim.net != null
                && flights.TryGetValue(victim.net.ID.Value, out ActiveFlight victimFlight))
            {
                if (victimFlight.Downed || victimFlight.Retiring)
                {
                    return CancelDamage(hit);
                }
                if (hit.InitiatorPlayer != null && IsCurrentMember(victimFlight, hit.InitiatorPlayer.userID))
                {
                    victimFlight.LastValidAttacker = hit.InitiatorPlayer.userID;
                    victimFlight.XpParticipants.Add(hit.InitiatorPlayer.userID);
                    return null;
                }
                if (victimFlight.LastValidAttacker != 0UL && IsHeliInternalGenericDamage(hit))
                {
                    return null;
                }
                return CancelDamage(hit);
            }

            // 2. Damage FROM a tracked challenge helicopter (bullets, rockets, napalm, fire).
            // Never interfere with native/vanilla Patrol Helicopters that are not part of HeliChallenge.
            ActiveFlight source = ResolveSourceFlight(hit);
            if (source == null) return null;

            if (source.Retiring || source.Downed) return CancelDamage(hit);

            if (victim is BasePlayer targetPlayer)
            {
                return !targetPlayer.IsNpc && IsCurrentMember(source, targetPlayer.userID)
                    ? (object)null
                    : CancelDamage(hit);
            }

            if (victim is BuildingBlock block)
            {
                if (block.OwnerID == 0 || !IsCurrentMember(source, block.OwnerID))
                {
                    return CancelDamage(hit);
                }
                BuildingPrivlidge tc = block.GetBuildingPrivilege();
                return tc != null && tc.IsAuthed(block.OwnerID) ? (object)null : CancelDamage(hit);
            }

            return CancelDamage(hit);
        }

        private object OnPatrolHelicopterKill(PatrolHelicopter heli, HitInfo info)
        {
            if (flights.Count == 0 || heli?.net == null) return null;
            if (!flights.TryGetValue(heli.net.ID.Value, out ActiveFlight flight)) return null;

            if (flight.Retiring || flight.Downed)
            {
                return true;
            }

            bool validKill = (info?.InitiatorPlayer != null && IsCurrentMember(flight, info.InitiatorPlayer.userID))
                || (flight.LastValidAttacker != 0UL && IsHeliInternalGenericDamage(info));
            if (!validKill)
            {
                return true;
            }

            flight.Downed = true;
            CrashWindow crash = RegisterCrashWindow(flight, heli);

            settlingCrash = crash;
            EventCore?.Call("BeginRewardSpawn", EventTag);
            try
            {
                heli.Die(info);
            }
            finally
            {
                settlingCrash = null;
                EventCore?.Call("EndRewardSpawn", EventTag);
                RemoveFlight(flight);
            }

            return true;
        }

        private CrashWindow RegisterCrashWindow(ActiveFlight flight, PatrolHelicopter heli)
        {
            var crash = new CrashWindow
            {
                FlightId = flight.Id,
                TierKey = flight.TierKey,
                Tier = flight.Tier,
                Owner = flight.Owner,
                Looters = new HashSet<ulong>(flight.Looters),
                Position = heli.transform.position,
                CratesLeft = flight.Tier.Crates,
                ExpiresAt = Time.realtimeSinceStartup + 30f
            };
            crashWindows.Add(crash);
            if (flight.XpParticipants.Count == 0 && flight.LastValidAttacker != 0UL)
            {
                flight.XpParticipants.Add(flight.LastValidAttacker);
            }
            if (flight.XpParticipants.Count > 0)
            {
                CatExperience?.Call("AwardEventXp", "heli." + flight.TierKey, flight.XpParticipants, true);
            }
            return crash;
        }

        private void OnEntityDeath(PatrolHelicopter heli, HitInfo info)
        {
            if (heli?.net == null || !flights.TryGetValue(heli.net.ID.Value, out ActiveFlight flight)) return;

            if (flight.Retiring)
            {
                heli.maxCratesToSpawn = 0;
                RemoveFlight(flight);
                return;
            }

            // Fallback when amplified damage inside BaseCombatEntity.Hurt kills the heli without firing OnPatrolHelicopterKill.
            if (!flight.Downed)
            {
                flight.Downed = true;
                CrashWindow crash = RegisterCrashWindow(flight, heli);
                settlingCrash = crash;
                EventCore?.Call("BeginRewardSpawn", EventTag);
                NextTick(() =>
                {
                    if (ReferenceEquals(settlingCrash, crash)) settlingCrash = null;
                    EventCore?.Call("EndRewardSpawn", EventTag);
                });
            }

            RemoveFlight(flight);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            auxToFlight.Remove(id);
            if (flights.TryGetValue(id, out ActiveFlight flight))
            {
                RemoveFlight(flight);
            }
            if (entity is LootContainer crate)
            {
                pendingCrates.Remove(crate);
            }
        }

        private void OnFireBallSpread(FireBall fire, BaseEntity spread)
        {
            if (flights.Count == 0 || auxToFlight.Count == 0 || fire?.net == null || spread?.net == null) return;
            if (!auxToFlight.TryGetValue(fire.net.ID.Value, out ActiveFlight flight)) return;
            auxToFlight[spread.net.ID.Value] = flight;
            if (spread is FireBall childFire)
            {
                childFire.canMerge = false;
            }
        }

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (entity == null) return;

            if (flights.Count > 0 && (entity is TimedExplosive || entity is FireBall))
            {
                ActiveFlight ownerFlight = ResolveEntityFlight(entity.creatorEntity);
                if (ownerFlight != null && entity.net != null)
                {
                    auxToFlight[entity.net.ID.Value] = ownerFlight;
                    if (entity is FireBall fb)
                    {
                        fb.canMerge = false;
                    }
                }
            }

            if (crashWindows.Count == 0) return;

            bool isCrate = entity is LootContainer && entity.ShortPrefabName != null
                && entity.ShortPrefabName.IndexOf("heli_crate", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isDebris = !isCrate && entity is HelicopterDebris;
            if (!isCrate && !isDebris) return;

            if (IsOtherEventClaimingEntity(entity)) return;

            CrashWindow crash = MatchCrashWindow(entity.transform.position, isCrate);
            if (crash == null) return;

            if (isCrate) crash.CratesLeft--;

            // Keep crate.OwnerID = crash.Owner so ZaoPills.CatalystRewardSource provenance check succeeds.
            entity.OwnerID = crash.Owner;
            EventCore?.Call("ProtectLoot", entity, crash.Looters, settings.LootProtectSeconds,
                EventTag, crash.FlightId, crash.Owner, isCrate);

            if (isDebris && entity is HelicopterDebris debris)
            {
                NextTick(() =>
                {
                    if (debris != null && !debris.IsDestroyed)
                    {
                        debris.OnCooledDown();
                    }
                });
                return;
            }

            if (isCrate && entity is LootContainer crate)
            {
                pendingCrates.Add(crate);
                timer.Once(0.2f, () => FinalizeCrate(crate, crash));
            }
        }

        private void FinalizeCrate(LootContainer crate, CrashWindow crash)
        {
            pendingCrates.Remove(crate);
            if (crate == null || crate.IsDestroyed) return;

            if (crash.Tier.CustomItemsPerCrate > 0 && crash.Tier.Loot != null && crash.Tier.Loot.Count > 0)
            {
                FillCustomLoot(crate, crash.Tier);
            }

            try
            {
                var cardResult = OilRigWaves?.Call("ApplyBossCardTier", crate, "boss_heli", crash.TierKey) as Dictionary<string, object>;
                if (cardResult != null && cardResult.TryGetValue("ok", out object ok) && ok is bool b && !b
                    && cardResult.TryGetValue("error", out object err))
                {
                    PrintWarning("OilRigWaves.ApplyBossCard warning: " + err);
                }
            }
            catch (Exception ex)
            {
                PrintWarning("OilRigWaves.ApplyBossCard failed: " + ex.Message);
            }

            try
            {
                ZaoPills?.Call("ApplyBossCatalyst", crate, "heli", crash.FlightId);
            }
            catch (Exception ex)
            {
                PrintWarning("ZaoPills.ApplyBossCatalyst failed: " + ex.Message);
            }

            UnlockAndExtinguishCrate(crate);
            EventCore?.Call("SetLootReady", crate);
        }

        private static void FillCustomLoot(LootContainer crate, TierConfig tier)
        {
            if (crate?.inventory == null) return;

            int totalWeight = 0;
            foreach (LootEntry entry in tier.Loot)
            {
                if (entry != null && entry.Weight > 0 && !string.IsNullOrEmpty(entry.Shortname))
                {
                    totalWeight += entry.Weight;
                }
            }
            if (totalWeight <= 0) return;

            crate.inventory.Clear();
            ItemManager.DoRemoves();

            for (int i = 0; i < tier.CustomItemsPerCrate; i++)
            {
                int roll = UnityEngine.Random.Range(0, totalWeight);
                LootEntry chosen = null;
                foreach (LootEntry entry in tier.Loot)
                {
                    if (entry == null || entry.Weight <= 0 || string.IsNullOrEmpty(entry.Shortname)) continue;
                    roll -= entry.Weight;
                    if (roll < 0)
                    {
                        chosen = entry;
                        break;
                    }
                }
                if (chosen == null) continue;

                int min = Math.Max(1, chosen.MinAmount);
                int max = Math.Max(min, chosen.MaxAmount);
                int amount = UnityEngine.Random.Range(min, max + 1);
                Item item = ItemManager.CreateByName(chosen.Shortname, amount);
                if (item != null && !item.MoveToContainer(crate.inventory))
                {
                    item.Remove();
                }
            }
        }

        private static void UnlockAndExtinguishCrate(LootContainer crate)
        {
            if (crate == null || crate.IsDestroyed) return;

            if (crate is LockedByEntCrate locked)
            {
                locked.SetLockingEnt(null);
            }

            if (crate.children != null && crate.children.Count > 0)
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

        #region Helpers

        private ActiveFlight ResolveSourceFlight(HitInfo hit)
        {
            if (hit == null || flights.Count == 0) return null;
            return ResolveEntityFlight(hit.Initiator) ?? ResolveEntityFlight(hit.WeaponPrefab);
        }

        private ActiveFlight ResolveEntityFlight(BaseEntity entity)
        {
            if (entity == null || flights.Count == 0) return null;
            BaseEntity current = entity;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null)
                {
                    ulong id = current.net.ID.Value;
                    if (current is PatrolHelicopter && flights.TryGetValue(id, out ActiveFlight flight))
                    {
                        return flight;
                    }
                    if (auxToFlight.Count > 0 && auxToFlight.TryGetValue(id, out ActiveFlight auxFlight))
                    {
                        return auxFlight;
                    }
                }
                BaseEntity next = current.creatorEntity ?? current.GetParentEntity();
                if (ReferenceEquals(next, current)) break;
                current = next;
            }
            return null;
        }

        private static bool IsHeliInternalGenericDamage(HitInfo hit)
        {
            return hit != null
                && hit.Initiator == null
                && hit.InitiatorPlayer == null
                && hit.Weapon == null
                && hit.WeaponPrefab == null
                && !hit.UseProtection
                && hit.damageTypes != null
                && hit.damageTypes.GetMajorityDamageType() == Rust.DamageType.Generic;
        }

        private bool IsOtherEventClaimingEntity(BaseEntity entity)
        {
            if (EventCore != null && EventCore.IsLoaded)
            {
                if (EventCore.Call("IsOtherEventSpawningRewards", EventTag) is bool spawning && spawning) return true;
                if (EventCore.Call("IsEventEntity", entity) is bool owned && owned) return true;
            }
            return false;
        }

        private CrashWindow MatchCrashWindow(Vector3 position, bool isCrate)
        {
            if (settlingCrash != null && (!isCrate || settlingCrash.CratesLeft > 0))
            {
                return settlingCrash;
            }

            float now = Time.realtimeSinceStartup;
            CrashWindow best = null;
            float bestDist = 110f;

            for (int i = 0; i < crashWindows.Count; i++)
            {
                CrashWindow candidate = crashWindows[i];
                if (candidate.ExpiresAt <= now) continue;
                if (isCrate && candidate.CratesLeft <= 0) continue;

                float dist = Vector3.Distance(position, candidate.Position);
                if (dist <= bestDist)
                {
                    bestDist = dist;
                    best = candidate;
                }
            }
            return best;
        }

        private static bool IsCurrentMember(ActiveFlight flight, ulong playerId)
        {
            if (flight == null || playerId == 0) return false;
            ulong ownerId = flight.Owner;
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
            if (player?.inventory == null || item == null) return false;
            int itemId = item.info?.itemid ?? 0;
            int amt = item.amount;
            string bannerName = skinToTier.TryGetValue(item.skin, out string key) && settings.Tiers.TryGetValue(key, out TierConfig tier)
                ? Msg(player, "SignalBanner", TierDisplayName(player, tier))
                : item.name ?? string.Empty;

            bool stored = player.inventory.GiveItem(item);
            if (!stored && !item.IsRemoved() && item.amount > 0)
            {
                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                if (wearBackpack != null)
                {
                    stored = item.MoveToContainer(wearBackpack);
                }
            }

            if (stored && itemId != 0 && player.IsConnected)
            {
                player.Command("note.inv", itemId, amt, bannerName, (int)BaseEntity.GiveItemReason.PickedUp);
            }
            return stored;
        }

        private void RefundSignalImmediateOrQueue(ulong userId, string tierKey)
        {
            if (userId == 0 || string.IsNullOrEmpty(tierKey)) return;
            BasePlayer player = BasePlayer.FindByID(userId);
            if (player != null && player.IsConnected && !player.IsDead() && !player.IsWounded() && HasFreeSlot(player))
            {
                Item item = CreateSignal(tierKey);
                if (item != null && TryGiveSignalToPlayer(player, item))
                {
                    return;
                }
                item?.Remove();
            }

            if (data != null && !dataLoadFailed)
            {
                if (!data.PendingRefunds.TryGetValue(userId, out List<string> queue))
                {
                    queue = new List<string>();
                    data.PendingRefunds[userId] = queue;
                }
                queue.Add(tierKey);
                dirty = true;
            }
        }

        private void ClaimPendingRefunds(BasePlayer player)
        {
            if (data?.PendingRefunds == null || !data.PendingRefunds.TryGetValue(player.userID, out List<string> queue) || queue.Count == 0)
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

        private int GiveSignals(BasePlayer player, string tierKey, int count)
        {
            if (player?.inventory == null || count <= 0) return 0;
            int given = 0;
            int storedCount = 0;
            int bannerItemId = 0;
            string bannerName = string.Empty;
            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;

            for (int i = 0; i < count; i++)
            {
                Item item = CreateSignal(tierKey);
                if (item == null) break;

                if (bannerItemId == 0 && item.info != null)
                {
                    bannerItemId = item.info.itemid;
                    // The item name is part of the shop identity. Only translate the recipient's banner.
                    bannerName = Msg(player, "SignalBanner", TierDisplayName(player, settings.Tiers[tierKey]));
                }

                bool stored = player.inventory.GiveItem(item);
                if (!stored && wearBackpack != null && !item.IsRemoved() && item.amount > 0)
                {
                    stored = item.MoveToContainer(wearBackpack);
                }
                if (stored)
                {
                    storedCount++;
                }
                else if (!item.IsRemoved() && item.amount > 0)
                {
                    item.Drop(player.transform.position + Vector3.up * 0.25f, Vector3.up * 0.5f);
                }
                given++;
            }

            if (storedCount > 0 && bannerItemId != 0 && player.IsConnected)
            {
                player.Command("note.inv", bannerItemId, storedCount, bannerName, (int)BaseEntity.GiveItemReason.PickedUp);
            }
            return given;
        }

        private long GetCooldownUntil(ulong userId, string tierKey)
        {
            if (data?.Cooldowns != null
                && data.Cooldowns.TryGetValue(userId, out Dictionary<string, long> perTier)
                && perTier.TryGetValue(tierKey, out long until))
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

            if (!data.Cooldowns.TryGetValue(userId, out Dictionary<string, long> perTier))
            {
                perTier = new Dictionary<string, long>(StringComparer.Ordinal);
                data.Cooldowns[userId] = perTier;
            }
            perTier[tierKey] = until;
            dirty = true;
        }

        private void PruneExpiredCooldowns()
        {
            long now = NowUnix();
            var emptyPlayers = new List<ulong>();
            foreach (KeyValuePair<ulong, Dictionary<string, long>> playerEntry in data.Cooldowns)
            {
                var expiredTiers = new List<string>();
                foreach (KeyValuePair<string, long> tierEntry in playerEntry.Value)
                {
                    if (tierEntry.Value <= now) expiredTiers.Add(tierEntry.Key);
                }
                foreach (string t in expiredTiers)
                {
                    playerEntry.Value.Remove(t);
                    dirty = true;
                }
                if (playerEntry.Value.Count == 0) emptyPlayers.Add(playerEntry.Key);
            }
            foreach (ulong id in emptyPlayers) data.Cooldowns.Remove(id);
        }

        private static object CancelDamage(HitInfo hit)
        {
            hit.damageTypes.Clear();
            hit.DidHit = false;
            hit.DoHitEffects = false;
            return true;
        }

        private static long NowUnix()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        #endregion
    }
}
