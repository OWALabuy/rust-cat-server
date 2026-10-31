using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("PlantLink Diagnostics", "OWALabuy", "0.1.0")]
    [Description("Server-console-only read-only PlantLink state and native patch inspection.")]
    public sealed class PlantLinkDiagnostics : RustPlugin
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static object Field(object value, string name) => value?.GetType().GetField(name, Fields)?.GetValue(value);
        private static string Count(object value, string name) => (Field(value, name) as ICollection)?.Count.ToString() ?? "n/a";

        private static string IteratorState(object value, int depth = 0)
        {
            if (value == null || depth > 3) return "";
            var result = new System.Text.StringBuilder(value.GetType().Name);
            foreach (var field in value.GetType().GetFields(Fields))
            {
                if (field.IsStatic) continue;
                var data = field.GetValue(value);
                if (data is ICollection list) result.Append(" ").Append(field.Name).Append(".Count=").Append(list.Count);
                else if (data is int || data is bool || data is long) result.Append(" ").Append(field.Name).Append("=").Append(data);
                else if (data is IEnumerator) result.Append(" nested{").Append(IteratorState(data, depth + 1)).Append("}");
            }
            return result.ToString();
        }

        [ConsoleCommand("plantlink.diagnostics")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null) return;
            var plugin = plugins.Find("PlantLink");
            if (plugin == null || !plugin.IsLoaded) { arg.ReplyWith("PlantLink is not loaded."); return; }
            var output = new System.Text.StringBuilder();
            Action<string> Reply = line => output.AppendLine(line);
            try
            {
                Reply("ready=" + Field(plugin, "linkingReady") + " running=" + Field(plugin, "runningSteps") +
                    " depth=" + Field(plugin, "automaticDepth") + " modes=" + Count(plugin, "floors") +
                    " batches=" + Count(plugin, "batches") + " pending=" + Count(plugin, "pendingTriggers") +
                    " jobs=" + Count(plugin, "stepJobs") + " scheduled=" + Field(plugin, "scheduledJobs") +
                    " frameLag=" + (Time.frameCount - Convert.ToInt32(Field(plugin, "workFrame"))) +
                    " frameSteps=" + Field(plugin, "frameSteps") + " frameMs=" + Field(plugin, "frameMilliseconds") + " maintenanceAge=" + (Time.realtimeSinceStartup - Convert.ToSingle(Field(plugin, "lastMaintenance"))).ToString("F2"));
                foreach (var method in new[] {
                    AccessTools.Method(typeof(GrowableEntity), "PickFruit", new[] {typeof(BasePlayer), typeof(bool)}),
                    AccessTools.Method(typeof(GrowableEntity), "TakeClones", new[] {typeof(BasePlayer)}),
                    AccessTools.Method(typeof(GrowableEntity), "RemoveDying", new[] {typeof(BasePlayer)}),
                    AccessTools.Method(typeof(Planner), "DoBuild", new[] {typeof(Construction.Target), typeof(Construction)}) })
                {
                    var patches = method == null ? null : Harmony.GetPatchInfo(method);
                    Reply((method?.DeclaringType?.Name ?? "missing") + "." + method?.Name +
                        " ownedPrefixes=" + (patches?.Prefixes.Count(p => p.owner == "kitty.plantlink.floor") ?? 0) +
                        " ownedFinalizers=" + (patches?.Finalizers.Count(p => p.owner == "kitty.plantlink.floor") ?? 0));
                }
                if (Field(plugin, "stepJobs") is IEnumerable jobs)
                {
                    int jobsSeen = 0;
                    foreach (var job in jobs)
                    {
                        if (++jobsSeen > 4) break;
                        Reply("job readyFrame=" + Field(job, "ReadyFrame") + " " + IteratorState(Field(job, "Steps")));
                    }
                }
                var floors = Field(plugin, "floors") as IDictionary;
                int ordinal = 0;
                // Bounded player list only; no world scan or actor identifiers emitted.
                foreach (var player in BasePlayer.activePlayerList.Take(8))
                {
                    object mode = floors != null && floors.Contains((ulong)player.userID) ? floors[(ulong)player.userID] : null;
                    var hit = Physics.RaycastAll(player.eyes.HeadRay(), 4f, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance).FirstOrDefault();
                    var entity = hit.collider?.GetComponentInParent<BaseEntity>();
                    var planter = entity as PlanterBox ?? entity?.GetParentEntity() as PlanterBox;
                    if (planter == null)
                    {
                        var nearby = new System.Collections.Generic.List<PlanterBox>();
                        Vis.Entities(player.transform.position, 10f, nearby);
                        planter = nearby.FirstOrDefault(p => p != null && !p.IsDestroyed && p.OwnerID != 0);
                    }
                    string result = "player[" + (++ordinal) + "] mode=" + (mode != null) + " canBuild=" + player.CanBuild() +
                        " creative=" + player.IsInCreativeMode + " held=" + (player.GetActiveItem()?.info?.shortname ?? "empty") + " lookedAt=" + (entity?.ShortPrefabName ?? "none");
                    if (mode != null) result += " actions=" + Field(mode, "Actions") + " idle=" + (Time.realtimeSinceStartup - Convert.ToSingle(Field(mode, "LastActivity"))).ToString("F1");
                    if (entity is GrowableEntity crop)
                        result += " cropState=" + crop.State + " genes=" + (crop.Genes == null ? "none" : GrowableGeneEncoding.EncodeGenesToInt(crop.Genes).ToString());
                    var active = Field(plugin, "batches") as IDictionary;
                    if (active != null && active.Contains((ulong)player.userID))
                    {
                        var batch = active[(ulong)player.userID];
                        result += " prepared=" + Field(batch, "Prepared") + " cursor=" + Field(batch, "Cursor") +
                            " work=" + Count(batch, "Work") + " area=" + Count(batch, "Area") + " stop=" + Field(batch, "StopReason");
                    }
                    if (planter != null)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        bool allowed = (bool)plugin.GetType().GetMethod("CanUseFloor", Fields).Invoke(null, new object[] { player, planter });
                        double accessMs = clock.Elapsed.TotalMilliseconds;
                        clock.Restart();
                        var geometry = plugin.GetType().GetMethod("ReadGeometry", Fields).Invoke(null, new object[] { planter, false });
                        result += " planterAllowed=" + allowed + " support=" + (geometry != null) + " accessMs=" + accessMs.ToString("F3") + " geometryMs=" + clock.Elapsed.TotalMilliseconds.ToString("F3") +
                            " buildingEntities=" + (BuildingManager.server.GetBuilding(planter.buildingID)?.decayEntities.Count.ToString() ?? "none");
                        result += " cupboard=" + (planter.GetBuildingPrivilege()?.IsAuthed(player).ToString() ?? "none");
                    }
                    Reply(result);
                }
            }
            catch (Exception ex) { Reply("PlantLink diagnostic failed: " + ex.GetType().Name + ": " + ex.Message); }
            arg.ReplyWith(output.ToString());
        }
    }
}
