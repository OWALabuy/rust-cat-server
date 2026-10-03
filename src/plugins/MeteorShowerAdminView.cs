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
    [Info("MeteorShowerAdminView", "OWALabuy", "0.1.0")]
    [Description("Server-only safe viewing teleport to an existing formal meteor ore.")]
    public sealed class MeteorShowerAdminView : RustPlugin
    {
        [PluginReference] private Plugin MeteorShower, NTeleportation;
        [ConsoleCommand("meteor.admin.network")]
        private void NetworkState(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null || MeteorShower == null || !MeteorShower.IsLoaded)
            { arg.ReplyWith("Requires server console and loaded MeteorShower."); return; }
            var table = MeteorShower.GetType().GetField("nodes", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(MeteorShower) as IDictionary;
            if (table == null) { arg.ReplyWith("No meteor records."); return; }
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
            { arg.ReplyWith("Server console only: meteor.admin.resync <landed node ID>."); return; }
            var table = MeteorShower.GetType().GetField("nodes", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(MeteorShower) as IDictionary;
            if (table == null || !table.Contains(id)) { arg.ReplyWith("No such live meteor."); return; }
            object node = table[id];
            var ore = node.GetType().GetField("Ore").GetValue(node) as OreResourceEntity;
            if ((bool)node.GetType().GetField("Falling").GetValue(node) || ore == null || ore.IsDestroyed || ore.net == null)
            { arg.ReplyWith("Requires live landed ore."); return; }
            // Replace only client copies at the final transform; server entity, stock and attached C4 remain intact.
            var viewers = BasePlayer.activePlayerList.Where(p => p != null && p.IsConnected && !p.IsNpc).ToArray();
            foreach (var player in viewers) ore.DestroyOnClient(player.net.connection);
            ore.syncPosition = false;
            ore.EnableGlobalBroadcast(false);
            ore.UpdateNetworkGroup();
            ore.SendNetworkUpdateImmediate();
            arg.ReplyWith("Re-synced client copy of #" + id + " at landed position; server ore and stock retained; group=" + ore.net.group.ID + ".");
        }
        [ConsoleCommand("meteor.admin.teleport")]
        private void View(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null || MeteorShower == null || !MeteorShower.IsLoaded || NTeleportation == null || !NTeleportation.IsLoaded)
            { arg.ReplyWith("Requires server console and MeteorShower/NTeleportation loaded."); return; }
            var players = BasePlayer.activePlayerList.Where(p => p != null && p.IsConnected && !p.IsNpc).ToArray();
            if (players.Length != 1 || !players[0].IsAlive())
            { arg.ReplyWith("Requires exactly one living connected player."); return; }
            var field = MeteorShower.GetType().GetField("nodes", BindingFlags.Instance | BindingFlags.NonPublic);
            var table = field?.GetValue(MeteorShower) as IDictionary;
            if (table == null || table.Count == 0)
            { arg.ReplyWith("No live meteor ore; nobody moved."); return; }
            var eligible = table.Values.Cast<object>().Where(n =>
                !(bool)n.GetType().GetField("Falling").GetValue(n) &&
                !(bool)n.GetType().GetField("Preview").GetValue(n) &&
                n.GetType().GetField("Ore").GetValue(n) is OreResourceEntity entity && !entity.IsDestroyed);
            if (arg.Args != null && arg.Args.Length > 0)
            {
                if (arg.Args.Length != 1 || !int.TryParse(arg.Args[0].ToString(), out int id))
                { arg.ReplyWith("Usage: meteor.admin.teleport [node ID]; defaults to largest formal ore."); return; }
                eligible = eligible.Where(n => Convert.ToInt32(n.GetType().GetField("Id").GetValue(n)) == id);
            }
            object record = eligible.OrderByDescending(n => Convert.ToSingle(n.GetType().GetField("Width").GetValue(n))).FirstOrDefault();
            if (record == null) { arg.ReplyWith("No eligible landed formal ore; nobody moved."); return; }
            var ore = record.GetType().GetField("Ore")?.GetValue(record) as OreResourceEntity;
            if (ore == null || ore.IsDestroyed || TerrainMeta.HeightMap == null || TerrainMeta.WaterMap == null)
            { arg.ReplyWith("Meteor ore or terrain unavailable."); return; }
            float width = Convert.ToSingle(record.GetType().GetField("Width").GetValue(record));
            float radius = width * .72f + 8f;
            int groundMask = Layers.Mask.Terrain | Layers.Mask.World | Layers.Mask.Construction | Layers.Mask.Deployed;
            int obstacleMask = groundMask | Layers.Mask.Vehicle_Large;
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
                if (teleport == null) { arg.ReplyWith("Installed admin teleport API unavailable; tester not moved."); return; }
                var moved = teleport.Invoke(NTeleportation, new object[] { players[0], point.x, point.y, point.z, true, true, true, true });
                if (!(moved is bool success) || !success) { arg.ReplyWith("Installed admin teleport declined; tester not moved."); return; }
                if (Vector3.Distance(players[0].transform.position, point) > 2f)
                { arg.ReplyWith("Teleport did not move tester; no fallback teleport attempted."); return; }
                arg.ReplyWith("Player moved to safe viewing ground outside formal ore: " + point.ToString("F2") + "; horizontal gap from center=" + radius.ToString("F1") + "m.");
                return;
            }
            arg.ReplyWith("No safe viewing ground found; tester not moved.");
        }
    }
}
