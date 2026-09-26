using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("ArmoredTrainEvent", "Rust PVE", "0.1.0")]
    [Description("Independent surface railway encounter with fixed-team ownership and retained combat progress.")]
    public class ArmoredTrainEvent : RustPlugin
    {
        [PluginReference] private Plugin TruePVE, PreventLooting, BetterLoot;
        private const string PatchId = "rustpve.armoredtrain";
        private const string DataFile = "ArmoredTrainEvent/state";
        private static ArmoredTrainEvent instance;
        private Harmony harmony;
        private Settings settings;
        private Ledger ledger;
        private bool healthy, patched, cleaning, spawning;
        private double lastTick, lastMarker, lastSnapshot;
        private MapMarkerGenericRadius radiusMarker;
        private VendingMachineMapMarker nameMarker;
        private readonly Dictionary<ulong, BaseEntity> live = new Dictionary<ulong, BaseEntity>();
        private readonly Dictionary<BaseEntity, Claim> pending = new Dictionary<BaseEntity, Claim>();
        private static Claim corpseScope, npcDeathScope;
        private BaseEntity spawningEntity;
        private TrainCar spawnCouplingPartner;
        private readonly HashSet<ItemContainer> supplyContainers = new HashSet<ItemContainer>();
        private Session Current => ledger?.Current;
        private static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
        private enum Kind { Engine, Wagon, Npc, Turret, Crate, Corpse, Bag }
        private sealed class Settings
        {
            public bool AutomaticScheduling = false;
            public bool DeckLayoutValidated = false;
            public float SpeedMetresPerSecond = 6;
            public string EnginePrefab = "assets/content/vehicles/trains/locomotive/locomotive.entity.prefab";
            public string WagonPrefab = "assets/content/vehicles/trains/wagons/trainwagona.entity.prefab";
            public string ScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
            public string TurretPrefab = "assets/prefabs/npc/autoturret/autoturret_deployed.prefab";
            public string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
            // Actual wagon deck coordinates require staging inspection on the installed build.
            public Vector3[] ScientistLocalPositions = { new Vector3(-1,1.8f,-3), new Vector3(1,1.8f,0), new Vector3(-1,1.8f,3) };
            public Vector3 TurretLocalPosition = new Vector3(0,1.8f,4.5f);
            public Vector3 CrateLocalPosition = new Vector3(0,1.8f,-4.5f);
        }
        // BEGIN TRAIN PURE RULES
        private enum Phase { Forming, Patrol, Combat, Looting, Closed }
        private sealed class Session
        {
            public string Id = Guid.NewGuid().ToString("N");
            public Phase Phase = Phase.Forming;
            public List<ulong> Members = new List<ulong>();
            public List<ulong> Cars = new List<ulong>();
            public List<ulong> Enemies = new List<ulong>();
            public HashSet<ulong> Defeated = new HashSet<ulong>();
            public List<ulong> Crates = new List<ulong>();
            public HashSet<ulong> EmptyCrates = new HashSet<ulong>();
            public double PatrolSeconds, AbsentSince, LootUntil, BlockedSince;
            public float X, Y, Z;
        }
        private static class Rules
        {
            public static bool Claim(Session s, IEnumerable<ulong> members)
            {
                if (s == null || s.Phase != Phase.Patrol || s.PatrolSeconds >= 1800 || s.Enemies.Count != 8 || s.Enemies.All(s.Defeated.Contains)) return false;
                var copy = members.Where(x => x != 0).Distinct().ToList();
                if (copy.Count == 0) return false;
                s.Members = copy; s.Phase = Phase.Combat; s.AbsentSince = 0; return true;
            }
            public static bool ReturnToPatrol(Session s, double now, bool present)
            {
                if (s == null || s.Phase != Phase.Combat || s.Enemies.All(s.Defeated.Contains)) return false;
                if (present) { s.AbsentSince = 0; return false; }
                if (s.AbsentSince == 0) { s.AbsentSince = now; return false; }
                if (now - s.AbsentSince < 300) return false;
                s.Members.Clear(); s.AbsentSince = 0; s.Phase = Phase.Patrol; return true;
            }
            public static bool Win(Session s, double now)
            {
                if (s == null || s.Phase != Phase.Combat || s.Enemies.Count != 8 || s.Enemies.Distinct().Count() != 8 ||
                    !s.Enemies.All(x => s.Defeated.Contains(x)) || s.Crates.Count != 2 || s.Crates.Distinct().Count() != 2) return false;
                s.Phase = Phase.Looting; s.LootUntil = now + 1200; return true;
            }
            public static bool Transfer(bool sourceEvent, bool destinationEvent, bool same, bool corpseTransfer, bool serverCreation, bool authorizedPlayerDestination)
            {
                if (same || corpseTransfer) return true;
                if (destinationEvent) return !sourceEvent && serverCreation;
                return !sourceEvent || authorizedPlayerDestination;
            }
            // CompleteTrain's internal speed is inverted for a car whose coupling order is backwards.
            public static float CinematicTarget(float forwardSpeed, bool engineCoupledBackwards)
                => engineCoupledBackwards ? -Math.Abs(forwardSpeed) : Math.Abs(forwardSpeed);
            public static bool ExpectedCouplingOverlap(Phase phase, bool spawnScope, string eventId, string partnerEventId,
                ulong expectedPrevious, ulong actualPrevious, bool blockersOnlyPartner, float gap, float angle, bool playerNearby)
                => phase == Phase.Forming && spawnScope && !string.IsNullOrEmpty(eventId) && eventId == partnerEventId &&
                    expectedPrevious != 0 && expectedPrevious == actualPrevious && blockersOnlyPartner && gap*gap <= .5f && angle <= 25 && !playerNearby;
            public static bool SurfacePath(bool knownPathName, bool identityTransform, int vertexCount, bool allVerticesMatch)
                => knownPathName && identityTransform && vertexCount >= 2 && allVerticesMatch;
            public static double Announce(double now, double planned) => Math.Max(planned, now + 300);
            public static bool Identity(string save, string currentSave, string prefab, string actualPrefab, ulong token, ulong actualToken)
                => save == currentSave && token != 0 && token == actualToken && prefab == actualPrefab;
            public static bool Fighter(bool member, bool online, bool alive, bool sleeping, float distance)
                => member && online && alive && !sleeping && distance <= 150;
        }
        // END TRAIN PURE RULES
        private sealed class Claim
        {
            public ulong Id, Token;
            public string EventId, Prefab;
            public Kind Kind;
            public List<ulong> Members = new List<ulong>();
            public bool Dead, Filled, LootAttempted;
            public ulong Parent;
            public Vector3 Local;
        }
        private sealed class Ledger
        {
            public string Save;
            public string LastEndReason;
            public Session Current;
            public double NextSpawn;
            public bool Announced;
            public Dictionary<ulong, Claim> Entities = new Dictionary<ulong, Claim>();
        }
        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig(); settings = Config.ReadObject<Settings>() ?? new Settings();
            if (settings.SpeedMetresPerSecond <= 0 || settings.SpeedMetresPerSecond > 8 || settings.ScientistLocalPositions?.Length != 3)
                throw new Exception("Invalid train configuration");
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private void Init() { instance = this; }
        private string SaveIdentity() => SaveRestore.SaveCreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + ":" + World.Seed + ":" + World.Size;
        private void OnServerInitialized()
        {
            try
            {
                ledger = Interface.Oxide.DataFileSystem.ReadObject<Ledger>(DataFile) ?? new Ledger();
                if (SaveRestore.SaveCreatedTime == default(DateTime)) throw new Exception("World identity unavailable");
                if (ledger.Save != SaveIdentity()) ledger = new Ledger { Save = SaveIdentity() };
                healthy = true;
                foreach (var c in ledger.Entities.Values)
                {
                    var e = BaseNetworkable.serverEntities.Find(new NetworkableId(c.Id)) as BaseEntity;
                    if (e != null && Rules.Identity(ledger.Save, SaveIdentity(), c.Prefab, e.PrefabName, c.Token, e.OwnerID)) live[c.Id] = e;
                }
                patched = InstallPatches();
                if (Current != null && Current.Phase != Phase.Closed)
                {
                    if (!Ready() || Current.Phase == Phase.Forming || !ValidateEntities()) Finish("恢复校验失败，活动安全结束");
                    else { StopTrain(); UpdateDefences(); UnlockCrates(); UpdateMarkers(); }
                }
                if (Current?.Phase == Phase.Closed) CleanupOwned(Current.Id);
                if (ledger.NextSpawn == 0) Schedule();
                Save(); lastTick = Now; timer.Every(1, Tick);
            }
            catch (Exception ex) { healthy = false; PrintError("Fail closed: " + ex); }
        }
        private bool Ready() => healthy && patched && TruePVE != null && PreventLooting != null && BetterLoot != null &&
            AccessTools.Field(BetterLoot.GetType(), "Initialized")?.GetValue(null) is bool initialized && initialized;
        private bool Save()
        {
            try { Interface.Oxide.DataFileSystem.WriteObject(DataFile, ledger); return true; }
            catch (Exception ex) { healthy = false; StopTrain(); PrintError("State write failed: " + ex.Message); return false; }
        }
        private void Schedule() { ledger.NextSpawn = Now + UnityEngine.Random.Range(3600f, 5400f); ledger.Announced = false; }
        [ConsoleCommand("armoredtrain.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            arg.ReplyWith($"Ready={Ready()} Auto={settings.AutomaticScheduling} Phase={Current?.Phase.ToString() ?? "none"} Remaining={Current?.Enemies.Count(x => !Current.Defeated.Contains(x)) ?? 0} Next={ledger?.NextSpawn} LastEnd={ledger?.LastEndReason}");
        }
        [ConsoleCommand("armoredtrain.inspect")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (Current == null) { arg.ReplyWith("No event."); return; }
            var player = arg.Player(); var lines = new List<string>();
            foreach (var id in Current.Cars)
            {
                var car = Entity(id) as TrainCar; if (car == null) continue;
                lines.Add(car.PrefabName + " world=" + car.transform.position + " speed=" + car.GetTrackSpeed() +
                    " couplingBackwards=" + car.IsCoupledBackwards() + " forward=" + car.transform.forward +
                    (player == null ? "" : " your-local-position=" + car.transform.InverseTransformPoint(player.transform.position)));
            }
            arg.ReplyWith(string.Join("\n",lines));
        }
        [ConsoleCommand("armoredtrain.start")]
        private void StartCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            if (!Ready() || Current != null && Current.Phase != Phase.Closed) { arg.ReplyWith("Protection unavailable or event already active."); return; }
            bool staging = arg.Args != null && arg.Args.Length == 1 && arg.Args[0] == "staging";
            if (!settings.DeckLayoutValidated && !staging) { arg.ReplyWith("Deck layout not validated. On an isolated staging server only, use armoredtrain.start staging to inspect and validate boarding, six NPC positions and two turret arcs."); return; }
            StartEvent(); arg.ReplyWith("Train spawn attempted; inspect status. This is a real event with normal loot; use staging for testing.");
        }
        [ConsoleCommand("armoredtrain.stop")]
        private void StopCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            Finish("管理员结束装甲列车活动");
        }
        private BaseEntity Entity(ulong id) => live.TryGetValue(id, out var e) && e != null && !e.IsDestroyed ? e : null;
        private Claim Find(BaseEntity e)
        {
            if (e == null) return null;
            if (pending.TryGetValue(e, out var p)) return p;
            if (e.net == null || ledger == null || !ledger.Entities.TryGetValue(e.net.ID.Value, out var c)) return null;
            return e.OwnerID == c.Token && e.PrefabName == c.Prefab ? c : null;
        }
        private Claim Source(BaseEntity e)
        {
            for (int n = 0; e != null && n < 6; n++, e = e.GetParentEntity()) { var c = Find(e); if (c != null) return c; }
            return null;
        }
        private Claim Prepare(BaseEntity e, Kind kind)
        {
            var c = new Claim { Kind = kind, EventId = Current.Id, Prefab = e.PrefabName, Token = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | (1UL << 63) };
            e.OwnerID = c.Token; e.enableSaving = true; pending[e] = c; return c;
        }
        private void Attach(BaseEntity e, Claim c)
        {
            if (e.net == null || e.IsDestroyed) throw new Exception("Entity spawn incomplete");
            e.OwnerID = c.Token; c.Id = e.net.ID.Value; ledger.Entities[c.Id] = c; live[c.Id] = e; pending.Remove(e);
            if (!Save()) throw new Exception("Cannot persist entity");
        }
        private BaseEntity Spawn(string prefab, Vector3 position, Quaternion rotation, Kind kind, TrainCar parent = null, Vector3 local = default(Vector3))
        {
            var e = GameManager.server.CreateEntity(prefab, position, rotation);
            if (e == null) throw new Exception("Unavailable prefab: " + prefab);
            if (e is TrainCarUnloadable) { e.Kill(); throw new Exception("Unloadable cargo wagons are not supported: unexpected native resources"); }
            var c = Prepare(e, kind);
            try
            {
                if (e is HackableLockedCrate crate) { crate.shouldDecay = false; crate.shouldParent = false; }
                if (e is LootContainer lc) { lc.minSecondsBetweenRefresh = 0; lc.maxSecondsBetweenRefresh = 0; }
                var oldSpawning = spawningEntity; spawningEntity = e;
                try { e.Spawn(); } finally { spawningEntity = oldSpawning; }
                if (c.Id == 0) Attach(e, c);
                if (e is TrainCar debugCar && Current?.Phase == Phase.Forming)
                    Puts("Formation spawned " + kind + " pos=" + debugCar.transform.position + " frontWheel=" + debugCar.FrontWheelSplineDist +
                        " frontToFrontCoupling=" + debugCar.DistFrontWheelToFrontCoupling + " frontToRearCoupling=" + debugCar.DistFrontWheelToBackCoupling +
                        " pendingNativeKill=" + debugCar.IsInvoking(debugCar.KillMessage));
                if (parent != null) { e.SetParent(parent, true, true); e.transform.localPosition = local; c.Parent = parent.net.ID.Value; c.Local = local; e.SendNetworkUpdateImmediate(); }
                if (e is LootContainer loot) loot.CancelInvoke(loot.SpawnLoot);
                if (e is HackableLockedCrate h) { if (h.inventory == null || h.inventory.itemList.Count == 0) throw new Exception("Crate initial loot empty; refusing reward refill"); c.Filled = true; LockCrate(h, false); }
                Save(); return e;
            }
            catch { pending.Remove(e); if (e != null && !e.IsDestroyed) e.Kill(); throw; }
        }
        private void OnEntitySpawned(BaseNetworkable n)
        {
            var e = n as BaseEntity; if (e == null) return;
            if (pending.TryGetValue(e, out var c)) { Attach(e, c); return; }
            if (corpseScope != null && e is DroppedItemContainer)
            {
                var copy = Prepare(e, Kind.Bag); copy.EventId = corpseScope.EventId; copy.Members = corpseScope.Members.ToList(); Attach(e, copy);
            }
        }
        private sealed class RailStart { public Vector3 Position, Tangent; }
        private HashSet<TrainTrackSpline> SurfaceTracks()
        {
            // GenerateRailMeshes builds these world-space paths, raising every point by exactly .41m.
            // aboveGroundSpawn only marks hierarchy-2 sidings; it is not a surface/underground classifier.
            // CollateTrainTracks can split a path into components on the same GameObject with subsets of these points.
            var paths = new Dictionary<string,HashSet<Vector3>>();
            var rails = TerrainMeta.Path == null ? null : AccessTools.Field(typeof(TerrainPath),"Rails")?.GetValue(TerrainMeta.Path) as List<PathList>;
            if (rails != null) foreach (var rail in rails)
            {
                if (!paths.TryGetValue(rail.Name,out var points)) paths[rail.Name] = points = new HashSet<Vector3>();
                foreach (var point in rail.Path.Points) points.Add(point + Vector3.up*.41f);
            }
            var result = new HashSet<TrainTrackSpline>();
            foreach (var spline in UnityEngine.Object.FindObjectsOfType<TrainTrackSpline>())
            {
                bool known = paths.TryGetValue(spline.gameObject.name,out var points);
                bool identityTransform = spline.transform.position.sqrMagnitude <= .0001f && spline.transform.rotation == Quaternion.identity;
                bool geometry = known && spline.points != null && spline.points.All(points.Contains);
                if (Rules.SurfacePath(known,identityTransform,spline.points?.Length ?? 0,geometry)) result.Add(spline);
            }
            return result;
        }
        private bool TryRailStart(TrainTrackSpline seed, HashSet<TrainTrackSpline> surfaceTracks, TrainCar[] obstacles, out RailStart start, out string reason)
        {
            start = null; reason = "not-surface";
            if (seed == null || !surfaceTracks.Contains(seed) || seed.GetLength() <= 1) return false;
            float along = seed.GetLength()*.5f;
            Vector3 tangent; var pos = seed.GetPositionAndTangent(along,Vector3.forward,out tangent);
            // Segment size is an implementation detail. Rust traverses its connected spline graph for this corridor.
            // Require every traversed segment to match the generated surface-path geometry; never infer safety from world Y alone.
            for (int direction = 0; direction < 2; direction++)
            {
                var forward = direction == 0 ? tangent : -tangent;
                bool surface = true, occupied = false, reached = true, nearPlayer = false;
                for (int offset = -60; offset <= 30; offset += 5)
                {
                    var point = seed.MoveAlongSpline(along,forward,offset,default(TrainTrackSpline.TrackRequest),
                        (result,request,part,length) => { surface &= surfaceTracks.Contains(part); return result; });
                    if (point.spline == null || point.atEndOfLine || point.totalDistMoved + .1f < Math.Abs(offset)) { reached = false; break; }
                    var world = point.spline.GetPosition(point.distAlongSpline);
                    occupied |= obstacles.Any(car => car != null && !car.IsDestroyed && Vector3.Distance(car.transform.position,world) < 25);
                    if (BasePlayer.activePlayerList.Any(p => !p.IsNpc && Vector3.Distance(p.transform.position,world) < 100)) nearPlayer = true;
                    if (!surface || occupied || nearPlayer) break;
                }
                reason = !surface ? "non-surface-connection" : occupied ? "occupied-track" : !reached ? "short-connected-route" : nearPlayer ? "player-within-100m" : "clear";
                if (reason != "clear") continue;
                start = new RailStart { Position = pos + Vector3.up*.5f, Tangent = forward }; return true;
            }
            return false;
        }
        [ConsoleCommand("armoredtrain.tracks")]
        private void TrackDiagnostics(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            var all = UnityEngine.Object.FindObjectsOfType<TrainTrackSpline>();
            var confirmed = SurfaceTracks();
            var obstacles = UnityEngine.Object.FindObjectsOfType<TrainCar>();
            var surface = confirmed.ToArray();
            var lengths = surface.Select(s => s.GetLength()).ToArray();
            var summary = "Rail splines=" + all.Length + "; spawn-flag=" + all.Count(s => s.aboveGroundSpawn) + "; surface-path-confirmed=" + surface.Length + "; single-segment-over-80m=" + lengths.Count(x => x>80) +
                (lengths.Length == 0 ? "" : "; surface-length-min/max=" + lengths.Min().ToString("0.0") + "/" + lengths.Max().ToString("0.0"));
            var counts = new Dictionary<string,int>();
            foreach (var candidate in surface.Take(128))
            {
                TryRailStart(candidate,confirmed,obstacles,out var unused,out var reason);
                counts[reason] = counts.TryGetValue(reason,out var count) ? count+1 : 1;
            }
            arg.ReplyWith(summary + "\nConnected corridor diagnostics (up to128 seed splines, both directions, rear60m/front30m): " + string.Join(", ",counts.Select(x => x.Key+"="+x.Value)));
        }
        private void StartEvent()
        {
            if (!Ready() || Current != null && Current.Phase != Phase.Closed) return;
            spawning = true;
            try
            {
                var surfaceTracks = SurfaceTracks();
                var obstacles = UnityEngine.Object.FindObjectsOfType<TrainCar>();
                var candidates = surfaceTracks.Where(s => s.GetLength() > 1).OrderBy(s => UnityEngine.Random.value).Take(128).ToArray();
                RailStart rail = null;
                var rejected = new Dictionary<string,int>();
                foreach (var candidate in candidates)
                {
                    if (TryRailStart(candidate, surfaceTracks, obstacles, out rail, out var reason)) break;
                    rejected[reason] = rejected.TryGetValue(reason,out var count) ? count+1 : 1;
                }
                if (rail == null) throw new Exception("No clear connected surface corridor among " + candidates.Length + " sampled spawn splines: " + string.Join(", ",rejected.Select(x => x.Key+"="+x.Value)) + ". Use armoredtrain.tracks for diagnostics.");
                ledger.Current = new Session(); if (!Save()) throw new Exception("Cannot begin event journal");
                var pos = rail.Position; var tangent = rail.Tangent;
                var engine = Spawn(settings.EnginePrefab, pos, Quaternion.LookRotation(tangent), Kind.Engine) as TrainEngine;
                if (engine == null || engine.FrontTrackSection == null) throw new Exception("Engine failed track placement");
                Current.Cars.Add(engine.net.ID.Value);
                TrainCar previous = engine;
                for (int i = 0; i < 2; i++)
                {
                    var prefab = GameManager.server.FindPrefab(settings.WagonPrefab)?.GetComponent<TrainCar>();
                    var offsetField = AccessTools.Field(typeof(TrainCar),"frontBogieLocalOffset");
                    if (prefab == null || offsetField == null || !(offsetField.GetValue(prefab) is Vector3 frontOffset))
                        throw new Exception("Wagon wheel/coupling geometry unavailable");
                    // TrainCar.Spawn checks SpaceIsClear before returning. Place the body correctly BEFORE Spawn;
                    // moving an overlapping car afterwards does not cancel Rust's queued native KillMessage.
                    float wheelSeparation = previous.DistFrontWheelToBackCoupling + prefab.DistFrontWheelToFrontCoupling + .25f;
                    var back = previous.FrontTrackSection.MoveAlongSpline(previous.FrontWheelSplineDist, previous.transform.forward, -wheelSeparation);
                    if (back.atEndOfLine || back.spline == null || !surfaceTracks.Contains(back.spline)) throw new Exception("Wagon placement left validated surface railway");
                    Vector3 wagonTangent;
                    var wheelPos = back.spline.GetPositionAndTangent(back.distAlongSpline,previous.transform.forward,out wagonTangent);
                    var wagonRotation = Quaternion.LookRotation(wagonTangent);
                    var wagonPos = wheelPos - wagonRotation * frontOffset;
                    TrainCar wagon;
                    spawnCouplingPartner = previous;
                    try { wagon = Spawn(settings.WagonPrefab,wagonPos,wagonRotation,Kind.Wagon) as TrainCar; }
                    finally { spawnCouplingPartner = null; }
                    if (wagon == null || wagon.FrontTrackSection == null) throw new Exception("Wagon failed track placement");
                    Current.Cars.Add(wagon.net.ID.Value);
                    Puts("Formation wagon geometry: frontOffset=" + frontOffset + "; requestedWheelSeparation=" + wheelSeparation +
                        "; actualCouplingGap=" + Vector3.Distance(previous.rearCoupling.position,wagon.frontCoupling.position) +
                        "; headingDifference=" + Vector3.Angle(previous.transform.forward,wagon.transform.forward));
                    previous = wagon;
                }
                StopTrain(); Save();
                string id = Current.Id;
                timer.Once(2, () => { if (Current?.Id != id || Current.Phase != Phase.Forming) return; try { FormTrain(); } catch (Exception ex) { PrintError(ex.ToString()); Finish("编组或守军创建失败，活动取消"); } });
            }
            catch (Exception ex) { PrintError(ex.ToString()); Finish("装甲列车无法生成，本轮取消"); }
            finally { spawning = false; }
        }
        private void FormTrain()
        {
            for (int i = 1; i < Current.Cars.Count; i++)
            {
                var a = Entity(Current.Cars[i-1]) as TrainCar; var b = Entity(Current.Cars[i]) as TrainCar;
                if (a == null || b == null || (!a.coupling.IsCoupledTo(b) && !a.coupling.TryCouple(b, TriggerTrainCollisions.Location.Rear))) throw new Exception("Native coupling rejected");
            }
            foreach (var id in Current.Cars.Skip(1))
            {
                var wagon = (TrainCar)Entity(id);
                foreach (var local in settings.ScientistLocalPositions)
                {
                    var npc = Spawn(settings.ScientistPrefab, wagon.transform.TransformPoint(local), wagon.transform.rotation, Kind.Npc, wagon, local) as ScientistNPC;
                    if (npc == null) throw new Exception("Invalid scientist prefab");
                    npc.startHealth = 150; npc.InitializeHealth(150,150); npc.inventory.containerBelt.Clear();
                    var gun = Supply(npc.inventory.containerBelt,"rifle.ak",1); if (gun == null) throw new Exception("NPC weapon failed");
                    npc.UpdateActiveItem(gun.uid); npc.EquipWeapon(); Current.Enemies.Add(npc.net.ID.Value);
                    if (npc.Brain?.Navigator?.Agent != null) npc.Brain.Navigator.Agent.enabled = false;
                }
                var turret = Spawn(settings.TurretPrefab, wagon.transform.TransformPoint(settings.TurretLocalPosition), wagon.transform.rotation, Kind.Turret, wagon, settings.TurretLocalPosition) as AutoTurret;
                if (turret == null) throw new Exception("Invalid turret prefab");
                turret.InitializeHealth(1000,1000); turret.inventory.Clear();
                if (Supply(turret.inventory,"rifle.ak",1) == null) throw new Exception("Turret AK insertion failed");
                // Native inventory callback defers attachment .5 seconds. Ammunition requires an attached weapon now.
                turret.UpdateAttachedWeapon();
                if (turret.GetAttachedWeapon() == null) throw new Exception("Turret AK entity attachment failed");
                if (Supply(turret.inventory,"ammo.rifle",128) == null) throw new Exception("Turret ammunition insertion failed after attachment");
                turret.EnsureReloaded(); turret.SetIsOnline(false); Current.Enemies.Add(turret.net.ID.Value);
                var box = Spawn(settings.CratePrefab, wagon.transform.TransformPoint(settings.CrateLocalPosition), wagon.transform.rotation, Kind.Crate, wagon, settings.CrateLocalPosition) as HackableLockedCrate;
                if (box == null) throw new Exception("Invalid crate prefab"); Current.Crates.Add(box.net.ID.Value);
            }
            if (!ValidateEntities()) throw new Exception("Incomplete train");
            Current.Phase = Phase.Patrol; Save(); UpdateMarkers(); PrintToChat("装甲列车已开始地表巡逻：100米内亲自命中可认领。清除6名守军及2座炮塔后开放2箱。");
        }
        private bool ValidateEntities()
        {
            if (Current.Cars.Count != 3 || Current.Enemies.Count != 8 || Current.Crates.Count != 2) return false;
            if (Current.Cars.Any(id => !(Entity(id) is TrainCar)) || Current.Crates.Any(id => !Current.EmptyCrates.Contains(id) && !(Entity(id) is HackableLockedCrate))) return false;
            if (Current.Enemies.Any(id => !Current.Defeated.Contains(id) && Entity(id) == null)) return false;
            var head = Entity(Current.Cars[0]) as TrainCar;
            return head?.completeTrain != null && head.completeTrain.NumTrainCars == 3 && Current.Cars.Skip(1).All(id => ((TrainCar)Entity(id)).completeTrain == head.completeTrain);
        }
        private Vector3 Center => Current == null ? Vector3.zero : new Vector3(Current.X, Current.Y, Current.Z);
        private Vector3 TrainCenter() => Current.Cars.Select(Entity).Where(e => e != null).Select(e => e.transform.position).Aggregate(Vector3.zero, (a,b) => a+b) / Current.Cars.Count;
        private bool Fighter(BasePlayer p) => p != null && !p.IsNpc && Current != null && Rules.Fighter(Current.Members.Contains(p.userID), p.IsConnected, !p.IsDead(), p.IsSleeping(), Vector3.Distance(p.transform.position, Center));
        private bool ClaimAttack(BasePlayer p, BaseEntity target, HitInfo hit)
        {
            if (Current?.Phase == Phase.Patrol && Current.PatrolSeconds + Math.Max(0,Now-lastTick) >= 1800) return false;
            if (!Ready() || p == null || p.IsNpc || p.IsDead() || !p.IsConnected || p.IsSleeping() || hit.Initiator != p || hit.damageTypes.Total() <= 0 || Vector3.Distance(p.transform.position, target.transform.position) > 100) return false;
            var team = p.currentTeam == 0 ? null : RelationshipManager.ServerInstance.FindTeam(p.currentTeam);
            if (!Rules.Claim(Current, team == null ? new ulong[] { p.userID } : team.members.Concat(new ulong[] { p.userID }))) return false;
            Current.PatrolSeconds += Math.Max(0,Now-lastTick); lastTick = Now;
            StopTrain(); var center = TrainCenter(); Current.X = center.x; Current.Y = center.y; Current.Z = center.z;
            foreach (var c in ledger.Entities.Values.Where(c => c.EventId == Current.Id && c.Kind != Kind.Corpse && c.Kind != Kind.Bag && !c.Dead)) c.Members = Current.Members.ToList();
            if (!Save()) { Finish("归属保存失败，活动结束"); return false; }
            UpdateDefences(); UpdateMarkers(); PrintToChat("装甲列车已被队伍认领；其他玩家可围观。离场5分钟后将保留战斗进度重新巡逻。"); return true;
        }
        private void StopTrain()
        {
            if (Current == null) return;
            foreach (var id in Current.Cars) if (Entity(id) is TrainCar c && c.completeTrain != null) { c.completeTrain.SetTrackSpeedCinematic(0,1000000); c.completeTrain.CinematicBrake(1000000); }
        }
        private void Tick()
        {
            double now = Now, elapsed = Math.Max(0, now-lastTick); lastTick = now;
            if (!healthy) { StopTrain(); return; }
            try
            {
                if (Current == null || Current.Phase == Phase.Closed)
                {
                    if (!settings.AutomaticScheduling || !settings.DeckLayoutValidated || !Ready()) return;
                    if (!ledger.Announced && now >= ledger.NextSpawn-300) { ledger.NextSpawn = Rules.Announce(now,ledger.NextSpawn); ledger.Announced = true; Save(); PrintToChat("装甲列车将在5分钟后开始巡逻。"); }
                    if (now >= ledger.NextSpawn) StartEvent(); return;
                }
                if (!Ready()) { Finish("保护依赖不可用，列车活动结束"); return; }
                if (Current.Phase == Phase.Forming) return;
                if (now-lastMarker >= 5) UpdateMarkers();
                if (!ValidateEntities()) { Finish("列车实体或编组丢失，活动结束"); return; }
                foreach (var id in Current.Enemies.Where(id => !Current.Defeated.Contains(id)))
                {
                    if (Entity(id) is ScientistNPC npc)
                    {
                        var c = Find(npc); if (npc.Brain?.Navigator?.Agent != null) npc.Brain.Navigator.Agent.enabled = false;
                        npc.transform.localPosition = c.Local; npc.SendNetworkUpdate();
                    }
                    if (Entity(id) is AutoTurret t && Current.Phase == Phase.Combat && t.GetTotalAmmo() < 30)
                        Supply(t.inventory,"ammo.rifle",128);
                }
                if (Current.Phase == Phase.Patrol)
                {
                    Current.PatrolSeconds += elapsed;
                    if (Current.PatrolSeconds >= 1800) { Finish("列车无人认领巡逻累计30分钟，撤离"); return; }
                    var engine = (TrainCar)Entity(Current.Cars[0]);
                    bool hazard = engine.FrontTrackSection.HasValidHazardWithin(engine, engine.FrontWheelSplineDist, 0, 60, TrainTrackSpline.TrackSelection.Default, Math.Max(1, engine.GetTrackSpeed()), engine.RearTrackSection, null);
                    hazard |= BasePlayer.activePlayerList.Any(p => !p.IsNpc && Vector3.Distance(p.transform.position, engine.GetFrontOfTrainPos()) < 15 && Vector3.Dot(p.transform.position-engine.transform.position,engine.transform.forward) > 0);
                    if (hazard || engine.FrontAtEndOfLine)
                    {
                        StopTrain(); if (Current.BlockedSince == 0) Current.BlockedSince = now;
                        if (now-Current.BlockedSince >= 60) { Finish("前方阻塞，列车安全撤离"); return; }
                    }
                    else
                    {
                        Current.BlockedSince = 0;
                        // Collision/end-of-line/player checks above all use the locomotive's FRONT.
                        // Re-evaluate coupling orientation every tick (also after restore), so motion uses that same end.
                        if (engine.GetTrackSpeed() < -.05f) StopTrain();
                        else engine.completeTrain.SetTrackSpeedCinematic(Rules.CinematicTarget(settings.SpeedMetresPerSecond,engine.IsCoupledBackwards()),100000);
                    }
                }
                else if (Current.Phase == Phase.Combat)
                {
                    StopTrain();
                    if (Rules.ReturnToPatrol(Current, now, BasePlayer.activePlayerList.Any(Fighter)))
                    {
                        foreach (var c in ledger.Entities.Values.Where(c => c.EventId == Current.Id && c.Kind != Kind.Corpse && c.Kind != Kind.Bag && !c.Dead)) c.Members.Clear();
                        Save(); UpdateDefences(); UpdateMarkers(); PrintToChat("装甲列车解除归属并重新巡逻，剩余守军与炮塔不重生、不回血。");
                    }
                }
                else if (Current.Phase == Phase.Looting && now >= Current.LootUntil) { Finish("装甲列车20分钟搜刮结束"); return; }
                if (now-lastSnapshot >= 5) { Save(); lastSnapshot = now; }
            }
            catch (Exception ex) { PrintError(ex.ToString()); Finish("列车控制异常，活动安全结束"); }
        }
        private void UpdateDefences()
        {
            if (Current == null) return;
            foreach (var id in Current.Enemies) if (Entity(id) is AutoTurret t) { t.SetTarget(null); t.SetIsOnline(Current.Phase == Phase.Combat); }
        }
        private void LockCrate(HackableLockedCrate c, bool open)
        {
            c.CancelInvoke(c.HackProgress); c.CancelInvoke(c.SpawnLoot); c.shouldDecay = false;
            using (var flags = c.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            { flags.Set(BaseEntity.Flags.Reserved1,false); flags.Set(BaseEntity.Flags.Reserved3,open); flags.Set(BaseEntity.Flags.Locked,false); }
            c.isLootable = open; c.SendNetworkUpdate();
            var f = AccessTools.Field(typeof(HackableLockedCrate), "mapMarkerInstance");
            var marker = f?.GetValue(c) as BaseEntity; if (marker != null && !marker.IsDestroyed) marker.Kill(); f?.SetValue(c,null);
        }
        private void UnlockCrates() { if (Current != null) foreach (var id in Current.Crates) if (Entity(id) is HackableLockedCrate c) LockCrate(c, Current.Phase == Phase.Looting); }
        private void OnEntityDeath(BaseCombatEntity entity, HitInfo hit)
        {
            var c = Find(entity); if (c == null || c.Dead || cleaning || (c.Kind != Kind.Npc && c.Kind != Kind.Turret)) return;
            if (Current?.Id != c.EventId || Current.Phase != Phase.Combat || !Fighter(hit?.InitiatorPlayer)) { Finish("守军异常死亡，活动取消"); return; }
            c.Dead = true; c.Members = Current.Members.ToList(); Current.Defeated.Add(c.Id);
            if (entity is AutoTurret turret) turret.inventory.Clear();
            if (!Save()) { Finish("战斗进度保存失败"); return; }
            if (Rules.Win(Current,Now))
            {
                if (!Save()) { Finish("胜利保存失败"); return; }
                StopTrain(); UnlockCrates(); UpdateMarkers(); PrintToChat("装甲列车守军已清除！归属队伍可立即搜刮2箱，20分钟后撤离。");
            }
        }
        private void OnEntityKill(BaseNetworkable n)
        {
            var e = n as BaseEntity; var c = Find(e); if (c == null || cleaning) return;
            if (c.Kind == Kind.Crate && Current?.Id == c.EventId && Current.Phase == Phase.Looting && e is StorageContainer box && box.inventory != null && box.inventory.itemList.Count == 0)
            { Current.EmptyCrates.Add(c.Id); c.Dead = true; Save(); return; }
            if (c.Kind == Kind.Corpse || c.Kind == Kind.Bag) { NextTick(() => { live.Remove(c.Id); ledger.Entities.Remove(c.Id); Save(); }); return; }
            if (!c.Dead && !spawning && Current?.Id == c.EventId && Current.Phase != Phase.Closed)
            {
                string eventId = c.EventId;
                string reason = "必需实体被移除，活动取消: " + c.Kind + " " + c.Prefab + " phase=" + Current.Phase;
                Puts(reason);
                NextTick(() => { if (Current?.Id == eventId && Current.Phase != Phase.Closed) Finish(reason); });
            }
        }
        private object OnCorpsePopulate(NPCPlayer npc, NPCPlayerCorpse corpse)
        {
            var c = Find(npc); if (c?.Kind != Kind.Npc || corpse == null) return null;
            var copy = Prepare(corpse,Kind.Corpse); copy.EventId = c.EventId; copy.Members = c.Members.ToList();
            if (corpse.net != null) Attach(corpse,copy); return null;
        }
        private bool? DamageDecision(BaseEntity victim, HitInfo hit)
        {
            if (victim == null || hit == null) return null;
            var target = Source(victim);
            if (target != null)
            {
                if (Current?.Id == target.EventId && Current.Phase == Phase.Patrol && (target.Kind == Kind.Engine || target.Kind == Kind.Wagon || target.Kind == Kind.Npc || target.Kind == Kind.Turret)) ClaimAttack(hit.InitiatorPlayer,victim,hit);
                if (target.Kind == Kind.Npc || target.Kind == Kind.Turret) return Ready() && Current?.Id == target.EventId && Current.Phase == Phase.Combat && !target.Dead && Fighter(hit.InitiatorPlayer) && hit.Initiator == hit.InitiatorPlayer;
                return false;
            }
            var source = Source(hit.Initiator) ?? Source(hit.WeaponPrefab) ?? Source(hit.Weapon);
            if (source == null) return null;
            if (!Ready() || Current?.Id != source.EventId || Current.Phase != Phase.Combat || (source.Kind != Kind.Npc && source.Kind != Kind.Turret)) return false;
            if (victim is BasePlayer player) return Fighter(player);
            return victim is BaseVehicle && victim.OwnerID != 0 && Current.Members.Contains(victim.OwnerID) && Vector3.Distance(victim.transform.position,Center) <= 150;
        }
        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit) => DamageDecision(victim,hit);
        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (DamageDecision(victim,hit) != false) return null;
            hit.damageTypes.Clear(); hit.DidHit = false; hit.DoHitEffects = false; return true;
        }
        private object OnNpcTarget(BaseEntity npc, BaseEntity target) => Find(npc)?.Kind == Kind.Npc && (Current?.Phase != Phase.Combat || !Fighter(target as BasePlayer)) ? (object)true : null;
        private object CanEntityBeTargeted(BaseEntity target, BaseEntity attacker) => Find(attacker)?.Kind == Kind.Turret ? (object)(Current?.Phase == Phase.Combat && Fighter(target as BasePlayer)) : null;
        private object OnTurretTarget(AutoTurret turret, BaseCombatEntity target) => Find(turret)?.Kind == Kind.Turret && (Current?.Phase != Phase.Combat || !Fighter(target as BasePlayer)) ? (object)false : null;
        private object CanMountEntity(BasePlayer player, BaseMountable mount) => Source(mount) != null ? (object)false : null;
        private object CanPickupEntity(BasePlayer player, BaseEntity entity) => Source(entity) != null ? (object)false : null;
        private object OnTurretAuthorize(AutoTurret turret, BasePlayer player) => Find(turret) != null ? (object)false : null;
        private object OnTurretClearList(AutoTurret turret, BasePlayer player) => Find(turret) != null ? (object)false : null;
        private object CanHackCrate(BasePlayer player, HackableLockedCrate crate) => Find(crate) != null ? (object)false : null;
        private object LootDecision(BasePlayer p, BaseEntity e)
        {
            var c = Source(e); if (c == null) return null;
            if (!healthy || !patched || p == null || !c.Members.Contains(p.userID)) return false;
            if (c.Kind == Kind.Corpse || c.Kind == Kind.Bag) return null;
            return c.Kind == Kind.Crate && Current?.Id == c.EventId && Current.Phase == Phase.Looting && Now < Current.LootUntil ? null : (object)false;
        }
        private object CanLootEntity(BasePlayer p, StorageContainer e) => LootDecision(p,e);
        private object CanLootEntity(BasePlayer p, LootableCorpse e) => LootDecision(p,e);
        private object CanLootEntity(BasePlayer p, DroppedItemContainer e) => LootDecision(p,e);
        private object ShouldBLPopulate_Container(ulong id) => ledger != null && ledger.Entities.TryGetValue(id,out var c) && c.Kind == Kind.Crate && c.Filled ? (object)false : null;
        private BaseEntity ContainerEntity(ItemContainer c)
        {
            if (c == null) return null;
            if (c.entityOwner != null) return c.entityOwner;
            if (c.playerOwner != null) return c.playerOwner;
            return live.Values.FirstOrDefault(e => e is LootableCorpse corpse && corpse.containers != null && corpse.containers.Any(x => ReferenceEquals(x,c)));
        }
        private bool CanTransfer(Item item, ItemContainer dest, BasePlayer sourcePlayer)
        {
            var e = ContainerEntity(item?.parent); var c = Source(e);
            var destination = ContainerEntity(dest); var d = Source(destination);
            bool same = item != null && ReferenceEquals(item.parent,dest);
            bool corpseTransfer = c != null && corpseScope == c && d?.Kind == Kind.Bag && d.EventId == c.EventId && d.Members.SequenceEqual(c.Members);
            bool serverCreation = sourcePlayer == null && (supplyContainers.Contains(dest) || destination != null && ReferenceEquals(destination,spawningEntity) ||
                d?.Kind == Kind.Corpse && npcDeathScope != null && d.EventId == npcDeathScope.EventId ||
                d?.Kind == Kind.Bag && corpseScope != null && d.EventId == corpseScope.EventId);
            if (d != null && sourcePlayer != null) return false;
            return Rules.Transfer(c != null, d != null, same, corpseTransfer, serverCreation,
                dest?.playerOwner != null && LootDecision(dest.playerOwner,e) == null);
        }
        private Item Supply(ItemContainer container, string name, int count)
        {
            var item = ItemManager.CreateByName(name,count); if (item == null) return null;
            supplyContainers.Add(container);
            try { if (item.MoveToContainer(container)) return item; item.Remove(); return null; }
            finally { supplyContainers.Remove(container); }
        }
        private bool InstallPatches()
        {
            try
            {
                if (PreventLooting == null) throw new Exception("PreventLooting missing");
                harmony = new Harmony(PatchId);
                Patch(AccessTools.Method(PreventLooting.GetType(),"xCanLootEntity",new[] {typeof(BasePlayer),typeof(BaseEntity)}),nameof(PreventLootPrefix));
                Patch(AccessTools.Method(PreventLooting.GetType(),"CanLootEntity",new[] {typeof(BasePlayer),typeof(LootableCorpse)}),nameof(PreventLootPrefix));
                Patch(typeof(Item).GetMethods().Single(x => x.Name == "MoveToContainer"),nameof(MovePrefix));
                Patch(AccessTools.Method(typeof(LootContainer),"SpawnLoot",Type.EmptyTypes),nameof(LootPrefix));
                Patch(AccessTools.Method(typeof(LootableCorpse),"DropItems",Type.EmptyTypes),nameof(CorpsePrefix),nameof(CorpseFinalizer));
                Patch(AccessTools.Method(typeof(NPCPlayer),"CreateCorpse"),nameof(NpcCorpsePrefix),nameof(NpcCorpseFinalizer));
                Patch(AccessTools.Method(typeof(TrainCar),"RPC_WantsUncouple"),nameof(TrainRpcPrefix));
                var clear = AccessTools.Method(typeof(TrainCar),"SpaceIsClear",Type.EmptyTypes);
                if (clear == null) throw new MissingMethodException("TrainCar.SpaceIsClear");
                harmony.Patch(clear,postfix: new HarmonyMethod(typeof(ArmoredTrainEvent),nameof(SpawnClearPostfix)));
                Patch(AccessTools.Method(typeof(TrainCouplingController),"TryCouple"),nameof(CouplingPrefix));
                Patch(AccessTools.Method(typeof(AutoTurret),"InitializeControl"),nameof(TurretControlPrefix));
                Patch(AccessTools.Method(typeof(BaseNavigator),"SetDestination",new[] {typeof(Vector3),typeof(float),typeof(float),typeof(float)}),nameof(NavigationPrefix));
                return true;
            }
            catch (Exception ex) { PrintError("Protection patch failed: " + ex); harmony?.UnpatchAll(PatchId); return false; }
        }
        private void Patch(MethodInfo method, string prefix, string finalizer = null)
        {
            if (method == null) throw new MissingMethodException(prefix);
            harmony.Patch(method,new HarmonyMethod(typeof(ArmoredTrainEvent),prefix),finalizer: finalizer == null ? null : new HarmonyMethod(typeof(ArmoredTrainEvent),finalizer));
        }
        private static bool PreventLootPrefix(BasePlayer __0, BaseEntity __1, ref object __result)
        { if (instance?.Source(__1) == null) return true; __result = instance.LootDecision(__0,__1); return false; }
        private static bool MovePrefix(Item __instance, ItemContainer __0, BasePlayer __4, ref bool __result)
        { if (instance == null || instance.CanTransfer(__instance,__0,__4)) return true; __result = false; return false; }
        private static bool LootPrefix(LootContainer __instance)
        {
            var c = instance?.Find(__instance); if (c?.Kind != Kind.Crate) return true;
            if (c.LootAttempted || c.Filled) return false; c.LootAttempted = true; return true;
        }
        private static void NpcCorpsePrefix(NPCPlayer __instance, out Claim __state) { __state = npcDeathScope; npcDeathScope = instance?.Find(__instance); }
        private static void NpcCorpseFinalizer(Claim __state) { npcDeathScope = __state; }
        private static void CorpsePrefix(LootableCorpse __instance, out Claim __state) { __state = corpseScope; corpseScope = instance?.Find(__instance); }
        private static void CorpseFinalizer(Claim __state) { corpseScope = __state; }
        private static void SpawnClearPostfix(TrainCar __instance, ref bool __result)
        {
            if (__result || instance?.Find(__instance) == null || instance.Current?.Phase != Phase.Forming) return;
            var colliders = new List<Collider>();
            GamePhysics.OverlapOBB(__instance.WorldSpaceBounds(),colliders,32768);
            var blockers = colliders.Where(c => !__instance.ColliderIsPartOfTrain(c)).ToArray();
            var partner = instance.spawnCouplingPartner;
            var own = instance.Find(__instance); var partnerClaim = instance.Find(partner);
            bool expectedPartner = ReferenceEquals(instance.spawningEntity,__instance) && own?.Kind == Kind.Wagon && partner != null &&
                partnerClaim != null && partnerClaim.EventId == own.EventId && instance.Current.Cars.LastOrDefault() == partnerClaim.Id;
            float gap = expectedPartner ? Vector3.Distance(partner.rearCoupling.position,__instance.frontCoupling.position) : float.MaxValue;
            float angle = expectedPartner ? Vector3.Angle(partner.transform.forward,__instance.transform.forward) : float.MaxValue;
            bool onlyPartner = expectedPartner && blockers.Length > 0 && blockers.All(c =>
            {
                var entity = c.ToBaseEntity(); return entity == partner || entity != null && entity.GetParentEntity() == partner;
            });
            bool playerNearby = BasePlayer.activePlayerList.Any(p => !p.IsNpc && Vector3.Distance(p.transform.position,__instance.transform.position) < 25);
            if (Rules.ExpectedCouplingOverlap(instance.Current.Phase,expectedPartner,own?.EventId,partnerClaim?.EventId,
                instance.Current.Cars.LastOrDefault(),partnerClaim?.Id ?? 0,onlyPartner,gap,angle,playerNearby))
            {
                __result = true;
                instance.Puts("Formation accepted expected same-event coupling overlap; gap=" + gap + "; heading=" + angle + "; blockers=" + blockers.Length);
                return;
            }
            var details = blockers.Take(12).Select(c =>
            {
                var entity = c.ToBaseEntity(); var claim = instance.Find(entity);
                return c.name + "/" + (entity == null ? "world" : entity.ShortPrefabName) + "@" + c.transform.position +
                    " registered=" + (claim == null ? "no" : claim.Kind.ToString());
            });
            instance.Puts("Formation SpaceIsClear=false car=" + __instance.ShortPrefabName + " pos=" + __instance.transform.position +
                " bounds=" + __instance.bounds + "; blockers=" + string.Join(" | ",details));
        }
        private static bool CouplingPrefix(TrainCouplingController __instance, TrainCar __0, ref bool __result)
        {
            var owner = AccessTools.Field(typeof(TrainCouplingController),"owner")?.GetValue(__instance) as TrainCar;
            var a = instance?.Find(owner); var b = instance?.Find(__0);
            if (a == null && b == null || a != null && b != null && a.EventId == b.EventId) return true;
            __result = false; return false;
        }
        private static bool TrainRpcPrefix(TrainCar __instance) => instance?.Find(__instance) == null;
        private static bool TurretControlPrefix(AutoTurret __instance, ref bool __result) { if (instance?.Find(__instance) == null) return true; __result = false; return false; }
        private static bool NavigationPrefix(BaseNavigator __instance, ref bool __result) { if (instance?.Find(__instance.BaseEntity)?.Kind != Kind.Npc) return true; __result = false; return false; }
        private void UpdateMarkers()
        {
            if (Current == null || Current.Phase == Phase.Closed || Current.Cars.Count == 0) return;
            var pos = Current.Phase == Phase.Patrol || Current.Phase == Phase.Forming ? TrainCenter() : Center;
            if (radiusMarker == null || radiusMarker.IsDestroyed)
            {
                radiusMarker = GameManager.server.CreateEntity("assets/prefabs/tools/map/genericradiusmarker.prefab",pos) as MapMarkerGenericRadius;
                if (radiusMarker == null) throw new Exception("Map radius prefab missing");
                radiusMarker.enableSaving = false; radiusMarker.alpha = .65f; radiusMarker.radius = .25f;
                radiusMarker.color1 = new Color(.9f,.45f,.05f); radiusMarker.color2 = Color.black; radiusMarker.Spawn();
            }
            if (nameMarker == null || nameMarker.IsDestroyed)
            {
                nameMarker = GameManager.server.CreateEntity("assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab",pos) as VendingMachineMapMarker;
                if (nameMarker == null) throw new Exception("Map name prefab missing");
                nameMarker.enableSaving = false; nameMarker.enabled = false; nameMarker.Spawn();
            }
            string label = Current.Phase == Phase.Patrol ? "巡逻·可认领" : Current.Phase == Phase.Looting ? "搜刮 " + Math.Ceiling(Math.Max(0,Current.LootUntil-Now)/60) + "分钟" : "已认领交战";
            nameMarker.markerShopName = "装甲列车 | " + label + " | 战区150米";
            radiusMarker.transform.position = pos; radiusMarker.SendUpdate(); radiusMarker.SendNetworkUpdate();
            nameMarker.transform.position = pos; nameMarker.SendNetworkUpdate(); lastMarker = Now;
        }
        private void RemoveMarkers()
        {
            if (radiusMarker != null && !radiusMarker.IsDestroyed) radiusMarker.Kill();
            if (nameMarker != null && !nameMarker.IsDestroyed) nameMarker.Kill();
            radiusMarker = null; nameMarker = null;
        }
        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin?.Name != "PreventLooting") return;
            NextTick(() =>
            {
                if (instance != this || ledger == null) return;
                harmony?.UnpatchAll(PatchId); patched = InstallPatches();
            });
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin == TruePVE || plugin == PreventLooting || plugin == BetterLoot) Finish("保护或奖池依赖卸载，活动结束");
            if (plugin == PreventLooting) patched = false;
        }
        private void Finish(string reason)
        {
            if (ledger == null) return;
            ledger.LastEndReason = reason;
            if (Current != null && Current.Phase != Phase.Closed)
            {
                Puts("Finished train: " + reason + "; phase=" + Current.Phase + "; cars=" + Current.Cars.Count + "; enemies=" + Current.Enemies.Count + "; crates=" + Current.Crates.Count);
                StopTrain(); RemoveMarkers(); Current.Phase = Phase.Closed; Save(); cleaning = true;
                CleanupOwned(Current.Id);
                PrintToChat(reason);
            }
            Schedule(); Save();
        }
        private void CleanupOwned(string eventId)
        {
            cleaning = true;
            try
            {
                    // Registered NPC corpses/bags outlive the encounter; never delete player remains.
                    foreach (var c in ledger.Entities.Values.Where(c => c.EventId == eventId && c.Kind != Kind.Corpse && c.Kind != Kind.Bag).OrderBy(c => c.Kind == Kind.Engine || c.Kind == Kind.Wagon ? 1 : 0).ToArray())
                    {
                        var e = Entity(c.Id); if (e == null || Find(e) != c) continue;
                        if (e is AutoTurret t) t.inventory.Clear();
                        if (e is StorageContainer storage) storage.inventory.Clear();
                        // Unparent people and historical NPC remains before removing a train platform.
                        foreach (var child in e.children.ToArray())
                        {
                            if (child is BasePlayer player && !player.IsNpc) { player.EnsureDismounted(); player.SetParent(null,true,true); player.SendNetworkUpdateImmediate(); }
                            else if (child is LootableCorpse || child is DroppedItemContainer || child is DroppedItem ||
                                Find(child) == null && child.OwnerID != 0 && child.OwnerID != c.Token)
                                child.SetParent(null,true,true);
                        }
                        e.Kill(); live.Remove(c.Id); ledger.Entities.Remove(c.Id);
                    }
                }
            finally { cleaning = false; }
        }
        private void Unload()
        {
            // Owner-approved maintenance policy: abort, delete unclaimed event loot, never delete player belongings.
            Finish("装甲列车插件维护：本场撤离，未取活动物资清除"); RemoveMarkers();
            cleaning = true;
            try
            {
                if (ledger != null) foreach (var c in ledger.Entities.Values.Where(c => c.Kind == Kind.Corpse || c.Kind == Kind.Bag).ToArray())
                {
                    var e = Entity(c.Id); if (e == null || Find(e) != c) continue;
                    if (e is LootableCorpse corpse) { corpse.blockBagDrop = true; if (corpse.containers != null) foreach (var container in corpse.containers) container?.Clear(); }
                    if (e is DroppedItemContainer bag) bag.inventory?.Clear();
                    e.Kill(); live.Remove(c.Id); ledger.Entities.Remove(c.Id);
                }
                Save();
            }
            finally { cleaning = false; harmony?.UnpatchAll(PatchId); instance = null; }
        }
    }
}
