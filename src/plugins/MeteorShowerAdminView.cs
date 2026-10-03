// Local admin viewing helper, adapted from this repository's MeteorShowerTestView.
// No resource, inventory, event or mining changes; uses installed NTeleportation.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Oxide.Core.Plugins;
using UnityEngine;
using Rust;

namespace Oxide.Plugins
{
    [Info("MeteorShowerAdminView", "OWALabuy", "0.1.2")]
    [Description("Server-only safe viewing teleport to an existing formal meteor ore.")]
    public sealed class MeteorShowerAdminView : RustPlugin
    {
        protected override void LoadDefaultMessages()
        {
            var english = new Dictionary<string, string>
            {
                ["MainRequired"] = "Requires server console and loaded MeteorShower.",
                ["NoRecords"] = "No meteor records.",
                ["ResyncUsage"] = "Server console only: meteor.admin.resync <landed node ID>.",
                ["UnknownNode"] = "No such live meteor.",
                ["LandedRequired"] = "Requires live landed ore.",
                ["TeleportRequired"] = "Requires server console and MeteorShower/NTeleportation loaded.",
                ["OnePlayer"] = "Requires exactly one living connected player.",
                ["NoLiveOre"] = "No live meteor ore; nobody moved.",
                ["TeleportUsage"] = "Usage: meteor.admin.teleport [node ID]; defaults to largest formal ore.",
                ["TopUsage"] = "Usage: meteor.admin.top [node ID]; defaults to largest formal ore.",
                ["NoEligibleOre"] = "No eligible landed formal ore; nobody moved.",
                ["TerrainUnavailable"] = "Meteor ore or terrain unavailable.",
                ["ApiUnavailable"] = "Installed admin teleport API unavailable.",
                ["GroundApiUnavailable"] = "Installed admin teleport API unavailable; tester not moved.",
                ["GroundDeclined"] = "Installed admin teleport declined; tester not moved.",
                ["Declined"] = "Installed admin teleport declined.",
                ["MoveFailed"] = "Teleport did not move tester; no fallback teleport attempted.",
                ["NoSafeGround"] = "No safe viewing ground found; tester not moved.",
                ["Resynced"] = "Re-synced client copy of #{0}; server ore and stock retained; group={1}.",
                ["MovedTop"] = "Player moved above formal ore #{0}: {1}.",
                ["MovedGround"] = "Player moved beside formal ore #{0}: {1}.",
            };
            var chinese = new Dictionary<string, string>
            {
                ["MainRequired"] = "需要从服务端控制台执行，且 MeteorShower 已加载。",
                ["NoRecords"] = "没有流星矿记录。",
                ["ResyncUsage"] = "仅服务端控制台可用：meteor.admin.resync <已落地矿编号>。",
                ["UnknownNode"] = "未找到该存活流星矿。",
                ["LandedRequired"] = "需要存活且已落地的流星矿。",
                ["TeleportRequired"] = "需要服务端控制台，且 MeteorShower 与 NTeleportation 已加载。",
                ["OnePlayer"] = "需要明确定位一名已连接且存活的玩家；多人顶部传送可定位唯一在线管理员。",
                ["NoLiveOre"] = "没有存活的流星矿，未传送玩家。",
                ["TeleportUsage"] = "用法：meteor.admin.teleport [矿编号]；默认选择最大正式矿。",
                ["TopUsage"] = "用法：meteor.admin.top [矿编号]；默认选择最大正式矿。",
                ["NoEligibleOre"] = "没有符合条件的已落地正式矿，未传送玩家。",
                ["TerrainUnavailable"] = "流星矿或地形数据不可用。",
                ["ApiUnavailable"] = "已安装的管理员传送接口不可用。",
                ["GroundApiUnavailable"] = "已安装的管理员传送接口不可用，未传送玩家。",
                ["GroundDeclined"] = "管理员传送接口拒绝操作，未传送玩家。",
                ["Declined"] = "管理员传送接口拒绝操作。",
                ["MoveFailed"] = "传送未移动玩家，未尝试备用传送。",
                ["NoSafeGround"] = "未找到安全的观察地面，未传送玩家。",
                ["Resynced"] = "已重新同步矿 #{0} 的客户端副本；服务端矿体与矿量保留；网络组={1}。",
                ["MovedTop"] = "已将玩家传送到正式矿 #{0} 顶部上方：{1}。",
                ["MovedGround"] = "已将玩家传送到正式矿 #{0} 旁：{1}。",
            };
            lang.RegisterMessages(english, this, "en");
            lang.RegisterMessages(chinese, this, "zh");
            lang.RegisterMessages(chinese, this, "zh-CN");
        }
        private void Reply(ConsoleSystem.Arg arg, string key, params object[] args)
            => arg.ReplyWith(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                lang.GetMessage(key, this, arg.Player()?.UserIDString), args));

        [PluginReference] private Plugin MeteorShower, NTeleportation;
        [ConsoleCommand("meteor.admin.network")]
        private void NetworkState(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null || MeteorShower == null || !MeteorShower.IsLoaded)
            { Reply(arg, "MainRequired"); return; }
            var table = MeteorShower.GetType().GetField("nodes", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(MeteorShower) as IDictionary;
            if (table == null) { Reply(arg, "NoRecords"); return; }
            var output = new List<string>();
            foreach (object node in table.Values)
            {
                var ore = node.GetType().GetField("Ore").GetValue(node) as OreResourceEntity;
                if (ore == null || ore.IsDestroyed) continue;
                string viewers = string.Join(",", BasePlayer.activePlayerList.Where(p => p != null && p.IsConnected && !p.IsNpc)
                    .Select(p => "distance=" + Vector3.Distance(p.transform.position, ore.transform.position).ToString("F1") + "; subscribed=" + ore.ShouldNetworkTo(p)));
                output.Add("#" + node.GetType().GetField("Id").GetValue(node) + "; group=" + ore.net?.group?.ID +
                    "; global=" + ore.globalBroadcast + "; behavior=" + ore.globalNetworkBehavior + "; sync=" + ore.syncPosition +
                    "; health=" + ore.Health() + "; position=" + ore.transform.position.ToString("F2") + "; " + viewers);
            }
            arg.ReplyWith(string.Join("\n", output));
        }
        [ConsoleCommand("meteor.admin.resync")]
        private void Resync(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null || MeteorShower == null || !MeteorShower.IsLoaded || arg.Args == null || arg.Args.Length != 1 || !int.TryParse(arg.Args[0].ToString(), out int id))
            { Reply(arg, "ResyncUsage"); return; }
            var table = MeteorShower.GetType().GetField("nodes", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(MeteorShower) as IDictionary;
            if (table == null || !table.Contains(id)) { Reply(arg, "UnknownNode"); return; }
            object node = table[id];
            var ore = node.GetType().GetField("Ore").GetValue(node) as OreResourceEntity;
            if ((bool)node.GetType().GetField("Falling").GetValue(node) || ore == null || ore.IsDestroyed || ore.net == null)
            { Reply(arg, "LandedRequired"); return; }
            // Replace only client copies at the final transform; server entity, stock and attached C4 remain intact.
            var viewers = BasePlayer.activePlayerList.Where(p => p != null && p.IsConnected && !p.IsNpc).ToArray();
            foreach (var player in viewers) ore.DestroyOnClient(player.net.connection);
            ore.syncPosition = false;
            ore.EnableGlobalBroadcast(false);
            ore.UpdateNetworkGroup();
            ore.SendNetworkUpdateImmediate();
            Reply(arg, "Resynced", id, ore.net.group.ID);
        }
        [ConsoleCommand("meteor.admin.teleport")]
        private void View(ConsoleSystem.Arg arg) => ViewOre(arg, false);
        [ConsoleCommand("meteor.admin.top")]
        private void ViewTop(ConsoleSystem.Arg arg) => ViewOre(arg, true);
        private void ViewOre(ConsoleSystem.Arg arg, bool onTop)
        {
            if (arg.Player() != null || MeteorShower == null || !MeteorShower.IsLoaded || NTeleportation == null || !NTeleportation.IsLoaded)
            { Reply(arg, "TeleportRequired"); return; }
            var players = BasePlayer.activePlayerList.Where(p => p != null && p.IsConnected && !p.IsNpc).ToArray();
            if (onTop && players.Length != 1) players = players.Where(p => p.IsAdmin).ToArray();
            if (players.Length != 1 || !players[0].IsAlive())
            { Reply(arg, "OnePlayer"); return; }
            var field = MeteorShower.GetType().GetField("nodes", BindingFlags.Instance | BindingFlags.NonPublic);
            var table = field?.GetValue(MeteorShower) as IDictionary;
            if (table == null || table.Count == 0)
            { Reply(arg, "NoLiveOre"); return; }
            var eligible = table.Values.Cast<object>().Where(n =>
                !(bool)n.GetType().GetField("Falling").GetValue(n) &&
                !(bool)n.GetType().GetField("Preview").GetValue(n) &&
                n.GetType().GetField("Ore").GetValue(n) is OreResourceEntity entity && !entity.IsDestroyed);
            if (arg.Args != null && arg.Args.Length > 0)
            {
                if (arg.Args.Length != 1 || !int.TryParse(arg.Args[0].ToString(), out int id))
                { Reply(arg, onTop ? "TopUsage" : "TeleportUsage"); return; }
                eligible = eligible.Where(n => Convert.ToInt32(n.GetType().GetField("Id").GetValue(n)) == id);
            }
            object record = eligible.OrderByDescending(n => Convert.ToSingle(n.GetType().GetField("Width").GetValue(n))).FirstOrDefault();
            if (record == null) { Reply(arg, "NoEligibleOre"); return; }
            var ore = record.GetType().GetField("Ore")?.GetValue(record) as OreResourceEntity;
            if (ore == null || ore.IsDestroyed || TerrainMeta.HeightMap == null || TerrainMeta.WaterMap == null)
            { Reply(arg, "TerrainUnavailable"); return; }
            float width = Convert.ToSingle(record.GetType().GetField("Width").GetValue(record));
            float radius = width * .72f + 8f;
            int groundMask = Layers.Mask.Terrain | Layers.Mask.World | Layers.Mask.Construction | Layers.Mask.Deployed;
            int obstacleMask = groundMask | Layers.Mask.Vehicle_Large;
            if (onTop)
            {
                // The owner explicitly requested no standing/collision checks while using noclip/god mode.
                float top = ore.GetComponentsInChildren<Collider>().Where(c => c != null).Select(c => c.bounds.max.y).DefaultIfEmpty(ore.transform.position.y + width * 1.2f).Max();
                Vector3 target = new Vector3(ore.transform.position.x, top + .5f, ore.transform.position.z);
                var method = NTeleportation.GetType().GetMethod("Teleport", BindingFlags.Instance | BindingFlags.Public, null,
                    new[] { typeof(BasePlayer), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool) }, null);
                if (method == null) { Reply(arg, "ApiUnavailable"); return; }
                var result = method.Invoke(NTeleportation, new object[] { players[0], target.x, target.y, target.z, true, true, true, true });
                if (result is bool ok && ok) Reply(arg, "MovedTop", record.GetType().GetField("Id").GetValue(record), target.ToString("F2"));
                else Reply(arg, "Declined");
                return;
            }
            for (int i = 0; i < 16; i++)
            {
                double angle = i * Math.PI / 8d;
                Vector3 point = ore.transform.position + new Vector3((float)Math.Sin(angle) * radius, 0, (float)Math.Cos(angle) * radius);
                point.y = TerrainMeta.HeightMap.GetHeight(point);
                float water = Math.Max(WaterSystem.OceanLevel, TerrainMeta.WaterMap.GetHeight(point));
                if (float.IsNaN(point.y) || float.IsInfinity(point.y) || point.y <= water + .5f) continue;
                if (!Physics.Raycast(point + Vector3.up * 100f, Vector3.down, out RaycastHit hit, 200f, groundMask, QueryTriggerInteraction.Ignore) || hit.normal.y < .8f) continue;
                point = hit.point + Vector3.up * .15f;
                if (Physics.CheckCapsule(point + Vector3.up * .4f, point + Vector3.up * 1.5f, .35f, obstacleMask, QueryTriggerInteraction.Ignore)) continue;
                // Use the installed admin teleport so dismount, snapshot and temporary anti-hack protection stay centralized.
                var teleport = NTeleportation.GetType().GetMethod("Teleport", BindingFlags.Instance | BindingFlags.Public, null,
                    new[] { typeof(BasePlayer), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool) }, null);
                if (teleport == null) { Reply(arg, "GroundApiUnavailable"); return; }
                var moved = teleport.Invoke(NTeleportation, new object[] { players[0], point.x, point.y, point.z, true, true, true, true });
                if (!(moved is bool success) || !success) { Reply(arg, "GroundDeclined"); return; }
                if (Vector3.Distance(players[0].transform.position, point) > 2f)
                { Reply(arg, "MoveFailed"); return; }
                Reply(arg, "MovedGround", record.GetType().GetField("Id").GetValue(record), point.ToString("F2"));
                return;
            }
            Reply(arg, "NoSafeGround");
        }
    }
}
