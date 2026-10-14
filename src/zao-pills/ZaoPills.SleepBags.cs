        // Cooldown is a player-specific view, not a mutation of the bag's timer.
        // Native placement/use/shared timers keep running throughout the buff.
        private static ZaoPills sleepBagHost;
        private static readonly FieldInfo sleepBagUnlockField = AccessTools.Field(typeof(SleepingBag), "unlockTime");
        private Harmony sleepBagHarmony;
        private bool sleepBagReady;

        private bool IsSleepBagItem(string id)
        {
            JObject definition;
            return id != null && items.TryGetValue(id, out definition) && S(definition, "menu_family") == "sleep_bag";
        }

        private void StartSleepBags()
        {
            sleepBagReady = false;
            sleepBagHost = this;
            try
            {
                if (sleepBagUnlockField == null || sleepBagUnlockField.FieldType != typeof(float))
                    throw new InvalidOperationException("SleepingBag.unlockTime signature changed");
                sleepBagHarmony = new Harmony("kitty.zaopills.sleepbags");
                sleepBagHarmony.Patch(AccessTools.Method(typeof(SleepingBag), nameof(SleepingBag.GetUnlockSeconds), new[] { typeof(ulong) }),
                    postfix: new HarmonyMethod(typeof(SleepBagUnlockPatch), nameof(SleepBagUnlockPatch.Postfix)));
                sleepBagHarmony.Patch(AccessTools.Method(typeof(SleepingBag), nameof(SleepingBag.ValidForPlayer), new[] { typeof(ulong), typeof(bool) }),
                    prefix: new HarmonyMethod(typeof(SleepBagValidityPatch), nameof(SleepBagValidityPatch.Prefix)));
                sleepBagHarmony.Patch(AccessTools.Method(typeof(SleepingBag), nameof(SleepingBag.SpawnPlayer), new[] { typeof(BasePlayer), typeof(NetworkableId) }),
                    transpiler: new HarmonyMethod(typeof(SleepBagSpawnPatch), nameof(SleepBagSpawnPatch.Transpiler)));
                sleepBagReady = true;
            }
            catch (Exception exception)
            {
                sleepBagHarmony?.UnpatchAll("kitty.zaopills.sleepbags");
                PrintError("Sleeping bag cooldown patches unavailable; menghan crafting/use disabled: " + exception.Message);
            }
        }

        private void StopSleepBags()
        {
            sleepBagReady = false;
            sleepBagHarmony?.UnpatchAll("kitty.zaopills.sleepbags");
            if (ReferenceEquals(sleepBagHost, this)) sleepBagHost = null;
            foreach (BasePlayer player in BasePlayer.activePlayerList) RefreshSleepBagOptions(player);
        }

        private bool SleepBagBypass(SleepingBag bag, ulong playerId)
        {
            // Static respawn areas and camper subclasses retain their rules.
            // Reassignment is checked on every query; the effect follows the player.
            if (!ready || !sleepBagReady || !effectPatchesReady || effectPaused || effectLoadingFailed || effectPersistenceFailed ||
                bag == null || bag.IsDestroyed || bag.GetType() != typeof(SleepingBag) || bag.isStatic ||
                playerId == 0 || bag.deployerUserID != playerId) return false;
            BasePlayer player = BasePlayer.FindByID(playerId);
            if (player == null || !player.IsConnected || player.IsNpc) return false;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            if (!ready || !sleepBagReady || !effectPatchesReady || effectPaused || effectPersistenceFailed) return false;
            ActiveDrug active;
            var groups = PlayerEffects(playerId);
            return groups != null && groups.TryGetValue("sleep_bag", out active) && active.Remaining > 0 && active.FreeSleepBags;
        }

        private void RefreshSleepBagOptions(BasePlayer player)
        {
            if (player != null && player.IsConnected && player.IsDead()) player.SendRespawnOptions();
        }

        private static float SleepBagSpawnUnlock(SleepingBag bag, BasePlayer player)
        {
            // Only replaces the single raw timer read in the original SpawnPlayer.
            // Ownership, blocked locations, hooks and RespawnAt remain native.
            return sleepBagHost?.SleepBagBypass(bag, player == null ? 0UL : player.userID) == true
                ? float.NegativeInfinity : (float)sleepBagUnlockField.GetValue(bag);
        }

        private static IEnumerable<CodeInstruction> RewriteSleepBagSpawn(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var clock = AccessTools.PropertyGetter(typeof(Time), nameof(Time.realtimeSinceStartup));
            var replacement = AccessTools.Method(typeof(ZaoPills), nameof(SleepBagSpawnUnlock));
            int count = code.Count(i => i.opcode == System.Reflection.Emit.OpCodes.Ldfld && Equals(i.operand, sleepBagUnlockField));
            if (count != 1) throw new InvalidOperationException("Expected exactly one raw SleepingBag timer check");
            for (int i = 0; i < code.Count; i++)
            {
                var instruction = code[i];
                if (instruction.opcode == System.Reflection.Emit.OpCodes.Ldfld && Equals(instruction.operand, sleepBagUnlockField))
                {
                    if (i + 2 >= code.Count || !code[i + 1].Calls(clock) || code[i + 2].opcode != System.Reflection.Emit.OpCodes.Clt)
                        throw new InvalidOperationException("SleepingBag timer comparison changed");
                    var loadPlayer = new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_0);
                    loadPlayer.labels.AddRange(instruction.labels);
                    loadPlayer.blocks.AddRange(instruction.blocks);
                    instruction.labels.Clear(); instruction.blocks.Clear();
                    instruction.opcode = System.Reflection.Emit.OpCodes.Call; instruction.operand = replacement;
                    yield return loadPlayer;
                }
                yield return instruction;
            }
        }

        private static class SleepBagUnlockPatch
        {
            public static void Postfix(SleepingBag __instance, ulong playerID, bool __runOriginal, ref float __result)
            {
                if (__runOriginal && sleepBagHost?.SleepBagBypass(__instance, playerID) == true) __result = 0f;
            }
        }

        private static class SleepBagValidityPatch
        {
            public static void Prefix(SleepingBag __instance, ulong playerID, bool __runOriginal, ref bool ignoreTimers)
            {
                if (__runOriginal && sleepBagHost?.SleepBagBypass(__instance, playerID) == true) ignoreTimers = true;
            }
        }

        private static class SleepBagSpawnPatch
        {
            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                return RewriteSleepBagSpawn(instructions);
            }
        }
