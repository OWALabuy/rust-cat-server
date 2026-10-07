// Plant Aura for this server. Planting socket construction follows MIT-licensed
// Farm Tools 1.2.3 by Clearshot; see PlantAura.NOTICE.md.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Plant Aura", "OWALabuy", "0.1.2")]
    [Description("Nearby harvest, cloning and held-item planting for PVE farms.")]
    public class PlantAura : RustPlugin
    {
        private const float DefaultRadius = 4f;
        private const float MinimumRadius = 1f;
        private const float MaximumRadius = 4f;
        private const float IdleSeconds = 30f;
        private const float ScanSeconds = 0.5f;
        private const int OperationsPerScan = 4;
        // A deliberately conservative vanilla inventory guard. Multi-output
        // harvests still require in-game verification before deployment.
        private const int FreeMainSlotsForCollect = 4;
        private static readonly MethodInfo TakeClonesMethod = typeof(GrowableEntity).GetMethod(
            "TakeClones", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private enum CollectMode { None, Harvest, Clone }

        private sealed class Session
        {
            public BasePlayer Player;
            public CollectMode Collect;
            public bool Plant;
            public float Radius;
            public float LastActivity;
            public float LastFullNotice;
            public string LastSeedKey;
            public int PreferredBeltSlot;
            public bool Building;
            public float LastBuildAttempt;
        }

        private readonly Dictionary<ulong, Session> sessions = new Dictionary<ulong, Session>();

        private void Init()
        {
            if (TakeClonesMethod == null)
                PrintError("GrowableEntity.TakeClones is unavailable; clone mode cannot run on this server build.");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["HelpGuideV012"] = "<size=16><color=#71d97a>Plant Aura /paura</color></size>\n" +
                    "<size=12>Hold a seed or clone: <color=#71d97a>/paura</color> harvests ripe crops, clears dying plants and replants.\n" +
                    "Empty hand: <color=#71d97a>/paura</color> harvests and clears dying plants.\n" +
                    "<color=#71d97a>/paura h</color> harvest ripe crops and clear dying plants\n" +
                    "<color=#71d97a>/paura c</color> take clones only\n" +
                    "<color=#71d97a>/paura p</color> plant held seeds or clones only\n" +
                    "<color=#71d97a>/paura h p</color> harvest and replant\n" +
                    "<color=#71d97a>/paura c p</color> take clones and replant\n" +
                    "Add a radius from 1 to 4 m, e.g. <color=#71d97a>/paura h p 2</color> (default: 4 m).\n" +
                    "<color=#71d97a>/paura status</color> check mode; <color=#71d97a>/paura off</color> stop.\n" +
                    "Stops after 30 seconds without a successful action, or when you switch to a tool.</size>",
                ["Started"] = "Plant Aura on: {0}, {1} m.",
                ["Status"] = "Plant Aura: {0}, {1} m, {2} s until idle close.",
                ["Off"] = "Plant Aura closed: {0}.",
                ["Manual"] = "manually stopped",
                ["Idle"] = "30 seconds without planting or collecting",
                ["Tool"] = "switched to a non-plantable item",
                ["Death"] = "player died",
                ["Reload"] = "plugin reloaded",
                ["InvalidArgs"] = "Invalid arguments. Type /paura help for examples.",
                ["NeedSeed"] = "Hold a seed or clone to use planting mode.",
                ["NeedEmptyOrSeed"] = "Hold a seed or clone, or use an empty hand for collection only.",
                ["CloneUnavailable"] = "Clone collection is unavailable on this server build.",
                ["Full"] = "Inventory has insufficient safe space; nearby crop skipped.",
                ["Harvest"] = "harvest",
                ["Clone"] = "clone",
                ["Plant"] = "plant"
            }, this, "en");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["HelpGuideV012"] = "<size=16><color=#71d97a>种植光环 /paura</color></size>\n" +
                    "<size=12>手持种子或克隆体：<color=#71d97a>/paura</color> 收成熟作物、清枯株并补种。\n" +
                    "空手：<color=#71d97a>/paura</color> 收成熟作物并清枯株。\n" +
                    "<color=#71d97a>/paura h</color> 收成熟作物并清理枯株\n" +
                    "<color=#71d97a>/paura c</color> 只取克隆体\n" +
                    "<color=#71d97a>/paura p</color> 只补种手上的种子或克隆体\n" +
                    "<color=#71d97a>/paura h p</color> 收获并补种\n" +
                    "<color=#71d97a>/paura c p</color> 取克隆并补种\n" +
                    "末尾可加 1–4 米范围，如 <color=#71d97a>/paura h p 2</color>；默认 4 米。\n" +
                    "<color=#71d97a>/paura status</color> 查看状态；<color=#71d97a>/paura off</color> 关闭。\n" +
                    "30 秒没有成功种收，或切换到其他工具时自动关闭。</size>",
                ["Started"] = "种植光环已开启：{0}，范围 {1} 米。",
                ["Status"] = "种植光环：{0}，范围 {1} 米，闲置关闭还剩 {2} 秒。",
                ["Off"] = "种植光环已关闭：{0}。",
                ["Manual"] = "手动关闭",
                ["Idle"] = "30 秒内没有成功种植或收集",
                ["Tool"] = "切换到了不可种植道具",
                ["Death"] = "玩家死亡",
                ["Reload"] = "插件重载",
                ["InvalidArgs"] = "参数不正确。输入 /paura help 查看示例。",
                ["NeedSeed"] = "补种模式需要手持种子或克隆体。",
                ["NeedEmptyOrSeed"] = "请手持种子或克隆体；纯收集模式也可以空手。",
                ["CloneUnavailable"] = "当前服务端版本暂不能使用取克隆模式。",
                ["Full"] = "背包无法安全容纳产物，已跳过附近作物。",
                ["Harvest"] = "收获",
                ["Clone"] = "取克隆",
                ["Plant"] = "补种"
            }, this, "zh");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["HelpGuideV012"] = "<size=16><color=#71d97a>种植光环 /paura</color></size>\n" +
                    "<size=12>手持种子或克隆体：<color=#71d97a>/paura</color> 收成熟作物、清枯株并补种。\n" +
                    "空手：<color=#71d97a>/paura</color> 收成熟作物并清枯株。\n" +
                    "<color=#71d97a>/paura h</color> 收成熟作物并清理枯株\n" +
                    "<color=#71d97a>/paura c</color> 只取克隆体\n" +
                    "<color=#71d97a>/paura p</color> 只补种手上的种子或克隆体\n" +
                    "<color=#71d97a>/paura h p</color> 收获并补种\n" +
                    "<color=#71d97a>/paura c p</color> 取克隆并补种\n" +
                    "末尾可加 1–4 米范围，如 <color=#71d97a>/paura h p 2</color>；默认 4 米。\n" +
                    "<color=#71d97a>/paura status</color> 查看状态；<color=#71d97a>/paura off</color> 关闭。\n" +
                    "30 秒没有成功种收，或切换到其他工具时自动关闭。</size>",
                ["Started"] = "种植光环已开启：{0}，范围 {1} 米。",
                ["Status"] = "种植光环：{0}，范围 {1} 米，闲置关闭还剩 {2} 秒。",
                ["Off"] = "种植光环已关闭：{0}。",
                ["Manual"] = "手动关闭",
                ["Idle"] = "30 秒内没有成功种植或收集",
                ["Tool"] = "切换到了不可种植道具",
                ["Death"] = "玩家死亡",
                ["Reload"] = "插件重载",
                ["InvalidArgs"] = "参数不正确。输入 /paura help 查看示例。",
                ["NeedSeed"] = "补种模式需要手持种子或克隆体。",
                ["NeedEmptyOrSeed"] = "请手持种子或克隆体；纯收集模式也可以空手。",
                ["CloneUnavailable"] = "当前服务端版本暂不能使用取克隆模式。",
                ["Full"] = "背包无法安全容纳产物，已跳过附近作物。",
                ["Harvest"] = "收获",
                ["Clone"] = "取克隆",
                ["Plant"] = "补种"
            }, this, "zh-CN");
            timer.Every(ScanSeconds, ScanAll);
        }

        [ChatCommand("paura")]
        private void ChatPaura(BasePlayer player, string command, string[] args) => HandleCommand(player, args);

        [ConsoleCommand("paura")]
        private void ConsolePaura(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player != null) HandleCommand(player, arg.Args == null ? new string[0] : arg.Args.Select(a => a.ToString()).ToArray());
        }

        private void HandleCommand(BasePlayer player, string[] args)
        {
            if (player == null || !player.IsConnected) return;
            args = args ?? new string[0];
            if (args.Length == 1)
            {
                string sub = args[0].ToLowerInvariant();
                if (sub == "help") { Say(player, "HelpGuideV012"); return; }
                if (sub == "status")
                {
                    Session current;
                    if (!sessions.TryGetValue(player.userID, out current)) { Say(player, "Off", Text(player, "Manual")); return; }
                    Say(player, "Status", Describe(player, current), current.Radius.ToString("0.#", CultureInfo.InvariantCulture),
                        Math.Ceiling(Math.Max(0, IdleSeconds - (Time.realtimeSinceStartup - current.LastActivity))));
                    return;
                }
                if (sub == "off") { Close(player.userID, "Manual"); return; }
            }

            CollectMode collect = CollectMode.None;
            bool plant = false, explicitMode = false, radiusSeen = false;
            float radius = DefaultRadius;
            foreach (string raw in args)
            {
                string token = raw.ToLowerInvariant();
                if (token == "h" || token == "harvest")
                {
                    if (collect != CollectMode.None) { Invalid(player); return; }
                    collect = CollectMode.Harvest; explicitMode = true;
                }
                else if (token == "c" || token == "clone")
                {
                    if (collect != CollectMode.None) { Invalid(player); return; }
                    collect = CollectMode.Clone; explicitMode = true;
                }
                else if (token == "p" || token == "plant")
                {
                    if (plant) { Invalid(player); return; }
                    plant = true; explicitMode = true;
                }
                else
                {
                    float parsed;
                    if (radiusSeen || !float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ||
                        float.IsNaN(parsed) || float.IsInfinity(parsed) || parsed < MinimumRadius || parsed > MaximumRadius)
                    { Invalid(player); return; }
                    radius = parsed; radiusSeen = true;
                }
            }

            Item held = player.GetActiveItem();
            if (held != null && !IsPlantable(held)) { Say(player, "NeedEmptyOrSeed"); return; }
            if (!explicitMode)
            {
                collect = CollectMode.Harvest;
                plant = held != null;
            }
            if (plant && held == null) { Say(player, "NeedSeed"); return; }
            if (collect == CollectMode.Clone && TakeClonesMethod == null) { Say(player, "CloneUnavailable"); return; }

            Session session;
            if (!sessions.TryGetValue(player.userID, out session))
            {
                session = new Session { Player = player, LastActivity = Time.realtimeSinceStartup, LastFullNotice = -100f };
                sessions.Add(player.userID, session);
            }
            session.Player = player;
            session.Collect = collect;
            session.Plant = plant;
            session.Radius = radius;
            session.LastSeedKey = plant ? SeedKey(held) : null;
            session.PreferredBeltSlot = held != null ? held.position : -1;
            Say(player, "Started", Describe(player, session), radius.ToString("0.#", CultureInfo.InvariantCulture));
        }

        private void Invalid(BasePlayer player) => Say(player, "InvalidArgs");

        private void ScanAll()
        {
            foreach (Session session in sessions.Values.ToArray())
            {
                BasePlayer player = session.Player;
                if (player == null) continue;
                if (!player.IsConnected) { sessions.Remove(player.userID); continue; }
                if (player.IsDead()) { Close(player.userID, "Death"); continue; }
                Item held = player.GetActiveItem();
                if (held != null && !IsSeedOrCloneType(held)) { Close(player.userID, "Tool"); continue; }
                if (Time.realtimeSinceStartup - session.LastActivity >= IdleSeconds) { Close(player.userID, "Idle"); continue; }
                if (session.Plant && !IsPlantable(held) && session.LastSeedKey != null) TryRefill(session);
                ScanPlayer(session);
            }
        }

        private void ScanPlayer(Session session)
        {
            BasePlayer player = session.Player;
            var planters = new List<PlanterBox>();
            Vis.Entities(player.transform.position, session.Radius + 2f, planters);
            planters.RemoveAll(p => p == null || p.IsDestroyed);
            planters.Sort((a, b) => Vector3.SqrMagnitude(a.transform.position - player.transform.position)
                .CompareTo(Vector3.SqrMagnitude(b.transform.position - player.transform.position)));
            int operations = 0;
            foreach (PlanterBox planter in planters)
            {
                if (operations >= OperationsPerScan) break;
                if (!CanUse(player, planter)) continue;
                if (session.Collect != CollectMode.None && planter.children != null)
                {
                    var plants = planter.children.OfType<GrowableEntity>().ToArray();
                    Array.Sort(plants, (a, b) => Vector3.SqrMagnitude(a.transform.position - player.transform.position)
                        .CompareTo(Vector3.SqrMagnitude(b.transform.position - player.transform.position)));
                    foreach (GrowableEntity crop in plants)
                    {
                        if (operations >= OperationsPerScan) break;
                        operations += CollectFromCrop(session, planter, crop, OperationsPerScan - operations);
                        if (!sessions.ContainsKey(player.userID)) return;
                    }
                }
                if (session.Plant && operations < OperationsPerScan)
                    operations += PlantInPlanter(session, planter, OperationsPerScan - operations);
            }
        }

        private int CollectFromCrop(Session session, PlanterBox planter, GrowableEntity crop, int limit)
        {
            BasePlayer player = session.Player;
            if (limit <= 0 || session.Collect == CollectMode.None || !CanUse(player, planter) ||
                crop == null || crop.IsDestroyed || crop.GetParentEntity() != planter || !InReach(player, crop, session.Radius)) return 0;
            if (session.Collect == CollectMode.Harvest)
            {
                // Clear leftovers from an earlier harvest too, including a previous scan
                // that ran out of operation budget or safe inventory space.
                if (crop.State == PlantProperties.State.Dying) return TryClearCrop(session, planter, crop) ? 1 : 0;
                if (crop.State != PlantProperties.State.Ripe) return 0;
            }
            else if (!crop.CanClone(player) || TakeClonesMethod == null) return 0;
            if (!CanCollectSafely(player)) { WarnFull(session); return 0; }
            int before = InventoryAmount(player);
            if (session.Collect == CollectMode.Harvest) crop.PickFruit(player);
            else
            {
                try { TakeClonesMethod.Invoke(crop, new object[] { player }); }
                catch (Exception ex)
                {
                    PrintError("TakeClones failed: " + ex);
                    Close(player.userID, "CloneUnavailable");
                    return 0;
                }
            }
            if (InventoryAmount(player) <= before) return 0;
            session.LastActivity = Time.realtimeSinceStartup;
            // Harvest and clear each consume one operation. Never remove a surviving
            // multi-harvest crop: RemoveDying only applies after it reaches Dying.
            if (session.Collect == CollectMode.Harvest && limit > 1 && TryClearCrop(session, planter, crop)) return 2;
            return 1;
        }

        private bool TryClearCrop(Session session, PlanterBox planter, GrowableEntity crop)
        {
            BasePlayer player = session.Player;
            if (session.Collect != CollectMode.Harvest || crop == null || crop.IsDestroyed ||
                crop.State != PlantProperties.State.Dying || crop.Properties == null || crop.Properties.removeDyingItem == null ||
                crop.GetParentEntity() != planter || !CanUse(player, planter) || !InReach(player, crop, session.Radius)) return false;
            // Native clear gives a residue item before notifying the planter and dying.
            // Harvest may have filled the inventory, so check capacity again here.
            if (!CanCollectSafely(player)) { WarnFull(session); return false; }
            crop.RemoveDying(player);
            if (!crop.IsDestroyed) return false;
            session.LastActivity = Time.realtimeSinceStartup;
            return true;
        }

        private int PlantInPlanter(Session session, PlanterBox planter, int limit)
        {
            BasePlayer player = session.Player;
            var planner = player.GetHeldEntity() as Planner;
            if (planner == null) return 0;
            Item item = planner.GetItem();
            if (!IsPlantable(item) || planner.GetDeployable() == null) return 0;
            var construction = PrefabAttribute.server.Find<Construction>(planner.GetDeployable().prefabID);
            if (construction == null || construction.allSockets == null) return 0;
            var maleSocket = construction.allSockets.FirstOrDefault(s => s.male);
            if (maleSocket == null) return 0;
            var sockets = PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID);
            if (sockets == null) return 0;
            int planted = 0;
            foreach (Socket_Base socket in sockets)
            {
                if (planted >= limit) break;
                if (socket == null || !socket.female || !CanUse(player, planter)) continue;
                Vector3 position = planter.transform.TransformPoint(socket.worldPosition);
                if (!InReach(player, planter, position, session.Radius)) continue;
                item = player.GetActiveItem();
                planner = player.GetHeldEntity() as Planner;
                if (planner == null || !IsPlantable(item) || planner.GetItem() != item) break;
                session.LastSeedKey = SeedKey(item);
                session.PreferredBeltSlot = item.position;
                int beforeChildren = planter.children == null ? 0 : planter.children.Count;
                int beforeAmount = item.amount;
                var target = new Construction.Target
                {
                    entity = planter,
                    ray = new Ray(position + Vector3.up, Vector3.down),
                    onTerrain = false,
                    position = position,
                    normal = Vector3.up,
                    rotation = Vector3.zero,
                    player = player,
                    valid = true,
                    socket = socket,
                    buildingBlocked = true
                };
                var placement = maleSocket.DoPlacement(target);
                if (!maleSocket.CheckSocketMods(ref placement)) continue;
                session.LastBuildAttempt = Time.realtimeSinceStartup;
                session.Building = true;
                try { planner.DoBuild(target, construction); }
                finally { session.Building = false; }
                int afterChildren = planter.children == null ? 0 : planter.children.Count;
                if (afterChildren > beforeChildren && (item.IsRemoved() || item.amount < beforeAmount))
                {
                    planted++;
                    session.LastActivity = Time.realtimeSinceStartup;
                    if (player.GetActiveItem() == null) TryRefill(session);
                }
            }
            return planted;
        }

        private bool TryRefill(Session session)
        {
            BasePlayer player = session.Player;
            if (session.LastSeedKey == null) return false;
            if (SeedKey(player.GetActiveItem()) == session.LastSeedKey) return true;
            var items = player.inventory.containerBelt.itemList.Concat(player.inventory.containerMain.itemList).ToArray();
            Item candidate = items.FirstOrDefault(i => i != null && i.amount > 0 && SeedKey(i) == session.LastSeedKey);
            if (candidate == null) return false;
            if (candidate.parent != player.inventory.containerBelt)
            {
                if (session.PreferredBeltSlot < 0 || !candidate.MoveToContainer(player.inventory.containerBelt, session.PreferredBeltSlot))
                    return false;
            }
            player.UpdateActiveItem(candidate.uid);
            return player.GetActiveItem() == candidate;
        }

        private static bool IsSeedOrCloneType(Item item)
        {
            return item != null && item.info != null &&
                   (item.info.shortname.StartsWith("seed.", StringComparison.Ordinal) ||
                    item.info.shortname.StartsWith("clone.", StringComparison.Ordinal));
        }

        private static bool IsPlantable(Item item) => IsSeedOrCloneType(item) && item.amount > 0;

        private static string SeedKey(Item item)
        {
            if (!IsPlantable(item)) return null;
            // Keep the absence of instance data distinct from an encoded value of zero.
            return item.info.shortname + ":" + (item.instanceData == null ? "none" : "gene:" + item.instanceData.dataInt.ToString(CultureInfo.InvariantCulture));
        }

        private static bool CanUse(BasePlayer player, PlanterBox planter)
        {
            if (player == null || planter == null || planter.IsDestroyed || planter.OwnerID == 0 || !player.CanBuild()) return false;
            if (planter.OwnerID == player.userID) return true;
            var team = RelationshipManager.ServerInstance.FindTeam(player.currentTeam);
            return team != null && team.members.Contains(planter.OwnerID);
        }

        private static bool InReach(BasePlayer player, BaseEntity entity, float radius)
        {
            return entity != null && !entity.IsDestroyed &&
                   Vector3.Distance(player.eyes.position, entity.transform.position) <= radius &&
                   entity.IsVisible(player.eyes.position, radius);
        }

        private static bool InReach(BasePlayer player, BaseEntity entity, Vector3 position, float radius)
        {
            return Vector3.Distance(player.eyes.position, position) <= radius &&
                   entity.IsVisible(player.eyes.position, position, radius);
        }

        private static bool CanCollectSafely(BasePlayer player)
        {
            var main = player.inventory.containerMain;
            return main != null && main.capacity - main.itemList.Count >= FreeMainSlotsForCollect;
        }

        private static int InventoryAmount(BasePlayer player)
        {
            return player.inventory.containerMain.itemList.Sum(i => i.amount) +
                   player.inventory.containerBelt.itemList.Sum(i => i.amount);
        }

        private void WarnFull(Session session)
        {
            if (Time.realtimeSinceStartup - session.LastFullNotice < 8f) return;
            session.LastFullNotice = Time.realtimeSinceStartup;
            Say(session.Player, "Full");
        }

        private void OnActiveItemChanged(BasePlayer player, Item oldItem, Item newItem)
        {
            if (player == null) return;
            Session session;
            if (!sessions.TryGetValue(player.userID, out session)) return;
            if (session.Plant && (session.Building || Time.realtimeSinceStartup - session.LastBuildAttempt < 0.2f) &&
                IsSeedOrCloneType(oldItem) &&
                (oldItem.IsRemoved() || oldItem.amount <= 0))
            {
                // The game may select another belt item when the last seed is used.
                // Resolve the saved exact-match template after DoBuild finishes.
                NextTick(() =>
                {
                    Session current;
                    if (!sessions.TryGetValue(player.userID, out current) || current != session) return;
                    if (TryRefill(session)) return;
                    session.Plant = false;
                    session.LastSeedKey = null;
                    Item active = player.GetActiveItem();
                    if (active == newItem && active != null && !IsSeedOrCloneType(active))
                        player.UpdateActiveItem(default(ItemId));
                });
                return;
            }
            if (newItem != null && !IsSeedOrCloneType(newItem)) { Close(player.userID, "Tool"); return; }
            if (IsPlantable(newItem) && session.Plant)
            {
                session.LastSeedKey = SeedKey(newItem);
                session.PreferredBeltSlot = newItem.position;
            }
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player != null) Close(player.userID, "Death");
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player != null) sessions.Remove(player.userID);
        }

        private void Unload()
        {
            foreach (ulong id in sessions.Keys.ToArray()) Close(id, "Reload");
        }

        private void Close(ulong id, string reason)
        {
            Session session;
            if (!sessions.TryGetValue(id, out session)) return;
            sessions.Remove(id);
            if (session.Player != null && session.Player.IsConnected)
                Say(session.Player, "Off", Text(session.Player, reason));
        }

        private string Describe(BasePlayer player, Session session)
        {
            var parts = new List<string>();
            if (session.Collect == CollectMode.Harvest) parts.Add(Text(player, "Harvest"));
            if (session.Collect == CollectMode.Clone) parts.Add(Text(player, "Clone"));
            if (session.Plant) parts.Add(Text(player, "Plant"));
            return string.Join(" + ", parts.ToArray());
        }

        private string Text(BasePlayer player, string key) => lang.GetMessage(key, this, player.UserIDString);

        private void Say(BasePlayer player, string key, params object[] values)
        {
            if (player != null && player.IsConnected)
                player.ChatMessage(string.Format(Text(player, key), values));
        }
    }
}
