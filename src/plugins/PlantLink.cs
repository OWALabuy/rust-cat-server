// PlantLink evolves Plant Aura for this server. Planting socket construction follows MIT-licensed
// Farm Tools 1.2.3 by Clearshot; see PlantLink.NOTICE.md.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("PlantLink", "OWALabuy", "0.2.6")]
    [Description("Manual farm-floor linking and nearby planting assistance for PVE farms.")]
    public class PlantLink : RustPlugin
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
            public bool Building, Scanning;
            public float LastBuildAttempt;
            public ulong Owner; public LinkedListNode<Session> ScanNode;
        }

        private readonly Dictionary<ulong, Session> sessions = new Dictionary<ulong, Session>();

        private readonly LinkedList<Session> sessionOrder = new LinkedList<Session>();
        private bool sessionAdmissionQueued;
        private void TrackSession(ulong owner, Session session)
        {
            RemoveSession(owner); session.Owner = owner; sessions.Add(owner, session); session.ScanNode = sessionOrder.AddLast(session);
        }
        private void RemoveSession(ulong owner, Session expected = null)
        {
            if (!sessions.TryGetValue(owner, out var session) || expected != null && !ReferenceEquals(expected, session)) return;
            sessions.Remove(owner); session.ScanNode?.List?.Remove(session.ScanNode); session.ScanNode = null;
        }
        private void Init()
        {
            if (TakeClonesMethod == null)
                PrintError("GrowableEntity.TakeClones is unavailable; clone mode cannot run on this server build.");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["NearHelpV020"] = "<size=16><color=#71d97a>PlantLink nearby /paura</color></size>\n" +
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
                ["CloneUnavailable"] = "Cloning is unavailable. Try again later.",
                ["Full"] = "Inventory space is insufficient; nearby crops were skipped. Free space and try again.",
                ["Harvest"] = "harvest",
                ["Clone"] = "clone",
                ["Plant"] = "plant"
            }, this, "en");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["NearHelpV020"] = "<size=16><color=#71d97a>种植联动：附近光环 /paura</color></size>\n" +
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
                ["CloneUnavailable"] = "取克隆暂不可用，请稍后再试。",
                ["Full"] = "背包空间不足，已跳过附近作物；请清包后重试。",
                ["Harvest"] = "收获",
                ["Clone"] = "取克隆",
                ["Plant"] = "补种"
            }, this, "zh");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["NearHelpV020"] = "<size=16><color=#71d97a>种植联动：附近光环 /paura</color></size>\n" +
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
                ["CloneUnavailable"] = "取克隆暂不可用，请稍后再试。",
                ["Full"] = "背包空间不足，已跳过附近作物；请清包后重试。",
                ["Harvest"] = "收获",
                ["Clone"] = "取克隆",
                ["Plant"] = "补种"
            }, this, "zh-CN");
            timer.Every(ScanSeconds, ScanAll);
            InitLinking();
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
                if (sub == "help") { Say(player, "NearHelpV020"); return; }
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
                TrackSession(player.userID, session);
            }
            DisableFloor(player.userID, "ModeSwitch", false);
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
            if (!sessionAdmissionQueued && sessionOrder.Count > 0 && ScheduleSteps(SessionAdmissionSteps().GetEnumerator(), null)) sessionAdmissionQueued = true;
        }
        private IEnumerable<int> SessionAdmissionSteps()
        {
            int remaining = sessionOrder.Count;
            try
            {
                while (remaining > 0 && sessionOrder.First != null)
                {
                    var node = sessionOrder.First; var session = node.Value;
                    if (!session.Scanning)
                    {
                        if (!ScheduleSteps(ScanPlayer(session).GetEnumerator(), null)) { yield return 0; continue; }
                        session.Scanning = true;
                    }
                    sessionOrder.Remove(node); sessionOrder.AddLast(node); remaining--;
                    yield return 0;
                }
            }
            finally { sessionAdmissionQueued = false; }
        }

        private IEnumerable<int> ScanPlayer(Session session)
        {
            BasePlayer player = session.Player;
            try
            {
                if (player == null) { RemoveSession(session.Owner, session); yield break; }
                if (!sessions.TryGetValue(player.userID, out var current) || !ReferenceEquals(current, session)) yield break;
                if (!player.IsConnected) { RemoveSession(player.userID, session); yield break; }
                if (player.IsDead()) { Close(player.userID, "Death"); yield break; }
                Item held = player.GetActiveItem();
                if (held != null && !IsSeedOrCloneType(held)) { Close(player.userID, "Tool"); yield break; }
                if (Time.realtimeSinceStartup - session.LastActivity >= IdleSeconds) { Close(player.userID, "Idle"); yield break; }
                if (session.Plant && !IsPlantable(held) && session.LastSeedKey != null) TryRefill(session);
                if (!CurrentSession(session)) yield break;
                var planters = new List<PlanterBox>();
                Vis.Entities(player.transform.position, session.Radius + 2f, planters);
                yield return 0;
                var ordered = new SortedDictionary<float, List<PlanterBox>>();
                foreach (var candidate in planters)
                {
                    if (!CurrentSession(session)) yield break;
                    if (candidate != null && !candidate.IsDestroyed)
                    {
                        float distance = Vector3.SqrMagnitude(candidate.transform.position - player.transform.position);
                        if (!ordered.TryGetValue(distance, out var bucket)) ordered.Add(distance, bucket = new List<PlanterBox>());
                        bucket.Add(candidate);
                    }
                    yield return 0;
                }
                int operations = 0;
                foreach (var bucket in ordered.Values)
                foreach (PlanterBox planter in bucket)
                {
                    yield return 0;
                    if (!CurrentSession(session)) yield break;
                    if (operations >= OperationsPerScan) yield break;
                    if (!CanUse(player, planter)) continue;
                    if (session.Collect != CollectMode.None && planter.children != null)
                    {
                        var plants = planter.children.OfType<GrowableEntity>().ToArray();
                        Array.Sort(plants, (a, b) => Vector3.SqrMagnitude(a.transform.position - player.transform.position)
                            .CompareTo(Vector3.SqrMagnitude(b.transform.position - player.transform.position)));
                        foreach (GrowableEntity crop in plants)
                        {
                            yield return 0;
                            if (!CurrentSession(session)) yield break;
                            if (operations >= OperationsPerScan) yield break;
                            automaticDepth++;
                            try { operations += CollectFromCrop(session, planter, crop, OperationsPerScan - operations); }
                            finally { automaticDepth--; }
                        }
                    }
                    if (session.Plant && operations < OperationsPerScan)
                    {
                        yield return 0;
                        if (!CurrentSession(session)) yield break;
                        automaticDepth++;
                        try { operations += PlantInPlanter(session, planter, OperationsPerScan - operations); }
                        finally { automaticDepth--; }
                    }
                }
            }
            finally { session.Scanning = false; }
        }
        private bool CurrentSession(Session session)
        {
            Session current; var player = session.Player;
            if (player == null || !player.IsConnected || player.IsDead() ||
                !sessions.TryGetValue(player.userID, out current) || current != session) return false;
            if (Time.realtimeSinceStartup - session.LastActivity >= IdleSeconds)
            { Close(player.userID, "Idle"); return false; }
            return player.GetActiveItem() == null || IsSeedOrCloneType(player.GetActiveItem());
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
            FloorItemChanged(player, oldItem, newItem);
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
            if (player != null) { DisableFloor(player.userID, "Death", true); Close(player.userID, "Death"); }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            if (floors.TryGetValue(player.userID, out var mode) && ReferenceEquals(mode.Player, player)) DisableFloor(player.userID, "Manual", false);
            if (sessions.TryGetValue(player.userID, out var session) && ReferenceEquals(session.Player, player)) RemoveSession(player.userID, session);
        }

        private void Unload()
        {
            StopLinking();
            foreach (ulong id in sessions.Keys.ToArray()) Close(id, "Reload");
        }

        private void Close(ulong id, string reason)
        {
            Session session;
            if (!sessions.TryGetValue(id, out session)) return;
            RemoveSession(id);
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
            {
                if (key == "LinkSummary")
                {
                    var parts = new List<string>();
                    string[] countKeys = { "SummaryHarvest", "SummaryClone", "SummaryClear", "SummaryPlant", "SummarySkipped", "SummaryRemaining" };
                    for (int i = 0; i < countKeys.Length; i++)
                        if (Convert.ToInt32(values[i + 1]) > 0) parts.Add(string.Format(Text(player, countKeys[i]), values[i + 1]));
                    if (Convert.ToInt32(values[8]) > 0) parts.Add(string.Format(Text(player, "SummaryDropped"), values[8]));
                    if (!Equals(values[9], Text(player, "BatchDone"))) parts.Add(values[9].ToString());
                    player.ChatMessage(parts.Count == 0 ? Text(player, "SummaryEmpty") : string.Join("；", parts) + "。");
                }
                else player.ChatMessage(string.Format(Text(player, key), values));
            }
        }
        private const string LinkPatchId = "kitty.plantlink.floor";
        private const float FloorTolerance = .35f;
        private const float SupportProbeUp = .15f, SupportProbeLength = 2f;
        private const float NeighborGap = .3f;
        private const int MaxLinkedPlanters = 512;
        private const int AttemptsPerTick = 8;
        private const int GlobalAttemptsPerTick = 64;
        private const string RecoveryHandoff = "kitty.plantlink.retained-items";
        private const int PreparationStepsPerFrame = 128, MaximumScheduledJobs = 256;
        private readonly Queue<StepJob> stepJobs = new Queue<StepJob>();
        private readonly HashSet<ulong> pendingPreviews = new HashSet<ulong>();
        // Iterator values: 0 = preparation/maintenance, 1 = floor attempt, 2 = wait for next frame.
        private sealed class StepJob { public IEnumerator<int> Steps; public Batch Batch; public int Frame = -1, Attempts, ReadyFrame, Window = -1, WindowAttempts; }
        private sealed class BuildingRevision { public int Readers; public long Value; }
        private readonly Dictionary<uint, BuildingRevision> buildingRevisions = new Dictionary<uint, BuildingRevision>();
        private sealed class FloorSearch { public readonly List<Geometry> Area = new List<Geometry>(); public bool TooLarge, Interrupted; public BuildingRevision Revision; public long Version; public BuildingManager.Building Building; }
        private int workFrame = -1, frameSteps, frameAttempts, scheduledJobs;
        private double frameMilliseconds;
        private int executionWindow, windowAttempts;
        private float nextExecutionWindow;
        private float lastMaintenance = -1;
        private bool runningSteps, maintenanceQueued;
        private static PlantLink linkInstance;
        private Harmony linkHarmony;
        private bool linkingReady;
        private int automaticDepth;
        private Delivery delivery;
        private PlantScope plantScope;
        private readonly Dictionary<ulong, FloorMode> floors = new Dictionary<ulong, FloorMode>();
        private readonly Dictionary<ulong, Trigger> pendingTriggers = new Dictionary<ulong, Trigger>();
        private readonly Dictionary<ulong, Batch> batches = new Dictionary<ulong, Batch>();
        private readonly List<FailedDrop> failedDrops = new List<FailedDrop>();
        private readonly HashSet<Item> failedDropItems = new HashSet<Item>();
        private static readonly FieldInfo HarvestCounter = AccessTools.Field(typeof(GrowableEntity), "harvests");

        [Flags] private enum LinkAction { Harvest = 1, Clone = 2, Plant = 4, Clear = 8 }
        private sealed class FloorMode { public BasePlayer Player; public LinkAction Actions; public float LastActivity; public ulong Owner; public LinkedListNode<FloorMode> MaintenanceNode; }
        private sealed class Delivery { public BasePlayer Player; public int Dropped; public bool Failed; public readonly HashSet<Item> NativeItems = new HashSet<Item>(); }
        private sealed class FailedDrop { public Item Item; public BasePlayer Player; public Vector3 Position; }
        private sealed class Trigger
        {
            public FloorMode Mode; public BasePlayer Player; public PlanterBox Root; public GrowableEntity Crop;
            public LinkAction Action; public string Key; public int Harvests, InventoryBefore;
            public Item Seed, SelectedAfter; public int SeedAmount, BeltSlot;
            public Delivery Output, PreviousOutput;
            public BuildingPrivlidge RootCupboard; public bool RootAccessCaptured;
        }
        private sealed class Geometry
        {
            public PlanterBox Planter; public uint Building; public float Height; public Vector2[] Polygon; public Vector3 Position; public Quaternion Rotation;
        }
        private struct FloorRange { public int MinX, MaxX, MinY, MaxY; }
        private sealed class Work
        {
            public PlanterBox Planter; public GrowableEntity Crop; public Socket_Base Socket; public LinkAction Action;
        }
        private sealed class Batch
        {
            public Trigger Trigger; public uint Building; public float Height; public float Started;
            public BuildingRevision Revision; public long Version; public BuildingManager.Building SceneBuilding;
            public bool Prepared, Finishing; public string FinishReason; public List<Geometry> DiscoveredArea; public Vector3 RootPosition; public Quaternion RootRotation;
            public readonly List<Work> Work = new List<Work>(); public int Cursor;
            public readonly Dictionary<PlanterBox, Geometry> Area = new Dictionary<PlanterBox, Geometry>();
            public int Planters, Harvested, Cloned, Cleared, Planted, Skipped, Remaining, InBag, Dropped;
            public int BeltSlot; public bool NaturalExhaustion; public Item ExpectedAfterExhaustion; public string StopReason;
        }
        private sealed class PlantScope
        {
            public Batch Batch; public Planner Planner; public Construction Component; public Construction.Target Target;
            public bool DistanceAllowed;
        }

        private readonly LinkedList<FloorMode> floorOrder = new LinkedList<FloorMode>();
        private void TrackFloor(ulong owner, FloorMode mode)
        {
            RemoveFloor(owner); mode.Owner = owner; floors.Add(owner, mode); mode.MaintenanceNode = floorOrder.AddLast(mode);
        }
        private void RemoveFloor(ulong owner)
        {
            if (!floors.TryGetValue(owner, out var mode)) return;
            floors.Remove(owner); mode.MaintenanceNode?.List?.Remove(mode.MaintenanceNode); mode.MaintenanceNode = null;
        }
        private void InitLinking()
        {
            RegisterLinkMessages();
            linkInstance = this;
            RestoreDropHandoff();
            try
            {
                if (HarvestCounter == null || TakeClonesMethod == null) throw new MissingMethodException("Growable collection API");
                linkHarmony = new Harmony(LinkPatchId);
                linkHarmony.UnpatchAll(LinkPatchId);
                LinkPatch(AccessTools.Method(typeof(GrowableEntity), "PickFruit", new[] { typeof(BasePlayer), typeof(bool) }), nameof(FruitPre), finalizer: nameof(CollectFinal));
                LinkPatch(TakeClonesMethod, nameof(ClonePre), finalizer: nameof(CollectFinal));
                LinkPatch(AccessTools.Method(typeof(GrowableEntity), "RemoveDying", new[] { typeof(BasePlayer) }), nameof(ClearPre), finalizer: nameof(CollectFinal));
                LinkPatch(AccessTools.Method(typeof(Planner), "DoBuild", new[] { typeof(Construction.Target), typeof(Construction) }), nameof(BuildPre), finalizer: nameof(BuildFinal));
                LinkPatch(AccessTools.Method(typeof(Item), "Drop", new[] { typeof(Vector3), typeof(Vector3), typeof(Quaternion) }), nameof(DropPre), finalizer: nameof(DropFinal));
                LinkPatch(AccessTools.Method(typeof(BasePlayer), "GiveItem", new[] { typeof(Item), typeof(BaseEntity.GiveItemReason), typeof(GiveItemOptions) }), nameof(GivePre));
                LinkPatch(AccessTools.Method(typeof(Planner), "HasLineOfSight", new[] { typeof(BasePlayer), typeof(Vector3), typeof(Construction.Target), typeof(Construction) }), nameof(PlannerLosPre));
                LinkPatch(AccessTools.Method(typeof(Planner), "HasLineOfSight", new[] { typeof(Construction.Placement).MakeByRefType(), typeof(Construction), typeof(Construction.Target) }), nameof(PlacementLosPre));
                LinkPatch(AccessTools.Method(typeof(Construction), "UpdatePlacement", new[] { typeof(Transform), typeof(Construction), typeof(Construction.Target).MakeByRefType() }),
                    nameof(PlacementPre), finalizer: nameof(PlacementFinal), transpiler: nameof(PlacementDistancePatch));
                LinkPatch(AccessTools.Method(typeof(BuildingManager.Building), "AddDecayEntity", new[] { typeof(DecayEntity) }), postfix: nameof(BuildingChanged));
                LinkPatch(AccessTools.Method(typeof(BuildingManager.Building), "RemoveDecayEntity", new[] { typeof(DecayEntity) }), postfix: nameof(BuildingChanged));
                linkingReady = true;
            }
            catch (Exception ex)
            {
                PrintError("PlantLink floor mode unavailable: " + ex.Message);
                linkHarmony?.UnpatchAll(LinkPatchId); linkHarmony = null;
            }
        }

        private void LinkPatch(MethodInfo method, string prefix = null, string postfix = null, string finalizer = null, string transpiler = null)
        {
            if (method == null) throw new MissingMethodException(prefix ?? transpiler);
            linkHarmony.Patch(method, prefix == null ? null : new HarmonyMethod(typeof(PlantLink), prefix),
                postfix == null ? null : new HarmonyMethod(typeof(PlantLink), postfix),
                transpiler == null ? null : new HarmonyMethod(typeof(PlantLink), transpiler),
                finalizer == null ? null : new HarmonyMethod(typeof(PlantLink), finalizer));
        }

        private void RegisterLinkMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["LinkHelpV021"] = "<color=#71d97a>PlantLink /plink</color>\n/plink: link planting, ripe harvest and cloning after a manual action.\n/plink p: plant; /plink h: harvest; /plink c: clone. Combine as needed.\nSame floor and connected planters; collection matches crop type and exact genes. All empty slots may be planted.\nSeeds come from your carried inventory; harvest overflow drops at your feet.\n/plink off: stop; /plink status: check; /plink preview: preview the area.\n/paura: nearby mode. /paura help shows usage.\nStops after 30 seconds without planting/collection, or on off, death, disconnect or maintenance.",
                ["LinkOnV021"] = "PlantLink floor mode on: {0}. Perform a manual action on one crop; 30 s without success closes this mode.",
                ["LinkStatusV021"] = "PlantLink: {0}; {1}; idle close in {2} s.",
                ["BatchActive"] = "linking", ["BatchNone"] = "waiting for a manual action",
                ["LinkOff"] = "PlantLink floor mode closed: {0}.",
                ["LinkUnavailable"] = "Floor mode is unavailable; nearby /paura remains available.",
                ["LinkRecovered"] = "Previously retained output delivered at your feet: {0}.",
                ["LinkArgs"] = "Use /plink [h c p], preview, status, off, or near. Type /plink help.",
                ["SummaryHarvest"] = "harvested {0}", ["SummaryClone"] = "cloned {0}", ["SummaryClear"] = "cleared {0}", ["SummaryPlant"] = "planted {0}",
                ["SummarySkipped"] = "skipped {0}", ["SummaryRemaining"] = "{0} empty slots remain", ["SummaryDropped"] = "{0} items dropped at your feet", ["SummaryEmpty"] = "No eligible crops.",
                ["LinkPreview"] = "Linked farm: {0} planters, {1} empty slots.",
                ["FarmBusy"] = "Farm changed during the preview. Try again.",
                ["LinkNoFarm"] = "Look at an accessible planter on a building floor or foundation.",
                ["LinkSummary"] = "PlantLink: {0} planters; harvested {1}, cloned {2}, cleared {3}, planted {4}; skipped {5}, unfilled {6}. Bag +{7}, dropped {8}. {9}",
                ["ModeSwitch"] = "mode changed", ["SeedChanged"] = "held seed or tool changed", ["NoSeeds"] = "matching carried seeds exhausted",
                ["BatchDone"] = "completed", ["BatchInterrupted"] = "batch interrupted", ["AreaChanged"] = "farm access or floor changed",
                ["DeliveryFailed"] = "output drop failed; batch stopped", ["AreaTooLarge"] = "farm exceeds the current 512-planter limit",
                ["Creative"] = "floor planting requires ordinary material consumption; leave creative free-build mode"
            }, this, "en");
            var zh = new Dictionary<string, string>
            {
                ["LinkHelpV021"] = "<color=#71d97a>种植联动 /plink</color>\n/plink：开启整层播种、成熟收获和取克隆；手动操作一株触发一批。\n/plink p：播种；/plink h：收获；/plink c：取克隆，可组合。\n区域为同建筑、同层的相邻盆群；收获/克隆严格匹配品种和基因，播种填所有空位。\n只消耗随身种苗，满包产物掉在本人脚边。\n/plink off：关闭；/plink status：查看状态；/plink preview：预览范围。\n/paura：附近光环，输入 /paura help 查看用法。\n30秒无种收、死亡、断线或维护时关闭。",
                ["LinkOnV021"] = "整层种植联动已开启：{0}。请手动操作一株作物，30 秒无成功种收自动关闭。",
                ["LinkStatusV021"] = "整层种植联动：{0}；{1}；闲置关闭还剩{2}秒。",
                ["BatchActive"] = "正在联动", ["BatchNone"] = "等待手动操作",
                ["LinkOff"] = "整层种植联动已关闭：{0}。",
                ["LinkUnavailable"] = "整层模式暂不可用，可继续使用附近光环 /paura。",
                ["LinkRecovered"] = "之前保留的产物已恢复落地到脚边：{0}。",
                ["LinkArgs"] = "用法：/plink [h c p]、preview、status、off 或 near。输入 /plink help 查看说明。",
                ["SummaryHarvest"] = "收获{0}株", ["SummaryClone"] = "取克隆{0}株", ["SummaryClear"] = "清理{0}株", ["SummaryPlant"] = "种植{0}株",
                ["SummarySkipped"] = "跳过{0}株", ["SummaryRemaining"] = "剩余{0}个空位", ["SummaryDropped"] = "{0}份产物掉在脚边", ["SummaryEmpty"] = "没有符合条件的作物。",
                ["LinkPreview"] = "联动范围：{0}个盆，{1}个空位。",
                ["FarmBusy"] = "预览时农田发生变化，请重试。",
                ["LinkNoFarm"] = "请看向有权操作、位于建筑楼面或地基上的种植盆。",
                ["LinkSummary"] = "种植联动：{0} 盆；收获 {1} 株、克隆 {2} 株、清理 {3} 株、种植 {4} 株；跳过 {5}、未填 {6}。入包 +{7}、落地 {8}。{9}",
                ["ModeSwitch"] = "切换了模式", ["SeedChanged"] = "切换了种苗或工具", ["NoSeeds"] = "随身匹配种苗已用尽",
                ["BatchDone"] = "已完成", ["BatchInterrupted"] = "批次已中断", ["AreaChanged"] = "农田权限或楼面发生变化",
                ["DeliveryFailed"] = "产物落地失败，批次已停止", ["AreaTooLarge"] = "农田超过当前 512 盆处理上限",
                ["Creative"] = "整层播种需要正常消耗材料，请先退出创造免费建造模式"
            };
            lang.RegisterMessages(zh, this, "zh"); lang.RegisterMessages(zh, this, "zh-CN");
        }

        [ChatCommand("plink")]
        private void ChatLink(BasePlayer player, string command, string[] args) => HandleLink(player, args);
        [ConsoleCommand("plink")]
        private void ConsoleLink(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player != null) HandleLink(player, arg.Args == null ? new string[0] : arg.Args.Select(a => a.ToString()).ToArray());
        }
        private void HandleLink(BasePlayer player, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsDead()) return;
            args = args ?? new string[0];
            if (args.Length > 0 && (args[0].Equals("near", StringComparison.OrdinalIgnoreCase) || args[0].Equals("aura", StringComparison.OrdinalIgnoreCase)))
            { HandleCommand(player, args.Skip(1).ToArray()); return; }
            if (args.Length > 0 && args[0].Equals("floor", StringComparison.OrdinalIgnoreCase)) args = args.Skip(1).ToArray();
            if (args.Length == 1)
            {
                string sub = args[0].ToLowerInvariant();
                if (sub == "help") { Say(player, "LinkHelpV021"); return; }
                if (sub == "off") { DisableFloor(player.userID, "Manual", true); Close(player.userID, "Manual"); return; }
                if (sub == "status")
                {
                    FloorMode mode;
                    if (floors.TryGetValue(player.userID, out mode)) Say(player, "LinkStatusV021", DescribeFloor(player, mode.Actions), Text(player, batches.ContainsKey(player.userID) ? "BatchActive" : "BatchNone"), Math.Max(0, Math.Ceiling(IdleSeconds - (Time.realtimeSinceStartup - mode.LastActivity))));
                    else if (sessions.ContainsKey(player.userID)) HandleCommand(player, new[] { "status" });
                    else Say(player, "LinkOff", Text(player, "Manual"));
                    return;
                }
                if (sub == "preview") { PreviewFloor(player); return; }
            }
            LinkAction actions = 0;
            foreach (string token in args.Select(a => a.ToLowerInvariant()))
            {
                LinkAction action;
                if (token == "h" || token == "harvest") action = LinkAction.Harvest | LinkAction.Clear;
                else if (token == "c" || token == "clone") action = LinkAction.Clone;
                else if (token == "p" || token == "plant") action = LinkAction.Plant;
                else { Say(player, "LinkArgs"); return; }
                if ((actions & action) != 0) { Say(player, "LinkArgs"); return; }
                actions |= action;
            }
            if (!linkingReady) { Say(player, "LinkUnavailable"); return; }
            if (actions == 0) actions = LinkAction.Harvest | LinkAction.Clone | LinkAction.Plant | LinkAction.Clear;
            FloorMode previous;
            float lastActivity = floors.TryGetValue(player.userID, out previous) ? previous.LastActivity : Time.realtimeSinceStartup;
            Close(player.userID, "ModeSwitch"); DisableFloor(player.userID, "ModeSwitch", false);
            TrackFloor(player.userID, new FloorMode { Player = player, Actions = actions, LastActivity = lastActivity });
            Say(player, "LinkOnV021", DescribeFloor(player, actions));
        }
        private string DescribeFloor(BasePlayer player, LinkAction actions)
        {
            var words = new List<string>();
            if ((actions & LinkAction.Harvest) != 0) words.Add(Text(player, "Harvest"));
            if ((actions & LinkAction.Clone) != 0) words.Add(Text(player, "Clone"));
            if ((actions & LinkAction.Plant) != 0) words.Add(Text(player, "Plant"));
            return string.Join(" + ", words.ToArray());
        }
        private void DisableFloor(ulong id, string reason, bool notice)
        {
            FloorMode mode;
            if (!floors.TryGetValue(id, out mode)) return;
            RemoveFloor(id); pendingTriggers.Remove(id);
            Batch batch;
            if (batches.TryGetValue(id, out batch)) FinishBatch(batch, reason);
            if (notice && mode.Player != null && mode.Player.IsConnected) Say(mode.Player, "LinkOff", Text(mode.Player, reason));
        }

        private void TouchFloor(FloorMode mode)
        {
            FloorMode current;
            if (mode != null && floors.TryGetValue(mode.Player.userID, out current) && current == mode)
                mode.LastActivity = Time.realtimeSinceStartup;
        }
        private Trigger Capture(GrowableEntity crop, BasePlayer player, LinkAction action)
        {
            FloorMode mode;
            if (automaticDepth != 0 || player == null || player.IsNpc || !player.IsConnected || player.IsDead() ||
                !floors.TryGetValue(player.userID, out mode) || (mode.Actions & action) == 0 ||
                crop == null || crop.IsDestroyed) return null;
            var root = crop.GetParentEntity() as PlanterBox;
            if (!TryRootAccess(player, root, out var cupboard) || !InReach(player, crop, 4f)) return null;
            string key = CropKey(crop); if (key == null) return null;
            var trigger = new Trigger { Mode = mode, Player = player, Root = root, Crop = crop, Action = action, Key = key,
                Harvests = HarvestCount(crop), InventoryBefore = CarriedAmount(player), PreviousOutput = delivery,
                Output = new Delivery { Player = player }, RootCupboard = cupboard, RootAccessCaptured = true };
            delivery = trigger.Output;
            return trigger;
        }
        private static void FruitPre(GrowableEntity __instance, BasePlayer player, bool eat, out Trigger __state)
        { __state = !eat && __instance.State == PlantProperties.State.Ripe ? linkInstance?.Capture(__instance, player, LinkAction.Harvest) : null; }
        private static void ClonePre(GrowableEntity __instance, BasePlayer player, out Trigger __state)
        { __state = __instance.CanClone(player) ? linkInstance?.Capture(__instance, player, LinkAction.Clone) : null; }
        private static void ClearPre(GrowableEntity __instance, BasePlayer receiver, out Trigger __state)
        { __state = __instance.State == PlantProperties.State.Dying ? linkInstance?.Capture(__instance, receiver, LinkAction.Clear) : null; }
        private static Exception CollectFinal(GrowableEntity __instance, Trigger __state, Exception __exception)
        {
            var p = linkInstance;
            if (p == null || __state == null) return __exception;
            try
            {
                bool success = __state.Action == LinkAction.Harvest ? HarvestCount(__instance) > __state.Harvests : __instance.IsDestroyed;
                if (success) p.TouchFloor(__state.Mode);
                if (__exception == null && success) p.QueueTrigger(__state);
            }
            finally { p.delivery = __state.PreviousOutput; }
            return __exception;
        }
        private static void BuildPre(Planner __instance, Construction.Target target, out Trigger __state)
        {
            __state = null; var p = linkInstance;
            if (p == null || p.automaticDepth != 0) return;
            BasePlayer player = __instance.GetOwnerPlayer(); FloorMode mode;
            var root = target.entity as PlanterBox; Item item = __instance.GetItem();
            if (player == null || !player.IsConnected || player.IsDead() || !p.floors.TryGetValue(player.userID, out mode) ||
                (mode.Actions & LinkAction.Plant) == 0 ||
                !TryRootAccess(player, root, out var cupboard) || !IsPlantable(item) || target.socket == null || !target.socket.female) return;
            __state = new Trigger { Mode = mode, Player = player, Root = root, Action = LinkAction.Plant,
                Key = SeedKey(item), Seed = item, SeedAmount = item.amount, BeltSlot = item.position, RootCupboard = cupboard, RootAccessCaptured = true };
        }
        private static Exception BuildFinal(BaseEntity __result, Trigger __state, Exception __exception)
        {
            var p = linkInstance;
            if (p == null || __state == null || __exception != null || !(__result is GrowableEntity) || __result.IsDestroyed ||
                __result.GetParentEntity() != __state.Root ||
                (!__state.Seed.IsRemoved() && __state.Seed.amount >= __state.SeedAmount)) return __exception;
            __state.Crop = (GrowableEntity)__result; __state.SelectedAfter = __state.Player.GetActiveItem();
            p.TouchFloor(__state.Mode); p.QueueTrigger(__state); return __exception;
        }
        private void QueueTrigger(Trigger trigger)
        {
            if (batches.ContainsKey(trigger.Player.userID) || pendingTriggers.ContainsKey(trigger.Player.userID)) return;
            pendingTriggers[trigger.Player.userID] = trigger;
            NextTick(() =>
            {
                Trigger current;
                if (!pendingTriggers.TryGetValue(trigger.Player.userID, out current) || current != trigger) return;
                pendingTriggers.Remove(trigger.Player.userID);
                BeginBatch(trigger);
            });
        }
        private static IEnumerable<Item> CarriedItems(BasePlayer player)
        {
            var backpack = player.inventory.GetBackpackWithInventory();
            return player.inventory.containerBelt.itemList.Concat(player.inventory.containerMain.itemList)
                .Concat(backpack?.contents?.itemList ?? Enumerable.Empty<Item>());
        }
        private static int CarriedAmount(BasePlayer player) => CarriedItems(player).Sum(i => i.amount);
        private static string CropKey(GrowableEntity crop)
        {
            if (crop == null || crop.Properties == null || crop.Properties.SeedItem == null || crop.Genes == null) return null;
            return crop.Properties.SeedItem.shortname + ":gene:" + GrowableGeneEncoding.EncodeGenesToInt(crop.Genes).ToString(CultureInfo.InvariantCulture);
        }
        private static int HarvestCount(GrowableEntity crop) => ReferenceEquals(crop, null) ? -1 : (int)HarvestCounter.GetValue(crop);
        private static bool CanUseOwnedFloor(BasePlayer player, PlanterBox planter)
        {
            if (player == null || planter == null || planter.IsDestroyed || planter.OwnerID == 0 || planter is PlanterBoxStatic || planter.PlantPot) return false;
            if (planter.OwnerID == player.userID) return true;
            var team = RelationshipManager.ServerInstance.FindTeam(player.currentTeam);
            return team != null && team.members.Contains(planter.OwnerID);
        }
        private static bool TryRootAccess(BasePlayer player, PlanterBox planter, out BuildingPrivlidge cupboard)
        {
            cupboard = null;
            if (!CanUse(player, planter) || planter is PlanterBoxStatic || planter.PlantPot) return false;
            cupboard = planter.GetBuildingPrivilege();
            return cupboard == null || cupboard.IsAuthed(player);
        }
        private static bool CanUseFloor(BasePlayer player, PlanterBox planter) => TryRootAccess(player, planter, out var cupboard);
        private static bool ValidRootAccess(Trigger trigger)
        {
            var cupboard = trigger.RootCupboard;
            return trigger.RootAccessCaptured && CanUseOwnedFloor(trigger.Player, trigger.Root) &&
                (ReferenceEquals(cupboard, null) || cupboard != null && !cupboard.IsDestroyed && cupboard.IsAuthed(trigger.Player));
        }

        private static void GivePre(BasePlayer __instance, Item item)
        {
            var context = linkInstance?.delivery;
            if (context != null && context.Player == __instance && item != null) context.NativeItems.Add(item);
        }
        private static void DropPre(Item __instance, ref Vector3 vPos, ref Vector3 vVelocity, out int __state)
        {
            __state = 0; var context = linkInstance?.delivery;
            if (context == null || context.Player == null || __instance == null || __instance.amount <= 0) return;
            // Native recipient tracking plus the existing medicine plugin's foot-drop
            // position excludes unrelated players' drops in nested plugin callbacks.
            if (!context.NativeItems.Contains(__instance) &&
                Vector3.Distance(vPos, context.Player.transform.position + Vector3.up * .25f) > .01f) return;
            __state = __instance.amount;
            vPos = context.Player.transform.position + Vector3.up * .25f; vVelocity = Vector3.zero;
        }
        private static void DropPost(Item __instance, BaseEntity __result, int __state)
        {
            var p = linkInstance; var context = p?.delivery;
            if (context == null || __state <= 0) return;
            if (__result != null) { context.Dropped += __state; return; }
            context.Failed = true;
            if (__instance != null && !__instance.IsRemoved() && __instance.parent == null && __instance.amount > 0)
            {
                if (p.failedDropItems.Add(__instance))
                    p.failedDrops.Add(new FailedDrop { Item = __instance, Player = context.Player, Position = context.Player.transform.position + Vector3.up * .25f });
                p.PrintError("PlantLink output drop failed; batch stopped and original item retained for retry.");
            }
            else p.PrintError("PlantLink output drop failed; batch stopped. Original item is in a container or unavailable; inspect native delivery before recovery.");
        }
        private static Exception DropFinal(Item __instance, BaseEntity __result, int __state, Exception __exception)
        {
            DropPost(__instance, __result, __state);
            return __exception;
        }
        private bool ScopedTarget(Construction.Target target, Construction component)
        {
            var scope = plantScope;
            return scope != null && automaticDepth > 0 && scope.Component == component &&
                target.player == scope.Batch.Trigger.Player && target.entity == scope.Target.entity && target.socket == scope.Target.socket &&
                target.valid && Vector3.SqrMagnitude(target.position - scope.Target.position) < .001f &&
                ValidBatch(scope.Batch) && CanUseOwnedFloor(target.player, target.entity as PlanterBox) &&
                SeedKey(scope.Planner.GetItem()) == scope.Batch.Trigger.Key;
        }
        private static bool PlannerLosPre(Construction.Target target, Construction component, ref bool __result)
        {
            if (linkInstance == null || !linkInstance.ScopedTarget(target, component)) return true;
            __result = true; return false;
        }
        private static bool PlacementLosPre(Construction construction, Construction.Target target, ref bool __result)
        {
            if (linkInstance == null || !linkInstance.ScopedTarget(target, construction)) return true;
            __result = true; return false;
        }
        private static void PlacementPre(Construction common, ref Construction.Target target, out bool __state)
        {
            var p = linkInstance; __state = p?.plantScope?.DistanceAllowed ?? false;
            if (p?.plantScope != null) p.plantScope.DistanceAllowed = p.ScopedTarget(target, common);
        }
        private static Exception PlacementFinal(bool __state, Exception __exception)
        { if (linkInstance?.plantScope != null) linkInstance.plantScope.DistanceAllowed = __state; return __exception; }
        private static float PlacementDistance(Vector3 a, Vector3 b)
        {
            var p = linkInstance;
            return p?.plantScope?.DistanceAllowed == true &&
                Vector3.Distance(a, p.plantScope.Target.GetWorldPosition()) < .5f ? 0f : Vector3.Distance(a, b);
        }
        private static IEnumerable<CodeInstruction> PlacementDistancePatch(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var distance = AccessTools.Method(typeof(Vector3), "Distance", new[] { typeof(Vector3), typeof(Vector3) });
            var field = AccessTools.Field(typeof(Construction), "maxplaceDistance");
            int changed = 0;
            for (int i = 0; i + 2 < code.Count; i++)
                if (code[i].Calls(distance) && code[i + 2].LoadsField(field))
                { code[i].operand = AccessTools.Method(typeof(PlantLink), nameof(PlacementDistance)); changed++; }
            if (changed != 1) throw new InvalidOperationException("Construction placement distance IL changed; floor mode stays disabled.");
            return code;
        }

        private static Geometry ReadGeometry(PlanterBox planter, bool polygon = true)
        {
            if (planter == null || planter.IsDestroyed) return null;
            var hits = Physics.RaycastAll(planter.transform.position + Vector3.up * SupportProbeUp, Vector3.down, SupportProbeLength,
                ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance);
            foreach (var hit in hits)
            {
                var block = hit.collider.GetComponentInParent<BuildingBlock>();
                if (block == null || block.IsDestroyed || !(block.ShortPrefabName.Contains("floor") || block.ShortPrefabName.Contains("foundation"))) continue;
                uint building = planter.buildingID != 0 ? planter.buildingID : block.buildingID;
                if (building == 0 || block.buildingID != building) return null;
                return new Geometry { Planter = planter, Building = building, Height = hit.point.y,
                    Polygon = polygon ? Footprint(planter) : null, Position = planter.transform.position, Rotation = planter.transform.rotation };
            }
            return null;
        }
        private static Vector2[] Footprint(PlanterBox planter)
        {
            // Server collision meshes describe triangular planters more accurately than their rectangular bounds.
            var points = new List<Vector2>();
            foreach (var collider in planter.GetComponentsInChildren<Collider>())
            {
                if (!collider.enabled || collider.isTrigger || collider.GetComponentInParent<BaseEntity>() != planter) continue;
                var mesh = collider as MeshCollider;
                if (mesh != null && mesh.sharedMesh != null && mesh.sharedMesh.isReadable)
                {
                    foreach (Vector3 v in mesh.sharedMesh.vertices)
                    { Vector3 world = mesh.transform.TransformPoint(v); points.Add(new Vector2(world.x, world.z)); }
                }
                var box = collider as BoxCollider;
                if (box != null)
                    foreach (float x in new[] { box.center.x - box.size.x / 2, box.center.x + box.size.x / 2 })
                        foreach (float z in new[] { box.center.z - box.size.z / 2, box.center.z + box.size.z / 2 })
                        { Vector3 world = box.transform.TransformPoint(new Vector3(x, box.center.y, z)); points.Add(new Vector2(world.x, world.z)); }
            }
            var result = ConvexHull(points);
            if (result.Length >= 3) return result;
            points.Clear(); var bounds = planter.bounds;
            foreach (float x in new[] { bounds.min.x, bounds.max.x })
                foreach (float z in new[] { bounds.min.z, bounds.max.z })
                { Vector3 world = planter.transform.TransformPoint(new Vector3(x, 0f, z)); points.Add(new Vector2(world.x, world.z)); }
            return ConvexHull(points);
        }
        private static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
        private static Vector2[] ConvexHull(IEnumerable<Vector2> input)
        {
            var points = input.Distinct().OrderBy(v => v.x).ThenBy(v => v.y).ToArray();
            if (points.Length < 3) return points;
            var hull = new List<Vector2>();
            foreach (var point in points)
            { while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], point) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(point); }
            int lower = hull.Count;
            for (int i = points.Length - 2; i >= 0; i--)
            { while (hull.Count > lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], points[i]) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(points[i]); }
            hull.RemoveAt(hull.Count - 1); return hull.ToArray();
        }
        private static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
        {
            Vector2 d = b - a;
            float t = d.sqrMagnitude < .000001f ? 0 : Mathf.Clamp01(Vector2.Dot(point - a, d) / d.sqrMagnitude);
            return Vector2.Distance(point, a + d * t);
        }
        private static float PolygonGap(Vector2[] a, Vector2[] b)
        {
            if (a.Length < 3 || b.Length < 3) return float.PositiveInfinity;
            bool separated = false;
            foreach (var polygon in new[] { a, b })
                for (int i = 0; i < polygon.Length; i++)
                {
                    Vector2 edge = polygon[(i + 1) % polygon.Length] - polygon[i]; var axis = new Vector2(-edge.y, edge.x);
                    float minA = a.Min(v => Vector2.Dot(v, axis)), maxA = a.Max(v => Vector2.Dot(v, axis));
                    float minB = b.Min(v => Vector2.Dot(v, axis)), maxB = b.Max(v => Vector2.Dot(v, axis));
                    if (maxA < minB || maxB < minA) separated = true;
                }
            if (!separated) return 0f;
            float distance = float.PositiveInfinity;
            foreach (var point in a) for (int i = 0; i < b.Length; i++) distance = Math.Min(distance, SegmentDistance(point, b[i], b[(i + 1) % b.Length]));
            foreach (var point in b) for (int i = 0; i < a.Length; i++) distance = Math.Min(distance, SegmentDistance(point, a[i], a[(i + 1) % a.Length]));
            return distance;
        }
        private static bool TryFloorRange(Vector2[] polygon, float padding, out FloorRange range)
        {
            range = default(FloorRange);
            if (polygon == null || polygon.Length < 3) return false;
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            foreach (var point in polygon)
            {
                if (float.IsNaN(point.x) || float.IsNaN(point.y) || float.IsInfinity(point.x) || float.IsInfinity(point.y)) return false;
                minX = Math.Min(minX, point.x); minY = Math.Min(minY, point.y); maxX = Math.Max(maxX, point.x); maxY = Math.Max(maxY, point.y);
            }
            // Conservative broad phase only; the original polygon test still decides adjacency.
            double margin = padding <= 0 ? 0 : padding + .001d + Math.Max(Math.Max(Math.Abs(minX), Math.Abs(maxX)), Math.Max(Math.Abs(minY), Math.Abs(maxY))) * .000001d;
            minX = Math.Floor((minX - margin) / 4d); minY = Math.Floor((minY - margin) / 4d);
            maxX = Math.Floor((maxX + margin) / 4d); maxY = Math.Floor((maxY + margin) / 4d);
            if (minX <= int.MinValue || minY <= int.MinValue || maxX >= int.MaxValue || maxY >= int.MaxValue) return false;
            long width = (long)maxX - (long)minX + 1, height = (long)maxY - (long)minY + 1;
            if (width > 64 || height > 64 || width * height > 64) return false;
            range = new FloorRange { MinX = (int)minX, MaxX = (int)maxX, MinY = (int)minY, MaxY = (int)maxY }; return true;
        }
        private static long FloorCell(int x, int y) => ((long)x << 32) | (uint)y;
        private static void IndexFloorNode(Dictionary<long, List<Geometry>> cells, List<Geometry> fallback, Geometry node)
        {
            if (!TryFloorRange(node.Polygon, 0, out var range)) { fallback.Add(node); return; }
            for (int x = range.MinX; x <= range.MaxX; x++) for (int y = range.MinY; y <= range.MaxY; y++)
            {
                long key = FloorCell(x, y);
                if (!cells.TryGetValue(key, out var entries)) cells.Add(key, entries = new List<Geometry>());
                entries.Add(node);
            }
        }
        private static IEnumerable<Geometry> NearbyFloorNodes(Dictionary<long, List<Geometry>> cells, List<Geometry> fallback, List<Geometry> nodes, Geometry current)
        {
            if (!TryFloorRange(current.Polygon, NeighborGap + .0001f, out var range))
            { foreach (var node in nodes) yield return node; yield break; }
            // Null steps retain the budget charge for duplicate entries in overlapping cells.
            var visited = new HashSet<Geometry>();
            foreach (var node in fallback) yield return visited.Add(node) ? node : null;
            for (int x = range.MinX; x <= range.MaxX; x++) for (int y = range.MinY; y <= range.MaxY; y++)
                if (cells.TryGetValue(FloorCell(x, y), out var entries))
                    foreach (var node in entries) yield return visited.Add(node) ? node : null;
        }
        private IEnumerable<int> FindFloor(BasePlayer player, PlanterBox root, FloorSearch search, Trigger access = null)
        {
            Geometry start = ReadGeometry(root);
            yield return 0;
            if (start == null || (access == null ? !CanUseFloor(player, root) : !ValidRootAccess(access))) yield break;
            if (!buildingRevisions.TryGetValue(start.Building, out var revision))
                buildingRevisions.Add(start.Building, revision = new BuildingRevision());
            revision.Readers++;
            var nodes = new List<Geometry>();
            try
            {
                int retries = 0;
                long stableVersion = 0; BuildingManager.Building stableBuilding = null;
                while (true)
                {
                    bool changed = false;
                    long version = revision.Value;
                    nodes.Clear();
                    var building = BuildingManager.server.GetBuilding(start.Building);
                    var candidates = building == null ? Enumerable.Empty<BaseEntity>() : building.decayEntities.Cast<BaseEntity>();
                    using (var iterator = candidates.GetEnumerator())
                        while (true)
                        {
                            if (revision.Value != version || BuildingManager.server.GetBuilding(start.Building) != building) { changed = true; break; }
                            bool more;
                            try { more = iterator.MoveNext(); }
                            catch (InvalidOperationException) { changed = true; more = false; }
                            if (!more) break;
                            var planter = iterator.Current as PlanterBox;
                            yield return 0;
                            if (revision.Value != version || BuildingManager.server.GetBuilding(start.Building) != building) { changed = true; break; }
                            if (planter == null || planter.IsDestroyed || planter.buildingID != start.Building) continue;
                            float probeTop = planter.transform.position.y + SupportProbeUp;
                            if (probeTop + .01f < start.Height - FloorTolerance || probeTop - SupportProbeLength - .01f > start.Height + FloorTolerance) continue;
                            if (!CanUseOwnedFloor(player, planter)) continue;
                            Geometry node = planter == root ? start : ReadGeometry(planter);
                            if (node != null && node.Building == start.Building && Math.Abs(node.Height - start.Height) <= FloorTolerance) nodes.Add(node);
                        }
                    // Check after a real frame boundary, after native building maintenance finishes.
                    if (!changed) { yield return 2; changed = revision.Value != version || BuildingManager.server.GetBuilding(start.Building) != building; }
                    if (!changed) { stableVersion = version; stableBuilding = building; break; }
                    if (++retries >= 3) { search.Interrupted = true; yield break; }
                    // The live building set changed while we yielded. Discard the partial pass;
                    // retry from its current set instead of acting on incomplete connectivity.
                    yield return 0;
                }
                var cells = new Dictionary<long, List<Geometry>>(); var fallback = new List<Geometry>();
                foreach (var node in nodes)
                {
                    if (revision.Value != stableVersion || BuildingManager.server.GetBuilding(start.Building) != stableBuilding)
                    { search.Interrupted = true; yield break; }
                    IndexFloorNode(cells, fallback, node); yield return 0;
                }
                var result = new List<Geometry> { start }; var seen = new HashSet<PlanterBox> { root }; var queue = new Queue<Geometry>(); queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    Geometry current = queue.Dequeue();
                    foreach (Geometry next in NearbyFloorNodes(cells, fallback, nodes, current))
                    {
                        yield return 0;
                        if (revision.Value != stableVersion || BuildingManager.server.GetBuilding(start.Building) != stableBuilding)
                        { search.Interrupted = true; yield break; }
                        if (next == null || seen.Contains(next.Planter) || PolygonGap(current.Polygon, next.Polygon) > NeighborGap + .0001f) continue;
                        seen.Add(next.Planter); result.Add(next); queue.Enqueue(next);
                        if (result.Count > MaxLinkedPlanters) { search.TooLarge = true; yield break; }
                    }
                }
                if (revision.Value != stableVersion || BuildingManager.server.GetBuilding(start.Building) != stableBuilding)
                { search.Interrupted = true; yield break; }
                // Only the connected result is sorted; its size is limited to 512.
                search.Revision = revision; search.Version = stableVersion; search.Building = stableBuilding;
                search.Area.AddRange(result.OrderBy(n => Vector3.SqrMagnitude(n.Planter.transform.position - root.transform.position)).ThenBy(n => n.Planter.net.ID.Value));
            }
            finally { if (--revision.Readers == 0) buildingRevisions.Remove(start.Building); }
        }
        private static void BuildingChanged(BuildingManager.Building __instance)
        {
            var p = linkInstance;
            if (p != null && __instance != null && p.buildingRevisions.TryGetValue(__instance.ID, out var revision)) revision.Value++;
        }
        private void PreviewFloor(BasePlayer player)
        {
            PlanterBox root = null;
            foreach (var hit in Physics.RaycastAll(player.eyes.HeadRay(), 4f, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
            {
                BaseEntity entity = hit.collider.GetComponentInParent<BaseEntity>();
                root = entity as PlanterBox ?? entity?.GetParentEntity() as PlanterBox;
                if (root != null && !InReach(player, root, hit.point, 4f)) root = null;
                // The first solid hit decides the target; do not preview through a wall.
                break;
            }
            if (!pendingPreviews.Add(player.userID)) return;
            if (!ScheduleSteps(PreviewSteps(player, root).GetEnumerator(), null)) pendingPreviews.Remove(player.userID);
        }
        private IEnumerable<int> PreviewSteps(BasePlayer player, PlanterBox root)
        {
            try
            {
                var search = new FloorSearch();
                foreach (int step in FindFloor(player, root, search))
                { if (player == null || !player.IsConnected || player.IsDead()) yield break; yield return step; }
                if (search.Interrupted) { Say(player, "FarmBusy"); yield break; }
                if (search.TooLarge) { Say(player, "AreaTooLarge"); yield break; }
                if (search.Area.Count == 0) { Say(player, "LinkNoFarm"); yield break; }
                int empty = 0;
                foreach (var node in search.Area)
                { if (CanUseOwnedFloor(player, node.Planter)) empty += FemaleSockets(node.Planter).Count(s => !node.Planter.IsOccupied(s)); yield return 0; }
                Say(player, "LinkPreview", search.Area.Count, empty, NeighborGap, FloorTolerance);
            }
            finally { pendingPreviews.Remove(player.userID); }
        }
        private static Socket_Base[] FemaleSockets(PlanterBox planter) => (PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID) ?? new Socket_Base[0]).Where(s => s != null && s.female).ToArray();

        private void BeginBatch(Trigger trigger)
        {
            BasePlayer player = trigger.Player; FloorMode mode;
            if (!linkingReady || !player.IsConnected || player.IsDead() || !floors.TryGetValue(player.userID, out mode) || mode != trigger.Mode || batches.ContainsKey(player.userID)) return;
            var batch = new Batch { Trigger = trigger, Started = Time.realtimeSinceStartup, BeltSlot = trigger.BeltSlot,
                RootPosition = trigger.Root.transform.position, RootRotation = trigger.Root.transform.rotation };
            if (trigger.Action == LinkAction.Plant)
            {
                batch.Planted = 1;
                batch.NaturalExhaustion = trigger.Seed.IsRemoved() || trigger.Seed.amount <= 0;
                batch.ExpectedAfterExhaustion = trigger.SelectedAfter;
                if (player.GetActiveItem() != trigger.SelectedAfter) batch.StopReason = "SeedChanged";
                if (player.IsInCreativeMode) batch.StopReason = "Creative";
            }
            else
            {
                if (trigger.Action == LinkAction.Harvest) batch.Harvested = 1;
                else if (trigger.Action == LinkAction.Clone) batch.Cloned = 1;
                else batch.Cleared = 1;
                batch.InBag = Math.Max(0, CarriedAmount(player) - trigger.InventoryBefore);
                batch.Dropped = trigger.Output.Dropped;
                if (trigger.Output.Failed) batch.StopReason = "DeliveryFailed";
            }
            batches[player.userID] = batch;
            if (!ScheduleSteps(PrepareBatch(batch).GetEnumerator(), batch)) FinishBatch(batch, "BatchInterrupted");
        }
        private IEnumerable<int> PrepareBatch(Batch batch)
        {
            var trigger = batch.Trigger; var player = trigger.Player;
            var search = new FloorSearch();
            foreach (int step in FindFloor(player, trigger.Root, search, trigger))
            {
                if (!PreparingBatch(batch)) { FinishBatch(batch, batch.StopReason ?? "AreaChanged"); yield break; }
                yield return step;
            }
            if (search.Interrupted) { FinishBatch(batch, "AreaChanged"); yield break; }
            if (search.TooLarge || search.Area.Count == 0)
            {
                batches.Remove(player.userID);
                Say(player, search.TooLarge ? "AreaTooLarge" : "LinkNoFarm"); yield break;
            }
            var area = search.Area; batch.DiscoveredArea = area;
            batch.Revision = search.Revision; batch.Version = search.Version; batch.SceneBuilding = search.Building;
            batch.Revision.Readers++; buildingRevisions[batch.SceneBuilding.ID] = batch.Revision;
            var root = area.First(n => n.Planter == trigger.Root);
            batch.Building = root.Building; batch.Height = root.Height; batch.Planters = area.Count;
            foreach (var node in area) { batch.Area.Add(node.Planter, node); yield return 0; }
            if (trigger.Action == LinkAction.Plant)
            {
                foreach (Geometry node in area) foreach (var socket in FemaleSockets(node.Planter))
                {
                    if (!node.Planter.IsOccupied(socket)) batch.Work.Add(new Work { Planter = node.Planter, Socket = socket, Action = LinkAction.Plant });
                    yield return 0;
                }
            }
            else
            {
                foreach (Geometry node in area)
                {
                    if (node.Planter.children == null) continue;
                    foreach (var crop in node.Planter.children.OfType<GrowableEntity>().OrderBy(c => c.net.ID.Value).ToArray())
                    {
                        yield return 0;
                        if (crop == null || crop.IsDestroyed || CropKey(crop) != trigger.Key) continue;
                        if (crop == trigger.Crop)
                        {
                            if (trigger.Action == LinkAction.Harvest && crop.State == PlantProperties.State.Dying)
                                batch.Work.Add(new Work { Planter = node.Planter, Crop = crop, Action = LinkAction.Clear });
                            continue;
                        }
                        LinkAction action = trigger.Action;
                        if (action == LinkAction.Harvest && crop.State == PlantProperties.State.Dying) action = LinkAction.Clear;
                        if (action == LinkAction.Harvest && crop.State != PlantProperties.State.Ripe ||
                            action == LinkAction.Clone && !crop.CanClone(player) || action == LinkAction.Clear && crop.State != PlantProperties.State.Dying)
                        { batch.Skipped++; continue; }
                        batch.Work.Add(new Work { Planter = node.Planter, Crop = crop, Action = action });
                    }
                }
            }
            batch.Prepared = true;
            yield return 0;
            while (batches.TryGetValue(player.userID, out var current) && current == batch)
            {
                if (!ValidBatch(batch)) { FinishBatch(batch, batch.StopReason ?? "AreaChanged"); yield break; }
                if (batch.Cursor >= batch.Work.Count) { FinishBatch(batch, "BatchDone"); yield break; }
                Work work = batch.Work[batch.Cursor++];
                if (!ValidWork(batch, work, true)) batch.Skipped++;
                else if (work.Action == LinkAction.Plant) PlantLinked(batch, work); else CollectLinked(batch, work);
                yield return 1;
            }
        }
        private bool PreparingBatch(Batch batch)
        {
            var p = batch.Trigger.Player; var root = batch.Trigger.Root;
            // Discovery is read-only. The trigger owns the cached TC authorization;
            // ValidBatch rechecks it before mutation, without per-yield TC discovery.
            return p != null && p.IsConnected && !p.IsDead() && root != null && !root.IsDestroyed && batch.StopReason == null &&
                batches.TryGetValue(p.userID, out var current) && current == batch &&
                floors.TryGetValue(p.userID, out var mode) && mode == batch.Trigger.Mode &&
                Time.realtimeSinceStartup - batch.Started <= 180f && Time.realtimeSinceStartup - mode.LastActivity < IdleSeconds &&
                Vector3.Distance(batch.RootPosition, batch.Trigger.Root.transform.position) <= .05f &&
                Quaternion.Angle(batch.RootRotation, batch.Trigger.Root.transform.rotation) <= 1f;
        }
        private bool ValidBatch(Batch batch)
        {
            var player = batch.Trigger.Player; FloorMode mode;
            if (player == null || !player.IsConnected || player.IsDead() ||
                batch.Revision == null || batch.Revision.Value != batch.Version || BuildingManager.server.GetBuilding(batch.Building) != batch.SceneBuilding ||
                !floors.TryGetValue(player.userID, out mode) || mode != batch.Trigger.Mode || batch.StopReason != null ||
                Time.realtimeSinceStartup - mode.LastActivity >= IdleSeconds ||
                !ValidRootAccess(batch.Trigger) || Time.realtimeSinceStartup - batch.Started > 180f) return false;
            var root = ReadGeometry(batch.Trigger.Root, false); Geometry original;
            return root != null && batch.Area.TryGetValue(batch.Trigger.Root, out original) &&
                Vector3.Distance(root.Position, original.Position) <= .05f && Quaternion.Angle(root.Rotation, original.Rotation) <= 1f &&
                root.Building == batch.Building && Math.Abs(root.Height - batch.Height) <= FloorTolerance;
        }
        private bool ValidWork(Batch batch, Work work, bool batchValidated = false)
        {
            if ((!batchValidated && !ValidBatch(batch)) || !CanUseOwnedFloor(batch.Trigger.Player, work.Planter)) return false;
            Geometry node = ReadGeometry(work.Planter, false); Geometry original;
            return node != null && batch.Area.TryGetValue(work.Planter, out original) &&
                Vector3.Distance(node.Position, original.Position) <= .05f && Quaternion.Angle(node.Rotation, original.Rotation) <= 1f &&
                node.Building == batch.Building && Math.Abs(node.Height - batch.Height) <= FloorTolerance;
        }
        private bool ScheduleSteps(IEnumerator<int> steps, Batch batch)
        {
            if (scheduledJobs >= MaximumScheduledJobs) { steps.Dispose(); return false; }
            scheduledJobs++;
            stepJobs.Enqueue(new StepJob { Steps = steps, Batch = batch }); return true;
        }
        private void MaintainLinking()
        {
            if (!maintenanceQueued && ScheduleSteps(MaintenanceSteps().GetEnumerator(), null)) maintenanceQueued = true;
        }
        private IEnumerable<int> MaintenanceSteps()
        {
            try
            {
                foreach (int step in RetryDropSteps()) yield return step;
                int remaining = floorOrder.Count;
                while (remaining > 0 && floorOrder.First != null)
                {
                    var node = floorOrder.First; var mode = node.Value;
                    floorOrder.Remove(node); floorOrder.AddLast(node); remaining--;
                    if (Time.realtimeSinceStartup - mode.LastActivity >= IdleSeconds)
                        DisableFloor(mode.Owner, "Idle", true);
                    yield return 0;
                }
            }
            finally { maintenanceQueued = false; }
        }
        private void OnTick() => RunBatches();
        private void RunBatches()
        {
            if (runningSteps) return;
            if (Time.realtimeSinceStartup - lastMaintenance >= .1f) { lastMaintenance = Time.realtimeSinceStartup; MaintainLinking(); }
            if (workFrame != Time.frameCount)
            { workFrame = Time.frameCount; frameSteps = frameAttempts = 0; frameMilliseconds = 0; }
            // Preserve the original 0.1 s / 8 per player / 64 total execution cadence.
            // Preparation and maintenance can use the intervening frames.
            if (Time.realtimeSinceStartup + .0001f >= nextExecutionWindow)
            { executionWindow++; windowAttempts = 0; nextExecutionWindow = Time.realtimeSinceStartup + .1f; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            runningSteps = true;
            int blocked = 0;
            try
            {
                while (stepJobs.Count > 0 && frameSteps < PreparationStepsPerFrame && frameMilliseconds + clock.Elapsed.TotalMilliseconds < 2)
                {
                    var job = stepJobs.Dequeue();
                    if (job.Frame != workFrame) { job.Frame = workFrame; job.Attempts = 0; }
                    if (job.Window != executionWindow) { job.Window = executionWindow; job.WindowAttempts = 0; }
                    if (job.Batch != null && (!batches.TryGetValue(job.Batch.Trigger.Player.userID, out var current) || current != job.Batch))
                    {
                        job.Steps.Dispose();
                        if (!job.Batch.Finishing) { scheduledJobs--; continue; }
                        job.Steps = FinishBatchSteps(job.Batch).GetEnumerator(); job.Batch = null;
                    }
                    if (job.ReadyFrame > workFrame || job.Batch?.Prepared == true && (job.Attempts >= AttemptsPerTick || frameAttempts >= GlobalAttemptsPerTick || job.WindowAttempts >= AttemptsPerTick || windowAttempts >= GlobalAttemptsPerTick))
                    { stepJobs.Enqueue(job); if (++blocked >= stepJobs.Count) break; continue; }
                    blocked = 0; frameSteps++;
                    bool more = false;
                    try
                    {
                        more = job.Steps.MoveNext();
                        if (more && job.Steps.Current == 1) { job.Attempts++; frameAttempts++; job.WindowAttempts++; windowAttempts++; }
                        if (more && job.Steps.Current == 2) job.ReadyFrame = workFrame + 1;
                    }
                    catch (Exception ex)
                    {
                        PrintError("PlantLink queued operation failed: " + ex.Message);
                        if (job.Batch != null) FinishBatch(job.Batch, job.Batch.StopReason ?? "BatchInterrupted");
                    }
                    if (job.Batch?.Finishing == true)
                    {
                        job.Steps.Dispose(); job.Steps = FinishBatchSteps(job.Batch).GetEnumerator(); job.Batch = null; more = true;
                    }
                    if (more) stepJobs.Enqueue(job); else { job.Steps.Dispose(); scheduledJobs--; }
                }
            }
            finally { frameMilliseconds += clock.Elapsed.TotalMilliseconds; runningSteps = false; }
        }
        private void CollectLinked(Batch batch, Work work)
        {
            var crop = work.Crop; BasePlayer player = batch.Trigger.Player;
            if (crop == null || crop.IsDestroyed || crop.GetParentEntity() != work.Planter || CropKey(crop) != batch.Trigger.Key ||
                work.Action == LinkAction.Harvest && crop.State != PlantProperties.State.Ripe ||
                work.Action == LinkAction.Clone && !crop.CanClone(player) ||
                work.Action == LinkAction.Clear && (crop.State != PlantProperties.State.Dying || crop.Properties.removeDyingItem == null))
            { batch.Skipped++; return; }
            int before = CarriedAmount(player), harvests = HarvestCount(crop); Delivery previous = delivery;
            var output = new Delivery { Player = player }; delivery = output; automaticDepth++;
            try
            {
                if (work.Action == LinkAction.Harvest) crop.PickFruit(player);
                else if (work.Action == LinkAction.Clone) TakeClonesMethod.Invoke(crop, new object[] { player });
                else crop.RemoveDying(player);
            }
            catch (Exception ex) { PrintError("PlantLink collection failed: " + ex.Message); batch.StopReason = "BatchInterrupted"; }
            finally { automaticDepth--; delivery = previous; }
            batch.InBag += Math.Max(0, CarriedAmount(player) - before); batch.Dropped += output.Dropped;
            if (output.Failed) batch.StopReason = "DeliveryFailed";
            bool success = work.Action == LinkAction.Harvest ? HarvestCount(crop) > harvests : crop.IsDestroyed;
            if (!success) { batch.Skipped++; return; }
            TouchFloor(batch.Trigger.Mode);
            if (work.Action == LinkAction.Harvest)
            {
                batch.Harvested++;
                if (!crop.IsDestroyed && crop.State == PlantProperties.State.Dying)
                    batch.Work.Insert(batch.Cursor, new Work { Planter = work.Planter, Crop = crop, Action = LinkAction.Clear });
            }
            else if (work.Action == LinkAction.Clone) batch.Cloned++;
            else batch.Cleared++;
        }
        private bool AcquireSeed(Batch batch)
        {
            var player = batch.Trigger.Player; Item held = player.GetActiveItem();
            if (SeedKey(held) == batch.Trigger.Key) { batch.BeltSlot = held.position; batch.NaturalExhaustion = false; return true; }
            if (!batch.NaturalExhaustion) { batch.StopReason = "SeedChanged"; return false; }
            Item candidate = CarriedItems(player)
                .FirstOrDefault(i => IsPlantable(i) && SeedKey(i) == batch.Trigger.Key);
            if (candidate == null) { batch.StopReason = "NoSeeds"; return false; }
            if (candidate.parent != player.inventory.containerBelt && !candidate.MoveToContainer(player.inventory.containerBelt, batch.BeltSlot))
            { batch.StopReason = "NoSeeds"; return false; }
            player.UpdateActiveItem(candidate.uid);
            if (player.GetActiveItem() != candidate) { batch.StopReason = "SeedChanged"; return false; }
            batch.NaturalExhaustion = false; return true;
        }
        private void PlantLinked(Batch batch, Work work)
        {
            if (work.Planter.IsOccupied(work.Socket)) { batch.Skipped++; return; }
            if (!AcquireSeed(batch)) { batch.Cursor--; return; }
            BasePlayer player = batch.Trigger.Player; var planner = player.GetHeldEntity() as Planner; Item seed = player.GetActiveItem();
            if (player.IsInCreativeMode || planner == null || !IsPlantable(seed) || planner.GetItem() != seed || planner.GetDeployable() == null)
            { batch.StopReason = player.IsInCreativeMode ? "Creative" : "SeedChanged"; batch.Cursor--; return; }
            var construction = PrefabAttribute.server.Find<Construction>(planner.GetDeployable().prefabID);
            if (construction == null) { batch.StopReason = "BatchInterrupted"; batch.Cursor--; return; }
            Vector3 position = work.Planter.transform.TransformPoint(work.Socket.worldPosition);
            var target = new Construction.Target { entity = work.Planter, ray = new Ray(position + Vector3.up, Vector3.down),
                position = position, normal = Vector3.up, rotation = Vector3.zero, player = player, valid = true, socket = work.Socket, buildingBlocked = true };
            int before = seed.amount; var previous = plantScope;
            plantScope = new PlantScope { Batch = batch, Planner = planner, Component = construction, Target = target }; automaticDepth++;
            BaseEntity created = null;
            try { created = planner.DoBuild(target, construction); }
            catch (Exception ex) { PrintError("PlantLink planting failed: " + ex.Message); batch.StopReason = "BatchInterrupted"; }
            finally { automaticDepth--; plantScope = previous; }
            bool paid = seed.IsRemoved() || seed.amount < before;
            if (created is GrowableEntity && !created.IsDestroyed && created.GetParentEntity() == work.Planter && paid) { batch.Planted++; TouchFloor(batch.Trigger.Mode); }
            else
            {
                batch.Skipped++;
                // An unexpected free native placement must never become a second automatic operation.
                if (created != null && !paid) batch.StopReason = "BatchInterrupted";
            }
            if (seed.IsRemoved() || seed.amount <= 0) batch.NaturalExhaustion = true;
        }
        private void FloorItemChanged(BasePlayer player, Item oldItem, Item newItem)
        {
            Batch batch;
            if (!batches.TryGetValue(player.userID, out batch) || batch.Trigger.Action != LinkAction.Plant) return;
            if (plantScope?.Batch == batch && IsSeedOrCloneType(oldItem) && (oldItem.IsRemoved() || oldItem.amount <= 0))
            { batch.NaturalExhaustion = true; batch.ExpectedAfterExhaustion = newItem; return; }
            if (SeedKey(newItem) == batch.Trigger.Key) { batch.BeltSlot = newItem.position; return; }
            // UpdateActiveItem during our own refill is allowed; deliberate template/tool changes stop only this batch.
            if (!batch.NaturalExhaustion || newItem != batch.ExpectedAfterExhaustion) batch.StopReason = "SeedChanged";
        }
        private void FinishBatch(Batch batch, string reason)
        {
            if (batch.Finishing) return;
            batches.Remove(batch.Trigger.Player.userID);
            batch.Finishing = true; batch.FinishReason = reason;
            if (batch.Revision != null)
            {
                if (--batch.Revision.Readers == 0) buildingRevisions.Remove(batch.SceneBuilding.ID);
                batch.Revision = null;
            }
            // The queued job becomes the summary scan; no second queue entry is allocated.
            // Unload sends the existing mode-close notice and releases these references directly.
            if (linkingReady && batch.Area.Count == 0)
                SayBatchSummary(batch);
        }
        private IEnumerable<int> FinishBatchSteps(Batch batch)
        {
            batch.Remaining = 0;
            if (batch.Trigger.Action == LinkAction.Plant)
                foreach (var node in batch.DiscoveredArea ?? Enumerable.Empty<Geometry>())
                {
                    var planter = node.Planter;
                    if (planter != null && !planter.IsDestroyed)
                        batch.Remaining += FemaleSockets(planter).Count(socket => !planter.IsOccupied(socket));
                    yield return 0;
                }
            if (batch.Area.Count > 0) SayBatchSummary(batch);
        }
        private void SayBatchSummary(Batch batch)
        {
            var player = batch.Trigger.Player;
            if (player != null && player.IsConnected)
                Say(player, "LinkSummary", batch.Planters, batch.Harvested, batch.Cloned, batch.Cleared, batch.Planted,
                    batch.Skipped, batch.Remaining, batch.InBag, batch.Dropped, Text(player, batch.FinishReason));
        }
        private IEnumerable<int> RetryDropSteps()
        {
            // Appending new retained items does not invalidate this bounded pass.
            // Only this main-thread iterator removes entries while it is active.
            for (int i = failedDrops.Count - 1; i >= 0; i--)
            {
                var pending = failedDrops[i];
                bool done = pending.Item == null || pending.Item.IsRemoved() || pending.Item.parent != null || pending.Item.amount <= 0;
                if (!done)
                {
                    Vector3 position = pending.Player != null && pending.Player.IsConnected ? pending.Player.transform.position + Vector3.up * .25f : pending.Position;
                    int amount = pending.Item.amount;
                    if (pending.Item.Drop(position, Vector3.zero) != null)
                    {
                        done = true;
                        if (pending.Player != null && pending.Player.IsConnected) Say(pending.Player, "LinkRecovered", amount);
                    }
                }
                if (done)
                {
                    int last = failedDrops.Count - 1;
                    failedDrops[i] = failedDrops[last]; failedDrops.RemoveAt(last);
                    failedDropItems.Remove(pending.Item);
                }
                yield return 0;
            }
        }
        private void RestoreDropHandoff()
        {
            // Keep the same actual Item objects across hot reloads, never recreate rewards.
            var retained = AppDomain.CurrentDomain.GetData(RecoveryHandoff) as object[][];
            if (retained == null) return;
            foreach (var row in retained)
                if (row.Length == 3 && row[0] is Item && row[2] is Vector3 && failedDropItems.Add((Item)row[0]))
                    failedDrops.Add(new FailedDrop { Item = (Item)row[0], Player = row[1] as BasePlayer, Position = (Vector3)row[2] });
            AppDomain.CurrentDomain.SetData(RecoveryHandoff, null);
        }
        private void StopLinking()
        {
            linkingReady = false;
            foreach (var job in stepJobs) job.Steps.Dispose();
            stepJobs.Clear(); scheduledJobs = 0; pendingPreviews.Clear(); buildingRevisions.Clear(); maintenanceQueued = false; sessionAdmissionQueued = false;
            foreach (ulong id in floors.Keys.ToArray()) DisableFloor(id, "Reload", true);
            pendingTriggers.Clear();
            if (failedDrops.Count > 0)
            {
                AppDomain.CurrentDomain.SetData(RecoveryHandoff, failedDrops.Select(d => new object[] { d.Item, d.Player, d.Position }).ToArray());
                PrintError("PlantLink unload: original output items retained for the next load. Resolve failed drops before process shutdown.");
            }
            failedDrops.Clear(); failedDropItems.Clear();
            linkHarmony?.UnpatchAll(LinkPatchId); linkHarmony = null;
            delivery = null; plantScope = null; if (linkInstance == this) linkInstance = null;
        }
    }
}
