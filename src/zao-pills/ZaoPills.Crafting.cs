// Independent implementation. Native inventories remain the source of truth.
private const string CraftUi = "ZaoPills.Craft";
private const string CraftEntryUi = "ZaoPills.CraftEntry";
private readonly Dictionary<ulong, MixingTable> craftStations = new Dictionary<ulong, MixingTable>();
private readonly Dictionary<ulong, string> craftSelections = new Dictionary<ulong, string>();
private readonly HashSet<string> craftLocks = new HashSet<string>();
private Harmony craftHarmony;
private static ZaoPills craftInstance;
private void InitCrafting() { craftInstance = this; }
private void StartCrafting()
{
    craftHarmony = new Harmony("kitty.zaopills.crafting");
    craftHarmony.Patch(AccessTools.Method(typeof(MixingTable), "CanAcceptItem"), prefix: new HarmonyMethod(typeof(ZaoPills), nameof(CraftAcceptPrefix)));
    craftHarmony.Patch(AccessTools.Method(typeof(MixingTable), "StartMixing"), prefix: new HarmonyMethod(typeof(ZaoPills), nameof(CraftNativeStartPrefix)));
}
private void StopCrafting()
{
    foreach (BasePlayer p in BasePlayer.activePlayerList) CloseCraft(p);
    craftHarmony?.UnpatchAll("kitty.zaopills.crafting"); craftInstance = null; craftLocks.Clear();
}
private bool CraftStationItem(Item item)
{
    if (IsCustom(item)) return true;
    string id = ItemId(item);
    // Native recipe ingredients (e.g. mushroom/metal fragments) also belong in the station.
    // Resolve the complete configured identity: a similarly skinned native item is not a substitute.
    return id != null && Rows("recipe_inputs").Any(row =>
        recipeDefs.ContainsKey(S(row, "recipe_id")) && S(row, "input_item_id") == id);
}
private static bool CraftAcceptPrefix(MixingTable __instance, BasePlayer player, Item item, ref bool __result)
{
    if (craftInstance == null || !craftInstance.ready || __instance == null || !craftInstance.CraftStationItem(item)) return true;
    // Override only the native recipe dictionary test, never ItemContainer acceptance or Carbon hooks.
    // Automated filling has no player argument and is already authorized by CraftSession.
    __result = !__instance.IsOn() && (player == null || craftInstance.CanUseEntity(player, __instance)); return false;
}
private static bool CraftNativeStartPrefix(MixingTable __instance)
{
    return craftInstance == null || !__instance.inventory.itemList.Any(craftInstance.IsCustom);
}
private void OnLootEntity(BasePlayer player, BaseEntity entity)
{
    MixingTable station = entity as MixingTable;
    if (!ready || station == null || !CanUseEntity(player, station)) return;
    craftStations[player.userID] = station;
    NextTick(() => { if (CraftSession(player, station)) ShowCraftEntry(player); });
}
private void OnLootEntityEnd(BasePlayer player, BaseCombatEntity entity) { CloseCraft(player); }
private void CraftPlayerDisconnected(BasePlayer p) { CloseCraft(p); }
private void CraftPlayerDied(BasePlayer p) { CloseCraft(p); }
private void CloseCraft(BasePlayer player)
{
    if (player == null) return;
    CuiHelper.DestroyUi(player, CraftUi); CuiHelper.DestroyUi(player, CraftEntryUi);
    craftStations.Remove(player.userID); craftSelections.Remove(player.userID);
}
private bool CraftSession(BasePlayer p, MixingTable s)
{
    return ready && p != null && p.IsConnected && !p.IsDead() && !p.IsWounded() && s != null && !s.IsDestroyed &&
        p.inventory?.loot != null && p.inventory.loot.entitySource == s && p.inventory.loot.containers.Contains(s.inventory) &&
        Vector3.Distance(p.eyes.position, s.transform.position) <= 3f && s.IsVisible(p.eyes.position, 3f) && CanUseEntity(p, s);
}
private void ShowCraftEntry(BasePlayer p)
{
    CuiHelper.DestroyUi(p, CraftEntryUi);
    var ui = new CuiElementContainer();
    ui.Add(new CuiButton { Button = { Command = "zao.craft open", Color = "0.23 0.4 0.3 0.95" },
        RectTransform = { AnchorMin = "0.025 0.88", AnchorMax = "0.025 0.88", OffsetMin = "0 0", OffsetMax = "132 26" }, Text = { Text = "化学极乐", FontSize = 16, Align = TextAnchor.MiddleCenter } }, "Overlay", CraftEntryUi);
    CuiHelper.AddUi(p, ui);
}
private string CraftFamily(JObject recipe)
{
    JObject row; string output = S(recipe, "output_item_id");
    if (!items.TryGetValue(output, out row)) return "工具";
    return S(row, "menu_family", output.Split('.')[0]);
}
[ConsoleCommand("zao.craft")]
private void CraftCommand(ConsoleSystem.Arg arg)
{
    BasePlayer p = arg.Player(); MixingTable s;
    if (p == null || !craftStations.TryGetValue(p.userID, out s) || !CraftSession(p, s)) { if (p != null) CloseCraft(p); return; }
    string action = arg.GetString(0, "open"), id = arg.GetString(1, "");
    if (action == "close") { CuiHelper.DestroyUi(p, CraftUi); ShowCraftEntry(p); return; }
    JObject recipe;
    if (action == "select" && recipeDefs.TryGetValue(id, out recipe)) { craftSelections[p.userID] = id; ShowCraft(p); return; }
    if (action == "fill" || action == "make")
    {
        if (!recipeDefs.TryGetValue(id, out recipe)) return;
        bool maximum = action == "fill" ? arg.GetString(2, "") == "max" || p.serverInput.IsDown(BUTTON.SPRINT) : arg.GetString(2, "1") == "max";
        string key = EntityKey(s);
        if (!craftLocks.Add(key)) return;
        try
        {
            if (s.IsOn()) { Notice(p, "调制台正在调制，请先停止。"); return; }
            if (action == "fill") CraftFill(p, s, recipe, maximum); else CraftMake(p, s, recipe, maximum);
        }
        catch (Exception e) { PrintError("Craft operation failed: " + e); Notice(p, "操作失败，已恢复材料。"); }
        finally { craftLocks.Remove(key); }
    }
    ShowCraft(p);
}
// The native inventory begins below this upper-left workspace; the station stays on the right.
// Keep a fixed canvas-unit height and square icons instead of stretching content with screen aspect.
private void ShowCraft(BasePlayer p)
{
    CuiHelper.DestroyUi(p, CraftUi); CuiHelper.DestroyUi(p, CraftEntryUi);
    List<JObject> recipes = recipeDefs.Values.OrderBy(r => S(r, "recipe_id")).ToList();
    if (recipes.Count == 0) { ShowCraftEntry(p); return; }
    string selected;
    if (!craftSelections.TryGetValue(p.userID, out selected) || !recipeDefs.ContainsKey(selected)) selected = S(recipes[0], "recipe_id");
    craftSelections[p.userID] = selected;
    JObject chosen = recipeDefs[selected]; string family = CraftFamily(chosen);
    var ui = new CuiElementContainer();
    ui.Add(new CuiPanel { Image = { Color = "0.065 0.085 0.085 0.98" }, CursorEnabled = true,
        RectTransform = { AnchorMin = "0.025 0.52", AnchorMax = "0.635 0.52", OffsetMin = "0 0", OffsetMax = "0 280" } }, "Overlay", CraftUi);
    CraftText(ui, CraftUi, "化学极乐  <color=#9AAFA2>吃枣药丸</color>", CraftRect("0 0", "1 0", "12 250", "-65 275"), 17);
    CraftAction(ui, CraftUi, "关闭", "zao.craft close", CraftRect("1 0", "1 0", "-58 250", "-12 273"));

    var families = recipes.GroupBy(CraftFamily).ToList();
    string familyScroll = CraftUi + ".families";
    CraftScroll(ui, familyScroll, CraftRect("0 0", "0 0", "12 10", "148 242"), Math.Max(232, families.Count * 25));
    for (int n = 0; n < families.Count; n++)
    {
        JObject first = families[n].First();
        CraftAction(ui, familyScroll, CraftFamilyTitle(CraftFamily(first)), "zao.craft select " + S(first, "recipe_id"),
            CraftRect("0 1", "1 1", "0 " + (-n * 25 - 23), "-2 " + (-n * 25)), CraftFamily(first) == family);
    }
    List<JObject> variants = recipes.Where(r => CraftFamily(r) == family).ToList();
    string variantsPanel = CraftUi + ".variants";
    ui.Add(new CuiElement { Name = variantsPanel, Parent = CraftUi, Components = { new CuiImageComponent { Color = "0 0 0 0" }, CraftRect("0 0", "1 0", "160 218", "-12 242") } });
    for (int n = 0; n < variants.Count; n++)
    {
        JObject variant = variants[n]; JObject item = items[S(variant, "output_item_id")];
        CraftAction(ui, variantsPanel, S(item, "display_name"), "zao.craft select " + S(variant, "recipe_id"),
            CraftRect((n / (float)variants.Count).ToString(CultureInfo.InvariantCulture) + " 0",
                ((n + 1) / (float)variants.Count).ToString(CultureInfo.InvariantCulture) + " 1", "0 0", "-4 0"), S(variant, "recipe_id") == selected);
    }
    JObject product = items[S(chosen, "output_item_id")];
    string description = Msg(S(product, "description_key"));
    if (string.IsNullOrWhiteSpace(description)) description = S(product, "display_name");
    string facts = DrugFacts(S(chosen, "output_item_id"));
    if (!string.IsNullOrWhiteSpace(facts)) description = facts + "\n" + description;
    if (drugs.Values.Any(d => S(d, "item_id") == S(chosen, "output_item_id")))
        description += "\n离线暂停，普通死亡保留；同档刷新，更强替换，不叠加。";
    // Conservative height allows narrower aspect ratios and long configured descriptions to scroll.
    int descriptionHeight = Math.Max(82, description.Split('\n').Sum(line => Math.Max(1, (line.Length + 27) / 28)) * 17 + 8);
    string descriptionScroll = CraftUi + ".description";
    CraftScroll(ui, descriptionScroll, CraftRect("0 0", "1 0", "160 126", "-12 208"), descriptionHeight);
    CraftText(ui, descriptionScroll, description, CraftRect("0 1", "1 1", "5 " + (-descriptionHeight), "-5 -3"), 12);

    string ingredients = string.Join("\n", CraftInputs(chosen).Select(r => S(items[S(r, "input_item_id")], "display_name") + " × " + I(r, "amount")));
    CraftText(ui, CraftUi, "<color=#9AAFA2>每份材料</color>\n" + ingredients, CraftRect("0 0", "1 0", "160 40", "-100 122"), 11);
    // Both image and click target use the same 64 x 64 canvas-unit square.
    AddItemIcon(ui, CraftUi, product, CraftRect("1 0", "1 0", "-80 54", "-16 118"));
    ui.Add(new CuiElement { Name = CraftUi + ".fillIcon", Parent = CraftUi, Components = {
        new CuiButtonComponent { Command = "zao.craft fill " + selected, Color = "0 0 0 0" },
        CraftRect("1 0", "1 0", "-80 54", "-16 118") } });
    CraftText(ui, CraftUi, "从背包填料", CraftRect("1 0", "1 0", "-82 39", "-12 53"), 10);
    string actions = CraftUi + ".actions";
    ui.Add(new CuiElement { Name = actions, Parent = CraftUi, Components = { new CuiImageComponent { Color = "0 0 0 0" }, CraftRect("0 0", "1 0", "160 8", "-12 32") } });
    CraftAction(ui, actions, "从背包填1份", "zao.craft fill " + selected, CraftRect("0 0", "0.30 1", "0 0", "-4 0"));
    CraftAction(ui, actions, "从背包填最大量", "zao.craft fill " + selected + " max", CraftRect("0.30 0", "0.52 1", "0 0", "-4 0"));
    CraftAction(ui, actions, "合成1份", "zao.craft make " + selected + " 1", CraftRect("0.52 0", "0.74 1", "0 0", "-4 0"), true);
    CraftAction(ui, actions, "合成最大量", "zao.craft make " + selected + " max", CraftRect("0.74 0", "1 1", "0 0", "0 0"), true);
    CuiHelper.AddUi(p, ui);
}
private CuiRectTransformComponent CraftRect(string min, string max, string offsetMin, string offsetMax)
{ return new CuiRectTransformComponent { AnchorMin = min, AnchorMax = max, OffsetMin = offsetMin, OffsetMax = offsetMax }; }
private void CraftText(CuiElementContainer ui, string parent, string text, CuiRectTransformComponent rect, int size)
{ ui.Add(new CuiLabel { Text = { Text = text, FontSize = size, Align = TextAnchor.UpperLeft },
    RectTransform = { AnchorMin = rect.AnchorMin, AnchorMax = rect.AnchorMax, OffsetMin = rect.OffsetMin, OffsetMax = rect.OffsetMax } }, parent); }
private void CraftAction(CuiElementContainer ui, string parent, string text, string command, CuiRectTransformComponent rect, bool active = false)
{ ui.Add(new CuiButton { Button = { Command = command, Color = active ? "0.24 0.40 0.31 1" : "0.17 0.23 0.23 1" },
    Text = { Text = text, FontSize = 11, Align = TextAnchor.MiddleCenter },
    RectTransform = { AnchorMin = rect.AnchorMin, AnchorMax = rect.AnchorMax, OffsetMin = rect.OffsetMin, OffsetMax = rect.OffsetMax } }, parent); }
private void CraftScroll(CuiElementContainer ui, string name, CuiRectTransformComponent rect, int contentHeight)
{
    ui.Add(new CuiElement { Name = name, Parent = CraftUi, Components = {
        new CuiImageComponent { Color = "0.09 0.12 0.115 1" }, rect,
        new CuiScrollViewComponent { Vertical = true, Horizontal = false,
            MovementType = UnityEngine.UI.ScrollRect.MovementType.Clamped, Inertia = false, ScrollSensitivity = 20f,
            VerticalNormalizedPosition = 1f,
            ContentTransform = new CuiRectTransform { AnchorMin = "0 1", AnchorMax = "1 1",
                OffsetMin = "0 -" + contentHeight, OffsetMax = "-8 0", Pivot = "0.5 1" },
            VerticalScrollbar = new CuiScrollbar { AutoHide = true, Size = 5,
                HandleColor = "0.4 0.55 0.45 1", HighlightColor = "0.55 0.7 0.6 1", PressedColor = "0.3 0.4 0.3 1", TrackColor = "0.06 0.08 0.06 1" }
        }
    } });
}
private List<JObject> CraftInputs(JObject recipe) { return Rows("recipe_inputs").Where(r => S(r, "recipe_id") == S(recipe, "recipe_id")).ToList(); }
private List<Item> CraftBackpack(BasePlayer p) { return p.inventory.containerMain.itemList.Concat(p.inventory.containerBelt.itemList).ToList(); }
private int CraftCount(IEnumerable<Item> list, string id) { return list.Where(i => Matches(i, id)).Sum(i => i.amount); }
private int CraftMaximum(List<JObject> ingredients, IEnumerable<Item> list)
{ return ingredients.Count == 0 ? 0 : ingredients.Min(r => CraftCount(list, S(r, "input_item_id")) / I(r, "amount")); }
private sealed class CraftHeld { public Item Item; public ItemContainer Container; public int Position; public int ReservedAmount; }
private sealed class CraftSlot { public string Id; public Item Existing; public int Position; public int Before; public int Amount; public int Limit; }
private List<CraftSlot> CraftLayout(ItemContainer container)
{ return container.itemList.Select(i => new CraftSlot { Id = ItemId(i), Existing = i, Position = i.position, Before = i.amount, Amount = i.amount, Limit = i.MaxStackable() }).ToList(); }
private bool CraftPlanAdd(List<CraftSlot> layout, ItemContainer container, string id, int amount)
{
    Item sample = CreateCustom(id, 1); if (sample == null) return false;
    try
    {
        foreach (CraftSlot slot in layout.Where(x => x.Amount > 0 && x.Id == id && x.Existing != null && x.Existing.CanStack(sample)))
        { int n = Math.Min(amount, Math.Max(0, slot.Limit - slot.Amount)); slot.Amount += n; amount -= n; if (amount == 0) return true; }
        int limit = sample.MaxStackable();
        while (amount > 0)
        {
            int free = Enumerable.Range(0, container.capacity).Where(n => !layout.Any(x => x.Amount > 0 && x.Position == n)).DefaultIfEmpty(-1).First();
            if (free < 0) return false;
            int n = Math.Min(amount, limit); layout.Add(new CraftSlot { Id = id, Position = free, Amount = n, Limit = limit }); amount -= n;
        }
        return true;
    }
    finally { sample.Remove(); }
}
private List<CraftHeld> CraftReserve(IEnumerable<Item> candidates, Dictionary<string, int> requirements)
{
    var held = new List<CraftHeld>();
    try
    {
        foreach (var requirement in requirements)
        {
            int left = requirement.Value;
            foreach (Item source in candidates.Where(i => Matches(i, requirement.Key)).ToList())
            {
                int n = Math.Min(left, source.amount); if (n <= 0) continue;
                ItemContainer parent = source.parent; int position = source.position;
                Item fragment = n == source.amount ? source : source.SplitItem(n);
                if (fragment == null) throw new InvalidOperationException("Could not reserve ingredient");
                if (fragment == source) fragment.RemoveFromContainer();
                held.Add(new CraftHeld { Item = fragment, Container = parent, Position = position, ReservedAmount = fragment.amount }); left -= n;
                if (left == 0) break;
            }
            if (left != 0) throw new InvalidOperationException("Ingredient changed during reservation");
        }
        return held;
    }
    catch { CraftRestore(held); throw; }
}
private void CraftRestore(List<CraftHeld> held)
{
    foreach (CraftHeld row in held)
    {
        Item existing = row.Container.GetSlot(row.Position);
        if (existing != null && existing.CanStack(row.Item))
        { existing.amount += row.Item.amount; row.Item.MigrateItemOwnership(existing, row.Item.amount); existing.MarkDirty(); row.Item.Remove(); }
        else if (!row.Item.MoveToContainer(row.Container, row.Position, false, false, null, false))
        {
            // Rollback must never silently delete paid material, even if another hook changes acceptance.
            row.Item.Drop(row.Container.dropPosition, Vector3.zero); PrintWarning("Craft rollback container rejected original material; returned at container position.");
        }
    }
}
private void CraftCommitLayout(ItemContainer container, List<CraftSlot> layout, List<CraftHeld> held, bool consume)
{
    var added = new List<Item>(); var changed = new Dictionary<Item, int>();
    try
    {
        foreach (CraftSlot slot in layout.Where(x => x.Amount > 0))
        {
            if (slot.Existing != null && slot.Existing.parent == container)
            {
                if (slot.Existing.amount == slot.Amount) continue;
                changed[slot.Existing] = slot.Existing.amount; slot.Existing.amount = slot.Amount; slot.Existing.MarkDirty(); continue;
            }
            {
                Item output = CreateCustom(slot.Id, slot.Amount); if (output == null) throw new InvalidOperationException("Output creation failed");
                added.Add(output);
                if (!output.MoveToContainer(container, slot.Position, false, false, null, false)) throw new InvalidOperationException("Station rejected output");
            }
        }
        foreach (CraftHeld row in held) if (consume) row.Item.Remove();
        container.MarkDirty();
    }
    catch
    {
        foreach (Item output in added) { output.RemoveFromContainer(); if (consume) output.Remove(); }
        foreach (var change in changed) { change.Key.amount = change.Value; change.Key.MarkDirty(); }
        CraftRestore(held); throw;
    }
}
private void CraftMake(BasePlayer p, MixingTable station, JObject recipe, bool maximum)
{
    if (IsSleepBagItem(S(recipe, "output_item_id")) && !sleepBagReady)
    { Notice(p, "此配方暂不可用，请联系管理员。"); return; }
    if (IsDurabilityItem(S(recipe, "output_item_id")) && !durabilityReady)
    { Notice(p, "此药暂不能制作，材料未消耗，请联系管理员。"); return; }
    if (RespawnProfile(S(recipe, "output_item_id")) != null && !RespawnReady)
    { Notice(p, "此药暂不能制作，材料未消耗，请联系管理员。"); return; }
    if (SmokingProfile(S(recipe, "output_item_id")) != null && !smokingReady)
    { Notice(p, "此药暂不能制作，材料未消耗，请联系管理员。"); return; }
    List<JObject> inputs = CraftInputs(recipe); int possible = CraftMaximum(inputs, station.inventory.itemList);
    long outputBound = (long)station.inventory.capacity * StackLimit(S(recipe, "output_item_id")) / I(recipe, "output_count");
    int count = maximum ? Math.Min(possible, (int)Math.Min(int.MaxValue, outputBound)) : 1;
    if (possible < count || count == 0) { Notice(p, "调制台材料不足，请按配方补齐。"); return; }
    List<CraftSlot> layout = null;
    for (; count > 0; count--)
    {
        layout = CraftLayout(station.inventory);
        foreach (JObject r in inputs)
        {
            int left = checked(I(r, "amount") * count); string id = S(r, "input_item_id");
            foreach (CraftSlot slot in layout.Where(x => x.Id == id)) { int n = Math.Min(left, slot.Amount); slot.Amount -= n; left -= n; }
        }
        if (CraftPlanAdd(layout, station.inventory, S(recipe, "output_item_id"), checked(I(recipe, "output_count") * count))) break;
        if (!maximum) { Notice(p, "调制台没有空间容纳成品，请先腾出格子。"); return; }
    }
    if (count == 0) { Notice(p, "调制台没有空间容纳成品。"); return; }
    var needs = inputs.ToDictionary(r => S(r, "input_item_id"), r => checked(I(r, "amount") * count));
    List<CraftHeld> held = CraftReserve(station.inventory.itemList.ToList(), needs);
    CraftCommitLayout(station.inventory, layout, held, true);
    if (maximum && count < possible) Notice(p, "已合成 " + count + " 份；调制台空间不足，余料保留。");
}
private void CraftFill(BasePlayer p, MixingTable station, JObject recipe, bool maximum)
{
    if (IsSleepBagItem(S(recipe, "output_item_id")) && !sleepBagReady)
    { Notice(p, "此配方暂不可用，请联系管理员。"); return; }
    if (IsDurabilityItem(S(recipe, "output_item_id")) && !durabilityReady)
    { Notice(p, "此配方暂不可用，材料未搬入，请联系管理员。"); return; }
    if (RespawnProfile(S(recipe, "output_item_id")) != null && !RespawnReady)
    { Notice(p, "此配方暂不可用，材料未搬入，请联系管理员。"); return; }
    if (SmokingProfile(S(recipe, "output_item_id")) != null && !smokingReady)
    { Notice(p, "此配方暂不可用，材料未搬入，请联系管理员。"); return; }
    List<JObject> inputs = CraftInputs(recipe); List<Item> backpack = CraftBackpack(p);
    int possible = CraftMaximum(inputs, backpack.Concat(station.inventory.itemList)); int count = maximum ? possible : 1;
    if (possible < count || count == 0) { Notice(p, "背包和调制台材料不足，请按配方补齐。"); return; }
    Dictionary<string, int> needs; List<CraftSlot> layout;
    if (maximum)
    {
        int low = 0, high = count;
        while (low < high)
        {
            int mid = low + (high - low + 1) / 2;
            if (CraftFillPlan(station.inventory, inputs, mid, out needs, out layout)) low = mid; else high = mid - 1;
        }
        count = low;
    }
    if (count == 0 || !CraftFillPlan(station.inventory, inputs, count, out needs, out layout))
    { Notice(p, "调制台空间不足，未移动材料。"); return; }
    // All native input identities including condition, icon and provenance are retained by SplitItem.
    List<CraftHeld> held = CraftReserve(backpack, needs);
    CraftCommitFill(station.inventory, layout, held);
}

private void CraftCommitFill(ItemContainer container, List<CraftSlot> layout, List<CraftHeld> held)
{
    var changed = new Dictionary<Item, int>(); var moved = new List<Item>();
    var ownership = new List<Tuple<Item, Item, int>>();
    try
    {
        foreach (CraftSlot slot in layout)
        {
            int left = slot.Amount - slot.Before; if (left <= 0) continue;
            Item target = slot.Existing;
            if (target != null) changed[target] = target.amount;
            foreach (CraftHeld row in held.ToList())
            {
                if (left == 0) break;
                // A whole reserved stack already assigned to another table slot is no longer available.
                if (row.Item.parent == container || row.Item.amount <= 0 || !Matches(row.Item, slot.Id)) continue;
                int n = Math.Min(left, row.Item.amount);
                if (target == null)
                {
                    Item fragment = row.Item;
                    if (n < fragment.amount)
                    {
                        fragment = row.Item.SplitItem(n);
                        if (fragment == null) throw new InvalidOperationException("Fill split failed");
                        row.ReservedAmount -= n;
                        held.Add(new CraftHeld { Item = fragment, Container = row.Container, Position = row.Position, ReservedAmount = n });
                    }
                    moved.Add(fragment);
                    if (!fragment.MoveToContainer(container, slot.Position, false, false, null, false)) throw new InvalidOperationException("Station rejected fill");
                    target = fragment;
                }
                else
                {
                    if (!target.CanStack(row.Item)) throw new InvalidOperationException("Ingredient stack incompatible");
                    if (!changed.ContainsKey(target) && !moved.Contains(target)) changed[target] = target.amount;
                    target.amount += n; row.Item.amount -= n;
                    ownership.Add(Tuple.Create(row.Item, target, n)); target.MarkDirty();
                }
                left -= n;
            }
            if (left != 0) throw new InvalidOperationException("Reserved fill missing");
        }
        // Ownership is mutated only after every failure-prone inventory insertion succeeded.
        foreach (var transfer in ownership) transfer.Item1.MigrateItemOwnership(transfer.Item2, transfer.Item3);
        foreach (CraftHeld row in held) if (row.Item.amount <= 0) row.Item.Remove();
        container.MarkDirty();
    }
    catch
    {
        foreach (Item item in moved) item.RemoveFromContainer();
        foreach (var change in changed) { change.Key.amount = change.Value; change.Key.MarkDirty(); }
        foreach (CraftHeld row in held) { row.Item.amount = row.ReservedAmount; row.Item.MarkDirty(); }
        CraftRestore(held); throw;
    }
}

private bool CraftFillPlan(ItemContainer station, List<JObject> inputs, int count, out Dictionary<string, int> needs, out List<CraftSlot> layout)
{
    needs = new Dictionary<string, int>(); layout = CraftLayout(station);
    foreach (JObject row in inputs)
    {
        string id = S(row, "input_item_id"); int n = Math.Max(0, checked(I(row, "amount") * count) - CraftCount(station.itemList, id));
        needs[id] = n;
        if (n > 0 && !CraftPlanAdd(layout, station, id, n)) return false;
    }
    return true;
}
private string CraftFamilyTitle(string family)
{
    switch (family)
    {
        case "sleep_bag": return "蒙汗药";
        case "durability": return "502胶水";
        case "night_vision": return "LSD";
        case "deep_breath": return "液态氧";
        case "blue_small": return "蓝色小药丸";
        case "blue_mid": return "蓝色中药丸";
        case "blue_large": return "蓝色大药丸";
        case "huazi": return "华子";
        case "sodium_nitrite": return "亚硝酸钠";
        case "broken_glass": return "碎玻璃";
        case "tools": return "采集工具";
        default: return "其他配方";
    }
}
