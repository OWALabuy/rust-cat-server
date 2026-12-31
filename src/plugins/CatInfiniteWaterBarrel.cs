using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("CatInfiniteWaterBarrel", "OWALabuy", "1.0.0")]
    [Description("Infinite pure-water barrel with configurable high output flow, gravity bypass, hammer pickup, i18n, and GUIShop provider")]
    public class CatInfiniteWaterBarrel : RustPlugin
    {
        private const string PermissionAdmin = "catinfinitewaterbarrel.admin";
        private const string WaterShortname = "water";

        private PluginConfig _config;
        private bool _configLoadFailed;
        private ItemDefinition _waterDef;
        private int _groundLayerMask;

        private readonly Dictionary<ulong, LiquidContainer> _barrels = new Dictionary<ulong, LiquidContainer>();
        private readonly List<ulong> _tickBuffer = new List<ulong>();

        private Timer _refillTimer;
        private Timer _groundCheckTimer;

        #region Config

        private class PluginConfig
        {
            [JsonProperty("Item Shortname")]
            public string ItemShortname = "water.barrel";

            [JsonProperty("Item Skin ID")]
            public ulong ItemSkinId = 910261202UL;

            [JsonProperty("Max Output Flow")]
            public int MaxOutputFlow = 64;

            [JsonProperty("Target Water Amount")]
            public int TargetWaterAmount = 20000;

            [JsonProperty("Refill Interval Seconds")]
            public float RefillIntervalSeconds = 5f;

            [JsonProperty("Ignore Gravity")]
            public bool IgnoreGravity = true;

            [JsonProperty("Pure Water Only")]
            public bool PureWaterOnly = true;

            [JsonProperty("Pickup Settings")]
            public PickupConfig Pickup = new PickupConfig();

            [JsonProperty("Ground Check Settings")]
            public GroundConfig Ground = new GroundConfig();

            [JsonProperty("Damage Settings")]
            public DamageConfig Damage = new DamageConfig();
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
            _configLoadFailed = false;
            try
            {
                _config = Config.ReadObject<PluginConfig>();
                if (_config == null)
                {
                    _configLoadFailed = true;
                    PrintError("CatInfiniteWaterBarrel config deserialized to null; using in-memory defaults without overwriting disk config.");
                    _config = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                _configLoadFailed = true;
                PrintError("Invalid CatInfiniteWaterBarrel config; using in-memory defaults without overwriting disk config: " + ex.Message);
                _config = new PluginConfig();
            }

            if (string.IsNullOrWhiteSpace(_config.ItemShortname))
            {
                _config.ItemShortname = "water.barrel";
            }

            if (_config.ItemSkinId == 0UL)
            {
                _config.ItemSkinId = 910261202UL;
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

            _config.MaxOutputFlow = Mathf.Clamp(_config.MaxOutputFlow, 2, 1000);
            _config.TargetWaterAmount = Mathf.Clamp(_config.TargetWaterAmount, 100, 100000);
            _config.RefillIntervalSeconds = Mathf.Clamp(_config.RefillIntervalSeconds, 1f, 60f);
            _config.Ground.CheckIntervalSeconds = Mathf.Max(2f, _config.Ground.CheckIntervalSeconds);
            _config.Damage.ReduceDamagePercent = Mathf.Clamp(_config.Damage.ReduceDamagePercent, 0f, 100f);

            if (!_configLoadFailed)
            {
                SaveConfig();
            }
        }

        protected override void SaveConfig()
        {
            if (_configLoadFailed) return;
            Config.WriteObject(_config, true);
        }

        #endregion

        #region Localization

        protected override void LoadDefaultMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["ItemName"] = "Infinite Water Barrel",
                ["Placed"] = "Infinite Water Barrel deployed (output flow: {0}, up to {1} sprinklers).",
                ["Pickup"] = "Infinite Water Barrel picked up.",
                ["PickupDropped"] = "Inventory full. Infinite Water Barrel dropped at your feet.",
                ["Receive"] = "Received Infinite Water Barrel x{0}.",
                ["Disabled"] = "Infinite Water Barrel pickup is disabled.",
                ["Build"] = "You need building privilege here.",
                ["Damaged"] = "Recently damaged. Wait {0}s before picking up.",
                ["Owner"] = "Only the owner or teammates can pick this up.",
                ["OwnerOnly"] = "Only the owner can pick this up.",
                ["NoPermission"] = "No permission.",
                ["CannotRemove"] = "Infinite Water Barrel cannot be removed with the remove tool. Hit or pick up with a hammer.",
                ["CannotModifyItem"] = "Infinite Water Barrel cannot be recycled, researched, or reskinned."
            };
            lang.RegisterMessages(en, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["ItemName"] = "无限储水桶",
                ["Placed"] = "无限储水桶已部署（输出流量 {0}，最多直带 {1} 个洒水器）。",
                ["Pickup"] = "已收回无限储水桶。",
                ["PickupDropped"] = "背包已满，无限储水桶已掉落在脚下。",
                ["Receive"] = "已获得无限储水桶 x{0}。",
                ["Disabled"] = "当前已关闭无限储水桶回收。",
                ["Build"] = "需要此处的建筑权限才能收回。",
                ["Damaged"] = "刚刚受到伤害，请等待 {0} 秒后再收回。",
                ["Owner"] = "仅物主或队友可以收回这台无限储水桶。",
                ["OwnerOnly"] = "仅物主可以收回这台无限储水桶。",
                ["NoPermission"] = "没有权限。",
                ["CannotRemove"] = "无限储水桶不可用拆除工具移除，请用锤子敲击或长按收回。",
                ["CannotModifyItem"] = "无限储水桶不可分解、研究或改皮肤。"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["ItemName"] = "Бесконечная бочка воды",
                ["Placed"] = "Бесконечная бочка воды установлена (поток: {0}, до {1} разбрызгивателей).",
                ["Pickup"] = "Бесконечная бочка воды подобрана.",
                ["PickupDropped"] = "Инвентарь полон. Бесконечная бочка воды выброшена под ноги.",
                ["Receive"] = "Получена бесконечная бочка воды x{0}.",
                ["Disabled"] = "Подбор бесконечных бочек воды отключён.",
                ["Build"] = "Нужны права на строительство.",
                ["Damaged"] = "Недавно повреждена. Подождите {0} сек.",
                ["Owner"] = "Подобрать может только владелец или тиммейты.",
                ["OwnerOnly"] = "Подобрать может только владелец.",
                ["NoPermission"] = "Нет прав.",
                ["CannotRemove"] = "Бесконечную бочку воды нельзя убрать через инструмент удаления. Заберите её киянкой.",
                ["CannotModifyItem"] = "Бесконечную бочку воды нельзя переработать, изучить или перекрасить."
            };
            lang.RegisterMessages(ru, this, "ru");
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
                return code == "zh" ? "zh" : "zh-CN";
            }

            return "en";
        }

        private string MsgByLang(string language, string key, params object[] args)
        {
            string template = lang.GetMessageByLanguage(key, this, language);
            if (string.IsNullOrEmpty(template) || template == key)
            {
                template = lang.GetMessageByLanguage(key, this, "en");
            }

            return args != null && args.Length > 0 ? string.Format(CultureInfo.InvariantCulture, template, args) : template;
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            return MsgByLang(ResolveLang(player?.UserIDString), key, args);
        }

        private void Reply(BasePlayer player, string key, params object[] args)
        {
            if (player == null)
            {
                return;
            }

            player.ChatMessage(Msg(player, key, args));
        }

        private string ItemDisplayName(string userId)
        {
            return MsgByLang(ResolveLang(userId), "ItemName");
        }

        private string NeutralItemDisplayName()
        {
            string en = MsgByLang("en", "ItemName");
            string zh = MsgByLang("zh-CN", "ItemName");
            return string.Equals(en, zh, StringComparison.Ordinal) ? en : $"{en} / {zh}";
        }

        #endregion

        #region Lifecycle

        private void Init()
        {
            permission.RegisterPermission(PermissionAdmin, this);
            _groundLayerMask = LayerMask.GetMask("Terrain", "Construction", "World", "Deployed");
        }

        private void OnServerInitialized()
        {
            _waterDef = ItemManager.FindItemDefinition(WaterShortname);
            if (_waterDef == null)
            {
                PrintError($"Water item definition '{WaterShortname}' not found!");
                return;
            }

            ScanExistingBarrels();
            RefreshAllPlayerItems();
            UpdateTimers();
        }

        private void Unload()
        {
            _refillTimer?.Destroy();
            _refillTimer = null;

            _groundCheckTimer?.Destroy();
            _groundCheckTimer = null;

            _barrels.Clear();
            _tickBuffer.Clear();
        }

        private void ScanExistingBarrels()
        {
            _barrels.Clear();
            foreach (BaseNetworkable netEntity in BaseNetworkable.serverEntities)
            {
                LiquidContainer barrel = netEntity as LiquidContainer;
                if (barrel == null || barrel.IsDestroyed || barrel.net == null)
                {
                    continue;
                }

                if (!IsInfiniteBarrelSkin(barrel.skinID))
                {
                    continue;
                }

                ConfigureAndTrackBarrel(barrel, forceFullRefill: true);
            }

            if (_barrels.Count > 0)
            {
                Puts($"Tracked {_barrels.Count} existing Infinite Water Barrel(s).");
            }
        }

        private void UpdateTimers()
        {
            if (_barrels.Count == 0)
            {
                _refillTimer?.Destroy();
                _refillTimer = null;

                _groundCheckTimer?.Destroy();
                _groundCheckTimer = null;
                return;
            }

            if (_refillTimer == null)
            {
                _refillTimer = timer.Every(_config.RefillIntervalSeconds, TickRefillBarrels);
            }

            if (_config.Ground.CheckGround)
            {
                if (_groundCheckTimer == null)
                {
                    _groundCheckTimer = timer.Every(_config.Ground.CheckIntervalSeconds, TickGroundSupport);
                }
            }
            else
            {
                _groundCheckTimer?.Destroy();
                _groundCheckTimer = null;
            }
        }

        #endregion

        #region Core Barrel Behavior

        private bool IsInfiniteBarrelSkin(ulong skinId)
        {
            return skinId != 0UL && skinId == _config.ItemSkinId;
        }

        private bool IsInfiniteBarrelItem(Item item)
        {
            return item != null
                && item.info != null
                && item.info.shortname == _config.ItemShortname
                && IsInfiniteBarrelSkin(item.skin);
        }

        private int ResolveTargetWaterAmount(LiquidContainer barrel)
        {
            int cap = barrel?.inventory != null && barrel.inventory.maxStackSize > 0
                ? barrel.inventory.maxStackSize
                : _config.TargetWaterAmount;
            return Mathf.Clamp(_config.TargetWaterAmount, 100, cap);
        }

        private void ConfigureAndTrackBarrel(LiquidContainer barrel, bool forceFullRefill)
        {
            if (barrel == null || barrel.IsDestroyed || barrel.net == null)
            {
                return;
            }

            barrel.maxOutputFlow = _config.MaxOutputFlow;
            if (barrel.autofillOutputs)
            {
                barrel.autofillTickAmount = Mathf.Max(barrel.autofillTickAmount, _config.MaxOutputFlow);
            }

            if (_config.IgnoreGravity)
            {
                if (!barrel.HasFlag(BaseEntity.Flags.Reserved8))
                {
                    barrel.SetFlag(BaseEntity.Flags.Reserved8, true);
                }
            }
            else if (barrel.HasFlag(BaseEntity.Flags.Reserved8))
            {
                barrel.SetFlag(BaseEntity.Flags.Reserved8, false);
            }

            _barrels[barrel.net.ID.Value] = barrel;

            if (forceFullRefill)
            {
                EnsurePureWaterFilled(barrel, forceUpdateOutputs: true);
            }
        }

        private void EnsurePureWaterFilled(LiquidContainer barrel, bool forceUpdateOutputs)
        {
            if (barrel == null || barrel.IsDestroyed || barrel.inventory == null || _waterDef == null)
            {
                return;
            }

            int target = ResolveTargetWaterAmount(barrel);
            var items = barrel.inventory.itemList;
            bool structuralChange = false;

            if (_config.PureWaterOnly)
            {
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    Item existing = items[i];
                    if (existing == null || existing.info == null || existing.info.itemid != _waterDef.itemid)
                    {
                        existing?.RemoveFromContainer();
                        existing?.Remove();
                        structuralChange = true;
                    }
                }
            }

            if (items.Count == 0)
            {
                Item water = ItemManager.Create(_waterDef, target, 0UL);
                if (water != null && !water.MoveToContainer(barrel.inventory))
                {
                    water.Remove();
                    return;
                }

                structuralChange = true;
            }
            else
            {
                Item water = items[0];
                if (water.amount < target)
                {
                    // Update amount in place to avoid triggering LiquidContainer's 10s transfer cooldown and full IO rebuild.
                    water.amount = target;
                    water.MarkDirty();
                }
            }

            if (structuralChange || forceUpdateOutputs || !barrel.HasFlag(BaseEntity.Flags.On))
            {
                barrel.SetFlag(BaseEntity.Flags.On, true);
                barrel.MarkDirtyForceUpdateOutputs();
                barrel.SendNetworkUpdateImmediate();
            }
        }

        private void TickRefillBarrels()
        {
            if (_barrels.Count == 0)
            {
                UpdateTimers();
                return;
            }

            _tickBuffer.Clear();
            foreach (ulong id in _barrels.Keys)
            {
                _tickBuffer.Add(id);
            }

            bool removedAny = false;
            for (int i = 0; i < _tickBuffer.Count; i++)
            {
                ulong id = _tickBuffer[i];
                if (!_barrels.TryGetValue(id, out LiquidContainer barrel))
                {
                    continue;
                }

                if (barrel == null || barrel.IsDestroyed || barrel.net == null)
                {
                    _barrels.Remove(id);
                    removedAny = true;
                    continue;
                }

                if (barrel.maxOutputFlow != _config.MaxOutputFlow)
                {
                    barrel.maxOutputFlow = _config.MaxOutputFlow;
                    barrel.MarkDirtyForceUpdateOutputs();
                }

                EnsurePureWaterFilled(barrel, forceUpdateOutputs: false);
            }

            if (removedAny)
            {
                UpdateTimers();
            }
        }

        private void TickGroundSupport()
        {
            if (_barrels.Count == 0)
            {
                UpdateTimers();
                return;
            }

            _tickBuffer.Clear();
            foreach (ulong id in _barrels.Keys)
            {
                _tickBuffer.Add(id);
            }

            bool removedAny = false;
            for (int i = 0; i < _tickBuffer.Count; i++)
            {
                ulong id = _tickBuffer[i];
                if (!_barrels.TryGetValue(id, out LiquidContainer barrel))
                {
                    continue;
                }

                if (barrel == null || barrel.IsDestroyed || barrel.net == null)
                {
                    _barrels.Remove(id);
                    removedAny = true;
                    continue;
                }

                if (HasGroundSupport(barrel))
                {
                    continue;
                }

                Vector3 dropPos = barrel.transform.position + new Vector3(0f, 0.4f, 0f);
                _barrels.Remove(id);
                removedAny = true;

                if (!string.IsNullOrEmpty(_config.Ground.DestroyEffectPrefab))
                {
                    Effect.server.Run(_config.Ground.DestroyEffectPrefab, barrel.transform.position);
                }

                ClearBarrelWaterSilent(barrel);
                barrel.Kill();

                if (_config.Ground.DropItemOnDestroy)
                {
                    Item item = CreateBarrelItem(1, null);
                    item?.Drop(dropPos, Vector3.up * 0.5f);
                }
            }

            if (removedAny)
            {
                UpdateTimers();
            }
        }

        private bool HasGroundSupport(LiquidContainer barrel)
        {
            if (barrel.HasParent())
            {
                return true;
            }

            Vector3 origin = barrel.transform.position + Vector3.up * 0.25f;
            RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 0.75f, _groundLayerMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                BaseEntity hitEnt = hits[i].GetEntity();
                if (hitEnt == barrel)
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private static void ClearBarrelWaterSilent(LiquidContainer barrel)
        {
            if (barrel?.inventory?.itemList == null)
            {
                return;
            }

            for (int i = barrel.inventory.itemList.Count - 1; i >= 0; i--)
            {
                Item it = barrel.inventory.itemList[i];
                it?.RemoveFromContainer();
                it?.Remove();
            }
        }

        #endregion

        #region Item Localization Helpers

        private static BasePlayer ResolveItemOwner(Item item, ItemContainer container = null)
        {
            BasePlayer owner = item?.GetOwnerPlayer();
            if (owner == null && container != null)
            {
                owner = container.GetOwnerPlayer() ?? (container.entityOwner as BasePlayer);
            }

            if (owner != null && (owner.IsNpc || !owner.userID.IsSteamId()))
            {
                return null;
            }

            return owner;
        }

        private void ApplyItemVisual(Item item, BasePlayer ownerOverride = null)
        {
            if (!IsInfiniteBarrelItem(item))
            {
                return;
            }

            BasePlayer owner = ownerOverride ?? ResolveItemOwner(item, item.parent);
            string expectedName = owner != null ? ItemDisplayName(owner.UserIDString) : NeutralItemDisplayName();
            if (item.name != expectedName)
            {
                item.name = expectedName;
                item.MarkDirty();
            }
        }

        private void RefreshContainerItems(ItemContainer container, BasePlayer ownerOverride = null)
        {
            if (container?.itemList == null)
            {
                return;
            }

            for (int i = 0; i < container.itemList.Count; i++)
            {
                ApplyItemVisual(container.itemList[i], ownerOverride);
            }
        }

        private void RefreshPlayerItems(BasePlayer player)
        {
            if (player?.inventory == null)
            {
                return;
            }

            RefreshContainerItems(player.inventory.containerMain, player);
            RefreshContainerItems(player.inventory.containerBelt, player);
            RefreshContainerItems(player.inventory.containerWear, player);
            RefreshContainerItems(player.inventory.GetBackpackWithInventory()?.contents, player);
        }

        private void RefreshAllPlayerItems()
        {
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                RefreshPlayerItems(player);
            }

            foreach (BasePlayer player in BasePlayer.sleepingPlayerList)
            {
                RefreshPlayerItems(player);
            }
        }

        #endregion

        #region Hooks (O(1) Fast Exits)

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null)
            {
                return;
            }

            RefreshPlayerItems(player);
        }

        private void OnEntityBuilt(Planner planner, GameObject go)
        {
            BaseEntity deployed = go != null ? go.ToBaseEntity() : null;
            if (deployed == null || !IsInfiniteBarrelSkin(deployed.skinID))
            {
                return;
            }

            LiquidContainer barrel = deployed as LiquidContainer;
            if (barrel == null || barrel.net == null)
            {
                return;
            }

            BasePlayer builder = planner != null ? planner.GetOwnerPlayer() : null;
            NextFrame(() =>
            {
                if (barrel == null || barrel.IsDestroyed || barrel.net == null)
                {
                    return;
                }

                ConfigureAndTrackBarrel(barrel, forceFullRefill: true);
                UpdateTimers();

                if (builder != null && builder.IsConnected)
                {
                    Reply(builder, "Placed", _config.MaxOutputFlow, _config.MaxOutputFlow / 2);
                }
            });
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (_barrels.Count == 0 || entity == null || entity.net == null)
            {
                return;
            }

            if (_barrels.Remove(entity.net.ID.Value))
            {
                UpdateTimers();
            }
        }

        private ItemContainer.CanAcceptResult? CanAcceptItem(ItemContainer container, Item item, int targetPos)
        {
            if (!_config.PureWaterOnly || _barrels.Count == 0 || container == null || item?.info == null)
            {
                return null;
            }

            BaseEntity owner = container.entityOwner;
            if (owner == null || owner.net == null || !_barrels.ContainsKey(owner.net.ID.Value))
            {
                return null;
            }

            if (_waterDef != null && item.info.itemid != _waterDef.itemid)
            {
                return ItemContainer.CanAcceptResult.CannotAccept;
            }

            return null;
        }

        private void OnItemAddedToContainer(ItemContainer container, Item item)
        {
            if (item == null || item.skin != _config.ItemSkinId)
            {
                return;
            }

            ApplyItemVisual(item, ResolveItemOwner(item, container));
        }

        private void OnItemStacked(Item target, Item source, ItemContainer container, int amount)
        {
            if (target == null || target.skin != _config.ItemSkinId)
            {
                return;
            }

            ApplyItemVisual(target, ResolveItemOwner(target, container));
        }

        private void OnItemDropped(Item item, BaseEntity entity)
        {
            if (item == null || item.skin != _config.ItemSkinId)
            {
                return;
            }

            ApplyItemVisual(item, null);
        }

        private object CanStackItem(Item source, Item target)
        {
            if (source == null || target == null)
            {
                return null;
            }

            bool srcMatch = IsInfiniteBarrelItem(source);
            bool dstMatch = IsInfiniteBarrelItem(target);
            if (!srcMatch && !dstMatch)
            {
                return null;
            }

            if (!srcMatch || !dstMatch)
            {
                return false;
            }

            if (source.blueprintTarget != 0 || target.blueprintTarget != 0 || source.instanceData != null || target.instanceData != null)
            {
                return false;
            }

            return true;
        }

        private object CanRecycle(Recycler recycler, Item item)
        {
            return IsInfiniteBarrelItem(item) ? (object)false : null;
        }

        private object CanBeRecycled(Item item, Recycler recycler)
        {
            return IsInfiniteBarrelItem(item) ? (object)false : null;
        }

        private object OnItemRecycle(Item item, Recycler recycler)
        {
            return IsInfiniteBarrelItem(item) ? (object)false : null;
        }

        private object CanResearchItem(BasePlayer player, Item item)
        {
            return IsInfiniteBarrelItem(item) ? (object)false : null;
        }

        private object OnItemSkinChange(int skinId, Item item, RepairBench bench, BasePlayer player)
        {
            if (IsInfiniteBarrelItem(item) || (skinId != 0 && (ulong)(uint)skinId == _config.ItemSkinId))
            {
                if (player != null)
                {
                    Reply(player, "CannotModifyItem");
                }

                return false;
            }

            return null;
        }

        private object CheckRemoveBlocked(BasePlayer player, BaseEntity entity)
        {
            if (_barrels.Count == 0 || entity == null || entity.net == null)
            {
                return null;
            }

            if (_barrels.ContainsKey(entity.net.ID.Value))
            {
                return Msg(player, "CannotRemove");
            }

            return null;
        }

        private object canRemove(BasePlayer player, BaseEntity entity) => CheckRemoveBlocked(player, entity);
        private object CanAdminRemove(BasePlayer player, BaseEntity entity) => CheckRemoveBlocked(player, entity);

        private object OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (_barrels.Count == 0 || entity == null || entity.net == null)
            {
                return null;
            }

            if (!_barrels.ContainsKey(entity.net.ID.Value))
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

        private object CanPickupEntity(BasePlayer player, BaseEntity entity)
        {
            if (_barrels.Count == 0 || player == null || entity == null || entity.net == null)
            {
                return null;
            }

            if (!_barrels.TryGetValue(entity.net.ID.Value, out LiquidContainer barrel))
            {
                return null;
            }

            // Override vanilla empty-container requirement and return localized custom item directly.
            NextFrame(() =>
            {
                if (player != null && player.IsConnected && barrel != null && !barrel.IsDestroyed)
                {
                    TryPickup(player, barrel);
                }
            });
            return false;
        }

        private void OnHammerHit(BasePlayer player, HitInfo info)
        {
            if (_barrels.Count == 0 || player == null || info?.HitEntity == null || info.HitEntity.net == null)
            {
                return;
            }

            if (!_barrels.TryGetValue(info.HitEntity.net.ID.Value, out LiquidContainer barrel) || barrel == null || barrel.IsDestroyed)
            {
                return;
            }

            NextFrame(() =>
            {
                if (player != null && player.IsConnected && barrel != null && !barrel.IsDestroyed)
                {
                    TryPickup(player, barrel);
                }
            });
        }

        private void TryPickup(BasePlayer player, LiquidContainer barrel)
        {
            if (barrel == null || barrel.IsDestroyed || barrel.net == null)
            {
                return;
            }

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

            if (_config.Pickup.OnlyOwnerOrTeam && barrel.OwnerID != 0UL && barrel.OwnerID != player.userID)
            {
                bool isTeammate = false;
                if (_config.Pickup.AllowOwnerTeammates && player.currentTeam != 0UL)
                {
                    RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindTeam(player.currentTeam);
                    if (team != null && team.members != null && team.members.Contains(barrel.OwnerID))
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

            if (_config.Damage.AllowDamage && _config.Pickup.DamagedCooldownSeconds > 0f && barrel.SecondsSinceDealtDamage < _config.Pickup.DamagedCooldownSeconds)
            {
                int remaining = Mathf.CeilToInt(_config.Pickup.DamagedCooldownSeconds - barrel.SecondsSinceDealtDamage);
                Reply(player, "Damaged", remaining);
                return;
            }

            Item item = CreateBarrelItem(1, player);
            if (item == null)
            {
                PrintError($"Failed creating Infinite Water Barrel item ({_config.ItemShortname}, skin {_config.ItemSkinId}) on pickup; preserving world entity.");
                return;
            }

            _barrels.Remove(barrel.net.ID.Value);
            ClearBarrelWaterSilent(barrel);
            barrel.Kill();
            UpdateTimers();

            if (!TryGiveToPlayerContainers(player, item))
            {
                ApplyItemVisual(item, null);
                item.Drop(player.GetDropPosition(), player.GetDropVelocity());
                Reply(player, "PickupDropped");
                return;
            }

            ApplyItemVisual(item, player);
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

        #region Item & GUIShop Provider API

        private Item CreateBarrelItem(int amount, BasePlayer owner)
        {
            Item item = ItemManager.CreateByName(_config.ItemShortname, Mathf.Max(1, amount), _config.ItemSkinId);
            if (item != null)
            {
                item.name = owner != null ? ItemDisplayName(owner.UserIDString) : NeutralItemDisplayName();
            }

            return item;
        }

        [HookMethod("CanShopBuy")]
        private bool CanShopBuy(string shortname, ulong skin)
        {
            return _waterDef != null && shortname == _config.ItemShortname && IsInfiniteBarrelSkin(skin);
        }

        [HookMethod("GetShopDisplayName")]
        private string GetShopDisplayName(string shortname, ulong skin, string userId)
        {
            if (shortname != _config.ItemShortname || !IsInfiniteBarrelSkin(skin))
            {
                return null;
            }

            return ItemDisplayName(userId);
        }

        [HookMethod("CreateShopItem")]
        private Item CreateShopItem(string shortname, ulong skin)
        {
            if (shortname != _config.ItemShortname || !IsInfiniteBarrelSkin(skin))
            {
                return null;
            }

            return CreateBarrelItem(1, null);
        }

        [HookMethod("IsShopItem")]
        private bool IsShopItem(Item item, string shortname, ulong skin)
        {
            if (item == null || !item.IsValid() || item.info == null || !string.IsNullOrEmpty(item.text))
            {
                return false;
            }

            return shortname == _config.ItemShortname
                && IsInfiniteBarrelSkin(skin)
                && item.info.shortname == _config.ItemShortname
                && item.skin == _config.ItemSkinId
                && item.blueprintTarget == 0
                && item.instanceData == null
                && item.amount >= 1;
        }

        #endregion

        #region Commands

        [ChatCommand("iwater.give")]
        private void CmdChatGive(BasePlayer player, string command, string[] args)
        {
            if (player == null)
            {
                return;
            }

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

        [ConsoleCommand("iwater.give")]
        private void CmdConsoleGive(ConsoleSystem.Arg arg)
        {
            if (!arg.IsAdmin)
            {
                return;
            }

            if (arg.Args == null || arg.Args.Length == 0)
            {
                arg.ReplyWith("Usage: iwater.give <playerNameOrId> [amount]");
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
            arg.ReplyWith($"Gave {amount} Infinite Water Barrel(s) to {target.displayName} ({target.UserIDString}).");
        }

        [ConsoleCommand("iwater.status")]
        private void CmdConsoleStatus(ConsoleSystem.Arg arg)
        {
            if (!arg.IsAdmin)
            {
                return;
            }

            arg.ReplyWith(
                $"active={_barrels.Count} short={_config.ItemShortname} skin={_config.ItemSkinId} " +
                $"flow={_config.MaxOutputFlow} target={_config.TargetWaterAmount} interval={_config.RefillIntervalSeconds:0.#}s " +
                $"ignore_gravity={_config.IgnoreGravity} pure_only={_config.PureWaterOnly} allow_dmg={_config.Damage.AllowDamage}"
            );
        }

        private void GiveToPlayer(BasePlayer player, int amount)
        {
            int given = 0;
            for (int i = 0; i < amount; i++)
            {
                Item item = CreateBarrelItem(1, player);
                if (item == null)
                {
                    continue;
                }

                if (!TryGiveToPlayerContainers(player, item))
                {
                    ApplyItemVisual(item, null);
                    item.Drop(player.GetDropPosition(), player.GetDropVelocity());
                }
                else
                {
                    ApplyItemVisual(item, player);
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
