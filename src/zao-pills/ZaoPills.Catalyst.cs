// Independently implemented catalyst sources. Map relations or an exact boss reward producer prove provenance.
private const string CatalystId = "neural_catalyst";
private static ZaoPills catalystInstance;
private Harmony catalystHarmony;
private Timer catalystTimer;
private bool catalystSourcesReady;
private CatalystStore catalystStore;
private bool catalystStorageFailed, catalystCheckpointDirty;
private long catalystCheckpointSequence = -1, catalystJournalBytes;
private readonly Dictionary<WorldItem, CatalystPickup> catalystPickups = new Dictionary<WorldItem, CatalystPickup>();
private readonly Dictionary<string, Item> catalystHeldRewards = new Dictionary<string, Item>();
private sealed class CatalystBossBirth { public string Source, EventId; public bool Native; }
private readonly Dictionary<LootContainer, CatalystBossBirth> catalystBossCrates = new Dictionary<LootContainer, CatalystBossBirth>();
private sealed class CatalystBossDeath
{
    public CatalystBossDeath Previous;
    public string Source;
    public bool Completed;
    public readonly List<LootContainer> Crates = new List<LootContainer>();
}
private static CatalystBossDeath catalystBossDeathScope;
private sealed class CatalystStore
{
    [JsonProperty(Required = Required.Always)] public int Version = 1;
    public long Sequence; // Optional for migration from the original snapshot.
    [JsonProperty(Required = Required.Always)] public string Wipe;
    [JsonProperty(Required = Required.Always)] public Dictionary<string, long> Generations = new Dictionary<string, long>();
    [JsonProperty(Required = Required.Always)] public Dictionary<string, CatalystReceipt> Receipts = new Dictionary<string, CatalystReceipt>();
}
private sealed class CatalystReceipt
{
    [JsonProperty(Required = Required.Always)] public string ItemId;
    [JsonProperty(Required = Required.Always)] public int Amount;
    [JsonProperty(Required = Required.Always)] public ulong Player;
    [JsonProperty(Required = Required.AllowNull)] public string Container;
    [JsonProperty(Required = Required.Always)] public long Generation;
    [JsonProperty(Required = Required.AllowNull)] public string RewardUid;
    [JsonProperty(Required = Required.Always)] public string State = "reserved";
}
private sealed class CatalystPickup
{
    public WorldItem World;
    public Item Original;
    public BasePlayer Player;
    public JObject Rule;
    public string Key;
    public bool Given;
}
private sealed class CatalystLootCall { public LootContainer Container; public bool HasInventory; }
private static readonly Dictionary<string, string> CatalystPickupPrefabs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["assets/prefabs/tools/keycard/keycard_red_pickup.entity.prefab"] = "keycard_red",
    ["assets/prefabs/resource/blueprint fragment/basicblueprintfragment_singlepickup.entity.prefab"] = "basicblueprintfragment",
    ["assets/prefabs/resource/blueprint fragment/basicblueprintfragment_pickup.entity.prefab"] = "basicblueprintfragment",
    ["assets/prefabs/resource/blueprint fragment/advancedblueprintfragment_pickup.entity.prefab"] = "advancedblueprintfragment"
};
// Only unresolved receipts participate in live delivery. Historical receipts remain durable tombstones.
private readonly LinkedList<string> catalystPending = new LinkedList<string>();
private readonly Dictionary<string, LinkedListNode<string>> catalystPendingNodes = new Dictionary<string, LinkedListNode<string>>();
private readonly Dictionary<string, HashSet<string>> catalystPendingContainers = new Dictionary<string, HashSet<string>>();
private void ClearCatalystIndex()
{ catalystPending.Clear(); catalystPendingNodes.Clear(); catalystPendingContainers.Clear(); }
private void RebuildCatalystIndex()
{
    ClearCatalystIndex();
    if (catalystStore != null) foreach (string key in catalystStore.Receipts.Keys) IndexCatalystReceipt(key);
}
private void IndexCatalystReceipt(string key)
{
    CatalystReceipt receipt;
    if (catalystStore == null || !catalystStore.Receipts.TryGetValue(key, out receipt)) return;
    bool pending = receipt.State == "reserved" || receipt.State == "materialized";
    LinkedListNode<string> node;
    if (pending && !catalystPendingNodes.ContainsKey(key)) catalystPendingNodes[key] = catalystPending.AddLast(key);
    else if (!pending && catalystPendingNodes.TryGetValue(key, out node))
    { catalystPending.Remove(node); catalystPendingNodes.Remove(key); }
    if (string.IsNullOrEmpty(receipt.Container)) return;
    HashSet<string> keys;
    if (pending)
    {
        if (!catalystPendingContainers.TryGetValue(receipt.Container, out keys)) catalystPendingContainers[receipt.Container] = keys = new HashSet<string>();
        keys.Add(key);
    }
    else if (catalystPendingContainers.TryGetValue(receipt.Container, out keys))
    { keys.Remove(key); if (keys.Count == 0) catalystPendingContainers.Remove(receipt.Container); }
}
private bool CatalystReady => ready && catalystStore != null && !catalystStorageFailed;
private void InitCatalyst()
{
    catalystInstance = this;
    try
    {
        LoadCatalystState();
        // Seal a recoverable partial journal tail before accepting new writes.
        if (!string.IsNullOrEmpty(catalystStore.Wipe)) SaveCatalystState(true);
    }
    catch (Exception e) { catalystStorageFailed = true; PrintError("催化剂状态无法读取，投放已关闭：" + e.Message); }
}
private void StartCatalyst()
{
    if (catalystStore == null || catalystStorageFailed) return;
    if (catalystStore.Wipe != CurrentWipe) ResetCatalystState();
    if (catalystStorageFailed) return;
    bool sources = Rows("pickup_reward_rules").Any(row => B(row, "enabled", false)) ||
        Rows("loot_container_rules").Any(row => B(row, "enabled", false) && CatalystPool(S(row, "pool_id")));
    if (sources)
    {
        try
        {
            catalystHarmony = new Harmony("kitty.zaopills.catalyst");
            CatalystPatch(AccessTools.Method(typeof(WorldItem), "Pickup", new[] { typeof(BaseEntity.RPCMessage) }), nameof(CatalystPickupPre), nameof(CatalystPickupPost), nameof(CatalystPickupFinal));
            CatalystPatch(AccessTools.Method(typeof(BasePlayer), "GiveItem", new[] { typeof(Item), typeof(BaseEntity.GiveItemReason), typeof(GiveItemOptions) }), null, nameof(CatalystGivePost), null);
            CatalystPatch(AccessTools.Method(typeof(LootContainer), "SpawnLoot"), nameof(CatalystLootPre), nameof(CatalystLootPost), null);
            CatalystPatch(AccessTools.Method(typeof(HackableLockedCrate), "HackProgress"), null, nameof(CatalystHackPost), null);
            CatalystPatch(AccessTools.Method(typeof(PatrolHelicopter), "OnDied", new[] { typeof(HitInfo) }), nameof(CatalystBossDeathPre), nameof(CatalystBossDeathPost), nameof(CatalystBossDeathFinal));
            CatalystPatch(AccessTools.Method(typeof(BradleyAPC), "OnDied", new[] { typeof(HitInfo) }), nameof(CatalystBossDeathPre), nameof(CatalystBossDeathPost), nameof(CatalystBossDeathFinal));
            catalystSourcesReady = true;
        }
        catch (Exception e)
        {
            catalystSourcesReady = false;
            try { catalystHarmony?.UnpatchAll("kitty.zaopills.catalyst"); } catch (Exception cleanup) { PrintError("催化剂补丁清理失败：" + cleanup.Message); }
            PrintError("催化剂原生补丁不可用，仅关闭新来源，保留待交付记录：" + e.Message);
        }
    }
    try { RecoverCatalystRewards(); }
    catch (Exception e)
    {
        catalystSourcesReady = false;
        try { catalystHarmony?.UnpatchAll("kitty.zaopills.catalyst"); } catch (Exception cleanup) { PrintError("催化剂补丁清理失败：" + cleanup.Message); }
        PrintError("催化剂待交付恢复失败，仅关闭新来源，保留原记录：" + e.Message); return;
    }
    if (sources || catalystPending.Count > 0) catalystTimer = timer.Every(5f, CatalystRetry);
}
private static void ValidateCatalystStore(CatalystStore store)
{
    if (store == null || store.Version != 1 || store.Sequence < 0 || store.Generations == null || store.Receipts == null ||
        store.Generations.Any(pair => string.IsNullOrEmpty(pair.Key) || pair.Value < 1)) throw new InvalidOperationException("不合法的催化剂状态版本或字典");
    foreach (var pair in store.Receipts)
    {
        CatalystReceipt receipt = pair.Value; ulong uid;
        if (string.IsNullOrEmpty(pair.Key) || receipt == null || receipt.ItemId != CatalystId || receipt.Amount < 0 || receipt.Amount > 2000 ||
            !new[] { "reserved", "materialized", "delivered", "superseded", "skipped" }.Contains(receipt.State) ||
            receipt.State != "delivered" && receipt.Amount < 1 ||
            receipt.Player == 0 && (string.IsNullOrEmpty(receipt.Container) || receipt.Generation < 1) ||
            receipt.Player != 0 && (!string.IsNullOrEmpty(receipt.Container) || receipt.Generation != 0) ||
            receipt.State == "materialized" && (!ulong.TryParse(receipt.RewardUid, NumberStyles.None, CultureInfo.InvariantCulture, out uid) || uid == 0) ||
            !string.IsNullOrEmpty(receipt.RewardUid) && (!ulong.TryParse(receipt.RewardUid, NumberStyles.None, CultureInfo.InvariantCulture, out uid) || uid == 0))
            throw new InvalidOperationException("不合法的催化剂交付记录：" + pair.Key);
    }
}
private void RecoverCatalystRewards()
{
    // Recovery never fabricates another copy of a previously materialized reward. Missing UIDs remain auditable.
    var recover = catalystStore.Receipts.Where(pair => pair.Value.State == "materialized").ToList();
    if (recover.Count > 0)
    {
        var wanted = new HashSet<string>(recover.Select(pair => pair.Value.RewardUid));
        var found = ItemManager.GetAllItems().Where(item => item != null && wanted.Contains(item.uid.ToString())).GroupBy(item => item.uid.ToString()).ToDictionary(group => group.Key, group => group.First());
        foreach (var pair in recover)
        {
            Item item;
            if (!found.TryGetValue(pair.Value.RewardUid ?? "", out item) || !Matches(item, pair.Value.ItemId))
            { PrintWarning("催化剂待交付记录找不到原 UID，需要人工核对，禁止自动重发：" + pair.Key); continue; }
            // Attached/world items have already left escrow, even if the final receipt write was interrupted.
            if (item.parent != null || item.GetWorldEntity() != null) { pair.Value.State = "delivered"; SaveCatalystReceipt(pair.Key); }
            else catalystHeldRewards[pair.Key] = item;
        }
    }
}
private void CatalystPatch(MethodInfo method, string pre, string post, string final)
{
    if (method == null) throw new MissingMethodException("催化剂所需原生 API 不可用");
    catalystHarmony.Patch(method, pre == null ? null : new HarmonyMethod(typeof(ZaoPills), pre), post == null ? null : new HarmonyMethod(typeof(ZaoPills), post), finalizer: final == null ? null : new HarmonyMethod(typeof(ZaoPills), final));
}
private void StopCatalyst()
{
    catalystSourcesReady = false; catalystTimer?.Destroy(); catalystTimer = null;
    try { SaveCatalystState(true); }
    finally
    {
        try { catalystHarmony?.UnpatchAll("kitty.zaopills.catalyst"); }
        finally { catalystInstance = null; catalystBossDeathScope = null; catalystPickups.Clear(); catalystBossCrates.Clear(); ClearCatalystIndex(); }
    }
}
// Each delivery transition is a small durable record, not a rewrite of all historical receipts.
private string CatalystSnapshotPath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, "ZaoPills/catalyst.json");
private string CatalystJournalPath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, "ZaoPills/catalyst.journal");
private sealed class CatalystJournalRecord
{
    [JsonProperty(Required = Required.Always)] public int Version = 1;
    [JsonProperty(Required = Required.Always)] public string Wipe;
    [JsonProperty(Required = Required.Always)] public long Sequence;
    [JsonProperty(Required = Required.Always)] public string Key;
    [JsonProperty(Required = Required.Always)] public long Generation;
    [JsonProperty(Required = Required.Always)] public CatalystReceipt Receipt;
}
private void LoadCatalystState()
{
    catalystStore = System.IO.File.Exists(CatalystSnapshotPath)
        ? JsonConvert.DeserializeObject<CatalystStore>(System.IO.File.ReadAllText(CatalystSnapshotPath)) : new CatalystStore();
    ValidateCatalystStore(catalystStore); catalystCheckpointSequence = catalystStore.Sequence; catalystCheckpointDirty = false; catalystJournalBytes = 0;
    if (!System.IO.File.Exists(CatalystJournalPath)) { RebuildCatalystIndex(); return; }
    long checkpoint = catalystStore.Sequence;
    using (var stream = System.IO.File.OpenRead(CatalystJournalPath))
    using (var reader = new System.IO.BinaryReader(stream))
    using (var hash = System.Security.Cryptography.SHA256.Create())
    {
        if (stream.Length > 64L * 1024 * 1024) throw new InvalidOperationException("催化剂增量文件超过容量上限");
        catalystJournalBytes = stream.Length; catalystCheckpointDirty = stream.Length > 0;
        while (stream.Position < stream.Length)
        {
            // Only an incomplete final frame can be an interrupted append. Complete corrupt records fail closed.
            if (stream.Length - stream.Position < 8) break;
            int length = reader.ReadInt32(), complement = reader.ReadInt32();
            if (length < 1 || length > 65536 || complement != ~length) throw new InvalidOperationException("催化剂增量记录长度无效");
            if (stream.Length - stream.Position < length + 32) break;
            byte[] payload = reader.ReadBytes(length), checksum = reader.ReadBytes(32);
            if (!hash.ComputeHash(payload).SequenceEqual(checksum)) throw new InvalidOperationException("催化剂增量记录校验失败");
            var record = JsonConvert.DeserializeObject<CatalystJournalRecord>(System.Text.Encoding.UTF8.GetString(payload));
            if (record == null || record.Version != 1 || record.Sequence < 1 || string.IsNullOrEmpty(record.Wipe))
                throw new InvalidOperationException("催化剂增量记录版本无效");
            if (record.Wipe != catalystStore.Wipe || record.Sequence <= checkpoint) continue;
            if (record.Sequence != catalystStore.Sequence + 1) throw new InvalidOperationException("催化剂增量记录顺序无效");
            var single = new CatalystStore { Wipe = record.Wipe };
            single.Receipts.Add(record.Key, record.Receipt);
            if (record.Receipt != null && record.Receipt.Player == 0)
            {
                single.Generations.Add(record.Receipt.Container, record.Generation);
                if (record.Generation != record.Receipt.Generation) throw new InvalidOperationException("催化剂增量记录代次无效");
            }
            else if (record.Generation != 0) throw new InvalidOperationException("催化剂拾取记录代次无效");
            ValidateCatalystStore(single);
            catalystStore.Receipts[record.Key] = record.Receipt;
            if (record.Receipt.Player == 0)
            {
                long generation;
                catalystStore.Generations.TryGetValue(record.Receipt.Container, out generation);
                catalystStore.Generations[record.Receipt.Container] = Math.Max(generation, record.Generation);
            }
            catalystStore.Sequence = record.Sequence;
        }
    }
    ValidateCatalystStore(catalystStore); RebuildCatalystIndex();
}
private void SaveCatalystReceipt(string key)
{
    IndexCatalystReceipt(key);
    if (catalystStore == null || catalystStorageFailed) return;
    try
    {
        var receipt = catalystStore.Receipts[key];
        var record = new CatalystJournalRecord { Wipe = catalystStore.Wipe, Sequence = checked(catalystStore.Sequence + 1),
            Key = key, Receipt = receipt, Generation = receipt.Player == 0 ? receipt.Generation : 0 };
        var payload = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(record, Formatting.None));
        if (payload.Length > 65536) throw new InvalidOperationException("催化剂增量记录过大");
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CatalystJournalPath));
        using (var stream = new System.IO.FileStream(CatalystJournalPath, System.IO.FileMode.Append, System.IO.FileAccess.Write, System.IO.FileShare.Read))
        using (var writer = new System.IO.BinaryWriter(stream))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            if (stream.Length + payload.Length + 40 > 64L * 1024 * 1024) throw new InvalidOperationException("催化剂增量文件超过容量上限");
            writer.Write(payload.Length); writer.Write(~payload.Length); writer.Write(payload); writer.Write(hash.ComputeHash(payload));
            writer.Flush(); stream.Flush(true);
        }
        catalystStore.Sequence = record.Sequence; catalystJournalBytes += payload.Length + 40; catalystCheckpointDirty = true;
    }
    catch (Exception e) { catalystStorageFailed = true; PrintError("催化剂增量保存失败，已暂停全部交付，保留待交付记录：" + e.Message); }
}
private void SaveCatalystState(bool force = false)
{
    if (catalystStore == null || catalystStorageFailed || catalystCheckpointSequence == catalystStore.Sequence && !catalystCheckpointDirty) return;
    if (!force && catalystCheckpointSequence >= 0 && catalystJournalBytes < 4L * 1024 * 1024) return;
    try
    {
        // Checkpoint first. If truncation fails/crashes, Sequence makes old journal entries harmless on replay.
        WriteJsonAtomically("ZaoPills/catalyst", catalystStore);
        using (var stream = new System.IO.FileStream(CatalystJournalPath, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.Read)) stream.Flush(true);
        catalystCheckpointSequence = catalystStore.Sequence; catalystCheckpointDirty = false; catalystJournalBytes = 0;
    }
    catch (Exception e) { catalystStorageFailed = true; PrintError("催化剂状态保存失败，已暂停全部交付，保留待交付记录：" + e.Message); }
}
private void ResetCatalystState()
{
    catalystCheckpointSequence = -1; catalystCheckpointDirty = true; catalystStore = new CatalystStore { Wipe = CurrentWipe }; catalystHeldRewards.Clear(); catalystBossCrates.Clear(); ClearCatalystIndex(); SaveCatalystState(true);
}
private bool CatalystNaturalMap(BaseEntity entity)
{
    if (entity == null || entity.OwnerID != 0 || TerrainMeta.Path == null) return false;
    SpawnPointInstance instance = entity.GetComponent<SpawnPointInstance>();
    SpawnGroup group = HarvestMember(instance, "parentSpawnPointUser") as SpawnGroup;
    BaseSpawnPoint point = HarvestMember(instance, "parentSpawnPoint") as BaseSpawnPoint;
    if (instance == null || group == null || point == null || group.temporary ||
        !ReferenceEquals(HarvestMember(instance, "Entity"), entity) || !group.SpawnInstances.Contains(instance) ||
        !point.transform.IsChildOf(group.transform) || group.prefabs == null ||
        !group.prefabs.Any(entry => entry.prefab != null && string.Equals(entry.prefab.resourcePath, entity.PrefabName, StringComparison.OrdinalIgnoreCase))) return false;
    var registered = HarvestMember(SingletonComponent<SpawnHandler>.Instance, "SpawnGroups") as System.Collections.IEnumerable;
    if (registered == null || !registered.Cast<object>().Any(candidate => ReferenceEquals(candidate, group))) return false;
    var monuments = HarvestMember(TerrainMeta.Path, "Monuments") as IEnumerable<MonumentInfo>;
    return monuments != null && monuments.Any(monument => monument != null && group.transform.IsChildOf(monument.transform));
}
private static void CatalystPickupPre(WorldItem __instance, BaseEntity.RPCMessage msg, out CatalystPickup __state)
{
    __state = null; var p = catalystInstance;
    if (p == null || !p.CatalystReady || !p.catalystSourcesReady || !(__instance is ItemPickup pickup) || msg.player == null || msg.player.IsNpc ||
        !msg.player.IsConnected || __instance.item == null || !p.CatalystNaturalMap(pickup) || !p.CanUseEntity(msg.player, pickup)) return;
    string native;
    if (!CatalystPickupPrefabs.TryGetValue(pickup.PrefabName, out native) || pickup.itemDef == null ||
        pickup.itemDef.shortname != native || pickup.item.info != pickup.itemDef || pickup.item.amount != pickup.amount || !ReferenceEquals(pickup.item.GetWorldEntity(), pickup) || pickup.item.skin != 0 || pickup.skinOverride != 0 || p.IsCustom(pickup.item)) return;
    var rules = p.Rows("pickup_reward_rules").Where(row => B(row, "enabled", false) && S(row, "target_prefab").Equals(pickup.PrefabName, StringComparison.OrdinalIgnoreCase)).ToList();
    if (rules.Count != 1 || p.catalystPickups.ContainsKey(__instance)) return;
    string key = "pickup:" + p.EntityKey(pickup) + ":" + pickup.item.uid;
    if (p.catalystStore.Receipts.ContainsKey(key)) return;
    __state = new CatalystPickup { World = __instance, Original = __instance.item, Player = msg.player, Rule = rules[0], Key = key };
    p.catalystPickups[__instance] = __state;
}
private static void CatalystGivePost(BasePlayer __instance, Item item, BaseEntity.GiveItemReason reason, bool __runOriginal)
{
    var p = catalystInstance;
    if (p == null || !__runOriginal || reason != BaseEntity.GiveItemReason.PickedUp || item == null) return;
    foreach (CatalystPickup context in p.catalystPickups.Values)
        if (ReferenceEquals(context.Player, __instance) && ReferenceEquals(context.Original, item) && context.World.item == null &&
            (!item.IsValid() || item.parent != null && item.GetOwnerPlayer() == __instance || item.GetWorldEntity() != null && !ReferenceEquals(item.GetWorldEntity(), context.World))) context.Given = true;
}
private static void CatalystPickupPost(CatalystPickup __state, bool __runOriginal)
{
    var p = catalystInstance;
    if (p == null || __state == null) return;
    p.catalystPickups.Remove(__state.World);
    if (!__runOriginal || !__state.Given || !p.CatalystReady) return;
    // The successful native entity is settled once. Two fragments are still one pickup, without any gather multiplier.
    try
    {
        p.CatalystReserve(__state.Key, S(__state.Rule, "pool_id"), 1f, __state.Player.userID, null, 0);
        p.CatalystDeliver(__state.Key);
    }
    catch (Exception e) { p.PrintError("催化剂原生拾取已完成，附加交付失败：" + __state.Key + " " + e.Message); }
}
private static Exception CatalystPickupFinal(Exception __exception, CatalystPickup __state)
{
    if (__state != null) catalystInstance?.catalystPickups.Remove(__state.World);
    return __exception;
}
private bool CatalystPool(string poolId)
{
    var pool = Rows("loot_pool_entries").Where(row => S(row, "pool_id") == poolId).ToList();
    return pool.Count > 0 && pool.All(row => S(row, "item_id") == CatalystId && I(row, "amount") > 0 && F(row, "weight") > 0);
}
private static string CatalystBossSource(LootContainer crate)
{
    switch (crate?.PrefabName)
    {
        case "assets/prefabs/npc/patrol helicopter/heli_crate.prefab": return "heli";
        case "assets/prefabs/npc/m2bradley/bradley_crate.prefab": return "tank";
        default: return null;
    }
}
private bool CatalystChallengeProof(LootContainer crate, string source, string eventId)
{
    if (string.IsNullOrEmpty(eventId) || eventId.Length > 128 || CatalystBossSource(crate) != source) return false;
    var producer = source == "heli" ? HeliChallenge : source == "tank" ? TankChallenge : null;
    if (producer == null || !producer.IsLoaded) return false;
    return producer.Call("CatalystRewardSource", crate) is string registered && registered == eventId;
}
// Called only after the owning challenge finishes ordinary loot, before tank input closes.
private bool ApplyBossCatalyst(LootContainer crate, string source, string eventId)
{
    if (!CatalystReady || !catalystSourcesReady || crate == null || crate.IsDestroyed || crate.inventory == null) return false;
    try
    {
        if (!CatalystChallengeProof(crate, source, eventId)) return false;
        catalystBossCrates[crate] = new CatalystBossBirth { Source = source, EventId = eventId };
        return CatalystSettleBoss(crate);
    }
    catch (Exception e) { PrintWarning("战斗箱催化剂追加失败，保留原奖品：" + e.Message); return false; }
}
private bool CatalystOtherBossScope()
{
    if (EventCore != null && EventCore.IsLoaded && EventCore.Call("IsOtherEventSpawningRewards", "ZaoPills") is bool coreActive && coreActive) return true;
    foreach (var plugin in new[] { HeliChallenge, TankChallenge, DomeEvent })
        if (plugin != null && plugin.IsLoaded && plugin.Call("IsSpawningRewards") is bool active && active) return true;
    return false;
}
private bool CatalystBossUnclaimed(LootContainer crate)
{
    if (crate == null || crate.IsDestroyed || crate.OwnerID != 0) return false;
    if (EventCore != null && EventCore.IsLoaded)
    {
        if (EventCore.Call("IsEventEntity", crate) is bool coreOwned && coreOwned) return false;
        if (EventCore.Call("IsLootProtected", crate) is bool coreLoot && coreLoot) return false;
    }
    if (TankChallenge != null && TankChallenge.IsLoaded && TankChallenge.Call("OwnsEntity", crate) is bool tankOwned && tankOwned) return false;
    return HeliChallenge == null || !HeliChallenge.IsLoaded || HeliChallenge.Call("CatalystRewardSource", crate) == null;
}
private bool CatalystNativeBossCaller()
{
    foreach (var frame in new System.Diagnostics.StackTrace().GetFrames() ?? new System.Diagnostics.StackFrame[0])
    {
        var method = frame.GetMethod();
        for (var owner = method?.DeclaringType; owner != null; owner = owner.DeclaringType)
            if (owner != typeof(ZaoPills) && owner != typeof(RustPlugin) && typeof(RustPlugin).IsAssignableFrom(owner)) return false;
    }
    return true;
}
private static void CatalystBossDeathPre(BaseEntity __instance, out CatalystBossDeath __state)
{
    __state = new CatalystBossDeath { Previous = catalystBossDeathScope };
    catalystBossDeathScope = null;
    var p = catalystInstance;
    if (p == null || !p.CatalystReady || !p.catalystSourcesReady || __instance == null || __instance.OwnerID != 0) return;
    try
    {
        if (p.CatalystOtherBossScope() || !p.CatalystNativeBossCaller()) return;
        __state.Source = __instance is PatrolHelicopter ? "heli" : __instance is BradleyAPC ? "tank" : null;
        if (__state.Source != null) catalystBossDeathScope = __state;
    }
    catch (Exception e) { p.PrintWarning("原生 Boss 死亡来源验证失败：" + e.Message); }
}
private static void CatalystBossDeathPost(CatalystBossDeath __state, bool __runOriginal)
{ if (__state != null) __state.Completed = __runOriginal; }
private static Exception CatalystBossDeathFinal(Exception __exception, CatalystBossDeath __state)
{
    if (__state == null) return __exception;
    catalystBossDeathScope = __state.Previous;
    var p = catalystInstance;
    if (p == null || !p.CatalystReady || __exception != null || !__state.Completed || __state.Source == null) return __exception;
    foreach (var crate in __state.Crates)
    {
        try
        {
            p.catalystBossCrates[crate] = new CatalystBossBirth { Source = __state.Source, Native = true };
            p.NextTick(() => p.CatalystFinishNativeBoss(crate, 0));
        }
        catch (Exception e) { p.PrintWarning("原生 Boss 已完成结算，材料追加排队失败：" + e.Message); }
    }
    return __exception;
}
private void CatalystObserveNativeBoss(LootContainer crate)
{
    if (!CatalystReady || !catalystSourcesReady) return;
    string source = CatalystBossSource(crate);
    var death = catalystBossDeathScope;
    if (source == null || death == null || death.Source != source || catalystBossCrates.ContainsKey(crate) || death.Crates.Contains(crate)) return;
    try
    {
        if (!CatalystBossUnclaimed(crate) || CatalystOtherBossScope() || !CatalystNativeBossCaller()) return;
        // Only this completed native OnDied may authorize its exact newborn boxes. Cancelled/throwing deaths never grant.
        death.Crates.Add(crate);
    }
    catch (Exception e) { PrintWarning("原生战斗箱来源验证失败，未追加材料：" + e.Message); }
}
private void CatalystFinishNativeBoss(LootContainer crate, int attempts)
{
    if (!CatalystReady || crate == null || crate.IsDestroyed) return;
    try
    {
        if (!CatalystBossWritable(crate)) return;
        if (!HarvestLootReady())
        {
            if (attempts < 60) timer.Once(0.5f, () => CatalystFinishNativeBoss(crate, attempts + 1));
            else PrintWarning("原生战斗箱追加跳过：BetterLoot 在 30 秒内未就绪。");
            return;
        }
        CatalystSettleBoss(crate);
    }
    catch (Exception e) { PrintWarning("原生战斗箱催化剂结算失败，保留原奖品：" + e.Message); }
}
private bool CatalystBossWritable(LootContainer crate)
{
    CatalystBossBirth birth;
    if (!catalystBossCrates.TryGetValue(crate, out birth) || CatalystBossSource(crate) != birth.Source) return false;
    return birth.Native ? CatalystBossUnclaimed(crate) : CatalystChallengeProof(crate, birth.Source, birth.EventId);
}
private bool CatalystSettleBoss(LootContainer crate)
{
    if (!CatalystReady || !CatalystBossWritable(crate) || !HarvestLootReady()) return false;
    string container = EntityKey(crate);
    if (string.IsNullOrEmpty(container)) return false;
    var rules = Rows("loot_container_rules").Where(row => B(row, "enabled", false) && CatalystPool(S(row, "pool_id")) &&
        S(row, "target_prefab").Equals(crate.PrefabName, StringComparison.OrdinalIgnoreCase) && LootLocation(crate, S(row, "location_kind"))).ToList();
    if (rules.Count == 0) return true;
    // These are sealed battle rewards, not a map container whose refill grants another generation.
    if (!catalystStore.Generations.ContainsKey(container)) catalystStore.Generations[container] = 1;
    foreach (var rule in rules)
    {
        string key = "boss:" + container + ":" + S(rule, "rule_id");
        CatalystReserve(key, S(rule, "pool_id"), F(rule, "chance"), 0, container, catalystStore.Generations[container]);
        CatalystDeliver(key);
    }
    return !catalystStorageFailed;
}
private void CatalystCloseBossReceipt(string key, CatalystReceipt receipt)
{
    Item held;
    // Missing materialized UIDs stay auditable; never create a replacement or infer that they vanished.
    if (receipt.State == "materialized" && !catalystHeldRewards.TryGetValue(key, out held)) return;
    receipt.State = "skipped"; SaveCatalystReceipt(key);
    if (!catalystStorageFailed && catalystHeldRewards.TryGetValue(key, out held))
    { held.Remove(); catalystHeldRewards.Remove(key); }
}
private JObject CatalystDraw(string poolId, float random)
{
    var pool = Rows("loot_pool_entries").Where(row => S(row, "pool_id") == poolId).ToList();
    float total = pool.Sum(row => F(row, "weight")), roll = Math.Min(0.999999f, Math.Max(0f, random)) * total;
    foreach (JObject row in pool) { roll -= F(row, "weight"); if (roll < 0f) return row; }
    return pool.LastOrDefault();
}
private void CatalystReserve(string key, string pool, float chance, ulong player, string container, long generation)
{
    if (!CatalystReady || catalystStore.Receipts.ContainsKey(key) || !CatalystPool(pool)) return;
    JObject selected = chance >= 1f || chance > 0f && UnityEngine.Random.value < chance ? CatalystDraw(pool, UnityEngine.Random.value) : null;
    catalystStore.Receipts[key] = new CatalystReceipt { ItemId = CatalystId, Amount = selected == null ? 0 : I(selected, "amount"),
        Player = player, Container = container, Generation = generation, State = selected == null ? "delivered" : "reserved" };
    SaveCatalystReceipt(key); // Losing rolls are persistent too; opening or reloading never redraws them.
}
private static void CatalystLootPre(LootContainer __instance, out CatalystLootCall __state)
{
    var p = catalystInstance;
    __state = p != null && p.CatalystReady && p.catalystSourcesReady && __instance != null && !__instance.IsDestroyed && __instance.inventory != null
        ? new CatalystLootCall { Container = __instance, HasInventory = true } : null;
}
private static void CatalystLootPost(CatalystLootCall __state, bool __runOriginal)
{
    var p = catalystInstance;
    if (p == null || !p.CatalystReady || !__runOriginal || __state == null || !__state.HasInventory || __state.Container.IsDestroyed) return;
    try { p.CatalystLootGeneration(__state.Container); }
    catch (Exception e) { p.PrintError("催化剂生成结算失败：" + e.Message); }
}
private void CatalystLootGeneration(LootContainer container)
{
    if (CatalystBossSource(container) != null || !CatalystNaturalMap(container)) return; // Boss rewards use their own exact producer, never map refill.
    string key = EntityKey(container); if (string.IsNullOrEmpty(key)) return;
    var rules = Rows("loot_container_rules").Where(row => B(row, "enabled", false) && CatalystPool(S(row, "pool_id")) &&
        S(row, "target_prefab").Equals(container.PrefabName, StringComparison.OrdinalIgnoreCase) && LootLocation(container, S(row, "location_kind"))).ToList();
    if (rules.Count == 0) return;
    long generation; catalystStore.Generations.TryGetValue(key, out generation); generation = checked(generation + 1);
    catalystStore.Generations[key] = generation;
    foreach (JObject rule in rules) CatalystReserve("crate:" + key + ":" + generation + ":" + S(rule, "rule_id"), S(rule, "pool_id"), F(rule, "chance"), 0, key, generation);
    NextTick(() => CatalystLootAvailable(container));
}
private static void CatalystHackPost(HackableLockedCrate __instance, bool __runOriginal)
{ if (__runOriginal && __instance.IsFullyHacked()) catalystInstance?.CatalystLootAvailable(__instance); }
private void CatalystLootAvailable(LootContainer container)
{
    if (container == null || container.IsDestroyed || !CatalystReady) return;
    string key = EntityKey(container);
    HashSet<string> keys;
    if (catalystPendingContainers.TryGetValue(key, out keys))
        foreach (string receiptKey in keys.Take(16).ToArray()) CatalystDeliver(receiptKey);
}
private void CatalystRetry()
{
    if (!CatalystReady) return;
    var clock = System.Diagnostics.Stopwatch.StartNew();
    int remaining = Math.Min(16, catalystPending.Count);
    while (remaining-- > 0 && catalystPending.First != null)
    {
        var node = catalystPending.First;
        catalystPending.RemoveFirst(); catalystPending.AddLast(node); // Rotate before delivery can remove it.
        CatalystReceipt receipt = catalystStore.Receipts[node.Value];
        if (receipt.State == "reserved" || catalystHeldRewards.ContainsKey(node.Value)) CatalystDeliver(node.Value);
        if (clock.Elapsed.TotalMilliseconds >= 2) break; // A single durable write remains non-preemptible.
    }
}
private void CatalystDeliver(string key)
{
    CatalystReceipt receipt;
    if (!CatalystReady || !catalystStore.Receipts.TryGetValue(key, out receipt) || receipt.Amount <= 0 || receipt.State == "delivered" || receipt.State == "superseded" || receipt.State == "skipped") return;
    BasePlayer player = null; LootContainer container = null;
    if (receipt.Player != 0)
    {
        player = BasePlayer.FindByID(receipt.Player);
        if (player == null || !player.IsConnected || player.IsDead() || player.inventory == null) return;
    }
    else
    {
        ulong containerId;
        container = ulong.TryParse(receipt.Container, NumberStyles.None, CultureInfo.InvariantCulture, out containerId)
            ? BaseNetworkable.serverEntities.Find(new NetworkableId(containerId)) as LootContainer : null;
        long current;
        if (container == null || container.IsDestroyed || !catalystStore.Generations.TryGetValue(receipt.Container, out current) || current != receipt.Generation)
        {
            // Refresh replaces the old native loot generation, so its undelivered receipt cannot leak into the next one.
            receipt.State = "superseded"; SaveCatalystReceipt(key);
            Item abandoned; if (!catalystStorageFailed && catalystHeldRewards.TryGetValue(key, out abandoned)) { abandoned.Remove(); catalystHeldRewards.Remove(key); }
            return;
        }
        if (container.inventory == null || !HarvestLootReady() || container is HackableLockedCrate locked && !locked.IsFullyHacked()) return;
        if (key.StartsWith("boss:", StringComparison.Ordinal) && !CatalystBossWritable(container))
        { CatalystCloseBossReceipt(key, receipt); return; }
        if (receipt.State == "reserved" && !CraftPlanAdd(CraftLayout(container.inventory), container.inventory, receipt.ItemId, receipt.Amount))
        { receipt.State = "skipped"; SaveCatalystReceipt(key); return; } // Whole reward cannot fit: skip once, never wait for players to clear a slot.

    }
    Item reward;
    if (!catalystHeldRewards.TryGetValue(key, out reward))
    {
        if (receipt.State != "reserved") return; // Ambiguous, missing UID: only manual recovery, never automatic duplication.
        try { reward = CreateCustom(receipt.ItemId, receipt.Amount); }
        catch (Exception e) { PrintWarning("催化剂待交付物品创建失败，保留原抽奖结果：" + key + " " + e.Message); return; }
        if (reward == null) return;
        catalystHeldRewards[key] = reward; receipt.RewardUid = reward.uid.ToString(); receipt.State = "materialized"; SaveCatalystReceipt(key);
        if (catalystStorageFailed) return;
    }
    try
    {
        bool delivered;
        if (player != null)
            delivered = RewardMoveToContainer(reward, player.inventory.containerMain, player) || RewardMoveToContainer(reward, player.inventory.containerBelt, player) ||
                reward.amount > 0 && reward.Drop(player.transform.position + Vector3.up * 0.25f, Vector3.zero) != null;
        else delivered = RewardMoveToContainer(reward, container.inventory, null);
        if (!delivered) return; // Keep the same actual item in escrow; never reroll or manufacture another one.
        receipt.State = "delivered"; catalystHeldRewards.Remove(key); SaveCatalystReceipt(key);
    }
    catch (Exception e) { PrintWarning("催化剂交付暂失败，保留原物品等待恢复：" + key + " " + e.Message); }
}
