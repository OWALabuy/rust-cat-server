using System;
using System.Collections.Generic;
using System.Linq;
using Oxide.Core;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Plantation Survey", "OWALabuy", "0.1.1")]
    [Description("Server-only read-only planter geometry snapshot for offline BFS experiments.")]
    public sealed class PlantationSurvey : RustPlugin
    {
        private static object Point(Vector3 p) => new { X = p.x, Y = p.y, Z = p.z };

        private static int Label<T>(Dictionary<T, int> labels, T value)
        {
            int label;
            if (!labels.TryGetValue(value, out label)) labels[value] = label = labels.Count + 1;
            return label;
        }

        private static object Catalog(string shortname)
        {
            var definition = ItemManager.FindItemDefinition(shortname);
            var deployable = definition?.GetComponent<ItemModDeployable>();
            string path = deployable?.entityPrefab?.resourcePath;
            var prefab = string.IsNullOrEmpty(path) ? null : GameManager.server.FindPrefab(path);
            var planter = prefab?.GetComponent<PlanterBox>();
            var entity = prefab?.GetComponent<BaseEntity>();
            var sockets = entity == null ? null : PrefabAttribute.server.FindAll<Socket_Base>(entity.prefabID);
            return new { Item = shortname, Prefab = path, IsPlanterBox = planter != null,
                Type = planter?.GetType().FullName, BoundsSize = planter == null ? null : Point(planter.bounds.size),
                FemaleSockets = sockets == null ? 0 : sockets.Count(s => s != null && s.female) };
        }

        [ConsoleCommand("plantation.survey")]
        private void Survey(ConsoleSystem.Arg arg)
        {
            // Only server console/RCON; never exposes other homes through a player command.
            if (arg.Player() != null) return;
            try
            {
                var buildings = new Dictionary<uint, int>();
                var owners = new Dictionary<ulong, int>();
                var floors = new Dictionary<BuildingBlock, int>();
                var all = BaseNetworkable.serverEntities.OfType<PlanterBox>()
                    .Where(p => p != null && !p.IsDestroyed).ToArray();
                var rows = new List<object>();
                int index = 0;
                foreach (var p in all)
                {
                    Vector3 position = p.transform.position;
                    var corners = new List<object>();
                    var b = p.bounds;
                    foreach (float x in new[] { b.min.x, b.max.x })
                        foreach (float z in new[] { b.min.z, b.max.z })
                            corners.Add(Point(p.transform.TransformPoint(new Vector3(x, 0f, z))));
                    var sockets = PrefabAttribute.server.FindAll<Socket_Base>(p.prefabID);
                    var slotPositions = sockets == null ? new object[0] : sockets
                        .Where(s => s != null && s.female)
                        .Select(s => Point(p.transform.TransformPoint(s.worldPosition))).ToArray();
                    // Read supporting building surfaces only. Self/plant colliders are excluded.
                    var hits = Physics.RaycastAll(position + Vector3.up * .15f, Vector3.down, 2f,
                        ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance);
                    BuildingBlock support = null;
                    Vector3? supportPoint = null;
                    foreach (var hit in hits)
                    {
                        var block = hit.collider.GetComponentInParent<BuildingBlock>();
                        if (block == null || block.IsDestroyed ||
                            !(block.ShortPrefabName.Contains("floor") || block.ShortPrefabName.Contains("foundation"))) continue;
                        support = block;
                        supportPoint = hit.point;
                        break;
                    }
                    rows.Add(new
                    {
                        Index = ++index, Prefab = p.PrefabName, Skin = p.skinID,
                        Static = p is PlanterBoxStatic, Pot = p.PlantPot,
                        Owner = p.OwnerID == 0 ? 0 : Label(owners, p.OwnerID),
                        Building = p.buildingID == 0 ? 0 : Label(buildings, p.buildingID),
                        Position = Point(position), Yaw = p.transform.eulerAngles.y,
                        BoundsSize = Point(b.size), BoundsMin = Point(b.min), BoundsMax = Point(b.max), Footprint = corners, Slots = slotPositions,
                        Support = support == null ? 0 : Label(floors, support),
                        SupportBuilding = support == null || support.buildingID == 0 ? 0 : Label(buildings, support.buildingID),
                        SupportPrefab = support?.ShortPrefabName,
                        SupportPoint = supportPoint.HasValue ? Point(supportPoint.Value) : null
                    });
                }
                var file = "PlantationSurvey/survey-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
                Interface.Oxide.DataFileSystem.WriteObject(file,
                    new { CapturedUtc = DateTime.UtcNow, Planters = rows,
                        Catalog = new[] { "planter.large", "planter.triangle", "rail.road.planter",
                            "triangle.rail.road.planter", "planter.small", "minecart.planter", "bathtub.planter" }.Select(Catalog).ToArray() });
                arg.ReplyWith("Read-only planter snapshot saved: " + file + ".json; planters=" + rows.Count +
                    ". Geometry only, anonymous building/owner labels; no game entities or inventories changed.");
            }
            catch (Exception ex)
            {
                PrintError("Read-only planter survey failed: " + ex.Message);
                arg.ReplyWith("Read-only planter survey failed; see plugin log.");
            }
        }
    }
}
