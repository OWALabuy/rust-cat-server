using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Oxide.Core;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("MonumentEventSurvey", "OWALabuy", "0.1.2")]
    [Description("Administrator-only, read-only monument survey; never spawns or changes game entities.")]
    public sealed class MonumentEventSurvey : RustPlugin
    {
        private static readonly BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static object Point(Vector3 p) => new { X = p.x, Y = p.y, Z = p.z };
        private static object Value(object o, string name) => o?.GetType().GetField(name, Fields)?.GetValue(o);
        private static bool NativeSpawnLink(BaseEntity entity, MonumentInfo monument)
        {
            var spawn = entity.GetComponent<SpawnPointInstance>();
            if (spawn == null || !ReferenceEquals(Value(spawn, "Entity"), entity)) return false;
            var group = Value(spawn, "parentSpawnPointUser") as SpawnGroup;
            var point = Value(spawn, "parentSpawnPoint") as BaseSpawnPoint;
            return group != null && point != null && group.Monument == monument &&
                group.transform.IsChildOf(monument.transform) && point.transform.IsChildOf(group.transform) && group.SpawnInstances.Contains(spawn);
        }
        private static object Link(object slot)
        {
            try
            {
                var connection = Value(slot, "connectedTo");
                var method = connection?.GetType().GetMethods().FirstOrDefault(m => m.Name == "Get" && (m.GetParameters().Length == 0 || m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(bool)));
                var target = method?.Invoke(connection, method.GetParameters().Length == 0 ? null : new object[] { true }) as BaseEntity;
                return new { Slot = Value(slot, "niceName"), TargetId = target?.net?.ID.Value ?? 0, TargetPrefab = target?.PrefabName };
            }
            catch { return new { Unreadable = true }; }
        }
        private sealed class Position { public float X, Y, Z; public Vector3 Vector => new Vector3(X,Y,Z); }
        private sealed class Candidate { public bool Large; public List<Position> Crates = new List<Position>(); }
        private sealed class CandidateSet { public List<Candidate> Candidates = new List<Candidate>(); }
        private object[] Ground(MonumentInfo monument)
        {
            if (!monument.name.Contains("oilrig")) return new object[0];
            var file = "OilRigWaves/layout-candidates";
            if (!Interface.Oxide.DataFileSystem.ExistsDatafile(file)) return new object[0];
            var data = Interface.Oxide.DataFileSystem.ReadObject<CandidateSet>(file);
            bool large = monument.name.EndsWith("/oilrig_1.prefab", StringComparison.Ordinal);
            var candidates = data.Candidates.SingleOrDefault(x => x.Large == large);
            if (candidates == null) return new object[0];
            return candidates.Crates.Select((p,index) =>
            {
                var position = monument.transform.TransformPoint(p.Vector);
                RaycastHit hit;
                bool ground = Physics.Raycast(position + Vector3.up * .3f, Vector3.down, out hit, 2f, ~0, QueryTriggerInteraction.Ignore);
                return (object)new { Index = index + 1, Local = Point(p.Vector), World = Point(position), GroundHit = ground,
                    Surface = ground ? Point(hit.point) : null, Normal = ground ? Point(hit.normal) : null,
                    Collider = ground ? hit.collider.name : null, GroundOffset = ground ? position.y - hit.point.y : (float?)null };
            }).ToArray();
        }
        [ConsoleCommand("monumentevents.survey")]
        private void Survey(ConsoleSystem.Arg arg)
        {
            var player = arg.Player(); if (player != null && !player.IsAdmin) return;
            try
            {
                var field = typeof(TerrainPath).GetField("Monuments", Fields);
                var all = field?.GetValue(TerrainMeta.Path) as IEnumerable<MonumentInfo>;
                if (all == null) { arg.ReplyWith("Monument collection unavailable; nothing changed."); return; }
                var monuments = all.Where(m => m != null && (m.name.ToLowerInvariant().Contains("oilrig") || m.name.ToLowerInvariant().Contains("sphere_tank"))).ToArray();
                var entities = BaseNetworkable.serverEntities.OfType<BaseEntity>().Where(e => e != null && !e.IsDestroyed && (e is IOEntity || e is Door || e is HackableLockedCrate)).ToArray();
                var sites = new List<object>();
                foreach (var m in monuments)
                {
                    var rows = new List<object>();
                    foreach (var e in entities.Where(e => Vector3.Distance(e.transform.position, m.transform.position) < 160f))
                    {
                        var outputs = Value(e, "outputs") as Array;
                        rows.Add(new { Id = e.net?.ID.Value ?? 0, Type = e.GetType().FullName, Prefab = e.PrefabName,
                            Local = Point(m.transform.InverseTransformPoint(e.transform.position)), World = Point(e.transform.position),
                            AccessLevel = (e as CardReader)?.accessLevel, Open = (e as Door)?.IsOpen(),
                            TargetDoor = (Value(e, "targetDoor") as Door)?.net?.ID.Value,
                            SpawnLinked = e.GetComponent<SpawnPointInstance>() != null, NativeMapSpawn = NativeSpawnLink(e,m),
                            Hacking = (e as HackableLockedCrate)?.IsBeingHacked(), Hacked = (e as HackableLockedCrate)?.IsFullyHacked(),
                            Outputs = outputs == null ? new object[0] : outputs.Cast<object>().Select(Link).ToArray() });
                    }
                    var landing = CH47LandingZone.GetClosest(m.transform.position);
                    sites.Add(new { Monument = m.name, World = Point(m.transform.position), Rotation = Point(m.transform.eulerAngles),
                        Reinforcements = m.GetComponentsInChildren<Component>(true).Where(x => x != null && x.GetType().Name.Contains("Reinforcement")).Select(x => new { Type = x.GetType().FullName, Local = Point(m.transform.InverseTransformPoint(x.transform.position)), HeliPrefab = (Value(x, "heliPrefab") as GameObjectRef)?.resourcePath }).ToArray(),
                        CandidateGround = Ground(m), Facilities = rows, Landing = landing == null ? null : new { World = Point(landing.transform.position), Local = Point(m.transform.InverseTransformPoint(landing.transform.position)), Distance = Vector3.Distance(m.transform.position, landing.transform.position), DropoffScale = Value(landing, "dropoffScale") } });
                }
                const string planePath = "assets/prefabs/npc/ch47/ch47scientists.entity.prefab";
                var prefab = GameManager.server.FindPrefab(planePath)?.GetComponent<CH47HelicopterAIController>();
                var passenger = prefab?.dismountablePrefab?.GetEntity();
                var result = new { CapturedUtc = DateTime.UtcNow, MapId = SaveRestore.WipeId, Seed = World.Seed, Size = World.Size,
                    Sites = sites, Plane = prefab == null ? null : new { Prefab = planePath, MountPoints = prefab.mountPoints.Count,
                        MountDetails = prefab.mountPoints.Select(x => new { MountablePresent = x.mountable != null, Type = x.mountable?.GetType().FullName }).ToArray(),
                        PassengerPrefab = prefab.dismountablePrefab.resourcePath, PassengerType = passenger?.GetType().FullName,
                        IsHumanNpc = passenger is HumanNPC, IsScientistNpc = passenger is ScientistNPC } };
                var file = "MonumentEventSurvey/survey-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
                Interface.Oxide.DataFileSystem.WriteObject(file, result);
                arg.ReplyWith("Read-only survey saved: " + file + ".json; monuments=" + monuments.Length + ". No entities spawned/changed; no player data exported.");
            }
            catch (Exception ex) { PrintError("Survey failed: " + ex.Message); arg.ReplyWith("Survey failed; see server log. No world mutation requested."); }
        }
    }
}
