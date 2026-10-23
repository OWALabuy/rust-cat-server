        // Independent one-shot medicine. Exact-item escrow precedes native death,
        // so RestoreUponDeath cannot restore the consumed pill from its snapshot.
        private const string RespawnStatePath = "ZaoPills/Respawn";
        private const string SodiumId = "sodium_nitrite";
        private const string GlassId = "broken_glass";
        private const string RespawnRefundHandoff = "kitty.zaopills.respawn-refunds";
        private const string RespawnRefundReview = "kitty.zaopills.respawn-refunds-review";
        private static ZaoPills respawnHost;
        private Harmony respawnHarmony;
        private Timer respawnRetryTimer;
        private bool respawnStarted, respawnLoadFailed, respawnStorageFailed;
        private bool RespawnReady => respawnStarted && effectPatchesReady && !respawnLoadFailed && !respawnStorageFailed;
        private RecordJournal respawnJournal;
        private RespawnStore respawnStore = new RespawnStore();
        private readonly Dictionary<ulong, Item> respawnEscrow = new Dictionary<ulong, Item>();
        // One node per live detached refund; terminal history never enters the retry queue.
        private readonly LinkedList<ulong> respawnRefunds = new LinkedList<ulong>();
        private readonly Dictionary<ulong, LinkedListNode<ulong>> respawnRefundNodes = new Dictionary<ulong, LinkedListNode<ulong>>();
        private const int RespawnRefundBatch = 16;
        private const double RespawnRefundSliceMs = 2;
        private readonly Dictionary<ulong, HitInfo> respawnDeaths = new Dictionary<ulong, HitInfo>();
        private readonly HashSet<ulong> respawnTransactions = new HashSet<ulong>();
        private sealed class RespawnStore
        {
            public string Epoch;
            public long Sequence;
            [JsonProperty(Required = Required.Always)] public int Version = 2;
            [JsonProperty(Required = Required.Always)] public string Wipe;
            [JsonProperty(Required = Required.Always)] public Dictionary<ulong, RespawnReceipt> Players = new Dictionary<ulong, RespawnReceipt>();
        }
        private sealed class RespawnReceipt
        {
            [JsonProperty(Required = Required.Always)] public string State;
            [JsonProperty(Required = Required.Always)] public string ItemUid;
            [JsonProperty(Required = Required.Always)] public string LifeId;
            // Optional in JSON only to migrate version-1 sodium receipts safely.
            public string ItemId;
            public float? SavedHealth, SavedCalories, SavedHydration;
        }
        private JObject RespawnProfile(string id) => id == null ? null : Rows("respawn_profiles").FirstOrDefault(r => S(r, "item_id") == id);
        private bool IsRespawnItem(Item item) => IsCustom(item) && RespawnProfile(ItemId(item)) != null;
        private static void ValidateRespawnReceipt(ulong player, RespawnReceipt r)
        {
            ulong uid;
            Require(player != 0 && r != null && !string.IsNullOrEmpty(r.LifeId) &&
                ulong.TryParse(r.ItemUid, NumberStyles.None, CultureInfo.InvariantCulture, out uid) && uid != 0 &&
                (r.State == "charged" || r.State == "dead" || r.State == "refunding" || r.State == "done" || r.State == "review" || r.State == "restoring"), "重生药回执无效");
            Require(r.ItemId == SodiumId || r.ItemId == GlassId, "重生药物品身份无效");
            if (r.ItemId == GlassId)
                Require(ValidRespawnValue(r.SavedHealth) && r.SavedHealth.Value > 0 &&
                    ValidRespawnValue(r.SavedCalories) && ValidRespawnValue(r.SavedHydration), "碎玻璃保存状态无效");
            else Require(!r.SavedHealth.HasValue && !r.SavedCalories.HasValue && !r.SavedHydration.HasValue, "亚硝酸钠不能附带保状态数据");
        }
        private static void ValidateRespawnStore(RespawnStore store)
        {
            Require(store != null && store.Version == 2 && store.Players != null && store.Sequence >= 0 &&
                (!string.IsNullOrEmpty(store.Wipe) || store.Players.Count == 0 && string.IsNullOrEmpty(store.Epoch) && store.Sequence == 0), "重生药状态版本或字典无效");
            foreach (var pair in store.Players) ValidateRespawnReceipt(pair.Key, pair.Value);
        }
        private static bool ValidRespawnValue(float? value) => value.HasValue && value.Value >= 0 && !float.IsNaN(value.Value) && !float.IsInfinity(value.Value);
        private static void UpgradeRespawnStore(RespawnStore store)
        {
            if (store?.Version != 1 || store.Players == null) return;
            foreach (var receipt in store.Players.Values)
            {
                Require(receipt != null && receipt.ItemId == null && !receipt.SavedHealth.HasValue &&
                    !receipt.SavedCalories.HasValue && !receipt.SavedHydration.HasValue, "旧版回执混入未知药物或状态");
                receipt.ItemId = SodiumId;
            }
            store.Version = 2;
        }
        private void InitRespawn()
        {
            respawnHost = this;
            try
            {
                string path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, RespawnStatePath + ".json");
                if (System.IO.File.Exists(path)) respawnStore = JsonConvert.DeserializeObject<RespawnStore>(System.IO.File.ReadAllText(path));
                UpgradeRespawnStore(respawnStore); ValidateRespawnStore(respawnStore);
                if (!string.IsNullOrEmpty(respawnStore.Wipe)) OpenRespawnJournal();
            }
            catch (Exception ex) { respawnLoadFailed = true; PrintError("重生药状态读取失败，保留文件并关闭服用：" + ex.Message); }
        }
        private void WriteRespawnSnapshot(long sequence)
        { respawnStore.Sequence = sequence; WriteJsonAtomically(RespawnStatePath, respawnStore); }
        private void OpenRespawnJournal()
        {
            ValidateRespawnStore(respawnStore);
            Require(!string.IsNullOrEmpty(respawnStore.Wipe), "重生药档身份未建立");
            string path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, RespawnStatePath + ".journal");
            if (string.IsNullOrEmpty(respawnStore.Epoch))
            {
                Require(respawnStore.Sequence == 0 && (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length == 0), "重生药日志缺少身份快照");
                respawnStore.Epoch = Guid.NewGuid().ToString("N"); WriteRespawnSnapshot(0);
            }
            Require(Guid.TryParseExact(respawnStore.Epoch, "N", out _), "重生药日志身份无效");
            respawnJournal = new RecordJournal(path, respawnStore.Epoch, respawnStore.Sequence, (key, value) =>
            {
                Require(ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out ulong player) && player != 0 && value != null && value.Type == JTokenType.Object, "重生药日志玩家身份无效");
                var receipt = value.ToObject<RespawnReceipt>(); ValidateRespawnReceipt(player, receipt); respawnStore.Players[player] = receipt;
            });
            ValidateRespawnStore(respawnStore); respawnJournal.Checkpoint(WriteRespawnSnapshot);
        }
        private bool WriteRespawnState(ulong playerId = 0, bool force = false)
        {
            if (respawnLoadFailed || respawnStorageFailed) return false;
            if (playerId == 0 && respawnJournal == null && string.IsNullOrEmpty(respawnStore.Wipe) && respawnStore.Players.Count == 0) return true;
            try
            {
                if (respawnJournal == null) OpenRespawnJournal();
                if (playerId == 0) { if (force || respawnJournal.Bytes >= 4L * 1024 * 1024) respawnJournal.Checkpoint(WriteRespawnSnapshot, force); }
                else
                {
                    Require(respawnStore.Players.TryGetValue(playerId, out var receipt), "重生药当前回执缺失");
                    ValidateRespawnReceipt(playerId, receipt);
                    respawnJournal.Append(playerId.ToString(CultureInfo.InvariantCulture), receipt);
                }
                return true;
            }
            catch (Exception ex) { respawnStorageFailed = true; PrintError("重生药保存失败，暂停新增消费和补给：" + ex.Message); return false; }
        }
        private void StartRespawn()
        {
            if (respawnLoadFailed) return;
            if (!PrepareRespawnWipe()) return;
            if (respawnStorageFailed || respawnJournal == null && !WriteRespawnState(force: true)) return;
            try
            {
                respawnHarmony = new Harmony("kitty.zaopills.respawn");
                respawnHarmony.Patch(AccessTools.Method(typeof(BasePlayer), nameof(BasePlayer.Die), new[] { typeof(HitInfo) }),
                    prefix: new HarmonyMethod(typeof(ZaoPills), nameof(RespawnDeathPre)),
                    finalizer: new HarmonyMethod(typeof(ZaoPills), nameof(RespawnDeathFinal)));
                respawnStarted = true;
                StartRespawnShutdown();
                RecoverRespawnState();
                respawnRetryTimer = timer.Every(5f, RetryRespawnRefunds);
            }
            catch (Exception ex)
            {
                respawnStarted = false; respawnHarmony?.UnpatchAll("kitty.zaopills.respawn");
                PrintError("重生药死亡接口不可用，服用关闭：" + ex.Message);
            }
        }
        private void RecoverRespawnState()
        {
            RestoreRespawnRefundHandoff();
            var wanted = new HashSet<string>(respawnStore.Players.Values.Where(r => r.State == "charged" || r.State == "refunding" || r.State == "dead").Select(r => r.ItemUid));
            var worldItems = wanted.Count == 0 ? new Dictionary<string, List<Item>>() : ItemManager.GetAllItems().Where(i => i != null && wanted.Contains(i.uid.ToString()))
                .GroupBy(i => i.uid.ToString()).ToDictionary(g => g.Key, g => g.ToList());
            RestoreRespawnShutdown(worldItems);
            if (respawnLoadFailed || respawnStorageFailed || !ReferenceEquals(respawnHost, this) || !respawnStarted) return;
            // Retain duplicate UID evidence; a positive world object cannot be replaced by a detached carrier.
            var found = worldItems.Where(pair => pair.Value.Count == 1).ToDictionary(pair => pair.Key, pair => pair.Value[0]);
            foreach (var item in respawnEscrow.Values)
                if (item != null && !item.IsRemoved() && wanted.Contains(item.uid.ToString()))
                {
                    string uid = item.uid.ToString();
                    if (worldItems.TryGetValue(uid, out var entries) && !entries.Any(existing => ReferenceEquals(existing, item))) entries.Add(item);
                    else found[uid] = item;
                }
            bool changed = false;
            foreach (var pair in respawnStore.Players)
            {
                var r = pair.Value; if (r.State == "done" || r.State == "review") continue; string before = r.State; Item item;
                if (worldItems.TryGetValue(r.ItemUid, out var duplicates) && duplicates.Count > 1)
                { r.State = "review"; changed |= before != r.State; continue; }
                bool exact = found.TryGetValue(r.ItemUid, out item) && Matches(item, r.ItemId) && item.amount == 1;
                if (r.State == "charged" || r.State == "refunding")
                {
                    if (exact && (item.parent != null || item.GetWorldEntity() != null))
                    {
                        var owner = item.GetOwnerPlayer();
                        r.State = item.GetWorldEntity() == null && owner?.userID == pair.Key &&
                            (ReferenceEquals(item.parent, owner.inventory.containerMain) || ReferenceEquals(item.parent, owner.inventory.containerBelt)) ? "done" : "review";
                    }
                    else if (r.State == "refunding" && exact) respawnEscrow[pair.Key] = item;
                    else { r.State = "review"; PrintWarning("重生药扣药/退款回执需人工核对，不重建物品：" + pair.Key); }
                }
                else if (r.State == "restoring") r.State = "review";
                else if (r.State == "dead")
                {
                    // A saved item unexpectedly outside escrow is not proof of payment.
                    if (exact && (item.parent != null || item.GetWorldEntity() != null)) r.State = "review";
                    else
                    {
                        if (exact) item.Remove();
                        var player = BasePlayer.FindByID(pair.Key) ?? BasePlayer.FindSleeping(pair.Key);
                        // Already alive or another life: never refill on reconnect or a later death.
                        if (player != null && (!player.IsDead() || player.respawnId != r.LifeId)) r.State = "done";
                    }
                }
                if (before != r.State) changed = true;
            }
            foreach (ulong id in respawnEscrow.Keys) TrackRespawnRefund(id);
            if (changed) WriteRespawnState(force: true);
        }
        private object RespawnItemAction(Item item, string action, BasePlayer player)
        {
            if (!IsRespawnItem(item) || action != "consume") return null;
            TryConsumeRespawn(item, player);
            return false;
        }
        private bool TryConsumeRespawn(Item item, BasePlayer player)
        {
            if (!ready || !RespawnReady || !IsRespawnItem(item) || item.amount < 1 ||
                player == null || !player.IsConnected || player.IsDead() || player.IsSleeping() || player.IsWounded() || player.IsRestrained ||
                !player.CanInteract() || item.GetOwnerPlayer() != player || string.IsNullOrEmpty(player.respawnId)) return false;
            var consumable = item.info.GetComponent<ItemModConsume>();
            string medicine = ItemId(item);
            float? health = null, calories = null, hydration = null;
            if (medicine == GlassId)
            {
                health = player.health; calories = player.metabolism?.calories.value; hydration = player.metabolism?.hydration.value;
                if (!ValidRespawnValue(health) || health.Value <= 0 || !ValidRespawnValue(calories) || !ValidRespawnValue(hydration)) return false;
            }
            if (consumable == null || !consumable.CanDoAction(item, player) || !respawnTransactions.Add(player.userID)) return false;
            Item paid = null; ItemContainer origin = item.parent; int position = item.position;
            RespawnReceipt receipt = null;
            try
            {
                RespawnReceipt previous;
                if (respawnStore.Players.TryGetValue(player.userID, out previous) && previous.State != "done")
                { Notice(player, "当前不能再次服用重生药，药品未消耗；请完成复活，仍无法使用时联系管理员。"); return false; }
                // Keep the exact last item, or allocate one formal tea before decreasing a stack.
                if (item.amount == 1) { paid = item; paid.RemoveFromContainer(); }
                else
                {
                    paid = CreateCustom(medicine, 1);
                    if (paid == null) return false;
                    item.ReduceItemOwnership(1); item.amount--; item.MarkDirty();
                }
                receipt = new RespawnReceipt { State = "charged", ItemUid = paid.uid.ToString(), LifeId = player.respawnId,
                    ItemId = medicine, SavedHealth = health, SavedCalories = calories, SavedHydration = hydration };
                respawnStore.Players[player.userID] = receipt; respawnEscrow[player.userID] = paid;
                if (!WriteRespawnState(player.userID))
                {
                    receipt.State = "refunding";
                    RefundRespawnItem(player, origin, position, true);
                    Notice(player, "服用未能完成，未触发死亡；药品已退回或待退，请联系管理员。"); return false;
                }
                HitInfo death = new HitInfo(player, player, Rust.DamageType.Suicide, 1f);
                respawnDeaths[player.userID] = death;
                Notice(player, S(cfg["messages"], S(RespawnProfile(medicine), "use_message_key")));
                // Direct native Die bypasses the command's cooldown, not death hooks or activity failure.
                try { player.Die(death); }
                catch (Exception ex) { PrintWarning("重生药死亡调用异常，按实际死亡结果结算：" + ex.Message); }
                finally { respawnDeaths.Remove(player.userID); }
                if (player.IsDead())
                {
                    if (receipt.State == "dead") return true; // Native finalizer confirmed exact death and payment.
                    receipt.State = "review"; WriteRespawnState(player.userID);
                    Notice(player, "死亡结果待核对，请联系管理员，勿重复服药。"); return false;
                }
                receipt.State = "refunding";
                bool savedRefund = WriteRespawnState(player.userID);
                RefundRespawnItem(player, origin, position, !savedRefund);
                Notice(player, "死亡被阻止，重生药退回；背包满时保留待退。"); return false;
            }
            catch (Exception ex)
            {
                PrintError("重生药服用事务异常，保留实际物品待核对：" + ex.Message);
                if (paid != null && !player.IsDead())
                {
                    if (receipt == null) receipt = new RespawnReceipt { ItemUid = paid.uid.ToString(), LifeId = player.respawnId,
                        ItemId = medicine, SavedHealth = health, SavedCalories = calories, SavedHydration = hydration };
                    receipt.State = "refunding"; respawnStore.Players[player.userID] = receipt; respawnEscrow[player.userID] = paid;
                    bool saved = WriteRespawnState(player.userID); RefundRespawnItem(player, origin, position, !saved);
                }
                return false;
            }
            finally { respawnDeaths.Remove(player.userID); respawnTransactions.Remove(player.userID); }
        }
        private static void RespawnDeathPre(BasePlayer __instance, out bool __state) { __state = __instance.IsDead(); }
        private static Exception RespawnDeathFinal(BasePlayer __instance, HitInfo info, bool __state, Exception __exception)
        {
            var p = respawnHost;
            if (p == null || __state || !__instance.IsDead()) return __exception;
            try { p.RespawnDeathCompleted(__instance, info); }
            catch (Exception ex) { p.PrintError("重生药实际死亡结算失败，原生死亡不受影响：" + ex.Message); }
            return __exception;
        }
        private void RespawnDeathCompleted(BasePlayer player, HitInfo info)
        {
            RespawnReceipt receipt; HitInfo expected; Item paid;
            if (!respawnStore.Players.TryGetValue(player.userID, out receipt) || receipt.State == "done" || receipt.State == "review") return;
            bool exact = receipt.State == "charged" && player.respawnId == receipt.LifeId &&
                respawnDeaths.TryGetValue(player.userID, out expected) && ReferenceEquals(expected, info) &&
                respawnEscrow.TryGetValue(player.userID, out paid) && paid.uid.ToString() == receipt.ItemUid &&
                paid.parent == null && paid.GetWorldEntity() == null && paid.amount == 1 && Matches(paid, receipt.ItemId);
            receipt.State = exact ? "dead" : receipt.State == "refunding" ? "refunding" : "done";
            if (!WriteRespawnState(player.userID) || !exact) return;
            respawnEscrow[player.userID].ReduceItemOwnership(1);
            respawnEscrow[player.userID].Remove(); respawnEscrow.Remove(player.userID);
        }
        // Future experience plugin must query synchronously for the confirmed death's exact HitInfo.
        // Do not use this to bypass death, respawn, event failure or other player's penalties.
        private bool IsZaoDrugDeathExperienceExempt(BasePlayer player, HitInfo info)
        {
            HitInfo expected; RespawnReceipt receipt;
            return respawnStarted && !respawnStorageFailed && player != null && player.IsDead() && info != null &&
                respawnDeaths.TryGetValue(player.userID, out expected) && ReferenceEquals(expected, info) &&
                respawnStore.Players.TryGetValue(player.userID, out receipt) && receipt.ItemId == SodiumId &&
                receipt.State == "charged" && receipt.LifeId == player.respawnId;
        }
        private void RespawnPlayerRespawned(BasePlayer player)
        {
            RespawnReceipt receipt;
            if (!respawnStarted || respawnStorageFailed || player == null || player.IsDead() ||
                !respawnStore.Players.TryGetValue(player.userID, out receipt) || receipt.State != "dead") return;
            if (string.IsNullOrEmpty(player.respawnId) || player.respawnId == receipt.LifeId) return;
            if (receipt.ItemId == GlassId)
            {
                // Settle time spent on the death screen before consulting the current ceiling.
                AdvancePlayerEffects(player, Time.realtimeSinceStartupAsDouble, false);
                if (!ValidRespawnValue(player.MaxHealth()) || player.MaxHealth() <= 0) return;
            }
            // Commit once before granting. A crash between the journal and metabolism is auditable,
            // but is never replayed onto a later life or converted into a free item.
            receipt.State = "done";
            if (!WriteRespawnState(player.userID)) { receipt.State = "dead"; return; }
            if (receipt.ItemId == GlassId)
            {
                player.health = Math.Min(receipt.SavedHealth.Value, player.MaxHealth());
                player.metabolism.calories.value = Math.Min(receipt.SavedCalories.Value, player.metabolism.calories.max);
                player.metabolism.hydration.value = Math.Min(receipt.SavedHydration.Value, player.metabolism.hydration.max);
            }
            else
            {
                player.metabolism.calories.value = player.metabolism.calories.max;
                player.metabolism.hydration.value = player.metabolism.hydration.max;
            }
            player.metabolism.MarkNeedsFullSnapshot();
            player.SendNetworkUpdate();
            Notice(player, S(cfg["messages"], S(RespawnProfile(receipt.ItemId), "respawn_message_key")));
        }
        private static bool SameRespawnHandoff(object[] first, object[] second)
        {
            return ReferenceEquals(first, second) || first != null && second != null && first.Length == 7 && second.Length == 7 &&
                ReferenceEquals(first[6], second[6]) && Equals(first[0], second[0]) && Equals(first[1], second[1]) &&
                Equals(first[2], second[2]) && Equals(first[3], second[3]) && Equals(first[4], second[4]) && Equals(first[5], second[5]);
        }
        private void ReviewRespawnHandoff(object[] row, string reason)
        {
            // Keep original objects and metadata available for an administrator; never auto-pay review rows.
            var retained = AppDomain.CurrentDomain.GetData(RespawnRefundReview) as object[][] ?? new object[0][];
            if (!retained.Any(entry => entry != null && entry.Length == 2 && SameRespawnHandoff(entry[0] as object[], row)))
            {
                var next = new List<object[]>(retained) { new object[] { row, reason } };
                AppDomain.CurrentDomain.SetData(RespawnRefundReview, next.ToArray());
                PrintWarning("重生药交接需人工核对，请在进程重启前处理保留物品：" + reason +
                    "; owner=" + (row != null && row.Length > 2 ? row[2] : null) + "; uid=" + (row != null && row.Length > 3 ? row[3] : null));
            }
        }
        private bool ValidRespawnHandoff(object[] row, out ulong owner, out Item item)
        {
            owner = 0; item = null;
            if (row == null || row.Length != 7 || !(row[2] is ulong) || !(row[6] is Item)) return false;
            owner = (ulong)row[2]; item = (Item)row[6];
            if (respawnLoadFailed || respawnStorageFailed || respawnStore.Wipe != CurrentWipe || !Equals(row[0], CurrentWipe) ||
                string.IsNullOrEmpty(respawnStore.Epoch) || !Equals(row[1], respawnStore.Epoch) ||
                !respawnStore.Players.TryGetValue(owner, out var receipt) || receipt.State != "refunding" ||
                !Equals(row[3], receipt.ItemUid) || !Equals(row[4], receipt.LifeId) || !Equals(row[5], receipt.ItemId) ||
                item.IsRemoved() || item.parent != null || item.GetWorldEntity() != null || item.amount != 1 ||
                item.uid.ToString() != receipt.ItemUid || !Matches(item, receipt.ItemId)) return false;
            return !respawnEscrow.TryGetValue(owner, out var existing) || ReferenceEquals(existing, item);
        }
        private void RestoreRespawnRefundHandoff()
        {
            // An unreadable ledger cannot authorize transfer; leave the carrier intact for a later load.
            if (respawnLoadFailed || respawnStorageFailed) return;
            var retained = AppDomain.CurrentDomain.GetData(RespawnRefundHandoff) as object[][];
            if (retained == null) return;
            foreach (var row in retained)
            {
                if (ValidRespawnHandoff(row, out var owner, out var item)) respawnEscrow[owner] = item;
                else ReviewRespawnHandoff(row, "档身份、回执或物品不一致");
            }
            // Accepted objects now have an instance owner; rejected ones have the review carrier.
            AppDomain.CurrentDomain.SetData(RespawnRefundHandoff, null);
        }
        private void RetainRespawnRefundHandoff()
        {
            var retained = new List<object[]>(AppDomain.CurrentDomain.GetData(RespawnRefundHandoff) as object[][] ?? new object[0][]);
            var byItem = new Dictionary<Item, List<object[]>>();
            foreach (var row in retained)
                if (row != null && row.Length == 7 && row[6] is Item held)
                {
                    if (!byItem.TryGetValue(held, out var rows)) byItem[held] = rows = new List<object[]>();
                    rows.Add(row);
                }
            foreach (var pair in respawnEscrow)
            {
                Item item = pair.Value;
                if (item == null || item.IsRemoved() || item.parent != null || item.GetWorldEntity() != null) continue;
                respawnStore.Players.TryGetValue(pair.Key, out var receipt);
                var row = new object[] { respawnStore.Wipe, respawnStore.Epoch, pair.Key, receipt?.ItemUid,
                    receipt?.LifeId, receipt?.ItemId, item };
                // Even after a write failure, retain the real object. The next instance must still
                // match it against the durable refunding receipt before it may retry delivery.
                if (receipt?.State == "refunding" && respawnStore.Wipe == CurrentWipe && item.amount == 1 &&
                    item.uid.ToString() == receipt.ItemUid && Matches(item, receipt.ItemId))
                {
                    if (!byItem.TryGetValue(item, out var rows)) byItem[item] = rows = new List<object[]>();
                    if (!rows.Any(existing => SameRespawnHandoff(existing, row))) { retained.Add(row); rows.Add(row); }
                }
                else ReviewRespawnHandoff(row, "卸载时物品不属于可自动退款的当前回执");
            }
            AppDomain.CurrentDomain.SetData(RespawnRefundHandoff, retained.Count == 0 ? null : retained.ToArray());
        }
        private void TrackRespawnRefund(ulong id)
        {
            bool pending = respawnEscrow.ContainsKey(id) && respawnStore.Players.TryGetValue(id, out var receipt) && receipt.State == "refunding";
            if (pending)
            {
                if (!respawnRefundNodes.ContainsKey(id)) respawnRefundNodes[id] = respawnRefunds.AddLast(id);
            }
            else if (respawnRefundNodes.TryGetValue(id, out var node))
            { respawnRefunds.Remove(node); respawnRefundNodes.Remove(id); }
        }
        private void RefundRespawnItem(BasePlayer player, ItemContainer origin, int position, bool failedWrite)
        {
            if (player == null || respawnStorageFailed && !failedWrite) return;
            TrackRespawnRefund(player.userID);
            Item paid; RespawnReceipt receipt;
            if (player.IsDead() || !respawnEscrow.TryGetValue(player.userID, out paid) ||
                !respawnStore.Players.TryGetValue(player.userID, out receipt) || receipt.State != "refunding") return;
            if (paid.parent != null || paid.GetWorldEntity() != null) { receipt.State = "done"; respawnEscrow.Remove(player.userID); TrackRespawnRefund(player.userID); if (!failedWrite) WriteRespawnState(player.userID); return; }
            if (origin != null && paid.MoveToContainer(origin, position) || paid.MoveToContainer(player.inventory.containerMain) || paid.MoveToContainer(player.inventory.containerBelt))
            { receipt.State = "done"; respawnEscrow.Remove(player.userID); TrackRespawnRefund(player.userID); if (!failedWrite) WriteRespawnState(player.userID); }
        }
        private void RetryRespawnRefunds()
        {
            if (!respawnStarted || respawnStorageFailed || respawnRefunds.Count == 0) return;
            int remaining = Math.Min(RespawnRefundBatch, respawnRefunds.Count);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (remaining-- > 0 && respawnRefunds.First != null && !respawnStorageFailed)
            {
                var node = respawnRefunds.First;
                // Advance before native inventory callbacks: full/offline/erroring players cannot starve the tail.
                respawnRefunds.RemoveFirst(); respawnRefunds.AddLast(node);
                TrackRespawnRefund(node.Value);
                if (respawnRefundNodes.ContainsKey(node.Value))
                {
                    try { RefundRespawnItem(BasePlayer.FindByID(node.Value), null, -1, false); }
                    catch (Exception ex) { PrintWarning("重生药待退重试失败，保留原物品继续轮转：" + ex.Message); }
                }
                // A single native move or durable append cannot be preempted. Do not start another item after the slice.
                if (watch.Elapsed.TotalMilliseconds >= RespawnRefundSliceMs) break;
            }
        }
        private void RespawnPlayerConnected(BasePlayer player)
        {
            if (!respawnStarted || respawnStorageFailed || player == null) return;
            RespawnReceipt receipt;
            if (respawnStore.Players.TryGetValue(player.userID, out receipt) && receipt.State == "dead" &&
                (!player.IsDead() || player.respawnId != receipt.LifeId)) { receipt.State = "done"; WriteRespawnState(player.userID); }
            RefundRespawnItem(player, null, -1, false);
        }
        private void ResetRespawnState()
        {
            foreach (var item in respawnEscrow.Values) if (item != null && item.parent == null) item.Remove();
            respawnEscrow.Clear(); respawnRefunds.Clear(); respawnRefundNodes.Clear(); respawnDeaths.Clear(); respawnTransactions.Clear();
            if (respawnLoadFailed || respawnStorageFailed) return;
            respawnStore = new RespawnStore { Wipe = CurrentWipe, Epoch = respawnStore.Epoch, Sequence = respawnJournal?.Sequence ?? respawnStore.Sequence }; WriteRespawnState(force: true);
        }
        private void StopRespawn()
        {
            respawnStarted = false; respawnRetryTimer?.Destroy();
            respawnHarmony?.UnpatchAll("kitty.zaopills.respawn");
            StopRespawnShutdown();
            WriteRespawnState(force: true);
            RetainRespawnRefundHandoff(); respawnEscrow.Clear();
            respawnRefunds.Clear(); respawnRefundNodes.Clear(); respawnDeaths.Clear(); respawnTransactions.Clear();
            if (ReferenceEquals(respawnHost, this)) respawnHost = null;
            // AppDomain holds the original detached refund items until a validated load or manual review.
        }
