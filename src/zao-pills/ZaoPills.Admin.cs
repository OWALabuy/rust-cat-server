// Administrator grants use the same items as gameplay; old test identities are retired.
private void NormalizeLegacyAdminItem(Item item)
{
    if (!configValid || item?.info == null || item.skin < 9200000000000000000UL) return;
    foreach (JObject row in items.Values)
    {
        if (S(row, "native_shortname") != item.info.shortname) continue;
        bool custom = S(row, "identity_kind") == "custom";
        ulong oldSkin = custom ? Skin(row) + 100000000000000000UL : 9250000000000000000UL + unchecked((uint)item.info.itemid);
        if (item.skin != oldSkin) continue;
        item.skin = Skin(row);
        item.name = custom ? S(row, "display_name") : null;
        item.MarkDirty();
        return;
    }
}
private void NormalizeLegacyAdminPlayer(BasePlayer player)
{
    if (player?.inventory == null) return;
    foreach (ItemContainer container in new[] { player.inventory.containerMain, player.inventory.containerBelt, player.inventory.containerWear })
        if (container != null) foreach (Item item in container.itemList.ToList()) NormalizeLegacyAdminItem(item);
}
private void NormalizeLegacyAdminInventory()
{
    foreach (BasePlayer player in BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList).Distinct()) NormalizeLegacyAdminPlayer(player);
    foreach (MixingTable table in BaseNetworkable.serverEntities.OfType<MixingTable>())
        if (table.inventory != null) foreach (Item item in table.inventory.itemList.ToList()) NormalizeLegacyAdminItem(item);
}
[ChatCommand("zaotest")]
private void AdminChat(BasePlayer player, string command, string[] args) { AdminCommand(player, args ?? new string[0]); }
[ConsoleCommand("zao.test")]
private void AdminConsole(ConsoleSystem.Arg arg)
{
    BasePlayer player = arg.Player();
    if (player == null) { arg.ReplyWith("zao.test 是游戏内管理员命令；只读运行状态请用 zao.status。"); return; }
    AdminCommand(player, arg.Args?.Select(value => value.ToString()).ToArray() ?? new string[0]);
}
[ConsoleCommand("zao.status")]
private void AdminStatus(ConsoleSystem.Arg arg)
{
    BasePlayer player = arg.Player(); if (player != null && !player.IsAdmin) return;
    arg.ReplyWith("ZaoPills ready=" + ready + " configValid=" + configValid + " coreStarted=" + coreStarted +
        " effectPatchesReady=" + effectPatchesReady + " HarvestReady=" + HarvestReady + " enabled=" + B(Settings, "enabled") +
        " sources=" + Rows("material_sources").Count(row => B(row, "enabled")) +
        " organTargets=" + Rows("organ_targets").Count(row => B(row, "enabled")) +
        " lootRules=" + Rows("loot_container_rules").Count(row => B(row, "enabled")) +
        " smokingProfiles=" + Rows("smoking_profiles").Count() +
        " durabilityReady=" + durabilityReady + " durabilityTargets=" + durabilityTargets.Count +
        " sleepBagReady=" + sleepBagReady +
        " smokingReady=" + smokingReady + " respawnReady=" + RespawnReady + " respawnPendingRefunds=" + respawnRefunds.Count +
        " respawnProfiles=" + Rows("respawn_profiles").Count() + " respawnReview=" + (respawnStore?.Players?.Values.Count(r => r != null && r.State == "review") ?? 0) +
        " harvestStorageFailed=" + harvestStorageFailed +
        " catalystSourcesReady=" + catalystSourcesReady + " catalystStorageFailed=" + catalystStorageFailed +
        " catalystSequence=" + (catalystStore?.Sequence ?? 0) + " catalystReceipts=" + (catalystStore?.Receipts.Count ?? 0) +
        " pickupRewards=" + Rows("pickup_reward_rules").Count(row => B(row, "enabled")));
}
[ConsoleCommand("zao.icons")]
private void AdminIcons(ConsoleSystem.Arg arg)
{
    BasePlayer caller = arg.Player();
    if (caller != null && !caller.IsAdmin) return;
    if (caller == null && arg.Connection != null && arg.Connection.authLevel < 2) return;
    if (!configValid || !coreStarted) { arg.ReplyWith("ZaoPills is not initialized; icons unchanged."); return; }
    if (arg.GetString(0, "") == "reload") { LoadLocalIcons(); RefreshPlayerItemIcons(); }
    int custom = 0, matched = 0;
    foreach (BasePlayer player in BasePlayer.activePlayerList)
    {
        if (player?.inventory == null) continue;
        foreach (ItemContainer container in new[] { player.inventory.containerMain, player.inventory.containerBelt, player.inventory.containerWear })
            if (container != null) foreach (Item item in container.itemList)
            {
                string id = ItemId(item); JObject row; uint crc;
                if (id == null || !items.TryGetValue(id, out row) || S(row, "identity_kind") != "custom") continue;
                custom++;
                if (iconCrcs.TryGetValue(S(row, "icon_key"), out crc) && item.iconImageId == crc) matched++;
            }
    }
    arg.ReplyWith("ZaoPills icons=" + iconCrcs.Count + "/" + items.Values.Select(row => S(row, "icon_key")).Where(key => key.Length > 0).Distinct().Count() +
        " activePlayers=" + BasePlayer.activePlayerList.Count + " customStacks=" + custom + " matchingIcons=" + matched + "; client rendering requires in-game verification.");
}
private void AdminCommand(BasePlayer player, string[] args)
{
    if (player == null || !player.IsAdmin) { if (player != null) Notice(player, "仅管理员可使用测试入口。"); return; }
    if (!configValid) { Notice(player, "当前没有完整有效配置，管理员发放关闭。"); return; }
    string action = args.Length == 0 ? "help" : args[0].ToLowerInvariant();
    if (action == "list")
    {
        foreach (var group in items.Values.OrderBy(row => S(row, "item_id")).Select(row => S(row, "item_id") + "：" + S(row, "display_name")).Select((text, index) => new { text, index }).GroupBy(x => x.index / 9))
            Notice(player, string.Join("\n", group.Select(x => x.text)));
        return;
    }
    if (action == "cleanup") { Notice(player, "现在发放的是正式道具，cleanup 已停用，不会删除物品或药效；药效请在背包菜单结束。"); return; }
    var grants = new Dictionary<string, int>(StringComparer.Ordinal);
    if (action == "give")
    {
        int amount = 1;
        if (args.Length < 2 || args.Length > 3 || !items.ContainsKey(args[1]) || args.Length == 3 && !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out amount) || amount < 1 || amount > 2000)
        { Notice(player, "用法：/zaotest give <item_id> [数量1～2000]，物品ID见 /zaotest list。"); return; }
        grants[args[1]] = amount;
    }
    else if (action == "kit")
    {
        string kind = args.Length > 1 ? args[1] : "materials";
        if (args.Length > 2 || kind != "materials" && kind != "drugs") { Notice(player, "用法：/zaotest kit materials 或 /zaotest kit drugs。"); return; }
        if (kind == "drugs")
        {
            foreach (JObject drug in drugs.Values) grants[S(drug, "item_id")] = 1;
            foreach (JObject smoke in Rows("smoking_profiles")) grants[S(smoke, "item_id")] = 1;
            foreach (JObject instant in Rows("respawn_profiles")) grants[S(instant, "item_id")] = 1;
        }
        else
        {
            foreach (string id in new[] { "plant_base.q1", "plant_base.q2", "plant_base.q3", "plant_base.q4" }) grants[id] = 64;
            grants["mineral_powder"] = 256; grants["bio_concentrate"] = 64; grants["blue_algae"] = 16;
            grants["ordinary_heart"] = 8; grants["strong_heart"] = 8; grants["cat_claw"] = 1;
            grants["mushroom"] = 16; grants["metal.fragments"] = 100; grants["metal.refined"] = 10;
            if (items.ContainsKey("neural_catalyst")) grants["neural_catalyst"] = 8;
            if (items.ContainsKey("cloth") && Rows("smoking_profiles").Any()) grants["cloth"] = 5000;
        }
    }
    else
    {
        Notice(player, "/zaotest list\n/zaotest give <item_id> [数量]\n/zaotest kit materials（默认）\n/zaotest kit drugs\n此入口直接发正式道具，与自然取得的物品相同。cleanup 已停用；需要结束药效请用背包药效菜单。"); return;
    }
    AdminGive(player, grants);
}
private sealed class AdminPlacement { public Item Item; public ItemContainer Container; public int Position; }
private void AdminGive(BasePlayer player, Dictionary<string, int> grants)
{
    if (!player.IsConnected || player.IsDead() || player.IsWounded() || player.inventory == null) { Notice(player, "请在存活且可操作背包时领取物品。"); return; }
    var free = new Queue<Tuple<ItemContainer, int>>();
    foreach (ItemContainer container in new[] { player.inventory.containerMain, player.inventory.containerBelt })
        for (int n = 0; n < container.capacity; n++) if (container.GetSlot(n) == null) free.Enqueue(Tuple.Create(container, n));
    var planned = new List<AdminPlacement>();
    try
    {
        foreach (var grant in grants)
        {
            Item sample = CreateCustom(grant.Key, 1); if (sample == null) throw new InvalidOperationException("道具无法构造：" + grant.Key);
            int limit = Math.Max(1, sample.MaxStackable()); sample.Remove(); int left = grant.Value;
            while (left > 0)
            {
                if (free.Count == 0) { Notice(player, "背包空格不足，本次未发放；请先清理后重试。本次不会掉地。"); return; }
                int amount = Math.Min(left, limit); Item item = CreateCustom(grant.Key, amount);
                if (item == null) throw new InvalidOperationException("道具无法构造：" + grant.Key);
                var slot = free.Dequeue(); planned.Add(new AdminPlacement { Item = item, Container = slot.Item1, Position = slot.Item2 }); left -= amount;
            }
        }
        foreach (AdminPlacement placement in planned)
            if (!placement.Item.MoveToContainer(placement.Container, placement.Position, false, false, player, false))
                throw new InvalidOperationException("物品移动被背包规则拒绝；本次已撤回。");
        Notice(player, "已发放 " + planned.Count + " 格正式物品。可按正常规则使用、制作和交易。");
        planned.Clear(); // Delivered items are retained. Failure/early return removes only this command's creations.
    }
    catch (Exception error) { Notice(player, error.Message); PrintWarning("Administrator item grant failed: " + error.GetType().Name); }
    finally { foreach (AdminPlacement placement in planned) placement.Item.Remove(); }
}

[ConsoleCommand("zao.clearinventory")]
private void AdminClearInventory(ConsoleSystem.Arg arg)
{
    BasePlayer caller = arg.Player();
    if (caller != null && !caller.IsAdmin) return;
    if (caller == null && arg.Connection != null && arg.Connection.authLevel < 2) return;
    BasePlayer target = caller;
    if (caller == null)
    {
        ulong id;
        if (!ulong.TryParse(arg.GetString(0, ""), NumberStyles.None, CultureInfo.InvariantCulture, out id))
        { arg.ReplyWith("Specify the authorized online player ID."); return; }
        target = BasePlayer.FindByID(id);
    }
    if (target == null || !target.IsConnected || target.inventory == null)
    { arg.ReplyWith("Target must be online; nothing removed."); return; }
    var containers = new[] { target.inventory.containerMain, target.inventory.containerBelt, target.inventory.containerWear };
    int removed = 0;
    foreach (ItemContainer container in containers.Where(container => container != null))
        foreach (Item item in container.itemList.ToList()) { item.Remove(); removed++; }
    foreach (ItemContainer container in containers.Where(container => container != null)) container.MarkDirty();
    target.SendNetworkUpdate();
    arg.ReplyWith("Cleared main/belt/wear: " + removed + " stacks; remaining=" + containers.Where(container => container != null).Sum(container => container.itemList.Count));
}
