using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("FurnaceProgression", "OWALabuy", "1.0.0")]
    [Description("Configurable per-facility furnace progression with portable identities.")]
    public sealed class FurnaceProgression : RustPlugin
    {
        private const string MarkerPrefix = "furnaceprogression:1:";
        private const string PatchId = "owalabuy.furnaceprogression.pickup";
        private const string RemoverRefundKey = "furnaceprogression.upgraded";
        private const string PanelUi = "FurnaceProgression.Panel";
        private const string EntryUi = "FurnaceProgression.Entry";
        private const int UiWidth = 760;
        private const int UiHeight = 500;
        private const int UiRowHeight = 124;
        private const int UiRowGap = 12;
        private const int MaxUnitsPerTick = 32;
        private const float DirtySaveIntervalSeconds = 30f;

        private static readonly string[] Routes = { "Speed", "Output", "Charcoal" };
        private static readonly HashSet<string> FurnaceInputs = new HashSet<string>(StringComparer.Ordinal)
        {
            "metal.ore", "sulfur.ore", "hq.metal.ore", "can.beans.empty", "can.tuna.empty"
        };
        private static readonly HashSet<string> RefineryInputs = new HashSet<string>(StringComparer.Ordinal)
        {
            "crude.oil"
        };

        [PluginReference]
        private Plugin Economics;

        [PluginReference]
        private Plugin RaidableBases;

        private static FurnaceProgression instance;

        private PluginConfig settings;
        private StoreData data;
        private byte[] hmacKey;
        private Harmony harmony;
        private Timer saveTimer;
        private bool ready;
        private bool dirty;
        private bool dataLoadFailed;

        private readonly Dictionary<ulong, FacilityState> ovens = new Dictionary<ulong, FacilityState>();
        private readonly Dictionary<ulong, UiView> views = new Dictionary<ulong, UiView>();
        private readonly HashSet<ulong> busyPlayers = new HashSet<ulong>();

        #region Config & Models

        private sealed class MaterialCost
        {
            public string Shortname = string.Empty;
            public int Amount = 0;
            public string DisplayName = string.Empty;
        }

        private sealed class LevelConfig
        {
            public string Id = string.Empty;
            public decimal Multiplier = 0m;
            public decimal Coins = 0m;
            public List<MaterialCost> Materials = new List<MaterialCost>();

            [JsonIgnore]
            public string CachedQuote;
        }

        private sealed class FacilityConfig
        {
            public Dictionary<string, List<LevelConfig>> Tracks = new Dictionary<string, List<LevelConfig>>(StringComparer.Ordinal);

            [JsonIgnore]
            public string CachedQuote;
        }

        private sealed class PluginConfig
        {
            public bool Enabled;
            public int SchemaVersion = 1;
            public float InteractionDistance = 3.0f;
            public int MaximumQueuedCommands = 32;
            public Dictionary<string, FacilityConfig> Facilities = new Dictionary<string, FacilityConfig>(StringComparer.Ordinal);
        }

        private sealed class FacilityState
        {
            public string Id = string.Empty;
            public string Kind = string.Empty;
            public string Status = "world";
            public ulong Entity;
            public ulong Owner;
            public ulong Skin;
            public long Revision = 1;
            public long FuelOrdinal;
            public Dictionary<string, string> Levels = new Dictionary<string, string>(StringComparer.Ordinal);
            public Dictionary<string, decimal> Multipliers = new Dictionary<string, decimal>(StringComparer.Ordinal);
            public Dictionary<string, decimal> Fractions = new Dictionary<string, decimal>(StringComparer.Ordinal);

            [JsonIgnore]
            public float LastCookTime;
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public string Epoch = string.Empty;
            public string Secret = string.Empty;
            public Dictionary<string, FacilityState> Facilities = new Dictionary<string, FacilityState>(StringComparer.Ordinal);
        }

        private sealed class UiView
        {
            public BaseOven Oven;
            public string Nonce;
            public string FacilityQuote;
            public readonly Dictionary<string, string> LevelQuotes = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class CookInputPlan
        {
            public Item Item;
            public CookableItemInfo Recipe;
            public string Key;
            public int Units;
            public float NextCookTimeLeft;
        }

        private sealed class OutputGrant
        {
            public ItemDefinition Definition;
            public int Amount;
        }

        protected override void LoadDefaultConfig()
        {
            // Never hardcode economy curves in source; configure per-server in carbon/configs/FurnaceProgression.json.
            settings = new PluginConfig
            {
                Enabled = false,
                SchemaVersion = 1,
                InteractionDistance = 3.0f,
                MaximumQueuedCommands = 32,
                Facilities = new Dictionary<string, FacilityConfig>(StringComparer.Ordinal)
            };
            BuildConfigQuoteCache(settings);
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<PluginConfig>();
                if (!ValidateConfig(settings, out string reason))
                {
                    PrintError("Invalid FurnaceProgression config (" + reason + "); plugin disabled.");
                    settings = new PluginConfig { Enabled = false };
                }
            }
            catch (Exception ex)
            {
                PrintError("Failed to read FurnaceProgression config; plugin disabled: " + ex.Message);
                settings = new PluginConfig { Enabled = false };
            }
            BuildConfigQuoteCache(settings);
        }

        private static void BuildConfigQuoteCache(PluginConfig cfg)
        {
            if (cfg?.Facilities == null) return;
            foreach (FacilityConfig facility in cfg.Facilities.Values)
            {
                if (facility == null) continue;
                facility.CachedQuote = JsonConvert.SerializeObject(facility);
                if (facility.Tracks == null) continue;
                foreach (List<LevelConfig> levels in facility.Tracks.Values)
                {
                    if (levels == null) continue;
                    for (int i = 0; i < levels.Count; i++)
                    {
                        if (levels[i] != null)
                        {
                            levels[i].CachedQuote = JsonConvert.SerializeObject(levels[i]);
                        }
                    }
                }
            }
        }

        private static bool ValidateConfig(PluginConfig cfg, out string reason)
        {
            reason = null;
            if (cfg == null || cfg.Facilities == null)
            {
                reason = "missing root fields";
                return false;
            }
            if (cfg.SchemaVersion != 1)
            {
                reason = "unsupported SchemaVersion";
                return false;
            }
            if (float.IsNaN(cfg.InteractionDistance) || float.IsInfinity(cfg.InteractionDistance)
                || cfg.InteractionDistance < 1f || cfg.InteractionDistance > 5f)
            {
                reason = "InteractionDistance must be in [1, 5]";
                return false;
            }
            if (cfg.MaximumQueuedCommands < 1 || cfg.MaximumQueuedCommands > 128)
            {
                reason = "MaximumQueuedCommands must be in [1, 128]";
                return false;
            }

            string[] requiredKinds = { "furnace", "furnace.large", "small.oil.refinery" };
            if (cfg.Facilities.Count > requiredKinds.Length)
            {
                reason = "unexpected facility count";
                return false;
            }

            if (cfg.Enabled)
            {
                foreach (string kind in requiredKinds)
                {
                    if (!cfg.Facilities.ContainsKey(kind))
                    {
                        reason = "missing required facility " + kind;
                        return false;
                    }
                }
            }

            foreach (KeyValuePair<string, FacilityConfig> pair in cfg.Facilities)
            {
                if (CanonicalKind(pair.Key) != pair.Key || pair.Value?.Tracks == null)
                {
                    reason = "invalid facility key " + pair.Key;
                    return false;
                }

                foreach (string route in Routes)
                {
                    if (!pair.Value.Tracks.TryGetValue(route, out List<LevelConfig> levels) || levels == null || (cfg.Enabled && levels.Count == 0))
                    {
                        reason = "missing track " + pair.Key + "." + route;
                        return false;
                    }

                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    decimal prevMult = 1m;
                    foreach (LevelConfig level in levels)
                    {
                        if (level == null || string.IsNullOrWhiteSpace(level.Id) || level.Id.Length > 32 || !ids.Add(level.Id))
                        {
                            reason = "invalid level id in " + pair.Key + "." + route;
                            return false;
                        }
                        if (level.Multiplier <= 1m || level.Multiplier > 1000m || level.Multiplier < prevMult
                            || decimal.Round(level.Multiplier, 4) != level.Multiplier)
                        {
                            reason = "invalid multiplier in " + pair.Key + "." + route + "." + level.Id;
                            return false;
                        }
                        prevMult = level.Multiplier;

                        if (level.Coins < 0m || level.Coins > 1000000000m || decimal.Round(level.Coins, 2) != level.Coins)
                        {
                            reason = "invalid coins in " + pair.Key + "." + route + "." + level.Id;
                            return false;
                        }
                        if (level.Materials == null || level.Materials.Count > 3 || (level.Coins == 0m && level.Materials.Count == 0))
                        {
                            reason = "invalid materials in " + pair.Key + "." + route + "." + level.Id;
                            return false;
                        }

                        var mats = new HashSet<string>(StringComparer.Ordinal);
                        foreach (MaterialCost mat in level.Materials)
                        {
                            if (mat == null || string.IsNullOrWhiteSpace(mat.Shortname) || !mats.Add(mat.Shortname)
                                || mat.Amount < 1 || mat.Amount > 100000000)
                            {
                                reason = "invalid material cost in " + pair.Key + "." + route + "." + level.Id;
                                return false;
                            }
                            if (!string.IsNullOrEmpty(mat.DisplayName) && mat.DisplayName.Length > 24)
                            {
                                reason = "DisplayName too long in " + pair.Key + "." + route + "." + level.Id;
                                return false;
                            }
                        }
                    }
                }
            }

            return true;
        }

        #endregion

        #region Persistence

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
                    PrintError("Failed to read existing FurnaceProgression data (write-lock active, plugin disabled): " + ex.Message);
                    return false;
                }

                if (loaded == null)
                {
                    dataLoadFailed = true;
                    ready = false;
                    PrintError("Existing FurnaceProgression data deserialized to null (write-lock active, plugin disabled).");
                    return false;
                }

                bool sameWipe = !string.IsNullOrEmpty(wipeId)
                    && loaded.WipeId == wipeId
                    && loaded.Seed == World.Seed
                    && loaded.WorldSize == World.Size
                    && !string.IsNullOrEmpty(loaded.Epoch)
                    && !string.IsNullOrEmpty(loaded.Secret);

                if (sameWipe)
                {
                    try
                    {
                        hmacKey = Convert.FromBase64String(loaded.Secret);
                    }
                    catch (Exception ex)
                    {
                        dataLoadFailed = true;
                        ready = false;
                        PrintError("Invalid Secret in FurnaceProgression data (write-lock active, plugin disabled): " + ex.Message);
                        return false;
                    }

                    data = loaded;
                    if (data.Facilities == null)
                    {
                        data.Facilities = new Dictionary<string, FacilityState>(StringComparer.Ordinal);
                    }
                    return true;
                }
            }

            data = CreateFreshStore(wipeId);
            hmacKey = Convert.FromBase64String(data.Secret);
            dirty = true;
            return true;
        }

        private static StoreData CreateFreshStore(string wipeId)
        {
            byte[] keyBytes = new byte[32];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(keyBytes);
            }

            return new StoreData
            {
                WipeId = wipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size,
                Epoch = Guid.NewGuid().ToString("N"),
                Secret = Convert.ToBase64String(keyBytes),
                Facilities = new Dictionary<string, FacilityState>(StringComparer.Ordinal)
            };
        }

        private void SaveStore(bool force = false)
        {
            if (dataLoadFailed || data == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save FurnaceProgression data: " + ex.Message);
            }
        }

        private void RebindWorldOvens()
        {
            ovens.Clear();
            float now = Time.realtimeSinceStartup;
            var staleIds = new List<string>();

            foreach (FacilityState state in data.Facilities.Values)
            {
                if (state == null || state.Status != "world") continue;
                if (state.Entity == 0)
                {
                    staleIds.Add(state.Id);
                    continue;
                }

                BaseOven oven = BaseNetworkable.serverEntities.Find(new NetworkableId(state.Entity)) as BaseOven;
                if (oven == null || oven.IsDestroyed || CanonicalKind(oven.ShortPrefabName) != state.Kind)
                {
                    staleIds.Add(state.Id);
                    continue;
                }

                state.LastCookTime = now;
                ovens[state.Entity] = state;
            }

            if (staleIds.Count > 0)
            {
                foreach (string id in staleIds)
                {
                    data.Facilities.Remove(id);
                }
                dirty = true;
            }
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "Furnace Upgrades",
                ["Subtitle"] = "Uses your Cat Coins and materials from your main inventory.",
                ["Oven.furnace"] = "Furnace",
                ["Oven.legacy.furnace"] = "Legacy Furnace",
                ["Oven.furnace.large"] = "Large Furnace",
                ["Oven.industrial.furnace.large"] = "Large Industrial Furnace",
                ["Oven.small.oil.refinery"] = "Small Oil Refinery",
                ["Upgrade"] = "Upgrade",
                ["Max"] = "Maxed",
                ["Speed"] = "Speed",
                ["Output"] = "Output",
                ["Charcoal"] = "Charcoal",
                ["Multiplier"] = "{0}x",
                ["Coins"] = "{0} Cat Coins",
                ["Unavailable"] = "Upgrade panel unavailable. Contact staff.",
                ["NeedsReview"] = "This facility is locked for staff review.",
                ["QueueBusy"] = "Too many upgrades queued. Try again shortly.",
                ["Consolidate"] = "Stack your materials together and retry.",
                ["MaterialsMissing"] = "Not enough materials in your main inventory.",
                ["EconomyOffline"] = "Economy unavailable. Try again shortly.",
                ["NotEnoughCoins"] = "Not enough Cat Coins.",
                ["SaveFailed"] = "Failed to save upgrade. Contact staff.",
                ["PaymentFailed"] = "Payment failed. Try again shortly.",
                ["UpgradeReview"] = "Upgrade pending staff review. Your materials were not taken."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Title"] = "炉具升级",
                ["Subtitle"] = "消耗本人猫币与主背包材料",
                ["Oven.furnace"] = "熔炉",
                ["Oven.legacy.furnace"] = "古法熔炉",
                ["Oven.furnace.large"] = "大型熔炉",
                ["Oven.industrial.furnace.large"] = "大型工业熔炉",
                ["Oven.small.oil.refinery"] = "小型炼油厂",
                ["Upgrade"] = "升级",
                ["Max"] = "满级",
                ["Speed"] = "速度",
                ["Output"] = "成品得率",
                ["Charcoal"] = "木炭得率",
                ["Multiplier"] = "{0} 倍",
                ["Coins"] = "{0} 猫币",
                ["Unavailable"] = "炉具升级暂不可用，请联系管理员。",
                ["NeedsReview"] = "这台炉具待管理员核对，暂无法升级。",
                ["QueueBusy"] = "队列忙，稍后再点。",
                ["Consolidate"] = "先把背包里的同类材料合堆再试。",
                ["MaterialsMissing"] = "主背包材料不够。",
                ["EconomyOffline"] = "经济系统暂不可用，请稍后再试。",
                ["NotEnoughCoins"] = "猫币不足。",
                ["SaveFailed"] = "保存失败，请联系管理员。",
                ["PaymentFailed"] = "扣款失败，稍后再试。",
                ["UpgradeReview"] = "升级异常待核对，先别动背包材料。"
            };

            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Title"] = "Улучшение печи",
                ["Subtitle"] = "Котокоины списываются со счёта, материалы — из основного инвентаря.",
                ["Oven.furnace"] = "Печь",
                ["Oven.legacy.furnace"] = "Старая печь",
                ["Oven.furnace.large"] = "Большая печь",
                ["Oven.industrial.furnace.large"] = "Большая промышленная печь",
                ["Oven.small.oil.refinery"] = "Малый НПЗ",
                ["Upgrade"] = "Улучшить",
                ["Max"] = "Макс.",
                ["Speed"] = "Скорость",
                ["Output"] = "Выход продукции",
                ["Charcoal"] = "Выход древесного угля",
                ["Multiplier"] = "×{0}",
                ["Coins"] = "Котокоины: {0}",
                ["Unavailable"] = "Панель улучшения недоступна. Обратитесь к администрации.",
                ["NeedsReview"] = "Печь на проверке у администрации, улучшение заблокировано.",
                ["QueueBusy"] = "Очередь занята. Попробуйте чуть позже.",
                ["Consolidate"] = "Сложите одинаковые ресурсы в стаки и повторите.",
                ["MaterialsMissing"] = "Не хватает материалов в основном инвентаре.",
                ["EconomyOffline"] = "Экономика недоступна. Попробуйте позже.",
                ["NotEnoughCoins"] = "Недостаточно котомонет.",
                ["SaveFailed"] = "Не удалось сохранить улучшение. Обратитесь к администрации.",
                ["PaymentFailed"] = "Ошибка оплаты. Попробуйте позже.",
                ["UpgradeReview"] = "Нужна проверка администратора. Пока оставьте материалы в инвентаре."
            };

            lang.RegisterMessages(ru, this, "ru");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            string format = lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
            if (args == null || args.Length == 0) return format;
            return string.Format(CultureInfo.InvariantCulture, format, args);
        }

        #endregion

        #region Lifecycle & Hooks

        private void OnServerInitialized()
        {
            instance = this;

            if (settings == null || !settings.Enabled)
            {
                ready = false;
                return;
            }

            foreach (FacilityConfig facility in settings.Facilities.Values)
            {
                foreach (List<LevelConfig> levels in facility.Tracks.Values)
                {
                    foreach (LevelConfig level in levels)
                    {
                        foreach (MaterialCost mat in level.Materials)
                        {
                            if (ItemManager.FindItemDefinition(mat.Shortname) == null)
                            {
                                PrintError("Unknown material shortname in config: " + mat.Shortname + "; plugin disabled.");
                                ready = false;
                                return;
                            }
                        }
                    }
                }
            }

            if (!LoadStore() || dataLoadFailed)
            {
                ready = false;
                return;
            }

            RebindWorldOvens();
            InstallPickupPatch();

            saveTimer = timer.Every(DirtySaveIntervalSeconds, () => SaveStore(false));
            ready = true;
            SaveStore(false);
        }

        private void OnNewSave(string filename)
        {
            if (dataLoadFailed || data == null) return;
            ovens.Clear();
            data = CreateFreshStore(SaveRestore.WipeId ?? string.Empty);
            hmacKey = Convert.FromBase64String(data.Secret);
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
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                foreach (BasePlayer player in BasePlayer.activePlayerList)
                {
                    if (player == null) continue;
                    try
                    {
                        CuiHelper.DestroyUi(player, PanelUi);
                        CuiHelper.DestroyUi(player, EntryUi);
                    }
                    catch (Exception ex)
                    {
                        PrintWarning("FurnaceProgression UI cleanup warning: " + ex.Message);
                    }
                }
            }
            finally
            {
                try
                {
                    SaveStore(false);
                }
                catch (Exception ex)
                {
                    PrintError("FurnaceProgression unload save error: " + ex.Message);
                }

                try
                {
                    harmony?.UnpatchAll(PatchId);
                }
                catch (Exception ex)
                {
                    PrintError("FurnaceProgression unpatch error: " + ex.Message);
                }
                harmony = null;

                views.Clear();
                ovens.Clear();
                busyPlayers.Clear();
                instance = null;
            }
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity?.net == null || ovens.Count == 0) return;
            ulong netId = entity.net.ID.Value;
            if (!ovens.TryGetValue(netId, out FacilityState state)) return;

            ovens.Remove(netId);
            if (state.Status == "world")
            {
                data.Facilities.Remove(state.Id);
                dirty = true;
            }

            CloseViewsForOven(netId);
        }

        private void OnOvenStarted(BaseOven oven)
        {
            if (oven?.net == null || ovens.Count == 0) return;
            if (ovens.TryGetValue(oven.net.ID.Value, out FacilityState state))
            {
                state.LastCookTime = Time.realtimeSinceStartup;
            }
        }

        private object OnOvenCook(BaseOven oven, Item fuel)
        {
            if (!ready || oven?.net == null || ovens.Count == 0) return null;
            if (!ovens.TryGetValue(oven.net.ID.Value, out FacilityState state)) return null;

            TickOven(oven, state, fuel);
            return false;
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (!ready || player == null || player.IsNpc) return;
            BaseOven oven = entity as BaseOven;
            if (oven == null || CanonicalKind(oven.ShortPrefabName) == null) return;

            if (!HasAccess(player, oven))
            {
                CloseUi(player);
                return;
            }

            views[player.userID] = new UiView { Oven = oven };
            DrawEntryButton(player);
        }

        private void OnPlayerLootEnd(PlayerLoot inventory)
        {
            BasePlayer player = inventory?.GetComponent<BasePlayer>();
            if (player != null)
            {
                CloseUi(player);
            }
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            if (player != null)
            {
                CloseUi(player);
                busyPlayers.Remove(player.userID);
            }
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player != null)
            {
                CloseUi(player);
            }
        }

        #endregion

        #region Portable Identity, Pickup & RemoverTool Integration

        private void InstallPickupPatch()
        {
            // Minimal cold-path prefix: stamps item.text right before hammer-pickup GiveItem
            // so StackManager cannot merge an upgraded furnace into a plain furnace stack.
            harmony = new Harmony(PatchId);
            var target = AccessTools.Method(typeof(BaseCombatEntity), "OnPickedUpPreItemMove", new[] { typeof(Item), typeof(BasePlayer) });
            var prefix = AccessTools.Method(typeof(FurnaceProgression), nameof(OnPickedUpPreItemMovePrefix));
            if (target != null && prefix != null)
            {
                harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            }
            else
            {
                PrintWarning("Could not patch BaseCombatEntity.OnPickedUpPreItemMove; hammer pickup identity preservation disabled.");
            }
        }

        private static void OnPickedUpPreItemMovePrefix(BaseCombatEntity __instance, Item createdItem, BasePlayer player)
        {
            FurnaceProgression plugin = instance;
            if (plugin == null || !plugin.ready || createdItem == null || __instance?.net == null) return;

            ulong netId = __instance.net.ID.Value;
            if (!plugin.ovens.TryGetValue(netId, out FacilityState state)) return;

            plugin.PackFacility(netId, state, createdItem, __instance.skinID);
        }

        private void PackFacility(ulong netId, FacilityState state, Item carrierItem, ulong skinId)
        {
            ovens.Remove(netId);
            CloseViewsForOven(netId);

            state.Status = "packed";
            state.Entity = 0;
            state.Skin = skinId;
            state.Revision++;
            dirty = true;

            carrierItem.skin = skinId;
            carrierItem.text = SignToken(state);
            carrierItem.MarkDirty();
        }

        // Native RemoverTool hooks: zero private reflection or Harmony required.
        private object OnRemovableEntityInfo(BaseEntity entity, BasePlayer player)
        {
            if (!ready || entity?.net == null || !ovens.TryGetValue(entity.net.ID.Value, out FacilityState state)) return null;

            string shortname = CarrierShortname(entity as BaseOven, state.Kind);
            string displayName = Msg(player, "Oven." + shortname);

            return new Dictionary<string, object>
            {
                ["DisplayName"] = displayName,
                ["Refund"] = new Dictionary<string, object>
                {
                    [RemoverRefundKey] = new Dictionary<string, object>
                    {
                        ["Amount"] = 1,
                        ["SkinId"] = (long)entity.skinID,
                        ["DisplayName"] = displayName
                    }
                }
            };
        }

        private object OnRemovableEntityGiveRefund(BaseEntity entity, BasePlayer player, string itemName, int amount, long skinId)
        {
            if (itemName != RemoverRefundKey) return null;
            if (!ready || entity?.net == null || player == null) return false;
            if (!ovens.TryGetValue(entity.net.ID.Value, out FacilityState state)) return false;

            string shortname = CarrierShortname(entity as BaseOven, state.Kind);
            ulong skin = skinId > 0 ? (ulong)skinId : entity.skinID;
            Item item = ItemManager.CreateByName(shortname, 1, skin);
            if (item == null) return false;

            PackFacility(entity.net.ID.Value, state, item, skin);
            GiveOrDrop(player, item);
            return null;
        }

        private void OnNormalRemovedEntity(BasePlayer player, BaseEntity entity)
        {
            // Fallback in case RemoverTool completed a normal remove with refund disabled.
            if (!ready || entity?.net == null || player == null) return;
            if (!ovens.TryGetValue(entity.net.ID.Value, out FacilityState state)) return;

            string shortname = CarrierShortname(entity as BaseOven, state.Kind);
            Item item = ItemManager.CreateByName(shortname, 1, entity.skinID);
            if (item == null) return;

            PackFacility(entity.net.ID.Value, state, item, entity.skinID);
            GiveOrDrop(player, item);
        }

        private object CanAdminRemove(BasePlayer player, BaseEntity entity, string removeType)
        {
            if (!ready || entity?.net == null || !ovens.ContainsKey(entity.net.ID.Value)) return null;
            return false;
        }

        private object CanBuild(Planner planner, Construction prefab, Construction.Target target)
        {
            Item item = planner?.GetItem();
            if (!IsMarkedItem(item)) return null;

            if (!ready || !TryValidatePackedToken(item, out FacilityState state))
            {
                BasePlayer player = planner?.GetOwnerPlayer();
                if (player != null)
                {
                    SendReply(player, Msg(player, "Unavailable"));
                }
                return false;
            }

            return null;
        }

        private void OnEntityBuilt(Planner planner, GameObject go)
        {
            Item item = planner?.GetItem();
            if (!ready || !IsMarkedItem(item) || go == null) return;

            BaseOven oven = go.ToBaseEntity() as BaseOven;
            if (oven?.net == null) return;

            if (!TryValidatePackedToken(item, out FacilityState state)) return;
            if (CanonicalKind(oven.ShortPrefabName) != state.Kind) return;

            state.Status = "world";
            state.Entity = oven.net.ID.Value;
            state.Owner = oven.OwnerID;
            state.Skin = oven.skinID;
            state.Revision++;
            state.LastCookTime = Time.realtimeSinceStartup;
            ovens[state.Entity] = state;
            dirty = true;
        }

        private object OnMaxStackable(Item item)
        {
            return IsMarkedItem(item) ? (object)1 : null;
        }

        private object CanStackItem(Item item, Item targetItem)
        {
            return IsMarkedItem(item) || IsMarkedItem(targetItem) ? (object)false : null;
        }

        private object CanCombineDroppedItem(DroppedItem item, DroppedItem targetItem)
        {
            return IsMarkedItem(item?.item) || IsMarkedItem(targetItem?.item) ? (object)false : null;
        }

        private object OnItemAction(Item item, string action, BasePlayer player)
        {
            if (!IsMarkedItem(item)) return null;
            if (string.Equals(action, "drop", StringComparison.OrdinalIgnoreCase)) return null;
            return false;
        }

        private object CanRecycle(Recycler recycler, Item item)
        {
            return IsMarkedItem(item) ? (object)false : null;
        }

        private object CanBeRecycled(Item item, Recycler recycler)
        {
            return IsMarkedItem(item) ? (object)false : null;
        }

        private object OnItemRecycle(Item item, Recycler recycler)
        {
            return IsMarkedItem(item) ? (object)false : null;
        }

        private object OnItemSkinChange(int skinId, Item item, RepairBench bench, BasePlayer player)
        {
            return IsMarkedItem(item) ? (object)false : null;
        }

        private static bool IsMarkedItem(Item item)
        {
            return item != null && !string.IsNullOrEmpty(item.text)
                && item.text.StartsWith(MarkerPrefix, StringComparison.Ordinal);
        }

        private string SignToken(FacilityState state)
        {
            string body = MarkerPrefix + data.Epoch + ":" + state.Id + ":" + state.Revision.ToString(CultureInfo.InvariantCulture);
            string sig = ComputeHmac(body);
            return body + ":" + sig;
        }

        private bool TryValidatePackedToken(Item item, out FacilityState state)
        {
            state = null;
            if (!IsMarkedItem(item) || data == null || hmacKey == null) return false;

            string[] parts = item.text.Split(':');
            if (parts.Length != 6 || parts[0] != "furnaceprogression" || parts[1] != "1") return false;
            if (parts[2] != data.Epoch) return false;

            string facilityId = parts[3];
            if (!long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out long rev)) return false;

            string body = MarkerPrefix + parts[2] + ":" + facilityId + ":" + parts[4];
            if (!FixedTimeEquals(ComputeHmac(body), parts[5])) return false;

            if (!data.Facilities.TryGetValue(facilityId, out FacilityState candidate)) return false;
            if (candidate.Status != "packed" || candidate.Revision != rev) return false;
            if (CanonicalKind(item.info?.shortname) != candidate.Kind) return false;

            state = candidate;
            return true;
        }

        private string ComputeHmac(string text)
        {
            using (var hmac = new HMACSHA256(hmacKey))
            {
                return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(text)));
            }
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        private static void GiveOrDrop(BasePlayer player, Item item)
        {
            if (player?.inventory == null || item == null) return;
            int originalAmt = item.amount;
            int itemId = item.info?.itemid ?? 0;
            string itemName = item.name ?? string.Empty;

            bool stored = player.inventory.GiveItem(item);
            if (!stored && !item.IsRemoved() && item.amount > 0)
            {
                ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
                if (wearBackpack != null)
                {
                    stored = item.MoveToContainer(wearBackpack);
                }
            }

            int given = (stored || item.IsRemoved() || item.amount <= 0)
                ? originalAmt
                : Math.Max(0, originalAmt - item.amount);

            if (!stored && !item.IsRemoved() && item.amount > 0)
            {
                item.Drop(player.transform.position + Vector3.up * 0.25f, Vector3.up * 0.5f);
            }

            if (given > 0 && itemId != 0 && player.IsConnected)
            {
                player.Command("note.inv", itemId, given, itemName, (int)BaseEntity.GiveItemReason.PickedUp);
            }
        }

        #endregion

        #region Smelting, Fuel & Charcoal Engine

        private void TickOven(BaseOven oven, FacilityState state, Item fuel)
        {
            if (oven == null || oven.IsDestroyed || oven.inventory == null) return;

            if (fuel == null || !IsPlainItem(fuel) || fuel.info.shortname != "wood"
                || fuel.position < 0 || fuel.position >= oven.fuelSlots)
            {
                oven.StopCooking();
                return;
            }

            ItemModBurnable burn = fuel.info.ItemModBurnable;
            if (burn == null || burn.fuelAmount <= 0f)
            {
                oven.StopCooking();
                return;
            }

            float now = Time.realtimeSinceStartup;
            double elapsed = state.LastCookTime > 0f ? Math.Min(2.0, Math.Max(0.05, now - state.LastCookTime)) : 0.5;
            state.LastCookTime = now;

            decimal speed = GetMultiplier(state, "Speed");
            decimal outputGain = GetMultiplier(state, "Output");
            decimal charcoalGain = GetMultiplier(state, "Charcoal");

            double burnRate = oven.inventory.temperature / 200.0;
            if (burnRate <= 0d)
            {
                oven.StopCooking();
                return;
            }

            // Collect eligible plain input stacks in input slots.
            HashSet<string> allowedInputs = state.Kind == "small.oil.refinery" ? RefineryInputs : FurnaceInputs;
            int inputStart = oven.fuelSlots;
            int inputEnd = oven.fuelSlots + oven.inputSlots;
            var inputs = new List<CookInputPlan>();
            double minCookTime = double.MaxValue;

            foreach (Item item in oven.inventory.itemList)
            {
                if (item == null || item.amount <= 0) continue;
                if (item.position < inputStart || item.position >= inputEnd) continue;
                if (!IsPlainItem(item) || !allowedInputs.Contains(item.info.shortname)) continue;

                CookableItemInfo recipe = item.info.ItemModCookable;
                if (recipe == null || recipe.becomeOnCooked == null || recipe.cookTime <= 0f || recipe.amountOfBecome <= 0) continue;

                inputs.Add(new CookInputPlan
                {
                    Item = item,
                    Recipe = recipe,
                    Key = item.info.shortname
                });
                if (recipe.cookTime < minCookTime)
                {
                    minCookTime = recipe.cookTime;
                }
            }

            if (inputs.Count >= MaxUnitsPerTick) return;

            double initialFuel = fuel.fuel > 0f ? fuel.fuel : burn.fuelAmount;
            double availableFuel = initialFuel + (Math.Min(fuel.amount, MaxUnitsPerTick) - 1) * burn.fuelAmount;
            double dt = Math.Min(elapsed, availableFuel / (burnRate * (double)speed));

            if (inputs.Count > 0 && oven.smeltSpeed > 0f)
            {
                double maxCookDt = (MaxUnitsPerTick - inputs.Count) * minCookTime / (oven.smeltSpeed * (double)speed);
                dt = Math.Min(dt, maxCookDt);
            }

            if (dt <= 1e-6) return;

            // Simulate state transitions on temp copies so an output-full abort leaves everything untouched.
            var tempFractions = new Dictionary<string, decimal>(state.Fractions, StringComparer.Ordinal);
            long tempFuelOrdinal = state.FuelOrdinal;

            // 1. Fuel consumption and charcoal byproduct.
            double fuelNeed = dt * burnRate * (double)speed;
            double remainingFuel = initialFuel;
            int remainingFuelItems = fuel.amount;
            int burnedWood = 0;
            int charcoalProduced = 0;

            while (fuelNeed > 1e-9 && remainingFuelItems > 0 && burnedWood < MaxUnitsPerTick)
            {
                double use = Math.Min(fuelNeed, remainingFuel);
                remainingFuel -= use;
                fuelNeed -= use;

                if (remainingFuel <= 1e-7)
                {
                    remainingFuelItems--;
                    burnedWood++;
                    tempFuelOrdinal++;
                    remainingFuel = remainingFuelItems > 0 ? burn.fuelAmount : 0d;

                    if (oven.allowByproductCreation && burn.byproductItem != null)
                    {
                        double roll = DeterministicRoll(state.Id, tempFuelOrdinal);
                        if (roll > burn.byproductChance)
                        {
                            charcoalProduced += AccumulateWhole(tempFractions, "charcoal", burn.byproductAmount * charcoalGain);
                        }
                    }
                }
            }

            // 2. Parallel per-stack cooking (matches vanilla BaseOven.IncreaseCookTime).
            var outputsByShortname = new Dictionary<string, OutputGrant>(StringComparer.Ordinal);
            if (inputs.Count > 0 && oven.smeltSpeed > 0f)
            {
                double perStackTime = dt * oven.smeltSpeed * (double)speed / inputs.Count;
                var cookedPerRecipe = new Dictionary<string, int>(StringComparer.Ordinal);
                var recipeDefs = new Dictionary<string, CookableItemInfo>(StringComparer.Ordinal);
                int totalWork = 0;

                foreach (CookInputPlan plan in inputs)
                {
                    float currentLeft = plan.Item.cookTimeLeft;
                    double left = float.IsNaN(currentLeft) || float.IsInfinity(currentLeft) || currentLeft < 0f
                        ? plan.Recipe.cookTime
                        : Math.Min(currentLeft, plan.Recipe.cookTime);

                    left -= perStackTime;
                    int due = left <= 0d ? 1 + (int)Math.Floor(-left / plan.Recipe.cookTime) : 0;
                    int units = Math.Min(plan.Item.amount, Math.Min(due, MaxUnitsPerTick - totalWork));
                    totalWork += units;

                    plan.Units = units;
                    plan.NextCookTimeLeft = due == 0
                        ? (float)Math.Max(0d, left)
                        : (float)(plan.Recipe.cookTime - (-left % plan.Recipe.cookTime));

                    if (units > 0)
                    {
                        cookedPerRecipe.TryGetValue(plan.Key, out int existing);
                        cookedPerRecipe[plan.Key] = existing + units;
                        recipeDefs[plan.Key] = plan.Recipe;
                    }
                }

                foreach (KeyValuePair<string, int> pair in cookedPerRecipe)
                {
                    CookableItemInfo recipe = recipeDefs[pair.Key];
                    int produced = AccumulateWhole(tempFractions, pair.Key, pair.Value * (decimal)recipe.amountOfBecome * outputGain);
                    if (produced <= 0) continue;

                    string outName = recipe.becomeOnCooked.shortname;
                    if (!outputsByShortname.TryGetValue(outName, out OutputGrant grant))
                    {
                        grant = new OutputGrant { Definition = recipe.becomeOnCooked, Amount = 0 };
                        outputsByShortname[outName] = grant;
                    }
                    grant.Amount += produced;
                }
            }

            if (charcoalProduced > 0 && burn.byproductItem != null)
            {
                string charcoalName = burn.byproductItem.shortname;
                if (!outputsByShortname.TryGetValue(charcoalName, out OutputGrant grant))
                {
                    grant = new OutputGrant { Definition = burn.byproductItem, Amount = 0 };
                    outputsByShortname[charcoalName] = grant;
                }
                grant.Amount += charcoalProduced;
            }

            // 3. All-or-nothing output slot fit verification.
            int outputStart = oven.fuelSlots + oven.inputSlots;
            int outputEnd = outputStart + oven.outputSlots;
            if (!CanFitOutputs(oven.inventory, outputStart, outputEnd, outputsByShortname))
            {
                oven.StopCooking();
                return;
            }

            // 4. Commit mutations.
            if (remainingFuelItems <= 0)
            {
                fuel.Remove();
            }
            else
            {
                fuel.amount = remainingFuelItems;
                fuel.fuel = (float)remainingFuel;
                fuel.SetFlag(Item.Flag.OnFire, true);
                fuel.MarkDirty();
            }

            foreach (CookInputPlan plan in inputs)
            {
                if (plan.Units >= plan.Item.amount)
                {
                    plan.Item.Remove();
                }
                else
                {
                    if (plan.Units > 0)
                    {
                        plan.Item.amount -= plan.Units;
                    }
                    plan.Item.cookTimeLeft = plan.NextCookTimeLeft;
                    plan.Item.SetFlag(Item.Flag.Cooking, true);
                    plan.Item.MarkDirty();
                }
            }

            PlaceOutputs(oven.inventory, outputStart, outputEnd, outputsByShortname);

            state.Fractions = tempFractions;
            state.FuelOrdinal = tempFuelOrdinal;
            dirty = true;

            ItemManager.DoRemoves();
            oven.inventory.MarkDirty();
            oven.SendNetworkUpdate();

            if (remainingFuelItems <= 0)
            {
                oven.StopCooking();
            }
        }

        private static bool CanFitOutputs(ItemContainer container, int startSlot, int endSlot, Dictionary<string, OutputGrant> grants)
        {
            if (grants.Count == 0) return true;

            var existingRoom = new Dictionary<int, int>();
            int emptySlots = 0;

            for (int slot = startSlot; slot < endSlot; slot++)
            {
                Item existing = container.GetSlot(slot);
                if (existing == null)
                {
                    emptySlots++;
                    continue;
                }
                if (!IsPlainItem(existing)) continue;

                int maxStack = Math.Max(1, existing.MaxStackable());
                int room = Math.Max(0, maxStack - existing.amount);
                if (room > 0)
                {
                    existingRoom.TryGetValue(existing.info.itemid, out int totalRoom);
                    existingRoom[existing.info.itemid] = totalRoom + room;
                }
            }

            foreach (OutputGrant grant in grants.Values)
            {
                if (grant.Amount <= 0) continue;
                int remaining = grant.Amount;

                if (existingRoom.TryGetValue(grant.Definition.itemid, out int room) && room > 0)
                {
                    int used = Math.Min(room, remaining);
                    existingRoom[grant.Definition.itemid] = room - used;
                    remaining -= used;
                }

                if (remaining > 0)
                {
                    int maxStack = Math.Max(1, grant.Definition.stackable);
                    int neededSlots = (remaining + maxStack - 1) / maxStack;
                    if (neededSlots > emptySlots) return false;
                    emptySlots -= neededSlots;
                }
            }

            return true;
        }

        private static void PlaceOutputs(ItemContainer container, int startSlot, int endSlot, Dictionary<string, OutputGrant> grants)
        {
            foreach (OutputGrant grant in grants.Values)
            {
                int remaining = grant.Amount;
                if (remaining <= 0) continue;

                // First top up existing plain matching stacks.
                for (int slot = startSlot; slot < endSlot && remaining > 0; slot++)
                {
                    Item existing = container.GetSlot(slot);
                    if (existing == null || existing.info.itemid != grant.Definition.itemid || !IsPlainItem(existing)) continue;

                    int maxStack = Math.Max(1, existing.MaxStackable());
                    int add = Math.Min(remaining, Math.Max(0, maxStack - existing.amount));
                    if (add <= 0) continue;

                    existing.amount += add;
                    existing.MarkDirty();
                    remaining -= add;
                }

                // Then place remaining stacks into empty output slots.
                int stackSize = Math.Max(1, grant.Definition.stackable);
                for (int slot = startSlot; slot < endSlot && remaining > 0; slot++)
                {
                    if (container.GetSlot(slot) != null) continue;

                    int chunk = Math.Min(remaining, stackSize);
                    Item created = ItemManager.Create(grant.Definition, chunk);
                    if (created == null) break;

                    if (!created.MoveToContainer(container, slot, false))
                    {
                        created.Remove();
                        break;
                    }
                    remaining -= chunk;
                }
            }
        }

        private static int AccumulateWhole(Dictionary<string, decimal> fractions, string key, decimal value)
        {
            fractions.TryGetValue(key, out decimal carry);
            decimal total = carry + value;
            int whole = (int)decimal.Floor(total);
            decimal remainder = total - whole;
            if (remainder > 0m)
            {
                fractions[key] = remainder;
            }
            else
            {
                fractions.Remove(key);
            }
            return whole;
        }

        private static double DeterministicRoll(string id, long ordinal)
        {
            unchecked
            {
                uint hash = 2166136261u;
                for (int i = 0; i < id.Length; i++)
                {
                    hash = (hash ^ id[i]) * 16777619u;
                }
                ulong lo = (ulong)ordinal;
                for (int i = 0; i < 8; i++)
                {
                    hash = (hash ^ (byte)(lo >> (i * 8))) * 16777619u;
                }
                hash ^= hash >> 16;
                hash *= 0x85ebca6bu;
                hash ^= hash >> 13;
                hash *= 0xc2b2ae35u;
                hash ^= hash >> 16;
                return hash / (double)uint.MaxValue;
            }
        }

        #endregion

        #region Access Control & Upgrade Execution

        private bool HasAccess(BasePlayer player, BaseOven oven)
        {
            if (!ready || player == null || player.IsNpc || !player.IsConnected || player.IsDead()) return false;
            if (oven == null || oven.IsDestroyed || oven.net == null || oven.OwnerID == 0) return false;
            if (CanonicalKind(oven.ShortPrefabName) == null) return false;

            if (oven.OwnerID != player.userID && !AreTeammates(player.userID, oven.OwnerID)) return false;
            if (Vector3.Distance(player.transform.position, oven.transform.position) > settings.InteractionDistance) return false;
            if (!player.CanBuild()) return false;
            if (!ReferenceEquals(player.inventory?.loot?.entitySource, oven)) return false;

            if (RaidableBases != null && RaidableBases.IsLoaded
                && RaidableBases.Call("EventTerritory", oven.transform.position, 0f) is bool inRaid && inRaid)
            {
                return false;
            }

            if (Interface.CallHook("CanLootEntity", player, oven) != null) return false;
            return true;
        }

        private static bool AreTeammates(ulong a, ulong b)
        {
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(a);
            return team?.members != null && team.members.Contains(a) && team.members.Contains(b);
        }

        private void ExecuteUpgrade(BasePlayer player, BaseOven oven, string route, string expectedLevelQuote)
        {
            if (!HasAccess(player, oven))
            {
                CloseUi(player);
                return;
            }

            if (!busyPlayers.Add(player.userID))
            {
                SendReply(player, Msg(player, "QueueBusy"));
                return;
            }

            try
            {
                string kind = CanonicalKind(oven.ShortPrefabName);
                ovens.TryGetValue(oven.net.ID.Value, out FacilityState state);

                LevelConfig next = NextLevel(state, kind, route);
                if (next == null || QuoteLevel(next) != expectedLevelQuote)
                {
                    return;
                }

                ItemContainer main = player.inventory?.containerMain;
                if (main?.itemList == null)
                {
                    SendReply(player, Msg(player, "MaterialsMissing"));
                    return;
                }

                // Verify all required plain materials exist in main inventory before deducting anything.
                var materialPlan = new List<KeyValuePair<Item, int>>();
                foreach (MaterialCost cost in next.Materials)
                {
                    int needed = cost.Amount;
                    foreach (Item item in main.itemList)
                    {
                        if (needed <= 0) break;
                        if (item == null || item.amount <= 0 || item.info.shortname != cost.Shortname || !IsPlainItem(item)) continue;

                        int take = Math.Min(item.amount, needed);
                        materialPlan.Add(new KeyValuePair<Item, int>(item, take));
                        needed -= take;
                    }

                    if (needed > 0)
                    {
                        SendReply(player, Msg(player, "MaterialsMissing"));
                        return;
                    }
                }

                // Verify Economics balance and withdraw coins first.
                bool withdrewCoins = false;
                if (next.Coins > 0m)
                {
                    if (Economics == null || !Economics.IsLoaded)
                    {
                        SendReply(player, Msg(player, "EconomyOffline"));
                        return;
                    }

                    if (!TryGetBalance(player.UserIDString, out decimal balance) || balance < next.Coins)
                    {
                        SendReply(player, Msg(player, "NotEnoughCoins"));
                        return;
                    }

                    object withdrawResult = Economics.Call("Withdraw", player.UserIDString, (double)next.Coins);
                    if (!(withdrawResult is bool ok && ok))
                    {
                        SendReply(player, Msg(player, "PaymentFailed"));
                        return;
                    }
                    withdrewCoins = true;
                }

                // Deduct materials; if anything unexpected fails, refund coins cleanly.
                try
                {
                    foreach (KeyValuePair<Item, int> take in materialPlan)
                    {
                        if (take.Key.amount <= take.Value)
                        {
                            take.Key.Remove();
                        }
                        else
                        {
                            take.Key.amount -= take.Value;
                            take.Key.MarkDirty();
                        }
                    }
                    ItemManager.DoRemoves();
                    main.MarkDirty();
                }
                catch (Exception ex)
                {
                    if (withdrewCoins)
                    {
                        Economics?.Call("Deposit", player.UserIDString, (double)next.Coins);
                    }
                    PrintError("FurnaceProgression material deduction failed: " + ex);
                    SendReply(player, Msg(player, "PaymentFailed"));
                    return;
                }

                // Apply upgrade to facility state.
                if (state == null)
                {
                    state = new FacilityState
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Kind = kind,
                        Status = "world",
                        Entity = oven.net.ID.Value,
                        Owner = oven.OwnerID,
                        Skin = oven.skinID,
                        Revision = 1,
                        LastCookTime = Time.realtimeSinceStartup
                    };
                    data.Facilities[state.Id] = state;
                    ovens[state.Entity] = state;
                }

                state.Levels[route] = next.Id;
                state.Multipliers[route] = next.Multiplier;
                dirty = true;
            }
            finally
            {
                busyPlayers.Remove(player.userID);
            }
        }

        private bool TryGetBalance(string userId, out decimal balance)
        {
            balance = 0m;
            object raw = Economics?.Call("Balance", userId);
            if (raw == null) return false;
            try
            {
                double val = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                if (double.IsNaN(val) || double.IsInfinity(val)) return false;
                balance = decimal.Round((decimal)val, 2);
                return true;
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region CUI & Commands

        private const string BlurBackdrop = "assets/content/ui/uibackgroundblur-ingamemenu.mat";
        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string UiBackdrop = "0.078 0.082 0.086 0.84";
        private const string UiBg = "0.114 0.125 0.129 0.99";
        private const string UiHeader = "0.090 0.094 0.098 1";
        private const string UiCard = "0.157 0.157 0.157 1";
        private const string UiSlot = "0.090 0.094 0.098 1";
        private const string UiWell = "0.090 0.094 0.098 1";
        private const string UiLine = "0.314 0.286 0.271 1";
        private const string UiGreen = "0.259 0.302 0.102 1";
        private const string UiGreenBar = "0.722 0.733 0.149 1";
        private const string UiGreenText = "0.722 0.733 0.149 1";
        private const string UiGoldBar = "0.980 0.741 0.184 1";
        private const string UiGoldText = "0.980 0.741 0.184 1";
        private const string UiBtnMuted = "0.145 0.141 0.137 0.95";
        private const string UiRedSoft = "0.800 0.141 0.114 1";
        private const string UiRedText = "0.922 0.859 0.698 1";
        private const string UiTitle = "0.922 0.859 0.698 1";
        private const string UiMuted = "0.659 0.600 0.518 1";

        private void DrawEntryButton(BasePlayer player)
        {
            CuiHelper.DestroyUi(player, EntryUi);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiHeader },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "185 -300", OffsetMax = "325 -264" }
            }, "Overlay", EntryUi);
            AddBlock(ui, EntryUi, null, 0, 0, 3, 36, UiGreenBar);
            AddBlock(ui, EntryUi, null, 3, 0, 137, 1, UiLine);
            AddBlock(ui, EntryUi, null, 3, 35, 137, 1, UiLine);
            AddBlock(ui, EntryUi, null, 139, 0, 1, 36, UiLine);
            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "furnaceprogression.ui open" },
                Text = { Text = Msg(player, "Upgrade"), FontSize = 14, Align = TextAnchor.MiddleCenter, Color = UiGreenText },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" }
            }, EntryUi);
            CuiHelper.AddUi(player, ui);
        }

        private void DrawPanel(BasePlayer player, UiView view)
        {
            if (!HasAccess(player, view.Oven))
            {
                CloseUi(player);
                return;
            }

            string kind = CanonicalKind(view.Oven.ShortPrefabName);
            string code = lang.GetLanguage(player.UserIDString) ?? "en";
            var numbers = code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)
                ? CultureInfo.GetCultureInfo("ru-RU")
                : CultureInfo.InvariantCulture;
            ovens.TryGetValue(view.Oven.net.ID.Value, out FacilityState state);

            view.Nonce = Guid.NewGuid().ToString("N");
            view.FacilityQuote = QuoteFacility(settings.Facilities[kind]);
            view.LevelQuotes.Clear();

            CuiHelper.DestroyUi(player, PanelUi);
            var ui = new CuiElementContainer();

            // Full-screen frosted blur backdrop (click outside to close)
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBackdrop, Material = BlurBackdrop },
                CursorEnabled = true,
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, "Overlay", PanelUi);

            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "furnaceprogression.ui close" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                Text = { Text = string.Empty }
            }, PanelUi);

            // Centered 760x510 Gruvbox Window with 1px sharp frame
            const string Frame = PanelUi + ".Frame";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-381 -256", OffsetMax = "381 256" }
            }, PanelUi, Frame);

            const string Win = PanelUi + ".Win";
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
            }, Frame, Win);

            // Header bar (58px)
            AddBlock(ui, Win, null, 0, 0, 760, 58, UiHeader);
            AddBlock(ui, Win, null, 0, 0, 760, 2, UiGoldBar);
            AddBlock(ui, Win, null, 0, 58, 760, 1, UiLine);

            AddLabel(ui, Win, Msg(player, "Title"), 22, 8, 660, 26, 18, TextAnchor.MiddleLeft, UiTitle);
            AddLabel(ui, Win, Msg(player, "Subtitle"), 22, 34, 660, 18, 11, TextAnchor.MiddleLeft, UiMuted);
            AddButton(ui, Win, "×", "furnaceprogression.ui close", 710, 14, 32, 28, UiRedSoft, 16, UiRedText);

            ItemDefinition scrapDef = ItemManager.FindItemDefinition("scrap");
            int scrapId = scrapDef != null ? scrapDef.itemid : 0;

            for (int i = 0; i < Routes.Length; i++)
            {
                string route = Routes[i];
                string rowName = PanelUi + ".row" + i;
                LevelConfig next = NextLevel(state, kind, route);
                decimal current = GetMultiplier(state, route);
                int ry = 74 + i * 136;

                AddBlock(ui, Win, rowName, 22, ry, 716, 124, UiCard);
                AddBlock(ui, rowName, null, 0, 0, 3, 124, next == null ? UiGoldBar : UiGreenBar);
                AddBlock(ui, rowName, null, 3, 36, 713, 1, UiLine);

                AddLabel(ui, rowName, Msg(player, route), 16, 6, 220, 26, 15, TextAnchor.MiddleLeft, UiTitle);

                string effect = Msg(player, "Multiplier", current.ToString("0.####", numbers));
                if (next != null)
                {
                    effect += "  →  " + Msg(player, "Multiplier", next.Multiplier.ToString("0.####", numbers));
                }
                AddLabel(ui, rowName, effect, 240, 6, 460, 26, 15, TextAnchor.MiddleRight, next == null ? UiGoldText : UiGreenText);

                if (next != null)
                {
                    view.LevelQuotes[route] = QuoteLevel(next);
                    for (int m = 0; m < next.Materials.Count; m++)
                    {
                        AddMaterialTile(ui, rowName, next.Materials[m], m, numbers);
                    }

                    // Recessed Cat Coins cost box with scrap icon
                    AddBlock(ui, rowName, null, 286, 48, 250, 64, UiWell);
                    if (scrapId != 0)
                    {
                        ui.Add(new CuiElement
                        {
                            Name = CuiHelper.GetGuid(),
                            Parent = rowName,
                            Components =
                            {
                                new CuiImageComponent { ItemId = scrapId, SkinId = 0 },
                                TopLeftRect(298, 60, 40, 40)
                            }
                        });
                    }
                    AddLabel(ui, rowName, Msg(player, "Coins", next.Coins.ToString("#,0.##", numbers)),
                        348, 48, 180, 64, 15, TextAnchor.MiddleLeft, UiGoldText);
                }
                else
                {
                    AddLabel(ui, rowName, Msg(player, "Max"), 16, 48, 520, 64, 14, TextAnchor.MiddleLeft, UiMuted);
                }

                AddButton(
                    ui,
                    rowName,
                    Msg(player, next == null ? "Max" : "Upgrade"),
                    next == null ? string.Empty : "furnaceprogression.ui buy " + view.Nonce + " " + route,
                    556, 54, 144, 52,
                    next == null ? UiBtnMuted : UiGreen,
                    14,
                    next == null ? UiMuted : UiGreenText);
            }

            // Bottom strip
            AddBlock(ui, Win, null, 0, 482, 760, 28, UiWell);
            AddBlock(ui, Win, null, 0, 481, 760, 1, UiLine);

            CuiHelper.AddUi(player, ui);
        }

        private void CloseUi(BasePlayer player)
        {
            if (player == null) return;
            views.Remove(player.userID);
            CuiHelper.DestroyUi(player, PanelUi);
            CuiHelper.DestroyUi(player, EntryUi);
        }

        private void CloseViewsForOven(ulong netId)
        {
            var toClose = new List<ulong>();
            foreach (KeyValuePair<ulong, UiView> pair in views)
            {
                if (pair.Value?.Oven?.net != null && pair.Value.Oven.net.ID.Value == netId)
                {
                    toClose.Add(pair.Key);
                }
            }
            foreach (ulong userId in toClose)
            {
                BasePlayer player = BasePlayer.FindByID(userId);
                if (player != null)
                {
                    CloseUi(player);
                }
                else
                {
                    views.Remove(userId);
                }
            }
        }

        [ConsoleCommand("furnaceprogression.ui")]
        private void CmdUi(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !views.TryGetValue(player.userID, out UiView view)) return;

            string action = arg.GetString(0);
            if (action == "close")
            {
                view.Nonce = null;
                CuiHelper.DestroyUi(player, PanelUi);
                return;
            }
            if (action == "open")
            {
                DrawPanel(player, view);
                return;
            }
            if (action != "buy") return;

            string nonce = arg.GetString(1);
            string route = arg.GetString(2);
            if (string.IsNullOrEmpty(nonce) || nonce != view.Nonce || Array.IndexOf(Routes, route) < 0) return;
            if (!HasAccess(player, view.Oven))
            {
                CloseUi(player);
                return;
            }

            string kind = CanonicalKind(view.Oven.ShortPrefabName);
            if (view.FacilityQuote != QuoteFacility(settings.Facilities[kind])
                || !view.LevelQuotes.TryGetValue(route, out string expectedQuote))
            {
                DrawPanel(player, view);
                return;
            }

            view.Nonce = null;
            ExecuteUpgrade(player, view.Oven, route, expectedQuote);

            if (views.TryGetValue(player.userID, out UiView currentView))
            {
                DrawPanel(player, currentView);
            }
        }

        [ConsoleCommand("furnaceprogression.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            int packedCount = 0;
            if (data?.Facilities != null)
            {
                foreach (FacilityState s in data.Facilities.Values)
                {
                    if (s.Status == "packed") packedCount++;
                }
            }
            arg.ReplyWith(
                $"enabled={settings?.Enabled ?? false} " +
                $"ready={ready} " +
                $"wipe={data?.WipeId} " +
                $"world_ovens={ovens.Count} " +
                $"packed_items={packedCount} " +
                $"dirty={dirty}");
        }

        [ConsoleCommand("furnaceprogression.inspect")]
        private void CmdInspect(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            string id = arg.GetString(0);
            if (string.IsNullOrEmpty(id) || data?.Facilities == null || !data.Facilities.TryGetValue(id, out FacilityState state))
            {
                arg.ReplyWith("Facility not found.");
                return;
            }
            arg.ReplyWith(JsonConvert.SerializeObject(state, Formatting.Indented));
        }

        private static string FormatPoint(float x, float y)
        {
            return x.ToString("0.###", CultureInfo.InvariantCulture) + " " + y.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static CuiRectTransformComponent TopLeftRect(float x, float y, float width, float height)
        {
            return new CuiRectTransformComponent
            {
                AnchorMin = "0 1",
                AnchorMax = "0 1",
                OffsetMin = FormatPoint(x, -y - height),
                OffsetMax = FormatPoint(x + width, -y)
            };
        }

        private static void AddLabel(CuiElementContainer ui, string parent, string text, float x, float y, float width, float height,
            int size = 16, TextAnchor align = TextAnchor.MiddleLeft, string color = "0.92 0.93 0.91 1")
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Align = align, Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = FormatPoint(x, -y - height), OffsetMax = FormatPoint(x + width, -y) }
            }, parent);
        }

        private static void AddBlock(CuiElementContainer ui, string parent, string name, float x, float y, float width, float height, string color)
        {
            ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = FormatPoint(x, -y - height), OffsetMax = FormatPoint(x + width, -y) }
            }, parent, name);
        }

        private static void AddButton(CuiElementContainer ui, string parent, string text, string command, float x, float y, float width, float height, string color, int size = 16, string textColor = "0.95 0.94 0.90 1")
        {
            ui.Add(new CuiButton
            {
                Button = { Color = color, Command = command },
                Text = { Text = text, FontSize = size, Align = TextAnchor.MiddleCenter, Color = textColor },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = FormatPoint(x, -y - height), OffsetMax = FormatPoint(x + width, -y) }
            }, parent);
        }

        private static void AddMaterialTile(CuiElementContainer ui, string parent, MaterialCost material, int index, CultureInfo numbers)
        {
            string tileName = parent + ".material" + index;
            AddBlock(ui, parent, tileName, 16 + index * 74, 48, 66, 64, UiSlot);

            ItemDefinition def = ItemManager.FindItemDefinition(material.Shortname);
            if (def != null)
            {
                ui.Add(new CuiElement
                {
                    Name = CuiHelper.GetGuid(),
                    Parent = tileName,
                    Components =
                    {
                        new CuiImageComponent { ItemId = def.itemid, SkinId = 0 },
                        TopLeftRect(12, 3, 42, 42)
                    }
                });
            }

            string number = material.Amount.ToString("N0", numbers);
            AddLabel(ui, tileName, number, 0, 44, 66, 19, number.Length > 8 ? 10 : 12, TextAnchor.MiddleCenter, UiTitle);
        }

        #endregion

        #region Helpers

        private static string CanonicalKind(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            switch (name)
            {
                case "furnace":
                case "legacy_furnace":
                case "legacy.furnace":
                    return "furnace";
                case "furnace.large":
                case "furnace_large":
                case "industrial.furnace.large":
                    return "furnace.large";
                case "small.oil.refinery":
                case "refinery_small_deployed":
                    return "small.oil.refinery";
                default:
                    return null;
            }
        }

        private static string CarrierShortname(BaseOven oven, string kind)
        {
            if (oven != null && oven.pickup.itemTarget != null && !string.IsNullOrEmpty(oven.pickup.itemTarget.shortname))
            {
                return oven.pickup.itemTarget.shortname;
            }
            if (oven != null && oven.ShortPrefabName == "industrial.furnace.large")
            {
                return "industrial.furnace.large";
            }
            return kind;
        }

        private static bool IsPlainItem(Item item)
        {
            if (item?.info == null) return false;
            return item.skin == 0
                && string.IsNullOrEmpty(item.name)
                && string.IsNullOrEmpty(item.text)
                && item.instanceData == null
                && item.contents == null
                && !item.hasCondition
                && item.blueprintTarget == 0;
        }

        private static decimal GetMultiplier(FacilityState state, string route)
        {
            if (state?.Multipliers != null && state.Multipliers.TryGetValue(route, out decimal value) && value > 1m)
            {
                return value;
            }
            return 1m;
        }

        private LevelConfig NextLevel(FacilityState state, string kind, string route)
        {
            if (settings?.Facilities == null || !settings.Facilities.TryGetValue(kind, out FacilityConfig facility)) return null;
            if (facility?.Tracks == null || !facility.Tracks.TryGetValue(route, out List<LevelConfig> levels) || levels.Count == 0) return null;

            if (state == null || !state.Levels.TryGetValue(route, out string currentId))
            {
                return levels[0];
            }

            for (int i = 0; i < levels.Count; i++)
            {
                if (levels[i].Id == currentId)
                {
                    return i + 1 < levels.Count ? levels[i + 1] : null;
                }
            }
            return null;
        }

        private static string QuoteFacility(FacilityConfig facility)
        {
            if (facility == null) return string.Empty;
            return facility.CachedQuote ?? (facility.CachedQuote = JsonConvert.SerializeObject(facility));
        }

        private static string QuoteLevel(LevelConfig level)
        {
            if (level == null) return string.Empty;
            return level.CachedQuote ?? (level.CachedQuote = JsonConvert.SerializeObject(level));
        }

        #endregion
    }
}
