using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Oxide.Core.Plugins;
using UnityEngine;
using Rust;

namespace Oxide.Plugins
{
    [Info("MeteorShowerTestView", "OWALabuy", "0.1.1")]
    [Description("Server-only viewing teleport for a single connected tester and a single owned prototype ore.")]
    public sealed class MeteorShowerTestView : RustPlugin
    {
        [PluginReference] private Plugin MeteorShowerPrototype, NTeleportation;
        [ConsoleCommand("meteorview.teleport")]
        private void View(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null || MeteorShowerPrototype == null || NTeleportation == null)
            { arg.ReplyWith("Requires server console and both test prototype/NTeleportation loaded."); return; }
            var players = BasePlayer.activePlayerList.Where(p => p != null && p.IsConnected && !p.IsNpc).ToArray();
            if (players.Length != 1 || !players[0].IsAlive())
            { arg.ReplyWith("Requires exactly one living connected tester."); return; }
            var field = MeteorShowerPrototype.GetType().GetField("nodes", BindingFlags.Instance | BindingFlags.NonPublic);
            var table = field?.GetValue(MeteorShowerPrototype) as IDictionary;
            if (table == null || table.Count != 1)
            { arg.ReplyWith("Requires exactly one owned test node; nothing moved."); return; }
            object record = table.Values.Cast<object>().Single();
            var ore = record.GetType().GetField("Ore")?.GetValue(record) as OreResourceEntity;
            if (ore == null || ore.IsDestroyed || TerrainMeta.HeightMap == null || TerrainMeta.WaterMap == null)
            { arg.ReplyWith("Test node or terrain unavailable."); return; }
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
                arg.ReplyWith("Tester moved to safe viewing ground outside ore: " + point.ToString("F2") + "; horizontal gap from center=" + radius.ToString("F1") + "m.");
                return;
            }
            arg.ReplyWith("No safe viewing ground found; tester not moved.");
        }
    }
}
