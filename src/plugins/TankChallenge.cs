using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("TankChallenge", "OWALabuy", "0.1.0")]
    [Description("Isolated movement prototype for the player summoned tank challenge; no economy or rewards yet.")]
    public class TankChallenge : RustPlugin
    {
        private const string Prefab = "assets/prefabs/npc/m2bradley/bradleyapc.prefab";
        private const string PatchId = "owalabuy.tankchallenge";
        private const float Radius = 100f, Step = 8f, Clearance = 5f;
        private const int Width = 23;
        private static TankChallenge instance;
        private Harmony harmony;
        private Settings settings;
        private Trial trial;
        private bool ready;
        private static readonly FieldInfo FinalDestination = AccessTools.Field(typeof(BradleyAPC), "finalDestination");
        private int groundMask, obstacleMask, geometryBudget;
        private readonly Collider[] overlaps = new Collider[64];

        private sealed class Settings
        {
            [JsonProperty("Enable isolated administrator movement tests")] public bool EnableTests = false;
        }

        private sealed class Trial
        {
            public BradleyAPC Tank;
            public ulong Owner;
            public Vector3 Center, LastProgressPosition;
            public float Started, LastProgress, NextProbe, NextPlan;
            public int Replans;
            public bool Blocked;
        }

        // Pure bounded graph search, shared with the executable offline tests.
        // Cardinal edges avoid cutting a diagonal corner between two obstacles.
        public static class Routes
        {
            public static List<int> Find(int width, int start, int goal,
                Func<int, bool> nodeOpen, Func<int, int, bool> edgeOpen)
            {
                if (width < 2 || width > 64 || start < 0 || goal < 0 ||
                    start >= width * width || goal >= width * width || !nodeOpen(start) || !nodeOpen(goal)) return null;
                var parent = new int[width * width];
                for (int i = 0; i < parent.Length; i++) parent[i] = -1;
                var queue = new Queue<int>();
                parent[start] = start; queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int current = queue.Dequeue();
                    if (current == goal)
                    {
                        var result = new List<int>();
                        for (int n = goal; ; n = parent[n])
                        { result.Add(n); if (n == start) break; }
                        result.Reverse(); return result;
                    }
                    int x = current % width, z = current / width;
                    if (x > 0) Visit(current - 1);
                    if (x + 1 < width) Visit(current + 1);
                    if (z > 0) Visit(current - width);
                    if (z + 1 < width) Visit(current + width);
                    void Visit(int next)
                    {
                        if (parent[next] != -1 || !nodeOpen(next) || !edgeOpen(current, next)) return;
                        parent[next] = current; queue.Enqueue(next);
                    }
                }
                return null;
            }
        }

        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try { settings = Config.ReadObject<Settings>() ?? new Settings(); }
            catch (Exception ex) { settings = new Settings(); PrintError("Invalid config; tests disabled: " + ex.Message); }
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void Init() { instance = this; }
        private void OnServerInitialized()
        {
            groundMask = LayerMask.GetMask("Terrain", "World", "Construction");
            obstacleMask = LayerMask.GetMask("World", "Construction", "Deployed", "Vehicle World", "Player (Server)", "AI", "Tree");
            try
            {
                if (FinalDestination == null || groundMask == 0 || obstacleMask == 0) throw new Exception("Required movement API/layers unavailable");
                harmony = new Harmony(PatchId);
                Patch("FixedUpdate", nameof(DrivePrefix), Type.EmptyTypes);
                Patch("BuildingCheck", nameof(SuppressPrefix), Type.EmptyTypes);
                Patch("TrySpawnScientists", nameof(SuppressPrefix), new[] { typeof(BasePlayer) });
                Patch("OnDied", nameof(SuppressPrefix), new[] { typeof(HitInfo) });
                Patch("OnAttacked", nameof(SuppressPrefix), new[] { typeof(HitInfo) });
                Patch("Hurt", nameof(SuppressPrefix), new[] { typeof(HitInfo) });
                ready = true;
                timer.Every(1f, Maintain);
            }
            catch (Exception ex)
            {
                ready = false; harmony?.UnpatchAll(PatchId);
                PrintError("Movement prototype unavailable: " + ex);
            }
        }
        private void Patch(string method, string prefix, Type[] args)
        {
            var target = AccessTools.Method(typeof(BradleyAPC), method, args);
            if (target == null) throw new MissingMethodException(method);
            harmony.Patch(target, new HarmonyMethod(typeof(TankChallenge), prefix));
        }
        private static bool SuppressPrefix(BradleyAPC __instance) => instance?.trial?.Tank != __instance;
        private static bool DrivePrefix(BradleyAPC __instance)
        {
            if (instance?.trial?.Tank != __instance) return true;
            try { instance.Drive(); }
            catch (Exception ex) { instance.StopTrial("行走异常：" + ex.Message); }
            return false;
        }

        [ChatCommand("tanktest")]
        private void TestCommand(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsAdmin) return;
            if (args.Length == 1 && args[0] == "stop") { StopTrial("管理员结束测试"); return; }
            if (args.Length == 1 && args[0] == "status")
            {
                player.ChatMessage(trial == null ? "没有坦克行走测试。" :
                    $"行走测试：已运行 {Time.realtimeSinceStartup - trial.Started:F0} 秒，重寻路 {trial.Replans} 次，距中心 {FlatDistance(trial.Tank.transform.position, trial.Center):F1} 米。");
                return;
            }
            if (args.Length != 0) { player.ChatMessage("/tanktest [status|stop]"); return; }
            if (!ready || !settings.EnableTests) { player.ChatMessage("坦克行走测试未开启。此版本尚无正式召唤入口。"); return; }
            if (trial != null) { player.ChatMessage("已有一辆测试坦克，请先结束测试。"); return; }
            Vector3 center = player.transform.position;
            geometryBudget = 3000;
            for (int attempt = 0; attempt < 24 && geometryBudget > 0; attempt++)
            {
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2);
                var candidate = center + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * UnityEngine.Random.Range(40f, 60f);
                if (!Ground(candidate, center, null, out var start)) continue;
                var route = Plan(center, start, null);
                if (route == null) continue;
                if (SpawnTrial(player, center, start, route)) return;
                break;
            }
            player.ChatMessage("附近没有通过坦克净空／连续路线检查的测试位置。未消耗任何物品。");
        }

        private bool SpawnTrial(BasePlayer owner, Vector3 center, Vector3 start, List<Vector3> path)
        {
            var tank = GameManager.server.CreateEntity(Prefab, start + Vector3.up * 0.2f,
                Quaternion.LookRotation((path[path.Count - 1] - path[0]).normalized)) as BradleyAPC;
            if (tank == null) return false;
            // Register before Spawn: synchronous hooks must see this exact instance.
            trial = new Trial { Tank = tank, Owner = owner.userID, Center = center,
                Started = Time.realtimeSinceStartup, LastProgress = Time.realtimeSinceStartup,
                LastProgressPosition = start };
            try
            {
                tank.enableSaving = false;
                tank.DoAI = false;
                tank.maxCratesToSpawn = 0;
                tank.ScientistSpawnCount = 0;
                tank.ScientistSpawns = new List<BradleyAPC.ScientistSpawnGroup>();
                DisableTriggers(tank);
                tank.Spawn();
                tank.CancelInvoke(tank.BuildingCheck);
                tank.CancelInvoke(tank.UpdateTargetList);
                tank.CancelInvoke(tank.UpdateTargetVisibilities);
                tank.StopAllCoroutines();
                tank.targetList.Clear();
                DisableTriggers(tank);
                tank.InitializeHealth(1000f, 1000f);
                tank.myRigidBody.isKinematic = false;
                tank.stoppingDist = 2f;
                SetPath(path);
                owner.ChatMessage("已开始隔离行走测试（最长 5 分钟，无攻击、战利品或烟消耗）。/tanktest stop 结束。");
                return true;
            }
            catch (Exception ex) { StopTrial("创建失败：" + ex.Message); return false; }
        }

        private static void DisableTriggers(BradleyAPC tank)
        {
            foreach (var trigger in tank.GetComponentsInChildren<TriggerHurtEx>(true))
            {
                trigger.damageEnabled = false; trigger.enabled = false; trigger.CancelInvoke();
                foreach (var col in trigger.GetComponents<Collider>()) if (col.isTrigger) col.enabled = false;
            }
            foreach (var trigger in tank.GetComponentsInChildren<TriggerHurtNotChild>(true))
            {
                trigger.enabled = false; trigger.CancelInvoke();
                if (trigger.triggerCollider != null) trigger.triggerCollider.enabled = false;
            }
        }

        private static float FlatDistance(Vector3 a, Vector3 b)
        { a.y = b.y = 0; return Vector3.Distance(a, b); }

        private bool Ground(Vector3 requested, Vector3 center, BradleyAPC ignore, out Vector3 point)
        {
            point = default(Vector3);
            // Bound expensive physics queries across all candidates in one command/tick.
            if (geometryBudget < 6) return false;
            geometryBudget -= 6;
            if (FlatDistance(requested, center) > Radius - Clearance - 3f) return false;
            if (!Physics.Raycast(requested + Vector3.up * 12f, Vector3.down, out var hit, 30f, groundMask, QueryTriggerInteraction.Ignore)) return false;
            if (hit.collider.ToBaseEntity() != null || Vector3.Angle(hit.normal, Vector3.up) > 16f) return false;
            point = hit.point;
            if (TerrainMeta.WaterMap.GetHeight(point) > point.y - 0.3f) return false;
            // Four support samples reject cliffs/ledges even if the center is flat.
            for (int i = 0; i < 4; i++)
            {
                float a = i * Mathf.PI / 2;
                Vector3 sample = point + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * Clearance;
                if (!Physics.Raycast(sample + Vector3.up * 3f, Vector3.down, out var support, 6f, groundMask, QueryTriggerInteraction.Ignore) ||
                    support.collider.ToBaseEntity() != null || Mathf.Abs(support.point.y - point.y) > 1.2f ||
                    Vector3.Angle(support.normal, Vector3.up) > 16f) return false;
            }
            // Conservative square clearance permits turning at each route node.
            int count = Physics.OverlapBoxNonAlloc(point + Vector3.up * 2.2f, new Vector3(Clearance, 1.5f, Clearance),
                overlaps, Quaternion.identity, obstacleMask, QueryTriggerInteraction.Ignore);
            if (count >= overlaps.Length) return false;
            for (int i = 0; i < count; i++)
            {
                var col = overlaps[i];
                if (col == null) continue;
                if (ignore != null && (col.transform.IsChildOf(ignore.transform) || col.ToBaseEntity() == ignore)) continue;
                return false;
            }
            return true;
        }

        private bool Segment(Vector3 from, Vector3 to, Vector3 center, BradleyAPC ignore)
        {
            int samples = Math.Max(1, Mathf.CeilToInt(FlatDistance(from, to) / 2f));
            for (int i = 0; i <= samples; i++)
                if (!Ground(Vector3.Lerp(from, to, (float)i / samples), center, ignore, out var ground) ||
                    Mathf.Abs(ground.y - Mathf.Lerp(from.y, to.y, (float)i / samples)) > 1.2f) return false;
            return true;
        }

        private List<Vector3> Plan(Vector3 center, Vector3 start, BradleyAPC ignore)
        {
            var positions = new Dictionary<int, Vector3>();
            var invalid = new HashSet<int>();
            var edges = new Dictionary<long, bool>();
            int probes = 0;
            bool Open(int index)
            {
                if (positions.ContainsKey(index)) return true;
                if (invalid.Contains(index) || ++probes > 240) return false;
                var requested = center + new Vector3(index % Width - Width / 2, 0, index / Width - Width / 2) * Step;
                if (!Ground(requested, center, ignore, out var point)) { invalid.Add(index); return false; }
                positions[index] = point; return true;
            }
            bool Edge(int a, int b)
            {
                long key = (long)Math.Min(a, b) * Width * Width + Math.Max(a, b);
                if (!edges.TryGetValue(key, out bool clear))
                { clear = Segment(positions[a], positions[b], center, ignore); edges[key] = clear; }
                return clear;
            }
            int sx = Mathf.Clamp(Mathf.RoundToInt((start.x - center.x) / Step) + Width / 2, 0, Width - 1);
            int sz = Mathf.Clamp(Mathf.RoundToInt((start.z - center.z) / Step) + Width / 2, 0, Width - 1);
            int first = sz * Width + sx;
            if (!Open(first) || !Segment(start, positions[first], center, ignore)) return null;
            for (int attempt = 0; attempt < 8 && probes <= 240; attempt++)
            {
                // Short connected legs keep each physics-query budget predictable;
                // repeated legs still explore the fixed event area.
                int length = UnityEngine.Random.Range(2, 4);
                int direction = UnityEngine.Random.Range(0, 4);
                int gx = sx + (direction == 0 ? length : direction == 1 ? -length : 0);
                int gz = sz + (direction == 2 ? length : direction == 3 ? -length : 0);
                if (gx < 0 || gz < 0 || gx >= Width || gz >= Width) continue;
                int goal = gz * Width + gx;
                if (!Open(goal) || FlatDistance(start, positions[goal]) < 16f) continue;
                var found = Routes.Find(Width, first, goal, Open, Edge);
                if (found == null) continue;
                var result = new List<Vector3> { start };
                result.AddRange(found.Select(i => positions[i]));
                return result;
            }
            return null;
        }

        private void SetPath(List<Vector3> path)
        {
            var tank = trial.Tank;
            tank.currentPath = path; tank.currentPathIndex = 1; tank.pathLooping = false;
            tank.destination = path[1]; FinalDestination.SetValue(tank, path[path.Count - 1]);
            trial.Blocked = false; trial.NextProbe = 0;
        }

        private void Drive()
        {
            var t = trial; var tank = t.Tank;
            if (!ready || tank.IsDestroyed) return;
            if (FlatDistance(tank.transform.position, t.Center) > Radius - Clearance ||
                Vector3.Angle(tank.transform.up, Vector3.up) > 40f)
            { StopTrial("越界或倾覆，结束测试；不瞬移恢复"); return; }
            while (tank.currentPathIndex < tank.currentPath.Count &&
                FlatDistance(tank.transform.position, tank.currentPath[tank.currentPathIndex]) < 2f) tank.currentPathIndex++;
            if (tank.currentPathIndex >= tank.currentPath.Count || t.Blocked) { Brake(tank); return; }
            Vector3 destination = tank.currentPath[tank.currentPathIndex];
            if (Time.realtimeSinceStartup >= t.NextProbe)
            {
                t.NextProbe = Time.realtimeSinceStartup + 0.25f;
                geometryBudget = 120;
                t.Blocked = !Segment(tank.transform.position, destination, t.Center, tank);
                if (t.Blocked) { Brake(tank); return; }
            }
            tank.destination = destination;
            Vector3 direction = destination - tank.transform.position; direction.y = 0;
            float angle = Vector3.SignedAngle(tank.transform.forward, direction, Vector3.up);
            tank.turning = Mathf.Abs(angle) < 5f ? 0f : Mathf.Clamp(angle / 45f, -1f, 1f);
            tank.throttle = Mathf.Abs(angle) > 35f || tank.myRigidBody.linearVelocity.magnitude > 4f ? 0f : 0.35f;
            tank.DoPhysicsMove(); // Wheels and rigidbody move the tank; never write its transform.
            if (tank.myRigidBody.linearVelocity.magnitude > 4f) tank.ApplyBrakes(1f);
            // DoPhysicsMove reenables this flag: clear it before the next physics simulation.
            if (tank.impactDamager != null) tank.impactDamager.damageEnabled = false;
            tank.SendNetworkUpdate();
        }

        private static void Brake(BradleyAPC tank)
        {
            if (tank.myRigidBody == null) return;
            tank.throttle = tank.turning = tank.leftThrottle = tank.rightThrottle = 0;
            tank.SetMotorTorque(0, false, 0); tank.SetMotorTorque(0, true, 0);
            tank.ApplyBrakes(1f);
            if (tank.impactDamager != null) tank.impactDamager.damageEnabled = false;
        }

        private void Maintain()
        {
            if (trial == null) return;
            var t = trial; var tank = t.Tank; float now = Time.realtimeSinceStartup;
            var owner = BasePlayer.FindByID(t.Owner);
            if (tank == null || tank.IsDestroyed || now - t.Started >= 300f || owner == null || !owner.IsConnected)
            { StopTrial("测试到期、实体消失或测试者离线"); return; }
            if (FlatDistance(tank.transform.position, t.LastProgressPosition) > 2f)
            { t.LastProgressPosition = tank.transform.position; t.LastProgress = now; }
            if (now - t.LastProgress > 45f) { StopTrial("连续 45 秒未能前进，记录为行走失败"); return; }
            if (now < t.NextPlan) return;
            if (t.Blocked || tank.currentPathIndex >= tank.currentPath.Count || now - t.LastProgress > 10f)
            {
                t.NextPlan = now + 5f; t.Replans++;
                geometryBudget = 3000;
                Brake(tank);
                var path = Plan(t.Center, tank.transform.position, tank);
                if (path != null) SetPath(path);
                else t.Blocked = true;
            }
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (trial == null || hit == null || (victim != trial.Tank && hit.Initiator != trial.Tank)) return null;
            hit.damageTypes.ScaleAll(0f); return true;
        }
        private void StopTrial(string reason)
        {
            if (trial == null) return;
            var t = trial;
            Puts("Movement test ended: " + reason);
            BasePlayer.FindByID(t.Owner)?.ChatMessage("坦克测试结束：" + reason);
            // Keep registered until Kill completes: native death protection remains in place.
            if (t.Tank != null && !t.Tank.IsDestroyed) { Brake(t.Tank); t.Tank.Kill(); }
            trial = null;
        }
        private void Unload()
        {
            ready = false; StopTrial("插件卸载");
            harmony?.UnpatchAll(PatchId); instance = null;
        }
    }
}
