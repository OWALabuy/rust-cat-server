        // Player-owned durability effects. Native wear is adjusted once through
        // OnLoseCondition; incremental repair never invokes DoRepair/max loss.
        private bool durabilityReady;
        private readonly Dictionary<string, JObject> durabilityTargets = new Dictionary<string, JObject>(StringComparer.Ordinal);

        private bool IsDurabilityItem(string id)
        {
            JObject definition;
            return items.TryGetValue(id, out definition) && S(definition, "menu_family") == "durability";
        }

        private void StartDurability()
        {
            durabilityReady = false;
            durabilityTargets.Clear();
            foreach (JObject row in Rows("durability_targets"))
            {
                string name = S(row, "native_shortname");
                ItemDefinition definition = ItemManager.FindItemDefinition(name);
                if (definition == null || !definition.condition.enabled || !definition.isHoldable)
                {
                    PrintError("Durability whitelist item unavailable or not a held condition item: " + name);
                    return;
                }
                durabilityTargets.Add(name, row);
            }
            durabilityReady = durabilityTargets.Count > 0;
        }

        private void StopDurability()
        {
            durabilityReady = false;
            durabilityTargets.Clear();
        }

        private bool DurabilityPlayerEligible(BasePlayer player)
        {
            return ready && durabilityReady && effectPatchesReady && !effectPaused &&
                !effectLoadingFailed && !effectPersistenceFailed && player != null &&
                player.IsConnected && !player.IsDead() && !player.IsSleeping() &&
                !player.IsWounded() && !player.IsRestrained && player.CanInteract();
        }

        private bool DurabilityTarget(Item item, BasePlayer player, string flag)
        {
            JObject target;
            // Resolve registered identities before the vanilla carrier whitelist:
            // cat_claw/huazi and any future registered mod item never inherit it.
            return item != null && item.info != null && item.hasCondition &&
                item.condition > 0 && item.maxCondition > 0 && !IsCustom(item) &&
                item.GetOwnerPlayer() == player && player.GetActiveItem() == item &&
                durabilityTargets.TryGetValue(item.info.shortname, out target) && B(target, flag);
        }

        private void OnLoseCondition(Item item, ref float amount)
        {
            if (amount <= 0 || float.IsNaN(amount) || float.IsInfinity(amount) || item == null) return;
            BasePlayer player = item.GetOwnerPlayer();
            if (!DurabilityPlayerEligible(player) || !DurabilityTarget(item, player, "reduce_wear")) return;
            // Settle expiry before granting a benefit; never use a cached expired drug.
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            if (!DurabilityPlayerEligible(player)) return;
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            ActiveDrug active;
            if (groups == null || !groups.TryGetValue("durability", out active) || active.Remaining <= 0) return;
            amount *= 1f - Mathf.Clamp01(active.DurabilityReduction);
        }

        private static bool DurabilityRepairDue(ActiveDrug active, double elapsed, bool eligible)
        {
            if (!eligible || active.DurabilityRepairFraction <= 0 || active.Remaining <= 0)
            { active.DurabilityRepairPhase = 0; return false; }
            if (elapsed <= 0 || double.IsNaN(elapsed) || double.IsInfinity(elapsed)) return false;
            double total = active.DurabilityRepairPhase + elapsed;
            active.DurabilityRepairPhase = total % 5d;
            // At most one tick after a stalled server. No backlog of free repairs.
            return total >= 5d;
        }

        private void AdvanceDurabilityRepair(BasePlayer player, ActiveDrug active, double elapsed)
        {
            Item held = player.GetActiveItem();
            bool eligible = DurabilityPlayerEligible(player) && DurabilityTarget(held, player, "allow_repair");
            if (!DurabilityRepairDue(active, elapsed, eligible)) return;
            float before = held.condition;
            held.RepairCondition(held.maxCondition * active.DurabilityRepairFraction);
            if (held.condition != before) held.MarkDirty();
        }
