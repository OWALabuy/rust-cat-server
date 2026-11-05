        [PluginReference] private Plugin TruePVE, PreventLooting, BetterLoot, RestoreUponDeath;
        [PluginReference] private Plugin HeliChallenge, TankChallenge, TankChallengeLoot, DomeEvent, MobileEventCombat;
        private JObject cfg = new JObject();
        private readonly Dictionary<string, JObject> items = new Dictionary<string, JObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, JObject> drugs = new Dictionary<string, JObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, JObject> recipeDefs = new Dictionary<string, JObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<JObject>> effectsByDrug = new Dictionary<string, List<JObject>>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> customBindings = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool ready;
        private bool coreStarted;
        private bool configValid;
        private readonly Dictionary<string, uint> iconCrcs = new Dictionary<string, uint>(StringComparer.Ordinal);
        private Harmony coreHarmony;
        private static ZaoPills coreInstance;
        private JObject Settings => cfg["settings"] as JObject ?? new JObject();
        private string CurrentWipe => SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + ":" + World.Seed + ":" + World.Size;

        private static string S(JToken row, string key, string fallback = "")
        {
            var token = row?[key];
            if (token == null || token.Type == JTokenType.Null) return fallback;
            return token.Type == JTokenType.Integer || token.Type == JTokenType.Float ? token.ToString(Formatting.None) : token.ToString();
        }
        private static int I(JToken row, string key, int fallback = 0) { int v; return int.TryParse(S(row, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback; }
        private static float F(JToken row, string key, float fallback = 0) { float v; return float.TryParse(S(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !float.IsNaN(v) && !float.IsInfinity(v) ? v : fallback; }
        private static bool B(JToken row, string key, bool fallback = false) { var value = S(row, key); return value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) ? true : value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase) ? false : fallback; }
        private IEnumerable<JObject> Rows(string table) => (cfg[table] as JArray ?? new JArray()).OfType<JObject>();
        private static ulong Skin(JObject item) { ulong value; return ulong.TryParse(S(item, "skin_id"), NumberStyles.None, CultureInfo.InvariantCulture, out value) ? value : 0; }
        private static string Binding(string shortname, ulong skin) => shortname + ":" + skin.ToString(CultureInfo.InvariantCulture);

        protected override void LoadDefaultConfig()
        {
            Config.WriteObject(new JObject { ["schema_version"] = 1, ["settings"] = new JObject { ["enabled"] = false } }, true);
            PrintWarning("请从 config-templates/zao-pills 的 CSV 生成完整配置；默认配置不启用生产玩法。");
        }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try { ApplyConfig(Config.ReadObject<JObject>()); }
            catch (Exception ex)
            {
                PrintError("配置整包校验失败：" + ex.Message);
                if (configValid) return;
                try
                {
                    var previous = Interface.Oxide.DataFileSystem.ReadObject<JObject>("ZaoPills/last-valid-config");
                    ApplyConfig(previous);
                    PrintWarning("已恢复上一份有效配置；不会部分更新配方或重置药效。");
                }
                catch { configValid = false; }
            }
        }
        private void ApplyConfig(JObject candidate)
        {
            ValidatePackage(candidate);
            JObject prior = configValid ? cfg : null;
            if (prior == null && Interface.Oxide.DataFileSystem.ExistsDatafile("ZaoPills/last-valid-config"))
                prior = Interface.Oxide.DataFileSystem.ReadObject<JObject>("ZaoPills/last-valid-config");
            var priorItems = (prior?["items"] as JArray ?? new JArray()).OfType<JObject>().Where(row => S(row, "identity_kind") == "custom");
            foreach (var previous in priorItems)
                {
                    var next = (candidate["items"] as JArray).OfType<JObject>().FirstOrDefault(x => S(x, "item_id") == S(previous, "item_id"));
                    if (next == null || Skin(next) != Skin(previous) || S(next, "native_shortname") != S(previous, "native_shortname"))
                        throw new InvalidOperationException("已存在的自定义物品身份不能删除或更换载体/标识：" + S(previous, "item_id"));
                }
            // Publish only after every validation succeeds; old references remain untouched on failure.
            cfg = (JObject)candidate.DeepClone();
            items.Clear(); drugs.Clear(); recipeDefs.Clear(); effectsByDrug.Clear(); customBindings.Clear();
            foreach (var row in Rows("items"))
            {
                items.Add(S(row, "item_id"), row);
                if (S(row, "identity_kind") == "custom") customBindings.Add(Binding(S(row, "native_shortname"), Skin(row)), S(row, "item_id"));
            }
            foreach (var row in Rows("drugs")) drugs.Add(S(row, "drug_id"), row);
            foreach (var row in Rows("recipes")) recipeDefs.Add(S(row, "recipe_id"), row);
            foreach (var row in Rows("drug_effects"))
            {
                var key = S(row, "drug_id");
                if (!effectsByDrug.ContainsKey(key)) effectsByDrug[key] = new List<JObject>();
                effectsByDrug[key].Add(row);
            }
            configValid = true;
        }
        private void WriteJsonAtomically(string relativePath, object value)
        {
            var path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, relativePath + ".json");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, Formatting.Indented));
                using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                if (System.IO.File.Exists(path)) System.IO.File.Replace(temporary, path, null);
                else System.IO.File.Move(temporary, path);
            }
            finally { if (System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary); }
        }
        private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
        private static Dictionary<string, JObject> IndexPackage(JObject package, string table, string id)
        {
            Require(package[table] is JArray, "缺少数组：" + table);
            var result = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var token in (JArray)package[table])
            {
                var row = token as JObject;
                Require(row != null && !string.IsNullOrWhiteSpace(S(row, id)), "缺少记录标识：" + table);
                Require(!result.ContainsKey(S(row, id)), "重复标识：" + table + "/" + S(row, id));
                result.Add(S(row, id), row);
            }
            return result;
        }
        private static void ValidatePackage(JObject package)
        {
            ValidateSemanticPackage(package);
            Require(package != null && I(package, "schema_version") == 1 && package["settings"] is JObject, "不支持的配置结构");
            var ii = IndexPackage(package, "items", "item_id");
            var dd = IndexPackage(package, "drugs", "drug_id");
            var rr = IndexPackage(package, "recipes", "recipe_id");
            var ee = IndexPackage(package, "drug_effects", "effect_id");
            var pp = IndexPackage(package, "buff_ui_profiles", "profile_id");
            var mm = IndexPackage(package, "buff_reminders", "reminder_id");
            IndexPackage(package, "material_sources", "rule_id");
            IndexPackage(package, "crop_biomes", "crop_id");
            IndexPackage(package, "organ_targets", "target_prefab");
            IndexPackage(package, "loot_container_rules", "rule_id");
            Require(package["recipe_inputs"] is JArray && package["loot_pool_entries"] is JArray && package["messages"] is JObject, "缺少配方材料、奖池或文案");
            var messages = (JObject)package["messages"];
            var bindings = new HashSet<string>();
            foreach (var pair in ii)
            {
                var row = pair.Value; var kind = S(row, "identity_kind");
                Require(kind == "vanilla" || kind == "custom", "未知物品身份类型：" + pair.Key);
                Require(!string.IsNullOrWhiteSpace(S(row, "native_shortname")) && !string.IsNullOrWhiteSpace(S(row, "display_name")), "物品缺少载体/名称：" + pair.Key);
                Require(I(row, "stack_limit") > 0 && I(row, "material_grade") >= 0 && I(row, "material_grade") <= 4, "非法堆叠或品质：" + pair.Key);
                ulong skin; Require(ulong.TryParse(S(row, "skin_id"), NumberStyles.None, CultureInfo.InvariantCulture, out skin), "无损整数皮肤标识无效：" + pair.Key);
                Require(kind == "custom" ? skin > 0 : skin == 0, "原版/模组标识冲突：" + pair.Key);
                Require(bindings.Add(Binding(S(row, "native_shortname"), skin)), "载体与标识重复：" + pair.Key);
                var description = S(row, "description_key");
                Require(description.Length == 0 || messages[description]?.Type == JTokenType.String, "未知物品简介：" + pair.Key);
            }
            var drugItems = new HashSet<string>();
            foreach (var pair in dd)
            {
                var row = pair.Value;
                Require(ii.ContainsKey(S(row, "item_id")) && drugItems.Add(S(row, "item_id")), "未知或重复药品物品：" + pair.Key);
                Require(S(ii[S(row, "item_id")], "identity_kind") == "custom", "药品必须有独立身份");
                Require(I(row, "duration_seconds") > 0 && I(row, "strength_rank") >= 0 && I(row, "quality_rank") >= 0 && I(row, "quality_rank") <= 4, "药品时长/等级错误：" + pair.Key);
                Require(new[] { "normal", "boss_only" }.Contains(S(row, "source_policy")) && pp.ContainsKey(S(row, "ui_profile_id")), "药品来源或 UI 引用错误：" + pair.Key);
                Require(new[] { "night_vision", "deep_breath", "life_boost", "durability", "sleep_bag" }.Contains(S(row, "group_id")), "未知药效组：" + pair.Key);
            }
            foreach (var pair in ee)
            {
                var row = pair.Value;
                Require(dd.ContainsKey(S(row, "drug_id")), "未知药效药品：" + pair.Key);
                string kind = S(row, "effect_kind"), mode = S(row, "mode");
                Require(kind == "max_health" && mode == "total" && F(row, "numeric_value") > 0 || kind == "night_vision" && new[] { "green_daylight", "daylight" }.Contains(mode) || kind == "underwater_breathing" && mode == "free" || kind == "durability" && mode == "reduce_wear" || kind == "durability_repair" && mode == "current_max_fraction_per_5s" || kind == "sleep_bag_cooldown" && mode == "own_bags_and_beds", "不支持的效果/模式：" + pair.Key);
            }
            foreach (var pair in dd) Require(ee.Values.Any(x => S(x, "drug_id") == pair.Key), "药品无效果：" + pair.Key);
            var ingredients = new HashSet<string>();
            foreach (var token in (JArray)package["recipe_inputs"])
            {
                var row = token as JObject;
                Require(row != null && rr.ContainsKey(S(row, "recipe_id")) && ii.ContainsKey(S(row, "input_item_id")) && I(row, "amount") > 0, "非法配方原料引用/数量");
                Require(ingredients.Add(S(row, "recipe_id") + ":" + S(row, "input_item_id")), "重复配方材料");
            }
            foreach (var pair in rr)
            {
                var row = pair.Value;
                Require(ii.ContainsKey(S(row, "output_item_id")) && I(row, "output_count") > 0, "非法配方输出：" + pair.Key);
                Require(!dd.Values.Any(d => S(d, "item_id") == S(row, "output_item_id") && S(d, "source_policy") == "boss_only"), "Boss 专属药不得有配方");
                Require(ingredients.Any(x => x.StartsWith(pair.Key + ":", StringComparison.Ordinal)), "配方无原料：" + pair.Key);
            }
            foreach (var pair in pp)
            {
                var row = pair.Value;
                Require(!B(row, "confirm_cancel") || B(row, "allow_cancel"), "不可结束效果不得要求结束确认");
                foreach (var key in new[] { "summary_key", "cancel_title_key", "cancel_body_key" })
                    Require(S(row, key).Length == 0 || messages[S(row, key)]?.Type == JTokenType.String, "未知 UI 文案：" + pair.Key);
                Require(!B(row, "confirm_cancel") || S(row, "cancel_title_key").Length > 0 && S(row, "cancel_body_key").Length > 0, "结束确认缺少文案");
            }
            var reminderTimes = new HashSet<string>();
            foreach (var pair in mm)
            {
                var row = pair.Value; var profile = S(row, "profile_id"); int seconds = I(row, "seconds_before_end");
                Require(pp.ContainsKey(profile) && seconds > 0 && messages[S(row, "message_key")]?.Type == JTokenType.String, "非法到期提醒：" + pair.Key);
                Require(reminderTimes.Add(profile + ":" + seconds), "重复提醒时间");
                Require(dd.Values.Where(x => S(x, "ui_profile_id") == profile).All(x => I(x, "duration_seconds") > seconds), "提醒必须早于结束");
            }
            foreach (var row in ((JArray)package["material_sources"]).OfType<JObject>())
                Require(ii.ContainsKey(S(row, "item_id")) && I(row, "amount") > 0 && F(row, "chance", -1) >= 0 && F(row, "chance", -1) <= 1 && new[] { "node_stage", "ground_collect", "corpse_harvest", "fish_gut", "underwater_untie" }.Contains(S(row, "event_kind")), "非法材料来源");
            foreach (var row in ((JArray)package["organ_targets"]).OfType<JObject>())
                Require(ii.ContainsKey(S(row, "heart_item_id")) && I(row, "required_hits") > 0, "非法活摘目标");
            foreach (var row in ((JArray)package["crop_biomes"]).OfType<JObject>())
                foreach (var key in new[] { "green_grade", "jungle_grade", "desert_grade", "snow_grade" }) Require(I(row, key) >= 1 && I(row, key) <= 4, "非法群落药基品质");
            var poolEntries = ((JArray)package["loot_pool_entries"]).OfType<JObject>().ToList();
            var entryIds = new HashSet<string>();
            foreach (var row in poolEntries)
            {
                Require(entryIds.Add(S(row, "pool_id") + ":" + S(row, "entry_id")), "重复奖池条目");
                Require(ii.ContainsKey(S(row, "item_id")) && I(row, "amount") > 0 && F(row, "weight") > 0, "非法奖池条目");
                Require(!dd.Values.Any(d => S(d, "item_id") == S(row, "item_id") && S(d, "source_policy") == "boss_only"), "普通奖池不得投 Boss 专属药");
            }
            foreach (var row in ((JArray)package["loot_container_rules"]).OfType<JObject>())
                Require(poolEntries.Any(x => S(x, "pool_id") == S(row, "pool_id")) && F(row, "chance", -1) >= 0 && F(row, "chance", -1) <= 1 && new[] { "weighted_one", "bundle" }.Contains(S(row, "selection_mode")), "非法容器规则/奖池引用");
        }

        private void Init()
        {
            coreInstance = this;
            InitEffects(); InitCrafting(); InitHarvesting(); InitSmoking(); InitRespawn(); InitCatalyst();
            coreHarmony = new Harmony("owalabuy.zaopills.core");
            coreHarmony.Patch(AccessTools.Method(typeof(Item), "MaxStackable"), postfix: new HarmonyMethod(typeof(ZaoPills), nameof(CoreMaxStackPostfix)));
            coreHarmony.Patch(AccessTools.Method(typeof(Item), "CanStack", new[] { typeof(Item) }), prefix: new HarmonyMethod(typeof(ZaoPills), nameof(CoreCanStackPrefix)));
            coreHarmony.Patch(AccessTools.Method(typeof(BasePlayer), "BecomeWounded", new[] { typeof(HitInfo) }), postfix: new HarmonyMethod(typeof(ZaoPills), nameof(CoreWoundedPostfix)));
        }
        private void OnServerInitialized()
        {
            coreStarted = false;
            if (!configValid) { PrintError("没有可用的完整配置，吃枣药丸保持关闭。"); return; }
            foreach (var row in items.Values)
                if (ItemManager.FindItemDefinition(S(row, "native_shortname")) == null) { PrintError("当前游戏不存在载体：" + S(row, "native_shortname")); return; }
            try
            {
                LoadLocalIcons();
                WriteJsonAtomically("ZaoPills/last-valid-config", cfg);
                ready = B(Settings, "enabled") && ProtectionReady();
                NormalizeLegacyAdminInventory();
                RefreshPlayerItemIcons();
                StartDurability(); StartSleepBags(); StartEffects(); StartCrafting(); StartHarvesting(); StartSmoking(); StartRespawn(); StartCatalyst();
                // Dependency recovery may resume only a completed initialization.
                coreStarted = true;
            }
            catch (Exception ex)
            {
                EffectProtectionPaused();
                ready = false;
                PrintError("模块初始化失败，玩法保持关闭，修复后重新加载：" + ex.Message);
                return;
            }
            Puts(ready ? "吃枣药丸已启用；源码加载不代表游戏内验收完成。" : "吃枣药丸开发配置已读取，玩法保持关闭。");
        }
        private bool ProtectionReady() => !B(Settings, "require_pve_plugins", true) || TruePVE != null && TruePVE.IsLoaded && PreventLooting != null && PreventLooting.IsLoaded;
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin != TruePVE && plugin != PreventLooting) return;
            EffectProtectionPaused();
            SmokingProtectionPaused();
            ready = false;
            foreach (var player in BasePlayer.activePlayerList) { CraftPlayerDisconnected(player); HarvestPlayerDisconnected(player); }
            PrintWarning("PVE 保护依赖卸载，玩法已暂停并保留药效剩余时间。");
        }
        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin?.Name != "TruePVE" && plugin?.Name != "PreventLooting") return;
            NextTick(() =>
            {
                if (!coreStarted || !configValid || ready || !B(Settings, "enabled") || !ProtectionReady()) return;
                ready = true;
                foreach (var player in BasePlayer.activePlayerList) { EffectPlayerConnected(player); SmokingPlayerConnected(player); }
                Puts("PVE 保护已恢复，吃枣药丸继续执行已确认玩法。");
            });
        }
        private void OnPlayerConnected(BasePlayer player) { if (configValid) { NormalizeLegacyAdminPlayer(player); RefreshPlayerItemIcons(player); EffectPlayerConnected(player); SmokingPlayerConnected(player); RespawnPlayerConnected(player); } }
        private void OnPlayerRespawned(BasePlayer player) { RespawnPlayerRespawned(player); }
        private void OnPlayerDisconnected(BasePlayer player, string reason) { EffectPlayerDisconnected(player); CraftPlayerDisconnected(player); HarvestPlayerDisconnected(player); SmokingPlayerDisconnected(player); }
        private void OnPlayerDeath(BasePlayer player, HitInfo info) { EffectPlayerDied(player); CraftPlayerDied(player); HarvestPlayerDied(player); SmokingPlayerDied(player); }
        private static void CoreWoundedPostfix(BasePlayer __instance, bool __runOriginal)
        {
            // OnPlayerWound is a cancellable pre-hook. Clear only after actual wounding.
            var plugin = coreInstance;
            if (plugin == null || !__runOriginal || __instance == null || !__instance.IsWounded()) return;
            plugin.HarvestClearPlayer(__instance);
            plugin.CraftPlayerDied(__instance);
        }
        private void OnServerSave() { SaveEffectState(); SaveHarvestState(); SaveSmokingState(); WriteRespawnState(); SaveCatalystState(); }
        private void OnNewSave(string filename) { ResetEffectState(); ResetHarvestState(); ResetSmokingState(); ResetRespawnState(); ResetCatalystState(); }
        private void Unload()
        {
            // A failed state write must not strand another module's patches or UI.
            foreach (var stop in new Action[] { StopCrafting, StopHarvesting, StopSmoking, StopRespawn, StopCatalyst, StopEffects, StopDurability, StopSleepBags })
                try { stop(); } catch (Exception ex) { PrintError("模块卸载清理失败：" + ex.Message); }
            try { coreHarmony?.UnpatchAll("owalabuy.zaopills.core"); }
            finally { coreInstance = null; coreStarted = false; ready = false; }
        }
        private void OnEntityTakeDamage(BaseCombatEntity entity, HitInfo hit) { EffectIncomingDamage(entity, hit); }
        private object OnItemAction(Item item, string action, BasePlayer player)
        {
            if (!IsCustom(item)) return ready ? HarvestItemAction(item, action, player) : null;
            var smoking = SmokingItemAction(item, action, player);
            if (smoking != null) return smoking;
            var respawn = RespawnItemAction(item, action, player);
            if (respawn != null) return respawn;
            var result = EffectItemAction(item, action, player);
            if (result != null) return result;
            // Prevent mod carriers (map/log/coal/etc.) activating vanilla use/conversion actions.
            if (action == "drop" || action == "repair") return null;
            return false;
        }
        private object CanBeRecycled(Item item, Recycler recycler) => IsCustom(item) ? (object)false : null;
        private object OnItemRecycle(Item item, Recycler recycler) => IsCustom(item) ? (object)false : null;
        private object CanResearchItem(BasePlayer player, Item item) => IsCustom(item) ? (object)false : null;
        private object OnItemSkinChange(int inventoryId, Item item, RepairBench bench, BasePlayer player) => IsCustom(item) ? (object)false : null;
        private void OnItemStacked(Item target, Item source, ItemContainer container, int amount) { OnItemAddedToContainer(container, target); }
        private object OnItemAddedToContainer(ItemContainer container, Item item)
        {
            NormalizeLegacyAdminItem(item);
            string id = ItemId(item); JObject row;
            if (id == null || !items.TryGetValue(id, out row) || S(row, "identity_kind") != "custom") return null;
            uint icon; bool dirty = false;
            string name = IsSmokingItem(item) ? SmokingDisplayName(item, row) : S(row, "display_name");
            if (item.name != name) { item.name = name; dirty = true; }
            if (iconCrcs.TryGetValue(S(row, "icon_key"), out icon) && item.iconImageId != icon) { item.iconImageId = icon; dirty = true; }
            if (dirty) item.MarkDirty();
            return null;
        }
        private static void CoreMaxStackPostfix(Item __instance, ref int __result)
        {
            var plugin = coreInstance; string id = plugin?.ItemId(__instance);
            JObject row;
            if (id != null && plugin.items.TryGetValue(id, out row) && S(row, "identity_kind") == "custom")
                __result = plugin.IsSmokingItem(__instance) ? plugin.SmokingStackLimit(__instance) : plugin.StackLimit(id);
        }
        private static bool CoreCanStackPrefix(Item __instance, Item item, ref bool __result)
        {
            var plugin = coreInstance;
            if (plugin == null || !(plugin.IsCustom(__instance) || plugin.IsCustom(item))) return true;
            __result = __instance != null && item != null && __instance != item && __instance.IsValid() && item.IsValid() &&
                ((!__instance.hasCondition && !item.hasCondition) || plugin.SmokingCanStack(__instance, item)) && plugin.ItemId(__instance) == plugin.ItemId(item) &&
                plugin.IsCustom(__instance) && plugin.IsCustom(item) && plugin.StackLimit(plugin.ItemId(item)) > 1;
            if (__result)
            {
                // Skipping native CanStack also skips Carbon's embedded CanStackItem hook.
                // Preserve another plugin's refusal without allowing it to merge different mod identities.
                try { if (Interface.CallHook("CanStackItem", __instance, item) is bool allowed && !allowed) __result = false; }
                catch { __result = false; }
            }
            return false;
        }
        private string ItemId(Item item)
        {
            if (item?.info == null || !configValid) return null;
            string id;
            if (customBindings.TryGetValue(Binding(item.info.shortname, item.skin), out id)) return id;
            if (item.skin != 0) return null;
            return items.Values.FirstOrDefault(x => S(x, "identity_kind") == "vanilla" && S(x, "native_shortname") == item.info.shortname)?["item_id"]?.ToString();
        }
        private bool IsCustom(Item item) => item?.info != null && customBindings.ContainsKey(Binding(item.info.shortname, item.skin));
        private bool Matches(Item item, string id) => ItemId(item) == id;
        private int StackLimit(string id) { JObject row; return id != null && items.TryGetValue(id, out row) ? I(row, "stack_limit", 1) : 1; }
        [HookMethod("ZaoPills_GetMeteorPowderStackLimit")]
        private int MeteorPowderStackLimit() => HarvestReady && configValid ? StackLimit("mineral_powder") : 0;
        [HookMethod("ZaoPills_CreateMeteorPowder")]
        private Item CreateMeteorPowder(int amount)
        {
            int limit = MeteorPowderStackLimit();
            return amount > 0 && amount <= limit ? CreateCustom("mineral_powder", amount) : null;
        }
        private Item CreateCustom(string id, int amount)
        {
            JObject row;
            if (amount < 1 || !items.TryGetValue(id, out row)) return null;
            var item = ItemManager.CreateByName(S(row, "native_shortname"), amount, Skin(row));
            if (item == null) return null;
            if (S(row, "identity_kind") == "custom") item.name = S(row, "display_name");
            // Stable icon_key deliberately remains separate from the runtime FileStorage CRC.
            // Until an authored asset is installed, retain the native placeholder, not a fabricated Workshop image.
            uint icon; if (iconCrcs.TryGetValue(S(row, "icon_key"), out icon)) item.iconImageId = icon;
            if (IsSmokingItem(item)) InitializeSmokingItem(item);
            else if (S(row, "identity_kind") == "custom" && item.hasCondition) { item.maxCondition = F(Settings, "tool_max_condition", 100); item.condition = item.maxCondition; }
            item.MarkDirty(); return item;
        }
        private void LoadLocalIcons()
        {
            iconCrcs.Clear();
            if (CommunityEntity.ServerInstance?.net == null) return;
            foreach (string key in items.Values.Select(row => S(row, "icon_key")).Where(key => key.Length > 0).Distinct())
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(key, "^[a-zA-Z0-9_.-]+$")) { PrintWarning("非法图标资源键，保留原图：" + key); continue; }
                var path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, "ZaoPills", "icons", key + ".png");
                if (!System.IO.File.Exists(path)) continue;
                try
                {
                    var bytes = System.IO.File.ReadAllBytes(path);
                    Require(bytes.Length >= 24 && bytes.Length <= 2 * 1024 * 1024 && bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71, "PNG 格式或大小不合法");
                    uint width = (uint)bytes[16] << 24 | (uint)bytes[17] << 16 | (uint)bytes[18] << 8 | bytes[19];
                    uint height = (uint)bytes[20] << 24 | (uint)bytes[21] << 16 | (uint)bytes[22] << 8 | bytes[23];
                    Require(width > 0 && height > 0 && width <= 512 && height <= 512, "图标尺寸应在 512×512 以内");
                    uint crc = FileStorage.server.StoreByCrc(CommunityEntity.ServerInstance.net.ID, FileStorage.Type.png, bytes);
                    if (crc != 0) iconCrcs[key] = crc;
                }
                catch (Exception ex) { PrintWarning("图标加载失败，保留原图：" + key + " / " + ex.Message); }
            }
        }
        // Refresh existing inventories without recreating, moving or granting any items.
        private void RefreshPlayerItemIcons(BasePlayer player = null)
        {
            IEnumerable<BasePlayer> players = player != null ? new[] { player } : BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList).Distinct();
            foreach (BasePlayer current in players)
            {
                if (current?.inventory == null) continue;
                foreach (ItemContainer container in new[] { current.inventory.containerMain, current.inventory.containerBelt, current.inventory.containerWear })
                    if (container != null) foreach (Item item in container.itemList.ToList()) OnItemAddedToContainer(container, item);
            }
        }
        private void AddItemIcon(CuiElementContainer ui, string parent, JObject definition, CuiRectTransformComponent rect)
        {
            uint crc;
            if (iconCrcs.TryGetValue(S(definition, "icon_key"), out crc))
                ui.Add(new CuiElement { Parent = parent, Components = { new CuiRawImageComponent { Png = crc.ToString(CultureInfo.InvariantCulture), Color = "1 1 1 1" }, rect } });
            else
            {
                ItemDefinition native = ItemManager.FindItemDefinition(S(definition, "native_shortname"));
                if (native != null) ui.Add(new CuiElement { Parent = parent, Components = { new CuiImageComponent { ItemId = native.itemid, Color = "1 1 1 1" }, rect } });
            }
        }
        private void GiveReward(BasePlayer player, string id, int amount)
        {
            if (!ready || player?.inventory == null || amount <= 0) return;
            int limit = StackLimit(id);
            while (amount > 0)
            {
                int chunk = Math.Min(amount, limit);
                Item item = CreateCustom(id, chunk);
                if (item == null) throw new InvalidOperationException("无法创建已配置奖励：" + id);
                amount -= chunk;
                if (RewardMoveToContainer(item, player.inventory.containerMain, player) || RewardMoveToContainer(item, player.inventory.containerBelt, player)) continue;
                if (item.amount > 0 && item.Drop(player.transform.position + Vector3.up * 0.25f, Vector3.zero) == null)
                {
                    // Keep the actual item alive for recovery rather than delete a failed drop.
                    PrintError("奖励落地失败，原物品仍保留 UID " + item.uid + "；需要管理员检查交付。");
                }
            }
        }
        private bool RewardMoveToContainer(Item item, ItemContainer container, BasePlayer player)
        {
            if (item == null || !item.IsValid() || item.amount <= 0) return true;
            if (container == null) return false;
            string id = ItemId(item);
            if (IsCustom(item) && item.MaxStackable() > 1)
            {
                // Native automatic slot selection tests info.stackable, so carriers with a
                // native limit of 1 never scan existing stacks despite MaxStackable being 2000.
                // Explicit occupied slots still run native CanMoveTo/CanStack and stack events.
                foreach (Item target in container.itemList.ToList())
                {
                    if (target == null || target == item || !target.IsValid() || target.parent != container ||
                        !Matches(target, id) || target.amount >= target.MaxStackable() ||
                        target.hasCondition && !SmokingCanStack(target, item)) continue;
                    item.MoveToContainer(container, target.position, allowStack: true, ignoreStackLimit: false, sourcePlayer: player, allowSwap: false);
                    // A partial native merge returns false while decrementing the source amount.
                    // Continue with the same actual item; only its remainder may occupy a slot or drop.
                    if (!item.IsValid() || item.amount <= 0) return true;
                }
            }
            return item.MoveToContainer(container, -1, allowStack: true, ignoreStackLimit: false, sourcePlayer: player, allowSwap: false);
        }
        private string DrugFacts(string itemId)
        {
            string smoking = SmokingFacts(itemId);
            if (smoking.Length > 0) return smoking;
            var drug = drugs.Values.FirstOrDefault(row => S(row, "item_id") == itemId);
            if (drug == null) return "";
            int seconds = I(drug, "duration_seconds");
            string duration = seconds % 3600 == 0 ? (seconds / 3600).ToString(CultureInfo.InvariantCulture) + " 小时" : (seconds / 60f).ToString("0.#", CultureInfo.InvariantCulture) + " 分钟";
            var facts = new List<string>();
            foreach (var effect in Rows("drug_effects").Where(row => S(row, "drug_id") == S(drug, "drug_id")))
            {
                switch (S(effect, "effect_kind"))
                {
                    case "sleep_bag_cooldown": facts.Add("自己的睡袋和床无冷却"); break;
                    case "max_health": facts.Add("生命上限 " + F(effect, "numeric_value").ToString("0.##", CultureInfo.InvariantCulture) + "，不补血"); break;
                    case "underwater_breathing": facts.Add("水下自由呼吸，不占氧气罐装备位"); break;
                    case "durability": facts.Add("使用耐久减耗 " + (F(effect, "numeric_value") * 100f).ToString("0.#", CultureInfo.InvariantCulture) + "%"); break;
                    case "durability_repair": facts.Add("每5秒修复当前手持装备可恢复上限的 " + (F(effect, "numeric_value") * 100f).ToString("0.#", CultureInfo.InvariantCulture) + "%（排除0耐久）"); break;
                    case "night_vision": facts.Add(S(effect, "mode") == "green_daylight" ? "个人白天＋绿色滤镜" : "个人白天"); break;
                }
            }
            facts.Add("持续 " + duration + "（在线计时）");
            return string.Join("；", facts);
        }
        private string Msg(string key, Dictionary<string, string> values = null)
        {
            string text = cfg["messages"]?[key]?.ToString() ?? key;
            if (values != null) foreach (var pair in values) text = text.Replace("{" + pair.Key + "}", pair.Value ?? "");
            return text;
        }
        private void Notice(BasePlayer player, string text) { if (player != null && player.IsConnected) player.ChatMessage(text); }
        private bool CanUseEntity(BasePlayer player, BaseEntity entity)
        {
            if (!ready || player == null || entity == null || entity.IsDestroyed || !player.IsConnected || player.IsDead() || !ProtectionReady()) return false;
            try
            {
                // Native CanLootEntity semantics: any non-null return cancels the open action.
                if (Interface.CallHook("CanLootEntity", player, entity) != null) return false;
                if (PreventLooting != null && PreventLooting.IsLoaded)
                {
                    var corpse = entity as LootableCorpse;
                    var result = corpse != null ? PreventLooting.Call("CanLootEntity", player, corpse) : PreventLooting.Call("xCanLootEntity", player, entity);
                    if (result != null) return false;
                    return true;
                }
                return entity.OwnerID == 0 || entity.OwnerID == player.userID || player.currentTeam != 0 && RelationshipManager.ServerInstance.FindTeam(player.currentTeam)?.members.Contains(entity.OwnerID) == true;
            }
            catch (Exception ex) { PrintWarning("保护检查失败，拒绝操作：" + ex.GetType().Name); return false; }
        }
        private bool CanHarvestEntity(BasePlayer player, BaseEntity entity)
        {
            if (!CanUseEntity(player, entity) || entity is BasePlayer && !(entity as BasePlayer).IsNpc || player.InSafeZone()) return false;
            // Natural ore derives from ResourceEntity/BaseEntity, not BaseCombatEntity.
            // Corpses retain the existing native-yield gate; live resources still pass PVE checks.
            if (entity is BaseCombatEntity combat && combat.IsDead()) return true; // Actual native resource delivery is checked by source adapter.
            if (entity is BasePlayer && (entity as BasePlayer).InSafeZone()) return false;
            if (entity.OwnerID != 0 && entity.OwnerID != player.userID && !(player.currentTeam != 0 && RelationshipManager.ServerInstance.FindTeam(player.currentTeam)?.members.Contains(entity.OwnerID) == true)) return false;
            try
            {
                var probe = new HitInfo { Initiator = player, HitEntity = entity };
                probe.damageTypes.Set(Rust.DamageType.Slash, 1f);
                var decision = Interface.CallHook("CanEntityTakeDamage", entity, probe);
                if (decision is bool && !(bool)decision) return false;
                if (TruePVE == null || !TruePVE.IsLoaded) return !B(Settings, "require_pve_plugins", true);
                var method = AccessTools.Method(TruePVE.GetType(), "AllowDamage", new[] { typeof(BaseEntity), typeof(HitInfo) });
                var allowed = method?.Invoke(TruePVE, new object[] { entity, probe });
                return allowed is bool && (bool)allowed;
            }
            catch { return false; }
        }
        private string EntityKey(BaseNetworkable entity) => entity?.net == null ? "" : entity.net.ID.Value.ToString(CultureInfo.InvariantCulture);
