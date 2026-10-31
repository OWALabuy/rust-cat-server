// Source-specific, wipe-scoped settlement. Unknown sources remain closed.
private static ZaoPills harvestInstance;
private Harmony harvestHarmony;
private HarvestData harvestData = new HarvestData();
private bool harvestDirty, harvestStorageFailed, harvestDirtyOverflow;
// At the original save boundary, commit only changed entity records. Overflow retains the old full-snapshot fallback.
private readonly HashSet<string> harvestDirtyEntities = new HashSet<string>();
private RecordJournal harvestJournal;
private string HarvestStatePath => System.IO.Path.Combine(Interface.Oxide.DataDirectory, "ZaoPills/harvesting.json");
private sealed class HarvestEntityRecord
{ public string[] Settled; public bool Cultivated; public CorpseSource Corpse; }
private readonly Dictionary<HitInfo, HarvestAttack> organAttacks = new Dictionary<HitInfo, HarvestAttack>();
private readonly Dictionary<string, OrganProgress> organProgress = new Dictionary<string, OrganProgress>();
private readonly Dictionary<ResourceDispenser, HarvestGather> activeGathers = new Dictionary<ResourceDispenser, HarvestGather>();
private readonly HashSet<string> pendingLoot = new HashSet<string>();
private sealed class HarvestData
{
    public int Version = 1;
    public long Sequence;
    public string Wipe;
    public HashSet<string> Settled = new HashSet<string>();
    public HashSet<string> Cultivated = new HashSet<string>();
    public Dictionary<string, CorpseSource> Corpses = new Dictionary<string, CorpseSource>();
}
private sealed class CorpseSource { public string Prefab; public bool Adult; public ulong Owner; }
private sealed class OrganProgress { public int Hits; public float LastHit; public BasePlayer Player; public BaseCombatEntity Target; }
private sealed class HarvestAttack { public BasePlayer Player; public BaseCombatEntity Target; public Item Tool; public JObject Rule; public bool HurtObserved; }
private sealed class HarvestGather { public BasePlayer Player; public HitInfo Hit; public BaseEntity Entity; public string Key; public string Prefab; public bool Natural; public ResourceDispenser.GatherType Kind; public float Before; public bool Yield; }
private sealed class PlantHarvest { public BasePlayer Player; public GrowableEntity Plant; public string Key; public int Quantity; public int Grade; public int Harvests; }
private sealed class CollectHarvest { public string Key; public bool Plant; }
// Exact native collectible prefabs, checked against the installed AssetSceneManifest.
// These are distinct from player-deployed GrowableEntity crops. No item-name inference.
private static readonly Dictionary<string, string> WildPlantCrops = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["assets/bundled/prefabs/autospawn/collectable/corn/corn-collectable.prefab"] = "corn",
    ["assets/bundled/prefabs/autospawn/collectable/potato/potato-collectable.prefab"] = "potato",
    ["assets/bundled/prefabs/autospawn/collectable/pumpkin/pumpkin-collectable.prefab"] = "pumpkin",
    ["assets/bundled/prefabs/autospawn/collectable/wheat/wheat-collectable.prefab"] = "wheat",
    ["assets/bundled/prefabs/autospawn/collectable/hemp/hemp-collectable.prefab"] = "cloth",
    ["assets/bundled/prefabs/autospawn/collectable/berry-red/berry-red-collectable.prefab"] = "red.berry",
    ["assets/bundled/prefabs/autospawn/collectable/berry-yellow/berry-yellow-collectable.prefab"] = "yellow.berry",
    ["assets/bundled/prefabs/autospawn/collectable/berry-white/berry-white-collectable.prefab"] = "white.berry",
    ["assets/bundled/prefabs/autospawn/collectable/berry-green/berry-green-collectable.prefab"] = "green.berry",
    ["assets/bundled/prefabs/autospawn/collectable/berry-blue/berry-blue-collectable.prefab"] = "blue.berry",
    ["assets/bundled/prefabs/autospawn/collectable/orchid/orchid-collectable.prefab"] = "orchid",
    ["assets/bundled/prefabs/autospawn/collectable/sunflower/sunflower-collectable.prefab"] = "sunflower",
    ["assets/bundled/prefabs/autospawn/collectable/rose/rose-collectable.prefab"] = "rose"
};
private sealed class FishHarvest { public Item Fish; public BasePlayer Player; public JObject Rule; public int Before; }
// Track only entities participating in this module, including persisted records restored at startup.
private readonly Dictionary<string, HashSet<string>> harvestSettledByEntity = new Dictionary<string, HashSet<string>>();
private readonly LinkedList<string> harvestTracked = new LinkedList<string>();
private readonly Dictionary<string, LinkedListNode<string>> harvestTrackedNodes = new Dictionary<string, LinkedListNode<string>>();
private readonly Dictionary<string, HashSet<string>> organProgressByEntity = new Dictionary<string, HashSet<string>>();
private readonly Dictionary<ulong, HashSet<string>> organProgressByPlayer = new Dictionary<ulong, HashSet<string>>();
private readonly LinkedList<string> organProgressSweep = new LinkedList<string>();
private readonly Dictionary<string, LinkedListNode<string>> organProgressSweepNodes = new Dictionary<string, LinkedListNode<string>>();
private void IndexOrganProgress(string key, ulong player, string entity)
{
    if (!organProgressSweepNodes.ContainsKey(key)) organProgressSweepNodes[key] = organProgressSweep.AddLast(key);
    if (!organProgressByEntity.TryGetValue(entity, out var entityKeys)) organProgressByEntity[entity] = entityKeys = new HashSet<string>();
    entityKeys.Add(key);
    if (!organProgressByPlayer.TryGetValue(player, out var playerKeys)) organProgressByPlayer[player] = playerKeys = new HashSet<string>();
    playerKeys.Add(key);
}
private string HarvestSettlementEntity(string key)
{
    int start = key.IndexOf(':'); if (start < 0) return "";
    int end = key.IndexOf(':', start + 1);
    return end < 0 ? key.Substring(start + 1) : key.Substring(start + 1, end - start - 1);
}
private void TrackHarvestEntity(string key)
{
    if (!string.IsNullOrEmpty(key) && !harvestTrackedNodes.ContainsKey(key)) harvestTrackedNodes[key] = harvestTracked.AddLast(key);
}
private void IndexHarvestSettlement(string key)
{
    string entity = HarvestSettlementEntity(key); if (string.IsNullOrEmpty(entity)) return;
    HashSet<string> keys;
    if (!harvestSettledByEntity.TryGetValue(entity, out keys)) harvestSettledByEntity[entity] = keys = new HashSet<string>();
    keys.Add(key); TrackHarvestEntity(entity);
}
private void RemoveHarvestSettlement(string key)
{
    harvestData.Settled.Remove(key);
    string entity = HarvestSettlementEntity(key); HashSet<string> keys;
    if (harvestSettledByEntity.TryGetValue(entity, out keys))
    { keys.Remove(key); if (keys.Count == 0) harvestSettledByEntity.Remove(entity); }
}
private void RebuildHarvestIndex()
{
    harvestSettledByEntity.Clear(); harvestTracked.Clear(); harvestTrackedNodes.Clear();
    if (harvestData == null) return;
    foreach (string key in harvestData.Settled) IndexHarvestSettlement(key);
    foreach (string key in harvestData.Cultivated) TrackHarvestEntity(key);
    foreach (string key in harvestData.Corpses.Keys) TrackHarvestEntity(key);
}
private void RemoveOrganProgress(string key)
{
    OrganProgress progress; HashSet<string> keys;
    if (!organProgress.TryGetValue(key, out progress)) return;
    int separator = key.IndexOf(':');
    string entity = separator < 0 ? "" : key.Substring(separator + 1);
    organProgress.Remove(key);
    if (organProgressSweepNodes.TryGetValue(key, out var node)) { organProgressSweep.Remove(node); organProgressSweepNodes.Remove(key); }
    if (organProgressByEntity.TryGetValue(entity, out keys))
    { keys.Remove(key); if (keys.Count == 0) organProgressByEntity.Remove(entity); }
    if (separator > 0 && ulong.TryParse(key.Substring(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var player) &&
        organProgressByPlayer.TryGetValue(player, out keys))
    { keys.Remove(key); if (keys.Count == 0) organProgressByPlayer.Remove(player); }
}
private void ClearOrganProgress()
{ organProgress.Clear(); organProgressByEntity.Clear(); organProgressByPlayer.Clear(); organProgressSweep.Clear(); organProgressSweepNodes.Clear(); }
private void ClearOrganEntity(string entity)
{
    HashSet<string> keys;
    if (organProgressByEntity.TryGetValue(entity, out keys)) foreach (string key in keys.ToArray()) RemoveOrganProgress(key);
}
private void InitHarvesting()
{
    harvestInstance = this;
    try
    {
        harvestData = System.IO.File.Exists(HarvestStatePath) ? JsonConvert.DeserializeObject<HarvestData>(System.IO.File.ReadAllText(HarvestStatePath)) : new HarvestData();
        ValidateHarvestData(); RebuildHarvestIndex();
        if (!string.IsNullOrEmpty(harvestData.Wipe)) OpenHarvestJournal();
    }
    catch (Exception e) { PrintWarning("Harvest state unreadable; sources disabled until corrected: " + e.Message); harvestData = null; }
}
private void StartHarvesting()
{
    if (harvestData == null) return;
    if (harvestData.Wipe != CurrentWipe) ResetHarvestState();
    if (harvestStorageFailed) return;
    harvestHarmony = new Harmony("kitty.zaopills.harvesting");
    HarvestPatch(typeof(GrowableEntity), "OnDeployed", null, nameof(HarvestDeployedPost));
    HarvestPatch(typeof(GrowableEntity), "PickFruit", nameof(HarvestPlantPre), nameof(HarvestPlantPost));
    HarvestPatch(typeof(CollectibleEntity), "DoPickup", nameof(HarvestCollectPre), nameof(HarvestCollectPost));
    HarvestPatch(typeof(ResourceDispenser), "DoGather", nameof(HarvestGatherPre), nameof(HarvestGatherPost));
    HarvestPatch(typeof(ItemModSwap), "DoAction", nameof(HarvestFishPre), nameof(HarvestFishPost));
    HarvestPatch(typeof(FreeableLootContainer), "Release", nameof(HarvestReleasePre), nameof(HarvestReleasePost));
    HarvestPatch(typeof(BaseCorpse), "ServerInitCorpse", null, nameof(HarvestCorpsePost));
    harvestHarmony.Patch(AccessTools.Method(typeof(BaseCombatEntity), "Hurt", new[] { typeof(HitInfo) }), postfix: new HarmonyMethod(typeof(ZaoPills), nameof(HarvestHurtPost)));
    HarvestPatch(typeof(BaseMelee), "DoAttackShared", nameof(HarvestAttackPre), nameof(HarvestAttackPost));
    HarvestPatch(typeof(BaseMelee), "GetAttackStats", null, nameof(HarvestAttackStatsPost));
    HarvestPatch(typeof(BaseMelee), "UpdateItemCondition", nameof(HarvestConditionPre), null);
    HarvestPatch(typeof(Rust.Ai.Gen2.Sheep), "WouldShear", nameof(HarvestShearPre), null);
    timer.Every(30f, () => { PruneHarvestData(); SaveHarvestState(); HarvestPrune(); });
    RebuildHarvestIndex(); PruneHarvestData();
    // Old corpses can be recovered only if their parent is still available. Missing shared NPC identity remains closed.
    foreach (BaseNetworkable entity in BaseNetworkable.serverEntities)
    {
        BaseCorpse corpse = entity as BaseCorpse;
        if (corpse != null && corpse.parentEnt != null) RecordCorpse(corpse, corpse.parentEnt);
    }
}
private void HarvestPatch(Type type, string name, string pre, string post)
{
    MethodInfo method = AccessTools.Method(type, name);
    if (method == null) { PrintWarning("Source API unavailable: " + type.Name + "." + name); return; }
    harvestHarmony.Patch(method, pre == null ? null : new HarmonyMethod(typeof(ZaoPills), pre), post == null ? null : new HarmonyMethod(typeof(ZaoPills), post));
}
private void StopHarvesting()
{
    try { SaveHarvestState(true); }
    finally
    {
        try { harvestHarmony?.UnpatchAll("kitty.zaopills.harvesting"); }
        finally { harvestInstance = null; activeGathers.Clear(); organAttacks.Clear(); ClearOrganProgress(); pendingLoot.Clear(); harvestSettledByEntity.Clear(); harvestTracked.Clear(); harvestTrackedNodes.Clear(); }
    }
}
private void ValidateHarvestData()
{
    if (harvestData == null || harvestData.Version != 1 || harvestData.Sequence < 0 || harvestData.Settled == null || harvestData.Cultivated == null || harvestData.Corpses == null)
        throw new InvalidOperationException("Invalid harvest state.");
    foreach (string key in harvestData.Settled)
        if (string.IsNullOrEmpty(HarvestSettlementEntity(key))) throw new InvalidOperationException("Invalid harvest settlement.");
}
private void OpenHarvestJournal()
{
    harvestJournal = new RecordJournal(System.IO.Path.Combine(Interface.Oxide.DataDirectory, "ZaoPills/harvesting.journal"), harvestData.Wipe, harvestData.Sequence, (entity, token) =>
    {
        ulong id; var record = token.ToObject<HarvestEntityRecord>();
        if (!ulong.TryParse(entity, out id) || id == 0 || record == null || record.Settled == null || record.Settled.Length > 256 ||
            record.Settled.Any(key => string.IsNullOrEmpty(key) || HarvestSettlementEntity(key) != entity)) throw new InvalidOperationException("Invalid harvest delta.");
        HarvestForgetEntity(entity);
        foreach (string key in record.Settled) { harvestData.Settled.Add(key); IndexHarvestSettlement(key); }
        if (record.Cultivated) harvestData.Cultivated.Add(entity);
        if (record.Corpse != null) harvestData.Corpses[entity] = record.Corpse;
        if (record.Settled.Length > 0 || record.Cultivated || record.Corpse != null) TrackHarvestEntity(entity);
    });
    harvestJournal.Checkpoint(sequence => { harvestData.Sequence = sequence; WriteJsonAtomically("ZaoPills/harvesting", harvestData); }, true);
    harvestDirty = false; harvestDirtyOverflow = false; harvestDirtyEntities.Clear();
}
private HarvestEntityRecord CurrentHarvestRecord(string entity)
{
    HashSet<string> keys; CorpseSource corpse;
    harvestSettledByEntity.TryGetValue(entity, out keys); harvestData.Corpses.TryGetValue(entity, out corpse);
    if (keys != null && keys.Count > 256) throw new InvalidOperationException("Harvest entity settlement limit exceeded.");
    return new HarvestEntityRecord { Settled = keys == null ? new string[0] : keys.ToArray(), Cultivated = harvestData.Cultivated.Contains(entity), Corpse = corpse };
}
private bool SaveHarvestEntity(string entity)
{
    if (harvestData == null || harvestStorageFailed || harvestJournal == null) return false;
    try
    {
        harvestJournal.Append(entity, CurrentHarvestRecord(entity));
        harvestDirtyEntities.Remove(entity);
        if (harvestDirtyEntities.Count == 0 && !harvestDirtyOverflow) harvestDirty = false;
        return true;
    }
    catch (Exception e) { harvestStorageFailed = true; PrintError("采集状态保存失败，材料来源已暂停：" + e.Message); return false; }
}
private void SaveHarvestState(bool force = false)
{
    if (harvestData == null || harvestStorageFailed || harvestJournal == null) return;
    if (!force && !harvestDirty && harvestDirtyEntities.Count == 0 && !harvestDirtyOverflow && harvestJournal.Bytes < 4L * 1024 * 1024) return;
    try
    {
        bool snapshot = force || harvestDirtyOverflow || harvestDirty && harvestDirtyEntities.Count == 0;
        if (!snapshot)
        {
            var entities = new List<string>(32);
            var batch = new Dictionary<string, object>();
            while (harvestDirtyEntities.Count > 0)
            {
                entities.Clear(); batch.Clear();
                foreach (string entity in harvestDirtyEntities)
                {
                    entities.Add(entity); batch.Add(entity, CurrentHarvestRecord(entity));
                    if (entities.Count == 32) break;
                }
                harvestJournal.Append(batch);
                foreach (string entity in entities) harvestDirtyEntities.Remove(entity);
            }
            snapshot = harvestJournal.Bytes >= 4L * 1024 * 1024;
        }
        if (snapshot) harvestJournal.Checkpoint(sequence => { harvestData.Sequence = sequence; WriteJsonAtomically("ZaoPills/harvesting", harvestData); }, force || harvestDirty);
        harvestDirty = false; harvestDirtyOverflow = false; harvestDirtyEntities.Clear();
    }
    catch (Exception e) { harvestStorageFailed = true; PrintError("采集状态合并失败，材料来源已暂停：" + e.Message); }
}
private void ResetHarvestState()
{
    if (harvestStorageFailed) return;
    harvestData = new HarvestData { Wipe = CurrentWipe }; harvestDirty = true; RebuildHarvestIndex(); ClearOrganProgress();
    try { OpenHarvestJournal(); }
    catch (Exception e) { harvestStorageFailed = true; PrintError("采集新档状态保存失败，材料来源已暂停：" + e.Message); }
}
private void HarvestPlayerDisconnected(BasePlayer p) { HarvestClearPlayer(p); }
private void HarvestPlayerDied(BasePlayer p) { HarvestClearPlayer(p); }
private void HarvestClearPlayer(BasePlayer p)
{
    if (p != null && organProgressByPlayer.TryGetValue(p.userID, out var keys))
        foreach (string key in keys.ToArray()) RemoveOrganProgress(key);
}
private void HarvestPrune()
{
    float now = Time.realtimeSinceStartup; float keep = F(Settings, "organ_progress_seconds", 300f);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    int remaining = Math.Min(128, organProgressSweep.Count);
    while (remaining-- > 0 && organProgressSweep.First != null)
    {
        var node = organProgressSweep.First;
        organProgressSweep.RemoveFirst(); organProgressSweep.AddLast(node);
        OrganProgress progress = organProgress[node.Value];
        if (now - progress.LastHit > keep || progress.Player == null || progress.Target == null ||
            progress.Player.IsWounded() || progress.Target.IsDead() || !CanHarvestEntity(progress.Player, progress.Target))
            RemoveOrganProgress(node.Value);
        if (watch.Elapsed.TotalMilliseconds >= 2) break;
    }
}
private bool HarvestReady => ready && harvestData != null && !harvestStorageFailed;
private bool HarvestOnce(string key)
{
    if (!HarvestReady || harvestData.Settled.Contains(key)) return false;
    harvestData.Settled.Add(key); IndexHarvestSettlement(key); harvestDirty = true;
    // Persist before delivering: crash recovery never blindly replays a previously settled reward.
    if (SaveHarvestEntity(HarvestSettlementEntity(key))) return true;
    RemoveHarvestSettlement(key); return false;
}
private List<JObject> SourceRules(string kind, string prefab)
{ return Rows("material_sources").Where(r => B(r, "enabled", true) && S(r, "event_kind") == kind && S(r, "target_key").Equals(prefab, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(S(r, "monument_key"))).ToList(); }
private bool NativeNatural(BaseEntity entity)
{
    if (entity == null || entity.OwnerID != 0) return false;
    Spawnable spawn = entity.GetComponent<Spawnable>();
    if (spawn != null && spawn.Population != null) return true;
    SpawnPointInstance point = entity.GetComponent<SpawnPointInstance>();
    if (point != null && HarvestMember(point, "parentSpawnPointUser") != null) return true;
    return false;
}
private static object HarvestMember(object obj, string key)
{
    if (obj == null) return null;
    FieldInfo field = AccessTools.Field(obj.GetType(), key);
    return field != null ? field.GetValue(obj) : AccessTools.Property(obj.GetType(), key)?.GetValue(obj, null);
}
private void SourceGive(BasePlayer player, JObject rule, string key, int multiplier = 1)
{
    if (player == null || player.IsNpc || !player.IsConnected || multiplier < 1 || !HarvestOnce(key)) return;
    float chance = F(rule, "chance", 1f);
    if (chance <= 0f || chance < 1f && UnityEngine.Random.value >= chance) return;
    GiveReward(player, S(rule, "item_id"), checked(I(rule, "amount") * multiplier));
}
private static void HarvestDeployedPost(GrowableEntity __instance, BasePlayer deployedBy, Item fromItem, bool __runOriginal)
{
    var p = harvestInstance;
    if (!__runOriginal || p == null || !p.HarvestReady || deployedBy == null || deployedBy.IsNpc || fromItem == null) return;
    p.harvestData.Cultivated.Add(p.EntityKey(__instance)); p.TrackHarvestEntity(p.EntityKey(__instance)); p.harvestDirty = true; p.SaveHarvestEntity(p.EntityKey(__instance));
}
private static void HarvestPlantPre(GrowableEntity __instance, BasePlayer player, bool eat, out PlantHarvest __state)
{
    __state = null; var p = harvestInstance;
    if (p == null || !p.HarvestReady || player == null || player.IsNpc || !player.IsConnected || __instance.Properties?.pickupItem == null ||
        __instance.State != PlantProperties.State.Ripe || !__instance.CanPick(player) || __instance.CurrentPickAmount <= 0 || !p.CanUseEntity(player, __instance)) return;
    string key = p.EntityKey(__instance); if (p.harvestData.Settled.Contains("plant:" + key)) return;
    JObject crop = p.Rows("crop_biomes").FirstOrDefault(r => S(r, "crop_id") == __instance.Properties.pickupItem.shortname);
    if (crop == null) return;
    int grade = 1; int quantity = I(p.Settings, "plant_base_amount", 2);
    bool planted = p.harvestData.Cultivated.Contains(key);
    if (planted)
    {
        // Unknown genes do not silently become H=0; a missing reference blocks this reward.
        if (__instance.Genes == null) { p.Notice(player, "植物基因暂无法读取，本次未结算药基。"); return; }
        int h = __instance.Genes.GetGeneTypeCount(GrowableGenetics.GeneType.Hardiness);
        if (h < 0 || h > 6) return;
        quantity += h * I(p.Settings, "plant_h_gene_bonus", 1);
        string biome = p.HarvestBiome(__instance.transform.position);
        grade = string.IsNullOrEmpty(biome) ? 1 : I(crop, biome + "_grade", 1);
    }
    else if (!p.NativeNatural(__instance))
    {
        // Installation/reload cannot infer an existing planted crop from OwnerID alone.
        p.Notice(player, "该株种植来源尚未确认；重新种下的新植株可正常产药基。"); return;
    }
    __state = new PlantHarvest { Player = player, Plant = __instance, Key = key, Quantity = quantity, Grade = grade,
        Harvests = (int)(HarvestMember(__instance, "harvests") ?? -1) };
}
private string HarvestBiome(Vector3 position)
{
    if (TerrainMeta.BiomeMap == null) return "";
    int value = TerrainMeta.BiomeMap.GetBiomeMaxType(position);
    string biome = ((TerrainBiome.Enum)value).ToString();
    if (biome == "Arid") return "desert";
    if (biome == "Arctic") return "snow";
    if (biome == "Temperate" || biome == "Tundra") return "green";
    if (biome == "Jungle") return "jungle";
    return "";
}
private static void HarvestPlantPost(GrowableEntity __instance, PlantHarvest __state, bool __runOriginal)
{
    var p = harvestInstance;
    if (!__runOriginal || p == null || __state == null) return;
    int after = (int)(HarvestMember(__instance, "harvests") ?? -1);
    if (after <= __state.Harvests || !p.HarvestOnce("plant:" + __state.Key)) return;
    p.GiveReward(__state.Player, "plant_base.q" + __state.Grade, __state.Quantity);
}
private static void HarvestCollectPre(CollectibleEntity __instance, BasePlayer reciever, out CollectHarvest __state)
{
    __state = null; var p = harvestInstance;
    if (p == null || !p.HarvestReady || reciever == null || reciever.IsNpc || !reciever.IsConnected || !p.NativeNatural(__instance) || __instance.itemList == null ||
        __instance.itemList.Length == 0 || !p.CanUseEntity(reciever, __instance)) return;
    string key = p.EntityKey(__instance); if (string.IsNullOrEmpty(key)) return;
    string crop;
    bool plant = WildPlantCrops.TryGetValue(__instance.PrefabName, out crop) && p.Rows("crop_biomes").Any(row => S(row, "crop_id") == crop);
    __state = new CollectHarvest { Key = key, Plant = plant }; p.TrackHarvestEntity(key);
}
private static void HarvestCollectPost(CollectibleEntity __instance, BasePlayer reciever, CollectHarvest __state, bool __runOriginal)
{
    var p = harvestInstance;
    if (!__runOriginal || p == null || __state == null || __instance.itemList != null) return;
    foreach (JObject rule in p.SourceRules("ground_collect", __instance.PrefabName))
        p.SourceGive(reciever, rule, "collect:" + __state.Key + ":" + S(rule, "rule_id"));
    // Native pickup (including direct eating) clears itemList only after giving its outputs.
    if (__state.Plant && reciever != null && reciever.IsConnected && !reciever.IsNpc && p.HarvestOnce("plant:" + __state.Key))
        p.GiveReward(reciever, "plant_base.q1", I(p.Settings, "plant_base_amount", 2));
}
private static void HarvestGatherPre(ResourceDispenser __instance, HitInfo info, out HarvestGather __state)
{
    __state = null; var p = harvestInstance;
    if (p == null || !p.HarvestReady || info == null || info.InitiatorPlayer == null || !(info.Weapon is BaseMelee) || !info.CanGather || info.DidGather) return;
    BaseEntity entity = __instance.GetComponent<BaseEntity>(); BasePlayer player = info.InitiatorPlayer;
    // ResourceEntity (including ore) inherits BaseEntity directly, unlike animals/corpses.
    if (entity == null || !p.CanHarvestEntity(player, entity)) return;
    CorpseSource origin;
    if (p.harvestData.Corpses.TryGetValue(p.EntityKey(entity), out origin) && origin.Owner != 0 && origin.Owner != player.userID &&
        !(player.currentTeam != 0 && RelationshipManager.ServerInstance.FindTeam(player.currentTeam)?.members.Contains(origin.Owner) == true)) return;
    __state = new HarvestGather { Player = player, Hit = info, Entity = entity, Key = p.EntityKey(entity), Prefab = entity.PrefabName, Natural = p.NativeNatural(entity), Kind = __instance.gatherType, Before = __instance.fractionRemaining };
    p.activeGathers[__instance] = __state; p.TrackHarvestEntity(__state.Key);
}
// Post hooks are emitted only after the native cancellation point. Merely swinging or destroying ore does not count as yield.
private void OnDispenserGathered(ResourceDispenser dispenser, BasePlayer player, Item item) { HarvestObservedYield(dispenser, player, item); }
private void OnDispenserBonusReceived(ResourceDispenser dispenser, BasePlayer player, Item item) { HarvestObservedYield(dispenser, player, item); }
private void HarvestObservedYield(ResourceDispenser dispenser, BasePlayer player, Item item)
{
    HarvestGather context;
    if (HarvestReady && item != null && item.amount > 0 && !IsCustom(item) && activeGathers.TryGetValue(dispenser, out context) && context.Player == player)
        context.Yield = true;
}
private static void HarvestGatherPost(ResourceDispenser __instance, HarvestGather __state, bool __runOriginal)
{
    var p = harvestInstance; HarvestGather active; HarvestGather context = __state;
    // Native DoGather re-enters itself via ResourceEntity.OnAttacked with CanGather=false.
    // That nested invocation must never remove or settle the successful outer hit.
    if (p == null || context == null) return;
    if (p.activeGathers.TryGetValue(__instance, out active) && ReferenceEquals(active, context)) p.activeGathers.Remove(__instance);
    if (!__runOriginal || !context.Yield || !context.Hit.DidGather) return;
    string key = context.Key;
    if (context.Kind == ResourceDispenser.GatherType.Ore && context.Natural)
    {
        float progress = 1f - __instance.fractionRemaining;
        foreach (JObject rule in p.SourceRules("node_stage", context.Prefab))
            if (progress + 0.0001f >= F(rule, "progress_threshold") && 1f - context.Before < F(rule, "progress_threshold")) p.SourceGive(context.Player, rule, "node:" + key + ":" + S(rule, "rule_id"));
    }
    else if (context.Kind == ResourceDispenser.GatherType.Flesh)
    {
        CorpseSource source; string prefab = context.Prefab;
        if (p.harvestData.Corpses.TryGetValue(key, out source) && p.SourceRules("corpse_harvest", prefab).Count == 0) prefab = source.Prefab;
        foreach (JObject rule in p.SourceRules("corpse_harvest", prefab))
        {
            if (B(rule, "adult_only") && (source == null || !source.Adult)) continue;
            p.SourceGive(context.Player, rule, "corpse:" + key);
        }
    }
}
private static void HarvestCorpsePost(BaseCorpse __instance, BaseEntity pr, bool __runOriginal)
{ if (__runOriginal) harvestInstance?.RecordCorpse(__instance, pr); }
private void RecordCorpse(BaseCorpse corpse, BaseEntity parent)
{
    if (!HarvestReady || corpse == null || parent == null) return;
    bool adult = !(parent is Rust.Ai.Gen2.LivestockAnimal animal) || animal.IsAdult();
    // Snapshot the dying parent now: native corpse initialization may precede assigning the corpse net ID.
    var source = new CorpseSource { Prefab = parent.PrefabName, Adult = adult, Owner = parent.OwnerID };
    if (string.IsNullOrEmpty(EntityKey(corpse))) { NextTick(() => StoreCorpseSource(corpse, source)); return; }
    StoreCorpseSource(corpse, source);
}
private void StoreCorpseSource(BaseCorpse corpse, CorpseSource source)
{
    if (!HarvestReady || corpse == null || corpse.IsDestroyed) return;
    string key = EntityKey(corpse); if (string.IsNullOrEmpty(key)) return;
    if (harvestData.Corpses.TryGetValue(key, out var existing) && existing != null && existing.Prefab == source.Prefab && existing.Adult == source.Adult && existing.Owner == source.Owner) return;
    harvestData.Corpses[key] = source; TrackHarvestEntity(key); harvestDirty = true; SaveHarvestEntity(key);
}
private static void HarvestFishPre(ItemModSwap __instance, Item item, BasePlayer player, out FishHarvest __state)
{
    __state = null; var p = harvestInstance;
    if (p == null || !p.HarvestReady || item == null || player == null || player.IsNpc || !player.IsConnected ||
        item.GetOwnerPlayer() != player || p.IsCustom(item)) return;
    JObject rule = p.SourceRules("fish_gut", item.info.shortname).SingleOrDefault();
    if (rule != null) __state = new FishHarvest { Fish = item, Player = player, Before = item.amount, Rule = rule };
}
private static void HarvestFishPost(FishHarvest __state, bool __runOriginal)
{
    var p = harvestInstance; if (!__runOriginal || p == null || __state == null) return;
    int consumed = __state.Before - Math.Max(0, __state.Fish.amount);
    float chance = F(__state.Rule, "chance", 1f);
    int awardedFish = 0;
    if (chance >= 1f) awardedFish = consumed;
    else if (chance > 0f) for (int n = 0; n < consumed; n++) if (UnityEngine.Random.value < chance) awardedFish++;
    if (awardedFish > 0) p.GiveReward(__state.Player, S(__state.Rule, "item_id"), checked(awardedFish * I(__state.Rule, "amount")));
}
private object HarvestItemAction(Item item, string action, BasePlayer player) { return null; } // Native swap patch confirms consumption.
private static void HarvestReleasePre(FreeableLootContainer __instance, BasePlayer ply, out bool __state)
{
    var p = harvestInstance;
    __state = p != null && p.HarvestReady && ply != null && !ply.IsNpc && p.NativeNatural(__instance) && __instance.IsTiedDown() && p.CanUseEntity(ply, __instance);
}
private static void HarvestReleasePost(FreeableLootContainer __instance, BasePlayer ply, bool __state, bool __runOriginal)
{
    var p = harvestInstance;
    if (!__runOriginal || p == null || !__state || __instance.IsTiedDown()) return;
    foreach (JObject rule in p.SourceRules("underwater_untie", __instance.PrefabName)) p.SourceGive(ply, rule, "untie:" + p.EntityKey(__instance));
}
private JObject OrganRule(BaseCombatEntity target)
{
    if (target == null || target is BasePlayer player && !player.IsNpc) return null;
    return Rows("organ_targets").FirstOrDefault(r => B(r, "enabled", true) && S(r, "target_prefab").Equals(target.PrefabName, StringComparison.OrdinalIgnoreCase));
}
private static void HarvestAttackPre(BaseMelee __instance, HitInfo info)
{
    var p = harvestInstance; if (p == null || !p.HarvestReady || info == null || !info.DidHit) return;
    Item tool = HarvestOwnerItem(__instance); BasePlayer player = info.InitiatorPlayer; BaseCombatEntity target = info.HitEntity as BaseCombatEntity;
    if (tool == null || !p.Matches(tool, "cat_claw") || player == null || player.IsNpc || !player.IsConnected || player.IsDead() || player.IsWounded() ||
        target == null || target.IsDead() || player.GetActiveItem() != tool || tool.condition < F(p.Settings, "tool_hit_condition_cost", 1f)) return;
    JObject rule = p.OrganRule(target); if (rule == null) return;
    if (B(rule, "adult_only") && (!(target is Rust.Ai.Gen2.LivestockAnimal animal) || !animal.IsAdult())) return;
    if (!p.CanHarvestEntity(player, target))
    { p.RemoveOrganProgress(player.userID + ":" + p.EntityKey(target)); return; }
    p.organAttacks[info] = new HarvestAttack { Player = player, Target = target, Tool = tool, Rule = rule };
}
private static void HarvestAttackStatsPost(BaseMelee __instance, HitInfo info)
{
    var p = harvestInstance; if (p == null || !p.HarvestReady || info == null || !p.Matches(HarvestOwnerItem(__instance), "cat_claw")) return;
    BaseCombatEntity target = info.HitEntity as BaseCombatEntity;
    if (target != null && !target.IsDead() && p.OrganRule(target) != null)
    { info.damageTypes.Clear(); info.CanGather = false; } // Leave Hurt/AI path intact; native weapon reach and cadence remain authoritative.
}
private static void HarvestHurtPost(BaseCombatEntity __instance, HitInfo info, bool __runOriginal)
{
    var p = harvestInstance; HarvestAttack attack;
    if (__runOriginal && p != null && info != null && p.organAttacks.TryGetValue(info, out attack) && attack.Target == __instance) attack.HurtObserved = true;
}
private static bool HarvestConditionPre(BaseMelee __instance, HitInfo info)
{
    var p = harvestInstance;
    if (p == null || !p.HarvestReady || info == null || !p.Matches(HarvestOwnerItem(__instance), "cat_claw")) return true;
    BaseCombatEntity target = info.HitEntity as BaseCombatEntity;
    // Live whitelist contacts are charged once by our successful operation, never vanilla damage-absorption wear.
    return target == null || target.IsDead() || p.OrganRule(target) == null;
}
private static bool HarvestShearPre(Rust.Ai.Gen2.Sheep __instance, HitInfo info, ref bool __result)
{
    var p = harvestInstance;
    if (p == null || !p.HarvestReady || info == null || !(info.Weapon is BaseMelee melee) || !p.Matches(HarvestOwnerItem(melee), "cat_claw")) return true;
    __result = false; return false;
}
private static void HarvestAttackPost(BaseMelee __instance, HitInfo info, bool __runOriginal)
{
    var p = harvestInstance; HarvestAttack attack;
    if (p == null || info == null || !p.organAttacks.TryGetValue(info, out attack)) return;
    p.organAttacks.Remove(info);
    if (!__runOriginal || !attack.HurtObserved || attack.Target.IsDestroyed || attack.Target.IsDead()) return;
    if (!p.CanHarvestEntity(attack.Player, attack.Target))
    { p.RemoveOrganProgress(attack.Player.userID + ":" + p.EntityKey(attack.Target)); return; }
    string entity = p.EntityKey(attack.Target); string key = attack.Player.userID + ":" + entity;
    if (p.harvestData.Settled.Contains("organ:" + entity)) return;
    OrganProgress progress; float now = Time.realtimeSinceStartup;
    if (!p.organProgress.TryGetValue(key, out progress) || now - progress.LastHit > F(p.Settings, "organ_progress_seconds", 300f))
    {
        p.organProgress[key] = progress = new OrganProgress { Player = attack.Player, Target = attack.Target };
        p.IndexOrganProgress(key, attack.Player.userID, entity);
    }
    progress.LastHit = now; progress.Hits++;
    attack.Tool.LoseCondition(F(p.Settings, "tool_hit_condition_cost", 1f));
    int required = I(attack.Rule, "required_hits");
    p.Notice(attack.Player, S(p.items[S(attack.Rule, "heart_item_id")], "display_name") + "：" + progress.Hits + "/" + required);
    if (progress.Hits < required) return;
    if (!p.HarvestOnce("organ:" + entity)) return;
    p.ClearOrganEntity(entity);
    // Die uses the native corpse path without introducing a damaging PVE bypass against another entity.
    attack.Target.Die(new HitInfo(attack.Player, attack.Target, Rust.DamageType.Generic, 0f));
    p.GiveReward(attack.Player, S(attack.Rule, "heart_item_id"), 1);
}
private void OnEntitySpawned(BaseNetworkable entity)
{
    // New source identities are evaluated by their own native completion paths; do not grant items here.
    LootContainer loot = entity as LootContainer;
    if (loot != null) CatalystObserveNativeBoss(loot);
    if (loot != null && HarvestReady) NextTick(() => ScheduleLootAddition(loot));
}
private void OnLootSpawn(LootContainer container) { if (HarvestReady) ScheduleLootAddition(container); }
private void ScheduleLootAddition(LootContainer container)
{
    if (container == null || container.IsDestroyed || !NativeNatural(container)) return;
    string key = EntityKey(container); if (harvestData.Settled.Contains("loot:" + key) || !pendingLoot.Add(key)) return;
    NextTick(() => FinishLootAddition(container, key, 0));
}
private bool HarvestLootReady()
{
    if (BetterLoot == null) return true;
    if (!BetterLoot.IsLoaded) return false;
    FieldInfo field = AccessTools.Field(BetterLoot.GetType(), "Initialized");
    return field != null && field.IsStatic && field.GetValue(null) is bool initialized && initialized;
}
private void FinishLootAddition(LootContainer container, string key, int attempts)
{
    if (!HarvestReady || container == null || container.IsDestroyed) { pendingLoot.Remove(key); return; }
    if (!HarvestLootReady())
    {
        if (attempts < 60) timer.Once(0.5f, () => FinishLootAddition(container, key, attempts + 1));
        else { pendingLoot.Remove(key); PrintWarning("Extra loot skipped: BetterLoot readiness unavailable after 30 seconds for " + key); }
        return;
    }
    pendingLoot.Remove(key); AddLoot(container, key);
}
private bool LootLocation(LootContainer container, string kind)
{
    if (kind == "any") return true;
    if (kind == "road")
    {
        if (container.SpawnType != LootContainer.spawnType.ROADSIDE || TerrainMeta.Path == null) return false;
        var monuments = HarvestMember(TerrainMeta.Path, "Monuments") as IEnumerable<MonumentInfo>;
        if (monuments == null) return false;
        foreach (MonumentInfo monument in monuments)
            if (monument != null && monument.Bounds.Contains(monument.transform.InverseTransformPoint(container.transform.position))) return false;
        return true;
    }
    return false;
}
private void AddLoot(LootContainer container, string key)
{
    var rules = Rows("loot_container_rules").Where(r => B(r, "enabled", true) && !CatalystPool(S(r, "pool_id")) && S(r, "target_prefab").Equals(container.PrefabName, StringComparison.OrdinalIgnoreCase) && LootLocation(container, S(r, "location_kind"))).ToList();
    if (rules.Count != 1) { if (rules.Count > 1) PrintWarning("Overlapping loot source disabled: " + container.PrefabName); return; }
    JObject rule = rules[0];
    if (!HarvestOnce("loot:" + key)) return;
    float chance = F(rule, "chance");
    if (chance <= 0f || chance < 1f && UnityEngine.Random.value >= chance) return;
    List<JObject> pool = Rows("loot_pool_entries").Where(r => S(r, "pool_id") == S(rule, "pool_id")).ToList();
    if (S(rule, "selection_mode") == "weighted_one")
    {
        float total = pool.Sum(r => F(r, "weight")), roll = UnityEngine.Random.value * total;
        JObject chosen = null;
        foreach (JObject entry in pool) { roll -= F(entry, "weight"); if (roll <= 0f) { chosen = entry; break; } }
        if (chosen == null) chosen = pool.LastOrDefault();
        pool = chosen == null ? new List<JObject>() : new List<JObject> { chosen };
    }
    var layout = CraftLayout(container.inventory);
    foreach (JObject entry in pool)
        if (!CraftPlanAdd(layout, container.inventory, S(entry, "item_id"), I(entry, "amount"))) return; // Full bundle skipped, vanilla contents preserved.
    try { CraftCommitLayout(container.inventory, layout, new List<CraftHeld>(), true); }
    catch (Exception e) { PrintWarning("Extra loot rejected; original contents preserved: " + e.Message); }
}

private static readonly MethodInfo HarvestOwnerItemMethod = AccessTools.Method(typeof(HeldEntity), "GetOwnerItem");
private static Item HarvestOwnerItem(HeldEntity held) { return held == null ? null : HarvestOwnerItemMethod?.Invoke(held, null) as Item; }

private void OnEntityKill(BaseNetworkable entity)
{
    if (entity is LootContainer loot) catalystBossCrates.Remove(loot);
    if (harvestData == null) return;
    string key = EntityKey(entity); if (string.IsNullOrEmpty(key)) return;
    if (!harvestTrackedNodes.ContainsKey(key) && !pendingLoot.Contains(key) && !organProgressByEntity.ContainsKey(key)) return;
    // A final native gather may still add a settlement in this same call stack.
    NextTick(() => HarvestForgetEntity(key));
}
private void HarvestForgetEntity(string entityKey)
{
    if (harvestData == null) return;
    bool changed = false; HashSet<string> keys;
    if (harvestSettledByEntity.TryGetValue(entityKey, out keys))
    {
        foreach (string key in keys) changed |= harvestData.Settled.Remove(key);
        harvestSettledByEntity.Remove(entityKey);
    }
    changed |= harvestData.Cultivated.Remove(entityKey);
    changed |= harvestData.Corpses.Remove(entityKey);
    pendingLoot.Remove(entityKey); ClearOrganEntity(entityKey);
    LinkedListNode<string> node;
    if (harvestTrackedNodes.TryGetValue(entityKey, out node))
    { harvestTracked.Remove(node); harvestTrackedNodes.Remove(entityKey); }
    if (changed)
    {
        harvestDirty = true;
        if (harvestDirtyEntities.Count < 256) harvestDirtyEntities.Add(entityKey);
        else if (!harvestDirtyEntities.Contains(entityKey)) harvestDirtyOverflow = true;
    }
}
private void PruneHarvestData()
{
    if (harvestData == null) return;
    var watch = System.Diagnostics.Stopwatch.StartNew();
    int remaining = Math.Min(128, harvestTracked.Count);
    while (remaining-- > 0 && harvestTracked.First != null)
    {
        var node = harvestTracked.First;
        harvestTracked.RemoveFirst(); harvestTracked.AddLast(node);
        ulong id;
        if (!ulong.TryParse(node.Value, NumberStyles.None, CultureInfo.InvariantCulture, out id) ||
            BaseNetworkable.serverEntities.Find(new NetworkableId(id)) == null) HarvestForgetEntity(node.Value);
        if (watch.Elapsed.TotalMilliseconds >= 2) break;
    }
}
