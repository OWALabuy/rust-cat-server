using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using Rust;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("M249Forge", "OWALabuy", "2.0.0")]
    [Description("Clean, config-driven per-weapon M249 damage forging at Tier 3 workbenches.")]
    public class M249Forge : RustPlugin
    {
        #region Constants & References

        private const string PatchId = "owalabuy.m249forge.v2";
        private const string EntryUi = "M249Forge.Entry";
        private const string PanelUi = "M249Forge.Panel";
        private const string M249Shortname = "lmg.m249";
        private const string TokenPrefixV2 = "m249forge:v2:";
        private const string TokenPrefixLegacy = "m249forge:1:";
        private const string ForgeFxPrefab = "assets/prefabs/deployable/repair bench/effects/skinchange_spraypaint.prefab";

        [PluginReference] private Plugin Economics;

        private static M249Forge instance;
        private Harmony harmony;
        private PluginConfig settings;
        private bool configLoadFailed;
        private int m249ItemId;
        private string currentWipeId = string.Empty;
        private long scaledHits;
        private long damageCalls;
        private long m249WeaponHits;
        private bool unloading;

        // Current-wipe legacy v1 gunId -> 1-based tier level (migrated lazily on first touch)
        private readonly Dictionary<string, int> legacyGunLevels = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, BenchSession> sessions = new Dictionary<ulong, BenchSession>();
        private readonly Dictionary<ulong, ForgeViewState> views = new Dictionary<ulong, ForgeViewState>();
        private readonly HashSet<ulong> pendingEntries = new HashSet<ulong>();

        private Timer viewCheckTimer;

        private sealed class BenchSession
        {
            public BasePlayer Player;
            public Workbench Bench;
            public string Layer;
        }

        private sealed class ForgeViewState
        {
            public ulong SelectedUid;
            public int Page;
            public string Notice;
            public bool NoticeError;
        }

        #endregion

        #region Configuration

        private sealed class ForgeTier
        {
            public int Level;
            public int Multiplier;
            public int MaterialGuns;
            public int CatCoins;
        }

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public float WorkbenchDistance = 3.0f;
            public int RequiredWorkbenchLevel = 3;
            public string ChatCommand = "forge";
            public bool EnableTurretMultiplier = true;
            public bool BroadcastMaxTier = true;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<ForgeTier> Tiers = DefaultTiers();
        }

        private static List<ForgeTier> DefaultTiers() => new List<ForgeTier>
        {
            new ForgeTier { Level = 1, Multiplier = 2, MaterialGuns = 2, CatCoins = 300 },
            new ForgeTier { Level = 2, Multiplier = 3, MaterialGuns = 4, CatCoins = 500 },
            new ForgeTier { Level = 3, Multiplier = 4, MaterialGuns = 6, CatCoins = 700 },
            new ForgeTier { Level = 4, Multiplier = 5, MaterialGuns = 8, CatCoins = 1000 },
            new ForgeTier { Level = 5, Multiplier = 6, MaterialGuns = 10, CatCoins = 1500 },
            new ForgeTier { Level = 6, Multiplier = 8, MaterialGuns = 14, CatCoins = 1800 },
            new ForgeTier { Level = 7, Multiplier = 10, MaterialGuns = 18, CatCoins = 2200 },
            new ForgeTier { Level = 8, Multiplier = 12, MaterialGuns = 22, CatCoins = 3000 },
            new ForgeTier { Level = 9, Multiplier = 15, MaterialGuns = 23, CatCoins = 5000 },
            new ForgeTier { Level = 10, Multiplier = 20, MaterialGuns = 23, CatCoins = 14000 }
        };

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
                if (settings == null)
                {
                    configLoadFailed = true;
                    PrintError("M249Forge config deserialized to null; using in-memory defaults without overwriting disk config.");
                    settings = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                configLoadFailed = true;
                PrintError("Invalid M249Forge config (" + ex.Message + "); using in-memory defaults without overwriting disk config.");
                settings = new PluginConfig();
            }
            SanitizeConfig();
            if (!configLoadFailed) SaveConfig();
        }

        protected override void SaveConfig()
        {
            if (configLoadFailed) return;
            Config.WriteObject(settings, true);
        }

        private void SanitizeConfig()
        {
            settings.WorkbenchDistance = Mathf.Clamp(settings.WorkbenchDistance, 1.5f, 10f);
            settings.RequiredWorkbenchLevel = Mathf.Clamp(settings.RequiredWorkbenchLevel, 1, 3);
            if (string.IsNullOrWhiteSpace(settings.ChatCommand))
                settings.ChatCommand = "forge";
            if (settings.Tiers == null || settings.Tiers.Count == 0)
                settings.Tiers = DefaultTiers();

            settings.Tiers.Sort((a, b) => a.Level.CompareTo(b.Level));
            for (int i = 0; i < settings.Tiers.Count; i++)
            {
                ForgeTier t = settings.Tiers[i];
                t.Level = i + 1;
                t.Multiplier = Mathf.Clamp(t.Multiplier, 2, 1000);
                t.MaterialGuns = Mathf.Clamp(t.MaterialGuns, 1, 24);
                t.CatCoins = Mathf.Clamp(t.CatCoins, 0, 100000000);
            }
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "M249 Forge",
                ["Subtitle"] = "100% deterministic upgrade · Full repair & clears red wear",
                ["MultSuffix"] = "{0}x",
                ["NoGun"] = "No M249 in inventory",
                ["MaxReached"] = "Maxed ({0}x)",
                ["Coins"] = "{0} Cat Coins",
                ["Materials"] = "Stock M249: {0} / {1}",
                ["Balance"] = "Balance: {0} Cat Coins",
                ["UpgradeButton"] = "Forge -> {0}x",
                ["NeedWorkbench"] = "Stand within {0}m of a Tier {1} Workbench to open the M249 Forge.",
                ["NotEnoughGuns"] = "Not enough stock M249s ({0}/{1}).",
                ["NotEnoughCoins"] = "Not enough Cat Coins (need {0}).",
                ["EconomyUnavailable"] = "Economy service unavailable. Try again shortly.",
                ["NeedReturnSpace"] = "Free up inventory slots for returned attachments and ammo.",
                ["PaymentFailed"] = "Payment didn't go through. Try again.",
                ["GunChanged"] = "Selected M249 changed. Pick a gun and try again.",
                ["Success"] = "Forged M249 -> {0}x damage (fully repaired).",
                ["MaxBroadcast"] = "<color=#F5C97A>[Ministry of Peace]</color> Resident {0} has forged a max-tier {1}x M249!",
                ["FooterHint"] = "Only stock M249s are consumed · Attachments & ammo return safely · /forge near Tier 3 WB",
                ["Close"] = "×",
                ["Prev"] = "Prev",
                ["Next"] = "Next"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Title"] = "武器锻造",
                ["Subtitle"] = "100% 确定性升级 · 免费满修并清除红色永久损毁",
                ["MultSuffix"] = "{0}倍",
                ["NoGun"] = "背包里没有 M249",
                ["MaxReached"] = "已满级（{0}倍）",
                ["Coins"] = "{0} 猫币",
                ["Materials"] = "普通 M249：{0} / {1}",
                ["Balance"] = "余额：{0} 猫币",
                ["UpgradeButton"] = "锻造升级 -> {0}倍",
                ["NeedWorkbench"] = "请在 {1} 级工作台 {0} 米内打开武器锻造。",
                ["NotEnoughGuns"] = "普通 M249 数量不足（{0}/{1}）。",
                ["NotEnoughCoins"] = "猫币不足（需要 {0}）。",
                ["EconomyUnavailable"] = "经济服务暂不可用，请稍后再试。",
                ["NeedReturnSpace"] = "背包先腾出空位，好退还材料枪的配件和子弹。",
                ["PaymentFailed"] = "扣款未完成，请再试一次。",
                ["GunChanged"] = "主枪状态已变化，请重新选择后再试。",
                ["Success"] = "锻造成功！M249 已升级至 {0} 倍伤害（已免费满修）。",
                ["MaxBroadcast"] = "<color=#F5C97A>[和平部通报]</color> 居民 {0} 已成功锻造出满级 {1} 倍 M249！",
                ["FooterHint"] = "仅消耗普通 M249 · 配件与子弹安全保留/返还 · 三级台旁可输 /forge",
                ["Close"] = "×",
                ["Prev"] = "上一页",
                ["Next"] = "下一页"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "Ковка M249",
                ["Subtitle"] = "100% гарантия · Полный ремонт и сброс красного износа",
                ["MultSuffix"] = "×{0}",
                ["NoGun"] = "В инвентаре нет M249",
                ["MaxReached"] = "Максимум (×{0})",
                ["Coins"] = "{0} котомонет",
                ["Materials"] = "Обычные M249: {0} / {1}",
                ["Balance"] = "Баланс: {0} котомонет",
                ["UpgradeButton"] = "Улучшить -> ×{0}",
                ["NeedWorkbench"] = "Подойдите к верстаку {1} ур. (до {0} м), чтобы открыть ковку.",
                ["NotEnoughGuns"] = "Недостаточно обычных M249 ({0}/{1}).",
                ["NotEnoughCoins"] = "Недостаточно котомонет (нужно {0}).",
                ["EconomyUnavailable"] = "Экономика временно недоступна. Попробуйте позже.",
                ["NeedReturnSpace"] = "Освободите место в инвентаре для обвесов и патронов с разбираемых M249.",
                ["PaymentFailed"] = "Оплата не прошла. Попробуйте ещё раз.",
                ["GunChanged"] = "Выбранный M249 изменился. Выберите оружие заново.",
                ["Success"] = "Готово! M249 улучшен до ×{0} урона (полностью починен).",
                ["MaxBroadcast"] = "<color=#F5C97A>[Министерство мира]</color> Житель {0} выковал максимальный M249 ×{1}!",
                ["FooterHint"] = "Расходуются только обычные M249 · Обвесы и патроны вернутся · /forge у верстака 3 ур.",
                ["Close"] = "×",
                ["Prev"] = "Назад",
                ["Next"] = "Далее"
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

        private string L(BasePlayer player, string key, params object[] args)
        {
            string raw = lang.GetMessageByLanguage(key, this, GetLangCode(player));
            return args == null || args.Length == 0 ? raw : string.Format(CultureInfo.InvariantCulture, raw, args);
        }

        #endregion

        #region Lifecycle & Minimal Workbench TechTree Patch

        private void OnServerInitialized()
        {
            unloading = false;
            instance = this;
            m249ItemId = ItemManager.FindItemDefinition(M249Shortname)?.itemid ?? 0;
            currentWipeId = ResolveCurrentWipeId();

            LoadCurrentWipeLegacyLevels();
            InstallTechTreePatch();

            cmd.AddChatCommand(settings.ChatCommand, this, nameof(CmdForge));

            // Re-attach to any player already standing in a Tier 3 workbench UI on hot reload
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p?.inventory?.loot?.entitySource is Workbench wb && IsEligibleBench(p, wb))
                    AttachBench(p, wb, "Overlay");
            }
            SyncViewCheckTimer();

            Puts($"M249Forge v2.0.0 ready: enabled={settings.Enabled}, tiers={settings.Tiers.Count}, legacyGuns={legacyGunLevels.Count}");
        }

        private void Unload()
        {
            unloading = true;
            viewCheckTimer?.Destroy();
            viewCheckTimer = null;

            try
            {
                foreach (BasePlayer p in BasePlayer.activePlayerList)
                {
                    if (p == null) continue;
                    try
                    {
                        CuiHelper.DestroyUi(p, EntryUi);
                        CuiHelper.DestroyUi(p, PanelUi);
                    }
                    catch (Exception ex)
                    {
                        PrintWarning("M249Forge UI cleanup warning: " + ex.Message);
                    }
                }
            }
            finally
            {
                sessions.Clear();
                views.Clear();
                pendingEntries.Clear();
                legacyGunLevels.Clear();

                try
                {
                    harmony?.UnpatchAll(PatchId);
                }
                catch (Exception ex)
                {
                    PrintError("M249Forge unpatch error: " + ex.Message);
                }
                harmony = null;
                if (ReferenceEquals(instance, this))
                    instance = null;
            }
        }

        private void SyncViewCheckTimer()
        {
            if (unloading || sessions.Count == 0)
            {
                viewCheckTimer?.Destroy();
                viewCheckTimer = null;
                return;
            }
            if (viewCheckTimer == null || viewCheckTimer.Destroyed)
            {
                viewCheckTimer = timer.Every(1.0f, CheckOpenSessions);
            }
        }

        // Single, ultra-low-frequency Harmony postfix strictly for Rust's TechTree open RPC
        // (Carbon has no native OnOpenTechTree hook). Unpatched unconditionally in Unload().
        private void InstallTechTreePatch()
        {
            try
            {
                MethodInfo target = typeof(Workbench).GetMethod(
                    "RPC_SendTechTreeMultiplier",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(BaseEntity.RPCMessage) },
                    null);
                if (target == null) return;

                harmony = new Harmony(PatchId);
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(M249Forge), nameof(Patch_WorkbenchTechTree_Postfix)));
            }
            catch (Exception ex)
            {
                PrintWarning("TechTree entry patch skipped (fallback /forge & OnLootEntity active): " + ex.Message);
            }
        }

        private static void Patch_WorkbenchTechTree_Postfix(Workbench __instance, BaseEntity.RPCMessage __0)
        {
            M249Forge plugin = instance;
            if (plugin == null || plugin.unloading || !plugin.settings.Enabled) return;
            BasePlayer player = __0.player;
            if (player == null || __instance == null) return;
            plugin.AttachBench(player, __instance, "TechTree");
        }

        private static string ResolveCurrentWipeId()
        {
            if (!string.IsNullOrEmpty(SaveRestore.WipeId))
                return SaveRestore.WipeId;
            return $"{World.Seed}:{World.Size}";
        }

        // Seamless current-wipe migration: reads only gun levels from v0.2.x ledger JSON matching current wipe.
        private void LoadCurrentWipeLegacyLevels()
        {
            legacyGunLevels.Clear();
            string dir = Path.Combine(Interface.Oxide.DataDirectory, "M249Forge");
            if (!Directory.Exists(dir)) return;

            string wipePrefix = string.IsNullOrEmpty(SaveRestore.WipeId) ? null : SaveRestore.WipeId + ":";
            foreach (string file in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    var root = JObject.Parse(File.ReadAllText(file));
                    string mapStr = (string)root["Map"];
                    if (string.IsNullOrEmpty(mapStr)) continue;
                    if (wipePrefix != null && !mapStr.StartsWith(wipePrefix, StringComparison.Ordinal))
                        continue;

                    if (!(root["Records"] is JObject records)) continue;
                    foreach (var prop in records.Properties())
                    {
                        if (!prop.Name.StartsWith("gun:", StringComparison.Ordinal)) continue;
                        if (!(prop.Value is JObject g)) continue;
                        string state = (string)g["State"];
                        string id = (string)g["Id"];
                        int oldZeroBased = g["Level"]?.Value<int>() ?? -1;
                        if (state == "active" && !string.IsNullOrEmpty(id) && oldZeroBased >= 0)
                        {
                            int level1Based = Mathf.Clamp(oldZeroBased + 1, 1, settings.Tiers.Count);
                            legacyGunLevels[id] = level1Based;
                        }
                    }
                }
                catch
                {
                    // Ignore malformed or unrelated historical files
                }
            }
        }

        #endregion

        #region Weapon Identity & Migration

        private bool IsM249(Item item)
        {
            return m249ItemId != 0 && item?.info != null && item.info.itemid == m249ItemId && item.blueprintTarget == 0;
        }

        private bool IsStockM249(Item item)
        {
            return IsM249(item)
                && string.IsNullOrEmpty(item.text)
                && string.IsNullOrEmpty(item.name)
                && item.instanceData == null;
        }

        private bool TryGetForgedLevel(Item item, out int level, bool migrateLegacy = true)
        {
            level = 0;
            if (!IsM249(item) || string.IsNullOrEmpty(item.text)) return false;

            string text = item.text;
            if (text.StartsWith(TokenPrefixV2, StringComparison.Ordinal))
            {
                string body = text.Substring(TokenPrefixV2.Length);
                int sep = body.LastIndexOf(':');
                if (sep <= 0 || sep >= body.Length - 1) return false;
                string wipe = body.Substring(0, sep);
                if (!string.Equals(wipe, currentWipeId, StringComparison.Ordinal)) return false;
                if (!int.TryParse(body.Substring(sep + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
                    return false;
                if (parsed < 1 || parsed > settings.Tiers.Count) return false;
                level = parsed;
                return true;
            }

            if (text.StartsWith(TokenPrefixLegacy, StringComparison.Ordinal))
            {
                // Format: m249forge:1:<epoch>:<gunId>:<rev>:<carrier>:<sig>
                string[] parts = text.Split(':');
                if (parts.Length >= 5 && legacyGunLevels.TryGetValue(parts[3], out int migratedLevel))
                {
                    level = Mathf.Clamp(migratedLevel, 1, settings.Tiers.Count);
                    if (migrateLegacy)
                        ApplyForgedIdentity(item, level);
                    return true;
                }
            }

            return false;
        }

        private int GetMultiplierForLevel(int level)
        {
            if (level < 1 || level > settings.Tiers.Count) return 1;
            return settings.Tiers[level - 1].Multiplier;
        }

        private int GetWeaponMultiplier(Item item)
        {
            return TryGetForgedLevel(item, out int level) ? GetMultiplierForLevel(level) : 1;
        }

        private void ApplyForgedIdentity(Item item, int level)
        {
            if (item == null || level < 1 || level > settings.Tiers.Count) return;
            int mult = GetMultiplierForLevel(level);
            item.text = $"{TokenPrefixV2}{currentWipeId}:{level}";
            item.name = $"M249 · ×{mult}";
            item.MarkDirty();
        }

        private bool IsForgedM249(Item item)
        {
            return TryGetForgedLevel(item, out _, migrateLegacy: false);
        }

        #endregion

        #region Combat Damage Scaling (Native O(1) Hot Path)

        private void OnEntityTakeDamage(BaseCombatEntity victim, HitInfo info)
        {
            if (victim == null || info == null || !settings.Enabled || m249ItemId == 0)
                return;

            damageCalls++;
            if (info.damageTypes == null) return;
            if (victim is BasePlayer human && !human.IsNpc) return;

            Item weaponItem = ResolveM249WeaponItem(info);
            if (weaponItem == null) return;

            m249WeaponHits++;
            int mult = GetWeaponMultiplier(weaponItem);
            if (mult <= 1) return;

            // Scale only Bullet and Heat (never amplify Explosion splash or Bleeding)
            bool scaled = false;
            if (info.damageTypes.Has(DamageType.Bullet))
            {
                info.damageTypes.Scale(DamageType.Bullet, mult);
                scaled = true;
            }
            if (info.damageTypes.Has(DamageType.Heat))
            {
                info.damageTypes.Scale(DamageType.Heat, mult);
                scaled = true;
            }
            if (scaled) scaledHits++;
        }

        private Item ResolveM249WeaponItem(HitInfo info)
        {
            if (info.Weapon != null)
            {
                Item held = info.Weapon.GetItem();
                return held?.info != null && held.info.itemid == m249ItemId ? held : null;
            }

            if (info.WeaponPrefab != null && info.WeaponPrefab.ShortPrefabName == "m249.entity"
                && info.InitiatorPlayer != null && !info.InitiatorPlayer.IsNpc)
            {
                Item active = info.InitiatorPlayer.GetActiveItem();
                if (active?.info != null && active.info.itemid == m249ItemId)
                    return active;
            }

            if (settings.EnableTurretMultiplier && info.Initiator is AutoTurret turret)
            {
                Item attached = turret.GetAttachedWeapon()?.GetItem();
                if (attached?.info != null && attached.info.itemid == m249ItemId)
                    return attached;
            }

            return null;
        }

        #endregion

        #region Protection & Skin Preservation Hooks

        private object CanRecycle(Recycler recycler, Item item)
        {
            return IsForgedM249(item) ? (object)false : null;
        }

        private object CanBeRecycled(Item item, Recycler recycler)
        {
            return IsForgedM249(item) ? (object)false : null;
        }

        private object OnItemRecycle(Item item, Recycler recycler)
        {
            return IsForgedM249(item) ? (object)false : null;
        }

        private object CanResearchItem(BasePlayer player, Item item)
        {
            return IsForgedM249(item) ? (object)false : null;
        }

        // Preserve forged label cleanly if skin is changed at a Repair Bench
        private void OnItemSkinChange(int inventoryId, Item item, RepairBench bench, BasePlayer player)
        {
            if (!TryGetForgedLevel(item, out int level)) return;
            NextTick(() =>
            {
                if (item != null && item.IsValid())
                    ApplyForgedIdentity(item, level);
            });
        }

        private void OnItemAddedToContainer(ItemContainer container, Item item)
        {
            if (item == null || string.IsNullOrEmpty(item.text)) return;
            if (item.info?.itemid != m249ItemId) return;
            if (TryGetForgedLevel(item, out int level))
            {
                string expected = $"M249 · ×{GetMultiplierForLevel(level)}";
                if (item.name != expected)
                {
                    item.name = expected;
                    item.MarkDirty();
                }
            }
        }

        #endregion

        #region Workbench Attachment & Session Lifecycle

        private bool IsEligibleBench(BasePlayer player, Workbench wb)
        {
            if (player == null || !player.IsConnected || player.IsDead() || player.IsSleeping()) return false;
            if (wb == null || wb.IsDestroyed || wb.Workbenchlevel < settings.RequiredWorkbenchLevel) return false;
            float maxDist = settings.WorkbenchDistance;
            if ((player.transform.position - wb.transform.position).sqrMagnitude > maxDist * maxDist) return false;
            return !player.IsBuildingBlocked();
        }

        private Workbench FindNearbyEligibleBench(BasePlayer player)
        {
            if (player == null || player.IsBuildingBlocked()) return null;
            var list = Facepunch.Pool.Get<List<Workbench>>();
            try
            {
                Vis.Entities(player.transform.position, settings.WorkbenchDistance, list);
                Workbench best = null;
                float bestDistSq = float.MaxValue;
                for (int i = 0; i < list.Count; i++)
                {
                    Workbench wb = list[i];
                    if (wb == null || wb.IsDestroyed || wb.Workbenchlevel < settings.RequiredWorkbenchLevel) continue;
                    float sq = (wb.transform.position - player.transform.position).sqrMagnitude;
                    if (sq < bestDistSq)
                    {
                        bestDistSq = sq;
                        best = wb;
                    }
                }
                return best;
            }
            finally
            {
                Facepunch.Pool.FreeUnmanaged(ref list);
            }
        }

        private void AttachBench(BasePlayer player, Workbench wb, string layer)
        {
            if (!settings.Enabled || !IsEligibleBench(player, wb))
            {
                ClosePlayerUi(player, closeEntry: true);
                return;
            }

            sessions[player.userID] = new BenchSession
            {
                Player = player,
                Bench = wb,
                Layer = layer
            };
            SyncViewCheckTimer();

            if (pendingEntries.Add(player.userID))
            {
                timer.Once(0.20f, () =>
                {
                    pendingEntries.Remove(player.userID);
                    if (unloading || !sessions.TryGetValue(player.userID, out BenchSession s)) return;
                    if (!IsEligibleBench(s.Player, s.Bench))
                    {
                        ClosePlayerUi(s.Player, closeEntry: true);
                        return;
                    }
                    DrawEntryButton(s.Player, s.Layer);
                });
            }
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (!settings.Enabled || player == null) return;
            if (entity is Workbench wb)
                AttachBench(player, wb, "Overlay");
            else if (sessions.ContainsKey(player.userID))
                ClosePlayerUi(player, closeEntry: true);
        }

        private void OnPlayerLootEnd(PlayerLoot loot)
        {
            BasePlayer player = loot?.GetComponent<BasePlayer>();
            if (player == null || !sessions.TryGetValue(player.userID, out BenchSession s)) return;
            if (s.Layer == "TechTree" && IsEligibleBench(player, s.Bench)) return;
            ClosePlayerUi(player, closeEntry: true);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player != null) ClosePlayerUi(player, closeEntry: true);
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player != null) ClosePlayerUi(player, closeEntry: true);
        }

        private void CheckOpenSessions()
        {
            if (sessions.Count == 0)
            {
                SyncViewCheckTimer();
                return;
            }

            var stale = new List<ulong>();
            foreach (var kv in sessions)
            {
                BenchSession s = kv.Value;
                if (s?.Player == null || !IsEligibleBench(s.Player, s.Bench))
                    stale.Add(kv.Key);
            }

            for (int i = 0; i < stale.Count; i++)
            {
                ulong uid = stale[i];
                BasePlayer p = sessions.TryGetValue(uid, out BenchSession s) ? s.Player : BasePlayer.FindByID(uid);
                ClosePlayerUi(p, closeEntry: true, fallbackUid: uid);
            }
            SyncViewCheckTimer();
        }

        private void ClosePlayerUi(BasePlayer player, bool closeEntry, ulong fallbackUid = 0UL)
        {
            ulong uid = player != null ? player.userID : fallbackUid;
            if (uid != 0UL)
            {
                views.Remove(uid);
                if (closeEntry)
                {
                    sessions.Remove(uid);
                    SyncViewCheckTimer();
                }
            }
            if (player != null && player.IsConnected)
            {
                CuiHelper.DestroyUi(player, PanelUi);
                if (closeEntry) CuiHelper.DestroyUi(player, EntryUi);
            }
        }

        #endregion

        #region Commands & Forging Execution

        private void CmdForge(BasePlayer player, string command, string[] args)
        {
            if (!settings.Enabled || player == null) return;
            Workbench wb = FindNearbyEligibleBench(player);
            if (wb == null)
            {
                SendReply(player, L(player, "NeedWorkbench", settings.WorkbenchDistance.ToString("0.#", CultureInfo.InvariantCulture), settings.RequiredWorkbenchLevel));
                return;
            }

            sessions[player.userID] = new BenchSession { Player = player, Bench = wb, Layer = "Overlay" };
            SyncViewCheckTimer();
            OpenForgePanel(player);
        }

        [ConsoleCommand("m249forge.ui")]
        private void ConsoleUi(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null || !settings.Enabled) return;

            string action = arg.GetString(0, "");
            if (action == "close")
            {
                ClosePlayerUi(player, closeEntry: false);
                return;
            }

            if (!sessions.TryGetValue(player.userID, out BenchSession s) || !IsEligibleBench(player, s.Bench))
            {
                Workbench nearby = FindNearbyEligibleBench(player);
                if (nearby == null)
                {
                    ClosePlayerUi(player, closeEntry: true);
                    return;
                }
                sessions[player.userID] = new BenchSession { Player = player, Bench = nearby, Layer = "Overlay" };
                SyncViewCheckTimer();
            }

            if (action == "open")
            {
                OpenForgePanel(player);
                return;
            }

            if (!views.TryGetValue(player.userID, out ForgeViewState view))
            {
                view = new ForgeViewState();
                views[player.userID] = view;
            }

            if (action == "select")
            {
                view.SelectedUid = arg.GetULong(1, 0UL);
                view.Notice = null;
                DrawForgePanel(player, view);
                return;
            }

            if (action == "page")
            {
                view.Page = Math.Max(0, arg.GetInt(1, 0));
                view.Notice = null;
                DrawForgePanel(player, view);
                return;
            }

            if (action == "upgrade")
            {
                ExecuteForgeUpgrade(player, view);
                DrawForgePanel(player, view);
            }
        }

        [ConsoleCommand("m249forge.status")]
        private void ConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            arg.ReplyWith(
                $"M249Forge v2.0.0 enabled={settings.Enabled} tiers={settings.Tiers.Count} " +
                $"legacyGuns={legacyGunLevels.Count} sessions={sessions.Count} views={views.Count} " +
                $"damageCalls={damageCalls} m249Hits={m249WeaponHits} scaledHits={scaledHits} " +
                $"techTreePatch={(harmony != null)}");
        }

        [ConsoleCommand("m249forge.weapons")]
        private void ConsoleWeapons(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.IsAdmin) return;
            var lines = new List<string>();
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || !p.IsConnected || p.IsNpc) continue;
                List<Item> guns = GetPlayerM249s(p);
                for (int i = 0; i < guns.Count; i++)
                {
                    Item g = guns[i];
                    bool forged = TryGetForgedLevel(g, out int lvl, migrateLegacy: false);
                    int mult = forged ? GetMultiplierForLevel(lvl) : 1;
                    lines.Add($"{p.displayName} uid={g.uid.Value} name='{g.name}' forged={forged} lvl={lvl} mult=x{mult} text='{(g.text ?? "null")}'");
                }
            }
            arg.ReplyWith(lines.Count > 0 ? string.Join("\n", lines) : "No M249 in online players' main/belt.");
        }

        private List<Item> GetPlayerM249s(BasePlayer player)
        {
            var result = new List<Item>();
            if (player?.inventory == null) return result;

            CollectM249s(player.inventory.containerBelt, result);
            CollectM249s(player.inventory.containerMain, result);

            // Show forged guns first (highest tier first), then stock M249s
            result.Sort((a, b) =>
            {
                TryGetForgedLevel(a, out int la);
                TryGetForgedLevel(b, out int lb);
                int cmp = lb.CompareTo(la);
                if (cmp != 0) return cmp;
                return b.condition.CompareTo(a.condition);
            });
            return result;
        }

        private void CollectM249s(ItemContainer container, List<Item> output)
        {
            if (container?.itemList == null) return;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item it = container.itemList[i];
                if (IsM249(it)) output.Add(it);
            }
        }

        private void ExecuteForgeUpgrade(BasePlayer player, ForgeViewState view)
        {
            view.Notice = null;
            view.NoticeError = true;

            if (!sessions.TryGetValue(player.userID, out BenchSession s) || !IsEligibleBench(player, s.Bench))
            {
                ClosePlayerUi(player, closeEntry: true);
                return;
            }

            List<Item> allGuns = GetPlayerM249s(player);
            Item mainGun = null;
            for (int i = 0; i < allGuns.Count; i++)
            {
                if (allGuns[i].uid.Value == view.SelectedUid)
                {
                    mainGun = allGuns[i];
                    break;
                }
            }
            if (mainGun == null)
            {
                view.Notice = L(player, "GunChanged");
                return;
            }

            TryGetForgedLevel(mainGun, out int curLevel);
            if (curLevel >= settings.Tiers.Count)
            {
                view.Notice = L(player, "MaxReached", GetMultiplierForLevel(curLevel));
                return;
            }

            ForgeTier nextTier = settings.Tiers[curLevel];

            // Collect eligible stock M249 donors (exclude mainGun; prefer lowest condition first)
            var donors = new List<Item>();
            for (int i = 0; i < allGuns.Count; i++)
            {
                Item candidate = allGuns[i];
                if (ReferenceEquals(candidate, mainGun)) continue;
                if (IsStockM249(candidate)) donors.Add(candidate);
            }
            if (donors.Count < nextTier.MaterialGuns)
            {
                view.Notice = L(player, "NotEnoughGuns", donors.Count, nextTier.MaterialGuns);
                return;
            }

            donors.Sort((a, b) => a.condition.CompareTo(b.condition));
            var selectedDonors = donors.GetRange(0, nextTier.MaterialGuns);

            // Calculate slots needed to safely return donor attachments & loaded ammo
            int returnSlotsNeeded = CountReturnSlotsNeeded(selectedDonors);
            int freeSlots = CountFreeSlots(player.inventory.containerMain) + CountFreeSlots(player.inventory.containerBelt);
            if (freeSlots + selectedDonors.Count < returnSlotsNeeded)
            {
                view.Notice = L(player, "NeedReturnSpace");
                return;
            }

            // Verify economy balance & charge atomically before mutating items
            int cost = nextTier.CatCoins;
            bool paidCoins = false;
            if (cost > 0)
            {
                if (Economics == null || !Economics.IsLoaded)
                {
                    view.Notice = L(player, "EconomyUnavailable");
                    return;
                }

                double balance = GetBalance(player.userID);
                if (balance < cost)
                {
                    view.Notice = L(player, "NotEnoughCoins", cost.ToString("N0", CultureInfo.InvariantCulture));
                    return;
                }

                bool paid = Economics.Call("Withdraw", player.userID, (double)cost) is bool ok && ok;
                if (!paid)
                {
                    view.Notice = L(player, "PaymentFailed");
                    return;
                }
                paidCoins = true;
            }

            try
            {
                // Extract attachments & loaded ammo from donors, then consume donors
                var returnedItems = new List<Item>();
                for (int i = 0; i < selectedDonors.Count; i++)
                {
                    Item donor = selectedDonors[i];
                    ExtractDonorExtras(donor, returnedItems);
                    donor.RemoveFromContainer();
                    donor.Remove();
                }

                // Deliver returned attachments & ammo safely (drop at feet only as last-resort overflow)
                for (int i = 0; i < returnedItems.Count; i++)
                {
                    Item extra = returnedItems[i];
                    if (extra == null || !extra.IsValid()) continue;
                    if (!player.inventory.GiveItem(extra))
                        extra.Drop(player.GetDropPosition(), player.GetDropVelocity());
                }

                // Upgrade main gun in-place: full repair + clear permanent red condition loss
                mainGun.maxCondition = mainGun.info.condition.max;
                mainGun.condition = mainGun.maxCondition;
                ApplyForgedIdentity(mainGun, nextTier.Level);
            }
            catch (Exception ex)
            {
                if (paidCoins && cost > 0 && Economics != null && Economics.IsLoaded)
                {
                    Economics.Call("Deposit", player.userID, (double)cost);
                }
                PrintError("M249Forge upgrade failed after payment; refunded coins: " + ex);
                view.Notice = L(player, "PaymentFailed");
                return;
            }

            Effect.server.Run(ForgeFxPrefab, s.Bench.transform.position + Vector3.up * 0.9f);
            view.Notice = L(player, "Success", nextTier.Multiplier);
            view.NoticeError = false;

            if (settings.BroadcastMaxTier && nextTier.Level == settings.Tiers.Count)
            {
                foreach (BasePlayer online in BasePlayer.activePlayerList)
                {
                    if (online != null && online.IsConnected)
                        online.ChatMessage(L(online, "MaxBroadcast", player.displayName, nextTier.Multiplier));
                }
            }
        }

        private static int CountReturnSlotsNeeded(List<Item> donors)
        {
            int slots = 0;
            var ammoTotals = new Dictionary<int, int>();

            for (int i = 0; i < donors.Count; i++)
            {
                Item donor = donors[i];
                if (donor.contents?.itemList != null)
                    slots += donor.contents.itemList.Count;

                var proj = donor.GetHeldEntity() as BaseProjectile;
                if (proj?.primaryMagazine != null && proj.primaryMagazine.contents > 0 && proj.primaryMagazine.ammoType != null)
                {
                    int ammoId = proj.primaryMagazine.ammoType.itemid;
                    ammoTotals.TryGetValue(ammoId, out int prev);
                    ammoTotals[ammoId] = prev + proj.primaryMagazine.contents;
                }
            }

            foreach (var kv in ammoTotals)
            {
                ItemDefinition def = ItemManager.FindItemDefinition(kv.Key);
                int stack = def != null && def.stackable > 0 ? def.stackable : 128;
                slots += (kv.Value + stack - 1) / stack;
            }
            return slots;
        }

        private static int CountFreeSlots(ItemContainer container)
        {
            if (container == null) return 0;
            return Math.Max(0, container.capacity - (container.itemList?.Count ?? 0));
        }

        private static void ExtractDonorExtras(Item donor, List<Item> output)
        {
            if (donor == null) return;

            if (donor.contents?.itemList != null && donor.contents.itemList.Count > 0)
            {
                var mods = new List<Item>(donor.contents.itemList);
                for (int i = 0; i < mods.Count; i++)
                {
                    Item mod = mods[i];
                    if (mod == null) continue;
                    mod.RemoveFromContainer();
                    output.Add(mod);
                }
            }

            var proj = donor.GetHeldEntity() as BaseProjectile;
            if (proj?.primaryMagazine != null && proj.primaryMagazine.contents > 0 && proj.primaryMagazine.ammoType != null)
            {
                int count = proj.primaryMagazine.contents;
                ItemDefinition ammoDef = proj.primaryMagazine.ammoType;
                proj.primaryMagazine.contents = 0;
                proj.SendNetworkUpdateImmediate();

                int stack = ammoDef.stackable > 0 ? ammoDef.stackable : 128;
                while (count > 0)
                {
                    int chunk = Math.Min(count, stack);
                    Item ammo = ItemManager.Create(ammoDef, chunk);
                    if (ammo != null) output.Add(ammo);
                    count -= chunk;
                }
            }
        }

        private double GetBalance(ulong userId)
        {
            if (Economics == null || !Economics.IsLoaded) return 0.0;
            object raw = Economics.Call("Balance", userId);
            if (raw is double d) return d;
            if (raw is float f) return f;
            if (raw is decimal m) return (double)m;
            if (raw is int i) return i;
            if (raw is long l) return l;
            return 0.0;
        }

        #endregion

        #region CUI Rendering

        // Gruvbox After Dark palette (matching owalabuy.tech & CatBulletin)
        private const string UiBg = "0.114 0.125 0.129 0.99";
        private const string UiHeader = "0.090 0.094 0.098 1";
        private const string UiCard = "0.157 0.157 0.157 1";
        private const string UiCardSel = "0.240 0.195 0.105 1";
        private const string UiLine = "0.314 0.286 0.271 1";
        private const string UiGoldBar = "0.980 0.741 0.184 1";
        private const string UiGoldText = "0.980 0.741 0.184 1";
        private const string UiBtn = "0.196 0.188 0.184 1";
        private const string UiBtnGreen = "0.259 0.302 0.102 1";
        private const string UiBtnMuted = "0.145 0.141 0.137 0.95";
        private const string UiRedSoft = "0.800 0.141 0.114 1";
        private const string UiRedText = "0.922 0.859 0.698 1";
        private const string UiGreenText = "0.722 0.733 0.149 1";
        private const string UiTitle = "0.922 0.859 0.698 1";
        private const string UiMuted = "0.659 0.600 0.518 1";

        private void DrawEntryButton(BasePlayer player, string layer)
        {
            if (player == null || !player.IsConnected) return;
            CuiHelper.DestroyUi(player, EntryUi);

            bool techTree = layer == "TechTree";
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = UiHeader },
                RectTransform =
                {
                    AnchorMin = techTree ? "1 1" : "0.5 0.5",
                    AnchorMax = techTree ? "1 1" : "0.5 0.5",
                    OffsetMin = techTree ? "-250 -105" : "175 -295",
                    OffsetMax = techTree ? "-70 -67" : "355 -258"
                }
            }, techTree ? "TechTree" : "Overlay", EntryUi);
            ui.Add(new CuiPanel
            {
                Image = { Color = UiGoldBar },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
            }, EntryUi);
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "3 0", OffsetMax = "0 1" }
            }, EntryUi);
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "3 -1", OffsetMax = "0 0" }
            }, EntryUi);
            ui.Add(new CuiPanel
            {
                Image = { Color = UiLine },
                RectTransform = { AnchorMin = "1 0", AnchorMax = "1 1", OffsetMin = "-1 0", OffsetMax = "0 0" }
            }, EntryUi);
            ui.Add(new CuiButton
            {
                Button = { Color = "0 0 0 0", Command = "m249forge.ui open" },
                Text = { Text = L(player, "Title"), FontSize = 14, Align = TextAnchor.MiddleCenter, Color = UiGoldText },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "4 0", OffsetMax = "0 0" }
            }, EntryUi);

            CuiHelper.AddUi(player, ui);
        }

        private void OpenForgePanel(BasePlayer player)
        {
            if (!views.TryGetValue(player.userID, out ForgeViewState view))
            {
                view = new ForgeViewState();
                views[player.userID] = view;
            }
            view.Notice = null;
            DrawForgePanel(player, view);
        }

        private void DrawForgePanel(BasePlayer player, ForgeViewState view)
        {
            if (player == null || !player.IsConnected) return;
            CuiHelper.DestroyUi(player, PanelUi);

            List<Item> guns = GetPlayerM249s(player);
            Item selected = null;
            for (int i = 0; i < guns.Count; i++)
            {
                if (guns[i].uid.Value == view.SelectedUid)
                {
                    selected = guns[i];
                    break;
                }
            }
            if (selected == null && guns.Count > 0)
            {
                selected = guns[0];
                view.SelectedUid = selected.uid.Value;
            }

            const int perPage = 6;
            int maxPage = Math.Max(0, (guns.Count - 1) / perPage);
            view.Page = Mathf.Clamp(view.Page, 0, maxPage);

            var ui = new CuiElementContainer();
            // Root modal panel (680 x 430) with Gruvbox 1px sharp frame
            ui.Add(new CuiPanel
            {
                Image = { Color = UiBg },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-340 -215", OffsetMax = "340 215" },
                CursorEnabled = true
            }, "Overlay", PanelUi);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0", OffsetMin = "0 0", OffsetMax = "0 1" } }, PanelUi);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "1 0" } }, PanelUi);
            ui.Add(new CuiPanel { Image = { Color = UiLine }, RectTransform = { AnchorMin = "1 0", AnchorMax = "1 1", OffsetMin = "-1 0", OffsetMax = "0 0" } }, PanelUi);

            // Header bar (54px)
            AddBox(ui, PanelUi, UiHeader, 0, 0, 680, 54);
            AddBox(ui, PanelUi, UiGoldBar, 0, 0, 680, 2);
            AddBox(ui, PanelUi, UiLine, 0, 54, 680, 1);
            AddLabel(ui, PanelUi, L(player, "Title"), 18, 6, 420, 24, 17, UiGoldText, TextAnchor.MiddleLeft);
            AddLabel(ui, PanelUi, L(player, "Subtitle"), 18, 30, 560, 18, 11, UiMuted, TextAnchor.MiddleLeft);
            AddButton(ui, PanelUi, L(player, "Close"), "m249forge.ui close", 636, 12, 30, 30, UiRedSoft, UiRedText, 16);

            // Left list column (260px wide)
            AddBox(ui, PanelUi, "0.075 0.075 0.070 0.85", 16, 68, 254, 314);
            if (guns.Count == 0)
            {
                AddLabel(ui, PanelUi, L(player, "NoGun"), 24, 190, 238, 30, 13, UiMuted, TextAnchor.MiddleCenter);
            }
            else
            {
                int start = view.Page * perPage;
                int count = Math.Min(perPage, guns.Count - start);
                for (int i = 0; i < count; i++)
                {
                    Item gun = guns[start + i];
                    bool isSel = selected != null && gun.uid.Value == selected.uid.Value;
                    TryGetForgedLevel(gun, out int lvl);
                    int mult = GetMultiplierForLevel(lvl);
                    int y = 76 + i * 44;

                    string rowName = $"{PanelUi}.row.{i}";
                    AddBox(ui, PanelUi, isSel ? UiCardSel : UiCard, 22, y, 242, 38, rowName);
                    if (isSel) AddBox(ui, rowName, UiGoldBar, 0, 0, 3, 38);
                    AddItemIcon(ui, rowName, gun, 8, 5, 28, 28);

                    string tag = lvl > 0 ? $"M249 · {L(player, "MultSuffix", mult)}" : "M249 · 1x";
                    int hpPct = gun.maxCondition > 0f ? Mathf.RoundToInt((gun.condition / gun.maxCondition) * 100f) : 0;
                    AddLabel(ui, rowName, $"{tag}   <color=#9E9D96>({hpPct}%)</color>", 42, 0, 194, 38, 12,
                        lvl > 0 ? UiGoldText : UiTitle, TextAnchor.MiddleLeft);
                    AddButton(ui, rowName, "", $"m249forge.ui select {gun.uid.Value}", 0, 0, 242, 38, "0 0 0 0", "0 0 0 0", 10);
                }

                if (maxPage > 0)
                {
                    if (view.Page > 0)
                        AddButton(ui, PanelUi, L(player, "Prev"), $"m249forge.ui page {view.Page - 1}", 22, 346, 74, 26, UiBtn, UiTitle, 11);
                    AddLabel(ui, PanelUi, $"{view.Page + 1} / {maxPage + 1}", 102, 346, 82, 26, 11, UiMuted, TextAnchor.MiddleCenter);
                    if (view.Page < maxPage)
                        AddButton(ui, PanelUi, L(player, "Next"), $"m249forge.ui page {view.Page + 1}", 190, 346, 74, 26, UiBtn, UiTitle, 11);
                }
            }

            // Right detail column (380px wide)
            AddBox(ui, PanelUi, UiCard, 284, 68, 380, 314);
            if (selected != null)
            {
                TryGetForgedLevel(selected, out int curLevel);
                int curMult = GetMultiplierForLevel(curLevel);

                AddItemIcon(ui, PanelUi, selected, 304, 84, 64, 64);
                AddLabel(ui, PanelUi, curLevel > 0 ? $"M249 · {L(player, "MultSuffix", curMult)}" : "M249 (Stock 1x)",
                    382, 88, 268, 28, 17, UiGoldText, TextAnchor.MiddleLeft);

                if (curLevel >= settings.Tiers.Count)
                {
                    AddLabel(ui, PanelUi, L(player, "MaxReached", curMult), 382, 118, 268, 24, 13, UiGreenText, TextAnchor.MiddleLeft);
                }
                else
                {
                    ForgeTier next = settings.Tiers[curLevel];
                    int stockDonors = 0;
                    for (int i = 0; i < guns.Count; i++)
                    {
                        if (!ReferenceEquals(guns[i], selected) && IsStockM249(guns[i]))
                            stockDonors++;
                    }
                    double balance = GetBalance(player.userID);
                    bool enoughGuns = stockDonors >= next.MaterialGuns;
                    bool enoughCoins = balance >= next.CatCoins;

                    AddLabel(ui, PanelUi, $"{L(player, "MultSuffix", curMult)}  ->  {L(player, "MultSuffix", next.Multiplier)}",
                        382, 118, 268, 26, 15, UiGreenText, TextAnchor.MiddleLeft);

                    AddBox(ui, PanelUi, UiLine, 302, 162, 344, 1);

                    AddLabel(ui, PanelUi, L(player, "Materials", stockDonors, next.MaterialGuns),
                        304, 176, 340, 26, 14, enoughGuns ? UiTitle : UiRedText, TextAnchor.MiddleLeft);
                    AddLabel(ui, PanelUi, L(player, "Coins", next.CatCoins.ToString("N0", CultureInfo.InvariantCulture)),
                        304, 206, 340, 26, 14, enoughCoins ? UiGoldText : UiRedText, TextAnchor.MiddleLeft);
                    AddLabel(ui, PanelUi, L(player, "Balance", Math.Floor(balance).ToString("N0", CultureInfo.InvariantCulture)),
                        304, 234, 340, 22, 12, UiMuted, TextAnchor.MiddleLeft);

                    bool canForge = enoughGuns && enoughCoins;
                    AddButton(ui, PanelUi, L(player, "UpgradeButton", next.Multiplier), "m249forge.ui upgrade",
                        304, 274, 340, 40, canForge ? UiBtnGreen : UiBtnMuted, canForge ? UiTitle : UiMuted, 15);
                }
            }

            if (!string.IsNullOrEmpty(view.Notice))
            {
                AddLabel(ui, PanelUi, view.Notice, 300, 328, 348, 44, 12,
                    view.NoticeError ? UiRedText : UiGreenText, TextAnchor.MiddleCenter);
            }

            // Footer
            AddBox(ui, PanelUi, UiLine, 0, 394, 680, 1);
            AddLabel(ui, PanelUi, L(player, "FooterHint"), 16, 398, 648, 26, 11, UiMuted, TextAnchor.MiddleCenter);

            CuiHelper.AddUi(player, ui);
        }

        private static void AddBox(CuiElementContainer ui, string parent, string color, int x, int y, int w, int h, string name = null)
        {
            ui.Add(new CuiPanel
            {
                Image = { Color = color },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent, name);
        }

        private static void AddLabel(CuiElementContainer ui, string parent, string text, int x, int y, int w, int h, int size, string color, TextAnchor align)
        {
            ui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = size, Color = color, Align = align },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private static void AddButton(CuiElementContainer ui, string parent, string text, string command, int x, int y, int w, int h, string bg, string fg, int size)
        {
            ui.Add(new CuiButton
            {
                Button = { Command = command, Color = bg },
                Text = { Text = text, FontSize = size, Color = fg, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
            }, parent);
        }

        private static void AddItemIcon(CuiElementContainer ui, string parent, Item item, int x, int y, int w, int h)
        {
            ui.Add(new CuiElement
            {
                Parent = parent,
                Components =
                {
                    new CuiImageComponent { ItemId = item.info.itemid, SkinId = item.skin },
                    new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "0 1", OffsetMin = $"{x} {-(y + h)}", OffsetMax = $"{x + w} {-y}" }
                }
            });
        }

        #endregion
    }
}
