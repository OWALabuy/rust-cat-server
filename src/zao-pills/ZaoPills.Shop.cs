        // Shop authorization is separate from natural loot/recipe source_policy.
        // Only configured finished medicines are exposed; no materials or harvesting tool.
        private string ShopMedicineId(string shortname, ulong skin)
        {
            string id;
            if (!ready || !configValid || !customBindings.TryGetValue(Binding(shortname, skin), out id)
                || !drugs.Values.Any(row => S(row, "item_id") == id) && SmokingProfile(id) == null && RespawnProfile(id) == null) return null;
            if (IsDurabilityItem(id) && !durabilityReady) return null;
            if (IsSleepBagItem(id) && !sleepBagReady) return null;
            if (SmokingProfile(id) != null && !smokingReady || RespawnProfile(id) != null && !RespawnReady) return null;
            return id;
        }
        private bool CanShopBuy(string shortname, ulong skin) => ShopMedicineId(shortname, skin) != null;
        private Item CreateShopItem(string shortname, ulong skin)
        {
            string id = ShopMedicineId(shortname, skin);
            if (id == null) return null;
            Item item = CreateCustom(id, 1);
            if (IsShopItem(item, shortname, skin)) return item;
            item?.Remove();
            return null;
        }
        private bool IsShopItem(Item actual, string shortname, ulong skin)
        {
            string id = ShopMedicineId(shortname, skin);
            if (id == null || actual == null || !actual.IsValid() || actual.info?.shortname != shortname || actual.skin != skin
                || actual.blueprintTarget != 0 || actual.instanceData != null || actual.amount < 1 || actual.amount > StackLimit(id)) return false;
            JObject definition = items[id], profile = SmokingProfile(id);
            if (profile == null) return !actual.hasCondition && actual.name == S(definition, "display_name");
            float maximum = F(profile, "max_condition");
            if (!actual.hasCondition || float.IsNaN(actual.condition) || float.IsInfinity(actual.condition)
                || actual.maxCondition != maximum || actual.condition <= 0 || actual.condition > maximum) return false;
            int remaining = SmokingPuffsLeft(actual, profile);
            if (remaining <= 0 || Math.Abs(actual.condition - SmokingConditionForPuffs(remaining, profile)) > maximum * 0.000001f
                || !SmokingUnused(actual, profile) && actual.amount != 1) return false;
            return actual.name == S(definition, "display_name") || actual.name == SmokingDisplayName(actual, definition);
        }
        // Remaining usable charges, rather than the native carrier's condition maximum.
        private double GetShopConditionFactor(Item actual, string shortname, ulong skin)
        {
            if (!IsShopItem(actual, shortname, skin)) return -1d;
            JObject profile = SmokingProfile(ItemId(actual));
            return profile == null ? 1d : (double)SmokingPuffsLeft(actual, profile) / I(profile, "puffs_per_item");
        }
