        // Independently implemented for this server. No third-party code copied.
        // Only a completed normal shutdown bank can authorize cold restoration of a plain original tea.
        private const string RespawnShutdownOwner = "kitty.zaopills.respawn-shutdown";
        private const string RespawnShutdownProcessKey = "kitty.zaopills.respawn-process";
        private const string RespawnShutdownPath = "ZaoPills/RespawnShutdown";
        private const int RespawnShutdownMaximumItems = 64, RespawnShutdownMaximumPayload = 256 * 1024;
        private const int RespawnShutdownMaximumFile = 24 * 1024 * 1024;
        private const long RespawnShutdownMaximumBank = 2L * 1024 * 1024 * 1024;
        private Harmony respawnShutdownHarmony;
        private bool respawnShuttingDown;
        // These static fields contain only frozen plain data. They survive Carbon unloading plugins
        // inside ServerMgr.Shutdown, until the original native save and its finalizer return.
        private static RespawnShutdownStore respawnShutdownPending;
        private static string respawnShutdownPendingPath;
        private static string respawnShutdownObservedHash;
        private static long respawnShutdownObservedBytes;
        private static double respawnShutdownHashMilliseconds;
        private static readonly FieldInfo RespawnSaveBuffer = AccessTools.Field(typeof(SaveRestore), "SaveBuffer");
        private sealed class RespawnShutdownStore
        {
            public int Version = 1;
            public string Wipe, World, Epoch, Process, BankPath, BankHash;
            public long BankBytes;
            public double HashMilliseconds;
            public List<RespawnShutdownItem> Items = new List<RespawnShutdownItem>();
        }
        private sealed class RespawnShutdownItem
        {
            public ulong Owner;
            public string Wipe, Epoch, ItemUid, LifeId, ItemId, Receipt, Payload, PayloadHash;
            public bool Automatic;
        }
        private static string RespawnProcessIdentity()
        {
            var id = AppDomain.CurrentDomain.GetData(RespawnShutdownProcessKey) as string;
            if (id == null) AppDomain.CurrentDomain.SetData(RespawnShutdownProcessKey, id = Guid.NewGuid().ToString("N"));
            return id;
        }
        private static string RespawnShutdownWorld()
        {
            Require(SaveRestore.SaveCreatedTime != default(DateTime) && !string.IsNullOrEmpty(SaveRestore.WipeId), "原生档身份尚未建立");
            return SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) +
                ":" + World.Seed + ":" + World.Size + ":" + SaveRestore.WipeId;
        }
        private static bool TryRespawnClock(string value, out long second, out string layout)
        {
            second = 0; layout = null;
            if (value == null) return false;
            int size = value.LastIndexOf(':');
            if (size <= 0) return false;
            int seed = value.LastIndexOf(':', size - 1);
            if (seed <= 0 || !uint.TryParse(value.Substring(seed + 1, size - seed - 1), NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
                !uint.TryParse(value.Substring(size + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
                !DateTimeOffset.TryParse(value.Substring(0, seed), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) return false;
            second = date.ToUnixTimeSeconds(); layout = value.Substring(seed); return true;
        }
        private static bool SameRespawnClock(string previous, string next) => previous == next ||
            TryRespawnClock(previous, out var first, out var before) && TryRespawnClock(next, out var second, out var after) && first == second && before == after;
        private bool PrepareRespawnWipe()
        {
            if (respawnStore.Wipe == CurrentWipe) return true;
            if (string.IsNullOrEmpty(respawnStore.Wipe) || respawnStore.Players.Count == 0) { ResetRespawnState(); return !respawnStorageFailed; }
            if (!TryRespawnClock(respawnStore.Wipe, out _, out _) || !TryRespawnClock(CurrentWipe, out _, out _))
            { respawnLoadFailed = true; PrintError("重生药旧档身份格式待核对，保留原账不重置"); return false; }
            if (!SameRespawnClock(respawnStore.Wipe, CurrentWipe)) { ResetRespawnState(); return !respawnStorageFailed; }
            // The native bank stores whole UTC seconds, but old plugin receipts used fractional ticks.
            // Same-second strings alone cannot authorize a migration: require the exact sealed bank and WipeId.
            try
            {
                var seal = ReadRespawnShutdownFile(System.IO.Path.Combine(Interface.Oxide.DataDirectory, RespawnShutdownPath + ".json"));
                Require(seal.Wipe == respawnStore.Wipe && seal.Epoch == respawnStore.Epoch && seal.World == RespawnShutdownWorld() &&
                    seal.BankPath == RespawnBankPath() && seal.BankHash?.Length == 64 && seal.BankBytes > 0, "缺少分数秒档身份迁移证明");
                using (var bank = new System.IO.FileStream(seal.BankPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read))
                    Require(bank.Length == seal.BankBytes && RespawnStreamHash(bank) == seal.BankHash, "分数秒迁移的原生存档不匹配");
                respawnStore.Wipe = CurrentWipe;
                return WriteRespawnState(force: true); // Preserve all receipts, epoch and journal sequence.
            }
            catch (Exception ex) { respawnLoadFailed = true; PrintError("重生药档身份待核对，保留原账不重置：" + ex.Message); return false; }
        }
        private static string RespawnBankPath() => System.IO.Path.GetFullPath(System.IO.Path.Combine(ConVar.Server.rootFolder, World.SaveFileName));
        private static string RespawnStreamHash(System.IO.Stream stream)
        {
            Require(stream.CanSeek && stream.Length > 0 && stream.Length <= RespawnShutdownMaximumBank, "原生存档大小或流无效");
            long position = stream.Position;
            try
            {
                stream.Position = 0;
                using (var hash = System.Security.Cryptography.SHA256.Create())
                    return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
            finally { stream.Position = position; }
        }
        private static string RespawnPayloadHash(byte[] bytes)
        { using (var stream = new System.IO.MemoryStream(bytes, false)) return RespawnStreamHash(stream); }
        private static void WriteRespawnShutdownFile(string path, RespawnShutdownStore value)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value));
            Require(bytes.Length <= RespawnShutdownMaximumFile, "重生药关停载荷文件超限");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                if (System.IO.File.Exists(path)) System.IO.File.Replace(temporary, path, null);
                else System.IO.File.Move(temporary, path);
            }
            finally { if (System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary); }
        }
        private static RespawnShutdownStore ReadRespawnShutdownFile(string path)
        {
            Require(new System.IO.FileInfo(path).Length <= RespawnShutdownMaximumFile, "重生药关停载荷文件超限");
            var value = JsonConvert.DeserializeObject<RespawnShutdownStore>(System.IO.File.ReadAllText(path));
            Require(value != null && value.Version == 1 && value.Items != null && value.Items.Count <= RespawnShutdownMaximumItems,
                "重生药关停载荷版本或数量无效");
            var automaticUids = new HashSet<string>(); var automaticOwners = new HashSet<ulong>();
            foreach (var row in value.Items)
            {
                Require(row != null && row.Payload != null && row.Payload.Length <= (RespawnShutdownMaximumPayload + 2) / 3 * 4,
                    "重生药关停载荷条目无效");
                if (row.Automatic) Require(row.Owner != 0 && !string.IsNullOrEmpty(row.ItemUid) && automaticUids.Add(row.ItemUid) && automaticOwners.Add(row.Owner),
                    "自动恢复的所有人或UID重复");
            }
            return value;
        }
        private void StartRespawnShutdown()
        {
            RespawnProcessIdentity();
            respawnShutdownHarmony = new Harmony(RespawnShutdownOwner);
            try
            {
                respawnShutdownHarmony.Patch(AccessTools.Method(typeof(ServerMgr), "Shutdown", Type.EmptyTypes),
                    finalizer: new HarmonyMethod(typeof(ZaoPills), nameof(RespawnShutdownFinal)));
                respawnShutdownHarmony.Patch(AccessTools.Method(typeof(SaveRestore), "WriteEntities", new[] { typeof(System.IO.BinaryWriter) }),
                    postfix: new HarmonyMethod(typeof(ZaoPills), nameof(RespawnShutdownBankWritten)));
            }
            catch { respawnShutdownHarmony.UnpatchAll(RespawnShutdownOwner); respawnShutdownHarmony = null; throw; }
        }
        private void StopRespawnShutdown()
        {
            // A shutdown already executing this native wrapper must reach the native save.
            // The retained methods and frozen strings never retain this plugin or any Item.
            if (!respawnShuttingDown || respawnShutdownPending == null) respawnShutdownHarmony?.UnpatchAll(RespawnShutdownOwner);
            respawnShutdownHarmony = null;
        }
        private static Dictionary<Item, bool> CheckRespawnPayloadTree(Item root)
        {
            int count = 0;
            var seen = new Dictionary<Item, bool>();
            Action<Item, int> walk = null;
            walk = (item, depth) =>
            {
                Require(item != null && !seen.ContainsKey(item) && ++count <= 128 && depth <= 8, "原药内容循环或超过保存边界");
                seen.Add(item, item.dirty);
                if (item.contents != null) foreach (var child in item.contents.itemList) walk(child, depth + 1);
            };
            walk(root, 0); return seen;
        }
        private RespawnShutdownItem CaptureRespawnShutdownItem(ulong owner, string wipe, string epoch, string uid, string life, string medicine, Item item, bool automatic)
        {
            Require(item != null && !item.IsRemoved() && item.parent == null && item.GetWorldEntity() == null, "关停原药不再脱离容器");
            var dirty = CheckRespawnPayloadTree(item);
            byte[] payload;
            try { using (var proto = item.Save(true, false)) payload = proto.ToProtoBytes(); }
            finally { foreach (var pair in dirty) pair.Key.dirty = pair.Value; }
            Require(payload.Length > 0 && payload.Length <= RespawnShutdownMaximumPayload, "单个原药载荷超限");
            respawnStore.Players.TryGetValue(owner, out var receipt);
            return new RespawnShutdownItem { Owner = owner, Wipe = wipe, Epoch = epoch, ItemUid = uid, LifeId = life, ItemId = medicine,
                Receipt = receipt == null ? null : JsonConvert.SerializeObject(receipt), Payload = Convert.ToBase64String(payload), PayloadHash = RespawnPayloadHash(payload),
                Automatic = automatic && !respawnLoadFailed && !respawnStorageFailed && receipt?.State == "refunding" &&
                    wipe == CurrentWipe && epoch == respawnStore.Epoch && uid == receipt.ItemUid && life == receipt.LifeId && medicine == receipt.ItemId &&
                    item.uid.ToString() == uid && item.amount == 1 && Matches(item, medicine) };
        }
        private void OnServerShutdown()
        {
            respawnShuttingDown = true; respawnStarted = false; respawnRetryTimer?.Destroy();
            respawnShutdownPending = null; respawnShutdownPendingPath = null; respawnShutdownObservedHash = null;
            // No native objects are removed. A failed pending/seal write leaves the original carrier intact.
            try
            {
                var value = new RespawnShutdownStore { Wipe = respawnStore.Wipe, World = RespawnShutdownWorld(), Epoch = respawnStore.Epoch,
                    Process = RespawnProcessIdentity(), BankPath = RespawnBankPath() };
                var seen = new HashSet<Item>();
                Action<RespawnShutdownItem> add = row =>
                { Require(value.Items.Count < RespawnShutdownMaximumItems, "关停原药超过64项，保留原对象并停止自动封存"); value.Items.Add(row); };
                string path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, RespawnShutdownPath + ".json");
                bool previousItems = false;
                foreach (string previous in new[] { path, path.Replace(".json", ".pending.json") })
                    if (System.IO.File.Exists(previous)) foreach (var old in ReadRespawnShutdownFile(previous).Items)
                    {
                        previousItems = true;
                        // Terminal rights retire only when the replacement native bank is actually sealed.
                        if (old.Epoch == respawnStore.Epoch && respawnStore.Players.TryGetValue(old.Owner, out var receipt) &&
                            receipt.ItemUid == old.ItemUid && receipt.State == "done") continue;
                        if (value.Items.Any(row => row.Owner == old.Owner && row.ItemUid == old.ItemUid && row.Epoch == old.Epoch && row.PayloadHash == old.PayloadHash)) continue;
                        old.Automatic = false; add(old);
                    }
                foreach (var pair in respawnEscrow)
                {
                    var item = pair.Value;
                    if (item == null || item.IsRemoved() || item.parent != null || item.GetWorldEntity() != null || !seen.Add(item)) continue;
                    respawnStore.Players.TryGetValue(pair.Key, out var receipt);
                    value.Items.RemoveAll(old => old.Owner == pair.Key && old.ItemUid == item.uid.ToString() && old.Epoch == respawnStore.Epoch);
                    add(CaptureRespawnShutdownItem(pair.Key, respawnStore.Wipe, respawnStore.Epoch, receipt?.ItemUid,
                        receipt?.LifeId, receipt?.ItemId, item, true));
                }
                foreach (string key in new[] { RespawnRefundHandoff, RespawnRefundReview })
                {
                    var rows = AppDomain.CurrentDomain.GetData(key) as object[][];
                    if (rows == null) continue;
                    foreach (var entry in rows)
                    {
                        var row = key == RespawnRefundReview ? entry?[0] as object[] : entry;
                        if (row == null || row.Length != 7 || !(row[2] is ulong owner) || !(row[6] is Item item) ||
                            item.IsRemoved() || item.parent != null || item.GetWorldEntity() != null || !seen.Add(item)) continue;
                        add(CaptureRespawnShutdownItem(owner, row[0] as string, row[1] as string, row[3] as string,
                            row[4] as string, row[5] as string, item, false));
                    }
                }
                if (value.Items.Count == 0 && !previousItems) return; // Idle shutdown does not hash or write the world.
                string pending = System.IO.Path.Combine(Interface.Oxide.DataDirectory, RespawnShutdownPath + ".pending.json");
                WriteRespawnShutdownFile(pending, value);
                ReadRespawnShutdownFile(pending); // Reject ambiguous automatic UIDs before publishing any observer state.
                // Publish only the serialized copy: no receipt object shared with running callbacks.
                respawnShutdownPending = JsonConvert.DeserializeObject<RespawnShutdownStore>(JsonConvert.SerializeObject(value));
                respawnShutdownPendingPath = pending; respawnShutdownObservedHash = null; respawnShutdownObservedBytes = 0; respawnShutdownHashMilliseconds = 0;
            }
            catch (Exception ex) { PrintError("重生药关停封存未建立，原物品保留但不能承诺冷恢复：" + ex.Message); }
        }
        private static void RespawnShutdownBankWritten(System.IO.BinaryWriter __0)
        {
            var value = respawnShutdownPending;
            if (value == null) return;
            try
            {
                Require(value.World == RespawnShutdownWorld() && value.BankPath == RespawnBankPath() &&
                    ReferenceEquals(__0.BaseStream, RespawnSaveBuffer?.GetValue(null)), "关停世界或原生保存缓冲不一致");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                __0.Flush(); respawnShutdownObservedHash = RespawnStreamHash(__0.BaseStream); respawnShutdownObservedBytes = __0.BaseStream.Length;
                respawnShutdownHashMilliseconds += watch.Elapsed.TotalMilliseconds;
            }
            catch (Exception ex)
            {
                respawnShutdownObservedHash = null;
                UnityEngine.Debug.LogError("ZaoPills shutdown bank proof rejected: " + ex.Message);
            }
        }
        private static Exception RespawnShutdownFinal(Exception __exception)
        {
            try
            {
                var value = respawnShutdownPending;
                if (value == null || __exception != null) return __exception;
                Require(value.World == RespawnShutdownWorld() && value.BankPath == RespawnBankPath() && respawnShutdownObservedHash != null,
                    "关停没有匹配的本次原生保存缓冲");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                using (var bank = new System.IO.FileStream(value.BankPath, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.Read))
                {
                    bank.Flush(true);
                    Require(bank.Length == respawnShutdownObservedBytes && RespawnStreamHash(bank) == respawnShutdownObservedHash, "最终原生存档与本次完整缓冲不一致");
                }
                value.BankHash = respawnShutdownObservedHash; value.BankBytes = respawnShutdownObservedBytes;
                value.HashMilliseconds = respawnShutdownHashMilliseconds + watch.Elapsed.TotalMilliseconds;
                WriteRespawnShutdownFile(respawnShutdownPendingPath.Replace(".pending.json", ".json"), value);
                UnityEngine.Debug.Log("ZaoPills shutdown originals sealed: items=" + value.Items.Count + "; bankBytes=" + value.BankBytes +
                    "; streamingHashMs=" + value.HashMilliseconds.ToString("0.###", CultureInfo.InvariantCulture));
            }
            catch (Exception ex) { UnityEngine.Debug.LogError("ZaoPills shutdown remains pending; no automatic cold restore: " + ex.Message); }
            finally
            {
                respawnShutdownPending = null; respawnShutdownPendingPath = null; respawnShutdownObservedHash = null;
                try { new Harmony(RespawnShutdownOwner).UnpatchAll(RespawnShutdownOwner); }
                catch (Exception ex) { UnityEngine.Debug.LogError("ZaoPills shutdown observer unpatch failed: " + ex.Message); }
            }
            return __exception;
        }
        private bool PlainRespawnTea(ProtoBuf.Item data, string medicine)
        {
            if (medicine != SodiumId && medicine != GlassId || data == null || data.amount != 1 || data.UID.Value == 0 ||
                data.contents != null || data.instanceData != null || data.worldEntity.IsValid || data.heldEntity.IsValid) return false;
            var definition = ItemManager.FindItemDefinition(data.itemid);
            if (definition == null || definition.shortname != "radiationresisttea" || definition.GetComponent<ItemModEntity>() != null) return false;
            return items.TryGetValue(medicine, out var row) && S(row, "native_shortname") == definition.shortname && Skin(row) == data.skinid;
        }
        private void RestoreRespawnShutdown(Dictionary<string, List<Item>> found)
        {
            string path = System.IO.Path.Combine(Interface.Oxide.DataDirectory, RespawnShutdownPath + ".json");
            if (!System.IO.File.Exists(path) || respawnLoadFailed || respawnStorageFailed) return;
            try
            {
                var value = ReadRespawnShutdownFile(path);
                if (value.Items.Count == 0 || value.Process == RespawnProcessIdentity()) return; // Hot reload must use its exact live carrier, never allocate a second original.
                Require(SameRespawnClock(value.Wipe, CurrentWipe) && value.World == RespawnShutdownWorld() && value.Epoch == respawnStore.Epoch &&
                    value.BankPath == RespawnBankPath() && value.BankHash?.Length == 64 && value.BankBytes > 0, "关停档或日志身份不一致");
                using (var bank = new System.IO.FileStream(value.BankPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read))
                    Require(bank.Length == value.BankBytes && RespawnStreamHash(bank) == value.BankHash, "冷启动原生存档不是已封存版本");
                // The caller's one true world traversal runs after native inventory initialization.
                // It retains every matching UID, including collisions; no stale negative cache is used.
                foreach (var row in value.Items.OrderBy(row => ulong.TryParse(row.ItemUid, out var uid) ? uid : ulong.MaxValue))
                {
                    if (!row.Automatic || !respawnStore.Players.TryGetValue(row.Owner, out var receipt) || receipt.State != "refunding" ||
                        !SameRespawnClock(row.Wipe, CurrentWipe) || row.Epoch != respawnStore.Epoch || row.ItemUid != receipt.ItemUid ||
                        row.LifeId != receipt.LifeId || row.ItemId != receipt.ItemId || row.Receipt != JsonConvert.SerializeObject(receipt) ||
                        respawnEscrow.ContainsKey(row.Owner)) continue;
                    byte[] bytes = Convert.FromBase64String(row.Payload);
                    Require(bytes.Length <= RespawnShutdownMaximumPayload && RespawnPayloadHash(bytes) == row.PayloadHash, "原药载荷校验失败");
                    using (var data = ProtoBuf.Item.Deserialize(bytes))
                    {
                        if (!PlainRespawnTea(data, row.ItemId) || data.UID.ToString() != row.ItemUid) continue;
                        if (found.TryGetValue(row.ItemUid, out var existing))
                        {
                            // Existing native originals always win. Never Load to resolve a positive or duplicate UID.
                            if (existing.Count == 1 && existing[0].amount == 1 && Matches(existing[0], row.ItemId) &&
                                existing[0].GetWorldEntity() == null && existing[0].GetOwnerPlayer()?.userID == row.Owner &&
                                (ReferenceEquals(existing[0].parent, existing[0].GetOwnerPlayer().inventory.containerMain) ||
                                    ReferenceEquals(existing[0].parent, existing[0].GetOwnerPlayer().inventory.containerBelt)))
                            { receipt.State = "done"; WriteRespawnState(row.Owner); }
                            else { receipt.State = "review"; WriteRespawnState(row.Owner); }
                            continue;
                        }
                        // RegisterUID has no occupancy table: only a monotonically increasing high-water mark.
                        // A missing UID at/below that mark might be another plugin's detached original; never Load it.
                        var uidServer = Network.Net.sv;
                        if (uidServer == null || data.UID.Value <= uidServer.GetLastUIDGiven())
                        { receipt.State = "review"; WriteRespawnState(row.Owner); continue; }
                        receipt.State = "restoring";
                        if (!WriteRespawnState(row.Owner)) return; // Claim before any native allocation or callbacks.
                        try
                        {
                            uidServer.RegisterUID(data.UID.Value); // Reserve before allocation/native callbacks.
                            Require(ReferenceEquals(Network.Net.sv, uidServer) && ReferenceEquals(respawnHost, this) && respawnStarted && !respawnShuttingDown &&
                                respawnStore.Epoch == value.Epoch && respawnStore.Wipe == CurrentWipe && RespawnShutdownWorld() == value.World &&
                                respawnStore.Players.TryGetValue(row.Owner, out var registeredReceipt) && ReferenceEquals(registeredReceipt, receipt) && receipt.State == "restoring",
                                "UID注册返回时世界、实例或恢复回执已变化");
                        }
                        catch { respawnLoadFailed = true; respawnStarted = false; throw; }
                        var original = new Item();
                        // The carrier owns the allocated object BEFORE Load can invoke native item callbacks.
                        // Even partial initialization/reentrant unload cannot make this UID eligible for a second Load.
                        var carrier = new object[] { CurrentWipe, respawnStore.Epoch, row.Owner, row.ItemUid, row.LifeId, row.ItemId, original };
                        var reviews = new List<object[]>(AppDomain.CurrentDomain.GetData(RespawnRefundReview) as object[][] ?? new object[0][]);
                        var loading = new object[] { carrier, "原药恢复进行中" }; reviews.Add(loading);
                        AppDomain.CurrentDomain.SetData(RespawnRefundReview, reviews.ToArray());
                        try
                        {
                            ItemManager.Load(data, original, true);
                            Require(ReferenceEquals(Network.Net.sv, uidServer) && ReferenceEquals(respawnHost, this) && respawnStarted && !respawnShuttingDown &&
                                respawnStore.Epoch == value.Epoch && respawnStore.Wipe == CurrentWipe &&
                                respawnStore.Players.TryGetValue(row.Owner, out var currentReceipt) && ReferenceEquals(currentReceipt, receipt) &&
                                receipt.State == "restoring" && !respawnEscrow.ContainsKey(row.Owner) &&
                                original.uid.ToString() == row.ItemUid && original.amount == 1 && Matches(original, row.ItemId) &&
                                !original.IsRemoved() && original.parent == null && original.GetWorldEntity() == null && RespawnShutdownWorld() == value.World,
                                "原生恢复原药身份、实例或状态不一致");
                            respawnEscrow[row.Owner] = original;
                            receipt.State = "refunding";
                            if (!WriteRespawnState(row.Owner)) throw new InvalidOperationException("恢复后退款回执未能提交");
                            reviews = new List<object[]>(AppDomain.CurrentDomain.GetData(RespawnRefundReview) as object[][] ?? new object[0][]);
                            reviews.RemoveAll(entry => ReferenceEquals(entry, loading));
                            AppDomain.CurrentDomain.SetData(RespawnRefundReview, reviews.Count == 0 ? null : reviews.ToArray());
                        }
                        catch (Exception ex)
                        {
                            receipt.State = "review";
                            if (respawnEscrow.TryGetValue(row.Owner, out var held) && ReferenceEquals(held, original)) respawnEscrow.Remove(row.Owner);
                            loading[1] = "原药恢复中断：" + ex.Message;
                            PrintWarning("原药恢复中断，保留原对象和完整载荷核对：" + ex.Message);
                            if (ReferenceEquals(respawnHost, this) && respawnStarted && !respawnStorageFailed && !respawnShuttingDown &&
                                respawnStore.Epoch == value.Epoch && respawnStore.Wipe == CurrentWipe && RespawnShutdownWorld() == value.World &&
                                respawnStore.Players.TryGetValue(row.Owner, out var currentReceipt) && ReferenceEquals(currentReceipt, receipt) && ReferenceEquals(Network.Net.sv, uidServer)) WriteRespawnState(row.Owner);
                            else { respawnLoadFailed = true; respawnStarted = false; }
                        }
                    }
                }
            }
            catch (Exception ex) { PrintWarning("重生药冷恢复拒绝，保留载荷核对：" + ex.Message); }
        }
