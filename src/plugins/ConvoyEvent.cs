using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("ConvoyEvent", "PVE Server", "0.1.1")]
    [Description("Independent road convoy prototype; automatic scheduling defaults off; requires in-game acceptance.")]
    public class ConvoyEvent : RustPlugin
    {
        [PluginReference] private Plugin TruePVE, PreventLooting, BetterLoot;
        private const string DataFile = "ConvoyEvent/ledger", PatchId = "pve.convoyevent";
        private const string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
        private const string NpcPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
        private static ConvoyEvent instance;
        private static Record corpseDrop, npcDeathScope;
        private Settings settings;
        private Ledger ledger;
        private Harmony harmony;
        private bool healthy, patched, cleaning, spawning;
        private readonly Dictionary<BaseEntity, Record> pending = new Dictionary<BaseEntity, Record>();
        private readonly Dictionary<ulong, BaseEntity> live = new Dictionary<ulong, BaseEntity>();
        private PathInterpolator road;
        private double lastTick;
        private float distance, startDistance;
        private int travelDirection = 1;
        private BaseEntity blockingEntity;
        private readonly Dictionary<BaseEntity, PushState> pushes = new Dictionary<BaseEntity, PushState>();
        private sealed class PushState { public Vector3 Origin, LastPosition, PulsePosition; public double NextPulse, ProtectedUntil; public int Attempts; public float ObservedTravel; public bool SafetyRejected; }
        private const float SideClearance = 3f;
        private BaseEntity waitingPassTarget;
        private double waitingPassSince;
        private readonly List<PassState> passes = new List<PassState>();
        private readonly Dictionary<string, CollisionPair> collisionPairs = new Dictionary<string, CollisionPair>();
        private sealed class PassState
        {
            public BaseEntity Target;
            public float StartDistance;
            public readonly HashSet<BaseEntity> Members = new HashSet<BaseEntity>();
            public readonly HashSet<string> Pairs = new HashSet<string>();
        }
        private sealed class CollisionPair
        {
            public Collider Own, Other;
            public TriggerBase TargetTrigger;
            public bool OriginalIgnored;
            public readonly HashSet<PassState> Users = new HashSet<PassState>();
        }
        private Vector3 center;
        private double blockedSince, nextMarkerUpdate;
        private readonly Dictionary<ulong, Vector3> carOrigins = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, Vector3> carObservedPositions = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, float> carTravelled = new Dictionary<ulong, float>();
        private readonly Dictionary<BaseEntity, Record> npcHistory = new Dictionary<BaseEntity, Record>();
        public enum Phase { Preparing, Patrol, Battle, Returning, Looting }
        public sealed class Run
        {
            public string Id = Guid.NewGuid().ToString("N");
            public Phase Phase = Phase.Preparing;
            public HashSet<ulong> Members = new HashSet<ulong>();
            public HashSet<ulong> Defeated = new HashSet<ulong>();
            public List<ulong> Npcs = new List<ulong>(), Cars = new List<ulong>(), Boxes = new List<ulong>();
            public double PatrolSeconds, AbsentSince, LootUntil, ReturnUntil, PrepareUntil;
        }
        public static class Rules
        {
            // Rust.Global's native vehicle world-collision query mask excludes logical Prevent Building volumes.
            public const int VehicleObstacleMask = Rust.Layers.Server.VehicleCollision;
            public const int DynamicObstacleMask = VehicleObstacleMask | Rust.Layers.Mask.Player_Server | Rust.Layers.Mask.AI | Rust.Layers.Mask.Vehicle_Detailed;
            public static T PreferExisting<T>(IEnumerable<T> candidates, T preferred) where T : class => candidates.FirstOrDefault(x => ReferenceEquals(x, preferred)) ?? candidates.FirstOrDefault();
            public static bool MayPass(Phase phase, bool sameTarget, double elapsed) => phase == Phase.Patrol && sameTarget && elapsed >= 8;
            public static bool MayPush(int attempts, double now, double nextPulse, float displacement) => attempts < 4 && now >= nextPulse && displacement < 3;
            public static float MotionDelta(float delta) => Math.Max(0, Math.Min(0.25f, delta));
            // 0 waits, 1 may board, -1 aborts; the controller never enters Patrol before all eight navigators exist.
            public static float CarDistance(float head, int direction, int index) => head - direction * index * 12;
            public static float Advance(float head, int direction, float speed, float delta) => head + direction * speed * delta;
            public static bool CorridorFits(float length, float head, int direction) => (direction == 1 || direction == -1) &&
                Math.Min(head - direction * 24, head + direction * 600) >= 10 && Math.Max(head - direction * 24, head + direction * 600) <= length - 10;
            public static IEnumerable<float> CorridorSamples(float head, int direction)
            { for (int offset = -24; offset <= 600; offset += 8) yield return head + direction * offset; }
            public static bool RoadEnd(float head, int direction, float length) => direction > 0 ? head >= length - 10 : head <= 10;
            public static int Preparation(int living, int navigators, double now, double deadline) => living != 8 || now >= deadline ? -1 : navigators == 8 ? 1 : 0;
            public static bool AllowDeposit(bool sameContainer, bool playerActor, bool nativeCreation) => sameContainer || !playerActor && nativeCreation;
            public static double AnnounceAt(double scheduled, double now) => Math.Max(scheduled, now + 300);
            public static bool CanNavigate(Phase phase) => phase == Phase.Battle || phase == Phase.Returning;
            public static bool Claim(Run r, IEnumerable<ulong> members)
            {
                if (r == null || r.Phase != Phase.Patrol || r.Npcs.Count != 8 || r.Defeated.Count >= 8) return false;
                r.Members = new HashSet<ulong>(members); if (r.Members.Count == 0) return false;
                r.Phase = Phase.Battle; r.AbsentSince = 0; return true;
            }
            public static bool Defeat(Run r, ulong id, double now)
            {
                if (r == null || r.Phase != Phase.Battle || !r.Npcs.Contains(id) || !r.Defeated.Add(id)) return false;
                if (r.Defeated.Count == 8) { r.Phase = Phase.Looting; r.LootUntil = now + 1200; }
                return true;
            }
            public static bool Release(Run r, double now, bool present)
            {
                if (r == null || r.Phase != Phase.Battle) return false;
                if (present) { r.AbsentSince = 0; return false; }
                if (r.AbsentSince == 0) r.AbsentSince = now;
                if (now - r.AbsentSince < 300) return false;
                r.Members.Clear(); r.Phase = Phase.Returning; r.ReturnUntil = now + 60; r.AbsentSince = 0; return true;
            }
        }
        public sealed class Record
        {
            public ulong Id, Token;
            public string Event, Prefab, Kind;
            public bool Dead, Populated, Filled;
            public List<ulong> Members = new List<ulong>();
        }
        public sealed class Ledger
        {
            public Run Current;
            public Dictionary<ulong, Record> Entities = new Dictionary<ulong, Record>();
            public double NextStart;
            public bool Announced;
            public string LastEndReason, LastEndMovement, LastBlockReason;
            public double LastEndTime;
        }
        public sealed class Settings
        {
            public bool AutomaticScheduling = false;
            public float SpeedMetresPerSecond = 4;
        }
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private double Now => DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1)).TotalSeconds;
        private Run Current => ledger?.Current;
        private void Init()
        {
            instance = this;
            try { settings = Config.ReadObject<Settings>(); if (settings == null || settings.SpeedMetresPerSecond < 1 || settings.SpeedMetresPerSecond > 6) throw new Exception("Invalid config"); }
            catch (Exception ex) { PrintError(ex.Message); settings = new Settings(); }
            try { ledger = Interface.Oxide.DataFileSystem.ReadObject<Ledger>(DataFile) ?? new Ledger(); healthy = ledger.Entities != null; }
            catch (Exception ex) { PrintError("Ledger unreadable; fail closed: " + ex.Message); }
        }
        private bool Save()
        {
            if (!healthy) return false;
            try { Interface.Oxide.DataFileSystem.WriteObject(DataFile, ledger); return true; }
            catch (Exception ex) { healthy = false; PrintError("Storage failure: " + ex.Message); return false; }
        }
        private void OnServerInitialized()
        {
            if (!healthy) return;
            foreach (var pair in ledger.Entities.ToArray())
            {
                var entity = BaseNetworkable.serverEntities.Find(new NetworkableId(pair.Key)) as BaseEntity;
                if (entity != null && entity.OwnerID == pair.Value.Token && entity.PrefabName == pair.Value.Prefab) live[pair.Key] = entity;
                else ledger.Entities.Remove(pair.Key);
            }
            // Interrupted runs abort without replacing guards or rerolling cargo. Historical NPC corpses remain protected.
            if (Current != null) Finish("重载后本场安全撤离，不补发奖励");
            patched = InstallPatches();
            if (ledger.NextStart <= 0) Schedule();
            lastTick = Now; timer.Every(0.25f, Tick);
        }
        private bool Ready() => healthy && patched && TruePVE != null && PreventLooting != null && BetterLoot != null &&
            AccessTools.Field(BetterLoot.GetType(), "Initialized")?.GetValue(BetterLoot) is bool initialized && initialized;
        private void Schedule() { ledger.NextStart = Now + UnityEngine.Random.Range(3600f, 5400f); ledger.Announced = false; Save(); }
        private void Tick()
        {
            double now = Now, delta = Math.Min(1, Math.Max(0, now - lastTick)); lastTick = now;
            try
            {
                if (Current == null)
                {
                    if (!settings.AutomaticScheduling || !Ready()) return;
                    if (!ledger.Announced && now >= ledger.NextStart - 300) { PrintToChat("装甲车队将在5分钟后出发。"); ledger.NextStart = Rules.AnnounceAt(ledger.NextStart, now); ledger.Announced = true; Save(); }
                    if (now >= ledger.NextStart) StartRun();
                    return;
                }
                if (!Ready()) { Finish("保护、存储或奖励依赖失效"); return; }
                SampleMotion(); UpdatePasses();
                if (now >= nextMarkerUpdate) { UpdateMarkers(); nextMarkerUpdate = now + 5; }
                if (Current.Phase == Phase.Preparing)
                {
                    int living = 0, navigators = 0;
                    foreach (var id in Current.Npcs)
                    {
                        var npc = Entity(id) as ScientistNPC;
                        if (npc == null || npc.IsDestroyed || npc.IsDead()) continue;
                        living++;
                        if (npc.Brain?.Navigator?.Agent != null) navigators++;
                    }
                    int preparation = Rules.Preparation(living, navigators, now, Current.PrepareUntil);
                    if (preparation < 0) { Finish("守军导航初始化超时或实体缺失（" + navigators + "/8）"); return; }
                    if (preparation == 0) return;
                    Board(); Current.Phase = Phase.Patrol; Save(); Move(0); UpdateMarkers();
                    if (Current != null) PrintToChat("装甲车队已出发：100米内亲自命中可认领，清完8名守军立即开箱。");
                }
                else if (Current.Phase == Phase.Patrol)
                {
                    Current.PatrolSeconds += delta;
                    if (Current.PatrolSeconds >= 1800) { Finish("无人认领巡逻累计30分钟"); return; }
                    Move((float)delta);
                }
                else if (Current.Phase == Phase.Battle)
                {
                    if (Rules.Release(Current, now, BasePlayer.activePlayerList.Any(Fighter)))
                    {
                        Save(); UpdateMarkers(); PrintToChat("装甲车队解除归属，存活守军正在回车；重新巡逻后可认领。");
                    }
                    else foreach (var id in Current.Npcs.Where(x => !Current.Defeated.Contains(x)))
                    {
                        var npc = Entity(id) as ScientistNPC;
                        if (npc == null || npc.IsDestroyed) throw new Exception("Missing living guard");
                        if (Vector3.Distance(npc.transform.position, center) > 140)
                            npc.Brain?.Navigator?.SetDestination(center, BaseNavigator.NavigationSpeed.Fast);
                    }
                }
                else if (Current.Phase == Phase.Returning)
                {
                    if (now >= Current.ReturnUntil) { Finish("守军无法按时安全回车"); return; }
                    bool assembled = true;
                    for (int i = 0; i < Current.Npcs.Count; i++)
                    {
                        if (Current.Defeated.Contains(Current.Npcs[i])) continue;
                        var npc = Entity(Current.Npcs[i]) as ScientistNPC; var car = Entity(Current.Cars[i % 3]);
                        if (npc?.Brain?.Navigator == null || car == null) throw new Exception("Missing returning guard or car");
                        Vector3 point = car.transform.TransformPoint(new Vector3(i % 2 == 0 ? -4 : 4, 0, -i / 3));
                        if (!NavMesh.SamplePosition(point, out var nav, 6, NavMesh.AllAreas)) throw new Exception("No return NavMesh");
                        if (Vector3.Distance(npc.transform.position, nav.position) > 6)
                        {
                            assembled = false;
                            if (!npc.Brain.Navigator.SetDestination(nav.position, BaseNavigator.NavigationSpeed.Fast)) throw new Exception("Guard cannot return");
                        }
                    }
                    if (assembled) { Board(); Current.Phase = Phase.Patrol; Save(); UpdateMarkers(); PrintToChat("装甲车队重新巡逻，剩余守军与血量保留，可重新认领。"); }
                }
                else if (now >= Current.LootUntil) Finish("搜刮20分钟结束");
            }
            catch (Exception ex) { PrintError(ex.ToString()); Finish("技术异常撤离，不判胜"); }
        }
        private bool SelectStart()
        {
            var main = AccessTools.Field(typeof(TerrainPath), "MainRoads")?.GetValue(TerrainMeta.Path) as List<PathList>;
            var all = AccessTools.Field(typeof(TerrainPath), "Roads")?.GetValue(TerrainMeta.Path) as List<PathList>;
            var preferred = main?.Where(x => x.Path != null && x.Path.Length >= 700).ToList() ?? new List<PathList>();
            var alternatives = all?.Where(x => x.Path != null && x.Path.Length >= 700 && !preferred.Contains(x)).ToList() ?? new List<PathList>();
            if (preferred.Count == 0 && alternatives.Count == 0) { ledger.LastBlockReason = "no road of at least 700m"; return false; }
            int firstDirection = UnityEngine.Random.Range(0, 2) == 0 ? -1 : 1;
            // At most eight candidates and 79 samples each. Main roads get the first four attempts.
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var options = preferred.Count > 0 && (attempt < 4 || alternatives.Count == 0) ? preferred : alternatives;
                if (options.Count == 0) options = preferred;
                var candidate = options[UnityEngine.Random.Range(0, options.Count)].Path;
                int direction = attempt % 2 == 0 ? firstDirection : -firstDirection;
                float head = direction > 0 ? UnityEngine.Random.Range(40f, candidate.Length - 610f) : UnityEngine.Random.Range(610f, candidate.Length - 40f);
                if (!Rules.CorridorFits(candidate.Length, head, direction)) continue;
                bool safe = true;
                foreach (float point in Rules.CorridorSamples(head, direction))
                {
                    Vector3 pos = candidate.GetPoint(point), tangent = candidate.GetTangent(point).normalized * direction;
                    if (tangent.sqrMagnitude < 0.9f || Mathf.Abs(tangent.y) > 0.35f)
                    { ledger.LastBlockReason = "route slope/degenerate tangent at=" + FormatPosition(pos); safe = false; break; }
                    if (Blocked(pos, tangent, null) || SolidObstacle(null, pos, tangent)) { safe = false; break; }
                }
                if (!safe) continue;
                road = candidate; distance = head; startDistance = head; travelDirection = direction;
                Puts("Selected safe convoy corridor: start=" + head.ToString("F1") + " roadLength=" + candidate.Length.ToString("F1") + " direction=" + direction + " checkedAhead=600m candidate=" + (attempt + 1));
                return true;
            }
            return false;
        }
        private void StartRun()
        {
            if (!Ready() || Current != null) return;
            if (!SelectStart()) { PrintWarning("No safe 600m convoy corridor in bounded candidate search; lastBlock=" + (ledger.LastBlockReason ?? "none")); Schedule(); return; }
            blockedSince = 0; waitingPassTarget = null; waitingPassSince = 0; pushes.Clear(); ledger.LastBlockReason = null; carOrigins.Clear(); carObservedPositions.Clear(); carTravelled.Clear();
            ledger.Current = new Run { PrepareUntil = Now + 30 }; if (!Save()) return;
            spawning = true;
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    var pos = road.GetPoint(Rules.CarDistance(distance, travelDirection, i)) + Vector3.up * 0.4f;
                    string prefab = i == 1 ? "assets/content/vehicles/modularcar/4module_car_spawned.entity.prefab" : "assets/content/vehicles/modularcar/3module_car_spawned.entity.prefab";
                    var car = Spawn(prefab, pos, "car", Quaternion.LookRotation(road.GetTangent(Rules.CarDistance(distance, travelDirection, i)) * travelDirection)) as ModularCar;
                    if (car == null) throw new Exception("Modular vehicle prefab unavailable");
                    PrepareEmptyCar(car);
                    Current.Cars.Add(car.net.ID.Value);
                    carOrigins[car.net.ID.Value] = car.transform.position; carObservedPositions[car.net.ID.Value] = car.transform.position; carTravelled[car.net.ID.Value] = 0;
                    AddModule(car, "vehicle.1mod.cockpit.armored", 0);
                    AddModule(car, i == 1 ? "vehicle.2mod.flatbed" : "vehicle.2mod.passengers", 1);
                    foreach (var body in car.GetComponentsInChildren<Rigidbody>()) body.isKinematic = true;
                }
                center = Current.Cars.Select(id => Entity(id).transform.position).Aggregate(Vector3.zero, (a, b) => a + b) / 3f;
                for (int i = 0; i < 8; i++)
                {
                    var npc = Spawn(NpcPrefab, center + Vector3.up, "npc") as ScientistNPC;
                    if (npc == null) throw new Exception("Scientist prefab invalid");
                    npc.startHealth = 150; npc.InitializeHealth(150, 150);
                    foreach (var oldItem in npc.inventory.containerBelt.itemList.ToArray()) oldItem.Remove();
                    var gun = ItemManager.CreateByName("rifle.ak");
                    if (gun == null || !gun.MoveToContainer(npc.inventory.containerBelt)) throw new Exception("NPC rifle unavailable");
                    npc.UpdateActiveItem(gun.uid);
                    var projectile = gun.GetHeldEntity() as BaseProjectile;
                    if (projectile == null) throw new Exception("NPC rifle is not a projectile weapon");
                    projectile.primaryMagazine.contents = projectile.primaryMagazine.capacity; projectile.SendNetworkUpdate();
                    Current.Npcs.Add(npc.net.ID.Value);
                }
                for (int i = 0; i < 2; i++)
                {
                    var box = Spawn(CratePrefab, center + Vector3.up * 2, "box") as HackableLockedCrate;
                    if (box == null) throw new Exception("Cargo prefab invalid");
                    Current.Boxes.Add(box.net.ID.Value); box.SetParent(Entity(Current.Cars[1]), true);
                    box.transform.localPosition = new Vector3(i == 0 ? -0.7f : 0.7f, 1.5f, -1.5f);
                    SetCrate(box, false);
                }
                RegisterChildren();
                Spawn("assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab", center, "marker");
                Spawn("assets/prefabs/tools/map/genericradiusmarker.prefab", center, "marker");
                UpdateMarkers(); Save();
                // NPC brains/navigators initialize asynchronously. Tick waits at most 30 seconds for this same run.
                // No detached callback can accidentally board a later event after cancellation/reload.
            }
            catch (Exception ex) { PrintError(ex.ToString()); Finish("生成失败"); }
            finally { spawning = false; }
        }
        private void PrepareEmptyCar(ModularCar car)
        {
            if (!spawning || FindExact(car)?.Kind != "car" || FindExact(car)?.Event != Current?.Id)
                throw new InvalidOperationException("Only a newly spawned registered convoy car may be prepared");
            // Item.Remove alone is deferred and leaves its parent/socket state behind until the item manager runs.
            foreach (var module in car.Inventory.ModuleContainer.itemList.ToArray()) car.Inventory.RemoveAndDestroy(module);
            if (car.Inventory.ModuleContainer.itemList.Count != 0 || car.NumAttachedModules != 0)
                throw new Exception("New convoy car did not become an empty chassis");
        }
        private void AddModule(ModularCar car, string shortname, int socket)
        {
            var item = ItemManager.CreateByName(shortname);
            if (item == null) throw new Exception("Unknown vehicle module: " + shortname);
            if (car.TryAddModule(item, socket)) return;
            item.RemoveFromContainer(); item.Remove();
            throw new Exception("Could not attach " + shortname + " at socket " + socket);
        }
        private BaseEntity Spawn(string prefab, Vector3 pos, string kind, Quaternion? rotation = null)
        {
            var e = GameManager.server.CreateEntity(prefab, pos, rotation ?? Quaternion.identity);
            if (e == null) throw new Exception(prefab);
            var record = new Record { Event = Current.Id, Prefab = e.PrefabName, Kind = kind, Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) };
            e.OwnerID = record.Token; e.enableSaving = true; pending[e] = record;
            try
            {
                if (kind == "car" && e is ModularCar car)
                {
                    // Replace the instance field, never mutate the prefab's shared settings object.
                    // Native ServerInit otherwise installs random modules and schedules admin fuel/component bonuses.
                    var preset = AccessTools.Field(typeof(ModularCar), "spawnSettings");
                    if (preset == null) throw new MissingFieldException("ModularCar.spawnSettings");
                    preset.SetValue(car, new ModularCar.SpawnSettings { useSpawnSettings = false });
                }
                if (e is LootContainer loot) { loot.minSecondsBetweenRefresh = 0; loot.maxSecondsBetweenRefresh = 0; }
                if (e is HackableLockedCrate crate) { crate.shouldDecay = false; crate.shouldParent = false; }
                if (kind == "marker") { e.enableSaving = false; if (e is VendingMachineMapMarker vending) vending.enabled = false; }
                e.Spawn(); Attach(e, record);
                if (e is LootContainer box)
                {
                    box.CancelInvoke(box.SpawnLoot);
                    if (box.inventory == null || box.inventory.itemList.Count == 0) throw new Exception("Reward pool produced empty cargo");
                    record.Filled = true; Save();
                }
                return e;
            }
            catch { if (!e.IsDestroyed) e.Kill(); throw; }
            finally { pending.Remove(e); }
        }
        private void Attach(BaseEntity e, Record record)
        {
            if (e.net == null) throw new Exception("Missing entity ID");
            record.Id = e.net.ID.Value; e.OwnerID = record.Token;
            ledger.Entities[record.Id] = record; live[record.Id] = e;
            if (record.Kind == "npc") npcHistory[e] = record;
            if (!Save()) throw new Exception("Entity registration not durable");
        }
        private void RegisterChildren()
        {
            foreach (var id in Current.Cars)
            foreach (var e in Entity(id).GetComponentsInChildren<BaseEntity>())
            {
                if (e == null || e.net == null || FindExact(e) != null) continue;
                Attach(e, new Record { Event = Current.Id, Kind = "part", Prefab = e.PrefabName, Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) });
            }
        }
        private BaseEntity Entity(ulong id) { live.TryGetValue(id, out var e); return e; }
        private Record FindExact(BaseEntity e)
        {
            if (ReferenceEquals(e, null)) return null;
            if (pending.TryGetValue(e, out var p)) return p;
            if (npcHistory.TryGetValue(e, out var history)) return history;
            if (e.net != null && ledger != null && ledger.Entities.TryGetValue(e.net.ID.Value, out var r) && e.OwnerID == r.Token) return r;
            return null;
        }
        private Record Find(BaseEntity e)
        {
            for (int i = 0; e != null && i < 8; i++, e = e.GetParentEntity()) { var r = FindExact(e); if (r != null) return r; }
            return null;
        }
        private BaseEntity ObstacleEntity(Collider collider)
        {
            var e = collider.GetComponentInParent<BaseEntity>();
            for (var parent = e; parent != null; parent = parent.GetParentEntity())
                if (parent is BuildingBlock || parent is BasePlayer || parent is BaseVehicle) return parent;
            return e;
        }
        private bool Blocked(Vector3 pos, Vector3 tangent, BaseEntity own)
        {
            blockingEntity = null;
            var candidates = new List<BaseEntity>();
            // Same 3.4m width / 9m length as the conservative chassis hull; lower vertically to notice crouched/sleeping people.
            foreach (var collider in Physics.OverlapBox(pos + Vector3.up * 1.25f, new Vector3(1.7f, 1.2f, 4.5f), Quaternion.LookRotation(tangent), Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore))
            {
                var e = ObstacleEntity(collider);
                if (e == null || Find(e) != null || IsPassing(e) || !(e is BasePlayer || e is BaseVehicle || e is BuildingBlock || e is StorageContainer)) continue;
                candidates.Add(SupportedPassTarget(e) ?? e);
            }
            blockingEntity = Rules.PreferExisting(candidates, waitingPassTarget);
            if (blockingEntity == null) return false;
            ledger.LastBlockReason = "dynamic " + DescribeBlocker(blockingEntity, blockingEntity.transform.position, own) + " probe=" + FormatPosition(pos);
            return true;
        }
        private static string FormatPosition(Vector3 p) => "(" + p.x.ToString("F1") + "," + p.y.ToString("F1") + "," + p.z.ToString("F1") + ")";
        private string DescribeBlocker(BaseEntity entity, Vector3 position, BaseEntity car)
        {
            return "entity=" + (entity == null ? "none/static-world" : entity.GetType().Name + ":" + entity.ShortPrefabName) +
                " at=" + FormatPosition(position) + " probeCar=" + (car?.net == null || Current == null ? "spawn" : Current.Cars.IndexOf(car.net.ID.Value).ToString()) + " relative=" + (car == null ? "spawn-probe" : FormatPosition(car.transform.InverseTransformPoint(position)));
        }
        private bool SolidObstacle(BaseEntity car, Vector3 pos, Vector3 tangent)
        {
            // Broad hull overlap includes the proposed motion endpoint. At <=6m/s and .25s ticks the hull overlaps the previous hull.
            foreach (var collider in Physics.OverlapBox(pos + Vector3.up * 1.7f, new Vector3(1.7f, 0.85f, 4.5f), Quaternion.LookRotation(tangent), Rules.VehicleObstacleMask, QueryTriggerInteraction.Ignore))
            {
                if (collider is TerrainCollider) continue;
                var entity = ObstacleEntity(collider);
                if (entity != null && (Find(entity) != null || IsPassing(entity))) continue;
                blockingEntity = entity;
                ledger.LastBlockReason = "solid collider=" + collider.GetType().Name + " layer=" + LayerMask.LayerToName(collider.gameObject.layer) +
                    " mesh=" + (collider is MeshCollider mesh && mesh.sharedMesh != null ? mesh.sharedMesh.name : "n/a") + " " +
                    DescribeBlocker(entity, collider.bounds.center, car) + " probe=" + FormatPosition(pos);
                return true;
            }
            return false;
        }
        private BaseEntity SupportedPassTarget(BaseEntity target)
        {
            if (target is BasePlayer player)
            {
                if (player.IsNpc) return null;
                var mounted = player.GetMountedVehicle();
                if (mounted != null) return mounted is ModularCar || mounted is TrainCar ? mounted : null;
                return player;
            }
            return target is ModularCar || target is TrainCar ? target : null;
        }
        private bool IsPassing(BaseEntity entity) => entity != null && !(entity is BuildingBlock) && passes.Any(p => p.Members.Any(member => IsPartOf(entity, member)));
        private void TryPassObstacle(BaseEntity obstacle)
        {
            if (Current?.Phase != Phase.Patrol || !healthy || !patched) return;
            var target = SupportedPassTarget(obstacle);
            if (target == null || Find(target) != null) { waitingPassTarget = null; waitingPassSince = 0; return; }
            var existing = passes.FirstOrDefault(p => ReferenceEquals(p.Target, target));
            if (existing != null) { RefreshPassPairs(existing); return; }
            bool same = ReferenceEquals(waitingPassTarget, target);
            if (!same) { waitingPassTarget = target; waitingPassSince = Now; }
            if (!Rules.MayPass(Current.Phase, same, Now - waitingPassSince) || passes.Count >= 8) return;
            var state = new PassState { Target = target, StartDistance = distance };
            state.Members.Add(target); passes.Add(state); RefreshPassPairs(state);
            if (state.Pairs.Count == 0) { ReleasePass(state); return; }
            Puts("Temporary precise collision pass enabled after 8s for " + target.GetType().Name + " at=" + FormatPosition(target.transform.position) + "; pairCount=" + state.Pairs.Count);
        }
        private void RefreshPassPairs(PassState state)
        {
            if (Current == null || state.Target == null || state.Target.IsDestroyed) return;
            // Only Patrol can expand an exception to newly added colliders/passengers. A parked battle keeps existing overlapping pairs only.
            if (Current.Phase != Phase.Patrol) { MaintainPassPairs(state); return; }
            if (state.Target is BaseVehicle car)
            {
                var passengers = new List<BasePlayer>(); car.GetMountedPlayers(passengers);
                foreach (var passenger in passengers.Where(p => p != null && !p.IsNpc)) state.Members.Add(passenger);
            }
            var ownColliders = Current.Cars.Select(Entity).Where(e => e != null && !e.IsDestroyed)
                .SelectMany(e => e.GetComponentsInChildren<Collider>(true))
                .Where(c => c != null && (!(ObstacleEntity(c) is BasePlayer player) || player.IsNpc && Find(player)?.Kind == "npc" && Find(player)?.Event == Current.Id)).Distinct().ToArray();
            var triggers = new List<TriggerBase>();
            foreach (var hurt in state.Target.GetComponentsInChildren<TriggerHurtNotChild>(true))
                if (IsPartOf(hurt.SourceEntity, state.Target)) triggers.Add(hurt);
            if (state.Target is TrainCar train)
            {
                if (train.FrontCollisionTrigger != null) triggers.Add(train.FrontCollisionTrigger);
                if (train.RearCollisionTrigger != null) triggers.Add(train.RearCollisionTrigger);
            }
            var otherColliders = state.Members.Where(e => e != null && !e.IsDestroyed)
                .SelectMany(e => e.GetComponentsInChildren<Collider>(true)).Concat(triggers.Select(TriggerCollider)).Where(c => c != null && c.GetComponentInParent<BuildingBlock>() == null).Distinct().ToArray();
            foreach (var own in ownColliders)
            foreach (var other in otherColliders)
            {
                if (ReferenceEquals(own, other)) continue;
                string key = own.GetInstanceID() + ":" + other.GetInstanceID();
                if (!collisionPairs.TryGetValue(key, out var pair))
                {
                    pair = new CollisionPair { Own = own, Other = other, OriginalIgnored = Physics.GetIgnoreCollision(own, other), TargetTrigger = triggers.FirstOrDefault(t => ReferenceEquals(TriggerCollider(t), other)) };
                    collisionPairs[key] = pair;
                }
                pair.Users.Add(state); state.Pairs.Add(key);
                Physics.IgnoreCollision(own, other, true); // Includes exact trigger pairs, never a layer/global collider toggle.
                pair.TargetTrigger?.OnTriggerExit(own); // Clear only this convoy collider from proven collision/hurt caches, never an entire trigger.
            }
        }
        private static Collider TriggerCollider(TriggerBase trigger) => trigger is TriggerTrainCollisions train ? train.triggerCollider : trigger is TriggerHurtNotChild hurt ? hurt.triggerCollider : null;
        private void MaintainPassPairs(PassState state)
        {
            foreach (var key in state.Pairs)
                if (collisionPairs.TryGetValue(key, out var pair) && pair.Own != null && pair.Other != null)
                { Physics.IgnoreCollision(pair.Own, pair.Other, true); pair.TargetTrigger?.OnTriggerExit(pair.Own); }
        }
        private bool PassOverlaps(PassState state)
        {
            foreach (var key in state.Pairs)
                if (collisionPairs.TryGetValue(key, out var pair) && pair.Own != null && pair.Other != null && pair.Own.enabled && pair.Other.enabled && pair.Own.bounds.Intersects(pair.Other.bounds)) return true;
            return false;
        }
        private void ReleasePass(PassState state)
        {
            foreach (var key in state.Pairs)
            {
                if (!collisionPairs.TryGetValue(key, out var pair)) continue;
                pair.Users.Remove(state);
                if (pair.Users.Count != 0) continue;
                if (pair.Own != null && pair.Other != null) Physics.IgnoreCollision(pair.Own, pair.Other, pair.OriginalIgnored);
                collisionPairs.Remove(key);
            }
            passes.Remove(state);
        }
        private void UpdatePasses()
        {
            foreach (var state in passes.ToArray())
            {
                if (state.Target == null || state.Target.IsDestroyed) { if (!PassOverlaps(state)) ReleasePass(state); continue; }
                RefreshPassPairs(state);
                bool passed = Current == null || travelDirection * (distance - state.StartDistance) >= 50 || Vector3.Distance(state.Target.transform.position, center) > 80;
                bool stopped = Current == null || Current.Phase != Phase.Patrol;
                if ((passed || stopped) && !PassOverlaps(state))
                { ReleasePass(state); Puts("Restored original collision pairs after full separation for " + state.Target.GetType().Name); }
            }
        }
        private void ReleasePassesAfterOwnedCarsDestroyed()
        {
            // Finish destroys only registered convoy cars before releasing pairs. Their removed colliders cannot fling a still-overlapping target.
            foreach (var state in passes.ToArray()) ReleasePass(state);
            waitingPassTarget = null; waitingPassSince = 0;
        }
        private bool IsPartOf(BaseEntity entity, BaseEntity root)
        {
            for (int i = 0; entity != null && i < 12; i++, entity = entity.GetParentEntity()) if (ReferenceEquals(entity, root)) return true;
            return false;
        }
        private bool SafeGround(Vector3 probe, BaseEntity target, out Vector3 ground)
        {
            ground = Vector3.zero;
            foreach (var hit in Physics.RaycastAll(probe + Vector3.up * 1.5f, Vector3.down, 3f, Rules.VehicleObstacleMask, QueryTriggerInteraction.Ignore).OrderBy(x => x.distance))
            {
                var e = ObstacleEntity(hit.collider); if (e != null && IsPartOf(e, target)) continue;
                if (e != null || hit.normal.y < 0.95f || WaterLevel.Test(hit.point + Vector3.up * 0.05f, true, true, target)) return false;
                ground = hit.point; return true;
            }
            return false;
        }
        private bool SweepClear(BaseEntity target, Vector3 side, bool vehicle)
        {
            Vector3 origin = target.transform.position;
            if (!SafeGround(origin, target, out var initial)) return false;
            if (!vehicle && Math.Abs(initial.y - origin.y) > 0.25f) return false;
            Vector3 forward = target.transform.forward; forward.y = 0; forward.Normalize();
            Vector3 right = target.transform.right; right.y = 0; right.Normalize();
            float halfX = vehicle ? Math.Max(1f, target.bounds.extents.x) : 0.6f;
            float halfZ = vehicle ? Math.Max(2f, target.bounds.extents.z) : 0.6f;
            // Check every half metre and all four footprint corners, not merely the destination.
            for (float step = 0; step <= SideClearance; step += 0.5f)
            foreach (float x in new[] { -halfX, halfX })
            foreach (float z in new[] { -halfZ, halfZ })
            {
                Vector3 probe = origin + side * step + right * x + forward * z;
                if (!SafeGround(probe, target, out var ground) || Math.Abs(ground.y - initial.y) > 0.2f) return false;
            }
            RaycastHit[] sweep; Collider[] startOverlap, destination;
            if (vehicle)
            {
                Vector3 center = target.transform.TransformPoint(target.bounds.center), extents = target.bounds.extents + new Vector3(0.15f, 0.05f, 0.15f);
                // The ground-contact underside is checked separately by the footprint rays.
                center += Vector3.up * 0.2f; extents.y = Math.Max(0.35f, extents.y - 0.2f);
                startOverlap = Physics.OverlapBox(center, extents, target.transform.rotation, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                sweep = Physics.BoxCastAll(center, extents, side, target.transform.rotation, SideClearance, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                destination = Physics.OverlapBox(center + side * SideClearance, extents, target.transform.rotation, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
            }
            else
            {
                var player = target as BasePlayer; float radius = BasePlayer.GetRadius() + 0.05f;
                Vector3 lower = origin + Vector3.up * (radius + 0.1f), upper = origin + Vector3.up * Math.Max(radius + 0.1f, player.GetHeight() - radius);
                startOverlap = Physics.OverlapCapsule(lower, upper, radius, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                sweep = Physics.CapsuleCastAll(lower, upper, radius, side, SideClearance, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
                destination = Physics.OverlapCapsule(lower + side * SideClearance, upper + side * SideClearance, radius, Rules.DynamicObstacleMask, QueryTriggerInteraction.Ignore);
            }
            return !startOverlap.Any(c => !IsPartOf(ObstacleEntity(c), target)) && !sweep.Any(h => !IsPartOf(ObstacleEntity(h.collider), target)) && !destination.Any(c => !IsPartOf(ObstacleEntity(c), target));
        }
        private void TryYieldObstacle(BaseEntity target, Vector3 tangent)
        {
            if (Current?.Phase != Phase.Patrol || !healthy || !patched || target == null || Find(target) != null) return;
            var player = target as BasePlayer; var car = target as ModularCar;
            if (player != null && (player.IsNpc || !player.IsConnected || player.IsDead() || player.IsSleeping() || !player.IsOnGround() || player.IsWounded() || player.isMounted || player.IsSwimming() || player.GetParentEntity() != null)) return;
            if (car != null && (car.AnyMounted() || car.IsFlipped() || car.TowBody == null || car.TowBody.isKinematic || car.TowBody.linearVelocity.magnitude > 0.2f || car.GetWheels().Any(w => w?.wheelCollider == null || !w.wheelCollider.isGrounded))) return;
            if (player == null && car == null) return; // Railway, boats, buildings and other vehicle classes remain hard obstacles.
            if (!pushes.TryGetValue(target, out var state))
            { state = new PushState { Origin = target.transform.position, LastPosition = target.transform.position }; pushes[target] = state; }
            float observed = Vector3.Distance(state.LastPosition, target.transform.position); state.ObservedTravel += observed; state.LastPosition = target.transform.position;
            if (!Rules.MayPush(state.Attempts, Now, state.NextPulse, Math.Max(state.ObservedTravel, Vector3.Distance(state.Origin, target.transform.position)))) return;
            state.NextPulse = Now + 2; // Bound safety-query cost even when neither side is safe.
            tangent.y = 0; tangent.Normalize(); Vector3 side = Vector3.Cross(Vector3.up, tangent).normalized;
            // Prefer the side on which the obstacle already lies, then test the other side.
            if (Vector3.Dot(target.transform.position - center, side) < 0) side = -side;
            if (!SweepClear(target, side, car != null))
            {
                side = -side;
                if (!SweepClear(target, side, car != null))
                { if (!state.SafetyRejected) Puts("Nudge refused: no continuously supported clear 3m side path for " + target.GetType().Name); state.SafetyRejected = true; return; }
            }
            state.SafetyRejected = false; state.Attempts++; state.NextPulse = Now + 2; state.PulsePosition = target.transform.position;
            if (player != null) player.DoPush(side * 0.75f); // Native client force request, deliberately not a distance/teleport promise.
            else
            {
                state.ProtectedUntil = Now + 2;
                Vector3 velocity = car.TowBody.linearVelocity; Vector3 horizontal = new Vector3(velocity.x, 0, velocity.z);
                Vector3 desired = Vector3.ClampMagnitude(horizontal + side * 0.35f, 0.5f);
                car.TowBody.WakeUp(); car.TowBody.AddForce(desired - horizontal, ForceMode.VelocityChange);
            }
            Puts("Requested safe sideways nudge: type=" + target.GetType().Name + " attempt=" + state.Attempts + " observedTravel=" + state.ObservedTravel.ToString("F2") + "m at=" + FormatPosition(target.transform.position));
        }
        private ModularCar ProtectedPushedCar(BaseEntity entity)
        {
            foreach (var pair in pushes)
                if (pair.Key is ModularCar car && car != null && !car.IsDestroyed && pair.Value.ProtectedUntil > Now &&
                    Vector3.Distance(car.transform.position, pair.Value.PulsePosition) <= 2 && IsPartOf(entity, car)) return car;
            return null;
        }
        private string PushSummary()
        {
            float observed = 0; int attempts = 0;
            foreach (var pair in pushes)
            {
                attempts += pair.Value.Attempts;
                observed += pair.Value.ObservedTravel + (pair.Key == null || pair.Key.IsDestroyed ? 0 : Vector3.Distance(pair.Value.LastPosition, pair.Key.transform.position));
            }
            return "activePassTargets=" + passes.Count + " collisionPairs=" + collisionPairs.Count + " nudgeRequests=" + attempts + " observedTargetTravel=" + observed.ToString("F2") + "m (includes voluntary movement)";
        }
        private void Move(float delta)
        {
            float next = Rules.Advance(distance, travelDirection, settings.SpeedMetresPerSecond, Rules.MotionDelta(delta));
            if (Rules.RoadEnd(next, travelDirection, road.Length)) { Finish("道路终点安全撤离"); return; }
            for (int i = 0; i < 3; i++)
            {
                Vector3 pos = road.GetPoint(Rules.CarDistance(next, travelDirection, i));
                if (Blocked(pos, road.GetTangent(Rules.CarDistance(next, travelDirection, i)).normalized * travelDirection, Entity(Current.Cars[i])) || SolidObstacle(Entity(Current.Cars[i]), pos, road.GetTangent(Rules.CarDistance(next, travelDirection, i)) * travelDirection))
                {
                    if (blockedSince == 0) { blockedSince = Now; Puts("Convoy stopped: " + ledger.LastBlockReason); }
                    TryYieldObstacle(blockingEntity, road.GetTangent(Rules.CarDistance(next, travelDirection, i)).normalized * travelDirection);
                    TryPassObstacle(blockingEntity);
                    if (Now - blockedSince >= 180) Finish("道路连续阻塞180秒，安全撤离");
                    return;
                }
            }
            if (blockedSince > 0) Puts("Convoy corridor clear after " + (Now - blockedSince).ToString("F1") + "s; proceeding only after fresh collision check. " + PushSummary());
            blockedSince = 0; waitingPassTarget = null; waitingPassSince = 0; distance = next;
            for (int i = 0; i < 3; i++)
            {
                var car = Entity(Current.Cars[i]); if (car == null || car.IsDestroyed) throw new Exception("Missing convoy car");
                var body = car.GetComponent<Rigidbody>(); if (body == null) throw new Exception("Car rigidbody missing");
                Vector3 tangent = road.GetTangent(Rules.CarDistance(distance, travelDirection, i)).normalized * travelDirection;
                if (Mathf.Abs(tangent.y) > 0.35f) throw new Exception("Road slope outside prototype limit");
                body.MovePosition(road.GetPoint(Rules.CarDistance(distance, travelDirection, i)) + Vector3.up * 0.4f);
                body.MoveRotation(Quaternion.LookRotation(tangent));
                car.SendNetworkUpdate();
            }
            center = Current.Cars.Select(id => Entity(id).transform.position).Aggregate(Vector3.zero, (a, b) => a + b) / 3f;
        }
        private void Board()
        {
            for (int i = 0; i < Current.Npcs.Count; i++)
            {
                if (Current.Defeated.Contains(Current.Npcs[i])) continue;
                var npc = Entity(Current.Npcs[i]) as ScientistNPC;
                if (npc?.Brain?.Navigator?.Agent == null) throw new Exception("NPC navigator missing");
                npc.Brain.Navigator.Agent.enabled = false; npc.Brain.enabled = false;
                npc.SetParent(Entity(Current.Cars[i % 3]), true);
                npc.transform.localPosition = new Vector3(i % 2 == 0 ? -0.65f : 0.65f, 1.5f, -1 - i / 3 * 0.6f);
                npc.SendNetworkUpdate();
            }
        }
        private void Deploy()
        {
            for (int i = 0; i < Current.Npcs.Count; i++)
            {
                if (Current.Defeated.Contains(Current.Npcs[i])) continue;
                var npc = Entity(Current.Npcs[i]) as ScientistNPC;
                var car = Entity(Current.Cars[i % 3]);
                Vector3 pos = car.transform.TransformPoint(new Vector3(i % 2 == 0 ? -4 : 4, 0, -i / 3));
                if (!NavMesh.SamplePosition(pos, out var nav, 6, NavMesh.AllAreas)) throw new Exception("No safe NPC dismount NavMesh");
                npc.SetParent(null, true); npc.transform.position = nav.position;
                npc.Brain.Navigator.Agent.enabled = true; npc.Brain.Navigator.Agent.Warp(nav.position); npc.Brain.enabled = true;
                if (!npc.Brain.Navigator.SetDestination(nav.position, BaseNavigator.NavigationSpeed.Normal)) throw new Exception("NPC navigation refused");
                npc.SendNetworkUpdate();
            }
        }
        private bool Fighter(BasePlayer p) => healthy && Current != null && Current.Phase == Phase.Battle && p != null && !p.IsNpc && p.IsConnected && !p.IsDead() && Current.Members.Contains(p.userID) && Vector3.Distance(p.transform.position, center) <= 150;
        // Native ThrownWeapon/BaseLauncher set creatorEntity=player; TimedExplosive passes that player as HitInfo.Initiator.
        // Thus this includes native player rockets/grenades/C4, while rejecting automated/unknown sources without OwnerID guessing.
        private bool Direct(BasePlayer p, HitInfo hit) => p != null && !p.IsNpc && p.IsConnected && !p.IsDead() && ReferenceEquals(hit.Initiator, p) && !(hit.WeaponPrefab is BaseVehicle) && hit.damageTypes.Total() > 0;
        private bool? Damage(BaseEntity victim, HitInfo hit)
        {
            if (hit == null || victim == null) return null;
            var pushedVictim = ProtectedPushedCar(victim); var pushedSource = ProtectedPushedCar(hit.Initiator);
            if ((pushedVictim != null || pushedSource != null) && hit.damageTypes.Has(Rust.DamageType.Collision))
                hit.damageTypes.Set(Rust.DamageType.Collision, 0); // Preserve any bullet/explosion components and all ordinary PVE hooks.
            var r = Find(victim);
            if (r != null)
            {
                var p = hit.InitiatorPlayer;
                if (healthy && Current?.Id == r.Event && Current.Phase == Phase.Patrol && Current.PatrolSeconds < 1800 && (r.Kind == "car" || r.Kind == "part" || r.Kind == "npc") && Direct(p, hit) && Vector3.Distance(p.transform.position, victim.transform.position) <= 100)
                {
                    var members = new HashSet<ulong> { p.userID }; var team = p.Team;
                    if (team != null) foreach (var id in team.members) members.Add(id);
                    if (Rules.Claim(Current, members))
                    {
                        foreach (var record in ledger.Entities.Values.Where(x => x.Event == Current.Id && x.Kind != "corpse")) record.Members = members.ToList();
                        if (!Save()) return false;
                        try { Deploy(); UpdateMarkers(); PrintToChat("装甲车队已被队伍认领，战区半径150米。清场即开箱，离场5分钟后释放。"); }
                        catch (Exception ex) { PrintError(ex.Message); Finish("无法安全下车"); return false; }
                    }
                }
                return r.Kind == "npc" && !r.Dead && Fighter(p) && Direct(p, hit) && Vector3.Distance(victim.transform.position, center) <= 150;
            }
            var source = Find(hit.Initiator) ?? Find(hit.Initiator?.creatorEntity);
            if (source == null) return null;
            if (source.Kind != "npc" || Current?.Id != source.Event || Current.Phase != Phase.Battle) return false;
            if (victim is BasePlayer player) return Fighter(player);
            return victim is BaseVehicle && victim.OwnerID != 0 && Current.Members.Contains(victim.OwnerID) && Vector3.Distance(victim.transform.position, center) <= 150;
        }
        private object CanEntityTakeDamage(BaseEntity e, HitInfo hit) => Damage(e, hit);
        private object OnEntityTakeDamage(BaseCombatEntity e, HitInfo hit)
        {
            if (Damage(e, hit) != false) return null;
            hit.damageTypes.Clear(); hit.DidHit = false; hit.DoHitEffects = false; return true;
        }
        private object OnNpcTarget(BaseEntity npc, BaseEntity target) => Find(npc)?.Kind == "npc" && !Fighter(target as BasePlayer) ? (object)true : null;
        private void OnEntityDeath(ScientistNPC npc, HitInfo hit)
        {
            var r = FindExact(npc); if (r?.Kind != "npc" || cleaning) return;
            if (!Fighter(hit?.InitiatorPlayer)) { Finish("守军异常死亡"); return; }
            r.Dead = true; r.Members = Current.Members.ToList();
            if (!Rules.Defeat(Current, r.Id, Now) || !Save()) return;
            if (Current.Phase == Phase.Looting)
            {
                foreach (var id in Current.Boxes) { var box = Entity(id) as HackableLockedCrate; if (box == null) { Finish("货箱丢失"); return; } SetCrate(box, true); }
                UpdateMarkers();
                PrintToChat("装甲车队已清场，归属队伍有20分钟搜刮2个货箱。");
            }
        }
        private object OnCorpsePopulate(NPCPlayer npc, NPCPlayerCorpse corpse)
        {
            var r = FindExact(npc); if (r?.Kind != "npc" || corpse == null || cleaning) return null;
            var copy = new Record { Event = r.Event, Kind = "corpse", Prefab = corpse.PrefabName, Members = r.Members.ToList(), Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) };
            pending[corpse] = copy; corpse.OwnerID = copy.Token;
            if (corpse.net != null) { Attach(corpse, copy); pending.Remove(corpse); }
            NextTick(() => { copy.Filled = true; Save(); });
            return null;
        }
        private void OnEntitySpawned(BaseEntity e)
        {
            if (pending.TryGetValue(e, out var r) && e.net != null) Attach(e, r);
            if (corpseDrop != null && e is DroppedItemContainer)
            {
                var copy = new Record { Event = corpseDrop.Event, Kind = "corpse", Prefab = e.PrefabName, Members = corpseDrop.Members.ToList(), Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) };
                Attach(e, copy); NextTick(() => { copy.Filled = true; Save(); });
            }
        }
        private void OnEntityKill(BaseNetworkable e)
        {
            var entity = e as BaseEntity; var r = FindExact(entity); if (r == null) return;
            live.Remove(r.Id);
            bool emptyCargo = r.Kind == "box" && Current?.Phase == Phase.Looting && entity is LootContainer cargo && cargo.inventory != null && cargo.inventory.itemList.Count == 0;
            if (!cleaning && !spawning && Current?.Id == r.Event && !r.Dead && !emptyCargo && (r.Kind == "npc" || r.Kind == "car" || r.Kind == "box"))
                NextTick(() => Finish("活动实体异常消失"));
            // Dead NPC record remains until corpse creation completes.
            if (r.Kind != "npc") ledger.Entities.Remove(r.Id);
            Save();
        }
        private void SetCrate(HackableLockedCrate box, bool unlocked)
        {
            box.CancelInvoke(box.HackProgress); box.CancelInvoke(box.SpawnLoot); box.shouldDecay = false; box.RefreshDecay();
            box.SetFlag(BaseEntity.Flags.Reserved1, false); box.SetFlag(BaseEntity.Flags.Reserved3, unlocked); box.SetFlag(BaseEntity.Flags.Locked, false);
            box.isLootable = unlocked; box.SendNetworkUpdate();
            var field = AccessTools.Field(typeof(HackableLockedCrate), "mapMarkerInstance");
            var marker = field?.GetValue(box) as BaseEntity;
            if (marker != null && !marker.IsDestroyed) marker.Kill();
            field?.SetValue(box, null);
        }
        private object Loot(BasePlayer p, BaseEntity e)
        {
            var r = Find(e); if (r == null) return null;
            if (!healthy || !patched || p == null || !r.Members.Contains(p.userID)) return false;
            if (r.Kind == "corpse") return null;
            if (r.Kind == "box" && Current?.Id == r.Event && Current.Phase == Phase.Looting && Now < Current.LootUntil) return null;
            return false;
        }
        private object CanLootEntity(BasePlayer p, StorageContainer e) => Loot(p, e);
        private object CanLootEntity(BasePlayer p, LootableCorpse e) => Loot(p, e);
        private object CanLootEntity(BasePlayer p, DroppedItemContainer e) => Loot(p, e);
        private object ShouldBLPopulate_Container(ulong id)
        { return ledger != null && ledger.Entities.TryGetValue(id, out var r) && r.Kind == "box" && r.Filled ? (object)false : null; }
        private void UpdateMarkers()
        {
            if (Current == null) return;
            string state = Current.Phase == Phase.Preparing ? "准备出发" : Current.Phase == Phase.Patrol ? "巡逻 · 首击认领" : Current.Phase == Phase.Returning ? "守军回车" : Current.Phase == Phase.Battle ? "队伍交战 · 剩余" + (8 - Current.Defeated.Count) + "人" : "搜刮 · 剩余" + Math.Ceiling(Math.Max(0, Current.LootUntil - Now) / 60) + "分钟";
            foreach (var pair in ledger.Entities.Where(x => x.Value.Event == Current.Id && x.Value.Kind == "marker"))
            {
                var e = Entity(pair.Key); if (e == null || e.IsDestroyed) throw new Exception("Map marker lost");
                e.transform.position = center;
                if (e is VendingMachineMapMarker name) name.markerShopName = "装甲车队 | " + state + " | 战区150米";
                if (e is MapMarkerGenericRadius radius) { radius.radius = 0.25f; radius.alpha = 0.65f; radius.color1 = Color.yellow; radius.color2 = Color.black; radius.SendUpdate(); }
                e.SendNetworkUpdate();
            }
        }
        private object CanHackCrate(BasePlayer p, HackableLockedCrate e) => Find(e) != null ? (object)false : null;
        private object CanMountEntity(BasePlayer p, BaseMountable e) => Find(e) != null ? (object)false : null;
        private object CanPickupEntity(BasePlayer p, BaseCombatEntity e) => Find(e) != null ? (object)false : null;
        private BaseEntity ContainerEntity(ItemContainer container)
        {
            if (container == null) return null;
            if (container.entityOwner != null) return container.entityOwner;
            return live.Values.FirstOrDefault(e => e is LootableCorpse c && c.containers != null && c.containers.Contains(container) ||
                e is ModularCar car && (ReferenceEquals(car.Inventory.ModuleContainer, container) || ReferenceEquals(car.Inventory.ChassisContainer, container)));
        }
        private bool Transfer(Item item, ItemContainer dest, BasePlayer actor)
        {
            var destination = Find(ContainerEntity(dest));
            if (destination != null && !ReferenceEquals(item?.parent, dest))
            {
                // Only precise synchronous native creation scopes may insert; an actor-less split/automation is not proof of native loot.
                bool populating = destination.Kind == "corpse" && ((npcDeathScope != null && npcDeathScope.Event == destination.Event) ||
                    (corpseDrop != null && corpseDrop.Event == destination.Event && corpseDrop.Members.SequenceEqual(destination.Members)));
                if (!Rules.AllowDeposit(false, actor != null, spawning || populating)) return false;
            }
            BaseEntity source = ContainerEntity(item?.parent);
            var r = Find(source); if (r == null) return true;
            if (ReferenceEquals(r, corpseDrop) && destination?.Kind == "corpse" && destination.Event == r.Event) return true;
            if (ReferenceEquals(item.parent, dest)) return true;
            return dest?.playerOwner != null && Loot(dest.playerOwner, source) == null;
        }
        private object CanMoveItem(Item item, PlayerInventory inventory, ItemContainerId target, int slot, int amount)
        {
            var source = ContainerEntity(item?.parent); var destination = ContainerEntity(inventory?.FindContainer(target));
            if (Find(destination) != null && !ReferenceEquals(item?.parent, inventory?.FindContainer(target))) return false;
            if (Find(source) == null) return null;
            return inventory?.GetCastedEntity() == null || Loot(inventory.GetCastedEntity(), source) != null ? (object)false : null;
        }
        private bool InstallPatches()
        {
            try
            {
                if (PreventLooting == null) throw new Exception("PreventLooting required");
                harmony = new Harmony(PatchId);
                Patch(AccessTools.Method(PreventLooting.GetType(), "xCanLootEntity", new[] { typeof(BasePlayer), typeof(BaseEntity) }), nameof(LootPrefix));
                Patch(AccessTools.Method(PreventLooting.GetType(), "CanLootEntity", new[] { typeof(BasePlayer), typeof(LootableCorpse) }), nameof(LootPrefix));
                Patch(typeof(Item).GetMethods().Single(m => m.Name == "MoveToContainer"), nameof(MovePrefix));
                Patch(AccessTools.Method(typeof(LootContainer), "SpawnLoot", Type.EmptyTypes), nameof(SpawnLootPrefix));
                Patch(AccessTools.Method(typeof(TriggerHurtNotChild), "OnTick", Type.EmptyTypes), nameof(PushedHurtTriggerPrefix));
                var npcCorpse = AccessTools.Method(typeof(NPCPlayer), "CreateCorpse");
                if (npcCorpse == null) throw new MissingMethodException("NPCPlayer.CreateCorpse");
                harmony.Patch(npcCorpse, new HarmonyMethod(typeof(ConvoyEvent), nameof(NpcCorpsePrefix)), finalizer: new HarmonyMethod(typeof(ConvoyEvent), nameof(NpcCorpseFinalizer)));
                var drop = AccessTools.Method(typeof(LootableCorpse), "DropItems", Type.EmptyTypes);
                if (drop == null) throw new MissingMethodException("LootableCorpse.DropItems");
                harmony.Patch(drop, new HarmonyMethod(typeof(ConvoyEvent), nameof(CorpseDropPrefix)), finalizer: new HarmonyMethod(typeof(ConvoyEvent), nameof(CorpseDropFinalizer)));
                Patch(AccessTools.Method(typeof(BaseNavigator), "SetDestination", new[] { typeof(Vector3), typeof(float), typeof(float), typeof(float) }), nameof(DestinationPrefix));
                return true;
            }
            catch (Exception ex) { PrintError("Patch failure: " + ex.Message); harmony?.UnpatchAll(PatchId); return false; }
        }
        private void Patch(MethodInfo target, string prefix) { if (target == null) throw new MissingMethodException(prefix); harmony.Patch(target, new HarmonyMethod(typeof(ConvoyEvent), prefix)); }
        private static bool LootPrefix(BasePlayer __0, BaseEntity __1, ref object __result)
        { if (instance?.Find(__1) == null) return true; __result = instance.Loot(__0, __1); return false; }
        private static bool MovePrefix(Item __instance, ItemContainer __0, BasePlayer __4, ref bool __result)
        { if (instance == null || instance.Transfer(__instance, __0, __4)) return true; __result = false; return false; }
        private static void NpcCorpsePrefix(NPCPlayer __instance, out Record __state)
        { __state = npcDeathScope; npcDeathScope = instance?.FindExact(__instance); }
        private static void NpcCorpseFinalizer(Record __state) { npcDeathScope = __state; }
        private static void CorpseDropPrefix(LootableCorpse __instance, out Record __state)
        { __state = corpseDrop; corpseDrop = instance?.Find(__instance); }
        private static void CorpseDropFinalizer(Record __state) { corpseDrop = __state; }
        private static bool PushedHurtTriggerPrefix(TriggerHurtNotChild __instance)
        { return instance == null || instance.ProtectedPushedCar(__instance.SourceEntity) == null; }
        private static bool SpawnLootPrefix(LootContainer __instance)
        { var r = instance?.Find(__instance); if (r?.Kind != "box") return true; if (r.Populated) return false; r.Populated = true; return true; }
        private static void DestinationPrefix(BaseNavigator __instance, ref Vector3 __0)
        {
            if (instance?.Find(__instance.BaseEntity)?.Kind != "npc") return;
            if (instance.Current == null || !Rules.CanNavigate(instance.Current.Phase)) { __0 = __instance.BaseEntity.transform.position; return; }
            Vector3 offset = __0 - instance.center; if (offset.magnitude > 140) __0 = instance.center + offset.normalized * 140;
        }
        private void Finish(string reason)
        {
            if (Current == null) return;
            SampleMotion();
            ledger.LastEndReason = reason; ledger.LastEndTime = Now; ledger.LastEndMovement = MovementSummary();
            Save(); Puts("Finished convoy: " + reason + "; " + ledger.LastEndMovement);
            string id = Current.Id; cleaning = true;
            // Player entities may become children while standing on moving vehicles. Never kill them with a parent.
            foreach (var player in BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList).Where(p => p != null && !p.IsNpc).ToArray())
            {
                if (Find(player.GetParentEntity())?.Event != id) continue;
                Vector3 pos = player.transform.position;
                player.SetParent(null, true);
                if (NavMesh.SamplePosition(pos + Vector3.right * 5, out var safe, 8, NavMesh.AllAreas)) player.Teleport(safe.position + Vector3.up * 0.2f);
                else player.Teleport(pos + Vector3.up);
            }
            try
            {
                foreach (var pair in ledger.Entities.Where(x => x.Value.Event == id && x.Value.Kind != "corpse").ToArray())
                {
                    var e = Entity(pair.Key);
                    if (e != null && !e.IsDestroyed && e.OwnerID == pair.Value.Token && e.PrefabName == pair.Value.Prefab)
                    {
                        if (e is StorageContainer storage) storage.inventory?.Clear();
                        if (e is ModularCar car) { car.Inventory.ModuleContainer.Clear(); car.Inventory.ChassisContainer.Clear(); }
                        if (e is LootableCorpse corpse) corpse.blockBagDrop = true;
                        if (e is DroppedItemContainer bag) bag.inventory?.Clear();
                        e.Kill();
                    }
                    live.Remove(pair.Key); ledger.Entities.Remove(pair.Key);
                }
                ReleasePassesAfterOwnedCarsDestroyed();
                ledger.Current = null; road = null; npcHistory.Clear();
                var oldPushes = pushes.ToArray();
                timer.Once(2.1f, () => { foreach (var pair in oldPushes) if (pushes.TryGetValue(pair.Key, out var current) && ReferenceEquals(current, pair.Value)) pushes.Remove(pair.Key); });
                Schedule(); PrintToChat("装甲车队结束：" + reason + "。已取得物品与NPC尸体保留。");
            }
            finally { cleaning = false; }
        }
        private void OnServerSave() => Save();
        private void OnPluginUnloaded(Plugin p) { if (p == PreventLooting || p == TruePVE || p == BetterLoot) { patched = false; Finish("依赖卸载"); } }
        [ConsoleCommand("convoyevent.start")]
        private void StartCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (!Ready() || Current != null) { arg.ReplyWith("Protection/reward dependencies unavailable or event already active."); return; }
            StartRun(); arg.ReplyWith(Current == null ? "Convoy not started: no safe corridor or spawn failed; lastBlock=" + (ledger.LastBlockReason ?? "none") + "; lastEnd=" + (ledger.LastEndReason ?? "none") : "Convoy initializing navigators (up to 30 seconds) with real normal rewards; inspect status before acceptance.");
        }
        [ConsoleCommand("convoyevent.stop")]
        private void StopCommand(ConsoleSystem.Arg arg)
        { if (arg.Connection != null && !arg.IsAdmin) return; Finish("管理员停止"); arg.ReplyWith("Stopped; historical NPC loot remains protected until expiry or plugin unload."); }
        private void SampleMotion()
        {
            if (Current == null) return;
            foreach (var id in Current.Cars)
            {
                var car = Entity(id); if (car == null || car.IsDestroyed) continue;
                Vector3 pos = car.transform.position;
                if (carObservedPositions.TryGetValue(id, out var previous))
                    carTravelled[id] = (carTravelled.TryGetValue(id, out var travelled) ? travelled : 0) + Vector3.Distance(previous, pos);
                carObservedPositions[id] = pos;
            }
        }
        private string MovementSummary()
        {
            if (Current == null) return "No active movement";
            string summary = Current.Phase + " guards=" + (8 - Current.Defeated.Count) +
                " direction=" + travelDirection + " routeStart=" + startDistance.ToString("F1") + " remainingRoad=" + (road == null ? "unavailable" : Math.Max(0, travelDirection > 0 ? road.Length - 10 - distance : distance - 10).ToString("F1")) + "m distance=" + distance.ToString("F1") + "/" + (road == null ? "unavailable" : road.Length.ToString("F1")) +
                "m blockedSeconds=" + (blockedSince <= 0 ? "0" : Math.Max(0, Now - blockedSince).ToString("F1")) +
                " patrolSeconds=" + Current.PatrolSeconds.ToString("F1") + " lastBlock=" + (ledger.LastBlockReason ?? "none") + " " + PushSummary();
            for (int i = 0; i < Current.Cars.Count; i++)
            {
                ulong id = Current.Cars[i]; var car = Entity(id);
                if (car == null || car.IsDestroyed) { summary += " | car[" + i + "]=missing"; continue; }
                Vector3 p = car.transform.position;
                float displacement = carOrigins.TryGetValue(id, out var origin) ? Vector3.Distance(origin, p) : 0;
                float travel = carTravelled.TryGetValue(id, out var total) ? total : 0;
                summary += " | car[" + i + "] pos=(" + p.x.ToString("F1") + "," + p.y.ToString("F1") + "," + p.z.ToString("F1") +
                    ") displacement=" + displacement.ToString("F1") + "m observedTravel=" + travel.ToString("F1") + "m";
            }
            return summary;
        }
        private string DiagnosticStatus()
        {
            if (Current != null) return MovementSummary();
            string last = ledger == null || ledger.LastEndTime <= 0 ? "none" :
                DateTimeOffset.FromUnixTimeSeconds((long)ledger.LastEndTime).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ") + " " + ledger.LastEndReason;
            return "No active convoy; enabled=" + settings.AutomaticScheduling + "; lastEnd=" + last + "; lastBlock=" + (ledger?.LastBlockReason ?? "none") +
                (string.IsNullOrEmpty(ledger?.LastEndMovement) ? "" : "; " + ledger.LastEndMovement);
        }
        [ConsoleCommand("convoyevent.status")]
        private void Status(ConsoleSystem.Arg arg)
        { if (arg.Connection != null && !arg.IsAdmin) return; arg.ReplyWith(DiagnosticStatus()); }
        [ConsoleCommand("convoyevent.inspect")]
        private void Inspect(ConsoleSystem.Arg arg)
        { if (arg.Connection != null && !arg.IsAdmin) return; arg.ReplyWith(DiagnosticStatus()); }
        private void OnPluginLoaded(Plugin p)
        {
            if (p?.Name != "PreventLooting" && p?.Name != "TruePVE" && p?.Name != "BetterLoot") return;
            NextTick(() => { harmony?.UnpatchAll(PatchId); patched = InstallPatches(); });
        }
        private void Unload()
        {
            if (ledger != null)
            {
                Finish("插件卸载");
                // Confirmed maintenance rule: clear registered NPC corpses and derived bags before their protection disappears.
                cleaning = true;
                foreach (var pair in ledger.Entities.Where(x => x.Value.Kind == "corpse").ToArray())
                {
                    var e = Entity(pair.Key);
                    if (e != null && !e.IsDestroyed && e.OwnerID == pair.Value.Token && e.PrefabName == pair.Value.Prefab)
                    {
                        if (e is StorageContainer storage) storage.inventory?.Clear();
                        if (e is ModularCar car) { car.Inventory.ModuleContainer.Clear(); car.Inventory.ChassisContainer.Clear(); }
                        if (e is LootableCorpse corpse) corpse.blockBagDrop = true;
                        if (e is DroppedItemContainer bag) bag.inventory?.Clear();
                        e.Kill();
                    }
                    ledger.Entities.Remove(pair.Key);
                }
                cleaning = false; Save();
            }
            pushes.Clear(); harmony?.UnpatchAll(PatchId); instance = null;
        }
    }
}
