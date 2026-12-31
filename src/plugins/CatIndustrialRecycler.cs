using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("CatIndustrialRecycler", "OWALabuy", "1.0.0")]
    [Description("Dedicated industrial recycler item with built-in storage adaptor, split IO slots, and auto-start")]
    public class CatIndustrialRecycler : RustPlugin
    {
        private const string RecyclerPrefab = "assets/bundled/prefabs/static/recycler_static.prefab";
        private const string AdaptorPrefab = "assets/prefabs/deployable/playerioents/industrialadaptors/storageadaptor.deployed.prefab";
        private const string PatchId = "catserver.catindustrialrecycler";
        private const string PermissionAdmin = "catindustrialrecycler.admin";

        private static CatIndustrialRecycler _instance;

        private PluginConfig _config;
        private Harmony _harmony;

        private readonly Dictionary<ulong, Recycler> _industrialRecyclers = new Dictionary<ulong, Recycler>();
        private readonly Dictionary<ulong, ulong> _adaptorToRecycler = new Dictionary<ulong, ulong>();
        private readonly List<ulong> _groundCheckBuffer = new List<ulong>();

        private Timer _groundCheckTimer;
        private int _groundLayerMask;

        #region Config

        private class PluginConfig
        {
            [JsonProperty("Item Shortname")]
            public string ItemShortname = "box.repair.bench";

            [JsonProperty("Item Skin ID")]
            public ulong ItemSkinId = 910261201UL;

            [JsonProperty("Item Display Name")]
            public string ItemDisplayName = "工业分解机 / Industrial Recycler";

            [JsonProperty("Adaptor Local Position")]
            public Vector3Config AdaptorLocalPosition = new Vector3Config(-0.80f, 1.49f, 0.13f);

            [JsonProperty("Adaptor Local Rotation")]
            public Vector3Config AdaptorLocalRotation = new Vector3Config(0f, 0f, 0f);

            [JsonProperty("Auto Start On Pipe Transfer")]
            public bool AutoStartOnTransfer = true;

            [JsonProperty("Require Power On Adaptor To Auto Start")]
            public bool RequirePowerToAutoStart = false;

            [JsonProperty("Min Free Output Slots To Auto Start")]
            public int MinFreeOutputSlotsToAutoStart = 1;

            [JsonProperty("Pickup Settings")]
            public PickupConfig Pickup = new PickupConfig();

            [JsonProperty("Ground Check Settings")]
            public GroundConfig Ground = new GroundConfig();

            [JsonProperty("Damage Settings")]
            public DamageConfig Damage = new DamageConfig();
        }

        private class Vector3Config
        {
            public float X;
            public float Y;
            public float Z;

            public Vector3Config() { }

            public Vector3Config(float x, float y, float z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            public Vector3 ToVector3() => new Vector3(X, Y, Z);
        }

        private class PickupConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Require Building Privilege")]
            public bool RequireBuildingPrivilege = true;

            [JsonProperty("Only Owner Or Team")]
            public bool OnlyOwnerOrTeam = true;

            [JsonProperty("Allow Owner Teammates")]
            public bool AllowOwnerTeammates = true;

            [JsonProperty("Damaged Cooldown Seconds")]
            public float DamagedCooldownSeconds = 30f;
        }

        private class GroundConfig
        {
            [JsonProperty("Check Ground Support")]
            public bool CheckGround = true;

            [JsonProperty("Check Interval Seconds")]
            public float CheckIntervalSeconds = 5f;

            [JsonProperty("Drop Item On Missing Ground")]
            public bool DropItemOnDestroy = true;

            [JsonProperty("Destroy Effect Prefab")]
            public string DestroyEffectPrefab = "assets/bundled/prefabs/fx/item_break.prefab";
        }

        private class DamageConfig
        {
            [JsonProperty("Allow Damage")]
            public bool AllowDamage = false;

            [JsonProperty("Reduce Damage Percent")]
            public float ReduceDamagePercent = 50f;
        }

        protected override void LoadDefaultConfig()
        {
            _config = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            bool shouldSave = true;
            try
            {
                _config = Config.ReadObject<PluginConfig>();
                if (_config == null)
                {
                    PrintWarning("CatIndustrialRecycler config empty or invalid; using defaults in memory without overwriting file.");
                    _config = new PluginConfig();
                    shouldSave = false;
                }
            }
            catch (Exception ex)
            {
                PrintWarning("Invalid CatIndustrialRecycler config; using defaults in memory without overwriting file: " + ex.Message);
                _config = new PluginConfig();
                shouldSave = false;
            }

            if (string.IsNullOrWhiteSpace(_config.ItemShortname))
            {
                _config.ItemShortname = "box.repair.bench";
            }

            if (_config.ItemSkinId == 0UL)
            {
                _config.ItemSkinId = 910261201UL;
            }

            if (_config.AdaptorLocalPosition == null)
            {
                _config.AdaptorLocalPosition = new Vector3Config(-0.80f, 1.49f, 0.13f);
            }

            if (_config.AdaptorLocalRotation == null)
            {
                _config.AdaptorLocalRotation = new Vector3Config(0f, 0f, 0f);
            }

            if (_config.Pickup == null)
            {
                _config.Pickup = new PickupConfig();
            }

            if (_config.Ground == null)
            {
                _config.Ground = new GroundConfig();
            }

            if (_config.Damage == null)
            {
                _config.Damage = new DamageConfig();
            }

            _config.MinFreeOutputSlotsToAutoStart = Mathf.Clamp(_config.MinFreeOutputSlotsToAutoStart, 0, 6);
            _config.Ground.CheckIntervalSeconds = Mathf.Max(2f, _config.Ground.CheckIntervalSeconds);
            _config.Damage.ReduceDamagePercent = Mathf.Clamp(_config.Damage.ReduceDamagePercent, 0f, 100f);

            if (shouldSave)
            {
                SaveConfig();
            }
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(_config, true);
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["ItemName"] = "Industrial Recycler",
                ["Pickup"] = "Industrial Recycler picked up.",
                ["PickupDropped"] = "Inventory full. Industrial Recycler dropped at your feet.",
                ["Receive"] = "Received Industrial Recycler x{0}.",
                ["Disabled"] = "Industrial Recycler pickup is disabled.",
                ["Build"] = "You need building privilege here.",
                ["Damaged"] = "Recently damaged. Wait {0}s before picking up.",
                ["Owner"] = "Only the owner or teammates can pick this up.",
                ["OwnerOnly"] = "Only the owner can pick this up.",
                ["NoPermission"] = "No permission.",
                ["CannotPickupAdaptor"] = "Built-in adaptor cannot be removed. Hit with a hammer to pick up the Industrial Recycler.",
                ["CannotRemove"] = "Industrial Recycler and its built-in adaptor cannot be removed with the removal tool. Hit with a hammer to pick up.",
                ["CannotModifyItem"] = "Industrial Recycler cannot be recycled or reskinned."
            }, this, "en");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["ItemName"] = "工业分解机",
                ["Pickup"] = "已收回工业分解机。",
                ["PickupDropped"] = "背包已满，工业分解机已掉落在脚下。",
                ["Receive"] = "已获得工业分解机 x{0}。",
                ["Disabled"] = "当前已关闭工业分解机回收。",
                ["Build"] = "需要此处的建筑权限才能收回。",
                ["Damaged"] = "刚刚受到伤害，请等待 {0} 秒后再收回。",
                ["Owner"] = "仅物主或队友可以收回这台工业分解机。",
                ["OwnerOnly"] = "仅物主可以收回这台工业分解机。",
                ["NoPermission"] = "没有权限。",
                ["CannotPickupAdaptor"] = "内置工业适配器不可单独拆下，请用锤子敲击整机收回。",
                ["CannotRemove"] = "工业分解机及其内置适配器不可用拆除工具移除，请用锤子敲击整机收回。",
                ["CannotModifyItem"] = "工业分解机不可分解或改皮肤。"
            }, this, "zh-CN");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["ItemName"] = "Промышленный переработчик",
                ["Pickup"] = "Промышленный переработчик подобран.",
                ["PickupDropped"] = "Инвентарь полон. Промышленный переработчик выброшен под ноги.",
                ["Receive"] = "Получен промышленный переработчик x{0}.",
                ["Disabled"] = "Подбор промышленных переработчиков отключён.",
                ["Build"] = "Нужны права на строительство.",
                ["Damaged"] = "Недавно повреждён. Подождите {0} сек.",
                ["Owner"] = "Подобрать может только владелец или тиммейты.",
                ["OwnerOnly"] = "Подобрать может только владелец.",
                ["NoPermission"] = "Нет прав.",
                ["CannotPickupAdaptor"] = "Встроенный адаптер нельзя снять отдельно. Ударьте киянкой, чтобы забрать переработчик.",
                ["CannotRemove"] = "Промышленный переработчик и встроенный адаптер нельзя удалить инструментом удаления. Ударьте киянкой, чтобы забрать.",
                ["CannotModifyItem"] = "Промышленный переработчик нельзя переработать или перекрасить."
            }, this, "ru");
        }

        private string ResolveLang(string userId)
        {
            if (string.IsNullOrEmpty(userId))
            {
                return "en";
            }

            string code = lang.GetLanguage(userId) ?? "en";
            if (code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
            {
                return "ru";
            }

            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                return "zh-CN";
            }

            return "en";
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string template = lang.GetMessageByLanguage(key, this, player != null ? ResolveLang(player.UserIDString) : "en");
            return args != null && args.Length > 0 ? string.Format(template, args) : template;
        }

        private void Reply(BasePlayer player, string key, params object[] args)
        {
            if (player == null)
            {
                return;
            }

            player.ChatMessage(Msg(player, key, args));
        }

        #endregion

        #region Lifecycle & Harmony

        private void Init()
        {
            _instance = this;
            permission.RegisterPermission(PermissionAdmin, this);
            _groundLayerMask = LayerMask.GetMask("Terrain", "Construction", "World", "Deployed");
        }

        private void OnServerInitialized()
        {
            ApplyHarmonyPatches();
            ScanExistingRecyclers();
            UpdateGroundCheckTimer();
        }

        private void Unload()
        {
            try
            {
                _groundCheckTimer?.Destroy();
                _groundCheckTimer = null;
            }
            finally
            {
                try
                {
                    _harmony?.UnpatchAll(PatchId);
                }
                catch (Exception ex)
                {
                    PrintError($"Failed unpatching Harmony: {ex.Message}");
                }

                _harmony = null;
                _industrialRecyclers.Clear();
                _adaptorToRecycler.Clear();
                _groundCheckBuffer.Clear();
                _instance = null;
            }
        }

        private void ApplyHarmonyPatches()
        {
            // Surgical O(1) patches on IndustrialStorageAdaptor (only called during conveyor ticks,
            // not hot entity hooks) to split Recycler slots into Input (0..5) and Output (6..11)
            // and trigger event-driven auto-start when industrial transfers finish.
            _harmony = new Harmony(PatchId);
            try
            {
                MethodInfo inputRange = AccessTools.Method(typeof(IndustrialStorageAdaptor), nameof(IndustrialStorageAdaptor.InputSlotRange), new[] { typeof(int) });
                MethodInfo outputRange = AccessTools.Method(typeof(IndustrialStorageAdaptor), nameof(IndustrialStorageAdaptor.OutputSlotRange), new[] { typeof(int) });
                MethodInfo transferEnd = AccessTools.Method(typeof(IndustrialStorageAdaptor), nameof(IndustrialStorageAdaptor.OnStorageItemTransferEnd), Type.EmptyTypes);

                if (inputRange != null)
                {
                    _harmony.Patch(inputRange, prefix: new HarmonyMethod(typeof(AdaptorPatches), nameof(AdaptorPatches.InputSlotRangePrefix)));
                }
                else
                {
                    PrintError("Could not find IndustrialStorageAdaptor.InputSlotRange to patch.");
                }

                if (outputRange != null)
                {
                    _harmony.Patch(outputRange, prefix: new HarmonyMethod(typeof(AdaptorPatches), nameof(AdaptorPatches.OutputSlotRangePrefix)));
                }
                else
                {
                    PrintError("Could not find IndustrialStorageAdaptor.OutputSlotRange to patch.");
                }

                if (transferEnd != null)
                {
                    _harmony.Patch(transferEnd, postfix: new HarmonyMethod(typeof(AdaptorPatches), nameof(AdaptorPatches.OnTransferEndPostfix)));
                }
                else
                {
                    PrintError("Could not find IndustrialStorageAdaptor.OnStorageItemTransferEnd to patch.");
                }
            }
            catch (Exception ex)
            {
                PrintError($"Failed applying Harmony patches; rolling back: {ex.Message}");
                try
                {
                    _harmony.UnpatchAll(PatchId);
                }
                catch (Exception unpatchEx)
                {
                    PrintError($"Failed rolling back Harmony patches: {unpatchEx.Message}");
                }
                _harmony = null;
            }
        }

        private static class AdaptorPatches
        {
            public static bool InputSlotRangePrefix(IndustrialStorageAdaptor __instance, ref Vector2i __result)
            {
                if (__instance != null && __instance.cachedParent is Recycler)
                {
                    __result = new Vector2i(0, 5);
                    return false;
                }

                return true;
            }

            public static bool OutputSlotRangePrefix(IndustrialStorageAdaptor __instance, ref Vector2i __result)
            {
                if (__instance != null && __instance.cachedParent is Recycler)
                {
                    __result = new Vector2i(6, 11);
                    return false;
                }

                return true;
            }

            public static void OnTransferEndPostfix(IndustrialStorageAdaptor __instance)
            {
                if (__instance != null && __instance.cachedParent is Recycler recycler)
                {
                    _instance?.HandleIndustrialTransferEnd(__instance, recycler);
                }
            }
        }

        #endregion

        #region Tracking & Spawning

        private void ScanExistingRecyclers()
        {
            _industrialRecyclers.Clear();
            _adaptorToRecycler.Clear();

            foreach (BaseNetworkable netEntity in BaseNetworkable.serverEntities)
            {
                Recycler recycler = netEntity as Recycler;
                if (recycler == null || recycler.IsDestroyed || !IsIndustrialRecyclerSkin(recycler.skinID))
                {
                    continue;
                }

                RegisterRecycler(recycler, ensureAdaptor: true);
            }
        }

        private bool IsIndustrialRecyclerSkin(ulong skinId)
        {
            return skinId != 0UL && skinId == _config.ItemSkinId;
        }

        private void RegisterRecycler(Recycler recycler, bool ensureAdaptor)
        {
            if (recycler == null || recycler.IsDestroyed || recycler.net == null)
            {
                return;
            }

            recycler.allowSorting = false;
            ulong recId = recycler.net.ID.Value;
            _industrialRecyclers[recId] = recycler;

            IndustrialStorageAdaptor adaptor = FindChildAdaptor(recycler);
            if (adaptor == null && ensureAdaptor)
            {
                adaptor = AttachBuiltInAdaptor(recycler);
            }

            if (adaptor != null && !adaptor.IsDestroyed && adaptor.net != null)
            {
                ConfigureBuiltInAdaptor(adaptor, recycler.OwnerID);
                _adaptorToRecycler[adaptor.net.ID.Value] = recId;
            }
        }

        private IndustrialStorageAdaptor FindChildAdaptor(Recycler recycler)
        {
            if (recycler == null || recycler.children == null)
            {
                return null;
            }

            for (int i = 0; i < recycler.children.Count; i++)
            {
                IndustrialStorageAdaptor adaptor = recycler.children[i] as IndustrialStorageAdaptor;
                if (adaptor != null && !adaptor.IsDestroyed)
                {
                    return adaptor;
                }
            }

            return null;
        }

        private IndustrialStorageAdaptor AttachBuiltInAdaptor(Recycler recycler)
        {
            if (recycler == null || recycler.IsDestroyed)
            {
                return null;
            }

            BaseEntity entity = GameManager.server.CreateEntity(AdaptorPrefab, recycler.transform.position, recycler.transform.rotation);
            IndustrialStorageAdaptor adaptor = entity as IndustrialStorageAdaptor;
            if (adaptor == null)
            {
                if (entity != null && !entity.IsDestroyed)
                {
                    entity.Kill();
                }

                PrintError($"Failed creating IndustrialStorageAdaptor from {AdaptorPrefab}");
                return null;
            }

            adaptor.OwnerID = 0UL;
            adaptor.skinID = _config.ItemSkinId;
            adaptor.enableSaving = true;
            adaptor.SetParent(recycler, false, false);
            adaptor.transform.localPosition = _config.AdaptorLocalPosition.ToVector3();
            adaptor.transform.localRotation = Quaternion.Euler(_config.AdaptorLocalRotation.ToVector3());
            adaptor.Spawn();
            ConfigureBuiltInAdaptor(adaptor, recycler.OwnerID);
            adaptor.SendNetworkUpdateImmediate();
            return adaptor;
        }

        private void ConfigureBuiltInAdaptor(IndustrialStorageAdaptor adaptor, ulong ownerId)
        {
            adaptor.OwnerID = 0UL;
            adaptor.skinID = _config.ItemSkinId;
            adaptor.enableSaving = true;
            adaptor.pickup.enabled = false;
        }

        private Recycler SpawnIndustrialRecycler(Vector3 position, Quaternion rotation, ulong ownerId)
        {
            BaseEntity entity = GameManager.server.CreateEntity(RecyclerPrefab, position, rotation);
            Recycler recycler = entity as Recycler;
            if (recycler == null)
            {
                if (entity != null && !entity.IsDestroyed)
                {
                    entity.Kill();
                }

                PrintError($"Failed creating Recycler from {RecyclerPrefab}");
                return null;
            }

            recycler.skinID = _config.ItemSkinId;
            recycler.OwnerID = ownerId;
            recycler.allowSorting = false;
            recycler.enableSaving = true;
            recycler.Spawn();

            RegisterRecycler(recycler, ensureAdaptor: true);
            UpdateGroundCheckTimer();
            return recycler;
        }

        private void UpdateGroundCheckTimer()
        {
            if (!_config.Ground.CheckGround || _industrialRecyclers.Count == 0)
            {
                _groundCheckTimer?.Destroy();
                _groundCheckTimer = null;
                return;
            }

            if (_groundCheckTimer == null)
            {
                _groundCheckTimer = timer.Every(_config.Ground.CheckIntervalSeconds, CheckGroundAll);
            }
        }

        private void CheckGroundAll()
        {
            if (_industrialRecyclers.Count == 0)
            {
                UpdateGroundCheckTimer();
                return;
            }

            _groundCheckBuffer.Clear();
            foreach (ulong id in _industrialRecyclers.Keys)
            {
                _groundCheckBuffer.Add(id);
            }

            for (int i = 0; i < _groundCheckBuffer.Count; i++)
            {
                ulong id = _groundCheckBuffer[i];
                if (!_industrialRecyclers.TryGetValue(id, out Recycler recycler))
                {
                    continue;
                }

                if (recycler == null || recycler.IsDestroyed)
                {
                    UntrackRecycler(id);
                    continue;
                }

                if (recycler.HasParent())
                {
                    continue;
                }

                Vector3 origin = recycler.transform.position + new Vector3(0f, 0.15f, 0f);
                bool hasSupport = Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 4f, _groundLayerMask) && hit.distance <= 0.35f;
                if (!hasSupport)
                {
                    HandleGroundMissing(recycler);
                }
            }

            UpdateGroundCheckTimer();
        }

        private void HandleGroundMissing(Recycler recycler)
        {
            Vector3 dropPos = recycler.transform.position + new Vector3(0f, 0.35f, 0f);
            DestroyIndustrialRecycler(recycler, dropContents: true);

            if (_config.Ground.DropItemOnDestroy)
            {
                Item item = CreateIndustrialRecyclerItem();
                item?.Drop(dropPos, Vector3.down);
            }

            if (!string.IsNullOrEmpty(_config.Ground.DestroyEffectPrefab))
            {
                Effect.server.Run(_config.Ground.DestroyEffectPrefab, dropPos);
            }
        }

        private void DestroyIndustrialRecycler(Recycler recycler, bool dropContents)
        {
            if (recycler == null || recycler.IsDestroyed)
            {
                return;
            }

            ulong recId = recycler.net != null ? recycler.net.ID.Value : 0UL;
            IndustrialStorageAdaptor adaptor = FindChildAdaptor(recycler);

            if (dropContents)
            {
                recycler.DropItems();
            }

            if (adaptor != null && !adaptor.IsDestroyed)
            {
                if (adaptor.net != null)
                {
                    _adaptorToRecycler.Remove(adaptor.net.ID.Value);
                }

                adaptor.ClearConnections();
                adaptor.Kill();
            }

            UntrackRecycler(recId);
            recycler.Kill();
        }

        private void UntrackRecycler(ulong recId)
        {
            if (recId == 0UL)
            {
                return;
            }

            _industrialRecyclers.Remove(recId);
            List<ulong> staleAdaptors = null;
            foreach (KeyValuePair<ulong, ulong> kv in _adaptorToRecycler)
            {
                if (kv.Value == recId)
                {
                    if (staleAdaptors == null)
                    {
                        staleAdaptors = new List<ulong>();
                    }

                    staleAdaptors.Add(kv.Key);
                }
            }

            if (staleAdaptors != null)
            {
                for (int i = 0; i < staleAdaptors.Count; i++)
                {
                    _adaptorToRecycler.Remove(staleAdaptors[i]);
                }
            }
        }

        #endregion

        #region Auto-Start Logic

        private void HandleIndustrialTransferEnd(IndustrialStorageAdaptor adaptor, Recycler recycler)
        {
            if (!_config.AutoStartOnTransfer || recycler == null || recycler.IsDestroyed || recycler.net == null)
            {
                return;
            }

            if (!_industrialRecyclers.ContainsKey(recycler.net.ID.Value))
            {
                return;
            }

            if (recycler.IsOn())
            {
                return;
            }

            if (_config.RequirePowerToAutoStart && !adaptor.IsPowered())
            {
                return;
            }

            if (recycler.GetRecyclerState() == Recycler.RecyclerState.Unpowered)
            {
                return;
            }

            if (!recycler.HasRecyclable())
            {
                return;
            }

            if (CountFreeOutputSlots(recycler) < _config.MinFreeOutputSlotsToAutoStart)
            {
                return;
            }

            recycler.StartRecycling();
        }

        private static int CountFreeOutputSlots(Recycler recycler)
        {
            ItemContainer container = recycler?.inventory;
            if (container == null)
            {
                return 0;
            }

            int free = 0;
            for (int slot = 6; slot < 12; slot++)
            {
                if (container.GetSlot(slot) == null)
                {
                    free++;
                }
            }

            return free;
        }

        #endregion

        #region Oxide Hooks

        private void OnEntityBuilt(Planner planner, GameObject go)
        {
            BaseEntity deployed = go != null ? go.ToBaseEntity() : null;
            if (deployed == null || !IsIndustrialRecyclerSkin(deployed.skinID))
            {
                return;
            }

            Vector3 pos = deployed.transform.position;
            Quaternion rot = deployed.transform.rotation;
            ulong ownerId = deployed.OwnerID;

            Recycler recycler = SpawnIndustrialRecycler(pos, rot, ownerId);
            if (recycler == null)
            {
                BasePlayer builder = planner != null ? planner.GetOwnerPlayer() : null;
                if (builder == null && ownerId != 0UL)
                {
                    builder = BasePlayer.FindByID(ownerId) ?? BasePlayer.FindSleeping(ownerId);
                }

                if (!deployed.IsDestroyed)
                {
                    deployed.Kill();
                }

                Item refund = CreateIndustrialRecyclerItem(1);
                if (refund != null)
                {
                    if (builder != null)
                    {
                        if (!TryGiveToPlayerContainers(builder, refund))
                        {
                            refund.Drop(builder.GetDropPosition(), builder.GetDropVelocity());
                            Reply(builder, "PickupDropped");
                        }
                    }
                    else
                    {
                        refund.Drop(pos + new Vector3(0f, 0.35f, 0f), Vector3.down);
                    }
                }

                return;
            }

            deployed.transform.position -= new Vector3(0f, 3f, 0f);
            deployed.SendNetworkUpdate();

            NextFrame(() =>
            {
                if (deployed != null && !deployed.IsDestroyed)
                {
                    if (recycler != null && !recycler.IsDestroyed && deployed.HasParent())
                    {
                        recycler.SetParent(deployed.GetParentEntity(), true, true);
                    }

                    deployed.Kill();
                }
            });
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity == null || entity.net == null)
            {
                return;
            }

            ulong id = entity.net.ID.Value;
            if (_industrialRecyclers.ContainsKey(id))
            {
                UntrackRecycler(id);
                UpdateGroundCheckTimer();
                return;
            }

            if (_adaptorToRecycler.ContainsKey(id))
            {
                _adaptorToRecycler.Remove(id);
            }
        }

        private object CheckRemoveBlocked(BasePlayer player, BaseEntity entity)
        {
            if (_industrialRecyclers.Count == 0 && _adaptorToRecycler.Count == 0)
            {
                return null;
            }

            if (entity == null || entity.net == null)
            {
                return null;
            }

            ulong id = entity.net.ID.Value;
            if (_industrialRecyclers.ContainsKey(id)
                || _adaptorToRecycler.ContainsKey(id)
                || (entity is IndustrialStorageAdaptor && entity.GetParentEntity() is Recycler))
            {
                return Msg(player, "CannotRemove");
            }

            return null;
        }

        private object canRemove(BasePlayer player, BaseEntity entity)
        {
            return CheckRemoveBlocked(player, entity);
        }

        private object CanAdminRemove(BasePlayer player, BaseEntity entity)
        {
            return CheckRemoveBlocked(player, entity);
        }

        private bool IsIndustrialRecyclerItem(Item item)
        {
            return item != null
                && item.info != null
                && item.info.shortname == _config.ItemShortname
                && IsIndustrialRecyclerSkin(item.skin);
        }

        private object CanRecycle(Recycler recycler, Item item)
        {
            return IsIndustrialRecyclerItem(item) ? (object)false : null;
        }

        private object CanBeRecycled(Item item, Recycler recycler)
        {
            return IsIndustrialRecyclerItem(item) ? (object)false : null;
        }

        private object OnItemRecycle(Item item, Recycler recycler)
        {
            return IsIndustrialRecyclerItem(item) ? (object)false : null;
        }

        private object OnItemSkinChange(int skinId, Item item, RepairBench bench, BasePlayer player)
        {
            if (IsIndustrialRecyclerItem(item) || (skinId != 0 && (ulong)(uint)skinId == _config.ItemSkinId))
            {
                if (player != null)
                {
                    Reply(player, "CannotModifyItem");
                }

                return false;
            }

            return null;
        }

        private object CanPickupEntity(BasePlayer player, BaseEntity entity)
        {
            if (entity == null || entity.net == null || _adaptorToRecycler.Count == 0)
            {
                return null;
            }

            if (_adaptorToRecycler.ContainsKey(entity.net.ID.Value))
            {
                if (player != null)
                {
                    Reply(player, "CannotPickupAdaptor");
                }

                return false;
            }

            return null;
        }

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null || entity.net == null)
            {
                return null;
            }

            if (_industrialRecyclers.Count == 0 && _adaptorToRecycler.Count == 0)
            {
                return null;
            }

            ulong id = entity.net.ID.Value;
            if (_adaptorToRecycler.ContainsKey(id))
            {
                return true;
            }

            if (!_industrialRecyclers.ContainsKey(id))
            {
                return null;
            }

            if (!_config.Damage.AllowDamage)
            {
                return true;
            }

            if (info != null && _config.Damage.ReduceDamagePercent > 0f)
            {
                float scale = 1f - (_config.Damage.ReduceDamagePercent / 100f);
                info.damageTypes.ScaleAll(Mathf.Clamp01(scale));
            }

            return null;
        }

        private void OnHammerHit(BasePlayer player, HitInfo info)
        {
            if (player == null || info == null || info.HitEntity == null || info.HitEntity.net == null)
            {
                return;
            }

            if (_industrialRecyclers.Count == 0)
            {
                return;
            }

            ulong hitId = info.HitEntity.net.ID.Value;
            Recycler recycler = null;
            if (!_industrialRecyclers.TryGetValue(hitId, out recycler))
            {
                if (!_adaptorToRecycler.TryGetValue(hitId, out ulong parentRecId) || !_industrialRecyclers.TryGetValue(parentRecId, out recycler))
                {
                    return;
                }
            }

            if (recycler == null || recycler.IsDestroyed)
            {
                return;
            }

            NextFrame(() =>
            {
                if (player != null && player.IsConnected && recycler != null && !recycler.IsDestroyed)
                {
                    TryPickup(player, recycler);
                }
            });
        }

        private void TryPickup(BasePlayer player, Recycler recycler)
        {
            if (!_config.Pickup.Enabled)
            {
                Reply(player, "Disabled");
                return;
            }

            if (_config.Pickup.RequireBuildingPrivilege && !player.CanBuild())
            {
                Reply(player, "Build");
                return;
            }

            if (_config.Pickup.OnlyOwnerOrTeam && recycler.OwnerID != 0UL && recycler.OwnerID != player.userID)
            {
                bool isTeammate = false;
                if (_config.Pickup.AllowOwnerTeammates && player.currentTeam != 0UL)
                {
                    RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindTeam(player.currentTeam);
                    if (team != null && team.members != null && team.members.Contains(recycler.OwnerID))
                    {
                        isTeammate = true;
                    }
                }

                if (!isTeammate)
                {
                    Reply(player, _config.Pickup.AllowOwnerTeammates ? "Owner" : "OwnerOnly");
                    return;
                }
            }

            if (_config.Damage.AllowDamage && _config.Pickup.DamagedCooldownSeconds > 0f && recycler.SecondsSinceDealtDamage < _config.Pickup.DamagedCooldownSeconds)
            {
                int remaining = Mathf.CeilToInt(_config.Pickup.DamagedCooldownSeconds - recycler.SecondsSinceDealtDamage);
                Reply(player, "Damaged", remaining);
                return;
            }

            Item item = CreateIndustrialRecyclerItem(1);
            if (item == null)
            {
                PrintError($"Failed creating Industrial Recycler item ({_config.ItemShortname}, skin {_config.ItemSkinId}) on pickup; preserving world entity.");
                return;
            }

            DestroyIndustrialRecycler(recycler, dropContents: true);
            UpdateGroundCheckTimer();

            if (!TryGiveToPlayerContainers(player, item))
            {
                item.Drop(player.GetDropPosition(), player.GetDropVelocity());
                Reply(player, "PickupDropped");
                return;
            }

            Reply(player, "Pickup");
        }

        private static bool TryGiveToPlayerContainers(BasePlayer player, Item item)
        {
            if (player?.inventory == null || item == null)
            {
                return false;
            }

            if (player.inventory.containerMain != null && item.MoveToContainer(player.inventory.containerMain))
            {
                return true;
            }

            if (player.inventory.containerBelt != null && item.MoveToContainer(player.inventory.containerBelt))
            {
                return true;
            }

            ItemContainer wearBackpack = player.inventory.GetBackpackWithInventory()?.contents;
            if (wearBackpack != null && item.MoveToContainer(wearBackpack))
            {
                return true;
            }

            return false;
        }

        #endregion

        #region Item & Shop Provider API

        private Item CreateIndustrialRecyclerItem(int amount = 1)
        {
            Item item = ItemManager.CreateByName(_config.ItemShortname, Mathf.Max(1, amount), _config.ItemSkinId);
            if (item != null)
            {
                item.name = _config.ItemDisplayName;
            }

            return item;
        }

        [HookMethod("CreateShopItem")]
        private Item CreateShopItem(string shortname, ulong skin)
        {
            if (shortname != _config.ItemShortname || skin != _config.ItemSkinId)
            {
                return null;
            }

            return CreateIndustrialRecyclerItem();
        }

        [HookMethod("IsShopItem")]
        private bool IsShopItem(Item item, string shortname, ulong skin)
        {
            if (item == null || item.info == null || !string.IsNullOrEmpty(item.text))
            {
                return false;
            }

            return shortname == _config.ItemShortname
                && skin == _config.ItemSkinId
                && item.info.shortname == _config.ItemShortname
                && item.skin == _config.ItemSkinId
                && item.blueprintTarget == 0
                && item.instanceData == null;
        }

        [HookMethod("GetShopDisplayName")]
        private string GetShopDisplayName(string shortname, ulong skinId, string userId)
        {
            if (shortname != _config.ItemShortname || skinId != _config.ItemSkinId)
            {
                return null;
            }

            string code = ResolveLang(userId);
            if (code == "zh-CN") return "工业分解机";
            if (code == "ru") return "Промышленный переработчик";
            return "Industrial Recycler";
        }

        #endregion

        #region Commands

        [ChatCommand("irecycler.give")]
        private void CmdChatGive(BasePlayer player, string command, string[] args)
        {
            if (!player.IsAdmin && !permission.UserHasPermission(player.UserIDString, PermissionAdmin))
            {
                Reply(player, "NoPermission");
                return;
            }

            int amount = 1;
            if (args != null && args.Length > 0 && int.TryParse(args[0], out int parsed))
            {
                amount = Mathf.Clamp(parsed, 1, 10);
            }

            GiveToPlayer(player, amount);
        }

        [ConsoleCommand("irecycler.give")]
        private void CmdConsoleGive(ConsoleSystem.Arg arg)
        {
            if (!arg.IsAdmin)
            {
                return;
            }

            if (arg.Args == null || arg.Args.Length == 0)
            {
                arg.ReplyWith("Usage: irecycler.give <playerNameOrId> [amount]");
                return;
            }

            string query = arg.GetString(0);
            BasePlayer target = BasePlayer.Find(query) ?? BasePlayer.FindSleeping(query);
            if (target == null)
            {
                arg.ReplyWith($"Player not found: {query}");
                return;
            }

            int amount = Mathf.Clamp(arg.GetInt(1, 1), 1, 10);
            GiveToPlayer(target, amount);
            arg.ReplyWith($"Gave {amount} Industrial Recycler(s) to {target.displayName} ({target.UserIDString}).");
        }

        [ConsoleCommand("irecycler.status")]
        private void CmdConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (!arg.IsAdmin)
            {
                return;
            }

            arg.ReplyWith(
                $"active={_industrialRecyclers.Count} adaptors={_adaptorToRecycler.Count} " +
                $"short={_config.ItemShortname} skin={_config.ItemSkinId} " +
                $"auto_start={_config.AutoStartOnTransfer} req_power={_config.RequirePowerToAutoStart} " +
                $"min_free_out={_config.MinFreeOutputSlotsToAutoStart} allow_dmg={_config.Damage.AllowDamage}"
            );
        }

        private void GiveToPlayer(BasePlayer player, int amount)
        {
            int given = 0;
            for (int i = 0; i < amount; i++)
            {
                Item item = CreateIndustrialRecyclerItem();
                if (item == null)
                {
                    continue;
                }

                if (!TryGiveToPlayerContainers(player, item))
                {
                    item.Drop(player.GetDropPosition(), player.GetDropVelocity());
                }

                given++;
            }

            if (given > 0)
            {
                Reply(player, "Receive", given);
            }
        }

        #endregion
    }
}
