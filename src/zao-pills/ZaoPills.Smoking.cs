        // Independent multi-puff item path. Ordinary horseshoes and tea consumption are untouched.
        private const string SmokingStatePath = "ZaoPills/Smoking";
        private const string SmokingStatusPanel = "ZaoPills.Smoking.Status";
        private const string SmokingDizzyPanel = "ZaoPills.Smoking.Dizziness";
        private static ZaoPills smokingHost;
        private Harmony smokingHarmony;
        private Harmony smokingIdentityHarmony;
        private Timer smokingTimer;
        private RecordJournal smokingJournal;
        private readonly HashSet<ulong> smokingDirtyPlayers = new HashSet<ulong>();
        private bool smokingStorageFailed;
        private SmokingStore smokingStore = new SmokingStore();
        private readonly Dictionary<ulong, double> smokingClocks = new Dictionary<ulong, double>();
        private readonly HashSet<ulong> smokingDizzyShown = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> smokingUiKeys = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> smokingImmunePlayers = new HashSet<ulong>();
        private readonly HashSet<ulong> smokingTransactions = new HashSet<ulong>();
        private bool smokingReady, smokingLoadFailed;

        // BEGIN SMOKING MAP CONTEXT
        private bool smokingMapBound, smokingBindingMap;
        private long smokingBirth;
        private int smokingSeed, smokingSize, smokingGeneration;
        private string smokingWipe, smokingIdentity;
        private static string CurrentSmokingIdentity() => MapIdentity.Current(SaveRestore.SaveCreatedTime, unchecked((int)World.Seed), (int)World.Size, SaveRestore.WipeId);
        private bool SmokingWorldMatches() => smokingMapBound && smokingStore.WipeIdentity == smokingIdentity &&
            SaveRestore.SaveCreatedTime != default(DateTime) && SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks == smokingBirth &&
            unchecked((int)World.Seed) == smokingSeed && (int)World.Size == smokingSize && SaveRestore.WipeId == smokingWipe;
        private static bool SmokingRawWorldMatches(long birth, int seed, int size, string wipe) =>
            SaveRestore.SaveCreatedTime != default(DateTime) && SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks == birth &&
            unchecked((int)World.Seed) == seed && (int)World.Size == size && SaveRestore.WipeId == wipe;
        private bool SmokingContextMatches(int generation, string world, string epoch) => generation == smokingGeneration &&
            world == smokingIdentity && smokingStore.Epoch == epoch && SmokingWorldMatches();
        private bool smokingStarted, smokingStarting, smokingStopped, smokingIdentityRetryPending;
        private int smokingIdentityRetryGeneration;
        private double smokingIdentityDiagnosticAfter;
        private bool TryStartSmokingIdentity()
        {
            if (smokingStarted || smokingStarting || smokingStopped || smokingLoadFailed || smokingStorageFailed || !ReferenceEquals(smokingHost, this)) return false;
            if (SaveRestore.SaveCreatedTime == default(DateTime) || string.IsNullOrEmpty(SaveRestore.WipeId) || World.Size == 0)
            {
                if (!smokingIdentityRetryPending)
                {
                    smokingIdentityRetryPending = true; int generation = smokingIdentityRetryGeneration;
                    if (SmokingNow() >= smokingIdentityDiagnosticAfter) { PrintWarning("华子档身份尚未就绪，稍后重试初始化。"); smokingIdentityDiagnosticAfter = SmokingNow() + 30; }
                    timer.Once(5f, () =>
                    {
                        if (generation != smokingIdentityRetryGeneration || smokingStopped || !ReferenceEquals(smokingHost, this)) return;
                        smokingIdentityRetryPending = false; StartSmoking();
                    });
                }
                return false;
            }
            smokingIdentityRetryGeneration++; smokingIdentityRetryPending = false; smokingStarting = true; return true;
        }
        private void CancelSmokingIdentityRetry()
        { smokingStopped = true; smokingIdentityRetryGeneration++; smokingIdentityRetryPending = false; }
        private void BindSmokingMap()
        {
            smokingMapBound = false; smokingGeneration++;
            string current = CurrentSmokingIdentity();
            smokingBindingMap = true;
            try
            {
                if (MapIdentity.SameSave(smokingStore.WipeIdentity, current))
                {
                    if (smokingStore.WipeIdentity != current)
                    { smokingStore.WipeIdentity = current; WriteSmokingState(force: true); }
                }
                else
                {
                    bool strong = MapIdentity.SameSave(smokingStore.WipeIdentity, smokingStore.WipeIdentity);
                    if (!strong && (smokingStore.Players.Count != 0 || smokingDirtyPlayers.Count != 0 || smokingTransactions.Count != 0))
                        throw new InvalidOperationException("Unbound legacy smoking obligations retained for review");
                    if (!string.IsNullOrEmpty(smokingStore.WipeIdentity))
                        MapIdentity.Archive(System.IO.Path.Combine(Interface.Oxide.DataDirectory, SmokingStatePath + ".json"), smokingStore);
                    smokingStore = new SmokingStore { WipeIdentity = current, Epoch = smokingStore.Epoch, Sequence = smokingJournal?.Sequence ?? smokingStore.Sequence };
                    smokingClocks.Clear(); smokingDirtyPlayers.Clear(); smokingImmunePlayers.Clear();
                    WriteSmokingState(force: true);
                }
                smokingIdentity = current; smokingBirth = SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks;
                smokingSeed = unchecked((int)World.Seed); smokingSize = (int)World.Size; smokingWipe = SaveRestore.WipeId;
                smokingMapBound = true;
            }
            finally { smokingBindingMap = false; }
        }
        // END SMOKING MAP CONTEXT

        private sealed class SmokingStore
        {
            public string Epoch;
            public long Sequence;
            public int Version = 1;
            public string WipeIdentity;
            public Dictionary<ulong, SmokingClock> Players = new Dictionary<ulong, SmokingClock>();
        }
        private sealed class SmokingClock
        {
            public double Cooldown, Dizziness;
            public SmokingClock Copy() => new SmokingClock { Cooldown = Cooldown, Dizziness = Dizziness };
        }

        private JObject SmokingProfile(string id) => id == null ? null : Rows("smoking_profiles").FirstOrDefault(row => S(row, "item_id") == id);
        private JObject SmokingProfile(Item item) => IsCustom(item) ? SmokingProfile(ItemId(item)) : null;
        private bool IsSmokingItem(Item item) => SmokingProfile(item) != null;
        private int SmokingPuffsLeft(Item item, JObject profile)
        {
            float maximum = F(profile, "max_condition"); int puffs = I(profile, "puffs_per_item");
            if (item == null || !item.hasCondition || maximum <= 0 || puffs <= 0 || float.IsNaN(item.condition) || float.IsInfinity(item.condition) ||
                item.maxCondition != maximum) return 0;
            return Math.Max(0, Math.Min(puffs, (int)Math.Floor((double)item.condition * puffs / maximum)));
        }
        private float SmokingConditionForPuffs(int remaining, JObject profile)
        {
            float maximum = F(profile, "max_condition"); int puffs = I(profile, "puffs_per_item");
            if (remaining <= 0) return 0;
            float value = (float)((double)maximum * remaining / puffs);
            // Native condition is a float. Round upward by at most one representable value,
            // so floor(condition * puffs / max) retains exactly the intended charge count.
            // Repeated subtraction accumulates error for non-binary costs such as 100/3.
            if (Math.Floor((double)value * puffs / maximum) < remaining)
            {
                int bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
                value = BitConverter.ToSingle(BitConverter.GetBytes(bits + 1), 0);
            }
            return Math.Min(maximum, value);
        }
        private bool SmokingUnused(Item item, JObject profile) => item != null && profile != null && item.hasCondition &&
            item.condition == F(profile, "max_condition") && item.maxCondition == F(profile, "max_condition");
        private int SmokingStackLimit(Item item)
        {
            JObject profile = SmokingProfile(item);
            return profile == null ? StackLimit(ItemId(item)) : SmokingUnused(item, profile) ? StackLimit(ItemId(item)) : 1;
        }
        private bool SmokingCanStack(Item first, Item second)
        {
            JObject profile = SmokingProfile(first);
            return profile != null && first != second && first != null && second != null && first.IsValid() && second.IsValid() &&
                ItemId(first) == ItemId(second) && SmokingUnused(first, profile) && SmokingUnused(second, profile) && StackLimit(ItemId(first)) > 1;
        }
        private string SmokingDisplayName(Item item, JObject definition)
        {
            JObject profile = SmokingProfile(item);
            string name = S(definition, "display_name");
            return profile == null || SmokingUnused(item, profile) ? name : name + " [" + SmokingPuffsLeft(item, profile) + "/" + I(profile, "puffs_per_item") + "]";
        }
        // Call ONLY when creating a new formal item, never on transfer or normalization.
        private void InitializeSmokingItem(Item item)
        {
            JObject profile = SmokingProfile(item);
            if (profile == null) return;
            item.maxCondition = F(profile, "max_condition"); item.condition = item.maxCondition; item.MarkDirty();
        }
        private string SmokingFacts(string id)
        {
            JObject profile = SmokingProfile(id);
            return profile == null ? "" : "每口立即回血 " + F(profile, "heal_per_puff").ToString("0", CultureInfo.InvariantCulture) +
                "，每根 " + I(profile, "puffs_per_item") + " 口；右键抽一口，间隔 " + F(profile, "puff_interval_seconds").ToString("0.#", CultureInfo.InvariantCulture) +
                " 秒；眩晕 " + F(profile, "dizziness_seconds").ToString("0.#", CultureInfo.InvariantCulture) + " 秒，期间不能攻击。满血不消耗；不能修理或装备给动物。";
        }

        private void InitSmoking()
        {
            if (!Rows("smoking_profiles").Any()) return;
            smokingHost = this;
            try
            {
                // Identity protection stays installed even if saved state or attack setup fails.
                // A disabled healing module must not allow partial cigarettes to be repaired/refilled.
                smokingIdentityHarmony = new Harmony("kitty.zaopills.smoking.identity");
                smokingIdentityHarmony.Patch(AccessTools.Method(typeof(RepairBench), "RepairAnItem"), prefix: new HarmonyMethod(typeof(ZaoPills), nameof(SmokingRepairPrefix)));
                smokingIdentityHarmony.Patch(AccessTools.Method(typeof(Item), "DoRepair"), prefix: new HarmonyMethod(typeof(ZaoPills), nameof(SmokingDoRepairPrefix)));
                smokingIdentityHarmony.Patch(AccessTools.Method(typeof(Item), "SplitItem"), prefix: new HarmonyMethod(typeof(ZaoPills), nameof(SmokingSplitPrefix)),
                    postfix: new HarmonyMethod(typeof(ZaoPills), nameof(SmokingSplitPostfix)));
                smokingIdentityHarmony.Patch(AccessTools.Method(typeof(ItemContainer), "CanAcceptItem"), prefix: new HarmonyMethod(typeof(ZaoPills), nameof(SmokingAcceptPrefix)));
                string path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, SmokingStatePath + ".json");
                if (System.IO.File.Exists(path)) smokingStore = JsonConvert.DeserializeObject<SmokingStore>(System.IO.File.ReadAllText(path));
                ValidateSmokingStore();
                if (!string.IsNullOrEmpty(smokingStore.WipeIdentity)) OpenSmokingJournal();
            }
            catch (Exception ex) { smokingLoadFailed = true; PrintError("华子使用保持关闭，未覆盖原存档：" + ex.Message); }
        }
        private void StartSmoking()
        {
            if (smokingLoadFailed || smokingStorageFailed || !Rows("smoking_profiles").Any()) return;
            smokingHost = this;
            if (!TryStartSmokingIdentity()) return;
            try
            {
                BindSmokingMap();
                if (smokingJournal == null) OpenSmokingJournal();
                smokingHarmony = new Harmony("kitty.zaopills.smoking");
                // Patch all weapon dispatchers, but reject only the six verified attack RPC IDs.
                // Reload, ammo switching, aiming and unrelated RPCs continue normally.
                int dispatchers = 0;
                foreach (Type type in typeof(AttackEntity).Assembly.GetTypes().Where(type => typeof(AttackEntity).IsAssignableFrom(type)))
                {
                    MethodInfo method = type.GetMethod("OnRpcMessage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    if (method == null || method.ReturnType != typeof(bool)) continue;
                    smokingHarmony.Patch(method, prefix: new HarmonyMethod(typeof(ZaoPills), nameof(SmokingAttackRpcPrefix)));
                    dispatchers++;
                }
                if (dispatchers < 4) throw new InvalidOperationException("未找到足够的原生攻击入口");
                smokingReady = true;
                foreach (BasePlayer player in BasePlayer.activePlayerList) SmokingPlayerConnected(player);
                StartSmokingTimer(); smokingStarted = true;
            }
            catch (Exception ex)
            {
                smokingReady = false; smokingHarmony?.UnpatchAll("kitty.zaopills.smoking");
                PrintError("华子初始化失败，华子保持关闭，其他药品不受影响：" + ex.Message);
            }
            finally { smokingStarting = false; }
        }
        private void StartSmokingTimer()
        {
            smokingTimer?.Destroy();
            int generation = smokingGeneration;
            smokingTimer = timer.Every(0.25f, () => { if (generation == smokingGeneration && SmokingWorldMatches()) SmokingTick(); });
        }
        private void StopSmoking()
        {
            CancelSmokingIdentityRetry();
            smokingReady = false; smokingGeneration++; smokingTimer?.Destroy();
            try { SaveSmokingState(); if (!smokingStorageFailed && SmokingWorldMatches()) WriteSmokingState(force: true); }
            finally
            {
                smokingHarmony?.UnpatchAll("kitty.zaopills.smoking");
                smokingIdentityHarmony?.UnpatchAll("kitty.zaopills.smoking.identity");
                foreach (BasePlayer player in BasePlayer.activePlayerList) DestroySmokingUi(player);
                smokingClocks.Clear(); smokingTransactions.Clear(); smokingImmunePlayers.Clear(); smokingUiKeys.Clear(); smokingDizzyShown.Clear(); smokingMapBound = false; if (ReferenceEquals(smokingHost, this)) smokingHost = null;
            }
        }
        private static bool ValidSmokingClock(SmokingClock state) => state != null && state.Cooldown >= 0 && state.Dizziness >= 0 &&
            !double.IsNaN(state.Cooldown) && !double.IsInfinity(state.Cooldown) && !double.IsNaN(state.Dizziness) && !double.IsInfinity(state.Dizziness);
        private void ValidateSmokingStore()
        {
            Require(smokingStore != null && smokingStore.Version == 1 && smokingStore.Sequence >= 0 && smokingStore.Players != null &&
                (!string.IsNullOrEmpty(smokingStore.WipeIdentity) || smokingStore.Players.Count == 0 && string.IsNullOrEmpty(smokingStore.Epoch) && smokingStore.Sequence == 0), "华子计时存档结构无效");
            foreach (var pair in smokingStore.Players) Require(pair.Key != 0 && ValidSmokingClock(pair.Value), "华子计时存档数值无效");
        }
        private void WriteSmokingSnapshot(long sequence)
        { smokingStore.Sequence = sequence; WriteJsonAtomically(SmokingStatePath, smokingStore); }
        private void OpenSmokingJournal()
        {
            ValidateSmokingStore(); Require(!string.IsNullOrEmpty(smokingStore.WipeIdentity), "华子档身份未建立");
            bool removed = false;
            foreach (ulong id in smokingStore.Players.Where(pair => pair.Value.Cooldown <= 0 && pair.Value.Dizziness <= 0).Select(pair => pair.Key).ToArray())
            { smokingStore.Players.Remove(id); removed = true; }
            string path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, SmokingStatePath + ".journal");
            if (string.IsNullOrEmpty(smokingStore.Epoch))
            {
                Require(smokingStore.Sequence == 0 && (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length == 0), "华子日志缺少身份快照");
                smokingStore.Epoch = Guid.NewGuid().ToString("N"); WriteSmokingSnapshot(0); removed = false;
            }
            Require(Guid.TryParseExact(smokingStore.Epoch, "N", out _), "华子日志身份无效");
            smokingJournal = new RecordJournal(path, smokingStore.Epoch, smokingStore.Sequence, (key, value) =>
            {
                Require(ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out ulong player) && player != 0 && value != null, "华子日志玩家身份无效");
                if (value.Type == JTokenType.Null) { smokingStore.Players.Remove(player); return; }
                var clock = value.Type == JTokenType.Object ? value.ToObject<SmokingClock>() : null;
                Require(ValidSmokingClock(clock), "华子日志计时无效");
                if (clock.Cooldown <= 0 && clock.Dizziness <= 0) smokingStore.Players.Remove(player); else smokingStore.Players[player] = clock;
            });
            ValidateSmokingStore(); smokingJournal.Checkpoint(WriteSmokingSnapshot, removed);
        }
        private void WriteSmokingState(ulong playerId = 0, bool force = false)
        {
            if (smokingLoadFailed || smokingStorageFailed || !smokingBindingMap && !SmokingWorldMatches()) throw new InvalidOperationException("华子计时存储已关闭或档身份变化");
            if (playerId == 0 && smokingJournal == null && string.IsNullOrEmpty(smokingStore.WipeIdentity) && smokingStore.Players.Count == 0) return;
            if (playerId == 0 && !force && smokingJournal != null && smokingDirtyPlayers.Count == 0 && smokingJournal.Bytes < 4L * 1024 * 1024) return;
            if (playerId != 0 && !smokingStore.Players.ContainsKey(playerId) && !smokingDirtyPlayers.Contains(playerId)) return;
            try
            {
                if (smokingJournal == null) OpenSmokingJournal();
                if (playerId == 0)
                {
                    if (force) { smokingJournal.Checkpoint(WriteSmokingSnapshot, true); smokingDirtyPlayers.Clear(); }
                    else
                    {
                        var actors = new List<ulong>(32);
                        var batch = new Dictionary<string, object>();
                        while (smokingDirtyPlayers.Count > 0)
                        {
                            actors.Clear(); batch.Clear();
                            foreach (ulong id in smokingDirtyPlayers)
                            {
                                smokingStore.Players.TryGetValue(id, out var current);
                                Require(current == null || ValidSmokingClock(current), "华子当前计时无效");
                                bool empty = current == null || current.Cooldown <= 0 && current.Dizziness <= 0;
                                actors.Add(id); batch.Add(id.ToString(CultureInfo.InvariantCulture), empty ? null : current);
                                if (actors.Count == 32) break;
                            }
                            smokingJournal.Append(batch);
                            foreach (ulong id in actors) smokingDirtyPlayers.Remove(id);
                        }
                        if (smokingJournal.Bytes >= 4L * 1024 * 1024) smokingJournal.Checkpoint(WriteSmokingSnapshot);
                    }
                }
                else
                {
                    smokingStore.Players.TryGetValue(playerId, out var clock);
                    Require(playerId != 0 && (clock == null || ValidSmokingClock(clock)), "华子当前计时无效");
                    bool empty = clock == null || clock.Cooldown <= 0 && clock.Dizziness <= 0;
                    smokingJournal.Append(playerId.ToString(CultureInfo.InvariantCulture), empty ? null : clock);
                    if (empty) { smokingStore.Players.Remove(playerId); smokingClocks.Remove(playerId); }
                    smokingDirtyPlayers.Remove(playerId);
                }
            }
            catch { smokingStorageFailed = true; smokingReady = false; throw; }
        }
        private static double SmokingNow() => UnityEngine.Time.realtimeSinceStartupAsDouble;
        private SmokingClock AdvanceSmokingPlayer(ulong playerId)
        {
            SmokingClock state; double prior;
            if (!SmokingWorldMatches()) return null;
            if (!smokingStore.Players.TryGetValue(playerId, out state)) return null;
            if (smokingClocks.TryGetValue(playerId, out prior))
            {
                double now = SmokingNow(), elapsed = Math.Max(0, now - prior);
                double cooldown = state.Cooldown, dizziness = state.Dizziness;
                state.Cooldown = Math.Max(0, state.Cooldown - elapsed); state.Dizziness = Math.Max(0, state.Dizziness - elapsed);
                if (state.Cooldown != cooldown || state.Dizziness != dizziness) smokingDirtyPlayers.Add(playerId);
                smokingClocks[playerId] = now;
            }
            return state;
        }
        private void SaveSmokingState()
        {
            if (smokingLoadFailed || smokingStorageFailed || !SmokingWorldMatches() || !Rows("smoking_profiles").Any()) return;
            foreach (ulong playerId in smokingClocks.Keys.ToArray()) AdvanceSmokingPlayer(playerId);
            foreach (ulong playerId in smokingDirtyPlayers.ToArray())
                if (smokingStore.Players.TryGetValue(playerId, out var clock) && clock.Cooldown <= 0 && clock.Dizziness <= 0)
                { smokingStore.Players.Remove(playerId); smokingClocks.Remove(playerId); }
            try { WriteSmokingState(); }
            catch (Exception ex) { smokingReady = false; PrintError("华子计时保存失败，使用保持关闭：" + ex.Message); }
        }
        private void ResetSmokingState()
        {
            if (smokingLoadFailed || smokingStorageFailed || !Rows("smoking_profiles").Any()) return;
            try { BindSmokingMap(); if (smokingReady) StartSmokingTimer(); }
            catch (Exception ex) { smokingReady = false; PrintError("华子换档保持关闭，原记录未覆盖：" + ex.Message); }
            foreach (BasePlayer player in BasePlayer.activePlayerList) DestroySmokingUi(player);
        }
        private void SmokingPlayerConnected(BasePlayer player)
        {
            if (player == null || !smokingReady || !SmokingWorldMatches()) return;
            smokingClocks[player.userID] = SmokingNow(); DestroySmokingUi(player, true); RenderSmokingUi(player);
        }
        private void SmokingProtectionPaused()
        {
            foreach (ulong playerId in smokingClocks.Keys.ToArray()) AdvanceSmokingPlayer(playerId);
            smokingClocks.Clear();
            foreach (BasePlayer player in BasePlayer.activePlayerList) DestroySmokingUi(player);
            try { SaveSmokingState(); } catch (Exception ex) { smokingReady = false; PrintError("华子暂停计时保存失败，华子保持关闭：" + ex.Message); }
        }
        private void SmokingPlayerDisconnected(BasePlayer player)
        {
            if (player == null || !SmokingWorldMatches()) return;
            AdvanceSmokingPlayer(player.userID); smokingClocks.Remove(player.userID); DestroySmokingUi(player);
            if (smokingLoadFailed || smokingStorageFailed || !Rows("smoking_profiles").Any()) return;
            try { WriteSmokingState(player.userID); } catch (Exception ex) { smokingReady = false; PrintError("华子计时保存失败，使用保持关闭：" + ex.Message); }
        }
        // Death preserves the remaining online clock, it does not refresh it or heal on respawn.
        private void SmokingPlayerDied(BasePlayer player) { if (player != null && SmokingWorldMatches()) { AdvanceSmokingPlayer(player.userID); DestroySmokingUi(player); } }
        private bool SmokingAttackBlocked(BasePlayer player) => ready && smokingReady && SmokingWorldMatches() && player != null && (AdvanceSmokingPlayer(player.userID)?.Dizziness ?? 0) > 0;
        private double SmokingDizzinessRemaining(BasePlayer player) => player == null ? 0 : AdvanceSmokingPlayer(player.userID)?.Dizziness ?? 0;

        // Explicit future immunity integration. This removes only dizziness, never puff cooldown.
        // No immunity drug, timer or arbitrary immunity acquisition is introduced here.
        [HookMethod("ZaoPills_SetSmokingImmunity")]
        private bool SmokingSetImmunity(BasePlayer player, bool immune)
        {
            if (player == null || !smokingReady || !SmokingWorldMatches()) return false;
            if (immune)
            {
                bool existed = smokingImmunePlayers.Contains(player.userID);
                smokingImmunePlayers.Add(player.userID);
                if (SmokingClearDizziness(player)) return true;
                if (!existed) smokingImmunePlayers.Remove(player.userID);
                return false;
            }
            smokingImmunePlayers.Remove(player.userID);
            return true;
        }
        private bool SmokingClearDizziness(BasePlayer player)
        {
            if (player == null || !smokingReady || !SmokingWorldMatches()) return false;
            SmokingClock state = AdvanceSmokingPlayer(player.userID);
            if (state == null) return true;
            double before = state.Dizziness; state.Dizziness = 0;
            try { WriteSmokingState(player.userID); }
            catch (Exception ex) { state.Dizziness = before; PrintError("眩晕状态保存失败：" + ex.Message); return false; }
            RenderSmokingUi(player); return true;
        }

        private static bool SmokingRepairPrefix(Item itemToRepair) => smokingHost?.IsSmokingItem(itemToRepair) != true;
        private static bool SmokingDoRepairPrefix(Item __instance) => smokingHost?.IsSmokingItem(__instance) != true;
        private sealed class SmokingSplitSnapshot { public float Maximum, Condition; }
        private static bool SmokingSplitPrefix(Item __instance, ref Item __result, out SmokingSplitSnapshot __state)
        {
            __state = null;
            if (smokingHost?.IsSmokingItem(__instance) != true) return true;
            if (!smokingHost.SmokingUnused(__instance, smokingHost.SmokingProfile(__instance))) { __result = null; return false; }
            __state = new SmokingSplitSnapshot { Maximum = __instance.maxCondition, Condition = __instance.condition }; return true;
        }
        private static void SmokingSplitPostfix(Item __result, SmokingSplitSnapshot __state)
        {
            if (__result == null || __state == null) return;
            __result.maxCondition = __state.Maximum; __result.condition = __state.Condition; __result.MarkDirty();
        }
        private static bool SmokingAcceptPrefix(ItemContainer __instance, Item item, ref ItemContainer.CanAcceptResult __result)
        {
            if (smokingHost?.IsSmokingItem(item) != true || !(__instance.entityOwner is RidableHorse || __instance.entityOwner is BaseAnimalNPC)) return true;
            __result = ItemContainer.CanAcceptResult.CannotAccept; return false;
        }
        private static bool SmokingIsAttackRpc(uint rpc) => rpc == 3168282921u || rpc == 4088326849u || rpc == 2215098782u ||
            rpc == 1974840882u || rpc == 1513023343u || rpc == 3749570935u;
        private static bool SmokingAttackRpcPrefix(BasePlayer player, uint rpc, ref bool __result)
        {
            if (!SmokingIsAttackRpc(rpc) || smokingHost?.SmokingAttackBlocked(player) != true) return true;
            __result = true; return false;
        }
        private object SmokingItemAction(Item item, string action, BasePlayer player)
        {
            if (!IsSmokingItem(item)) return null;
            return action == "drop" ? null : (object)false;
        }
        private void OnPlayerInput(BasePlayer player, InputState input)
        {
            if (player == null || input == null || !smokingReady) return;
            bool pressed = input.WasJustPressed(BUTTON.FIRE_SECONDARY);
            if (pressed && IsSmokingItem(player.GetActiveItem())) TrySmokingPuff(player, player.GetActiveItem());
            if (SmokingAttackBlocked(player))
            { input.SwallowButton(BUTTON.FIRE_PRIMARY); input.SwallowButton(BUTTON.FIRE_SECONDARY); input.SwallowButton(BUTTON.FIRE_THIRD); }
        }

        private bool SmokingPrepareOne(BasePlayer player, Item original, out Item remainder)
        {
            remainder = null;
            if (original.amount == 1) return true;
            if (!SmokingUnused(original, SmokingProfile(original))) return false;
            int generation = smokingGeneration; string world = smokingIdentity, epoch = smokingStore.Epoch;
            long birth = smokingBirth; int seed = smokingSeed, size = smokingSize; string wipe = smokingWipe;
            int originalAmount = original.amount; var originalUid = original.uid; var originalParent = original.parent;
            foreach (ItemContainer container in new[] { player.inventory.containerBelt, player.inventory.containerMain })
            {
                if (!SmokingContextMatches(generation, world, epoch)) return false;
                if (container == null) continue;
                for (int slot = 0; slot < container.capacity; slot++)
                {
                    if (!SmokingContextMatches(generation, world, epoch)) return false;
                    if (container.GetSlot(slot) != null) continue;
                    int remainingAmount = originalAmount - 1;
                    Item split = original.SplitItem(remainingAmount);
                    if (split == null) return false;
                    var splitUid = split.uid;
                    if (!SmokingContextMatches(generation, world, epoch))
                    { RestoreSmokingSplit(original, split, originalUid, splitUid, originalAmount, originalParent, birth, seed, size, wipe); return false; }
                    InitializeSmokingItem(split);
                    if (!SmokingContextMatches(generation, world, epoch))
                    { RestoreSmokingSplit(original, split, originalUid, splitUid, originalAmount, originalParent, birth, seed, size, wipe); return false; }
                    bool moved = split.MoveToContainer(container, slot, allowStack: false, allowSwap: false);
                    if (!SmokingContextMatches(generation, world, epoch))
                    {
                        // A successful handoff is already visible to native inventory.
                        // Otherwise finish only the exact detached split in the same raw world.
                        if (split.parent == null) RestoreSmokingSplit(original, split, originalUid, splitUid, originalAmount, originalParent, birth, seed, size, wipe);
                        return false;
                    }
                    if (moved) { remainder = split; return true; }
                    RestoreSmokingSplit(original, split, originalUid, splitUid, originalAmount, originalParent, birth, seed, size, wipe);
                }
            }
            return false;
        }
        private void RestoreSmokingSplit(Item original, Item remainder, object originalUid, object remainderUid, int originalAmount,
            ItemContainer originalParent, long birth, int seed, int size, string wipe, ItemContainer expectedRemainderParent = null)
        {
            if (!SmokingRawWorldMatches(birth, seed, size, wipe) || original == null || remainder == null || !original.IsValid() || !remainder.IsValid() ||
                !original.uid.Equals(originalUid) || !remainder.uid.Equals(remainderUid) || original.parent != originalParent ||
                !ReferenceEquals(remainder.parent, expectedRemainderParent) || remainder.GetWorldEntity() != null) return;
            int amount = remainder.amount;
            if (amount <= 0 || original.amount != originalAmount - amount) return;
            // Complete the exact native split rollback even if a same-world reload
            // cancelled the old gameplay context during Remove. Never heal or write here.
            try { remainder.Remove(); }
            finally
            {
                if (SmokingRawWorldMatches(birth, seed, size, wipe) && original.IsValid() && !remainder.IsValid() &&
                    original.uid.Equals(originalUid) && original.parent == originalParent && original.amount == originalAmount - amount)
                { original.amount += amount; original.MarkDirty(); }
            }
        }
        private void SmokingUndoSplit(Item original, Item remainder, ItemContainer expectedRemainderParent)
        {
            if (remainder == null) return;
            RestoreSmokingSplit(original, remainder, original.uid, remainder.uid, original.amount + remainder.amount, original.parent,
                smokingBirth, smokingSeed, smokingSize, smokingWipe, expectedRemainderParent);
        }
        private bool TrySmokingPuff(BasePlayer player, Item original)
        {
            if (!ready || !smokingReady || !SmokingWorldMatches() || player == null || original == null || !original.IsValid() || player.inventory == null ||
                !player.IsConnected || player.IsDead() || player.IsSleeping() || player.IsWounded() || player.IsRestrained || !player.CanInteract() ||
                player.GetActiveItem() != original || original.parent != player.inventory.containerBelt || !smokingTransactions.Add(player.userID)) return false;
            int generation = smokingGeneration; string world = smokingIdentity, epoch = smokingStore.Epoch;
            try
            {
                JObject profile = SmokingProfile(original);
                if (profile == null || SmokingPuffsLeft(original, profile) <= 0 || player.health >= player.MaxHealth()) return false;
                SmokingClock previous = AdvanceSmokingPlayer(player.userID);
                if (previous != null && previous.Cooldown > 0) return false;
                if (float.IsNaN(player.health) || float.IsInfinity(player.health)) return false;
                float maximumHealth = player.MaxHealth();
                if (maximumHealth <= 0 || float.IsNaN(maximumHealth) || float.IsInfinity(maximumHealth)) return false;
                float nextHealth = Math.Min(maximumHealth, player.health + F(profile, "heal_per_puff"));
                if (nextHealth <= player.health) return false;
                Item remainder;
                if (!SmokingPrepareOne(player, original, out remainder)) { player.ChatMessage("抽华子需要一个空格放置剩余整根华子；本次未消耗。"); return false; }
                if (!SmokingContextMatches(generation, world, epoch)) return false;
                ItemContainer remainderParent = remainder?.parent;
                Item consumed = original; // Preserve active UID and belt slot, so further clicks use this same cigarette.
                SmokingClock before = previous?.Copy();
                var next = new SmokingClock { Cooldown = F(profile, "puff_interval_seconds"), Dizziness = smokingImmunePlayers.Contains(player.userID) ? 0 : F(profile, "dizziness_seconds") };
                // Make the visible penalty available before committing any resource or health change.
                if (next.Dizziness > 0 && !ShowSmokingDizziness(player)) { if (SmokingContextMatches(generation, world, epoch)) SmokingUndoSplit(original, remainder, remainderParent); return false; }
                if (!SmokingContextMatches(generation, world, epoch)) return false;
                smokingStore.Players[player.userID] = next; smokingClocks[player.userID] = SmokingNow();
                try { WriteSmokingState(player.userID); }
                catch (Exception ex)
                {
                    if (SmokingContextMatches(generation, world, epoch))
                    { if (before == null) smokingStore.Players.Remove(player.userID); else smokingStore.Players[player.userID] = before; SmokingUndoSplit(original, remainder, remainderParent); }
                    DestroySmokingUi(player); smokingReady = false;
                    PrintError("华子计时写入失败，本次未治疗或消耗，华子保持关闭：" + ex.Message); return false;
                }
                if (!SmokingContextMatches(generation, world, epoch)) return false;
                int remainingPuffs = SmokingPuffsLeft(consumed, profile) - 1;
                consumed.condition = SmokingConditionForPuffs(remainingPuffs, profile);
                // Native Heal also changes bleeding in some server versions. Change health only.
                player.health = nextHealth; player.SendNetworkUpdateImmediate();
                if (!SmokingContextMatches(generation, world, epoch)) return false;
                if (SmokingPuffsLeft(consumed, profile) == 0) consumed.Remove();
                else { OnItemAddedToContainer(consumed.parent, consumed); if (!SmokingContextMatches(generation, world, epoch)) return false; consumed.MarkDirty(); }
                if (!SmokingContextMatches(generation, world, epoch)) return false;
                RenderSmokingUi(player);
                return true;
            }
            finally { smokingTransactions.Remove(player.userID); }
        }

        private void SmokingTick()
        {
            if (!ready || !SmokingWorldMatches()) return;
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected) continue;
                SmokingClock state = AdvanceSmokingPlayer(player.userID); RenderSmokingUi(player, state, true);
            }
        }
        private bool ShowSmokingDizziness(BasePlayer player)
        {
            if (smokingDizzyShown.Contains(player.userID)) return true;
            var ui = new CuiElementContainer();
            ui.Add(new CuiPanel { Image = { Color = "0.23 0.17 0.07 0.38", Sprite = "assets/content/ui/ui.background.tile.psd", BlocksRaycast = false },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }, CursorEnabled = false, KeyboardEnabled = false }, "Overlay", SmokingDizzyPanel);
            // Noticeable static tint and dark edges; no claim of native blur, smoking model or animation.
            ui.Add(new CuiPanel { Image = { Color = "0.05 0.025 0.01 0.5", BlocksRaycast = false }, RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0.12" } }, SmokingDizzyPanel);
            ui.Add(new CuiPanel { Image = { Color = "0.05 0.025 0.01 0.5", BlocksRaycast = false }, RectTransform = { AnchorMin = "0 0.88", AnchorMax = "1 1" } }, SmokingDizzyPanel);
            bool shown = CuiHelper.AddUi(player, ui);
            if (shown) smokingDizzyShown.Add(player.userID);
            return shown;
        }
        private void RenderSmokingUi(BasePlayer player, SmokingClock settled = null, bool alreadyAdvanced = false)
        {
            if (!ready || !smokingReady || !SmokingWorldMatches() || player == null || !player.IsConnected || player.IsDead() || player.IsSleeping()) { DestroySmokingUi(player); return; }
            SmokingClock state = alreadyAdvanced ? settled : AdvanceSmokingPlayer(player.userID);
            Item active = player.GetActiveItem(); JObject profile = SmokingProfile(active);
            if (profile == null && (state == null || state.Cooldown <= 0 && state.Dizziness <= 0)) { DestroySmokingUi(player); return; }
            string text = profile == null ? "" : S(items[ItemId(active)], "display_name") + " · 剩余 " + SmokingPuffsLeft(active, profile) + "/" + I(profile, "puffs_per_item") + " 口 · 右键抽一口";
            int cooldown = (int)Math.Ceiling(state?.Cooldown ?? 0), dizzy = (int)Math.Ceiling(state?.Dizziness ?? 0);
            if (cooldown > 0) text += (text.Length > 0 ? "\n" : "") + "再次使用：" + cooldown + " 秒";
            if (dizzy > 0) text += " · 眩晕，不能攻击：" + dizzy + " 秒";
            string key = text + ":" + (dizzy > 0); string prior;
            if (smokingUiKeys.TryGetValue(player.userID, out prior) && prior == key) return;
            if (dizzy <= 0) { if (smokingDizzyShown.Remove(player.userID)) CuiHelper.DestroyUi(player, SmokingDizzyPanel); }
            else if (prior == null && !ShowSmokingDizziness(player)) return;
            if (smokingUiKeys.Remove(player.userID)) CuiHelper.DestroyUi(player, SmokingStatusPanel);
            if (text.Length > 0)
            {
                var ui = new CuiElementContainer();
                ui.Add(new CuiPanel { Image = { Color = "0.08 0.07 0.04 0.85", BlocksRaycast = false },
                    RectTransform = { AnchorMin = "0.32 0.19", AnchorMax = "0.68 0.25" }, CursorEnabled = false, KeyboardEnabled = false }, "Overlay", SmokingStatusPanel);
                ui.Add(new CuiLabel { Text = { Text = text, Align = TextAnchor.MiddleCenter, FontSize = 14, Color = "1 0.94 0.75 1" },
                    RectTransform = { AnchorMin = "0.01 0", AnchorMax = "0.99 1" } }, SmokingStatusPanel);
                if (!CuiHelper.AddUi(player, ui)) return;
            }
            smokingUiKeys[player.userID] = key;
        }
        private void DestroySmokingUi(BasePlayer player, bool force = false)
        {
            if (player == null) return;
            bool status = smokingUiKeys.Remove(player.userID), dizzy = smokingDizzyShown.Remove(player.userID);
            if (force || status) CuiHelper.DestroyUi(player, SmokingStatusPanel);
            if (force || dizzy) CuiHelper.DestroyUi(player, SmokingDizzyPanel);
        }
