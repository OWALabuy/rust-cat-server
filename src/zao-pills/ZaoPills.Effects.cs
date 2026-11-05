        // Member fragment assembled into ZaoPills.cs. No runtime files are shipped here.
        // Local server API: BasePlayer.MaxHealth/AirFactor, EnvSync.Save(SaveInfo),
        // ItemModConsume.DoAction; Harmony changes only the individual player's result.
        private const string EffectDataPath = "ZaoPills/Effects";
        private const string EffectInventoryButton = "ZaoPills.BuffButton";
        private const string EffectPanel = "ZaoPills.BuffPanel";
        private const string EffectConfirmPanel = "ZaoPills.BuffConfirm";
        private const string EffectReminderPanel = "ZaoPills.BuffReminder";
        private const string EffectVisionPanel = "ZaoPills.VisionFilter";
        [ThreadStatic] private static bool effectInventoryNetworkSave;
        [ThreadStatic] private static BasePlayer effectLoadingPlayer;
        private static ZaoPills effectHost;
        private Harmony effectHarmony;
        private EffectStore effectStore = new EffectStore();
        private RecordJournal effectJournal;
        private readonly HashSet<ulong> effectDirtyPlayers = new HashSet<ulong>();
        private readonly Dictionary<ulong, double> effectOnlineClocks = new Dictionary<ulong, double>();
        private readonly HashSet<ulong> effectOpenPanels = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> effectCancelRequests = new Dictionary<ulong, string>();
        private readonly Dictionary<ulong, string> effectRenderedRows = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> effectVisionShown = new HashSet<ulong>();
        private readonly HashSet<ulong> effectButtonShown = new HashSet<ulong>();
        private Timer effectTickTimer;
        private Timer effectSaveTimer;
        private EnvSync effectEnvironment;
        private bool effectPatchesReady;
        private bool effectLoadingFailed;
        private bool effectPersistenceFailed;
        private bool effectPaused = true;
        private bool effectHealthPatchReady;

        private sealed class EffectStore
        {
            public string Epoch;
            public long Sequence;
            public int Version = 1;
            public string WipeIdentity;
            public Dictionary<ulong, Dictionary<string, ActiveDrug>> Players = new Dictionary<ulong, Dictionary<string, ActiveDrug>>();
        }

        private sealed class ActiveDrug
        {
            public string InstanceId;
            public string DrugId;
            public string ItemId;
            public string GroupId;
            public string DisplayName;
            public string DescriptionKey;
            public string UiProfile;
            public int Strength;
            public int Quality;
            public double Remaining;
            // Snapshot active gameplay values. A configuration edit does not silently
            // refill an existing instance or change its strength halfway through.
            public float MaxHealth;
            public bool FreeBreathing;
            public bool FreeSleepBags;
            public string VisionMode;
            public float DurabilityReduction;
            public float DurabilityRepairFraction;
            public double DurabilityRepairPhase;
            public HashSet<string> RemindersSent = new HashSet<string>();
        }

        private string EffectWipeIdentity()
        {
            return !string.IsNullOrEmpty(SaveRestore.WipeId)
                ? SaveRestore.WipeId
                : SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private void InitEffects()
        {
            effectHost = this;
            try
            {
                string path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, EffectDataPath + ".json");
                if (System.IO.File.Exists(path))
                    effectStore = JsonConvert.DeserializeObject<EffectStore>(System.IO.File.ReadAllText(path));
                if (effectStore == null || effectStore.Version != 1 || effectStore.Players == null)
                    throw new InvalidOperationException("Unsupported or incomplete saved drug state");
                if (string.IsNullOrEmpty(effectStore.Epoch)) NormalizeLegacyEffects();
                ValidateEffectStore();
                if (!string.IsNullOrEmpty(effectStore.WipeIdentity)) OpenEffectJournal();
                else Require(!System.IO.File.Exists(System.IO.Path.ChangeExtension(path, ".journal")) ||
                    new System.IO.FileInfo(System.IO.Path.ChangeExtension(path, ".journal")).Length == 0, "Drug journal identity snapshot is missing");
            }
            catch (Exception exception)
            {
                // Never overwrite an unreadable file with an empty collection.
                effectLoadingFailed = true;
                PrintError("ZaoPills drug state could not be read; consumption is disabled: " + exception.Message);
            }
            if (!effectLoadingFailed)
            {
                try
                {
                    effectHarmony = new Harmony("kitty.zaopills.effects");
                    InstallEffectHealthPatches();
                }
                catch (Exception exception)
                {
                    effectHarmony?.UnpatchAll("kitty.zaopills.effects");
                    effectHealthPatchReady = false;
                    PrintError("Startup health preservation patch unavailable: " + exception.Message);
                }
            }
        }

        private void InstallEffectHealthPatches()
        {
            if (effectHealthPatchReady) return;
            effectHarmony.Patch(AccessTools.Method(typeof(BasePlayer), nameof(BasePlayer.MaxHealth)),
                postfix: new HarmonyMethod(typeof(EffectHealthPatch), nameof(EffectHealthPatch.Postfix)));
            effectHarmony.Patch(AccessTools.Method(typeof(BaseCombatEntity), nameof(BaseCombatEntity.PostServerLoad)),
                prefix: new HarmonyMethod(typeof(EffectStartupHealthPatch), nameof(EffectStartupHealthPatch.Prefix)),
                finalizer: new HarmonyMethod(typeof(EffectStartupHealthPatch), nameof(EffectStartupHealthPatch.Finalizer)));
            effectHealthPatchReady = true;
        }

        private bool CanPreserveStartupHealth(BasePlayer player)
        {
            bool valid = player != null && !ready && configValid && B(Settings, "enabled") && !effectLoadingFailed &&
                !string.IsNullOrEmpty(SaveRestore.WipeId) &&
                string.Equals(effectStore.WipeIdentity, SaveRestore.WipeId, StringComparison.Ordinal);
            return valid;
        }

        private float StoredMaxHealth(BasePlayer player)
        {
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            return groups == null ? 0f : groups.Values.Where(active => active != null && active.Remaining > 0 &&
                active.MaxHealth > 0 && !float.IsNaN(active.MaxHealth) && !float.IsInfinity(active.MaxHealth))
                .Select(active => active.MaxHealth).DefaultIfEmpty(0f).Max();
        }

        private static class EffectStartupHealthPatch
        {
            public static void Prefix(BaseCombatEntity __instance, out BasePlayer __state)
            {
                __state = effectLoadingPlayer;
                BasePlayer player = __instance as BasePlayer;
                effectLoadingPlayer = effectHost?.CanPreserveStartupHealth(player) == true ? player : null;
            }
            public static Exception Finalizer(Exception __exception, BasePlayer __state)
            {
                effectLoadingPlayer = __state;
                return __exception;
            }
        }

        private void StartEffects()
        {
            if (effectLoadingFailed) return;
            string wipe = EffectWipeIdentity();
            if (!string.Equals(effectStore.WipeIdentity, wipe, StringComparison.Ordinal))
            {
                effectStore = new EffectStore { WipeIdentity = wipe, Epoch = effectStore.Epoch, Sequence = effectJournal?.Sequence ?? effectStore.Sequence };
                effectDirtyPlayers.Clear();
                if (!WriteEffectState(force: true)) return;
            }
            effectEnvironment = BaseNetworkable.serverEntities.OfType<EnvSync>().FirstOrDefault();
            try
            {
                if (effectHarmony == null) effectHarmony = new Harmony("kitty.zaopills.effects");
                InstallEffectHealthPatches();
                effectHarmony.Patch(AccessTools.Method(typeof(BasePlayer), nameof(BasePlayer.AirFactor)),
                    prefix: new HarmonyMethod(typeof(EffectAirPatch), nameof(EffectAirPatch.Prefix)));
                effectHarmony.Patch(AccessTools.Method(typeof(BasePlayer), nameof(BasePlayer.Save)),
                    postfix: new HarmonyMethod(typeof(EffectHealthNetworkPatch), nameof(EffectHealthNetworkPatch.Postfix)));
                effectHarmony.Patch(AccessTools.Method(typeof(EnvSync), nameof(EnvSync.Save)),
                    postfix: new HarmonyMethod(typeof(EffectEnvironmentPatch), nameof(EffectEnvironmentPatch.Postfix)));
                effectHarmony.Patch(AccessTools.Method(typeof(BaseNetworkable), nameof(BaseNetworkable.CanUseNetworkCache)),
                    postfix: new HarmonyMethod(typeof(EffectEnvironmentCachePatch), nameof(EffectEnvironmentCachePatch.Postfix)));
                effectHarmony.Patch(AccessTools.Method(typeof(PlayerInventory), nameof(PlayerInventory.Save)),
                    postfix: new HarmonyMethod(typeof(EffectInventorySnapshotPatch), nameof(EffectInventorySnapshotPatch.Postfix)));
                effectHarmony.Patch(AccessTools.Method(typeof(PlayerInventory), nameof(PlayerInventory.SendUpdatedInventoryInternal)),
                    prefix: new HarmonyMethod(typeof(EffectInventoryContextPatch), nameof(EffectInventoryContextPatch.Prefix)),
                    finalizer: new HarmonyMethod(typeof(EffectInventoryContextPatch), nameof(EffectInventoryContextPatch.Finalizer)));
                effectHarmony.Patch(AccessTools.Method(typeof(ItemContainer), nameof(ItemContainer.Save)),
                    postfix: new HarmonyMethod(typeof(EffectAttireSnapshotPatch), nameof(EffectAttireSnapshotPatch.Postfix)));
                effectHarmony.Patch(AccessTools.Method(typeof(ItemModConsume), nameof(ItemModConsume.DoAction)),
                    prefix: new HarmonyMethod(typeof(EffectConsumePatch), nameof(EffectConsumePatch.Prefix)));
                effectPatchesReady = true;
            }
            catch (Exception exception)
            {
                effectHarmony?.UnpatchAll("kitty.zaopills.effects");
                effectHealthPatchReady = false;
                effectPatchesReady = false;
                PrintError("Drug API patches unavailable; consumption disabled: " + exception.Message);
            }
            effectPaused = !ready || !effectPatchesReady;
            foreach (BasePlayer player in BasePlayer.activePlayerList) EffectPlayerConnected(player);
            effectTickTimer = timer.Every(Mathf.Max(0.25f, F(Settings, "effect_tick_seconds", 1f)), TickEffects);
            effectSaveTimer = timer.Every(Mathf.Max(5f, F(Settings, "effect_save_seconds", 30f)), SaveEffectState);
        }

        private void StopEffects()
        {
            effectTickTimer?.Destroy();
            effectSaveTimer?.Destroy();
            SaveEffectState();
            WriteEffectState(force: true);
            effectPatchesReady = false;
            effectHarmony?.UnpatchAll("kitty.zaopills.effects");
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                DestroyEffectUi(player);
                SendRealEnvironment(player);
                RefreshEffectAttire(player);
            }
            effectOnlineClocks.Clear();
            effectOpenPanels.Clear();
            effectCancelRequests.Clear();
            effectRenderedRows.Clear();
            effectVisionShown.Clear();
            effectButtonShown.Clear();
            if (ReferenceEquals(effectHost, this)) effectHost = null;
            // Do not clamp health on a reload: the saved buff will immediately resume.
            // Explicit cancellation/expiry is the operation that lowers the ceiling.
        }

        private void EffectPlayerConnected(BasePlayer player)
        {
            if (player == null || !player.IsConnected || effectLoadingFailed) return;
            if (!ready || !effectPatchesReady) return;
            effectPaused = false;
            effectOnlineClocks[player.userID] = Time.realtimeSinceStartupAsDouble;
            AddEffectInventoryButton(player);
            ApplyEffectVisuals(player);
            SendRealEnvironment(player);
            RefreshEffectAttire(player);
            player.SendNetworkUpdate();
            RefreshSleepBagOptions(player);
        }

        private void EffectPlayerDisconnected(BasePlayer player)
        {
            if (player == null) return;
            if (ready && !effectPaused) AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            effectOnlineClocks.Remove(player.userID);
            effectOpenPanels.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            effectVisionShown.Remove(player.userID);
            effectButtonShown.Remove(player.userID);
            DestroyEffectUi(player);
            WriteEffectState(player.userID);
        }

        private void EffectPlayerDied(BasePlayer player)
        {
            if (player == null) return;
            if (ready && !effectPaused) AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            effectOpenPanels.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            DestroyEffectUi(player);
            effectVisionShown.Remove(player.userID);
            effectButtonShown.Remove(player.userID);
            // Preserve the original instance and remaining ONLINE time. TickEffects
            // continues counting a connected player on the death/respawn screen.
            WriteEffectState(player.userID);
        }

        private void SaveEffectState()
        {
            if (effectLoadingFailed) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (ready && !effectPaused)
                foreach (BasePlayer player in BasePlayer.activePlayerList)
                    if (effectOnlineClocks.ContainsKey(player.userID)) AdvancePlayerEffects(player, now, false);
            WriteEffectState();
        }

        private void EffectProtectionPaused()
        {
            // Root calls this BEFORE changing ready. Settle the last online
            // interval once, then leave all saved durations paused until restore.
            double now = Time.realtimeSinceStartupAsDouble;
            foreach (BasePlayer player in BasePlayer.activePlayerList)
                if (effectOnlineClocks.ContainsKey(player.userID)) AdvancePlayerEffects(player, now, false);
            WriteEffectState();
            effectPaused = true;
            effectOnlineClocks.Clear();
            effectOpenPanels.Clear();
            effectCancelRequests.Clear();
            effectRenderedRows.Clear();
            effectVisionShown.Clear();
            effectButtonShown.Clear();
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                DestroyEffectUi(player);
                SendRealEnvironment(player);
                RefreshEffectAttire(player);
                player.SendNetworkUpdate();
                RefreshSleepBagOptions(player);
            }
        }

        private static bool ValidActiveDrug(string group, ActiveDrug active) =>
            !string.IsNullOrEmpty(group) && active != null && !string.IsNullOrEmpty(active.InstanceId) &&
            string.Equals(group, active.GroupId, StringComparison.Ordinal) && active.Remaining > 0 &&
            !double.IsNaN(active.Remaining) && !double.IsInfinity(active.Remaining) &&
            active.MaxHealth >= 0 && !float.IsNaN(active.MaxHealth) && !float.IsInfinity(active.MaxHealth) &&
            active.DurabilityReduction >= 0 && active.DurabilityReduction <= 1 &&
            active.DurabilityRepairFraction >= 0 && active.DurabilityRepairFraction <= 1 &&
            active.DurabilityRepairPhase >= 0 && active.DurabilityRepairPhase < 5 &&
            (group != "sleep_bag" || active.FreeSleepBags) && (!active.FreeSleepBags || group == "sleep_bag") &&
            (group != "durability" || active.DurabilityReduction > 0) &&
            (active.DurabilityRepairFraction <= 0 || group == "durability" && active.Quality == 4 && active.DurabilityReduction == 1);
        private void NormalizeLegacyEffects()
        {
            foreach (ulong id in effectStore.Players.Keys.ToArray())
            {
                var groups = effectStore.Players[id];
                if (groups == null) { effectStore.Players.Remove(id); continue; }
                foreach (string group in groups.Keys.ToArray())
                {
                    ActiveDrug active = groups[group];
                    if (!ValidActiveDrug(group, active)) groups.Remove(group);
                    else if (active.RemindersSent == null) active.RemindersSent = new HashSet<string>();
                }
                if (groups.Count == 0) effectStore.Players.Remove(id);
            }
        }
        private static bool ValidEffectGroups(Dictionary<string, ActiveDrug> groups) => groups != null && groups.Count > 0 &&
            groups.All(pair => ValidActiveDrug(pair.Key, pair.Value) && pair.Value.RemindersSent != null);
        private void ValidateEffectStore()
        {
            Require(effectStore != null && effectStore.Version == 1 && effectStore.Sequence >= 0 && effectStore.Players != null &&
                (!string.IsNullOrEmpty(effectStore.WipeIdentity) || effectStore.Players.Count == 0 && string.IsNullOrEmpty(effectStore.Epoch) && effectStore.Sequence == 0), "Drug snapshot structure is invalid");
            foreach (var pair in effectStore.Players) Require(pair.Key != 0 && ValidEffectGroups(pair.Value), "Drug snapshot player state is invalid");
        }
        private void WriteEffectSnapshot(long sequence)
        { effectStore.Sequence = sequence; WriteJsonAtomically(EffectDataPath, effectStore); }
        private void OpenEffectJournal()
        {
            ValidateEffectStore(); Require(!string.IsNullOrEmpty(effectStore.WipeIdentity), "Drug wipe identity is missing");
            string path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, EffectDataPath + ".journal");
            if (string.IsNullOrEmpty(effectStore.Epoch))
            {
                Require(effectStore.Sequence == 0 && (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length == 0), "Drug journal identity snapshot is missing");
                effectStore.Epoch = Guid.NewGuid().ToString("N"); WriteEffectSnapshot(0);
            }
            Require(Guid.TryParseExact(effectStore.Epoch, "N", out _), "Drug journal identity is invalid");
            effectJournal = new RecordJournal(path, effectStore.Epoch, effectStore.Sequence, (key, value) =>
            {
                Require(ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out ulong player) && player != 0 && value != null, "Drug journal player identity is invalid");
                if (value.Type == JTokenType.Null) { effectStore.Players.Remove(player); return; }
                var groups = value.Type == JTokenType.Object ? value.ToObject<Dictionary<string, ActiveDrug>>() : null;
                Require(ValidEffectGroups(groups), "Drug journal effects are invalid"); effectStore.Players[player] = groups;
            });
            ValidateEffectStore(); effectJournal.Checkpoint(WriteEffectSnapshot);
        }
        private bool WriteEffectState(ulong playerId = 0, bool force = false)
        {
            if (effectLoadingFailed || effectPersistenceFailed) return false;
            if (playerId != 0 && !effectDirtyPlayers.Contains(playerId)) return true;
            if (playerId == 0 && !force && effectJournal != null && effectDirtyPlayers.Count == 0 && effectJournal.Bytes < 4L * 1024 * 1024) return true;
            if (playerId == 0 && effectJournal == null && string.IsNullOrEmpty(effectStore.WipeIdentity) && effectStore.Players.Count == 0) return true;
            try
            {
                if (effectJournal == null) OpenEffectJournal();
                if (playerId == 0)
                {
                    if (force) { effectJournal.Checkpoint(WriteEffectSnapshot, true); effectDirtyPlayers.Clear(); }
                    else
                    {
                        // Only online/changed actors enter this bounded batch; offline history stays in the snapshot.
                        var actors = new List<ulong>(32);
                        var batch = new Dictionary<string, object>();
                        while (effectDirtyPlayers.Count > 0)
                        {
                            actors.Clear(); batch.Clear(); int bytes = 0;
                            foreach (ulong id in effectDirtyPlayers)
                            {
                                effectStore.Players.TryGetValue(id, out var current);
                                bool empty = current == null || current.Count == 0;
                                Require(empty || ValidEffectGroups(current), "Current drug effects are invalid");
                                var value = empty ? JValue.CreateNull() : JToken.FromObject(current);
                                int size = System.Text.Encoding.UTF8.GetByteCount(value.ToString(Formatting.None)) + 32;
                                if (actors.Count > 0 && bytes + size > 512 * 1024) break;
                                bytes += size; actors.Add(id); batch.Add(id.ToString(CultureInfo.InvariantCulture), value);
                                if (actors.Count == 32) break;
                            }
                            effectJournal.Append(batch);
                            foreach (ulong id in actors) effectDirtyPlayers.Remove(id);
                            if (effectJournal.Bytes >= 4L * 1024 * 1024)
                            { effectJournal.Checkpoint(WriteEffectSnapshot, true); effectDirtyPlayers.Clear(); }
                        }
                        if (effectJournal.Bytes >= 4L * 1024 * 1024) effectJournal.Checkpoint(WriteEffectSnapshot);
                    }
                }
                else
                {
                    effectStore.Players.TryGetValue(playerId, out var groups);
                    bool empty = groups == null || groups.Count == 0;
                    Require(empty || ValidEffectGroups(groups), "Current drug effects are invalid");
                    effectJournal.Append(playerId.ToString(CultureInfo.InvariantCulture), empty ? null : groups);
                    if (empty) effectStore.Players.Remove(playerId);
                    effectDirtyPlayers.Remove(playerId);
                }
                return true;
            }
            catch (Exception exception)
            {
                effectPersistenceFailed = true;
                PrintError("Drug state was not saved; new consumption is paused: " + exception.Message);
                return false;
            }
        }

        private void ResetEffectState()
        {
            if (effectLoadingFailed || effectPersistenceFailed) return;
            effectStore = new EffectStore { WipeIdentity = EffectWipeIdentity(), Epoch = effectStore.Epoch, Sequence = effectJournal?.Sequence ?? effectStore.Sequence };
            effectDirtyPlayers.Clear();
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                DestroyEffectUi(player);
                SendRealEnvironment(player);
                RefreshEffectAttire(player);
                ClampEffectHealth(player);
                effectOnlineClocks[player.userID] = Time.realtimeSinceStartupAsDouble;
                RefreshSleepBagOptions(player);
            }
            effectOpenPanels.Clear();
            effectCancelRequests.Clear();
            effectVisionShown.Clear();
            effectButtonShown.Clear();
            WriteEffectState(force: true);
        }

        private Dictionary<string, ActiveDrug> PlayerEffects(ulong playerId, bool create = false)
        {
            Dictionary<string, ActiveDrug> groups;
            if (!effectStore.Players.TryGetValue(playerId, out groups) && create)
                effectStore.Players[playerId] = groups = new Dictionary<string, ActiveDrug>();
            return groups;
        }

        private static int EffectPriority(int strength, int quality, ActiveDrug current)
        {
            if (current == null) return 1;
            int strengthOrder = strength.CompareTo(current.Strength);
            return strengthOrder != 0 ? strengthOrder : quality.CompareTo(current.Quality);
        }

        private ActiveDrug EffectFromDefinition(JObject drug)
        {
            string drugId = S(drug, "drug_id");
            string itemId = S(drug, "item_id");
            JObject itemDefinition;
            if (!items.TryGetValue(itemId, out itemDefinition)) return null;
            var active = new ActiveDrug
            {
                InstanceId = Guid.NewGuid().ToString("N"), DrugId = drugId, ItemId = itemId,
                GroupId = S(drug, "group_id"), DisplayName = S(itemDefinition, "display_name", itemId),
                DescriptionKey = S(itemDefinition, "description_key"), UiProfile = S(drug, "ui_profile_id"),
                Strength = I(drug, "strength_rank"), Quality = I(drug, "quality_rank"),
                Remaining = I(drug, "duration_seconds")
            };
            List<JObject> rows;
            if (!effectsByDrug.TryGetValue(drugId, out rows) || rows.Count == 0) return null;
            foreach (JObject effect in rows)
            {
                switch (S(effect, "effect_kind"))
                {
                    case "sleep_bag_cooldown": active.FreeSleepBags = F(effect, "numeric_value") == 1; break;
                    case "durability": active.DurabilityReduction = F(effect, "numeric_value"); break;
                    case "durability_repair": active.DurabilityRepairFraction = F(effect, "numeric_value"); break;
                    case "max_health": active.MaxHealth = F(effect, "numeric_value"); break;
                    case "underwater_breathing": active.FreeBreathing = F(effect, "numeric_value") > 0; break;
                    case "night_vision": active.VisionMode = S(effect, "mode"); break;
                    default: return null; // Never consume a drug whose effect is not implemented.
                }
            }
            if (active.Remaining <= 0 || string.IsNullOrEmpty(active.GroupId)) return null;
            return active;
        }

        private bool EffectRendererAvailable(ActiveDrug active)
        {
            if (!effectPatchesReady || (active.GroupId == "durability" && !durabilityReady) || (active.GroupId == "sleep_bag" && !sleepBagReady)) return false;
            if (string.IsNullOrEmpty(active.VisionMode)) return true;
            if (effectEnvironment == null || effectEnvironment.IsDestroyed) return false;
            // A native NVG renderer without occupying an attire slot is not yet
            // verified. Do not send demo-only togglenvg or give invisible equipment.
            return active.VisionMode == "daylight" || active.VisionMode == "green_daylight";
        }

        // Root routes OnItemAction here first. A non-null return suppresses ALL
        // vanilla consumable modifiers/nutrition/products for only our custom tea.
        private object EffectItemAction(Item item, string action, BasePlayer player)
        {
            if (item == null || player == null || !IsCustom(item)) return null;
            JObject drug = drugs.Values.FirstOrDefault(row => S(row, "item_id") == ItemId(item));
            if (drug == null) return null;
            // Native ItemModConsume command is "consume". Other actions are not food.
            if (action != "consume") return null;
            TryConsumeEffect(item, player, drug);
            return false;
        }

        private bool TryConsumeEffect(Item item, BasePlayer player, JObject drug)
        {
            if (!ready || effectLoadingFailed || effectPersistenceFailed || item == null || player == null || item.amount < 1 || !player.IsConnected ||
                player.IsDead() || player.IsSleeping() || player.IsWounded() || player.IsRestrained ||
                !player.CanInteract() || item.GetOwnerPlayer() != player)
                return false;
            ItemModConsume consumable = item.info.GetComponent<ItemModConsume>();
            if (consumable == null || !consumable.CanDoAction(item, player)) return false;
            ActiveDrug next = EffectFromDefinition(drug);
            if (next == null || !EffectRendererAvailable(next))
            {
                Notice(player, "此药暂不能使用，药品未消耗，请联系管理员。");
                return false;
            }
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID, true);
            ActiveDrug current;
            groups.TryGetValue(next.GroupId, out current);
            if (EffectPriority(next.Strength, next.Quality, current) < 0)
            {
                Notice(player, "已有更强的同类药效，本次未服用。");
                return false;
            }
            // Durable state must succeed BEFORE touching the item. A failed commit
            // rolls back the group, so it cannot charge for a lost buff.
            groups[next.GroupId] = next;
            effectDirtyPlayers.Add(player.userID);
            if (!WriteEffectState(player.userID))
            {
                if (current == null) groups.Remove(next.GroupId); else groups[next.GroupId] = current;
                if (groups.Count == 0) effectStore.Players.Remove(player.userID);
                Notice(player, "服用失败，药品未消耗，请稍后再试。");
                return false;
            }
            // Match the verified native UseItem implementation directly for this
            // intercepted custom item: exactly ONE, including ownership accounting.
            // Do not invoke OnItemUse modifiers that can change amountToConsume or
            // turn a custom tea into a free buff after this durable write.
            item.ReduceItemOwnership(1);
            item.amount -= 1;
            if (item.amount <= 0) { item.amount = 0; item.Remove(); }
            else item.MarkDirty();
            effectOnlineClocks[player.userID] = Time.realtimeSinceStartupAsDouble;
            player.metabolism.MarkConsumption();
            GameObjectRef consumeEffect = consumable.GetConsumeEffect();
            if (consumeEffect != null && consumeEffect.isValid)
                Effect.server.Run(consumeEffect.resourcePath, player, 0u, new Vector3(0f, player.IsDucked() ? 1f : 2f, 0f), Vector3.zero);
            if (!string.IsNullOrEmpty(consumable.eatGesture))
                player.SignalBroadcast(BaseEntity.Signal.Gesture, consumable.eatGesture);
            ApplyEffectVisuals(player);
            SendRealEnvironment(player);
            RefreshEffectAttire(player);
            player.SendNetworkUpdate();
            if (effectOpenPanels.Contains(player.userID)) ShowEffectPanel(player);
            Notice(player, "已服用" + EffectDisplayName(next) + "，持续 " + EffectTime(next.Remaining) + "（累计在线）。");
            return true;
        }

        // Also intercept direct native consume calls from other game paths. A
        // custom tea may NEVER fall through to its shared vanilla consumable.
        private static class EffectConsumePatch
        {
            public static bool Prefix(Item item, BasePlayer player)
            {
                ZaoPills host = effectHost;
                if (host == null || item == null || !host.IsCustom(item)) return true;
                if (host.IsRespawnItem(item)) { host.TryConsumeRespawn(item, player); return false; }
                JObject drug = host.drugs.Values.FirstOrDefault(row => S(row, "item_id") == host.ItemId(item));
                if (drug == null) return true;
                host.TryConsumeEffect(item, player, drug);
                return false;
            }
        }

        private static class EffectHealthPatch
        {
            public static void Postfix(BasePlayer __instance, ref float __result)
            {
                ZaoPills host = effectHost;
                if (host == null) return;
                if (ReferenceEquals(effectLoadingPlayer, __instance) && host.CanPreserveStartupHealth(__instance))
                    __result = Mathf.Max(__result, host.StoredMaxHealth(__instance));
                else if (host.effectPatchesReady)
                    __result = Mathf.Max(__result, host.ActiveMaxHealth(__instance));
            }
        }

        private static class EffectHealthNetworkPatch
        {
            public static void Postfix(BasePlayer __instance, BaseNetworkable.SaveInfo info)
            {
                ZaoPills host = effectHost;
                if (host == null || !host.effectPatchesReady || info.forDisk || info.msg?.baseCombat == null ||
                    host.ActiveMaxHealth(__instance) <= 0) return;
                // Native clients use this existing network field to display the
                // ceiling. Never persist an artificial native override on disk:
                // that would leave a permanent bonus if the plugin is unavailable.
                info.msg.baseCombat.maxHealthOverride = __instance.MaxHealth();
            }
        }

        private float ActiveMaxHealth(BasePlayer player)
        {
            if (!ready || effectPaused || player == null) return 0f;
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            return groups == null ? 0f : groups.Values.Where(active => active.Remaining > 0).Select(active => active.MaxHealth).DefaultIfEmpty(0f).Max();
        }

        private bool HasFreeBreathing(BasePlayer player)
        {
            if (!ready || effectPaused || player == null || !player.IsConnected || player.IsDead()) return false;
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            return groups != null && groups.Values.Any(active => active.Remaining > 0 && active.FreeBreathing);
        }

        private static class EffectAirPatch
        {
            public static bool Prefix(BasePlayer __instance, ref float __result)
            {
                ZaoPills host = effectHost;
                if (host == null || !host.effectPatchesReady || !host.HasFreeBreathing(__instance)) return true;
                __result = 1f;
                return false;
            }
        }

        private void EffectIncomingDamage(BaseCombatEntity entity, HitInfo info)
        {
            BasePlayer player = entity as BasePlayer;
            if (effectPatchesReady && info?.damageTypes != null && HasFreeBreathing(player))
                info.damageTypes.Scale(Rust.DamageType.Drowned, 0f);
        }

        private ActiveDrug ActiveVision(BasePlayer player)
        {
            if (!ready || effectPaused || player == null || !player.IsConnected || player.IsDead()) return null;
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            return groups?.Values.FirstOrDefault(active => active.Remaining > 0 && !string.IsNullOrEmpty(active.VisionMode));
        }

        private static class EffectEnvironmentPatch
        {
            public static void Postfix(BaseNetworkable.SaveInfo info)
            {
                ZaoPills host = effectHost;
                if (host == null || !host.effectPatchesReady || info.forDisk || info.forConnection == null ||
                    info.msg?.environment == null) return;
                ActiveDrug vision = host.ActiveVision(info.forConnection.player as BasePlayer);
                if (vision == null || !host.EffectRendererAvailable(vision)) return;
                // Only the per-recipient time field changes. Current climate and
                // weather systems remain untouched; no global networking override.
                info.msg.environment.dateTime = DateTime.FromBinary(info.msg.environment.dateTime).Date.AddHours(12).ToBinary();
            }
        }

        private static class EffectEnvironmentCachePatch
        {
            public static void Postfix(BaseNetworkable __instance, Network.Connection connection, ref bool __result)
            {
                ZaoPills host = effectHost;
                if (host == null || !host.effectPatchesReady || !(__instance is EnvSync) || connection == null) return;
                ActiveDrug active = host.ActiveVision(connection.player as BasePlayer);
                if (active != null && host.EffectRendererAvailable(active)) __result = false;
                // Only custom recipients bypass the shared cache. Their noon
                // snapshot can never become another player's cached environment.
            }
        }

        private void MaskPhysicalNvg(BasePlayer player, ProtoBuf.ItemContainer container)
        {
            if (!effectPatchesReady || ActiveVision(player) == null || container?.contents == null) return;
            ItemDefinition nvg = ItemManager.FindItemDefinition("nightvisiongoggles");
            if (nvg == null) return;
            foreach (ProtoBuf.Item item in container.contents)
                if (item.itemid == nvg.itemid) item.flags &= ~(int)Item.Flag.IsOn;
            // Network-only mask. The real item's last toggle state, condition,
            // capacity and stored ownership are never edited or restored from an
            // obsolete snapshot. Ending the drug sends CURRENT attire again.
        }

        private static class EffectInventorySnapshotPatch
        {
            public static void Postfix(PlayerInventory __instance, bool bForDisk, ProtoBuf.PlayerInventory __result)
            {
                if (bForDisk || __result == null) return;
                effectHost?.MaskPhysicalNvg(__instance.GetBaseEntity() as BasePlayer, __result.invWear);
            }
        }

        private static class EffectInventoryContextPatch
        {
            public static void Prefix(PlayerInventory.Type type, out bool __state)
            {
                __state = effectInventoryNetworkSave;
                effectInventoryNetworkSave = type == PlayerInventory.Type.Wear;
            }
            public static Exception Finalizer(Exception __exception, bool __state)
            {
                effectInventoryNetworkSave = __state;
                return __exception;
            }
        }

        private static class EffectAttireSnapshotPatch
        {
            public static void Postfix(ItemContainer __instance, ProtoBuf.ItemContainer __result)
            {
                if (!effectInventoryNetworkSave) return;
                effectHost?.MaskPhysicalNvg(__instance.GetOwnerPlayer(), __result);
            }
        }

        private void RefreshEffectAttire(BasePlayer player)
        {
            if (player?.inventory?.containerWear == null || !player.IsConnected) return;
            player.inventory.SendUpdatedInventoryInternal(PlayerInventory.Type.Wear,
                player.inventory.containerWear, PlayerInventory.NetworkInventoryMode.LocalPlayer);
        }

        private void TickEffects()
        {
            if (!ready || effectPaused || effectLoadingFailed) return;
            double now = Time.realtimeSinceStartupAsDouble;
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected) continue;
                AdvancePlayerEffects(player, now, true);
                if (!player.IsDead())
                {
                    AddEffectInventoryButton(player);
                    ApplyEffectVisuals(player);
                    if (effectOpenPanels.Contains(player.userID)) ShowEffectPanel(player);
                    string pending;
                    if (effectCancelRequests.TryGetValue(player.userID, out pending))
                    {
                        ActiveDrug current = PlayerEffects(player.userID)?.Values.FirstOrDefault(active => active.InstanceId == pending);
                        JObject profile = current == null ? null : EffectProfile(current);
                        if (profile != null && B(profile, "allow_cancel") && B(profile, "confirm_cancel"))
                            ShowEffectConfirmation(player, current, profile);
                        else
                        {
                            effectCancelRequests.Remove(player.userID);
                            CuiHelper.DestroyUi(player, EffectConfirmPanel);
                        }
                    }
                }
            }
        }

        private void AdvancePlayerEffects(BasePlayer player, double now, bool reminders)
        {
            if (!ready || effectPaused || player == null) return;
            double previous;
            if (!effectOnlineClocks.TryGetValue(player.userID, out previous))
            {
                effectOnlineClocks[player.userID] = now;
                return;
            }
            effectOnlineClocks[player.userID] = now;
            double elapsed = Math.Max(0, now - previous);
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            if (groups == null || elapsed == 0) return;
            effectDirtyPlayers.Add(player.userID);
            bool expired = false;
            bool reminderStateChanged = false;
            foreach (string group in groups.Keys.ToArray())
            {
                ActiveDrug active = groups[group];
                double before = active.Remaining;
                active.Remaining = Math.Max(0, before - elapsed);
                if (active.Remaining <= 0)
                {
                    groups.Remove(group);
                    expired = true;
                    if (reminders && player.IsConnected && !player.IsDead()) Notice(player, EffectDisplayName(active) + "药效已结束。");
                    continue;
                }
                if (group == "durability") AdvanceDurabilityRepair(player, active, elapsed);
                foreach (JObject reminder in Rows("buff_reminders").Where(row => S(row, "profile_id") == active.UiProfile))
                {
                    string reminderId = S(reminder, "reminder_id");
                    int threshold = I(reminder, "seconds_before_end");
                    EffectReminderDecision decision = DecideEffectReminder(active.RemindersSent.Contains(reminderId),
                        before, active.Remaining, threshold, player.IsConnected, !player.IsDead());
                    if (decision == EffectReminderDecision.Ignore) continue;
                    active.RemindersSent.Add(reminderId);
                    reminderStateChanged = true;
                    // No replay burst if a restored instance was already below a
                    // threshold. Saving or opening UI can be the first update to
                    // cross a threshold: they must deliver a live reminder too.
                    if (decision == EffectReminderDecision.Notify)
                        ShowEffectReminder(player, Msg(S(reminder, "message_key"), EffectTemplateValues(player, active)));
                }
            }
            if (groups.Count == 0) effectStore.Players.Remove(player.userID);
            if (expired)
            {
                effectCancelRequests.Remove(player.userID);
                ClampEffectHealth(player);
                ApplyEffectVisuals(player);
                SendRealEnvironment(player);
                RefreshEffectAttire(player);
                player.SendNetworkUpdate();
                WriteEffectState(player.userID);
                RefreshSleepBagOptions(player);
            }
            else if (reminderStateChanged) WriteEffectState(player.userID);
        }

        private enum EffectReminderDecision { Ignore, RecordSilently, Notify }

        private static EffectReminderDecision DecideEffectReminder(bool alreadyRecorded, double before,
            double remaining, int threshold, bool connected, bool alive)
        {
            if (alreadyRecorded || remaining > threshold) return EffectReminderDecision.Ignore;
            // This is independent of which operation settled the online clock.
            // An already-passed restored threshold is acknowledged without replay.
            return before > threshold && connected && alive
                ? EffectReminderDecision.Notify
                : EffectReminderDecision.RecordSilently;
        }

        private void ClampEffectHealth(BasePlayer player)
        {
            if (player == null || player.IsDead()) return;
            float ceiling = player.MaxHealth();
            if (player.health > ceiling) player.health = ceiling;
            player.metabolism?.SendChanges();
        }

        private float MaxHealthWithout(BasePlayer player, ActiveDrug removed)
        {
            // Evaluate the current native method (including tea and other patches)
            // while only this exact instance is temporarily absent, on server thread.
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            ActiveDrug current;
            if (groups == null || !groups.TryGetValue(removed.GroupId, out current) || current.InstanceId != removed.InstanceId)
                return player.MaxHealth();
            groups.Remove(removed.GroupId);
            try { return player.MaxHealth(); }
            finally { groups[removed.GroupId] = current; }
        }

        private Dictionary<string, string> EffectTemplateValues(BasePlayer player, ActiveDrug active)
        {
            float current = player?.health ?? 0f;
            float before = player?.MaxHealth() ?? 100f;
            float after = player == null ? 100f : MaxHealthWithout(player, active);
            return new Dictionary<string, string>
            {
                ["drug_name"] = EffectDisplayName(active),
                ["quality_name"] = EffectQuality(active.Quality),
                ["remaining_time"] = EffectTime(active.Remaining),
                ["remaining_seconds"] = Math.Ceiling(active.Remaining).ToString(CultureInfo.InvariantCulture),
                ["max_health_before"] = before.ToString("0.##", CultureInfo.InvariantCulture),
                ["max_health_after"] = after.ToString("0.##", CultureInfo.InvariantCulture),
                ["current_health"] = current.ToString("0.##", CultureInfo.InvariantCulture),
                ["health_after_cancel"] = Math.Min(current, after).ToString("0.##", CultureInfo.InvariantCulture)
            };
        }

        private static string EffectQuality(int quality)
        {
            switch (quality) { case 1: return "粗制"; case 2: return "标准"; case 3: return "精制"; case 4: return "至纯"; default: return "无品质"; }
        }

        private static string EffectTime(double seconds)
        {
            int total = Math.Max(0, (int)Math.Ceiling(seconds));
            if (total >= 3600) return (total / 3600) + "小时" + ((total % 3600) / 60) + "分";
            return (total / 60) + "分" + (total % 60) + "秒";
        }

        private void SendRealEnvironment(BasePlayer player)
        {
            if (effectEnvironment == null || effectEnvironment.IsDestroyed || player?.net?.connection == null || !player.IsConnected) return;
            // Save is per-recipient: if another active vision instance remains, the
            // patched snapshot still includes it. Ending the last restores real time.
            effectEnvironment.SendAsSnapshot(player.net.connection);
        }

        private void ApplyEffectVisuals(BasePlayer player)
        {
            if (player == null || !player.IsConnected) return;
            ActiveDrug vision = ActiveVision(player);
            bool green = vision != null && vision.VisionMode == "green_daylight" && EffectRendererAvailable(vision);
            if (!green)
            {
                if (effectVisionShown.Remove(player.userID)) CuiHelper.DestroyUi(player, EffectVisionPanel);
                return;
            }
            if (effectVisionShown.Contains(player.userID)) return;
            // A faint 12% HUD tint was almost indistinguishable from plain daylight.
            // Use the full-screen overlay canvas, a visible green veil and dark edges.
            // This is a custom visual cost, not the native NVG post-processing effect.
            // Record success only after AddUi: a rejected payload can retry next tick.
            if (CuiHelper.AddUi(player, BuildVisionFilterUi())) effectVisionShown.Add(player.userID);
        }

        private static CuiElementContainer BuildVisionFilterUi()
        {
            var ui = new CuiElementContainer();
            AddVisionFilterLayer(ui, "Overlay", EffectVisionPanel, "0 0", "1 1", "0.04 0.34 0.025 0.40");
            // Non-overlapping bands approximate a vignette without external textures,
            // client shaders or cursor/keyboard components. All graphics pass clicks.
            for (int band = 0; band < 6; band++)
            {
                float outer = band * 0.02f, inner = (band + 1) * 0.02f;
                string color = "0.005 0.035 0.005 " + (0.30f - band * 0.04f).ToString("0.00", CultureInfo.InvariantCulture);
                AddVisionFilterLayer(ui, EffectVisionPanel, EffectVisionPanel + ".edge." + band + ".bottom",
                    VisionAnchor(outer, outer), VisionAnchor(1f - outer, inner), color);
                AddVisionFilterLayer(ui, EffectVisionPanel, EffectVisionPanel + ".edge." + band + ".top",
                    VisionAnchor(outer, 1f - inner), VisionAnchor(1f - outer, 1f - outer), color);
                AddVisionFilterLayer(ui, EffectVisionPanel, EffectVisionPanel + ".edge." + band + ".left",
                    VisionAnchor(outer, inner), VisionAnchor(inner, 1f - inner), color);
                AddVisionFilterLayer(ui, EffectVisionPanel, EffectVisionPanel + ".edge." + band + ".right",
                    VisionAnchor(1f - inner, inner), VisionAnchor(1f - outer, 1f - inner), color);
            }
            return ui;
        }

        private static string VisionAnchor(float x, float y)
        {
            return x.ToString("0.##", CultureInfo.InvariantCulture) + " " + y.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static void AddVisionFilterLayer(CuiElementContainer ui, string parent, string name, string min, string max, string color)
        {
            ui.Add(new CuiPanel
            {
                Image = { Color = color, Sprite = "assets/content/ui/ui.background.tile.psd", BlocksRaycast = false },
                RectTransform = { AnchorMin = min, AnchorMax = max },
                CursorEnabled = false, KeyboardEnabled = false
            }, parent, name);
        }

        private void AddEffectInventoryButton(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsDead()) return;
            if (!effectButtonShown.Add(player.userID)) return;
            // Client Inventory parent supplies visibility/cursor. It disappears
            // with native inventory, without a fake server-side inventory-open flag.
            var ui = new CuiElementContainer();
            ui.Add(new CuiButton
            {
                Button = { Command = "zao.buff.open", Color = "0.20 0.31 0.22 0.95" },
                Text = { Text = "药效", FontSize = 14, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "255 -360", OffsetMax = "340 -326" }
            }, "Inventory", EffectInventoryButton);
            CuiHelper.AddUi(player, ui);
        }

        private JObject EffectProfile(ActiveDrug active)
        {
            return Rows("buff_ui_profiles").FirstOrDefault(row => S(row, "profile_id") == active.UiProfile);
        }

        private void ShowEffectPanel(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsDead()) return;
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            var ordered = (groups?.Values ?? Enumerable.Empty<ActiveDrug>()).OrderBy(active => active.Remaining).ToList();
            string signature = string.Join("|", ordered.Select(active => active.InstanceId));
            string oldSignature;
            if (effectRenderedRows.TryGetValue(player.userID, out oldSignature) && oldSignature == signature)
            {
                // Update just the labels. Recreating the ScrollView every tick
                // would reset its position and make lower rows impossible to read.
                var refresh = new CuiElementContainer();
                for (int index = 0; index < ordered.Count; index++)
                    refresh.Add(new CuiElement { Name = EffectPanel + "." + index + ".text", Update = true,
                        Components = { new CuiTextComponent { Text = EffectRowText(player, ordered[index]), FontSize = 13, Align = TextAnchor.MiddleLeft } } });
                if (refresh.Count > 0) CuiHelper.AddUi(player, refresh);
                return;
            }
            CuiHelper.DestroyUi(player, EffectPanel);
            effectRenderedRows[player.userID] = signature;
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel
            {
                Image = { Color = "0.09 0.11 0.10 0.98" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-290 -240", OffsetMax = "290 240" },
                CursorEnabled = false
            }, "Inventory", EffectPanel);
            ui.Add(new CuiLabel { Text = { Text = "化学极乐 · 当前药效", FontSize = 20, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.035 0.90", AnchorMax = "0.8 0.99" } }, EffectPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.close", Color = "0.3 0.15 0.15 1" },
                Text = { Text = "关闭", FontSize = 14, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.83 0.925", AnchorMax = "0.97 0.98" } }, EffectPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.book 0", Color = "0.2 0.3 0.23 1" },
                Text = { Text = "药品说明", FontSize = 14, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.63 0.925", AnchorMax = "0.81 0.98" } }, EffectPanel);
            const int rowHeight = 92;
            const int viewportHeight = 375;
            string scrollName = EffectPanel + ".scroll";
            int contentHeight = Math.Max(viewportHeight, ordered.Count * rowHeight);
            // Verified current Carbon.Common fields, with the native scroll
            // content parent convention documented by Oxide. Independent layout.
            ui.Add(new CuiElement { Name = scrollName, Parent = EffectPanel,
                Components =
                {
                    new CuiImageComponent { Color = "0.10 0.12 0.10 1" },
                    new CuiRectTransformComponent { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "15 -430", OffsetMax = "-15 -55" },
                    new CuiScrollViewComponent
                    {
                        Vertical = true, Horizontal = false,
                        MovementType = UnityEngine.UI.ScrollRect.MovementType.Clamped,
                        Elasticity = 0f, Inertia = true, DecelerationRate = 0.15f, ScrollSensitivity = 24f,
                        VerticalNormalizedPosition = 1f,
                        ContentTransform = new CuiRectTransform { AnchorMin = "0 1", AnchorMax = "1 1",
                            OffsetMin = "0 -" + contentHeight, OffsetMax = "-12 0", Pivot = "0.5 1" },
                        VerticalScrollbar = new CuiScrollbar { AutoHide = true, Size = 8,
                            HandleColor = "0.45 0.55 0.46 1", HighlightColor = "0.6 0.7 0.6 1", PressedColor = "0.3 0.4 0.3 1", TrackColor = "0.06 0.08 0.06 1" }
                    }
                } });
            if (ordered.Count == 0)
                ui.Add(new CuiLabel { Text = { Text = "当前没有药效。", FontSize = 18, Align = TextAnchor.MiddleCenter },
                    RectTransform = { AnchorMin = "0.1 0.3", AnchorMax = "0.9 0.8" } }, EffectPanel);
            for (int index = 0; index < ordered.Count; index++)
            {
                ActiveDrug active = ordered[index];
                JObject profile = EffectProfile(active);
                string rowName = EffectPanel + "." + index;
                ui.Add(new CuiPanel { Image = { Color = "0.16 0.19 0.16 1" },
                    RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 " + (-index * rowHeight - 84), OffsetMax = "0 " + (-index * rowHeight - 2) } }, scrollName, rowName);
                JObject itemDef;
                if (items.TryGetValue(active.ItemId, out itemDef))
                {
                    AddItemIcon(ui, rowName, itemDef, new CuiRectTransformComponent { AnchorMin = "0.02 0.2", AnchorMax = "0.14 0.9" });
                }
                ui.Add(new CuiLabel { Text = { Text = EffectRowText(player, active),
                    FontSize = 13, Align = TextAnchor.MiddleLeft }, RectTransform = { AnchorMin = "0.17 0.05", AnchorMax = "0.78 0.95" } }, rowName, rowName + ".text");
                if (profile != null && B(profile, "allow_cancel"))
                    ui.Add(new CuiButton { Button = { Command = "zao.buff.cancel " + active.InstanceId, Color = "0.45 0.20 0.18 1" },
                        Text = { Text = "结束（不退药）", FontSize = 12, Align = TextAnchor.MiddleCenter },
                        RectTransform = { AnchorMin = "0.80 0.3", AnchorMax = "0.98 0.75" } }, rowName);
            }
            ui.Add(new CuiLabel { Text = { Text = "离线暂停，普通死亡保留", FontSize = 12, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.20 0.025", AnchorMax = "0.80 0.09" } }, EffectPanel);
            CuiHelper.AddUi(player, ui);
        }

        private string EffectDisplayName(ActiveDrug active)
        {
            // Presentation follows current names; saved gameplay values/time stay intact.
            JObject definition;
            return active != null && !string.IsNullOrEmpty(active.ItemId) && items.TryGetValue(active.ItemId, out definition)
                ? S(definition, "display_name", active.DisplayName) : active?.DisplayName;
        }

        private string EffectRowText(BasePlayer player, ActiveDrug active)
        {
            JObject profile = EffectProfile(active);
            string summary = profile == null ? "" : Msg(S(profile, "summary_key"), EffectTemplateValues(player, active));
            if (active.GroupId == "night_vision" && active.VisionMode == "green_daylight") summary += "，绿色滤镜";
            if (active.GroupId == "life_boost") summary = "生命上限 " + player.MaxHealth().ToString("0.##", CultureInfo.InvariantCulture);
            if (active.GroupId == "durability")
                summary = "耐久减耗 " + (active.DurabilityReduction * 100f).ToString("0.#", CultureInfo.InvariantCulture) + "%" +
                    (active.DurabilityRepairFraction > 0 ? "；每5秒修复可恢复上限的 " + (active.DurabilityRepairFraction * 100f).ToString("0.#", CultureInfo.InvariantCulture) + "%" : "") + "\n仅指定手持装备；华子、猫爪除外";
            return EffectDisplayName(active) + "\n剩余 " + EffectTime(active.Remaining) + "\n" + summary;
        }

        [ConsoleCommand("zao.buff.open")]
        private void EffectOpenCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            effectOpenPanels.Add(player.userID);
            effectRenderedRows.Remove(player.userID);
            ShowEffectPanel(player);
        }

        [ConsoleCommand("zao.buff.close")]
        private void EffectCloseCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            effectOpenPanels.Remove(player.userID);
            effectRenderedRows.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            CuiHelper.DestroyUi(player, EffectPanel);
            CuiHelper.DestroyUi(player, EffectConfirmPanel);
        }

        [ConsoleCommand("zao.buff.cancel")]
        private void EffectCancelCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            string requested = arg.GetString(0);
            ActiveDrug active = PlayerEffects(player.userID)?.Values.FirstOrDefault(effect => effect.InstanceId == requested);
            if (active == null) return;
            JObject profile = EffectProfile(active);
            if (profile == null || !B(profile, "allow_cancel")) return;
            if (B(profile, "confirm_cancel"))
            {
                effectCancelRequests[player.userID] = requested;
                ShowEffectConfirmation(player, active, profile);
            }
            else EndEffect(player, active);
        }

        private void ShowEffectConfirmation(BasePlayer player, ActiveDrug active, JObject profile)
        {
            CuiHelper.DestroyUi(player, EffectConfirmPanel);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = "0.12 0.10 0.09 0.99" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-265 -110", OffsetMax = "265 110" }, CursorEnabled = false }, "Inventory", EffectConfirmPanel);
            Dictionary<string, string> values = EffectTemplateValues(player, active);
            ui.Add(new CuiLabel { Text = { Text = Msg(S(profile, "cancel_title_key"), values), FontSize = 20, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.04 0.75", AnchorMax = "0.96 0.96" } }, EffectConfirmPanel);
            ui.Add(new CuiLabel { Text = { Text = Msg(S(profile, "cancel_body_key"), values), FontSize = 15, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.06 0.25", AnchorMax = "0.94 0.76" } }, EffectConfirmPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.confirm " + active.InstanceId, Color = "0.45 0.16 0.13 1" },
                Text = { Text = "确认结束", FontSize = 15, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.15 0.06", AnchorMax = "0.45 0.22" } }, EffectConfirmPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.dismiss", Color = "0.2 0.32 0.24 1" },
                Text = { Text = "保留药效", FontSize = 15, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.55 0.06", AnchorMax = "0.85 0.22" } }, EffectConfirmPanel);
            CuiHelper.AddUi(player, ui);
        }

        [ConsoleCommand("zao.buff.dismiss")]
        private void EffectDismissCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player == null) return;
            effectCancelRequests.Remove(player.userID);
            CuiHelper.DestroyUi(player, EffectConfirmPanel);
        }

        [ConsoleCommand("zao.buff.confirm")]
        private void EffectConfirmCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            string requested = arg.GetString(0), pending;
            if (!effectCancelRequests.TryGetValue(player.userID, out pending) || pending != requested) return;
            AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
            ActiveDrug active = PlayerEffects(player.userID)?.Values.FirstOrDefault(effect => effect.InstanceId == requested);
            JObject profile = active == null ? null : EffectProfile(active);
            if (profile == null || !B(profile, "allow_cancel") || !B(profile, "confirm_cancel")) return;
            EndEffect(player, active);
        }

        private void EndEffect(BasePlayer player, ActiveDrug active)
        {
            Dictionary<string, ActiveDrug> groups = PlayerEffects(player.userID);
            ActiveDrug current;
            if (groups == null || !groups.TryGetValue(active.GroupId, out current) || current.InstanceId != active.InstanceId) return;
            groups.Remove(active.GroupId);
            effectDirtyPlayers.Add(player.userID);
            if (!WriteEffectState(player.userID))
            {
                groups[active.GroupId] = current;
                Notice(player, "未能结束药效，请稍后再试。");
                return;
            }
            if (groups.Count == 0) effectStore.Players.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            CuiHelper.DestroyUi(player, EffectConfirmPanel);
            ClampEffectHealth(player);
            ApplyEffectVisuals(player);
            SendRealEnvironment(player);
            RefreshEffectAttire(player);
            player.SendNetworkUpdate();
            if (effectOpenPanels.Contains(player.userID)) ShowEffectPanel(player);
        }

        [ConsoleCommand("zao.buff.book")]
        private void EffectBookCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            effectOpenPanels.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            CuiHelper.DestroyUi(player, EffectConfirmPanel);
            effectRenderedRows.Remove(player.userID);
            ShowEffectBook(player, arg.GetInt(0));
        }

        private void ShowEffectBook(BasePlayer player, int requestedPage)
        {
            const int perPage = 2;
            List<JObject> variants = drugs.Values.OrderBy(row => S(row, "group_id"))
                .ThenBy(row => I(row, "strength_rank")).ThenBy(row => I(row, "quality_rank")).ToList();
            int maxPage = Math.Max(0, (variants.Count - 1) / perPage);
            int page = Math.Max(0, Math.Min(requestedPage, maxPage));
            CuiHelper.DestroyUi(player, EffectPanel);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = "0.09 0.11 0.10 0.98" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-325 -260", OffsetMax = "325 260" }, CursorEnabled = false }, "Inventory", EffectPanel);
            ui.Add(new CuiLabel { Text = { Text = "化学极乐 · 药品说明", FontSize = 20, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.03 0.90", AnchorMax = "0.43 0.99" } }, EffectPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.open", Color = "0.2 0.3 0.23 1" },
                Text = { Text = "当前药效", FontSize = 14, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0.65 0.925", AnchorMax = "0.82 0.98" } }, EffectPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.close", Color = "0.3 0.15 0.15 1" },
                Text = { Text = "关闭", FontSize = 14, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0.84 0.925", AnchorMax = "0.97 0.98" } }, EffectPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.lists equipment", Color = "0.2 0.3 0.23 1" },
                Text = { Text = "采集与装备", FontSize = 14, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0.44 0.925", AnchorMax = "0.63 0.98" } }, EffectPanel);
            for (int index = 0; index < Math.Min(perPage, variants.Count - page * perPage); index++)
            {
                JObject drug = variants[page * perPage + index], definition;
                if (!items.TryGetValue(S(drug, "item_id"), out definition)) continue;
                float top = 0.89f - index * 0.39f;
                string rowName = EffectPanel + ".book." + index;
                ui.Add(new CuiPanel { Image = { Color = "0.16 0.19 0.16 1" },
                    RectTransform = { AnchorMin = "0.025 " + (top - 0.375f).ToString(CultureInfo.InvariantCulture), AnchorMax = "0.975 " + top.ToString(CultureInfo.InvariantCulture) } }, EffectPanel, rowName);
                AddItemIcon(ui, rowName, definition, new CuiRectTransformComponent { AnchorMin = "0.015 0.68", AnchorMax = "0.10 0.95" });
                string name = S(definition, "display_name");
                string summary = DrugFacts(S(drug, "item_id"));
                ui.Add(new CuiLabel { Text = { Text = name,
                    FontSize = 15, Align = TextAnchor.MiddleLeft }, RectTransform = { AnchorMin = "0.12 0.67", AnchorMax = "0.98 0.97" } }, rowName);
                ui.Add(new CuiLabel { Text = { Text = summary + "\n" + Msg(S(definition, "description_key")),
                    FontSize = 13, Align = TextAnchor.UpperLeft }, RectTransform = { AnchorMin = "0.03 0.06", AnchorMax = "0.97 0.64" } }, rowName);
            }
            ui.Add(new CuiLabel { Text = { Text = (page + 1) + " / " + (maxPage + 1), FontSize = 12, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.20 0.015", AnchorMax = "0.80 0.085" } }, EffectPanel);
            ui.Add(new CuiLabel { Text = { Text = "离线暂停，普通死亡保留；同档刷新，更强替换，不叠加。", FontSize = 12, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.03 0.09", AnchorMax = "0.97 0.125" } }, EffectPanel);
            if (page > 0) ui.Add(new CuiButton { Button = { Command = "zao.buff.book " + (page - 1), Color = "0.25 0.3 0.25 1" },
                Text = { Text = "上一页", FontSize = 12, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0.03 0.025", AnchorMax = "0.18 0.08" } }, EffectPanel);
            if (page < maxPage) ui.Add(new CuiButton { Button = { Command = "zao.buff.book " + (page + 1), Color = "0.25 0.3 0.25 1" },
                Text = { Text = "下一页", FontSize = 12, Align = TextAnchor.MiddleCenter }, RectTransform = { AnchorMin = "0.82 0.025", AnchorMax = "0.97 0.08" } }, EffectPanel);
            CuiHelper.AddUi(player, ui);
        }

        [ConsoleCommand("zao.buff.lists")]
        private void EffectListsCommand(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (!ready || player == null || !player.IsConnected || player.IsDead()) return;
            effectOpenPanels.Remove(player.userID);
            effectCancelRequests.Remove(player.userID);
            effectRenderedRows.Remove(player.userID);
            CuiHelper.DestroyUi(player, EffectConfirmPanel);
            ShowEffectLists(player, arg.GetString(0, "equipment") == "targets");
        }

        private static string HarvestTargetName(string prefab)
        {
            if (prefab.Contains("scientist")) return prefab.Contains("heavy") ? "重装科学家（指定类型）" : "普通科学家（指定类型）";
            var names = new Dictionary<string, string> {
                ["chicken"] = "鸡", ["boar"] = "野猪", ["stag"] = "鹿", ["snake"] = "蛇", ["cow"] = "奶牛", ["bull"] = "公牛",
                ["sheep"] = "羊", ["rabbit"] = "兔", ["squirrel"] = "松鼠", ["frog"] = "青蛙", ["seaturtle"] = "海龟",
                ["wolf2"] = "狼", ["bear"] = "熊", ["polarbear"] = "北极熊", ["tiger"] = "虎", ["crocodile"] = "鳄鱼",
                ["panther"] = "豹", ["simpleshark"] = "鲨鱼", ["ridablehorse"] = "马", ["simplechicken"] = "鸡" };
            string key = prefab.Split('/').Last().Split('.')[0], name;
            return names.TryGetValue(key, out name) ? name : "其他目标（请联系管理员确认）";
        }

        private void ShowEffectLists(BasePlayer player, bool targets)
        {
            var lines = new List<string>();
            if (targets)
                foreach (JObject row in Rows("organ_targets").Where(r => B(r, "enabled")))
                    lines.Add(HarvestTargetName(S(row, "target_prefab")) + (B(row, "adult_only") ? "（仅成年）" : "") + " · " +
                        S(items[S(row, "heart_item_id")], "display_name") + " · " + I(row, "required_hits") + "次命中");
            else
                foreach (JObject row in Rows("durability_targets"))
                {
                    var definition = ItemManager.FindItemDefinition(S(row, "native_shortname"));
                    if (definition == null) continue;
                    lines.Add(definition.displayName.english + " · " + (B(row, "reduce_wear") ? "减耗" : "") +
                        (B(row, "allow_repair") ? " / 修复" : ""));
                }
            lines = lines.Distinct().OrderBy(line => line).ToList();
            if (lines.Count == 0) lines.Add(targets ? "当前没有开放的采集目标。" : "当前没有适用装备。");
            CuiHelper.DestroyUi(player, EffectPanel);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = "0.09 0.11 0.10 0.98" },
                RectTransform = { AnchorMin = "0.5 0.5", AnchorMax = "0.5 0.5", OffsetMin = "-325 -260", OffsetMax = "325 260" } }, "Inventory", EffectPanel);
            ui.Add(new CuiLabel { Text = { Text = targets ? "猫爪采集目标" : "502胶水适用装备", FontSize = 20, Align = TextAnchor.MiddleLeft },
                RectTransform = { AnchorMin = "0.03 0.90", AnchorMax = "0.53 0.99" } }, EffectPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.book 0", Color = "0.2 0.3 0.23 1" }, Text = { Text = "药品说明", FontSize = 14, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.65 0.925", AnchorMax = "0.82 0.98" } }, EffectPanel);
            ui.Add(new CuiButton { Button = { Command = "zao.buff.close", Color = "0.3 0.15 0.15 1" }, Text = { Text = "关闭", FontSize = 14, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.84 0.925", AnchorMax = "0.97 0.98" } }, EffectPanel);
            for (int n = 0; n < 2; n++)
                ui.Add(new CuiButton { Button = { Command = "zao.buff.lists " + (n == 0 ? "equipment" : "targets"), Color = "0.2 0.3 0.23 1" },
                    Text = { Text = n == 0 ? "胶水装备" : "猫爪目标", FontSize = 14, Align = TextAnchor.MiddleCenter },
                    RectTransform = { AnchorMin = (0.03f + n * 0.25f).ToString(CultureInfo.InvariantCulture) + " 0.82", AnchorMax = (0.26f + n * 0.25f).ToString(CultureInfo.InvariantCulture) + " 0.88" } }, EffectPanel);
            int height = Math.Max(355, lines.Count * 24);
            string scroll = EffectPanel + ".lists";
            ui.Add(new CuiElement { Name = scroll, Parent = EffectPanel, Components = {
                new CuiImageComponent { Color = "0.16 0.19 0.16 1" },
                new CuiRectTransformComponent { AnchorMin = "0.03 0.12", AnchorMax = "0.97 0.80" },
                new CuiScrollViewComponent { Vertical = true, Horizontal = false, Inertia = false, ScrollSensitivity = 24,
                    MovementType = UnityEngine.UI.ScrollRect.MovementType.Clamped,
                    ContentTransform = new CuiRectTransform { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "0 -" + height, OffsetMax = "-12 0", Pivot = "0.5 1" },
                    VerticalScrollbar = new CuiScrollbar { AutoHide = true, Size = 8, HandleColor = "0.45 0.55 0.46 1", TrackColor = "0.06 0.08 0.06 1" } } } });
            for (int index = 0; index < lines.Count; index++)
                ui.Add(new CuiLabel { Text = { Text = lines[index], FontSize = 14, Align = TextAnchor.MiddleLeft },
                    RectTransform = { AnchorMin = "0 1", AnchorMax = "1 1", OffsetMin = "8 " + (-24 * (index + 1)), OffsetMax = "-8 " + (-24 * index) } }, scroll);
            ui.Add(new CuiLabel { Text = { Text = targets ? "受 PVE 或财产保护的目标不能采集。" : "仅作用于当前手持装备；修复仅限至纯，不修0耐久或损失的耐久上限。", FontSize = 12, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.03 0.015", AnchorMax = "0.97 0.10" } }, EffectPanel);
            CuiHelper.AddUi(player, ui);
        }

        private void ShowEffectReminder(BasePlayer player, string message)
        {
            if (player == null || !player.IsConnected || string.IsNullOrEmpty(message)) return;
            CuiHelper.DestroyUi(player, EffectReminderPanel);
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = "0.09 0.12 0.11 0.94" },
                RectTransform = { AnchorMin = "0.25 0.85", AnchorMax = "0.75 0.91" }, CursorEnabled = false }, "Hud", EffectReminderPanel);
            ui.Add(new CuiLabel { Text = { Text = message, FontSize = 18, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.02 0.02", AnchorMax = "0.98 0.98" } }, EffectReminderPanel);
            CuiHelper.AddUi(player, ui);
            timer.Once(5f, () => { if (player != null && player.IsConnected) CuiHelper.DestroyUi(player, EffectReminderPanel); });
        }

        private void DestroyEffectUi(BasePlayer player)
        {
            if (player == null) return;
            effectRenderedRows.Remove(player.userID);
            CuiHelper.DestroyUi(player, EffectInventoryButton);
            CuiHelper.DestroyUi(player, EffectPanel);
            CuiHelper.DestroyUi(player, EffectConfirmPanel);
            CuiHelper.DestroyUi(player, EffectReminderPanel);
            CuiHelper.DestroyUi(player, EffectVisionPanel);
        }
