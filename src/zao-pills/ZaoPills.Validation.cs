        // Runtime JSON is independently checked. Importing a hand-edited file must
        // not bypass the CSV author's type, identity, recipe or reward boundaries.
        private static readonly Dictionary<string, string> SemanticSchemas = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["items"] = "item_id display_name identity_kind native_shortname skin_id stack_limit material_grade icon_key description_key menu_family",
            ["drugs"] = "drug_id item_id group_id strength_rank quality_rank duration_seconds ui_profile_id source_policy",
            ["drug_effects"] = "effect_id drug_id effect_kind numeric_value mode",
            ["recipes"] = "recipe_id output_item_id output_count",
            ["recipe_inputs"] = "recipe_id input_item_id amount",
            ["buff_ui_profiles"] = "profile_id allow_cancel confirm_cancel cancel_title_key cancel_body_key summary_key",
            ["buff_reminders"] = "reminder_id profile_id seconds_before_end message_key",
            ["material_sources"] = "rule_id event_kind target_key monument_key item_id amount chance progress_threshold adult_only enabled",
            ["crop_biomes"] = "crop_id green_grade jungle_grade desert_grade snow_grade",
            ["organ_targets"] = "target_prefab heart_item_id required_hits adult_only enabled",
            ["loot_container_rules"] = "rule_id target_prefab location_kind pool_id chance selection_mode enabled",
            ["loot_pool_entries"] = "pool_id entry_id item_id amount weight",
            ["cardroom_bounds"] = "room_id x y z size_x size_y size_z world_seed world_size",
            ["smoking_profiles"] = "item_id heal_per_puff puffs_per_item max_condition puff_interval_seconds dizziness_seconds",
            ["pickup_reward_rules"] = "rule_id target_prefab pool_id enabled",
            ["respawn_profiles"] = "item_id use_message_key respawn_message_key",
            ["durability_targets"] = "native_shortname reduce_wear allow_repair"
        };
        private static readonly HashSet<string> SemanticOptionalTables = new HashSet<string>(new[] { "smoking_profiles", "pickup_reward_rules", "respawn_profiles", "durability_targets" }, StringComparer.Ordinal);
        private static readonly HashSet<string> SemanticPickupPrefabs = new HashSet<string>(new[] {
            "assets/prefabs/tools/keycard/keycard_red_pickup.entity.prefab",
            "assets/prefabs/resource/blueprint fragment/basicblueprintfragment_singlepickup.entity.prefab",
            "assets/prefabs/resource/blueprint fragment/basicblueprintfragment_pickup.entity.prefab",
            "assets/prefabs/resource/blueprint fragment/advancedblueprintfragment_pickup.entity.prefab"
        }, StringComparer.Ordinal);
        private static readonly HashSet<string> SemanticCatalystCratePrefabs = new HashSet<string>(new[] {
            "assets/bundled/prefabs/radtown/crate_normal.prefab",
            "assets/bundled/prefabs/radtown/underwater_labs/crate_normal.prefab",
            "assets/bundled/prefabs/radtown/crate_elite.prefab",
            "assets/bundled/prefabs/radtown/underwater_labs/crate_elite.prefab",
            "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab",
            "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_oilrig.prefab",
            "assets/prefabs/npc/patrol helicopter/heli_crate.prefab",
            "assets/prefabs/npc/m2bradley/bradley_crate.prefab"
        }, StringComparer.Ordinal);
        private static readonly HashSet<string> SemanticIntegerFields = new HashSet<string>(("skin_id stack_limit material_grade strength_rank quality_rank duration_seconds output_count amount seconds_before_end green_grade jungle_grade desert_grade snow_grade required_hits weight world_seed world_size puffs_per_item").Split(' '));
        private static readonly HashSet<string> SemanticBooleanFields = new HashSet<string>(("allow_cancel confirm_cancel adult_only enabled reduce_wear allow_repair").Split(' '));
        private static readonly HashSet<string> SemanticNumberFields = new HashSet<string>(("numeric_value chance progress_threshold x y z size_x size_y size_z heal_per_puff max_condition puff_interval_seconds dizziness_seconds").Split(' '));
        private static readonly HashSet<string> SemanticOptionalFields = new HashSet<string>(("icon_key description_key menu_family cancel_title_key cancel_body_key monument_key progress_threshold").Split(' '));
        private static readonly HashSet<string> SemanticCommonPlaceholders = new HashSet<string>(("drug_name quality_name remaining_time remaining_seconds").Split(' '));
        private static readonly HashSet<string> SemanticAllPlaceholders = new HashSet<string>(("drug_name quality_name remaining_time remaining_seconds max_health_before max_health_after current_health health_after_cancel").Split(' '));
        private static readonly System.Text.RegularExpressions.Regex SemanticId = new System.Text.RegularExpressions.Regex("^[a-z][a-z0-9_.-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static void SemanticRequire(bool valid, string table, string row, string field, string detail)
        {
            Require(valid, table + "/" + row + "/" + field + "：" + detail);
        }
        private static double SemanticNumber(JToken value)
        {
            double parsed;
            Require(value != null && (value.Type == JTokenType.Integer || value.Type == JTokenType.Float) &&
                double.TryParse(value.ToString(Newtonsoft.Json.Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                !double.IsNaN(parsed) && !double.IsInfinity(parsed), "配置数字必须为有限 JSON 数字");
            // Parse again keeps definite assignment clear on every C# compiler.
            return double.Parse(value.ToString(Newtonsoft.Json.Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        private static string SemanticRowKey(JObject row, int index)
        {
            return (index + 2).ToString(CultureInfo.InvariantCulture);
        }
        private static Dictionary<string, JObject> SemanticIndex(List<JObject> rows, string table, string key, bool prefab = false)
        {
            var result = new Dictionary<string, JObject>(StringComparer.Ordinal);
            for (int n = 0; n < rows.Count; n++)
            {
                string id = S(rows[n], key);
                SemanticRequire(id.Length > 0 && (prefab || SemanticId.IsMatch(id)), table, SemanticRowKey(rows[n], n), key, "无效稳定 ID");
                SemanticRequire(!result.ContainsKey(id), table, SemanticRowKey(rows[n], n), key, "重复 ID：" + id);
                result.Add(id, rows[n]);
            }
            return result;
        }
        private static void SemanticPrefab(string value, string table, string row, string field)
        {
            SemanticRequire(value.StartsWith("assets/", StringComparison.Ordinal) && value.EndsWith(".prefab", StringComparison.Ordinal) && value == value.ToLowerInvariant(), table, row, field, "必须是完整小写 prefab 路径");
        }
        private static HashSet<string> SemanticTemplateFields(string text, string table, string key)
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            for (int n = 0; n < text.Length; n++)
            {
                if (text[n] == '{')
                {
                    if (n + 1 < text.Length && text[n + 1] == '{') { n++; continue; }
                    int close = text.IndexOf('}', n + 1);
                    SemanticRequire(close > n + 1, table, key, "text", "文案括号不完整或占位符为空");
                    string field = text.Substring(n + 1, close - n - 1);
                    SemanticRequire(SemanticAllPlaceholders.Contains(field), table, key, "text", "不支持的占位符/表达式：" + field);
                    fields.Add(field); n = close;
                }
                else if (text[n] == '}')
                {
                    SemanticRequire(n + 1 < text.Length && text[n + 1] == '}', table, key, "text", "多余的右括号");
                    n++;
                }
            }
            return fields;
        }
        private static void SemanticTextReference(JObject messages, string key, HashSet<string> allowed, string table, string row, bool optional = false)
        {
            if (optional && key.Length == 0) return;
            SemanticRequire(messages[key]?.Type == JTokenType.String && messages[key].ToString().Length > 0, table, row, key, "未知或空文案键");
            var fields = SemanticTemplateFields(messages[key].ToString(), table, key);
            SemanticRequire(fields.IsSubsetOf(allowed), table, row, key, "该场景没有提供文案所需占位符");
        }

        private static void ValidateSemanticPackage(JObject package)
        {
            Require(package != null, "配置整包为空");
            var packageKeys = new HashSet<string>(SemanticSchemas.Keys, StringComparer.Ordinal) { "schema_version", "settings", "messages" };
            var actualKeys = new HashSet<string>(package.Properties().Select(p => p.Name), StringComparer.Ordinal);
            var requiredKeys = new HashSet<string>(packageKeys, StringComparer.Ordinal); requiredKeys.ExceptWith(SemanticOptionalTables);
            Require(requiredKeys.IsSubsetOf(actualKeys) && actualKeys.IsSubsetOf(packageKeys), "配置根节点缺少或含未知字段");
            Require(package["schema_version"]?.Type == JTokenType.Integer && I(package, "schema_version") == 1, "schema_version 必须为整数 1");
            var settings = package["settings"] as JObject;
            var settingKeys = new HashSet<string>(("enabled require_pve_plugins plant_base_amount plant_h_gene_bonus tool_max_condition tool_hit_condition_cost organ_progress_seconds effect_tick_seconds effect_save_seconds").Split(' '));
            Require(settings != null && new HashSet<string>(settings.Properties().Select(p => p.Name)).SetEquals(settingKeys), "settings 缺少或含未知设置");
            foreach (string key in settingKeys)
            {
                if (key == "enabled" || key == "require_pve_plugins") Require(settings[key]?.Type == JTokenType.Boolean, "settings/" + key + " 必须为 JSON 布尔");
                else Require(settings[key]?.Type == JTokenType.Integer && I(settings, key) > 0, "settings/" + key + " 必须为正 Int32 整数");
            }
            Require(I(settings, "tool_hit_condition_cost") <= I(settings, "tool_max_condition"), "工具单次磨损不能超过最大耐久");
            var messages = package["messages"] as JObject;
            Require(messages != null, "messages 必须为文案对象");
            foreach (var message in messages.Properties())
            {
                Require(SemanticId.IsMatch(message.Name) && message.Value.Type == JTokenType.String && message.Value.ToString().Length > 0, "无效文案键/内容：" + message.Name);
                SemanticTemplateFields(message.Value.ToString(), "messages", message.Name);
            }
            var tables = new Dictionary<string, List<JObject>>(StringComparer.Ordinal);
            foreach (var schema in SemanticSchemas)
            {
                var array = package[schema.Key] == null && SemanticOptionalTables.Contains(schema.Key) ? new JArray() : package[schema.Key] as JArray;
                Require(array != null, "缺少数组：" + schema.Key);
                var expected = new HashSet<string>(schema.Value.Split(' '), StringComparer.Ordinal);
                var rows = new List<JObject>();
                for (int n = 0; n < array.Count; n++)
                {
                    var row = array[n] as JObject;
                    string number = (n + 2).ToString(CultureInfo.InvariantCulture);
                    SemanticRequire(row != null && new HashSet<string>(row.Properties().Select(p => p.Name), StringComparer.Ordinal).SetEquals(expected), schema.Key, number, "row", "缺少或含未知字段");
                    foreach (var field in row.Properties())
                    {
                        string key = field.Name; JToken value = field.Value;
                        if (key == "progress_threshold" && value.Type == JTokenType.Null) continue;
                        if (SemanticIntegerFields.Contains(key))
                        {
                            SemanticRequire(value.Type == JTokenType.Integer, schema.Key, number, key, "必须为精确 JSON 整数");
                            if (key == "skin_id")
                            {
                                ulong skin;
                                SemanticRequire(ulong.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out skin), schema.Key, number, key, "标识不在无损 UInt64 范围内");
                            }
                            else
                            {
                                int integer;
                                SemanticRequire(int.TryParse(value.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out integer) && (key == "world_seed" || integer >= 0), schema.Key, number, key, "必须在原生 Int32 范围内");
                            }
                        }
                        else if (SemanticBooleanFields.Contains(key)) SemanticRequire(value.Type == JTokenType.Boolean, schema.Key, number, key, "必须为 JSON 布尔，不接受字符串/数字兜底");
                        else if (SemanticNumberFields.Contains(key))
                        {
                            SemanticRequire(value.Type == JTokenType.Integer || value.Type == JTokenType.Float, schema.Key, number, key, "必须为 JSON 数字");
                            SemanticNumber(value);
                        }
                        else SemanticRequire(value.Type == JTokenType.String && (value.ToString().Length > 0 || SemanticOptionalFields.Contains(key)), schema.Key, number, key, "必须为非空字符串，或明确不适用的空字段");
                    }
                    rows.Add(row);
                }
                tables.Add(schema.Key, rows);
            }
            var ii = SemanticIndex(tables["items"], "items", "item_id");
            var dd = SemanticIndex(tables["drugs"], "drugs", "drug_id");
            var ee = SemanticIndex(tables["drug_effects"], "drug_effects", "effect_id");
            var rr = SemanticIndex(tables["recipes"], "recipes", "recipe_id");
            var pp = SemanticIndex(tables["buff_ui_profiles"], "buff_ui_profiles", "profile_id");
            var reminders = SemanticIndex(tables["buff_reminders"], "buff_reminders", "reminder_id");
            var sources = SemanticIndex(tables["material_sources"], "material_sources", "rule_id");
            var crops = SemanticIndex(tables["crop_biomes"], "crop_biomes", "crop_id");
            var targets = SemanticIndex(tables["organ_targets"], "organ_targets", "target_prefab", true);
            var lootRules = SemanticIndex(tables["loot_container_rules"], "loot_container_rules", "rule_id");
            var rooms = SemanticIndex(tables["cardroom_bounds"], "cardroom_bounds", "room_id");
            var smokers = SemanticIndex(tables["smoking_profiles"], "smoking_profiles", "item_id");
            var pickups = SemanticIndex(tables["pickup_reward_rules"], "pickup_reward_rules", "rule_id");
            var respawns = SemanticIndex(tables["respawn_profiles"], "respawn_profiles", "item_id");

            var customBindings = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in ii)
            {
                var row = pair.Value; string kind = S(row, "identity_kind"); ulong skin = Skin(row);
                SemanticRequire(kind == "custom" || kind == "vanilla", "items", pair.Key, "identity_kind", "不支持的物品身份");
                SemanticRequire(I(row, "stack_limit") > 0 && I(row, "material_grade") <= 4, "items", pair.Key, "stack_limit/material_grade", "堆叠须为正，材料品质为 0～4");
                if (kind == "custom")
                {
                    SemanticRequire(skin > 0 && customBindings.Add(Binding(S(row, "native_shortname"), skin)), "items", pair.Key, "skin_id", "专用标识为空或重复载体/标识");
                    SemanticTextReference(messages, S(row, "description_key"), new HashSet<string>(), "items", pair.Key);
                }
                else SemanticRequire(skin == 0, "items", pair.Key, "skin_id", "原版材料必须使用标识 0");
            }
            var drugItemIds = new HashSet<string>(StringComparer.Ordinal);
            var priorities = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in dd)
            {
                var row = pair.Value; string item = S(row, "item_id"), group = S(row, "group_id");
                SemanticRequire(ii.ContainsKey(item) && S(ii[item], "identity_kind") == "custom" && drugItemIds.Add(item), "drugs", pair.Key, "item_id", "药品须引用独立模组物品");
                SemanticRequire(I(row, "duration_seconds") > 0 && I(row, "strength_rank") > 0 && I(row, "quality_rank") <= 4, "drugs", pair.Key, "duration_seconds/strength_rank/quality_rank", "非法时长、强度或品质");
                SemanticRequire(new[] { "night_vision", "deep_breath", "life_boost", "durability", "sleep_bag" }.Contains(group), "drugs", pair.Key, "group_id", "未实现的药效组");
                SemanticRequire(priorities.Add(group + ":" + I(row, "strength_rank") + ":" + I(row, "quality_rank")), "drugs", pair.Key, "quality_rank", "同药效组强度/品质优先级冲突");
                SemanticRequire(pp.ContainsKey(S(row, "ui_profile_id")) && new[] { "normal", "boss_only" }.Contains(S(row, "source_policy")), "drugs", pair.Key, "ui_profile_id/source_policy", "未知 UI 配置或来源政策");
                SemanticRequire(S(ii[item], "menu_family").Length > 0, "items", item, "menu_family", "药品缺少二级菜单药种");
            }
            foreach (var pair in smokers)
            {
                var row = pair.Value; string item = pair.Key;
                SemanticRequire(new[] { "huazi.q1", "huazi.q2", "huazi.q3", "huazi.q4" }.Contains(item), "smoking_profiles", item, "item_id", "只支持已确认四档华子");
                SemanticRequire(ii.ContainsKey(item) && S(ii[item], "identity_kind") == "custom" && S(ii[item], "native_shortname") == "horse.shoes.basic" && S(ii[item], "menu_family") == "huazi" && !drugItemIds.Contains(item), "smoking_profiles", item, "item_id", "须为独立普通马蹄铁华子，不能重复注册茶消费");
                SemanticRequire(I(row, "puffs_per_item") > 0 && I(row, "puffs_per_item") <= 10000, "smoking_profiles", item, "puffs_per_item", "原生耐久精度保护：每根口数须为 1～10000 的整数");
                foreach (string field in new[] { "heal_per_puff", "max_condition", "puff_interval_seconds", "dizziness_seconds" })
                    SemanticRequire(SemanticNumber(row[field]) > 0 && SemanticNumber(row[field]) <= 3.4028234663852886e38, "smoking_profiles", item, field, "须为原生 float 范围内正有限数");
                SemanticRequire(SemanticNumber(row["max_condition"]) <= 100, "smoking_profiles", item, "max_condition", "不能超过普通马蹄铁原生最大耐久 100");
                SemanticRequire(SemanticNumber(row["max_condition"]) / I(row, "puffs_per_item") >= 0.01, "smoking_profiles", item, "max_condition", "原生耐久精度保护：每口消耗至少须为 0.01");
            }
            SemanticRequire(new HashSet<string>(smokers.Keys, StringComparer.Ordinal).SetEquals(ii.Where(pair => S(pair.Value, "menu_family") == "huazi").Select(pair => pair.Key)), "smoking_profiles", "items", "item_id", "每个华子菜单物品须有且仅有一个抽烟配置");
            foreach (var pair in respawns)
            {
                string item = pair.Key;
                SemanticRequire((item == "sodium_nitrite" || item == "broken_glass") && ii.ContainsKey(item) && S(ii[item], "identity_kind") == "custom" &&
                    S(ii[item], "native_shortname") == "radiationresisttea" && S(ii[item], "menu_family") == item &&
                    I(ii[item], "material_grade") == 0 && !drugItemIds.Contains(item), "respawn_profiles", item, "item_id", "须为独立单档重生药茶，不注册持续药效");
                foreach (string field in new[] { "use_message_key", "respawn_message_key" })
                    SemanticTextReference(messages, S(pair.Value, field), new HashSet<string>(), "respawn_profiles", item);
            }
            SemanticRequire(new HashSet<string>(respawns.Keys).SetEquals(ii.Where(p => S(p.Value, "menu_family") == "sodium_nitrite" || S(p.Value, "menu_family") == "broken_glass").Select(p => p.Key)),
                "respawn_profiles", "items", "item_id", "每种重生药须有且仅有一个配置");
            var effectPairs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in ee)
            {
                var row = pair.Value; string drug = S(row, "drug_id"), kind = S(row, "effect_kind"), mode = S(row, "mode");
                SemanticRequire(dd.ContainsKey(drug), "drug_effects", pair.Key, "drug_id", "未知药品");
                string group = S(dd[drug], "group_id");
                bool supported = group == "night_vision" && kind == "night_vision" && new[] { "green_daylight", "daylight" }.Contains(mode) || group == "deep_breath" && kind == "underwater_breathing" && mode == "free" || group == "life_boost" && kind == "max_health" && mode == "total" || group == "durability" && (kind == "durability" && mode == "reduce_wear" || kind == "durability_repair" && mode == "current_max_fraction_per_5s") || group == "sleep_bag" && kind == "sleep_bag_cooldown" && mode == "own_bags_and_beds" && SemanticNumber(row["numeric_value"]) == 1;
                SemanticRequire(supported && SemanticNumber(row["numeric_value"]) > 0 && effectPairs.Add(drug + ":" + kind), "drug_effects", pair.Key, "effect_kind/mode/numeric_value", "效果类型与组不符、数值无效或重复效果");
            }
            foreach (string drug in dd.Keys) SemanticRequire(ee.Values.Any(e => S(e, "drug_id") == drug), "drugs", drug, "effect", "药品没有效果");
            foreach (var pair in dd.Where(p => S(p.Value, "group_id") == "sleep_bag"))
            {
                string item = S(pair.Value, "item_id"); int quality = I(pair.Value, "quality_rank");
                SemanticRequire(quality >= 1 && I(pair.Value, "strength_rank") == 1 && item == "sleep_bag.q" + quality &&
                    S(ii[item], "native_shortname") == "radiationresisttea" && S(ii[item], "menu_family") == "sleep_bag",
                    "drugs", pair.Key, "sleep_bag", "须为独立四档蒙汗药茶");
            }
            SemanticRequire(new HashSet<string>(ii.Where(p => S(p.Value, "menu_family") == "sleep_bag").Select(p => p.Key))
                .SetEquals(dd.Values.Where(d => S(d, "group_id") == "sleep_bag").Select(d => S(d, "item_id"))),
                "drugs", "sleep_bag", "item_id", "每种蒙汗药须注册对应持续药效");
            var durabilityTargets = SemanticIndex(tables["durability_targets"], "durability_targets", "native_shortname");
            foreach (var pair in durabilityTargets)
                SemanticRequire(B(pair.Value, "reduce_wear") || B(pair.Value, "allow_repair"), "durability_targets", pair.Key, "flags", "须启用减耗或修复");
            foreach (var pair in dd.Where(p => S(p.Value, "group_id") == "durability"))
            {
                var row = pair.Value; string item = S(row, "item_id"); int quality = I(row, "quality_rank");
                var effects = ee.Values.Where(e => S(e, "drug_id") == pair.Key).ToList();
                var reduction = effects.FirstOrDefault(e => S(e, "effect_kind") == "durability");
                var repair = effects.FirstOrDefault(e => S(e, "effect_kind") == "durability_repair");
                SemanticRequire(durabilityTargets.Count > 0 && quality >= 1 && I(row, "strength_rank") == 1 &&
                    item == "durability.q" + quality && S(ii[item], "native_shortname") == "radiationresisttea" &&
                    S(ii[item], "menu_family") == "durability", "drugs", pair.Key, "durability", "须为四档独立茶并配置作用白名单");
                SemanticRequire(reduction != null && SemanticNumber(reduction["numeric_value"]) <= 1,
                    "drug_effects", pair.Key, "durability", "减耗比例须为 (0,1]");
                SemanticRequire(repair == null || quality == 4 && SemanticNumber(repair["numeric_value"]) <= 1 &&
                    SemanticNumber(reduction["numeric_value"]) == 1, "drug_effects", pair.Key, "repair", "仅至纯零磨损药可附带 (0,1] 修复比例");
            }
            var outputs = new HashSet<string>(StringComparer.Ordinal);
            var bossItems = new HashSet<string>(dd.Values.Where(d => S(d, "source_policy") == "boss_only").Select(d => S(d, "item_id")), StringComparer.Ordinal);
            foreach (var pair in rr)
            {
                var row = pair.Value; string item = S(row, "output_item_id");
                SemanticRequire(ii.ContainsKey(item) && I(row, "output_count") > 0 && outputs.Add(item), "recipes", pair.Key, "output_item_id/output_count", "输出未知、数量无效或重复输出配方");
                SemanticRequire(!bossItems.Contains(item), "recipes", pair.Key, "output_item_id", "Boss 专属药不能合成");
            }
            var ingredients = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in tables["recipe_inputs"])
            {
                string recipe = S(row, "recipe_id"), item = S(row, "input_item_id");
                SemanticRequire(rr.ContainsKey(recipe) && ii.ContainsKey(item) && I(row, "amount") > 0 && ingredients.Add(recipe + ":" + item), "recipe_inputs", recipe, "input_item_id/amount", "未知引用、无效数量或重复原料");
                var drug = dd.Values.FirstOrDefault(d => S(d, "item_id") == S(rr[recipe], "output_item_id"));
                int grade = I(ii[item], "material_grade");
                SemanticRequire(drug == null || grade == 0 || grade == I(drug, "quality_rank"), "recipe_inputs", recipe, item, "高档药基不能替代低档，等级须精确匹配");
            }
            foreach (var pair in rr) SemanticRequire(tables["recipe_inputs"].Any(r => S(r, "recipe_id") == pair.Key), "recipes", pair.Key, "inputs", "配方没有原料");
            foreach (var pair in dd.Where(p => S(p.Value, "source_policy") == "normal"))
            {
                var recipe = rr.FirstOrDefault(r => S(r.Value, "output_item_id") == S(pair.Value, "item_id"));
                SemanticRequire(recipe.Value != null, "drugs", pair.Key, "recipe", "普通药缺少配方");
                var bases = tables["recipe_inputs"].Where(r => S(r, "recipe_id") == recipe.Key && I(ii[S(r, "input_item_id")], "material_grade") > 0).ToList();
                SemanticRequire(bases.Count == 1 && I(ii[S(bases[0], "input_item_id")], "material_grade") == I(pair.Value, "quality_rank"), "recipes", recipe.Key, "plant_base", "须有且仅有一种匹配品质药基");
            }
            foreach (var pair in smokers)
            {
                var recipe = rr.FirstOrDefault(r => S(r.Value, "output_item_id") == pair.Key);
                SemanticRequire(recipe.Value != null && I(recipe.Value, "output_count") == 1, "smoking_profiles", pair.Key, "recipe", "华子须有输出一根完整成品的配方");
                var bases = tables["recipe_inputs"].Where(r => S(r, "recipe_id") == recipe.Key && I(ii[S(r, "input_item_id")], "material_grade") > 0).ToList();
                int quality = pair.Key[pair.Key.Length - 1] - '0';
                SemanticRequire(bases.Count == 1 && I(ii[S(bases[0], "input_item_id")], "material_grade") == quality, "recipes", recipe.Key, "plant_base", "华子须有且仅有一种精确匹配品质药基");
            }
            foreach (var pair in respawns)
            {
                var recipe = rr.FirstOrDefault(r => S(r.Value, "output_item_id") == pair.Key);
                SemanticRequire(recipe.Value != null && I(recipe.Value, "output_count") == 1, "respawn_profiles", pair.Key, "recipe", "须有一次产出一颗的配方");
                var inputs = new HashSet<string>(tables["recipe_inputs"].Where(r => S(r, "recipe_id") == recipe.Key).Select(r => S(r, "input_item_id")));
                SemanticRequire(inputs.SetEquals(new[] { "plant_base.q1", "mineral_powder" }), "respawn_profiles", pair.Key, "recipe", "只接受粗制药基与矿物粉末");
            }
            foreach (var pair in pp)
            {
                var row = pair.Value; bool confirm = B(row, "confirm_cancel");
                SemanticRequire(!confirm || B(row, "allow_cancel"), "buff_ui_profiles", pair.Key, "confirm_cancel", "不可结束的效果不能要求确认");
                SemanticTextReference(messages, S(row, "summary_key"), SemanticCommonPlaceholders, "buff_ui_profiles", pair.Key);
                var linked = dd.Values.Where(d => S(d, "ui_profile_id") == pair.Key).ToList();
                var allowed = linked.Count > 0 && linked.All(d => S(d, "group_id") == "life_boost") ? SemanticAllPlaceholders : SemanticCommonPlaceholders;
                SemanticTextReference(messages, S(row, "cancel_title_key"), allowed, "buff_ui_profiles", pair.Key, !confirm);
                SemanticTextReference(messages, S(row, "cancel_body_key"), allowed, "buff_ui_profiles", pair.Key, !confirm);
            }
            var reminderThresholds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in reminders)
            {
                var row = pair.Value; string profile = S(row, "profile_id"); int threshold = I(row, "seconds_before_end");
                var linked = dd.Values.Where(d => S(d, "ui_profile_id") == profile).ToList();
                SemanticRequire(pp.ContainsKey(profile) && threshold > 0 && linked.Count > 0 && linked.All(d => I(d, "duration_seconds") > threshold) && reminderThresholds.Add(profile + ":" + threshold), "buff_reminders", pair.Key, "seconds_before_end", "提醒须早于所有关联药品结束且不得重复");
                SemanticTextReference(messages, S(row, "message_key"), SemanticCommonPlaceholders, "buff_reminders", pair.Key);
            }
            foreach (var pair in crops)
                foreach (string key in new[] { "green_grade", "jungle_grade", "desert_grade", "snow_grade" })
                    SemanticRequire(I(pair.Value, key) >= 1 && I(pair.Value, key) <= 4, "crop_biomes", pair.Key, key, "群落品质须为 1～4");
            var sourceOutputs = new Dictionary<string, string>(StringComparer.Ordinal) { ["node_stage"] = "mineral_powder", ["ground_collect"] = "mineral_powder", ["corpse_harvest"] = "bio_concentrate", ["fish_gut"] = "bio_concentrate", ["underwater_untie"] = "blue_algae" };
            var sourceBindings = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in sources)
            {
                var row = pair.Value; string kind = S(row, "event_kind"), item = S(row, "item_id"), target = S(row, "target_key"), monument = S(row, "monument_key");
                SemanticRequire(sourceOutputs.ContainsKey(kind) && item == sourceOutputs[kind] && ii.ContainsKey(item), "material_sources", pair.Key, "item_id/event_kind", "当前行为不能投放该原料");
                SemanticRequire(I(row, "amount") > 0 && SemanticNumber(row["chance"]) >= 0 && SemanticNumber(row["chance"]) <= 1, "material_sources", pair.Key, "amount/chance", "无效数量或概率");
                if (kind == "fish_gut") SemanticRequire(SemanticId.IsMatch(target) && new[] { "fish.anchovy", "fish.herring", "fish.sardine", "fish.troutsmall", "fish.yellowperch", "fish.salmon", "fish.catfish", "fish.orangeroughy", "fish.smallshark" }.Contains(target), "material_sources", pair.Key, "target_key", "未支持剖鱼的真实整鱼短名");
                else SemanticPrefab(target, "material_sources", pair.Key, "target_key");
                if (kind == "node_stage") SemanticRequire(row["progress_threshold"].Type != JTokenType.Null && new[] { .25, .5, .75, 1.0 }.Contains(SemanticNumber(row["progress_threshold"])), "material_sources", pair.Key, "progress_threshold", "矿点只支持四个规定阶段");
                else SemanticRequire(row["progress_threshold"].Type == JTokenType.Null, "material_sources", pair.Key, "progress_threshold", "非矿点阶段字段必须为空");
                string threshold = row["progress_threshold"].Type == JTokenType.Null ? "" : SemanticNumber(row["progress_threshold"]).ToString("R", CultureInfo.InvariantCulture);
                string binding = kind + "|" + target + "|" + monument + "|" + threshold;
                SemanticRequire(sourceBindings.Add(binding), "material_sources", pair.Key, "target_key", "重复奖励绑定");
                SemanticRequire(!sources.Values.Any(other => !ReferenceEquals(other, row) && S(other, "event_kind") == kind && S(other, "target_key") == target && (S(other, "monument_key").Length == 0 || monument.Length == 0) && (other["progress_threshold"].Type == JTokenType.Null ? "" : SemanticNumber(other["progress_threshold"]).ToString("R", CultureInfo.InvariantCulture)) == threshold), "material_sources", pair.Key, "monument_key", "全局来源与地点来源重叠");
            }
            foreach (var pair in targets)
            {
                var row = pair.Value; string target = pair.Key, heart = S(row, "heart_item_id");
                SemanticPrefab(target, "organ_targets", target, "target_prefab");
                SemanticRequire(ii.ContainsKey(heart) && new[] { "ordinary_heart", "strong_heart" }.Contains(heart) && I(row, "required_hits") == (heart == "ordinary_heart" ? 3 : 6), "organ_targets", target, "heart_item_id/required_hits", "只支持已确认心脏及对应次数");
                SemanticRequire(!new[] { "/calf/", "/lamb", "/crabs/", "/jellyfish/", "peacekeeper", "bandit_guard", "corpse", "ragdoll" }.Any(excluded => target.Contains(excluded)), "organ_targets", target, "target_prefab", "排除幼体、无心脏生物、受保护 NPC 与非活体");
                SemanticRequire(!new[] { "/cow/", "/bull/", "/sheep/" }.Any(livestock => target.Contains(livestock)) || B(row, "adult_only"), "organ_targets", target, "adult_only", "牛羊必须保留成年限制");
            }
            var pools = new Dictionary<string, List<JObject>>(StringComparer.Ordinal);
            var entryIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in tables["loot_pool_entries"])
            {
                string pool = S(row, "pool_id"), entry = S(row, "entry_id"), item = S(row, "item_id");
                SemanticRequire(SemanticId.IsMatch(pool) && SemanticId.IsMatch(entry) && entryIds.Add(entry), "loot_pool_entries", entry, "pool_id/entry_id", "无效或重复条目 ID");
                SemanticRequire(ii.ContainsKey(item) && I(row, "amount") > 0 && I(row, "weight") > 0, "loot_pool_entries", entry, "item_id/amount/weight", "无效引用、数量或权重");
                SemanticRequire(!bossItems.Contains(item) && I(ii[item], "material_grade") == 0 && !new[] { "ordinary_heart", "strong_heart", "blue_algae" }.Contains(item), "loot_pool_entries", entry, "item_id", "箱池不能绕过 Boss、种植、活摘或蓝藻来源");
                if (!pools.ContainsKey(pool)) pools.Add(pool, new List<JObject>());
                pools[pool].Add(row);
            }
            var lootBindings = new List<JObject>();
            foreach (var pair in lootRules)
            {
                var row = pair.Value; string prefab = S(row, "target_prefab"), location = S(row, "location_kind"), mode = S(row, "selection_mode"), pool = S(row, "pool_id");
                SemanticPrefab(prefab, "loot_container_rules", pair.Key, "target_prefab");
                SemanticRequire(new[] { "road", "cardroom", "any" }.Contains(location) && new[] { "weighted_one", "bundle" }.Contains(mode) && pools.ContainsKey(pool) && SemanticNumber(row["chance"]) >= 0 && SemanticNumber(row["chance"]) <= 1, "loot_container_rules", pair.Key, "location_kind/selection_mode/pool_id/chance", "无效路线、概率或池引用");
                var rewardItems = new HashSet<string>(pools[pool].Select(entry => S(entry, "item_id")), StringComparer.Ordinal);
                SemanticRequire(!lootBindings.Any(other => S(other, "target_prefab") == prefab && (S(other, "location_kind") == location || S(other, "location_kind") == "any" || location == "any") && pools[S(other, "pool_id")].Any(entry => rewardItems.Contains(S(entry, "item_id")))), "loot_container_rules", pair.Key, "target_prefab", "同容器相同奖励渠道重叠");
                lootBindings.Add(row);
                foreach (var entry in pools[pool])
                {
                    string item = S(entry, "item_id");
                    if (mode == "bundle") SemanticRequire(new[] { "bio_concentrate", "mineral_powder" }.Contains(item), "loot_container_rules", pair.Key, "pool_id", "首版原料整包只含浓缩物和粉末");
                    else
                    {
                        var drug = dd.Values.FirstOrDefault(d => S(d, "item_id") == item);
                        bool roadside = location == "road" && drug != null && I(drug, "quality_rank") == 1 && new[] { "night_vision.q1", "blue_small.q1", "deep_breath.q1" }.Contains(item);
                        bool catalyst = location == "any" && SemanticCatalystCratePrefabs.Contains(prefab) && rewardItems.SetEquals(new[] { "neural_catalyst" });
                        SemanticRequire(roadside || catalyst, "loot_container_rules", pair.Key, "pool_id", "加权池须为路边入门药或独立催化剂渠道");
                    }
                }
            }
            var pickupBindings = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in pickups)
            {
                var row = pair.Value; string prefab = S(row, "target_prefab"), pool = S(row, "pool_id");
                SemanticPrefab(prefab, "pickup_reward_rules", pair.Key, "target_prefab");
                SemanticRequire(SemanticPickupPrefabs.Contains(prefab) && pickupBindings.Add(prefab), "pickup_reward_rules", pair.Key, "target_prefab", "须为已确认原生红卡/碎片拾取实体且不可重复投放");
                SemanticRequire(pools.ContainsKey(pool) && pools[pool].All(entry => S(entry, "item_id") == "neural_catalyst"), "pickup_reward_rules", pair.Key, "pool_id", "拾取奖励池只允许神经催化剂");
            }
            var roomBindings = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in rooms)
            {
                var row = pair.Value;
                SemanticRequire(I(row, "world_size") > 0, "cardroom_bounds", pair.Key, "world_size", "地图尺寸须为正 Int32");
                foreach (string axis in new[] { "x", "y", "z" })
                {
                    double center = SemanticNumber(row[axis]), size = SemanticNumber(row["size_" + axis]);
                    SemanticRequire(size > 0 && Math.Abs(center) + size / 2 <= 3.4028234663852886e38, "cardroom_bounds", pair.Key, axis, "尺寸须为正有限数，边界不得超出原生 float 范围");
                }
                string binding = string.Join("|", new[] { "world_seed", "world_size", "x", "y", "z", "size_x", "size_y", "size_z" }.Select(key => row[key].Type == JTokenType.Integer ? S(row, key) : SemanticNumber(row[key]).ToString("R", CultureInfo.InvariantCulture)));
                SemanticRequire(roomBindings.Add(binding), "cardroom_bounds", pair.Key, "room_id", "同地图重复边界");
            }
        }
